"""Shared zstd reader: open a ``.zst`` file as a stream, using whatever decoder exists.

Decoder order: the ``zstandard`` package, Python 3.14's ``compression.zstd``, then
the ``zstd`` command-line tool. Callers get a stream that works for multi-frame
files; ``open_zstd`` yields bytes and ``open_zstd_text`` yields UTF-8 text.
"""

from __future__ import annotations

import io
import os
import subprocess
from typing import Optional

from . import winsupport


def zstd_executable() -> Optional[str]:
    for candidate in (winsupport.which("zstd"), "/opt/homebrew/bin/zstd",
                      "/usr/local/bin/zstd", "/usr/bin/zstd"):
        if candidate and os.path.exists(candidate):
            return candidate
    return None


def zstd_available() -> bool:
    """True when a zstd decoder is importable or installed (stdlib 3.14+, zstandard, CLI)."""
    try:
        import zstandard  # noqa: F401
        return True
    except Exception:
        pass
    try:
        from compression import zstd  # noqa: F401  (Python 3.14+)
        return True
    except Exception:
        pass
    return zstd_executable() is not None


class _ZstdProcessStream(io.BufferedIOBase):
    """Binary stream over ``zstd -dc``; closing it stops the child process."""

    def __init__(self, proc: subprocess.Popen):
        super().__init__()
        self._proc = proc
        self._out = proc.stdout

    def readable(self) -> bool:
        return True

    def read(self, size: int = -1) -> bytes:
        return self._out.read(size)

    def read1(self, size: int = -1) -> bytes:
        return self._out.read1(size)

    def readinto(self, buf) -> int:
        return self._out.readinto(buf)

    def readline(self, size: int = -1) -> bytes:
        return self._out.readline(size)

    def __iter__(self):
        return iter(self._out)

    def close(self) -> None:
        if self.closed:
            return
        try:
            self._out.close()
        finally:
            if self._proc.poll() is None:
                try:
                    self._proc.terminate()
                except OSError:
                    pass
            try:
                self._proc.wait(timeout=2)
            except Exception:
                pass
            super().close()


def open_zstd(path: str):
    """Open a zstd file for binary reading. Raises OSError when no decoder can run."""
    open(path, "rb").close()  # a file that cannot be read must not look like a missing decoder
    try:
        import zstandard
        source = open(path, "rb", buffering=0)
        try:
            reader = zstandard.ZstdDecompressor().stream_reader(source, read_across_frames=True)
        except TypeError:  # older python-zstandard without read_across_frames
            reader = zstandard.ZstdDecompressor().stream_reader(source)
        return io.BufferedReader(reader)
    except Exception:
        pass
    try:
        from compression import zstd as _zstd  # Python 3.14+
        return _zstd.open(path, "rb")
    except Exception:
        pass
    exe = zstd_executable()
    if exe:
        try:
            proc = subprocess.Popen(
                [exe, "-dc", "--", path],
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
            )
            return _ZstdProcessStream(proc)
        except OSError:
            pass
    raise OSError("no zstd decoder available for %s (install the zstandard package or the zstd CLI)" % path)


def open_zstd_text(path: str):
    """Like ``open_zstd`` but yields text lines decoded as UTF-8 (invalid bytes dropped)."""
    return io.TextIOWrapper(open_zstd(path), encoding="utf-8", errors="ignore")
