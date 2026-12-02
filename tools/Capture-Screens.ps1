<#
.SYNOPSIS
  Builds an unelevated, portable dev copy of ApexRig-Control and saves a screenshot of each page.
.DESCRIPTION
  The copy is built with tools\asinvoker.manifest (no UAC prompt) and runs in portable mode, so it never
  writes to ProgramData. It only navigates and optionally flips one toggle in the UI — Apply is never pressed,
  so nothing on the PC changes. The real elevated app is not driven by this tool.
.EXAMPLE
  pwsh tools/Capture-Screens.ps1 -Pages Dashboard,Tweaks -OutDir $env:TEMP\apexrig-shots -Toggle "Turn off Click to Do"
.EXAMPLE
  pwsh tools/Capture-Screens.ps1 -Pages NVIDIA -Tab Driver -OutDir $env:TEMP\apexrig-shots
#>
param(
    [string[]] $Pages = @('Dashboard', 'Tweaks', 'Presets', 'Impact', 'History & Restore', 'Settings'),
    [Parameter(Mandatory)] [string] $OutDir,
    [string] $Toggle = '',
    # A tab to open on each captured page (e.g. "Driver" on NVIDIA); saved as <page>-<tab>.png.
    [string] $Tab = '',
    [double] $Scale = 0.6,
    [int] $SettleMs = 1500
)
$ErrorActionPreference = 'Stop'
# "pwsh -File" passes "A,B" as a single string; accept both forms.
$Pages = @($Pages | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$repo = Split-Path $PSScriptRoot -Parent
$appDir = Join-Path $OutDir 'app'
New-Item -ItemType Directory -Force $OutDir | Out-Null

$manifest = Join-Path $PSScriptRoot 'asinvoker.manifest'
dotnet build (Join-Path $repo 'src/ApexRig.App') -c Debug "-p:ApplicationManifest=$manifest" -o $appDir | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Set-Content (Join-Path $appDir 'portable.flag') ''

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class ApexShot {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, IntPtr e);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  public struct RECT { public int L, T, R, B; }
}
"@
$AE = [System.Windows.Automation.AutomationElement]

function Find-ByName($root, [string] $name, [switch] $Toggleable) {
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    if ($Toggleable) {
        $t = New-Object System.Windows.Automation.PropertyCondition($AE::IsTogglePatternAvailableProperty, $true)
        $c = New-Object System.Windows.Automation.AndCondition($c, $t)
    }
    $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}

function Invoke-Element($el, $hwnd) {
    foreach ($pat in @([System.Windows.Automation.InvokePattern]::Pattern, [System.Windows.Automation.TogglePattern]::Pattern, [System.Windows.Automation.SelectionItemPattern]::Pattern)) {
        $o = $null
        if ($el.TryGetCurrentPattern($pat, [ref]$o)) {
            if ($o -is [System.Windows.Automation.InvokePattern]) { $o.Invoke() }
            elseif ($o -is [System.Windows.Automation.TogglePattern]) { $o.Toggle() }
            else { $o.Select() }
            return
        }
    }
    $b = $el.Current.BoundingRectangle
    [ApexShot]::SetForegroundWindow($hwnd) | Out-Null
    [ApexShot]::SetCursorPos([int]($b.X + $b.Width / 2), [int]($b.Y + $b.Height / 2)) | Out-Null
    Start-Sleep -Milliseconds 150
    [ApexShot]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); [ApexShot]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
}

function Save-Window($hwnd, [string] $path) {
    $r = New-Object ApexShot+RECT; [ApexShot]::GetWindowRect($hwnd, [ref]$r) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc()
    [ApexShot]::PrintWindow($hwnd, $hdc, 2) | Out-Null
    $g.ReleaseHdc($hdc); $g.Dispose()
    $scaled = New-Object System.Drawing.Bitmap $bmp, ([int]($bmp.Width * $Scale)), ([int]($bmp.Height * $Scale))
    $scaled.Save($path); $bmp.Dispose(); $scaled.Dispose()
}

$p = Start-Process -FilePath (Join-Path $appDir 'ApexRig-Control.exe') -PassThru
try {
    $deadline = (Get-Date).AddSeconds(30)
    while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300; $p.Refresh() }
    if ($p.MainWindowHandle -eq 0) { throw 'App window did not appear' }
    Start-Sleep -Seconds 3
    $hwnd = $p.MainWindowHandle
    $root = $AE::FromHandle($hwnd)
    foreach ($page in $Pages) {
        $nav = Find-ByName $root $page
        if (-not $nav) { Write-Warning "Nav item '$page' not found"; continue }
        Invoke-Element $nav $hwnd
        Start-Sleep -Milliseconds $SettleMs
        $p.Refresh()
        if (-not $p.Responding) { Write-Warning "App is not responding after opening '$page'" }
        if ($Toggle -and $page -eq 'Tweaks') {
            $t = Find-ByName $root $Toggle -Toggleable
            if ($t) { Invoke-Element $t $hwnd; Start-Sleep -Milliseconds 900 } else { Write-Warning "Toggle '$Toggle' not found" }
        }
        $name = $page
        if ($Tab) {
            $t = Find-ByName $root $Tab
            if ($t) { Invoke-Element $t $hwnd; Start-Sleep -Milliseconds $SettleMs; $name = "$page-$Tab" } else { Write-Warning "Tab '$Tab' not found on '$page'" }
        }
        $file = Join-Path $OutDir (($name -replace '[^A-Za-z0-9]+', '-') + '.png')
        Save-Window $hwnd $file
        Write-Output "saved $file"
    }
}
finally {
    if (-not $p.HasExited) { $p.Kill() }
}
