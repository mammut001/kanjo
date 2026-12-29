"""Unit tests for the pure per-range aggregation (family_server.ranges)."""

from datetime import date, datetime, timedelta, timezone
import unittest
from zoneinfo import ZoneInfo

from family_server import ranges
from family_server.aggregate import merge_member_reports
from family_server.dashboard import compute_cycle_boundaries

TORONTO = ZoneInfo("America/Toronto")


def _day(period, tokens, cost=1.0, models=None, agent="antigravity", provider="google",
         inp=None, out=0, cache_read=0):
    """Daily Period; ``models`` is [(name, tokens, cost)] for top_models (may be partial)."""
    if models is None:
        models = [("gemini-3.8-pro", tokens, cost)]
    inp = tokens - out - cache_read if inp is None else inp
    tok = {"input": inp, "output": out, "cache_read": cache_read, "cache_write": 0, "total": tokens}
    return {
        "period": period,
        "first_day": period,
        "last_day": period,
        "tokens": tok,
        "cost_usd": cost,
        "by_provider": [{"provider": provider, "label": provider.capitalize(), "tokens": dict(tok),
                         "cost_usd": cost, "models": []}],
        "by_agent": [{"agent": agent, "label": agent, "tokens_total": tokens, "cost_usd": cost}],
        "top_models": [{"model": n, "provider": provider, "tokens_total": t, "cost_usd": c} for n, t, c in models],
    }


def _summary(days, months=None, all_time=None):
    return {"days": days, "weeks": [], "months": months or [], "all_time": all_time or {}}


def _member(mid, name, summary, devices=None):
    return {"id": mid, "name": name, "color": "#3b82f6", "summary": summary,
            "devices": devices if devices is not None else ([summary] if summary else [])}


def _build(members, today, anchor=None, tracking_start=None, pool=None, now=None):
    now = now or datetime(today.year, today.month, today.day, 17, 0, tzinfo=timezone.utc)
    return ranges.build_ranges(members, today=today, now=now,
                               cycle=compute_cycle_boundaries(anchor, today),
                               tracking_start=tracking_start, pool=pool, tz=TORONTO)


class RangeBoundsTests(unittest.TestCase):
    cycle = (date(2026, 10, 9), date(2026, 11, 9), date(2026, 12, 9))

    def test_week_starts_monday(self):
        for today in (date(2026, 11, 16), date(2026, 11, 19), date(2026, 11, 22)):
            with self.subTest(today=today):
                b = ranges.range_bounds("this_week", today, self.cycle)
                self.assertEqual((b["start"], b["end"]), (date(2026, 11, 16), date(2026, 11, 22)))
                lw = ranges.range_bounds("last_week", today, self.cycle)
                self.assertEqual((lw["start"], lw["end"]), (date(2026, 11, 9), date(2026, 11, 15)))
                # A finished week compares with the whole week before it.
                self.assertEqual(lw["prev"], (date(2026, 11, 2), date(2026, 11, 8)))
                self.assertEqual(lw["compare_mode"], "full")

    def test_in_progress_ranges_compare_same_elapsed_days(self):
        # This week on Monday: Monday vs last Monday only; on Thursday: Mon-Thu vs Mon-Thu.
        b = ranges.range_bounds("this_week", date(2026, 11, 16), self.cycle)
        self.assertEqual(b["prev"], (date(2026, 11, 9), date(2026, 11, 9)))
        self.assertEqual((b["compare_label"], b["compare_mode"]), ("较上周同期", "same_elapsed"))
        b = ranges.range_bounds("this_week", date(2026, 11, 19), self.cycle)
        self.assertEqual(b["prev"], (date(2026, 11, 9), date(2026, 11, 12)))
        # Cycle day 3 vs the first 3 days of the previous cycle.
        b = ranges.range_bounds("cycle", date(2026, 11, 11), self.cycle)
        self.assertEqual(b["prev"], (date(2026, 10, 9), date(2026, 10, 11)))
        self.assertEqual(b["compare_label"], "较上周期同期")
        # A shorter previous cycle (February) caps at its last day.
        cycle = compute_cycle_boundaries(1, date(2026, 3, 31))
        b = ranges.range_bounds("cycle", date(2026, 3, 31), cycle)
        self.assertEqual(b["prev"], (date(2026, 2, 1), date(2026, 2, 28)))
        # 7 / 30 days stay full-period comparisons.
        self.assertEqual(ranges.range_bounds("7d", date(2026, 11, 16), self.cycle)["compare_mode"], "full")

    def test_month_crossing(self):
        today = date(2026, 12, 2)  # Wednesday
        b = ranges.range_bounds("this_week", today, self.cycle)
        self.assertEqual((b["start"], b["end"]), (date(2026, 11, 30), date(2026, 12, 6)))
        b = ranges.range_bounds("30d", today, self.cycle)
        self.assertEqual((b["start"], b["end"]), (date(2026, 11, 3), date(2026, 12, 2)))
        self.assertEqual(b["prev"], (date(2026, 10, 4), date(2026, 11, 2)))
        b = ranges.range_bounds("7d", date(2027, 1, 3), self.cycle)
        self.assertEqual(b["start"], date(2026, 12, 28))

    def test_today_compares_with_yesterday_and_all_has_no_comparison(self):
        b = ranges.range_bounds("today", date(2026, 11, 1), self.cycle)
        self.assertEqual(b["prev"], (date(2026, 10, 31), date(2026, 10, 31)))
        self.assertEqual((b["compare_label"], b["compare_mode"]), ("昨天全天", "reference"))
        a = ranges.range_bounds("all", date(2026, 11, 1), self.cycle)
        self.assertIsNone(a["prev"])
        self.assertEqual(a["bucket"], "month")

    def test_cycle_uses_anchor_boundaries(self):
        cycle = compute_cycle_boundaries(9, date(2026, 11, 22))
        b = ranges.range_bounds("cycle", date(2026, 11, 22), cycle)
        self.assertEqual((b["start"], b["end"]), (date(2026, 11, 9), date(2026, 12, 8)))
        self.assertEqual(b["prev"], (date(2026, 10, 9), date(2026, 10, 22)))  # 14 elapsed days

    def test_dst_changes_use_local_dates(self):
        # 2026-11-01 04:30Z is 23:30 EST on Sunday Nov 1 (DST ended that morning).
        today = datetime(2026, 11, 2, 4, 30, tzinfo=timezone.utc).astimezone(TORONTO).date()
        self.assertEqual(today, date(2026, 11, 1))
        b = ranges.range_bounds("this_week", today, self.cycle)
        self.assertEqual((b["start"], b["end"]), (date(2026, 10, 26), date(2026, 11, 1)))
        # 2026-03-09 03:30Z is 23:30 EDT on Sunday Mar 8 (DST started that morning).
        today = datetime(2026, 3, 9, 3, 30, tzinfo=timezone.utc).astimezone(TORONTO).date()
        self.assertEqual(today, date(2026, 3, 8))
        b = ranges.range_bounds("this_week", today, self.cycle)
        self.assertEqual(b["start"], date(2026, 3, 2))
        b = ranges.range_bounds("7d", today, self.cycle)
        self.assertEqual(b["start"], date(2026, 3, 2))

    def test_since_reset_needs_a_reset_day(self):
        self.assertIsNone(ranges.range_bounds("since_reset", date(2026, 11, 22), self.cycle, None))
        b = ranges.range_bounds("since_reset", date(2026, 11, 22), self.cycle, date(2026, 11, 18))
        self.assertEqual((b["start"], b["end"]), (date(2026, 11, 18), date(2026, 11, 22)))
        # Same 5 days at the start of the previous quota week.
        self.assertEqual(b["prev"], (date(2026, 11, 11), date(2026, 11, 15)))
        self.assertEqual(b["compare_label"], "较上次重置同期")

    def test_parse_range_key(self):
        self.assertEqual(ranges.parse_range_key("last_week"), "last_week")
        self.assertEqual(ranges.parse_range_key(None), "this_week")
        self.assertEqual(ranges.parse_range_key("<script>"), "this_week")


class ResetDayTests(unittest.TestCase):
    def test_reset_day_is_local_day_of_last_reset(self):
        now = datetime(2026, 11, 22, 12, 0, tzinfo=timezone.utc)
        rs = ranges.last_reset_start(datetime(2026, 11, 25, 6, 24, tzinfo=timezone.utc), 168, now)
        self.assertEqual(rs, datetime(2026, 11, 18, 6, 24, tzinfo=timezone.utc))
        self.assertEqual(rs.astimezone(TORONTO).date(), date(2026, 11, 18))
        # 03:00Z is the previous evening in Toronto: the whole local start day counts.
        rs = ranges.last_reset_start(datetime(2026, 11, 25, 3, 0, tzinfo=timezone.utc), 168, now)
        self.assertEqual(rs.astimezone(TORONTO).date(), date(2026, 11, 17))

    def test_stale_reset_rolls_forward(self):
        now = datetime(2026, 11, 22, 12, 0, tzinfo=timezone.utc)
        rs = ranges.last_reset_start(datetime(2026, 11, 10, 3, 0, tzinfo=timezone.utc), 168, now)
        self.assertEqual(rs, datetime(2026, 11, 17, 3, 0, tzinfo=timezone.utc))
        self.assertIsNone(ranges.last_reset_start(None, 168, now))

    def test_since_reset_range_includes_whole_start_day(self):
        today = date(2026, 11, 22)
        now = datetime(2026, 11, 22, 17, 0, tzinfo=timezone.utc)
        pool = {"reset_start": datetime(2026, 11, 18, 3, 0, tzinfo=timezone.utc),  # Nov 17 22:00 local
                "window_hours": 168, "weekly_pct": 40.0}
        s = _summary([_day("2026-11-16", 1000), _day("2026-11-17", 2000), _day("2026-11-22", 4000)])
        r = _build([_member(1, "A", s)], today, pool=pool, now=now)["ranges"]["since_reset"]
        self.assertEqual(r["start"], "2026-11-17")
        self.assertEqual(r["total"]["tokens"]["total"], 6000)
        self.assertIn("按天近似", r["note"])
        keys = [i["key"] for i in r["insights"]]
        self.assertIn("projection", keys)


class AggregationTests(unittest.TestCase):
    today = date(2026, 11, 22)

    def test_multi_device_sum_and_device_split(self):
        def report(dev, days):
            return {"device_id": dev, "received_at": "2026-11-22T10:00:00Z",
                    "payload": {"device": {"id": dev, "name": dev}, "summary": _summary(days)}}
        mac = [_day("2026-11-20", 60000, 3.0), _day("2026-11-21", 1000, 0.1)]
        linux = [_day("2026-11-20", 40000, 2.0)]
        merged = merge_member_reports([report("1111222233334444", mac), report("aaaa5555bbbb6666", linux)])
        dev_summaries = [merge_member_reports([report("1111222233334444", mac)])["summary"],
                         merge_member_reports([report("aaaa5555bbbb6666", linux)])["summary"]]
        r = _build([_member(1, "A", merged["summary"], dev_summaries)], self.today)["ranges"]["this_week"]
        row = r["members"][0]
        self.assertEqual(row["tokens"], 101000)
        self.assertAlmostEqual(row["cost"], 5.1)
        self.assertEqual([d["tokens"] for d in row["devices"]], [61000, 40000])
        self.assertEqual(r["chart"]["totals"][4], 100000)  # Fri 11-20
        self.assertEqual(len(r["chart"]["buckets"]), 7)

    def test_member_without_data(self):
        s = _summary([_day("2026-11-20", 5000)])
        out = _build([_member(1, "A", s), _member(2, "Never", None)], self.today)["ranges"]
        for key in ranges.RANGE_ORDER:
            r = out[key]
            if r is None:
                continue
            with self.subTest(key=key):
                self.assertEqual(r["member_count"], 2)
                never = [m for m in r["members"] if m["id"] == 2][0]
                self.assertEqual(never["tokens"], 0)
                self.assertEqual(never["models"], [])
                self.assertEqual(never["devices"], [])
                self.assertEqual(r["members"][-1]["id"], 2)
        self.assertEqual(out["this_week"]["active_members"], 1)
        self.assertIsNone(out["since_reset"])  # no pool reset known

    def test_other_models_reconcile_with_total(self):
        days = [
            _day("2026-11-20", 10000, 2.0, models=[("m1", 6000, 1.0), ("m2", 1000, 0.2)]),
            _day("2026-11-21", 5000, 1.0, models=[("m1", 4000, 0.9)]),
        ]
        s2 = _summary([_day("2026-11-21", 3000, 0.5, models=[("m3", 2000, 0.3)])])
        r = _build([_member(1, "A", _summary(days)), _member(2, "B", s2)], self.today)["ranges"]["this_week"]
        self.assertEqual(r["total"]["tokens"]["total"], 18000)
        self.assertEqual(sum(m["tokens"] for m in r["models"]), 18000)
        other = r["models"][-1]
        self.assertTrue(other["other"])
        self.assertEqual(other["model"], "其他")
        self.assertEqual(other["tokens"], 18000 - 13000)
        self.assertAlmostEqual(sum(m["share"] for m in r["models"]), 100.0)
        m1 = [m for m in r["models"] if m["model"] == "m1"][0]
        self.assertEqual((m1["tokens"], m1["users"]), (10000, 1))
        a = [m for m in r["members"] if m["id"] == 1][0]
        self.assertEqual(sum(m["tokens"] for m in a["models"]), 15000)
        # Trend by model also reconciles per bucket.
        model_series = r["chart"]["model"]
        for i, total in enumerate(r["chart"]["totals"]):
            self.assertEqual(sum(s["values"][i] for s in model_series), total)

    def test_comparison_present_and_omitted(self):
        days = [_day("2026-11-10", 1000), _day("2026-11-17", 3000)]
        out = _build([_member(1, "A", _summary(days))], self.today)["ranges"]
        tw = out["this_week"]  # Sunday: the full 7 days on both sides
        self.assertEqual(tw["total"]["prev_tokens"], 1000)
        self.assertAlmostEqual(tw["total"]["change_pct"], 200.0)
        self.assertEqual(tw["compare_label"], "较上周同期")
        self.assertEqual(tw["members"][0]["prev_tokens"], 1000)
        self.assertIsNone(out["all"]["compare_label"])
        self.assertIsNone(out["all"]["total"]["prev_tokens"])

        # Previous period reaches past the 62-day daily window: no comparison at all.
        now = datetime(2026, 11, 22, 17, 0, tzinfo=timezone.utc)
        pool = {"reset_start": now - timedelta(days=40), "window_hours": 24 * 45, "weekly_pct": None}
        sr = _build([_member(1, "A", _summary(days))], self.today, pool=pool, now=now)["ranges"]["since_reset"]
        self.assertIsNone(sr["compare_label"])
        self.assertIsNone(sr["total"]["prev_tokens"])
        self.assertIsNone(sr["members"][0]["prev_tokens"])
        self.assertIsNone(sr["members"][0]["change_pct"])

        # Previous period starts before tracking_start: also omitted.
        out = _build([_member(1, "A", _summary(days))], self.today, tracking_start=date(2026, 11, 12))["ranges"]
        self.assertIsNone(out["this_week"]["compare_label"])
        self.assertEqual(out["this_week"]["total"]["tokens"]["total"], 3000)

    def test_monday_compares_with_last_monday_only(self):
        monday = date(2026, 11, 23)
        days = [_day("2026-11-16", 1000), _day("2026-11-17", 50000), _day("2026-11-23", 1500)]
        out = _build([_member(1, "A", _summary(days))], monday)["ranges"]
        tw = out["this_week"]
        self.assertEqual(tw["total"]["prev_tokens"], 1000)
        self.assertAlmostEqual(tw["total"]["change_pct"], 50.0)
        self.assertAlmostEqual(tw["members"][0]["change_pct"], 50.0)
        self.assertEqual(tw["elapsed_days"], 1)
        self.assertNotIn("peak", [i["key"] for i in tw["insights"]])
        # Last week is complete: compared with the whole week before.
        self.assertEqual(out["last_week"]["compare_mode"], "full")

    def test_today_shows_yesterday_as_reference_only(self):
        days = [_day("2026-11-21", 8000, 2.0), _day("2026-11-22", 2000, 0.5)]
        r = _build([_member(1, "A", _summary(days))], self.today)["ranges"]["today"]
        self.assertEqual(r["compare_mode"], "reference")
        self.assertEqual(r["compare_label"], "昨天全天")
        self.assertEqual(r["total"]["prev_tokens"], 8000)
        self.assertEqual(r["total"]["prev_cost"], 2.0)
        self.assertIsNone(r["total"]["change_pct"])
        self.assertIsNone(r["members"][0]["prev_tokens"])
        self.assertIsNone(r["members"][0]["change_pct"])

    def test_all_range_uses_all_time_and_monthly_trend(self):
        months = [
            {"period": "2026-10", "tokens": {"total": 7000}, "cost_usd": 1.0, "top_models": []},
            {"period": "2026-11", "tokens": {"total": 3000}, "cost_usd": 0.5, "top_models": []},
        ]
        all_time = {"period": "all", "first_day": "2026-10-05", "tokens": {"input": 10000, "total": 10000},
                    "cost_usd": 1.5, "top_models": [{"model": "m1", "tokens_total": 9000, "cost_usd": 1.2}]}
        s = _summary([_day("2026-11-17", 3000)], months=months, all_time=all_time)
        r = _build([_member(1, "A", s)], self.today)["ranges"]["all"]
        self.assertEqual(r["bucket"], "month")
        self.assertEqual(r["chart"]["buckets"], ["2026-10", "2026-11"])
        self.assertEqual(r["chart"]["totals"], [7000, 3000])
        self.assertEqual(r["total"]["tokens"]["total"], 10000)
        self.assertEqual([m["tokens"] for m in r["models"]], [9000, 1000])
        self.assertEqual(r["elapsed_days"], (self.today - date(2026, 10, 5)).days + 1)

    def test_all_range_honours_tracking_start(self):
        months = [{"period": "2026-10", "tokens": {"total": 7000}, "cost_usd": 1.0},
                  {"period": "2026-11", "tokens": {"total": 9000}, "cost_usd": 1.0}]
        days = [_day("2026-11-02", 4000), _day("2026-11-10", 5000)]
        s = _summary(days, months=months, all_time={"tokens": {"total": 16000}})
        r = _build([_member(1, "A", s)], self.today, tracking_start=date(2026, 11, 9))["ranges"]["all"]
        self.assertEqual(r["total"]["tokens"]["total"], 5000)
        self.assertEqual(r["chart"]["buckets"], ["2026-11"])
        self.assertIn("2026-11-09", r["note"])

    def test_all_range_says_when_the_start_month_is_counted_whole(self):
        months = [{"period": "2026-08", "tokens": {"total": 3000}, "cost_usd": 1.0, "first_day": "2026-08-03"},
                  {"period": "2026-11", "tokens": {"total": 9000}, "cost_usd": 1.0, "first_day": "2026-11-01"}]
        s = _summary([_day("2026-11-10", 9000)], months=months, all_time={"tokens": {"total": 12000}})
        r = _build([_member(1, "A", s)], self.today, tracking_start=date(2026, 8, 20))["ranges"]["all"]
        self.assertEqual(r["total"]["tokens"]["total"], 12000)
        self.assertEqual(r["start"], "2026-08-03")
        self.assertEqual(r["elapsed_days"], (self.today - date(2026, 8, 3)).days + 1)
        self.assertIn("2026 年 8 月只有整月数据", r["note"])
        # A start on the 1st, or a month without data, is exact.
        for start in (date(2026, 8, 1), date(2026, 7, 20)):
            r = _build([_member(1, "A", s)], self.today, tracking_start=start)["ranges"]["all"]
            self.assertNotIn("整月", r["note"])

    def test_insights_only_when_computable(self):
        s = _summary([_day("2026-11-20", 10000, 2.0, out=1000, cache_read=6000)])
        r = _build([_member(1, "A", s)], self.today)["ranges"]["this_week"]
        by_key = {i["key"]: i for i in r["insights"]}
        self.assertEqual(by_key["cache"]["value"], "66.7%")  # 6000 / (3000 + 6000)
        self.assertEqual(by_key["output"]["value"], "10.0%")
        self.assertEqual(by_key["peak"]["value"], "2026-11-20")
        self.assertEqual(by_key["top_member"]["value"], "A")
        self.assertNotIn("projection", by_key)  # no pool data
        empty = _build([_member(1, "A", _summary([]))], self.today)["ranges"]["today"]
        self.assertEqual(empty["insights"], [])
        self.assertIsNone(empty["peak"])

    def test_heatmap_covers_62_days(self):
        s = _summary([_day("2026-11-22", 500), _day("2026-09-22", 100), _day("2026-09-21", 999)])
        hm = _build([_member(1, "A", s)], self.today)["heatmap"]
        self.assertEqual(len(hm["days"]), 62)
        self.assertEqual(hm["days"][0], {"date": "2026-09-22", "tokens": 100, "cost": 1.0})
        self.assertEqual(hm["days"][-1]["tokens"], 500)
        self.assertEqual(hm["max"], 500)

    def test_provider_and_agent_brand_colors_models_and_members(self):
        from family_server.validation import validate_report_payload

        # Member 1: uses 2 agents with explicit by_agent.models across 2 devices (merged via aggregate)
        dev1_day = {
            "period": "2026-11-20", "first_day": "2026-11-20", "last_day": "2026-11-20",
            "tokens": {"input": 10000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 10000},
            "cost_usd": 3.0,
            "by_provider": [
                {
                    "provider": "anthropic", "label": "Anthropic",
                    "tokens": {"input": 7000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 7000},
                    "cost_usd": 2.0,
                    "models": [
                        {"model": "claude-sonnet-4", "tokens_total": 5000, "cost_usd": 1.4},
                        {"model": "claude-opus-4", "tokens_total": 2000, "cost_usd": 0.6},
                    ],
                },
                {
                    "provider": "openai", "label": "OpenAI",
                    "tokens": {"input": 3000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 3000},
                    "cost_usd": 1.0,
                    "models": [{"model": "gpt-5.4", "tokens_total": 3000, "cost_usd": 1.0}],
                },
            ],
            "by_agent": [
                {"agent": "claude", "label": "Claude Code", "tokens_total": 7000, "cost_usd": 2.0,
                 "models": ["claude-sonnet-4", "claude-opus-4"]},
                {"agent": "codex", "label": "Codex CLI", "tokens_total": 3000, "cost_usd": 1.0,
                 "models": ["gpt-5.4"]},
            ],
            "top_models": [
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 5000, "cost_usd": 1.4},
                {"model": "gpt-5.4", "provider": "openai", "tokens_total": 3000, "cost_usd": 1.0},
                {"model": "claude-opus-4", "provider": "anthropic", "tokens_total": 2000, "cost_usd": 0.6},
            ],
        }
        dev2_day = {
            "period": "2026-11-20", "first_day": "2026-11-20", "last_day": "2026-11-20",
            "tokens": {"input": 4000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 4000},
            "cost_usd": 1.2,
            "by_provider": [
                {
                    "provider": "anthropic", "label": "Anthropic",
                    "tokens": {"input": 4000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 4000},
                    "cost_usd": 1.2,
                    "models": [
                        {"model": "claude-sonnet-4", "tokens_total": 1000, "cost_usd": 0.3},
                        {"model": "claude-haiku-4", "tokens_total": 3000, "cost_usd": 0.9},
                    ],
                },
            ],
            "by_agent": [
                {"agent": "claude", "label": "Claude Code", "tokens_total": 4000, "cost_usd": 1.2,
                 "models": ["claude-sonnet-4", "claude-haiku-4"]},
            ],
            "top_models": [
                {"model": "claude-haiku-4", "provider": "anthropic", "tokens_total": 3000, "cost_usd": 0.9},
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 1000, "cost_usd": 0.3},
            ],
        }

        # Validate by_agent.models schema
        sample_payload = {
            "kind": "kanjo-family-report", "schema_version": 1,
            "generated_at": "2026-11-20T12:00:00Z", "timezone": "UTC", "generated_by": "kanjo 0.6.11",
            "summary": {"all_time": dev1_day, "months": [], "weeks": [], "days": [dev1_day]},
        }
        self.assertIsNone(validate_report_payload(sample_payload))
        bad_payload = {
            **sample_payload,
            "summary": {
                "all_time": {**dev1_day, "by_agent": [{"agent": "claude", "label": "Claude", "tokens_total": 1, "cost_usd": 0.0, "models": [123]}]},
                "months": [], "weeks": [], "days": [],
            },
        }
        self.assertIn("by_agent contains invalid models", validate_report_payload(bad_payload))

        merged_alice = merge_member_reports([
            {"device_id": "1111222233334444", "received_at": "2026-11-20T10:00:00Z",
             "payload": {"device": {"id": "1111222233334444", "name": "Mac"}, "summary": _summary([dev1_day])}},
            {"device_id": "aaaa5555bbbb6666", "received_at": "2026-11-20T11:00:00Z",
             "payload": {"device": {"id": "aaaa5555bbbb6666", "name": "Linux"}, "summary": _summary([dev2_day])}},
        ])
        # Merged by_agent dedupes models across devices (newest device first)
        merged_claude = [a for a in merged_alice["summary"]["days"][0]["by_agent"] if a["agent"] == "claude"][0]
        self.assertEqual(merged_claude["models"], ["claude-sonnet-4", "claude-haiku-4", "claude-opus-4"])

        # Member 2 (Bob): single agent (antigravity) WITHOUT explicit by_agent.models -> inferred!
        bob_summary = _summary([
            _day("2026-11-20", 8000, 2.0, models=[("gemini-3.8-pro", 6000, 1.5), ("gemini-3.8-flash", 2000, 0.5)],
                 agent="antigravity", provider="google"),
        ])
        # Member 3 (Carol): multi-agent day WITHOUT explicit by_agent.models -> no false inference, members populated
        carol_day = {
            "period": "2026-11-20", "first_day": "2026-11-20", "last_day": "2026-11-20",
            "tokens": {"input": 2500, "output": 0, "cache_read": 0, "cache_write": 0, "total": 2500},
            "cost_usd": 0.5,
            "by_provider": [
                {"provider": "xai", "label": "xAI",
                 "tokens": {"input": 1500, "output": 0, "cache_read": 0, "cache_write": 0, "total": 1500},
                 "cost_usd": 0.3, "models": [{"model": "grok-4.7", "tokens_total": 1500, "cost_usd": 0.3}]},
                {"provider": "custom_vendor", "label": "Custom",
                 "tokens": {"input": 1000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 1000},
                 "cost_usd": 0.2, "models": []},
            ],
            "by_agent": [
                {"agent": "grok", "label": "Grok CLI", "tokens_total": 1500, "cost_usd": 0.3},
                {"agent": "custom_agent", "label": "Custom Agent", "tokens_total": 1000, "cost_usd": 0.2},
            ],
            "top_models": [{"model": "grok-4.7", "provider": "xai", "tokens_total": 1500, "cost_usd": 0.3}],
        }
        r = _build([
            _member(1, "Alice", merged_alice["summary"]),
            _member(2, "Bob", bob_summary),
            _member(3, "Carol", _summary([carol_day])),
        ], self.today)["ranges"]["this_week"]

        prov_by_key = {p["key"]: p for p in r["providers"]}
        self.assertEqual(prov_by_key["anthropic"]["color"], "#d97706")
        self.assertEqual(prov_by_key["google"]["color"], "#3b82f6")
        self.assertEqual(prov_by_key["openai"]["color"], "#10b981")
        self.assertEqual(prov_by_key["xai"]["color"], "#8b5cf6")
        self.assertIn(prov_by_key["custom_vendor"]["color"], ranges.SERIES_PALETTE)
        self.assertEqual(prov_by_key["anthropic"]["models"], ["claude-sonnet-4", "claude-haiku-4", "claude-opus-4"])
        self.assertEqual(prov_by_key["anthropic"]["models_total"], 3)
        self.assertEqual(prov_by_key["google"]["models"], ["gemini-3.8-pro", "gemini-3.8-flash"])

        ag_by_key = {a["key"]: a for a in r["agents"]}
        self.assertEqual(ag_by_key["claude"]["color"], "#d97757")
        self.assertEqual(ag_by_key["antigravity"]["color"], "#7a6ad8")
        self.assertEqual(ag_by_key["codex"]["color"], "#3e79d6")
        self.assertEqual(ag_by_key["grok"]["color"], "#0c7e86")
        self.assertIn(ag_by_key["custom_agent"]["color"], ranges.SERIES_PALETTE)
        # Explicit models sorted by tokens desc
        self.assertEqual(ag_by_key["claude"]["models"], ["claude-sonnet-4", "claude-haiku-4", "claude-opus-4"])
        self.assertEqual(ag_by_key["claude"]["models_total"], 3)
        self.assertEqual(ag_by_key["claude"]["members"], ["Alice"])
        self.assertEqual(ag_by_key["claude"]["users"], 1)
        # Single-agent inferred models for Bob's Antigravity
        self.assertEqual(ag_by_key["antigravity"]["models"], ["gemini-3.8-pro", "gemini-3.8-flash"])
        self.assertEqual(ag_by_key["antigravity"]["models_total"], 2)
        self.assertEqual(ag_by_key["antigravity"]["members"], ["Bob"])
        # Multi-agent Carol without explicit by_agent.models -> no false model guess, members still present
        self.assertEqual(ag_by_key["grok"]["models"], [])
        self.assertEqual(ag_by_key["grok"]["members"], ["Carol"])
        self.assertEqual(ag_by_key["grok"]["users"], 1)

    def test_all_31_kanjo_agent_colors_labels_and_expanded_providers(self):
        expected_agents = {
            "claude": ("#d97757", "Claude Code"),
            "codex": ("#3e79d6", "Codex CLI"),
            "antigravity": ("#7a6ad8", "Antigravity"),
            "grok": ("#0c7e86", "Grok CLI"),
            "minimax": ("#d63a8a", "MiniMax"),
            "qwen": ("#082dff", "Qwen Code"),
            "commandcode": ("#2e1b9c", "Command Code"),
            "opencode": ("#b08a1e", "OpenCode"),
            "copilot": ("#1f883d", "Copilot CLI"),
            "pi": ("#c41e3a", "Pi"),
            "workbuddy": ("#b662ca", "WorkBuddy"),
            "workbuddy_ai": ("#005e52", "WorkBuddy Intl."),
            "grok_bot": ("#dc3c00", "Grok Bot"),
            "qoderwork": ("#823d44", "QoderWork"),
            "qodercli": ("#6e7f15", "Qoder CLI"),
            "qodercli_cn": ("#872b83", "Qoder CN"),
            "zcode": ("#3c5a31", "ZCode"),
            "kimicode": ("#985c26", "Kimi Code"),
            "musecode": ("#c77c80", "Muse Code"),
            "codebuddy": ("#00a097", "CodeBuddy"),
            "qoder_ide": ("#248bb2", "Qoder IDE"),
            "hermes": ("#a2a600", "Hermes"),
            "openclaw": ("#a8005c", "OpenClaw"),
            "devin": ("#006694", "Devin"),
            "mimocode": ("#c27c38", "MiMo Code"),
            "prime_agent": ("#8f32d0", "Prime Agent"),
            "omp": ("#005462", "OMP"),
            "deepseek_harness": ("#0044a0", "DeepSeek Harness"),
            "qwenwork": ("#00a06b", "QwenWork"),
            "trae": ("#22cc00", "Trae"),
            "trae_cn": ("#ff88cc", "Trae CN"),
        }
        self.assertEqual(len(expected_agents), 31)
        self.assertEqual(len(ranges.AGENT_COLORS), 31)
        self.assertEqual(len(ranges.AGENT_LABELS), 31)
        for key, (color, label) in expected_agents.items():
            with self.subTest(agent=key):
                self.assertEqual(ranges.AGENT_COLORS[key], color)
                self.assertEqual(ranges.agent_color(key.upper()), color)
                self.assertEqual(ranges.AGENT_LABELS[key], label)
                self.assertEqual(ranges.agent_label(key.upper()), label)
        self.assertEqual(ranges.agent_label("my_custom_agent"), "my_custom_agent")
        self.assertEqual(ranges.agent_label(""), "")

        expected_providers = {
            "zhipu", "glm", "alibaba", "bytedance", "volcengine", "mistral", "cohere",
            "meta", "groq", "perplexity", "together", "openrouter", "github", "cursor",
            "trae", "qoder", "google", "anthropic", "xai", "openai", "deepseek",
            "minimax", "qwen", "moonshot", "kimi", "other",
        }
        for prov in expected_providers:
            with self.subTest(provider=prov):
                self.assertIn(prov, ranges.PROVIDER_COLORS)
                self.assertRegex(ranges.provider_color(prov), r"^#[0-9a-f]{6}$")

    def test_member_by_provider_and_by_agent_day_and_all_ranges(self):
        def period(key, provs, agents, top_models):
            total = sum(p["tokens"]["total"] for p in provs)
            cost = round(sum(p["cost_usd"] for p in provs), 2)
            return {
                "period": key,
                "first_day": key if len(key) == 10 else f"{key}-01",
                "last_day": key if len(key) == 10 else f"{key}-28",
                "tokens": {"input": total, "output": 0, "cache_read": 0, "cache_write": 0, "total": total},
                "cost_usd": cost,
                "by_provider": provs,
                "by_agent": agents,
                "top_models": top_models,
            }

        def prov(key, label, tok, cost, models):
            return {
                "provider": key,
                "label": label,
                "tokens": {"input": tok, "output": 0, "cache_read": 0, "cache_write": 0, "total": tok},
                "cost_usd": cost,
                "models": [{"model": m, "tokens_total": t, "cost_usd": c} for m, t, c in models],
            }

        alice_d1 = period(
            "2026-11-18",
            [
                prov("anthropic", "Anthropic", 6000, 1.855, [("claude-sonnet-4", 4000, 1.205), ("claude-opus-4", 2000, 0.65)]),
                prov("openai", "OpenAI", 2000, 0.5, [("gpt-5.4", 2000, 0.5)]),
                prov("deepseek", "DeepSeek", 0, 0.0, []),  # zero -> excluded
            ],
            [
                {"agent": "claude", "label": "Claude Code", "tokens_total": 6000, "cost_usd": 1.855,
                 "models": ["claude-sonnet-4", "claude-opus-4"]},
                {"agent": "codex", "label": "Codex CLI", "tokens_total": 2000, "cost_usd": 0.5,
                 "models": ["gpt-5.4"]},
                {"agent": "grok", "label": "Grok CLI", "tokens_total": 0, "cost_usd": 0.0},  # zero -> excluded
            ],
            [
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 4000, "cost_usd": 1.205},
                {"model": "claude-opus-4", "provider": "anthropic", "tokens_total": 2000, "cost_usd": 0.65},
                {"model": "gpt-5.4", "provider": "openai", "tokens_total": 2000, "cost_usd": 0.5},
            ],
        )
        alice_d2 = period(
            "2026-11-20",
            [
                prov("anthropic", "Anthropic", 4000, 1.145, [("claude-sonnet-4", 4000, 1.145)]),
            ],
            [
                {"agent": "claude", "label": "Claude Code", "tokens_total": 4000, "cost_usd": 1.145,
                 "models": ["claude-sonnet-4"]},
            ],
            [
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 4000, "cost_usd": 1.145},
            ],
        )
        alice_oct = period(
            "2026-10",
            [prov("anthropic", "Anthropic", 5000, 1.5, [("claude-sonnet-4", 5000, 1.5)])],
            [{"agent": "claude", "label": "Claude Code", "tokens_total": 5000, "cost_usd": 1.5,
              "models": ["claude-sonnet-4"]}],
            [{"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 5000, "cost_usd": 1.5}],
        )
        alice_nov = period(
            "2026-11",
            [
                prov("anthropic", "Anthropic", 10000, 3.0, [("claude-sonnet-4", 8000, 2.35), ("claude-opus-4", 2000, 0.65)]),
                prov("openai", "OpenAI", 2000, 0.5, [("gpt-5.4", 2000, 0.5)]),
            ],
            [
                {"agent": "claude", "label": "Claude Code", "tokens_total": 10000, "cost_usd": 3.0,
                 "models": ["claude-sonnet-4", "claude-opus-4"]},
                {"agent": "codex", "label": "Codex CLI", "tokens_total": 2000, "cost_usd": 0.5,
                 "models": ["gpt-5.4"]},
            ],
            [
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 8000, "cost_usd": 2.35},
                {"model": "claude-opus-4", "provider": "anthropic", "tokens_total": 2000, "cost_usd": 0.65},
                {"model": "gpt-5.4", "provider": "openai", "tokens_total": 2000, "cost_usd": 0.5},
            ],
        )
        alice_all = period(
            "all",
            [
                prov("anthropic", "Anthropic", 15000, 4.5, [("claude-sonnet-4", 13000, 3.85), ("claude-opus-4", 2000, 0.65)]),
                prov("openai", "OpenAI", 2000, 0.5, [("gpt-5.4", 2000, 0.5)]),
            ],
            [
                {"agent": "claude", "label": "Claude Code", "tokens_total": 15000, "cost_usd": 4.5,
                 "models": ["claude-sonnet-4", "claude-opus-4"]},
                {"agent": "codex", "label": "Codex CLI", "tokens_total": 2000, "cost_usd": 0.5,
                 "models": ["gpt-5.4"]},
            ],
            [
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 13000, "cost_usd": 3.85},
                {"model": "claude-opus-4", "provider": "anthropic", "tokens_total": 2000, "cost_usd": 0.65},
                {"model": "gpt-5.4", "provider": "openai", "tokens_total": 2000, "cost_usd": 0.5},
            ],
        )

        # Bob: sole agent without explicit by_agent.models -> inferred; empty by_provider.models -> falls back to top_models
        bob_d1 = _day(
            "2026-11-19",
            5000,
            1.25,
            models=[("gemini-3.8-pro", 3500, 0.9), ("gemini-3.8-flash", 1500, 0.35)],
            agent="antigravity",
            provider="google",
        )
        bob_nov = period(
            "2026-11",
            [prov("google", "Google", 5000, 1.25, [])],
            [{"agent": "antigravity", "label": "Antigravity", "tokens_total": 5000, "cost_usd": 1.25}],
            [
                {"model": "gemini-3.8-pro", "provider": "google", "tokens_total": 3500, "cost_usd": 0.9},
                {"model": "gemini-3.8-flash", "provider": "google", "tokens_total": 1500, "cost_usd": 0.35},
            ],
        )

        out = _build(
            [
                {"id": 1, "name": "Alice", "color": "#3b82f6",
                 "summary": _summary([alice_d1, alice_d2], months=[alice_oct, alice_nov], all_time=alice_all),
                 "devices": []},
                {"id": 2, "name": "Bob", "color": "#10b981",
                 "summary": _summary([bob_d1], months=[bob_nov], all_time=bob_nov),
                 "devices": []},
                {"id": 3, "name": "Quiet", "color": "#f59e0b", "summary": None, "devices": []},
            ],
            self.today,
        )["ranges"]

        # Day range: this_week (Mon 2026-11-16 .. Sun 2026-11-22)
        tw = out["this_week"]
        buckets = tw["chart"]["buckets"]
        self.assertEqual(len(buckets), 7)
        tw_members = {m["id"]: m for m in tw["members"]}

        alice = tw_members[1]
        self.assertEqual(set(alice["by_provider"].keys()), {"anthropic", "openai"})
        self.assertEqual(set(alice["by_agent"].keys()), {"claude", "codex"})
        ap = alice["by_provider"]["anthropic"]
        self.assertEqual(ap["tokens"], 10000)
        self.assertEqual(ap["cost"], 3.0)
        self.assertEqual(len(ap["series"]), len(buckets))
        # Wed 11-18 is idx 2, Fri 11-20 is idx 4
        self.assertEqual(ap["series"], [0, 0, 6000, 0, 4000, 0, 0])
        self.assertEqual(sum(ap["series"]), ap["tokens"])
        self.assertEqual([m["model"] for m in ap["models"]], ["claude-sonnet-4", "claude-opus-4"])
        self.assertEqual(ap["models"][0]["provider"], "anthropic")
        self.assertEqual(ap["models"][0]["provider_color"], "#d97706")
        self.assertEqual(ap["models"][0]["tokens"], 8000)
        self.assertEqual(ap["models"][0]["cost"], 2.35)
        self.assertAlmostEqual(ap["models"][0]["share"], 80.0)
        self.assertAlmostEqual(ap["models"][1]["share"], 20.0)

        aa = alice["by_agent"]["claude"]
        self.assertEqual(aa["tokens"], 10000)
        self.assertEqual(aa["cost"], 3.0)
        self.assertEqual(aa["models"], ["claude-sonnet-4", "claude-opus-4"])
        self.assertEqual(aa["series"], [0, 0, 6000, 0, 4000, 0, 0])
        self.assertEqual(alice["by_agent"]["codex"]["series"], [0, 0, 2000, 0, 0, 0, 0])
        self.assertEqual(alice["by_agent"]["codex"]["models"], ["gpt-5.4"])

        bob = tw_members[2]
        self.assertEqual(bob["by_provider"]["google"]["tokens"], 5000)
        self.assertEqual(bob["by_provider"]["google"]["series"], [0, 0, 0, 5000, 0, 0, 0])
        self.assertEqual([m["model"] for m in bob["by_provider"]["google"]["models"]],
                         ["gemini-3.8-pro", "gemini-3.8-flash"])
        self.assertEqual(bob["by_provider"]["google"]["models"][0]["provider_color"], "#3b82f6")
        # Sole agent inferred models
        self.assertEqual(bob["by_agent"]["antigravity"]["models"], ["gemini-3.8-pro", "gemini-3.8-flash"])
        self.assertEqual(bob["by_agent"]["antigravity"]["series"], [0, 0, 0, 5000, 0, 0, 0])

        quiet = tw_members[3]
        self.assertEqual(quiet["by_provider"], {})
        self.assertEqual(quiet["by_agent"], {})

        # Monthly range: all
        ar = out["all"]
        self.assertEqual(ar["chart"]["buckets"], ["2026-10", "2026-11"])
        ar_members = {m["id"]: m for m in ar["members"]}
        self.assertEqual(ar_members[1]["by_provider"]["anthropic"]["tokens"], 15000)
        self.assertEqual(ar_members[1]["by_provider"]["anthropic"]["series"], [5000, 10000])
        self.assertEqual(ar_members[1]["by_provider"]["openai"]["series"], [0, 2000])
        self.assertEqual(ar_members[1]["by_agent"]["claude"]["series"], [5000, 10000])
        self.assertEqual(ar_members[1]["by_agent"]["codex"]["series"], [0, 2000])
        self.assertEqual(ar_members[2]["by_provider"]["google"]["series"], [0, 5000])
        self.assertEqual(ar_members[2]["by_agent"]["antigravity"]["series"], [0, 5000])

    def test_provider_and_agent_member_rows_sorting_share_models_cap_and_fallback_color(self):
        # Alice has 8 Anthropic/Claude models -> member_rows.models capped at 6, by_provider/by_agent keep all 8.
        alice_models = [(f"claude-m{i}", (9 - i) * 1000, round((9 - i) * 0.1, 2)) for i in range(1, 9)]
        alice_total = sum(t for _, t, _ in alice_models)  # 36000
        alice_cost = round(sum(c for _, _, c in alice_models), 2)  # 3.6
        alice_day = {
            "period": "2026-11-20", "first_day": "2026-11-20", "last_day": "2026-11-20",
            "tokens": {"input": alice_total, "output": 0, "cache_read": 0, "cache_write": 0, "total": alice_total},
            "cost_usd": alice_cost,
            "by_provider": [{
                "provider": "anthropic", "label": "Anthropic",
                "tokens": {"input": alice_total, "output": 0, "cache_read": 0, "cache_write": 0, "total": alice_total},
                "cost_usd": alice_cost,
                "models": [{"model": m, "tokens_total": t, "cost_usd": c} for m, t, c in alice_models],
            }],
            "by_agent": [{
                "agent": "claude", "label": "Claude Code", "tokens_total": alice_total, "cost_usd": alice_cost,
                "models": [m for m, _, _ in reversed(alice_models)],  # unsorted order to verify sorting
            }],
            "top_models": [{"model": m, "provider": "anthropic", "tokens_total": t, "cost_usd": c}
                           for m, t, c in alice_models[:8]],
        }
        # Bob & Carol tie on tokens (12000), Bob has higher cost -> Bob before Carol
        # Dave & Eve tie on tokens (10000) and cost (1.0) -> Dave before Eve alphabetically
        # Total anthropic tokens = 36000 + 12000 + 12000 + 10000 + 10000 = 80000 (clean percentages!)
        def make_day(tok, cost, model="claude-sonnet-4"):
            return _day("2026-11-20", tok, cost, models=[(model, tok, cost)], agent="claude", provider="anthropic")

        members = [
            {"id": 1, "name": "Alice", "color": "#3b82f6", "summary": _summary([alice_day]), "devices": []},
            {"id": 2, "name": "Carol", "color": "#10b981", "summary": _summary([make_day(12000, 1.5)]), "devices": []},
            {"id": 3, "name": "Bob", "color": "#f59e0b", "summary": _summary([make_day(12000, 2.5)]), "devices": []},
            {"id": 4, "name": "Eve", "summary": _summary([make_day(10000, 1.0)]), "devices": []},  # omitted color!
            {"id": 5, "name": "Dave", "color": "#ec4899", "summary": _summary([make_day(10000, 1.0)]), "devices": []},
            {"id": 6, "name": "Zero", "color": "#06b6d4", "summary": _summary([]), "devices": []},
        ]
        tw = _build(members, self.today)["ranges"]["this_week"]

        alice_row = [m for m in tw["members"] if m["id"] == 1][0]
        self.assertEqual(len(alice_row["by_provider"]["anthropic"]["models"]), 8)
        self.assertEqual(len(alice_row["by_agent"]["claude"]["models"]), 8)
        self.assertEqual(alice_row["by_agent"]["claude"]["models"], [f"claude-m{i}" for i in range(1, 9)])

        for section_key, item_key in (("providers", "anthropic"), ("agents", "claude")):
            with self.subTest(section=section_key):
                row = [x for x in tw[section_key] if x["key"] == item_key][0]
                mrows = row["member_rows"]
                self.assertEqual([mr["name"] for mr in mrows], ["Alice", "Bob", "Carol", "Dave", "Eve"])
                # Backward-compatible members + users
                self.assertEqual(row["members"], ["Alice", "Bob", "Carol", "Dave", "Eve"])
                self.assertEqual(row["users"], 5)
                # Shares: 45.0, 15.0, 15.0, 12.5, 12.5 -> sum == 100.0
                self.assertEqual([mr["share"] for mr in mrows], [45.0, 15.0, 15.0, 12.5, 12.5])
                self.assertAlmostEqual(sum(mr["share"] for mr in mrows), 100.0)
                # Models capped at 6 for Alice, sorted by tokens desc
                self.assertEqual(mrows[0]["models"], ["claude-m1", "claude-m2", "claude-m3", "claude-m4", "claude-m5", "claude-m6"])
                self.assertEqual(mrows[0]["color"], "#3b82f6")
                self.assertEqual(mrows[1]["color"], "#f59e0b")
                # Eve omitted color -> safe fallback from SERIES_PALETTE
                self.assertIn(mrows[4]["color"], ranges.SERIES_PALETTE)

    def test_model_rows_include_provider_color_for_known_empty_and_other(self):
        day = {
            "period": "2026-11-20", "first_day": "2026-11-20", "last_day": "2026-11-20",
            "tokens": {"input": 10000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 10000},
            "cost_usd": 3.0,
            "by_provider": [
                {"provider": "anthropic", "label": "Anthropic",
                 "tokens": {"input": 5000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 5000},
                 "cost_usd": 1.5, "models": []},
                {"provider": "openai", "label": "OpenAI",
                 "tokens": {"input": 2000, "output": 0, "cache_read": 0, "cache_write": 0, "total": 2000},
                 "cost_usd": 0.6, "models": []},
            ],
            "by_agent": [],
            "top_models": [
                {"model": "claude-sonnet-4", "provider": "anthropic", "tokens_total": 5000, "cost_usd": 1.5},
                {"model": "gpt-5.4", "provider": "openai", "tokens_total": 2000, "cost_usd": 0.6},
                {"model": "mystery-model", "provider": "", "tokens_total": 1000, "cost_usd": 0.3},
                {"model": "other-prov-model", "provider": "其他", "tokens_total": 500, "cost_usd": 0.1},
            ],
        }
        tw = _build([_member(1, "Alice", _summary([day]))], self.today)["ranges"]["this_week"]
        for model_list in (tw["models"], tw["members"][0]["models"]):
            by_name = {m["model"]: m for m in model_list}
            self.assertEqual(by_name["claude-sonnet-4"]["provider_color"], "#d97706")
            self.assertEqual(by_name["gpt-5.4"]["provider_color"], "#10b981")
            self.assertEqual(by_name["mystery-model"]["provider_color"], ranges.OTHER_COLOR)
            self.assertEqual(by_name["other-prov-model"]["provider_color"], ranges.OTHER_COLOR)
            self.assertEqual(by_name["其他"]["provider_color"], ranges.OTHER_COLOR)
            self.assertTrue(by_name["其他"]["other"])


class AgentModelUsageTests(unittest.TestCase):
    """The dashboard's agent filter: a model's amounts must be that agent's own."""
    today = date(2026, 11, 19)

    def _agents(self, *members):
        r = _build(list(members), self.today)["ranges"]["this_week"]
        return r, {a["key"]: a["model_usage"] for a in r["agents"]}

    def test_the_same_model_in_two_agents_is_counted_apart(self):
        opus = "claude-opus-5-5"
        _, usage = self._agents(
            _member(1, "A", _summary([_day("2026-11-17", 9000, 90.0, [(opus, 9000, 90.0)], agent="antigravity")])),
            _member(2, "B", _summary([_day("2026-11-17", 1000, 10.0, [(opus, 1000, 10.0)], agent="claude")])))
        self.assertEqual(usage["claude"], [{"model": opus, "tokens": 1000, "cost": 10.0, "users": 1}])
        self.assertEqual(usage["antigravity"], [{"model": opus, "tokens": 9000, "cost": 90.0, "users": 1}])

    def test_one_member_using_two_agents_on_different_days(self):
        r, usage = self._agents(_member(1, "A", _summary([
            _day("2026-11-17", 9000, 90.0, [("gpt-5", 9000, 90.0)], agent="codex"),
            _day("2026-11-18", 1000, 10.0, [("gpt-5", 1000, 10.0)], agent="claude")])))
        self.assertEqual(usage["claude"], [{"model": "gpt-5", "tokens": 1000, "cost": 10.0, "users": 1}])
        self.assertEqual(r["members"][0]["by_agent"]["claude"]["model_usage"],
                         [{"model": "gpt-5", "tokens": 1000, "cost": 10.0}])

    def test_a_model_two_agents_used_on_one_day_has_no_amount(self):
        day = _day("2026-11-17", 3000, 3.0, [("gpt-5", 2000, 2.0), ("gpt-5-mini", 1000, 1.0)])
        day["by_agent"] = [
            {"agent": "codex", "tokens_total": 2000, "cost_usd": 2.0, "models": ["gpt-5", "gpt-5-mini"]},
            {"agent": "claude", "tokens_total": 1000, "cost_usd": 1.0, "models": ["gpt-5"]}]
        _, usage = self._agents(_member(1, "A", _summary([day])))
        self.assertEqual(usage["codex"], [{"model": "gpt-5-mini", "tokens": 1000, "cost": 1.0, "users": 1},
                                          {"model": "gpt-5", "tokens": None, "cost": None, "users": 1}])
        self.assertEqual(usage["claude"], [{"model": "gpt-5", "tokens": None, "cost": None, "users": 1}])
        # An agent that does not say which models it used may have used any of them.
        del day["by_agent"][1]["models"]
        _, usage = self._agents(_member(1, "A", _summary([day])))
        self.assertEqual([u["tokens"] for u in usage["codex"]], [None, None])


if __name__ == "__main__":
    unittest.main()
