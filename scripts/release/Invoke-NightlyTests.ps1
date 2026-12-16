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

    Logs results to temp/nightly-tests/last-run.json and history.jsonl. When any check fails,
    inspects PLAN/spec-catalog.jsonl: if no open ticket (status not Verified/Archived) exists for
    bugfix-nightly-red-tests, files one Draft ticket via scripts/harness.ps1 portfolio/spec-draft.
    When an open ticket already exists, does not file a duplicate.

    Exit codes:
      0 = all checks passed
      1 = one or more checks failed
#>
[CmdletBinding()]
param(
    [string] $RepoRoot,
    [string] $CatalogFile,
    [string] $LogDir,
    [switch] $DryRun,
    [hashtable] $RunnerOverrides
)
$ErrorActionPreference = 'Stop'

if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot)
if (-not $CatalogFile) { $CatalogFile = Join-Path $RepoRoot 'PLAN\spec-catalog.jsonl' }
if (-not $LogDir) { $LogDir = Join-Path $RepoRoot 'temp\nightly-tests' }
if (-not $RunnerOverrides) { $RunnerOverrides = @{} }

$fileDoPath = Join-Path $RepoRoot 'scripts\FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoPath -PathType Leaf) { . $fileDoPath }

New-Item -ItemType Directory -Path $LogDir -Force | Out-Null
$stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
$copyRoot = Join-Path ([IO.Path]::GetTempPath()) ("CyrFlip-nightly-$stamp-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))

function Find-OpenNightlyTicket([string]$CatalogPath) {
    if (-not (Test-Path -LiteralPath $CatalogPath -PathType Leaf)) { return $null }
    foreach ($line in [IO.File]::ReadAllLines($CatalogPath)) {
        $trimmed = $line.Trim()
        if (-not $trimmed) { continue }
        try {
            $rec = $trimmed | ConvertFrom-Json -ErrorAction Stop
        }
        catch { continue }
        $status = [string]$rec.status
        if ($status -in @('Verified', 'Archived')) { continue }
        $name = [string]$rec.name
        $file = [string]$rec.file
        if ($name -like 'bugfix-nightly-red-tests*' -or $file -like '*bugfix-nightly-red-tests*') {
            return [string]$rec.id
        }
    }
    return $null
}

function Get-FailedTestsFromTrx([string]$TrxDir) {
    $failed = [System.Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $TrxDir -PathType Container)) { return @() }
    foreach ($trx in Get-ChildItem -LiteralPath $TrxDir -Filter '*.trx' -Recurse -File) {
        try {
            [xml]$doc = Get-Content -LiteralPath $trx.FullName -Raw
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
$failedTests = @()
$stepsSummary = [ordered]@{}
$savedSweep = $env:CYRFLIP_SWEEP
$env:CYRFLIP_SWEEP = $null

try {
    if ($RunnerOverrides.ContainsKey('copy')) {
        & $RunnerOverrides['copy'] @{ RepoRoot = $RepoRoot; CopyRoot = $copyRoot }
    }
    else {
        New-Item -ItemType Directory -Path $copyRoot -Force | Out-Null
        # filedo copy mirrors files/folders without directory-exclusion filters, so robocopy /XD
        # is used here to copy the working tree without build, git, or scratch directories.
        $excludeDirs = @('bin', 'obj', '.git', 'TestResults', 'temp', 'dist', 'stage', 'node_modules', '.vs', 'PLAN', 'artifacts', 'screenshots', 'store-listing-import', '__pycache__')
        $rcArgs = @($RepoRoot, $copyRoot, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1', '/XD') + $excludeDirs
        & robocopy @rcArgs | Out-Null
        if ($LASTEXITCODE -ge 8) {
            throw "robocopy snapshot failed with exit $LASTEXITCODE."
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
    if ($fastExit -ne 0) { $failures.Add("build.ps1 -Fast exited $fastExit") }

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
    if ($buildExit -ne 0) { $failures.Add("dotnet build CyrFlip.sln exited $buildExit") }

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
            }
            finally { Pop-Location }
        }
        $stepsSummary['test'] = $testExit
        $stepsSummary['assertTestRun'] = $assertExit
        if ($testExit -ne 0) {
            $detail = if ($failedTests.Count -gt 0) { " (failed: $(($failedTests | Select-Object -First 10) -join ', '))" } else { '' }
            $failures.Add("dotnet test CyrFlip.sln exited $testExit$detail")
        }
        elseif ($assertExit -ne 0) {
            $failures.Add("Assert-TestRun.ps1 exited $assertExit")
        }
    }
    else {
        $stepsSummary['test'] = 'skipped-build-failed'
    }
}
catch {
    $failures.Add("runner-exception: $($_.Exception.Message)")
}
finally {
    $env:CYRFLIP_SWEEP = $savedSweep
    if (Test-Path -LiteralPath $copyRoot) {
        if (Get-Command Remove-FileDoItem -ErrorAction SilentlyContinue) {
            Remove-FileDoItem -Path $copyRoot -Permanent -IgnoreErrors
        }
        else {
            Remove-Item -LiteralPath $copyRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

$ticketAction = 'none'
$ticketId = $null
if ($failures.Count -gt 0) {
    $existingId = Find-OpenNightlyTicket $CatalogFile
    if ($existingId) {
        $ticketAction = 'deduped'
        $ticketId = $existingId
        Write-Host "Nightly run failed; open ticket $existingId already exists (no duplicate filed)." -ForegroundColor Yellow
    }
    elseif ($DryRun) {
        $ticketAction = 'dry-run'
        Write-Host 'Nightly run failed (-DryRun: ticket filing skipped).' -ForegroundColor Yellow
    }
    else {
        $bodyLines = @(
            "Nightly unattended run failed on $(Get-Date -Format 'yyyy-MM-dd HH:mm'):"
            ''
        )
        foreach ($f in $failures) { $bodyLines += "- $f" }
        if ($failedTests.Count -gt 0) {
            $bodyLines += ''
            $bodyLines += 'Failing tests:'
            foreach ($ft in ($failedTests | Select-Object -First 25)) { $bodyLines += "- $ft" }
        }
        $textFile = Join-Path $LogDir "nightly-failure-$stamp.txt"
        [IO.File]::WriteAllText($textFile, ($bodyLines -join "`n"), [Text.UTF8Encoding]::new($false))

        if ($RunnerOverrides.ContainsKey('fileTicket')) {
            $ticketId = [string](& $RunnerOverrides['fileTicket'] @{ TextFile = $textFile; Failures = @($failures); FailedTests = @($failedTests) })
            $ticketAction = 'filed'
        }
        else {
            $harness = Join-Path $RepoRoot 'scripts\harness.ps1'
            $prevSource = $env:SZA_TICKET_SOURCE
            $env:SZA_TICKET_SOURCE = 'robot'
            try {
                $draftOut = @(& pwsh -NoProfile -File $harness portfolio/spec-draft -Project cyrflip -Slug bugfix-nightly-red-tests -TextFile $textFile -Complexity '4 - nightly full test or static-gate failure' 2>&1 | ForEach-Object { "$_" })
                foreach ($dl in $draftOut) {
                    Write-Host $dl
                    if ($dl -match 'drafted\s+cyrflip:([A-Z]+-\d+)') { $ticketId = $Matches[1] }
                }
                if ($LASTEXITCODE -eq 0) { $ticketAction = 'filed' }
                else { $ticketAction = "file-failed-exit-$LASTEXITCODE" }
            }
            finally {
                $env:SZA_TICKET_SOURCE = $prevSource
            }
        }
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
[IO.File]::WriteAllText((Join-Path $LogDir 'last-run.json'), (ConvertTo-Json -InputObject $record -Depth 5), [Text.UTF8Encoding]::new($false))
[IO.File]::AppendAllText((Join-Path $LogDir 'history.jsonl'), ($jsonLine + "`n"), [Text.UTF8Encoding]::new($false))

if ($failures.Count -gt 0) {
    Write-Host "nightly-tests: FAIL ($($failures.Count)) - $($failures -join '; ')" -ForegroundColor Red
    exit 1
}

Write-Host 'nightly-tests: PASS' -ForegroundColor Green
exit 0
