"""Permanent session ledger.

The parse cache forgets a file when the log disappears. The ledger does not:
deleting logs must not delete token history. The file is
``$KANJO_DATA_DIR/ledger.json`` or ``~/.local/share/kanjo/ledger.json``.

One entry per ``agent + session id + parent``. The value is the same serialized
session the cache stores, plus ``source_path`` (the first path, kept for older
readers), ``source_paths`` (every file that contributed, sorted and unique),
``imported_at`` and ``file_sig`` (the cache signature of ``source_path``).
Entries loaded without ``source_paths`` get ``[source_path]``. An entry is
rewritten only when a contributing file's signature is new or its path was not
recorded yet. On upsert the path lists are unioned.

A discovered file that produces no billable messages, or that raises
``ParseError``, is stored as a lightweight row (``empty`` or ``error``) keyed
by path. Those rows count as imported and are never turned back into sessions.
A file that could not be opened gets no row; a session without one of the files
beside its log is ``partial`` until that file can be read.
Session entries are never dropped because the file is gone; ``--forget-orphans``
is the only removal. A session is an orphan only when every recorded path is gone.
"""

from __future__ import annotations

import json
import mmap
import os
import sys
import time
import uuid
from typing import Dict, Iterable, List, Optional, Set, Tuple, Union

from . import wsl
from .cache import _dump_session, _load_session, _signature, side_file_missing
from .atomic_io import file_lock, replace_with_retry
from .sources.base import Session, iso_utc

LEDGER_VERSION = 1
_EMPTY_UPDATED_AT = "1970-01-01T00:00:00Z"


def data_dir() -> str:
    explicit = os.environ.get("KANJO_DATA_DIR")
    if explicit:
        return os.path.expanduser(explicit)
    from . import winsupport
    return winsupport.kanjo_data_dir()


def entry_key(agent: str, session_id: str, parent: Optional[str]) -> str:
    return "%s\0%s\0%s" % (agent, session_id, parent or "")


def marker_key(agent: str, source_path: str) -> str:
    """Key for an empty or unreadable file. One separator, so it cannot collide
    with ``entry_key`` (which always contains two)."""
    return "%s\0%s" % (agent, source_path)


def agent_of(key: object, entry: dict) -> Optional[str]:
    session = entry.get("session") if isinstance(entry, dict) else None
    if isinstance(session, dict):
        agent = session.get("agent")
        if isinstance(agent, str) and agent:
            return agent
    if isinstance(key, str) and "\0" in key:
        head = key.split("\0", 1)[0]
        if head:
            return head
    return None


def paths_of(entry: dict) -> List[str]:
    """Sorted unique source paths. Missing ``source_paths`` falls back to ``source_path``."""
    if not isinstance(entry, dict):
        return []
    found: List[str] = []
    seen = set()
    raw = entry.get("source_paths")
    if isinstance(raw, list):
        for path in raw:
            if isinstance(path, str) and path and path not in seen:
                seen.add(path)
                found.append(path)
    if not found:
        path = entry.get("source_path")
        if isinstance(path, str) and path:
            found.append(path)
    found.sort()
    return found


def _is_session_entry(entry: dict) -> bool:
    return isinstance(entry, dict) and isinstance(entry.get("session"), dict)


def _known_sigs(entry: dict) -> dict:
    """Path -> signature last stored for that path."""
    sigs = {}
    if not isinstance(entry, dict):
        return sigs
    raw = entry.get("path_sigs")
    if isinstance(raw, dict):
        for path, sig in raw.items():
            if isinstance(path, str) and path:
                sigs[path] = sig
    primary = entry.get("source_path")
    if isinstance(primary, str) and primary and primary not in sigs and "file_sig" in entry:
        sigs[primary] = entry.get("file_sig")
    elif "file_sig" in entry:
        paths = paths_of(entry)
        if len(paths) == 1 and paths[0] not in sigs:
            sigs[paths[0]] = entry.get("file_sig")
    return sigs


def _migrate_entry(entry: dict) -> None:
    """In-memory only: old rows gain ``source_paths`` without rewriting the file."""
    if isinstance(entry, dict):
        entry["source_paths"] = paths_of(entry)


def _owner_only(path: str, mode: int) -> None:
    """Drop group and other access (the ledger holds prompt titles and paths)."""
    try:
        current = os.stat(path).st_mode & 0o777
        if current & 0o077:
            os.chmod(path, mode)
    except OSError:
        pass


def _private(path: str, flags: int) -> int:
    """``open`` opener: new files get mode 0600."""
    return os.open(path, flags, 0o600)


class ScanScope:
    """What one scan discovered, per agent.

    Database-backed sources record ``<db>::<session id>`` paths. Such a path is
    gone when its database is gone, and also when this scan read that database
    (it lies under the agent's roots, or another of its sessions was found) and
    did not list the session: the user deleted it inside the app. Sessions the
    source leaves out on purpose are passed as ``skipped`` and are not gone.
    """

    def __init__(self) -> None:
        self._found: Dict[str, Set[str]] = {}
        self._dbs: Dict[str, Set[str]] = {}
        self._roots: Dict[str, List[str]] = {}

    @staticmethod
    def _norm(path: str) -> str:
        return os.path.normcase(os.path.abspath(path))

    def note_roots(self, agent: str, roots: Iterable[str]) -> None:
        self._roots.setdefault(agent, []).extend(self._norm(r) for r in roots if r)

    def note_path(self, agent: str, path: str) -> None:
        self._found.setdefault(agent, set()).add(path)
        if "::" in path:
            self._dbs.setdefault(agent, set()).add(self._norm(path.split("::", 1)[0]))

    def session_gone(self, agent: Optional[str], path: str) -> bool:
        if agent is None or path in self._found.get(agent, ()):
            return False
        db = self._norm(path.split("::", 1)[0])
        if db in self._dbs.get(agent, ()):
            return True
        for root in self._roots.get(agent, ()):
            if db == root or db.startswith(root.rstrip(os.sep) + os.sep):
                return True
        return False


def _path_gone(path: str, agent: Optional[str] = None, scope: Optional[ScanScope] = None) -> bool:
    state = wsl.log_state(path)
    if state == wsl.AWAY:
        return True  # counted from here; looking for the file would start the distribution
    if state == wsl.OFF:
        return False
    if "::" not in path and not os.path.isdir(path):
        return not os.path.exists(path)
    # A database or a session folder can outlive the session in it.
    if not os.path.exists(path.split("::", 1)[0]):
        return True
    return scope is not None and scope.session_gone(agent, path)


def _all_missing(entry: dict, agent: Optional[str] = None, scope: Optional[ScanScope] = None) -> bool:
    paths = paths_of(entry)
    if not paths:
        return True
    return all(_path_gone(path, agent, scope) for path in paths)


def _readable_entries(text: str) -> Dict[str, dict]:
    """The rows of a ledger file up to the first damaged one."""
    found: Dict[str, dict] = {}
    start = text.find('"entries"')
    pos = text.find("{", start) + 1 if start >= 0 else 0
    if not pos:
        return found
    decoder = json.JSONDecoder()
    skip = " \t\r\n,:"
    try:
        while True:
            while text[pos] in skip:
                pos += 1
            if text[pos] != '"':
                return found
            key, pos = decoder.raw_decode(text, pos)
            while text[pos] in skip:
                pos += 1
            entry, pos = decoder.raw_decode(text, pos)
            if isinstance(entry, dict):
                found[key] = entry
    except (ValueError, IndexError, RecursionError):
        return found


def _readable_meta(meta: dict) -> bool:
    """Whether the index has the expected types; if not, the ledger itself is read instead."""
    keys = meta.get("known_keys") or []
    summary = meta.get("summary") or {}
    return (isinstance(keys, list) and all(isinstance(key, str) for key in keys)
            and isinstance(summary, dict)
            and all(isinstance(summary.get(name, 0), int) for name in ("sessions", "orphaned"))
            and isinstance(meta.get("source_paths") or {}, dict)
            and isinstance(meta.get("orphans") or {}, dict))


class Ledger:
    """Loaded once per process run. Callers mutate it in memory and ``save`` once."""

    def __init__(self, directory: Optional[str] = None):
        self.dir = directory or data_dir()
        self.path = os.path.join(self.dir, "ledger.json")
        self.journal_path = os.path.join(self.dir, "ledger.journal.jsonl")
        self.meta_path = os.path.join(self.dir, "ledger.meta.json")
        self._entries: Dict[str, dict] = {}
        self.updated_at: Optional[str] = None
        self.dirty = False
        self.dirty_keys: Set[str] = set()
        self._read_from: Optional[list] = None  # _files_now() when _load_full() read them
        self._opened_at = self._files_now()
        # logs of the sessions save() left to a later run
        self.left_out: Set[str] = set()
        # path -> its signature from before the scan parsed it. A log can grow between the
        # two: with the signature of now, the lines written meanwhile would count as
        # recorded and never be.
        self.signatures: Dict[str, Optional[list]] = {}
        self._loaded = False
        self._scope: Optional[ScanScope] = None
        self._unread = False  # ledger.json exists but its rows were not (all) loaded
        self._journal_unread = False  # the journal has rows that could not be read
        self._damaged = False  # ... because of what is in it, so appending to the journal cannot help
        self._keys_by_path: Optional[Dict[str, List[str]]] = None
        self._load()

    @property
    def entries(self) -> Dict[str, dict]:
        if not self._loaded:
            self._load_full()
        return self._entries

    @entries.setter
    def entries(self, val: Dict[str, dict]) -> None:
        self._entries = val

    def _signature_when_read(self, path: str) -> Optional[list]:
        return self.signatures[path] if path in self.signatures else _signature(path)

    def _files_now(self) -> list:
        found = []
        for path in (self.path, self.journal_path):
            try:
                st = os.stat(path)
                found.append((st.st_size, st.st_mtime_ns))
            except OSError:
                found.append(None)
        return found

    def locked(self):
        """Hold the ledger while it and the parse cache are saved.

        Two exports can run at once (the menu bar app and a terminal). Saved one after
        the other, the pair stays in step; interleaved, the cache could keep the newer
        version of a session and the ledger the older one, which no later run corrects.
        """
        if self.dirty:
            os.makedirs(self.dir, mode=0o700, exist_ok=True)
        return file_lock(os.path.join(self.dir, "ledger.lock"))

    def _ensure_loaded(self) -> None:
        if not self._loaded:
            self._load_full()

    def _load(self) -> None:
        if os.path.isfile(self.meta_path) and os.path.isfile(self.path):
            try:
                st = os.stat(self.path)
                with open(self.meta_path, "r", encoding="utf-8") as handle:
                    meta = json.load(handle)
                if (isinstance(meta, dict)
                        and meta.get("version") == LEDGER_VERSION
                        and meta.get("mtime_ns") == st.st_mtime_ns
                        and meta.get("size") == st.st_size
                        and _readable_meta(meta)):
                    self.updated_at = meta.get("updated_at")
                    self._summary = dict(meta.get("summary") or {})
                    self._known_keys = set(meta.get("known_keys") or [])
                    self._meta_source_paths = meta.get("source_paths") or {}
                    self._meta_orphans = dict(meta.get("orphans") or {})
                    self._loaded = False
                    if os.path.isfile(self.journal_path):
                        with open(self.journal_path, "r", encoding="utf-8", errors="replace") as handle:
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
                                k = row.get("k")
                                if not k:
                                    continue
                                if row.get("d"):
                                    self._known_keys.discard(k)
                                    self._meta_orphans.pop(k, None)
                                    self._entries.pop(k, None)
                                elif "v" in row:
                                    self._known_keys.add(k)
                                    v = row["v"]
                                    if isinstance(v, dict):
                                        _migrate_entry(v)
                                        self._entries[k] = v
                                        if _is_session_entry(v) and _all_missing(v):
                                            self._meta_orphans[k] = v.get("session")
                                        else:
                                            self._meta_orphans.pop(k, None)
                                if "u" in row:
                                    self.updated_at = row["u"]
                                    if self._summary:
                                        self._summary["updated_at"] = row["u"]
                        if self._summary:
                            self._summary["orphaned"] = len(self._meta_orphans)
                            self._summary["sessions"] = len([k for k in self._known_keys if k.count("\0") == 2])
                    return
            except (OSError, ValueError):
                pass
        self._load_full()

    def _load_full(self) -> None:
        self._read_from = self._files_now()
        dirty_entries = dict(self._entries) if hasattr(self, "_entries") and self.dirty else {}
        self._loaded = True
        self._journal_unread = False
        self._unread = self._damaged = False  # another run may have repaired the file since
        data = None
        damaged = None
        try:
            with open(self.path, "r", encoding="utf-8", errors="replace") as handle:
                damaged = handle.read()
            data = json.loads(damaged)
        except FileNotFoundError:
            pass
        except (OSError, ValueError, RecursionError):
            self._unread = True
        if isinstance(data, dict) and data.get("version") == LEDGER_VERSION:
            entries = data.get("entries")
            if isinstance(entries, dict):
                for entry in entries.values():
                    _migrate_entry(entry)
                self.entries = entries
            updated = data.get("updated_at")
            if isinstance(updated, str):
                self.updated_at = updated
        elif data is not None:
            self._unread = self._damaged = True  # another version's ledger
        elif self._unread:
            self._recover(damaged or "")
            if damaged is not None:
                self._damaged = self.dirty = True
        damaged = None

        if os.path.isfile(self.journal_path):
            try:
                with open(self.journal_path, "r", encoding="utf-8", errors="replace") as handle:
                    for line in handle:
                        line = line.strip()
                        if not line:
                            continue
                        try:
                            row = json.loads(line)
                        except (ValueError, RecursionError):
                            row = None
                        k = row.get("k") if isinstance(row, dict) else None
                        if not isinstance(k, str) or not k:
                            self._journal_unread = True
                            continue
                        if row.get("d"):
                            self.entries.pop(k, None)
                        elif "v" in row:
                            _migrate_entry(row["v"])
                            self.entries[k] = row["v"]
                        if "u" in row:
                            self.updated_at = row["u"]
            except (OSError, ValueError):
                pass
        for k in self.dirty_keys:
            if k in dirty_entries:
                self.entries[k] = dirty_entries[k]
            else:
                self.entries.pop(k, None)

        if not os.path.isfile(self.meta_path) and os.path.isfile(self.path) and not os.path.isfile(self.journal_path):
            self._save_meta()

    def _recover(self, text: str) -> None:
        """Rebuild the rows of a damaged ledger.json.

        Sessions whose logs still exist are scanned again anyway. The ones whose logs
        are gone exist only here, and ``ledger.meta.json`` holds a second copy of them.
        """
        entries = _readable_entries(text)
        try:
            with open(self.meta_path, "r", encoding="utf-8") as handle:
                meta = json.load(handle)
        except (OSError, ValueError):
            meta = None
        if isinstance(meta, dict) and meta.get("version") == LEDGER_VERSION:
            orphans = meta.get("orphans")
            paths = meta.get("source_paths")
            for key, session in (orphans.items() if isinstance(orphans, dict) else ()):
                if key not in entries and isinstance(session, dict):
                    known = paths.get(key) if isinstance(paths, dict) else None
                    entries[key] = {"source_paths": known, "source_path": session.get("file"), "session": session}
        for entry in entries.values():
            _migrate_entry(entry)
        self.entries = entries

    def _set_aside(self, path: str) -> None:
        """Keep a file this run could not (fully) read: it may hold the only copy of old sessions."""
        base = "%s.unreadable-%s" % (path, time.strftime("%Y%m%dT%H%M%S", time.gmtime()))
        target, n = base, 2
        while os.path.lexists(target):
            target, n = "%s-%d" % (base, n), n + 1
        replace_with_retry(path, target)
        sys.stderr.write("kanjo: could not read %s; kept it as %s and wrote a new one with %d recovered rows\n"
                         % (path, os.path.basename(target), len(self._entries)))

    def _find_entries(self, target_keys: Iterable[str]) -> Dict[str, dict]:
        results = {}
        missing = [k for k in target_keys if k not in self._entries]
        if not missing or not os.path.isfile(self.path):
            return results
        try:
            with open(self.path, "rb") as handle:
                with mmap.mmap(handle.fileno(), 0, access=mmap.ACCESS_READ) as data:
                    dec = json.JSONDecoder()
                    for k in missing:
                        needle = json.dumps(k, ensure_ascii=False).encode("utf-8", "replace") + b":"
                        pos = data.find(needle)
                        if pos < 0:
                            continue
                        start = pos + len(needle)
                        size = 4096
                        while True:
                            end = min(start + size, len(data))
                            try:
                                val, _ = dec.raw_decode(data[start:end].decode("utf-8").lstrip())
                                break
                            except (ValueError, UnicodeDecodeError):
                                if end == len(data):
                                    raise
                                size *= 2
                        if isinstance(val, dict):
                            _migrate_entry(val)
                            results[k] = val
        except (OSError, ValueError):
            pass
        return results

    def _find_single_entry(self, target_key: str) -> Optional[dict]:
        res = self._find_entries([target_key])
        return res.get(target_key)

    def prepare_updates(self, keys: Iterable[str]) -> None:
        """Load once when a batch would otherwise repeatedly search the snapshot."""
        if not self._loaded:
            missing = sum(1 for key in keys if key in self._known_keys and key not in self._entries)
            if missing >= 32:
                self._ensure_loaded()

    def is_known_key(self, key: str) -> bool:
        if not self._loaded and hasattr(self, "_known_keys"):
            return key in self._known_keys
        return key in self._entries

    def is_known(self, agent: str, session_id: str, parent: Optional[str]) -> bool:
        key = entry_key(agent, session_id, parent)
        return self.is_known_key(key)

    def note_file(self, session: Session, source_paths: Union[str, List[str]], partial: bool = False) -> None:
        """Upsert ``session``, unioning ``source_paths`` with any already stored.

        ``source_paths`` is one path or a list. No-op when every path is already
        recorded and its signature is unchanged. ``source_path`` stays the first
        sorted path so older readers still see a single file. ``partial`` marks a
        result that misses a file beside the log; a complete one replaces it even
        though the log itself is the same.
        """
        incoming = [source_paths] if isinstance(source_paths, str) else list(source_paths or [])
        deduped: List[str] = []
        for path in incoming:
            if isinstance(path, str) and path and path not in deduped:
                deduped.append(path)
        if not deduped:
            return
        for path in deduped:
            self._drop_folder_name_row(session, path)
            self._drop_marker(session.agent, path)
        sigs_now = {path: self._signature_when_read(path) for path in deduped}
        key = entry_key(session.agent, session.id, session.subagent_of)
        old = self._entries.get(key)
        if old is None and not self._loaded and hasattr(self, "_known_keys") and key in self._known_keys:
            old = self._find_single_entry(key)
        old_is_session = _is_session_entry(old)
        old_paths = paths_of(old) if old_is_session else []
        new_paths = sorted(set(old_paths) | set(deduped))
        old_sigs = _known_sigs(old) if old_is_session else {}
        if (old_is_session and set(deduped) <= set(old_paths)
                and all(old_sigs.get(path) == sigs_now[path] for path in deduped)
                and (partial or not old.get("partial"))):
            return
        dumped = _dump_session(session)
        if old_is_session and old.get("session") == dumped:
            known = dict(old_sigs)
            known.update(sigs_now)
            old["source_paths"] = new_paths
            old["source_path"] = new_paths[0]
            if len(new_paths) > 1:
                old["path_sigs"] = {path: known[path] for path in new_paths if path in known}
            old["file_sig"] = known.get(new_paths[0])
            old.pop("partial", None)
            if partial:
                old["partial"] = True
            self._entries[key] = old
            self.dirty = True
            self.dirty_keys.add(key)
            return
        known = dict(old_sigs)
        known.update(sigs_now)
        primary = new_paths[0]
        file_sig = known.get(primary)
        if file_sig is None:
            file_sig = _signature(primary)
        entry = {
            "session": dumped,
            "source_path": primary,
            "source_paths": new_paths,
            "imported_at": iso_utc(time.time()),
            "file_sig": file_sig,
        }
        if partial:
            entry["partial"] = True
        if len(new_paths) > 1:
            entry["path_sigs"] = {path: known[path] for path in new_paths if path in known}
        self._entries[key] = entry
        self.dirty = True
        self.dirty_keys.add(key)
        if hasattr(self, "_known_keys"):
            self._known_keys.add(key)
        if hasattr(self, "_meta_orphans"):
            self._meta_orphans.pop(key, None)
        if hasattr(self, "_summary") and self._summary:
            self._summary["updated_at"] = iso_utc(time.time())

    def note_unparsed(self, agent: str, source_path: str, error: Optional[str] = None) -> None:
        """Record a discovered file that did not become a session.

        ``error`` is the parse failure text. Without it the file had no billable
        messages and any session row that listed this path loses it, so the file
        is not exported as a session later.
        """
        self._ensure_loaded()
        sig = self._signature_when_read(source_path)
        key = marker_key(agent, source_path)
        paths = [source_path]
        old = self.entries.get(key)
        same_file = (isinstance(old, dict) and old.get("source_paths") == paths
                     and old.get("file_sig") == sig and "session" not in old)
        if same_file and error is None and old.get("empty") is True and "error" not in old:
            return
        if same_file and error is not None and old.get("error") == error:
            return
        if error is None:
            self._detach_path(agent, source_path)
        entry = {
            "source_paths": paths,
            "file_sig": sig,
            "imported_at": iso_utc(time.time()),
        }
        if error is None:
            entry["empty"] = True
        else:
            entry["error"] = error
        self.entries[key] = entry
        self.dirty = True
        self.dirty_keys.add(key)

    def drop_partial(self, agent: str, source_path: str, keep: str) -> None:
        """Remove incomplete results of ``source_path`` other than row ``keep``: the file that was
        missing may hold the session's id, and the session would count twice."""
        for key, entry in list(self.entries.items()):
            if (key != keep and _is_session_entry(entry) and entry.get("partial")
                    and agent_of(key, entry) == agent and source_path in paths_of(entry)):
                del self.entries[key]
                self.dirty = True
                self.dirty_keys.add(key)

    def _drop_marker(self, agent: str, source_path: str) -> None:
        key = marker_key(agent, source_path)
        if key in self._entries or (not self._loaded and hasattr(self, "_known_keys") and key in self._known_keys):
            self._entries.pop(key, None)
            if hasattr(self, "_known_keys"):
                self._known_keys.discard(key)
            self.dirty = True
            self.dirty_keys.add(key)

    def _drop_folder_name_row(self, session: Session, path: str) -> None:
        """Kimi names a session after its folder until ``state.json`` gives the id. The row
        saved before that is the same session and would count twice once the log is gone."""
        if session.agent != "kimicode":
            return
        folder = os.path.dirname(path)
        name = os.path.basename(folder)
        above = os.path.dirname(folder)
        if os.path.basename(above) == "agents":
            name = "%s_%s" % (os.path.basename(os.path.dirname(above)), name)
        if name == session.id:
            return
        key = entry_key(session.agent, name, session.subagent_of)
        if key not in self._entries and (self._loaded or key not in getattr(self, "_known_keys", ())):
            return
        row = self._entries.get(key) or self._find_single_entry(key)
        if not _is_session_entry(row) or paths_of(row) != [path]:
            return
        self._entries.pop(key, None)
        if hasattr(self, "_known_keys"):
            self._known_keys.discard(key)
        if hasattr(self, "_meta_orphans"):
            self._meta_orphans.pop(key, None)
        self.dirty = True
        self.dirty_keys.add(key)

    def restore_lost(self, session: Session, path: str) -> Session:
        """``session`` was just read from ``path``. Put back what an earlier run learned from
        files that are gone since: Qwen's usage files, or the side file with the id, project
        folder and title. The parse cache cannot tell after an upgrade or a cleared cache."""
        qwen = session.agent == "qwen"
        if not qwen and not side_file_missing(path):
            return session
        rows = [row for row in self._rows_for_path(path)
                if agent_of(None, row) == session.agent and isinstance(row["session"].get("messages"), list)]
        if not rows:
            return session
        if qwen:
            row = max(rows, key=lambda r: len(r["session"]["messages"]))
            before, now = _known_sigs(row).get(path), _signature(path)
            same_chat = isinstance(before, list) and now and before[:1] == now[:1]
            if same_chat and len(row["session"]["messages"]) > len(session.messages):
                return _load_session(row["session"])
            return session
        # Without its side file a session is named after its folder: prefer the row with the real id.
        known = _load_session(max(rows, key=lambda r: r["session"].get("id") != session.id)["session"])
        if known.id != session.id:
            old, new = (":%s:" % sid.rsplit("/", 1)[-1] for sid in (session.id, known.id))
            for message in session.messages:
                message.key = message.key.replace(old, new, 1) if message.key else message.key
            session.id, session.subagent_of = known.id, known.subagent_of
        session.title = session.title or known.title
        if known.cwd and not session.cwd:
            session.cwd = known.cwd
            session.cwd_counts = session.cwd_counts or known.cwd_counts
            session.branch = session.branch or known.branch
            session.remote_hints = session.remote_hints or known.remote_hints
            for message in session.messages:
                message.cwd = message.cwd or known.cwd
                message.branch = message.branch or known.branch
        return session

    def _rows_for_path(self, path: str) -> List[dict]:
        """Session rows that list ``path``, without loading the whole ledger for a few files."""
        if self._keys_by_path is None:
            self._keys_by_path = {}
            listed = {} if self._loaded else dict(getattr(self, "_meta_source_paths", {}))
            listed.update((key, paths_of(entry)) for key, entry in self._entries.items() if _is_session_entry(entry))
            for key, paths in listed.items():
                for each in paths if isinstance(paths, list) else ():
                    if isinstance(each, str):
                        self._keys_by_path.setdefault(each, []).append(key)
            self._searches = 0
        rows = []
        for key in self._keys_by_path.get(path, ()):
            if not self.is_known_key(key):
                continue
            row = self._entries.get(key)
            if row is None and not self._loaded:
                self._searches += 1
                if self._searches > 32:
                    self._ensure_loaded()
                    row = self._entries.get(key)
                else:
                    row = self._find_single_entry(key)
            if _is_session_entry(row):
                rows.append(row)
        return rows

    def _detach_path(self, agent: str, source_path: str) -> None:
        """Remove ``source_path`` from session rows. Drop a row whose last path it was."""
        for key, entry in list(self.entries.items()):
            if not _is_session_entry(entry) or agent_of(key, entry) != agent:
                continue
            current = paths_of(entry)
            if source_path not in current:
                continue
            remaining = [path for path in current if path != source_path]
            if not remaining:
                del self.entries[key]
                self.dirty = True
                self.dirty_keys.add(key)
                continue
            sigs = _known_sigs(entry)
            sigs.pop(source_path, None)
            entry["source_paths"] = remaining
            entry["source_path"] = remaining[0]
            if len(remaining) > 1:
                entry["path_sigs"] = {path: sigs[path] for path in remaining if path in sigs}
            else:
                entry.pop("path_sigs", None)
            if remaining[0] in sigs:
                entry["file_sig"] = sigs[remaining[0]]
            self.dirty = True
            self.dirty_keys.add(key)

    def set_scan_scope(self, scope: Optional[ScanScope]) -> None:
        """Judge database-backed session paths against what this scan discovered."""
        self._scope = scope

    def orphan_sessions(self, exclude_keys=None) -> List[Tuple[str, Session]]:
        """Session entries whose log files are all gone, as ``(key, session)``.

        Empty and error rows are not sessions. A row that still has one file on
        disk is skipped; the scan reads that file.
        """
        lazy = not self._loaded and hasattr(self, "_known_keys")
        if lazy:
            unseen = [k for k in (self._known_keys - set(exclude_keys or ())) - set(getattr(self, "_meta_orphans", {})) if k.count("\0") == 2]
            new_orphan_possible = False
            missing_paths_keys = []
            meta_paths = getattr(self, "_meta_source_paths", {})
            for k in unseen:
                paths = meta_paths.get(k)
                if paths is not None:
                    if all(_path_gone(p, k.split("\0", 1)[0], self._scope) for p in paths):
                        new_orphan_possible = True
                        break
                else:
                    missing_paths_keys.append(k)
            if not new_orphan_possible and missing_paths_keys:
                found_entries = self._find_entries(missing_paths_keys)
                for k in missing_paths_keys:
                    entry = self._entries.get(k) or found_entries.get(k)
                    if entry is not None:
                        meta_paths[k] = paths_of(entry)
                        if _all_missing(entry, agent_of(k, entry), self._scope):
                            new_orphan_possible = True
                            break
            if not new_orphan_possible:
                # A recorded orphan whose session was read again is no longer one.
                meta_orphans = getattr(self, "_meta_orphans", {})
                revived = [k for k in meta_orphans if exclude_keys and k in exclude_keys]
                for k in revived:
                    meta_orphans.pop(k, None)
                if missing_paths_keys or revived:
                    self._save_meta()
                found = []
                for k, s in getattr(self, "_meta_orphans", {}).items():
                    if exclude_keys and k in exclude_keys:
                        continue
                    if k in self.dirty_keys and k not in self._entries:
                        continue
                    try:
                        found.append((k, _load_session(dict(s))))
                    except (TypeError, KeyError, ValueError):
                        pass
                return found
        self._ensure_loaded()
        found = []
        for key, entry in self._entries.items():
            if exclude_keys and key in exclude_keys:
                continue
            if not _is_session_entry(entry) or not _all_missing(entry, agent_of(key, entry), self._scope):
                continue
            try:
                found.append((key, _load_session(dict(entry["session"]))))
            except (TypeError, KeyError, ValueError):
                continue
        if lazy:
            # Record the new orphans so later runs stay on the meta fast path.
            self._save_meta()
        return found

    def signatures_by_path(self) -> Dict[str, list]:
        self._ensure_loaded()
        found: Dict[str, list] = {}
        for entry in self._entries.values():
            if not isinstance(entry, dict):
                continue
            sigs = _known_sigs(entry)
            for path in paths_of(entry):
                found.setdefault(path, []).append(sigs.get(path, entry.get("file_sig")))
        return found

    def summary(self) -> dict:
        if not self._loaded and hasattr(self, "_summary") and self._summary:
            s = dict(self._summary)
            if hasattr(self, "_meta_orphans"):
                s["orphaned"] = len(self._meta_orphans)
            if self.dirty:
                s["updated_at"] = self.updated_at or _EMPTY_UPDATED_AT
                if hasattr(self, "_known_keys"):
                    s["sessions"] = len([k for k in self._known_keys if k.count("\0") == 2])
            return s
        return self._compute_summary()

    def _compute_summary(self) -> dict:
        self._ensure_loaded()
        sessions = orphaned = empty = errors = 0
        for entry in self._entries.values():
            if isinstance(entry, dict) and entry.get("empty") is True and not _is_session_entry(entry):
                empty += 1
                continue
            if isinstance(entry, dict) and "error" in entry and not _is_session_entry(entry):
                errors += 1
                continue
            sessions += 1
            if _all_missing(entry, agent_of(None, entry), self._scope):
                orphaned += 1
        return {
            "path": self.path,
            "sessions": sessions,
            "orphaned": orphaned,
            "empty": empty,
            "errors": errors,
            "updated_at": self.updated_at or _EMPTY_UPDATED_AT,
        }

    def size_bytes(self) -> int:
        try:
            return os.path.getsize(self.path)
        except OSError:
            return 0

    def forget_orphans(self) -> int:
        # The last scan's orphans include sessions deleted inside a database
        # that still exists; only a scan can tell those apart.
        recorded = set(getattr(self, "_meta_orphans", {})) if not self._loaded else set()
        self._ensure_loaded()
        gone = []
        for key, entry in self.entries.items():
            if any(wsl.log_state(path) in (wsl.AWAY, wsl.OFF) for path in paths_of(entry)):
                continue  # out of reach is not gone
            if _is_session_entry(entry) and (key in recorded or _all_missing(entry, agent_of(key, entry), self._scope)):
                gone.append(key)
        for key in gone:
            del self.entries[key]
        if gone:
            self.dirty = True
            self.dirty_keys.update(gone)
            with self.locked():
                self.save()
        return len(gone)

    def _leave_newer_entries(self) -> None:
        """Another process saved since this one started: do not write a session whose log
        has changed since it was read here. The other process may have read the newer log;
        if it did not, the next run has to: ``left_out`` tells the caller to take these logs out
        of the parse cache, or that run would find them unchanged and record nothing."""
        for key in list(self.dirty_keys):
            entry = self._entries.get(key)
            if not _is_session_entry(entry):
                continue
            for path, sig in _known_sigs(entry).items():
                now = _signature(path)
                if now is not None and now != sig:
                    self.dirty_keys.discard(key)
                    self.dirty = bool(self.dirty_keys)
                    self.left_out.update(paths_of(entry))
                    break

    def save(self) -> None:
        """Atomic replace, or append to journal when change is proportional."""
        if self.dirty and self._files_now() != self._opened_at:
            self._leave_newer_entries()
        if not self.dirty:
            return
        os.makedirs(self.dir, mode=0o700, exist_ok=True)
        _owner_only(self.dir, 0o700)
        for path in (self.path, self.journal_path, self.meta_path):
            _owner_only(path, 0o600)
        stamp = iso_utc(time.time())

        # Proportional save: append to journal if under threshold and ledger.json exists
        if os.path.isfile(self.path) and not self._damaged and self.dirty_keys and len(self.dirty_keys) <= 500:
            try:
                j_size = os.path.getsize(self.journal_path) if os.path.isfile(self.journal_path) else 0
                if j_size < 5 * 1024 * 1024:
                    needs_newline = False
                    if j_size:
                        with open(self.journal_path, "rb") as handle:
                            handle.seek(-1, os.SEEK_END)
                            needs_newline = handle.read(1) != b"\n"
                    with open(self.journal_path, "a", encoding="utf-8", errors="replace", opener=_private) as handle:
                        if needs_newline:
                            handle.write("\n")
                        for key in sorted(self.dirty_keys):
                            if key in self._entries:
                                handle.write(json.dumps({"k": key, "v": self._entries[key], "u": stamp}, ensure_ascii=False) + "\n")
                            else:
                                handle.write(json.dumps({"k": key, "d": 1, "u": stamp}, ensure_ascii=False) + "\n")
                    self.updated_at = stamp
                    self.dirty = False
                    self.dirty_keys.clear()
                    self._opened_at = self._files_now()
                    return
            except OSError:
                pass

        if not self._loaded or self._files_now() != self._read_from:
            self._load_full()  # keeps what another process saved since; this run's changes win
        payload = {"version": LEDGER_VERSION, "updated_at": stamp, "entries": self.entries}
        tmp = "%s.%d.%s.tmp" % (self.path, os.getpid(), uuid.uuid4().hex[:8])
        try:
            data = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
            with open(tmp, "w", encoding="utf-8", errors="replace", opener=_private) as handle:
                handle.write(data)
                handle.write("\n")
            del data
            if self._unread and os.path.lexists(self.path):
                self._set_aside(self.path)
                self._unread = self._damaged = False
            replace_with_retry(tmp, self.path)
            try:
                if os.path.isfile(self.journal_path):
                    if self._journal_unread:
                        self._set_aside(self.journal_path)
                        self._journal_unread = False
                    else:
                        os.unlink(self.journal_path)
            except OSError:
                pass
        except Exception:
            try:
                os.remove(tmp)
            except OSError:
                pass
            raise
        self.updated_at = stamp
        self.dirty = False
        self.dirty_keys.clear()
        self._opened_at = self._read_from = self._files_now()
        self._save_meta()

    def _save_meta(self) -> None:
        if self._unread:
            return  # it would describe the file as if the missing rows were not in it
        try:
            if not os.path.isfile(self.path):
                return
            st = os.stat(self.path)
            orphans = {}
            source_paths = {}
            if self._loaded:
                for k, entry in self.entries.items():
                    if _is_session_entry(entry):
                        source_paths[k] = paths_of(entry)
                        if _all_missing(entry, agent_of(k, entry), self._scope):
                            orphans[k] = entry["session"]
                known_keys = list(self.entries.keys())
                summary = self._compute_summary()
            else:
                source_paths = dict(getattr(self, "_meta_source_paths", {}))
                orphans = dict(getattr(self, "_meta_orphans", {}))
                known_keys = list(getattr(self, "_known_keys", []))
                summary = dict(getattr(self, "_summary", {}))
                if summary:
                    summary["orphaned"] = len(orphans)
            meta = {
                "version": LEDGER_VERSION,
                "mtime_ns": st.st_mtime_ns,
                "size": st.st_size,
                "updated_at": self.updated_at,
                "summary": summary,
                "known_keys": known_keys,
                "source_paths": source_paths,
                "orphans": orphans,
            }
            tmp = "%s.%d.part" % (self.meta_path, os.getpid())
            with open(tmp, "w", encoding="utf-8", errors="replace", opener=_private) as handle:
                handle.write(json.dumps(meta, ensure_ascii=False, separators=(",", ":")))
            replace_with_retry(tmp, self.meta_path)
        except OSError:
            pass
