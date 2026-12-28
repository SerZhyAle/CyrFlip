# Headless regression for Save-SettingsShots.ps1 capture accounting and verification (CYRFLP-0287).
# Verifies complete 15-page modern runs, single-tab runs, legacy edition support,
# incomplete runs, unverified/mismatched page identities, undersized/dialog captures,
# and blocked-dialog rejection.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
Import-Module (Join-Path $PSScriptRoot 'CheckVerdict.psm1') -Force
Set-CheckSubject 'settings-shots-verification'
Import-Module (Join-Path (Split-Path $PSScriptRoot -Parent) 'uitest\CyrFlip.UiTest.psm1') -Force

function Assert-Case([string]$Name, [bool]$Condition, [string]$Detail) {
    if (-not $Condition) {
        Add-CheckFinding -Severity fail -Name $Name -Reason $Detail
    }
}

$scratchDir = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'temp\CYRFLP-0287\regression-shots'
New-FileDoDirectory -Path $scratchDir -Permanent

try {
    function New-FakeShotFile([int]$Index, [switch]$Empty) {
        $p = Join-Path $scratchDir ("settings-tab{0:d2}.png" -f $Index)
        if ($Empty) {
            Write-FileDoText -Path $p -Bytes ([byte[]]@())
        }
        else {
            Write-FileDoText -Path $p -Bytes ([byte[]]@(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        }
        $p
    }

    function New-ModernCapture([int]$Index, [string]$ObservedKey = '', [string]$Observation = 'title-prefix', [int]$Width = 960, [int]$Height = 680, [string]$Path = '') {
        $expectedKey = Get-CyrFlipPageKey -Index $Index
        $obs = if ($ObservedKey) { $ObservedKey } else { $expectedKey }
        $filePath = if ($Path) { $Path } else { New-FakeShotFile -Index $Index }
        [pscustomobject]@{
            Index           = $Index
            ExpectedPageKey = $expectedKey
            ObservedPageKey = $obs
            Edition         = 'modern'
            PageObservation = $Observation
            Title           = "$obs - CyrFlip - Settings"
            Path            = $filePath
            Width           = $Width
            Height          = $Height
        }
    }

    # 1. Complete 15-page modern run passes
    $all15 = @(0..14 | ForEach-Object { New-ModernCapture -Index $_ })
    $resAll15 = Test-CyrFlipSettingsShotsResult -RequestedIndices @(0..14) -Captures $all15 -Edition modern
    Assert-Case 'modern-all-15-pass' ($resAll15.Passed -and $resAll15.CapturedCount -eq 15 -and $resAll15.RequestedCount -eq 15) `
        "Expected 15/15 modern capture pass; got Passed=$($resAll15.Passed) Captured=$($resAll15.CapturedCount) Failures=$($resAll15.Failures.Count)"

    # 2. Single-tab modern run passes
    $oneTab = @(New-ModernCapture -Index 4)
    $resOneTab = Test-CyrFlipSettingsShotsResult -RequestedIndices @(4) -Captures $oneTab -Edition modern
    Assert-Case 'modern-single-tab-pass' ($resOneTab.Passed -and $resOneTab.CapturedCount -eq 1) `
        "Expected single-tab modern pass; got Passed=$($resOneTab.Passed)"

    # 3. Incomplete run (14 of 15 pages captured) fails
    $only14 = @($all15 | Where-Object { $_.Index -ne 7 })
    $resIncomplete = Test-CyrFlipSettingsShotsResult -RequestedIndices @(0..14) -Captures $only14 -Edition modern
    Assert-Case 'incomplete-run-fails' (-not $resIncomplete.Passed -and @($resIncomplete.Failures | Where-Object { $_.Name -eq 'missing-page-7' }).Count -eq 1) `
        "Expected missing-page-7 failure for 14/15 run; got Passed=$($resIncomplete.Passed)"

    # 4. Unverified / mismatched page identity on modern edition fails
    $mismatched = @(0..14 | ForEach-Object {
        if ($_ -eq 5) { New-ModernCapture -Index 5 -ObservedKey 'General' }
        else { New-ModernCapture -Index $_ }
    })
    $resMismatch = Test-CyrFlipSettingsShotsResult -RequestedIndices @(0..14) -Captures $mismatched -Edition modern
    Assert-Case 'mismatched-page-fails' (-not $resMismatch.Passed -and @($resMismatch.Failures | Where-Object { $_.Name -eq 'unverified-page-5' }).Count -eq 1) `
        "Expected unverified-page-5 failure when General was captured for index 5; got Passed=$($resMismatch.Passed)"

    # 5. Undersized 400x196 capture (backup-restore dialog dimensions) fails even if title were spoofed
    $dialogSized = @(New-ModernCapture -Index 0 -Width 400 -Height 196)
    $resDialogSize = Test-CyrFlipSettingsShotsResult -RequestedIndices @(0) -Captures $dialogSized -Edition modern
    Assert-Case 'dialog-dimensions-fail' (-not $resDialogSize.Passed -and @($resDialogSize.Failures | Where-Object { $_.Name -eq 'undersized-page-0' }).Count -eq 1) `
        "Expected undersized-page-0 failure for 400x196 capture; got Passed=$($resDialogSize.Passed)"

    # 6. Empty / missing file on disk fails
    $emptyPath = New-FakeShotFile -Index 2 -Empty
    $emptyCap = @(New-ModernCapture -Index 2 -Path $emptyPath)
    $resEmpty = Test-CyrFlipSettingsShotsResult -RequestedIndices @(2) -Captures $emptyCap -Edition modern
    Assert-Case 'empty-file-fails' (-not $resEmpty.Passed -and @($resEmpty.Failures | Where-Object { $_.Name -eq 'empty-file-2' }).Count -eq 1) `
        "Expected empty-file-2 failure for 0-byte file; got Passed=$($resEmpty.Passed)"

    # 7. Legacy edition support preserved
    $legacyCaps = @(0..3 | ForEach-Object {
        [pscustomobject]@{
            Index           = $_
            ExpectedPageKey = Get-CyrFlipPageKey -Index $_
            ObservedPageKey = ''
            Edition         = 'legacy'
            PageObservation = 'legacy-static-title'
            Title           = 'Настройки CyrFlip'
            Path            = (New-FakeShotFile -Index $_)
            Width           = 860
            Height          = 620
        }
    })
    $resLegacy = Test-CyrFlipSettingsShotsResult -RequestedIndices @(0..3) -Captures $legacyCaps -Edition legacy
    Assert-Case 'legacy-edition-pass' ($resLegacy.Passed -and $resLegacy.CapturedCount -eq 4) `
        "Expected legacy edition 4/4 pass; got Passed=$($resLegacy.Passed) Failures=$($resLegacy.Failures.Count)"

    # 8. Blocked-dialog run produces zero valid captures and fails
    $resBlocked = Test-CyrFlipSettingsShotsResult -RequestedIndices @(0..14) -Captures @() -Edition modern
    Assert-Case 'blocked-run-fails' (-not $resBlocked.Passed -and $resBlocked.Failures.Count -eq 15) `
        "Expected 15 missing-page failures when capture was blocked; got Failures=$($resBlocked.Failures.Count)"
}
finally {
    Remove-FileDoItem -Path $scratchDir -Permanent -IgnoreErrors
}

Complete-Check
