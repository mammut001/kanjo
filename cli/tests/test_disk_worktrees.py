"""Merged git worktrees: discovery in scratch folders, merge status, cleaning.

Every repo and worktree is created under a temp directory with real git.
"""

import contextlib
import errno
import io
import json
import os
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

from kanjo import cli, disk, disk_cache, winsupport

from tests.test_disk import git, set_tree_mtime

DAY = 86400
HOUR = 3600


class MergedWorktreeTest(unittest.TestCase):
    def setUp(self):
        self.tmp = os.path.realpath(tempfile.mkdtemp(prefix="kanjo-wt-"))
        self.repo = os.path.join(self.tmp, "repo")
        self.scratch = os.path.join(self.tmp, "scratch")
        self.cache_dir = os.path.join(self.tmp, "cache")
        self.data = os.path.join(self.tmp, "data")
        self.trash = os.path.join(self.tmp, "trash")
        for path in (self.scratch, self.data, self.trash):
            os.makedirs(path)
        self.projects = os.path.join(self.tmp, "claude", "projects")
        self.roots = {"claude_projects": [self.projects], "scratch": self.scratch}
        self.env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": self.data,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_TRASH_DIR": self.trash,
            "KANJO_CLAUDE_DIR": self.projects,
            "KANJO_CODEX_DIR": os.path.join(self.tmp, "codex", "sessions"),
            "KANJO_ANTIGRAVITY_DIR": os.path.join(self.tmp, "agy", "conversations"),
            "KANJO_SCRATCH_DIR": self.scratch,
            "KANJO_GROK_DIR": os.path.join(self.tmp, "grok"),
            "KANJO_CLAUDE_APP_CACHE": os.path.join(self.tmp, "ClaudeApp"),
            "KANJO_CLAUDE_CONFIG": os.path.join(self.tmp, "no-claude.json"),
        })
        self.env.start()
        disk._WORKTREE_MERGE_CACHE.clear()
        disk._WORKTREE_DIRTY_CACHE.clear()
        self.init_repo(self.repo)

    def tearDown(self):
        self.env.stop()
        disk._WORKTREE_MERGE_CACHE.clear()
        disk._WORKTREE_DIRTY_CACHE.clear()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_an_unreadable_git_file_blocks_only_its_own_worktree(self):
        paths = {}
        for name in ("good", "bad"):
            paths[name] = os.path.join(self.repo, ".claude", "worktrees", name)
            git(self.repo, "worktree", "add", "-q", "-b", name, paths[name])
        git_file = os.path.join(paths["bad"], ".git")
        os.remove(git_file)  # git hides it on Windows, and a hidden file cannot be opened for writing
        with open(git_file, "wb") as handle:
            handle.write(b"gitdir: \xff\xfe\x80")
        for path in paths.values():
            self.idle(path)

        roots = dict(self.roots, repos=[self.repo])
        entries = self.entries(disk.report(roots=roots, now=time.time(), rescan=True))

        self.assertEqual(entries["claude:repo-worktree:repo/good"]["blocked"], [])
        self.assertIn("uncommitted_changes", entries["claude:repo-worktree:repo/bad"]["blocked"])
        self.assertIsNone(disk._main_repo(paths["bad"]))

    # ---- helpers ------------------------------------------------------------------------
    def init_repo(self, path, branch="main"):
        os.makedirs(path)
        git(path, "init", "-q", "-b", branch)
        self.write(os.path.join(path, "README"), "v1\n")
        self.write(os.path.join(path, "old.txt"), "old\n")
        self.write(os.path.join(path, ".gitignore"), "build/\n")
        git(path, "add", "-A")
        git(path, "commit", "-q", "-m", "init")

    def write(self, path, text="x"):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(text)
        return path

    def worktree(self, rel, branch, repo=None):
        path = os.path.join(self.scratch, *rel.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        git(repo or self.repo, "worktree", "add", "-q", "-b", branch, path)
        return path

    def commit(self, path, files, message="change", deletes=()):
        for name, text in files.items():
            self.write(os.path.join(path, name), text)
        for name in deletes:
            git(path, "rm", "-q", name)
        git(path, "add", "-A")
        git(path, "commit", "-q", "-m", message)

    def idle(self, path, age=2 * DAY):
        set_tree_mtime(path, time.time() - age)

    def report(self, now=None, rescan=True):
        return disk.report(roots=self.roots, now=time.time() if now is None else now, rescan=rescan)

    def entries(self, doc):
        return {e["id"]: e for a in doc["agents"] for e in a["entries"]}

    def listed_worktrees(self):
        """``git worktree list`` paths, normalized (git prints forward slashes on Windows)."""
        out = subprocess.check_output(["git", "-C", self.repo, "worktree", "list", "--porcelain"], text=True)
        return {_key(line[len("worktree "):]) for line in out.splitlines() if line.startswith("worktree ")}

    def wt_id(self, rel):
        return "claude:worktree:" + rel

    @unittest.skipIf(winsupport.is_windows(), "looks for the monitor with git on POSIX")
    def test_scan_does_not_start_a_file_system_monitor(self):
        path = self.worktree("p/s/scratchpad/wt", "wt")
        self.idle(path)
        config = {"GIT_CONFIG_COUNT": "1", "GIT_CONFIG_KEY_0": "core.fsmonitor", "GIT_CONFIG_VALUE_0": "true"}
        with mock.patch.dict(os.environ, config):
            entry = self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]
        status = subprocess.run(["git", "-C", path, "fsmonitor--daemon", "status"], capture_output=True)
        if status.returncode == 0:
            subprocess.run(["git", "-C", path, "fsmonitor--daemon", "stop"], capture_output=True)
        self.assertNotEqual(status.returncode, 0)
        self.assertEqual(entry["blocked"], [])

    def test_file_name_that_is_not_utf8_counts_as_a_change(self):
        blob = subprocess.run(["git", "-C", self.repo, "rev-parse", "HEAD:README"],
                              check=True, capture_output=True).stdout.strip()
        git(self.repo, "config", "core.quotePath", "false")
        subprocess.run(["git", "-C", self.repo, "update-index", "--index-info"], check=True,
                       input=b"100644 " + blob + b"\tcaf\xe9.txt\n")
        self.assertTrue(disk._worktree_dirty(self.repo))

    def build_cases(self):
        """One worktree per case; returns ``{case: path}``, all idle for two days."""
        cases = {}
        cases["ff"] = self.worktree("p/s1/scratchpad/wt-ff", "ff")
        self.commit(cases["ff"], {"ff.txt": "ff\n"})
        git(self.repo, "merge", "-q", "--ff-only", "ff")

        cases["squash"] = self.worktree("p/s2/scratchpad/wt-squash", "squash")
        self.commit(cases["squash"], {"sq.txt": "one\n"}, "first")
        self.commit(cases["squash"], {"sq.txt": "two\n", "README": "v2\n"}, "second", deletes=["old.txt"])
        # The same end state lands on main as one commit, then main moves on.
        self.commit(self.repo, {"sq.txt": "two\n", "README": "v2\n"}, "squash", deletes=["old.txt"])
        self.commit(self.repo, {"later.txt": "later\n"}, "later")

        cases["unmerged"] = self.worktree("p/s3/scratchpad/wt-unmerged", "unmerged")
        self.commit(cases["unmerged"], {"un.txt": "un\n"})

        cases["dirty"] = self.worktree("p/s4/scratchpad/wt-dirty", "dirty")
        self.write(os.path.join(cases["dirty"], "README"), "edited\n")

        cases["untracked"] = self.worktree("p/s5/scratchpad/wt-untracked", "untracked")
        self.write(os.path.join(cases["untracked"], "notes.txt"), "new\n")

        cases["nocommit"] = self.worktree("p/s6/scratchpad/wt-nocommit", "nocommit")
        self.write(os.path.join(cases["nocommit"], "build", "out.bin"), "ignored build output")
        for path in cases.values():
            self.idle(path)
        return cases

    def test_new_files_git_is_told_to_hide_keep_the_worktree(self):
        path = self.worktree("p/s1/scratchpad/wt-new", "new")
        new_file = self.write(os.path.join(path, "new_module.py"), "work\n")
        git(self.repo, "config", "status.showUntrackedFiles", "no")
        self.idle(path)
        entry = self.entries(self.report())[self.wt_id("p/s1/scratchpad/wt-new")]
        self.assertIn("uncommitted_changes", entry["blocked"])
        self.assertEqual(disk._clean_worktree(entry, None, time.time(), True)[2], "uncommitted_changes")
        # Git's own check, the last one before the files go, must see them too.
        with mock.patch.object(disk, "SHOW_UNTRACKED", "--untracked-files=no"):
            self.assertEqual(disk._clean_worktree(entry, None, time.time(), True)[2], "worktree_remove_failed")
        self.assertTrue(os.path.exists(new_file))

    # ---- saved dirty status ---------------------------------------------------------------
    def test_saved_clean_status_is_rechecked_after_later_edits(self):
        path = self.worktree("p/s1/scratchpad/wt-later", "later-edit")
        self.commit(path, {"ff.txt": "ff\n"})
        git(self.repo, "merge", "-q", "--ff-only", "later-edit")
        self.idle(path)
        later = time.time() + 3 * DAY
        wid = self.wt_id("p/s1/scratchpad/wt-later")
        self.assertEqual(self.entries(self.report(now=later))[wid]["blocked"], [])

        # Edits that touch neither .git/HEAD nor the index, made after that scan.
        edited = time.time() + 60
        for name, text in (("README", "edited after the scan\n"), ("notes.txt", "new\n")):
            target = self.write(os.path.join(path, name), text)
            os.utime(target, (edited, edited))
        # A new process: only the saved caches remain.
        disk._WORKTREE_DIRTY_CACHE.clear()
        disk._WORKTREE_MERGE_CACHE.clear()
        self.assertIn("uncommitted_changes", self.entries(self.report(now=later))[wid]["blocked"])

    # ---- merge status -------------------------------------------------------------------
    def test_merge_status_and_reclaimable_per_case(self):
        cases = self.build_cases()
        doc = self.report()
        found = self.entries(doc)
        expect = {
            "ff": (True, []),
            "squash": (True, []),
            "unmerged": (False, []),
            "dirty": (True, ["uncommitted_changes"]),
            "untracked": (True, ["uncommitted_changes"]),
            "nocommit": (True, []),
        }
        for case, (merged, blocked) in expect.items():
            rel = os.path.relpath(cases[case], self.scratch).replace(os.sep, "/")
            entry = found[self.wt_id(rel)]
            self.assertEqual(entry["kind"], "worktrees", case)
            self.assertIs(entry["merged"], merged, case)
            self.assertEqual(entry["merged_into"], "main", case)
            self.assertEqual(entry["blocked"], blocked, case)
            self.assertEqual(entry["path"], cases[case], case)

    def test_squash_with_later_change_on_main_is_not_merged(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.commit(path, {"f.txt": "branch\n"})
        self.commit(self.repo, {"f.txt": "branch\n"}, "squash")
        self.commit(self.repo, {"f.txt": "main moved on\n"}, "edit")
        self.idle(path)
        entry = self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]
        self.assertIs(entry["merged"], False)

    def test_branch_deleting_a_file_still_present_on_main_is_not_merged(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.commit(path, {}, deletes=["old.txt"])
        self.idle(path)
        entry = self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]
        self.assertIs(entry["merged"], False)

    def test_origin_head_wins_and_names_merged_into(self):
        remote = os.path.join(self.tmp, "remote.git")
        git(self.tmp, "clone", "-q", "--bare", self.repo, remote)
        clone = os.path.join(self.tmp, "clone")
        git(self.tmp, "clone", "-q", remote, clone)
        path = self.worktree("p/s/scratchpad/wt", "feature", repo=clone)
        self.commit(path, {"f.txt": "f\n"})
        # Merged on the remote only; the local main in the clone is behind.
        git(path, "push", "-q", remote, "feature:main")
        git(clone, "fetch", "-q", "origin")
        self.idle(path)
        entry = self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]
        self.assertEqual(entry["merged_into"], "origin/main")
        self.assertIs(entry["merged"], True)

    def test_no_default_branch_is_unknown(self):
        other = os.path.join(self.tmp, "other")
        self.init_repo(other, branch="trunk")
        path = self.worktree("p/s/scratchpad/wt", "feature", repo=other)
        self.idle(path)
        entry = self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]
        self.assertIsNone(entry["merged"])
        self.assertIsNone(entry["merged_into"])
        self.assertEqual(entry["blocked"], [])

    def test_merged_needs_one_idle_hour_unmerged_keeps_a_day(self):
        merged = self.worktree("p/s1/scratchpad/wt-merged", "merged")
        unmerged = self.worktree("p/s2/scratchpad/wt-unmerged", "unmerged")
        self.commit(unmerged, {"u.txt": "u\n"})
        self.idle(merged, 2 * HOUR)
        self.idle(unmerged, 2 * HOUR)
        found = self.entries(self.report())
        self.assertEqual(found[self.wt_id("p/s1/scratchpad/wt-merged")]["blocked"], [])
        self.assertEqual(found[self.wt_id("p/s2/scratchpad/wt-unmerged")]["blocked"], ["active"])
        self.idle(merged, HOUR / 2)
        found = self.entries(self.report())
        self.assertEqual(found[self.wt_id("p/s1/scratchpad/wt-merged")]["blocked"], ["active"])

    @unittest.skipIf(os.name == "nt" or not (shutil.which("lsof") or os.path.exists("/usr/sbin/lsof")),
                     "lsof is POSIX only")
    def test_process_working_inside_blocks_a_merged_worktree(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.idle(path)
        # A grandchild: the scan ignores its own children (the git commands it runs).
        proc = subprocess.Popen(["/bin/sh", "-c", "sleep 30 & wait"], cwd=path, start_new_session=True)
        try:
            time.sleep(0.3)
            entry = self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]
        finally:
            os.killpg(proc.pid, signal.SIGKILL)
            proc.wait()
        self.assertIs(entry["merged"], True)
        self.assertEqual(entry["blocked"], ["active"])

    @unittest.skipUnless(os.name == "nt", "the NTFS rename probe is Windows only")
    def test_windows_process_or_open_file_inside_keeps_a_merged_worktree(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        ignored = self.write(os.path.join(path, "build", "local.env"), "ignored")
        self.idle(path)
        wid = self.wt_id("p/s/scratchpad/wt")
        parent = os.path.dirname(path)
        parent_mtime = os.stat(parent).st_mtime_ns
        idle_entry = self.entries(self.report())[wid]
        self.assertEqual(idle_entry["blocked"], [])
        # The probe must not make the session folder around it look recently used.
        self.assertEqual(os.stat(parent).st_mtime_ns, parent_mtime)

        for how in ("cwd at the root", "cwd in a subfolder", "open file"):
            with self.subTest(how=how), self.held(how, path, ignored):
                self.assertEqual(self.entries(self.report())[wid]["blocked"], ["active"])
                done = disk.clean([], merged_worktrees=True, yes=True, roots=self.roots,
                                  trash_dir=self.trash)
                self.assertEqual(done["moved"], [])
                self.assertEqual(done["skipped"], [{"id": wid, "reason": "active"}])
                # Something that moved in after the report: removal checks again.
                for do_it in (False, True):
                    moved, _, reason, _ = disk._clean_worktree(idle_entry, None, time.time(), do_it)
                    self.assertEqual((moved, reason), ([], "active"))
                self.assertTrue(os.path.isfile(ignored))
                self.assertTrue(os.path.isfile(os.path.join(path, "README")))
                self.assertIn(_key(path), self.listed_worktrees())

        done = disk.clean([], merged_worktrees=True, yes=True, roots=self.roots, trash_dir=self.trash)
        self.assertEqual(done["moved"], [path])
        self.assertFalse(os.path.exists(path))

    @unittest.skipUnless(os.name == "nt", "the NTFS rename probe is Windows only")
    def test_windows_scratch_session_in_use_is_skipped(self):
        used = self.write(os.path.join(self.scratch, "p", "used", "scratchpad", "build", "f.txt"))
        other = self.write(os.path.join(self.scratch, "p", "other", "scratchpad", "f.txt"))
        self.idle(self.scratch)
        session = os.path.join(self.scratch, "p", "used")
        ids = ["claude:scratch:p/used", "claude:scratch:p/other"]
        found = self.entries(self.report())
        self.assertEqual([found[eid]["blocked"] for eid in ids], [[], []])

        for how in ("cwd in a subfolder", "open file", "running program"):
            with self.subTest(how=how), self.held(how, session, used):
                found = self.entries(self.report())
                self.assertEqual([found[eid]["blocked"] for eid in ids], [["active"], []])
                done = disk.clean(ids[:1], yes=True, roots=self.roots, trash_dir=self.trash)
                self.assertEqual(done["moved"], [])
                self.assertEqual(done["skipped"], [{"id": ids[0], "reason": "active"}])
                self.assertTrue(os.path.isfile(used))

        done = disk.clean(ids, yes=True, roots=self.roots, trash_dir=self.trash)
        self.assertEqual(done["skipped"], [])
        self.assertFalse(os.path.exists(used))
        self.assertFalse(os.path.exists(other))

    @unittest.skipUnless(os.name == "nt", "the NTFS rename probe is Windows only")
    def test_windows_scan_does_not_count_as_using_the_folder(self):
        self.write(os.path.join(self.scratch, "p", "s", "scratchpad", "f.txt"))
        self.write(os.path.join(self.scratch, "loose.log"))
        self.idle(self.scratch)
        session = os.path.join(self.scratch, "p", "s")
        real = disk.measure

        def slow(path, *args, **kwargs):
            # The session is still being walked when the scratch root's turn comes.
            if path == session:
                with os.scandir(path) as handle:
                    next(handle, None)
                    time.sleep(1)
            return real(path, *args, **kwargs)

        with mock.patch.object(disk, "measure", side_effect=slow):
            found = self.entries(self.report())
        self.assertEqual(found["claude:scratch"]["blocked"], [])
        self.assertEqual(found["claude:scratch:p/s"]["blocked"], [])

    @unittest.skipUnless(os.name == "nt", "junctions are Windows only")
    def test_windows_junction_worktree_is_never_removed(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        target = os.path.join(self.tmp, "moved")
        os.rename(path, target)
        subprocess.run(["cmd.exe", "/c", "mklink", "/J", path, target], check=True, capture_output=True)
        readme = os.path.join(target, "README")
        self.assertFalse(winsupport.folder_in_use(path))
        with self.held("open file", target, readme):
            self.assertTrue(winsupport.folder_in_use(path))
        for do_it in (False, True):
            moved, _, reason, _ = disk._clean_worktree({"path": path, "bytes": 1}, None, time.time(), do_it)
            self.assertEqual((moved, reason), ([], "refused"))
        self.assertTrue(os.path.isfile(readme))
        # Still a repository: nothing of git's record of it was deleted.
        git(target, "status", "--porcelain")

    @unittest.skipUnless(os.name == "nt", "the NTFS rename probe is Windows only")
    def test_windows_probe_keeps_the_folder_name_and_reads_long_paths(self):
        folder = os.path.join(self.tmp, "MixedCase")
        os.makedirs(folder)
        self.assertFalse(winsupport.folder_in_use(os.path.join(self.tmp, "mixedcase")))
        self.assertIn("MixedCase", os.listdir(self.tmp))
        deep = os.path.join(folder, *["d" * 40] * 7)
        os.makedirs("\\\\?\\" + deep)
        self.addCleanup(shutil.rmtree, "\\\\?\\" + folder, True)
        with open("\\\\?\\" + os.path.join(deep, "f.txt"), "w", encoding="utf-8"):
            self.assertTrue(winsupport.folder_in_use(folder))
            self.assertTrue(winsupport.folder_in_use(deep))
        self.assertFalse(winsupport.folder_in_use(deep))
        self.assertFalse(winsupport.folder_in_use(os.path.join(folder, "gone", "gone")))
        self.assertTrue(winsupport.folder_in_use("\\\\localhost\\no_such_share_kanjo\\x"))
        # A read-only library refuses writers too, but nothing has it loaded.
        library = self.write(os.path.join(folder, "lib.dll"))
        os.chmod(library, stat.S_IREAD)
        self.addCleanup(os.chmod, library, stat.S_IWRITE)
        self.assertFalse(winsupport.folder_in_use(folder))

    @unittest.skipUnless(os.name == "nt", "MAX_PATH is a Windows limit")
    def test_windows_removes_a_worktree_with_paths_over_260_characters(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.addCleanup(shutil.rmtree, "\\\\?\\" + path, True)
        deep = "\\\\?\\" + os.path.join(path, "build", *["d" * 40] * 7)
        os.makedirs(deep)
        with open(os.path.join(deep, "f.txt"), "w", encoding="utf-8") as handle:
            handle.write("x")
        entry = {"path": path, "bytes": 1}
        moved, _, reason, detail = disk._clean_worktree(entry, None, time.time(), True)
        self.assertEqual((moved, reason, detail), ([path], None, None))
        self.assertFalse(os.path.exists(path))

    @unittest.skipUnless(os.name == "nt", "MAX_PATH is a Windows limit")
    def test_windows_measures_files_over_260_characters(self):
        root = os.path.join(self.tmp, "webapp")
        self.addCleanup(shutil.rmtree, "\\\\?\\" + root, True)
        now = time.time()
        old = now - 30 * DAY
        for top in ("node_modules", "src"):  # a dependency folder is measured by a function of its own
            deep = "\\\\?\\" + os.path.join(root, top, *["d" * 40] * 7)
            os.makedirs(deep)
            with open(os.path.join(deep, "big.bin"), "wb") as handle:
                handle.write(b"x" * 300000)
        for folder, _, names in os.walk("\\\\?\\" + root, topdown=False):
            for path in [os.path.join(folder, name) for name in names] + [folder]:
                os.utime(path, (old, old))
        measured = disk.measure(root, now)
        self.assertEqual((measured["errors"], measured["files"], measured["active"]), (0, 2, False))
        self.assertGreaterEqual(measured["bytes"], 600000)
        self.assertFalse(disk._has_newer_file(root, now, 7))
        os.utime(os.path.join(deep, "big.bin"), (now, now))
        self.assertTrue(disk.measure(root, now)["active"])
        self.assertTrue(disk._has_newer_file(root, now, 7))

    @unittest.skipUnless(os.name == "nt", "MAX_PATH is a Windows limit")
    def test_windows_moves_files_over_260_characters_to_another_volume(self):
        source, target = os.path.join(self.tmp, "session"), os.path.join(self.tmp, "volume2", "session")
        for folder in (source, target):
            self.addCleanup(shutil.rmtree, "\\\\?\\" + folder, True)
        deep = os.path.join(*["d" * 40] * 7, "note.txt")
        os.makedirs(os.path.dirname("\\\\?\\" + os.path.join(source, deep)))
        with open("\\\\?\\" + os.path.join(source, deep), "w") as handle:
            handle.write("x")
        other_volume = OSError(errno.EXDEV, "another volume")
        with mock.patch("os.replace", side_effect=other_volume), mock.patch("os.rename", side_effect=other_volume):
            disk._relocate(source, target)
        self.assertFalse(os.path.exists(source))
        self.assertTrue(os.path.isfile("\\\\?\\" + os.path.join(target, deep)))

    @contextlib.contextmanager
    def held(self, how, path, filename):
        """Keep the folder in use: a child process's cwd, an open file, or a program run from it."""
        if how == "open file":
            with open(filename, encoding="utf-8"):
                yield
            return
        if how == "running program":
            # Its cwd is elsewhere and it holds no file open: only the loaded image says so.
            exe = os.path.join(os.path.dirname(filename), "server.exe")
            shutil.copyfile(os.path.join(os.environ["SystemRoot"], "System32", "PING.EXE"), exe)
            # Backdated, or the 24-hour rule would block the folder without the probe.
            for changed in (exe, os.path.dirname(exe)):
                os.utime(changed, (time.time() - 2 * DAY,) * 2)
            with subprocess.Popen([exe, "-n", "120", "127.0.0.1"], cwd=self.tmp,
                                  stdout=subprocess.DEVNULL) as proc:
                try:
                    yield
                finally:
                    proc.kill()
                    proc.wait(timeout=30)
            return
        cwd = os.path.dirname(filename) if how == "cwd in a subfolder" else path
        code = "import sys; print('ready', flush=True); sys.stdin.read()"
        with subprocess.Popen([sys.executable, "-c", code], cwd=cwd, stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE) as proc:
            proc.stdout.readline()
            try:
                yield
            finally:
                proc.stdin.close()
                proc.wait(timeout=30)

    def test_merge_result_is_cached_by_head_and_default_sha(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.commit(path, {"f.txt": "f\n"})
        self.commit(self.repo, {"f.txt": "f\n"}, "squash")
        self.idle(path)
        self.assertIs(self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]["merged"], True)
        with open(disk_cache.cache_path(), encoding="utf-8") as handle:
            saved = json.load(handle)["worktrees"]
        self.assertTrue(any(k.startswith("merge\0" + path + "\0") for k in saved))
        disk._WORKTREE_MERGE_CACHE.clear()
        with mock.patch.object(disk, "_is_merged", side_effect=AssertionError("cache should answer")):
            self.assertIs(self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]["merged"], True)
        # Moving main changes the key, so the answer is computed again.
        self.commit(self.repo, {"f.txt": "changed\n"}, "edit")
        self.idle(path)
        self.assertIs(self.entries(self.report())[self.wt_id("p/s/scratchpad/wt")]["merged"], False)

    # ---- discovery ----------------------------------------------------------------------
    def test_discovery_in_scratch_tree(self):
        wt_a = self.worktree("proj/sess/scratchpad/wt-a", "a")
        wt_b = self.worktree("proj/sess2/scratchpad/sub/wt-b", "b")
        self.write(os.path.join(wt_a, "big.bin"), "a" * 20000)
        self.write(os.path.join(self.scratch, "proj", "sess", "scratchpad", "notes.md"), "notes")
        # A worktree-looking folder inside node_modules is never visited.
        hidden = os.path.join(self.scratch, "proj", "sess", "scratchpad", "node_modules", "pkg")
        self.write(os.path.join(hidden, ".git"), "gitdir: %s/.git/worktrees/pkg\n" % self.repo)
        # A worktree nested inside a found worktree is not reported twice.
        inner = os.path.join(wt_a, "inner")
        self.write(os.path.join(inner, ".git"), "gitdir: %s/.git/worktrees/inner\n" % self.repo)
        self.write(os.path.join(self.scratch, "loose.log"), "loose")
        self.idle(self.scratch)
        doc = self.report()
        found = self.entries(doc)
        ids = [e["id"] for a in doc["agents"] for e in a["entries"]]
        self.assertEqual(len(ids), len(set(ids)))
        worktrees = sorted(e for e in ids if found[e]["kind"] == "worktrees")
        self.assertEqual(worktrees, [self.wt_id("proj/sess/scratchpad/wt-a"),
                                     self.wt_id("proj/sess2/scratchpad/sub/wt-b")])
        self.assertEqual(found[self.wt_id("proj/sess/scratchpad/wt-a")]["path"], wt_a)
        self.assertEqual(found[self.wt_id("proj/sess2/scratchpad/sub/wt-b")]["path"], wt_b)
        sess = found["claude:scratch:proj/sess"]
        now = time.time()
        self.assertEqual(sess["bytes"], disk.measure(sess["path"], now, exclude=[wt_a])["bytes"])
        self.assertLess(sess["bytes"], disk.measure(sess["path"], now)["bytes"])
        self.assertEqual(found["claude:scratch:proj/sess2"]["files"], 0)
        whole = disk.measure(self.scratch, now)
        claude = [e for e in found.values() if e["path"].startswith(self.scratch)]
        self.assertEqual(sum(e["bytes"] for e in claude), whole["bytes"])
        self.assertEqual(sum(e["files"] for e in claude), whole["files"])
        self.assertEqual(found["claude:scratch"]["files"], 1)

    def test_repo_claude_worktrees_are_found(self):
        path = os.path.join(self.repo, ".claude", "worktrees", "feat")
        git(self.repo, "worktree", "add", "-q", "-b", "feat", path)
        self.idle(path)
        roots = dict(self.roots, repos=[self.repo])
        doc = disk.report(roots=roots, now=time.time(), rescan=True)
        entry = self.entries(doc)["claude:repo-worktree:repo/feat"]
        self.assertEqual(entry["path"], path)
        self.assertIs(entry["merged"], True)

    def test_codex_worktrees_carry_merge_fields(self):
        codex = os.path.join(self.tmp, "codex")
        sessions = os.path.join(codex, "sessions")
        os.makedirs(sessions)
        path = os.path.join(codex, "worktrees", "abc", "repo")
        os.makedirs(os.path.dirname(path))
        git(self.repo, "worktree", "add", "-q", "-b", "codex", path)
        self.idle(path)
        roots = dict(self.roots, codex_dirs=[sessions])
        entry = self.entries(disk.report(roots=roots, now=time.time(), rescan=True))["codex:worktree:abc/repo"]
        self.assertIs(entry["merged"], True)
        self.assertEqual(entry["merged_into"], "main")

    def test_idle_session_is_not_blocked_by_an_active_one(self):
        self.write(os.path.join(self.scratch, "p", "old", "scratchpad", "a.txt"), "a")
        self.idle(self.scratch)
        self.write(os.path.join(self.scratch, "p", "new", "scratchpad", "b.txt"), "b")
        found = self.entries(self.report())
        self.assertEqual(found["claude:scratch:p/old"]["blocked"], [])
        self.assertEqual(found["claude:scratch:p/new"]["blocked"], ["active"])

    # ---- clean --------------------------------------------------------------------------
    def test_clean_merged_worktrees_dry_run_then_yes(self):
        cases = self.build_cases()
        doc = self.report()
        found = self.entries(doc)
        ids = {case: self.wt_id(os.path.relpath(p, self.scratch).replace(os.sep, "/"))
               for case, p in cases.items()}
        plan = disk.clean([], merged_worktrees=True, dry_run=True, yes=True, roots=self.roots,
                          trash_dir=self.trash)
        self.assertEqual(sorted(plan["moved"]), sorted([cases["ff"], cases["squash"], cases["nocommit"]]))
        self.assertEqual(plan["freed_bytes"], sum(found[ids[c]]["bytes"] for c in ("ff", "squash", "nocommit")))
        skipped = {s["id"]: s["reason"] for s in plan["skipped"]}
        self.assertEqual(skipped, {
            ids["unmerged"]: "not_merged",
            ids["dirty"]: "uncommitted_changes",
            ids["untracked"]: "uncommitted_changes",
        })
        for path in cases.values():
            self.assertTrue(os.path.isdir(path))

        done = disk.clean([], merged_worktrees=True, yes=True, roots=self.roots, trash_dir=self.trash)
        self.assertEqual(sorted(done["moved"]), sorted(plan["moved"]))
        listed = self.listed_worktrees()
        for case in ("ff", "squash", "nocommit"):
            self.assertFalse(os.path.exists(cases[case]), case)
            self.assertNotIn(_key(cases[case]), listed)
        for case in ("unmerged", "dirty", "untracked"):
            self.assertIn(_key(cases[case]), listed)
        for case in ("unmerged", "dirty", "untracked"):
            self.assertTrue(os.path.isdir(cases[case]), case)
        branches = subprocess.check_output(["git", "-C", self.repo, "branch", "--format=%(refname:short)"],
                                           text=True).split()
        for branch in cases:
            self.assertIn(branch, branches)
        self.assertEqual(os.listdir(self.trash), [])
        self.assertFalse(os.path.exists(disk_cache.cache_path()))

    def test_changes_after_report_block_removal(self):
        for name, contents in (("README", "modified\n"), ("new.txt", "untracked\n")):
            with self.subTest(name=name):
                path = self.worktree("p/s/scratchpad/" + name.replace(".", "-"),
                                     "feature-" + name.replace(".", "-"))
                self.idle(path)
                entry = self.entries(self.report())[self.wt_id(
                    os.path.relpath(path, self.scratch).replace(os.sep, "/"))]
                self.assertEqual(entry["blocked"], [])
                self.write(os.path.join(path, name), contents)
                moved, _, reason, _ = disk._clean_worktree(entry, None, time.time(), True)
                self.assertEqual(moved, [])
                self.assertEqual(reason, "uncommitted_changes")
                self.assertTrue(os.path.isdir(path))

    def test_remove_refused_by_git_is_reported(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.idle(path)
        git(self.repo, "worktree", "lock", path)
        done = disk.clean([], merged_worktrees=True, yes=True, roots=self.roots, trash_dir=self.trash)
        self.assertEqual(done["moved"], [])
        self.assertEqual(len(done["skipped"]), 1)
        self.assertEqual(done["skipped"][0]["reason"], "worktree_remove_failed")
        self.assertIn("detail", done["skipped"][0])
        self.assertTrue(os.path.isdir(path))

    def test_cli_merged_worktrees_flag(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.idle(path)
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = cli.main(["disk", "clean", "--merged-worktrees", "--dry-run"])
        self.assertEqual(code, 0, err.getvalue())
        self.assertEqual(json.loads(out.getvalue())["moved"], [path])
        self.assertTrue(os.path.isdir(path))
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(cli.main(["disk", "clean"]), 2)

    def test_cli_confirmation_restricts_new_worktrees(self):
        first = self.worktree("p/s/scratchpad/first", "first")
        self.idle(first)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(cli.main(["disk", "clean", "--merged-worktrees", "--dry-run"]), 0)
        preview = json.loads(out.getvalue())["moved"]
        self.assertEqual(preview, [first])
        later = self.worktree("p/s/scratchpad/later", "later")
        self.idle(later)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(cli.main(["disk", "clean", "--merged-worktrees", "--yes", "--only-paths", json.dumps(preview)]), 0)
        result = json.loads(out.getvalue())
        self.assertEqual(result["moved"], [first])
        self.assertTrue(os.path.isdir(later))
        self.assertTrue(any(s["reason"] == "changed" for s in result["skipped"]))

    def test_cli_reads_large_preview_from_stdin(self):
        paths = [f"/tmp/preview path {i}" for i in range(5000)]
        with mock.patch("sys.stdin", io.StringIO(json.dumps(paths))), \
             mock.patch.object(cli, "disk_clean", return_value={}) as clean, \
             contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(cli.main(["disk", "clean", "claude:scratch", "--yes", "--only-paths", "-"]), 0)
        self.assertEqual(clean.call_args.kwargs["only_paths"], paths)

    def test_cli_empty_and_invalid_preview_lists(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        self.idle(path)
        for value, expected in (("[]", 0), ("null", 2), ('[1]', 2)):
            with self.subTest(value=value), contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(cli.main(["disk", "clean", "--merged-worktrees", "--yes", "--only-paths", value]), expected)
                self.assertTrue(os.path.isdir(path))

    def test_scratch_clean_leaves_worktrees_inside_in_place(self):
        path = self.worktree("p/s/scratchpad/wt", "feature")
        notes = self.write(os.path.join(self.scratch, "p", "s", "scratchpad", "notes.md"), "n")
        loose = self.write(os.path.join(self.scratch, "loose.log"), "l")
        self.idle(self.scratch)
        self.report()
        done = disk.clean(["claude:scratch"], yes=True, roots=self.roots, trash_dir=self.trash)
        self.assertEqual(sorted(done["moved"]), sorted([loose, notes]))
        self.assertFalse(os.path.exists(notes))
        self.assertFalse(os.path.exists(loose))
        self.assertTrue(os.path.isdir(path))
        self.assertIn(_key(path), self.listed_worktrees())


def _key(path):
    return os.path.normcase(os.path.normpath(path))


if __name__ == "__main__":
    unittest.main()
