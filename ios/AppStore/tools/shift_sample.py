#!/usr/bin/env python3
"""Moves the dates of a sample-snapshot.json to today, with live quota windows, for App Store captures.

  python3 shift_sample.py <sample-snapshot.json>      # rewrites the file in place

The app now moves the sample's dates itself every time it loads them, and the reset times that
show up in screenshots come from ios/Shared/SampleSnapshotShifter.swift. capture.sh still runs
this script on a copy of the built .app only; the sample data in the repo stays as it is.
"""
import json
import re
import sys
from datetime import date, datetime, timedelta, timezone
from zoneinfo import ZoneInfo

DAY = re.compile(r"^\d{4}-\d{2}-\d{2}$")
STAMP = re.compile(r"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$")
FMT = "%Y-%m-%dT%H:%M:%SZ"

# Time left until each window resets. 5-hour windows must stay under 5 hours.
WEEKLY = {
    "claude": timedelta(days=2, hours=14, minutes=30),
    "codex": timedelta(days=3, hours=8, minutes=30),
    "grok": timedelta(days=4, hours=2, minutes=30),
    "copilot": timedelta(days=12, hours=6, minutes=30),
    "antigravity": timedelta(days=4, hours=6, minutes=30),
}
FIVE_HOUR = {
    "claude": timedelta(hours=3, minutes=40),
    "codex": timedelta(hours=4, minutes=20),
    "antigravity": timedelta(hours=2, minutes=50),
}

path = sys.argv[1]
with open(path, encoding="utf-8") as f:
    data = json.load(f)

tz = ZoneInfo(data.get("timezone") or "UTC")
now = datetime.now(timezone.utc).replace(microsecond=0)
generated = datetime.strptime(data["generated_at"], FMT).replace(tzinfo=timezone.utc)
delta = timedelta(days=(now.astimezone(tz).date() - generated.astimezone(tz).date()).days)


def shift(o):
    if isinstance(o, dict):
        return {(shift(k) if DAY.match(k) else k): shift(v) for k, v in o.items()}
    if isinstance(o, list):
        return [shift(v) for v in o]
    if isinstance(o, str):
        if DAY.match(o):
            return (date.fromisoformat(o) + delta).isoformat()
        if STAMP.match(o):
            return (datetime.strptime(o, FMT) + delta).strftime(FMT)
    return o


data = shift(data)
stamp = lambda t: t.strftime(FMT)
data["generated_at"] = stamp(now)
for balance in data.get("provider_balances") or []:
    balance["fetched_at"] = stamp(now)
for agent, w in (data.get("quota_windows") or {}).items():
    week = now + WEEKLY.get(agent, timedelta(days=3))
    five = now + FIVE_HOUR.get(agent, timedelta(hours=3))
    w["weekly_resets_at"] = stamp(week)
    if w.get("five_hour_window_hours"):
        w["five_hour_resets_at"] = stamp(five)
    for extra in w.get("extra_windows") or []:
        extra["resets_at"] = stamp(five if extra.get("window_hours") == 5 else week)
        # The app localizes these two titles by the ids real snapshots use.
        extra["id"] = {"antigravity-3p-weekly": "3p-weekly", "antigravity-3p-5h": "3p-5h"}.get(extra["id"], extra["id"])
for sub in (data.get("subscriptions") or {}).values():
    sub["cycle_start"] = stamp(now - timedelta(days=18))
    sub["cycle_end"] = stamp(now + timedelta(days=12))

with open(path, "w", encoding="utf-8") as f:
    json.dump(data, f, ensure_ascii=False)
print(f"sample dates moved by {delta.days} days; generated_at {data['generated_at']}")
