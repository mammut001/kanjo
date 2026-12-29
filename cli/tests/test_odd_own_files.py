"""Kanjo's own files with values of the wrong type are rebuilt; they never stop a command."""
import json
import os
import shutil
import tempfile
import unittest

from kanjo.cache import SessionCache
from kanjo.export import build_export, load_fast_export, save_fast_export
from kanjo.ledger import Ledger

from tests.support import ALICE, FIXTURE_DIRS, standard_fs


class OddOwnFilesTest(unittest.TestCase):
    def setUp(self):
        self.fs = standard_fs()
        self.tmp = tempfile.mkdtemp(prefix="kanjo-own-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.addCleanup(self.fs.cleanup)
        old = {name: os.environ.get(name) for name in ("KANJO_DATA_DIR", "KANJO_CACHE_DIR")}
        self.addCleanup(self._restore, old)
        os.environ.update(KANJO_DATA_DIR=self.tmp, KANJO_CACHE_DIR=self.tmp)

    @staticmethod
    def _restore(old):
        for name, value in old.items():
            if value is None:
                os.environ.pop(name, None)
            else:
                os.environ[name] = value

    def _export(self):
        return build_export(dirs={"claude": FIXTURE_DIRS["claude"]}, fs_root=self.fs.root, home=ALICE,
                            cache=SessionCache(self.tmp))

    def _damage(self, name, change):
        path = os.path.join(self.tmp, name)
        with open(path, encoding="utf-8") as handle:
            data = json.load(handle)
        change(data)
        with open(path, "w", encoding="utf-8") as handle:
            json.dump(data, handle)

    def test_ledger_index(self):
        expected = self._export()["totals"]
        sessions = Ledger().summary()["sessions"]
        for name, value in (("known_keys", 1.5), ("known_keys", [True]), ("known_keys", [[1]]), ("summary", [1]),
                            ("summary", {"sessions": "x"}), ("source_paths", 3), ("orphans", True)):
            with self.subTest(name, value=value):
                Ledger()._save_meta()
                self._damage("ledger.meta.json", lambda meta: meta.update({name: value}))
                self.assertEqual(Ledger().summary()["sessions"], sessions)
                self.assertEqual(self._export()["totals"], expected)

    def test_parse_cache(self):
        expected = self._export()["totals"]
        name = os.path.basename(SessionCache(self.tmp).path)
        with open(os.path.join(self.tmp, name), encoding="utf-8") as handle:
            files = json.load(handle)["files"]
        self.assertTrue(files)
        for value in (True, [1], "x"):
            for damaged in (value, {key: value for key in files}, dict(files, x=value)):
                with self.subTest(damaged=damaged):
                    self._damage(name, lambda data: data.update(files=damaged))
                    self.assertEqual(self._export()["totals"], expected)

    def test_last_report(self):
        doc = self._export()
        save_fast_export("fp", doc)
        self.assertEqual(load_fast_export("fp")["totals"], doc["totals"])
        for name, value in (("projects", "x"), ("projects", [1]), ("totals", None), ("buckets", [])):
            with self.subTest(name, value=value):
                save_fast_export("fp", dict(doc, **{name: value}))
                self.assertIsNone(load_fast_export("fp"))


if __name__ == "__main__":
    unittest.main()
