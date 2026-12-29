"""Dashboard v2 page: range rendering, ?range= handling, JSON escaping, CSP and static JS."""

import copy
from datetime import datetime, timedelta, timezone
import json
import os
import re
import tempfile
import unittest
import urllib.error
import urllib.request

from family_server import dashboard, dashboard_view, db, pages_view, ranges
from family_server.server import start_servers, stop_servers

NOW = datetime(2026, 11, 21, 17, 0, tzinfo=timezone.utc)
HOSTILE = '</script><img src=x onerror=alert(1)>'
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


def _day(period, tokens, model="gemini-3.8-pro", cost=1.0):
    tok = {"input": tokens, "output": 0, "cache_read": 0, "cache_write": 0, "total": tokens}
    return {
        "period": period, "first_day": period, "last_day": period, "tokens": tok, "cost_usd": cost,
        "by_provider": [{"provider": "google", "label": "Google", "tokens": dict(tok), "cost_usd": cost,
                         "models": [{"model": model, "tokens_total": tokens, "cost_usd": cost}]}],
        "by_agent": [{"agent": "antigravity", "label": "Antigravity", "tokens_total": tokens, "cost_usd": cost}],
        "top_models": [{"model": model, "provider": "google", "tokens_total": tokens, "cost_usd": cost}],
    }


def _dash_json(page):
    m = re.search(r'<script type="application/json" id="dash-data">(.*?)</script>', page, re.S)
    return json.loads(m.group(1))


class DashboardV2RenderTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), encoding="utf-8") as f:
            cls.fixture = json.load(f)

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "v2.db")
        db.init_db(self.db_path)
        dashboard._cached_dashboard_merge.cache_clear()

    def tearDown(self):
        self.tmp.cleanup()

    def _add(self, name, days, label="lbl", device=None, quota=None, received=NOW):
        data = copy.deepcopy(self.fixture)
        data["member_label"] = label
        data["summary"]["days"] = days
        data["quota_windows"] = quota or {}
        if device:
            data["device"] = {"id": device[0], "name": device[1], "os": "macos"}
        with db.get_connection(self.db_path) as conn:
            mid = db.get_member_by_name(conn, name)
            mid = mid["id"] if mid else db.add_member(conn, name)[1]
            db.insert_report(conn, mid, data["generated_at"], json.dumps(data), received_at=received.isoformat(),
                             device_id=device[0] if device else None, device_name=device[1] if device else None)
        return mid

    def test_impossible_window_length_does_not_break_the_page(self):
        for hours in (10 ** 15, 0, 0.001):
            with self.subTest(hours=hours):
                self._add("Alice", [_day("2026-11-17", 50000)], quota={"antigravity": {
                    "weekly_resets_at": "2026-11-24T12:00:00Z", "weekly_window_hours": hours,
                    "weekly_used_percent": 30.0}})
                dashboard._cached_dashboard_merge.cache_clear()
                for key in ranges.RANGE_ORDER:
                    page = dashboard.generate_dashboard_html(self.db_path, now=NOW, range_key=key)
                    self.assertEqual(_dash_json(page)["range"], key)

    def test_every_range_renders_and_default_is_this_week(self):
        quota = {"antigravity": {"weekly_resets_at": "2026-11-24T12:00:00Z", "weekly_window_hours": 168,
                                 "weekly_used_percent": 30.0}}
        self._add("Alice", [_day("2026-11-17", 50000), _day("2026-11-20", 20000), _day("2026-11-10", 9000)],
                  quota=quota)
        self._add("Bob", [_day("2026-11-19", 10000, model="claude-opus-5.5")])
        with db.get_connection(self.db_path) as conn:
            db.add_member(conn, "Quiet")

        default = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        self.assertIn('href="?range=this_week" data-range="this_week" aria-current="page"', default)
        self.assertIn("本周 · 11/16 – 11/22", default)
        self.assertIn("另有 1 人无用量", default)
        self.assertIn("较上周同期", default)
        self.assertEqual(_dash_json(default)["range"], "this_week")

        titles = {
            "today": "今天 · 11/21", "this_week": "本周 · 11/16 – 11/22", "last_week": "上周 · 11/09 – 11/15",
            "7d": "7 天 · 11/15 – 11/21", "30d": "30 天 · 10/23 – 11/21",
            "since_reset": "重置以来 · 11/17 – 11/21", "cycle": "周期 · 11/01 – 11/30", "all": "全部",
        }
        for key in ranges.RANGE_ORDER:
            with self.subTest(key=key):
                page = dashboard.generate_dashboard_html(self.db_path, now=NOW, range_key=key)
                self.assertIn(f'data-range="{key}" aria-current="page"', page)
                self.assertEqual(page.count('aria-current="page">'), 1)
                self.assertIn(titles[key], page)
                self.assertEqual(_dash_json(page)["range"], key)
                self.assertIn('<div id="view-main">', page)
        since = dashboard.generate_dashboard_html(self.db_path, now=NOW, range_key="since_reset")
        self.assertIn("按天近似", since)
        self.assertIn("额度池预计用量", since)
        bogus = dashboard.generate_dashboard_html(self.db_path, now=NOW, range_key="nope")
        self.assertIn('data-range="this_week" aria-current="page"', bogus)

    def test_in_progress_and_single_day_overview(self):
        monday = datetime(2026, 11, 23, 15, 0, tzinfo=timezone.utc)
        self._add("Alice", [_day("2026-11-16", 1000), _day("2026-11-17", 99000), _day("2026-11-22", 7000),
                            _day("2026-11-23", 1200)], received=monday)
        week = dashboard.generate_dashboard_html(self.db_path, now=monday)
        overview = week[week.index('<div id="view-overview">'):week.index('<div id="view-main">')]
        self.assertLess(week.index('<section class="card pool">'), week.index('<div id="view-overview">'))
        self.assertIn("较上周同期", overview)
        self.assertIn("+20.0%", overview)
        self.assertIn("上周同期 1.0k", overview)
        self.assertNotIn("峰值日", overview)
        self.assertNotIn("日均 token", overview)
        today = dashboard.generate_dashboard_html(self.db_path, now=monday, range_key="today")
        overview = today[today.index('<div id="view-overview">'):today.index('<div id="view-main">')]
        self.assertIn('<div class="stat-label">昨天全天</div><div class="stat-value">7.0k</div>', overview)
        self.assertNotIn("%", overview)
        main = today[today.index('<div id="view-main">'):]
        self.assertIn('<div class="cell cell-num c-change">—</div>', main)
        self.assertIn("计费周期 11/01 – 11/30", today)

    def test_heatmap_fills_width_with_month_labels(self):
        self._add("Alice", [_day("2026-11-20", 1000)])
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        heat = page[page.index("近 62 天热力日历"):]
        # 62 days from 2026-09-21 (a Monday) to 2026-11-21: 9 week columns, Sep / Oct / Nov labels.
        self.assertIn('grid-template-columns: repeat(9, minmax(0, 1fr));', heat)
        self.assertIn('<span style="grid-column: 1;">9月</span>', heat)
        self.assertIn('<span style="grid-column: 2;">10月</span>', heat)
        self.assertIn('<span style="grid-column: 6;">11月</span>', heat)
        self.assertIn("1 天有用量", heat)

    def test_since_reset_without_pool_shows_empty_state(self):
        self._add("Alice", [_day("2026-11-20", 1000)])
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW, range_key="since_reset")
        self.assertIn("无法计算「重置以来」", page)
        self.assertIsNone(_dash_json(page)["ranges"]["since_reset"])

    def test_partial_quota_reports_keep_other_windows_and_sources(self):
        gemini = {
            "weekly_used_percent": 4.0, "weekly_resets_at": "2026-11-24T12:00:00Z",
            "weekly_window_hours": 168,
            "five_hour_used_percent": 14.0, "five_hour_resets_at": "2026-11-21T16:00:00Z",
        }
        extra = {
            "weekly_used_percent": None, "weekly_resets_at": "2026-11-22T12:00:00Z",
            "extra_windows": [
                {"id": "3p-5h", "used_percent": 22.0},
                {"id": "3p-weekly", "used_percent": 0.0},
            ],
        }
        self._add("Alice", [], quota={"antigravity": gemini}, received=NOW - timedelta(hours=2))
        self._add("Bob", [], quota={"antigravity": extra})
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        gemini_start = page.index('<h3 class="pool-group-title">Gemini 模型</h3>')
        extra_start = page.index('<h3 class="pool-group-title">Claude / GPT 模型</h3>')
        gemini_cards = page[gemini_start:extra_start]
        extra_cards = page[extra_start:page.index('</section>', extra_start)]
        self.assertIn("数据来自 Alice 的最新上报", gemini_cards)
        self.assertIn('class="pool-window quota-expired" aria-label="Gemini 模型 · 5 小时"', gemini_cards)
        self.assertIn("上次快照剩余 86.0%", gemini_cards)
        self.assertIn("<strong>96.0%</strong>", gemini_cards)
        self.assertIn("数据来自 Bob 的最新上报", extra_cards)
        self.assertIn('aria-label="Claude / GPT 模型 · 5 小时"', extra_cards)
        self.assertIn('aria-label="Claude / GPT 模型 · 本周"', extra_cards)
        self.assertIn("<strong>100.0%</strong>", extra_cards)
        self.assertEqual(_dash_json(page)["ranges"]["since_reset"]["start"], "2026-11-17")

        weekly_only = {"weekly_used_percent": 9.0, "weekly_resets_at": "2026-11-24T12:00:00Z"}
        self._add("Carol", [], quota={"antigravity": weekly_only}, received=NOW + timedelta(minutes=1))
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        five_hour_card = page.split('aria-label="Gemini 模型 · 5 小时"', 1)[1].split("</article>", 1)[0]
        weekly_card = page.split('aria-label="Gemini 模型 · 本周"', 1)[1].split("</article>", 1)[0]
        self.assertIn("数据来自 Alice 的最新上报", five_hour_card)
        self.assertIn("数据来自 Carol 的最新上报", weekly_card)
        self.assertIn("<strong>91.0%</strong>", weekly_card)

    def test_multi_device_rows_in_ranking_detail(self):
        mid = self._add("Alice", [_day("2026-11-20", 60000, cost=3.0)], device=("1111222233334444", "Mac-A"))
        self._add("Alice", [_day("2026-11-20", 40000, cost=2.0)], device=("aaaa5555bbbb6666", "PC-B"))
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        self.assertIn("100.0k", page)
        self.assertIn("2 台电脑", page)
        self.assertIn("60.0k ($3.00)", page)
        self.assertIn("40.0k ($2.00)", page)
        data = _dash_json(page)
        row = [m for m in data["ranges"]["this_week"]["members"] if m["id"] == mid][0]
        self.assertEqual(sorted(d["tokens"] for d in row["devices"]), [40000, 60000])

    def test_hostile_names_are_escaped_in_html_and_json(self):
        self._add(HOSTILE, [_day("2026-11-20", 1000, model=HOSTILE)], label=HOSTILE,
                  device=("1111222233334444", HOSTILE))
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        self.assertNotIn(HOSTILE, page)
        self.assertNotIn("<img", page)
        self.assertIn("&lt;/script&gt;&lt;img src=x onerror=alert(1)&gt;", page)
        block = re.search(r'id="dash-data">(.*?)</script>', page, re.S).group(1)
        for ch in "<>&":
            self.assertNotIn(ch, block)
        data = _dash_json(page)
        self.assertEqual(data["members"][0]["name"], HOSTILE)
        self.assertEqual(data["members"][0]["label"], HOSTILE)
        self.assertEqual(data["members"][0]["devices"][0]["name"], HOSTILE)
        self.assertEqual(data["ranges"]["this_week"]["models"][0]["model"], HOSTILE)
        # Only two script elements: the inert JSON block and the external file.
        scripts = re.findall(r"<script[^>]*>", page)
        self.assertEqual(len(scripts), 2)
        self.assertEqual(scripts[0], '<script type="application/json" id="dash-data">')
        self.assertRegex(scripts[1], r'^<script src="/static/dashboard\.js\?v=[0-9a-f]{12}" defer>$')

    def test_embed_json_escapes_breakout_characters(self):
        text = dashboard_view.embed_json({"n": "</script>& "})
        self.assertNotIn("<", text)
        self.assertNotIn(">", text)
        self.assertNotIn("&", text)
        self.assertEqual(json.loads(text), {"n": "</script>& "})

    def test_stale_and_never_reported_status(self):
        self._add("Fresh", [_day("2026-11-20", 1000)], received=NOW - timedelta(minutes=30))
        self._add("Old", [_day("2026-11-20", 1000)], received=NOW - timedelta(hours=3))
        with db.get_connection(self.db_path) as conn:
            db.add_member(conn, "Never")
        page = dashboard.generate_dashboard_html(self.db_path, now=NOW)
        self.assertIn('<span class="badge badge-active">正常</span>', page)
        self.assertIn('<span class="badge badge-stale">超过 2 小时未上报</span>', page)
        self.assertIn('<span class="badge badge-stale badge-never">从未上报</span>', page)


class DashboardV2HttpTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp.name, "v2http.db")
        db.init_db(self.db_path)
        with db.get_connection(self.db_path) as conn:
            self.session_id = db.create_session(conn, "admin@example.com")
            db.add_member(conn, "Alice")
        self.api, self.dash, _, self.port = start_servers(
            db_path=self.db_path, api_port=0, dashboard_port=0,
            firebase_config={"apiKey": "k", "authDomain": "example-family.firebaseapp.com",
                             "projectId": "example-family"},
            project_id="example-family", admin_emails={"admin@example.com"},
            public_origin="https://usage.example.com",
        )

    def tearDown(self):
        stop_servers(self.api, self.dash)
        self.tmp.cleanup()

    def _get(self, path, auth=True):
        headers = {"Cookie": f"__Host-family_session={self.session_id}"} if auth else {}
        req = urllib.request.Request(f"http://127.0.0.1:{self.port}{path}", headers=headers)
        try:
            with urllib.request.urlopen(req) as resp:
                return resp.status, dict(resp.headers), resp.read().decode("utf-8")
        except urllib.error.HTTPError as e:
            return e.code, dict(e.headers), e.read().decode("utf-8")

    def test_range_query_and_csp_header_unchanged(self):
        for path, key in (("/", "this_week"), ("/?range=last_week", "last_week"),
                          ("/?range=all&x=1", "all"), ("/?range=%3Cscript%3E", "this_week")):
            with self.subTest(path=path):
                status, headers, body = self._get(path)
                self.assertEqual(status, 200)
                self.assertEqual(headers["Content-Security-Policy"], EXPECTED_CSP)
                self.assertIn(f'data-range="{key}" aria-current="page"', body)
                self.assertNotIn("<script>", body)

    def test_half_a_character_in_a_stored_report_does_not_break_the_page(self):
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), encoding="utf-8") as handle:
            data = json.load(handle)
        data["timezone"] = "Asia/\ud83d"
        with db.get_connection(self.db_path) as conn:
            now = datetime.now(timezone.utc).isoformat()
            db.insert_report(conn, db.get_member_by_name(conn, "Alice")["id"], data["generated_at"],
                             json.dumps(data), received_at=now)
        self.assertEqual(self._get("/")[0], 200)

    def test_dashboard_js_served_as_javascript_and_public_like_other_static(self):
        status, headers, body = self._get("/static/dashboard.js", auth=False)
        self.assertEqual(status, 200)
        self.assertEqual(headers["Content-Type"], "application/javascript; charset=utf-8")
        self.assertEqual(headers["X-Content-Type-Options"], "nosniff")
        self.assertIn('getElementById("dash-data")', body)
        self.assertNotIn("innerHTML", body)
        self.assertNotIn("eval(", body)
        status, _, _ = self._get("/static/../dashboard.py", auth=False)
        self.assertEqual(status, 404)
        # The page itself still needs a session (urllib follows the redirect to /login).
        status, _, body = self._get("/?range=all", auth=False)
        self.assertIn("使用 Google 账号登录", body)
        self.assertNotIn("dash-data", body)

    def test_token_login_js_and_kanjo_favicon_served_safely(self):
        status, headers, body = self._get("/static/token-login.js", auth=False)
        self.assertEqual(status, 200)
        self.assertEqual(headers["Content-Type"], "application/javascript; charset=utf-8")
        self.assertEqual(headers["X-Content-Type-Options"], "nosniff")
        self.assertIn("/auth/session", body)
        self.assertNotIn("innerHTML", body)
        self.assertNotIn("eval(", body)

        status, headers, body = self._get("/static/kanjo-favicon.svg", auth=False)
        self.assertEqual(status, 200)
        self.assertIn("image/svg+xml", headers["Content-Type"])
        self.assertIn("<svg", body)
        self.assertIn("#D97757", body)


class OptionalAuthAndAntigravityViewTests(unittest.TestCase):
    def _minimal_ctx(self, **overrides):
        today = NOW.date()
        empty_range = {
            "key": "this_week", "label": "本周", "bucket": "day",
            "start": "2026-11-16", "end": "2026-11-22", "note": None,
            "compare_label": "较上周同期", "compare_mode": "same_elapsed", "elapsed_days": 6,
            "total": {"tokens": {"input": 1000, "output": 200, "cache_read": 0, "cache_write": 0, "total": 1200},
                      "cost": 0.5, "prev_tokens": 1000, "prev_cost": 0.4, "change_pct": 20.0},
            "active_members": 1, "member_count": 1, "daily_avg": 200,
            "peak": {"key": "2026-11-20", "tokens": 1200},
            "members": [{
                "id": 1, "tokens": 1200, "cost": 0.5, "prev_tokens": 1000, "change_pct": 20.0,
                "share": 100.0, "top_model": "claude-sonnet-4", "models": [], "devices": [],
                "series": [0, 0, 0, 0, 1200, 0, 0],
            }],
            "chart": {
                "buckets": [f"2026-11-{d}" for d in range(16, 23)],
                "totals": [0, 0, 0, 0, 1200, 0, 0],
                "person": [{"key": "1", "label": "Alice", "color": "#2563eb", "values": [0, 0, 0, 0, 1200, 0, 0]}],
                "model": [{"key": "claude-sonnet-4", "label": "claude-sonnet-4", "color": "#6366f1", "values": [0, 0, 0, 0, 1200, 0, 0]}],
                "agent": [{"key": "claude", "label": "Claude Code", "color": "#14b8a6", "values": [0, 0, 0, 0, 1200, 0, 0]}],
            },
            "models": [{"model": "claude-sonnet-4", "provider": "anthropic", "tokens": 1200, "cost": 0.5, "share": 100.0, "users": 1}],
            "providers": [{"label": "Anthropic", "tokens": 1200, "cost": 0.5, "share": 100.0}],
            "agents": [{"label": "Claude Code", "tokens": 1200, "cost": 0.5, "share": 100.0}],
            "insights": [
                {"key": "output", "label": "输出占比", "value": "16.7%", "detail": "输出 token ÷ 总 token"},
                {"key": "projection", "label": "额度池预计用量", "value": "112%", "detail": "按当前速度，重置前会用完"},
            ],
        }
        ctx = {
            "range_key": "this_week",
            "ranges": {"this_week": empty_range},
            "heatmap": {"days": [{"date": "2026-11-20", "tokens": 1200, "cost": 0.5}], "max": 1200},
            "members": [{
                "id": 1, "name": "Alice", "label": None, "color": "#2563eb",
                "status": "ok", "received_at": NOW, "scope_str": None,
                "legacy_excluded_count": 0, "devices": [],
            }],
            "tz": timezone.utc,
            "tz_name": "UTC",
            "now": NOW,
            "local_now": NOW,
            "today": today,
            "user_email": "admin@example.com",
            "has_cycle_setting": False,
            "cycle_range_str": "计费周期 11/01 – 11/30",
            "days_remaining": 9,
            "next_start": NOW,
            "top_scope_str": None,
            "pool_entries": [],
            "pool_windows": [],
            "pool_week_start": None,
            "pool_week_users": [],
            "pool_week_total": 0,
            "show_per_member": False,
        }
        ctx.update(overrides)
        return ctx

    def test_token_login_html_omits_firebase_and_uses_token_js(self):
        html = pages_view.render_login_html({}, auth_mode="token")
        self.assertIn('id="token-login-form"', html)
        self.assertIn('type="password"', html)
        self.assertIn('id="toggle-token-vis"', html)
        self.assertIn('/static/token-login.js', html)
        self.assertIn('/static/kanjo-favicon.svg', html)
        self.assertNotIn("firebase", html.lower())
        self.assertNotIn("gstatic.com", html)
        self.assertNotIn("/static/login.js", html)
        self.assertNotIn("<script>", html)

    def test_google_login_html_uses_css_spinner_and_login_js(self):
        html = pages_view.render_login_html({"apiKey": "k"}, auth_mode="google")
        self.assertIn("使用 Google 账号登录", html)
        self.assertIn("/static/login.js", html)
        self.assertIn('class="spinner"', html)
        self.assertNotIn("⏳", html)
        self.assertNotIn("<script>", html)

    def test_settings_html_neutral_copy_and_inputs(self):
        neutral = pages_view.render_settings_html({}, antigravity_enabled=False)
        self.assertIn("订阅计费周期每月重置日", neutral)
        self.assertNotIn("Google AI Ultra", neutral)
        self.assertIn('type="date"', neutral)
        self.assertIn('list="tz-suggestions"', neutral)
        self.assertIn('/static/kanjo-favicon.svg', neutral)
        self.assertIn("--text-muted: #8b9ab3;", neutral)

        agy = pages_view.render_settings_html(
            {}, user_email="admin@example.com", antigravity_enabled=True,
            favicon_href="/static/antigravity-favicon.png",
        )
        self.assertIn("Google AI Ultra", agy)
        self.assertIn("admin@example.com", agy)
        self.assertIn("/static/antigravity-favicon.png", agy)

    def test_render_page_token_mode_hides_user_email_keeps_logout(self):
        ctx = self._minimal_ctx(
            user_email=None,
            features={"auth_mode": "token", "auth_enabled": True, "settings_enabled": True, "antigravity_enabled": True},
        )
        page = dashboard_view.render_page(ctx)
        self.assertNotIn('class="user-email"', page)
        self.assertIn('class="logout-form"', page)
        self.assertIn('class="settings-btn"', page)
        data = _dash_json(page)
        self.assertEqual(data["features"]["auth_mode"], "token")
        self.assertTrue(data["features"]["auth_enabled"])

    def test_render_page_auth_and_antigravity_disabled(self):
        order = tuple(k for k in ranges.RANGE_ORDER if k != "since_reset")
        ctx = self._minimal_ctx(
            user_email=None,
            range_order=order,
            favicon_href="/static/kanjo-favicon.svg",
            features={"auth_mode": "none", "auth_enabled": False, "settings_enabled": False, "antigravity_enabled": False},
        )
        page = dashboard_view.render_page(ctx)
        body_dom = page[page.index("<body>"):page.index('<script type="application/json"')]
        self.assertNotIn('class="user-email"', body_dom)
        self.assertNotIn('class="logout-form"', body_dom)
        self.assertNotIn('class="settings-btn"', body_dom)
        self.assertNotIn('class="settings-prompt-banner"', body_dom)
        self.assertNotIn('<section class="card pool">', body_dom)
        self.assertNotIn('data-range="since_reset"', body_dom)
        self.assertNotIn("额度池预计用量", body_dom)
        self.assertIn('/static/kanjo-favicon.svg', page)
        data = _dash_json(page)
        self.assertFalse(data["features"]["auth_enabled"])
        self.assertFalse(data["features"]["antigravity_enabled"])
        self.assertNotIn("since_reset", [item[0] for item in data["order"]])

    def test_trend_svg_uses_clip_path_and_mobile_min_width_plus_dedup_pool_source(self):
        src = {"member_name": "Alice", "device_name": "Mac-A", "received_at": NOW}
        ctx = self._minimal_ctx(
            pool_windows=[
                {"label": "Gemini 模型 · 本周", "used_percent": 15.0, "resets_at": "2026-11-24T12:00:00Z", "source": src},
                {"label": "Claude / GPT 模型 · 本周", "used_percent": 20.0, "resets_at": "2026-11-24T12:00:00Z", "source": src},
            ],
            features={"auth_mode": "google", "auth_enabled": True, "settings_enabled": True, "antigravity_enabled": True},
        )
        page = dashboard_view.render_page(ctx)
        self.assertIn('clipPath id="clip-person-', page)
        self.assertIn('style="min-width: 520px;"', page)
        self.assertIn('class="insight-value up"', page)
        self.assertEqual(page.count("数据来自 Alice 的最新上报（Mac-A）"), 1)
        self.assertIn('class="pool-source pool-source-head"', page)
        self.assertIn('class="row-chevron"', page)

    def test_cv_breakdown_bars_pills_overflow_and_zinc_theme(self):
        ctx = self._minimal_ctx()
        rng = ctx["ranges"]["this_week"]
        rng["agents"] = [
            {
                "key": "claude", "label": "Claude Code", "tokens": 4_400_000_000, "cost": 1220.4,
                "share": 84.1, "color": "#d97757",
                "models": ["claude-sonnet-4.6", "claude-opus-4.6", "claude-haiku-4.5"],
                "models_total": 3, "members": ["Payton", "Alice"], "users": 2,
            },
            {
                "key": "opencode", "label": "OpenCode", "tokens": 100_000_000, "cost": 4.25,
                "share": 15.9, "color": "#b08a1e",
                "models": [], "models_total": 0,
                "members": ["Payton", "Alice", "Bob", "Carol", "Dave"], "users": 5,
            },
        ]
        rng["providers"] = [
            {
                "key": "google", "label": "Google", "tokens": 554_800_000, "cost": 260.0,
                "share": 100.0, "color": "#3b82f6",
                "models": ["gemini-4-pro", "gemini-4-flash", "gemini-3.8-pro", "gemini-3.8-flash", "gemini-3.5-pro", "gemini-2.5-lite"],
                "models_total": 6,
            },
        ]
        page = dashboard_view.render_page(ctx)
        # Zinc light & dark palette tokens
        self.assertIn("--bg: #fafafa;", page)
        self.assertIn("--card-border: #e4e4e7;", page)
        self.assertIn("--pill-bg: #f4f4f5;", page)
        self.assertIn("--bg: #09090b;", page)
        self.assertIn("--text-muted: #8b9ab3;", page)
        # Full-width Agent & Provider segmented bars + tables (Agents before Providers)
        ag_idx = page.index('data-breakdown="agents"')
        pr_idx = page.index('data-breakdown="providers"')
        self.assertLess(ag_idx, pr_idx)
        self.assertIn("按代理 Token 分布", page)
        self.assertIn("按服务商 Token 分布", page)
        self.assertIn("#d97757", page)
        self.assertIn("#3b82f6", page)
        self.assertIn("≈ $1,220", page)
        self.assertIn("≈ $4.25", page)
        self.assertIn('data-tip-share="84.1%"', page)
        # Model pills + overflow (+2 on Google with 6 models) + member pills fallback (+1 on OpenCode with 5 members)
        self.assertIn('class="bd-pill" title="claude-sonnet-4.6">claude-sonnet-4.6</span>', page)
        self.assertIn('<span class="bd-pill bd-pill-more">+2</span>', page)
        self.assertIn('class="bd-pill bd-pill-member" title="Payton">Payton</span>', page)
        self.assertIn('<span class="bd-pill bd-pill-more">+1</span>', page)
        # Old cramped 2-column split-grid removed
        self.assertNotIn('class="split-grid"', page)

    def test_breakdown_escapes_hostile_pills_and_labels(self):
        ctx = self._minimal_ctx()
        rng = ctx["ranges"]["this_week"]
        rng["agents"] = [{
            "key": "x", "label": HOSTILE, "tokens": 500, "cost": 1.0, "share": 100.0,
            "color": "#d97757", "models": [HOSTILE], "models_total": 1, "members": [HOSTILE], "users": 1,
        }]
        rng["providers"] = [{
            "key": "y", "label": HOSTILE, "tokens": 500, "cost": 1.0, "share": 100.0,
            "color": "#3b82f6", "models": [HOSTILE], "models_total": 1,
        }]
        page = dashboard_view.render_page(ctx)
        self.assertNotIn(HOSTILE, page)
        self.assertIn("&lt;/script&gt;&lt;img src=x onerror=alert(1)&gt;", page)

    def test_member_quotas_card_and_expanded_plan_pills_non_agy_and_mixed(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        db_path = os.path.join(tmp.name, "mq.db")
        db.init_db(db_path)
        dashboard._cached_dashboard_merge.cache_clear()
        with open(os.path.join(os.path.dirname(__file__), "fixtures", "report.json"), encoding="utf-8") as f:
            base = json.load(f)

        def make_report(agents_data, plans, quota_windows, dev_id, dev_name):
            p = copy.deepcopy(base)
            p["scope"] = {"agents": ["claude", "codex"], "since": "2026-11-01"}
            p["plans"] = plans
            p["quota_windows"] = quota_windows
            p["device"] = {"id": dev_id, "name": dev_name, "os": "macos"}
            tok = {"input": 8000, "output": 2000, "cache_read": 0, "cache_write": 0, "total": 10000}
            day = {
                "period": "2026-11-20", "first_day": "2026-11-20", "last_day": "2026-11-20",
                "tokens": dict(tok), "cost_usd": 4.0,
                "by_provider": [
                    {"provider": "anthropic", "label": "Anthropic", "tokens": dict(tok), "cost_usd": 4.0,
                     "models": [{"model": "claude-opus-4.6", "tokens_total": 10000, "cost_usd": 4.0}]},
                ],
                "by_agent": agents_data,
                "top_models": [{"model": "claude-opus-4.6", "provider": "anthropic", "tokens_total": 10000, "cost_usd": 4.0}],
            }
            p["summary"] = {"all_time": dict(day, period="all"), "months": [], "weeks": [], "days": [day]}
            return p

        # Alice has two devices: newer laptop has Claude quota + empty Codex dict; older desktop has Codex + extra_windows.
        alice_new = make_report(
            [{"agent": "claude", "label": "Claude Code", "tokens_total": 10000, "cost_usd": 4.0}],
            {"claude": "Claude Max ($200)"},
            {
                "claude": {
                    "five_hour_used_percent": 22.5,
                    "five_hour_resets_at": "2026-11-21T20:00:00Z",
                    "weekly_used_percent": 41.0,
                    "weekly_resets_at": "2026-11-26T12:00:00Z",
                },
                "codex": {},
            },
            "1111222233334444", "MacBook Pro",
        )
        alice_old = make_report(
            [{"agent": "codex", "label": "Codex CLI", "tokens_total": 10000, "cost_usd": 4.0}],
            {"codex": "ChatGPT Pro"},
            {
                "codex": {
                    "five_hour_used_percent": 15.0,
                    "five_hour_resets_at": "2026-11-21T16:00:00Z",  # expired relative to NOW (17:00Z)
                    "weekly_used_percent": 82.0,
                    "weekly_resets_at": "2026-11-25T00:00:00Z",
                    "extra_windows": [
                        {"id": "spark", "label": "Spark 额外额度", "used_percent": 96.0, "resets_at": "2026-11-22T00:00:00Z"},
                    ],
                },
            },
            "aaaa5555bbbb6666", "Linux Desktop",
        )
        with db.get_connection(db_path) as conn:
            _, aid = db.add_member(conn, "Alice")
            db.insert_report(conn, aid, alice_old["generated_at"], json.dumps(alice_old),
                             received_at=(NOW - timedelta(hours=1)).isoformat(),
                             device_id="aaaa5555bbbb6666", device_name="Linux Desktop")
            db.insert_report(conn, aid, alice_new["generated_at"], json.dumps(alice_new),
                             received_at=NOW.isoformat(),
                             device_id="1111222233334444", device_name="MacBook Pro")

        # Non-Antigravity mode (auto -> False): no pool card, 成员配额 is top quota card
        page = dashboard.generate_dashboard_html(db_path, now=NOW, antigravity_mode="auto")
        body = page[page.index("<body>"):page.index('<script type="application/json"')]
        self.assertNotIn('<section class="card pool">', body)
        self.assertIn('<section class="card member-quotas"', body)
        self.assertLess(body.index('<section class="card member-quotas"'), body.index('<div id="view-overview">'))
        self.assertIn("成员配额", body)
        self.assertIn("各成员独立订阅的实时额度", body)
        self.assertIn("Claude Code", body)
        self.assertIn("Claude Max ($200)", body)
        self.assertIn("Codex CLI", body)
        self.assertIn("ChatGPT Pro", body)
        self.assertIn("5 小时额度", body)
        self.assertIn("周额度", body)
        self.assertIn("Spark 额外额度", body)
        self.assertIn("<strong>77.5%</strong> 剩余", body)
        self.assertIn('data-reset-at="2026-11-21T20:00:00Z"', body)
        self.assertIn('class="mq-window quota-expired"', body)
        self.assertIn("MacBook Pro", body)
        self.assertIn("Linux Desktop", body)
        # Expanded ranking row has 订阅方案 pills + compact 实时配额 badges
        self.assertIn('<span class="detail-plans-label">订阅方案</span>', body)
        self.assertIn('<span class="detail-plans-label">实时配额</span>', body)
        self.assertIn('class="plan-pill"', body)
        self.assertIn('class="quota-pill"', body)
        self.assertIn("余 78%", body)

        # Embedded JSON has plans & quotas for CSR
        data = _dash_json(page)
        alice_meta = data["members"][0]
        self.assertEqual([p["agent"] for p in alice_meta["plans"]], ["claude", "codex"])
        self.assertEqual(alice_meta["plans"][0]["color"], "#d97757")
        self.assertEqual(alice_meta["plans"][1]["color"], "#3e79d6")
        self.assertEqual([q["agent"] for q in alice_meta["quotas"]], ["claude", "codex"])
        self.assertEqual(alice_meta["quotas"][0]["device_name"], "MacBook Pro")
        self.assertEqual(alice_meta["quotas"][1]["device_name"], "Linux Desktop")
        self.assertEqual([w["label"] for w in alice_meta["quotas"][1]["windows"]],
                         ["5 小时额度", "周额度", "Spark 额外额度"])

        # Mixed mode (antigravity_mode="on"): pool renders above member-quotas
        mixed = dashboard.generate_dashboard_html(db_path, now=NOW, antigravity_mode="on")
        mixed_body = mixed[mixed.index("<body>"):mixed.index('<script type="application/json"')]
        self.assertIn('<section class="card pool">', mixed_body)
        self.assertIn('<section class="card member-quotas"', mixed_body)
        self.assertLess(mixed_body.index('<section class="card pool">'),
                        mixed_body.index('<section class="card member-quotas"'))

    def test_member_quotas_card_omitted_when_empty_and_escapes_hostile_strings(self):
        ctx_empty = self._minimal_ctx(member_quotas=[])
        page_empty = dashboard_view.render_page(ctx_empty)
        body_empty = page_empty[page_empty.index("<body>"):page_empty.index('<script type="application/json"')]
        self.assertNotIn("member-quotas", body_empty)
        self.assertNotIn("detail-plans", body_empty)

        hostile_quota = [{
            "member_id": 1, "member_name": HOSTILE, "member_color": "#3b82f6",
            "agent": HOSTILE, "agent_label": HOSTILE, "agent_color": "#d97757",
            "plan_label": HOSTILE, "device_name": HOSTILE, "received_at": NOW,
            "windows": [{"label": HOSTILE, "used_percent": 33.0, "resets_at": None}],
        }]
        ctx_hostile = self._minimal_ctx(member_quotas=hostile_quota)
        ctx_hostile["members"][0]["plans"] = [{"agent": "claude", "label": HOSTILE, "plan": HOSTILE, "color": "#d97757"}]
        ctx_hostile["members"][0]["quotas"] = hostile_quota
        page_hostile = dashboard_view.render_page(ctx_hostile)
        self.assertNotIn(HOSTILE, page_hostile)
        self.assertIn("&lt;/script&gt;&lt;img src=x onerror=alert(1)&gt;", page_hostile)

    def test_dashboard_js_mirrors_31_agents_and_plan_pills(self):
        js_path = os.path.join(os.path.dirname(__file__), "..", "family_server", "static", "dashboard.js")
        with open(js_path, encoding="utf-8") as fh:
            js_src = fh.read()
        self.assertNotIn("innerHTML", js_src)
        self.assertIn(".pool-window, .mq-window", js_src)
        self.assertIn("detail-plans", js_src)
        self.assertIn("plan-pill", js_src)
        self.assertIn("quota-pill", js_src)
        for key, hex_color in ranges.AGENT_COLORS.items():
            self.assertIn(f'{key}: "{hex_color}"', js_src)

    def test_tooltip_css_fixes_vertical_wrapping_bug(self):
        css = dashboard_view.CSS
        self.assertNotIn("width: 14.5rem", css)
        tooltip_block = css[css.index(".chart-tooltip {"):css.index("/* Ranking */")]
        self.assertIn("min-width: 15.5rem;", tooltip_block)
        self.assertIn("width: max-content;", tooltip_block)
        self.assertIn("max-width: min(26rem, calc(100vw - 1.5rem));", tooltip_block)
        self.assertIn("word-break: normal;", tooltip_block)
        self.assertIn("overflow-wrap: break-word;", tooltip_block)
        self.assertNotIn("overflow-wrap: anywhere", tooltip_block)
        self.assertIn("flex: 1 1 auto;", tooltip_block)
        self.assertIn("min-width: 6.5rem;", tooltip_block)
        self.assertIn("flex-wrap: wrap;", tooltip_block)
        self.assertIn("gap: 0.2rem 1rem;", tooltip_block)

    def test_bottom_sections_cv_zinc_styling_and_hairline_borders(self):
        ctx = self._minimal_ctx()
        rng = ctx["ranges"]["this_week"]
        rng["members"][0]["models"] = [
            {
                "model": "claude-sonnet-5.5", "provider": "anthropic", "provider_color": "#d97706",
                "tokens": 900, "cost": 0.4, "share": 75.0,
            },
            {
                "model": "gpt-6.2-sol", "provider": "openai",
                "tokens": 300, "cost": 0.1, "share": 25.0,
            },
        ]
        rng["members"][0]["devices"] = [{"tokens": 1200, "cost": 0.5}]
        ctx["members"][0]["devices"] = [{
            "device_name": "Payton-Mac", "os": "macos", "generated_by": "kanjo 0.9.0",
            "timezone": "America/Toronto", "received_at": NOW,
            "all_time_tokens": 5000, "all_time_cost": 2.5,
        }]
        rng["models"] = [
            {
                "model": "claude-sonnet-5.5", "provider": "anthropic", "provider_color": "#d97706",
                "tokens": 900, "cost": 0.4, "share": 75.0, "users": 2,
            },
            {
                "model": "gpt-6.2-sol", "provider": "openai",
                "tokens": 300, "cost": 0.1, "share": 25.0, "users": 1,
            },
        ]
        page = dashboard_view.render_page(ctx)
        # No legacy dashed borders in CSS
        self.assertNotIn("1px dashed", dashboard_view.CSS)
        # Expanded member detail model table: provider dot, mini share bar, monospace tokens & approx cost
        self.assertIn('class="detail-table-card"', page)
        self.assertIn('class="mini-table detail-table"', page)
        self.assertIn('class="color-dot detail-model-dot" style="background: #d97706;"', page)
        self.assertIn('class="color-dot detail-model-dot" style="background: #10b981;"', page)
        self.assertIn('class="detail-mini-track"', page)
        self.assertIn('class="text-right detail-cost">≈ $0.40</td>', page)
        # Device sub-cards with monospace pills
        self.assertIn('class="device-pills"', page)
        self.assertIn('<span class="device-pill">macOS</span>', page)
        self.assertIn('<span class="device-pill">kanjo 0.9.0</span>', page)
        self.assertIn('<span class="device-pill">America/Toronto</span>', page)
        # Mini sparkline wrapped in bordered panel
        self.assertIn('class="mini-chart-panel"', page)
        # Model ranking in cv.paytonpei.top breakdown table style
        self.assertIn('class="model-rank-table"', page)
        self.assertIn('class="mr-row"', page)
        self.assertIn('<span class="bd-pill model-provider-pill">Anthropic</span>', page)
        self.assertIn('<span class="bd-pill model-provider-pill">OpenAI</span>', page)
        self.assertIn('<span class="model-users-pill">2 人</span>', page)
        # Heatmap card class
        self.assertIn('class="card heatmap-card"', page)

    def test_interactive_filter_attributes_and_dashboard_js_drilldown_support(self):
        ctx = self._minimal_ctx()
        rng = ctx["ranges"]["this_week"]
        rng["agents"] = [{
            "key": "claude", "label": "Claude Code", "tokens": 1200, "cost": 0.5,
            "share": 100.0, "color": "#d97757", "models": ["claude-sonnet-4"],
            "models_total": 1, "members": ["Alice"], "users": 1,
        }]
        rng["providers"] = [{
            "key": "anthropic", "label": "Anthropic", "tokens": 1200, "cost": 0.5,
            "share": 100.0, "color": "#d97706", "models": ["claude-sonnet-4"],
            "models_total": 1,
        }]
        page = dashboard_view.render_page(ctx)
        body = page[page.index("<body>"):page.index('<script type="application/json"')]
        # Segments, legend buttons, and breakdown rows carry data-filter-kind/key & aria-pressed
        self.assertIn('data-filter-kind="agent" data-filter-key="claude"', body)
        self.assertIn('data-filter-kind="provider" data-filter-key="anthropic"', body)
        self.assertIn('class="dist-legend-item" aria-pressed="false" data-filter-kind="agent" data-filter-key="claude"', body)
        self.assertIn('class="bd-row" role="button" tabindex="0" aria-pressed="false" aria-expanded="false" data-filter-kind="provider" data-filter-key="anthropic"', body)
        self.assertIn('class="bd-chevron"', body)

        # dashboard.js implements cross-filtering, inline drill-down, URL sync, Escape clear, and stays XSS-safe
        js_path = os.path.join(os.path.dirname(__file__), "..", "family_server", "static", "dashboard.js")
        with open(js_path, encoding="utf-8") as fh:
            js_src = fh.read()
        self.assertNotIn("innerHTML", js_src)
        self.assertNotIn("eval(", js_src)
        for marker in (
            "renderDrilldownDrawer",
            "renderFilterBar",
            "成员用量分布",
            "显示全部 ×",
            "无该项用量",
            "by_provider",
            "by_agent",
            "member_rows",
            "parseFilterParam",
            "filter-bar",
            "bd-drilldown",
            "model-rank-table",
            "detail-table-card",
            "device-pill",
            "mini-chart-panel",
            'ev.key === "Escape"',
            "replaceState",
        ):
            self.assertIn(marker, js_src)


class RoundingTests(unittest.TestCase):
    def test_halves_go_up_as_in_the_page_script(self):
        from family_server.dashboard import format_tokens
        from family_server.dashboard_view import format_approx_cost
        self.assertEqual([format_tokens(n) for n in (999, 1249, 1250, 1_125_000, 2_500_000_000)],
                         ["999", "1.2k", "1.3k", "1.13M", "2.50B"])
        self.assertEqual([format_approx_cost(c) for c in (0, 3.5, 12.5, 1220, 1234567.5)],
                         ["≈ $0", "≈ $3.50", "≈ $13", "≈ $1,220", "≈ $1,234,568"])


if __name__ == "__main__":
    unittest.main()
