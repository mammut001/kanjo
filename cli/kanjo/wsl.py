"""Logs of coding agents that run inside WSL, read from Windows.

Off unless ``wsl.enabled`` is set (``kanjo config set wsl.enabled true``, or the switch
in the Windows app). Nothing here ever writes to a distribution or starts one:

* WSL 1 keeps its files in a ``rootfs`` folder on the Windows disk. They can be read
  whether the distribution runs or not.
* WSL 2 keeps them in a disk image. They are reachable through ``\\\\wsl.localhost``
  only, and opening that share starts a stopped distribution. So the share is touched
  only while ``wsl.exe`` lists the distribution as running. While it is stopped, its
  sessions come from the ledger and its projects from the repository cache.

The logs hold Linux paths. ``reader`` rewrites them when a log is parsed:

* ``/mnt/c/code/app`` becomes ``C:\\code\\app``, the folder it is, so work done from both
  sides lands in one project.
* ``/home/me/app`` becomes ``/wsl.localhost/<distribution>/home/me/app``. Windows cannot
  open that spelling, which is the point: code that forgets to go through ``disk_path``
  finds nothing, rather than starting a distribution. It keeps two distributions apart,
  and it stays case-sensitive like the file system it names.
"""

from __future__ import annotations

import atexit
import os
import re
import shutil
import subprocess
import tempfile
import time
from dataclasses import dataclass, replace
from typing import Callable, Dict, List, Optional, Tuple

from . import winsupport

PREFIX = "/wsl.localhost/"
SHARE = "\\\\wsl.localhost\\"

# Where the command line agents keep their logs on Linux, below the home folder. An
# inner tuple is a list of alternatives: the first one that exists is used. Left out:
# desktop apps, which run on Windows; Antigravity, whose account comes from the logins
# recorded on this PC; MiniMax, whose sessions OpenCode lists as well.
FOLDERS: Dict[str, tuple] = {
    "claude": (".claude/projects",),
    "codex": (".codex/sessions", ".codex/archived_sessions"),
    "grok": (".grok/sessions",),
    "qwen": (".qwen",),
    "commandcode": (".commandcode/projects",),
    "opencode": (".local/share/opencode",),
    "copilot": (".copilot",),
    "pi": (".pi/agent/sessions",),
    "omp": (".omp/agent/sessions",),
    "prime_agent": (".prime/agent/sessions",),
    "qodercli": (".qoder/projects",),
    "qodercli_cn": (".qoder-cn/projects",),
    "codebuddy": (".codebuddy/projects",),
    "kimicode": (".kimi-code", ".kimi"),
    "musecode": (".local/share/muse",),
    "mimocode": ((".local/share/mimocode", ".local/share/mimocode/data"),),
    "hermes": (".hermes",),
    "openclaw": (".openclaw",),
    "devin": ((".local/share/devin/cli", ".config/devin"),),
    "zcode": ((".zcode/cli/db", ".zcode"),),
}

# Distributions that only carry a container engine.
_ENGINES = re.compile(r"^(?:docker-desktop|rancher-desktop|podman-)", re.IGNORECASE)
_HOME = re.compile(r"^/wsl\.localhost/[^/]+/(?:home/[^/]+|root)(?=/|$)")
_KEEP_SECONDS = 30.0  # how long the terminal app may trust one look at the distributions

OFF, AWAY, HERE = "off", "away", "here"


@dataclass(frozen=True)
class Distro:
    name: str
    # The Windows folder that is "/" inside, and whether it may be opened now.
    base: str
    readable: bool
    home: str = ""            # the default user's home folder, a Linux path
    mounts: str = "/mnt/"     # where the Windows drives are


_on = False
_seen: Optional[Tuple[float, List[Distro]]] = None
_copies: Dict[str, Tuple[tuple, str]] = {}


# ---- which distributions there are ------------------------------------------------------
def use(enabled: bool) -> None:
    """Called with ``wsl.enabled`` whenever the configuration is loaded."""
    global _on
    _on = bool(enabled)


def enabled() -> bool:
    return _on and winsupport.is_windows() and not os.environ.get("KANJO_DATA_DIR")


def _registered() -> List[Tuple[str, str, int]]:
    """(name, folder, default user id) of every installed distribution, from the registry."""
    try:
        import winreg
    except ImportError:
        return []
    found = []
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Lxss") as root:
            for index in range(winreg.QueryInfoKey(root)[0]):
                try:
                    with winreg.OpenKey(root, winreg.EnumKey(root, index)) as key:
                        name = winreg.QueryValueEx(key, "DistributionName")[0]
                        folder = winreg.QueryValueEx(key, "BasePath")[0]
                        try:
                            uid = int(winreg.QueryValueEx(key, "DefaultUid")[0])
                        except (OSError, TypeError, ValueError):
                            uid = 0
                except OSError:
                    continue
                if isinstance(name, str) and isinstance(folder, str) and name and folder and not _ENGINES.match(name):
                    if folder.startswith("\\\\?\\"):
                        folder = folder[4:]
                    found.append((name, folder, uid))
    except OSError:
        return []
    return found


def installed() -> List[str]:
    """Names of the installed distributions. Starts nothing and asks no program."""
    if not winsupport.is_windows() or os.environ.get("KANJO_DATA_DIR"):
        return []
    return sorted(name for name, _, _ in _registered())


def _running() -> set:
    """Lower-case names of the distributions that run now. ``--list`` starts none."""
    system = os.environ.get("SystemRoot") or r"C:\Windows"
    try:
        out = subprocess.run([os.path.join(system, "System32", "wsl.exe"), "--list", "--running", "--quiet"],
                             stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                             timeout=10, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout
    except (OSError, subprocess.SubprocessError):
        return set()
    # UTF-16 without a byte order mark, unless the user has set WSL_UTF8. When nothing
    # runs, a translated sentence is printed instead; it is no distribution's name.
    text = out.decode("utf-16-le" if b"\0" in out else "utf-8", "replace")
    return {line.strip("\ufeff\0 \t\r").lower() for line in text.split("\n")} - {""}


def _read(path: str) -> str:
    try:
        with open(path, "r", encoding="utf-8", errors="replace") as handle:
            return handle.read()
    except OSError:
        return ""


def _look_inside(distro: Distro, uid: int) -> Distro:
    """Fill in the default user's home folder and the place of the Windows drives."""
    section, options = "", {}
    for line in _read(winsupport.join(distro.base, "etc", "wsl.conf")).splitlines():
        line = line.split("#", 1)[0].strip()
        if line.startswith("[") and line.endswith("]"):
            section = line[1:-1].strip().lower()
        elif "=" in line:
            key, value = line.split("=", 1)
            options[section, key.strip().lower()] = value.strip().strip('"')
    mounts = options.get(("automount", "root")) or "/mnt"
    wanted = options.get(("user", "default"))
    home = ""
    for line in _read(winsupport.join(distro.base, "etc", "passwd")).splitlines():
        parts = line.split(":")
        if len(parts) >= 6 and (parts[0] == wanted if wanted else parts[2] == str(uid)):
            home = parts[5]
            break
    if not home.startswith("/") or home == "/":
        home = "/home/" + wanted if wanted else "/root" if uid == 0 else ""
    return replace(distro, home=home.rstrip("/"), mounts=mounts.rstrip("/") + "/")


def _find() -> List[Distro]:
    found, running = [], None
    for name, folder, uid in _registered():
        base = winsupport.join(folder, "rootfs")
        if os.path.isdir(base):  # WSL 1
            found.append(_look_inside(Distro(name, base, True), uid))
            continue
        if running is None:
            running = _running()
        distro = Distro(name, SHARE + name, name.lower() in running)
        found.append(_look_inside(distro, uid) if distro.readable else distro)
    return found


def distros() -> List[Distro]:
    global _seen
    if not enabled():
        return []
    now = time.monotonic()
    if _seen is None or now - _seen[0] > _KEEP_SECONDS:
        _seen = (now, _find())
    return _seen[1]


def roots(agent: str) -> List[str]:
    """Existing log folders of ``agent`` in every distribution that can be read now."""
    out = []
    for distro in distros():
        if not distro.readable or not distro.home:
            continue
        for entry in FOLDERS.get(agent, ()):
            for relative in (entry,) if isinstance(entry, str) else entry:
                path = winsupport.join(distro.base, *(distro.home + "/" + relative).strip("/").split("/"))
                if os.path.isdir(path):
                    out.append(path)
                    break
    return out


# ---- log files --------------------------------------------------------------------------
def _is_below(path: str, base: str) -> bool:
    path, base = path.replace("/", "\\").lower(), base.replace("/", "\\").lower()
    return path == base or path.startswith(base.rstrip("\\") + "\\")


def owner(path: str) -> Optional[Distro]:
    """The distribution whose files the log ``path`` belongs to."""
    if not path or not enabled():
        return None
    return next((d for d in distros() if _is_below(path, d.base)), None)


def log_state(path: str) -> Optional[str]:
    """``None`` for a log on Windows itself. For one inside a distribution: ``HERE`` when it
    can be opened, ``AWAY`` when that would start the distribution (or it is gone), ``OFF``
    when the user does not want these logs read."""
    if not isinstance(path, str):
        return None
    if _is_below(path, SHARE):
        if not enabled():
            return OFF
        distro = owner(path)
        return HERE if distro is not None and distro.readable else AWAY
    if "\\rootfs\\" in path.replace("/", "\\") and winsupport.is_windows():
        if enabled():
            return HERE if owner(path) is not None else None
        if any(_is_below(path, winsupport.join(folder, "rootfs")) for _, folder, _ in _registered()):
            return OFF
    return None


def local_copy(path: str) -> str:
    """A copy of the SQLite database ``path`` when it is inside a distribution.

    SQLite must not open it in place. The Linux program that writes it and a reader on
    Windows do not see each other's locks, and a reader that believes it is alone rebuilds
    the shared index of the write-ahead log, under the writer's feet. One copy serves every
    session of the database until the database changes.
    """
    if owner(path) is None:
        return path
    signature = []
    for name in (path, path + "-wal"):
        try:
            st = os.stat(name)
            signature.append((st.st_size, st.st_mtime_ns))
        except OSError:
            signature.append(None)
    known = _copies.get(path)
    if known is not None and known[0] == tuple(signature) and os.path.isfile(known[1]):
        return known[1]
    if known is not None:
        shutil.rmtree(os.path.dirname(known[1]), ignore_errors=True)
    elif not _copies:
        atexit.register(_drop_copies)
    folder = tempfile.mkdtemp(prefix="kanjo-wsl-")
    copy = os.path.join(folder, os.path.basename(path))
    _copies[path] = (tuple(signature), copy)
    shutil.copyfile(path, copy)
    if signature[1] is not None:
        shutil.copyfile(path + "-wal", copy + "-wal")
    return copy


def _drop_copies() -> None:
    for _, copy in _copies.values():
        shutil.rmtree(os.path.dirname(copy), ignore_errors=True)
    _copies.clear()


# ---- paths in the logs ------------------------------------------------------------------
def rewrite(path: Optional[str], distro: Distro) -> Optional[str]:
    """A Linux path from one of ``distro``'s files, as this module writes it. ``None`` for
    ``\\\\server\\share``: no Linux program opens that. It is a piece of a command, such as a
    regular expression, and asking Windows for hundreds of servers that do not exist takes
    minutes."""
    if path and path.startswith(("\\\\", "//")):  # Windows takes both for a server
        return None
    if not path or not path.startswith("/") or path.startswith(PREFIX):
        return path
    drive = re.match(re.escape(distro.mounts) + r"([A-Za-z])(?=/|$)", path)
    if drive:
        return drive.group(1).upper() + ":" + (path[drive.end():].replace("/", "\\") or "\\")
    return PREFIX + distro.name + path


def beside(root: str, path: str) -> str:
    """``path`` read from a file of the repository at ``root``: a worktree's ``gitdir:``
    line, for example. Git inside WSL writes Linux paths there, also for a repository on a
    Windows drive."""
    if not path.startswith("/") or path.startswith(PREFIX) or not enabled():
        return path
    for distro in distros():
        if root.startswith(PREFIX + distro.name + "/"):
            return rewrite(path, distro)
    if winsupport.is_windows_path(root):
        for distro in distros():
            changed = rewrite(path, distro)
            if winsupport.is_windows_path(changed):
                return changed
    return path


def reader(parse: Callable) -> Callable:
    """``parse`` for logs that may come from a distribution."""
    if not distros():
        return parse

    def read(path, parent=None):
        distro = owner(path)
        if distro is None:
            return parse(path, parent)
        token = winsupport.HOME.set(distro.home or None)
        try:
            session = parse(path, parent)
        finally:
            winsupport.HOME.reset(token)
        known: Dict[Optional[str], Optional[str]] = {}

        def new(value):
            if value not in known:
                known[value] = rewrite(value, distro)
            return known[value]

        session.cwd = new(session.cwd)
        for message in session.messages:
            message.cwd = new(message.cwd)
        calls = [[new(p) for p in call if new(p)] for call in session.tool_paths]
        session.tool_paths = [call for call in calls if call]
        counts: Dict[str, int] = {}
        for cwd, count in session.cwd_counts.items():
            if new(cwd):
                counts[new(cwd)] = counts.get(new(cwd), 0) + count
        session.cwd_counts = counts
        session.remote_hints = {new(p): url for p, url in session.remote_hints.items() if new(p)}
        return session

    return read


def _distro_of(path: str) -> Optional[Distro]:
    name = path[len(PREFIX):].split("/", 1)[0]
    return next((d for d in distros() if d.name == name), None)


def disk_path(path: str) -> str:
    """What to open for ``path``. A path that cannot be opened now comes back unchanged,
    and no such file exists on Windows."""
    if not path.startswith(PREFIX):
        return path
    distro = _distro_of(path)
    if distro is None or not distro.readable:
        return path
    rest = [part for part in re.split(r"[\\/]+", path[len(PREFIX) + len(distro.name):]) if part]
    return winsupport.join(distro.base, *rest)


def away(path: str) -> bool:
    """``path`` is inside a distribution that cannot be read now, so nothing on disk can
    confirm or contradict what is known about it."""
    if not path.startswith(PREFIX):
        return False
    distro = _distro_of(path)
    return distro is None or not distro.readable


def exists(path: str) -> bool:
    """``os.path.exists``, giving a folder that cannot be looked at the benefit of the doubt."""
    return away(path) or os.path.exists(disk_path(path))


def home_of(path: str) -> Optional[str]:
    """The Linux home folder ``path`` is in."""
    match = _HOME.match(path)
    return match.group(0) if match else None
