"""Network paths found in log text must not be opened.

Shell commands in the logs hold plenty of text that looks like ``\\\\server\\share``
(escapes such as ``\\\\u001b``, examples in documentation). On Windows checking whether
such a path exists contacts that host. Only a share an agent worked in may be opened.
"""

from __future__ import annotations

import os
import unittest
from unittest import mock

from kanjo import export, winsupport
from kanjo.config import Config
from kanjo.identity import RepoInfo, Resolver
from kanjo.sources.base import Message, Session

ALICE = "C:\\Users\\alice"
NAS = "\\\\nas\\code\\kanjo"
STRAY = ["\\\\u001b", "\\\\obj", "\\\\server\\share\\docs", "\\\\x1b\\[[0-9", "//server/share/docs"]


class DiskProbe:
    """Records every path the resolver looks up; nothing exists."""

    def __init__(self):
        self.seen = []

    def _missing(self, path, *args, **kwargs):
        self.seen.append(str(path))
        return False

    def _raise(self, path=".", *args, **kwargs):
        self.seen.append(str(path))
        raise FileNotFoundError(2, "missing", str(path))

    def __enter__(self):
        names = ("lexists", "exists", "isdir", "isfile")
        self._patches = [mock.patch.object(os.path, name, self._missing) for name in names]
        self._patches += [mock.patch.object(os, name, self._raise) for name in ("stat", "lstat", "listdir", "scandir")]
        self._patches.append(mock.patch.object(winsupport, "is_windows", return_value=True))
        for patch in self._patches:
            patch.start()
        return self

    def __exit__(self, *exc):
        for patch in reversed(self._patches):
            patch.stop()

    @property
    def network(self):
        return [p for p in self.seen if p.replace("/", "\\").startswith("\\\\")]


class NetworkShareTest(unittest.TestCase):
    def test_share_of_a_path(self):
        self.assertEqual(winsupport.network_share("\\\\NAS\\Code\\kanjo\\a.py"), "\\\\nas\\code")
        self.assertEqual(winsupport.network_share("//nas/code/kanjo"), "\\\\nas\\code")
        self.assertEqual(winsupport.network_share("\\\\?\\UNC\\nas\\code\\kanjo"), "\\\\nas\\code")
        self.assertEqual(winsupport.network_share("\\\\u001b"), "\\\\u001b")

    def test_paths_on_this_computer_have_no_share(self):
        for path in (ALICE, "c:/users/alice", "\\\\?\\C:\\Users\\alice", "\\\\localhost\\C$\\Users\\alice",
                     "/Users/alice", "~/code", "code", "", None):
            self.assertIsNone(winsupport.network_share(path), path)


class ResolverTest(unittest.TestCase):
    def test_stray_network_paths_are_never_looked_up(self):
        with DiskProbe() as probe:
            r = Resolver(home=ALICE)
            r.prewarm(STRAY)
            for path in STRAY:
                self.assertIsNone(r.resolve(path))
                self.assertIsNone(r.resolve(path, allow_missing_fallback=True))
                self.assertIsNone(r.folder_project(path))
        self.assertEqual(probe.network, [])

    def test_a_share_an_agent_worked_in_is_looked_up(self):
        with DiskProbe() as probe:
            r = Resolver(home=ALICE)
            r.allow_shares([NAS])
            r.resolve("\\\\NAS\\code\\other\\src")
            r.resolve("\\\\nas\\private\\x")
            r.resolve("\\\\nas2\\code\\x")
        self.assertIn("\\\\NAS\\code\\other\\src\\.git", probe.network)
        self.assertTrue(all(p.lower().startswith("\\\\nas\\code\\") for p in probe.network), probe.network)

    def test_the_folders_around_a_repository_on_a_mapped_drive_are_looked_up(self):
        # The session said "Z:\\pkg"; the repository's real path is on the share.
        pkg = NAS + "\\pkg"
        with DiskProbe() as probe:
            Resolver(home=ALICE)._outer_repo(RepoInfo(root=pkg, main_root=pkg, common_dir=pkg + "\\.git", remote_url=None))
        self.assertIn(NAS + "\\.git", probe.network)

    def test_a_home_folder_on_the_network_is_looked_up(self):
        with DiskProbe() as probe:
            Resolver(home="\\\\corp\\home\\alice").resolve("\\\\corp\\home\\alice\\code")
        self.assertIn("\\\\corp\\home\\alice\\code\\.git", probe.network)

    def test_other_systems_are_unchanged(self):
        # "//x" is an ordinary local path on macOS and Linux.
        with mock.patch.object(winsupport, "is_windows", return_value=False):
            self.assertFalse(Resolver(home="/Users/alice")._off_limits("//server/share"))


class ExportTest(unittest.TestCase):
    def _export(self, cwd):
        session = Session(id="s1", agent="claude", file="s1.jsonl")
        session.note_cwd(cwd)
        session.messages = [Message(ts=1_760_000_000.0, model="claude-opus-5-5", input=10, output=10,
                                    cwd=cwd, key="claude:m1")]
        session.tool_paths = [[p] for p in STRAY] + [[NAS + "\\a.py"]]
        result = export.ScanResult(sessions=[session], failed_files=[], stats={}, ledger=None)
        with DiskProbe() as probe:
            export.build_export(config=Config(), scan_result=result, home=ALICE)
        return probe.network

    def test_export_only_opens_the_share_of_the_working_directory(self):
        self.assertEqual(self._export("C:\\Users\\alice\\code\\kanjo"), [])
        opened = self._export(NAS)
        self.assertTrue(opened)
        self.assertTrue(all(p.lower().startswith("\\\\nas\\code\\") for p in opened), opened)


if __name__ == "__main__":
    unittest.main()