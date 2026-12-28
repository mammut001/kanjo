"""Atomic file replacement that survives a transient Windows file lock.

On Windows ``os.replace`` fails with ``PermissionError`` while another program
has the destination open without share-delete (an editor, a preview pane, an
antivirus scan). The lock is usually gone within a fraction of a second, so the
replace is retried briefly. Every other platform gets a plain ``os.replace``.
"""

from __future__ import annotations

import errno
import os
import time
from contextlib import contextmanager

from . import winsupport

try:
    import fcntl
except ImportError:  # Windows
    fcntl = None

# Sleeps between attempts, about 2.6 s in total. Long enough for a scanner or an
# editor to let go, short enough that a permanently locked file fails promptly.
RETRY_DELAYS = (0.05, 0.1, 0.2, 0.3, 0.5, 0.5, 1.0)


def link_target(path: str) -> str:
    """The file to replace when writing ``path``.

    Replacing a symlink would turn it into a regular file and leave the file it
    points to (for example in a dotfiles folder) out of date.
    """
    return os.path.realpath(path) if os.path.islink(path) else path


def replace_with_retry(src: str, dst: str) -> None:
    """``os.replace(src, dst)``, retried on Windows while the destination is locked.

    The last failure is raised unchanged, so callers keep their existing
    ``OSError`` handling. The write stays atomic: ``dst`` is either the old
    file or the complete new one.
    """
    if not winsupport.is_windows():
        os.replace(src, dst)
        return
    for delay in RETRY_DELAYS:
        try:
            os.replace(src, dst)
            return
        except PermissionError:
            time.sleep(delay)
    os.replace(src, dst)


# Another process holds the lock. Any other error means locks do not work here (some
# network drives), and waiting would not help.
_HELD = (errno.EAGAIN, errno.EWOULDBLOCK, errno.EACCES, errno.EDEADLK, errno.EINTR)


def _try_lock(fd: int) -> bool:
    """False while another process holds the lock."""
    try:
        if fcntl is not None:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        else:
            import msvcrt
            msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
        return True
    except OSError as exc:
        return exc.errno not in _HELD


@contextmanager
def file_lock(path: str, timeout: float = 5.0):
    """Hold ``path`` as a lock between processes. Closing the file releases it, so a
    killed process never leaves it held.

    After ``timeout``, or where files cannot be made or locked, the block runs without the
    lock: a stuck process must not stop every other one from saving.
    """
    try:
        fd = os.open(path, os.O_RDWR | os.O_CREAT, 0o600)
    except OSError:
        yield
        return
    try:
        deadline = time.monotonic() + timeout
        while not _try_lock(fd) and time.monotonic() < deadline:
            time.sleep(0.02)
        yield
    finally:
        os.close(fd)
