"""A full disk, a folder that cannot be written or Ctrl+C end a command without a traceback."""
import contextlib
import errno
import io
import json
import os
import tempfile
import unittest
from unittest import mock

from kanjo import cli


class PlainWriteErrorsTest(unittest.TestCase):
    def _run(self, error):
        err = io.StringIO()
        with mock.patch.object(cli, "build_export", side_effect=error), contextlib.redirect_stderr(err):
            code = cli.main(["export", "--no-cache"])
        return code, err.getvalue()

    def test_full_disk_is_one_line_and_a_failure(self):
        code, err = self._run(OSError(errno.ENOSPC, "No space left on device", "/x/ledger.json"))
        self.assertEqual(code, 1)
        self.assertEqual(len(err.splitlines()), 1)
        self.assertIn("No space left on device", err)
        self.assertIn("ledger.json", err)

    def test_data_folder_that_is_a_file(self):
        with tempfile.TemporaryDirectory() as tmp:
            blocked = os.path.join(tmp, "file")
            with open(blocked, "w", encoding="utf-8") as handle:
                handle.write("x")
            logs = os.path.join(tmp, "logs", "-p")
            os.makedirs(logs)
            with open(os.path.join(logs, "s.jsonl"), "w", encoding="utf-8") as handle:
                json.dump({"type": "assistant", "sessionId": "s", "cwd": "/p", "requestId": "r",
                           "timestamp": "2026-12-01T10:00:00Z",
                           "message": {"id": "m", "role": "assistant", "model": "claude-opus-4-8",
                                       "usage": {"input_tokens": 5, "output_tokens": 10}}}, handle)
            err = io.StringIO()
            env = {"KANJO_DATA_DIR": blocked, "KANJO_CLAUDE_DIR": os.path.dirname(logs)}
            with mock.patch.dict(os.environ, env), \
                    contextlib.redirect_stderr(err), contextlib.redirect_stdout(io.StringIO()):
                code = cli.main(["export", "--no-cache"])
            self.assertEqual(code, 1)
            self.assertNotIn("Traceback", err.getvalue())

    def test_other_errors_still_show_where_they_came_from(self):
        with self.assertRaises(OSError):
            self._run(OSError(errno.EIO, "Input/output error"))

    def test_ctrl_c(self):
        self.assertEqual(self._run(KeyboardInterrupt()), (130, "\n"))  # ends the line the ^C left open


if __name__ == "__main__":
    unittest.main()
