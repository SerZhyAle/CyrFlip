<#
.SYNOPSIS
One entry point for the portable CyrFlip long-run soak test: starts the app,
watches it for hours, and renders a Markdown report with a PASS/FAIL verdict.

.DESCRIPTION
Shipped both in the repository (scripts/uitest/) and at the root of the
portable ZIP (CyrFlip-LongRun-*.zip). It resolves the watch script and the
app by relative path, so it works in both layouts without edits:
  * ZIP root : scripts/uitest/Test-LongRun.ps1 + app/CyrFlip.exe
  * repo     : Test-LongRun.ps1 beside this script + bin/SingleFile/CyrFlip.exe

Every run writes a fresh timestamped pair beside this script -
longrun-<stamp>.csv and report-<stamp>.md - so back-to-back runs never
overwrite each other. The verdict reuses the watch's own rules: FAIL on
handle growth past the limits or on process death; private bytes are
reported, never judged.

.EXAMPLE
pwsh -NoProfile -ExecutionPolicy Bypass -File Start-LongRun.ps1 -DurationMinutes 2 -SampleSeconds 10 -SkipHookCheck
#>
[CmdletBinding()]
param(
    [int]$DurationMinutes = 240,
    [int]$SampleSeconds = 30,
    [int]$GdiGrowthLimit = 200,
    [int]$UserGrowthLimit = 200,
    [switch]$SkipHookCheck,
    [int]$HookCheckTimeoutSeconds = 30,
    [int]$SettingsToggles = 0,
    [int]$ToggleGrowthLimit = 30
)

$ErrorActionPreference = 'Stop'

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$outDir = $PSScriptRoot
$fileDoCli = Join-Path $outDir 'scripts/FileDoCli.ps1'
if (-not (Test-Path -LiteralPath $fileDoCli)) {
    $fileDoCli = Join-Path (Split-Path -Parent $PSScriptRoot) 'FileDoCli.ps1'
}
$hasFileDoCli = Test-Path -LiteralPath $fileDoCli
if ($hasFileDoCli) { . $fileDoCli }
function Get-CyrFlipProcess {
    if ($hasFileDoCli) { return (Get-FileDoProcesses -Name @('CyrFlip') | Select-Object -First 1) }
    $p = Get-Process CyrFlip -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($p) { return [pscustomobject]@{ pid = $p.Id } }
    $null
}
$csvPath = Join-Path $outDir ("longrun-$stamp.csv")
$reportPath = Join-Path $outDir ("report-$stamp.md")

function Test-RunPaths([string[]]$paths) {
    if ($hasFileDoCli) { return (Test-FileDoPaths -Path $paths) }
    $map = @{}
    foreach ($p in $paths) { $map[$p] = if (Test-Path -LiteralPath $p) { 'file' } else { 'none' } }
    $map
}

# --- resolve the watch script (ZIP layout first, repo layout second) ----------------
$watch = Join-Path $outDir 'scripts/uitest/Test-LongRun.ps1'
$repoWatch = Join-Path $PSScriptRoot 'Test-LongRun.ps1'
$found = Test-RunPaths $watch, $repoWatch
if ($found[$watch] -eq 'none') { $watch = $repoWatch }
if ($found[$watch] -eq 'none') {
    throw "Test-LongRun.ps1 not found (looked in '$outDir/scripts/uitest/' and '$PSScriptRoot')."
}

# --- resolve the app, start it when it is not running --------------------------------
$app = Get-CyrFlipProcess
if (-not $app) {
    $exe = Join-Path $outDir 'app/CyrFlip.exe'
    $repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $repoExe = Join-Path $repo 'bin/SingleFile/CyrFlip.exe'
    $found = Test-RunPaths $exe, $repoExe
    if ($found[$exe] -eq 'none') { $exe = $repoExe }
    if ($found[$exe] -eq 'none') {
        throw 'CyrFlip is not running and no staged CyrFlip.exe was found to start.'
    }
    Write-Host "Starting $exe" -ForegroundColor Cyan
    Start-Process -FilePath $exe
    if ($hasFileDoCli) {
        if (Wait-FileDoProcess -Name 'CyrFlip' -Timeout '30s' -Poll '500ms') {
            $app = Get-CyrFlipProcess
        }
    }
    else {
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and -not $app) {
            Start-Sleep -Milliseconds 500
            $app = Get-CyrFlipProcess
        }
    }
    if (-not $app) { throw 'CyrFlip did not appear within 30 s after starting it.' }
}
Write-Host "Watching CyrFlip (pid $($app.pid)) for $DurationMinutes min, sampling every $SampleSeconds s" -ForegroundColor Cyan
Write-Host "  csv    : $csvPath"
Write-Host "  report : $reportPath"
Write-Host ''

# --- run the watch; a nonzero exit still gets its report ----------------------------
$watchArgs = @{
    DurationMinutes = $DurationMinutes
    SampleSeconds   = $SampleSeconds
    CsvPath         = $csvPath
    GdiGrowthLimit  = $GdiGrowthLimit
    UserGrowthLimit = $UserGrowthLimit
    HookCheckTimeoutSeconds = $HookCheckTimeoutSeconds
    SettingsToggles = $SettingsToggles
    ToggleGrowthLimit = $ToggleGrowthLimit
}
if ($SkipHookCheck) { $watchArgs['SkipHookCheck'] = $true }
& $watch @watchArgs
$watchExit = $LASTEXITCODE

# --- render report-<stamp>.md from the CSV ------------------------------------------
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('# CyrFlip long-run report')
$lines.Add('')
$lines.Add("- stamp    : $stamp")
$lines.Add("- duration : $DurationMinutes min, sampling every $SampleSeconds s")
$lines.Add("- limits   : GDI +$GdiGrowthLimit, USER +$UserGrowthLimit")
$lines.Add("- csv      : $(Split-Path -Leaf $csvPath)")
$lines.Add('')

$verdict = 'FAIL'
$verdictWhy = "the watch exited with code $watchExit"
$rows = @()
if ((Test-RunPaths $csvPath)[$csvPath] -ne 'none') {
    $rows = @(if ($hasFileDoCli) { (Read-FileDoFiles -Path $csvPath -As ContentLines)[$csvPath] | ConvertFrom-Csv } else { Import-Csv -LiteralPath $csvPath })
}
$survived = if ($hasFileDoCli) { Test-FileDoProcessRunning -Name 'CyrFlip' } else { $null -ne (Get-CyrFlipProcess) }
if ($rows.Count -ge 2) {
    $baseline = $rows[1]
    $last = $rows[$rows.Count - 1]
    $gdiGrowth = [int]$last.GdiObjects - [int]$baseline.GdiObjects
    $userGrowth = [int]$last.UserObjects - [int]$baseline.UserObjects
    $peakGdi = ($rows | Measure-Object GdiObjects -Maximum).Maximum
    $peakUser = ($rows | Measure-Object UserObjects -Maximum).Maximum
    $lines.Add("samples      : $($rows.Count)")
    $lines.Add("GDI objects  : $($baseline.GdiObjects) -> $($last.GdiObjects) (peak $peakGdi, growth $gdiGrowth, limit +$GdiGrowthLimit)")
    $lines.Add("USER objects : $($baseline.UserObjects) -> $($last.UserObjects) (peak $peakUser, growth $userGrowth, limit +$UserGrowthLimit)")
    $lines.Add("private bytes: $([int64]$baseline.PrivateBytes / 1KB) KB -> $([int64]$last.PrivateBytes / 1KB) KB (reported, not judged)")
    $lines.Add("threads      : $($baseline.Threads) -> $($last.Threads)")
    $lines.Add("process      : $(if ($survived) { 'survived the run' } else { 'did NOT survive the run' })")
    $lines.Add('')
    $over = New-Object System.Collections.Generic.List[string]
    if ($gdiGrowth -gt $GdiGrowthLimit) { $over.Add("GDI handles grew by $gdiGrowth (limit $GdiGrowthLimit)") }
    if ($userGrowth -gt $UserGrowthLimit) { $over.Add("USER handles grew by $userGrowth (limit $UserGrowthLimit)") }
    if (-not $survived) { $over.Add('the CyrFlip process did not survive the run') }
    if (($watchExit -eq 0 -or $watchExit -eq 3) -and $over.Count -eq 0) {
        $verdict = if ($watchExit -eq 3) { 'PASS WITH ADVISORIES' } else { 'PASS' }
        $verdictWhy = if ($watchExit -eq 3) { 'handle growth within limits and the process survived (with advisories)' } else { 'handle growth within limits and the process survived' }
    }
    elseif ($over.Count -gt 0) {
        $verdictWhy = ($over -join '; ')
    }
}
else {
    $lines.Add("samples      : $($rows.Count) (too few to judge)")
    $lines.Add("process      : $(if ($survived) { 'still running' } else { 'not running' })")
    $lines.Add('')
}
$lines.Add("verdict : $verdict ($verdictWhy)")
$lines.Add('')
if ($hasFileDoCli) {
    # A BOM only under Windows PowerShell 5.1, as Set-Content -Encoding UTF8 does.
    Write-FileDoText -Path $reportPath -Content (($lines -join [Environment]::NewLine) + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
}
else { $lines | Set-Content -LiteralPath $reportPath -Encoding UTF8 }

Write-Host ''
Write-Host "LongRun ${stamp}: $verdict ($verdictWhy)" -ForegroundColor $(if ($verdict -eq 'PASS') { 'Green' } else { 'Red' })
Write-Host "Report: $reportPath"
exit $watchExit
