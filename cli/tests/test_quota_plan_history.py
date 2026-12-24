"""Claude Desktop's plan-usage-history.json: percentages without reset times (CONTRACT.md §2)."""
import json
import os
import shutil
import tempfile
import unittest
from datetime import datetime, timezone
from unittest import mock

from kanjo import export, quota, quota_claude_cache

NOW = datetime(2026, 11, 21, 12, 0, tzinfo=timezone.utc).timestamp()
HOUR = 3600


def sample(age_hours, five=10, seven=40):
    return {"t": int((NOW - age_hours * HOUR) * 1000), "org": "org", "u": {"fh": five, "sd": seven}}


class PlanHistoryCase(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.path = os.path.join(self.dir, "plan-usage-history.json")

    def write(self, *samples):
        with open(self.path, "w", encoding="utf-8") as handle:
            json.dump({"version": 2, "samples": list(samples)}, handle)

    def read(self):
        return quota_claude_cache.read_claude_plan_history(NOW, paths=[self.path])


class ReadTest(PlanHistoryCase):
    def test_newest_sample_wins_whatever_the_order(self):
        self.write(sample(1, 20, 71), sample(50, 1, 2), sample(3, 5, 60))
        seen = self.read()
        self.assertEqual(seen["weekly_used_percent"], 71.0)
        self.assertEqual(seen["five_hour_used_percent"], 20.0)
        self.assertEqual(seen["observed_at"], "2026-11-21T11:00:00Z")

    def test_five_hour_figure_expires_after_five_hours(self):
        self.write(sample(6, 90, 33))
        seen = self.read()
        self.assertIsNone(seen["five_hour_used_percent"])
        self.assertEqual(seen["weekly_used_percent"], 33.0)

    def test_week_old_and_future_samples_are_ignored(self):
        self.write(sample(8 * 24), sample(-2))
        self.assertIsNone(self.read())

    def test_malformed_input_is_ignored(self):
        self.write({"t": True, "u": {"sd": 1}}, {"t": 1e300, "u": {"sd": 1}}, {"t": "x"},
                   {"t": int(NOW * 1000), "u": {"sd": "9"}}, 7)
        self.assertIsNone(self.read())
        for raw in (b"", b"[1,2]", b'{"samples": 3}', b"\xff\xfe"):
            with open(self.path, "wb") as handle:
                handle.write(raw)
            self.assertIsNone(self.read(), raw)
        self.assertIsNone(quota_claude_cache.read_claude_plan_history(NOW, paths=[self.path + ".none"]))

    def test_test_isolation_never_reaches_the_real_app(self):
        with mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.dir}):
            os.environ.pop("KANJO_CLAUDE_USAGE_HISTORY", None)
            self.assertEqual(quota_claude_cache.plan_history_paths(), [])


class QuotaWindowsTest(PlanHistoryCase):
    def windows(self, fetched=None, manual=None):
        env = {"KANJO_CLAUDE_USAGE_HISTORY": self.path}
        with mock.patch.dict(os.environ, env), \
                mock.patch("kanjo.quota_fetch.fetch_all_quotas", return_value=fetched or {}), \
                mock.patch("kanjo.quota._claude_cached_at", return_value=NOW - 24 * HOUR):
            return quota.quota_windows(manual, now=NOW)

    def test_alone_it_gives_a_percent_only_entry(self):
        self.write(sample(1, 20, 71))
        entry = self.windows()["claude"]
        self.assertEqual(entry["source"], "desktop")
        self.assertIsNone(entry["weekly_resets_at"])
        self.assertEqual(entry["weekly_used_percent"], 71.0)
        self.assertEqual(entry["five_hour_used_percent"], 20.0)
        self.assertEqual(entry["observed_at"], "2026-11-21T11:00:00Z")

    def test_no_file_means_no_claude_entry(self):
        self.assertNotIn("claude", self.windows())

    def test_percent_only_entry_stays_out_of_family_and_mobile(self):
        self.write(sample(1))
        windows = self.windows()
        self.assertEqual(export.private_quota_windows(windows), {})
        self.assertEqual(export.private_quota_windows(windows, family=True), {})

    def test_manual_reset_time_gains_the_percentages(self):
        self.write(sample(1, 20, 71))
        entry = self.windows(manual={"claude": {"weekly_resets_at": NOW + 48 * HOUR}})["claude"]
        self.assertEqual(entry["source"], "manual")
        self.assertEqual(entry["weekly_resets_at"], "2026-11-23T12:00:00Z")
        self.assertEqual(entry["weekly_used_percent"], 71.0)
        self.assertEqual(entry["five_hour_used_percent"], 20.0)
        self.assertEqual(entry["five_hour_window_hours"], 5)

    def test_reading_from_the_previous_week_is_not_applied(self):
        self.write(sample(72, 20, 95))
        entry = self.windows(manual={"claude": {"weekly_resets_at": NOW + 6 * 24 * HOUR}})["claude"]
        self.assertIsNone(entry["weekly_used_percent"])
        self.assertNotIn("observed_at", entry)

    def live(self, source, weekly):
        return {"claude": {"weekly_resets_at": "2026-11-23T12:00:00Z", "weekly_window_hours": 168,
                           "weekly_used_percent": weekly, "five_hour_resets_at": None,
                           "five_hour_window_hours": 5, "five_hour_used_percent": None,
                           "_source": source}}

    def test_live_entry_is_left_alone(self):
        self.write(sample(1, 20, 71))
        entry = self.windows(fetched=self.live("live", 12))["claude"]
        self.assertEqual((entry["source"], entry["weekly_used_percent"]), ("live", 12.0))
        self.assertNotIn("observed_at", entry)

    def test_newer_reading_replaces_a_stale_cached_percentage(self):
        self.write(sample(1, 20, 71))
        entry = self.windows(fetched=self.live("cache", 12))["claude"]
        self.assertEqual(entry["weekly_used_percent"], 71.0)

    def test_older_reading_keeps_the_cached_percentage(self):
        self.write(sample(48, 20, 71))
        entry = self.windows(fetched=self.live("cache", 80))["claude"]
        self.assertEqual(entry["weekly_used_percent"], 80.0)


if __name__ == "__main__":
    unittest.main()
