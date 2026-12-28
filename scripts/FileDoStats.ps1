<#
.SYNOPSIS
    Report recorded FileDO helper statistics or benchmark helper steps both ways on demand (CYRFLP-0467).

.DESCRIPTION
    Reads the JSONL log written by scripts/FileDoCli.ps1 (FILEDO_CLI_STATS_LOG or
    filedo-stats.jsonl under SZA_PORTFOLIO_ROOT / %USERPROFILE%\.sza\portfolio) and summarizes
    each step's FileDO and fallback call counts, timings (min/median/p95/max ms), non-zero exit
    counts, fallback reasons, and skipped malformed lines without mutating the log.

    `measure` benchmarks one helper step (or `all`) both ways on demand (alternating FileDO and
    FILEDO_CLI_DISABLE=1) over isolated scratch fixtures without doubling live calls. Pass -Fresh
    to run each measurement in a fresh PowerShell process so dot-source and capability-probe costs
    are included. `first-use` always runs in fresh processes and breaks down process start,
    dot-source, capability probe, and first call.

    Aligned with canon:CANONR-0751. Works under both PowerShell 7 (pwsh) and Windows PowerShell 5.1.

    Exit codes: 0 ok; 1 measurement failure; 2 invalid arguments.
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet('report', 'measure')]
    [string]$Action = 'report',

    [string]$LogPath = '',
    [string]$Repo = '',

    [ValidateSet(
        '', 'first-use', 'probe', 'hash', 'md5', 'hash-dir', 'copy', 'move', 'delete',
        'list', 'find-file', 'sizes', 'compare', 'zip', 'unzip', 'archive-list',
        'archive-extract', 'processes', 'process-count', 'process-running', 'system-info',
        'wait-pid', 'wait-path', 'text-info', 'replace-text', 'all'
    )]
    [string]$Step = '',

    [ValidateRange(1, 50)]
    [int]$Runs = 5,

    [string]$Target = '',
    [string]$Name = '',
    [switch]$Fresh,
    [switch]$Record,
    [switch]$Json
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$helperPath = Join-Path $PSScriptRoot 'FileDoCli.ps1'
if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) {
    Write-Error "FileDoStats: missing helper $helperPath"
    exit 2
}

function Get-Percentile([object[]]$Values, [double]$Fraction) {
    if ($null -eq $Values -or $Values.Count -eq 0) { return $null }
    $sorted = @($Values | ForEach-Object { [double]$_ } | Sort-Object)
    if ($sorted.Count -eq 1) { return [Math]::Round([double]$sorted[0], 2) }
    $pos = ($sorted.Count - 1) * $Fraction
    $lo = [int][Math]::Floor($pos)
    $hi = [int][Math]::Ceiling($pos)
    if ($lo -eq $hi) { return [Math]::Round([double]$sorted[$lo], 2) }
    $weight = $pos - $lo
    return [Math]::Round(([double]$sorted[$lo] * (1.0 - $weight)) + ([double]$sorted[$hi] * $weight), 2)
}

function Get-StatsSummary([object[]]$Values) {
    if ($null -eq $Values -or $Values.Count -eq 0) {
        return [ordered]@{ count = 0; minMs = $null; medianMs = $null; p95Ms = $null; maxMs = $null }
    }
    $sorted = @($Values | ForEach-Object { [double]$_ } | Sort-Object)
    return [ordered]@{
        count    = $sorted.Count
        minMs    = [Math]::Round([double]$sorted[0], 2)
        medianMs = Get-Percentile -Values $sorted -Fraction 0.5
        p95Ms    = Get-Percentile -Values $sorted -Fraction 0.95
        maxMs    = [Math]::Round([double]$sorted[$sorted.Count - 1], 2)
    }
}

function Format-Ms($Value) {
    if ($null -eq $Value) { return '-' }
    return ([double]$Value).ToString('0.00', [Globalization.CultureInfo]::InvariantCulture)
}

function Invoke-Report {
    . $helperPath
    $path = if (-not [string]::IsNullOrWhiteSpace($LogPath)) { $LogPath } else { Resolve-FileDoStatsLogPath }
    if ([string]::IsNullOrWhiteSpace($path)) {
        if ($Json) {
            [ordered]@{ logPath = ''; totalRows = 0; skippedLines = 0; steps = @() } | ConvertTo-Json -Depth 5
        } else {
            Write-Host 'FileDoStats report: no stats log configured (set FILEDO_CLI_STATS_LOG or create portfolio root)'
        }
        return
    }
    if (-not [IO.File]::Exists($path)) {
        if ($Json) {
            [ordered]@{ logPath = $path; totalRows = 0; skippedLines = 0; steps = @() } | ConvertTo-Json -Depth 5
        } else {
            Write-Host "FileDoStats report: log not found ($path) - 0 rows"
        }
        return
    }

    $rows = [System.Collections.Generic.List[object]]::new()
    $skipped = 0
    foreach ($line in [IO.File]::ReadLines($path, [Text.UTF8Encoding]::new($false))) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try {
            $obj = $line | ConvertFrom-Json
            if (-not $obj.PSObject.Properties['step'] -or -not $obj.PSObject.Properties['way']) {
                $skipped++
                continue
            }
            $rowRepo = if ($obj.PSObject.Properties['repo']) { [string]$obj.repo } else { '' }
            if ($Repo -and $rowRepo -ine $Repo) { continue }
            if ($Step -and [string]$obj.step -ine $Step) { continue }
            $rows.Add($obj)
        } catch {
            $skipped++
        }
    }

    $grouped = @($rows | Group-Object { [string]$_.step } | Sort-Object Name)
    $stepsOut = [System.Collections.Generic.List[object]]::new()
    foreach ($g in $grouped) {
        $fdMs = [System.Collections.Generic.List[double]]::new()
        $fbMs = [System.Collections.Generic.List[double]]::new()
        $fdErr = 0
        $fbErr = 0
        $reasons = [ordered]@{}
        foreach ($r in $g.Group) {
            $ms = if ($r.PSObject.Properties['ms'] -and $null -ne $r.ms) { [double]$r.ms } else { 0.0 }
            $code = if ($r.PSObject.Properties['exitCode']) { [int]$r.exitCode } else { 0 }
            if ([string]$r.way -eq 'filedo') {
                $fdMs.Add($ms)
                if ($code -ne 0) { $fdErr++ }
            } else {
                $fbMs.Add($ms)
                if ($code -ne 0) { $fbErr++ }
                $why = if ($r.PSObject.Properties['reason'] -and $r.reason) { [string]$r.reason } else { 'unknown' }
                if ($reasons.Contains($why)) { $reasons[$why] = [int]$reasons[$why] + 1 } else { $reasons[$why] = 1 }
            }
        }
        $fdSum = Get-StatsSummary -Values $fdMs.ToArray()
        $fbSum = Get-StatsSummary -Values $fbMs.ToArray()
        $ratio = if ($null -ne $fdSum.medianMs -and $null -ne $fbSum.medianMs -and $fbSum.medianMs -gt 0) {
            [Math]::Round($fdSum.medianMs / $fbSum.medianMs, 2)
        } else { $null }
        $stepsOut.Add([ordered]@{
            step            = [string]$g.Name
            total           = $g.Count
            filedoCount     = $fdSum.count
            filedoErrors    = $fdErr
            filedo          = $fdSum
            fallbackCount   = $fbSum.count
            fallbackErrors  = $fbErr
            fallback        = $fbSum
            ratio           = $ratio
            fallbackReasons = $reasons
        })
    }

    $result = [ordered]@{
        logPath      = $path
        totalRows    = $rows.Count
        skippedLines = $skipped
        steps        = $stepsOut.ToArray()
    }
    if ($Json) {
        $result | ConvertTo-Json -Depth 6
        return
    }
    Write-Host "FileDoStats report: $path ($($rows.Count) rows, $skipped skipped)"
    if ($stepsOut.Count -eq 0) { return }
    Write-Host ('{0,-18} {1,6} {2,9} {3,9} {4,9} {5,6} {6,9} {7,9} {8,6}  {9}' -f 'step', 'fd#', 'fd-med', 'fd-p95', 'fd-max', 'fdErr', 'fb#', 'fb-med', 'ratio', 'fallback-reasons')
    foreach ($s in $stepsOut) {
        $whyText = (@($s.fallbackReasons.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ',')
        Write-Host ('{0,-18} {1,6} {2,9} {3,9} {4,9} {5,6} {6,9} {7,9} {8,6}  {9}' -f `
            $s.step, $s.filedoCount, (Format-Ms $s.filedo.medianMs), (Format-Ms $s.filedo.p95Ms), (Format-Ms $s.filedo.maxMs),
            $s.filedoErrors, $s.fallbackCount, (Format-Ms $s.fallback.medianMs), (Format-Ms $s.ratio), $whyText)
    }
}

function Get-PowerShellExe {
    if ($PSVersionTable.PSVersion.Major -ge 7) {
        $cur = Join-Path $PSHOME 'pwsh.exe'
        if ([IO.File]::Exists($cur)) { return $cur }
    }
    $pwsh = Get-Command pwsh -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($pwsh -and $pwsh.Source) { return $pwsh.Source }
    return (Join-Path $PSHOME 'powershell.exe')
}

function Invoke-FreshPwshMeasure([string]$ScriptText, [bool]$DisableFileDo, [string]$StatsTarget) {
    $savedDisable = $env:FILEDO_CLI_DISABLE
    $savedStats = $env:FILEDO_CLI_STATS_LOG
    $psExe = Get-PowerShellExe
    try {
        if ($DisableFileDo) { $env:FILEDO_CLI_DISABLE = '1' } else { Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue }
        $env:FILEDO_CLI_STATS_LOG = $StatsTarget
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $out = & $psExe -NoProfile -Command $ScriptText 2>&1
        $code = $LASTEXITCODE
        $sw.Stop()
        return [pscustomobject]@{
            ExitCode = $code
            TotalMs  = $sw.Elapsed.TotalMilliseconds
            Output   = (($out | ForEach-Object { [string]$_ }) -join "`n").Trim()
        }
    } finally {
        if ($null -ne $savedDisable) { $env:FILEDO_CLI_DISABLE = $savedDisable } else { Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue }
        if ($null -ne $savedStats) { $env:FILEDO_CLI_STATS_LOG = $savedStats } else { Remove-Item Env:FILEDO_CLI_STATS_LOG -ErrorAction SilentlyContinue }
    }
}

function Quote-PsLiteral([string]$Value) {
    return "'" + $Value.Replace("'", "''") + "'"
}

function Measure-FirstUse([string]$StatsTarget) {
    $hp = Quote-PsLiteral $helperPath
    $procName = if ($Name) { $Name } else { 'pwsh' }
    $pn = Quote-PsLiteral $procName
    $startSamples = [System.Collections.Generic.List[double]]::new()
    $dotSamples = [System.Collections.Generic.List[double]]::new()
    $probeSamples = [System.Collections.Generic.List[double]]::new()
    $callSamples = [System.Collections.Generic.List[double]]::new()
    $totalFdSamples = [System.Collections.Generic.List[double]]::new()
    $totalFbSamples = [System.Collections.Generic.List[double]]::new()
    $same = $true
    $fdErr = 0
    $fbErr = 0

    $scriptBody = @"
`$t0 = [Diagnostics.Stopwatch]::StartNew()
. $hp
`$t0.Stop()
`$dotMs = `$t0.Elapsed.TotalMilliseconds
`$t1 = [Diagnostics.Stopwatch]::StartNew()
`$cli = Resolve-FileDoCli
`$t1.Stop()
`$probeMs = `$t1.Elapsed.TotalMilliseconds
`$t2 = [Diagnostics.Stopwatch]::StartNew()
`$res = Test-FileDoProcessRunning -Name $pn
`$t2.Stop()
`$callMs = `$t2.Elapsed.TotalMilliseconds
[ordered]@{ dotMs = `$dotMs; probeMs = `$probeMs; callMs = `$callMs; result = [string]`$res; hasCli = (`$null -ne `$cli) } | ConvertTo-Json -Compress
"@

    for ($i = 0; $i -lt $Runs; $i++) {
        $base = Invoke-FreshPwshMeasure -ScriptText '1 | Out-Null' -DisableFileDo $false -StatsTarget $StatsTarget
        $startSamples.Add($base.TotalMs)

        $fd = Invoke-FreshPwshMeasure -ScriptText $scriptBody -DisableFileDo $false -StatsTarget $StatsTarget
        $fb = Invoke-FreshPwshMeasure -ScriptText $scriptBody -DisableFileDo $true -StatsTarget $StatsTarget
        $totalFdSamples.Add($fd.TotalMs)
        $totalFbSamples.Add($fb.TotalMs)
        if ($fd.ExitCode -ne 0) { $fdErr++ }
        if ($fb.ExitCode -ne 0) { $fbErr++ }
        try {
            $fdObj = ($fd.Output -split "`r?`n" | Select-Object -Last 1) | ConvertFrom-Json
            $fbObj = ($fb.Output -split "`r?`n" | Select-Object -Last 1) | ConvertFrom-Json
            $dotSamples.Add([double]$fdObj.dotMs)
            $probeSamples.Add([double]$fdObj.probeMs)
            $callSamples.Add([double]$fdObj.callMs)
            if ([string]$fdObj.result -ne [string]$fbObj.result) { $same = $false }
        } catch {
            $same = $false
        }
    }

    $fdMed = Get-Percentile -Values $totalFdSamples.ToArray() -Fraction 0.5
    $fbMed = Get-Percentile -Values $totalFbSamples.ToArray() -Fraction 0.5
    $ratio = if ($null -ne $fdMed -and $null -ne $fbMed -and $fbMed -gt 0) { [Math]::Round($fdMed / $fbMed, 2) } else { $null }
    return [ordered]@{
        step           = 'first-use'
        runs           = $Runs
        fresh          = $true
        pwshStartMs    = Get-Percentile -Values $startSamples.ToArray() -Fraction 0.5
        dotSourceMs    = Get-Percentile -Values $dotSamples.ToArray() -Fraction 0.5
        probeMs        = Get-Percentile -Values $probeSamples.ToArray() -Fraction 0.5
        firstCallMs    = Get-Percentile -Values $callSamples.ToArray() -Fraction 0.5
        filedoMedianMs = $fdMed
        nativeMedianMs = $fbMed
        ratio          = $ratio
        sameResult     = $same
        filedoErrors   = $fdErr
        nativeErrors   = $fbErr
    }
}

function Get-MeasureCommand([string]$StepName, [string]$Scratch, [int]$Iter, [string]$Mode) {
    $srcDir = Join-Path $Scratch 'src'
    $cmpSameDir = Join-Path $Scratch 'cmp-same'
    $f1 = Join-Path $srcDir 'alpha.txt'
    $f2 = Join-Path $srcDir 'nested\beta.txt'
    $zipPath = Join-Path $Scratch 'sample.zip'
    $oldFile = Join-Path $Scratch 'old.txt'
    $newFile = Join-Path $Scratch 'new.txt'
    $tag = "$Mode-$Iter"
    $targetPath = if ($Target) { $Target } else { $f1 }
    $dirPath = if ($Target) { $Target } else { $srcDir }
    $findFilter = if ($Name) { $Name } else { '*.toml' }
    $procName = if ($Name) { $Name } else { 'pwsh' }

    switch ($StepName) {
        'probe' {
            return 'Reset-FileDoCliCache; [string]($null -ne (Resolve-FileDoCli))'
        }
        'hash' {
            return "Get-FileDoSha256 -Path $(Quote-PsLiteral $targetPath)"
        }
        'md5' {
            return "Get-FileDoMd5 -Path $(Quote-PsLiteral $targetPath)"
        }
        'hash-dir' {
            return "`$m = Get-FileDoDirSha256Map -Path $(Quote-PsLiteral $dirPath); [string]`$m.Count"
        }
        'copy' {
            $dst = Join-Path $Scratch "copy-$tag.txt"
            return "Copy-FileDoItem -Source $(Quote-PsLiteral $f1) -Destination $(Quote-PsLiteral $dst) -Replace -Permanent; [string](Test-Path -LiteralPath $(Quote-PsLiteral $dst) -PathType Leaf)"
        }
        'move' {
            $srcTmp = Join-Path $Scratch "move-src-$tag.txt"
            $dstTmp = Join-Path $Scratch "move-dst-$tag.txt"
            [IO.File]::WriteAllText($srcTmp, "move-payload`n", [Text.UTF8Encoding]::new($false))
            return "Move-FileDoItem -Source $(Quote-PsLiteral $srcTmp) -Destination $(Quote-PsLiteral $dstTmp) -Replace -Permanent; [string]((Test-Path -LiteralPath $(Quote-PsLiteral $dstTmp) -PathType Leaf) -and -not (Test-Path -LiteralPath $(Quote-PsLiteral $srcTmp)))"
        }
        'delete' {
            $delTmp = Join-Path $Scratch "del-$tag.txt"
            [IO.File]::WriteAllText($delTmp, "delete-payload`n", [Text.UTF8Encoding]::new($false))
            return "Remove-FileDoItem -Path $(Quote-PsLiteral $delTmp) -Permanent; [string](-not (Test-Path -LiteralPath $(Quote-PsLiteral $delTmp)))"
        }
        'list' {
            return "`$items = @(Get-FileDoList -Path $(Quote-PsLiteral $dirPath) -Recurse | Sort-Object path); (`$items | ForEach-Object { `"`$(`$_.path):`$(`$_.isDir):`$(`$_.sizeBytes)`" }) -join '|'"
        }
        'find-file' {
            return "`$f = @(Find-FileDoFile -Root $(Quote-PsLiteral $dirPath) -Name $(Quote-PsLiteral $findFilter) | Sort-Object); [string]`$f.Count"
        }
        'sizes' {
            return "`$s = Get-FileDoSizes -Path $(Quote-PsLiteral $dirPath) -Depth 1; `"`$(`$s.totalBytes):`$(`$s.totalFiles):`$(`$s.totalFolders):`$(`$s.rootFilesBytes):`$(`$s.rootFilesCount):`$(`$s.folders.Count)`""
        }
        'compare' {
            $tgtDir = if ($Target) { $Target } else { $cmpSameDir }
            return "`$c = Compare-FileDoFolders -Source $(Quote-PsLiteral $srcDir) -Target $(Quote-PsLiteral $tgtDir); `"`$(`$c.equal):`$(`$c.exitCode):`$(`$c.differentFiles):`$(`$c.sameFiles)`""
        }
        'zip' {
            $zDst = Join-Path $Scratch "zip-$tag.zip"
            return "New-FileDoZip -Source $(Quote-PsLiteral $srcDir) -Destination $(Quote-PsLiteral $zDst); [string](Test-Path -LiteralPath $(Quote-PsLiteral $zDst) -PathType Leaf)"
        }
        'unzip' {
            $uDst = Join-Path $Scratch "unzip-$tag"
            return "Expand-FileDoZip -Path $(Quote-PsLiteral $zipPath) -Destination $(Quote-PsLiteral $uDst) -Force -Permanent; [string](Test-Path -LiteralPath $(Quote-PsLiteral (Join-Path $uDst 'nested\beta.txt')) -PathType Leaf)"
        }
        'archive-list' {
            $zp = if ($Target) { $Target } else { $zipPath }
            return "`$e = @(Get-FileDoArchiveEntries -Path $(Quote-PsLiteral $zp) | Sort-Object path); (`$e | ForEach-Object { `"`$(`$_.path):`$(`$_.uncompressedSize)`" }) -join '|'"
        }
        'archive-extract' {
            $zp = if ($Target) { $Target } else { $zipPath }
            $en = if ($Name) { $Name } else { 'alpha.txt' }
            $outF = Join-Path $Scratch "ext-$tag.txt"
            return "Expand-FileDoArchiveEntry -Path $(Quote-PsLiteral $zp) -Entry $(Quote-PsLiteral $en) -OutFile $(Quote-PsLiteral $outF) -Replace -Permanent; [IO.File]::ReadAllText($(Quote-PsLiteral $outF))"
        }
        'processes' {
            return "`$p = @(Get-FileDoProcesses -Name @($(Quote-PsLiteral $procName))); [string](`$p.Count -ge 1 -and `$p[0].pid -gt 0)"
        }
        'process-count' {
            return "[string]((Get-FileDoProcessCount -Name $(Quote-PsLiteral $procName)) -ge 1)"
        }
        'process-running' {
            return "[string](Test-FileDoProcessRunning -Name $(Quote-PsLiteral $procName))"
        }
        'system-info' {
            return "`$si = Get-FileDoSystemInfo; `"`$(`$si.logicalProcessors):`$(`$si.osVersion)`""
        }
        'wait-pid' {
            return "[string](Wait-FileDoPid -ProcessId 999999 -Timeout '2s')"
        }
        'wait-path' {
            return "[string](Wait-FileDoPath -Path $(Quote-PsLiteral $f1) -Condition exists -Timeout '2s')"
        }
        'text-info' {
            return "`$ti = Get-FileDoTextInfo -Path $(Quote-PsLiteral $f2); `"`$(@(`$ti.files).Count):`$(`$ti.files[0].lineEndings):`$(`$ti.files[0].mixed)`""
        }
        'replace-text' {
            $rtTmp = Join-Path $Scratch "rt-$tag.txt"
            [IO.File]::WriteAllText($rtTmp, "beta-content`n", [Text.UTF8Encoding]::new($false))
            return "`$r = Invoke-FileDoReplaceText -Path @($(Quote-PsLiteral $rtTmp)) -OldFile $(Quote-PsLiteral $oldFile) -NewFile $(Quote-PsLiteral $newFile) -Expect '1' -DryRun; `"`$(`$r.dryRun):`$(`$r.replacements)`""
        }
        default {
            throw "Unsupported measure step: $StepName"
        }
    }
}

function Invoke-StepMeasure([string]$StepName, [string]$Scratch, [string]$StatsTarget) {
    if ($StepName -eq 'first-use') {
        return (Measure-FirstUse -StatsTarget $StatsTarget)
    }
    $fdSamples = [System.Collections.Generic.List[double]]::new()
    $fbSamples = [System.Collections.Generic.List[double]]::new()
    $fdErr = 0
    $fbErr = 0
    $same = $true
    $lastFd = ''
    $lastFb = ''

    $hp = Quote-PsLiteral $helperPath
    if (-not $Fresh) {
        . $helperPath
        $savedStatsWarm = $env:FILEDO_CLI_STATS_LOG
        $savedDisableWarm = $env:FILEDO_CLI_DISABLE
        try {
            $env:FILEDO_CLI_STATS_LOG = $StatsTarget
            Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue
            Reset-FileDoCliCache
            $null = Resolve-FileDoCli

            for ($i = 0; $i -lt $Runs; $i++) {
                $modes = if (($i % 2) -eq 0) { @('filedo', 'native') } else { @('native', 'filedo') }
                foreach ($m in $modes) {
                    $cmd = Get-MeasureCommand -StepName $StepName -Scratch $Scratch -Iter $i -Mode $m
                    if ($m -eq 'native') { $env:FILEDO_CLI_DISABLE = '1' } else { Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue }
                    if ($StepName -eq 'probe' -and $m -eq 'filedo') { Reset-FileDoCliCache }
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    $val = ''
                    $ok = $true
                    try {
                        $val = ([scriptblock]::Create($cmd).Invoke() | Out-String).Trim()
                    } catch {
                        $ok = $false
                        $val = "ERROR: $($_.Exception.Message)"
                    }
                    $sw.Stop()
                    if ($m -eq 'filedo') {
                        $fdSamples.Add($sw.Elapsed.TotalMilliseconds)
                        if (-not $ok) { $fdErr++ }
                        $lastFd = $val
                    } else {
                        $fbSamples.Add($sw.Elapsed.TotalMilliseconds)
                        if (-not $ok) { $fbErr++ }
                        $lastFb = $val
                    }
                }
                if ($StepName -ne 'probe' -and $lastFd -cne $lastFb) { $same = $false }
            }
        } finally {
            if ($null -ne $savedDisableWarm) { $env:FILEDO_CLI_DISABLE = $savedDisableWarm } else { Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue }
            if ($null -ne $savedStatsWarm) { $env:FILEDO_CLI_STATS_LOG = $savedStatsWarm } else { Remove-Item Env:FILEDO_CLI_STATS_LOG -ErrorAction SilentlyContinue }
        }
    } else {
        for ($i = 0; $i -lt $Runs; $i++) {
            $modes = if (($i % 2) -eq 0) { @('filedo', 'native') } else { @('native', 'filedo') }
            foreach ($m in $modes) {
                $cmd = Get-MeasureCommand -StepName $StepName -Scratch $Scratch -Iter $i -Mode $m
                $body = ". $hp; $cmd"
                $res = Invoke-FreshPwshMeasure -ScriptText $body -DisableFileDo ($m -eq 'native') -StatsTarget $StatsTarget
                if ($m -eq 'filedo') {
                    $fdSamples.Add($res.TotalMs)
                    if ($res.ExitCode -ne 0) { $fdErr++ }
                    $lastFd = $res.Output
                } else {
                    $fbSamples.Add($res.TotalMs)
                    if ($res.ExitCode -ne 0) { $fbErr++ }
                    $lastFb = $res.Output
                }
            }
            if ($StepName -ne 'probe' -and $lastFd -cne $lastFb) { $same = $false }
        }
    }

    $fdMed = Get-Percentile -Values $fdSamples.ToArray() -Fraction 0.5
    $fbMed = Get-Percentile -Values $fbSamples.ToArray() -Fraction 0.5
    $ratio = if ($null -ne $fdMed -and $null -ne $fbMed -and $fbMed -gt 0) { [Math]::Round($fdMed / $fbMed, 2) } else { $null }
    return [ordered]@{
        step           = $StepName
        runs           = $Runs
        fresh          = [bool]$Fresh
        filedoMedianMs = $fdMed
        filedoMinMs    = Get-Percentile -Values $fdSamples.ToArray() -Fraction 0.0
        filedoMaxMs    = Get-Percentile -Values $fdSamples.ToArray() -Fraction 1.0
        nativeMedianMs = $fbMed
        nativeMinMs    = Get-Percentile -Values $fbSamples.ToArray() -Fraction 0.0
        nativeMaxMs    = Get-Percentile -Values $fbSamples.ToArray() -Fraction 1.0
        ratio          = $ratio
        sameResult     = $same
        filedoErrors   = $fdErr
        nativeErrors   = $fbErr
        sampleFileDo   = $lastFd
        sampleNative   = $lastFb
    }
}

function Invoke-Measure {
    if ([string]::IsNullOrWhiteSpace($Step)) {
        Write-Host 'FileDoStats measure: -Step is required (e.g. first-use, hash, list, all)' -ForegroundColor Red
        exit 2
    }
    $statsTarget = '0'
    if ($Record) {
        . $helperPath
        $resolved = if (-not [string]::IsNullOrWhiteSpace($LogPath)) { $LogPath } else { Resolve-FileDoStatsLogPath }
        if (-not [string]::IsNullOrWhiteSpace($resolved)) { $statsTarget = $resolved }
    }

    $scratch = Join-Path ([IO.Path]::GetTempPath()) ('cyrflip-filedo-measure-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    try {
        [void][IO.Directory]::CreateDirectory($scratch)
        $srcDir = Join-Path $scratch 'src'
        $nestedDir = Join-Path $srcDir 'nested'
        $cmpSameDir = Join-Path $scratch 'cmp-same'
        $cmpSameNested = Join-Path $cmpSameDir 'nested'
        [void][IO.Directory]::CreateDirectory($nestedDir)
        [void][IO.Directory]::CreateDirectory($cmpSameNested)
        [IO.File]::WriteAllText((Join-Path $srcDir 'alpha.txt'), "alpha-content`n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $srcDir 'build.toml'), "[v]`na=1`n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $nestedDir 'beta.txt'), "beta-content`n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $cmpSameDir 'alpha.txt'), "alpha-content`n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $cmpSameDir 'build.toml'), "[v]`na=1`n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $cmpSameNested 'beta.txt'), "beta-content`n", [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $scratch 'old.txt'), 'beta-content', [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $scratch 'new.txt'), 'beta-updated', [Text.UTF8Encoding]::new($false))
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::CreateFromDirectory($srcDir, (Join-Path $scratch 'sample.zip'))

        $stepList = if ($Step -eq 'all') {
            @(
                'first-use', 'probe', 'hash', 'md5', 'hash-dir', 'copy', 'move', 'delete',
                'list', 'find-file', 'sizes', 'compare', 'zip', 'unzip', 'archive-list',
                'archive-extract', 'processes', 'process-count', 'process-running',
                'system-info', 'wait-pid', 'wait-path', 'text-info', 'replace-text'
            )
        } else {
            @($Step)
        }

        $results = [System.Collections.Generic.List[object]]::new()
        $hadError = $false
        foreach ($s in $stepList) {
            $m = Invoke-StepMeasure -StepName $s -Scratch $scratch -StatsTarget $statsTarget
            $results.Add($m)
            if ($m.filedoErrors -gt 0 -or $m.nativeErrors -gt 0 -or -not $m.sameResult) { $hadError = $true }
        }

        if ($Json) {
            ConvertTo-Json -InputObject @($results.ToArray()) -Depth 5
        } else {
            Write-Host ('{0,-18} {1,10} {2,10} {3,7} {4,6} {5,6} {6,6}' -f 'step', 'filedo-ms', 'native-ms', 'ratio', 'same', 'fdErr', 'fbErr')
            foreach ($r in $results) {
                Write-Host ('{0,-18} {1,10} {2,10} {3,7} {4,6} {5,6} {6,6}' -f `
                    $r.step, (Format-Ms $r.filedoMedianMs), (Format-Ms $r.nativeMedianMs), (Format-Ms $r.ratio), $r.sameResult, $r.filedoErrors, $r.nativeErrors)
                if ($r.step -eq 'first-use') {
                    Write-Host ("  first-use breakdown (ms): pwsh-start={0} dot-source={1} probe={2} first-call={3}" -f `
                        (Format-Ms $r.pwshStartMs), (Format-Ms $r.dotSourceMs), (Format-Ms $r.probeMs), (Format-Ms $r.firstCallMs))
                }
            }
        }
        if ($hadError) { exit 1 }
    } finally {
        Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($Action -eq 'report') {
    Invoke-Report
} else {
    Invoke-Measure
}
exit 0
