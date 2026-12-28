# Opens the settings window and saves a PNG of every tab - the fastest way to eyeball a layout
# or localization change (clipped captions, an overflowing table column, an untranslated label)
# without driving the UI by hand.
#
#   .\scripts\uitest\Save-SettingsShots.ps1                       # every tab -> .\dist\uitest
#   .\scripts\uitest\Save-SettingsShots.ps1 -Tab 4 -OutDir C:\tmp # one tab
#
# Modern edition opens each requested SettingsPageId (0..14) and verifies the live Settings window
# and observed page identity via Wait-CyrFlipSettingsWindow (rejecting blocking dialogs such as
# the 400x196 backup-restore prompt). Legacy edition preserves Ctrl+Tab walking via SettingsTab.
[CmdletBinding()]
param(
    [switch]$StartApp,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath = '',
    [int]$Tab = -1,
    [int]$MaxTabs = 32,
    [switch]$CollapseAll,   # press the header's "collapse all groups" button before each shot (modern edition)
    [switch]$Scroll,   # also capture every further screenful below the first viewport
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
    [int](Get-FileDoRegistryValue $regKey SettingsTab)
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
function Save-VerifiedPageShot {
    param(
        [Parameter(Mandatory)]$Settings,
        [Parameter(Mandatory)][int]$Index,
        [Parameter(Mandatory)][string]$OutDir
    )
    if ($CollapseAll) { Invoke-CollapseAllGroups -Settings $Settings }
    $path = Join-Path $OutDir ("settings-tab{0:d2}.png" -f $Index)
    $shot = Save-WindowShot -Handle $Settings.Handle -Path $path
    $expectedKey = Get-CyrFlipPageKey -Index $Index
    $pageLabel = if ($Settings.ObservedPageKey) { $Settings.ObservedPageKey } elseif ($expectedKey) { $expectedKey } else { "tab-$Index" }
    Write-Host "  tab $Index ($pageLabel, $($Settings.PageObservation): '$($Settings.Title)') -> $($shot.Path)  ($($shot.Width)x$($shot.Height))"
    return [pscustomobject]@{
        Index           = $Index
        ExpectedPageKey = $expectedKey
        ObservedPageKey = $Settings.ObservedPageKey
        Edition         = $Settings.Edition
        PageObservation = $Settings.PageObservation
        Title           = $Settings.Title
        Path            = $shot.Path
        Width           = $shot.Width
        Height          = $shot.Height
    }
}

# Presses the header button that folds every group of the shown page; a missing button is a failure.
function Invoke-CollapseAllGroups {
    param($Settings)
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($Settings.Handle)
    $isButton = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $buttons = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $isButton))
    $target = $buttons | Where-Object { $_.Current.Name -match '^(Collapse all|Alle (ein|zu)klappen|Alles (ein|zu)klappen)' } | Select-Object -First 1
    if (-not $target) {
        Add-CheckFinding -Severity fail -Name 'collapse-all' -Reason "No collapse button among: $(($buttons | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -First 12) -join ' | ')"
        return
    }
    $target.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 700
}

# One extra PNG per screenful below the first, driven through the content viewer's ScrollPattern.
function Save-ScrolledShots {
    param($Settings, [int]$Index, [string]$OutDir)
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($Settings.Handle)
    $scrollable = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty, $true)
    # The page rail may scroll too at large scales; the content viewer is the wide one.
    $view = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $scrollable) |
        Where-Object {
            $_.Current.BoundingRectangle.Width -gt ($Settings.Width * 0.4) -and
            $_.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable
        } |
        Sort-Object { $_.Current.BoundingRectangle.Width * $_.Current.BoundingRectangle.Height } -Descending |
        Select-Object -First 1
    if (-not $view) { Write-Host "  tab $Index fits in one viewport"; return }
    $pattern = $view.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    $previous = $pattern.Current.VerticalScrollPercent
    for ($n = 1; $n -le 20; $n++) {
        $pattern.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount, [System.Windows.Automation.ScrollAmount]::LargeIncrement)
        Start-Sleep -Milliseconds 400
        $now = $pattern.Current.VerticalScrollPercent
        if ($now -le $previous) { break }
        $previous = $now
        $shot = Save-WindowShot -Handle $Settings.Handle -Path (Join-Path $OutDir ("settings-tab{0:d2}-scroll{1}.png" -f $Index, $n))
        Write-Host ("  tab {0} scrolled to {1:n0}% -> {2}" -f $Index, $now, $shot.Path)
    }
}

$startedHere = $false
$profileState = $null
$origTab = Get-FileDoRegistryValue $regKey SettingsTab
$origPageId = Get-FileDoRegistryValue $regKey SettingsPageId
$exe = $null
$launchMode = $StartApp -or (-not [string]::IsNullOrWhiteSpace($ExePath))
$captures = @()
$requestedIndices = @()
$detectedEdition = 'modern'

try {
    New-FileDoDirectory -Path $OutDir -Permanent

    if ($launchMode) {
        $exe = Get-CyrFlipExe -Configuration $Configuration -ExePath $ExePath -Edition modern
        (Get-CyrFlipSubjectBanner -ExePath $exe).BannerText
        $profileState = Enter-CyrFlipSettingsProfile
        $firstIdx = if ($Tab -ge 0) { $Tab } else { 0 }
        Set-PageTarget $firstIdx

        if (-not (Test-CyrFlipRunning) -or $ExePath) {
            Stop-CyrFlipApp
            Start-Process -FilePath $exe -ArgumentList '/launcher-settings' | Out-Null
            $startedHere = $true
        }
        else {
            Start-Process -FilePath $exe -ArgumentList '/launcher-settings' | Out-Null
        }

        $settings = Wait-CyrFlipSettingsWindow -ExpectedPageIndex $firstIdx -TimeoutSeconds 20 -Activate -RequireForeground
        $detectedEdition = $settings.Edition
        "settings window   : '$($settings.Title)' $($settings.Width)x$($settings.Height) (edition=$detectedEdition)"

        $captures += Save-VerifiedPageShot -Settings $settings -Index $firstIdx -OutDir $OutDir
        if ($Scroll) { Save-ScrolledShots -Settings $settings -Index $firstIdx -OutDir $OutDir }

        if ($Tab -ge 0) {
            $requestedIndices = @($Tab)
        }
        elseif ($detectedEdition -eq 'modern') {
            $lastIdx = [Math]::Min(14, $MaxTabs - 1)
            $requestedIndices = @(0..$lastIdx)
            for ($idx = 1; $idx -le $lastIdx; $idx++) {
                Stop-CyrFlipApp
                Set-PageTarget $idx
                Start-Process -FilePath $exe -ArgumentList '/launcher-settings' | Out-Null
                $startedHere = $true
                try {
                    $settings = Wait-CyrFlipSettingsWindow -ExpectedPageIndex $idx -TimeoutSeconds 20 -Activate -RequireForeground
                }
                catch {
                    $msg = $_.Exception.Message
                    if ($msg -match 'blocked by') {
                        Add-CheckFinding -Severity fail -Name 'blocked-dialog' -Reason "Tab ${idx}: $msg"
                        break
                    }
                    Add-CheckFinding -Severity fail -Name "page-$idx" -Reason $msg
                    continue
                }
                $captures += Save-VerifiedPageShot -Settings $settings -Index $idx -OutDir $OutDir
                if ($Scroll) { Save-ScrolledShots -Settings $settings -Index $idx -OutDir $OutDir }
            }
        }
        else {
            # Legacy edition: walk remaining tabs with Ctrl+Tab until index wraps to 0.
            $requestedIndices = @(0)
            for ($i = 1; $i -lt $MaxTabs; $i++) {
                $before = Get-ActiveTab
                Step-Tab
                $current = Get-ActiveTab
                if ($current -eq 0 -or $current -eq $before) { break }
                $requestedIndices += $current
                $settings = Wait-CyrFlipSettingsWindow -ExpectedPageIndex $current -TimeoutSeconds 5
                $captures += Save-VerifiedPageShot -Settings $settings -Index $current -OutDir $OutDir
            }
        }
    }
    else {
        $settings = $null
        try {
            $settings = Wait-CyrFlipSettingsWindow -TimeoutSeconds 0 -Activate -RequireForeground
        }
        catch {
            Invoke-TrayClick -Count 2
            $settings = Wait-CyrFlipSettingsWindow -TimeoutSeconds 10 -Activate -RequireForeground
        }
        $detectedEdition = $settings.Edition
        "settings window   : '$($settings.Title)' $($settings.Width)x$($settings.Height) (edition=$detectedEdition)"

        if ($Tab -ge 0) {
            $requestedIndices = @($Tab)
        }

        # Rewind to the first tab so the numbering means something.
        for ($guard = 0; (Get-ActiveTab) -ne 0 -and $guard -lt $MaxTabs; $guard++) { Step-Tab -Back }
        if ((Get-ActiveTab) -ne 0) {
            Add-CheckFinding -Severity fail -Name 'first-tab' -Reason 'Could not reach the first tab (is the settings window focused?)'
        }
        else {
            for ($i = 0; $i -lt $MaxTabs; $i++) {
                $current = Get-ActiveTab
                if ($i -gt 0 -and $current -eq 0) { break }
                if ($Tab -lt 0 -or $Tab -eq $current) {
                    if ($Tab -lt 0) { $requestedIndices += $current }
                    $settings = Wait-CyrFlipSettingsWindow -ExpectedPageIndex $current -TimeoutSeconds 5
                    $captures += Save-VerifiedPageShot -Settings $settings -Index $current -OutDir $OutDir
                    if ($Tab -ge 0) { break }
                }
                $before = $current
                Step-Tab
                if ((Get-ActiveTab) -eq $before) { break }
            }
        }
    }

    if ($requestedIndices.Count -eq 0) {
        Add-CheckFinding -Severity fail -Name 'no-requested-pages' -Reason 'No Settings pages were requested or discovered.'
    }
    else {
        $audit = Test-CyrFlipSettingsShotsResult -RequestedIndices $requestedIndices -Captures $captures -Edition $detectedEdition
        foreach ($f in $audit.Failures) {
            Add-CheckFinding -Severity fail -Name $f.Name -Reason $f.Reason
        }
        if ($audit.Passed) {
            "done: $OutDir ($($audit.CapturedCount)/$($audit.RequestedCount) verified pages, edition=$detectedEdition)"
        }
    }
}
catch {
    $msg = $_.Exception.Message
    if ($msg -match 'blocked by') {
        Add-CheckFinding -Severity fail -Name 'blocked-dialog' -Reason $msg
    }
    else {
        Add-CheckFinding -Severity fail -Name 'settings-shots' -Reason $msg
    }
}
finally {
    if ($startedHere) { Stop-CyrFlipApp }
    if (Test-FileDoRegistryKey $regKey) {
        if ($null -eq $origTab) { Remove-ItemProperty $regKey -Name SettingsTab -ErrorAction SilentlyContinue }
        else { New-ItemProperty $regKey -Name SettingsTab -Value $origTab -PropertyType DWord -Force | Out-Null }
        if ($null -eq $origPageId) { Remove-ItemProperty $regKey -Name SettingsPageId -ErrorAction SilentlyContinue }
        else { New-ItemProperty $regKey -Name SettingsPageId -Value $origPageId -PropertyType String -Force | Out-Null }
    }
    Exit-CyrFlipSettingsProfile $profileState
}
Complete-Check
