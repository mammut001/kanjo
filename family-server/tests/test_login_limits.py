"""Limits that hold back callers who have not signed in."""

import base64
import json
import os
import socket
import tempfile
import unittest
import urllib.error
import urllib.request

from family_server import auth
from family_server.rate_limit import RateLimiter
from family_server.server import start_servers, stop_servers


class LoginLimitTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.api, self.dash, _, self.port = start_servers(
            os.path.join(self.tmp.name, "limits.db"), api_port=0, dashboard_port=0,
            auth_mode="token", dashboard_tokens=["shared-secret-token-123"])
        self.addCleanup(stop_servers, self.api, self.dash)

    def test_token_guesses_cannot_change_their_address(self):
        statuses = []
        for guess in range(12):
            request = urllib.request.Request(
                "http://127.0.0.1:%d/auth/session" % self.port, method="POST",
                data=json.dumps({"token": "guess-%d" % guess}).encode(),
                headers={"Content-Type": "application/json", "Origin": "http://127.0.0.1:%d" % self.port,
                         "CF-Connecting-IP": "203.0.113.%d" % guess})
            with self.assertRaises(urllib.error.HTTPError) as caught:
                urllib.request.urlopen(request, timeout=10)
            statuses.append(caught.exception.code)
            caught.exception.close()
        self.assertEqual(statuses, [401] * 10 + [429] * 2)

    def test_silent_connections_are_dropped(self):
        for server in (self.api, self.dash):
            self.assertEqual(server.RequestHandlerClass.timeout, 30)
            server.RequestHandlerClass.timeout = 0.2
            with socket.create_connection(server.server_address, timeout=10) as conn:
                conn.sendall(b"POST /auth/session HTTP/1.1\r\n")
                self.assertEqual(conn.recv(100), b"")


class RateLimiterMemoryTest(unittest.TestCase):
    def test_quiet_keys_are_forgotten(self):
        limiter = RateLimiter(window_seconds=60, max_requests=1)
        for n in range(100):
            limiter.check_and_record("key-%d" % n, now=1000 + n / 10)
        self.assertEqual(limiter.check_and_record("late", now=1062), (True, 0.0))
        self.assertLess(len(limiter._records), 100)
        self.assertFalse(limiter.check_and_record("key-99", now=1063)[0])  # still inside its window
        limiter.check_and_record("later", now=1200)
        self.assertEqual(list(limiter._records), ["later"])


class KeyFetchTest(unittest.TestCase):
    def setUp(self):
        self.manager = auth.JWKManager()
        self.fetched = []

    def test_unknown_key_ids_do_not_fetch_every_time(self):
        def fetch(now):
            self.fetched.append(now)
            self.manager._cache = {"known": (1, 1)}
            self.manager._expires_at = now + 3600

        self.manager._fetch_keys = fetch
        for n in range(20):
            self.assertIsNone(self.manager.get_jwk("made-up-%d" % n))
        self.assertEqual(self.manager.get_jwk("known"), (1, 1))
        self.assertEqual(len(self.fetched), 1)

        self.manager._next_fetch_at = 0  # the pause is over: a rotated key is found
        self.manager._fetch_keys = lambda now: self.manager._cache.update(rotated=(2, 2))
        self.assertEqual(self.manager.get_jwk("rotated"), (2, 2))

    def test_failed_fetch_is_not_repeated_at_once(self):
        self.manager._fetch_keys = self.fetched.append
        for _ in range(5):
            self.assertIsNone(self.manager.get_jwk("known"))
        self.assertEqual(len(self.fetched), 1)

    def test_token_header_must_be_an_object(self):
        header = base64.urlsafe_b64encode(b"[1]").decode().rstrip("=")
        ok, error, claims = auth.verify_firebase_id_token(header + ".e30.AA", "p", {"a@example.com"}, self.manager)
        self.assertFalse(ok)
        self.assertIn("header", error)
        self.assertIsNone(claims)


if __name__ == "__main__":
    unittest.main()
