<#
.SYNOPSIS
Owner-run S0072 G6 evidence collector. Run in a disposable Windows test account.
.DESCRIPTION
Exercises the real distribution operations and import preview. Never run by CI.
The packaged pass deliberately removes the package (including recorded content).
Export the original settings before starting; the finally block asks you to restore
that file through the app. Evidence files contain private hosts and program paths.
.EXAMPLE
./Test-SettingsPersistence.ps1 -Channel Unpackaged -ExePath ./bin/CyrFlip.exe -ReplacementExe ./dist/CyrFlip.exe -OriginalSettings ./original.json
.EXAMPLE
./Test-SettingsPersistence.ps1 -Channel Packaged -PackageName CyrFlip -InstallPackage ./old.msix -UpdatePackage ./new.msix -OriginalSettings ./original.json
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Unpackaged','Packaged')][string]$Channel,
    [Parameter(Mandatory)][string]$OriginalSettings,
    [string]$ExePath,
    [string]$ReplacementExe,
    [string]$PackageName,
    [string]$InstallPackage,
    [string]$UpdatePackage,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../../dist/settings-persistence')
)
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$OriginalSettings = (Resolve-Path -LiteralPath $OriginalSettings).Path
$original = (Read-FileDoFiles -Path $OriginalSettings -As Raw)[$OriginalSettings] | ConvertFrom-Json
if ($original.format -ne 'CyrFlip Settings') { throw 'Export the original profile before running this script.' }
if ($Channel -eq 'Unpackaged') {
    $ExePath = (Resolve-Path -LiteralPath $ExePath).Path
    $ReplacementExe = (Resolve-Path -LiteralPath $ReplacementExe).Path
} else {
    $InstallPackage = (Resolve-Path -LiteralPath $InstallPackage).Path
    $UpdatePackage = (Resolve-Path -LiteralPath $UpdatePackage).Path
    if (-not $PackageName) { throw 'PackageName must be the exact package identity name.' }
}
$OutputDirectory = Join-Path ([IO.Path]::GetFullPath($OutputDirectory)) (Get-Date -Format 'yyyyMMdd-HHmmss')
New-FileDoDirectory -Path $OutputDirectory -Permanent
Copy-FileDoItem -Source $OriginalSettings -Destination (Join-Path $OutputDirectory 'original.json') -Permanent
$backupFolder = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'CyrFlip/Backups'
$scenarioFolder = Join-Path $env:APPDATA 'CyrFlip/Scenarios'
$profileCaptured = $false
function Save-FolderFiles([string]$source, [string]$destination, [string]$filter) {
    New-FileDoDirectory -Path $destination -Permanent
    if ((Test-FileDoPaths -Path $source)[$source] -ne 'none') {
        Get-FileDoList -Path $source -Name $filter -Type file | ForEach-Object {
            Copy-FileDoItem -Source $_.fullPath -Destination (Join-Path $destination $_.name) -Permanent
        }
    }
}
function Restore-FolderFiles([string]$source, [string]$destination, [string]$filter) {
    $target = [IO.Path]::GetFullPath($destination).TrimEnd('\','/')
    New-FileDoDirectory -Path $target -Permanent
    Get-FileDoList -Path $target -Name $filter -Type file | ForEach-Object {
        if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($_.fullPath)) -ne $target) { throw 'Restore escaped its named folder.' }
        Remove-FileDoItem -Path $_.fullPath -Permanent
    }
    Get-FileDoList -Path $source -Name $filter -Type file | ForEach-Object {
        Copy-FileDoItem -Source $_.fullPath -Destination (Join-Path $target $_.name)
    }
}
function Checkpoint([string]$instruction) {
    Write-Host $instruction
    [void](Read-Host 'Complete this step, then press Enter')
}
function LatestBackup {
    $file = Get-FileDoList -Path $backupFolder -Name 'CyrFlip-settings-*.json' -Type file |
        Sort-Object modifiedUtc -Descending | Select-Object -First 1
    if (-not $file) { throw 'No Documents backup found. Enable backups and close CyrFlip cleanly.' }
    $doc = (Read-FileDoFiles -Path $file.fullPath -As Raw)[$file.fullPath] | ConvertFrom-Json
    if ($doc.schemaVersion -ne 2) { throw 'Expected a v2 backup.' }
    return @{ File=$file; Document=$doc }
}
function Signals($doc) {
    # These are the three deliberately edited, stable settings. Geometry changes when windows open.
    [ordered]@{
        Chord = $doc.settings.CaseHotkey
        Targets = $doc.tables.TrafficLightTargets
        Scenarios = $doc.tables.scenarios
    } | ConvertTo-Json -Depth 30 -Compress
}
function Evidence([string]$stage, $expected) {
    $backup = LatestBackup
    if ($backup.File.modifiedUtc -le $script:lastBackupWrite) { throw "$stage did not produce a new backup after clean exit." }
    $script:lastBackupWrite = $backup.File.modifiedUtc
    $actual = Signals $backup.Document
    Copy-FileDoItem -Source $backup.File.fullPath -Destination (Join-Path $OutputDirectory ($stage+'.json')) -Permanent
    if ($actual -cne $expected) { throw "$stage changed the chord, targets or scenarios." }
    $evidenceLine = "$Channel $stage PASS: CaseHotkey, TrafficLightTargets, scenarios; backup=$($backup.File.name)"
    $evidenceEnc = if ($PSVersionTable.PSEdition -eq 'Desktop') { [Text.Encoding]::Unicode } else { [Text.UTF8Encoding]::new($false) }
    Write-FileDoText -Path (Join-Path $OutputDirectory 'evidence.txt') -Content ($evidenceLine + [Environment]::NewLine) -Mode Append -Encoding $evidenceEnc
    Write-Host $evidenceLine
    if ($Channel -eq 'Unpackaged') {
        $values = Get-FileDoRegistryValues -Key 'HKCU:\Software\CyrFlip'
        [pscustomobject]@{
            CaseHotkey          = if ($values -and $values.ContainsKey('CaseHotkey')) { $values['CaseHotkey'].Value } else { $null }
            TrafficLightTargets = if ($values -and $values.ContainsKey('TrafficLightTargets')) { $values['TrafficLightTargets'].Value } else { $null }
        } | Export-Clixml -LiteralPath (Join-Path $OutputDirectory ($stage+'-registry.xml'))
        @(Get-FileDoList -Path (Join-Path $env:APPDATA 'CyrFlip/Scenarios') -Name '*.xml' -Type file |
            ForEach-Object { [pscustomobject]@{ Name = $_.name; Length = $_.sizeBytes } }) |
            Export-Clixml -LiteralPath (Join-Path $OutputDirectory ($stage+'-scenario-files.xml'))
    }
}
try {
    Checkpoint 'Use a disposable test account. Confirm its original profile is exported and no recorded content needs preserving.'
    if ($Channel -eq 'Unpackaged') {
        Checkpoint 'Close every CyrFlip instance before the backup-first profile capture.'
        $registryBefore = Get-FileDoRegistryValues -Key 'HKCU:\Software\CyrFlip'
        if ($null -eq $registryBefore) { throw 'Expected the existing profile you exported in OriginalSettings.' }
        $registryBefore | Export-Clixml -LiteralPath (Join-Path $OutputDirectory 'registry-before.xml')
        Save-FolderFiles $scenarioFolder (Join-Path $OutputDirectory 'scenarios-before') '*.xml'
        Save-FolderFiles $backupFolder (Join-Path $OutputDirectory 'backups-before') 'CyrFlip-settings-*.json'
        Copy-FileDoItem -Source $ExePath -Destination (Join-Path $OutputDirectory 'CyrFlip-before.exe') -Permanent
        $profileCaptured = $true
    }
    if ($Channel -eq 'Packaged') {
        Add-AppxPackage -Path $InstallPackage
        Checkpoint 'Launch the installed Store package from Start.'
    } else { Start-Process -FilePath $ExePath -WindowStyle Hidden }
    Checkpoint 'Set a distinctive case shortcut, add a network target and a launcher scenario. Enable backups. Close CyrFlip cleanly.'
    $baseline = LatestBackup
    if (-not $baseline.Document.settings.CaseHotkey -or -not $baseline.Document.tables.TrafficLightTargets.Count -or -not $baseline.Document.tables.scenarios.Count) {
        throw 'The baseline must contain a chord, target and scenario.'
    }
    Copy-FileDoItem -Source $baseline.File.fullPath -Destination (Join-Path $OutputDirectory 'baseline.json') -Permanent
    $script:lastBackupWrite = $baseline.File.modifiedUtc
    $expected = Signals $baseline.Document
    if ($Channel -eq 'Unpackaged') {
        Copy-FileDoItem -Source $ReplacementExe -Destination $ExePath -Replace
        Start-Process -FilePath $ExePath -WindowStyle Hidden
        Checkpoint 'Inspect the chord, target and scenario after redeploy. Close CyrFlip cleanly.'
        Evidence 'reinstall' $expected
    } else {
        Add-AppxPackage -Path $UpdatePackage
        Checkpoint 'Launch the updated package; inspect all three settings, then close CyrFlip cleanly.'
        Evidence 'update' $expected
        $package = @(Get-AppxPackage -Name $PackageName)
        if ($package.Count -ne 1) { throw 'Expected exactly one package with the supplied identity.' }
        Remove-AppxPackage -Package $package[0].PackageFullName
        if ((Test-FileDoPaths -Path $baseline.File.fullPath)[$baseline.File.fullPath] -eq 'none') { throw 'Documents backup disappeared on removal.' }
        Add-AppxPackage -Path $UpdatePackage
        Checkpoint 'Launch the reinstalled package. After the welcome tour choose Not now. Close and restart: confirm the restore offer returns, then choose Restore and Apply in the preview. Inspect all three settings and close cleanly.'
        Evidence 'uninstall-restore' $expected
    }
} finally {
    if ($profileCaptured) {
        Start-Process -FilePath $ExePath -ArgumentList '/exit' -WindowStyle Hidden -Wait
        Checkpoint 'Confirm CyrFlip has exited so the original profile can be restored.'
        $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\CyrFlip')
        try {
            foreach ($name in $key.GetValueNames()) { if (-not $registryBefore.ContainsKey($name)) { $key.DeleteValue($name) } }
            foreach ($name in $registryBefore.Keys) { $key.SetValue($name,$registryBefore[$name].Value,$registryBefore[$name].Kind) }
        } finally { $key.Dispose() }
        Restore-FolderFiles (Join-Path $OutputDirectory 'scenarios-before') $scenarioFolder '*.xml'
        Restore-FolderFiles (Join-Path $OutputDirectory 'backups-before') $backupFolder 'CyrFlip-settings-*.json'
        Copy-FileDoItem -Source (Join-Path $OutputDirectory 'CyrFlip-before.exe') -Destination $ExePath -Replace
        Write-Host "Original registry, scenarios, backups and executable restored. Private evidence: $OutputDirectory"
    } elseif ($Channel -eq 'Packaged') {
        Checkpoint "Restore the original settings through General > Import settings using $OriginalSettings. Review opt-in recording switches and restore their original values. Close the app. Evidence is private: $OutputDirectory"
    }
}
Write-Host 'settings-persistence: PASS' -ForegroundColor Green
exit 0
