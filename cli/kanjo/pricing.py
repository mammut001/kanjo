"""Model price lookup.

Price data is reused from Tokei (https://github.com/cclank/tokei, MIT License):

* ``pricing.json``            -- copy of Tokei's OpenRouter-derived catalog
                                 (Tokei commit 67bb6db, 2026-09-23).
* ``pricing_overrides.json``  -- shipped corrections, aliases and newer API prices.
* ``BUILTIN_PRICES`` below    -- Tokei's ``_DEFAULT_PRICES`` (official API prices
                                 for models the catalog had not listed yet).

* ``pricing_live.json``       -- weekly refresh from OpenRouter, in the data
                                 directory (see ``price_refresh.py``).

* the user's own ``pricing_overrides.json`` in Kanjo's config directory, same
  format, never written by Kanjo.

Layering: builtin < pricing.json < shipped overrides < pricing_live.json < the
user's file. Tier and long-prompt multipliers are ours and apply to whichever
price won.
Prices are USD per 1M tokens.

Resolution order for a model name (ATTRIBUTION.md section 7):

1. alias from an overrides file, or the normalized id is in the catalog
   -> exact price, ``estimated = False``;
2. the closest known model: strip trailing variant suffixes
   (``gemini-3.8-flash-n`` -> ``gemini-3.8-flash``,
   ``claude-opus-5-5-high`` -> ``claude-opus-5.5``) or take the previous
   version on the same version line                       -> ``estimated = True``;
3. family keyword fallback (most expensive tier of the family, see
   ``FAMILY_FALLBACK``)                                   -> ``estimated = True``.
"""

from __future__ import annotations

import json
import os
import re
from datetime import datetime
from typing import Dict, Optional, Tuple

from . import price_refresh

_HERE = os.path.dirname(os.path.abspath(__file__))
_DATA_DIR = os.path.dirname(_HERE)

# Tokei's _DEFAULT_PRICES (usage.30s.py), official API prices.
BUILTIN_PRICES = {
    "anthropic/claude-fable-5.1": {"in": 10.0, "out": 50.0, "cache_read": 0.25, "cache_write": 12.5, "write1h": 20.0},
    "anthropic/claude-sonnet-5": {"in": 2.0, "out": 10.0, "cache_read": 0.2, "cache_write": 2.5},
    "anthropic/claude-sonnet-5.5": {"in": 2.0, "out": 10.0, "cache_read": 0.1, "cache_write": 2.5},
    "anthropic/claude-opus-5.5": {"in": 4.0, "out": 20.0, "cache_read": 0.2, "cache_write": 5.0},
    "anthropic/claude-haiku-5.5": {"in": 0.1, "out": 0.5, "cache_read": 0.01, "cache_write": 0.125},
    "anthropic/claude-opus-4.8": {"in": 5.0, "out": 25.0, "cache_read": 0.5, "cache_write": 6.25},
    "anthropic/claude-sonnet-4.6": {"in": 3.0, "out": 15.0, "cache_read": 0.3, "cache_write": 3.75},
    "anthropic/claude-haiku-4.5": {"in": 1.0, "out": 5.0, "cache_read": 0.1, "cache_write": 1.25},
    "openai/gpt-5.6-sol": {"in": 5.5, "out": 33.0, "cache_read": 0.55, "cache_write": 6.875},
    "openai/gpt-5.6-terra": {"in": 2.0, "out": 12.0, "cache_read": 0.2, "cache_write": 2.5},
    "openai/gpt-5.6-luna": {"in": 0.2, "out": 1.2, "cache_read": 0.02, "cache_write": 0.25},
    "openai/gpt-5.5": {"in": 5.0, "out": 30.0, "cache_read": 0.5, "cache_write": 0.0},
    "openai/gpt-6-astra": {"in": 10.0, "out": 50.0, "cache_read": 1.0, "cache_write": 12.5},
    "openai/gpt-6-sol": {"in": 2.0, "out": 10.0, "cache_read": 0.2, "cache_write": 2.5},
    "openai/gpt-6.1-sol": {"in": 2.0, "out": 10.0, "cache_read": 0.1, "cache_write": 2.5},
    "openai/gpt-6.1-terra": {"in": 1.0, "out": 5.0, "cache_read": 0.05, "cache_write": 1.25},
    "openai/gpt-6-luna": {"in": 0.1, "out": 0.5, "cache_read": 0.01, "cache_write": 0.125},
    "qwen/qwen3.8-max": {"in": 2.0, "out": 6.0, "cache_read": 0.25, "cache_write": 2.5},
    "qwen/qwen3.7-max": {"in": 1.25, "out": 3.75, "cache_read": 0.25, "cache_write": 1.5625},
    "deepseek/deepseek-v4-pro": {"in": 0.66, "out": 1.98, "cache_read": 0.022, "cache_write": 0.0},
    "google/gemini-3.5-flash": {"in": 1.5, "out": 9.0, "cache_read": 0.15, "cache_write": 0.0833},
    "google/gemini-3.1-pro-preview": {"in": 2.0, "out": 12.0, "cache_read": 0.2, "cache_write": 0.375},
    "x-ai/grok-4.6": {"in": 2.0, "out": 6.0, "cache_read": 0.5, "cache_write": 0.0},
    "x-ai/grok-4.5": {"in": 2.0, "out": 6.0, "cache_read": 0.3, "cache_write": 0.0},
    "tencent/hy3": {"in": 0.14, "out": 0.58, "cache_read": 0.035, "cache_write": 0.0},
}

# Service tiers. A request served at a tier bills every token class at this
# multiple of the model's standard rate and is listed under the model id plus
# the tier suffix (``<model>-fast``, ``<model>-ultrafast``). Claude fast mode
# (``usage.speed == "fast"``) uses ``-fast``; Codex uses ``-fast`` and
# ``-ultrafast`` from its ``service_tier``.
# https://platform.claude.com/docs/en/build-with-claude/fast-mode
FAST_TIER_MULTIPLIERS = {
    "-fast": {
        "anthropic/claude-fable-5.2": 2.0,
        "anthropic/claude-opus-5.6": 2.0,
        "anthropic/claude-opus-5.5": 2.0,
        "anthropic/claude-opus-5": 2.0,
        "openai/gpt-5.6-sol": 2.0,
        "openai/gpt-5.6-terra": 2.0,
        "openai/gpt-5.6-luna": 2.0,
        "openai/gpt-5.5": 2.5,
        "openai/gpt-6-astra": 2.0,
        "openai/gpt-6-sol": 2.0,
        "openai/gpt-6-luna": 2.0,
        "openai/gpt-6.1-sol": 2.0,
        "openai/gpt-6.1-terra": 2.0,
        "openai/gpt-6.2-astra": 2.0,
        "openai/gpt-6.2-sol": 2.0,
        "openai/gpt-6.3-astra": 2.0,
    },
    "-ultrafast": {
        "openai/gpt-6.2-astra": 3.0,
        "openai/gpt-6.2-sol": 3.0,
        "openai/gpt-6-astra": 6.0,
        "openai/gpt-6.1-sol": 6.0,
    },
}

# (prompt token limit, input/cache multiplier, output multiplier).
LONG_PROMPT_TIERS = {
    "anthropic/claude-haiku-5.5": (100_000, 5.0, 5.0),
    "openai/gpt-6.3-astra": (272_000, 2.0, 1.5),
    "openai/gpt-6.2-astra": (272_000, 2.0, 1.5),
    "openai/gpt-6.2-sol": (272_000, 2.0, 1.5),
}


def apply_long_prompt_tier(cost, tier, prompt_tokens, output_cost):
    limit, input_multiplier, output_multiplier = tier
    if prompt_tokens <= limit:
        return cost
    return cost * input_multiplier + output_cost * (output_multiplier - input_multiplier)

# Family keyword -> representative id. Tier keywords use Tokei's _FAMILY table;
# vendor-only names (no tier in the name) fall back to the vendor's most
# expensive tier. First match wins.
FAMILY_FALLBACK = [
    ("fable", "anthropic/claude-fable-5.1"),
    ("opus", "anthropic/claude-opus-4.8"),
    ("sonnet", "anthropic/claude-sonnet-5"),
    ("haiku", "anthropic/claude-haiku-4.5"),
    ("gemini", None),  # handled specially: pro vs flash
    ("gpt-5", "openai/gpt-5.6-sol"),
    ("qwen", "qwen/qwen3.8-max"),
    ("deepseek", "deepseek/deepseek-v4-pro"),
    ("grok", "x-ai/grok-4.6"),
    ("glm", "z-ai/glm-5.2"),
    ("mimo", "xiaomi/mimo-v2.5-pro"),
    ("hy3", "tencent/hy3"),
    ("minimax", "minimax/minimax-m3"),
    ("stepfun", "stepfun/step-5-preview"),
    ("kimi", "moonshotai/kimi-k3"),
    ("muse", "meta/muse-spark-1.2"),
    ("kat", "kwaipilot/kat-coder-pro-v2.5"),
    ("kwaipilot", "kwaipilot/kat-coder-pro-v2.5"),
    # vendor-only: most expensive tier of the vendor
    ("claude", "anthropic/claude-fable-5.1"),
    ("gpt", "openai/gpt-6-astra"),
    ("codex", "openai/gpt-6-astra"),
    ("openai", "openai/gpt-6-astra"),
]
GEMINI_PRO = "google/gemini-3.1-pro-preview"
GEMINI_FLASH = "google/gemini-3.5-flash"  # most expensive flash tier

# Last resort when nothing in the name identifies a family: the agent's vendor.
AGENT_DEFAULT = {
    "claude": "anthropic/claude-fable-5.1",
    "codex": "openai/gpt-6-astra",
    "antigravity": GEMINI_PRO,
    "minimax": "minimax/minimax-m3",
    "opencode": "deepseek/deepseek-v4-pro",
    "copilot": "anthropic/claude-haiku-4.5",
    "grok": "x-ai/grok-4.6",
    "qwen": "qwen/qwen3.7-plus",
    "commandcode": "cohere/command-r-08-2024",
    "pi": "stepfun/step-5-preview",
    "grok_bot": "x-ai/grok-4.6",
    "zcode": "z-ai/glm-5.2",
    "kimicode": "moonshotai/kimi-k3",
    "musecode": "meta/muse-spark-1.2",
    "deepseek_harness": "deepseek/deepseek-v4-pro",
    "mimocode": "xiaomi/mimo-v2.5-pro",
}
GLOBAL_DEFAULT = "anthropic/claude-fable-5.1"

ZERO = {"in": 0.0, "out": 0.0, "cache_read": 0.0, "cache_write": 0.0, "write1h": 0.0}

_MODEL_LINE_RE = re.compile(r"^(.*?)(\d+)(?:\.(\d+))?((?:-[a-z][a-z0-9.]*)*)$")
_UNSTABLE_SUFFIX_RE = re.compile(r"(?:-(?:preview|latest|exp|\d{8}|\d{4}-\d{2}-\d{2}|\d{4}))+$")
_BRACKET_SUFFIX_RE = re.compile(r"\s*\[[^\[\]]*\]$")
_LOCAL_PATH_RE = re.compile(r"[/~\\]|[a-z]:[/\\]")
_ANTIGRAVITY_SUFFIX_RE = re.compile(r"-(?:low|medium|high|xhigh|thinking|n|tiered|control|default)$")


def _load_json(path):
    try:
        with open(path, "r", encoding="utf-8-sig") as handle:
            return json.load(handle)
    except (OSError, ValueError):
        return {}


def user_overrides_path() -> str:
    from .winsupport import kanjo_config_dir
    base = os.path.expanduser(os.environ.get("KANJO_CONFIG_DIR") or kanjo_config_dir())
    return os.path.join(base, "pricing_overrides.json")


def _user_overrides(path) -> Tuple[dict, dict]:
    """(models, aliases) from the user's file; hand-written, so unusable values are skipped."""
    doc = _load_json(path)
    doc = doc if isinstance(doc, dict) else {}
    models, aliases = doc.get("models"), doc.get("aliases")
    prices = {}
    for model_id, price in (models.items() if isinstance(models, dict) else ()):
        if isinstance(price, dict):
            fields = {k: price[k] for k in ZERO
                      if isinstance(price.get(k), (int, float)) and not isinstance(price[k], bool)
                      and 0 <= price[k] < float("inf")}
            if fields:
                prices[model_id.lower()] = fields
    return prices, {k: v.lower() for k, v in (aliases.items() if isinstance(aliases, dict) else ())
                    if isinstance(v, str)}


def _catalog_time(doc) -> float:
    """When the shipped catalog was taken, as epoch seconds (0 when unknown)."""
    try:
        return datetime.strptime(doc["_meta"]["updated_at"], "%Y-%m-%d %H:%M:%S%z").timestamp()
    except (KeyError, TypeError, ValueError):
        return 0.0


class PriceBook:
    def __init__(self, pricing_path=None, overrides_path=None, live_path=None, user_path=None):
        pricing_path = pricing_path or os.path.join(_DATA_DIR, "pricing.json")
        overrides_path = overrides_path or os.path.join(_DATA_DIR, "pricing_overrides.json")
        shipped = _load_json(pricing_path)
        catalog = shipped.get("models", {}) or {}
        overrides = _load_json(overrides_path) or {}
        user_prices, user_aliases = _user_overrides(user_path or user_overrides_path())
        self.aliases = {str(k).lower(): v for k, v in
                        list((overrides.get("aliases") or {}).items()) + list(user_aliases.items())}
        self.prices: Dict[str, dict] = {}
        live = price_refresh.load_live(live_path, newer_than=_catalog_time(shipped))
        for layer in (BUILTIN_PRICES, catalog, overrides.get("models") or {}, live, user_prices):
            for model_id, price in layer.items():
                if not isinstance(price, dict):
                    continue
                if layer is live:
                    price = price_refresh.accept(self.prices.get(model_id), price)
                    if price is None:
                        continue
                if layer is not BUILTIN_PRICES and model_id.startswith("anthropic/") \
                        and price.get("in") and "write1h" not in price:
                    # Anthropic's 1h cache write is always 2x input: it must not stay at an older price.
                    price = dict(price, write1h=price["in"] * 2)
                merged = dict(self.prices.get(model_id, {}))
                merged.update(price)
                self.prices[model_id] = merged
        # Derived tier id -> base id, so the derived id keeps the base's long-prompt tier.
        self._derived_from: Dict[str, str] = {}
        for suffix, multipliers in FAST_TIER_MULTIPLIERS.items():
            for model_id, multiplier in multipliers.items():
                base = self.prices.get(model_id)
                if not base:
                    continue
                derived_id = model_id + suffix
                fast = {k: v * multiplier for k, v in base.items()
                        if k in ("in", "out", "cache_read", "cache_write", "write1h")}
                fast.update(self.prices.get(derived_id, {}))
                self.prices[derived_id] = fast
                self._derived_from[derived_id] = model_id
        self._lines = None
        self._vendor_names = None
        self._cache: Dict[Tuple[str, str], Tuple[Optional[str], bool]] = {}
        self._price_cache: Dict[str, dict] = {}
        self._fast_cost_cache: Dict[Tuple[str, str], Tuple] = {}

    @property
    def sig(self) -> str:
        if not hasattr(self, "_sig"):
            import hashlib
            self._sig = hashlib.sha1(json.dumps(["resolver-v8", sorted(self.prices.items()), sorted(self.aliases.items()), sorted(LONG_PROMPT_TIERS.items()), sorted(self._derived_from.items())]).encode("utf-8")).hexdigest()
        return self._sig

    # ---- catalog helpers -------------------------------------------------
    def known(self, model_id):
        price = self.prices.get(model_id)
        return bool(price) and all((price.get(k) or 0) >= 0 for k in ("in", "out", "cache_read", "cache_write"))

    def _vendors(self):
        if self._vendor_names is None:
            self._vendor_names = {model_id.split("/", 1)[0] for model_id in self.prices if "/" in model_id}
        return self._vendor_names

    @staticmethod
    def _model_line(name):
        base = _UNSTABLE_SUFFIX_RE.sub("", name)
        match = _MODEL_LINE_RE.match(base)
        if not match:
            return None
        version = (int(match.group(2)), int(match.group(3) or 0))
        return match.group(1), version, match.group(4), base == name

    def _line_index(self):
        if self._lines is None:
            lines = {}
            for model_id, price in self.prices.items():
                if "/" not in model_id or ":" in model_id or model_id.startswith("openrouter/"):
                    continue
                if (price.get("in") or 0) < 0 or (price.get("out") or 0) < 0:
                    continue
                provider, name = model_id.lower().rsplit("/", 1)
                line = self._model_line(name)
                if line:
                    prefix, version, tier, stable = line
                    lines.setdefault(prefix, []).append((provider, version, tier, stable, model_id))
            self._lines = lines
        return self._lines

    def _predecessor(self, normalized):
        """Same version line, highest version not above the requested one (Tokei rule)."""
        if not normalized:
            return None
        provider, _, name = normalized.lower().rpartition("/")
        line = self._model_line(name)
        if not line:
            return None
        prefix, version, tier, _stable = line
        candidates = [c for c in self._line_index().get(prefix, ())
                      if c[1] <= version and (not provider or c[0] == provider)]
        for wanted in dict.fromkeys((tier, "")):
            same = [c for c in candidates if c[2] == wanted]
            if same:
                return max(same, key=lambda c: (c[1], c[3]))[4]
        return None

    def _known_base(self, name):
        if not name:
            return None
        alias = self.aliases.get(name.lower())
        if self.known(alias):
            return alias
        norm = self.normalize(name)
        if self.known(norm):
            return norm
        return None

    def _strip_variant_suffix(self, raw):
        cur = (raw or "").strip().lower()
        while True:
            m = _ANTIGRAVITY_SUFFIX_RE.search(cur)
            if not m:
                break
            cand = cur[:m.start()]
            test_cand = cand
            found = False
            while test_cand:
                if self._known_base(test_cand):
                    found = True
                    break
                sub_m = _ANTIGRAVITY_SUFFIX_RE.search(test_cand)
                if sub_m:
                    test_cand = test_cand[:sub_m.start()]
                else:
                    break
            if found:
                cur = cand
            else:
                break
        return cur

    @staticmethod
    def normalize(model):
        """Local model name -> catalog-style id (port of Tokei's _normalize, trimmed)."""
        m = (model or "").strip().lower()
        if not m or m == "<synthetic>":
            return None
        m = re.sub(r"\s+", "-", m)
        m = re.sub(r"[:\-]free$", "", m)
        m = re.sub(r"-trial$", "", m)
        if m.startswith("grok") or m.startswith("x-ai/grok") or m.startswith("xai/grok"):
            m = re.sub(r"-(?:build-fast|build)$", "", m)
        m = re.sub(r"(^|/)claude-(\d+)-(\d)-(opus|sonnet|haiku)(?=-|$)", r"\1claude-\2.\3-\4", m)
        seg = m.rsplit("/", 1)[-1]
        if seg.startswith("muse-"):
            return "meta/" + seg
        if "/" in m:
            if m.startswith("xai/"):
                return "x-ai/" + m[4:]
            return m
        if m.startswith("claude"):
            m = re.sub(r"-(?:\d{8}|latest)$", "", m)
            m = re.sub(r"-(\d+)-(\d+)$", r"-\1.\2", m)
            return "anthropic/" + m
        if re.match(r"(gpt|o\d|chatgpt)", m):
            return "openai/" + m
        for prefix, vendor in (("gemini", "google"), ("grok", "x-ai"), ("qwen", "qwen"),
                               ("deepseek", "deepseek"), ("glm", "z-ai"), ("mimo", "xiaomi"),
                               ("minimax", "minimax"), ("ling", "inclusionai"),
                               ("step", "stepfun"), ("stepfun", "stepfun"),
                               ("kimi", "moonshotai")):
            if m.startswith(prefix):
                return vendor + "/" + m
        return m

    # ---- public API ------------------------------------------------------
    def resolve(self, model, agent=None):
        """Return (catalog id or None for zero-cost, estimated)."""
        key = (model or "", agent or "")
        if key in self._cache:
            return self._cache[key]
        result = self._resolve(model, agent)
        self._cache[key] = result
        return result

    def _resolve(self, model, agent):
        raw = (model or "").strip()
        if raw.lower() == "<synthetic>":
            return None, False
        if not raw or raw.lower() == "unknown":
            return AGENT_DEFAULT.get(agent or "", GLOBAL_DEFAULT), True

        # Preserve catalog entries with meaningful dated/variant names first.
        direct = self.aliases.get(raw.lower()) or self.normalize(raw)
        if self.known(direct):
            return direct, False

        # ``claude-opus-5-6[1m]``: the bracket names the context window, not another model.
        bare = _BRACKET_SUFFIX_RE.sub("", raw)
        if bare and bare != raw:
            return self.resolve(bare, agent)

        # Service-tier ids: priced from the base model's derived tier id when the
        # tier is priced for that model; otherwise at the base's standard rate, estimated.
        low_raw = raw.lower()
        for suffix in ("-ultrafast", "-fast"):
            if not low_raw.endswith(suffix):
                continue
            base_raw = raw[:-len(suffix)]
            if not (low_raw.startswith("claude") or (self.normalize(base_raw) or "").startswith("openai/")):
                continue
            base_id, estimated = self.resolve(base_raw, agent)
            if base_id and self.known(base_id + suffix):
                return base_id + suffix, estimated
            return base_id, True

        # Cloud provider wrappers identify the same underlying model.
        clean = raw.lower()
        clean = re.sub(r"^(?:bedrock|vertex|models)/", "", clean)
        clean = re.sub(r"^(?:(?:us|eu|ap|global)\.)?anthropic\.", "", clean)
        clean = re.sub(r"-v\d+:\d+$", "", clean)
        clean = re.sub(r"@\d{8}$", "", clean)
        clean = re.sub(r"(?:-(?:latest|thinking|high|medium|low|\d{8}|\d{4}-\d{2}-\d{2}|\d{4}))+$", "", clean)
        clean = re.sub(r"(^|/)claude-(\d+)-(\d)-(opus|sonnet|haiku)(?=-|$)", r"\1claude-\2.\3-\4", clean)
        # Only interpret a dashed version as a decimal for these model families.
        clean = re.sub(r"((?:claude-(?:opus|sonnet|haiku)|gpt)-\d+)-(\d{1,2})(?=-|$)", r"\1.\2", clean)
        normalized = self.aliases.get(clean) or self.normalize(clean)
        if self.known(normalized):
            return normalized, False

        # ``azure/gpt-6-sol``, ``openrouter/anthropic/claude-opus-5.6``: the prefix says who
        # served the request, the rest names the model.
        # A path to a local model file, or anything as deep as one, is not such a prefix.
        tail = "" if _LOCAL_PATH_RE.match(clean) or clean.count("/") > 5 else clean
        while "/" in tail:
            vendor, tail = tail.split("/", 1)
            if not tail:
                break
            model_id, estimated = self.resolve(tail, agent)
            # The generic fallback says nothing about the model: ``gpt-6-sol/high`` is not "high".
            generic = model_id == AGENT_DEFAULT.get(agent or "", GLOBAL_DEFAULT)
            if model_id and (not estimated or not (generic or vendor in self._vendors())):
                return model_id, estimated
        raw = clean

        is_free = bool(re.search(r"[:\-]free$", raw, re.IGNORECASE))
        free_base = re.sub(r"[:\-]free$", "", raw, flags=re.IGNORECASE) if is_free else raw

        free_base = re.sub(r"-trial$", "", free_base, flags=re.IGNORECASE)

        target = self._strip_variant_suffix(free_base)

        alias = self.aliases.get(target.lower())
        if self.known(alias):
            return alias, False
        norm = self.normalize(target)
        if self.known(norm):
            return norm, False

        # :free / -free models whose base is not in the catalog must cost $0
        if is_free:
            return None, False

        # closest known model: strip trailing variant suffixes, then version line
        low = target.lower()
        variants = []
        parts = low.split("-")
        for cut in range(len(parts) - 1, 0, -1):
            variants.append("-".join(parts[:cut]))
        for candidate in variants:
            alias = self.aliases.get(candidate)
            if self.known(alias) and self._same_family(alias, norm):
                return alias, True
            cand_norm = self.normalize(candidate)
            if self.known(cand_norm) and self._same_family(cand_norm, norm):
                return cand_norm, True
        for candidate in [norm] + [self.normalize(v) for v in variants]:
            pred = self._predecessor(candidate)
            if pred and self._same_family(pred, norm):
                return pred, True
        # A named tier must never be silently dropped by a family fallback.
        tiers = self._tiers(norm)
        if tiers:
            vendor, _, name = (norm or "").rpartition("/")
            family = name.split("-")[0]
            requested_tokens = set(re.findall(r"[a-z]+", name))
            modalities = {"image", "audio", "search", "realtime", "tts", "transcribe", "embedding"}
            matches = [model_id for model_id in self.prices
                       if model_id.startswith(vendor + "/" + family)
                       and self._tiers(model_id) == tiers and ":" not in model_id
                       and not ((set(re.findall(r"[a-z]+", model_id.rpartition("/")[2]))
                                 & modalities) - requested_tokens)]
            if matches:
                requested = self._model_line(name)
                def rank(model_id):
                    line = self._model_line(model_id.rpartition("/")[2])
                    version = line[1] if line else (0, 0)
                    target = requested[1] if requested else (0, 0)
                    tokens = set(re.findall(r"[a-z]+", model_id.rpartition("/")[2]))
                    extra = tokens - requested_tokens
                    return (version <= target, version if version <= target else (-version[0], -version[1]),
                            not extra, -len(extra), model_id)
                return max(matches, key=rank), True
        # family keyword fallback
        for keyword, representative in FAMILY_FALLBACK:
            if keyword in low:
                if keyword == "gemini":
                    representative = GEMINI_FLASH if "flash" in low else GEMINI_PRO
                if not tiers or self._tiers(representative) == tiers:
                    return representative, True
        return AGENT_DEFAULT.get(agent or "", GLOBAL_DEFAULT), True

    @staticmethod
    def _tiers(name):
        return frozenset(re.findall(r"(?:^|[-/])(mini|nano|flash|pro|haiku|sonnet|opus)(?=$|[-:.])", name or ""))

    @staticmethod
    def _same_family(candidate, norm):
        """A stripped name must keep the vendor and enough of the name to be meaningful
        (``gemini-3`` is not a usable stand-in for ``gemini-3-flash-a``)."""
        if not candidate or not norm:
            return False
        c_vendor, _, c_name = candidate.rpartition("/")
        n_vendor, _, _ = norm.rpartition("/")
        if c_vendor != n_vendor or PriceBook._tiers(candidate) != PriceBook._tiers(norm):
            return False
        return bool(re.search(r"[a-z]", c_name.split("-")[-1])) or "." in c_name

    def price(self, model_id):
        if not model_id:
            return dict(ZERO)
        cached = self._price_cache.get(model_id)
        if cached is not None:
            return cached
        p = self.prices.get(model_id, {})
        out = {
            "in": float(p.get("in", 0.0) or 0.0),
            "out": float(p.get("out", 0.0) or 0.0),
            "cache_read": float(p.get("cache_read", 0.0) or 0.0),
            "cache_write": float(p.get("cache_write", 0.0) or 0.0),
        }
        if "write1h" in p:
            out["write1h"] = float(p["write1h"])
        elif model_id.startswith("anthropic/"):
            out["write1h"] = out["in"] * 2  # Anthropic 1h cache write = 2x input
        else:
            out["write1h"] = out["cache_write"]
        self._price_cache[model_id] = out
        return out

    def get_params(self, model, agent):
        key = (model, agent)
        params = self._fast_cost_cache.get(key)
        if params is None:
            model_id, estimated = self.resolve(model, agent)
            if model_id is None:
                params = (None, None, None, None, None, None, estimated)
            else:
                p = self.price(model_id)
                tier = LONG_PROMPT_TIERS.get(self._derived_from.get(model_id, model_id))
                params = (p["in"], p["out"], p["cache_read"], p["cache_write"], p["write1h"], tier, estimated)
            self._fast_cost_cache[key] = params
        return params

    def cost(self, model, agent, input_tokens=0, output_tokens=0, cache_read=0,
             cache_write=0, cache_write_1h=0):
        """USD cost of one message. ``cache_write`` is the total cache write;
        ``cache_write_1h`` is the part of it written with the 1h TTL."""
        p_in, p_out, p_cr, p_cw, p_w1, tier, estimated = self.get_params(model, agent)
        if p_in is None:
            return 0.0, estimated

        if cache_write_1h:
            w1 = min(max(cache_write_1h, 0), cache_write)
            w5 = cache_write - w1
            cost = (input_tokens * p_in + output_tokens * p_out + cache_read * p_cr
                    + w5 * p_cw + w1 * p_w1) / 1e6
        else:
            cost = (input_tokens * p_in + output_tokens * p_out + cache_read * p_cr
                    + cache_write * p_cw) / 1e6
        if tier:
            cost = apply_long_prompt_tier(cost, tier, input_tokens + cache_read + cache_write,
                                          output_tokens * p_out / 1e6)
        return cost, estimated


_DEFAULT_BOOK = None


def default_book():
    global _DEFAULT_BOOK
    if _DEFAULT_BOOK is None:
        _DEFAULT_BOOK = PriceBook()
    return _DEFAULT_BOOK


def reset_default_book():
    """Drop the shared book so the next caller reads the price files again."""
    global _DEFAULT_BOOK
    _DEFAULT_BOOK = None
