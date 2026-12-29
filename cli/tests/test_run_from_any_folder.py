"""`kanjo` runs in the user's project folders: files there must not replace Python's own modules."""

import os
import subprocess
import sys
import tempfile
import unittest

from kanjo.tui.term import _build_export_subprocess_args

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
INSTALLER = os.path.join(ROOT, "install.sh")


class RunFromAnyFolderTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.home = os.path.join(tmp.name, "home")
        self.project = os.path.join(tmp.name, "project")
        os.makedirs(self.home)
        os.makedirs(os.path.join(self.project, "kanjo"))
        for name in ("token.py", "string.py", "kanjo/__init__.py"):
            with open(os.path.join(self.project, name), "w") as handle:
                handle.write("raise SystemExit('loaded from the project')\n")
        self.env = dict(os.environ, HOME=self.home, KANJO_NO_NETWORK="1", KANJO_DATA_DIR=os.path.join(tmp.name, "data"),
                        KANJO_CACHE_DIR=os.path.join(tmp.name, "cache"), KANJO_CONFIG_DIR=os.path.join(tmp.name, "config"))
        self.env.pop("PYTHONPATH", None)

    def run_there(self, command, env):
        return subprocess.run(command, cwd=self.project, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                              universal_newlines=True)

    @unittest.skipIf(os.name == "nt" or not os.path.isfile(INSTALLER), "install.sh is for macOS and Linux")
    def test_installed_launcher(self):
        done = subprocess.run(["bash", INSTALLER], env=self.env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        self.assertEqual(done.returncode, 0, done.stdout)
        launcher = os.path.join(self.home, ".local", "bin", "kanjo")
        result = self.run_there([launcher, "--version"], self.env)
        self.assertEqual((result.returncode, result.stdout[:6]), (0, "kanjo "), result.stdout)
        # Paths on the command line still belong to the folder the user is in.
        result = self.run_there([launcher, "export", "--compact", "-o", "out.json"], self.env)
        self.assertEqual(result.returncode, 0, result.stdout)
        self.assertTrue(os.path.isfile(os.path.join(self.project, "out.json")))

    def test_export_started_by_the_terminal_ui(self):
        out = os.path.join(self.home, "out.json")
        command, env = _build_export_subprocess_args(out_path=out, tmpdir=self.home)
        env.update({k: v for k, v in self.env.items() if k.startswith("KANJO_")}, HOME=self.home)
        result = self.run_there(command, env)
        self.assertEqual(result.returncode, 0, result.stdout)
        self.assertTrue(os.path.isfile(out))


if __name__ == "__main__":
    unittest.main()
