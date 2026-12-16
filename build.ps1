<#
    CyrFlip local build + deploy  ==  a "СБОРКА" (build) in this project's vocabulary.

    The default СБОРКА is fully LOCAL and costs no GitHub Actions minutes:
      build Release (the app project only) -> stage the single self-contained exe -> deploy to sync folders.
    net48 needs no bundled runtime. Mirrors the convention across SerZhyAle's Windows apps.
    The test suite (CyrFlip.Tests, ~1200 net48/WinForms tests) and the static checks are NOT part of the
    default run - they are what made every сборка of this small tray app take minutes.

    Between releases only the checks of 5 seconds or less run (S0081, TESTING_AND_QA section 2):
      -Fast         the static gates only - no build, no test, the running app left alone; -Area narrows
                    it to the touched area (placement, help, positioning, site, listing, cli, store - the last only when asked for, to keep the default under 5 s). Each gate was
                    timed at 0.4-2.5 s on 2026-10-29.
    Everything slower runs only when the owner names that run, or at the release:
      (default)     the app-only build (normal Release + parallel DebugTrace) + stage + deploy
      -DeployDebug  deploy the local DebugTrace build (with PDB) to C:\GD\i\; C:\GD\tc\SZA\_APP\ keeps normal Release
      -NoDebugTrace skip building the parallel DebugTrace binary
      -Tests        build the whole solution -> dotnet test -> Assert-TestRun -> the static checks
      release.ps1   the preflight before every release runs the full validation

    Exit codes: 0 pass; 1 a build, test or gate failed (-Fast: a gate reported a defect); 2 could not
    verify (no dotnet SDK; -Fast: a gate could not read its inputs).

    Optionally it also commits the result (the "если удачно - коммитим" half of a сборка):
      -Commit            git add -A + commit AFTER a green build/test
      -Message "<text>"  commit message (required with -Commit)
      -Push              also push the branch to origin

    A clean tree is never a blocker here: with nothing to commit the script says so and finishes
    normally (the build and tests already passed, which is the point of a сборка).

    The commit message gets "[skip ci]" appended automatically, so pushing a сборка to main
    does NOT trigger the paid GitHub CI build - the build was already validated here.
    (A РЕЛИЗ is the separate, paid path: see release.ps1 / RELEASE.md.)
#>
[CmdletBinding()]
param(
    [switch] $Commit,
    [string] $Message,
    [switch] $Push,
    [switch] $NoRun,
    # Deploy the DebugTrace build to C:\GD\i\ for local diagnostics (C:\GD\tc\SZA\_APP\ keeps normal Release).
    [switch] $DeployDebug,
    # Skip building the parallel DebugTrace binary alongside Release.
    [switch] $NoDebugTrace,
    # Full validation: the whole solution + dotnet test + the static checks (the slow path).
    [switch] $Tests,
    # The between-release tier: the static gates only, each 5 s or less (S0081).
    [switch] $Fast,
    [ValidateSet('placement', 'help', 'positioning', 'site', 'listing', 'cli', 'uikit', 'store', 'filedo', 'release')]
    [string[]] $Area
)
$ErrorActionPreference = 'Stop'

function Complete-BuildVerdict {
    param(
        [Parameter(Mandatory)][string]$Subject,
        [string[]]$Fails = @(),
        [string[]]$Unverified = @(),
        [string[]]$Advisories = @()
    )
    if ($Fails.Count -gt 0) {
        Write-Host "`nBUILD FAILURES ($($Fails.Count)):" -ForegroundColor Red
        foreach ($f in $Fails) { Write-Host "  - $f" -ForegroundColor Red }
        Write-Host "${Subject}: FAIL ($($Fails.Count))" -ForegroundColor Red
        exit 1
    }
    if ($Unverified.Count -gt 0) {
        Write-Host "`nBUILD COULD NOT VERIFY ($($Unverified.Count)):" -ForegroundColor Yellow
        foreach ($u in $Unverified) { Write-Host "  - $u" -ForegroundColor Yellow }
        Write-Host "${Subject}: COULD NOT VERIFY ($($Unverified.Count))" -ForegroundColor Yellow
        exit 2
    }
    if ($Advisories.Count -gt 0) {
        Write-Host "`nBUILD ADVISORIES ($($Advisories.Count)):" -ForegroundColor DarkYellow
        foreach ($a in $Advisories) { Write-Host "  - $a" -ForegroundColor DarkYellow }
        Write-Host "${Subject}: PASS WITH ADVISORIES ($($Advisories.Count))" -ForegroundColor Yellow
        exit 3
    }
    Write-Host "${Subject}: PASS" -ForegroundColor Green
    exit 0
}

if ($Area -and -not $Fast) { Complete-BuildVerdict -Subject 'build' -Unverified @('-Area narrows -Fast; pass -Fast as well.') }
if ($DeployDebug -and $NoDebugTrace) { Complete-BuildVerdict -Subject 'build' -Unverified @('Cannot combine -DeployDebug and -NoDebugTrace.') }
if ($Fast) {
    if ($Tests -or $Commit -or $DeployDebug) { Complete-BuildVerdict -Subject 'fast-checks' -Unverified @('-Fast runs the static gates only; it does not combine with -Tests, -Commit, or -DeployDebug.') }
    # No build, no test, no deploy and the running tray app is left alone: this is what an agent runs
    # after an edit between releases. A gate's exit code 1 is a defect, anything else non-zero is unverified.
    $gates = [ordered]@{
        placement   = @('scripts\checks\Test-CheckPlacement.ps1')
        help        = @('scripts\help\Test-ContextHelp.ps1')
        positioning = @('scripts\site\Test-Positioning.ps1')
        site        = @('scripts\site\Test-SiteFacts.ps1')
        # The two listing scripts rewrite their targets without -Check; here they only compare.
        listing     = @('scripts\release\Render-ReleaseNotes.ps1 -Check', 'publishing\msix\render-listing-mirrors.ps1 -Check', 'publishing\msix\build-store-listing-csv.ps1 -Check')
        # docs/CLI.md against docs/cli-commands.json, the command manifest it is rendered from (S0107).
        cli         = @('scripts\cli\Render-CliDoc.ps1 -Check')
        # Sza.UiKit package consumption and UI standard guards (CYRFLP-0164).
        uikit       = @('scripts\checks\Test-UiKitConsumption.ps1', 'scripts\checks\Test-UiStandard.ps1')
        # The release's read-only Store channel preflight, against a stub msstore: no network, no credential (S0100).
        store       = @('scripts\checks\Test-StoreChannelPreflight.ps1')
        # Shared FileDO CLI helper self-test (live CLI + FILEDO_CLI_DISABLE=1 fallback, CYRFLP-0218).
        filedo      = @('scripts\checks\Test-FileDoCli.ps1')
        # Release speed-up suite (CYRFLP-0243): release notes, chain, nightly, Store write stub, contract lag, release skill parity.
        release     = @('scripts\checks\Test-ReleaseAutomation.ps1')
    }
    # 'store', 'filedo', and 'release' are asked for via -Area so the default set stays under 5 s.
    $selected = if ($Area) { $Area } else { @($gates.Keys | Where-Object { $_ -notin 'store', 'filedo', 'release' }) }
    $failed = 0; $unverified = 0; $advisories = 0
    $clock = [Diagnostics.Stopwatch]::StartNew()
    foreach ($name in $selected) {
        foreach ($gate in $gates[$name]) {
            $script = Join-Path $PSScriptRoot ($gate -replace ' -Check$', '')
            $gateArgs = if ($gate.EndsWith(' -Check')) { @{ Check = $true } } else { @{} }
            Write-Host "Fast gate: $gate" -ForegroundColor Cyan
            & $script @gateArgs
            if ($LASTEXITCODE -eq 0) { }
            elseif ($LASTEXITCODE -eq 1) { $failed++ }
            elseif ($LASTEXITCODE -eq 2 -or $LASTEXITCODE -eq 4) { $unverified++ }
            elseif ($LASTEXITCODE -eq 3) { $advisories++ }
            else { $failed++ }
        }
    }
    $clock.Stop()
    Write-Host ('Fast gates took {0:N1} s; not built, not tested until the release.' -f $clock.Elapsed.TotalSeconds)
    if ($failed -gt 0) { Write-Host "fast-checks: FAIL ($failed)"; exit 1 }
    if ($unverified -gt 0) { Write-Host "fast-checks: COULD NOT VERIFY ($unverified)"; exit 2 }
    if ($advisories -gt 0) { Write-Host "fast-checks: PASS WITH ADVISORIES ($advisories)"; exit 3 }
    Write-Host 'fast-checks: PASS'
    exit 0
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Complete-BuildVerdict -Subject 'build' -Unverified @('dotnet SDK not found on PATH.')
}

if ($Commit -and -not $Message) { Complete-BuildVerdict -Subject 'build' -Unverified @('Pass -Message "<text>" when using -Commit.') }
if ($Push   -and -not $Commit)  { Complete-BuildVerdict -Subject 'build' -Unverified @('-Push requires -Commit (nothing to push otherwise).') }

$SolutionDir = $PSScriptRoot
. (Join-Path $SolutionDir 'scripts\FileDoCli.ps1')
$Solution    = Join-Path $SolutionDir 'CyrFlip.sln'
$OutDir      = Join-Path $SolutionDir 'src\CyrFlip.Modern\bin\Release\net10.0-windows\win-x64\publish'
$LegacyOutDir = Join-Path $SolutionDir 'src\CyrFlip\bin\Release\net48'
$CliOutDir   = Join-Path $SolutionDir 'src\CyrFlip.Cli\bin\Release\net48'
$DebugOutDir = Join-Path $SolutionDir 'src\CyrFlip.Modern\bin\DebugTrace\net10.0-windows\win-x64\publish'
$ExeName     = 'CyrFlip.exe'
$LegacyExeName = 'CyrFlip_x86.exe'
$CliExeName  = 'CyrFlip.Cli.exe'
$CliComName  = 'cyrflip.com'
$PdbName     = 'CyrFlip.pdb'
$SingleDir   = Join-Path $SolutionDir 'bin\SingleFile'
$LegacySingleDir = Join-Path $SolutionDir 'bin\SingleFile-x86'
$DebugSingleDir = Join-Path $SolutionDir 'bin\SingleFile-DebugTrace'
$DebugDeployDir = 'C:\GD\i\DebugTrace\'
$Destinations = @(
    'C:\GD\i\',
    'C:\GD\tc\SZA\_APP\'
)

# A running exe may keep the previous build output locked. Local builds are the
# fast test loop, so ask the single-instance tray app to exit first and start the deployed copy afterwards.
# CyrFlip deliberately has a unique process name, therefore this also covers a copy launched from
# one of the local sync folders.
$running = @(Get-Process -Name 'CyrFlip', 'CyrFlip_x86' -ErrorAction SilentlyContinue)
# Where the stopped copy ran from: a build or a test that fails leaves the user without it otherwise -
# indicator, hotkeys and keep-awake all off until the next green build (S0038 RP-5).
$stoppedPaths = @($running | ForEach-Object { try { $_.Path } catch { $null } } | Where-Object { $_ } | Select-Object -Unique)
$restartStopped = $false
if ($running.Count -gt 0) {
    Write-Host 'Stopping running CyrFlip..' -ForegroundColor Cyan
    foreach ($process in $running) {
        try {
            if ($process.Path) { & $process.Path /exit | Out-Null }
        }
        catch { }
    }
    foreach ($process in $running) {
        try { Wait-FileDoPid -ProcessId $process.Id -Timeout '5s' | Out-Null } catch { }
        if (Get-Process -Id $process.Id -ErrorAction SilentlyContinue) {
            Write-Host "CyrFlip pid $($process.Id) did not exit in 5 seconds; forcing it." -ForegroundColor Yellow
            try { Stop-Process -Id $process.Id -Force -ErrorAction Stop } catch { }
        }
    }
}

$restartStopped = $stoppedPaths.Count -gt 0
$buildFails = [System.Collections.Generic.List[string]]::new()
$buildUnverified = [System.Collections.Generic.List[string]]::new()
$buildAdvisories = [System.Collections.Generic.List[string]]::new()
$BuildVersion = (Get-Date).ToString('yy.M.d.HHmm')
$version = $BuildVersion
try {
# The fast loop builds both desktop apps; the test project is by far the slowest thing in the
# solution build, and the suite itself (~1200 net48/WinForms tests) took minutes on this tray app.
# -Tests, the release preflight and CI still run everything.
$ModernProject = Join-Path $SolutionDir 'src\CyrFlip.Modern\CyrFlip.Modern.csproj'
$LegacyProject = Join-Path $SolutionDir 'src\CyrFlip\CyrFlip.csproj'
$CliProject    = Join-Path $SolutionDir 'src\CyrFlip.Cli\CyrFlip.Cli.csproj'
if ($Tests) {
    Write-Host "Building Release $BuildVersion (full solution for tests).." -ForegroundColor Cyan
    dotnet build $Solution -c Release -p:Version=$BuildVersion --nologo
    if ($LASTEXITCODE -ne 0) { $buildFails.Add("Build failed (exit $LASTEXITCODE).") }
}
else {
    Write-Host "Publishing Modern x64 Release $BuildVersion.." -ForegroundColor Cyan
    dotnet publish $ModernProject -c Release -r win-x64 -p:Version=$BuildVersion -o $OutDir --nologo
    if ($LASTEXITCODE -ne 0) { $buildFails.Add("Modern x64 publish failed (exit $LASTEXITCODE).") }

    Write-Host "Building Legacy x86 Release $BuildVersion.." -ForegroundColor Cyan
    dotnet build $LegacyProject -c Release -p:Version=$BuildVersion --nologo
    if ($LASTEXITCODE -ne 0) { $buildFails.Add("Legacy x86 build failed (exit $LASTEXITCODE).") }

    Write-Host "Building CLI launcher ($CliComName) Release $BuildVersion.." -ForegroundColor Cyan
    dotnet build $CliProject -c Release -p:Version=$BuildVersion --nologo
    if ($LASTEXITCODE -ne 0) { $buildFails.Add("CLI launcher build failed (exit $LASTEXITCODE).") }
}

$DebugExePath = $null
$DebugPdbPath = $null
if (-not $NoDebugTrace -and $buildFails.Count -eq 0) {
    Write-Host "Publishing DebugTrace x64 $BuildVersion (parallel full-logging build).." -ForegroundColor Cyan
    dotnet publish $ModernProject -c DebugTrace -r win-x64 -p:Version=$BuildVersion -o $DebugOutDir --nologo
    if ($LASTEXITCODE -ne 0) {
        $buildFails.Add("DebugTrace publish failed (exit $LASTEXITCODE).")
    }
    else {
        $DebugExePath = Join-Path $DebugOutDir $ExeName
        $DebugPdbPath = Join-Path $DebugOutDir $PdbName
        if (-not (Test-Path $DebugExePath)) { $buildFails.Add("DebugTrace output not found: $DebugExePath") }
        else {
            $debugProductVer = (Get-Item $DebugExePath).VersionInfo.ProductVersion
            if ($debugProductVer -notmatch 'debug-trace') {
                $buildFails.Add("DebugTrace build '$DebugExePath' does not carry debug-trace in ProductVersion ('$debugProductVer').")
            }
        }
    }
}

if ($Tests -and $buildFails.Count -eq 0) {
Write-Host 'Running tests..' -ForegroundColor Cyan
$testResults = Join-Path ([IO.Path]::GetTempPath()) ("CyrFlip-tests-" + [Guid]::NewGuid().ToString('N'))
try {
    dotnet test $Solution -c Release --no-build --nologo --logger trx --results-directory $testResults
    $testExit = $LASTEXITCODE
    if ($testExit -ne 0) { $buildFails.Add("Tests failed (exit $testExit).") }
    # Always inspect TRX results when present so skipped/failed counts and the rule 5 verdict line print (CHECK-VERDICT rule 13).
    & (Join-Path $PSScriptRoot 'scripts\Assert-TestRun.ps1') -ResultsDirectory $testResults -AllowSkipped
    if ($LASTEXITCODE -eq 2 -or $LASTEXITCODE -eq 4) { $buildUnverified.Add("Test result verification could not verify (exit $LASTEXITCODE).") }
    elseif ($LASTEXITCODE -eq 3) { $buildAdvisories.Add("Test result verification reported advisories (exit $LASTEXITCODE).") }
    elseif ($LASTEXITCODE -ne 0 -and $testExit -eq 0) { $buildFails.Add("Test result verification did not pass (exit $LASTEXITCODE).") }

    if ($buildFails.Count -eq 0) {
        Write-Host "Publishing Modern x64 Release $BuildVersion.." -ForegroundColor Cyan
        dotnet publish $ModernProject -c Release -r win-x64 -p:Version=$BuildVersion -o $OutDir --nologo
        if ($LASTEXITCODE -ne 0) { $buildFails.Add("Modern x64 publish failed (exit $LASTEXITCODE).") }
    }

    # Collect-all static gates (CHECK-VERDICT rule 9: never stop at the first failure).
    $testGates = @(
        @{ Label = 'check placement';     Script = 'scripts\checks\Test-CheckPlacement.ps1' },
        @{ Label = 'help checks';         Script = 'scripts\help\Test-ContextHelp.ps1' },
        @{ Label = 'positioning';         Script = 'scripts\site\Test-Positioning.ps1' },
        @{ Label = 'site facts';          Script = 'scripts\site\Test-SiteFacts.ps1' },
        @{ Label = 'UI kit consumption';  Script = 'scripts\checks\Test-UiKitConsumption.ps1' },
        @{ Label = 'UI standard';         Script = 'scripts\checks\Test-UiStandard.ps1' }
    )
    foreach ($g in $testGates) {
        Write-Host "Checking $($g.Label).." -ForegroundColor Cyan
        & (Join-Path $PSScriptRoot $g.Script)
        if ($LASTEXITCODE -eq 0) { }
        elseif ($LASTEXITCODE -eq 1) { $buildFails.Add("$($g.Label) failed (exit 1).") }
        elseif ($LASTEXITCODE -eq 2 -or $LASTEXITCODE -eq 4) { $buildUnverified.Add("$($g.Label) could not verify (exit $LASTEXITCODE).") }
        elseif ($LASTEXITCODE -eq 3) { $buildAdvisories.Add("$($g.Label) reported advisories (exit 3).") }
        else { $buildFails.Add("$($g.Label) failed (exit $LASTEXITCODE).") }
    }
}
finally { Remove-FileDoItem -Path $testResults -Permanent -IgnoreErrors }
}
elseif (-not $Tests) { Write-Host 'Skipping tests and static checks (fast path - pass -Tests to run them).' -ForegroundColor DarkGray }

if ($buildFails.Count -eq 0 -and $buildUnverified.Count -eq 0) {
$ExePath = Join-Path $OutDir $ExeName
if (-not (Test-Path $ExePath)) { $buildFails.Add("Output not found: $ExePath") }
$LegacyExePath = Join-Path $LegacyOutDir $LegacyExeName
if (-not (Test-Path $LegacyExePath)) { $buildFails.Add("Legacy x86 output not found: $LegacyExePath") }
$CliExePath = Join-Path $CliOutDir $CliExeName
$CliComPath = Join-Path $CliOutDir $CliComName
if (-not (Test-Path $CliComPath)) { $buildFails.Add("CLI launcher output not found: $CliComPath") }
}

if ($buildFails.Count -eq 0 -and $buildUnverified.Count -eq 0) {
$version = (Get-Item $ExePath).VersionInfo.FileVersion
Write-Host "Built CyrFlip $version" -ForegroundColor Green

# Optional Authenticode signing. Set CYRFLIP_SIGN_PFX (path to .pfx) and CYRFLIP_SIGN_PASSWORD
# to sign locally; reduces antivirus heuristic false positives (IDP.Generic & friends).
# Without the env vars this is a no-op, so unsigned dev builds still work.
if ($env:CYRFLIP_SIGN_PFX -and (Test-Path $env:CYRFLIP_SIGN_PFX)) {
    $signtool = Get-ChildItem 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe' -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) {
        $buildUnverified.Add('signtool.exe not found (install the Windows 10/11 SDK).')
    }
    else {
        Write-Host 'Signing CyrFlip.exe and cyrflip.com..' -ForegroundColor Cyan
        foreach ($signTarget in @($ExePath, $CliExePath)) {
            & $signtool.FullName sign /f $env:CYRFLIP_SIGN_PFX /p $env:CYRFLIP_SIGN_PASSWORD `
                /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 `
                /d 'CyrFlip' /du 'https://github.com/SerZhyAle/CyrFlip' $signTarget
            if ($LASTEXITCODE -ne 0) { $buildFails.Add("signtool failed for $signTarget (exit $LASTEXITCODE)."); break }
            & $signtool.FullName verify /pa $signTarget | Out-Null
            if ($LASTEXITCODE -ne 0) { $buildFails.Add("signtool verify failed for $signTarget (exit $LASTEXITCODE)."); break }
        }
        if ($buildFails.Count -eq 0) {
            Copy-FileDoItem -Source $CliExePath -Destination $CliComPath -Replace -Permanent
            Write-Host 'Signed.' -ForegroundColor Green
        }
    }
} else {
    Write-Host 'Skipping code signing (set CYRFLIP_SIGN_PFX + CYRFLIP_SIGN_PASSWORD to enable).' -ForegroundColor DarkGray
}
}

if ($buildFails.Count -eq 0 -and $buildUnverified.Count -eq 0) {
# Stage the distributables. config.json belongs only to legacy users, not new payloads (S0055).
New-Item -ItemType Directory -Path $SingleDir -Force | Out-Null
Copy-FileDoItem -Source $ExePath -Destination (Join-Path $SingleDir $ExeName) -Replace -Permanent
Copy-FileDoItem -Source $CliComPath -Destination (Join-Path $SingleDir $CliComName) -Replace -Permanent
Write-Host "Staged single-file x64 build at: $SingleDir"

New-Item -ItemType Directory -Path $LegacySingleDir -Force | Out-Null
Copy-FileDoItem -Source $LegacyExePath -Destination (Join-Path $LegacySingleDir $LegacyExeName) -Replace -Permanent
Copy-FileDoItem -Source $CliComPath -Destination (Join-Path $LegacySingleDir $CliComName) -Replace -Permanent
Write-Host "Staged legacy x86 build at: $LegacySingleDir"

if ($DebugExePath) {
    New-Item -ItemType Directory -Path $DebugSingleDir -Force | Out-Null
    Copy-FileDoItem -Source $DebugExePath -Destination (Join-Path $DebugSingleDir $ExeName) -Replace -Permanent
    Copy-FileDoItem -Source $CliComPath -Destination (Join-Path $DebugSingleDir $CliComName) -Replace -Permanent
    if (Test-Path $DebugPdbPath) { Copy-FileDoItem -Source $DebugPdbPath -Destination (Join-Path $DebugSingleDir $PdbName) -Replace -Permanent }
    Write-Host "Staged DebugTrace build at: $DebugSingleDir"

    if (-not (Test-Path $DebugDeployDir)) {
        New-Item -ItemType Directory -Path $DebugDeployDir -Force | Out-Null
    }
    Copy-FileDoItem -Source (Join-Path $DebugSingleDir $ExeName) -Destination (Join-Path $DebugDeployDir $ExeName) -Replace -Permanent
    Copy-FileDoItem -Source (Join-Path $DebugSingleDir $CliComName) -Destination (Join-Path $DebugDeployDir $CliComName) -Replace -Permanent
    if (Test-Path (Join-Path $DebugSingleDir $PdbName)) {
        Copy-FileDoItem -Source (Join-Path $DebugSingleDir $PdbName) -Destination (Join-Path $DebugDeployDir $PdbName) -Replace -Permanent
    }
    Write-Host "Deployed DebugTrace -> $DebugDeployDir$ExeName"
}

# Deploy to local sync folders.
if ($DeployDebug) {
    foreach ($Destination in $Destinations) {
        if (-not (Test-Path $Destination)) {
            New-Item -ItemType Directory -Path $Destination -Force | Out-Null
        }
    }
    Copy-FileDoItem -Source (Join-Path $DebugSingleDir $ExeName) -Destination (Join-Path $Destinations[0] $ExeName) -Replace -Permanent
    Copy-FileDoItem -Source (Join-Path $DebugSingleDir $CliComName) -Destination (Join-Path $Destinations[0] $CliComName) -Replace -Permanent
    if (Test-Path (Join-Path $DebugSingleDir $PdbName)) {
        Copy-FileDoItem -Source (Join-Path $DebugSingleDir $PdbName) -Destination (Join-Path $Destinations[0] $PdbName) -Replace -Permanent
    }
    Write-Host "Deployed DebugTrace -> $($Destinations[0])$ExeName" -ForegroundColor Yellow
    Write-Host "NOTE: $($Destinations[0])$ExeName is the local DebugTrace build writing %LOCALAPPDATA%\CyrFlip\debug-trace.log. Run .\build.ps1 to restore normal Release." -ForegroundColor Yellow

    Copy-FileDoItem -Source (Join-Path $SingleDir $ExeName) -Destination (Join-Path $Destinations[1] $ExeName) -Replace -Permanent
    Copy-FileDoItem -Source (Join-Path $SingleDir $CliComName) -Destination (Join-Path $Destinations[1] $CliComName) -Replace -Permanent
    Write-Host "Deployed Release -> $($Destinations[1])$ExeName"
}
else {
    foreach ($Destination in $Destinations) {
        if (-not (Test-Path $Destination)) {
            New-Item -ItemType Directory -Path $Destination -Force | Out-Null
        }
        Copy-FileDoItem -Source (Join-Path $SingleDir $ExeName) -Destination (Join-Path $Destination $ExeName) -Replace -Permanent
        Copy-FileDoItem -Source (Join-Path $SingleDir $CliComName) -Destination (Join-Path $Destination $CliComName) -Replace -Permanent
        Write-Host "Deployed -> $Destination$ExeName"
    }
    $stalePdb = Join-Path $Destinations[0] $PdbName
    if (Test-Path $stalePdb) { Remove-FileDoItem -Path $stalePdb -Permanent -IgnoreErrors }
}

if (-not $NoRun) {
    $DeployedExe = Join-Path $Destinations[0] $ExeName
    Write-Host "Starting deployed CyrFlip: $DeployedExe" -ForegroundColor Cyan
    Start-Process -FilePath $DeployedExe -WorkingDirectory (Split-Path $DeployedExe -Parent)
}
# Built, tested and deployed: from here the new copy is what runs (or, with -NoRun, deliberately nothing).
$restartStopped = $false
}
}
catch {
    $buildFails.Add($_.Exception.Message)
}
finally {
    if ($restartStopped) {
        # The previous copy, from where it ran - the deployed one is not overwritten before the tests pass.
        $previous = $stoppedPaths[0]
        if (Test-Path $previous) {
            Write-Host "Build did not finish - restarting the previous CyrFlip: $previous" -ForegroundColor Yellow
            try { Start-Process -FilePath $previous -WorkingDirectory (Split-Path $previous -Parent) }
            catch { Write-Host "Could not restart it: $($_.Exception.Message)" -ForegroundColor Yellow }
        }
    }
}

if ($buildFails.Count -gt 0 -or $buildUnverified.Count -gt 0) {
    Complete-BuildVerdict -Subject "build $version" -Fails $buildFails -Unverified $buildUnverified -Advisories $buildAdvisories
}

# RELEASE-LEDGER 0.1 (RELEASE_AND_DISTRIBUTION section 10): the last step of a successful сборка records it in
# dev\releases\builds.json through scripts\release-ledger.ps1. Every local build is a test build: nothing a сборка
# makes is published - release.ps1 and release.yml build what ships, publishing\msix\build-msix.ps1 builds the Store
# package - so the ledger's 'release' rows stay the published versions. The ledger never fails a build: a
# non-zero exit is one yellow line, and the exit code this script is carrying is left as it was. The record
# runs before -Commit, so a -Commit carries the ledger write.
function Write-BuildLedger {
    $savedExit = if (Test-Path variable:global:LASTEXITCODE) { $global:LASTEXITCODE } else { 0 }
    try {
        $ledgerOut = @(& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'scripts\release-ledger.ps1') build -Package cyrflip -Kind test -Version $version -Artifact 'bin/SingleFile/CyrFlip.exe' 2>&1)
        if ($LASTEXITCODE -eq 0) { Write-Host "  release ledger: test build $version recorded (dev/releases/)" }
        else { Write-Host "  release ledger: not recorded (exit $LASTEXITCODE): $($ledgerOut | Select-Object -Last 1)" -ForegroundColor Yellow }
    } catch {
        Write-Host "  release ledger: not recorded ($($_.Exception.Message))" -ForegroundColor Yellow
    } finally {
        $global:LASTEXITCODE = $savedExit
    }
}
Write-BuildLedger

# Optional commit of the сборка. Always carries [skip ci] so the push to main does not
# spend GitHub minutes re-building what we just built+tested locally.
if ($Commit) {
    $msg = $Message
    if ($msg -notmatch '\[skip ci\]') { $msg = "$msg [skip ci]" }
    Write-Host "Committing build.." -ForegroundColor Cyan
    git add -A
    if ($LASTEXITCODE -ne 0) {
        $buildFails.Add("git add failed (exit $LASTEXITCODE).")
    }
    else {
        git commit -m $msg
        $committed = $LASTEXITCODE -eq 0
        if (-not $committed) {
            # "Nothing to commit" is not a failure of the сборка - the build (and, with -Tests, the tests) already passed.
            # Say so and carry on; anything else is a real git problem and still stops the script.
            if (@(git status --porcelain).Count -eq 0) {
                Write-Host 'Nothing to commit - the tree was already clean.' -ForegroundColor DarkGray
            }
            else { $buildFails.Add("git commit failed (exit $LASTEXITCODE).") }
        }
        else { Write-Host "Committed: $msg" -ForegroundColor Green }
        if ($Push -and $committed -and $buildFails.Count -eq 0) {
            Write-Host "Pushing.." -ForegroundColor Cyan
            git push
            if ($LASTEXITCODE -ne 0) { $buildFails.Add("git push failed (exit $LASTEXITCODE).") }
            else { Write-Host "Pushed (CI skipped via [skip ci] - no GitHub minutes spent)." -ForegroundColor Green }
        }
    }
}

Complete-BuildVerdict -Subject "build $version" -Fails $buildFails -Unverified $buildUnverified -Advisories $buildAdvisories

