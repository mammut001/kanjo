"""Weekly public price refresh: schedule, validation, layering and off switches."""

import io
import json
import os
import tempfile
import unittest
from unittest import mock

from tests import support  # noqa: F401  (keeps data dirs off the real home)
from kanjo import price_refresh as pr
from kanjo.config import Config
from kanjo.pricing import PriceBook

DAY = 24 * 3600.0
NOW = 1_800_000_000.0


def models(n=pr.MIN_MODELS, **extra):
    table = {"vendor/model-%d" % i: {"in": 1.0, "out": 2.0} for i in range(n)}
    table.update(extra)
    return table


class PriceRefreshCase(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="kanjo-prices-")
        self.addCleanup(tmp.cleanup)
        self.dir = tmp.name
        env = mock.patch.dict(os.environ, {"KANJO_DATA_DIR": self.dir})
        env.start()
        self.addCleanup(env.stop)
        os.environ.pop("KANJO_NO_NETWORK", None)

    def write(self, name, doc):
        path = os.path.join(self.dir, name)
        with open(path, "w", encoding="utf-8") as handle:
            json.dump(doc, handle)
        return path


class ScheduleTests(PriceRefreshCase):
    def test_checks_once_a_week(self):
        fetch = mock.Mock(return_value=models())
        self.assertTrue(pr.refresh_if_due(now=NOW, fetch=fetch))
        for later in (60, DAY, 6.9 * DAY):
            self.assertFalse(pr.refresh_if_due(now=NOW + later, fetch=fetch))
        self.assertEqual(fetch.call_count, 1)
        pr.refresh_if_due(now=NOW + 7 * DAY, fetch=fetch)
        self.assertEqual(fetch.call_count, 2)

    def test_same_prices_leave_the_file_alone(self):
        fetch = mock.Mock(return_value=models())
        pr.refresh_if_due(now=NOW, fetch=fetch)
        before = os.stat(pr.live_pricing_path()).st_mtime_ns
        self.assertFalse(pr.refresh_if_due(now=NOW + 8 * DAY, fetch=fetch))
        self.assertEqual(os.stat(pr.live_pricing_path()).st_mtime_ns, before)

    def test_failure_keeps_last_table_and_retries_next_day(self):
        pr.refresh_if_due(now=NOW, fetch=lambda: models())
        good = pr.load_live()
        bad = mock.Mock(side_effect=OSError("offline"))
        self.assertFalse(pr.refresh_if_due(now=NOW + 8 * DAY, fetch=bad))
        self.assertFalse(pr.refresh_if_due(now=NOW + 8 * DAY + 3600, fetch=bad))
        self.assertEqual(bad.call_count, 1)
        self.assertEqual(pr.load_live(), good)
        pr.refresh_if_due(now=NOW + 9.1 * DAY, fetch=bad)
        self.assertEqual(bad.call_count, 2)

    def test_a_clock_that_was_far_ahead_does_not_stop_checks(self):
        pr.refresh_if_due(now=NOW + 900 * DAY, fetch=lambda: models())
        fetch = mock.Mock(return_value=models())
        pr.refresh_if_due(now=NOW, fetch=fetch)
        self.assertEqual(fetch.call_count, 1)

    def test_off_switches(self):
        fetch = mock.Mock(return_value=models())
        self.assertFalse(pr.refresh_if_due(Config(no_network=True), now=NOW, fetch=fetch))
        self.assertFalse(pr.refresh_if_due(Config(price_refresh=False), now=NOW, fetch=fetch))
        with mock.patch.dict(os.environ, {"KANJO_NO_NETWORK": "1"}):
            self.assertFalse(pr.refresh_if_due(now=NOW, fetch=fetch))
        fetch.assert_not_called()


class DownloadTests(PriceRefreshCase):
    def respond(self, payload, url=pr.SOURCE_URL):
        response = io.BytesIO(json.dumps(payload).encode("utf-8"))
        response.geturl = lambda: url
        opener = mock.patch("urllib.request.urlopen", return_value=response)
        context = mock.patch("kanjo.net.ssl_context", return_value=None)
        with opener as urlopen, context:
            pr.refresh_if_due(now=NOW)
        return urlopen.call_args[0][0]

    def payload(self, n=pr.MIN_MODELS):
        return {"data": [{"id": "vendor/model-%d" % i,
                          "pricing": {"prompt": "0.000001", "completion": "0.000002"}} for i in range(n)]}

    def test_request_carries_nothing_about_the_user(self):
        request = self.respond(self.payload())
        self.assertEqual(request.full_url, "https://openrouter.ai/api/v1/models")
        self.assertEqual(request.get_method(), "GET")
        self.assertIsNone(request.data)
        self.assertEqual({k.lower(): v for k, v in request.header_items()},
                         {"accept": "application/json", "user-agent": "Kanjo"})
        self.assertEqual(pr.load_live()["vendor/model-0"], {"in": 1.0, "out": 2.0})

    def test_partial_answer_or_foreign_host_is_rejected(self):
        self.respond(self.payload(pr.MIN_MODELS - 1))
        self.assertFalse(os.path.exists(pr.live_pricing_path()))
        os.remove(pr._state_path())
        self.respond(self.payload(), url="https://example.com/models")
        self.assertFalse(os.path.exists(pr.live_pricing_path()))

    def test_unsound_entries_are_dropped(self):
        def row(model_id, prompt="0.000001", completion="0.000002", **more):
            return {"id": model_id, "pricing": dict(prompt=prompt, completion=completion, **more)}
        parsed = pr.parse_models({"data": [
            row("a/good", input_cache_read="0.0000001"),
            row("a/zero", prompt="0"), row("a/negative", prompt="-1"), row("a/nan", completion="NaN"),
            row("a/huge", completion="1"), row("a/bad-cache", input_cache_read="soon"),
            row("a/model:free"), row("~a/latest"), row("openrouter/auto"), {"id": "a/none"}, "text",
        ]})
        self.assertEqual(parsed, {"a/good": {"in": 1.0, "out": 2.0, "cache_read": 0.1}})
        self.assertEqual(pr.parse_models(["not", "a", "dict"]), {})


class LayeringTests(PriceRefreshCase):
    def book(self, live, fetched_at=NOW, updated_at="2026-09-23 20:34:28+0800", user=None):
        shipped = self.write("pricing.json", {"_meta": {"updated_at": updated_at}, "models": {
            "acme/one-1": {"in": 1.0, "out": 2.0, "cache_read": 0.1, "cache_write": 0.0},
            "acme/two-1": {"in": 1.0, "out": 2.0, "cache_read": 0.1, "cache_write": 0.0}}})
        overrides = self.write("overrides.json", {"models": {"acme/two-1": {"in": 1.5, "out": 2.5}}})
        path = self.write("live.json", {"_meta": {"fetched_at": fetched_at}, "models": live})
        return PriceBook(shipped, overrides, path, self.write("user.json", user or {}))

    def test_live_prices_win_over_everything_shipped(self):
        book = self.book({"acme/one-1": {"in": 0.5, "out": 1.5}, "acme/two-1": {"in": 0.9, "out": 1.9},
                          "acme/new-9": {"in": 3.0, "out": 9.0}})
        self.assertEqual(book.prices["acme/one-1"]["in"], 0.5)
        self.assertEqual(book.prices["acme/one-1"]["cache_read"], 0.1)  # left out is not free
        self.assertEqual((book.prices["acme/two-1"]["in"], book.prices["acme/two-1"]["out"]), (0.9, 1.9))
        self.assertEqual(book.resolve("acme/new-9"), ("acme/new-9", False))

    def test_the_users_own_price_wins_over_live(self):
        book = self.book({"acme/one-1": {"in": 0.5, "out": 1.5}}, user={
            "models": {"Acme/One-1": {"in": 7.0, "out": "free", "cache_read": -1}, "acme/two-1": 3},
            "aliases": {"Mine": "acme/one-1", "bad": 5}})
        price = book.prices["acme/one-1"]
        self.assertEqual((price["in"], price["out"], price["cache_read"]), (7.0, 1.5, 0.1))
        self.assertEqual(book.prices["acme/two-1"]["in"], 1.5)
        self.assertEqual(book.resolve("mine"), ("acme/one-1", False))

    def test_user_file_is_read_from_the_config_directory(self):
        with mock.patch.dict(os.environ, {"KANJO_CONFIG_DIR": self.dir}):
            self.write("pricing_overrides.json", {"models": {"openai/gpt-5.6-sol": {"in": 4.0}}})
            self.assertEqual(PriceBook().price("openai/gpt-5.6-sol")["in"], 4.0)

    def test_what_openrouter_leaves_out_follows_the_new_price(self):
        path = self.write("live.json", {"_meta": {"fetched_at": NOW}, "models": {
            "anthropic/claude-opus-5.6": {"in": 5.0, "out": 25.0},
            "openai/gpt-6.2-sol": {"in": 3.0, "out": 15.0}}})
        book = PriceBook(live_path=path)
        opus = book.price("anthropic/claude-opus-5.6")
        self.assertEqual((opus["write1h"], opus["cache_read"], opus["cache_write"]), (10.0, 0.2, 5.0))
        self.assertEqual(book.price("anthropic/claude-opus-5.6-fast")["in"], 10.0)
        self.assertEqual(book.price("openai/gpt-6.2-sol-ultrafast")["out"], 45.0)

    def test_a_large_jump_is_ignored(self):
        book = self.book({"acme/one-1": {"in": 0.06, "out": 0.2}})
        self.assertEqual(book.prices["acme/one-1"]["in"], 1.0)

    def test_table_older_than_the_shipped_one_is_ignored(self):
        book = self.book({"acme/one-1": {"in": 0.5, "out": 1.5}}, updated_at="2030-01-01 00:00:00+0000")
        self.assertEqual(book.prices["acme/one-1"]["in"], 1.0)

    def test_damaged_file_is_ignored(self):
        path = os.path.join(self.dir, "broken.json")
        with open(path, "w", encoding="utf-8") as handle:
            handle.write("{\"models\":")
        self.assertEqual(pr.load_live(path), {})
        self.assertNotIn("acme/x", self.book({"acme/x": {"in": "1", "out": 2.0}}).prices)


if __name__ == "__main__":
    unittest.main()
