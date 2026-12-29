"""Common session model and helpers shared by the log parsers."""

from __future__ import annotations

import contextlib
import json
import os
import posixpath
import re
import shutil
import sqlite3
import sys
import tempfile
import time
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone, tzinfo
from functools import lru_cache
from typing import Dict, Iterable, List, Optional

from .. import winsupport, wsl

AGENT_LABELS = {
    "claude": "Claude Code",
    "antigravity": "Antigravity",
    "codex": "Codex CLI",
    "grok": "Grok CLI",
    "qwen": "Qwen Code",
    "commandcode": "Command Code",
    "minimax": "MiniMax",
    "opencode": "OpenCode",
    "copilot": "Copilot CLI",
    "pi": "Pi",
    "workbuddy": "WorkBuddy",
    "workbuddy_ai": "WorkBuddy Intl.",
    "qwenwork": "QwenWork",
    "grok_bot": "Grok Bot",
    "qoderwork": "QoderWork",
    "qodercli": "Qoder CLI",
    "qodercli_cn": "Qoder CN",
    "zcode": "ZCode",
    "kimicode": "Kimi Code",
    "musecode": "Muse Code",
    "codebuddy": "CodeBuddy",
    "qoder_ide": "Qoder IDE",
    "hermes": "Hermes",
    "openclaw": "OpenClaw",
    "devin": "Devin",
    "mimocode": "MiMo Code",
    "prime_agent": "Prime Agent",
    "omp": "OMP",
    "deepseek_harness": "DeepSeek Harness",
    "trae": "Trae",
    "trae_cn": "Trae CN",
}

# Session-level labels for agents with more than one front end. The agent key
# (and every agent-level total) stays the same; only session rows differ.
SOURCE_LABELS = {
    ("antigravity", "app"): "Antigravity App",
    ("antigravity", "agy"): "agy",
}
# Source assumed for sessions that carry none (ledger rows written before sources existed).
DEFAULT_SOURCES = {"antigravity": "agy"}


def session_label(agent: str, source: Optional[str] = None) -> str:
    """Display label of one session: the source's label, else the agent's."""
    src = source or DEFAULT_SOURCES.get(agent)
    if src and (agent, src) in SOURCE_LABELS:
        return SOURCE_LABELS[(agent, src)]
    return AGENT_LABELS.get(agent, agent)


@dataclass
class Message:
    """One billed model response."""
    ts: float                      # epoch seconds (UTC)
    model: str
    input: int = 0                 # non-cached input
    output: int = 0                # includes thinking
    cache_read: int = 0
    cache_write: int = 0
    cache_write_1h: int = 0        # part of cache_write written with 1h TTL (Claude)
    thinking: int = 0              # subset of output
    cwd: Optional[str] = None
    branch: Optional[str] = None
    key: Optional[str] = None      # global de-duplication key
    account: Optional[str] = None
    gen_s: Optional[float] = None
    ttft_s: Optional[float] = None
    # credits charged for this response by agents that bill in credits instead of
    # tokens (Qoder, WorkBuddy, Trae). 0.0 for token-billed agents.
    credits: float = 0.0


@dataclass
class Session:
    id: str
    agent: str
    file: str
    started: Optional[float] = None
    ended: Optional[float] = None
    # when this session itself began (first timestamp in file order, or the
    # agent's own creation time). Forks copy older messages, so ``started``
    # alone cannot tell the original from the copy.
    origin_ts: Optional[float] = None
    cwd: Optional[str] = None
    branch: Optional[str] = None
    messages: List[Message] = field(default_factory=list)
    # one entry per tool call: the unique absolute paths that call touched
    tool_paths: List[List[str]] = field(default_factory=list)
    subagent_of: Optional[str] = None
    title: Optional[str] = None
    # extra context paths (all message cwds, workspace roots) for the cwd /
    # scratchpad fallbacks; cwd counts weight the fallback choice
    cwd_counts: Dict[str, int] = field(default_factory=dict)
    # path -> git remote URL recorded by the agent itself
    remote_hints: Dict[str, str] = field(default_factory=dict)
    # front end that wrote the session when an agent has several (Antigravity:
    # "app" or "agy"); None for every other agent
    source: Optional[str] = None

    def note_time(self, ts: Optional[float]) -> None:
        if ts is None:
            return
        if self.started is None or ts < self.started:
            self.started = ts
        if self.ended is None or ts > self.ended:
            self.ended = ts

    def note_cwd(self, cwd: Optional[str], weight: int = 1) -> None:
        if cwd and isinstance(cwd, str):
            self.cwd_counts[cwd] = self.cwd_counts.get(cwd, 0) + weight
            if self.cwd is None:
                self.cwd = cwd


# More than any single response (or any session an agent logs as one total) can use.
MAX_COUNT = 10 ** 12
# 1970 (the time of a response whose log has none) to 2100. Python cannot turn every
# number outside it into a date.
_MIN_TIME, _MAX_TIME = 0, 4102444800
_SURROGATE = re.compile("[\ud800-\udfff]")


def drop_impossible_numbers(session: Session) -> None:
    """Set counts no response can have to 0 (timings to None) and drop responses without a real date.

    A damaged log line can hold any number. A count of 19 digits does not fit the apps'
    64-bit integers, NaN or Infinity is not JSON, and an impossible time has no day to be
    counted under: each would cost the whole report, not just this session.
    """
    dated = True
    for m in session.messages:
        if (m.input > MAX_COUNT or m.output > MAX_COUNT or m.cache_read > MAX_COUNT or m.cache_write > MAX_COUNT
                or m.cache_write_1h > MAX_COUNT or m.thinking > MAX_COUNT):
            for name in ("input", "output", "cache_read", "cache_write", "cache_write_1h", "thinking"):
                if getattr(m, name) > MAX_COUNT:
                    setattr(m, name, 0)
            m.cache_write_1h = min(m.cache_write_1h, m.cache_write)
            m.thinking = min(m.thinking, m.output)
        # Written so that NaN, which fails every comparison, is caught too.
        if not -MAX_COUNT < m.credits < MAX_COUNT:
            m.credits = 0.0
        if m.gen_s is not None and not 0 <= m.gen_s < MAX_COUNT:
            m.gen_s = None
        if m.ttft_s is not None and not 0 <= m.ttft_s < MAX_COUNT:
            m.ttft_s = None
        if not _MIN_TIME <= m.ts < _MAX_TIME:
            dated = False
    if not dated:
        session.messages = [m for m in session.messages if _MIN_TIME <= m.ts < _MAX_TIME]
    times = None
    for name, pick in (("started", min), ("ended", max), ("origin_ts", None)):
        value = getattr(session, name)
        if value is not None and not _MIN_TIME <= value < _MAX_TIME:
            times = times or [m.ts for m in session.messages]
            setattr(session, name, pick(times) if pick and times else None)


def valid_text(value) -> Optional[str]:
    """``value`` with lone surrogates replaced; ``None`` when it is not text."""
    if not isinstance(value, str):
        return None
    return value if value.isascii() else _SURROGATE.sub("\ufffd", value)


def repair_text(session: Session) -> None:
    """Make every text of a session one that can be written to a file.

    JSON can escape half a character, UTF-8 cannot hold one, and an agent that cuts a text
    to a length can cut an emoji in half. One such title would otherwise make every write
    of the ledger, the cache and the report fail. A value that is not text counts as missing.
    """
    session.id = valid_text(session.id) or valid_text(str(session.id))
    for name in ("cwd", "branch", "subagent_of", "title"):
        setattr(session, name, valid_text(getattr(session, name)))
    for m in session.messages:
        m.model = valid_text(m.model) or "unknown"
        for name in ("cwd", "branch", "key", "account"):
            value = getattr(m, name)
            if value is not None:
                setattr(m, name, valid_text(value))
    session.tool_paths = [[p for p in map(valid_text, call) if p] for call in session.tool_paths]
    session.cwd_counts = {valid_text(path): n for path, n in session.cwd_counts.items() if valid_text(path)}
    session.remote_hints = {valid_text(path): valid_text(url) for path, url in session.remote_hints.items()
                            if valid_text(path) and valid_text(url)}


class ParseError(Exception):
    """The file is not in a format this parser understands."""


def token_count(value) -> int:
    """A token count from a log: never negative, and 0 for anything that is not a number.

    One odd field must cost that field, not the whole session.
    """
    if isinstance(value, bool):
        return 0
    try:
        return max(int(value or 0), 0)
    except (TypeError, ValueError, OverflowError):
        return 0


def text_or_none(value) -> Optional[str]:
    """``value`` when it is a non-empty string, else ``None``."""
    return value if isinstance(value, str) and value else None


def epoch_seconds(value) -> Optional[float]:
    """Epoch seconds from seconds, milliseconds, microseconds or an ISO 8601 string.

    ``None`` for anything else, including times no calendar date exists for.
    """
    if isinstance(value, str):
        try:
            value = float(value)
        except ValueError:
            return parse_iso(value.strip())
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    if value > 1e11:
        value = value / 1000 if value <= 1e14 else value / 1e6 if value <= 1e17 else 0
    return float(value) if value > 0 else None


def parse_iso(ts) -> Optional[float]:
    if not ts or not isinstance(ts, str):
        return None
    return _parse_iso_string(ts)


@lru_cache(maxsize=16384)
def _parse_iso_string(ts: str) -> Optional[float]:
    s = ts.strip()
    # The usual UTC timestamps need no fractional-second truncation.
    if (len(s) in (20, 24, 27) and s[4:5] == "-" and s[7:8] == "-"
            and s[10:11] == "T" and s[13:14] == ":" and s[16:17] == ":"
            and s.endswith("Z") and (len(s) == 20 or s[19:20] == ".")):
        try:
            return datetime.fromisoformat(s[:-1] + "+00:00").timestamp()
        except ValueError:
            return None
    if s.endswith("Z"):
        s = s[:-1] + "+00:00"
    # Python 3.9/3.10 fromisoformat accepts exactly 3 or 6 fractional digits
    m = re.match(r"^(.*?\.)(\d+)(.*)$", s)
    if m:
        s = m.group(1) + (m.group(2) + "000000")[:6] + m.group(3)
    # ... and only "+HH:MM" offsets, not "+HHMM"
    if "T" in s or " " in s:
        s = re.sub(r"([+-]\d{2})(\d{2})$", r"\1:\2", s)
    try:
        dt = datetime.fromisoformat(s)
    except ValueError:
        return None
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    return dt.timestamp()


def iso_utc(ts: Optional[float]) -> Optional[str]:
    if ts is None:
        return None
    return datetime.fromtimestamp(ts, timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def local_day(ts: float) -> str:
    return datetime.fromtimestamp(ts).strftime("%Y-%m-%d")


# Zones whose offset is always zero. They need no tz database, so they are valid
# even where ``zoneinfo`` cannot load anything (Windows without the tzdata package).
_UTC_ZONE_BASENAMES = frozenset({"UTC", "UCT", "Universal", "Zulu", "GMT", "GMT0", "GMT+0", "GMT-0", "Greenwich"})


def is_utc_zone_name(name: Optional[str]) -> bool:
    """True for a zone name that is UTC (``UTC``, ``Etc/UTC``, ``GMT``, ...)."""
    if not name:
        return False
    base_name = name.strip()
    if base_name.startswith("Etc/"):
        base_name = base_name[len("Etc/"):]
    return base_name in _UTC_ZONE_BASENAMES


def local_timezone_name() -> str:
    """Resolve the local IANA zone, falling back to the current UTC offset."""
    tz = os.environ.get("TZ", "").lstrip(":")
    if tz and "/" in tz and not tz.startswith("/"):
        return tz
    if tz and is_utc_zone_name(tz):
        return tz
    if winsupport.is_windows():
        if not os.environ.get("TZ"):
            name = _windows_timezone_name()
            if name:
                return name
        _warn_fixed_offset()
        return offset_timezone_name()
    if "TZ" in os.environ and not tz.startswith("/"):
        if not tz:
            return "UTC"
        try:
            from zoneinfo import ZoneInfo
            ZoneInfo(tz)
            return tz
        except (ValueError, KeyError):
            _warn_fixed_offset()
            return offset_timezone_name()
    candidates = [tz] if tz.startswith("/") else []
    candidates.append("/etc/localtime")
    for link in candidates:
        try:
            target = os.path.realpath(link)
        except OSError:
            continue
        marker = "zoneinfo/"
        if marker in target:
            return target.split(marker, 1)[1]
    try:
        with open("/etc/timezone", "r", encoding="utf-8") as handle:
            name = handle.read().strip()
            if name:
                return name
    except OSError:
        pass
    _warn_fixed_offset()
    return offset_timezone_name()


def _windows_timezone_name() -> Optional[str]:
    """Look up the Windows system zone without relying on the current offset."""
    try:
        import winreg
        from ..windows_timezones import WINDOWS_TO_IANA

        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,
                            r"SYSTEM\CurrentControlSet\Control\TimeZoneInformation") as key:
            name, _ = winreg.QueryValueEx(key, "TimeZoneKeyName")
        return WINDOWS_TO_IANA.get(name) if isinstance(name, str) else None
    except (ImportError, OSError):
        return None


_fixed_offset_warned = False


def _warn_fixed_offset():
    global _fixed_offset_warned
    if not _fixed_offset_warned:
        _fixed_offset_warned = True
        print("kanjo: warning: using a fixed timezone offset; daylight saving time may be incorrect", file=sys.stderr)


def offset_timezone_name() -> str:
    """The current UTC offset as a fixed zone name (``Etc/GMT+5`` or ``UTC``)."""
    offset = datetime.now().astimezone().utcoffset()
    if not offset:
        return "UTC"
    # no IANA name available: Etc/GMT zones have inverted signs
    hours = int(offset.total_seconds() // 3600)
    return "Etc/GMT%+d" % (-hours) if offset.total_seconds() % 3600 == 0 else "UTC"


def fixed_offset_tz(name: Optional[str]):
    """A fixed-offset tzinfo for ``UTC`` or an ``Etc/GMT±N`` name, without the tz database.

    Any other name returns None: the machine's current offset is not that zone's offset.
    """
    if is_utc_zone_name(name):
        return timezone.utc
    if name:
        m = re.match(r"^Etc/GMT([+-])(\d{1,2})$", name.strip())
        if m:
            hours = int(m.group(2))
            if m.group(1) == "+":
                hours = -hours  # Etc/GMT+5 is UTC-5
            return timezone(timedelta(hours=hours))
    return None


def _os_offset(ts: float) -> timedelta:
    """The OS local UTC offset at the instant ``ts`` (DST-aware, no tz database needed)."""
    try:
        return timedelta(seconds=time.localtime(ts).tm_gmtoff or 0)
    except (OverflowError, OSError, ValueError, TypeError):
        return datetime.now().astimezone().utcoffset() or timedelta(0)


class _MachineZone(tzinfo):
    """The machine's own zone, read from the OS per instant so DST follows the calendar.

    Only used when the tz database is missing. A wall-clock time's offset is taken at the
    instant it implies, checked twice: exact except in the hour around a transition.
    """

    def utcoffset(self, dt):
        if dt is None:
            return None
        guess = dt.replace(tzinfo=timezone.utc).timestamp()
        first = _os_offset(guess)
        return _os_offset(guess - first.total_seconds())

    def dst(self, dt):
        return None

    def tzname(self, dt):
        return None

    def fromutc(self, dt):
        ts = dt.replace(tzinfo=timezone.utc).timestamp()
        return (dt.replace(tzinfo=None) + _os_offset(ts)).replace(tzinfo=self)


def local_zone(name: Optional[str] = None):
    """tzinfo for ``name`` (default: the local zone).

    Without the IANA database (for example Windows without the ``tzdata`` package):
    ``UTC`` and ``Etc/GMT±N`` stay exact; the machine's own zone follows the OS clock per
    instant; any other zone is UTC with a warning, never the machine's current offset.
    """
    zone_name = name or local_timezone_name()
    if is_utc_zone_name(zone_name):
        # Exact without the database: no fallback, so no warning.
        return timezone.utc
    try:
        from zoneinfo import ZoneInfo
        return ZoneInfo(zone_name)
    except Exception:
        fixed = fixed_offset_tz(zone_name)
        if fixed is not None:
            return fixed
        if zone_name == local_timezone_name():
            return _MachineZone()
        _warn_fixed_offset()
        return timezone.utc


def _is_cjk(ch: str) -> bool:
    code = ord(ch)
    return (
        0x4E00 <= code <= 0x9FFF
        or 0x3400 <= code <= 0x4DBF
        or 0x20000 <= code <= 0x2A6DF
        or 0xF900 <= code <= 0xFAFF
        or 0x3040 <= code <= 0x309F
        or 0x30A0 <= code <= 0x30FF
        or 0xAC00 <= code <= 0xD7AF
    )


def _is_only_path(s: str) -> bool:
    t = s.strip().strip("\"'()[]{}").rstrip("…").rstrip(".")
    if not t:
        return True
    if re.match(r"^/(?:goal|plan|browser|compact|schedule|learn|boost|teamwork|grill-me)\b", t, re.I):
        return False
    if t.startswith(("http://", "https://", "git@", "ssh://")):
        return " " not in t
    if t.startswith(("~/", "./", "../")) or re.match(r"^[A-Za-z]:[/\\]", t):
        return " " not in t
    if t.startswith("/"):
        if " " not in t and "/" in t[1:]:
            return True
    return False


_PATH_RE = re.compile(r"(?:~|/|[A-Za-z]:[/\\])[^\s\"';|&<>(){}$,]*")
_ABBREVIATIONS = {"e.g", "i.e", "etc", "vs", "dr", "mr", "mrs", "ms"}
_TASK_SLASH_COMMANDS = {"goal", "plan", "task", "boost", "learn"}

_TAG_NAMES = {
    "environment_context", "recommended_plugins", "collaboration_mode",
    "permissions", "skills_instructions", "apps_instructions",
    "plugins_instructions", "app-context", "multi_agent_mode",
    "codex_internal_context", "local-command-caveat", "local-command-stdout",
    "task-notification", "command_output", "command-name", "command-message",
    "status", "output-file", "task-id", "tool-use-id", "summary",
    "transcript_delta", "source", "tags", "context", "cwd", "shell",
    "current_date", "timezone",
}


def _is_tag_line(line: str) -> bool:
    line = line.strip()
    if not line.startswith("<") or not line.endswith(">"):
        return False
    if re.fullmatch(r"(?:</?[A-Za-z0-9_-]+(?:\s+[^>]*)?>\s*)+", line):
        return True
    m = re.match(r"^<([A-Za-z0-9_-]+)(?:\s+[^>]*)?>.*</\1>$", line)
    if m and m.group(1).lower() in _TAG_NAMES:
        return True
    return False


def _is_git_diff_line(line: str) -> bool:
    s = line.strip()
    if re.match(r"^:\d{6}\s+\d{6}\b", s):
        return True
    if s.startswith(("diff --git ", "index ", "--- ", "+++ ", "@@ ")) or s.startswith("*** Begin Patch"):
        return True
    return False


def _is_json_or_mostly_punctuation(line: str) -> bool:
    s = line.strip()
    if (s.startswith("{") and s.endswith("}")) or (s.startswith("[") and s.endswith("]")):
        try:
            parsed = json.loads(s)
            if isinstance(parsed, (dict, list)):
                return True
        except Exception:
            pass
    chars = [c for c in s if not c.isspace()]
    if not chars:
        return True
    alnum = sum(1 for c in chars if c.isalnum() or _is_cjk(c))
    if alnum == 0 or (alnum / len(chars) < 0.3):
        return True
    return False


def _is_lead_in_colon_line(line: str) -> bool:
    s = line.strip()
    if s.endswith(":") or s.endswith("："):
        words = s.split()
        if len(words) < 6:
            return True
    return False


def _is_work_instruction_or_mostly_path(line: str) -> bool:
    s = line.strip()
    if re.match(r"^\s*#*\s*(?:work\s+only|only\s+modify|you\s+are\s+working)\b", s, re.I):
        return True
    if "/" in s or "~" in s or "\\" in s:
        remainder = _PATH_RE.sub("", s)
        words = re.findall(r"\w+", remainder)
        if len(words) <= 2:
            return True
    return False


def _is_slash_command_only(text: str) -> bool:
    s = text.strip()
    m = re.match(r"^/([a-zA-Z0-9_-]+)(?:\s+(.*))?$", s)
    if not m:
        return False
    cmd = m.group(1).lower()
    args = (m.group(2) or "").strip()
    if cmd in _TASK_SLASH_COMMANDS:
        return len(args) == 0
    return True


def _find_sentence_end(text: str) -> Optional[int]:
    cjk_matches = [m.end() for m in re.finditer(r"[。！？]", text)]
    eng_ends = []
    for m in re.finditer(r"([.!?])(?=[\s\"'«»“”\)]|$)", text):
        dot_idx = m.start(1)
        if dot_idx > 0 and text[dot_idx - 1] in ".!?":
            continue
        if dot_idx > 0 and text[dot_idx - 1].isdigit() and dot_idx + 1 < len(text) and text[dot_idx + 1].isdigit():
            continue
        prefix = text[:dot_idx]
        last_word = re.search(r"([A-Za-z]+)$", prefix)
        if last_word and last_word.group(1).lower() in _ABBREVIATIONS:
            continue
        end_idx = m.end(1)
        while end_idx < len(text) and text[end_idx] in "\"'«»“”)]}":
            end_idx += 1
        eng_ends.append(end_idx)

    candidates = cjk_matches + eng_ends
    if not candidates:
        return None
    return min(candidates)


def clean_title(text) -> Optional[str]:
    """Pure title cleaner used by all session parsers.

    Strips markdown heading markers and leading 'Task:' / 'TASK:' / '任务：',
    drops lines that are only metadata (Worktree:, Branch:, Base commit:,
    paths, code fences, <tags>), collapses whitespace, cuts at the first
    sentence end or ~80 chars on a word/character boundary (CJK-aware) with '…'.
    Never returns a title that is only a path.
    """
    if not isinstance(text, str):
        return None
    if "<source>transcript_tail_flush</source>" in text:
        return None
    if re.match(r"^#*\s*AGENTS\.md\b", text.strip(), re.I):
        return None

    # Skip whole-message JSON or slash-command-only
    trimmed = text.strip()
    if _is_slash_command_only(trimmed):
        return None
    if (trimmed.startswith("{") and trimmed.endswith("}")) or (trimmed.startswith("[") and trimmed.endswith("]")):
        try:
            parsed = json.loads(trimmed)
            if isinstance(parsed, (dict, list)):
                return None
        except Exception:
            pass

    m_in = re.search(r"<input>(.*?)</input>", text, re.DOTALL | re.I)
    if m_in and m_in.group(1).strip():
        text = m_in.group(1).strip()
        if _is_slash_command_only(text.strip()):
            return None

    lines = text.splitlines()
    candidate = None
    in_code = False
    in_tag = None
    for line in lines:
        line = line.strip()
        if not line:
            continue
        if line.startswith("```") or line.startswith("~~~"):
            in_code = not in_code
            continue
        if in_code:
            continue
        if in_tag:
            if f"</{in_tag}>" in line:
                in_tag = None
            continue
        m_start = re.match(r"^<([A-Za-z0-9_-]+)(?:\s+[^>]*)?>", line)
        if m_start:
            tag = m_start.group(1).lower()
            if tag in _TAG_NAMES:
                if f"</{tag}>" not in line:
                    in_tag = tag
                continue
        if _is_tag_line(line):
            continue
        if _is_git_diff_line(line):
            continue
        if _is_json_or_mostly_punctuation(line):
            continue
        if _is_work_instruction_or_mostly_path(line):
            continue
        if _is_lead_in_colon_line(line):
            continue
        if _is_slash_command_only(line):
            continue
        if re.match(r"^#*\s*(?:Files (?:pasted|mentioned) by the user|已粘贴的文本)\b", line, re.I):
            continue
        if "This session is being continued from a previous conversation" in line:
            continue
        if re.match(r"^(?:Summary|Overview|Context)\s*:\s*$", line, re.I):
            continue
        if re.match(r"^(\d+\.|\*|-)?\s*(primary request|overview|context|intent|goals?)\b", line, re.I):
            continue
        if re.match(r"^#*\s*My request\s*:\s*$", line, re.I):
            continue
        if "AGENTS.md" in line:
            continue

        if re.match(r"^(?:worktree|branch|base commit|workspace)\s*:", line, re.I):
            remainder = re.sub(r"(?:worktree|branch|base commit|workspace)\s*:\s*\S+", "", line, flags=re.I).strip()
            if not remainder or _is_only_path(remainder):
                continue
            line = remainder

        line = re.split(r"(?:\s{2,}|\s+)(?:Worktree|Branch|Base commit):", line, flags=re.I)[0].strip()

        m_pasted = re.match(r"^#*\s*[\"\'“](.+?)[\"\'”]\s*:\s*(?:~|/|\.\w+).*$", line)
        if m_pasted:
            line = m_pasted.group(1)

        while True:
            new_line = re.sub(r"^\s*#{1,6}\s*", "", line)
            new_line = re.sub(r"^(?:task|任务)\s*[:：]\s*", "", new_line, flags=re.I)
            if new_line == line:
                break
            line = new_line

        # Unwrap slash commands with task (e.g. /goal ...)
        m_cmd = re.match(r"^/(?:goal|plan|task|boost|learn)\s+(.+)$", line, re.I)
        if m_cmd:
            line = m_cmd.group(1).strip()

        line = re.sub(r"^\s*(?:[-*]|\d+\.)\s*", "", line)
        line = re.sub(r"^\*\*[^*]+(?:\*\*:|\*\*)\s*", "", line)
        line = line.strip("\"'«»“” ")
        line = re.sub(r"<[^>]+>", "", line).strip()

        if (
            not line
            or _is_only_path(line)
            or _is_lead_in_colon_line(line)
            or _is_work_instruction_or_mostly_path(line)
            or _is_json_or_mostly_punctuation(line)
        ):
            continue

        candidate = line
        break

    if not candidate:
        return None

    text = " ".join(candidate.split())
    if (
        not text
        or _is_only_path(text)
        or _is_lead_in_colon_line(text)
        or _is_json_or_mostly_punctuation(text)
        or _is_work_instruction_or_mostly_path(text)
    ):
        return None

    first_end = _find_sentence_end(text)
    if first_end is not None and first_end <= 80:
        return text[:first_end].strip()

    if len(text) <= 80:
        return text

    limit = 79
    if _is_cjk(text[limit - 1]) or _is_cjk(text[limit]):
        cut_pos = limit
    else:
        pos = limit
        while pos > 40 and text[pos] != " ":
            pos -= 1
        cut_pos = pos if text[pos] == " " else limit

    cut = text[:cut_pos].rstrip(" \t\r\n,;:.-")
    cut = cut.rstrip("….").rstrip()
    return cut + "…"


short_title = clean_title


# ---- path extraction -------------------------------------------------------
# An absolute (or ~/) path in free text. It must start the text or follow a
# separator, so "https://host/x" and "a/b" do not match. Parsing stops at
# whitespace, quotes, semicolons and backticks (ATTRIBUTION.md section 9), and
# at shell operators.
_UNQUOTED_PATH = re.compile(r"""(?<![^\s"'`=(<>|&;,])((?:~|/)[^\s"'`;|&<>(){}$,]*)""")
_QUOTED_PATH = re.compile(r"""(["'])((?:~|/)[^"'\r\n`;]*?)\1""")
# Windows paths in free text: C:\a\b, c:/a/b, \\server\share. Only used on Windows
# (or when the text itself names a drive path), so POSIX extraction is unchanged.
_UNQUOTED_WIN_PATH = re.compile(
    r"""(?<![^\s"'`=(<>|&;,])((?:[A-Za-z]:[\\/]|\\\\|~/)[^\s"'`;|&<>(){}$,]*)""")
_QUOTED_WIN_PATH = re.compile(r"""(")([A-Za-z]:[\\/][^"\r\n`;]*)"|(')([A-Za-z]:[\\/][^'\r\n`;]*)'""")
_TRAILING = ".,:;)]}\\"
_VALID_SECOND_CHAR = set("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._~-")


def _expand_home(p: str, home: str) -> str:
    """``~`` -> ``home`` with the separator style of the home path."""
    if p == "~":
        return home
    rest = p[2:]
    if winsupport.is_windows_path(home):
        parts = [part for part in re.split(r"[\\/]+", rest) if part]
        return winsupport.join(home, *parts) if parts else home
    return home + p[1:]


def _finish(path: str, home: str) -> Optional[str]:
    if "\n" in path or "\r" in path:
        return None
    p = path.rstrip(_TRAILING)
    if "\n" in p or "\r" in p:
        return None
    if p.startswith("~"):
        if not (p == "~" or p.startswith("~/") or p.startswith("~\\")):
            return None
        p = _expand_home(p, home)
    is_win = bool(re.match(r"^(?:[A-Za-z]:[\\/]|\\\\)", p))
    if not (p.startswith("/") or is_win):
        return None
    if p.startswith("/") and (len(p) < 2 or p.startswith("//") or p[1] not in _VALID_SECOND_CHAR):
        return None
    return winsupport.normpath(p)


def _wants_windows_paths(text: str) -> bool:
    """Extract drive/UNC paths too: always on Windows, and for text that names one.

    macOS logs can still contain a Windows command (a session about a Windows
    build), so a ``C:\\...`` or ``\\\\server\\share`` in the text is recognised on
    any host.
    """
    return winsupport.is_windows() or bool(
        re.search(r"""(?:^|[\s"'`=(])(?:[A-Za-z]:[\\/]|\\\\)""", text))


def extract_paths(text: str, home: Optional[str] = None) -> List[str]:
    """Absolute paths mentioned in a shell command (or similar free text).
    Quoted paths may contain spaces; an unquoted path inside a quoted span is
    not counted again."""
    if not text or not isinstance(text, str):
        return []
    windows = _wants_windows_paths(text)
    if "/" not in text and "~" not in text and "\\" not in text and not windows:
        return []
    home = home or winsupport.expanduser("~")
    found: List[str] = []
    spans = []
    for m in _QUOTED_PATH.finditer(text):
        p = _finish(m.group(2), home)
        spans.append((m.start(), m.end()))
        if p:
            found.append(p)
    if windows:
        for m in _QUOTED_WIN_PATH.finditer(text):
            if spans and any(a <= m.start() < b for a, b in spans):
                continue
            value = m.group(2) if m.group(2) is not None else m.group(4)
            p = _finish(value, home)
            spans.append((m.start(), m.end()))
            if p and p not in found:
                found.append(p)
    for m in _UNQUOTED_PATH.finditer(text):
        if spans and any(a <= m.start() < b for a, b in spans):
            continue
        p = _finish(m.group(1), home)
        if p:
            found.append(p)
    if windows:
        for m in _UNQUOTED_WIN_PATH.finditer(text):
            if spans and any(a <= m.start() < b for a, b in spans):
                continue
            p = _finish(m.group(1), home)
            if p and p not in found:
                found.append(p)
    return found


def absolutize(path, cwd: Optional[str], home: Optional[str] = None) -> Optional[str]:
    """A path value from a tool argument: absolute, ~/, file:// or relative to cwd."""
    if not isinstance(path, str):
        return None
    p = path.strip()
    if not p or "\n" in p or len(p) > 4096:
        return None
    if p.startswith("file://"):
        from urllib.parse import unquote
        p = unquote(p[len("file://"):])
        if re.match(r"^/[A-Za-z]:", p):
            p = p[1:]
    if p.startswith("~/") or p == "~" or p.startswith("~\\"):
        p = _expand_home(p, home or winsupport.expanduser("~"))
    is_abs = p.startswith("/") or winsupport.is_windows_path(p)
    if not is_abs:
        if not cwd or re.match(r"^[a-z][a-z0-9+.\-]*:", p, re.I):
            return None
        if winsupport.is_windows_path(cwd):
            # Node tools write relative paths with either separator.
            return winsupport.normpath(winsupport.join(cwd, *[x for x in re.split(r"[\\/]+", p) if x]))
        p = posixpath.join(cwd, *[x for x in p.split("/") if x])
    return winsupport.normpath(p)


def unique(items: Iterable[str]) -> List[str]:
    seen = set()
    out = []
    for item in items:
        if item and item not in seen:
            seen.add(item)
            out.append(item)
    return out


def split_path_list(value: str) -> List[str]:
    """A ``PATH``-style list. ``;`` separates Windows paths, ``:`` POSIX paths.

    Windows uses ``;`` and drive letters contain a ``:``, so a list that looks like
    Windows paths is always split on ``;`` first — also when this runs on macOS
    (tests set ``C:\\a;C:\\b``). POSIX values keep using ``os.pathsep``.
    """
    if ";" in value and re.search(r"(?:^|;)\s*[A-Za-z]:[\\/]", value):
        return [p for p in value.split(";") if p]
    return [p for p in value.split(os.pathsep) if p]


def env_dirs(var: str, defaults: List[str]) -> List[str]:
    value = os.environ.get(var)
    if value:
        return [winsupport.expanduser(p) for p in split_path_list(value)]
    if os.environ.get("KANJO_DATA_DIR"):
        return []
    return [winsupport.expanduser(p) for p in defaults]


def relocated_dirs(override_var: str, defaults: List[str], home_var: str,
                   home_subpaths: List[str]) -> List[str]:
    """Session roots for an agent that can move its data directory.

    ``override_var`` (a ``KANJO_*_DIR`` value) replaces everything, as in
    ``env_dirs``. Otherwise the roots are the default locations plus the agent's own
    relocation variable (``home_var``, e.g. ``CLAUDE_CONFIG_DIR``) joined with each
    ``home_subpaths`` entry (``""`` means the directory itself). The default roots
    stay in the list so history written before the move is still read. Roots that
    resolve to the same real path (a junction, symlink or the same folder spelled
    two ways) are kept once. An empty ``home_var`` counts as unset.
    """
    value = os.environ.get(override_var)
    if value:
        return [winsupport.expanduser(p) for p in split_path_list(value)]
    if os.environ.get("KANJO_DATA_DIR"):
        return []
    candidates: List[str] = []
    # Quotes survive `set VAR="..."` in cmd; a relative value would otherwise put
    # relative paths into the ledger.
    home = (os.environ.get(home_var) or "").strip().strip('"')
    if home:
        home = os.path.abspath(winsupport.expanduser(home))
        candidates.extend(os.path.join(home, sub) if sub else home for sub in home_subpaths)
    candidates.extend(winsupport.expanduser(p) for p in defaults)
    out: List[str] = []
    seen = set()
    for path in candidates:
        key = os.path.normcase(os.path.realpath(path))
        if key not in seen:
            seen.add(key)
            out.append(path)
    return out


def platform_dirs(defaults: List[str], windows_defaults: Optional[List[str]] = None) -> List[str]:
    """Every default root for this platform, expanded.

    ``defaults`` are the macOS/Linux locations; ``windows_defaults`` replace them
    on Windows. Without an explicit Windows list, the same names are used, which is
    correct for dot-dirs: ``~/.claude`` expands to ``%USERPROFILE%\\.claude`` there.
    """

    chosen = defaults
    if windows_defaults is not None and winsupport.is_windows():
        chosen = windows_defaults
    return [winsupport.expanduser(p) for p in chosen]


def paths_from_args(args, cwd: Optional[str], path_keys, cmd_keys, home: Optional[str] = None) -> List[str]:
    """Paths in a tool call's argument dict. ``path_keys`` hold a path (or a
    list of paths); ``cmd_keys`` hold shell text that is scanned for absolute
    paths. Key matching is case-insensitive."""
    out: List[str] = []
    if not isinstance(args, dict):
        return out
    for key, value in args.items():
        k = str(key).lower()
        if k in path_keys:
            values = value if isinstance(value, list) else [value]
            for v in values:
                p = absolutize(v, cwd, home)
                if p:
                    out.append(p)
        elif k in cmd_keys:
            if isinstance(value, list):
                value = " ".join(str(v) for v in value)
            out.extend(extract_paths(value, home))
    return out


def git_branch(cwd: Optional[str]) -> Optional[str]:
    """Recover branch name from .git/HEAD in cwd (or linked worktree) without invoking git."""
    if not cwd or not os.path.isdir(cwd):
        return None
    win = winsupport.is_windows_path(cwd)
    dotgit = os.path.join(cwd, ".git")
    head_file = None
    if os.path.isdir(dotgit):
        head_file = os.path.join(dotgit, "HEAD")
    elif os.path.isfile(dotgit):
        try:
            with open(dotgit, "r", encoding="utf-8") as f:
                line = f.read().strip()
                if line.startswith("gitdir:"):
                    gdir = line.split(":", 1)[1].strip()
                    if win:
                        # git writes "C:/..." (forward slashes) even on Windows.
                        if not (os.path.isabs(gdir) or winsupport.is_windows_path(gdir)):
                            gdir = winsupport.normpath(winsupport.join(cwd, gdir))
                        head_file = winsupport.join(gdir, "HEAD")
                    else:
                        if not os.path.isabs(gdir):
                            gdir = os.path.normpath(os.path.join(cwd, gdir))
                        head_file = os.path.join(gdir, "HEAD")
        except (OSError, UnicodeDecodeError):
            pass
    if head_file and os.path.isfile(head_file):
        try:
            with open(head_file, "r", encoding="utf-8") as hf:
                c = hf.read().strip()
                if c.startswith("ref: refs/heads/"):
                    return c[len("ref: refs/heads/"):].strip()
        except (OSError, UnicodeDecodeError):
            pass
    return None


def sqlite_uri_path(path: str) -> str:
    """The path part of a SQLite ``file:`` URI.

    Windows paths need the URI form ``file:///C:/dir/db`` (``file:C:\\dir\\db`` is
    not a valid URI there; SQLite treats the ``C:`` as a scheme). Reserved
    characters in either path must be escaped so SQLite opens the intended file.
    """
    from urllib.parse import quote
    if path.startswith("\\\\?\\"):
        # Extended-length spelling: \\?\C:\dir or \\?\UNC\server\share\dir. The
        # prefix is not part of the file name, so strip it before building the URI.
        rest = path[4:]
        path = "\\\\" + rest[4:] if rest[:4].upper() == "UNC\\" else rest
    if winsupport.is_windows_path(path):
        posix = path.replace("\\", "/")
        if posix.startswith("//"):
            # UNC: file:////server/share/dir. SQLite only accepts an empty or
            # "localhost" authority, so the server name stays in the path part,
            # which then needs four slashes after "file:".
            return "//" + quote(posix, safe="/:")
        return "/" + quote(posix, safe="/:")
    if path.startswith("/"):
        # A POSIX path stays POSIX even on a Windows host (logs from another machine).
        return quote(posixpath.normpath(path), safe="/")
    return quote(os.path.abspath(path), safe="/")


_SQLITE_QUIET_SECONDS = 10


def _sqlite_wal_at_rest(path: str) -> bool:
    """True for a WAL-mode database whose content is all in the main file and that
    nobody wrote to just now.

    Opening such a file with ``mode=ro`` still creates or rewrites its ``-shm`` (and an
    empty ``-wal``) when no other program has it open. The app watches these folders, so
    each refresh would announce a change and cause the next one, for ever.
    """
    try:
        with open(path, "rb") as fh:
            if fh.read(20)[18:20] != b"\x02\x02":
                return False  # rollback journal: reading leaves no trace
        changed = os.stat(path).st_mtime
        try:
            wal = os.stat(path + "-wal")
        except FileNotFoundError:
            pass
        else:
            if wal.st_size:
                return False  # the newest rows are only in the -wal
            changed = max(changed, wal.st_mtime)
    except OSError:
        return False
    return abs(time.time() - changed) > _SQLITE_QUIET_SECONDS


@contextlib.contextmanager
def open_sqlite_ro(path: str):
    """Open SQLite db in read-only mode.
    Tries direct connection with mode=ro first, avoiding copying. Falls back to
    copying db + -wal + -shm to temp only on 'unable to open'/locked errors.
    Never uses immutable=1 when a -wal holds data.
    """
    if not os.path.isfile(path):
        raise ParseError("database file not found: %s" % path)
    try:
        path = wsl.local_copy(path)
    except OSError as exc:
        raise ParseError("cannot copy database %s: %s" % (path, exc))

    if os.path.islink(path):
        path = os.path.realpath(path)  # SQLite keeps the -wal next to the real file
    abs_path = sqlite_uri_path(path)
    wal_exists = os.path.isfile(path + "-wal")
    direct_conn = None
    leave_no_trace = "&immutable=1" if _sqlite_wal_at_rest(path) else ""
    try:
        c = sqlite3.connect(f"file:{abs_path}?mode=ro{leave_no_trace}", uri=True, timeout=1)
        try:
            c.execute("SELECT 1 FROM sqlite_master LIMIT 1")
        except sqlite3.Error:
            # A connection that fails its probe still holds the file open; on
            # Windows that blocks the caller's cleanup (WinError 32).
            c.close()
            raise
        direct_conn = c
    except sqlite3.Error:
        if not wal_exists:
            try:
                c = sqlite3.connect(f"file:{abs_path}?mode=ro&immutable=1", uri=True, timeout=1)
                try:
                    c.execute("SELECT 1 FROM sqlite_master LIMIT 1")
                except sqlite3.Error:
                    c.close()
                    raise
                direct_conn = c
            except sqlite3.Error:
                pass

    if direct_conn is not None:
        try:
            yield direct_conn
            return
        finally:
            direct_conn.close()

    tmp_dir = tempfile.mkdtemp(prefix="kanjo-db-")
    try:
        tmp_db = os.path.join(tmp_dir, os.path.basename(path))
        shutil.copy2(path, tmp_db)
        if wal_exists:
            try:
                shutil.copy2(path + "-wal", tmp_db + "-wal")
            except OSError as exc:  # the newest replies are missing
                winsupport.note_unread(path + "-wal", exc)
        shm_path = path + "-shm"
        if os.path.isfile(shm_path):
            try:
                shutil.copy2(shm_path, tmp_db + "-shm")
            except OSError:
                pass
        conn = sqlite3.connect(tmp_db)
        try:
            yield conn
        finally:
            conn.close()
    except (sqlite3.Error, OSError) as exc:
        if isinstance(exc, OSError):
            winsupport.note_unread(path, exc)
        raise ParseError("cannot open database %s: %s" % (path, exc))
    finally:
        if os.path.exists(tmp_dir):
            shutil.rmtree(tmp_dir, ignore_errors=True)
