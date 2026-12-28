#requires -Version 7.0
<#
.SYNOPSIS
    One-command resumable release chain for CyrFlip (CYRFLP-0243 item D).

.DESCRIPTION
    Orchestrates the full CyrFlip release flow in order:
      version -> contract-lag -> release-notes -> release-facts -> commit-work -> preflight ->
      tag -> wait-github -> download-verify -> build-msix -> submit-winget -> store-submission -> summary

    Every step before 'tag' is repeatable; on any failure after 'tag', re-running with -Resume skips
    already-completed steps (including 'tag', so no tag is ever created twice) and resumes from the
    failed step.

    Exit codes:
      0 = chain completed (or -DryRun stopped cleanly before tagging)
      1 = step failed (prints the failed step name and exact -Resume command)
#>
[CmdletBinding()]
param(
    [string] $Version,
    [switch] $Resume,
    [switch] $DryRun,
    [string] $CommitMessage,
    [switch] $SkipTests,
    [switch] $RequireFreshHelp,
    [switch] $SkipStoreChannel,
    [switch] $SkipContractLag,
    [switch] $Offline,
    [switch] $CommitStore,
    [switch] $SkipWingetInstall,
    [string] $StateDir,
    [string] $RepoRoot,
    [hashtable] $RunnerOverrides
)
$ErrorActionPreference = 'Stop'

if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$RepoRoot = [IO.Path]::GetFullPath($RepoRoot)
if (-not $StateDir) { $StateDir = Join-Path $RepoRoot 'dist' }
if (-not $RunnerOverrides) { $RunnerOverrides = @{} }

$fileDoPath = Join-Path $RepoRoot 'scripts\FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoPath -PathType Leaf) { . $fileDoPath }

# Equals Get-Content -Raw. The other text steps of this script stay native: the release-automation gate
# runs them and one more FileDO spawn each would push it past 5 s (filedo:FILEDO-1460).
function Read-ChainRaw([string]$Path) {
    if (Get-Command Read-FileDoFiles -ErrorAction SilentlyContinue) {
        return (Read-FileDoFiles -Path $Path -As Raw -Encoding ([Text.Encoding]::Default))[$Path]
    }
    return (Get-Content -LiteralPath $Path -Raw)
}

# 'file', 'dir' or 'none' per path, keyed as passed.
function Get-ChainPathKinds([string[]]$Path) {
    if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) { return (Test-FileDoPaths -Path $Path) }
    $map = @{}
    foreach ($p in $Path) {
        $map[$p] = if (Test-Path -LiteralPath $p -PathType Leaf) { 'file' } elseif (Test-Path -LiteralPath $p) { 'dir' } else { 'none' }
    }
    return $map
}

function New-ChainDirectory([string]$Path) {
    if (Get-Command New-FileDoDirectory -ErrorAction SilentlyContinue) { New-FileDoDirectory -Path $Path -Permanent }
    else { New-Item -ItemType Directory -Path $Path -Force | Out-Null }
}

function Write-ChainStep([string]$Name) {
    Write-Host "`n=== release-chain: $Name ===" -ForegroundColor Cyan
}

function Get-MsixVersion([string]$TagVersion) {
    $p = $TagVersion.Split('.')
    $yy = [int]$p[0]; $m = [int]$p[1]; $d = [int]$p[2]; $hhmm = [int]$p[3]
    return "$yy.$($m*100+$d).$hhmm.0"
}

function ConvertTo-ChainMap($Object) {
    $ht = [ordered]@{}
    if ($null -eq $Object) { return $ht }
    if ($Object -is [System.Collections.IDictionary]) {
        foreach ($k in $Object.Keys) {
            $v = $Object[$k]
            if ($v -is [System.Collections.IDictionary] -or $v -is [pscustomobject]) {
                $ht[[string]$k] = ConvertTo-ChainMap $v
            }
            else {
                $ht[[string]$k] = $v
            }
        }
        return $ht
    }
    foreach ($p in $Object.PSObject.Properties) {
        $v = $p.Value
        if ($v -is [pscustomobject] -or $v -is [System.Collections.IDictionary]) {
            $ht[$p.Name] = ConvertTo-ChainMap $v
        }
        else {
            $ht[$p.Name] = $v
        }
    }
    return $ht
}

function Save-ChainState([string]$Path, [hashtable]$State) {
    $dir = Split-Path -Parent $Path
    # Native: the release-automation gate runs this on every step (filedo:FILEDO-1460).
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $State['updatedAt'] = [DateTime]::UtcNow.ToString('o')
    $json = ConvertTo-Json -InputObject $State -Depth 8
    [IO.File]::WriteAllText($Path, $json, [Text.UTF8Encoding]::new($false))
}

function Resolve-ChainResult($Raw) {
    if ($null -eq $Raw) { return $null }
    if ($Raw -is [System.Collections.IDictionary]) { return $Raw }
    if ($Raw -is [System.Collections.IEnumerable] -and -not ($Raw -is [string])) {
        $dict = $null
        foreach ($item in $Raw) {
            if ($item -is [System.Collections.IDictionary]) {
                $dict = $item
            }
            elseif ($null -ne $item) {
                Write-Host $item
            }
        }
        return $dict
    }
    Write-Host $Raw
    return $null
}

function Invoke-ChainCommand {
    param(
        [Parameter(Mandatory)][string]$StepKey,
        [Parameter(Mandatory)][scriptblock]$DefaultAction,
        [hashtable]$Context = @{}
    )
    if ($RunnerOverrides.ContainsKey($StepKey)) {
        $ov = $RunnerOverrides[$StepKey]
        if ($ov -is [scriptblock]) {
            return (Resolve-ChainResult (& $ov $Context))
        }
        throw "RunnerOverrides['$StepKey'] must be a scriptblock."
    }
    return (Resolve-ChainResult (& $DefaultAction))
}

if ($Resume -and -not $Version) {
    if (Test-Path -LiteralPath $StateDir -PathType Container) {
        $listed = if (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) {
            @(Get-FileDoList -Path $StateDir -Name 'release-chain-*.json' -Type file)
        } else {
            @(Get-ChildItem -LiteralPath $StateDir -Filter 'release-chain-*.json' -File |
                ForEach-Object { [pscustomobject]@{ fullPath = $_.FullName; name = $_.Name; modifiedUtc = $_.LastWriteTimeUtc } })
        }
        # Newest first by the listing's sub-second UTC mtime.
        $candidates = @($listed | Sort-Object -Property modifiedUtc -Descending)
        foreach ($cand in $candidates) {
            try {
                $parsed = Read-ChainRaw $cand.fullPath | ConvertFrom-Json -ErrorAction Stop
                if (-not [bool]$parsed.completed) {
                    $Version = [string]$parsed.version
                    break
                }
            }
            catch { }
        }
    }
    if (-not $Version) {
        Write-Host 'No incomplete release-chain state file found to resume. Pass -Version <YY.M.D.HHmm>.' -ForegroundColor Red
        exit 1
    }
}

if (-not $Version) {
    $Version = (Get-Date).ToString('yy.M.d.HHmm')
}

$statePath = Join-Path $StateDir "release-chain-$Version.json"
$state = $null
if ($Resume -and (Test-Path -LiteralPath $statePath -PathType Leaf)) {
    $rawState = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json -ErrorAction Stop
    $state = ConvertTo-ChainMap $rawState
}
else {
    $state = [ordered]@{
        version    = $Version
        tag        = "v$Version"
        startedAt  = [DateTime]::UtcNow.ToString('o')
        updatedAt  = [DateTime]::UtcNow.ToString('o')
        completed  = $false
        failedStep = $null
        artifacts  = [ordered]@{}
        steps      = [ordered]@{}
    }
}
if (-not $state.Contains('artifacts') -or $null -eq $state['artifacts']) { $state['artifacts'] = [ordered]@{} }
if (-not $state.Contains('steps') -or $null -eq $state['steps']) { $state['steps'] = [ordered]@{} }

$StepOrder = @(
    'version',
    'contract-lag',
    'release-notes',
    'release-facts',
    'commit-work',
    'preflight',
    'tag',
    'wait-github',
    'download-verify',
    'build-msix',
    'submit-winget',
    'store-submission',
    'summary'
)
foreach ($sn in $StepOrder) {
    if (-not $state['steps'].Contains($sn)) {
        $state['steps'][$sn] = [ordered]@{ status = 'pending'; updatedAt = $null; note = '' }
    }
}

$Tag = "v$Version"
$tagDone = ($state['steps']['tag']['status'] -eq 'done')

function Invoke-Step {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][bool]$SkippableWhenDone,
        [Parameter(Mandatory)][scriptblock]$Body
    )
    $curStatus = [string]$state['steps'][$Name]['status']
    if ($Resume -and $SkippableWhenDone -and $curStatus -in @('done', 'skipped', 'manual')) {
        Write-Host "Skipping already-$curStatus step: $Name" -ForegroundColor DarkGray
        return
    }
    Write-ChainStep $Name
    $state['failedStep'] = $null
    try {
        $result = Resolve-ChainResult (& $Body)
        $stepStatus = 'done'
        $stepNote = ''
        if ($result -is [System.Collections.IDictionary]) {
            if ($result.Contains('Status') -and $result['Status']) { $stepStatus = [string]$result['Status'] }
            if ($result.Contains('Note') -and $result['Note']) { $stepNote = [string]$result['Note'] }
        }
        $state['steps'][$Name] = [ordered]@{
            status    = $stepStatus
            updatedAt = [DateTime]::UtcNow.ToString('o')
            note      = $stepNote
        }
        Save-ChainState -Path $statePath -State $state
    }
    catch {
        $err = $_.Exception.Message
        $state['failedStep'] = $Name
        $state['steps'][$Name] = [ordered]@{
            status    = 'failed'
            updatedAt = [DateTime]::UtcNow.ToString('o')
            note      = $err
        }
        Save-ChainState -Path $statePath -State $state
        Write-Host "`nrelease-chain FAILED at step '$Name': $err" -ForegroundColor Red
        if ($state['steps']['tag']['status'] -eq 'done') {
            Write-Host "Tag $Tag is already created. Resume from '$Name' without re-tagging:" -ForegroundColor Yellow
            Write-Host "  .\scripts\release\Invoke-ReleaseChain.ps1 -Version $Version -Resume" -ForegroundColor Yellow
        }
        else {
            Write-Host "No tag was created yet. Fix the issue and re-run or resume:" -ForegroundColor Yellow
            Write-Host "  .\scripts\release\Invoke-ReleaseChain.ps1 -Version $Version -Resume" -ForegroundColor Yellow
        }
        exit 1
    }
}

# 1. version
Invoke-Step -Name 'version' -SkippableWhenDone:$tagDone -Body {
    if ($Version -notmatch '^\d{2}\.(?:[1-9]|1[0-2])\.(?:[1-9]|[12]\d|3[01])\.\d{4}$') {
        throw "Version '$Version' is not the YY.M.D.HHmm shape."
    }
    [datetime]::ParseExact($Version, 'yy.M.d.HHmm', [Globalization.CultureInfo]::InvariantCulture) | Out-Null

    if (-not $tagDone) {
        return Invoke-ChainCommand -StepKey 'version' -Context @{ Version = $Version; Tag = $Tag; RepoRoot = $RepoRoot } -DefaultAction {
            $localTag = (git -C $RepoRoot tag --list $Tag)
            if ($localTag) { throw "Tag $Tag already exists locally; no tag may be created twice." }
            if (-not $Offline) {
                $remoteTag = (git -C $RepoRoot ls-remote --tags origin "refs/tags/$Tag" 2>$null)
                if ($LASTEXITCODE -eq 0 -and $remoteTag) { throw "Tag $Tag already exists on origin; no tag may be created twice." }
            }
            return @{ Note = "validated $Version" }
        }
    }
    return @{ Note = "validated $Version" }
}

# 2. contract-lag
Invoke-Step -Name 'contract-lag' -SkippableWhenDone:$tagDone -Body {
    if ($SkipContractLag -or $Offline) {
        $why = if ($Offline) { '-Offline' } else { '-SkipContractLag' }
        return @{ Status = 'skipped'; Note = $why }
    }
    return Invoke-ChainCommand -StepKey 'contract-lag' -Context @{ Version = $Version; RepoRoot = $RepoRoot } -DefaultAction {
        $script = Join-Path $RepoRoot 'scripts\release\Test-ContractLag.ps1'
        & pwsh -NoProfile -File $script | Out-Host
        if ($LASTEXITCODE -eq 1) { throw 'Contract lag check failed (behind/unparsed row).' }
        if ($LASTEXITCODE -ne 0) { throw "Contract lag check could not verify (exit $LASTEXITCODE)." }
        return @{ Note = '0 lagging rows' }
    }
}

# 3. release-notes
Invoke-Step -Name 'release-notes' -SkippableWhenDone:$tagDone -Body {
    return Invoke-ChainCommand -StepKey 'release-notes' -Context @{ Version = $Version; RepoRoot = $RepoRoot } -DefaultAction {
        $notesDir = Join-Path $RepoRoot 'publishing\release-notes'
        $targetNotes = Join-Path $notesDir "$Version.txt"
        $nextNotes = Join-Path $notesDir 'next.txt'
        $kinds = Get-ChainPathKinds $targetNotes, $nextNotes
        $hasTarget = $kinds[$targetNotes] -eq 'file'
        if (-not $hasTarget -and $kinds[$nextNotes] -eq 'file') {
            if (Get-Command Move-FileDoItem -ErrorAction SilentlyContinue) {
                Move-FileDoItem -Source $nextNotes -Destination $targetNotes -Replace -Permanent
            } else {
                Move-Item -LiteralPath $nextNotes -Destination $targetNotes
            }
            $hasTarget = (Get-ChainPathKinds $targetNotes)[$targetNotes] -eq 'file'
        }
        if (-not $hasTarget) {
            throw "Release notes file not found: publishing/release-notes/$Version.txt"
        }
        $renderScript = Join-Path $RepoRoot 'scripts\release\Render-ReleaseNotes.ps1'
        & pwsh -NoProfile -File $renderScript -Version $Version -Root $RepoRoot | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Render-ReleaseNotes.ps1 failed (exit $LASTEXITCODE)." }
        return @{ Note = "rendered from publishing/release-notes/$Version.txt" }
    }
}

# 4. release-facts
Invoke-Step -Name 'release-facts' -SkippableWhenDone:$tagDone -Body {
    return Invoke-ChainCommand -StepKey 'release-facts' -Context @{ Version = $Version; RepoRoot = $RepoRoot } -DefaultAction {
        $factsScript = Join-Path $RepoRoot 'scripts\site\Render-ReleaseFacts.ps1'
        & pwsh -NoProfile -File $factsScript -Version $Version -Root $RepoRoot | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Render-ReleaseFacts.ps1 failed (exit $LASTEXITCODE)." }
        return @{ Note = "rendered release facts for $Version" }
    }
}

# 5. commit-work
Invoke-Step -Name 'commit-work' -SkippableWhenDone:$tagDone -Body {
    return Invoke-ChainCommand -StepKey 'commit-work' -Context @{ Version = $Version; RepoRoot = $RepoRoot; CommitMessage = $CommitMessage } -DefaultAction {
        $dirty = @(git -C $RepoRoot status --porcelain)
        if ($dirty.Count -eq 0) {
            Write-Host 'Working tree clean - nothing to commit before preflight.'
            return @{ Status = 'skipped'; Note = 'clean tree' }
        }
        Write-Host "Committing $($dirty.Count) changed path(s) before release preflight:" -ForegroundColor Yellow
        foreach ($line in $dirty) { Write-Host "  $line" -ForegroundColor DarkGray }
        $msg = if ($CommitMessage) { $CommitMessage } else { "chore: prepare release $Tag" }
        if ($msg -notmatch '\[skip ci\]') { $msg = "$msg [skip ci]" }
        git -C $RepoRoot add -A | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git add failed (exit $LASTEXITCODE)." }
        git -C $RepoRoot commit -m $msg | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "git commit failed (exit $LASTEXITCODE)." }
        return @{ Note = "committed $($dirty.Count) path(s)" }
    }
}

# 6. preflight
Invoke-Step -Name 'preflight' -SkippableWhenDone:$tagDone -Body {
    return Invoke-ChainCommand -StepKey 'preflight' -Context @{
        Version = $Version; RepoRoot = $RepoRoot; SkipTests = [bool]$SkipTests;
        RequireFreshHelp = [bool]$RequireFreshHelp; SkipStoreChannel = [bool]$SkipStoreChannel;
        SkipContractLag = [bool]$SkipContractLag; Offline = [bool]$Offline
    } -DefaultAction {
        $releasePs1 = Join-Path $RepoRoot 'release.ps1'
        $pArgs = @('-NoProfile', '-File', $releasePs1, '-Version', $Version)
        if ($SkipTests) { $pArgs += '-SkipTests' }
        if ($RequireFreshHelp) { $pArgs += '-RequireFreshHelp' }
        if ($SkipStoreChannel) { $pArgs += '-SkipStoreChannel' }
        if ($SkipContractLag) { $pArgs += '-SkipContractLag' }
        if ($Offline) { $pArgs += '-Offline' }
        & pwsh @pArgs | Out-Host
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3) {
            throw "release.ps1 preflight failed (exit $LASTEXITCODE)."
        }
        return @{ Note = "preflight exit $LASTEXITCODE" }
    }
}

if ($DryRun) {
    Write-Host "`nDry run completed before tag $Tag. State saved to $statePath." -ForegroundColor Green
    exit 0
}

# 7. tag (one-way; never re-run once done)
Invoke-Step -Name 'tag' -SkippableWhenDone:$true -Body {
    return Invoke-ChainCommand -StepKey 'tag' -Context @{
        Version = $Version; Tag = $Tag; RepoRoot = $RepoRoot; SkipTests = [bool]$SkipTests;
        RequireFreshHelp = [bool]$RequireFreshHelp; SkipStoreChannel = [bool]$SkipStoreChannel;
        SkipContractLag = [bool]$SkipContractLag; Offline = [bool]$Offline
    } -DefaultAction {
        if (git -C $RepoRoot tag --list $Tag) {
            throw "Refusing to create tag ${Tag}: tag already exists locally."
        }
        $releasePs1 = Join-Path $RepoRoot 'release.ps1'
        $pArgs = @('-NoProfile', '-File', $releasePs1, '-Version', $Version, '-Push', '-VerifiedPreflight')
        if ($SkipTests) { $pArgs += '-SkipTests' }
        if ($RequireFreshHelp) { $pArgs += '-RequireFreshHelp' }
        if ($SkipStoreChannel) { $pArgs += '-SkipStoreChannel' }
        if ($SkipContractLag) { $pArgs += '-SkipContractLag' }
        if ($Offline) { $pArgs += '-Offline' }
        & pwsh @pArgs | Out-Host
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3) {
            throw "release.ps1 -Push failed (exit $LASTEXITCODE)."
        }
        return @{ Note = "tagged and pushed $Tag" }
    }
}

# 8. wait-github
Invoke-Step -Name 'wait-github' -SkippableWhenDone:$true -Body {
    return Invoke-ChainCommand -StepKey 'wait-github' -Context @{ Version = $Version; Tag = $Tag; RepoRoot = $RepoRoot; State = $state } -DefaultAction {
        $runId = $null
        for ($attempt = 1; $attempt -le 12; $attempt++) {
            $jsonRaw = & gh run list --repo SerZhyAle/CyrFlip --workflow Release --limit 10 --json databaseId,headBranch,status,conclusion 2>&1
            if ($LASTEXITCODE -eq 0 -and $jsonRaw) {
                $runs = @($jsonRaw | ConvertFrom-Json)
                $match = $runs | Where-Object { $_.headBranch -eq $Tag } | Select-Object -First 1
                if ($match) { $runId = [string]$match.databaseId; break }
            }
            if (Get-Command Start-FileDoDelay -ErrorAction SilentlyContinue) { Start-FileDoDelay -Milliseconds 5000 } else { Start-Sleep -Seconds 5 }
        }
        if (-not $runId) { throw "Could not find GitHub Actions Release run for tag $Tag." }
        & gh run watch $runId --repo SerZhyAle/CyrFlip --exit-status | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "GitHub Actions Release run $runId failed (exit $LASTEXITCODE)." }
        $ledger = Join-Path $RepoRoot 'scripts\release-ledger.ps1'
        & pwsh -NoProfile -File $ledger confirm -Key github -Version $Version -State live -Ref $Tag -Url "https://github.com/SerZhyAle/CyrFlip/releases/tag/$Tag" | Out-Null
        return @{ Note = "run $runId green" }
    }
}

# 9. download-verify
Invoke-Step -Name 'download-verify' -SkippableWhenDone:$true -Body {
    $res = Invoke-ChainCommand -StepKey 'download-verify' -Context @{ Version = $Version; Tag = $Tag; RepoRoot = $RepoRoot; StateDir = $StateDir; State = $state } -DefaultAction {
        $dlDir = Join-Path $StateDir "release-$Tag"
        New-ChainDirectory $dlDir
        $zipName = "CyrFlip-$Version-windows-x64.zip"
        $shaName = "$zipName.sha256"
        & gh release download $Tag --repo SerZhyAle/CyrFlip --pattern "$zipName*" --dir $dlDir --clobber | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "gh release download failed for $Tag (exit $LASTEXITCODE)." }
        $zipPath = Join-Path $dlDir $zipName
        $shaPath = Join-Path $dlDir $shaName
        $kinds = Get-ChainPathKinds $zipPath, $shaPath
        if ($kinds[$zipPath] -ne 'file') { throw "Downloaded ZIP missing: $zipPath" }
        if ($kinds[$shaPath] -ne 'file') { throw "Downloaded .sha256 sidecar missing: $shaPath" }
        $expectedSha = ((Read-ChainRaw $shaPath).Trim() -split '\s+')[0].ToUpperInvariant()
        $actualSha = if (Get-Command Get-FileDoSha256 -ErrorAction SilentlyContinue) {
            Get-FileDoSha256 -Path $zipPath -Upper
        } else {
            (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToUpperInvariant()
        }
        if ($actualSha -cne $expectedSha) {
            throw "SHA-256 mismatch for ${zipName}: expected $expectedSha, got $actualSha"
        }
        $zipUrl = "https://github.com/SerZhyAle/CyrFlip/releases/download/$Tag/$zipName"
        return @{ ZipPath = $zipPath; ZipUrl = $zipUrl; Sha256 = $actualSha; Note = "verified $actualSha" }
    }
    if ($res -is [System.Collections.IDictionary]) {
        if ($res['ZipPath']) { $state['artifacts']['zipPath'] = [string]$res['ZipPath'] }
        if ($res['ZipUrl']) { $state['artifacts']['zipUrl'] = [string]$res['ZipUrl'] }
        if ($res['Sha256']) { $state['artifacts']['sha256'] = [string]$res['Sha256'] }
    }
    return $res
}

# 10. build-msix
Invoke-Step -Name 'build-msix' -SkippableWhenDone:$true -Body {
    $zipPath = [string]$state['artifacts']['zipPath']
    $res = Invoke-ChainCommand -StepKey 'build-msix' -Context @{ Version = $Version; ZipPath = $zipPath; RepoRoot = $RepoRoot; State = $state } -DefaultAction {
        if (-not $zipPath -or (Get-ChainPathKinds $zipPath)[$zipPath] -ne 'file') {
            throw "Release ZIP path unavailable for MSIX build: '$zipPath'"
        }
        $buildMsix = Join-Path $RepoRoot 'publishing\msix\build-msix.ps1'
        & pwsh -NoProfile -File $buildMsix -ReleaseZip $zipPath -Version $Version | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "build-msix.ps1 failed (exit $LASTEXITCODE)." }
        $msixVer = Get-MsixVersion $Version
        $msixPath = Join-Path $RepoRoot "publishing\msix\dist\CyrFlip-$msixVer-x64.msix"
        if ((Get-ChainPathKinds $msixPath)[$msixPath] -ne 'file') {
            throw "Expected unsigned MSIX missing: $msixPath"
        }
        return @{ MsixPath = $msixPath; MsixVersion = $msixVer; Note = "built $msixVer" }
    }
    if ($res -is [System.Collections.IDictionary]) {
        if ($res['MsixPath']) { $state['artifacts']['msixPath'] = [string]$res['MsixPath'] }
        if ($res['MsixVersion']) { $state['artifacts']['msixVersion'] = [string]$res['MsixVersion'] }
    }
    return $res
}

# 11. submit-winget
Invoke-Step -Name 'submit-winget' -SkippableWhenDone:$true -Body {
    $zipUrl = [string]$state['artifacts']['zipUrl']
    $sha256 = [string]$state['artifacts']['sha256']
    $res = Invoke-ChainCommand -StepKey 'submit-winget' -Context @{
        Version = $Version; Tag = $Tag; ZipUrl = $zipUrl; Sha256 = $sha256;
        SkipWingetInstall = [bool]$SkipWingetInstall; RepoRoot = $RepoRoot; State = $state
    } -DefaultAction {
        if (-not $zipUrl -or -not $sha256) { throw 'Missing zipUrl or sha256 artifact from download-verify.' }
        $openPrsJson = & gh pr list --repo microsoft/winget-pkgs --author SerZhyAle --state open --search "SerZhyAle.CyrFlip" --json number,title 2>&1
        $openPrNote = 'No other open winget-pkgs pull requests for SerZhyAle.CyrFlip'
        $noOpenPrCheck = ' '
        if ($LASTEXITCODE -eq 0 -and $openPrsJson) {
            $openPrs = @(($openPrsJson -join "`n") | ConvertFrom-Json | Where-Object { [string]$_.title -like '*SerZhyAle.CyrFlip*' })
            if ($openPrs.Count -eq 0) {
                $noOpenPrCheck = 'x'
            }
            else {
                $openPrNote = "Existing open PR(s) for SerZhyAle.CyrFlip: " + (($openPrs | ForEach-Object { "#$($_.number)" }) -join ', ')
            }
        }

        $stageDir = Join-Path $RepoRoot "temp\release-chain\winget-$Version"
        if (Get-Command Remove-FileDoItem -ErrorAction SilentlyContinue) {
            Remove-FileDoItem -Path $stageDir -Permanent
        } elseif (Test-Path -LiteralPath $stageDir) {
            Remove-Item -LiteralPath $stageDir -Recurse -Force
        }
        New-ChainDirectory $stageDir
        $wingetDir = Join-Path $RepoRoot 'publishing\winget'
        $yamlFiles = if (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) {
            @(Get-FileDoList -Path $wingetDir -Name '*.yaml' -Type file)
        } else {
            @(Get-ChildItem -LiteralPath $wingetDir -Filter '*.yaml' -File |
                ForEach-Object { [pscustomobject]@{ fullPath = $_.FullName; name = $_.Name; modifiedUtc = $_.LastWriteTimeUtc } })
        }
        foreach ($yaml in $yamlFiles) {
            $content = [IO.File]::ReadAllText($yaml.fullPath)
            $content = $content.Replace('__VERSION__', $Version).Replace('__URL__', $zipUrl).Replace('__SHA256__', $sha256)
            $content = [regex]::Replace($content, '(?m)^ReleaseNotesUrl:\s*.*$', "ReleaseNotesUrl: https://github.com/SerZhyAle/CyrFlip/releases/tag/$Tag")
            [IO.File]::WriteAllText((Join-Path $stageDir $yaml.name), $content, [Text.UTF8Encoding]::new($false))
        }

        & winget validate --manifest $stageDir | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "winget validate failed (exit $LASTEXITCODE)." }

        $installedLocally = $false
        if (-not $SkipWingetInstall) {
            & winget install --manifest $stageDir | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "winget install --manifest failed (exit $LASTEXITCODE)." }
            $installedLocally = $true
        }

        $ghToken = (& gh auth token).Trim()
        if (-not $ghToken) { throw 'gh auth token returned empty token.' }
        $prTitle = "New version: SerZhyAle.CyrFlip version $Version"
        $submitOut = @(& wingetcreate submit --prtitle $prTitle --no-open --token $ghToken $stageDir 2>&1 | ForEach-Object { "$_" })
        if ($LASTEXITCODE -ne 0) { throw "wingetcreate submit failed (exit $LASTEXITCODE): $($submitOut -join ' | ')" }

        $prNumber = $null
        $prUrl = $null
        foreach ($line in $submitOut) {
            if ($line -match 'https://github\.com/microsoft/winget-pkgs/pull/(\d+)') {
                $prNumber = $Matches[1]
                $prUrl = $Matches[0]
                break
            }
        }
        if (-not $prNumber) {
            $foundJson = & gh pr list --repo microsoft/winget-pkgs --author SerZhyAle --state open --search "SerZhyAle.CyrFlip" --limit 5 --json number,title,url 2>$null
            if ($LASTEXITCODE -eq 0 -and $foundJson) {
                $matchPr = @(($foundJson -join "`n") | ConvertFrom-Json) | Where-Object { [string]$_.title -like '*SerZhyAle.CyrFlip*' -and [string]$_.title -like "*$Version*" } | Select-Object -First 1
                if ($matchPr) { $prNumber = [string]$matchPr.number; $prUrl = [string]$matchPr.url }
            }
        }
        if (-not $prNumber) { throw 'Could not determine winget-pkgs PR number after submit.' }

        $bodyFile = Join-Path $RepoRoot "temp\release-chain\winget-$Version-pr-body.md"
        $installCheck = if ($installedLocally) { 'x' } else { ' ' }
        $bodyLines = @(
            "Update ``SerZhyAle.CyrFlip`` to version ``$Version`` from ``$Tag`` (manifest schema 1.12.0, x64 portable ``cyrflip.com`` + ``CyrFlip.exe``)."
            ''
            "- [x] Have you signed the Contributor License Agreement (CLA)?"
            "- [$noOpenPrCheck] Have you checked that there aren't other open pull requests for the same manifest update? ($openPrNote)"
            "- [x] Have you validated your manifest locally with ``winget validate --manifest``?"
            "- [$installCheck] Have you tested your manifest locally with ``winget install --manifest``?"
            "- [x] Does your manifest conform to the 1.12.0 schema?"
            ''
            'Linked to an issue: not applicable.'
        )
        [IO.File]::WriteAllText($bodyFile, ($bodyLines -join "`n"), [Text.UTF8Encoding]::new($false))
        & gh pr edit $prNumber --repo microsoft/winget-pkgs --body-file $bodyFile | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "gh pr edit #$prNumber failed (exit $LASTEXITCODE)." }
        & gh pr view $prNumber --repo microsoft/winget-pkgs --json body | Out-Null

        $ledger = Join-Path $RepoRoot 'scripts\release-ledger.ps1'
        & pwsh -NoProfile -File $ledger publish -Key winget -Version $Version -State submitted -Ref "PR#$prNumber" -Url $prUrl | Out-Null
        return @{ PrNumber = $prNumber; PrUrl = $prUrl; Note = "PR#$prNumber submitted" }
    }
    if ($res -is [System.Collections.IDictionary]) {
        if ($res['PrNumber']) { $state['artifacts']['wingetPrNumber'] = [string]$res['PrNumber'] }
        if ($res['PrUrl']) { $state['artifacts']['wingetPrUrl'] = [string]$res['PrUrl'] }
    }
    return $res
}

# 12. store-submission
Invoke-Step -Name 'store-submission' -SkippableWhenDone:$true -Body {
    $msixPath = [string]$state['artifacts']['msixPath']
    $res = Invoke-ChainCommand -StepKey 'store-submission' -Context @{
        Version = $Version; MsixPath = $msixPath; CommitStore = [bool]$CommitStore; RepoRoot = $RepoRoot; State = $state
    } -DefaultAction {
        $storeJson = Join-Path $RepoRoot "temp\release-chain\store-notes-$Version.json"
        $renderNotes = Join-Path $RepoRoot 'scripts\release\Render-ReleaseNotes.ps1'
        & pwsh -NoProfile -File $renderNotes -Version $Version -Root $RepoRoot -EmitStoreJson $storeJson | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Render-ReleaseNotes -EmitStoreJson failed (exit $LASTEXITCODE)." }

        $storeSub = Join-Path $RepoRoot 'publishing\msix\Invoke-StoreSubmission.ps1'
        $evFile = Join-Path $RepoRoot 'dist\store-submission-evidence.jsonl'
        $sArgs = @('-NoProfile', '-File', $storeSub, '-Version', $Version, '-Package', $msixPath, '-ListingJson', $storeJson, '-ReplaceExisting', '-EvidenceFile', $evFile)
        if ($CommitStore) { $sArgs += '-Commit' }
        & pwsh @sArgs | Out-Host
        $sExit = $LASTEXITCODE
        if ($sExit -eq 0) {
            if ($CommitStore) {
                $ledger = Join-Path $RepoRoot 'scripts\release-ledger.ps1'
                & pwsh -NoProfile -File $ledger publish -Key msstore -Version $Version -State submitted -Note 'Store submission committed via msstore' | Out-Null
                return @{ StoreMode = 'committed'; Note = 'committed to certification' }
            }
            return @{ StoreMode = 'draft'; Note = 'uncommitted draft prepared in Partner Center' }
        }
        elseif ($sExit -eq 2) {
            Write-Host ''
            Write-Host 'Store channel unavailable - complete the Microsoft Store step manually in Partner Center:' -ForegroundColor Yellow
            Write-Host "  1. Open https://partner.microsoft.com/dashboard/products/9NB4W41NGQJ4 -> Create new submission"
            Write-Host "  2. Upload unsigned MSIX: $msixPath"
            Write-Host "  3. Import 13-language listing CSV: publishing\msix\store-listing-import-13-languages.csv"
            Write-Host "  4. Submit and record: pwsh scripts\release-ledger.ps1 publish -Key msstore -Version $Version -State submitted"
            return @{ Status = 'manual'; StoreMode = 'manual'; Note = 'channel unavailable; manual Partner Center instructions printed' }
        }
        else {
            throw "Invoke-StoreSubmission.ps1 refused/failed (exit $sExit)."
        }
    }
    if ($res -is [System.Collections.IDictionary] -and $res['StoreMode']) {
        $state['artifacts']['storeMode'] = [string]$res['StoreMode']
    }
    return $res
}

# 13. summary
Invoke-Step -Name 'summary' -SkippableWhenDone:$false -Body {
    $res = Invoke-ChainCommand -StepKey 'summary' -Context @{ Version = $Version; Tag = $Tag; RepoRoot = $RepoRoot; State = $state } -DefaultAction {
        $ledger = Join-Path $RepoRoot 'scripts\release-ledger.ps1'
        if ((Get-ChainPathKinds $ledger)[$ledger] -eq 'file') {
            & pwsh -NoProfile -File $ledger show | Out-Host
        }
        return @{ Note = 'summary printed' }
    }
    Write-Host ''
    Write-Host "=== Release chain summary for $Tag ===" -ForegroundColor Green
    Write-Host "  State file : $statePath"
    if ($state['artifacts']['wingetPrUrl']) { Write-Host "  winget PR  : $($state['artifacts']['wingetPrUrl'])" }
    if ($state['artifacts']['msixPath']) { Write-Host "  MSIX       : $($state['artifacts']['msixPath'])" }
    $storeMode = [string]$state['artifacts']['storeMode']
    Write-Host "  Store mode : $storeMode"
    Write-Host ''
    Write-Host 'Remaining human steps:' -ForegroundColor Cyan
    if ($storeMode -eq 'draft') {
        $msixVer = Get-MsixVersion $Version
        Write-Host "  - Review uncommitted Store draft at https://partner.microsoft.com/dashboard/products/9NB4W41NGQJ4"
        Write-Host "    Commit via: .\publishing\msix\Invoke-StoreSubmission.ps1 -Version $Version -ResumeChannelDraft -Commit"
        Write-Host "    (type '9NB4W41NGQJ4 $msixVer' when prompted), or Submit in Partner Center."
    }
    elseif ($storeMode -eq 'manual') {
        Write-Host "  - Complete Partner Center upload/submission manually and record via scripts\release-ledger.ps1."
    }
    Write-Host '  - If vscode-extension/ changed since the previous tag, bump version & run: npm ci; npm run compile; npx @vscode/vsce publish'
    Write-Host '  - Smoke-test winget/Store installs once live and run: pwsh scripts\release-ledger.ps1 probe'
    return $res
}

$state['completed'] = $true
Save-ChainState -Path $statePath -State $state
Write-Host "`nrelease-chain ${Tag}: COMPLETE" -ForegroundColor Green
exit 0
