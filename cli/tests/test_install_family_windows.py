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
param([string]$Script, [switch]$Uninstall)
$log = $env:AUDIT_CALL_LOG
function Write-AuditCall { param([string]$Name, $Items)
    Add-Content -Path $log -Value ("$Name :: " + (($Items | ForEach-Object { "$_" }) -join " | "))
}
# AUDIT_TASK_MISSING=1 makes the task-removal stubs behave as if no task exists.
function Register-ScheduledTask { Write-AuditCall "Register-ScheduledTask" $args }
function Unregister-ScheduledTask { Write-AuditCall "Unregister-ScheduledTask" $args; if ($env:AUDIT_TASK_MISSING -eq "1") { throw "No MSFT_ScheduledTask objects found" } }
function New-ScheduledTaskAction { Write-AuditCall "New-ScheduledTaskAction" $args; [pscustomobject]@{} }
function New-ScheduledTaskTrigger { Write-AuditCall "New-ScheduledTaskTrigger" $args; [pscustomobject]@{} }
function New-ScheduledTaskSettingsSet { Write-AuditCall "New-ScheduledTaskSettingsSet" $args; [pscustomobject]@{} }
Set-Item -Path "Function:\schtasks.exe" -Value { Write-AuditCall "schtasks.exe" $args; $global:LASTEXITCODE = $(if ($env:AUDIT_TASK_MISSING -eq "1") { 1 } else { 0 }) }
Set-Item -Path "Function:\cmdkey" -Value { Write-AuditCall "cmdkey" $args; $global:LASTEXITCODE = 0 }
# AUDIT_INTERACTIVE=1 runs the prompts; the only prompt answered with a value is the token.
function Read-Host {
    param([string]$Prompt, [switch]$AsSecureString)
    Write-AuditCall "Read-Host" @($Prompt)
    if ($Prompt -match "Paste Family Report Token") {
        # Built with .NET only: ConvertTo-SecureString needs a module that Windows
        # PowerShell cannot load when it inherits PowerShell 7's PSModulePath (as on CI).
        $secure = New-Object System.Security.SecureString
        foreach ($c in "audit-test-token".ToCharArray()) { $secure.AppendChar($c) }
        return $secure
    }
    return ""
}
$promptArgs = @{}
if ($env:AUDIT_INTERACTIVE -ne "1") { $promptArgs["NoPrompt"] = $true }
if ($Uninstall) {
    & $Script -Uninstall -PythonExe $env:AUDIT_FAKE_PY @promptArgs
} else {
    & $Script -Server "http://127.0.0.1:9" -CliZip $env:AUDIT_CLI_ZIP -PythonExe $env:AUDIT_FAKE_PY @promptArgs
}
"EXIT=$LASTEXITCODE"
"""

FAKE_PYTHON = r"""@echo off
echo kanjo: warning: using a fixed timezone offset 1>&2
if "%~1"=="-c" exit /b 0
if "%~3"=="family-token" if "%~4"=="status" (
  if "%AUDIT_TOKEN_STATE%"=="set" (echo set) else (echo not set)
  exit /b 0
)
REM Error branches are flat: "exit /b 1" nested inside two if-blocks is ignored by cmd.exe,
REM which would make this stub exit 0 on failure.
if "%~3"=="family-token" if "%~4"=="set" if "%AUDIT_SET_MODE%"=="error" (
  more >nul
  echo kanjo: failed to save token to Windows Credential Manager 1>&2
  exit /b 1
)
if "%~3"=="family-token" if "%~4"=="set" (
  more >nul
  echo token set
  exit /b 0
)
if "%~3"=="family-token" if "%~4"=="clear" if "%AUDIT_CLEAR_MODE%"=="error" (
  echo kanjo: failed to delete token 1>&2
  exit /b 1
)
if "%~3"=="family-token" if "%~4"=="clear" (
  echo token cleared
  exit /b 0
)
if "%~3"=="report-family" if "%AUDIT_REPORT_MODE%"=="error" (
  echo {"status": "error", "message": "server refused"}
  exit /b 1
)
if "%~3"=="report-family" (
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

    def _run(self, token_state: str, report_mode: str = "sent", set_mode: str = "ok",
             clear_mode: str = "ok", task_missing: bool = False, uninstall: bool = False,
             interactive: bool = False):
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
        env["AUDIT_SET_MODE"] = set_mode
        env["AUDIT_CLEAR_MODE"] = clear_mode
        env["AUDIT_TASK_MISSING"] = "1" if task_missing else "0"
        env["AUDIT_INTERACTIVE"] = "1" if interactive else "0"
        env["AUDIT_CLI_ZIP"] = str(self.cli_zip)
        env["AUDIT_FAKE_PY"] = str(self.fake_python)
        env.pop("PYTHONPATH", None)
        # Let powershell.exe build its own module path (names are case-insensitive).
        for key in [k for k in env if k.upper() == "PSMODULEPATH"]:
            del env[key]
        args = [self.powershell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(self.runner),
                "-Script", str(INSTALLER)]
        if uninstall:
            args.append("-Uninstall")
        if uninstall:
            # A real uninstall finds the CLI that a previous install deployed; the kanjo
            # family-token clear step only runs when that directory is present.
            (self.tmp / "localappdata" / "KanjoFamily" / "cli").mkdir(parents=True, exist_ok=True)
        proc = subprocess.run(args, capture_output=True, timeout=240, env=env)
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

    def test_failed_token_save_is_not_reported_as_saved_or_complete(self):
        # kanjo family-token set exits 1 (credential write refused). The installer must
        # not print the "Saved" line, must not skip the report silently, and must not
        # finish with the success banner.
        out, _ = self._run(token_state="not set", set_mode="error", interactive=True)
        self.assertNotIn("Saved to Credential Manager", out)
        self.assertIn("token was not saved", out)
        self.assertNotIn("Installation completed successfully", out)
        self.assertIn("Installed, but the report token was not saved", out)

    def test_successful_token_save_is_reported_as_saved(self):
        out, _ = self._run(token_state="not set", set_mode="ok", interactive=True)
        self.assertIn("Saved to Credential Manager", out)
        self.assertIn("Installation completed successfully", out)

    def test_failed_credential_clear_is_not_reported_as_cleared_on_uninstall(self):
        out, _ = self._run(token_state="set", clear_mode="error", uninstall=True)
        self.assertNotIn("Credential cleared", out)
        self.assertIn("Credential not cleared", out)

    def test_missing_scheduled_task_is_not_reported_as_removed_on_uninstall(self):
        out, _ = self._run(token_state="not set", task_missing=True, uninstall=True)
        self.assertNotIn("Scheduled task removed", out)
        self.assertIn("Scheduled task not removed", out)

    def test_clean_uninstall_reports_removed_and_cleared(self):
        out, _ = self._run(token_state="set", uninstall=True)
        self.assertIn("Scheduled task removed", out)
        self.assertIn("Credential cleared", out)


if __name__ == "__main__":
    unittest.main()
