"""One damaged number in a log must not make the whole report unreadable for the apps."""

import json
import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo import export
from kanjo.sources.base import MAX_COUNT, Message, Session, drop_impossible_counts

INT64_MAX = 2 ** 63 - 1


def no_constant(name):
    raise AssertionError("%s is not JSON" % name)


def largest_int(value):
    if isinstance(value, dict):
        return max([0] + [largest_int(v) for v in value.values()])
    if isinstance(value, list):
        return max([0] + [largest_int(v) for v in value])
    return abs(value) if isinstance(value, int) and not isinstance(value, bool) else 0


class DropImpossibleCountsTests(unittest.TestCase):
    def clean(self, **fields):
        m = Message(ts=1.0, model="m", **fields)
        drop_impossible_counts(Session(id="s", agent="claude", file="f", messages=[m]))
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

    def test_history_recorded_by_an_older_version(self):
        path = self.write_log()
        with mock.patch.object(export, "drop_impossible_counts"):
            export.build_export()
        os.remove(path)
        self.check(export.build_export())


if __name__ == "__main__":
    unittest.main()
