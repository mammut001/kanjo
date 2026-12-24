"""Windows spellings of one location must give one answer in attribution.

Covers: folder projects keyed by the on-disk casing (and deleted folders folded
case-insensitively), ``\\\\?\\`` / ``\\\\?\\UNC\\`` / ``\\\\localhost\\C$`` / SUBST
spellings in the folder rule and in config prefix matching, the scratchpad decoder
refusing an ambiguous sibling, and empty ``exclude`` entries being ignored.

Most tests are pure string checks and run on macOS/Linux too; the ones that touch
the real file system are skipped unless the host is Windows.
"""

from __future__ import annotations

import os
import shutil
import sys
import tempfile
import unittest
from unittest import mock

from kanjo import config, identity, winsupport
from kanjo.identity import Resolver, ScratchpadDecoder

ALICE = "C:\\Users\\alice"
NOTES = "C:\\Users\\alice\\code\\notes"
ON_WINDOWS = sys.platform.startswith("win")


class ExtendedSpellingTest(unittest.TestCase):
    """``\\\\?\\``, UNC admin shares and SUBST drives name the same location."""

    def test_canonical_folds_extended_and_admin_share_prefixes(self):
        self.assertEqual(winsupport.canonical_windows_path("\\\\?\\C:\\Users\\alice\\code"), NOTES.rsplit("\\", 1)[0])
        self.assertEqual(winsupport.canonical_windows_path("\\\\localhost\\C$\\Users\\alice"), "C:\\Users\\alice")
        self.assertEqual(winsupport.canonical_windows_path("\\\\127.0.0.1\\c$"), "C:\\")
        self.assertEqual(winsupport.canonical_windows_path("\\\\?\\UNC\\server\\share\\x"), "\\\\server\\share\\x")
        self.assertEqual(winsupport.canonical_windows_path("\\\\server\\share\\x"), "\\\\server\\share\\x")

    def test_normcase_key_is_equal_across_spellings(self):
        key = winsupport.normcase_key(NOTES)
        for spelling in (
            "\\\\?\\" + NOTES,
            "\\\\localhost\\C$" + NOTES[2:],
            "\\\\?\\UNC\\localhost\\C$" + NOTES[2:],
            "c:/users/ALICE/code/notes",
        ):
            self.assertEqual(winsupport.normcase_key(spelling), key, spelling)

    def test_posix_paths_are_untouched(self):
        self.assertEqual(winsupport.canonical_windows_path("/Users/alice/\\\\?\\x"), "/Users/alice/\\\\?\\x")
        self.assertEqual(winsupport.normcase_key("/Users/Alice/x"), "/Users/Alice/x")

    def test_subst_drive_maps_to_its_target(self):
        # SUBST is a DOS device mapping; the lookup is faked so this runs anywhere.
        def fake_subst(drive):
            return "C:\\Users\\alice\\code" if drive.upper() == "X:" else None

        with mock.patch.object(winsupport, "_subst_target", side_effect=fake_subst):
            self.assertEqual(winsupport.canonical_windows_path("X:\\kanjo\\src"),
                             "C:\\Users\\alice\\code\\kanjo\\src")
            self.assertEqual(winsupport.canonical_windows_path("x:/kanjo"), "C:\\Users\\alice\\code\\kanjo")
            self.assertEqual(winsupport.canonical_windows_path("D:\\other"), "D:\\other")

    def test_resolver_clean_folds_extended_prefix(self):
        self.assertEqual(Resolver.clean("\\\\?\\" + NOTES), NOTES)
        self.assertEqual(Resolver.clean("\\\\localhost\\C$\\Users\\alice\\code\\notes"), NOTES)

    def test_deleted_folder_under_extended_prefix_is_the_same_project(self):
        r = Resolver(home=ALICE)
        plain = r.resolve(NOTES + "-gone", allow_missing_fallback=True)
        extended = r.resolve("\\\\?\\" + NOTES + "-gone", allow_missing_fallback=True)
        self.assertIsNotNone(plain)
        self.assertIs(plain, extended)

    def test_config_exclude_and_override_match_extended_and_admin_spellings(self):
        for spelling in ("\\\\?\\" + NOTES + "\\src",
                         "\\\\localhost\\C$" + NOTES[2:] + "\\src",
                         "\\\\?\\UNC\\localhost\\C$" + NOTES[2:] + "\\src"):
            self.assertEqual(config.Config(exclude=[NOTES]).match_override(spelling), ("exclude", None), spelling)
            self.assertEqual(config.Config(overrides={NOTES: "github.com/acme/notes"}).match_override(spelling),
                             ("override", "github.com/acme/notes"), spelling)
        self.assertIsNone(config.Config(exclude=[NOTES]).match_override("C:\\Users\\alice\\code\\other\\src"))

    def test_config_prefix_written_in_extended_form_matches_plain_cwd(self):
        cfg = config.Config(exclude=["\\\\?\\" + NOTES])
        self.assertEqual(cfg.match_override(NOTES + "\\a.py"), ("exclude", None))

    def test_config_exclude_matches_subst_spelling(self):
        def fake_subst(drive):
            return "C:\\Users\\alice\\code" if drive.upper() == "X:" else None

        with mock.patch.object(winsupport, "_subst_target", side_effect=fake_subst):
            cfg = config.Config(exclude=["C:\\Users\\alice\\code\\notes"])
            self.assertEqual(cfg.match_override("X:\\notes\\a.py"), ("exclude", None))


class FolderIdentityTest(unittest.TestCase):
    """One folder under two casings is one project."""

    def test_deleted_folder_logged_in_two_casings_is_one_project(self):
        r = Resolver(home=ALICE)
        a = r.resolve("C:\\Users\\alice\\code\\Gone-Proj", allow_missing_fallback=True)
        b = r.resolve("c:\\users\\alice\\code\\gone-proj", allow_missing_fallback=True)
        self.assertIsNotNone(a)
        self.assertIs(a, b)
        self.assertEqual(len(r.projects), 1)

    def test_get_project_matches_windows_ids_case_insensitively(self):
        r = Resolver(home=ALICE)
        a = r._get_project("C:\\Users\\alice\\code\\Notes", "Notes", None, [])
        b = r._get_project("c:/users/alice/code/notes", "notes", None, [])
        self.assertIs(a, b)
        self.assertEqual(sorted(r.projects), ["C:\\Users\\alice\\code\\Notes"])

    def test_posix_ids_stay_case_sensitive(self):
        r = Resolver(home="/Users/alice")
        a = r._get_project("/Users/alice/Notes", "Notes", None, [])
        b = r._get_project("/Users/alice/notes", "notes", None, [])
        self.assertIsNot(a, b)

    def test_disk_path_leaves_posix_and_fake_root_paths_alone(self):
        self.assertEqual(Resolver(home="/Users/alice")._disk_path("/Users/alice/Notes"), "/Users/alice/Notes")
        self.assertEqual(Resolver(home="/", fs_root="/tmp/fake")._disk_path("C:\\Users\\x"), "C:\\Users\\x")

    @unittest.skipUnless(ON_WINDOWS, "needs the real Windows file system")
    def test_disk_spelling_takes_the_stored_case(self):
        base = tempfile.mkdtemp(prefix="kanjo-case-")
        try:
            folder = os.path.join(base, "Notes Dir")
            os.makedirs(folder)
            on_disk = winsupport.disk_spelling(folder)
            lowered = "c:" + folder[2:].lower()
            self.assertEqual(winsupport.disk_spelling(lowered), on_disk)
            self.assertEqual(winsupport.disk_spelling("\\\\?\\" + folder), on_disk)
            missing = os.path.join(folder, "gone-x")
            self.assertEqual(winsupport.disk_spelling(missing.lower()[:2] + missing[2:].lower()),
                             on_disk + "\\gone-x")
        finally:
            shutil.rmtree(base, ignore_errors=True)

    @unittest.skipUnless(ON_WINDOWS, "needs the real Windows file system")
    def test_folder_project_is_one_project_for_two_casings(self):
        base = tempfile.mkdtemp(prefix="kanjo-folder-")
        try:
            folder = os.path.join(base, "notes")
            os.makedirs(folder)
            r = Resolver(home=base)
            with mock.patch.object(Resolver, "_folder_ok", return_value=True):
                a = r.folder_project(folder)
                b = r.folder_project("c:" + folder[2:].lower())
            self.assertIsNotNone(a)
            self.assertIs(a, b)
            self.assertEqual(len(r.projects), 1)
        finally:
            shutil.rmtree(base, ignore_errors=True)


class ScratchpadSiblingTest(unittest.TestCase):
    """``dup a`` and ``dup-a`` both encode as ``dup-a``: the name cannot say which."""

    def setUp(self):
        self.base = tempfile.mkdtemp(prefix="kanjo-scratch-")

    def tearDown(self):
        shutil.rmtree(self.base, ignore_errors=True)

    def test_ambiguous_siblings_return_none(self):
        os.makedirs(os.path.join(self.base, "dup a"))
        os.makedirs(os.path.join(self.base, "dup-a"))
        self.assertIsNone(ScratchpadDecoder()._walk_windows_from(self.base, "dup-a", 0))

    def test_unique_sibling_still_decodes(self):
        os.makedirs(os.path.join(self.base, "dup a"))
        self.assertEqual(ScratchpadDecoder()._walk_windows_from(self.base, "dup-a", 0),
                         os.path.join(self.base, "dup a"))

    def test_ambiguity_deeper_down_returns_none(self):
        for name in ("tcf canada", "tcf-canada"):
            os.makedirs(os.path.join(self.base, name, "src"))
        self.assertIsNone(ScratchpadDecoder()._walk_windows_from(self.base, "tcf-canada-src", 0))


class EmptyExcludeTest(unittest.TestCase):
    """An empty ``exclude`` entry must not match every session."""

    def test_empty_entries_do_not_match(self):
        for entry in ("", "   "):
            cfg = config.Config(exclude=[entry])
            self.assertIsNone(cfg.match_override("/Users/alice/code/notes"), repr(entry))
            self.assertIsNone(cfg.match_override("C:\\Users\\alice\\code\\notes"), repr(entry))

    def test_from_dict_drops_empty_entries_and_keeps_the_rest(self):
        cfg = config.from_dict({"exclude": ["", "  ", "/Users/alice/scratch"]})
        self.assertEqual(cfg.exclude, ["/Users/alice/scratch"])
        self.assertEqual(cfg.match_override("/Users/alice/scratch/x"), ("exclude", None))
        self.assertIsNone(cfg.match_override("/Users/alice/code"))

    def test_config_with_only_empty_exclude_still_loads(self):
        cfg = config.from_dict({"exclude": [""]})
        self.assertEqual(cfg.exclude, [])

    def test_toml_file_with_empty_exclude_loads(self):
        directory = tempfile.mkdtemp(prefix="kanjo-cfg-")
        try:
            path = os.path.join(directory, "attribution.toml")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write('exclude = ["", "/Users/alice/scratch"]\n')
            cfg = config.load(path)
            self.assertEqual(cfg.exclude, ["/Users/alice/scratch"])
        finally:
            shutil.rmtree(directory, ignore_errors=True)


if __name__ == "__main__":
    unittest.main()
