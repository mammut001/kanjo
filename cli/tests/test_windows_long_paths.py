import glob
import json
import os
import shutil
import tempfile
import unittest
from urllib.parse import quote

from kanjo import winsupport
from kanjo.sources import claude, commandcode, grok, pi, qodercli, qwen


class OpenablePathTests(unittest.TestCase):
    def test_short_path_is_untouched(self):
        self.assertEqual(winsupport.openable_path(__file__), __file__)

    def test_missing_long_path_is_untouched(self):
        path = os.path.join(tempfile.gettempdir(), "x" * 300)
        self.assertEqual(winsupport.openable_path(path), path)


@unittest.skipUnless(os.name == "nt", "MAX_PATH is a Windows limit")
class LongClaudeTranscriptTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, winsupport.extended_path(self.root), True)
        project = os.path.join(self.root, "C--" + "p" * 150)
        session = os.path.join(project, "11111111-2222-3333-4444-555555555555")
        self.direct = os.path.join(session, "subagents", "agent-" + "a" * 60 + ".jsonl")
        self.nested = os.path.join(session, "subagents", "workflows", "wf_" + "w" * 60,
                                   "agent-" + "b" * 40 + ".jsonl")
        line = json.dumps({
            "type": "assistant", "timestamp": "2026-12-01T10:00:00Z",
            "requestId": "r1", "cwd": self.root,
            "message": {"id": "m1", "model": "claude-sonnet-5-5",
                        "usage": {"input_tokens": 10, "output_tokens": 20}},
        })
        for path in (self.direct, self.nested):
            os.makedirs(winsupport.extended_path(os.path.dirname(path)), exist_ok=True)
            with open(winsupport.extended_path(path), "w", encoding="utf-8") as handle:
                handle.write(line + "\n")

    def test_long_subagent_transcripts_are_found_and_read(self):
        found = [path for path, _parent in claude.discover([self.root])]
        self.assertEqual(sorted(found), sorted([self.direct, self.nested]))
        for path in found:
            session = claude.parse_file(winsupport.openable_path(path), "parent")
            self.assertEqual([m.output for m in session.messages], [20])

    def test_folders_over_the_limit_are_listed(self):
        """Not only the file names: here Windows cannot even list the folders as written."""
        project = os.path.join(self.root, "C--" + "q" * 230)
        session = os.path.join(project, "66666666-7777-8888-9999-000000000000")
        logs = [session + ".jsonl", os.path.join(session, "subagents", "agent-1.jsonl"),
                os.path.join(session, "subagents", "workflows", "wf_1", "agent-2.jsonl")]
        for path in logs:
            os.makedirs(winsupport.extended_path(os.path.dirname(path)), exist_ok=True)
            shutil.copyfile(winsupport.extended_path(self.direct), winsupport.extended_path(path))
        self.assertGreater(len(project), 260)
        found = [(path, parent) for path, parent in claude.discover([self.root]) if path.startswith(project)]
        parent = os.path.basename(session)
        self.assertEqual(found, [(logs[0], None), (logs[1], parent), (logs[2], parent)])
        for path, _ in found:
            self.assertEqual(len(claude.parse_file(winsupport.openable_path(path), None).messages), 1)


@unittest.skipUnless(os.name == "nt", "MAX_PATH is a Windows limit")
class LongProjectFolderTests(unittest.TestCase):
    """Agents that name the log folder after the project's path."""

    SID = "019a0000-1111-7222-8333-444444444444"
    LONG = "C--" + "p" * 230

    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, winsupport.extended_path(self.root), True)

    def put(self, *parts, text="{}\n"):
        path = os.path.join(self.root, *parts)
        os.makedirs(winsupport.extended_path(os.path.dirname(path)), exist_ok=True)
        with open(winsupport.extended_path(path), "w", encoding="utf-8") as handle:
            handle.write(text)
        return path

    def test_grok_sessions_of_a_chinese_path(self):
        cwd = "C:\\Users\\alice\\\u6587\u6863\\\u5ba2\u6237\u9879\u76ee\\\u8ba2\u5355\u7ba1\u7406\u7cfb\u7edf\\\u524d\u7aef\\\u7ec4\u4ef6\u5e93"
        folder = quote(cwd, safe="")
        self.assertLess(len(cwd), 40)
        self.assertGreater(len(folder), 180)
        log = self.put(folder, self.SID, "updates.jsonl", text=json.dumps({
            "timestamp": 1766900000, "method": "session/update",
            "params": {"sessionId": self.SID, "update": {
                "sessionUpdate": "turn_completed",
                "usage": {"inputTokens": 10, "outputTokens": 20, "totalTokens": 30}}}}) + "\n")
        self.put(folder, self.SID, "summary.json", text=json.dumps({"parent_session_id": "p1", "info": {"cwd": cwd}}))
        self.assertGreater(len(log), 260)
        self.assertEqual(grok.discover([self.root]), [(log, "p1")])
        session = grok.parse_file(winsupport.openable_path(log), "p1")
        self.assertEqual((session.id, [m.output for m in session.messages]), (self.SID, [20]))

    def test_other_agents(self):
        name = self.SID + ".jsonl"
        for source, folder in ((commandcode, [self.LONG]), (pi, [self.LONG]), (qodercli, [self.LONG]),
                               (qwen, ["projects", self.LONG, "chats"])):
            with self.subTest(source.__name__):
                agent = source.__name__.rsplit(".", 1)[-1]
                log = self.put(agent, *folder, name)
                found = source.discover([os.path.join(self.root, agent)])
                self.assertEqual(found, [(log, None)])
                self.assertTrue(os.path.isfile(winsupport.openable_path(log)))


class GlobBelowTests(unittest.TestCase):
    def test_same_results_as_glob(self):
        root = tempfile.mkdtemp(prefix="a[1] ")
        self.addCleanup(shutil.rmtree, root, True)
        for name in ("x/1.jsonl", "x/y/2.jsonl", "3.jsonl", "x/4.txt", ".h/5.jsonl"):
            path = os.path.join(root, *name.split("/"))
            os.makedirs(os.path.dirname(path), exist_ok=True)
            open(path, "w").close()
        for pattern in (("*.jsonl",), ("*", "*.jsonl"), ("**", "*.jsonl"), ("x", "1.jsonl"), ("no", "*")):
            for start in (root, root + os.sep, root.replace(os.sep, "/")):
                want = glob.glob(os.path.join(glob.escape(start), *pattern), recursive="**" in pattern)
                self.assertEqual(sorted(map(os.path.normpath, winsupport.glob_below(start, *pattern))),
                                 sorted(map(os.path.normpath, want)))
                self.assertTrue(all(p.startswith(start) for p in winsupport.glob_below(start, *pattern)))


    @unittest.skipUnless(os.name == "nt", "UNC paths")
    def test_below_a_network_path(self):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        drive, rest = os.path.splitdrive(os.path.abspath(root))
        share = "\\\\localhost\\" + drive[0] + "$" + rest
        if not os.path.isdir(share):
            self.skipTest("no administrative share")
        os.makedirs(os.path.join(root, "x", "y"))
        open(os.path.join(root, "x", "y", "1.jsonl"), "w").close()
        want = [os.path.join(share, "x", "y", "1.jsonl")]
        for pattern in (("*", "*", "*.jsonl"), ("**", "*.jsonl"), ("x", "*", "1.jsonl")):
            self.assertEqual(winsupport.glob_below(share, *pattern), want)


class DiscoverTests(unittest.TestCase):
    def test_finds_sessions_then_agents_then_workflow_agents(self):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root, True)
        wanted = ["a/2.jsonl", "b/1.jsonl", "a/2/subagents/agent-1.jsonl", "b/1/subagents/other.jsonl",
                  "a/2/subagents/workflows/wf/agent-3.jsonl"]
        ignored = ["a/2/subagents/workflows/wf/journal.jsonl", "a/2/tool-results/x.jsonl", "a/notes.txt",
                   ".hidden/1.jsonl", "a/.draft.jsonl", "top.jsonl"]
        for name in wanted + ignored:
            path = os.path.join(root, *name.split("/"))
            os.makedirs(os.path.dirname(path), exist_ok=True)
            open(path, "w").close()
        found = [(os.path.relpath(path, root).replace(os.sep, "/"), parent)
                 for path, parent in claude.discover([root, os.path.join(root, "missing")])]
        self.assertEqual(found, list(zip(wanted, [None, None, "2", "1", "2"])))


if __name__ == "__main__":
    unittest.main()
