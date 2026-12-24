import json
import os
import shutil
import tempfile
import unittest

from kanjo import winsupport
from kanjo.sources import claude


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


if __name__ == "__main__":
    unittest.main()
