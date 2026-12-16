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

foreach ($rel in $required) {
    $full = Join-Path $Root $rel
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) {
        Add-CheckFinding -Severity notverified -Name "missing-$rel" -Reason "Required input missing: $rel"
        Complete-Check
    }
}

$modernRel = 'src/CyrFlip.Modern/CyrFlip.Modern.csproj'
$legacyRel = 'src/CyrFlip/CyrFlip.csproj'
$modernText = [IO.File]::ReadAllText((Join-Path $Root 'src\CyrFlip.Modern\CyrFlip.Modern.csproj'))
$legacyText = [IO.File]::ReadAllText((Join-Path $Root 'src\CyrFlip\CyrFlip.csproj'))
$nugetText  = [IO.File]::ReadAllText((Join-Path $Root 'nuget.config'))
$ignoreLines = [IO.File]::ReadAllLines((Join-Path $Root '.gitignore'))
$ymlText    = [IO.File]::ReadAllText((Join-Path $Root '.github\workflows\release.yml'))
$msixText   = [IO.File]::ReadAllText((Join-Path $Root 'publishing\msix\build-msix.ps1'))
$wingetText = [IO.File]::ReadAllText((Join-Path $Root 'publishing\winget\SerZhyAle.CyrFlip.installer.yaml'))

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

$pkgMatch = [regex]::Match($modernText, '<PackageReference\s+Include="Sza\.UiKit"\s+Version="([^"]+)"')
if (-not $pkgMatch.Success) {
    Add-CheckFinding -Severity fail -Name 'modern-uikit-ref' -Reason "${modernRel}: missing PackageReference Include=`"Sza.UiKit`" Version=`"...`""
} else {
    $kitVersion = $pkgMatch.Groups[1].Value.Trim()
    if ($kitVersion -match '[\*\[\]\(\),]' -or $kitVersion -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') {
        Add-CheckFinding -Severity fail -Name 'modern-uikit-pin' -Reason "${modernRel}: Sza.UiKit version '$kitVersion' must be pinned to a concrete version"
    } else {
        $nupkgPath = Join-Path $Root "packages\uikit\Sza.UiKit.$kitVersion.nupkg"
        if (-not (Test-Path -LiteralPath $nupkgPath -PathType Leaf)) {
            Add-CheckFinding -Severity fail -Name 'missing-nupkg' -Reason "Repo-local feed package missing: packages/uikit/Sza.UiKit.$kitVersion.nupkg"
        } elseif ((Get-Item -LiteralPath $nupkgPath).Length -le 0) {
            Add-CheckFinding -Severity fail -Name 'empty-nupkg' -Reason "Repo-local feed package is empty: packages/uikit/Sza.UiKit.$kitVersion.nupkg"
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

$stack = [Collections.Generic.Stack[string]]::new()
$stack.Push($Root)
$scannedProjects = 0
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
                $scannedProjects++
                $rel = $entry.FullName.Substring($Root.Length + 1).Replace('\', '/')
                $content = [IO.File]::ReadAllText($entry.FullName)
                if ([regex]::IsMatch($content, 'Sza\.UiKit\.(?:vb|cs)proj|FastMediaSorter_Lite', 'IgnoreCase')) {
                    Add-CheckFinding -Severity fail -Name "fork-$rel" -Reason "${rel}: references upstream Sza.UiKit source project or FastMediaSorter_Lite"
                }
            }
        }
    }
}

# --- 5. Every glyph the kit draws by itself is vendored -----------------------------------------
# KitGlyph draws nothing, silently, for an id the host cannot give it: without nav.dropdown every drop-down
# list lost its arrow and every collapsible group its state triangle. So the ids are read out of the pinned
# assembly itself (VB literals are UTF-16, template strings UTF-8) and held to the vendored list.
$kitGlyphExceptions = @{
    'action.redo' = 'only a name in the list of glyphs the kit mirrors right-to-left; the kit never asks for it'
    'nav.go-to'   = 'only a name in the list of glyphs the kit mirrors right-to-left; the kit never asks for it'
    'nav.file'    = 'fallback picture of a tile list, which CyrFlip does not use; ICON-SET has no such record'
    'nav.folder'  = 'fallback picture of a picker place, which CyrFlip does not use; ICON-SET has no such record'
    'status.ink'  = 'a palette role, not a glyph'
}
$glyphIdsRel = 'scripts/IconGen/glyph-ids.txt'
$glyphIdsPath = Join-Path $Root 'scripts\IconGen\glyph-ids.txt'
if (-not (Test-Path -LiteralPath $glyphIdsPath -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'missing-glyph-ids' -Reason "Required input missing: $glyphIdsRel"
} elseif ($nupkgPath -and (Test-Path -LiteralPath $nupkgPath -PathType Leaf) -and (Get-Item -LiteralPath $nupkgPath).Length -gt 0) {
    $vendored = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in [IO.File]::ReadAllLines($glyphIdsPath)) {
        $id = ($line -replace '#.*$', '').Trim()
        if ($id) { [void]$vendored.Add($id) }
    }

    $bytes = $null
    $nupkgEntries = @(Get-FileDoArchiveEntries -Path $nupkgPath)
    $dllEntry = $nupkgEntries | Where-Object { -not $_.dir -and ($_.path -eq 'Sza.UiKit.dll' -or $_.path.EndsWith('/Sza.UiKit.dll', [StringComparison]::OrdinalIgnoreCase)) } | Select-Object -First 1
    if ($dllEntry) {
        $tmpDll = Join-Path ([IO.Path]::GetTempPath()) ("cyrflip-uikit-" + [Guid]::NewGuid().ToString('N') + '.dll')
        try {
            Expand-FileDoArchiveEntry -Path $nupkgPath -Entry $dllEntry.path -OutFile $tmpDll -Replace
            $bytes = [IO.File]::ReadAllBytes($tmpDll)
        } finally {
            Remove-FileDoItem -Path $tmpDll -Permanent -IgnoreErrors
        }
    }

    $asked = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    if ($bytes) {
        $idPattern = '(?<![A-Za-z0-9._-])(?:action|app|content|feature|media|nav|source|status|system|tool|view)\.[a-z][a-z0-9]*(?:-{1,2}[a-z0-9]+)*(?![A-Za-z0-9._-])'
        $texts = @(
            [Text.Encoding]::GetEncoding(28591).GetString($bytes)
            [Text.Encoding]::Unicode.GetString($bytes)
            [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1)
        )
        foreach ($text in $texts) {
            foreach ($m in [regex]::Matches($text, $idPattern)) { [void]$asked.Add($m.Value) }
        }
    }
    # A scan that does not even find the drop-down arrow has read nothing, and its silence is not a pass.
    if (-not $asked.Contains('nav.dropdown')) {
        Add-CheckFinding -Severity notverified -Name 'kit-glyph-scan' -Reason "Could not read the glyph ids out of packages/uikit/Sza.UiKit.$kitVersion.nupkg"
    }
    foreach ($id in $asked) {
        if ($vendored.Contains($id) -or $kitGlyphExceptions.ContainsKey($id)) { continue }
        Add-CheckFinding -Severity fail -Name "kit-glyph-$id" -Reason "${glyphIdsRel}: Sza.UiKit $kitVersion draws '$id', which is not vendored - the control shows an empty place; add it and run the glyphs verb of scripts/IconGen"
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
if ($wingetText -notmatch '(?m)^  - Architecture:\s*x64\s*$' -or $wingetText -notmatch 'RelativeFilePath:\s*cyrflip\.com' -or [regex]::IsMatch($wingetText, '\bx86\b', 'IgnoreCase')) {
    Add-CheckFinding -Severity fail -Name 'winget-x64-only' -Reason 'publishing/winget/SerZhyAle.CyrFlip.installer.yaml: must remain x64-only targeting cyrflip.com'
}

Complete-Check
