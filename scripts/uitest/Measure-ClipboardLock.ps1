<#
.SYNOPSIS
Clipboard locked by another process (ticket CYRFLP-0061, scene SC08): proves that when another
process holds the clipboard open for 0.2 / 2 / 20 s, CyrFlip's 12 x 15 ms retry budget fails
fast (~180 ms), reports the clipboard unreadable, sends 0 synthesized keys (S0009 FP-5), and
leaves the prior clipboard untouched.

.DESCRIPTION
Desktop-bound and borrows the real clipboard: backs up the user's clipboard first with CyrFlip's
own BackupClipboard, refuses to start (exit 2) when it cannot be read or holds only uncarriable
formats, and restores it in finally. Uses CyrFlip.FaultStager.psm1's Start-AuditClipboardHolder
(a separate helper process holding the clipboard via its own message-only window).

Not run between releases in headless passes (borrows the real clipboard and the 20 s hold exceeds
the 5 s limit); operator-run on a quiet desktop.

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-ClipboardLock.ps1
.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-ClipboardLock.ps1 -HoldMs 200,2000 -OutJson temp\CYRFLP-0061\sc08.json
#>
[CmdletBinding()]
param(
    [int[]]$HoldMs = @(200, 2000, 20000),
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath,
    [string]$OutJson
)

$ErrorActionPreference = 'Stop'
$fileDoCli = Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1'
. $fileDoCli
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'uitest/Measure-ClipboardLock'

$exe = if ($ExePath) { $ExePath } else { Join-Path $repo "src\CyrFlip\bin\$Configuration\net48\CyrFlip_x86.exe" }
if ((Test-FileDoPaths -Path $exe)[$exe] -eq 'none') {
    Add-CheckFinding -Severity notverified -Name 'not-built' -Reason "no build at $exe"
    Complete-Check
}
$exe = (Resolve-Path -LiteralPath $exe).Path
$ps51 = Join-Path $env:SystemRoot 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
if ((Test-FileDoPaths -Path $ps51)[$ps51] -eq 'none') {
    Add-CheckFinding -Severity notverified -Name 'no-windows-powershell' -Reason 'the net48 exe is loaded by Windows PowerShell 5.1, which is missing'
    Complete-Check
}

Import-Module (Join-Path $PSScriptRoot 'CyrFlip.FaultStager.psm1') -Force

$sysInfo = Get-FileDoSystemInfo
$cpu = if ($sysInfo -and $sysInfo.processorName) { ([string]$sysInfo.processorName).Trim() } else { (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim() }
$ramBytes = if ($sysInfo -and $sysInfo.totalPhysicalBytes) { [double]$sysInfo.totalPhysicalBytes } else { [double](Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory }
$ramGb = [math]::Round($ramBytes / 1GB, 1)
Write-Host "machine: $env:COMPUTERNAME | $cpu | $ramGb GB | Windows $([Environment]::OSVersion.Version)"
$exeVersion = (Get-FileDoFileVersion -Path $exe).FileVersion
Write-Host "exe:     $exe $exeVersion"

$probe = @'
param($Exe, $FaultStagerPath, [string]$HoldList, [string]$FileDoCliPath)
$ErrorActionPreference = 'Stop'
. $FileDoCliPath
Import-Module $FaultStagerPath -Force
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$bf = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType("CyrFlip.$name", $true) }

$tHandler   = T 'ClipboardHandler'
$tClipboard = T 'Win32Clipboard'
$tFormats   = T 'ClipboardFormats'
$tDiagLog   = T 'DiagnosticLog'
$tReaderIf  = T 'IClipboardReader'
$tKeyStroke = T 'KeyStroke'

$logFolder = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc08-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $logFolder
$tDiagLog.GetProperty('OverrideFolder', $bf).SetValue($null, $logFolder)

if (-not ('Sc08Helper' -as [type])) {
    Add-Type -TypeDefinition '
using System;
using System.Runtime.InteropServices;
public sealed class Sc08KeySink {
    public int Count;
    public void Send(object strokes) { Count++; }
}
public static class Sc08Clip {
    [DllImport("user32.dll")] public static extern int CountClipboardFormats();
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
}
'
}

$backupMethod  = $tHandler.GetMethod('BackupClipboard', $bf, $null, [Type[]]@(), $null)
$restorePayloadsMethod = $tHandler.GetMethod('RestorePayloads', $bf)
$restoreMethod = $tClipboard.GetMethod('Restore', $bf)
$clearMethod   = $tClipboard.GetMethod('TryClear', $bf)
$unicodeMethod = $tClipboard.GetMethod('UnicodeBytes', $bf)
$dwordMethod   = $tClipboard.GetMethod('DwordBytes', $bf)
$tryGetText    = $tClipboard.GetMethod('TryGetText', $bf)

$userBackup = $backupMethod.Invoke($null, @())
if ($userBackup.Unreadable) {
    Write-Output 'ABORT|unreadable|Your clipboard could not be read (another program holds it).'
    exit 2
}
if (-not $userBackup.HasContent -and [Sc08Clip]::CountClipboardFormats() -gt 0) {
    Write-Output 'ABORT|uncarriable|Your clipboard holds only formats this check cannot hand back.'
    exit 2
}
$userPayloads = $restorePayloadsMethod.Invoke($null, @($userBackup))
if (-not $restoreMethod -or -not $clearMethod -or $userPayloads -isnot [System.Collections.IList]) {
    throw 'The clipboard hand-back could not be prepared.'
}

$CF_UNICODETEXT = [uint32]13
$ExcludeFromMonitor = [uint32]$tFormats.GetField('ExcludeFromMonitor', $bf).GetValue($null)
$CanIncludeInHistory = [uint32]$tFormats.GetField('CanIncludeInHistory', $bf).GetValue($null)

$reader = $tClipboard.GetProperty('Reader', $bf).GetValue($null)
$listKeyType = [System.Collections.Generic.IList[object]].GetGenericTypeDefinition().MakeGenericType(@($tKeyStroke))
$actionType = [Action[object]].GetGenericTypeDefinition().MakeGenericType(@($listKeyType))
$ctor = $tHandler.GetConstructor($bf, $null, @($tReaderIf, $actionType), $null)

try {
    foreach ($msText in $HoldList.Split(',')) {
        $holdMs = [int]$msText
        $sentinel = "SC08 sentinel hold=$holdMs"
        $payloads = New-Object 'System.Collections.Generic.List[System.Collections.Generic.KeyValuePair[uint32,byte[]]]'
        $payloads.Add((New-Object 'System.Collections.Generic.KeyValuePair[uint32,byte[]]' -ArgumentList $CF_UNICODETEXT, ([byte[]]$unicodeMethod.Invoke($null, @($sentinel)))))
        $payloads.Add((New-Object 'System.Collections.Generic.KeyValuePair[uint32,byte[]]' -ArgumentList $ExcludeFromMonitor, ([byte[]](1))))
        $payloads.Add((New-Object 'System.Collections.Generic.KeyValuePair[uint32,byte[]]' -ArgumentList $CanIncludeInHistory, ([byte[]]$dwordMethod.Invoke($null, @([uint32]0)))))
        if (-not [bool]$restoreMethod.Invoke($null, (, $payloads))) {
            throw "Could not stage sentinel clipboard for hold=$holdMs."
        }
        Start-Sleep -Milliseconds 50
        $seqBefore = [Sc08Clip]::GetClipboardSequenceNumber()

        $holder = Start-AuditClipboardHolder -HoldMs ($holdMs + 5000)
        try {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $bk = $backupMethod.Invoke($null, @())
            $backupMs = $sw.Elapsed.TotalMilliseconds

            $sink = New-Object Sc08KeySink
            $del = [Delegate]::CreateDelegate($actionType, $sink, ([Sc08KeySink].GetMethod('Send')))
            $handler = $ctor.Invoke(@($reader, $del))

            $sw.Restart()
            $flipResult = $handler.FlipCase($false).ToString()
            $flipMs = $sw.Elapsed.TotalMilliseconds
            $keysSent = $sink.Count
        }
        finally {
            $null = Stop-AuditClipboardHolder -Holder $holder
        }

        Start-Sleep -Milliseconds 50
        $seqAfter = [Sc08Clip]::GetClipboardSequenceNumber()
        $textArgs = [object[]]@('')
        $gotOk = [bool]$tryGetText.Invoke($null, $textArgs)
        $intact = ($gotOk -and $textArgs[0] -eq $sentinel -and $seqAfter -eq $seqBefore)

        'ROW|{0}|{1:F1}|{2}|{3:F1}|{4}|{5}|{6}' -f $holdMs, $backupMs, $bk.Unreadable, $flipMs, $flipResult, $keysSent, $intact
    }
}
finally {
    $handedBack = $false
    for ($attempt = 0; $attempt -lt 5 -and -not $handedBack; $attempt++) {
        try {
            $handedBack = if ($userPayloads.Count -gt 0) { [bool]$restoreMethod.Invoke($null, (, $userPayloads)) }
                          else { [bool]$clearMethod.Invoke($null, @()) }
        }
        catch { $handedBack = $false }
        if (-not $handedBack) { Start-Sleep -Milliseconds 300 }
    }
    Remove-FileDoItem -Path $logFolder -Permanent -IgnoreErrors
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc08-driver-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $work -Permanent
try {
    $probeFile = Join-Path $work 'sc08-probe.ps1'
    Write-FileDoText -Path $probeFile -Content ($probe + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $faultStager = Join-Path $PSScriptRoot 'CyrFlip.FaultStager.psm1'
    $lines = & $ps51 -sta -NoProfile -ExecutionPolicy Bypass -File $probeFile -Exe $exe -FaultStagerPath $faultStager -HoldList ($HoldMs -join ',') -FileDoCliPath $fileDoCli 2>&1
    $exitCode = $LASTEXITCODE
    foreach ($l in $lines) {
        if ("$l" -match '^ABORT\|([^|]+)\|(.+)$') {
            Add-CheckFinding -Severity notverified -Name $Matches[1] -Reason $Matches[2]
            Complete-Check
        }
    }
    if ($exitCode -ne 0) {
        Add-CheckFinding -Severity fail -Name 'probe-run' -Reason ("the probe failed (exit $exitCode): " + (($lines | Select-Object -Last 6) -join ' | '))
        Complete-Check
    }

    $rows = foreach ($l in $lines) {
        $p = "$l".Split('|')
        if ($p.Count -ne 8 -or $p[0] -ne 'ROW') { continue }
        [pscustomobject]@{
            HoldMs     = [int]$p[1]
            BackupMs   = [double]$p[2]
            Unreadable = [bool]::Parse($p[3])
            FlipMs     = [double]$p[4]
            FlipResult = $p[5]
            KeysSent   = [int]$p[6]
            Intact     = [bool]::Parse($p[7])
        }
    }

    Write-Host ''
    Write-Host ('{0,10} {1,10} {2,11} {3,10} {4,10} {5,6} {6,7}' -f 'hold ms', 'backup ms', 'unreadable', 'flip ms', 'result', 'keys', 'intact')
    foreach ($r in $rows) {
        Write-Host ('{0,10} {1,10:F1} {2,11} {3,10:F1} {4,10} {5,6} {6,7}' -f $r.HoldMs, $r.BackupMs, $r.Unreadable, $r.FlipMs, $r.FlipResult, $r.KeysSent, $r.Intact)
        if (-not $r.Unreadable) {
            Add-CheckFinding -Severity fail -Name "backup-not-unreadable-$($r.HoldMs)" -Reason "expected: Unreadable=True | actual: $($r.Unreadable)"
        }
        if ($r.FlipResult -ne 'Failed') {
            Add-CheckFinding -Severity fail -Name "flip-result-$($r.HoldMs)" -Reason "expected: Failed | actual: $($r.FlipResult)"
        }
        if ($r.KeysSent -ne 0) {
            Add-CheckFinding -Severity fail -Name "keys-sent-$($r.HoldMs)" -Reason "expected: 0 synthesized keys on unreadable clipboard (FP-5) | actual: $($r.KeysSent)"
        }
        if ($r.FlipMs -gt 1500) {
            Add-CheckFinding -Severity fail -Name "bounded-wait-$($r.HoldMs)" -Reason "expected: bounded <= 1500 ms (12x15 ms retry) | actual: $($r.FlipMs) ms"
        }
        if (-not $r.Intact) {
            Add-CheckFinding -Severity fail -Name "clipboard-lost-$($r.HoldMs)" -Reason 'expected: prior clipboard intact after lock release | actual: changed or lost'
        }
    }
    if (@($rows).Count -ne $HoldMs.Count) {
        Add-CheckFinding -Severity fail -Name 'rows-missing' -Reason "expected: $($HoldMs.Count) rows | actual: $(@($rows).Count)"
    }

    if ($OutJson) {
        $dir = Split-Path -Parent $OutJson
        if ($dir) { New-FileDoDirectory -Path $dir -Permanent }
        [ordered]@{
            scene = 'SC08'; machine = $env:COMPUTERNAME; cpu = $cpu; ramGb = $ramGb
            exe = $exeVersion; measuredAt = (Get-Date).ToUniversalTime().ToString('o')
            rows = @($rows)
        } | ConvertTo-Json -Depth 4 | ForEach-Object { Write-FileDoText -Path $OutJson -Content ($_ + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6) }
    }
}
finally {
    Remove-FileDoItem -Path $work -Permanent -IgnoreErrors
}

Complete-Check
