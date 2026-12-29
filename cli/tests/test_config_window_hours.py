"""A quota window length outside a year is a config error, not a crash while the report is built."""
import unittest

from kanjo.config import ConfigError, _quota_windows


class WindowHoursTest(unittest.TestCase):
    def _hours(self, value):
        spec = {"weekly_resets_at": "2026-12-29T00:00:00Z", "weekly_window_hours": value}
        return _quota_windows({"antigravity": spec})["antigravity"]["weekly_window_hours"]

    def test_usual_lengths(self):
        for value in (1, 168, 168.0, 744, 8784):
            self.assertEqual(self._hours(value), int(value))

    def test_impossible_lengths(self):
        for value in (0, -1, 1.5, 8785, 10 ** 8, 10 ** 400, float("inf"), float("nan"), True, "168", None):
            with self.subTest(value=str(value)[:12]), self.assertRaisesRegex(ConfigError, "from 1 to 8784"):
                self._hours(value)


if __name__ == "__main__":
    unittest.main()
