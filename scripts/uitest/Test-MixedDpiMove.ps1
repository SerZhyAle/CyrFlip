# Moves the visible windows of a running CyrFlip onto every monitor, plus a trip back to the first
# one, and records what each did there: the window's DPI, its size, whether it left the work area,
# and a picture of the screen rectangle. Needs monitors with different scales to prove anything.
#
#   .\scripts\uitest\Test-MixedDpiMove.ps1 -Name notes [-Drag] [-OutDir <folder>]
#
# -Name prefixes the pictures. -Drag moves each window with the mouse by its caption area instead of
# SetWindowPos, which is what a person does; it takes the pointer, so use it on a test machine only.
# Opening the window is the caller's job (CyrFlip.exe note show, symbols show, ..). Each window goes
# back where it was. Exit 0 = measured, 2 = no window found.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Name,
    [switch]$Drag,
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
if (-not $OutDir) { $OutDir = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'dist\uitest\mixed-dpi' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class MixedDpi {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    public delegate bool Visit(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit v, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, int op);
    public static List<IntPtr> Windows(int pid) {
        var found = new List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); RECT r;
            if (p == pid && IsWindowVisible(h) && GetWindowRect(h, out r) && r.Right - r.Left >= 120 && r.Bottom - r.Top >= 60) found.Add(h);
            return true; }, IntPtr.Zero);
        return found;
    }
}
'@
[void][MixedDpi]::SetProcessDpiAwarenessContext([IntPtr](-4))
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$process = Get-FileDoProcesses -Name @('CyrFlip', 'CyrFlip_x86') | Select-Object -First 1
if (-not $process) { Write-Host 'mixed-dpi: CyrFlip is not running'; exit 2 }
$windows = @([MixedDpi]::Windows($process.pid))
if (-not $windows.Count) { Write-Host "mixed-dpi: $Name has no visible window"; exit 2 }
New-FileDoDirectory -Path $OutDir -Permanent
$screens = [System.Windows.Forms.Screen]::AllScreens | Sort-Object { $_.Bounds.X }

function Get-Rect($h) { $r = New-Object MixedDpi+RECT; [void][MixedDpi]::GetWindowRect($h, [ref]$r); $r }

$index = 0
foreach ($h in $windows) {
    $index++
    $title = New-Object System.Text.StringBuilder 200
    [void][MixedDpi]::GetWindowText($h, $title, 200)
    $orig = Get-Rect $h
    "== $Name #$index '$title' opened at $($orig.Left),$($orig.Top) $($orig.Right - $orig.Left)x$($orig.Bottom - $orig.Top) dpi=$([MixedDpi]::GetDpiForWindow($h))"
    $route = @($screens) + @($screens[0])
    $step = 0
    foreach ($s in $route) {
        $step++
        $x = $s.WorkingArea.Left + 60; $y = $s.WorkingArea.Top + 60
        if ($Drag) {
            $from = Get-Rect $h
            $gx = [int](($from.Left + $from.Right) / 2); $gy = $from.Top + 12
            [void][MixedDpi]::SetForegroundWindow($h)
            [void][MixedDpi]::SetCursorPos($gx, $gy); Start-Sleep -Milliseconds 150
            [MixedDpi]::mouse_event(2, 0, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 100
            $tx = $x + ($gx - $from.Left); $ty = $y + 12
            for ($i = 1; $i -le 20; $i++) {
                [void][MixedDpi]::SetCursorPos([int]($gx + ($tx - $gx) * $i / 20), [int]($gy + ($ty - $gy) * $i / 20))
                [MixedDpi]::mouse_event(1, 0, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 25
            }
            [MixedDpi]::mouse_event(4, 0, 0, 0, [IntPtr]::Zero)
        }
        else { [void][MixedDpi]::SetWindowPos($h, [IntPtr]::Zero, $x, $y, 0, 0, 0x0015) }   # NOSIZE | NOZORDER | NOACTIVATE
        Start-Sleep -Milliseconds 1200
        $r = Get-Rect $h
        $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
        $on = [System.Windows.Forms.Screen]::FromHandle($h)
        $work = $on.WorkingArea
        $over = @()
        if ($r.Right -gt $work.Right + 12) { $over += "right+$($r.Right - $work.Right)" }
        if ($r.Bottom -gt $work.Bottom + 12) { $over += "bottom+$($r.Bottom - $work.Bottom)" }
        if ($r.Left -lt $work.Left - 12) { $over += "left+$($work.Left - $r.Left)" }
        if ($r.Top -lt $work.Top - 12) { $over += "top+$($r.Top - $work.Top)" }
        $dpi = [MixedDpi]::GetDpiForWindow($h)
        $file = '{0}-{1}-{2}-{3}dpi.png' -f $Name, $index, $step, $dpi
        if ($w -gt 0 -and $ht -gt 0) {
            $bmp = New-Object System.Drawing.Bitmap $w, $ht
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            # BitBlt with CAPTUREBLT: CopyFromScreen leaves layered windows (the traffic light) out.
            $hdc = $g.GetHdc(); $screen = [MixedDpi]::GetDC([IntPtr]::Zero)
            [void][MixedDpi]::BitBlt($hdc, 0, 0, $w, $ht, $screen, $r.Left, $r.Top, 0x40CC0020)
            [void][MixedDpi]::ReleaseDC([IntPtr]::Zero, $screen); $g.ReleaseHdc($hdc)
            $bmp.Save((Join-Path $OutDir $file)); $g.Dispose(); $bmp.Dispose()
        }
        '  {0} {1}x{2} work={3}x{4} dpi={5} size={6}x{7} logical={8}x{9} on={10} out=[{11}] -> {12}' -f $step, $s.Bounds.Width, $s.Bounds.Height,
            $work.Width, $work.Height, $dpi, $w, $ht, [int]($w * 96 / $dpi), [int]($ht * 96 / $dpi), ($on.DeviceName -replace '\\\\\.\\', ''), ($over -join ' '), $file
    }
    [void][MixedDpi]::SetWindowPos($h, [IntPtr]::Zero, $orig.Left, $orig.Top, $orig.Right - $orig.Left, $orig.Bottom - $orig.Top, 0x0014)
}
exit 0
