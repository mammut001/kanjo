"""One damaged value in a log must not cost the whole report."""

import dataclasses
import json
import os
import re
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo import cli, export
from kanjo.cache import SessionCache
from kanjo.sources.base import MAX_COUNT, Message, Session, drop_impossible_numbers, repair_text

INT64_MAX = 2 ** 63 - 1
DAY = 1782900000.0  # 2026-07-01


def no_constant(name):
    raise AssertionError("%s is not JSON" % name)


def largest_int(value):
    if isinstance(value, dict):
        return max([0] + [largest_int(v) for v in value.values()])
    if isinstance(value, list):
        return max([0] + [largest_int(v) for v in value])
    return abs(value) if isinstance(value, int) and not isinstance(value, bool) else 0


class DropImpossibleNumbersTests(unittest.TestCase):
    def clean(self, **fields):
        m = Message(ts=DAY, model="m", **fields)
        drop_impossible_numbers(Session(id="s", agent="claude", file="f", messages=[m]))
        return m

    def test_only_the_impossible_field_is_dropped(self):
        m = self.clean(input=5, output=INT64_MAX, thinking=7, cache_read=MAX_COUNT, cache_write=10 ** 20, cache_write_1h=3)
        self.assertEqual((m.input, m.output, m.thinking), (5, 0, 0))
        self.assertEqual((m.cache_read, m.cache_write, m.cache_write_1h), (MAX_COUNT, 0, 0))

    def test_ordinary_counts_are_untouched(self):
        m = self.clean(input=5, output=9, thinking=7, cache_read=10 ** 9, credits=1.5, gen_s=2.0, ttft_s=0.0)
        self.assertEqual((m.input, m.output, m.thinking, m.cache_read), (5, 9, 7, 10 ** 9))
        self.assertEqual((m.credits, m.gen_s, m.ttft_s), (1.5, 2.0, 0.0))

    def test_numbers_json_cannot_hold(self):
        for bad in (float("nan"), float("inf")):
            m = self.clean(credits=bad, gen_s=bad, ttft_s=bad)
            self.assertEqual((m.credits, m.gen_s, m.ttft_s), (0.0, None, None))


    def test_responses_without_a_real_date(self):
        times = [0.0, DAY, float("nan"), float("inf"), -1e18, 253402300800.0, -62135596800.0, DAY + 60]
        session = Session(id="s", agent="claude", file="f", started=-1e18, ended=float("inf"), origin_ts=float("nan"),
                          messages=[Message(ts=t, model="m", output=1) for t in times])
        drop_impossible_numbers(session)
        self.assertEqual([m.ts for m in session.messages], [0.0, DAY, DAY + 60])
        self.assertEqual((session.started, session.ended, session.origin_ts), (0.0, DAY + 60, None))


class RepairTextTests(unittest.TestCase):
    def test_every_text_can_be_written(self):
        half = "a\ud83d"
        session = Session(id=half, agent="claude", file="f", cwd=half, branch=half, subagent_of=half, title=half,
                          messages=[Message(ts=DAY, model=half, cwd=half, branch=half, key=half, account=half)],
                          tool_paths=[["/ok", half]], cwd_counts={half: 2, "/ok": 1}, remote_hints={half: half})
        repair_text(session)
        json.dumps(dataclasses.asdict(session), ensure_ascii=False).encode("utf-8")
        self.assertEqual(session.title, "a\ufffd")
        self.assertEqual(session.cwd_counts, {"a\ufffd": 2, "/ok": 1})

    def test_values_that_are_not_text(self):
        session = Session(id=7, agent="claude", file="f", cwd=["/x"], title={"a": 1},
                          messages=[Message(ts=DAY, model=float("nan"), key=5)],
                          tool_paths=[["/ok", 3]], cwd_counts={5: 1, "/ok": 1}, remote_hints={"/ok": 9})
        repair_text(session)
        self.assertEqual((session.id, session.cwd, session.title), ("7", None, None))
        self.assertEqual((session.messages[0].model, session.messages[0].key), ("unknown", None))
        self.assertEqual((session.tool_paths, session.cwd_counts, session.remote_hints), ([["/ok"]], {"/ok": 1}, {}))

    def test_whole_characters_are_untouched(self):
        session = Session(id="s", agent="claude", file="f", title="修复 😀 é", messages=[])
        repair_text(session)
        self.assertEqual(session.title, "修复 😀 é")


class DamagedLogTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        self.logs = os.path.join(self.tmp, "claude")
        os.makedirs(os.path.join(self.logs, "-p"))
        env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": os.path.join(self.tmp, "data"), "KANJO_CACHE_DIR": os.path.join(self.tmp, "cache"),
            "KANJO_CONFIG_DIR": os.path.join(self.tmp, "config"), "KANJO_CLAUDE_DIR": self.logs, "KANJO_NO_NETWORK": "1",
        })
        env.start()
        self.addCleanup(env.stop)

    def write_log(self):
        path = os.path.join(self.logs, "-p", "a.jsonl")
        with open(path, "w", encoding="utf-8") as fh:
            for i, output in enumerate((100, INT64_MAX, INT64_MAX, 10 ** 20)):
                fh.write(json.dumps({
                    "type": "assistant", "sessionId": "a", "cwd": "/x", "timestamp": "2026-07-0%dT10:00:00Z" % (i + 1),
                    "requestId": "r%d" % i, "message": {
                        "id": "m%d" % i, "role": "assistant", "model": "claude-sonnet-4-5", "content": [],
                        "usage": {"input_tokens": 5, "output_tokens": output}}}) + "\n")
        return path

    def check(self, doc):
        json.loads(json.dumps(doc), parse_constant=no_constant)
        self.assertEqual(doc["totals"]["tokens"]["total"], 4 * 5 + 100)
        self.assertLess(largest_int(doc), INT64_MAX)

    def test_report_keeps_the_rest_of_the_session(self):
        self.write_log()
        self.check(export.build_export())

    def test_a_prompt_cut_in_the_middle_of_an_emoji(self):
        path = self.write_log()
        with open(path, encoding="utf-8") as fh:
            log = fh.read()
        with open(path, "w", encoding="utf-8") as fh:
            fh.write(json.dumps({"type": "user", "sessionId": "a", "cwd": "/x", "timestamp": "2026-07-01T09:00:00Z",
                                 "message": {"role": "user", "content": "fix this \ud83d"}}) + "\n" + log)
        for cache in (None, SessionCache(), SessionCache()):  # no cache, a new file, a cached one
            doc = export.build_export(cache=cache)
            self.check(doc)
            text = json.dumps(doc, ensure_ascii=False)
            text.encode("utf-8")
            self.assertIn("fix this \ufffd", text)

    def test_a_session_id_that_is_part_of_the_file_name(self):
        qwen = os.path.join(self.tmp, "qwen")
        shutil.copytree(os.path.join(os.path.dirname(__file__), "fixtures", "qwen"), qwen)
        for folder, _, names in os.walk(qwen):
            for name in names:
                path = os.path.join(folder, name)
                with open(path, encoding="utf-8") as fh:
                    text = fh.read()
                with open(path, "w", encoding="utf-8") as fh:
                    fh.write(re.sub(r'("sessionId": ?")', r"\1\\ud83d", text))
        with mock.patch.dict(os.environ, {"KANJO_QWEN_DIR": qwen}):
            out = os.path.join(self.tmp, "out.json")
            for _ in range(2):  # a new file, then a cached one
                self.assertEqual(cli.main(["export", "--compact", "-o", out]), 0)
                with open(out, encoding="utf-8") as fh:
                    self.assertGreater(json.load(fh)["totals"]["tokens"]["total"], 0)

    def test_history_recorded_by_an_older_version(self):
        path = self.write_log()
        with mock.patch.object(export, "drop_impossible_numbers"):
            export.build_export()
        os.remove(path)
        self.check(export.build_export())


if __name__ == "__main__":
    unittest.main()
