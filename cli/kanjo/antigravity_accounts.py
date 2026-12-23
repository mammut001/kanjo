"""Attribution of Antigravity sessions and messages to Google accounts.

Antigravity logs each launch into ``~/.gemini/antigravity-cli/log/cli-YYYYMMDD_HHMMSS.log``
(and ``acp-server-YYYYMMDD_HHMMSS-<pid>.log``). Each launch span records:
- start: epoch seconds from filename timestamp (local time)
- end: max(last glog line time, file mtime), handling year rollover
- emails: set of distinct Google account emails observed in ``email=...`` lines
- conversations: conversation IDs created or active during the launch
- auth_events: timestamped ``(ts, email, via)`` events; ``via`` is ``keyring``
  when the email directly follows a ``keyringAuth: loaded token`` line, else
  ``login``. A file's active email at time ``t`` is the email of its latest
  auth event at or before ``t`` (``LaunchSpan.active_email_at``).
- refresh_events: timestamps of ``token refreshed, new expiry=`` lines (each
  one rewrites the keychain slot, so they are slot-writing events).

Attribution rule (per message):
a. launches that used this conversation and whose [start-60s, end+60s] covers ts
   -> if exactly one distinct email, return it;
b. else all launches whose [start-60s, end+60s] covers ts (regardless of conversation evidence)
   -> if exactly one distinct email among them, return it;
c. else None (unknown). Never guess between two different emails.

Rules a-c apply to agy (CLI) sessions only. The desktop app never appears in
those logs; its sessions (``Session.source == "app"``) use Kanjo's own login
record instead (docs/antigravity-app-accounts.md, rule 3):

- Every scan reads ``agy.onboarding.lastLoginUsername`` from the app's
  ``app_storage.json`` (nothing else: no keychain, cookies or tokens) and
  appends ``{"ts", "email"}`` to ``<data dir>/antigravity-app-logins.jsonl``
  (0600) when the email differs from the last line or an hour has passed.
- A message at ``t`` gets the email of the nearest records before (A) and
  after (B) it when both name the same email, or the last record's email when
  ``t`` is after it by at most two hours; otherwise it is unknown (including
  everything before the first record).
"""

from __future__ import annotations

import bisect
from dataclasses import dataclass, field
from datetime import datetime, timezone
import json
import math
import os
import re
import sys
import tempfile
import time
from typing import Dict, Iterable, List, Optional, Set, Tuple

from .cache import _cache_dir
from .sources.base import Message, Session, iso_utc, local_timezone_name, local_zone

LOGS_CACHE_VERSION = 6
_FILENAME_RE = re.compile(r"(\d{4})(\d{2})(\d{2})_(\d{2})(\d{2})(\d{2})")
_GLOG_LINE_RE = re.compile(r"^[IWEF](\d{2})(\d{2})\s+(\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?")
# The email must end at a boundary. Concurrent writers sometimes interleave two
# glog lines (``email=bob@gmail.cI1108 17:35:...``); without the lookahead the
# domain greedily swallows the next line's prefix and yields a fake account
# (``bob@gmail.ci``). Require whitespace, ``,`` / ``;`` / a quote / ``)`` / ``]``
# / ``}`` or end of line right after the address.
_EMAIL_RE = re.compile(
    r"\bemail=([A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,})(?=[\s,;'\")\]}]|$)"
)
_CONV_PATTERNS = [
    re.compile(r"Created conversation\s+([0-9a-fA-F-]{36})"),
    re.compile(r"(?:GetConversationDetail:\s+)?found conversation\s+([0-9a-fA-F-]{36})\s+\(active=true\)"),
    re.compile(r"Streaming conversation\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Starting conversation update stream for\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Print mode: resuming conversation\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Resuming conversation\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Sending user message to conversation\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Forwarding user message to conversation\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Stream completed for\s+([0-9a-fA-F-]{36})"),
    re.compile(r"Stream goroutine exited for\s+([0-9a-fA-F-]{36})"),
]


@dataclass
class LaunchSpan:
    path: str
    start: float
    end: float
    emails: Set[str] = field(default_factory=set)
    conversations: Set[str] = field(default_factory=set)
    auth_ts: Optional[float] = None
    # Timestamped log events (see module docstring / CHANGELOG):
    #   auth_events: (ts, email, via) with via in {"keyring", "login"}.
    #     "keyring" when the email directly follows a ``keyringAuth: loaded
    #     token`` line, otherwise "login" (an in-session /login or web oauth).
    #   refresh_events: ts of each ``token refreshed, new expiry=`` line.
    auth_events: List[Tuple[float, str, str]] = field(default_factory=list)
    refresh_events: List[float] = field(default_factory=list)

    def active_email_at(self, t: float) -> Optional[str]:
        """Email of the latest auth event at or before ``t`` (any kind)."""
        best_ts: Optional[float] = None
        best_email: Optional[str] = None
        for ts, email, _via in self.auth_events:
            if ts <= t and (best_ts is None or ts > best_ts):
                best_ts = ts
                best_email = email
        return best_email


def parse_log_file(path: str, known_conversations: Optional[Set[str]] = None,
                   local_tz=None) -> Optional[LaunchSpan]:
    """Parse one Antigravity launch log file into a LaunchSpan."""
    fname = os.path.basename(path)
    m = _FILENAME_RE.search(fname)
    if not m:
        return None

    tz = local_tz or local_zone()
    try:
        year = int(m.group(1))
        month = int(m.group(2))
        day = int(m.group(3))
        hour = int(m.group(4))
        minute = int(m.group(5))
        second = int(m.group(6))
        dt_start = datetime(year, month, day, hour, minute, second, tzinfo=tz)
        start_ts = dt_start.timestamp()
    except (ValueError, OverflowError):
        return None

    emails: Set[str] = set()
    conversations: Set[str] = set()
    last_glog_ts: Optional[float] = None
    has_keyring_load: bool = False
    keyring_auth_ts: Optional[float] = None
    apply_auth_ts: Optional[float] = None
    auth_events: List[Tuple[float, str, str]] = []
    refresh_events: List[float] = []
    # The most recent ``keyringAuth: loaded token`` line makes the *next* email
    # line a ``keyring`` auth event; every later email is a ``login`` event.
    pending_keyring = False

    try:
        with open(path, "r", encoding="utf-8", errors="replace") as f:
            for line in f:
                # 1. Glog line timestamp
                current_line_ts: Optional[float] = None
                gm = _GLOG_LINE_RE.match(line)
                if gm:
                    try:
                        l_month = int(gm.group(1))
                        l_day = int(gm.group(2))
                        l_hour = int(gm.group(3))
                        l_min = int(gm.group(4))
                        l_sec = int(gm.group(5))
                        frac = gm.group(6)
                        l_usec = int(frac.ljust(6, "0")[:6]) if frac else 0

                        # Handle year rollover (e.g. Dec -> Jan)
                        if month == 12 and l_month == 1:
                            l_year = year + 1
                        elif month == 1 and l_month == 12:
                            l_year = year - 1
                        else:
                            l_year = year

                        dt_line = datetime(l_year, l_month, l_day, l_hour, l_min, l_sec, l_usec, tzinfo=tz)
                        current_line_ts = dt_line.timestamp()
                        last_glog_ts = current_line_ts
                    except (ValueError, OverflowError):
                        pass

                # Keyring auth detection
                if "keyringAuth: loaded token" in line:
                    has_keyring_load = True
                    pending_keyring = True
                    if current_line_ts is not None and keyring_auth_ts is None:
                        keyring_auth_ts = current_line_ts

                # Silent token refresh: rewrites the keychain slot.
                if "token refreshed, new expiry=" in line:
                    ts_refresh = current_line_ts if current_line_ts is not None else (last_glog_ts if last_glog_ts is not None else start_ts)
                    refresh_events.append(ts_refresh)

                if "applyAuthResult: email=" in line:
                    if current_line_ts is not None and apply_auth_ts is None:
                        apply_auth_ts = current_line_ts

                # 2. Email detection
                ts_for_email = current_line_ts if current_line_ts is not None else (last_glog_ts if last_glog_ts is not None else start_ts)
                for em in _EMAIL_RE.findall(line):
                    clean_em = em.strip().lower()
                    if clean_em:
                        via = "keyring" if pending_keyring else "login"
                        emails.add(clean_em)
                        auth_events.append((ts_for_email, clean_em, via))
                        pending_keyring = False

                # 3. Conversation detection (created, active, streaming)
                for pat in _CONV_PATTERNS:
                    for cid in pat.findall(line):
                        clean_cid = cid.strip().lower()
                        if known_conversations is not None and clean_cid not in known_conversations:
                            continue
                        conversations.add(clean_cid)
    except OSError:
        return None

    try:
        file_mtime = os.stat(path).st_mtime
    except OSError:
        file_mtime = start_ts

    candidates = [start_ts, file_mtime]
    if last_glog_ts is not None:
        candidates.append(last_glog_ts)
    end_ts = max(candidates)

    auth_ts: Optional[float] = None
    if has_keyring_load:
        if keyring_auth_ts is not None:
            auth_ts = keyring_auth_ts
        elif apply_auth_ts is not None:
            auth_ts = apply_auth_ts
        else:
            auth_ts = start_ts

    return LaunchSpan(
        path=path,
        start=start_ts,
        end=end_ts,
        emails=emails,
        conversations=conversations,
        auth_ts=auth_ts,
        auth_events=auth_events,
        refresh_events=refresh_events,
    )


def log_dirs(roots: Optional[List[str]] = None) -> List[str]:
    """Return sibling log directories for the given (or discovered) Antigravity conversation roots."""
    from .sources import antigravity
    conv_roots = roots if roots is not None else antigravity.roots()
    found: List[str] = []
    for r in conv_roots:
        r_clean = r.rstrip("/\\")
        candidates = []
        if os.path.basename(r_clean) == "conversations":
            candidates.append(os.path.join(os.path.dirname(r_clean), "log"))
        else:
            candidates.append(os.path.join(r_clean, "log"))
            candidates.append(os.path.join(os.path.dirname(r_clean), "log"))
        for cand in candidates:
            if os.path.isdir(cand) and cand not in found:
                found.append(cand)
    return found


class AntigravityAccountIndex:
    """Index of Antigravity launch spans and account attribution engine."""

    def __init__(self, dirs: Optional[List[str]] = None, cache_dir: Optional[str] = None,
                 known_conversations: Optional[Set[str]] = None):
        self.dirs = dirs if dirs is not None else log_dirs()
        self.cache_dir = cache_dir or _cache_dir()
        self.known_conversations = known_conversations
        self.spans: List[LaunchSpan] = []
        self._spans_by_conv: Dict[str, List[LaunchSpan]] = {}
        self._build_index()

    def _cache_path(self) -> str:
        return os.path.join(self.cache_dir, f"antigravity-logs-cache-v{LOGS_CACHE_VERSION}.json")

    def _load_cache(self) -> Dict[str, dict]:
        path = self._cache_path()
        try:
            with open(path, "r", encoding="utf-8") as f:
                data = json.load(f)
            if isinstance(data, dict) and data.get("version") == LOGS_CACHE_VERSION:
                return data.get("files") or {}
        except (OSError, ValueError):
            pass
        return {}

    def _save_cache(self, files: Dict[str, dict]) -> None:
        path = self._cache_path()
        tmp = None
        try:
            os.makedirs(self.cache_dir, exist_ok=True)
            fd, tmp = tempfile.mkstemp(prefix=".antigravity-logs-cache-", dir=self.cache_dir)
            payload = {"version": LOGS_CACHE_VERSION, "files": files}
            data = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
            with os.fdopen(fd, "w", encoding="utf-8") as f:
                f.write(data)
            del data
            os.replace(tmp, path)
        except OSError:
            pass
        finally:
            if tmp is not None and os.path.exists(tmp):
                try:
                    os.unlink(tmp)
                except OSError:
                    pass

    def _build_index(self) -> None:
        cached_files = self._load_cache()
        new_cached_files: Dict[str, dict] = {}
        dirty = False

        for d in self.dirs:
            if not os.path.isdir(d):
                continue
            try:
                entries = sorted(os.scandir(d), key=lambda e: e.name)
            except OSError:
                continue

            for entry in entries:
                if not entry.name.endswith(".log"):
                    continue
                if not _FILENAME_RE.search(entry.name):
                    continue

                path = entry.path
                try:
                    st = entry.stat()
                except OSError:
                    continue

                sig = [st.st_size, st.st_mtime_ns]
                cached_entry = cached_files.get(path)

                span = None
                if cached_entry and cached_entry.get("sig") == sig:
                    try:
                        span = LaunchSpan(
                            path=path,
                            start=float(cached_entry["start"]),
                            end=float(cached_entry["end"]),
                            emails=set(cached_entry.get("emails") or []),
                            conversations=set(cached_entry.get("conversations") or []),
                            auth_ts=float(cached_entry["auth_ts"]) if cached_entry.get("auth_ts") is not None else None,
                            auth_events=[(float(ev[0]), str(ev[1]), str(ev[2])) for ev in cached_entry.get("auth_events") or []],
                            refresh_events=[float(ts) for ts in cached_entry.get("refresh_events") or []],
                        )
                        new_cached_files[path] = cached_entry
                    except (KeyError, ValueError, TypeError):
                        span = None

                if span is None:
                    span = parse_log_file(path, known_conversations=self.known_conversations)
                    if span is not None:
                        new_cached_files[path] = {
                            "sig": sig,
                            "start": span.start,
                            "end": span.end,
                            "auth_ts": span.auth_ts,
                            "emails": sorted(span.emails),
                            "conversations": sorted(span.conversations),
                            "auth_events": [[ev[0], ev[1], ev[2]] for ev in span.auth_events],
                            "refresh_events": list(span.refresh_events),
                        }
                        dirty = True

                if span is not None:
                    self.spans.append(span)
                    if span.conversations:
                        for cid in span.conversations:
                            self._spans_by_conv.setdefault(cid, []).append(span)

        self.spans.sort(key=lambda s: s.start)
        if dirty:
            self._save_cache(new_cached_files)

    def attribute(self, conversation_id: str, ts: float) -> Optional[str]:
        """Attribute a message timestamp to an account email.

        a. launches that used this conversation and whose [start-60s, end+60s] covers ts
           -> if exactly one distinct email, return it;
        b. else all launches whose [start-60s, end+60s] covers ts (regardless of conversation evidence)
           -> if exactly one distinct email among them, return it;
        c. else None (unknown). Never guess between two different emails.
        """
        cid = conversation_id.lower()

        # a. launches that used this conversation and whose [start-60s, end+60s] covers ts
        matches_a = [
            span for span in self._spans_by_conv.get(cid, [])
            if (span.start - 60.0) <= ts <= (span.end + 60.0)
        ]
        if matches_a:
            emails_a = {e for span in matches_a for e in span.emails}
            if len(emails_a) == 1:
                return next(iter(emails_a))
            return None

        # b. else all launch spans covering ts (regardless of conversation evidence)
        matches_b = []
        for span in self.spans:
            if (span.start - 60.0) > ts:
                break
            if ts <= (span.end + 60.0):
                matches_b.append(span)

        if matches_b:
            emails_b = {e for span in matches_b for e in span.emails}
            if len(emails_b) == 1:
                return next(iter(emails_b))
            return None

        # c. else None (unknown)
        return None

    def _slot_write_event(self) -> Optional[Tuple[float, str]]:
        """Validated (written_at, email) from Kanjo's last switch record, if any."""
        from .agy_login import _read_slot_write_record

        record = _read_slot_write_record(self.cache_dir)
        if not record:
            return None
        written_at = record.get("written_at")
        if not isinstance(written_at, (int, float)) or isinstance(written_at, bool):
            return None
        try:
            ts = float(written_at)
        except (ValueError, OverflowError):
            return None
        if not math.isfinite(ts) or ts > time.time() + 60.0:
            return None
        raw_email = record.get("email")
        if not isinstance(raw_email, str):
            return None
        email = raw_email.strip().lower()
        if not email:
            return None
        seen = {em.lower() for span in self.spans for em in span.emails}
        if email not in seen:
            return None
        return (ts, email)

    def get_current_account(self) -> Optional[str]:
        """Active email at the most recent slot-writing event (login, refresh,
        or a recorded Kanjo switch) across all files; else the latest auth
        event of any kind. Never pick between two emails at the same instant."""
        switch_event = self._slot_write_event()

        # Slot-writing events: in-session logins, token refreshes, and switches.
        slot_events: List[Tuple[float, str]] = []
        for span in self.spans:
            for ts, email, via in span.auth_events:
                if via == "login":
                    slot_events.append((ts, email.lower()))
            for ts in span.refresh_events:
                em = span.active_email_at(ts)
                if em:
                    slot_events.append((ts, em.lower()))
        if slot_events:
            if switch_event is not None:
                slot_events.append(switch_event)
            return self._latest_unique_email(slot_events)

        # Fall back to the latest auth event of any kind (e.g. keyring-only).
        auth_all: List[Tuple[float, str]] = []
        for span in self.spans:
            for ts, email, _via in span.auth_events:
                auth_all.append((ts, email.lower()))
        if switch_event is not None:
            auth_all.append(switch_event)
        return self._latest_unique_email(auth_all)

    @staticmethod
    def _latest_unique_email(events: List[Tuple[float, str]]) -> Optional[str]:
        if not events:
            return None
        max_ts = max(ts for ts, _e in events)
        emails = {e for ts, e in events if ts == max_ts}
        if len(emails) == 1:
            return next(iter(emails))
        return None


# ---- desktop app login record (rule 3) ---------------------------------------
APP_LOGIN_KEY = "agy.onboarding.lastLoginUsername"
APP_LOGINS_FILE = "antigravity-app-logins.jsonl"
APP_RECORD_INTERVAL = 3600.0     # same email: at most one new line per hour
APP_TRAILING_WINDOW = 7200.0     # after the last record: its email for two hours
_APP_STORAGE_MAX_BYTES = 8 * 1024 * 1024
_PLAIN_EMAIL_RE = re.compile(r"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$")


def app_storage_path() -> Optional[str]:
    """The desktop app's ``app_storage.json``. ``KANJO_ANTIGRAVITY_APP_STORAGE``
    overrides it; with ``KANJO_DATA_DIR`` set and no override (tests, throwaway
    data dirs) the real file is never read."""
    explicit = os.environ.get("KANJO_ANTIGRAVITY_APP_STORAGE")
    if explicit:
        return os.path.expanduser(explicit)
    if os.environ.get("KANJO_DATA_DIR"):
        return None
    from . import winsupport
    if winsupport.is_windows():
        return winsupport.join(winsupport.app_data() or "", "Antigravity", "app_storage.json")
    if sys.platform == "darwin":
        return os.path.expanduser(os.path.join("~", "Library", "Application Support",
                                               "Antigravity", "app_storage.json"))
    base = os.environ.get("XDG_CONFIG_HOME") or os.path.expanduser(os.path.join("~", ".config"))
    return os.path.join(base, "Antigravity", "app_storage.json")


def app_logins_path() -> str:
    from .ledger import data_dir
    return os.path.join(data_dir(), APP_LOGINS_FILE)


def normalize_email(raw) -> Optional[str]:
    """Lower-case address, or None when ``raw`` is not a plain email."""
    if not isinstance(raw, str):
        return None
    clean = raw.strip().strip('"').strip().lower()
    return clean if _PLAIN_EMAIL_RE.match(clean) else None


def read_app_login(path: Optional[str] = None) -> Optional[str]:
    """``lastLoginUsername`` from the app's storage file, or None (missing,
    unreadable, not JSON, no such key, not an email). Never raises."""
    path = path if path is not None else app_storage_path()
    if not path:
        return None
    try:
        with open(path, "rb") as handle:
            raw = handle.read(_APP_STORAGE_MAX_BYTES + 1)
        if len(raw) > _APP_STORAGE_MAX_BYTES:
            return None
        data = json.loads(raw.decode("utf-8"))
    except (OSError, ValueError, UnicodeDecodeError):
        return None
    if not isinstance(data, dict):
        return None
    value = data.get(APP_LOGIN_KEY)
    if value is None:
        node = data
        for part in APP_LOGIN_KEY.split("."):
            node = node.get(part) if isinstance(node, dict) else None
        value = node
    return normalize_email(value)


class _Records(list):
    """Sorted ``(ts, email)`` records plus their timestamps for bisection."""

    def __init__(self, rows=()):
        super().__init__(rows)
        self.times = [r[0] for r in self]


def _read_app_records(path: str) -> List[Tuple[float, str]]:
    records: List[Tuple[float, str]] = []
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                try:
                    row = json.loads(line)
                except ValueError:
                    continue
                if not isinstance(row, dict):
                    continue
                ts = row.get("ts")
                email = normalize_email(row.get("email"))
                if isinstance(ts, (int, float)) and not isinstance(ts, bool) and email:
                    records.append((float(ts), email))
    except OSError:
        return []
    records.sort(key=lambda r: r[0])  # stable: same-second lines keep file order
    return records


def _file_sig(path: str) -> Optional[Tuple[int, int]]:
    try:
        st = os.stat(path)
    except OSError:
        return None
    return (st.st_size, st.st_mtime_ns)


# path -> (size/mtime signature, records). Re-read whenever the file changes, so
# attribution always matches what is on disk.
_APP_RECORDS: Dict[str, Tuple[Optional[Tuple[int, int]], List[Tuple[float, str]]]] = {}


def app_login_records(path: Optional[str] = None) -> List[Tuple[float, str]]:
    """Sorted ``(ts, email)`` records of the login record file."""
    path = path or app_logins_path()
    sig = _file_sig(path)
    cached = _APP_RECORDS.get(path)
    if cached is not None and cached[0] == sig:
        return cached[1]
    records = _Records(_read_app_records(path) if sig is not None else [])
    _APP_RECORDS[path] = (sig, records)
    return records


def record_app_login(now: Optional[float] = None, storage_path: Optional[str] = None,
                     record_path: Optional[str] = None) -> bool:
    """Append the app's current login to the record file when it changed or an
    hour has passed. True when a line was written. Never raises."""
    try:
        email = read_app_login(storage_path)
        if not email:
            return False
        path = record_path or app_logins_path()
        now = time.time() if now is None else float(now)
        _APP_RECORDS.pop(path, None)
        records = _read_app_records(path)
        if records:
            last_ts, last_email = records[-1]
            if last_email == email and now - last_ts < APP_RECORD_INTERVAL:
                return False
        os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
        line = json.dumps({"ts": int(now), "email": email}, separators=(",", ":")) + "\n"
        fd = os.open(path, os.O_WRONLY | os.O_APPEND | os.O_CREAT, 0o600)
        try:
            os.write(fd, line.encode("utf-8"))
        finally:
            os.close(fd)
        try:
            if os.stat(path).st_mode & 0o077:
                os.chmod(path, 0o600)
        except OSError:
            pass
        _APP_RECORDS.pop(path, None)
        return True
    except Exception:
        return False


def attribute_app(ts: float, records: Optional[List[Tuple[float, str]]] = None) -> Optional[str]:
    """Rule 3: the email of the records around ``ts`` when they agree, the last
    record's email up to two hours after it, else None."""
    recs = app_login_records() if records is None else records
    if not recs:
        return None
    times = getattr(recs, "times", None)
    if times is None:
        times = [r[0] for r in recs]
    i = bisect.bisect_right(times, ts)       # recs[:i] have ts <= t
    before = recs[i - 1] if i > 0 else None
    j = bisect.bisect_left(times, ts)        # recs[j:] have ts >= t
    after = recs[j] if j < len(recs) else None
    if before is None:
        return None
    if after is None:
        return before[1] if ts - before[0] <= APP_TRAILING_WINDOW else None
    return before[1] if before[1] == after[1] else None


def attribute_message(conversation_id: str, ts: float, source: Optional[str]) -> Optional[str]:
    """Account of one message: rule 3 for app sessions, rules a-c otherwise."""
    if source == "app":
        return attribute_app(ts)
    return get_account_index().attribute(conversation_id, ts)


def apply_accounts(session: Session, keep_known: bool = False) -> None:
    """Fill in ``session.source`` if missing and re-attribute every message.
    ``keep_known`` keeps an agy message's stored account when the logs no
    longer say anything (ledger rows whose logs are gone). App messages always
    follow the login record, so an account an older build guessed from the CLI
    logs is dropped."""
    from .sources.antigravity import session_source
    source = session_source(session)
    session.source = source
    records = app_login_records() if source == "app" else None
    for m in session.messages:
        if records is not None:
            acc = attribute_app(m.ts, records)
        else:
            acc = get_account_index().attribute(session.id, m.ts)
        if acc is None and keep_known and source != "app":
            acc = m.account
        m.account = acc


def follow_parents(sessions: Iterable[Session]) -> None:
    """Sub-agent conversations take their parent's source (and are
    re-attributed when that changes it)."""
    from .sources.antigravity import session_source
    sessions = [s for s in sessions if s.agent == "antigravity"]
    parents = {s.id: session_source(s) for s in sessions if not s.subagent_of}
    for s in sessions:
        if not s.subagent_of:
            continue
        want = parents.get(s.subagent_of)
        if want is None or want == session_source(s):
            continue
        s.source = want
        try:
            apply_accounts(s)
        except Exception:
            pass


def list_accounts(sessions: Iterable[Session]) -> List[dict]:
    """Aggregate Antigravity sessions/messages by account.

    Returns rows with: account, messages, tokens, total_tokens, first_seen, last_seen,
    with an "unknown" row always placed at the end.
    """
    stats: Dict[str, dict] = {}
    for s in sessions:
        if s.agent != "antigravity":
            continue
        for m in s.messages:
            acc = m.account.lower() if m.account else "unknown"
            if acc not in stats:
                stats[acc] = {
                    "account": acc,
                    "messages": 0,
                    "tokens": 0,
                    "first_seen": None,
                    "last_seen": None,
                }
            entry = stats[acc]
            entry["messages"] += 1
            tok = m.input + m.output + m.cache_read + m.cache_write
            entry["tokens"] += tok
            if entry["first_seen"] is None or m.ts < entry["first_seen"]:
                entry["first_seen"] = m.ts
            if entry["last_seen"] is None or m.ts > entry["last_seen"]:
                entry["last_seen"] = m.ts

    # Ensure "unknown" is present even if 0 messages
    if "unknown" not in stats:
        stats["unknown"] = {
            "account": "unknown",
            "messages": 0,
            "tokens": 0,
            "first_seen": None,
            "last_seen": None,
        }

    known_rows = [stats[k] for k in sorted(stats.keys()) if k != "unknown"]
    known_rows.sort(key=lambda r: (-r["messages"], r["account"]))
    all_rows = known_rows + [stats["unknown"]]

    out = []
    for r in all_rows:
        out.append({
            "account": r["account"],
            "messages": r["messages"],
            "tokens": r["tokens"],
            "total_tokens": r["tokens"],
            "first_seen": iso_utc(r["first_seen"]) if r["first_seen"] is not None else None,
            "last_seen": iso_utc(r["last_seen"]) if r["last_seen"] is not None else None,
        })
    return out


_INDEX: Optional[AntigravityAccountIndex] = None


def get_account_index(log_dirs: Optional[List[str]] = None, cache_dir: Optional[str] = None,
                      force_refresh: bool = False,
                      known_conversations: Optional[Set[str]] = None) -> AntigravityAccountIndex:
    """Retrieve or create the process-level Antigravity account index."""
    global _INDEX
    if _INDEX is None or force_refresh or log_dirs is not None:
        _INDEX = AntigravityAccountIndex(dirs=log_dirs, cache_dir=cache_dir,
                                         known_conversations=known_conversations)
    return _INDEX


def reset_account_index() -> None:
    """Reset the process-level account index (useful for tests)."""
    global _INDEX
    _INDEX = None
    _APP_RECORDS.clear()


def attribute(conversation_id: str, ts: float) -> Optional[str]:
    """Module-level attribution helper using the process-level index."""
    return get_account_index().attribute(conversation_id, ts)


def _normalize_account_email(raw: Optional[str]) -> Optional[str]:
    if not isinstance(raw, str):
        return None
    clean = raw.strip().lower()
    if not clean or clean in ("unknown", "unattributed"):
        return None
    return clean


def compute_antigravity_by_day(
    sessions: Iterable[Session],
    tz_name: Optional[str] = None,
    prices=None,
) -> List[dict]:
    """Aggregate all de-duplicated Antigravity messages by local day and account email."""
    from .pricing import default_book

    tz = local_zone(tz_name or local_timezone_name())
    prices = prices or default_book()
    groups: Dict[Tuple[str, Optional[str]], dict] = {}

    for s in sessions:
        if s.agent != "antigravity":
            continue
        for m in s.messages:
            day = datetime.fromtimestamp(m.ts, tz=tz).date().isoformat()
            email = _normalize_account_email(m.account)
            tok = (m.input or 0) + (m.output or 0) + (m.cache_read or 0) + (m.cache_write or 0)
            cost, _ = prices.cost(
                m.model, "antigravity",
                m.input or 0, m.output or 0,
                m.cache_read or 0, m.cache_write or 0,
                m.cache_write_1h or 0,
            )
            key = (day, email)
            entry = groups.get(key)
            if entry is None:
                entry = {"tokens": 0, "cost_usd": 0.0, "messages": 0}
                groups[key] = entry
            entry["tokens"] += tok
            entry["cost_usd"] += cost
            entry["messages"] += 1

    rows = [
        {
            "day": day,
            "email": email,
            "tokens": st["tokens"],
            "cost_usd": round(st["cost_usd"], 4),
            "messages": st["messages"],
        }
        for (day, email), st in groups.items()
    ]
    rows.sort(key=lambda r: (r["day"], r["email"] is None, r["email"] or ""))
    return rows


def compute_antigravity_accounts_window(
    sessions: Iterable[Session],
    doc: dict,
    now: Optional[datetime] = None,
    prices=None,
    current_account: Optional[str] = None
) -> dict:
    """Aggregate Antigravity sessions/messages for the current quota window.

    Window is Antigravity weekly quota window start, else billing cycle start,
    else now - 7 days. Returns dict matching schema:
    {
        "window_start": ISO,
        "window_kind": "quota_week"|"billing_cycle"|"last_7_days",
        "current": email|null,
        "accounts": [{"email", "tokens", "cost_usd", "messages", "last_seen", "saved_login"}],
        "unknown": {"tokens", "cost_usd"}
    }
    """
    from .tui.model import get_tz, ensure_aware, get_accounts_window
    from .pricing import default_book
    from .export import dedupe

    doc = doc or {}
    tz = get_tz(doc)
    now = ensure_aware(now, tz) or datetime.now(tz)
    qw = doc.get("quota_windows") or {}
    subs = doc.get("subscriptions") or {}
    window_start_dt, kind, _ = get_accounts_window(qw, subs, now=now, tz_name=doc.get("timezone"))
    if kind == "last_7d":
        kind = "last_7_days"
    window_start_ts = window_start_dt.timestamp()

    prices = prices or default_book()
    deduped = dedupe(sessions)

    stats: Dict[str, dict] = {}
    unknown_tokens = 0
    unknown_cost = 0.0

    for s in deduped:
        if s.agent != "antigravity":
            continue
        for m in s.messages:
            if m.ts < window_start_ts:
                continue
            tok = (m.input or 0) + (m.output or 0) + (m.cache_read or 0) + (m.cache_write or 0)
            cost, _ = prices.cost(
                m.model, "antigravity",
                m.input or 0, m.output or 0,
                m.cache_read or 0, m.cache_write or 0,
                m.cache_write_1h or 0
            )
            acc = m.account.strip() if m.account else ""
            if not acc or acc.lower() in ("unknown", "unattributed"):
                unknown_tokens += tok
                unknown_cost += cost
            else:
                acc_key = acc.lower()
                if acc_key not in stats:
                    stats[acc_key] = {
                        "email": acc,
                        "tokens": 0,
                        "cost_usd": 0.0,
                        "messages": 0,
                        "last_seen": None,
                        "saved_login": None,
                    }
                entry = stats[acc_key]
                entry["tokens"] += tok
                entry["cost_usd"] += cost
                entry["messages"] += 1
                if entry["last_seen"] is None or m.ts > entry["last_seen"]:
                    entry["last_seen"] = m.ts

    known_rows = []
    for k in sorted(stats.keys()):
        r = stats[k]
        ls_iso = None
        if r["last_seen"] is not None:
            ls_iso = datetime.fromtimestamp(r["last_seen"], tz=timezone.utc).isoformat().replace("+00:00", "Z")
        known_rows.append({
            "email": r["email"],
            "tokens": r["tokens"],
            "cost_usd": r["cost_usd"],
            "messages": r["messages"],
            "last_seen": ls_iso,
            "saved_login": r["saved_login"],
        })
    known_rows.sort(key=lambda r: (-r["tokens"], r["email"]))

    ws_utc = window_start_dt.astimezone(timezone.utc)
    ws_iso = ws_utc.isoformat().replace("+00:00", "Z")

    by_day = compute_antigravity_by_day(deduped, tz_name=doc.get("timezone"), prices=prices)

    return {
        "window_start": ws_iso,
        "window_kind": kind,
        "current": current_account,
        "accounts": known_rows,
        "by_day": by_day,
        "unknown": {
            "tokens": unknown_tokens,
            "cost_usd": unknown_cost,
        }
    }
