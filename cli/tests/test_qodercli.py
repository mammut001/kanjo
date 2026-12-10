import json
import os
import tempfile
import unittest

from kanjo.pricing import default_book
from kanjo.sources import qodercli

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE_QC = os.path.join(HERE, "fixtures", "qodercli", "projects")


class QoderCLISourceTest(unittest.TestCase):
    def test_missing_dir_yields_zero_sessions(self):
        self.assertEqual(qodercli.discover(["/nonexistent/directory/that/does/not/exist"]), [])

    def test_discover_fixture(self):
        discovered = qodercli.discover([FIXTURE_QC], agent="qodercli")
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        self.assertIn("sess-1.jsonl", path)
        self.assertIsNone(parent)

    def test_parse_session(self):
        discovered = qodercli.discover([FIXTURE_QC], agent="qodercli")
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        session = qodercli.parse_file(path, parent, agent="qodercli")

        self.assertEqual(session.id, "sess-1")
        self.assertEqual(session.agent, "qodercli")
        self.assertEqual(session.cwd, "/Users/alice/Projects/qoder-cli")
        self.assertEqual(session.title, "optimize query")
        self.assertEqual(len(session.messages), 1)

        msg = session.messages[0]
        self.assertEqual(msg.model, "GLM-5.2")
        self.assertEqual(msg.input, 900)
        self.assertEqual(msg.output, 300)
        self.assertEqual(msg.cache_read, 200)
        self.assertEqual(msg.cache_write, 100)
        self.assertEqual(session.tool_paths, [["/Users/alice/Projects/qoder-cli/db.py"]])

    def test_pricing(self):
        discovered = qodercli.discover([FIXTURE_QC], agent="qodercli")
        session = qodercli.parse_file(discovered[0][0], agent="qodercli")
        book = default_book()
        msg = session.messages[0]
        cost, _ = book.cost(
            msg.model,
            session.agent,
            input_tokens=msg.input,
            output_tokens=msg.output,
            cache_read=msg.cache_read,
            cache_write=msg.cache_write,
        )
        self.assertGreater(cost, 0.0)

    def test_credits_from_usage(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = os.path.join(tmp, "project1")
            os.makedirs(project)
            path = os.path.join(project, "sess-credits.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(json.dumps({
                    "type": "assistant",
                    "timestamp": 1767274800000,
                    "cwd": "/Users/alice/Projects/demo",
                    "message": {
                        "model": "jmodel",
                        "id": "m1",
                        "usage": {
                            "input_tokens": 0,
                            "output_tokens": 0,
                            "cache_read_input_tokens": 0,
                            "cache_creation_input_tokens": 0,
                            "request_id": "r1",
                            "credits": 1.5,
                            "original_credits": 2.5,
                            "billable": True,
                        },
                        "content": [],
                    },
                }) + "\n")
            discovered = qodercli.discover([tmp], agent="qodercli")
            self.assertEqual(len(discovered), 1)
            session = qodercli.parse_file(discovered[0][0], agent="qodercli")
            self.assertEqual(len(session.messages), 1)
            self.assertAlmostEqual(session.messages[0].credits, 1.5)


if __name__ == "__main__":
    unittest.main()
