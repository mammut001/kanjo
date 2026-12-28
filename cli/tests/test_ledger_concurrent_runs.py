"""Two exports at the same time (the menu bar app and a terminal) share one ledger."""

import errno
import json
import os
import shutil
import tempfile
import threading
import time
import unittest
from unittest import mock

from kanjo import atomic_io, export
from kanjo.atomic_io import file_lock
from kanjo.cache import SessionCache
from kanjo.export import scan
from kanjo.ledger import Ledger
from kanjo.sources.base import Message, Session


def session(sid, output):
    s = Session(id=sid, agent="claude", file="/logs/%s.jsonl" % sid)
    s.messages = [Message(ts=1.0, model="m", input=0, output=output, cache_read=0, cache_write=0, key=sid)]
    return s


class ConcurrentLedgerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-ledger-two-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.log = os.path.join(self.tmp, "a.jsonl")
        self.write_log("1")

    def write_log(self, text):
        with open(self.log, "w", encoding="utf-8") as fh:
            fh.write(text)

    def outputs(self):
        entries = Ledger(self.tmp).entries.values()
        return sorted(sum(m[3] for m in e["session"]["messages"]) for e in entries)

    def test_a_full_rewrite_keeps_what_another_run_added(self):
        first = Ledger(self.tmp)
        first.note_file(session("a", 1), self.log)
        first.save()

        slow = Ledger(self.tmp)
        self.assertEqual(len(slow.entries), 1)
        other = Ledger(self.tmp)
        self.write_log("longer")
        other.note_file(session("a", 2), self.log)
        other.note_file(session("b", 3), self.log + ".b")
        other.save()

        for n in range(501):  # more than fits the journal: the whole ledger is rewritten
            slow.note_file(session("n%d" % n, 100), self.log + str(n))
        slow.save()
        self.assertFalse(os.path.exists(slow.journal_path))
        self.assertEqual(self.outputs()[:2], [2, 3])
        self.assertEqual(len(self.outputs()), 503)

    def test_a_slow_run_does_not_put_an_older_version_back(self):
        slow = Ledger(self.tmp)
        slow.note_file(session("a", 1), self.log)
        other = Ledger(self.tmp)
        self.write_log("longer")
        other.note_file(session("a", 2), self.log)
        other.save()
        slow.save()
        self.assertEqual(self.outputs(), [2])

    def test_lock_waits_for_the_other_process_and_then_gives_up(self):
        path = os.path.join(self.tmp, "ledger.lock")
        order = []

        def second():
            with file_lock(path):
                order.append("second")

        with file_lock(path):
            thread = threading.Thread(target=second)
            thread.start()
            time.sleep(0.1)
            order.append("first")
        thread.join()
        self.assertEqual(order, ["first", "second"])

        with file_lock(path):
            with file_lock(path, timeout=0.05):
                order.append("without")
        self.assertEqual(order[-1], "without")

    @unittest.skipIf(atomic_io.fcntl is None, "uses flock")
    def test_a_drive_without_locks_does_not_make_every_run_wait(self):
        ran = []
        unsupported = OSError(errno.ENOTSUP, "Operation not supported")
        with mock.patch.object(atomic_io.fcntl, "flock", side_effect=unsupported), \
                mock.patch.object(atomic_io.time, "sleep", side_effect=AssertionError("waited")):
            with file_lock(os.path.join(self.tmp, "ledger.lock")):
                ran.append(1)
        self.assertEqual(ran, [1])

    def test_a_folder_that_cannot_be_written_does_not_stop_the_run(self):
        ran = []
        with file_lock(os.path.join(self.tmp, "missing", "ledger.lock")):
            ran.append(1)
        self.assertEqual(ran, [1])


class LogGrowsDuringTheScanTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-ledger-grow-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        env = mock.patch.dict(os.environ, {"KANJO_CACHE_DIR": os.path.join(self.tmp, "cache"),
                                           "KANJO_DATA_DIR": os.path.join(self.tmp, "data")})
        env.start()
        self.addCleanup(env.stop)
        self.log = os.path.join(self.tmp, "logs", "-p", "s.jsonl")
        os.makedirs(os.path.dirname(self.log))

    def append(self, n):
        with open(self.log, "a", encoding="utf-8") as fh:
            fh.write(json.dumps({
                "type": "assistant", "sessionId": "s", "cwd": "/p", "requestId": "r%d" % n,
                "timestamp": "2026-10-01T10:00:00Z",
                "message": {"id": "m%d" % n, "role": "assistant", "model": "claude-opus-4-8",
                            "usage": {"input_tokens": 0, "output_tokens": 10}}}) + "\n")

    def scan(self, cached):
        result = scan({"claude": [os.path.join(self.tmp, "logs")]}, cache=SessionCache() if cached else None)
        return sum(m.output for s in result.sessions for m in s.messages)

    def check(self, cached):
        self.append(1)
        real = export._follow_parents

        def written_after_parsing(sessions):
            if written_after_parsing.first:
                written_after_parsing.first = False
                self.append(2)
            real(sessions)

        written_after_parsing.first = True
        with mock.patch.object(export, "_follow_parents", written_after_parsing):
            self.assertEqual(self.scan(cached), 10)
        self.assertEqual(self.scan(cached), 20)
        os.remove(self.log)
        self.assertEqual(self.scan(cached), 20)

    def test_with_the_parse_cache(self):
        self.check(True)

    def test_without_the_parse_cache(self):
        self.check(False)

    def test_a_session_left_to_the_next_run_is_recorded_by_it(self):
        """Another run saves something unrelated while this one scans, and the log changes in a
        way that adds nothing (one write to a database moves the signature of all its sessions)."""
        for rows in (0, 501):  # both ways the parse cache is saved
            with self.subTest(rows=rows):
                shutil.rmtree(os.path.join(self.tmp, "cache"), True)
                shutil.rmtree(os.path.join(self.tmp, "data"), True)
                os.makedirs(os.path.dirname(self.log), exist_ok=True)
                open(self.log, "w").close()
                self.append(1)
                self.assertEqual(self.scan(True), 10)
                self.append(2)
                real = export._follow_parents

                def meanwhile(sessions):
                    other = Ledger()
                    other.note_file(session("z", 1), os.path.join(self.tmp, "z.jsonl"))
                    other.save()
                    with open(self.log, "a", encoding="utf-8") as fh:
                        fh.write("\n")
                    real(sessions)

                with mock.patch.object(export, "_follow_parents", meanwhile):
                    self.scan(True)
                if rows:
                    os.remove(SessionCache().journal_path)
                self.scan(True)
                os.remove(self.log)
                self.assertEqual(self.scan(True), 21)  # 20 and the other run's 1


if __name__ == "__main__":
    unittest.main()
