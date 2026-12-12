# Operator-invoked: draws the settings pages of the 64-bit edition off screen, from the sources as they are, in about 5 seconds
# and without a build. Nothing is visible on the desktop and no setting is read or written (the data is made up in
# SettingsPageHarness.cs); only the Windows layouts and their shortcuts come from this computer.
#
# How: src/CyrFlip.Modern/Ui and Host (and the glyphs) are compiled over the LAST BUILT CyrFlip.dll, under the name of its test
# assembly so that internals resolve. A change outside those folders is not in the picture until the next build.
# A compile error here is a compile error of the build; a clean pass is not a build.
#
#   pwsh -NoProfile -File tools/uitest/Render-SettingsPages.ps1 -Pages Hotkeys,TrafficLight -Language Русский -Dark -ShowList
#
# Exit 0 = drawn, 1 = does not compile or does not draw, 2 = no built CyrFlip.dll or no .NET 10 SDK to compile with.
[CmdletBinding()]
param(
    [string[]]$Pages = @(),                # page ids (General, Hotkeys, Conversions ..); none = all 15
    [string]$Language = 'English',         # a name from Localization.Names
    [switch]$Dark,
    [switch]$ShowList,                     # scroll to the last row of the page's list
    [int]$Width = 1160,
    [int]$Height = 800,
    [string]$Output = '',
    [string]$DrawWith = ''                 # set by the script itself: the process that draws
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$bin = Join-Path $repo 'src\CyrFlip.Modern\bin\Release\net10.0-windows\win-x64'
if (-not $Output) { $Output = Join-Path $repo 'artifacts\settings-pages' }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$Pages = @($Pages | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

if ($DrawWith) {
    Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Windows.Forms, System.Drawing
    $context = [Runtime.Loader.AssemblyLoadContext]::Default
    $context.add_Resolving({ param($loader, $name)
            $file = Join-Path $bin ($name.Name + '.dll')
            if (Test-Path -LiteralPath $file) { $loader.LoadFromAssemblyPath($file) } })
    $assembly = $context.LoadFromAssemblyPath($DrawWith)
    try {
        [void]$assembly.GetType('CyrFlip.SettingsPageHarness').GetMethod('Run').Invoke($null,
            @($Output, $Language, [bool]$Dark, $Width, $Height, [string[]]$Pages, [bool]$ShowList))
    } catch {
        $fault = $_.Exception
        while ($fault.InnerException) { $fault = $fault.InnerException }
        Write-Host "settings-pages: FAIL $fault"
        exit 1
    }
    exit 0
}

if (-not (Test-Path -LiteralPath (Join-Path $bin 'CyrFlip.dll'))) {
    Write-Host 'settings-pages: there is no built CyrFlip.dll to compile over - run .\build.ps1 once'
    exit 2
}
function Get-Newest([string]$folder) {
    Get-ChildItem -LiteralPath $folder -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]($_.Name -replace '-.*') } | Select-Object -Last 1
}
$dotnet = Split-Path (Get-Command dotnet).Source
$sdk = Get-Newest (Join-Path $dotnet 'sdk')
$packs = 'Microsoft.NETCore.App.Ref', 'Microsoft.WindowsDesktop.App.Ref' | ForEach-Object { Get-Newest (Join-Path $dotnet "packs\$_") }
if (-not $sdk -or @($packs).Count -ne 2) {
    Write-Host 'settings-pages: no .NET 10 SDK with its reference packs'
    exit 2
}

New-Item -ItemType Directory -Force -Path $Output | Out-Null
$work = Join-Path $repo 'temp\settings-pages'
New-Item -ItemType Directory -Force -Path $work | Out-Null
$dll = Join-Path $work 'CyrFlip.Modern.Tests.dll'
# WindowsBase.dll of the base pack is an empty forwarder that hides the real one of the desktop pack.
$references = @($packs | ForEach-Object { Get-ChildItem -LiteralPath (Join-Path $_.FullName 'ref\net10.0') -Filter *.dll } |
        Where-Object { -not ($_.Name -eq 'WindowsBase.dll' -and $_.FullName -like '*NETCore.App.Ref*') } | ForEach-Object FullName) +
    (Join-Path $bin 'CyrFlip.dll'), (Join-Path $bin 'Sza.UiKit.dll')
$sources = @(Get-ChildItem -LiteralPath (Join-Path $repo 'src\CyrFlip.Modern\Ui'), (Join-Path $repo 'src\CyrFlip.Modern\Host') -Filter *.cs |
        Where-Object Name -NE 'CyrFlipContext.SettingsWpf.cs' | ForEach-Object FullName) +   # a part of a class of the built assembly
    (Join-Path $repo 'src\CyrFlip\Glyphs.g.cs'), (Join-Path $PSScriptRoot 'SettingsPageHarness.cs')
$response = @('/nologo', '/target:library', '/nullable:enable', '/langversion:latest', '/unsafe', '/nowarn:CS0436,CS1701,CS1702',
    '/warnaserror+:CS0108,CS0162,CS0164,CS0168,CS0219,CS0414,CS0649,CS1998',
    '/define:TRACE,WINDOWS,NET10_0,NET10_0_OR_GREATER', "/out:`"$dll`"") +
    @($references | ForEach-Object { "/r:`"$_`"" }) + @($sources | ForEach-Object { "`"$_`"" })
$responseFile = Join-Path $work 'compile.rsp'
[IO.File]::WriteAllLines($responseFile, [string[]]$response)
& dotnet (Join-Path $sdk.FullName 'Roslyn\bincore\csc.dll') /noconfig "@$responseFile" | Write-Host
if ($LASTEXITCODE -ne 0) { Write-Host 'settings-pages: FAIL the sources do not compile'; exit 1 }

$arguments = @('-NoProfile', '-STA', '-File', $PSCommandPath, '-DrawWith', $dll, '-Output', $Output, '-Language', $Language,
    '-Width', $Width, '-Height', $Height)
if ($Pages.Count) { $arguments += '-Pages', ($Pages -join ',') }
if ($Dark) { $arguments += '-Dark' }
if ($ShowList) { $arguments += '-ShowList' }
& pwsh @arguments | Write-Host
if ($LASTEXITCODE -ne 0) { exit 1 }
Write-Host "settings-pages: drawn into $Output"
exit 0
