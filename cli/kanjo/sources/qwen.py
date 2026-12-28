"""Qwen Code: ``~/.qwen/usage/token-usage-YYYY-MM.jsonl`` and ``~/.qwen/projects/*/chats/<sessionId>.jsonl``.

Per-request token usage is logged to monthly JSONL files in ``usage/``.
Session working directories, git branches, and timestamps are recorded in
the per-session chat logs under ``projects/<slug>/chats/<sessionId>.jsonl``
(and ``usage_record.jsonl``).

File->Session Mapping and Cache Invalidation:
Because monthly usage files contain multiple sessions, each session is
identified and cached by its per-session chat file (``chats/<sessionId>.jsonl``).
This ensures:
1. One Session per sessionId is discovered and returned.
2. Changes to an active session invalidate only that session's cache entry
   in ``cache.py``, rather than invalidating the entire month of sessions.
3. Accurate repository and git branch attribution from per-message transcript
   headers.

A session with no chat transcript is also discovered as
``<newest usage file holding it>::<sessionId>`` (the shape the SQLite sources
use), so every such session in a monthly file is billed, not just the first.
The plain usage-file and ``<sid>.runtime.json`` entries are still emitted and
parse as before, so existing parse-cache entries and ledger ids are untouched.
"""

from __future__ import annotations

import glob
import json
import os
from typing import Dict, List, Optional, Set, Tuple

from .. import winsupport
from .base import Message, ParseError, Session, env_dirs, parse_iso, short_title, token_count

AGENT = "qwen"

# In-memory cache for parsed token-usage files: (filepath, mtime_ns, size) -> [records]
_USAGE_CACHE: Dict[Tuple[str, int, int], List[dict]] = {}
# filepath -> (records list it was built from, {sessionId: [records in file order]})
_USAGE_BY_SID: Dict[str, Tuple[List[dict], Dict[str, List[dict]]]] = {}
# root -> its usage files, as the last discover() found them
_USAGE_FILES: Dict[str, List[str]] = {}


def roots() -> List[str]:
    return env_dirs("KANJO_QWEN_DIR", ["~/.qwen"])


def _find_usage_files(root: str) -> List[str]:
    candidates = []
    # ~/.qwen/usage/token-usage-*.jsonl
    candidates.extend(glob.glob(os.path.join(glob.escape(root), "usage", "token-usage-*.jsonl")))
    # Direct token-usage-*.jsonl in root
    candidates.extend(glob.glob(os.path.join(glob.escape(root), "token-usage-*.jsonl")))
    # Any token-usage-*.jsonl recursively
    if not candidates:
        candidates.extend(glob.glob(os.path.join(glob.escape(root), "**", "token-usage-*.jsonl"), recursive=True))
    return sorted(set(candidates))


def _read_usage_records(path: str) -> List[dict]:
    try:
        st = os.stat(path)
    except OSError:
        return []
    key = (path, st.st_mtime_ns, st.st_size)
    if key in _USAGE_CACHE:
        return _USAGE_CACHE[key]
    records = []
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                try:
                    records.append(json.loads(line))
                except ValueError:
                    continue
    except OSError as exc:
        winsupport.note_unread(path, exc)
        return []
    _USAGE_CACHE[key] = records
    return records


def _usage_by_sid(path: str) -> Dict[str, List[dict]]:
    """``_read_usage_records`` grouped by sessionId, built once per file version."""
    records = _read_usage_records(path)
    cached = _USAGE_BY_SID.get(path)
    if cached is not None and cached[0] is records:
        return cached[1]
    by_sid: Dict[str, List[dict]] = {}
    for rec in records:
        if isinstance(rec, dict) and isinstance(rec.get("sessionId"), str):
            by_sid.setdefault(rec["sessionId"], []).append(rec)
    _USAGE_BY_SID[path] = (records, by_sid)
    return by_sid


def usage_count(chat_path: str) -> int:
    """How many billed requests the usage files hold for a chat; 0 for any other file.

    They are written after the chat, to other files: a chat that did not change may
    still have usage that was not there when it was parsed.
    """
    folder, name = os.path.split(os.path.abspath(chat_path))
    if not name.endswith(".jsonl") or name.startswith("token-usage-") or os.path.basename(folder) != "chats":
        return 0
    # Other agents have "chats" folders too: only a file inside a Qwen folder counts.
    root = next((r for r in map(os.path.abspath, roots()) if folder.startswith(os.path.join(r, ""))), None)
    if root is None:
        return 0
    sid = os.path.splitext(name)[0]
    usage_files = _USAGE_FILES[root] if root in _USAGE_FILES else _find_usage_files(root)
    return sum(len(_usage_by_sid(path).get(sid, ())) for path in usage_files)


def discover(dirs: Optional[List[str]] = None) -> List[Tuple[str, Optional[str]]]:
    """[(session_file_path, parent session id)]"""
    found = []
    seen = set()
    seen_sids = set()

    for root in dirs if dirs is not None else roots():
        if not os.path.isdir(root):
            continue

        # 1. Discover per-session chat transcript files
        chat_patterns = [
            ("projects", "*", "chats", "*.jsonl"),
            ("*", "chats", "*.jsonl"),
            ("chats", "*.jsonl"),
        ]
        for pattern in chat_patterns:
            for path in sorted(winsupport.glob_below(root, *pattern)):
                real = os.path.realpath(path)
                if real in seen:
                    continue
                seen.add(real)
                sid = os.path.splitext(os.path.basename(path))[0]
                seen_sids.add(sid)
                found.append((path, None))

        # 2. Check token-usage files for any session not having a chat file
        newest: Dict[str, str] = {}  # sessionId -> last usage file that has it
        usage_files = _USAGE_FILES[os.path.abspath(root)] = _find_usage_files(root)
        for u_path in usage_files:
            for rec in _read_usage_records(u_path):
                if not isinstance(rec, dict):
                    continue
                sid = rec.get("sessionId")
                if isinstance(sid, str) and sid in newest:
                    newest[sid] = u_path
                elif isinstance(sid, str) and sid and sid not in seen_sids:
                    seen_sids.add(sid)
                    # Also bills runtime-only sessions (their runtime.json entry
                    # parses to an empty "<sid>.runtime"); move this line into the
                    # else branch below to leave them unbilled.
                    newest[sid] = u_path
                    # Check if a runtime.json file exists for this session
                    r_candidates = winsupport.glob_below(root, "projects", "*", "chats", f"{sid}.runtime.json")
                    if r_candidates:
                        real = os.path.realpath(r_candidates[0])
                        if real not in seen:
                            seen.add(real)
                            found.append((r_candidates[0], None))
                    else:
                        real = os.path.realpath(u_path)
                        if real not in seen:
                            seen.add(real)
                            found.append((u_path, None))

        # Every session above is billed by "<newest usage file with it>::<sessionId>",
        # the shape the SQLite sources use. The entries above are unchanged, so the
        # caches and ledger rows they own keep their identity; a plain usage file
        # still parses to one adopted session, which merges by id with this one.
        for sid, u_path in newest.items():
            if "::" not in u_path:
                found.append(("%s::%s" % (u_path, sid), None))

    return found


def _locate_qwen_root(path: str) -> str:
    """Ascend from path until finding ~/.qwen or directory containing projects/usage."""
    cur = winsupport.dirname(winsupport.abspath(path))
    while cur:
        parent = winsupport.dirname(cur)
        if cur == parent:
            break
        if os.path.isdir(winsupport.join(cur, "usage")) or os.path.isdir(winsupport.join(cur, "projects")):
            return cur
        cur = parent
    explicit = os.environ.get("KANJO_QWEN_DIR")
    if explicit:
        return winsupport.expanduser(explicit)
    # A file that is not inside a Qwen tree must not pull in the real ~/.qwen
    # while tests have relocated the ledger.
    data = os.environ.get("KANJO_DATA_DIR")
    if data:
        return os.path.join(winsupport.expanduser(data), "no-qwen")
    return winsupport.expanduser("~/.qwen")


def parse_file(path: str, subagent_of: Optional[str] = None) -> Session:
    file_path, usage_sid = path, None
    head, sep, tail = path.partition("::")
    if sep and tail and os.path.basename(head).startswith("token-usage-"):
        file_path, usage_sid = head, tail  # "<usage file>::<sessionId>" from discover()
    root = _locate_qwen_root(file_path)
    base_name = os.path.basename(file_path)
    sid = usage_sid or os.path.splitext(base_name)[0]

    session = Session(id=sid, agent=AGENT, file=path, subagent_of=subagent_of)

    # 1. Parse chat transcript if this is a chat file or one exists
    chat_path = None
    if usage_sid is None and path.endswith(".jsonl") and not base_name.startswith("token-usage-"):
        chat_path = path
    else:
        candidates = winsupport.glob_below(root, "projects", "*", "chats", f"{sid}.jsonl")
        if candidates:
            chat_path = winsupport.openable_path(candidates[0])

    branches: Dict[str, int] = {}
    if chat_path and os.path.isfile(chat_path):
        try:
            with open(chat_path, "r", encoding="utf-8", errors="replace") as handle:
                for line in handle:
                    line = line.strip()
                    if not line:
                        continue
                    try:
                        obj = json.loads(line)
                    except ValueError:
                        continue
                    if not isinstance(obj, dict):
                        continue
                    ts = parse_iso(obj.get("timestamp"))
                    if session.origin_ts is None and ts is not None:
                        session.origin_ts = ts
                    session.note_time(ts)

                    cwd = obj.get("cwd")
                    if isinstance(cwd, str) and cwd:
                        session.note_cwd(cwd)

                    branch = obj.get("gitBranch")
                    if isinstance(branch, str) and branch:
                        branches[branch] = branches.get(branch, 0) + 1

                    if session.title is None and obj.get("type") == "user":
                        msg = obj.get("message")
                        if isinstance(msg, dict):
                            parts = msg.get("parts")
                            if isinstance(parts, list):
                                for part in parts:
                                    if isinstance(part, dict) and part.get("text"):
                                        t = short_title(part.get("text"))
                                        if t:
                                            session.title = t
                                            break
        except OSError as exc:
            raise ParseError("cannot read chat transcript: %s" % exc)

    if branches:
        session.branch = max(branches.items(), key=lambda kv: kv[1])[0]

    # 2. Fallbacks for cwd and branch from runtime.json or usage_record.jsonl
    if session.cwd is None:
        runtime_files = winsupport.glob_below(root, "projects", "*", "chats", f"{sid}.runtime.json")
        for rf in runtime_files:
            try:
                with open(winsupport.openable_path(rf), "r", encoding="utf-8") as handle:
                    data = json.load(handle)
                if isinstance(data, dict) and data.get("work_dir"):
                    session.note_cwd(data["work_dir"])
                    break
            except OSError as exc:
                winsupport.note_unread(rf, exc)
            except ValueError:
                pass

    if session.cwd is None:
        rec_path = os.path.join(root, "usage_record.jsonl")
        if os.path.isfile(rec_path):
            try:
                with open(rec_path, "r", encoding="utf-8", errors="replace") as handle:
                    for line in handle:
                        try:
                            d = json.loads(line)
                            if d.get("sessionId") == sid and d.get("project"):
                                session.note_cwd(d["project"])
                                break
                        except ValueError:
                            continue
            except OSError as exc:
                winsupport.note_unread(rec_path, exc)

    # 3. Read billed token requests from usage/token-usage-*.jsonl
    usage_files = _find_usage_files(root)
    # If path itself is a token-usage file, make sure it is included
    if base_name.startswith("token-usage-") and file_path not in usage_files:
        usage_files.append(file_path)

    for u_path in usage_files:
        records = _read_usage_records(u_path) if usage_sid is None else _usage_by_sid(u_path).get(usage_sid, [])
        for rec in records:
            if not isinstance(rec, dict):
                continue
            rec_sid = rec.get("sessionId")
            # If path was a token-usage file and we didn't have a specific sid, adopt first sid
            if usage_sid is None and base_name.startswith("token-usage-") and sid.startswith("token-usage-") and rec_sid:
                sid = rec_sid
                session.id = sid

            if rec_sid != sid:
                continue

            ts = parse_iso(rec.get("timestamp"))
            session.note_time(ts)

            model = rec.get("model") or "qwen"
            inp = token_count(rec.get("inputTokens"))
            out = token_count(rec.get("outputTokens"))
            cached = token_count(rec.get("cachedTokens"))
            thoughts = token_count(rec.get("thoughtsTokens"))

            # Follow base.py semantics: input is non-cached input tokens,
            # output includes thinking tokens, cache_read is cached tokens.
            non_cached_in = max(0, inp - cached)
            req_id = rec.get("id") or "req_%d" % len(session.messages)
            key = f"qwen:{sid}:{req_id}"

            session.messages.append(
                Message(
                    ts=ts or session.origin_ts or 0.0,
                    model=str(model),
                    input=non_cached_in,
                    output=out,
                    cache_read=cached,
                    cache_write=0,
                    thinking=thoughts,
                    cwd=session.cwd,
                    branch=session.branch,
                    key=key,
                )
            )

    if usage_sid is not None and not session.messages:
        # As in the SQLite sources: an error row keeps the session's ledger history;
        # an empty row would detach this path from it.
        raise ParseError("session %s not found in Qwen usage logs" % usage_sid)
    return session
