# Runs Save-SettingsShots.ps1 over a matrix of languages, themes and size profiles (modern edition).
# Stage machine only: it restarts CyrFlip, rewrites its settings and may switch Windows High Contrast.
#
#   .\scripts\uitest\Save-SettingsMatrix.ps1 -ExePath bin\SingleFile\CyrFlip.exe -Tab 0 -Scroll -ContactSheet `
#       -Language en,de,ar -Theme dark,highcontrast -InterfaceScale 100,200 -TextScale 150 -InputProfile touch
#
# An axis left out keeps the current setting. Every combination of the given values is one folder under
# -OutDir. The settings key and the High Contrast flag are put back in a finally block and re-read.
[CmdletBinding()]
param(
    [string[]]$Language = @(),        # ISO codes (ru,en,uk,de,it,es,fr,pt,ar,hi,bn,ur,zh) or 'all'
    [string[]]$Theme = @(),           # system, light, dark, highcontrast
    [string[]]$InterfaceScale = @(),  # 75, 100, 125, 150, 200
    [string[]]$TextScale = @(),       # 100, 125, 150, 200
    [string[]]$InputProfile = @(),    # pointer, touch
    [int]$Tab = -1,
    [switch]$Scroll,
    [switch]$CollapseAll,
    [switch]$ContactSheet,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath = '',
    [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path (Split-Path $PSScriptRoot -Parent) 'checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'settings-matrix'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
Import-Module (Join-Path $PSScriptRoot 'CyrFlip.UiTest.psm1') -Force
Add-Type -AssemblyName System.Drawing
if (-not $OutDir) { $OutDir = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'dist\uitest\matrix' }
$OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)

# Parallel to Localization.Codes / Localization.Names: UiLanguage stores the endonym.
$codes = 'ru', 'en', 'uk', 'de', 'it', 'es', 'fr', 'pt', 'ar', 'hi', 'bn', 'ur', 'zh'
$names = 'Русский', 'English', 'Українська', 'Deutsch', 'Italiano', 'Español', 'Français',
    'Português', 'العربية', 'हिन्दी', 'বাংলা', 'اردو', '中文'

# Values arrive as one "a,b" string under -File; an omitted axis is a single $null ("leave as is").
function Expand-Axis([string]$Name, [string[]]$Values, [string[]]$Allowed) {
    $list = @($Values | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ })
    if ($Name -eq 'Language' -and $list -contains 'all') { $list = $Allowed }
    foreach ($v in $list) { if ($Allowed -notcontains $v) { throw "-$Name '$v' is not one of: $($Allowed -join ', ')" } }
    if ($list.Count -eq 0) { return , @($null) }
    return , $list
}
$languages = Expand-Axis 'Language' $Language $codes
$themes = Expand-Axis 'Theme' $Theme @('system', 'light', 'dark', 'highcontrast')
$interfaces = Expand-Axis 'InterfaceScale' $InterfaceScale @('75', '100', '125', '150', '200')
$texts = Expand-Axis 'TextScale' $TextScale @('100', '125', '150', '200')
$inputs = Expand-Axis 'InputProfile' $InputProfile @('pointer', 'touch')

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class MatrixHighContrast
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Data { public uint Size; public uint Flags; public IntPtr Scheme; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, ref Data data, uint flags);

    private static Data Get()
    {
        var data = new Data { Size = (uint)Marshal.SizeOf(typeof(Data)) };
        if (!SystemParametersInfo(0x0042, data.Size, ref data, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return data;
    }

    public static uint Flags() { return Get().Flags; }

    public static string Scheme()
    {
        IntPtr p = Get().Scheme;
        return p == IntPtr.Zero ? null : Marshal.PtrToStringUni(p);
    }

    public static void Write(uint flags, string scheme)
    {
        IntPtr p = String.IsNullOrEmpty(scheme) ? IntPtr.Zero : Marshal.StringToHGlobalUni(scheme);
        try
        {
            var data = new Data { Size = (uint)Marshal.SizeOf(typeof(Data)), Flags = flags, Scheme = p };
            if (!SystemParametersInfo(0x0043, data.Size, ref data, 0x0002)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); }
    }
}
'@

$regPath = 'Software\CyrFlip'
$regKey = "HKCU:\$regPath"

# Every value of the settings key as name -> (Kind, Value); $null when the key does not exist.
function Get-SettingsSnapshot { Get-FileDoRegistryValues -Key $regKey }
function Restore-SettingsSnapshot($Snapshot) {
    if ($null -eq $Snapshot) { Remove-Item -LiteralPath $regKey -Recurse -Force -ErrorAction SilentlyContinue; return }
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($regPath)
    try {
        foreach ($name in $key.GetValueNames()) { if (-not $Snapshot.ContainsKey($name)) { $key.DeleteValue($name) } }
        foreach ($name in $Snapshot.Keys) { $key.SetValue($name, $Snapshot[$name].Value, $Snapshot[$name].Kind) }
    }
    finally { $key.Dispose() }
}
function Format-Snapshot($Snapshot) {
    if ($null -eq $Snapshot) { return '<no key>' }
    ($Snapshot.Keys | Sort-Object | ForEach-Object { "$_|$($Snapshot[$_].Kind)|$(@($Snapshot[$_].Value) -join ',')" }) -join "`n"
}
function Set-Setting([string]$Name, $Value, [string]$Kind) {
    New-ItemProperty -LiteralPath $regKey -Name $Name -Value $Value -PropertyType $Kind -Force | Out-Null
}

# One image per screenshot name, the combinations side by side with their folder name as the caption.
function Save-ContactSheets([string[]]$Folders) {
    $sheetDir = Join-Path $OutDir 'sheets'
    New-FileDoDirectory -Path $sheetDir -Permanent
    $shots = @($Folders | ForEach-Object { Get-FileDoList -Path $_ -Name 'settings-tab*.png' -Type file })
    foreach ($group in ($shots | Group-Object name)) {
        $images = @($group.Group | ForEach-Object { [System.Drawing.Image]::FromFile($_.fullPath) })
        $cellW = 640; $label = 28
        $cellH = [int](($images | ForEach-Object { $_.Height * $cellW / $_.Width } | Measure-Object -Maximum).Maximum) + $label
        $columns = [Math]::Min(4, $images.Count)
        $rows = [int][Math]::Ceiling($images.Count / $columns)
        $sheet = New-Object System.Drawing.Bitmap ($columns * $cellW), ($rows * $cellH)
        $g = [System.Drawing.Graphics]::FromImage($sheet)
        $g.Clear([System.Drawing.Color]::Gray)
        $g.InterpolationMode = 'HighQualityBicubic'
        $font = New-Object System.Drawing.Font 'Segoe UI', 11
        for ($i = 0; $i -lt $images.Count; $i++) {
            $x = ($i % $columns) * $cellW
            $y = [int][Math]::Floor($i / $columns) * $cellH
            $g.DrawString([IO.Path]::GetFileName([IO.Path]::GetDirectoryName($group.Group[$i].fullPath)), $font, [System.Drawing.Brushes]::White, $x + 6, $y + 4)
            $g.DrawImage($images[$i], $x, $y + $label, $cellW - 4, [int]($images[$i].Height * $cellW / $images[$i].Width))
        }
        $path = Join-Path $sheetDir $group.Name
        $sheet.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $font.Dispose(); $g.Dispose(); $sheet.Dispose()
        foreach ($image in $images) { $image.Dispose() }
        Write-Host "  contact sheet -> $path"
    }
}

$folders = @()
$snapshot = $null
$snapshotTaken = $false
$contrastFlags = $null
$contrastScheme = $null
try {
    $exe = Get-CyrFlipExe -Configuration $Configuration -ExePath $ExePath -Edition modern
    # A running instance saves its settings on exit: stop it before reading what to put back.
    Stop-CyrFlipApp
    $snapshot = Get-SettingsSnapshot
    $snapshotTaken = $true
    $contrastFlags = [MatrixHighContrast]::Flags()
    $contrastScheme = [MatrixHighContrast]::Scheme()
    if (-not (Test-FileDoRegistryKey $regKey)) { New-Item -Path $regKey -Force | Out-Null }
    $selfProc = Get-FileDoProcesses -Id $PID | Select-Object -First 1
    $psHost = if ($selfProc -and $selfProc.path) { $selfProc.path } else { (Get-Process -Id $PID).Path }

    foreach ($lang in $languages) {
        foreach ($themeName in $themes) {
            foreach ($interface in $interfaces) {
                foreach ($text in $texts) {
                    foreach ($inputName in $inputs) {
                        $parts = @()
                        if ($lang) { Set-Setting UiLanguage $names[[array]::IndexOf($codes, $lang)] String; $parts += $lang }
                        if ($themeName) {
                            $high = $themeName -eq 'highcontrast'
                            $flags = if ($high) { $contrastFlags -bor 1 } else { $contrastFlags -band 0xfffffffe }
                            if ([MatrixHighContrast]::Flags() -ne $flags) {
                                [MatrixHighContrast]::Write($flags, $contrastScheme)
                                Start-Sleep -Seconds 3
                            }
                            Set-Setting Theme $(if ($high) { 'system' } else { $themeName }) String
                            $parts += $themeName
                        }
                        if ($interface) { Set-Setting UiInterfaceScale ([int]$interface) DWord; $parts += "ui$interface" }
                        if ($text) { Set-Setting UiTextScale ([int]$text) DWord; $parts += "text$text" }
                        if ($inputName) { Set-Setting UiInputProfile $inputName String; $parts += $inputName }
                        $combo = if ($parts) { $parts -join '_' } else { 'current' }
                        $folder = Join-Path $OutDir $combo
                        $folders += $folder
                        Write-Host "== $combo"
                        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
                            (Join-Path $PSScriptRoot 'Save-SettingsShots.ps1'),
                            '-ExePath', $exe, '-Tab', $Tab, '-OutDir', $folder)
                        if ($Scroll) { $arguments += '-Scroll' }
                        if ($CollapseAll) { $arguments += '-CollapseAll' }
                        & $psHost @arguments
                        if ($LASTEXITCODE -ne 0) {
                            Add-CheckFinding -Severity fail -Name $combo -Reason "Save-SettingsShots.ps1 exit $LASTEXITCODE"
                        }
                    }
                }
            }
        }
    }
    if ($ContactSheet) { Save-ContactSheets $folders }
}
catch {
    Add-CheckFinding -Severity fail -Name 'settings-matrix' -Reason $_.Exception.Message
}
finally {
    if ($snapshotTaken) {
        Stop-CyrFlipApp
        Restore-SettingsSnapshot $snapshot
        if ((Format-Snapshot (Get-SettingsSnapshot)) -ceq (Format-Snapshot $snapshot)) { Write-Host 'settings key: restored, reads back as before' }
        else { Add-CheckFinding -Severity fail -Name 'restore-settings' -Reason 'The settings key does not read back as before.' }
    }
    if ($null -ne $contrastFlags) {
        if ([MatrixHighContrast]::Flags() -ne $contrastFlags) { [MatrixHighContrast]::Write($contrastFlags, $contrastScheme) }
        $after = [MatrixHighContrast]::Flags()
        if ($after -eq $contrastFlags) { Write-Host "high contrast: restored (flags $after)" }
        else { Add-CheckFinding -Severity fail -Name 'restore-contrast' -Reason "Flags $after, expected $contrastFlags." }
    }
}
Complete-Check
