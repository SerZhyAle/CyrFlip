<#
.SYNOPSIS
    Stages the carried x64 filedo.exe engine into a CyrFlip x64 package payload (CYRFLP-0262, canon "Carried FileDO").

.DESCRIPTION
    Resolves the current stable SerZhyAle/FileDO release (or a local build/archive when requested), enforces the
    minimum FileDO version floor (accepts v2612161400, which predates FILEDO-0397's ensureSiblingRecord writer and
    never creates an install record, or any release newer than 2612161400, which honours filedo.carried per
    SIBLING-INVOCATION 0.3 rule 7 / filedo:FILEDO-0573), verifies SHA-256, extracts filedo.exe + LICENSE +
    THIRD-PARTY-NOTICES.txt, writes the empty filedo.carried marker, probes `filedo.exe commands --json`
    (`families[].operations[]` and each operation's `options`) to verify every verb and option CyrFlip calls, and
    optionally folds FileDO's LICENSE and THIRD-PARTY-NOTICES.txt into the package's THIRD-PARTY-NOTICES.txt.

    Never stages into the net48 x86 maintenance edition (FileDO is x64 Windows 10+).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$NoticesPath,
    [string]$Archive,
    [string]$LocalExe,
    [switch]$AllowLocalBuild,
    [string]$NewerThan = '2612161400'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$RepoRoot = Split-Path -Parent $PSScriptRoot
$fileDoCliPath = Join-Path $PSScriptRoot 'FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoCliPath -PathType Leaf) { . $fileDoCliPath }
function Get-StageFileVersion([string]$File) {
    if (Get-Command Get-FileDoFileVersion -ErrorAction SilentlyContinue) { return (Get-FileDoFileVersion -Path $File).FileVersion }
    return (Get-Item -LiteralPath $File).VersionInfo.FileVersion
}
# Text steps go through the installed FileDO (never the copy being staged); native without it.
function Write-StageText([string]$Path, [string]$Text) {
    if (Get-Command Write-FileDoText -ErrorAction SilentlyContinue) {
        Write-FileDoText -Path $Path -Content $Text
    } else {
        [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
    }
}
$CacheDir = Join-Path $RepoRoot 'temp\filedo'
$NoticeFiles = @('LICENSE', 'THIRD-PARTY-NOTICES.txt')

function Get-StageSha256Upper([string]$Path) {
    if (Get-Command Get-FileDoSha256 -ErrorAction SilentlyContinue) {
        return (Get-FileDoSha256 -Path $Path -Upper)
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

function Copy-StageFile([string]$Source, [string]$Destination) {
    if (Get-Command Copy-FileDoItem -ErrorAction SilentlyContinue) {
        Copy-FileDoItem -Source $Source -Destination $Destination -Replace -Permanent
    } else {
        Copy-Item -LiteralPath $Source -Destination $Destination -Force
    }
}

function Remove-StagePath([string]$Path) {
    if (Get-Command Remove-FileDoItem -ErrorAction SilentlyContinue) {
        Remove-FileDoItem -Path $Path -Permanent -IgnoreErrors
    } else {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Test-StagePaths([string[]]$Paths) {
    $clean = @($Paths | Where-Object { $_ })
    if ($clean.Count -eq 0) { return @{} }
    if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) {
        return (Test-FileDoPaths -Path $clean)
    }
    $map = @{}
    foreach ($p in $clean) {
        $map[$p] = if (Test-Path -LiteralPath $p -PathType Leaf) { 'file' } elseif (Test-Path -LiteralPath $p) { 'dir' } else { 'none' }
    }
    return $map
}

function Test-StageFile([string]$Path) {
    if (-not $Path) { return $false }
    return ((Test-StagePaths -Paths @($Path))[$Path] -eq 'file')
}

function Test-StageAnyPath([string]$Path) {
    if (-not $Path) { return $false }
    return ((Test-StagePaths -Paths @($Path))[$Path] -in @('file', 'dir'))
}

function New-StageDirectory([string]$Path) {
    if (Get-Command New-FileDoDirectory -ErrorAction SilentlyContinue) {
        New-FileDoDirectory -Path $Path -Permanent
    } else {
        New-Item -ItemType Directory -Path $Path -Force | Out-Null
    }
}

function Get-StageFileLength([string]$Path) {
    if ((Get-Command Invoke-FileDoJson -ErrorAction SilentlyContinue) -and
        (Get-Command ConvertTo-FileDoFullPath -ErrorAction SilentlyContinue)) {
        $full = ConvertTo-FileDoFullPath $Path
        $res = Invoke-FileDoJson -Operation 'info' -Arguments @($full, 'info')
        if ($res.Ok -and $res.Json.PSObject.Properties['data'] -and $res.Json.data -and
            $res.Json.data.PSObject.Properties['sizeBytes'] -and $null -ne $res.Json.data.sizeBytes) {
            return [long]$res.Json.data.sizeBytes
        }
    }
    return [long](Get-Item -LiteralPath $Path -ErrorAction Stop).Length
}

# Required FileDO verbs and options checked against `commands --json` -> families[].operations[].
$RequiredOps = [ordered]@{
    copy    = @{ All = @('--json', 'nohist', '--permanent'); Any = @(@('--replace', 'replace')) }
    move    = @{ All = @('--json', 'nohist', '--yes', '--permanent'); Any = @(@('--replace', 'replace')) }
    delete  = @{ All = @('--json', 'nohist', '--yes', '--permanent'); Any = @() }
    archive = @{ All = @('--json', 'nohist', 'to'); Any = @() }
}

$AllowPreRecordRelease = -not $PSBoundParameters.ContainsKey('NewerThan')

function Test-FileDoVersionAllowed([string]$Digits) {
    if (-not $Digits) { return $false }
    if ([long]$Digits -gt [long]$NewerThan) { return $true }
    # v2612161400 predates FILEDO-0397's ensureSiblingRecord writer, so it writes no install record while
    # already supporting FILEDO_STATE_DIR, cliVersion 1.1, --json, and nohist.
    return ($AllowPreRecordRelease -and $Digits -eq '2612161400')
}

function ConvertTo-VersionDigits([string]$VersionText) {
    if (-not $VersionText) { return $null }
    $trimmed = $VersionText.Trim().TrimStart('v', 'V')
    if ($trimmed -match '^(\d{10})$') { return $Matches[1] }
    if ($trimmed -match '^(\d{2})\.(\d{1,2})\.(\d{1,2})\.(\d{1,4})$') {
        $yy = [int]$Matches[1]
        $mm = [int]$Matches[2]
        $dd = [int]$Matches[3]
        $hhmm = [int]$Matches[4]
        return ('{0:D2}{1:D2}{2:D2}{3:D4}' -f $yy, $mm, $dd, $hhmm)
    }
    return $null
}

function Copy-FileIfChanged([string]$Source, [string]$Target, [string]$TargetKind = '') {
    $targetExists = if ($TargetKind) { $TargetKind -eq 'file' } else { Test-StageFile $Target }
    if ($targetExists) {
        $same = $false
        try {
            $same = ((Get-StageFileLength $Target) -eq (Get-StageFileLength $Source)) -and
                ((Get-StageSha256Upper $Target) -eq (Get-StageSha256Upper $Source))
        } catch {
            $same = $false
        }
        if ($same) { return }
    }
    Copy-StageFile -Source $Source -Destination $Target
}

function Merge-FileDoNotices([string]$PackageNoticesPath, [string]$VersionText, [string]$LicenseFile, [string]$ThirdPartyFile) {
    if (-not (Test-StageFile $PackageNoticesPath)) {
        throw "stage-filedo: notices file not found: $PackageNoticesPath"
    }
    $startMarker = '<!-- carried-filedo-notices:start -->'
    $endMarker   = '<!-- carried-filedo-notices:end -->'
    if (Get-Command Read-FileDoFiles -ErrorAction SilentlyContinue) {
        $bytes = Read-FileDoFiles -Path @($LicenseFile, $ThirdPartyFile, $PackageNoticesPath) -As Bytes
        $licenseBody = (ConvertFrom-FileDoBytes -Bytes $bytes[$LicenseFile] -As Raw -Encoding ([Text.Encoding]::UTF8)).Trim()
        $noticesBody = (ConvertFrom-FileDoBytes -Bytes $bytes[$ThirdPartyFile] -As Raw -Encoding ([Text.Encoding]::UTF8)).Trim()
        $packageText = ConvertFrom-FileDoBytes -Bytes $bytes[$PackageNoticesPath] -As Text -Encoding ([Text.Encoding]::UTF8)
    } else {
        $licenseBody = (Get-Content -LiteralPath $LicenseFile -Raw -Encoding utf8).Trim()
        $noticesBody = (Get-Content -LiteralPath $ThirdPartyFile -Raw -Encoding utf8).Trim()
        $packageText = [IO.File]::ReadAllText($PackageNoticesPath, [Text.Encoding]::UTF8)
    }

    $block = @(
        $startMarker
        "## FileDO $VersionText (carried filedo.exe)"
        ''
        'CyrFlip (64-bit Windows packages) carries `filedo\filedo.exe` as a private file-operations helper.'
        'The licence and third-party notices of the staged FileDO release follow verbatim.'
        ''
        "### FileDO $VersionText - LICENSE"
        ''
        $licenseBody
        ''
        "### FileDO $VersionText - THIRD-PARTY-NOTICES.txt"
        ''
        $noticesBody
        $endMarker
    ) -join "`n"

    $existing = $packageText.Replace("`r`n", "`n")
    $pattern = [regex]::Escape($startMarker) + '.*?' + [regex]::Escape($endMarker)
    if ([regex]::IsMatch($existing, $pattern, [Text.RegularExpressions.RegexOptions]::Singleline)) {
        $updated = [regex]::Replace($existing, $pattern, [Text.RegularExpressions.MatchEvaluator]{ param($m) $block }, [Text.RegularExpressions.RegexOptions]::Singleline)
    } else {
        $updated = $existing.TrimEnd() + "`n`n" + $block + "`n"
    }
    Write-StageText $PackageNoticesPath $updated
}

function Test-FileDoManifest([string]$ExePath, [string]$StateDir) {
    $savedState = $env:FILEDO_STATE_DIR
    $savedEncoding = $null
    try {
        $env:FILEDO_STATE_DIR = $StateDir
        try {
            $savedEncoding = [Console]::OutputEncoding
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        } catch {
            $savedEncoding = $null
        }
        $rawLines = @(& $ExePath commands --json 2>&1)
        $exitCode = $LASTEXITCODE
    } finally {
        $env:FILEDO_STATE_DIR = $savedState
        if ($null -ne $savedEncoding) {
            try { [Console]::OutputEncoding = $savedEncoding } catch { }
        }
    }

    $text = ($rawLines | ForEach-Object { "$_" }) -join "`n"
    if ($exitCode -ne 0 -or -not $text.Trim()) {
        throw "stage-filedo: '$ExePath commands --json' failed (exit $exitCode): $($text.Trim())"
    }
    $manifest = $text.Trim() | ConvertFrom-Json
    if (-not $manifest.PSObject.Properties['families']) {
        throw "stage-filedo: '$ExePath commands --json' has no families[] array."
    }

    $ops = @{}
    foreach ($fam in @($manifest.families)) {
        foreach ($op in @($fam.operations)) {
            if (-not $op.name) { continue }
            $name = ([string]$op.name).ToLowerInvariant()
            if (-not $ops.ContainsKey($name)) {
                $ops[$name] = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            }
            foreach ($opt in @($op.options)) {
                if ($opt) { [void]$ops[$name].Add([string]$opt) }
            }
        }
    }

    $missing = [System.Collections.Generic.List[string]]::new()
    foreach ($verb in $RequiredOps.Keys) {
        if (-not $ops.ContainsKey($verb)) {
            $missing.Add("verb '$verb' missing from families[].operations[]")
            continue
        }
        $optSet = $ops[$verb]
        foreach ($req in $RequiredOps[$verb].All) {
            if (-not $optSet.Contains($req)) {
                $missing.Add("verb '$verb' missing option '$req'")
            }
        }
        foreach ($anyGroup in $RequiredOps[$verb].Any) {
            $matched = $false
            foreach ($candidate in $anyGroup) {
                if ($optSet.Contains($candidate)) { $matched = $true; break }
            }
            if (-not $matched) {
                $missing.Add("verb '$verb' missing one of options [$($anyGroup -join '|')]")
            }
        }
    }

    if ($missing.Count -gt 0) {
        throw ("stage-filedo: FileDO manifest failed capability check: " + ($missing -join '; '))
    }

    return [string]$manifest.cliVersion
}

# --- 1. Resolve source (local exe, local archive, or latest stable GitHub release) ---------------
$resolvedLocalExe = $null
if ($LocalExe) {
    if (-not (Test-StageFile $LocalExe)) {
        throw "stage-filedo: -LocalExe does not exist: $LocalExe"
    }
    $resolvedLocalExe = (Resolve-Path -LiteralPath $LocalExe).Path
} elseif ($AllowLocalBuild -and -not $Archive) {
    $candidates = [System.Collections.Generic.List[string]]::new()
    if ($env:CYRFLIP_FILEDO_STAGE_EXE) { $candidates.Add($env:CYRFLIP_FILEDO_STAGE_EXE) }
    $fileDoRepo = if ($env:CYRFLIP_FILEDO_REPO) { $env:CYRFLIP_FILEDO_REPO } else { Join-Path (Split-Path -Parent $RepoRoot) 'FileDo' }
    $candidates.Add((Join-Path $fileDoRepo 'exe_to_download\filedo.exe'))
    $candidates.Add((Join-Path $fileDoRepo 'dist\bin\filedo.exe'))
    $candidates.Add('C:\GD\tc\SZA\_APP\filedo.exe')
    $candidateState = Test-StagePaths -Paths @($candidates)
    foreach ($c in $candidates) {
        if ($c -and $candidateState[$c] -eq 'file') {
            $digits = ConvertTo-VersionDigits (Get-StageFileVersion $c)
            if (Test-FileDoVersionAllowed $digits) {
                $resolvedLocalExe = (Resolve-Path -LiteralPath $c).Path
                break
            }
        }
    }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('cyrflip-stage-filedo-' + [Guid]::NewGuid().ToString('N'))
New-StageDirectory $work

try {
    $versionDigits = $null
    $origin = $null
    $archiveSha = $null
    $archiveName = $null

    if ($resolvedLocalExe) {
        $rawVer = Get-StageFileVersion $resolvedLocalExe
        $versionDigits = ConvertTo-VersionDigits $rawVer
        if (-not $versionDigits) {
            throw "stage-filedo: cannot parse 10-digit FileDO version from '$resolvedLocalExe' (FileVersion='$rawVer')."
        }
        if (-not (Test-FileDoVersionAllowed $versionDigits)) {
            throw "stage-filedo: FileDO $versionDigits is below the supported floor (requires 2612161400 pre-record release or newer than $NewerThan)."
        }

        Copy-StageFile -Source $resolvedLocalExe -Destination (Join-Path $work 'filedo.exe')
        $exeDir = Split-Path -Parent $resolvedLocalExe
        $fileDoRepo = if ($env:CYRFLIP_FILEDO_REPO) { $env:CYRFLIP_FILEDO_REPO } else { Join-Path (Split-Path -Parent $RepoRoot) 'FileDo' }
        $searchRoots = @($exeDir, (Split-Path -Parent $exeDir), $fileDoRepo) | Where-Object { $_ } | Select-Object -Unique
        $noticeCandidates = @(foreach ($nf in $NoticeFiles) { foreach ($r in $searchRoots) { Join-Path $r $nf } })
        $noticeState = Test-StagePaths -Paths $noticeCandidates
        foreach ($nf in $NoticeFiles) {
            $found = $null
            foreach ($r in $searchRoots) {
                $cand = Join-Path $r $nf
                if ($noticeState[$cand] -eq 'file') { $found = $cand; break }
            }
            if (-not $found) {
                throw "stage-filedo: missing $nf for local FileDO '$resolvedLocalExe' (searched: $($searchRoots -join ', '))."
            }
            Copy-StageFile -Source $found -Destination (Join-Path $work $nf)
        }
        $origin = 'local-build'
    } else {
        if (-not $Archive) {
            $headers = @{ 'User-Agent' = 'CyrFlip-Stage-FileDO'; Accept = 'application/vnd.github+json' }
            if ($env:GITHUB_TOKEN) { $headers.Authorization = "Bearer $env:GITHUB_TOKEN" }
            $release = Invoke-RestMethod -Uri 'https://api.github.com/repos/SerZhyAle/FileDO/releases/latest' -Headers $headers
            if ($release.draft -or $release.prerelease -or $release.tag_name -notmatch '^v(\d{10})$') {
                throw "stage-filedo: latest FileDO release '$($release.tag_name)' is not a stable v<10-digit> release."
            }
            $tagDigits = $Matches[1]
            if (-not (Test-FileDoVersionAllowed $tagDigits)) {
                throw "stage-filedo: latest FileDO release $tagDigits is below the supported floor (requires 2612161400 pre-record release or newer than $NewerThan)."
            }
            $zipName = "FileDO-$tagDigits-windows-x64.zip"
            $asset = @($release.assets | Where-Object { $_.name -ceq $zipName })
            $sumAsset = @($release.assets | Where-Object { $_.name -ceq "$zipName.sha256" })
            if ($asset.Count -ne 1 -or $sumAsset.Count -ne 1) {
                throw "stage-filedo: release $($release.tag_name) is missing $zipName or $zipName.sha256."
            }
            New-StageDirectory $CacheDir
            $Archive = Join-Path $CacheDir $zipName
            Invoke-WebRequest -Uri $sumAsset[0].browser_download_url -OutFile "$Archive.sha256"
            if (-not (Test-StageFile $Archive)) {
                Invoke-WebRequest -Uri $asset[0].browser_download_url -OutFile $Archive
            }
            $origin = 'github-release'
        } else {
            if (-not (Test-StageFile $Archive)) {
                throw "stage-filedo: -Archive does not exist: $Archive"
            }
            $origin = 'local-archive'
        }

        $archiveName = Split-Path -Leaf $Archive
        if ($archiveName -notmatch '^FileDO-(\d{10})-windows-x64\.zip$') {
            throw "stage-filedo: unexpected archive name '$archiveName' (expected FileDO-<10-digit>-windows-x64.zip)."
        }
        $versionDigits = $Matches[1]
        if (-not (Test-FileDoVersionAllowed $versionDigits)) {
            throw "stage-filedo: FileDO $versionDigits is below the supported floor (requires 2612161400 pre-record release or newer than $NewerThan)."
        }

        $shaFile = "$Archive.sha256"
        if (-not (Test-StageFile $shaFile)) {
            throw "stage-filedo: checksum file missing beside archive: $shaFile"
        }
        $shaText = if (Get-Command Read-FileDoFiles -ErrorAction SilentlyContinue) {
            (Read-FileDoFiles -Path $shaFile -As Raw -Encoding ([Text.Encoding]::Default))[$shaFile]
        } else {
            Get-Content -LiteralPath $shaFile -Raw
        }
        $wantSha = ($shaText.Trim() -split '\s+')[0]
        if ($wantSha -notmatch '^[a-fA-F0-9]{64}$') {
            throw "stage-filedo: invalid SHA-256 in $shaFile."
        }
        $gotSha = Get-StageSha256Upper $Archive
        if ($gotSha -ine $wantSha) {
            if ($origin -eq 'github-release') { Remove-StagePath $Archive }
            throw "stage-filedo: SHA-256 mismatch for $archiveName (expected $wantSha, got $gotSha)."
        }
        $archiveSha = $gotSha.ToLowerInvariant()

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Archive).Path)
        try {
            foreach ($member in @('filedo.exe') + $NoticeFiles) {
                $matches = @($zip.Entries | Where-Object { $_.Name -ceq $member })
                if ($matches.Count -ne 1) {
                    throw "stage-filedo: expected exactly one '$member' in $archiveName (found $($matches.Count))."
                }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($matches[0], (Join-Path $work $member), $true)
            }
        } finally {
            $zip.Dispose()
        }
    }

    # --- 2. Mark private copy + verify commands --json (families[].operations[]) -----------------
    $stagedExe = Join-Path $work 'filedo.exe'
    $carriedMarker = Join-Path $work 'filedo.carried'
    Write-StageText $carriedMarker "Private copy carried by CyrFlip (SIBLING-INVOCATION 0.3 rule 7).`n"

    $probeState = Join-Path $work 'probe-state'
    New-StageDirectory $probeState
    $cliVersion = Test-FileDoManifest -ExePath $stagedExe -StateDir $probeState

    $binarySha = (Get-StageSha256Upper $stagedExe).ToLowerInvariant()

    # --- 3. Write destination payload + fold notices --------------------------------------------
    New-StageDirectory $Destination
    $payloadNames = @('filedo.exe', 'filedo.carried') + $NoticeFiles
    $targetState = Test-StagePaths -Paths @($payloadNames | ForEach-Object { Join-Path $Destination $_ })
    foreach ($name in $payloadNames) {
        $target = Join-Path $Destination $name
        Copy-FileIfChanged -Source (Join-Path $work $name) -Target $target -TargetKind ([string]$targetState[$target])
    }

    $versionRecord = @(
        "version=$versionDigits"
        "cliVersion=$cliVersion"
        "origin=$origin"
        "binarySha256=$binarySha"
    )
    if ($archiveSha) {
        $versionRecord += "archive=$archiveName"
        $versionRecord += "archiveSha256=$archiveSha"
    }
    Write-StageText (Join-Path $Destination 'filedo-version.txt') (($versionRecord -join "`n") + "`n")

    if ($NoticesPath) {
        Merge-FileDoNotices -PackageNoticesPath $NoticesPath -VersionText $versionDigits `
            -LicenseFile (Join-Path $work 'LICENSE') -ThirdPartyFile (Join-Path $work 'THIRD-PARTY-NOTICES.txt')
    }

    Write-Host "stage-filedo: staged FileDO $versionDigits (cliVersion=$cliVersion, origin=$origin, sha256=$binarySha) -> $Destination"
} finally {
    if (Test-StageAnyPath $work) {
        Remove-StagePath $work
    }
}
exit 0
