<#
.SYNOPSIS
    Fast static guard proving CyrFlip consumes Sza.UiKit as a pinned versioned NuGet
    package from the repo-local feed, never via source reference, and keeps net48 x86 clean
    (ticket CYRFLP-0164, Q157-1..Q157-4).

.NOTES
    Exit codes (CHECK-VERDICT):
      0 - PASS
      1 - FAIL
      2 - COULD NOT VERIFY (missing required input)
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [int]$Limit = 30
)

$ErrorActionPreference = 'Stop'
$ScriptDir = $PSScriptRoot
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $ScriptDir) }
$Root = [IO.Path]::GetFullPath($Root)

Import-Module (Join-Path $ScriptDir 'CheckVerdict.psm1') -Force
$fileDoHelper = Join-Path (Split-Path -Parent $ScriptDir) 'FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoHelper -PathType Leaf) { . $fileDoHelper }
Set-CheckSubject 'uikit-consumption'

$required = @(
    'src\CyrFlip.Modern\CyrFlip.Modern.csproj',
    'src\CyrFlip\CyrFlip.csproj',
    'nuget.config',
    '.gitignore',
    'CyrFlip.sln',
    'build.ps1',
    'release.ps1',
    '.github\workflows\release.yml',
    'publishing\msix\build-msix.ps1',
    'publishing\winget\SerZhyAle.CyrFlip.installer.yaml'
)

function Get-UiKitPathKinds([string[]]$Paths) {
    if ($Paths.Count -eq 0) { return @{} }
    if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) {
        return (Test-FileDoPaths -Path $Paths)
    }
    $map = @{}
    foreach ($p in $Paths) {
        $map[$p] = if (Test-Path -LiteralPath $p -PathType Leaf) { 'file' } elseif (Test-Path -LiteralPath $p) { 'dir' } else { 'none' }
    }
    return $map
}

function Get-UiKitFileSize([string]$Path) {
    if (Get-Command Invoke-FileDoJson -ErrorAction SilentlyContinue) {
        $infoRes = Invoke-FileDoJson -Operation 'info' -Arguments @($Path, 'info') -Step 'file-size'
        if ($infoRes.Ok -and $infoRes.Json.data -and $infoRes.Json.data.PSObject.Properties['sizeBytes'] -and $null -ne $infoRes.Json.data.sizeBytes) {
            return [long]$infoRes.Json.data.sizeBytes
        }
    }
    return [long](Get-Item -LiteralPath $Path).Length
}

function Read-UiKitFiles([string[]]$Paths, [ValidateSet('Text', 'Bytes')][string]$As = 'Text') {
    if ($Paths.Count -eq 0) { return @{} }
    if (Get-Command Read-FileDoFiles -ErrorAction SilentlyContinue) {
        return (Read-FileDoFiles -Path $Paths -As $As)
    }
    $map = @{}
    foreach ($p in $Paths) {
        $map[$p] = if ($As -eq 'Bytes') { , [IO.File]::ReadAllBytes($p) } else { [IO.File]::ReadAllText($p) }
    }
    return $map
}

function Split-UiKitLines([string]$Text) {
    $lines = [Collections.Generic.List[string]]::new()
    $reader = [IO.StringReader]::new($Text)
    try {
        while ($null -ne ($line = $reader.ReadLine())) { $lines.Add($line) }
    } finally {
        $reader.Dispose()
    }
    return , $lines.ToArray()
}

$glyphIdsRel = 'scripts/IconGen/glyph-ids.txt'
$glyphIdsPath = [IO.Path]::GetFullPath((Join-Path $Root 'scripts\IconGen\glyph-ids.txt'))
$reqPaths = @($required | ForEach-Object { [IO.Path]::GetFullPath((Join-Path $Root $_)) })
$pathKinds = Get-UiKitPathKinds -Paths (@($reqPaths) + $glyphIdsPath)

foreach ($rel in $required) {
    $full = [IO.Path]::GetFullPath((Join-Path $Root $rel))
    if ($pathKinds[$full] -ne 'file') {
        Add-CheckFinding -Severity notverified -Name "missing-$rel" -Reason "Required input missing: $rel"
        Complete-Check
    }
}

$modernRel = 'src/CyrFlip.Modern/CyrFlip.Modern.csproj'
$legacyRel = 'src/CyrFlip/CyrFlip.csproj'
$modernPath = [IO.Path]::GetFullPath((Join-Path $Root 'src\CyrFlip.Modern\CyrFlip.Modern.csproj'))
$legacyPath = [IO.Path]::GetFullPath((Join-Path $Root 'src\CyrFlip\CyrFlip.csproj'))
$nugetPath  = [IO.Path]::GetFullPath((Join-Path $Root 'nuget.config'))
$ignorePath = [IO.Path]::GetFullPath((Join-Path $Root '.gitignore'))
$ymlPath    = [IO.Path]::GetFullPath((Join-Path $Root '.github\workflows\release.yml'))
$msixPath   = [IO.Path]::GetFullPath((Join-Path $Root 'publishing\msix\build-msix.ps1'))
$wingetPath = [IO.Path]::GetFullPath((Join-Path $Root 'publishing\winget\SerZhyAle.CyrFlip.installer.yaml'))

$initialReadPaths = @($modernPath, $legacyPath, $nugetPath, $ignorePath, $ymlPath, $msixPath, $wingetPath)
if ($pathKinds[$glyphIdsPath] -eq 'file') { $initialReadPaths += $glyphIdsPath }
$initialTexts = Read-UiKitFiles -Paths $initialReadPaths -As Text

$modernText  = $initialTexts[$modernPath]
$legacyText  = $initialTexts[$legacyPath]
$nugetText   = $initialTexts[$nugetPath]
$ignoreLines = Split-UiKitLines -Text $initialTexts[$ignorePath]
$ymlText     = $initialTexts[$ymlPath]
$msixText    = $initialTexts[$msixPath]
$wingetText  = $initialTexts[$wingetPath]

# --- 1. Modern project contract -----------------------------------------------------------------
if ($modernText -notmatch '<TargetFramework>\s*net10\.0-windows\s*</TargetFramework>') {
    Add-CheckFinding -Severity fail -Name 'modern-tfm' -Reason "${modernRel}: TargetFramework must be net10.0-windows"
}
if ($modernText -notmatch '<PlatformTarget>\s*x64\s*</PlatformTarget>') {
    Add-CheckFinding -Severity fail -Name 'modern-arch' -Reason "${modernRel}: PlatformTarget must be x64"
}
if ($modernText -notmatch '<AssemblyName>\s*CyrFlip\s*</AssemblyName>') {
    Add-CheckFinding -Severity fail -Name 'modern-assembly' -Reason "${modernRel}: AssemblyName must stay CyrFlip"
}
if ($modernText -notmatch '<UseWPF>\s*true\s*</UseWPF>') {
    Add-CheckFinding -Severity fail -Name 'modern-wpf' -Reason "${modernRel}: UseWPF must be true"
}
if ($modernText -notmatch '<SelfContained>\s*true\s*</SelfContained>' -or $modernText -notmatch '<PublishSingleFile>\s*true\s*</PublishSingleFile>') {
    Add-CheckFinding -Severity fail -Name 'modern-publish' -Reason "${modernRel}: win-x64 publish must set SelfContained=true and PublishSingleFile=true"
}
if ($modernText -notmatch '<Nullable>\s*enable\s*</Nullable>' -or $modernText -notmatch '<WarningsAsErrors>') {
    Add-CheckFinding -Severity fail -Name 'modern-strictness' -Reason "${modernRel}: Nullable=enable and WarningsAsErrors must be preserved"
}

$nupkgPath = $null
$nupkgIsFile = $false
$nupkgSize = -1L
$pkgMatch = [regex]::Match($modernText, '<PackageReference\s+Include="Sza\.UiKit"\s+Version="([^"]+)"')
if (-not $pkgMatch.Success) {
    Add-CheckFinding -Severity fail -Name 'modern-uikit-ref' -Reason "${modernRel}: missing PackageReference Include=`"Sza.UiKit`" Version=`"...`""
} else {
    $kitVersion = $pkgMatch.Groups[1].Value.Trim()
    if ($kitVersion -match '[\*\[\]\(\),]' -or $kitVersion -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') {
        Add-CheckFinding -Severity fail -Name 'modern-uikit-pin' -Reason "${modernRel}: Sza.UiKit version '$kitVersion' must be pinned to a concrete version"
    } else {
        $nupkgPath = [IO.Path]::GetFullPath((Join-Path $Root "packages\uikit\Sza.UiKit.$kitVersion.nupkg"))
        $sidecarPath = "$nupkgPath.sha256"
        $nupkgKinds = Get-UiKitPathKinds -Paths @($nupkgPath, $sidecarPath)
        $pathKinds[$nupkgPath] = $nupkgKinds[$nupkgPath]
        $pathKinds[$sidecarPath] = $nupkgKinds[$sidecarPath]
        $nupkgIsFile = ($pathKinds[$nupkgPath] -eq 'file')
        if (-not $nupkgIsFile) {
            Add-CheckFinding -Severity fail -Name 'missing-nupkg' -Reason "Repo-local feed package missing: packages/uikit/Sza.UiKit.$kitVersion.nupkg"
        } else {
            $nupkgSize = Get-UiKitFileSize -Path $nupkgPath
            if ($nupkgSize -le 0) {
                Add-CheckFinding -Severity fail -Name 'empty-nupkg' -Reason "Repo-local feed package is empty: packages/uikit/Sza.UiKit.$kitVersion.nupkg"
            } elseif ($pathKinds[$sidecarPath] -ne 'file') {
                Add-CheckFinding -Severity fail -Name 'missing-nupkg-sha256' -Reason "Repo-local feed sidecar missing: packages/uikit/Sza.UiKit.$kitVersion.nupkg.sha256"
            } else {
                $sidecarText = (Read-UiKitFiles -Paths @($sidecarPath) -As Text)[$sidecarPath]
                $firstLine = @(Split-UiKitLines -Text $sidecarText | Where-Object { $_.Trim() -ne '' }) | Select-Object -First 1
                $shaMatch = if ($firstLine) { [regex]::Match($firstLine, '^\s*([0-9A-Fa-f]{64})(?:\s+\*?(.+?))?\s*$') } else { [Text.RegularExpressions.Match]::Empty }
                if (-not $shaMatch.Success) {
                    Add-CheckFinding -Severity fail -Name 'invalid-nupkg-sha256' -Reason "Repo-local feed sidecar has invalid SHA-256 format: packages/uikit/Sza.UiKit.$kitVersion.nupkg.sha256"
                } else {
                    $expectedHash = $shaMatch.Groups[1].Value.ToLowerInvariant()
                    $listedName = $shaMatch.Groups[2].Value.Trim()
                    $expectedName = "Sza.UiKit.$kitVersion.nupkg"
                    if ($listedName -and -not [string]::Equals($listedName, $expectedName, [StringComparison]::OrdinalIgnoreCase)) {
                        Add-CheckFinding -Severity fail -Name 'sidecar-name-nupkg-sha256' -Reason "packages/uikit/$expectedName.sha256 names '$listedName' instead of '$expectedName'"
                    }
                    $actualHash = if (Get-Command Get-FileDoSha256 -ErrorAction SilentlyContinue) {
                        (Get-FileDoSha256 -Path $nupkgPath).ToLowerInvariant()
                    } else {
                        (Get-FileHash -LiteralPath $nupkgPath -Algorithm SHA256).Hash.ToLowerInvariant()
                    }
                    if ($actualHash -cne $expectedHash) {
                        Add-CheckFinding -Severity fail -Name 'mismatch-nupkg-sha256' -Reason "SHA-256 mismatch for packages/uikit/${expectedName}: expected $expectedHash, actual $actualHash"
                    }
                }
            }
        }
        $uikitFeedDir = [IO.Path]::GetFullPath((Join-Path $Root 'packages\uikit'))
        $uikitFeedKind = (Get-UiKitPathKinds -Paths @($uikitFeedDir))[$uikitFeedDir]
        if ($uikitFeedKind -eq 'dir') {
            $feedNupkgs = if (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) {
                @(Get-FileDoList -Path $uikitFeedDir -Name '*.nupkg' -Type file | ForEach-Object { [IO.Path]::GetFileName([string]$_.path) })
            } else {
                @(Get-ChildItem -LiteralPath $uikitFeedDir -Filter '*.nupkg' -File | ForEach-Object { $_.Name })
            }
            $byLib = @{}
            foreach ($pkgFile in $feedNupkgs) {
                if (-not $pkgFile) { continue }
                $libId = [regex]::Replace($pkgFile, '\.\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?\.nupkg$', '', 'IgnoreCase')
                if (-not $byLib.ContainsKey($libId)) { $byLib[$libId] = [Collections.Generic.List[string]]::new() }
                $byLib[$libId].Add($pkgFile)
            }
            foreach ($entry in $byLib.GetEnumerator()) {
                if ($entry.Value.Count -gt 1) {
                    Add-CheckFinding -Severity fail -Name "multiple-nupkg-$($entry.Key)" -Reason "packages/uikit/ holds $($entry.Value.Count) packages for '$($entry.Key)' ($($entry.Value -join ', ')); keep exactly one .nupkg per library"
                }
            }
        }
    }
}

if ([regex]::IsMatch($modernText, '<ProjectReference\s+Include="[^"]*(?:Sza\.UiKit|FastMediaSorter_Lite)', 'IgnoreCase')) {
    Add-CheckFinding -Severity fail -Name 'modern-project-ref' -Reason "${modernRel}: ProjectReference to Sza.UiKit or FastMediaSorter_Lite is forbidden"
}

# --- 2. Repo-local NuGet feed registration and .gitignore exception -----------------------------
if ($nugetText -notmatch 'value="packages[/\\]uikit"') {
    Add-CheckFinding -Severity fail -Name 'nuget-feed' -Reason 'nuget.config: local feed packages\uikit is not registered'
}
if ([regex]::IsMatch($nugetText, '(?s)<packageSources[^>]*>\s*<clear\s*/?>')) {
    Add-CheckFinding -Severity fail -Name 'nuget-clear' -Reason 'nuget.config: <clear/> inside packageSources is forbidden (must stay additive)'
}

$hasFeedException = @($ignoreLines | Where-Object { $_.Trim() -eq '!packages/uikit/*.nupkg' }).Count -gt 0
if (-not $hasFeedException) {
    Add-CheckFinding -Severity fail -Name 'gitignore-nupkg' -Reason '.gitignore: missing explicit !packages/uikit/*.nupkg exception for the repo-local feed'
}
$hasShaException = @($ignoreLines | Where-Object { $_.Trim() -eq '!packages/uikit/*.sha256' }).Count -gt 0
if (-not $hasShaException) {
    Add-CheckFinding -Severity fail -Name 'gitignore-sha256' -Reason '.gitignore: missing explicit !packages/uikit/*.sha256 exception for the repo-local feed'
}

# --- 3. Legacy net48 x86 edition stays kit-free -------------------------------------------------
if ($legacyText -notmatch '<TargetFramework>\s*net48\s*</TargetFramework>') {
    Add-CheckFinding -Severity fail -Name 'legacy-tfm' -Reason "${legacyRel}: TargetFramework must remain net48"
}
if ($legacyText -notmatch '<PlatformTarget>\s*x86\s*</PlatformTarget>') {
    Add-CheckFinding -Severity fail -Name 'legacy-arch' -Reason "${legacyRel}: PlatformTarget must be x86"
}
if ($legacyText -notmatch '<AssemblyName>\s*CyrFlip_x86\s*</AssemblyName>') {
    Add-CheckFinding -Severity fail -Name 'legacy-assembly' -Reason "${legacyRel}: AssemblyName must be CyrFlip_x86"
}
$legacyUiKitHits = [regex]::Matches($legacyText, 'uikit', 'IgnoreCase').Count
if ($legacyUiKitHits -gt 0) {
    Add-CheckFinding -Severity fail -Name 'legacy-uikit-leak' -Reason "${legacyRel}: found $legacyUiKitHits case-insensitive 'uikit' match(es); net48 x86 must hold zero kit references"
}

# --- 4. Fork scan across all .csproj / .sln files -----------------------------------------------
$prunedDirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($d in @('bin', 'obj', '.git', 'packages', 'node_modules', 'TestResults', 'temp', 'dist', 'stage', '.vs')) {
    [void]$prunedDirs.Add($d)
}

$projectFiles = [Collections.Generic.List[string]]::new()
if (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) {
    foreach ($pat in @('*.csproj', '*.vbproj', '*.sln')) {
        foreach ($item in @(Get-FileDoList -Path $Root -Name $pat -Type file -Recurse -Force)) {
            $relSegs = ([string]$item.path).Replace('\', '/').Split('/')
            $pruned = $false
            for ($i = 0; $i -lt ($relSegs.Length - 1); $i++) {
                if ($prunedDirs.Contains($relSegs[$i])) { $pruned = $true; break }
            }
            if (-not $pruned) { $projectFiles.Add([string]$item.fullPath) }
        }
    }
} else {
    $stack = [Collections.Generic.Stack[string]]::new()
    $stack.Push($Root)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        $di = [IO.DirectoryInfo]::new($dir)
        foreach ($entry in $di.EnumerateFileSystemInfos()) {
            $attrs = $entry.Attributes
            if (($attrs -band [IO.FileAttributes]::Directory) -ne 0) {
                if (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) { continue }
                if ($prunedDirs.Contains($entry.Name)) { continue }
                $stack.Push($entry.FullName)
            } else {
                $ext = $entry.Extension
                if ($ext -ieq '.csproj' -or $ext -ieq '.vbproj' -or $ext -ieq '.sln') {
                    $projectFiles.Add($entry.FullName)
                }
            }
        }
    }
}

$projectTexts = if ($projectFiles.Count -gt 0) { Read-UiKitFiles -Paths $projectFiles.ToArray() -As Text } else { @{} }
$scannedProjects = 0
foreach ($projFull in $projectFiles) {
    $scannedProjects++
    $rel = $projFull.Substring($Root.Length + 1).Replace('\', '/')
    $content = $projectTexts[$projFull]
    if ([regex]::IsMatch($content, 'Sza\.UiKit\.(?:vb|cs)proj|FastMediaSorter_Lite', 'IgnoreCase')) {
        Add-CheckFinding -Severity fail -Name "fork-$rel" -Reason "${rel}: references upstream Sza.UiKit source project or FastMediaSorter_Lite"
    }
}

# --- 5. Every glyph the kit draws by itself is vendored -----------------------------------------
# KitGlyph draws nothing, silently, for an id the host cannot give it: without nav.dropdown every drop-down
# list lost its arrow and every collapsible group its state triangle. So the ids are read out of the pinned
# assembly itself (VB literals are UTF-16, template strings UTF-8) and held to the vendored list.
$kitGlyphExceptions = @{
    'action.redo'      = 'only a name in the list of glyphs the kit mirrors right-to-left; the kit never asks for it'
    'app.about'        = 'a PRODUCT-IDENTITY manifest slot name, not a mono glyph'
    'content.document' = 'fallback picture of a tile list (Kit.TilePlaceholderGlyph), which CyrFlip does not use; also bundled in Sza.UiKit uikit-glyphs.json'
    'nav.go-to'        = 'only a name in the list of glyphs the kit mirrors right-to-left; the kit never asks for it'
    'nav.file'         = 'fallback picture of a tile list, which CyrFlip does not use; ICON-SET has no such record'
    'nav.folder'       = 'fallback picture of a picker place, which CyrFlip does not use; ICON-SET has no such record'
    'status.ink'       = 'a palette role, not a glyph'
}

function Read-UiKitEmbeddedGlyphCatalog([byte[]]$Bytes) {
    $packIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $found = $false
    $scanBytes = $Bytes
    $peStream = [IO.MemoryStream]::new($Bytes)
    $peReader = [System.Reflection.PortableExecutable.PEReader]::new($peStream)
    try {
        $resDir = $peReader.PEHeaders.CorHeader.ResourcesDirectory
        if ($resDir.Size -gt 0) {
            $mdReader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($peReader)
            $secIdx = $peReader.PEHeaders.GetContainingSectionIndex($resDir.RelativeVirtualAddress)
            $secHeader = $peReader.PEHeaders.SectionHeaders[$secIdx]
            $resFileOffset = $secHeader.PointerToRawData + ($resDir.RelativeVirtualAddress - $secHeader.VirtualAddress)
            foreach ($handle in $mdReader.ManifestResources) {
                $mr = $mdReader.GetManifestResource($handle)
                if ($mr.Implementation.IsNil -and $mdReader.GetString($mr.Name) -eq 'Sza.UiKit.uikit-glyphs.json') {
                    $found = $true
                    $off = [int]$mr.Offset
                    $lenPos = $resFileOffset + $off
                    if ($lenPos -ge 0 -and ($lenPos + 4) -le $Bytes.Length) {
                        $len = [BitConverter]::ToInt32($Bytes, $lenPos)
                        $dataStart = $lenPos + 4
                        if ($len -gt 0 -and ($dataStart + $len) -le $Bytes.Length) {
                            $jsonText = [Text.Encoding]::UTF8.GetString($Bytes, $dataStart, $len)
                            $parsed = $jsonText | ConvertFrom-Json
                            if ($parsed -and $parsed.PSObject.Properties['glyphs'] -and $parsed.glyphs) {
                                foreach ($prop in $parsed.glyphs.PSObject.Properties) {
                                    [void]$packIds.Add([string]$prop.Name)
                                }
                            }
                            $scanBytes = [byte[]]$Bytes.Clone()
                            [Array]::Clear($scanBytes, $dataStart, $len)
                        }
                    }
                    break
                }
            }
        }
    } finally {
        $peReader.Dispose()
        $peStream.Dispose()
    }
    return @{ Found = $found; ScanBytes = $scanBytes; PackIds = $packIds }
}

if ($pathKinds[$glyphIdsPath] -ne 'file') {
    Add-CheckFinding -Severity notverified -Name 'missing-glyph-ids' -Reason "Required input missing: $glyphIdsRel"
} elseif ($nupkgPath -and $nupkgIsFile -and $nupkgSize -gt 0) {
    $vendored = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in (Split-UiKitLines -Text $initialTexts[$glyphIdsPath])) {
        $id = ($line -replace '#.*$', '').Trim()
        if ($id) { [void]$vendored.Add($id) }
    }
    $kitGlyphPack = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)

    # Each kit assembly with an id it is known to ask for: a scan that does not find it has read nothing,
    # and its silence is not a pass.
    $scanned = [Collections.Generic.List[object]]::new()
    $scanned.Add(@{ Name = 'Sza.UiKit'; Version = $kitVersion; Feed = 'uikit'; Canary = 'nav.dropdown' })
    $scheduledMatch = [regex]::Match($modernText, '<PackageReference\s+Include="Sza\.ScheduledKit"\s+Version="([^"]+)"')
    if ($scheduledMatch.Success) {
        $scanned.Add(@{ Name = 'Sza.ScheduledKit'; Version = $scheduledMatch.Groups[1].Value.Trim(); Feed = 'scheduledkit'; Canary = 'app.schedule' })
    }

    $idPattern = '(?<![A-Za-z0-9._-])(?:action|app|content|feature|media|nav|source|status|system|tool|view)\.[a-z][a-z0-9]*(?:-{1,2}[a-z0-9]+)*(?![A-Za-z0-9._-])'
    foreach ($kit in $scanned) {
        $packageRel = "packages/$($kit.Feed)/$($kit.Name).$($kit.Version).nupkg"
        $packagePath = [IO.Path]::GetFullPath((Join-Path $Root $packageRel))
        if (-not $pathKinds.ContainsKey($packagePath)) {
            $extraKinds = Get-UiKitPathKinds -Paths @($packagePath)
            $pathKinds[$packagePath] = $extraKinds[$packagePath]
        }
        $bytes = $null
        if ($pathKinds[$packagePath] -eq 'file') {
            $dllName = "$($kit.Name).dll"
            $dllEntry = @(Get-FileDoArchiveEntries -Path $packagePath) | Where-Object { -not $_.dir -and ($_.path -eq $dllName -or $_.path.EndsWith("/$dllName", [StringComparison]::OrdinalIgnoreCase)) } | Select-Object -First 1
            if ($dllEntry) {
                $tmpDll = Join-Path ([IO.Path]::GetTempPath()) ("cyrflip-uikit-" + [Guid]::NewGuid().ToString('N') + '.dll')
                try {
                    Expand-FileDoArchiveEntry -Path $packagePath -Entry $dllEntry.path -OutFile $tmpDll -Replace -Permanent
                    $bytes = (Read-UiKitFiles -Paths @($tmpDll) -As Bytes)[$tmpDll]
                } finally {
                    Remove-FileDoItem -Path $tmpDll -Permanent -IgnoreErrors
                }
            }
        }

        $scanBytes = $bytes
        if ($bytes -and $kit.Name -eq 'Sza.UiKit') {
            # Exclude the embedded uikit-glyphs.json catalog from raw-byte scanning while recording its ids
            # (KitGlyphPack.Default) for transitive Sza.ScheduledKit glyph checks.
            $catalog = Read-UiKitEmbeddedGlyphCatalog -Bytes $bytes
            $scanBytes = $catalog.ScanBytes
            if ($catalog.Found) {
                if ($catalog.PackIds.Count -eq 0) {
                    Add-CheckFinding -Severity notverified -Name 'kit-glyph-catalog-empty' -Reason "${packageRel}: embedded Sza.UiKit.uikit-glyphs.json contained zero glyph ids"
                } else {
                    foreach ($pidItem in $catalog.PackIds) { [void]$kitGlyphPack.Add($pidItem) }
                }
            }
        }

        $asked = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
        if ($scanBytes) {
            $texts = @(
                [Text.Encoding]::GetEncoding(28591).GetString($scanBytes)
                [Text.Encoding]::Unicode.GetString($scanBytes)
                [Text.Encoding]::Unicode.GetString($scanBytes, 1, $scanBytes.Length - 1)
            )
            foreach ($text in $texts) {
                foreach ($m in [regex]::Matches($text, $idPattern)) { [void]$asked.Add($m.Value) }
            }
        }
        if (-not $asked.Contains($kit.Canary)) {
            Add-CheckFinding -Severity notverified -Name "kit-glyph-scan-$($kit.Name)" -Reason "Could not read the glyph ids out of $packageRel"
        }
        foreach ($id in $asked) {
            if ($vendored.Contains($id) -or $kitGlyphExceptions.ContainsKey($id)) { continue }
            if ($kit.Name -ne 'Sza.UiKit' -and $kitGlyphPack.Contains($id)) { continue }
            Add-CheckFinding -Severity fail -Name "kit-glyph-$id" -Reason "${glyphIdsRel}: $($kit.Name) $($kit.Version) draws '$id', which is not vendored - the control shows an empty place; add it and run the glyphs verb of scripts/IconGen"
        }
    }
}

# --- 6. CI, MSIX, winget consistency ------------------------------------------------------------
if ($ymlText -notmatch "dotnet-version:\s*'10\.0\.x'") {
    Add-CheckFinding -Severity fail -Name 'ci-dotnet-version' -Reason '.github/workflows/release.yml: dotnet-version must be 10.0.x'
}
if ($ymlText -notmatch 'windows-x64\.zip' -or $ymlText -notmatch 'windows-x86\.zip') {
    Add-CheckFinding -Severity fail -Name 'ci-release-zips' -Reason '.github/workflows/release.yml: must produce both windows-x64.zip and windows-x86.zip'
}
if ($msixText -notmatch 'src\\CyrFlip\.Modern') {
    Add-CheckFinding -Severity fail -Name 'msix-modern-source' -Reason 'publishing/msix/build-msix.ps1: must point at src\CyrFlip.Modern'
}
if ($wingetText -notmatch '(?m)^  - Architecture:\s*x64\s*$' -or $wingetText -notmatch 'RelativeFilePath:\s*CyrFlip\.exe' -or [regex]::IsMatch($wingetText, '\bx86\b', 'IgnoreCase')) {
    Add-CheckFinding -Severity fail -Name 'winget-x64-only' -Reason 'publishing/winget/SerZhyAle.CyrFlip.installer.yaml: must remain x64-only targeting CyrFlip.exe (winget schema 1.12.0 requires .exe)'
}

Complete-Check
