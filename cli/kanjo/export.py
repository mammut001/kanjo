"""Scan all agent logs and assemble the CONTRACT.md JSON document."""

from __future__ import annotations

import functools
import hashlib
import json
import math
import operator
import os
import re
import sys
import tempfile
import time
from collections import defaultdict
from contextlib import nullcontext
from dataclasses import dataclass, field
from datetime import datetime, timezone, timedelta
from typing import Callable, Dict, List, Optional, Set, Tuple

from . import attribution as attr
from . import balances
from . import perf as perf_mod
from . import quota
from . import winsupport, wsl
from .config import Config, default_config_paths, family_scope, normalize_family_agents
from .cache import _cache_dir, _dump_session, _load_session, _signature, _FILE_LIKE, not_readable, source_path
from .atomic_io import replace_with_retry
from .device import build_device_info
from .ledger import Ledger, ScanScope, entry_key, marker_key
from .subscriptions import subscriptions as load_subscriptions
from .identity import Resolver, ScratchpadDecoder
from .price_refresh import live_pricing_path
from .pricing import PriceBook, apply_long_prompt_tier, default_book, user_overrides_path
from .providers import provider_for, PROVIDER_LABELS, strip_vendor_prefix
from .sources import (
    antigravity, claude, codebuddy, codex, commandcode, copilot,
    deepseek_harness, devin, grok, grok_bot, hermes, kimicode,
    mimocode, minimax, musecode, omp, openclaw, opencode, pi,
    prime_agent, qoder_ide, qodercli, qodercli_cn, qoderwork, qwen,
    qwenwork, trae, trae_cn, workbuddy, workbuddy_ai, zcode,
)
from . import __version__
from .sources.base import (AGENT_LABELS, Message, ParseError, Session, drop_impossible_numbers, iso_utc,
                           local_day, local_timezone_name, local_zone, repair_text, session_label, valid_text)

SCHEMA_VERSION = 1
COST_NOTE = "API-equivalent cost estimated from public API prices. Not actual subscription spend."
SOURCES = {
    "claude": claude,
    "antigravity": antigravity,
    "codex": codex,
    "grok": grok,
    "qwen": qwen,
    "commandcode": commandcode,
    "minimax": minimax,
    "opencode": opencode,
    "copilot": copilot,
    "pi": pi,
    "workbuddy": workbuddy,
    "workbuddy_ai": workbuddy_ai,
    "qwenwork": qwenwork,
    "grok_bot": grok_bot,
    "qoderwork": qoderwork,
    "qodercli": qodercli,
    "qodercli_cn": qodercli_cn,
    "zcode": zcode,
    "kimicode": kimicode,
    "musecode": musecode,
    "codebuddy": codebuddy,
    "qoder_ide": qoder_ide,
    "hermes": hermes,
    "openclaw": openclaw,
    "devin": devin,
    "mimocode": mimocode,
    "prime_agent": prime_agent,
    "omp": omp,
    "deepseek_harness": deepseek_harness,
    "trae": trae,
    "trae_cn": trae_cn,
}
TOKEN_FIELDS = ("input", "output", "cache_read", "cache_write", "thinking")


# ---- scanning ------------------------------------------------------------------
@dataclass
class SourceStats:
    agent: str
    dirs: List[str]
    files: int = 0
    sessions: int = 0
    subagents: int = 0
    failed: int = 0
    messages: int = 0


@dataclass
class ScanResult:
    sessions: List[Session]
    failed_files: List[str]
    stats: Dict[str, SourceStats]
    ledger: Optional[dict] = None


# Agents whose session start comes from the session's own creation time.
_START_FROM_ORIGIN = frozenset({"grok"})

def _discover(module, roots: List[str]) -> Optional[list]:
    """The agent's log files, or ``None`` when looking for them failed: one
    agent's unexpected files must not take the others' usage down with them."""
    try:
        return list(module.discover(roots))
    except Exception:
        return None


def scan(dirs: Optional[Dict[str, List[str]]] = None, cache=None, ledger: Optional[Ledger] = None) -> ScanResult:
    """Parse every log file. ``dirs`` maps agent -> directories (defaults to the
    standard locations, overridable with KANJO_<AGENT>_DIR).

    Each parsed session is upserted into the permanent ledger (loaded once).
    Files that share a session id are one ledger row whose ``source_paths``
    lists every file. A file with no billable messages, or that fails to parse,
    is recorded as an empty or error row and is not exported as a session.
    After the files, sessions whose logs have all disappeared are appended from
    the ledger so they still flow through dedupe and export. A file that is still
    on disk is never also taken from the ledger.
    """
    sessions: List[Session] = []
    failed: List[str] = []
    stats: Dict[str, SourceStats] = {}
    ledger = ledger or Ledger()
    ledger._keys_by_path = None  # this scan starts from what the ledger holds now
    if cache is not None:
        # usage/accounts pass only antigravity. A later cache.save() (including
        # the one at the end of this function and the one in build_export) must
        # not treat every other agent's rows as deleted files.
        cache._evict_agents = None if dirs is None else set(dirs)
    if dirs is None:
        winsupport.unread.clear()
    partial: Set[str] = set()  # logs whose result misses a file that could not be opened
    stale: Set[str] = set()  # logs that could not be opened themselves, with the result of an earlier run
    seen = set()
    grouped: Dict[str, List[Session]] = {}
    grouped_paths: Dict[str, List[str]] = {}
    signatures = ledger.signatures = getattr(cache, "signatures", {}) if cache else {}
    scope = ScanScope()
    if dirs is None or "antigravity" in dirs:
        _record_app_login()
    for agent, module in SOURCES.items():
        if dirs is not None:
            roots = dirs.get(agent, [])
        else:
            roots = module.roots() + wsl.roots(agent)
        st = SourceStats(agent=agent, dirs=[r for r in roots])
        stats[agent] = st
        parse = module.parse_file
        if cache and agent == claude.AGENT:
            # A session needs its sub-agent logs, which are scanned on their own as well.
            parse = functools.partial(claude.parse_file, checkpoints=cache.checkpoints)
            log_parser = wsl.reader(parse)
            parse = functools.partial(parse, read_sub_agent=lambda path, parent:
                                      cache.get(claude.AGENT, path, parent, log_parser))
        parse = wsl.reader(parse)
        found = _discover(module, roots)
        if found is None:
            st.failed += 1
            failed.extend(roots)
            continue
        scope.note_roots(agent, roots)
        # Outside everything else, because the ledger holds the paths as wsl.reader writes them.
        # Bound now: the loop variable moves on.
        def read(path, parent, parse=parse):
            return ledger.restore_lost(parse(path, parent), path)

        for path, parent in found:
            before = len(winsupport.unread)
            path = winsupport.openable_path(path)
            parent = valid_text(parent)
            scope.note_path(agent, path)
            st.files += 1
            if not cache:
                signatures[path] = _signature(path)
            try:
                session = cache.get(agent, path, parent, read) if cache else read(path, parent)
            except ParseError as exc:
                st.failed += 1
                failed.append(path)
                if not_readable(exc):
                    continue  # nothing is known about what is in it, so nothing is recorded
                if not cache or path in getattr(cache, "modified_keys", set()) or not ledger.is_known_key(marker_key(agent, path)):
                    ledger.note_unparsed(agent, path, error=_error_text(exc))
                continue
            except Exception as exc:  # unknown format change: count it, never abort the scan
                st.failed += 1
                failed.append(path)
                if not_readable(exc):
                    continue  # nothing is known about what is in it, so nothing is recorded
                if not cache or path in getattr(cache, "modified_keys", set()) or not ledger.is_known_key(marker_key(agent, path)):
                    ledger.note_unparsed(agent, path, error=_error_text(exc))
                continue
            if not cache:  # the cache does this once, when it parses the file
                repair_text(session)
            drop_impossible_numbers(session)
            if not session.messages:
                if len(winsupport.unread) > before:
                    continue  # perhaps not empty at all; what the ledger has stays
                m_key = marker_key(agent, path)
                if not cache or path in getattr(cache, "modified_keys", set()) or not ledger.is_known_key(m_key):
                    ledger.note_unparsed(agent, path)
                continue
            st.messages += len(session.messages)
            if session.subagent_of:
                st.subagents += 1
            else:
                st.sessions += 1
            key = entry_key(session.agent, session.id, session.subagent_of)
            seen.add(key)
            sessions.append(session)
            grouped.setdefault(key, []).append(session)
            grouped_paths.setdefault(key, []).append(path)
            if len(winsupport.unread) > before:
                partial.add(path)
                if path in winsupport.unread[before:]:
                    stale.add(path)
        skipped = getattr(module, "skipped_paths", None)
        if callable(skipped):
            for path in skipped():
                scope.note_path(agent, path)
    _follow_parents(sessions)
    if hasattr(ledger, "set_scan_scope"):
        ledger.set_scan_scope(scope)
    modified_keys = getattr(cache, "modified_keys", None) if cache else None
    completed = getattr(cache, "completed", set())
    changed = [key for key, paths in grouped_paths.items()
               if modified_keys is None or any(path in modified_keys or path in partial for path in paths)]
    if hasattr(ledger, "prepare_updates"):
        ledger.prepare_updates(changed)
    for key, group in grouped.items():
        # Copy before merging: ``_merge_same_id`` mutates its input, and the
        # originals still go through export dedupe one file at a time.
        # Skip rewriting unchanged sessions already recorded in ledger.
        head = group[0]
        paths = grouped_paths[key]
        fresh = modified_keys is None or any(p in modified_keys for p in paths)
        incomplete = any(p in partial for p in paths)
        known = ledger.is_known(head.agent, head.id, head.subagent_of)
        if incomplete and (any(p in stale for p in paths) or fresh and known):
            continue  # the next run can usually read everything; what the ledger has stays until then
        if not fresh and not incomplete and known:
            continue
        ledger.note_file(_merged_copy(group), paths, partial=incomplete)
        if not incomplete:
            for path in completed.intersection(paths):
                ledger.drop_partial(head.agent, path, key)
    for key, session in ledger.orphan_sessions(exclude_keys=seen):
        if key in seen or wsl.log_state(session.file) == wsl.OFF:
            continue
        drop_impossible_numbers(session)  # recorded before this check existed
        if session.agent == "antigravity":
            try:
                from .antigravity_accounts import apply_accounts
                apply_accounts(session, keep_known=True)
            except Exception:
                pass
        sessions.append(session)
        st = stats.get(session.agent)
        if st is None:
            continue
        st.messages += len(session.messages)
        if session.subagent_of:
            st.subagents += 1
        else:
            st.sessions += 1
    _follow_parents(sessions)
    with getattr(ledger, "locked", nullcontext)():
        ledger.save()
        if cache:
            left_out = getattr(ledger, "left_out", None)
            if left_out:
                cache.forget(left_out)
            cache.save()
    return ScanResult(sessions=sessions, failed_files=failed, stats=stats, ledger=ledger.summary())


def _record_app_login() -> None:
    """Antigravity desktop app: note the signed-in account (rule 3 login record)."""
    try:
        from .antigravity_accounts import record_app_login
        record_app_login()
    except Exception:
        pass


def _follow_parents(sessions: List[Session]) -> None:
    """Antigravity sub-agents take their parent's source (app or agy)."""
    try:
        from .antigravity_accounts import follow_parents
        follow_parents(sessions)
    except Exception:
        pass


def _error_text(exc: BaseException) -> str:
    text = str(exc).strip()
    return text or exc.__class__.__name__


def _merged_copy(group: List[Session]) -> Session:
    """One session carrying every file's messages, without mutating ``group``."""
    if len(group) == 1:
        return group[0]
    copies = [_load_session(_dump_session(item)) for item in group]
    return _merge_same_id(copies)[0]


def _merge_same_id(sessions: List[Session]) -> List[Session]:
    """Codex can keep one thread in two files (sessions/ and archived_sessions/)."""
    by_key: Dict[Tuple[str, str], Session] = {}
    out_indices: Dict[Tuple[str, str], int] = {}
    cloned: Set[Tuple[str, str]] = set()
    out: List[Session] = []
    for s in sessions:
        key = (s.agent, s.id)
        first = by_key.get(key)
        if first is None:
            by_key[key] = s
            out_indices[key] = len(out)
            out.append(s)
            continue
        if key not in cloned:
            first = Session(
                id=first.id,
                agent=first.agent,
                file=first.file,
                started=first.started,
                ended=first.ended,
                origin_ts=first.origin_ts,
                cwd=first.cwd,
                branch=first.branch,
                messages=list(first.messages),
                tool_paths=[list(call) for call in first.tool_paths],
                subagent_of=first.subagent_of,
                title=first.title,
                cwd_counts=dict(first.cwd_counts),
                remote_hints=dict(first.remote_hints),
                source=first.source,
            )
            by_key[key] = first
            out[out_indices[key]] = first
            cloned.add(key)
        first.messages.extend(s.messages)
        first.tool_paths.extend([list(call) for call in s.tool_paths])
        first.note_time(s.started)
        first.note_time(s.ended)
        if s.origin_ts is not None and (first.origin_ts is None or s.origin_ts < first.origin_ts):
            first.origin_ts = s.origin_ts
        for cwd, n in s.cwd_counts.items():
            first.note_cwd(cwd, n)
        first.remote_hints.update(s.remote_hints)
        first.title = first.title or s.title
        first.branch = first.branch or s.branch
        first.subagent_of = first.subagent_of or s.subagent_of
        first.source = first.source or s.source
    return out


def dedupe(sessions: List[Session]) -> List[Session]:
    """Each message key is billed once, in the earliest session that has it
    (resumed / forked sessions copy earlier history; ATTRIBUTION.md section 7)."""
    sessions = _merge_same_id(sessions)
    def order(s: Session):
        t = s.origin_ts if s.origin_ts is not None else s.started
        return (t if t is not None else math.inf, s.agent, s.id)

    sessions.sort(key=order)
    seen = set()
    for s in sessions:
        kept = []
        for m in sorted(s.messages, key=lambda m: m.ts):
            if m.key:
                if m.key in seen:
                    continue
                seen.add(m.key)
            kept.append(m)
        s.messages = kept
    return sessions


# ---- units: a top-level session plus the sub-agents that follow it ----------------
@dataclass
class Unit:
    top: Session
    subs: List[Session] = field(default_factory=list)

    @property
    def messages(self) -> List[Message]:
        if not self.subs:
            return self.top.messages
        msgs = list(self.top.messages)
        for s in self.subs:
            msgs.extend(s.messages)
        return msgs

    # CONTRACT.md: started / ended are the first / last billed message
    @property
    def started(self):
        msgs = self.messages
        return min(m.ts for m in msgs) if msgs else 0.0

    @property
    def ended(self):
        msgs = self.messages
        return max(m.ts for m in msgs) if msgs else 0.0


def build_units(sessions: List[Session]) -> List[Unit]:
    by_id: Dict[Tuple[str, str], Session] = {(s.agent, s.id): s for s in sessions}

    def root_of(s: Session) -> Session:
        seen = set()
        cur = s
        while cur.subagent_of and (cur.agent, cur.subagent_of) in by_id and cur.id not in seen:
            seen.add(cur.id)
            cur = by_id[(cur.agent, cur.subagent_of)]
        return cur

    units: Dict[Tuple[str, str], Unit] = {}
    order: List[Tuple[str, str]] = []
    for s in sessions:
        root = root_of(s)
        key = (root.agent, root.id)
        if key not in units:
            units[key] = Unit(top=root)
            order.append(key)
        if root is not s:
            units[key].subs.append(s)
    result = [units[k] for k in order]
    # sessions with nothing billed (fully de-duplicated forks, aborted runs) carry no cost
    return [u for u in result if u.messages]


# ---- aggregation helpers ----------------------------------------------------------
def _tokens(values: Dict[str, float]) -> Dict[str, int]:
    t = {k: int(round(values.get(k, 0))) for k in TOKEN_FIELDS}
    t["total"] = t["input"] + t["output"] + t["cache_read"] + t["cache_write"]
    return t


def _apportion(total: int, shares: List[float]) -> List[int]:
    """Integer split of ``total`` by ``shares`` that sums exactly to ``total``."""
    raw = [total * s for s in shares]
    base = [int(math.floor(x)) for x in raw]
    rest = total - sum(base)
    order = sorted(range(len(shares)), key=lambda i: (-(raw[i] - base[i]), i))
    for i in order[:max(rest, 0)]:
        base[i] += 1
    return base


def _apportion_by_weight(total: int, weights: Dict[str, float]) -> Dict[str, int]:
    """Largest-remainder split of ``total`` over ``weights`` keys; sums exactly to ``total``."""
    keys = sorted(weights)
    w = sum(weights.values())
    if not keys:
        return {}
    if w <= 0:
        return {k: (total if i == 0 else 0) for i, k in enumerate(keys)}
    return dict(zip(keys, _apportion(total, [weights[k] / w for k in keys])))


class Agg:
    def __init__(self):
        self.cost = 0.0
        self.credits = 0.0
        self.tokens = defaultdict(float)
        self.sessions = 0
        self.first = None
        self.last = None

    def add_day(self, day: str):
        if self.first is None or day < self.first:
            self.first = day
        if self.last is None or day > self.last:
            self.last = day

    def to_json(self) -> dict:
        return {
            "cost": round(self.cost, 4),
            "credits": round(self.credits, 4),
            "tokens": _tokens(self.tokens),
            "sessions": self.sessions,
            "first_active": self.first,
            "last_active": self.last,
        }


class ProjectAgg(Agg):
    def __init__(self):
        super().__init__()
        self.by_agent: Dict[str, Agg] = defaultdict(Agg)
        self.by_model: Dict[Tuple[str, str], Agg] = defaultdict(Agg)
        self.by_model_by_day: Dict[Tuple[str, str, str], Agg] = defaultdict(Agg)
        self.model_estimated: Dict[Tuple[str, str], bool] = {}
        self.by_day: Dict[str, Agg] = defaultdict(Agg)
        # day -> agent -> cost, split with the same share as by_day so the parts sum to the day
        self.by_day_agent: Dict[str, Dict[str, float]] = defaultdict(lambda: defaultdict(float))
        # day -> agent -> tokens.total (float, share-weighted); turned into integers that sum
        # exactly to the day's tokens with the largest-remainder method
        self.by_day_agent_tokens: Dict[str, Dict[str, float]] = defaultdict(lambda: defaultdict(float))
        self.by_branch: Dict[str, Agg] = defaultdict(Agg)
        self.any_branch = False
        self.details: List[dict] = []

    def add_model_day(self, day, model, agent, cost, tokens, share=1.0, credits=0.0):
        row = self.by_model_by_day[day, model, agent]
        row.cost += cost * share
        row.credits += credits * share
        for field in TOKEN_FIELDS:
            row.tokens[field] += tokens[field] if share == 1.0 else tokens[field] * share

    def model_days_json(self):
        rows = []
        for (day, model, agent), row in sorted(self.by_model_by_day.items()):
            item = {"day": day, "model": model, "agent": agent, "cost": round(row.cost, 6),
                    "tokens": _tokens(row.tokens), "estimated": self.model_estimated.get((model, agent), False)}
            if row.credits:
                item["credits"] = round(row.credits, 4)
            rows.append(item)
        return rows


# ---- main entry -------------------------------------------------------------------
def _build_antigravity_accounts(sessions: List[Session],
                                quota_windows: Optional[dict],
                                subscriptions: Optional[dict],
                                prices: PriceBook,
                                now: datetime,
                                antigravity_accounts_cfg: Optional[Dict[str, dict]] = None,
                                tz_name: Optional[str] = None) -> Optional[dict]:
    """Build the antigravity_accounts section for export."""
    agy_qw = quota_windows.get("antigravity") if isinstance(quota_windows, dict) else None
    window_start_dt = None
    window_kind = None

    if agy_qw and isinstance(agy_qw, dict) and agy_qw.get("weekly_resets_at"):
        try:
            reset_str = agy_qw["weekly_resets_at"]
            reset_iso = reset_str[:-1] + "+00:00" if reset_str.endswith(("Z", "z")) else reset_str
            reset_dt = datetime.fromisoformat(reset_iso)
            if reset_dt.tzinfo is None:
                reset_dt = reset_dt.replace(tzinfo=timezone.utc)
            else:
                reset_dt = reset_dt.astimezone(timezone.utc)
            if reset_dt > now:
                hours = agy_qw.get("weekly_window_hours") or 168
                window_start_dt = reset_dt - timedelta(hours=hours)
                window_kind = "quota_week"
        except (ValueError, TypeError):
            window_start_dt = None

    if window_start_dt is None:
        agy_sub = subscriptions.get("antigravity") if isinstance(subscriptions, dict) else None
        if agy_sub and isinstance(agy_sub, dict) and agy_sub.get("cycle_start"):
            try:
                cycle_str = agy_sub["cycle_start"]
                cycle_iso = cycle_str[:-1] + "+00:00" if cycle_str.endswith(("Z", "z")) else cycle_str
                cycle_dt = datetime.fromisoformat(cycle_iso)
                if cycle_dt.tzinfo is None:
                    cycle_dt = cycle_dt.replace(tzinfo=timezone.utc)
                else:
                    cycle_dt = cycle_dt.astimezone(timezone.utc)
                window_start_dt = cycle_dt
                window_kind = "billing_cycle"
            except (ValueError, TypeError):
                window_start_dt = None

    if window_start_dt is None:
        window_start_dt = now - timedelta(days=7)
        window_kind = "last_7_days"

    window_start_iso = window_start_dt.strftime("%Y-%m-%dT%H:%M:%SZ")
    window_start_ts = window_start_dt.timestamp()
    now_ts = now.timestamp()

    saved_accounts: Set[str] = set()
    try:
        from . import agy_login
        backend = agy_login.get_backend()
        if backend is not None and not (
            isinstance(backend, agy_login.SecurityKeychainBackend)
            and os.environ.get("KANJO_DATA_DIR")
            and not os.environ.get("KANJO_AGY_LOGIN_SYNC")
        ):
            saved_accounts = set(backend.list_saved())
    except Exception:
        saved_accounts = set()

    try:
        from .antigravity_accounts import get_account_index
        agy_index = get_account_index()
    except Exception:
        agy_index = None

    try:
        from .antigravity_accounts import _normalize_account_email, compute_antigravity_by_day
    except Exception:
        _normalize_account_email = lambda r: r.strip().lower() if isinstance(r, str) and r.strip() else None  # noqa: E731
        compute_antigravity_by_day = None

    from .subscriptions import resolve_antigravity_account_plan

    cfg_by_email: Dict[str, dict] = {}
    if isinstance(antigravity_accounts_cfg, dict):
        for raw_email, spec in antigravity_accounts_cfg.items():
            norm_email = _normalize_account_email(raw_email)
            if norm_email and isinstance(spec, dict):
                cfg_by_email[norm_email] = spec

    all_emails: Set[str] = set(saved_accounts)
    if agy_index is not None:
        for span in agy_index.spans:
            for em in span.emails:
                if em:
                    all_emails.add(em.lower())

    for s in sessions:
        if s.agent == "antigravity":
            for m in s.messages:
                acc = _normalize_account_email(m.account)
                if acc:
                    all_emails.add(acc)

    for cfg_email, cfg_spec in cfg_by_email.items():
        if resolve_antigravity_account_plan(cfg_spec) is not None:
            all_emails.add(cfg_email)

    # Omit key entirely when no account has ever been seen, saved, or configured with a plan
    if not all_emails:
        return None

    account_stats = {
        em: {
            "email": em,
            "tokens": 0,
            "cost_usd": 0.0,
            "messages": 0,
            "last_seen_ts": None,
            "saved_login": em in saved_accounts,
        }
        for em in all_emails
    }
    unknown_tokens = 0
    unknown_cost = 0.0

    for s in sessions:
        if s.agent != "antigravity":
            continue
        for m in s.messages:
            acc = _normalize_account_email(m.account)
            if acc and acc in account_stats:
                if account_stats[acc]["last_seen_ts"] is None or m.ts > account_stats[acc]["last_seen_ts"]:
                    account_stats[acc]["last_seen_ts"] = m.ts

            # Check window [window_start, now]
            if window_start_ts <= m.ts <= now_ts:
                m_tokens = m.input + m.output + m.cache_read + m.cache_write
                m_cost, _ = prices.cost(m.model, "antigravity", m.input, m.output, m.cache_read,
                                        m.cache_write, m.cache_write_1h)
                if acc:
                    account_stats[acc]["tokens"] += m_tokens
                    account_stats[acc]["cost_usd"] += m_cost
                    account_stats[acc]["messages"] += 1
                else:
                    unknown_tokens += m_tokens
                    unknown_cost += m_cost

    # Update last_seen from launch spans if newer
    if agy_index is not None:
        for span in agy_index.spans:
            for em in span.emails:
                em_clean = em.lower()
                if em_clean in account_stats:
                    if account_stats[em_clean]["last_seen_ts"] is None or span.end > account_stats[em_clean]["last_seen_ts"]:
                        account_stats[em_clean]["last_seen_ts"] = span.end

    try:
        from .quota_fetch import load_antigravity_account_quotas
        account_quotas = load_antigravity_account_quotas(now=now_ts)
    except Exception:
        account_quotas = {}

    accounts_rows = []
    for em, st in account_stats.items():
        row = {
            "email": em,
            "tokens": st["tokens"],
            "cost_usd": round(st["cost_usd"], 4),
            "messages": st["messages"],
            "last_seen": iso_utc(st["last_seen_ts"]) if st["last_seen_ts"] is not None else None,
            "saved_login": st["saved_login"],
        }
        plan_obj = resolve_antigravity_account_plan(cfg_by_email.get(em))
        if plan_obj is not None:
            row["plan"] = plan_obj
        quota_obj = account_quotas.get(em)
        if quota_obj is not None:
            row["quota"] = quota_obj
        accounts_rows.append(row)

    # Sort: tokens desc, then email
    accounts_rows.sort(key=lambda a: (-a["tokens"], a["email"]))

    current_account = agy_index.get_current_account() if agy_index is not None else None
    by_day = compute_antigravity_by_day(sessions, tz_name=tz_name, prices=prices) if compute_antigravity_by_day else []

    return {
        "window_start": window_start_iso,
        "window_kind": window_kind,
        "current": current_account,
        "accounts": accounts_rows,
        "by_day": by_day,
        "unknown": {
            "tokens": unknown_tokens,
            "cost_usd": round(unknown_cost, 4),
        },
    }


_SIG_NUMBERS = operator.attrgetter("ts", "input", "output", "cache_read", "cache_write",
                                   "cache_write_1h", "thinking")
_SIG_MODEL = operator.attrgetter("model")
_SIG_BRANCH = operator.attrgetter("branch")


def build_export(config: Optional[Config] = None, dirs: Optional[Dict[str, List[str]]] = None,
                 prices: Optional[PriceBook] = None, home: Optional[str] = None,
                 now: Optional[datetime] = None, scan_result: Optional[ScanResult] = None,
                 cache=None, repo_cache=None, fs_root: Optional[str] = None) -> dict:
    if sys.platform == "darwin" or winsupport.agy_switch_enabled():
        if not (os.environ.get("KANJO_DATA_DIR") and not os.environ.get("KANJO_AGY_LOGIN_SYNC")):
            try:
                from .agy_login import sync
                sync()
            except Exception:
                pass
    config = config or Config()
    prices = prices or default_book()
    result = scan_result or scan(dirs, cache=cache)
    ledger_doc = result.ledger if result.ledger is not None else Ledger().summary()
    sessions = dedupe(result.sessions)
    units = build_units(sessions)

    if repo_cache is None and cache is not None:
        repo_cache = getattr(cache, "repo_cache", None)
    worktree_cache = getattr(cache, "worktree_cache", None) if cache is not None else None
    attr_cache = getattr(cache, "attr_cache", None) if cache is not None else None

    resolver = Resolver(aliases=config.aliases, home=home, fs_root=fs_root,
                        repo_cache=repo_cache, worktree_cache=worktree_cache)
    scratch = ScratchpadDecoder(fs_root=fs_root)
    for s in sessions:
        for path, remote in s.remote_hints.items():
            resolver.add_remote_hint(path, remote)
    prewarm_paths = set()
    norm_memo = {}
    dirname = os.path.dirname

    def search_file_like(p: str) -> bool:
        return bool(_FILE_LIKE.search(p)) and not (repo_cache is not None and repo_cache.is_root(resolver.clean(p)))
    for s in sessions:
        resolver.allow_shares(s.cwd_counts)
        resolver.allow_shares(s.remote_hints)
        prewarm_paths.update(s.cwd_counts)
        for call in s.tool_paths:
            for p in call:
                r = norm_memo.get(p)
                if r is None:
                    r = dirname(p) if search_file_like(p) else p
                    norm_memo[p] = r
                prewarm_paths.add(r)
    resolver.prewarm(prewarm_paths)
    resolver.infer_deleted_worktrees(sessions)

    projects: Dict[str, ProjectAgg] = defaultdict(ProjectAgg)
    buckets = {attr.UNATTRIBUTED: ProjectAgg(), attr.EXCLUDED: ProjectAgg()}
    totals = Agg()
    unique_sessions = 0
    curr_day = ""
    curr_day_start = -1.0
    curr_day_end = -1.0

    def get_day(ts: float) -> str:
        nonlocal curr_day, curr_day_start, curr_day_end
        if curr_day_start <= ts < curr_day_end:
            return curr_day
        dt = datetime.fromtimestamp(ts)
        curr_day = dt.date().isoformat()
        start_dt = dt.replace(hour=0, minute=0, second=0, microsecond=0)
        try:
            curr_day_start = start_dt.timestamp()
            curr_day_end = (start_dt + timedelta(days=1)).timestamp()
        except (OSError, OverflowError):
            # Windows local-time conversion rejects some dates near the Unix epoch.
            # The date from the original timestamp is already known, so skip caching it.
            curr_day_start = curr_day_end = -1.0
        return curr_day

    worktree_sig = hashlib.sha1(f"{sorted(resolver._worktrees.items())}".encode("utf-8")).hexdigest()
    config_sig = hashlib.sha1(f"model-days-v1:{config.dominant_threshold}:{sorted(config.aliases.items())}:{sorted(config.overrides.items())}:{sorted(config.exclude)}:{config.source}:{prices.sig}".encode("utf-8")).hexdigest()

    # A cached decision names project ids, so it also depends on which project
    # each of the session's paths resolves to now (a remote added or changed
    # turns a path id into a remote id). Taken right after prewarm, before any
    # decision runs, so it is the same whether or not decisions come from cache.
    identity_sigs: Dict[int, str] = {}
    if attr_cache is not None:
        for unit in units:
            top = unit.top
            seen_paths = set(top.cwd_counts)
            for call in top.tool_paths:
                for p in call:
                    r = norm_memo.get(p)
                    if r is None:
                        r = dirname(p) if search_file_like(p) else p
                    seen_paths.add(r)
            pairs = []
            for p in sorted(seen_paths):
                # Not just looked up: folding a deleted worktree empties the resolver's caches.
                proj = resolver.resolve(p)
                if proj is not None:
                    pairs.append(p + "\0" + proj.id)
            identity_sigs[id(top)] = "%s:%s" % (
                worktree_sig, hashlib.sha1("\n".join(pairs).encode("utf-8")).hexdigest())

    def _unit_sig(unit) -> str:
        # Everything the cached aggregate and detail are built from: message
        # tokens can be rewritten in place (OpenCode) and titles change later.
        # hash() of ints and floats does not depend on PYTHONHASHSEED; strings go
        # through sha1.
        s_list = [unit.top] + unit.subs
        top = unit.top
        parts = [repr((top.title, top.cwd, top.branch, top.origin_ts))]
        for s in s_list:
            msgs = s.messages
            parts.append("%d\0%s\0%s" % (hash(tuple(map(_SIG_NUMBERS, msgs))),
                                          "\0".join(map(str, map(_SIG_MODEL, msgs))),
                                          "\0".join(map(str, map(_SIG_BRANCH, msgs)))))
        return ";".join("%s:%d:%s:%s" % (s.id, len(s.messages), s.started, s.ended) for s in s_list) + \
            ";" + hashlib.sha1("\n".join(parts).encode("utf-8")).hexdigest()

    for unit in units:
        unit_wt_sig = identity_sigs.get(id(unit.top), worktree_sig)
        dec_data = attr_cache.get(unit.top, unit_wt_sig, config_sig) if attr_cache is not None else None
        if dec_data is not None:
            decision = attr.Decision(kind=dec_data["kind"],
                                     shares=[tuple(x) for x in dec_data["shares"]],
                                     scores=dec_data.get("scores", {}))
            cached_paths = dec_data.get("paths")
            if cached_paths:
                for pid, paths in cached_paths.items():
                    proj = resolver.project(pid)
                    if proj is not None:
                        for p in paths:
                            proj.add_path(p)
        else:
            resolver._hint_paths_added = []
            decision = attr.decide(unit.top, resolver, scratch, config)
            added_paths = {}
            if resolver._hint_paths_added:
                for pid, p in resolver._hint_paths_added:
                    added_paths.setdefault(pid, []).append(p)
            resolver._hint_paths_added = None
            if attr_cache is not None:
                dec_data = {
                    "kind": decision.kind,
                    "shares": decision.shares,
                    "scores": decision.scores,
                    "paths": added_paths,
                }
                attr_cache.put(unit.top, dec_data, unit_wt_sig, config_sig)
        unique_sessions += 1
        agent = unit.top.agent
        msgs = unit.messages
        unit_cost = 0.0
        unit_credits = sum(m.credits for m in msgs)
        unit_tokens = {k: 0 for k in TOKEN_FIELDS}
        model_cost: Dict[str, float] = defaultdict(float)
        if msgs:
            if not unit.subs:
                unit_started = msgs[0].ts
                unit_ended = msgs[-1].ts
            else:
                unit_started = min(m.ts for m in msgs)
                unit_ended = max(m.ts for m in msgs)
        else:
            unit_started = None
            unit_ended = None
        # Grok print-mode sessions record one priced turn at the very end, so the
        # first message time is the end time. Its summary.json created_at (origin_ts)
        # is when the session really began.
        if (agent in _START_FROM_ORIGIN and unit_started is not None
                and unit.top.origin_ts is not None and unit.top.origin_ts < unit_started):
            unit_started = unit.top.origin_ts

        if len(decision.shares) == 1:
            target, share = decision.shares[0]
            if target in buckets:
                agg = buckets[target]
                kind = "none" if target == attr.UNATTRIBUTED else "excluded"
                is_bucket = True
            else:
                agg = projects[target]
                kind = decision.kind
                is_bucket = False

            u_sig = _unit_sig(unit)
            u_data = dec_data.get("unit_agg") if dec_data is not None else None
            if u_data is not None and dec_data.get("unit_sig") == u_sig:
                u_cost = u_data["cost"]
                u_tok = u_data["tokens"]
                u_credits = u_data.get("credits", 0.0)
                totals.cost += u_cost
                totals.credits += u_credits
                for k in TOKEN_FIELDS:
                    totals.tokens[k] += u_tok[k]
                for day in u_data["days"]:
                    totals.add_day(day)

                agg.cost += u_cost
                agg.credits += u_credits
                agg.sessions += 1
                for k in TOKEN_FIELDS:
                    agg.tokens[k] += u_tok[k]
                for day in u_data["days"]:
                    agg.add_day(day)

                if not is_bucket:
                    a = agg.by_agent[agent]
                    a.cost += u_cost
                    a.credits += u_credits
                    a.sessions += 1
                    for k in TOKEN_FIELDS:
                        a.tokens[k] += u_tok[k]

                    if u_data.get("any_branch"):
                        agg.any_branch = True

                    for bname, b_cost in u_data.get("branches", ()):
                        curr_ba = agg.by_branch[bname]
                        curr_ba.cost += b_cost
                        curr_ba.sessions += 1

                    for item in u_data.get("models", ()):
                        model = item[0]
                        m_cost = item[1]
                        m_tok = item[2]
                        m_est = item[3]
                        m_costs = item[4] if len(item) > 4 else None
                        m_credits = item[5] if len(item) > 5 else 0.0
                        mk = (model, agent)
                        curr_ma = agg.by_model[mk]
                        if m_costs:
                            for c in m_costs:
                                curr_ma.cost += c
                        else:
                            curr_ma.cost += m_cost
                        curr_ma.credits += m_credits
                        curr_ma_tok = curr_ma.tokens
                        for k in TOKEN_FIELDS:
                            curr_ma_tok[k] += m_tok[k]
                        if m_est:
                            agg.model_estimated[mk] = True

                    for item in u_data.get("by_day", ()):
                        day, d_cost, d_tok = item[0], item[1], item[2]
                        d_credits = item[3] if len(item) > 3 else 0.0
                        curr_da = agg.by_day[day]
                        curr_da.cost += d_cost
                        curr_da.credits += d_credits
                        curr_da_tok = curr_da.tokens
                        for k in TOKEN_FIELDS:
                            curr_da_tok[k] += d_tok[k]
                        agg.by_day_agent[day][agent] += d_cost
                        agg.by_day_agent_tokens[day][agent] += (d_tok["input"] + d_tok["output"] + d_tok["cache_read"] + d_tok["cache_write"])

                detail = dict(u_data["detail"])
                detail["attribution"] = kind
                agg.details.append(detail)
                for item in u_data["model_days"]:
                    day, model, cost, tokens, estimated = item[:5]
                    agg.add_model_day(day, model, agent, cost, tokens,
                                      credits=item[5] if len(item) > 5 else 0.0)
                    if estimated:
                        agg.model_estimated[model, agent] = True
                continue

            branches_seen = set()
            cached_models = defaultdict(lambda: [0.0, {k: 0 for k in TOKEN_FIELDS}, False, [], 0.0])
            cached_days = defaultdict(lambda: [0.0, {k: 0 for k in TOKEN_FIELDS}, 0.0])
            model_days = defaultdict(Agg)
            cached_branches = defaultdict(float)
            any_branch = False
            u_inp = u_outp = u_cr = u_cw = u_th = 0
            da_inp = da_outp = da_cr = da_cw = da_th = 0
            ma_inp = ma_outp = ma_cr = ma_cw = ma_th = 0
            p_in = p_out = p_cr = p_cw = p_w1 = tier = est = None

            prev_day = object()
            curr_da = None
            curr_da_tokens = None
            curr_agent_cost = None
            curr_agent_tokens = None

            prev_model = object()
            curr_ma = None
            curr_ma_tokens = None

            prev_branch = object()
            curr_ba = None

            for m in msgs:
                ts = m.ts
                model = m.model
                if model != prev_model:
                    if curr_ma_tokens is not None and not is_bucket:
                        curr_ma_tokens["input"] += ma_inp
                        curr_ma_tokens["output"] += ma_outp
                        curr_ma_tokens["cache_read"] += ma_cr
                        curr_ma_tokens["cache_write"] += ma_cw
                        curr_ma_tokens["thinking"] += ma_th
                        ma_inp = ma_outp = ma_cr = ma_cw = ma_th = 0
                    prev_model = model
                    p_in, p_out, p_cr, p_cw, p_w1, tier, est = prices.get_params(model, agent)
                    if not is_bucket and model != "<synthetic>":
                        mk = (model, agent)
                        curr_ma = agg.by_model[mk]
                        curr_ma_tokens = curr_ma.tokens
                        if est:
                            agg.model_estimated[mk] = True

                inp = m.input
                outp = m.output
                cr = m.cache_read
                cw = m.cache_write
                th = m.thinking
                cw1 = m.cache_write_1h

                if p_in is None:
                    cost = 0.0
                elif cw1:
                    w1 = min(max(cw1, 0), cw)
                    cost = (inp * p_in + outp * p_out + cr * p_cr + (cw - w1) * p_cw + w1 * p_w1) / 1e6
                else:
                    cost = (inp * p_in + outp * p_out + cr * p_cr + cw * p_cw) / 1e6
                if tier:
                    cost = apply_long_prompt_tier(cost, tier, inp + cr + cw, outp * p_out / 1e6)

                day = get_day(ts)
                if day != prev_day:
                    if curr_da_tokens is not None and not is_bucket:
                        curr_da_tokens["input"] += da_inp
                        curr_da_tokens["output"] += da_outp
                        curr_da_tokens["cache_read"] += da_cr
                        curr_da_tokens["cache_write"] += da_cw
                        curr_da_tokens["thinking"] += da_th
                        curr_agent_tokens[agent] += (da_inp + da_outp + da_cr + da_cw)
                        da_inp = da_outp = da_cr = da_cw = da_th = 0
                    prev_day = day
                    totals.add_day(day)
                    agg.add_day(day)
                    if not is_bucket:
                        curr_da = agg.by_day[day]
                        curr_da_tokens = curr_da.tokens
                        curr_agent_cost = agg.by_day_agent[day]
                        curr_agent_tokens = agg.by_day_agent_tokens[day]

                unit_cost += cost
                u_inp += inp
                u_outp += outp
                u_cr += cr
                u_cw += cw
                u_th += th

                cd = cached_days[day]
                cd[0] += cost
                cd[1]["input"] += inp
                cd[1]["output"] += outp
                cd[1]["cache_read"] += cr
                cd[1]["cache_write"] += cw
                cd[1]["thinking"] += th
                cd[2] += m.credits

                if model != "<synthetic>":
                    model_cost[model] += cost
                    cm = cached_models[model]
                    cm[0] += cost
                    cm[1]["input"] += inp
                    cm[1]["output"] += outp
                    cm[1]["cache_read"] += cr
                    cm[1]["cache_write"] += cw
                    cm[1]["thinking"] += th
                    cm[3].append(cost)
                    cm[4] += m.credits
                    if est:
                        cm[2] = True
                    model_day = model_days[day, model]
                    model_day.cost += cost
                    model_day.credits += m.credits
                    model_day.tokens["input"] += inp
                    model_day.tokens["output"] += outp
                    model_day.tokens["cache_read"] += cr
                    model_day.tokens["cache_write"] += cw
                    model_day.tokens["thinking"] += th
                    if not is_bucket:
                        curr_ma.cost += cost
                        curr_ma.credits += m.credits
                        ma_inp += inp
                        ma_outp += outp
                        ma_cr += cr
                        ma_cw += cw
                        ma_th += th

                branch = m.branch
                if branch:
                    any_branch = True
                bname = branch or "(unknown)"
                cached_branches[bname] += cost

                if not is_bucket:
                    curr_da.cost += cost
                    curr_da.credits += m.credits
                    curr_agent_cost[agent] += cost
                    da_inp += inp
                    da_outp += outp
                    da_cr += cr
                    da_cw += cw
                    da_th += th

                    if branch:
                        agg.any_branch = True
                    if branch != prev_branch:
                        prev_branch = branch
                        curr_ba = agg.by_branch[bname]
                        if bname not in branches_seen:
                            branches_seen.add(bname)
                            curr_ba.sessions += 1
                    curr_ba.cost += cost

            if not is_bucket:
                if curr_da_tokens is not None:
                    curr_da_tokens["input"] += da_inp
                    curr_da_tokens["output"] += da_outp
                    curr_da_tokens["cache_read"] += da_cr
                    curr_da_tokens["cache_write"] += da_cw
                    curr_da_tokens["thinking"] += da_th
                    curr_agent_tokens[agent] += (da_inp + da_outp + da_cr + da_cw)
                if curr_ma_tokens is not None:
                    curr_ma_tokens["input"] += ma_inp
                    curr_ma_tokens["output"] += ma_outp
                    curr_ma_tokens["cache_read"] += ma_cr
                    curr_ma_tokens["cache_write"] += ma_cw
                    curr_ma_tokens["thinking"] += ma_th

            unit_tokens["input"] = u_inp
            unit_tokens["output"] = u_outp
            unit_tokens["cache_read"] = u_cr
            unit_tokens["cache_write"] = u_cw
            unit_tokens["thinking"] = u_th

            totals.cost += unit_cost
            totals.credits += unit_credits
            totals.tokens["input"] += u_inp
            totals.tokens["output"] += u_outp
            totals.tokens["cache_read"] += u_cr
            totals.tokens["cache_write"] += u_cw
            totals.tokens["thinking"] += u_th

            agg.cost += unit_cost
            agg.credits += unit_credits
            agg.sessions += 1
            agg.tokens["input"] += u_inp
            agg.tokens["output"] += u_outp
            agg.tokens["cache_read"] += u_cr
            agg.tokens["cache_write"] += u_cw
            agg.tokens["thinking"] += u_th
            if not is_bucket:
                a = agg.by_agent[agent]
                a.cost += unit_cost
                a.credits += unit_credits
                a.sessions += 1
                a.tokens["input"] += u_inp
                a.tokens["output"] += u_outp
                a.tokens["cache_read"] += u_cr
                a.tokens["cache_write"] += u_cw
                a.tokens["thinking"] += u_th

            models = [name for name, _ in sorted(model_cost.items(), key=lambda kv: -kv[1])]
            subagent_count = sum(1 for s in unit.subs if s.messages)
            detail = {
                "id": unit.top.id,
                "agent": agent,
                "label": session_label(agent, unit.top.source),
                "started": iso_utc(unit_started if unit_started is not None else unit.started),
                "ended": iso_utc(unit_ended if unit_ended is not None else unit.ended),
                "cwd": unit.top.cwd,
                "branch": unit.top.branch,
                "models": models,
                "cost": round(unit_cost, 4),
                "credits": round(unit_credits, 4),
                "tokens": _tokens(unit_tokens),
                "share": 1.0,
                "attribution": kind,
                "subagents": subagent_count,
                "title": unit.top.title,
            }
            agg.details.append(detail)
            for (day, model), row in model_days.items():
                agg.add_model_day(day, model, agent, row.cost, row.tokens, credits=row.credits)
                if cached_models[model][2]:
                    agg.model_estimated[model, agent] = True
            if attr_cache is not None and dec_data is not None:
                new_u_data = {
                    "cost": unit_cost,
                    "credits": unit_credits,
                    "tokens": dict(unit_tokens),
                    "days": list(cached_days.keys()),
                    "by_day": [(day, cached_days[day][0], cached_days[day][1], cached_days[day][2]) for day in cached_days],
                    "models": [(m, cached_models[m][0], cached_models[m][1], cached_models[m][2], cached_models[m][3], cached_models[m][4]) for m in cached_models],
                    "model_days": [(day, model, row.cost, row.tokens, cached_models[model][2], row.credits)
                                   for (day, model), row in model_days.items()],
                    "branches": list(cached_branches.items()),
                    "any_branch": any_branch,
                    "detail": detail,
                }
                dec_data["unit_sig"] = u_sig
                dec_data["unit_agg"] = new_u_data
                attr_cache.put(unit.top, dec_data, unit_wt_sig, config_sig)
        else:
            priced = []
            for m in msgs:
                ts = m.ts
                cost, estimated = prices.cost(m.model, agent, m.input, m.output, m.cache_read,
                                              m.cache_write, m.cache_write_1h)
                day = get_day(ts)
                priced.append((m, cost, estimated, day))
                unit_cost += cost
                unit_tokens["input"] += m.input
                unit_tokens["output"] += m.output
                unit_tokens["cache_read"] += m.cache_read
                unit_tokens["cache_write"] += m.cache_write
                unit_tokens["thinking"] += m.thinking
                if m.model != "<synthetic>":
                    model_cost[m.model] += cost
                totals.add_day(day)
            totals.cost += unit_cost
            totals.credits += unit_credits
            for k in TOKEN_FIELDS:
                totals.tokens[k] += unit_tokens[k]

            shares = [share for _, share in decision.shares]
            split_tokens = {k: _apportion(unit_tokens[k], shares) for k in TOKEN_FIELDS}
            models = [name for name, _ in sorted(model_cost.items(), key=lambda kv: -kv[1])]
            subagent_count = sum(1 for s in unit.subs if s.messages)

            for idx, (target, share) in enumerate(decision.shares):
                if target in buckets:
                    agg = buckets[target]
                    kind = "none" if target == attr.UNATTRIBUTED else "excluded"
                else:
                    agg = projects[target]
                    kind = decision.kind
                s_tokens = {k: split_tokens[k][idx] for k in TOKEN_FIELDS}
                s_cost = unit_cost * share
                s_credits = unit_credits * share
                agg.cost += s_cost
                agg.credits += s_credits
                agg.sessions += 1
                for k in TOKEN_FIELDS:
                    agg.tokens[k] += s_tokens[k]
                if target not in buckets:
                    a = agg.by_agent[agent]
                    a.cost += s_cost
                    a.credits += s_credits
                    a.sessions += 1
                    for k in TOKEN_FIELDS:
                        a.tokens[k] += s_tokens[k]
                branches_seen = set()
                for m, cost, estimated, day in priced:
                    agg.add_day(day)
                    if m.model != "<synthetic>":
                        agg.add_model_day(day, m.model, agent, cost,
                                          {field: getattr(m, field) for field in TOKEN_FIELDS}, share,
                                          credits=m.credits)
                        if estimated:
                            agg.model_estimated[m.model, agent] = True
                    if target in buckets:
                        continue
                    if m.model != "<synthetic>":
                        mk = (m.model, agent)
                        ma = agg.by_model[mk]
                        ma.cost += cost * share
                        ma.credits += m.credits * share
                        ma.tokens["input"] += m.input * share
                        ma.tokens["output"] += m.output * share
                        ma.tokens["cache_read"] += m.cache_read * share
                        ma.tokens["cache_write"] += m.cache_write * share
                        ma.tokens["thinking"] += m.thinking * share
                        agg.model_estimated[mk] = agg.model_estimated.get(mk, False) or estimated
                    da = agg.by_day[day]
                    da.cost += cost * share
                    da.credits += m.credits * share
                    agg.by_day_agent[day][agent] += cost * share
                    agg.by_day_agent_tokens[day][agent] += (m.input + m.output + m.cache_read + m.cache_write) * share
                    da.tokens["input"] += m.input * share
                    da.tokens["output"] += m.output * share
                    da.tokens["cache_read"] += m.cache_read * share
                    da.tokens["cache_write"] += m.cache_write * share
                    da.tokens["thinking"] += m.thinking * share
                    if m.branch:
                        agg.any_branch = True
                    branch = m.branch or "(unknown)"
                    ba = agg.by_branch[branch]
                    ba.cost += cost * share
                    if branch not in branches_seen:
                        branches_seen.add(branch)
                        ba.sessions += 1
                agg.details.append({
                    "id": unit.top.id,
                    "agent": agent,
                    "label": session_label(agent, unit.top.source),
                    "started": iso_utc(unit_started if unit_started is not None else unit.started),
                    "ended": iso_utc(unit_ended if unit_ended is not None else unit.ended),
                    "cwd": unit.top.cwd,
                    "branch": unit.top.branch,
                    "models": models,
                    "cost": round(s_cost, 4),
                    "credits": round(s_credits, 4),
                    "tokens": _tokens(s_tokens),
                    "share": 1.0 if target in buckets else round(share, 6),
                    "attribution": kind,
                    "subagents": subagent_count,
                    "title": unit.top.title,
                })

    project_list = []
    for pid, agg in projects.items():
        project = resolver.project(pid) or resolver.ensure_project(pid)
        doc = {
            "id": project.id,
            "name": project.name,
            "remote": project.remote,
            "paths": sorted(project.paths),
            "path_missing": project.path_missing,
        }
        doc.update(agg.to_json())
        doc["by_agent"] = sorted(
            ({"agent": a, "label": AGENT_LABELS.get(a, a), "cost": round(v.cost, 4),
              "credits": round(v.credits, 4),
              "tokens": _tokens(v.tokens), "sessions": v.sessions} for a, v in agg.by_agent.items()),
            key=lambda d: (-d["cost"], d["agent"]))
        doc["by_model"] = sorted(
            ({"model": model, "agent": agent, "cost": round(v.cost, 4), "credits": round(v.credits, 4),
              "tokens": _tokens(v.tokens),
              "estimated": bool(agg.model_estimated.get((model, agent)))}
             for (model, agent), v in agg.by_model.items()),
            key=lambda d: (-d["cost"], d["model"], d["agent"]))
        doc["by_model_by_day"] = agg.model_days_json()
        doc["by_day"] = []
        for day, v in sorted(agg.by_day.items()):
            day_tokens = _tokens(v.tokens)["total"]
            doc["by_day"].append({
                "day": day, "cost": round(v.cost, 4), "credits": round(v.credits, 4), "tokens": day_tokens,
                "by_agent": {a: round(c, 4) for a, c in sorted(agg.by_day_agent[day].items())},
                "by_agent_tokens": _apportion_by_weight(day_tokens, agg.by_day_agent_tokens[day]),
            })
        doc["by_branch"] = sorted(
            ({"branch": b, "cost": round(v.cost, 4), "sessions": v.sessions} for b, v in agg.by_branch.items()),
            key=lambda d: (-d["cost"], d["branch"])) if agg.any_branch else []
        doc["sessions_detail"] = sorted(agg.details, key=lambda d: d["started"] or "", reverse=True)
        project_list.append(doc)
    project_list.sort(key=lambda d: (-d["cost"], d["name"].lower(), d["id"]))

    def bucket_json(agg: ProjectAgg) -> dict:
        doc = agg.to_json()
        doc["by_model_by_day"] = agg.model_days_json()
        doc["sessions_detail"] = sorted(agg.details, key=lambda d: d["started"] or "", reverse=True)
        return doc

    totals.sessions = sum(p["sessions"] for p in project_list) + sum(b.sessions for b in buckets.values())
    totals_json = totals.to_json()
    totals_json["unique_sessions"] = unique_sessions  # each session once, incl. buckets, excl. parse_failed

    if repo_cache is not None:
        repo_cache.save()

    now = now or datetime.now(timezone.utc)
    tz_name = local_timezone_name()
    doc = {
        "schema_version": SCHEMA_VERSION,
        "generated_at": now.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "generated_by": "kanjo " + __version__,
        "timezone": tz_name,
        "currency": "USD",
        "cost_note": COST_NOTE,
        "config": {
            "dominant_threshold": config.dominant_threshold,
            "no_network": getattr(config, "no_network", False),
            "family": {
                "since": config.family_since,
                "agents": normalize_family_agents(config.family_agents),
            },
            **({"wsl": {"enabled": config.wsl_enabled}} if wsl.installed() else {}),
        },
        "quota_windows": quota.quota_windows(config.quota_windows, now.timestamp(),
                                             timezone_name=tz_name,
                                             no_network=getattr(config, "no_network", False)),
        "subscriptions": load_subscriptions(config.subscriptions, now=now,
                                            timezone_name=tz_name,
                                            antigravity_accounts=config.antigravity_accounts),
        "totals": totals_json,
        "projects": project_list,
        "buckets": {
            "unattributed": bucket_json(buckets[attr.UNATTRIBUTED]),
            "excluded": bucket_json(buckets[attr.EXCLUDED]),
            "parse_failed": {"sessions": len(result.failed_files), "files": sorted(result.failed_files)},
        },
        "ledger": ledger_doc,
    }
    agy_accs = _build_antigravity_accounts(
        sessions=sessions,
        quota_windows=doc["quota_windows"],
        subscriptions=doc["subscriptions"],
        prices=prices,
        now=now,
        antigravity_accounts_cfg=config.antigravity_accounts,
        tz_name=tz_name,
    )
    if agy_accs is not None:
        doc["antigravity_accounts"] = agy_accs
    try:
        provider_balances = balances.fetch_all_balances(
            now=now.timestamp(),
            no_network=getattr(config, "no_network", False),
        )
        cleaned_balances = balances.private_provider_balances(provider_balances)
        if cleaned_balances:
            doc["provider_balances"] = cleaned_balances
    except Exception:
        pass
    perf_acc: Dict[Tuple[str, str, str], dict] = {}
    for s in sessions:
        s_agent = s.agent
        for m in s.messages:
            if m.gen_s is None or m.model == "<synthetic>":
                continue
            out_tokens = max(m.output - m.thinking, 0) if s_agent == "antigravity" else m.output
            perf_mod.add_sample(
                perf_acc,
                (get_day(m.ts), s_agent, m.model or "unknown"),
                out_tokens,
                m.gen_s,
                m.ttft_s,
            )
    if perf_acc:
        doc["perf_by_day"] = [
            {
                "day": day,
                "agent": p_agent,
                "model": p_model,
                "o": stats["o"],
                "g": stats["g"],
                "n": stats["n"],
                "th": {b: stats["th"][b] for b in sorted(stats["th"], key=int)},
            }
            for (day, p_agent, p_model), stats in sorted(perf_acc.items())
        ]
    if cache is not None:
        cache.save()
    return doc


MOBILE_TOP_LEVEL_KEYS = ("schema_version", "generated_at", "generated_by", "timezone", "currency",
                         "cost_note", "quota_windows", "subscriptions", "totals")
MOBILE_PROJECT_KEYS = ("id", "name", "cost", "credits", "tokens", "sessions", "first_active", "last_active",
                       "by_agent", "by_model", "by_day", "sessions_detail")
MOBILE_BUCKET_KEYS = ("cost", "credits", "tokens", "sessions", "first_active", "last_active", "sessions_detail")


def private_quota_windows(windows: dict, family: bool = False) -> dict:
    """Keep only documented quota fields in off-machine reports."""
    keys = {"weekly_resets_at", "weekly_window_hours", "weekly_used_percent",
            "weekly_used", "weekly_limit", "weekly_unit",
            "five_hour_resets_at", "five_hour_window_hours", "five_hour_used_percent", "source"}
    extra_keys = {"id", "title", "label", "used_percent", "resets_at", "window_hours",
                  "used", "limit", "unit"}
    result = {}
    for agent, entry in windows.items():
        if not quota.has_weekly_reset(entry):
            continue  # CONTRACT.md §2: never ship an entry without weekly_resets_at
        clean = {k: v for k, v in entry.items() if k in keys}
        if isinstance(entry.get("extra_windows"), list):
            clean["extra_windows"] = [
                {("label" if family and k == "title" else k): v
                 for k, v in extra.items() if k in extra_keys}
                for extra in entry["extra_windows"] if isinstance(extra, dict)
            ]
        result[agent] = clean
    return result


def _collect_mobile_models(doc: dict) -> Set[str]:
    raw_names: Set[str] = set()

    def collect_agg(agg: dict, with_by_model: bool = False) -> None:
        if not isinstance(agg, dict):
            return
        if with_by_model:
            for row in agg.get("by_model") or ():
                if isinstance(row, dict) and isinstance(row.get("model"), str):
                    raw_names.add(row["model"])
        for row in agg.get("by_model_by_day") or ():
            if isinstance(row, dict) and isinstance(row.get("model"), str):
                raw_names.add(row["model"])
        for session in agg.get("sessions_detail") or ():
            if isinstance(session, dict):
                for m in session.get("models") or ():
                    if isinstance(m, str):
                        raw_names.add(m)

    for project in doc.get("projects") or ():
        collect_agg(project, with_by_model=True)
    buckets = doc.get("buckets") or {}
    for name in ("unattributed", "excluded"):
        collect_agg(buckets.get(name))
    for row in doc.get("perf_by_day") or ():
        if isinstance(row, dict) and isinstance(row.get("model"), str):
            raw_names.add(row["model"])
    return raw_names


def _mobile_model_map(doc: dict) -> Dict[str, str]:
    """Build a deterministic path->stem map for one mobile document.

    Non-path names stay byte-for-byte unchanged and reserve their spellings
    first; colliding path-derived names receive ``" (2)"``, ``" (3)"``, ...
    """
    used: Set[str] = set()
    paths: List[str] = []
    for raw in sorted(_collect_mobile_models(doc)):
        if _MODEL_FILE_RE.search(raw.strip()):
            paths.append(raw)
        else:
            used.add(raw)
    if not paths:
        return {}
    mapping: Dict[str, str] = {}
    for raw in paths:
        base = _model_file_name(raw) or "model"
        candidate = base
        n = 2
        while candidate in used:
            candidate = "%s (%d)" % (base, n)
            n += 1
        mapping[raw] = candidate
        used.add(candidate)
    return mapping


def _map_model_rows(rows: list, model_map: Dict[str, str]) -> list:
    if not model_map:
        return rows
    out = []
    for row in rows:
        if isinstance(row, dict) and isinstance(row.get("model"), str):
            mapped = model_map.get(row["model"], row["model"])
            if mapped != row["model"]:
                row = dict(row, model=mapped)
        out.append(row)
    return out


def mobile_session(session: dict, model_map: Optional[Dict[str, str]] = None) -> dict:
    """A session without anything that can identify a repo or a conversation."""
    models = list(session.get("models") or [])
    if model_map:
        models = [model_map.get(m, m) if isinstance(m, str) else m for m in models]
    return {
        "agent": session["agent"],
        "started": session["started"],
        "ended": session["ended"],
        "cost": session["cost"],
        "credits": session.get("credits", 0.0),
        "tokens": {"total": session["tokens"]["total"]},
        "models": models,
    }


def mobile_sessions(agg: dict, model_map: Optional[Dict[str, str]] = None) -> list:
    return [mobile_session(s, model_map=model_map) for s in agg.get("sessions_detail", [])]


def mobile_model_days(aggregate: dict, trimmed: dict, model_map: Optional[Dict[str, str]] = None) -> None:
    if "by_model_by_day" not in aggregate:
        return
    keys = ("day", "agent", "model", "cost", "credits", "tokens", "estimated")
    rows = []
    for row in aggregate["by_model_by_day"]:
        item = {key: row[key] for key in keys if key in row}
        if model_map and isinstance(item.get("model"), str):
            item["model"] = model_map.get(item["model"], item["model"])
        rows.append(item)
    trimmed["by_model_by_day"] = rows


def mobile_document(doc: dict, hide_project_names: bool = False) -> dict:
    """Trim a full export document down to the CONTRACT.md section 11 phone snapshot."""
    model_map = _mobile_model_map(doc)
    projects = []
    for index, project in enumerate(doc["projects"], 1):
        # credits 是后加的字段：复用旧版 export-last.json 时补 0。
        trimmed = {key: project[key] for key in MOBILE_PROJECT_KEYS if key in project}
        if model_map and "by_model" in trimmed:
            trimmed["by_model"] = _map_model_rows(trimmed["by_model"], model_map)
        trimmed["credits"] = project.get("credits", 0.0)
        trimmed["sessions_detail"] = mobile_sessions(project, model_map=model_map)
        mobile_model_days(project, trimmed, model_map=model_map)
        trimmed["id"] = "project-%d" % index
        if hide_project_names:
            trimmed["name"] = "Project %d" % index
        projects.append(trimmed)

    buckets = doc["buckets"]
    mobile_buckets = {
        "unattributed": {key: buckets["unattributed"][key] for key in MOBILE_BUCKET_KEYS if key in buckets["unattributed"]},
        "excluded": {key: buckets["excluded"][key] for key in MOBILE_BUCKET_KEYS if key in buckets["excluded"]},
        "parse_failed": {"sessions": buckets["parse_failed"]["sessions"]},
    }
    for name in ("unattributed", "excluded"):
        mobile_buckets[name]["credits"] = buckets[name].get("credits", 0.0)
        mobile_buckets[name]["sessions_detail"] = mobile_sessions(buckets[name], model_map=model_map)
        mobile_model_days(buckets[name], mobile_buckets[name], model_map=model_map)

    mobile = {key: doc[key] for key in MOBILE_TOP_LEVEL_KEYS}
    mobile["quota_windows"] = private_quota_windows(mobile["quota_windows"])
    if "subscriptions" in mobile and isinstance(mobile["subscriptions"], dict):
        clean_subs = {}
        for agent, sub in mobile["subscriptions"].items():
            if isinstance(sub, dict):
                clean_subs[agent] = {k: v for k, v in sub.items() if k != "account"}
            else:
                clean_subs[agent] = sub
        mobile["subscriptions"] = clean_subs
    mobile["projects"] = projects
    mobile["buckets"] = mobile_buckets
    # perf_by_day 只有 day / agent / model / 计数，不含路径或账号；iPhone 的 Agents 详情靠它显示速度与 TTFT。
    if "perf_by_day" in doc:
        mobile["perf_by_day"] = _map_model_rows(doc["perf_by_day"], model_map)
    if doc.get("provider_balances"):
        cleaned_balances = balances.private_provider_balances(doc["provider_balances"])
        if cleaned_balances:
            mobile["provider_balances"] = cleaned_balances
    mobile["mobile"] = {"trimmed": True, "hidden_project_names": bool(hide_project_names)}
    return mobile


def check_invariants(doc: dict, tolerance: float = 0.01) -> List[str]:
    """Problems with the CONTRACT.md reconciliation invariant (empty = fine)."""
    problems = []
    parts = list(doc["projects"]) + [doc["buckets"]["unattributed"], doc["buckets"]["excluded"]]
    cost = sum(p["cost"] for p in parts)
    if abs(doc["totals"]["cost"] - cost) > tolerance:
        problems.append("cost: totals %.4f != parts %.4f" % (doc["totals"]["cost"], cost))
    credits = sum(p.get("credits", 0.0) for p in parts)
    if abs(doc["totals"].get("credits", 0.0) - credits) > tolerance:
        problems.append("credits: totals %.4f != parts %.4f" % (doc["totals"].get("credits", 0.0), credits))
    for k in ("input", "output", "cache_read", "cache_write", "thinking", "total"):
        s = sum(p["tokens"][k] for p in parts)
        if doc["totals"]["tokens"][k] != s:
            problems.append("tokens.%s: totals %d != parts %d" % (k, doc["totals"]["tokens"][k], s))
    sessions = sum(p["sessions"] for p in parts)
    if doc["totals"]["sessions"] != sessions:
        problems.append("sessions: totals %d != parts %d" % (doc["totals"]["sessions"], sessions))
    for p in doc["projects"]:
        for d in p["by_day"]:
            parts_cost = sum((d.get("by_agent") or {}).values())
            if "by_agent" not in d or abs(parts_cost - d["cost"]) > tolerance:
                problems.append("%s by_day %s: by_agent sum %.4f != cost %.4f"
                                % (p["id"], d["day"], parts_cost, d["cost"]))
            parts_tokens = sum((d.get("by_agent_tokens") or {}).values())
            if "by_agent_tokens" not in d or parts_tokens != d["tokens"]:
                problems.append("%s by_day %s: by_agent_tokens sum %d != tokens %d"
                                % (p["id"], d["day"], parts_tokens, d["tokens"]))
    costs = [p["cost"] for p in doc["projects"]]
    if costs != sorted(costs, reverse=True):
        problems.append("projects are not sorted by cost descending")
    return problems


def source_fingerprint(dirs: Optional[Dict[str, List[str]]] = None,
                       config: Optional[Config] = None) -> str:
    """Stat fingerprint of all source log files/dbs + config files."""
    items = [("__export_layout__", "model-days-v3", 0)]
    # Day buckets and report.timezone follow the system zone: a new zone needs a new export.
    items.append(("__timezone__", local_timezone_name(), 0))
    if dirs is None or "antigravity" in dirs:
        # The record decides app accounts: note the current login first, then
        # fingerprint the file so a new line invalidates cached exports.
        _record_app_login()
        try:
            from .antigravity_accounts import app_logins_path
            rec = app_logins_path()
            st_rec = os.stat(rec)
            items.append((rec, st_rec.st_size, st_rec.st_mtime_ns))
        except OSError:
            items.append(("__agy_app_logins__", None, None))
        except Exception:
            pass
    backing_files = defaultdict(list)
    for agent, module in SOURCES.items():
        roots = dirs.get(agent, []) if dirs is not None else module.roots() + wsl.roots(agent)
        found = _discover(module, roots)
        if found is None:
            items.append(("__discover_failed__", agent, None))
            continue
        for path, parent in found:
            path = winsupport.openable_path(path)
            backing_files[source_path(path)].append((agent, path, valid_text(parent)))
    for path, sessions in backing_files.items():
        items.append((path, _signature(path), sorted(sessions, key=lambda s: (s[0], s[1], s[2] or ""))))

    if wsl.installed():
        items.append(("wsl", wsl.installed(), wsl.enabled()))
    cfg = config or Config()
    config_paths = []
    if cfg.source:
        config_paths.append(cfg.source)
    config_paths.extend(default_config_paths())
    if cfg.source:
        config_paths.append(os.path.join(os.path.dirname(cfg.source), "overrides.json"))

    claude_cfg = os.environ.get("KANJO_CLAUDE_CONFIG")
    if claude_cfg:
        config_paths.append(os.path.expanduser(claude_cfg))
    elif not os.environ.get("KANJO_DATA_DIR"):
        config_paths.append(os.path.expanduser("~/.claude.json"))

    pricing_ov = os.path.join(os.path.dirname(os.path.dirname(__file__)), "pricing_overrides.json")
    config_paths.append(pricing_ov)
    config_paths.append(live_pricing_path())
    config_paths.append(user_overrides_path())
    try:
        from .quota_fetch import antigravity_account_quota_path, quota_cache_path
        config_paths.append(antigravity_account_quota_path())
        # Kanjo's own quota cache is the fallback for quota windows and the source of
        # cached Codex/Grok/Antigravity plans: a refresh must invalidate the export cache.
        config_paths.append(quota_cache_path())
    except Exception:
        pass
    try:
        from .balances import balance_cache_path
        config_paths.append(balance_cache_path())
    except Exception:
        pass
    try:
        # A new plan-usage sample from Claude Desktop must show up at once.
        from .quota_claude_cache import plan_history_paths
        config_paths.extend(plan_history_paths())
    except Exception:
        pass

    for cp in sorted(set(config_paths)):
        try:
            st = os.stat(cp)
            items.append((cp, st.st_size, st.st_mtime_ns))
        except OSError:
            items.append((cp, None, None))

    items.append(("__cfg_threshold__", str(cfg.dominant_threshold), 0))
    items.append(("__cfg_aliases__", str(sorted(cfg.aliases.items())), 0))
    items.append(("__cfg_family_since__", str(cfg.family_since), 0))
    items.append(("__cfg_family_agents__", str(cfg.family_agents), 0))
    items.append(("__cfg_family_accounts__", str(sorted(cfg.family_accounts) if cfg.family_accounts else None), 0))
    items.append(("__cfg_family_device_name__", str(cfg.family_device_name), 0))
    items.append(("__cfg_agy_accounts__", str(sorted((k, sorted(v.items())) for k, v in (getattr(cfg, "antigravity_accounts", None) or {}).items())), 0))

    try:
        from .antigravity_accounts import log_dirs as get_agy_log_dirs
        agy_roots = dirs.get("antigravity") if dirs else None
        for ld in get_agy_log_dirs(agy_roots):
            try:
                with os.scandir(ld) as it:
                    for entry in it:
                        if entry.name.endswith(".log"):
                            try:
                                st = entry.stat()
                                items.append((entry.path, st.st_size, st.st_mtime_ns))
                            except OSError:
                                items.append((entry.path, None, None))
            except OSError:
                pass
    except Exception:
        pass

    try:
        if (sys.platform == "darwin" or winsupport.agy_switch_enabled()) and not (
                os.environ.get("KANJO_DATA_DIR") and not os.environ.get("KANJO_AGY_LOGIN_SYNC")):
            from .agy_login import get_backend
            agy_be = get_backend()
            if agy_be is not None:
                slot_m = agy_be.slot_modified_at()
                items.append(("__agy_slot_mtime__", str(slot_m), 0))
                saved_list = agy_be.list_saved()
                items.append(("__agy_saved_logins__", ",".join(sorted(saved_list)), 0))
    except Exception:
        pass
    rows = sorted(json.dumps(row, separators=(",", ":")) for row in items)
    h = hashlib.sha256()
    for row in rows:
        h.update(row.encode("ascii"))
        h.update(b"\n")
    return h.hexdigest()


def _drop_unreset_quota_windows(doc: dict) -> None:
    """A cached doc written by an older build may hold an entry without weekly_resets_at."""
    windows = doc.get("quota_windows")
    if isinstance(windows, dict):
        doc["quota_windows"] = {agent: entry for agent, entry in windows.items()
                                if quota.is_publishable(entry)}


def load_fast_export(fingerprint: Optional[str], directory: Optional[str] = None,
                     now: Optional[float] = None, max_age: float = 1800.0,
                     ignore_fingerprint: bool = False) -> Optional[dict]:
    cdir = directory or _cache_dir()
    path = os.path.join(cdir, "export-last.json")
    try:
        with open(path, "r", encoding="utf-8") as handle:
            payload = json.load(handle)
        if not isinstance(payload, dict):
            return None
        if not ignore_fingerprint and payload.get("fingerprint") != fingerprint:
            return None
        scanned_at = payload.get("scanned_at")
        if isinstance(scanned_at, bool) or not isinstance(scanned_at, (int, float)):
            return None
        current = time.time() if now is None else now
        if current - scanned_at < 0 or current - scanned_at >= max_age:
            return None
        if not ignore_fingerprint and not _still_unread(payload):
            return None
        doc = payload.get("doc")
        if isinstance(doc, dict):
            _drop_unreset_quota_windows(doc)
            if "buckets" in doc:
                check_invariants(doc)  # a damaged copy fails here and is computed again
            return doc
    except (OSError, ValueError, TypeError, KeyError, AttributeError):
        pass
    return None


def _still_unread(payload: dict) -> bool:
    """Whether every file that was missing from a saved document still cannot be read."""
    return not any(winsupport.readable(path) for path in payload.get("unread") or [])


def save_fast_export(fingerprint: str, doc: dict, directory: Optional[str] = None,
                     now: Optional[float] = None) -> None:
    cdir = directory or _cache_dir()
    path = os.path.join(cdir, "export-last.json")
    current = time.time() if now is None else now
    tmp = None
    try:
        os.makedirs(cdir, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".export-last-", dir=cdir)
        payload = {"fingerprint": fingerprint, "scanned_at": current, "doc": doc,
                   "unread": sorted(set(winsupport.unread))}
        data = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
            handle.write(data)
        del data
        replace_with_retry(tmp, path)
    except OSError:
        pass
    finally:
        if tmp is not None and os.path.exists(tmp):
            try:
                os.unlink(tmp)
            except OSError:
                pass


# ---- public summary ---------------------------------------------------------------
_PUBLIC_SUMMARY_STRIP_SUFFIXES_RE = re.compile(
    r"-(?:high|medium|low|thinking|trial)$", re.IGNORECASE
)


_MODEL_FILE_RE = re.compile(r"^(?:[/~\\]|[A-Za-z]:[/\\])|\\|\.(?:gguf|bin|safetensors)$", re.IGNORECASE)
_MODEL_FILE_EXT_RE = re.compile(r"\.(?:gguf|bin|safetensors)$", re.IGNORECASE)


def _model_file_name(raw_model: str) -> Optional[str]:
    """Return the file stem for a path-style model name, or ``None``."""
    text = raw_model.strip()
    if not _MODEL_FILE_RE.search(text):
        return None
    return _MODEL_FILE_EXT_RE.sub("", re.split(r"[/\\]", text)[-1]) or None


def _public_model_name(raw_model: Optional[str], agent: str, prices: PriceBook) -> Optional[str]:
    if not raw_model or raw_model == "<synthetic>":
        return None
    model_id, estimated = prices.resolve(raw_model, agent)
    if model_id and not estimated:
        return strip_vendor_prefix(model_id)
    if _MODEL_FILE_RE.search(raw_model.strip()):
        # A local server reports the model file path: keep only the file name.
        return _model_file_name(raw_model)
    name = strip_vendor_prefix(raw_model)
    while True:
        m = _PUBLIC_SUMMARY_STRIP_SUFFIXES_RE.search(name)
        if not m:
            break
        name = name[:m.start()]
    return name


def _reconcile_costs(items: List[dict], period_cost_usd: float, tokens: Callable[[dict], int]) -> None:
    """Make the rounded ``cost_usd`` of ``items`` add up to ``period_cost_usd``.

    The rounding residual goes to the costliest item. A negative residual larger
    than that item is taken from the next ones, so no item drops below zero.
    """
    if not items:
        return
    diff = round(period_cost_usd - round(sum(x["cost_usd"] for x in items), 2), 2)
    if diff == 0:
        return
    ordered = sorted(items, key=lambda x: (x["cost_usd"], tokens(x)), reverse=True)
    if diff > 0:
        ordered[0]["cost_usd"] = round(ordered[0]["cost_usd"] + diff, 2)
        return
    for item in ordered:
        take = min(item["cost_usd"], -diff)
        if take <= 0:
            continue
        item["cost_usd"] = round(item["cost_usd"] - take, 2)
        diff = round(diff + take, 2)
        if diff >= 0:
            break


class PublicPeriodAgg:
    def __init__(self, period: str, start: Optional[str] = None):
        self.period = period
        self.start = start
        self.first_day: Optional[str] = None
        self.last_day: Optional[str] = None
        self.tokens = {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "total": 0}
        self.cost = 0.0
        self.by_provider: Dict[str, dict] = defaultdict(lambda: {
            "tokens": {"input": 0, "output": 0, "cache_read": 0, "cache_write": 0, "total": 0},
            "cost": 0.0,
            "models": defaultdict(lambda: {"tokens_total": 0, "cost": 0.0}),
        })
        self.by_agent: Dict[str, dict] = defaultdict(lambda: {
            "tokens_total": 0,
            "cost": 0.0,
            "models": defaultdict(lambda: {"tokens_total": 0, "cost": 0.0}),
        })
        self.by_model: Dict[str, dict] = defaultdict(lambda: {
            "tokens_total": 0,
            "cost": 0.0,
            "provider": "",
        })

    def add_message(self, m: Message, agent: str, provider: str, cost: float, day: str,
                    model_name: Optional[str] = None):
        if self.first_day is None or day < self.first_day:
            self.first_day = day
        if self.last_day is None or day > self.last_day:
            self.last_day = day

        inp = int(m.input)
        out = int(m.output)
        cr = int(m.cache_read)
        cw = int(m.cache_write)
        tot = inp + out + cr + cw

        self.tokens["input"] += inp
        self.tokens["output"] += out
        self.tokens["cache_read"] += cr
        self.tokens["cache_write"] += cw
        self.tokens["total"] += tot
        self.cost += cost

        prov_entry = self.by_provider[provider]
        pt = prov_entry["tokens"]
        pt["input"] += inp
        pt["output"] += out
        pt["cache_read"] += cr
        pt["cache_write"] += cw
        pt["total"] += tot
        prov_entry["cost"] += cost

        agent_entry = self.by_agent[agent]
        agent_entry["tokens_total"] += tot
        agent_entry["cost"] += cost

        if model_name:
            prov_entry["models"][model_name]["tokens_total"] += tot
            prov_entry["models"][model_name]["cost"] += cost

            agent_entry["models"][model_name]["tokens_total"] += tot
            agent_entry["models"][model_name]["cost"] += cost

            me = self.by_model[model_name]
            me["provider"] = provider
            me["tokens_total"] += tot
            me["cost"] += cost

    def to_json(self, cost_usd_override: Optional[float] = None) -> dict:
        period_cost_usd = cost_usd_override if cost_usd_override is not None else round(self.cost, 2)

        provider_items = []
        for p, data in self.by_provider.items():
            p_models = []
            for mod, mod_data in data["models"].items():
                p_models.append({
                    "model": mod,
                    "tokens_total": mod_data["tokens_total"],
                    "cost_usd": round(mod_data["cost"], 2),
                })
            p_models.sort(key=lambda x: (-x["tokens_total"], -x["cost_usd"], x["model"]))
            provider_items.append({
                "provider": p,
                "label": PROVIDER_LABELS.get(p, p.capitalize()),
                "tokens": dict(data["tokens"]),
                "cost_usd": round(data["cost"], 2),
                "models": p_models[:5],
            })
        _reconcile_costs(provider_items, period_cost_usd, lambda x: x["tokens"]["total"])
        provider_items.sort(key=lambda x: (-x["tokens"]["total"], -x["cost_usd"], x["provider"]))

        agent_items = []
        for a, data in self.by_agent.items():
            a_models = [
                mod
                for mod, _ in sorted(
                    data["models"].items(),
                    key=lambda kv: (-kv[1]["tokens_total"], -kv[1]["cost"], kv[0]),
                )[:8]
            ]
            item = {
                "agent": a,
                "label": AGENT_LABELS.get(a, a),
                "tokens_total": data["tokens_total"],
                "cost_usd": round(data["cost"], 2),
            }
            if a_models:
                item["models"] = a_models
            agent_items.append(item)
        _reconcile_costs(agent_items, period_cost_usd, lambda x: x["tokens_total"])
        agent_items.sort(key=lambda x: (-x["tokens_total"], -x["cost_usd"], x["agent"]))

        model_items = []
        for mod, data in self.by_model.items():
            model_items.append({
                "model": mod,
                "provider": data["provider"],
                "tokens_total": data["tokens_total"],
                "cost_usd": round(data["cost"], 2),
            })
        model_items.sort(key=lambda x: (-x["tokens_total"], -x["cost_usd"], x["model"]))
        top_models = model_items[:8]

        res = {"period": self.period}
        if self.start is not None:
            res["start"] = self.start
        res.update({
            "first_day": self.first_day,
            "last_day": self.last_day,
            "tokens": dict(self.tokens),
            "cost_usd": period_cost_usd,
            "by_provider": provider_items,
            "by_agent": agent_items,
            "top_models": top_models,
            # Every model seen in the period, so a consumer can count distinct models
            # across several periods; top_models is capped and cannot be used for that.
            "models_used": sorted(self.by_model),
        })
        return res


def _aggregate_public_summary_data(config: Optional[Config] = None, dirs: Optional[Dict[str, List[str]]] = None,
                                    prices: Optional[PriceBook] = None, home: Optional[str] = None,
                                    scan_result: Optional[ScanResult] = None,
                                    cache=None, repo_cache=None, fs_root: Optional[str] = None,
                                    include_days: bool = False,
                                    filter_agents: Optional[Set[str]] = None,
                                    since_ts: Optional[float] = None,
                                    filter_accounts: Optional[Set[str]] = None):
    config = config or Config()
    prices = prices or default_book()
    result = scan_result or scan(dirs, cache=cache)
    sessions = dedupe(result.sessions)
    units = build_units(sessions)

    tz_name = local_timezone_name()
    tz = local_zone(tz_name)

    all_time = PublicPeriodAgg("all")
    months: Dict[str, PublicPeriodAgg] = {}
    weeks: Dict[str, PublicPeriodAgg] = {}
    days: Dict[str, PublicPeriodAgg] = {}

    for unit in units:
        # Only exclusion matters here, and it depends on the cwd alone
        # (attribution.decide). Project decisions belong to build_export, which
        # makes them after prewarm; this path never reads or writes that cache.
        rule = config.match_override(unit.top.cwd)
        if rule is not None and rule[0] == "exclude":
            continue

        for m in unit.messages:
            agent = unit.top.agent
            if filter_agents is not None and agent not in filter_agents:
                continue
            if since_ts is not None and m.ts < since_ts:
                continue
            if agent == "antigravity" and filter_accounts is not None:
                if not m.account or m.account.lower() not in filter_accounts:
                    continue
            cost, _ = prices.cost(m.model, agent, m.input, m.output, m.cache_read,
                                  m.cache_write, m.cache_write_1h)
            provider = provider_for(m.model, agent)
            pub_model = _public_model_name(m.model, agent, prices)
            dt = datetime.fromtimestamp(m.ts, tz=tz)
            day = dt.strftime("%Y-%m-%d")
            month_key = dt.strftime("%Y-%m")
            iso_year, iso_week, _ = dt.isocalendar()
            week_key = "%04d-W%02d" % (iso_year, iso_week)
            import datetime as _dt
            week_start = _dt.date.fromisocalendar(iso_year, iso_week, 1).strftime("%Y-%m-%d")

            all_time.add_message(m, agent, provider, cost, day, model_name=pub_model)
            if month_key not in months:
                months[month_key] = PublicPeriodAgg(month_key)
            months[month_key].add_message(m, agent, provider, cost, day, model_name=pub_model)

            if week_key not in weeks:
                weeks[week_key] = PublicPeriodAgg(week_key, start=week_start)
            weeks[week_key].add_message(m, agent, provider, cost, day, model_name=pub_model)

            if include_days:
                if day not in days:
                    days[day] = PublicPeriodAgg(day)
                days[day].add_message(m, agent, provider, cost, day, model_name=pub_model)

    month_periods = [months[k].to_json() for k in sorted(months.keys())]

    if month_periods:
        months_cost_sum = round(sum(m["cost_usd"] for m in month_periods), 2)
        all_time_period = all_time.to_json(cost_usd_override=months_cost_sum)
    else:
        all_time_period = all_time.to_json()

    week_periods = [weeks[k].to_json() for k in sorted(weeks.keys())]
    if len(week_periods) > 26:
        week_periods = week_periods[-26:]

    day_periods = []
    if include_days:
        day_periods = [days[k].to_json() for k in sorted(days.keys())]
        if len(day_periods) > 62:
            day_periods = day_periods[-62:]

    return all_time_period, month_periods, week_periods, day_periods, tz_name


def build_public_summary(config: Optional[Config] = None, dirs: Optional[Dict[str, List[str]]] = None,
                         prices: Optional[PriceBook] = None, home: Optional[str] = None,
                         now: Optional[datetime] = None, scan_result: Optional[ScanResult] = None,
                         cache=None, repo_cache=None, fs_root: Optional[str] = None) -> dict:
    all_time_period, month_periods, week_periods, _, tz_name = _aggregate_public_summary_data(
        config=config, dirs=dirs, prices=prices, home=home, scan_result=scan_result,
        cache=cache, repo_cache=repo_cache, fs_root=fs_root, include_days=False
    )
    now = now or datetime.now(timezone.utc)
    if cache is not None:
        cache.save()
    return {
        "schema_version": SCHEMA_VERSION,
        "kind": "kanjo-public-summary",
        "generated_at": now.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "generated_by": "kanjo " + __version__,
        "timezone": tz_name,
        "currency": "USD",
        "cost_note": COST_NOTE,
        "all_time": all_time_period,
        "months": month_periods,
        "weeks": week_periods,
    }


def _reported_label(label: Optional[str]) -> Optional[str]:
    """The family server refuses every report that contains an email address, the name included."""
    if not label:
        return None
    return re.sub(r"([A-Za-z0-9._%+-])@(?=[A-Za-z0-9.-]+\.[A-Za-z]{2})", r"\1-", label)


def build_family_report(config: Optional[Config] = None, dirs: Optional[Dict[str, List[str]]] = None,
                        prices: Optional[PriceBook] = None, home: Optional[str] = None,
                        now: Optional[datetime] = None, scan_result: Optional[ScanResult] = None,
                        cache=None, repo_cache=None, fs_root: Optional[str] = None,
                        member_label: Optional[str] = None,
                        device_name: Optional[str] = None) -> dict:
    config = config or Config()
    scope_dict = family_scope(config)
    scope_agents = scope_dict["agents"]
    if scope_agents[0] == "all":
        excluded = {a[1:] for a in scope_agents[1:] if a.startswith("-")}
        included_agents = set(SOURCES.keys()) - excluded
    else:
        included_agents = set(scope_agents)

    tz_name = local_timezone_name()
    tz = local_zone(tz_name)

    since_ts = None
    if config.family_since:
        clean = config.family_since.strip()
        clean_iso = clean
        if clean_iso.endswith(("Z", "z")):
            clean_iso = clean_iso[:-1] + "+00:00"
        dt = datetime.fromisoformat(clean_iso)
        if dt.tzinfo is None:
            dt = dt.replace(tzinfo=tz)
        since_ts = dt.timestamp()

    filter_accounts = set(config.family_accounts) if config.family_accounts is not None else None

    all_time_period, month_periods, week_periods, day_periods, tz_name = _aggregate_public_summary_data(
        config=config, dirs=dirs, prices=prices, home=home, scan_result=scan_result,
        cache=cache, repo_cache=repo_cache, fs_root=fs_root, include_days=True,
        filter_agents=included_agents, since_ts=since_ts, filter_accounts=filter_accounts,
    )
    now = now or datetime.now(timezone.utc)
    if cache is not None:
        cache.save()

    qw = quota.quota_windows(config.quota_windows, now.timestamp(),
                             timezone_name=tz_name,
                             no_network=getattr(config, "no_network", False))
    # Sanitize quota_windows: privacy backstop forbids key 'title' (rename 'title' in extra_windows to 'label')
    qw_clean = {}
    for agent, entry in qw.items():
        if agent not in included_agents:
            continue
        if not isinstance(entry, dict):
            continue
        cleaned_entry = dict(entry)
        if agent == "antigravity" and filter_accounts is not None:
            live_email = cleaned_entry.get("email") or cleaned_entry.get("user_email")
            if not live_email and cleaned_entry.get("source") in ("live", "cache"):
                # quota_windows drops the email; the reading it used (fetched live, or
                # read back from the cache on a later run) is in the quota cache file
                # it just wrote or read (no network here).
                try:
                    from .quota_fetch import fetch_all_quotas
                    raw = fetch_all_quotas(now=now.timestamp(), no_network=True).get("antigravity") or {}
                    found = raw.get("email") or raw.get("user_email")
                    live_email = found.strip() if isinstance(found, str) and found.strip() else None
                except Exception:
                    live_email = None
            if not live_email:
                try:
                    from .antigravity_accounts import get_account_index
                    live_email = get_account_index().get_current_account()
                except Exception:
                    live_email = None
            if not live_email or live_email.lower() not in filter_accounts:
                continue

        # Strictly strip email from payload to protect privacy
        cleaned_entry.pop("email", None)
        cleaned_entry.pop("user_email", None)

        if "extra_windows" in cleaned_entry and isinstance(cleaned_entry["extra_windows"], list):
            cleaned_ew = []
            for ew in cleaned_entry["extra_windows"]:
                if isinstance(ew, dict):
                    cleaned_ew.append({("label" if k == "title" else k): v for k, v in ew.items()})
                else:
                    cleaned_ew.append(ew)
            cleaned_entry["extra_windows"] = cleaned_ew
        qw_clean[agent] = cleaned_entry

    qw_clean = private_quota_windows(qw_clean, family=True)

    subs = load_subscriptions(config.subscriptions, now=now,
                              timezone_name=tz_name,
                              antigravity_accounts=config.antigravity_accounts)
    plans = {
        agent: subs[agent]["plan_label"]
        for agent in sorted(subs)
        if isinstance(subs[agent], dict) and subs[agent].get("plan_label") is not None
        and agent in included_agents
    }

    device = build_device_info(device_name=device_name, config=config)

    return {
        "schema_version": 1,
        "kind": "kanjo-family-report",
        "member_label": _reported_label(member_label),
        "device": device,
        "generated_at": now.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "timezone": tz_name,
        "generated_by": "kanjo " + __version__,
        "cost_note": COST_NOTE,
        "scope": scope_dict,
        "plans": plans,
        "quota_windows": qw_clean,
        "summary": {
            "all_time": all_time_period,
            "months": month_periods,
            "weeks": week_periods,
            "days": day_periods,
        },
    }


def check_public_summary_invariants(doc: dict, tolerance: float = 0.01) -> List[str]:
    """Check invariants defined in CONTRACT.md section 12 for kanjo-public-summary."""
    problems = []
    periods = [doc["all_time"]] + list(doc.get("months", [])) + list(doc.get("weeks", []))
    for p in periods:
        pk = p["period"]
        p_tokens = p["tokens"]
        for k in ("input", "output", "cache_read", "cache_write", "total"):
            prov_sum = sum(prov["tokens"][k] for prov in p["by_provider"])
            if prov_sum != p_tokens[k]:
                problems.append("%s: by_provider tokens.%s %d != tokens.%s %d"
                                % (pk, k, prov_sum, k, p_tokens[k]))

        agent_tokens_sum = sum(a["tokens_total"] for a in p["by_agent"])
        if agent_tokens_sum != p_tokens["total"]:
            problems.append("%s: by_agent tokens_total %d != tokens.total %d"
                            % (pk, agent_tokens_sum, p_tokens["total"]))

        for name, field_name in (("by_provider", "provider"), ("by_agent", "agent")):
            for item in p.get(name, []):
                if item.get("cost_usd", 0.0) < 0:
                    problems.append("%s: %s %s cost_usd %.2f < 0"
                                    % (pk, name, item.get(field_name, "unknown"), item["cost_usd"]))

        prov_cost = sum(prov["cost_usd"] for prov in p["by_provider"])
        if abs(prov_cost - p["cost_usd"]) > tolerance + 1e-6:
            problems.append("%s: by_provider cost_usd %.2f != cost_usd %.2f"
                            % (pk, prov_cost, p["cost_usd"]))

        agent_cost = sum(a["cost_usd"] for a in p["by_agent"])
        if abs(agent_cost - p["cost_usd"]) > tolerance + 1e-6:
            problems.append("%s: by_agent cost_usd %.2f != cost_usd %.2f"
                            % (pk, agent_cost, p["cost_usd"]))

        for prov in p.get("by_provider", []):
            prov_name = prov.get("provider", "unknown")
            models = prov.get("models")
            if models is not None:
                if len(models) > 5:
                    problems.append("%s: provider %s has %d models > 5"
                                    % (pk, prov_name, len(models)))
                mod_tokens_sum = sum(m.get("tokens_total", 0) for m in models)
                if mod_tokens_sum > prov["tokens"]["total"]:
                    problems.append("%s: provider %s models tokens_total sum %d > tokens.total %d"
                                    % (pk, prov_name, mod_tokens_sum, prov["tokens"]["total"]))

        used = p.get("models_used")
        if used is not None:
            missing = sorted({m["model"] for m in p.get("top_models", [])} - set(used))
            if missing:
                problems.append("%s: top_models not in models_used: %s" % (pk, ", ".join(missing)))

    months = doc.get("months", [])
    all_time = doc.get("all_time", {})
    if all_time and months:
        for k in ("input", "output", "cache_read", "cache_write", "total"):
            months_token_sum = sum(m["tokens"][k] for m in months)
            if months_token_sum != all_time["tokens"][k]:
                problems.append("months sum tokens.%s %d != all_time tokens.%s %d"
                                % (k, months_token_sum, k, all_time["tokens"][k]))

        months_cost_sum = sum(m["cost_usd"] for m in months)
        if abs(months_cost_sum - all_time["cost_usd"]) > tolerance + 1e-6:
            problems.append("months sum cost_usd %.2f != all_time cost_usd %.2f"
                            % (months_cost_sum, all_time["cost_usd"]))

    if len(doc.get("weeks", [])) > 26:
        problems.append("weeks count %d > 26" % len(doc["weeks"]))

    return problems


def load_fast_public_summary(fingerprint: str, directory: Optional[str] = None,
                              now: Optional[float] = None) -> Optional[dict]:
    cdir = directory or _cache_dir()
    path = os.path.join(cdir, "public-summary-last.json")
    try:
        with open(path, "r", encoding="utf-8") as handle:
            payload = json.load(handle)
        if not isinstance(payload, dict):
            return None
        if payload.get("fingerprint") != fingerprint:
            return None
        scanned_at = payload.get("scanned_at")
        if not isinstance(scanned_at, (int, float)):
            return None
        current = time.time() if now is None else now
        if current - scanned_at < 0 or current - scanned_at >= 1800.0:  # 30 minutes
            return None
        if not _still_unread(payload):
            return None
        doc = payload.get("doc")
        if isinstance(doc, dict):
            _drop_unreset_quota_windows(doc)
            return doc
    except (OSError, ValueError):
        pass
    return None


def save_fast_public_summary(fingerprint: str, doc: dict, directory: Optional[str] = None,
                              now: Optional[float] = None) -> None:
    cdir = directory or _cache_dir()
    path = os.path.join(cdir, "public-summary-last.json")
    current = time.time() if now is None else now
    tmp = None
    try:
        os.makedirs(cdir, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".public-summary-last-", dir=cdir)
        payload = {"fingerprint": fingerprint, "scanned_at": current, "doc": doc,
                   "unread": sorted(set(winsupport.unread))}
        data = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
            handle.write(data)
        del data
        replace_with_retry(tmp, path)
    except OSError:
        pass
    finally:
        if tmp is not None and os.path.exists(tmp):
            try:
                os.unlink(tmp)
            except OSError:
                pass


def check_family_report_invariants(doc: dict, tolerance: float = 0.01) -> List[str]:
    """Check invariants for kanjo-family-report."""
    problems = []
    if doc.get("kind") != "kanjo-family-report":
        problems.append("kind must be 'kanjo-family-report', got '%s'" % doc.get("kind"))
    if doc.get("schema_version") != 1:
        problems.append("schema_version must be 1, got %s" % doc.get("schema_version"))
    summary = doc.get("summary")
    if not isinstance(summary, dict):
        problems.append("summary must be an object")
        return problems

    periods = []
    if "all_time" in summary and isinstance(summary["all_time"], dict):
        periods.append(summary["all_time"])
    for k in ("months", "weeks", "days"):
        if k in summary and isinstance(summary[k], list):
            periods.extend(p for p in summary[k] if isinstance(p, dict))

    for p in periods:
        pk = p.get("period", "unknown")
        p_tokens = p.get("tokens", {})
        for k in ("input", "output", "cache_read", "cache_write", "total"):
            prov_sum = sum(prov.get("tokens", {}).get(k, 0) for prov in p.get("by_provider", []))
            if prov_sum != p_tokens.get(k, 0):
                problems.append("%s: by_provider tokens.%s %d != tokens.%s %d"
                                % (pk, k, prov_sum, k, p_tokens.get(k, 0)))

        agent_tokens_sum = sum(a.get("tokens_total", 0) for a in p.get("by_agent", []))
        if agent_tokens_sum != p_tokens.get("total", 0):
            problems.append("%s: by_agent tokens_total %d != tokens.total %d"
                            % (pk, agent_tokens_sum, p_tokens.get("total", 0)))

        for name, field_name in (("by_provider", "provider"), ("by_agent", "agent")):
            for item in p.get(name, []):
                if item.get("cost_usd", 0.0) < 0:
                    problems.append("%s: %s %s cost_usd %.2f < 0"
                                    % (pk, name, item.get(field_name, "unknown"), item["cost_usd"]))

        prov_cost = sum(prov.get("cost_usd", 0.0) for prov in p.get("by_provider", []))
        if abs(prov_cost - p.get("cost_usd", 0.0)) > tolerance + 1e-6:
            problems.append("%s: by_provider cost_usd %.2f != cost_usd %.2f"
                            % (pk, prov_cost, p.get("cost_usd", 0.0)))

        agent_cost = sum(a.get("cost_usd", 0.0) for a in p.get("by_agent", []))
        if abs(agent_cost - p.get("cost_usd", 0.0)) > tolerance + 1e-6:
            problems.append("%s: by_agent cost_usd %.2f != cost_usd %.2f"
                            % (pk, agent_cost, p.get("cost_usd", 0.0)))

        for prov in p.get("by_provider", []):
            prov_name = prov.get("provider", "unknown")
            models = prov.get("models")
            if models is not None:
                if len(models) > 5:
                    problems.append("%s: provider %s has %d models > 5"
                                    % (pk, prov_name, len(models)))
                mod_tokens_sum = sum(m.get("tokens_total", 0) for m in models)
                if mod_tokens_sum > prov.get("tokens", {}).get("total", 0):
                    problems.append("%s: provider %s models tokens_total sum %d > tokens.total %d"
                                    % (pk, prov_name, mod_tokens_sum, prov.get("tokens", {}).get("total", 0)))

        for ag in p.get("by_agent", []):
            ag_name = ag.get("agent", "unknown")
            ag_models = ag.get("models")
            if ag_models is not None:
                if not isinstance(ag_models, list) or any(not isinstance(m, str) for m in ag_models):
                    problems.append("%s: agent %s models must be a list of strings" % (pk, ag_name))
                elif len(ag_models) > 8:
                    problems.append("%s: agent %s has %d models > 8" % (pk, ag_name, len(ag_models)))

    months = summary.get("months", [])
    all_time = summary.get("all_time", {})
    if all_time and months:
        for k in ("input", "output", "cache_read", "cache_write", "total"):
            months_token_sum = sum(m.get("tokens", {}).get(k, 0) for m in months)
            if months_token_sum != all_time.get("tokens", {}).get(k, 0):
                problems.append("months sum tokens.%s %d != all_time tokens.%s %d"
                                % (k, months_token_sum, k, all_time.get("tokens", {}).get(k, 0)))

        months_cost_sum = sum(m.get("cost_usd", 0.0) for m in months)
        if abs(months_cost_sum - all_time.get("cost_usd", 0.0)) > tolerance + 1e-6:
            problems.append("months sum cost_usd %.2f != all_time cost_usd %.2f"
                            % (months_cost_sum, all_time.get("cost_usd", 0.0)))

    if len(summary.get("weeks", [])) > 26:
        problems.append("weeks count %d > 26" % len(summary["weeks"]))
    if len(summary.get("days", [])) > 62:
        problems.append("days count %d > 62" % len(summary["days"]))

    if "scope" in doc:
        scope = doc["scope"]
        if not isinstance(scope, dict):
            problems.append("scope must be an object")
        elif "agents" not in scope or not isinstance(scope["agents"], list):
            problems.append("scope.agents must be a list")
        if isinstance(scope, dict) and "accounts_filter" in scope and scope["accounts_filter"] is not None:
            if not isinstance(scope["accounts_filter"], int) or scope["accounts_filter"] < 0:
                problems.append("scope.accounts_filter must be a non-negative integer or null")

    if "device" in doc:
        dev = doc["device"]
        if not isinstance(dev, dict):
            problems.append("device must be an object")
        else:
            dev_id = dev.get("id")
            if not isinstance(dev_id, str) or not re.fullmatch(r"[0-9a-f]{16}", dev_id):
                problems.append("device.id must be 16 lowercase hex chars")
            dev_name = dev.get("name")
            if not isinstance(dev_name, str) or not dev_name.strip() or len(dev_name) > 40 or "@" in dev_name:
                problems.append("device.name must be 1..40 chars without '@'")
            if dev.get("os") not in ("macos", "linux", "windows"):
                problems.append("device.os must be one of macos, linux, windows")

    return problems


def load_fast_family_report(fingerprint: str, directory: Optional[str] = None,
                            now: Optional[float] = None, member_label: Optional[str] = None,
                            scope: Optional[dict] = None, device: Optional[dict] = None) -> Optional[dict]:
    cdir = directory or _cache_dir()
    path = os.path.join(cdir, "family-report-last.json")
    try:
        with open(path, "r", encoding="utf-8") as handle:
            payload = json.load(handle)
        if not isinstance(payload, dict):
            return None
        if payload.get("privacy_version") != 1:
            return None
        if payload.get("fingerprint") != fingerprint:
            return None
        if scope is not None and payload.get("scope") != scope:
            return None
        if device is not None and payload.get("device") != device:
            return None
        scanned_at = payload.get("scanned_at")
        if not isinstance(scanned_at, (int, float)):
            return None
        current = time.time() if now is None else now
        if current - scanned_at < 0 or current - scanned_at >= 1800.0:  # 30 minutes
            return None
        if not _still_unread(payload):
            return None
        doc = payload.get("doc")
        if isinstance(doc, dict):
            if scope is not None and doc.get("scope") != scope:
                return None
            if device is not None and doc.get("device") != device:
                return None
            doc["member_label"] = _reported_label(member_label)
            _drop_unreset_quota_windows(doc)
            return doc
    except (OSError, ValueError):
        pass
    return None


def save_fast_family_report(fingerprint: str, doc: dict, directory: Optional[str] = None,
                            now: Optional[float] = None, member_label: Optional[str] = None,
                            scope: Optional[dict] = None, device: Optional[dict] = None) -> None:
    cdir = directory or _cache_dir()
    path = os.path.join(cdir, "family-report-last.json")
    current = time.time() if now is None else now
    tmp = None
    saved_scope = scope if scope is not None else doc.get("scope")
    saved_device = device if device is not None else doc.get("device")
    try:
        os.makedirs(cdir, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".family-report-last-", dir=cdir)
        payload = {
            "privacy_version": 1,
            "fingerprint": fingerprint,
            "scanned_at": current,
            "doc": doc,
            "scope": saved_scope,
            "device": saved_device,
            "unread": sorted(set(winsupport.unread)),
        }
        data = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
        with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
            handle.write(data)
        del data
        replace_with_retry(tmp, path)
    except OSError:
        pass
    finally:
        if tmp is not None and os.path.exists(tmp):
            try:
                os.unlink(tmp)
            except OSError:
                pass
