"""Atomic file replacement that survives a transient Windows file lock.

On Windows ``os.replace`` fails with ``PermissionError`` while another program
has the destination open without share-delete (an editor, a preview pane, an
antivirus scan). The lock is usually gone within a fraction of a second, so the
replace is retried briefly. Every other platform gets a plain ``os.replace``.
"""

from __future__ import annotations

import os
import time

from . import winsupport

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
