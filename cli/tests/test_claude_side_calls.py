"""Claude cost-state side calls: usage that no logged message covers (kanjo.sources.claude_side)."""

import json
import os
import shutil
import tempfile
import unittest
from datetime import datetime, timezone
from unittest import mock

from kanjo import export
from kanjo.cache import SessionCache
from kanjo.ledger import Ledger
from kanjo.sources import claude
from kanjo.sources.base import ParseError

T0 = datetime(2026, 12, 1, 10, 0, 0, tzinfo=timezone.utc).timestamp()
SONNET = "claude-sonnet-5-6"
SID = "aaaaaaaa-0000-0000-0000-000000000001"


def iso(t):
    return datetime.fromtimestamp(t, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def msg(t, mid, inp, out, model=SONNET, cwd="/work/a", branch="main", cr=0, cw=0, cw1=0):
    return {
        "type": "assistant", "timestamp": iso(t), "cwd": cwd, "gitBranch": branch,
        "uuid": "u_" + mid, "sessionId": SID,
        "message": {
            "id": mid, "model": model, "content": [],
            "usage": {
                "input_tokens": inp, "output_tokens": out,
                "cache_read_input_tokens": cr, "cache_creation_input_tokens": cw,
                "cache_creation": {"ephemeral_1h_input_tokens": cw1},
            },
        },
    }


def user(t):
    return {"type": "user", "timestamp": iso(t), "cwd": "/work/a",
            "message": {"role": "user", "content": "hello"}}


def cost(start, *rows):
    """One cost-state line. rows: (model, input, output, cache_read, cache_write, cache_write_1h)."""
    usage = {}
    for model, inp, out, cr, cw, cw1 in rows:
        usage[model] = {
            "inputTokens": inp, "outputTokens": out, "cacheReadInputTokens": cr,
            "cacheCreationInputTokens": cw, "cacheCreationEphemeral1hInputTokens": cw1,
        }
    obj = {"type": "cost-state", "sessionId": SID,
           "startTime": int(round(start * 1000)), "modelUsage": usage}
    return json.dumps(obj, separators=(",", ":"))


def write(path, rows):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        for row in rows:
            handle.write((row if isinstance(row, str) else json.dumps(row)) + "\n")


def side(session):
    return [m for m in session.messages if (m.key or "").startswith("claude:side:")]


def logged(session):
    return [m for m in session.messages if not (m.key or "").startswith("claude:side:")]


def tokens(messages):
    return [(m.model, m.input, m.output, m.cache_read, m.cache_write, m.cache_write_1h)
            for m in messages]


class ClaudeSideCallsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-claude-side-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.folder = os.path.join(self.tmp, "projects", "-work-a")
        self.path = os.path.join(self.folder, SID + ".jsonl")

    def test_side_is_snapshot_minus_logged_messages(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10, cwd="/work/a", branch="main"),
            msg(T0 + 5, "msg_2", 20, 2, cwd="/work/b", branch="dev", cr=3),
            cost(T0 - 10, (SONNET, 150, 15, 7, 5, 2)),
        ])
        s = claude.parse_file(self.path)
        self.assertEqual(tokens(logged(s)), [(SONNET, 100, 10, 0, 0, 0), (SONNET, 20, 2, 3, 0, 0)])
        found = side(s)
        self.assertEqual(tokens(found), [(SONNET, 30, 3, 4, 5, 2)])
        self.assertEqual(found[0].ts, T0 + 5)
        # cwd/branch come from the last logged message before the snapshot
        self.assertEqual((found[0].cwd, found[0].branch), ("/work/b", "dev"))
        self.assertTrue(found[0].key.startswith("claude:side:"))

    def test_sub_agent_usage_including_nested_workflow_is_subtracted(self):
        write(self.path, [
            msg(T0, "msg_p1", 100, 10),
            user(T0 + 10),
            cost(T0 - 10, (SONNET, 230, 23, 0, 0, 0)),
        ])
        write(os.path.join(self.folder, SID, "subagents", "agent-a.jsonl"),
              [msg(T0 + 5, "msg_s1", 40, 4)])
        write(os.path.join(self.folder, SID, "subagents", "workflows", "wf_1", "agent-w.jsonl"),
              [msg(T0 + 6, "msg_w1", 30, 3)])
        s = claude.parse_file(self.path)
        self.assertEqual([m.key for m in logged(s)], ["claude:msg_p1"])
        # 230 - (100 + 40 + 30) = 60 ; 23 - (10 + 4 + 3) = 6
        self.assertEqual(tokens(side(s)), [(SONNET, 60, 6, 0, 0, 0)])
        self.assertEqual(side(s)[0].ts, T0 + 10)

    def test_two_snapshots_count_incrementally_and_reparse_is_stable(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10),
            cost(T0 - 10, (SONNET, 300, 30, 0, 0, 0)),
            msg(T0 + 100, "msg_2", 50, 5),
            cost(T0 - 10, (SONNET, 400, 42, 0, 0, 0)),
        ])
        first = claude.parse_file(self.path)
        self.assertEqual(tokens(side(first)), [(SONNET, 200, 20, 0, 0, 0), (SONNET, 50, 7, 0, 0, 0)])
        self.assertEqual([m.ts for m in side(first)], [T0, T0 + 100])
        second = claude.parse_file(self.path)
        self.assertEqual([m.key for m in side(first)], [m.key for m in side(second)])
        self.assertEqual(tokens(side(first)), tokens(side(second)))

    def test_counter_restart_counts_new_total_from_process_start(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10),
            cost(T0 - 10, (SONNET, 300, 30, 0, 0, 0)),
            msg(T0 + 1010, "msg_2", 10, 1),
            # a new process started at T0+1000 and its total is lower than before
            cost(T0 + 1000, (SONNET, 60, 6, 0, 0, 0)),
        ])
        s = claude.parse_file(self.path)
        # restart: 60 - 10 logged in the new process = 50 ; 6 - 1 = 5
        self.assertEqual(tokens(side(s)), [(SONNET, 200, 20, 0, 0, 0), (SONNET, 50, 5, 0, 0, 0)])
        self.assertEqual(side(s)[1].ts, T0 + 1010)

    def test_inherited_first_snapshot_is_only_a_baseline(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10),
            cost(T0 - 1000, (SONNET, 500, 50, 0, 0, 0)),
        ])
        self.assertEqual(side(claude.parse_file(self.path)), [])

    def test_inherited_first_snapshot_baseline_then_increment(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10),
            cost(T0 - 1000, (SONNET, 500, 50, 0, 0, 0)),
            msg(T0 + 50, "msg_2", 5, 1),
            cost(T0 - 1000, (SONNET, 520, 52, 0, 0, 0)),
        ])
        s = claude.parse_file(self.path)
        # 520 - 500 - 5 = 15 ; 52 - 50 - 1 = 1 ; counted from the baseline, not from the inherited total
        self.assertEqual(tokens(side(s)), [(SONNET, 15, 1, 0, 0, 0)])
        self.assertEqual(side(s)[0].ts, T0 + 50)

    def test_sibling_log_with_same_start_provides_baseline(self):
        sibling = os.path.join(self.folder, "a-first.jsonl")
        continued = os.path.join(self.folder, "b-second.jsonl")
        write(sibling, [
            msg(T0, "msg_1", 100, 10),
            cost(T0 - 10, (SONNET, 300, 30, 0, 0, 0)),
        ])
        write(continued, [
            user(T0 + 400),
            msg(T0 + 500, "msg_3", 10, 1),
            cost(T0 - 10, (SONNET, 330, 33, 0, 0, 0)),
        ])
        first = claude.parse_file(sibling)
        self.assertEqual(tokens(side(first)), [(SONNET, 200, 20, 0, 0, 0)])
        second = claude.parse_file(continued)
        # the 300 already counted by the sibling is not counted again
        self.assertEqual(tokens(side(second)), [(SONNET, 20, 2, 0, 0, 0)])
        self.assertEqual(second.messages[-1].ts, T0 + 500)
        # the two files together account for the process total exactly
        total_in = sum(m.input for m in logged(first) + side(first) + logged(second) + side(second))
        total_out = sum(m.output for m in logged(first) + side(first) + logged(second) + side(second))
        self.assertEqual((total_in, total_out), (330, 33))

    def test_identical_copies_do_not_both_yield_zero(self):
        rows = [msg(T0, "msg_1", 100, 10), cost(T0 - 10, (SONNET, 300, 30, 0, 0, 0))]
        a = os.path.join(self.folder, "a.jsonl")
        b = os.path.join(self.folder, "b.jsonl")
        write(a, rows)
        write(b, rows)
        self.assertEqual(tokens(side(claude.parse_file(a))), [(SONNET, 200, 20, 0, 0, 0)])
        self.assertEqual(side(claude.parse_file(b)), [])

    def test_unreadable_sub_agent_log_gives_no_side_messages(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10),
            user(T0 + 10),
            cost(T0 - 10, (SONNET, 200, 20, 0, 0, 0)),
        ])
        bad = os.path.join(self.folder, SID, "subagents", "agent-bad.jsonl")
        write(bad, ["not json at all", "{broken"])
        # parse_file raises ParseError when no line of a file is valid JSON
        with self.assertRaises(ParseError):
            claude.parse_file(bad, SID)
        s = claude.parse_file(self.path)
        self.assertEqual(side(s), [])
        self.assertEqual(tokens(logged(s)), [(SONNET, 100, 10, 0, 0, 0)])

    def test_tiered_model_is_split_under_prompt_limit(self):
        haiku = "claude-haiku-5-5"
        write(self.path, [
            user(T0),
            cost(T0 - 10, (haiku, 150000, 1000, 50000, 60000, 30000)),
        ])
        found = side(claude.parse_file(self.path))
        # prompt = 150000 + 50000 + 60000 = 260000 -> 3 pieces, each prompt <= 100000
        self.assertEqual(len(found), 3)
        for m in found:
            self.assertLessEqual(m.input + m.cache_read + m.cache_write, 100000)
        self.assertEqual(tokens(found), [
            (haiku, 50000, 333, 16666, 20000, 10000),
            (haiku, 50000, 333, 16667, 20000, 10000),
            (haiku, 50000, 334, 16667, 20000, 10000),
        ])
        self.assertEqual(sum(m.input for m in found), 150000)
        self.assertEqual(sum(m.output for m in found), 1000)
        self.assertEqual(sum(m.cache_read for m in found), 50000)
        self.assertEqual(sum(m.cache_write for m in found), 60000)
        self.assertEqual(sum(m.cache_write_1h for m in found), 30000)

    def test_bracketed_1m_model_merges_with_plain_model(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10, model="claude-opus-5-5"),
            cost(T0 - 10, ("claude-opus-5-5[1m]", 250, 25, 0, 0, 0),
                 ("claude-opus-5-5", 50, 5, 0, 0, 0)),
        ])
        s = claude.parse_file(self.path)
        # 300 - 100 = 200 ; 30 - 10 = 20 ; the side message takes the logged spelling
        self.assertEqual(tokens(side(s)), [("claude-opus-5-5", 200, 20, 0, 0, 0)])

    def test_session_without_cost_state_is_unchanged(self):
        write(self.path, [
            msg(T0, "msg_1", 100, 10),
            user(T0 + 10),
        ])
        s = claude.parse_file(self.path)
        self.assertEqual([m.key for m in s.messages], ["claude:msg_1"])
        self.assertEqual(tokens(s.messages), [(SONNET, 100, 10, 0, 0, 0)])

    def test_message_at_baseline_time_is_not_counted_twice(self):
        # Probe for a suspected bug: the baseline window is (first_time, at], and first_time is
        # the first timestamp of the file. A message written at exactly that time is excluded
        # from the window although it is already in the snapshot total.
        write(os.path.join(self.folder, "a-first.jsonl"), [
            msg(T0, "msg_1", 100, 10),
            cost(T0 - 10, (SONNET, 300, 30, 0, 0, 0)),
        ])
        continued = os.path.join(self.folder, "b-second.jsonl")
        write(continued, [
            msg(T0 + 500, "msg_3", 10, 1),
            cost(T0 - 10, (SONNET, 330, 33, 0, 0, 0)),
        ])
        s = claude.parse_file(continued)
        self.assertEqual(tokens(side(s)), [(SONNET, 20, 2, 0, 0, 0)])


class ForkedProcessTest(unittest.TestCase):
    def test_a_fork_does_not_count_what_its_parent_log_already_has(self):
        def reply(mid, second, tokens):
            return {"type": "assistant", "timestamp": "2026-12-01T10:%02d:%02dZ" % divmod(second, 60),
                    "message": {"id": mid, "model": "claude-opus-5-5", "content": [],
                                "usage": {"input_tokens": tokens, "output_tokens": 0}}}

        def state(tokens):
            return {"type": "cost-state", "startTime": 1796119190000,
                    "modelUsage": {"claude-opus-5-5": {"inputTokens": tokens}}}

        shared = [reply("m1", 1, 100), state(150)]
        files = {"a-parent": shared + [reply("m2", 120, 200), state(380)],
                 "b-fork": shared + [reply("m3", 180, 50), state(450)]}
        with tempfile.TemporaryDirectory() as tmp:
            for name, lines in files.items():
                with open(os.path.join(tmp, name + ".jsonl"), "w", encoding="utf-8") as handle:
                    handle.write("".join(json.dumps(line, separators=(",", ":")) + "\n" for line in lines))
            counted = {}
            for name in files:
                for m in claude.parse_file(os.path.join(tmp, name + ".jsonl")).messages:
                    counted[m.key] = m.input
        self.assertEqual(sum(counted.values()), 450)

class SubAgentReuseTest(unittest.TestCase):
    """A scan reads each sub-agent log once, also when only the main session has grown."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-claude-reuse-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.root = os.path.join(self.tmp, "projects")
        self.path = os.path.join(self.root, "-work-a", SID + ".jsonl")
        subagents = os.path.join(self.root, "-work-a", SID, "subagents")
        self.rows = [msg(T0, "msg_p1", 100, 10), user(T0 + 10), cost(T0 - 10, (SONNET, 230, 23, 0, 0, 0))]
        write(self.path, self.rows)
        write(os.path.join(subagents, "agent-a.jsonl"), [msg(T0 + 5, "msg_s1", 40, 4)])
        write(os.path.join(subagents, "workflows", "wf_1", "agent-w.jsonl"), [msg(T0 + 6, "msg_w1", 30, 3)])

    def scan(self, cached=True):
        parsed = []
        real = claude.parse_file

        def counting(path, *args, **kwargs):
            parsed.append(os.path.basename(path))
            return real(path, *args, **kwargs)

        cache = SessionCache(os.path.join(self.tmp, "cache")) if cached else None
        with mock.patch.object(claude, "parse_file", counting):
            result = export.scan({"claude": [self.root]}, cache=cache, ledger=Ledger(os.path.join(self.tmp, "data")))
        found = {(s.subagent_of, s.id): tokens(s.messages) for s in result.sessions}
        return sorted(parsed), found

    def test_each_log_is_parsed_once(self):
        everything = sorted([SID + ".jsonl", "agent-a.jsonl", "agent-w.jsonl"])
        _, expected = self.scan(cached=False)
        parsed, found = self.scan()
        self.assertEqual(parsed, everything)
        self.assertEqual(found, expected)
        self.assertIn((SONNET, 60, 6, 0, 0, 0), found[(None, SID)])
        self.assertEqual(self.scan(), ([], expected))

        write(self.path, self.rows + [msg(T0 + 20, "msg_p2", 5, 1)])
        parsed, found = self.scan()
        self.assertEqual(parsed, [SID + ".jsonl"])
        self.assertEqual(found, self.scan(cached=False)[1])


if __name__ == "__main__":
    unittest.main()
