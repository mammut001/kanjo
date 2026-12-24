"""Regression tests for the Windows quota audit (quota_fetch, quota_claude_cache, config readers).

Every test here uses synthetic values only. No test touches the real Credential Manager,
a real provider, or the real Antigravity CLI: the CLI is either a local stub script written
into a temp directory or mocked out, and loopback servers stand in for the language server
and for an HTTP proxy.
"""

from __future__ import annotations

import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import urllib.error
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, HTTPServer
from unittest import mock

import kanjo
from kanjo import balances, quota_claude_cache, quota_fetch, subscriptions, winsupport

# Environment that could steer a test at real credentials, a real proxy or a real CLI.
_ISOLATED_ENV = (
    "KANJO_CODEX_AUTH", "KANJO_CODEX_DIR", "KANJO_CLAUDE_CONFIG", "KANJO_CLAUDE_CREDENTIALS",
    "KANJO_CLAUDE_CACHE_DIR", "KANJO_CLAUDE_USAGE_HISTORY", "KANJO_COPILOT_HOSTS",
    "KANJO_COPILOT_TOKEN", "KANJO_DEEPSEEK_CONFIG", "ANTIGRAVITY_CSRF_TOKEN",
    "ANTIGRAVITY_LS_ADDRESS", "HTTP_PROXY", "http_proxy", "HTTPS_PROXY", "https_proxy",
    "NO_PROXY", "no_proxy", "KANJO_FAMILY_TOKEN",
)

SYNTHETIC_CSRF = "SYNTHETIC-CSRF-0001"


def _iso(ts: float) -> str:
    return datetime.fromtimestamp(ts, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S+00:00")


def _write(path: str, text: str, bom: bool = False) -> str:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    data = text.encode("utf-8")
    if bom:
        data = b"\xef\xbb\xbf" + data
    with open(path, "wb") as handle:
        handle.write(data)
    return path


class _IsolatedTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-audit-")
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.data_dir = os.path.join(self.tmp, "data")
        os.makedirs(self.data_dir)
        patcher = mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.data_dir, "KANJO_NO_NETWORK": "1"})
        patcher.start()
        self.addCleanup(patcher.stop)
        for name in _ISOLATED_ENV:
            os.environ.pop(name, None)

    def path(self, *parts: str) -> str:
        return os.path.join(self.tmp, *parts)


# -----------------------------------------------------------------------------
# 1. winsupport attribute references and Copilot on Windows
# -----------------------------------------------------------------------------

class WinsupportReferencesTest(unittest.TestCase):
    def test_every_winsupport_reference_in_the_package_exists(self):
        root = os.path.dirname(kanjo.__file__)
        pattern = re.compile(r"\bwinsupport\.([A-Za-z_]\w*)")
        missing = []
        for directory, _, files in os.walk(root):
            for name in files:
                if not name.endswith(".py"):
                    continue
                path = os.path.join(directory, name)
                with open(path, encoding="utf-8") as handle:
                    for lineno, line in enumerate(handle, 1):
                        for match in pattern.finditer(line):
                            if not hasattr(winsupport, match.group(1)):
                                missing.append("%s:%d %s" % (path, lineno, match.group(1)))
        self.assertEqual(missing, [])


class CopilotLocalAppDataTest(_IsolatedTest):
    def test_copilot_hosts_are_read_from_local_app_data_on_windows(self):
        local = self.path("Local")
        hosts = os.path.join(local, "github-copilot", "hosts.json")
        _write(hosts, json.dumps({"github.com": {"oauth_token": "SYNTHETIC-COPILOT-0001"}}))
        os.environ.pop("KANJO_DATA_DIR", None)
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=local):
            self.assertEqual(quota_fetch._copilot_config_paths()[0], hosts)
            self.assertEqual(quota_fetch._load_copilot_token(), "SYNTHETIC-COPILOT-0001")

    def test_copilot_paths_empty_when_local_app_data_unknown_on_windows(self):
        os.environ.pop("KANJO_DATA_DIR", None)
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=None):
            self.assertEqual(quota_fetch._copilot_config_paths(), [])


# -----------------------------------------------------------------------------
# 2. netstat output in a non-UTF-8 code page
# -----------------------------------------------------------------------------

# Chinese Windows prints netstat in GBK. The header is non-ASCII, the data rows are not.
_NETSTAT_GBK = (
    "协议 本地地址 外部地址 状态 PID\n"
    "  TCP 127.0.0.1:5555 0.0.0.0:0 LISTENING 1234\n"
    "  TCP 127.0.0.1:5556 0.0.0.0:0 LISTENING 99\n"
).encode("gbk")


def _real_netstat_run(real_run):
    """subprocess.run replacement: netstat becomes a child that writes GBK bytes."""
    child_code = "import sys; sys.stdout.buffer.write(bytes.fromhex('%s'))" % _NETSTAT_GBK.hex()

    def run(args, **kwargs):
        if args and args[0] == "netstat":
            return real_run([sys.executable, "-c", child_code], **kwargs)
        return real_run(args, **kwargs)
    return run


class NetstatDecodeTest(_IsolatedTest):
    def test_non_utf8_netstat_output_is_parsed(self):
        real_run = subprocess.run
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.powershell", return_value=""), \
                mock.patch.object(quota_fetch.subprocess, "run", side_effect=_real_netstat_run(real_run)):
            ports = quota_fetch._antigravity_ports(1234, None)
        self.assertEqual(ports, [5555])

    def test_non_utf8_netstat_does_not_block_cli_fallback(self):
        real_run = subprocess.run
        cli_stdout = (
            "Gemini Models\tWeekly Limit Remaining\t75%\t2099-01-07T00:00:00Z\n"
            "Gemini Models\tFive Hour Limit Remaining\t40%\t2099-01-01T04:00:00Z\n"
        )

        def run(args, **kwargs):
            if args and args[0] == "netstat":
                return _real_netstat_run(real_run)(args, **kwargs)
            return mock.Mock(stdout=cli_stdout, returncode=0)

        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0"}), \
                mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.powershell", return_value=""), \
                mock.patch.object(quota_fetch, "_find_antigravity_processes",
                                  return_value=[{"pid": 1234, "csrf_token": SYNTHETIC_CSRF, "port": None}]), \
                mock.patch.object(quota_fetch, "_open_localhost", side_effect=urllib.error.URLError("refused")), \
                mock.patch.object(quota_fetch, "_find_agy_executable", return_value=r"C:\synthetic\agy.cmd"), \
                mock.patch.object(quota_fetch.subprocess, "run", side_effect=run):
            result = quota_fetch.fetch_antigravity_quota(time.time(), 5)
        self.assertIsNotNone(result)
        self.assertEqual(result["weekly_used_percent"], 25.0)

    def test_netstat_call_hides_console_window(self):
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.powershell", return_value=""), \
                mock.patch.object(quota_fetch.subprocess, "run",
                                  return_value=mock.Mock(stdout="", returncode=0)) as run:
            quota_fetch._antigravity_ports(1234, None)
        netstat_calls = [c for c in run.call_args_list if c.args and c.args[0] == ["netstat", "-ano"]]
        self.assertEqual(len(netstat_calls), 1)
        self.assertEqual(netstat_calls[0].kwargs.get("creationflags"),
                         getattr(subprocess, "CREATE_NO_WINDOW", 0))


# -----------------------------------------------------------------------------
# 3. Loopback requests must not use HTTP_PROXY or the system proxy
# -----------------------------------------------------------------------------

def _loopback_server(seen: list, status: int, body: bytes) -> HTTPServer:
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            length = int(self.headers.get("Content-Length") or 0)
            self.rfile.read(length)
            seen.append((self.path, self.headers.get("X-Codeium-Csrf-Token")))
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

    server = HTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    # Stop the serve loop before closing the socket, or the loop errors during teardown.
    _stop_later(server, thread)
    return server


def _stop_later(server: HTTPServer, thread: threading.Thread) -> None:
    def stop():
        server.shutdown()
        thread.join(5)
        server.server_close()
    _SERVERS_TO_STOP.append(stop)


_SERVERS_TO_STOP: list = []


def tearDownModule():
    while _SERVERS_TO_STOP:
        _SERVERS_TO_STOP.pop()()


class LocalhostProxyTest(_IsolatedTest):
    def test_language_server_request_ignores_http_proxy(self):
        ls_seen, proxy_seen = [], []
        summary = json.dumps({"groups": [{"displayName": "Gemini Models", "buckets": [{
            "window": "weekly", "remainingFraction": 0.6,
            "resetTime": _iso(time.time() + 3 * 86400), "windowMinutes": 10080}]}]}).encode("utf-8")
        ls = _loopback_server(ls_seen, 200, summary)
        proxy = _loopback_server(proxy_seen, 502, b"")
        proxy_url = "http://127.0.0.1:%d" % proxy.server_port
        env = {"HTTP_PROXY": proxy_url, "http_proxy": proxy_url, "NO_PROXY": "", "no_proxy": ""}
        processes = [{"pid": 0, "csrf_token": SYNTHETIC_CSRF, "port": ls.server_port}]
        with mock.patch.dict(os.environ, env), \
                mock.patch.object(quota_fetch, "_find_antigravity_processes", return_value=processes):
            result = quota_fetch._fetch_antigravity_language_server_quota(time.time(), 5)
        self.assertEqual(proxy_seen, [], "loopback request was routed through the proxy")
        self.assertTrue(ls_seen, "language server never received the request")
        self.assertTrue(all(token == SYNTHETIC_CSRF for _, token in ls_seen))
        self.assertIsNotNone(result)


# -----------------------------------------------------------------------------
# 4. Antigravity quota from the CLI must reach the per-account store, once
# -----------------------------------------------------------------------------

_CLI_TSV = (
    "Gemini Models\tWeekly Limit Remaining\t75%\t2099-01-07T00:00:00Z\n"
    "Gemini Models\tFive Hour Limit Remaining\t40%\t2099-01-01T04:00:00Z\n"
)


class AntigravityRecordingTest(_IsolatedTest):
    def _cli_only(self):
        return [
            mock.patch.object(quota_fetch, "_find_antigravity_processes", return_value=[]),
            mock.patch.object(quota_fetch, "_find_agy_executable", return_value=r"C:\synthetic\agy.cmd"),
            mock.patch.object(quota_fetch.subprocess, "run", return_value=mock.Mock(stdout=_CLI_TSV, returncode=0)),
            mock.patch.object(quota_fetch, "_current_antigravity_account", return_value="alex@example.com"),
        ]

    def _patched(self, patches):
        for patcher in patches:
            patcher.start()
            self.addCleanup(patcher.stop)

    def test_cli_quota_is_written_to_the_account_store(self):
        self._patched(self._cli_only())
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0"}):
            result = quota_fetch.fetch_antigravity_quota(time.time(), 5)
        self.assertIsNotNone(result)
        with open(quota_fetch.antigravity_account_quota_path(), encoding="utf-8") as handle:
            accounts = json.load(handle)["accounts"]
        self.assertIn("alex@example.com", accounts)

    def test_cli_quota_is_recorded_once_by_fetch_all_quotas(self):
        self._patched(self._cli_only())
        recorder = mock.patch.object(quota_fetch, "record_antigravity_account_quota").start()
        self.addCleanup(mock.patch.stopall)
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0"}), \
                mock.patch.object(quota_fetch, "load_quota_cache", return_value=None), \
                mock.patch.object(quota_fetch, "save_quota_cache"), \
                mock.patch.dict(quota_fetch.FETCHERS, {"antigravity": quota_fetch.fetch_antigravity_quota},
                                clear=True):
            out = quota_fetch.fetch_all_quotas(now=time.time())
        self.assertIn("antigravity", out)
        self.assertEqual(recorder.call_count, 1)

    def test_language_server_quota_is_recorded_once_by_fetch_all_quotas(self):
        result = {"weekly_resets_at": "2099-01-07T00:00:00Z", "weekly_used_percent": 10.0}
        patches = [
            mock.patch.object(quota_fetch, "_fetch_antigravity_language_server_quota", return_value=result),
            mock.patch.object(quota_fetch, "_find_agy_executable", return_value=None),
            mock.patch.object(quota_fetch, "_current_antigravity_account", return_value="alex@example.com"),
        ]
        self._patched(patches)
        recorder = mock.patch.object(quota_fetch, "record_antigravity_account_quota").start()
        self.addCleanup(mock.patch.stopall)
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0"}), \
                mock.patch.object(quota_fetch, "load_quota_cache", return_value=None), \
                mock.patch.object(quota_fetch, "save_quota_cache"), \
                mock.patch.dict(quota_fetch.FETCHERS, {"antigravity": quota_fetch.fetch_antigravity_quota},
                                clear=True):
            quota_fetch.fetch_all_quotas(now=time.time())
        self.assertEqual(recorder.call_count, 1)


# -----------------------------------------------------------------------------
# 5. Cache write retries a locked destination on Windows
# -----------------------------------------------------------------------------

class CacheWriteRetryTest(_IsolatedTest):
    def test_quota_cache_write_retries_a_transiently_locked_destination(self):
        real_replace = os.replace
        calls = []

        def flaky_replace(src, dst):
            calls.append((src, dst))
            if len(calls) == 1:
                raise PermissionError(32, "sharing violation")
            return real_replace(src, dst)

        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.atomic_io.os.replace", side_effect=flaky_replace), \
                mock.patch("kanjo.atomic_io.time.sleep"):
            quota_fetch.save_quota_cache({"version": quota_fetch.CACHE_VERSION, "fetched_at": 1.0,
                                          "providers": {"codex": {"plan": "plus"}},
                                          "provider_fetched_at": {"codex": 1.0}})
        self.assertEqual(len(calls), 2)
        with open(quota_fetch.quota_cache_path(), encoding="utf-8") as handle:
            self.assertEqual(json.load(handle)["providers"], {"codex": {"plan": "plus"}})


# -----------------------------------------------------------------------------
# 7. UTF-8 BOM in config and credential files
# -----------------------------------------------------------------------------

class Utf8SigReadTest(_IsolatedTest):
    def test_codex_auth_with_bom(self):
        path = _write(self.path("codex", "auth.json"),
                      json.dumps({"tokens": {"access_token": "SYNTHETIC-CODEX-0001", "account_id": "acc"}}), bom=True)
        os.environ["KANJO_CODEX_AUTH"] = path
        self.assertEqual(quota_fetch._load_codex_auth(), ("SYNTHETIC-CODEX-0001", "acc"))

    def test_claude_credentials_with_bom(self):
        expires_ms = int((time.time() + 3600) * 1000)
        path = _write(self.path(".claude", ".credentials.json"), json.dumps(
            {"claudeAiOauth": {"accessToken": "SYNTHETIC-ACCESS-0001", "expiresAt": expires_ms}}), bom=True)
        os.environ["KANJO_CLAUDE_CREDENTIALS"] = path
        self.assertEqual(quota_fetch._load_claude_credentials(), "SYNTHETIC-ACCESS-0001")

    def test_claude_json_with_bom_feeds_quota_fallback(self):
        now = time.time()
        body = json.dumps({"cachedUsageUtilization": {"utilization": {
            "five_hour": {"utilization": 5, "resets_at": _iso(now + 3600)},
            "seven_day": {"utilization": 33, "resets_at": _iso(now + 86400)}}}})
        os.environ["KANJO_CLAUDE_CONFIG"] = _write(self.path("claude.json"), body, bom=True)
        result = quota_fetch._claude_from_config(now)
        self.assertIsNotNone(result)
        self.assertEqual(result["weekly_used_percent"], 33.0)

    def test_claude_json_with_bom_feeds_subscriptions(self):
        now = datetime(2026, 7, 15, 12, tzinfo=timezone.utc)
        body = json.dumps({"oauthAccount": {"billingType": "stripe_subscription",
                                            "userRateLimitTier": "default_claude_max_5x"}})
        path = _write(self.path("claude-bom.json"), body, bom=True)
        out = subscriptions.subscriptions(claude_config=path, now=now.timestamp(), timezone_name="UTC")
        self.assertIn("claude", out)
        self.assertEqual(out["claude"]["plan"], "max_5x")

    def test_balances_config_with_bom(self):
        path = _write(self.path("deepseek.json"),
                      json.dumps({"deepseek": {"api_key": "SYNTHETIC-DS-0001"}}), bom=True)
        os.environ["KANJO_DEEPSEEK_CONFIG"] = path
        self.assertEqual(balances._load_deepseek_key(), "SYNTHETIC-DS-0001")


# -----------------------------------------------------------------------------
# 9. Extreme reset dates must not kill the ~/.claude.json fallback
# -----------------------------------------------------------------------------

# 9999-12-31T00:00:00Z plus one day is year 10000, which datetime cannot represent.
_YEAR_10000_TS = 253402300800.0 + 86400


class ExtremeDateTest(_IsolatedTest):
    def test_iso_utc_out_of_range_returns_none(self):
        self.assertIsNone(quota_claude_cache._iso_utc(_YEAR_10000_TS))
        self.assertIsNone(quota_claude_cache._iso_utc(1e20))

    def test_scan_skips_payload_with_year_10000_reset(self):
        cache_dir = self.path("cache")
        now = time.time()
        _write(os.path.join(cache_dir, "f_0001"), json.dumps({
            "five_hour": {"utilization": 10, "resets_at": _iso(now + 7200)},
            "seven_day": {"utilization": 40, "resets_at": "9999-12-31T23:59:59-05:00"}}))
        self.assertIsNone(quota_claude_cache.scan_claude_desktop_cache(now=now, cache_dir=cache_dir))

    def test_claude_json_fallback_still_used_after_extreme_cache_date(self):
        now = time.time()
        cache_dir = self.path("cache")
        _write(os.path.join(cache_dir, "f_0001"), json.dumps({
            "five_hour": {"utilization": 10, "resets_at": _iso(now + 7200)},
            "seven_day": {"utilization": 40, "resets_at": "9999-12-31T23:59:59-05:00"}}))
        body = json.dumps({"cachedUsageUtilization": {"utilization": {
            "five_hour": {"utilization": 5, "resets_at": _iso(now + 3600)},
            "seven_day": {"utilization": 33, "resets_at": _iso(now + 86400)}}}})
        os.environ["KANJO_CLAUDE_CACHE_DIR"] = cache_dir
        os.environ["KANJO_CLAUDE_CONFIG"] = _write(self.path("claude.json"), body)
        result = quota_fetch.fetch_claude_quota(now)
        self.assertIsNotNone(result)
        self.assertEqual(result["weekly_used_percent"], 33.0)


# -----------------------------------------------------------------------------
# 10. A malformed cache must not raise from get_cached_plan
# -----------------------------------------------------------------------------

class CachedPlanMalformedTest(_IsolatedTest):
    def _write_cache(self, providers):
        now = time.time()
        _write(quota_fetch.quota_cache_path(), json.dumps({
            "version": quota_fetch.CACHE_VERSION, "fetched_at": now, "providers": providers}))
        return now

    def test_providers_as_list_returns_none(self):
        now = self._write_cache([{"plan": "plus"}])
        self.assertIsNone(quota_fetch.get_cached_plan("codex", now=now))

    def test_providers_as_string_returns_none(self):
        now = self._write_cache("codex")
        self.assertIsNone(quota_fetch.get_cached_plan("codex", now=now))


# -----------------------------------------------------------------------------
# 11. agy installed as a .cmd shim
# -----------------------------------------------------------------------------

class AgyShimTest(_IsolatedTest):
    def test_cmd_shim_in_install_dir_is_found_on_windows(self):
        local = self.path("Local")
        shim = _write(os.path.join(local, "agy", "bin", "agy.cmd"), "@echo off\r\n")
        os.chmod(shim, 0o755)  # POSIX hosts running this test require the executable bit
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=local):
            self.assertEqual(quota_fetch._find_agy_executable(), shim)

    def test_cmd_shim_on_path_is_found_on_windows(self):
        bindir = os.path.join(self.path("tools"), "agy-bin")
        shim = _write(os.path.join(bindir, "agy.cmd"), "@echo off\r\n")
        os.chmod(shim, 0o755)
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=self.path("missing")), \
                mock.patch.dict(os.environ, {"PATH": bindir + os.pathsep + os.path.join(self.tmp, "none")}):
            self.assertEqual(quota_fetch._find_agy_executable(), shim)

    def test_relative_path_entries_are_ignored(self):
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=None), \
                mock.patch("shutil.which", return_value=None), \
                mock.patch.dict(os.environ, {"PATH": "relative-dir"}):
            self.assertIsNone(quota_fetch._find_agy_executable())

    @unittest.skipUnless(os.name == "nt", "runs a real .cmd shim through cmd.exe")
    def test_cmd_shim_runs_with_fixed_argument_list(self):
        local = self.path("Local dir")  # a space in the path exercises quoting
        bindir = os.path.join(local, "agy", "bin")
        args_file = os.path.join(bindir, "args.txt")
        shim_text = (
            "@echo off\r\n"
            "echo %* > \"%~dp0args.txt\"\r\n"
            "echo Gemini Models\tWeekly Limit Remaining\t75%%\t2099-01-07T00:00:00Z\r\n"
            "echo Gemini Models\tFive Hour Limit Remaining\t40%%\t2099-01-01T04:00:00Z\r\n"
        )
        _write(os.path.join(bindir, "agy.cmd"), shim_text)
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=local):
            result = quota_fetch._fetch_antigravity_cli_quota(time.time(), 10)
        with open(args_file, encoding="utf-8") as handle:
            self.assertEqual(handle.read().strip(), "-p /usage --output-format text")
        self.assertEqual(result["weekly_used_percent"], 25.0)

    def test_batch_command_line_quotes_the_path_and_refuses_unquotable_ones(self):
        command = quota_fetch._batch_command_line(r"C:\R&D\agy\bin\agy.cmd", quota_fetch.AGY_USAGE_ARGS)
        self.assertIn('"C:\\R&D\\agy\\bin\\agy.cmd" -p /usage --output-format text', command)
        self.assertTrue(command.endswith('"'))
        # cmd.exe expands %VAR% even inside quotes, so such a path must not be run.
        self.assertIsNone(quota_fetch._batch_command_line(r"C:\R%D\agy.cmd", quota_fetch.AGY_USAGE_ARGS))

    @unittest.skipUnless(os.name == "nt", "runs a real .cmd shim through cmd.exe")
    def test_cmd_shim_in_folder_with_ampersand_runs_the_shim(self):
        # "&" separates commands for cmd.exe. Without quotes, cmd runs "...\R" and then
        # "D\agy\bin\agy.cmd -p ..." as separate commands, so the shim never runs.
        local = self.path("R&D")  # no space: the path is passed to cmd.exe unquoted
        bindir = os.path.join(local, "agy", "bin")
        args_file = os.path.join(bindir, "args.txt")
        shim_text = (
            "@echo off\r\n"
            "echo %* > \"%~dp0args.txt\"\r\n"
            "echo Gemini Models\tWeekly Limit Remaining\t75%%\t2099-01-07T00:00:00Z\r\n"
            "echo Gemini Models\tFive Hour Limit Remaining\t40%%\t2099-01-01T04:00:00Z\r\n"
        )
        _write(os.path.join(bindir, "agy.cmd"), shim_text)
        with mock.patch("kanjo.winsupport.is_windows", return_value=True), \
                mock.patch("kanjo.winsupport.local_app_data", return_value=local):
            result = quota_fetch._fetch_antigravity_cli_quota(time.time(), 10)
        self.assertTrue(os.path.exists(args_file), "the shim itself did not run")
        with open(args_file, encoding="utf-8") as handle:
            self.assertEqual(handle.read().strip(), "-p /usage --output-format text")
        self.assertEqual(result["weekly_used_percent"], 25.0)


# -----------------------------------------------------------------------------
# Zstd CLI runs without a console window on Windows
# -----------------------------------------------------------------------------

class ZstdNoWindowTest(_IsolatedTest):
    def test_zstd_cli_call_hides_console_window(self):
        payload = b"\x28\xb5\x2f\xfd" + b"synthetic"
        with mock.patch.dict(sys.modules, {"zstandard": None}), \
                mock.patch("kanjo.quota_claude_cache.shutil.which", return_value=r"C:\synthetic\zstd.exe"), \
                mock.patch("kanjo.quota_claude_cache.subprocess.run",
                           return_value=mock.Mock(stdout=b"plain")) as run:
            self.assertEqual(quota_claude_cache._decompress_payload(payload), b"plain")
        self.assertEqual(run.call_count, 1)
        self.assertEqual(run.call_args.kwargs.get("creationflags"),
                         getattr(subprocess, "CREATE_NO_WINDOW", 0))


if __name__ == "__main__":
    unittest.main()
