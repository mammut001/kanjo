"""Repositories whose folder name looks like a file name."""

import shutil
import tempfile
import unittest

from kanjo.cache import SessionCache
from kanjo.export import ScanResult, build_export
from kanjo.identity import Resolver
from tests.support import ALICE, FakeFS
from tests.test_cache_staleness import make_session, project_summary


class DottedFolderTest(unittest.TestCase):
    """A repository in ``next.js`` or ``alice.github.io`` is found like any other, whatever was asked first."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-stale-test-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.fs = FakeFS()
        self.addCleanup(self.fs.cleanup)

    def projects(self, sessions, cached=True):
        return {p[0] for p in project_summary(build_export(
            scan_result=ScanResult(sessions, [], {}), cache=SessionCache(self.tmp) if cached else None,
            home=ALICE, fs_root=self.fs.root))}

    def test_a_working_directory(self):
        for name in ("next.js", "alice.github.io"):
            folder = ALICE + "/code/" + name
            self.fs.repo(folder, [("origin", "https://github.com/alice/%s.git" % name)])
            self.fs.write(folder + "/src/a.py", "")
            for paths in ([], [[folder]], [[folder + "/src/a.py"]], [[folder], [folder + "/README.md"]]):
                with self.subTest(name=name, paths=paths):
                    self.assertEqual(self.projects([make_session("s1", folder, paths)], cached=False),
                                     {"github.com/alice/" + name})

    def test_a_folder_listed_before_a_file_in_it(self):
        folder = ALICE + "/code/next.js"
        self.fs.repo(folder, [("origin", "https://github.com/alice/next.js.git")])
        for start in (ALICE + "/code", None):
            resolver = Resolver(home=ALICE, fs_root=self.fs.root)
            for path in (start, folder, folder + "/src/a.py", folder):
                if path:
                    project = resolver.resolve(path)
            self.assertEqual(project.id, "github.com/alice/next.js")

    def test_a_remote_added_to_a_folder_that_a_session_only_names(self):
        folder = ALICE + "/code/next.js"
        self.fs.repo(folder)
        session = make_session("s1", ALICE + "/code", [[folder]])
        for _ in range(2):
            self.assertEqual(self.projects([session]), {folder})
        self.fs.write(folder + "/.git/config", '[remote "origin"]\n\turl = https://github.com/alice/next.js.git\n')
        self.assertEqual(self.projects([session]), {"github.com/alice/next.js"})

    def test_a_folder_that_becomes_a_repository_below_a_known_one(self):
        outer, folder = ALICE + "/code", ALICE + "/code/next.js"
        self.fs.write(folder + "/a.py", "")
        plain = make_session("s1", outer, t0=1790000000.0)
        inside = make_session("s2", folder, [[folder + "/a.py"]], t0=1790001000.0)
        self.assertEqual(self.projects([plain]), {outer})  # not a repository, and that is remembered
        self.fs.repo(folder, [("origin", "https://github.com/alice/next.js.git")])
        self.assertIn("github.com/alice/next.js", self.projects([plain, inside]))
        self.fs.repo(outer, [("origin", "https://github.com/alice/all.git")])
        for _ in range(2):
            self.assertIn("github.com/alice/next.js", self.projects([plain, inside]))


if __name__ == "__main__":
    unittest.main()
