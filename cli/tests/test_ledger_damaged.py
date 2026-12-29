"""A damaged ledger.json must not cost the sessions whose logs are already gone."""

import contextlib
import io
import json
import os
import shutil
import tempfile
import unittest
from unittest import mock

from kanjo.ledger import LEDGER_VERSION, Ledger, entry_key
from kanjo.sources.base import Message, Session


class DamagedLedgerTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-damaged-")
        self.env = mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.tmp})
        self.env.start()
        self.path = os.path.join(self.tmp, "ledger.json")
        ledger = Ledger()
        for name in ("a", "b", "c"):
            self.note(ledger, name)
        self.save(ledger)

    def tearDown(self):
        self.env.stop()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def note(self, ledger, name):
        # The log file does not exist, so the ledger holds the only copy.
        log = os.path.join(self.tmp, "gone", name + ".jsonl")
        ledger.note_file(Session(id=name, agent="claude", file=log, started=1.0, ended=2.0, title="\u9879\u76ee " + name,
                                 messages=[Message(ts=1.0, model="m", input=7, output=1)]), [log])

    def save(self, ledger):
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            ledger.save()
        return err.getvalue()

    def kept(self):
        return [name for name in os.listdir(self.tmp) if ".unreadable-" in name]

    def names(self, ledger=None):
        return sorted(session.id for _key, session in (ledger or Ledger()).orphan_sessions())

    def damage(self, change):
        with open(self.path, "rb") as handle:
            raw = handle.read()
        with open(self.path, "wb") as handle:
            handle.write(change(raw))
        with open(self.path, "rb") as handle:
            return handle.read()

    def check_recovered(self, change):
        damaged = self.damage(change)
        ledger = Ledger()
        self.assertEqual(self.names(ledger), ["a", "b", "c"])
        self.note(ledger, "d")
        self.assertIn("could not read", self.save(ledger))
        self.assertEqual(self.names(), ["a", "b", "c", "d"])
        with open(self.path, encoding="utf-8") as handle:
            self.assertEqual(json.load(handle)["version"], LEDGER_VERSION)
        kept = self.kept()
        self.assertEqual(len(kept), 1)
        with open(os.path.join(self.tmp, kept[0]), "rb") as handle:
            self.assertEqual(handle.read(), damaged)
        # Repaired: the next save is an ordinary one.
        again = Ledger()
        self.note(again, "e")
        self.assertEqual(self.save(again), "")
        self.assertEqual(len(self.kept()), 1)

    def test_cut_off_file(self):
        self.check_recovered(lambda raw: raw[:len(raw) // 2])

    def test_replaced_by_garbage(self):
        self.check_recovered(lambda raw: b"oops")

    def test_empty_file(self):
        self.check_recovered(lambda raw: b"")

    def test_rows_before_the_damage_are_read_without_the_meta_file(self):
        self.damage(lambda raw: raw[:-30])
        os.unlink(os.path.join(self.tmp, "ledger.meta.json"))
        self.assertEqual(self.names(), ["a", "b"])

    def test_broken_text_keeps_every_row(self):
        self.damage(lambda raw: raw.replace("\u9879\u76ee a".encode("utf-8"), b"\xff\xfe a"))
        self.assertEqual(self.names(), ["a", "b", "c"])

    def test_another_versions_ledger_is_kept(self):
        with open(self.path, encoding="utf-8") as handle:
            data = json.load(handle)
        data["version"] = LEDGER_VERSION + 1
        self.damage(lambda raw: json.dumps(data).encode("utf-8"))
        ledger = Ledger()
        self.note(ledger, "d")
        self.save(ledger)
        with open(os.path.join(self.tmp, self.kept()[0]), encoding="utf-8") as handle:
            self.assertEqual(json.load(handle), data)

    @unittest.skipIf(os.name == "nt" or getattr(os, "geteuid", lambda: 1)() == 0, "needs file permissions")
    def test_file_that_cannot_be_opened_is_left_in_place(self):
        # Without the meta file the ledger itself has to be read.
        os.unlink(os.path.join(self.tmp, "ledger.meta.json"))
        os.chmod(self.path, 0)
        ledger = Ledger()
        self.note(ledger, "d")
        with mock.patch("kanjo.ledger._owner_only"):
            self.save(ledger)
        os.chmod(self.path, 0o600)
        self.assertEqual(self.kept(), [])
        self.assertEqual(self.names(), ["a", "b", "c", "d"])

    def test_damaged_journal_costs_only_the_damaged_row(self):
        for name in ("d", "e", "f"):
            ledger = Ledger()
            self.note(ledger, name)
            self.save(ledger)
        journal = os.path.join(self.tmp, "ledger.journal.jsonl")
        with open(journal, "rb") as handle:
            lines = handle.read().splitlines(True)
        self.assertEqual(len(lines), 3)
        lines[0] = lines[0].replace("\u9879".encode("utf-8"), b"\xff")  # still a row
        lines[1] = b"\xff\xfe" + lines[1][20:]
        with open(journal, "wb") as handle:
            handle.writelines(lines)
        self.assertEqual(self.names(), ["a", "b", "c", "d", "f"])
        os.unlink(os.path.join(self.tmp, "ledger.meta.json"))
        self.assertEqual(self.names(), ["a", "b", "c", "d", "f"])
        ledger = Ledger()
        ledger._ensure_loaded()
        ledger.dirty = True  # no single changed row: writes ledger.json anew
        self.assertIn("could not read", self.save(ledger))
        self.assertEqual(self.names(), ["a", "b", "c", "d", "f"])
        self.assertFalse(os.path.exists(journal))
        with open(os.path.join(self.tmp, self.kept()[0]), "rb") as handle:
            self.assertEqual(handle.read(), b"".join(lines))

    def test_forgotten_sessions_do_not_come_back(self):
        ledger = Ledger()
        key = entry_key("claude", "a", None)
        del ledger.entries[key]
        ledger.dirty = True
        ledger.dirty_keys.add(key)
        self.save(ledger)
        self.damage(lambda raw: b"oops")
        self.assertEqual(self.names(), ["b", "c"])


if __name__ == "__main__":
    unittest.main()
