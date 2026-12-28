#requires -Version 7.0
<#
.SYNOPSIS
    Single source of truth renderer and checker for CyrFlip release notes (CYRFLP-0243 item E).

.DESCRIPTION
    Reads one per-release @@<locale> file under publishing/release-notes/<Version>.txt (holding all
    13 Store locales) and renders or checks:
      1. publishing/msix/store-listing-export.csv (ReleaseNotes row)
      2. publishing/msix/listing/uk.txt (@@ReleaseNotes section)
      3. publishing/winget/SerZhyAle.CyrFlip.locale.{en-US,ru-RU,uk-UA}.yaml (ReleaseNotes + ReleaseNotesUrl)
      4. README.md, README_RU.md, README_UK.md (between <!-- release-notes:start --> and <!-- release-notes:end -->)

    In write mode (unless -NoMirrors is passed), also refreshes publishing/msix/render-listing-mirrors.ps1
    and publishing/msix/build-store-listing-csv.ps1.
    With -EmitStoreJson <path>, writes UTF-8 (no BOM) Store listing JSON for tools/Store-Submission.ps1.

    Exit codes (CHECK-VERDICT):
      0 = PASS / rendered
      1 = FAIL (drift, cap > 1500, forbidden term, missing locale, or malformed target)
      2 = COULD NOT VERIFY (missing input file)
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $SourceFile,
    [switch] $Check,
    [string] $Root,
    [string] $EmitStoreJson,
    [switch] $NoMirrors
)
$ErrorActionPreference = 'Stop'

if (-not $Root) { $Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$Root = [IO.Path]::GetFullPath($Root)
$fileDoCli = Join-Path $PSScriptRoot '..\FileDoCli.ps1'
if (Test-Path -LiteralPath $fileDoCli -PathType Leaf) { . $fileDoCli }
Import-Module (Join-Path $Root 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'release-notes'

$ExpectedLocales = @('en-us','ru','uk','ar','bn','zh-hans','fr','de','hi','it','pt-br','es','ur')
$ReleaseNotesCap = 1500
$ForbiddenTermPatterns = @(
    @{ Label = 'ranking claim (#1)'; Pattern = '(?i)(?:^|[^\p{L}\p{N}])#1(?=$|[^\p{L}\p{N}])' },
    @{ Label = 'unsubstantiated claim (best app)'; Pattern = '(?i)\bbest\s+app\b' },
    @{ Label = 'pricing claim (100% free)'; Pattern = '(?i)\b100%\s*free\b' },
    @{ Label = 'store spam (free download)'; Pattern = '(?i)\bfree\s+download\b' },
    @{ Label = 'piracy/crack term (crack/cracked/keygen/pirated/warez)'; Pattern = '(?i)\b(?:crack|cracked|keygen|pirated|warez)\b' },
    @{ Label = 'trigger term (iptv)'; Pattern = '(?i)\biptv\b' },
    @{ Label = 'Cyrillic piracy/spam term'; Pattern = '(?i)(?:кряк|взлом|пиратск|бесплатно\s+скачать|лучшее\s+приложение|айпитв)' },
    @{ Label = 'Arabic/Urdu piracy/spam term'; Pattern = '(?:كراك|مقرصن|مجاني\s*100%|كريك)' },
    @{ Label = 'Hindi/Bengali piracy term'; Pattern = '(?:क्रैक|पायरेटेड|ক্র্যাক|পাইরেটেড)' },
    @{ Label = 'Chinese piracy/spam term'; Pattern = '(?:破解版|盗版|免费下载)' },
    @{ Label = 'competitor trademark (Punto/Caramba/Key Switcher)'; Pattern = '(?i)\b(?:punto\s+switcher|caramba\s+switcher|key\s+switcher)\b|пунто\s+свитчер' },
    @{ Label = 'competitor trademark (AutoHotkey/ShareX/Ditto/Greenshot/Lightshot/Snagit)'; Pattern = '(?i)\b(?:autohotkey|sharex|ditto|greenshot|lightshot|snagit)\b' },
    @{ Label = 'competitor trademark (DeepL/Google Translate/Yandex Translate)'; Pattern = '(?i)\b(?:deepl|google\s+translate|yandex\s+translate)\b' },
    @{ Label = 'unverified certification/signing claim'; Pattern = '(?i)\b(?:microsoft\s+certified|digitally\s+signed|authenticode\s+signed)\b|цифровая\s+подпись' }
)

function Get-FileStyle([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    $text = [IO.File]::ReadAllText($Path, [Text.UTF8Encoding]::new($bom))
    $nl = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
    return @{ Bom = $bom; Text = $text; Newline = $nl }
}

function Write-WithStyle([string]$Path, [string]$Text, [bool]$Bom) {
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($Bom))
}

function Resolve-NotesSource {
    $notesDir = Join-Path $Root 'publishing\release-notes'
    if ($SourceFile) {
        $resolved = if ([IO.Path]::IsPathRooted($SourceFile)) { $SourceFile } else { Join-Path $Root $SourceFile }
        $ver = if ($Version) { $Version } else { [IO.Path]::GetFileNameWithoutExtension($resolved) }
        return @{ Path = $resolved; Version = $ver }
    }
    if ($Version) {
        return @{ Path = (Join-Path $notesDir "$Version.txt"); Version = $Version }
    }
    if (-not (Test-Path -LiteralPath $notesDir -PathType Container)) {
        return @{ Path = $null; Version = $null }
    }
    $listed = if (Get-Command Get-FileDoList -ErrorAction SilentlyContinue) {
        @(Get-FileDoList -Path $notesDir -Name '*.txt' -Type file)
    } else {
        @(Get-ChildItem -LiteralPath $notesDir -Filter '*.txt' -File |
            ForEach-Object { [pscustomobject]@{ fullPath = $_.FullName; name = $_.Name } })
    }
    $candidates = @($listed |
        ForEach-Object {
            [pscustomobject]@{
                FullName = $_.fullPath
                BaseName = [IO.Path]::GetFileNameWithoutExtension($_.name)
            }
        } |
        Where-Object { $_.BaseName -match '^\d{2}\.(?:[1-9]|1[0-2])\.(?:[1-9]|[12]\d|3[01])\.\d{4}$' } |
        Sort-Object -Descending -Property @{ Expression = { [version]$_.BaseName } })
    if ($candidates.Count -eq 0) {
        return @{ Path = $null; Version = $null }
    }
    return @{ Path = $candidates[0].FullName; Version = $candidates[0].BaseName }
}

function Read-ReleaseNotesDeck([string]$Path) {
    $map = [ordered]@{}
    $key = $null
    $buf = [System.Collections.Generic.List[string]]::new()
    $raw = [IO.File]::ReadAllText($Path).Replace("`r`n", "`n")
    foreach ($line in $raw.Split("`n")) {
        if ($line -match '^@@([A-Za-z0-9_-]+)\s*$') {
            if ($key) { $map[$key] = ($buf -join "`n").Trim() }
            $key = $Matches[1].ToLowerInvariant()
            $buf.Clear()
        }
        elseif ($null -eq $key -and ($line.StartsWith('#') -or [string]::IsNullOrWhiteSpace($line))) {
            continue
        }
        elseif ($null -ne $key) {
            $buf.Add($line)
        }
    }
    if ($key) { $map[$key] = ($buf -join "`n").Trim() }
    return $map
}

function Normalize-Crlf([string]$Value) {
    if ($null -eq $Value) { return '' }
    return $Value.Replace("`r`n", "`n").Replace("`n", "`r`n")
}

function Format-CsvField([string]$Value, [bool]$ForceQuote) {
    $v = Normalize-Crlf $Value
    if ($ForceQuote -or $v.IndexOfAny([char[]]@(',', '"', "`r", "`n")) -ge 0) {
        return '"' + $v.Replace('"', '""') + '"'
    }
    return $v
}

function Update-ExportCsvText {
    param([string]$CsvPath, [System.Collections.IDictionary]$Notes)
    $style = Get-FileStyle $CsvPath
    $raw = $style.Text
    $rows = Import-Csv -LiteralPath $CsvPath
    if ($rows.Count -eq 0) { throw "$CsvPath has no rows." }
    $columns = @($rows[0].PSObject.Properties.Name)
    foreach ($loc in $ExpectedLocales) {
        if ($columns -notcontains $loc) { throw "$CsvPath lacks column '$loc'." }
    }

    # Locate the exact RFC-4180 record for ReleaseNotes so every other row stays byte-identical.
    $len = $raw.Length
    $pos = 0
    $headerDone = $false
    $targetStart = -1
    $targetEnd = -1
    $firstCol = ''
    while ($pos -lt $len) {
        $recStart = $pos
        $inQuotes = $false
        $firstFieldDone = $false
        $firstFieldBuf = [System.Text.StringBuilder]::new()
        while ($pos -lt $len) {
            $ch = $raw[$pos]
            if ($inQuotes) {
                if ($ch -eq '"') {
                    if (($pos + 1) -lt $len -and $raw[$pos + 1] -eq '"') {
                        if (-not $firstFieldDone) { [void]$firstFieldBuf.Append('"') }
                        $pos += 2
                        continue
                    }
                    $inQuotes = $false
                    $pos++
                    continue
                }
                if (-not $firstFieldDone) { [void]$firstFieldBuf.Append($ch) }
                $pos++
                continue
            }
            if ($ch -eq '"') {
                $inQuotes = $true
                $pos++
                continue
            }
            if ($ch -eq ',') {
                $firstFieldDone = $true
                $pos++
                continue
            }
            if ($ch -eq "`r" -or $ch -eq "`n") {
                break
            }
            if (-not $firstFieldDone) { [void]$firstFieldBuf.Append($ch) }
            $pos++
        }
        $recEnd = $pos
        if ($pos -lt $len -and $raw[$pos] -eq "`r") { $pos++ }
        if ($pos -lt $len -and $raw[$pos] -eq "`n") { $pos++ }
        if (-not $headerDone) {
            $headerDone = $true
            continue
        }
        $firstCol = $firstFieldBuf.ToString()
        if ($firstCol -eq 'ReleaseNotes') {
            $targetStart = $recStart
            $targetEnd = $recEnd
            break
        }
    }
    if ($targetStart -lt 0) { throw "$CsvPath has no ReleaseNotes row." }

    $rnRow = $rows | Where-Object { $_.Field -eq 'ReleaseNotes' } | Select-Object -First 1
    $oldRec = $raw.Substring($targetStart, $targetEnd - $targetStart)
    $forceQuote = $oldRec.StartsWith('"')
    $cells = foreach ($col in $columns) {
        $val = if ($Notes.Contains($col)) { $Notes[$col] } else { [string]$rnRow.$col }
        Format-CsvField $val $forceQuote
    }
    $newRec = $cells -join ','
    $newText = $raw.Substring(0, $targetStart) + $newRec + $raw.Substring($targetEnd)
    return @{ Path = $CsvPath; Old = $raw; New = $newText; Bom = $style.Bom; Changed = ($raw -cne $newText) }
}

function Update-UkDeckText {
    param([string]$DeckPath, [string]$UkText)
    $style = Get-FileStyle $DeckPath
    $norm = $style.Text.Replace("`r`n", "`n")
    $marker = "@@ReleaseNotes`n"
    $idx = $norm.IndexOf($marker, [StringComparison]::Ordinal)
    if ($idx -lt 0) { throw "$DeckPath has no @@ReleaseNotes section." }
    $bodyStart = $idx + $marker.Length
    $nextSection = $norm.IndexOf("`n@@", $bodyStart, [StringComparison]::Ordinal)
    $bodyEnd = if ($nextSection -ge 0) { $nextSection } else { $norm.Length }
    $trailing = if ($nextSection -lt 0 -and $norm.EndsWith("`n")) { "`n" } else { '' }
    $ukNorm = ($UkText.Replace("`r`n", "`n")).Trim()
    $updatedNorm = $norm.Substring(0, $bodyStart) + $ukNorm + $trailing + $norm.Substring($bodyEnd)
    $updated = if ($style.Newline -eq "`r`n") { $updatedNorm.Replace("`n", "`r`n") } else { $updatedNorm }
    return @{ Path = $DeckPath; Old = $style.Text; New = $updated; Bom = $style.Bom; Changed = ($style.Text -cne $updated) }
}

function Update-WingetLocaleText {
    param([string]$YamlPath, [string]$NotesText, [string]$Ver)
    $style = Get-FileStyle $YamlPath
    $norm = $style.Text.Replace("`r`n", "`n")
    $lines = [System.Collections.Generic.List[string]]::new()
    foreach ($l in $norm.Split("`n")) { $lines.Add($l) }

    $rnIndex = -1
    $urlIndex = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^ReleaseNotes:\s*\|-\s*$') { $rnIndex = $i }
        elseif ($lines[$i] -match '^ReleaseNotesUrl:\s*') { $urlIndex = $i }
    }
    if ($rnIndex -lt 0) { throw "$YamlPath has no 'ReleaseNotes: |-' block." }
    if ($urlIndex -lt 0) { throw "$YamlPath has no 'ReleaseNotesUrl:' line." }

    $blockEnd = $rnIndex + 1
    while ($blockEnd -lt $lines.Count) {
        $cur = $lines[$blockEnd]
        if ($cur -eq '' -or $cur.StartsWith('  ')) { $blockEnd++ } else { break }
    }

    $renderedNotes = [System.Collections.Generic.List[string]]::new()
    foreach ($nl in ($NotesText.Replace("`r`n", "`n")).Split("`n")) {
        if ([string]::IsNullOrWhiteSpace($nl)) { $renderedNotes.Add('') }
        else { $renderedNotes.Add("  $nl") }
    }

    $lines.RemoveRange($rnIndex + 1, $blockEnd - ($rnIndex + 1))
    $lines.InsertRange($rnIndex + 1, $renderedNotes)

    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^ReleaseNotesUrl:\s*') {
            $lines[$i] = "ReleaseNotesUrl: https://github.com/SerZhyAle/CyrFlip/releases/tag/v$Ver"
            break
        }
    }

    $updatedNorm = $lines -join "`n"
    $updated = if ($style.Newline -eq "`r`n") { $updatedNorm.Replace("`n", "`r`n") } else { $updatedNorm }
    return @{ Path = $YamlPath; Old = $style.Text; New = $updated; Bom = $style.Bom; Changed = ($style.Text -cne $updated) }
}

function Update-ReadmeText {
    param([string]$ReadmePath, [string]$Heading, [string]$NotesText)
    $style = Get-FileStyle $ReadmePath
    $norm = $style.Text.Replace("`r`n", "`n")
    $startTag = '<!-- release-notes:start -->'
    $endTag = '<!-- release-notes:end -->'
    $sIdx = $norm.IndexOf($startTag, [StringComparison]::Ordinal)
    $eIdx = $norm.IndexOf($endTag, [StringComparison]::Ordinal)
    if ($sIdx -lt 0 -or $eIdx -lt 0 -or $eIdx -le $sIdx) {
        throw "$ReadmePath lacks valid '$startTag' / '$endTag' markers."
    }
    $innerStart = $sIdx + $startTag.Length
    $bodyNorm = ($NotesText.Replace("`r`n", "`n")).Trim()
    $block = "`n$Heading`n`n$bodyNorm`n"
    $updatedNorm = $norm.Substring(0, $innerStart) + $block + $norm.Substring($eIdx)
    $updated = if ($style.Newline -eq "`r`n") { $updatedNorm.Replace("`n", "`r`n") } else { $updatedNorm }
    return @{ Path = $ReadmePath; Old = $style.Text; New = $updated; Bom = $style.Bom; Changed = ($style.Text -cne $updated) }
}

$source = Resolve-NotesSource
if (-not $source.Path -or -not (Test-Path -LiteralPath $source.Path -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'missing-source' -Reason "Release notes source file not found (publishing/release-notes/<Version>.txt)."
    Complete-Check
}

$deck = Read-ReleaseNotesDeck $source.Path
foreach ($loc in $ExpectedLocales) {
    if (-not $deck.Contains($loc) -or [string]::IsNullOrWhiteSpace($deck[$loc])) {
        Add-CheckFinding -Severity fail -Name "missing-locale-$loc" -Reason "$($source.Path) lacks non-empty @@$loc block."
        continue
    }
    $crlfLen = (Normalize-Crlf $deck[$loc]).Length
    if ($crlfLen -gt $ReleaseNotesCap) {
        Add-CheckFinding -Severity fail -Name "cap-$loc" -Reason "$loc ReleaseNotes length $crlfLen exceeds $ReleaseNotesCap (source: $($source.Path))."
    }
    foreach ($pat in $ForbiddenTermPatterns) {
        $m = [regex]::Match($deck[$loc], $pat.Pattern)
        if ($m.Success) {
            Add-CheckFinding -Severity fail -Name "forbidden-$loc" -Reason "$loc ReleaseNotes contains forbidden term '$($m.Value.Trim())' ($($pat.Label))."
        }
    }
}

$earlyFails = @($script:Findings | Where-Object { $_.Severity -eq 'fail' })
if ($earlyFails.Count -gt 0) {
    Complete-Check
}

if ($EmitStoreJson) {
    $jsonObj = [ordered]@{}
    foreach ($loc in $ExpectedLocales) {
        $jsonObj[$loc] = [ordered]@{ ReleaseNotes = $deck[$loc] }
    }
    $outPath = if ([IO.Path]::IsPathRooted($EmitStoreJson)) { $EmitStoreJson } else { Join-Path $Root $EmitStoreJson }
    $outDir = Split-Path -Parent $outPath
    if ($outDir) {
        if (Get-Command New-FileDoDirectory -ErrorAction SilentlyContinue) { New-FileDoDirectory -Path $outDir -Permanent }
        else { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
    }
    $jsonText = ConvertTo-Json -InputObject $jsonObj -Depth 4 -Compress
    [IO.File]::WriteAllText($outPath, $jsonText, [Text.UTF8Encoding]::new($false))
    Write-Host "Wrote Store ReleaseNotes JSON (13 locales) to $outPath"
    exit 0
}

$csvPath = Join-Path $Root 'publishing\msix\store-listing-export.csv'
$ukDeckPath = Join-Path $Root 'publishing\msix\listing\uk.txt'
$wingetEn = Join-Path $Root 'publishing\winget\SerZhyAle.CyrFlip.locale.en-US.yaml'
$wingetRu = Join-Path $Root 'publishing\winget\SerZhyAle.CyrFlip.locale.ru-RU.yaml'
$wingetUk = Join-Path $Root 'publishing\winget\SerZhyAle.CyrFlip.locale.uk-UA.yaml'
$readmeEn = Join-Path $Root 'README.md'
$readmeRu = Join-Path $Root 'README_RU.md'
$readmeUk = Join-Path $Root 'README_UK.md'

foreach ($req in @($csvPath, $ukDeckPath, $wingetEn, $wingetRu, $wingetUk, $readmeEn, $readmeRu, $readmeUk)) {
    if (-not (Test-Path -LiteralPath $req -PathType Leaf)) {
        Add-CheckFinding -Severity notverified -Name "missing-$([IO.Path]::GetFileName($req))" -Reason "Required release-notes target missing: $req"
        Complete-Check
    }
}

$ver = $source.Version
$updates = [System.Collections.Generic.List[hashtable]]::new()
try {
    $updates.Add((Update-ExportCsvText -CsvPath $csvPath -Notes $deck))
    $updates.Add((Update-UkDeckText -DeckPath $ukDeckPath -UkText $deck['uk']))
    $updates.Add((Update-WingetLocaleText -YamlPath $wingetEn -NotesText $deck['en-us'] -Ver $ver))
    $updates.Add((Update-WingetLocaleText -YamlPath $wingetRu -NotesText $deck['ru'] -Ver $ver))
    $updates.Add((Update-WingetLocaleText -YamlPath $wingetUk -NotesText $deck['uk'] -Ver $ver))
    $updates.Add((Update-ReadmeText -ReadmePath $readmeEn -Heading "## What's new in v$ver" -NotesText $deck['en-us']))
    $updates.Add((Update-ReadmeText -ReadmePath $readmeRu -Heading "## Что нового в v$ver" -NotesText $deck['ru']))
    $updates.Add((Update-ReadmeText -ReadmePath $readmeUk -Heading "## Що нового у v$ver" -NotesText $deck['uk']))
}
catch {
    Add-CheckFinding -Severity fail -Name 'render-structure' -Reason $_.Exception.Message
    Complete-Check
}

if ($Check) {
    foreach ($u in $updates) {
        if ($u.Changed) {
            $rel = $u.Path.Substring($Root.Length).TrimStart('\', '/') -replace '\\', '/'
            Add-CheckFinding -Severity fail -Name "drift-$rel" -Reason "$rel disagrees with $($source.Path). Run scripts/release/Render-ReleaseNotes.ps1 -Version $ver."
        }
    }
    Complete-Check
}

$written = 0
foreach ($u in $updates) {
    if ($u.Changed) {
        Write-WithStyle -Path $u.Path -Text $u.New -Bom $u.Bom
        $rel = $u.Path.Substring($Root.Length).TrimStart('\', '/') -replace '\\', '/'
        Write-Host "Updated $rel"
        $written++
    }
}

if (-not $NoMirrors) {
    $mirrorsScript = Join-Path $Root 'publishing\msix\render-listing-mirrors.ps1'
    $csvScript = Join-Path $Root 'publishing\msix\build-store-listing-csv.ps1'
    $kinds = if (Get-Command Test-FileDoPaths -ErrorAction SilentlyContinue) { Test-FileDoPaths -Path $mirrorsScript, $csvScript } else {
        @{ $mirrorsScript = $(if (Test-Path -LiteralPath $mirrorsScript -PathType Leaf) { 'file' }); $csvScript = $(if (Test-Path -LiteralPath $csvScript -PathType Leaf) { 'file' }) }
    }
    if ($kinds[$mirrorsScript] -eq 'file') {
        & $mirrorsScript
        if ($LASTEXITCODE -ne 0) { throw "render-listing-mirrors.ps1 failed (exit $LASTEXITCODE)." }
    }
    if ($kinds[$csvScript] -eq 'file') {
        & $csvScript
        if ($LASTEXITCODE -ne 0) { throw "build-store-listing-csv.ps1 failed (exit $LASTEXITCODE)." }
    }
}

Write-Host "release-notes: rendered v$ver from $($source.Path) ($written file(s) updated)."
exit 0
