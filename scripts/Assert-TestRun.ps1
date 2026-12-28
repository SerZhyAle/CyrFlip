<#
.SYNOPSIS
    Fails when a `dotnet test` run executed no tests, or fewer than a floor (ticket S0029 RB-6).

.DESCRIPTION
    `dotnet test` exits 0 when discovery finds nothing - a broken test adapter, a filter that matches
    nothing, an assembly that failed to load - and a green run that ran zero tests is exactly what a
    preflight must not accept. Every caller runs `dotnet test` with a TRX logger into a fresh folder and
    then this script, which sums the `executed` counters of the TRX files found there.

    The floor sits well below the real count (about 1200 in September 2026): it exists to catch "almost
    nothing ran", not to be bumped with every new test.

.EXAMPLE
    dotnet test CyrFlip.sln -c Release --no-build --logger trx --results-directory $dir
    & scripts\Assert-TestRun.ps1 -ResultsDirectory $dir
#>
param(
    [Parameter(Mandatory = $true)][string]$ResultsDirectory,
    [int]$Floor = 1000,
    # Owner waiver (2026-10-24, release.ps1, release.yml, ci.yml): the 13-language UI sweeps never run there, so
    # tests that did not execute are named on the console instead of turning the verdict into COULD NOT VERIFY.
    # A failure, an empty run or a run below the floor still fails.
    [switch]$AllowSkipped
)

$ErrorActionPreference = 'Stop'
$fileDoPath = Join-Path $PSScriptRoot 'FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoPath -PathType Leaf) { . $fileDoPath }
Import-Module (Join-Path $PSScriptRoot 'checks/CheckVerdict.psm1') -Force
Set-CheckSubject 'test-run'

try {
$resultsExists = if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) {
    (Test-FileDoPaths -Path @($ResultsDirectory))[$ResultsDirectory] -eq 'dir'
} else {
    Test-Path -LiteralPath $ResultsDirectory -PathType Container
}
$files = if (-not $resultsExists) {
    @()
} elseif (Get-Command Find-FileDoFile -ErrorAction SilentlyContinue) {
    @(Find-FileDoFile -Root $ResultsDirectory -Name '*.trx')
} else {
    @(Get-ChildItem -Path $ResultsDirectory -Filter '*.trx' -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
}
if ($files.Count -eq 0) { throw 'The test run produced no TRX results.' }

$executed = 0
$failed = 0
$skipped = 0
$gcEncoding = if ($PSVersionTable.PSVersion.Major -ge 6) { [Text.Encoding]::UTF8 } else { [Text.Encoding]::Default }
$texts = if (Get-Command Read-FileDoFiles -ErrorAction SilentlyContinue) {
    Read-FileDoFiles -Path $files -As Raw -Encoding $gcEncoding
}
foreach ($file in $files) {
    [xml]$trx = if ($texts) { $texts[$file] } else { Get-Content -LiteralPath $file -Raw }
    $counters = $trx.TestRun.ResultSummary.Counters
    if (-not $counters) { throw "TRX '$([IO.Path]::GetFileName($file))' has no ResultSummary counters." }
    $executed += [int]$counters.executed
    $failed += [int]$counters.failed
    $skipped += [int]$counters.notExecuted
}

if ($executed -gt 0 -and $executed -lt $Floor) { Add-CheckFinding -Severity fail -Name 'test-floor' -Reason "Executed $executed tests, below the floor of $Floor." }
if ($failed -gt 0) { Add-CheckFinding -Severity fail -Name 'failed-tests' -Reason "The TRX reports $failed failed test(s)." }

if ($AllowSkipped -and $skipped -gt 0) {
    Write-Host "Waived: $skipped test(s) did not execute (-AllowSkipped; the UI sweeps run only by hand)." -ForegroundColor Yellow
}

Complete-Check -RunCount $executed -SkippedCount $skipped -AllowSkipped:$AllowSkipped
}
catch {
    Add-CheckFinding -Severity notverified -Name 'trx-results' -Reason $_.Exception.Message
    Complete-Check
}
