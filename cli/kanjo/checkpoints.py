"""Where reading of a growing log stopped, so that the next run can go on from there.

An agent appends to the log of its running session all the time, and such a log can be tens
of megabytes. The parse cache cannot help: the file has changed, so all of it would be read
again on every refresh. A checkpoint keeps what the parser knew after a prefix of the file.
The next run checksums that prefix and, only when not one byte of it changed, restores the
parser and reads the rest. In every other case the whole file is read as before, so a
checkpoint can make a run faster but never change its result.

Checkpoints live beside the parse cache (``log-state-v<N>-<hash>.json``: a checksum on the first
line, so that a damaged file is never believed, then JSON) and hold the same kind of data:
numbers, ids and paths, no conversation text other than the short session title.
"""

from __future__ import annotations

import hashlib
import json
import os
import tempfile
import zlib
from typing import BinaryIO, Callable, Iterator, Optional

# Smaller logs are read in a few hundredths of a second.
MIN_SIZE = 4 * 1024 * 1024
# A checkpoint is written again only once this much was added since.
STEP = 4 * 1024 * 1024
# Logs growing at the same time that keep one.
KEEP = 8
_CHUNK = 1024 * 1024


class Mark:
    """One reading of one log. ``state`` is what the parser knew at the checkpoint, or None
    when the file has to be read from the start."""

    def __init__(self, handle: BinaryIO, size: int, saved: Optional[dict], write: Callable[[dict], None]):
        self._handle = handle
        self._write = write
        self._offset = self._sum = 0
        self._save = True
        self.state = None
        if saved is not None and self._same_prefix(saved):
            self.state = saved["state"]
            self._save = size - self._offset >= STEP
        else:
            self.restart()

    def _same_prefix(self, saved: dict) -> bool:
        left = saved["offset"]
        while left > 0:
            chunk = self._handle.read(min(_CHUNK, left))
            if not chunk:
                return False
            self._sum = zlib.crc32(chunk, self._sum)
            left -= len(chunk)
        self._offset = saved["offset"]
        return self._sum == saved["sum"]

    def restart(self) -> None:
        """Back to the start of the file."""
        self._handle.seek(0)
        self._offset = self._sum = 0
        self._save = True
        self.state = None

    def lines(self, state: Callable[[], object]) -> Iterator[bytes]:
        """The lines after the checkpoint. ``state()`` is asked for once, after the last
        complete line: a line that is still being written is not part of a checkpoint."""
        if not self._save:
            yield from self._handle
            return
        complete = True
        for raw in self._handle:
            if complete:
                if raw.endswith(b"\n"):
                    self._offset += len(raw)
                    self._sum = zlib.crc32(raw, self._sum)
                else:
                    complete = False
                    self._write({"offset": self._offset, "sum": self._sum, "state": state()})
            yield raw
        if complete:
            self._write({"offset": self._offset, "sum": self._sum, "state": state()})


class Checkpoints:
    """The checkpoints of one cache directory. ``version`` is the parse cache's: whatever makes
    cached sessions stale makes a checkpoint stale too."""

    def __init__(self, directory: str, version: int, growing: Callable[[str, str, Optional[str]], bool]):
        self.dir = directory
        self._prefix = "log-state-v%d-" % version
        # Only a log that was read before and changed since is worth a checkpoint.
        self._growing = growing

    def open(self, agent: str, path: str, parent: Optional[str], handle: BinaryIO) -> Optional[Mark]:
        """How to read ``handle``; None to simply read it."""
        try:
            size = os.fstat(handle.fileno()).st_size
        except OSError:
            return None
        if size < MIN_SIZE or not self._growing(agent, path, parent):
            return None
        key = "\0".join((agent, path, parent or ""))
        name = self._prefix + hashlib.sha256(key.encode("utf-8", "surrogatepass")).hexdigest()[:24] + ".json"
        target = os.path.join(self.dir, name)
        return Mark(handle, size, self._load(target, key), lambda saved: self._save(target, dict(saved, key=key)))

    @staticmethod
    def _load(target: str, key: str) -> Optional[dict]:
        try:
            with open(target, "rb") as handle:
                check, _, body = handle.read().partition(b"\n")
            if int(check, 16) != zlib.crc32(body):
                return None
            saved = json.loads(body)
        except (OSError, ValueError):
            return None
        if (isinstance(saved, dict) and saved.get("key") == key and isinstance(saved.get("offset"), int)
                and saved["offset"] > 0 and isinstance(saved.get("sum"), int) and saved.get("state")):
            return saved
        return None

    def _save(self, target: str, saved: dict) -> None:
        tmp = None
        try:
            fd, tmp = tempfile.mkstemp(prefix=".log-state-", dir=self.dir)
            with os.fdopen(fd, "wb") as handle:
                body = json.dumps(saved, separators=(",", ":")).encode("ascii")  # dump() is far slower
                handle.write(b"%08x\n" % zlib.crc32(body) + body)
            os.replace(tmp, target)
            tmp = None
            self._drop_old()
        except (OSError, TypeError, ValueError):
            pass  # without a checkpoint the next run only takes longer
        finally:
            if tmp is not None:
                try:
                    os.unlink(tmp)
                except OSError:
                    pass

    def _drop_old(self) -> None:
        found = []
        for name in os.listdir(self.dir):
            if name.startswith("log-state-") and name.endswith(".json"):
                path = os.path.join(self.dir, name)
                try:
                    found.append((name.startswith(self._prefix), os.path.getmtime(path), path))
                except OSError:
                    continue
        found.sort(reverse=True)
        for index, (current, _, path) in enumerate(found):
            if index >= KEEP or not current:
                try:
                    os.unlink(path)
                except OSError:
                    pass
