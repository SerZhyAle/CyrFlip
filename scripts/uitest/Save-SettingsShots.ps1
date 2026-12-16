# Opens the settings window and saves a PNG of every tab - the fastest way to eyeball a layout
# or localization change (clipped captions, an overflowing table column, an untranslated label)
# without driving the UI by hand.
#
#   .\scripts\uitest\Save-SettingsShots.ps1                       # every tab -> .\dist\uitest
#   .\scripts\uitest\Save-SettingsShots.ps1 -Tab 4 -OutDir C:\tmp # one tab
#
# Tabs are cycled with Ctrl+Tab and the position is read back from HKCU\Software\CyrFlip
# \SettingsTab, which the app writes on every SelectedIndexChanged. That makes the walk
# deterministic (the window reopens on whatever tab was last left open) and self-measuring: the
# walk ends when the index wraps to 0, so nothing here has to know how many tabs this build has.
# The UIA tree is no help - the owner-drawn TabControl exposes no TabItem elements.
[CmdletBinding()]
param(
    [switch]$StartApp,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath = '',
    [int]$Tab = -1,
    [int]$MaxTabs = 32,
    [string]$OutDir = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'dist\uitest')
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path (Split-Path $PSScriptRoot -Parent) 'checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'settings-shots'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
Import-Module (Join-Path $PSScriptRoot 'CyrFlip.UiTest.psm1') -Force
Add-Type -AssemblyName System.Windows.Forms

$regKey = 'HKCU:\Software\CyrFlip'
function Get-ActiveTab {
    [int](Get-ItemProperty $regKey -Name SettingsTab -ErrorAction SilentlyContinue).SettingsTab
}
function Set-PageTarget([int]$Index) {
    New-ItemProperty $regKey -Name SettingsTab -Value $Index -PropertyType DWord -Force | Out-Null
    $pageKey = Get-CyrFlipPageKey -Index $Index
    if ($pageKey) { New-ItemProperty $regKey -Name SettingsPageId -Value $pageKey -PropertyType String -Force | Out-Null }
}
function Step-Tab([switch]$Back) {
    [System.Windows.Forms.SendKeys]::SendWait($(if ($Back) { '^+{TAB}' } else { '^{TAB}' }))
    Start-Sleep -Milliseconds 350
}

$startedHere = $false
$profileState = $null
$origTab = (Get-ItemProperty $regKey -Name SettingsTab -ErrorAction SilentlyContinue).SettingsTab
$origPageId = (Get-ItemProperty $regKey -Name SettingsPageId -ErrorAction SilentlyContinue).SettingsPageId
$exe = $null
$launchMode = $StartApp -or (-not [string]::IsNullOrWhiteSpace($ExePath))

try {
if ($launchMode) {
    $exe = Get-CyrFlipExe -Configuration $Configuration -ExePath $ExePath -Edition modern
    $profileState = Enter-CyrFlipSettingsProfile
    if ($Tab -ge 0) { Set-PageTarget $Tab } else { Set-PageTarget 0 }
    if (-not (Test-CyrFlipRunning) -or $ExePath) {
        Stop-CyrFlipApp
        Start-Process -FilePath $exe -ArgumentList '/launcher-settings' | Out-Null
        $startedHere = $true
    }
    elseif (-not (Wait-AppWindow -TimeoutSeconds 0)) {
        Start-Process -FilePath $exe -ArgumentList '/launcher-settings' | Out-Null
    }
}

$settings = Wait-AppWindow -TimeoutSeconds $(if ($launchMode) { 20 } else { 0 })
if (-not $settings -and -not $launchMode) {
    Invoke-TrayClick -Count 2                    # the tray double click is how a user opens it
    $settings = Wait-AppWindow -TimeoutSeconds 10
}
if (-not $settings) {
    Add-CheckFinding -Severity notverified -Name 'settings-window' -Reason 'Settings window did not open.'
    Complete-Check
}
"settings window   : '$($settings.Title)' $($settings.Width)x$($settings.Height)"

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# Ctrl+Tab needs the window focused; the screenshot itself does not.
[void][CyrFlipUi]::SetForegroundWindow($settings.Handle)
Start-Sleep -Milliseconds 500

$shot = $null
if ($launchMode -and $Tab -ge 0) {
    $path = Join-Path $OutDir ("settings-tab{0:d2}.png" -f $Tab)
    $shot = Save-WindowShot -Handle $settings.Handle -Path $path
    "  tab $Tab -> $($shot.Path)  ($($shot.Width)x$($shot.Height))"
}
else {
    # Rewind to the first tab so the numbering means something.
    for ($guard = 0; (Get-ActiveTab) -ne 0 -and $guard -lt $MaxTabs; $guard++) { Step-Tab -Back }
    if ((Get-ActiveTab) -ne 0) {
        Add-CheckFinding -Severity notverified -Name 'first-tab' -Reason 'Could not reach the first tab (is the settings window focused?)'
        Complete-Check
    }

    $walkByKey = $false
    for ($i = 0; $i -lt $MaxTabs; $i++) {
        $current = Get-ActiveTab
        if ($i -gt 0 -and $current -eq 0) { break }          # wrapped round: every tab is done
        if ($Tab -lt 0 -or $Tab -eq $current) {
            $path = Join-Path $OutDir ("settings-tab{0:d2}.png" -f $current)
            $shot = Save-WindowShot -Handle $settings.Handle -Path $path
            "  tab $current -> $($shot.Path)  ($($shot.Width)x$($shot.Height))"
            if ($Tab -ge 0) { break }
        }
        $before = $current
        Step-Tab
        if ((Get-ActiveTab) -eq $before) {
            # Modern WPF KitWindow persists SettingsTab on close rather than on Ctrl+Tab; walk by SettingsPageId.
            if ($exe) { $walkByKey = $true }
            break
        }
    }

    if ($walkByKey) {
        $indices = if ($Tab -ge 0) { @($Tab) } else { 1..14 }
        foreach ($idx in $indices) {
            if ($idx -ge $MaxTabs) { break }
            Stop-CyrFlipApp
            Set-PageTarget $idx
            Start-Process -FilePath $exe -ArgumentList '/launcher-settings' | Out-Null
            $startedHere = $true
            $settings = Wait-AppWindow -TimeoutSeconds 20
            if (-not $settings) { throw "Settings window did not open for tab $idx." }
            Start-Sleep -Milliseconds 500
            $path = Join-Path $OutDir ("settings-tab{0:d2}.png" -f $idx)
            $shot = Save-WindowShot -Handle $settings.Handle -Path $path
            "  tab $idx -> $($shot.Path)  ($($shot.Width)x$($shot.Height))"
        }
    }
}

if (-not $shot) {
    Add-CheckFinding -Severity fail -Name 'tab-not-reached' -Reason "Tab $Tab was never reached."
}
else {
    "done: $OutDir"
}
}
catch {
    Add-CheckFinding -Severity notverified -Name 'settings-shots' -Reason $_.Exception.Message
}
finally {
    if ($startedHere) { Stop-CyrFlipApp }
    if (Test-Path -LiteralPath $regKey) {
        if ($null -eq $origTab) { Remove-ItemProperty $regKey -Name SettingsTab -ErrorAction SilentlyContinue }
        else { New-ItemProperty $regKey -Name SettingsTab -Value $origTab -PropertyType DWord -Force | Out-Null }
        if ($null -eq $origPageId) { Remove-ItemProperty $regKey -Name SettingsPageId -ErrorAction SilentlyContinue }
        else { New-ItemProperty $regKey -Name SettingsPageId -Value $origPageId -PropertyType String -Force | Out-Null }
    }
    Exit-CyrFlipSettingsProfile $profileState
}
Complete-Check
