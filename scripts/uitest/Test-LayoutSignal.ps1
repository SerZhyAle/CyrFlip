# LAYOUT-SIGNAL contract uitest - verifies layout.txt and layout-klid.txt lifecycle.
#
# Steps:
#   1. Check CyrFlip running and files present with valid layout codes.
#   2. Verify clean exit removes layout.txt and layout-klid.txt (LAYOUT-SIGNAL rule 6).
#   3. Verify other files (editor-caret.txt, logs) are left untouched.
#
# Usage:
#   .\scripts\uitest\Test-LayoutSignal.ps1
[CmdletBinding()]
param(
    [switch]$Interactive
)

$ErrorActionPreference = 'Stop'

. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
Import-Module (Join-Path $PSScriptRoot 'CyrFlip.UiTest.psm1') -Force
$dataFolder = Get-CyrFlipDataFolder
$dataDir = $dataFolder.Path

$layout = Join-Path $dataDir 'layout.txt'
$layoutKlid = Join-Path $dataDir 'layout-klid.txt'
$claim = Join-Path $dataDir 'editor-caret.txt'

$failed = $false
function Fail([string]$message) { Write-Host "FAIL  $message" -ForegroundColor Red; $script:failed = $true }
function Pass([string]$message) { Write-Host "PASS  $message" -ForegroundColor Green }

Write-Host "Data folder: $dataDir"

$proc = Get-FileDoProcesses -Name @('CyrFlip') | Select-Object -First 1
if (-not $proc) {
    Fail 'CyrFlip is not running. Please start CyrFlip before running this test.'
    exit 1
}

# 1. Check layout files exist while running
$present = Test-FileDoPaths -Path $layout, $layoutKlid
if ($present[$layout] -ne 'none') {
    $code = ([string](Read-FileDoFiles -Path $layout -As Raw -Encoding ([Text.Encoding]::Default))[$layout]).Trim()
    Pass "layout.txt exists and contains: '$code'"
} else {
    Fail "layout.txt does not exist while CyrFlip is running"
}

if ($present[$layoutKlid] -ne 'none') {
    $klid = ([string](Read-FileDoFiles -Path $layoutKlid -As Raw -Encoding ([Text.Encoding]::Default))[$layoutKlid]).Trim()
    Pass "layout-klid.txt exists and contains: '$klid'"
} else {
    Fail "layout-klid.txt does not exist while CyrFlip is running"
}

# Create a mock editor-caret.txt claim to test non-interference
Write-FileDoText -Path $claim -Content ("EN $(Get-Date -Format o)" + [Environment]::NewLine) -Encoding ([Text.Encoding]::ASCII)
Pass "Created mock editor-caret.txt"

if ($Interactive) {
    Write-Host "Please exit CyrFlip via tray menu (Exit / Выход), then press Enter..."
    Read-Host
} else {
    Write-Host "Closing CyrFlip gracefully..."
    $liveProc = Get-Process -Id $proc.pid -ErrorAction SilentlyContinue
    if ($liveProc) { $liveProc.CloseMainWindow() | Out-Null }
    if (-not (Wait-FileDoPid -ProcessId $proc.pid -Timeout '1500ms')) {
        # Request close via tray / message
        Stop-FileDoChild (Get-Process -Id $proc.pid -ErrorAction SilentlyContinue)
        [void](Wait-FileDoPid -ProcessId $proc.pid -Timeout '500ms')
    }
}

# 2. Check layout files are deleted after clean exit
$present = Test-FileDoPaths -Path $layout, $layoutKlid, $claim
if ($present[$layout] -eq 'none') {
    Pass "layout.txt was retracted on exit"
} else {
    Fail "layout.txt was NOT retracted on exit"
}

if ($present[$layoutKlid] -eq 'none') {
    Pass "layout-klid.txt was retracted on exit"
} else {
    Fail "layout-klid.txt was NOT retracted on exit"
}

# 3. Check editor-caret.txt is untouched
if ($present[$claim] -ne 'none') {
    Pass "editor-caret.txt was preserved (absence is not authority to destroy)"
    Remove-FileDoItem -Path $claim -Permanent -IgnoreErrors
} else {
    Fail "editor-caret.txt was improperly removed"
}

if ($failed) {
    Write-Host "`nLayout signal verification FAILED." -ForegroundColor Red
    exit 1
} else {
    Write-Host "`nLayout signal verification PASSED." -ForegroundColor Green
    exit 0
}
