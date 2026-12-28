<#
.SYNOPSIS
The Windows side of the arranging verbs (ticket CYRFLP-0226): `window place` gives a window an exact outer or inner
size, `window minimize | maximize | restore` change its state, and `window close` is a polite close that names a
"save changes?" question and never answers it.

.DESCRIPTION
Drives CyrFlip's WindowArranger - the code the running copy calls after the rule-13 gate - by reflection into a
built CyrFlip assembly, against a throwaway WinForms window in its own process. That is what xUnit cannot reach:
the three rectangles of a real window (GetWindowRect with its invisible borders, the DWM frame `window list`
reports, the client area) and a program that opens a dialog when asked to close.

  1. an inner size of 1000 x 600 at 20,30: the content area is exactly 1000 x 600 (the owner's observation 1);
  2. an outer size of 900 x 500: the frame `window list` reports is exactly 900 x 500;
  3. minimize and restore, maximize and back to normal: the state reached is the state asked for;
  4. a window with a minimum size (700 x 400 as a window rectangle) asked for 300 x 200: it keeps its minimum, which the pure
     arithmetic reports as "size not reached" (the handler's `size-refused`);
  5. close of a window whose program asks "save changes?": not gone, the dialog named, the window still alive.

It touches nothing but the two test windows it starts and ends. The caller must be PerMonitorV2 aware like CyrFlip
itself (its manifest says so), or the client area and the DWM frame are measured in different pixels on a scaled
display; this script makes itself so. A DPI-UNAWARE target window is scaled by Windows and can only take sizes its
scaling allows, so it may land a pixel off - `window place` then says size-refused with the size reached, which is
the contract; the test windows here are PerMonitorV2 aware so they show the exactness.

Owner-named only (desktop-bound; ~3 s). No mouse or key is synthesized.

.PARAMETER Assembly
A built CyrFlip assembly or exe that PowerShell can load: `temp\compile\x64\CyrFlip.dll` (the S0040 compile check
output, pwsh 7) by default, or `src\CyrFlip\bin\Release\net48\CyrFlip_x86.exe` from Windows PowerShell x86.

.PARAMETER LiveExe
Path to a built CyrFlip.exe to run the three live CLI observations against a real tray copy (designed for the stage
machine via windows-stage.ps1). When omitted, the default reflection mode runs unchanged.

.PARAMETER OutDir
Output folder for `-LiveExe` JSON results, screenshots, and `live-summary.json` (default: `dist\uitest\window-arrange`).

.PARAMETER EnableSwitchOnStage
When running `-LiveExe` on a stage machine, temporarily set `EnableExternalCommands = 1` under `HKCU:\Software\CyrFlip`
and restore the prior value in `finally`.

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Test-WindowArrange.ps1
#>
[CmdletBinding()]
param(
    [string]$Assembly,
    [string]$LiveExe,
    [string]$OutDir,
    [switch]$EnableSwitchOnStage
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts\FileDoCli.ps1')
$sw = [Diagnostics.Stopwatch]::StartNew()

if (-not ('ArrangeTestDpi' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ArrangeTestDpi {
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, IntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
}
'@
}
# -4 is DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2; false only when the process already has an awareness.
[void][ArrangeTestDpi]::SetProcessDpiAwarenessContext([IntPtr](-4))
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$failures = @()
function Check([string]$name, [bool]$ok, [string]$detail) {
    $mark = if ($ok) { 'PASS' } else { 'FAIL' }
    $colour = if ($ok) { 'Green' } else { 'Red' }
    Write-Host ("  [{0}] {1}{2}" -f $mark, $name, $(if ($detail) { " - $detail" } else { '' })) -ForegroundColor $colour
    if (-not $ok) { $script:failures += $name }
}

function Test-Made([string]$Path) { (Test-FileDoPaths -Path $Path)[$Path] -ne 'none' }

if ($LiveExe) {
    if (-not (Test-Made $LiveExe)) { throw "Not built: $LiveExe" }
    $livePath = (Resolve-Path -LiteralPath $LiveExe).Path
    if (-not $OutDir) { $OutDir = Join-Path $repo 'dist\uitest\window-arrange' }
    New-FileDoDirectory -Path $OutDir -Permanent
    $outPath = (Resolve-Path -LiteralPath $OutDir).Path

    $regPath = 'HKCU:\Software\CyrFlip'
    if (-not (Test-FileDoRegistryKey -Key $regPath)) { [void](New-Item -Path $regPath -Force) }
    $regNames = @('EnableExternalCommands', 'WelcomeShown', 'UiLanguage')
    $savedReg = @{}
    $regValues = Get-FileDoRegistryValues -Key $regPath
    foreach ($rn in $regNames) {
        if ($null -ne $regValues -and $regValues.ContainsKey($rn)) {
            $savedReg[$rn] = @{ Exists = $true; Value = $regValues[$rn].Value; Kind = $regValues[$rn].Kind }
        } else {
            $savedReg[$rn] = @{ Exists = $false; Value = $null; Kind = $null }
        }
    }

    $cliCompanion = Join-Path (Split-Path -Parent $livePath) 'cyrflip.com'
    $useCompanion = Test-Made $cliCompanion

    function Invoke-CyrFlipCli([string[]]$cliArgs, [int]$timeoutSec = 30) {
        $argStr = ($cliArgs | ForEach-Object {
            if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
        }) -join ' '
        $exeToRun = if ($useCompanion) { $cliCompanion } else { $livePath }
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $exeToRun
        $psi.Arguments = $argStr
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $useCompanion
        $psi.RedirectStandardError = $useCompanion
        if ($useCompanion) {
            $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
            $psi.StandardErrorEncoding = [Text.Encoding]::UTF8
        }
        $p = [System.Diagnostics.Process]::Start($psi)
        $stdout = ''
        $stderr = ''
        if ($useCompanion) {
            $outTask = $p.StandardOutput.ReadToEndAsync()
            $errTask = $p.StandardError.ReadToEndAsync()
        }
        if (-not $p.WaitForExit($timeoutSec * 1000)) {
            try { $p.Kill($true) } catch { }
            return [pscustomobject]@{ ExitCode = -1; StdOut = ''; StdErr = 'timeout' }
        }
        if ($useCompanion) {
            $stdout = $outTask.GetAwaiter().GetResult()
            $stderr = $errTask.GetAwaiter().GetResult()
        }
        return [pscustomobject]@{ ExitCode = [int]$p.ExitCode; StdOut = $stdout.Trim(); StdErr = $stderr.Trim() }
    }

    function Read-JsonIfExists([string]$path) {
        if (Test-Made $path) {
            return ((Read-FileDoFiles -Path $path -As Raw)[$path] | ConvertFrom-Json)
        }
        return $null
    }

    function Get-LiveWindowRects([IntPtr]$hwnd) {
        $wr = New-Object ArrangeTestDpi+RECT
        $fr = New-Object ArrangeTestDpi+RECT
        $cr = New-Object ArrangeTestDpi+RECT
        [void][ArrangeTestDpi]::GetWindowRect($hwnd, [ref]$wr)
        $dwmHr = [ArrangeTestDpi]::DwmGetWindowAttribute($hwnd, [ArrangeTestDpi]::DWMWA_EXTENDED_FRAME_BOUNDS, [ref]$fr, [Runtime.InteropServices.Marshal]::SizeOf([type][ArrangeTestDpi+RECT]))
        if ($dwmHr -ne 0) { $fr = $wr }
        [void][ArrangeTestDpi]::GetClientRect($hwnd, [ref]$cr)
        $dpi = [ArrangeTestDpi]::GetDpiForWindow($hwnd)
        return [ordered]@{
            windowWidth = $wr.Right - $wr.Left
            windowHeight = $wr.Bottom - $wr.Top
            frameX = $fr.Left
            frameY = $fr.Top
            frameWidth = $fr.Right - $fr.Left
            frameHeight = $fr.Bottom - $fr.Top
            clientWidth = $cr.Right - $cr.Left
            clientHeight = $cr.Bottom - $cr.Top
            dpi = [int]$dpi
        }
    }

    function Find-WindowByTitle([string]$titleContains, [int]$targetPid = 0) {
        $script:foundHwnd = [IntPtr]::Zero
        $cb = [ArrangeTestDpi+EnumWindowsProc]{
            param($hwnd, $lparam)
            if (-not [ArrangeTestDpi]::IsWindowVisible($hwnd)) { return $true }
            if ($targetPid -gt 0) {
                $wpid = [uint32]0
                [void][ArrangeTestDpi]::GetWindowThreadProcessId($hwnd, [ref]$wpid)
                if ($wpid -ne [uint32]$targetPid) { return $true }
            }
            $sb = New-Object System.Text.StringBuilder 512
            [void][ArrangeTestDpi]::GetWindowText($hwnd, $sb, $sb.Capacity)
            $t = $sb.ToString()
            if ($t -and $t.IndexOf($titleContains, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $script:foundHwnd = $hwnd
                return $false
            }
            return $true
        }
        [void][ArrangeTestDpi]::EnumWindows($cb, [IntPtr]::Zero)
        return $script:foundHwnd
    }

    function Get-PngSize([string]$path) {
        if (-not (Test-Made $path)) { return $null }
        $img = [System.Drawing.Image]::FromFile($path)
        try {
            return [ordered]@{ width = $img.Width; height = $img.Height }
        } finally {
            $img.Dispose()
        }
    }

    $exeVersion = (Get-FileDoFileVersion -Path $livePath).FileVersion
    $primaryScreen = [System.Windows.Forms.Screen]::PrimaryScreen
    $summary = [ordered]@{
        machine = $env:COMPUTERNAME
        os = [Environment]::OSVersion.VersionString
        exe = $livePath
        exeVersion = $exeVersion
        screenBounds = "$($primaryScreen.Bounds.Width)x$($primaryScreen.Bounds.Height)"
        enableSwitchOnStage = [bool]$EnableSwitchOnStage
        startedUtc = [DateTime]::UtcNow.ToString('o')
        commands = @()
        observations = [ordered]@{}
    }

    $lastCmdOut = ''
    function Record-Cmd([string]$label, [string[]]$cliArgs, [int]$timeoutSec = 30) {
        $res = Invoke-CyrFlipCli -cliArgs $cliArgs -timeoutSec $timeoutSec
        $script:lastCmdOut = $res.StdOut
        $summary.commands += [ordered]@{ label = $label; args = ($cliArgs -join ' '); exitCode = $res.ExitCode; stdout = $res.StdOut }
        return $res.ExitCode
    }

    $notepadProc = $null
    $notepadTargetPid = 0
    $editorProc = $null
    $editorScriptPath = ''
    try {
        Write-Host "Live window-arrange verification: $livePath ($exeVersion) on $env:COMPUTERNAME ($($primaryScreen.Bounds.Width)x$($primaryScreen.Bounds.Height))"

        # Stop any already running CyrFlip cleanly.
        [void](Record-Cmd 'initial-quit' @('quit') 20)
        for ($i = 0; $i -lt 30; $i++) {
            if ((Get-FileDoProcessCount -Name 'CyrFlip') -eq 0) { break }
            Start-Sleep -Milliseconds 150
        }

        # Prepare stage registry: skip welcome tour, English Settings title, optional external commands switch.
        Set-ItemProperty -Path $regPath -Name 'WelcomeShown' -Value 1 -Type DWord
        Set-ItemProperty -Path $regPath -Name 'UiLanguage' -Value 'English' -Type String
        if ($EnableSwitchOnStage) {
            Set-ItemProperty -Path $regPath -Name 'EnableExternalCommands' -Value 1 -Type DWord
        }

        # Start tray copy and open Settings.
        $showExit = Record-Cmd 'show' @('show') 45
        Check 'show starts CyrFlip and opens Settings' ($showExit -eq 0) "exit=$showExit"

        $statusPath = Join-Path $outPath 'status.json'
        $statusExit = Record-Cmd 'status' @('status', '--result', $statusPath) 15
        $statusJson = Read-JsonIfExists $statusPath
        Check 'status reports running copy' ($statusExit -eq 0 -and $null -ne $statusJson) "exit=$statusExit"

        $obs1WaitPath = Join-Path $outPath 'obs1-wait.json'
        $obs1WaitExit = Record-Cmd 'obs1-wait' @('window', 'wait', '--window-title', 'Settings', '--timeout-ms', '15000', '--result', $obs1WaitPath) 25
        Check 'Settings window appeared' ($obs1WaitExit -eq 0) "exit=$obs1WaitExit"

        # ---- Observation 1: Settings inner size 1366 x 768 + screenshot ----
        $obs1PlacePath = Join-Path $outPath 'obs1-place.json'
        $obs1PlaceExit = Record-Cmd 'obs1-place' @('window', 'place', '--window-title', 'Settings', '--inner-width', '1366', '--inner-height', '768', '--result', $obs1PlacePath) 25
        $obs1Place = Read-JsonIfExists $obs1PlacePath
        $obs1Data = if ($obs1Place) { $obs1Place } else { $null }
        if ($obs1Data -and $obs1Data.PSObject.Properties['data']) { $obs1Data = $obs1Data.data }
        $obs1InnerOk = ($obs1PlaceExit -eq 0 -and $null -ne $obs1Data -and $obs1Data.innerWidth -eq 1366 -and $obs1Data.innerHeight -eq 768)
        Check 'obs1 place Settings inner 1366x768' $obs1InnerOk "exit=$obs1PlaceExit inner=$($obs1Data.innerWidth)x$($obs1Data.innerHeight) frame=$($obs1Data.width)x$($obs1Data.height)"

        $settingsHwnd = Find-WindowByTitle -titleContains 'Settings' -targetPid $(if ($obs1Data -and $obs1Data.pid) { [int]$obs1Data.pid } else { 0 })
        $rectsBefore = if ($settingsHwnd -ne [IntPtr]::Zero) { Get-LiveWindowRects $settingsHwnd } else { $null }

        $obs1Png = Join-Path $outPath 'obs1-settings.png'
        $obs1ShotPath = Join-Path $outPath 'obs1-shot.json'
        $obs1ShotExit = Record-Cmd 'obs1-shot' @('screenshot', 'window', '--window-title', 'Settings', '--out', $obs1Png, '--overwrite', '--result', $obs1ShotPath) 30
        $obs1PngSize = Get-PngSize $obs1Png
        $rectsAfter = if ($settingsHwnd -ne [IntPtr]::Zero) { Get-LiveWindowRects $settingsHwnd } else { $null }

        $obs1InsetW = if ($rectsAfter) { $rectsAfter.frameWidth - $rectsAfter.clientWidth } else { -1 }
        $obs1InsetH = if ($rectsAfter) { $rectsAfter.frameHeight - $rectsAfter.clientHeight } else { -1 }
        $obs1ContentW = if ($obs1PngSize -and $obs1InsetW -ge 0) { $obs1PngSize.width - $obs1InsetW } else { -1 }
        $obs1ContentH = if ($obs1PngSize -and $obs1InsetH -ge 0) { $obs1PngSize.height - $obs1InsetH } else { -1 }
        $obs1ShotOk = ($obs1ShotExit -eq 0 -and $null -ne $obs1PngSize -and $obs1ContentW -eq 1366 -and $obs1ContentH -eq 768)
        $obs1PngText = if ($obs1PngSize) { "$($obs1PngSize.width)x$($obs1PngSize.height)" } else { 'missing' }
        Check 'obs1 screenshot content area is 1366x768' $obs1ShotOk "exit=$obs1ShotExit png=$obs1PngText inset=${obs1InsetW}x${obs1InsetH} content=${obs1ContentW}x${obs1ContentH}"

        $obs1ClientPng = Join-Path $outPath 'obs1-settings-client.png'
        $obs1ClientShotPath = Join-Path $outPath 'obs1-client-shot.json'
        $obs1ClientShotExit = Record-Cmd 'obs1-client-shot' @('screenshot', 'window', '--window-title', 'Settings', '--client-only', '--out', $obs1ClientPng, '--overwrite', '--result', $obs1ClientShotPath) 30
        $obs1ClientPngSize = Get-PngSize $obs1ClientPng
        $obs1ClientText = if ($obs1ClientPngSize) { "$($obs1ClientPngSize.width)x$($obs1ClientPngSize.height)" } else { 'missing' }
        $obs1ClientOk = ($obs1ClientShotExit -eq 0 -and $null -ne $obs1ClientPngSize -and $obs1ClientPngSize.width -eq 1366 -and $obs1ClientPngSize.height -eq 768)
        Check 'obs1 client-only screenshot is exactly 1366x768' $obs1ClientOk "exit=$obs1ClientShotExit png=$obs1ClientText"
        $summary.observations.obs1 = [ordered]@{
            placeExit = $obs1PlaceExit
            placeData = $obs1Data
            shotExit = $obs1ShotExit
            pngSize = $obs1PngSize
            clientShotExit = $obs1ClientShotExit
            clientPngSize = $obs1ClientPngSize
            rectsBefore = $rectsBefore
            rectsAfter = $rectsAfter
            insets = [ordered]@{ width = $obs1InsetW; height = $obs1InsetH }
            derivedContentSize = [ordered]@{ width = $obs1ContentW; height = $obs1ContentH }
        }

        # ---- Observation 2: Notepad minimized -> refused -> restored -> photographed ----
        $obs2PrePath = Join-Path $outPath 'obs2-prelist.json'
        [void](Record-Cmd 'obs2-prelist' @('window', 'list', '--program', 'notepad', '--result', $obs2PrePath) 15)
        $obs2Pre = Read-JsonIfExists $obs2PrePath
        $preCount = if ($obs2Pre -and $obs2Pre.PSObject.Properties['count']) { [int]$obs2Pre.count } else { 0 }

        $notepadProc = Start-Process -FilePath 'notepad.exe' -PassThru
        $obs2WaitPath = Join-Path $outPath 'obs2-wait.json'
        $obs2WaitExit = Record-Cmd 'obs2-wait' @('window', 'wait', '--program', 'notepad', '--timeout-ms', '15000', '--result', $obs2WaitPath) 25
        $obs2Wait = Read-JsonIfExists $obs2WaitPath
        $obs2WaitData = if ($obs2Wait -and $obs2Wait.PSObject.Properties['data']) { $obs2Wait.data } else { $obs2Wait }
        $obs2ListPath = Join-Path $outPath 'obs2-list.json'
        [void](Record-Cmd 'obs2-list' @('window', 'list', '--program', 'notepad', '--result', $obs2ListPath) 15)
        $obs2List = Read-JsonIfExists $obs2ListPath
        if ($obs2List -and $obs2List.PSObject.Properties['windows'] -and @($obs2List.windows).Count -gt 0) {
            $winEntries = @($obs2List.windows)
            $chosen = $winEntries | Where-Object { $_.pid -eq $notepadProc.Id } | Select-Object -First 1
            if (-not $chosen) { $chosen = $winEntries[-1] }
            $notepadTargetPid = [int]$chosen.pid
        }
        $npFilter = if ($preCount -eq 0) { @('--program', 'notepad') } elseif ($notepadTargetPid -gt 0) { @('--window-pid', "$notepadTargetPid") } else { @('--program', 'notepad') }
        $npActualPid = if ($notepadTargetPid -gt 0) { $notepadTargetPid } else { $notepadProc.Id }
        $npRow = Get-FileDoProcesses -Id $npActualPid | Select-Object -First 1
        $npInfo = if ($npRow) {
            [ordered]@{
                id = $npRow.pid
                name = [IO.Path]::GetFileNameWithoutExtension($npRow.name)
                path = $npRow.path
                version = $(try { (Get-FileDoFileVersion -Path $npRow.path).FileVersion } catch { $null })
            }
        } else { $null }
        Check 'obs2 Notepad window appeared' ($obs2WaitExit -eq 0) "exit=$obs2WaitExit preCount=$preCount targetPid=$notepadTargetPid path=$($npInfo.path)"

        $obs2MinPath = Join-Path $outPath 'obs2-min.json'
        $obs2MinExit = Record-Cmd 'obs2-minimize' (@('window', 'minimize') + $npFilter + @('--result', $obs2MinPath)) 20
        $obs2Min = Read-JsonIfExists $obs2MinPath
        $obs2MinData = if ($obs2Min -and $obs2Min.PSObject.Properties['data']) { $obs2Min.data } else { $obs2Min }
        Check 'obs2 minimize Notepad' ($obs2MinExit -eq 0 -and $obs2MinData.state -eq 'minimized') "exit=$obs2MinExit state=$($obs2MinData.state)"

        # `screenshot window` accepts --window-pid / --window-title (not --program).
        $npShotFilter = if ($notepadTargetPid -gt 0) { @('--window-pid', "$notepadTargetPid") } else { @('--window-title', 'Notepad') }

        $obs2RefusedPng = Join-Path $outPath 'obs2-refused.png'
        $obs2MinShotPath = Join-Path $outPath 'obs2-min-shot.json'
        $obs2MinShotExit = Record-Cmd 'obs2-min-shot' (@('screenshot', 'window') + $npShotFilter + @('--out', $obs2RefusedPng, '--result', $obs2MinShotPath)) 20
        $refusedExists = Test-Made $obs2RefusedPng
        Check 'obs2 screenshot refused while minimized' ($obs2MinShotExit -eq 11 -and -not $refusedExists) "exit=$obs2MinShotExit fileExists=$refusedExists"

        $obs2RestorePath = Join-Path $outPath 'obs2-restore.json'
        $obs2RestoreExit = Record-Cmd 'obs2-restore' (@('window', 'restore') + $npFilter + @('--result', $obs2RestorePath)) 20
        $obs2Restore = Read-JsonIfExists $obs2RestorePath
        $obs2RestoreData = if ($obs2Restore -and $obs2Restore.PSObject.Properties['data']) { $obs2Restore.data } else { $obs2Restore }
        Check 'obs2 restore Notepad' ($obs2RestoreExit -eq 0 -and $obs2RestoreData.state -eq 'normal' -and $obs2RestoreData.changed -eq $true) "exit=$obs2RestoreExit state=$($obs2RestoreData.state) changed=$($obs2RestoreData.changed)"

        $obs2Png = Join-Path $outPath 'obs2-notepad.png'
        $obs2ShotPath = Join-Path $outPath 'obs2-shot.json'
        $obs2ShotExit = Record-Cmd 'obs2-shot' (@('screenshot', 'window') + $npShotFilter + @('--out', $obs2Png, '--overwrite', '--result', $obs2ShotPath)) 30
        $obs2PngSize = Get-PngSize $obs2Png
        $obs2PngText = if ($obs2PngSize) { "$($obs2PngSize.width)x$($obs2PngSize.height)" } else { 'missing' }
        $obs2ShotOk = ($obs2ShotExit -eq 0 -and $null -ne $obs2PngSize -and $obs2PngSize.width -eq $obs2RestoreData.width -and $obs2PngSize.height -eq $obs2RestoreData.height)
        Check 'obs2 screenshot restored Notepad matches frame' $obs2ShotOk "exit=$obs2ShotExit png=$obs2PngText frame=$($obs2RestoreData.width)x$($obs2RestoreData.height)"
        $obs2ClosePath = Join-Path $outPath 'obs2-close.json'
        $obs2CloseExit = Record-Cmd 'obs2-close' (@('window', 'close') + $npFilter + @('--timeout-ms', '5000', '--json', '--result', $obs2ClosePath)) 20
        $obs2CloseEnv = $null
        if ($script:lastCmdOut) {
            try { $obs2CloseEnv = $script:lastCmdOut | ConvertFrom-Json } catch { $obs2CloseEnv = $null }
        }
        $obs2CloseRaw = Read-JsonIfExists $obs2ClosePath
        $obs2CloseData = if ($obs2CloseRaw -and $obs2CloseRaw.PSObject.Properties['data']) { $obs2CloseRaw.data } else { $obs2CloseRaw }
        $obs2Closed = if ($obs2CloseData -and $obs2CloseData.PSObject.Properties['closed']) { [bool]$obs2CloseData.closed } else { $false }
        Check 'obs2 polite close succeeds on clean Notepad' ($obs2CloseExit -eq 0 -and $obs2Closed) "exit=$obs2CloseExit closed=$obs2Closed"
        $summary.observations.obs2 = [ordered]@{
            preExistingCount = $preCount
            notepad = $npInfo
            minimizeExit = $obs2MinExit
            minimizedShotExit = $obs2MinShotExit
            refusedFileExists = $refusedExists
            restoreExit = $obs2RestoreExit
            restoreData = $obs2RestoreData
            shotExit = $obs2ShotExit
            pngSize = $obs2PngSize
            closeExit = $obs2CloseExit
            closeEnvelope = $obs2CloseEnv
            closeData = $obs2CloseData
        }

        # ---- Observation 3: Win32/WinForms editor with unsaved text -> polite close names modal save dialog ----
        # Windows 11 Store Notepad (11.2609.11.0) defaults to session auto-persistence and closes silently on SC_CLOSE
        # without showing any prompt, so verify the modal save-dialog path with a separate-process WinForms editor.
        $editorTitle = 'CYRFLP-0226 Unsaved Document'
        $editorText = 'CYRFLP-0226 unsaved text'
        $editorScript = @'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace EdW -Name D -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(System.IntPtr c);'
[void][EdW.D]::SetProcessDpiAwarenessContext([IntPtr](-4))
$f = New-Object System.Windows.Forms.Form
$f.Text = 'CYRFLP-0226 Unsaved Document'
$f.StartPosition = 'Manual'
$f.Location = New-Object System.Drawing.Point(160, 140)
$f.Size = New-Object System.Drawing.Size(640, 420)
$tb = New-Object System.Windows.Forms.TextBox
$tb.Multiline = $true
$tb.Dock = 'Fill'
$tb.Font = New-Object System.Drawing.Font('Consolas', 12)
$tb.Text = 'CYRFLP-0226 unsaved text'
$f.Controls.Add($tb)
$f.Add_FormClosing({
    param($s, $e)
    $r = [System.Windows.Forms.MessageBox]::Show($s, 'Do you want to save changes?', 'Save changes?', 'YesNoCancel', 'Question')
    if ($r -ne [System.Windows.Forms.DialogResult]::Yes) { $e.Cancel = $true }
})
[System.Windows.Forms.Application]::Run($f)
'@
        $editorScriptPath = Join-Path ([IO.Path]::GetTempPath()) ("cyrflip-0226-editor-{0}.ps1" -f [Guid]::NewGuid().ToString('N'))
        Write-FileDoText -Path $editorScriptPath -Content ($editorScript + [Environment]::NewLine) -Bom:($PSVersionTable.PSEdition -eq 'Desktop')
        $pwshHost = (Get-FileDoProcesses -Id $PID | Select-Object -First 1).path
        $editorProc = Start-Process -FilePath $pwshHost -ArgumentList @('-NoProfile', '-STA', '-File', $editorScriptPath) -PassThru

        $obs3WaitPath = Join-Path $outPath 'obs3-wait.json'
        $obs3WaitExit = Record-Cmd 'obs3-wait' @('window', 'wait', '--window-title', $editorTitle, '--timeout-ms', '15000', '--result', $obs3WaitPath) 25
        Check 'obs3 editor window appeared' ($obs3WaitExit -eq 0) "exit=$obs3WaitExit pid=$($editorProc.Id)"

        $obs3ReadPath = Join-Path $outPath 'obs3-read-before-close.json'
        $obs3ReadExit = Record-Cmd 'obs3-read' @('window', 'read', '--window-title', $editorTitle, '--result', $obs3ReadPath) 20
        $obs3ReadRawText = if (Test-Made $obs3ReadPath) { [string](Read-FileDoFiles -Path $obs3ReadPath -As Raw)[$obs3ReadPath] } else { '' }
        $obs3HasUnsavedText = ($obs3ReadExit -eq 0 -and $obs3ReadRawText.Contains($editorText))
        Check 'obs3 read confirms unsaved text' $obs3HasUnsavedText "exit=$obs3ReadExit hasText=$obs3HasUnsavedText"

        $obs3ClosePath = Join-Path $outPath 'obs3-close.json'
        $obs3CloseExit = Record-Cmd 'obs3-close' @('window', 'close', '--window-title', $editorTitle, '--timeout-ms', '5000', '--json', '--result', $obs3ClosePath) 25
        $obs3Envelope = $null
        if ($script:lastCmdOut) {
            try { $obs3Envelope = $script:lastCmdOut | ConvertFrom-Json } catch { $obs3Envelope = $null }
        }
        $obs3CloseRaw = Read-JsonIfExists $obs3ClosePath
        $obs3CloseData = if ($obs3CloseRaw -and $obs3CloseRaw.PSObject.Properties['data']) { $obs3CloseRaw.data } else { $obs3CloseRaw }
        $obs3Reason = if ($obs3Envelope -and $obs3Envelope.PSObject.Properties['reason']) { [string]$obs3Envelope.reason }
            elseif ($obs3CloseRaw -and $obs3CloseRaw.PSObject.Properties['reason']) { [string]$obs3CloseRaw.reason } else { '' }
        $obs3Dialog = if ($obs3CloseData -and $obs3CloseData.PSObject.Properties['dialog']) { [string]$obs3CloseData.dialog } else { '' }
        $obs3Closed = if ($obs3CloseData -and $obs3CloseData.PSObject.Properties['closed']) { [bool]$obs3CloseData.closed } else { $true }

        $obs3AlivePath = Join-Path $outPath 'obs3-alive.json'
        [void](Record-Cmd 'obs3-alive' @('window', 'list', '--all', '--window-pid', "$($editorProc.Id)", '--result', $obs3AlivePath) 15)
        $stillRunning = ($null -ne $editorProc -and -not $editorProc.HasExited)
        $obs3Ok = ($obs3CloseExit -eq 11 -and $obs3Reason -eq 'dialog-open' -and (-not $obs3Closed) -and $obs3Dialog -eq 'Save changes?' -and $stillRunning)
        Check 'obs3 polite close names save dialog and leaves editor alive' $obs3Ok "exit=$obs3CloseExit reason='$obs3Reason' closed=$obs3Closed dialog='$obs3Dialog' alive=$stillRunning"

        $obs3DialogPng = Join-Path $outPath 'obs3-dialog.png'
        $obs3DialogShotPath = Join-Path $outPath 'obs3-dialog-shot.json'
        $obs3DialogShotExit = Record-Cmd 'obs3-dialog-shot' @('screenshot', 'window', '--window-title', 'Save changes?', '--out', $obs3DialogPng, '--overwrite', '--result', $obs3DialogShotPath) 25
        $obs3DialogPngSize = Get-PngSize $obs3DialogPng
        $obs3DialogPngText = if ($obs3DialogPngSize) { "$($obs3DialogPngSize.width)x$($obs3DialogPngSize.height)" } else { 'missing' }
        Check 'obs3 screenshot captures open save dialog' ($obs3DialogShotExit -eq 0 -and $null -ne $obs3DialogPngSize) "exit=$obs3DialogShotExit png=$obs3DialogPngText"

        $summary.observations.obs3 = [ordered]@{
            targetKind = 'separate-process WinForms editor (Win11 Store Notepad auto-saves sessions on SC_CLOSE)'
            editorPid = $editorProc.Id
            waitExit = $obs3WaitExit
            readExit = $obs3ReadExit
            hasUnsavedText = $obs3HasUnsavedText
            closeExit = $obs3CloseExit
            closeReason = $obs3Reason
            closeEnvelope = $obs3Envelope
            closeData = $obs3CloseData
            stillRunning = $stillRunning
            aliveWindows = Read-JsonIfExists $obs3AlivePath
            dialogShotExit = $obs3DialogShotExit
            dialogPngSize = $obs3DialogPngSize
        }
    }
    finally {
        if ($editorProc -and -not $editorProc.HasExited) {
            try { $editorProc.Kill() } catch { }
        }
        if ($editorScriptPath) {
            Remove-FileDoItem -Path $editorScriptPath -Permanent -IgnoreErrors
        }
        if ($notepadTargetPid -gt 0) {
            try { Stop-FileDoProcess -Id $notepadTargetPid -Name 'notepad' } catch { }
        }
        if ($notepadProc -and -not $notepadProc.HasExited) {
            try { $notepadProc.Kill() } catch { }
        }
        try { [void](Invoke-CyrFlipCli -cliArgs @('quit') -timeoutSec 15) } catch { }
        for ($i = 0; $i -lt 25; $i++) {
            if ((Get-FileDoProcessCount -Name 'CyrFlip') -eq 0) { break }
            Start-Sleep -Milliseconds 120
        }
        foreach ($rn in $regNames) {
            $entry = $savedReg[$rn]
            if ($entry.Exists) {
                $tName = if ($entry.Kind -eq [Microsoft.Win32.RegistryValueKind]::DWord) { 'DWord' } else { 'String' }
                Set-ItemProperty -Path $regPath -Name $rn -Value $entry.Value -Type $tName -ErrorAction SilentlyContinue
            } else {
                Remove-ItemProperty -Path $regPath -Name $rn -ErrorAction SilentlyContinue
            }
        }
        $summary.finishedUtc = [DateTime]::UtcNow.ToString('o')
        $summary.elapsedSeconds = [Math]::Round($sw.Elapsed.TotalSeconds, 2)
        $summary.failures = @($failures)
        $summary.passed = ($failures.Count -eq 0)
        $summaryPath = Join-Path $outPath 'live-summary.json'
        Write-FileDoText -Path $summaryPath -Content (($summary | ConvertTo-Json -Depth 10) + [Environment]::NewLine)
    }

    Write-Host ("window-arrange: {0} ({1:0.0} s)" -f $(if ($failures.Count -eq 0) { 'PASS' } else { 'FAIL: ' + ($failures -join '; ') }), $sw.Elapsed.TotalSeconds)
    exit $(if ($failures.Count -eq 0) { 0 } else { 1 })
}

if (-not $Assembly) { $Assembly = Join-Path $repo 'temp\compile\x64\CyrFlip.dll' }
if ((Test-FileDoPaths -Path $Assembly)[$Assembly] -eq 'none') { throw "Not built: $Assembly  (run the compile check, or pass -Assembly)" }

# ---- reflection into the built assembly -----------------------------------------------------------
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Assembly).Path)
$bf = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType("CyrFlip.$name", $true) }
$Arranger = T 'WindowArranger'
$Math = T 'WindowArrangeMath'
$TargetType = T 'PlaceTarget'
$RequestType = T 'WindowShowRequest'
$none = [Threading.CancellationToken]::None
function Arr([string]$method, [object[]]$arguments) {
    $m = $Arranger.GetMethods($bf) | Where-Object { $_.Name -eq $method -and $_.GetParameters().Count -eq $arguments.Count } | Select-Object -First 1
    if (-not $m) { throw "No WindowArranger.$method/$($arguments.Count)" }
    , $m.Invoke($null, $arguments)
}
function Target([hashtable]$members) {
    $t = [Activator]::CreateInstance($TargetType)
    foreach ($k in $members.Keys) { $TargetType.GetProperty($k).SetValue($t, $members[$k]) }
    $t
}
function Request([string]$name) { [Enum]::Parse($RequestType, $name) }
function Describe($g) {
    "state=$($g.State) frame=$($g.Frame.X),$($g.Frame.Y) $($g.Frame.Width)x$($g.Frame.Height) inner=$($g.InnerWidth)x$($g.InnerHeight)"
}

# ---- the throwaway window ---------------------------------------------------------------------------
$formScript = @'
[void][Reflection.Assembly]::LoadWithPartialName('System.Windows.Forms')
Add-Type -Namespace W -Name D -MemberDefinition '[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(System.IntPtr c);'
[void][W.D]::SetProcessDpiAwarenessContext([IntPtr](-4))
$f = New-Object System.Windows.Forms.Form
$f.Text = $env:ARRANGE_TITLE
$f.StartPosition = 'Manual'
$f.Location = New-Object System.Drawing.Point(120, 120)
$f.Size = New-Object System.Drawing.Size(640, 480)
if ($env:ARRANGE_MIN -eq '1') { $f.MinimumSize = New-Object System.Drawing.Size(700, 400) }
$script:ask = $env:ARRANGE_ASK -eq '1'
$f.Add_FormClosing({ param($s, $e)
    if ($script:ask) {
        $r = [System.Windows.Forms.MessageBox]::Show($s, 'Save changes?', 'ARRANGE-SAVE-QUESTION', 'YesNo')
        if ($r -eq 'No') { $e.Cancel = $true }
    }
})
[System.Windows.Forms.Application]::Run($f)
'@
$formPath = Join-Path ([IO.Path]::GetTempPath()) ("arrange-form-{0}.ps1" -f [Guid]::NewGuid().ToString('N'))
Write-FileDoText -Path $formPath -Content ($formScript + [Environment]::NewLine) -Bom:($PSVersionTable.PSEdition -eq 'Desktop')
$selfProc = Get-FileDoProcesses -Name @([Diagnostics.Process]::GetCurrentProcess().ProcessName) | Where-Object { $_.pid -eq $PID } | Select-Object -First 1
$host7 = if ($selfProc -and $selfProc.path) { $selfProc.path } else { (Get-Process -Id $PID).Path }
$started = @()

function Start-TestWindow([string]$title, [hashtable]$environment) {
    foreach ($k in $environment.Keys) { Set-Item -Path "Env:$k" -Value $environment[$k] }
    $env:ARRANGE_TITLE = $title
    $p = Start-Process $host7 -ArgumentList '-NoProfile', '-STA', '-File', $formPath -PassThru
    $script:started += $p
    for ($i = 0; $i -lt 100; $i++) {
        Start-Sleep -Milliseconds 50
        $p.Refresh()
        if ($p.MainWindowHandle -ne [IntPtr]::Zero -and $p.MainWindowTitle -eq $title) { return $p.MainWindowHandle }
    }
    throw "The test window '$title' did not appear."
}

try {
    Write-Host 'Placement, state and the polite close (the Windows side of the arranging verbs):'
    $h = Start-TestWindow 'ARRANGE-TEST' @{ ARRANGE_ASK = '1'; ARRANGE_MIN = '0' }

    # 1. inner size - the content area is what a picture of the content is
    $g = (Arr 'Place' @($h, (Target @{ X = [int]20; Y = [int]30; Width = [int]1000; Height = [int]600; Inner = $true }), $none))[0]
    Check 'inner size 1000 x 600 at 20,30' ($g.InnerWidth -eq 1000 -and $g.InnerHeight -eq 600 -and $g.Frame.X -eq 20 -and $g.Frame.Y -eq 30) (Describe $g)

    # 2. outer size - the frame `window list` reports
    $g = (Arr 'Place' @($h, (Target @{ Width = [int]900; Height = [int]500 }), $none))[0]
    Check 'outer size 900 x 500' ($g.Frame.Width -eq 900 -and $g.Frame.Height -eq 500) (Describe $g)

    # 3. the state verbs
    $g = (Arr 'SetState' @($h, (Request 'Minimize')))[0]
    Check 'minimize' ($g.State.ToString() -eq 'Minimized') (Describe $g)
    $g = (Arr 'SetState' @($h, (Request 'Normal')))[0]
    Check 'restore keeps the size' ($g.State.ToString() -eq 'Normal' -and $g.Frame.Width -eq 900 -and $g.Frame.Height -eq 500) (Describe $g)
    $g = (Arr 'SetState' @($h, (Request 'Maximize')))[0]
    Check 'maximize' ($g.State.ToString() -eq 'Maximized') (Describe $g)
    $g = (Arr 'SetState' @($h, (Request 'Normal')))[0]
    Check 'back to normal' ($g.State.ToString() -eq 'Normal' -and $g.Frame.Width -eq 900) (Describe $g)

    # 5 (before 4: this window asks a question). a polite close of a program that asks first
    $o = (Arr 'Close' @($h, [int]4000, $none))[0]
    $alive = (Arr 'Measure' @($h))[0]
    Check 'close names the question, ends nothing' ((-not $o.Gone) -and $o.DialogTitle -eq 'ARRANGE-SAVE-QUESTION' -and $null -ne $alive) "gone=$($o.Gone) dialog='$($o.DialogTitle)' after $($o.ElapsedMs) ms"

    # 4. a window with a minimum size of its own
    $h2 = Start-TestWindow 'ARRANGE-MINIMUM' @{ ARRANGE_ASK = '0'; ARRANGE_MIN = '1' }
    $asked = Target @{ Width = [int]300; Height = [int]200 }
    $g = (Arr 'Place' @($h2, $asked, $none))[0]
    $reached = [bool]($Math.GetMethod('SizeReached', $bf).Invoke($null, @($asked, $g)))
    Check 'a size below the window''s minimum is not reached, and says so' ((-not $reached) -and $g.Frame.Width -gt 300 -and $g.Frame.Height -gt 200) (Describe $g)
}
finally {
    foreach ($p in $started) { Stop-FileDoChild $p }
    Remove-FileDoItem -Path $formPath -Permanent -IgnoreErrors
}

Write-Host ("window-arrange: {0} ({1:0.0} s)" -f $(if ($failures.Count -eq 0) { 'PASS' } else { 'FAIL: ' + ($failures -join '; ') }), $sw.Elapsed.TotalSeconds)
exit $(if ($failures.Count -eq 0) { 0 } else { 1 })
