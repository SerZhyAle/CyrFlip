<#
.SYNOPSIS
  Fast (<5 s) self-test for scripts/FileDoCli.ps1 and scripts/FileDoStats.ps1 (CYRFLP-0218 / CYRFLP-0467).

.DESCRIPTION
  Exercises every helper function in scripts/FileDoCli.ps1 in both live FileDO CLI
  mode and FILEDO_CLI_DISABLE=1 native PowerShell fallback mode on an isolated
  scratch folder under temp/CYRFLP-0467/, plus JSONL stats logging and FileDoStats.ps1
  report/measure without polluting the shared portfolio stats log.

  Exit codes (CHECK-VERDICT): 0 = PASS, 1 = FAIL, 2 = COULD NOT VERIFY.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0

$scriptDir = $PSScriptRoot
$repoRoot = Split-Path -Parent (Split-Path -Parent $scriptDir)
Import-Module (Join-Path $scriptDir 'CheckVerdict.psm1') -Force
Set-CheckSubject 'filedo-cli'

$helperPath = Join-Path $repoRoot 'scripts\FileDoCli.ps1'
$statsScript = Join-Path $repoRoot 'scripts\FileDoStats.ps1'
if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'helper-missing' -Reason 'scripts/FileDoCli.ps1 not found'
    Complete-Check
}
if (-not (Test-Path -LiteralPath $statsScript -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'stats-script-missing' -Reason 'scripts/FileDoStats.ps1 not found'
    Complete-Check
}

. $helperPath

$script:cases = 0
function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail = '') {
    $script:cases++
    if ($Ok) {
        Write-Host "  PASS  $Name" -ForegroundColor Green
    } else {
        Write-Host "  FAIL  $Name  $Detail" -ForegroundColor Red
        Add-CheckFinding -Severity fail -Name $Name -Reason $(if ($Detail) { $Detail } else { 'assertion failed' })
    }
}

function Test-WaveTwoHelpers([string]$Mode) {
    $missing = Join-Path $scratch 'no-such'
    $seen = Test-FileDoPaths -Path @($f1, $subDir, $missing, $fHid)
    Assert-Case "$Mode-exists-batch" ($seen.Count -eq 4 -and $seen[$f1] -ceq 'file' -and $seen[$subDir] -ceq 'dir' -and $seen[$missing] -ceq 'none' -and $seen[$fHid] -ceq 'file')

    $exe = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
    $want = (Get-Item -LiteralPath $exe).VersionInfo
    $got = Get-FileDoFileVersion -Path $exe
    Assert-Case "$Mode-file-version" ($got.ProductVersion -ceq $want.ProductVersion -and $got.FileVersion -ceq $want.FileVersion) "got=$($got.ProductVersion) want=$($want.ProductVersion)"

    $info = Get-FileDoPathInfo -Path @($f1, $subDir, $missing, $fHid)
    $item = Get-Item -LiteralPath $f1
    Assert-Case "$Mode-path-info" ($info.Count -eq 4 -and $info[$f1].kind -ceq 'file' -and $info[$f1].sizeBytes -eq $item.Length -and $info[$f1].modifiedUtc.Ticks -eq $item.LastWriteTimeUtc.Ticks -and
        $info[$subDir].kind -ceq 'dir' -and $info[$missing].kind -ceq 'none' -and $null -eq $info[$missing].modifiedUtc -and $info[$fHid].sizeBytes -eq 4)

    # Read-only, on values every Windows has: one key per value type.
    $bad = @()
    foreach ($probe in @(
            @('HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber'), @('HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentMajorVersionNumber'),
            @('HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList', 'ProfilesDirectory'), @('HKLM\SYSTEM\CurrentControlSet\Control\Session Manager', 'BootExecute'),
            @('HKCU:\Control Panel\Desktop', 'UserPreferencesMask'), @('HKCU:\Control Panel\Desktop', 'NoSuchValue-0531'), @('HKCU:\Software\NoSuchKey-0531', 'x'))) {
        $native = Get-ItemProperty -Path ($probe[0] -replace '^(HK\w\w)\\', '$1:\') -Name $probe[1] -ErrorAction SilentlyContinue
        $want = $null
        if ($native) { $want = $native.($probe[1]) }
        $got = Get-FileDoRegistryValue -Key $probe[0] -Name $probe[1]
        $same = ($null -eq $got) -eq ($null -eq $want) -and ($null -eq $got -or ($got.GetType() -eq $want.GetType() -and (@($got) -join [char]1) -ceq (@($want) -join [char]1)))
        if (-not $same) { $bad += $probe[1] }
    }
    Assert-Case "$Mode-registry-value-parity" ($bad.Count -eq 0) ($bad -join ', ')
    Assert-Case "$Mode-registry-key" ((Test-FileDoRegistryKey 'HKCU:\Control Panel\Desktop') -and -not (Test-FileDoRegistryKey 'HKCU:\Software\NoSuchKey-0531'))
    $subs = @(Get-FileDoRegistrySubKeys -Key 'HKCU:\Control Panel' | Sort-Object)
    $wantSubs = @(Get-ChildItem -LiteralPath 'HKCU:\Control Panel' | ForEach-Object PSChildName | Sort-Object)
    Assert-Case "$Mode-registry-subkeys" (($subs -join '|') -ceq ($wantSubs -join '|') -and @(Get-FileDoRegistrySubKeys -Key 'HKCU:\Software\NoSuchKey-0582').Count -eq 0)

    $access = Get-FileDoAccess -Path $f1
    $acl = Get-Acl -LiteralPath $f1
    $sidType = [Security.Principal.SecurityIdentifier]
    $wantEntries = @($acl.GetAccessRules($true, $true, $sidType) | ForEach-Object { "$($_.IdentityReference.Value)/$($_.AccessControlType)/$($_.IsInherited)" } | Sort-Object)
    $gotEntries = @($access.Entries | ForEach-Object { "$($_.Sid)/$($_.Type)/$($_.Inherited)" } | Sort-Object)
    Assert-Case "$Mode-access" ($access.OwnerSid -ceq $acl.GetOwner($sidType).Value -and ($gotEntries -join '|') -eq ($wantEntries -join '|')) "got=$($gotEntries -join ',')"

    # $null means "sample natively"; rows must name threads the process really has.
    $threads = Get-FileDoThreads -Id $PID
    $mine = @([Diagnostics.Process]::GetCurrentProcess().Threads | ForEach-Object Id)
    Assert-Case "$Mode-threads" ($null -eq $threads -or (@($threads | Where-Object { $mine -contains [int]$_.id }).Count -gt 0 -and $threads[0].PSObject.Properties['contextSwitches'] -and $threads[0].PSObject.Properties['cpuSeconds']))

    $delay = [Diagnostics.Stopwatch]::StartNew()
    Start-FileDoDelay -Milliseconds 30
    Assert-Case "$Mode-delay" ($delay.Elapsed.TotalMilliseconds -ge 25) "ms=$($delay.Elapsed.TotalMilliseconds)"

    $child = Start-Process -FilePath "$env:SystemRoot\System32\PING.EXE" -ArgumentList '-n', '30', '127.0.0.1' -WindowStyle Hidden -PassThru
    try {
        $refused = $false
        try { Stop-FileDoProcess -Id $child.Id -Name 'definitely-not-ping' 3>$null } catch { $refused = $true }
        Assert-Case "$Mode-process-stop-guard" ($refused -and -not $child.HasExited)
        Stop-FileDoProcess -Id $child.Id -Name 'ping' -Started $child.StartTime.ToUniversalTime().ToString('o')
        Assert-Case "$Mode-process-stop" ($child.WaitForExit(2000))
        # $child still holds a handle: the filedo:FILEDO-1464 case.
        $gone = $true
        try { Stop-FileDoProcess -Id $child.Id -Name 'ping' } catch { $gone = $false }
        Assert-Case "$Mode-process-stop-exited" $gone
    } finally {
        if (-not $child.HasExited) { $child.Kill() }
        $child.Dispose()
    }
}

function Test-TextHelpers([string]$Mode) {
    $dir = Join-Path $scratch "text-$Mode"
    [void][IO.Directory]::CreateDirectory($dir)
    $utf8 = [Text.UTF8Encoding]::new($false)
    $cyr = [string][char]0x0416 + [char]0x044F
    $samples = [ordered]@{
        'nobom'  = $utf8.GetBytes("$cyr`r`nb`n")
        'bom'    = [byte[]](@(0xEF, 0xBB, 0xBF) + $utf8.GetBytes("$cyr`r`n"))
        'mixed'  = $utf8.GetBytes("a`r`nb`nc`rd")
        'empty'  = [byte[]]@()
        'nul'    = [byte[]](0x61, 0, 0x62)
        'badutf' = [byte[]](0xD0, 0xB0, 0xFF, 0x0A)
    }
    $paths = @(foreach ($k in $samples.Keys) {
        $p = Join-Path $dir "$k.txt"
        [IO.File]::WriteAllBytes($p, $samples[$k])
        $p
    })
    $bad = @()
    foreach ($as in 'Text', 'Raw', 'Lines', 'ContentLines', 'Bytes') {
        $got = Read-FileDoFiles -Path $paths -As $as
        foreach ($p in $paths) {
            $want = switch ($as) {
                'Text' { [IO.File]::ReadAllText($p) }
                'Raw' { Get-Content -LiteralPath $p -Raw -Encoding UTF8 }
                'Lines' { , [IO.File]::ReadAllLines($p) }
                'ContentLines' { , [string[]]@(Get-Content -LiteralPath $p -Encoding UTF8) }
                'Bytes' { , [IO.File]::ReadAllBytes($p) }
            }
            # An empty -Raw read is $null either way; only the wrapped count of "no output" differs.
            $same = ($null -eq $got[$p]) -eq ($null -eq $want) -and ($null -eq $want -or @($got[$p]).Count -eq @($want).Count) -and (@($got[$p]) -join [char]1) -ceq (@($want) -join [char]1)
            if (-not $same) { $bad += "$as/$([IO.Path]::GetFileName($p))" }
        }
    }
    Assert-Case "$Mode-read-parity" ($bad.Count -eq 0) ($bad -join ', ')

    # Parity alone cannot tell a live read from a silent native fallback.
    [void](Read-FileDoFiles -Path $paths[0])
    [void](Read-FileDoFiles -Path $paths[0], $paths[1])
    Write-FileDoText -Path (Join-Path $dir 'way.txt') -Content 'a'
    $ways = @(Get-Content -LiteralPath $statsLog -Tail 3 | ForEach-Object { ($_ | ConvertFrom-Json).way })
    $wantWay = if ($Mode -eq 'live') { 'filedo' } else { 'fallback' }
    Assert-Case "$Mode-text-way" (@($ways | Where-Object { $_ -ceq $wantWay }).Count -eq 3) ($ways -join ',')

    $threw = 0
    foreach ($as in 'Text', 'Raw') {
        try { [void](Read-FileDoFiles -Path @($paths[0], (Join-Path $dir 'no-such')) -As $as 3>$null) } catch { $threw++ }
    }
    $lock = [IO.File]::Open($paths[0], 'Open', 'Read', 'None')
    try { try { [void](Read-FileDoFiles -Path $paths[0] 3>$null) } catch { $threw++ } } finally { $lock.Dispose() }
    Assert-Case "$Mode-read-missing-locked-throw" ($threw -eq 3) "threw=$threw"

    $w = Join-Path $dir 'w.txt'
    $ref = Join-Path $dir 'ref.txt'
    $long = ($cyr + "`r`n") * 9000
    $bomEnc = [Text.UTF8Encoding]::new($true)
    Write-FileDoText -Path $w -Content $long -Mode Create
    [IO.File]::WriteAllText($ref, $long)
    $ok = [Convert]::ToBase64String([IO.File]::ReadAllBytes($w)) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($ref))
    Write-FileDoText -Path $w -Content "x`ny" -Bom
    Write-FileDoText -Path $w -Content "`r$cyr" -Mode Append -Encoding $bomEnc
    [IO.File]::WriteAllText($ref, "x`ny", $bomEnc)
    [IO.File]::AppendAllText($ref, "`r$cyr", $bomEnc)
    $ok = $ok -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($w)) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($ref))
    Write-FileDoText -Path $w -Bytes ([byte[]](0, 0xFF, 13))
    $ok = $ok -and ([IO.File]::ReadAllBytes($w) -join ',') -ceq '0,255,13'
    Write-FileDoText -Path $w -Content ''
    $ok = $ok -and [IO.FileInfo]::new($w).Length -eq 0
    Assert-Case "$Mode-write-parity" $ok

    $refused = 0
    try { Write-FileDoText -Path $w -Content 'z' -Mode Create 3>$null } catch { $refused++ }
    try { Write-FileDoText -Path (Join-Path $dir 'no-dir\f') -Content 'z' 3>$null } catch { $refused++ }
    [IO.File]::SetAttributes($w, [IO.FileAttributes]::ReadOnly)
    try { Write-FileDoText -Path $w -Content 'z' 3>$null } catch { $refused++ }
    [IO.File]::SetAttributes($w, [IO.FileAttributes]::Normal)
    Assert-Case "$Mode-write-refusals" ($refused -eq 3 -and [IO.FileInfo]::new($w).Length -eq 0) "refused=$refused"
}

$clock = [Diagnostics.Stopwatch]::StartNew()
$scratch = Join-Path $repoRoot ("temp\CYRFLP-0467\cli-selftest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$statsLog = Join-Path $scratch 'stats.jsonl'
$savedDisable = $env:FILEDO_CLI_DISABLE
$savedStatsLog = $env:FILEDO_CLI_STATS_LOG
$savedNoService = $env:FILEDO_CLI_NO_SERVICE
$savedState = $env:FILEDO_STATE_DIR
# A state folder of its own: the owner's undo list is not filled, and the runs can be counted.
$env:FILEDO_STATE_DIR = Join-Path $scratch 'state'
Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue
Remove-Item Env:FILEDO_CLI_NO_SERVICE -ErrorAction SilentlyContinue
$env:FILEDO_CLI_STATS_LOG = $statsLog
# The probe cache of this run is its own, never the portfolio one.
$savedProbeCache = $env:FILEDO_CLI_PROBE_CACHE
$savedExe = $env:FILEDO_CLI_EXE
$env:FILEDO_CLI_PROBE_CACHE = Join-Path $scratch 'probe.tsv'
Reset-FileDoCliCache

function Test-ProbeCache {
    # A stand-in filedo that logs its calls; `old` refuses `--compact` with exit 10.
    $dir = Join-Path $scratch 'probe'
    [void][IO.Directory]::CreateDirectory($dir)
    $calls = Join-Path $dir 'calls.log'
    [IO.File]::WriteAllText((Join-Path $dir 'm.json'), '{"compact":true,"families":[{"operations":[{"name":"hash","options":["--algo","nohist"]},{"name":"list","options":["--name"]}]}],"commands":[{"name":"version"}]}')
    $new = Join-Path $dir 'new.cmd'
    $old = Join-Path $dir 'old.cmd'
    [IO.File]::WriteAllText($new, "@echo off`r`necho %*>>`"%~dp0calls.log`"`r`ntype `"%~dp0m.json`"`r`n")
    [IO.File]::WriteAllText($old, "@echo off`r`necho %*>>`"%~dp0calls.log`"`r`nif `"%2`"==`"--compact`" exit /b 10`r`ntype `"%~dp0m.json`"`r`n")

    function Get-Probe {
        # A fresh script process as far as the in-memory state goes.
        Reset-FileDoCliCache
        [IO.File]::WriteAllText($calls, '')
        $cli = Resolve-FileDoCli
        $ok = $null -ne $cli -and $cli.Ops.Contains('list') -and $cli.Ops.Contains('version') -and $cli.NoHistOps.Contains('hash') -and
            -not $cli.NoHistOps.Contains('list') -and (Test-FileDoCliOption -Operation 'list' -Option '--name') -and
            -not (Test-FileDoCliOption -Operation 'list' -Option '--algo') -and -not (Test-FileDoCliOption -Operation 'version' -Option '--name')
        return [pscustomobject]@{ Ok = $ok; Calls = @([IO.File]::ReadAllLines($calls)) }
    }

    $env:FILEDO_CLI_EXE = $new
    $first = Get-Probe
    Assert-Case 'probe-compact' ($first.Ok -and $first.Calls.Count -eq 1 -and $first.Calls[0] -like '*--compact*') ($first.Calls -join '; ')
    $hit = Get-Probe
    Assert-Case 'probe-cache-hit' ($hit.Ok -and $hit.Calls.Count -eq 0) ($hit.Calls -join '; ')

    [IO.File]::AppendAllText($new, "rem changed`r`n")
    $changed = Get-Probe
    Assert-Case 'probe-cache-changed-exe' ($changed.Ok -and $changed.Calls.Count -eq 1)

    $good = [IO.File]::ReadAllText($env:FILEDO_CLI_PROBE_CACHE)
    $bad = @()
    foreach ($damaged in 'garbage', $good.Substring(0, $good.Length - 12)) {
        [IO.File]::WriteAllText($env:FILEDO_CLI_PROBE_CACHE, $damaged)
        $run = Get-Probe
        if (-not ($run.Ok -and $run.Calls.Count -eq 1)) { $bad += "calls=$($run.Calls.Count)" }
    }
    Assert-Case 'probe-cache-damaged' ($bad.Count -eq 0) ($bad -join '; ')

    $env:FILEDO_CLI_EXE = $old
    $older = Get-Probe
    Assert-Case 'probe-old-build' ($older.Ok -and $older.Calls.Count -eq 2 -and $older.Calls[1] -notlike '*--compact*') ($older.Calls -join '; ')
    $olderHit = Get-Probe
    Assert-Case 'probe-old-build-cache-hit' ($olderHit.Ok -and $olderHit.Calls.Count -eq 0)

    if ($null -ne $savedExe) { $env:FILEDO_CLI_EXE = $savedExe } else { Remove-Item Env:FILEDO_CLI_EXE }
    Reset-FileDoCliCache
}

function Test-ResidentExists {
    # Whichever the installed build is: it serves `exists` in `mcp`, or says once that it does not.
    $savedAfter = $env:FILEDO_CLI_MCP_AFTER
    $env:FILEDO_CLI_MCP_AFTER = '1'
    try {
        $missing = Join-Path $scratch 'no-such'
        $good = $true
        foreach ($i in 1, 2) {
            $seen = Test-FileDoPaths -Path @($f1, $subDir, $missing)
            $good = $good -and $seen[$f1] -ceq 'file' -and $seen[$subDir] -ceq 'dir' -and $seen[$missing] -ceq 'none'
        }
        $client = $global:FileDoCliMcpClient
        $cli = Resolve-FileDoCli
        $way = (Get-Content -LiteralPath $statsLog -Tail 1 | ConvertFrom-Json)
        $served = $null -ne $client -and $way.reason -ceq 'mcp'
        $declined = $null -eq $client -and $cli.McpExists -ceq 'none'
        Assert-Case 'resident-exists' ($good -and ($served -or $declined) -and $way.way -ceq 'filedo') "served=$served declined=$declined"
        if ($served) {
            $pidOfServer = $client.Process.Id
            Reset-FileDoCliCache
            Assert-Case 'resident-exists-exit' ($null -eq (Get-Process -Id $pidOfServer -ErrorAction SilentlyContinue))
        }
    } finally {
        if ($null -ne $savedAfter) { $env:FILEDO_CLI_MCP_AFTER = $savedAfter } else { Remove-Item Env:FILEDO_CLI_MCP_AFTER }
    }
}

try {
    [void][IO.Directory]::CreateDirectory($scratch)
    $srcDir = Join-Path $scratch 'src'
    $subDir = Join-Path $srcDir 'nested'
    $hiddenDir = Join-Path $srcDir 'hidden-dir'
    [void][IO.Directory]::CreateDirectory($subDir)
    [void][IO.Directory]::CreateDirectory($hiddenDir)

    $f1 = Join-Path $srcDir 'alpha.txt'
    $f2 = Join-Path $subDir 'beta.txt'
    $fHid = Join-Path $srcDir 'secret.txt'
    $fHidSub = Join-Path $hiddenDir 'inside.txt'
    $fMixed = Join-Path $srcDir 'mixed.txt'
    [IO.File]::WriteAllText($f1, "alpha-content`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($f2, "beta-content`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($fHid, "hid`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::SetAttributes($fHid, [IO.FileAttributes]::Hidden)
    [IO.File]::WriteAllText($fHidSub, "hidsub`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::SetAttributes($hiddenDir, [IO.FileAttributes]::Hidden)
    [IO.File]::WriteAllText($fMixed, "line1`r`nline2`n", [Text.UTF8Encoding]::new($false))

    $cmpSame = Join-Path $scratch 'cmp-same'
    $cmpDiff = Join-Path $scratch 'cmp-diff'
    [void][IO.Directory]::CreateDirectory($cmpSame)
    [void][IO.Directory]::CreateDirectory($cmpDiff)
    $stamp = [datetime]::UtcNow
    [IO.File]::WriteAllText((Join-Path $cmpSame 'one.txt'), 'hello', [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $cmpDiff 'one.txt'), 'HELLO', [Text.UTF8Encoding]::new($false))
    [IO.File]::SetLastWriteTimeUtc((Join-Path $cmpSame 'one.txt'), $stamp)
    [IO.File]::SetLastWriteTimeUtc((Join-Path $cmpDiff 'one.txt'), $stamp)
    $cmpBase = Join-Path $scratch 'cmp-base'
    [void][IO.Directory]::CreateDirectory($cmpBase)
    [IO.File]::WriteAllText((Join-Path $cmpBase 'one.txt'), 'hello', [Text.UTF8Encoding]::new($false))
    [IO.File]::SetLastWriteTimeUtc((Join-Path $cmpBase 'one.txt'), $stamp)

    $oldFile = Join-Path $scratch 'old.txt'
    $newFile = Join-Path $scratch 'new.txt'
    $rtFile = Join-Path $scratch 'replace-target.txt'
    [IO.File]::WriteAllText($oldFile, 'beta-content', [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($newFile, 'beta-updated', [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($rtFile, "beta-content`n", [Text.UTF8Encoding]::new($false))

    # 0. Fast PATH scan & stats disable
    $missSw = [Diagnostics.Stopwatch]::StartNew()
    $missPath = Find-FileDoOnPath -SearchPath (Join-Path $scratch 'no-such-bin')
    $missSw.Stop()
    Assert-Case 'fast-path-scan-miss' ($null -eq $missPath -and $missSw.Elapsed.TotalMilliseconds -lt 500) "ms=$($missSw.Elapsed.TotalMilliseconds)"

    $env:FILEDO_CLI_STATS_LOG = '0'
    Assert-Case 'stats-log-disabled' ((Resolve-FileDoStatsLogPath) -eq '')
    $env:FILEDO_CLI_STATS_LOG = $statsLog
    Assert-Case 'stats-log-override' ((Resolve-FileDoStatsLogPath) -ceq $statsLog)

    # 1. Capability probing & nohist gating
    $cli = Resolve-FileDoCli
    Assert-Case 'live-resolve-cli' ($null -ne $cli -and (Test-Path -LiteralPath $cli.Exe -PathType Leaf)) 'filedo.exe not found'
    if ($null -eq $cli) {
        Add-CheckFinding -Severity notverified -Name 'live-filedo-missing' -Reason 'filedo.exe is not available on this machine'
    } else {
        foreach ($op in @('hash', 'copy', 'move', 'delete', 'backup', 'restore', 'archive list', 'archive extract', 'query processes', 'query system', 'wait', 'mkdir', 'list', 'sizes', 'compare', 'text-info', 'replace-text')) {
            Assert-Case "live-cap-$($op -replace ' ', '-')" (Test-FileDoCliOperation $op) "missing capability '$op'"
        }
        $allNoHistInOps = $true
        foreach ($nh in $cli.NoHistOps) { if (-not $cli.Ops.Contains($nh)) { $allNoHistInOps = $false; break } }
        Assert-Case 'live-nohist-gated' ($cli.NoHistOps.Contains('hash') -and $allNoHistInOps) 'nohist map must be populated from operation options'
        Assert-Case 'live-opt-backup-include-root' (Test-FileDoCliOption -Operation 'backup' -Option '--include-root') 'backup missing --include-root option'

        # Windows PowerShell 5.1: stdin encoding and BOM handling differ from PowerShell 7.
        $probe = Join-Path $scratch 'ps51.ps1'
        $probeOut = Join-Path $scratch 'ps51.txt'
        [IO.File]::WriteAllText($probe, @'
param($Helper, $File)
. $Helper
$OutputEncoding = [Text.Encoding]::UTF8
Write-FileDoText -Path $File -Content ([string][char]0x0416 + "`r`n") -Bom
$r = Read-FileDoFiles -Path $File -As Bytes
($r[$File] -join ',')
'@)
        $psi = [Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File `"$probe`" `"$helperPath`" `"$probeOut`"")
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.EnvironmentVariables.Remove('PSModulePath')
        $ps51Run = [Diagnostics.Process]::Start($psi)

        # 2. Single-file SHA-256 & MD5
        $nativeSha1 = (Get-FileHash -LiteralPath $f1 -Algorithm SHA256).Hash
        $nativeMd5_1 = (Get-FileHash -LiteralPath $f1 -Algorithm MD5).Hash
        $gotShaLower = Get-FileDoSha256 -Path $f1
        $gotShaUpper = Get-FileDoSha256 -Path $f1 -Upper
        $gotMd5Lower = Get-FileDoMd5 -Path $f1
        $gotMd5Upper = Get-FileDoMd5 -Path $f1 -Upper
        Assert-Case 'live-sha256-lower' ($gotShaLower -ceq $nativeSha1.ToLowerInvariant()) "got=$gotShaLower"
        Assert-Case 'live-sha256-upper' ($gotShaUpper -ceq $nativeSha1.ToUpperInvariant()) "got=$gotShaUpper"
        Assert-Case 'live-md5-lower' ($gotMd5Lower -ceq $nativeMd5_1.ToLowerInvariant()) "got=$gotMd5Lower"
        Assert-Case 'live-md5-upper' ($gotMd5Upper -ceq $nativeMd5_1.ToUpperInvariant()) "got=$gotMd5Upper"

        # 3. Batch directory SHA-256 map
        $nativeSha2 = (Get-FileHash -LiteralPath $f2 -Algorithm SHA256).Hash.ToLowerInvariant()
        $map = Get-FileDoDirSha256Map -Path $srcDir
        Assert-Case 'live-dir-hash-top' ($map['alpha.txt'] -ceq $gotShaLower) "got=$($map['alpha.txt'])"
        Assert-Case 'live-dir-hash-nested' ($map['nested/beta.txt'] -ceq $nativeSha2) "got=$($map['nested/beta.txt'])"
        Assert-Case 'live-dir-hash-abs' ($map[$f2] -ceq $nativeSha2) 'abs path key mismatch'

        # 4. List, find-file, sizes (with hidden-entry parity)
        $svcRunning = Test-FileDoService
        $liveFind = @(Find-FileDoFile -Root $srcDir -Name '*.txt' | Sort-Object)
        $wantFind = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter '*.txt' | ForEach-Object { $_.FullName } | Sort-Object)
        Assert-Case 'live-find-file' (($liveFind -join '|') -ceq ($wantFind -join '|')) "got=$($liveFind -join ',') want=$($wantFind -join ',')"

        $liveListTop = @(Get-FileDoList -Path $srcDir | ForEach-Object { $_.path } | Sort-Object)
        Assert-Case 'live-list-top' (($liveListTop -join '|') -ceq 'alpha.txt|mixed.txt|nested') "got=$($liveListTop -join '|')"
        $liveListRec = @(Get-FileDoList -Path $srcDir -Type file -Recurse | ForEach-Object { $_.path } | Sort-Object)
        Assert-Case 'live-list-recurse-file' (($liveListRec -join '|') -ceq 'alpha.txt|mixed.txt|nested/beta.txt') "got=$($liveListRec -join '|')"
        $liveListDir = @(Get-FileDoList -Path $srcDir -Type dir -Recurse | ForEach-Object { $_.path } | Sort-Object)
        Assert-Case 'live-list-dir' (($liveListDir -join '|') -ceq 'nested') "got=$($liveListDir -join '|')"

        $liveSizes = Get-FileDoSizes -Path $srcDir -Depth 1
        Assert-Case 'live-sizes' ($liveSizes.totalFiles -eq 5 -and $liveSizes.rootFilesCount -eq 3 -and $liveSizes.folders.Count -eq 2) "files=$($liveSizes.totalFiles) root=$($liveSizes.rootFilesCount) folders=$($liveSizes.folders.Count)"

        # 5. Compare (--strict --by-hash, incl. same-size same-mtime diff guard for FILEDO-1145)
        $cmpEq = Compare-FileDoFolders -Source $cmpBase -Target $cmpSame
        Assert-Case 'live-compare-equal' ($cmpEq.equal -and $cmpEq.exitCode -eq 0 -and $cmpEq.sameFiles -eq 1) "eq=$($cmpEq.equal) code=$($cmpEq.exitCode)"
        $cmpNeq = Compare-FileDoFolders -Source $cmpBase -Target $cmpDiff
        Assert-Case 'live-compare-diff-same-size-mtime' ((-not $cmpNeq.equal) -and $cmpNeq.exitCode -eq 1 -and $cmpNeq.differentFiles -eq 1) "eq=$($cmpNeq.equal) diff=$($cmpNeq.differentFiles)"

        # 6. text-info & replace-text
        $tiAll = Get-FileDoTextInfo -Path $srcDir
        $tiMixed = Get-FileDoTextInfo -Path $srcDir -OnlyMixed
        Assert-Case 'live-text-info' (@($tiAll.files).Count -ge 2 -and @($tiMixed.files).Count -eq 1 -and $tiMixed.files[0].lineEndings -ceq 'mixed') "mixed=$(@($tiMixed.files).Count)"

        $rtDry = Invoke-FileDoReplaceText -Path @($rtFile) -OldFile $oldFile -NewFile $newFile -Expect '1' -DryRun
        Assert-Case 'live-replace-text-dry' ($rtDry.dryRun -and $rtDry.replacements -eq 1 -and [IO.File]::ReadAllText($rtFile).Contains('beta-content'))
        $rtRun = Invoke-FileDoReplaceText -Path @($rtFile) -OldFile $oldFile -NewFile $newFile -Expect '1' -NoUndo
        Assert-Case 'live-replace-text-apply' ($rtRun.replacements -eq 1 -and [IO.File]::ReadAllText($rtFile).Contains('beta-updated'))

        # 7. Copy, move, delete
        $dstDir = Join-Path $scratch 'dst'
        [void][IO.Directory]::CreateDirectory($dstDir)
        Copy-FileDoItem -Source $f1 -Destination $dstDir -Replace -Permanent
        Assert-Case 'live-copy-file-to-dir' (Test-Path -LiteralPath (Join-Path $dstDir 'alpha.txt') -PathType Leaf)

        $renamed = Join-Path $dstDir 'alpha-renamed.txt'
        Copy-FileDoItem -Source $f1 -Destination $renamed -Replace -Permanent
        Assert-Case 'live-copy-file-renamed' ((Test-Path -LiteralPath $renamed -PathType Leaf) -and (Get-FileHash -LiteralPath $renamed -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $gotShaLower)

        [IO.File]::WriteAllText($f1, "alpha-v2`n", [Text.UTF8Encoding]::new($false))
        $v2Sha = (Get-FileHash -LiteralPath $f1 -Algorithm SHA256).Hash.ToLowerInvariant()
        Copy-FileDoItem -Source $f1 -Destination $renamed -Replace -Permanent
        Assert-Case 'live-copy-overwrite' ((Get-FileHash -LiteralPath $renamed -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $v2Sha)

        $treeDst = Join-Path $scratch 'tree-copy'
        Copy-FileDoItem -Source $srcDir -Destination $treeDst -Replace -Permanent
        Assert-Case 'live-copy-dir-to-dir' (Test-Path -LiteralPath (Join-Path $treeDst 'nested\beta.txt') -PathType Leaf)

        $moveSrc = Join-Path $dstDir 'move-src.txt'
        $moveDst = Join-Path $dstDir 'move-dst.txt'
        [IO.File]::Copy($f1, $moveSrc, $true)
        Move-FileDoItem -Source $moveSrc -Destination $moveDst -Replace -Permanent
        Assert-Case 'live-move-file' ((-not (Test-Path -LiteralPath $moveSrc)) -and (Test-Path -LiteralPath $moveDst -PathType Leaf) -and (Get-FileHash -LiteralPath $moveDst -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $v2Sha)

        # 8. Zip creation, entry listing/extraction & full extraction
        $plainZip = Join-Path $scratch 'plain.zip'
        New-FileDoZip -Source $srcDir -Destination $plainZip
        $plainEntries = @(Get-FileDoArchiveEntries -Path $plainZip | ForEach-Object { $_.path })
        Assert-Case 'live-zip-plain' ($plainEntries -contains 'alpha.txt') ($plainEntries -join ', ')

        $rootZip = Join-Path $scratch 'with-root.zip'
        New-FileDoZip -Source $srcDir -Destination $rootZip -IncludeRoot
        $rootEntries = @(Get-FileDoArchiveEntries -Path $rootZip | ForEach-Object { $_.path })
        Assert-Case 'live-zip-include-root' (($rootEntries | Where-Object { $_ -like 'src/*' -and -not $_.EndsWith('/') }).Count -ge 2) ($rootEntries -join ', ')

        $extractedBeta = Join-Path $scratch 'extracted-beta.txt'
        Expand-FileDoArchiveEntry -Path $rootZip -Entry 'src/nested/beta.txt' -OutFile $extractedBeta -Replace -Permanent
        Assert-Case 'live-archive-extract-entry' ((Test-Path -LiteralPath $extractedBeta -PathType Leaf) -and (Get-FileHash -LiteralPath $extractedBeta -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $nativeSha2)

        $unzipDst = Join-Path $scratch 'unzip-live'
        Expand-FileDoZip -Path $plainZip -Destination $unzipDst -Force -Permanent
        Assert-Case 'live-unzip-plain' ((Test-Path -LiteralPath (Join-Path $unzipDst 'alpha.txt') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $unzipDst 'nested\beta.txt') -PathType Leaf))

        # 9. Process detection, details, count & system info (bare + .exe names, FILEDO-1131)
        $procs = @(Get-FileDoProcesses -Name @('pwsh'))
        Assert-Case 'live-processes-detail' ($procs.Count -ge 1 -and $procs[0].pid -gt 0 -and -not [string]::IsNullOrWhiteSpace([string]$procs[0].path))
        $byId = @(Get-FileDoProcesses -Id $PID -Details)
        Assert-Case 'live-processes-pid-details' ($byId.Count -eq 1 -and $byId[0].pid -eq $PID -and $byId[0].sessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId -and $byId[0].cpuSeconds -gt 0)
        Assert-Case 'live-processes-pid-absent' (@(Get-FileDoProcesses -Id 999999).Count -eq 0 -and @(Get-FileDoProcesses -Id $PID -Name 'definitely-not-running-0467').Count -eq 0)
        Assert-Case 'live-process-running' ((Test-FileDoProcessRunning -Name 'pwsh') -and (Test-FileDoProcessRunning -Name 'pwsh.exe'))
        Assert-Case 'live-process-count' ((Get-FileDoProcessCount -Name 'pwsh') -ge 1)
        Assert-Case 'live-process-absent' (-not (Test-FileDoProcessRunning -Name 'definitely-not-running-0467.exe') -and (Get-FileDoProcessCount -Name 'definitely-not-running-0467') -eq 0)

        $sys = Get-FileDoSystemInfo
        Assert-Case 'live-system-info' ($null -ne $sys -and $sys.logicalProcessors -ge 1 -and $sys.physicalCores -ge 1 -and -not [string]::IsNullOrWhiteSpace([string]$sys.processorName) -and -not [string]::IsNullOrWhiteSpace([string]$sys.osVersion))

        # 10. Wait helpers
        Assert-Case 'live-wait-pid-absent' (Wait-FileDoPid -ProcessId 999999 -Timeout '1s')
        Assert-Case 'live-wait-path-exists' (Wait-FileDoPath -Path $f1 -Condition 'exists' -Timeout '1s')
        Assert-Case 'live-wait-path-absent' (Wait-FileDoPath -Path (Join-Path $scratch 'no-such-file.tmp') -Condition 'absent' -Timeout '1s')
        Assert-Case 'live-wait-path-unlocked' (Wait-FileDoPath -Path $f1 -Condition 'unlocked' -Timeout '1s')
        $hasWaitNameLive = Test-FileDoCliOption -Operation 'wait' -Option '--name'
        if ($hasWaitNameLive) {
            Assert-Case 'live-wait-process-present' (Wait-FileDoProcess -Name 'pwsh' -Timeout '1s' -Poll '100ms')
            Assert-Case 'live-wait-process-absent' (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Absent -Timeout '1s' -Poll '100ms')
            Assert-Case 'live-wait-process-missing-timeout' (-not (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Timeout '60ms' -Poll '20ms'))
            Assert-Case 'live-wait-process-absent-timeout' (-not (Wait-FileDoProcess -Name 'pwsh' -Absent -Timeout '60ms' -Poll '20ms'))
            $waitOpts = $cli.OpOptions['wait']
            $hadNameOpt = $waitOpts.Remove('--name')
            try {
                Assert-Case 'live-wait-process-old-build-present' (Wait-FileDoProcess -Name 'pwsh' -Timeout '500ms' -Poll '50ms')
                Assert-Case 'live-wait-process-old-build-absent' (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Absent -Timeout '500ms' -Poll '50ms')
                Assert-Case 'live-wait-process-old-build-timeout' (-not (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Timeout '60ms' -Poll '20ms'))
            } finally {
                if ($hadNameOpt) { [void]$waitOpts.Add('--name') }
            }
        } else {
            Assert-Case 'live-wait-process-fallback-present' (Wait-FileDoProcess -Name 'pwsh' -Timeout '500ms' -Poll '50ms')
            Assert-Case 'live-wait-process-fallback-absent' (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Absent -Timeout '500ms' -Poll '50ms')
        }

        # 9a. -Permanent leaves no undo run
        $runsBefore = @((& $cli.Exe undo list --json | Out-String | ConvertFrom-Json).data.runs).Count
        New-FileDoDirectory -Path (Join-Path $scratch 'perm-mk') -Permanent
        Expand-FileDoZip -Path $plainZip -Destination (Join-Path $scratch 'perm-unzip') -Force -Permanent
        Expand-FileDoArchiveEntry -Path $plainZip -Entry 'alpha.txt' -OutFile (Join-Path $scratch 'perm-entry.txt') -Permanent
        $runsAfter = @((& $cli.Exe undo list --json | Out-String | ConvertFrom-Json).data.runs).Count
        if ((Test-FileDoCliOption -Operation 'restore' -Option '--permanent') -and (Test-FileDoCliOption -Operation 'archive extract' -Option '--permanent')) {
            Assert-Case 'live-permanent-no-undo-run' ($runsAfter -eq $runsBefore) "runs $runsBefore -> $runsAfter"
        }

        # 10a. Folder creation (nested, repeat no-op, file in the way)
        $mkLive = Join-Path $scratch 'mk-live\a b\c'
        New-FileDoDirectory -Path $mkLive -Permanent
        New-FileDoDirectory -Path $mkLive -Permanent
        Assert-Case 'live-mkdir' (Test-Path -LiteralPath $mkLive -PathType Container)
        $mkRefused = $false
        try { New-FileDoDirectory -Path $f1 -Permanent 3>$null } catch { $mkRefused = $true }
        Assert-Case 'live-mkdir-file-refused' ($mkRefused -and (Test-Path -LiteralPath $f1 -PathType Leaf))

        # 11. Delete (file, folder, missing no-op)
        Remove-FileDoItem -Path $renamed -Permanent
        Assert-Case 'live-delete-file' (-not (Test-Path -LiteralPath $renamed))
        Remove-FileDoItem -Path $treeDst -Permanent
        Assert-Case 'live-delete-dir' (-not (Test-Path -LiteralPath $treeDst))
        Remove-FileDoItem -Path (Join-Path $scratch 'does-not-exist.txt') -Permanent -IgnoreErrors
        Assert-Case 'live-delete-missing-noop' $true

        # 12. NO_SERVICE fallback guard (FILEDO-1094 / FILEDO-1108)
        $env:FILEDO_CLI_NO_SERVICE = '1'
        $nsFind = @(Find-FileDoFile -Root $srcDir -Name '*.txt' | Sort-Object)
        Remove-Item Env:FILEDO_CLI_NO_SERVICE -ErrorAction SilentlyContinue
        Assert-Case 'no-service-find-file' (($nsFind -join '|') -ceq ($wantFind -join '|')) "got=$($nsFind -join ',')"

        Test-WaveTwoHelpers 'live'
        Test-TextHelpers 'live'
        Test-ResidentExists
        Test-ProbeCache
        foreach ($op in 'read-text', 'write-text') {
            Assert-Case "live-opt-$op-base64" (Test-FileDoCliOption -Operation $op -Option '--base64')
        }


        # Runs beside the sections above to keep the test inside 5 s.
        $ps51 = $ps51Run.StandardOutput.ReadToEnd().Trim()
        $ps51Run.WaitForExit()
        Assert-Case 'live-ps51-stdin' ($ps51 -ceq '239,187,191,208,150,13,10') "got=$ps51"
        # 13. Friction detection
        $badRes = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', '--definitely-invalid-flag-0467') -Step 'friction-probe' 3>$null
        Assert-Case 'live-friction-detected' (-not $badRes.Ok -and [bool]$badRes.Friction) $badRes.Friction
        if ($svcRunning) {
            Assert-Case 'live-service-running' $true
        }
    }

    # 14. Native fallback mode (FILEDO_CLI_DISABLE=1)
    $env:FILEDO_CLI_DISABLE = '1'
    Reset-FileDoCliCache
    Assert-Case 'fb-resolve-null' ($null -eq (Resolve-FileDoCli))
    Assert-Case 'fb-cap-false' (-not (Test-FileDoCliOperation 'hash'))
    Test-WaveTwoHelpers 'fb'
    Test-TextHelpers 'fb'

    $wantSha = (Get-FileHash -LiteralPath $f1 -Algorithm SHA256).Hash.ToLowerInvariant()
    $wantMd5 = (Get-FileHash -LiteralPath $f1 -Algorithm MD5).Hash.ToLowerInvariant()
    $wantSha2 = (Get-FileHash -LiteralPath $f2 -Algorithm SHA256).Hash.ToLowerInvariant()

    Assert-Case 'fb-sha256' ((Get-FileDoSha256 -Path $f1) -ceq $wantSha -and (Get-FileDoSha256 -Path $f1 -Upper) -ceq $wantSha.ToUpperInvariant())
    Assert-Case 'fb-md5' ((Get-FileDoMd5 -Path $f1) -ceq $wantMd5 -and (Get-FileDoMd5 -Path $f1 -Upper) -ceq $wantMd5.ToUpperInvariant())

    $fbMap = Get-FileDoDirSha256Map -Path $srcDir
    Assert-Case 'fb-dir-hash-map' ($fbMap['alpha.txt'] -ceq $wantSha -and $fbMap['nested/beta.txt'] -ceq $wantSha2 -and $fbMap[$f2] -ceq $wantSha2)

    $fbFind = @(Find-FileDoFile -Root $srcDir -Name '*.txt' | Sort-Object)
    $wantFind2 = @(Get-ChildItem -LiteralPath $srcDir -Recurse -File -Filter '*.txt' | ForEach-Object { $_.FullName } | Sort-Object)
    Assert-Case 'fb-find-file' (($fbFind -join '|') -ceq ($wantFind2 -join '|'))
    $fbListTop = @(Get-FileDoList -Path $srcDir | ForEach-Object { $_.path } | Sort-Object)
    Assert-Case 'fb-list-top' (($fbListTop -join '|') -ceq 'alpha.txt|mixed.txt|nested')
    $fbListRec = @(Get-FileDoList -Path $srcDir -Type file -Recurse | ForEach-Object { $_.path } | Sort-Object)
    Assert-Case 'fb-list-recurse-file' (($fbListRec -join '|') -ceq 'alpha.txt|mixed.txt|nested/beta.txt')
    $fbSizes = Get-FileDoSizes -Path $srcDir -Depth 1
    Assert-Case 'fb-sizes' ($fbSizes.totalFiles -eq 5 -and $fbSizes.rootFilesCount -eq 3 -and $fbSizes.folders.Count -eq 2 -and $fbSizes.answeredBy -ceq 'native')

    $fbCmpEq = Compare-FileDoFolders -Source $cmpBase -Target $cmpSame
    $fbCmpDiff = Compare-FileDoFolders -Source $cmpBase -Target $cmpDiff
    Assert-Case 'fb-compare' ($fbCmpEq.equal -and -not $fbCmpDiff.equal -and $fbCmpDiff.differentFiles -eq 1)

    $fbTi = Get-FileDoTextInfo -Path $srcDir -OnlyMixed
    Assert-Case 'fb-text-info' (@($fbTi.files).Count -eq 1 -and $fbTi.files[0].lineEndings -ceq 'mixed')

    [IO.File]::WriteAllText($rtFile, "beta-content`n", [Text.UTF8Encoding]::new($false))
    $fbRtDry = Invoke-FileDoReplaceText -Path @($rtFile) -OldFile $oldFile -NewFile $newFile -Expect '1' -DryRun
    Assert-Case 'fb-replace-text-dry' ($fbRtDry.dryRun -and $fbRtDry.replacements -eq 1 -and [IO.File]::ReadAllText($rtFile).Contains('beta-content'))
    $fbRt = Invoke-FileDoReplaceText -Path @($rtFile) -OldFile $oldFile -NewFile $newFile -Expect '1'
    Assert-Case 'fb-replace-text-apply' ($fbRt.replacements -eq 1 -and [IO.File]::ReadAllText($rtFile).Contains('beta-updated'))

    $fbCopy = Join-Path $scratch 'fb-copy.txt'
    Copy-FileDoItem -Source $f1 -Destination $fbCopy -Replace -Permanent
    Assert-Case 'fb-copy-file' ((Test-Path -LiteralPath $fbCopy -PathType Leaf) -and (Get-FileDoSha256 $fbCopy) -ceq $wantSha)

    $fbTree = Join-Path $scratch 'fb-tree'
    Copy-FileDoItem -Source $srcDir -Destination $fbTree -Replace -Permanent
    Assert-Case 'fb-copy-dir' (Test-Path -LiteralPath (Join-Path $fbTree 'nested\beta.txt') -PathType Leaf)

    $fbMoveDst = Join-Path $scratch 'fb-moved.txt'
    Move-FileDoItem -Source $fbCopy -Destination $fbMoveDst -Replace -Permanent
    Assert-Case 'fb-move-file' ((-not (Test-Path -LiteralPath $fbCopy)) -and (Test-Path -LiteralPath $fbMoveDst -PathType Leaf) -and (Get-FileDoSha256 $fbMoveDst) -ceq $wantSha)
    $fbCopy = $fbMoveDst

    $fbZip = Join-Path $scratch 'fb.zip'
    New-FileDoZip -Source $srcDir -Destination $fbZip
    $fbEntries = @(Get-FileDoArchiveEntries -Path $fbZip | ForEach-Object { $_.path })
    Assert-Case 'fb-archive-list' ($fbEntries -contains 'alpha.txt') ($fbEntries -join ', ')
    $fbExtracted = Join-Path $scratch 'fb-extracted-alpha.txt'
    Expand-FileDoArchiveEntry -Path $fbZip -Entry 'alpha.txt' -OutFile $fbExtracted -Replace -Permanent
    Assert-Case 'fb-archive-extract' ((Test-Path -LiteralPath $fbExtracted -PathType Leaf) -and (Get-FileDoSha256 $fbExtracted) -ceq $wantSha)
    $fbUnzip = Join-Path $scratch 'fb-unzip'
    Expand-FileDoZip -Path $fbZip -Destination $fbUnzip -Force -Permanent
    Assert-Case 'fb-zip-and-unzip' ((Test-Path -LiteralPath (Join-Path $fbUnzip 'alpha.txt') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $fbUnzip 'nested\beta.txt') -PathType Leaf))

    $fbProcs = @(Get-FileDoProcesses -Name @('pwsh'))
    Assert-Case 'fb-processes-detail' ($fbProcs.Count -ge 1 -and $fbProcs[0].pid -gt 0)
    $byId = @(Get-FileDoProcesses -Id $PID -Details)
    Assert-Case 'fb-processes-pid-details' ($byId.Count -eq 1 -and $byId[0].pid -eq $PID -and $byId[0].sessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId -and $byId[0].cpuSeconds -gt 0)
    Assert-Case 'fb-processes-pid-absent' (@(Get-FileDoProcesses -Id 999999).Count -eq 0 -and @(Get-FileDoProcesses -Id $PID -Name 'definitely-not-running-0467').Count -eq 0)
    Assert-Case 'fb-process-running' (Test-FileDoProcessRunning -Name 'pwsh')
    Assert-Case 'fb-process-count' ((Get-FileDoProcessCount -Name 'pwsh') -ge 1 -and (Get-FileDoProcessCount -Name 'definitely-not-running-0467') -eq 0)

    $fbSys = Get-FileDoSystemInfo
    Assert-Case 'fb-system-info' ($null -ne $fbSys -and $fbSys.logicalProcessors -ge 1 -and -not [string]::IsNullOrWhiteSpace([string]$fbSys.processorName) -and -not [string]::IsNullOrWhiteSpace([string]$fbSys.osVersion))

    Assert-Case 'fb-wait-pid' (Wait-FileDoPid -ProcessId 999999 -Timeout '200ms')
    Assert-Case 'fb-wait-path-exists' (Wait-FileDoPath -Path $f1 -Condition 'exists' -Timeout '200ms')
    Assert-Case 'fb-wait-path-absent' (Wait-FileDoPath -Path (Join-Path $scratch 'no-such-file.tmp') -Condition 'absent' -Timeout '200ms')
    Assert-Case 'fb-wait-path-unlocked' (Wait-FileDoPath -Path $f1 -Condition 'unlocked' -Timeout '200ms')
    Assert-Case 'fb-wait-process-present' (Wait-FileDoProcess -Name 'pwsh' -Timeout '200ms' -Poll '50ms')
    Assert-Case 'fb-wait-process-absent' (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Absent -Timeout '200ms' -Poll '50ms')
    Assert-Case 'fb-wait-process-timeout' (-not (Wait-FileDoProcess -Name 'definitely-not-running-0491' -Timeout '60ms' -Poll '20ms'))

    $mkFb = Join-Path $scratch 'mk-fb\a b\c'
    New-FileDoDirectory -Path $mkFb -Permanent
    New-FileDoDirectory -Path $mkFb -Permanent
    Assert-Case 'fb-mkdir' (Test-Path -LiteralPath $mkFb -PathType Container)
    $mkRefused = $false
    try { New-FileDoDirectory -Path $f1 -Permanent } catch { $mkRefused = $true }
    Assert-Case 'fb-mkdir-file-refused' ($mkRefused -and (Test-Path -LiteralPath $f1 -PathType Leaf))

    Remove-FileDoItem -Path $fbCopy -Permanent
    Remove-FileDoItem -Path $fbTree -Permanent
    Remove-FileDoItem -Path (Join-Path $scratch 'does-not-exist.txt') -Permanent -IgnoreErrors
    Assert-Case 'fb-delete' (-not (Test-Path -LiteralPath $fbCopy) -and -not (Test-Path -LiteralPath $fbTree))

    # 15. JSONL stats log + FileDoStats.ps1 report & measure
    [IO.File]::AppendAllText($statsLog, "{not-valid-json`n", [Text.UTF8Encoding]::new($false))
    $beforeLen = (Get-Item -LiteralPath $statsLog).Length
    $firstGood = [IO.File]::ReadLines($statsLog, [Text.UTF8Encoding]::new($false)) | Where-Object { $_ -like '*"ts"*' } | Select-Object -First 1
    $sampleRow = if ($firstGood) { $firstGood | ConvertFrom-Json } else { $null }
    $hasKeys = $null -ne $sampleRow -and @('ts', 'timestampUtc', 'step', 'operation', 'way', 'ms', 'exitCode', 'reason', 'repo', 'pid' | Where-Object { -not $sampleRow.PSObject.Properties[$_] }).Count -eq 0
    Assert-Case 'stats-row-schema' $hasKeys

    $reportJson = (& $statsScript report -LogPath $statsLog -Json | Out-String)
    $reportExit = $LASTEXITCODE
    $reportObj = $reportJson | ConvertFrom-Json
    $afterLen = (Get-Item -LiteralPath $statsLog).Length
    $hasNoServiceReason = @($reportObj.steps | Where-Object { $_.step -eq 'find-file' -and $_.fallbackReasons.PSObject.Properties['no-service'] }).Count -eq 1
    $waitStep = @($reportObj.steps | Where-Object { $_.step -eq 'wait-process' }) | Select-Object -First 1
    Assert-Case 'stats-report-json' ($reportExit -eq 0 -and $reportObj.totalRows -gt 20 -and $reportObj.skippedLines -eq 1 -and $beforeLen -eq $afterLen) "exit=$reportExit rows=$($reportObj.totalRows) skip=$($reportObj.skippedLines)"
    if ($null -ne $cli) {
        Assert-Case 'stats-report-no-service-reason' $hasNoServiceReason
        Assert-Case 'stats-report-wait-process-option-missing' ($null -ne $waitStep -and $null -ne $waitStep.fallbackReasons.PSObject.Properties['option-missing'])
        if ($hasWaitNameLive) {
            Assert-Case 'stats-report-wait-process-filedo' ($null -ne $waitStep -and [int]$waitStep.filedoCount -ge 4) "filedoCount=$(if ($waitStep) { $waitStep.filedoCount } else { 0 })"
        }
    }

    Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue
    $measureJson = (& $statsScript measure -Step hash -Runs 1 -Json | Out-String)
    $measureExit = $LASTEXITCODE
    $measureArr = @($measureJson | ConvertFrom-Json)
    Assert-Case 'stats-measure-hash' ($measureExit -eq 0 -and $measureArr.Count -eq 1 -and $measureArr[0].sameResult -eq $true -and $measureArr[0].filedoErrors -eq 0 -and $measureArr[0].nativeErrors -eq 0) "exit=$measureExit"
} finally {
    if ($null -ne $savedDisable) { $env:FILEDO_CLI_DISABLE = $savedDisable } else { Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue }
    if ($null -ne $savedStatsLog) { $env:FILEDO_CLI_STATS_LOG = $savedStatsLog } else { Remove-Item Env:FILEDO_CLI_STATS_LOG -ErrorAction SilentlyContinue }
    if ($null -ne $savedState) { $env:FILEDO_STATE_DIR = $savedState } else { Remove-Item Env:FILEDO_STATE_DIR -ErrorAction SilentlyContinue }
    if ($null -ne $savedNoService) { $env:FILEDO_CLI_NO_SERVICE = $savedNoService } else { Remove-Item Env:FILEDO_CLI_NO_SERVICE -ErrorAction SilentlyContinue }
    Reset-FileDoCliCache
    if ($null -ne $savedProbeCache) { $env:FILEDO_CLI_PROBE_CACHE = $savedProbeCache } else { Remove-Item Env:FILEDO_CLI_PROBE_CACHE -ErrorAction SilentlyContinue }
    if ($null -ne $savedExe) { $env:FILEDO_CLI_EXE = $savedExe } else { Remove-Item Env:FILEDO_CLI_EXE -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
}

$clock.Stop()
Write-Host ('{0} cases in {1:N1} s' -f $script:cases, $clock.Elapsed.TotalSeconds)
Complete-Check
