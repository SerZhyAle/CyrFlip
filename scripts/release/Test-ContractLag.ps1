#requires -Version 7.0
<#
.SYNOPSIS
    Fast release-preflight gate verifying CyrFlip has zero lagging contract rows (CYRFLP-0243 item G).

.DESCRIPTION
    Calls the shared canon tool tools/contract-lag.ps1 (-Json, under 1 s) and fails (exit 1) if any
    adoption row for this product is behind (additive/breaking lag), pending, or unparsed.
    When -Offline is passed or the catalog/tool is unavailable on a standalone checkout, reports
    NOT APPLICABLE / COULD NOT VERIFY per CHECK-VERDICT.

    Exit codes (CHECK-VERDICT):
      0 = PASS (zero lagging rows) or NOT APPLICABLE (-Offline / no catalog)
      1 = FAIL (one or more lagging/pending/unparsed contract rows)
      2 = COULD NOT VERIFY (contract-lag tool missing or returned an internal error)
#>
[CmdletBinding()]
param(
    [string] $Product = 'cyrflip',
    [string] $CatalogRoot,
    [string] $LagScript,
    [switch] $Offline
)
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $RepoRoot 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'contract-lag'

if ($Offline) {
    Complete-Check -NotApplicableReason '-Offline'
}

function Find-ContractLagScript {
    $candidates = [System.Collections.Generic.List[string]]::new()
    if ($env:CLAUDE_PLUGIN_ROOT) {
        $candidates.Add((Join-Path $env:CLAUDE_PLUGIN_ROOT 'tools\contract-lag.ps1'))
    }
    if ($env:SZA_HARNESS_ROOT) {
        $toolsDir = Split-Path -Parent $env:SZA_HARNESS_ROOT
        $candidates.Add((Join-Path $toolsDir 'contract-lag.ps1'))
    }
    $homeDir = if ($env:USERPROFILE) { $env:USERPROFILE } else { $env:HOME }
    if ($homeDir) {
        $cache = Join-Path $homeDir '.claude\plugins\cache\sza-unified-rules\sza'
        if (Test-Path -LiteralPath $cache) {
            $dirs = Get-ChildItem -LiteralPath $cache -Directory -ErrorAction SilentlyContinue |
                Sort-Object -Descending -Property @{
                    Expression = { $v = $null; if ([version]::TryParse($_.Name, [ref]$v)) { $v } else { [version]'0.0' } }
                }, Name
            foreach ($d in $dirs) {
                $candidates.Add((Join-Path $d.FullName 'tools\contract-lag.ps1'))
            }
        }
        $candidates.Add((Join-Path $homeDir '.gemini\config\plugins\sza\tools\contract-lag.ps1'))
    }
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c -PathType Leaf)) { return $c }
    }
    return $null
}

$scriptPath = if ($LagScript) { $LagScript } else { Find-ContractLagScript }
if (-not $scriptPath -or -not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'tool-missing' -Reason 'tools/contract-lag.ps1 not found in plugin cache or SZA_HARNESS_ROOT.'
    Complete-Check
}

$lagArgs = @{ Product = $Product; Json = $true }
if ($CatalogRoot) { $lagArgs.CatalogRoot = $CatalogRoot }

$savedEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$raw = @()
$exitCode = 0
try {
    $global:LASTEXITCODE = 0
    $raw = @(& $scriptPath @lagArgs 2>&1 | ForEach-Object { "$_" })
    $exitCode = [int]$global:LASTEXITCODE
}
finally {
    $ErrorActionPreference = $savedEap
}

$joined = ($raw -join "`n").Trim()
if ($exitCode -ne 0) {
    if ($joined -match 'contracts catalog not found') {
        Complete-Check -NotApplicableReason 'contracts catalog not present on this machine'
    }
    Add-CheckFinding -Severity notverified -Name 'contract-lag-error' -Reason "contract-lag exited $exitCode`: $joined"
    Complete-Check
}

try {
    $report = $joined | ConvertFrom-Json -ErrorAction Stop
}
catch {
    Add-CheckFinding -Severity notverified -Name 'contract-lag-parse' -Reason "Could not parse contract-lag JSON output: $($_.Exception.Message)"
    Complete-Check
}

$rows = @($report.rows)
if ($rows.Count -eq 0) {
    Add-CheckFinding -Severity notverified -Name 'no-rows' -Reason "contract-lag returned 0 rows for '$Product'."
    Complete-Check
}

foreach ($row in $rows) {
    $id = [string]$row.contract
    $surface = [string]$row.product
    $state = [string]$row.state
    $lag = [string]$row.lag
    if ($state -eq 'behind') {
        Add-CheckFinding -Severity fail -Name "behind-$id" -Reason "$id ($surface): behind ($lag) - synced $($row.synced), current $($row.current). Run tools/contract-lag.ps1 -Product $Product -EmitSpec."
    }
    elseif ($state -in @('unparsed', 'pending')) {
        Add-CheckFinding -Severity fail -Name "$state-$id" -Reason "$id ($surface): state '$state' (synced '$($row.synced)'). Fix the registry row."
    }
    elseif ($lag -and $lag -ne 'clarification' -and $state -eq 'partial') {
        Add-CheckFinding -Severity fail -Name "lag-$id" -Reason "$id ($surface): partial and lagging ($lag) - synced $($row.synced), current $($row.current)."
    }
}

Write-Host "Checked $($rows.Count) contract row(s) for '$Product' (behind=$($report.counts.behind), partial=$($report.counts.partial), current=$($report.counts.current))."
Complete-Check
