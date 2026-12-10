import json
import os
import json
import tempfile
import unittest

from kanjo.pricing import default_book
from kanjo.sources import workbuddy

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE_WB = os.path.join(HERE, "fixtures", "workbuddy", "projects")


class WorkBuddySourceTest(unittest.TestCase):
    def test_missing_dir_yields_zero_sessions(self):
        self.assertEqual(workbuddy.discover(["/nonexistent/directory/that/does/not/exist"]), [])

    def test_discover_fixture(self):
        discovered = workbuddy.discover([FIXTURE_WB])
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        self.assertIn("wb-sess-1.jsonl", path)
        self.assertIsNone(parent)

    def test_parse_session(self):
        discovered = workbuddy.discover([FIXTURE_WB])
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        session = workbuddy.parse_file(path, parent)

        self.assertEqual(session.id, "wb-sess-1")
        self.assertEqual(session.agent, "workbuddy")
        self.assertEqual(session.cwd, "/Users/alice/Projects/demo")
        self.assertEqual(session.title, "Implement Login")
        self.assertEqual(len(session.messages), 1)

        msg = session.messages[0]
        self.assertEqual(msg.model, "GLM-5.2")
        self.assertEqual(msg.input, 1100)
        self.assertEqual(msg.output, 400)
        self.assertEqual(msg.cache_read, 300)
        self.assertEqual(msg.cache_write, 100)
        self.assertEqual(msg.thinking, 50)
        self.assertEqual(msg.key, "workbuddy:wb-sess-1:msg-1")
        self.assertEqual(session.tool_paths, [["/Users/alice/Projects/demo/login.py"]])

    def test_malformed_message_does_not_hide_fixture_usage(self):
        fixture = workbuddy.discover([FIXTURE_WB])[0][0]
        with open(fixture) as handle:
            lines = handle.readlines()
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "session.jsonl")
            with open(path, "w") as handle:
                handle.write(json.dumps({"type": "assistant", "message": "broken"}) + "\n")
                handle.writelines(lines)
            session = workbuddy.parse_file(path)
        self.assertEqual(len(session.messages), 1)
        self.assertEqual(session.messages[0].input, 1100)

    def test_cost_glm52(self):
        discovered = workbuddy.discover([FIXTURE_WB])
        session = workbuddy.parse_file(discovered[0][0])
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

    def test_credit_from_raw_usage(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "wb-credits.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write(json.dumps({
                    "timestamp": 1767274800000,
                    "type": "assistant",
                    "cwd": "/Users/alice/Projects/demo",
                    "providerData": {
                        "messageId": "msg-1",
                        "requestModelName": "GLM-5.2",
                        "rawUsage": {
                            "prompt_tokens": 1000,
                            "completion_tokens": 200,
                            "total_tokens": 1200,
                            "cache_read_input_tokens": 100,
                            "cache_creation_input_tokens": 0,
                            "credit": 2.37,
                        },
                    },
                    "message": {"usage": {"input_tokens": 1000, "output_tokens": 200}},
                }) + "\n")
            discovered = workbuddy.discover([tmp])
            session = workbuddy.parse_file(discovered[0][0])
            self.assertEqual(len(session.messages), 1)
            self.assertAlmostEqual(session.messages[0].credits, 2.37)


if __name__ == "__main__":
    unittest.main()
