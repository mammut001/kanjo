"""Trae CN: ``~/Library/Application Support/Trae CN/logs/<launch>/window*/renderer.log``."""

from __future__ import annotations

from typing import List, Optional, Tuple

from . import trae as _trae
from .base import Session

AGENT = "trae_cn"


def roots() -> List[str]:
    return _trae.roots(agent=AGENT)


def discover(dirs: Optional[List[str]] = None) -> List[Tuple[str, Optional[str]]]:
    return _trae.discover(dirs=dirs, agent=AGENT)


def parse_file(path: str, subagent_of: Optional[str] = None) -> Session:
    return _trae.parse_file(path, subagent_of=subagent_of, agent=AGENT)
