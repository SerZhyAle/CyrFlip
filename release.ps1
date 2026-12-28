<#
    CyrFlip РЕЛИЗ orchestrator.

    A РЕЛИЗ (release) is the paid, outward-facing path (vs a local "сборка" = build.ps1):
      site/ update -> GitHub build (release.yml) -> winget -> Microsoft Store -> VS Code Marketplace.

    This script drives the automatable core safely and prints the manual checklist for the rest.
    For the full one-command release chain (render -> commit -> preflight -> tag -> GitHub ->
    MSIX -> winget -> Store draft -> ledger), run .\scripts\release\Invoke-ReleaseChain.ps1.

      .\release.ps1                 # PREFLIGHT only: on-main check, local build+test, compute version,
                                    #   print the full checklist. Makes NO git changes, spends NO GitHub
                                    #   minutes. Run this first, every time.

    The preflight also reads the live Microsoft Store state, read-only, before the tag (S0100): a pending
    submission, a version that is not newer or a price that is not Free stops the release with the reason; an
    unconfigured or unavailable channel prints that the Store step is manual and changes nothing (-SkipStoreChannel
    leaves the check out). Store draft upload and confirmation use .\publishing\msix\Invoke-StoreSubmission.ps1;
    see publishing\msix\README.md.

    The site states the release (S0024 F16): the preflight checks that HEAD's landings carry the version
    being released (scripts\site\Render-ReleaseFacts.ps1 -Check). When they do not, it renders them into the
    working tree - files only, no git change - and fails; commit them and re-run with the same -Version.

    A dirty working tree is NOT a blocker: this is a single-developer project, and stopping a
    preflight over uncommitted files was pure friction. The preflight says how many files are
    uncommitted and carries on. Pass -RequireClean to get the old refuse-if-dirty behaviour.

      .\release.ps1 -Push           # After a green preflight: create the "release: vX" anchor + tag and
                                    #   push them. The tag triggers release.yml (the PAID GitHub build that
                                    #   produces the ZIP + GitHub Release). Then follow the checklist.

      .\release.ps1 -Version 26.6.27.1600 -Push   # pin an explicit version instead of "now"

    Why a dedicated "release:" anchor: the tag must point at a commit WITHOUT [skip ci]
    (local сборки carry [skip ci]). ci.yml runs only on a manual dispatch (S0081), so the branch push
    bills nothing and only release.yml runs, on the tag.
#>
[CmdletBinding()]
param(
    [string] $Version,
    [switch] $Push,
    # Refuse to release from a dirty tree. Off by default (see the header); the switch is here for
    # the day this repo has more than one pair of hands.
    [switch] $RequireClean,
    # Kept so older invocations and the checklists that mention it still run: dirty is the default
    # now, so this is a no-op.
    [switch] $AllowDirty,
    # Skip remote origin reachable check without failing with NOT VERIFIED (exit 2). Also leaves the Store
    # channel preflight out (it reads the live Store over the network): the Store step is then manual.
    [switch] $Offline,
    # Leave the read-only Store channel preflight out of this run (S0100): the Store step is manual. For the day a
    # submission the owner made in Partner Center is pending on purpose and would stop the tag (rule 23(a)).
    [switch] $SkipStoreChannel,
    # No-op since 2026-10-24: the 13-language UI sweeps no longer run in any release path (they passed once and that
    # is enough), so there is nothing left to skip. Kept so an older invocation still parses.
    [switch] $SkipSweeps,
    # Standing waiver for capture-stale (owner decision of 2026-11-19 / CYRFLP-0243 item A): stale help
    # captures are accepted by default without running the 27-minute generator, and recorded in
    # dist\help-stale-accepted.jsonl when stale. Pass -RequireFreshHelp to enforce fresh captures.
    [switch] $AcceptStaleHelp,
    [switch] $RequireFreshHelp,
    # Skip the fast contract-lag check (CYRFLP-0243 item G).
    [switch] $SkipContractLag,
    # Used with -Push by Invoke-ReleaseChain.ps1 after an immediate prior preflight wrote
    # dist\preflight-verdict-v<Version>.json for the exact same HEAD and flags.
    [switch] $VerifiedPreflight,
    # The owner's explicit, per-run waiver of the test run (owner order of 2026-11-27: release without testing and
    # without UI/UX runs). Only the app project is built, `dotnet test` runs neither here nor in release.yml (the
    # "release:" anchor commit carries [skip tests], which the workflow reads), every static gate still runs, and
    # each use is recorded in dist\tests-waived.jsonl and printed with the verdict.
    [switch] $SkipTests
)
$ErrorActionPreference = 'Stop'
$RepoRoot = $PSScriptRoot
Set-Location $RepoRoot
. (Join-Path $RepoRoot 'scripts\FileDoCli.ps1')

$preflightFails = [System.Collections.Generic.List[string]]::new()
$preflightUnverified = [System.Collections.Generic.List[string]]::new()
$preflightAdvisories = [System.Collections.Generic.List[string]]::new()
$preflightNotApplicable = [System.Collections.Generic.List[string]]::new()

function Write-PreflightVerdictFile {
    param(
        [Parameter(Mandatory)][string]$Verdict,
        [Parameter(Mandatory)][string]$ReleaseVersion,
        [Parameter(Mandatory)][string]$HeadCommit
    )
    if ($VerifiedPreflight) { return }
    try {
        $evidenceDir = Join-Path $RepoRoot 'dist'
        New-FileDoDirectory -Path $evidenceDir -Permanent
        $verdictObj = [ordered]@{
            version          = $ReleaseVersion
            head             = $HeadCommit
            verdict          = $Verdict
            utc              = [DateTime]::UtcNow.ToString('o')
            skipTests        = [bool]$SkipTests
            requireFreshHelp = [bool]$RequireFreshHelp
        }
        $verdictFile = Join-Path $evidenceDir "preflight-verdict-v$ReleaseVersion.json"
        Write-FileDoText -Path $verdictFile -Content ($verdictObj | ConvertTo-Json -Compress)
    }
    catch {
        Write-Host "Preflight verdict file could not be written: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

function Complete-ReleaseVerdict {
    param([Parameter(Mandatory)][string]$Subject)
    if ($preflightNotApplicable.Count -gt 0) {
        foreach ($na in $preflightNotApplicable) { Write-Host $na -ForegroundColor Cyan }
    }
    $naSuffix = if ($preflightNotApplicable.Count -gt 0) { "not-applicable=$($preflightNotApplicable.Count)" } else { '' }
    $currentHead = try { (git rev-parse HEAD 2>$null).Trim() } catch { '' }
    if ($preflightFails.Count -gt 0) {
        if ($Version) { Write-PreflightVerdictFile -Verdict 'FAIL' -ReleaseVersion $Version -HeadCommit $currentHead }
        Write-Host "`nPREFLIGHT FAILURES:" -ForegroundColor Red
        foreach ($f in $preflightFails) { Write-Host "  - $f" -ForegroundColor Red }
        $detail = if ($naSuffix) { "$($preflightFails.Count), $naSuffix" } else { "$($preflightFails.Count)" }
        Write-Host "${Subject}: FAIL ($detail)" -ForegroundColor Red
        exit 1
    }
    elseif ($preflightUnverified.Count -gt 0) {
        if ($Version) { Write-PreflightVerdictFile -Verdict 'COULD NOT VERIFY' -ReleaseVersion $Version -HeadCommit $currentHead }
        Write-Host "`nPREFLIGHT COULD NOT VERIFY:" -ForegroundColor Yellow
        foreach ($u in $preflightUnverified) { Write-Host "  - $u" -ForegroundColor Yellow }
        $detail = if ($naSuffix) { "$($preflightUnverified.Count), $naSuffix" } else { "$($preflightUnverified.Count)" }
        Write-Host "${Subject}: COULD NOT VERIFY ($detail)" -ForegroundColor Yellow
        exit 2
    }
    elseif ($preflightAdvisories.Count -gt 0) {
        if ($Version) { Write-PreflightVerdictFile -Verdict 'PASS WITH ADVISORIES' -ReleaseVersion $Version -HeadCommit $currentHead }
        Write-Host "`nPREFLIGHT ADVISORIES:" -ForegroundColor DarkYellow
        foreach ($a in $preflightAdvisories) { Write-Host "  - $a" -ForegroundColor DarkYellow }
        $detail = if ($naSuffix) { "$($preflightAdvisories.Count), $naSuffix" } else { "$($preflightAdvisories.Count)" }
        Write-Host "${Subject}: PASS WITH ADVISORIES ($detail)" -ForegroundColor Yellow
        exit 3
    }
    else {
        if ($Version) { Write-PreflightVerdictFile -Verdict 'PASS' -ReleaseVersion $Version -HeadCommit $currentHead }
        $tail = if ($naSuffix) { " ($naSuffix)" } else { '' }
        Write-Host "${Subject}: PASS$tail" -ForegroundColor Green
        exit 0
    }
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $preflightUnverified.Add('dotnet SDK not found on PATH.')
    Complete-ReleaseVerdict -Subject (if ($Push) { 'release' } else { 'release-preflight' })
}

function Step($t) { Write-Host "`n=== $t ===" -ForegroundColor Cyan }

# RELEASE-LEDGER 0.1 (RELEASE_AND_DISTRIBUTION section 10): each channel step is recorded in
# dev\releases\history.jsonl through scripts\release-ledger.ps1, at the moment it happens. The ledger never
# fails a release: a non-zero exit or a throw is one yellow line, and the exit code the caller read
# before is left as it was. The written events stay in the working tree until the next -Commit/сборка
# carries them (this script creates its anchor from HEAD's tree, so a ledger write never rides into it).
function Write-Ledger([string[]]$LedgerArgs) {
    $savedExit = if (Test-Path variable:global:LASTEXITCODE) { $global:LASTEXITCODE } else { 0 }
    try {
        $ledgerOut = @(& pwsh -NoProfile -File (Join-Path $RepoRoot 'scripts\release-ledger.ps1') @LedgerArgs 2>&1)
        if ($LASTEXITCODE -eq 0) { Write-Host "  ledger  : $($ledgerOut | Select-Object -Last 1)" }
        else { Write-Host "  ledger  : not recorded (exit $LASTEXITCODE): $($ledgerOut | Select-Object -Last 1)" -ForegroundColor Yellow }
    } catch {
        Write-Host "  ledger  : not recorded ($($_.Exception.Message))" -ForegroundColor Yellow
    } finally {
        $global:LASTEXITCODE = $savedExit
    }
}

# --- Preflight: branch + clean tree ----------------------------------------
Step 'Preflight'
$branch = (git rev-parse --abbrev-ref HEAD).Trim()
if ($branch -ne 'main') { $preflightFails.Add("Release must run from 'main' (you are on '$branch').") }

$dirty = @(git status --porcelain)
if ($dirty.Count -gt 0) {
    if ($RequireClean) {
        Write-Host ($dirty -join "`n")
        $preflightFails.Add("Working tree is not clean ($($dirty.Count) path(s)) and -RequireClean was passed. Commit first: build.ps1 -Commit -Message '<text>'.")
    }
    else {
        # Not a blocker, but the release ships what is COMMITTED: the tag points at the anchor commit,
        # and release.yml builds from that. Anything uncommitted is simply not in the release.
        Write-Host "Working tree has $($dirty.Count) uncommitted path(s) - they will NOT be in the release." -ForegroundColor Yellow
        Write-Host "  Commit them first if they should ship: build.ps1 -Commit -Message '<text>'" -ForegroundColor DarkGray
    }
}

# This script runs from disk, but every gate and project below runs from a detached copy of HEAD. One that
# exists only on disk can never pass, so stop here - before the tray app is closed and the copy is made -
# and name it, instead of dying half-way on "The term '..' is not recognized".
$selfText = (Read-FileDoFiles -Path $PSCommandPath -As Raw -Encoding ([Text.Encoding]::Default))[$PSCommandPath]
$neededInHead = @([regex]::Matches($selfText,'Join-Path \$preflightRoot ''([^'']+\.ps1)''') |
    ForEach-Object { $_.Groups[1].Value }) + 'src\CyrFlip.Modern\CyrFlip.Modern.csproj', 'src\CyrFlip.Cli\CyrFlip.Cli.csproj' |
    ForEach-Object { $_.Replace('\', '/') } | Sort-Object -Unique
$presentInHead = @(git ls-tree -r --name-only HEAD -- $neededInHead)
if ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("Could not read HEAD (git ls-tree exit $LASTEXITCODE).") }
else {
    $missingInHead = @($neededInHead | Where-Object { $presentInHead -notcontains $_ })
    if ($missingInHead.Count -gt 0) {
        $preflightFails.Add("HEAD lacks $($missingInHead.Count) file(s) this preflight runs: $($missingInHead -join ', '). The release is built from HEAD, so commit first: build.ps1 -Commit -Message '<text>'.")
    }
}

# --- Version ----------------------------------------------------------------
if (-not $Version) { $Version = (Get-Date).ToString('yy.M.d.HHmm') }
# Guard: a mistyped -Version must fail BEFORE tagging/pushing. The tag shape is
# YY.M.D.HHmm (dotted, M/D not zero-padded); reject anything else and reject a
# value that is not a real date (e.g. 26.13.40.9999). A zero-padded month/day (26.09.05.1200)
# is refused too: the SDK normalizes it, so the exe's FileVersion would never read back as the tag.
$versionValid = $true
if ($Version -notmatch '^\d{2}\.(?:[1-9]|1[0-2])\.(?:[1-9]|[12]\d|3[01])\.\d{4}$') {
    $preflightFails.Add("Version '$Version' is not the YY.M.D.HHmm shape (e.g. 26.7.22.1712).")
    $versionValid = $false
}
else {
    try { [datetime]::ParseExact($Version, 'yy.M.d.HHmm', [Globalization.CultureInfo]::InvariantCulture) | Out-Null }
    catch {
        $preflightFails.Add("Version '$Version' does not parse as a real YY.M.D.HHmm date/time.")
        $versionValid = $false
    }
}
$Tag = "v$Version"
if ($versionValid -and (git tag --list $Tag)) { $preflightFails.Add("Tag $Tag already exists locally. Pick another -Version.") }

# The local tag list is not the whole story: a tag that exists only on the remote would fail at
# push time, after the anchor commit and the local tag were already made. Ask origin first - and
# while we are asking, make sure main is not behind, for the same reason.
if ($Offline) {
    Write-Host 'Remote origin check skipped (-Offline).' -ForegroundColor Yellow
    $preflightNotApplicable.Add('remote-origin: NOT APPLICABLE (-Offline)')
}
else {
    $remoteReachable = $true
    try {
        git fetch --quiet --tags origin 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { $remoteReachable = $false }
    }
    catch { $remoteReachable = $false }

    if ($remoteReachable) {
        if ($versionValid -and (git ls-remote --tags origin "refs/tags/$Tag")) { $preflightFails.Add("Tag $Tag already exists on origin. Pick another -Version.") }
        $behind = (git rev-list --count "HEAD..origin/$branch" 2>$null)
        if ($LASTEXITCODE -eq 0 -and [int]$behind -gt 0) {
            $preflightFails.Add("Local $branch is $behind commit(s) behind origin/$branch. Pull first, then re-run.")
        }
    }
    else {
        Write-Host 'Could not reach origin - the remote tag/sync check was skipped.' -ForegroundColor Yellow
        $preflightUnverified.Add('remote origin unreachable (tag/behind check skipped; pass -Offline to ignore)')
    }
}

# Store and package feeds only move forward. The local tag set includes the tags fetched above,
# so refuse a hand-typed version (or the DST fall-back hour) that would not be an upgrade.
if ($versionValid) {
    $highestVersion = $null
    foreach ($existingTag in @(git tag --list 'v*')) {
        if ($existingTag -notmatch '^v(\d{2}\.(?:[1-9]|1[0-2])\.(?:[1-9]|[12]\d|3[01])\.\d{4})$') { continue }
        try {
            $candidate = [version]$Matches[1]
            if ($highestVersion -eq $null -or $candidate -gt $highestVersion) { $highestVersion = $candidate }
        }
        catch { }
    }
    if ($highestVersion -ne $null -and [version]$Version -le $highestVersion) {
        $preflightFails.Add("Version '$Version' is not newer than the highest release tag version '$highestVersion'.")
    }
}

$subjectName = if ($Push) { "release v$Version" } else { "release-preflight v$Version" }
if ($VerifiedPreflight -and -not $Push) {
    $preflightFails.Add('-VerifiedPreflight requires -Push.')
}
if ($preflightFails.Count -gt 0) {
    Complete-ReleaseVerdict -Subject $subjectName
}

Write-Host "Release version: $Version  (tag $Tag)" -ForegroundColor Green

$skipWorktreePreflight = $false
if ($Push -and $VerifiedPreflight) {
    $currentHead = (git rev-parse HEAD).Trim()
    $verdictPath = Join-Path $RepoRoot "dist\preflight-verdict-v$Version.json"
    if ((Test-FileDoPaths -Path $verdictPath)[$verdictPath] -ne 'file') {
        $preflightFails.Add("Preflight verdict file not found: $verdictPath. Run .\release.ps1 -Version $Version first.")
    }
    else {
        try {
            $vObj = (Read-FileDoFiles -Path $verdictPath -As Raw -Encoding ([Text.Encoding]::Default))[$verdictPath] | ConvertFrom-Json -ErrorAction Stop
            if ($vObj.version -cne $Version -or $vObj.head -cne $currentHead -or
                $vObj.verdict -notin @('PASS', 'PASS WITH ADVISORIES') -or
                [bool]$vObj.skipTests -ne [bool]$SkipTests -or
                [bool]$vObj.requireFreshHelp -ne [bool]$RequireFreshHelp) {
                $preflightFails.Add("Preflight verdict $verdictPath does not match current HEAD/flags or did not pass. Re-run .\release.ps1 -Version $Version.")
            }
            else {
                $skipWorktreePreflight = $true
                Write-Host "Preflight verdict reused from $verdictPath (HEAD $currentHead, $($vObj.verdict))." -ForegroundColor Green
            }
        }
        catch {
            $preflightFails.Add("Preflight verdict file $verdictPath could not be parsed: $($_.Exception.Message)")
        }
    }
    if ($preflightFails.Count -gt 0) {
        Complete-ReleaseVerdict -Subject $subjectName
    }
}

# --- Local build + test (fail BEFORE spending GitHub minutes) ---------------
if (-not $skipWorktreePreflight) {
Step 'Local build + test'
# Build and test a detached worktree of HEAD. A dirty index or working tree is expressly allowed
# above, but neither can be evidence for the tree that the tag and GitHub will actually ship.
$running = @(Get-FileDoProcesses -Name @('CyrFlip'))
$restartPath = $null
$preflightRoot = Join-Path ([IO.Path]::GetTempPath()) ("CyrFlip-release-" + [Guid]::NewGuid().ToString('N'))
$worktreeAdded = $false
try {
    if ($running.Count -gt 0) {
        Write-Host 'Requesting that running CyrFlip exits..' -ForegroundColor Cyan
        foreach ($process in $running) {
            try {
                if (-not $restartPath -and $process.path) { $restartPath = $process.path }
                if ($process.path) { & $process.path /exit | Out-Null }
            }
            catch { }
        }
    }
    foreach ($process in $running) {
        $exited = $false
        try { $exited = [bool](Wait-FileDoPid -ProcessId $process.pid -Timeout '5s') } catch { $exited = $false }
        if (-not $exited -and @(Get-FileDoProcesses -Name @('CyrFlip') | Where-Object { $_.pid -eq $process.pid }).Count -gt 0) {
            Write-Host "CyrFlip pid $($process.pid) did not exit in 5 seconds; forcing it." -ForegroundColor Yellow
            try { Stop-FileDoProcess -Id $process.pid -Name $process.name } catch { }
        }
    }

    git worktree add --detach $preflightRoot HEAD
    if ($LASTEXITCODE -ne 0) {
        $preflightUnverified.Add("Could not create detached preflight worktree (exit $LASTEXITCODE).")
    }
    else {
    $worktreeAdded = $true
    Push-Location $preflightRoot
    try {
        Step 'Check placement'
        & (Join-Path $preflightRoot 'scripts\checks\Test-CheckPlacement.ps1')
        if ($LASTEXITCODE -eq 1) { $preflightFails.Add("placement check failed (exit 1)") }
        elseif ($LASTEXITCODE -eq 2 -or $LASTEXITCODE -eq 4) { $preflightUnverified.Add("placement check could not verify (exit $LASTEXITCODE)") }
        elseif ($LASTEXITCODE -eq 3) { $preflightAdvisories.Add("placement check reported advisories (exit 3)") }
        elseif ($LASTEXITCODE -ne 0) { $preflightFails.Add("placement check failed (exit $LASTEXITCODE)") }

        Step 'Contract lag'
        if ($SkipContractLag -or $Offline) {
            $lagNaReason = if ($Offline) { '-Offline' } else { '-SkipContractLag' }
            Write-Host "Contract lag check skipped ($lagNaReason)."
            $preflightNotApplicable.Add("contract-lag: NOT APPLICABLE ($lagNaReason)")
        }
        else {
            & (Join-Path $preflightRoot 'scripts\release\Test-ContractLag.ps1')
            if ($LASTEXITCODE -eq 1) { $preflightFails.Add('Contract lag check found behind/unparsed row(s). Run tools/contract-lag.ps1 -Product cyrflip -EmitSpec and sync before releasing.') }
            elseif ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("Contract lag check could not verify (exit $LASTEXITCODE).") }
        }

        Step 'UI kit consumption & standard'
        & (Join-Path $preflightRoot 'scripts\checks\Test-UiKitConsumption.ps1')
        if ($LASTEXITCODE -eq 1) { $preflightFails.Add('UI kit consumption guard failed. Run scripts\checks\Test-UiKitConsumption.ps1.') }
        elseif ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("UI kit consumption guard could not verify (exit $LASTEXITCODE).") }
        & (Join-Path $preflightRoot 'scripts\checks\Test-UiStandard.ps1')
        if ($LASTEXITCODE -eq 1) { $preflightFails.Add('UI standard guard failed. Run scripts\checks\Test-UiStandard.ps1.') }
        elseif ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("UI standard guard could not verify (exit $LASTEXITCODE).") }

        Step 'Context help'
        # -Release: captures older than their inputs fail here (CONTEXT-HELP rung 2) unless waived.
        # Standing waiver (CYRFLP-0243 item A): stale captures are accepted by default unless -RequireFreshHelp is passed.
        $acceptStale = -not $RequireFreshHelp
        $helpGateArgs = @{ Release = $true }
        if ($acceptStale) { $helpGateArgs.AcceptStaleCaptures = $true }
        $helpOut = @(& (Join-Path $preflightRoot 'scripts\help\Test-ContextHelp.ps1') @helpGateArgs *>&1)
        $helpGateExit = $LASTEXITCODE
        foreach ($hl in $helpOut) { Write-Host $hl }
        if ($acceptStale -and $helpGateExit -eq 0 -and (@($helpOut | Where-Object { "$_" -match 'ACCEPTED BY THE OWNER' }).Count -gt 0)) {
            try {
                $evidenceDir = Join-Path $RepoRoot 'dist'
                New-FileDoDirectory -Path $evidenceDir -Permanent
                $record = [ordered]@{ utc = [DateTime]::UtcNow.ToString('o'); version = $Version; waived = 'capture-stale'; decision = 'owner, 2026-11-19 / CYRFLP-0243: release without regenerating the help captures' } | ConvertTo-Json -Compress
                # -Bom as Add-Content -Encoding utf8 writes it into a new file under Windows PowerShell 5.1.
                Write-FileDoText -Path (Join-Path $evidenceDir 'help-stale-accepted.jsonl') -Content ($record + [Environment]::NewLine) -Mode Append -Bom:($PSVersionTable.PSVersion.Major -lt 6)
            } catch { Write-Host "help-stale evidence line could not be written: $($_.Exception.Message)" -ForegroundColor Yellow }
            Write-Host 'NOTE: stale help captures accepted by default (pass -RequireFreshHelp to require fresh captures).' -ForegroundColor Yellow
        }
        # Never assign $LASTEXITCODE here: run as .\release.ps1, the script would get a local copy that shadows the
        # real exit code, and every later gate would read the help gate's 0.
        if ($helpGateExit -eq 1) { $preflightFails.Add('Context help inventory, pages, links or capture freshness failed. Run scripts\help\Test-ContextHelp.ps1 -Release.') }
        elseif ($helpGateExit -ne 0) { $preflightUnverified.Add("Context help could not be verified (exit $helpGateExit).") }

        # POSITIONING.md (S0058): frozen anchors, retired leads and the descriptor on every public surface.
        Step 'Positioning'
        & (Join-Path $preflightRoot 'scripts\site\Test-Positioning.ps1')
        if ($LASTEXITCODE -eq 1) { $preflightFails.Add('A public surface drifted from POSITIONING.md (descriptor, retired lead or frozen anchor). Run scripts\site\Test-Positioning.ps1.') }
        elseif ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("Positioning check could not read a surface (exit $LASTEXITCODE).") }

        # site-facts.json (S0054 D2-D3): editions, channel display names, Windows minimum, language count.
        Step 'Site facts'
        & (Join-Path $preflightRoot 'scripts\site\Test-SiteFacts.ps1')
        if ($LASTEXITCODE -eq 1) { $preflightFails.Add('A public page drifted from scripts\site\site-facts.json (edition, channel name, Windows minimum or language count). Run scripts\site\Test-SiteFacts.ps1.') }
        elseif ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("Site facts check could not read a source (exit $LASTEXITCODE).") }

        # The 13 landings state the version this run releases (S0024 F16): HEAD must carry them, so the tagged
        # revision does. When it does not, the facts are rendered into the working tree - files only, no git
        # change - and the preflight fails until they are reviewed and committed.
        Step 'Release facts'
        $factsScript = Join-Path $preflightRoot 'scripts\site\Render-ReleaseFacts.ps1'
        if ((Test-FileDoPaths -Path $factsScript)[$factsScript] -eq 'none') {
            $preflightUnverified.Add('scripts\site\Render-ReleaseFacts.ps1 is not in HEAD, so the release facts could not be checked.')
        }
        else {
            & $factsScript -Version $Version -Check -Root $preflightRoot
            if ($LASTEXITCODE -eq 1) {
                & (Join-Path $RepoRoot 'scripts\site\Render-ReleaseFacts.ps1') -Version $Version -Root $RepoRoot
                if ($LASTEXITCODE -eq 0) {
                    $preflightFails.Add("The site did not state $Tag. Its release facts are now rendered into the working tree (scripts\site\release-facts.json and the 13 landings): review the diff, commit it, and run the preflight again with -Version $Version.")
                }
                else { $preflightFails.Add("The site does not state $Tag and scripts\site\Render-ReleaseFacts.ps1 -Version $Version could not render it (exit $LASTEXITCODE).") }
            }
            elseif ($LASTEXITCODE -ne 0) { $preflightUnverified.Add("Release facts could not be checked (exit $LASTEXITCODE).") }
        }

        $buildTarget = if ($SkipTests) { 'src\CyrFlip\CyrFlip.csproj' } else { 'CyrFlip.sln' }
        dotnet build $buildTarget -c Release -p:Version=$Version --nologo
        $buildExit = $LASTEXITCODE
        if ($SkipTests -and $buildExit -eq 0) {
            dotnet build 'src\CyrFlip.Cli\CyrFlip.Cli.csproj' -c Release -p:Version=$Version --nologo
            $buildExit = $LASTEXITCODE
        }
        $modernPublishDir = Join-Path $preflightRoot 'publish\x64'
        if ($buildExit -eq 0) {
            dotnet publish 'src\CyrFlip.Modern\CyrFlip.Modern.csproj' -c Release -r win-x64 -p:Version=$Version -o $modernPublishDir --nologo
            $buildExit = $LASTEXITCODE
        }
        if ($buildExit -ne 0) {
            $preflightFails.Add("Build failed (exit $buildExit)")
            Write-Host 'Build failed - skipping dependent gates.' -ForegroundColor Red
        }
        else {
            # The same FileVersion gate release.yml applies after the tag - run here, so a mismatch
            # fails before the tag exists. The SDK normalizes HHmm's leading zero in FileVersion.
            foreach ($binRel in @('publish\x64\CyrFlip.exe', 'src\CyrFlip\bin\Release\net48\CyrFlip_x86.exe', 'src\CyrFlip.Cli\bin\Release\net48\cyrflip.com')) {
                $binPath = Join-Path $preflightRoot $binRel
                if ((Test-FileDoPaths -Path $binPath)[$binPath] -eq 'none') {
                    $preflightFails.Add("Expected release binary missing: $binRel")
                    continue
                }
                $exeInfo = Get-FileDoFileVersion -Path $binPath
                if ([version]$exeInfo.FileVersion -ne [version]$Version) {
                    $preflightFails.Add("$binRel FileVersion '$($exeInfo.FileVersion)' does not read back as '$Version'")
                }
                if ($exeInfo.ProductVersion -match 'debug-trace') {
                    $preflightFails.Add("$binRel ProductVersion '$($exeInfo.ProductVersion)' carries debug-trace instrumentation - a release must ship the normal Release build")
                }
            }

            if ($SkipTests) {
                $evidenceDir = Join-Path $RepoRoot 'dist'
                New-FileDoDirectory -Path $evidenceDir -Permanent
                $record = [ordered]@{ utc = [DateTime]::UtcNow.ToString('o'); version = $Version; waived = 'tests'; head = (git rev-parse HEAD).Trim() } | ConvertTo-Json -Compress
                Write-FileDoText -Path (Join-Path $evidenceDir 'tests-waived.jsonl') -Content ($record + [Environment]::NewLine) -Mode Append -Bom:($PSVersionTable.PSVersion.Major -lt 6)
                Write-Host 'NOTE: the tests were NOT run (-SkipTests, the owner''s waiver for this release).' -ForegroundColor Yellow
            }
            else {
                $testResults = Join-Path $preflightRoot 'TestResults-preflight'
                # Includes the permanent S0072 migration, update-preserves and transfer/backup gates (G1-G5).
                # The 13-language UI sweeps stay off (UiSweepGate skips them unless CYRFLIP_SWEEP=full is set by
                # hand for one window), so they report as skipped and the run is judged with -AllowSkipped.
                $previousSweep = $env:CYRFLIP_SWEEP
                $env:CYRFLIP_SWEEP = $null
                try { dotnet test CyrFlip.sln -c Release --no-build --nologo --logger trx --results-directory $testResults }
                finally { $env:CYRFLIP_SWEEP = $previousSweep }
                $testExit = $LASTEXITCODE
                if ($testExit -ne 0) {
                    $preflightFails.Add("Unit tests failed (exit $testExit)")
                }
                # Always run Assert-TestRun so TRX run/skipped counts and the rule 5 verdict line print (CHECK-VERDICT rule 13).
                & (Join-Path $preflightRoot 'scripts\Assert-TestRun.ps1') -ResultsDirectory $testResults -AllowSkipped
                if ($LASTEXITCODE -eq 2 -or $LASTEXITCODE -eq 4) { $preflightUnverified.Add("Requested tests did not all execute; see the test-run verdict") }
                elseif ($LASTEXITCODE -eq 3) { $preflightAdvisories.Add("Test run reported advisories; see the test-run verdict") }
                elseif ($LASTEXITCODE -ne 0 -and $testExit -eq 0) { $preflightFails.Add("Test discovery count check failed") }
                elseif ($testExit -eq 0) { Write-Host 'Detached-HEAD build + tests green.' -ForegroundColor Green }
            }

            # The icon generator compiles this repository's LayoutStyle.cs; branch CI used to build it on
            # every push, and since S0081 ci.yml runs only on a manual dispatch, so the release builds it.
            Step 'IconGen build'
            dotnet build (Join-Path $preflightRoot 'scripts\IconGen') -c Release --nologo
            if ($LASTEXITCODE -ne 0) { $preflightFails.Add("The IconGen tool does not build (exit $LASTEXITCODE)") }

            # The VS Code extension is compiled by nothing else before it is published by hand, and its
            # source once shipped changes that out/extension.js never had (S0029 RB-7). Compile it here
            # whenever it changed since the last release tag.
            $lastTag = git describe --tags --abbrev=0 --match 'v*' HEAD 2>$null
            $extensionChanged = $true
            if ($LASTEXITCODE -eq 0 -and $lastTag) {
                $extensionChanged = [bool](git diff --name-only $lastTag HEAD -- vscode-extension)
            }
            if ($extensionChanged) {
                Step 'VS Code extension compile'
                Push-Location (Join-Path $preflightRoot 'vscode-extension')
                try {
                    npm ci --no-audit --no-fund
                    if ($LASTEXITCODE -ne 0) { $preflightFails.Add("npm ci failed in vscode-extension (exit $LASTEXITCODE)") }
                    else {
                        npm run compile
                        if ($LASTEXITCODE -ne 0) { $preflightFails.Add("The VS Code extension does not compile (exit $LASTEXITCODE)") }
                    }
                }
                finally { Pop-Location }
            }
        }

        # docs/CLI.md is the render target of the command manifest (APP-COMMANDS rule 20, S0107).
        Step 'Command line document'
        & (Join-Path $preflightRoot 'scripts\cli\Render-CliDoc.ps1') -Check
        if ($LASTEXITCODE -eq 1) {
            $preflightFails.Add('docs/CLI.md drifted from docs/cli-commands.json. Run scripts\cli\Render-CliDoc.ps1, review the diff, commit.')
        }
        elseif ($LASTEXITCODE -ne 0) {
            $preflightUnverified.Add('Could not read docs/cli-commands.json.')
        }
        # xUnit cannot see this one: store-listings.md and publishing/store/listing-*.txt repeat the listing copy
        # for the paste-by-hand path, and a mirror a release behind is exactly what gets pasted live.
        Step 'Store listing mirrors'
        & (Join-Path $preflightRoot 'publishing\msix\render-listing-mirrors.ps1') -Check
        if ($LASTEXITCODE -eq 1) {
            $preflightFails.Add('Store listing mirrors drifted from publishing/msix/store-listing-export.csv. Run publishing\msix\render-listing-mirrors.ps1, review the diff, commit.')
        }
        elseif ($LASTEXITCODE -eq 2) {
            $preflightUnverified.Add('Could not read publishing/msix/store-listing-export.csv or listing mirrors.')
        }
        elseif ($LASTEXITCODE -ne 0) {
            $preflightFails.Add("Store listing mirror check failed (exit $LASTEXITCODE).")
        }

        Step 'Store listing CSV import check'
        & (Join-Path $preflightRoot 'publishing\msix\build-store-listing-csv.ps1') -Check
        if ($LASTEXITCODE -eq 1) {
            $preflightFails.Add('Store listing import CSV drifted from export + language copy. Run publishing\msix\build-store-listing-csv.ps1, review the diff, commit.')
        }
        elseif ($LASTEXITCODE -eq 2) {
            $preflightUnverified.Add('Could not read publishing/msix/store-listing-export.csv or language files.')
        }
        elseif ($LASTEXITCODE -ne 0) {
            $preflightFails.Add("Store listing import CSV check failed (exit $LASTEXITCODE).")
        }

        Step 'Release notes'
        $notesScript = Join-Path $preflightRoot 'scripts\release\Render-ReleaseNotes.ps1'
        if ((Test-FileDoPaths -Path $notesScript)[$notesScript] -eq 'none') {
            $preflightUnverified.Add('scripts\release\Render-ReleaseNotes.ps1 is not in HEAD, so release notes could not be checked.')
        }
        else {
            & $notesScript -Version $Version -Check -Root $preflightRoot
            if ($LASTEXITCODE -eq 1) {
                $preflightFails.Add("Release notes drifted or publishing/release-notes/$Version.txt is incomplete. Run scripts\release\Render-ReleaseNotes.ps1 -Version $Version, review the diff, commit.")
            }
            elseif ($LASTEXITCODE -eq 2) {
                $preflightUnverified.Add("publishing/release-notes/$Version.txt not found or unreadable.")
            }
            elseif ($LASTEXITCODE -ne 0) {
                $preflightFails.Add("Release notes check failed (exit $LASTEXITCODE).")
            }
        }

        # The read-only Store channel preflight (S0100, WINDOWS-STORE 0.4 section D rules 21, 23, 26): the shared
        # canon script reads the live Store state with `msstore submission get`, nothing else, and says whether the
        # Store step can go on. It runs BEFORE the tag. Only a refusal (exit 1) stops the release; an unavailable
        # channel (exit 2) prints one line - the Store step is manual - and changes neither the list nor the verdict.
        Step 'Store channel preflight (read-only)'
        if ($SkipStoreChannel -or $Offline) {
            $storeNaReason = if ($Offline) { '-Offline' } else { '-SkipStoreChannel' }
            Write-Host "Store step is manual (the Store channel preflight was left out by $storeNaReason)."
            $preflightNotApplicable.Add("store-channel: NOT APPLICABLE ($storeNaReason)")
        }
        else {
            & (Join-Path $preflightRoot 'publishing\msix\Invoke-StoreChannelPreflight.ps1') -Version $Version `
                -IdentityFile (Join-Path $preflightRoot 'publishing\msix\identity.json') `
                -EvidenceFile (Join-Path $RepoRoot 'dist\store-channel-evidence.jsonl')
            if ($LASTEXITCODE -eq 1) {
                $preflightFails.Add('The Store channel refuses this release (reason above): clear the pending Store submission in Partner Center or fix what it names, then run the preflight again; -SkipStoreChannel leaves this check out and the Store step stays manual.')
            }
        }
    }
    finally { Pop-Location }
    }
}
catch {
    $preflightFails.Add("Unexpected preflight error: $($_.Exception.Message)")
}
finally {
    if ($worktreeAdded) {
        git worktree remove --force $preflightRoot
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not remove temporary preflight worktree: $preflightRoot" }
    }

    # A preflight should not leave the user's tray app closed. Restart the deployed copy that was
    # actually running, never bin\Release (which would overwrite the autostart target and lock builds).
    if ($restartPath -and ((Test-FileDoPaths -Path $restartPath)[$restartPath] -ne 'none')) {
        Write-Host "Restarting CyrFlip: $restartPath" -ForegroundColor Cyan
        Start-Process $restartPath | Out-Null
    }
}
} # end if (-not $skipWorktreePreflight)

if ($preflightFails.Count -gt 0 -or $preflightUnverified.Count -gt 0) {
    if ($Push) {
        Write-Host "Cannot push release tag $Tag because preflight checks did not pass." -ForegroundColor Red
    }
}

# --- Trigger the GitHub build (only with -Push and clean preflight) -----------
if ($Push -and $preflightFails.Count -eq 0 -and $preflightUnverified.Count -eq 0) {
    Step "Tag + push $Tag (triggers paid GitHub release build)"
    # The anchor gets precisely HEAD's tree, regardless of what the user staged. `git commit` would
    # consume the index; commit-tree does not. Move the current branch only after the object exists.
    $previousHead = (git rev-parse HEAD).Trim()
    $anchorMessage = if ($SkipTests) { "release: $Tag [skip tests]" } else { "release: $Tag" }
    $anchor = (git commit-tree 'HEAD^{tree}' -p HEAD -m $anchorMessage).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $anchor) {
        $preflightFails.Add("release anchor creation failed (exit $LASTEXITCODE).")
    }
    else {
        git update-ref HEAD $anchor $previousHead
        if ($LASTEXITCODE -ne 0) {
            $preflightFails.Add("Could not advance the branch to the release anchor (exit $LASTEXITCODE).")
        }
        else {
            git tag $Tag
            if ($LASTEXITCODE -ne 0) {
                $tagExit = $LASTEXITCODE
                git update-ref HEAD $previousHead $anchor
                $preflightFails.Add("git tag failed (exit $tagExit). The release anchor was removed; your working tree and index were left untouched.")
            }
            else {
                git push origin $branch
                if ($LASTEXITCODE -ne 0) { $preflightFails.Add("git push (branch) failed (exit $LASTEXITCODE).") }
                else {
                    git push origin $Tag
                    if ($LASTEXITCODE -ne 0) { $preflightFails.Add("git push (tag) failed (exit $LASTEXITCODE).") }
                    else {
                        Write-Host "Pushed $Tag - release.yml is now building the ZIP + GitHub Release." -ForegroundColor Green
                        # The release build is now under way on the tag's own commit (release.yml builds the ZIP, an
                        # Actions build cannot write this ledger): record it and the GitHub channel step that follows it.
                        Write-Ledger @('build', '-Package', 'cyrflip', '-Kind', 'release', '-Version', $Version, '-Note', "release.yml builds the ZIP from $Tag")
                        Write-Ledger @('publish', '-Key', 'github', '-Version', $Version, '-State', 'submitted', '-Ref', $Tag, '-Url', "https://github.com/SerZhyAle/CyrFlip/releases/tag/$Tag")
                        if (Get-Command gh -ErrorAction SilentlyContinue) {
                            Write-Host 'Watch:  gh run watch   (or: gh run list --workflow=Release)' -ForegroundColor DarkGray
                        }
                    }
                }
            }
        }
    }
}
elseif (-not $Push) {
    Step 'PREFLIGHT ONLY - nothing pushed'
    Write-Host "Re-run with -Push to create tag $Tag and start the GitHub release build." -ForegroundColor Yellow
}

# --- The rest is manual / external: print the checklist ---------------------
Step "РЕЛИЗ checklist for $Tag  (see RELEASE.md / .claude/skills/release/SKILL.md)"
@"
(One-command automation: .\scripts\release\Invoke-ReleaseChain.ps1 -Version $Version)

[ ] 1. GitHub build green: release.yml produced unsigned CyrFlip-$Version-windows-x64.zip + .sha256
        and CyrFlip-$Version-windows-x86.zip + .sha256 on the GitHub Release (winget and MSIX use x64 only).
        Record it:  pwsh scripts\release-ledger.ps1 confirm -Key github -Version $Version -State live `
                    -Ref $Tag -Url https://github.com/SerZhyAle/CyrFlip/releases/tag/$Tag

[ ] 2. Site/docs (auto-deploys from site/ via .github/workflows/pages.yml on the push above).
        Single "what's new" source: publishing/release-notes/$Version.txt (13 locales).
        Rendered via: .\scripts\release\Render-ReleaseNotes.ps1 -Version $Version

[ ] 3. winget (SerZhyAle.CyrFlip) - NOT "wingetcreate update": build from publishing\winget\*.yaml
        in a scratch dir, run winget validate + winget install + wingetcreate submit, then fill PR body:
        gh pr edit <n> --repo microsoft/winget-pkgs --body-file <file>
        Record it:  pwsh scripts\release-ledger.ps1 publish -Key winget -Version $Version -State submitted `
                    -Ref "PR#<n>"
        After merge:  pwsh scripts\release-ledger.ps1 probe -Key winget

[ ] 4. Microsoft Store (MSIX, Store ID 9NB4W41NGQJ4):
        .\publishing\msix\build-msix.ps1 -ReleaseZip <downloaded-release-ZIP> -Version $Version
        Prepare uncommitted draft via machine channel:
          .\scripts\release\Render-ReleaseNotes.ps1 -Version $Version -EmitStoreJson temp\store-notes.json
          .\publishing\msix\Invoke-StoreSubmission.ps1 -Version $Version -ListingJson temp\store-notes.json
        (Add -Commit to commit after typing "9NB4W41NGQJ4 <MsixVersion>". If channel is unavailable,
        Partner Center -> CyrFlip -> Create new submission -> upload unsigned .msix -> import CSV -> Submit.)
        Record it:  pwsh scripts\release-ledger.ps1 publish -Key msstore -Version $Version -State submitted
        When live:  pwsh scripts\release-ledger.ps1 confirm -Key msstore -Version $Version `
                    -State live -Url https://apps.microsoft.com/detail/9NB4W41NGQJ4

[ ] 5. VS Code extension (only if vscode-extension/ changed since the last tag):
        bump version in vscode-extension/package.json + vscode-extension/CHANGELOG.md, then:
        npm ci ; npm run compile ; npx @vscode/vsce publish
        Record it:  pwsh scripts\release-ledger.ps1 publish -Key vscode -Version <ext-ver> -State submitted

[ ] 6. Smoke-test published artefacts (winget install / Store install) and check ledger:
        pwsh scripts\release-ledger.ps1 show
"@ | Write-Host

# --- Machine-readable verdict line (last stdout line) -----------------------
$subjectName = if ($Push) { "release v$Version" } else { "release-preflight v$Version" }
if ($SkipTests) { Write-Host 'Tests were waived for this run (-SkipTests): the verdict covers the app build and the static gates only.' -ForegroundColor Yellow }
Complete-ReleaseVerdict -Subject $subjectName

