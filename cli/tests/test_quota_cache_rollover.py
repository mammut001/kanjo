"""A cached provider payload must not show usage from a window that has already reset.

The live parsers (parse_codex_usage, parse_claude_usage, parse_antigravity_summary) clear
used_percent when a reset has passed, and roll a periodic weekly reset forward by its
period. Entries read back from quota_cache.json must follow the same rule.
"""
import json
import os
import shutil
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from unittest import mock

from kanjo import quota, quota_fetch

NOW = datetime(2026, 11, 21, 12, 0, tzinfo=timezone.utc)


def iso(dt: datetime) -> str:
    return dt.strftime("%Y-%m-%dT%H:%M:%SZ")


class CachedRolloverTest(unittest.TestCase):
    def setUp(self):
        self.data_dir = tempfile.mkdtemp(prefix="kanjo-rollover-")
        self.addCleanup(shutil.rmtree, self.data_dir, ignore_errors=True)
        env = mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.data_dir})
        env.start()
        self.addCleanup(env.stop)

    def write_cache(self, fetched_at: datetime, codex: dict):
        doc = {
            "version": quota_fetch.CACHE_VERSION,
            "fetched_at": fetched_at.timestamp(),
            "providers": {"codex": codex},
            "provider_fetched_at": {"codex": fetched_at.timestamp()},
        }
        with open(quota_fetch.quota_cache_path(), "w", encoding="utf-8") as handle:
            json.dump(doc, handle)

    def codex_entry(self):
        return {
            "weekly_resets_at": iso(NOW - timedelta(days=2)),
            "weekly_window_hours": 168,
            "weekly_used_percent": 80.0,
            "five_hour_resets_at": iso(NOW - timedelta(hours=1)),
            "five_hour_window_hours": 5,
            "five_hour_used_percent": 60.0,
            "extra_windows": [
                {"id": "ended", "title": "Ended", "used_percent": 42.0,
                 "resets_at": iso(NOW - timedelta(hours=1)), "window_hours": 5},
                {"id": "active", "title": "Active", "used_percent": 30.0,
                 "resets_at": iso(NOW + timedelta(days=1)), "window_hours": 168},
            ],
            "source": "live",
        }

    def test_fetch_all_quotas_from_cache_clears_ended_windows(self):
        # Cache 3 days old: weekly reset 2 days ago, 5-hour reset 1 hour ago.
        self.write_cache(NOW - timedelta(days=3), self.codex_entry())
        out = quota_fetch.fetch_all_quotas(now=NOW.timestamp(), no_network=True)
        codex = out["codex"]
        self.assertEqual(codex["_source"], "cache")
        # Ended weekly window: usage cleared, reset rolled forward one period.
        self.assertIsNone(codex["weekly_used_percent"])
        self.assertEqual(codex["weekly_resets_at"], iso(NOW + timedelta(days=5)))
        # Ended 5-hour window (no periodic reset to roll to): usage and reset cleared.
        self.assertIsNone(codex["five_hour_used_percent"])
        self.assertIsNone(codex["five_hour_resets_at"])
        # Extra windows follow the same rule.
        extras = {w["id"]: w for w in codex["extra_windows"]}
        self.assertIsNone(extras["ended"]["used_percent"])
        self.assertIsNone(extras["ended"]["resets_at"])
        self.assertEqual(extras["active"]["used_percent"], 30.0)
        self.assertEqual(extras["active"]["resets_at"], iso(NOW + timedelta(days=1)))

    def test_fresh_cache_inside_ttl_clears_a_window_that_just_reset(self):
        # Fetched a minute ago, but the 5-hour window reset a minute ago too.
        entry = self.codex_entry()
        entry["five_hour_resets_at"] = iso(NOW - timedelta(minutes=1))
        self.write_cache(NOW - timedelta(seconds=60), entry)
        codex = quota_fetch.fetch_all_quotas(now=NOW.timestamp(), no_network=True)["codex"]
        self.assertIsNone(codex["five_hour_used_percent"])
        self.assertIsNone(codex["five_hour_resets_at"])

    def test_disk_cache_keeps_the_fetched_payload(self):
        self.write_cache(NOW - timedelta(days=3), self.codex_entry())
        quota_fetch.fetch_all_quotas(now=NOW.timestamp(), no_network=True)
        with open(quota_fetch.quota_cache_path(), encoding="utf-8") as handle:
            stored = json.load(handle)["providers"]["codex"]
        self.assertEqual(stored["weekly_used_percent"], 80.0)
        self.assertEqual(stored["five_hour_used_percent"], 60.0)

    def test_contract_quota_windows_never_show_pre_reset_extra_usage(self):
        self.write_cache(NOW - timedelta(days=3), self.codex_entry())
        entry = quota.quota_windows(now=NOW.timestamp(), no_network=True)["codex"]
        self.assertEqual(entry["source"], "cache")
        self.assertIsNone(entry["weekly_used_percent"])
        self.assertIsNone(entry["five_hour_used_percent"])
        extras = {w["id"]: w for w in entry["extra_windows"]}
        self.assertIsNone(extras["ended"]["used_percent"])

    def test_contract_quota_windows_drop_absolute_counts_from_ended_windows(self):
        # Copilot-style entries carry absolute counts next to the percentages. Once the
        # weekly / extra window has reset, last period's counts must not be published even
        # though the reset is rolled forward into the future.
        entry = self.codex_entry()
        entry["weekly_used"] = 80
        entry["weekly_limit"] = 100
        entry["weekly_unit"] = "requests"
        entry["extra_windows"][0]["used"] = 42
        entry["extra_windows"][1]["used"] = 30
        self.write_cache(NOW - timedelta(days=3), entry)
        out = quota.quota_windows(now=NOW.timestamp(), no_network=True)["codex"]
        self.assertIsNone(out.get("weekly_used"))
        self.assertEqual(out["weekly_limit"], 100.0)
        self.assertEqual(out["weekly_resets_at"], iso(NOW + timedelta(days=5)))
        extras = {w["id"]: w for w in out["extra_windows"]}
        self.assertIsNone(extras["ended"]["used"])
        self.assertIsNone(extras["ended"]["used_percent"])
        # The window still running keeps its count.
        self.assertEqual(extras["active"]["used"], 30)
        self.assertEqual(extras["active"]["used_percent"], 30.0)


if __name__ == "__main__":
    unittest.main()
