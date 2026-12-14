"""Subscription plans for CONTRACT.md ``subscriptions`` (best effort).

Sources, per agent. Manual fields override detection for that agent
(``source: "manual"``); unspecified fields keep their detected values.

* Claude: ``~/.claude.json`` (``$KANJO_CLAUDE_CONFIG``). ``oauthAccount.billingType``
  must be a string containing ``subscription``. The tier is ``userRateLimitTier``
  when that value is not null, otherwise ``organizationRateLimitTier``. Substring
  match, longer keys first: ``max_20x``, ``max_5x``, ``pro``. Anything else keeps
  the raw tier and a null price. ``subscriptionCreatedAt`` sets ``anchor_day``
  (``cycle_source: "subscription_date"``); without it the anchor is unknown
  (``rolling_30d``). ``hasExtraUsageEnabled`` maps to ``extra_usage_enabled``.
* Codex: Tokei's ``codex_quota_cache.json`` in ``~/.tokei`` (``$KANJO_TOKEI_DIR``),
  with the same 14-day staleness rule as :mod:`kanjo.quota` (``fetched_at``, else
  the file mtime). Plan is ``plan`` or ``limits.plan_type``. No subscription date
  is known, so the anchor is unknown and ``extra_usage_enabled`` is false.
* Grok: Tokei's ``grok_quota_cache.json`` in ``~/.tokei`` (``$KANJO_TOKEI_DIR``),
  with the same 14-day staleness rule as Codex. Plan is ``plan`` or ``quota.plan``.
  No subscription date is known, so the anchor is unknown (``rolling_30d``) and
  ``extra_usage_enabled`` is false.
* Antigravity, Copilot, MiniMax, Qwen, Command Code, OpenCode: nothing is
  detectable from non-secret files. Only a manual table adds them.

The billing cycle is the latest ``anchor_day`` at 00:00 in the report timezone
that is still <= now, through the next month's anchor at 00:00. Each month clamps
on its own: anchor 31 is the 28th in February (the 29th in a leap year) and the
31st again in March. Without an anchor, the window is the 30 days ending now,
with a null ``anchor_day`` and ``cycle_source: "rolling_30d"``.

List prices are public monthly prices. They can change, and ``monthly_price_usd``
in the manual table overrides them. Detection never raises.
"""

from __future__ import annotations

import base64
import calendar
import json
import os
import re
from datetime import datetime, timedelta, timezone
from typing import Dict, Optional, Tuple
from zoneinfo import ZoneInfo

from .quota import CODEX_FILE, _fresh, _load, _num, tokei_dir
from .sources.base import iso_utc, local_timezone_name

GROK_FILE = "grok_quota_cache.json"

# `subscriptions.<agent>.plan = "none"` 是显式墓碑：这个 agent 没有订阅。
# 检测源（~/.claude.json、Tokei 缓存、quota 缓存）和 attribution.toml 都不再把它重建出来，
# unset 只清 overrides.json，挡不住这两者。逐账号的 Antigravity 套餐用的是同一个哨兵。
SUPPRESSED_PLAN = "none"

# Claude keys are also substring needles and must stay longest-first.
KNOWN_PLANS = {
    # https://claude.ai/pricing
    "claude": {
        "max_20x": ("Claude Max 20x", 200.0),
        "max_5x": ("Claude Max 5x", 100.0),
        "pro": ("Claude Pro", 20.0),
    },
    # https://openai.com/chatgpt/pricing
    "codex": {
        "free": ("ChatGPT Free", 0.0),
        "go": ("ChatGPT Go", 8.0),
        "plus": ("ChatGPT Plus", 20.0),
        "pro": ("ChatGPT Pro", 200.0),
        "team": ("ChatGPT Team", 30.0),
        "business": ("ChatGPT Business", 30.0),
    },
    # https://one.google.com/subscriptions
    "antigravity": {
        "google_ai_pro": ("Google AI Pro", 19.99),
        "google_ai_ultra": ("Google AI Ultra", 249.99),
    },
    # https://x.com/settings/premium / https://grok.com
    "grok": {
        "supergrok": ("SuperGrok", 30.0),
        "supergrok_lite": ("SuperGrok Lite", 10.0),
        "supergrok_heavy": ("SuperGrok Heavy", 300.0),
        "premium": ("X Premium", 8.0),
        "premium_plus": ("X Premium+", None),
    },
    # https://github.com/features/copilot/plans
    "copilot": {
        "free": ("Copilot Free", 0.0),
        "pro": ("Copilot Pro", 10.0),
        "individual": ("Copilot Pro", 10.0),
        "pro_plus": ("Copilot Pro+", 39.0),
        "business": ("Copilot Business", 19.0),
        "enterprise": ("Copilot Enterprise", 39.0),
    },
    # https://platform.minimax.io/docs/guides/pricing-coding-plan
    "minimax": {
        "starter": ("MiniMax Coding Plan Starter", 10.0),
        "coding_plan_starter": ("MiniMax Coding Plan Starter", 10.0),
        "plus": ("MiniMax Coding Plan Plus", 20.0),
        "coding_plan_plus": ("MiniMax Coding Plan Plus", 20.0),
        "max": ("MiniMax Coding Plan Max", 50.0),
        "coding_plan_max": ("MiniMax Coding Plan Max", 50.0),
    },
    # https://dashscope.console.aliyun.com (Alibaba Cloud Model Studio Coding Plan)
    "qwen": {
        "coding_plan": ("Qwen Coding Plan Pro", 50.0),
        "pro": ("Qwen Coding Plan Pro", 50.0),
    },
    # https://commandcode.ai
    "commandcode": {
        "go": ("Command Code Go", 1.0),
        "goat": ("Command Code GOAT", 10.0),
        "provider": ("Command Code Provider", None),
        "pro": ("Command Code Pro", None),
        "max": ("Command Code Max", None),
    },
    # https://opencode.ai
    "opencode": {
        "go": ("OpenCode Go", 10.0),
    },
}

_LABEL_FAMILY = {
    "claude": "Claude",
    "codex": "ChatGPT",
    "antigravity": "Antigravity",
    "grok": "Grok",
    "copilot": "Copilot",
    "minimax": "MiniMax",
    "qwen": "Qwen",
    "commandcode": "Command Code",
    "opencode": "OpenCode",
}


def known_monthly_price(agent: str, plan: str) -> Optional[float]:
    """List price for a known plan key, or None when this agent has no such key."""
    found = _known(agent, plan)
    return None if found is None else found[2]


def known_plans_payload() -> Dict[str, list]:
    """Mapping of {agent: [{key, label, monthly_price_usd}]} in stable table order.

    Omits alias keys whose (label, price) equals an earlier entry for the same agent.
    """
    payload = {}
    for agent, plans in KNOWN_PLANS.items():
        seen = set()
        agent_plans = []
        for key, (label, price) in plans.items():
            pair = (label, price)
            if pair in seen:
                continue
            seen.add(pair)
            agent_plans.append({"key": key, "label": label, "monthly_price_usd": price})
        payload[agent] = agent_plans
    return payload


def _known(agent: str, plan: str) -> Optional[Tuple[str, str, Optional[float]]]:
    table = KNOWN_PLANS.get(agent, {})
    if plan in table:
        row = table[plan]
        price = None if row[1] is None else float(row[1])
        return plan, row[0], price
    norm = plan.strip().lower().replace("-", "_").replace(" ", "_")
    if norm in table:
        row = table[norm]
        price = None if row[1] is None else float(row[1])
        return norm, row[0], price
    return None


def _unknown_label(agent: str, raw: str) -> str:
    return "%s (%s)" % (_LABEL_FAMILY.get(agent, agent), raw)


def _resolve(agent: str, plan: str, override) -> Tuple[str, str, Optional[float]]:
    found = _known(agent, plan)
    if found:
        key, label, price = found
    else:
        key, label, price = plan, _unknown_label(agent, plan), None
    if override is not None:
        price = float(override)
    return key, label, price


def _map_claude(raw: str) -> Tuple[str, str, Optional[float]]:
    for key, (label, price) in KNOWN_PLANS["claude"].items():
        if key in raw:
            return key, label, float(price)
    if raw == "default_claude_ai":
        label, price = KNOWN_PLANS["claude"]["pro"]
        return "pro", label, float(price)
    return raw, _unknown_label("claude", raw), None


def _claude_config_path(explicit: Optional[str]) -> str:
    if explicit:
        return os.path.expanduser(explicit)
    override = os.environ.get("KANJO_CLAUDE_CONFIG")
    return os.path.expanduser(override or os.path.join("~", ".claude.json"))


def _parse_dt(value):
    """ISO 8601 -> datetime, keeping the timestamp's own calendar (not UTC)."""
    if not isinstance(value, str):
        return None
    text = value.strip()
    if not text:
        return None
    if text.endswith(("Z", "z")):
        text = text[:-1] + "+00:00"
    # Python 3.9 fromisoformat accepts at most 6 fractional digits.
    match = re.match(r"^(.*?\.\d{1,6})\d*(.*)$", text)
    if match:
        text = match.group(1) + match.group(2)
    try:
        return datetime.fromisoformat(text)
    except ValueError:
        return None


def _as_utc(now) -> datetime:
    if now is None:
        return datetime.now(timezone.utc)
    if isinstance(now, datetime):
        return now if now.tzinfo else now.replace(tzinfo=timezone.utc)
    return datetime.fromtimestamp(float(now), timezone.utc)


def _zone(name: str):
    try:
        return ZoneInfo(name)
    except Exception:
        from . import winsupport
        if winsupport.is_windows():
            # Windows has no system tz database; zoneinfo needs the tzdata package.
            # Rather than fail the whole export, use the current UTC offset.
            from .sources.base import local_zone
            return local_zone(name)
        from .sources.base import _warn_fixed_offset
        _warn_fixed_offset()
        return timezone.utc


def _shift_month(year: int, month: int, delta: int) -> Tuple[int, int]:
    index = year * 12 + (month - 1) + delta
    return index // 12, index % 12 + 1


def _midnight(year: int, month: int, anchor: int, tz) -> datetime:
    day = min(int(anchor), calendar.monthrange(year, month)[1])
    return datetime(year, month, day, 0, 0, tzinfo=tz)


def _cycle_bounds(anchor: int, now: datetime, tz_name: str) -> Tuple[str, str]:
    """Latest anchor midnight <= now, and the next month's anchor midnight.

    Clamped per month: anchor 31 is 28 or 29 in February and 31 again in March.
    Both instants are local midnights in ``tz_name``, written as ISO 8601 UTC.
    """
    tz = _zone(tz_name)
    local = now.astimezone(tz)
    year, month = local.year, local.month
    start = _midnight(year, month, anchor, tz)
    if start > local:
        year, month = _shift_month(year, month, -1)
        start = _midnight(year, month, anchor, tz)
    end_year, end_month = _shift_month(start.year, start.month, 1)
    end = _midnight(end_year, end_month, anchor, tz)
    return iso_utc(start.timestamp()), iso_utc(end.timestamp())


def _finish(plan, label, price, anchor, cycle_source, extra, source, now, tz_name) -> dict:
    # Only a real JSON true counts. Missing, null and non-bool values stay off.
    extra_on = extra is True
    if anchor is None:
        end_dt = now.astimezone(timezone.utc)
        start = iso_utc((end_dt - timedelta(days=30)).timestamp())
        end = iso_utc(end_dt.timestamp())
    else:
        start, end = _cycle_bounds(anchor, now, tz_name)
    return {
        "plan": plan,
        "plan_label": label,
        "monthly_price_usd": None if price is None else float(price),
        "cycle_start": start,
        "cycle_end": end,
        "anchor_day": None if anchor is None else int(anchor),
        "cycle_source": cycle_source,
        "extra_usage_enabled": extra_on,
        "source": source,
    }


def _detect_claude(explicit: Optional[str], now: datetime, tz_name: str) -> Optional[dict]:
    data = _load(_claude_config_path(explicit))
    oauth = data.get("oauthAccount") if isinstance(data, dict) else None
    if not isinstance(oauth, dict):
        return None
    billing = oauth.get("billingType")
    if not isinstance(billing, str) or "subscription" not in billing:
        return None
    # A non-null userRateLimitTier wins even when the organization tier is set.
    user_tier = oauth.get("userRateLimitTier")
    chosen = user_tier if user_tier is not None else oauth.get("organizationRateLimitTier")
    if not isinstance(chosen, str) or not chosen.strip():
        return None
    plan, label, price = _map_claude(chosen.strip())
    created = _parse_dt(oauth.get("subscriptionCreatedAt"))
    if created is None:
        anchor, cycle_source = None, "rolling_30d"
    else:
        anchor, cycle_source = created.day, "subscription_date"
    entry = _finish(plan, label, price, anchor, cycle_source, oauth.get("hasExtraUsageEnabled"),
                    "detected", now, tz_name)
    acc = _claude_account_from_oauth(oauth)
    if acc:
        entry["account"] = acc
    return entry


def _codex_plan(data: dict) -> Optional[str]:
    plan = data.get("plan")
    if isinstance(plan, str) and plan.strip():
        return plan.strip()
    limits = data.get("limits")
    if isinstance(limits, dict):
        plan = limits.get("plan_type")
        if isinstance(plan, str) and plan.strip():
            return plan.strip()
    return None


def _detect_codex(directory: str, now: datetime, tz_name: str) -> Optional[dict]:
    path = os.path.join(directory, CODEX_FILE)
    data = _load(path)
    if not isinstance(data, dict):
        return None
    if not _fresh(_num(data.get("fetched_at")), path, now.timestamp()):
        return None
    raw = _codex_plan(data)
    if raw is None:
        return None
    plan, label, price = _resolve("codex", raw, None)
    return _finish(plan, label, price, None, "rolling_30d", False, "detected", now, tz_name)


def _grok_plan(data: dict) -> Optional[str]:
    plan = data.get("plan")
    if isinstance(plan, str) and plan.strip():
        return plan.strip()
    quota = data.get("quota")
    if isinstance(quota, dict):
        plan = quota.get("plan")
        if isinstance(plan, str) and plan.strip():
            return plan.strip()
    return None


def _detect_grok(directory: str, now: datetime, tz_name: str) -> Optional[dict]:
    path = os.path.join(directory, GROK_FILE)
    data = _load(path)
    if not isinstance(data, dict):
        return None
    if not _fresh(_num(data.get("fetched_at")), path, now.timestamp()):
        return None
    raw = _grok_plan(data)
    if raw is None:
        return None
    plan, label, price = _resolve("grok", raw, None)
    return _finish(plan, label, price, None, "rolling_30d", False, "detected", now, tz_name)


def _is_suppressed(spec) -> bool:
    """``plan = "none"`` marks an agent as deliberately subscription-less."""
    if not isinstance(spec, dict):
        return False
    plan = spec.get("plan")
    return isinstance(plan, str) and plan.strip().lower() == SUPPRESSED_PLAN


def _from_manual(agent: str, spec, now: datetime, tz_name: str,
                 detected: Optional[dict] = None) -> Optional[dict]:
    if not isinstance(spec, dict) or not spec:
        return detected
    entry = dict(detected or {})
    if "plan" in spec:
        plan, label, price = _resolve(agent, spec["plan"], None)
        entry.update(plan=plan, plan_label=label, monthly_price_usd=price)
    if not entry.get("plan"):
        return None
    if "monthly_price_usd" in spec:
        entry["monthly_price_usd"] = spec["monthly_price_usd"]
    anchor = spec.get("anchor_day", entry.get("anchor_day"))
    cycle_source = "manual" if "anchor_day" in spec else entry.get("cycle_source", "rolling_30d")
    extra = spec.get("extra_usage_enabled", entry.get("extra_usage_enabled", False))
    res = _finish(entry["plan"], entry["plan_label"], entry["monthly_price_usd"], anchor, cycle_source, extra,
                  "manual", now, tz_name)
    if "account" in spec and isinstance(spec["account"], dict):
        res["account"] = spec["account"]
    elif "account" in entry:
        res["account"] = entry["account"]
    return res


def _claude_account_from_oauth(oauth: dict) -> Optional[dict]:
    if not isinstance(oauth, dict):
        return None
    email = oauth.get("emailAddress")
    if not isinstance(email, str) or not email.strip():
        return None
    email = email.strip()

    display_name = oauth.get("displayName")
    name = None
    if isinstance(display_name, str) and display_name.strip():
        name = display_name.strip()
    else:
        org_name = oauth.get("organizationName")
        if isinstance(org_name, str) and org_name.strip():
            org_stripped = org_name.strip()
            # Ignore auto-generated "<anything>'s Organization"
            if not re.search(r"['\u2019]s\s+organization$", org_stripped, re.IGNORECASE):
                name = org_stripped

    if name and (name == email or name.lower() == email.lower()):
        name = None

    return {"email": email, "name": name}


def _claude_account(explicit: Optional[str] = None) -> Optional[dict]:
    try:
        data = _load(_claude_config_path(explicit))
        if not isinstance(data, dict):
            return None
        oauth = data.get("oauthAccount")
        if not isinstance(oauth, dict):
            return None
        return _claude_account_from_oauth(oauth)
    except Exception:
        return None


def _codex_auth_path(codex_dir: Optional[str] = None) -> str:
    override = os.environ.get("KANJO_CODEX_AUTH")
    if override:
        return os.path.expanduser(override)
    path = os.path.expanduser(os.path.join("~", ".codex", "auth.json"))
    c_dir = codex_dir or os.environ.get("KANJO_CODEX_DIR")
    if c_dir:
        for p in c_dir.split(os.pathsep):
            parent_auth = os.path.join(os.path.dirname(os.path.expanduser(p)), "auth.json")
            if os.path.isfile(parent_auth):
                return parent_auth
            cand = os.path.join(os.path.expanduser(p), "auth.json")
            if os.path.isfile(cand):
                return cand
    return path


def _decode_jwt_payload(token: str) -> Optional[dict]:
    try:
        parts = token.split(".")
        if len(parts) < 2:
            return None
        payload_b64 = parts[1]
        rem = len(payload_b64) % 4
        if rem > 0:
            payload_b64 += "=" * (4 - rem)
        raw = base64.urlsafe_b64decode(payload_b64.encode("utf-8")).decode("utf-8")
        obj = json.loads(raw)
        return obj if isinstance(obj, dict) else None
    except Exception:
        return None


def _codex_account(codex_dir: Optional[str] = None) -> Optional[dict]:
    try:
        path = _codex_auth_path(codex_dir)
        data = _load(path)
        if not isinstance(data, dict):
            return None
        tokens = data.get("tokens") if isinstance(data.get("tokens"), dict) else data
        if not isinstance(tokens, dict):
            return None
        id_token = tokens.get("id_token") or tokens.get("idToken")
        if not isinstance(id_token, str) or not id_token.strip():
            return None
        payload = _decode_jwt_payload(id_token.strip())
        if not isinstance(payload, dict):
            return None
        email = payload.get("email")
        if not isinstance(email, str) or not email.strip():
            return None
        return {"email": email.strip(), "name": None}
    except Exception:
        return None


def _grok_auth_path() -> str:
    override = os.environ.get("KANJO_GROK_AUTH")
    if override:
        return os.path.expanduser(override)
    grok_dir = os.environ.get("KANJO_GROK_DIR") or os.environ.get("GROK_HOME")
    if grok_dir:
        path = os.path.join(os.path.expanduser(grok_dir), "auth.json")
        if os.path.isfile(path):
            return path
        cand = os.path.expanduser(grok_dir)
        if os.path.isfile(cand):
            return cand
    return os.path.expanduser(os.path.join("~", ".grok", "auth.json"))


def _grok_account() -> Optional[dict]:
    try:
        path = _grok_auth_path()
        data = _load(path)
        if not isinstance(data, dict):
            return None
        email = None
        name = None
        if "email" in data and isinstance(data["email"], str) and data["email"].strip():
            email = data["email"].strip()
            raw_name = data.get("first_name")
            name = raw_name.strip() if isinstance(raw_name, str) and raw_name.strip() else None
        else:
            for entry in data.values():
                if isinstance(entry, dict) and "email" in entry:
                    raw_email = entry.get("email")
                    if isinstance(raw_email, str) and raw_email.strip():
                        email = raw_email.strip()
                        raw_name = entry.get("first_name")
                        name = raw_name.strip() if isinstance(raw_name, str) and raw_name.strip() else None
                        break
        if not email:
            return None
        return {"email": email, "name": name}
    except Exception:
        return None


def _detect_account(agent: str, claude_config: Optional[str] = None) -> Optional[dict]:
    if agent == "claude":
        return _claude_account(claude_config)
    if agent == "codex":
        return _codex_account()
    if agent == "grok":
        return _grok_account()
    return None


def resolve_antigravity_account_plan(spec: Optional[dict]) -> Optional[dict]:
    """Resolve one per-account Antigravity plan config entry into contract fields."""
    if not isinstance(spec, dict):
        return None
    raw_plan = spec.get("plan")
    if not isinstance(raw_plan, str) or not raw_plan.strip():
        return None
    raw_plan = raw_plan.strip()
    if raw_plan.lower() == "none":
        return None
    plan_key, plan_label, price = _resolve("antigravity", raw_plan, spec.get("monthly_price_usd"))
    return {
        "plan": plan_key,
        "plan_label": plan_label,
        "monthly_price_usd": None if price is None else round(float(price), 4),
    }


def _aggregate_antigravity_accounts(antigravity_accounts: Optional[Dict[str, dict]]) -> Optional[dict]:
    """Sum configured per-account Antigravity plans into a single subscription summary."""
    if not isinstance(antigravity_accounts, dict) or not antigravity_accounts:
        return None
    counts: Dict[str, int] = {}
    max_price: Dict[str, float] = {}
    distinct_keys = set()
    total_price = 0.0
    priced_count = 0
    for spec in antigravity_accounts.values():
        resolved = resolve_antigravity_account_plan(spec)
        if not resolved:
            continue
        priced_count += 1
        distinct_keys.add(resolved["plan"])
        label = resolved["plan_label"]
        price = float(resolved["monthly_price_usd"] or 0.0)
        total_price += price
        counts[label] = counts.get(label, 0) + 1
        if label not in max_price or price > max_price[label]:
            max_price[label] = price
    if priced_count == 0:
        return None
    ordered = sorted(counts.keys(), key=lambda lbl: (-max_price.get(lbl, 0.0), lbl))
    parts = [f"{lbl} \u00d7{counts[lbl]}" if counts[lbl] > 1 else lbl for lbl in ordered]
    plan_key = next(iter(distinct_keys)) if len(distinct_keys) == 1 else "multi"
    return {
        "plan": plan_key,
        "plan_label": " + ".join(parts),
        "monthly_price_usd": round(total_price, 4),
        "accounts_priced": priced_count,
    }


def subscriptions(manual: Optional[Dict[str, dict]] = None, directory: Optional[str] = None,
                  claude_config: Optional[str] = None, now=None,
                  timezone_name: Optional[str] = None,
                  antigravity_accounts: Optional[Dict[str, dict]] = None) -> Dict[str, dict]:
    """agent -> contract ``subscriptions`` entry. ``manual`` is ``Config.subscriptions``.

    Agents with no detected or manual plan are absent. Manual wins per field.
    ``manual[agent]["plan"] == "none"`` suppresses the agent entirely: it stays absent
    even when a detection source or attribution.toml would otherwise produce it.
    """
    now_dt = _as_utc(now)
    tz_name = timezone_name or local_timezone_name()
    directory = directory or tokei_dir()
    manual = manual or {}
    suppressed = {str(agent) for agent, spec in manual.items() if _is_suppressed(spec)}
    out: Dict[str, dict] = {}
    try:
        detected = _detect_claude(claude_config, now_dt, tz_name)
    except Exception:  # unexpected config shape: skip it, never break the export
        detected = None
    if detected:
        out["claude"] = detected
    try:
        detected = _detect_codex(directory, now_dt, tz_name)
    except Exception:
        detected = None
    if detected:
        out["codex"] = detected
    try:
        detected = _detect_grok(directory, now_dt, tz_name)
    except Exception:
        detected = None
    if detected:
        out["grok"] = detected
    if "antigravity" not in out:
        try:
            from .quota_fetch import get_cached_plan
            agy_plan = get_cached_plan("antigravity")
            if agy_plan:
                plan, label, price = _resolve("antigravity", agy_plan, None)
                out["antigravity"] = _finish(plan, label, price, None, "rolling_30d", False, "detected", now_dt, tz_name)
        except Exception:
            pass
    if "codex" not in out:
        try:
            from .quota_fetch import get_cached_plan
            codex_plan = get_cached_plan("codex")
            if codex_plan:
                plan, label, price = _resolve("codex", codex_plan, None)
                out["codex"] = _finish(plan, label, price, None, "rolling_30d", False, "detected", now_dt, tz_name)
        except Exception:
            pass
    if "grok" not in out:
        try:
            from .quota_fetch import get_cached_plan
            grok_plan = get_cached_plan("grok")
            if grok_plan:
                plan, label, price = _resolve("grok", grok_plan, None)
                out["grok"] = _finish(plan, label, price, None, "rolling_30d", False, "detected", now_dt, tz_name)
        except Exception:
            pass
    for agent, spec in manual.items():
        if str(agent) in suppressed:
            continue
        entry = _from_manual(str(agent), spec, now_dt, tz_name, out.get(str(agent)))
        if entry:
            out[str(agent)] = entry
    # 墓碑挡掉检测源和 attribution.toml 重建出来的条目。逐账号套餐在下面再算：
    # 那是比墓碑更晚的显式选择，用户删完之后重新给某个账号选套餐应当能把订阅带回来。
    for agent in suppressed:
        out.pop(agent, None)
    agy_agg = _aggregate_antigravity_accounts(antigravity_accounts)
    if agy_agg is not None:
        existing = out.get("antigravity")
        if existing:
            merged = dict(existing)
            merged["plan"] = agy_agg["plan"]
            merged["plan_label"] = agy_agg["plan_label"]
            merged["monthly_price_usd"] = agy_agg["monthly_price_usd"]
            merged["accounts_priced"] = agy_agg["accounts_priced"]
            merged["source"] = "manual"
            out["antigravity"] = merged
        else:
            agy_manual = (manual or {}).get("antigravity") or {}
            anchor = agy_manual.get("anchor_day")
            cycle_source = "manual" if "anchor_day" in agy_manual else "rolling_30d"
            extra = agy_manual.get("extra_usage_enabled", False)
            entry = _finish(
                agy_agg["plan"],
                agy_agg["plan_label"],
                agy_agg["monthly_price_usd"],
                anchor,
                cycle_source,
                extra,
                "manual",
                now_dt,
                tz_name,
            )
            entry["accounts_priced"] = agy_agg["accounts_priced"]
            if isinstance(agy_manual.get("account"), dict):
                entry["account"] = agy_manual["account"]
            out["antigravity"] = entry
    for agent, entry in out.items():
        if "account" not in entry:
            acc = _detect_account(agent, claude_config=claude_config)
            if acc:
                entry["account"] = acc
    return {agent: out[agent] for agent in sorted(out)}
