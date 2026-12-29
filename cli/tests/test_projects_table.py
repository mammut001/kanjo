"""`kanjo projects`: the table must fit a terminal and line up."""

import contextlib
import io
import unittest
from types import SimpleNamespace
from unittest import mock

from kanjo import cli
from kanjo.tui.render import str_width


def project(name, **agents):
    return {"name": name, "path_missing": False, "cost": sum(agents.values()), "sessions": 1, "last_active": "2026-12-01",
            "by_agent": [{"agent": agent, "cost": cost} for agent, cost in agents.items()]}


class ProjectsTableTests(unittest.TestCase):
    def lines(self, projects, **args):
        empty = {"cost": 0.0, "sessions": 0, "last_active": None}
        doc = {"projects": projects, "totals": empty,
               "buckets": {"unattributed": empty, "excluded": empty, "parse_failed": {"sessions": 0}}}
        out = io.StringIO()
        with mock.patch.multiple(cli, _config=mock.DEFAULT, refresh_if_due=mock.DEFAULT, _cache=mock.DEFAULT,
                                 build_export=lambda **kw: doc, check_invariants=lambda doc: []), \
                contextlib.redirect_stdout(out):
            self.assertEqual(cli.cmd_projects(SimpleNamespace(**dict({"no_cache": True, "all": False, "limit": 25}, **args))), 0)
        return out.getvalue().split("\n\n")[0].splitlines()

    def test_only_agents_in_use_get_a_column(self):
        projects = [project("a", codex=1.0), project("b", claude=2.0), project("c", grok=3.0)]
        self.assertTrue(self.lines(projects)[0].endswith("Claude Code  Codex CLI  Grok CLI"))
        self.assertTrue(self.lines(projects, limit=2)[0].endswith("Claude Code  Codex CLI"))
        self.assertTrue(self.lines([])[0].endswith("Last active"))

    def test_wide_characters_line_up(self):
        lines = self.lines([project("账本项目", claude=1.0), project("ledger", claude=20.0)])
        self.assertEqual({str_width(line) for line in lines[:4]}, {str_width(lines[1])})


if __name__ == "__main__":
    unittest.main()
