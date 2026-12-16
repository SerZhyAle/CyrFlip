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

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Test-WindowArrange.ps1
#>
[CmdletBinding()]
param([string]$Assembly)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts\FileDoCli.ps1')
if (-not $Assembly) { $Assembly = Join-Path $repo 'temp\compile\x64\CyrFlip.dll' }
if (-not (Test-Path -LiteralPath $Assembly)) { throw "Not built: $Assembly  (run the compile check, or pass -Assembly)" }
$sw = [Diagnostics.Stopwatch]::StartNew()

if (-not ('ArrangeTestDpi' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ArrangeTestDpi {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}
'@
}
# -4 is DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2; false only when the process already has an awareness.
[void][ArrangeTestDpi]::SetProcessDpiAwarenessContext([IntPtr](-4))
Add-Type -AssemblyName System.Windows.Forms

$failures = @()
function Check([string]$name, [bool]$ok, [string]$detail) {
    $mark = if ($ok) { 'PASS' } else { 'FAIL' }
    $colour = if ($ok) { 'Green' } else { 'Red' }
    Write-Host ("  [{0}] {1}{2}" -f $mark, $name, $(if ($detail) { " - $detail" } else { '' })) -ForegroundColor $colour
    if (-not $ok) { $script:failures += $name }
}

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
Set-Content -LiteralPath $formPath -Value $formScript -Encoding utf8
$host7 = (Get-Process -Id $PID).Path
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
    foreach ($p in $started) { if (-not $p.HasExited) { $p.Kill() } }
    Remove-FileDoItem -Path $formPath -Permanent -IgnoreErrors
}

Write-Host ("window-arrange: {0} ({1:0.0} s)" -f $(if ($failures.Count -eq 0) { 'PASS' } else { 'FAIL: ' + ($failures -join '; ') }), $sw.Elapsed.TotalSeconds)
exit $(if ($failures.Count -eq 0) { 0 } else { 1 })
