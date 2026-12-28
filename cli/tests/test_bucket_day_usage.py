"""Usage outside projects: the agent and day tables add up to the header total."""

import unittest
from datetime import datetime, timezone

from kanjo.tui.model import TimeRange, build_agent_detail, filter_report


def report(model_days=True):
    # One session from 26 Nov 01:00 to 27 Nov 11:00 UTC that did most of its work on the 26th.
    bucket = {
        "cost": 4.0, "tokens": {"total": 400}, "sessions": 1,
        "first_active": "2026-11-26", "last_active": "2026-11-27",
        "sessions_detail": [{
            "id": "s1", "agent": "codex", "label": "Codex",
            "started": "2026-11-26T01:00:00Z", "ended": "2026-11-27T11:00:00Z",
            "models": ["m"], "cost": 4.0, "tokens": {"total": 400}, "share": 1,
        }],
    }
    if model_days:
        bucket["by_model_by_day"] = [
            {"day": day, "model": "m", "agent": "codex", "cost": cost, "tokens": {"total": tokens}, "estimated": False}
            for day, cost, tokens in (("2026-11-26", 3.5, 350), ("2026-11-27", 0.5, 50))]
    empty = {"cost": 0, "tokens": {"total": 0}, "sessions": 0, "sessions_detail": []}
    return {
        "generated_at": "2026-11-27T12:00:00Z", "timezone": "UTC", "projects": [],
        "totals": {"cost": 4.0, "tokens": {"total": 400}, "sessions": 1},
        "buckets": {"unattributed": bucket, "excluded": empty, "parse_failed": {"sessions": 0}},
        "subscriptions": {"codex": {"plan": "p", "plan_label": "P", "monthly_price_usd": 1,
                                    "cycle_start": "2026-11-27T00:00:00Z", "cycle_end": "2026-12-27T00:00:00Z"}},
    }


NOW = datetime(2026, 11, 27, 12, tzinfo=timezone.utc)


class BucketDayUsageTests(unittest.TestCase):
    def test_tables_add_up_to_the_header(self):
        for model_days in (True, False):
            doc = report(model_days)
            for time_range in TimeRange:
                with self.subTest(range=time_range, model_days=model_days):
                    data = filter_report(doc, time_range, now=NOW)
                    for rows in (data.by_agent, data.by_day):
                        self.assertAlmostEqual(sum(r["cost"] for r in rows), data.total_cost)
                        self.assertEqual(sum(r["tokens"] for r in rows), data.total_tokens)
                    self.assertAlmostEqual(sum(s[2] for s in data.agent_shares), data.total_cost)

    def test_today_uses_the_recorded_day_not_the_session_length(self):
        data = filter_report(report(), TimeRange.TODAY, now=NOW)
        self.assertEqual([(r["agent"], r["cost"], r["tokens"], r["sessions"]) for r in data.by_agent],
                         [("codex", 0.5, 50, 1)])
        self.assertEqual(data.by_day, [{"day": "2026-11-27", "cost": 0.5, "tokens": 50}])
        everything = filter_report(report(), TimeRange.ALL, now=NOW)
        self.assertEqual([d["cost"] for d in everything.by_day], [0.5, 3.5])

    def test_subscription_multiplier(self):
        detail = build_agent_detail(report(), "codex", TimeRange.TODAY, now=NOW)
        self.assertEqual(detail.multiplier_str, "0.5×")


if __name__ == "__main__":
    unittest.main()
