<#
.SYNOPSIS
  Packs the Sza.ClipboardGuard repo-local NuGet feed (CYRFLP-0592).
.DESCRIPTION
  Stamps a YY.MMDD.HHmm version and the full sourceCommit SHA into
  src/Sza.ClipboardGuard/sza-library.json, packs the multi-targeted library to
  packages/clipboardguard/ (.nupkg + .sha256 sidecar, GNU coreutils shape), and
  registers that feed additively in nuget.config with matching .gitignore
  exceptions. Never passes <clear/> (machine-level sources stay visible).
#>
param(
  [string]$Version = "",
  [string]$Configuration = "Release"
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'FileDoCli.ps1')
$root = Split-Path -Parent $PSScriptRoot
$libraryDir = Join-Path $root 'src/Sza.ClipboardGuard'
$feedDir = Join-Path $root 'packages/clipboardguard'

if ($Version -eq '') { $Version = Get-Date -Format 'yy.MMdd.HHmm' }
$commit = (git -C $root rev-parse HEAD).Trim()
if ($commit -notmatch '^[0-9a-f]{40}$') { throw "sourceCommit is not a full SHA: '$commit'" }

$manifestPath = Join-Path $libraryDir 'sza-library.json'
$manifest = (Read-FileDoFiles -Path $manifestPath)[$manifestPath]
$manifest = [regex]::Replace($manifest, '(?m)^  "version": "[^"]*"', '  "version": "' + $Version + '"')
$manifest = [regex]::Replace($manifest, '(?m)^  "sourceCommit": "[^"]*"', '  "sourceCommit": "' + $commit + '"')
Write-FileDoText -Path $manifestPath -Content $manifest
Write-Output "sza-library.json -> version=$Version sourceCommit=$commit"

New-FileDoDirectory -Path $feedDir -Permanent
& dotnet pack (Join-Path $libraryDir 'Sza.ClipboardGuard.csproj') -c $Configuration -o $feedDir --nologo /p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed with exit $LASTEXITCODE" }

$nupkg = Get-FileDoList -Path $feedDir -Name 'Sza.ClipboardGuard.*.nupkg' -Type file | Sort-Object modifiedUtc -Descending | Select-Object -First 1
if ($null -eq $nupkg) { throw "No Sza.ClipboardGuard.*.nupkg found in $feedDir" }
$hash = Get-FileDoSha256 -Path $nupkg.fullPath -Upper
Write-FileDoText -Path ($nupkg.fullPath + '.sha256') -Content "$hash  $($nupkg.name)" -Encoding ([Text.Encoding]::ASCII)
Write-Output "packed: $($nupkg.name)"
Write-Output "sha256: $hash"

$configPath = Join-Path $root 'nuget.config'
$configText = (Read-FileDoFiles -Path $configPath)[$configPath]
if ($configText -notmatch 'sza-clipboardguard-local') {
  $configText = [regex]::Replace(
    $configText,
    '(\r?\n)([ \t]*)</packageSources>',
    "`$1    <add key=`"sza-clipboardguard-local`" value=`"packages\clipboardguard`" />`$1`$2</packageSources>",
    [Text.RegularExpressions.RegexOptions]::None)
  Write-FileDoText -Path $configPath -Content $configText
  Write-Output 'nuget.config: registered sza-clipboardguard-local'
} else {
  Write-Output 'nuget.config: sza-clipboardguard-local already registered'
}

$ignorePath = Join-Path $root '.gitignore'
$ignore = (Read-FileDoFiles -Path $ignorePath -As Raw)[$ignorePath]
$missingIgnore = @(
  '!packages/clipboardguard/',
  '!packages/clipboardguard/*.nupkg',
  '!packages/clipboardguard/*.sha256'
) | Where-Object { $ignore -notmatch ('(?m)^' + [regex]::Escape($_) + '\r?$') }
if ($missingIgnore.Count -gt 0) {
  $ignore = $ignore.TrimEnd() + "`n" + ($missingIgnore -join "`n") + "`n"
  Write-FileDoText -Path $ignorePath -Content $ignore
  Write-Output '.gitignore: added packages/clipboardguard exceptions'
} else {
  Write-Output '.gitignore: clipboardguard exceptions already present'
}
