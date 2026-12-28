# Operator-invoked: draws the settings pages of the 64-bit edition off screen, from the sources as they are, in about 5 seconds
# and without a build. Nothing is visible on the desktop and no setting is read or written (the data is made up in
# SettingsPageHarness.cs); only the Windows layouts and their shortcuts come from this computer.
#
# How: src/CyrFlip.Modern/Ui and Host (and the glyphs) are compiled over the LAST BUILT CyrFlip.dll, under the name of its test
# assembly so that internals resolve. A change outside those folders is not in the picture until the next build.
# A compile error here is a compile error of the build; a clean pass is not a build.
#
#   pwsh -NoProfile -File scripts/uitest/Render-SettingsPages.ps1 -Pages Hotkeys,TrafficLight -Language Русский -Dark -ShowList
#
# -Audit <CyrFlip.exe> (CYRFLP-0231): each page is put on screen instead, never activated, and `window audit-layout
# --checks all` is run over it; the report and the marked picture land beside the page's picture. A run over every page
# and every language takes minutes and is the owner's to name.
#
# Exit 0 = drawn, 1 = does not compile or does not draw, 2 = no built CyrFlip.dll or no .NET 10 SDK to compile with.
[CmdletBinding()]
param(
    [string[]]$Pages = @(),                # page ids (General, Hotkeys, Conversions ..); none = all 15
    [string]$Language = 'English',         # a name from Localization.Names
    [switch]$Dark,
    [switch]$ShowList,                     # scroll to the last row of the page's list
    [string]$Audit = '',                   # a CyrFlip.exe that audits each page on screen
    [string]$Bin = '',                     # a folder with CyrFlip.dll and Sza.UiKit.dll to draw over, instead of the last build
    [int]$Width = 1160,
    [int]$Height = 800,
    [string]$Output = '',
    [switch]$CompileOnly,                  # compile the harness DLL on the dev PC and stop (push DLL + Bin to stage for -DrawWith)
    [string]$DrawWith = ''                 # prebuilt harness DLL (skips compile; runs on SDK-less stage with -Bin)
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$bin = if ($Bin) { (Resolve-Path -LiteralPath $Bin).ProviderPath } else { Join-Path $repo 'src\CyrFlip.Modern\bin\Release\net10.0-windows\win-x64' }
if (-not $Output) { $Output = Join-Path $repo 'dist\settings-pages' }
$Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$Pages = @($Pages | ForEach-Object { $_ -split ',' } | Where-Object { $_ })

if ($DrawWith) {
    New-FileDoDirectory -Path $Output -Permanent
    $DrawWith = (Resolve-Path -LiteralPath $DrawWith).ProviderPath
    if ($Audit) { $Audit = (Resolve-Path -LiteralPath $Audit).ProviderPath }
    Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Windows.Forms, System.Drawing
    $context = [Runtime.Loader.AssemblyLoadContext]::Default
    $context.add_Resolving({ param($loader, $name)
            $file = Join-Path $bin ($name.Name + '.dll')
            if (Test-Path -LiteralPath $file) { $loader.LoadFromAssemblyPath($file) } })
    $assembly = $context.LoadFromAssemblyPath($DrawWith)
    try {
        [void]$assembly.GetType('CyrFlip.SettingsPageHarness').GetMethod('Run').Invoke($null,
            @($Output, $Language, [bool]$Dark, $Width, $Height, [string[]]$Pages, [bool]$ShowList, $Audit))
    } catch {
        $fault = $_.Exception
        while ($fault.InnerException) { $fault = $fault.InnerException }
        Write-Host "settings-pages: FAIL $fault"
        exit 1
    }
    exit 0
}

$builtDll = Join-Path $bin 'CyrFlip.dll'
if ((Test-FileDoPaths -Path $builtDll)[$builtDll] -eq 'none') {
    Write-Host 'settings-pages: COULD NOT VERIFY (no built CyrFlip.dll - run .\build.ps1 once)'
    exit 2
}
function Get-Newest([string]$folder) {
    if ((Test-FileDoPaths -Path $folder)[$folder] -ne 'dir') { return $null }
    Get-FileDoList -Path $folder -Name '10.*' -Type dir |
        Sort-Object { [version]($_.name -replace '-.*') } | Select-Object -Last 1
}
$dotnet = Split-Path (Get-Command dotnet).Source
$sdk = Get-Newest (Join-Path $dotnet 'sdk')
$packs = 'Microsoft.NETCore.App.Ref', 'Microsoft.WindowsDesktop.App.Ref' | ForEach-Object { Get-Newest (Join-Path $dotnet "packs\$_") }
if (-not $sdk -or @($packs).Count -ne 2) {
    Write-Host 'settings-pages: COULD NOT VERIFY (no .NET 10 SDK with reference packs)'
    exit 2
}

New-FileDoDirectory -Path $Output -Permanent
$work = Join-Path $repo 'temp\settings-pages'
New-FileDoDirectory -Path $work -Permanent
$dll = Join-Path $work 'CyrFlip.Modern.Tests.dll'
# WindowsBase.dll of the base pack is an empty forwarder that hides the real one of the desktop pack.
$references = @($packs | ForEach-Object { Get-FileDoList -Path (Join-Path $_.fullPath 'ref\net10.0') -Name '*.dll' -Type file } |
        Where-Object { -not ($_.name -eq 'WindowsBase.dll' -and $_.fullPath -like '*NETCore.App.Ref*') } | ForEach-Object fullPath) +
    (Join-Path $bin 'CyrFlip.dll'), (Join-Path $bin 'Sza.UiKit.dll') + @(Get-FileDoList -Path $bin -Name 'Sza.ScheduledKit*.dll' -Type file | ForEach-Object fullPath)
$sources = @((Join-Path $repo 'src\CyrFlip.Modern\Ui'), (Join-Path $repo 'src\CyrFlip.Modern\Host') | ForEach-Object { Get-FileDoList -Path $_ -Name '*.cs' -Type file } |
        Where-Object name -NotLike 'CyrFlipContext.*.cs' | ForEach-Object fullPath) +   # a part of a class of the built assembly
    (Join-Path $repo 'src\CyrFlip\Glyphs.g.cs'), (Join-Path $PSScriptRoot 'SettingsPageHarness.cs')
$response = @('/nologo', '/target:library', '/nullable:enable', '/langversion:latest', '/unsafe', '/nowarn:CS0436,CS1701,CS1702',
    '/warnaserror+:CS0108,CS0162,CS0164,CS0168,CS0219,CS0414,CS0649,CS1998',
    '/define:TRACE,WINDOWS,NET10_0,NET10_0_OR_GREATER', "/out:`"$dll`"") +
    @($references | ForEach-Object { "/r:`"$_`"" }) + @($sources | ForEach-Object { "`"$_`"" })
$responseFile = Join-Path $work 'compile.rsp'
Write-FileDoText -Path $responseFile -Content (($response -join [Environment]::NewLine) + [Environment]::NewLine)
& dotnet (Join-Path $sdk.fullPath 'Roslyn\bincore\csc.dll') /noconfig "@$responseFile" | Write-Host
if ($LASTEXITCODE -ne 0) { Write-Host 'settings-pages: FAIL (1) - sources do not compile'; exit 1 }
if ($CompileOnly) { Write-Host "Compiled $dll"; exit 0 }

$arguments = @('-NoProfile', '-STA', '-File', $PSCommandPath, '-DrawWith', $dll, '-Output', $Output, '-Language', $Language,
    '-Width', $Width, '-Height', $Height)
if ($Pages.Count) { $arguments += '-Pages', ($Pages -join ',') }
if ($Dark) { $arguments += '-Dark' }
if ($ShowList) { $arguments += '-ShowList' }
if ($Audit) { $arguments += '-Audit', (Resolve-Path -LiteralPath $Audit).ProviderPath }
$arguments += '-Bin', $bin
& pwsh @arguments | Write-Host
if ($LASTEXITCODE -ne 0) { Write-Host 'settings-pages: FAIL (1)'; exit 1 }
Write-Host "Drawn into $Output"
Write-Host 'settings-pages: PASS'
exit 0
