import json
import os
import tempfile
import unittest

from kanjo import pricing
from kanjo.sources import claude


def _reply(mid, ts, speed):
    return {"type": "assistant", "timestamp": ts, "uuid": mid, "cwd": "/w",
            "message": {"id": mid, "model": "claude-opus-5-5", "content": [],
                        "usage": {"input_tokens": 1000, "output_tokens": 100, "speed": speed}}}


class ClaudeFastModeTest(unittest.TestCase):
    def test_fast_requests_cost_twice_the_standard_rate(self):
        book = pricing.PriceBook()
        for model in ("claude-fable-5-2", "claude-opus-5-6", "claude-opus-5-5", "claude-opus-5"):
            tokens = dict(input_tokens=1000, output_tokens=1000, cache_read=1000,
                          cache_write=2000, cache_write_1h=1000)
            standard, _ = book.cost(model, "claude", **tokens)
            fast, estimated = book.cost(model + "-fast", "claude", **tokens)
            self.assertAlmostEqual(fast, 2 * standard, msg=model)
            self.assertFalse(estimated, msg=model)

    def test_parser_marks_fast_replies_and_totals_are_not_counted_twice(self):
        lines = [
            _reply("m1", "2026-12-01T10:00:00Z", "fast"),
            _reply("m2", "2026-12-01T10:00:01Z", "standard"),
            {"type": "cost-state", "startTime": 1796119199000,
             "modelUsage": {"claude-opus-5-5": {"inputTokens": 2000, "outputTokens": 200}}},
        ]
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "s.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("".join(json.dumps(line) + "\n" for line in lines))
            messages = claude.parse_file(path, "s").messages
        self.assertEqual([m.model for m in messages], ["claude-opus-5-5-fast", "claude-opus-5-5"])


if __name__ == "__main__":
    unittest.main()