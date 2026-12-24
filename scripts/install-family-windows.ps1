# PowerShell 5.1 compatible installer for Kanjo Family Reporter on Windows (no admin rights required)
[CmdletBinding()]
param(
    [string]$Server = "",
    [string]$Agents = "",
    [switch]$Uninstall,
    [string]$Version = "latest",
    [switch]$SkipReport,
    [string]$PythonExe = "",
    [string]$CliZip = "",
    [switch]$NoSchedule,
    [switch]$NoPrompt
)

# Set strict mode and error preferences
$ErrorActionPreference = "Stop"

# Windows PowerShell 5.1 turns every stderr line of a native command into an error
# record, and with "Stop" that throws even when the command exits 0 (and 2>$null does
# not prevent it). Run native calls through this so only their exit code decides.
function Invoke-NativeQuiet {
    param([scriptblock]$Command)
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & $Command
    } finally {
        $ErrorActionPreference = $previousPreference
    }
}

# Top notice about company IT policy (Chinese + English)
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "Kanjo 家庭用量上报安装程序 / Kanjo Family Usage Reporter Setup" -ForegroundColor Cyan
Write-Host "注意：在公司电脑上运行脚本并向外部服务器上报用量可能违反公司 IT 规定。" -ForegroundColor Yellow
Write-Host "请确认符合公司策略后再继续。" -ForegroundColor Yellow
Write-Host "Notice: Running scripts and reporting usage on corporate computers" -ForegroundColor Yellow
Write-Host "may violate company IT policies. Please verify compliance before proceeding." -ForegroundColor Yellow
Write-Host "============================================================" -ForegroundColor Cyan

# Check execution policy early if possible
try {
    $execPolicy = Get-ExecutionPolicy
    if ($execPolicy -eq "Restricted" -or $execPolicy -eq "AllSigned") {
        Write-Warning "PowerShell 执行策略受限 (Current ExecutionPolicy is $execPolicy)."
        Write-Warning "如遇权限错误，请使用: powershell -ExecutionPolicy Bypass -NoProfile -File ... 运行本脚本。"
    }
} catch {
    # Non-fatal
}

$InstallDir = Join-Path $env:LOCALAPPDATA "KanjoFamily"
$CliDir = Join-Path $InstallDir "cli"
$PythonDir = Join-Path $InstallDir "python"
$TaskName = "Kanjo 家庭上报"
$Interactive = [Environment]::UserInteractive -and -not $NoPrompt

# -----------------------------------------------------------------------------
# Uninstall Mode
# -----------------------------------------------------------------------------
if ($Uninstall) {
    Write-Host "`n正在卸载 Kanjo 家庭上报 / Uninstalling Kanjo Family Reporter..." -ForegroundColor Cyan

    # 1. Remove scheduled task. Unregister throws and schtasks exits non-zero when the task
    # does not exist; only a success from one of them counts as removed.
    $taskRemoved = $false
    try {
        if (Get-Command Unregister-ScheduledTask -ErrorAction SilentlyContinue) {
            Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction Stop
            $taskRemoved = $true
        }
    } catch {}
    try {
        Invoke-NativeQuiet { & schtasks.exe /delete /tn "$TaskName" /f 2>$null } | Out-Null
        if ($LASTEXITCODE -eq 0) { $taskRemoved = $true }
    } catch {}
    if ($taskRemoved) {
        Write-Host "  [✓] 计划任务已删除 (Scheduled task removed)"
    } else {
        Write-Host "  [!] 计划任务未删除 (Scheduled task not removed: it was not found, or it could not be deleted)" -ForegroundColor Yellow
    }

    # 2. Clear stored credential from Credential Manager
    $pyForClear = if ($PythonExe -and (Test-Path $PythonExe)) {
        $PythonExe
    } elseif (Test-Path (Join-Path $PythonDir "python.exe")) {
        Join-Path $PythonDir "python.exe"
    } else {
        (Get-Command python -ErrorAction SilentlyContinue).Source
    }

    # The kanjo CLI's exit code decides when it ran. cmdkey is the fallback when it could not run.
    $credCleared = $false
    $clearRan = $false
    if ($pyForClear -and (Test-Path $CliDir)) {
        try {
            $env:PYTHONPATH = $CliDir
            Invoke-NativeQuiet { & $pyForClear -m kanjo family-token clear 2>$null } | Out-Null
            $clearRan = $true
            $credCleared = ($LASTEXITCODE -eq 0)
        } catch {}
    }
    # Fallback deletion via cmdkey
    try {
        Invoke-NativeQuiet { & cmdkey /delete:KanjoFamilyReport 2>$null } | Out-Null
        if (-not $clearRan) { $credCleared = ($LASTEXITCODE -eq 0) }
    } catch {}
    if ($credCleared) {
        Write-Host "  [✓] 凭据已清理 (Credential cleared)"
    } else {
        Write-Host "  [!] 凭据未能清理 (Credential not cleared): 请在 Windows 凭据管理器中删除 KanjoFamilyReport / remove KanjoFamilyReport in Windows Credential Manager." -ForegroundColor Yellow
    }

    # 3. Remove install directory
    if (Test-Path $InstallDir) {
        try {
            Remove-Item -Recurse -Force -Path $InstallDir -ErrorAction Stop
            Write-Host "  [✓] 安装目录已删除 (Folder removed: $InstallDir)"
        } catch {
            Write-Warning "无法完全删除目录 ${InstallDir}: $_"
        }
    }

    Write-Host "`n卸载完成！/ Uninstall complete." -ForegroundColor Green
    exit 0
}

# -----------------------------------------------------------------------------
# Verify / Prompt for Family Server URL
# -----------------------------------------------------------------------------
function Test-KanjoFamilyServerUrl {
    param([string]$RawUrl)

    $result = [pscustomobject]@{ Allowed = $false; IsLanHttp = $false }
    if ([string]::IsNullOrWhiteSpace($RawUrl)) { return $result }
    $trimmed = $RawUrl.Trim()
    if ($trimmed -match '\s') { return $result }

    $uri = $null
    if (-not [System.Uri]::TryCreate($trimmed, [System.UriKind]::Absolute, [ref]$uri)) {
        return $result
    }
    $scheme = $uri.Scheme.ToLowerInvariant()
    if ($scheme -ne "https" -and $scheme -ne "http") { return $result }

    $rawHost = $uri.Host
    if ([string]::IsNullOrEmpty($rawHost)) { return $result }
    if ($rawHost.StartsWith("[") -and $rawHost.EndsWith("]") -and $rawHost.Length -ge 2) {
        $rawHost = $rawHost.Substring(1, $rawHost.Length - 2)
    }
    $hostLower = $rawHost.ToLowerInvariant()
    $norm = if ($hostLower.EndsWith(".")) { $hostLower.Substring(0, $hostLower.Length - 1) } else { $hostLower }
    if ([string]::IsNullOrEmpty($norm) -or $norm.StartsWith(".") -or $norm.EndsWith(".") -or $norm.Contains("..")) {
        return $result
    }

    if ($scheme -eq "https") {
        $result.Allowed = $true
        return $result
    }

    # Guard against integer/hex IPv4 forms that System.Uri normalizes to dotted IPv4 (e.g. http://134744072)
    $authorityMatch = [System.Text.RegularExpressions.Regex]::Match($trimmed, '^https?://(?:[^/@]*@)?(\[[^\]]+\]|[^/:?#]+)', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $origHost = if ($authorityMatch.Success) { $authorityMatch.Groups[1].Value.ToLowerInvariant() } else { "" }
    if ($origHost.StartsWith("[") -and $origHost.EndsWith("]") -and $origHost.Length -ge 2) {
        $origHost = $origHost.Substring(1, $origHost.Length - 2)
    }
    $origNorm = if ($origHost.EndsWith(".")) { $origHost.Substring(0, $origHost.Length - 1) } else { $origHost }

    # IPv4 (strict dotted-quad)
    $parts = $origNorm.Split('.')
    if ($parts.Length -eq 4) {
        $allOctets = $true
        $octets = New-Object byte[] 4
        for ($i = 0; $i -lt 4; $i++) {
            $p = $parts[$i]
            if ($p -notmatch '^(0|[1-9][0-9]{0,2})$') { $allOctets = $false; break }
            $val = 0
            if (-not [int]::TryParse($p, [ref]$val) -or $val -gt 255) { $allOctets = $false; break }
            $octets[$i] = [byte]$val
        }
        if ($allOctets) {
            if ($octets[0] -eq 127) {
                $result.Allowed = $true
                return $result
            }
            if ($octets[0] -eq 10 -or
                ($octets[0] -eq 172 -and $octets[1] -ge 16 -and $octets[1] -le 31) -or
                ($octets[0] -eq 192 -and $octets[1] -eq 168) -or
                ($octets[0] -eq 100 -and $octets[1] -ge 64 -and $octets[1] -le 127)) {
                $result.Allowed = $true
                $result.IsLanHttp = $true
                return $result
            }
            return $result
        }
    }

    # Reject non-dotted-quad IPv4 normalization (e.g. integer or hex IP)
    if ($uri.HostNameType -eq [System.UriHostNameType]::IPv4) {
        return $result
    }

    # IPv6
    if ($norm.Contains(":")) {
        $ipCand = ($norm -split '%', 2)[0]
        $ipObj = $null
        if ([System.Net.IPAddress]::TryParse($ipCand, [ref]$ipObj) -and $ipObj.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetworkV6) {
            if ($ipObj.IsIPv4MappedToIPv6) {
                $v4 = $ipObj.MapToIPv4().GetAddressBytes()
                if ($v4[0] -eq 127) {
                    $result.Allowed = $true
                    return $result
                }
                if ($v4[0] -eq 10 -or
                    ($v4[0] -eq 172 -and $v4[1] -ge 16 -and $v4[1] -le 31) -or
                    ($v4[0] -eq 192 -and $v4[1] -eq 168) -or
                    ($v4[0] -eq 100 -and $v4[1] -ge 64 -and $v4[1] -le 127)) {
                    $result.Allowed = $true
                    $result.IsLanHttp = $true
                    return $result
                }
                return $result
            }
            if ([System.Net.IPAddress]::IsLoopback($ipObj)) {
                $result.Allowed = $true
                return $result
            }
            $b = $ipObj.GetAddressBytes()
            if (($b[0] -eq 0xfe -and (($b[1] -band 0xc0) -eq 0x80)) -or (($b[0] -band 0xfe) -eq 0xfc)) {
                $result.Allowed = $true
                $result.IsLanHttp = $true
                return $result
            }
        }
        return $result
    }

    if ($norm -eq "localhost") {
        $result.Allowed = $true
        return $result
    }

    $labelPattern = '^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$'
    foreach ($suffix in @(".local", ".lan", ".internal", ".home.arpa", ".ts.net")) {
        if ($norm.EndsWith($suffix) -and $norm.Length -gt $suffix.Length) {
            $prefix = $norm.Substring(0, $norm.Length - $suffix.Length)
            if ($prefix -and -not $prefix.EndsWith(".")) {
                $validLabels = $true
                foreach ($lbl in $prefix.Split('.')) {
                    if ($lbl -notmatch $labelPattern) { $validLabels = $false; break }
                }
                if ($validLabels) {
                    $result.Allowed = $true
                    $result.IsLanHttp = $true
                    return $result
                }
            }
            return $result
        }
    }

    if (-not $norm.Contains(".")) {
        if ($norm -match $labelPattern -and $norm -match '[a-z]' -and $norm -notmatch '^0x[0-9a-f]+$') {
            $result.Allowed = $true
            $result.IsLanHttp = $true
            return $result
        }
    }

    return $result
}

$ServerUrlCheck = $null
if (-not $Server) {
    if ($Interactive) {
        while (-not $Server) {
            $inputServer = Read-Host "请输入家庭服务器地址 / Enter family server URL (e.g. https://usage.example.com or http://192.168.1.10:8788)"
            if ($inputServer) {
                $trimmed = $inputServer.Trim().TrimEnd('/')
                $check = Test-KanjoFamilyServerUrl -RawUrl $trimmed
                if ($check.Allowed) {
                    $Server = $trimmed
                    $ServerUrlCheck = $check
                } else {
                    Write-Warning "服务器地址仅支持 https:// 或局域网 / Tailscale 内网 http://（禁止公网明文 http://） / Server URL must be https:// or private LAN / Tailscale http:// (public http:// is rejected)"
                }
            }
        }
    } else {
        Write-Error "缺少必填参数 -Server。非交互或 -NoPrompt 模式下必须指定家庭服务器地址 (e.g. -Server https://usage.example.com or -Server http://192.168.1.10:8788) / Missing required parameter: -Server. In non-interactive or -NoPrompt mode, you must provide the family server URL."
        exit 1
    }
} else {
    $Server = $Server.Trim().TrimEnd('/')
    $ServerUrlCheck = Test-KanjoFamilyServerUrl -RawUrl $Server
    if (-not $ServerUrlCheck.Allowed) {
        Write-Error "服务器地址仅支持 https:// 或局域网 / Tailscale 内网 http://（禁止公网明文 http://） / Server URL must be https:// or private LAN / Tailscale http:// (public http:// is rejected): ${Server}"
        exit 1
    }
}
if ($ServerUrlCheck -and $ServerUrlCheck.IsLanHttp) {
    Write-Host "  [!] 局域网明文 HTTP：请仅在可信内网或 Tailscale 中使用 / Plaintext LAN HTTP: use only on a trusted LAN or Tailscale." -ForegroundColor Yellow
}

# -----------------------------------------------------------------------------
# 1. Detect or Download Python (>= 3.9)
# -----------------------------------------------------------------------------
Write-Host "`n[1/5] 检查 Python 环境 / Checking Python environment..." -ForegroundColor Cyan

$SelectedPython = ""
if ($PythonExe) {
    if (Test-Path $PythonExe) {
        $SelectedPython = $PythonExe
    } else {
        $resolved = (Get-Command $PythonExe -ErrorAction SilentlyContinue).Source
        if ($resolved) {
            $SelectedPython = $resolved
        }
    }
    if (-not $SelectedPython) {
        Write-Error "指定的 Python 未找到 (Specified -PythonExe not found): $PythonExe"
        exit 1
    }
}

if (-not $SelectedPython -and (Test-Path (Join-Path $PythonDir "python.exe"))) {
    $SelectedPython = Join-Path $PythonDir "python.exe"
}

if (-not $SelectedPython) {
    foreach ($cand in @("python", "py -3")) {
        try {
            $tokens = $cand.Split()
            $cmdName = $tokens[0]
            $cmdArgs = if ($tokens.Length -gt 1) { $tokens[1..($tokens.Length-1)] } else { @() }
            $res = Invoke-NativeQuiet { & $cmdName $cmdArgs -c "import sys; print(sys.executable if sys.version_info >= (3, 9) else '')" 2>$null }
            $exe = "$res".Trim()
            if ($exe -and (Test-Path $exe)) {
                $SelectedPython = $exe
                break
            }
        } catch {}
    }
}

if ($SelectedPython) {
    Write-Host "  [✓] 使用 Python: $SelectedPython"
} else {
    Write-Host "  未找到兼容的 Python (>= 3.9)，将下载官方免安装包 (Downloading official embeddable Python)..."
    New-Item -ItemType Directory -Path $PythonDir -Force | Out-Null

    $arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "amd64" }
    if ($arch -eq "arm64") {
        $pyUrl = "https://www.python.org/ftp/python/3.12.8/python-3.12.8-embed-arm64.zip"
        $expectedHash = "D34DB37675973785A2A539CD1C8DDE1B6D45665F48C615EF55274B3798BF9FD3"
    } else {
        $pyUrl = "https://www.python.org/ftp/python/3.12.8/python-3.12.8-embed-amd64.zip"
        $expectedHash = "8D3F33BE9EB810F23C102F08475AF2854E50484B8E4E06275E937BE61CE3D2FB"
    }

    $pyZip = Join-Path $InstallDir "python-embed.zip"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Write-Host "  正在下载 / Downloading: $pyUrl"
        Invoke-WebRequest -Uri $pyUrl -OutFile $pyZip -UseBasicParsing
    } catch {
        Write-Error "下载 Python 失败 (Failed to download Python): $_. 可能被公司网络代理拦截或防火墙限制 (May be blocked by corporate proxy or firewall)."
        exit 1
    }

    # Verify SHA-256
    $actualHash = (Get-FileHash -Path $pyZip -Algorithm SHA256).Hash
    if ($actualHash.ToUpper() -ne $expectedHash.ToUpper()) {
        Remove-Item -Force $pyZip -ErrorAction SilentlyContinue
        Write-Error "Python 压缩包 SHA-256 校验不匹配 (Checksum verification failed): expected $expectedHash, got $actualHash"
        exit 1
    }
    Write-Host "  [✓] SHA-256 校验通过 (Checksum verified)"

    Expand-Archive -Path $pyZip -DestinationPath $PythonDir -Force
    Remove-Item -Force $pyZip -ErrorAction SilentlyContinue

    # Configure ._pth so embeddable python can import from ../cli
    $pth = Get-ChildItem -Path $PythonDir -Filter "python*._pth" | Select-Object -First 1
    if ($pth) {
        Add-Content -Path $pth.FullName -Value "../cli"
    }

    $SelectedPython = Join-Path $PythonDir "python.exe"
    Write-Host "  [✓] Python 解压完成: $SelectedPython"
}

# Resolve pythonw.exe for background execution
$pyDir = Split-Path $SelectedPython
$PythonwExe = Join-Path $pyDir "pythonw.exe"
if (-not (Test-Path $PythonwExe)) {
    $PythonwExe = $SelectedPython
}

# -----------------------------------------------------------------------------
# 2. Extract or Download Kanjo CLI
# -----------------------------------------------------------------------------
Write-Host "`n[2/5] 部署 Kanjo CLI / Deploying Kanjo CLI..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path $CliDir -Force | Out-Null

if ($CliZip) {
    Write-Host "  从本地压缩包部署 (Deploying from local zip): $CliZip"
    if (-not (Test-Path $CliZip)) {
        Write-Error "指定的 CLI 压缩包不存在 (Specified -CliZip does not exist): $CliZip"
        exit 1
    }
    Expand-Archive -Path $CliZip -DestinationPath $CliDir -Force
} else {
    $cliUrl = if ($Version -eq "latest") {
        "https://github.com/mammut001/kanjo/releases/latest/download/kanjo-cli.zip"
    } else {
        "https://github.com/mammut001/kanjo/releases/download/$Version/kanjo-cli.zip"
    }

    $cliZipPath = Join-Path $InstallDir "kanjo-cli.zip"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Write-Host "  正在下载 / Downloading: $cliUrl"
        Invoke-WebRequest -Uri $cliUrl -OutFile $cliZipPath -UseBasicParsing
    } catch {
        Write-Error "下载 Kanjo CLI 失败 (Failed to download Kanjo CLI): $_. 可能被公司网络代理拦截或防火墙限制 (May be blocked by corporate proxy or firewall)."
        exit 1
    }

    Expand-Archive -Path $cliZipPath -DestinationPath $CliDir -Force
    Remove-Item -Force $cliZipPath -ErrorAction SilentlyContinue
}
$Launcher = Join-Path $CliDir "kanjo_family_report.pyw"
Set-Content -Path $Launcher -Encoding ASCII -Value @'
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from kanjo.cli import main
sys.exit(main())
'@
Write-Host "  [✓] Kanjo CLI 部署至: $CliDir"

# -----------------------------------------------------------------------------
# 3. Setup Family Report Token
# -----------------------------------------------------------------------------
Write-Host "`n[3/5] 配置上报令牌 / Configuring report token..." -ForegroundColor Cyan

# Set PYTHONPATH so python runs kanjo CLI modules cleanly
$env:PYTHONPATH = $CliDir

$tokenStatus = ""
$tokenFailed = $false
try {
    $tokenStatus = Invoke-NativeQuiet { & $SelectedPython -m kanjo family-token status 2>$null }
} catch {}

$hasExistingToken = ($tokenStatus -match "set") -and (-not ($tokenStatus -match "not set"))

$needPrompt = $true
if ($hasExistingToken) {
    Write-Host "  凭据管理器中已有家庭令牌 (Family token already exists in Windows Credential Manager)."
    if ($Interactive -and -not $SkipReport) {
        $answer = Read-Host "  是否更换令牌？/ Replace token? [y/N]"
        if ($answer -notmatch '^[yY]') {
            $needPrompt = $false
        }
    } else {
        $needPrompt = $false
    }
}

if ($needPrompt) {
    if ($Interactive) {
        $secToken = Read-Host -Prompt "  请输入家庭上报令牌 (Paste Family Report Token)" -AsSecureString
        if ($secToken) {
            $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secToken)
            $plainToken = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
            [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)

            $res = Invoke-NativeQuiet { $plainToken | & $SelectedPython -m kanjo family-token set 2>&1 }
            $setExit = $LASTEXITCODE
            $plainToken = $null
            if ($setExit -eq 0) {
                Write-Host "  [✓] 令牌已存入 Windows 凭据管理器 (Saved to Credential Manager)"
            } else {
                $tokenFailed = $true
                Write-Warning "  令牌未保存 / The token was not saved (exit $setExit): $res"
                Write-Warning "  请稍后运行 / Retry later: python -m kanjo family-token set"
            }
        } else {
            Write-Warning "  未输入令牌，可稍后运行: python -m kanjo family-token set"
        }
    } else {
        Write-Host "  非交互环境且未提供令牌。请在安装后通过管道运行: python -m kanjo family-token set"
    }
}

# -----------------------------------------------------------------------------
# 4. Member Label & Scheduled Task
# -----------------------------------------------------------------------------
Write-Host "`n[4/5] 配置计划任务 / Configuring scheduled task..." -ForegroundColor Cyan

$MemberLabel = $env:COMPUTERNAME
if ($Interactive -and -not $SkipReport) {
    $labelInput = Read-Host "  成员显示名 (Member label) [默认: $env:COMPUTERNAME]"
    if (-not [string]::IsNullOrWhiteSpace($labelInput)) {
        $MemberLabel = $labelInput.Trim()
    }
}
Write-Host "  成员显示名: $MemberLabel"

$Agents = if ($null -eq $Agents) { "" } else { $Agents.Trim() }
if ([string]::IsNullOrWhiteSpace($Agents)) {
    if ($Interactive -and -not $SkipReport) {
        Write-Host "  统计 Agent 范围 / Agent scope:"
        Write-Host "    1) 全部 agent（默认）/ All agents (all, default)"
        Write-Host "    2) 全部 agent（不含 Antigravity）/ All agents except Antigravity (all,-antigravity)"
        Write-Host "    3) 仅 Antigravity / Antigravity only (antigravity)"
        $scopeInput = Read-Host "  请选择 (1/2/3 或自定义如 claude,codex) [默认: 1]"
        if ([string]::IsNullOrWhiteSpace($scopeInput)) {
            $Agents = "all"
        } else {
            switch ($scopeInput.Trim()) {
                "1" { $Agents = "all" }
                "2" { $Agents = "all,-antigravity" }
                "3" { $Agents = "antigravity" }
                default { $Agents = $scopeInput.Trim() }
            }
        }
    } else {
        $Agents = "all"
    }
}
if (-not [string]::IsNullOrWhiteSpace($Agents)) {
    Invoke-NativeQuiet { & $SelectedPython -c "import sys; from kanjo.config import _validate_family_agents; _validate_family_agents(sys.argv[1])" "$Agents" 2>$null } | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Error "无效的 -Agents 范围 (Invalid -Agents scope): $Agents"
        exit 1
    }
    Write-Host "  统计 Agent 范围 / Agent scope: $Agents"
}

$taskArgs = "`"$Launcher`" report-family --url `"$Server`" --member-label `"$MemberLabel`""
if (-not [string]::IsNullOrWhiteSpace($Agents)) {
    $taskArgs += " --agents `"$Agents`""
}

if (-not $NoSchedule) {
    $scheduledOk = $false
    # 1. Try Register-ScheduledTask (built-in Windows PowerShell)
    if (Get-Command Register-ScheduledTask -ErrorAction SilentlyContinue) {
        try {
            $taskAction = New-ScheduledTaskAction -Execute $PythonwExe -Argument $taskArgs -WorkingDirectory $CliDir
            $taskTrigger = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 30)
            $taskSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable:$false -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
            Register-ScheduledTask -TaskName $TaskName -Action $taskAction -Trigger $taskTrigger -Settings $taskSettings -Force | Out-Null
            $scheduledOk = $true
            Write-Host "  [✓] 计划任务创建成功 (每 30 分钟上报一次) / Scheduled task registered." -ForegroundColor Green
        } catch {
            Write-Warning "  Register-ScheduledTask 失败: $_. 尝试使用 schtasks.exe 兜底..."
        }
    }

    # 2. Fallback to schtasks.exe
    if (-not $scheduledOk) {
        try {
            $tr = "`"$PythonwExe`" $taskArgs"
            $schOut = Invoke-NativeQuiet { & schtasks.exe /create /tn "$TaskName" /tr "$tr" /sc minute /mo 30 /f 2>&1 }
            if ($LASTEXITCODE -eq 0) {
                $scheduledOk = $true
                Write-Host "  [✓] 计划任务创建成功 (通过 schtasks.exe) / Scheduled task registered." -ForegroundColor Green
            } else {
                throw $schOut
            }
        } catch {
            Write-Error "无法创建计划任务 (Failed to create scheduled task): $_. 可能被公司组策略禁止 (May be restricted by company Group Policy)."
            exit 1
        }
    }
} else {
    Write-Host "  [i] 已跳过计划任务配置 (-NoSchedule)"
}

# -----------------------------------------------------------------------------
# 5. Immediate First Report
# -----------------------------------------------------------------------------
$reportFailed = $false
if ($tokenFailed -and -not $SkipReport) {
    Write-Host "`n[5/5] 跳过首次上报（令牌未保存）/ Skipping the first report: the token was not saved" -ForegroundColor Yellow
} elseif (-not $SkipReport) {
    Write-Host "`n[5/5] 执行首次上报 / Performing immediate first report..." -ForegroundColor Cyan
    try {
        $reportArgs = @("-m", "kanjo", "report-family", "--url", $Server, "--member-label", $MemberLabel)
        if (-not [string]::IsNullOrWhiteSpace($Agents)) {
            $reportArgs += @("--agents", $Agents)
        }
        $repOut = Invoke-NativeQuiet { & $SelectedPython @reportArgs 2>&1 }
        Write-Host "  上报输出: $repOut"
        # The report prints {"status": "sent"} on success; anything else is a failure
        # even when the console shows only text.
        if ($LASTEXITCODE -ne 0 -or -not ("$repOut" -match '"status":\s*"sent"')) {
            $reportFailed = $true
            Write-Warning "  首次上报未成功 / First report did not succeed. 计划任务会每 30 分钟重试 (the scheduled task retries every 30 minutes)."
        }
    } catch {
        $reportFailed = $true
        Write-Warning "  首次上报遇到问题: $_"
    }
} else {
    Write-Host "`n[5/5] 跳过首次上报 (-SkipReport)"
}

Write-Host "`n============================================================" -ForegroundColor Green
if ($tokenFailed) {
    Write-Host "Kanjo 家庭上报已安装，但令牌未保存 / Installed, but the report token was not saved." -ForegroundColor Yellow
    Write-Host "请运行 / Run: python -m kanjo family-token set" -ForegroundColor Yellow
} elseif ($reportFailed) {
    Write-Host "Kanjo 家庭上报已安装，但首次上报未成功 / Installed, but the first report did not succeed." -ForegroundColor Yellow
} else {
    Write-Host "Kanjo 家庭上报安装成功！/ Installation completed successfully!" -ForegroundColor Green
}
Write-Host "卸载方式 / To uninstall:" -ForegroundColor Cyan
Write-Host "  powershell -ExecutionPolicy Bypass -NoProfile -File `"$PSCommandPath`" -Uninstall" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Green
