"""Phone layout: install manifest and icons, tab bar, quota tanks, error pages, wide-layout isolation."""

import json
import os
import re
import struct
import tempfile
import unittest
import urllib.error
import urllib.request

from family_server import dashboard_view, pages_view, phone_view
from family_server.server import start_servers, stop_servers

STATIC = os.path.join(os.path.dirname(phone_view.__file__), "static")


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


class PhoneRouteTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        cls.api, cls.dash, _, cls.port = start_servers(
            os.path.join(cls.tmp.name, "p.db"), api_port=0, dashboard_port=0,
            auth_mode="token", dashboard_tokens=["phone-test-token-123456"],
        )

    @classmethod
    def tearDownClass(cls):
        stop_servers(cls.api, cls.dash)
        cls.tmp.cleanup()

    def _open(self, path, data=None, headers=None):
        req = urllib.request.Request(f"http://127.0.0.1:{self.port}{path}", data=data, headers=headers or {})
        opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), _NoRedirect)
        try:
            with opener.open(req, timeout=10) as resp:
                return resp.status, resp.headers, resp.read()
        except urllib.error.HTTPError as err:
            with err:
                return err.code, err.headers, err.read()

    def _login(self):
        _, headers, _ = self._open("/auth/session", json.dumps({"token": "phone-test-token-123456"}).encode(), {
            "Content-Type": "application/json", "Accept": "application/json",
            "Origin": f"http://127.0.0.1:{self.port}"})
        return {"Cookie": headers["Set-Cookie"].split(";")[0]}

    def test_manifest_and_icons_are_public_and_match(self):
        status, headers, body = self._open("/static/manifest.webmanifest")
        self.assertEqual(status, 200)
        self.assertEqual(headers["Content-Type"], "application/manifest+json")
        manifest = json.loads(body)
        self.assertEqual((manifest["start_url"], manifest["scope"], manifest["display"]), ("/", "/", "standalone"))
        self.assertEqual({(i["sizes"], i["purpose"]) for i in manifest["icons"]},
                         {("192x192", "any"), ("512x512", "any"), ("192x192", "maskable"), ("512x512", "maskable")})
        for icon in manifest["icons"]:
            with self.subTest(icon=icon["src"]):
                status, headers, png = self._open(icon["src"])
                self.assertEqual((status, headers["Content-Type"]), (200, "image/png"))
                self.assertEqual("%dx%d" % struct.unpack(">II", png[16:24]), icon["sizes"])

    def test_dashboard_itself_still_needs_a_login(self):
        status, headers, _ = self._open("/")
        self.assertEqual((status, headers["Location"]), (302, "/login"))

    def test_every_page_links_the_manifest_and_theme_colours(self):
        cookie = self._login()
        pages = {"/login": None, "/": cookie, "/settings": cookie, "/nope": cookie}
        for path, headers in pages.items():
            with self.subTest(path=path):
                status, resp_headers, body = self._open(path, headers=headers)
                page = body.decode("utf-8")
                self.assertEqual(status, 404 if path == "/nope" else 200)
                self.assertEqual(page.count('<link rel="manifest" href="/static/manifest.webmanifest">'), 1)
                self.assertEqual(page.count('name="viewport"'), 1)
                self.assertIn("viewport-fit=cover", page)
                self.assertRegex(page, r'prefers-color-scheme: light\)" content="#E9F2F1"')
                self.assertRegex(page, r'prefers-color-scheme: dark\)" content="#071317"')
                self.assertNotIn("serviceWorker", page)
                self.assertIn("default-src 'self'", resp_headers["Content-Security-Policy"])

    def test_error_page_keeps_its_heading_and_adds_a_way_back(self):
        _, _, body = self._open("/nope", headers=self._login())
        page = body.decode("utf-8")
        self.assertIn("<h1>404 Not Found</h1>", page)
        self.assertIn('<p>找不到这个页面</p><a href="/">返回看板</a>', page)


class PhoneMarkupTests(unittest.TestCase):
    def test_wide_layout_gets_no_phone_rules(self):
        """Outside the phone media queries the style sheets may only hide phone-only elements."""
        for name in ("DASHBOARD_PHONE_CSS", "LOGIN_PHONE_CSS", "SETTINGS_PHONE_CSS", "ERROR_PHONE_CSS"):
            with self.subTest(css=name):
                css = re.sub(r"/\*.*?\*/", "", getattr(phone_view, name), flags=re.S)
                css = re.sub(r'url\("[^"]*"\)', "none", css)
                self.assertEqual(css.count("{"), css.count("}"))
                outside, depth, block, header = [], 0, "", ""
                for ch in css:
                    if ch == "{":
                        depth += 1
                        if depth == 1:
                            header, block = block.strip(), ""
                            continue
                    elif ch == "}":
                        depth -= 1
                        if depth == 0:
                            if not (header.startswith("@media") and re.search(r"max-width: (720px|17em)", header)):
                                outside.append((header, " ".join(block.split())))
                            block = ""
                            continue
                    block += ch
                self.assertEqual(outside, [
                    (".phone-only", "display: none;"),
                    ("@media (min-width: 721px)",
                     "html { padding-left: env(safe-area-inset-left); padding-right: env(safe-area-inset-right); }"),
                ])

    def test_styles_load_nothing_external(self):
        for css in (dashboard_view.CSS, phone_view.LOGIN_PHONE_CSS, phone_view.SETTINGS_PHONE_CSS):
            for url in re.findall(r'url\("([^"]*)"\)', css):
                self.assertTrue(url.startswith("data:image/svg+xml,"), url)
            self.assertNotIn("@import", css)
            self.assertNotIn("@font-face", css)

    def test_tank_level_is_what_is_left(self):
        for used, left, level, flagged in (
            (13.0, "0.870", "normal", False), (79.9, "0.201", "normal", False), (80.0, "0.200", "warning", False),
            (95.0, "0.050", "critical", True), (140.0, "0.000", "critical", True), (-5.0, "1.000", "normal", False),
        ):
            with self.subTest(used=used):
                out = phone_view.tank_water(used)
                self.assertIn(f"--left: {left};", out)
                self.assertIn(f'data-level="{level}"', out)
                self.assertEqual("快用完" in out, flagged)

    def test_tabs_hide_with_their_sections(self):
        def visible(markup):
            return re.findall(r'data-tab="([a-z-]+)"(?: aria-current="true")?>', markup)

        self.assertEqual(visible(phone_view.render_tab_bar(True, True)),
                         ["view-overview", "quota", "ranking", "trend", "analysis"])
        self.assertEqual(visible(phone_view.render_tab_bar(False, True)),
                         ["view-overview", "ranking", "trend", "analysis"])
        self.assertEqual(visible(phone_view.render_tab_bar(True, False)), ["view-overview", "quota"])

    def test_script_and_server_agree_on_section_ids(self):
        with open(os.path.join(STATIC, "dashboard.js"), encoding="utf-8") as f:
            script = f.read()
        with open(dashboard_view.__file__, encoding="utf-8") as f:
            view = f.read()
        for section in ("trend", "ranking", "analysis"):
            self.assertIn(f'sec.id = "{section}";', script)
            self.assertIn(f'<section class="card {section}" id="{section}">', view)
        self.assertIn(f'"(max-width: {phone_view.PHONE_MAX_WIDTH}px)"', script)

    def test_error_text_is_escaped(self):
        page = phone_view.render_error_html("<b>", "<i>", link='/"x').decode("utf-8")
        self.assertIn("<h1>&lt;b&gt;</h1>", page)
        self.assertIn("<p>&lt;i&gt;</p>", page)
        self.assertIn('href="/&quot;x"', page)

    def test_login_page_uses_the_phone_card(self):
        page = pages_view.render_login_html({}, auth_mode="token")
        self.assertIn('<main class="login-card water-hero">', page)


if __name__ == "__main__":
    unittest.main()
