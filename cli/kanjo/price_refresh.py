"""Weekly refresh of public model prices.

About once a week this sends one GET to OpenRouter's public model list
(https://openrouter.ai/api/v1/models), the same source ``pricing.json`` is
derived from. The request has no key, no cookie and no query string, and names
nothing about this machine: no models in use, no token counts, no account.

The result goes to ``pricing_live.json`` in the data directory. ``PriceBook``
layers it above every shipped price and below the user's own ``pricing_overrides.json``.
Prices OpenRouter does not list, or lists only in part, keep their shipped values.
A failed or implausible download changes nothing: the last good file stays.

``KANJO_NO_NETWORK=1`` or ``no_network = true`` turns it off with every other
request; ``price_refresh = false`` turns off only this one.

The idea of checking prices in the background follows Tokei
(https://github.com/cclank/tokei, docs/automatic-pricing.md); no code is shared.
"""

from __future__ import annotations

import json
import math
import os
import sys
import tempfile
import time
import urllib.parse
import urllib.request
from typing import Dict, Optional

from .atomic_io import replace_with_retry

SOURCE_URL = "https://openrouter.ai/api/v1/models"
CHECK_INTERVAL = 7 * 24 * 3600.0   # after a successful check
RETRY_INTERVAL = 24 * 3600.0       # after a failed one
REQUEST_TIMEOUT = 5
TOTAL_BUDGET = 10.0                # an export never waits longer than this for a slow download
MAX_RESPONSE_BYTES = 8 * 1024 * 1024
MIN_MODELS = 100                   # fewer means a broken or partial answer
MAX_USD_PER_MILLION = 5000.0
MAX_CHANGE = 3.0                   # a bigger jump on a known model is not trusted

# Our field -> OpenRouter's (USD per token, as strings).
_FIELDS = {
    "in": "prompt",
    "out": "completion",
    "cache_read": "input_cache_read",
    "cache_write": "input_cache_write",
    "write1h": "input_cache_write_1h",
}


def live_pricing_path() -> str:
    from .ledger import data_dir
    return os.path.join(data_dir(), "pricing_live.json")


def _state_path() -> str:
    from .ledger import data_dir
    return os.path.join(data_dir(), "pricing_refresh_state.json")


def _read(path: str) -> dict:
    try:
        with open(path, "r", encoding="utf-8") as handle:
            data = json.load(handle)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def _write(path: str, data: dict) -> None:
    directory = os.path.dirname(path)
    os.makedirs(directory, exist_ok=True)
    fd, tmp = tempfile.mkstemp(prefix=".pricing-", dir=directory)
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as handle:
            json.dump(data, handle, ensure_ascii=False, indent=1, sort_keys=True)
        replace_with_retry(tmp, path)
    except BaseException:
        try:
            os.remove(tmp)
        except OSError:
            pass
        raise


def _number(value) -> Optional[float]:
    if isinstance(value, bool) or not isinstance(value, (int, float, str)):
        return None
    try:
        number = float(value)
    except ValueError:
        return None
    return number if math.isfinite(number) else None


def _valid_price(price) -> bool:
    """Input and output are both charged, and every field is a sane number."""
    if not isinstance(price, dict):
        return False
    for field in _FIELDS:
        value = price.get(field, 0.0)
        if isinstance(value, bool) or not isinstance(value, (int, float)):
            return False
        if not 0.0 <= value <= MAX_USD_PER_MILLION:  # also rejects NaN
            return False
    return price.get("in", 0.0) > 0 and price.get("out", 0.0) > 0


def _plain_model_id(model_id) -> bool:
    """A real model: not a router, a moving ``~…-latest`` alias or a ``:free`` / ``:batch`` variant."""
    return (isinstance(model_id, str) and "/" in model_id and ":" not in model_id
            and not model_id.startswith(("~", "openrouter/")))


def parse_models(payload) -> Dict[str, dict]:
    """OpenRouter's answer -> ``{model id: USD per 1M tokens}``, keeping only sound entries."""
    rows = payload.get("data") if isinstance(payload, dict) else None
    models: Dict[str, dict] = {}
    for row in rows if isinstance(rows, list) else []:
        if not isinstance(row, dict) or not _plain_model_id(row.get("id")):
            continue
        raw = row.get("pricing")
        if not isinstance(raw, dict):
            continue
        price = {}
        for field, name in _FIELDS.items():
            if raw.get(name) is None:
                continue
            number = _number(raw[name])
            # Unreadable numbers fail validation below instead of becoming 0.
            price[field] = -1.0 if number is None else round(number * 1e6, 6)
        if _valid_price(price):
            models[row["id"].lower()] = price
    return models


def _fetch() -> Dict[str, dict]:
    from .net import ssl_context
    request = urllib.request.Request(SOURCE_URL, headers={
        "Accept": "application/json",
        "User-Agent": "Kanjo",
    })
    deadline = time.monotonic() + TOTAL_BUDGET
    with urllib.request.urlopen(request, timeout=REQUEST_TIMEOUT, context=ssl_context()) as response:
        final = urllib.parse.urlparse(response.geturl())
        if final.scheme != "https" or final.hostname != "openrouter.ai":
            raise ValueError("redirected to another host")
        chunks, size = [], 0
        while True:
            chunk = response.read1(256 * 1024)
            if not chunk:
                break
            size += len(chunk)
            if size > MAX_RESPONSE_BYTES:
                raise ValueError("response too large")
            if time.monotonic() > deadline:
                raise TimeoutError("price download took too long")
            chunks.append(chunk)
    models = parse_models(json.loads(b"".join(chunks).decode("utf-8")))
    if len(models) < MIN_MODELS:
        raise ValueError("only %d usable models" % len(models))
    return models


def _due(state: dict, now: float) -> bool:
    next_check = _number(state.get("next_check"))
    # A clock that was once far ahead must not stop checks for good.
    return next_check is None or now >= next_check or next_check - now > CHECK_INTERVAL


def refresh_if_due(config=None, now: Optional[float] = None, fetch=None) -> bool:
    """Refresh the live price table when a week has passed. True when prices changed.

    Never raises: prices are an estimate, and an export must not fail over them.
    """
    from .quota_fetch import is_network_disabled
    if is_network_disabled() or getattr(config, "no_network", False) \
            or not getattr(config, "price_refresh", True):
        return False
    now = time.time() if now is None else now
    try:
        if not _due(_read(_state_path()), now):
            return False
        # Claimed before the request, so parallel exports do not all ask, and a
        # crash or a failure waits a day.
        _write(_state_path(), {"next_check": now + RETRY_INTERVAL})
        models = (fetch or _fetch)()
        changed = models != _read(live_pricing_path()).get("models")
        if changed:
            _write(live_pricing_path(), {
                "_meta": {"source": SOURCE_URL, "fetched_at": now},
                "models": models,
            })
            from . import pricing
            pricing.reset_default_book()
        _write(_state_path(), {"next_check": now + CHECK_INTERVAL})
        return changed
    except Exception as exc:
        if os.environ.get("KANJO_PRICE_DEBUG") == "1":
            sys.stderr.write("price_debug: %s\n" % type(exc).__name__)
        return False


def load_live(path: Optional[str] = None, newer_than: float = 0.0) -> Dict[str, dict]:
    """The last good table, or ``{}`` when there is none or the shipped one is newer."""
    doc = _read(path or live_pricing_path())
    meta, models = doc.get("_meta"), doc.get("models")
    fetched_at = _number(meta.get("fetched_at")) if isinstance(meta, dict) else None
    if fetched_at is None or fetched_at <= newer_than or not isinstance(models, dict):
        return {}
    return {k: v for k, v in models.items() if _plain_model_id(k) and _valid_price(v)}


def accept(known: Optional[dict], live: dict) -> Optional[dict]:
    """The fields of ``live`` to lay over ``known``, or None to keep ``known``.

    OpenRouter sometimes lists a third-party host's price for a model, far from
    the vendor's own, so a large jump on a model with a shipped price is ignored.
    """
    if not known or not known.get("in") or not known.get("out"):
        return dict(live)
    for field in ("in", "out"):
        ratio = live[field] / known[field]
        if not 1 / MAX_CHANGE <= ratio <= MAX_CHANGE:
            return None
    # A cache price OpenRouter leaves out is unknown, not free.
    return {k: v for k, v in live.items() if v > 0 or not known.get(k)}
