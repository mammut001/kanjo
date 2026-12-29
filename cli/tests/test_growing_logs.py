"""A log that keeps growing is read from where the last run stopped, with the same result."""

import json
import os
import shutil
import tempfile
import unittest
import zlib
from datetime import datetime, timezone
from unittest import mock

from kanjo import checkpoints, export
from kanjo.cache import CACHE_VERSION, SessionCache, _dump_session
from kanjo.ledger import Ledger
from kanjo.sources import claude
from kanjo.sources.base import ParseError

T0 = datetime(2026, 12, 1, 10, 0, 0, tzinfo=timezone.utc).timestamp()
SID = "aaaaaaaa-0000-0000-0000-000000000001"


def iso(offset):
    return datetime.fromtimestamp(T0 + offset, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"


def line(kind, offset, uuid=None, parent=None, **rest):
    row = {"parentUuid": parent, "type": kind, "timestamp": iso(offset), "sessionId": SID, "cwd": "/work/a",
           "gitBranch": "main", **rest}
    if uuid is not None:
        row["uuid"] = uuid
    return row


def reply(offset, uuid, parent, mid, tokens, content=(), **rest):
    message = {"id": mid, "model": "claude-sonnet-5-6", "content": list(content),
               "usage": {"input_tokens": tokens, "output_tokens": tokens // 2,
                         "cache_creation_input_tokens": 9, "cache_creation": {"ephemeral_1h_input_tokens": 4},
                         "output_tokens_details": {"thinking_tokens": 1}}}
    if mid is None:
        del message["id"]
    return line("assistant", offset, uuid, parent, message=message, **rest)


def tool(tid, path):
    return {"type": "tool_use", "id": tid, "input": {"file_path": path, "command": "cd /work/b && ls"}}


def cost(total):
    return json.dumps({"type": "cost-state", "sessionId": SID, "startTime": int((T0 - 5) * 1000), "modelUsage": {
        "claude-sonnet-5-6[1m]": {"inputTokens": total, "outputTokens": total // 2}}}, separators=(",", ":"))


# Everything the parser carries from one line to a later one, across as many lines as possible.
ROWS = [
    line("summary", 0),
    line("user", 1, "u1", None, message={"role": "user", "content": "Caveat: not a title"}),
    line("user", 2, "u2", "u1", message={"role": "user", "content": "Fix the \u201cparser\u201d, please \ud83d\ude42"}),
    json.dumps({"parentUuid": "u2", "type": "attachment", "uuid": "at1"}, separators=(",", ":")),
    reply(5, "a1", "at1", "m1", 100, [tool("t1", "/work/a/one.py")], requestId="r1"),
    reply(6, "a2", "a1", "m1", 120, [tool("t2", "/work/a/two.py")], requestId="r1", thinkingDurationMs=800),
    "{this line is damaged",
    line("system", 6.5, "s1", "a2"),
    reply(9, "a3", "s1", "m2", 50, [tool("t1", "/work/c/three.py")], gitBranch="dev", cwd="/work/b"),
    cost(400),
    reply(12, "a4", "a3", 7, 60, [tool(None, "/work/d/four.py")], gitBranch="dev"),
    reply(13, None, "a4", None, 70, [{"type": "text", "text": "no ids at all"}], gitBranch="dev"),
    line("custom-title", 14, customTitle="A better title"),
    reply(20, "a5", "u2", "m1", 130, requestId="r1", sessionId="bbbbbbbb-0000-0000-0000-000000000002"),
    "[1, 2, 3]",
    cost(900),
    reply(21, "a6", "a5", "m3", 10, isSidechain=True),
]


def encoded(rows):
    return b"".join((row if isinstance(row, str) else json.dumps(row)).encode("utf-8", "surrogatepass") + b"\n"
                    for row in rows)


class GrowingLogTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-growing-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.root = os.path.join(self.tmp, "projects")
        self.path = os.path.join(self.root, "-work-a", SID + ".jsonl")
        self.cache_dir = os.path.join(self.tmp, "cache")
        os.makedirs(os.path.dirname(self.path))
        os.makedirs(self.cache_dir)
        self.limits(1, 1)

    def limits(self, size, step):
        for name, value in (("MIN_SIZE", size), ("STEP", step)):
            patch = mock.patch.object(checkpoints, name, value)
            patch.start()
            self.addCleanup(patch.stop)

    def write(self, data):
        with open(self.path, "wb") as handle:
            handle.write(data)

    def marks(self, known=True):
        return checkpoints.Checkpoints(self.cache_dir, CACHE_VERSION, lambda *_: known)

    def saved(self):
        return sorted(name for name in os.listdir(self.cache_dir) if name.startswith("log-state-"))

    def read(self, marks=None, parent=None):
        """(the session as it is cached, how many bytes were parsed)"""
        seen = []
        real = claude._Log.read

        def counting(log, lines):
            real(log, (seen.append(len(raw)) or raw for raw in lines))

        with mock.patch.object(claude._Log, "read", counting):
            session = claude.parse_file(self.path, parent, checkpoints=marks)
        return _dump_session(session), sum(seen)

    def test_reading_on_from_any_place_gives_the_same_session(self):
        data = encoded(ROWS)
        ends = [i + 1 for i, byte in enumerate(data) if byte == 10]
        middles = [(a + b) // 2 for a, b in zip([0] + ends, ends)]
        for parent in (None, "parent-session"):
            self.write(data)
            expected, everything = self.read(parent=parent)
            self.assertEqual(everything, len(data))
            keys = [row[10] for row in expected["messages"]]
            self.assertEqual(keys[:5], ["claude:m1", "claude:m2", "claude:7", None, "claude:m3"])
            self.assertEqual(len(keys) > 5, parent is None)  # side calls
            for cut in ends + middles:
                with self.subTest(cut=cut, parent=parent):
                    marks = self.marks()
                    self.write(data[:cut])
                    try:
                        self.read(marks, parent)
                    except ParseError:
                        self.assertLess(cut, ends[0])
                    self.write(data)
                    found, parsed = self.read(marks, parent)
                    self.assertEqual(found, expected)
                    complete = max([end for end in ends if end <= cut], default=0)
                    self.assertEqual(parsed, len(data) - complete)
                    for name in self.saved():
                        os.unlink(os.path.join(self.cache_dir, name))

    def test_many_small_steps(self):
        data = encoded(ROWS)
        marks = self.marks()
        for end in range(1, len(ROWS) + 1):
            self.write(encoded(ROWS[:end]))
            found, _ = self.read(marks)
            self.assertEqual(found, self.read()[0])
        self.assertEqual(len(self.saved()), 1)
        self.write(data)
        self.assertEqual(self.read(marks)[1], 0)

    def test_a_changed_or_shorter_beginning_is_read_again(self):
        data = encoded(ROWS)
        middle = len(encoded(ROWS[:8]))
        changed = data.replace(b'"input_tokens": 100', b'"input_tokens": 101').replace(b"two.py", b"2wo.py")
        self.assertEqual(len(changed), len(data))
        for name, now in (("changed", changed), ("a line removed", encoded(ROWS[:4] + ROWS[5:])),
                          ("shorter", encoded(ROWS[:6]))):
            with self.subTest(name):
                marks = self.marks()
                self.write(data[:middle])
                self.read(marks)
                self.write(now)
                found, parsed = self.read(marks)
                self.assertEqual(parsed, len(now))
                self.assertEqual(found, self.read()[0])
                # and the new content is the one to go on from
                self.assertEqual(self.read(marks), (found, 0))

    def test_a_damaged_checkpoint_is_replaced(self):
        data = encoded(ROWS)
        self.write(data)
        expected, _ = self.read(self.marks())
        target = os.path.join(self.cache_dir, self.saved()[0])
        with open(target, encoding="utf-8") as handle:
            check, body = handle.read().split("\n", 1)
        good = json.loads(body)
        damaged = ["", "{", "[]", "null", json.dumps(dict(good, key="other")), json.dumps(dict(good, offset="9")),
                   json.dumps(dict(good, offset=10 ** 9)), json.dumps(dict(good, sum=1)),
                   json.dumps(dict(good, state={"session": []})),
                   json.dumps(dict(good, state=dict(good["state"], messages=[[1, 2]] * 3))),
                   json.dumps(dict(good, state=dict(good["state"], messages=[[]]))),
                   json.dumps(dict(good, state=dict(good["state"], snapshots=[7]))),
                   json.dumps(dict(good, state=[1]))]
        damaged = ["%08x\n%s" % (zlib.crc32(text.encode()), text) for text in damaged]
        # Still a checkpoint in every way, except that one digit is another one.
        digit = body.index("1", body.index('"state"'))
        damaged += ["", body, check, check + "\n" + body[:digit] + "2" + body[digit + 1:]]
        for text in damaged:
            with self.subTest(text[:60]):
                with open(target, "w", encoding="utf-8") as handle:
                    handle.write(text)
                self.assertEqual(self.read(self.marks()), (expected, len(data)))
                self.assertEqual(self.read(self.marks()), (expected, 0))

    def test_only_large_growing_logs_get_one(self):
        self.write(encoded(ROWS))
        self.read(self.marks(known=False))
        self.assertEqual(self.saved(), [])
        self.limits(10 ** 6, 1)
        self.read(self.marks())
        self.assertEqual(self.saved(), [])

    def test_a_checkpoint_is_not_rewritten_for_every_line(self):
        data = encoded(ROWS)
        first = len(encoded(ROWS[:10]))
        self.limits(1, len(data) - first + 1)
        marks = self.marks()
        self.write(data[:first])
        self.read(marks)
        for _ in range(2):
            self.write(data)
            self.assertEqual(self.read(marks), (self.read()[0], len(data) - first))

    def test_old_checkpoints_are_dropped(self):
        for name in ("log-state-v%d-%s.json" % (CACHE_VERSION - 1, "0" * 24), "log-state-notes.txt"):
            with open(os.path.join(self.cache_dir, name), "w") as handle:
                handle.write("{}")
        paths = []
        for index in range(checkpoints.KEEP + 3):
            self.path = os.path.join(os.path.dirname(self.path), "session-%d.jsonl" % index)
            self.write(encoded(ROWS))
            self.read(self.marks())
            newest = max((os.path.join(self.cache_dir, n) for n in self.saved() if n not in paths and "-v" in n),
                         key=os.path.getmtime)
            paths.append(os.path.basename(newest))
            os.utime(newest, (T0 + index, T0 + index))
        left = self.saved()
        self.assertIn("log-state-notes.txt", left)
        self.assertEqual(len(left), checkpoints.KEEP + 1)

    def test_a_scan_reads_only_the_new_lines(self):
        subagents = os.path.join(self.root, "-work-a", SID, "subagents")
        os.makedirs(subagents)
        main, sub = self.path, os.path.join(subagents, "agent-a.jsonl")

        def scan(cached=True):
            parsed = {}
            real = claude._Log.read

            def counting(log, lines):
                def seen():
                    for raw in lines:
                        name = os.path.basename(log.path)
                        parsed[name] = parsed.get(name, 0) + 1
                        yield raw
                real(log, seen())

            with mock.patch.object(claude._Log, "read", counting):
                cache = SessionCache(self.cache_dir) if cached else None
                result = export.scan({"claude": [self.root]}, cache=cache,
                                     ledger=Ledger(os.path.join(self.tmp, "data")))
            return parsed, sorted((json.dumps(_dump_session(s)) for s in result.sessions))

        def write(count):
            for path, extra in ((main, 0), (sub, 100)):
                self.path = path
                self.write(encoded([reply(extra + i, "u%d" % i, None, "m%d-%d" % (extra, i), 10 + i)
                                    for i in range(count)] + [cost(5000 + count)]))

        write(3)
        self.assertEqual(scan()[0], {SID + ".jsonl": 4, "agent-a.jsonl": 4})
        self.assertEqual(self.saved(), [])  # nothing is known to grow yet
        # The cost line at the end moves, so what was read last time is no longer the beginning.
        write(4)
        self.assertEqual(scan()[0], {SID + ".jsonl": 5, "agent-a.jsonl": 5})
        self.assertEqual(len(self.saved()), 2)
        for path in (main, sub):
            with open(path, "ab") as handle:
                handle.write(encoded([reply(50, "x", None, "late-" + os.path.basename(path), 5)]))
        parsed, found = scan()
        self.assertEqual(parsed, {SID + ".jsonl": 1, "agent-a.jsonl": 1})
        self.assertEqual(found, scan(cached=False)[1])


if __name__ == "__main__":
    unittest.main()
