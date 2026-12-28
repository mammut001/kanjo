"""Names as folders and logs really spell them: split characters and control characters."""

import unittest
from datetime import datetime, timezone

from kanjo.tui.model import TimeRange, build_project_rows, filter_report
from kanjo.tui.render import Canvas, str_width, truncate_str, wrap_display
from kanjo.tui.static import render_static_snapshot

NOW = datetime(2026, 11, 27, 12, tzinfo=timezone.utc)


def drawn(text, width=20):
    canvas = Canvas(width, 1)
    canvas.draw_text(0, 0, text)
    return canvas.get_line_text(0).rstrip()


def report(name):
    return {
        "generated_at": "2026-11-27T12:00:00Z", "timezone": "UTC",
        "totals": {"cost": 1, "tokens": {"total": 10}, "sessions": 1},
        "projects": [{"id": "p", "name": name, "cost": 1, "tokens": {"total": 10}, "sessions": 1, "by_agent": [],
                      "by_model": [], "by_day": [{"day": "2026-11-27", "cost": 1, "tokens": 10}],
                      "sessions_detail": []}],
        "buckets": {},
    }


class TuiTextTests(unittest.TestCase):
    def test_split_characters_are_put_together(self):
        for split, whole, width in (("e\u0301cole", "\u00e9cole", 5),
                                    ("\u30ab\u3099x", "\u30acx", 3),
                                    ("\u1112\u1161\u11ab", "\ud55c", 2)):
            with self.subTest(whole):
                self.assertEqual(drawn(split), whole)
                self.assertEqual(str_width(split), width)
                self.assertEqual(truncate_str(split, width), whole)

    def test_control_characters_never_reach_the_terminal(self):
        self.assertEqual(drawn("a\x1b[31mred"), "a[31mred")
        self.assertEqual(drawn("tab\tnew\nline"), "tab new line")
        self.assertEqual(drawn("\u202egpj.exe\u200b"), "gpj.exe")
        self.assertEqual(wrap_display("a\x1bb\tc", 10), ["ab c"])

    def test_snapshot_is_clean_and_keeps_its_columns(self):
        plain = render_static_snapshot(report("abcd"), no_color=True, now=NOW).splitlines()
        odd = render_static_snapshot(report("a\x1bb\u202ec\u0301d"), no_color=True, now=NOW).splitlines()
        self.assertEqual([line.replace("ab\u0107d", "abcd") for line in odd], plain)

    def test_filter_finds_a_split_name(self):
        filtered = filter_report(report("\u30ab\u3099\u30a4\u30c8\u3099"), TimeRange.ALL, now=NOW)
        for query in ("\u30ac\u30a4", "\u30ab\u3099\u30a4"):
            rows = build_project_rows(filtered, NOW, timezone.utc, filter_query=query)
            self.assertEqual(len([r for r in rows if r.project]), 1, ascii(query))
        rows = build_project_rows(filtered, NOW, timezone.utc, filter_query="zz")
        self.assertEqual([r for r in rows if r.project], [])


if __name__ == "__main__":
    unittest.main()
