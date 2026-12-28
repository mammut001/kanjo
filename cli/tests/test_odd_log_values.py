"""One field with an unexpected value costs that field, not the whole session."""

import json
import os
import shutil
import tempfile
import unittest

from kanjo.sources import claude, codex, qodercli, workbuddy, commandcode, grok, omp, pi, prime_agent
from kanjo.sources.base import token_count

FIXTURES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures")
ODD = (None, "x", -5, float("inf"), [None], {"a": 1}, True)


def total(session):
    return sum(m.input + m.output + m.cache_read + m.cache_write for m in session.messages)


class OddLogValuesTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-odd-")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_claude_ids_that_are_lists_or_objects(self):
        def lines(change):
            rows = [{"type": "assistant", "sessionId": "s", "uuid": "u%d" % n, "parentUuid": "u%d" % (n - 1),
                     "requestId": "r%d" % n, "gitBranch": "main", "timestamp": "2026-12-01T10:00:0%dZ" % n,
                     "message": {"id": "m%d" % n, "role": "assistant", "model": "claude-opus-4-8",
                                 "content": [{"type": "tool_use", "id": "t%d" % n, "input": {}}],
                                 "usage": {"input_tokens": 10, "output_tokens": 5}}} for n in range(3)]
            change(rows[1])
            path = os.path.join(self.tmp, "s.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("\n".join(json.dumps(row) for row in rows))
            return claude.parse_file(path)

        for odd in ([None], {"a": 1}):
            for name, change in (
                ("parentUuid", lambda row: row.update(parentUuid=odd)),
                ("uuid", lambda row: row.update(uuid=odd)),
                ("requestId", lambda row: row.update(requestId=odd)),
                ("gitBranch", lambda row: row.update(gitBranch=odd)),
                ("sessionId", lambda row: row.update(sessionId=odd)),
                ("message id", lambda row: row["message"].update(id=odd)),
                ("model", lambda row: row["message"].update(model=odd)),
                ("tool id", lambda row: row["message"]["content"][0].update(id=odd)),
            ):
                with self.subTest(name, odd=odd):
                    session = lines(change)
                    self.assertEqual(total(session), 45)
                    self.assertEqual(session.id, "s")

    def test_times_too_large_for_a_number(self):
        for module in (qodercli, workbuddy):
            for value in (10 ** 400, -10 ** 400, "9" * 5000, float("inf"), float("nan")):
                self.assertIsNone(module._parse_ts(value))
            self.assertEqual(module._parse_ts(1_790_000_000_000), 1_790_000_000.0)
            self.assertEqual(module._parse_ts("1790000000"), 1_790_000_000.0)

    def test_grok_time_too_large_for_a_number(self):
        path = os.path.join(self.tmp, "updates.jsonl")
        row = {"timestamp": 1790000000, "params": {"_meta": {"agentTimestampMs": 10 ** 400},
               "update": {"sessionUpdate": "turn_completed", "prompt_id": "p", "usage": {"inputTokens": 1}}}}
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(json.dumps(row))
        self.assertEqual([turn[0] for turn in grok._turn_completed(path)], [1790000000.0])

    def odd_copies(self, source, change):
        """``source`` once per odd value, with ``change(row, value)`` applied to the first row it accepts."""
        with open(source, encoding="utf-8") as handle:
            lines = handle.read().splitlines()
        for value in ODD:
            out, done = [], False
            for line in lines:
                row = json.loads(line)
                if not done:
                    done = change(row, value)
                out.append(json.dumps(row))
            self.assertTrue(done, source)
            path = os.path.join(self.tmp, os.path.basename(source))
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("\n".join(out) + "\n")
            yield value, path

    def assert_counts_ok(self, session, expected_messages):
        self.assertEqual(len(session.messages), expected_messages)
        for m in session.messages:
            for count in (m.input, m.output, m.cache_read, m.cache_write, m.thinking):
                self.assertGreaterEqual(count, 0)

    def test_token_count(self):
        self.assertEqual([token_count(v) for v in (7, "7", 7.9, None, "", "x", -5, True, float("inf"), float("nan"), [1])],
                         [7, 7, 7, 0, 0, 0, 0, 0, 0, 0, 0])

    def test_codex_keeps_the_other_requests(self):
        source = os.path.join(FIXTURES, "codex", "2026", "07", "01",
                              "rollout-2026-07-01T01-00-03-019f1c0c-6a90-7281-b963-a5dab473915f.jsonl")
        want = codex.parse_file(source)
        self.assertGreater(len(want.messages), 1)

        def usage(row, value):
            info = (row.get("payload") or {}).get("info")
            if not isinstance(info, dict) or not info.get("last_token_usage"):
                return False
            info["last_token_usage"] = value
            return True

        for value, path in self.odd_copies(source, usage):
            with self.subTest(last_token_usage=value):
                self.assert_counts_ok(codex.parse_file(path), len(want.messages) - 1)

        def output(row, value):
            info = (row.get("payload") or {}).get("info")
            if not isinstance(info, dict) or not info.get("last_token_usage"):
                return False
            info["last_token_usage"]["output_tokens"] = value
            return True

        for value, path in self.odd_copies(source, output):
            with self.subTest(output_tokens=value):
                got = codex.parse_file(path)
                self.assert_counts_ok(got, len(want.messages))
                self.assertEqual(total(got), total(want) - want.messages[0].output)

    def test_codex_ignores_an_odd_folder_model_and_branch(self):
        source = os.path.join(FIXTURES, "codex", "2026", "07", "01",
                              "rollout-2026-07-01T01-00-03-019f1c0c-6a90-7281-b963-a5dab473915f.jsonl")

        def context(row, value):
            if row.get("type") != "turn_context":
                return False
            row["payload"].update(cwd=value, model=value)
            return True

        for value, path in self.odd_copies(source, context):
            with self.subTest(value=value):
                for m in codex.parse_file(path).messages:
                    self.assertIsInstance(m.model, str)
                    self.assertIsInstance(m.cwd, (str, type(None)))

    def test_no_negative_tokens(self):
        cases = (
            (pi, os.path.join("pi", "sessions", "--Users-alice-Documents-GitHub-FocusApp--", "2026-11-08T10-00-00_pi-sess-1.jsonl"), "input"),
            (omp, os.path.join("omp", "agent", "sessions", "dir", "omp-sess-1.jsonl"), "input"),
            (prime_agent, os.path.join("prime_agent", "agent", "sessions", "dir", "prime-sess-1.jsonl"), "input"),
            (commandcode, os.path.join("commandcode", "projects", "focus-app", "cmd-sess-1.jsonl"), "outputTokens"),
        )
        for module, rel, key in cases:
            source = os.path.join(FIXTURES, rel)
            want = module.parse_file(source)

            def change(row, value):
                usage = row.get("usage") or (row.get("message") or {}).get("usage")
                if not isinstance(usage, dict) or key not in usage:
                    return False
                usage[key] = value
                return True

            for value, path in self.odd_copies(source, change):
                with self.subTest(agent=module.__name__, value=value):
                    # An unreadable count skips that message; a negative one is read as 0.
                    unreadable = value not in (None, -5, True)
                    self.assert_counts_ok(module.parse_file(path), len(want.messages) - unreadable)

    def test_grok_summary_with_odd_info(self):
        folder = os.path.join(self.tmp, "grok-sess-1")
        shutil.copytree(os.path.join(FIXTURES, "grok", "sessions",
                                     "%2FUsers%2Falice%2FDocuments%2FGitHub%2FFocusApp", "grok-sess-1"), folder)
        summary = os.path.join(folder, "summary.json")
        with open(summary, encoding="utf-8") as handle:
            data = json.load(handle)
        want = total(grok.parse_file(summary))
        self.assertGreater(want, 0)
        for value in ODD:
            for changed in (dict(data, info=value), dict(data, info={"id": "a", "cwd": value}, git_root_dir=value)):
                with self.subTest(value=value):
                    with open(summary, "w", encoding="utf-8") as handle:
                        json.dump(changed, handle)
                    self.assertEqual(total(grok.parse_file(summary)), want)


if __name__ == "__main__":
    unittest.main()
