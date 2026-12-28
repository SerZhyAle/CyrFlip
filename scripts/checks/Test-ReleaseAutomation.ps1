#requires -Version 7.0
<#
.SYNOPSIS
    Fast offline verification suite for CYRFLP-0243 release speed-up automation (items A-G).

.DESCRIPTION
    Exercises all seven items of CYRFLP-0243 in <= 5 s using isolated temp sandboxes and stubs:
      A. Standing stale-help waiver in release.ps1 (default AcceptStaleCaptures unless -RequireFreshHelp).
      B. Release skill & checklist path/switch parity (zero legacy dead paths).
      C. Nightly test runner ticket filing & deduplication against PLAN/spec-catalog.jsonl.
      D. Resumable release chain (dry-run, happy path, post-tag resume without re-tagging, SHA mismatch, manual Store fallback).
      E. Single release-notes renderer & checker (render, -Check, tamper detection, cap, forbidden terms, Store JSON).
      F. Store submission wrapper (draft, refusal, manual fallback, sanitized evidence JSONL, real Store-Submission.ps1 + stub msstore).
      G. Fast contract-lag gate (pass, behind fail, -Offline skip).

    Exit codes (CHECK-VERDICT): 0 PASS, 1 FAIL, 2 COULD NOT VERIFY.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

$ScriptDir = $PSScriptRoot
$RepoRoot = Split-Path -Parent (Split-Path -Parent $ScriptDir)
. (Join-Path $RepoRoot 'scripts\FileDoCli.ps1')

$clock = [Diagnostics.Stopwatch]::StartNew()
$script:Cases = 0
$script:AutoFindings = [System.Collections.Generic.List[hashtable]]::new()

function Assert-Auto([string]$Name, [bool]$Condition, [string]$Detail = '') {
    $script:Cases++
    if (-not $Condition) {
        $script:AutoFindings.Add(@{ Severity = 'fail'; Name = $Name; Reason = $Detail })
    }
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-relauto-' + [Guid]::NewGuid().ToString('N'))
New-FileDoDirectory -Path $tmp -Permanent

$savedEnv = @{
    PluginRoot = $env:CLAUDE_PLUGIN_ROOT
    Expiry     = $env:CYRFLIP_STORE_CREDENTIAL_EXPIRY
    Path       = $env:PATH
}

function Read-Raw([string]$Path) { (Read-FileDoFiles -Path @($Path) -As Raw)[$Path] }
function Read-Text([string]$Path) { (Read-FileDoFiles -Path @($Path) -As Text)[$Path] }

function Invoke-ScriptInProc([string]$ScriptPath, [hashtable]$Params) {
    $global:LASTEXITCODE = 0
    $out = @(& $ScriptPath @Params *>&1 | ForEach-Object { "$_" })
    return [pscustomobject]@{ Code = [int]$global:LASTEXITCODE; Lines = @($out | Where-Object { $_.Trim() }) }
}

try {
    # ---- A. Standing stale-help waiver ---------------------------------------------------------------
    $releasePath = Join-Path $RepoRoot 'release.ps1'
    $helpGatePath = Join-Path $RepoRoot 'scripts\help\Test-ContextHelp.ps1'
    $skillPath = Join-Path $RepoRoot '.claude\skills\release\SKILL.md'
    $storeWrap = Join-Path $RepoRoot 'publishing\msix\Invoke-StoreSubmission.ps1'
    # One FileDO spawn for every static read (CYRFLP-0546); Raw equals Get-Content -Raw.
    $static = Read-FileDoFiles -Path @($releasePath, $helpGatePath, $skillPath, $storeWrap) -As Raw
    $releaseText = $static[$releasePath]
    $helpGateText = $static[$helpGatePath]
    Assert-Auto 'A1-require-fresh-switch' ($releaseText -match '\[switch\] \$RequireFreshHelp') 'release.ps1 lacks -RequireFreshHelp'
    Assert-Auto 'A2-default-accept-stale' ($releaseText -match '\$acceptStale\s*=\s*-not \$RequireFreshHelp' -and $releaseText -match 'help-stale-accepted\.jsonl') 'release.ps1 does not accept stale help by default with logging'
    Assert-Auto 'A3-help-gate-contract-intact' ($helpGateText -match 'if \(\$Release -and \$AcceptStaleCaptures\)' -and $helpGateText -match "Name 'capture-stale'") 'Test-ContextHelp.ps1 rung 2 contract altered'

    # ---- B. Release skill path & switch parity -------------------------------------------------------
    $skillText = $static[$skillPath]
    Assert-Auto 'B1-no-legacy-paths' ($skillText -notmatch '(?<![a-z0-9_/-])msix/|(?<![a-z0-9_/-])winget/|tools/site|tools/release-ledger\.ps1|(?<!dev/)releases/|(?<![a-z0-9_/-])/docs\b|signed GitHub build') 'release SKILL.md still mentions legacy paths or signed GitHub build'
    Assert-Auto 'B2-mentions-unsigned' ($skillText -match 'unsigned') 'release SKILL.md must state releases ship unsigned'

    $pathMatches = [regex]::Matches($skillText, '(?:publishing|scripts|dev|vscode-extension|site)/[A-Za-z0-9_./<>*-]+')
    $b3Items = @(foreach ($pm in $pathMatches) {
        $rel = $pm.Value.TrimEnd('.', ',', ')', '`')
        if ($rel -match '[<>*]' -or $rel -eq 'publishing/release-notes/next.txt') { continue }
        [pscustomobject]@{ Rel = $rel; Full = (Join-Path $RepoRoot ($rel -replace '/', '\')) }
    })
    $b3Exists = if ($b3Items.Count -gt 0) { Test-FileDoPaths -Path @($b3Items | ForEach-Object { $_.Full } | Select-Object -Unique) } else { @{} }
    foreach ($item in $b3Items) {
        Assert-Auto "B3-path-$($item.Rel)" ($b3Exists[$item.Full] -ne 'none') "Path '$($item.Rel)' referenced in release SKILL.md does not exist on disk"
    }

    $tokens = $null; $parseErrs = $null
    $releaseAst = [System.Management.Automation.Language.Parser]::ParseFile($releasePath, [ref]$tokens, [ref]$parseErrs)
    Assert-Auto 'B4-release-parse' ($parseErrs.Count -eq 0) 'release.ps1 AST parse failed'
    $releaseParams = @($releaseAst.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
    foreach ($sw in @('Version', 'Push', 'VerifiedPreflight', 'SkipTests', 'RequireFreshHelp', 'AcceptStaleHelp', 'SkipStoreChannel', 'SkipContractLag', 'Offline')) {
        Assert-Auto "B4-release-param-$sw" ($releaseParams -contains $sw) "release.ps1 missing -$sw"
    }

    $chainPath = Join-Path $RepoRoot 'scripts\release\Invoke-ReleaseChain.ps1'
    $chainAst = [System.Management.Automation.Language.Parser]::ParseFile($chainPath, [ref]$tokens, [ref]$parseErrs)
    Assert-Auto 'B5-chain-parse' ($parseErrs.Count -eq 0) 'Invoke-ReleaseChain.ps1 AST parse failed'
    $chainParams = @($chainAst.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
    foreach ($sw in @('Version', 'Resume', 'DryRun', 'CommitStore', 'SkipTests', 'RequireFreshHelp', 'SkipStoreChannel', 'SkipContractLag', 'Offline')) {
        Assert-Auto "B5-chain-param-$sw" ($chainParams -contains $sw) "Invoke-ReleaseChain.ps1 missing -$sw"
    }

    # ---- C. Nightly test runner (reports to the shared night reporter) -------------------------------
    $nightlyPath = Join-Path $RepoRoot 'scripts\release\Invoke-NightlyTests.ps1'
    $nLog = Join-Path (Join-Path $tmp 'nightly') 'logs'

    $global:RelAutoState = @{
        Reports    = [System.Collections.Generic.List[string]]::new()
        TagCalls   = 0
        FailWinget = $true
    }
    $report = {
        param($r)
        $lines = if ($r.FailureFile) { @((Read-FileDoFiles -Path @($r.FailureFile) -As Lines)[$r.FailureFile]) -join '|' } else { '' }
        $global:RelAutoState.Reports.Add("$($r.Action);$($r.Verdict);$lines")
        @{ ExitCode = 0; Output = @() }
    }
    $greenOverrides = @{
        copy = { param($c) New-FileDoDirectory -Path $c.CopyRoot -Permanent }
        fast = { 0 }
        build = { 0 }
        test = { @{ ExitCode = 0; FailedTests = @() } }
        report = $report
    }
    $rC1 = Invoke-ScriptInProc $nightlyPath @{ RepoRoot = $RepoRoot; LogDir = $nLog; RunnerOverrides = $greenOverrides }
    $seen = $global:RelAutoState.Reports -join ' / '
    Assert-Auto 'C1-green-reports-start-and-verdict' ($rC1.Code -eq 0 -and $seen -ceq 'Start;; / Report;green;') "code=$($rC1.Code), reports=$seen"

    $redOverrides = $greenOverrides.Clone()
    $redOverrides['test'] = { @{ ExitCode = 1; FailedTests = @('SampleTest.Fails') } }
    $global:RelAutoState.Reports.Clear()
    $rC2 = Invoke-ScriptInProc $nightlyPath @{ RepoRoot = $RepoRoot; LogDir = $nLog; RunnerOverrides = $redOverrides }
    $seen = $global:RelAutoState.Reports -join ' / '
    Assert-Auto 'C2-red-reports-failing-list' ($rC2.Code -eq 1 -and $seen -ceq 'Start;; / Report;red;SampleTest.Fails') "code=$($rC2.Code), reports=$seen"

    # ---- D. Resumable release chain ------------------------------------------------------------------
    $chainStateDir = Join-Path $tmp 'chain-state'
    $global:RelAutoState.TagCalls = 0
    $dryOverrides = @{
        version = { @{ Note = 'ok' } }
        'contract-lag' = { @{ Note = 'ok' } }
        'release-notes' = { @{ Note = 'ok' } }
        'release-facts' = { @{ Note = 'ok' } }
        'commit-work' = { @{ Note = 'ok' } }
        preflight = { @{ Note = 'ok' } }
        tag = { $global:RelAutoState.TagCalls++; @{ Note = 'tagged' } }
    }
    $rD1 = Invoke-ScriptInProc $chainPath @{ Version = '26.12.16.1200'; DryRun = $true; StateDir = $chainStateDir; RepoRoot = $RepoRoot; RunnerOverrides = $dryOverrides }
    Assert-Auto 'D1-dryrun-stops-before-tag' ($rD1.Code -eq 0 -and $global:RelAutoState.TagCalls -eq 0) "code=$($rD1.Code), tagCalls=$($global:RelAutoState.TagCalls)"

    $global:RelAutoState.TagCalls = 0
    $global:RelAutoState.FailWinget = $true
    $resumeOverrides = @{
        version = { @{ Note = 'ok' } }
        'contract-lag' = { @{ Note = 'ok' } }
        'release-notes' = { @{ Note = 'ok' } }
        'release-facts' = { @{ Note = 'ok' } }
        'commit-work' = { @{ Note = 'ok' } }
        preflight = { @{ Note = 'ok' } }
        tag = { $global:RelAutoState.TagCalls++; @{ Note = 'tagged' } }
        'wait-github' = { @{ Note = 'green' } }
        'download-verify' = { @{ ZipPath = 'x.zip'; ZipUrl = 'https://example/x.zip'; Sha256 = 'ABC'; Note = 'ok' } }
        'build-msix' = { @{ MsixPath = 'x.msix'; MsixVersion = '26.1216.1201.0'; Note = 'ok' } }
        'submit-winget' = {
            if ($global:RelAutoState.FailWinget) { throw 'simulated winget failure' }
            @{ PrNumber = '42'; PrUrl = 'https://github.com/microsoft/winget-pkgs/pull/42'; Note = 'PR#42' }
        }
        'store-submission' = { @{ Status = 'manual'; StoreMode = 'manual'; Note = 'manual' } }
        summary = { @{ Note = 'ok' } }
    }
    $rD2 = Invoke-ScriptInProc $chainPath @{ Version = '26.12.16.1201'; StateDir = $chainStateDir; RepoRoot = $RepoRoot; RunnerOverrides = $resumeOverrides }
    Assert-Auto 'D2-fails-at-winget' ($rD2.Code -eq 1 -and $global:RelAutoState.TagCalls -eq 1 -and (@($rD2.Lines | Where-Object { $_ -match '-Resume' }).Count -ge 1)) "code=$($rD2.Code), tagCalls=$($global:RelAutoState.TagCalls)"

    $global:RelAutoState.FailWinget = $false
    $rD3 = Invoke-ScriptInProc $chainPath @{ Resume = $true; Version = '26.12.16.1201'; StateDir = $chainStateDir; RepoRoot = $RepoRoot; RunnerOverrides = $resumeOverrides }
    Assert-Auto 'D3-resume-never-retags' ($rD3.Code -eq 0 -and $global:RelAutoState.TagCalls -eq 1) "code=$($rD3.Code), tagCalls=$($global:RelAutoState.TagCalls) (expected 1)"
    $savedChain = Read-Raw (Join-Path $chainStateDir 'release-chain-26.12.16.1201.json') | ConvertFrom-Json
    Assert-Auto 'D4-chain-completed-manual-store' ([bool]$savedChain.completed -and $savedChain.artifacts.storeMode -eq 'manual') 'chain state did not record completion/manual store'

    # D5: child stdout mixed with return hashtable must not lose artifacts or step status/note (CYRFLP-0245)
    $global:RelAutoState.SeenMsixInStore = ''
    $noisyOverrides = @{
        version            = { Write-Output 'noisy version stdout'; @{ Note = 'ok' } }
        'contract-lag'     = { Write-Output 'noisy lag stdout'; @{ Note = 'ok' } }
        'release-notes'    = { Write-Output 'noisy notes stdout'; @{ Note = 'ok' } }
        'release-facts'    = { Write-Output 'noisy facts stdout'; @{ Note = 'ok' } }
        'commit-work'      = { Write-Output 'noisy commit stdout'; @{ Note = 'ok' } }
        preflight          = { Write-Output 'noisy preflight stdout'; @{ Note = 'ok' } }
        tag                = { Write-Output 'noisy tag stdout'; @{ Note = 'tagged' } }
        'wait-github'      = { Write-Output 'noisy watch stdout'; @{ Note = 'green' } }
        'download-verify'  = { Write-Output 'downloading...'; @{ ZipPath = 'noisy.zip'; ZipUrl = 'https://example/noisy.zip'; Sha256 = 'DEF456'; Note = 'verified noisy' } }
        'build-msix'       = { Write-Output 'MakeAppx: packaging...'; Write-Output 'build-msix done'; @{ MsixPath = 'noisy.msix'; MsixVersion = '26.1216.1202.0'; Note = 'built noisy' } }
        'submit-winget'    = { Write-Output 'winget validate ok'; @{ PrNumber = '77'; PrUrl = 'https://github.com/microsoft/winget-pkgs/pull/77'; Note = 'PR#77' } }
        'store-submission' = { param($c) $global:RelAutoState.SeenMsixInStore = [string]$c.MsixPath; Write-Output 'store stdout'; @{ Status = 'manual'; StoreMode = 'manual'; Note = 'manual noisy' } }
        summary            = { Write-Output 'ledger table'; @{ Note = 'ok' } }
    }
    $rD5 = Invoke-ScriptInProc $chainPath @{ Version = '26.12.16.1202'; StateDir = $chainStateDir; RepoRoot = $RepoRoot; RunnerOverrides = $noisyOverrides }
    $savedNoisy = Read-Raw (Join-Path $chainStateDir 'release-chain-26.12.16.1202.json') | ConvertFrom-Json
    Assert-Auto 'D5-noisy-stdout-preserves-artifacts' (
        $rD5.Code -eq 0 -and
        $savedNoisy.artifacts.zipPath -eq 'noisy.zip' -and
        $savedNoisy.artifacts.msixPath -eq 'noisy.msix' -and
        $savedNoisy.artifacts.msixVersion -eq '26.1216.1202.0' -and
        $savedNoisy.artifacts.wingetPrNumber -eq '77' -and
        $savedNoisy.artifacts.storeMode -eq 'manual' -and
        $savedNoisy.steps.'build-msix'.note -eq 'built noisy' -and
        $savedNoisy.steps.'store-submission'.status -eq 'manual' -and
        $global:RelAutoState.SeenMsixInStore -eq 'noisy.msix'
    ) "code=$($rD5.Code), msixPath='$($savedNoisy.artifacts.msixPath)', storeSaw='$($global:RelAutoState.SeenMsixInStore)', storeStatus='$($savedNoisy.steps.'store-submission'.status)'"

    # D6: submit-winget open-PR check filters by SerZhyAle.CyrFlip, ignoring other packages (CYRFLP-0245)
    $wingetBox = Join-Path $tmp 'winget-box'
    New-FileDoDirectory -Path (Join-Path $wingetBox 'publishing\winget') -Permanent
    New-FileDoDirectory -Path (Join-Path $wingetBox 'scripts') -Permanent
    Write-FileDoText -Path (Join-Path $wingetBox 'publishing\winget\SerZhyAle.CyrFlip.yaml') -Content "PackageIdentifier: SerZhyAle.CyrFlip`nPackageVersion: __VERSION__`nReleaseNotesUrl: old`n"
    Write-FileDoText -Path (Join-Path $wingetBox 'scripts\release-ledger.ps1') -Content "exit 0`n"
    $global:RelAutoState.WingetPrJson = '[{"number":101,"title":"New version: SerZhyAle.FileDO version 26.12.16.1000"}]'
    $global:RelAutoState.GhListArgs = @()
    function global:gh {
        $global:LASTEXITCODE = 0
        if ($args.Count -ge 2 -and $args[0] -eq 'pr' -and $args[1] -eq 'list') {
            $global:RelAutoState.GhListArgs = @($args)
            return $global:RelAutoState.WingetPrJson
        }
        if ($args.Count -ge 2 -and $args[0] -eq 'auth' -and $args[1] -eq 'token') {
            return 'stub-token'
        }
        return 'ok'
    }
    function global:winget { $global:LASTEXITCODE = 0; Write-Output 'Manifest validation succeeded.' }
    function global:wingetcreate { $global:LASTEXITCODE = 0; Write-Output 'Pull request created: https://github.com/microsoft/winget-pkgs/pull/555' }
    try {
        $wingetRunOverrides = @{
            version            = { @{ Note = 'ok' } }
            'contract-lag'     = { @{ Note = 'ok' } }
            'release-notes'    = { @{ Note = 'ok' } }
            'release-facts'    = { @{ Note = 'ok' } }
            'commit-work'      = { @{ Note = 'ok' } }
            preflight          = { @{ Note = 'ok' } }
            tag                = { @{ Note = 'tagged' } }
            'wait-github'      = { @{ Note = 'green' } }
            'download-verify'  = { @{ ZipPath = 'w.zip'; ZipUrl = 'https://example/w.zip'; Sha256 = 'AAA111'; Note = 'ok' } }
            'build-msix'       = { @{ MsixPath = 'w.msix'; MsixVersion = '26.1216.1203.0'; Note = 'ok' } }
            'store-submission' = { @{ Status = 'manual'; StoreMode = 'manual'; Note = 'manual' } }
            summary            = { @{ Note = 'ok' } }
        }
        $rD6a = Invoke-ScriptInProc $chainPath @{ Version = '26.12.16.1203'; SkipWingetInstall = $true; StateDir = $chainStateDir; RepoRoot = $wingetBox; RunnerOverrides = $wingetRunOverrides }
        $bodyD6a = Read-Raw (Join-Path $wingetBox 'temp\release-chain\winget-26.12.16.1203-pr-body.md')
        $hasSearchArg = ($global:RelAutoState.GhListArgs -contains '--search') -and ($global:RelAutoState.GhListArgs -contains 'SerZhyAle.CyrFlip')
        Assert-Auto 'D6a-winget-ignores-other-pkg-pr' (
            $rD6a.Code -eq 0 -and $hasSearchArg -and
            $bodyD6a -match '- \[x\] Have you checked that there aren''t other open pull requests' -and
            $bodyD6a -notmatch '#101'
        ) "code=$($rD6a.Code), hasSearch=$hasSearchArg, body=$bodyD6a"

        $global:RelAutoState.WingetPrJson = '[{"number":101,"title":"New version: SerZhyAle.FileDO version 26.12.16.1000"},{"number":202,"title":"New version: SerZhyAle.CyrFlip version 26.12.15.0900"}]'
        $rD6b = Invoke-ScriptInProc $chainPath @{ Version = '26.12.16.1204'; SkipWingetInstall = $true; StateDir = $chainStateDir; RepoRoot = $wingetBox; RunnerOverrides = $wingetRunOverrides }
        $bodyD6b = Read-Raw (Join-Path $wingetBox 'temp\release-chain\winget-26.12.16.1204-pr-body.md')
        Assert-Auto 'D6b-winget-detects-cyrflip-pr' (
            $rD6b.Code -eq 0 -and
            $bodyD6b -match '- \[ \] Have you checked that there aren''t other open pull requests' -and
            $bodyD6b -match '#202' -and
            $bodyD6b -notmatch '#101'
        ) "code=$($rD6b.Code), body=$bodyD6b"
    }
    finally {
        foreach ($fn in @('gh', 'winget', 'wingetcreate')) {
            if (Test-Path "Function:\$fn") { Remove-Item -LiteralPath "Function:\$fn" }
        }
    }

    # ---- E. Single release-notes renderer & checker --------------------------------------------------
    $notesBox = Join-Path $tmp 'notes-box'
    New-FileDoDirectory -Path (Join-Path $notesBox 'publishing\release-notes') -Permanent
    New-FileDoDirectory -Path (Join-Path $notesBox 'publishing\msix\listing') -Permanent
    New-FileDoDirectory -Path (Join-Path $notesBox 'publishing\winget') -Permanent
    New-FileDoDirectory -Path (Join-Path $notesBox 'scripts\checks') -Permanent
    Copy-FileDoItem -Source (Join-Path $RepoRoot 'scripts\checks\CheckVerdict.psm1') -Destination (Join-Path $notesBox 'scripts\checks\CheckVerdict.psm1') -Replace -Permanent
    Copy-FileDoItem -Source (Join-Path $RepoRoot 'publishing\release-notes\26.12.7.1150.txt') -Destination (Join-Path $notesBox 'publishing\release-notes\26.12.7.1150.txt') -Replace -Permanent
    Copy-FileDoItem -Source (Join-Path $RepoRoot 'publishing\msix\store-listing-export.csv') -Destination (Join-Path $notesBox 'publishing\msix\store-listing-export.csv') -Replace -Permanent
    Copy-FileDoItem -Source (Join-Path $RepoRoot 'publishing\msix\listing\uk.txt') -Destination (Join-Path $notesBox 'publishing\msix\listing\uk.txt') -Replace -Permanent
    foreach ($locFile in @('SerZhyAle.CyrFlip.locale.en-US.yaml','SerZhyAle.CyrFlip.locale.ru-RU.yaml','SerZhyAle.CyrFlip.locale.uk-UA.yaml')) {
        Copy-FileDoItem -Source (Join-Path $RepoRoot "publishing\winget\$locFile") -Destination (Join-Path $notesBox "publishing\winget\$locFile") -Replace -Permanent
    }
    foreach ($rm in @('README.md','README_RU.md','README_UK.md')) {
        Copy-FileDoItem -Source (Join-Path $RepoRoot $rm) -Destination (Join-Path $notesBox $rm) -Replace -Permanent
    }

    $renderNotesPath = Join-Path $RepoRoot 'scripts\release\Render-ReleaseNotes.ps1'
    $rE1 = Invoke-ScriptInProc $renderNotesPath @{ Version = '26.12.7.1150'; Root = $notesBox; NoMirrors = $true }
    Assert-Auto 'E1-render-ok' ($rE1.Code -eq 0) "render exited $($rE1.Code): $($rE1.Lines -join ' | ')"
    $rE2 = Invoke-ScriptInProc $renderNotesPath @{ Version = '26.12.7.1150'; Root = $notesBox; Check = $true }
    Assert-Auto 'E2-check-ok' ($rE2.Code -eq 0) "check exited $($rE2.Code): $($rE2.Lines -join ' | ')"

    # Tamper winget YAML -> -Check must fail (exit 1)
    $wEn = Join-Path $notesBox 'publishing\winget\SerZhyAle.CyrFlip.locale.en-US.yaml'
    $wSaved = Read-Text $wEn
    Write-FileDoText -Path $wEn -Content $wSaved.Replace('Sent commands', 'Tampered commands')
    $rE3 = Invoke-ScriptInProc $renderNotesPath @{ Version = '26.12.7.1150'; Root = $notesBox; Check = $true }
    Assert-Auto 'E3-tamper-fails-check' ($rE3.Code -eq 1) "tampered winget check exited $($rE3.Code)"
    Write-FileDoText -Path $wEn -Content $wSaved

    # Store JSON export (all 13 locales)
    $storeJsonOut = Join-Path $tmp 'store-rn.json'
    $rE4 = Invoke-ScriptInProc $renderNotesPath @{ Version = '26.12.7.1150'; Root = $notesBox; EmitStoreJson = $storeJsonOut }
    $storeJsonParsed = if ((Test-FileDoPaths -Path @($storeJsonOut))[$storeJsonOut] -ne 'none') { Read-Raw $storeJsonOut | ConvertFrom-Json } else { $null }
    Assert-Auto 'E4-emit-store-json' ($rE4.Code -eq 0 -and $null -ne $storeJsonParsed -and $null -ne $storeJsonParsed.'en-us'.ReleaseNotes -and $null -ne $storeJsonParsed.'ur'.ReleaseNotes) "EmitStoreJson failed"

    # Over-1500 cap & forbidden term rejection
    $badNotes = Join-Path $tmp 'bad-notes.txt'
    $goodRaw = Read-Text (Join-Path $notesBox 'publishing\release-notes\26.12.7.1150.txt')
    Write-FileDoText -Path $badNotes -Content ($goodRaw -replace 'External control \(off by default\)', ('X' * 1600))
    $rE5 = Invoke-ScriptInProc $renderNotesPath @{ Version = '26.12.7.1150'; SourceFile = $badNotes; Root = $notesBox; Check = $true }
    Assert-Auto 'E5-cap-1500-rejected' ($rE5.Code -eq 1) "over-cap exited $($rE5.Code)"

    Write-FileDoText -Path $badNotes -Content ($goodRaw -replace 'External control \(off by default\)', 'Best app #1 Punto Switcher')
    $rE6 = Invoke-ScriptInProc $renderNotesPath @{ Version = '26.12.7.1150'; SourceFile = $badNotes; Root = $notesBox; Check = $true }
    Assert-Auto 'E6-forbidden-term-rejected' ($rE6.Code -eq 1) "forbidden term exited $($rE6.Code)"

    # ---- F. Store submission wrapper -----------------------------------------------------------------
    $fakePkg = Join-Path $tmp 'fake.msix'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipArchive = [System.IO.Compression.ZipFile]::Open($fakePkg, 'Create')
    try {
        $entry = $zipArchive.CreateEntry('AppxManifest.xml')
        $writer = [IO.StreamWriter]::new($entry.Open(), [Text.UTF8Encoding]::new($false))
        try {
            $writer.Write('<?xml version="1.0" encoding="utf-8"?><Package><Identity Name="SZA.CyrFlip" Publisher="CN=TEST" Version="26.1216.1200.0" /></Package>')
        }
        finally {
            $writer.Dispose()
        }
    }
    finally {
        $zipArchive.Dispose()
    }
    $fakeId = Join-Path $tmp 'id.json'
    Write-FileDoText -Path $fakeId -Content '{"StoreId":"ABCDEFGHIJKL","IdentityName":"SZA.CyrFlip","Publisher":"CN=TEST"}'
    $stubSub = Join-Path $tmp 'Stub-StoreSubmission.ps1'
    $stubSeen = Join-Path $tmp 'stub-sub-args.json'
    $stubHeader = @"
[CmdletBinding()]
param([string]`$StoreId, [Parameter(Mandatory)][string]`$ProductName, [Parameter(Mandatory)][string]`$Package,
      [string]`$PackageVersion, [string]`$IdentityFile, [string]`$ListingJson, [string]`$ListingDir,
      [hashtable]`$LocaleMap, [string[]]`$Fields, [switch]`$ReplaceExisting, [string[]]`$ForbiddenTerms,
      [string]`$ListingPath, [string]`$EvidencePath, [string[]]`$ChannelSubmissionIds, [string]`$CredentialExpiry,
      [switch]`$Commit, [switch]`$PreAuthorized, [string]`$PreAuthorizationRef, [switch]`$ResumeChannelDraft,
      [switch]`$Poll, [string]`$MsstoreCommand, [switch]`$Json)
`$seen = @{}; foreach (`$k in `$PSBoundParameters.Keys) { `$seen[`$k] = `$PSBoundParameters[`$k] }
`$seen | ConvertTo-Json -Compress | Set-Content -LiteralPath '$($stubSeen.Replace("'","''"))'
Write-Output 'CyrFlip: Store draft prepared (submission 99).'
exit 0
"@
    Write-FileDoText -Path $stubSub -Content $stubHeader
    $subEv = Join-Path $tmp 'sub-ev.jsonl'
    $rF1 = Invoke-ScriptInProc $storeWrap @{ Version = '26.12.16.1200'; Package = $fakePkg; IdentityFile = $fakeId; ListingJson = $storeJsonOut; EvidenceFile = $subEv; SubmissionScript = $stubSub }
    $seenSub = Read-Raw $stubSeen | ConvertFrom-Json
    Assert-Auto 'F1-draft-ok' ($rF1.Code -eq 0 -and $seenSub.PackageVersion -eq '26.1216.1200.0' -and -not $seenSub.Commit -and -not $seenSub.PreAuthorized) "code=$($rF1.Code)"

    $stubManual = Join-Path $tmp 'Stub-Manual.ps1'
    Write-FileDoText -Path $stubManual -Content "param([string]`$ProductName,[string]`$Package)`nWrite-Output 'CyrFlip: Store step is manual (unconfigured).'`nexit 2"
    $rF2 = Invoke-ScriptInProc $storeWrap @{ Version = '26.12.16.1200'; Package = $fakePkg; IdentityFile = $fakeId; EvidenceFile = $subEv; SubmissionScript = $stubManual }
    Assert-Auto 'F2-manual-exit-2' ($rF2.Code -eq 2 -and (@($rF2.Lines | Where-Object { $_ -match 'Store step is manual' }).Count -eq 1)) "code=$($rF2.Code)"

    $wrapText = $static[$storeWrap]
    $wrapCode = [regex]::Replace([regex]::Replace($wrapText, '(?s)<#.*?#>', ''), '(?m)^\s*#.*$', '')
    Assert-Auto 'F3-no-direct-msstore' ($wrapCode -notmatch '&\s*[''"]?msstore|msstore\.exe|\bPreAuthorized\b') 'Invoke-StoreSubmission.ps1 must not call msstore directly or pass -PreAuthorized'
    $evLines = @((Read-FileDoFiles -Path @($subEv) -As ContentLines)[$subEv] | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
    Assert-Auto 'F4-sanitized-evidence' ($evLines.Count -eq 2 -and $evLines[0].mode -eq 'prepared' -and $evLines[1].mode -eq 'manual') "evidence count=$($evLines.Count)"

    $findSub = & { . $storeWrap; ${function:Find-SharedSubmission} }
    $realSub = & $findSub
    if ($realSub -and ((Test-FileDoPaths -Path @($realSub))[$realSub] -eq 'file')) {
        function global:msstore {
            Write-Output 'Error: SellerId is not set. Run reconfigure.'
            $global:LASTEXITCODE = 1
        }
        try {
            $rF5 = Invoke-ScriptInProc $storeWrap @{ Version = '26.12.16.1200'; Package = $fakePkg; IdentityFile = $fakeId; SubmissionScript = $realSub }
            Assert-Auto 'F5-real-shared-unconfigured-manual' ($rF5.Code -eq 2 -and (@($rF5.Lines | Where-Object { $_ -match 'Store step is manual' }).Count -eq 1)) "code=$($rF5.Code): $($rF5.Lines -join ' | ')"
        }
        finally {
            if (Test-Path Function:\msstore) { Remove-Item -LiteralPath Function:\msstore }
        }
    }

    # ---- G. Contract-lag check -----------------------------------------------------------------------
    $lagCheck = Join-Path $RepoRoot 'scripts\release\Test-ContractLag.ps1'
    $stubLag = Join-Path $tmp 'stub-lag.ps1'
    Write-FileDoText -Path $stubLag -Content "param([string]`$CatalogRoot,[string]`$Product,[switch]`$Json)`n'{`"counts`":{`"behind`":0,`"partial`":1,`"current`":2},`"rows`":[{`"contract`":`"APP-COMMANDS`",`"product`":`"cyrflip`",`"state`":`"current`",`"lag`":`"`",`"synced`":`"0.8`",`"current`":`"0.8`"}]}'`nexit 0"
    $rG1 = Invoke-ScriptInProc $lagCheck @{ LagScript = $stubLag }
    Assert-Auto 'G1-clean-pass' ($rG1.Code -eq 0) "clean lag check exited $($rG1.Code)"

    Write-FileDoText -Path $stubLag -Content "param([string]`$CatalogRoot,[string]`$Product,[switch]`$Json)`n'{`"counts`":{`"behind`":1,`"partial`":0,`"current`":0},`"rows`":[{`"contract`":`"APP-COMMANDS`",`"product`":`"cyrflip`",`"state`":`"behind`",`"lag`":`"additive`",`"synced`":`"0.7`",`"current`":`"0.8`"}]}'`nexit 0"
    $rG2 = Invoke-ScriptInProc $lagCheck @{ LagScript = $stubLag }
    Assert-Auto 'G2-behind-fails' ($rG2.Code -eq 1) "behind lag check exited $($rG2.Code)"

    $rG3 = Invoke-ScriptInProc $lagCheck @{ Offline = $true; LagScript = $stubLag }
    Assert-Auto 'G3-offline-not-applicable' ($rG3.Code -eq 0 -and (@($rG3.Lines | Where-Object { $_ -match 'NOT APPLICABLE' }).Count -ge 1)) "offline exited $($rG3.Code)"
}
finally {
    $env:CLAUDE_PLUGIN_ROOT = $savedEnv.PluginRoot
    $env:CYRFLIP_STORE_CREDENTIAL_EXPIRY = $savedEnv.Expiry
    $env:PATH = $savedEnv.Path
    Remove-Variable -Name RelAutoState -Scope Global -ErrorAction SilentlyContinue
    Remove-FileDoItem -Path $tmp -Permanent -IgnoreErrors
}

$clock.Stop()
Import-Module (Join-Path $ScriptDir 'CheckVerdict.psm1') -Force
Set-CheckSubject 'release-automation'
foreach ($f in $script:AutoFindings) {
    Add-CheckFinding -Severity $f.Severity -Name $f.Name -Reason $f.Reason
}
Write-Host ('{0} cases in {1:N1} s' -f $script:Cases, $clock.Elapsed.TotalSeconds)
Complete-Check -RunCount $script:Cases
