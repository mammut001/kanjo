"""CLAUDE_CONFIG_DIR, CODEX_HOME and COPILOT_HOME move an agent's data directory.

Kanjo reads the moved directory and the default one, so history written before the
move is kept. ``KANJO_*_DIR`` still replaces both, and an empty variable is unset.
"""

import contextlib
import sqlite3
import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo import export
from kanjo.sources import claude, codex, copilot
from kanjo.sources.base import relocated_dirs
from tests.support import FIXTURE_DIRS

RELOCATION_VARS = ("CLAUDE_CONFIG_DIR", "CODEX_HOME", "COPILOT_HOME")
OVERRIDE_VARS = ("KANJO_CLAUDE_DIR", "KANJO_CODEX_DIR", "KANJO_COPILOT_DIR", "KANJO_DATA_DIR")


def _env(home, **values):
    """An environment with a fake home and only the given variables set."""
    env = {k: v for k, v in os.environ.items()
           if k not in RELOCATION_VARS and k not in OVERRIDE_VARS}
    env["HOME"] = home
    env["USERPROFILE"] = home
    env.update(values)
    return env


class RelocatedDirsHelperTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-reloc-")
        self.home = os.path.join(self.tmp, "home")
        os.makedirs(self.home)
        self.default = os.path.join(self.home, ".claude", "projects")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _roots(self, **values):
        with mock.patch.dict(os.environ, _env(self.home, **values), clear=True):
            return relocated_dirs("KANJO_CLAUDE_DIR", ["~/.claude/projects"],
                                  "CLAUDE_CONFIG_DIR", ["projects"])

    def test_unset_variable_gives_only_the_defaults(self):
        self.assertEqual(self._roots(), [self.default])

    def test_empty_variable_counts_as_unset(self):
        self.assertEqual(self._roots(CLAUDE_CONFIG_DIR=""), [self.default])
        self.assertEqual(self._roots(CLAUDE_CONFIG_DIR="   "), [self.default])

    def test_moved_directory_is_read_before_the_default(self):
        moved = os.path.join(self.tmp, "work-config")
        roots = self._roots(CLAUDE_CONFIG_DIR=moved)
        self.assertEqual(roots, [os.path.join(moved, "projects"), self.default])

    def test_variable_pointing_at_the_default_home_is_deduplicated(self):
        dot_claude = os.path.join(self.home, ".claude")
        roots = self._roots(CLAUDE_CONFIG_DIR=dot_claude)
        self.assertEqual(roots, [self.default])

    def test_same_real_path_through_a_link_is_counted_once(self):
        real = os.path.join(self.tmp, "real-projects")
        os.makedirs(real)
        link = os.path.join(self.tmp, "link-projects")
        try:
            os.symlink(real, link, target_is_directory=True)
        except (OSError, NotImplementedError) as exc:
            self.skipTest("cannot create a symlink here: %s" % exc)
        with mock.patch.dict(os.environ, {"X_HOME": real}, clear=True):
            out = relocated_dirs("KANJO_X_DIR", [link], "X_HOME", [""])
        self.assertEqual(len(out), 1)

    def test_override_variable_replaces_everything(self):
        override = os.path.join(self.tmp, "override")
        roots = self._roots(KANJO_CLAUDE_DIR=override, CLAUDE_CONFIG_DIR=os.path.join(self.tmp, "moved"))
        self.assertEqual(roots, [override])

    def test_kanjo_data_dir_without_override_gives_no_roots(self):
        self.assertEqual(self._roots(KANJO_DATA_DIR=self.tmp, CLAUDE_CONFIG_DIR=os.path.join(self.tmp, "m")), [])


class AgentRootsTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-reloc-agents-")
        self.home = os.path.join(self.tmp, "home")
        os.makedirs(self.home)
        self.moved = os.path.join(self.tmp, "moved")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _with(self, **values):
        return mock.patch.dict(os.environ, _env(self.home, **values), clear=True)

    def test_claude_reads_projects_under_config_dir(self):
        with self._with(CLAUDE_CONFIG_DIR=self.moved):
            roots = claude.roots()
        self.assertEqual(roots[0], os.path.join(self.moved, "projects"))
        self.assertIn(os.path.join(self.home, ".claude", "projects"), roots)

    def test_codex_reads_both_session_folders_under_codex_home(self):
        with self._with(CODEX_HOME=self.moved):
            roots = codex.roots()
        self.assertEqual(roots[:2], [os.path.join(self.moved, "sessions"),
                                     os.path.join(self.moved, "archived_sessions")])
        self.assertIn(os.path.join(self.home, ".codex", "sessions"), roots)

    def test_copilot_reads_session_state_under_copilot_home(self):
        with self._with(COPILOT_HOME=self.moved):
            roots = copilot.roots()
        self.assertEqual(roots[0], self.moved)
        self.assertIn(os.path.join(self.home, ".copilot"), roots)

    def test_override_wins_over_relocation(self):
        with self._with(KANJO_CODEX_DIR=os.path.join(self.tmp, "o"), CODEX_HOME=self.moved):
            self.assertEqual(codex.roots(), [os.path.join(self.tmp, "o")])
        with self._with(KANJO_COPILOT_DIR=os.path.join(self.tmp, "c"), COPILOT_HOME=self.moved):
            self.assertEqual(copilot.roots(), [os.path.join(self.tmp, "c")])

    def test_unset_relocation_keeps_the_old_defaults(self):
        with self._with():
            self.assertEqual(codex.roots(), [os.path.join(self.home, ".codex", "sessions"),
                                             os.path.join(self.home, ".codex", "archived_sessions")])
            self.assertEqual(copilot.roots(), [os.path.join(self.home, ".copilot")])


class MovedAndDefaultHistoryTests(unittest.TestCase):
    """Old history in the default folder and a copy in the moved folder: one session."""

    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-reloc-scan-")
        self.default_projects = os.path.join(self.tmp, "default", "projects")
        self.moved_projects = os.path.join(self.tmp, "moved", "projects")
        shutil.copytree(FIXTURE_DIRS["claude"][0], self.default_projects)
        shutil.copytree(FIXTURE_DIRS["claude"][0], self.moved_projects)

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _billed(self, roots):
        result = export.scan(dirs={"claude": roots})
        sessions = export.dedupe(result.sessions)
        return len(sessions), sum(len(s.messages) for s in sessions)

    def test_moved_copy_of_history_is_not_counted_twice(self):
        single = self._billed([self.default_projects])
        self.assertGreater(single[0], 0)
        both = self._billed([self.moved_projects, self.default_projects])
        self.assertEqual(both, single)

    def test_moved_only_history_is_read(self):
        single = self._billed([self.default_projects])
        self.assertEqual(self._billed([self.moved_projects]), single)




class ReviewRegressionTests(unittest.TestCase):
    def test_copilot_events_in_one_root_and_database_in_the_other(self):
        base = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, base, ignore_errors=True)
        events = os.path.join(base, "default", "session-state", "ses-1")
        os.makedirs(events)
        open(os.path.join(events, "events.jsonl"), "w").close()
        moved = os.path.join(base, "moved")
        os.makedirs(moved)
        with contextlib.closing(sqlite3.connect(os.path.join(moved, "session-store.db"))) as conn:
            conn.execute("CREATE TABLE assistant_usage_events (session_id TEXT)")
            conn.executemany("INSERT INTO assistant_usage_events VALUES (?)", [("ses-1",), ("ses-2",)])
            conn.commit()

        found = [path for path, _ in copilot.discover(dirs=[moved, os.path.join(base, "default")])]

        self.assertEqual(sorted(p.rsplit("::", 1)[-1] if "::" in p else "events" for p in found),
                         ["events", "ses-2"])

    def test_quoted_and_relative_values_become_absolute(self):
        with mock.patch.dict(os.environ, {"CODEX_HOME": '"rel-codex"'}):
            os.environ.pop("KANJO_CODEX_DIR", None)
            os.environ.pop("KANJO_DATA_DIR", None)
            first = codex.roots()[0]
        self.assertEqual(first, os.path.join(os.path.abspath("rel-codex"), "sessions"))


if __name__ == "__main__":
    unittest.main()
