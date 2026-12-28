<#
.SYNOPSIS
The coverage matrix of the runtime quality audit (ticket S0061, section 5.1 pillar 3): scenes x properties,
each cell measured / not applicable (with a reason) / open.

.DESCRIPTION
Reads scenes.json and answers three questions with an exit code, in the discipline of Get-AuditCoverage.ps1:

  2  the catalogue itself is defective - a scene with no driver, a driver that names a script or test
     class that does not exist, a cell `measured` with no evidence file, a cell `na` with no reason, an
     unknown state, a duplicate scene id, or a feature of the numbered list in CLAUDE.md that no scene
     covers (a new feature adds a scene row, not a new audit - spec 5.9);
  1  the catalogue is sound but cells are still `open`;
  0  every cell is decided.

The feature list is read from the live CLAUDE.md ("What CyrFlip is", lines `N. **...`), so a feature
added there without a scene turns this red by itself.

.PARAMETER Manifest
Path to scenes.json (default: the S0061 folder).
#>
[CmdletBinding()]
param(
    [string]$Manifest,
    [string]$ClaudeMd,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$s0061Dir = Join-Path $repository 'PLAN\CYRFLP-0061_runtime-quality-audit'
$doneDir = Join-Path $repository 'PLAN\done\CYRFLP-0061_runtime-quality-audit'
$planDirs = Test-FileDoPaths -Path @($s0061Dir, $doneDir)
if ($planDirs[$s0061Dir] -eq 'none' -and $planDirs[$doneDir] -ne 'none') {
    $s0061Dir = $doneDir
}
if (-not $Manifest) { $Manifest = Join-Path $s0061Dir 'scenes.json' }
if (-not $ClaudeMd) { $ClaudeMd = Join-Path $repository 'CLAUDE.md' }
$manifestPath = (Resolve-Path -LiteralPath $Manifest).Path
$evidenceRoot = $s0061Dir
# Both inputs in one FileDO call; each is decoded as its native reader (Get-Content -Raw, ReadLines) does.
$inputBytes = Read-FileDoFiles -Path @($manifestPath, $ClaudeMd) -As Bytes
$gcEncoding = if ($PSVersionTable.PSVersion.Major -ge 6) { [Text.Encoding]::UTF8 } else { [Text.Encoding]::Default }
$data = ConvertFrom-FileDoBytes -Bytes $inputBytes[$manifestPath] -As Raw -Encoding $gcEncoding | ConvertFrom-Json
$problems = New-Object System.Collections.Generic.List[string]
function Out([string]$s) { if (-not $Quiet) { Write-Output $s } }

# --- the features CLAUDE.md lists ---------------------------------------------------------------
$claudeFeatures = @()
$inSection = $false
foreach ($line in (ConvertFrom-FileDoBytes -Bytes $inputBytes[$ClaudeMd] -As Lines -Encoding ([Text.Encoding]::UTF8))) {
    if ($line -match '^## What CyrFlip is') { $inSection = $true; continue }
    if ($inSection -and $line -match '^## ') { break }
    if ($inSection -and $line -match '^(\d+)\.\s+\*\*') { $claudeFeatures += [int]$Matches[1] }
}
if ($claudeFeatures.Count -eq 0) { $problems.Add('no numbered feature found in CLAUDE.md "What CyrFlip is" - the section moved or was renamed') }

# --- the scenes ---------------------------------------------------------------------------------
$properties = @($data.properties)
$ids = @{}
$covered = New-Object System.Collections.Generic.HashSet[int]
$counts = @{}
foreach ($p in $properties) { $counts[$p] = @{ measured = 0; na = 0; open = 0 } }
$openCells = New-Object System.Collections.Generic.List[string]

$script:testCsFiles = $null

# Batch all driver and evidence path guards into one FileDO exists call.
$pathsToCheck = [System.Collections.Generic.List[string]]::new()
$seenPaths = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($scene in @($data.scenes)) {
    $drv = [string]$scene.driver
    if ($drv -and $drv.Trim() -and $drv -ne 'by-hand' -and $drv -notmatch '^xunit:(\w+)$') {
        $drvFull = Join-Path $repository (($drv -split '\s+-')[0].Trim())
        if ($seenPaths.Add($drvFull)) { $pathsToCheck.Add($drvFull) }
    }
    foreach ($p in $properties) {
        $cell = $scene.cells.$p
        if ($null -ne $cell -and [string]$cell.state -eq 'measured' -and [string]$cell.evidence) {
            $evFull = Join-Path $evidenceRoot (([string]$cell.evidence) -split '#')[0]
            if ($seenPaths.Add($evFull)) { $pathsToCheck.Add($evFull) }
        }
    }
}
$pathExists = if ($pathsToCheck.Count -gt 0) { Test-FileDoPaths -Path $pathsToCheck.ToArray() } else { @{} }

function Test-Driver([string]$Driver, [string]$SceneId) {
    if (-not $Driver -or -not $Driver.Trim()) { $problems.Add("$SceneId has no driver"); return }
    if ($Driver -eq 'by-hand') { return }
    if ($Driver -match '^xunit:(\w+)$') {
        $class = $Matches[1]
        if ($null -eq $script:testCsFiles) {
            $script:testCsFiles = @(Get-FileDoList -Path (Join-Path $repository 'tests\CyrFlip.Tests') -Name '*.cs' -Type file -Recurse |
                ForEach-Object { $_.fullPath })
        }
        $hit = if ($script:testCsFiles.Count -gt 0) {
            Select-String -LiteralPath $script:testCsFiles -Pattern "\bclass\s+$class\b" -List | Select-Object -First 1
        } else { $null }
        if (-not $hit) { $problems.Add("$SceneId driver names test class '$class', which does not exist") }
        return
    }
    $path = ($Driver -split '\s+-')[0].Trim()
    $drvFull = Join-Path $repository $path
    if (-not $pathExists.ContainsKey($drvFull) -or $pathExists[$drvFull] -eq 'none') { $problems.Add("$SceneId driver names '$path', which does not exist") }
}

foreach ($scene in @($data.scenes)) {
    $id = [string]$scene.id
    if ($ids.ContainsKey($id)) { $problems.Add("duplicate scene id $id") }
    $ids[$id] = $true
    Test-Driver ([string]$scene.driver) $id
    foreach ($f in @($scene.features)) { [void]$covered.Add([int]$f) }
    foreach ($p in $properties) {
        $cell = $scene.cells.$p
        if ($null -eq $cell) { $problems.Add("$id has no cell for $p"); continue }
        switch ([string]$cell.state) {
            'measured' {
                $counts[$p].measured++
                $ev = [string]$cell.evidence
                $evFull = Join-Path $evidenceRoot ($ev -split '#')[0]
                if (-not $ev) { $problems.Add("$id/$p is measured with no evidence") }
                elseif (-not $pathExists.ContainsKey($evFull) -or $pathExists[$evFull] -eq 'none') { $problems.Add("$id/$p evidence '$ev' does not exist") }
            }
            'na' {
                $counts[$p].na++
                if (-not ([string]$cell.reason).Trim()) { $problems.Add("$id/$p is na with no reason") }
            }
            'open' { $counts[$p].open++; $openCells.Add("$id/$p") }
            default { $problems.Add("$id/$p has unknown state '$($cell.state)'") }
        }
    }
}

foreach ($n in $claudeFeatures) {
    if (-not $covered.Contains($n)) { $problems.Add("CLAUDE.md feature $n has no scene") }
}

# --- report -------------------------------------------------------------------------------------
$sceneCount = @($data.scenes).Count
$cellTotal = $sceneCount * $properties.Count
Out "Scenes: $sceneCount; cells: $cellTotal; CLAUDE.md features: $($claudeFeatures.Count) ($($claudeFeatures -join ','))"
foreach ($p in $properties) { Out ("  {0}: measured {1}, na {2}, open {3}" -f $p, $counts[$p].measured, $counts[$p].na, $counts[$p].open) }
Out "Open cells: $($openCells.Count)"
foreach ($c in $problems) { Out "DEFECT $c" }
if ($problems.Count) { exit 2 }
if ($openCells.Count) { exit 1 }
exit 0
