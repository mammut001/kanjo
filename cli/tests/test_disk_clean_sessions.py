"""``disk clean`` on sessions made of several files: never half of one, never an unimported log."""

import os
import shutil
import sqlite3
import tempfile
import time
import unittest
from unittest import mock

from kanjo import disk
from kanjo.export import scan
from kanjo.ledger import Ledger

FIXTURES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures")
DAY = 86400


class CleanSessionsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = os.path.realpath(tempfile.mkdtemp(prefix="kanjo-clean-sessions-"))
        self.addCleanup(shutil.rmtree, self.tmp, ignore_errors=True)
        env = {"KANJO_DATA_DIR": os.path.join(self.tmp, "data"),
               "KANJO_CACHE_DIR": os.path.join(self.tmp, "cache"),
               "KANJO_CONFIG_DIR": os.path.join(self.tmp, "config"),
               "KANJO_NO_NETWORK": "1"}
        patcher = mock.patch.dict(os.environ, env)
        patcher.start()
        self.addCleanup(patcher.stop)
        self.now = time.time()
        self.old = self.now - 90 * DAY

    def fixture(self, agent):
        root = os.path.join(self.tmp, agent)
        shutil.copytree(os.path.join(FIXTURES, agent), root)
        self.age(root, self.old)
        return root

    def age(self, root, ts):
        for folder, _dirs, names in os.walk(root):
            for name in names:
                os.utime(os.path.join(folder, name), (ts, ts))

    def write(self, path, text="x", ts=None):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(text)
        os.utime(path, (ts or self.old,) * 2)
        return path

    def roots(self, agent, root):
        roots = {key: None for key in disk.default_roots()}
        roots.update(claude_projects=[], codex_dirs=[], antigravity_dirs=[], repos=[])
        roots["claude_projects" if agent == "claude" else agent] = [root] if agent == "claude" else root
        return roots

    def entry(self, agent, root):
        doc = disk.report(roots=self.roots(agent, root), now=self.now, ledger=Ledger())
        return next(e for group in doc["agents"] for e in group["entries"] if e["kind"] == "sessions")

    def clean(self, agent, root, days=30):
        eid = self.entry(agent, root)["id"]
        return disk.clean([eid], older_than_days=days, yes=True, roots=self.roots(agent, root),
                          now=self.now, ledger=Ledger(), trash_dir=os.path.join(self.tmp, "trash"))

    def files(self, root):
        return {os.path.join(folder, name) for folder, _dirs, names in os.walk(root) for name in names}

    # ---- logs that were never imported ----
    def test_every_file_based_tool_reports_its_unimported_logs(self):
        for agent in ("kimicode", "musecode", "openclaw", "copilot", "qwenwork", "trae"):
            with self.subTest(agent=agent):
                entry = self.entry(agent, self.fixture(agent))
                self.assertGreater(entry["log_files"], 0)
                self.assertEqual(entry["blocked"], ["not_imported"])

    def test_unimported_logs_stay(self):
        for agent in ("kimicode", "musecode", "openclaw", "copilot", "qwenwork", "trae"):
            root = self.fixture(agent)
            before = self.files(root)
            for days in (30, None):
                with self.subTest(agent=agent, days=days):
                    done = self.clean(agent, root, days)
                    self.assertEqual(done["moved"], [])
                    self.assertIn("not_imported", [item["reason"] for item in done["skipped"]])
                    self.assertEqual(self.files(root), before)

    def test_openclaw_database_of_an_agent_counts_as_a_log(self):
        root = os.path.join(self.tmp, "openclaw")
        db = os.path.join(root, "agents", "main", "agent.sqlite")
        os.makedirs(os.path.dirname(db))
        os.makedirs(os.path.join(root, "state"))
        with sqlite3.connect(db) as conn:
            conn.execute("CREATE TABLE transcript_events (session_id TEXT, event_json TEXT)")
            conn.execute("INSERT INTO transcript_events VALUES ('s1', '{}')")
        conn.close()
        with sqlite3.connect(os.path.join(root, "state", "openclaw.sqlite")) as conn:
            conn.execute("CREATE TABLE agent_databases (path TEXT)")
            conn.execute("INSERT INTO agent_databases VALUES ('agents/main/agent.sqlite')")
        conn.close()
        self.age(root, self.old)
        self.assertEqual(self.entry("openclaw", root)["blocked"], ["not_imported"])
        self.assertEqual(self.clean("openclaw", root)["moved"], [])
        self.assertTrue(os.path.exists(db))

    # ---- sessions still in use ----
    def test_live_session_keeps_its_old_files(self):
        for agent, log in (("copilot", "events.jsonl"), ("kimicode", "wire.jsonl"), ("musecode", "session.jsonl")):
            root = self.fixture(agent)
            path = next(p for p in sorted(self.files(root)) if p.endswith(os.sep + log))
            os.utime(path, (self.now - DAY,) * 2)
            self.write(os.path.join(os.path.dirname(path), "files", "notes.md"))
            scan({agent: [root]}, cache=None)
            before = self.files(root)
            with self.subTest(agent=agent):
                self.assertEqual(self.clean(agent, root)["moved"], [])
                self.assertEqual(self.files(root), before)

    def test_finished_session_moves_as_a_whole(self):
        root = self.fixture("copilot")
        scan({"copilot": [root]}, cache=None)
        state = os.path.join(root, "session-state")
        before = self.files(state)
        self.assertGreater(len(before), 1)
        self.assertEqual(set(self.clean("copilot", root)["moved"]), before)

    def test_claude_session_folder_follows_its_own_log(self):
        projects = os.path.join(self.tmp, "projects")
        line = '{"type":"user","timestamp":"2026-01-01T00:00:00Z","message":{"content":"hi"}}\n'
        slug = os.path.join(projects, "-Users-me-app")
        live = self.write(os.path.join(slug, "live.jsonl"), line, self.now - DAY)
        live_agent = self.write(os.path.join(slug, "live", "subagents", "agent-a.jsonl"), line)
        live_result = self.write(os.path.join(slug, "live", "tool-results", "r.txt"))
        done_log = self.write(os.path.join(slug, "done.jsonl"), line)
        done_result = self.write(os.path.join(slug, "done", "tool-results", "r.txt"))
        # Resumed through a sub-agent only: the main log belongs to the same session.
        parent = self.write(os.path.join(slug, "parent.jsonl"), line)
        self.write(os.path.join(slug, "parent", "subagents", "agent-b.jsonl"), line, self.now - DAY)
        scan({"claude": [projects]}, cache=None)
        moved = set(self.clean("claude", projects)["moved"])
        self.assertEqual(moved, {done_log, done_result})
        for path in (live, live_agent, live_result, parent):
            self.assertTrue(os.path.exists(path), path)

    def test_database_with_new_changes_in_its_side_file_stays(self):
        root = os.path.join(self.tmp, "conversations")
        db = self.write(os.path.join(root, "c1.db"))
        wal = self.write(os.path.join(root, "c1.db-wal"), ts=self.now - DAY)
        files = disk._SessionFiles(root, [(db, None)], {db}, self.now, 30)
        self.assertTrue(files.in_use(db))
        self.assertTrue(files.in_use(wal))
        self.assertTrue(disk._SessionFiles(root, [(db, None)], set(), self.now, 30).not_imported(wal))


if __name__ == "__main__":
    unittest.main()
