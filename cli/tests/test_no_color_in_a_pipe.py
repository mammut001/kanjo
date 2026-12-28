"""`kanjo usage` prints colour codes to a terminal only, or when FORCE_COLOR asks for them."""
import os
import subprocess
import sys
import tempfile
import unittest

CLI = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SAMPLE = os.path.join(CLI, "tests", "fixtures", "export_sample.json")


class NoColorInAPipeTest(unittest.TestCase):
    def _output(self, *args, **extra):
        env = {k: v for k, v in os.environ.items() if k not in ("NO_COLOR", "FORCE_COLOR")}
        with tempfile.TemporaryDirectory() as tmp:
            env.update(extra, KANJO_NO_NETWORK="1", KANJO_DATA_DIR=tmp, KANJO_CACHE_DIR=tmp, KANJO_CONFIG_DIR=tmp,
                       PYTHONIOENCODING="utf-8")
            out = subprocess.run([sys.executable, "-m", "kanjo", "usage", "--data", SAMPLE] + list(args),
                                 cwd=CLI, env=env, check=True, stdout=subprocess.PIPE).stdout
        self.assertIn(b"Kanjo", out)
        return b"\x1b[" in out

    def test_colour_codes(self):
        self.assertFalse(self._output())
        self.assertFalse(self._output("--once"))
        self.assertTrue(self._output(FORCE_COLOR="1"))
        self.assertFalse(self._output(FORCE_COLOR="0"))
        self.assertFalse(self._output(FORCE_COLOR="1", NO_COLOR="1"))
        self.assertFalse(self._output("--no-color", FORCE_COLOR="1"))


if __name__ == "__main__":
    unittest.main()
