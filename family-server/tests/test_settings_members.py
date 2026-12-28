"""Tests for Web /settings member & token management, empty-state onboarding,
and `python -m family_server init` CLI.
"""

import io
import json
import os
import re
import stat
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from datetime import datetime, timezone
import urllib.error
import urllib.parse
import urllib.request

from family_server import __main__ as cli_main
from family_server import dashboard, db, pages_view
from family_server.server import start_servers, stop_servers
from family_server.validation import validate_serve_env

NOW = datetime(2026, 11, 21, 17, 0, tzinfo=timezone.utc)
EXPECTED_CSP = (
    "default-src 'self'; "
    "script-src 'self' https://apis.google.com https://www.gstatic.com; "
    "connect-src 'self' https://identitytoolkit.googleapis.com https://securetoken.googleapis.com https://www.googleapis.com; "
    "frame-src https://example-family.firebaseapp.com; "
    "img-src 'self' data: https://lh3.googleusercontent.com; "
    "style-src 'self' 'unsafe-inline'; "
    "base-uri 'none'; "
    "form-action 'self'; "
    "frame-ancestors 'none'"
)
TIGHT_CSP = dashboard.TIGHT_CSP


def _http_request(url: str, method: str = "GET", data: bytes = None, headers: dict = None):
    req = urllib.request.Request(url, data=data, headers=headers or {}, method=method)

    class NoRedirectHandler(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, headers, newurl):
            return None

    opener = urllib.request.build_opener(NoRedirectHandler)
    try:
        with opener.open(req) as resp:
            return resp.status, resp.read(), resp.headers
    except urllib.error.HTTPError as e:
        return e.code, e.read(), e.headers


def _extract_token(html_body: str) -> str:
    m = re.search(r'<input[^>]*class="token-output"[^>]*value="([^"]+)"', html_body)
    if not m:
        raise AssertionError("Could not find token-output input in settings HTML")
    return m.group(1)


def _parse_env_file(path: str) -> dict:
    out = {}
    with open(path, encoding="utf-8") as fh:
        for line in fh:
            s = line.strip()
            if not s or s.startswith("#") or "=" not in s:
                continue
            k, v = s.split("=", 1)
            out[k.strip()] = v.strip()
    return out


class TestSettingsMembersGoogleMode(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), "rb") as fh:
            cls.valid_report = fh.read()

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "members_google.db")
        db.init_db(self.db_path)
        with db.get_connection(self.db_path) as conn:
            self.admin_session = db.create_session(conn, "admin@example.com")
            self.other_session = db.create_session(conn, "viewer@example.com")

        self.api, self.dash, self.api_port, self.dash_port = start_servers(
            db_path=self.db_path,
            api_port=0,
            dashboard_port=0,
            firebase_config={
                "apiKey": "k",
                "authDomain": "example-family.firebaseapp.com",
                "projectId": "example-family",
            },
            project_id="example-family",
            admin_emails={"admin@example.com"},
            public_origin="https://usage.example.com",
            auth_mode="google",
        )

    def tearDown(self):
        stop_servers(self.api, self.dash)
        self.tmp.cleanup()

    def _admin_headers(self, csrf: bool = True) -> dict:
        hdrs = {"Cookie": f"__Host-family_session={self.admin_session}"}
        if csrf:
            hdrs["Origin"] = "https://usage.example.com"
        return hdrs

    def _report_with_token(self, token: str) -> int:
        st, _, _ = _http_request(
            f"http://127.0.0.1:{self.api_port}/api/report",
            method="POST",
            data=self.valid_report,
            headers={
                "Content-Type": "application/json",
                "Authorization": f"Bearer {token}",
            },
        )
        return st

    def test_add_rotate_revoke_member_lifecycle_and_api_report(self):
        # 1. GET /settings shows empty member state + external settings.js + intact CSP
        st, body, hdrs = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings",
            headers=self._admin_headers(csrf=False),
        )
        self.assertEqual(st, 200)
        self.assertEqual(hdrs.get("Content-Security-Policy"), EXPECTED_CSP)
        html_str = body.decode("utf-8")
        self.assertIn("成员与上报令牌", html_str)
        self.assertIn("尚未添加任何成员", html_str)
        self.assertRegex(html_str, r'<script src="/static/settings\.js\?v=[0-9a-f]{12}" defer></script>')
        self.assertNotIn("<script>", html_str)

        # 2. POST /settings/members/add returns 200 with raw token once & no-store/no-cache
        with self.assertLogs("family_server.dashboard", level="INFO") as logs:
            st, body, hdrs = _http_request(
                f"http://127.0.0.1:{self.dash_port}/settings/members/add",
                method="POST",
                data=urllib.parse.urlencode({"name": "Alice"}).encode("utf-8"),
                headers={
                    **self._admin_headers(),
                    "Content-Type": "application/x-www-form-urlencoded",
                },
            )
        self.assertEqual(st, 200)
        self.assertEqual(hdrs.get("Cache-Control"), "no-store")
        self.assertEqual(hdrs.get("Pragma"), "no-cache")
        self.assertEqual(hdrs.get("Content-Security-Policy"), EXPECTED_CSP)
        html_str = body.decode("utf-8")
        self.assertIn("此令牌仅显示一次", html_str)
        self.assertIn("https://usage.example.com", html_str)
        self.assertIn("install-family-linux.sh", html_str)
        self.assertIn("install-family-windows.ps1", html_str)
        token1 = _extract_token(html_str)
        self.assertGreaterEqual(len(token1), 32)
        # Raw token must NEVER appear in server logs
        self.assertNotIn(token1, "\n".join(logs.output))

        # Token authenticates on :8788 /api/report
        self.assertEqual(self._report_with_token(token1), 200)

        # Subsequent GET /settings must NOT display the raw token again, and shows 1 device
        st, body, _ = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings",
            headers=self._admin_headers(csrf=False),
        )
        self.assertEqual(st, 200)
        html_after = body.decode("utf-8")
        self.assertNotIn(token1, html_after)
        self.assertIn("Alice", html_after)
        self.assertIn("1 台", html_after)

        # 3. Duplicate member name returns 400 friendly inline error (not 500)
        st, body, _ = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings/members/add",
            method="POST",
            data=urllib.parse.urlencode({"name": "Alice"}).encode("utf-8"),
            headers={
                **self._admin_headers(),
                "Content-Type": "application/x-www-form-urlencoded",
            },
        )
        self.assertEqual(st, 400)
        self.assertIn("已存在", body.decode("utf-8"))
        self.assertIn('value="Alice" placeholder', body.decode("utf-8"))  # to correct, not to type again

        st, body, _ = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings/members/add",
            method="POST",
            data=urllib.parse.urlencode({"name": '"><b>' + "x" * 64}).encode("utf-8"),
            headers={
                **self._admin_headers(),
                "Content-Type": "application/x-www-form-urlencoded",
            },
        )
        self.assertEqual(st, 400)
        self.assertIn('value="&quot;&gt;&lt;b&gt;xxx', body.decode("utf-8"))

        # Invalid names (empty, too long, control chars) rejected with 400
        for bad_name in ("", "   ", "A" * 65, "Bad\nName", "Bad\x00Name"):
            st, body, _ = _http_request(
                f"http://127.0.0.1:{self.dash_port}/settings/members/add",
                method="POST",
                data=urllib.parse.urlencode({"name": bad_name}).encode("utf-8"),
                headers={
                    **self._admin_headers(),
                    "Content-Type": "application/x-www-form-urlencoded",
                },
            )
            self.assertEqual(st, 400, f"Expected 400 for {bad_name!r}")

        with db.get_connection(self.db_path) as conn:
            alice = db.get_member_by_name(conn, "Alice")
            alice_id = alice["id"]

        # 4. Rotate member token: new token works, old token rejected
        with self.assertLogs("family_server.dashboard", level="INFO") as logs:
            st, body, hdrs = _http_request(
                f"http://127.0.0.1:{self.dash_port}/settings/members/rotate",
                method="POST",
                data=urllib.parse.urlencode({"member_id": str(alice_id)}).encode("utf-8"),
                headers={
                    **self._admin_headers(),
                    "Content-Type": "application/x-www-form-urlencoded",
                },
            )
        self.assertEqual(st, 200)
        self.assertEqual(hdrs.get("Cache-Control"), "no-store")
        self.assertEqual(hdrs.get("Pragma"), "no-cache")
        html_rot = body.decode("utf-8")
        self.assertIn("轮换上报令牌", html_rot)
        token2 = _extract_token(html_rot)
        self.assertNotEqual(token2, token1)
        self.assertNotIn(token2, "\n".join(logs.output))
        self.assertEqual(self._report_with_token(token1), 401)
        self.assertEqual(self._report_with_token(token2), 200)

        # 5. Revoke member: 303 redirect to /settings?member_msg=revoked, token rejected
        st, _, hdrs = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings/members/revoke",
            method="POST",
            data=urllib.parse.urlencode({"member_id": str(alice_id)}).encode("utf-8"),
            headers={
                **self._admin_headers(),
                "Content-Type": "application/x-www-form-urlencoded",
            },
        )
        self.assertEqual(st, 303)
        self.assertEqual(hdrs.get("Location"), "/settings?member_msg=revoked")
        self.assertEqual(self._report_with_token(token2), 401)

        # Following redirect shows notice & revoked status
        st, body, _ = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings?member_msg=revoked",
            headers=self._admin_headers(csrf=False),
        )
        self.assertEqual(st, 200)
        html_rev = body.decode("utf-8")
        self.assertIn("已撤销该成员的上报令牌", html_rev)
        self.assertIn("status-revoked", html_rev)

        # Rotating a revoked member returns 400
        st, body, _ = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings/members/rotate",
            method="POST",
            data=urllib.parse.urlencode({"member_id": str(alice_id)}).encode("utf-8"),
            headers={
                **self._admin_headers(),
                "Content-Type": "application/x-www-form-urlencoded",
            },
        )
        self.assertEqual(st, 400)
        self.assertIn("无法轮换令牌", body.decode("utf-8"))

    def test_csrf_and_auth_enforcement_on_all_member_routes(self):
        routes = (
            ("/settings/members/add", {"name": "Bob"}),
            ("/settings/members/rotate", {"member_id": "1"}),
            ("/settings/members/revoke", {"member_id": "1"}),
        )
        for path, payload in routes:
            encoded = urllib.parse.urlencode(payload).encode("utf-8")
            with self.subTest(path=path):
                # Missing CSRF -> 403
                st, _, _ = _http_request(
                    f"http://127.0.0.1:{self.dash_port}{path}",
                    method="POST",
                    data=encoded,
                    headers={
                        "Cookie": f"__Host-family_session={self.admin_session}",
                        "Content-Type": "application/x-www-form-urlencoded",
                    },
                )
                self.assertEqual(st, 403)

                # Bad Origin -> 403
                st, _, _ = _http_request(
                    f"http://127.0.0.1:{self.dash_port}{path}",
                    method="POST",
                    data=encoded,
                    headers={
                        "Cookie": f"__Host-family_session={self.admin_session}",
                        "Origin": "https://evil.example.com",
                        "Content-Type": "application/x-www-form-urlencoded",
                    },
                )
                self.assertEqual(st, 403)

                # Unauthenticated (valid CSRF) -> 302 /login
                st, _, hdrs = _http_request(
                    f"http://127.0.0.1:{self.dash_port}{path}",
                    method="POST",
                    data=encoded,
                    headers={
                        "Origin": "https://usage.example.com",
                        "Content-Type": "application/x-www-form-urlencoded",
                    },
                )
                self.assertEqual(st, 302)
                self.assertEqual(hdrs.get("Location"), "/login")

                # Non-admin Google user -> 302 /login (session revoked by _get_current_session)
                st, _, _ = _http_request(
                    f"http://127.0.0.1:{self.dash_port}{path}",
                    method="POST",
                    data=encoded,
                    headers={
                        "Cookie": f"__Host-family_session={self.other_session}",
                        "Origin": "https://usage.example.com",
                        "Content-Type": "application/x-www-form-urlencoded",
                    },
                )
                self.assertIn(st, (302, 403))

    def test_hostile_member_name_escaped_and_settings_js_served_safely(self):
        hostile = '</script><img src=x onerror=alert(1)>'
        st, body, _ = _http_request(
            f"http://127.0.0.1:{self.dash_port}/settings/members/add",
            method="POST",
            data=urllib.parse.urlencode({"name": hostile}).encode("utf-8"),
            headers={
                **self._admin_headers(),
                "Content-Type": "application/x-www-form-urlencoded",
            },
        )
        self.assertEqual(st, 200)
        html_str = body.decode("utf-8")
        self.assertNotIn(hostile, html_str)
        self.assertNotIn("<img", html_str)
        self.assertIn("&lt;/script&gt;&lt;img src=x onerror=alert(1)&gt;", html_str)
        scripts = re.findall(r"<script[^>]*>", html_str)
        self.assertEqual(len(scripts), 1)
        self.assertRegex(scripts[0], r'^<script src="/static/settings\.js\?v=[0-9a-f]{12}" defer>$')

        st, js_bytes, hdrs = _http_request(f"http://127.0.0.1:{self.dash_port}/static/settings.js")
        self.assertEqual(st, 200)
        self.assertEqual(hdrs.get("Content-Type"), "application/javascript; charset=utf-8")
        self.assertEqual(hdrs.get("X-Content-Type-Options"), "nosniff")
        js_src = js_bytes.decode("utf-8")
        self.assertNotIn("innerHTML", js_src)
        self.assertNotIn("eval(", js_src)
        self.assertIn("data-copy-text", js_src)
        self.assertIn("data-confirm", js_src)


class TestSettingsMembersTokenAndNoneModes(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), "rb") as fh:
            cls.valid_report = fh.read()

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "members_modes.db")
        db.init_db(self.db_path)

    def tearDown(self):
        self.tmp.cleanup()

    def test_token_mode_member_management_and_lan_report_url_rewrite(self):
        dash_token = "intranet-secret-token-2026"
        api, dash, api_port, dash_port = start_servers(
            db_path=self.db_path,
            api_port=0,
            dashboard_port=0,
            auth_mode="token",
            dashboard_tokens=[dash_token],
        )
        try:
            # Login page includes FAMILY_DASHBOARD_TOKEN & init hint
            st, body, hdrs = _http_request(f"http://127.0.0.1:{dash_port}/login")
            self.assertEqual(st, 200)
            self.assertEqual(hdrs.get("Content-Security-Policy"), TIGHT_CSP)
            login_html = body.decode("utf-8")
            self.assertIn("FAMILY_DASHBOARD_TOKEN", login_html)
            self.assertIn("python -m family_server init", login_html)

            # Establish token session
            st, _, hdrs = _http_request(
                f"http://127.0.0.1:{dash_port}/auth/session",
                method="POST",
                data=json.dumps({"token": dash_token}).encode("utf-8"),
                headers={"Content-Type": "application/json", "Sec-Fetch-Site": "same-origin"},
            )
            self.assertEqual(st, 200)
            cookie = hdrs.get("Set-Cookie", "").split(";")[0]
            self.assertTrue(cookie.startswith("family_session="))

            # Add member with Host: 192.168.1.50:8787 -> report_url rewrites :8787 to :8788
            st, body, hdrs = _http_request(
                f"http://127.0.0.1:{dash_port}/settings/members/add",
                method="POST",
                data=urllib.parse.urlencode({"name": "Dad"}).encode("utf-8"),
                headers={
                    "Cookie": cookie,
                    "Host": "192.168.1.50:8787",
                    "Origin": "http://192.168.1.50:8787",
                    "Content-Type": "application/x-www-form-urlencoded",
                },
            )
            self.assertEqual(st, 200)
            self.assertEqual(hdrs.get("Cache-Control"), "no-store")
            self.assertEqual(hdrs.get("Pragma"), "no-cache")
            self.assertEqual(hdrs.get("Content-Security-Policy"), TIGHT_CSP)
            html_str = body.decode("utf-8")
            self.assertIn("http://192.168.1.50:8788", html_str)
            tok = _extract_token(html_str)

            # Verify token works on report API
            st, _, _ = _http_request(
                f"http://127.0.0.1:{api_port}/api/report",
                method="POST",
                data=self.valid_report,
                headers={"Content-Type": "application/json", "Authorization": f"Bearer {tok}"},
            )
            self.assertEqual(st, 200)
        finally:
            stop_servers(api, dash)

    def test_none_mode_blocks_member_routes_unless_allow_anonymous_settings(self):
        # 1. allow_anonymous_settings=False -> 403 on all /settings/members/*
        api, dash, _, dash_port = start_servers(
            db_path=self.db_path,
            api_port=0,
            dashboard_port=0,
            auth_mode="none",
            allow_anonymous_settings=False,
        )
        try:
            for path in ("/settings/members/add", "/settings/members/rotate", "/settings/members/revoke"):
                st, _, _ = _http_request(
                    f"http://127.0.0.1:{dash_port}{path}",
                    method="POST",
                    data=b"name=Alice&member_id=1",
                    headers={
                        "Sec-Fetch-Site": "same-origin",
                        "Content-Type": "application/x-www-form-urlencoded",
                    },
                )
                self.assertEqual(st, 403, f"Expected 403 in none mode on {path}")
        finally:
            stop_servers(api, dash)

        # 2. allow_anonymous_settings=True -> allowed with CSRF and still sends Cache-Control: no-store
        api, dash, _, dash_port = start_servers(
            db_path=self.db_path,
            api_port=0,
            dashboard_port=0,
            auth_mode="none",
            allow_anonymous_settings=True,
        )
        try:
            st, body, hdrs = _http_request(
                f"http://127.0.0.1:{dash_port}/settings/members/add",
                method="POST",
                data=b"name=LANUser",
                headers={
                    "Sec-Fetch-Site": "same-origin",
                    "Content-Type": "application/x-www-form-urlencoded",
                },
            )
            self.assertEqual(st, 200)
            self.assertEqual(hdrs.get("Cache-Control"), "no-store")
            self.assertEqual(hdrs.get("Pragma"), "no-cache")
            self.assertTrue(_extract_token(body.decode("utf-8")))
        finally:
            stop_servers(api, dash)


class TestDashboardEmptyOnboardingAndInitCli(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "empty.db")
        db.init_db(self.db_path)
        dashboard._cached_dashboard_merge.cache_clear()

    def tearDown(self):
        self.tmp.cleanup()

    def test_empty_state_3_step_onboarding_with_and_without_settings(self):
        # settings_enabled=True -> includes CTA to /settings#members + preserves "尚未添加任何成员"
        html_on = dashboard.generate_dashboard_html(
            self.db_path, now=NOW, auth_mode="token", settings_enabled=True
        )
        self.assertIn("尚未添加任何成员", html_on)
        self.assertIn("3 步快速开始", html_on)
        self.assertIn('href="/settings#members"', html_on)
        self.assertNotIn("<script>", html_on)

        # settings_enabled=False -> shows CLI command instead of /settings#members
        html_off = dashboard.generate_dashboard_html(
            self.db_path, now=NOW, auth_mode="none", settings_enabled=False
        )
        self.assertIn("尚未添加任何成员", html_off)
        self.assertIn("3 步快速开始", html_off)
        self.assertNotIn('href="/settings#members"', html_off)
        self.assertIn('python -m family_server member add "成员名"', html_off)

    def test_init_cli_token_mode_defaults_permissions_and_validation(self):
        env_path = os.path.join(self.tmp.name, "family.env")
        stdout = io.StringIO()
        stderr = io.StringIO()
        # Use an unwritable FAMILY_DB to confirm `init` never touches SQLite
        old_db_env = os.environ.get("FAMILY_DB")
        os.environ["FAMILY_DB"] = "/nonexistent-root-dir/cannot-create/family.db"
        try:
            with redirect_stdout(stdout), redirect_stderr(stderr):
                rc = cli_main.main(["init", "--output", env_path])
        finally:
            if old_db_env is None:
                os.environ.pop("FAMILY_DB", None)
            else:
                os.environ["FAMILY_DB"] = old_db_env

        self.assertEqual(rc, 0, stderr.getvalue())
        self.assertTrue(os.path.isfile(env_path))
        mode = stat.S_IMODE(os.stat(env_path).st_mode)
        self.assertEqual(mode, 0o600)

        env = _parse_env_file(env_path)
        self.assertEqual(env["FAMILY_AUTH_MODE"], "token")
        self.assertEqual(env["FAMILY_ANTIGRAVITY"], "auto")
        self.assertEqual(env["NO_TUNNEL"], "1")
        self.assertGreaterEqual(len(env["FAMILY_DASHBOARD_TOKEN"]), 24)
        self.assertIn(env["FAMILY_DASHBOARD_TOKEN"], stdout.getvalue())

        # Generated env passes validate_serve_env cleanly
        errors, _ = validate_serve_env(
            public_origin=env.get("FAMILY_PUBLIC_ORIGIN"),
            auth_mode=env.get("FAMILY_AUTH_MODE"),
            dashboard_token=env.get("FAMILY_DASHBOARD_TOKEN"),
            antigravity=env.get("FAMILY_ANTIGRAVITY"),
            allow_anonymous_settings=env.get("FAMILY_ALLOW_ANONYMOUS_SETTINGS"),
        )
        self.assertEqual(errors, [])

        # Refuses to overwrite without --force
        orig_token = env["FAMILY_DASHBOARD_TOKEN"]
        stderr2 = io.StringIO()
        with redirect_stdout(io.StringIO()), redirect_stderr(stderr2):
            rc2 = cli_main.main(["init", "--output", env_path])
        self.assertEqual(rc2, 1)
        self.assertIn("--force", stderr2.getvalue())
        self.assertEqual(_parse_env_file(env_path)["FAMILY_DASHBOARD_TOKEN"], orig_token)

        # Overwrites with --force and custom flags
        with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
            rc3 = cli_main.main([
                "init",
                "--output", env_path,
                "--auth-mode", "token",
                "--antigravity", "off",
                "--public-origin", "https://usage.example.com",
                "--dashboard-token", "custom-token-abc123",
                "--force",
            ])
        self.assertEqual(rc3, 0)
        env3 = _parse_env_file(env_path)
        self.assertEqual(env3["FAMILY_AUTH_MODE"], "token")
        self.assertEqual(env3["FAMILY_ANTIGRAVITY"], "off")
        self.assertEqual(env3["FAMILY_PUBLIC_ORIGIN"], "https://usage.example.com")
        self.assertEqual(env3["FAMILY_DASHBOARD_TOKEN"], "custom-token-abc123")
        self.assertNotIn("NO_TUNNEL", env3)

    def test_init_cli_none_mode_with_anonymous_settings(self):
        env_path = os.path.join(self.tmp.name, "none.env")
        with redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
            rc = cli_main.main([
                "init",
                "--auth-mode", "none",
                "--antigravity", "on",
                "--allow-anonymous-settings",
                "--output", env_path,
            ])
        self.assertEqual(rc, 0)
        env = _parse_env_file(env_path)
        self.assertEqual(env["FAMILY_AUTH_MODE"], "none")
        self.assertEqual(env["FAMILY_ANTIGRAVITY"], "on")
        self.assertEqual(env["NO_TUNNEL"], "1")
        self.assertEqual(env["FAMILY_ALLOW_ANONYMOUS_SETTINGS"], "1")
        self.assertNotIn("FAMILY_DASHBOARD_TOKEN", env)

        errors, _ = validate_serve_env(
            public_origin=env.get("FAMILY_PUBLIC_ORIGIN"),
            auth_mode=env.get("FAMILY_AUTH_MODE"),
            dashboard_token=env.get("FAMILY_DASHBOARD_TOKEN"),
            antigravity=env.get("FAMILY_ANTIGRAVITY"),
            allow_anonymous_settings=env.get("FAMILY_ALLOW_ANONYMOUS_SETTINGS"),
        )
        self.assertEqual(errors, [])

    def test_pages_view_backward_compatible_signature(self):
        # Calling with legacy positional/keyword args still works cleanly
        html_str = pages_view.render_settings_html({"cycle_anchor_day": "9"}, user_email="a@b.com", saved=True)
        self.assertIn("成员与上报令牌", html_str)
        self.assertIn("设置已成功保存生效", html_str)


if __name__ == "__main__":
    unittest.main()
