import os
import json
import sys
import tempfile
import unittest
from unittest import mock

from kanjo.pricing import default_book
from kanjo.sources import deepseek_harness

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE_DSH = os.path.join(HERE, "fixtures", "deepseek_harness")
FIXTURE_DSH_RAW = os.path.join(HERE, "fixtures", "deepseek_harness_raw")


class DeepSeekHarnessSourceTest(unittest.TestCase):
    def test_missing_dir_yields_zero_sessions(self):
        self.assertEqual(deepseek_harness.discover(["/nonexistent/directory/that/does/not/exist"]), [])

    def test_discover_fixture(self):
        discovered = deepseek_harness.discover([FIXTURE_DSH])
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        self.assertIn("dsh-sess-1.jsonl", path)
        self.assertIsNone(parent)

    def test_parse_session(self):
        discovered = deepseek_harness.discover([FIXTURE_DSH])
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        session = deepseek_harness.parse_file(path, parent)

        self.assertEqual(session.id, "dsh-sess-1")
        self.assertEqual(session.agent, "deepseek_harness")
        self.assertEqual(session.cwd, "/Users/alice/Projects/dsh-proj")
        self.assertEqual(session.title, "Refactor deepseek harness")
        self.assertEqual(len(session.messages), 1)

        msg = session.messages[0]
        self.assertEqual(msg.model, "deepseek-v4-pro")
        self.assertEqual(msg.input, 1000)
        self.assertEqual(msg.output, 350)
        self.assertEqual(msg.cache_read, 500)
        self.assertEqual(msg.cache_write, 10)
        self.assertEqual(msg.thinking, 50)
        self.assertEqual(msg.key, "deepseek_harness:dsh-sess-1:1:1")

    def test_malformed_usage_record_does_not_hide_valid_fixture(self):
        fixture = os.path.join(FIXTURE_DSH, "dsh-sess-1.jsonl")
        with open(fixture) as handle:
            lines = handle.readlines()
        bad = json.loads(lines[-1])
        bad["data"]["usage"]["inputTokens"] = "invalid"
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "session.jsonl")
            with open(path, "w") as handle:
                handle.write(json.dumps({"type": "user/message", "data": {"message": "bad"}}) + "\n")
                handle.write(json.dumps(bad) + "\n")
                handle.writelines(lines)
            session = deepseek_harness.parse_file(path)
        self.assertEqual(len(session.messages), 1)
        self.assertEqual(session.messages[0].input, 1000)

    def test_pricing(self):
        discovered = deepseek_harness.discover([FIXTURE_DSH])
        session = deepseek_harness.parse_file(discovered[0][0])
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


class DeepSeekHarnessZstdTest(unittest.TestCase):
    def test_parse_multiframe_zstd_session(self):
        if not deepseek_harness._zstd_available():
            self.skipTest("no zstd decoder available")
        discovered = deepseek_harness.discover([FIXTURE_DSH_RAW])
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        self.assertTrue(path.endswith("session.jsonl.zstd"))
        session = deepseek_harness.parse_file(path, parent)
        self.assertEqual(session.id, "dsh-sess-1")
        self.assertEqual(session.agent, "deepseek_harness")
        self.assertEqual(session.cwd, "/Users/alice/Projects/dsh-proj")
        self.assertEqual(session.title, "Refactor deepseek harness")
        self.assertEqual(len(session.messages), 1)
        msg = session.messages[0]
        self.assertEqual(msg.input, 1000)
        self.assertEqual(msg.output, 350)
        self.assertEqual(msg.cache_read, 500)
        self.assertEqual(msg.cache_write, 10)
        self.assertEqual(msg.thinking, 50)

    def test_parse_multiframe_zstd_via_cli_fallback(self):
        if deepseek_harness._zstd_executable() is None:
            self.skipTest("zstd CLI not installed")
        discovered = deepseek_harness.discover([FIXTURE_DSH_RAW])
        self.assertEqual(len(discovered), 1)
        path, parent = discovered[0]
        with mock.patch.dict(sys.modules, {"zstandard": None, "compression": None, "compression.zstd": None}):
            session = deepseek_harness.parse_file(path, parent)
        self.assertEqual(session.id, "dsh-sess-1")
        self.assertEqual(session.cwd, "/Users/alice/Projects/dsh-proj")
        self.assertEqual(len(session.messages), 1)
        msg = session.messages[0]
        self.assertEqual(
            (msg.input, msg.output, msg.cache_read, msg.cache_write, msg.thinking),
            (1000, 350, 500, 10, 50),
        )

    def test_roots_prefer_raw_sessions_and_fall_back_to_legacy_cache(self):
        with tempfile.TemporaryDirectory() as tmp:
            raw = os.path.abspath(os.path.join(tmp, ".dsh", "sessions"))
            legacy = os.path.abspath(os.path.join(tmp, ".tokei", "cache", "dsh-sessions"))
            os.makedirs(raw)
            os.makedirs(legacy)
            env = {"KANJO_DATA_DIR": "", "KANJO_DEEPSEEK_HARNESS_DIR": ""}

            def expand(path):
                return tmp + path[1:] if path.startswith("~") else path

            with mock.patch.dict(os.environ, env), \
                    mock.patch.object(deepseek_harness.winsupport, "expanduser", side_effect=expand):
                # The harness's own raw store wins when a zstd decoder is available.
                with mock.patch.object(deepseek_harness, "_zstd_available", return_value=True):
                    self.assertEqual(deepseek_harness.roots(), [raw])
                # Without a decoder, the legacy decompressed cache is the fallback.
                with mock.patch.object(deepseek_harness, "_zstd_available", return_value=False):
                    self.assertEqual(deepseek_harness.roots(), [legacy])
                # No legacy cache and no decoder: nothing is scanned (no broken paths).
                os.rmdir(legacy)
                with mock.patch.object(deepseek_harness, "_zstd_available", return_value=False):
                    self.assertEqual(deepseek_harness.roots(), [])


if __name__ == "__main__":
    unittest.main()
