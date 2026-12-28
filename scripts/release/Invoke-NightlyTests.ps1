#requires -Version 7.0
<#
.SYNOPSIS
    Unattended nightly full test and static-gate runner on an isolated copy (CYRFLP-0243 item C).

.DESCRIPTION
    Copies the current working tree into %TEMP%\CyrFlip-nightly-<stamp>, clears CYRFLIP_SWEEP,
    and runs:
      1. pwsh -NoProfile -File build.ps1 -Fast
      2. dotnet build CyrFlip.sln -c Release --nologo
      3. dotnet test CyrFlip.sln -c Release --no-build --nologo --logger trx + Assert-TestRun.ps1 -AllowSkipped

    Logs results to temp/nightly-tests/last-run.json and history.jsonl. Tells the shared night
    reporter (scripts/harness.ps1 portfolio/night-report) that the run started and how it ended;
    the reporter keeps one open ticket for bugfix-nightly-red-tests.

    Exit codes:
      0 = all checks passed
      1 = one or more checks failed
#>
[CmdletBinding()]
param(
    [string] $RepoRoot,
    [string] $LogDir,
    [switch] $DryRun,
    [hashtable] $RunnerOverrides
)
$ErrorActionPreference = 'Stop'

if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot)
if (-not $LogDir) { $LogDir = Join-Path $RepoRoot 'temp\nightly-tests' }
if (-not $RunnerOverrides) { $RunnerOverrides = @{} }

$fileDoPath = Join-Path $RepoRoot 'scripts\FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoPath -PathType Leaf) { . $fileDoPath }

function New-NightlyDirectory([string]$Path) {
    if (Get-Command New-FileDoDirectory -ErrorAction SilentlyContinue) { New-FileDoDirectory -Path $Path -Permanent }
    else { New-Item -ItemType Directory -Path $Path -Force | Out-Null }
}

New-NightlyDirectory $LogDir
$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
$copyRoot = Join-Path ([IO.Path]::GetTempPath()) ("CyrFlip-nightly-$stamp-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))

# The shared night reporter (canon CANONR-0678) keeps the run state and the one open ticket.
function Invoke-NightReport([string]$Action, [string]$Verdict, [string]$FailureFile) {
    $check = 'bugfix-nightly-red-tests'
    if ($RunnerOverrides.ContainsKey('report')) {
        return & $RunnerOverrides['report'] @{ Action = $Action; Verdict = $Verdict; Check = $check; FailureFile = $FailureFile }
    }
    $harness = Join-Path $RepoRoot 'scripts\harness.ps1'
    $reportArgs = @('portfolio/night-report', '-Action', $Action, '-Project', 'cyrflip', '-ProjectRoot', $RepoRoot)
    if ($Action -eq 'Report') { $reportArgs += @('-Verdict', $Verdict) }
    if ($Verdict -eq 'red') { $reportArgs += @('-Check', $check, '-FailureFile', $FailureFile) }
    $output = @(& pwsh -NoProfile -File $harness @reportArgs 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    $output | Out-Host
    return @{ ExitCode = $code; Output = $output }
}

function Get-FailedTestsFromTrx([string]$TrxDir) {
    $failed = [System.Collections.Generic.List[string]]::new()
    $hasTrxDir = if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) {
        (Test-FileDoPaths -Path $TrxDir)[$TrxDir] -eq 'dir'
    } else {
        Test-Path -LiteralPath $TrxDir -PathType Container
    }
    if (-not $hasTrxDir) { return @() }
    $trxFiles = if (Get-Command Find-FileDoFile -ErrorAction SilentlyContinue) {
        @(Find-FileDoFile -Root $TrxDir -Name '*.trx')
    } else {
        @(Get-ChildItem -LiteralPath $TrxDir -Filter '*.trx' -Recurse -File | ForEach-Object { $_.FullName })
    }
    $texts = $null
    if ($trxFiles.Count -gt 0 -and (Get-Command Read-FileDoFiles -ErrorAction SilentlyContinue)) {
        # One batched read; if it fails, each file is read on its own below and only the bad one is skipped.
        try { $texts = Read-FileDoFiles -Path $trxFiles -As Raw } catch { }
    }
    foreach ($trx in $trxFiles) {
        try {
            [xml]$doc = if ($texts) { $texts[$trx] } else { Get-Content -LiteralPath $trx -Raw }
            $ns = New-Object System.Xml.XmlNamespaceManager($doc.NameTable)
            $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
            foreach ($node in $doc.SelectNodes('//t:UnitTestResult[@outcome="Failed"]', $ns)) {
                $tName = [string]$node.GetAttribute('testName')
                if ($tName) { $failed.Add($tName) }
            }
        }
        catch { }
    }
    return @($failed | Select-Object -Unique)
}

$failures = [System.Collections.Generic.List[string]]::new()
$failingItems = [System.Collections.Generic.List[string]]::new()
$failedTests = @()
$stepsSummary = [ordered]@{}
$savedSweep = $env:CYRFLIP_SWEEP
$env:CYRFLIP_SWEEP = $null

if (-not $DryRun) {
    try { $null = Invoke-NightReport 'Start' '' '' }
    catch { Write-Host "night-report failed: $($_.Exception.Message)" -ForegroundColor Yellow }
}

try {
    if ($RunnerOverrides.ContainsKey('copy')) {
        & $RunnerOverrides['copy'] @{ RepoRoot = $RepoRoot; CopyRoot = $copyRoot }
    }
    else {
        New-NightlyDirectory $copyRoot
        $excludeDirs = @('bin', 'obj', '.git', 'TestResults', 'temp', 'dist', 'stage', 'node_modules', '.vs', 'PLAN', 'artifacts', 'screenshots', 'store-listing-import', '__pycache__')
        if (Get-Command Copy-FileDoItem -ErrorAction SilentlyContinue) {
            Copy-FileDoItem -Source $RepoRoot -Destination $copyRoot -Replace -Permanent -ExcludeDir $excludeDirs
        } else {
            $rcArgs = @($RepoRoot, $copyRoot, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1', '/XD') + $excludeDirs
            & robocopy @rcArgs | Out-Null
            if ($LASTEXITCODE -ge 8) {
                throw "robocopy snapshot failed with exit $LASTEXITCODE."
            }
        }
    }

    # 1. Fast static gates
    $fastExit = 0
    if ($RunnerOverrides.ContainsKey('fast')) {
        $fastExit = [int](& $RunnerOverrides['fast'] @{ CopyRoot = $copyRoot })
    }
    else {
        Push-Location $copyRoot
        try {
            & pwsh -NoProfile -File (Join-Path $copyRoot 'build.ps1') -Fast
            $fastExit = $LASTEXITCODE
        }
        finally { Pop-Location }
    }
    $stepsSummary['fast'] = $fastExit
    if ($fastExit -ne 0) { $failures.Add("build.ps1 -Fast exited $fastExit"); $failingItems.Add('gate: build.ps1 -Fast') }

    # 2. Full solution build
    $buildExit = 0
    if ($RunnerOverrides.ContainsKey('build')) {
        $buildExit = [int](& $RunnerOverrides['build'] @{ CopyRoot = $copyRoot })
    }
    else {
        Push-Location $copyRoot
        try {
            & dotnet build (Join-Path $copyRoot 'CyrFlip.sln') -c Release --nologo
            $buildExit = $LASTEXITCODE
        }
        finally { Pop-Location }
    }
    $stepsSummary['build'] = $buildExit
    if ($buildExit -ne 0) { $failures.Add("dotnet build CyrFlip.sln exited $buildExit"); $failingItems.Add('gate: dotnet build CyrFlip.sln') }

    # 3. Full test suite (gated sweeps off)
    $trxDir = Join-Path $copyRoot 'TestResults-nightly'
    $testExit = 0
    $assertExit = 0
    if ($buildExit -eq 0) {
        if ($RunnerOverrides.ContainsKey('test')) {
            $tRes = & $RunnerOverrides['test'] @{ CopyRoot = $copyRoot; TrxDir = $trxDir }
            if ($tRes -is [System.Collections.IDictionary]) {
                $testExit = [int]$tRes['ExitCode']
                if ($tRes.Contains('FailedTests')) { $failedTests = @($tRes['FailedTests']) }
            }
            else {
                $testExit = [int]$tRes
            }
        }
        else {
            Push-Location $copyRoot
            try {
                & dotnet test (Join-Path $copyRoot 'CyrFlip.sln') -c Release --no-build --nologo --logger trx --results-directory $trxDir
                $testExit = $LASTEXITCODE
                & pwsh -NoProfile -File (Join-Path $copyRoot 'scripts\Assert-TestRun.ps1') -ResultsDirectory $trxDir -AllowSkipped
                $assertExit = $LASTEXITCODE
                $failedTests = Get-FailedTestsFromTrx $trxDir
                # The copy is removed below; a red run keeps its trx, the only record of why a test failed.
                if ($testExit -ne 0) {
                    $trxKeep = Join-Path $LogDir "trx-$stamp"
                    if (Get-Command Copy-FileDoItem -ErrorAction SilentlyContinue) {
                        if ((Test-FileDoPaths -Path $trxDir)[$trxDir] -eq 'dir') {
                            try { Copy-FileDoItem -Source $trxDir -Destination $trxKeep -Permanent }
                            catch { Write-Host "trx copy failed: $($_.Exception.Message)" -ForegroundColor Yellow }
                        }
                    }
                    elseif (Test-Path -LiteralPath $trxDir) {
                        Copy-Item -LiteralPath $trxDir -Destination $trxKeep -Recurse -ErrorAction SilentlyContinue
                    }
                }
            }
            finally { Pop-Location }
        }
        $stepsSummary['test'] = $testExit
        $stepsSummary['assertTestRun'] = $assertExit
        if ($testExit -ne 0) {
            $detail = if ($failedTests.Count -gt 0) { " (failed: $(($failedTests | Select-Object -First 10) -join ', '))" } else { '' }
            $failures.Add("dotnet test CyrFlip.sln exited $testExit$detail")
            if ($failedTests.Count -eq 0) { $failingItems.Add('gate: dotnet test CyrFlip.sln') }
            foreach ($t in $failedTests) { $failingItems.Add(("$t" -replace '\s+', ' ').Trim()) }
        }
        elseif ($assertExit -ne 0) {
            $failures.Add("Assert-TestRun.ps1 exited $assertExit")
            $failingItems.Add('gate: Assert-TestRun.ps1')
        }
    }
    else {
        $stepsSummary['test'] = 'skipped-build-failed'
    }
}
catch {
    $failures.Add("runner-exception: $($_.Exception.Message)")
    $failingItems.Add('gate: nightly runner exception')
}
finally {
    $env:CYRFLIP_SWEEP = $savedSweep
    if (Get-Command Remove-FileDoItem -ErrorAction SilentlyContinue) {
        Remove-FileDoItem -Path $copyRoot -Permanent -IgnoreErrors
    }
    elseif (Test-Path -LiteralPath $copyRoot) {
        Remove-Item -LiteralPath $copyRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$ticketAction = 'none'
$ticketId = $null
if ($DryRun) {
    if ($failures.Count -gt 0) {
        $ticketAction = 'dry-run'
        Write-Host 'Nightly run failed (-DryRun: night report skipped).' -ForegroundColor Yellow
    }
}
else {
    $verdict = 'green'
    $failureFile = ''
    if ($failures.Count -gt 0) {
        # No timestamps, exit codes or temp paths: the same failing set must compare equal across runs.
        $verdict = 'red'
        $failureFile = Join-Path $LogDir "nightly-failure-$stamp.txt"
        $failureLines = [string[]]@($failingItems | Sort-Object -CaseSensitive -Unique)
        if (Get-Command Write-FileDoText -ErrorAction SilentlyContinue) {
            Write-FileDoText -Path $failureFile -Content (-join @($failureLines | ForEach-Object { $_ + [Environment]::NewLine }))
        }
        else {
            [IO.File]::WriteAllLines($failureFile, $failureLines, [Text.UTF8Encoding]::new($false))
        }
    }
    try {
        $reported = Invoke-NightReport 'Report' $verdict $failureFile
        if ($reported.ExitCode -ne 0) {
            $ticketAction = "report-failed-exit-$($reported.ExitCode)"
        }
        elseif (($reported.Output -join "`n") -match '(?m)^night-report: \S+ red - ([A-Z]+-\d+) (filed|updated|is open)') {
            $ticketId = $Matches[1]
            $ticketAction = @{ 'filed' = 'filed'; 'updated' = 'updated'; 'is open' = 'deduped' }[$Matches[2]]
        }
    }
    catch {
        $ticketAction = 'report-failed'
        Write-Host "night-report failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

$record = [ordered]@{
    utc          = [DateTime]::UtcNow.ToString('o')
    ok           = ($failures.Count -eq 0)
    steps        = $stepsSummary
    failures     = @($failures)
    failedTests  = @($failedTests)
    ticketAction = $ticketAction
    ticketId     = $ticketId
}
$jsonLine = ConvertTo-Json -InputObject $record -Depth 5 -Compress
$lastRun = Join-Path $LogDir 'last-run.json'
$history = Join-Path $LogDir 'history.jsonl'
if (Get-Command Write-FileDoText -ErrorAction SilentlyContinue) {
    Write-FileDoText -Path $lastRun -Content (ConvertTo-Json -InputObject $record -Depth 5)
    Write-FileDoText -Path $history -Content ($jsonLine + "`n") -Mode Append
}
else {
    [IO.File]::WriteAllText($lastRun, (ConvertTo-Json -InputObject $record -Depth 5), [Text.UTF8Encoding]::new($false))
    [IO.File]::AppendAllText($history, ($jsonLine + "`n"), [Text.UTF8Encoding]::new($false))
}

if ($failures.Count -gt 0) {
    Write-Host "nightly-tests: FAIL ($($failures.Count)) - $($failures -join '; ')" -ForegroundColor Red
    exit 1
}

Write-Host 'nightly-tests: PASS' -ForegroundColor Green
exit 0
