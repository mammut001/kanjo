"""Tests for family report export and reporting command (CONTRACT.md section 13)."""

from http.server import HTTPServer, BaseHTTPRequestHandler
import io
import json
import os
import shutil
import sys
import tempfile
import threading
import unittest
from unittest import mock

# Add family-server to sys.path to import the real merged server validator
FAMILY_SERVER_DIR = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "family-server"))
if FAMILY_SERVER_DIR not in sys.path:
    sys.path.insert(0, FAMILY_SERVER_DIR)

from family_server.validation import validate_report_payload, check_privacy_backstop

from kanjo import cli, export, report_family
from tests.support import FIXTURE_DIRS


class FamilyReportExportTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-family-test-")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        os.makedirs(self.data_dir, exist_ok=True)
        os.makedirs(self.cache_dir, exist_ok=True)

        self.env = {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CLAUDE_DIR": FIXTURE_DIRS["claude"][0],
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
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _run_cli(self, *args, extra_env=None):
        out = io.StringIO()
        err = io.StringIO()
        env = dict(self.env)
        if extra_env:
            env.update(extra_env)
        with mock.patch.dict(os.environ, env), mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            code = cli.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_family_report_schema_and_server_validation(self):
        code, out, err = self._run_cli("export", "--family-report", "--member-label", "Alice (MacBook)")
        self.assertEqual(code, 0, err)
        doc = json.loads(out)

        # 1. Top-level schema
        self.assertEqual(doc["schema_version"], 1)
        self.assertEqual(doc["kind"], "kanjo-family-report")
        self.assertEqual(doc["member_label"], "Alice (MacBook)")
        self.assertIn("generated_at", doc)
        self.assertIn("timezone", doc)
        self.assertIn("generated_by", doc)
        self.assertIn("cost_note", doc)
        self.assertIn("plans", doc)
        self.assertIn("quota_windows", doc)
        self.assertIn("summary", doc)

        # 2. summary structure
        summary = doc["summary"]
        for key in ("all_time", "months", "weeks", "days"):
            self.assertIn(key, summary)
            self.assertIsInstance(summary[key], (dict if key == "all_time" else list))

        # Check days count <= 62
        self.assertLessEqual(len(summary["days"]), 62)
        for d in summary["days"]:
            self.assertIn("period", d)
            self.assertRegex(d["period"], r"^\d{4}-\d{2}-\d{2}$")
            self.assertEqual(d["first_day"], d["period"])
            self.assertEqual(d["last_day"], d["period"])
            self.assertIn("tokens", d)
            self.assertIn("cost_usd", d)
            self.assertIn("by_provider", d)
            self.assertIn("by_agent", d)
            self.assertIn("top_models", d)

        # 3. Check plans only contain agent -> plan_label
        for agent, plan_label in doc["plans"].items():
            self.assertIsInstance(agent, str)
            self.assertIsInstance(plan_label, str)

        # 4. Invariant checks
        problems = export.check_family_report_invariants(doc)
        self.assertEqual(problems, [], "Invariant violations: %s" % problems)

        # 5. Run the real server validator: validate_report_payload
        val_err = validate_report_payload(doc)
        self.assertIsNone(val_err, "family-server validator rejected payload: %s" % val_err)

        # 6. Run the real server privacy backstop check
        raw_bytes = out.encode("utf-8")
        privacy_err = check_privacy_backstop(raw_bytes)
        self.assertIsNone(privacy_err, "family-server privacy backstop failed: %s" % privacy_err)

    def test_quota_drops_unrecognized_account_data(self):
        from kanjo.config import Config
        quota = {"antigravity": {"weekly_used_percent": 42, "extra_windows": [
            {"title": "Claude", "user_email": "alice@example.com", "used_percent": 10}
        ]}}
        with mock.patch("kanjo.export.quota.quota_windows", return_value=quota):
            doc = export.build_family_report(config=Config(), dirs=FIXTURE_DIRS)
        self.assertNotIn("alice@example.com", json.dumps(doc))
        self.assertNotIn("user_email", json.dumps(doc))

    def test_legacy_cached_quota_is_not_reused(self):
        with tempfile.TemporaryDirectory() as cache:
            path = os.path.join(cache, "family-report-last.json")
            with open(path, "w") as f:
                json.dump({"fingerprint": "fixture", "scanned_at": 100,
                           "doc": {"quota_windows": {"antigravity": {"user_email": "alice@example.com"}}}}, f)
            self.assertIsNone(export.load_fast_family_report("fixture", directory=cache, now=101))

    def test_family_report_null_member_label_by_default(self):
        code, out, err = self._run_cli("export", "--family-report")
        self.assertEqual(code, 0, err)
        doc = json.loads(out)
        self.assertIsNone(doc["member_label"])

        # Must pass server validator
        self.assertIsNone(validate_report_payload(doc))
        self.assertIsNone(check_privacy_backstop(out.encode("utf-8")))

    def test_mutual_exclusion(self):
        # --family-report with --mobile
        code, _, err = self._run_cli("export", "--family-report", "--mobile")
        self.assertEqual(code, 2)
        self.assertIn("--family-report cannot be combined with --mobile or --public-summary", err)

        # --family-report with --public-summary
        code, _, err = self._run_cli("export", "--family-report", "--public-summary")
        self.assertEqual(code, 2)
        self.assertIn("--family-report cannot be combined with --mobile or --public-summary", err)

    def test_extra_windows_title_sanitization(self):
        # Mock quota.quota_windows to return extra_windows with a 'title' field
        mock_qw = {
            "antigravity": {
                "weekly_resets_at": "2026-11-14T12:00:00Z",
                "weekly_window_hours": 168,
                "weekly_used_percent": 15.0,
                "source": "live",
                "extra_windows": [
                    {"id": "3p-weekly", "title": "Claude/GPT Weekly", "used_percent": 20.0, "window_hours": 168}
                ]
            }
        }
        with mock.patch("kanjo.quota.quota_windows", return_value=mock_qw):
            doc = export.build_family_report()
            # 'title' key must have been renamed to 'label'
            ew = doc["quota_windows"]["antigravity"]["extra_windows"][0]
            self.assertNotIn("title", ew)
            self.assertEqual(ew.get("label"), "Claude/GPT Weekly")

            # Must strictly pass privacy backstop check and payload validation
            raw_bytes = json.dumps(doc, ensure_ascii=False).encode("utf-8")
            self.assertIsNone(check_privacy_backstop(raw_bytes))
            self.assertIsNone(validate_report_payload(doc))

    def test_family_report_days_max_62(self):
        from datetime import datetime, timezone
        from kanjo.sources.base import Message, Session
        # Create messages across 80 days
        base_ts = datetime(2026, 1, 1, 12, 0, 0, tzinfo=timezone.utc).timestamp()
        messages = []
        for i in range(80):
            ts = base_ts + i * 86400
            messages.append(Message(ts=ts, model="gemini-3.8-pro", input=100, output=100))
        sess = Session(id="sess-1", agent="antigravity", file="/fake", messages=messages)
        scan_res = export.ScanResult(sessions=[sess], failed_files=[], stats={})

        doc = export.build_family_report(scan_result=scan_res)
        days = doc["summary"]["days"]
        self.assertEqual(len(days), 62)
        # Verify it kept the latest 62 days
        expected_last_day = datetime.fromtimestamp(base_ts + 79 * 86400).strftime("%Y-%m-%d")
        expected_first_day = datetime.fromtimestamp(base_ts + (80 - 62) * 86400).strftime("%Y-%m-%d")
        self.assertEqual(days[-1]["period"], expected_last_day)
        self.assertEqual(days[0]["period"], expected_first_day)
        self.assertEqual(export.check_family_report_invariants(doc), [])

    def test_family_report_by_agent_models_sorted_and_capped(self):
        from datetime import datetime, timezone
        from kanjo.config import Config
        from kanjo.sources.base import Message, Session

        ts = datetime(2026, 11, 10, 12, 0, 0, tzinfo=timezone.utc).timestamp()
        # Claude uses 10 distinct models; verify sorted by tokens desc and capped at 8
        claude_msgs = [
            Message(ts=ts + i, model=f"claude-test-model-{i:02d}", input=(i + 1) * 100, output=50)
            for i in range(10)
        ]
        # Duplicate model usage should aggregate tokens rather than duplicating model names
        claude_msgs.append(Message(ts=ts + 20, model="claude-test-model-00", input=5000, output=500))

        codex_msgs = [
            Message(ts=ts, model="gpt-5.4", input=300, output=100),
            Message(ts=ts + 1, model="o3", input=900, output=100),
        ]
        scan_res = export.ScanResult(
            sessions=[
                Session(id="s-claude", agent="claude", file="/Users/alice/secret-project/log.jsonl", messages=claude_msgs),
                Session(id="s-codex", agent="codex", file="/Users/alice/secret-project/codex.jsonl", messages=codex_msgs),
            ],
            failed_files=[],
            stats={},
        )

        doc = export.build_family_report(config=Config(family_agents="all"), scan_result=scan_res)
        self.assertEqual(export.check_family_report_invariants(doc), [])
        self.assertIsNone(validate_report_payload(doc))
        raw_bytes = json.dumps(doc, ensure_ascii=False).encode("utf-8")
        self.assertIsNone(check_privacy_backstop(raw_bytes))
        self.assertNotIn("secret-project", raw_bytes.decode("utf-8"))

        for period in (
            doc["summary"]["all_time"],
            doc["summary"]["months"][0],
            doc["summary"]["weeks"][0],
            doc["summary"]["days"][0],
        ):
            by_agent = {a["agent"]: a for a in period["by_agent"]}
            self.assertIn("claude", by_agent)
            self.assertIn("codex", by_agent)

            claude_models = by_agent["claude"]["models"]
            self.assertEqual(len(claude_models), 8)
            self.assertEqual(len(claude_models), len(set(claude_models)))
            # model-00 got 150 + 5500 = 5650 tokens, followed by 09..03
            self.assertEqual(
                claude_models,
                [
                    "claude-test-model-00",
                    "claude-test-model-09",
                    "claude-test-model-08",
                    "claude-test-model-07",
                    "claude-test-model-06",
                    "claude-test-model-05",
                    "claude-test-model-04",
                    "claude-test-model-03",
                ],
            )
            self.assertEqual(by_agent["codex"]["models"], ["o3", "gpt-5.4"])


class MockFamilyServerHandler(BaseHTTPRequestHandler):
    received_requests = []
    response_status = 200
    response_body = {"status": "ok", "received_at": "2026-11-09T19:00:00Z"}

    def do_POST(self):
        content_length = int(self.headers.get("Content-Length", 0))
        body = self.rfile.read(content_length)
        auth = self.headers.get("Authorization", "")
        MockFamilyServerHandler.received_requests.append({
            "path": self.path,
            "auth": auth,
            "headers": dict(self.headers),
            "body": body,
        })
        self.send_response(MockFamilyServerHandler.response_status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.end_headers()
        self.wfile.write(json.dumps(MockFamilyServerHandler.response_body).encode("utf-8"))

    def log_message(self, format, *args):
        pass  # Suppress stdout logging during tests


class ReportFamilyCommandTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-family-cmd-test-")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        os.makedirs(self.data_dir, exist_ok=True)
        os.makedirs(self.cache_dir, exist_ok=True)

        self.env = {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CLAUDE_DIR": FIXTURE_DIRS["claude"][0],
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
        MockFamilyServerHandler.received_requests = []
        MockFamilyServerHandler.response_status = 200
        MockFamilyServerHandler.response_body = {"status": "ok", "received_at": "2026-11-09T19:00:00Z"}

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _run_cli(self, *args, extra_env=None):
        out = io.StringIO()
        err = io.StringIO()
        env = dict(self.env)
        if extra_env:
            env.update(extra_env)
        with mock.patch.dict(os.environ, env), mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            code = cli.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_refuse_when_token_unset(self):
        # KANJO_FAMILY_TOKEN is unset. On Windows the command also consults the
        # Credential Manager entry "KanjoFamilyReport"; that store is mocked to
        # empty so the test can never read a real credential or reach the network.
        with mock.patch.dict(os.environ), \
             mock.patch("kanjo.winsupport.cred_read", return_value=None):
            os.environ.pop("KANJO_FAMILY_TOKEN", None)
            code, out, _ = self._run_cli("report-family", "--url", "http://127.0.0.1:8788")
        self.assertEqual(code, 1)
        res = json.loads(out.strip())
        self.assertEqual(res["status"], "error")
        self.assertIn("KANJO_FAMILY_TOKEN", res["message"])

    def test_reject_insecure_or_non_local_http(self):
        # Insecure remote HTTP URL must be rejected
        code, out, _ = self._run_cli(
            "report-family", "--url", "http://usage.example.com",
            extra_env={"KANJO_FAMILY_TOKEN": "test-token-123"}
        )
        self.assertEqual(code, 1)
        res = json.loads(out.strip())
        self.assertEqual(res["status"], "error")
        self.assertIn("Invalid URL", res["message"])

        # Non-http scheme rejected
        code, out, _ = self._run_cli(
            "report-family", "--url", "ftp://127.0.0.1:8788",
            extra_env={"KANJO_FAMILY_TOKEN": "test-token-123"}
        )
        self.assertEqual(code, 1)
        res = json.loads(out.strip())
        self.assertEqual(res["status"], "error")

        # Public IPv4 HTTP rejected
        for public_url in ("http://8.8.8.8:8788", "http://1.1.1.1:8788"):
            code, out, _ = self._run_cli(
                "report-family", "--url", public_url,
                extra_env={"KANJO_FAMILY_TOKEN": "test-token-123"}
            )
            self.assertEqual(code, 1)
            res = json.loads(out.strip())
            self.assertEqual(res["status"], "error")
            self.assertIn("Invalid URL", res["message"])

    def test_unusable_token_is_not_repeated_in_the_error(self):
        for token in ("SECRETabc\nSECRETdef", "SECRET abc", "\u201cSECRETabc\u201d", "SECRET\x00abc"):
            # An environment variable cannot hold NUL, but the Windows credential store can.
            with self.subTest(token=token), mock.patch("os.environ.get", side_effect=lambda k, d=None: (
                    token if k == "KANJO_FAMILY_TOKEN" else d)), \
                    mock.patch("urllib.request.urlopen") as sent, \
                    mock.patch("sys.stdout", new_callable=io.StringIO) as out:
                args = mock.Mock(url="http://127.0.0.1:9")
                self.assertEqual(report_family.cmd_report_family(args), 1)
                sent.assert_not_called()
                self.assertIn("family token", json.loads(out.getvalue())["message"])
                self.assertNotIn("SECRET", out.getvalue())

    def test_a_redirect_is_not_reported_as_sent(self):
        import http.server
        import threading

        class Handler(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                self.rfile.read(int(self.headers["Content-Length"]))
                self.send_response(int(self.path.split("/")[1]))
                self.send_header("Location", "http://127.0.0.1:%d/elsewhere" % self.server.server_port)
                self.end_headers()

            def do_GET(self):
                self.send_response(200)
                self.end_headers()
                self.wfile.write(b'{"status": "ok"}')

            def log_message(self, *args):
                pass

        server = http.server.HTTPServer(("127.0.0.1", 0), Handler)
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        base = "http://127.0.0.1:%d" % server.server_port
        for status in (301, 302, 303, 307, 308):
            with self.subTest(status=status), mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
                code, out, _ = self._run_cli("report-family", "--url", "%s/%d" % (base, status),
                                             extra_env={"KANJO_FAMILY_TOKEN": "test-token-123"})
                self.assertEqual(code, 1)
                self.assertIn("redirects to %s," % base, json.loads(out)["message"])

    def test_reply_from_something_else_is_an_error(self):
        for body, ok in ((b"<html>Sign in</html>", False), (b"5", False), (b"[1]", False), (b"", True), (b"{}", True)):
            reply = mock.MagicMock()
            reply.__enter__.return_value.read.return_value = body
            with self.subTest(body=body), mock.patch("urllib.request.urlopen", return_value=reply), \
                    mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
                code, out, _ = self._run_cli(
                    "report-family", "--url", "http://127.0.0.1:9",
                    extra_env={"KANJO_FAMILY_TOKEN": "test-token-123"}
                )
                self.assertEqual(code, 0 if ok else 1)
                if not ok:
                    self.assertIn("did not come from a Kanjo family server", json.loads(out)["message"])

    def test_private_lan_and_tailscale_http_urls_policy(self):
        from kanjo.report_family import is_allowed_family_url, is_lan_http_url

        https_urls = [
            "https://usage.example.com",
            "https://192.168.1.10:8788",
            "https://mybox.tail1234.ts.net",
        ]
        for url in https_urls:
            ok, err = is_allowed_family_url(url)
            self.assertTrue(ok, f"expected allowed: {url} ({err})")
            self.assertIsNone(err)
            self.assertFalse(is_lan_http_url(url), f"expected not LAN HTTP: {url}")

        loopback_urls = [
            "http://localhost:8788",
            "http://127.0.0.1:8788",
            "http://127.0.1.1:8788",
            "http://[::1]:8788",
        ]
        for url in loopback_urls:
            ok, err = is_allowed_family_url(url)
            self.assertTrue(ok, f"expected allowed: {url} ({err})")
            self.assertIsNone(err)
            self.assertFalse(is_lan_http_url(url), f"expected loopback not LAN HTTP: {url}")

        lan_http_urls = [
            "http://10.0.0.5:8788",
            "http://172.16.0.1:8788",
            "http://172.31.255.254:8788",
            "http://192.168.1.10:8788",
            "http://100.64.0.1:8788",
            "http://100.127.255.254:8788",
            "http://[fe80::1]:8788",
            "http://[fc00::1]:8788",
            "http://[fd7a:115c:a1e0::1]:8788",
            "http://[::ffff:192.168.1.10]:8788",
            "http://nas.local:8788",
            "http://server.lan:8788",
            "http://kanjo.internal:8788",
            "http://usage.home.arpa:8788",
            "http://mybox.tail1234.ts.net:8788",
            "http://nas:8788",
            "http://homelab:8788",
            "http://kanjo-server:8788",
        ]
        for url in lan_http_urls:
            ok, err = is_allowed_family_url(url)
            self.assertTrue(ok, f"expected allowed LAN HTTP: {url} ({err})")
            self.assertIsNone(err)
            self.assertTrue(is_lan_http_url(url), f"expected LAN HTTP: {url}")

        rejected_urls = [
            "",
            "   ",
            "not-a-url",
            "http://",
            "https://",
            "ftp://192.168.1.10:8788",
            "file:///etc/passwd",
            "http://usage.example.com",
            "http://usage.example.com:8788",
            "http://8.8.8.8",
            "http://8.8.8.8:8788",
            "http://1.1.1.1:8788",
            "http://100.63.255.255:8788",
            "http://100.128.0.1:8788",
            "http://172.15.255.255:8788",
            "http://172.32.0.1:8788",
            "http://192.169.1.1:8788",
            "http://[2001:4860:4860::8888]:8788",
            "http://[::ffff:8.8.8.8]:8788",
            "http://134744072:8788",
            "http://0x08080808:8788",
            "http://.local:8788",
            "http://local.example.com:8788",
            "http://ts.net.evil.com:8788",
            "http://192.168.1.10:notaport",
        ]
        for url in rejected_urls:
            ok, err = is_allowed_family_url(url)
            self.assertFalse(ok, f"expected rejected: {url}")
            self.assertIsNotNone(err)
            self.assertFalse(is_lan_http_url(url), f"expected rejected not LAN HTTP: {url}")

    def test_report_family_accepts_private_lan_http_url(self):
        fake_resp = mock.MagicMock()
        fake_resp.__enter__.return_value = fake_resp
        fake_resp.read.return_value = json.dumps({"status": "ok", "received_at": "2026-11-09T19:00:00Z"}).encode("utf-8")

        with mock.patch("urllib.request.urlopen", return_value=fake_resp) as mock_open, \
             mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
            code, out, err = self._run_cli(
                "report-family", "--url", "http://192.168.1.10:8788",
                extra_env={"KANJO_FAMILY_TOKEN": "lan-token-123"},
            )
        self.assertEqual(code, 0, err)
        res = json.loads(out.strip())
        self.assertEqual(res["status"], "sent")
        req = mock_open.call_args[0][0]
        self.assertEqual(req.full_url, "http://192.168.1.10:8788/api/report")

    def test_report_family_strips_byte_order_mark_from_token(self):
        # A token stored from a PowerShell 5.1 pipe starts with U+FEFF; latin-1
        # header encoding would fail on it, so the header must carry the bare token.
        fake_resp = mock.MagicMock()
        fake_resp.__enter__.return_value = fake_resp
        fake_resp.read.return_value = json.dumps({"status": "ok", "received_at": "2026-11-09T19:00:00Z"}).encode("utf-8")

        with mock.patch("urllib.request.urlopen", return_value=fake_resp) as mock_open, \
             mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
            code, out, err = self._run_cli(
                "report-family", "--url", "http://192.168.1.10:8788",
                extra_env={"KANJO_FAMILY_TOKEN": "\ufeffbom-token-456"},
            )
        self.assertEqual(code, 0, err)
        req = mock_open.call_args[0][0]
        self.assertEqual(req.unredirected_hdrs["Authorization"], "Bearer bom-token-456")

    def test_no_network_sends_nothing_and_says_so(self):
        from kanjo.config import Config
        # Either switch is the user's promise that no request leaves the machine.
        for by_env, by_config in ((True, False), (False, True)):
            with self.subTest(env=by_env, config=by_config), \
                 mock.patch("kanjo.report_family.is_network_disabled", return_value=by_env), \
                 mock.patch("kanjo.report_family._config", return_value=Config(no_network=by_config)), \
                 mock.patch("urllib.request.urlopen") as mock_open:
                code, out, _ = self._run_cli(
                    "report-family", "--url", "https://usage.example.com",
                    extra_env={"KANJO_FAMILY_TOKEN": "test-token-123"},
                )
                self.assertEqual(code, 1)
                mock_open.assert_not_called()
                self.assertEqual(json.loads(out)["status"], "error")
                self.assertIn("no_network", json.loads(out)["message"])

    def test_successful_report_to_local_server(self):
        # Start ephemeral local HTTP server on 127.0.0.1
        server = HTTPServer(("127.0.0.1", 0), MockFamilyServerHandler)
        port = server.server_address[1]
        thread = threading.Thread(target=server.handle_request)
        thread.daemon = True
        thread.start()

        url = f"http://127.0.0.1:{port}"
        with mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
            code, out, err = self._run_cli(
                "report-family", "--url", url, "--member-label", "Bob (Mac mini)",
                extra_env={"KANJO_FAMILY_TOKEN": "secret-family-token-xyz"}
            )
        server.server_close()
        thread.join(timeout=2)

        self.assertEqual(code, 0, err)
        res = json.loads(out.strip())
        self.assertEqual(res, {"status": "sent", "received_at": "2026-11-09T19:00:00Z"})

        # Verify server received the request correctly
        self.assertEqual(len(MockFamilyServerHandler.received_requests), 1)
        req = MockFamilyServerHandler.received_requests[0]
        self.assertEqual(req["path"], "/api/report")
        self.assertEqual(req["auth"], "Bearer secret-family-token-xyz")

        payload = json.loads(req["body"].decode("utf-8"))
        self.assertEqual(payload["kind"], "kanjo-family-report")
        self.assertEqual(payload["member_label"], "Bob (Mac mini)")
        # Validate against family-server rules
        self.assertIsNone(validate_report_payload(payload))
        self.assertIsNone(check_privacy_backstop(req["body"]))

    def test_http_error_response_from_server(self):
        MockFamilyServerHandler.response_status = 401
        MockFamilyServerHandler.response_body = {"status": "error", "error": "Unauthorized"}

        server = HTTPServer(("127.0.0.1", 0), MockFamilyServerHandler)
        port = server.server_address[1]
        thread = threading.Thread(target=server.handle_request)
        thread.daemon = True
        thread.start()

        url = f"http://127.0.0.1:{port}"
        with mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
            code, out, _ = self._run_cli(
                "report-family", "--url", url,
                extra_env={"KANJO_FAMILY_TOKEN": "revoked-token"}
            )
        server.server_close()
        thread.join(timeout=2)

        self.assertEqual(code, 1)
        res = json.loads(out.strip())
        self.assertEqual(res["status"], "error")
        self.assertEqual(res["http_status"], 401)
        self.assertEqual(res["message"], "Unauthorized")


class TestFamilyReportScope(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-family-scope-test-")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        self.config_dir = os.path.join(self.tmp, "config")
        os.makedirs(self.data_dir, exist_ok=True)
        os.makedirs(self.cache_dir, exist_ok=True)
        os.makedirs(self.config_dir, exist_ok=True)

        self.env = {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CONFIG_DIR": self.config_dir,
            "KANJO_CLAUDE_DIR": FIXTURE_DIRS["claude"][0],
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
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _run_cli(self, *args, extra_env=None):
        out = io.StringIO()
        err = io.StringIO()
        env = dict(self.env)
        if extra_env:
            env.update(extra_env)
        with mock.patch.dict(os.environ, env), mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            code = cli.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_default_scope_and_plans_quota_filtering(self):
        # Configure subscriptions for both antigravity and claude
        self._run_cli("config", "set", "subscriptions.antigravity.plan", "google_ai_ultra")
        self._run_cli("config", "set", "subscriptions.claude.plan", "pro")

        code, out, err = self._run_cli("export", "--family-report", "--no-cache")
        self.assertEqual(code, 0, err)
        doc = json.loads(out)
        # Default scope: antigravity only, since is null
        self.assertEqual(doc.get("scope"), {"agents": ["antigravity"], "since": None, "accounts_filter": None})
        # plans must ONLY contain antigravity (claude is filtered out)
        self.assertEqual(doc.get("plans", {}), {"antigravity": "Google AI Ultra"})
        # quota_windows must not contain claude
        self.assertNotIn("claude", doc.get("quota_windows", {}))
        # All messages aggregated under by_agent must only be antigravity
        by_agent = doc["summary"]["all_time"]["by_agent"]
        agents = [a["agent"] for a in by_agent]
        self.assertEqual(agents, ["antigravity"])

    def test_scope_all_agents_includes_other_agents(self):
        # Configure subscriptions for both antigravity and claude
        self._run_cli("config", "set", "subscriptions.antigravity.plan", "google_ai_ultra")
        self._run_cli("config", "set", "subscriptions.claude.plan", "pro")
        # Configure family.agents = all
        code, _, err = self._run_cli("config", "set", "family.agents", "all")
        self.assertEqual(code, 0, err)

        code, out, err = self._run_cli("export", "--family-report", "--no-cache")
        self.assertEqual(code, 0, err)
        doc = json.loads(out)
        self.assertEqual(doc.get("scope"), {"agents": ["all"], "since": None, "accounts_filter": None})

        # When scope is all, both antigravity and claude plans appear
        self.assertIn("antigravity", doc.get("plans", {}))
        self.assertIn("claude", doc.get("plans", {}))

        by_agent = doc["summary"]["all_time"]["by_agent"]
        agents = [a["agent"] for a in by_agent]
        self.assertIn("antigravity", agents)
        self.assertIn("claude", agents)

    def test_filtering_by_since_boundary_condition(self):
        from kanjo.sources.base import Message, Session, local_zone
        from kanjo.config import Config
        from datetime import datetime
        # The same resolver the export uses for ``since``, so both agree even
        # when the IANA database is missing (fixed offset fallback).
        tz = local_zone()

        # Let since date be 2026-11-09 (midnight in local timezone)
        dt = datetime(2026, 11, 9, 0, 0, 0, tzinfo=tz)
        since_ts = dt.timestamp()

        # Session with 3 messages:
        # 1. exactly one second before since_ts -> excluded
        # 2. exactly at since_ts -> included
        # 3. one second after since_ts -> included
        s = Session(
            id="session-boundary",
            agent="antigravity",
            file="/dummy/path",
            started=since_ts - 1.0,
            ended=since_ts + 1.0,
            messages=[
                Message(ts=since_ts - 1.0, model="gemini-2.5-flash", input=100, output=50),
                Message(ts=since_ts, model="gemini-2.5-flash", input=200, output=100),
                Message(ts=since_ts + 1.0, model="gemini-2.5-flash", input=300, output=150),
            ],
        )
        scan_res = export.ScanResult(sessions=[s], failed_files=[], stats={})

        cfg = Config(family_since="2026-11-09", family_agents=["antigravity"])
        doc = export.build_family_report(config=cfg, scan_result=scan_res)

        self.assertEqual(doc["scope"], {"agents": ["antigravity"], "since": "2026-11-09", "accounts_filter": None})
        # Only messages 2 and 3 should be included:
        # input = 200 + 300 = 500
        # output = 100 + 150 = 250
        # total = 750
        tokens = doc["summary"]["all_time"]["tokens"]
        self.assertEqual(tokens["input"], 500)
        self.assertEqual(tokens["output"], 250)
        self.assertEqual(tokens["total"], 750)

    def test_fast_cache_invalidated_when_scope_changes(self):
        # 1. Run export with default scope (antigravity, since=None)
        code, out1, err = self._run_cli("export", "--family-report")
        self.assertEqual(code, 0, err)
        doc1 = json.loads(out1)
        self.assertEqual(doc1["scope"], {"agents": ["antigravity"], "since": None, "accounts_filter": None})

        # Verify fast cache file was created
        cache_file = os.path.join(self.cache_dir, "family-report-last.json")
        self.assertTrue(os.path.exists(cache_file))

        # 2. Change scope to since = 2026-11-09
        code, _, err = self._run_cli("config", "set", "family.since", "2026-11-09")
        self.assertEqual(code, 0, err)

        # 3. Export again without --no-cache (cache is used)
        code, out2, err = self._run_cli("export", "--family-report")
        self.assertEqual(code, 0, err)
        doc2 = json.loads(out2)
        # Must reflect the new scope, NOT stale cached doc1!
        self.assertEqual(doc2["scope"], {"agents": ["antigravity"], "since": "2026-11-09", "accounts_filter": None})

        # 4. Change scope to agents = all
        code, _, err = self._run_cli("config", "set", "family.agents", "all")
        self.assertEqual(code, 0, err)

        code, out3, err = self._run_cli("export", "--family-report")
        self.assertEqual(code, 0, err)
        doc3 = json.loads(out3)
        self.assertEqual(doc3["scope"], {"agents": ["all"], "since": "2026-11-09", "accounts_filter": None})

        # 5. Direct load_fast_family_report with wrong scope returns None
        fp = export.source_fingerprint(config=cli._config(type("Args", (), {"config": None})()))
        wrong_scope = {"agents": ["antigravity"], "since": "1999-01-01"}
        cached = export.load_fast_family_report(fp, directory=self.cache_dir, scope=wrong_scope)
        self.assertIsNone(cached)

    def test_scope_all_except_antigravity_and_cli_agents_override(self):
        self._run_cli("config", "set", "subscriptions.antigravity.plan", "google_ai_ultra")
        self._run_cli("config", "set", "subscriptions.claude.plan", "pro")
        code, _, err = self._run_cli("config", "set", "family.agents", "all,-antigravity")
        self.assertEqual(code, 0, err)

        code, out, err = self._run_cli("export", "--family-report")
        self.assertEqual(code, 0, err)
        doc = json.loads(out)
        self.assertEqual(doc["scope"], {"agents": ["all", "-antigravity"], "since": None, "accounts_filter": None})
        self.assertEqual(export.check_family_report_invariants(doc), [])
        self.assertIsNone(validate_report_payload(doc))
        self.assertNotIn("antigravity", doc.get("plans", {}))
        self.assertIn("claude", doc.get("plans", {}))
        self.assertNotIn("antigravity", doc.get("quota_windows", {}))
        agents = [a["agent"] for a in doc["summary"]["all_time"]["by_agent"]]
        self.assertNotIn("antigravity", agents)
        self.assertIn("claude", agents)

        # --agents CLI override bypasses cached scope and updates fast cache
        code, out2, err = self._run_cli("export", "--family-report", "--agents", "claude")
        self.assertEqual(code, 0, err)
        doc2 = json.loads(out2)
        self.assertEqual(doc2["scope"], {"agents": ["claude"], "since": None, "accounts_filter": None})
        self.assertEqual([a["agent"] for a in doc2["summary"]["all_time"]["by_agent"]], ["claude"])

        # Invalid --agents returns exit code 2
        code, _, err = self._run_cli("export", "--family-report", "--agents", "all,-unknown")
        self.assertEqual(code, 2)
        self.assertTrue(len(err) > 0)


class TestFamilyReportAccountsFilter(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-family-acct-test-")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        self.config_dir = os.path.join(self.tmp, "config")
        os.makedirs(self.data_dir, exist_ok=True)
        os.makedirs(self.cache_dir, exist_ok=True)
        os.makedirs(self.config_dir, exist_ok=True)

        self.env = {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CONFIG_DIR": self.config_dir,
            "KANJO_CLAUDE_DIR": FIXTURE_DIRS["claude"][0],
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
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _run_cli(self, *args, extra_env=None):
        out = io.StringIO()
        err = io.StringIO()
        env = dict(self.env)
        if extra_env:
            env.update(extra_env)
        with mock.patch.dict(os.environ, env), mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            code = cli.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_config_validation(self):
        from kanjo.config import _validate_family_accounts, ConfigError
        # Valid list
        res = _validate_family_accounts(["Alice@Gmail.com", "Bob@gmail.com"])
        self.assertEqual(res, ["alice@gmail.com", "bob@gmail.com"])

        # Valid string
        res = _validate_family_accounts("Alice@Gmail.com, Bob@gmail.com")
        self.assertEqual(res, ["alice@gmail.com", "bob@gmail.com"])

        # Invalid cases
        with self.assertRaises(ConfigError):
            _validate_family_accounts([])
        with self.assertRaises(ConfigError):
            _validate_family_accounts([""])
        with self.assertRaises(ConfigError):
            _validate_family_accounts([123])
        with self.assertRaises(ConfigError):
            _validate_family_accounts("")
        with self.assertRaises(ConfigError):
            _validate_family_accounts(None)

    def test_report_without_filter_identical_to_before(self):
        # Baseline export with no accounts filter
        code, out1, err = self._run_cli("export", "--family-report", "--no-cache")
        self.assertEqual(code, 0, err)
        doc1 = json.loads(out1)
        self.assertIsNone(doc1["scope"]["accounts_filter"])
        self.assertGreater(doc1["summary"]["all_time"]["tokens"]["total"], 0)

    def test_report_with_filter_counts_only_chosen_account_and_no_email_leak(self):
        from kanjo.sources.base import Message, Session
        from kanjo.config import Config

        # Antigravity session with 3 messages
        s_agy = Session(id="s-agy", agent="antigravity", file="/f1")
        s_agy.messages = [
            Message(ts=1000.0, model="gemini-2.5-flash", input=100, output=50, account="alice@gmail.com"),
            Message(ts=1010.0, model="gemini-2.5-flash", input=200, output=100, account="bob@gmail.com"),
            Message(ts=1020.0, model="gemini-2.5-flash", input=300, output=150, account=None),
        ]
        # Claude session with 1 message (should be unaffected if included in scope)
        s_claude = Session(id="s-claude", agent="claude", file="/f2")
        s_claude.messages = [
            Message(ts=1000.0, model="claude-3-5-sonnet", input=1000, output=500),
        ]
        scan_res = export.ScanResult(sessions=[s_agy, s_claude], failed_files=[], stats={})

        # Filter for Alice only, agents = all
        cfg = Config(family_agents="all", family_accounts=["alice@gmail.com"])
        doc = export.build_family_report(config=cfg, scan_result=scan_res)

        # scope.accounts_filter must be 1
        self.assertEqual(doc["scope"]["accounts_filter"], 1)

        # summary: all_time Antigravity should only have Alice's 100 input, 50 output
        # Claude should have 1000 input, 500 output
        tokens = doc["summary"]["all_time"]["tokens"]
        self.assertEqual(tokens["input"], 1100)
        self.assertEqual(tokens["output"], 550)
        self.assertEqual(tokens["total"], 1650)

        # Antigravity tokens alone
        agy_tokens = next(a for a in doc["summary"]["all_time"]["by_agent"] if a["agent"] == "antigravity")
        self.assertEqual(agy_tokens["tokens_total"], 150)

        # Privacy check: payload MUST NOT contain email address or forbidden keys
        raw_json = json.dumps(doc)
        self.assertNotIn("alice@gmail.com", raw_json)
        self.assertNotIn("bob@gmail.com", raw_json)
        self.assertNotIn("@gmail.com", raw_json)

        # Server validation & privacy backstop
        self.assertIsNone(validate_report_payload(doc))
        self.assertIsNone(check_privacy_backstop(raw_json.encode("utf-8")))

    def test_the_account_filter_leaves_the_public_summary_alone(self):
        from kanjo.config import Config
        from kanjo.sources.base import Message, Session

        agy = Session(id="s-agy", agent="antigravity", file="/f1")
        agy.messages = [Message(ts=1000.0 + i, model="gemini-2.5-flash", input=n, output=0, account=account)
                        for i, (n, account) in enumerate(((100, "alice@gmail.com"), (200, "bob@gmail.com"), (300, None)))]
        scan = export.ScanResult(sessions=[agy], failed_files=[], stats={})
        cfg = Config(family_accounts=["alice@gmail.com"])
        self.assertEqual(export.build_public_summary(config=cfg, scan_result=scan)["all_time"]["tokens"]["total"], 600)
        self.assertEqual(export.build_family_report(config=cfg, scan_result=scan)["summary"]["all_time"]["tokens"]["total"], 100)

    def test_a_member_label_with_an_email_is_still_accepted_by_the_server(self):
        for label, sent in (("kid@gmail.com", "kid-gmail.com"), ("Alice (MacBook)", "Alice (MacBook)"),
                            ("Mum @ home", "Mum @ home"), ("", None)):
            doc = export.build_family_report(scan_result=export.ScanResult(sessions=[], failed_files=[], stats={}),
                                             member_label=label)
            self.assertEqual(doc["member_label"], sent)
            self.assertIsNone(check_privacy_backstop(json.dumps(doc).encode("utf-8")))

    def test_cli_account_flag_overrides_config(self):
        from kanjo.sources.base import Message, Session

        s_agy = Session(id="s-agy", agent="antigravity", file="/f1")
        s_agy.messages = [
            Message(ts=1000.0, model="gemini-2.5-flash", input=100, output=50, account="alice@gmail.com"),
            Message(ts=1010.0, model="gemini-2.5-flash", input=200, output=100, account="bob@gmail.com"),
        ]
        scan_res = export.ScanResult(sessions=[s_agy], failed_files=[], stats={})

        # Set config to Alice
        self._run_cli("config", "set", "family.accounts", "alice@gmail.com")

        # Run with CLI flag overriding to Bob
        with mock.patch("kanjo.export.scan", return_value=scan_res):
            code, out, err = self._run_cli("export", "--family-report", "--no-cache", "--account", "bob@gmail.com")
            self.assertEqual(code, 0, err)
            doc = json.loads(out)

            self.assertEqual(doc["scope"]["accounts_filter"], 1)
            tokens = doc["summary"]["all_time"]["tokens"]
            # Only Bob's tokens (200 + 100 = 300) should be counted
            self.assertEqual(tokens["input"], 200)
            self.assertEqual(tokens["output"], 100)
            self.assertEqual(tokens["total"], 300)

    def test_quota_windows_antigravity_omitted_when_not_in_filter(self):
        from kanjo.config import Config

        cfg = Config(family_accounts=["alice@gmail.com"])
        scan_res = export.ScanResult(sessions=[], failed_files=[], stats={})

        # 1. Live account is bob (not in filter) -> antigravity omitted
        fake_qw = {
            "antigravity": {"weekly_resets_at": "2026-11-14T12:00:00Z", "source": "live", "email": "bob@gmail.com"},
            "claude": {"weekly_resets_at": "2026-11-14T12:00:00Z", "source": "live"},
        }
        with mock.patch("kanjo.quota.quota_windows", return_value=fake_qw):
            doc = export.build_family_report(config=cfg, scan_result=scan_res)
            self.assertNotIn("antigravity", doc["quota_windows"])

        # 2. Live account is alice (in filter) -> antigravity included
        fake_qw_alice = {
            "antigravity": {"weekly_resets_at": "2026-11-14T12:00:00Z", "source": "live", "email": "alice@gmail.com"},
        }
        with mock.patch("kanjo.quota.quota_windows", return_value=fake_qw_alice):
            doc = export.build_family_report(config=cfg, scan_result=scan_res)
            self.assertIn("antigravity", doc["quota_windows"])
            # Ensure email stripped from quota window
            self.assertNotIn("email", doc["quota_windows"]["antigravity"])

        # 3. No live email on entry, fallback to index.get_current_account()
        fake_qw_no_email = {
            "antigravity": {"weekly_resets_at": "2026-11-14T12:00:00Z", "source": "live"},
        }
        with mock.patch("kanjo.quota.quota_windows", return_value=fake_qw_no_email):
            with mock.patch("kanjo.antigravity_accounts.AntigravityAccountIndex.get_current_account", return_value="alice@gmail.com"):
                doc = export.build_family_report(config=cfg, scan_result=scan_res)
                self.assertIn("antigravity", doc["quota_windows"])

    def test_quota_windows_uses_live_fetch_email_over_log_index(self):
        from kanjo.config import Config

        cfg = Config(family_accounts=["kid@example.com"])
        scan_res = export.ScanResult(sessions=[], failed_files=[], stats={})
        live = {"antigravity": {"weekly_resets_at": "2099-11-14T12:00:00Z", "weekly_used_percent": 40.0,
                                "email": "other@example.com"}}
        with mock.patch("kanjo.quota_fetch.fetch_all_quotas", return_value=live), \
                mock.patch("kanjo.antigravity_accounts.AntigravityAccountIndex.get_current_account",
                           return_value="kid@example.com"):
            doc = export.build_family_report(config=cfg, scan_result=scan_res)
        self.assertNotIn("antigravity", doc["quota_windows"])

        live["antigravity"]["email"] = "Kid@Example.com"
        with mock.patch("kanjo.quota_fetch.fetch_all_quotas", return_value=live), \
                mock.patch("kanjo.antigravity_accounts.AntigravityAccountIndex.get_current_account",
                           return_value="other@example.com"):
            doc = export.build_family_report(config=cfg, scan_result=scan_res)
        self.assertIn("antigravity", doc["quota_windows"])
        self.assertNotIn("email", doc["quota_windows"]["antigravity"])
        self.assertNotIn("example.com", json.dumps(doc))

    def test_quota_windows_uses_cached_email_over_log_index(self):
        from kanjo.config import Config

        cfg = Config(family_accounts=["kid@example.com"])
        scan_res = export.ScanResult(sessions=[], failed_files=[], stats={})
        # quota_windows never carries the email; the reading it used is in the cache.
        cached_qw = {"antigravity": {"weekly_resets_at": "2099-11-14T12:00:00Z",
                                      "weekly_used_percent": 40.0, "source": "cache"}}
        cached_raw = {"antigravity": {"weekly_resets_at": "2099-11-14T12:00:00Z",
                                       "weekly_used_percent": 40.0, "email": "kid@example.com",
                                       "_source": "cache"}}
        with mock.patch("kanjo.quota.quota_windows", return_value=cached_qw), \
                mock.patch("kanjo.quota_fetch.fetch_all_quotas", return_value=cached_raw), \
                mock.patch("kanjo.antigravity_accounts.AntigravityAccountIndex.get_current_account",
                           return_value=None):
            doc = export.build_family_report(config=cfg, scan_result=scan_res)
        self.assertIn("antigravity", doc["quota_windows"])
        self.assertNotIn("example.com", json.dumps(doc))


class TestFamilyReportDevice(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-family-device-test-")
        self.data_dir = os.path.join(self.tmp, "data")
        self.cache_dir = os.path.join(self.tmp, "cache")
        self.config_dir = os.path.join(self.tmp, "config")
        os.makedirs(self.data_dir, exist_ok=True)
        os.makedirs(self.cache_dir, exist_ok=True)
        os.makedirs(self.config_dir, exist_ok=True)

        self.env = {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_CACHE_DIR": self.cache_dir,
            "KANJO_CONFIG_DIR": self.config_dir,
            "KANJO_CLAUDE_DIR": FIXTURE_DIRS["claude"][0],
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
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _run_cli(self, *args, extra_env=None):
        out = io.StringIO()
        err = io.StringIO()
        env = dict(self.env)
        if extra_env:
            env.update(extra_env)
        with mock.patch.dict(os.environ, env), mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            code = cli.main(list(args))
        return code, out.getvalue(), err.getvalue()

    def test_device_id_stability_and_uniqueness(self):
        from kanjo import device

        with mock.patch("kanjo.device._machine_id", return_value="MACHINE-UUID-1111"), \
             mock.patch("kanjo.device._os_username", return_value="alice_user"):
            id1 = device.resolve_device_id()
            id2 = device.resolve_device_id()
        self.assertEqual(id1, id2)
        self.assertRegex(id1, r"^[0-9a-f]{16}$")

        with mock.patch("kanjo.device._machine_id", return_value="MACHINE-UUID-1111"), \
             mock.patch("kanjo.device._os_username", return_value="bob_user"):
            id_diff_user = device.resolve_device_id()
        self.assertNotEqual(id1, id_diff_user)

        with mock.patch("kanjo.device._machine_id", return_value="MACHINE-UUID-2222"), \
             mock.patch("kanjo.device._os_username", return_value="alice_user"):
            id_diff_machine = device.resolve_device_id()
        self.assertNotEqual(id1, id_diff_machine)

    def test_device_id_platform_readers(self):
        from kanjo import device

        # macOS ioreg
        fake_proc = mock.Mock(
            returncode=0,
            stdout='    |   "IOPlatformUUID" = "A1B2C3D4-E5F6-7890-ABCD-EF1234567890"\n',
        )
        with mock.patch("kanjo.device.device_os", return_value="macos"), \
             mock.patch("subprocess.run", return_value=fake_proc) as mock_run:
            mid = device._machine_id()
            self.assertEqual(mid, "A1B2C3D4-E5F6-7890-ABCD-EF1234567890")
            self.assertEqual(mock_run.call_args.kwargs.get("timeout"), 5)

        # Linux /etc/machine-id then /var/lib/dbus/machine-id
        etc_path = os.path.join(self.tmp, "etc_machine_id")
        dbus_path = os.path.join(self.tmp, "dbus_machine_id")
        with open(dbus_path, "w", encoding="utf-8") as f:
            f.write("dbus-mid-999\n")
        orig_open = open

        def fake_open(p, *a, **kw):
            if p == "/etc/machine-id":
                return orig_open(etc_path, *a, **kw)
            if p == "/var/lib/dbus/machine-id":
                return orig_open(dbus_path, *a, **kw)
            return orig_open(p, *a, **kw)

        with mock.patch("kanjo.device.device_os", return_value="linux"), \
             mock.patch("builtins.open", side_effect=fake_open):
            self.assertEqual(device._machine_id(), "dbus-mid-999")
            with orig_open(etc_path, "w", encoding="utf-8") as f:
                f.write("etc-mid-111\n")
            self.assertEqual(device._machine_id(), "etc-mid-111")

        # Windows winreg
        fake_key = mock.MagicMock()
        fake_key.__enter__.return_value = fake_key
        fake_winreg = mock.MagicMock()
        fake_winreg.HKEY_LOCAL_MACHINE = 1
        fake_winreg.OpenKey.return_value = fake_key
        fake_winreg.QueryValueEx.return_value = ("win-guid-777", 1)
        with mock.patch("kanjo.device.device_os", return_value="windows"), \
             mock.patch.dict(sys.modules, {"winreg": fake_winreg}):
            self.assertEqual(device._machine_id(), "win-guid-777")

    def test_fallback_device_id_created_once_and_reused(self):
        from kanjo import device

        fallback_file = os.path.join(self.config_dir, "device-id")
        self.assertFalse(os.path.exists(fallback_file))

        with mock.patch.dict(os.environ, self.env), \
             mock.patch("kanjo.device._machine_id", return_value=None):
            id1 = device.resolve_device_id()
            self.assertRegex(id1, r"^[0-9a-f]{16}$")
            self.assertTrue(os.path.exists(fallback_file))
            with open(fallback_file, "r", encoding="utf-8") as f:
                self.assertEqual(f.read().strip(), id1)

            id2 = device.resolve_device_id()
            self.assertEqual(id1, id2)

    def test_raw_machine_id_and_username_never_in_payload(self):
        raw_mid = "SECRET-HW-UUID-99887766"
        raw_user = "secret_os_user_xyz"
        with mock.patch("kanjo.device._machine_id", return_value=raw_mid), \
             mock.patch("kanjo.device._os_username", return_value=raw_user):
            code, out, err = self._run_cli("export", "--family-report", "--no-cache")
        self.assertEqual(code, 0, err)
        self.assertNotIn(raw_mid, out)
        self.assertNotIn(raw_user, out)
        doc = json.loads(out)
        self.assertRegex(doc["device"]["id"], r"^[0-9a-f]{16}$")
        self.assertIn(doc["device"]["os"], ("macos", "linux", "windows"))
        self.assertIsNone(validate_report_payload(doc))
        self.assertIsNone(check_privacy_backstop(out.encode("utf-8")))

    def test_device_name_sources_and_sanitization(self):
        # 1. Default short hostname (stripped at first dot)
        with mock.patch("socket.gethostname", return_value="macbook-pro.local"), \
             mock.patch("kanjo.device._machine_id", return_value="mid-1"), \
             mock.patch("kanjo.device._os_username", return_value="u1"):
            code, out, err = self._run_cli("export", "--family-report", "--no-cache")
            self.assertEqual(code, 0, err)
            doc = json.loads(out)
            self.assertEqual(doc["device"]["name"], "macbook-pro")

        # 2. Config family.device_name
        code, _, err = self._run_cli("config", "set", "family.device_name", "Home Studio")
        self.assertEqual(code, 0, err)
        with mock.patch("kanjo.device._machine_id", return_value="mid-1"), \
             mock.patch("kanjo.device._os_username", return_value="u1"):
            code, out, err = self._run_cli("export", "--family-report", "--no-cache")
            self.assertEqual(code, 0, err)
            doc = json.loads(out)
            self.assertEqual(doc["device"]["name"], "Home Studio")

        # 3. --device-name overrides config, sanitizes '@' and trims to 40 chars
        long_at_name = "alice@example.com-" + ("x" * 40)
        MockFamilyServerHandler.received_requests = []
        MockFamilyServerHandler.response_status = 200
        MockFamilyServerHandler.response_body = {"status": "ok", "received_at": "2026-11-09T19:00:00Z"}
        server = HTTPServer(("127.0.0.1", 0), MockFamilyServerHandler)
        port = server.server_address[1]
        thread = threading.Thread(target=server.handle_request)
        thread.daemon = True
        thread.start()
        try:
            with mock.patch("kanjo.device._machine_id", return_value="mid-1"), \
                 mock.patch("kanjo.device._os_username", return_value="u1"), \
                 mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
                code, out, err = self._run_cli(
                    "report-family",
                    "--url", f"http://127.0.0.1:{port}",
                    "--device-name", long_at_name,
                    "--no-cache",
                    extra_env={"KANJO_FAMILY_TOKEN": "tok-123"},
                )
        finally:
            server.server_close()
            thread.join(timeout=2)
        self.assertEqual(code, 0, err)
        req_body = MockFamilyServerHandler.received_requests[0]["body"]
        sent_doc = json.loads(req_body.decode("utf-8"))
        dev_name = sent_doc["device"]["name"]
        self.assertNotIn("@", dev_name)
        self.assertLessEqual(len(dev_name), 40)
        self.assertTrue(dev_name.startswith("alice-example.com-"))
        self.assertIsNone(validate_report_payload(sent_doc))
        self.assertIsNone(check_privacy_backstop(req_body))

    def test_fast_cache_invalidated_when_device_changes(self):
        with mock.patch("kanjo.device._machine_id", return_value="mid-1"), \
             mock.patch("kanjo.device._os_username", return_value="u1"):
            code, out1, err = self._run_cli("export", "--family-report", "--device-name", "Box A")
            self.assertEqual(code, 0, err)
            doc1 = json.loads(out1)
            self.assertEqual(doc1["device"]["name"], "Box A")

            # Change device name -> cache must miss and return updated device
            code, out2, err = self._run_cli("export", "--family-report", "--device-name", "Box B")
            self.assertEqual(code, 0, err)
            doc2 = json.loads(out2)
            self.assertEqual(doc2["device"]["name"], "Box B")

        # Change device id -> cache must miss and return updated id
        with mock.patch("kanjo.device._machine_id", return_value="mid-2"), \
             mock.patch("kanjo.device._os_username", return_value="u1"):
            code, out3, err = self._run_cli("export", "--family-report", "--device-name", "Box B")
            self.assertEqual(code, 0, err)
            doc3 = json.loads(out3)
            self.assertNotEqual(doc3["device"]["id"], doc2["device"]["id"])

    def test_report_family_cli_agents_flag_and_fast_cache(self):
        for agents_spec, expected in (("all,-antigravity", ["all", "-antigravity"]), ("claude", ["claude"])):
            MockFamilyServerHandler.received_requests = []
            MockFamilyServerHandler.response_status = 200
            MockFamilyServerHandler.response_body = {"status": "ok", "received_at": "2026-11-09T19:00:00Z"}
            server = HTTPServer(("127.0.0.1", 0), MockFamilyServerHandler)
            port = server.server_address[1]
            thread = threading.Thread(target=server.handle_request)
            thread.daemon = True
            thread.start()
            try:
                with mock.patch("kanjo.device._machine_id", return_value="mid-1"), \
                     mock.patch("kanjo.device._os_username", return_value="u1"), \
                     mock.patch("kanjo.report_family.is_network_disabled", return_value=False):
                    code, out, err = self._run_cli(
                        "report-family",
                        "--url", f"http://127.0.0.1:{port}",
                        "--agents", agents_spec,
                        extra_env={"KANJO_FAMILY_TOKEN": "tok-123"},
                    )
            finally:
                server.server_close()
                thread.join(timeout=2)
            self.assertEqual(code, 0, err)
            req_body = MockFamilyServerHandler.received_requests[0]["body"]
            sent_doc = json.loads(req_body.decode("utf-8"))
            self.assertEqual(sent_doc["scope"]["agents"], expected)
            self.assertIsNone(validate_report_payload(sent_doc))
            self.assertIsNone(check_privacy_backstop(req_body))


if __name__ == "__main__":
    unittest.main()

class TestReportRedirects(unittest.TestCase):
    def test_authorization_is_not_forwarded_on_redirect(self):
        from kanjo.report_family import _report_request
        import urllib.request
        request = _report_request('https://family.example/api/report', b'{}', 'secret')
        redirected = urllib.request.HTTPRedirectHandler().redirect_request(
            request, None, 302, 'Found', {}, 'https://other.example/')
        self.assertNotIn('Authorization', redirected.headers)
        self.assertNotIn('Authorization', redirected.unredirected_hdrs)
