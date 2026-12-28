"""Provider balance fetchers (Kanjo's own, no third-party helper).

Fetches remaining pay-as-you-go API account balances directly from providers
using the user's local credentials or environment variables.
Security rules:
1. NEVER log, print, or write API keys/tokens/secrets to disk.
2. Credentials kept in memory only; sent only to pinned provider HTTPS APIs.
3. Short request timeouts and a bounded overall fetch budget; never raise.
4. Results cached in ~/.local/share/kanjo/balance_cache.json with 5-minute TTL,
   storing only public balance/currency/timestamp information (mode 0600).
   A check that failed everywhere is remembered as long, so it is not repeated
   on every export.
5. KANJO_NO_NETWORK=1 disables all outbound requests.
6. KANJO_BALANCE_DEBUG=1 prints only provider name + failure category to stderr.
"""

from __future__ import annotations

import json
import math
import os
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from datetime import datetime, timezone
from typing import Dict, List, Optional

from . import winsupport
from .atomic_io import replace_with_retry
from .net import ssl_context

CACHE_VERSION = 1
CACHE_TTL = 300  # 5 minutes
STALE_EVICT_SECONDS = 14 * 86400
REQUEST_TIMEOUT = 10
FETCH_BUDGET = REQUEST_TIMEOUT
MAX_RESPONSE_BYTES = 256 * 1024

PROVIDER_ORDER = {
    "deepseek": 0,
    "openrouter": 1,
    "moonshot": 2,
}

BALANCE_FIELDS = (
    "provider",
    "label",
    "balance",
    "currency",
    "granted",
    "topped_up",
    "fetched_at",
    "source",
)


def is_network_disabled() -> bool:
    val = os.environ.get("KANJO_NO_NETWORK", "").strip().lower()
    return val in ("1", "true", "yes", "on")


def balance_cache_path() -> str:
    from .ledger import data_dir
    return os.path.join(data_dir(), "balance_cache.json")


def _debug_log(provider: str, category: str) -> None:
    if os.environ.get("KANJO_BALANCE_DEBUG") == "1":
        sys.stderr.write(f"balance_debug: {provider} -> {category}\n")


def _iso_utc(ts: Optional[float]) -> Optional[str]:
    if ts is None or not math.isfinite(ts):
        return None
    try:
        return datetime.fromtimestamp(ts, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    except (OverflowError, OSError, ValueError):
        return None


def _parse_iso(text: Optional[str]) -> Optional[float]:
    if not isinstance(text, str) or not text.strip():
        return None
    raw = text.strip().replace("Z", "+00:00")
    try:
        return datetime.fromisoformat(raw).timestamp()
    except (ValueError, TypeError):
        return None


def _float_val(value) -> Optional[float]:
    if isinstance(value, bool):
        return None
    if isinstance(value, str):
        text = value.strip()
        if not text:
            return None
        try:
            value = float(text)
        except ValueError:
            return None
    if not isinstance(value, (int, float)) or not math.isfinite(float(value)):
        return None
    return float(value)


def _read_json(path: str) -> Optional[dict]:
    try:
        with open(path, "r", encoding="utf-8-sig") as handle:  # tolerates a UTF-8 BOM
            data = json.load(handle)
        return data if isinstance(data, dict) else None
    except (OSError, ValueError):
        return None


def _extract_key_from_obj(obj, *provider_names: str) -> Optional[str]:
    if not isinstance(obj, dict):
        return None
    for name in provider_names:
        sub = obj.get(name)
        if isinstance(sub, dict):
            for field in ("api_key", "apiKey", "key", "token", "access_token"):
                val = sub.get(field)
                if isinstance(val, str) and val.strip():
                    return val.strip()
        elif isinstance(sub, str) and sub.strip():
            return sub.strip()
    providers = obj.get("providers")
    if isinstance(providers, dict):
        found = _extract_key_from_obj(providers, *provider_names)
        if found:
            return found
    for field in ("api_key", "apiKey", "key"):
        val = obj.get(field)
        if isinstance(val, str) and val.strip():
            return val.strip()
    return None


def _atomic_write_json(path: str, data: dict) -> None:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    tmp = "%s.%d.%s.tmp" % (path, os.getpid(), uuid.uuid4().hex[:8])
    try:
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, separators=(",", ":"))
            f.write("\n")
        try:
            if not winsupport.is_windows():
                os.chmod(tmp, 0o600)
        except OSError:
            pass
        replace_with_retry(tmp, path)
    except Exception:
        try:
            os.remove(tmp)
        except OSError:
            pass


def load_balance_cache() -> Optional[dict]:
    data = _read_json(balance_cache_path())
    if isinstance(data, dict) and data.get("version") == CACHE_VERSION:
        return data
    return None


def save_balance_cache(data: dict) -> None:
    _atomic_write_json(balance_cache_path(), data)


# -----------------------------------------------------------------------------
# 1. DeepSeek (https://api.deepseek.com/user/balance)
# -----------------------------------------------------------------------------

def _load_deepseek_key() -> Optional[str]:
    explicit = os.environ.get("KANJO_DEEPSEEK_API_KEY")
    if isinstance(explicit, str) and explicit.strip():
        return explicit.strip()

    explicit_cfg = os.environ.get("KANJO_DEEPSEEK_CONFIG")
    if explicit_cfg:
        data = _read_json(os.path.expanduser(explicit_cfg))
        key = _extract_key_from_obj(data, "deepseek")
        if key:
            return key

    if os.environ.get("KANJO_DATA_DIR"):
        return None

    env_key = os.environ.get("DEEPSEEK_API_KEY")
    if isinstance(env_key, str) and env_key.strip():
        return env_key.strip()

    candidates = [
        os.path.expanduser(os.path.join("~", ".dsh", "config.json")),
        os.path.expanduser(os.path.join("~", ".dsh", "auth.json")),
        os.path.expanduser(os.path.join("~", ".dsh", "credentials.json")),
        os.path.expanduser(os.path.join("~", ".local", "share", "opencode", "auth.json")),
        os.path.expanduser(os.path.join("~", ".config", "opencode", "auth.json")),
    ]
    for path in candidates:
        data = _read_json(path)
        key = _extract_key_from_obj(data, "deepseek")
        if key:
            return key
    return None


def parse_deepseek_balance(data: dict, now: float) -> List[dict]:
    if not isinstance(data, dict):
        return []
    infos = data.get("balance_infos")
    if not isinstance(infos, list) or not infos:
        return []

    parsed: List[dict] = []
    fetched_at = _iso_utc(now)
    for info in infos:
        if not isinstance(info, dict):
            continue
        currency = info.get("currency")
        if not isinstance(currency, str) or not currency.strip():
            continue
        cur = currency.strip().upper()
        total = _float_val(info.get("total_balance"))
        if total is None or total < 0:
            continue
        entry: dict = {
            "provider": "deepseek",
            "label": "DeepSeek",
            "balance": round(total, 2),
            "currency": cur,
            "fetched_at": fetched_at,
            "source": "live",
        }
        granted = _float_val(info.get("granted_balance"))
        if granted is not None and granted >= 0:
            entry["granted"] = round(granted, 2)
        topped_up = _float_val(info.get("topped_up_balance"))
        if topped_up is not None and topped_up >= 0:
            entry["topped_up"] = round(topped_up, 2)
        parsed.append(entry)

    if not parsed:
        return []
    positive = [item for item in parsed if item["balance"] > 0]
    if positive:
        return positive
    for preferred in ("CNY", "USD"):
        for item in parsed:
            if item["currency"] == preferred:
                return [item]
    return [parsed[0]]


def fetch_deepseek_balance(now: float, timeout: int = REQUEST_TIMEOUT) -> List[dict]:
    if is_network_disabled():
        return []
    key = _load_deepseek_key()
    if not key:
        _debug_log("deepseek", "no_credentials")
        return []

    url = "https://api.deepseek.com/user/balance"
    req = urllib.request.Request(url, headers={
        "Accept": "application/json",
        "User-Agent": "Kanjo",
    })
    req.add_unredirected_header("Authorization", f"Bearer {key}")

    try:
        with urllib.request.urlopen(req, timeout=min(timeout, REQUEST_TIMEOUT), context=ssl_context()) as res:
            parsed_url = urllib.parse.urlparse(res.geturl())
            if parsed_url.scheme != "https" or parsed_url.hostname != "api.deepseek.com":
                _debug_log("deepseek", "parse_error")
                return []
            data = json.loads(res.read(MAX_RESPONSE_BYTES).decode("utf-8"))
    except urllib.error.HTTPError as e:
        _debug_log("deepseek", f"http_status {e.code}")
        return []
    except (TimeoutError, urllib.error.URLError) as e:
        if "timed out" in str(e).lower():
            _debug_log("deepseek", "timeout")
        else:
            _debug_log("deepseek", "parse_error")
        return []
    except Exception:
        _debug_log("deepseek", "parse_error")
        return []

    entries = parse_deepseek_balance(data, now=now)
    if not entries:
        _debug_log("deepseek", "parse_error")
    return entries


# -----------------------------------------------------------------------------
# 2. OpenRouter (https://openrouter.ai/api/v1/credits)
# -----------------------------------------------------------------------------

def _load_openrouter_key() -> Optional[str]:
    explicit = os.environ.get("KANJO_OPENROUTER_API_KEY")
    if isinstance(explicit, str) and explicit.strip():
        return explicit.strip()

    explicit_cfg = os.environ.get("KANJO_OPENROUTER_CONFIG")
    if explicit_cfg:
        data = _read_json(os.path.expanduser(explicit_cfg))
        key = _extract_key_from_obj(data, "openrouter")
        if key:
            return key

    if os.environ.get("KANJO_DATA_DIR"):
        return None

    env_key = os.environ.get("OPENROUTER_API_KEY")
    if isinstance(env_key, str) and env_key.strip():
        return env_key.strip()

    candidates = [
        os.path.expanduser(os.path.join("~", ".local", "share", "opencode", "auth.json")),
        os.path.expanduser(os.path.join("~", ".config", "opencode", "auth.json")),
    ]
    for path in candidates:
        data = _read_json(path)
        key = _extract_key_from_obj(data, "openrouter")
        if key:
            return key
    return None


def parse_openrouter_balance(data: dict, now: float) -> List[dict]:
    if not isinstance(data, dict):
        return []
    payload = data.get("data") if isinstance(data.get("data"), dict) else data
    if not isinstance(payload, dict):
        return []
    total_credits = _float_val(payload.get("total_credits"))
    total_usage = _float_val(payload.get("total_usage"))
    if total_credits is None or total_usage is None:
        return []
    remaining = max(0.0, total_credits - total_usage)
    return [{
        "provider": "openrouter",
        "label": "OpenRouter",
        "balance": round(remaining, 4),
        "currency": "USD",
        "fetched_at": _iso_utc(now),
        "source": "live",
    }]


def fetch_openrouter_balance(now: float, timeout: int = REQUEST_TIMEOUT) -> List[dict]:
    if is_network_disabled():
        return []
    key = _load_openrouter_key()
    if not key:
        _debug_log("openrouter", "no_credentials")
        return []

    url = "https://openrouter.ai/api/v1/credits"
    req = urllib.request.Request(url, headers={
        "Accept": "application/json",
        "User-Agent": "Kanjo",
    })
    req.add_unredirected_header("Authorization", f"Bearer {key}")

    try:
        with urllib.request.urlopen(req, timeout=min(timeout, REQUEST_TIMEOUT), context=ssl_context()) as res:
            parsed_url = urllib.parse.urlparse(res.geturl())
            if parsed_url.scheme != "https" or parsed_url.hostname != "openrouter.ai":
                _debug_log("openrouter", "parse_error")
                return []
            data = json.loads(res.read(MAX_RESPONSE_BYTES).decode("utf-8"))
    except urllib.error.HTTPError as e:
        _debug_log("openrouter", f"http_status {e.code}")
        return []
    except (TimeoutError, urllib.error.URLError) as e:
        if "timed out" in str(e).lower():
            _debug_log("openrouter", "timeout")
        else:
            _debug_log("openrouter", "parse_error")
        return []
    except Exception:
        _debug_log("openrouter", "parse_error")
        return []

    entries = parse_openrouter_balance(data, now=now)
    if not entries:
        _debug_log("openrouter", "parse_error")
    return entries


# -----------------------------------------------------------------------------
# 3. Moonshot / Kimi (https://api.moonshot.cn/v1/users/me/balance)
# -----------------------------------------------------------------------------

def _load_moonshot_key() -> Optional[str]:
    explicit = os.environ.get("KANJO_MOONSHOT_API_KEY")
    if isinstance(explicit, str) and explicit.strip():
        return explicit.strip()

    explicit_cfg = os.environ.get("KANJO_MOONSHOT_CONFIG")
    if explicit_cfg:
        data = _read_json(os.path.expanduser(explicit_cfg))
        key = _extract_key_from_obj(data, "moonshot", "kimi")
        if key:
            return key

    if os.environ.get("KANJO_DATA_DIR"):
        return None

    for var in ("MOONSHOT_API_KEY", "KIMI_API_KEY"):
        env_key = os.environ.get(var)
        if isinstance(env_key, str) and env_key.strip():
            return env_key.strip()

    candidates = [
        os.path.expanduser(os.path.join("~", ".kimi", "credentials.json")),
        os.path.expanduser(os.path.join("~", ".kimi", "config.json")),
        os.path.expanduser(os.path.join("~", ".local", "share", "opencode", "auth.json")),
        os.path.expanduser(os.path.join("~", ".config", "opencode", "auth.json")),
    ]
    for path in candidates:
        data = _read_json(path)
        key = _extract_key_from_obj(data, "moonshot", "kimi")
        if key:
            return key
    return None


def parse_moonshot_balance(data: dict, now: float) -> List[dict]:
    if not isinstance(data, dict):
        return []
    payload = data.get("data") if isinstance(data.get("data"), dict) else data
    if not isinstance(payload, dict):
        return []
    available = _float_val(payload.get("available_balance"))
    if available is None or available < 0:
        return []
    entry: dict = {
        "provider": "moonshot",
        "label": "Moonshot",
        "balance": round(available, 2),
        "currency": "CNY",
        "fetched_at": _iso_utc(now),
        "source": "live",
    }
    voucher = _float_val(payload.get("voucher_balance"))
    if voucher is not None and voucher >= 0:
        entry["granted"] = round(voucher, 2)
    cash = _float_val(payload.get("cash_balance"))
    if cash is not None and cash >= 0:
        entry["topped_up"] = round(cash, 2)
    return [entry]


def fetch_moonshot_balance(now: float, timeout: int = REQUEST_TIMEOUT) -> List[dict]:
    if is_network_disabled():
        return []
    key = _load_moonshot_key()
    if not key:
        _debug_log("moonshot", "no_credentials")
        return []

    url = "https://api.moonshot.cn/v1/users/me/balance"
    req = urllib.request.Request(url, headers={
        "Accept": "application/json",
        "User-Agent": "Kanjo",
    })
    req.add_unredirected_header("Authorization", f"Bearer {key}")

    try:
        with urllib.request.urlopen(req, timeout=min(timeout, REQUEST_TIMEOUT), context=ssl_context()) as res:
            parsed_url = urllib.parse.urlparse(res.geturl())
            if parsed_url.scheme != "https" or parsed_url.hostname != "api.moonshot.cn":
                _debug_log("moonshot", "parse_error")
                return []
            data = json.loads(res.read(MAX_RESPONSE_BYTES).decode("utf-8"))
    except urllib.error.HTTPError as e:
        _debug_log("moonshot", f"http_status {e.code}")
        return []
    except (TimeoutError, urllib.error.URLError) as e:
        if "timed out" in str(e).lower():
            _debug_log("moonshot", "timeout")
        else:
            _debug_log("moonshot", "parse_error")
        return []
    except Exception:
        _debug_log("moonshot", "parse_error")
        return []

    entries = parse_moonshot_balance(data, now=now)
    if not entries:
        _debug_log("moonshot", "parse_error")
    return entries


# -----------------------------------------------------------------------------
# Top-level Orchestrator & Sanitation
# -----------------------------------------------------------------------------

BALANCE_FETCHERS = {
    "deepseek": fetch_deepseek_balance,
    "openrouter": fetch_openrouter_balance,
    "moonshot": fetch_moonshot_balance,
}


_KEY_LOADERS = (_load_deepseek_key, _load_openrouter_key, _load_moonshot_key)


def _has_credentials() -> bool:
    """True when some provider was really asked, not just skipped for want of a key."""
    for load_key in _KEY_LOADERS:
        try:
            if load_key():
                return True
        except Exception:
            continue
    return False


def _sort_entries(entries: List[dict]) -> List[dict]:
    return sorted(
        entries,
        key=lambda e: (
            PROVIDER_ORDER.get(str(e.get("provider", "")), 99),
            str(e.get("provider", "")),
            str(e.get("currency", "")),
        ),
    )


def private_provider_balances(entries) -> List[dict]:
    """Keep only documented public balance fields."""
    if not isinstance(entries, list):
        return []
    cleaned: List[dict] = []
    for raw in entries:
        if not isinstance(raw, dict):
            continue
        provider = raw.get("provider")
        label = raw.get("label")
        balance = _float_val(raw.get("balance"))
        currency = raw.get("currency")
        if (
            not isinstance(provider, str) or not provider.strip()
            or not isinstance(label, str) or not label.strip()
            or balance is None
            or not isinstance(currency, str) or not currency.strip()
        ):
            continue
        item: dict = {
            "provider": provider.strip(),
            "label": label.strip(),
            "balance": round(balance, 4),
            "currency": currency.strip().upper(),
            "fetched_at": raw.get("fetched_at") if isinstance(raw.get("fetched_at"), str) else None,
            "source": raw.get("source") if raw.get("source") in ("live", "cache") else "cache",
        }
        if item["fetched_at"] is None:
            continue
        for opt in ("granted", "topped_up"):
            val = _float_val(raw.get(opt))
            if val is not None:
                item[opt] = round(val, 4)
        cleaned.append(item)
    return _sort_entries(cleaned)


def _fresh_cached_entries(cached: Optional[dict], now: float, source_tag: str = "cache") -> List[dict]:
    if not isinstance(cached, dict):
        return []
    raw_providers = cached.get("providers")
    if not isinstance(raw_providers, dict):
        return []
    provider_times = cached.get("provider_fetched_at")
    fallback_ts = _float_val(cached.get("fetched_at"))
    out: List[dict] = []
    for provider, entries in raw_providers.items():
        if not isinstance(entries, list):
            continue
        stamp = None
        if isinstance(provider_times, dict):
            stamp = _float_val(provider_times.get(provider))
        if stamp is None:
            stamp = fallback_ts
        if stamp is not None and (now - stamp > STALE_EVICT_SECONDS):
            continue
        for entry in entries:
            if isinstance(entry, dict):
                copy = dict(entry)
                copy["source"] = source_tag
                out.append(copy)
    return private_provider_balances(out)


def fetch_all_balances(now: Optional[float] = None, no_network: bool = False) -> List[dict]:
    """Fetch live provider balances, respecting cache TTL and security rules."""
    now = time.time() if now is None else float(now)
    cached = load_balance_cache()
    if cached:
        fetched_at = _float_val(cached.get("fetched_at"))
        if fetched_at is not None and 0 <= now - fetched_at < CACHE_TTL:
            items = _fresh_cached_entries(cached, now, source_tag="cache")
            if items:
                return items
        # The last check failed for every provider: an unreachable server costs up to
        # FETCH_BUDGET, so it is not asked again on every export.
        checked_at = _float_val(cached.get("checked_at"))
        if checked_at is not None and 0 <= now - checked_at < CACHE_TTL:
            return _fresh_cached_entries(cached, now, source_tag="cache")

    if no_network or is_network_disabled():
        return _fresh_cached_entries(cached, now, source_tag="cache")

    results: Dict[str, List[dict]] = {}
    lock = threading.Lock()

    def run(provider: str, fetcher) -> None:
        try:
            res = fetcher(now=now)
            if res:
                with lock:
                    results[provider] = res
        except Exception:
            pass

    threads = [
        threading.Thread(target=run, args=(provider, fetcher), daemon=True)
        for provider, fetcher in BALANCE_FETCHERS.items()
    ]
    for thread in threads:
        thread.start()
    deadline = time.monotonic() + FETCH_BUDGET
    for thread in threads:
        thread.join(max(0.0, deadline - time.monotonic()))
    with lock:
        completed = dict(results)

    if completed:
        old_providers = (cached.get("providers") if cached else {}) or {}
        if not isinstance(old_providers, dict):
            old_providers = {}
        old_pfa = cached.get("provider_fetched_at") if cached else None
        provider_fetched_at: Dict[str, float] = {}
        if isinstance(old_pfa, dict):
            for k, v in old_pfa.items():
                fv = _float_val(v)
                if fv is not None:
                    provider_fetched_at[str(k)] = fv
        old_fetched_at = _float_val(cached.get("fetched_at")) if cached else None

        merged: Dict[str, List[dict]] = {}
        for prov, entries in old_providers.items():
            if prov in completed or not isinstance(entries, list):
                continue
            stamp = provider_fetched_at.get(prov, old_fetched_at)
            if stamp is not None and now - stamp > STALE_EVICT_SECONDS:
                provider_fetched_at.pop(prov, None)
                continue
            merged[prov] = entries
            if prov not in provider_fetched_at and stamp is not None:
                provider_fetched_at[prov] = stamp

        for prov, entries in completed.items():
            clean_entries = private_provider_balances(entries)
            if clean_entries:
                merged[prov] = clean_entries
                provider_fetched_at[prov] = now

        save_balance_cache({
            "version": CACHE_VERSION,
            "fetched_at": now,
            "providers": merged,
            "provider_fetched_at": provider_fetched_at,
        })

        out_entries: List[dict] = []
        for prov, entries in merged.items():
            tag = "live" if prov in completed else "cache"
            for item in entries:
                copy = dict(item)
                copy["source"] = tag
                out_entries.append(copy)
        return private_provider_balances(out_entries)

    if _has_credentials():
        save_balance_cache(dict(cached or {"version": CACHE_VERSION, "providers": {}}, checked_at=now))
    return _fresh_cached_entries(cached, now, source_tag="cache")
