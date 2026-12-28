<#
.SYNOPSIS
    Fast source-scan check enforcing KIT_API / Sza.UiKit rules W2, W3, and W8 over C# UI
    declarations in src/CyrFlip.Modern/Ui (ticket CYRFLP-0164).

.DESCRIPTION
    Scans every .cs and .xaml file under src/CyrFlip.Modern/Ui (excluding bin/ and obj/)
    against the unified UI standard rules:
      W2-control          raw WPF control construction (Button, TextBox, CheckBox, etc.)
      W2-template         ControlTemplate, DataTemplate, ItemsPanelTemplate, FrameworkElementFactory,
                          or inline Style / Trigger construction
      W2-kit-style        direct string references to kit/dialog styles ("Kit.*", "Dialog.*")
      W2-custom           CustomSetting, CustomValueSetting, or CustomPage outside allow-list
      W2-extra-view       ExtraViewFactory hand-written dialog view
      W2-window-subclass  subclassing KitWindow or WPF Window
      W2-xaml             private .xaml files under UI declaration folders
      W3-colour           colour literals (Color.FromArgb/FromRgb/FromScRgb, Colors.*, Brushes.*,
                          SystemColors.*, SolidColorBrush, ColorConverter, BrushConverter, hex "#...")
      W3-size             non-zero numeric Thickness, CornerRadius, pixel GridLength, Width/Height/FontSize,
                          or Min/Max Width/Height outside declarative WindowSpec / ListColumn initializers
      W3-font             hardcoded FontFamily or FontWeight overrides
      W8-winforms         WinForms controls, Form/UserControl/Control subclasses, ElementHost,
                          WindowsFormsHost, MessageBox.Show, or TaskDialog.ShowDialog

.NOTES
    Exit codes (CHECK-VERDICT):
      0 - PASS
      1 - FAIL
      2 - COULD NOT VERIFY (missing allow-list, missing UI folder, or zero files scanned)
#>
[CmdletBinding()]
param(
    [string]$Root = '',
    [string]$AllowList = '',
    [switch]$ShowAllowed,
    [int]$Limit = 60
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$ScriptDir = $PSScriptRoot
if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $ScriptDir) }
$Root = [IO.Path]::GetFullPath($Root)
if (-not $AllowList) { $AllowList = Join-Path $ScriptDir 'ui-standard-allow.jsonl' }

Import-Module (Join-Path $ScriptDir 'CheckVerdict.psm1') -Force
Set-CheckSubject 'ui-standard'

$uiDir = Join-Path $Root 'src\CyrFlip.Modern\Ui'
$guardPaths = Test-FileDoPaths -Path @($AllowList, $uiDir)
if ($guardPaths[$AllowList] -ne 'file') {
    Add-CheckFinding -Severity notverified -Name 'missing-allow-list' -Reason "Allow-list not found: $AllowList"
    Complete-Check
}

$validRules = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($r in @(
    'W2-control', 'W2-template', 'W2-kit-style', 'W2-custom', 'W2-extra-view',
    'W2-window-subclass', 'W2-xaml', 'W3-colour', 'W3-size', 'W3-font', 'W8-winforms'
)) { [void]$validRules.Add($r) }

# --- Load and validate allow-list -------------------------------------------------------------
$allowByKey = @{}
$allowAll = [Collections.Generic.List[object]]::new()
$seenAllow = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$lineNo = 0
foreach ($raw in (Read-FileDoFiles -Path @($AllowList) -As Lines)[$AllowList]) {
    $lineNo++
    $trimmed = $raw.Trim()
    if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }
    try { $rec = $trimmed | ConvertFrom-Json } catch {
        Add-CheckFinding -Severity fail -Name "allow-json-$lineNo" -Reason "Allow-list line ${lineNo}: invalid JSON"
        continue
    }
    $missing = $false
    foreach ($field in 'path', 'rule', 'finding', 'ticket', 'pattern', 'reason') {
        $p = $rec.PSObject.Properties[$field]
        if (-not $p -or [string]::IsNullOrWhiteSpace([string]$p.Value)) {
            Add-CheckFinding -Severity fail -Name "allow-field-$lineNo-$field" -Reason "Allow-list line ${lineNo}: missing or empty '$field'"
            $missing = $true
        }
    }
    if ($missing) { continue }

    $relPath = ([string]$rec.path).Trim()
    $rule = ([string]$rec.rule).Trim()
    $finding = ([string]$rec.finding).Trim()
    $ticket = ([string]$rec.ticket).Trim()
    $pat = ([string]$rec.pattern)
    $reason = ([string]$rec.reason).Trim()

    if ($relPath -match '[*?\[\]\\]|^/|(^|/)\.\.(/|$)|:') {
        Add-CheckFinding -Severity fail -Name "allow-path-$lineNo" -Reason "Allow-list line ${lineNo}: path '$relPath' must be an exact repo-relative forward-slash path"
        continue
    }
    if (-not $validRules.Contains($rule)) {
        Add-CheckFinding -Severity fail -Name "allow-rule-$lineNo" -Reason "Allow-list line ${lineNo}: unknown rule '$rule'"
        continue
    }
    if ($ticket -notmatch '^(?:CYRFLP-\d{4}|S\d{4})$') {
        Add-CheckFinding -Severity fail -Name "allow-ticket-$lineNo" -Reason "Allow-list line ${lineNo}: ticket '$ticket' must match CYRFLP-#### or S####"
        continue
    }
    if ($pat -match '^(\.\*|\.\+|\.)$') {
        Add-CheckFinding -Severity fail -Name "allow-pattern-$lineNo" -Reason "Allow-list line ${lineNo}: pattern '$pat' is too broad"
        continue
    }
    try {
        $rx = [regex]::new($pat, 'IgnoreCase')
    } catch {
        Add-CheckFinding -Severity fail -Name "allow-regex-$lineNo" -Reason "Allow-list line ${lineNo}: invalid regex"
        continue
    }

    $dedupeKey = "$($relPath.ToLowerInvariant())|$rule|$pat"
    if (-not $seenAllow.Add($dedupeKey)) {
        Add-CheckFinding -Severity fail -Name "allow-dup-$lineNo" -Reason "Allow-list line ${lineNo}: duplicate entry for '$relPath' ($rule)"
        continue
    }

    $entry = [pscustomobject]@{
        Line    = $lineNo
        Path    = $relPath
        Rule    = $rule
        Finding = $finding
        Ticket  = $ticket
        Pattern = $pat
        Rx      = $rx
        Reason  = $reason
        Hits    = 0
    }
    $allowAll.Add($entry)
    $mapKey = "$($relPath.ToLowerInvariant())|$rule"
    if (-not $allowByKey.ContainsKey($mapKey)) {
        $allowByKey[$mapKey] = [Collections.Generic.List[object]]::new()
    }
    $allowByKey[$mapKey].Add($entry)
}

function Test-Allowed([string]$relPath, [string]$rule, [string]$targetLine) {
    $mapKey = "$($relPath.ToLowerInvariant())|$rule"
    if (-not $allowByKey.ContainsKey($mapKey)) { return $null }
    foreach ($entry in $allowByKey[$mapKey]) {
        if ($entry.Rx.IsMatch($targetLine)) {
            $entry.Hits++
            return $entry
        }
    }
    return $null
}

# --- Enumerate target files -------------------------------------------------------------------
if ($guardPaths[$uiDir] -ne 'dir') {
    Add-CheckFinding -Severity notverified -Name 'missing-ui-dir' -Reason 'src/CyrFlip.Modern/Ui does not exist'
    Complete-Check
}

$rootPrefixLen = $Root.TrimEnd('\', '/').Length + 1
$csFiles = [Collections.Generic.List[object]]::new()
$xamlFiles = [Collections.Generic.List[string]]::new()

foreach ($entry in @(Get-FileDoList -Path $uiDir -Type file -Recurse -Force)) {
    $f = $entry.fullPath
    $rel = $f.Substring($rootPrefixLen).Replace('\', '/')
    if ($rel -match '(?i)(^|/)(bin|obj)/') { continue }
    $ext = [IO.Path]::GetExtension($f)
    if ($ext -ieq '.cs') {
        $csFiles.Add([pscustomobject]@{ Full = $f; Rel = $rel })
    } elseif ($ext -ieq '.xaml') {
        $xamlFiles.Add($rel)
    }
}

if ($csFiles.Count -eq 0 -and $xamlFiles.Count -eq 0) {
    Add-CheckFinding -Severity notverified -Name 'no-ui-files' -Reason 'No .cs or .xaml files found under src/CyrFlip.Modern/Ui'
    Complete-Check
}

$csFiles = @($csFiles | Sort-Object Rel)
$xamlFiles = @($xamlFiles | Sort-Object)

$allowedHits = [Collections.Generic.List[string]]::new()
function Record-Hit([string]$rule, [string]$rel, [int]$ln, [string]$detail, [string]$rawLine) {
    $matched = Test-Allowed $rel $rule $rawLine
    if ($null -ne $matched) {
        if ($ShowAllowed) {
            $allowedHits.Add("  ALLOW [$rule/$($matched.Finding)/$($matched.Ticket)] ${rel}:${ln}: $detail")
        }
        return
    }
    Add-CheckFinding -Severity fail -Name "${rule}:${rel}:${ln}" -Reason "${rel}:${ln}: $detail"
}

# --- W2-xaml: no private XAML under UI folders ------------------------------------------------
foreach ($rel in $xamlFiles) {
    Record-Hit 'W2-xaml' $rel 1 'private XAML file is forbidden under src/CyrFlip.Modern/Ui (XAML belongs in Sza.UiKit)' $rel
}

# --- Compiled regexes for C# scanning ---------------------------------------------------------
$rxStripStr = [regex]::new('"(?:\\.|[^"\\])*"')
$rxLiteralHint = [regex]::new('"(?:Kit|Dialog)\.|"#[0-9A-Fa-f]{3}')
$rxBraces = [regex]::new('[{}]')

$rxW2Control = [regex]::new(
    '\bnew\s+(?:System\.Windows\.Controls\.(?:Primitives\.)?)?(?:Button|ToggleButton|RepeatButton|CheckBox|RadioButton|TextBox|PasswordBox|RichTextBox|ComboBox|ListBox|ListView|DataGrid|TreeView|TabControl|TabItem|Slider|ProgressBar|Expander|GroupBox|Menu|MenuItem|ContextMenu|ToolBar|StatusBar|ScrollViewer|ScrollBar|Label|Calendar|DatePicker|ToolTip|Image|TextBlock|Border|Separator)\b'
)
$rxW2Template = [regex]::new(
    '\b(?:ControlTemplate|DataTemplate|ItemsPanelTemplate|FrameworkElementFactory)\b|\bnew\s+(?:System\.Windows\.)?(?:Style|Trigger|DataTrigger|MultiTrigger|MultiDataTrigger)\b'
)
$rxW2KitStyle = [regex]::new('"(?:Kit|Dialog)\.[A-Za-z0-9_.]+"')
$rxW2Custom = [regex]::new(
    '\bnew\s+(?:Sza\.UiKit\.Model\.)?(?:CustomSetting|CustomValueSetting|CustomPage)\b'
)
$rxW2ExtraView = [regex]::new('\bExtraViewFactory\b')
$rxW2WinSub = [regex]::new(
    '\bclass\s+\w+\s*:\s*(?:(?:Sza\.UiKit\.Shell\.)?KitWindow|(?:System\.Windows\.)?Window)\b'
)
$rxW3ColourCode = [regex]::new(
    '\b(?:Colors\.|Brushes\.|SystemColors\.|(?:System\.Windows\.Media\.)?Color\.From(?:Argb|Rgb|ScRgb)|(?:System\.Drawing\.)?Color\.FromArgb|System\.Drawing\.Color\.[A-Za-z]|ColorConverter|BrushConverter)\b|\bnew\s+(?:System\.Windows\.Media\.)?SolidColorBrush\b'
)
$rxW3ColourHex = [regex]::new(
    '"#(?:[0-9A-Fa-f]{3}|[0-9A-Fa-f]{4}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})"'
)
$rxNonZeroNum = [regex]::new('(?<![A-Za-z0-9_.])(?:[1-9]\d*(?:\.\d+)?|0\.\d*[1-9])(?![A-Za-z0-9_])')
$rxW3ThickCorner = [regex]::new(
    '\bnew\s+(?:System\.Windows\.)?(?:Thickness|CornerRadius)\s*\(([^)]*)\)'
)
$rxW3GridLength = [regex]::new(
    '\bnew\s+(?:System\.Windows\.)?GridLength\s*\(([^)]*)\)'
)
$rxW3DirectDim = [regex]::new(
    '\.(?:Width|Height|FontSize)\s*=\s*(?:Math\.Round\(\s*)?(?:[1-9]\d*(?:\.\d+)?|0\.\d*[1-9])'
)
$rxW3MinMaxDim = [regex]::new(
    '\.(?:MinWidth|MaxWidth|MinHeight|MaxHeight)\s*=\s*(?:Math\.Round\(\s*)?(?:[1-9]\d*(?:\.\d+)?|0\.\d*[1-9])'
)
$rxModelDecl = [regex]::new(
    '\bnew\s+(?:Sza\.UiKit\.Model\.)?(?:WindowSpec|ListColumn\b)'
)
$rxW3Font = [regex]::new(
    '\.(?:FontFamily|FontWeight)\s*=|\bnew\s+(?:System\.Windows\.Media\.)?FontFamily\b'
)
$rxW8WinForms = [regex]::new(
    '\bnew\s+(?:System\.Windows\.Forms\.)?(?:Form|UserControl|Panel|TableLayoutPanel|FlowLayoutPanel|SplitContainer|GroupBox|TabControl|TabPage|LinkLabel|MaskedTextBox|CheckedListBox|NumericUpDown|TrackBar|PictureBox|MenuStrip|ContextMenuStrip|ToolStrip|StatusStrip|NotifyIcon|WebBrowser|MonthCalendar|HScrollBar|VScrollBar|PropertyGrid|ErrorProvider|Splitter|TaskDialogPage)\b|\bnew\s+System\.Windows\.Forms\.(?:Button|CheckBox|RadioButton|Label|TextBox|RichTextBox|ComboBox|ListBox|ListView|TreeView|DataGridView|ProgressBar|ToolTip|DateTimePicker|Control)\b|\bclass\s+\w+\s*:\s*(?:System\.Windows\.Forms\.)?(?:Form|UserControl|Control)\b|\b(?:ElementHost|WindowsFormsHost|MessageBox\.Show|TaskDialog\.ShowDialog)\b'
)

$preFilterRx = [regex]::new(
    '(?:' +
        $rxW2Control.ToString() + '|' +
        $rxW2Template.ToString() + '|' +
        $rxW2KitStyle.ToString() + '|' +
        $rxW2Custom.ToString() + '|' +
        $rxW2ExtraView.ToString() + '|' +
        $rxW2WinSub.ToString() + '|' +
        $rxW3ColourCode.ToString() + '|' +
        $rxW3ColourHex.ToString() + '|' +
        $rxW3ThickCorner.ToString() + '|' +
        $rxW3GridLength.ToString() + '|' +
        $rxW3DirectDim.ToString() + '|' +
        $rxW3MinMaxDim.ToString() + '|' +
        $rxW3Font.ToString() + '|' +
        $rxW8WinForms.ToString() +
    ')',
    'Multiline'
)

function Strip-CsComments([string]$source) {
    $sb = [Text.StringBuilder]::new($source.Length)
    $i = 0
    $n = $source.Length
    $inLine = $false
    $inBlock = $false
    $inStr = $false
    $inVerbatim = $false
    while ($i -lt $n) {
        $ch = $source[$i]
        if ($inLine) {
            if ($ch -eq "`n") { $inLine = $false; [void]$sb.Append($ch) }
            elseif ($ch -eq "`r") { [void]$sb.Append($ch) }
            else { [void]$sb.Append(' ') }
            $i++
            continue
        }
        if ($inBlock) {
            if ($ch -eq '*' -and $i + 1 -lt $n -and $source[$i + 1] -eq '/') {
                $inBlock = $false
                [void]$sb.Append('  ')
                $i += 2
            } elseif ($ch -eq "`r" -or $ch -eq "`n") {
                [void]$sb.Append($ch)
                $i++
            } else {
                [void]$sb.Append(' ')
                $i++
            }
            continue
        }
        if ($inVerbatim) {
            [void]$sb.Append($ch)
            if ($ch -eq '"') {
                if ($i + 1 -lt $n -and $source[$i + 1] -eq '"') {
                    [void]$sb.Append('"')
                    $i += 2
                    continue
                }
                $inVerbatim = $false
            }
            $i++
            continue
        }
        if ($inStr) {
            [void]$sb.Append($ch)
            if ($ch -eq '\' -and $i + 1 -lt $n) {
                [void]$sb.Append($source[$i + 1])
                $i += 2
                continue
            }
            if ($ch -eq '"') { $inStr = $false }
            $i++
            continue
        }
        if ($ch -eq '@' -and $i + 1 -lt $n -and $source[$i + 1] -eq '"') {
            $inVerbatim = $true
            [void]$sb.Append('@"')
            $i += 2
            continue
        }
        if ($ch -eq '"') {
            $inStr = $true
            [void]$sb.Append($ch)
            $i++
            continue
        }
        if ($ch -eq '/' -and $i + 1 -lt $n -and $source[$i + 1] -eq '/') {
            $inLine = $true
            [void]$sb.Append('  ')
            $i += 2
            continue
        }
        if ($ch -eq '/' -and $i + 1 -lt $n -and $source[$i + 1] -eq '*') {
            $inBlock = $true
            [void]$sb.Append('  ')
            $i += 2
            continue
        }
        [void]$sb.Append($ch)
        $i++
    }
    return $sb.ToString()
}

# --- Scan C# files ----------------------------------------------------------------------------
$csTexts = if ($csFiles.Count -gt 0) { Read-FileDoFiles -Path @($csFiles | ForEach-Object { $_.Full }) -As Text } else { @{} }
foreach ($item in $csFiles) {
    $rawText = $csTexts[$item.Full]
    $cleanText = Strip-CsComments $rawText
    if (-not $preFilterRx.IsMatch($cleanText)) { continue }

    $rawLines = $rawText -split "`r?`n"
    $cleanLines = $cleanText -split "`r?`n"
    $rel = $item.Rel
    $trackBraces = $rxW3MinMaxDim.IsMatch($cleanText)
    $braceStack = $null
    if ($trackBraces) { $braceStack = [Collections.Generic.Stack[bool]]::new() }
    $pendingModelBrace = $false

    for ($idx = 0; $idx -lt $cleanLines.Length; $idx++) {
        $activeLine = $cleanLines[$idx]
        $rawLine = if ($idx -lt $rawLines.Length) { $rawLines[$idx] } else { $activeLine }
        if ([string]::IsNullOrWhiteSpace($activeLine)) { continue }

        $code = if ($activeLine.IndexOf('"') -ge 0) { $rxStripStr.Replace($activeLine, '""') } else { $activeLine }
        if ([string]::IsNullOrWhiteSpace($code)) { continue }
        $ln = $idx + 1

        $hasModelDecl = $false
        $inModelThisLine = $false
        if ($trackBraces) {
            $hasModelDecl = $rxModelDecl.IsMatch($code)
            $inModelThisLine = $hasModelDecl -or ($braceStack.Count -gt 0 -and $braceStack.Peek())
        }

        if ($preFilterRx.IsMatch($activeLine)) {
            $hasLiteral = $activeLine.IndexOf('"') -ge 0 -and $rxLiteralHint.IsMatch($activeLine)

            $m = $rxW2Control.Match($code)
            if ($m.Success) {
                Record-Hit 'W2-control' $rel $ln "raw WPF control '$($m.Value.Trim())'" $rawLine
            }
            $m = $rxW2Template.Match($code)
            if ($m.Success) {
                Record-Hit 'W2-template' $rel $ln "inline template or style '$($m.Value.Trim())'" $rawLine
            }
            if ($hasLiteral) {
                $m = $rxW2KitStyle.Match($activeLine)
                if ($m.Success) {
                    Record-Hit 'W2-kit-style' $rel $ln "direct kit/dialog style reference $($m.Value)" $rawLine
                }
            }
            $m = $rxW2Custom.Match($code)
            if ($m.Success) {
                Record-Hit 'W2-custom' $rel $ln "custom descriptor '$($m.Value.Trim())' requires an allow-list record" $rawLine
            }
            if ($rxW2ExtraView.IsMatch($code)) {
                Record-Hit 'W2-extra-view' $rel $ln 'ExtraViewFactory hand-written dialog view is forbidden' $rawLine
            }
            $m = $rxW2WinSub.Match($code)
            if ($m.Success) {
                Record-Hit 'W2-window-subclass' $rel $ln "subclassing Window/KitWindow '$($m.Value.Trim())' is forbidden" $rawLine
            }

            $m = $rxW3ColourCode.Match($code)
            if ($m.Success) {
                Record-Hit 'W3-colour' $rel $ln "colour literal '$($m.Value.Trim())'" $rawLine
            } elseif ($hasLiteral) {
                $mh = $rxW3ColourHex.Match($activeLine)
                if ($mh.Success) {
                    Record-Hit 'W3-colour' $rel $ln "hex colour literal $($mh.Value)" $rawLine
                }
            }

            $sizeHit = $false
            foreach ($tm in $rxW3ThickCorner.Matches($code)) {
                if ($rxNonZeroNum.IsMatch($tm.Groups[1].Value)) {
                    Record-Hit 'W3-size' $rel $ln "numeric size literal in '$($tm.Value.Trim())'" $rawLine
                    $sizeHit = $true
                    break
                }
            }
            if (-not $sizeHit) {
                foreach ($gm in $rxW3GridLength.Matches($code)) {
                    $arg = $gm.Groups[1].Value
                    if ($arg.IndexOf('Star', [StringComparison]::OrdinalIgnoreCase) -lt 0 -and $rxNonZeroNum.IsMatch($arg)) {
                        Record-Hit 'W3-size' $rel $ln "pixel GridLength literal '$($gm.Value.Trim())'" $rawLine
                        $sizeHit = $true
                        break
                    }
                }
            }
            if (-not $sizeHit) {
                $dm = $rxW3DirectDim.Match($code)
                if ($dm.Success) {
                    Record-Hit 'W3-size' $rel $ln "numeric dimension literal '$($dm.Value.Trim())'" $rawLine
                } elseif (-not $inModelThisLine) {
                    $mm = $rxW3MinMaxDim.Match($code)
                    if ($mm.Success) {
                        Record-Hit 'W3-size' $rel $ln "numeric Min/Max dimension literal '$($mm.Value.Trim())' outside WindowSpec/ListColumn" $rawLine
                    }
                }
            }

            $m = $rxW3Font.Match($code)
            if ($m.Success) {
                Record-Hit 'W3-font' $rel $ln "hardcoded font override '$($m.Value.Trim())'" $rawLine
            }

            $m = $rxW8WinForms.Match($code)
            if ($m.Success) {
                Record-Hit 'W8-winforms' $rel $ln "WinForms control/host/dialog '$($m.Value.Trim())' is forbidden" $rawLine
            }
        }

        if ($trackBraces) {
            if ($hasModelDecl -and $code.IndexOf('{') -lt 0) {
                $pendingModelBrace = $true
            }
            if ($code.IndexOf('{') -ge 0 -or $code.IndexOf('}') -ge 0) {
                foreach ($bm in $rxBraces.Matches($code)) {
                    if ($bm.Value -eq '{') {
                        $braceStack.Push($hasModelDecl -or $pendingModelBrace)
                        $pendingModelBrace = $false
                    } elseif ($braceStack.Count -gt 0) {
                        [void]$braceStack.Pop()
                    }
                }
            }
        }
    }
}

foreach ($entry in $allowAll) {
    if ($entry.Hits -eq 0) {
        Add-CheckFinding -Severity fail -Name "stale-allow-$($entry.Line)" -Reason "Stale allow-list line $($entry.Line): $($entry.Path) [$($entry.Rule)/$($entry.Finding)/$($entry.Ticket)] matched nothing"
    }
}

if ($ShowAllowed -and $allowedHits.Count -gt 0) {
    $allowedHits | ForEach-Object { Write-Host $_ -ForegroundColor DarkGray }
}

Complete-Check
