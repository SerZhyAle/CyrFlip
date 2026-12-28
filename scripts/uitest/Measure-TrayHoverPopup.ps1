<#
.SYNOPSIS
Tray hover x200: USER / GDI / kernel handles and render latency of TrayHotkeysPopup over 200
renders (ticket CYRFLP-0061, scene SC47).

.DESCRIPTION
Runs in Windows PowerShell 5.1 (-sta) against the built net48 CyrFlip.exe, off-screen at
(-32000, -32000) with no registry writes and no mouse movement:
  * builds an in-memory AppConfig with all chord modules enabled plus a populated TrayChordList;
  * creates TrayHotkeysPopup(-Language), warms up -Warmup render cycles of
    SetModel + Show + DoEvents + Hide, forces GC, and snapshots USER / GDI / kernel handles and
    managed heap;
  * loops -Iterations cycles, measuring render latency and checking after each Show() that
    GetForegroundWindow() never became the popup's Handle (ShowWithoutActivation);
  * diffs handles after GC and again after Dispose() + DoEvents() + GC;
  * fails (exit 1) if USER handles or GDI handles grew after warmup, or if the popup ever stole
    the foreground.

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-TrayHoverPopup.ps1
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 2000)][int]$Iterations = 200,
    [ValidateRange(0, 100)][int]$Warmup = 10,
    [ValidateRange(0, 100)][int]$HandleGrowthLimit = 10,
    [string]$Language = 'English',
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath,
    [string]$OutJson
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'uitest/Measure-TrayHoverPopup'

$exe = if ($ExePath) { $ExePath } else { Join-Path $repo "src\CyrFlip\bin\$Configuration\net48\CyrFlip_x86.exe" }
if ((Test-FileDoPaths -Path $exe)[$exe] -eq 'none') {
    Add-CheckFinding -Severity notverified -Name 'not-built' -Reason "no build at $exe"
    Complete-Check
}
$exe = (Resolve-Path -LiteralPath $exe).Path
$ps51 = Join-Path $env:SystemRoot 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
if ((Test-FileDoPaths -Path $ps51)[$ps51] -eq 'none') {
    Add-CheckFinding -Severity notverified -Name 'no-windows-powershell' -Reason 'the net48 exe is loaded by Windows PowerShell 5.1, which is missing'
    Complete-Check
}

$sysInfo = Get-FileDoSystemInfo
$cpu = if ($sysInfo -and $sysInfo.processorName) { ([string]$sysInfo.processorName).Trim() } else { (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim() }
$ramBytes = if ($sysInfo -and $sysInfo.totalPhysicalBytes) { [double]$sysInfo.totalPhysicalBytes } else { [double](Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory }
$ramGb = [math]::Round($ramBytes / 1GB, 1)
Write-Host "machine: $env:COMPUTERNAME | $cpu | $ramGb GB | Windows $([Environment]::OSVersion.Version)"
$exeVersion = (Get-FileDoFileVersion -Path $exe).FileVersion
Write-Host "exe:     $exe $exeVersion"

$probe = @'
param($Exe, [int]$Iterations, [int]$Warmup, [string]$Language)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$bf = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType("CyrFlip.$name", $true) }

if (-not ('Sc47Native' -as [type])) {
    Add-Type -TypeDefinition '
using System;
using System.Runtime.InteropServices;
public static class Sc47Native {
    [DllImport("user32.dll")]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
    [DllImport("kernel32.dll")]
    public static extern bool GetProcessHandleCount(IntPtr hProcess, out uint pdwHandleCount);
    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
}
'
}

$tConfig    = T 'AppConfig'
$tConv      = T 'LayoutConversionProfile'
$tTrans     = T 'TranslationProfile'
$tChordList = T 'TrayChordList'
$tPopup     = T 'TrayHotkeysPopup'
$tLoc       = T 'Localization'

# Resolve Language endonym -> code if needed
$codes = [string[]]$tLoc.GetField('Codes', $bf).GetValue($null)
$names = [string[]]$tLoc.GetField('Names', $bf).GetValue($null)
$langCode = 'en'
for ($i = 0; $i -lt $codes.Count; $i++) {
    if ($codes[$i] -ieq $Language -or $names[$i] -ieq $Language) { $langCode = $codes[$i]; break }
}

$cfg = [Activator]::CreateInstance($tConfig, $true)
$cfg.EnableHotkeys = $true
$cfg.EnableClipboardHistory = $true
$cfg.EnableQuickNotes = $true
$cfg.EnableSymbols = $true
$cfg.EnableTrafficLight = $true
$cfg.EnableContextMenu = $true
$cfg.EnableTranslate = $true
$cfg.EnableExchangeClipboard = $true

$conv = [Activator]::CreateInstance($tConv)
$conv.SourceKlid = '00000409'; $conv.TargetKlid = '00000419'; $conv.Hotkey = 'Ctrl+Shift+F12'; $conv.Enabled = $true
$cfg.LayoutConversionProfiles.Add($conv)

$tr = [Activator]::CreateInstance($tTrans)
$tr.TargetLang = 'ru'; $tr.Hotkey = 'Ctrl+Shift+F10'; $tr.Enabled = $true
$cfg.TranslateProfiles.Add($tr)

$buildMethod = $tChordList.GetMethod('Build', $bf)
$model = $buildMethod.Invoke($null, @($cfg, $null, $null, '3', $langCode, $null, $null))

function Snap {
    [System.Windows.Forms.Application]::DoEvents()
    [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect()
    $proc = [Sc47Native]::GetCurrentProcess()
    $gdi = [Sc47Native]::GetGuiResources($proc, 0)
    $usr = [Sc47Native]::GetGuiResources($proc, 1)
    [uint32]$kh = 0
    [void][Sc47Native]::GetProcessHandleCount($proc, [ref]$kh)
    $managed = [GC]::GetTotalMemory($true)
    [pscustomobject]@{ Gdi = [int]$gdi; User = [int]$usr; Kernel = [int]$kh; Managed = [long]$managed }
}

$popupCtor = $tPopup.GetConstructor($bf, $null, @([string]), $null)
$popup = $popupCtor.Invoke(@($langCode))
try {
    $popup.Location = New-Object System.Drawing.Point(-32000, -32000)
    $null = $popup.Handle

    for ($i = 0; $i -lt $Warmup; $i++) {
        $popup.SetModel($model, $null)
        $popup.Show()
        [System.Windows.Forms.Application]::DoEvents()
        $popup.Hide()
    }
    $before = Snap

    $times = New-Object double[] $Iterations
    $focusSteals = 0
    $sw = New-Object Diagnostics.Stopwatch
    for ($i = 0; $i -lt $Iterations; $i++) {
        $sw.Restart()
        $popup.SetModel($model, $null)
        $popup.Show()
        [System.Windows.Forms.Application]::DoEvents()
        $sw.Stop()
        $times[$i] = $sw.Elapsed.TotalMilliseconds
        if ([Sc47Native]::GetForegroundWindow() -eq $popup.Handle) { $focusSteals++ }
        $popup.Hide()
    }
    $after = Snap
}
finally {
    if ($popup) { $popup.Dispose() }
}
$afterDispose = Snap

$sorted = $times | Sort-Object
$med = $sorted[[int][Math]::Floor(($sorted.Count - 1) / 2)]
$p95 = $sorted[[int][Math]::Floor(($sorted.Count - 1) * 0.95)]
$max = $sorted[$sorted.Count - 1]

'RESULT|{0}|{1}|{2:F2}|{3:F2}|{4:F2}|{5}|{6}|{7}|{8}|{9}|{10}|{11}|{12}|{13}|{14}' -f `
    $Iterations, $model.AllRows.Count, $med, $p95, $max, $focusSteals, `
    ($after.User - $before.User), ($after.Gdi - $before.Gdi), ($after.Kernel - $before.Kernel), ($after.Managed - $before.Managed), `
    $before.User, $after.User, $afterDispose.User, $before.Gdi, $afterDispose.Gdi
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc47-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $work -Permanent
$total = [Diagnostics.Stopwatch]::StartNew()
try {
    $probeFile = Join-Path $work 'sc47-probe.ps1'
    Write-FileDoText -Path $probeFile -Content ($probe + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $lines = & $ps51 -sta -NoProfile -ExecutionPolicy Bypass -File $probeFile -Exe $exe -Iterations $Iterations -Warmup $Warmup -Language $Language 2>&1
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        Add-CheckFinding -Severity fail -Name 'probe-run' -Reason ("the probe failed (exit $exitCode): " + (($lines | Select-Object -Last 6) -join ' | '))
        Complete-Check
    }

    $resLine = $lines | Where-Object { "$_" -like 'RESULT|*' } | Select-Object -First 1
    if (-not $resLine) {
        Add-CheckFinding -Severity fail -Name 'no-result' -Reason ('probe returned no RESULT line: ' + (($lines | Select-Object -Last 4) -join ' | '))
        Complete-Check
    }
    $p = "$resLine".Split('|')
    $res = [pscustomobject]@{
        Iterations       = [int]$p[1]
        Rows             = [int]$p[2]
        MedianMs         = [double]$p[3]
        P95Ms            = [double]$p[4]
        MaxMs            = [double]$p[5]
        FocusSteals      = [int]$p[6]
        UserDelta        = [int]$p[7]
        GdiDelta         = [int]$p[8]
        KernelDelta      = [int]$p[9]
        HeapDeltaBytes   = [long]$p[10]
        UserBefore       = [int]$p[11]
        UserAfter        = [int]$p[12]
        UserAfterDispose = [int]$p[13]
        GdiBefore        = [int]$p[14]
        GdiAfterDispose  = [int]$p[15]
    }

    Write-Host ''
    Write-Host ("iterations=$($res.Iterations) rows=$($res.Rows) median=$($res.MedianMs) ms p95=$($res.P95Ms) ms max=$($res.MaxMs) ms focusSteals=$($res.FocusSteals)")
    Write-Host ("handles after warmup: USER=$($res.UserBefore)->$($res.UserAfter) (delta $($res.UserDelta), afterDispose=$($res.UserAfterDispose)); GDI delta=$($res.GdiDelta) (before=$($res.GdiBefore), afterDispose=$($res.GdiAfterDispose)); Kernel delta=$($res.KernelDelta); Heap=$([math]::Round($res.HeapDeltaBytes / 1KB, 1)) KB")

    if ($res.UserDelta -gt $HandleGrowthLimit) {
        Add-CheckFinding -Severity fail -Name 'user-handle-leak' -Reason "expected: USER handle delta <= $HandleGrowthLimit over $($res.Iterations) renders | actual: $($res.UserDelta) ($($res.UserBefore) -> $($res.UserAfter))"
    }
    if ($res.GdiDelta -gt $HandleGrowthLimit) {
        Add-CheckFinding -Severity fail -Name 'gdi-handle-leak' -Reason "expected: GDI handle delta <= $HandleGrowthLimit over $($res.Iterations) renders | actual: $($res.GdiDelta) ($($res.GdiBefore) -> $($res.GdiAfterDispose) after dispose)"
    }
    if ($res.FocusSteals -gt 0) {
        Add-CheckFinding -Severity fail -Name 'focus-stolen' -Reason "expected: 0 foreground steals | actual: $($res.FocusSteals)"
    }
    if ($res.MaxMs -gt 150) {
        Add-CheckFinding -Severity advisory -Name 'render-over-b1' -Reason "max render latency $($res.MaxMs) ms exceeded B-1 (150 ms)"
    }

    if ($OutJson) {
        $dir = Split-Path -Parent $OutJson
        if ($dir) { New-FileDoDirectory -Path $dir -Permanent }
        [ordered]@{
            scene = 'SC47'; machine = $env:COMPUTERNAME; cpu = $cpu; ramGb = $ramGb
            exe = $exeVersion; measuredAt = (Get-Date).ToUniversalTime().ToString('o')
            result = $res
        } | ConvertTo-Json -Depth 4 | ForEach-Object { Write-FileDoText -Path $OutJson -Content ($_ + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6) }
    }
}
finally {
    Remove-FileDoItem -Path $work -Permanent -IgnoreErrors
    Write-Host ("total {0:F1} s" -f $total.Elapsed.TotalSeconds)
}

Complete-Check
