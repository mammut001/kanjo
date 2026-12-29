"""Per-file parse cache.

Parsing ~10 GB of logs takes tens of seconds; most files never change after
their session ends. Parsed sessions are cached per file, keyed by size and
mtime (plus the ``-wal`` file for SQLite), in
``$KANJO_CACHE_DIR`` or ``~/.cache/kanjo/parse-cache-v<N>.json``.
Only derived numbers and paths are stored, never conversation text other than
the 80-character session title.
"""

from __future__ import annotations

import hashlib
import json
import os
import re
import stat
import tempfile
import time
import zlib
from typing import Callable, Dict, Iterable, List, Optional, Set, Tuple

from . import wsl
from .sources.base import Message, ParseError, Session, repair_text

CACHE_VERSION = 11  # 10: Codex fast and ultrafast tiers; 11: odd times and counts in logs, Copilot after a
# resume, Hermes providers, Trae credits
REPO_CACHE_VERSION = 3  # 3: git files that could not be read; folder names like next.js; git config escapes
NEGATIVE_TTL_MIN = 1800.0  # 30 min
NEGATIVE_TTL_MAX = 7200.0  # 2 h


def _negative_ttl(path: str) -> float:
    return NEGATIVE_TTL_MIN + (zlib.crc32(path.encode("utf-8", "surrogatepass")) % 10_000) / 10_000 * (NEGATIVE_TTL_MAX - NEGATIVE_TTL_MIN)


_MSG_FIELDS = ("ts", "model", "input", "output", "cache_read", "cache_write", "cache_write_1h",
               "thinking", "cwd", "branch", "key", "account", "gen_s", "ttft_s", "credits")
_FILE_LIKE = re.compile(r"[^.]\.[A-Za-z0-9]{1,10}$")


def _cache_dir() -> str:
    explicit = os.environ.get("KANJO_CACHE_DIR")
    if explicit:
        return os.path.expanduser(explicit)
    from . import winsupport
    return winsupport.kanjo_cache_dir()


def source_path(path: str) -> str:
    """Return the backing file of a discovered session."""
    head, delimiter, _ = path.partition("::")
    if delimiter and (head.endswith((".db", ".sqlite", ".sqlite3", ".jsonl")) or os.path.isfile(head)):
        return head
    return path


# Log file -> the file next to its session that holds the project folder and title
# (Grok, Grok, Copilot, Kimi).
_SIDE_FILES = {"updates.jsonl": "summary.json", "usage.json": "summary.json",
               "events.jsonl": "workspace.yaml", "wire.jsonl": "state.json"}


def _side_sig(path: str):
    """What a parser reads for ``path`` from other files, which may be written later."""
    folder, name = os.path.split(path)
    side = _SIDE_FILES.get(name)
    if side is None:
        from .sources.qwen import usage_count
        return usage_count(path) or None
    if os.path.basename(os.path.dirname(folder)) == "agents":  # Kimi subagents
        folder = os.path.dirname(os.path.dirname(folder))
    try:
        st = os.stat(os.path.join(folder, side))
    except OSError:
        return None
    return [st.st_size, st.st_mtime_ns]


def _side_file_lost(old, new, path: str) -> bool:
    """Whether the log is unchanged and only its side file was deleted or lost records.
    Reading the log again would then forget what is already known."""
    if not (isinstance(old, list) and new and len(old) == 2 and old[0] == new[0] and old[1]):
        return False
    if isinstance(old[1], int):  # Qwen's record count
        return (new[1] or 0) < old[1]
    return new[1] is None and os.path.basename(source_path(path)) in _SIDE_FILES


def side_file_missing(path: str) -> bool:
    """Whether ``path`` is a log of an agent that writes a side file, and it is not there now."""
    return os.path.basename(path) in _SIDE_FILES and _side_sig(path) is None


def _signature(path: str) -> Optional[list]:
    stat_path = source_path(path)
    try:
        st = os.stat(stat_path)
    except OSError:
        return None
    main_sig = [st.st_size, st.st_mtime_ns]
    if stat_path.endswith((".db", ".sqlite", ".sqlite3")):
        try:
            real = os.path.realpath(stat_path) if os.path.islink(stat_path) else stat_path
            st_wal = os.stat(real + "-wal")
            wal_sig = [st_wal.st_size, st_wal.st_mtime_ns]
        except OSError:
            wal_sig = None
    elif stat.S_ISDIR(st.st_mode):
        # A session directory (QwenWork): its own stat does not change when
        # segment files grow or appear, so fold in every segment's stat.
        wal_sig = []
        for sub in ("segments", ""):
            seg_dir = os.path.join(stat_path, sub) if sub else stat_path
            try:
                names = sorted(n for n in os.listdir(seg_dir) if n.endswith(".jsonl"))
            except OSError:
                continue
            for name in names:
                try:
                    st_seg = os.stat(os.path.join(seg_dir, name))
                except OSError:
                    continue
                wal_sig.append([sub, name, st_seg.st_size, st_seg.st_mtime_ns])
    else:
        wal_sig = _side_sig(stat_path)
    return [main_sig, wal_sig]


# The file could not be read just then: another program (antivirus, backup) had it open, or its
# drive was away. Such an error says nothing about what is in the file.
_NOT_READABLE = re.compile(r"\[(?:Errno|WinError) \d+\]|database (?:table )?is locked|"
                           r"unable to open database|disk I/O error")


def not_readable(error: object) -> bool:
    """Whether ``error``, an exception or its text, says that a file could not be read just then."""
    return bool(error) and _NOT_READABLE.search(str(error)) is not None


def _dump_message(m: Message) -> list:
    """Message as a list; trailing fields still at their defaults are left off to keep the cache small."""
    row = [m.ts, m.model, m.input, m.output, m.cache_read, m.cache_write, m.cache_write_1h,
           m.thinking, m.cwd, m.branch, m.key, m.account, m.gen_s, m.ttft_s, m.credits]
    defaults = (None, None, 0.0)  # gen_s, ttft_s, credits
    while len(row) > 12 and row[-1] == defaults[len(row) - 13]:
        row.pop()
    return row


def _dump_session(s: Session) -> dict:
    out = {
        "id": s.id,
        "agent": s.agent,
        "file": s.file,
        "started": s.started,
        "ended": s.ended,
        "origin_ts": s.origin_ts,
        "cwd": s.cwd,
        "branch": s.branch,
        "messages": [_dump_message(m) for m in s.messages],
        "tool_paths": [list(call) for call in s.tool_paths],
        "subagent_of": s.subagent_of,
        "title": s.title,
        "cwd_counts": dict(s.cwd_counts),
        "remote_hints": dict(s.remote_hints),
    }
    if s.source:
        out["source"] = s.source  # only agents with several front ends; others dump as before
    return out


def _load_session(d: dict) -> Session:
    msgs = d.get("messages") or []
    s = Session(
        id=d.get("id", ""),
        agent=d.get("agent", ""),
        file=d.get("file", ""),
        started=d.get("started", 0.0),
        ended=d.get("ended", 0.0),
        origin_ts=d.get("origin_ts"),
        cwd=d.get("cwd", ""),
        branch=d.get("branch"),
        tool_paths=d.get("tool_paths") or [],
        subagent_of=d.get("subagent_of"),
        title=d.get("title", ""),
        cwd_counts=d.get("cwd_counts") or {},
        remote_hints=d.get("remote_hints") or {},
        source=d.get("source") if isinstance(d.get("source"), str) else None,
    )
    try:
        s.messages = [Message(*row) for row in msgs]
    except TypeError:
        s.messages = [
            Message(*row) if len(row) in (11, 12, 13, 14, 15) else Message(**dict(zip(_MSG_FIELDS, row)))
            for row in msgs
        ]
    return s


class RepoCache:
    """Persistent cache mapping directory/file paths to enclosing git repository resolution.

    Entries:
    - Positive: {"repo": {...}, "dotgit": "<path>", "sig": [<mtime_ns>, <ino>]}
      Validated by checking dotgit exists and its (mtime_ns, ino) matches sig.
    - Negative: {"repo": None, "ts": <timestamp>}
      Validated by TTL (default 10 minutes).
    """

    def __init__(self, directory: Optional[str] = None):
        self.dir = directory or _cache_dir()
        self.path = os.path.join(self.dir, "repo-cache-v%d.json" % REPO_CACHE_VERSION)
        self.entries: Dict[str, dict] = {}
        self.dirty = False
        self._stat_sig_cache: Dict[str, Optional[list]] = {}
        self._stat_isdir_cache: Dict[str, bool] = {}
        self._lexists_cache: Dict[str, bool] = {}
        self._config_sig_cache: Dict[str, Optional[list]] = {}
        try:
            with open(self.path, "r", encoding="utf-8") as handle:
                data = json.load(handle)
            if isinstance(data, dict) and data.get("version") == REPO_CACHE_VERSION:
                self.entries = data.get("paths") or {}
        except (OSError, ValueError):
            self.entries = {}

    def get(self, path: str, fs_root: str = "", now: Optional[float] = None) -> Tuple[bool, Optional[dict]]:
        """Return (hit, repo_dict). If hit is True, repo_dict is the serialized RepoInfo
        (or None for a cached negative result). If hit is False, the entry was missing or invalid.
        """
        entry = self.entries.get(path)
        cur = path
        if not fs_root and wsl.away(path):
            # Inside a stopped WSL distribution: what was found last time still holds.
            while entry is None and os.path.dirname(cur) != cur:
                cur = os.path.dirname(cur)
                entry = self.entries.get(cur)
            repo = entry.get("repo") if entry else None
            return repo is not None, repo
        if entry is None:
            # Directories passed over on the way to a cached ancestor. Any of them
            # may hold its own repository (submodule, inner clone, a repo at ~
            # cached above a project), which is nearer than the ancestor's.
            skipped = [path]
            while True:
                parent = os.path.dirname(cur)
                if not parent or parent == cur:
                    break
                cur = parent
                cand = self.entries.get(cur)
                if cand is not None:
                    if cand.get("repo") is not None:
                        if any(self._has_dotgit(d, fs_root) for d in skipped):
                            return False, None
                        entry = cand
                        break
                    else:
                        if cur == os.path.dirname(path):
                            ts = cand.get("ts")
                            if ts is not None and isinstance(ts, (int, float)):
                                current_time = time.time() if now is None else now
                                if current_time - ts < _negative_ttl(cur):
                                    stat_path = (fs_root + path) if fs_root else wsl.disk_path(path)
                                    if not os.path.lexists(os.path.join(stat_path, ".git")):
                                        self.entries[path] = cand
                                        return True, None
                        break
                skipped.append(cur)

        if entry is None:
            return False, None

        if entry.get("repo") is None:
            ts = entry.get("ts")
            if ts is not None and isinstance(ts, (int, float)):
                current_time = time.time() if now is None else now
                if current_time - ts < _negative_ttl(path):
                    return True, None
            # Expired negative result
            return False, None

        dotgit = entry.get("dotgit")
        sig = entry.get("sig")
        if not dotgit or not sig or not isinstance(sig, list) or len(sig) != 2:
            return False, None

        stat_path = (fs_root + dotgit) if fs_root else wsl.disk_path(dotgit)
        if stat_path in self._stat_sig_cache:
            current_sig = self._stat_sig_cache[stat_path]
            is_dir = self._stat_isdir_cache.get(stat_path, False)
        else:
            try:
                st = os.stat(stat_path)
                is_dir = stat.S_ISDIR(st.st_mode)
                current_sig = [st.st_mtime_ns, st.st_ino]
            except OSError:
                current_sig = None
                is_dir = False
            self._stat_sig_cache[stat_path] = current_sig
            self._stat_isdir_cache[stat_path] = is_dir

        if current_sig is not None and entry.get("cfg") == self._config_sig(entry.get("repo"), fs_root):
            if current_sig == sig or (is_dir and current_sig[1] == sig[1]):
                if current_sig != sig:
                    entry["sig"] = current_sig
                    self.dirty = True
                if cur != path:
                    self.entries[path] = entry
                return True, entry.get("repo")

        # Invalidate: .git was moved, deleted, or changed
        return False, None

    def is_root(self, path: Optional[str]) -> bool:
        """Whether ``path`` is known as the folder of a repository (``next.js``), not as a file in one."""
        repo = (self.entries.get(path) or {}).get("repo")
        return bool(repo) and re.split(r"[\\/]", repo.get("root") or "")[-1] == re.split(r"[\\/]", path)[-1]

    def _has_dotgit(self, directory: str, fs_root: str) -> bool:
        stat_path = os.path.join((fs_root + directory) if fs_root else wsl.disk_path(directory), ".git")
        found = self._lexists_cache.get(stat_path)
        if found is None:
            found = os.path.lexists(stat_path)
            self._lexists_cache[stat_path] = found
        return found

    def _config_sig(self, repo: Optional[dict], fs_root: str) -> list:
        """(size, mtime_ns) of the config file of ``repo`` and of each enclosing
        repo it falls back to. The remote is read from there, and git rewrites it
        by renaming a lock file over it, which leaves the .git inode unchanged."""
        out = []
        while isinstance(repo, dict):
            common = repo.get("common_dir") or ""
            cfg_path = os.path.join((fs_root + common) if fs_root else wsl.disk_path(common), "config")
            if cfg_path not in self._config_sig_cache:
                try:
                    st = os.stat(cfg_path)
                    self._config_sig_cache[cfg_path] = [st.st_size, st.st_mtime_ns]
                except OSError:
                    self._config_sig_cache[cfg_path] = None
            out.append(self._config_sig_cache[cfg_path])
            repo = repo.get("outer")
        return out

    def put(self, path: str, repo: Optional[dict], dotgit: Optional[str] = None,
            sig: Optional[list] = None, now: Optional[float] = None, fs_root: str = "") -> None:
        if not fs_root and wsl.away(path):
            return
        if repo is None:
            current_time = time.time() if now is None else now
            self.entries[path] = {"repo": None, "ts": current_time}
            self.dirty = True
        else:
            if dotgit and sig:
                self.entries[path] = {
                    "repo": repo,
                    "dotgit": dotgit,
                    "sig": sig,
                    "cfg": self._config_sig(repo, fs_root),
                }
                self.dirty = True

    def save(self) -> None:
        if not self.dirty:
            return
        tmp = None
        try:
            os.makedirs(self.dir, exist_ok=True)
            fd, tmp = tempfile.mkstemp(prefix=".repo-cache-", dir=self.dir)
            data = json.dumps({"version": REPO_CACHE_VERSION, "paths": self.entries},
                              ensure_ascii=False, separators=(",", ":"))
            with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
                handle.write(data)
            del data
            os.replace(tmp, self.path)
            self.dirty = False
        except OSError:
            pass
        finally:
            if tmp is not None and os.path.exists(tmp):
                try:
                    os.unlink(tmp)
                except OSError:
                    pass


# 2: guesses remember the git files that could not be read; most files must match, not one
WORKTREE_CACHE_VERSION = 2


class WorktreeCache:
    """Persistent cache for infer_deleted_worktrees mappings."""

    def __init__(self, directory: Optional[str] = None):
        self.dir = directory or _cache_dir()
        self.path = os.path.join(self.dir, "worktree-cache-v%d.json" % WORKTREE_CACHE_VERSION)
        self.entries: Dict[str, dict] = {}
        self.bundle_entries: Dict[str, dict] = {}
        self._readable: Dict[str, bool] = {}
        self.dirty = False
        try:
            with open(self.path, "r", encoding="utf-8") as handle:
                data = json.load(handle)
            if isinstance(data, dict) and data.get("version") == WORKTREE_CACHE_VERSION:
                self.entries = data.get("worktrees") or {}
                self.bundle_entries = data.get("bundles") or {}
        except (OSError, ValueError):
            self.entries = {}
            self.bundle_entries = {}

    def _outdated(self, entry: dict) -> bool:
        """Whether a git file that was missing from this guess can be read by now."""
        from . import winsupport
        for path in entry.get("unread") or []:
            if path not in self._readable:
                self._readable[path] = winsupport.readable(path)
            if self._readable[path]:
                return True
        return False

    def get_worktree(self, d: str, session_sigs: Dict[str, str],
                     known_projects: Dict[str, List[str]], exists_fn: Callable[[str], bool]) -> Optional[str]:
        entry = self.entries.get(d)
        if entry is None or self._outdated(entry):
            return None
        if exists_fn(d):
            return None
        cached_sigs = entry.get("session_sigs", {})
        for s_id, expected_sig in cached_sigs.items():
            if session_sigs.get(s_id) != expected_sig:
                return None
        best_pid = entry.get("best_pid")
        if best_pid is None:
            return ""  # Empty string represents cached negative entry
        if best_pid not in known_projects:
            return None
        return best_pid

    def put_worktree(self, d: str, best_pid: Optional[str], session_sigs: Dict[str, str],
                     unread: Iterable[str] = ()) -> None:
        self.entries[d] = {
            "best_pid": best_pid,
            "session_sigs": dict(session_sigs),
        }
        if unread:
            self.entries[d]["unread"] = sorted(unread)
        self.dirty = True

    def get_bundle(self, bproj_id: str, session_sigs: Dict[str, str],
                   known_projects: Dict[str, List[str]]) -> Optional[Tuple[str, List[str]]]:
        entry = self.bundle_entries.get(bproj_id)
        if entry is None or self._outdated(entry):
            return None
        best_pid = entry.get("best_pid")
        if not best_pid or best_pid not in known_projects:
            return None
        cached_sigs = entry.get("session_sigs", {})
        for s_id, expected_sig in cached_sigs.items():
            if session_sigs.get(s_id) != expected_sig:
                return None
        return best_pid, entry.get("paths", [])

    def put_bundle(self, bproj_id: str, best_pid: str, paths: List[str], session_sigs: Dict[str, str],
                   unread: Iterable[str] = ()) -> None:
        self.bundle_entries[bproj_id] = {
            "best_pid": best_pid,
            "paths": list(paths),
            "session_sigs": dict(session_sigs),
        }
        if unread:
            self.bundle_entries[bproj_id]["unread"] = sorted(unread)
        self.dirty = True

    def save(self) -> None:
        if not self.dirty:
            return
        tmp = None
        try:
            os.makedirs(self.dir, exist_ok=True)
            fd, tmp = tempfile.mkstemp(prefix=".worktree-cache-", dir=self.dir)
            data = json.dumps({
                "version": WORKTREE_CACHE_VERSION,
                "worktrees": self.entries,
                "bundles": self.bundle_entries,
            }, ensure_ascii=False, separators=(",", ":"))
            with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
                handle.write(data)
            del data
            os.replace(tmp, self.path)
            self.dirty = False
        except OSError:
            pass
        finally:
            if tmp is not None and os.path.exists(tmp):
                try:
                    os.unlink(tmp)
                except OSError:
                    pass


# 4: Windows folder ids on disk casing; 5: signatures without the projects of the paths, once a
# deleted worktree was folded; one id for ssh.github.com and github.com
ATTRIBUTION_CACHE_VERSION = 5


def _session_attribution_sig(session: Session) -> str:
    h = hashlib.sha1()
    h.update((session.cwd or "").encode("utf-8"))
    h.update(str(session.started).encode("utf-8"))
    h.update(str(session.ended).encode("utf-8"))
    for cwd, count in sorted((session.cwd_counts or {}).items()):
        h.update(f"{cwd}:{count};".encode("utf-8"))
    for call in session.tool_paths:
        for p in call:
            h.update(p.encode("utf-8"))
            h.update(b";")
    return h.hexdigest()


class AttributionCache:
    """Persistent cache for attribution decisions of unchanged sessions."""

    def __init__(self, directory: Optional[str] = None):
        self.dir = directory or _cache_dir()
        self.path = os.path.join(self.dir, "attribution-cache-v%d.json" % ATTRIBUTION_CACHE_VERSION)
        self.entries: Dict[str, dict] = {}
        self.config_sig: str = ""
        self.dirty = False
        try:
            with open(self.path, "r", encoding="utf-8") as handle:
                data = json.load(handle)
            if isinstance(data, dict) and data.get("version") == ATTRIBUTION_CACHE_VERSION:
                self.config_sig = data.get("config_sig") or ""
                self.entries = data.get("entries") or {}
        except (OSError, ValueError):
            self.entries = {}
            self.config_sig = ""

    def get(self, session: Session, worktree_sig: str, config_sig: str) -> Optional[dict]:
        if config_sig != self.config_sig:
            return None
        key = "%s\0%s" % (session.agent, session.id)
        entry = self.entries.get(key)
        if entry is None:
            return None
        if entry.get("worktree_sig") != worktree_sig:
            return None
        expected_sig = _session_attribution_sig(session)
        if entry.get("sig") != expected_sig:
            return None
        dec_data = entry.get("decision")
        if not dec_data or not isinstance(dec_data, dict):
            return None
        return dec_data

    def put(self, session: Session, dec_data: dict, worktree_sig: str, config_sig: str) -> None:
        if self.config_sig != config_sig:
            self.entries.clear()
            self.config_sig = config_sig
        key = "%s\0%s" % (session.agent, session.id)
        self.entries[key] = {
            "sig": _session_attribution_sig(session),
            "worktree_sig": worktree_sig,
            "decision": dec_data,
        }
        self.dirty = True

    def save(self) -> None:
        if not self.dirty:
            return
        tmp = None
        try:
            os.makedirs(self.dir, exist_ok=True)
            fd, tmp = tempfile.mkstemp(prefix=".attribution-cache-", dir=self.dir)
            data = json.dumps({
                "version": ATTRIBUTION_CACHE_VERSION,
                "config_sig": self.config_sig,
                "entries": self.entries,
            }, ensure_ascii=False, separators=(",", ":"))
            with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
                handle.write(data)
            del data
            os.replace(tmp, self.path)
            self.dirty = False
            current = os.path.basename(self.path)
            for fname in os.listdir(self.dir):
                if fname.startswith("attribution-cache-v") and fname.endswith(".json") and fname != current:
                    try:
                        os.unlink(os.path.join(self.dir, fname))
                    except OSError:
                        pass
        except OSError:
            pass
        finally:
            if tmp is not None and os.path.exists(tmp):
                try:
                    os.unlink(tmp)
                except OSError:
                    pass


class SessionCache:
    def __init__(self, directory: Optional[str] = None):
        self.dir = directory or _cache_dir()
        self.path = os.path.join(self.dir, "parse-cache-v%d.json" % CACHE_VERSION)
        self.journal_path = os.path.join(self.dir, "parse-cache-v%d.journal.jsonl" % CACHE_VERSION)
        self.repo_cache = RepoCache(self.dir)
        self.worktree_cache = WorktreeCache(self.dir)
        self.attr_cache = AttributionCache(self.dir)
        from .checkpoints import Checkpoints
        self.checkpoints = Checkpoints(self.dir, CACHE_VERSION, lambda agent, path, parent:
                                       self._key(agent, path, parent) in self.entries)
        self.entries: Dict[str, dict] = {}
        self.used = set()
        self.completed: Set[str] = set()  # logs whose earlier result missed a file beside them that opened now
        # None: a full scan (or a save that did not come from scan) drops every
        # unseen file. A set: only those agents were opened, so other agents stay.
        # scan() sets this; build_export() saves again afterwards and must see it.
        self._evict_agents: Optional[Set[str]] = None
        self.modified_keys: Set[str] = set()
        self._readable: Dict[str, bool] = {}  # whether a file that an earlier run could not read opens now
        self.dirty = False
        self.dirty_keys: Set[str] = set()
        # entries whose content is unchanged and only got a new file signature
        self.sig_keys: Set[str] = set()
        # entries taken out by forget(), to be removed from the file as well
        self.forgotten: Set[str] = set()
        # path -> its signature just before this run read it
        self.signatures: Dict[str, Optional[list]] = {}
        self._session_cache: Dict[str, Session] = {}
        try:
            with open(self.path, "r", encoding="utf-8") as handle:
                data = json.load(handle)
            if isinstance(data, dict) and data.get("version") == CACHE_VERSION:
                files = data.get("files")
                if isinstance(files, dict):  # a damaged row is read from its log again
                    self.entries = {key: entry for key, entry in files.items()
                                    if isinstance(entry, dict) and key.count("\0") == 2}
        except (OSError, ValueError):
            self.entries = {}
        if os.path.isfile(self.journal_path):
            try:
                with open(self.journal_path, "r", encoding="utf-8") as handle:
                    for line in handle:
                        line = line.strip()
                        if not line:
                            continue
                        row = json.loads(line)
                        k = row.get("k")
                        if not k:
                            continue
                        if row.get("d"):
                            self.entries.pop(k, None)
                        elif "v" in row:
                            self.entries[k] = row["v"]
                        elif "s" in row and k in self.entries:
                            self.entries[k]["sig"] = row["s"]
            except (OSError, ValueError):
                pass

    @staticmethod
    def _key(agent: str, path: str, parent: Optional[str]) -> str:
        return "%s\0%s\0%s" % (agent, path, parent or "")

    def get(self, agent: str, path: str, parent: Optional[str], parse: Callable) -> Session:
        key = self._key(agent, path, parent)
        self.used.add(key)
        sig = self.signatures[path] = _signature(path)
        entry = self.entries.get(key)
        if entry is not None and _side_file_lost(entry.get("sig"), sig, path):
            sig = entry["sig"]
        if entry is not None and sig is not None and entry.get("sig") == sig and self._still_unread(entry):
            if "error" in entry and not not_readable(entry["error"]):
                raise ParseError(entry["error"])
            if key in self._session_cache:
                s = self._session_cache[key]
                if agent == "antigravity":
                    self._apply_antigravity_accounts(s)
                return s
            try:
                s = _load_session(entry["session"])
                if agent == "antigravity":
                    self._apply_antigravity_accounts(s)
                self._session_cache[key] = s
                return s
            except (TypeError, KeyError, ValueError):
                pass
        from . import winsupport
        before = len(winsupport.unread)
        try:
            session = parse(path, parent)
            unread = sorted(set(winsupport.unread[before:]))
        except (ParseError, OSError) as exc:
            if not_readable(exc) or len(winsupport.unread) > before:
                winsupport.note_unread(path, exc)
                # Not recorded, so the next run reads it again. The last result stands until then.
                if entry is None or "session" not in entry:
                    raise
                session = _load_session(entry["session"])
                if agent == "antigravity":
                    self._apply_antigravity_accounts(session)
                return session
            self.modified_keys.add(path)
            if sig is not None:
                self.entries[key] = {"sig": sig, "error": str(exc)}
                self.dirty = True
                self.dirty_keys.add(key)
            raise
        repair_text(session)
        if sig is not None:
            dumped = _dump_session(session)
            if entry is not None and entry.get("session") == dumped and entry.get("unread", []) == unread:
                entry["sig"] = sig
                self.dirty = True
                self.sig_keys.add(key)
                if agent == "antigravity":
                    self._apply_antigravity_accounts(session)
                return session
            self.modified_keys.add(path)
            if entry is not None and entry.get("unread") and not unread:
                self.completed.add(path)
            self.entries[key] = {"sig": sig, "session": dumped}
            if unread:
                self.entries[key]["unread"] = unread
            self.dirty = True
            self.dirty_keys.add(key)
        else:
            self.modified_keys.add(path)
        if agent == "antigravity":
            self._apply_antigravity_accounts(session)
        return session

    def _still_unread(self, entry: dict) -> bool:
        """Whether every file beside the log that was missing from this result still cannot be read."""
        from . import winsupport
        paths = entry.get("unread") or []
        for path in paths:
            if path not in self._readable:
                self._readable[path] = winsupport.readable(path)
        if any(self._readable[path] for path in paths):
            return False
        winsupport.unread.extend(paths)
        return True

    def _apply_antigravity_accounts(self, session: Session) -> None:
        try:
            from .antigravity_accounts import apply_accounts
            apply_accounts(session)
        except Exception:
            pass

    def forget(self, paths: Set[str]) -> None:
        """Take these logs out, so that the next run reads them as new content."""
        for key in [k for k in self.entries if k.split("\0")[1] in paths]:
            del self.entries[key]
            self.dirty_keys.discard(key)
            self.sig_keys.discard(key)
            self.forgotten.add(key)
            self.dirty = True

    def save(self) -> None:
        try:
            current_names = (os.path.basename(self.path), os.path.basename(self.journal_path))
            for fname in os.listdir(self.dir):
                if (fname.startswith("parse-cache-v")
                        and fname.endswith((".json", ".journal.jsonl"))
                        and fname not in current_names):
                    try:
                        os.unlink(os.path.join(self.dir, fname))
                    except OSError:
                        pass
        except OSError:
            pass

        unused = {key for key in set(self.entries) - self.used if wsl.log_state(key.split("\0")[1]) != wsl.AWAY}
        scope = self._evict_agents
        if scope is None:
            stale = unused
        else:
            stale = {key for key in unused if key.split("\0", 1)[0] in scope}
        for key in stale:
            del self.entries[key]
        if not (self.dirty or stale):
            self.repo_cache.save()
            self.worktree_cache.save()
            self.attr_cache.save()
            return

        # Proportional save: append to journal if under threshold and parse-cache exists
        if (os.path.isfile(self.path) and not stale and (self.dirty_keys or self.sig_keys or self.forgotten)
                and len(self.dirty_keys) <= 500):
            try:
                j_size = os.path.getsize(self.journal_path) if os.path.isfile(self.journal_path) else 0
                if j_size < 5 * 1024 * 1024:
                    with open(self.journal_path, "a", encoding="utf-8", errors="replace") as handle:
                        for key in sorted(self.dirty_keys):
                            if key in self.entries:
                                handle.write(json.dumps({"k": key, "v": self.entries[key]}, ensure_ascii=False) + "\n")
                        for key in sorted(self.sig_keys - self.dirty_keys):
                            if key in self.entries:
                                handle.write(json.dumps({"k": key, "s": self.entries[key]["sig"]}, ensure_ascii=False) + "\n")
                        for key in sorted(self.forgotten):
                            handle.write(json.dumps({"k": key, "d": 1}, ensure_ascii=False) + "\n")
                    self.dirty = False
                    self.dirty_keys.clear()
                    self.sig_keys.clear()
                    self.forgotten.clear()
                    self.repo_cache.save()
                    self.worktree_cache.save()
                    self.attr_cache.save()
                    return
            except OSError:
                pass

        tmp = None
        try:
            os.makedirs(self.dir, exist_ok=True)
            fd, tmp = tempfile.mkstemp(prefix=".parse-cache-", dir=self.dir)
            data = json.dumps({"version": CACHE_VERSION, "files": self.entries},
                              ensure_ascii=False, separators=(",", ":"))
            with os.fdopen(fd, "w", encoding="utf-8", errors="replace") as handle:
                handle.write(data)
            del data
            os.replace(tmp, self.path)
            try:
                if os.path.isfile(self.journal_path):
                    os.unlink(self.journal_path)
            except OSError:
                pass
            self.dirty = False
            self.dirty_keys.clear()
            self.sig_keys.clear()
            self.forgotten.clear()
        except OSError:
            pass  # a cache that cannot be written only costs speed
        finally:
            if tmp is not None and os.path.exists(tmp):
                try:
                    os.unlink(tmp)
                except OSError:
                    pass
        self.repo_cache.save()
        self.worktree_cache.save()
        self.attr_cache.save()
