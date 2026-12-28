#requires -Version 7.0
<#
.SYNOPSIS
    Registers, queries, or removes the CyrFlip-Nightly-Tests Windows Scheduled Task (CYRFLP-0243 item C).
#>
[CmdletBinding()]
param(
    [string] $TaskName = 'CyrFlip-Nightly-Tests',
    [string] $Time = '03:15',
    [switch] $Unregister,
    [switch] $Status
)
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$Runner = Join-Path $RepoRoot 'scripts\release\Invoke-NightlyTests.ps1'

if ($Status) {
    $t = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if (-not $t) {
        Write-Host "${TaskName}: not registered"
        exit 1
    }
    Write-Host "${TaskName}: $($t.State)"
    exit 0
}

if ($Unregister) {
    $existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($existing) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Host "Unregistered scheduled task '$TaskName'."
    }
    else {
        Write-Host "Scheduled task '$TaskName' was not present."
    }
    exit 0
}

. (Join-Path $RepoRoot 'scripts\FileDoCli.ps1')
if ((Test-FileDoPaths -Path $Runner)[$Runner] -ne 'file') {
    throw "Nightly runner script not found: $Runner"
}

$pwshPath = (Get-Command pwsh -ErrorAction Stop).Source
$argLine = "-NoProfile -NonInteractive -WindowStyle Hidden -File `"$Runner`""
$action = New-ScheduledTaskAction -Execute $pwshPath -Argument $argLine -WorkingDirectory $RepoRoot
$trigger = New-ScheduledTaskTrigger -Daily -At $Time
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -DontStopIfGoingOnBatteries -AllowStartIfOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 1)
$userId = "$env:USERDOMAIN\$env:USERNAME"
$principal = New-ScheduledTaskPrincipal -UserId $userId -LogonType Interactive -RunLevel Limited

Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings -Principal $principal `
    -Description 'Unattended nightly full build, static gates, and test suite for CyrFlip (CYRFLP-0243 item C).' -Force | Out-Null

$registered = Get-ScheduledTask -TaskName $TaskName -ErrorAction Stop
Write-Host "Registered scheduled task '$($registered.TaskName)' at $Time (State=$($registered.State))."
exit 0
