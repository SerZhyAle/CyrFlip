<#
    Test-CheckPlacement.ps1 - Both-way checker for CHECK-PLACEMENT 0.11 contract.

    Verifies:
      1. check-placement.jsonl syntax, rule 8 placement-policy declaration (per_change_runner + class_mapping),
         and required schema keys.
      2. Forward check: all checks invoked by runner scripts/workflows are declared with matching class.
      3. Backward check: all declared records in runner classes are actually invoked by their runners.
      4. Rule 2 CI trigger check: ci.yml has no push/PR path-filter exclusion hiding tests.
      5. Undeclared checks: any uitest/gate script without a placement record fails as strictest class.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ScriptDir = $PSScriptRoot
$ToolsDir = Split-Path -Parent $ScriptDir
$RepoRoot = Split-Path -Parent $ToolsDir
. (Join-Path $ToolsDir 'FileDoCli.ps1')

Import-Module (Join-Path $ScriptDir 'CheckVerdict.psm1') -Force

Set-CheckSubject 'placement-registry'

$jsonlPath = Join-Path $ScriptDir 'check-placement.jsonl'
$buildPs1 = Join-Path $RepoRoot 'build.ps1'
$ciYml = Join-Path $RepoRoot '.github\workflows\ci.yml'
$releasePs1 = Join-Path $RepoRoot 'release.ps1'
$releaseYml = Join-Path $RepoRoot '.github\workflows\release.yml'
$initialExists = Test-FileDoPaths -Path @($jsonlPath, $buildPs1, $ciYml, $releasePs1, $releaseYml)
if ($initialExists[$jsonlPath] -eq 'none') {
    Add-CheckFinding -Severity fail -Name 'registry-file-missing' -Reason "check-placement.jsonl not found at $jsonlPath"
    Complete-Check
}

$requiredKeys = @('check', 'class', 'decided', 'ticket', 'origin', 'reason')
$localClasses = @('per-change-local', 'ci', 'release-preflight', 'release-tag', 'operator-typed')
$canonicalClasses = @('per-change', 'agent-closure', 'build', 'release', 'hand-run')
$validClasses = @($localClasses + $canonicalClasses)

$readPaths = [System.Collections.Generic.List[string]]::new()
$readPaths.Add($jsonlPath)
foreach ($rp in @($buildPs1, $ciYml, $releasePs1, $releaseYml)) {
    if ($initialExists[$rp] -ne 'none') { $readPaths.Add($rp) }
}
$fileBytes = Read-FileDoFiles -Path $readPaths.ToArray() -As Bytes
$contentEncoding = if ($PSVersionTable.PSVersion.Major -ge 6) { [Text.Encoding]::UTF8 } else { [Text.Encoding]::Default }
$jsonlLines = ConvertFrom-FileDoBytes -Bytes $fileBytes[$jsonlPath] -As ContentLines -Encoding $contentEncoding
$runnerTexts = @{}
foreach ($rp in @($buildPs1, $ciYml, $releasePs1, $releaseYml)) {
    if ($fileBytes.ContainsKey($rp)) {
        $runnerTexts[$rp] = ConvertFrom-FileDoBytes -Bytes $fileBytes[$rp] -As Text -Encoding ([Text.Encoding]::UTF8)
    }
}

$policyRecord = $null
$records = [System.Collections.Generic.List[pscustomobject]]::new()
$lineNo = 0

foreach ($line in $jsonlLines) {
    $lineNo++
    $trimmed = $line.Trim()
    if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }

    try {
        $obj = $trimmed | ConvertFrom-Json
    }
    catch {
        Add-CheckFinding -Severity fail -Name "json-parse-line-$lineNo" -Reason "Line $lineNo is not valid JSON: $($_.Exception.Message)"
        continue
    }

    if ($obj.PSObject.Properties.Name -contains 'declaration' -and $obj.declaration -eq 'placement-policy') {
        $policyRecord = $obj
        continue
    }

    $missing = @($requiredKeys | Where-Object { -not ($obj.PSObject.Properties.Name -contains $_) -or $null -eq $obj.$_ -or "$($obj.$_)".Trim() -eq '' })
    if ($missing.Count -gt 0) {
        Add-CheckFinding -Severity fail -Name "schema-line-$lineNo" -Reason "Line $lineNo missing required keys: $($missing -join ', ')"
        continue
    }

    $classes = if ($obj.class -is [System.Array]) { @($obj.class) } else { @($obj.class) }
    foreach ($c in $classes) {
        if ($c -notin $validClasses) {
            Add-CheckFinding -Severity fail -Name "invalid-class-line-$lineNo" -Reason "Line $lineNo has invalid class '$c'. Allowed: $($validClasses -join ', ')"
        }
    }

    $records.Add($obj)
}

# --- 0. Rule 8 policy declaration: per-change runner + canonical class mapping ---
if (-not $policyRecord) {
    Add-CheckFinding -Severity fail -Name 'policy-declaration-missing' -Reason 'check-placement.jsonl must contain a {"declaration": "placement-policy", ...} record declaring per_change_runner and class_mapping (CHECK-PLACEMENT 0.11 rule 8).'
}
else {
    $pcr = if ($policyRecord.PSObject.Properties.Name -contains 'per_change_runner') { "$($policyRecord.per_change_runner)".Trim() } else { '' }
    if (-not $pcr) {
        Add-CheckFinding -Severity fail -Name 'per-change-runner-missing' -Reason 'placement-policy record must declare per_change_runner (e.g. "none").'
    }
    elseif ($pcr -eq 'none') {
        $pcrReason = if ($policyRecord.PSObject.Properties.Name -contains 'per_change_runner_reason') { "$($policyRecord.per_change_runner_reason)".Trim() } else { '' }
        if (-not $pcrReason) {
            Add-CheckFinding -Severity fail -Name 'per-change-runner-reason-missing' -Reason 'placement-policy with per_change_runner="none" must state per_change_runner_reason (CHECK-PLACEMENT rule 8).'
        }
    }

    if (-not ($policyRecord.PSObject.Properties.Name -contains 'class_mapping') -or $null -eq $policyRecord.class_mapping) {
        Add-CheckFinding -Severity fail -Name 'class-mapping-missing' -Reason 'placement-policy record must declare class_mapping from local classes to canonical classes (CHECK-PLACEMENT rule 8).'
    }
    else {
        foreach ($lc in $localClasses) {
            if (-not ($policyRecord.class_mapping.PSObject.Properties.Name -contains $lc)) {
                Add-CheckFinding -Severity fail -Name "class-mapping-unmapped-$lc" -Reason "Local class '$lc' is not mapped in placement-policy.class_mapping."
            }
            else {
                $mapped = "$($policyRecord.class_mapping.$lc)".Trim()
                if ($mapped -notin $canonicalClasses) {
                    Add-CheckFinding -Severity fail -Name "class-mapping-invalid-$lc" -Reason "Local class '$lc' maps to '$mapped', which is not a CHECK-PLACEMENT rule 8 canonical class ($($canonicalClasses -join ', '))."
                }
            }
        }
    }
}

# --- 1. Forward check: verify runners only invoke declared checks with proper class ---
$runnerFiles = [ordered]@{
    'per-change-local'   = $buildPs1
    'ci'                 = $ciYml
    'release-preflight'  = $releasePs1
    'release-tag'        = $releaseYml
}

function Get-RecordClasses([string]$checkName) {
    $norm = $checkName -replace '\\', '/'
    $leaf = Split-Path $norm -Leaf
    $matched = @($records | Where-Object { ($_.check -replace '\\', '/') -eq $norm -or (Split-Path ($_.check -replace '\\', '/') -Leaf) -eq $leaf })
    $out = [System.Collections.Generic.List[string]]::new()
    foreach ($m in $matched) {
        if ($m.class -is [System.Array]) { foreach ($c in $m.class) { $out.Add($c) } }
        else { $out.Add($m.class) }
    }
    return @($out | Select-Object -Unique)
}

$checkScriptPattern = '(?:scripts[/\\](?:checks|site|help|cli|audit|uitest|release)[/\\](?:Test-|Audit-|Measure-|Save-|Get-|Render-)[^''"`\s)]+\.ps1|scripts[/\\]Assert-TestRun\.ps1|publishing[/\\]msix[/\\](?:render-listing-mirrors|build-store-listing-csv)\.ps1)'
foreach ($runnerClass in $runnerFiles.Keys) {
    $runnerPath = $runnerFiles[$runnerClass]
    if ($initialExists[$runnerPath] -eq 'none') { continue }
    $runnerContent = $runnerTexts[$runnerPath]
    $invoked = @([regex]::Matches($runnerContent, $checkScriptPattern) | ForEach-Object { $_.Value -replace '\\', '/' } | Select-Object -Unique)
    foreach ($inv in $invoked) {
        $declaredClasses = Get-RecordClasses $inv
        $canonicalForRunner = if ($policyRecord -and $policyRecord.class_mapping -and ($policyRecord.class_mapping.PSObject.Properties.Name -contains $runnerClass)) { $policyRecord.class_mapping.$runnerClass } else { $null }
        if ($declaredClasses.Count -eq 0) {
            Add-CheckFinding -Severity fail -Name "forward-undeclared-$runnerClass-$inv" -Reason "Runner '$([System.IO.Path]::GetFileName($runnerPath))' ($runnerClass) invokes '$inv', which has no record in check-placement.jsonl."
        }
        elseif (($runnerClass -notin $declaredClasses) -and (-not $canonicalForRunner -or $canonicalForRunner -notin $declaredClasses)) {
            Add-CheckFinding -Severity fail -Name "forward-class-mismatch-$runnerClass-$inv" -Reason "Runner '$([System.IO.Path]::GetFileName($runnerPath))' ($runnerClass) invokes '$inv', whose declared classes ($($declaredClasses -join ', ')) do not include '$runnerClass'."
        }
    }
}

# --- 1b. Rule 2 CI trigger filter check: no path-filter exclusion hiding tests ---
if ($initialExists[$ciYml] -ne 'none') {
    $ciText = $runnerTexts[$ciYml]
    if ($ciText -match '(?m)^\s*(paths|paths-ignore)\s*:') {
        Add-CheckFinding -Severity fail -Name 'ci-path-filter-present' -Reason 'ci.yml declares a paths/paths-ignore filter; CHECK-PLACEMENT rule 2 requires verifying no excluded path hides DocumentationQualityTests or TrustPageTests.'
    }
}

# --- 2. Backward check: verify every declared runner check is actually referenced in its runner ---
$opRootPaths = [System.Collections.Generic.List[string]]::new()
$opRootSeen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($record in $records) {
    $recClasses = if ($record.class -is [System.Array]) { @($record.class) } else { @($record.class) }
    if ($recClasses -contains 'operator-typed') {
        $pRoot = Join-Path $RepoRoot $record.check
        if ($opRootSeen.Add($pRoot)) { $opRootPaths.Add($pRoot) }
    }
}
$opRootExists = if ($opRootPaths.Count -gt 0) { Test-FileDoPaths -Path $opRootPaths.ToArray() } else { @{} }
$opFallbackPaths = [System.Collections.Generic.List[string]]::new()
$opFallbackSeen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($record in $records) {
    $recClasses = if ($record.class -is [System.Array]) { @($record.class) } else { @($record.class) }
    if ($recClasses -contains 'operator-typed') {
        $pRoot = Join-Path $RepoRoot $record.check
        if ($opRootExists[$pRoot] -eq 'none') {
            foreach ($baseDir in @($ScriptDir, $ToolsDir)) {
                $pAlt = Join-Path $baseDir $record.check
                if ($opFallbackSeen.Add($pAlt)) { $opFallbackPaths.Add($pAlt) }
            }
        }
    }
}
$opFallbackExists = if ($opFallbackPaths.Count -gt 0) { Test-FileDoPaths -Path $opFallbackPaths.ToArray() } else { @{} }

foreach ($record in $records) {
    $classes = if ($record.class -is [System.Array]) { @($record.class) } else { @($record.class) }
    $check = $record.check

    foreach ($class in $classes) {
        if ($class -eq 'operator-typed' -or $class -eq 'hand-run') {
            if ($class -eq 'operator-typed') {
                $pRoot = Join-Path $RepoRoot $check
                $foundOp = ($opRootExists[$pRoot] -ne 'none')
                if (-not $foundOp) {
                    $foundOp = ($opFallbackExists[(Join-Path $ScriptDir $check)] -ne 'none') -or
                        ($opFallbackExists[(Join-Path $ToolsDir $check)] -ne 'none')
                }
                if (-not $foundOp) {
                    Add-CheckFinding -Severity fail -Name "missing-operator-check-$check" -Reason "Operator check file does not exist: $check"
                }
            }
        }
        elseif ($runnerFiles.Contains($class)) {
            $runnerPath = $runnerFiles[$class]
            if ($initialExists[$runnerPath] -ne 'none') {
                $runnerContent = $runnerTexts[$runnerPath]
                $checkLeaf = Split-Path $check -Leaf
                $checkBase = [System.IO.Path]::GetFileNameWithoutExtension($check)
                $found = ($runnerContent.Contains($check) -or $runnerContent.Contains($checkLeaf) -or $runnerContent.Contains($checkBase))
                if (-not $found) {
                    Add-CheckFinding -Severity fail -Name "uninvoked-check-$check-$class" -Reason "Check '$check' declared with class '$class' is not referenced by runner '$([System.IO.Path]::GetFileName($runnerPath))'"
                }
            }
        }
    }
}

# --- 3. Strictness check: find all uitest and check scripts and ensure each is in the registry ---
$allScripts = @(Get-FileDoList -Path (Join-Path $RepoRoot 'scripts') -Name '*.ps1' -Type file -Recurse |
    Where-Object { $_.name -like 'Test-*.ps1' -or $_.name -like 'Audit-*.ps1' -or $_.name -like 'Measure-*.ps1' -or $_.name -like 'Save-*.ps1' -or $_.name -like 'Get-*.ps1' -or $_.name -like '*-Check.ps1' -or $_.name -like 'Assert-*.ps1' })

$registeredChecks = @($records | ForEach-Object { $_.check })

foreach ($scriptFile in $allScripts) {
    $rel = ($scriptFile.fullPath.Substring($RepoRoot.Length)).TrimStart('\', '/') -replace '\\', '/'
    $leaf = $scriptFile.name
    $isRegistered = ($registeredChecks -contains $rel) -or ($registeredChecks -contains $leaf)
    if (-not $isRegistered) {
        Add-CheckFinding -Severity fail -Name "undeclared-check-$rel" -Reason "Script '$rel' is not declared in check-placement.jsonl (strictest class violation)"
    }
}

Complete-Check
