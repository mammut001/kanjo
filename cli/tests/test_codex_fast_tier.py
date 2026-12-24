import json
import os
import tempfile
import unittest
from unittest import mock

from kanjo import pricing
from kanjo.sources import codex

TOKENS = dict(input_tokens=1000, output_tokens=1000, cache_read=1000, cache_write=2000, cache_write_1h=0)
LONG = dict(input_tokens=300_000, output_tokens=1000, cache_read=0, cache_write=0, cache_write_1h=0)


def _meta(sid, parent=None):
    payload = {"id": sid, "cwd": "/w"}
    if parent:
        payload["parent_thread_id"] = parent
    return {"timestamp": "2026-12-01T10:00:00Z", "type": "session_meta", "payload": payload}


def _turn(model):
    return {"timestamp": "2026-12-01T10:00:01Z", "type": "turn_context",
            "payload": {"cwd": "/w", "model": model}}


def _settings(tier, thread_id=None, ts="2026-12-01T10:00:02Z"):
    payload = {"type": "thread_settings_applied", "thread_settings": {"service_tier": tier}}
    if thread_id is not None:
        payload["thread_id"] = thread_id
    return {"timestamp": ts, "type": "event_msg", "payload": payload}


def _count(n, ts, service_tier=None):
    payload = {"type": "token_count", "info": {
        "total_token_usage": {"input_tokens": 1000 * n, "output_tokens": 100 * n},
        "last_token_usage": {"input_tokens": 1000, "cached_input_tokens": 200,
                             "output_tokens": 100, "reasoning_output_tokens": 10}}}
    if service_tier is not None:
        payload["service_tier"] = service_tier
    return {"timestamp": ts, "type": "event_msg", "payload": payload}


class CodexFastTierParseTest(unittest.TestCase):
    def _models(self, lines, subagent_of=None):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "rollout-2026-12-01T10-00-00-s.jsonl")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("".join(json.dumps(line) + "\n" for line in lines))
            session = codex.parse_file(path, subagent_of)
        return [m.model for m in session.messages], session

    def test_thread_setting_applies_to_later_requests(self):
        models, _ = self._models([
            _meta("sess-1"), _turn("gpt-6.2-sol"),
            _count(1, "2026-12-01T10:00:01Z"),
            _settings("priority", "sess-1"),
            _count(2, "2026-12-01T10:00:03Z"),
            _settings("ultrafast", "sess-1"),
            _count(3, "2026-12-01T10:00:04Z"),
            _settings("fast"),
            _count(4, "2026-12-01T10:00:05Z"),
        ])
        self.assertEqual(models, ["gpt-6.2-sol", "gpt-6.2-sol-fast",
                                  "gpt-6.2-sol-ultrafast", "gpt-6.2-sol-fast"])

    def test_standard_default_and_missing_tiers_have_no_suffix(self):
        models, _ = self._models([
            _meta("sess-1"), _turn("gpt-6.2-sol"),
            _settings("default", "sess-1"), _count(1, "2026-12-01T10:00:03Z"),
            _settings("standard", "sess-1"), _count(2, "2026-12-01T10:00:04Z"),
            {"timestamp": "2026-12-01T10:00:05Z", "type": "event_msg",
             "payload": {"type": "thread_settings_applied", "thread_id": "sess-1",
                         "thread_settings": {}}},
            _count(3, "2026-12-01T10:00:06Z"),
        ])
        self.assertEqual(models, ["gpt-6.2-sol"] * 3)

    def test_per_request_tier_wins_over_thread_setting(self):
        models, _ = self._models([
            _meta("sess-1"), _turn("gpt-6.2-sol"),
            _settings("ultrafast", "sess-1"),
            _count(1, "2026-12-01T10:00:03Z", service_tier="default"),
            _count(2, "2026-12-01T10:00:04Z", service_tier="fast"),
            _count(3, "2026-12-01T10:00:05Z"),
        ])
        self.assertEqual(models, ["gpt-6.2-sol", "gpt-6.2-sol-fast", "gpt-6.2-sol-ultrafast"])

    def test_per_request_tier_without_thread_setting(self):
        models, _ = self._models([
            _meta("sess-1"), _turn("gpt-6-astra"),
            _count(1, "2026-12-01T10:00:03Z", service_tier="ultrafast"),
        ])
        self.assertEqual(models, ["gpt-6-astra-ultrafast"])

    def test_fork_ignores_parent_settings_for_other_thread(self):
        models, session = self._models([
            _meta("child", parent="parent"), _turn("gpt-6.2-sol"),
            _settings("ultrafast", "parent"),
            _count(1, "2026-12-01T10:00:03Z"),
        ])
        self.assertEqual(session.subagent_of, "parent")
        self.assertEqual(models, ["gpt-6.2-sol"])

    def test_fork_ignores_settings_without_thread_id(self):
        models, session = self._models([
            _meta("child", parent="parent"), _turn("gpt-6.2-sol"),
            _settings("fast"),
            _count(1, "2026-12-01T10:00:03Z"),
        ])
        self.assertEqual(session.subagent_of, "parent")
        self.assertEqual(models, ["gpt-6.2-sol"])

    def test_fork_applies_its_own_settings(self):
        models, _ = self._models([
            _meta("child", parent="parent"), _turn("gpt-6.2-sol"),
            _settings("fast", "child"),
            _count(1, "2026-12-01T10:00:03Z"),
        ])
        self.assertEqual(models, ["gpt-6.2-sol-fast"])

    def test_subagent_argument_without_meta_parent_ignores_unnamed_settings(self):
        models, _ = self._models([
            _meta("child"), _turn("gpt-6.2-sol"),
            _settings("fast"),
            _count(1, "2026-12-01T10:00:03Z"),
        ], subagent_of="parent")
        self.assertEqual(models, ["gpt-6.2-sol"])

    def test_root_session_without_thread_id_applies_settings(self):
        models, _ = self._models([
            _meta("root"), _turn("gpt-5.5"),
            _settings("priority"),
            _count(1, "2026-12-01T10:00:03Z"),
        ])
        self.assertEqual(models, ["gpt-5.5-fast"])

    def test_unknown_model_is_not_suffixed(self):
        models, _ = self._models([
            _meta("sess-1"), _settings("fast", "sess-1"),
            _count(1, "2026-12-01T10:00:03Z"),
        ])
        self.assertEqual(models, ["unknown"])


class CodexFastTierPricingTest(unittest.TestCase):
    def setUp(self):
        self.book = pricing.PriceBook()

    def test_fast_multiplier_per_model(self):
        expected = {
            "openai/gpt-5.6-sol": 2.0, "openai/gpt-5.6-terra": 2.0, "openai/gpt-5.6-luna": 2.0,
            "openai/gpt-6-astra": 2.0, "openai/gpt-6-sol": 2.0, "openai/gpt-6-luna": 2.0,
            "openai/gpt-6.1-sol": 2.0, "openai/gpt-6.1-terra": 2.0,
            "openai/gpt-6.2-astra": 2.0, "openai/gpt-6.2-sol": 2.0, "openai/gpt-6.3-astra": 2.0,
            "openai/gpt-5.5": 2.5,
        }
        for model, mult in expected.items():
            standard, _ = self.book.cost(model, "codex", **TOKENS)
            fast, estimated = self.book.cost(model + "-fast", "codex", **TOKENS)
            self.assertAlmostEqual(fast, mult * standard, msg=model)
            self.assertFalse(estimated, msg=model)

    def test_ultrafast_multiplier_per_model(self):
        expected = {
            "openai/gpt-6.2-astra": 3.0, "openai/gpt-6.2-sol": 3.0,
            "openai/gpt-6-astra": 6.0, "openai/gpt-6.1-sol": 6.0,
        }
        for model, mult in expected.items():
            standard, _ = self.book.cost(model, "codex", **TOKENS)
            ultra, estimated = self.book.cost(model + "-ultrafast", "codex", **TOKENS)
            self.assertAlmostEqual(ultra, mult * standard, msg=model)
            self.assertFalse(estimated, msg=model)

    def test_ultrafast_without_tier_is_standard_and_estimated(self):
        for model in ("openai/gpt-5.5", "openai/gpt-6-sol"):
            standard, _ = self.book.cost(model, "codex", **TOKENS)
            ultra, estimated = self.book.cost(model + "-ultrafast", "codex", **TOKENS)
            self.assertAlmostEqual(ultra, standard, msg=model)
            self.assertTrue(estimated, msg=model)

    def test_fast_without_tier_is_standard_and_estimated(self):
        standard, _ = self.book.cost("openai/gpt-5.4", "codex", **TOKENS)
        fast, estimated = self.book.cost("openai/gpt-5.4-fast", "codex", **TOKENS)
        self.assertAlmostEqual(fast, standard)
        self.assertTrue(estimated)

    def test_derived_ids_keep_the_base_long_prompt_tier(self):
        for model in ("openai/gpt-6.2-sol", "openai/gpt-6.2-astra", "openai/gpt-6.3-astra"):
            self.assertEqual(self.book.get_params(model + "-fast", "codex")[5],
                             pricing.LONG_PROMPT_TIERS[model], msg=model)
            standard, _ = self.book.cost(model, "codex", **LONG)
            fast, _ = self.book.cost(model + "-fast", "codex", **LONG)
            self.assertAlmostEqual(fast, 2 * standard, msg=model)
        standard, _ = self.book.cost("openai/gpt-6.2-sol", "codex", **LONG)
        ultra, _ = self.book.cost("openai/gpt-6.2-sol-ultrafast", "codex", **LONG)
        self.assertAlmostEqual(ultra, 3 * standard)

    def test_catalog_id_ending_in_fast_resolves_to_itself(self):
        self.assertEqual(self.book.resolve("anthropic/claude-opus-4.6-fast"),
                         ("anthropic/claude-opus-4.6-fast", False))
        self.assertEqual(self.book.resolve("claude-opus-4.6-fast"),
                         ("anthropic/claude-opus-4.6-fast", False))

    def test_signature_changes_when_long_tier_changes(self):
        base_sig = pricing.PriceBook().sig
        with mock.patch.dict(pricing.LONG_PROMPT_TIERS, {"openai/gpt-6.2-sol": (1, 2.0, 1.5)}):
            self.assertNotEqual(pricing.PriceBook().sig, base_sig)
        self.assertEqual(pricing.PriceBook().sig, base_sig)

    def test_parsed_fast_request_is_priced_at_fast_rate(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "rollout-2026-12-01T10-00-00-s.jsonl")
            lines = [_meta("sess-1"), _turn("gpt-6.2-sol"), _settings("ultrafast", "sess-1"),
                     _count(1, "2026-12-01T10:00:03Z")]
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("".join(json.dumps(line) + "\n" for line in lines))
            message = codex.parse_file(path).messages[0]
        standard, _ = self.book.cost("openai/gpt-6.2-sol", "codex", input_tokens=800,
                                     output_tokens=100, cache_read=200, cache_write=0)
        ultra, _ = self.book.cost(message.model, "codex", input_tokens=message.input,
                                  output_tokens=message.output, cache_read=message.cache_read)
        self.assertEqual(message.model, "gpt-6.2-sol-ultrafast")
        self.assertAlmostEqual(ultra, 3 * standard)


if __name__ == "__main__":
    unittest.main()
