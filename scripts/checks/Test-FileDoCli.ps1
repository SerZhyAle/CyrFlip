<#
.SYNOPSIS
  Fast (<5 s) self-test for scripts/FileDoCli.ps1 (CYRFLP-0218).

.DESCRIPTION
  Exercises every helper function in scripts/FileDoCli.ps1 in both live FileDO CLI
  mode and FILEDO_CLI_DISABLE=1 native PowerShell fallback mode on an isolated
  scratch folder under temp/CYRFLP-0218/.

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
if (-not (Test-Path -LiteralPath $helperPath -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'helper-missing' -Reason 'scripts/FileDoCli.ps1 not found'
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

$clock = [Diagnostics.Stopwatch]::StartNew()
$scratch = Join-Path $repoRoot ("temp\CYRFLP-0218\cli-selftest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$savedDisable = $env:FILEDO_CLI_DISABLE
Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue
Reset-FileDoCliCache

try {
    [void][IO.Directory]::CreateDirectory($scratch)
    $srcDir = Join-Path $scratch 'src'
    $subDir = Join-Path $srcDir 'nested'
    [void][IO.Directory]::CreateDirectory($subDir)

    $f1 = Join-Path $srcDir 'alpha.txt'
    $f2 = Join-Path $subDir 'beta.txt'
    [IO.File]::WriteAllText($f1, "alpha-content`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($f2, "beta-content`n", [Text.UTF8Encoding]::new($false))

    # 1. Capability probing & nohist gating
    $cli = Resolve-FileDoCli
    Assert-Case 'live-resolve-cli' ($null -ne $cli -and (Test-Path -LiteralPath $cli.Exe -PathType Leaf)) 'filedo.exe not found'
    if ($null -eq $cli) {
        Add-CheckFinding -Severity notverified -Name 'live-filedo-missing' -Reason 'filedo.exe is not available on this machine'
    } else {
        foreach ($op in @('hash', 'copy', 'move', 'delete', 'backup', 'restore', 'archive list', 'archive extract', 'query processes', 'query system', 'wait')) {
            Assert-Case "live-cap-$($op -replace ' ', '-')" (Test-FileDoCliOperation $op) "missing capability '$op'"
        }
        $allNoHistInOps = $true
        foreach ($nh in $cli.NoHistOps) { if (-not $cli.Ops.Contains($nh)) { $allNoHistInOps = $false; break } }
        Assert-Case 'live-nohist-gated' ($cli.NoHistOps.Contains('hash') -and $allNoHistInOps) 'nohist map must be populated from operation options'
        Assert-Case 'live-opt-backup-include-root' (Test-FileDoCliOption -Operation 'backup' -Option '--include-root') 'backup missing --include-root option'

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

        # 4. Copy: file -> dir, file -> renamed file, overwrite, dir -> dir
        $dstDir = Join-Path $scratch 'dst'
        [void][IO.Directory]::CreateDirectory($dstDir)
        Copy-FileDoItem -Source $f1 -Destination $dstDir -Replace -Permanent
        Assert-Case 'live-copy-file-to-dir' (Test-Path -LiteralPath (Join-Path $dstDir 'alpha.txt') -PathType Leaf)

        $renamed = Join-Path $dstDir 'alpha-renamed.txt'
        Copy-FileDoItem -Source $f1 -Destination $renamed -Replace -Permanent
        Assert-Case 'live-copy-file-renamed' ((Test-Path -LiteralPath $renamed -PathType Leaf) -and (Get-FileDoSha256 $renamed) -ceq $gotShaLower)

        [IO.File]::WriteAllText($f1, "alpha-v2`n", [Text.UTF8Encoding]::new($false))
        $v2Sha = Get-FileDoSha256 -Path $f1
        Copy-FileDoItem -Source $f1 -Destination $renamed -Replace -Permanent
        Assert-Case 'live-copy-overwrite' ((Get-FileDoSha256 $renamed) -ceq $v2Sha)

        $treeDst = Join-Path $scratch 'tree-copy'
        Copy-FileDoItem -Source $srcDir -Destination $treeDst -Replace -Permanent
        Assert-Case 'live-copy-dir-to-dir' (Test-Path -LiteralPath (Join-Path $treeDst 'nested\beta.txt') -PathType Leaf)

        $moveSrc = Join-Path $dstDir 'move-src.txt'
        $moveDst = Join-Path $dstDir 'move-dst.txt'
        Copy-FileDoItem -Source $f1 -Destination $moveSrc -Replace -Permanent
        Move-FileDoItem -Source $moveSrc -Destination $moveDst -Replace -Permanent
        Assert-Case 'live-move-file' ((-not (Test-Path -LiteralPath $moveSrc)) -and (Test-Path -LiteralPath $moveDst -PathType Leaf) -and (Get-FileDoSha256 $moveDst) -ceq $v2Sha)

        # 5. Zip creation, entry listing/extraction & full extraction
        $plainZip = Join-Path $scratch 'plain.zip'
        New-FileDoZip -Source $srcDir -Destination $plainZip
        $plainEntries = @(Get-FileDoArchiveEntries -Path $plainZip | ForEach-Object { $_.path })
        Assert-Case 'live-zip-plain' ($plainEntries -contains 'alpha.txt') ($plainEntries -join ', ')

        $rootZip = Join-Path $scratch 'with-root.zip'
        New-FileDoZip -Source $srcDir -Destination $rootZip -IncludeRoot
        $rootEntries = @(Get-FileDoArchiveEntries -Path $rootZip | ForEach-Object { $_.path })
        Assert-Case 'live-zip-include-root' (($rootEntries | Where-Object { $_ -like 'src/*' -and -not $_.EndsWith('/') }).Count -ge 2) ($rootEntries -join ', ')

        $extractedBeta = Join-Path $scratch 'extracted-beta.txt'
        Expand-FileDoArchiveEntry -Path $rootZip -Entry 'src/nested/beta.txt' -OutFile $extractedBeta -Replace
        Assert-Case 'live-archive-extract-entry' ((Test-Path -LiteralPath $extractedBeta -PathType Leaf) -and (Get-FileDoSha256 $extractedBeta) -ceq $nativeSha2)

        $unzipDst = Join-Path $scratch 'unzip-live'
        Expand-FileDoZip -Path $plainZip -Destination $unzipDst -Force
        Assert-Case 'live-unzip-plain' ((Test-Path -LiteralPath (Join-Path $unzipDst 'alpha.txt') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $unzipDst 'nested\beta.txt') -PathType Leaf))

        # 6. Process detection, details, count & system info
        $procProbe = Invoke-FileDoJson -Operation 'query processes' -Arguments @('query', 'processes', '--name', 'pwsh.exe')
        Assert-Case 'live-query-processes-clean' ($procProbe.Ok -and -not $procProbe.Friction -and @($procProbe.Json.data.processes).Count -gt 0) $procProbe.Friction
        $procs = @(Get-FileDoProcesses -Name @('pwsh'))
        Assert-Case 'live-processes-detail' ($procs.Count -ge 1 -and $procs[0].pid -gt 0 -and -not [string]::IsNullOrWhiteSpace([string]$procs[0].path))
        Assert-Case 'live-process-running' (Test-FileDoProcessRunning -Name 'pwsh')
        Assert-Case 'live-process-count' ((Get-FileDoProcessCount -Name 'pwsh') -ge 1)
        Assert-Case 'live-process-absent' (-not (Test-FileDoProcessRunning -Name 'definitely-not-running-0218.exe') -and (Get-FileDoProcessCount -Name 'definitely-not-running-0218.exe') -eq 0)

        $sys = Get-FileDoSystemInfo
        Assert-Case 'live-system-info' ($null -ne $sys -and $sys.logicalProcessors -ge 1 -and $sys.physicalCores -ge 1 -and -not [string]::IsNullOrWhiteSpace([string]$sys.processorName) -and -not [string]::IsNullOrWhiteSpace([string]$sys.osVersion))

        # 7. Wait helpers
        Assert-Case 'live-wait-pid-absent' (Wait-FileDoPid -ProcessId 999999 -Timeout '1s')
        Assert-Case 'live-wait-path-exists' (Wait-FileDoPath -Path $f1 -Condition 'exists' -Timeout '1s')
        Assert-Case 'live-wait-path-absent' (Wait-FileDoPath -Path (Join-Path $scratch 'no-such-file.tmp') -Condition 'absent' -Timeout '1s')
        Assert-Case 'live-wait-path-unlocked' (Wait-FileDoPath -Path $f1 -Condition 'unlocked' -Timeout '1s')

        # 8. Delete (file, folder, missing no-op, -IgnoreErrors)
        Remove-FileDoItem -Path $renamed -Permanent
        Assert-Case 'live-delete-file' (-not (Test-Path -LiteralPath $renamed))
        Remove-FileDoItem -Path $treeDst -Permanent
        Assert-Case 'live-delete-dir' (-not (Test-Path -LiteralPath $treeDst))
        Remove-FileDoItem -Path (Join-Path $scratch 'does-not-exist.txt') -Permanent -IgnoreErrors
        Assert-Case 'live-delete-missing-noop' $true

        # 9. Friction detection
        $badRes = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', '--definitely-invalid-flag-0218') 3>$null
        Assert-Case 'live-friction-detected' (-not $badRes.Ok -and [bool]$badRes.Friction) $badRes.Friction
    }

    # 10. Native fallback mode (FILEDO_CLI_DISABLE=1)
    $env:FILEDO_CLI_DISABLE = '1'
    Reset-FileDoCliCache
    Assert-Case 'fb-resolve-null' ($null -eq (Resolve-FileDoCli))
    Assert-Case 'fb-cap-false' (-not (Test-FileDoCliOperation 'hash'))

    $wantSha = (Get-FileHash -LiteralPath $f1 -Algorithm SHA256).Hash.ToLowerInvariant()
    $wantMd5 = (Get-FileHash -LiteralPath $f1 -Algorithm MD5).Hash.ToLowerInvariant()
    $wantSha2 = (Get-FileHash -LiteralPath $f2 -Algorithm SHA256).Hash.ToLowerInvariant()

    Assert-Case 'fb-sha256' ((Get-FileDoSha256 -Path $f1) -ceq $wantSha -and (Get-FileDoSha256 -Path $f1 -Upper) -ceq $wantSha.ToUpperInvariant())
    Assert-Case 'fb-md5' ((Get-FileDoMd5 -Path $f1) -ceq $wantMd5 -and (Get-FileDoMd5 -Path $f1 -Upper) -ceq $wantMd5.ToUpperInvariant())

    $fbMap = Get-FileDoDirSha256Map -Path $srcDir
    Assert-Case 'fb-dir-hash-map' ($fbMap['alpha.txt'] -ceq $wantSha -and $fbMap['nested/beta.txt'] -ceq $wantSha2 -and $fbMap[$f2] -ceq $wantSha2)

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
    Expand-FileDoArchiveEntry -Path $fbZip -Entry 'alpha.txt' -OutFile $fbExtracted -Replace
    Assert-Case 'fb-archive-extract' ((Test-Path -LiteralPath $fbExtracted -PathType Leaf) -and (Get-FileDoSha256 $fbExtracted) -ceq $wantSha)
    $fbUnzip = Join-Path $scratch 'fb-unzip'
    Expand-FileDoZip -Path $fbZip -Destination $fbUnzip -Force
    Assert-Case 'fb-zip-and-unzip' ((Test-Path -LiteralPath (Join-Path $fbUnzip 'alpha.txt') -PathType Leaf) -and (Test-Path -LiteralPath (Join-Path $fbUnzip 'nested\beta.txt') -PathType Leaf))

    $fbProcs = @(Get-FileDoProcesses -Name @('pwsh'))
    Assert-Case 'fb-processes-detail' ($fbProcs.Count -ge 1 -and $fbProcs[0].pid -gt 0)
    Assert-Case 'fb-process-running' (Test-FileDoProcessRunning -Name 'pwsh')
    Assert-Case 'fb-process-count' ((Get-FileDoProcessCount -Name 'pwsh') -ge 1 -and (Get-FileDoProcessCount -Name 'definitely-not-running-0218') -eq 0)

    $fbSys = Get-FileDoSystemInfo
    Assert-Case 'fb-system-info' ($null -ne $fbSys -and $fbSys.logicalProcessors -ge 1 -and -not [string]::IsNullOrWhiteSpace([string]$fbSys.processorName) -and -not [string]::IsNullOrWhiteSpace([string]$fbSys.osVersion))

    Assert-Case 'fb-wait-pid' (Wait-FileDoPid -ProcessId 999999 -Timeout '200ms')
    Assert-Case 'fb-wait-path-exists' (Wait-FileDoPath -Path $f1 -Condition 'exists' -Timeout '200ms')
    Assert-Case 'fb-wait-path-absent' (Wait-FileDoPath -Path (Join-Path $scratch 'no-such-file.tmp') -Condition 'absent' -Timeout '200ms')
    Assert-Case 'fb-wait-path-unlocked' (Wait-FileDoPath -Path $f1 -Condition 'unlocked' -Timeout '200ms')

    Remove-FileDoItem -Path $fbCopy -Permanent
    Remove-FileDoItem -Path $fbTree -Permanent
    Remove-FileDoItem -Path (Join-Path $scratch 'does-not-exist.txt') -Permanent -IgnoreErrors
    Assert-Case 'fb-delete' (-not (Test-Path -LiteralPath $fbCopy) -and -not (Test-Path -LiteralPath $fbTree))
} finally {
    if ($null -ne $savedDisable) { $env:FILEDO_CLI_DISABLE = $savedDisable } else { Remove-Item Env:FILEDO_CLI_DISABLE -ErrorAction SilentlyContinue }
    Reset-FileDoCliCache
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
}

$clock.Stop()
Write-Host ('{0} cases in {1:N1} s' -f $script:cases, $clock.Elapsed.TotalSeconds)
Complete-Check
