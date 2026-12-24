"""quota_windows: fetched entries, their source label, and manual config."""

import contextlib
import io
import json
import os
import shutil
import tempfile
import unittest
from datetime import datetime, timezone
from unittest import mock

from kanjo import cli, config, quota, quota_fetch
from kanjo.config import ConfigError
from kanjo.export import build_export

from tests.support import ALICE, FIXTURE_DIRS, check_quota_windows, has_tz_database, standard_fs

NOW = datetime(2026, 10, 24, 12, 0, tzinfo=timezone.utc).timestamp()
HOUR = 3600
DAY = 86400


def ts(text):
    return datetime.strptime(text, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc).timestamp()


def fetched(source="live", **overrides):
    """One provider entry as :mod:`kanjo.quota_fetch` hands it to :mod:`kanjo.quota`."""
    entry = {"weekly_resets_at": "2026-10-27T14:00:00Z", "weekly_window_hours": 168,
             "weekly_used_percent": 57.0, "five_hour_resets_at": "2026-10-24T16:30:00Z",
             "five_hour_window_hours": 5, "five_hour_used_percent": 13.0, "_source": source}
    entry.update(overrides)
    return entry


def windows(entries=None, manual=None, now=NOW, **kwargs):
    with mock.patch.object(quota_fetch, "fetch_all_quotas", return_value=entries or {}):
        return quota.quota_windows(manual, now=now, **kwargs)


class QuotaTest(unittest.TestCase):
    def test_fetched_entry_keeps_its_fields(self):
        qw = windows({"claude": fetched()})
        self.assertEqual(qw, {
            "claude": {"weekly_resets_at": "2026-10-27T14:00:00Z", "weekly_window_hours": 168,
                       "weekly_used_percent": 57.0,
                       "five_hour_resets_at": "2026-10-24T16:30:00Z", "five_hour_window_hours": 5,
                       "five_hour_used_percent": 13.0, "source": "live"},
        })
        check_quota_windows(self, qw)

    def test_cached_entry_is_labelled_cache(self):
        qw = windows({"codex": fetched("cache")})
        self.assertEqual(qw["codex"]["source"], "cache")
        check_quota_windows(self, qw)

    def test_no_entries_yields_no_windows(self):
        self.assertEqual(windows({}), {})

    def test_past_resets_roll_forward(self):
        # fetched 3 days ago: weekly reset passed once, 5-hour reset long gone
        qw = windows({"claude": fetched(weekly_resets_at="2026-10-22T14:00:00Z",
                                        five_hour_resets_at="2026-10-21T16:30:00Z")})
        self.assertEqual(qw["claude"]["weekly_resets_at"], "2026-10-29T14:00:00Z")
        self.assertIsNone(qw["claude"]["weekly_used_percent"])
        self.assertIsNone(qw["claude"]["five_hour_resets_at"])
        self.assertEqual(qw["claude"]["five_hour_window_hours"], 5)  # ended, not absent
        self.assertIsNone(qw["claude"]["five_hour_used_percent"])

    @unittest.skipUnless(has_tz_database("America/New_York", "Europe/Paris"),
                         "needs the IANA tz database (tzdata on Windows)")
    def test_manual_weekly_reset_and_dst(self):
        # Saturday Oct 24, 2026 at 12:00 UTC
        # Config weekly_reset = "tue 05:00" in report timezone America/New_York (EDT, UTC-4)
        # Saturday Oct 24 12:00 UTC is 08:00 EDT.
        # Next Tuesday is Oct 27 at 05:00 EDT = 09:00 UTC (2026-10-27T09:00:00Z).
        cfg = config.from_dict({"quota_windows": {"grok": {"weekly_reset": "tue 05:00"}}})
        qw = windows(manual=cfg.quota_windows, timezone_name="America/New_York")
        self.assertEqual(qw["grok"], {
            "weekly_resets_at": "2026-10-27T09:00:00Z",
            "weekly_window_hours": 168,
            "weekly_used_percent": None,
            "five_hour_resets_at": None,
            "five_hour_window_hours": None,
            "five_hour_used_percent": None,
            "source": "manual",
        })

        # Manual beats a fetched window
        qw_both = windows({"grok": fetched()}, manual=cfg.quota_windows, timezone_name="America/New_York")
        self.assertEqual(qw_both["grok"]["source"], "manual")

        # DST transition test:
        # America/New_York falls back on Sunday Nov 1, 2026 (EDT UTC-4 -> EST UTC-5).
        # Suppose now is Saturday Oct 31, 2026 12:00 UTC (08:00 EDT).
        # Target weekly reset is "tue 05:00" which falls on Tuesday Nov 3, 2026 (AFTER the fallback, in EST).
        # 05:00 EST = 10:00 UTC (2026-11-03T10:00:00Z).
        now_pre_dst = datetime(2026, 10, 31, 12, 0, tzinfo=timezone.utc).timestamp()
        qw_dst = windows(manual=cfg.quota_windows, now=now_pre_dst, timezone_name="America/New_York")
        self.assertEqual(qw_dst["grok"]["weekly_resets_at"], "2026-11-03T10:00:00Z")
        from zoneinfo import ZoneInfo
        dt_local = datetime.fromisoformat(qw_dst["grok"]["weekly_resets_at"].replace("Z", "+00:00")).astimezone(ZoneInfo("America/New_York"))
        self.assertEqual((dt_local.hour, dt_local.minute), (5, 0))

        # Europe/Paris falls back on Sunday Oct 25, 2026 (CEST UTC+2 -> CET UTC+1).
        # Tuesday Oct 27 at 05:00 CET = 04:00 UTC.
        qw_paris = windows(manual=cfg.quota_windows, timezone_name="Europe/Paris")
        self.assertEqual(qw_paris["grok"]["weekly_resets_at"], "2026-10-27T04:00:00Z")
        dt_paris = datetime.fromisoformat(qw_paris["grok"]["weekly_resets_at"].replace("Z", "+00:00")).astimezone(ZoneInfo("Europe/Paris"))
        self.assertEqual((dt_paris.hour, dt_paris.minute), (5, 0))

    def test_manual_overrides_fetched(self):
        cfg = config.from_dict(config.parse_toml_subset(
            '[quota_windows.claude]\n'
            'weekly_resets_at = "2026-10-27T10:00:00Z"\n'
            'weekly_window_hours = 168\n'))
        qw = windows({"claude": fetched(), "codex": fetched("cache")}, manual=cfg.quota_windows)
        self.assertEqual(qw["claude"], {"weekly_resets_at": "2026-10-27T10:00:00Z", "weekly_window_hours": 168,
                                       "weekly_used_percent": None, "five_hour_resets_at": None,
                                       "five_hour_window_hours": None, "five_hour_used_percent": None,
                                       "source": "manual"})
        self.assertEqual(qw["codex"]["source"], "cache")
        # manual works without any fetched window, and an old anchor rolls forward to the next reset
        cfg = config.from_dict({"quota_windows": {"codex": {"weekly_resets_at": "2026-09-01T08:00:00+02:00"}}})
        qw = windows(manual=cfg.quota_windows)
        self.assertEqual(qw, {"codex": {"weekly_resets_at": "2026-10-27T06:00:00Z", "weekly_window_hours": 168,
                                        "weekly_used_percent": None, "five_hour_resets_at": None,
                                        "five_hour_window_hours": None, "five_hour_used_percent": None,
                                        "source": "manual"}})

    def test_manual_out_of_range_timestamps_are_rejected_and_skipped(self):
        bad = 1793534400000
        for field in ("weekly_resets_at", "five_hour_resets_at"):
            spec = {"weekly_resets_at": NOW + DAY, field: bad}
            with self.subTest(field=field):
                with self.assertRaisesRegex(ConfigError, field):
                    config.from_dict({"quota_windows": {"claude": spec}})
                out = windows(manual={"claude": spec, "codex": {"weekly_resets_at": NOW + DAY}},
                              no_network=True)
                self.assertNotIn("claude", out)
                self.assertIn("codex", out)

    def test_manual_config_parsing(self):
        text = ('dominant_threshold = 0.7\n'
                '[quota_windows.claude]\n'
                'weekly_resets_at = 2026-10-27T10:00:00Z   # bare TOML datetime\n'
                'weekly_window_hours = 168\n'
                'five_hour_resets_at = "2026-10-24T13:30:00Z"\n'
                '[quota_windows.codex]\n'
                'weekly_resets_at = "2026-10-31T04:53:24Z"\n'
                'exclude = ["/Users/alice/scratch"]\n')
        cfg = config.from_dict(config._parse_text(text, "attribution.toml"))
        self.assertEqual(cfg.dominant_threshold, 0.7)
        self.assertEqual(cfg.exclude, ["/Users/alice/scratch"])
        self.assertEqual(cfg.quota_windows["claude"]["weekly_resets_at"], ts("2026-10-27T10:00:00Z"))
        self.assertEqual(cfg.quota_windows["claude"]["five_hour_resets_at"], ts("2026-10-24T13:30:00Z"))
        self.assertEqual(cfg.quota_windows["codex"]["weekly_window_hours"], 168)
        # the built-in subset parser (Python < 3.11) agrees
        self.assertEqual(config.from_dict(config.parse_toml_subset(text)).quota_windows, cfg.quota_windows)
        for bad in ({"claude": {"weekly_window_hours": 168}},
                    {"claude": {"weekly_resets_at": "next tuesday"}},
                    {"claude": {"weekly_resets_at": "2026-10-27T10:00:00Z", "weekly_window_hours": 0}},
                    {"claude": "2026-10-27T10:00:00Z"},
                    {"claude": {"weekly_reset": "someday 05:00"}},
                    {"claude": {"weekly_reset": "tue 25:00"}},
                    {"claude": {"weekly_reset": "tue 5:60"}},
                    {"claude": {"weekly_reset": 123}},
                    {"unknown_agent": {"weekly_reset": "tue 05:00"}}):
            with self.assertRaises(ConfigError):
                config.from_dict({"quota_windows": bad})

        # weekly_reset parsed correctly in toml
        text_wr = ('[quota_windows.grok]\n'
                   'weekly_reset = "tue 05:00"\n')
        cfg_wr = config.from_dict(config.parse_toml_subset(text_wr))
        self.assertEqual(cfg_wr.quota_windows["grok"]["weekly_reset"], "tue 05:00")

    def test_export_carries_fetched_windows(self):
        fs = standard_fs()
        try:
            now = datetime.fromtimestamp(NOW, timezone.utc)
            with mock.patch.object(quota_fetch, "fetch_all_quotas",
                                   return_value={"codex": fetched("cache")}):
                doc = build_export(dirs=FIXTURE_DIRS, fs_root=fs.root, home=ALICE, now=now)
            self.assertEqual(set(doc["quota_windows"]), {"codex"})
            self.assertEqual(doc["quota_windows"]["codex"]["source"], "cache")
            check_quota_windows(self, doc["quota_windows"])
        finally:
            fs.cleanup()

    def test_cli_export_reads_manual_config(self):
        cache = tempfile.mkdtemp()
        try:
            path = os.path.join(cache, "attribution.json")
            with open(path, "w") as h:
                json.dump({"quota_windows": {"claude": {"weekly_resets_at": "2099-01-05T10:00:00Z"}}}, h)
            env = {"KANJO_CLAUDE_DIR": FIXTURE_DIRS["claude"][0],
                   "KANJO_ANTIGRAVITY_DIR": FIXTURE_DIRS["antigravity"][0],
                   "KANJO_CODEX_DIR": FIXTURE_DIRS["codex"][0],
                   "KANJO_CACHE_DIR": cache}
            out = io.StringIO()
            with mock.patch.object(quota_fetch, "fetch_all_quotas", return_value={}), \
                    mock.patch.dict(os.environ, env), contextlib.redirect_stdout(out), \
                    contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(cli.main(["export", "--config", path, "--no-cache"]), 0)
            self.assertEqual(json.loads(out.getvalue())["quota_windows"], {
                "claude": {"weekly_resets_at": "2099-01-05T10:00:00Z", "weekly_window_hours": 168,
                           "weekly_used_percent": None, "five_hour_resets_at": None,
                           "five_hour_window_hours": None, "five_hour_used_percent": None,
                           "source": "manual"}})
        finally:
            shutil.rmtree(cache)


class RealDataIsolationTest(unittest.TestCase):
    def _under_home(self, path):
        home = os.path.abspath(os.path.expanduser("~"))
        absolute = os.path.abspath(os.path.expanduser(path))
        return absolute == home or absolute.startswith(home + os.sep)

    def test_harness_keeps_kanjo_dirs_off_home(self):
        for var in (
            "KANJO_DATA_DIR", "KANJO_CACHE_DIR", "KANJO_CONFIG_DIR",
            "KANJO_SCRATCH_DIR", "KANJO_CLAUDE_APP_CACHE", "KANJO_TRASH_DIR",
            "KANJO_CLAUDE_CONFIG", "KANJO_CODEX_AUTH", "KANJO_GROK_AUTH",
        ):
            val = os.environ.get(var, "")
            self.assertTrue(val, var)
            self.assertFalse(self._under_home(val), "%s=%s" % (var, val))

    def test_source_fingerprint_does_not_stat_home(self):
        from kanjo.export import source_fingerprint

        data = tempfile.mkdtemp(prefix="kanjo-fp-iso-")
        self.addCleanup(shutil.rmtree, data, True)
        env = {
            "KANJO_DATA_DIR": os.path.join(data, "data"),
            "KANJO_CACHE_DIR": os.path.join(data, "cache"),
            "KANJO_CONFIG_DIR": os.path.join(data, "config"),
            "KANJO_NO_NETWORK": "1",
        }
        for name in ("data", "cache", "config"):
            os.makedirs(os.path.join(data, name))
        home = os.path.abspath(os.path.expanduser("~"))
        touched = []
        real_stat = os.stat
        real_scandir = os.scandir

        def tracking_stat(path, *args, **kwargs):
            touched.append(os.path.abspath(os.fspath(path)))
            return real_stat(path, *args, **kwargs)

        def tracking_scandir(path, *args, **kwargs):
            touched.append(os.path.abspath(os.fspath(path)))
            return real_scandir(path, *args, **kwargs)

        def forbid_subprocess(*args, **kwargs):
            argv = args[0] if args else kwargs.get("args") or []
            text = " ".join(str(part) for part in argv)
            if "security" in text or "defaults" in text:
                raise AssertionError(text)
            raise AssertionError("unexpected subprocess: " + text)

        with mock.patch.dict(os.environ, env, clear=True), \
                mock.patch("os.stat", tracking_stat), \
                mock.patch("os.scandir", tracking_scandir), \
                mock.patch("subprocess.run", forbid_subprocess):
            source_fingerprint(dirs={"antigravity": []})
        for path in touched:
            if path == os.path.join(os.path.dirname(os.path.dirname(__file__)), "pricing_overrides.json"):
                continue  # Packaged pricing data may live in a checkout under the home directory.
            self.assertFalse(path == home or path.startswith(home + os.sep), path)

    def test_source_fingerprint_tracks_quota_cache(self):
        from kanjo.export import source_fingerprint

        data = tempfile.mkdtemp(prefix="kanjo-fp-quota-")
        self.addCleanup(shutil.rmtree, data, True)
        env = {
            "KANJO_DATA_DIR": os.path.join(data, "data"),
            "KANJO_CACHE_DIR": os.path.join(data, "cache"),
            "KANJO_CONFIG_DIR": os.path.join(data, "config"),
            "KANJO_NO_NETWORK": "1",
        }
        for name in ("data", "cache", "config"):
            os.makedirs(os.path.join(data, name))
        with mock.patch.dict(os.environ, env, clear=True):
            before = source_fingerprint(dirs={"antigravity": []})
            quota_fetch.save_quota_cache({
                "version": 1,
                "fetched_at": 1.0,
                "providers": {"codex": {"plan": "plus"}},
            })
            after = source_fingerprint(dirs={"antigravity": []})
        self.assertNotEqual(before, after)

    def test_source_fingerprint_tracks_the_system_timezone(self):
        from kanjo import export

        data = tempfile.mkdtemp(prefix="kanjo-fp-tz-")
        self.addCleanup(shutil.rmtree, data, True)
        env = {
            "KANJO_DATA_DIR": os.path.join(data, "data"),
            "KANJO_CACHE_DIR": os.path.join(data, "cache"),
            "KANJO_CONFIG_DIR": os.path.join(data, "config"),
            "KANJO_NO_NETWORK": "1",
        }
        for name in ("data", "cache", "config"):
            os.makedirs(os.path.join(data, name))
        with mock.patch.dict(os.environ, env, clear=True):
            seen = []
            for zone in ("Asia/Shanghai", "America/New_York", "Asia/Shanghai"):
                with mock.patch.object(export, "local_timezone_name", return_value=zone):
                    seen.append(export.source_fingerprint(dirs={"antigravity": []}))
        self.assertNotEqual(seen[0], seen[1])
        self.assertEqual(seen[0], seen[2])

    def test_quota_windows_preserves_weekly_count_fields_and_clears_expired(self):
        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        with mock.patch("kanjo.quota_fetch.fetch_all_quotas", return_value={
            "copilot": {
                "weekly_resets_at": "2026-12-31T23:59:59Z",
                "weekly_window_hours": 720,
                "weekly_used_percent": 100.0,
                "weekly_used": 20000.0,
                "weekly_limit": 20000.0,
                "weekly_unit": "credits",
                "five_hour_resets_at": None,
                "five_hour_window_hours": None,
                "five_hour_used_percent": None,
                "_source": "live",
            },
            "claude": {
                "weekly_resets_at": "2026-12-10T00:00:00Z",  # already past -> cleared
                "weekly_window_hours": 168,
                "weekly_used_percent": 50.0,
                "weekly_used": 10.0,
                "weekly_limit": 20.0,
                "weekly_unit": "credits",
                "five_hour_resets_at": None,
                "five_hour_window_hours": None,
                "five_hour_used_percent": None,
                "_source": "cache",
            },
        }):
            qw = quota.quota_windows(now=now, no_network=True)
        self.assertEqual(qw["copilot"]["weekly_used"], 20000.0)
        self.assertEqual(qw["copilot"]["weekly_limit"], 20000.0)
        self.assertEqual(qw["copilot"]["weekly_unit"], "credits")
        self.assertIsNone(qw["claude"]["weekly_used_percent"])
        self.assertIsNone(qw["claude"]["weekly_used"])

    def test_quota_windows_preserves_fresh_zero_percent_unstarted_window(self):
        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        with mock.patch("kanjo.quota_fetch.fetch_all_quotas", return_value={
            "claude": {
                "weekly_resets_at": "2026-12-20T00:00:00Z",
                "weekly_window_hours": 168,
                "weekly_used_percent": 100.0,
                "five_hour_resets_at": None,
                "five_hour_window_hours": 5,
                "five_hour_used_percent": 0.0,
                "_source": "live",
            },
            "antigravity": {
                "weekly_resets_at": "2026-12-20T00:00:00Z",
                "weekly_window_hours": 168,
                "weekly_used_percent": 20.0,
                "five_hour_resets_at": None,
                "five_hour_window_hours": 5,
                "five_hour_used_percent": None,
                "extra_windows": [
                    {
                        "id": "3p-5h",
                        "title": "Claude/GPT 5-hour",
                        "used_percent": 0.0,
                        "resets_at": None,
                        "window_hours": 5,
                    }
                ],
                "_source": "live",
            },
        }):
            qw = quota.quota_windows(now=now, no_network=True)
        self.assertEqual(qw["claude"]["five_hour_used_percent"], 0.0)
        self.assertIsNone(qw["antigravity"]["five_hour_used_percent"])
        self.assertEqual(qw["antigravity"]["extra_windows"][0]["used_percent"], 0.0)


if __name__ == "__main__":
    unittest.main()
