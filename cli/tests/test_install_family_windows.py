"""Regression tests for scripts/install-family-windows.ps1 on Windows PowerShell 5.1.

The installer is run for real, with every system-touching cmdlet and native
command replaced by a logging stub. A fake python.cmd stands in for the CLI and
writes to stderr, the way kanjo does when it warns (for example about a fixed
time-zone offset). Nothing is registered, stored or downloaded: the profile,
install dir and credential store all live in a temporary directory.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
INSTALLER = HERE.parent.parent / "scripts" / "install-family-windows.ps1"

RUNNER = r"""
param([string]$Script)
$log = $env:AUDIT_CALL_LOG
function Write-AuditCall { param([string]$Name, $Items)
    Add-Content -Path $log -Value ("$Name :: " + (($Items | ForEach-Object { "$_" }) -join " | "))
}
function Register-ScheduledTask { Write-AuditCall "Register-ScheduledTask" $args }
function Unregister-ScheduledTask { Write-AuditCall "Unregister-ScheduledTask" $args }
function New-ScheduledTaskAction { Write-AuditCall "New-ScheduledTaskAction" $args; [pscustomobject]@{} }
function New-ScheduledTaskTrigger { Write-AuditCall "New-ScheduledTaskTrigger" $args; [pscustomobject]@{} }
function New-ScheduledTaskSettingsSet { Write-AuditCall "New-ScheduledTaskSettingsSet" $args; [pscustomobject]@{} }
Set-Item -Path "Function:\schtasks.exe" -Value { Write-AuditCall "schtasks.exe" $args; $global:LASTEXITCODE = 0 }
Set-Item -Path "Function:\cmdkey" -Value { Write-AuditCall "cmdkey" $args; $global:LASTEXITCODE = 0 }
& $Script -Server "http://127.0.0.1:9" -CliZip $env:AUDIT_CLI_ZIP -PythonExe $env:AUDIT_FAKE_PY -NoPrompt
"EXIT=$LASTEXITCODE"
"""

FAKE_PYTHON = r"""@echo off
echo kanjo: warning: using a fixed timezone offset 1>&2
if "%~1"=="-c" exit /b 0
if "%~3"=="family-token" if "%~4"=="status" (
  if "%AUDIT_TOKEN_STATE%"=="set" (echo set) else (echo not set)
  exit /b 0
)
if "%~3"=="family-token" if "%~4"=="set" (
  more >nul
  echo token set
  exit /b 0
)
if "%~3"=="report-family" (
  if "%AUDIT_REPORT_MODE%"=="error" (
    echo {"status": "error", "message": "server refused"}
    exit /b 1
  )
  echo {"status": "sent", "received_at": "2026-11-09T19:00:00Z"}
  exit /b 0
)
exit /b 0
"""


@unittest.skipUnless(sys.platform == "win32", "Windows PowerShell only")
class InstallFamilyWindowsTest(unittest.TestCase):
    def setUp(self):
        self.powershell = shutil.which("powershell.exe") or shutil.which("powershell")
        if not self.powershell or not INSTALLER.exists():
            self.skipTest("powershell or installer script not available")
        self.tmp = Path(tempfile.mkdtemp(prefix="kanjo-install-test-"))
        self.fake_python = self.tmp / "fakepy" / "python.cmd"
        self.fake_python.parent.mkdir()
        self.fake_python.write_text(FAKE_PYTHON, encoding="ascii")
        self.runner = self.tmp / "runner.ps1"
        self.runner.write_text(RUNNER, encoding="utf-8")
        self.cli_zip = self.tmp / "kanjo-cli.zip"
        with zipfile.ZipFile(self.cli_zip, "w") as zf:
            zf.writestr("kanjo/__init__.py", "")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def _run(self, token_state: str, report_mode: str = "sent"):
        env = dict(os.environ)
        profile = str(self.tmp / "profile")
        for key in ("HOME", "USERPROFILE"):
            env[key] = profile
        env["APPDATA"] = str(self.tmp / "appdata")
        env["LOCALAPPDATA"] = str(self.tmp / "localappdata")
        env["KANJO_NO_NETWORK"] = "1"
        env["AUDIT_CALL_LOG"] = str(self.tmp / "calls.log")
        env["AUDIT_TOKEN_STATE"] = token_state
        env["AUDIT_REPORT_MODE"] = report_mode
        env["AUDIT_CLI_ZIP"] = str(self.cli_zip)
        env["AUDIT_FAKE_PY"] = str(self.fake_python)
        env.pop("PYTHONPATH", None)
        proc = subprocess.run(
            [self.powershell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(self.runner),
             "-Script", str(INSTALLER)],
            capture_output=True, timeout=240, env=env,
        )
        out = proc.stdout.decode("utf-8", "replace")
        calls = (self.tmp / "calls.log").read_text(encoding="utf-8", errors="replace") \
            if (self.tmp / "calls.log").exists() else ""
        return out, calls

    def test_existing_token_is_detected_when_status_probe_writes_stderr(self):
        # Before the fix the status probe's stderr line threw inside try{}, so the
        # installer believed no token existed and asked for one again.
        out, _ = self._run(token_state="set")
        self.assertIn("already exists", out)
        self.assertNotIn("python -m kanjo family-token set", out)

    def test_successful_first_report_is_not_flagged_when_child_writes_stderr(self):
        out, _ = self._run(token_state="not set", report_mode="sent")
        self.assertIn("Installation completed successfully", out)
        self.assertNotIn("did not succeed", out)

    def test_failed_first_report_is_not_reported_as_full_success(self):
        out, calls = self._run(token_state="not set", report_mode="error")
        self.assertIn("did not succeed", out)
        self.assertIn("Installed, but the first report", out)
        self.assertNotIn("Installation completed successfully", out)
        # The scheduled task is still registered; the report failure is not fatal.
        self.assertIn("Register-ScheduledTask", calls)


if __name__ == "__main__":
    unittest.main()
