"""Tests for server configuration validation, CSP header generation, and authDomain validation."""

import io
import json
import os
import sys
import tempfile
import unittest
from unittest.mock import patch

from family_server.__main__ import main
from family_server.dashboard import make_dashboard_handler
from family_server.validation import validate_auth_domain, validate_serve_env


class TestServerConfig(unittest.TestCase):
    def test_missing_required_env_fails_with_all_names_listed(self):
        # 1. Direct validation function check
        errors, cfg = validate_serve_env(
            public_origin=None,
            firebase_config_raw=None,
            admin_emails=None,
        )
        self.assertEqual(len(errors), 3)
        joined_errors = "\n".join(errors)
        self.assertIn("FAMILY_PUBLIC_ORIGIN", joined_errors)
        self.assertIn("FIREBASE_WEB_CONFIG_JSON", joined_errors)
        self.assertIn("FAMILY_ADMIN_EMAILS", joined_errors)

        # 2. CLI serve subcommand execution check
        with tempfile.TemporaryDirectory() as tmp_dir:
            db_path = os.path.join(tmp_dir, "test.db")
            captured_err = io.StringIO()
            with patch.dict(os.environ, {}, clear=True), \
                 patch("sys.stderr", captured_err):
                with self.assertRaises(SystemExit) as ctx:
                    main(["--db", db_path, "serve"])
                self.assertNotEqual(ctx.exception.code, 0)
                err_out = captured_err.getvalue()
                self.assertIn("FAMILY_PUBLIC_ORIGIN", err_out)
                self.assertIn("FIREBASE_WEB_CONFIG_JSON", err_out)
                self.assertIn("FAMILY_ADMIN_EMAILS", err_out)

    def test_member_subcommand_does_not_require_serve_env(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            db_path = os.path.join(tmp_dir, "test.db")
            with patch.dict(os.environ, {}, clear=True):
                # member list should succeed even without any serve environment variables
                res = main(["--db", db_path, "member", "list"])
                self.assertEqual(res, 0)

    def test_csp_uses_auth_domain(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            db_path = os.path.join(tmp_dir, "test.db")
            custom_auth_domain = "custom-tenant.firebaseapp.com"
            config = {
                "apiKey": "dummy-api-key",
                "authDomain": custom_auth_domain,
                "projectId": "custom-tenant",
            }
            handler_cls = make_dashboard_handler(
                db_path=db_path,
                firebase_config=config,
                project_id="custom-tenant",
                admin_emails={"admin@example.com"},
                public_origin="https://usage.example.com",
            )
            csp = handler_cls.csp_header
            self.assertIn(f"frame-src https://{custom_auth_domain}", csp)

    def test_bad_auth_domain_rejected(self):
        bad_domains = [
            "example.com; script-src 'unsafe-inline'",
            "example.com\r\nX-Injected: 1",
            "example.com\nX-Injected: 1",
            "https://example.com",
            "http://example.com",
            "example.com/some/path",
            "example.com:8080",
            "example..com",
            "-example.com",
            "",
            "   ",
        ]

        for bad in bad_domains:
            self.assertFalse(validate_auth_domain(bad), f"Expected {bad!r} to be rejected")

        # make_dashboard_handler must raise ValueError on bad authDomain
        with tempfile.TemporaryDirectory() as tmp_dir:
            db_path = os.path.join(tmp_dir, "test.db")
            for bad in [
                "example.com; script-src *",
                "https://auth.example.com",
                "auth.example.com\r\nBad: True",
            ]:
                bad_config = {
                    "apiKey": "dummy",
                    "authDomain": bad,
                    "projectId": "demo",
                }
                with self.assertRaises(ValueError):
                    make_dashboard_handler(
                        db_path=db_path,
                        firebase_config=bad_config,
                        project_id="demo",
                        admin_emails={"admin@example.com"},
                        public_origin="https://usage.example.com",
                    )


class TestListenerDefaults(unittest.TestCase):
    def test_server_listeners_default_to_loopback(self):
        import inspect
        from family_server.server import start_servers
        defaults = inspect.signature(start_servers).parameters
        self.assertEqual(defaults['api_host'].default, '127.0.0.1')
        self.assertEqual(defaults['dashboard_host'].default, '127.0.0.1')


class TestOptionalConfigAndSettingsCLI(unittest.TestCase):
    def test_validate_serve_env_token_mode(self):
        # Missing token fails
        errors, cfg = validate_serve_env(auth_mode="token", dashboard_token=None)
        self.assertEqual(cfg, {})
        self.assertEqual(len(errors), 1)
        self.assertIn("FAMILY_DASHBOARD_TOKEN", errors[0])

        # Token set without public_origin succeeds
        errors, cfg = validate_serve_env(
            auth_mode="token",
            dashboard_token="super-secret-token-1234",
        )
        self.assertEqual(errors, [])

        # Invalid public_origin in token mode still fails
        errors, _ = validate_serve_env(
            auth_mode="token",
            dashboard_token="super-secret-token-1234",
            public_origin="ftp://bad.local",
        )
        self.assertEqual(len(errors), 1)
        self.assertIn("FAMILY_PUBLIC_ORIGIN", errors[0])

    def test_validate_serve_env_none_mode_and_invalid_flags(self):
        errors, cfg = validate_serve_env(auth_mode="none")
        self.assertEqual(errors, [])
        self.assertEqual(cfg, {})

        errors, _ = validate_serve_env(
            auth_mode="bogus",
            antigravity="maybe",
            allow_anonymous_settings="nope",
        )
        joined = "\n".join(errors)
        self.assertIn("FAMILY_AUTH_MODE", joined)
        self.assertIn("FAMILY_ANTIGRAVITY", joined)
        self.assertIn("FAMILY_ALLOW_ANONYMOUS_SETTINGS", joined)

    def test_antigravity_aliases_and_token_parsing(self):
        from family_server.validation import normalize_antigravity_mode, parse_dashboard_tokens

        self.assertEqual(normalize_antigravity_mode(None), "auto")
        self.assertEqual(normalize_antigravity_mode("auto"), "auto")
        for val in ("on", "1", "true", "TRUE", "yes"):
            self.assertEqual(normalize_antigravity_mode(val), "on")
        for val in ("off", "0", "false", "FALSE", "no"):
            self.assertEqual(normalize_antigravity_mode(val), "off")
        self.assertIsNone(normalize_antigravity_mode("invalid"))

        self.assertEqual(parse_dashboard_tokens(" tok1 , tok2 ,, "), ["tok1", "tok2"])
        self.assertEqual(parse_dashboard_tokens(""), [])

    def test_cli_serve_token_missing_fails(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            db_path = os.path.join(tmp_dir, "test.db")
            captured_err = io.StringIO()
            with patch.dict(os.environ, {"FAMILY_AUTH_MODE": "token"}, clear=True), \
                 patch("sys.stderr", captured_err):
                with self.assertRaises(SystemExit) as ctx:
                    main(["--db", db_path, "serve"])
                self.assertNotEqual(ctx.exception.code, 0)
                self.assertIn("FAMILY_DASHBOARD_TOKEN", captured_err.getvalue())

    def test_settings_cli_get_and_set(self):
        with tempfile.TemporaryDirectory() as tmp_dir:
            db_path = os.path.join(tmp_dir, "settings_cli.db")

            def run_settings(args):
                out = io.StringIO()
                err = io.StringIO()
                with patch.dict(os.environ, {}, clear=True), \
                     patch.object(sys, "stdout", out), \
                     patch.object(sys, "stderr", err):
                    code = main(["--db", db_path] + args)
                return code, out.getvalue(), err.getvalue()

            # 1. Get defaults
            code, out, _ = run_settings(["settings", "get"])
            self.assertEqual(code, 0)
            self.assertIn("cycle_anchor_day: (not set)", out)
            self.assertIn("tracking_start: (not set)", out)

            # 2. Set valid values
            code, out, _ = run_settings([
                "settings", "set",
                "--cycle-anchor-day", "15",
                "--tracking-start", "2026-11-09",
                "--timezone", "Asia/Shanghai",
            ])
            self.assertEqual(code, 0)
            self.assertIn("cycle_anchor_day: 15", out)
            self.assertIn("tracking_start: 2026-11-09", out)
            self.assertIn("timezone: Asia/Shanghai", out)

            # 3. Get reflects persisted settings
            code, out, _ = run_settings(["settings", "get"])
            self.assertEqual(code, 0)
            self.assertIn("cycle_anchor_day: 15", out)
            self.assertIn("tracking_start: 2026-11-09", out)
            self.assertIn("timezone: Asia/Shanghai", out)

            # 4. Clear tracking_start
            code, out, _ = run_settings(["settings", "set", "--clear-tracking-start"])
            self.assertEqual(code, 0)
            self.assertIn("tracking_start: (not set)", out)

            # 5. Validation failures
            code, _, err = run_settings(["settings", "set"])
            self.assertEqual(code, 1)
            self.assertIn("at least one setting", err)

            code, _, err = run_settings(["settings", "set", "--cycle-anchor-day", "32"])
            self.assertEqual(code, 1)
            self.assertIn("1 and 31", err)

            code, _, err = run_settings(["settings", "set", "--tracking-start", "2026-13-40"])
            self.assertEqual(code, 1)
            self.assertIn("YYYY-MM-DD", err)

            code, _, err = run_settings(["settings", "set", "--timezone", "Mars/Olympus"])
            self.assertEqual(code, 1)
            self.assertIn("invalid IANA timezone", err)
