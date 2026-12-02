<#
.SYNOPSIS
  Builds an ApexRig-Control release: tests, single-file publish, startup self-test, portable zip, installer, checksums.
  The same script runs locally and in GitHub Actions (release.yml).

.EXAMPLE
  pwsh -NoProfile -File tools/Build-Release.ps1 -Version 0.4.0 -OutDir artifacts

.NOTES
  The self-test must exit 0. Its ETW step reports SKIP (not FAIL) when the machine refuses kernel tracing (not
  elevated, or a hosted CI runner); the separate "natives" step proves TraceEvent's DLLs are packaged either way.
  Unelevated, the exe is started without elevation. -RequireElevatedSelftest (used by CI) refuses that path.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $OutDir = 'artifacts',
    [switch] $SkipTests,
    [switch] $RequireElevatedSelftest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

# Same pattern as ApexRig.Core.Updates.ReleaseVersion (without the optional leading "v"); \z rejects a trailing newline.
if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z.-]+)?\z') {
    throw "Version '$Version' is not major.minor.patch[-suffix]"
}

function Invoke-Checked([string] $what, [scriptblock] $block) {
    Write-Host "==> $what" -ForegroundColor Cyan
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)" }
}

$work = Join-Path ([IO.Path]::GetTempPath()) "apexrig-release-$Version-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$publish = Join-Path $work 'publish'
$folder = Join-Path $work 'folder'
$portable = Join-Path $work 'portable'
$docs = 'LICENSE', 'README.md', 'THIRD-PARTY-NOTICES.txt'
New-Item -ItemType Directory -Force $OutDir, $publish, $folder, $portable | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $elevated -and $RequireElevatedSelftest) { throw 'Self-test must run elevated (-RequireElevatedSelftest).' }

# Runs --selftest on a copy of $source in a portable staging folder, so nothing touches %ProgramData%.
function Invoke-SelfTest([string] $label, [string] $source) {
    $staging = Join-Path $work "staging-$label"
    New-Item -ItemType Directory $staging | Out-Null
    Copy-Item $source $staging -Recurse
    New-Item -ItemType File (Join-Path $staging 'portable.flag') | Out-Null
    Write-Host "==> self-test $label ($(if ($elevated) { 'elevated' } else { 'unelevated' }))" -ForegroundColor Cyan
    $oldCompat = $env:__COMPAT_LAYER
    if (-not $elevated) { $env:__COMPAT_LAYER = 'RunAsInvoker' }
    try {
        $proc = Start-Process (Join-Path $staging 'ApexRig-Control.exe') -ArgumentList '--selftest' -PassThru
        if (-not $proc.WaitForExit(180000)) { $proc.Kill(); $proc.WaitForExit(); throw "Self-test $label timed out after 3 minutes." }
        $code = $proc.ExitCode
    }
    finally { $env:__COMPAT_LAYER = $oldCompat }
    $logFile = Join-Path $staging 'ApexRig-Data\selftest.log'
    $log = if (Test-Path $logFile) { @(Get-Content $logFile) } else { @() }
    $log | ForEach-Object { Write-Host "    $_" }
    if ($code -ne 0) { throw "Self-test $label failed (exit $code)." }
    if ($log | Where-Object { $_ -like 'SKIP etw*' }) {
        Write-Warning "Self-test ${label}: this machine refused kernel tracing, so the live ETW session was skipped (natives verified)."
    }
}

try {
    if (-not $SkipTests) {
        foreach ($p in 'tests/ApexRig.Core.Tests', 'tests/ApexRig.Catalog.Tests', 'tests/ApexRig.App.Tests') {
            Invoke-Checked "test $p" { dotnet test --project $p -c Release }
        }
    }

    # Portable: one self-contained exe.
    Invoke-Checked 'publish single-file (portable)' {
        dotnet publish src/ApexRig.App/ApexRig.App.csproj -p:PublishProfile=Release-x64 -p:DebugType=embedded -p:Version=$Version -o $publish
    }
    $published = @(Get-ChildItem $publish -Recurse -File | ForEach-Object { $_.FullName.Substring($publish.Length + 1) })
    if ($published.Count -ne 1 -or $published[0] -ne 'ApexRig-Control.exe') {
        throw "Single-file publish produced extra files: $($published -join ', '). See the TraceEvent fallback in docs/superpowers/specs/2026-12-02-phase4-packaging-releases-design.md section 5."
    }
    $exe = Join-Path $publish 'ApexRig-Control.exe'

    # Installer: a normal folder, so the installed (always elevated) app loads its code from admin-only Program Files
    # instead of a self-extraction folder in the user-writable %TEMP%.
    Invoke-Checked 'publish folder (installer)' {
        dotnet publish src/ApexRig.App/ApexRig.App.csproj -p:PublishProfile=Release-x64-folder -p:DebugType=embedded -p:Version=$Version -o $folder
    }
    foreach ($needed in 'ApexRig-Control.exe', 'ApexRig-Control.dll', 'amd64\KernelTraceControl.dll', 'amd64\msdia140.dll') {
        if (-not (Test-Path (Join-Path $folder $needed))) { throw "Folder publish is missing $needed" }
    }

    Invoke-SelfTest 'portable' $exe
    Invoke-SelfTest 'installer-layout' "$folder\*"

    # --- portable zip ---
    Copy-Item $exe $portable
    New-Item -ItemType File (Join-Path $portable 'portable.flag') | Out-Null
    Copy-Item $docs $portable
    $zip = Join-Path $OutDir "ApexRig-Control-$Version-portable-x64.zip"
    Remove-Item $zip -ErrorAction SilentlyContinue
    Compress-Archive -Path (Join-Path $portable '*') -DestinationPath $zip

    # --- installer ---
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found.' }
    Copy-Item $docs $folder
    Invoke-Checked 'installer' { & $iscc /Q "/DAppVersion=$Version" "/DPublishDir=$folder" "/O$OutDir" installer\ApexRig-Control.iss }
    $setup = Join-Path $OutDir "ApexRig-Control-$Version-setup-x64.exe"
    if (-not (Test-Path $setup)) { throw "Installer not found at $setup" }

    # --- checksums (sha256sum format: lowercase hex, two spaces, file name) ---
    $sums = Join-Path $OutDir 'SHA256SUMS.txt'
    $lines = foreach ($f in $zip, $setup) {
        '{0}  {1}' -f (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path $f -Leaf)
    }
    [IO.File]::WriteAllText($sums, ($lines -join "`n") + "`n")

    Write-Host "==> done" -ForegroundColor Green
    $zip, $setup, $sums | ForEach-Object { Write-Host "    $_" }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
