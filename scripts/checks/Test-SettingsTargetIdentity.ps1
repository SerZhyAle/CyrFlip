# Headless regression for shared Settings-window target identification (CYRFLP-0286).
# Verifies modern localized page-prefixed titles, legacy titles, observed-page matching,
# and rejection of backup-restore dialogs and blocked Settings windows.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'CheckVerdict.psm1') -Force
Set-CheckSubject 'settings-target-identity'
Import-Module (Join-Path (Split-Path $PSScriptRoot -Parent) 'uitest\CyrFlip.UiTest.psm1') -Force

function Assert-Case([string]$Name, [bool]$Condition, [string]$Detail) {
    if (-not $Condition) {
        Add-CheckFinding -Severity fail -Name $Name -Reason $Detail
    }
}

function New-FakeWindow([int]$ProcId, [int]$Handle, [string]$Title, [int]$Width, [int]$Height) {
    [pscustomobject]@{
        ProcessId = $ProcId
        Handle    = [IntPtr]$Handle
        Title     = $Title
        Class     = 'HwndWrapper'
        Width     = $Width
        Height    = $Height
    }
}

# 1. Modern localized page-prefixed titles
$ruGeneral = Test-CyrFlipSettingsTitle -Title 'Общие - CyrFlip - Настройки' -ExpectedPageIndex 0
Assert-Case 'modern-ru-general' ($ruGeneral.IsSettings -and $ruGeneral.Edition -eq 'modern' -and $ruGeneral.ObservedPageKey -eq 'General' -and $ruGeneral.PageMatched -and $ruGeneral.PageObservation -eq 'title-prefix') `
    "Expected modern Russian General match; got IsSettings=$($ruGeneral.IsSettings) Edition=$($ruGeneral.Edition) Observed=$($ruGeneral.ObservedPageKey) Reason=$($ruGeneral.Reason)"

$enHotkeys = Test-CyrFlipSettingsTitle -Title 'Hotkeys - CyrFlip - Settings' -ExpectedPageKey 'Hotkeys'
Assert-Case 'modern-en-hotkeys' ($enHotkeys.IsSettings -and $enHotkeys.Edition -eq 'modern' -and $enHotkeys.ObservedPageKey -eq 'Hotkeys' -and $enHotkeys.PageMatched) `
    "Expected modern English Hotkeys match; got Reason=$($enHotkeys.Reason)"

$zhGeneral = Test-CyrFlipSettingsTitle -Title '常规 - CyrFlip - 设置' -ExpectedPageKey 'General'
Assert-Case 'modern-zh-general' ($zhGeneral.IsSettings -and $zhGeneral.Edition -eq 'modern' -and $zhGeneral.ObservedPageKey -eq 'General' -and $zhGeneral.PageMatched) `
    "Expected modern Chinese General match; got Reason=$($zhGeneral.Reason)"

# 2. Observed-page mismatch rejected (not inferred from persisted settings)
$mismatch = Test-CyrFlipSettingsTitle -Title 'Общие - CyrFlip - Настройки' -ExpectedPageIndex 14
Assert-Case 'modern-page-mismatch' ($mismatch.IsSettings -and -not $mismatch.PageMatched -and $mismatch.ObservedPageKey -eq 'General') `
    "Expected page mismatch for General vs About (index 14); got PageMatched=$($mismatch.PageMatched)"

$noPrefix = Test-CyrFlipSettingsTitle -Title 'CyrFlip - Настройки' -ExpectedPageKey 'General'
Assert-Case 'modern-no-prefix-rejected-for-page' ($noPrefix.IsSettings -and -not $noPrefix.PageMatched) `
    "Expected bare modern title to fail when a specific page is requested."

# 3. Legacy exact titles preserved
foreach ($legacyTitle in @('CyrFlip Settings', 'Настройки CyrFlip', 'CyrFlip-Einstellungen', 'CyrFlip 设置')) {
    $leg = Test-CyrFlipSettingsTitle -Title $legacyTitle -ExpectedPageIndex 0
    Assert-Case "legacy-$legacyTitle" ($leg.IsSettings -and $leg.Edition -eq 'legacy' -and $leg.PageMatched -and $leg.PageObservation -eq 'legacy-static-title') `
        "Expected legacy title '$legacyTitle' to match; got IsSettings=$($leg.IsSettings) Edition=$($leg.Edition)"
}

# 4. Backup-restore dialog alone must be rejected (no false green)
$backupDialog = New-FakeWindow -ProcId 1001 -Handle 201 -Title 'CyrFlip' -Width 400 -Height 196
$onlyDialog = Select-CyrFlipSettingsWindow -Windows @($backupDialog) -ExpectedPageIndex 0
Assert-Case 'reject-backup-dialog-only' (-not $onlyDialog.Matched -and $onlyDialog.Blocked) `
    "Expected 400x196 backup-restore dialog to be rejected as blocked; got Matched=$($onlyDialog.Matched) Blocked=$($onlyDialog.Blocked)"

# 5. Settings window blocked by same-process backup-restore dialog must be rejected
$modernSettings = New-FakeWindow -ProcId 1001 -Handle 101 -Title 'Общие - CyrFlip - Настройки' -Width 960 -Height 680
$blockedByDialog = Select-CyrFlipSettingsWindow -Windows @($modernSettings, $backupDialog) -ExpectedPageIndex 0
Assert-Case 'reject-settings-blocked-by-dialog' (-not $blockedByDialog.Matched -and $blockedByDialog.Blocked) `
    "Expected Settings window with same-process backup-restore dialog to be rejected as blocked."

# 6. Settings window blocked by another foreground window must be rejected when foreground is required
$blockedByFg = Select-CyrFlipSettingsWindow -Windows @($modernSettings) -ExpectedPageIndex 0 -ForegroundHandle ([IntPtr]999) -RequireForeground
Assert-Case 'reject-settings-blocked-by-foreground' (-not $blockedByFg.Matched -and $blockedByFg.Blocked) `
    "Expected Settings window not in foreground to be rejected when -RequireForeground is set."

# 7. Clean unblocked modern Settings window in foreground succeeds
$cleanModern = Select-CyrFlipSettingsWindow -Windows @($modernSettings) -ExpectedPageIndex 0 -ForegroundHandle ([IntPtr]101) -RequireForeground
Assert-Case 'accept-clean-modern-settings' ($cleanModern.Matched -and -not $cleanModern.Blocked -and $cleanModern.Identity.ObservedPageKey -eq 'General') `
    "Expected clean modern Settings window to match; got Reason=$($cleanModern.Reason)"

# 8. Clean unblocked legacy Settings window in foreground succeeds
$legacySettings = New-FakeWindow -ProcId 2002 -Handle 301 -Title 'Настройки CyrFlip' -Width 860 -Height 620
$cleanLegacy = Select-CyrFlipSettingsWindow -Windows @($legacySettings) -ExpectedPageIndex 0 -ForegroundHandle ([IntPtr]301) -RequireForeground
Assert-Case 'accept-clean-legacy-settings' ($cleanLegacy.Matched -and -not $cleanLegacy.Blocked -and $cleanLegacy.Identity.Edition -eq 'legacy') `
    "Expected clean legacy Settings window to match; got Reason=$($cleanLegacy.Reason)"

Complete-Check
