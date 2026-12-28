# Operator-invoked, off-screen walk of the places that wear the exchange server's mark (EXCHANGE-MARK rung 3, S0079).
# Renders the settings page (header band + account entries), the sign-in dialog and the About credit in the light, dark and
# high-contrast themes, in English and in the right-to-left languages ar and ur, into one PNG per place - the file names carry
# the matrix. Needs the built net48 test assembly. Windows are shown inside a hidden host far off screen; nothing touches the
# desktop, the real settings or the clipboard. A per-monitor scale change (100 -> 200 percent) is NOT simulated here: it needs a
# live session, and the walk says so rather than fake it.
[CmdletBinding()]
param([ValidateSet('Debug','Release')][string]$Configuration = 'Release', [string]$Out = '')
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core' -or [Environment]::Is64BitProcess) {
    & "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -Configuration $Configuration -Out $Out
    exit $LASTEXITCODE
}
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $Out) { $Out = Join-Path $repo ('dist/exchange-mark-walk/' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$built = Join-Path $repo "tests\CyrFlip.Tests\bin\$Configuration\net48"
$staging = Join-Path $repo ("dist/exchange-mark-walk-staging/" + [guid]::NewGuid().ToString("N"))
New-FileDoDirectory -Path $staging -Permanent
Copy-FileDoItem -Source $built -Destination $staging -Replace -Permanent
$walkError = $null
try {
    Add-Type -AssemblyName System.Windows.Forms
    $loaded = [Reflection.Assembly]::LoadFrom((Join-Path $staging 'CyrFlip.Tests.dll'))
    $loaded.GetType('CyrFlip.Tests.ExchangeMarkWalk').GetMethod('Run').Invoke($null, [object[]]@([string]$Out))
    "Captures: $Out"
} catch {
    $walkError = $_.Exception.Message
} finally {
    Remove-FileDoItem -Path $staging -Permanent -IgnoreErrors
}
if ($walkError) {
    Write-Host $walkError -ForegroundColor Red
    Write-Host 'exchange-mark-walk: FAIL (1)' -ForegroundColor Red
    exit 1
}
Write-Host 'exchange-mark-walk: PASS' -ForegroundColor Green
exit 0
