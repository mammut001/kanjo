"""Claude Code workflow sub-agents discovery and end-to-end billing."""

import json
import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo.cache import SessionCache
from kanjo.export import build_export, check_invariants, scan
from kanjo.ledger import Ledger
from kanjo.sources import claude

from tests.support import ALICE, FakeFS, GITHUB, validate_contract


def _write_jsonl(path, rows):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        for row in rows:
            handle.write(json.dumps(row) + "\n")


def _assistant(ts, mid, inp, out, cwd, sid=None, tool_path=None):
    content = []
    if tool_path:
        content.append({
            "type": "tool_use",
            "id": "tool_" + mid,
            "name": "Read",
            "input": {"file_path": tool_path},
        })
    row = {
        "type": "assistant",
        "timestamp": ts,
        "cwd": cwd,
        "uuid": "u_" + mid,
        "message": {
            "id": mid,
            "model": "claude-sonnet-5-6",
            "content": content,
            "usage": {
                "input_tokens": inp,
                "output_tokens": out,
                "cache_read_input_tokens": 0,
                "cache_creation_input_tokens": 0,
            },
        },
    }
    if sid:
        row["sessionId"] = sid
    return row


class ClaudeWorkflowSubagentsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-claude-wf-")
        self.claude_dir = os.path.join(self.tmp, "projects")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        os.makedirs(self.data_dir)
        os.makedirs(self.cache_dir)
        self.fs = FakeFS()
        self.repo_path = GITHUB + "/WorkflowRepo"
        self.fs.repo(self.repo_path, [("origin", "https://github.com/alice/WorkflowRepo.git")])
        self.fs.write(self.repo_path + "/src/app.py", "print('hi')\n")
        self.env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
        })
        self.env.start()

        self.sid = "11111111-2222-3333-4444-555555555555"
        slug = os.path.join(self.claude_dir, "-Users-alice-Documents-GitHub-WorkflowRepo")
        self.parent_path = os.path.join(slug, self.sid + ".jsonl")
        self.direct_sub = os.path.join(slug, self.sid, "subagents", "agent-direct.jsonl")
        self.wf_sub = os.path.join(slug, self.sid, "subagents", "workflows", "wf_abc", "agent-wf1.jsonl")
        self.deep_sub = os.path.join(slug, self.sid, "subagents", "workflows", "wf_abc", "deep", "agent-wf2.jsonl")
        self.ignored_files = [
            os.path.join(slug, self.sid, "subagents", "workflows", "wf_abc", "journal.jsonl"),
            os.path.join(slug, self.sid, "subagents", "workflows", "wf_abc", "agent-wf1.meta.json"),
            os.path.join(slug, self.sid, "subagents", "model-calls", "call-1.jsonl"),
            os.path.join(slug, self.sid, "subagents", "model-calls", "agent-notjsonl.json"),
            os.path.join(slug, self.sid, "subagents", "workflows", "wf_abc", "notes.jsonl"),
        ]

        _write_jsonl(self.parent_path, [
            _assistant("2026-12-01T10:00:00Z", "msg_parent", 100, 10, self.repo_path,
                       sid=self.sid, tool_path=self.repo_path + "/src/app.py"),
            _assistant("2026-12-01T10:01:00Z", "msg_shared", 200, 20, self.repo_path, sid=self.sid),
        ])
        _write_jsonl(self.direct_sub, [
            _assistant("2026-12-01T10:02:00Z", "msg_direct", 300, 30, "/tmp/unrelated-direct"),
        ])
        _write_jsonl(self.wf_sub, [
            _assistant("2026-12-01T10:03:00Z", "msg_shared", 200, 20, "/tmp/unrelated-wf"),
            _assistant("2026-12-01T10:04:00Z", "msg_wf1", 400, 40, "/tmp/unrelated-wf"),
        ])
        _write_jsonl(self.deep_sub, [
            _assistant("2026-12-01T10:05:00Z", "msg_wf2", 500, 50, "/tmp/unrelated-deep"),
        ])
        for p in self.ignored_files:
            os.makedirs(os.path.dirname(p), exist_ok=True)
            with open(p, "w", encoding="utf-8") as handle:
                handle.write("{}\n")

    def tearDown(self):
        self.env.stop()
        self.fs.cleanup()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_discover_finds_nested_workflow_agents_and_ignores_noise(self):
        first = claude.discover([self.claude_dir])
        second = claude.discover([self.claude_dir])
        self.assertEqual(first, second)

        paths = [p for p, _ in first]
        self.assertEqual(len(paths), len(set(paths)))
        by_path = dict(first)

        expected = {
            self.parent_path: None,
            self.direct_sub: self.sid,
            self.wf_sub: self.sid,
            self.deep_sub: self.sid,
        }
        self.assertEqual(by_path, expected)
        for ignored in self.ignored_files:
            self.assertNotIn(ignored, by_path)

    def test_discover_no_duplicates_with_repeated_root(self):
        found = claude.discover([self.claude_dir, self.claude_dir])
        paths = [p for p, _ in found]
        self.assertEqual(len(paths), len(set(paths)))
        self.assertEqual(len(found), 4)

    def test_scan_and_export_attributes_nested_under_parent_and_dedupes(self):
        scan_result = scan(
            dirs={"claude": [self.claude_dir]},
            cache=SessionCache(self.cache_dir),
            ledger=Ledger(self.data_dir),
        )
        doc = build_export(
            scan_result=scan_result,
            cache=SessionCache(self.cache_dir),
            fs_root=self.fs.root,
            home=ALICE,
        )
        validate_contract(self, doc)
        self.assertEqual(check_invariants(doc), [])

        self.assertEqual(doc["buckets"]["unattributed"]["sessions"], 0)
        self.assertEqual(len(doc["projects"]), 1)
        proj = doc["projects"][0]
        self.assertEqual(proj["id"], "github.com/alice/workflowrepo")
        self.assertEqual(doc["totals"]["unique_sessions"], 1)
        self.assertEqual(proj["sessions"], 1)
        self.assertEqual(proj["sessions_detail"][0]["subagents"], 3)

        # msg_parent (100/10) + msg_shared ONCE (200/20) + msg_direct (300/30)
        # + msg_wf1 (400/40) + msg_wf2 (500/50)
        self.assertEqual(proj["tokens"]["input"], 1500)
        self.assertEqual(proj["tokens"]["output"], 150)
        self.assertEqual(doc["totals"]["tokens"]["input"], 1500)
        self.assertEqual(doc["totals"]["tokens"]["output"], 150)

        # claude-sonnet-5-6: in 2.0, out 10.0 per 1M, not estimated
        expected_cost = (1500 * 2.0 + 150 * 10.0) / 1e6
        self.assertAlmostEqual(proj["cost"], round(expected_cost, 4))
        self.assertFalse(proj["by_model"][0]["estimated"])


if __name__ == "__main__":
    unittest.main()
