"""Claude Code calls that never become messages.

Only the replies of a conversation (and of its sub-agents) are written as
``assistant`` lines. The small-model calls behind web fetch and search, context
compaction and similar requests leave no message; their usage shows up only in
the ``cost-state`` line Claude Code appends to the session log, as running totals
per model since the process started (``startTime``), restored on resume.

For each snapshot the side usage is::

    (this snapshot - previous snapshot) - messages logged in between

and becomes one synthetic message. Where the numbers cannot be trusted the
result errs low: an inherited total with no known baseline is only used as the
baseline for later snapshots, and nothing is added when a sub-agent log cannot
be read.
"""

from __future__ import annotations

import json
import os
from typing import Callable, Dict, Iterable, List, Optional, Tuple

from .. import winsupport
from ..pricing import LONG_PROMPT_TIERS
from .base import Message

_FIELDS = ("inputTokens", "outputTokens", "cacheReadInputTokens", "cacheCreationInputTokens",
           "cacheCreationEphemeral1hInputTokens")
_IN, _OUT, _CR, _CW, _CW1 = range(5)
# How far a process may start after / before the lines it wrote.
_START_SLACK = 60.0
_INHERITED_AFTER = 300.0
_SIBLING_TAIL = 256 * 1024

Usage = Dict[str, List[int]]


class Snapshot:
    """One ``cost-state`` line: ``at`` is the latest log time written before it."""

    def __init__(self, at: float, start: float, usage: Usage):
        self.at = at
        self.start = start
        self.usage = usage


def _base_model(name: str) -> str:
    """``claude-opus-5-5[1m]`` -> ``claude-opus-5-5``."""
    return name.split("[", 1)[0].strip()


def _standard(name: str) -> str:
    """Drops the ``-fast`` mark the parser adds: totals are kept per model, not per speed."""
    return name[:-len("-fast")] if name.endswith("-fast") else name


def _model_key(name: str) -> str:
    return _standard(_base_model(name)).lower().replace(".", "-")


def read_snapshot(raw: bytes, at: Optional[float]) -> Optional[Snapshot]:
    if at is None:
        return None
    try:
        obj = json.loads(raw)
        if obj.get("type") != "cost-state":
            return None
        start = float(obj["startTime"]) / 1000.0
        usage: Usage = {}
        for model, row in obj["modelUsage"].items():
            values = [max(0, int(row.get(field) or 0)) for field in _FIELDS]
            total = usage.setdefault(_base_model(model), [0] * len(_FIELDS))
            for index, value in enumerate(values):
                total[index] += value
    except (ValueError, TypeError, KeyError, AttributeError, OverflowError):
        return None
    return Snapshot(at, start, usage)


def _not_above(small: Usage, big: Usage) -> bool:
    return all(model in big and all(a <= b for a, b in zip(values, big[model]))
               for model, values in small.items())


def _sum(usage: Usage) -> int:
    return sum(sum(values[:_CW1]) for values in usage.values())


def _sibling_snapshots(path: str) -> List[Tuple[str, Snapshot]]:
    """The snapshots near the end of the other logs beside ``path``, with their file names."""
    found: List[Tuple[str, Snapshot]] = []
    folder = os.path.dirname(path)
    try:
        names = os.listdir(winsupport.extended_path(folder) if os.name == "nt" else folder)
    except OSError:
        return found
    for name in names:
        if name == os.path.basename(path) or name.startswith(".") or not name.endswith(".jsonl"):
            continue
        other = os.path.join(folder, name)
        try:
            with open(winsupport.openable_path(other), "rb") as handle:
                handle.seek(0, os.SEEK_END)
                handle.seek(max(0, handle.tell() - _SIBLING_TAIL))
                lines = handle.read().split(b"\n")
        except OSError as exc:
            winsupport.note_unread(other, exc)
            continue
        for raw in lines:
            if b'"cost-state"' not in raw:
                continue
            snapshot = read_snapshot(raw, 0.0)
            if snapshot is not None:
                found.append((name, snapshot))
    return found


def _sibling_baseline(path: str, snapshot: Snapshot,
                      siblings: List[Tuple[str, Snapshot]]) -> Optional[Snapshot]:
    """The furthest total another log of the same process reached without passing
    ``snapshot``: that much is already counted there."""
    best: Optional[Snapshot] = None
    for name, found in siblings:
        if abs(found.start - snapshot.start) > 0.001 or not _not_above(found.usage, snapshot.usage):
            continue
        # Two identical copies must not erase each other: only one side yields.
        if _sum(found.usage) == _sum(snapshot.usage) and name > os.path.basename(path):
            continue
        if best is None or _sum(found.usage) > _sum(best.usage):
            best = found
    return best

def _sub_agent_logs(path: str) -> List[str]:
    folder = os.path.join(os.path.splitext(path)[0], "subagents")
    walk_root = winsupport.extended_path(folder) if os.name == "nt" else folder
    found = []
    for dirpath, _dirnames, filenames in os.walk(walk_root):
        # Spelled as claude.discover() does, so that both find the same cache entry.
        inside = folder if dirpath == walk_root else os.path.join(folder, os.path.relpath(dirpath, walk_root))
        for name in filenames:
            if name.endswith(".jsonl") and name.startswith("agent-"):
                found.append(os.path.join(inside, name))
    return sorted(found)


def _prompt_limit(model: str) -> Optional[int]:
    """Largest prompt that still bills at the base rate, for tiered models."""
    key = _model_key(model)
    for model_id, tier in LONG_PROMPT_TIERS.items():
        if key.startswith(model_id.split("/", 1)[-1].replace(".", "-")):
            return tier[0]
    return None


def _split(values: List[int], limit: Optional[int]) -> Iterable[List[int]]:
    """A summed total covers many requests; keep each piece's prompt under the
    long-prompt threshold so it is not priced as one oversized request."""
    prompt = values[_IN] + values[_CR] + values[_CW]
    pieces = 1 if not limit else max(1, -(-prompt // limit))
    for index in range(pieces):
        yield [value * (index + 1) // pieces - value * index // pieces for value in values]


def side_messages(path: str, snapshots: List[Snapshot], messages: List[Message],
                  first_time: Optional[float],
                  parse_sub_agent: Callable[[str], List[Message]]) -> List[Message]:
    """Synthetic messages for the usage in ``snapshots`` that no message covers."""
    if not snapshots or first_time is None:
        return []
    logged: Dict[object, Message] = {}
    for message in messages:
        logged[message.key or id(message)] = message
    sub_path = path
    try:
        for sub_path in _sub_agent_logs(path):
            for message in parse_sub_agent(winsupport.openable_path(sub_path)):
                logged[message.key or id(message)] = message
    except Exception as exc:
        winsupport.note_unread(sub_path, exc)
        return []

    out: List[Message] = []
    previous: Optional[Snapshot] = None
    first = snapshots[0]
    siblings = _sibling_snapshots(path)
    baseline = _sibling_baseline(path, first, siblings)
    if baseline is not None:
        # The sibling's time is unknown from its tail; count only messages of this file's run.
        # The window below excludes its start; a message on the first line is in it.
        previous = Snapshot(first_time - 0.001, first.start, baseline.usage)
    elif first.start < first_time - _INHERITED_AFTER:
        # Restored totals from a log that is gone: unknown how much was counted.
        previous = first
        snapshots = snapshots[1:]

    for snapshot in snapshots:
        # A forked session's process may have gone on in the other log meanwhile.
        other = _sibling_baseline(path, snapshot, siblings)
        if (other is not None and previous is not None and _sum(other.usage) > _sum(previous.usage)
                and _not_above(previous.usage, other.usage)):
            previous = Snapshot(previous.at, previous.start, other.usage)
        restarted = previous is None or not _not_above(previous.usage, snapshot.usage)
        base: Usage = {} if restarted else previous.usage
        since = snapshot.start - _START_SLACK if restarted else previous.at
        covered: Dict[str, List[int]] = {}
        spelling: Dict[str, str] = {}
        anchor: Optional[Message] = None
        for message in logged.values():
            spelling.setdefault(_model_key(message.model), _standard(message.model))
            if message.ts <= snapshot.at and (anchor is None or message.ts > anchor.ts):
                anchor = message
            if not since < message.ts <= snapshot.at:
                continue
            total = covered.setdefault(_model_key(message.model), [0] * len(_FIELDS))
            for index, value in enumerate((message.input, message.output, message.cache_read,
                                           message.cache_write, message.cache_write_1h)):
                total[index] += value
        for model, now in sorted(snapshot.usage.items()):
            before = base.get(model) or [0] * len(_FIELDS)
            done = covered.get(_model_key(model)) or [0] * len(_FIELDS)
            side = [max(0, n - b - d) for n, b, d in zip(now, before, done)]
            side[_CW1] = min(side[_CW1], side[_CW])
            if not any(side):
                continue
            name = spelling.get(_model_key(model), model)
            # Keyed by the totals, so a copied snapshot line is counted once.
            stem = "claude:side:%d:%s:%s" % (round(snapshot.start * 1000), model,
                                             ":".join(str(v) for v in now[:_CW1]))
            for index, piece in enumerate(_split(side, _prompt_limit(name))):
                out.append(Message(
                    ts=snapshot.at, model=name,
                    input=piece[_IN], output=piece[_OUT], cache_read=piece[_CR],
                    cache_write=piece[_CW], cache_write_1h=min(piece[_CW1], piece[_CW]),
                    cwd=anchor.cwd if anchor else None,
                    branch=anchor.branch if anchor else None,
                    key="%s:%d" % (stem, index),
                ))
        previous = snapshot
    return out
