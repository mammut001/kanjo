"""Reading an agent's database must not touch its folder: the app watches it and would refresh for ever."""

import os
import sqlite3
import subprocess
import sys
import tempfile
import time
import unittest

from kanjo.sources.base import open_sqlite_ro


def snapshot(folder):
    out = {}
    for name in sorted(os.listdir(folder)):
        st = os.stat(os.path.join(folder, name))
        out[name] = (st.st_ino, st.st_size, st.st_mtime_ns)
    return out


class SqliteNoTraceTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = tmp.name
        self.db = os.path.join(self.dir, "agent.db")

    def create(self, mode="wal"):
        conn = sqlite3.connect(self.db)
        conn.execute("PRAGMA journal_mode=%s" % mode)
        conn.execute("CREATE TABLE t(x)")
        conn.execute("INSERT INTO t VALUES (1)")
        conn.commit()
        return conn

    def age(self, seconds=60):
        then = time.time() - seconds
        for name in os.listdir(self.dir):
            os.utime(os.path.join(self.dir, name), (then, then))

    def rows(self):
        with open_sqlite_ro(self.db) as conn:
            return [x for (x,) in conn.execute("SELECT x FROM t ORDER BY x")]

    def assert_untouched(self):
        before = snapshot(self.dir)
        for _ in range(2):
            self.assertEqual(self.rows(), [1])
        self.assertEqual(snapshot(self.dir), before)

    def test_closed_wal_database(self):
        self.create().close()
        for suffix in ("-wal", "-shm"):  # Apple's SQLite keeps both after closing
            if os.path.exists(self.db + suffix):
                os.remove(self.db + suffix)
        self.age()
        self.assert_untouched()

    def test_empty_wal_left_behind(self):
        self.create().close()
        for suffix in ("-wal", "-shm"):
            open(self.db + suffix, "wb").close()
        self.age()
        self.assert_untouched()

    def test_rollback_journal_database(self):
        self.create("delete").close()
        self.age()
        self.assert_untouched()

    def test_rows_only_in_the_wal_are_read(self):
        conn = self.create()
        self.addCleanup(conn.close)
        self.assertGreater(os.path.getsize(self.db + "-wal"), 0)
        self.age()
        self.assertEqual(self.rows(), [1])

    def test_rows_left_in_the_wal_by_a_killed_program_are_read(self):
        code = ("import os, sqlite3, sys; c = sqlite3.connect(sys.argv[1]); c.execute('PRAGMA journal_mode=wal');"
                "c.execute('CREATE TABLE t(x)'); c.execute('INSERT INTO t VALUES (1)'); c.commit(); os._exit(0)")
        subprocess.run([sys.executable, "-c", code, self.db], check=True)
        self.age()
        self.assertEqual(self.rows(), [1])

    @unittest.skipIf(os.name == "nt", "making links needs a privilege on Windows")
    def test_rows_in_the_wal_are_read_through_a_link(self):
        from kanjo.cache import _signature
        conn = self.create()
        self.addCleanup(conn.close)
        real, self.db = self.db, os.path.join(self.dir, "link.db")
        os.symlink(real, self.db)
        self.age()
        self.assertEqual(self.rows(), [1])
        before = _signature(self.db)
        conn.execute("INSERT INTO t VALUES (2)")
        conn.commit()
        self.assertNotEqual(_signature(self.db), before)
        self.assertEqual(self.rows(), [1, 2])

    def test_a_database_in_use_shows_new_rows(self):
        conn = self.create()
        self.addCleanup(conn.close)
        conn.execute("PRAGMA wal_checkpoint(TRUNCATE)")
        self.assertEqual(self.rows(), [1])
        conn.execute("INSERT INTO t VALUES (2)")
        conn.commit()
        self.age()
        self.assertEqual(self.rows(), [1, 2])


if __name__ == "__main__":
    unittest.main()
