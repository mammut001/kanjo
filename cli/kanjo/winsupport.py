"""Windows platform support for Kanjo.

Provides PowerShell execution, Windows Credential Manager integration (advapi32),
the Recycle Bin (shell32), the per-user directory conventions (``%APPDATA%``,
``%LOCALAPPDATA%``, ``%USERPROFILE%``) and the list of agents that have no
Windows build. All credential, powershell and shell routines safely no-op or
return None/False on non-Windows, so callers never need to branch themselves.
The exception is the byte-exact credential helpers, which raise: their callers
must never mistake "could not look" for "nothing there".
"""

from __future__ import annotations

import contextvars
import ctypes
from ctypes import wintypes
from dataclasses import dataclass, field
import fnmatch
import glob
import ntpath
import os
import posixpath
import re
import shutil
import stat
import subprocess
import sys
from typing import Callable, List, Optional


# Credential Manager constants (wincred.h)
CRED_TYPE_GENERIC = 1
CRED_PERSIST_LOCAL_MACHINE = 2

# Global injection hooks for testing on non-Windows platforms
_powershell_runner: Optional[Callable[[str, int], str]] = None
_cred_backend = None


class FILETIME(ctypes.Structure):
    _fields_ = [
        ("dwLowDateTime", wintypes.DWORD),
        ("dwHighDateTime", wintypes.DWORD),
    ]


class CREDENTIALW(ctypes.Structure):
    _fields_ = [
        ("Flags", wintypes.DWORD),
        ("Type", wintypes.DWORD),
        ("TargetName", wintypes.LPWSTR),
        ("Comment", wintypes.LPWSTR),
        ("LastWritten", FILETIME),
        ("CredentialBlobSize", wintypes.DWORD),
        ("CredentialBlob", ctypes.c_void_p),
        ("Persist", wintypes.DWORD),
        ("AttributeCount", wintypes.DWORD),
        ("Attributes", ctypes.c_void_p),
        ("TargetAlias", wintypes.LPWSTR),
        ("UserName", wintypes.LPWSTR),
    ]


def is_windows() -> bool:
    """Return True if running on a Windows system."""
    return os.name == "nt" or sys.platform.startswith("win")


# ---- finding programs ------------------------------------------------------------------

def ignore_programs_in_current_folder() -> None:
    """Windows looks for a program in the current folder before it looks at ``PATH``. Kanjo is
    started from project folders, and a ``git.exe`` that lies in one is not the user's Git."""
    if is_windows():
        os.environ.setdefault("NoDefaultCurrentDirectoryInExePath", "1")


def which(name: str) -> Optional[str]:
    """``shutil.which`` that never answers with a file of the current folder; on Windows Python
    before 3.12 does, whatever ``ignore_programs_in_current_folder`` asked for."""
    found = shutil.which(name)
    if not found or not is_windows() or ntpath.isabs(found):
        return found
    # That file hides the real one further down PATH: ask for each folder's by its full path.
    for folder in os.environ.get("PATH", "").split(";"):
        folder = folder.strip('"')
        found = shutil.which(ntpath.join(folder, name)) if ntpath.isabs(folder) else None
        if found:
            return found
    return None


# ---- per-user directories ------------------------------------------------------------
# Node/Python CLIs keep their dot-dirs in %USERPROFILE% on Windows, which is what
# os.path.expanduser("~") already returns there; the helpers below cover the macOS
# conventions that have a documented Windows counterpart (Electron/desktop apps and
# XDG-style data dirs) plus Kanjo's own directories.

def user_profile() -> Optional[str]:
    """``%USERPROFILE%`` (or the home directory when it is unset)."""
    if not is_windows():
        return None
    return os.environ.get("USERPROFILE") or os.path.expanduser("~")


def app_data() -> Optional[str]:
    """``%APPDATA%`` (``C:\\Users\\<user>\\AppData\\Roaming``), the config counterpart."""
    if not is_windows():
        return None
    return os.environ.get("APPDATA") or join(user_profile() or "", "AppData", "Roaming")


def local_app_data() -> Optional[str]:
    """``%LOCALAPPDATA%`` (``C:\\Users\\<user>\\AppData\\Local``)."""
    if not is_windows():
        return None
    return os.environ.get("LOCALAPPDATA") or join(user_profile() or "", "AppData", "Local")


def temp_dirs() -> list:
    """``%TEMP%`` / ``%TMP%`` / ``%LOCALAPPDATA%\\Temp``, deduplicated, in that order.

    Empty on non-Windows; callers keep their POSIX prefixes.
    """
    if not is_windows():
        return []
    out = []
    seen = set()
    for value in (os.environ.get("TEMP"), os.environ.get("TMP"),
                  join(local_app_data() or "", "Temp")):
        if value:
            key = value.replace("/", "\\").rstrip("\\").lower()
            if key and key not in seen:
                seen.add(key)
                out.append(value)
    return out


def join(path: str, *parts: str) -> str:
    """``os.path.join`` using the rules of ``path``'s own flavour.

    ``os.path.join`` uses the host separator, which turns a Windows base into
    ``C:\\Users\\x/kanjo`` on the macOS test machine, and a POSIX base into
    ``/Users/x\\kanjo`` on Windows. Both are wrong for the *other* flavour, and
    identical to ``os.path.join`` for the host's own paths.
    """
    if is_windows_path(path):
        return ntpath.join(path, *parts)
    if path.startswith("/"):
        return posixpath.join(path, *parts)
    return os.path.join(path, *parts)


def app_support_dir(name: str) -> str:
    """Windows counterpart of ``~/Library/Application Support/<name>``: ``%APPDATA%\\<name>``.

    Electron and .NET desktop apps keep roaming settings there. POSIX hosts keep
    the macOS path, so callers get the same string they always did off Windows.
    """
    if is_windows():
        return join(app_data() or "", name)
    return os.path.expanduser(os.path.join("~", "Library", "Application Support", name))


def local_data_dir(name: str) -> str:
    """Windows counterpart of ``~/.local/share/<name>``: ``%LOCALAPPDATA%\\<name>``.

    Tools that follow ``XDG_DATA_HOME`` on POSIX keep their data under
    ``%LOCALAPPDATA%`` on Windows (OpenCode is the documented exception and passes
    its own ``%USERPROFILE%\\.local\\share\\opencode`` path instead).
    """
    if is_windows():
        return join(local_app_data() or "", name)
    return os.path.expanduser(os.path.join("~", ".local", "share", name))


def config_dir(name: str) -> str:
    """Windows counterpart of ``~/.config/<name>``: ``%APPDATA%\\<name>`` (``%USERPROFILE%\\.config``
    for tools that use that dot-dir themselves).

    Same string as before off Windows, so nothing changes on macOS/Linux.
    """
    if is_windows():
        return join(app_data() or "", name)
    return os.path.expanduser(os.path.join("~", ".config", name))


# Files a person writes by hand.
def read_user_text(path: str) -> str:
    """Text of a hand-written file: UTF-8, or UTF-16 with a byte-order mark.

    Windows PowerShell 5.1 writes UTF-16 with ``>`` and ``Out-File``. Raises
    ``UnicodeDecodeError`` (a ``ValueError``) for any other encoding.
    """
    with open(path, "rb") as handle:
        raw = handle.read()
    encoding = "utf-16" if raw[:2] in (b"\xff\xfe", b"\xfe\xff") else "utf-8-sig"
    return raw.decode(encoding).replace("\r\n", "\n").replace("\r", "\n")


# Kanjo's own directories. ``KANJO_CONFIG_DIR`` / ``KANJO_DATA_DIR`` / ``KANJO_CACHE_DIR``
# override all of them on every platform.
def kanjo_config_dir() -> str:
    """``%APPDATA%\\kanjo`` on Windows, ``~/.config/kanjo`` elsewhere."""
    return config_dir("kanjo")


def kanjo_data_dir() -> str:
    """``%LOCALAPPDATA%\\kanjo\\data`` on Windows, ``~/.local/share/kanjo`` elsewhere."""
    if is_windows():
        return join(local_app_data() or "", "kanjo", "data")
    return os.path.expanduser(os.path.join("~", ".local", "share", "kanjo"))


def kanjo_cache_dir() -> str:
    """``%LOCALAPPDATA%\\kanjo\\cache`` on Windows, ``~/.cache/kanjo`` (or XDG) elsewhere."""
    if is_windows():
        return join(local_app_data() or "", "kanjo", "cache")
    base = os.environ.get("XDG_CACHE_HOME") or os.path.join(os.path.expanduser("~"), ".cache")
    return os.path.join(base, "kanjo")


# ---- path helpers ---------------------------------------------------------------------
_WIN_ABS = re.compile(r"^(?:[A-Za-z]:[\\/]|\\\\)")

# The Linux home folder that ``~`` means while a log from WSL is parsed (wsl.py).
HOME: contextvars.ContextVar = contextvars.ContextVar("kanjo_home", default=None)


def expanduser(path: str) -> str:
    """``os.path.expanduser`` with the Windows profile as ``~``.

    On Windows ``os.path.expanduser`` already uses ``USERPROFILE``; doing it here
    keeps the Windows branches testable from another OS (where ``~`` would resolve
    to the machine running the tests instead) and normalizes the separators of the
    remainder, so ``~/.claude/projects`` becomes ``C:\\Users\\a\\.claude\\projects``.

    Off Windows the result is exactly ``os.path.expanduser``'s, except on a Windows
    host, where ``ntpath.expanduser("~/.claude")`` keeps the forward slashes of the
    literal: one spelling of the separator is forced there so ``~/.claude/projects``
    and ``os.path.join("~", ".claude", "projects")`` agree.
    """
    home = HOME.get()
    if home and (path == "~" or path.startswith("~/")):
        return home + path[1:]
    if not is_windows():
        expanded = os.path.expanduser(path)
        if os.sep == "/":
            return expanded
        # Windows host running the POSIX branch (tests, or logs from another
        # machine): expanduser keeps the literal's forward slashes, so
        # "~/.claude/projects" and os.path.join("~", ".claude", "projects")
        # would be two spellings of one directory. Give it a single spelling.
        if is_windows_path(expanded):
            return ntpath.normpath(expanded.replace("/", "\\"))
        if expanded == "~" or expanded.startswith(("~/", "~\\")):
            # No USERPROFILE (cleared env): the "~" stays literal, keep its tail.
            parts = [p for p in re.split(r"[\\/]+", expanded[2:]) if p]
            return os.path.join("~", *parts) if parts else "~"
        return expanded
    if path == "~":
        return user_profile() or path
    if path.startswith(("~/", "~\\")):
        parts = [p for p in re.split(r"[\\/]+", path[2:]) if p]
        return join(user_profile() or "", *parts) if parts else (user_profile() or path)
    return path


def is_windows_path(path: Optional[str]) -> bool:
    """Windows absolute path (``C:\\...``, ``C:/...``, ``\\\\server\\share``)."""
    return bool(_WIN_ABS.match(path or ""))


_EXTENDED_UNC_PREFIX = "\\\\?\\UNC\\"
_EXTENDED_PREFIX = "\\\\?\\"
_LOCAL_ADMIN_SHARE = re.compile(r"^\\\\(?:localhost|127\.0\.0\.1)\\([A-Za-z])\$(?=\\|$)", re.IGNORECASE)
_SUBST_TARGET_PREFIX = "\\??\\"


def _subst_target(drive: str) -> Optional[str]:
    """Where a SUBST drive (``X:``) points (``C:\\code``), or ``None``.

    ``QueryDosDeviceW`` reports a subst drive as ``\\??\\C:\\code``; ordinary drives
    report a volume name and are left alone. Windows only.
    """
    if not is_windows():
        return None
    try:
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        query = kernel32.QueryDosDeviceW
        query.argtypes = [wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.DWORD]
        query.restype = wintypes.DWORD
        buf = ctypes.create_unicode_buffer(1024)
        if not query(drive.upper(), buf, len(buf)):
            return None
        text = buf.value
    except (AttributeError, OSError, ValueError):
        return None
    if not text.startswith(_SUBST_TARGET_PREFIX):
        return None
    target = text[len(_SUBST_TARGET_PREFIX):]
    return target if re.match(r"^[A-Za-z]:\\", target) else None


def canonical_windows_path(path: str) -> str:
    """One spelling for the Windows names that reach the same location.

    Folds the ``\\\\?\\`` and ``\\\\?\\UNC\\`` prefixes, the admin shares
    ``\\\\localhost\\C$`` (and ``127.0.0.1``) and, on Windows, SUBST drives (``X:``
    becomes the folder it points at). Separators are unified and ``.``/``..`` are
    resolved. Case is kept; compare with :func:`normcase_key`. Paths that are not
    Windows paths are returned unchanged.
    """
    if not is_windows_path(path):
        return path
    p = path.replace("/", "\\")
    if p.startswith(_EXTENDED_UNC_PREFIX):
        p = "\\\\" + p[len(_EXTENDED_UNC_PREFIX):]
    elif p.startswith(_EXTENDED_PREFIX):
        p = p[len(_EXTENDED_PREFIX):]
    admin = _LOCAL_ADMIN_SHARE.match(p)
    if admin:
        rest = p[admin.end():]
        p = admin.group(1).upper() + ":" + (rest or "\\")
    if len(p) >= 2 and p[1] == ":":
        target = _subst_target(p[:2])
        if target:
            p = target.rstrip("\\") + p[2:]
    return ntpath.normpath(p)


def disk_spelling(path: str) -> str:
    """The on-disk spelling of a Windows path.

    Existing components take the letter case the file system stores (found through
    the real path of the nearest existing ancestor, which also follows junctions and
    subst drives); the part that does not exist keeps the spelling it was logged with.
    Windows only; any other path is returned unchanged.
    """
    if not is_windows() or not is_windows_path(path):
        return path
    p = canonical_windows_path(path)
    head, missing = p, []
    while not os.path.exists(head):
        parent = ntpath.dirname(head)
        if not parent or parent == head:
            return p
        missing.insert(0, ntpath.basename(head))
        head = parent
    try:
        real = ntpath.realpath(head)
    except (OSError, ValueError):
        return p
    if not is_windows_path(real):
        return p
    return canonical_windows_path(ntpath.join(real, *missing)) if missing else canonical_windows_path(real)


def normcase_key(path: str) -> str:
    """Case-folded, slash-normalized key for comparing Windows paths.

    Drive letters and path components are case-insensitive on Windows, and Node
    tools write both ``C:\\Users\\x`` and ``c:/users/x``. The extended, UNC admin
    and SUBST spellings of one location give the same key (see
    :func:`canonical_windows_path`). POSIX paths are returned unchanged so every
    existing comparison keeps its exact meaning.
    """
    if not path:
        return path or ""
    if not is_windows_path(path):
        return path
    return ntpath.normcase(canonical_windows_path(path))


def network_share(path: Optional[str]) -> Optional[str]:
    """``\\\\server\\share`` (case-folded) for a network path, ``None`` for any other.

    ``//server/share`` counts too: Windows opens both spellings. The answer is only
    the start of the path; nothing is looked up.
    """
    if not path or path[:2] not in ("\\\\", "//", "\\/", "/\\"):
        return None
    rest = path[2:].replace("/", "\\").strip("\\")
    if "\\" not in rest:  # only a host name: ntpath before Python 3.12 takes it for a local path
        return "\\\\" + rest.lower() if rest else None
    key = normcase_key("\\\\" + rest)
    if not key.startswith("\\\\"):
        return None  # \\?\C:\dir or \\localhost\C$\dir: this computer
    return "\\\\" + "\\".join(key[2:].split("\\")[:2])


def same_path(a: Optional[str], b: Optional[str]) -> bool:
    """True when both names refer to the same path (case-insensitively on Windows)."""
    if a is None or b is None:
        return a is b
    return normcase_key(a) == normcase_key(b)


def is_subpath(child: Optional[str], parent: Optional[str]) -> bool:
    """True when ``child`` is ``parent`` or inside it, on POSIX and Windows paths alike."""
    if not child or not parent:
        return False
    c, p = normcase_key(child), normcase_key(parent)
    p = p.rstrip("\\/")
    if c == p:
        return True
    return c.startswith(p + "/") or c.startswith(p + "\\")


def abspath(path: str) -> str:
    """``os.path.abspath`` that keeps a Windows path a Windows path.

    ``os.path.abspath`` on macOS would turn ``C:\\Users\\a`` into
    ``/current/dir/C:\\Users\\a``; the Windows spelling is returned instead so the
    same code path works when scanning Windows-style paths from another OS. A
    POSIX path on a Windows host is left POSIX for the same reason.
    """
    if is_windows_path(path):
        return ntpath.abspath(path)
    if path.startswith("/"):
        return posixpath.normpath(path)
    return os.path.abspath(path)


def extended_path(path: str) -> str:
    """The ``\\\\?\\`` spelling of an absolute Windows path, which is not
    limited to MAX_PATH. Returned unchanged when it already is one."""
    if path.startswith("\\\\?\\"):
        return path
    full = ntpath.abspath(path)
    if full.startswith("\\\\"):
        return "\\\\?\\UNC\\" + full[2:]
    return "\\\\?\\" + full


def glob_below(root: str, *pattern: str) -> List[str]:
    """``glob`` for ``pattern`` below ``root``. On Windows it also finds what ordinary paths
    cannot list: folders over 260 characters, common for agents that name a folder after the
    project's URL-encoded path (one Chinese character becomes nine). The results are spelled
    like ``root``; open them with ``openable_path``."""
    if os.name != "nt":
        return glob.glob(os.path.join(glob.escape(root), *pattern), recursive="**" in pattern)
    # ``glob`` itself does not work here: before Python 3.11 it finds nothing below ``\\?\UNC\``.
    found: List[str] = []
    _glob_folder(extended_path(root), root, pattern, found)
    return found


def _glob_folder(folder: str, shown: str, pattern: tuple, found: List[str]) -> None:
    name, rest = pattern[0], pattern[1:]
    if name != "**" and not glob.has_magic(name):
        path = os.path.join(folder, name)
        if rest:
            _glob_folder(path, os.path.join(shown, name), rest, found)
        elif os.path.lexists(path):
            found.append(os.path.join(shown, name))
        return
    if name == "**":  # matches no folder as well
        _glob_folder(folder, shown, rest, found)
    try:
        with os.scandir(folder) as it:
            entries = [ent for ent in it if not ent.name.startswith(".")]
    except OSError:
        return
    for ent in entries:
        if name != "**" and not fnmatch.fnmatch(ent.name, name):
            continue
        below = os.path.join(shown, ent.name)
        if name != "**" and not rest:
            found.append(below)
            continue
        try:
            is_folder = ent.is_dir()
        except OSError:
            continue
        if is_folder:
            _glob_folder(ent.path, below, pattern if name == "**" else rest, found)


def openable_path(path: str) -> str:
    """``path``, or its extended spelling when Windows cannot open it as written.

    Claude Code's sub-agent transcripts easily pass 260 characters, and unless the
    user has enabled long paths system-wide, ``open`` and ``stat`` report such a
    file as missing. A path that already works is returned untouched, so ledger
    and cache keys recorded before stay the same. ``file::session`` entries keep
    their suffix.
    """
    if os.name != "nt" or len(path) < 248:
        return path
    head, delimiter, tail = path.partition("::")
    if os.path.exists(head):
        return path
    extended = extended_path(head)
    if not os.path.exists(extended):
        return path
    return extended + delimiter + tail


def normpath(path: str) -> str:
    """``os.path.normpath`` using the rules of the path's own flavour.

    A POSIX path keeps ``/`` even when the process runs on Windows (logs and test
    fixtures from another machine), and ``\\`` is only a separator in Windows paths.
    """
    if is_windows_path(path):
        return ntpath.normpath(path)
    if path.startswith("/"):
        return posixpath.normpath(path)
    return os.path.normpath(path)


def relpath(path: str, start: Optional[str] = None) -> str:
    """``os.path.relpath`` for either path flavour."""
    if is_windows_path(path) or is_windows_path(start or ""):
        return ntpath.relpath(path, start)
    return os.path.relpath(path, start) if start else os.path.relpath(path)


def dirname(path: str) -> str:
    """``os.path.dirname`` for either path flavour."""
    return ntpath.dirname(path) if is_windows_path(path) else posixpath.dirname(path)


def basename(path: str) -> str:
    """``os.path.basename`` for either path flavour."""
    return ntpath.basename(path) if is_windows_path(path) else posixpath.basename(path)


def path_parts(path: str) -> list:
    """Path components, using the separators of the path's own flavour.

    A POSIX path keeps ``\\`` inside a component (it is a legal file-name
    character there); a Windows path splits on both separators.
    """
    if is_windows_path(path):
        return [p for p in re.split(r"[\\/]+", ntpath.normpath(path)) if p]
    return [p for p in path.split("/") if p]


def abspath_of(path: str, cwd: Optional[str] = None) -> str:
    """Absolute path using the rules of the path's own flavour.

    A POSIX path stays POSIX even when the process runs on Windows (logs from
    another machine, test fixtures); a Windows path stays Windows everywhere.
    """
    if is_windows_path(path):
        return ntpath.abspath(path)
    if path.startswith("/"):
        return posixpath.normpath(path)
    return os.path.abspath(path)


def _get_advapi32():
    if not is_windows():
        return None
    try:
        return ctypes.WinDLL("advapi32", use_last_error=True)
    except (AttributeError, OSError):
        return None


def powershell(cmd: str, timeout: int = 10) -> str:
    """Run a PowerShell snippet and return stdout decoded as UTF-8.
    
    Returns an empty string on error, timeout, or if run on a non-Windows host.
    """
    if _powershell_runner is not None:
        return _powershell_runner(cmd, timeout)
    if not is_windows():
        return ""
    command = "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + cmd
    no_window = {"creationflags": getattr(subprocess, "CREATE_NO_WINDOW", 0)}
    try:
        res = subprocess.run(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", command],
            capture_output=True,
            timeout=timeout,
            check=False,
            **no_window,
        )
        return res.stdout.decode("utf-8", errors="replace")
    except (OSError, subprocess.SubprocessError):
        return ""


def cred_read(target: str) -> Optional[str]:
    """Read secret string for target from Windows Credential Manager.
    
    Returns the secret as string if found, or None. No-op on non-Windows.
    """
    if _cred_backend is not None:
        return _cred_backend.cred_read(target)
    if not is_windows():
        return None
    advapi32 = _get_advapi32()
    if advapi32 is None:
        return None

    CredReadW = advapi32.CredReadW
    CredReadW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.POINTER(ctypes.POINTER(CREDENTIALW))]
    CredReadW.restype = wintypes.BOOL

    CredFree = advapi32.CredFree
    CredFree.argtypes = [ctypes.c_void_p]
    CredFree.restype = None

    p_cred = ctypes.POINTER(CREDENTIALW)()
    if not CredReadW(target, CRED_TYPE_GENERIC, 0, ctypes.byref(p_cred)):
        return None
    try:
        if not p_cred:
            return None
        cred = p_cred.contents
        size = cred.CredentialBlobSize
        blob = cred.CredentialBlob
        if not blob or size == 0:
            return ""
        raw = ctypes.string_at(blob, size)
        return raw.decode("utf-16-le", errors="replace")
    finally:
        CredFree(p_cred)


def cred_write(target: str, secret: str) -> bool:
    """Write secret string for target to Windows Credential Manager (CRED_TYPE_GENERIC, CRED_PERSIST_LOCAL_MACHINE).
    
    Secret is encoded as UTF-16LE. Returns True on success, False otherwise. No-op on non-Windows.
    """
    if _cred_backend is not None:
        return _cred_backend.cred_write(target, secret)
    if not is_windows():
        return False
    advapi32 = _get_advapi32()
    if advapi32 is None:
        return False

    CredWriteW = advapi32.CredWriteW
    CredWriteW.argtypes = [ctypes.POINTER(CREDENTIALW), wintypes.DWORD]
    CredWriteW.restype = wintypes.BOOL

    blob = secret.encode("utf-16-le")
    buf = ctypes.create_string_buffer(blob, len(blob))

    cred = CREDENTIALW()
    cred.Flags = 0
    cred.Type = CRED_TYPE_GENERIC
    cred.TargetName = target
    cred.Comment = None
    cred.CredentialBlobSize = len(blob)
    cred.CredentialBlob = ctypes.cast(buf, ctypes.c_void_p)
    cred.Persist = CRED_PERSIST_LOCAL_MACHINE
    cred.AttributeCount = 0
    cred.Attributes = None
    cred.TargetAlias = None
    cred.UserName = None

    res = CredWriteW(ctypes.pointer(cred), 0)
    return bool(res)


def cred_delete(target: str) -> bool:
    """Delete target credential from Windows Credential Manager.
    
    Returns True if deleted or existed, False otherwise. No-op on non-Windows.
    """
    if _cred_backend is not None:
        return _cred_backend.cred_delete(target)
    if not is_windows():
        return False
    advapi32 = _get_advapi32()
    if advapi32 is None:
        return False

    CredDeleteW = advapi32.CredDeleteW
    CredDeleteW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD]
    CredDeleteW.restype = wintypes.BOOL

    res = CredDeleteW(target, CRED_TYPE_GENERIC, 0)
    return bool(res)


# ---- byte-exact credentials (entries another program also reads) -----------------------
# cred_read / cred_write above hold Kanjo's own UTF-16 strings. agy stores raw UTF-8
# bytes, which that decoding corrupts (an odd length loses its last byte). The helpers
# below keep the blob, UserName and Persist as they are, report "absent" only for
# ERROR_NOT_FOUND and raise CredentialError for everything else.
ERROR_INVALID_PARAMETER = 87
ERROR_NOT_FOUND = 1168
CRED_MAX_CREDENTIAL_BLOB_SIZE = 5 * 512
_CREDENTIAL_POINTER = ctypes.POINTER(CREDENTIALW)


class CredentialError(RuntimeError):
    """Credential Manager could not do what was asked. The message never carries a secret."""

    def __init__(self, operation: str, code: int):
        super().__init__("Credential Manager %s failed (Windows error %d)" % (operation, code))
        self.code = code


@dataclass(frozen=True)
class Credential:
    blob: bytes = field(repr=False)
    user_name: Optional[str]
    persist: int
    last_written: Optional[float]  # Unix seconds


def _last_error() -> int:
    """GetLastError of the previous call through a ``use_last_error`` DLL."""
    get = getattr(ctypes, "get_last_error", None)
    return get() if get else 0


def _cred_api(name: str, argtypes: list, restype=wintypes.BOOL):
    advapi32 = _get_advapi32()
    if advapi32 is None:
        raise CredentialError("access", 0)
    function = getattr(advapi32, name)
    function.argtypes = argtypes
    function.restype = restype
    return function


def cred_read_bytes(target: str) -> Optional[Credential]:
    """The generic credential ``target``; ``None`` only when it does not exist."""
    read = _cred_api("CredReadW", [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD,
                                   ctypes.POINTER(_CREDENTIAL_POINTER)])
    free = _cred_api("CredFree", [ctypes.c_void_p], None)
    p_cred = _CREDENTIAL_POINTER()
    if not read(target, CRED_TYPE_GENERIC, 0, ctypes.byref(p_cred)):
        code = _last_error()
        if code == ERROR_NOT_FOUND:
            return None
        raise CredentialError("read", code)
    if not p_cred:
        raise CredentialError("read", 0)
    try:
        cred = p_cred.contents
        size = cred.CredentialBlobSize
        blob = ctypes.string_at(cred.CredentialBlob, size) if size and cred.CredentialBlob else b""
        ticks = (cred.LastWritten.dwHighDateTime << 32) | cred.LastWritten.dwLowDateTime
        # FILETIME counts 100 ns steps since 1601.
        written = ticks / 1e7 - 11644473600 if ticks else None
        return Credential(blob, cred.UserName, cred.Persist, written)
    finally:
        free(p_cred)


def cred_write_bytes(target: str, blob: bytes, user_name: Optional[str],
                     persist: int = CRED_PERSIST_LOCAL_MACHINE) -> None:
    """Create or replace the generic credential ``target`` with exactly ``blob``."""
    if len(blob) > CRED_MAX_CREDENTIAL_BLOB_SIZE:
        raise CredentialError("write", ERROR_INVALID_PARAMETER)
    write = _cred_api("CredWriteW", [_CREDENTIAL_POINTER, wintypes.DWORD])
    buf = ctypes.create_string_buffer(blob, len(blob))
    cred = CREDENTIALW()
    cred.Type = CRED_TYPE_GENERIC
    cred.TargetName = target
    cred.CredentialBlobSize = len(blob)
    cred.CredentialBlob = ctypes.cast(buf, ctypes.c_void_p)
    cred.Persist = persist
    cred.UserName = user_name
    if not write(ctypes.pointer(cred), 0):
        raise CredentialError("write", _last_error())


def cred_delete_strict(target: str) -> bool:
    """True when ``target`` was deleted, False when it did not exist."""
    delete = _cred_api("CredDeleteW", [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD])
    if delete(target, CRED_TYPE_GENERIC, 0):
        return True
    code = _last_error()
    if code == ERROR_NOT_FOUND:
        return False
    raise CredentialError("delete", code)


def cred_list_targets(prefix: str) -> List[str]:
    """Target names of the generic credentials that start with ``prefix``."""
    list_ = _cred_api("CredEnumerateW", [wintypes.LPCWSTR, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD),
                                         ctypes.POINTER(ctypes.POINTER(_CREDENTIAL_POINTER))])
    free = _cred_api("CredFree", [ctypes.c_void_p], None)
    count = wintypes.DWORD()
    entries = ctypes.POINTER(_CREDENTIAL_POINTER)()
    if not list_(prefix + "*", 0, ctypes.byref(count), ctypes.byref(entries)):
        code = _last_error()
        if code == ERROR_NOT_FOUND:
            return []
        raise CredentialError("list", code)
    if not entries:
        raise CredentialError("list", 0)
    try:
        names = []
        for i in range(count.value):
            cred = entries[i].contents
            name = cred.TargetName or ""
            if cred.Type == CRED_TYPE_GENERIC and name.lower().startswith(prefix.lower()):
                names.append(name)
        return names
    finally:
        free(entries)


# ---- agy account switching (opt-in) ----------------------------------------------------
AGY_SWITCH_ENV = "KANJO_AGY_WINDOWS_SWITCH"


def agy_switch_enabled() -> bool:
    """Off unless asked for: where agy keeps its login on Windows is unverified."""
    return is_windows() and os.environ.get(AGY_SWITCH_ENV) == "1"


# ---- processes (kernel32) ----------------------------------------------------------------
TH32CS_SNAPPROCESS = 0x2
ERROR_NO_MORE_FILES = 18
PROCESS_TERMINATE = 0x0001
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
TOKEN_QUERY = 0x0008
TOKEN_USER_CLASS = 1  # TOKEN_INFORMATION_CLASS TokenUser


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD),
        ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD),
        ("th32DefaultHeapID", ctypes.c_size_t),
        ("th32ModuleID", wintypes.DWORD),
        ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD),
        ("pcPriClassBase", wintypes.LONG),
        ("dwFlags", wintypes.DWORD),
        ("szExeFile", wintypes.WCHAR * 260),
    ]


def _get_kernel32():
    if not is_windows():
        return None
    try:
        return ctypes.WinDLL("kernel32", use_last_error=True)
    except (AttributeError, OSError):
        return None


ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004


def enable_console_vt(stream=None):
    """Turn on ANSI escape processing for the console behind ``stream`` (stdout by default).

    A console without the flag (legacy conhost) prints ``ESC[...m`` as text, so
    colour codes must not be written there. Returns a function that restores the
    console mode, or ``None`` when the console cannot process escapes (the caller
    should then write plain text). Windows only; ``None`` elsewhere.
    """
    if not is_windows():
        return None
    import msvcrt
    stream = sys.stdout if stream is None else stream
    kernel32 = _get_kernel32()
    if kernel32 is None:
        return None
    try:
        handle = msvcrt.get_osfhandle(stream.fileno())
    except (AttributeError, OSError, ValueError):
        return None
    get_mode = kernel32.GetConsoleMode
    get_mode.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
    get_mode.restype = wintypes.BOOL
    set_mode = kernel32.SetConsoleMode
    set_mode.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    set_mode.restype = wintypes.BOOL
    mode = wintypes.DWORD()
    if not get_mode(handle, ctypes.byref(mode)):
        return None
    original = mode.value
    if original & ENABLE_VIRTUAL_TERMINAL_PROCESSING:
        return lambda: None
    if not set_mode(handle, original | ENABLE_VIRTUAL_TERMINAL_PROCESSING):
        return None

    def restore() -> None:
        set_mode(handle, original)

    return restore


def process_ids(image_name: str) -> Optional[List[int]]:
    """PIDs of the processes running ``image_name``; ``None`` when the list cannot be read."""
    kernel32 = _get_kernel32()
    if kernel32 is None:
        return None
    try:
        snapshot_of = kernel32.CreateToolhelp32Snapshot
        snapshot_of.argtypes = [wintypes.DWORD, wintypes.DWORD]
        snapshot_of.restype = wintypes.HANDLE
        first, following = kernel32.Process32FirstW, kernel32.Process32NextW
        for function in (first, following):
            function.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
            function.restype = wintypes.BOOL
        close = kernel32.CloseHandle
        close.argtypes = [wintypes.HANDLE]

        snapshot = snapshot_of(TH32CS_SNAPPROCESS, 0)
        if not snapshot or snapshot == ctypes.c_void_p(-1).value:
            return None
        try:
            entry = PROCESSENTRY32W()
            entry.dwSize = ctypes.sizeof(entry)
            if not first(snapshot, ctypes.byref(entry)):
                return None
            pids = []
            while True:
                if entry.szExeFile.lower() == image_name.lower():
                    pids.append(int(entry.th32ProcessID))
                if not following(snapshot, ctypes.byref(entry)):
                    break
            # Stopping for any other reason leaves a partial list.
            return pids if _last_error() == ERROR_NO_MORE_FILES else None
        finally:
            close(snapshot)
    except (AttributeError, OSError, ValueError):
        return None


def process_user(pid: int) -> Optional[bytes]:
    """The SID of the user running ``pid``; ``None`` when it cannot be read."""
    kernel32, advapi32 = _get_kernel32(), _get_advapi32()
    if kernel32 is None or advapi32 is None:
        return None
    try:
        open_process = kernel32.OpenProcess
        open_process.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        open_process.restype = wintypes.HANDLE
        close = kernel32.CloseHandle
        close.argtypes = [wintypes.HANDLE]
        open_token = advapi32.OpenProcessToken
        open_token.argtypes = [wintypes.HANDLE, wintypes.DWORD, ctypes.POINTER(wintypes.HANDLE)]
        open_token.restype = wintypes.BOOL
        information = advapi32.GetTokenInformation
        information.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD,
                                ctypes.POINTER(wintypes.DWORD)]
        information.restype = wintypes.BOOL
        length_of = advapi32.GetLengthSid
        length_of.argtypes = [ctypes.c_void_p]
        length_of.restype = wintypes.DWORD

        process = open_process(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
        if not process:
            return None
        try:
            token = wintypes.HANDLE()
            if not open_token(process, TOKEN_QUERY, ctypes.byref(token)):
                return None
            try:
                # TOKEN_USER: a pointer to the SID, attributes, then the SID (at most 68 bytes).
                buf = ctypes.create_string_buffer(256)
                used = wintypes.DWORD()
                if not information(token, TOKEN_USER_CLASS, buf, len(buf), ctypes.byref(used)):
                    return None
                sid = ctypes.c_void_p.from_buffer(buf).value
                return ctypes.string_at(sid, length_of(sid))
            finally:
                close(token)
        finally:
            close(process)
    except (AttributeError, OSError, ValueError):
        return None


def owned_by_another_user(pid: int) -> bool:
    """True only when the user running ``pid`` can be read and is someone else.

    "Cannot tell" is False: it may be an elevated session of the current user.
    """
    theirs, mine = process_user(pid), process_user(os.getpid())
    return theirs is not None and mine is not None and theirs != mine


def terminate_processes(pids: List[int], image_name: str) -> List[int]:
    """End every process in ``pids`` that still runs ``image_name`` (PIDs are reused).

    All or none: a handle that may end it is opened for each one first. Returns the
    PIDs that cannot be ended (elevated, or another user's); when there are any,
    nothing has been ended. Windows has no SIGTERM and a console program cannot be
    asked to exit from outside, so they end at once, like "End task" in Task Manager.
    """
    kernel32 = _get_kernel32()
    if kernel32 is None:
        return list(pids)
    handles = []
    try:
        open_process = kernel32.OpenProcess
        open_process.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
        open_process.restype = wintypes.HANDLE
        image_of = kernel32.QueryFullProcessImageNameW
        image_of.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
        image_of.restype = wintypes.BOOL
        terminate = kernel32.TerminateProcess
        terminate.argtypes = [wintypes.HANDLE, wintypes.UINT]
        terminate.restype = wintypes.BOOL
        close = kernel32.CloseHandle
        close.argtypes = [wintypes.HANDLE]

        blocked = []
        for pid in pids:
            handle = open_process(PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
            if not handle:
                blocked.append(pid)
                continue
            size = wintypes.DWORD(32768)
            buf = ctypes.create_unicode_buffer(size.value)
            if not image_of(handle, 0, buf, ctypes.byref(size)):
                blocked.append(pid)
                close(handle)
            elif ntpath.basename(buf.value).lower() != image_name.lower():
                close(handle)  # the PID belongs to another program by now
            else:
                handles.append(handle)
        if blocked:
            # One that has exited since it was listed is not in the way.
            running = process_ids(image_name)
            if running is not None:
                blocked = [pid for pid in blocked if pid in running]
        if not blocked:
            for handle in handles:
                terminate(handle, 1)
        return blocked
    except (AttributeError, OSError, ValueError):
        return list(pids)
    finally:
        for handle in handles:
            close(handle)


# ---- folder in use -------------------------------------------------------------------
# Windows has no lsof. NTFS refuses to rename a folder while any process has its cwd or
# an open file anywhere inside, and renaming a folder onto its own name asks exactly that
# question without changing the name or a timestamp. A running program or a loaded library
# does not stop that rename, but its file cannot be opened for writing.
_IMAGE_SUFFIXES = (".exe", ".dll", ".pyd", ".node")


def is_junction(path: str) -> bool:
    """``os.path.isjunction``, which Python has only from 3.12."""
    try:
        info = os.lstat(path)
    except (OSError, ValueError):
        return False
    tag = getattr(info, "st_reparse_tag", 0)
    return bool(tag) and tag == getattr(stat, "IO_REPARSE_TAG_MOUNT_POINT", None)


def folder_in_use(path: str) -> bool:
    """True when a process works in or runs from ``path``, or when that cannot be ruled out."""
    # realpath gives the on-disk spelling (renaming another spelling would change the
    # letter case) and the target of a junction, whose own name moves however busy that is.
    try:
        real = os.path.realpath(_extended(path))
    except OSError:
        return True  # before 3.10, an unreachable share raises here
    try:
        os.rename(real, real)
    except FileNotFoundError as exc:
        # An unreachable share is "not found" too; only winerror 2 and 3 mean it is gone.
        return getattr(exc, "winerror", None) not in (None, 2, 3)
    except OSError:
        return True
    return os.name == "nt" and _runs_a_program(real)


def _extended(path: str) -> str:
    """The ``\\\\?\\`` spelling, so a path over 260 characters is not reported as missing."""
    if os.name != "nt" or path.startswith("\\\\?\\"):
        return path
    full = os.path.abspath(path)
    if full.startswith("\\\\"):
        return "\\\\?\\UNC\\" + full[2:]
    return "\\\\?\\" + full


def _runs_a_program(root: str) -> bool:
    """True when a process has a program or library below ``root`` loaded."""
    folders = [root]
    while folders:
        try:
            with os.scandir(folders.pop()) as entries:
                for entry in entries:
                    info = entry.stat(follow_symlinks=False)
                    # Junctions and links lead elsewhere, possibly back up into this tree.
                    if info.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                        continue
                    if stat.S_ISDIR(info.st_mode):
                        folders.append(entry.path)
                    elif entry.name.lower().endswith(_IMAGE_SUFFIXES):
                        try:
                            os.close(os.open(entry.path, os.O_WRONLY))
                        except PermissionError:
                            # A loaded image refuses writers. So does a read-only file,
                            # which therefore says nothing.
                            if info.st_mode & stat.S_IWRITE:
                                return True
        except OSError:
            continue
    return False


# ---- Recycle Bin (shell32!SHFileOperationW) ------------------------------------------
# disk clean moves files there instead of ~/.Trash on Windows. Same flags Explorer
# uses: undoable (FOF_ALLOWUNDO), no confirmation UI, silent, errors not shown.
# FOF_WANTNUKEWARNING: an item that cannot be recycled (too big for the bin, no bin on
# that drive) would otherwise be deleted for good under FOF_NOCONFIRMATION; with it the
# shell asks first, and a "No" comes back as an aborted operation.
FO_DELETE = 3
FOF_SILENT = 0x0004
FOF_NOCONFIRMATION = 0x0010
FOF_ALLOWUNDO = 0x0040
FOF_NOERRORUI = 0x0400
FOF_WANTNUKEWARNING = 0x4000
RECYCLE_BIN = "Recycle Bin"


class SHFILEOPSTRUCTW(ctypes.Structure):
    _fields_ = [
        ("hwnd", wintypes.HWND),
        ("wFunc", wintypes.UINT),
        ("pFrom", wintypes.LPCWSTR),
        ("pTo", wintypes.LPCWSTR),
        ("fFlags", ctypes.c_uint),
        ("fAnyOperationsAborted", wintypes.BOOL),
        ("hNameMappings", ctypes.c_void_p),
        ("lpszProgressTitle", wintypes.LPCWSTR),
    ]


# Injection hook so the Recycle Bin path can be tested on macOS/Linux.
_shell_backend = None


def recycle_list(paths) -> str:
    """The ``pFrom`` payload for ``SHFileOperationW``: paths separated and ended by NUL.

    ``SHFileOperationW`` takes a list, not one path: every item is NUL-terminated and
    the list ends with a second NUL.
    """
    return "\0".join(str(p) for p in paths if str(p)) + "\0\0"


def recycle(paths) -> Optional[int]:
    """Move ``paths`` to the Recycle Bin. Returns 0 on success, an error code otherwise.

    ``None`` on non-Windows (the caller then uses the Trash). The code is the
    ``SHFileOperationW`` return value; a non-zero value means nothing is guaranteed
    to have moved. Never raises: a locked or in-use file is reported by the caller.
    """
    if _shell_backend is not None:
        return _shell_backend.recycle(paths)
    if not is_windows():
        return None
    shell32 = _get_shell32()
    if shell32 is None:
        return -1
    items = [str(p) for p in paths if str(p)]
    if not items:
        return 0
    # pFrom is a double-NUL-terminated list. A plain str would stop at the first
    # NUL, so build an explicit wide buffer.
    buf = ctypes.create_unicode_buffer(recycle_list(items))
    op = SHFILEOPSTRUCTW()
    op.hwnd = None
    op.wFunc = FO_DELETE
    op.pFrom = ctypes.cast(buf, wintypes.LPCWSTR)
    op.pTo = None
    op.fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING
    op.fAnyOperationsAborted = False
    op.hNameMappings = None
    op.lpszProgressTitle = None
    try:
        SHFileOperationW = shell32.SHFileOperationW
        SHFileOperationW.argtypes = [ctypes.POINTER(SHFILEOPSTRUCTW)]
        SHFileOperationW.restype = ctypes.c_int
        code = int(SHFileOperationW(ctypes.byref(op)))
    except (AttributeError, OSError, ValueError):
        return -1
    if code == 0 and op.fAnyOperationsAborted:
        return 0x4C7  # ERROR_CANCELLED: the shell stopped part-way
    return code


def _get_shell32():
    if not is_windows():
        return None
    try:
        return ctypes.WinDLL("shell32", use_last_error=True)
    except (AttributeError, OSError):
        return None


# Files that are there but could not be opened during this scan: another program holds them, or a
# permission is missing. What was read without them is used again only while they stay unreadable.
unread: List[str] = []
_SYSTEM_ERROR = re.compile(r"\[(?:Errno|WinError) (\d+)\]")
_LOCKED_DATABASE = re.compile(r"database (?:table )?is locked|unable to open database|disk I/O error")


def note_unread(path: str, error: BaseException) -> None:
    """Remember ``path`` if ``error``, which may be a ParseError that quotes the system's, says that
    it could not be opened. For a file that does not exist there is nothing to try again."""
    if isinstance(error, (FileNotFoundError, NotADirectoryError)):
        return
    number = _SYSTEM_ERROR.search(str(error))
    if number and number.group(1) not in ("2", "3", "20") or _LOCKED_DATABASE.search(str(error)):
        unread.append(path)


def readable(path: str) -> bool:
    """Whether a file of ``unread`` can be opened by now; one that is gone counts too, as nothing
    is missing without it."""
    try:
        name = openable_path(path).partition("::")[0]
        if os.path.isdir(name):  # a session that is a folder; Windows cannot open one like a file
            os.listdir(name)
            return True
        with open(name, "rb") as handle:
            handle.read(1)
        return True
    except OSError as exc:
        return isinstance(exc, (FileNotFoundError, NotADirectoryError))
