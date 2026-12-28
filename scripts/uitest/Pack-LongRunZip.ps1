<#
.SYNOPSIS
Packs the portable CyrFlip long-run soak test into dist/longrun/CyrFlip-LongRun-<ver>.zip.

.DESCRIPTION
Assembles the ZIP from already-built outputs plus the existing watch scripts:
the staged x64 app (bin/SingleFile/CyrFlip.exe, with cyrflip.com when the
stage ships one), the watch (Test-LongRun.ps1), the runner (Start-LongRun.ps1),
the helpers (CyrFlip.UiTest.psm1, TargetWindow.ps1, CheckVerdict.psm1), and the
instruction (README-LongRun.txt). Inside the ZIP the repo-relative layout is
kept (scripts/uitest/, scripts/checks/) so the watch's own module imports keep
working; the runner is additionally copied to the ZIP root as the entry point.

.EXAMPLE
pwsh -NoProfile -File scripts/uitest/Pack-LongRunZip.ps1
#>
[CmdletBinding()]
param(
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')

$exe = Join-Path $repo 'bin/SingleFile/CyrFlip.exe'
$com = Join-Path $repo 'bin/SingleFile/cyrflip.com'
$built = Test-FileDoPaths -Path $exe, $com
if ($built[$exe] -eq 'none') {
    throw "Staged app not found: $exe. Publish the x64 Release build first."
}
if (-not $Version) {
    $product = (Get-FileDoFileVersion -Path $exe).ProductVersion
    if ($product -match '^\d+\.\d+\.\d+\.\d+') { $Version = $Matches[0] }
    else { $Version = Get-Date -Format 'yyyyMMdd-HHmm' }
}

$files = @(
    'scripts/uitest/Test-LongRun.ps1',
    'scripts/uitest/Start-LongRun.ps1',
    'scripts/uitest/CyrFlip.UiTest.psm1',
    'scripts/uitest/TargetWindow.ps1',
    'scripts/uitest/README-LongRun.txt',
    'scripts/checks/CheckVerdict.psm1',
    'scripts/FileDoCli.ps1'
)
$inputs = Test-FileDoPaths -Path @($files | ForEach-Object { Join-Path $repo $_ })
foreach ($f in $files) {
    if ($inputs[(Join-Path $repo $f)] -eq 'none') {
        throw "Pack input missing: $f."
    }
}

$stage = Join-Path $repo 'temp/CYRFLP-0284/pack'
Remove-FileDoItem -Path $stage -Permanent
New-FileDoDirectory -Path $stage -Permanent

New-FileDoDirectory -Path (Join-Path $stage 'app') -Permanent

Copy-FileDoItem -Source $exe -Destination (Join-Path $stage 'app/CyrFlip.exe') -Replace -Permanent
if ($built[$com] -ne 'none') {
    Copy-FileDoItem -Source $com -Destination (Join-Path $stage 'app/cyrflip.com') -Replace -Permanent
}
foreach ($f in $files) {
    $dest = Join-Path $stage $f
    New-FileDoDirectory -Path (Split-Path -Parent $dest) -Permanent
    Copy-FileDoItem -Source (Join-Path $repo $f) -Destination $dest -Replace -Permanent
}
Copy-FileDoItem -Source (Join-Path $stage 'scripts/uitest/Start-LongRun.ps1') -Destination (Join-Path $stage 'Start-LongRun.ps1') -Replace -Permanent
Copy-FileDoItem -Source (Join-Path $stage 'scripts/uitest/README-LongRun.txt') -Destination (Join-Path $stage 'README-LongRun.txt') -Replace -Permanent

$outDir = Join-Path $repo 'dist/longrun'
New-FileDoDirectory -Path $outDir -Permanent
$zip = Join-Path $outDir "CyrFlip-LongRun-$Version.zip"
Remove-FileDoItem -Path $zip -Permanent
New-FileDoZip -Source $stage -Destination $zip

Remove-FileDoItem -Path $stage -Permanent
Write-Host "Packed: $zip"
