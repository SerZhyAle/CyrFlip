<#
.SYNOPSIS
Stage-only live end-to-end verification for ticket CYRFLP-0230 (`window list --all`, `window wait --dialog`,
`window read --kind/--window-handle`, `tray list`, and `tray open` including Windows 11 hidden overflow auto-open).

.DESCRIPTION
Runs on a Windows stage VM (STAGING / STAGING2) via windows-stage.ps1, never on the owner's desktop.
Exercises:
  1. Share Manager modal dialog: `window list --program FastMediaSorterCompanion --all --json` reports
     `kind: "dialog"`, `ownerHandle` / `ownerTitle` of the main window, and `blocksOwner: true`
     (with the main window disabled while blocked). Also checks `--kind dialog`.
  2. CyrFlip hidden tray icon + Windows 11 overflow auto-open: with the overflow flyout closed,
     `tray list --program CyrFlip --json` reports `hidden: true`; `tray open --program CyrFlip --button right --json`
     sets `overflowOpened: true`, `menuOpen: true`, and returns `menuHandle`; `window read` by `--window-handle`
     and by `--program CyrFlip --kind menu` lists `"Settings..."` and `"Exit"`.
  3. Dialog wait: a timed WinForms MessageBox ends `window wait --window-pid <pid> --dialog --json` with
     `kind: "dialog"`, title, body `text`, `buttons`, `blocksOwner: true`, and `ownerTitle`.
     Bonus 3B verifies a password field inside a modal dialog is never exposed in `data.text`.

On the stage, push scripts\FileDoCli.ps1 with this script (it loads it).

Exit codes (CHECK-VERDICT):
  0  PASS
  1  FAIL
  2  COULD NOT VERIFY

Verdict line:
  tray-and-tree: PASS|FAIL|COULD NOT VERIFY (<n>)
#>
[CmdletBinding()]
param(
    [string]$CyrFlipDir = 'temp\compile\x64',
    [string]$CliComPath = 'temp\compile\cli\cyrflip.com',
    [string]$ShareManagerExe = 'temp\CYRFLP-0230\stage-push\FastMediaSorterCompanion.exe',
    [string]$OutDir = 'dist\uitest\tray-and-tree'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')

function Test-Made([string]$Path) { (Test-FileDoPaths -Path $Path)[$Path] -ne 'none' }
function Stop-ByName([string]$Name) {
    foreach ($row in @(Get-FileDoProcesses -Name $Name)) {
        try { Stop-FileDoProcess -Id $row.pid -Name $row.name }
        catch { Write-Warning "Could not stop $($row.name) $($row.pid): $($_.Exception.Message)" }
    }
}

$workRoot = (Get-Location).Path
function Resolve-LocalPath([string]$p) {
    if ([System.IO.Path]::IsPathRooted($p)) { return $p }
    return (Join-Path $workRoot $p)
}

$cyrFlipDirAbs = Resolve-LocalPath $CyrFlipDir
$cyrFlipExe = Join-Path $cyrFlipDirAbs 'CyrFlip.exe'
$cliComSrc = Resolve-LocalPath $CliComPath
$cyrFlipCom = Join-Path $cyrFlipDirAbs 'cyrflip.com'
$shareMgrAbs = Resolve-LocalPath $ShareManagerExe
$outAbs = Resolve-LocalPath $OutDir

New-FileDoDirectory -Path $outAbs -Permanent
$logPath = Join-Path $outAbs 'stage-log.txt'
$reportPath = Join-Path $outAbs 'stage-report.json'
Remove-FileDoItem -Path $logPath -Permanent -IgnoreErrors

function Log([string]$msg) {
    $line = '[{0}] {1}' -f (Get-Date -Format 'HH:mm:ss.fff'), $msg
    Write-Host $line
    Write-FileDoText -Path $logPath -Content ($line + [Environment]::NewLine) -Mode Append
}
# The evidence files carry a UTF-8 BOM.
function Save-Out([string]$Name, [string]$Text) { Write-FileDoText -Path (Join-Path $outAbs $Name) -Content $Text -Bom }

if (-not (Test-Made $cyrFlipExe)) {
    Log "Missing CyrFlip.exe at $cyrFlipExe"
    Write-Host 'tray-and-tree: COULD NOT VERIFY (1)'
    exit 2
}
if (-not (Test-Made $cliComSrc)) {
    Log "Missing cyrflip.com at $cliComSrc"
    Write-Host 'tray-and-tree: COULD NOT VERIFY (1)'
    exit 2
}
if (-not (Test-Made $shareMgrAbs)) {
    Log "Missing Share Manager exe at $shareMgrAbs"
    Write-Host 'tray-and-tree: COULD NOT VERIFY (1)'
    exit 2
}

if (-not ('TrayTreeWin32' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class TrayTreeWin32 {
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
    public const byte VK_ESCAPE = 0x1B;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

    public static string GetForegroundClass() {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return "";
        var sb = new System.Text.StringBuilder(128);
        GetClassName(fg, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool IsTaskbarForeground() {
        IntPtr tb = FindWindow("Shell_TrayWnd", null);
        return tb != IntPtr.Zero && GetForegroundWindow() == tb;
    }

    public static string FocusTaskbarNeutral() {
        IntPtr tb = FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero) return "no-taskbar";
        RECT r;
        if (!GetWindowRect(tb, out r)) return "no-rect";
        int x = r.Left + (int)((r.Right - r.Left) * 0.20);
        int y = r.Top + (r.Bottom - r.Top) / 2;
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(40);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(40);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(250);
        return string.Format("click=({0},{1}) fg=0x{2:X} cls='{3}'", x, y, GetForegroundWindow().ToInt64(), GetForegroundClass());
    }

    public static void SendEscape() {
        keybd_event(VK_ESCAPE, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(30);
        keybd_event(VK_ESCAPE, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    public static void ClickNeutralCorner() {
        SetCursorPos(40, 40);
        System.Threading.Thread.Sleep(30);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(30);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public static bool IsOverflowVisible() {
        IntPtr win11 = FindWindow("TopLevelWindowForOverflowXamlIsland", null);
        if (win11 != IntPtr.Zero && IsWindowVisible(win11)) return true;
        IntPtr win10 = FindWindow("NotifyIconOverflowWindow", null);
        if (win10 != IntPtr.Zero && IsWindowVisible(win10)) return true;
        return false;
    }
}
'@
}
[void][TrayTreeWin32]::SetProcessDpiAwarenessContext([TrayTreeWin32]::DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)

Copy-FileDoItem -Source $cliComSrc -Destination $cyrFlipCom -Replace -Permanent

function Invoke-CyrFlip {
    param(
        [string[]]$CliArgs,
        [int]$TimeoutSec = 30
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $argStr = ($CliArgs | ForEach-Object {
        if ($_ -eq '') { '""' }
        elseif ($_ -match '[\s"]') { '"' + ($_ -replace '\\(?=\\*"|$)', '$0$0' -replace '"', '\"') + '"' }
        else { $_ }
    }) -join ' '
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $cyrFlipCom
    $psi.Arguments = $argStr
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

    $p = [System.Diagnostics.Process]::Start($psi)
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($TimeoutSec * 1000)) {
        try { $p.Kill() } catch {}
        $sw.Stop()
        return [pscustomobject]@{
            args = $CliArgs; cmd = $argStr; exitCode = -1; elapsedMs = [int]$sw.ElapsedMilliseconds
            stdout = ''; stderr = 'TIMEOUT'; json = $null
        }
    }
    $p.WaitForExit()
    $out = $outTask.GetAwaiter().GetResult().Trim()
    $err = $errTask.GetAwaiter().GetResult().Trim()
    $sw.Stop()
    $parsed = $null
    if ($out.StartsWith('{')) {
        try { $parsed = $out | ConvertFrom-Json } catch {}
    }
    return [pscustomobject]@{
        args = $CliArgs; cmd = $argStr; exitCode = $p.ExitCode; elapsedMs = [int]$sw.ElapsedMilliseconds
        stdout = $out; stderr = $err; json = $parsed
    }
}

$checks = [System.Collections.Generic.List[object]]::new()
$startedProcs = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()
$tempFiles = [System.Collections.Generic.List[string]]::new()
$savedNotifyProps = [System.Collections.Generic.List[object]]::new()
$failed = 0

function Add-Check([string]$id, [bool]$ok, [string]$detail, $data = $null) {
    $status = if ($ok) { 'PASS' } else { 'FAIL' }
    Log "[$status] $id - $detail"
    $checks.Add([ordered]@{ id = $id; pass = $ok; detail = $detail; data = $data })
    if (-not $ok) { $script:failed++ }
}

$regPath = 'HKCU:\Software\CyrFlip'
$regValues = Get-FileDoRegistryValues -Key $regPath
$hadRegKey = $null -ne $regValues
$regNames = @('EnableExternalCommands', 'WelcomeShown', 'UiLanguage')
$savedReg = @{}
foreach ($rn in $regNames) {
    $savedReg[$rn] = if ($hadRegKey -and $regValues.ContainsKey($rn)) {
        @{ Exists = $true; Value = $regValues[$rn].Value; Kind = $regValues[$rn].Kind }
    }
    else {
        @{ Exists = $false }
    }
}

function Start-CyrFlipTray {
    $proc = Start-Process -FilePath $cyrFlipExe -WorkingDirectory $cyrFlipDirAbs -PassThru
    $startedProcs.Add($proc)
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 500
        $st = Invoke-CyrFlip @('status', '--json') -TimeoutSec 10
        if ($st.exitCode -eq 0 -and $st.json -and "$($st.json.status)" -eq 'done') {
            return $st
        }
    }
    return $null
}

function Stop-CyrFlipTray {
    [void](Invoke-CyrFlip @('quit') -TimeoutSec 10)
    Start-Sleep -Milliseconds 800
    Stop-ByName 'CyrFlip'
    Start-Sleep -Milliseconds 300
}

function Close-OverflowIfOpen {
    if ([TrayTreeWin32]::IsOverflowVisible()) {
        [TrayTreeWin32]::SendEscape()
        Start-Sleep -Milliseconds 250
    }
    if ([TrayTreeWin32]::IsOverflowVisible()) {
        [TrayTreeWin32]::ClickNeutralCorner()
        Start-Sleep -Milliseconds 250
    }
}

$report = [ordered]@{
    dateUtc = (Get-Date).ToUniversalTime().ToString('o')
    machine = $env:COMPUTERNAME
    user = $env:USERNAME
    culture = [Globalization.CultureInfo]::CurrentUICulture.Name
    osVersion = [Environment]::OSVersion.VersionString
    cyrflipVersion = ''
    cliVersion = ''
    observations = [ordered]@{}
    checks = @()
    failedCount = 0
}

$pwshExe = (Get-FileDoProcesses -Id $PID | Select-Object -First 1).path

try {
    Log '=== CYRFLP-0230 Test-TrayAndTree.ps1 ==='
    Log "Machine=$($report.machine) OS=$($report.osVersion) Culture=$($report.culture)"
    Log "CyrFlipExe=$cyrFlipExe ShareManagerExe=$shareMgrAbs OutDir=$outAbs"

    Stop-CyrFlipTray

    if (-not $hadRegKey) { New-Item -Path $regPath -Force | Out-Null }
    Set-ItemProperty -LiteralPath $regPath -Name 'EnableExternalCommands' -Value 1 -Type DWord
    Set-ItemProperty -LiteralPath $regPath -Name 'WelcomeShown' -Value 1 -Type DWord
    Set-ItemProperty -LiteralPath $regPath -Name 'UiLanguage' -Value 'en' -Type String
    Log 'Configured HKCU:\Software\CyrFlip (EnableExternalCommands=1, WelcomeShown=1, UiLanguage=en)'

    $st = Start-CyrFlipTray
    $ready = ($null -ne $st)
    $cyrflipPid = if ($ready) { [int]$st.json.data.pid } else { 0 }
    if ($ready) { $report.cyrflipVersion = "$($st.json.data.version)" }
    Add-Check 'setup.tray-ready' $ready "ready=$ready pid=$cyrflipPid version=$($report.cyrflipVersion)"
    if (-not $ready) { throw 'CyrFlip tray copy did not become ready.' }

    $ver = Invoke-CyrFlip @('version', '--json')
    Log "version: exit=$($ver.exitCode) $($ver.stdout)"

    $cmds = Invoke-CyrFlip @('commands', '--json')
    $requiredVerbs = @('tray list', 'tray open', 'window list', 'window wait', 'window read', 'control press')
    $missingVerbs = @()
    $manifestObj = $null
    if ($cmds.exitCode -eq 0 -and $cmds.json) {
        if ($cmds.json.PSObject.Properties['data'] -and $cmds.json.data) { $manifestObj = $cmds.json.data }
        elseif ($cmds.json.PSObject.Properties['commands']) { $manifestObj = $cmds.json }
    }
    if ($null -ne $manifestObj -and $manifestObj.PSObject.Properties['commands']) {
        if ($manifestObj.PSObject.Properties['cliVersion']) { $report.cliVersion = "$($manifestObj.cliVersion)" }
        $allVerbNames = @($manifestObj.commands | ForEach-Object { "$($_.name)" })
        $missingVerbs = @($requiredVerbs | Where-Object { $allVerbNames -notcontains $_ })
    }
    else {
        $missingVerbs = $requiredVerbs
    }
    Add-Check 'setup.commands-manifest' ($cmds.exitCode -eq 0 -and $missingVerbs.Count -eq 0) "exit=$($cmds.exitCode) cliVersion=$($report.cliVersion) missing=$($missingVerbs -join ',')"

    # ------------------------------------------------------------------
    # Observation 1: Share Manager modal dialog
    # ------------------------------------------------------------------
    Log '=== Observation 1: Share Manager modal dialog ==='
    $smProc = Start-Process -FilePath $shareMgrAbs -ArgumentList '--show' -WorkingDirectory (Split-Path $shareMgrAbs -Parent) -PassThru
    $startedProcs.Add($smProc)
    function Safe-Data($res) {
        if ($null -eq $res -or $null -eq $res.json) { return $null }
        if ($res.json.PSObject.Properties['data']) { return $res.json.data }
        return $null
    }

    $smWait = Invoke-CyrFlip @('window', 'wait', '--program', 'FastMediaSorterCompanion', '--timeout-ms', '25000', '--json') -TimeoutSec 35
    $smWaitData = Safe-Data $smWait
    Log "SM window wait: exit=$($smWait.exitCode) elapsedMs=$(if ($smWaitData -and $smWaitData.PSObject.Properties['elapsedMs']) { $smWaitData.elapsedMs } else { '' })"
    Add-Check 'obs1.sm-wait' ($smWait.exitCode -eq 0) "exit=$($smWait.exitCode)"
    Start-Sleep -Milliseconds 1200

    $smAllBefore = Invoke-CyrFlip @('window', 'list', '--program', 'FastMediaSorterCompanion', '--all', '--json')
    Save-Out 'obs1-sm-list-before.json' $smAllBefore.stdout
    $smMain = $null
    if ($smAllBefore.exitCode -eq 0 -and $smAllBefore.json -and $smAllBefore.json.data.windows) {
        $smMain = @($smAllBefore.json.data.windows | Where-Object { "$($_.kind)" -eq 'main' }) | Select-Object -First 1
        if ($null -eq $smMain) { $smMain = @($smAllBefore.json.data.windows) | Select-Object -First 1 }
    }
    $mainHandle = if ($smMain) { "$($smMain.handle)" } else { '' }
    $mainTitle = if ($smMain) { "$($smMain.title)" } else { '' }
    Log "SM main window: handle=$mainHandle title='$mainTitle' trayIconCount=$(if ($smAllBefore.json -and $smAllBefore.json.data.PSObject.Properties['trayIconCount']) { $smAllBefore.json.data.trayIconCount } else { 'n/a' })"
    Add-Check 'obs1.sm-main' ($null -ne $smMain -and $mainHandle -match '^0x[0-9A-Fa-f]+$') "handle=$mainHandle title='$mainTitle'"

    $smRead = Invoke-CyrFlip @('window', 'read', '--program', 'FastMediaSorterCompanion', '--json')
    Save-Out 'obs1-sm-controls.json' $smRead.stdout
    $smReadData = Safe-Data $smRead
    Log "SM window read: exit=$($smRead.exitCode) count=$(if ($smReadData -and $smReadData.PSObject.Properties['controls']) { @($smReadData.controls).Count } else { 0 })"

    function Find-ModalInShareManager {
        param([string]$expectedOwner)
        $res = Invoke-CyrFlip @('window', 'list', '--program', 'FastMediaSorterCompanion', '--all', '--json')
        if ($res.exitCode -ne 0 -or -not $res.json -or -not $res.json.data.windows) {
            return @{ res = $res; dialog = $null; main = $null }
        }
        $wins = @($res.json.data.windows)
        $dlg = @($wins | Where-Object { "$($_.kind)" -eq 'dialog' }) | Select-Object -First 1
        $mn = @($wins | Where-Object { "$($_.handle)" -ieq $expectedOwner }) | Select-Object -First 1
        return @{ res = $res; dialog = $dlg; main = $mn }
    }

    function Wait-ModalInShareManager([string]$expectedOwner, [int]$waitMs = 5000) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $last = $null
        while ($sw.ElapsedMilliseconds -lt $waitMs) {
            $last = Find-ModalInShareManager -expectedOwner $expectedOwner
            if ($null -ne $last.dialog) { return $last }
            Start-Sleep -Milliseconds 250
        }
        return $last
    }

    $openedDialogResult = $null
    $triggerUsed = ''

    # Try navigating to known pages in share-main and pressing a safe modal-opening button.
    $pageAttempts = @(
        @{ navId = 'help'; navKind = 'list-item'; buttonPatterns = @('managerSupportBundle', 'send-logs', 'Send logs', 'Отправить журнал', 'Надіслати журнал', 'logs') },
        @{ navId = 'exchange-account'; navKind = 'list-item'; buttonPatterns = @('acc-scan', 'acc-publish', 'acc-signin') }
    )

    foreach ($attempt in $pageAttempts) {
        if ($null -ne $openedDialogResult -and $null -ne $openedDialogResult.dialog) { break }
        $navId = $attempt.navId
        $navKind = $attempt.navKind
        Log "SM trying nav item '$navId' (kind=$navKind)..."
        $navPress = Invoke-CyrFlip @('control', 'press', '--program', 'FastMediaSorterCompanion', '--control', $navId, '--kind', $navKind, '--json')
        Log "SM nav press '$navId': exit=$($navPress.exitCode) msg=$(if ($navPress.json -and $navPress.json.PSObject.Properties['message']) { $navPress.json.message } else { $navPress.stdout })"
        Start-Sleep -Milliseconds 700
        if ($navPress.exitCode -eq 0 -and $mainHandle -match '^0x[0-9A-Fa-f]+$') {
            $smRefresh = Invoke-CyrFlip @('window', 'list', '--program', 'FastMediaSorterCompanion', '--all', '--json')
            $smRefreshData = Safe-Data $smRefresh
            if ($smRefreshData -and $smRefreshData.PSObject.Properties['windows']) {
                $curMain = @($smRefreshData.windows | Where-Object { "$($_.handle)" -ieq $mainHandle }) | Select-Object -First 1
                if ($null -ne $curMain) {
                    $mainTitle = "$($curMain.title)"
                    Log "SM refreshed main title after nav '$navId': '$mainTitle'"
                }
            }
        }

        $pageRead = Invoke-CyrFlip @('window', 'read', '--program', 'FastMediaSorterCompanion', '--json')
        Save-Out "obs1-sm-$navId-controls.json" $pageRead.stdout
        if ($pageRead.exitCode -ne 0 -or -not $pageRead.json -or -not $pageRead.json.data.controls) { continue }

        $pageControls = @($pageRead.json.data.controls)
        $btns = @($pageControls | Where-Object {
            "$($_.kind)" -eq 'button' -and $_.enabled -eq $true -and (-not ($_.PSObject.Properties['offscreen'] -and $_.offscreen -eq $true))
        })
        Log "SM page '$navId' enabled buttons: $(($btns | ForEach-Object { "'$($_.name)'[id=$($_.automationId)]" }) -join ', ')"

        $matchedBtns = @()
        foreach ($pat in $attempt.buttonPatterns) {
            foreach ($b in $btns) {
                $aid = if ($b.PSObject.Properties['automationId']) { "$($b.automationId)" } else { '' }
                $nm = "$($b.name)"
                if (($aid -like "*$pat*") -or ($nm -like "*$pat*")) {
                    $key = "$aid|$nm"
                    if (@($matchedBtns | Where-Object { $_.key -eq $key }).Count -eq 0) {
                        $matchedBtns += [pscustomobject]@{ key = $key; btn = $b; aid = $aid; nm = $nm }
                    }
                }
            }
        }

        foreach ($mb in $matchedBtns) {
            $sel = if ($mb.aid.Length -gt 0) { $mb.aid } else { $mb.nm }
            Log "SM pressing candidate button '$sel' (name='$($mb.nm)', id='$($mb.aid)')..."
            $bp = Invoke-CyrFlip @('control', 'press', '--program', 'FastMediaSorterCompanion', '--control', $sel, '--kind', 'button', '--json') -TimeoutSec 20
            $bpData = Safe-Data $bp
            Log "SM button press '$sel': exit=$($bp.exitCode) settled=$(if ($bpData -and $bpData.PSObject.Properties['settled']) { $bpData.settled } else { 'n/a' }) msg=$(if ($bp.json -and $bp.json.PSObject.Properties['message']) { $bp.json.message } else { $bp.stdout })"

            $found = Wait-ModalInShareManager -expectedOwner $mainHandle -waitMs 3500
            if ($null -ne $found -and $null -ne $found.dialog) {
                $openedDialogResult = $found
                $triggerUsed = "$navId -> $sel"
                break
            }
        }
    }

    if ($null -ne $openedDialogResult -and $null -ne $openedDialogResult.dialog) {
        $smAfter = $openedDialogResult.res
        Save-Out 'obs1-sm-list-dialog.json' $smAfter.stdout
        $dlg = $openedDialogResult.dialog
        $mnAfter = $openedDialogResult.main
        $dlgOwner = if ($dlg.PSObject.Properties['ownerHandle']) { "$($dlg.ownerHandle)" } else { '' }
        $dlgOwnerTitle = if ($dlg.PSObject.Properties['ownerTitle']) { "$($dlg.ownerTitle)" } else { '' }
        $blocksOwner = ($dlg.PSObject.Properties['blocksOwner'] -and $dlg.blocksOwner -eq $true)
        $mainDisabled = ($null -ne $mnAfter -and $mnAfter.enabled -eq $false)

        Add-Check 'obs1.dialog-found' $true "trigger='$triggerUsed' handle=$($dlg.handle) title='$($dlg.title)' kind=$($dlg.kind)" $dlg
        Add-Check 'obs1.dialog-owner-blocks' ($dlgOwner -ieq $mainHandle -and $dlgOwnerTitle -eq $mainTitle -and $blocksOwner -and $mainDisabled) `
            "ownerHandle=$dlgOwner (expected $mainHandle) ownerTitle='$dlgOwnerTitle' (expected '$mainTitle') blocksOwner=$blocksOwner mainEnabled=$(if ($mnAfter) { $mnAfter.enabled } else { 'n/a' })"

        $smKindDlg = Invoke-CyrFlip @('window', 'list', '--program', 'FastMediaSorterCompanion', '--kind', 'dialog', '--json')
        Save-Out 'obs1-sm-kind-dialog.json' $smKindDlg.stdout
        $kindOk = ($smKindDlg.exitCode -eq 0 -and @($smKindDlg.json.data.windows | Where-Object { "$($_.handle)" -ieq "$($dlg.handle)" }).Count -eq 1)
        Add-Check 'obs1.kind-dialog-filter' $kindOk "exit=$($smKindDlg.exitCode) count=$(if ($smKindDlg.json) { $smKindDlg.json.data.count } else { 0 })"

        $report.observations['obs1_shareManagerDialog'] = [ordered]@{
            trigger = $triggerUsed
            mainHandle = $mainHandle
            mainTitle = $mainTitle
            dialogHandle = "$($dlg.handle)"
            dialogTitle = "$($dlg.title)"
            ownerHandle = $dlgOwner
            ownerTitle = $dlgOwnerTitle
            blocksOwner = $blocksOwner
            mainEnabledWhileBlocked = if ($mnAfter) { $mnAfter.enabled } else { $null }
            listDialogJson = $smAfter.json
        }

        [TrayTreeWin32]::SendEscape()
        Start-Sleep -Milliseconds 300
    }
    else {
        Add-Check 'obs1.dialog-found' $false 'No modal dialog opened in Share Manager from attempted pages (help, account, network, hosting)'
        $report.observations['obs1_shareManagerDialog'] = [ordered]@{ trigger = ''; found = $false }
    }

    try { if (-not $smProc.HasExited) { $smProc.Kill() } } catch {}
    Stop-ByName 'FastMediaSorterCompanion'
    Start-Sleep -Milliseconds 500

    # ------------------------------------------------------------------
    # Observation 2 + Windows 11 hidden overflow auto-open
    # ------------------------------------------------------------------
    Log '=== Observation 2 + Windows 11 overflow auto-open ==='
    Close-OverflowIfOpen
    Start-Sleep -Milliseconds 300

    $trayAll = Invoke-CyrFlip @('tray', 'list', '--json')
    Save-Out 'obs2-tray-list-all.json' $trayAll.stdout
    $trayCf = Invoke-CyrFlip @('tray', 'list', '--program', 'CyrFlip', '--json')
    Save-Out 'obs2-tray-list-cyrflip.json' $trayCf.stdout
    Log "tray list CyrFlip: exit=$($trayCf.exitCode) $($trayCf.stdout)"

    $cfIcon = $null
    if ($trayCf.exitCode -eq 0 -and $trayCf.json -and $trayCf.json.data.icons) {
        $cfIcon = @($trayCf.json.data.icons) | Select-Object -First 1
    }

    # Ensure CyrFlip's tray icon is hidden (unpromoted) on Windows 11 so overflow auto-open is exercised.
    if ($null -ne $cfIcon -and $cfIcon.hidden -eq $false) {
        Log 'CyrFlip icon is currently visible (promoted); setting IsPromoted=0 for this exe path to test overflow auto-open...'
        $nisPath = 'HKCU:\Control Panel\NotifyIconSettings'
        foreach ($sub in @(Get-FileDoRegistrySubKeys -Key $nisPath)) {
            $subPath = "$nisPath\$sub"
            $p = Get-FileDoRegistryValues -Key $subPath
            if ($null -ne $p -and $p.ContainsKey('ExecutablePath') -and ("$($p['ExecutablePath'].Value)" -ieq $cyrFlipExe)) {
                $hadPromoted = $p.ContainsKey('IsPromoted')
                $origPromoted = if ($hadPromoted) { $p['IsPromoted'].Value } else { $null }
                $savedNotifyProps.Add([pscustomobject]@{ PSPath = $subPath; Had = $hadPromoted; Value = $origPromoted })
                Set-ItemProperty -LiteralPath $subPath -Name 'IsPromoted' -Value 0 -Type DWord
                Log "Set IsPromoted=0 on $sub (orig had=$hadPromoted val=$origPromoted)"
            }
        }
        Stop-CyrFlipTray
        $st = Start-CyrFlipTray
        if ($null -eq $st) { throw 'CyrFlip did not restart after IsPromoted=0 change.' }
        $cyrflipPid = [int]$st.json.data.pid
        Close-OverflowIfOpen
        Start-Sleep -Milliseconds 400
        $trayCf = Invoke-CyrFlip @('tray', 'list', '--program', 'CyrFlip', '--json')
        Save-Out 'obs2-tray-list-cyrflip-hidden.json' $trayCf.stdout
        Log "tray list CyrFlip after demotion: exit=$($trayCf.exitCode) $($trayCf.stdout)"
        $cfIcon = if ($trayCf.exitCode -eq 0 -and $trayCf.json -and $trayCf.json.data.icons) { @($trayCf.json.data.icons) | Select-Object -First 1 } else { $null }
    }

    $overflowWasClosed = -not [TrayTreeWin32]::IsOverflowVisible()
    $iconOk = ($null -ne $cfIcon -and "$($cfIcon.program)" -eq 'CyrFlip' -and [int]$cfIcon.pid -eq $cyrflipPid)
    $isHidden = ($null -ne $cfIcon -and $cfIcon.hidden -eq $true)
    Add-Check 'obs2.tray-list-cyrflip-hidden' ($iconOk -and $isHidden -and $overflowWasClosed) `
        "count=$(if ($trayCf.json) { $trayCf.json.data.count } else { 0 }) program=$(if ($cfIcon) { $cfIcon.program } else { '' }) pid=$(if ($cfIcon) { $cfIcon.pid } else { 0 }) (expected $cyrflipPid) hidden=$isHidden overflowClosedBefore=$overflowWasClosed"

    $trayHidden = Invoke-CyrFlip @('tray', 'list', '--hidden', 'true', '--json')
    $hiddenIncludesCf = ($trayHidden.exitCode -eq 0 -and @($trayHidden.json.data.icons | Where-Object { [int]$_.pid -eq $cyrflipPid }).Count -eq 1)
    Add-Check 'obs2.tray-list-hidden-filter' $hiddenIncludesCf "exit=$($trayHidden.exitCode) includesCyrFlip=$hiddenIncludesCf"

    # Give Shell_TrayWnd real foreground focus via a neutral click on empty taskbar space (overflow still closed)
    # when the taskbar does not already hold focus (Windows denies SetForegroundWindow(Shell_TrayWnd) from background).
    if (-not [TrayTreeWin32]::IsTaskbarForeground()) {
        $tbFocusInfo = [TrayTreeWin32]::FocusTaskbarNeutral()
        Start-Sleep -Milliseconds 200
        Log "Focused taskbar neutral: $tbFocusInfo overflowVisible=$([TrayTreeWin32]::IsOverflowVisible())"
    }

    $trayOpen = Invoke-CyrFlip @('tray', 'open', '--program', 'CyrFlip', '--button', 'right', '--json') -TimeoutSec 25
    Save-Out 'obs2-tray-open.json' $trayOpen.stdout
    Log "tray open: exit=$($trayOpen.exitCode) $($trayOpen.stdout)"

    $afterCf = Invoke-CyrFlip @('window', 'list', '--program', 'CyrFlip', '--all', '--json')
    Save-Out 'obs2-after-tray-open-cyrflip.json' $afterCf.stdout
    Log "window list CyrFlip --all after tray open: exit=$($afterCf.exitCode) overflowVisible=$([TrayTreeWin32]::IsOverflowVisible()) $($afterCf.stdout)"

    $afterAll = Invoke-CyrFlip @('window', 'list', '--all', '--json')
    Save-Out 'obs2-after-tray-open-all.json' $afterAll.stdout

    $trayOpenData = Safe-Data $trayOpen
    $menuHandle = if ($trayOpenData -and $trayOpenData.PSObject.Properties['menuHandle']) { "$($trayOpenData.menuHandle)" } else { '' }
    $openOk = ($trayOpen.exitCode -eq 0 -and $trayOpen.json -and "$($trayOpen.json.status)" -eq 'done' `
        -and $null -ne $trayOpenData `
        -and "$($trayOpenData.program)" -eq 'CyrFlip' -and [int]$trayOpenData.pid -eq $cyrflipPid `
        -and $trayOpenData.hidden -eq $true -and $trayOpenData.overflowOpened -eq $true `
        -and $trayOpenData.menuOpen -eq $true -and $menuHandle -match '^0x[0-9A-Fa-f]+$')
    Add-Check 'obs2.tray-open-overflow' $openOk `
        "exit=$($trayOpen.exitCode) hidden=$(if ($trayOpenData -and $trayOpenData.PSObject.Properties['hidden']) { $trayOpenData.hidden } else { 'n/a' }) overflowOpened=$(if ($trayOpenData -and $trayOpenData.PSObject.Properties['overflowOpened']) { $trayOpenData.overflowOpened } else { 'n/a' }) menuOpen=$(if ($trayOpenData -and $trayOpenData.PSObject.Properties['menuOpen']) { $trayOpenData.menuOpen } else { 'n/a' }) menuHandle=$menuHandle" `
        $trayOpen.json

    $menuByHandle = $null
    $menuByKind = $null
    if ($menuHandle -match '^0x[0-9A-Fa-f]+$') {
        $menuByHandle = Invoke-CyrFlip @('window', 'read', '--window-handle', $menuHandle, '--json')
        Save-Out 'obs2-menu-by-handle.json' $menuByHandle.stdout
        $namesH = if ($menuByHandle.exitCode -eq 0 -and $menuByHandle.json -and $menuByHandle.json.data.controls) {
            @($menuByHandle.json.data.controls | ForEach-Object { "$($_.name)" })
        } else { @() }
        Log "window read --window-handle ${menuHandle}: exit=$($menuByHandle.exitCode) names=$($namesH -join ' | ')"
        $hasItemsH = ($namesH -contains 'Settings...') -and ($namesH -contains 'Exit')
        Add-Check 'obs2.menu-read-by-handle' ($menuByHandle.exitCode -eq 0 -and $hasItemsH) `
            "exit=$($menuByHandle.exitCode) hasSettings=$($namesH -contains 'Settings...') hasExit=$($namesH -contains 'Exit') count=$($namesH.Count)"

        $menuByKind = Invoke-CyrFlip @('window', 'read', '--program', 'CyrFlip', '--kind', 'menu', '--json')
        Save-Out 'obs2-menu-by-kind.json' $menuByKind.stdout
        $namesK = if ($menuByKind.exitCode -eq 0 -and $menuByKind.json -and $menuByKind.json.data.controls) {
            @($menuByKind.json.data.controls | ForEach-Object { "$($_.name)" })
        } else { @() }
        Log "window read --program CyrFlip --kind menu: exit=$($menuByKind.exitCode) names=$($namesK -join ' | ')"
        $hasItemsK = ($namesK -contains 'Settings...') -and ($namesK -contains 'Exit')
        Add-Check 'obs2.menu-read-by-kind' ($menuByKind.exitCode -eq 0 -and $hasItemsK) `
            "exit=$($menuByKind.exitCode) hasSettings=$($namesK -contains 'Settings...') hasExit=$($namesK -contains 'Exit') count=$($namesK.Count)"
    }
    else {
        Add-Check 'obs2.menu-read-by-handle' $false 'Skipped: no menuHandle returned by tray open'
        Add-Check 'obs2.menu-read-by-kind' $false 'Skipped: no menuHandle returned by tray open'
    }

    $report.observations['obs2_trayOverflowAndMenu'] = [ordered]@{
        cyrflipPid = $cyrflipPid
        overflowClosedBefore = $overflowWasClosed
        trayListCyrFlip = Safe-Data $trayCf
        trayOpen = $trayOpenData
        menuByHandle = Safe-Data $menuByHandle
        menuByKind = Safe-Data $menuByKind
    }

    [TrayTreeWin32]::SendEscape()
    Start-Sleep -Milliseconds 200
    Close-OverflowIfOpen

    # ------------------------------------------------------------------
    # Observation 3: MessageBox ends `window wait --dialog`
    # ------------------------------------------------------------------
    Log '=== Observation 3: window wait --dialog on timed MessageBox ==='
    $msgHelperPath = Join-Path $env:TEMP ('cyrflip-0230-msgbox-' + [guid]::NewGuid().ToString('N') + '.ps1')
    $tempFiles.Add($msgHelperPath)
    @'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$form = New-Object System.Windows.Forms.Form
$form.Text = 'CYRFLP-0230 Dialog Host'
$form.Size = New-Object System.Drawing.Size(400, 200)
$form.StartPosition = 'CenterScreen'
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 3000
$timer.Add_Tick({
    $timer.Stop()
    $timer.Dispose()
    [void][System.Windows.Forms.MessageBox]::Show(
        $form,
        'CYRFLP-0230 dialog body verification text.',
        'CYRFLP-0230 Test Dialog',
        [System.Windows.Forms.MessageBoxButtons]::YesNoCancel,
        [System.Windows.Forms.MessageBoxIcon]::Information)
})
$form.Add_Shown({ $form.Activate(); $timer.Start() })
[System.Windows.Forms.Application]::Run($form)
'@ | ForEach-Object { Write-FileDoText -Path $msgHelperPath -Content ($_ + [Environment]::NewLine) }

    $msgPsi = [System.Diagnostics.ProcessStartInfo]::new($pwshExe, "-NoProfile -ExecutionPolicy Bypass -File `"$msgHelperPath`"")
    $msgPsi.UseShellExecute = $false
    $msgPsi.CreateNoWindow = $true
    $msgProc = [System.Diagnostics.Process]::Start($msgPsi)
    $startedProcs.Add($msgProc)
    $hostWait = Invoke-CyrFlip @('window', 'wait', '--window-pid', "$($msgProc.Id)", '--timeout-ms', '10000', '--json') -TimeoutSec 15
    Log "Dialog host wait: exit=$($hostWait.exitCode)"
    Add-Check 'obs3.host-ready' ($hostWait.exitCode -eq 0) "exit=$($hostWait.exitCode) pid=$($msgProc.Id)"

    $dlgWait = Invoke-CyrFlip @('window', 'wait', '--window-pid', "$($msgProc.Id)", '--dialog', '--timeout-ms', '15000', '--json') -TimeoutSec 20
    Save-Out 'obs3-wait-dialog.json' $dlgWait.stdout
    Log "window wait --dialog: exit=$($dlgWait.exitCode) $($dlgWait.stdout)"

    $dData = Safe-Data $dlgWait
    $dlgWaitOk = ($dlgWait.exitCode -eq 0 -and $null -ne $dData `
        -and "$($dData.kind)" -eq 'dialog' `
        -and "$($dData.title)" -eq 'CYRFLP-0230 Test Dialog' `
        -and "$($dData.text)" -match 'CYRFLP-0230 dialog body verification text\.' `
        -and @($dData.buttons).Count -ge 3 `
        -and "$($dData.ownerTitle)" -eq 'CYRFLP-0230 Dialog Host' `
        -and [int]$dData.elapsedMs -ge 400)
    Add-Check 'obs3.wait-dialog' $dlgWaitOk `
        "exit=$($dlgWait.exitCode) kind=$(if ($dData) { $dData.kind } else { '' }) title='$(if ($dData) { $dData.title } else { '' })' buttons=$(if ($dData) { @($dData.buttons).Count } else { 0 }) blocksOwner=$(if ($dData) { $dData.blocksOwner } else { '' }) ownerTitle='$(if ($dData) { $dData.ownerTitle } else { '' })' elapsedMs=$(if ($dData) { $dData.elapsedMs } else { 0 })" `
        $dData

    Start-Sleep -Milliseconds 300
    $obs3Settled = Invoke-CyrFlip @('window', 'list', '--window-pid', "$($msgProc.Id)", '--all', '--json')
    Save-Out 'obs3-list-settled.json' $obs3Settled.stdout
    $obs3SettledData = Safe-Data $obs3Settled
    $obs3SettledDlg = if ($obs3SettledData -and $obs3SettledData.PSObject.Properties['windows']) {
        @($obs3SettledData.windows | Where-Object { "$($_.kind)" -eq 'dialog' }) | Select-Object -First 1
    } else { $null }
    $obs3SettledOwner = if ($obs3SettledData -and $obs3SettledData.PSObject.Properties['windows']) {
        @($obs3SettledData.windows | Where-Object { "$($_.title)" -eq 'CYRFLP-0230 Dialog Host' }) | Select-Object -First 1
    } else { $null }
    Log "obs3 settled (+300ms): dialogBlocksOwner=$(if ($obs3SettledDlg -and $obs3SettledDlg.PSObject.Properties['blocksOwner']) { $obs3SettledDlg.blocksOwner } else { 'n/a' }) ownerEnabled=$(if ($obs3SettledOwner -and $obs3SettledOwner.PSObject.Properties['enabled']) { $obs3SettledOwner.enabled } else { 'n/a' })"

    try { if (-not $msgProc.HasExited) { $msgProc.Kill() } } catch {}

    # ------------------------------------------------------------------
    # Bonus 3B: Password redaction inside modal dialog
    # ------------------------------------------------------------------
    Log '=== Bonus 3B: window wait --dialog password redaction ==='
    $pwdHelperPath = Join-Path $env:TEMP ('cyrflip-0230-pwd-' + [guid]::NewGuid().ToString('N') + '.ps1')
    $tempFiles.Add($pwdHelperPath)
    @'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$form = New-Object System.Windows.Forms.Form
$form.Text = 'CYRFLP-0230 Password Host'
$form.Size = New-Object System.Drawing.Size(360, 180)
$form.StartPosition = 'CenterScreen'
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 400
$timer.Add_Tick({
    $timer.Stop()
    $timer.Dispose()
    $dlg = New-Object System.Windows.Forms.Form
    $dlg.Text = 'CYRFLP-0230 Verify Code'
    $dlg.Size = New-Object System.Drawing.Size(320, 170)
    $dlg.FormBorderStyle = 'FixedDialog'
    $dlg.StartPosition = 'CenterParent'
    $lbl = New-Object System.Windows.Forms.Label
    $lbl.Text = 'Enter verification code'
    $lbl.AutoSize = $true
    $lbl.Location = New-Object System.Drawing.Point(16, 16)
    $tb = New-Object System.Windows.Forms.TextBox
    $tb.Location = New-Object System.Drawing.Point(16, 44)
    $tb.Width = 260
    $tb.UseSystemPasswordChar = $true
    $tb.Text = 'CYRFLP0230-SECRET-999'
    $ok = New-Object System.Windows.Forms.Button
    $ok.Text = 'OK'
    $ok.Location = New-Object System.Drawing.Point(16, 84)
    $dlg.Controls.AddRange(@($lbl, $tb, $ok))
    [void]$dlg.ShowDialog($form)
})
$form.Add_Shown({ $form.Activate(); $timer.Start() })
[System.Windows.Forms.Application]::Run($form)
'@ | ForEach-Object { Write-FileDoText -Path $pwdHelperPath -Content ($_ + [Environment]::NewLine) }

    $pwdPsi = [System.Diagnostics.ProcessStartInfo]::new($pwshExe, "-NoProfile -ExecutionPolicy Bypass -File `"$pwdHelperPath`"")
    $pwdPsi.UseShellExecute = $false
    $pwdPsi.CreateNoWindow = $true
    $pwdProc = [System.Diagnostics.Process]::Start($pwdPsi)
    $startedProcs.Add($pwdProc)
    $pwdWait = Invoke-CyrFlip @('window', 'wait', '--window-pid', "$($pwdProc.Id)", '--dialog', '--timeout-ms', '10000', '--json') -TimeoutSec 15
    Save-Out 'obs3b-password-dialog.json' $pwdWait.stdout
    Log "bonus 3B wait --dialog: exit=$($pwdWait.exitCode) $($pwdWait.stdout)"

    $pData = Safe-Data $pwdWait
    $pwdOk = ($pwdWait.exitCode -eq 0 -and $null -ne $pData `
        -and "$($pData.text)" -match 'Enter verification code' `
        -and $pwdWait.stdout -notmatch 'CYRFLP0230-SECRET-999')
    Add-Check 'obs3b.password-redacted' $pwdOk `
        "exit=$($pwdWait.exitCode) hasLabel=$($null -ne $pData -and "$($pData.text)" -match 'Enter verification code') leakedSecret=$($pwdWait.stdout -match 'CYRFLP0230-SECRET-999')"

    $report.observations['obs3_dialogWait'] = [ordered]@{
        messageBox = $dData
        passwordRedaction = [ordered]@{
            exitCode = $pwdWait.exitCode
            hasLabel = ($null -ne $pData -and "$($pData.text)" -match 'Enter verification code')
            leakedSecret = ($pwdWait.stdout -match 'CYRFLP0230-SECRET-999')
            text = if ($pData) { "$($pData.text)" } else { '' }
        }
    }

    try { if (-not $pwdProc.HasExited) { $pwdProc.Kill() } } catch {}
}
finally {
    Close-OverflowIfOpen
    Stop-CyrFlipTray

    foreach ($p in $startedProcs) {
        try { if ($null -ne $p -and -not $p.HasExited) { $p.Kill() } } catch {}
    }
    Stop-ByName 'FastMediaSorterCompanion'

    foreach ($np in $savedNotifyProps) {
        try {
            if ($np.Had) { Set-ItemProperty -LiteralPath $np.PSPath -Name 'IsPromoted' -Value $np.Value -Type DWord }
            else { Remove-ItemProperty -LiteralPath $np.PSPath -Name 'IsPromoted' -ErrorAction SilentlyContinue }
        }
        catch {}
    }

    foreach ($rn in $regNames) {
        try {
            if ($savedReg[$rn].Exists) {
                Set-ItemProperty -LiteralPath $regPath -Name $rn -Value $savedReg[$rn].Value -Type $savedReg[$rn].Kind
            }
            elseif (Test-FileDoRegistryKey -Key $regPath) {
                Remove-ItemProperty -LiteralPath $regPath -Name $rn -ErrorAction SilentlyContinue
            }
        }
        catch {}
    }

    foreach ($tf in $tempFiles) {
        try { Remove-FileDoItem -Path $tf -Permanent -IgnoreErrors } catch {}
    }
}

$report.checks = $checks.ToArray()
$report.failedCount = $failed
Write-FileDoText -Path $reportPath -Content (($report | ConvertTo-Json -Depth 10) + [Environment]::NewLine)

if ($failed -eq 0) {
    Log "tray-and-tree: PASS ($($checks.Count))"
    exit 0
}
else {
    Log "tray-and-tree: FAIL ($failed)"
    exit 1
}
