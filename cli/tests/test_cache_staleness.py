"""Persistent caches must give the same answer as a --no-cache run after the
inputs they summarize change (nested repos, new remotes, in-place updates)."""

import json
import os
import shutil
import sqlite3
import tempfile
import unittest
from unittest import mock

from kanjo import disk, winsupport, zstdio
from kanjo.cache import RepoCache, SessionCache, _dump_session
from kanjo.export import ScanResult, build_export, build_family_report, build_public_summary, scan
from kanjo.identity import Resolver
from kanjo.ledger import Ledger
from kanjo.sources import claude, grok_bot, kimicode, qwen
from kanjo.sources.base import Message, ParseError, Session, open_sqlite_ro
from tests.support import ALICE, FIXTURES, FakeFS
from tests.test_claude_side_calls import SID, SONNET, T0, cost, msg, write as claude_log

MONO = ALICE + "/code/mono"
SUB = MONO + "/tools/sub"
PROJ = ALICE + "/code/proj"


def make_session(sid, cwd, calls=(), msg_count=2, t0=1790000000.0, agent="claude"):
    s = Session(id=sid, agent=agent, file="/x/" + sid, cwd=cwd)
    s.note_cwd(cwd)
    s.tool_paths = [list(c) for c in calls]
    s.messages = [Message(ts=t0 + i, model="claude-opus-4-5", input=100, output=100,
                          cwd=cwd, branch="main", key="%s:m%d" % (sid, i))
                  for i in range(msg_count)]
    for m in s.messages:
        s.note_time(m.ts)
    return s


def project_summary(doc):
    return sorted((p["id"], p["remote"], round(p["cost"], 6),
                   sorted(d["id"] for d in p["sessions_detail"])) for p in doc["projects"])


class NestedRepoCacheTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.fs = FakeFS()

    def tearDown(self):
        self.fs.cleanup()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_cached_outer_ancestor_does_not_hide_nested_repo(self):
        self.fs.repo(MONO, [("origin", "https://github.com/alice/mono.git")])
        self.fs.repo(SUB, [("origin", "https://github.com/alice/sub.git")])
        self.fs.write(MONO + "/tools/README.md", "")
        self.fs.write(SUB + "/src/a.py", "")
        cache = RepoCache(self.tmp)
        r1 = Resolver(fs_root=self.fs.root, home=ALICE, repo_cache=cache)
        self.assertEqual(r1.resolve(MONO + "/tools/README.md").id, "github.com/alice/mono")
        cache.save()

        cache = RepoCache(self.tmp)
        r2 = Resolver(fs_root=self.fs.root, home=ALICE, repo_cache=cache)
        self.assertEqual(r2.resolve(SUB + "/src/a.py").id, "github.com/alice/sub")
        self.assertEqual(r2.resolve(SUB + "/src").id, "github.com/alice/sub")
        self.assertEqual(r2.resolve(MONO + "/tools").id, "github.com/alice/mono")


class RemoteChangeCacheTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.fs = FakeFS()
        self.fs.repo(PROJ)
        self.fs.write(PROJ + "/src/a.py", "")

    def tearDown(self):
        self.fs.cleanup()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def export(self, sessions, cached=True):
        return build_export(scan_result=ScanResult(list(sessions), [], {}),
                            cache=SessionCache(self.tmp) if cached else None,
                            home=ALICE, fs_root=self.fs.root)

    def add_remote(self):
        cfg = self.fs.real(PROJ + "/.git/config")
        st = os.stat(cfg)
        with open(cfg, "a", encoding="utf-8") as handle:
            handle.write('[remote "origin"]\n\turl = https://github.com/alice/proj.git\n')
        os.utime(cfg, ns=(st.st_atime_ns, st.st_mtime_ns + 5 * 10 ** 9))

    def test_remote_added_after_first_scan(self):
        s1 = make_session("s1", PROJ, [[PROJ + "/src/a.py"]])
        first = self.export([s1])
        self.assertEqual([p["id"] for p in first["projects"]], [PROJ])
        self.add_remote()
        s2 = make_session("s2", PROJ, [[PROJ + "/src/a.py"]], t0=1790100000.0)
        cached = self.export([s1, s2])
        fresh = self.export([s1, s2], cached=False)
        self.assertEqual(project_summary(cached), project_summary(fresh))
        self.assertEqual([p["id"] for p in cached["projects"]], ["github.com/alice/proj"])

    def test_unchanged_inputs_reuse_cached_decisions(self):
        from unittest import mock
        from kanjo import attribution as attr
        sessions = [make_session("s1", PROJ, [[PROJ + "/src/a.py"]]),
                    make_session("s2", PROJ, [[PROJ + "/src/a.py", PROJ + "/src"]], t0=1790100000.0)]
        self.export(sessions)
        with mock.patch.object(attr, "decide", wraps=attr.decide) as decide:
            self.export(sessions)
        self.assertEqual(decide.call_count, 0)

    def test_repo_cache_entry_expires_when_config_changes(self):
        cache = RepoCache(self.tmp)
        Resolver(fs_root=self.fs.root, home=ALICE, repo_cache=cache).resolve(PROJ + "/src")
        cache.save()
        self.add_remote()
        cache = RepoCache(self.tmp)
        r = Resolver(fs_root=self.fs.root, home=ALICE, repo_cache=cache)
        self.assertEqual(r.resolve(PROJ + "/src").id, "github.com/alice/proj")


class InPlaceUpdateCacheTest(unittest.TestCase):
    export = RemoteChangeCacheTest.export
    tearDown = RemoteChangeCacheTest.tearDown

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.fs = FakeFS()
        self.fs.repo(PROJ, [("origin", "https://github.com/alice/proj.git")])
        self.fs.write(PROJ + "/src/a.py", "")

    def details(self, doc):
        return sorted((d["id"], d["title"], round(d["cost"], 6), d["tokens"]["output"])
                      for p in doc["projects"] for d in p["sessions_detail"])

    def test_tokens_rewritten_in_place_and_title_change(self):
        before = make_session("ses_00", PROJ, [[PROJ + "/src/a.py"]], agent="opencode")
        before.title = "hello 0"
        before.messages[-1].output = 10
        self.export([before])
        after = make_session("ses_00", PROJ, [[PROJ + "/src/a.py"]], agent="opencode")
        after.title = "Fix login redirect"
        after.messages[-1].output = 20000
        cached = self.export([after])
        fresh = self.export([after], cached=False)
        self.assertEqual(self.details(cached), self.details(fresh))
        self.assertEqual(self.details(cached)[0][1], "Fix login redirect")
        self.assertEqual(cached["totals"]["cost"], fresh["totals"]["cost"])


class RefreshedSignatureTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.db = os.path.join(self.tmp, "opencode.db")
        with open(self.db, "w", encoding="utf-8") as handle:
            handle.write("v1")
        self.calls = 0

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def parse(self, path, parent):
        self.calls += 1
        sid = path.split("::", 1)[1]
        return make_session(sid, PROJ, agent="opencode")

    def scan(self, n=20):
        self.calls = 0
        cache = SessionCache(os.path.join(self.tmp, "cache"))
        for i in range(n):
            cache.get("opencode", "%s::ses_%02d" % (self.db, i), None, self.parse)
        cache.save()
        return self.calls

    def touch_db(self):
        st = os.stat(self.db)
        with open(self.db, "a", encoding="utf-8") as handle:
            handle.write("x")
        os.utime(self.db, ns=(st.st_atime_ns, st.st_mtime_ns + 10 ** 9))

    def test_unchanged_sessions_are_not_reparsed_after_db_write(self):
        self.assertEqual(self.scan(), 20)
        self.assertEqual(self.scan(), 0)
        self.touch_db()
        self.assertEqual(self.scan(), 20)   # content unchanged, but the sig moved
        self.assertEqual(self.scan(), 0)
        self.assertEqual(self.scan(), 0)

    def test_refreshed_signature_survives_full_rewrite(self):
        self.assertEqual(self.scan(600), 600)
        self.touch_db()
        self.assertEqual(self.scan(600), 600)
        self.assertEqual(self.scan(600), 0)


class UnreadableLogTest(unittest.TestCase):
    """A log that another program holds open for a moment must not lose its usage."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.addCleanup(winsupport.unread.clear)
        self.log = os.path.join(self.tmp, "s1.jsonl")
        self.calls = 0

    def append(self):
        with open(self.log, "a", encoding="utf-8") as handle:
            handle.write("line\n")

    def get(self, error=None):
        """Number of messages that one run of kanjo sees."""
        def parse(path, parent):
            self.calls += 1
            if error is not None:
                raise error
            with open(path, encoding="utf-8") as handle:
                return make_session("s1", PROJ, msg_count=len(handle.readlines()))
        cache = SessionCache(os.path.join(self.tmp, "cache"))
        try:
            return len(cache.get("claude", self.log, None, parse).messages)
        finally:
            cache.save()

    def test_a_failed_read_keeps_the_last_result_and_is_tried_again(self):
        held = PermissionError(13, "Permission denied", self.log)
        for error in (ParseError(str(held)), held, ParseError("cannot open database x.db: database is locked")):
            with self.subTest(error=repr(error)):
                self.append()
                before = self.get()
                self.append()
                self.assertEqual(self.get(error), before)
                self.assertEqual(self.get(error), before)
                self.assertEqual(self.get(), before + 1)

    def test_a_first_read_that_fails_is_tried_again(self):
        self.append()
        with self.assertRaises(ParseError):
            self.get(ParseError("[Errno 13] Permission denied"))
        self.assertEqual(self.get(), 1)

    def test_a_failure_recorded_by_an_older_version_is_tried_again(self):
        self.append()
        self.get()
        cache = SessionCache(os.path.join(self.tmp, "cache"))
        (key, entry), = cache.entries.items()
        cache.entries[key] = {"sig": entry["sig"], "error": "[Errno 13] Permission denied: 's1.jsonl'"}
        cache.used.add(key)
        cache.dirty = True
        cache.dirty_keys.add(key)
        cache.save()
        self.assertEqual(self.get(), 1)

    def test_a_format_error_is_still_remembered(self):
        self.append()
        for _ in range(3):
            with self.assertRaises(ParseError):
                self.get(ParseError("not a Claude Code log"))
        self.assertEqual(self.calls, 1)

    @unittest.skipUnless(os.name == "nt", "locks part of a file as Windows programs can")
    def test_a_log_that_is_really_locked(self):
        import msvcrt
        row = {"type": "assistant", "sessionId": "s1", "timestamp": "2026-10-01T10:00:00.000Z", "cwd": PROJ}
        def grow(n):
            with open(self.log, "a", encoding="utf-8") as handle:
                handle.write(json.dumps(dict(row, uuid="u%d" % n, requestId="r%d" % n, message={
                    "id": "m%d" % n, "role": "assistant", "model": "claude-opus-4-5", "content": [],
                    "usage": {"input_tokens": 10, "output_tokens": 10}})) + "\n")

        def messages():
            cache = SessionCache(os.path.join(self.tmp, "cache"))
            try:
                return len(cache.get("claude", self.log, None, claude.parse_file).messages)
            finally:
                cache.save()
        grow(1)
        self.assertEqual(messages(), 1)
        grow(2)
        with open(self.log, "r+b") as other:
            msvcrt.locking(other.fileno(), msvcrt.LK_NBLCK, 1)
            self.assertEqual(messages(), 1)
            other.seek(0)
            msvcrt.locking(other.fileno(), msvcrt.LK_UNLCK, 1)
        self.assertEqual(messages(), 2)


class UnreadableSideFileTest(unittest.TestCase):
    """Some agents keep the project, the title or the usage in a file beside the log."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.addCleanup(winsupport.unread.clear)
        self.blocked = None

    def scan(self, agent, logs, run):
        real = open

        def maybe_open(path, *args, **kwargs):
            if self.blocked and not isinstance(path, int) and os.path.basename(os.fspath(path)) == self.blocked:
                raise PermissionError(13, "Permission denied", path)
            return real(path, *args, **kwargs)

        cache = SessionCache(os.path.join(self.tmp, run, "cache"))
        winsupport.unread.clear()
        with mock.patch("builtins.open", maybe_open):
            result = scan({agent: [logs]}, cache=cache, ledger=Ledger(os.path.join(self.tmp, run, "data")))
        return [json.dumps(_dump_session(s), sort_keys=True) for s in result.sessions]

    def test_the_next_run_reads_it_again(self):
        for agent, side in (("grok", "summary.json"), ("copilot", "workspace.yaml"), ("kimicode", "state.json"),
                            ("grok_bot", "roster.blob"), ("grok_bot", "transcript.blob"),
                            ("qwen", "token-usage-2026-10.jsonl")):
            with self.subTest(agent=agent, side=side):
                name = agent + "-" + side
                logs = os.path.join(self.tmp, name, "logs")
                shutil.copytree(os.path.join(FIXTURES, agent, "sessions" if agent == "grok" else ""), logs)
                self.blocked = side
                partial = self.scan(agent, logs, name)
                self.assertTrue(winsupport.unread)
                self.blocked = None
                after = self.scan(agent, logs, name)
                self.assertFalse(winsupport.unread)
                self.assertTrue(after)
                self.assertNotEqual(partial, after)
                self.assertEqual(after, self.scan(agent, logs, name + "-fresh"))

    def test_a_log_that_is_read_twice(self):
        logs = os.path.join(self.tmp, "logs")
        shutil.copytree(os.path.join(FIXTURES, "grok_bot"), logs)
        grok_bot.discover([logs])  # the kind of each file is known now, only the parser opens it again
        self.blocked = "transcript.blob"
        self.assertEqual(self.scan("grok_bot", logs, "run"), [])
        self.blocked = None
        self.assertEqual(len(self.scan("grok_bot", logs, "run")), 1)

    def test_nothing_is_read_again_while_the_side_file_stays_closed(self):
        logs = os.path.join(self.tmp, "logs")
        shutil.copytree(os.path.join(FIXTURES, "kimicode"), logs)
        self.blocked = "state.json"
        with mock.patch.object(kimicode, "parse_file", side_effect=kimicode.parse_file) as parse:
            first = self.scan("kimicode", logs, "run")
            calls = parse.call_count
            self.assertGreater(calls, 0)
            for _ in range(2):
                self.assertEqual(self.scan("kimicode", logs, "run"), first)
                self.assertTrue(winsupport.unread)  # what is built on it is not final either
            self.assertEqual(parse.call_count, calls)
            self.blocked = None
            self.assertNotEqual(self.scan("kimicode", logs, "run"), first)
            again = parse.call_count
            self.assertGreater(again, calls)
            self.scan("kimicode", logs, "run")
            self.assertEqual(parse.call_count, again)

    def test_a_sub_agent_log_whose_usage_is_needed_beside_a_total(self):
        logs = os.path.join(self.tmp, "logs", "project")
        claude_log(os.path.join(logs, SID, "subagents", "agent-a.jsonl"), [msg(T0, "m2", 2000, 200)])
        claude_log(os.path.join(logs, SID + ".jsonl"), [
            msg(T0, "m1", 1000, 100), cost(T0 - 10, (SONNET, 9000, 900, 0, 0, 0))])
        root = os.path.dirname(logs)
        self.blocked = "agent-a.jsonl"
        partial = self.scan("claude", root, "run")
        self.blocked = None
        after = self.scan("claude", root, "run")
        self.assertNotEqual(partial, after)
        self.assertEqual(after, self.scan("claude", root, "fresh"))
        self.assertFalse(winsupport.unread)

    def rows(self, run):
        entries = Ledger(os.path.join(self.tmp, run, "data")).entries
        return {key.split("\0")[1]: bool(entry.get("partial")) for key, entry in entries.items() if "session" in entry}

    def test_an_incomplete_result_gives_way_to_the_complete_one(self):
        logs = os.path.join(self.tmp, "logs")
        shutil.copytree(os.path.join(FIXTURES, "kimicode"), logs)
        state = next(os.path.join(folder, "state.json") for folder, _, names in os.walk(logs) if "state.json" in names)
        with open(state, "w", encoding="utf-8") as handle:
            json.dump({"id": "real-id", "cwd": "/Users/alice/code/app"}, handle)
        self.blocked = "state.json"
        for _ in range(2):
            self.scan("kimicode", logs, "run")
            self.assertEqual(self.rows("run"), {"kimi-sess-1": True})
        self.blocked = None
        for _ in range(2):
            self.scan("kimicode", logs, "run")
            self.assertEqual(self.rows("run"), {"real-id": False})  # not two sessions once the logs are gone

    def test_a_recorded_result_stays_while_a_file_beside_a_grown_log_is_closed(self):
        logs = os.path.join(self.tmp, "logs")
        shutil.copytree(os.path.join(FIXTURES, "qwen"), logs)
        self.scan("qwen", logs, "run")
        before = self.rows("run")
        self.assertEqual(len(before), 1)
        chat = next(os.path.join(folder, names[0]) for folder, _, names in os.walk(logs)
                    if os.path.basename(folder) == "chats")
        with open(chat, "a", encoding="utf-8") as handle:
            handle.write('{"type": "user", "timestamp": "2026-10-15T14:10:00Z"}\n')
        self.blocked = "token-usage-2026-10.jsonl"
        qwen._USAGE_CACHE.clear()  # a new process has read nothing yet
        qwen._USAGE_BY_SID.clear()
        for _ in range(2):
            self.scan("qwen", logs, "run")
            self.assertTrue(winsupport.unread)
            self.assertEqual(self.rows("run"), before)

    def test_logs_that_were_not_read_do_not_count_as_imported(self):
        ledger = Ledger(os.path.join(self.tmp, "ledger"))
        for name, error in (("locked", "[Errno 13] Permission denied: 'a'"), ("odd", "not a log"), ("empty", None)):
            ledger.note_unparsed("claude", os.path.join(self.tmp, name), error=error)
        for name, partial in (("whole", False), ("part", True)):
            ledger.note_file(make_session(name, ALICE, []), os.path.join(self.tmp, name), partial=partial)
        self.assertEqual({os.path.basename(path) for path in disk._imported_index(ledger)["claude"]},
                         {"odd", "empty", "whole"})

    def test_a_log_that_could_not_be_opened_gets_no_row(self):
        logs = os.path.join(self.tmp, "logs", "project")
        claude_log(os.path.join(logs, SID + ".jsonl"), [msg(T0, "m1", 1000, 100)])
        self.blocked = SID + ".jsonl"
        self.scan("claude", os.path.dirname(logs), "run")
        self.assertEqual(Ledger(os.path.join(self.tmp, "run", "data")).entries, {})

    def test_replies_that_are_still_in_the_wal_file(self):
        path = os.path.join(self.tmp, "a.db")
        connection = sqlite3.connect(path)
        connection.execute("CREATE TABLE t (x)")
        connection.commit()
        connection.close()
        with open(path + "-wal", "wb") as handle:
            handle.write(b"x")
        copy = shutil.copy2

        def held(source, target):
            if source.endswith("-wal"):
                raise PermissionError(13, "Permission denied", source)
            return copy(source, target)

        connect = sqlite3.connect

        def busy(name, *args, **kwargs):
            if str(name).startswith("file:"):
                raise sqlite3.OperationalError("unable to open database file")
            return connect(name, *args, **kwargs)

        winsupport.unread.clear()
        with mock.patch("shutil.copy2", held), mock.patch("sqlite3.connect", busy), open_sqlite_ro(path) as opened:
            self.assertEqual(opened.execute("SELECT count(*) FROM t").fetchone(), (0,))
        self.assertEqual(winsupport.unread, [path + "-wal"])

    def test_a_session_that_is_a_folder_can_be_readable(self):
        self.assertTrue(winsupport.readable(self.tmp))

    def test_what_counts_as_unread(self):
        for error, counts in ((PermissionError(13, "Permission denied"), True), (OSError(22, "Invalid argument"), True),
                              (ParseError("[Errno 13] Permission denied: 'a'"), True),
                              (ParseError("cannot open database a.db: database is locked"), True),
                              (FileNotFoundError(2, "No such file"), False), (NotADirectoryError(20, "x"), False),
                              (ParseError("[Errno 2] No such file or directory: 'a'"), False),
                              (OSError("no zstd decoder available"), False), (ParseError("not a log"), False)):
            with self.subTest(error=repr(error)):
                winsupport.unread.clear()
                winsupport.note_unread("a", error)
                self.assertEqual(winsupport.unread, ["a"] if counts else [])

    def test_a_compressed_log_that_cannot_be_opened_does_not_look_like_a_missing_decoder(self):
        self.blocked = "a.jsonl.zst"
        with mock.patch("builtins.open", side_effect=PermissionError(13, "Permission denied")):
            with self.assertRaises(PermissionError):
                zstdio.open_zstd(os.path.join(self.tmp, "a.jsonl.zst"))

    def test_a_missing_side_file_is_nothing_to_wait_for(self):
        logs = os.path.join(self.tmp, "logs")
        shutil.copytree(os.path.join(FIXTURES, "kimicode"), logs)
        for folder, _, names in os.walk(logs):
            for name in names:
                if name in ("state.json", "kimi.json"):
                    os.remove(os.path.join(folder, name))
        self.assertTrue(self.scan("kimicode", logs, "run"))
        self.assertFalse(winsupport.unread)


class SummaryPathCacheTest(unittest.TestCase):
    """Family reports and public summaries share the cache dir with exports."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.fs = FakeFS()

    def tearDown(self):
        self.fs.cleanup()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def kw(self, sessions, cached=True):
        return dict(scan_result=ScanResult(list(sessions), [], {}),
                    cache=SessionCache(self.tmp) if cached else None,
                    home=ALICE, fs_root=self.fs.root)

    def test_public_summary_first_does_not_leak_unprewarmed_decisions(self):
        live, gone = ALICE + "/code/r", ALICE + "/code/r-old"
        self.fs.repo(live, [("origin", "https://github.com/alice/r.git")])
        self.fs.write(live + "/src/main.py", "")
        s1 = make_session("s1", gone, [[gone + "/src/main.py"]], agent="codex")
        s1.remote_hints = {gone: "git@github.com:alice/r.git"}
        s2 = make_session("s2", live, [[live + "/src/main.py"]], t0=1790100000.0)
        build_public_summary(**self.kw([s1, s2]))
        cached = build_export(**self.kw([s1, s2]))
        fresh = build_export(**self.kw([s1, s2], cached=False))
        self.assertEqual(project_summary(cached), project_summary(fresh))
        self.assertEqual([p["id"] for p in fresh["projects"]], ["github.com/alice/r"])

    def test_family_report_keeps_export_cache_warm(self):
        from unittest import mock
        from kanjo import attribution as attr
        app, wt = ALICE + "/code/app", ALICE + "/code/app-wt"
        self.fs.repo(app, [("origin", "https://github.com/alice/app.git")])
        self.fs.worktree(app, wt)
        self.fs.write(app + "/src/a.py", "")
        self.fs.write(wt + "/src/a.py", "")
        sessions = [make_session("s1", app, [[app + "/src/a.py"]]),
                    make_session("s2", wt, [[wt + "/src/a.py"]], t0=1790100000.0)]
        build_export(**self.kw(sessions))
        build_family_report(**self.kw(sessions))
        with mock.patch.object(attr, "decide", wraps=attr.decide) as decide:
            cached = build_export(**self.kw(sessions))
        self.assertEqual(decide.call_count, 0)
        fresh = build_export(**self.kw(sessions, cached=False))
        self.assertEqual(project_summary(cached), project_summary(fresh))


if __name__ == "__main__":
    unittest.main()
