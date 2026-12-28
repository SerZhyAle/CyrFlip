# Operator-invoked: draws the hand-drawn windows (ModernUiBoundary.HandDrawnWindows, CYRFLP-0181) off screen in the 64-bit
# and in the x86 edition from one fixed set of data and compares the pictures pixel by pixel. Nothing is visible on the desktop
# and no user setting, clipboard or file is read. Exit 0 = every pair is equal within -Tolerance, 1 = a difference, 2 = no pictures.
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$Language = 'English',
    [string]$Output = '',
    # The share of pixels, in per cent, that may differ in one picture.
    [double]$Tolerance = 0.0,
    # A colour channel that differs by less is the two runtimes' text smoothing, which nobody can see.
    [int]$Shade = 32,
    [switch]$NoBuild,
    # Also on every monitor of this computer, fully transparent: the scale the product is used at, and the move between monitors.
    [switch]$Monitors
)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Output) { $Output = Join-Path $repo ('dist\hand-drawn-windows' + $(if ($Monitors) { '-monitors' })) }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)   # the test host has a folder of its own
$editions = [ordered]@{ x64 = 'tests\CyrFlip.Modern.Tests\CyrFlip.Modern.Tests.csproj'; x86 = 'tests\CyrFlip.Tests\CyrFlip.Tests.csproj' }
$saved = @{}
foreach ($name in 'CYRFLIP_SWEEP', 'CYRFLIP_SHOTS_DIR', 'CYRFLIP_SHOTS_LANGUAGE', 'CYRFLIP_SHOTS_MONITORS') { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    $env:CYRFLIP_SWEEP = 'full'
    $env:CYRFLIP_SHOTS_LANGUAGE = $Language
    $env:CYRFLIP_SHOTS_MONITORS = if ($Monitors) { '1' } else { '' }
    foreach ($edition in $editions.Keys) {
        $folder = Join-Path $Output $edition
        New-FileDoDirectory -Path $folder -Permanent
        foreach ($png in @(Get-FileDoList -Path $folder -Name '*.png' -Type file)) { Remove-FileDoItem -Path $png.fullPath -Permanent }
        $env:CYRFLIP_SHOTS_DIR = $folder
        $arguments = @('test', (Join-Path $repo $editions[$edition]), '-c', $Configuration, '--nologo', '-v', 'q',
            '--filter', 'FullyQualifiedName=CyrFlip.Tests.Shared.HandDrawnWindowShotsEntry.SaveFromEnvironment')
        if ($NoBuild) { $arguments += '--no-build' }
        & dotnet @arguments | Where-Object { $_ -notmatch ': warning ' } | Write-Host
        if ($LASTEXITCODE -ne 0) { Write-Host "hand-drawn-windows: the $edition run failed ($LASTEXITCODE)"; exit 2 }
    }
}
finally { foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) } }

Add-Type -AssemblyName System.Drawing
$failed = 0; $pairs = 0
$pictures = @(Get-FileDoList -Path (Join-Path $Output 'x86') -Name '*.png' -Type file | Sort-Object name)
$others = @{}
if ($pictures.Count) { $others = Test-FileDoPaths -Path @($pictures | ForEach-Object { Join-Path $Output "x64\$($_.name)" }) }
foreach ($picture in $pictures) {
    $pairs++
    $other = Join-Path $Output "x64\$($picture.name)"
    if ($others[$other] -eq 'none') { $failed++; Write-Host "MISSING $($picture.name): no 64-bit picture"; continue }
    $a = [System.Drawing.Bitmap]::new($picture.fullPath); $b = [System.Drawing.Bitmap]::new($other)
    try {
        if ($a.Size -ne $b.Size) {
            $failed++; Write-Host ("SIZE    {0}: x86 {1}x{2}, x64 {3}x{4}" -f $picture.name, $a.Width, $a.Height, $b.Width, $b.Height); continue
        }
        $area = [System.Drawing.Rectangle]::new(0, 0, $a.Width, $a.Height)
        $format = [System.Drawing.Imaging.PixelFormat]::Format32bppArgb
        $bytes = $a.Width * $a.Height * 4
        $one = [byte[]]::new($bytes); $two = [byte[]]::new($bytes)
        $lock = $a.LockBits($area, 'ReadOnly', $format); [Runtime.InteropServices.Marshal]::Copy($lock.Scan0, $one, 0, $bytes); $a.UnlockBits($lock)
        $lock = $b.LockBits($area, 'ReadOnly', $format); [Runtime.InteropServices.Marshal]::Copy($lock.Scan0, $two, 0, $bytes); $b.UnlockBits($lock)
        $different = 0
        if (-not [System.Linq.Enumerable]::SequenceEqual($one, $two)) {
            for ($i = 0; $i -lt $bytes; $i += 4) {
                if ([Math]::Abs($one[$i] - $two[$i]) -gt $Shade -or [Math]::Abs($one[$i + 1] - $two[$i + 1]) -gt $Shade -or
                    [Math]::Abs($one[$i + 2] - $two[$i + 2]) -gt $Shade) { $different++ }
            }
        }
        $share = 100.0 * $different / ($a.Width * $a.Height)
        $verdict = if ($share -le $Tolerance) { 'EQUAL  ' } else { $failed++; 'DIFFERS' }
        Write-Host ("{0} {1}: {2}x{3}, {4} pixels ({5:0.00} %)" -f $verdict, $picture.name, $a.Width, $a.Height, $different, $share)
    }
    finally { $a.Dispose(); $b.Dispose() }
}
if ($pairs -eq 0) { Write-Host 'hand-drawn-windows: COULD NOT VERIFY (no pictures were drawn)'; exit 2 }
Write-Host ("hand-drawn-windows: {0} ({1} pairs, {2} different) - {3}" -f $(if ($failed) { 'FAIL' } else { 'PASS' }), $pairs, $failed, $Output)
exit $(if ($failed) { 1 } else { 0 })
