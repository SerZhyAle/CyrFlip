# Store listing shots: one picture per pillar of POSITIONING.md, in the 13 interface languages, composed onto the
# 1366x768 canvas Partner Center wants (ticket S0058, P5 - the shots outside the settings window).
#
#   .\scripts\store\Capture-ListingShots.ps1 -Plan                        # the matrix and the data check, writes nothing (about 1 s)
#   .\scripts\store\Capture-ListingShots.ps1                              # all five shots, all 13 languages -> publishing\msix\screenshots\listing
#   .\scripts\store\Capture-ListingShots.ps1 -Language de,ar -Shot menu   # just these
#
# The five shots (the file number is the listing order):
#   01-indicator          pillar 1  the layout marker beside the text caret of a real text box   (live app, ONE file for every language)
#   02-menu-<lang>        pillar 2  CyrFlip's own menu over a selection: link, conversion, case, translate, launcher, ..
#   03-translate-<lang>   pillar 2  the translation popup while the answer streams in
#   04-notes-<lang>       pillar 3  quick notes with a note open
#   05-launcher-<lang>    pillar 4  the quick-launch menu the taskbar button drops down
#   hero-<lang>           Slot 1    Microsoft Store search-card hero (1366x768, legible at ~360 px): localized caption
#                                   strip from store-listing-export.csv + real LayoutStyle/LayoutCursor badges + live
#                                   KeyboardLayoutConverter demo + real TextContextMenu captured from the built exe
# The sixth kind of the listing - the settings window in the dark theme - stays with scripts\uitest\Save-StoreScreenshots.ps1
# and the guide shots with scripts\site\capture-guide-locales.ps1; both wait for the release and for S0060, S0062 and S0076.
#
# How each one is made, and what that costs the person running it:
#   * 02-05 are the app's OWN windows and menus, built in this process from the built exe by reflection (the way
#     Test-ClipboardFlip.ps1 reaches ClipboardHandler) over neutral sample data, and drawn with DrawToBitmap. Windows are
#     hosted in a panel and never shown on the desktop; the two menus are shown for an instant at the top left of the
#     screen, because a drop-down cannot be placed anywhere else. Nothing here reads or writes the real settings, the
#     clipboard or the real notes: the notes journal is a temporary file, deleted at the end.
#   * 01 needs the live app: it says where the badge is and how big. The badge is excluded from every screen capture on
#     purpose (WDA_EXCLUDEFROMCAPTURE; PrintWindow answers black), so its picture is drawn in this process by the built
#     exe's own overlay form and blended at LayoutStyle.MarkerOpacity over PrintWindow of a plain text box, cropped to the
#     visible frame. It restarts the tray app, writes EnableCaretOverlay / CaretDotMode for the run and puts every value
#     back, and the tray app is started again at the end. Needs the Russian keyboard installed.
#   * Why not drive the live app for 02-05 too: the chords are injected input, which the hooks ignore by design, and the
#     pipe has no command that opens these windows.
#
# Every picture is checked for being drawn (not blank) before it is written, and a shot that fails is reported and does not
# stop the others. Sample text is neutral (no personal data); still look at every PNG before it is committed.
#
# This is an operator-run, desktop-bound check: it runs at the release, or when the owner names it (CLAUDE.md "Build, run,
# test"). Nothing here is wired into build.ps1, dotnet test or CI.
#
# Exit codes (CHECK-VERDICT): 0 every capture written, 1 a capture failed, 2 could not run (no built exe). The last line
# is "listing-shots: PASS|FAIL (n)|COULD NOT VERIFY (n)".
[CmdletBinding()]
param(
    [string[]]$Language,
    [string[]]$Shot,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath = '',
    [int]$Width = 1366,
    [int]$Height = 768,
    [string]$OutDir = '',
    [switch]$Plan
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
# Not a parameter default: Windows PowerShell 5.1 leaves $PSScriptRoot empty there.
if (-not $OutDir) { $OutDir = Join-Path $repo 'publishing\msix\screenshots\listing' }

# Windows PowerShell, STA: the windows are WinForms, built in this process. A -File argument arrives as one string.
$Language = @($Language | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$Shot = @($Shot | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
foreach ($name in $Shot) {
    if ($name -notin 'indicator', 'menu', 'translate', 'notes', 'launcher', 'hero') { throw "Unknown -Shot '$name'. Known: indicator, menu, translate, notes, launcher, hero." }
}
# -Plan builds no window, so it runs in whatever shell it was typed in. Reflection into CyrFlip_x86.exe needs 32-bit Windows PowerShell 5.1 (STA).
$needsX86Sta = (-not $Plan) -and (($PSVersionTable.PSEdition -eq 'Core') -or [Environment]::Is64BitProcess -or ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA'))
if ($needsX86Sta) {
    $ps32 = Join-Path $env:SystemRoot 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
    # Native Test-Path kept: runs in the x86 relaunch shim before scripts/FileDoCli.ps1 is dot-sourced.
    $psHost = if (Test-Path -LiteralPath $ps32) { $ps32 } else { Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe' }
    $again = @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Configuration', $Configuration,
        '-Width', $Width, '-Height', $Height, '-OutDir', $OutDir)
    if ($Language.Count) { $again += @('-Language', ($Language -join ',')) }
    if ($Shot.Count) { $again += @('-Shot', ($Shot -join ',')) }
    if ($ExePath) { $again += @('-ExePath', $ExePath) }
    if ($Plan) { $again += '-Plan' }
    & $psHost @again
    exit $LASTEXITCODE
}

# ---- The data: the 13 languages and the neutral sample text each shot needs ---------------------------------------------
# Name is the endonym as AppConfig stores it; File is the Partner Center listing code the files are named by. Source is
# what the user "selected" (Russian for everyone but the Russian UI, which gets English), Result the same sentence
# translated into the UI language; both are one short sentence about meeting at a station.
$languages = @(
    @{ File = 'en-us';   Name = 'English';    Rtl = $false; LayoutCode = 'EN'; Klid = '00000409'; Source = 'Встретимся на вокзале в шесть часов.'; Result = "Let's meet at the station at six o'clock." }
    @{ File = 'ru';      Name = 'Русский';    Rtl = $false; LayoutCode = 'RU'; Klid = '00000419'; Source = "Let's meet at the station at six o'clock."; Result = 'Давайте встретимся на вокзале в шесть часов.' }
    @{ File = 'uk';      Name = 'Українська'; Rtl = $false; LayoutCode = 'UK'; Klid = '00000422'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'Зустрінемося на вокзалі о шостій годині.' }
    @{ File = 'de';      Name = 'Deutsch';    Rtl = $false; LayoutCode = 'DE'; Klid = '00000407'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'Treffen wir uns um sechs Uhr am Bahnhof.' }
    @{ File = 'it';      Name = 'Italiano';   Rtl = $false; LayoutCode = 'IT'; Klid = '00000410'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'Ci vediamo alla stazione alle sei.' }
    @{ File = 'es';      Name = 'Español';    Rtl = $false; LayoutCode = 'ES'; Klid = '0000040A'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'Nos vemos en la estación a las seis.' }
    @{ File = 'fr';      Name = 'Français';   Rtl = $false; LayoutCode = 'FR'; Klid = '0000040C'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'Retrouvons-nous à la gare à six heures.' }
    @{ File = 'pt-br';   Name = 'Português';  Rtl = $false; LayoutCode = 'PT'; Klid = '00000416'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'Vamos nos encontrar na estação às seis horas.' }
    @{ File = 'zh-hans'; Name = '中文';        Rtl = $false; LayoutCode = 'ZH'; Klid = '00000804'; Source = 'Встретимся на вокзале в шесть часов.'; Result = '我们六点在车站见面吧。' }
    @{ File = 'hi';      Name = 'हिन्दी';       Rtl = $false; LayoutCode = 'HI'; Klid = '00000439'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'चलो छह बजे स्टेशन पर मिलते हैं।' }
    @{ File = 'bn';      Name = 'বাংলা';       Rtl = $false; LayoutCode = 'BN'; Klid = '00000445'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'চলো ছয়টায় স্টেশনে দেখা করি।' }
    @{ File = 'ar';      Name = 'العربية';     Rtl = $true;  LayoutCode = 'AR'; Klid = '00000401'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'لنلتقِ في المحطة في الساعة السادسة.' }
    @{ File = 'ur';      Name = 'اردو';        Rtl = $true;  LayoutCode = 'UR'; Klid = '00000420'; Source = 'Встретимся на вокзале в шесть часов.'; Result = 'آئیں چھ بجے اسٹیشن پر ملتے ہیں۔' }
)
if ($Language.Count) {
    $languages = @($languages | Where-Object { $Language -contains $_.File -or $Language -contains $_.Name })
    if (-not $languages.Count) { throw "No language matched: $($Language -join ', ')" }
}

# The selection of the menu shot is a link, so the menu shows its "open" item beside the conversions and the translations.
$menuSelection = 'https://example.org/menu'
$sampleLauncher = @('Calculator', 'Notepad', 'Paint', 'Video download (yt-dlp)')
$sampleNotes = @(
    @{ Title = 'ssh';    Body = 'ssh deploy@demo.example.test -p 2222' }
    @{ Title = 'Commit'; Body = 'git commit -m "Fix layout switch"' }
)

# The shot table. Driver is filled below; PerLanguage false means one file for every language.
$allShots = @(
    @{ Id = 'indicator'; Number = '01'; PerLanguage = $false; MaxScale = 2.0; RawCanvas = $false; Driver = $null }
    @{ Id = 'menu';      Number = '02'; PerLanguage = $true;  MaxScale = 2.0; RawCanvas = $false; Driver = $null }
    @{ Id = 'translate'; Number = '03'; PerLanguage = $true;  MaxScale = 1.5; RawCanvas = $false; Driver = $null }
    @{ Id = 'notes';     Number = '04'; PerLanguage = $true;  MaxScale = 1.2; RawCanvas = $false; Driver = $null }
    @{ Id = 'launcher';  Number = '05'; PerLanguage = $true;  MaxScale = 2.0; RawCanvas = $false; Driver = $null }
    @{ Id = 'hero';      Number = '';   PerLanguage = $true;  MaxScale = 1.0; RawCanvas = $true;  Driver = $null }
)
$shots = if ($Shot.Count) { @($allShots | Where-Object { $Shot -contains $_.Id }) } else { $allShots }

function Get-ShotPath($shotRow, $lang) {
    $name = if ($shotRow.Id -eq 'hero') { 'hero-{0}.png' -f $lang.File }
            elseif ($shotRow.PerLanguage) { '{0}-{1}-{2}.png' -f $shotRow.Number, $shotRow.Id, $lang.File }
            else { '{0}-{1}.png' -f $shotRow.Number, $shotRow.Id }
    Join-Path $OutDir $name
}

function Get-Matrix {
    foreach ($row in $shots) {
        $targets = if ($row.PerLanguage) { $languages } else { @($languages | Select-Object -First 1) }
        foreach ($lang in $targets) { [pscustomobject]@{ Shot = $row.Id; Language = $lang.File; File = (Get-ShotPath $row $lang) } }
    }
}

# -Plan: the data is complete and every shot has what it needs. This is the part that costs a second, so it is the part
# that can run between releases.
if ($Plan) {
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($lang in $languages) {
        foreach ($key in 'File', 'Name', 'Source', 'Result') { if ([string]::IsNullOrWhiteSpace($lang[$key])) { $problems.Add("$($lang.File): $key is empty") } }
        if ($lang.Source -eq $lang.Result) { $problems.Add("$($lang.File): the sample result equals its source") }
        if (($lang.File -in 'ar', 'ur') -ne $lang.Rtl) { $problems.Add("$($lang.File): Rtl is wrong") }
    }
    if ((@($languages | ForEach-Object { $_.File } | Select-Object -Unique)).Count -ne $languages.Count) { $problems.Add('a file code is used twice') }
    if (-not $Language.Count -and $languages.Count -ne 13) { $problems.Add("expected 13 languages, found $($languages.Count)") }
    $matrix = @(Get-Matrix)
    if ((@($matrix | Select-Object -ExpandProperty File -Unique)).Count -ne $matrix.Count) { $problems.Add('two captures write one file') }
    $matrix | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
    foreach ($p in $problems) { Write-Host "  PROBLEM: $p" }
    if ($problems.Count) { Write-Output "listing-shots plan: FAIL ($($problems.Count))"; exit 1 }
    Write-Output "listing-shots plan: PASS ($($matrix.Count) captures planned)"
    exit 0
}

# ---- Everything below needs the built exe and a desktop ----------------------------------------------------------------
. (Join-Path $repo 'scripts\FileDoCli.ps1')
Import-Module (Join-Path $repo 'scripts\uitest\CyrFlip.UiTest.psm1') -Force
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Enable-UiTestDpi | Out-Null
[System.Windows.Forms.Application]::EnableVisualStyles()

try { $liveExe = Get-CyrFlipExe -Configuration $Configuration -ExePath $ExePath -Edition legacy }
catch { Write-Host $_.Exception.Message; Write-Output 'listing-shots: COULD NOT VERIFY (1)'; exit 2 }

# A copy of the build output, so loading it never locks the folder the next build writes to. Copies of earlier runs go
# first: a loaded assembly cannot be deleted by the process that holds it, so each run clears the runs before it.
$stagingRoot = Join-Path $repo 'dist\listing-shots-staging'
if ((Test-FileDoPaths -Path @($stagingRoot))[$stagingRoot] -eq 'dir') {
    Get-FileDoList -Path $stagingRoot -Type dir |
        ForEach-Object { Remove-FileDoItem -Path $_.fullPath -Permanent -IgnoreErrors }
}
$staging = Join-Path $repo ('dist\listing-shots-staging\' + [guid]::NewGuid().ToString('N'))
New-FileDoDirectory -Path $staging -Permanent
Copy-FileDoItem -Source (Split-Path $liveExe -Parent) -Destination $staging -Replace -Permanent
$script:App = [Reflection.Assembly]::LoadFrom((Join-Path $staging (Split-Path -Leaf $liveExe)))
$script:Flags = [Reflection.BindingFlags]'Instance,Static,Public,NonPublic'

# ---- Reflection helpers: the app's types are internal, so none of them can be named in a type literal -------------------
function Get-AppType([string] $name) {
    $t = $script:App.GetType('CyrFlip.' + $name, $false)
    if (-not $t) { throw "CyrFlip.$name is not in the built exe." }
    $t
}
# Instance constructors only. With Static among the flags a type that has a static constructor (AppConfig does) answers a
# call with no arguments with AmbiguousMatchException: the class initializer is a second parameterless candidate.
function New-AppObject([string] $typeName, [object[]] $arguments = @()) {
    $constructors = [Reflection.BindingFlags]'Instance,Public,NonPublic'
    [Activator]::CreateInstance((Get-AppType $typeName), $constructors, $null, $arguments, $null)
}
function Select-Method([Type] $type, [string] $name, [int] $count) {
    $m = @($type.GetMethods($script:Flags) | Where-Object { $_.Name -eq $name -and $_.GetParameters().Count -eq $count }) | Select-Object -First 1
    if (-not $m) { throw "$($type.Name).$name with $count parameters was not found." }
    $m
}
function Invoke-AppMember($instance, [string] $name, [object[]] $arguments = @()) {
    (Select-Method $instance.GetType() $name $arguments.Count).Invoke($instance, $arguments)
}
function Invoke-AppStatic([string] $typeName, [string] $name, [object[]] $arguments = @()) {
    (Select-Method (Get-AppType $typeName) $name $arguments.Count).Invoke($null, $arguments)
}
function Set-AppProperty($instance, [string] $name, $value) {
    $p = $instance.GetType().GetProperty($name, $script:Flags)
    if (-not $p) { throw "$($instance.GetType().Name).$name was not found." }
    $p.SetValue($instance, $value)
}
function ConvertTo-AppDelegate([scriptblock] $body, [Type] $delegateType) {
    [System.Management.Automation.LanguagePrimitives]::ConvertTo($body, $delegateType)
}
# The type goes into a variable first: in Windows PowerShell 5.1 ([type]$definition).MakeGenericType($arguments), called on the
# cast expression itself, reaches Type's own method and fails with "Derived classes must provide an implementation".
function Get-GenericType([string] $definition, [Type[]] $arguments) {
    $generic = [type]$definition
    $generic.MakeGenericType($arguments)
}

function Get-UiCode([string] $languageName) {
    $localization = Get-AppType 'Localization'
    $names = @($localization.GetMember('Names', $script:Flags)[0].GetValue($null))
    $codes = @($localization.GetMember('Codes', $script:Flags)[0].GetValue($null))
    $i = [Array]::IndexOf($names, $languageName)
    if ($i -lt 0) { throw "'$languageName' is not one of Localization.Names." }
    $codes[$i]
}
function Get-Translated([string] $languageName, [string] $key) { Invoke-AppStatic 'Localization' 'Translate' @($languageName, $key) }

function New-AppConfig([string] $languageName) {
    $config = New-AppObject 'AppConfig'
    Set-AppProperty $config 'UiLanguage' $languageName
    $config
}

# ---- Drawing helpers ---------------------------------------------------------------------------------------------------
# Same hosting as scripts\help: the form is a child of a panel, shown, and drawn into a bitmap - it never appears on the screen.
# Prepare runs once the form is shown, for what only a shown window can do.
function Save-HostedForm($form, [int] $formWidth, [int] $formHeight, [scriptblock] $prepare = $null) {
    $hostPanel = New-Object System.Windows.Forms.Panel
    $hostPanel.Size = New-Object System.Drawing.Size(2600, 2600)
    [void]$hostPanel.Handle
    try {
        $form.TopLevel = $false
        $form.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
        if ($formWidth -gt 0) { $form.Size = New-Object System.Drawing.Size($formWidth, $formHeight) }
        $hostPanel.Controls.Add($form)
        $form.Show()
        $form.Location = New-Object System.Drawing.Point(0, 0)
        if ($prepare) { & $prepare $form }
        [System.Windows.Forms.Application]::DoEvents()
        [System.Windows.Forms.Application]::DoEvents()
        $bitmap = New-Object System.Drawing.Bitmap($form.Width, $form.Height)
        $form.DrawToBitmap($bitmap, (New-Object System.Drawing.Rectangle(0, 0, $form.Width, $form.Height)))
        $bitmap
    }
    finally { $form.Dispose(); $hostPanel.Dispose() }
}

# A drop-down is a window of its own and the shell keeps it on a screen, so it is shown at the top left for an instant.
function Save-DropDown($menu) {
    $menu.Show((New-Object System.Drawing.Point(40, 40)))
    try {
        [System.Windows.Forms.Application]::DoEvents()
        [System.Threading.Thread]::Sleep(250)
        [System.Windows.Forms.Application]::DoEvents()
        $bitmap = New-Object System.Drawing.Bitmap($menu.Width, $menu.Height)
        $menu.DrawToBitmap($bitmap, (New-Object System.Drawing.Rectangle(0, 0, $menu.Width, $menu.Height)))
        $bitmap
    }
    finally { $menu.Close(); $menu.Dispose() }
}

# A picture that is one flat colour, or two, is a failed capture (PrintWindow and DrawToBitmap answer blank, not an error).
function Assert-Drawn([System.Drawing.Bitmap] $bitmap, [string] $what) {
    $seen = New-Object 'System.Collections.Generic.HashSet[int]'
    $stepX = [Math]::Max(1, [int]($bitmap.Width / 40))
    $stepY = [Math]::Max(1, [int]($bitmap.Height / 40))
    for ($y = 0; $y -lt $bitmap.Height; $y += $stepY) {
        for ($x = 0; $x -lt $bitmap.Width; $x += $stepX) {
            $c = $bitmap.GetPixel($x, $y)
            [void]$seen.Add((($c.R -shr 3) -shl 10) -bor (($c.G -shr 3) -shl 5) -bor ($c.B -shr 3))
        }
    }
    if ($seen.Count -lt 6) { throw "$what came back blank ($($seen.Count) distinct colours in a $($bitmap.Width)x$($bitmap.Height) picture)." }
}

# The subject centred on a dark gradient, scaled up at most MaxScale and down as far as it must. No shadow (translucent
# slabs stack into a black one), only a hairline to seat a light window on the dark ground.
function Write-Canvas([System.Drawing.Bitmap] $subject, [string] $path, [double] $maxScale) {
    $canvas = New-Object System.Drawing.Bitmap($Width, $Height)
    try {
        $g = [System.Drawing.Graphics]::FromImage($canvas)
        try {
            $g.SmoothingMode = 'AntiAlias'
            $g.InterpolationMode = 'HighQualityBicubic'
            $g.PixelOffsetMode = 'HighQuality'
            $rect = New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)
            $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect,
                [System.Drawing.Color]::FromArgb(16, 22, 30), [System.Drawing.Color]::FromArgb(38, 50, 66),
                [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
            $g.FillRectangle($brush, $rect)
            $brush.Dispose()
            $margin = 48
            $scale = [Math]::Min($maxScale, [Math]::Min(($Width - 2 * $margin) / $subject.Width, ($Height - 2 * $margin) / $subject.Height))
            $w = [int]($subject.Width * $scale)
            $h = [int]($subject.Height * $scale)
            $x = [int](($Width - $w) / 2)
            $y = [int](($Height - $h) / 2)
            $g.DrawImage($subject, $x, $y, $w, $h)
            $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(60, 255, 255, 255))
            $g.DrawRectangle($pen, $x - 1, $y - 1, $w + 1, $h + 1)
            $pen.Dispose()
        }
        finally { $g.Dispose() }
        $canvas.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $canvas.Dispose() }
}

# ---- 02: CyrFlip's own menu over a selection --------------------------------------------------------------------------
$noOp = { param($a) }
function Add-SampleLauncher($parent, $menuSurface, [string] $languageName) {
    # One list for both surfaces: the submenu of the text menu and the taskbar button's menu are built by the same code.
    $scenarioType = Get-AppType 'LauncherScenario'
    $list = [Activator]::CreateInstance((Get-GenericType 'System.Collections.Generic.List`1' @($scenarioType)))
    foreach ($name in $sampleLauncher) {
        $scenario = [Activator]::CreateInstance($scenarioType)
        $scenario.Name = $name
        $list.Add($scenario)
    }
    $run = ConvertTo-AppDelegate $noOp (Get-GenericType 'System.Action`1' @($scenarioType))
    $manage = [Action]{ }
    $translate = [Func[string, string]]{ param($key) Get-Translated $script:CurrentLanguage $key }
    $ltm = Get-AppType 'LauncherTrayMenu'
    $rebuild = @($ltm.GetMethods($script:Flags) | Where-Object {
            $_.Name -eq 'Rebuild' -and $_.GetParameters()[0].ParameterType -eq $(if ($parent) { [System.Windows.Forms.ToolStripMenuItem] } else { [System.Windows.Forms.ContextMenuStrip] }) }) |
        Select-Object -First 1
    if (-not $rebuild) { throw 'LauncherTrayMenu.Rebuild for this surface was not found.' }
    $target = if ($parent) { $parent } else { $menuSurface }
    [void]$rebuild.Invoke($null, [object[]]@($target, $list, $run, $manage, $null, $translate))
}

$script:CurrentLanguage = 'English'
$allShots | Where-Object { $_.Id -eq 'menu' } | ForEach-Object {
    $_.Driver = {
        param($lang)
        $script:CurrentLanguage = $lang.Name
        $state = New-AppObject 'TextContextMenuState'
        Set-AppProperty $state 'Selection' ([Enum]::Parse((Get-AppType 'SelectionState'), 'Present'))
        Set-AppProperty $state 'ClipboardHasText' $true
        Set-AppProperty $state 'SelectionLines' 1
        Set-AppProperty $state 'SelectionChars' $menuSelection.Length
        Set-AppProperty $state 'CaseShortcut' 'Ctrl+Shift+F11'
        foreach ($flag in 'ShowLauncher', 'ShowHistory', 'ShowQuickNotes', 'ShowSymbols') { Set-AppProperty $state $flag $true }

        # The "open" item exists only when the selection parses as something openable; a refusal is a failed shot, not a
        # menu without it, because the shot is meant to show it.
        $parse = @((Get-AppType 'LaunchTargets').GetMethods($script:Flags) | Where-Object {
                $_.Name -eq 'TryParse' -and $_.GetParameters().Count -eq 3 -and $_.GetParameters()[2].ParameterType -eq [Func[string, bool]] }) | Select-Object -First 1
        if (-not $parse) { throw 'LaunchTargets.TryParse(string, out LaunchTarget, Func<string,bool>) was not found.' }
        $parsed = [object[]]@($menuSelection, $null, $null)
        if (-not $parse.Invoke($null, $parsed)) { throw "LaunchTarget refused the sample selection $menuSelection." }
        Set-AppProperty $state 'Launch' $parsed[1]

        $rowType = Get-AppType 'TextMenuRow'
        $conversions = $state.GetType().GetProperty('Conversions').GetValue($state)
        $translations = $state.GetType().GetProperty('Translations').GetValue($state)
        $conversions.Add([Activator]::CreateInstance($rowType, [object[]]@('EN ⇄ RU', 'Ctrl+Shift+F12', 'conversion-1', $false)))
        $conversions.Add([Activator]::CreateInstance($rowType, [object[]]@('EN ⇄ UK', 'Alt+Shift+F12', 'conversion-2', $false)))
        foreach ($code in 'en', 'ru') {
            $label = Invoke-AppStatic 'TranslationLanguages' 'Label' @($code, $lang.Name)
            $translations.Add([Activator]::CreateInstance($rowType, [object[]]@($label, '', "translation-$code", $false)))
        }

        $menu = [System.Windows.Forms.ContextMenuStrip]::new()
        if ($lang.Rtl) { $menu.RightToLeft = [System.Windows.Forms.RightToLeft]::Yes }
        $translate = [Func[string, string]]{ param($key) Get-Translated $script:CurrentLanguage $key }
        $editCommand = ConvertTo-AppDelegate $noOp (Get-GenericType 'System.Action`1' @((Get-AppType 'ClipboardHandler+EditCommand')))
        $launchTarget = ConvertTo-AppDelegate $noOp (Get-GenericType 'System.Action`1' @((Get-AppType 'LaunchTarget')))
        $fillLauncher = [Action[System.Windows.Forms.ToolStripMenuItem]]{ param($parent) Add-SampleLauncher $parent $null $script:CurrentLanguage }
        $rebuild = Select-Method (Get-AppType 'TextContextMenu') 'Rebuild' 13
        [void]$rebuild.Invoke($null, [object[]]@($menu, $state, $translate, $editCommand, $launchTarget, [Action[string]]{ param($id) }, [Action]{ },
                [Action[string]]{ param($id) }, [Action]{ }, $fillLauncher, [Action]{ }, [Action]{ }, [Action]{ }))
        Save-DropDown $menu
    }
}

# ---- 03: the translation popup while the answer streams ---------------------------------------------------------------
$allShots | Where-Object { $_.Id -eq 'translate' } | ForEach-Object {
    $_.Driver = {
        param($lang)
        $config = New-AppConfig $lang.Name
        $window = New-AppObject 'TranslationResultWindow' @($config, $lang.Name)
        $status = Get-Translated $lang.Name 'Translating.. (Esc to cancel)'
        Invoke-AppMember $window 'ShowTranslating' @((Get-UiCode $lang.Name), $lang.Source, $status, [IntPtr]::Zero, $false) | Out-Null
        Invoke-AppMember $window 'ShowSourcePanel' @($true) | Out-Null
        # Streaming means part of the sentence is there: the first 60 per cent, the way a model's chunks arrive.
        $part = $lang.Result.Substring(0, [Math]::Max(1, [int]($lang.Result.Length * 0.6)))
        Invoke-AppMember $window 'AppendChunk' @($part) | Out-Null
        Save-HostedForm $window 0 0
    }
}

# ---- 04: quick notes with a note open -----------------------------------------------------------------------------------
$allShots | Where-Object { $_.Id -eq 'notes' } | ForEach-Object {
    $_.Driver = {
        param($lang)
        $journal = Join-Path $env:TEMP ('cyrflip-listing-notes-' + [guid]::NewGuid().ToString('N') + '.log')
        $service = $null
        try {
            $cipher = (Get-AppType 'QuickNotesCipher').GetField('Dpapi', $script:Flags).GetValue($null)
            $store = New-AppObject 'QuickNotesStore' @($journal, $cipher)
            $service = New-AppObject 'QuickNotesService' @($store, $true)
            $kind = [Enum]::Parse((Get-AppType 'QuickNoteKind'), 'Text')
            foreach ($sample in $sampleNotes) {
                $note = Invoke-AppMember $service 'CreateDraft' @($kind)
                Set-AppProperty $note 'Title' $sample.Title
                Set-AppProperty $note 'RawText' $sample.Body
                if (-not (Invoke-AppMember $service 'Commit' @($note))) { throw "The sample note '$($sample.Title)' was not written." }
                [System.Threading.Thread]::Sleep(30)
            }
            $config = New-AppConfig $lang.Name
            $window = New-AppObject 'QuickNotesWindow' @($service, $config, [Action]{ }, [Action]{ }, $null)
            # The open note is the sentence of the language and the link - a fresh note, as the context menu's "save the
            # selection" opens it. Hosted, not shown on the desktop, so the window's own foreground handling stays out of it.
            $text = $lang.Result + "`r`n" + $menuSelection
            Save-HostedForm $window 900 620 { param($shown) Invoke-AppMember $shown 'StartNoteWithText' @($text) | Out-Null }
        }
        finally {
            if ($service) { $service.Dispose() }
            foreach ($file in $journal, ($journal + '.bak'), ($journal + '.tmp')) { Remove-FileDoItem -Path $file -Permanent -IgnoreErrors }
        }
    }
}
# ---- 05: the quick-launch menu of the taskbar button ------------------------------------------------------------------
$allShots | Where-Object { $_.Id -eq 'launcher' } | ForEach-Object {
    $_.Driver = {
        param($lang)
        $script:CurrentLanguage = $lang.Name
        $menu = [System.Windows.Forms.ContextMenuStrip]::new()
        if ($lang.Rtl) { $menu.RightToLeft = [System.Windows.Forms.RightToLeft]::Yes }
        Add-SampleLauncher $null $menu $lang.Name
        Save-DropDown $menu
    }
}

# ---- hero: Slot 1 Store search-card thumbnail (1366x768, legible at ~360 px) -----------------------------------------
$heroListingCsv = Join-Path $repo 'publishing\msix\store-listing-export.csv'
$heroIconPath   = Join-Path $repo 'assets\icon-256.png'

function Get-HeroCaption([string] $fileCode, $pathKinds = $null) {
    $csvKind = if ($pathKinds) { $pathKinds[$heroListingCsv] } else { (Test-FileDoPaths -Path @($heroListingCsv))[$heroListingCsv] }
    if ($csvKind -eq 'none') { throw "Listing source not found for hero caption: $heroListingCsv" }
    $csvRows = Import-Csv -LiteralPath $heroListingCsv
    $descRow = $csvRows | Where-Object Field -eq 'Description'
    $full = [string]$descRow.$fileCode
    if ([string]::IsNullOrWhiteSpace($full)) { throw "Empty Description for '$fileCode' in $heroListingCsv" }
    $firstPara = (($full -replace "`r`n", "`n") -split "`n`n")[0].Trim()
    $m = [regex]::Match($firstPara, '^(.+?(?:[。।۔]|[.!?](?:\s|$)))')
    if ($m.Success) { return $m.Groups[1].Value.Trim() }
    return $firstPara
}

function Get-HeroFontFamily([string] $fileCode) {
    switch ($fileCode) {
        'zh-hans' { return 'Microsoft YaHei UI' }
        'hi'      { return 'Nirmala UI' }
        'bn'      { return 'Nirmala UI' }
        default   { return 'Segoe UI' }
    }
}

function New-RoundPath([float] $x, [float] $y, [float] $w, [float] $h, [float] $r) {
    $d = $r * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseAllFigures()
    $path
}

function Draw-RealLayoutBadge($g, [string] $code, [string] $klid, [float] $x, [float] $y, [float] $w, [float] $h, [bool] $capsFrame, [float] $opacity) {
    $badgeBmp = New-Object System.Drawing.Bitmap([int]$w, [int]$h)
    $bg = [System.Drawing.Graphics]::FromImage($badgeBmp)
    try {
        $bg.SmoothingMode = 'AntiAlias'
        $bg.TextRenderingHint = 'AntiAliasGridFit'
        $rectF = [System.Drawing.RectangleF]::new(0, 0, $w, $h)
        $layoutStyle = Get-AppType 'LayoutStyle'
        $roundMethod = $layoutStyle.GetMethod('RoundedRect', $script:Flags)
        $colorMethod = $layoutStyle.GetMethod('ColorForLayout', $script:Flags)
        $drawMethod  = $layoutStyle.GetMethod('DrawCode', $script:Flags)
        $capsMethod  = $layoutStyle.GetMethod('DrawCapsFrame', $script:Flags)
        $radius = [Math]::Max(6.0, [Math]::Round($h * 0.22))
        $inner = [System.Drawing.RectangleF]::new(1, 1, $w - 2, $h - 2)
        $pill = $roundMethod.Invoke($null, @($inner, [single]$radius))
        try {
            $plate = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(230, 30, 36, 46))
            try { $bg.FillPath($plate, $pill) } finally { $plate.Dispose() }
        }
        finally { $pill.Dispose() }
        $font = [System.Drawing.Font]::new('Segoe UI', [single]([Math]::Max(12, $h * 0.62)), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        try {
            $pad = [single]([Math]::Max(4, $h * 0.14))
            $codeRect = [System.Drawing.RectangleF]::new($pad, $pad * 0.6, $w - $pad * 2, $h - $pad * 1.2)
            [void]$drawMethod.Invoke($null, [object[]]@($bg, $code, $font, $codeRect, $klid))
        }
        finally { $font.Dispose() }
        if ($capsFrame) {
            [void]$capsMethod.Invoke($null, [object[]]@($bg, $inner, [single]$radius, $code, $klid))
            $capsColor = $colorMethod.Invoke($null, [object[]]@($klid, $code))
            $capsPill = $roundMethod.Invoke($null, [object[]]@([System.Drawing.RectangleF]::Inflate($inner, -1.5, -1.5), [single]([Math]::Max(4.0, $radius - 1.5))))
            $capsPen = [System.Drawing.Pen]::new($capsColor, 3.0)
            try { $bg.DrawPath($capsPen, $capsPill) } finally { $capsPen.Dispose(); $capsPill.Dispose() }
        }
        $cm = New-Object System.Drawing.Imaging.ColorMatrix
        $cm.Matrix33 = [single]$opacity
        $ia = New-Object System.Drawing.Imaging.ImageAttributes
        $ia.SetColorMatrix($cm)
        try {
            $dest = New-Object System.Drawing.Rectangle([int]$x, [int]$y, [int]$w, [int]$h)
            $g.DrawImage($badgeBmp, $dest, 0, 0, $badgeBmp.Width, $badgeBmp.Height, [System.Drawing.GraphicsUnit]::Pixel, $ia)
        }
        finally { $ia.Dispose() }
    }
    finally { $bg.Dispose(); $badgeBmp.Dispose() }
}

function Get-HeroConversionSample($lang) {
    $klc = Get-AppType 'KeyboardLayoutConverter'
    $conv = @($klc.GetMethods($script:Flags) | Where-Object { $_.Name -eq 'Convert' -and $_.GetParameters().Count -eq 4 }) | Select-Object -First 1
    if (-not $conv) { throw 'KeyboardLayoutConverter.Convert(4) was not found.' }
    $candidates = switch ($lang.File) {
        'ru' { @(@{ In = 'ghbdtn'; From = '00000409'; To = '00000419' }) }
        'uk' { @(
            @{ In = 'ghbdsn'; From = '00000409'; To = '00000422' }
            @{ In = 'руддщ';  From = '00000419'; To = '00000409' }
        ) }
        default { @(@{ In = 'руддщ'; From = '00000419'; To = '00000409' }) }
    }
    if (-not ('HeroLayoutLoader' -as [type])) {
        Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class HeroLayoutLoader { [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint Flags); [DllImport("user32.dll")] public static extern bool UnloadKeyboardLayout(IntPtr hkl); }'
    }
    foreach ($c in $candidates) {
        $out = [string]$conv.Invoke($null, @($c.In, $c.From, $c.To, $true))
        if ($out -and $out -ne $c.In) { return @{ Input = $c.In; Output = $out; From = $c.From; To = $c.To } }
        if ($c.To -eq '00000422') {
            $conv6 = @($klc.GetMethods($script:Flags) | Where-Object { $_.Name -eq 'Convert' -and $_.GetParameters().Count -eq 6 }) | Select-Object -First 1
            if ($conv6) {
                $ukHkl = [HeroLayoutLoader]::LoadKeyboardLayout('00000422', 0)
                if ($ukHkl -ne [IntPtr]::Zero) {
                    try {
                        $enHkl = [HeroLayoutLoader]::LoadKeyboardLayout('00000409', 0)
                        $resolver = [Func[string, IntPtr]]{ param($klid) if ($klid -eq '00000422') { return $ukHkl } if ($klid -eq '00000409') { return $enHkl } return [IntPtr]::Zero }
                        $out = [string]$conv6.Invoke($null, [object[]]@($c.In, $c.From, $c.To, $true, $false, $resolver))
                        if ($out -and $out -ne $c.In) { return @{ Input = $c.In; Output = $out; From = $c.From; To = $c.To } }
                    }
                    finally {
                        [void][HeroLayoutLoader]::UnloadKeyboardLayout($ukHkl)
                    }
                }
            }
        }
    }
    throw "KeyboardLayoutConverter produced no conversion sample for $($lang.File)."
}

function Get-HeroTextTrimmed($g, [string] $text, $font, [float] $maxWidth) {
    if ($g.MeasureString($text, $font).Width -le $maxWidth) { return $text }
    $cut = $text.Length
    while ($cut -gt 4) {
        $cut--
        $try = $text.Substring(0, $cut).TrimEnd() + '..'
        if ($g.MeasureString($try, $font).Width -le $maxWidth) { return $try }
    }
    return $text
}

$allShots | Where-Object { $_.Id -eq 'hero' } | ForEach-Object {
    $_.Driver = {
        param($lang)
        $heroExists = Test-FileDoPaths -Path @($heroListingCsv, $heroIconPath)
        $caption = Get-HeroCaption $lang.File $heroExists
        $fontName = Get-HeroFontFamily $lang.File
        $sample = Get-HeroConversionSample $lang

        # Capture the real localized TextContextMenu from the built exe.
        $menuShot = $allShots | Where-Object { $_.Id -eq 'menu' } | Select-Object -First 1
        $menuBmp = & $menuShot.Driver $lang
        if ($menuBmp -is [array]) { $menuBmp = $menuBmp | Where-Object { $_ -is [System.Drawing.Bitmap] } | Select-Object -Last 1 }
        if ($menuBmp -isnot [System.Drawing.Bitmap]) { throw "Menu capture failed while building hero/$($lang.File)." }

        try {
            Assert-Drawn $menuBmp "hero-menu/$($lang.File)"
            $canvas = New-Object System.Drawing.Bitmap($Width, $Height)
            $g = [System.Drawing.Graphics]::FromImage($canvas)
            try {
                $g.SmoothingMode = 'AntiAlias'
                $g.InterpolationMode = 'HighQualityBicubic'
                $g.PixelOffsetMode = 'HighQuality'
                $g.TextRenderingHint = 'ClearTypeGridFit'

                # Background
                $fullRect = New-Object System.Drawing.Rectangle(0, 0, $Width, $Height)
                $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush($fullRect,
                    [System.Drawing.Color]::FromArgb(24, 34, 49), [System.Drawing.Color]::FromArgb(14, 20, 30),
                    [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
                $g.FillRectangle($bgBrush, $fullRect)
                $bgBrush.Dispose()

                # Top caption strip derived from store-listing-export.csv (PRODUCT-IDENTITY rule 7)
                $headerH = 122
                $hdrBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(18, 25, 37))
                $g.FillRectangle($hdrBrush, 0, 0, $Width, $headerH)
                $hdrBrush.Dispose()
                $accentPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(77, 163, 255), 3)
                $g.DrawLine($accentPen, 0, $headerH, $Width, $headerH)
                $accentPen.Dispose()

                $iconSz = 74
                $iconX = if ($lang.Rtl) { $Width - 28 - $iconSz } else { 28 }
                if ($heroExists[$heroIconPath] -ne 'none') {
                    $icoImg = [System.Drawing.Image]::FromFile($heroIconPath)
                    try { $g.DrawImage($icoImg, $iconX, 24, $iconSz, $iconSz) } finally { $icoImg.Dispose() }
                }

                $capX = if ($lang.Rtl) { 28 } else { 28 + $iconSz + 24 }
                $capW = $Width - 56 - $iconSz - 24
                $capSf = New-Object System.Drawing.StringFormat
                $capSf.LineAlignment = 'Center'
                $capSf.Alignment = if ($lang.Rtl) { 'Far' } else { 'Near' }
                if ($lang.Rtl) { $capSf.FormatFlags = [System.Drawing.StringFormatFlags]::DirectionRightToLeft }
                $capFontSize = 34
                $capFont = $null
                while ($capFontSize -ge 22) {
                    $tryFont = New-Object System.Drawing.Font($fontName, [single]$capFontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
                    $measured = $g.MeasureString($caption, $tryFont, [int]$capW, $capSf)
                    if ($measured.Height -le 94) { $capFont = $tryFont; break }
                    $tryFont.Dispose()
                    $capFontSize -= 2
                }
                if (-not $capFont) { $capFont = New-Object System.Drawing.Font($fontName, 22, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel) }
                $whiteBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(248, 250, 252))
                try {
                    $capRect = [System.Drawing.RectangleF]::new($capX, 10, $capW, $headerH - 20)
                    $g.DrawString($caption, $capFont, $whiteBr, $capRect, $capSf)
                }
                finally { $whiteBr.Dispose(); $capFont.Dispose(); $capSf.Dispose() }

                # Panel geometry: flip horizontally for RTL so reading flow matches the locale
                $pad = 26
                $gap = 24
                $panelY = $headerH + 22
                $panelH = $Height - $panelY - 24
                $editorW = 796
                $menuBoxW = $Width - ($pad * 2) - $gap - $editorW
                $editorX = if ($lang.Rtl) { $Width - $pad - $editorW } else { $pad }
                $menuBoxX = if ($lang.Rtl) { $pad } else { $pad + $editorW + $gap }

                # Left/Main Card: crisp white editor card (high contrast on dark Store search card)
                $cardPath = New-RoundPath $editorX $panelY $editorW $panelH 16
                try {
                    $cardBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(250, 252, 255))
                    $cardBorder = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(203, 213, 225), 2)
                    try {
                        $g.FillPath($cardBr, $cardPath)
                        $g.DrawPath($cardBorder, $cardPath)
                    }
                    finally { $cardBr.Dispose(); $cardBorder.Dispose() }
                }
                finally { $cardPath.Dispose() }

                # Editor card top bar
                $barH = 48
                $barPath = New-RoundPath $editorX $panelY $editorW ($barH + 14) 16
                try {
                    $barBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(228, 236, 245))
                    try { $g.FillPath($barBr, $barPath) } finally { $barBr.Dispose() }
                }
                finally { $barPath.Dispose() }
                $fixRect = New-Object System.Drawing.Rectangle($editorX, ($panelY + $barH - 12), $editorW, 28)
                $fixBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(250, 252, 255))
                $g.FillRectangle($fixBr, $fixRect)
                $fixBr.Dispose()
                $barLine = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(203, 213, 225), 1.5)
                $g.DrawLine($barLine, $editorX + 1, $panelY + $barH, $editorX + $editorW - 1, $panelY + $barH)
                $barLine.Dispose()

                if ($heroExists[$heroIconPath] -ne 'none') {
                    $miniIcon = [System.Drawing.Image]::FromFile($heroIconPath)
                    try {
                        $mix = if ($lang.Rtl) { $editorX + $editorW - 42 } else { $editorX + 18 }
                        $g.DrawImage($miniIcon, $mix, $panelY + 12, 24, 24)
                    }
                    finally { $miniIcon.Dispose() }
                }
                $chrPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(100, 116, 139), 1.6)
                try {
                    $wcy = $panelY + 24
                    if (-not $lang.Rtl) {
                        $rx = $editorX + $editorW - 30
                        $g.DrawLine($chrPen, $rx - 5, $wcy - 5, $rx + 5, $wcy + 5)
                        $g.DrawLine($chrPen, $rx + 5, $wcy - 5, $rx - 5, $wcy + 5)
                        $g.DrawRectangle($chrPen, $rx - 38, $wcy - 5, 10, 10)
                        $g.DrawLine($chrPen, $rx - 68, $wcy, $rx - 58, $wcy)
                    }
                    else {
                        $lx = $editorX + 30
                        $g.DrawLine($chrPen, $lx - 5, $wcy - 5, $lx + 5, $wcy + 5)
                        $g.DrawLine($chrPen, $lx + 5, $wcy - 5, $lx - 5, $wcy + 5)
                        $g.DrawRectangle($chrPen, $lx + 28, $wcy - 5, 10, 10)
                        $g.DrawLine($chrPen, $lx + 58, $wcy, $lx + 68, $wcy)
                    }
                }
                finally { $chrPen.Dispose() }
                $titleFont = New-Object System.Drawing.Font($fontName, 20, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
                $titleBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(51, 65, 85))
                $titleSf = New-Object System.Drawing.StringFormat
                $titleSf.LineAlignment = 'Center'
                $titleSf.Alignment = 'Center'
                try {
                    $tRect = [System.Drawing.RectangleF]::new($editorX, $panelY, $editorW, $barH)
                    $g.DrawString("CyrFlip - $($lang.Name)", $titleFont, $titleBr, $tRect, $titleSf)
                }
                finally { $titleFont.Dispose(); $titleBr.Dispose(); $titleSf.Dispose() }

                # Zone 1: Live typing line with blinking caret + REAL LayoutStyle badge below-right (no overlap)
                $typeY = $panelY + $barH + 46
                $demoSf = New-Object System.Drawing.StringFormat([System.Drawing.StringFormat]::GenericTypographic)
                if ($lang.Rtl) { $demoSf.FormatFlags = [System.Drawing.StringFormatFlags]::DirectionRightToLeft }
                $maxLineW = $editorW - 108
                $demoFontSize = 30
                $demoFont = $null
                while ($demoFontSize -ge 22) {
                    $tryDemo = New-Object System.Drawing.Font($fontName, [single]$demoFontSize, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
                    if ($g.MeasureString($lang.Result, $tryDemo, 2000, $demoSf).Width -le $maxLineW) { $demoFont = $tryDemo; break }
                    $tryDemo.Dispose()
                    $demoFontSize -= 2
                }
                if (-not $demoFont) { $demoFont = New-Object System.Drawing.Font($fontName, 22, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel) }
                $demoBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(15, 23, 42))
                try {
                    $typed = Get-HeroTextTrimmed $g $lang.Result $demoFont $maxLineW
                    $textSz = $g.MeasureString($typed, $demoFont, 2000, $demoSf)
                    if ($lang.Rtl) {
                        $lineRight = $editorX + $editorW - 42
                        $g.DrawString($typed, $demoFont, $demoBr, $lineRight, $typeY, $demoSf)
                        $caretX = $lineRight - $textSz.Width - 6
                    }
                    else {
                        $textX = $editorX + 42
                        $g.DrawString($typed, $demoFont, $demoBr, $textX, $typeY, $demoSf)
                        $caretX = $textX + $textSz.Width + 6
                    }
                    $caretH = [int][Math]::Ceiling($demoFontSize * 1.45)
                    $caretPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(15, 23, 42), 4)
                    try { $g.DrawLine($caretPen, $caretX, $typeY - 1, $caretX, $typeY + $caretH) } finally { $caretPen.Dispose() }

                    # Real CaretOverlay badge rendered directly by CyrFlip.LayoutStyle diagonally below the caret
                    $badgeW = 128; $badgeH = 74
                    $badgeX = if ($lang.Rtl) { [Math]::Max($editorX + 34, $caretX - $badgeW - 8) } else { [Math]::Min($editorX + $editorW - $badgeW - 34, $caretX - 18) }
                    $badgeY = $typeY + $caretH + 10
                    Draw-RealLayoutBadge $g $lang.LayoutCode $lang.Klid $badgeX $badgeY $badgeW $badgeH $false 0.94

                    # Real LayoutCursor.RenderCaret I-beam+badge placed cleanly on the opposite side as a second real surface
                    $cursorType = Get-AppType 'LayoutCursor'
                    $renderM = @($cursorType.GetMethods($script:Flags) | Where-Object { $_.Name -eq 'RenderCaret' -and $_.GetParameters().Count -eq 6 }) | Select-Object -First 1
                    if ($renderM) {
                        $curArgs = [object[]]@($lang.LayoutCode, $lang.Klid, 62, $false, 0, 0)
                        $curBmp = $renderM.Invoke($null, $curArgs)
                        if ($curBmp -is [System.Drawing.Bitmap]) {
                            try {
                                $curX = if ($lang.Rtl) { $editorX + $editorW - $curBmp.Width - 52 } else { $editorX + 48 }
                                $g.DrawImage($curBmp, $curX, $typeY + $caretH + 4, $curBmp.Width, $curBmp.Height)
                            }
                            finally { $curBmp.Dispose() }
                        }
                    }
                }
                finally { $demoFont.Dispose(); $demoBr.Dispose(); $demoSf.Dispose() }

                # Divider 1
                $div1Y = $panelY + $barH + 226
                $divPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(226, 232, 240), 2)
                $g.DrawLine($divPen, $editorX + 34, $div1Y, $editorX + $editorW - 34, $div1Y)

                # Zone 2: Real wrong-layout text fix computed by CyrFlip.KeyboardLayoutConverter.Convert
                $convY = $div1Y + 42
                $pillH = 104
                $monoFont = New-Object System.Drawing.Font('Consolas', 44, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
                $keyFont = New-Object System.Drawing.Font('Segoe UI', 24, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
                $arrowFont = New-Object System.Drawing.Font('Segoe UI', 36, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
                try {
                    $inSz = $g.MeasureString($sample.Input, $monoFont)
                    $outSz = $g.MeasureString($sample.Output, $monoFont)
                    $keyText = 'Ctrl+Shift+F12'
                    $keySz = $g.MeasureString($keyText, $keyFont)
                    $arrSz = $g.MeasureString([char]0x2192, $arrowFont)

                    $inW = [Math]::Max(160, $inSz.Width + 38)
                    $keyW = $keySz.Width + 28
                    $outW = [Math]::Max(160, $outSz.Width + 38)
                    $totalW = $inW + $arrSz.Width + $keyW + $arrSz.Width + $outW + 24
                    $cx = $editorX + (($editorW - $totalW) / 2)

                    # Wrong-layout pill (red)
                    $inPath = New-RoundPath $cx $convY $inW $pillH 14
                    $inBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(254, 226, 226))
                    $inBd = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(239, 68, 68), 2.5)
                    $inFg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(185, 28, 28))
                    $sfCenter = New-Object System.Drawing.StringFormat
                    $sfCenter.Alignment = 'Center'; $sfCenter.LineAlignment = 'Center'
                    try {
                        $g.FillPath($inBg, $inPath); $g.DrawPath($inBd, $inPath)
                        $g.DrawString($sample.Input, $monoFont, $inFg, [System.Drawing.RectangleF]::new($cx, $convY, $inW, $pillH), $sfCenter)
                    }
                    finally { $inPath.Dispose(); $inBg.Dispose(); $inBd.Dispose(); $inFg.Dispose() }
                    $cx += $inW + 6

                    # Arrow 1
                    $arrBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(71, 85, 105))
                    $g.DrawString([string][char]0x2192, $arrowFont, $arrBr, [System.Drawing.RectangleF]::new($cx, $convY, $arrSz.Width, $pillH), $sfCenter)
                    $cx += $arrSz.Width + 6

                    # Hotkey pill (blue)
                    $kh = 64; $ky = $convY + (($pillH - $kh) / 2)
                    $keyPath = New-RoundPath $cx $ky $keyW $kh 12
                    $keyBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(219, 234, 254))
                    $keyBd = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(59, 130, 246), 2.5)
                    $keyFg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(29, 78, 216))
                    try {
                        $g.FillPath($keyBg, $keyPath); $g.DrawPath($keyBd, $keyPath)
                        $g.DrawString($keyText, $keyFont, $keyFg, [System.Drawing.RectangleF]::new($cx, $ky, $keyW, $kh), $sfCenter)
                    }
                    finally { $keyPath.Dispose(); $keyBg.Dispose(); $keyBd.Dispose(); $keyFg.Dispose() }
                    $cx += $keyW + 6

                    # Arrow 2
                    $g.DrawString([string][char]0x2192, $arrowFont, $arrBr, [System.Drawing.RectangleF]::new($cx, $convY, $arrSz.Width, $pillH), $sfCenter)
                    $arrBr.Dispose()
                    $cx += $arrSz.Width + 6

                    # Fixed pill (green)
                    $outPath = New-RoundPath $cx $convY $outW $pillH 14
                    $outBg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(220, 252, 231))
                    $outBd = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(34, 197, 94), 2.5)
                    $outFg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(21, 128, 61))
                    try {
                        $g.FillPath($outBg, $outPath); $g.DrawPath($outBd, $outPath)
                        $g.DrawString($sample.Output, $monoFont, $outFg, [System.Drawing.RectangleF]::new($cx, $convY, $outW, $pillH), $sfCenter)
                    }
                    finally { $outPath.Dispose(); $outBg.Dispose(); $outBd.Dispose(); $outFg.Dispose(); $sfCenter.Dispose() }
                }
                finally { $monoFont.Dispose(); $keyFont.Dispose(); $arrowFont.Dispose() }

                # Divider 2
                $div2Y = $convY + $pillH + 40
                $g.DrawLine($divPen, $editorX + 34, $div2Y, $editorX + $editorW - 34, $div2Y)
                $divPen.Dispose()

                # Zone 3: Real color-coded layout badges strip (last badge shows real CapsLock frame)
                $rowBadges = New-Object System.Collections.Generic.List[object]
                $rowBadges.Add(@{ Code = $lang.LayoutCode; Klid = $lang.Klid; Caps = $false })
                foreach ($extra in @(@{ Code = 'EN'; Klid = '00000409' }, @{ Code = 'RU'; Klid = '00000419' }, @{ Code = 'UK'; Klid = '00000422' }, @{ Code = 'DE'; Klid = '00000407' })) {
                    if ($rowBadges.Count -ge 4) { break }
                    if (-not ($rowBadges | Where-Object { $_.Code -eq $extra.Code })) {
                        $rowBadges.Add(@{ Code = $extra.Code; Klid = $extra.Klid; Caps = $false })
                    }
                }
                $rowBadges[$rowBadges.Count - 1].Caps = $true
                $bw = 136; $bh = 74; $bgap = 32
                $rowTotalW = ($rowBadges.Count * $bw) + (($rowBadges.Count - 1) * $bgap)
                $bx = $editorX + (($editorW - $rowTotalW) / 2)
                $by = $div2Y + (($panelY + $panelH - $div2Y - $bh) / 2)
                foreach ($b in $rowBadges) {
                    Draw-RealLayoutBadge $g $b.Code $b.Klid $bx $by $bw $bh $b.Caps 0.96
                    $bx += $bw + $bgap
                }

                # Right/Secondary Panel: real localized TextContextMenu from the built exe, scaled cleanly to fill height
                $scale = [Math]::Min($menuBoxW / $menuBmp.Width, $panelH / $menuBmp.Height)
                $mw = [int]($menuBmp.Width * $scale)
                $mh = [int]($menuBmp.Height * $scale)
                $mx = [int]($menuBoxX + (($menuBoxW - $mw) / 2))
                $my = [int]($panelY + (($panelH - $mh) / 2))
                $g.DrawImage($menuBmp, $mx, $my, $mw, $mh)
                $mBorder = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(110, 255, 255, 255), 2)
                try { $g.DrawRectangle($mBorder, $mx - 1, $my - 1, $mw + 1, $mh + 1) } finally { $mBorder.Dispose() }
            }
            finally { $g.Dispose() }
            $canvas
        }
        finally { $menuBmp.Dispose() }
    }
}

# ---- 01: the layout marker beside the caret, on the live app --------------------------------------------------------------
$registryKey = 'HKCU:\Software\CyrFlip'
function Get-Value([string] $name) { (Get-FileDoRegistryValue $registryKey $name) }
function Set-Value([string] $name, $value, [string] $type) {
    if ($null -eq $value) { Remove-ItemProperty $registryKey -Name $name -ErrorAction SilentlyContinue; return }
    New-ItemProperty $registryKey -Name $name -Value $value -PropertyType $type -Force | Out-Null
}

# The badge as the overlay paints it: its own form, never shown, drawn with WM_PRINT and clipped to the rounded window
# region, which DrawToBitmap ignores.
function New-CaretBadgeBitmap([string] $code, [string] $klid, [int] $baseSize, [int] $dpi) {
    $form = New-AppObject 'CaretOverlay+OverlayForm' @($baseSize, $false)
    try {
        Invoke-AppMember $form 'ApplyDpi' @($dpi) | Out-Null
        Invoke-AppMember $form 'SetCode' @($code, $klid, $false) | Out-Null
        $height = [int]$form.GetType().GetProperty('BadgeHeight', $script:Flags).GetValue($form)
        $flat = New-Object System.Drawing.Bitmap($form.Width, $form.Height)
        $badge = New-Object System.Drawing.Bitmap($form.Width, $form.Height)
        try {
            $form.DrawToBitmap($flat, (New-Object System.Drawing.Rectangle(0, 0, $flat.Width, $flat.Height)))
            $path = New-RoundPath 0 0 $flat.Width $flat.Height ([Math]::Max(3, [Math]::Floor($height / 4)))
            $g = [System.Drawing.Graphics]::FromImage($badge)
            try {
                $g.SetClip($path)
                $g.DrawImage($flat, 0, 0, $flat.Width, $flat.Height)
            }
            finally { $g.Dispose(); $path.Dispose() }
        }
        finally { $flat.Dispose() }
        $badge
    }
    finally { $form.Dispose() }
}

# The window as the eye sees it: GetWindowRect (and so PrintWindow) includes the invisible resize borders, which come back black.
function Get-VisibleFrame([IntPtr] $handle) {
    if (-not ('CyrFlipShots.Dwm' -as [type])) {
        Add-Type -Namespace CyrFlipShots -Name Dwm -MemberDefinition '[DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, int[] rect, int size);'
    }
    $edges = New-Object int[] 4
    $hr = [CyrFlipShots.Dwm]::DwmGetWindowAttribute($handle, 9, $edges, 16)   # DWMWA_EXTENDED_FRAME_BOUNDS
    if ($hr -ne 0) { throw ('DwmGetWindowAttribute failed (0x{0:X8}).' -f $hr) }
    [System.Drawing.Rectangle]::FromLTRB($edges[0], $edges[1], $edges[2], $edges[3])
}

$allShots | Where-Object { $_.Id -eq 'indicator' } | ForEach-Object {
    $_.Driver = {
        param($lang)
        $wasRunning = Test-CyrFlipRunning
        $saved = @{ EnableCaretOverlay = (Get-Value 'EnableCaretOverlay'); CaretDotMode = (Get-Value 'CaretDotMode') }
        $profileState = Enter-CyrFlipSettingsProfile
        $target = $null
        $temp = Join-Path $env:TEMP ('cyrflip-indicator-' + [guid]::NewGuid().ToString('N'))
        try {
            Stop-CyrFlipApp
            Set-Value 'EnableCaretOverlay' 1 'DWord'
            Set-Value 'CaretDotMode' 0 'DWord'
            Start-CyrFlipApp -ExePath $liveExe -Fresh | Out-Null

            $russian = @(Get-InstalledLayouts | Where-Object { ($_.Hkl.ToInt64() -band 0xFFFF) -eq 0x0419 }) | Select-Object -First 1
            if (-not $russian) { throw 'The Russian keyboard is not installed: the marker would have no second layout to show.' }
            $target = Start-TargetWindow -Title 'Notes'
            [System.Windows.Forms.SendKeys]::SendWait('Meet me at the station at six')
            [void][CyrFlipUi]::SwitchLayout($target.Handle, $russian.Hkl)
            Start-Sleep -Milliseconds 2500                      # desktop UI settle delay, stays native

            $badge = @(Get-AppWindows | Where-Object { $_.Width -ge 6 -and $_.Width -le 160 -and $_.Height -ge 6 -and $_.Height -le 100 }) | Select-Object -First 1
            if (-not $badge) { throw 'The caret badge window was not found (the overlay is off, or the caret of the text box was not located).' }

            $window = Save-WindowShot -Handle $target.Handle -Path ($temp + '-window.png')
            $windowRect = New-Object CyrFlipUi+RECT
            $badgeRect = New-Object CyrFlipUi+RECT
            [void][CyrFlipUi]::GetWindowRect($target.Handle, [ref]$windowRect)
            [void][CyrFlipUi]::GetWindowRect($badge.Handle, [ref]$badgeRect)

            $opacity = 0.6
            try {
                $field = (Get-AppType 'LayoutStyle').GetField('MarkerOpacity', $script:Flags)
                $opacity = if ($field.IsLiteral) { [double]$field.GetRawConstantValue() } else { [double]$field.GetValue($null) }
            }
            catch { }

            $monitor = Invoke-AppStatic 'MarkerSize' 'MonitorAt' @($badgeRect.Left, $badgeRect.Top)
            $dpi = Invoke-AppStatic 'MarkerSize' 'MonitorDpi' @($monitor)
            $frame = Get-VisibleFrame $target.Handle
            $badgeImage = New-CaretBadgeBitmap 'RU' '00000419' ([int](Get-Value 'CursorSize')) $dpi
            $windowImage = $null
            try {
                # A size that differs from the live window means this is not the badge the app is showing.
                if ($badgeImage.Width -ne ($badgeRect.Right - $badgeRect.Left) -or $badgeImage.Height -ne ($badgeRect.Bottom - $badgeRect.Top)) {
                    throw "The drawn badge is $($badgeImage.Width)x$($badgeImage.Height), the live one $($badgeRect.Right - $badgeRect.Left)x$($badgeRect.Bottom - $badgeRect.Top)."
                }
                $windowImage = [System.Drawing.Image]::FromFile($window.Path)
                $composed = New-Object System.Drawing.Bitmap($frame.Width, $frame.Height)
                $g = [System.Drawing.Graphics]::FromImage($composed)
                try {
                    $g.DrawImage($windowImage, ($windowRect.Left - $frame.Left), ($windowRect.Top - $frame.Top), $windowImage.Width, $windowImage.Height)
                    $matrix = New-Object System.Drawing.Imaging.ColorMatrix
                    $matrix.Matrix33 = [single]$opacity
                    $attributes = New-Object System.Drawing.Imaging.ImageAttributes
                    $attributes.SetColorMatrix($matrix)
                    $destination = New-Object System.Drawing.Rectangle(($badgeRect.Left - $frame.Left), ($badgeRect.Top - $frame.Top), $badgeImage.Width, $badgeImage.Height)
                    $g.DrawImage($badgeImage, $destination, 0, 0, $badgeImage.Width, $badgeImage.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributes)
                }
                finally { $g.Dispose() }
                $composed
            }
            finally { if ($windowImage) { $windowImage.Dispose() }; $badgeImage.Dispose() }
        }
        finally {
            if ($target) { try { Stop-FileDoProcess -Id $target.Process.Id -Name $target.Process.ProcessName } catch { } }
            Stop-CyrFlipApp
            if (Test-FileDoRegistryKey $registryKey) {
                Set-Value 'EnableCaretOverlay' $saved.EnableCaretOverlay 'DWord'
                Set-Value 'CaretDotMode' $saved.CaretDotMode 'DWord'
            }
            Exit-CyrFlipSettingsProfile $profileState
            foreach ($file in ($temp + '-window.png'), ($temp + '-badge.png')) { Remove-FileDoItem -Path $file -Permanent -IgnoreErrors }
            if ($wasRunning) { Start-CyrFlipApp -ExePath $liveExe | Out-Null }    # leave the tray app as we found it
        }
    }
}

# ---- Run ---------------------------------------------------------------------------------------------------------------
New-FileDoDirectory -Path $OutDir -Permanent
$results = New-Object System.Collections.Generic.List[object]
try {
    foreach ($row in $shots) {
        $targets = if ($row.PerLanguage) { $languages } else { @($languages | Select-Object -First 1) }
        foreach ($lang in $targets) {
            $path = Get-ShotPath $row $lang
            $subject = $null
            try {
                $subject = & $row.Driver $lang
                if ($subject -is [array]) { $subject = $subject | Where-Object { $_ -is [System.Drawing.Bitmap] } | Select-Object -Last 1 }
                if ($subject -isnot [System.Drawing.Bitmap]) { throw 'The driver returned no picture.' }
                Assert-Drawn $subject ("$($row.Id)/$($lang.File)")
                if ($row.RawCanvas) { $subject.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
                else { Write-Canvas $subject $path $row.MaxScale }
                $results.Add([pscustomobject]@{ Shot = $row.Id; Language = $lang.File; Subject = "$($subject.Width)x$($subject.Height)"; Result = 'ok'; File = (Split-Path $path -Leaf) })
                Write-Host ('  {0,-10} {1,-8} ok  {2}x{3}' -f $row.Id, $lang.File, $subject.Width, $subject.Height)
            }
            catch {
                $at = if ($_.InvocationInfo) { " (line $($_.InvocationInfo.ScriptLineNumber))" } else { '' }
                $results.Add([pscustomobject]@{ Shot = $row.Id; Language = $lang.File; Subject = ''; Result = 'FAILED: ' + $_.Exception.Message + $at; File = '' })
                Write-Host ('  {0,-10} {1,-8} FAILED  {2}{3}' -f $row.Id, $lang.File, $_.Exception.Message, $at)
            }
            finally { if ($subject -is [System.Drawing.Bitmap]) { $subject.Dispose() } }
        }
    }
}
finally {
    Remove-FileDoItem -Path $staging -Permanent -IgnoreErrors
}

$results | Format-Table -AutoSize | Out-String -Width 220 | Write-Host
$failed = @($results | Where-Object { $_.Result -ne 'ok' }).Count
Write-Host "Written to $OutDir - look at every PNG for personal data before it is committed."
if ($failed) { Write-Output "listing-shots: FAIL ($failed)"; exit 1 }
Write-Output "listing-shots: PASS ($($results.Count))"
exit 0
