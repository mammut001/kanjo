"""Tests for optional auth modes (none/token/google), LAN HTTP cookie/CSRF/HSTS,
and optional Antigravity mode (auto/on/off) + scope formatting.
"""

import copy
from datetime import datetime, timezone
import json
import os
import re
import tempfile
import unittest
from unittest.mock import patch
import urllib.error
import urllib.parse
import urllib.request

from family_server import dashboard, dashboard_view, db, ranges
from family_server.server import start_servers, stop_servers

NOW = datetime(2026, 11, 21, 17, 0, tzinfo=timezone.utc)
TIGHT_CSP = (
    "default-src 'self'; "
    "script-src 'self'; "
    "connect-src 'self'; "
    "frame-src 'none'; "
    "img-src 'self' data:; "
    "style-src 'self' 'unsafe-inline'; "
    "base-uri 'none'; "
    "form-action 'self'; "
    "frame-ancestors 'none'"
)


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


def _dash_json(html_text: str) -> dict:
    m = re.search(r'<script type="application/json" id="dash-data">(.*?)</script>', html_text, re.S)
    return json.loads(m.group(1))


class TestNoneAuthMode(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "none.db")
        db.init_db(self.db_path)
        with db.get_connection(self.db_path) as conn:
            self.member_token, _ = db.add_member(conn, "Alice")

    def tearDown(self):
        self.tmp.cleanup()

    def test_none_mode_routes_and_startup_warning(self):
        with self.assertLogs("family_server.server", level="WARNING") as logs:
            api, dash, api_port, dash_port = start_servers(
                db_path=self.db_path,
                api_port=0,
                dashboard_port=0,
                auth_mode="none",
                allow_anonymous_settings=False,
            )
        try:
            self.assertIn("DISABLED", "\n".join(logs.output))

            # 1. GET / is open with tight CSP and no HSTS over plain HTTP
            st, body, hdrs = _http_request(f"http://127.0.0.1:{dash_port}/")
            self.assertEqual(st, 200)
            self.assertEqual(hdrs.get("Content-Security-Policy"), TIGHT_CSP)
            self.assertIsNone(hdrs.get("Strict-Transport-Security"))
            html_str = body.decode("utf-8")
            self.assertIn("家庭用量汇总", html_str)

            # 2. GET /login -> 302 /
            st, _, hdrs = _http_request(f"http://127.0.0.1:{dash_port}/login")
            self.assertEqual(st, 302)
            self.assertEqual(hdrs.get("Location"), "/")

            # 3. Auth endpoints return 404
            st, _, _ = _http_request(f"http://127.0.0.1:{dash_port}/auth/config")
            self.assertEqual(st, 404)
            st, _, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/auth/session",
                method="POST",
                data=b"{}",
                headers={"Sec-Fetch-Site": "same-origin"},
            )
            self.assertEqual(st, 404)
            st, _, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/auth/logout",
                method="POST",
                headers={"Sec-Fetch-Site": "same-origin"},
            )
            self.assertEqual(st, 404)

            # 4. /settings is 403 by default in none mode
            st, _, _ = _http_request(f"http://127.0.0.1:{dash_port}/settings")
            self.assertEqual(st, 403)
            st, _, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/settings",
                method="POST",
                data=json.dumps({"cycle_anchor_day": "9", "timezone": "UTC"}).encode("utf-8"),
                headers={"Content-Type": "application/json", "Sec-Fetch-Site": "same-origin"},
            )
            self.assertEqual(st, 403)

            # 5. API ingest (:8788) still strictly requires member Bearer token
            st, _, _ = _http_request(
                f"http://127.0.0.1:{api_port}/api/report",
                method="POST",
                data=b"{}",
                headers={"Content-Type": "application/json"},
            )
            self.assertEqual(st, 401)
        finally:
            stop_servers(api, dash)

    def test_none_mode_allow_anonymous_settings_and_lan_csrf(self):
        api, dash, _, dash_port = start_servers(
            db_path=self.db_path,
            api_port=0,
            dashboard_port=0,
            auth_mode="none",
            allow_anonymous_settings=True,
        )
        try:
            st, _, _ = _http_request(f"http://127.0.0.1:{dash_port}/settings")
            self.assertEqual(st, 200)

            payload = json.dumps({"cycle_anchor_day": "12", "timezone": "UTC"}).encode("utf-8")

            # Cross-origin rejected even when public_origin is empty
            st, _, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/settings",
                method="POST",
                data=payload,
                headers={
                    "Content-Type": "application/json",
                    "Host": f"127.0.0.1:{dash_port}",
                    "Origin": "http://evil.example.com",
                },
            )
            self.assertEqual(st, 403)

            # Missing Origin and Sec-Fetch-Site rejected
            st, _, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/settings",
                method="POST",
                data=payload,
                headers={"Content-Type": "application/json"},
            )
            self.assertEqual(st, 403)

            # Matching Host & Origin allowed when public_origin is empty
            st, body, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/settings",
                method="POST",
                data=payload,
                headers={
                    "Content-Type": "application/json",
                    "Host": f"127.0.0.1:{dash_port}",
                    "Origin": f"http://127.0.0.1:{dash_port}",
                },
            )
            self.assertEqual(st, 200)
            self.assertEqual(json.loads(body.decode("utf-8"))["cycle_anchor_day"], 12)
        finally:
            stop_servers(api, dash)

    def test_api_report_still_requires_auth_in_none_mode(self):
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), "rb") as f:
            valid_report = f.read()
        api, dash, api_port, _ = start_servers(
            db_path=self.db_path, api_port=0, dashboard_port=0, auth_mode="none"
        )
        try:
            st, _, _ = _http_request(
                f"http://127.0.0.1:{api_port}/api/report",
                method="POST",
                data=valid_report,
                headers={"Content-Type": "application/json", "Authorization": "Bearer wrong"},
            )
            self.assertEqual(st, 401)

            st, _, _ = _http_request(
                f"http://127.0.0.1:{api_port}/api/report",
                method="POST",
                data=valid_report,
                headers={"Content-Type": "application/json", "Authorization": f"Bearer {self.member_token}"},
            )
            self.assertEqual(st, 200)
        finally:
            stop_servers(api, dash)


class TestLanHttpCookiesAndHsts(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "lan.db")
        db.init_db(self.db_path)

    def tearDown(self):
        self.tmp.cleanup()

    def test_token_mode_x_forwarded_proto_https_uses_host_cookie_and_hsts(self):
        token = "strong-lan-token-123456"
        api, dash, _, dash_port = start_servers(
            db_path=self.db_path,
            api_port=0,
            dashboard_port=0,
            auth_mode="token",
            dashboard_tokens=[token],
        )
        try:
            # Plain HTTP request -> family_session cookie, no HSTS
            st, _, hdrs = _http_request(
                f"http://127.0.0.1:{dash_port}/auth/session",
                method="POST",
                data=json.dumps({"token": token}).encode("utf-8"),
                headers={"Content-Type": "application/json", "Sec-Fetch-Site": "same-origin"},
            )
            self.assertEqual(st, 200)
            self.assertIsNone(hdrs.get("Strict-Transport-Security"))
            self.assertTrue(hdrs.get("Set-Cookie", "").startswith("family_session="))
            self.assertNotIn("Secure", hdrs.get("Set-Cookie", ""))

            # HTTPS via X-Forwarded-Proto -> __Host-family_session cookie + HSTS
            st, _, hdrs = _http_request(
                f"http://127.0.0.1:{dash_port}/auth/session",
                method="POST",
                data=json.dumps({"token": token}).encode("utf-8"),
                headers={
                    "Content-Type": "application/json",
                    "Sec-Fetch-Site": "same-origin",
                    "X-Forwarded-Proto": "https",
                },
            )
            self.assertEqual(st, 200)
            self.assertEqual(hdrs.get("Strict-Transport-Security"), "max-age=31536000")
            cookie = hdrs.get("Set-Cookie", "")
            self.assertTrue(cookie.startswith("__Host-family_session="))
            self.assertIn("Secure", cookie)
            sess_id = cookie.split("__Host-family_session=")[1].split(";")[0]

            # Secure request prefers __Host-family_session over plain family_session
            st, _, _ = _http_request(
                f"http://127.0.0.1:{dash_port}/",
                headers={
                    "X-Forwarded-Proto": "https",
                    "Cookie": f"family_session=invalid-id; __Host-family_session={sess_id}",
                },
            )
            self.assertEqual(st, 200)
        finally:
            stop_servers(api, dash)


class TestOptionalAntigravityAndScope(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "agy.db")
        db.init_db(self.db_path)
        dashboard._cached_dashboard_merge.cache_clear()
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), encoding="utf-8") as f:
            self.fixture = json.load(f)

    def tearDown(self):
        self.tmp.cleanup()

    def _insert_member_report(self, name: str, payload: dict):
        with db.get_connection(self.db_path) as conn:
            _, mid = db.add_member(conn, name)
            db.insert_report(
                conn,
                mid,
                payload["generated_at"],
                json.dumps(payload),
                received_at=NOW.isoformat(),
                device_id="1111222233334444",
                device_name="Workstation",
            )

    def _non_agy_payload(self):
        p = copy.deepcopy(self.fixture)
        p["quota_windows"] = {}
        p["plans"] = {"claude": "Max"}
        p["scope"] = {"agents": ["all", "-antigravity"], "since": "2026-11-01"}
        tok = {"input": 5000, "output": 1000, "cache_read": 0, "cache_write": 0, "total": 6000}
        day = {
            "period": "2026-11-20",
            "first_day": "2026-11-20",
            "last_day": "2026-11-20",
            "tokens": dict(tok),
            "cost_usd": 1.2,
            "by_provider": [{"provider": "anthropic", "label": "Anthropic", "tokens": dict(tok), "cost_usd": 1.2, "models": []}],
            "by_agent": [{"agent": "claude", "label": "Claude", "tokens_total": 6000, "cost_usd": 1.2}],
            "top_models": [{"model": "claude-opus-4", "provider": "anthropic", "tokens_total": 6000, "cost_usd": 1.2}],
        }
        p["summary"] = {"all_time": dict(day, period="all"), "months": [], "weeks": [], "days": [day]}
        return p

    def test_format_scope_exclusions(self):
        self.assertEqual(
            dashboard.format_scope({"agents": ["all", "-antigravity"], "since": "2026-11-01"}),
            "统计范围：全部 agent（不含 Antigravity） · 自 2026-11-01 起",
        )
        self.assertEqual(
            dashboard.format_scope({"agents": ["all", "-antigravity", "-codex"]}),
            "统计范围：全部 agent（不含 Antigravity、Codex）",
        )
        self.assertEqual(
            dashboard.format_scope({"agents": "all,-antigravity"}),
            "统计范围：全部 agent（不含 Antigravity）",
        )
        self.assertEqual(
            dashboard.format_scope({"agents": ["claude", "codex"]}),
            "统计范围：Claude, Codex",
        )

    def test_auto_detection_conditions_and_ctx_contract(self):
        captured = {}
        orig_render_page = dashboard_view.render_page

        def spy_render_page(ctx):
            captured["ctx"] = ctx
            return orig_render_page(ctx)

        # 1. Non-AGY payload under auto -> antigravity_enabled=False
        self._insert_member_report("ClaudeUser", self._non_agy_payload())
        with patch.object(dashboard_view, "render_page", side_effect=spy_render_page):
            html_str = dashboard.generate_dashboard_html(
                self.db_path, now=NOW, range_key="since_reset",
                antigravity_mode="auto", auth_mode="none", settings_enabled=False,
            )
        ctx = captured["ctx"]
        self.assertFalse(ctx["features"]["antigravity_enabled"])
        self.assertEqual(ctx["features"]["antigravity_mode"], "auto")
        self.assertFalse(ctx["features"]["auth_enabled"])
        self.assertFalse(ctx["features"]["settings_enabled"])
        self.assertEqual(ctx["favicon_href"], "/static/kanjo-favicon.svg")
        self.assertNotIn("since_reset", ctx["range_order"])
        self.assertEqual(ctx["range_key"], "this_week")  # since_reset fell back to this_week
        self.assertEqual(ctx["pool_entries"], [])
        self.assertEqual(ctx["pool_windows"], [])
        self.assertIn("全部 agent（不含 Antigravity）", html_str)

        # 2. Mode "on" forces enabled even without AGY data
        with patch.object(dashboard_view, "render_page", side_effect=spy_render_page):
            dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="on")
        self.assertTrue(captured["ctx"]["features"]["antigravity_enabled"])
        self.assertEqual(captured["ctx"]["favicon_href"], "/static/antigravity-favicon.png")
        self.assertIn("since_reset", captured["ctx"]["range_order"])

        # 3. Auto triggers on plans.antigravity
        p_plan = self._non_agy_payload()
        p_plan["plans"] = {"antigravity": "Google AI Ultra"}
        self._insert_member_report("PlanUser", p_plan)
        with patch.object(dashboard_view, "render_page", side_effect=spy_render_page):
            dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="auto")
        self.assertTrue(captured["ctx"]["features"]["antigravity_enabled"])

        # 4. Mode "off" suppresses AGY even when full AGY fixture is present
        self._insert_member_report("AgyUser", copy.deepcopy(self.fixture))
        with patch.object(dashboard_view, "render_page", side_effect=spy_render_page):
            dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="off")
        self.assertFalse(captured["ctx"]["features"]["antigravity_enabled"])
        self.assertEqual(captured["ctx"]["pool_entries"], [])
        self.assertEqual(captured["ctx"]["pool_windows"], [])
        self.assertNotIn("since_reset", captured["ctx"]["range_order"])

    def test_auto_detection_by_agent_and_scope(self):
        captured = {}

        def spy_render_page(ctx):
            captured["ctx"] = ctx
            return "ok"

        # Zero-token antigravity entry should NOT trigger auto
        p_zero = self._non_agy_payload()
        p_zero["summary"]["all_time"]["by_agent"].append({"agent": "antigravity", "tokens_total": 0, "cost_usd": 0.0})
        self._insert_member_report("ZeroUser", p_zero)
        with patch.object(dashboard_view, "render_page", side_effect=spy_render_page):
            dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="auto")
        self.assertFalse(captured["ctx"]["features"]["antigravity_enabled"])

        # Explicit scope.agents=["antigravity"] triggers auto
        p_scope = self._non_agy_payload()
        p_scope["scope"] = {"agents": ["antigravity"]}
        self._insert_member_report("ScopeUser", p_scope)
        with patch.object(dashboard_view, "render_page", side_effect=spy_render_page):
            dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="auto")
        self.assertTrue(captured["ctx"]["features"]["antigravity_enabled"])

    def test_ranges_omits_since_reset_and_projection_when_agy_off(self):
        cycle = (NOW.date().replace(day=1), NOW.date().replace(day=1), NOW.date().replace(day=30))
        pool = {"reset_start": NOW.replace(day=17, hour=12), "window_hours": 168.0, "weekly_pct": 25.0}
        res = ranges.build_ranges(
            [{"id": 1, "name": "Alice", "color": "#3b82f6", "summary": None, "devices": []}],
            today=NOW.date(),
            now=NOW,
            cycle=cycle,
            pool=pool,
            antigravity_enabled=False,
        )
        self.assertNotIn("since_reset", res["ranges"])
        self.assertEqual(ranges.parse_range_key("since_reset", allowed=ranges.range_order(False)), "this_week")
        for rng in res["ranges"].values():
            if rng:
                self.assertFalse(any(i["key"] == "projection" for i in rng["insights"]))

    def test_non_agy_quotas_and_plans_when_antigravity_disabled(self):
        # Mixed payload containing both antigravity and claude/codex plans & quotas
        p = self._non_agy_payload()
        p["plans"] = {"antigravity": "Google AI Ultra", "claude": "Claude Max", "codex": "ChatGPT Pro"}
        p["quota_windows"] = {
            "antigravity": {"weekly_used_percent": 40.0, "weekly_resets_at": "2026-11-26T00:00:00Z"},
            "claude": {"five_hour_used_percent": 25.0, "five_hour_resets_at": "2026-11-21T21:00:00Z"},
            "codex": {"weekly_used_percent": 50.0, "weekly_resets_at": "2026-11-25T00:00:00Z"},
        }
        self._insert_member_report("MultiUser", p)

        # antigravity_mode="off": antigravity plan & pool omitted; claude & codex plans & quotas rendered!
        html_off = dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="off")
        body_off = html_off[html_off.index("<body>"):html_off.index('<script type="application/json"')]
        self.assertNotIn("Google AI Ultra", body_off)
        self.assertIn("成员配额", body_off)
        self.assertIn("Claude Max", body_off)
        self.assertIn("ChatGPT Pro", body_off)
        data_off = _dash_json(html_off)
        self.assertEqual([pl["agent"] for pl in data_off["members"][0]["plans"]], ["claude", "codex"])
        self.assertEqual([q["agent"] for q in data_off["members"][0]["quotas"]], ["claude", "codex"])

        # antigravity_mode="auto" (detected True because of AGY plan/quota): all 3 plans present, AGY pool + member quotas both rendered
        html_auto = dashboard.generate_dashboard_html(self.db_path, now=NOW, antigravity_mode="auto")
        data_auto = _dash_json(html_auto)
        self.assertEqual([pl["agent"] for pl in data_auto["members"][0]["plans"]], ["antigravity", "claude", "codex"])
        self.assertEqual([q["agent"] for q in data_auto["members"][0]["quotas"]], ["claude", "codex"])


if __name__ == "__main__":
    unittest.main()
