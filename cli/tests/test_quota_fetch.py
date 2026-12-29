import gzip
import io
import json
import os
import shutil
import stat
import tempfile
import time
import unittest
from datetime import datetime, timezone
from unittest import mock

from kanjo import quota, quota_claude_cache, quota_fetch, subscriptions


# Never run the real Antigravity CLI from tests; tests that cover it patch it in.
_NO_AGY = mock.patch.object(quota_fetch, "_find_agy_executable", return_value=None)


def setUpModule():
    _NO_AGY.start()


def tearDownModule():
    _NO_AGY.stop()


class QuotaFetchTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-quota-fetch-")
        self.data_dir = os.path.join(self.tmp, "data")
        os.makedirs(self.data_dir, exist_ok=True)
        self.env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_NO_NETWORK": "1",  # Never hit network in tests by default
        })
        self.env.start()

    def tearDown(self):
        self.env.stop()
        shutil.rmtree(self.tmp)

    def test_antigravity_cli_fallback_reads_both_gemini_windows(self):
        now = datetime(2026, 1, 1, tzinfo=timezone.utc).timestamp()
        output = (
            "Gemini Models\tWeekly Limit Remaining\t75%\t2026-01-07T00:00:00Z\n"
            "Gemini Models\tFive Hour Limit Remaining\t40%\t2026-01-01T04:00:00Z\n"
            "Claude and GPT models\tWeekly Limit Remaining\t99%\t2026-01-07T02:00:00Z\n"
        )
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0", "KANJO_FAMILY_TOKEN": "test-token"}), \
                mock.patch.object(quota_fetch, "_fetch_antigravity_language_server_quota", return_value=None), \
                mock.patch.object(quota_fetch, "_find_agy_executable", return_value="/usr/local/bin/agy"), \
                mock.patch.object(quota_fetch.subprocess, "run", return_value=mock.Mock(stdout=output)) as run:
            result = quota_fetch.fetch_antigravity_quota(now)

        self.assertEqual(run.call_args.args[0], ["/usr/local/bin/agy", "-p", "/usage", "--output-format", "text"])
        self.assertNotIn("KANJO_FAMILY_TOKEN", run.call_args.kwargs["env"])
        self.assertEqual(result["weekly_used_percent"], 25.0)
        self.assertEqual(result["weekly_resets_at"], "2026-01-07T00:00:00Z")
        self.assertEqual(result["five_hour_used_percent"], 60.0)
        self.assertEqual(result["five_hour_resets_at"], "2026-01-01T04:00:00Z")
        self.assertNotIn("extra_windows", result)

    def test_antigravity_cli_respects_offline_and_language_server_priority(self):
        now = 1730000000.0
        result = {"weekly_used_percent": 20.0}
        with mock.patch.object(quota_fetch, "_fetch_antigravity_language_server_quota", return_value=result) as local, \
                mock.patch.object(quota_fetch, "_fetch_antigravity_cli_quota") as cli:
            self.assertIsNone(quota_fetch.fetch_antigravity_quota(now))
            local.assert_not_called()
            with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0"}):
                self.assertIs(quota_fetch.fetch_antigravity_quota(now), result)
            cli.assert_not_called()

    def test_antigravity_cli_usage_requires_weekly_and_ignores_expired_five_hour(self):
        now = datetime(2026, 1, 1, 5, tzinfo=timezone.utc).timestamp()
        five_hour = "Gemini Models\tFive Hour Limit Remaining\t40%\t2026-01-01T04:00:00Z\n"
        weekly = "Gemini Models\tWeekly Limit Remaining\t75%\t2026-01-07T00:00:00Z\n"
        self.assertIsNone(quota_fetch._parse_antigravity_cli_usage(five_hour, now))
        self.assertIsNone(quota_fetch._parse_antigravity_cli_usage(weekly.replace("75%", "101%"), now))
        result = quota_fetch._parse_antigravity_cli_usage(weekly + five_hour, now)
        self.assertEqual(result["weekly_used_percent"], 25.0)
        self.assertIsNone(result["five_hour_used_percent"])
        self.assertIsNone(result["five_hour_resets_at"])

    def test_parse_antigravity_summary(self):
        now = 1730000000.0
        data = {
            "groups": [
                {
                    "displayName": "Gemini Models",
                    "buckets": [
                        {
                            "window": "weekly",
                            "remainingFraction": 0.199,
                            "resetTime": now + 50000,
                            "windowMinutes": 10080,
                        },
                        {
                            "window": "5h",
                            "remainingFraction": 0.75,
                            "resetTime": now + 3600,
                            "windowMinutes": 300,
                        },
                    ],
                },
                {
                    "displayName": "Claude and GPT Models",
                    "buckets": [
                        {
                            "bucketId": "3p-weekly",
                            "displayName": "Weekly Limit Remaining",
                            "remainingFraction": 0.90,
                            "resetTime": now + 50000,
                            "windowMinutes": 10080,
                        },
                        {
                            "bucketId": "3p-5h",
                            "displayName": "Five Hour Limit Remaining",
                            "remainingFraction": 0.50,
                            "resetTime": now + 1800,
                            "windowMinutes": 300,
                        },
                    ],
                },
            ]
        }
        res = quota_fetch.parse_antigravity_summary(data, now=now, plan_name="Google AI Pro")
        self.assertIsNotNone(res)
        self.assertEqual(res["source"], "live")
        self.assertEqual(res["plan"], "Google AI Pro")
        self.assertEqual(res["weekly_used_percent"], 80.1)
        self.assertEqual(res["five_hour_used_percent"], 25.0)
        self.assertEqual(res["weekly_window_hours"], 168)
        self.assertEqual(res["five_hour_window_hours"], 5)
        self.assertEqual(len(res["extra_windows"]), 2)
        # Claude/GPT (3p) buckets get a cadence-derived title, not the raw
        # "... Limit Remaining" displayName.
        self.assertEqual(res["extra_windows"][0]["id"], "3p-weekly")
        self.assertEqual(res["extra_windows"][0]["title"], "Claude/GPT weekly")
        self.assertEqual(res["extra_windows"][0]["used_percent"], 10.0)
        self.assertEqual(res["extra_windows"][1]["id"], "3p-5h")
        self.assertEqual(res["extra_windows"][1]["title"], "Claude/GPT 5-hour")
        self.assertEqual(res["extra_windows"][1]["used_percent"], 50.0)

    def test_parse_antigravity_summary_3p_fallback_title(self):
        now = 1730000000.0
        data = {
            "groups": [
                {
                    "displayName": "Claude and GPT Models",
                    "buckets": [
                        {
                            "bucketId": "3p-mystery",
                            "displayName": "Some Other Limit",
                            "remainingFraction": 0.30,
                            "resetTime": now + 50000,
                        },
                    ],
                },
            ]
        }
        res = quota_fetch.parse_antigravity_summary(data, now=now)
        self.assertIsNotNone(res)
        self.assertEqual(len(res["extra_windows"]), 1)
        # Unrecognised cadence -> keep the raw displayName.
        self.assertEqual(res["extra_windows"][0]["title"], "Some Other Limit")

    def test_parse_codex_usage(self):
        now = 1730000000.0
        data = {
            "plan_type": "plus",
            "rate_limit": {
                "primary_window": {
                    "used_percent": 12.0,
                    "limit_window_seconds": 18000,
                    "reset_at": now + 3600,
                },
                "secondary_window": {
                    "used_percent": 45.5,
                    "limit_window_seconds": 604800,
                    "reset_at": now + 86400,
                },
            },
        }
        res = quota_fetch.parse_codex_usage(data, now=now)
        self.assertIsNotNone(res)
        self.assertEqual(res["source"], "live")
        self.assertEqual(res["plan"], "plus")
        self.assertEqual(res["five_hour_used_percent"], 12.0)
        self.assertEqual(res["weekly_used_percent"], 45.5)
        self.assertEqual(res["five_hour_window_hours"], 5)
        self.assertEqual(res["weekly_window_hours"], 168)

    def test_parse_claude_usage(self):
        now = 1730000000.0
        data = {
            "five_hour": {
                "utilization": 13,
                "resets_at": "2024-10-27T10:00:00Z",
            },
            "seven_day": {
                "utilization": 57,
                "resets_at": "2024-10-31T10:00:00Z",
            },
        }
        res = quota_fetch.parse_claude_usage(data, now=now)
        self.assertIsNotNone(res)
        self.assertEqual(res["source"], "live")
        self.assertEqual(res["five_hour_used_percent"], 13.0)
        self.assertEqual(res["weekly_used_percent"], 57.0)
        self.assertEqual(res["five_hour_window_hours"], 5)
        self.assertEqual(res["weekly_window_hours"], 168)

    def test_claude_small_utilization_is_percent(self):
        data = {
            "five_hour": {"utilization": 1.0, "resets_at": "2024-10-27T10:00:00Z"},
            "seven_day": {"utilization": 0.5, "resets_at": "2024-10-31T10:00:00Z"},
        }
        for parser in (quota_fetch.parse_claude_usage, quota_claude_cache._parse_usage_payload):
            with self.subTest(parser=parser.__module__):
                result = parser(data, now=1730000000.0)
                self.assertEqual(result["five_hour_used_percent"], 1.0)
                self.assertEqual(result["weekly_used_percent"], 0.5)

    def test_parse_grok_usage_unified_billing_omitted_zero(self):
        now = 1730000000.0
        # Protobuf JSON omits creditUsagePercent when 0.0
        data = {
            "config": {
                "isUnifiedBillingUser": True,
                "currentPeriod": {
                    "start": "2024-10-24T10:00:00Z",
                    "end": "2024-10-31T10:00:00Z",
                },
            },
        }
        res = quota_fetch.parse_grok_usage(data, now=now)
        self.assertIsNotNone(res)
        self.assertEqual(res["source"], "live")
        self.assertEqual(res["plan"], "SuperGrok")
        self.assertEqual(res["weekly_used_percent"], 0.0)
        self.assertEqual(res["weekly_window_hours"], 168)
        self.assertIsNone(res["five_hour_resets_at"])

    def test_malformed_and_empty_responses_return_none(self):
        now = 1730000000.0
        self.assertIsNone(quota_fetch.parse_antigravity_summary({}, now=now))
        self.assertIsNone(quota_fetch.parse_antigravity_summary({"groups": []}, now=now))
        self.assertIsNone(quota_fetch.parse_codex_usage({}, now=now))
        self.assertIsNone(quota_fetch.parse_claude_usage({}, now=now))
        self.assertIsNone(quota_fetch.parse_grok_usage({}, now=now))

    def test_debug_logging_format(self):
        stderr = io.StringIO()
        with mock.patch("sys.stderr", stderr):
            with mock.patch.dict(os.environ, {"KANJO_QUOTA_DEBUG": "1"}):
                quota_fetch._debug_log("claude", "no_credentials")
                quota_fetch._debug_log("grok", "http_status 401")
                quota_fetch._debug_log("codex", "timeout")
                quota_fetch._debug_log("antigravity", "parse_error")
        output = stderr.getvalue()
        self.assertIn("quota_debug: claude -> no_credentials\n", output)
        self.assertIn("quota_debug: grok -> http_status 401\n", output)
        self.assertIn("quota_debug: codex -> timeout\n", output)
        self.assertIn("quota_debug: antigravity -> parse_error\n", output)
        # Ensure no secrets or tokens
        self.assertNotIn("token", output.lower())

    def test_cache_ttl_and_no_network(self):
        now = 1730000000.0
        fake_data = {
            "version": 1,
            "fetched_at": now - 100,  # within 300s TTL
            "providers": {
                "antigravity": {
                    "weekly_resets_at": "2024-10-31T10:00:00Z",
                    "weekly_window_hours": 168,
                    "weekly_used_percent": 80.0,
                    "source": "live",
                    "plan": "Google AI Pro",
                }
            }
        }
        quota_fetch.save_quota_cache(fake_data)

        # Reads from cache without hitting network
        result = quota_fetch.fetch_all_quotas(now=now, no_network=True)
        self.assertIn("antigravity", result)
        self.assertEqual(result["antigravity"]["weekly_used_percent"], 80.0)

        # When network is disabled and cache is stale, returns stale cache
        stale_result = quota_fetch.fetch_all_quotas(now=now + 500, no_network=True)
        self.assertIn("antigravity", stale_result)

    def test_secrets_never_in_cache_file(self):
        secret_token = "SECRET_BEARER_TOKEN_XYZZY_999"
        secret_csrf = "SECRET_ANTIGRAVITY_CSRF_TOKEN_42"

        data_to_cache = {
            "version": 1,
            "fetched_at": time.time(),
            "providers": {
                "antigravity": {
                    "weekly_resets_at": "2024-10-31T10:00:00Z",
                    "weekly_window_hours": 168,
                    "weekly_used_percent": 80.0,
                    "source": "live",
                    "plan": "Google AI Pro",
                }
            }
        }
        quota_fetch.save_quota_cache(data_to_cache)
        cache_file = quota_fetch.quota_cache_path()
        self.assertTrue(os.path.exists(cache_file))

        with open(cache_file, "r", encoding="utf-8") as f:
            raw = f.read()

        self.assertNotIn(secret_token, raw)
        self.assertNotIn(secret_csrf, raw)
        self.assertNotIn("token", raw)
        self.assertNotIn("auth", raw)

        # Check file mode is 0600 (POSIX mode bits; Windows has no equivalent)
        if os.name != "nt":
            mode = stat.S_IMODE(os.stat(cache_file).st_mode)
            self.assertEqual(mode, 0o600)

    def test_subscriptions_use_the_fetched_plan(self):
        now = datetime(2024, 10, 27, 10, 0, tzinfo=timezone.utc)
        fake_cache = {
            "version": 1,
            "fetched_at": now.timestamp(),
            "providers": {
                "antigravity": {
                    "plan": "Google AI Pro",
                    "weekly_resets_at": "2024-10-31T10:00:00Z",
                    "source": "live",
                },
                "codex": {
                    "plan": "plus",
                    "weekly_resets_at": "2024-10-31T10:00:00Z",
                    "source": "live",
                },
            }
        }
        quota_fetch.save_quota_cache(fake_cache)

        subs = subscriptions.subscriptions(manual={}, now=now)
        self.assertIn("antigravity", subs)
        self.assertEqual(subs["antigravity"]["plan"], "google_ai_pro")
        self.assertEqual(subs["antigravity"]["plan_label"], "Google AI Pro")
        self.assertEqual(subs["antigravity"]["monthly_price_usd"], 19.99)
        self.assertEqual(subs["antigravity"]["source"], "detected")

        self.assertIn("codex", subs)
        self.assertEqual(subs["codex"]["plan"], "plus")
        self.assertEqual(subs["codex"]["plan_label"], "ChatGPT Plus")
        self.assertEqual(subs["codex"]["monthly_price_usd"], 20.0)

    def test_quota_source_priority(self):
        now = datetime(2024, 10, 27, 10, 0, tzinfo=timezone.utc).timestamp()
        fake_cache = {
            "version": 1,
            "fetched_at": now,
            "providers": {
                "claude": {
                    "weekly_resets_at": "2024-10-31T10:00:00Z",
                    "weekly_window_hours": 168,
                    "weekly_used_percent": 30.0,
                    "source": "live",
                }
            }
        }
        quota_fetch.save_quota_cache(fake_cache)

        # 1. A window read back from Kanjo's own cache has source "cache"
        qw = quota.quota_windows(manual={}, now=now, no_network=True)
        self.assertIn("claude", qw)
        self.assertEqual(qw["claude"]["weekly_used_percent"], 30.0)
        self.assertEqual(qw["claude"]["source"], "cache")

        # 2. Manual override beats the cached window and has source "manual"
        manual = {
            "claude": {
                "weekly_reset": "tue 05:00",
                "weekly_window_hours": 168,
            }
        }
        qw_manual = quota.quota_windows(manual=manual, now=now, no_network=True)
        self.assertEqual(qw_manual["claude"]["source"], "manual")

    def test_cached_plan_expires_after_two_weeks(self):
        now = 1730000000.0
        day = 86400
        quota_fetch.save_quota_cache({
            "version": 1,
            "fetched_at": now - 100,
            "providers": {
                "codex": {"plan": "plus"},
                "grok": {"plan": "SuperGrok"},
                "antigravity": {"plan": "Google AI Pro"},
            },
            "provider_fetched_at": {"codex": now - 15 * day, "grok": now - 13 * day},
        })
        self.assertIsNone(quota_fetch.get_cached_plan("codex", now=now))
        self.assertEqual(quota_fetch.get_cached_plan("grok", now=now), "SuperGrok")
        # No per-provider stamp: the cache file's fetched_at decides.
        self.assertEqual(quota_fetch.get_cached_plan("antigravity", now=now), "Google AI Pro")
        self.assertIsNone(quota_fetch.get_cached_plan("antigravity", now=now + 15 * day))

    def test_ensure_quota_cache_fetches_only_when_missing(self):
        calls = []

        def fake_fetch(now=None, no_network=False):
            calls.append(no_network)
            return {"codex": {"plan": "plus"}}

        with mock.patch.object(quota_fetch, "fetch_all_quotas", side_effect=fake_fetch):
            self.assertIsNone(quota_fetch.load_quota_cache())
            quota_fetch.ensure_quota_cache(no_network=False)
            self.assertEqual(calls, [False])
            # Once a cache file exists, do not fetch again.
            quota_fetch.save_quota_cache({"version": 1, "fetched_at": 1.0, "providers": {}})
            quota_fetch.ensure_quota_cache(no_network=False)
        self.assertEqual(calls, [False])

    def test_claude_cache_skips_large_non_json_before_valid_entry(self):
        now = 1730000000.0
        cache_dir = os.path.join(self.tmp, "claude_cache")
        os.makedirs(cache_dir)
        valid = os.path.join(cache_dir, "valid")
        noise = os.path.join(cache_dir, "noise")
        with open(valid, "wb") as fh:
            fh.write(json.dumps({"seven_day": {"utilization": 2, "resets_at": "2024-10-31T10:00:00Z"}}).encode())
        js = (b"function f(e){return e.x?{a:e.b,c:[1,2]}:null};" * 420
              + b"e.five_hour;" + b"function f(e){return {a:e.b}};" * 700)
        with open(noise, "wb") as fh:
            fh.write(gzip.compress(js))
        os.utime(valid, (now, now))
        os.utime(noise, (now + 1, now + 1))
        start = time.monotonic()
        result = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
        self.assertLess(time.monotonic() - start, 1.0)
        self.assertEqual(result["weekly_used_percent"], 2.0)

    def test_claude_desktop_cache_fresh_payloads(self):
        now = 1730000000.0  # 2024-10-27T03:33:20Z
        cache_dir = os.path.join(self.tmp, "claude_cache")
        os.makedirs(cache_dir, exist_ok=True)

        payload = {
            "five_hour": {
                "utilization": 15.0,
                "resets_at": "2024-10-27T08:00:00Z",
            },
            "seven_day": {
                "utilization": 45.0,
                "resets_at": "2024-10-31T10:00:00Z",
            },
        }

        # 1. Embedded HTTP headers + raw JSON
        f_raw = os.path.join(cache_dir, "0001_0")
        raw_content = (
            b"HTTP/1.1 200 OK\r\n"
            b"Content-Type: application/json\r\n"
            b"\r\n" + json.dumps(payload).encode("utf-8") + b"\x00\x01\x02"
        )
        with open(f_raw, "wb") as fh:
            fh.write(raw_content)
        os.utime(f_raw, (now, now))

        res_raw = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
        self.assertIsNotNone(res_raw)
        self.assertEqual(res_raw["weekly_used_percent"], 45.0)
        self.assertEqual(res_raw["weekly_resets_at"], "2024-10-31T10:00:00Z")
        self.assertEqual(res_raw["weekly_window_hours"], 168)
        self.assertEqual(res_raw["five_hour_used_percent"], 15.0)
        self.assertEqual(res_raw["five_hour_resets_at"], "2024-10-27T08:00:00Z")
        self.assertEqual(res_raw["five_hour_window_hours"], 5)
        self.assertEqual(res_raw["source"], "live")

        # 2. Embedded HTTP headers + gzipped JSON
        os.remove(f_raw)
        f_gz = os.path.join(cache_dir, "0002_0")
        gz_body = gzip.compress(json.dumps(payload).encode("utf-8"))
        gz_content = (
            b"HTTP/1.1 200 OK\r\n"
            b"Content-Encoding: gzip\r\n"
            b"\r\n" + gz_body + b"\xff\xfe\x00"
        )
        with open(f_gz, "wb") as fh:
            fh.write(gz_content)
        os.utime(f_gz, (now, now))

        res_gz = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
        self.assertIsNotNone(res_gz)
        self.assertEqual(res_gz["weekly_used_percent"], 45.0)
        self.assertEqual(res_gz["five_hour_used_percent"], 15.0)
        self.assertEqual(res_gz["weekly_resets_at"], "2024-10-31T10:00:00Z")
        self.assertEqual(res_gz["five_hour_resets_at"], "2024-10-27T08:00:00Z")
        self.assertEqual(res_gz["source"], "live")

        # 3. Trailing Chromium cache metadata footer after compressed payload
        os.remove(f_gz)
        f_footer = os.path.join(cache_dir, "0003_0")
        chromium_footer = b"\xf5\x13\x24\x9a\x01\x00\x00\x00\x00\x00\x00\x00\x2f\x00\x00\x00\xd8\x41\x0d\xbd"
        footer_content = (
            b"HTTP/1.1 200 OK\r\n"
            b"/api/organizations/org-123/usage\r\n"
            b"\r\n" + gz_body + chromium_footer
        )
        with open(f_footer, "wb") as fh:
            fh.write(footer_content)
        os.utime(f_footer, (now, now))

        res_footer = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
        self.assertIsNotNone(res_footer)
        self.assertEqual(res_footer["weekly_used_percent"], 45.0)
        self.assertEqual(res_footer["five_hour_used_percent"], 15.0)

        # 4. Zstandard stream with trailing Chromium footer bytes (if zstd CLI available)
        zstd_bin = shutil.which("zstd")
        if not zstd_bin:
            for cand in ("/opt/homebrew/bin/zstd", "/usr/local/bin/zstd", "/usr/bin/zstd"):
                if os.path.isfile(cand) and os.access(cand, os.X_OK):
                    zstd_bin = cand
                    break
        if zstd_bin:
            os.remove(f_footer)
            f_zstd = os.path.join(cache_dir, "0004_0")
            import subprocess
            zstd_body = subprocess.run([zstd_bin, "-c", "-q"], input=json.dumps(payload).encode("utf-8"), capture_output=True).stdout
            zstd_content = b"HTTP/1.1 200 OK\r\n/usage\r\n\r\n" + zstd_body + chromium_footer
            with open(f_zstd, "wb") as fh:
                fh.write(zstd_content)
            os.utime(f_zstd, (now, now))

            res_zstd = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
            self.assertIsNotNone(res_zstd)
            self.assertEqual(res_zstd["weekly_used_percent"], 45.0)
            self.assertEqual(res_zstd["five_hour_used_percent"], 15.0)

    def test_claude_desktop_cache_expired_ignored(self):
        now = 1730000000.0  # 2024-10-27T03:33:20Z
        cache_dir = os.path.join(self.tmp, "claude_cache_exp")
        os.makedirs(cache_dir, exist_ok=True)

        expired_payload = {
            "five_hour": {
                "utilization": 20.0,
                "resets_at": "2024-10-26T08:00:00Z",  # in the past
            },
            "seven_day": {
                "utilization": 80.0,
                "resets_at": "2024-10-26T10:00:00Z",  # in the past
            },
        }
        f_exp = os.path.join(cache_dir, "expired_0")
        with open(f_exp, "wb") as fh:
            fh.write(json.dumps(expired_payload).encode("utf-8"))
        os.utime(f_exp, (now, now))

        res = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
        self.assertIsNone(res)

    def test_claude_desktop_cache_garbage_files_ignored(self):
        now = 1730000000.0
        cache_dir = os.path.join(self.tmp, "claude_cache_garbage")
        os.makedirs(cache_dir, exist_ok=True)

        # Unrelated binary files, corrupt gzip, empty files
        with open(os.path.join(cache_dir, "empty_0"), "wb") as fh:
            pass
        with open(os.path.join(cache_dir, "corrupt_gz_0"), "wb") as fh:
            fh.write(b"\x1f\x8b\x08corrupt_bytes_here")
        with open(os.path.join(cache_dir, "random_0"), "wb") as fh:
            fh.write(b"NOT_JSON_OR_USAGE" * 50)

        res = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir)
        self.assertIsNone(res)

    def test_fetch_claude_quota_falls_back_to_desktop_cache(self):
        now = 1730000000.0
        cache_dir = os.path.join(self.tmp, "claude_cache_fallback")
        os.makedirs(cache_dir, exist_ok=True)

        payload = {
            "five_hour": {
                "utilization": 12.0,
                "resets_at": "2024-10-27T08:00:00Z",
            },
            "seven_day": {
                "utilization": 60.0,
                "resets_at": "2024-10-31T10:00:00Z",
            },
        }
        f_cache = os.path.join(cache_dir, "entry_0")
        with open(f_cache, "wb") as fh:
            fh.write(b"HTTP/1.1 200 OK\r\n\r\n" + json.dumps(payload).encode("utf-8"))
        os.utime(f_cache, (now, now))

        with mock.patch.dict(os.environ, {"KANJO_CLAUDE_CACHE_DIR": cache_dir}):
            # Live API credentials fail / return None (e.g. empty keychain token)
            with mock.patch.object(quota_fetch, "_load_claude_credentials", return_value=None):
                res = quota_fetch.fetch_claude_quota(now=now)

        self.assertIsNotNone(res)
        self.assertEqual(res["weekly_used_percent"], 60.0)
        self.assertEqual(res["five_hour_used_percent"], 12.0)
        self.assertEqual(res["weekly_resets_at"], "2024-10-31T10:00:00Z")
        self.assertEqual(res["five_hour_resets_at"], "2024-10-27T08:00:00Z")
        self.assertEqual(res["source"], "live")

    def test_an_old_claude_file_does_not_replace_a_newer_reading(self):
        now = 1730000000.0
        def reading(weekly, five, reset="2024-10-31T10:00:00Z", **more):
            return dict({"weekly_resets_at": reset, "weekly_window_hours": 168, "weekly_used_percent": weekly,
                         "five_hour_resets_at": None, "five_hour_window_hours": 5, "five_hour_used_percent": five,
                         "source": "live"}, **more)
        def run(at, result):
            with mock.patch.object(quota_fetch, "FETCHERS", {"claude": lambda now: dict(result)}), \
                    mock.patch.object(quota_fetch, "is_network_disabled", return_value=False):
                return quota_fetch.fetch_all_quotas(now=at)["claude"]

        self.assertEqual(run(now, reading(80.0, 0))["_source"], "live")
        old = reading(30.0, 0, reset="2024-10-31T10:00:01Z", _fallback=True)
        got = run(now + 400, old)
        self.assertEqual((got["weekly_used_percent"], got["_source"]), (80.0, "cache"))
        saved = quota_fetch.load_quota_cache()
        self.assertEqual(saved["providers"]["claude"]["weekly_used_percent"], 80.0)
        self.assertEqual(saved["provider_fetched_at"]["claude"], now)
        self.assertEqual(saved["fetched_at"], now + 400)
        # A fallback that knows more, or a later week, is taken; an answer from the API always is.
        self.assertEqual(run(now + 800, reading(85.0, 0, _fallback=True))["weekly_used_percent"], 85.0)
        later = run(now + 1200, reading(2.0, 0, reset="2024-11-07T10:00:00Z", _fallback=True))
        self.assertEqual((later["weekly_used_percent"], "_fallback" in later), (2.0, False))
        self.assertEqual(run(now + 1600, reading(1.0, 0))["weekly_used_percent"], 1.0)

    def test_forgetting_a_provider_fetches_again(self):
        now = 1730000000.0
        quota_fetch.save_quota_cache({"version": quota_fetch.CACHE_VERSION, "fetched_at": now,
                                      "providers": {"antigravity": {"email": "a@x"}, "codex": {"weekly_used_percent": 1}},
                                      "provider_fetched_at": {"antigravity": now, "codex": now}})
        quota_fetch.forget_provider("antigravity")
        fetchers = {"antigravity": lambda now: {"email": "b@x"}}
        with mock.patch.object(quota_fetch, "FETCHERS", fetchers), \
                mock.patch.object(quota_fetch, "is_network_disabled", return_value=False), \
                mock.patch.object(quota_fetch, "record_antigravity_account_quota"):
            self.assertEqual(quota_fetch.fetch_all_quotas(now=now + 5)["antigravity"]["email"], "b@x")
        self.assertEqual(quota_fetch.load_quota_cache()["providers"]["codex"], {"weekly_used_percent": 1})

    def _assert_open_misses_home(self, relative, loader, env_name):
        missing = os.path.join(self.tmp, "missing-auth.json")
        home_file = os.path.abspath(os.path.join(os.path.expanduser("~"), *relative))
        opened = []
        real_open = open

        def tracking(path, *args, **kwargs):
            opened.append(os.path.abspath(os.fspath(path)))
            return real_open(path, *args, **kwargs)

        with mock.patch.dict(os.environ, {env_name: missing}), \
                mock.patch("builtins.open", tracking):
            self.assertIsNone(loader())
        self.assertNotIn(home_file, opened)
        self.assertIn(os.path.abspath(missing), opened)

    def test_codex_auth_override_does_not_open_home(self):
        self._assert_open_misses_home(
            (".codex", "auth.json"), quota_fetch._load_codex_auth, "KANJO_CODEX_AUTH")

    def test_grok_auth_override_does_not_open_home(self):
        self._assert_open_misses_home(
            (".grok", "auth.json"), quota_fetch._load_grok_auth, "KANJO_GROK_AUTH")

    def test_scan_skips_real_claude_desktop_cache_when_data_dir_set(self):
        seen = []

        def tracking(path):
            seen.append(os.fspath(path))
            return False

        with mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.data_dir}, clear=True), \
                mock.patch("os.path.isdir", tracking):
            self.assertIsNone(quota_claude_cache.scan_claude_desktop_cache(now=1.0))
        self.assertEqual(seen, [])

    def test_scan_names_default_cache_dir_when_unisolated(self):
        seen = []

        def tracking(path):
            seen.append(os.fspath(path))
            return False

        with mock.patch.dict(os.environ, {}, clear=True), \
                mock.patch("os.path.isdir", tracking):
            self.assertIsNone(quota_claude_cache.scan_claude_desktop_cache(now=1.0))
            self.assertEqual(seen, [os.path.expanduser(quota_claude_cache.default_cache_dir())])

    def test_claude_extracts_seven_day_sub_windows(self):
        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        payload = {
            "five_hour": {"utilization": 0.0, "resets_at": "2026-12-15T04:00:00Z"},
            "seven_day": {"utilization": 0.0, "resets_at": "2026-12-20T00:00:00Z"},
            "seven_day_fable": {"utilization": 12.5, "resets_at": "2026-12-20T00:00:00Z"},
            "seven_day_sonnet": {"utilization": 34.0, "resets_at": "2026-12-20T00:00:00Z"},
            "seven_day_oauth_apps": {"utilization": 5.0, "resets_at": "2026-12-20T00:00:00Z"},
        }
        res = quota_fetch.parse_claude_usage(payload, now=now)
        self.assertIsNotNone(res)
        extras = {w["id"]: w for w in res.get("extra_windows", [])}
        self.assertEqual(set(extras), {"claude-7d-fable", "claude-7d-sonnet", "claude-7d-oauth-apps"})
        self.assertEqual(extras["claude-7d-fable"]["title"], "7d · Fable")
        self.assertEqual(extras["claude-7d-fable"]["used_percent"], 12.5)
        self.assertEqual(extras["claude-7d-sonnet"]["title"], "7d · Sonnet")
        self.assertEqual(extras["claude-7d-oauth-apps"]["title"], "7d · OAuth Apps")

    def test_parse_copilot_usage_credits_and_premium_requests(self):
        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        credits_payload = {
            "copilot_plan": "individual_pro",
            "quota_reset_date_utc": "2026-12-31T23:59:59Z",
            "quota_snapshots": {
                "ai_credits": {
                    "entitlement": 20000,
                    "remaining": 0,
                    "percent_remaining": 0.0,
                    "unlimited": False,
                },
                "premium_interactions": {
                    "entitlement": 300,
                    "remaining": 250,
                    "percent_remaining": 83.3,
                    "unlimited": False,
                },
            },
        }
        res = quota_fetch.parse_copilot_usage(credits_payload, now=now)
        self.assertIsNotNone(res)
        self.assertEqual(res["plan"], "pro")
        self.assertEqual(res["weekly_window_hours"], 720)
        self.assertEqual(res["weekly_used_percent"], 100.0)
        self.assertEqual(res["weekly_used"], 20000.0)
        self.assertEqual(res["weekly_limit"], 20000.0)
        self.assertEqual(res["weekly_unit"], "credits")
        self.assertIsNone(res["five_hour_resets_at"])

        prem_payload = {
            "copilot_plan": "pro_plus",
            "quota_reset_date": "2027-01-01",
            "quota_snapshots": {
                "premium_interactions": {
                    "entitlement": 1500,
                    "remaining": 1200,
                    "percent_remaining": 80.0,
                    "unlimited": False,
                }
            },
        }
        prem = quota_fetch.parse_copilot_usage(prem_payload, now=now)
        self.assertIsNotNone(prem)
        self.assertEqual(prem["plan"], "pro_plus")
        self.assertEqual(prem["weekly_used_percent"], 20.0)
        self.assertEqual(prem["weekly_used"], 300.0)
        self.assertEqual(prem["weekly_limit"], 1500.0)
        self.assertEqual(prem["weekly_unit"], "requests")
        self.assertEqual(prem["weekly_resets_at"], "2027-01-01T00:00:00Z")

    def test_copilot_token_hosts_override_and_isolation(self):
        hosts_path = os.path.join(self.tmp, "hosts.json")
        with open(hosts_path, "w", encoding="utf-8") as fh:
            json.dump({"github.com": {"oauth_token": "ghu_test_token_123"}}, fh)
        with mock.patch.dict(os.environ, {"KANJO_COPILOT_HOSTS": hosts_path}):
            self.assertEqual(quota_fetch._load_copilot_token(), "ghu_test_token_123")
        with mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.data_dir}, clear=True):
            self.assertIsNone(quota_fetch._load_copilot_token())

    def test_parse_copilot_usage_falls_back_to_chat_and_completions(self):
        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        payload = {
            "copilot_plan": "individual",
            "quota_reset_date_utc": "2027-01-01T00:00:00Z",
            "quota_snapshots": {
                "premium_interactions": {"entitlement": 0, "remaining": 0, "unlimited": False},
                "chat": {"entitlement": 200, "remaining": 200, "percent_remaining": 100.0, "unlimited": False},
                "completions": {"entitlement": 2000, "remaining": 1500, "percent_remaining": 75.0, "unlimited": False},
            },
        }
        res = quota_fetch.parse_copilot_usage(payload, now=now)
        self.assertIsNotNone(res)
        self.assertEqual(res["plan"], "pro")
        self.assertEqual(res["weekly_unit"], "chat")
        self.assertEqual(res["weekly_used"], 0.0)
        self.assertEqual(res["weekly_limit"], 200.0)
        self.assertEqual(res["weekly_used_percent"], 0.0)
        extras = res.get("extra_windows") or []
        self.assertEqual(len(extras), 1)
        self.assertEqual(extras[0]["unit"], "completions")
        self.assertEqual(extras[0]["used"], 500.0)
        self.assertEqual(extras[0]["limit"], 2000.0)
        self.assertEqual(extras[0]["used_percent"], 25.0)

    def test_fetch_all_quotas_merges_cached_fallback_for_partial_live_run(self):
        now = 1730000500.0
        quota_fetch.save_quota_cache({
            "version": 1,
            "fetched_at": now - 1000,
            "providers": {
                "claude": {
                    "weekly_resets_at": "2024-11-01T00:00:00Z",
                    "weekly_window_hours": 168,
                    "weekly_used_percent": 40.0,
                }
            },
        })
        live_codex = {
            "weekly_resets_at": "2024-11-02T00:00:00Z",
            "weekly_window_hours": 168,
            "weekly_used_percent": 10.0,
        }
        with mock.patch.object(quota_fetch, "is_network_disabled", return_value=False), \
                mock.patch.dict(quota_fetch.FETCHERS, {
                    "codex": lambda now: live_codex,
                    "claude": lambda now: None,
                    "antigravity": lambda now: None,
                    "grok": lambda now: None,
                    "copilot": lambda now: None,
                }):
            res = quota_fetch.fetch_all_quotas(now=now, no_network=False)
            self.assertEqual(res["codex"]["_source"], "live")
            self.assertNotIn("claude", res)
            cached = quota_fetch.fetch_all_quotas(now=now + 10, no_network=False)
        self.assertEqual(cached["codex"]["_source"], "cache")
        self.assertEqual(cached["claude"]["_source"], "cache")
        self.assertEqual(cached["claude"]["weekly_used_percent"], 40.0)

    def test_extract_claude_extra_windows_parses_weekly_scoped_limits(self):
        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        payload = {
            "seven_day": {"utilization": 94.0, "resets_at": "2026-12-20T00:00:00Z"},
            "limits": [
                {
                    "kind": "weekly_scoped",
                    "percent": 12,
                    "percent_precise": 12.5,
                    "resets_at": "2026-12-20T00:00:00Z",
                    "scope": {"model": {"id": None, "display_name": "Fable"}, "surface": None},
                }
            ],
        }
        res = quota_fetch.parse_claude_usage(payload, now=now)
        self.assertIsNotNone(res)
        extras = {w["id"]: w for w in res.get("extra_windows", [])}
        self.assertIn("claude-7d-fable", extras)
        self.assertEqual(extras["claude-7d-fable"]["title"], "7d · Fable")
        self.assertEqual(extras["claude-7d-fable"]["used_percent"], 12.5)
        self.assertEqual(extras["claude-7d-fable"]["window_hours"], 168)

    def test_scan_claude_desktop_cache_finds_usage_beyond_120_files_via_header_scan(self):
        import gzip
        from kanjo import quota_claude_cache

        now = datetime(2026, 12, 15, 0, 0, tzinfo=timezone.utc).timestamp()
        cdir = os.path.join(self.tmp, "claude_cache")
        os.makedirs(cdir, exist_ok=True)
        # Put an older Chromium-like /usage file + 140 newer dummy files
        usage_body = json.dumps({
            "seven_day": {"utilization": 55.0, "resets_at": "2026-12-20T00:00:00Z"},
            "five_hour": {"utilization": 10.0, "resets_at": "2026-12-15T03:00:00Z"},
        }).encode("utf-8")
        usage_path = os.path.join(cdir, "aaaa_usage_0")
        with open(usage_path, "wb") as f:
            f.write(b"\x00\x01https://claude.ai/api/organizations/org-1/usage\x00" + gzip.compress(usage_body))
        os.utime(usage_path, (now - 1000, now - 1000))

        for i in range(140):
            p = os.path.join(cdir, f"dummy_{i:03d}_0")
            with open(p, "wb") as f:
                f.write(b"not-usage-payload")
            os.utime(p, (now - i, now - i))

        res = quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cdir)
        self.assertIsNotNone(res)
        self.assertEqual(res["weekly_used_percent"], 55.0)
        self.assertEqual(res["five_hour_used_percent"], 10.0)


if __name__ == "__main__":
    unittest.main()
