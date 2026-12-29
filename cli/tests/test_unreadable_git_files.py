"""A git file that could not be read during one run must not decide the project of the next ones."""

import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo.cache import SessionCache
from kanjo.export import ScanResult, build_export
from tests.support import ALICE, FakeFS
from tests.test_cache_staleness import make_session, project_summary


class UnreadableGitFileTest(unittest.TestCase):
    """A git file that another program holds open for a moment must not rename the project for good."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.fs = FakeFS()
        self.addCleanup(self.fs.cleanup)

    def export(self, sessions, blocked=None, cached=True):
        real = open

        def maybe_open(path, *args, **kwargs):
            if blocked and not isinstance(path, int) and os.path.normpath(os.fspath(path)) == blocked:
                raise PermissionError(13, "Permission denied", path)
            return real(path, *args, **kwargs)

        with mock.patch("builtins.open", maybe_open):
            return project_summary(build_export(
                scan_result=ScanResult(list(sessions), [], {}), cache=SessionCache(self.tmp) if cached else None,
                home=ALICE, fs_root=self.fs.root))

    def test_the_next_run_reads_it_again(self):
        app, tree, inner, module = (ALICE + "/code/app", ALICE + "/code/app-wt", ALICE + "/code/app/inner",
                                    ALICE + "/code/app/module")
        self.fs.repo(app, [("origin", "https://github.com/alice/app.git")])
        self.fs.worktree(app, tree)
        self.fs.repo(inner, [("origin", "https://github.com/alice/inner.git")])
        self.fs.write(module + "/.git", "gitdir: ../.git/modules/module\n")
        self.fs.write(app + "/.git/modules/module/HEAD", "ref: refs/heads/main\n")
        self.fs.write(app + "/.git/modules/module/config",
                      '[remote "origin"]\n\turl = https://github.com/alice/module.git\n')
        folders = (app, tree, inner, module)
        for folder in folders:
            self.fs.write(folder + "/src/a.py", "")
            self.fs.write(folder + "/src/deep/b.py", "")
        sessions = [make_session("s%d" % i, folder, [[folder + "/src/a.py"], [folder + "/src/deep/b.py"]],
                                 t0=1790000000.0 + 1000 * i) for i, folder in enumerate(folders)]
        right = self.export(sessions, cached=False)
        self.assertEqual({p[0] for p in right},
                         {"github.com/alice/app", "github.com/alice/inner", "github.com/alice/module"})
        changed = 0
        for name in (app + "/.git/config", tree + "/.git", app + "/.git/worktrees/app-wt/commondir",
                     inner + "/.git/config", module + "/.git", app + "/.git/modules/module/config"):
            with self.subTest(name=name):
                shutil.rmtree(self.tmp)
                blocked = os.path.normpath(self.fs.root + name)
                self.assertTrue(os.path.isfile(blocked), blocked)
                changed += self.export(sessions, blocked) != right
                self.assertEqual(self.export(sessions), right)
                self.assertEqual(self.export(sessions), right)
        self.assertGreater(changed, 2)  # the files really were needed

    def test_a_deleted_worktree_is_not_given_away_for_good(self):
        app, other, gone = (ALICE + "/code/app", ALICE + "/elsewhere/other", ALICE + "/code/app-gone")
        self.fs.repo(app, [("origin", "https://github.com/alice/app.git")])
        self.fs.repo(other, [("origin", "https://github.com/alice/other.git")])
        for folder in (app, other):
            self.fs.write(folder + "/src/a.py", "")
        sessions = [make_session("s%d" % i, folder, [[folder + "/src/a.py"]], t0=1790000000.0 + 1000 * i)
                    for i, folder in enumerate((app, other, gone))]
        right = self.export(sessions, cached=False)
        self.assertEqual({p[0] for p in right}, {"github.com/alice/app", "github.com/alice/other"})
        blocked = os.path.normpath(self.fs.root + app + "/.git/config")
        self.assertNotEqual(self.export(sessions, blocked), right)
        self.assertEqual(self.export(sessions), right)


    def test_folders_that_were_looked_up_later_are_read_again_too(self):
        app, tree, kit = ALICE + "/code/app", ALICE + "/wt/feature", ALICE + "/wt/feature/Packages/Kit"
        self.fs.write(app + "/.git", "gitdir: " + ALICE + "/gitdirs/app\n")
        self.fs.write(ALICE + "/gitdirs/app/HEAD", "ref: refs/heads/main\n")
        self.fs.write(ALICE + "/gitdirs/app/config", '[remote "origin"]\n\turl = https://github.com/alice/app.git\n')
        for name in ("/src/deep/a.py", "/lib/x/b.py"):
            self.fs.write(app + name, "")
        separate = [make_session("a", app, [[app + "/src/deep/a.py"], [app + "/lib/x/b.py"]]),
                    make_session("b", app + "/src/deep", [[app + "/src/deep/a.py"]], t0=1790001000.0),
                    make_session("c", ALICE, [[app + "/lib/x/b.py"]], t0=1790002000.0)]
        big = ALICE + "/repos/big"
        self.fs.repo(big, [("origin", "https://github.com/alice/big.git")])
        self.fs.worktree(big, tree)
        self.fs.repo(kit, [])
        self.fs.write(kit + "/src/a.py", "")
        nested = [make_session("k", kit, [[kit + "/src/a.py"]])]
        for sessions, name, project in ((separate, app + "/.git", "github.com/alice/app"),
                                        (nested, tree + "/.git", "github.com/alice/big")):
            with self.subTest(name=name):
                right = self.export(sessions, cached=False)
                self.assertEqual([p[0] for p in right], [project])
                self.assertNotEqual(self.export(sessions, os.path.normpath(self.fs.root + name)), right)
                self.assertEqual(self.export(sessions), right)
                self.assertEqual(self.export(sessions), right)

    def test_an_unrelated_deleted_worktree_does_not_hide_a_change(self):
        app, other, gone = ALICE + "/code/app", ALICE + "/elsewhere/other", ALICE + "/elsewhere/other-gone"
        self.fs.repo(app)
        self.fs.repo(other, [("origin", "https://github.com/alice/other.git")])
        self.fs.write(app + "/src/a.py", "")
        self.fs.write(other + "/src/o.py", "")
        sessions = [make_session("s%d" % i, folder, [[folder + name]], t0=1790000000.0 + 1000 * i)
                    for i, (folder, name) in enumerate(((app, "/src/a.py"), (other, "/src/o.py"), (gone, "/src/o.py")))]
        self.export(sessions)
        self.assertIn(app, {p[0] for p in self.export(sessions)})
        self.fs.write(app + "/.git/config", '[remote "origin"]\n\turl = https://github.com/alice/app.git\n')
        self.assertEqual({p[0] for p in self.export(sessions)}, {"github.com/alice/app", "github.com/alice/other"})

    def test_guesses_are_kept_while_a_git_file_stays_closed(self):
        app, other, gone = ALICE + "/code/app", ALICE + "/elsewhere/other", ALICE + "/elsewhere/other-gone"
        for folder, name in ((app, "app"), (other, "other")):
            self.fs.repo(folder, [("origin", "https://github.com/alice/%s.git" % name)])
            self.fs.write(folder + "/src/%s.py" % name, "")
        sessions = [make_session("s%d" % i, folder, [[folder + name]], t0=1790000000.0 + 1000 * i) for i, (folder, name) in
                    enumerate(((app, "/src/app.py"), (other, "/src/other.py"), (gone, "/src/other.py")))]
        blocked = os.path.normpath(self.fs.root + app + "/.git/config")
        self.export(sessions, blocked)
        with mock.patch("kanjo.cache.WorktreeCache.put_worktree") as guessed:
            self.export(sessions, blocked)
            guessed.assert_not_called()
            self.export(sessions)
            guessed.assert_called()


if __name__ == "__main__":
    unittest.main()
