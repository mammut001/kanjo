"""Data-safety rules for ``kanjo disk clean``: junctions, partial moves, refused roots.

Junction cases are Windows-only and make real junctions with ``mklink /J`` inside temp
folders. The Recycle Bin is always a stub here (``winsupport._shell_backend``), so
nothing reaches the real Recycle Bin.
"""

from __future__ import annotations

import ctypes
import errno
import os
import shutil
import subprocess
import sys
import stat
import tempfile
import unittest
from unittest import mock

from kanjo import disk, ledger, winsupport

WINDOWS = sys.platform == "win32"
NOW = 1_700_000_000
DAY = 86400


def make_junction(link: str, target: str) -> None:
    subprocess.run(["cmd.exe", "/c", "mklink", "/J", link, target], check=True, capture_output=True)


def _children(folder: str):
    """Entries of ``folder`` without following junctions (``os.walk`` would follow them)."""
    if not os.path.isdir(folder):
        return []
    with os.scandir(folder) as it:
        return list(it)


def files_under(root: str) -> list:
    """File names below ``root``, never descending into a junction."""
    names = []
    stack = [root]
    while stack:
        for ent in _children(stack.pop()):
            if ent.is_dir(follow_symlinks=False) and not winsupport.is_junction(ent.path):
                stack.append(ent.path)
            else:
                names.append(ent.name)
    return names


def find_folder(root: str, name: str):
    """Path of the first folder called ``name`` below ``root``, junctions not entered."""
    stack = [root]
    while stack:
        for ent in _children(stack.pop()):
            if not (ent.is_dir(follow_symlinks=False) and not winsupport.is_junction(ent.path)):
                continue
            if ent.name == name:
                return ent.path
            stack.append(ent.path)
    return None


def write(path: str, size: int, age_days=None) -> str:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as handle:
        handle.write(b"x" * size)
    if age_days is not None:
        stamp = NOW - age_days * DAY
        os.utime(path, (stamp, stamp))
    return path


class RecordingRecycle:
    """Stands in for shell32!SHFileOperationW. ``on_call`` decides what the shell did."""

    def __init__(self, on_call):
        self.calls = []
        self.on_call = on_call

    def recycle(self, paths):
        paths = list(paths)
        self.calls.append(paths)
        return self.on_call(paths)


@unittest.skipUnless(WINDOWS, "junctions are a Windows feature")
class JunctionTest(unittest.TestCase):
    """A scratch session folder holding a junction to a folder outside it."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-junction-")
        self.junctions = []
        self.addCleanup(self._cleanup)
        self.sess = os.path.join(self.tmp, "claude-scratch", "proj", "sess1")
        self.outside = os.path.join(self.tmp, "outside", "real-project")
        self.own = write(os.path.join(self.sess, "old-own.log"), 5000, age_days=90)
        self.precious = write(os.path.join(self.outside, "precious-user-file.txt"), 100000, age_days=90)
        self.link = os.path.join(self.sess, "link")
        self._junction(self.link, self.outside)
        self.trash = os.path.join(self.tmp, "trash")
        self.entry = {"id": "claude:scratch:proj/sess1", "path": self.sess, "kind": "scratch", "bytes": 0}

    def _cleanup(self):
        # Unlink our junctions first: removing the tree must never walk into a target.
        for link in self.junctions:
            if winsupport.is_junction(link):
                os.rmdir(link)
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _junction(self, link, target):
        make_junction(link, target)
        self.junctions.append(link)
        self.assertTrue(winsupport.is_junction(link))

    def _precious_survives(self):
        return os.path.exists(self.precious)

    def test_old_file_walk_does_not_enter_a_junction(self):
        found = [path for path, _, _ in disk._files_older_than(self.sess, NOW, 30)]
        self.assertIn(self.own, found)
        self.assertNotIn(os.path.join(self.link, "precious-user-file.txt"), found)

    def test_newer_file_check_ignores_a_junction_target(self):
        # Only a file inside the junction target is newer than the cutoff.
        write(os.path.join(self.outside, "fresh.txt"), 10, age_days=1)
        self.assertFalse(disk._has_newer_file(self.sess, NOW, 30))

    def test_size_measurement_does_not_count_a_junction_target(self):
        measured = disk.measure(self.sess, NOW)
        self.assertEqual(measured["bytes"], 5000)
        self.assertEqual(measured["files"], 1)
        self.assertEqual(disk.measure(self.link, NOW)["bytes"], 0)

    def test_trash_clean_of_old_files_leaves_the_junction_target(self):
        moved, _freed, reason, _skips = disk._clean_tree(
            self.entry, 30, NOW, True, self.trash, agent="claude", imported={},
            recycle_bin=False, nested=None, allowed=None)
        self.assertIsNone(reason)
        self.assertEqual(moved, [self.own])
        self.assertTrue(self._precious_survives())
        self.assertTrue(winsupport.is_junction(self.link))

    def test_trash_move_of_a_whole_folder_keeps_the_junction_target(self):
        moved, _freed, reason, _skips = disk._clean_tree(
            self.entry, None, NOW, True, self.trash, agent="claude", imported={},
            recycle_bin=False, nested=None, allowed=None)
        self.assertIsNone(reason)
        self.assertEqual(moved, [self.sess])
        self.assertFalse(os.path.exists(self.sess))
        self.assertTrue(self._precious_survives())
        # The link travelled with the folder and still leads to the target.
        moved_sess = find_folder(self.trash, "sess1")
        self.assertIsNotNone(moved_sess)
        moved_link = os.path.join(moved_sess, "link")
        self.assertTrue(winsupport.is_junction(moved_link))
        self.assertTrue(os.path.exists(os.path.join(moved_link, "precious-user-file.txt")))

    def test_cross_volume_move_refuses_a_folder_with_a_junction(self):
        # shutil.move copies across volumes and copies follow junctions: the target
        # must never be copied into the Trash, and the folder must stay put.
        with mock.patch("kanjo.disk.os.replace", side_effect=OSError(errno.EXDEV, "cross-device")):
            moved, _freed, reason, _skips = disk._clean_tree(
                self.entry, None, NOW, True, self.trash, agent="claude", imported={},
                recycle_bin=False, nested=None, allowed=None)
        self.assertEqual(moved, [])
        self.assertEqual(reason, "move_failed")
        self.assertTrue(os.path.isdir(self.sess))
        self.assertTrue(self._precious_survives())
        self.assertNotIn("precious-user-file.txt", files_under(self.trash))

    def test_recycle_of_a_whole_folder_keeps_the_junction_target(self):
        # The shell is stubbed: the stub moves the folder as one item, as a same-volume
        # rename does. The junction must come along without its target being touched.
        dest_dir = os.path.join(self.tmp, "fake-recycle")
        os.makedirs(dest_dir)

        def shell_moves_folder(paths):
            for path in paths:
                os.rename(path, os.path.join(dest_dir, "item"))
            return 0

        backend = RecordingRecycle(shell_moves_folder)
        winsupport._shell_backend = backend
        self.addCleanup(setattr, winsupport, "_shell_backend", None)
        with mock.patch("kanjo.winsupport.is_windows", return_value=True):
            moved, _freed, reason, _skips = disk._clean_tree(
                self.entry, None, NOW, True, None, agent="claude", imported={},
                recycle_bin=True, nested=None, allowed=None)
        self.assertIsNone(reason)
        self.assertEqual(backend.calls, [[self.sess]])
        self.assertEqual(moved, [self.sess])
        self.assertTrue(self._precious_survives())
        self.assertTrue(winsupport.is_junction(os.path.join(dest_dir, "item", "link")))

    def test_folder_clean_around_nested_entries_leaves_junctions_in_place(self):
        worktree = write(os.path.join(self.sess, "wt", "file.txt"), 10, age_days=90)
        moved, _freed, reason, _skips = disk._clean_tree(
            self.entry, None, NOW, True, self.trash, agent="claude", imported={},
            recycle_bin=False, nested=[os.path.dirname(worktree)], allowed=None)
        self.assertIsNone(reason)
        self.assertEqual(moved, [self.own])
        self.assertTrue(winsupport.is_junction(self.link))
        self.assertTrue(self._precious_survives())


@unittest.skipUnless(WINDOWS and shutil.which("git"), "needs Windows and git")
class GitWorktreeJunctionTest(unittest.TestCase):
    """``git worktree remove`` deletes ignored files; an ignored junction must not lead it out."""

    def test_worktree_remove_does_not_delete_through_an_ignored_junction(self):
        tmp = tempfile.mkdtemp(prefix="kanjo-gitj-")
        link = None
        try:
            main = os.path.join(tmp, "main")
            wt = os.path.join(tmp, "wt")
            outside = os.path.join(tmp, "outside")
            precious = write(os.path.join(outside, "precious.txt"), 10)
            os.makedirs(main)
            identity = ["-c", "user.email=kanjo@example.invalid", "-c", "user.name=kanjo-test"]
            subprocess.run(["git", "-C", main, "init", "-q"], check=True, capture_output=True)
            write(os.path.join(main, "README"), 1)
            with open(os.path.join(main, ".gitignore"), "w", encoding="utf-8") as handle:
                handle.write("ext/\n")
            subprocess.run(["git", "-C", main, "add", "-A"], check=True, capture_output=True)
            subprocess.run(["git", "-C", main] + identity + ["commit", "-q", "-m", "init"],
                           check=True, capture_output=True)
            subprocess.run(["git", "-C", main, "worktree", "add", "-q", "-b", "side", wt],
                           check=True, capture_output=True)
            link = os.path.join(wt, "ext")
            make_junction(link, outside)
            subprocess.run(["git", "-C", main, "worktree", "remove", wt], capture_output=True)
            self.assertTrue(os.path.exists(precious))
        finally:
            if link and winsupport.is_junction(link):
                os.rmdir(link)
            shutil.rmtree(tmp, ignore_errors=True)


@unittest.skipUnless(WINDOWS, "8.3 names and junctions are Windows features")
class RefusedRootTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-refused-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.junctions = []
        self.addCleanup(self._unlink_junctions)

    def _unlink_junctions(self):
        for link in self.junctions:
            if winsupport.is_junction(link):
                os.rmdir(link)

    def test_junction_to_the_profile_is_refused(self):
        profile = os.path.expanduser("~")
        link = os.path.join(self.tmp, "alias-of-profile")
        make_junction(link, profile)
        self.junctions.append(link)
        self.assertTrue(disk._refused(link))

    def test_eight_dot_three_spelling_of_the_profile_is_refused(self):
        profile = os.path.expanduser("~")
        buf = ctypes.create_unicode_buffer(1024)
        length = ctypes.windll.kernel32.GetShortPathNameW(profile, buf, 1024)
        short = buf.value if length else ""
        if not short or os.path.normcase(short) == os.path.normcase(profile):
            self.skipTest("this volume has no 8.3 spelling for the profile")
        self.assertTrue(disk._refused(short))

    def test_ordinary_folder_is_still_allowed(self):
        folder = os.path.join(self.tmp, "scratch")
        os.makedirs(folder)
        self.assertFalse(disk._refused(folder))


class PartialRecycleTest(unittest.TestCase):
    """A Recycle Bin move that fails part-way must report what actually left."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-partial-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.claude = os.path.join(self.tmp, "claude")
        self.projects = os.path.join(self.claude, "projects")
        self.shell = os.path.join(self.claude, "shell-snapshots")
        self.data = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        for path in (self.projects, self.shell, self.data, self.cache_dir):
            os.makedirs(path, exist_ok=True)
        self.roots = {"claude_projects": [self.projects], "scratch": None, "codex_dirs": [],
                      "antigravity_dirs": [], "grok": None, "claude_app": None}
        env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": self.data,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CLAUDE_DIR": self.projects,
        })
        env.start()
        self.addCleanup(env.stop)
        os.environ.pop("KANJO_TRASH_DIR", None)
        winsupport._shell_backend = None
        self.addCleanup(setattr, winsupport, "_shell_backend", None)

    def test_items_that_left_before_a_failure_are_reported(self):
        first = write(os.path.join(self.shell, "a.snap"), 4000, age_days=90)
        write(os.path.join(self.shell, "b.snap"), 6000, age_days=90)
        write(os.path.join(self.shell, "c.snap"), 8000, age_days=90)
        # Pin the folder's own mtime too, or it reads as "active" against NOW.
        os.utime(self.shell, (NOW - 90 * DAY, NOW - 90 * DAY))
        first_size = disk.measure(first, NOW)["bytes"]
        fake_bin = os.path.join(self.tmp, "fake-recycle")
        os.makedirs(fake_bin)

        def shell_gives_up_after_one(paths):
            # SHFileOperationW moved one item, then stopped on a file in use.
            child = os.path.join(paths[0], "a.snap")
            os.rename(child, os.path.join(fake_bin, "a.snap"))
            return 0x20

        backend = RecordingRecycle(shell_gives_up_after_one)
        winsupport._shell_backend = backend
        with mock.patch("kanjo.winsupport.is_windows", return_value=True):
            result = disk.clean(["claude:shell-snapshots"], roots=self.roots, yes=True,
                                now=NOW, ledger=ledger.Ledger(directory=self.data))
        self.assertFalse(os.path.exists(first))
        self.assertTrue(os.path.exists(os.path.join(self.shell, "b.snap")))
        self.assertEqual(result["moved"], [first])
        self.assertEqual(result["freed_bytes"], first_size)
        self.assertIn({"id": "claude:shell-snapshots", "reason": "move_failed"}, result["skipped"])


class NameSurrogateTest(unittest.TestCase):
    def test_cloud_folders_are_not_treated_as_links(self):
        def entry(tag):
            return mock.Mock(st_file_attributes=stat.FILE_ATTRIBUTE_REPARSE_POINT, st_reparse_tag=tag)

        self.assertTrue(disk._is_reparse(entry(0xA0000003)))   # junction
        self.assertTrue(disk._is_reparse(entry(0xA000000C)))   # symlink
        self.assertFalse(disk._is_reparse(entry(0x9000001A)))  # OneDrive cloud folder

if __name__ == "__main__":
    unittest.main()
