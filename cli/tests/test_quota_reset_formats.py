"""Reset times are read the same on every Python, whatever their number of decimals.

``datetime.fromisoformat`` before Python 3.11 only takes 3 or 6 fractional digits and
``+HH:MM`` offsets; services also send other forms.
"""

import unittest

from kanjo import quota_claude_cache, quota_fetch

NOW = 1795780800.0  # 2026-11-27T12:00:00Z
RESET = "2026-12-01T00:00:00Z"
FORMS = ["2026-12-01T00:00:00Z", "2026-12-01T00:00:00.5Z", "2026-12-01T00:00:00.12345Z",
         "2026-12-01T00:00:00.123456789Z", "2026-12-01T00:00:00+0000", "2026-12-01T02:00:00.25+02:00"]


class ResetFormatTests(unittest.TestCase):
    def test_grok(self):
        for text in FORMS:
            with self.subTest(text):
                out = quota_fetch.parse_grok_usage(
                    {"config": {"currentPeriod": {"end": text}, "creditUsagePercent": 12}}, NOW)
                self.assertEqual((out["weekly_resets_at"], out["weekly_used_percent"]), (RESET, 12.0))

    def test_claude(self):
        for text in FORMS:
            with self.subTest(text):
                out = quota_fetch.parse_claude_usage(
                    {"seven_day": {"utilization": 30, "resets_at": text},
                     "seven_day_opus": {"utilization": 5, "resets_at": text}}, NOW)
                self.assertEqual(out["weekly_resets_at"], RESET)
                self.assertEqual(out["extra_windows"][0]["resets_at"], RESET)

    def test_antigravity_server_and_command_line(self):
        for text in FORMS:
            with self.subTest(text):
                bucket = {"window": "weekly", "remainingFraction": 0.25, "resetTime": text}
                served = quota_fetch.parse_antigravity_summary(
                    {"groups": [{"displayName": "Gemini Models", "buckets": [bucket]}]}, NOW)
                printed = quota_fetch._parse_antigravity_cli_usage(
                    "Gemini Models\tWeekly Limit Remaining\t25%\t" + text, NOW)
                for out in (served, printed):
                    self.assertEqual((out["weekly_resets_at"], out["weekly_used_percent"]), (RESET, 75.0))

    def test_a_time_without_a_zone_is_utc(self):
        self.assertEqual(quota_fetch._timestamp("2026-12-01T00:00:00"), quota_fetch._timestamp(RESET))
        self.assertEqual(quota_claude_cache.parse_iso("2026-12-01T00:00:00"), quota_fetch._timestamp(RESET))

    def test_unreadable_times_are_still_none(self):
        for bad in (None, "", "soon", [], "2026-13-01T00:00:00Z"):
            self.assertIsNone(quota_fetch._timestamp(bad), bad)


if __name__ == "__main__":
    unittest.main()
