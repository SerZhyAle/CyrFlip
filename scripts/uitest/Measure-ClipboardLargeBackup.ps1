<#
.SYNOPSIS
Large clipboard backup behaviour (ticket CYRFLP-0061, scene SC12): proves that when another
process holds a large image (under and over the 64 MB cap) or a 200 MB file list (CF_HDROP,
over the 64 MB cap) on the clipboard, CyrFlip's BackupClipboard stays bounded, does not mark the
backup unreadable (S0032 FP2-2 / S0066 L-10), skips oversized payloads without OOM, and leaves the
clipboard intact.

.DESCRIPTION
Desktop-bound and borrows the real clipboard: backs up the user's clipboard first with CyrFlip's
own BackupClipboard, refuses to start (exit 2) when it cannot be read or holds only uncarriable
formats, and restores it in finally.

Not run between releases in headless passes (borrows the real clipboard and stages a 200 MB
clipboard payload); operator-run on a quiet desktop.

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-ClipboardLargeBackup.ps1
.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-ClipboardLargeBackup.ps1 -OversizeFilesMb 200 -OutJson temp\CYRFLP-0061\sc12.json
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 60)][int]$ImageMb = 2,
    [ValidateRange(65, 256)][int]$OversizeImageMb = 65,
    [ValidateRange(65, 256)][int]$OversizeFilesMb = 200,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath,
    [string]$OutJson
)

$ErrorActionPreference = 'Stop'
$fileDoCli = Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1'
. $fileDoCli
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'uitest/Measure-ClipboardLargeBackup'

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

$sysInfo = Get-FileDoSystemInfo
$cpu = if ($sysInfo -and $sysInfo.processorName) { ([string]$sysInfo.processorName).Trim() } else { (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim() }
$ramBytes = if ($sysInfo -and $sysInfo.totalPhysicalBytes) { [double]$sysInfo.totalPhysicalBytes } else { [double](Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory }
$ramGb = [math]::Round($ramBytes / 1GB, 1)
Write-Host "machine: $env:COMPUTERNAME | $cpu | $ramGb GB | Windows $([Environment]::OSVersion.Version)"
$exeVersion = (Get-FileDoFileVersion -Path $exe).FileVersion
Write-Host "exe:     $exe $exeVersion"

$probe = @'
param($Exe, [int]$ImageMb, [int]$OversizeImageMb, [int]$OversizeFilesMb, [string]$FileDoCliPath)
$ErrorActionPreference = 'Stop'
. $FileDoCliPath
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$bf = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType("CyrFlip.$name", $true) }

$tHandler   = T 'ClipboardHandler'
$tClipboard = T 'Win32Clipboard'
$tFormats   = T 'ClipboardFormats'
$tDiagLog   = T 'DiagnosticLog'

$logFolder = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc12-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $logFolder
$tDiagLog.GetProperty('OverrideFolder', $bf).SetValue($null, $logFolder)

if (-not ('Sc12Clip' -as [type])) {
    Add-Type -TypeDefinition '
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class Sc12Clip {
    [DllImport("user32.dll")] public static extern int CountClipboardFormats();
    [DllImport("user32.dll")] public static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetClipboardData(uint format, IntPtr mem);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GlobalLock(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr h);

    public static byte[] MakeDib(int totalBytes) {
        if (totalBytes < 40) totalBytes = 40;
        byte[] buf = new byte[totalBytes];
        BitConverter.GetBytes(40).CopyTo(buf, 0);          // biSize
        BitConverter.GetBytes(1024).CopyTo(buf, 4);        // biWidth
        BitConverter.GetBytes(1).CopyTo(buf, 8);           // biHeight
        BitConverter.GetBytes((short)1).CopyTo(buf, 12);   // biPlanes
        BitConverter.GetBytes((short)32).CopyTo(buf, 14);  // biBitCount
        return buf;
    }

    public static bool StageRaw(uint mainFormat, int totalBytes, bool isHdrop, uint excludeFmt, uint historyFmt) {
        if (!OpenClipboard(IntPtr.Zero)) return false;
        try {
            if (!EmptyClipboard()) return false;
            IntPtr hMain = GlobalAlloc(0x0002, (UIntPtr)(ulong)totalBytes); // GMEM_MOVEABLE
            if (hMain == IntPtr.Zero) return false;
            IntPtr p = GlobalLock(hMain);
            if (p == IntPtr.Zero) { GlobalFree(hMain); return false; }
            try {
                byte[] chunk = new byte[4096];
                if (!isHdrop) {
                    byte[] hdr = MakeDib(40);
                    Marshal.Copy(hdr, 0, p, hdr.Length);
                } else {
                    byte[] hdr = new byte[20];
                    BitConverter.GetBytes(20).CopyTo(hdr, 0); // DROPFILES.pFiles
                    BitConverter.GetBytes(1).CopyTo(hdr, 16); // fWide = true
                    Marshal.Copy(hdr, 0, p, hdr.Length);
                    byte[] entry = Encoding.Unicode.GetBytes("C:\\Windows\\System32\\notepad.exe\0");
                    int pos = 20;
                    while (pos + entry.Length + 2 <= totalBytes) {
                        Marshal.Copy(entry, 0, IntPtr.Add(p, pos), entry.Length);
                        pos += entry.Length;
                    }
                    // Trailing zero bytes already form the terminating NUL.
                    Marshal.Copy(chunk, 0, IntPtr.Add(p, pos), Math.Min(chunk.Length, totalBytes - pos));
                }
            }
            finally { GlobalUnlock(hMain); }
            if (SetClipboardData(mainFormat, hMain) == IntPtr.Zero) { GlobalFree(hMain); return false; }

            IntPtr hEx = GlobalAlloc(0x0002, (UIntPtr)1);
            IntPtr pEx = GlobalLock(hEx);
            Marshal.WriteByte(pEx, 1);
            GlobalUnlock(hEx);
            if (SetClipboardData(excludeFmt, hEx) == IntPtr.Zero) GlobalFree(hEx);

            IntPtr hHist = GlobalAlloc(0x0002, (UIntPtr)4);
            IntPtr pHist = GlobalLock(hHist);
            Marshal.WriteInt32(pHist, 0);
            GlobalUnlock(hHist);
            if (SetClipboardData(historyFmt, hHist) == IntPtr.Zero) GlobalFree(hHist);

            return true;
        }
        finally { CloseClipboard(); }
    }
}
'
}

$backupMethod  = $tHandler.GetMethod('BackupClipboard', $bf, $null, [Type[]]@(), $null)
$restorePayloadsMethod = $tHandler.GetMethod('RestorePayloads', $bf)
$restoreMethod = $tClipboard.GetMethod('Restore', $bf)
$clearMethod   = $tClipboard.GetMethod('TryClear', $bf)

$userBackup = $backupMethod.Invoke($null, @())
if ($userBackup.Unreadable) {
    Write-Output 'ABORT|unreadable|Your clipboard could not be read (another program holds it).'
    exit 2
}
if (-not $userBackup.HasContent -and [Sc12Clip]::CountClipboardFormats() -gt 0) {
    Write-Output 'ABORT|uncarriable|Your clipboard holds only formats this check cannot hand back.'
    exit 2
}
$userPayloads = $restorePayloadsMethod.Invoke($null, @($userBackup))
if (-not $restoreMethod -or -not $clearMethod -or $userPayloads -isnot [System.Collections.IList]) {
    throw 'The clipboard hand-back could not be prepared.'
}

$CF_DIB = [uint32]8
$CF_HDROP = [uint32]15
$ExcludeFromMonitor = [uint32]$tFormats.GetField('ExcludeFromMonitor', $bf).GetValue($null)
$CanIncludeInHistory = [uint32]$tFormats.GetField('CanIncludeInHistory', $bf).GetValue($null)

$cases = @(
    @{ Name = 'dib-under-cap';   Format = $CF_DIB;   Bytes = $ImageMb * 1024 * 1024;         IsHdrop = $false; ExpectCarried = $true }
    @{ Name = 'dib-over-cap';    Format = $CF_DIB;   Bytes = $OversizeImageMb * 1024 * 1024; IsHdrop = $false; ExpectCarried = $false }
    @{ Name = 'hdrop-over-cap';  Format = $CF_HDROP; Bytes = $OversizeFilesMb * 1024 * 1024; IsHdrop = $true;  ExpectCarried = $false }
)

try {
    foreach ($c in $cases) {
        if (-not [Sc12Clip]::StageRaw($c.Format, $c.Bytes, $c.IsHdrop, $ExcludeFromMonitor, $CanIncludeInHistory)) {
            throw "Could not stage clipboard payload for $($c.Name)."
        }
        Start-Sleep -Milliseconds 50
        $seqBefore = [Sc12Clip]::GetClipboardSequenceNumber()

        [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect()
        $heapBefore = [GC]::GetTotalMemory($true)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $bk = $backupMethod.Invoke($null, @())
        $elapsedMs = $sw.Elapsed.TotalMilliseconds
        $heapHeld = [GC]::GetTotalMemory($true) - $heapBefore

        $unreadable = [bool]$bk.Unreadable
        $carriedBytes = if ($c.IsHdrop) {
            if ($null -ne $bk.Files) { $bk.Files.Length } else { -1 }
        } else {
            if ($null -ne $bk.Image) { $bk.Image.Length } else { -1 }
        }
        $seqAfter = [Sc12Clip]::GetClipboardSequenceNumber()
        $stillAvailable = [Sc12Clip]::IsClipboardFormatAvailable($c.Format)
        $bk = $null

        'ROW|{0}|{1}|{2:F1}|{3}|{4}|{5}|{6}|{7}' -f $c.Name, $c.Bytes, $elapsedMs, $unreadable, $carriedBytes, $heapHeld, ($seqAfter -eq $seqBefore), $stillAvailable
        [void]$clearMethod.Invoke($null, @())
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

$work = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc12-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $work -Permanent
try {
    $probeFile = Join-Path $work 'sc12-probe.ps1'
    Write-FileDoText -Path $probeFile -Content ($probe + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $lines = & $ps51 -sta -NoProfile -ExecutionPolicy Bypass -File $probeFile -Exe $exe -ImageMb $ImageMb -OversizeImageMb $OversizeImageMb -OversizeFilesMb $OversizeFilesMb -FileDoCliPath $fileDoCli 2>&1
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
        if ($p.Count -ne 9 -or $p[0] -ne 'ROW') { continue }
        [pscustomobject]@{
            Case           = $p[1]
            Bytes          = [long]$p[2]
            BackupMs       = [double]$p[3]
            Unreadable     = [bool]::Parse($p[4])
            CarriedBytes   = [long]$p[5]
            HeapDeltaBytes = [long]$p[6]
            SeqUnchanged   = [bool]::Parse($p[7])
            FormatKept     = [bool]::Parse($p[8])
        }
    }

    Write-Host ''
    Write-Host ('{0,-16} {1,12} {2,10} {3,11} {4,12} {5,10} {6,8}' -f 'case', 'payload MB', 'backup ms', 'unreadable', 'carried MB', 'heap MB', 'intact')
    foreach ($r in $rows) {
        $carriedMb = if ($r.CarriedBytes -ge 0) { '{0:F1}' -f ($r.CarriedBytes / 1MB) } else { 'skipped' }
        Write-Host ('{0,-16} {1,12:F1} {2,10:F1} {3,11} {4,12} {5,10:F1} {6,8}' -f $r.Case, ($r.Bytes / 1MB), $r.BackupMs, $r.Unreadable, $carriedMb, ($r.HeapDeltaBytes / 1MB), ($r.SeqUnchanged -and $r.FormatKept))
        if ($r.Unreadable) {
            Add-CheckFinding -Severity fail -Name "unreadable-$($r.Case)" -Reason "expected: Unreadable=False | actual: True"
        }
        if ($r.Case -eq 'dib-under-cap' -and $r.CarriedBytes -ne $r.Bytes) {
            Add-CheckFinding -Severity fail -Name 'dib-under-cap-size' -Reason "expected: $($r.Bytes) bytes carried | actual: $($r.CarriedBytes)"
        }
        if ($r.Case -ne 'dib-under-cap' -and $r.CarriedBytes -ne -1) {
            Add-CheckFinding -Severity fail -Name "oversize-not-skipped-$($r.Case)" -Reason "expected: oversized payload skipped (-1) | actual: $($r.CarriedBytes) bytes"
        }
        if ($r.Case -ne 'dib-under-cap' -and $r.HeapDeltaBytes -gt 5MB) {
            Add-CheckFinding -Severity fail -Name "oversize-heap-$($r.Case)" -Reason "expected: oversized payload left unread (heap <= 5 MB) | actual: $([math]::Round($r.HeapDeltaBytes / 1MB, 1)) MB"
        }
        if (-not $r.SeqUnchanged -or -not $r.FormatKept) {
            Add-CheckFinding -Severity fail -Name "clipboard-altered-$($r.Case)" -Reason "expected: clipboard untouched | actual: seqUnchanged=$($r.SeqUnchanged) formatKept=$($r.FormatKept)"
        }
    }
    if (@($rows).Count -ne 3) {
        Add-CheckFinding -Severity fail -Name 'rows-missing' -Reason "expected: 3 rows | actual: $(@($rows).Count)"
    }

    if ($OutJson) {
        $dir = Split-Path -Parent $OutJson
        if ($dir) { New-FileDoDirectory -Path $dir -Permanent }
        [ordered]@{
            scene = 'SC12'; machine = $env:COMPUTERNAME; cpu = $cpu; ramGb = $ramGb
            exe = $exeVersion; measuredAt = (Get-Date).ToUniversalTime().ToString('o')
            rows = @($rows)
        } | ConvertTo-Json -Depth 4 | ForEach-Object { Write-FileDoText -Path $OutJson -Content ($_ + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6) }
    }
}
finally {
    Remove-FileDoItem -Path $work -Permanent -IgnoreErrors
}

Complete-Check
