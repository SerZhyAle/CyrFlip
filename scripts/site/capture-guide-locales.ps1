# Capture current UI evidence for the three translated setup guides. Run on the stage machine (windows-stage.ps1 run).
# Review the output for personal data before committing it.
param(
    [Alias('Exe')][string]$ExePath = '',
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string[]]$Language = @(),
    [string]$OutDir = 'site/assets'
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '../uitest/CyrFlip.UiTest.psm1') -Force
. (Join-Path $PSScriptRoot '../FileDoCli.ps1')
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$key = 'HKCU:\Software\CyrFlip'
$originalLanguage = (Get-ItemProperty $key -Name UiLanguage -ErrorAction SilentlyContinue).UiLanguage
$originalTab = (Get-ItemProperty $key -Name SettingsTab -ErrorAction SilentlyContinue).SettingsTab
$originalPage = (Get-ItemProperty $key -Name SettingsPageId -ErrorAction SilentlyContinue).SettingsPageId
# S0062: the window opens on the stored page KEY when there is one, and only then on the index - so both are
# written. The three guide shots are General, Indicators and the text-correction page (the old conversions page).
$pageKeys = @{ 0 = 'General'; 1 = 'Indicators'; 3 = 'Conversions' }
$originalProcess = Get-FileDoProcesses -Name @('CyrFlip', 'CyrFlip_x86') | Select-Object -First 1
$originalExe = if ($originalProcess) { $originalProcess.path } else { $null }
$exe = if ($ExePath) {
    Get-CyrFlipExe -ExePath $ExePath
} elseif ($originalExe) {
    $originalExe
} else {
    Get-CyrFlipExe -Configuration $Configuration -Edition modern
}
$languages = @(
    @{ Code = 'en'; Name = 'English' },
    @{ Code = 'ru'; Name = 'Русский' },
    @{ Code = 'uk'; Name = 'Українська' }
)
if ($Language.Count) {
    $Language = @($Language | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    $languages = @($languages | Where-Object { $Language -contains $_.Code -or $Language -contains $_.Name })
    if (-not $languages.Count) { throw "No guide language matched: $($Language -join ', ')" }
}
$profileState = Enter-CyrFlipSettingsProfile
try {
    foreach ($language in $languages) {
        Stop-CyrFlipApp
        New-ItemProperty $key -Name UiLanguage -Value $language.Name -PropertyType String -Force | Out-Null
        foreach ($tab in @(0, 1, 3)) {
            Stop-CyrFlipApp
            New-ItemProperty $key -Name SettingsTab -Value $tab -PropertyType DWord -Force | Out-Null
            New-ItemProperty $key -Name SettingsPageId -Value $pageKeys[$tab] -PropertyType String -Force | Out-Null
            Start-Process -FilePath $exe -ArgumentList '/launcher-settings' -WindowStyle Hidden
            $window = Wait-AppWindow -MinWidth 800 -TimeoutSeconds 20
            if (-not $window) { throw "Settings window did not open for $($language.Code), tab $tab" }
            Start-Sleep -Milliseconds 350
            $path = Join-Path $OutDir ("guide-settings-{0}-{1}.png" -f $tab, $language.Code)
            Save-WindowShot -Handle $window.Handle -Path $path | Out-Null
            Write-Output $path
        }
    }
}
finally {
    Stop-CyrFlipApp
    if (Test-Path -LiteralPath $key) {
        if ($null -eq $originalLanguage) { Remove-ItemProperty $key -Name UiLanguage -ErrorAction SilentlyContinue }
        else { New-ItemProperty $key -Name UiLanguage -Value $originalLanguage -PropertyType String -Force | Out-Null }
        if ($null -eq $originalTab) { Remove-ItemProperty $key -Name SettingsTab -ErrorAction SilentlyContinue }
        else { New-ItemProperty $key -Name SettingsTab -Value $originalTab -PropertyType DWord -Force | Out-Null }
        if ($null -eq $originalPage) { Remove-ItemProperty $key -Name SettingsPageId -ErrorAction SilentlyContinue }
        else { New-ItemProperty $key -Name SettingsPageId -Value $originalPage -PropertyType String -Force | Out-Null }
    }
    Exit-CyrFlipSettingsProfile $profileState
    if ($originalExe) { Start-Process -FilePath $originalExe -WindowStyle Hidden }
}
