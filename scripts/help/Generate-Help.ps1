# Operator-invoked, off-screen demo renderer.
# Default -Edition modern captures the .NET 10 WPF UI surfaces (CyrFlip.Modern.Tests);
# -Edition legacy runs the net48 WinForms renderer (CyrFlip.Tests) via Windows PowerShell 5.1 STA.
[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [string]$Locale = '',
    [string]$Surface = '',
    [ValidateSet('modern','legacy')][string]$Edition = 'modern'
)
$ErrorActionPreference = 'Stop'
if ($Edition -eq 'modern') {
    $repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    $modernTestsProj = Join-Path $repo 'tests\CyrFlip.Modern.Tests\CyrFlip.Modern.Tests.csproj'
    $builtDll = Join-Path $repo "tests\CyrFlip.Modern.Tests\bin\$Configuration\net10.0-windows\CyrFlip.Modern.Tests.dll"
    if (-not (Test-Path -LiteralPath $builtDll)) {
        Write-Error "Modern test assembly not found: $builtDll. Build CyrFlip.Modern.Tests in $Configuration first."
        exit 1
    }
    $prevSweep = $env:CYRFLIP_SWEEP
    $prevCapture = $env:CYRFLIP_HELP_CAPTURE
    $prevRepo = $env:CYRFLIP_HELP_REPO
    $prevLocale = $env:CYRFLIP_HELP_LOCALE
    $prevSurface = $env:CYRFLIP_HELP_SURFACE
    try {
        $env:CYRFLIP_SWEEP = 'full'
        $env:CYRFLIP_HELP_CAPTURE = '1'
        $env:CYRFLIP_HELP_REPO = $repo
        $env:CYRFLIP_HELP_LOCALE = $Locale
        $env:CYRFLIP_HELP_SURFACE = $Surface
        & dotnet test $modernTestsProj -c $Configuration --no-build --nologo --filter 'FullyQualifiedName=CyrFlip.Modern.Tests.ModernHelpCaptureEntry.RunFromEnvironment'
        exit $LASTEXITCODE
    }
    finally {
        $env:CYRFLIP_SWEEP = $prevSweep
        $env:CYRFLIP_HELP_CAPTURE = $prevCapture
        $env:CYRFLIP_HELP_REPO = $prevRepo
        $env:CYRFLIP_HELP_LOCALE = $prevLocale
        $env:CYRFLIP_HELP_SURFACE = $prevSurface
    }
}
if ($PSVersionTable.PSEdition -eq 'Core') {
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File $PSCommandPath -Configuration $Configuration -Locale $Locale -Surface $Surface -Edition legacy
    exit $LASTEXITCODE
}
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts\FileDoCli.ps1')
$built = Join-Path $repo "tests\CyrFlip.Tests\bin\$Configuration\net48"
$staging = Join-Path $repo ("dist/help-renderer/" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
Copy-FileDoItem -Source $built -Destination $staging -Replace -Permanent
$assembly = Join-Path $staging "CyrFlip.Tests.dll"
try {
    Add-Type -AssemblyName System.Windows.Forms
    $loaded = [Reflection.Assembly]::LoadFrom($assembly)
    $loaded.GetType('CyrFlip.Tests.HelpArtifacts').GetMethod('Generate').Invoke($null, [object[]]@([string]$repo, [string]$Locale, [string]$Surface))
} catch {
    Write-Error $_
    exit 1
}

