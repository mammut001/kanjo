"""Performance and quiet background refresh tests:
fingerprint hit, cache dirty checks, and disk cache partial re-measurement.
"""

from contextlib import closing
import io
import json
import os
import shutil
import sqlite3
import tempfile
import time
import unittest
from unittest import mock

from kanjo import cli, disk, disk_cache, export, ledger
from kanjo.cache import CACHE_VERSION
from tests.support import FIXTURE_DIRS, FIXTURES


class PerfQuietTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-perf-test-")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        self.logs_dir = os.path.join(self.tmp, "logs")
        os.makedirs(self.data_dir, exist_ok=True)
        os.makedirs(self.cache_dir, exist_ok=True)
        os.makedirs(self.logs_dir, exist_ok=True)

        # Copy claude fixture to a writable temp dir so we can touch files
        self.claude_src = os.path.join(self.logs_dir, "claude")
        shutil.copytree(FIXTURE_DIRS["claude"][0], self.claude_src)

        self.env = {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CLAUDE_DIR": self.claude_src,
            "KANJO_ANTIGRAVITY_DIR": FIXTURE_DIRS["antigravity"][0],
            "KANJO_CODEX_DIR": FIXTURE_DIRS["codex"][0],
            "KANJO_GROK_DIR": self.tmp,
            "KANJO_QWEN_DIR": self.tmp,
            "KANJO_COMMANDCODE_DIR": self.tmp,
            "KANJO_MINIMAX_DIR": self.tmp,
            "KANJO_OPENCODE_DIR": self.tmp,
            "KANJO_COPILOT_DIR": self.tmp,
            "KANJO_PI_DIR": self.tmp,
        }

    def tearDown(self):
        shutil.rmtree(self.tmp)

    def _run_cli(self, *args):
        out = io.StringIO()
        err = io.StringIO()
        with mock.patch.dict(os.environ, self.env), mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            code = cli.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_sqlite_fingerprint_includes_wal_for_existing_session(self):
        database = os.path.join(self.logs_dir, "sqlite.db")
        shutil.copyfile(os.path.join(FIXTURES, "minimax", "sqlite.db"), database)
        dirs = {"minimax": [self.logs_dir]}
        discovered = export.SOURCES["minimax"].discover(dirs["minimax"])
        self.assertTrue(discovered)
        self.assertTrue(all(path.startswith(database + "::") for path, _ in discovered))
        with closing(sqlite3.connect(database)) as conn:
            self.assertEqual(conn.execute("PRAGMA journal_mode=WAL").fetchone()[0], "wal")
            conn.execute("PRAGMA wal_autocheckpoint=0")
            before = export.source_fingerprint(dirs)
            main_stat = os.stat(database)
            conn.execute("UPDATE token_usage SET input_tokens = input_tokens + 1")
            conn.commit()
            self.assertEqual(os.stat(database).st_mtime_ns, main_stat.st_mtime_ns)
            self.assertEqual(export.SOURCES["minimax"].discover(dirs["minimax"]), discovered)
            after = export.source_fingerprint(dirs)
            self.assertNotEqual(after, before)
            self.assertEqual(export.source_fingerprint(dirs), after)

    def test_fingerprint_hit_returns_identical_output(self):
        code1, out1, _ = self._run_cli("export")
        self.assertEqual(code1, 0)
        fast_cache = os.path.join(self.cache_dir, "export-last.json")
        self.assertTrue(os.path.isfile(fast_cache))

        code2, out2, _ = self._run_cli("export")
        self.assertEqual(code2, 0)
        self.assertEqual(out1, out2)

        # Fast path with mobile and compact flags
        code_m1, out_m1, _ = self._run_cli("export", "--mobile")
        code_m2, out_m2, _ = self._run_cli("export", "--mobile")
        self.assertEqual(code_m1, 0)
        self.assertEqual(code_m2, 0)
        self.assertEqual(out_m1, out_m2)

    def test_an_export_that_could_not_read_a_log_is_reused_only_until_the_log_opens(self):
        from kanjo import winsupport
        from kanjo.sources import claude
        from kanjo.sources.base import ParseError
        for name, folder in self.env.items():
            if folder == self.tmp:  # Kanjo's own files lie below it and would count as changed logs
                self.env[name] = os.path.join(self.logs_dir, "none")
        complete = json.loads(self._run_cli("export", "--no-cache")[1])
        shutil.rmtree(self.data_dir)
        parse, held, parsed = claude.parse_file, [], []

        def parse_or_fail(path, *args, **kwargs):
            if not held:
                held.append(path)
            parsed.append(path)
            if path == held[0] and not opened:
                raise ParseError("[Errno 13] Permission denied: %r" % path)
            return parse(path, *args, **kwargs)

        for kind in ((), ("--public-summary",), ("--family-report",)):
            opened = False
            del held[:]
            shutil.rmtree(self.cache_dir)
            with self.subTest(kind=kind), mock.patch.object(claude, "parse_file", parse_or_fail):
                partial = self._run_cli("export", *kind)[1]
                self.assertTrue(held)
                del parsed[:]
                with mock.patch.object(winsupport, "readable", lambda path: path != held[0]):
                    self.assertEqual(self._run_cli("export", *kind)[1], partial)
                self.assertEqual(parsed, [])
                opened = True
                again = json.loads(self._run_cli("export", *kind)[1])
                self.assertEqual(parsed, held)  # that one, and no other
                if not kind:
                    self.assertEqual(again["totals"]["cost"], complete["totals"]["cost"])
                    self.assertEqual(again["buckets"]["parse_failed"], complete["buckets"]["parse_failed"])

    def test_touching_one_fixture_file_forces_reparse(self):
        code1, out1, _ = self._run_cli("export")
        self.assertEqual(code1, 0)
        fast_cache = os.path.join(self.cache_dir, "export-last.json")
        with open(fast_cache, encoding="utf-8") as f:
            fp1 = json.load(f)["fingerprint"]

        # Find a log file in claude_src and touch it
        target_file = None
        for root, _, files in os.walk(self.claude_src):
            for file in files:
                if file.endswith(".jsonl"):
                    target_file = os.path.join(root, file)
                    break
            if target_file:
                break
        self.assertIsNotNone(target_file)

        # Touch the file (update mtime)
        new_mtime = time.time() + 10
        os.utime(target_file, (new_mtime, new_mtime))

        code2, out2, _ = self._run_cli("export")
        self.assertEqual(code2, 0)
        with open(fast_cache, encoding="utf-8") as f:
            fp2 = json.load(f)["fingerprint"]

        self.assertNotEqual(fp1, fp2)

    def test_no_cache_ledger_write_when_nothing_changed(self):
        # Initial run populates cache and ledger
        code1, _, _ = self._run_cli("export")
        self.assertEqual(code1, 0)

        ledger_file = os.path.join(self.data_dir, "ledger.json")
        parse_cache = os.path.join(self.cache_dir, "parse-cache-v%d.json" % CACHE_VERSION)
        self.assertTrue(os.path.isfile(ledger_file))
        self.assertTrue(os.path.isfile(parse_cache))

        ledger_mtime_before = os.path.getmtime(ledger_file)
        cache_mtime_before = os.path.getmtime(parse_cache)

        time.sleep(0.05)

        # Second run with --no-cache bypasses export fast path, runs full scan,
        # but because nothing changed in logs, ledger and parse cache must not be re-saved.
        # Wait, if --no-cache is passed, cache is None. Let's test full scan with cache!
        # We test full scan without fast-path by calling export.scan:
        from kanjo.cache import SessionCache
        from kanjo.ledger import Ledger
        sc = SessionCache(self.cache_dir)
        led = Ledger(self.data_dir)
        with mock.patch.dict(os.environ, self.env):
            export.scan(cache=sc, ledger=led)

        self.assertEqual(os.path.getmtime(ledger_file), ledger_mtime_before)
        self.assertEqual(os.path.getmtime(parse_cache), cache_mtime_before)

    def test_disk_cache_survives_unrelated_mtime_change(self):
        # Create two distinct target directories for disk report
        dir_a = os.path.join(self.tmp, "tool_a")
        dir_b = os.path.join(self.tmp, "tool_b")
        os.makedirs(dir_a, exist_ok=True)
        os.makedirs(dir_b, exist_ok=True)
        with open(os.path.join(dir_a, "file.txt"), "w") as f:
            f.write("hello from a\n")
        with open(os.path.join(dir_b, "file.txt"), "w") as f:
            f.write("hello from b\n")

        roots = {
            "claude_projects": [dir_a],
            "scratch": dir_b,
        }

        with mock.patch.dict(os.environ, self.env):
            r1 = disk.report(roots=roots, max_age=3600)
            self.assertFalse(r1.get("cached", False))

            # Hit cache
            r2 = disk.report(roots=roots, max_age=3600)
            self.assertTrue(r2.get("cached", False))

            # Now touch dir_b only (dir_a is unchanged)
            future_time = time.time() + 100
            os.utime(dir_b, (future_time, future_time))

            # Mock measure to ensure dir_a is not re-measured
            original_measure = disk.measure
            measured_paths = []
            def track_measure(path, *margs, **mkwargs):
                measured_paths.append(path)
                return original_measure(path, *margs, **mkwargs)

            with mock.patch("kanjo.disk.measure", side_effect=track_measure):
                r3 = disk.report(roots=roots, max_age=3600)

            # dir_a should NOT have been re-measured!
            self.assertNotIn(dir_a, measured_paths)
            # dir_b should have been re-measured!
            self.assertIn(dir_b, measured_paths)

    def test_paths_command(self):
        code, out, _ = self._run_cli("paths", "--json")
        self.assertEqual(code, 0)
        data = json.loads(out)
        self.assertIn("claude", data)
        self.assertTrue(any(self.claude_src in p for p in data["claude"]))

    def _touch_claude_log(self):
        for root, _, files in os.walk(self.claude_src):
            for file in files:
                if file.endswith(".jsonl"):
                    path = os.path.join(root, file)
                    new_mtime = time.time() + 10
                    os.utime(path, (new_mtime, new_mtime))
                    return path
        self.fail("no claude jsonl fixture found")

    def test_reuse_within_reuses_fresh_cache_with_different_fingerprint(self):
        code1, out1, _ = self._run_cli("export")
        self.assertEqual(code1, 0)
        fast_cache = os.path.join(self.cache_dir, "export-last.json")
        with open(fast_cache, encoding="utf-8") as f:
            fp1 = json.load(f)["fingerprint"]

        self._touch_claude_log()

        # With --reuse-within 300, fresh cache is reused without rebuilding even though fingerprint changed.
        with mock.patch("kanjo.cli.build_export", side_effect=AssertionError("should not rebuild")):
            code2, out2, _ = self._run_cli("export", "--reuse-within", "300")
        self.assertEqual(code2, 0)
        self.assertEqual(out1, out2)

        # Without the flag, the fingerprint rule is unchanged (changed file forces rebuild).
        code3, _, _ = self._run_cli("export")
        self.assertEqual(code3, 0)
        with open(fast_cache, encoding="utf-8") as f:
            fp3 = json.load(f)["fingerprint"]
        self.assertNotEqual(fp1, fp3)

    def test_reuse_within_rebuilds_stale_or_future_cache(self):
        code1, _, _ = self._run_cli("export")
        self.assertEqual(code1, 0)
        fast_cache = os.path.join(self.cache_dir, "export-last.json")
        with open(fast_cache, encoding="utf-8") as f:
            payload = json.load(f)

        # Stale cache with different fingerprint -> rebuilt.
        payload["fingerprint"] = "stale-different-fp"
        payload["scanned_at"] = time.time() - 400
        with open(fast_cache, "w", encoding="utf-8") as f:
            json.dump(payload, f)

        code2, _, _ = self._run_cli("export", "--reuse-within", "300")
        self.assertEqual(code2, 0)
        with open(fast_cache, encoding="utf-8") as f:
            rebuilt = json.load(f)
        self.assertNotEqual(rebuilt["fingerprint"], "stale-different-fp")

        # Future scanned_at with different fingerprint -> not reused, rebuilt.
        rebuilt["fingerprint"] = "future-different-fp"
        rebuilt["scanned_at"] = time.time() + 120
        with open(fast_cache, "w", encoding="utf-8") as f:
            json.dump(rebuilt, f)

        code3, _, _ = self._run_cli("export", "--reuse-within", "300")
        self.assertEqual(code3, 0)
        with open(fast_cache, encoding="utf-8") as f:
            after_future = json.load(f)
        self.assertNotEqual(after_future["fingerprint"], "future-different-fp")

    def test_reuse_within_mobile_output_matches_mobile_document(self):
        code1, out1, _ = self._run_cli("export")
        self.assertEqual(code1, 0)
        doc = json.loads(out1)

        self._touch_claude_log()

        with mock.patch("kanjo.cli.build_export", side_effect=AssertionError("should not rebuild")):
            code2, out2, _ = self._run_cli("export", "--mobile", "--reuse-within", "300")
        self.assertEqual(code2, 0)
        self.assertEqual(json.loads(out2), export.mobile_document(doc))

    def test_reuse_within_rejects_negative_or_non_int(self):
        for bad in ("-1", "1.5", "abc"):
            with self.assertRaises(SystemExit) as ctx:
                self._run_cli("export", "--reuse-within", bad)
            self.assertEqual(ctx.exception.code, 2)
