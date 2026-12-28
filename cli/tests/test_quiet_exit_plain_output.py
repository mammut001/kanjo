"""Ctrl+C exits quietly, and piped ``kanjo usage`` output carries no colour codes."""

from __future__ import annotations

import io
import os
import unittest
from unittest import mock

from kanjo import cli

USAGE_FIXTURE = os.path.join(os.path.dirname(__file__), "fixtures", "export_sample.json")


class _Terminal(io.StringIO):
    def isatty(self):
        return True


class KeyboardInterruptTest(unittest.TestCase):
    def _run(self, target, argv):
        out = io.StringIO()
        err = io.StringIO()
        with mock.patch(target, side_effect=KeyboardInterrupt), \
             mock.patch("sys.stdout", out), mock.patch("sys.stderr", err):
            try:
                code = cli.main(argv)
            except KeyboardInterrupt:
                # Reported as a failure, not as unittest's own interrupt.
                self.fail("Ctrl+C escaped cli.main()")
        return code, out.getvalue(), err.getvalue()

    def test_ctrl_c_during_export_ends_line_and_returns_130(self):
        code, out, err = self._run("kanjo.cli.cmd_export", ["export"])
        self.assertEqual(code, 130)
        self.assertEqual(err, "\n")
        self.assertEqual(out, "")

    def test_ctrl_c_during_one_shot_usage_returns_130(self):
        code, out, err = self._run("kanjo.tui.static.render_static_snapshot",
                                   ["usage", "--once", "--data", USAGE_FIXTURE])
        self.assertEqual(code, 130)
        # Other stderr lines (such as the fixed-timezone warning) may come first.
        self.assertTrue(err.endswith("\n"))
        self.assertNotIn("Traceback", err)


class UsageColourTest(unittest.TestCase):
    def _usage(self, stdout, *extra_args, env=None):
        """Run ``kanjo usage --once`` on the fixture with the given stdout and env overrides."""
        with mock.patch.dict(os.environ):
            os.environ.pop("NO_COLOR", None)
            os.environ.pop("FORCE_COLOR", None)
            for key, value in (env or {}).items():
                os.environ[key] = value
            with mock.patch("kanjo.winsupport.is_windows", return_value=False), \
                 mock.patch("sys.stdout", stdout):
                code = cli.main(["usage", "--once", "--no-cache", "--data", USAGE_FIXTURE, *extra_args])
        self.assertEqual(code, 0)
        return stdout.getvalue()

    def test_redirected_output_has_no_escape_codes(self):
        self.assertNotIn("\x1b[", self._usage(io.StringIO()))

    def test_force_color_keeps_colour_when_redirected(self):
        self.assertIn("\x1b[", self._usage(io.StringIO(), env={"FORCE_COLOR": "1"}))

    def test_force_color_empty_or_zero_does_not_keep_colour(self):
        for value in ("", "0"):
            with self.subTest(FORCE_COLOR=value):
                self.assertNotIn("\x1b[", self._usage(io.StringIO(), env={"FORCE_COLOR": value}))

    def test_no_color_wins_over_force_color(self):
        self.assertNotIn("\x1b[", self._usage(io.StringIO(), env={"FORCE_COLOR": "1", "NO_COLOR": "1"}))
        self.assertNotIn("\x1b[", self._usage(io.StringIO(), "--no-color", env={"FORCE_COLOR": "1"}))

    def test_terminal_output_is_still_coloured(self):
        self.assertIn("\x1b[", self._usage(_Terminal()))

    def test_terminal_no_color_is_still_respected(self):
        self.assertNotIn("\x1b[", self._usage(_Terminal(), "--no-color"))


if __name__ == "__main__":
    unittest.main()
