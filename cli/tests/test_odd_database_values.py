"""One odd cell or field costs that value, not the session (SQLite sources and the remaining JSON ones)."""

import json
import os
import shutil
import sqlite3
import tempfile
import unittest

from kanjo.export import SOURCES
from kanjo.sources.base import epoch_seconds

FIXTURES = os.path.join(os.path.dirname(__file__), "fixtures")

# agent, fixture, database, table, columns with token counts, time columns
TABLES = [
    ("copilot", "copilot_db", "session-store.db", "assistant_usage_events",
     ["input_tokens", "output_tokens", "cache_read_tokens", "cache_write_tokens", "reasoning_tokens"], ["created_at"]),
    ("minimax", "minimax", "sqlite.db", "token_usage",
     ["input_tokens", "output_tokens", "cache_read_tokens", "cache_write_tokens", "reasoning_tokens"], ["ts"]),
    ("hermes", "hermes", "state.db", "session_model_usage",
     ["input_tokens", "output_tokens", "cache_read_tokens", "cache_write_tokens", "reasoning_tokens"], ["first_seen"]),
    ("zcode", "zcode", "cli/db/db.sqlite", "model_usage",
     ["output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens", "reasoning_tokens"], ["completed_at"]),
]
# agent, fixture, database, table, JSON column, path to one token count
JSON_COLUMNS = [
    ("opencode", "opencode", "opencode.db", "message", "data", ("tokens", "output")),
    ("mimocode", "mimocode", "data/mimocode.db", "message", "data", ("tokens", "output")),
    ("devin", "devin", "cli/sessions.db", "message_nodes", "chat_message", ("metadata", "metrics", "output_tokens")),
    ("qoderwork", "qoderwork", "data/agents.db", "messages", "metadata", ("outputTokens",)),
    ("qoder_ide", "qoder_ide", "SharedClientCache/cache/db/local.db", "chat_message", "token_info", ("completion_tokens",)),
]
# agent, fixture, field path, only in rows that have it
JSON_LINES = [
    ("qwen", ("outputTokens",)),
    ("kimicode", ("usage", "output")),
    ("qwenwork", ("request_id",)),
    ("copilot", ()),
]


class OddDatabaseValuesTest(unittest.TestCase):
    def copy(self, fixture):
        tmp = tempfile.mkdtemp(prefix="kanjo-odd-")
        self.addCleanup(shutil.rmtree, tmp, True)
        root = os.path.join(tmp, "logs")
        shutil.copytree(os.path.join(FIXTURES, fixture), root)
        return root

    def sessions(self, agent, root):
        module = SOURCES[agent]
        return [module.parse_file(path, parent) for path, parent in module.discover([root])]

    def check(self, agent, root):
        sessions = self.sessions(agent, root)
        self.assertTrue(sessions)
        for session in sessions:
            for message in session.messages:
                for value in (message.input, message.output, message.cache_read, message.cache_write, message.thinking):
                    self.assertIsInstance(value, int)
                    self.assertGreaterEqual(value, 0)
                self.assertGreaterEqual(message.ts, 0)
        return sessions

    def test_columns(self):
        for agent, fixture, name, table, counts, times in TABLES:
            clean = sum(len(s.messages) for s in self.sessions(agent, self.copy(fixture)))
            for column in counts + times:
                for bad in ("x", -5, b"\xff"):
                    with self.subTest(agent=agent, column=column, bad=bad):
                        root = self.copy(fixture)
                        conn = sqlite3.connect(os.path.join(root, *name.split("/")))
                        conn.execute('UPDATE "%s" SET "%s" = ? WHERE rowid = (SELECT min(rowid) FROM "%s")'
                                     % (table, column, table), (bad,))
                        conn.commit()
                        conn.close()
                        kept = sum(len(s.messages) for s in self.check(agent, root))
                        self.assertGreaterEqual(kept, clean - 1)

    def test_json_columns(self):
        for agent, fixture, name, table, column, path in JSON_COLUMNS:
            for bad in ("x", -5, [1], {"a": 1}):
                with self.subTest(agent=agent, bad=bad):
                    root = self.copy(fixture)
                    conn = sqlite3.connect(os.path.join(root, *name.split("/")))
                    changed = 0
                    for rowid, text in conn.execute('SELECT rowid, "%s" FROM "%s"' % (column, table)).fetchall():
                        doc = json.loads(text or "{}")
                        changed += self.put(doc, path, bad)
                        conn.execute('UPDATE "%s" SET "%s" = ? WHERE rowid = ?' % (table, column), (json.dumps(doc), rowid))
                    conn.commit()
                    conn.close()
                    self.assertTrue(changed)
                    self.check(agent, root)

    def test_json_lines(self):
        for agent, path in JSON_LINES:
            for bad in ("x", -5, [1], {"a": 1}):
                with self.subTest(agent=agent, bad=bad):
                    root = self.copy(agent)
                    changed = 0
                    for folder, _dirs, files in os.walk(root):
                        for name in files:
                            if not name.endswith(".jsonl"):
                                continue
                            full = os.path.join(folder, name)
                            with open(full, encoding="utf-8") as handle:
                                rows = [json.loads(line) for line in handle if line.strip()]
                            if path:
                                changed += sum(self.put(row, path, bad) for row in rows)
                            else:
                                rows.append(bad)
                                changed += 1
                            with open(full, "w", encoding="utf-8") as handle:
                                handle.write("".join(json.dumps(row) + "\n" for row in rows))
                    self.assertTrue(changed)
                    self.check(agent, root)

    @staticmethod
    def put(doc, path, value):
        for key in path[:-1]:
            doc = doc.get(key) if isinstance(doc, dict) else None
        if not isinstance(doc, dict) or path[-1] not in doc:
            return 0
        doc[path[-1]] = value
        return 1

    def test_epoch_seconds(self):
        for value, expected in ((1700000000, 1700000000.0), (1700000000500, 1700000000.5), ("1700000000500", 1700000000.5),
                                (1700000000500000, 1700000000.5), ("2023-11-14T22:13:20Z", 1700000000.0)):
            with self.subTest(value=value):
                self.assertAlmostEqual(epoch_seconds(value), expected, places=3)
        for value in (None, "", "x", 0, -5, True, [1], b"1", float("inf"), float("nan"), 10 ** 400, "1e999", "nan"):
            with self.subTest(value=value):
                self.assertIsNone(epoch_seconds(value))


if __name__ == "__main__":
    unittest.main()
