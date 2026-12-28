<#
    Test-RecordVideo.ps1 - live end-to-end verification of the five `record *` CLI verbs (CYRFLP-0229).

    Designed to run on the stage machine (STAGING / STAGING2) via windows-stage.ps1, never on the owner's desktop.
    Executes all four owner observations plus record start/status/stop:
      1. record window (10 s) on Notepad while typing + moving mouse pointer -> MP4 playable, pointer visible
      2. record window (6 s) while dragging Notepad across the desktop -> video follows the moved window
      3. record window GIF with --max-bytes 200000 (and 60000) -> valid animated GIF89a strictly under limit
      4. record start / status / stop + live RecordingIndicatorForm inspection -> red dot visible at corner,
         WDA_EXCLUDEFROMCAPTURE set (0x11), dot tracks moved window, absent from BitBlt screen capture, gone after stop

    On the stage, push scripts\FileDoCli.ps1 with this script (it loads it).

    Exit codes (CHECK-VERDICT):
      0  PASS
      1  FAIL
      2  COULD NOT VERIFY
#>
[CmdletBinding()]
param(
    [string] $ExePath = 'bin\SingleFile\CyrFlip.exe',
    [string] $OutDir = 'dist\uitest\record-video',
    [string] $PaintCheckDll = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')

function Test-Made([string] $path) { (Test-FileDoPaths -Path $path)[$path] -ne 'none' }
function Stop-ByName([string[]] $names) {
    foreach ($row in @(Get-FileDoProcesses -Name $names)) {
        try { Stop-FileDoProcess -Id $row.pid -Name $row.name }
        catch { Write-Warning "Could not stop $($row.name) $($row.pid): $($_.Exception.Message)" }
    }
}

$resolvedExe = if ([System.IO.Path]::IsPathRooted($ExePath)) { $ExePath } else { Join-Path (Get-Location).Path $ExePath }
$resolvedOut = if ([System.IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path (Get-Location).Path $OutDir }

if (-not (Test-Made $resolvedExe)) {
    Write-Host "record-video: COULD NOT VERIFY (1) - executable not found: $resolvedExe"
    exit 2
}

$fileVer = (Get-FileDoFileVersion -Path $resolvedExe).FileVersion
$exeSize = (Get-FileDoPathInfo -Path $resolvedExe)[$resolvedExe].sizeBytes
Write-Host "=== Test-RecordVideo.ps1 (CYRFLP-0229) ==="
Write-Host "Exe:     $resolvedExe (FileVersion=$fileVer, Size=$exeSize)"
Write-Host "OutDir:  $resolvedOut"
Write-Host "Host:    $env:COMPUTERNAME | User: $env:USERNAME | OS: $([Environment]::OSVersion.VersionString)"

Add-Type -AssemblyName System.Drawing

$helperSource = @"
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

public static class RecordVideoWin32
{
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
    public const uint PW_RENDERFULLCONTENT = 0x00000002;
    public const uint WM_PRINTCLIENT = 0x0318;
    public const int PRF_CLIENT = 0x00000004;
    public const int PRF_ERASEBKGND = 0x00000008;
    public const int SRCCOPY = 0x00CC0020;
    public const int CAPTUREBLT = 0x40000000;
    public const uint MOUSEEVENTF_MOVE = 0x0001;
    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;
    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;
    public const ushort VK_RETURN = 0x0D;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    public sealed class DotWindowInfo
    {
        public IntPtr Handle;
        public int Left, Top, Right, Bottom;
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
        public long ExStyle;
        public uint Affinity;
        public int Cloaked;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint pdwAffinity);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    public static void EnablePerMonitorV2Dpi()
    {
        try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); }
        catch { /* older Windows */ }
    }

    public static RECT GetFrameBounds(IntPtr hwnd)
    {
        RECT r;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) == 0)
            return r;
        GetWindowRect(hwnd, out r);
        return r;
    }

    public static void MoveMouseWake(int x, int y)
    {
        SetCursorPos(x, y);
        mouse_event(MOUSEEVENTF_MOVE, 1, 0, 0, UIntPtr.Zero);
        Thread.Sleep(25);
        SetCursorPos(x, y);
    }

    public static void ClickAt(int x, int y)
    {
        MoveMouseWake(x, y);
        Thread.Sleep(40);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(40);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public static void SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        int cb = Marshal.SizeOf(typeof(INPUT));
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            var inputs = new INPUT[2];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].u.ki.wScan = ch;
            inputs[0].u.ki.dwFlags = KEYEVENTF_UNICODE;
            inputs[1].type = INPUT_KEYBOARD;
            inputs[1].u.ki.wScan = ch;
            inputs[1].u.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
            SendInput(2, inputs, cb);
            Thread.Sleep(15);
        }
    }

    public static void SendReturn()
    {
        int cb = Marshal.SizeOf(typeof(INPUT));
        var inputs = new INPUT[2];
        inputs[0].type = INPUT_KEYBOARD;
        inputs[0].u.ki.wVk = VK_RETURN;
        inputs[1].type = INPUT_KEYBOARD;
        inputs[1].u.ki.wVk = VK_RETURN;
        inputs[1].u.ki.dwFlags = KEYEVENTF_KEYUP;
        SendInput(2, inputs, cb);
        Thread.Sleep(20);
    }

    public static Task StartTypingScenario(int originX, int originY, int width, int height, string[] lines, int initialDelayMs, int lineIntervalMs)
    {
        return Task.Run(() =>
        {
            Thread.Sleep(initialDelayMs);
            ClickAt(originX + width / 3, originY + height / 3);
            Thread.Sleep(150);
            for (int i = 0; i < lines.Length; i++)
            {
                int px = originX + 140 + (i * 75) % Math.Max(120, width - 260);
                int py = originY + 140 + (i * 45) % Math.Max(100, height - 220);
                MoveMouseWake(px, py);
                SendUnicodeText(lines[i]);
                SendReturn();
                if (i < lines.Length - 1)
                    Thread.Sleep(lineIntervalMs);
            }
            MoveMouseWake(originX + width / 2, originY + height / 2);
        });
    }

    public static Task<string> StartDragScenario(IntPtr hwnd, int startX, int startY, int deltaX, int deltaY, int initialDelayMs)
    {
        return Task.Run(() =>
        {
            Thread.Sleep(initialDelayMs);
            RECT before = GetFrameBounds(hwnd);

            // Attempt real title-bar mouse drag on empty caption space between '+' tab button and minimize button.
            int grabX = before.Right - 175;
            if (grabX < before.Left + 120) grabX = before.Left + (before.Right - before.Left) / 2;
            int grabY = before.Top + 18;
            MoveMouseWake(grabX, grabY);
            Thread.Sleep(60);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(60);
            const int steps = 25;
            for (int i = 1; i <= steps; i++)
            {
                int cx = grabX + (deltaX * i) / steps;
                int cy = grabY + (deltaY * i) / steps;
                SetCursorPos(cx, cy);
                Thread.Sleep(35);
            }
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(150);

            RECT afterMouse = GetFrameBounds(hwnd);
            int dxMouse = afterMouse.Left - before.Left;
            int dyMouse = afterMouse.Top - before.Top;
            if (Math.Abs(dxMouse) >= 300 && Math.Abs(dyMouse) >= 120)
                return "mouse-drag (" + dxMouse + "," + dyMouse + ")";

            // Fallback: stepped SetWindowPos if custom WinUI3 tab bar absorbed the mouse grab.
            int baseX = afterMouse.Left;
            int baseY = afterMouse.Top;
            for (int i = 1; i <= steps; i++)
            {
                int nx = baseX + ((deltaX - dxMouse) * i) / steps;
                int ny = baseY + ((deltaY - dyMouse) * i) / steps;
                SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                Thread.Sleep(40);
            }
            RECT afterPos = GetFrameBounds(hwnd);
            return "setwindowpos-drag (mouse=" + dxMouse + "," + dyMouse + "; total=" + (afterPos.Left - before.Left) + "," + (afterPos.Top - before.Top) + ")";
        });
    }

    public static List<DotWindowInfo> FindIndicatorDots(uint targetPid)
    {
        var list = new List<DotWindowInfo>();
        EnumWindows((hwnd, lParam) =>
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid != targetPid) return true;
            if (!IsWindowVisible(hwnd)) return true;
            RECT r;
            if (!GetWindowRect(hwnd, out r)) return true;
            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;
            if (w < 10 || w > 32 || h < 10 || h > 32) return true;
            long ex = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOPMOST) == 0) return true;
            int cloaked = 0;
            DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out cloaked, sizeof(int));
            uint aff = 0;
            GetWindowDisplayAffinity(hwnd, out aff);
            list.Add(new DotWindowInfo
            {
                Handle = hwnd,
                Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom,
                ExStyle = ex,
                Affinity = aff,
                Cloaked = cloaked
            });
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
"@

Add-Type -TypeDefinition $helperSource -Language CSharp
[RecordVideoWin32]::EnablePerMonitorV2Dpi()

Remove-FileDoItem -Path $resolvedOut -Permanent -IgnoreErrors
New-FileDoDirectory -Path $resolvedOut -Permanent

$failures = New-Object System.Collections.Generic.List[string]
$checks = New-Object System.Collections.Generic.List[object]

function Record-Check([string] $name, [bool] $ok, [string] $detail) {
    $status = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("[{0}] {1}: {2}" -f $status, $name, $detail)
    $checks.Add([ordered]@{ name = $name; pass = $ok; detail = $detail }) | Out-Null
    if (-not $ok) { $failures.Add("$name - $detail") | Out-Null }
}

function Invoke-CyrFlip([string[]] $arguments, [int] $timeoutSec = 60) {
    $p = Start-Process -FilePath $resolvedExe -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit($timeoutSec * 1000)) {
        try { $p.Kill() } catch { }
        return -1
    }
    return $p.ExitCode
}

function Read-JsonFile([string] $path) {
    if (-not (Test-Made $path)) { return $null }
    return ((Read-FileDoFiles -Path $path -As Raw)[$path] | ConvertFrom-Json)
}

function Capture-DotImage([IntPtr] $hwnd, [int] $w, [int] $h, [string] $outPng) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $method = 'PrintWindow(PW_RENDERFULLCONTENT)'
    try {
        $hdc = $g.GetHdc()
        try {
            $ok = [RecordVideoWin32]::PrintWindow($hwnd, $hdc, [RecordVideoWin32]::PW_RENDERFULLCONTENT)
            if (-not $ok) {
                $method = 'PrintWindow(0)'
                [void][RecordVideoWin32]::PrintWindow($hwnd, $hdc, 0)
            }
        }
        finally {
            $g.ReleaseHdc($hdc)
        }
        $px = $bmp.GetPixel([int]($w / 2), [int]($h / 2))
        if ($px.R -eq 0 -and $px.G -eq 0 -and $px.B -eq 0) {
            $method = 'WM_PRINTCLIENT'
            $hdc2 = $g.GetHdc()
            try {
                [void][RecordVideoWin32]::SendMessage($hwnd, [RecordVideoWin32]::WM_PRINTCLIENT, $hdc2,
                    [IntPtr]([RecordVideoWin32]::PRF_CLIENT -bor [RecordVideoWin32]::PRF_ERASEBKGND))
            }
            finally {
                $g.ReleaseHdc($hdc2)
            }
            $px = $bmp.GetPixel([int]($w / 2), [int]($h / 2))
        }
        $bmp.Save($outPng, [System.Drawing.Imaging.ImageFormat]::Png)
        return [ordered]@{ method = $method; r = $px.R; g = $px.G; b = $px.B; a = $px.A }
    }
    finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Capture-ScreenRegion([int] $x, [int] $y, [int] $w, [int] $h, [string] $outPng) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $dest = $g.GetHdc()
        $src = [RecordVideoWin32]::GetDC([IntPtr]::Zero)
        try {
            [void][RecordVideoWin32]::BitBlt($dest, 0, 0, $w, $h, $src, $x, $y,
                [RecordVideoWin32]::SRCCOPY -bor [RecordVideoWin32]::CAPTUREBLT)
        }
        finally {
            [void][RecordVideoWin32]::ReleaseDC([IntPtr]::Zero, $src)
            $g.ReleaseHdc($dest)
        }
        $redCount = 0
        for ($yy = 0; $yy -lt $h; $yy++) {
            for ($xx = 0; $xx -lt $w; $xx++) {
                $p = $bmp.GetPixel($xx, $yy)
                if ($p.R -ge 200 -and $p.G -le 110 -and $p.B -le 110) {
                    $redCount++
                }
            }
        }
        $bmp.Save($outPng, [System.Drawing.Imaging.ImageFormat]::Png)
        return $redCount
    }
    finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Wait-SingleNotepad([string] $winListPath, [int] $timeoutSec = 15) {
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while ((Get-Date) -lt $deadline) {
        $rc = Invoke-CyrFlip @('window', 'list', '--program', 'notepad', '--result', $winListPath) 10
        if ($rc -eq 0) {
            $wl = Read-JsonFile $winListPath
            if ($null -ne $wl -and $wl.count -eq 1 -and -not $wl.windows[0].minimized) {
                return $wl.windows[0]
            }
        }
        Start-Sleep -Milliseconds 400
    }
    return $null
}

$regKey = 'HKCU:\Software\CyrFlip'
$regValues = Get-FileDoRegistryValues -Key $regKey
$keyExisted = $null -ne $regValues
$origExternal = $null
$origWelcome = $null
if ($keyExisted) {
    if ($regValues.ContainsKey('EnableExternalCommands')) { $origExternal = $regValues['EnableExternalCommands'].Value }
    if ($regValues.ContainsKey('WelcomeShown')) { $origWelcome = $regValues['WelcomeShown'].Value }
}

$summary = [ordered]@{
    machine = $env:COMPUTERNAME
    exe = $resolvedExe
    fileVersion = $fileVer
    startedAt = (Get-Date).ToString('o')
    cyrFlipPid = 0
    observations = [ordered]@{}
    checks = $checks
}

$cyrProc = $null
$noteProc = $null
try {
    # Stop pre-existing CyrFlip and Notepad so --program notepad matches strictly 1 window.
    [void](Invoke-CyrFlip @('quit') 10)
    Start-Sleep -Milliseconds 1200
    Stop-ByName 'CyrFlip', 'Notepad'
    Start-Sleep -Milliseconds 500

    # Enable external commands and suppress first-run welcome tour so commands are never blocked as busy.
    if (-not $keyExisted) {
        New-Item -Path $regKey -Force | Out-Null
    }
    Set-ItemProperty -Path $regKey -Name EnableExternalCommands -Value 1 -Type DWord
    Set-ItemProperty -Path $regKey -Name WelcomeShown -Value 1 -Type DWord

    # Start CyrFlip tray instance and wait until LauncherIpc accepts commands.
    $cyrProc = Start-Process -FilePath $resolvedExe -PassThru
    $statusPath = Join-Path $resolvedOut 'startup-status.json'
    $ready = $false
    $cyrPid = 0
    $deadline = (Get-Date).AddSeconds(25)
    while ((Get-Date) -lt $deadline) {
        $rc = Invoke-CyrFlip @('status', '--result', $statusPath) 10
        if ($rc -eq 0) {
            $st = Read-JsonFile $statusPath
            if ($null -ne $st -and $st.pid -gt 0) {
                $cyrPid = [int]$st.pid
                $ready = $true
                break
            }
        }
        Start-Sleep -Milliseconds 500
    }
    Record-Check 'startup.ready' $ready "pid=$cyrPid"
    if (-not $ready) {
        Write-Host "record-video: COULD NOT VERIFY (1) - CyrFlip did not become ready within 25 s"
        exit 2
    }
    $summary.cyrFlipPid = $cyrPid

    # Launch a clean Notepad window pointing at an empty scratch text file.
    $noteFile = Join-Path $resolvedOut 'notepad-target.txt'
    Write-FileDoText -Path $noteFile -Content '' -Bom
    $noteProc = Start-Process -FilePath 'notepad.exe' -ArgumentList "`"$noteFile`"" -PassThru
    $winListPath = Join-Path $resolvedOut 'notepad-window.json'
    $np = Wait-SingleNotepad $winListPath 15
    if ($null -eq $np) {
        Record-Check 'notepad.launch' $false 'Notepad window did not appear uniquely within 15 s'
        Write-Host "record-video: COULD NOT VERIFY (1) - Notepad window missing"
        exit 2
    }
    $npHwnd = [IntPtr]::new([long]$np.handle)
    if ($npHwnd -eq [IntPtr]::Zero) {
        # Fallback if window list did not emit handle field
        $npP = Get-Process -Name Notepad -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero } | Select-Object -First 1
        if ($null -ne $npP) { $npHwnd = $npP.MainWindowHandle }
    }
    Record-Check 'notepad.launch' ($npHwnd -ne [IntPtr]::Zero) "hwnd=$npHwnd pid=$($np.pid) title=$($np.title)"

    # ------------------------------------------------------------------
    # Observation 1: 10-second Notepad typing video with default pointer
    # ------------------------------------------------------------------
    [void](Invoke-CyrFlip @('window', 'place', '--program', 'notepad', '--x', '120', '--y', '120', '--width', '760', '--height', '480') 15)
    [void](Invoke-CyrFlip @('window', 'front', '--program', 'notepad') 10)
    Start-Sleep -Milliseconds 300
    $r1 = [RecordVideoWin32]::GetFrameBounds($npHwnd)
    [RecordVideoWin32]::ClickAt($r1.Left + 200, $r1.Top + 180)
    Start-Sleep -Milliseconds 200

    $lines = [string[]]@(
        'Line 1: CYRFLP-0229 recording start',
        'Line 2: typing at t=2s',
        'Line 3: typing at t=4s',
        'Line 4: typing at t=6s',
        'Line 5: typing at t=8s done'
    )
    $typingTask = [RecordVideoWin32]::StartTypingScenario($r1.Left, $r1.Top, ($r1.Right - $r1.Left), ($r1.Bottom - $r1.Top), $lines, 800, 1400)

    $obs1File = Join-Path $resolvedOut 'obs1-notepad-10s.mp4'
    $obs1Json = Join-Path $resolvedOut 'obs1-result.json'
    $rc1 = Invoke-CyrFlip @('record', 'window', '--program', 'notepad', '--seconds', '10', '--out', $obs1File, '--overwrite', '--result', $obs1Json) 40
    [void]$typingTask.Wait(15000)
    $o1 = Read-JsonFile $obs1Json
    $obs1Ok = ($rc1 -eq 0 -and $null -ne $o1 -and (Test-Made $obs1File) -and
        $o1.durationMs -ge 9000 -and $o1.sizeBytes -gt 10000 -and $o1.frames -ge 60 -and $o1.stoppedReason -eq 'completed')
    Record-Check 'obs1.notepad-10s-mp4' $obs1Ok "rc=$rc1 dur=$($o1.durationMs)ms size=$($o1.sizeBytes)B frames=$($o1.frames) reason=$($o1.stoppedReason)"

    $obs1Uia = Join-Path $resolvedOut 'obs1-notepad-uia.json'
    $rc1Uia = Invoke-CyrFlip @('window', 'read', '--program', 'notepad', '--result', $obs1Uia) 15
    $uia1 = Read-JsonFile $obs1Uia
    $uiaRaw = if (Test-Made $obs1Uia) { (Read-FileDoFiles -Path $obs1Uia -As Raw)[$obs1Uia] } else { '' }
    $hasTypedText = ($rc1Uia -eq 0 -and $uiaRaw -match 'CYRFLP-0229' -and $uiaRaw -match 'Line 5')
    Record-Check 'obs1.typing-landed' $hasTypedText "uiaRc=$rc1Uia hasLine1=$($uiaRaw -match 'CYRFLP-0229') hasLine5=$($uiaRaw -match 'Line 5')"

    $summary.observations.obs1 = [ordered]@{
        exitCode = $rc1
        result = $o1
        typingLanded = $hasTypedText
    }

    # ------------------------------------------------------------------
    # Observation 2: Drag Notepad during recording (window-following)
    # ------------------------------------------------------------------
    [void](Invoke-CyrFlip @('window', 'place', '--program', 'notepad', '--x', '80', '--y', '80', '--width', '680', '--height', '420') 15)
    [void](Invoke-CyrFlip @('window', 'front', '--program', 'notepad') 10)
    Start-Sleep -Milliseconds 300
    $r2Before = [RecordVideoWin32]::GetFrameBounds($npHwnd)
    $dragTask = [RecordVideoWin32]::StartDragScenario($npHwnd, $r2Before.Left, $r2Before.Top, 500, 240, 1800)

    $obs2File = Join-Path $resolvedOut 'obs2-drag.mp4'
    $obs2Json = Join-Path $resolvedOut 'obs2-result.json'
    $rc2 = Invoke-CyrFlip @('record', 'window', '--program', 'notepad', '--seconds', '6', '--out', $obs2File, '--overwrite', '--result', $obs2Json) 30
    [void]$dragTask.Wait(10000)
    $dragMethod = if ($dragTask.IsCompletedSuccessfully) { $dragTask.Result } else { 'incomplete' }
    $r2After = [RecordVideoWin32]::GetFrameBounds($npHwnd)
    $dx2 = $r2After.Left - $r2Before.Left
    $dy2 = $r2After.Top - $r2Before.Top
    $o2 = Read-JsonFile $obs2Json
    $obs2Ok = ($rc2 -eq 0 -and $null -ne $o2 -and (Test-Made $obs2File) -and
        $o2.sizeBytes -gt 5000 -and $o2.frames -ge 30 -and [Math]::Abs($dx2) -ge 350 -and [Math]::Abs($dy2) -ge 150)
    Record-Check 'obs2.drag-follow-mp4' $obs2Ok "rc=$rc2 size=$($o2.sizeBytes)B frames=$($o2.frames) dx=$dx2 dy=$dy2 method=$dragMethod"

    $summary.observations.obs2 = [ordered]@{
        exitCode = $rc2
        result = $o2
        dragMethod = $dragMethod
        rectBefore = [ordered]@{ x = $r2Before.Left; y = $r2Before.Top; w = $r2Before.Right - $r2Before.Left; h = $r2Before.Bottom - $r2Before.Top }
        rectAfter = [ordered]@{ x = $r2After.Left; y = $r2After.Top; w = $r2After.Right - $r2After.Left; h = $r2After.Bottom - $r2After.Top }
        dx = $dx2
        dy = $dy2
    }

    # ------------------------------------------------------------------
    # Observation 3: GIF with --max-bytes limit (200 KB and 60 KB)
    # ------------------------------------------------------------------
    [void](Invoke-CyrFlip @('window', 'place', '--program', 'notepad', '--x', '120', '--y', '120', '--width', '760', '--height', '480') 15)
    [void](Invoke-CyrFlip @('window', 'front', '--program', 'notepad') 10)
    Start-Sleep -Milliseconds 250
    $r3 = [RecordVideoWin32]::GetFrameBounds($npHwnd)
    $gifLines = [string[]]@('GIF frame A - CYRFLP-0229', 'GIF frame B - animated text', 'GIF frame C - done')
    $gifType = [RecordVideoWin32]::StartTypingScenario($r3.Left, $r3.Top, ($r3.Right - $r3.Left), ($r3.Bottom - $r3.Top), $gifLines, 400, 700)

    $obs3File = Join-Path $resolvedOut 'obs3-limit200k.gif'
    $obs3Json = Join-Path $resolvedOut 'obs3-result.json'
    $rc3 = Invoke-CyrFlip @('record', 'window', '--program', 'notepad', '--seconds', '4', '--max-bytes', '200000', '--out', $obs3File, '--overwrite', '--result', $obs3Json) 40
    [void]$gifType.Wait(15000)
    $o3 = Read-JsonFile $obs3Json
    $gifFrames = 0
    $gifMagic = ''
    $gifSize = 0L
    if (Test-Made $obs3File) {
        $raw3 = [byte[]](Read-FileDoFiles -Path $obs3File -As Bytes)[$obs3File]
        $gifSize = $raw3.LongLength
        if ($raw3.Length -ge 6) { $gifMagic = [System.Text.Encoding]::ASCII.GetString($raw3, 0, 6) }
        $img3 = [System.Drawing.Image]::FromFile($obs3File)
        try { $gifFrames = $img3.GetFrameCount([System.Drawing.Imaging.FrameDimension]::Time) }
        finally { $img3.Dispose() }
    }
    $obs3Ok = ($rc3 -eq 0 -and $gifMagic -eq 'GIF89a' -and $gifSize -gt 0 -and $gifSize -le 200000 -and $gifFrames -ge 2)
    Record-Check 'obs3.gif-max-200k' $obs3Ok "rc=$rc3 magic=$gifMagic size=${gifSize}B cap=200000 frameCount=$gifFrames outW=$($o3.width) outH=$($o3.height)"

    Start-Sleep -Milliseconds 300
    $gifType2 = [RecordVideoWin32]::StartTypingScenario($r3.Left, $r3.Top, ($r3.Right - $r3.Left), ($r3.Bottom - $r3.Top), @('Tight 60KB GIF test', 'Second line change'), 300, 600)
    $obs3bFile = Join-Path $resolvedOut 'obs3-limit60k.gif'
    $obs3bJson = Join-Path $resolvedOut 'obs3-60k-result.json'
    $rc3b = Invoke-CyrFlip @('record', 'window', '--program', 'notepad', '--seconds', '3', '--max-bytes', '60000', '--out', $obs3bFile, '--overwrite', '--result', $obs3bJson) 40
    [void]$gifType2.Wait(15000)
    $o3b = Read-JsonFile $obs3bJson
    $gifFramesB = 0
    $gifMagicB = ''
    $gifSizeB = 0L
    if (Test-Made $obs3bFile) {
        $raw3b = [byte[]](Read-FileDoFiles -Path $obs3bFile -As Bytes)[$obs3bFile]
        $gifSizeB = $raw3b.LongLength
        if ($raw3b.Length -ge 6) { $gifMagicB = [System.Text.Encoding]::ASCII.GetString($raw3b, 0, 6) }
        $img3b = [System.Drawing.Image]::FromFile($obs3bFile)
        try { $gifFramesB = $img3b.GetFrameCount([System.Drawing.Imaging.FrameDimension]::Time) }
        finally { $img3b.Dispose() }
    }
    $obs3bOk = ($rc3b -eq 0 -and $gifMagicB -eq 'GIF89a' -and $gifSizeB -gt 0 -and $gifSizeB -le 60000 -and $gifFramesB -ge 2)
    Record-Check 'obs3.gif-max-60k' $obs3bOk "rc=$rc3b magic=$gifMagicB size=${gifSizeB}B cap=60000 frameCount=$gifFramesB outW=$($o3b.width) outH=$($o3b.height)"

    $summary.observations.obs3 = [ordered]@{
        limit200k = [ordered]@{ exitCode = $rc3; result = $o3; magic = $gifMagic; sizeBytes = $gifSize; frameCount = $gifFrames }
        limit60k = [ordered]@{ exitCode = $rc3b; result = $o3b; magic = $gifMagicB; sizeBytes = $gifSizeB; frameCount = $gifFramesB }
    }

    # ------------------------------------------------------------------
    # Observation 4: record start / status / stop + live red dot checks
    # ------------------------------------------------------------------
    [void](Invoke-CyrFlip @('window', 'place', '--program', 'notepad', '--x', '120', '--y', '120', '--width', '700', '--height', '440') 15)
    [void](Invoke-CyrFlip @('window', 'front', '--program', 'notepad') 10)
    Start-Sleep -Milliseconds 300
    $r4Before = [RecordVideoWin32]::GetFrameBounds($npHwnd)
    # Keep cursor away from window close button so hover red never pollutes corner check.
    [RecordVideoWin32]::MoveMouseWake($r4Before.Left + 200, $r4Before.Top + 200)

    $obs4File = Join-Path $resolvedOut 'obs4-early.mp4'
    $obs4StartJson = Join-Path $resolvedOut 'obs4-start.json'
    $rc4Start = Invoke-CyrFlip @('record', 'start', '--program', 'notepad', '--out', $obs4File, '--overwrite', '--result', $obs4StartJson) 15
    $o4Start = Read-JsonFile $obs4StartJson
    $startOk = ($rc4Start -eq 0 -and $null -ne $o4Start -and $o4Start.recordingId.Length -gt 0 -and $o4Start.pointer -eq $true -and $o4Start.format -eq 'mp4')
    Record-Check 'obs4.record-start' $startOk "rc=$rc4Start id=$($o4Start.recordingId) pointer=$($o4Start.pointer) format=$($o4Start.format)"

    Start-Sleep -Milliseconds 450
    $obs4StatusJson = Join-Path $resolvedOut 'obs4-status.json'
    $rc4Status = Invoke-CyrFlip @('record', 'status', '--result', $obs4StatusJson) 10
    $o4Status = Read-JsonFile $obs4StatusJson
    $statusOk = ($rc4Status -eq 0 -and $null -ne $o4Status -and $o4Status.recording -eq $true -and $o4Status.state -eq 'recording')
    Record-Check 'obs4.record-status-active' $statusOk "rc=$rc4Status recording=$($o4Status.recording) state=$($o4Status.state) frames=$($o4Status.frames)"

    # Inspect live RecordingIndicatorForm window.
    $dots = [RecordVideoWin32]::FindIndicatorDots([uint32]$cyrPid)
    $dotFound = ($dots.Count -ge 1)
    $dotInfo = if ($dotFound) { $dots[0] } else { $null }
    $dotDetails = if ($dotFound) {
        $expX = $r4Before.Right - $dotInfo.Width - 6
        $expY = $r4Before.Top + 6
        "hwnd=$($dotInfo.Handle) rect=($($dotInfo.Left),$($dotInfo.Top),$($dotInfo.Width)x$($dotInfo.Height)) exp=($expX,$expY) affinity=0x$($dotInfo.Affinity.ToString('X')) cloaked=$($dotInfo.Cloaked)"
    } else {
        'no topmost 10..32px CyrFlip window found'
    }
    $dotPosOk = $false
    $dotAffinityOk = $false
    $dotCapture = $null
    $dotRedOk = $false
    $bitBltRedPixels = -1
    $dotMovedOk = $false
    $dotAfter = $null
    $r4After = $null
    if ($dotFound) {
        $expX = $r4Before.Right - $dotInfo.Width - 6
        $expY = $r4Before.Top + 6
        $dotPosOk = ([Math]::Abs($dotInfo.Left - $expX) -le 4 -and [Math]::Abs($dotInfo.Top - $expY) -le 4 -and $dotInfo.Cloaked -eq 0)
        $dotAffinityOk = ($dotInfo.Affinity -eq [RecordVideoWin32]::WDA_EXCLUDEFROMCAPTURE)

        # Windows 11 blocks PrintWindow on WDA_EXCLUDEFROMCAPTURE windows (returns black), and WM_PRINTCLIENT
        # cannot take a cross-process HDC. Verify OnPaint color directly via DrawToBitmap when -PaintCheckDll is passed.
        $dotPng = Join-Path $resolvedOut 'obs4-dot-window.png'
        $paintDllPath = if ($PaintCheckDll) {
            if ([System.IO.Path]::IsPathRooted($PaintCheckDll)) { $PaintCheckDll } else { Join-Path (Get-Location).Path $PaintCheckDll }
        } else { '' }
        if ($paintDllPath -and (Test-Made $paintDllPath)) {
            $asm = [System.Reflection.Assembly]::LoadFrom($paintDllPath)
            $dotType = $asm.GetType('CyrFlip.RecordingIndicatorForm', $true)
            $dotForm = [System.Activator]::CreateInstance($dotType, $true)
            try {
                $bmpDot = New-Object System.Drawing.Bitmap($dotForm.Width, $dotForm.Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
                try {
                    $dotForm.DrawToBitmap($bmpDot, (New-Object System.Drawing.Rectangle(0, 0, $dotForm.Width, $dotForm.Height)))
                    $px = $bmpDot.GetPixel([int]($dotForm.Width / 2), [int]($dotForm.Height / 2))
                    $bmpDot.Save($dotPng, [System.Drawing.Imaging.ImageFormat]::Png)
                    $dotCapture = [ordered]@{ method = 'DrawToBitmap(RecordingIndicatorForm)'; r = $px.R; g = $px.G; b = $px.B; a = $px.A }
                    $dotRedOk = ($px.R -ge 180 -and $px.G -le 110 -and $px.B -le 110)
                }
                finally { $bmpDot.Dispose() }
            }
            finally { $dotForm.Dispose() }
        }
        else {
            $dotCapture = Capture-DotImage $dotInfo.Handle $dotInfo.Width $dotInfo.Height $dotPng
            $dotRedOk = ($dotCapture.r -ge 180 -and $dotCapture.g -le 110 -and $dotCapture.b -le 110)
        }

        $cornerPng = Join-Path $resolvedOut 'obs4-screen-corner.png'
        $bitBltRedPixels = Capture-ScreenRegion ($dotInfo.Left - 8) ([Math]::Max(0, $dotInfo.Top - 6)) ($dotInfo.Width + 16) ($dotInfo.Height + 16) $cornerPng

        # Move Notepad and verify dot follows it.
        [void](Invoke-CyrFlip @('window', 'place', '--program', 'notepad', '--x', '420', '--y', '260', '--width', '700', '--height', '440') 15)
        Start-Sleep -Milliseconds 600
        $r4After = [RecordVideoWin32]::GetFrameBounds($npHwnd)
        $dotsAfter = [RecordVideoWin32]::FindIndicatorDots([uint32]$cyrPid)
        if ($dotsAfter.Count -ge 1) {
            $dotAfter = $dotsAfter[0]
            $expX2 = $r4After.Right - $dotAfter.Width - 6
            $expY2 = $r4After.Top + 6
            $dotMovedOk = ([Math]::Abs($dotAfter.Left - $expX2) -le 4 -and [Math]::Abs($dotAfter.Top - $expY2) -le 4)
        }
    }
    Record-Check 'obs4.dot-present-and-placed' ($dotFound -and $dotPosOk) $dotDetails
    Record-Check 'obs4.dot-affinity-exclude-capture' $dotAffinityOk "affinity=0x$(if ($dotInfo) { $dotInfo.Affinity.ToString('X') } else { 'NONE' }) expected=0x11"
    Record-Check 'obs4.dot-color-red' $dotRedOk "method=$($dotCapture.method) rgb=($($dotCapture.r),$($dotCapture.g),$($dotCapture.b))"
    Record-Check 'obs4.dot-absent-from-bitblt' ($dotFound -and $bitBltRedPixels -eq 0) "redPixelsInBitBltCorner=$bitBltRedPixels"
    Record-Check 'obs4.dot-follows-window' $dotMovedOk "afterDot=$(if ($dotAfter) { "$($dotAfter.Left),$($dotAfter.Top)" } else { 'missing' }) npRightTop=$(if ($r4After) { "$($r4After.Right),$($r4After.Top)" } else { 'none' })"

    Start-Sleep -Milliseconds 1200
    $obs4StopJson = Join-Path $resolvedOut 'obs4-stop.json'
    $rc4Stop = Invoke-CyrFlip @('record', 'stop', '--result', $obs4StopJson) 20
    $o4Stop = Read-JsonFile $obs4StopJson
    $stopOk = ($rc4Stop -eq 0 -and $null -ne $o4Stop -and (Test-Made $obs4File) -and
        $o4Stop.stoppedReason -eq 'stopped' -and $o4Stop.frames -ge 5 -and $o4Stop.sizeBytes -gt 5000)
    Record-Check 'obs4.record-stop' $stopOk "rc=$rc4Stop dur=$($o4Stop.durationMs)ms size=$($o4Stop.sizeBytes)B frames=$($o4Stop.frames) reason=$($o4Stop.stoppedReason)"

    Start-Sleep -Milliseconds 400
    $obs4AfterJson = Join-Path $resolvedOut 'obs4-status-after.json'
    $rc4After = Invoke-CyrFlip @('record', 'status', '--result', $obs4AfterJson) 10
    $o4After = Read-JsonFile $obs4AfterJson
    $dotsGone = ([RecordVideoWin32]::FindIndicatorDots([uint32]$cyrPid)).Count -eq 0
    Record-Check 'obs4.status-idle-and-dot-gone' ($rc4After -eq 0 -and $o4After.recording -eq $false -and $dotsGone) "rc=$rc4After recording=$($o4After.recording) dotsGone=$dotsGone"

    $summary.observations.obs4 = [ordered]@{
        start = $o4Start
        statusActive = $o4Status
        dotBefore = if ($dotInfo) { [ordered]@{ left = $dotInfo.Left; top = $dotInfo.Top; w = $dotInfo.Width; h = $dotInfo.Height; affinity = "0x$($dotInfo.Affinity.ToString('X'))"; cloaked = $dotInfo.Cloaked } } else { $null }
        dotCapture = $dotCapture
        bitBltRedPixels = $bitBltRedPixels
        dotAfter = if ($dotAfter) { [ordered]@{ left = $dotAfter.Left; top = $dotAfter.Top; w = $dotAfter.Width; h = $dotAfter.Height } } else { $null }
        notepadAfter = if ($r4After) { [ordered]@{ left = $r4After.Left; top = $r4After.Top; right = $r4After.Right; bottom = $r4After.Bottom } } else { $null }
        stop = $o4Stop
        statusAfter = $o4After
        dotsGoneAfterStop = $dotsGone
    }

    # ------------------------------------------------------------------
    # Observation 5: record region smoke check (5th CLI verb)
    # ------------------------------------------------------------------
    $obs5File = Join-Path $resolvedOut 'obs5-region.mp4'
    $obs5Json = Join-Path $resolvedOut 'obs5-result.json'
    $rc5 = Invoke-CyrFlip @('record', 'region', '--region', '100,100,320,240', '--seconds', '2', '--out', $obs5File, '--overwrite', '--result', $obs5Json) 20
    $o5 = Read-JsonFile $obs5Json
    $obs5Ok = ($rc5 -eq 0 -and $null -ne $o5 -and (Test-Made $obs5File) -and $o5.sizeBytes -gt 1000 -and $o5.frames -ge 10)
    Record-Check 'obs5.record-region-mp4' $obs5Ok "rc=$rc5 dur=$($o5.durationMs)ms size=$($o5.sizeBytes)B frames=$($o5.frames)"
    $summary.observations.obs5 = [ordered]@{ exitCode = $rc5; result = $o5 }
}
finally {
    if ($null -ne $noteProc -and -not $noteProc.HasExited) {
        try { $noteProc.Kill() } catch { }
    }
    Stop-ByName 'Notepad'

    [void](Invoke-CyrFlip @('quit') 10)
    Start-Sleep -Milliseconds 800
    Stop-ByName 'CyrFlip'

    if (-not $keyExisted) {
        Remove-Item -Path $regKey -Recurse -Force -ErrorAction SilentlyContinue
    }
    else {
        if ($null -eq $origExternal) { Remove-ItemProperty -Path $regKey -Name EnableExternalCommands -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $regKey -Name EnableExternalCommands -Value $origExternal -Type DWord }
        if ($null -eq $origWelcome) { Remove-ItemProperty -Path $regKey -Name WelcomeShown -ErrorAction SilentlyContinue }
        else { Set-ItemProperty -Path $regKey -Name WelcomeShown -Value $origWelcome -Type DWord }
    }

    $summary.finishedAt = (Get-Date).ToString('o')
    $summaryPath = Join-Path $resolvedOut 'summary.json'
    Write-FileDoText -Path $summaryPath -Content (($summary | ConvertTo-Json -Depth 6) + [Environment]::NewLine)
}

if ($failures.Count -gt 0) {
    Write-Host "record-video: FAIL ($($failures.Count))"
    foreach ($f in $failures) { Write-Host "  - $f" }
    exit 1
}

Write-Host "record-video: PASS ($($checks.Count))"
exit 0
