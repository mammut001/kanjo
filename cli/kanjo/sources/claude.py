"""Claude Code: ``~/.claude/projects/<slug>/<session>.jsonl``, sub-agents in
``~/.claude/projects/<slug>/<session>/subagents/*.jsonl``, and nested workflow
sub-agents in ``~/.claude/projects/<slug>/<session>/subagents/**/agent-*.jsonl``
(e.g. ``subagents/workflows/wf_<id>/agent-<id>.jsonl``).

Streaming writes one line per content block, all carrying the same
``message.id`` and the same ``usage``; the last line of a message id wins
(ATTRIBUTION.md section 7). Tool calls are collected from every line, since
each line holds a different block.
"""

from __future__ import annotations

import fnmatch
import json
import os
import re
from typing import Any, Callable, Dict, Iterable, List, Optional, Set, Tuple

from .. import winsupport
from ..checkpoints import Checkpoints
from . import claude_side
from .base import Message, ParseError, Session, paths_from_args, parse_iso, relocated_dirs, short_title, unique

AGENT = "claude"
PATH_KEYS = {"file_path", "path", "notebook_path", "filepath", "directory", "dir", "cwd",
             "workdir", "paths", "target_file", "absolute_path"}
CMD_KEYS = {"command", "cmd"}
_TS = re.compile(rb'"timestamp"\s*:\s*"([^"]+)"')
_LINE_TIME = re.compile(rb'"uuid"\s*:\s*"([^"]+)"\s*,\s*"timestamp"\s*:\s*"([^"]+)"')
_ATTACHMENT_LINE = re.compile(rb'"type"\s*:\s*"attachment"\s*,\s*"uuid"\s*:\s*"([^"]+)"')
_LINE_PARENT = re.compile(rb'"parentUuid"\s*:\s*"([^"]+)"')


def _note_line_time(raw: bytes, when: Dict[str, float], via: Dict[str, Optional[str]]) -> None:
    if b'"uuid"' not in raw:
        return
    head = raw[:2048]
    att = _ATTACHMENT_LINE.search(head)
    if att:
        uid = att.group(1).decode("utf-8", "replace")
        par = _LINE_PARENT.search(head)
        via[uid] = par.group(1).decode("utf-8", "replace") if par else None
        return
    m = _LINE_TIME.search(head)
    if m:
        ts = parse_iso(m.group(2).decode("ascii", "replace"))
        if ts is not None:
            when[m.group(1).decode("utf-8", "replace")] = ts
        return
    if len(raw) <= 8192:
        try:
            obj = json.loads(raw)
        except ValueError:
            return
        if not isinstance(obj, dict):
            return
        uid = obj.get("uuid")
        if not isinstance(uid, str):
            return
        if obj.get("type") == "attachment":
            par = obj.get("parentUuid")
            via[uid] = par if isinstance(par, str) else None
        else:
            ts = parse_iso(obj.get("timestamp"))
            if ts is not None:
                when[uid] = ts


def _plain(value: Any) -> Any:
    """An id or name from the log, or None when it is a list or an object: those cannot be keys."""
    return value if isinstance(value, (str, int, float)) else None


def _request_start(parent: Optional[str], when: Dict[str, float],
                   via: Dict[str, Optional[str]]) -> Optional[float]:
    for _ in range(64):
        if parent is None:
            return None
        if parent in when:
            return when[parent]
        if parent not in via:
            return None
        parent = via[parent]
    return None


def roots() -> List[str]:
    # CLAUDE_CONFIG_DIR moves ~/.claude; its sessions live in <dir>/projects.
    return relocated_dirs("KANJO_CLAUDE_DIR", ["~/.claude/projects"], "CLAUDE_CONFIG_DIR", ["projects"])


def _walk(folder: str):
    """``os.walk`` that also lists folders whose path is over Windows' 260 characters, which a
    sub-agent folder of a deeply nested project easily is. Yields the path below ``folder``
    ("" for itself), the folder names and the file names."""
    root = winsupport.extended_path(folder) if os.name == "nt" else folder
    for path, folders, files in os.walk(root):
        folders.sort()
        yield "" if path == root else os.path.relpath(path, root), folders, files


def _folders(root: str) -> List[str]:
    for _, folders, _ in _walk(root):
        return [name for name in folders if not name.startswith(".")]
    return []


def _logs(names: List[str]) -> List[str]:
    return [name for name in fnmatch.filter(names, "*.jsonl") if not name.startswith(".")]


def discover(dirs: Optional[List[str]] = None) -> List[Tuple[str, Optional[str]]]:
    """[(file, parent session id for sub-agents)]"""
    found = []
    seen = set()
    for root in dirs if dirs is not None else roots():
        if not os.path.isdir(root):
            continue
        sessions, agents, nested = [], [], []
        for project in _folders(root):
            folder = os.path.join(root, project)
            _, names, files = next(_walk(folder), ("", [], []))
            sessions.extend((os.path.join(folder, name), None) for name in _logs(files))
            for parent in names:
                if parent.startswith("."):
                    continue
                sub_dir = os.path.join(folder, parent, "subagents")
                for inside, _, files in _walk(sub_dir):
                    if not inside:
                        agents.extend((os.path.join(sub_dir, name), parent) for name in _logs(files))
                        continue
                    nested.extend((os.path.join(sub_dir, inside, name), parent) for name in files
                                  if name.startswith("agent-") and name.endswith(".jsonl"))
        for path, parent in sorted(sessions) + sorted(agents) + sorted(nested):
            norm = os.path.normpath(path)
            if norm not in seen:
                seen.add(norm)
                found.append((path, parent))
    return found


def _user_text(message) -> Optional[str]:
    content = message.get("content") if isinstance(message, dict) else None
    if isinstance(content, str):
        text = content
    elif isinstance(content, list):
        text = None
        for block in content:
            if isinstance(block, dict) and block.get("type") == "text":
                text = block.get("text")
                break
            if isinstance(block, dict) and block.get("type") == "tool_result":
                return None
    else:
        return None
    if not isinstance(text, str):
        return None
    stripped = text.strip()
    if not stripped or stripped.startswith("Caveat:"):
        return None
    if stripped.startswith(("<local-command-caveat", "<local-command-stdout", "<task-notification")):
        return None
    m_cmd = re.search(r"<command-args>(.*?)</command-args>", stripped, re.DOTALL)
    if m_cmd and m_cmd.group(1).strip():
        return m_cmd.group(1).strip()
    return stripped


class _Log:
    """What the lines read so far say. ``state`` and ``restore`` carry it over to the next run
    (see ``checkpoints``); everything that follows from it is worked out in ``_session_of``."""

    def __init__(self, path: str, subagent_of: Optional[str]):
        self.path = path
        self.stem = os.path.splitext(os.path.basename(path))[0]
        self.session = Session(id=self.stem, agent=AGENT, file=path, subagent_of=subagent_of)
        self.messages: Dict[str, Message] = {}  # in the order of each id's first line
        self.tools: Dict[str, Set[str]] = {}
        self.branches: Dict[str, int] = {}
        self.when: Dict[str, float] = {}
        self.via: Dict[str, Optional[str]] = {}
        self.req_events: Dict[str, List[Tuple[float, Optional[str], object, str]]] = {}
        self.good = self.bad = 0
        self.snapshots: List[claude_side.Snapshot] = []
        self.stamped = b""

    def state(self) -> dict:
        """Plain JSON data. Ids come from the log and need not be strings, so no dict keys."""
        s = self.session
        stamp = _TS.search(self.stamped)
        return {
            "session": [s.id, s.started, s.ended, s.origin_ts, s.cwd, s.title, list(s.cwd_counts.items())],
            "messages": [[k, m.ts, m.model, m.input, m.output, m.cache_read, m.cache_write, m.cache_write_1h,
                          m.thinking, m.cwd, m.branch, m.key] for k, m in self.messages.items()],
            "tools": [[k, sorted(paths)] for k, paths in self.tools.items()],
            "branches": list(self.branches.items()),
            "when": list(self.when.items()),
            "via": list(self.via.items()),
            "requests": list(self.req_events.items()),
            "lines": [self.good, self.bad],
            "snapshots": [[s.at, s.start, s.usage] for s in self.snapshots],
            "stamp": stamp.group(1).decode("latin-1") if stamp else None,
        }

    def restore(self, state: dict) -> None:
        s = self.session
        s.id, s.started, s.ended, s.origin_ts, s.cwd, s.title, cwds = state["session"]
        s.cwd_counts = dict(cwds)
        self.messages = {row[0]: Message(*row[1:]) for row in state["messages"]}
        self.tools = {k: set(paths) for k, paths in state["tools"]}
        self.branches = dict(state["branches"])
        self.when = dict(state["when"])
        self.via = dict(state["via"])
        self.req_events = {k: [tuple(event) for event in events] for k, events in state["requests"]}
        self.good, self.bad = state["lines"]
        self.snapshots = [claude_side.Snapshot(*row) for row in state["snapshots"]]
        stamp = state["stamp"]
        self.stamped = b'"timestamp":"%s"' % stamp.encode("latin-1") if stamp else b""

    def read(self, lines: Iterable[bytes]) -> None:
        session, subagent_of = self.session, self.session.subagent_of
        messages, tools, branches, when, via, req_events = (
            self.messages, self.tools, self.branches, self.when, self.via, self.req_events)
        for raw in lines:
            if subagent_of is None:
                # Cheap tests only: the time is parsed when a snapshot needs it.
                if raw.startswith(b'{"type":"cost-state"'):
                    m_line = _TS.search(self.stamped)
                    latest = parse_iso(m_line.group(1).decode("ascii", "replace")) if m_line else None
                    snapshot = claude_side.read_snapshot(raw, latest)
                    if snapshot is not None:
                        self.snapshots.append(snapshot)
                        self.good += 1
                        continue
                elif b'"timestamp"' in raw:
                    self.stamped = raw
            if session.origin_ts is None:
                m_ts = _TS.search(raw[:4096])
                if m_ts:
                    session.origin_ts = parse_iso(m_ts.group(1).decode("ascii", "replace"))
            is_assistant = b'"assistant"' in raw
            want_user = session.title is None and b'"user"' in raw
            want_custom = b'"custom-title"' in raw
            if not is_assistant and not want_user and not want_custom:
                if self.good == 0 and self.bad == 0 and raw.strip():
                    # still validate that the file is JSON lines at all
                    try:
                        json.loads(raw)
                        self.good += 1
                    except ValueError:
                        self.bad += 1
                _note_line_time(raw, when, via)
                continue
            try:
                obj = json.loads(raw)
            except ValueError:
                self.bad += 1
                continue
            if not isinstance(obj, dict):
                self.bad += 1
                continue
            self.good += 1
            kind = obj.get("type")
            ts = parse_iso(obj.get("timestamp"))
            uid = obj.get("uuid")
            if kind == "attachment":
                if isinstance(uid, str):
                    par = obj.get("parentUuid")
                    via[uid] = par if isinstance(par, str) else None
                continue
            if isinstance(uid, str) and ts is not None:
                when[uid] = ts
            cwd = obj.get("cwd")
            if not isinstance(cwd, str):
                cwd = None
            if kind == "custom-title":
                ct = obj.get("customTitle")
                if isinstance(ct, str):
                    t = short_title(ct)
                    if t:
                        session.title = t
                continue
            if kind == "user":
                if not obj.get("isMeta"):
                    raw_text = _user_text(obj.get("message"))
                    if raw_text:
                        if "This session is being continued from a previous conversation that ran out of context" in raw_text:
                            if session.title is None:
                                summary_title = short_title(raw_text)
                                if summary_title:
                                    session.title = summary_title
                        elif session.title is None:
                            t = short_title(raw_text)
                            if t:
                                session.title = t
                session.note_time(ts)
                session.note_cwd(cwd, 0)
                continue
            if kind != "assistant":
                continue
            msg = obj.get("message") or {}
            if not isinstance(msg, dict):
                continue
            session.note_time(ts)
            branch = _plain(obj.get("gitBranch")) or None
            # tool calls: content blocks plus the wire-level inputs (which keep
            # the real "cd /abs/path && ..." prefix the transcript strips)
            content = msg.get("content")
            wire = obj.get("wireToolInputs")
            if not isinstance(wire, dict):
                wire = {}
            if isinstance(content, list):
                for block in content:
                    if not isinstance(block, dict) or block.get("type") != "tool_use":
                        continue
                    tid = _plain(block.get("id")) or "%s:%d" % (obj.get("uuid"), len(tools))
                    found = paths_from_args(block.get("input"), cwd, PATH_KEYS, CMD_KEYS)
                    found += paths_from_args(wire.get(tid), cwd, PATH_KEYS, CMD_KEYS)
                    if tid not in tools:
                        tools[tid] = set()
                    tools[tid].update(found)
            usage = msg.get("usage")
            if not isinstance(usage, dict) or ts is None:
                continue
            mid = _plain(msg.get("id")) or _plain(uid)
            details = usage.get("output_tokens_details") or {}
            cache = usage.get("cache_creation") or {}
            model = _plain(msg.get("model")) or "unknown"
            if usage.get("speed") == "fast" and str(model).startswith("claude-"):
                model = "%s-fast" % model
            try:
                m = Message(
                    ts=ts,
                    model=model,
                    input=int(usage.get("input_tokens") or 0),
                    output=int(usage.get("output_tokens") or 0),
                    cache_read=int(usage.get("cache_read_input_tokens") or 0),
                    cache_write=int(usage.get("cache_creation_input_tokens") or 0),
                    cache_write_1h=int(cache.get("ephemeral_1h_input_tokens") or 0) if isinstance(cache, dict) else 0,
                    thinking=int(details.get("thinking_tokens") or 0) if isinstance(details, dict) else 0,
                    cwd=cwd,
                    branch=branch,
                    key="claude:%s" % mid if mid else None,
                )
            except (TypeError, ValueError, OverflowError):
                continue
            k = mid or "line:%d" % len(messages)
            messages[k] = m  # last line of a message id wins
            request_id = _plain(obj.get("requestId")) or _plain(obj.get("request_id"))
            req_key = request_id or mid or k
            req_events.setdefault(req_key, []).append(
                (ts, _plain(obj.get("parentUuid")), obj.get("thinkingDurationMs"), k)
            )
            if cwd:
                session.note_cwd(cwd)
            if branch:
                branches[branch] = branches.get(branch, 0) + 1
            if _plain(obj.get("sessionId")) and subagent_of is None:
                session.id = obj["sessionId"]


def parse_file(path: str, subagent_of: Optional[str] = None,
               read_sub_agent: Optional[Callable[[str, str], Session]] = None,
               checkpoints: Optional[Checkpoints] = None) -> Session:
    """``read_sub_agent(path, session id)`` supplies the session's sub-agent logs when its side
    calls are worked out; by default they are parsed here. With ``checkpoints`` only the new
    part of a log that keeps growing is read."""
    log = _Log(path, subagent_of)
    try:
        handle = open(path, "rb")
    except OSError as exc:
        raise ParseError(str(exc))
    with handle:
        mark = checkpoints.open(AGENT, path, subagent_of, handle) if checkpoints else None
        if mark is None:
            log.read(handle)
        else:
            if mark.state is not None:
                try:
                    log.restore(mark.state)
                except Exception:  # whatever is wrong with it, the log itself is still there
                    log = _Log(path, subagent_of)
                    mark.restart()
            log.read(mark.lines(log.state))
    return _session_of(log, read_sub_agent or parse_file)


def _session_of(log: _Log, read_sub_agent: Callable[[str, str], Session]) -> Session:
    session, messages, tools, branches = log.session, log.messages, log.tools, log.branches
    if log.good == 0 and log.bad > 0:
        raise ParseError("no valid JSON lines")
    for group in log.req_events.values():
        end = max(ev_ts for ev_ts, _, _, _ in group)
        first = None
        for ev_ts, _, think_ms, _ in group:
            if think_ms:
                try:
                    tms = float(think_ms)
                except (TypeError, ValueError):
                    continue
                if tms > 0:
                    first = ev_ts - tms / 1000.0
                    break
        start = _request_start(group[0][1], log.when, log.via)
        gen = ttft = None
        if first is not None and end > first:
            gen = end - first
            if start is not None and first >= start:
                ttft = first - start
        elif start is not None and end > start:
            gen = end - start
        if gen:
            gen_s = round(gen, 3)
            ttft_s = round(ttft, 3) if ttft is not None else None
            for _, _, _, k in group:
                m = messages.get(k)
                if m is not None:
                    m.gen_s = gen_s
                    m.ttft_s = ttft_s
    session.messages = list(messages.values())
    if log.snapshots:
        session.messages += claude_side.side_messages(
            log.path, log.snapshots, session.messages, session.origin_ts,
            lambda sub: read_sub_agent(sub, log.stem).messages)
    session.tool_paths = [unique(sorted(paths)) for paths in tools.values() if paths]
    if branches:
        session.branch = max(branches.items(), key=lambda kv: kv[1])[0]
    if session.subagent_of:
        session.id = "%s/%s" % (session.subagent_of, log.stem)
    return session
