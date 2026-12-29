# Build the Windows release folder for one architecture.
#
#   pwsh windows/scripts/build-release.ps1 -Version <version> -Rid <rid>
#
# <rid> = win-x64 | win-arm64 (the version normally comes from the repo VERSION file)
#
# Output: windows/dist/<rid>/   the folder Velopack packs (Kanjo.exe + .NET runtime + python\ + cli\)
#         windows/dist/Kanjo-<rid>-<version>.zip
#         windows/dist/releases/<rid>/   Setup.exe / nupkg / RELEASES
#
# Same layout as build-release.sh (macOS local cross-builds): the Python + CLI bundle mirrors
# scripts/install-family-windows.ps1 (same official embeddable Python 3.12.8 archives, same
# SHA-256 pins) and the kanjo-cli.zip step in CI:
#   python\   official embeddable Python, `._pth` extended with `../cli` so `python.exe -m kanjo`
#             finds the CLI (the CLI is stdlib-only, so `import site` is not needed)
#   cli\      cli/kanjo + cli/pricing.json + cli/pricing_overrides.json, with bytecode compiled
#             for the bundled Python (the app never writes any, see ProcessRunner)
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Rid
)

$ErrorActionPreference = "Stop"

$Version = $Version.Trim().TrimStart("v")
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "invalid version (expected X.Y.Z): $Version"
}
switch ($Rid) {
    "win-x64" { $PyArch = "amd64" }
    "win-arm64" { $PyArch = "arm64" }
    default { throw "invalid rid (expected win-x64 or win-arm64): $Rid" }
}

$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Repo = (Resolve-Path (Join-Path $Here "..\..")).Path
$Dist = Join-Path $Repo "windows\dist"
$Out = Join-Path $Dist $Rid
$Icon = Join-Path $Repo "windows\src\Kanjo.App\Assets\Kanjo.ico"

# Keep the app version and the CLI version in step: both read the repo VERSION file.
$RepoVersion = (Get-Content -Raw (Join-Path $Repo "VERSION")).Trim()
if ($Version -ne $RepoVersion) {
    Write-Warning "version $Version differs from VERSION ($RepoVersion)"
}

$PyUrl = "https://www.python.org/ftp/python/3.12.8/python-3.12.8-embed-$PyArch.zip"
# Same pins as scripts/install-family-windows.ps1 (keep the two files in sync).
$PySha256 = if ($PyArch -eq "arm64") {
    "D34DB37675973785A2A539CD1C8DDE1B6D45665F48C615EF55274B3798BF9FD3"
} else {
    "8D3F33BE9EB810F23C102F08475AF2854E50484B8E4E06275E937BE61CE3D2FB"
}

Write-Host "==> publish $Rid (self-contained, ReadyToRun, single folder)" -ForegroundColor Cyan
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Path $Out -Force | Out-Null

# Single folder, not single-file: Avalonia's native libraries have to sit next to the exe.
# Not trimmed: Avalonia uses reflection and trimming is not supported there.
dotnet publish (Join-Path $Repo "windows\src\Kanjo.App") `
    -c Release `
    -r $Rid `
    --self-contained true `
    -p:Version=$Version `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=true `
    -p:PublishTrimmed=false `
    -o $Out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with $LASTEXITCODE" }

Get-ChildItem -Path $Out -Filter *.pdb | Remove-Item -Force

Write-Host "==> bundle python ($PyArch, official embeddable 3.12.8)" -ForegroundColor Cyan
$PyDir = Join-Path $Out "python"
$PyZip = Join-Path ([System.IO.Path]::GetTempPath()) ("kanjo-python-embed-" + [guid]::NewGuid().ToString("N") + ".zip")
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host "  downloading $PyUrl"
    Invoke-WebRequest -Uri $PyUrl -OutFile $PyZip -UseBasicParsing
    $Actual = (Get-FileHash -Path $PyZip -Algorithm SHA256).Hash
    if ($Actual.ToUpperInvariant() -ne $PySha256.ToUpperInvariant()) {
        throw "python embeddable SHA-256 mismatch: expected $PySha256, got $Actual"
    }
    New-Item -ItemType Directory -Path $PyDir -Force | Out-Null
    Expand-Archive -Path $PyZip -DestinationPath $PyDir -Force
}
finally {
    Remove-Item -Force $PyZip -ErrorAction SilentlyContinue
}

# The embeddable Python has no time zone database, and Windows has none that zoneinfo
# reads: without tzdata the CLI falls back to a fixed offset and misplaces DST days.
# Same pin as build-release.sh.
Write-Host "==> bundle tzdata 2025.2" -ForegroundColor Cyan
$TzTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("kanjo-tzdata-" + [guid]::NewGuid().ToString("N"))
$SitePackages = Join-Path $PyDir "Lib\site-packages"
try {
    python -m pip download --disable-pip-version-check --only-binary=:all: --no-deps --dest $TzTmp "tzdata==2025.2"
    if ($LASTEXITCODE -ne 0) { throw "pip download tzdata failed with $LASTEXITCODE (python with pip must be on PATH)" }
    $Wheel = Get-ChildItem -Path $TzTmp -Filter "tzdata-*.whl" | Select-Object -First 1
    if (-not $Wheel) { throw "no tzdata wheel in $TzTmp" }
    New-Item -ItemType Directory -Path $SitePackages -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($Wheel.FullName, $SitePackages)
}
finally {
    Remove-Item -Recurse -Force $TzTmp -ErrorAction SilentlyContinue
}

# `._pth` is read relative to python.exe: `../cli` puts <appdir>\cli on sys.path so
# `python.exe -m kanjo --version` works. `import site` stays commented out (not needed).
$Pth = Get-ChildItem -Path $PyDir -Filter "python*._pth" | Select-Object -First 1
if (-not $Pth) { throw "no python*._pth in $PyDir" }
$PthLines = Get-Content -Path $Pth.FullName
if ($PthLines -notcontains "Lib/site-packages") {
    Add-Content -Path $Pth.FullName -Value "Lib/site-packages" -Encoding ASCII
}
if ($PthLines -notcontains "../cli") {
    Add-Content -Path $Pth.FullName -Value "../cli" -Encoding ASCII
}
if ($PthLines -contains "import site") {
    Write-Warning "$($Pth.Name) enables 'import site' (not required by the CLI)"
}

# Packages installed into Lib\site-packages are only importable if the ._pth lists it.
$SitePkgs = Join-Path $PyDir "Lib\site-packages"
if ((Get-Content -Path $Pth.FullName) -notcontains "Lib/site-packages") {
    Add-Content -Path $Pth.FullName -Value "Lib/site-packages" -Encoding ASCII
}

# zstandard 0.26.0: pinned binary wheel for this arch (cp312, same as the bundled Python).
# Reads Codex's compressed rollouts (*.jsonl.zst). Keep the pin in sync with build-release.sh.
Write-Host "==> bundle zstandard 0.26.0 ($PyArch)" -ForegroundColor Cyan
$ZstdPlat = if ($PyArch -eq "arm64") { "win_arm64" } else { "win_amd64" }
$ZstdTmp = Join-Path ([System.IO.Path]::GetTempPath()) ("kanjo-zstd-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $ZstdTmp -Force | Out-Null
try {
    python -m pip download --disable-pip-version-check --only-binary=:all: --no-deps `
        --platform $ZstdPlat --python-version 3.12 --implementation cp --abi cp312 `
        --dest $ZstdTmp "zstandard==0.26.0"
    if ($LASTEXITCODE -ne 0) { throw "pip download zstandard failed with $LASTEXITCODE" }
    $ZstdWheel = Get-ChildItem -Path $ZstdTmp -Filter "zstandard-0.26.0-cp312-cp312-$ZstdPlat.whl" | Select-Object -First 1
    if (-not $ZstdWheel) { throw "no zstandard 0.26.0 cp312 $ZstdPlat wheel was downloaded" }
    New-Item -ItemType Directory -Path $SitePkgs -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($ZstdWheel.FullName, $SitePkgs)
}
finally {
    Remove-Item -Recurse -Force $ZstdTmp -ErrorAction SilentlyContinue
}

Write-Host "==> bundle CLI" -ForegroundColor Cyan
$CliDir = Join-Path $Out "cli"
if (Test-Path $CliDir) { Remove-Item -Recurse -Force $CliDir }
New-Item -ItemType Directory -Path (Join-Path $CliDir "kanjo") -Force | Out-Null
Copy-Item -Recurse -Path (Join-Path $Repo "cli\kanjo\*") -Destination (Join-Path $CliDir "kanjo")
Get-ChildItem -Path (Join-Path $CliDir "kanjo") -Recurse -Include "__pycache__", "*.pyc" |
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item -Path (Join-Path $Repo "cli\pricing.json"), (Join-Path $Repo "cli\pricing_overrides.json") -Destination $CliDir
# Settings shows "Bundled CLI <version>" by reading cli/VERSION (same as the Mac bundle).
Copy-Item -Path (Join-Path $Repo "VERSION") -Destination (Join-Path $CliDir "VERSION")
Copy-Item -Path (Join-Path $Repo "THIRD_PARTY_NOTICES.md") -Destination $Out

# Without bytecode every CLI call recompiles all of kanjo, which is about half of its start-up time.
# Bytecode depends on the Python version, not the architecture, so an arm64 bundle can be compiled by
# the x64 Python. unchecked-hash: unpacking the installer changes the file times.
Write-Host "==> compile CLI bytecode" -ForegroundColor Cyan
$Compiler = @(
    (Join-Path $PyDir "python.exe"),
    (Join-Path $Dist "win-x64\python\python.exe"),
    "python"
) | Where-Object {
    try { (& $_ -c "import sys; print(sys.implementation.cache_tag)" 2>$null) -eq "cpython-312" } catch { $false }
} | Select-Object -First 1
if (-not $Compiler) { throw "no Python 3.12 that runs here to compile the CLI (build win-x64 first)" }
& $Compiler -m compileall -q --invalidation-mode unchecked-hash (Join-Path $CliDir "kanjo") $SitePkgs
if ($LASTEXITCODE -ne 0) { throw "compileall failed with $LASTEXITCODE" }

Write-Host "==> verify bundle layout" -ForegroundColor Cyan
$required = @(
    (Join-Path $Out "Kanjo.exe"),
    (Join-Path $PyDir "python.exe"),
    (Join-Path $PyDir "Lib\site-packages\tzdata\zoneinfo\America\New_York"),
    (Join-Path $CliDir "kanjo\__init__.py"),
    (Join-Path $CliDir "kanjo\__pycache__\cli.cpython-312.pyc"),
    (Join-Path $CliDir "pricing.json"),
    (Join-Path $CliDir "pricing_overrides.json"),
    (Join-Path $CliDir "VERSION"),
    (Join-Path $Out "sample.json"),
    (Join-Path $SitePkgs "zstandard\__init__.py")
)
foreach ($item in $required) {
    if (-not (Test-Path $item)) { throw "missing in bundle: $item" }
}
if ((Get-Content -Path $Pth.FullName) -notcontains "../cli") { throw "$($Pth.Name) does not list ../cli" }
if ((Get-Content -Path $Pth.FullName) -notcontains "Lib/site-packages") { throw "$($Pth.Name) does not list Lib/site-packages" }

Write-Host "==> zip folder" -ForegroundColor Cyan
$Zip = Join-Path $Dist "Kanjo-$Rid-$Version.zip"
Remove-Item -Force $Zip -ErrorAction SilentlyContinue
# ZipFile is much faster than Compress-Archive on a 300+ file tree and has no path-length surprises.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $Out, $Zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "==> vpk pack ($Rid)" -ForegroundColor Cyan
$Rel = Join-Path $Dist "releases\$Rid"
# Fresh output dir: vpk refuses to pack a version that already exists in the channel.
if (Test-Path $Rel) { Remove-Item -Recurse -Force $Rel }
$Vpk = Get-Command vpk -ErrorAction SilentlyContinue
if (-not $Vpk) { throw "vpk not found (dotnet tool install -g vpk --version 1.2.158)" }
# packId (KanjoApp) decides the install root %LOCALAPPDATA%\KanjoApp; it must differ from
# the CLI's %LOCALAPPDATA%\kanjo (see windows/src/Kanjo.Core/AppPaths.cs). --packTitle sets
# the Start Menu shortcut and Apps-list name back to "Kanjo".
vpk pack `
    --packId KanjoApp `
    --packTitle Kanjo `
    --packVersion $Version `
    --packDir $Out `
    --mainExe Kanjo.exe `
    --icon $Icon `
    --runtime $Rid `
    --channel $Rid `
    --outputDir $Rel `
    --noPortable `
    --shortcuts "StartMenuRoot"
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed with $LASTEXITCODE" }

$FolderSize = "{0:N1} MB" -f ((Get-ChildItem -Recurse -Force $Out | Measure-Object -Property Length -Sum).Sum / 1MB)
Write-Host ""
Write-Host "release folder: $Out ($FolderSize)"
Write-Host "zip:            $Zip"
Write-Host "installer:      $Rel"
