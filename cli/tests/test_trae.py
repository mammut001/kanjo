import os
import tempfile
import unittest

from kanjo.sources import trae, trae_cn

HERE = os.path.dirname(os.path.abspath(__file__))
FIXTURE_TRAE = os.path.join(HERE, "fixtures", "trae", "logs")


class TraeSourceTest(unittest.TestCase):
    def test_missing_dir_yields_zero_sessions(self):
        self.assertEqual(trae.discover(["/nonexistent/directory/that/does/not/exist"]), [])

    def test_discover_fixture(self):
        discovered = trae.discover([FIXTURE_TRAE])
        self.assertEqual(len(discovered), 2)
        for path, parent in discovered:
            self.assertIn("::", path)
            self.assertIsNone(parent)

    def test_parse_session(self):
        discovered = trae.discover([FIXTURE_TRAE])
        first = [key for key, _ in discovered if key.endswith("6b0000000000000000000001")][0]
        session = trae.parse_file(first)

        self.assertEqual(session.id, "6b0000000000000000000001")
        self.assertEqual(session.agent, "trae")
        self.assertEqual(session.cwd, "/Users/alice/Projects/demo")
        self.assertEqual(session.title, "fix the parser")
        # init + done metadata for one message are one turn
        self.assertEqual(len(session.messages), 1)

        msg = session.messages[0]
        self.assertEqual(msg.model, "minimax-m4")
        self.assertEqual(msg.ts, 1767274800.0)
        self.assertEqual(msg.input, 0)
        self.assertEqual(msg.output, 0)
        self.assertEqual(msg.key, "trae:6b0000000000000000000001:m1")
        # the first balance snapshot has nothing before it to compare against
        self.assertEqual(msg.credits, 0.0)

    def test_credits_drop_is_charged_to_the_active_session(self):
        discovered = trae.discover([FIXTURE_TRAE])
        second = [key for key, _ in discovered if key.endswith("6b0000000000000000000002")][0]
        session = trae.parse_file(second)

        self.assertEqual(session.agent, "trae")
        self.assertEqual(session.cwd, "/Users/alice/Projects/other")
        self.assertEqual(len(session.messages), 1)
        self.assertAlmostEqual(session.messages[0].credits, 2.5)

    def test_the_folder_of_a_window_in_newer_logs(self):
        # The lines of Trae CN 3 on Windows: with a folder open there is no "called" line.
        head = "2026-01-01T10:00:0%d.000Z [info] "
        lines = [
            head % 0 + '[SlashCommandPortImpl] setRepoInfo: Local mode {"localRepoPath":"","isEmpty":true}',
            head % 1 + '[SlashCommandPortImpl] setRepoInfo: Local mode {"localRepoPath":"c:\\\\work\\\\demo"}',
            head % 2 + '[MentionPortImpl] setRepoInfo: ignored because sessionId exists 6b0000000000000000000009',
            head % 3 + '[trae-chat-core] [MetadataHandler] received metadata {"sessionId":"6b0000000000000000000009",'
                       '"message_id":"m1","created_at":1767261603000}',
        ]
        with tempfile.TemporaryDirectory() as root:
            with open(os.path.join(root, "renderer.log"), "w", encoding="utf-8") as handle:
                handle.write("\n".join(lines) + "\n")
            (key, _), = trae.discover([root])
            self.assertEqual(trae.parse_file(key).cwd, "c:\\work\\demo")

    def log(self, root, launch, window, lines):
        path = os.path.join(root, "logs", launch, window, "renderer.log")
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as handle:
            for clock, sid, left in lines:
                if sid:
                    handle.write('2026-01-01T%s.000Z [info] [trae-chat-core] [MetadataHandler] received metadata '
                                 '{"sessionId":"%s","message_id":"%s"}\n' % (clock, sid, launch + window + clock))
                if left is not None:
                    handle.write('2026-01-01T%s.500Z [info] [ICubeUsageService] credits mutation refresh completed '
                                 '{"remaining":%s}\n' % (clock, left))

    def credits(self, root):
        found = trae.discover([os.path.join(root, "logs")])
        return sorted((s.id, s.messages[-1].credits) for s in (trae.parse_file(p) for p, _ in found))

    def test_session_resumed_after_a_restart_is_charged_once(self):
        with tempfile.TemporaryDirectory() as root:
            self.log(root, "20260101T100000", "window1", [("10:00:00", "a", 1000), ("10:01:00", "a", 990)])
            self.log(root, "20260101T120000", "window1", [("12:00:00", "a", 985)])
            self.assertEqual(self.credits(root), [("a", 5.0), ("a", 10.0)])

    def test_two_open_windows_share_one_balance(self):
        with tempfile.TemporaryDirectory() as root:
            self.log(root, "20260101T100000", "window1",
                     [("10:00:00", "a", 1000), ("10:01:00", "a", 990), ("10:03:00", "a", 970)])
            self.log(root, "20260101T100000", "window2", [("10:00:01", "b", 1000), ("10:02:00", "b", 980)])
            self.assertEqual(self.credits(root), [("a", 20.0), ("b", 10.0)])

    def test_cn_wrapper_reports_its_own_agent(self):
        discovered = trae_cn.discover([FIXTURE_TRAE])
        session = trae_cn.parse_file(discovered[0][0])
        self.assertEqual(session.agent, "trae_cn")

    def test_env_roots(self):
        old_cn = os.environ.get("KANJO_TRAE_CN_DIR")
        old = os.environ.get("KANJO_TRAE_DIR")
        try:
            os.environ["KANJO_TRAE_CN_DIR"] = FIXTURE_TRAE
            os.environ["KANJO_TRAE_DIR"] = FIXTURE_TRAE
            self.assertEqual(trae_cn.roots(), [FIXTURE_TRAE])
            self.assertEqual(trae.roots(), [FIXTURE_TRAE])
        finally:
            for name, old_value in (("KANJO_TRAE_CN_DIR", old_cn), ("KANJO_TRAE_DIR", old)):
                if old_value is None:
                    os.environ.pop(name, None)
                else:
                    os.environ[name] = old_value


if __name__ == "__main__":
    unittest.main()
