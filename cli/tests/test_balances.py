import io
import json
import os
import shutil
import stat
import tempfile
import unittest
from datetime import datetime, timezone
from unittest import mock

from kanjo import balances, export


class BalancesTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="kanjo-balances-")
        self.data_dir = os.path.join(self.tmp, "data")
        os.makedirs(self.data_dir, exist_ok=True)
        self.env = mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": self.data_dir,
            "KANJO_NO_NETWORK": "1",
        })
        self.env.start()

    def tearDown(self):
        self.env.stop()
        shutil.rmtree(self.tmp, ignore_errors=True)

    def test_parse_deepseek_balance_prefers_positive_and_falls_back_to_cny(self):
        now = datetime(2026, 12, 15, 1, 0, tzinfo=timezone.utc).timestamp()
        payload = {
            "is_available": True,
            "balance_infos": [
                {
                    "currency": "CNY",
                    "total_balance": "36.63",
                    "granted_balance": "0.00",
                    "topped_up_balance": "36.63",
                },
                {
                    "currency": "USD",
                    "total_balance": "0.00",
                    "granted_balance": "0.00",
                    "topped_up_balance": "0.00",
                },
            ],
        }
        entries = balances.parse_deepseek_balance(payload, now=now)
        self.assertEqual(len(entries), 1)
        self.assertEqual(entries[0]["provider"], "deepseek")
        self.assertEqual(entries[0]["label"], "DeepSeek")
        self.assertEqual(entries[0]["balance"], 36.63)
        self.assertEqual(entries[0]["currency"], "CNY")
        self.assertEqual(entries[0]["granted"], 0.0)
        self.assertEqual(entries[0]["topped_up"], 36.63)
        self.assertEqual(entries[0]["fetched_at"], "2026-12-15T01:00:00Z")
        self.assertEqual(entries[0]["source"], "live")

        zero_payload = {
            "balance_infos": [
                {"currency": "USD", "total_balance": "0.00"},
                {"currency": "CNY", "total_balance": "0.00"},
            ]
        }
        zero_entries = balances.parse_deepseek_balance(zero_payload, now=now)
        self.assertEqual(len(zero_entries), 1)
        self.assertEqual(zero_entries[0]["currency"], "CNY")
        self.assertEqual(zero_entries[0]["balance"], 0.0)

    def test_parse_openrouter_and_moonshot(self):
        now = datetime(2026, 12, 15, 1, 0, tzinfo=timezone.utc).timestamp()
        or_entries = balances.parse_openrouter_balance(
            {"data": {"total_credits": 25.0, "total_usage": 10.65}}, now=now
        )
        self.assertEqual(len(or_entries), 1)
        self.assertEqual(or_entries[0]["provider"], "openrouter")
        self.assertEqual(or_entries[0]["balance"], 14.35)
        self.assertEqual(or_entries[0]["currency"], "USD")

        ms_entries = balances.parse_moonshot_balance(
            {"data": {"available_balance": 48.2, "voucher_balance": 10.0, "cash_balance": 38.2}},
            now=now,
        )
        self.assertEqual(len(ms_entries), 1)
        self.assertEqual(ms_entries[0]["provider"], "moonshot")
        self.assertEqual(ms_entries[0]["balance"], 48.2)
        self.assertEqual(ms_entries[0]["currency"], "CNY")
        self.assertEqual(ms_entries[0]["granted"], 10.0)
        self.assertEqual(ms_entries[0]["topped_up"], 38.2)

    def test_fetch_respects_no_network_and_caches_with_0600_no_secrets(self):
        now = 1765760400.0
        secret = "sk-super-secret-deepseek-token-999"
        calls = []

        class FakeResp:
            def __init__(self, body, url):
                self._body = json.dumps(body).encode("utf-8")
                self._url = url
            def geturl(self):
                return self._url
            def read(self, _n):
                return self._body
            def __enter__(self):
                return self
            def __exit__(self, *args):
                return False

        def fake_urlopen(req, timeout=None, context=None):
            calls.append((req.full_url, req.get_header("Authorization")))
            return FakeResp({
                "is_available": True,
                "balance_infos": [{"currency": "CNY", "total_balance": "36.63", "granted_balance": "0", "topped_up_balance": "36.63"}],
            }, "https://api.deepseek.com/user/balance")

        # Offline skips network
        with mock.patch("urllib.request.urlopen", side_effect=fake_urlopen):
            self.assertEqual(balances.fetch_all_balances(now=now), [])
            self.assertEqual(calls, [])

        # Live fetch with key writes 0600 cache without secret
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0", "KANJO_DEEPSEEK_API_KEY": secret}), \
                mock.patch("urllib.request.urlopen", side_effect=fake_urlopen):
            live = balances.fetch_all_balances(now=now)
        self.assertEqual(len(live), 1)
        self.assertEqual(live[0]["source"], "live")
        self.assertEqual(live[0]["balance"], 36.63)

        cache_path = balances.balance_cache_path()
        self.assertTrue(os.path.isfile(cache_path))
        if os.name != "nt":
            self.assertEqual(stat.S_IMODE(os.stat(cache_path).st_mode), 0o600)
        with open(cache_path, "r", encoding="utf-8") as fh:
            raw = fh.read()
        self.assertNotIn(secret, raw)

        # Within TTL -> cache hit, no network call
        calls.clear()
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0", "KANJO_DEEPSEEK_API_KEY": secret}), \
                mock.patch("urllib.request.urlopen", side_effect=fake_urlopen):
            cached = balances.fetch_all_balances(now=now + 60)
        self.assertEqual(calls, [])
        self.assertEqual(cached[0]["source"], "cache")
        self.assertEqual(cached[0]["balance"], 36.63)

    def test_failed_check_is_not_repeated_on_every_export(self):
        now = 1765760400.0
        calls = []

        def unreachable(req, timeout=None, context=None):
            calls.append(req.full_url)
            raise TimeoutError("timed out")

        entry = {"provider": "deepseek", "label": "DeepSeek", "balance": 36.63, "currency": "CNY",
                 "fetched_at": "2026-12-15T00:00:00Z", "source": "live"}
        old = {"version": 1, "fetched_at": now - 3600, "providers": {"deepseek": [entry]},
               "provider_fetched_at": {"deepseek": now - 3600}}
        for before, shown in ((None, []), (old, [36.63])):
            with self.subTest(cached=bool(before)):
                calls.clear()
                if before:
                    balances.save_balance_cache(before)
                with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0", "KANJO_DEEPSEEK_API_KEY": "sk-x"}), \
                        mock.patch("urllib.request.urlopen", side_effect=unreachable):
                    for later in (0, 60, 299):
                        found = balances.fetch_all_balances(now=now + later)
                        self.assertEqual([item["balance"] for item in found], shown)
                    self.assertEqual(len(calls), 1)
                    balances.fetch_all_balances(now=now + 301)
                    self.assertEqual(len(calls), 2)

    def test_no_key_leaves_no_cache_file(self):
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "0"}):
            self.assertEqual(balances.fetch_all_balances(now=1765760400.0), [])
        self.assertFalse(os.path.exists(balances.balance_cache_path()))

    def test_stale_balance_evicted_after_14_days(self):
        now = 1765760400.0
        old = now - 15 * 86400
        balances.save_balance_cache({
            "version": 1,
            "fetched_at": old,
            "providers": {
                "deepseek": [{
                    "provider": "deepseek",
                    "label": "DeepSeek",
                    "balance": 36.63,
                    "currency": "CNY",
                    "fetched_at": "2026-11-30T00:00:00Z",
                    "source": "live",
                }],
            },
            "provider_fetched_at": {"deepseek": old},
        })
        self.assertEqual(balances.fetch_all_balances(now=now, no_network=True), [])

    def test_load_key_isolation_when_data_dir_set(self):
        opened = []
        real_open = open

        def tracking(path, *args, **kwargs):
            opened.append(os.path.abspath(os.fspath(path)))
            return real_open(path, *args, **kwargs)

        with mock.patch.dict(os.environ, {
            "KANJO_DATA_DIR": self.data_dir,
            "DEEPSEEK_API_KEY": "should-be-ignored-in-isolation",
            "OPENROUTER_API_KEY": "should-be-ignored-in-isolation",
            "MOONSHOT_API_KEY": "should-be-ignored-in-isolation",
        }, clear=True), mock.patch("builtins.open", tracking):
            self.assertIsNone(balances._load_deepseek_key())
            self.assertIsNone(balances._load_openrouter_key())
            self.assertIsNone(balances._load_moonshot_key())
        self.assertEqual(opened, [])

    def test_source_fingerprint_tracks_balance_cache(self):
        before = export.source_fingerprint(dirs={"antigravity": []})
        balances.save_balance_cache({
            "version": 1,
            "fetched_at": 1.0,
            "providers": {
                "deepseek": [{
                    "provider": "deepseek",
                    "label": "DeepSeek",
                    "balance": 36.63,
                    "currency": "CNY",
                    "fetched_at": "2026-12-15T01:00:00Z",
                    "source": "live",
                }]
            },
            "provider_fetched_at": {"deepseek": 1.0},
        })
        after = export.source_fingerprint(dirs={"antigravity": []})
        self.assertNotEqual(before, after)


if __name__ == "__main__":
    unittest.main()
