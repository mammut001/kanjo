"""Trae and Trae CN: renderer logs under ``~/Library/Application Support/Trae/logs``
and ``~/Library/Application Support/Trae CN/logs``.

Trae keeps its session database SQLCipher-encrypted, so token counts are not
readable locally and no plain-text log carries them. What the renderer log does
carry is one metadata event per agent turn (session id, message id, creation
time, the model and the user's prompt), the repository the window is bound to
(``setRepoInfo``) and the credits balance the app refreshes after a billed
mutation. Sessions are therefore billed in credits: every drop between two
consecutive balance snapshots is charged to the session that was active when the
newer snapshot was written. The balance is account-wide, so that attribution is
an approximation, and a drop whose session has no turn in the logs is dropped
rather than guessed.

Each log file holds many sessions, so ``discover`` yields ``<log path>::<session id>``
keys (the same shape Qoder IDE uses) and ``parse_file`` reads one session out of
the file.
"""

from __future__ import annotations

import glob
import json
import os
import re
from typing import Dict, List, Optional, Tuple

from .. import winsupport
from .base import Message, ParseError, Session, clean_title, parse_iso, split_path_list

AGENT = "trae"

_LINE_RE = re.compile(r"^(\d{4}-\d{2}-\d{2}T[\d:.]+(?:[+-]\d{2}:\d{2}|Z)) \[\w+\] (.*)$")
_SESSION_RE = re.compile(r'"(?:sessionId|session_id|currentSessionId)":"([0-9A-Za-z_-]{8,64})"')
_CREDITS_RE = re.compile(r"credits mutation refresh completed (\{.*\})\s*$")
_REPO_RE = re.compile(r"setRepoInfo called: (\{.*\})\s*$")
_METADATA_RE = re.compile(r"received metadata (\{.*\})\s*$")

# One log file is read once per process even though every session in it is
# parsed separately; one root is scanned once for the credits series.
_FILE_CACHE: Dict[str, Tuple[tuple, dict]] = {}
_ROOT_CACHE: Dict[str, Tuple[tuple, dict]] = {}


def roots(agent: str = AGENT) -> List[str]:
    if agent == "trae_cn":
        env_val = os.environ.get("KANJO_TRAE_CN_DIR")
        default = "~/Library/Application Support/Trae CN/logs"
    else:
        env_val = os.environ.get("KANJO_TRAE_DIR")
        default = "~/Library/Application Support/Trae/logs"

    if env_val:
        return [winsupport.abspath(winsupport.expanduser(p)) for p in split_path_list(env_val) if p]
    if os.environ.get("KANJO_DATA_DIR"):
        return []
    if winsupport.is_windows():
        # The desktop app is macOS-only here; an explicit KANJO_TRAE*_DIR is the
        # only way to scan logs copied from another machine.
        return []
    return [winsupport.abspath(winsupport.expanduser(default))]


def _log_files(root: str) -> List[str]:
    patterns = (
        os.path.join(glob.escape(root), "*", "window*", "renderer.log"),
        os.path.join(glob.escape(root), "*", "renderer.log"),
        os.path.join(glob.escape(root), "window*", "renderer.log"),
        os.path.join(glob.escape(root), "renderer.log"),
    )
    found: List[str] = []
    for pattern in patterns:
        for path in sorted(glob.glob(pattern)):
            if os.path.isfile(path) and path not in found:
                found.append(path)
    return found


def _number(value) -> Optional[float]:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    val = float(value)
    return val if val == val and val not in (float("inf"), float("-inf")) else None


def _model_name(info) -> Optional[str]:
    if not isinstance(info, dict):
        return None
    for key in ("model_name", "config_name", "display_model_name"):
        value = info.get(key)
        if isinstance(value, str) and value.strip():
            return value.strip()
    return None


def _prompt_text(context) -> Optional[str]:
    if not isinstance(context, dict):
        return None
    parsed = context.get("parsed_query")
    if isinstance(parsed, list):
        for part in parsed:
            if isinstance(part, str) and part.strip():
                return part
    query = context.get("query")
    if isinstance(query, str) and query.strip():
        try:
            blocks = json.loads(query)
        except (ValueError, TypeError):
            return query
        if isinstance(blocks, list):
            for block in blocks:
                if isinstance(block, dict):
                    data = block.get("data")
                    content = data.get("content") if isinstance(data, dict) else None
                    if isinstance(content, str) and content.strip():
                        return content
    return None


def _signature(path: str) -> Optional[tuple]:
    try:
        st = os.stat(path)
    except OSError:
        return None
    return (st.st_size, st.st_mtime_ns)


def _read_file(path: str) -> dict:
    sig = _signature(path)
    if sig is None:
        raise ParseError(f"cannot read Trae log {path}")
    cached = _FILE_CACHE.get(path)
    if cached is not None and cached[0] == sig:
        return cached[1]

    try:
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            lines = handle.read().splitlines()
    except OSError as exc:
        raise ParseError(f"cannot read Trae log {path}: {exc}")

    turns: Dict[str, Dict[str, dict]] = {}
    repos: Dict[str, str] = {}
    snapshots: List[Tuple[float, Optional[str], float]] = []
    clock = 0.0
    active: Optional[str] = None
    window_repo: Optional[str] = None

    for line in lines:
        match = _LINE_RE.match(line)
        if not match:
            continue
        line_ts = parse_iso(match.group(1))
        clock = line_ts if line_ts is not None else clock
        body = match.group(2)

        session_match = _SESSION_RE.search(body)
        if session_match:
            active = session_match.group(1)

        if "received metadata" in body:
            payload = _METADATA_RE.search(body)
            if not payload:
                continue
            try:
                obj = json.loads(payload.group(1))
            except (ValueError, TypeError):
                continue
            if not isinstance(obj, dict):
                continue
            sid = obj.get("sessionId") or obj.get("session_id")
            if not isinstance(sid, str) or not sid:
                continue
            active = sid
            mid = obj.get("message_id") or obj.get("turn_id") or obj.get("created_at")
            if not isinstance(mid, (str, int)):
                continue
            created = obj.get("created_at")
            ts = (float(created) / 1000.0
                  if isinstance(created, (int, float)) and not isinstance(created, bool)
                  else line_ts)
            context = obj.get("user_message_context")
            turn = turns.setdefault(sid, {}).setdefault(str(mid), {"ts": ts})
            if ts is not None and (turn.get("ts") is None or ts < turn["ts"]):
                turn["ts"] = ts
            model = _model_name(context.get("model_info") if isinstance(context, dict) else None)
            if model:
                turn["model"] = model
            prompt = _prompt_text(context)
            if prompt and not turn.get("prompt"):
                turn["prompt"] = prompt
            if window_repo:
                turn["repo"] = window_repo
            continue

        if "setRepoInfo called" in body:
            payload = _REPO_RE.search(body)
            if not payload:
                continue
            try:
                obj = json.loads(payload.group(1))
            except (ValueError, TypeError):
                continue
            if not isinstance(obj, dict):
                continue
            repo = obj.get("repoPath")
            if not isinstance(repo, str) or not repo:
                continue
            window_repo = repo
            sid = obj.get("currentSessionId")
            if isinstance(sid, str) and sid:
                repos[sid] = repo
            continue

        if "credits mutation refresh completed" in body:
            payload = _CREDITS_RE.search(body)
            if not payload:
                continue
            try:
                obj = json.loads(payload.group(1))
            except (ValueError, TypeError):
                continue
            if not isinstance(obj, dict):
                continue
            remaining = _number(obj.get("remaining"))
            if remaining is not None:
                snapshots.append((clock, active, remaining))

    data = {"turns": turns, "repos": repos, "snapshots": snapshots, "sig": sig}
    _FILE_CACHE[path] = (sig, data)
    return data


def _read_root(root: str) -> dict:
    """Every log file of one install plus the credits charged per session.

    The balance is account-wide, so the series has to run across launches: a
    drop between the last snapshot of one launch and the first of the next is
    charged to whoever was active at the newer snapshot. Windows open at the same
    time log the same balance to files of their own, so snapshots go by time, not
    by file. A session resumed after a restart is in several files; each drop
    counts in the one that logged it: ``credits`` is keyed by (log path, session id).
    """
    paths = _log_files(root)
    sigs = []
    files: Dict[str, dict] = {}
    for path in paths:
        try:
            data = _read_file(path)
        except ParseError:
            continue
        files[path] = data
        sigs.append((path, data["sig"]))
    sig = tuple(sigs)
    cached = _ROOT_CACHE.get(root)
    if cached is not None and cached[0] == sig:
        return cached[1]

    credits: Dict[Tuple[str, str], float] = {}
    previous: Optional[float] = None
    timeline = [(ts, path, active, remaining) for path in sorted(files)
                for ts, active, remaining in files[path]["snapshots"]]
    timeline.sort(key=lambda snapshot: snapshot[0])
    for _ts, path, active, remaining in timeline:
        if previous is not None and remaining < previous and active:
            if active not in files[path]["turns"]:  # opened here, but its turns are in an older log
                path = next((p for p in sorted(files, reverse=True) if active in files[p]["turns"]), path)
            credits[(path, active)] = credits.get((path, active), 0.0) + (previous - remaining)
        previous = remaining

    data = {"files": files, "credits": credits}
    _ROOT_CACHE[root] = (sig, data)
    return data


def _root_of(log_path: str) -> Optional[str]:
    """The outermost directory whose log glob lists ``log_path``.

    A launch directory and the logs directory above it both match, and the
    credits series has to run over the whole install, so the highest match wins.
    """
    found = None
    directory = os.path.dirname(log_path)
    for _ in range(4):
        if not directory or directory == os.path.dirname(directory):
            break
        if log_path in _log_files(directory):
            found = directory
        directory = os.path.dirname(directory)
    return found


def discover(dirs: Optional[List[str]] = None, agent: str = AGENT) -> List[Tuple[str, Optional[str]]]:
    """[(<log path>::<session id>, None)] for every session with at least one turn."""
    found: List[Tuple[str, Optional[str]]] = []
    seen = set()
    for root in dirs if dirs is not None else roots(agent=agent):
        if not os.path.isdir(root):
            continue
        data = _read_root(root)
        for path in sorted(data["files"]):
            for sid in data["files"][path]["turns"]:
                key = f"{path}::{sid}"
                if key not in seen:
                    seen.add(key)
                    found.append((key, None))
    return found


def parse_file(path: str, subagent_of: Optional[str] = None, agent: str = AGENT) -> Session:
    if "::" in path:
        log_path, sid = path.split("::", 1)
    else:
        log_path, sid = path, None

    data = _read_file(log_path)
    actual_agent = "trae_cn" if ("Trae CN" in log_path or agent == "trae_cn") else "trae"
    if sid is None:
        # A bare log path holds many sessions; take the first one that has turns.
        for candidate in data["turns"]:
            sid = candidate
            break
    if sid is None or sid not in data["turns"]:
        raise ParseError(f"no Trae session {sid or ''} in {log_path}")

    session = Session(id=sid, agent=actual_agent, file=path, subagent_of=subagent_of)

    messages: List[Message] = []
    for mid, turn in sorted(data["turns"][sid].items(), key=lambda kv: (kv[1].get("ts") or 0.0, kv[0])):
        ts = turn.get("ts")
        if ts is not None:
            if session.origin_ts is None:
                session.origin_ts = ts
            session.note_time(ts)
        if not session.title and turn.get("prompt"):
            session.title = clean_title(turn["prompt"])
        messages.append(
            Message(
                ts=ts or session.origin_ts or 0.0,
                model=turn.get("model") or "unknown",
                cwd=turn.get("repo"),
                key=f"{actual_agent}:{sid}:{mid}",
            )
        )

    if not messages:
        raise ParseError(f"no Trae turns for session {sid} in {log_path}")

    repo = data["repos"].get(sid) or messages[-1].cwd
    if repo:
        session.note_cwd(repo)
    for message in messages:
        message.cwd = session.cwd

    # The balance drop is charged to the session as a whole; it lands on the last
    # turn so the session total stays right without inventing a turn of its own.
    root = _root_of(log_path)
    charged = _read_root(root)["credits"].get((log_path, sid), 0.0) if root else 0.0
    messages[-1].credits = round(charged, 6)

    session.messages = messages
    return session
