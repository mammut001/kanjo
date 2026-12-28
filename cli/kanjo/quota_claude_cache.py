"""Fallbacks that read what the Claude Desktop app left on disk.

* its Chromium HTTP cache: cached Anthropic /usage responses (5-hour and 7-day
  utilization with reset times);
* ``plan-usage-history.json`` (Windows): utilization samples without reset times,
  for installs whose HTTP cache cannot be read.
"""

from __future__ import annotations

import glob
import json
import math
import os
import stat
import subprocess
import time
import zlib
from datetime import datetime, timezone
from typing import List, Optional

DEFAULT_CLAUDE_CACHE_DIR = os.path.expanduser(
    os.path.join("~", "Library", "Application Support", "Claude", "Cache", "Cache_Data")
)
MAX_CACHE_FILES_SCANNED = 120
MAX_HEADER_FILES_SCANNED = 5000
MAX_HEADER_SCAN_FILE_SIZE = 65536
MAX_CACHE_FILE_SIZE = 2 * 1024 * 1024  # 2 MB
MAX_CACHE_AGE_SECONDS = 7 * 86400       # 7 days
ZSTD_MAGIC = b"\x28\xb5\x2f\xfd"
GZIP_MAGIC = b"\x1f\x8b"
PLAN_HISTORY_NAME = "plan-usage-history.json"
MAX_PLAN_HISTORY_SIZE = 1024 * 1024
FIVE_HOUR_SECONDS = 5 * 3600


def default_cache_dir() -> str:
    """Claude Desktop's Chromium cache: ``%APPDATA%\\Claude`` on Windows."""
    from . import winsupport
    if winsupport.is_windows():
        return winsupport.join(winsupport.app_support_dir("Claude"), "Cache", "Cache_Data")
    return DEFAULT_CLAUDE_CACHE_DIR


def _pct(value) -> Optional[float]:
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        return None
    return round(min(max(float(value), 0.0), 100.0), 1)


def _percentage(value) -> Optional[float]:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    val = float(value)
    if not math.isfinite(val) or val < 0:
        return None
    return _pct(val)


def _iso_utc(ts: Optional[float]) -> Optional[str]:
    if ts is None or not math.isfinite(ts):
        return None
    try:
        return datetime.fromtimestamp(ts, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    except (OverflowError, OSError, ValueError):  # e.g. year 10000 on Windows
        return None


def _parse_iso(text: Optional[str]) -> Optional[float]:
    if not isinstance(text, str) or not text.strip():
        return None
    raw = text.strip().replace("Z", "+00:00")
    try:
        return datetime.fromisoformat(raw).timestamp()
    except (OverflowError, OSError, ValueError, TypeError):
        return None


def _decompress_payload(data: bytes) -> Optional[bytes]:
    """Try to decompress gzip, zstandard, brotli, or deflate streams."""
    # 1. Gzip
    if GZIP_MAGIC in data:
        pos = data.find(GZIP_MAGIC)
        try:
            d = zlib.decompressobj(16 + zlib.MAX_WBITS)
            decomp = d.decompress(data[pos:])
            if decomp:
                return decomp
        except Exception:
            pass
        try:
            import gzip
            return gzip.decompress(data[pos:])
        except Exception:
            pass

    # 2. Zstandard
    if ZSTD_MAGIC in data:
        pos = data.find(ZSTD_MAGIC)
        # Try Python zstandard module
        try:
            import zstandard
            dctx = zstandard.ZstdDecompressor()
            try:
                return dctx.decompress(data[pos:], max_output_size=MAX_CACHE_FILE_SIZE * 10)
            except Exception:
                decomp = dctx.decompressobj().decompress(data[pos:])
                if decomp:
                    return decomp
        except Exception:
            pass

        # Try external zstd CLI via pipe (in-memory only, no disk writes)
        from . import winsupport
        zstd_bin = winsupport.which("zstd")
        if not zstd_bin:
            for candidate in ("/opt/homebrew/bin/zstd", "/usr/local/bin/zstd", "/usr/bin/zstd"):
                if os.path.isfile(candidate) and os.access(candidate, os.X_OK):
                    zstd_bin = candidate
                    break
        if zstd_bin:
            try:
                res = subprocess.run(
                    [zstd_bin, "-d", "-c", "-q"],
                    input=data[pos:],
                    capture_output=True,
                    timeout=1,
                    check=False,
                    creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
                )
                if res.stdout:
                    return res.stdout
            except Exception:
                pass

    # 3. Brotli
    try:
        import brotli
        return brotli.decompress(data)
    except Exception:
        pass

    # 4. Deflate (zlib)
    try:
        d = zlib.decompressobj()
        decomp = d.decompress(data)
        if decomp:
            return decomp
    except Exception:
        pass

    return None


def _extract_usage_json(raw: bytes) -> Optional[dict]:
    """Find and parse a JSON object in bytes containing five_hour and/or seven_day."""
    if b"five_hour" not in raw and b"seven_day" not in raw:
        return None

    # Fast path: outer braces
    first_brace = raw.find(b"{")
    last_brace = raw.rfind(b"}")
    if first_brace != -1 and last_brace > first_brace:
        try:
            cand = json.loads(raw[first_brace : last_brace + 1].decode("utf-8", errors="replace"))
            if isinstance(cand, dict) and ("five_hour" in cand or "seven_day" in cand):
                return cand
        except Exception:
            pass

    # Try a bounded number of object starts close to each usage key.
    decoder = json.JSONDecoder()
    for keyword in (b"five_hour", b"seven_day"):
        pos = raw.find(keyword)
        if pos == -1:
            continue
        start = max(0, pos - 65536)
        text = raw[start : min(len(raw), pos + 65536)].decode("utf-8", errors="replace")
        key_pos = text.find(keyword.decode("ascii"))
        idx = key_pos
        for _ in range(64):
            idx = text.rfind("{", 0, idx)
            if idx == -1:
                break
            try:
                cand, _ = decoder.raw_decode(text, idx)
                if isinstance(cand, dict) and ("five_hour" in cand or "seven_day" in cand):
                    return cand
            except (ValueError, RecursionError):
                pass

    return None


def _parse_usage_payload(payload: dict, now: float) -> Optional[dict]:
    """Map usage JSON to Kanjo claude quota window dict, filtering expired payloads."""
    if not isinstance(payload, dict):
        return None
    if "usage" in payload and isinstance(payload["usage"], dict):
        payload = payload["usage"]
    elif "data" in payload and isinstance(payload["data"], dict):
        payload = payload["data"]

    seven = payload.get("seven_day") or {}
    five = payload.get("five_hour") or {}
    if not isinstance(seven, dict) and not isinstance(five, dict):
        return None

    seven_reset = _parse_iso(seven.get("resets_at")) if isinstance(seven, dict) else None
    five_reset = _parse_iso(five.get("resets_at")) if isinstance(five, dict) else None

    # Ignore any payload whose resets_at is already in the past (<= now)
    weekly_active = seven_reset is not None and seven_reset > now
    five_active = five_reset is not None and five_reset > now

    if not weekly_active and not five_active:
        return None
    if not weekly_active:
        return None

    weekly_iso = _iso_utc(seven_reset)
    if weekly_iso is None:
        # A reset time we cannot format (out of range) makes the payload unusable here,
        # so the caller falls through to the next source instead of failing.
        return None
    sec_pct = _percentage(seven.get("utilization")) if isinstance(seven, dict) else None
    pri_pct = _percentage(five.get("utilization")) if five_active and isinstance(five, dict) else None
    five_iso = _iso_utc(five_reset) if five_active else None
    if five_iso is None:
        pri_pct = None

    out = {
        "weekly_resets_at": weekly_iso,
        "weekly_window_hours": 168,
        "weekly_used_percent": sec_pct,
        "five_hour_resets_at": five_iso,
        "five_hour_window_hours": 5,
        "five_hour_used_percent": pri_pct,
        "source": "live",
    }
    try:
        from .quota_fetch import extract_claude_extra_windows
        extras = extract_claude_extra_windows(payload, now=now)
        if extras:
            out["extra_windows"] = extras
    except Exception:
        pass
    return out


def plan_history_paths() -> List[str]:
    """Claude Desktop's ``plan-usage-history.json`` candidates (Windows only).

    The packaged (MSIX) app moved its user data to
    ``%LOCALAPPDATA%\\Claude-Data\\<package>``; earlier packaged and classic installs
    keep it in a ``Claude`` folder. Empty on other platforms (macOS reads live usage
    through the Keychain) and under the ``KANJO_DATA_DIR`` test isolation.
    ``KANJO_CLAUDE_USAGE_HISTORY`` names one file instead.
    """
    explicit = os.environ.get("KANJO_CLAUDE_USAGE_HISTORY")
    if explicit:
        return [os.path.expanduser(explicit)]
    if os.environ.get("KANJO_DATA_DIR"):
        return []
    from . import winsupport
    if not winsupport.is_windows():
        return []
    local = glob.escape(winsupport.local_app_data() or "")
    patterns = [
        winsupport.join(local, "Claude-Data", "*", PLAN_HISTORY_NAME),
        winsupport.join(local, "Packages", "Claude_*", "LocalCache", "Roaming", "Claude",
                        PLAN_HISTORY_NAME),
        winsupport.join(glob.escape(winsupport.app_support_dir("Claude")), PLAN_HISTORY_NAME),
    ]
    return [path for pattern in patterns for path in sorted(glob.glob(pattern))]


def read_claude_plan_history(now: float, paths: Optional[List[str]] = None) -> Optional[dict]:
    """The newest plan-usage reading Claude Desktop recorded, or None.

    A sample is ``{"t": <epoch ms>, "u": {"fh": <5-hour %>, "sd": <7-day %>}}``. The
    file carries no reset times, so the result is percentages and when they were
    read. A 5-hour figure older than five hours describes a window that is over, and
    a reading older than a week says nothing about the current one. Never raises.
    """
    best = None
    for path in paths if paths is not None else plan_history_paths():
        try:
            if os.path.getsize(path) > MAX_PLAN_HISTORY_SIZE:
                continue
            with open(path, "r", encoding="utf-8") as handle:
                samples = json.load(handle).get("samples")
        except (OSError, ValueError, AttributeError, RecursionError):
            continue
        for sample in samples if isinstance(samples, list) else []:
            if not isinstance(sample, dict):
                continue
            stamp, used = sample.get("t"), sample.get("u")
            if isinstance(stamp, bool) or not isinstance(stamp, (int, float)) or not isinstance(used, dict):
                continue
            if not 0 < stamp < 1e14:  # also rules out NaN and infinities
                continue
            seen_at = stamp / 1000.0
            if seen_at > now + 300 or now - seen_at > MAX_CACHE_AGE_SECONDS:
                continue
            weekly = _percentage(used.get("sd"))
            five = _percentage(used.get("fh")) if now - seen_at < FIVE_HOUR_SECONDS else None
            if weekly is None and five is None:
                continue
            if best is None or seen_at > best[0]:
                best = (seen_at, weekly, five)
    if best is None:
        return None
    seen_at, weekly, five = best
    return {
        "observed_ts": seen_at,
        "observed_at": _iso_utc(seen_at),
        "weekly_used_percent": weekly,
        "five_hour_used_percent": five,
    }


def scan_claude_desktop_cache(now: float, cache_dir: Optional[str] = None) -> Optional[dict]:
    """Scan Claude Desktop Chromium HTTP cache for recent usage responses.

    Bound by MAX_CACHE_AGE_SECONDS, MAX_CACHE_FILE_SIZE, and MAX_CACHE_FILES_SCANNED.
    Strictly read-only; never raises.
    """
    if not cache_dir:
        cache_dir = os.environ.get("KANJO_CLAUDE_CACHE_DIR")
    if not cache_dir:
        # ``KANJO_DATA_DIR`` is the test-isolation signal used by the log roots.
        # Do not fall through to the real Claude Desktop cache in that case.
        if os.environ.get("KANJO_DATA_DIR"):
            return None
        cache_dir = default_cache_dir()
    cache_dir = os.path.expanduser(cache_dir)

    try:
        if not os.path.isdir(cache_dir):
            return None
    except OSError:
        return None

    # Cutoff: files modified within the last 7 days (relative to now or current time)
    ref_time = now if now is not None else time.time()
    cutoff = ref_time - MAX_CACHE_AGE_SECONDS

    candidates = []
    try:
        with os.scandir(cache_dir) as it:
            for entry in it:
                if entry.name.startswith(".") or entry.name.startswith("index"):
                    continue
                try:
                    st = entry.stat()
                    if not stat.S_ISREG(st.st_mode):
                        continue
                    if st.st_size <= 0 or st.st_size > MAX_CACHE_FILE_SIZE:
                        continue
                    # Check age: modified within last 7 days of reference time or system time
                    if st.st_mtime < cutoff and st.st_mtime < time.time() - MAX_CACHE_AGE_SECONDS:
                        continue
                    candidates.append((st.st_mtime, entry.path, st.st_size))
                except OSError:
                    continue
    except OSError:
        return None

    # Sort newest-first
    candidates.sort(key=lambda x: (x[0], x[1]), reverse=True)
    primary = candidates[:MAX_CACHE_FILES_SCANNED]

    def _try_parse_file(path: str) -> Optional[dict]:
        try:
            with open(path, "rb") as f:
                data = f.read()
        except OSError:
            return None
        if not data:
            return None
        if (
            b"/usage" not in data
            and b"five_hour" not in data
            and b"seven_day" not in data
            and GZIP_MAGIC not in data
            and ZSTD_MAGIC not in data
        ):
            return None
        payload = _extract_usage_json(data)
        if not payload:
            decomp = _decompress_payload(data)
            if decomp:
                payload = _extract_usage_json(decomp)
        if payload:
            return _parse_usage_payload(payload, now=now)
        return None

    for _, path, _ in primary:
        result = _try_parse_file(path)
        if result:
            return result

    # Fast header scan beyond top 120 small cache files (Chromium URL key lives in first 512 bytes)
    for _, path, sz in candidates[MAX_CACHE_FILES_SCANNED:MAX_HEADER_FILES_SCANNED]:
        if sz > MAX_HEADER_SCAN_FILE_SIZE:
            continue
        try:
            with open(path, "rb") as f:
                head = f.read(512)
        except OSError:
            continue
        if b"/usage" not in head:
            continue
        result = _try_parse_file(path)
        if result:
            return result

    return None
