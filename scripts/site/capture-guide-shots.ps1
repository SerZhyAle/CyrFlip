# Captures the live settings window for guide review. Run on the stage machine (windows-stage.ps1 run).
# The caller must inspect every PNG for personal data before committing it.
param(
    [Alias('ExePath')][string]$Exe = '',
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$OutDir = 'site/assets'
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '../uitest/CyrFlip.UiTest.psm1') -Force
. (Join-Path $PSScriptRoot '../FileDoCli.ps1')
$exePath = if ($Exe) {
    Get-CyrFlipExe -ExePath $Exe
} else {
    try { Get-CyrFlipExe -Configuration $Configuration -Edition modern }
    catch {
        if (Test-Path -LiteralPath 'C:\GD\i\CyrFlip.exe' -PathType Leaf) { 'C:\GD\i\CyrFlip.exe' } else { throw }
    }
}
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$key = 'HKCU:\Software\CyrFlip'
$originalProcess = Get-FileDoProcesses -Name @('CyrFlip', 'CyrFlip_x86') | Select-Object -First 1
$originalExe = if ($originalProcess) { $originalProcess.path } else { $null }
$originalLanguage = (Get-ItemProperty $key -Name UiLanguage -ErrorAction SilentlyContinue).UiLanguage
$originalTab = (Get-ItemProperty $key -Name SettingsTab -ErrorAction SilentlyContinue).SettingsTab
$originalPage = (Get-ItemProperty $key -Name SettingsPageId -ErrorAction SilentlyContinue).SettingsPageId
$profileState = Enter-CyrFlipSettingsProfile
$pageKeys = @{ 0 = 'General'; 1 = 'Indicators'; 3 = 'Conversions' }

try {
    Stop-CyrFlipApp
    New-ItemProperty $key -Name UiLanguage -Value 'Русский' -PropertyType String -Force | Out-Null
    foreach ($tab in @(0, 1, 3)) {
        Stop-CyrFlipApp
        New-ItemProperty $key -Name SettingsTab -Value $tab -PropertyType DWord -Force | Out-Null
        New-ItemProperty $key -Name SettingsPageId -Value $pageKeys[$tab] -PropertyType String -Force | Out-Null
        Start-Process -FilePath $exePath -ArgumentList '/launcher-settings' -WindowStyle Hidden
        $window = Wait-AppWindow -MinWidth 600 -TimeoutSeconds 20
        if (-not $window) { throw "Settings window did not open for tab $tab" }
        Start-Sleep -Milliseconds 350
        $path = Join-Path $OutDir ("guide-settings-{0}-ru.png" -f $tab)
        Save-WindowShot -Handle $window.Handle -Path $path | Out-Null
        Write-Output $path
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
