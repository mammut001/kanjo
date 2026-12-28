"""Some agents write a session to more than one file. An export that runs between two of
those writes must not fix the incomplete session in the cache."""

import json
import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo import cli

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE = os.path.join(HERE, "fixtures", "qwen")


class QwenLateUsageTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-qwen-late-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.root = os.path.join(self.tmp, "qwen")
        shutil.copytree(os.path.join(FIXTURE, "projects"), os.path.join(self.root, "projects"))
        os.makedirs(os.path.join(self.root, "usage"))
        self.usage = os.path.join(self.root, "usage", "token-usage-2026-10.jsonl")
        env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": os.path.join(self.tmp, "data"),
            "KANJO_CACHE_DIR": os.path.join(self.tmp, "cache"),
            "KANJO_CONFIG_DIR": os.path.join(self.tmp, "config"),
            "KANJO_NO_NETWORK": "1",
            "KANJO_QWEN_DIR": self.root,
        })
        env.start()
        self.addCleanup(env.stop)

    def total(self):
        out = os.path.join(self.tmp, "out.json")
        self.assertEqual(cli.main(["export", "--compact", "-o", out]), 0)
        with open(out, encoding="utf-8") as fh:
            return json.load(fh)["totals"]["tokens"]["total"]

    def append(self, **changes):
        with open(os.path.join(FIXTURE, "usage", "token-usage-2026-10.jsonl"), encoding="utf-8") as fh:
            row = json.loads(fh.readline())
        row.update(changes)
        with open(self.usage, "a", encoding="utf-8") as fh:
            fh.write(json.dumps(row) + "\n")

    def test_usage_written_after_the_chat_was_exported(self):
        self.assertEqual(self.total(), 0)
        self.append()
        self.assertEqual(self.total(), 1500)
        self.append(id="req-qwen-2")
        self.assertEqual(self.total(), 3000)

    def test_usage_that_was_cleaned_up_stays_counted(self):
        self.append()
        self.append(id="req-qwen-2")
        self.assertEqual(self.total(), 3000)
        os.remove(self.usage)
        self.assertEqual(self.total(), 3000)
        self.append()
        self.assertEqual(self.total(), 3000)

    def test_usage_of_another_session_does_not_read_the_chat_again(self):
        from kanjo.cache import _signature
        chats = os.path.join(self.root, "projects", "-Users-alice-Documents-GitHub-FocusApp", "chats")
        chat = os.path.join(chats, "qwen-sess-1.jsonl")
        self.append()
        before = _signature(chat)
        self.append(id="other", sessionId="another-session")
        self.assertEqual(_signature(chat), before)

    def test_a_chats_folder_of_another_agent_is_left_alone(self):
        from kanjo.sources import qwen
        with mock.patch.object(qwen, "_find_usage_files", side_effect=AssertionError("searched")):
            self.assertEqual(qwen.usage_count(os.path.join(self.tmp, "projects", "x", "chats", "a.jsonl")), 0)


class LateMetadataTests(unittest.TestCase):
    """The project folder is in a file next to the log."""

    def check(self, fixture, variable, side):
        tmp = tempfile.mkdtemp(prefix="kanjo-late-")
        self.addCleanup(shutil.rmtree, tmp, True)
        root = os.path.join(tmp, "logs")
        shutil.copytree(os.path.join(HERE, "fixtures", fixture), root)
        moved = []
        for folder, _, names in os.walk(root):
            if side in names:
                path = os.path.join(folder, side)
                moved.append((path, os.path.join(tmp, str(len(moved)))))
                os.rename(*moved[-1])
        self.assertTrue(moved)
        out = os.path.join(tmp, "out.json")

        def folders():
            self.assertEqual(cli.main(["export", "--compact", "-o", out]), 0)
            with open(out, encoding="utf-8") as fh:
                rows = json.load(fh)["buckets"]["unattributed"]["sessions_detail"]
            return sorted(str(row["cwd"]) for row in rows)

        env = {"KANJO_DATA_DIR": os.path.join(tmp, "data"), "KANJO_CACHE_DIR": os.path.join(tmp, "cache"),
               "KANJO_CONFIG_DIR": os.path.join(tmp, "config"), "KANJO_NO_NETWORK": "1", variable: root}
        with mock.patch.dict(os.environ, env):
            before = folders()
            for path, kept in moved:
                os.rename(kept, path)
            after = folders()
            os.environ["KANJO_DATA_DIR"], os.environ["KANJO_CACHE_DIR"] = tmp + "/data2", tmp + "/cache2"
            self.assertEqual(after, folders())
            for path, _ in moved:  # what is known stays known
                if "-sub-" not in path:  # Grok's discover() also reads the parent from it
                    os.remove(path)
            self.assertEqual(after, folders())
        self.assertNotEqual(before, after)

    def test_grok(self):
        self.check("grok", "KANJO_GROK_DIR", "summary.json")

    def test_copilot(self):
        self.check("copilot", "KANJO_COPILOT_DIR", "workspace.yaml")

    def test_kimi_id_that_differs_from_the_folder_counts_once(self):
        for grows in (False, True):
            with self.subTest(grows=grows):
                tmp = tempfile.mkdtemp(prefix="kanjo-late-")
                self.addCleanup(shutil.rmtree, tmp, True)
                root, out = os.path.join(tmp, "logs"), os.path.join(tmp, "out.json")
                shutil.copytree(os.path.join(HERE, "fixtures", "kimicode"), root)
                session = os.path.join(root, "sessions", "dirhash", "session_abc")
                os.rename(os.path.join(root, "sessions", "dirhash", "kimi-sess-1"), session)
                state, wire = os.path.join(session, "state.json"), os.path.join(session, "wire.jsonl")
                with open(state, encoding="utf-8") as fh:
                    saved = dict(json.load(fh), id="abc")
                os.remove(state)

                def totals():
                    self.assertEqual(cli.main(["export", "--compact", "-o", out]), 0)
                    with open(out, encoding="utf-8") as fh:
                        found = json.load(fh)["totals"]
                    return found["sessions"], found["tokens"]["total"]

                env = {"KANJO_DATA_DIR": os.path.join(tmp, "data"), "KANJO_CACHE_DIR": os.path.join(tmp, "cache"),
                       "KANJO_CONFIG_DIR": os.path.join(tmp, "config"), "KANJO_NO_NETWORK": "1",
                       "KANJO_KIMICODE_DIR": root}
                with mock.patch.dict(os.environ, env):
                    before = totals()
                    self.assertGreater(before[1], 0)
                    with open(state, "w", encoding="utf-8") as fh:
                        json.dump(saved, fh)
                    if grows:
                        with open(wire, "a", encoding="utf-8") as fh:
                            fh.write("\n")
                    self.assertEqual(totals(), before)
                    shutil.rmtree(session)
                    self.assertEqual(totals(), before)

    def test_kimi(self):
        self.check("kimicode", "KANJO_KIMICODE_DIR", "state.json")


if __name__ == "__main__":
    unittest.main()
