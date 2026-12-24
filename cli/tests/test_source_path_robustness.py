"""Regression tests for source readers on Windows-style paths and encodings.

Covers: MiniMax directory matching with backslashes (OpenCode), UTF-8 BOM and torn
multi-byte characters (Pi, Copilot), ``[``/``]`` in a root directory name (every
glob-based reader), and the SQLite URI form of ``\\\\?\\`` and UNC paths.
"""

import json
import os
import shutil
import sqlite3
import tempfile
import unittest
from unittest import mock

from kanjo.sources import base, claude, codex, commandcode, copilot, opencode, pi, qodercli


def _write(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    mode = "wb" if isinstance(data, bytes) else "w"
    kwargs = {} if isinstance(data, bytes) else {"encoding": "utf-8"}
    with open(path, mode, **kwargs) as handle:
        handle.write(data)


class MiniMaxBackslashDirTest(unittest.TestCase):
    def test_windows_minimax_and_mavis_dirs_are_excluded(self):
        for directory in (
            r"C:\Users\alice\.minimax\proj",
            r"C:\Users\alice\.minimax",
            r"C:\Users\alice\.mavis\work\\",
            r"C:/Users/alice/.minimax/proj",
            r"\\?\C:\Users\alice\.minimax\proj",
        ):
            with self.subTest(directory=directory):
                self.assertTrue(opencode._is_minimax_session(directory, "ses_x", set()))

    def test_windows_look_alike_dirs_are_kept(self):
        for directory in (
            r"C:\Users\alice\.minimaxer\proj",
            r"C:\Users\alice\code\proj",
        ):
            with self.subTest(directory=directory):
                self.assertFalse(opencode._is_minimax_session(directory, "ses_x", set()))

    def test_posix_matching_is_unchanged(self):
        self.assertTrue(opencode._is_minimax_session("/Users/alice/.minimax/proj", "s", set()))
        # A literal backslash in a POSIX directory name is not a separator.
        self.assertFalse(opencode._is_minimax_session("/Users/alice/x\\.minimax/proj", "s", set()))
        self.assertFalse(opencode._is_minimax_session("/Users/alice/code/proj", "s", set()))


class PiEncodingTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-pi-enc-")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def _usage_line(self):
        return json.dumps({
            "type": "message",
            "timestamp": "2026-01-02T03:04:05Z",
            "message": {
                "role": "assistant", "model": "m1",
                "usage": {"input": 10, "output": 5},
            },
        }, ensure_ascii=False)

    def test_bom_header_keeps_id_and_cwd(self):
        header = json.dumps({"type": "session", "id": "pi-bom-1", "cwd": "/Users/alice/proj",
                             "timestamp": "2026-01-02T03:00:00Z"})
        path = os.path.join(self.tmp, "proj", "2026_pi-bom-1.jsonl")
        _write(path, ("\ufeff" + header + "\n" + self._usage_line() + "\n").encode("utf-8"))
        session = pi.parse_file(path)
        self.assertEqual(session.id, "pi-bom-1")
        self.assertEqual(session.cwd, "/Users/alice/proj")
        self.assertEqual(len(session.messages), 1)

    def test_torn_multibyte_char_at_eof_keeps_the_session(self):
        header = json.dumps({"type": "session", "id": "pi-torn-1", "cwd": "/Users/alice/proj"})
        # A CJK character (3 bytes) cut after two bytes, as after an interrupted write.
        torn = "中".encode("utf-8")[:2]
        path = os.path.join(self.tmp, "proj", "2026_pi-torn-1.jsonl")
        _write(path, (header + "\n" + self._usage_line() + "\n").encode("utf-8") + torn)
        session = pi.parse_file(path)
        self.assertEqual(session.id, "pi-torn-1")
        self.assertEqual(len(session.messages), 1)
        self.assertEqual(session.messages[0].input, 10)


class CopilotBomTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-copilot-bom-")
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def test_bom_in_workspace_yaml_and_events_keeps_cwd_and_title(self):
        session_dir = os.path.join(self.tmp, "session-state", "sid-bom")
        _write(os.path.join(session_dir, "workspace.yaml"),
               "\ufeffid: sid-bom\ncwd: /Users/alice/repo\nbranch: main\n".encode("utf-8"))
        events = [
            {"type": "session.start", "timestamp": "2026-01-02T03:00:00Z", "data": {}},
            {"type": "user.message", "timestamp": "2026-01-02T03:00:01Z", "data": {"content": "hello there"}},
        ]
        body = "\n".join(json.dumps(e) for e in events) + "\n"
        path = os.path.join(session_dir, "events.jsonl")
        _write(path, ("\ufeff" + body).encode("utf-8"))

        session = copilot.parse_file(path)
        self.assertEqual(session.cwd, "/Users/alice/repo")
        self.assertEqual(session.branch, "main")
        self.assertEqual(session.title, "hello there")
        self.assertIsNotNone(session.origin_ts)


class GlobBracketRootTest(unittest.TestCase):
    """A root such as ``kanjo-[1] data`` must still be scanned. ``glob`` treats
    ``[1]`` as a character class, so every root has to be escaped first."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-glob-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.root = os.path.join(self.tmp, "agent [1] data")

    def test_claude_root_with_brackets(self):
        path = os.path.join(self.root, "-Users-alice-proj", "s1.jsonl")
        _write(path, "{}\n")
        self.assertEqual([p for p, _ in claude.discover([self.root])], [path])

    def test_pi_root_with_brackets(self):
        path = os.path.join(self.root, "proj", "2026_s1.jsonl")
        _write(path, "{}\n")
        self.assertEqual([p for p, _ in pi.discover([self.root])], [path])

    def test_codex_root_with_brackets(self):
        path = os.path.join(self.root, "2026", "01", "02", "rollout-s1.jsonl")
        _write(path, "{}\n")
        self.assertEqual([p for p, _ in codex.discover([self.root])], [path])

    def test_copilot_root_with_brackets(self):
        path = os.path.join(self.root, "session-state", "sid1", "events.jsonl")
        _write(path, "{}\n")
        self.assertEqual([p for p, _ in copilot.discover([self.root])], [path])

    def test_commandcode_root_with_brackets(self):
        path = os.path.join(self.root, "proj", "s1.jsonl")
        _write(path, "{}\n")
        self.assertEqual([p for p, _ in commandcode.discover([self.root])], [path])

    def test_qodercli_root_with_brackets(self):
        path = os.path.join(self.root, "proj", "s1.jsonl")
        _write(path, "{}\n")
        self.assertIn(path, [p for p, _ in qodercli.discover([self.root])])


class SqliteUriPathTest(unittest.TestCase):
    def test_extended_drive_path(self):
        self.assertEqual(base.sqlite_uri_path("\\\\?\\C:\\Users\\alice\\x.db"), "/C:/Users/alice/x.db")

    def test_extended_unc_path(self):
        self.assertEqual(base.sqlite_uri_path("\\\\?\\UNC\\server\\share\\dir\\x.db"),
                         "////server/share/dir/x.db")

    def test_plain_unc_path(self):
        self.assertEqual(base.sqlite_uri_path("\\\\server\\share\\x.db"), "////server/share/x.db")

    def test_reserved_characters_are_escaped(self):
        self.assertEqual(base.sqlite_uri_path("C:\\my dir\\a?b#c.db"), "/C:/my%20dir/a%3Fb%23c.db")
        self.assertEqual(base.sqlite_uri_path("\\\\?\\UNC\\srv\\sh a\\x?.db"), "////srv/sh%20a/x%3F.db")


@unittest.skipUnless(os.name == "nt", "needs a real Windows file system")
class SqliteUriOpenOnWindowsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-uri-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.db = os.path.join(self.tmp, "s.db")
        conn = sqlite3.connect(self.db)
        conn.execute("CREATE TABLE t (x)")
        conn.execute("INSERT INTO t VALUES (1)")
        conn.commit()
        conn.close()

    def _no_copy(self):
        return mock.patch.object(base.tempfile, "mkdtemp",
                                 side_effect=AssertionError("fell back to the copy path"))

    def test_extended_path_opens_directly(self):
        extended = "\\\\?\\" + self.db
        with self._no_copy(), base.open_sqlite_ro(extended) as handle:
            self.assertEqual(handle.execute("SELECT count(*) FROM t").fetchone()[0], 1)

    def test_unc_admin_share_opens_directly(self):
        drive_path = os.path.abspath(self.db)
        if not drive_path[1:3] == ":\\":
            self.skipTest("temp directory is not on a drive letter")
        unc = "\\\\localhost\\" + drive_path[0] + "$" + drive_path[2:]
        if not os.path.isfile(unc):
            self.skipTest("administrative share is not readable")
        with self._no_copy(), base.open_sqlite_ro(unc) as handle:
            self.assertEqual(handle.execute("SELECT count(*) FROM t").fetchone()[0], 1)


if __name__ == "__main__":
    unittest.main()
