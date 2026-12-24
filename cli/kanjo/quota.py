"""Quota windows for CONTRACT.md ``quota_windows`` (best effort).

Sources, per agent, highest priority first:

1. ``[quota_windows.<agent>]`` in the user config (``source: "manual"``),
   either ``weekly_reset = "tue 05:00"`` or ``weekly_resets_at = <ISO 8601>``.
2. Kanjo's own quota fetcher (:mod:`kanjo.quota_fetch`): ``source: "live"`` when the
   provider was contacted during this run, ``source: "cache"`` when the entry comes
   from Kanjo's cache in ``~/.local/share/kanjo/quota_cache.json``:
   - Antigravity: local LanguageServerService on 127.0.0.1 (Gemini 5h/weekly +
     Claude/GPT group as ``extra_windows``).
   - Codex: ChatGPT usage API (5h and weekly).
   - Claude: Anthropic OAuth usage API via Keychain credentials (5h and weekly).
   - Grok: Grok billing API via ``~/.grok/auth.json`` (weekly).
3. Claude only, Windows only: Claude Desktop's ``plan-usage-history.json``. It has
   percentages and no reset times, so it fills gaps in the entries above and, with
   no other entry, yields a ``source: "desktop"`` one without ``weekly_resets_at``.

Anything missing or malformed just leaves that agent out; this module never raises.

Past periodic reset points are advanced by whole windows; past 5-hour resets
become null. The used percent of a window that already ended
is null too: the cache only knows the old window. ``five_hour_window_hours`` stays set
for an ended 5-hour window (null only when the agent has none), so the UI can say so.
"""

from __future__ import annotations

from datetime import datetime, timedelta
import math
import time
from typing import Dict, Optional, Tuple

from .sources.base import iso_utc, local_timezone_name, local_zone, parse_iso

DEFAULT_WEEKLY_HOURS = 168

WEEKDAYS = {
    "mon": 0, "monday": 0,
    "tue": 1, "tues": 1, "tuesday": 1,
    "wed": 2, "wednesday": 2,
    "thu": 3, "thur": 3, "thurs": 3, "thursday": 3,
    "fri": 4, "friday": 4,
    "sat": 5, "saturday": 5,
    "sun": 6, "sunday": 6,
}
WEEKDAY_NAMES = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"]


def parse_weekly_reset(value: str, where: str = "weekly_reset") -> Tuple[str, int, int, int]:
    """Parse 'tue 05:00' -> (normalized_str, weekday_idx, hour, minute)."""
    if not isinstance(value, str):
        raise ValueError(f"{where} must be a string like 'tue 05:00'")
    parts = value.strip().split()
    if len(parts) != 2:
        raise ValueError(f"{where} must be '<weekday> <HH:MM>' (e.g. 'tue 05:00')")
    w_part = parts[0].lower()
    if w_part not in WEEKDAYS:
        raise ValueError(f"{where}: unknown weekday {parts[0]!r}")
    weekday_idx = WEEKDAYS[w_part]
    t_sub = parts[1].split(":")
    if len(t_sub) != 2:
        raise ValueError(f"{where}: invalid time {parts[1]!r} (use HH:MM)")
    try:
        hour = int(t_sub[0])
        minute = int(t_sub[1])
    except ValueError:
        raise ValueError(f"{where}: invalid time {parts[1]!r} (use HH:MM)")
    if not (0 <= hour <= 23 and 0 <= minute <= 59):
        raise ValueError(f"{where}: time {parts[1]!r} out of range (hour 0-23, minute 0-59)")
    normalized = f"{WEEKDAY_NAMES[weekday_idx]} {hour:02d}:{minute:02d}"
    return normalized, weekday_idx, hour, minute


def next_occurrence(weekly_reset: str, now: float, tz_name: Optional[str] = None) -> float:
    """Next occurrence of weekly_reset ('tue 05:00') strictly after now, in tz_name."""
    tz = local_zone(tz_name)
    now_dt = datetime.fromtimestamp(now, tz=tz)
    _, target_weekday, hour, minute = parse_weekly_reset(weekly_reset)

    candidate = datetime(now_dt.year, now_dt.month, now_dt.day, hour, minute, tzinfo=tz)
    days_ahead = (target_weekday - now_dt.weekday()) % 7
    if days_ahead == 0 and candidate.timestamp() <= now:
        days_ahead = 7

    target_date = now_dt.date() + timedelta(days=days_ahead)
    target_dt = datetime(target_date.year, target_date.month, target_date.day, hour, minute, tzinfo=tz)
    return target_dt.timestamp()


def _pct(value) -> Optional[float]:
    """Used percent 0-100 (0 allowed, clamped); None when missing or malformed."""
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        return None
    return round(min(max(float(value), 0.0), 100.0), 1)


def window(weekly: float, hours: int, five: Optional[float], source: str, now: float,
           weekly_pct=None, five_pct=None, five_hours: Optional[float] = None) -> dict:
    period = hours * 3600
    if weekly <= now:
        weekly += period * (math.floor((now - weekly) / period) + 1)
        weekly_pct = None  # the cached usage belongs to a window that already ended
    if five is not None and five <= now:
        five = None
    if five is None:
        five_pct = None  # five_hours stays: the agent has a 5-hour window, it just ended
    return {
        "weekly_resets_at": iso_utc(weekly),
        "weekly_window_hours": int(hours),
        "weekly_used_percent": _pct(weekly_pct),
        "five_hour_resets_at": iso_utc(five),
        "five_hour_window_hours": int(round(five_hours)) if five_hours else None,
        "five_hour_used_percent": _pct(five_pct),
        "source": source,
    }


def quota_windows(manual: Optional[Dict[str, dict]] = None,
                  now: Optional[float] = None, timezone_name: Optional[str] = None,
                  no_network: bool = False) -> Dict[str, dict]:
    """agent -> contract ``quota_windows`` entry. ``manual`` is ``Config.quota_windows``."""
    now = time.time() if now is None else now
    tz_name = timezone_name or local_timezone_name()
    out: Dict[str, dict] = {}

    # 1. Kanjo's own fetch: live when the provider answered, cache when it did not
    try:
        from .quota_fetch import fetch_all_quotas
        fetched = fetch_all_quotas(now=now, no_network=no_network)
        for agent, entry in (fetched or {}).items():
            if isinstance(entry, dict) and entry:
                contract_entry = {
                    "weekly_resets_at": entry.get("weekly_resets_at"),
                    "weekly_window_hours": entry.get("weekly_window_hours", DEFAULT_WEEKLY_HOURS),
                    "weekly_used_percent": entry.get("weekly_used_percent"),
                    "five_hour_resets_at": entry.get("five_hour_resets_at"),
                    "five_hour_window_hours": entry.get("five_hour_window_hours"),
                    "five_hour_used_percent": entry.get("five_hour_used_percent"),
                    "source": entry.get("_source") or "live",
                }
                for opt_num in ("weekly_used", "weekly_limit"):
                    val = entry.get(opt_num)
                    if not isinstance(val, bool) and isinstance(val, (int, float)) and math.isfinite(float(val)):
                        contract_entry[opt_num] = float(val)
                if isinstance(entry.get("weekly_unit"), str) and entry["weekly_unit"].strip():
                    contract_entry["weekly_unit"] = entry["weekly_unit"].strip()
                if "extra_windows" in entry and entry["extra_windows"]:
                    contract_entry["extra_windows"] = entry["extra_windows"]
                from .quota_fetch import _timestamp
                for prefix in ("weekly", "five_hour"):
                    key = prefix + "_resets_at"
                    ts = _timestamp(contract_entry[key])
                    pct_key = prefix + "_used_percent"
                    expired = ts is not None and ts <= now
                    if expired:
                        contract_entry[pct_key] = None
                        if prefix == "weekly" and "weekly_used" in contract_entry:
                            contract_entry["weekly_used"] = None
                        hours = contract_entry.get("weekly_window_hours")
                        if prefix == "weekly" and isinstance(hours, (int, float)) and not isinstance(hours, bool) and math.isfinite(hours) and hours > 0:
                            period = hours * 3600
                            ts += period * (math.floor((now - ts) / period) + 1)
                        else:
                            ts = None
                    contract_entry[key] = iso_utc(ts) if ts is not None else None
                    pct_val = _pct(contract_entry[pct_key])
                    if contract_entry[key]:
                        contract_entry[pct_key] = pct_val
                    elif not expired and pct_val == 0.0:
                        # Fresh unstarted window (0% used, reset timer not started yet).
                        contract_entry[pct_key] = 0.0
                    else:
                        contract_entry[pct_key] = None
                    if prefix == "weekly" and not contract_entry[key] and "weekly_used" in contract_entry:
                        contract_entry["weekly_used"] = None
                if not contract_entry["weekly_resets_at"]:
                    # CONTRACT.md §2: weekly_resets_at is a required ISO string. A provider that
                    # reports no weekly reset (idle week, primary-only account) yields no entry.
                    continue
                if "extra_windows" in contract_entry:
                    cleaned = []
                    for extra in contract_entry["extra_windows"]:
                        if not isinstance(extra, dict):
                            continue
                        extra = dict(extra)
                        ts = _timestamp(extra.get("resets_at"))
                        expired = ts is not None and ts <= now
                        if expired:
                            extra["used_percent"] = None
                            if "used" in extra:
                                extra["used"] = None
                            hours = extra.get("window_hours")
                            if isinstance(hours, (int, float)) and not isinstance(hours, bool) and math.isfinite(hours) and hours > 0 and hours != 5:
                                period = hours * 3600
                                ts += period * (math.floor((now - ts) / period) + 1)
                            else:
                                ts = None
                        extra["resets_at"] = iso_utc(ts) if ts is not None else None
                        ex_pct = _pct(extra.get("used_percent"))
                        if extra["resets_at"]:
                            extra["used_percent"] = ex_pct
                        elif not expired and ex_pct == 0.0:
                            extra["used_percent"] = 0.0
                        else:
                            extra["used_percent"] = None
                        if not extra["resets_at"] and "used" in extra:
                            extra["used"] = None
                        cleaned.append(extra)
                    contract_entry["extra_windows"] = cleaned
                out[agent] = contract_entry
    except Exception:
        pass

    # 2. Manual config (highest priority)
    for agent, spec in (manual or {}).items():
        try:
            if "weekly_reset" in spec:
                weekly = next_occurrence(spec["weekly_reset"], now, tz_name)
            elif "weekly_resets_at" in spec:
                weekly = spec["weekly_resets_at"]
            else:
                continue
            hours = spec.get("weekly_window_hours", DEFAULT_WEEKLY_HOURS)
            out[agent] = window(weekly, hours, spec.get("five_hour_resets_at"), "manual", now,
                                 five_hours=5 if spec.get("five_hour_resets_at") is not None else None)
        except (ValueError, OverflowError, OSError):
            continue

    # 3. Claude Desktop's own record of plan usage (Windows): percentages without
    #    reset times. It fills what the sources above left blank.
    try:
        from .quota_claude_cache import read_claude_plan_history
        seen = read_claude_plan_history(now)
        if seen:
            out["claude"] = with_plan_history(out.get("claude"), seen, _claude_cached_at())
    except Exception:
        pass
    return {agent: out[agent] for agent in sorted(out) if is_publishable(out[agent])}


def with_plan_history(entry: Optional[dict], seen: dict, cached_at: Optional[float] = None) -> dict:
    """``entry`` completed from Claude Desktop's plan history (CONTRACT.md §2).

    Without an entry the result is percent-only (``source: "desktop"``, no reset
    times). A live entry is left alone. A manual entry, or a cached one, takes the
    percentages read inside its current windows: into blanks, and over cached
    values that are older than the reading.
    """
    if entry is None:
        return {
            "weekly_resets_at": None,
            "weekly_window_hours": DEFAULT_WEEKLY_HOURS,
            "weekly_used_percent": seen["weekly_used_percent"],
            "five_hour_resets_at": None,
            "five_hour_window_hours": 5,
            "five_hour_used_percent": seen["five_hour_used_percent"],
            "source": "desktop",
            "observed_at": seen["observed_at"],
        }
    if entry.get("source") == "live":
        return entry
    taken = seen["observed_ts"]
    newer = entry.get("source") == "cache" and cached_at is not None and taken > cached_at
    merged = dict(entry)
    for prefix, hours in (("weekly", entry.get("weekly_window_hours") or DEFAULT_WEEKLY_HOURS),
                          ("five_hour", 5)):
        key = prefix + "_used_percent"
        value = seen[key]
        reset = parse_iso(entry.get(prefix + "_resets_at"))
        if value is None:
            continue
        if reset is None:
            # A manual weekly time says nothing about the 5-hour window, so the
            # recent reading stands on its own.
            if prefix != "five_hour" or entry.get("source") != "manual":
                continue
            merged["five_hour_window_hours"] = 5
        elif taken < reset - hours * 3600:
            continue
        if merged.get(key) is None or newer:
            merged[key] = value
            merged["observed_at"] = seen["observed_at"]
    return merged


def _claude_cached_at() -> Optional[float]:
    """When the Claude entry in Kanjo's quota cache was fetched."""
    try:
        from .quota_fetch import load_quota_cache
        value = ((load_quota_cache() or {}).get("provider_fetched_at") or {}).get("claude")
        return float(value) if isinstance(value, (int, float)) else None
    except Exception:
        return None


def has_weekly_reset(entry) -> bool:
    """True when ``entry`` carries an ISO ``weekly_resets_at`` (CONTRACT.md §2)."""
    return isinstance(entry, dict) and isinstance(entry.get("weekly_resets_at"), str) \
        and bool(entry["weekly_resets_at"])


def is_publishable(entry) -> bool:
    """CONTRACT.md §2: a local export entry needs ``weekly_resets_at``, except the
    percent-only reading from Claude Desktop's plan history."""
    return has_weekly_reset(entry) or (
        isinstance(entry, dict) and entry.get("source") == "desktop"
        and isinstance(entry.get("observed_at"), str))
