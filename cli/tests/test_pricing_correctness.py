import unittest
from unittest.mock import patch

from kanjo.pricing import AGENT_DEFAULT, GLOBAL_DEFAULT, PriceBook


class PricingCorrectness(unittest.TestCase):
    def setUp(self):
        self.book = PriceBook()

    def test_normalized_names(self):
        groups = {
            'anthropic/claude-opus-4.5': [
                'claude-opus-4-5', 'ANTHROPIC/claude-opus-4-5',
                'us.anthropic.claude-opus-4-5-20250929-v1:0',
                'bedrock/anthropic.claude-opus-4-5-20250929-v1:0',
                'vertex/claude-opus-4-5@20250929', 'claude-opus-4.5-latest-thinking'],
            'openai/gpt-5.1': ['gpt-5-1', 'openai/GPT-5-1-20250929', 'gpt-5.1-high'],
            'google/gemini-3.5-flash': ['models/gemini-3.5-flash', 'gemini-3.5-flash-low'],
        }
        for expected, names in groups.items():
            for name in names:
                with self.subTest(name=name):
                    self.assertEqual(self.book.resolve(name), (expected, False))

    def test_dated_openai_snapshots(self):
        for name, expected in [('gpt-5-2025-08-07', 'openai/gpt-5'),
                               ('openai/gpt-5-2025-08-07', 'openai/gpt-5'),
                               ('gpt-5-mini-2025-08-07', 'openai/gpt-5-mini'),
                               ('gpt-4-0613', 'openai/gpt-4'),
                               ('gpt-4.1-2025-04-14', 'openai/gpt-4.1')]:
            with self.subTest(name=name):
                self.assertEqual(self.book.resolve(name), (expected, False))
        self.assertAlmostEqual(self.book.cost('gpt-5-2025-08-07', 'codex',
                                              1000000, 100000, 10000000)[0], 3.5)

    def test_legacy_dashed_claude_versions(self):
        self.assertEqual(self.book.resolve('claude-3-5-haiku-20241022'),
                         ('anthropic/claude-3.5-haiku', False))
        for dashed, dotted in [('claude-3-7-sonnet-20250219', 'claude-3.7-sonnet'),
                               ('anthropic.claude-3-5-sonnet-20241022-v2:0', 'claude-3.5-sonnet'),
                               ('anthropic/claude-3-5-haiku-20241022', 'claude-3.5-haiku')]:
            with self.subTest(dashed=dashed):
                self.assertEqual(self.book.resolve(dashed), self.book.resolve(dotted))

    def test_fallback_preserves_tier(self):
        for name, tier in [('gpt-5.1-ultra-mini', 'mini'), ('gpt-4.0-mini', 'mini'),
                           ('gpt-99-nano', 'nano'), ('gpt-99-pro', 'pro'),
                           ('claude-opus-99', 'opus'), ('claude-haiku-99', 'haiku'),
                           ('gemini-99-flash', 'flash')]:
            with self.subTest(name=name):
                model, estimated = self.book.resolve(name)
                self.assertTrue(estimated)
                self.assertIn(tier, model)
                self.assertTrue(self.book.known(model))

    def test_named_tier_fallback_avoids_unrequested_modalities(self):
        for reverse in (False, True):
            book = PriceBook()
            if reverse:
                book.prices = dict(reversed(list(book.prices.items())))
            with self.subTest(reverse=reverse):
                model, estimated = book.resolve('gpt-5-codex-mini', 'codex')
                self.assertEqual((model, estimated), ('openai/gpt-5-mini', True))
                self.assertEqual(book.price(model)['in'], 0.25)

    def test_cache_and_precision(self):
        p = self.book.price('anthropic/claude-opus-4.5')
        cost, est = self.book.cost('claude-opus-4.5', 'claude', 100, 20, 30, 40, 10)
        self.assertFalse(est)
        self.assertAlmostEqual(cost, (100*p['in'] + 20*p['out'] + 30*p['cache_read'] + 30*p['cache_write'] + 10*p['write1h']) / 1e6)
        pieces = [self.book.cost('claude-opus-4.5', 'claude', 1)[0] for _ in range(1000)]
        self.assertAlmostEqual(sum(pieces), self.book.cost('claude-opus-4.5', 'claude', 1000)[0])

    def test_unknown_tiers_have_nonzero_estimated_cost(self):
        for name, agent in [('anthropic/claude-sonnet-9', 'claude'),
                            ('openai/gpt-9-mini', 'codex'),
                            ('xai/grok-9-nano', 'grok')]:
            with self.subTest(name=name):
                model, estimated = self.book.resolve(name, agent)
                self.assertTrue(estimated)
                if 'sonnet' in name:
                    self.assertEqual(self.book._tiers(model), {'sonnet'})
                if 'mini' in name:
                    self.assertTrue(self.book._tiers(model) == {'mini'} or model == AGENT_DEFAULT[agent])
                if 'nano' in name:
                    self.assertEqual(model, AGENT_DEFAULT[agent])
                cost, estimated = self.book.cost(name, agent, 1000, 1000)
                self.assertTrue(estimated)
                self.assertGreater(cost, 0)

    def test_keyword_fallback_checks_all_representative_tiers(self):
        fallbacks = [('sonnet', 'anthropic/claude-opus-4.8'),
                     ('sonnet', 'anthropic/claude-sonnet-5')]
        with patch('kanjo.pricing.FAMILY_FALLBACK', fallbacks):
            self.assertEqual(self.book.resolve('unknown/other-sonnet-9'),
                             ('anthropic/claude-sonnet-5', True))
            self.assertEqual(self.book.resolve('unknown/other-sonnet-nano-9'),
                             (GLOBAL_DEFAULT, True))

    def test_long_prompt_boundary(self):
        model = 'claude-haiku-5.5'
        base = self.book.price('anthropic/claude-haiku-5.5')['in'] / 1e6
        self.assertAlmostEqual(self.book.cost(model, 'claude', 100000)[0], 100000 * base)
        self.assertAlmostEqual(self.book.cost(model, 'claude', 100001)[0], 100001 * base * 5)

    def test_dynamic_router_sentinels_are_not_negative_costs(self):
        for model in ('openrouter/auto', 'openrouter/fusion'):
            with self.subTest(model=model):
                cost, estimated = self.book.cost(model, 'codex', 1000, 1000)
                self.assertGreaterEqual(cost, 0)
                self.assertTrue(estimated)

    def test_fixture_model_ids_resolve(self):
        import json
        import sqlite3
        from pathlib import Path

        models = set()
        keys = {'model', 'model_id', 'modelid', 'model_name', 'modelname'}

        def visit(value):
            if isinstance(value, dict):
                for key, item in value.items():
                    if key.lower() in keys and isinstance(item, str) and item:
                        models.add(item)
                    visit(item)
            elif isinstance(value, list):
                for item in value:
                    visit(item)

        def parse(text):
            try:
                visit(json.loads(text))
            except (ValueError, TypeError):
                for line in text.splitlines():
                    try:
                        visit(json.loads(line))
                    except ValueError:
                        pass

        for path in (Path(__file__).parent / 'fixtures').rglob('*'):
            if not path.is_file():
                continue
            if path.suffix in ('.db', '.sqlite'):
                with sqlite3.connect('file:' + str(path.resolve()) + '?mode=ro', uri=True) as db:
                    tables = db.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall()
                    for (table,) in tables:
                        quoted = '"' + table.replace('"', '""') + '"'
                        cursor = db.execute('SELECT * FROM ' + quoted)
                        columns = [column[0].lower() for column in cursor.description]
                        for row in cursor:
                            for column, value in zip(columns, row):
                                if isinstance(value, str):
                                    if column in keys and value:
                                        models.add(value)
                                    parse(value)
            else:
                try:
                    parse(path.read_text(encoding='utf-8'))
                except UnicodeError:
                    pass
        self.assertGreater(len(models), 40)
        for model in sorted(models):
            with self.subTest(model=model):
                resolved, estimated = self.book.resolve(model)
                self.assertTrue(self.book.known(resolved), (model, resolved, estimated))
                self.assertGreaterEqual(self.book.price(resolved)['in'], 0)

    def test_non_anthropic_cache_and_output(self):
        for model in ('openai/gpt-5.1', 'google/gemini-3.5-flash'):
            with self.subTest(model=model):
                p = self.book.price(model)
                self.assertEqual(p['write1h'], p['cache_write'])
                # Output counts include reasoning tokens in the normalized message.
                cost, _ = self.book.cost(model, None, 10, 25, 30, 40, 10)
                expected = (10*p['in'] + 25*p['out'] + 30*p['cache_read'] + 40*p['cache_write']) / 1e6
                self.assertAlmostEqual(cost, expected)

    def test_signature_accounts_for_aliases(self):
        import json
        import tempfile
        from pathlib import Path
        with tempfile.TemporaryDirectory() as directory:
            overrides = Path(directory) / 'overrides.json'
            overrides.write_text(json.dumps({'aliases': {'alias': 'openai/gpt-5.1'}}))
            first = PriceBook(overrides_path=str(overrides))
            overrides.write_text(json.dumps({'aliases': {'alias': 'openai/gpt-5-mini'}}))
            second = PriceBook(overrides_path=str(overrides))
            self.assertNotEqual(first.sig, second.sig)

    def test_gpt_6_3_astra_exact_and_long_context(self):
        for name in (
            'gpt-6.3-astra',
            'openai/gpt-6.3-astra',
            'gpt-6-3-astra',
            'gpt-6.3-astra-high',
            'gpt-6.3-astra-xhigh',
            'gpt-6.3-astra-2026-12-11',
        ):
            with self.subTest(name=name):
                self.assertEqual(self.book.resolve(name), ('openai/gpt-6.3-astra', False))

        standard_cost, standard_est = self.book.cost('gpt-6.3-astra', 'codex', 200_000, 10_000, 72_000, 0)
        self.assertFalse(standard_est)
        self.assertAlmostEqual(standard_cost, (200_000 * 8.0 + 72_000 * 0.40 + 10_000 * 40.0) / 1e6)

        long_cost, long_est = self.book.cost('gpt-6.3-astra', 'codex', 200_001, 10_000, 72_000, 0)
        self.assertFalse(long_est)
        self.assertAlmostEqual(long_cost, (200_001 * 16.0 + 72_000 * 0.80 + 10_000 * 60.0) / 1e6)

    def test_claude_56_sonnet_55_and_grok_47_prices(self):
        from kanjo.pricing import BUILTIN_PRICES

        cases = [
            ('claude-opus-5-6', 'claude', 'anthropic/claude-opus-5.6',
             {'in': 4.0, 'out': 20.0, 'cache_read': 0.20, 'cache_write': 5.0, 'write1h': 8.0}),
            ('claude-sonnet-5-6', 'claude', 'anthropic/claude-sonnet-5.6',
             {'in': 2.0, 'out': 10.0, 'cache_read': 0.10, 'cache_write': 2.5, 'write1h': 4.0}),
            ('claude-sonnet-5-5', 'claude', 'anthropic/claude-sonnet-5.5',
             {'in': 2.0, 'out': 10.0, 'cache_read': 0.10, 'cache_write': 2.5, 'write1h': 4.0}),
            ('grok-4.7', 'grok', 'x-ai/grok-4.7',
             {'in': 2.0, 'out': 6.0, 'cache_read': 0.5, 'cache_write': 0.0, 'write1h': 0.0}),
        ]
        for raw, agent, model_id, expected in cases:
            with self.subTest(model=raw):
                self.assertEqual(self.book.resolve(raw, agent), (model_id, False))
                self.assertEqual(self.book.price(model_id), expected)
                cost, est = self.book.cost(raw, agent, 1_000_000, 1_000_000, 1_000_000, 2_000_000, 1_000_000)
                self.assertFalse(est)
                exp_cost = (
                    expected['in'] + expected['out'] + expected['cache_read']
                    + expected['cache_write'] + expected['write1h']
                )
                self.assertAlmostEqual(cost, exp_cost)

        self.assertEqual(BUILTIN_PRICES['anthropic/claude-sonnet-5.5']['cache_read'], 0.1)

    def test_context_window_suffix_is_not_part_of_the_model(self):
        for raw, expected in (
            ('claude-opus-5-6[1m]', 'anthropic/claude-opus-5.6'),
            ('anthropic/claude-opus-5-6[1m]', 'anthropic/claude-opus-5.6'),
            ('claude-opus-5-6-fast[1m]', 'anthropic/claude-opus-5.6-fast'),
        ):
            with self.subTest(model=raw):
                self.assertEqual(self.book.resolve(raw, 'pi'), (expected, False))
        self.assertTrue(self.book.resolve('[1m]', 'claude')[1])

    def test_serving_prefixes_keep_the_model(self):
        for raw, expected in (
            ('openrouter/anthropic/claude-opus-5.6', 'anthropic/claude-opus-5.6'),
            ('vertex_ai/claude-opus-5-6', 'anthropic/claude-opus-5.6'),
            ('azure/gpt-6-sol', 'openai/gpt-6-sol'),
            ('github_copilot/gpt-6-sol-fast', 'openai/gpt-6-sol-fast'),
            ('accounts/fireworks/models/glm-5', 'z-ai/glm-5'),
        ):
            with self.subTest(model=raw):
                self.assertEqual(self.book.resolve(raw, 'pi'), (expected, False))
        # An unknown variant is still an estimate, but of the right model.
        self.assertEqual(self.book.resolve('azure/gpt-6-sol-foo', 'pi'), ('openai/gpt-6-sol', True))
        # What follows the slash may not name a model at all.
        model, estimated = self.book.resolve('gpt-6-sol/high', 'pi')
        self.assertTrue(estimated and model.startswith('openai/'), model)
        # Free variants stay free, and names without a model still fall back.
        self.assertEqual(self.book.resolve('openrouter/foo/bar:free', 'pi'), (None, False))
        for raw in ('/', 'a/b/c', 'openrouter/'):
            self.assertTrue(self.book.resolve(raw, 'pi')[1])
        # A local file path is not a serving prefix: its price stays an estimate.
        for raw in ('/home/bob/models/glm-5', '~/models/glm-5', 'C:/models/glm-5'):
            self.assertTrue(self.book.resolve(raw, 'pi')[1], raw)
        self.assertTrue(self.book.resolve('a/' * 5000 + 'glm-5', 'pi')[1])
