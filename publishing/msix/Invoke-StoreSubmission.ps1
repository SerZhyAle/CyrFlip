#requires -Version 7.0
<#
.SYNOPSIS
    CyrFlip wrapper around the shared canon Store write path (tools/Store-Submission.ps1, CYRFLP-0243 item F).

.DESCRIPTION
    Resolves tools/Store-Submission.ps1 (from -SubmissionScript, CLAUDE_PLUGIN_ROOT, SZA_HARNESS_ROOT, or
    installed sza plugin cache), maps the release tag version YY.M.D.HHmm to the MSIX version
    YY.(M*100+D).HHmm.0, and delegates the submission draft/commit call. Never invokes msstore directly
    and never passes -PreAuthorized (owner chose interactive StoreId + MsixVersion confirmation per release).

    Exit codes (WINDOWS-STORE 0.4 section D rules 19-26 / 0.7):
      0 = draft prepared (or committed when -Commit + typed confirmation succeed)
      1 = refused or failed
      2 = channel unavailable (prints one manual-step line; release continues)
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $Package,
    [string] $IdentityFile,
    [string] $ProductName = 'CyrFlip',
    [string] $ListingJson,
    [string[]] $Fields = @('ReleaseNotes'),
    [switch] $ReplaceExisting,
    [switch] $Commit,
    [switch] $ResumeChannelDraft,
    [string[]] $ChannelSubmissionIds = @(),
    [switch] $Poll,
    [string] $CredentialExpiry,
    [string] $EvidenceFile,
    [string] $SubmissionScript,
    [switch] $Json
)
$ErrorActionPreference = 'Stop'

function Get-MsixVersion([string] $TagVersion) {
    $p = $TagVersion.Split('.')
    $yy = [int]$p[0]; $m = [int]$p[1]; $d = [int]$p[2]; $hhmm = [int]$p[3]
    return "$yy.$($m*100+$d).$hhmm.0"
}

function Find-SharedSubmission {
    if ($env:CLAUDE_PLUGIN_ROOT) {
        $own = Join-Path (Join-Path $env:CLAUDE_PLUGIN_ROOT 'tools') 'Store-Submission.ps1'
        if (Test-Path -LiteralPath $own) { return $own }
    }
    if ($env:SZA_HARNESS_ROOT) {
        $toolsDir = Split-Path -Parent $env:SZA_HARNESS_ROOT
        $own = Join-Path $toolsDir 'Store-Submission.ps1'
        if (Test-Path -LiteralPath $own) { return $own }
    }
    $homeDir = if ($env:USERPROFILE) { $env:USERPROFILE } else { $env:HOME }
    if ($homeDir) {
        $cache = Join-Path $homeDir '.claude\plugins\cache\sza-unified-rules\sza'
        if (Test-Path -LiteralPath $cache) {
            if (-not (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) -and $PSScriptRoot) {
                $fileDoCli = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'scripts\FileDoCli.ps1'
                if (Test-Path -LiteralPath $fileDoCli -PathType Leaf) { . $fileDoCli }
            }
            $listed = if (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) {
                @(Get-FileDoList -Path $cache -Type dir)
            } else {
                @(Get-ChildItem -LiteralPath $cache -Directory -ErrorAction SilentlyContinue |
                    ForEach-Object { [pscustomobject]@{ fullPath = $_.FullName; name = $_.Name } })
            }
            $newest = @($listed | Sort-Object -Descending -Property @{
                Expression = { $v = $null; if ([version]::TryParse($_.name, [ref]$v)) { $v } else { [version]'0.0' } }
            }, name)
            $candidates = @($newest | ForEach-Object { Join-Path (Join-Path $_.fullPath 'tools') 'Store-Submission.ps1' })
            if ($candidates.Count -gt 0) {
                if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) {
                    $found = Test-FileDoPaths -Path $candidates
                    foreach ($candidate in $candidates) { if ($found[$candidate] -ne 'none') { return $candidate } }
                } else {
                    foreach ($candidate in $candidates) { if (Test-Path -LiteralPath $candidate) { return $candidate } }
                }
            }
        }
        $agy = Join-Path $homeDir '.gemini\config\plugins\sza\tools\Store-Submission.ps1'
        if (Test-Path -LiteralPath $agy) { return $agy }
    }
    return $null
}

function Invoke-CyrFlipStoreSubmission {
    param(
        [string] $TagVersion,
        [string] $PackagePath,
        [string] $Identity,
        [string] $Product,
        [string] $ListingJsonPath,
        [string[]] $TargetFields,
        [bool] $DoReplace,
        [bool] $DoCommit,
        [bool] $DoResumeDraft,
        [string[]] $KnownChannelIds,
        [bool] $DoPoll,
        [string] $Expiry,
        [string] $Evidence,
        [string] $Shared,
        [bool] $AsJson
    )

    if ($TagVersion -notmatch '^\d{2}\.(?:[1-9]|1[0-2])\.(?:[1-9]|[12]\d|3[01])\.\d{4}$') {
        $msg = "Store submission: '$TagVersion' is not the YY.M.D.HHmm shape."
        if ($AsJson) { ([ordered]@{ mode = 'refused'; exit = 1; message = $msg } | ConvertTo-Json -Compress) | Write-Output }
        else { Write-Host $msg }
        return 1
    }

    # The shared FileDO helpers answer natively when FileDO is absent, disabled or older.
    if (-not (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue)) {
        . (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'scripts\FileDoCli.ps1')
    }

    if (-not $Identity) { $Identity = Join-Path $PSScriptRoot 'identity.json' }
    $msixVersion = Get-MsixVersion $TagVersion
    if (-not $PackagePath) { $PackagePath = Join-Path $PSScriptRoot "dist\CyrFlip-$msixVersion-x64.msix" }
    if (-not $Expiry) { $Expiry = $env:CYRFLIP_STORE_CREDENTIAL_EXPIRY }

    $storeId = $null
    try { $storeId = [string](Get-Content -LiteralPath $Identity -Raw | ConvertFrom-Json).StoreId } catch { }

    $manualLine = $null
    $code = 2
    $lines = @()
    if (-not $Shared) { $Shared = Find-SharedSubmission }
    if (-not $Shared -or (Test-FileDoPaths -Path @($Shared))[$Shared] -ne 'file') {
        $manualLine = "${Product}: Store step is manual (the shared Store submission tool is not installed)."
    }
    elseif ((Test-FileDoPaths -Path @($PackagePath))[$PackagePath] -ne 'file') {
        Write-Host "${Product}: MSIX package not found: $PackagePath"
        return 1
    }
    else {
        $sharedArgs = @{
            ProductName    = $Product
            Package        = $PackagePath
            PackageVersion = $msixVersion
            IdentityFile   = $Identity
        }
        if ($ListingJsonPath) {
            $sharedArgs.ListingJson = $ListingJsonPath
            $sharedArgs.ListingPath = 'json-metadata'
            if ($TargetFields -and $TargetFields.Count -gt 0) { $sharedArgs.Fields = $TargetFields }
            $sharedArgs.ReplaceExisting = $true
        }
        else {
            $sharedArgs.ListingPath = 'none'
        }
        if ($Expiry) { $sharedArgs.CredentialExpiry = $Expiry }
        if ($DoResumeDraft) { $sharedArgs.ResumeChannelDraft = $true }
        if ($KnownChannelIds -and $KnownChannelIds.Count -gt 0) { $sharedArgs.ChannelSubmissionIds = $KnownChannelIds }
        if ($DoCommit) { $sharedArgs.Commit = $true }
        if ($DoPoll) { $sharedArgs.Poll = $true }

        $savedPreference = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $global:LASTEXITCODE = 0
            $lines = @(& $Shared @sharedArgs 2>&1 | ForEach-Object { "$_" })
            $code = [int]$global:LASTEXITCODE
        }
        catch {
            $manualLine = "${Product}: Store step is manual (the shared Store submission tool failed to run)."
            $code = 2
        }
        finally { $ErrorActionPreference = $savedPreference }

        if (-not $manualLine -and $code -notin @(0, 1, 2)) {
            $manualLine = "${Product}: Store step is manual (the shared Store submission tool ended with an unexpected exit)."
            $code = 2
        }
        if (-not $manualLine -and $code -eq 2 -and @($lines | Where-Object { $_ -match 'Store step is manual' }).Count -eq 0) {
            $manualLine = "${Product}: Store step is manual (channel unavailable)."
        }
    }

    $mode = if ($code -eq 0) {
        if ($DoCommit) { 'committed' } else { 'prepared' }
    }
    elseif ($code -eq 1) { 'refused' }
    else { 'manual' }

    if ($Evidence) {
        $record = [ordered]@{
            checkedAt       = (Get-Date).ToUniversalTime().ToString('o')
            product         = $Product
            storeId         = $storeId
            msixVersion     = $msixVersion
            commitRequested = [bool]$DoCommit
            mode            = $mode
            exit            = $code
        }
        try {
            $folder = Split-Path -Parent $Evidence
            if ($folder -and (Test-FileDoPaths -Path @($folder))[$folder] -eq 'none') {
                New-FileDoDirectory -Path $folder -Permanent
            }
            Write-FileDoText -Path $Evidence -Content ((ConvertTo-Json $record -Compress) + "`n") -Mode Append
        }
        catch { Write-Host "Store submission: the evidence line could not be written ($($_.Exception.GetType().Name))." }
    }

    if ($AsJson) {
        $outObj = [ordered]@{
            mode            = $mode
            checkedAt       = (Get-Date).ToUniversalTime().ToString('o')
            product         = $Product
            storeId         = $storeId
            msixVersion     = $msixVersion
            commitRequested = [bool]$DoCommit
            exit            = $code
        }
        if ($manualLine) { $outObj.message = $manualLine }
        elseif ($lines.Count -gt 0) { $outObj.message = ($lines | Where-Object { $_.Trim() } | Select-Object -First 1) }
        (ConvertTo-Json -InputObject $outObj -Depth 4 -Compress) | Write-Output
    }
    else {
        if ($manualLine) { Write-Host $manualLine }
        else { foreach ($line in $lines) { if ($line.Trim()) { Write-Host $line } } }
    }
    return $code
}

if ($MyInvocation.InvocationName -ne '.') {
    exit (Invoke-CyrFlipStoreSubmission -TagVersion $Version -PackagePath $Package -Identity $IdentityFile `
            -Product $ProductName -ListingJsonPath $ListingJson -TargetFields $Fields `
            -DoReplace ([bool]$ReplaceExisting) -DoCommit ([bool]$Commit) `
            -DoResumeDraft ([bool]$ResumeChannelDraft) -KnownChannelIds $ChannelSubmissionIds `
            -DoPoll ([bool]$Poll) -Expiry $CredentialExpiry -Evidence $EvidenceFile `
            -Shared $SubmissionScript -AsJson ([bool]$Json))
}
