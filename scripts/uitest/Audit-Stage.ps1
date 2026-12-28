# Stage machine only (windows-stage.ps1 run). Captures and layout-audits CyrFlip windows at the stage's current scale.
# -Set: comma list of pages, tools, tray, hover, tour, overlay, popups, dialogs.
param(
    [string]$Out = 'out',
    [string]$Tag = 'run',
    [string]$Set = 'pages,tools,tray,tour',
    [string]$Languages = 'English',
    [string]$Modes = ''   # e.g. '1920x1080;800x600;portrait'; empty = leave the display as it is
)
$ErrorActionPreference = 'Continue'
$root = (Get-Location).Path
$exe = Join-Path $root 'bin\SingleFile\CyrFlip.exe'
$Out = Join-Path $root (Join-Path $Out $Tag)
New-Item -ItemType Directory -Force $Out | Out-Null
$summary = Join-Path $Out 'summary.tsv'
. (Join-Path $root 'scripts\FileDoCli.ps1')
Import-Module (Join-Path $root 'scripts\uitest\CyrFlip.UiTest.psm1') -Force
Enable-UiTestDpi

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Disp {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
            dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string d, int m, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettings(ref DEVMODE dm, int f);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    static DEVMODE Current() {
        var d = new DEVMODE(); d.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
        EnumDisplaySettings(null, -1, ref d); return d;
    }
    public static int Set(int w, int h, int orientation) {
        var d = Current();
        d.dmPelsWidth = w; d.dmPelsHeight = h; d.dmDisplayOrientation = orientation;
        d.dmFields = 0x80000 | 0x100000 | 0x80;
        return ChangeDisplaySettings(ref d, 0);
    }
    public static void Escape() { keybd_event(0x1B, 0, 0, IntPtr.Zero); keybd_event(0x1B, 0, 2, IntPtr.Zero); }
}
'@

$key = 'HKCU:\Software\CyrFlip'
$backup = Join-Path $root 'backup.reg'
Stop-CyrFlipApp
$hadKey = Test-FileDoRegistryKey $key
if ($hadKey) { reg export HKCU\Software\CyrFlip $backup /y | Out-Null; Remove-Item $key -Recurse -Force }
New-Item $key -Force | Out-Null   # a clean profile: nothing of the stage's own state is on screen
(New-Object -ComObject Shell.Application).MinimizeAll()

function Set-Value($n, $v, $t = 'DWord') { New-ItemProperty $key -Name $n -Value $v -PropertyType $t -Force | Out-Null }
function Write-Row([string]$line) {
    # A BOM on a new file only under Windows PowerShell 5.1, as Add-Content -Encoding utf8 does.
    Write-FileDoText -Path $summary -Content ("$script:lang`t$script:mode`t$line" + [Environment]::NewLine) -Mode Append -Bom:($PSVersionTable.PSVersion.Major -lt 6)
}
function Invoke-Cli([string[]]$a) {
    $r = Join-Path $env:TEMP "cf-$([guid]::NewGuid().ToString('n')).json"
    $p = Start-Process $exe -ArgumentList ($a + @('--result', "`"$r`"")) -PassThru
    if (-not $p.WaitForExit(40000)) { return @{ exit = -1 } }
    $data = if ((Test-FileDoPaths -Path $r)[$r] -eq 'file') { (Read-FileDoFiles -Path $r -As Raw)[$r] | ConvertFrom-Json }
    Remove-FileDoItem -Path $r -Permanent -IgnoreErrors
    @{ exit = $p.ExitCode; data = $data }
}
function Get-Windows {
    $ids = @(Get-FileDoProcesses -Name @('CyrFlip') | ForEach-Object pid)
    $list = Invoke-Cli @('window', 'list', '--all')
    @($list.data.windows | Where-Object { $ids -contains $_.pid })
}
function Save-Audit($name, [switch]$NoAudit) {
    $dir = Join-Path $Out "$script:lang\$script:mode"
    New-FileDoDirectory -Path $dir -Permanent
    $null = Invoke-Cli @('screenshot', 'full', '--out', "`"$dir\$name.png`"", '--overwrite')
    if ($NoAudit) { Write-Row "$name`tSHOT"; return }
    $wins = Get-Windows
    if (-not $wins) { Write-Row "$name`tNO-WINDOW"; return }
    foreach ($w in $wins) {
        $h = if ($w.handle) { $w.handle } else { $w.hwnd }
        Write-Row "$name`tWINDOW $($w | ConvertTo-Json -Compress -Depth 4)"
        if (-not $h) { continue }
        $a = Invoke-Cli @('window', 'audit-layout', '--window-handle', "$h")
        Write-Row "$name`tAUDIT exit=$($a.exit) $($a.data | ConvertTo-Json -Compress -Depth 6)"
    }
}
function Start-App([string[]]$a) {
    Stop-CyrFlipApp
    if ($a) { Start-Process $exe -ArgumentList $a | Out-Null } else { Start-Process $exe | Out-Null }
    Start-Sleep -Seconds 4
}
function Open-Page([int]$i) {
    Stop-CyrFlipApp
    Set-Value SettingsTab $i
    Set-Value SettingsPageId (Get-CyrFlipPageKey -Index $i) String
    Start-App '/launcher-settings'
}
function Send-Chord([string]$chord, [long]$hwnd) {
    $r = Invoke-Cli @('input', 'keys', '--window-handle', "$hwnd", '--keys', $chord)
    Write-Row "chord $chord`texit=$($r.exit)"
}

$parts = $Set -split ','
# Codes keep the command line ASCII; the registry wants the endonym.
$endonym = @{ ru = 'Русский'; uk = 'Українська'; de = 'Deutsch'; it = 'Italiano'; es = 'Español'; fr = 'Français'; pt = 'Português'; ar = 'العربية'; hi = 'हिन्दी'; bn = 'বাংলা'; ur = 'اردو'; zh = '中文' }
try {
    Set-Value WelcomeShown 1
    Set-Value BackupOfferOpen 0
    Set-Value BackupRestoreDeclined 'uitest-suppressed' String
    foreach ($n in 'EnableClipboardHistory', 'EnableScenarioLauncher', 'EnableQuickNotes', 'EnableSymbols', 'EnableTrafficLight', 'ScheduledWorkerEnabled', 'EnableContextMenu', 'EnableTranslate', 'EnableExternalCommands') { Set-Value $n 1 }
    Set-Value TranslateSeeded 1
    Set-Value TranslateAutoStartServer 0
    Set-Value TranslateEndpoint 'http://127.0.0.1:1' String
    Set-Value TranslateProfiles '[{"Id":"audit","TargetLang":"ru","Hotkey":"Ctrl+Shift+Alt+R","Enabled":true,"ActionKind":"translate"}]' String
    $modeList = if ($Modes) { $Modes -split ';' } else { @('current') }
    foreach ($script:mode in $modeList) {
        $script:lang = '-'
        if ($script:mode -ne 'current') {
            $rc = if ($script:mode -eq 'portrait') { [Disp]::Set(1080, 1920, 1) }
                  else { $w, $h = $script:mode -split 'x'; [Disp]::Set([int]$w, [int]$h, 0) }
            Start-Sleep -Seconds 4
            Write-Row "mode`tChangeDisplaySettings=$rc"
            if ($rc -ne 0) { continue }
        }
        foreach ($script:lang in $Languages -split ',') {
            Set-Value UiLanguage $(if ($endonym[$script:lang]) { $endonym[$script:lang] } else { $script:lang }) String
            if ($parts -contains 'pages') {
                for ($i = 0; $i -le 14; $i++) { Open-Page $i; Save-Audit ('page{0:d2}' -f $i) }
            }
            if ($parts -contains 'tools') {
                foreach ($cmd in 'note show', 'clipboard-history show', 'symbols show', 'trafficlight show', 'schedule open') {
                    Start-App
                    $r = Invoke-Cli ($cmd -split ' ')
                    Write-Row "$cmd`tCMD exit=$($r.exit)"
                    Start-Sleep -Seconds 2
                    Save-Audit ($cmd -replace ' ', '-')
                }
            }
            if ($parts -contains 'tray') {
                Start-App
                [Disp]::Escape()   # a Start menu left open would cover the menu
                # What the CLI verb answers, kept as evidence; the menu itself is opened by a real right click.
                $app = Get-FileDoProcesses -Name @('CyrFlip') | Select-Object -First 1
                $said = (& $exe tray open --window-pid $app.pid --json | Out-String).Trim()
                Write-Row "tray open`texit=$LASTEXITCODE $said"
                [Disp]::Escape()
                Start-App
                [Disp]::Escape()
                $icon = Get-TrayIcon
                if ($icon) { Invoke-MouseClick -X $icon.X -Y $icon.Y -Button Right } else { Write-Row "tray`tNO-ICON" }
                Start-Sleep -Seconds 2
                Save-Audit 'tray-menu'
                [Disp]::Escape()
            }
            if ($parts -contains 'hover') {
                Start-App
                [Disp]::Escape()
                $icon = Get-TrayIcon
                if ($icon) {
                    [void][Disp]::SetCursorPos($icon.X - 40, $icon.Y); Start-Sleep -Milliseconds 300
                    [void][Disp]::SetCursorPos($icon.X, $icon.Y); Start-Sleep -Milliseconds 100
                    [void][Disp]::SetCursorPos($icon.X + 1, $icon.Y); Start-Sleep -Seconds 2
                    Write-Row "hover`ticon=$($icon.X),$($icon.Y) overflow=$($icon.Overflow)"
                    Save-Audit 'tray-hover'
                } else { Write-Row "hover`tNO-ICON" }
                [Disp]::Escape()
            }
            if ($parts -contains 'overlay' -or $parts -contains 'popups') {
                Start-App
                $target = Start-TargetWindow
                $hwnd = [long]$target.Handle
                $title = @('--window-pid', "$($target.Process.Id)")
                $r = Invoke-Cli (@('input', 'text') + $title + @('--text', '"hello world"'))
                Write-Row "type`texit=$($r.exit)"
                Start-Sleep -Seconds 1
                if ($parts -contains 'overlay') {
                    Save-Audit 'layout-indicator' -NoAudit
                    # Screen-capture overlay: the command waits for the person, so it is not awaited.
                    $p = Start-Process $exe -ArgumentList 'screenshot', 'region', '--out', "`"$env:TEMP\cf-region.png`"" -PassThru
                    Start-Sleep -Seconds 3
                    Save-Audit 'capture-overlay' -NoAudit
                    [Disp]::Escape()
                    $null = $p.WaitForExit(10000)
                }
                if ($parts -contains 'popups') {
                    foreach ($pair in @(@('context-menu', 'Ctrl+Shift+Alt+M'), @('translation-popup', 'Ctrl+Shift+Alt+R'))) {
                        $null = Invoke-Cli (@('input', 'keys') + $title + @('--keys', 'Ctrl+Shift+Home'))   # a multiline TextBox has no Ctrl+A
                        $r = Invoke-Cli (@('input', 'keys') + $title + @('--keys', $pair[1]))
                        Write-Row "$($pair[0]) chord`texit=$($r.exit)"
                        if ($pair[0] -eq 'translation-popup') { foreach ($t in 1, 2, 5) { Start-Sleep -Seconds $t; Save-Audit "translation-popup-$t" -NoAudit } }
                        Start-Sleep -Seconds 4
                        Save-Audit $pair[0]
                        [Disp]::Escape()
                        Start-Sleep -Seconds 1
                    }
                }
                Stop-FileDoChild $target.Process
            }
            if ($parts -contains 'dialogs') {
                # CyrFlip refuses 'control press' on its own windows, so the button is invoked through UI Automation.
                Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
                foreach ($d in @(@(3, 'conversions.add', 'conversion'), @(10, 'add', 'scenario'), @(13, 'edit', 'hotkey'))) {
                    Open-Page $d[0]
                    $w = Get-Windows | Where-Object { $_.kind -eq 'main' -and -not $_.minimized } | Select-Object -First 1
                    if (-not $w) { Write-Row "$($d[2])`tNO-SETTINGS"; continue }
                    try {
                        $el = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr][Convert]::ToInt64($w.handle, 16))
                        $cond = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $d[1])
                        $button = $el.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
                        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                        Start-Sleep -Seconds 3
                        Save-Audit "dialog-$($d[2])"
                    }
                    catch { Write-Row "$($d[2])`tERROR $($_.Exception.Message)" }
                    [Disp]::Escape()
                }
            }
            if ($parts -contains 'tour') {
                # The tour shows itself only on a profile that does not exist yet; it then speaks Windows' language.
                Stop-CyrFlipApp
                Remove-Item $key -Recurse -Force
                Start-App
                [Disp]::Escape()
                Start-Sleep -Seconds 1
                Save-Audit 'welcome-tour'
                Stop-CyrFlipApp
            }
        }
    }
}
finally {
    Stop-CyrFlipApp
    if ($Modes) { $null = [Disp]::Set(1920, 1080, 0) }
    Remove-Item $key -Recurse -Force
    if ($hadKey) { reg import $backup 2>&1 | Out-Null }
}
