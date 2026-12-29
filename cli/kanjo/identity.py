"""Path -> project identity (ATTRIBUTION.md section 2).

A project is identified by the normalized URL of its git remote (``origin``,
or the first remote when there is no origin). Worktrees are folded into their
main repository; several clones with the same remote are the same project.
A git repository without a remote that sits inside another git repository
(``FocusApp/Packages/FocusKit``) is folded into the enclosing repository's
project; one that is not nested is identified by the absolute path of its
(main) root directory.

Everything here reads files directly (``.git``, ``.git/config``,
``.git/worktrees/*/gitdir``) instead of running ``git``: it is faster, needs
no git binary, and still works for worktrees whose admin dir was pruned
(the ``.git`` file then points at a missing ``.../.git/worktrees/<name>``).
The registered worktree list read from ``.git/worktrees`` is what
``git worktree list`` prints.
"""

from __future__ import annotations

import functools
import ntpath
import os
import posixpath
import re
import tempfile
from collections import Counter, defaultdict
from dataclasses import dataclass, field, replace
from typing import Callable, Dict, Iterable, List, Optional, Set, Tuple
from urllib.parse import unquote

from . import winsupport, wsl

# Directories that never become a project on their own (missing-path fallback).
_TEMP_PREFIXES = ("/tmp/", "/private/tmp/", "/var/folders/", "/private/var/folders/")
# Home subdirectories that hold application and agent data, never projects
# (dot directories are excluded separately).
_TOOL_HOME_DIRS = frozenset({"library", "appdata"})
# Home-relative folders where an app creates one working folder per chat by
# itself (not projects): the Codex desktop app's ``~/Documents/Codex/<date>/<slug>``
# and ``~/Documents/Codex/<date>-<slug>``. Compared case-insensitively.
_TOOL_HOME_PREFIXES = (("documents", "codex"),)

_CLEAN_CACHE: Dict[str, Optional[str]] = {}
_WINDOWS_ABS_PATH = re.compile(r"^(?:[A-Za-z]:[\\/]|\\\\)")


def _temp_roots() -> Tuple[str, ...]:
    """Temporary directory roots, POSIX ones plus ``%TEMP%`` / ``%LOCALAPPDATA%\\Temp``."""
    return _TEMP_PREFIXES + _win_temp_prefixes()


def _win_temp_prefixes() -> Tuple[str, ...]:
    """``%TEMP%`` / ``%LOCALAPPDATA%\\Temp`` as temporary roots (PathKinds parity)."""
    if not winsupport.is_windows():
        return ()
    return tuple(p for p in winsupport.temp_dirs() if p)


def _is_win_path(p: str) -> bool:
    """Windows absolute path (C:\\..., C:/..., \\\\server\\...). Backslash is a
    separator only in these; in POSIX paths it is an ordinary character (and
    often junk from shell text such as a literal "\\n"), so it must not split."""
    return bool(_WINDOWS_ABS_PATH.match(p or ""))


@functools.lru_cache(maxsize=65536)
def _win_key(p: str) -> str:
    """Comparison key for a Windows path: separators unified, case folded, and the
    ``\\\\?\\`` / ``\\\\localhost\\C$`` / SUBST spellings of one location folded together.

    Cached because prefix lookups on Windows call it for every entry of a table on every
    uncached lookup."""
    return ntpath.normcase(winsupport.canonical_windows_path(p.replace("/", "\\")))


@functools.lru_cache(maxsize=65536)
def _fold_table_key(key) -> Optional[str]:
    """Folded whole-component prefix of a Windows table key, ``None`` for other keys."""
    if isinstance(key, str) and _is_win_path(key):
        return _win_key(key).rstrip("\\") + "\\"
    return None


def _canon_win(p: str) -> str:
    """Canonical spelling of a Windows path: backslashes, upper-case drive, no ``.``/``..``,
    extended and admin-share prefixes and SUBST drives folded (see winsupport)."""
    out = winsupport.canonical_windows_path(p.replace("/", "\\"))
    if len(out) >= 2 and out[1] == ":":
        out = out[0].upper() + out[1:]
    return out


def _is_subpath(p: str, prefix: str) -> bool:
    if not _is_win_path(prefix):
        clean_prefix = prefix.rstrip("/")
        return p == clean_prefix or p.startswith(clean_prefix + "/")
    c, pre = _win_key(p), _win_key(prefix).rstrip("\\/")
    if c == pre:
        return True
    return c.startswith(pre + "\\") or c.startswith(pre + "/")


def _rel_under(path: str, root: str) -> Optional[str]:
    """``path`` relative to ``root`` when it is inside it, else ``None``.

    Separators of the path's own flavour are used: ``/`` for POSIX paths (also on
    a Windows host) and ``\\`` for Windows paths, so a slice never leaves a mixed
    spelling behind.
    """
    if not path or not root:
        return None
    base = root.rstrip("\\/")
    if not winsupport.is_subpath(path, base):
        return None
    rel = path[len(base):]
    if _is_win_path(base):
        return rel.lstrip("\\/")
    return rel[1:] if rel.startswith("/") else rel


def _join_rel(root: str, rel: str) -> str:
    """``root`` + relative ``rel`` with the separator rules of ``root``."""
    if not rel:
        return root
    return winsupport.join(root, *[p for p in re.split(r"[\\/]+", rel) if p])


def _same_path(p: str, prefix: str) -> bool:
    """``p == prefix`` with Windows case/separator folding, exact on POSIX."""
    if _is_win_path(p) or _is_win_path(prefix):
        return _win_key(p).rstrip("\\/") == _win_key(prefix).rstrip("\\/")
    return p == prefix


def _path_basename(path: str) -> str:
    if not _is_win_path(path):
        return os.path.basename(path.rstrip("/"))
    p = path.rstrip("/\\")
    return ntpath.basename(p)


def clear_clean_cache() -> None:
    _CLEAN_CACHE.clear()


def _private_alias(path: str) -> str:
    """macOS spells the same directory /tmp/x and /private/tmp/x."""
    for short in ("/tmp", "/var", "/etc"):
        if path == short or path.startswith(short + "/"):
            return "/private" + path
        if path == "/private" + short or path.startswith("/private" + short + "/"):
            return path[len("/private"):]
    return path


# The same server under another name: SSH over port 443, and the web site.
_HOST_ALIASES = {"ssh.github.com": "github.com", "www.github.com": "github.com",
                 "altssh.gitlab.com": "gitlab.com", "altssh.bitbucket.org": "bitbucket.org"}


def normalize_remote(url: str) -> Optional[str]:
    """``git@github.com:cclank/tokei.git`` / ``https://github.com/cclank/tokei(.git)``
    -> ``github.com/cclank/tokei``. Protocol, user name, ``.git`` suffix and
    trailing slashes are removed; host and path are lowercased."""
    if not url:
        return None
    u = url.strip()
    if not u:
        return None
    if u.startswith("file://"):
        p = unquote(u[len("file://"):])
        if re.match(r"^/[A-Za-z]:", p):
            p = p[1:]
        return _canon_win(p) if _is_win_path(p) else winsupport.normpath(p)
    if u.startswith("/") or u.startswith("~") or u.startswith(".") or bool(_WINDOWS_ABS_PATH.match(u)):
        if _is_win_path(u):
            return _canon_win(os.path.expanduser(u))
        return winsupport.normpath(os.path.expanduser(u))
    m = re.match(r"^[A-Za-z][A-Za-z0-9+.\-]*://(.*)$", u)
    if m:
        rest = m.group(1)
        host, _, path = rest.partition("/")
        host = host.rsplit("@", 1)[-1]  # a password may contain "@"
        host = re.sub(r":\d*$", "", host)  # drop port
    else:
        # scp-like syntax: [user@]host:path
        m = re.match(r"^(?:[^@/]+@)?([^:/]+):(.*)$", u)
        if not m:
            return None
        host, path = m.group(1), m.group(2)
    path = path.strip("/")
    while path.endswith("/"):
        path = path[:-1]
    if path.lower().endswith(".git"):
        path = path[:-4]
    path = path.strip("/")
    if not host:
        return None
    host = host.lower()
    return _HOST_ALIASES.get(host, host) + ("/" + path.lower() if path else "")


def _remote_display_name(url: str) -> Optional[str]:
    if not url:
        return None
    tail = re.split(r"[/:]", url.strip().rstrip("/"))[-1]
    if tail.lower().endswith(".git"):
        tail = tail[:-4]
    return tail or None


def _git_config_value(text: str) -> str:
    """A git config value without its quotes, escapes and trailing comment."""
    out = []
    keep = 0  # length up to the last character that is not trailing blank space
    quoted = False
    chars = iter(text.strip())
    for char in chars:
        if char == '"':
            quoted = not quoted
            keep = len(out)
            continue
        if char in "#;" and not quoted:
            break
        if char == "\\":
            following = next(chars, "")
            out.append(following if following in ('"', "\\") else char + following)
            keep = len(out)
            continue
        out.append(char)
        if quoted or not char.isspace():
            keep = len(out)
    return "".join(out[:keep])


def parse_git_config_remotes(text: str) -> List[tuple]:
    """Return [(remote name, url)] in file order."""
    remotes = []
    current = None
    for raw in text.splitlines():
        line = raw.strip()
        if not line or line.startswith(("#", ";")):
            continue
        sec = re.match(r'^\[\s*remote\s+"([^"]+)"\s*\]\s*(.*)$', line, re.IGNORECASE)
        if sec:
            current, line = sec.groups()
        elif line.startswith("["):
            current = None
        if current is not None:
            kv = re.match(r"^url\s*=\s*(.+)$", line, re.IGNORECASE)
            value = _git_config_value(kv.group(1)) if kv else ""
            if value:
                remotes.append((current, value))
    return remotes


def pick_remote(remotes: List[tuple]) -> Optional[str]:
    for name, url in remotes:
        if name == "origin":
            return url
    return remotes[0][1] if remotes else None


@dataclass
class Project:
    id: str
    name: str
    remote: Optional[str]
    paths: Set[str] = field(default_factory=set)
    path_missing_hint: bool = False
    fs_root: str = ""

    @property
    def path_missing(self) -> bool:
        res = getattr(self, "_cached_path_missing", None)
        if res is not None:
            return res
        if not self.paths:
            res = self.path_missing_hint
        else:
            res = not any(wsl.exists(self.fs_root + p) for p in self.paths)
        self._cached_path_missing = res
        return res

    @property
    def local_paths(self) -> List[str]:
        return list(self.paths)

    def add_path(self, path: str) -> None:
        if path:
            if path not in self.paths:
                self.paths.add(path)
                self._cached_path_missing = None


@dataclass
class RepoInfo:
    root: str           # the working tree root that contains the path
    main_root: str      # main working tree root (worktrees -> main repo)
    common_dir: str     # shared .git dir
    remote_url: Optional[str]
    # enclosing repository, set only when this one has no remote (nested repo)
    outer: Optional["RepoInfo"] = None
    # one of its git files could not be opened, so the remote or the root may be wrong: not cached
    unread: bool = False


def _dump_repo(info: Optional[RepoInfo]) -> Optional[dict]:
    if info is None:
        return None
    return {
        "root": info.root,
        "main_root": info.main_root,
        "common_dir": info.common_dir,
        "remote_url": info.remote_url,
        "outer": _dump_repo(info.outer),
    }


def _load_repo(d: Optional[dict]) -> Optional[RepoInfo]:
    if d is None:
        return None
    return RepoInfo(
        root=d["root"],
        main_root=d["main_root"],
        common_dir=d["common_dir"],
        remote_url=d.get("remote_url"),
        outer=_load_repo(d.get("outer")),
    )


def _session_worktree_sig(s) -> str:
    tps = getattr(s, "tool_paths", ())
    return "%s:%s:%d:%s" % (
        getattr(s, "cwd", "") or "",
        len(getattr(s, "messages", ())),
        len(tps),
        getattr(s, "ended", 0.0),
    )


class Resolver:
    """Maps arbitrary paths found in logs to projects. All lookups are memoized."""

    def __init__(self, aliases: Optional[Dict[str, List[str]]] = None, home: Optional[str] = None,
                 fs_root: Optional[str] = None, repo_cache=None, worktree_cache=None):
        # fs_root: optional directory that stands in for "/" when touching the
        # filesystem (tests); every path in logs and output stays as logged.
        self.fs_root = (fs_root or "").rstrip("/")
        self.home = home or (os.path.realpath(os.path.expanduser("~")) if not self.fs_root else "/")
        self.projects: Dict[str, Project] = {}
        self._dir_repo: Dict[str, Optional[RepoInfo]] = {}
        self._exists: Dict[str, bool] = {}
        self._resolve_cache: Dict[str, Optional[str]] = {}
        self._worktrees: Dict[str, str] = {}      # worktree path -> project id
        self._seen_common: Set[str] = set()
        self._hints: Dict[str, str] = {}          # path prefix -> remote url from logs
        self.hints_enabled = True
        self._worktree_prefix_cache: Dict[str, Optional[Tuple[str, str]]] = {}
        self._hint_prefix_cache: Dict[str, Optional[Tuple[str, str]]] = {}
        self._fast_resolve_cache: Dict[Tuple[str, bool], Optional[Project]] = {}
        self._alias_of: Dict[str, str] = {}       # member id/path -> canonical id
        self.repo_cache = repo_cache
        self.worktree_cache = worktree_cache
        self._unread: Set[str] = set()  # git files that could not be read; guesses made without them are kept with them
        self._unread_dirs: Set[str] = set()  # folders that count as outside any repository because of such a file
        self._repo_dict_projects: Dict[Tuple, Optional[Project]] = {}
        self._hint_paths_added: Optional[List[Tuple[str, str]]] = None
        self._shares: Set[str] = set()            # network shares that may be opened
        self.allow_shares([self.home])
        for canonical, members in (aliases or {}).items():
            for member in members or []:
                self._alias_of[self._alias_key(member)] = canonical

    @property
    def _projects(self) -> Dict[str, Project]:
        return self.projects

    # ---- aliases ---------------------------------------------------------
    @staticmethod
    def _alias_key(value: str) -> str:
        value = (value or "").strip()
        if value.startswith("/") or value.startswith("~") or bool(_WINDOWS_ABS_PATH.match(value)):
            if _is_win_path(value):
                # Windows aliases match regardless of case and separators, so a config
                # written as C:\Users\Alice\hits a log path of c:/users/alice.
                return os.path.expanduser(value)
            return winsupport.normpath(winsupport.expanduser(value))
        return normalize_remote(value) or value.lower()

    def canonical_id(self, pid: str, paths=()) -> str:
        if pid in self._alias_of:
            return self._alias_of[pid]
        if _is_win_path(pid):
            # Windows paths are matched case- and separator-insensitively.
            for key, canonical in self._alias_of.items():
                if _is_win_path(key) and _same_path(pid, key):
                    return canonical
        for p in paths:
            for key, canonical in self._alias_of.items():
                if (key.startswith("/") or bool(_WINDOWS_ABS_PATH.match(key))) and (_same_path(p, key) or _is_subpath(p, key)):
                    return canonical
        return pid

    # ---- network paths ---------------------------------------------------
    def allow_shares(self, paths: Iterable[str]) -> None:
        """``paths`` are folders an agent worked in: a network share one of them is on
        may be opened."""
        for path in paths:
            share = winsupport.network_share(path)
            if share:
                self._shares.add(share)

    def _off_limits(self, path: str) -> bool:
        """A network path no agent worked in. Shell text in the logs is full of things that
        look like one (``\\\\u001b``, ``\\\\server\\share`` in an example). On Windows, merely
        checking whether it exists contacts that host, which takes seconds and may send
        the user's credentials, so it is never touched."""
        if self.fs_root or not winsupport.is_windows():
            return False
        share = winsupport.network_share(path)
        return share is not None and share not in self._shares

    # ---- filesystem helpers ---------------------------------------------
    def _fs(self, path: str) -> str:
        return self.fs_root + path if self.fs_root else wsl.disk_path(path)

    def _real(self, path: str) -> str:
        if not self.fs_root:
            return winsupport.normpath(path) if path.startswith(wsl.PREFIX) else os.path.realpath(path)
        real = os.path.realpath(self.fs_root + path)
        root = os.path.realpath(self.fs_root)
        if not real.startswith(root):
            return winsupport.normpath(path)
        if winsupport.is_windows_path(path):
            # ``fs_root`` stands in for "/" and only ever holds POSIX log paths, so a
            # Windows path has no filesystem meaning here: keep its own spelling.
            return winsupport.normpath(path)
        # ``realpath`` answers in the host's spelling. A POSIX log path must stay
        # POSIX -- on Windows the slice would otherwise yield "\Users\alice\...",
        # which is neither absolute nor comparable with the logged path.
        return real[len(root):].replace(os.sep, "/") or "/"

    def _exists_cached(self, path: str) -> bool:
        if path not in self._exists:
            self._exists[path] = os.path.exists(self._fs(path))
        return self._exists[path]

    def _repo_for_path(self, path: str) -> Optional[RepoInfo]:
        """Nearest enclosing git working tree, walking up from ``path`` (which
        may no longer exist). Every directory visited is memoized, so a scan
        costs about one ``lstat`` per distinct path. A leaf that looks like a
        file name is checked too: ``next.js`` or ``name.github.io`` may be a
        repository, and its answer also counts for everything below it."""
        if path in self._dir_repo:
            return self._dir_repo[path]
        if self._off_limits(path):
            return None
        if self.repo_cache is not None:
            hit, cached = self.repo_cache.get(path, self.fs_root)
            if hit:
                info = _load_repo(cached)
                self._dir_repo[path] = info
                alt = _private_alias(path)
                if alt != path:
                    self._dir_repo[alt] = info
                return info

        win = _is_win_path(path)
        chain = []
        cur = path
        result = None
        unread = False
        while True:
            if cur in self._dir_repo:
                result = self._dir_repo[cur]
                unread = unread or (result is None and cur in self._unread_dirs)
                break
            if self.repo_cache is not None:
                hit, cached = self.repo_cache.get(cur, self.fs_root)
                if hit:
                    result = _load_repo(cached)
                    break
            chain.append(cur)
            dotgit = winsupport.join(cur, ".git")
            if os.path.lexists(self._fs(dotgit)):
                try:
                    info = self._read_repo(cur, dotgit)
                except OSError as exc:
                    winsupport.note_unread(self._fs(dotgit), exc)
                    self._unread.add(self._fs(dotgit))
                    info, unread = None, True
                if info is not None:
                    result = info
                    break
            # A Windows path must be walked with Windows rules even when the scan
            # runs on another OS (tests) or the path came from another machine.
            parent = winsupport.dirname(cur) if win else os.path.dirname(cur)
            if parent == cur:
                break
            cur = parent

        if unread and result is not None:
            result = replace(result, unread=True)  # an enclosing repository, standing in for the unread one
        dotgit = None
        sig = None
        dumped = None
        if result is not None and not result.unread:
            dotgit = winsupport.join(result.root, ".git")
            stat_path = self._fs(dotgit)
            if self.repo_cache is not None and stat_path in self.repo_cache._stat_sig_cache:
                sig = self.repo_cache._stat_sig_cache[stat_path]
            else:
                try:
                    st = os.stat(stat_path)
                    sig = [st.st_mtime_ns, st.st_ino]
                    if self.repo_cache is not None:
                        self.repo_cache._stat_sig_cache[stat_path] = sig
                except OSError:
                    sig = None
            dumped = _dump_repo(result)

        if unread and result is None:
            for c in chain + [path]:
                self._unread_dirs.update((c, _private_alias(c)))
        for c in chain:
            self._dir_repo[c] = result
            alt_c = _private_alias(c)
            if alt_c != c:
                self._dir_repo[alt_c] = result
            if self.repo_cache is not None:
                if result is None and not unread:
                    self.repo_cache.put(c, None)
                    if alt_c != c:
                        self.repo_cache.put(alt_c, None)
                elif dotgit and sig:
                    self.repo_cache.put(c, dumped, dotgit, sig, fs_root=self.fs_root)
                    if alt_c != c:
                        self.repo_cache.put(alt_c, dumped, dotgit, sig, fs_root=self.fs_root)

        self._dir_repo[path] = result
        alt_p = _private_alias(path)
        if alt_p != path:
            self._dir_repo[alt_p] = result
        if self.repo_cache is not None:
            if result is None and not unread:
                self.repo_cache.put(path, None)
                if alt_p != path:
                    self.repo_cache.put(alt_p, None)
            elif dotgit and sig:
                self.repo_cache.put(path, dumped, dotgit, sig, fs_root=self.fs_root)
                if alt_p != path:
                    self.repo_cache.put(alt_p, dumped, dotgit, sig, fs_root=self.fs_root)

        return result

    def _read_repo(self, root: str, dotgit: str) -> Optional[RepoInfo]:
        win = _is_win_path(root) or _is_win_path(dotgit)

        def j(path: str, *parts: str) -> str:
            # Rules of the path's own flavour, also when this runs on Windows with
            # POSIX paths from another machine (os.path.join would mix separators).
            return winsupport.join(path, *parts)

        def d(path: str) -> str:
            return winsupport.dirname(path)

        def b(path: str) -> str:
            return winsupport.basename(path)

        def norm(path: str) -> str:
            return _canon_win(path) if _is_win_path(path) else winsupport.normpath(path)

        if os.path.isdir(self._fs(dotgit)):
            gitdir = dotgit
        else:
            try:
                with open(self._fs(dotgit), "r", encoding="utf-8", errors="replace") as handle:
                    content = handle.read().strip()
            except FileNotFoundError:
                return None
            if not content.startswith("gitdir:"):
                return None
            gitdir = wsl.beside(root, content[len("gitdir:"):].strip())
            if not (os.path.isabs(gitdir) or winsupport.is_windows_path(gitdir)):
                gitdir = norm(j(root, gitdir))
        unread = False
        common = gitdir
        commondir_file = j(gitdir, "commondir")
        if os.path.isfile(self._fs(commondir_file)):
            try:
                with open(self._fs(commondir_file), "r", encoding="utf-8", errors="replace") as handle:
                    rel = handle.read().strip()
                common = norm(j(gitdir, rel))
            except OSError as exc:
                winsupport.note_unread(self._fs(commondir_file), exc)
                self._unread.add(self._fs(commondir_file))
                unread = True
        elif b(d(gitdir)) == "worktrees":
            # pruned worktree: admin dir is gone, but the layout tells us the main repo
            common = d(d(gitdir))
        if not (self._exists_cached(j(common, "HEAD")) or
                self._exists_cached(j(common, "config")) or
                self._exists_cached(j(dotgit, "HEAD")) or
                self._exists_cached(j(dotgit, "config"))):
            return None
        main_root = d(common) if b(common) == ".git" else root
        remote_url = None
        try:
            with open(self._fs(j(common, "config")), "r", encoding="utf-8", errors="replace") as handle:
                remote_url = pick_remote(parse_git_config_remotes(handle.read()))
        except FileNotFoundError:
            pass
        except OSError as exc:
            winsupport.note_unread(self._fs(j(common, "config")), exc)
            self._unread.add(self._fs(j(common, "config")))
            unread = True
        info = RepoInfo(root=self._real(root), main_root=self._real(main_root),
                        common_dir=common, remote_url=remote_url, unread=unread)
        if not remote_url:
            info.outer = self._outer_repo(info)
            info.unread = (unread or (info.outer is not None and info.outer.unread)
                           or (info.outer is None and winsupport.dirname(info.main_root) in self._unread_dirs))
        return info

    def _outer_repo(self, info: RepoInfo) -> Optional[RepoInfo]:
        """Nearest repository enclosing ``info``'s main root (searched from its
        parent directory up). The outer repo's own ``outer`` is filled in the
        same way, so a chain of remote-less repos ends at the first one with a
        remote or at the outermost one."""
        # On a mapped drive the real path is on the share itself, which the session never spelled out.
        self.allow_shares([info.root])
        parent = winsupport.dirname(info.main_root)
        if parent == info.main_root:
            return None
        outer = self._repo_for_path(parent)
        if outer is None or outer.common_dir == info.common_dir:
            return None
        return outer

    # ---- project registry ------------------------------------------------
    def _project_for_repo(self, info: RepoInfo) -> Optional[Project]:
        if not self.fs_root and info.remote_url is None and info.outer is None and not self._aliased(info):
            roots = [r for r in (info.main_root, info.root) if r]
            # A remote-less checkout under a temp dir (%TEMP%, /tmp, /var/folders) is
            # throwaway and never a project.
            if any(any(winsupport.is_subpath(r, temp.rstrip("/\\")) for temp in _temp_roots())
                   for r in roots):
                return None
        if info.outer is not None and not self._aliased(info):
            # remote-less repo nested in another repo: the outer repo's project
            # (ATTRIBUTION.md 2.2); user aliases on the inner path still win
            project = self._project_for_repo(info.outer)
            if project is not None:
                for p in (info.root, info.main_root):
                    if p:
                        project.paths.add(p)
                self._register_worktrees(info, project.id)
            return project
        remote = normalize_remote(info.remote_url) if info.remote_url else None
        if remote:
            pid, name, rem = remote, _remote_display_name(info.remote_url) or remote, remote
        else:
            pid, name, rem = info.main_root, _path_basename(info.main_root) or info.main_root, None
        project = self._get_project(pid, name, rem, [info.root, info.main_root])
        self._register_worktrees(info, project.id)
        return project

    def _aliased(self, info: RepoInfo) -> bool:
        """The user aliased this repo's own path (not merely a parent of it)."""
        own = (info.root, info.main_root)
        for key in self._alias_of:
            if (key.startswith("/") or bool(_WINDOWS_ABS_PATH.match(key))) and any(_same_path(p, key) or _is_subpath(p, key) for p in own):
                outer_paths = (info.outer.root, info.outer.main_root) if info.outer else ()
                if not any(_same_path(o, key) or _is_subpath(o, key) for o in outer_paths):
                    return True
        return False

    def _get_project(self, pid, name, remote, paths, missing=False) -> Project:
        canonical = self.canonical_id(pid, paths)
        if canonical not in self.projects and _is_win_path(canonical):
            # Windows names are case-insensitive: a deleted folder logged as
            # "Gone-Proj" and "gone-proj" is one project, whichever came first.
            canonical = self._same_windows_project(canonical) or canonical
        project = self.projects.get(canonical)
        if project is None:
            if canonical != pid:
                is_path = canonical.startswith("/") or bool(_WINDOWS_ABS_PATH.match(canonical))
                name = _path_basename(canonical) if is_path else (canonical.rstrip("/").split("/")[-1])
                remote = None if is_path else canonical
            project = Project(id=canonical, name=name, remote=remote, path_missing_hint=missing,
                              fs_root=self.fs_root)
            self.projects[canonical] = project
        for p in paths:
            if p:
                project.paths.add(p)
        return project

    def _same_windows_project(self, pid: str) -> Optional[str]:
        """The id of an existing Windows project that differs from ``pid`` only in case
        or in an equivalent spelling (``\\\\?\\``, SUBST), if there is one."""
        key = _win_key(pid)
        for other in self.projects:
            if _is_win_path(other) and _win_key(other) == key:
                return other
        return None

    def _disk_path(self, p: str) -> str:
        """Project identity spelling of a folder path: its on-disk casing on Windows
        (``c:\\users\\x`` and ``C:\\Users\\X`` are one folder). Other paths, and every
        path when a fake root is in use, are returned unchanged."""
        if self.fs_root or not _is_win_path(p):
            return p
        return winsupport.disk_spelling(p)

    def _register_worktrees(self, info: RepoInfo, pid: str) -> None:
        if info.common_dir in self._seen_common:
            return
        self._seen_common.add(info.common_dir)
        wt_root = winsupport.join(info.common_dir, "worktrees")
        try:
            names = os.listdir(self._fs(wt_root))
        except OSError:
            return
        added = []
        for name in names:
            admin = winsupport.join(wt_root, name)
            try:
                with open(self._fs(winsupport.join(admin, "gitdir")), "r", encoding="utf-8",
                          errors="replace") as handle:
                    target = wsl.beside(info.common_dir, handle.read().strip())
            except OSError:
                continue
            # git writes "C:/dir/.git" on Windows; accept either separator here.
            target = re.sub(r"[\\/]\.git$", "", target) if target else target
            if target and not (target.startswith("/") or _is_win_path(target)):
                target = winsupport.join(admin, target)  # worktree.useRelativePaths
            if target:
                target = _canon_win(target) if _is_win_path(target) else winsupport.normpath(target)
                self._worktrees[target] = pid
                self._worktrees[_private_alias(target)] = pid
                added.append(target)
                alt = _private_alias(target)
                if alt != target:
                    added.append(alt)
        if added and self._worktree_prefix_cache:
            for wt in added:
                to_del = [k for k in self._worktree_prefix_cache if k == wt or k.startswith(wt + "/")]
                for k in to_del:
                    del self._worktree_prefix_cache[k]

    def add_remote_hint(self, path: str, remote_url: str) -> None:
        """A log recorded that ``path`` was a checkout of ``remote_url``
        (Antigravity trajectory metadata, Codex session_meta.git). Used only
        when the path cannot be resolved from the filesystem (deleted
        worktrees and clones)."""
        path = self.clean(path)
        if path and remote_url and normalize_remote(remote_url):
            self._hints[path] = remote_url
            self._hints.setdefault(_private_alias(path), remote_url)
            self._hint_prefix_cache.clear()

    # ---- public API ------------------------------------------------------
    @staticmethod
    def clean(path: str) -> Optional[str]:
        try:
            return _CLEAN_CACHE[path]
        except KeyError:
            pass
        except TypeError:
            return None
        if not path or not isinstance(path, str):
            _CLEAN_CACHE[path] = None
            return None
        p = path.strip()
        if p.startswith("file://"):
            p = unquote(p[len("file://"):])
            if re.match(r"^/[A-Za-z]:", p):
                p = p[1:]
        if p.startswith("~"):
            p = winsupport.expanduser(p)
        is_abs = p.startswith("/") or bool(_WINDOWS_ABS_PATH.match(p))
        if not is_abs:
            _CLEAN_CACHE[path] = None
            return None
        p = p.rstrip(".,:;")
        if _is_win_path(p):
            # Windows tools write C:\Users\x, c:/users/x and //server/share alike;
            # one canonical spelling keeps the caches and comparisons consistent.
            res = _canon_win(p) if p else None
        elif (len(p) > 1 and not p.endswith("/") and "//" not in p
                and "/./" not in p and "/../" not in p and not p.endswith("/.") and not p.endswith("/..")):
            res = p
        else:
            res = winsupport.normpath(p) if p else None
        _CLEAN_CACHE[path] = res
        return res

    def _lookup_prefix_cached(self, path: str, table: Dict[str, str]):
        if not table:
            return None
        cache = self._worktree_prefix_cache if table is self._worktrees else self._hint_prefix_cache
        if path in cache:
            return cache[path]
        res = self._lookup_prefix(path, table)
        cache[path] = res
        return res

    def resolve(self, path: str, allow_missing_fallback: bool = False) -> Optional[Project]:
        """Path -> Project or None (not a project). ``allow_missing_fallback``
        marks ``path`` as a working directory: a deleted one becomes its own
        project (ATTRIBUTION.md section 9)."""
        if not path:
            return None
        fast_key = (path, allow_missing_fallback)
        if fast_key in self._fast_resolve_cache:
            return self._fast_resolve_cache[fast_key]

        p = self.clean(path)
        if not p or self._off_limits(p):
            self._fast_resolve_cache[fast_key] = None
            return None
        cache_key = p + ("\0m" if allow_missing_fallback else "")
        if cache_key in self._resolve_cache:
            pid = self._resolve_cache[cache_key]
            res = self.projects.get(pid) if pid else None
            self._fast_resolve_cache[fast_key] = res
            return res

        if self.repo_cache is not None:
            hit, cached = self.repo_cache.get(p, self.fs_root)
            if not hit:
                alt = _private_alias(p)
                if alt != p:
                    hit, cached = self.repo_cache.get(alt, self.fs_root)
            if hit:
                if cached is not None:
                    repo_key = (cached.get("root"), cached.get("main_root"), cached.get("remote"))
                    if repo_key in self._repo_dict_projects:
                        project = self._repo_dict_projects[repo_key]
                    else:
                        info = _load_repo(cached)
                        project = self._project_for_repo(info)
                        self._repo_dict_projects[repo_key] = project
                    self._resolve_cache[cache_key] = project.id if project else None
                    self._fast_resolve_cache[fast_key] = project
                    return project
                elif not allow_missing_fallback:
                    if not self.hints_enabled:
                        return None
                    if self._worktrees:
                        alt = _private_alias(p)
                        if self._lookup_prefix_cached(p, self._worktrees) or (alt != p and self._lookup_prefix_cached(alt, self._worktrees)):
                            project = self._resolve_uncached(p, allow_missing_fallback)
                            self._resolve_cache[cache_key] = project.id if project else None
                            self._fast_resolve_cache[fast_key] = project
                            return project
                    if self.hints_enabled and self._hints:
                        alt = _private_alias(p)
                        if self._lookup_prefix_cached(p, self._hints) or (alt != p and self._lookup_prefix_cached(alt, self._hints)):
                            project = self._resolve_uncached(p, allow_missing_fallback)
                            self._resolve_cache[cache_key] = project.id if project else None
                            self._fast_resolve_cache[fast_key] = project
                            return project
                    self._resolve_cache[cache_key] = None
                    self._fast_resolve_cache[fast_key] = None
                    return None

        project = self._resolve_uncached(p, allow_missing_fallback)
        self._resolve_cache[cache_key] = project.id if project else None
        self._fast_resolve_cache[fast_key] = project
        return project

    def _resolve_uncached(self, p: str, allow_missing_fallback: bool) -> Optional[Project]:
        alt = _private_alias(p)
        # 1. nearest .git above the path
        info = self._repo_for_path(p)
        if info is None and alt != p:
            info = self._repo_for_path(alt)
        if info is not None:
            proj = self._project_for_repo(info)
            if proj is not None:
                return proj
        # 2. registered worktrees (git worktree list), even if the directory is gone
        for candidate in (p, alt):
            found = self._lookup_prefix_cached(candidate, self._worktrees)
            if found:
                return self.projects.get(found[1])
        # 3. remote recorded in the logs for this checkout. Only folds a deleted
        #    checkout into a project that still exists on disk; a project known
        #    only from logs stays path-identified (CONTRACT.md: path_missing
        #    projects have a path id and no remote).
        if self.hints_enabled:
            for candidate in (p, alt):
                found = self._lookup_prefix_cached(candidate, self._hints)
                if found:
                    hint_path, hint = found
                    project = self.projects.get(self.canonical_id(normalize_remote(hint) or ""))
                    if project is not None and not project.path_missing:
                        project.paths.add(hint_path)
                        if self._hint_paths_added is not None:
                            self._hint_paths_added.append((project.id, hint_path))
                        return project
                    break
        # 4. deleted project directory (cwd only): the path itself is the identity
        if allow_missing_fallback and self._missing_ok(p) and not self._exists_cached(p):
            ident = self._disk_path(p)
            return self._get_project(ident, _path_basename(ident) or ident, None, [ident], missing=True)
        return None

    def _missing_ok(self, p: str) -> bool:
        # The home path itself and agent state dirs (~/.claude, ~/.codex, ~/.gemini)
        # never become a project; neither do temporary directories. On Windows this
        # also covers the dotted state dirs written under %APPDATA%. ``p`` is
        # compared case- and separator-insensitively there.
        home = wsl.home_of(p) or self.home
        if winsupport.same_path(p, home) or not _is_subpath(p, home):
            return False
        if any(winsupport.is_subpath(p, temp) for temp in _temp_roots()):
            return False
        rel = winsupport.relpath(p, home)
        first_comp = rel.replace("\\", "/").split("/")[0] if _is_win_path(p) or "\\" in rel else rel.split("/")[0]
        if first_comp.startswith("."):
            return False  # agent state dirs (~/.claude, ~/.codex, ~/.gemini ...)
        return True

    def folder_project(self, path: str) -> Optional[Project]:
        """Rule 4 (ATTRIBUTION.md 4.3): an existing working directory that no
        git repository contains is a project of its own, identified by its
        absolute path like a remote-less repo (and like the same folder once it
        is deleted), named after the folder. Callers try this only after
        ``resolve`` found nothing. Not for the home directory, temporary
        directories, tool/state directories (``~/.*``, ``~/Library``,
        ``~/AppData``, ``~/Documents/Codex``), paths outside home or missing
        directories."""
        p = self.clean(path)
        if not p or not self._folder_ok(p):
            return None
        key = p + "\0f"
        if key in self._resolve_cache:
            pid = self._resolve_cache[key]
            return self.projects.get(pid) if pid else None
        project = None
        if os.path.isdir(self._fs(p)) and self._repo_for_path(p) is None:
            ident = self._disk_path(p)
            project = self._get_project(ident, _path_basename(ident) or ident, None, [ident])
        self._resolve_cache[key] = project.id if project else None
        return project

    def _folder_ok(self, p: str) -> bool:
        if not self._missing_ok(p):
            return False
        try:
            tmp = os.path.realpath(tempfile.gettempdir())
        except Exception:
            tmp = ""
        if tmp and not self.fs_root and (winsupport.is_subpath(p, tmp) or winsupport.is_subpath(_private_alias(p), tmp)):
            return False
        rel = winsupport.relpath(p, wsl.home_of(p) or self.home).replace("\\", "/")
        comps = [c.lower() for c in rel.split("/") if c]
        if comps and comps[0] in _TOOL_HOME_DIRS:
            return False
        for prefix in _TOOL_HOME_PREFIXES:
            if tuple(comps[:len(prefix)]) == prefix:
                return False
        return True

    @staticmethod
    def _lookup_prefix(path: str, table: Dict[str, str]):
        """Longest whole-component prefix of ``path`` that is a key of ``table``."""
        if not table or path is None:
            return None
        if path in table:
            return path, table[path]
        if _is_win_path(path):
            # Windows paths are case-insensitive and mix ``\`` with ``/``: compare on
            # the folded spelling, but hand back the key as it was stored.
            folded = {}
            for key, value in table.items():
                fold = _fold_table_key(key)
                if fold is not None:
                    folded.setdefault(fold, (key, value))
            if folded:
                current = _win_key(path)
                idx = len(current)
                while True:
                    idx = current.rfind("\\", 0, idx)
                    if idx == -1:
                        break
                    hit = folded.get(current[:idx] + "\\")
                    if hit is not None:
                        return hit
                if "" in table:
                    return "", table[""]
            return None
        idx = len(path)
        while True:
            idx = path.rfind("/", 0, idx)
            if idx == -1:
                break
            cand = path[:idx]
            cand_slash = path[:idx + 1]
            if cand_slash in table:
                return cand_slash, table[cand_slash]
            if cand and cand in table:
                return cand, table[cand]
        if path.startswith("/") and "" in table:
            return "", table[""]
        return None

    def prewarm(self, paths) -> None:
        """Discover every repository reachable from ``paths`` from the
        filesystem alone, so that log-recorded remotes (step 3) can be matched
        independently of the order sessions are processed in."""
        self.hints_enabled = False
        seen = set()
        try:
            for path in paths:
                if path not in seen:
                    seen.add(path)
                    self.resolve(path)
        finally:
            self.hints_enabled = True
            # Only invalidate entries that resolved to None, because they might
            # now resolve using hints (hints were disabled during prewarm).
            # Entries that already resolved to a project will never change.
            self._resolve_cache = {k: v for k, v in self._resolve_cache.items() if v is not None}
            self._fast_resolve_cache = {k: v for k, v in self._fast_resolve_cache.items() if v is not None}
            self._hint_prefix_cache.clear()

    def infer_deleted_worktrees(self, sessions: Iterable) -> None:
        """Folds deleted temporary worktrees (Pi / Claude) back into their main repository.
        Uses relative file paths touched by tool calls (Signal A) and cross-session
        references in parent sessions' tool calls (Signal B)."""
        session_list = list(sessions)

        # 1 & 2: Pre-resolve session cwds and collect known remote projects
        session_pid: Dict[int, str] = {}
        clean_cwds: Dict[int, str] = {}
        sessions_by_id = {}
        for s in session_list:
            if hasattr(s, "id"):
                sessions_by_id[s.id] = s
            cwd = getattr(s, "cwd", None)
            if cwd:
                clean_cwd = self.clean(cwd)
                if clean_cwd:
                    clean_cwds[id(s)] = clean_cwd
                    proj = self.resolve(clean_cwd, allow_missing_fallback=False)
                    if proj is not None and not proj.path_missing and not (proj.remote and proj.remote.endswith(".bundle")):
                        session_pid[id(s)] = proj.id

        session_sigs: Dict[str, str] = {}

        def get_sig(s_id: str) -> Optional[str]:
            if s_id not in session_sigs:
                s = sessions_by_id.get(s_id)
                if s is not None:
                    session_sigs[s_id] = _session_worktree_sig(s)
            return session_sigs.get(s_id)

        class LazySessionSigs(dict):
            def __getitem__(self, s_id):
                sig = get_sig(s_id)
                if sig is None:
                    raise KeyError(s_id)
                return sig
            def get(self, s_id, default=None):
                sig = get_sig(s_id)
                return sig if sig is not None else default
            def __contains__(self, s_id):
                return s_id in sessions_by_id

        lazy_sigs = LazySessionSigs()

        known_projects: Dict[str, List[str]] = {}
        for proj in self.projects.values():
            if proj.remote and not proj.path_missing and not proj.remote.endswith(".bundle"):
                roots = [r for r in proj.local_paths if self._exists_cached(r)]
                if roots:
                    known_projects[proj.id] = roots

        if not known_projects:
            return

        # Lazy tool paths and parent sessions
        s_tool_paths: Dict[int, List[str]] = {}

        def get_session_tool_paths(s) -> List[str]:
            sid = id(s)
            if sid not in s_tool_paths:
                paths = []
                for tp in self._iter_tool_paths(s):
                    clean_tp = self.clean(tp)
                    if clean_tp:
                        paths.append(winsupport.normpath(clean_tp))
                s_tool_paths[sid] = paths
            return s_tool_paths[sid]

        parent_sessions_info: Optional[List[Tuple[object, str, List[str]]]] = None

        def get_parent_sessions_info() -> List[Tuple[object, str, List[str]]]:
            nonlocal parent_sessions_info
            if parent_sessions_info is None:
                parent_sessions_info = []
                for parent_s in session_list:
                    parent_pid = session_pid.get(id(parent_s))
                    if parent_pid and parent_pid in known_projects:
                        tps = get_session_tool_paths(parent_s)
                        if tps:
                            parent_sessions_info.append((parent_s, parent_pid, tps))
            return parent_sessions_info

        # Fold local .bundle clone workspaces into their matching remote repo
        for bproj in list(self.projects.values()):
            if (bproj.remote and
                    isinstance(bproj.remote, str) and
                    (bproj.remote.startswith("/") or bool(_WINDOWS_ABS_PATH.match(bproj.remote))) and
                    bproj.remote.endswith(".bundle") and
                    self._alias_key(bproj.id) not in self._alias_of and
                    bproj.id not in self._alias_of):

                cached_bundle = None
                if self.worktree_cache is not None:
                    cached_bundle = self.worktree_cache.get_bundle(bproj.id, lazy_sigs, known_projects)

                if cached_bundle is not None:
                    best_pid, bpaths = cached_bundle
                    alias_key = self._alias_key(bproj.id)
                    self._alias_of[alias_key] = best_pid
                    self._alias_of[bproj.id] = best_pid
                    target_proj = self.projects.get(best_pid)
                    if target_proj is not None:
                        for p in (set(bproj.paths) | set(bpaths)):
                            target_proj.add_path(p)
                            self._worktrees[p] = best_pid
                            alt_p = _private_alias(p)
                            if alt_p != p:
                                self._worktrees[alt_p] = best_pid
                    if bproj.id in self.projects:
                        del self.projects[bproj.id]
                    self._worktree_prefix_cache.clear()
                    self._resolve_cache.clear()
                    self._fast_resolve_cache.clear()
                    self._repo_dict_projects.clear()
                    continue

                distinct_rels = set()
                bproj_relevant_sigs: Dict[str, str] = {}
                # 1. From sessions under bproj paths
                for s in session_list:
                    s_cwd = clean_cwds.get(id(s))
                    s_cwds = [s_cwd] if s_cwd else []
                    tps = get_session_tool_paths(s)
                    falls_under = False
                    for r in bproj.local_paths:
                        if any(c and _rel_under(c, r) is not None for c in s_cwds):
                            falls_under = True
                            break
                        for clean_tp in tps:
                            if _rel_under(clean_tp, r) is not None:
                                falls_under = True
                                break
                    if falls_under:
                        if hasattr(s, "id"):
                            bproj_relevant_sigs[s.id] = lazy_sigs[s.id]
                        for clean_tp in tps:
                            for r in bproj.local_paths:
                                rel = _rel_under(clean_tp, r)
                                if rel:
                                    first_comp = re.split(r"[\\/]", rel, maxsplit=1)[0]
                                    if re.search(r"[\\/]", rel) and first_comp not in (".git", "node_modules"):
                                        distinct_rels.add(rel)

                # 2. From on-disk files in bproj roots
                for r in bproj.local_paths:
                    fs_r = self._fs(r)
                    if self._exists_cached(r) and os.path.isdir(fs_r):
                        try:
                            entries = os.listdir(fs_r)
                        except OSError:
                            entries = []
                        if "package.json" in entries:
                            distinct_rels.add("package.json")
                        for entry in entries:
                            if entry in (".git", "node_modules", "dist", "build", ".next", ".turbo"):
                                continue
                            sub_path = os.path.join(fs_r, entry)
                            if os.path.isdir(sub_path):
                                try:
                                    sub_entries = os.listdir(sub_path)
                                except OSError:
                                    sub_entries = []
                                for f in sub_entries[:15]:
                                    if not f.startswith("."):
                                        distinct_rels.add(os.path.join(entry, f))

                # Match against known_projects
                matches: Dict[str, int] = {}
                for pid, roots in known_projects.items():
                    count = 0
                    for rel in distinct_rels:
                        if any(self._exists_cached(_join_rel(root, rel)) for root in roots):
                            count += 1
                    if count > 0:
                        matches[pid] = count

                if matches:
                    max_count = max(matches.values())
                    top_pids = sorted([pid for pid, cnt in matches.items() if cnt == max_count])
                    best_pid = top_pids[0]

                    alias_key = self._alias_key(bproj.id)
                    self._alias_of[alias_key] = best_pid
                    self._alias_of[bproj.id] = best_pid

                    target_proj = self.projects.get(best_pid)
                    if target_proj is not None:
                        for p in bproj.paths:
                            target_proj.add_path(p)
                            self._worktrees[p] = best_pid
                            alt_p = _private_alias(p)
                            if alt_p != p:
                                self._worktrees[alt_p] = best_pid

                    if bproj.id in self.projects:
                        del self.projects[bproj.id]

                    if self.worktree_cache is not None:
                        self.worktree_cache.put_bundle(bproj.id, best_pid, bproj.paths, bproj_relevant_sigs, self._unread)

                    self._worktree_prefix_cache.clear()
                    self._resolve_cache.clear()
                    self._fast_resolve_cache.clear()
                    self._repo_dict_projects.clear()

        # 3. Find candidate deleted cwd directories
        candidate_cwds = set()
        sessions_by_norm_cwd = defaultdict(list)
        for s in session_list:
            clean = clean_cwds.get(id(s))
            if clean:
                norm = winsupport.normpath(clean)
                candidate_cwds.add(norm)
                sessions_by_norm_cwd[norm].append(s)

        candidates = [
            d for d in candidate_cwds
            if not self._exists_cached(d)
            and self.resolve(d, allow_missing_fallback=False) is None
            and self._missing_ok(d)
        ]
        candidates.sort(key=len)

        for d in candidates:
            if self.resolve(d, allow_missing_fallback=False) is not None:
                continue

            if self.worktree_cache is not None:
                cached_pid = self.worktree_cache.get_worktree(d, lazy_sigs, known_projects, self._exists_cached)
                if cached_pid is not None:
                    if cached_pid == "":
                        continue
                    if cached_pid in self.projects:
                        self._worktrees[d] = cached_pid
                        alt_d = _private_alias(d)
                        if alt_d != d:
                            self._worktrees[alt_d] = cached_pid
                        self.projects[cached_pid].add_path(d)
                        self._worktree_prefix_cache.clear()
                        self._resolve_cache.clear()
                        self._fast_resolve_cache.clear()
                        self._repo_dict_projects.clear()
                        known_projects[cached_pid].append(d)
                        continue

            # Gather sessions whose normalized cwd == d or inside d + "/"
            d_sessions = []
            for norm_cwd, slist in sessions_by_norm_cwd.items():
                if _rel_under(norm_cwd, d) is not None:
                    d_sessions.extend(slist)

            d_relevant_sigs: Dict[str, str] = {}
            for s in d_sessions:
                if hasattr(s, "id"):
                    d_relevant_sigs[s.id] = lazy_sigs[s.id]

            # Signal A: relative file paths matching against existing repos
            distinct_rels = set()
            for s in d_sessions:
                for norm_tp in get_session_tool_paths(s):
                    rel = _rel_under(norm_tp, d)
                    if rel:
                        first_comp = re.split(r"[\\/]", rel, maxsplit=1)[0]
                        if re.search(r"[\\/]", rel) and first_comp not in (".git", "node_modules"):
                            distinct_rels.add(rel)

            matches: Dict[str, int] = {}
            for pid, roots in known_projects.items():
                count = 0
                for rel in distinct_rels:
                    if any(self._exists_cached(_join_rel(root, rel)) for root in roots):
                        count += 1
                # One shared name such as src/index.ts does not make a deleted project
                # a worktree of this one.
                if count > 0 and count * 2 >= len(distinct_rels):
                    matches[pid] = count

            best_pid = None
            if matches:
                max_count = max(matches.values())
                top_pids = sorted([pid for pid, cnt in matches.items() if cnt == max_count])
                d_parent = winsupport.dirname(d)
                best_pid = max(
                    top_pids,
                    key=lambda pid: 1 if any(winsupport.dirname(r) == d_parent for r in known_projects[pid]) else 0,
                )

            # Signal B: parent session / tool_paths cross-reference
            if best_pid is None:
                parent_refs: Counter = Counter()
                matching_parents: List[Tuple[object, str]] = []
                for parent_s, parent_pid, tps in get_parent_sessions_info():
                    matched = False
                    for norm_tp in tps:
                        if _rel_under(norm_tp, d) is not None:
                            parent_refs[parent_pid] += 1
                            matched = True
                    if matched:
                        matching_parents.append((parent_s, parent_pid))
                if parent_refs:
                    max_refs = max(parent_refs.values())
                    top_parent_pids = sorted([pid for pid, cnt in parent_refs.items() if cnt == max_refs])
                    d_parent = winsupport.dirname(d)
                    best_pid = max(
                        top_parent_pids,
                        key=lambda pid: 1 if any(winsupport.dirname(r) == d_parent for r in known_projects[pid]) else 0,
                    )
                    for parent_s, p_pid in matching_parents:
                        if p_pid == best_pid and hasattr(parent_s, "id"):
                            d_relevant_sigs[parent_s.id] = lazy_sigs[parent_s.id]

            if best_pid is not None and best_pid in self.projects:
                self._worktrees[d] = best_pid
                alt_d = _private_alias(d)
                if alt_d != d:
                    self._worktrees[alt_d] = best_pid
                self.projects[best_pid].add_path(d)
                if self.worktree_cache is not None:
                    self.worktree_cache.put_worktree(d, best_pid, d_relevant_sigs, self._unread)
                self._worktree_prefix_cache.clear()
                self._resolve_cache.clear()
                self._fast_resolve_cache.clear()
                self._repo_dict_projects.clear()
                known_projects[best_pid].append(d)
            elif self.worktree_cache is not None:
                self.worktree_cache.put_worktree(d, None, d_relevant_sigs, self._unread)
        self._repo_dict_projects.clear()

    @staticmethod
    def _iter_tool_paths(session) -> Iterable[str]:
        for call in getattr(session, "tool_paths", ()):
            if isinstance(call, (list, tuple, set)):
                for p in call:
                    if isinstance(p, str):
                        yield p
            elif isinstance(call, str):
                yield call

    def project(self, pid: str) -> Optional[Project]:
        return self.projects.get(pid)

    def ensure_project(self, pid: str) -> Project:
        """Project named directly by id (config overrides / aliases)."""
        pid = self.canonical_id(pid)
        if pid in self.projects:
            return self.projects[pid]
        is_path = pid.startswith("/") or bool(_WINDOWS_ABS_PATH.match(pid))
        name = _path_basename(pid) if is_path else pid.rstrip("/").split("/")[-1]
        return self._get_project(pid, name or pid, None if is_path else pid,
                                 [pid] if is_path else [])


# ---- scratchpad paths ------------------------------------------------------
_SCRATCH_RE = re.compile(r"^(?:/private)?/tmp/claude-\d+/(-[^/]+)(?:/|$)")
_CLAUDE_PROJECT_DIR_RE = re.compile(r"/\.claude/projects/(-[^/]+)(?:/|$)")


def _encode_component(name: str) -> str:
    return re.sub(r"[^A-Za-z0-9]", "-", name)


# Claude Code scratchpads: /tmp/claude-<uid>/<encoded cwd>/... on POSIX,
# %TEMP%\claude\<encoded cwd>\... on Windows (the separator is either). The captured
# name is only used when it looks like an encoded drive path, see encoded_part.
_SCRATCH_WIN_RE = re.compile(r"[\\/]claude(?:-\d+)?[\\/]([^\\/]+)(?:[\\/]|$)")
_CLAUDE_PROJECT_DIR_WIN_RE = re.compile(r"[\\/]\.claude[\\/]projects[\\/]([^\\/]+)(?:[\\/]|$)")
_WIN_ENCODED_RE = re.compile(r"^([A-Za-z])--(.*)$")


class ScratchpadDecoder:
    """Claude Code scratchpads live in ``/tmp/claude-<uid>/<encoded cwd>/<session>/scratchpad``;
    the encoded cwd replaces every non-alphanumeric character with ``-``.
    Decoding is ambiguous (``tcf-canada`` vs ``tcf/canada``), so it walks the
    real filesystem to find the directory whose encoding matches.

    On Windows the same encoding turns ``C:\\Users\\alice\\proj`` into
    ``C--Users-alice-proj``, so decoding starts at the drive root."""

    def __init__(self, fs_root: Optional[str] = None):
        self.fs_root = (fs_root or "").rstrip("/")
        self._cache: Dict[str, Optional[str]] = {}

    @staticmethod
    def encoded_part(path: str) -> Optional[str]:
        if not path:
            return None
        m = _SCRATCH_RE.match(path)
        if m:
            return m.group(1)
        m = _CLAUDE_PROJECT_DIR_RE.search(path)
        if m:
            return m.group(1)
        # Windows: %TEMP%\claude-<uid>\C--Users-... ; the encoded name starts "C--".
        m = _SCRATCH_WIN_RE.search(path)
        if m and _WIN_ENCODED_RE.match(m.group(1)):
            return m.group(1)
        m = _CLAUDE_PROJECT_DIR_WIN_RE.search(path)
        if m and _WIN_ENCODED_RE.match(m.group(1)):
            return m.group(1)
        return None

    def _fs(self, path: str) -> str:
        """Real filesystem spelling of ``path`` (``fs_root`` stands in for the root)."""
        if not self.fs_root:
            return path
        if winsupport.is_windows_path(path):
            return self.fs_root + "/" + path.replace("\\", "/").replace(":", "")
        return self.fs_root + path

    def decode(self, encoded: str) -> Optional[str]:
        if encoded in self._cache:
            return self._cache[encoded]
        result = None
        win = _WIN_ENCODED_RE.match(encoded or "")
        if win:
            # "C--Users-alice-proj" -> walk from C:\ with "Users-alice-proj".
            result = self._walk_windows(win.group(1), win.group(2), 0)
        elif encoded.startswith("-"):
            result = self._walk("/", encoded[1:], 0)
        self._cache[encoded] = result
        return result

    def _walk_windows(self, drive: str, rest: str, depth: int) -> Optional[str]:
        base = drive.upper() + ":\\"
        return self._walk_windows_from(base, rest, depth)

    def _walk_windows_from(self, base: str, rest: str, depth: int) -> Optional[str]:
        """The one folder under ``base`` whose encoding is ``rest``, or ``None``.

        Several siblings can encode alike (``dup a`` and ``dup-a`` both become
        ``dup-a``); the scratchpad name then cannot say which one was meant, so
        that case is ambiguous and returns ``None`` rather than a guess.
        """
        found = self._windows_matches(base, rest, depth, limit=2)
        return found[0] if len(found) == 1 else None

    def _windows_matches(self, base: str, rest: str, depth: int, limit: int) -> List[str]:
        """Every folder that matches, up to ``limit`` of them."""
        if depth > 32:
            return []
        try:
            entries = os.listdir(self._fs(base))
        except OSError:
            return []
        out: List[str] = []
        for name in entries:
            enc = _encode_component(name)
            if not enc:
                continue
            full = winsupport.join(base, name)
            if rest == enc:
                if os.path.isdir(self._fs(full)):
                    out.append(full)
            elif rest.startswith(enc + "-") and os.path.isdir(self._fs(full)):
                out.extend(self._windows_matches(full, rest[len(enc) + 1:], depth + 1, limit - len(out)))
            if len(out) >= limit:
                break
        return out[:limit]

    def _walk(self, base: str, rest: str, depth: int) -> Optional[str]:
        if depth > 32:
            return None
        try:
            entries = os.listdir(self.fs_root + base)
        except OSError:
            return None
        # longer names first so ``tcf-canada`` wins over ``tcf``
        for name in sorted(entries, key=len, reverse=True):
            enc = _encode_component(name)
            if not enc:
                continue
            # The decoded path is POSIX whatever the host: join with "/" so a
            # Windows run cannot turn "/Users/alice" into "/Users\alice".
            full = posixpath.join(base, name)
            if rest == enc:
                if os.path.isdir(self.fs_root + full):
                    return full
            elif rest.startswith(enc + "-") and os.path.isdir(self.fs_root + full):
                found = self._walk(full, rest[len(enc) + 1:], depth + 1)
                if found:
                    return found
        return None

    def project_path(self, path: str) -> Optional[str]:
        enc = self.encoded_part(path)
        return self.decode(enc) if enc else None
