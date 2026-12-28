"""User configuration (ATTRIBUTION.md section 8).

Default location: ``~/.config/kanjo/attribution.toml``. A JSON file with the
same structure (``attribution.json``) is also accepted, since ``tomllib`` is
only in the standard library from Python 3.11. On older Pythons a small
built-in parser reads the TOML subset the documented structure uses (tables,
quoted or bare keys, strings, numbers, booleans and string arrays).

    [aliases]
    "github.com/cclank/tokei" = ["github.com/dogecoin/tokei", "/Users/dogecoin/old-tokei"]

    [overrides]
    "/Users/dogecoin/Documents/experiments/tokei-" = "github.com/cclank/tokei"

    exclude = ["/Users/dogecoin/scratch"]
    dominant_threshold = 0.8

    [quota_windows.claude]          # manual quota window, beats the fetched one
    weekly_resets_at = "2026-10-27T10:00:00Z"
    weekly_window_hours = 168
    five_hour_resets_at = "2026-10-24T09:30:00Z"   # optional

    [subscriptions.claude]          # manual fields override detection for this agent
    plan = "max_20x"
    monthly_price_usd = 200         # optional; known plans fill it in
    anchor_day = 25                 # optional, 1-28; sets cycle_source = "manual"

    [subscriptions.grok]            # tombstone: this agent has no subscription
    plan = "none"                   # beats detection; overrides.json still wins over it

Note: in TOML a bare key after a ``[table]`` header belongs to that table, so
``exclude`` and ``dominant_threshold`` are also accepted inside any table.
"""

from __future__ import annotations

import json
import math
import os
import re
from dataclasses import dataclass, field
from datetime import datetime, timezone
from typing import Dict, List, Optional

from . import wsl
from .quota import parse_weekly_reset
from .sources.base import AGENT_LABELS
from .subscriptions import KNOWN_PLANS, SUPPRESSED_PLAN, _known, known_monthly_price

DEFAULT_THRESHOLD = 0.8
MAX_WINDOW_HOURS = 8784  # a year; the longest quota periods are a month


def _prefix_match(path: str, prefix: str) -> bool:
    """``path.startswith(prefix)``; case- and separator-insensitive for Windows paths."""
    from . import winsupport
    if winsupport.is_windows_path(path) or winsupport.is_windows_path(prefix):
        return winsupport.normcase_key(path).startswith(
            winsupport.normcase_key(prefix).rstrip("\\/"))
    return path.startswith(prefix)


def default_dir() -> str:
    """``~/.config/kanjo`` on POSIX, ``%APPDATA%\\kanjo`` on Windows."""
    from . import winsupport
    return winsupport.kanjo_config_dir()


def default_paths() -> List[str]:
    from . import winsupport
    base = os.path.expanduser(os.environ.get("KANJO_CONFIG_DIR") or default_dir())
    return [winsupport.join(base, "attribution.toml"), winsupport.join(base, "attribution.json")]


class ConfigError(Exception):
    pass


@dataclass
class Config:
    aliases: Dict[str, List[str]] = field(default_factory=dict)
    overrides: Dict[str, str] = field(default_factory=dict)
    exclude: List[str] = field(default_factory=list)
    dominant_threshold: float = DEFAULT_THRESHOLD
    no_network: bool = False
    price_refresh: bool = True  # weekly public price check (price_refresh.py)
    # agent -> {"weekly_reset": str, "weekly_resets_at": epoch s, "weekly_window_hours": int, "five_hour_resets_at": epoch s | None}
    quota_windows: Dict[str, dict] = field(default_factory=dict)
    quota_origins: Dict[str, dict] = field(default_factory=dict)
    # agent -> explicitly configured subscription fields
    subscriptions: Dict[str, dict] = field(default_factory=dict)
    subscription_origins: Dict[str, dict] = field(default_factory=dict)
    # email -> {"plan": str, "monthly_price_usd": float}
    antigravity_accounts: Dict[str, dict] = field(default_factory=dict)
    antigravity_account_origins: Dict[str, dict] = field(default_factory=dict)
    family_since: Optional[str] = None
    family_agents: Optional[Any] = None
    family_accounts: Optional[List[str]] = None
    family_device_name: Optional[str] = None
    family_origins: Dict[str, str] = field(default_factory=dict)
    wsl_enabled: bool = False  # also read the logs of agents inside WSL (wsl.py)
    wsl_origin: str = "default"
    source: Optional[str] = None

    def match_override(self, path: Optional[str]):
        """Longest prefix among overrides and exclude -> ("override", project id),
        ("exclude", None) or None. Plain string prefix match, as documented.

        Windows paths compare case-insensitively and treat ``\\`` and ``/`` alike,
        so an override written as ``C:\\Users\\Alice\\scratch`` covers a session cwd
        logged as ``c:/users/alice/scratch/x``.
        """
        if not path:
            return None
        best = None
        for prefix, target in self.overrides.items():
            if not prefix.strip():
                continue  # an empty key would match every path
            if _prefix_match(path, prefix) and (best is None or len(prefix) > len(best[0])):
                best = (prefix, "override", target)
        for prefix in self.exclude:
            if not prefix.strip():
                continue  # an empty entry would exclude every session
            if _prefix_match(path, prefix) and (best is None or len(prefix) >= len(best[0])):
                best = (prefix, "exclude", None)
        return (best[1], best[2]) if best else None


# ---- minimal TOML subset -----------------------------------------------------
_BARE_DATETIME = re.compile(r"^\d{4}-\d{2}-\d{2}([T ]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})?)?$")
_STRING = re.compile(r'"((?:[^"\\]|\\.)*)"|\'([^\']*)\'')
_ESCAPE = re.compile(r"\\(u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|.)")
_ESCAPES = {"b": "\b", "t": "\t", "n": "\n", "f": "\f", "r": "\r", '"': '"', "\\": "\\"}


def _string_value(m) -> str:
    """The text of a ``_STRING`` match, with the escapes of a double-quoted one resolved."""
    if m.group(1) is None:
        return m.group(2)
    parts, pos, raw = [], 0, m.group(1)
    for esc in _ESCAPE.finditer(raw):
        code = esc.group(1)
        try:
            char = chr(int(code[1:], 16)) if len(code) > 1 else _ESCAPES[code]
        except (KeyError, ValueError, OverflowError):
            # Not TOML, but a path with single backslashes has always been read here as it is
            # written; refusing it would stop every command after an update.
            return raw
        parts += [raw[pos:esc.start()], char]
        pos = esc.end()
    return "".join(parts) + raw[pos:]


def _parse_item(text: str, lineno: int):
    """The value at the start of ``text`` and what follows it."""
    if text[:1] in ("\"", "'"):
        m = _STRING.match(text)
        if not m or text.startswith(("\"\"\"", "'''")):
            raise ConfigError("line %d: unterminated string" % lineno)
        return _string_value(m), text[m.end():].lstrip()
    if text[:1] == "[":
        items = []
        rest = text[1:].lstrip()
        while not rest.startswith("]"):
            item, rest = _parse_item(rest, lineno)
            items.append(item)
            if rest.startswith(","):
                rest = rest[1:].lstrip()
            elif not rest.startswith("]"):
                raise ConfigError("line %d: missing , or ] in array" % lineno)
        return items, rest[1:].lstrip()
    m = re.match(r"[^,\]]*", text)
    word = m.group(0).strip()
    rest = text[m.end():]
    if word in ("true", "false"):
        return word == "true", rest
    if _BARE_DATETIME.match(word):
        return word, rest  # TOML date or date-time; kept as a string, parsed by _parse_time
    try:
        return (float(word) if any(c in word for c in ".eE") else int(word)), rest
    except ValueError:
        raise ConfigError("line %d: cannot parse value %r" % (lineno, word))


def _parse_value(text: str, lineno: int):
    text = text.strip()
    if not text:
        raise ConfigError("line %d: missing value" % lineno)
    value, rest = _parse_item(text, lineno)
    if rest:
        raise ConfigError("line %d: unexpected %r after the value" % (lineno, rest))
    return value


def _strip_comment(line: str) -> str:
    out = []
    pos = 0
    while pos < len(line) and line[pos] != "#":
        m = _STRING.match(line, pos)
        end = m.end() if m else pos + 1
        out.append(line[pos:end])
        pos = end
    return "".join(out).strip()


def _array_open(text: str) -> bool:
    """True while the array that starts ``text`` still lacks its closing bracket."""
    bare = _STRING.sub("", text)
    return bare.startswith("[") and bare.count("[") > bare.count("]")


def _parse_table_header(line: str, lineno: int) -> Optional[List[str]]:
    if not (line.startswith("[") and line.endswith("]")):
        return None
    inner = line[1:-1].strip()
    if not inner or inner.startswith("["):
        return None
    parts: List[str] = []
    i = 0
    n = len(inner)
    while i < n:
        while i < n and inner[i].isspace():
            i += 1
        if i >= n:
            raise ConfigError("line %d: trailing dot in [%s]" % (lineno, inner))
        if inner[i] in "\"'":
            m = _STRING.match(inner, i)
            if not m:
                raise ConfigError("line %d: unterminated string in [%s]" % (lineno, inner))
            parts.append(_string_value(m))
            i = m.end()
        else:
            start = i
            while i < n and (inner[i].isalnum() or inner[i] in "_-"):
                i += 1
            if i == start:
                raise ConfigError("line %d: invalid table header [%s]" % (lineno, inner))
            parts.append(inner[start:i])
        while i < n and inner[i].isspace():
            i += 1
        if i < n:
            if inner[i] != ".":
                raise ConfigError("line %d: invalid table header [%s]" % (lineno, inner))
            i += 1
            if i == n:
                raise ConfigError("line %d: trailing dot in [%s]" % (lineno, inner))
    return parts


def parse_toml_subset(text: str) -> dict:
    data: dict = {}
    table = data
    lines = iter(enumerate(text.split("\n"), 1))
    for lineno, raw in lines:
        line = _strip_comment(raw)
        if not line:
            continue
        parts = _parse_table_header(line, lineno)
        if parts is not None:
            table = data  # dotted headers ([quota_windows.claude]) nest, as in TOML
            for part in parts:
                table = table.setdefault(part, {})
                if not isinstance(table, dict):
                    raise ConfigError("line %d: [%s] redefines a value" % (lineno, ".".join(parts)))
            continue
        m = _STRING.match(line)
        if m:
            key = _string_value(m)
        else:
            m = re.match(r"[A-Za-z0-9_\-]+", line)
            key = m.group(0) if m else ""
        rest = line[m.end():].lstrip() if m else ""
        if not rest.startswith("="):
            raise ConfigError("line %d: cannot parse %r" % (lineno, raw))
        value = rest[1:].strip()
        while _array_open(value):  # an array may go on over several lines
            following = next(lines, None)
            if following is None:
                raise ConfigError("line %d: array has no closing ]" % lineno)
            value = (value + " " + _strip_comment(following[1])).strip()
        table[key] = _parse_value(value, lineno)
    return data


def _read_text(path: str) -> str:
    from . import winsupport
    try:
        return winsupport.read_user_text(path)
    except UnicodeDecodeError:
        raise ConfigError("%s is not UTF-8 text; save it again as UTF-8" % path)


def _parse_text(text: str, path: str) -> dict:
    # PowerShell 5.1 writes UTF-8 with a byte-order mark; json and tomllib reject it.
    if text.startswith("\ufeff"):
        text = text[1:]
    if path.endswith(".json"):
        try:
            return json.loads(text)
        except ValueError as exc:
            raise _syntax_error(path, text, exc)
    try:
        import tomllib  # type: ignore  # Python 3.11+
        try:
            return tomllib.loads(text)
        except Exception as exc:  # tomllib.TOMLDecodeError
            raise _syntax_error(path, text, exc)
    except ImportError:
        return parse_toml_subset(text)


# A Windows path that follows a double quote with its backslashes not doubled.
_PATH_NOT_ESCAPED = re.compile(r'"(?:(?:[A-Za-z]:|~)\\(?!\\)|\\\\(?!\\\\))')
# What TOML and JSON make of the "\t" in "C:\temp"; no Windows path can hold these characters.
_ESCAPED_LETTERS = {"\t": "\\t", "\n": "\\n", "\r": "\\r", "\b": "\\b", "\f": "\\f"}


def _syntax_error(path: str, text: str, exc: Exception) -> ConfigError:
    hint = ""
    if _PATH_NOT_ESCAPED.search(text):
        hint = '; a path in double quotes needs two backslashes each time: "C:\\\\code\\\\app"'
        if not path.endswith(".json"):
            hint += ", or write it in single quotes: 'C:\\code\\app'"
    return ConfigError("%s: %s%s" % (path, exc, hint))


def _as_typed(p: str) -> str:
    """``p`` with the backslashes that an unescaped "C:\\temp\\new" lost in TOML or JSON."""
    typed = "".join(_ESCAPED_LETTERS.get(ch, ch) for ch in p)
    if re.match(r"(?:[A-Za-z]:|~)[\\/\t\n\r\b\f]", p):
        return typed
    if typed != p and re.match(r"\\[^\\]", p):
        return "\\" + typed  # a share: "\\nas\temp" lost one of its first two as well
    return p


def _norm_prefix(p: str) -> str:
    p = _as_typed(p)
    return os.path.expanduser(p) if p.startswith("~") else p


def from_dict(data: dict, source: Optional[str] = None) -> Config:
    if not isinstance(data, dict):
        raise ConfigError("configuration must be a table/object")
    cfg = Config(source=source)
    # keys that TOML may have captured inside a table
    flat = dict(data)
    stack = [v for v in data.values() if isinstance(v, dict)]
    while stack:  # nested tables too: [quota_windows.claude] then a bare exclude = [...]
        value = stack.pop()
        for k in ("exclude", "dominant_threshold", "no_network", "price_refresh"):
            if k in value and k not in flat:
                flat[k] = value.pop(k)
        stack.extend(v for v in value.values() if isinstance(v, dict))
    aliases = flat.get("aliases") or {}
    if not isinstance(aliases, dict):
        raise ConfigError("[aliases] must be a table")
    for canonical, members in aliases.items():
        if isinstance(members, str):
            members = [members]
        if not isinstance(members, list):
            raise ConfigError("alias %r must be a list" % canonical)
        cfg.aliases[_as_typed(str(canonical))] = [_as_typed(str(m)) for m in members]
    overrides = flat.get("overrides") or {}
    if not isinstance(overrides, dict):
        raise ConfigError("[overrides] must be a table")
    cfg.overrides = {_norm_prefix(str(k)): _as_typed(str(v)) for k, v in overrides.items()}
    exclude = flat.get("exclude") or []
    if isinstance(exclude, str):
        exclude = [exclude]
    if not isinstance(exclude, list):
        raise ConfigError("exclude must be a list of paths")
    # Empty or blank entries are ignored: "" would match every session. Existing
    # configs keep loading; the entry is simply not a rule.
    cfg.exclude = [_norm_prefix(str(p)) for p in exclude if str(p).strip()]
    if "dominant_threshold" in flat:
        try:
            cfg.dominant_threshold = float(flat["dominant_threshold"])
        except (TypeError, ValueError):
            raise ConfigError("dominant_threshold must be a number")
    if not 0.0 < cfg.dominant_threshold <= 1.0:
        raise ConfigError("dominant_threshold must be in (0, 1]")
    if "no_network" in flat:
        cfg.no_network = bool(flat["no_network"])
    if "price_refresh" in flat:
        cfg.price_refresh = bool(flat["price_refresh"])
    if flat.get("wsl"):
        cfg.wsl_enabled = _wsl(flat["wsl"])
        cfg.wsl_origin = "toml"
    if flat.get("quota_windows"):
        cfg.quota_windows = _quota_windows(flat["quota_windows"])
        cfg.quota_origins = {
            agent: {key: "toml" for key in spec} for agent, spec in cfg.quota_windows.items()
        }
    if flat.get("subscriptions"):
        cfg.subscriptions = _subscriptions(flat["subscriptions"])
        cfg.subscription_origins = {
            agent: {key: "toml" for key in spec} for agent, spec in cfg.subscriptions.items()
        }
    if flat.get("antigravity_accounts"):
        cfg.antigravity_accounts = _antigravity_accounts(flat["antigravity_accounts"])
        cfg.antigravity_account_origins = {
            email: {key: "toml" for key in spec} for email, spec in cfg.antigravity_accounts.items()
        }
    if flat.get("family"):
        fam = _family(flat["family"])
        if "since" in fam:
            cfg.family_since = fam["since"]
            cfg.family_origins["since"] = "toml"
        if "agents" in fam:
            cfg.family_agents = fam["agents"]
            cfg.family_origins["agents"] = "toml"
        if "accounts" in fam:
            cfg.family_accounts = fam["accounts"]
            cfg.family_origins["accounts"] = "toml"
        if "device_name" in fam:
            cfg.family_device_name = fam["device_name"]
            cfg.family_origins["device_name"] = "toml"
    return cfg


def _wsl(raw) -> bool:
    if not isinstance(raw, dict) or not isinstance(raw.get("enabled", False), bool):
        raise ConfigError("wsl.enabled must be true or false")
    return raw.get("enabled", False)


def _parse_time(value, where: str) -> float:
    """ISO 8601 string (or a tomllib datetime) -> epoch seconds. Naive times are UTC."""
    if isinstance(value, (int, float)) and not isinstance(value, bool):
        try:
            result = float(value)
            datetime.fromtimestamp(result, timezone.utc)
            return result
        except (ValueError, OverflowError, OSError):
            raise ConfigError("%s: invalid epoch seconds %r" % (where, value))
    if isinstance(value, datetime):
        dt = value
    elif isinstance(value, str):
        text = value.strip().replace(" ", "T", 1)
        if text.endswith(("Z", "z")):
            text = text[:-1] + "+00:00"
        try:
            dt = datetime.fromisoformat(text)
        except ValueError:
            raise ConfigError("%s: cannot parse time %r (use ISO 8601, e.g. 2026-10-27T10:00:00Z)" % (where, value))
    else:
        raise ConfigError("%s must be an ISO 8601 time string" % where)
    if dt.tzinfo is None:
        dt = dt.replace(tzinfo=timezone.utc)
    return dt.timestamp()


def _quota_windows(raw) -> Dict[str, dict]:
    if not isinstance(raw, dict):
        raise ConfigError("[quota_windows] must be a table")
    out = {}
    for agent, spec in raw.items():
        if agent not in AGENT_LABELS:
            raise ConfigError("unknown agent in [quota_windows]: %r" % agent)
        where = "quota_windows.%s" % agent
        if not isinstance(spec, dict):
            raise ConfigError("[%s] must be a table" % where)
        if "weekly_resets_at" not in spec and "weekly_reset" not in spec:
            raise ConfigError("[%s] needs weekly_reset or weekly_resets_at" % where)
        hours = spec.get("weekly_window_hours", 168)
        if (isinstance(hours, bool) or not isinstance(hours, (int, float))
                or not 0 < hours <= MAX_WINDOW_HOURS or hours != int(hours)):
            raise ConfigError("%s.weekly_window_hours must be a whole number from 1 to %d" % (where, MAX_WINDOW_HOURS))
        five = spec.get("five_hour_resets_at")
        entry = {
            "weekly_window_hours": int(hours),
            "five_hour_resets_at": None if five in (None, "") else _parse_time(five, where + ".five_hour_resets_at"),
        }
        if "weekly_reset" in spec:
            try:
                norm, _, _, _ = parse_weekly_reset(spec["weekly_reset"], where + ".weekly_reset")
                entry["weekly_reset"] = norm
            except ValueError as exc:
                raise ConfigError(str(exc))
        if "weekly_resets_at" in spec:
            entry["weekly_resets_at"] = _parse_time(spec["weekly_resets_at"], where + ".weekly_resets_at")
        out[str(agent)] = entry
    return out


def _subscriptions(raw) -> Dict[str, dict]:
    """Validate manual fields, keeping absent fields absent for detection to fill."""
    if not isinstance(raw, dict):
        raise ConfigError("[subscriptions] must be a table")
    out = {}
    for agent, spec in raw.items():
        if agent not in AGENT_LABELS:
            raise ConfigError("unknown agent in [subscriptions]: %r" % agent)
        where = "subscriptions.%s" % agent
        if not isinstance(spec, dict):
            raise ConfigError("[%s] must be a table" % where)
        fields = {}
        if "plan" in spec:
            plan = spec["plan"]
            if not isinstance(plan, str) or not plan.strip():
                raise ConfigError("%s.plan must be a non-empty string" % where)
            fields["plan"] = plan.strip()
        if "monthly_price_usd" in spec and spec["monthly_price_usd"] is not None:
            price = spec["monthly_price_usd"]
            if isinstance(price, bool) or not isinstance(price, (int, float)) or not math.isfinite(price) or price < 0:
                raise ConfigError("%s.monthly_price_usd must be a non-negative number" % where)
            fields["monthly_price_usd"] = float(price)
        if ("plan" in fields and "monthly_price_usd" not in fields
                and fields["plan"].lower() != SUPPRESSED_PLAN
                and known_monthly_price(str(agent), fields["plan"]) is None):
            raise ConfigError("[%s] plan %r is unknown; set monthly_price_usd" % (where, fields["plan"]))
        anchor = spec.get("anchor_day", None)
        if anchor is not None:
            if isinstance(anchor, bool) or not isinstance(anchor, int) or not 1 <= anchor <= 28:
                raise ConfigError("%s.anchor_day must be an integer from 1 to 28" % where)
            fields["anchor_day"] = anchor
        if "extra_usage_enabled" in spec:
            extra = spec["extra_usage_enabled"]
            if not isinstance(extra, bool):
                raise ConfigError("%s.extra_usage_enabled must be true or false" % where)
            fields["extra_usage_enabled"] = extra
        out[str(agent)] = fields
    return out


_AGY_EMAIL_RE = re.compile(r"^[^\s@]+@[^\s@]+\.[^\s@]+$")


def _validate_agy_email(email) -> str:
    if not isinstance(email, str) or not _AGY_EMAIL_RE.match(email.strip()):
        raise ConfigError("invalid email in [antigravity_accounts]: %r" % (email,))
    return email.strip().lower()


def _antigravity_accounts(raw) -> Dict[str, dict]:
    """Validate per-account Antigravity plans and optional price overrides."""
    if not isinstance(raw, dict):
        raise ConfigError("[antigravity_accounts] must be a table")
    out: Dict[str, dict] = {}
    for email, spec in raw.items():
        norm_email = _validate_agy_email(email)
        where = "antigravity_accounts.%s" % norm_email
        if not isinstance(spec, dict):
            raise ConfigError("[%s] must be a table" % where)
        fields = dict(out.get(norm_email, {}))
        if "plan" in spec and spec["plan"] is not None:
            plan = spec["plan"]
            if not isinstance(plan, str) or not plan.strip():
                raise ConfigError("%s.plan must be a non-empty string" % where)
            raw_plan = plan.strip()
            if raw_plan.lower() == "none":
                fields["plan"] = "none"
            else:
                resolved = _known("antigravity", raw_plan)
                if resolved is None:
                    valid_keys = ", ".join(sorted(KNOWN_PLANS["antigravity"].keys()))
                    raise ConfigError("[%s] unknown plan %r (expected %s, or 'none')" % (where, raw_plan, valid_keys))
                fields["plan"] = resolved[0]
        if "monthly_price_usd" in spec and spec["monthly_price_usd"] is not None:
            price = spec["monthly_price_usd"]
            if isinstance(price, bool) or not isinstance(price, (int, float)) or not math.isfinite(price) or price < 0:
                raise ConfigError("%s.monthly_price_usd must be a non-negative number" % where)
            fields["monthly_price_usd"] = float(price)
        out[norm_email] = fields
    return out


def _validate_family_since(val) -> str:
    from datetime import date, datetime
    if isinstance(val, (datetime, date)):
        return val.isoformat()
    if not isinstance(val, str) or not val.strip():
        raise ConfigError("family.since must be an ISO date or datetime string")
    clean = val.strip()
    clean_iso = clean
    if clean_iso.endswith(("Z", "z")):
        clean_iso = clean_iso[:-1] + "+00:00"
    try:
        datetime.fromisoformat(clean_iso)
    except Exception:
        raise ConfigError("cannot parse family.since %r (use ISO date or datetime, e.g. 2026-11-09)" % val)
    return clean


def _validate_family_agents(val):
    if isinstance(val, str):
        parts = [p.strip() for p in val.split(",") if p.strip()]
    elif isinstance(val, (list, tuple)):
        parts = []
        for item in val:
            if not isinstance(item, str):
                raise ConfigError("family.agents must be 'all' or a list of agent keys")
            trimmed = item.strip()
            if trimmed:
                parts.append(trimmed)
    else:
        raise ConfigError("family.agents must be 'all' or a list of agent keys")

    if not parts:
        raise ConfigError("family.agents must not be empty")

    if any(p.lower() == "all" for p in parts):
        excluded = []
        seen_excluded = set()
        for p in parts:
            if p.lower() == "all":
                continue
            if not p.startswith("-"):
                raise ConfigError(
                    "when 'all' is used in family.agents, other entries must be exclusions like '-antigravity', got %r" % p
                )
            agent_id = p[1:].strip()
            if agent_id not in AGENT_LABELS:
                raise ConfigError("unknown agent in family.agents: %r" % p)
            if agent_id not in seen_excluded:
                seen_excluded.add(agent_id)
                excluded.append(f"-{agent_id}")
        if not excluded:
            return "all"
        if len(seen_excluded) >= len(AGENT_LABELS):
            raise ConfigError("family.agents must leave at least one agent included")
        return ["all", *excluded]

    out = []
    seen = set()
    for p in parts:
        if p.startswith("-"):
            raise ConfigError("exclusions like %r require 'all' in family.agents" % p)
        if p not in AGENT_LABELS:
            raise ConfigError("unknown agent in family.agents: %r" % p)
        if p not in seen:
            seen.add(p)
            out.append(p)
    return out


def normalize_family_agents(val) -> List[str]:
    """Normalize family.agents into its canonical scope.agents list form."""
    if val is None:
        return ["antigravity"]
    validated = _validate_family_agents(val)
    if validated == "all":
        return ["all"]
    return list(validated)


def family_scope(cfg: Config) -> dict:
    """Build the normalized scope dictionary for family reports and fast-cache matching."""
    return {
        "agents": normalize_family_agents(cfg.family_agents),
        "since": cfg.family_since if cfg.family_since else None,
        "accounts_filter": len(cfg.family_accounts) if cfg.family_accounts is not None else None,
    }


def apply_family_cli_overrides(cfg: Config, args) -> None:
    """Apply --account and --agents CLI overrides onto ``cfg``."""
    raw_accounts = getattr(args, "accounts", None)
    if raw_accounts:
        cfg.family_accounts = _validate_family_accounts(raw_accounts)
        cfg.family_origins["accounts"] = "cli"
    raw_agents = getattr(args, "agents", None)
    if raw_agents is not None:
        cfg.family_agents = _validate_family_agents(raw_agents)
        cfg.family_origins["agents"] = "cli"


def _validate_family_accounts(val) -> List[str]:
    if isinstance(val, str):
        parts = [p.strip().lower() for p in val.split(",") if p.strip()]
        if not parts:
            raise ConfigError("family.accounts must be a list of non-empty strings")
        return parts
    if isinstance(val, (list, tuple)):
        parts = []
        for p in val:
            if not isinstance(p, str) or not p.strip():
                raise ConfigError("family.accounts must be a list of non-empty strings")
            parts.append(p.strip().lower())
        if not parts:
            raise ConfigError("family.accounts must not be empty")
        return parts
    raise ConfigError("family.accounts must be a list of non-empty strings")


def _validate_family_device_name(val) -> str:
    if not isinstance(val, str) or not val.strip():
        raise ConfigError("family.device_name must be a non-empty string")
    return val.strip()


def _family(raw) -> dict:
    if not isinstance(raw, dict):
        raise ConfigError("[family] must be a table")
    out = {}
    if "since" in raw:
        out["since"] = _validate_family_since(raw["since"])
    if "agents" in raw:
        out["agents"] = _validate_family_agents(raw["agents"])
    if "accounts" in raw:
        out["accounts"] = _validate_family_accounts(raw["accounts"])
    if "device_name" in raw:
        out["device_name"] = _validate_family_device_name(raw["device_name"])
    return out


def config_paths(path: Optional[str] = None):
    """Primary config (existing JSON fallback included), and its sibling overrides."""
    candidates = [os.path.expanduser(path)] if path else default_paths()
    primary = next((p for p in candidates if os.path.isfile(p)), candidates[0])
    return primary, os.path.join(os.path.dirname(primary), "overrides.json")


def default_config_paths() -> List[str]:
    """Every default config file, in the order ``load`` looks for them.

    Used where the fingerprint must see all of them, including a file the current
    ``--config`` does not point at.
    """
    from . import winsupport
    base = os.path.expanduser(os.environ.get("KANJO_CONFIG_DIR") or default_dir())
    return [winsupport.join(base, name)
            for name in ("attribution.toml", "attribution.json", "overrides.json")]


def read_overrides(path: str) -> dict:
    try:
        data = _parse_text(_read_text(path), path)
    except FileNotFoundError:
        return {}
    except OSError as exc:
        raise ConfigError("cannot read %s: %s" % (path, exc))
    if not isinstance(data, dict):
        raise ConfigError("%s must be an object" % path)
    return data


def load(path: Optional[str] = None, overrides: Optional[dict] = None) -> Config:
    """Explicit ``path`` must exist; otherwise the default locations are optional."""
    primary, override_path = config_paths(path)
    if os.path.isfile(primary):
        try:
            text = _read_text(primary)
        except OSError as exc:
            raise ConfigError("cannot read %s: %s" % (primary, exc))
        cfg = from_dict(_parse_text(text, primary), source=primary)
    elif path:
        raise ConfigError("config file not found: %s" % path)
    else:
        cfg = Config()
    data = read_overrides(override_path) if overrides is None else overrides
    raw = data.get("subscriptions", {})
    if not isinstance(raw, dict):
        raise ConfigError("overrides subscriptions must be an object")
    merged = {agent: dict(spec) for agent, spec in cfg.subscriptions.items()}
    for agent, spec in raw.items():
        if not isinstance(spec, dict):
            raise ConfigError("overrides subscriptions.%s must be an object" % agent)
        merged.setdefault(agent, {}).update(spec)
    cfg.subscriptions = _subscriptions(merged)
    for agent, spec in raw.items():
        origins = cfg.subscription_origins.setdefault(agent, {})
        for key in spec:
            if key in cfg.subscriptions[agent]:
                origins[key] = "overrides"

    raw_qw = data.get("quota_windows", {})
    if not isinstance(raw_qw, dict):
        raise ConfigError("overrides quota_windows must be an object")
    merged_qw = {agent: dict(spec) for agent, spec in cfg.quota_windows.items()}
    for agent, spec in raw_qw.items():
        if not isinstance(spec, dict):
            raise ConfigError("overrides quota_windows.%s must be an object" % agent)
        merged_qw.setdefault(agent, {}).update(spec)
    cfg.quota_windows = _quota_windows(merged_qw)
    for agent, spec in raw_qw.items():
        origins = cfg.quota_origins.setdefault(agent, {})
        for key in spec:
            if key in cfg.quota_windows[agent]:
                origins[key] = "overrides"

    raw_agy = data.get("antigravity_accounts", {})
    if not isinstance(raw_agy, dict):
        raise ConfigError("overrides antigravity_accounts must be an object")
    merged_agy = {email: dict(spec) for email, spec in cfg.antigravity_accounts.items()}
    for email, spec in raw_agy.items():
        if not isinstance(spec, dict):
            raise ConfigError("overrides antigravity_accounts.%s must be an object" % email)
        norm_email = _validate_agy_email(email)
        merged_agy.setdefault(norm_email, {}).update(spec)
    cfg.antigravity_accounts = _antigravity_accounts(merged_agy)
    for email, spec in raw_agy.items():
        norm_email = _validate_agy_email(email)
        origins = cfg.antigravity_account_origins.setdefault(norm_email, {})
        for key in spec:
            if key in cfg.antigravity_accounts.get(norm_email, {}):
                origins[key] = "overrides"

    raw_fam = data.get("family", {})
    if not isinstance(raw_fam, dict):
        raise ConfigError("overrides family must be an object")
    if "since" in raw_fam:
        cfg.family_since = _validate_family_since(raw_fam["since"])
        cfg.family_origins["since"] = "overrides"
    if "agents" in raw_fam:
        cfg.family_agents = _validate_family_agents(raw_fam["agents"])
        cfg.family_origins["agents"] = "overrides"
    if "accounts" in raw_fam:
        cfg.family_accounts = _validate_family_accounts(raw_fam["accounts"])
        cfg.family_origins["accounts"] = "overrides"
    if "device_name" in raw_fam:
        cfg.family_device_name = _validate_family_device_name(raw_fam["device_name"])
        cfg.family_origins["device_name"] = "overrides"

    if data.get("wsl"):
        cfg.wsl_enabled = _wsl(data["wsl"])
        cfg.wsl_origin = "overrides"
    wsl.use(cfg.wsl_enabled)
    return cfg


def family_value(cfg: Config, key: str):
    """Effective field and its origin for family."""
    if key == "since":
        return cfg.family_since, cfg.family_origins.get("since", "default")
    if key == "agents":
        val = cfg.family_agents if cfg.family_agents is not None else ["antigravity"]
        return val, cfg.family_origins.get("agents", "default")
    if key == "accounts":
        return cfg.family_accounts, cfg.family_origins.get("accounts", "default")
    if key == "device_name":
        return cfg.family_device_name, cfg.family_origins.get("device_name", "default")
    return None, "default"


def quota_value(cfg: Config, agent: str, key: str):
    """Effective field and its origin for quota_windows."""
    spec = cfg.quota_windows.get(agent, {})
    origins = cfg.quota_origins.get(agent, {})
    if key in spec:
        return spec[key], origins.get(key, "toml")
    return None, "default"


def subscription_value(cfg: Config, agent: str, key: str, found: dict):
    """Effective field and its origin, including prices derived from a manual plan."""
    spec = cfg.subscriptions.get(agent, {})
    origins = cfg.subscription_origins.get(agent, {})
    if key in spec:
        return spec[key], origins.get(key, "toml")
    if key == "monthly_price_usd" and "plan" in spec:
        return known_monthly_price(agent, spec["plan"]), origins.get("plan", "toml")
    sub = found.get(agent, {})
    if key == "anchor_day":
        origin = "detected" if sub.get("cycle_source") == "subscription_date" else "default"
        return sub.get(key), origin
    if key in sub:
        return sub[key], "detected"
    return None, "default"


def antigravity_account_value(cfg: Config, email: str, key: str):
    """Effective field and its origin for antigravity_accounts.<email>."""
    norm_email = email.strip().lower()
    spec = cfg.antigravity_accounts.get(norm_email, {})
    origins = cfg.antigravity_account_origins.get(norm_email, {})
    if key in spec:
        return spec[key], origins.get(key, "toml")
    if key == "monthly_price_usd" and "plan" in spec:
        plan = spec["plan"]
        if plan == "none":
            return None, origins.get("plan", "toml")
        return known_monthly_price("antigravity", plan), origins.get("plan", "toml")
    return None, "default"
