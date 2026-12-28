# Exit codes (CHECK-VERDICT): 0 pass, 1 defect, 2 could not verify.
# -Release fails on a missing page or capture (between releases the count is only printed).
# -Release also fails captures older than their inputs (CONTEXT-HELP rung 2, the static form of 0.2 item D);
# between releases that count is only reported, because regenerating the captures is a release-tier run.
# The same holds for help pages without noindex or listed in the sitemap (CONTEXT-HELP 0.2 item G).
[CmdletBinding()]
# -AcceptStaleCaptures (with -Release) is the owner's narrow, explicit waiver of ONE finding, capture-stale: the captures
# are older than their inputs and the owner has ordered the release without the 27-minute regeneration (2026-11-19).
# Every other finding - an edited, missing or unrecorded capture, unindexed pages, remote CSS, the inventory - still fails.
param([switch]$Release, [switch]$AcceptStaleCaptures)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts\FileDoCli.ps1')
Import-Module (Join-Path $repo 'scripts/checks/CheckVerdict.psm1') -Force
Set-CheckSubject 'context-help'
try {
    # The small fixed inputs are read through FileDO in batches; [Text.Encoding]::Default is what Get-Content
    # uses without -Encoding on either PowerShell. The large .cs and .html sets below stay native (filedo:FILEDO-1460):
    # batched, they add about 1.3 s and take this gate past 5 s.
    $mapPath = Join-Path $repo 'help-map.json'
    $localizationPath = Join-Path $repo 'src/CyrFlip/Localization.cs'
    $pageKeyPath = Join-Path $repo 'src/CyrFlip/SettingsPageKey.cs'
    $tourPath = Join-Path $repo 'src/CyrFlip/WelcomeDialog.cs'
    $head = Read-FileDoFiles -Path @($mapPath, $localizationPath, $pageKeyPath, $tourPath) -As Raw -Encoding ([Text.Encoding]::Default)
    $map = $head[$mapPath] | ConvertFrom-Json
    $root = Join-Path $repo $map.helpRoot
    $localization = $head[$localizationPath]
    $localeBlock = [regex]::Match($localization, 'Codes\s*=\s*\{([^}]+)').Groups[1].Value
    $locales = @([regex]::Matches($localeBlock, '"([a-z]{2})"') | ForEach-Object { $_.Groups[1].Value })
    if ($locales.Count -eq 0) { throw 'No UI locales discovered.' }
    $declared = @($map.surfaces | Where-Object type | ForEach-Object type)
    $legacyRoot = Join-Path $repo 'src/CyrFlip'
    $legacyCsFiles = @(Get-FileDoList -Path $legacyRoot -Name '*.cs' -Type file)
    $forms = @()
    foreach ($file in $legacyCsFiles) {
        foreach ($match in [regex]::Matches([IO.File]::ReadAllText($file.fullPath), 'class\s+(\w+)\s*:\s*(?:ThemedForm|Form)\b')) {
            $name = $match.Groups[1].Value
            if ($name -eq 'ThemedForm') { continue }
            if ($name -in @('MonitorWindow','OverlayForm','SettingsSearchDialog')) { $name = [IO.Path]::GetFileNameWithoutExtension($file.name) + '+' + $name }
            $forms += 'CyrFlip.' + $name
        }
    }
    # Native Compare-Object kept: compares in-memory string arrays, not filesystem trees.
    foreach ($difference in Compare-Object @($forms | Sort-Object) @($declared | Sort-Object)) {
        Add-CheckFinding -Severity fail -Name 'surface-map' -Reason "Form inventory differs: $($difference.InputObject) $($difference.SideIndicator)"
    }
    $pageSource = $head[$pageKeyPath]
    $pageBlock = [regex]::Match($pageSource, 'DisplayOrder\s*=\s*\{([^}]+)').Groups[1].Value
    $pages = @([regex]::Matches($pageBlock, 'SettingsPageKey\.(\w+)') | ForEach-Object { 'settings.' + $_.Groups[1].Value })
    foreach ($difference in Compare-Object @($pages | Sort-Object) @($map.surfaces.id | Where-Object { $_ -like 'settings.*' } | Sort-Object)) {
        Add-CheckFinding -Severity fail -Name 'settings-map' -Reason "Settings inventory differs: $($difference.InputObject)"
    }
    $tourSource = $head[$tourPath]
    $steps = [int][regex]::Match($tourSource, 'const int PageCount = (\d+)').Groups[1].Value
    foreach ($step in 0..($steps-1)) {
        if (@($map.surfaces | Where-Object id -eq "welcome.$step").Count -ne 1) { Add-CheckFinding -Severity fail -Name 'tour-map' -Reason "Missing/duplicate welcome.$step" }
    }
    foreach ($duplicate in $map.surfaces | Group-Object id | Where-Object Count -gt 1) { Add-CheckFinding -Severity fail -Name 'duplicate-id' -Reason $duplicate.Name }
    # Single recursive FileDO listing backs all in-tree existence checks and extension loops; one batched
    # Test-FileDoPaths call handles out-of-tree fixed paths (modernRoot, sitemap.xml) and any non-listed links.
    $rootFull = [IO.Path]::GetFullPath($root).TrimEnd('\', '/')
    $rootFiles = @(Get-FileDoList -Path $root -Type file -Recurse)
    $rootFileSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($rf in $rootFiles) { [void]$rootFileSet.Add([IO.Path]::GetFullPath($rf.fullPath)) }
    $hasProductMark = $rootFileSet.Contains([IO.Path]::GetFullPath((Join-Path $root 'product-mark.svg')))
    $modernRoot = Join-Path $repo 'src/CyrFlip.Modern'
    $sitemapPath = Join-Path $repo 'site/sitemap.xml'
    $fixedKinds = Test-FileDoPaths -Path @($modernRoot, $sitemapPath)
    $titlesPath = Join-Path $root 'titles.json'
    $freshnessPath = [IO.Path]::GetFullPath((Join-Path $root 'freshness.json'))
    $rootCss = @($rootFiles | Where-Object { $_.name -like '*.css' -and [string]::Equals([IO.Path]::GetDirectoryName($_.fullPath), $rootFull, [StringComparison]::OrdinalIgnoreCase) })
    # One batch for the rest of the small inputs: freshness.json, the sitemap, the root stylesheets (ReadAllText) and
    # titles.json, which is UTF-8 with or without a BOM, so Get-Content and ReadAllText read it alike on PowerShell 7.
    $tailPaths = @($titlesPath) + @($rootCss | ForEach-Object { $_.fullPath })
    if ($rootFileSet.Contains($freshnessPath)) { $tailPaths += $freshnessPath }
    if ($fixedKinds[$sitemapPath] -eq 'file') { $tailPaths += $sitemapPath }
    $tail = Read-FileDoFiles -Path $tailPaths -As Text
    $helpTitles = $tail[$titlesPath] | ConvertFrom-Json
    $pendingLinks = [System.Collections.Generic.List[object]]::new()
    # Documentation debt: a surface that has no page or capture yet. Help is written at release preparation
    # (TASK-FLOW 0.82 section 57), so between releases it is only counted; -Release fails on it.
    $helpDebt = [Collections.Generic.List[object]]::new()
    foreach ($surface in $map.surfaces) {
        if ($surface.form -in @('none','inherit') -and -not $surface.reason) { Add-CheckFinding -Severity fail -Name 'missing-reason' -Reason $surface.id }
        if ($surface.form -eq 'inherit' -and $surface.parent -notin $map.surfaces.id) { Add-CheckFinding -Severity fail -Name 'missing-parent' -Reason $surface.id }
        if ($surface.form -notin @('none','inherit','layer','page','both')) { Add-CheckFinding -Severity fail -Name 'unknown-form' -Reason $surface.id }
        if ($surface.form -notin @('page','both')) { continue }
        foreach ($locale in $locales) {
            $path = [IO.Path]::GetFullPath((Join-Path $root "$locale/$($surface.help).html"))
            if (-not $rootFileSet.Contains($path)) { $helpDebt.Add(@('missing-page', "$locale/$($surface.help)")); continue }
            $html = [IO.File]::ReadAllText($path)
            $direction = if ($locale -in @('ar','ur')) { 'rtl' } else { 'ltr' }
            if ($html -notmatch "<html lang=`"$locale`" dir=`"$direction`"") { Add-CheckFinding -Severity fail -Name 'page-language' -Reason $path }
            if ($html -match '<script\b|\bon\w+\s*=' -or $html -notmatch 'name="referrer" content="no-referrer"') { Add-CheckFinding -Severity fail -Name 'page-privacy' -Reason $path }
            foreach ($link in [regex]::Matches($html, '(href|src)="([^"]+)"')) {
                $attribute = $link.Groups[1].Value
                $target = [System.Net.WebUtility]::HtmlDecode($link.Groups[2].Value)
                if ($target -match '^https?://') {
                    if ($attribute -ne 'href') { Add-CheckFinding -Severity fail -Name 'remote-request' -Reason $path }
                    continue
                }
                if ($target -match '^mailto:') { continue }
                $parts = $target -split '#',2
                $resolved = if ($parts[0]) { [IO.Path]::GetFullPath((Join-Path (Split-Path $path) $parts[0])) } else { $path }
                if ($rootFileSet.Contains($resolved)) {
                    if ($parts.Count -gt 1 -and [IO.File]::ReadAllText($resolved) -notmatch ('id="' + [regex]::Escape($parts[1]) + '"')) { Add-CheckFinding -Severity fail -Name 'broken-anchor' -Reason "$path -> $target" }
                } else {
                    $pendingLinks.Add([pscustomobject]@{ Path = $path; Target = $target; Resolved = $resolved; Parts = $parts })
                }
            }
            # CONTEXT-HELP 0.7 section 12 / PRODUCT-IDENTITY rule 11 (CYRFLP-0151): once scripts/IconGen has written the
            # help.head rendition, every title is preceded by it on its line with alt="" only when "CyrFlip" is already
            # visible in the heading, else alt="CyrFlip", and the page names the product's favicon.
            if ($hasProductMark) {
                $h1Match = [regex]::Match($html, '<h1>(.*?)</h1>', [System.Text.RegularExpressions.RegexOptions]::Singleline)
                $h1Text = if ($h1Match.Success) { [System.Net.WebUtility]::HtmlDecode($h1Match.Groups[1].Value) } else { '' }
                $expectedAlt = if ($h1Text.Contains('CyrFlip')) { '' } else { 'CyrFlip' }
                $headed = $html.Contains("<div class=`"title-row`"><img class=`"product-head`" src=`"../product-mark.svg`" width=`"32`" height=`"32`" alt=`"$expectedAlt`">")
                if (-not $headed -or $html -notmatch '<link rel="icon" href="\.\./favicon\.ico">') {
                    Add-CheckFinding -Severity fail -Name 'product-head' -Reason "$path : expected product-head alt='$expectedAlt' before the title and the favicon link (run scripts/site/apply-identity.py)"
                }
            }
            # EXCHANGE-MARK rules 10, 11 and 0.7 rule 14 (S0079, CYRFLP-0151). A page about the exchange server opens with
            # the full form: the first image of <main>, the vendored file, 128 CSS px or more, once, with the full name as
            # its alt and in both <title> and <h1>. The page of a surface that merely shows the mark carries the flat drawing
            # inline beside its title, 24 to 32 px, its alt the term of DEVICE-EXCHANGE item CW in the page's language - read
            # off titles.json for settings.ExchangeServer. Every other page shows nothing, the open exchange file's included.
            $mainAt = $html.IndexOf('<main>')
            $main = if ($mainAt -ge 0) { $html.Substring($mainAt) } else { $html }
            $markImages = @([regex]::Matches($main, '<img\b[^>]*exchange-mark/[^>]*>') | ForEach-Object { $_.Value })
            if ($surface.id -in @('settings.ExchangeServer', 'exchange-account-dialog')) {
                $first = [regex]::Match($main, '<img\b[^>]*>').Value
                $okHead = $markImages.Count -eq 1 -and $first -eq $markImages[0] -and $main.StartsWith('<main><img') `
                    -and $first -match 'src="\.\./exchange-mark/exchange-mark-full\.svg"' `
                    -and $first -match 'width="(\d+)"' -and [int]$Matches[1] -ge 128 `
                    -and $first -match 'alt="Media Exchange Server"'
                if (-not $okHead) { Add-CheckFinding -Severity fail -Name 'exchange-mark-head' -Reason "$path : the full form must be the first and only mark of <main>, 128 px or more, alt = the full name" }
                $titleText = [System.Net.WebUtility]::HtmlDecode([regex]::Match($html, '<title>(.*?)</title>', [System.Text.RegularExpressions.RegexOptions]::Singleline).Groups[1].Value)
                $h1Server = [System.Net.WebUtility]::HtmlDecode([regex]::Match($html, '<h1>(.*?)</h1>', [System.Text.RegularExpressions.RegexOptions]::Singleline).Groups[1].Value)
                if (-not $titleText.Contains('Media Exchange Server') -or -not $h1Server.Contains('Media Exchange Server')) {
                    Add-CheckFinding -Severity fail -Name 'exchange-mark-title' -Reason "$path : EXCHANGE-MARK 0.7 requires 'Media Exchange Server' in full in <title> and <h1>"
                }
            } elseif ($surface.id -eq 'settings.About') {
                $term = [string]$helpTitles.'settings.ExchangeServer'.$locale
                $inline = if ($markImages.Count -eq 1) { $markImages[0] } else { '' }
                $okInline = $inline -ne '' -and $inline -match 'src="\.\./exchange-mark/exchange-mark-small\.svg"' `
                    -and $inline -match 'width="(\d+)"' -and [int]$Matches[1] -ge 24 -and [int]$Matches[1] -le 32 `
                    -and $inline -match 'alt="([^"]*)"' -and [System.Net.WebUtility]::HtmlDecode($Matches[1]) -eq $term -and $term -ne ''
                if (-not $okInline) { Add-CheckFinding -Severity fail -Name 'exchange-mark-inline' -Reason "$path : one flat mark, 24 to 32 px, alt = '$term'" }
            } elseif ($markImages.Count -gt 0) {
                Add-CheckFinding -Severity fail -Name 'exchange-mark-stray' -Reason "$path : a page that is not about the server and does not show the mark carries it"
            }
            if ($surface.id -ne 'index') {
                foreach ($section in @('purpose','order','elements','related')) { if ($html -notmatch "id=`"$section`"") { Add-CheckFinding -Severity fail -Name 'page-anatomy' -Reason "$path : $section" } }
                foreach ($theme in @('light','dark')) {
                    $capturePath = [IO.Path]::GetFullPath((Join-Path $root "$locale/$($surface.help)-$theme.png"))
                    if (-not $rootFileSet.Contains($capturePath)) { $helpDebt.Add(@('missing-capture', "$locale/$($surface.help)/$theme")) }
                }
            }
        }
    }
    if ($pendingLinks.Count -gt 0) {
        $pendingPaths = @($pendingLinks | ForEach-Object { $_.Resolved } | Select-Object -Unique)
        $pendingKinds = Test-FileDoPaths -Path $pendingPaths
        foreach ($item in $pendingLinks) {
            if ($pendingKinds[$item.Resolved] -eq 'none') { Add-CheckFinding -Severity fail -Name 'broken-link' -Reason "$($item.Path) -> $($item.Target)" }
            elseif ($item.Parts.Count -gt 1 -and $pendingKinds[$item.Resolved] -eq 'file' -and [IO.File]::ReadAllText($item.Resolved) -notmatch ('id="' + [regex]::Escape($item.Parts[1]) + '"')) { Add-CheckFinding -Severity fail -Name 'broken-anchor' -Reason "$($item.Path) -> $($item.Target)" }
        }
    }
    if ($Release) { foreach ($item in $helpDebt) { Add-CheckFinding -Severity fail -Name $item[0] -Reason $item[1] } }
    Write-Host "Help documentation debt: $($helpDebt.Count) missing page(s) or capture(s), fails only with -Release."
    # Rung 2. freshness.json is written by finalize.py after Generate-Help.ps1: the digest of every capture and of every
    # input a capture can show. A capture that differs from its digest, or is missing or unrecorded, did not come from the
    # generator (rule 14); an input that changed since makes the whole set stale.
    if (-not $rootFileSet.Contains($freshnessPath)) { throw 'site/help/freshness.json is missing; run scripts/help/finalize.py.' }
    $freshness = $tail[$freshnessPath] | ConvertFrom-Json
    $helpHashes = Get-FileDoDirSha256Map -Path $root
    $digestOf = {
        param($path)
        $full = [IO.Path]::GetFullPath($path)
        if ($helpHashes.ContainsKey($full)) { return $helpHashes[$full] }
        return Get-FileDoSha256 -Path $full
    }
    $recordedImages = @{}
    foreach ($entry in $freshness.images.PSObject.Properties) { $recordedImages[$entry.Name] = $entry.Value }
    foreach ($png in @($rootFiles | Where-Object { $_.name -like '*.png' })) {
        $name = $png.fullPath.Substring($repo.Length + 1).Replace('\', '/')
        if (-not $recordedImages.ContainsKey($name)) { Add-CheckFinding -Severity fail -Name 'capture-unrecorded' -Reason "$name is not in freshness.json" }
        elseif ((& $digestOf $png.fullPath) -ne $recordedImages[$name]) { Add-CheckFinding -Severity fail -Name 'capture-edited' -Reason "$name differs from its generated digest" }
        $recordedImages.Remove($name)
    }
    foreach ($name in $recordedImages.Keys) { Add-CheckFinding -Severity fail -Name 'capture-missing' -Reason $name }
    # The input set is finalize.py's: every source file of both desktop apps plus the renderers and the window inventory.
    # Hash src/CyrFlip wholesale (0.2 s) and src/CyrFlip.Modern non-bin/obj subfolders (avoids ~200 MB of published binaries).
    $inputHashes = Get-FileDoDirSha256Map -Path $legacyRoot
    if ($fixedKinds[$modernRoot] -eq 'dir') {
        foreach ($sub in @(Get-FileDoList -Path $modernRoot -Type dir)) {
            if ($sub.name -notin 'bin', 'obj') {
                $dirMap = Get-FileDoDirSha256Map -Path $sub.fullPath
                foreach ($kv in $dirMap.GetEnumerator()) { $inputHashes[$kv.Key] = $kv.Value }
            }
        }
    }
    $inputDigestOf = {
        param($path)
        $full = [IO.Path]::GetFullPath($path)
        if ($inputHashes.ContainsKey($full)) { return $inputHashes[$full] }
        return Get-FileDoSha256 -Path $full
    }
    $modernInputs = @(Get-FileDoList -Path $modernRoot -Name '*.cs' -Type file -Recurse |
        Where-Object { $_.fullPath -notmatch '[\\/](?:bin|obj)[\\/]' } |
        ForEach-Object { $_.fullPath.Substring($repo.Length + 1).Replace('\', '/') })
    $inputs = @($legacyCsFiles | ForEach-Object { 'src/CyrFlip/' + $_.name }) +
        $modernInputs +
        @('tests/CyrFlip.Tests/HelpArtifacts.cs', 'tests/CyrFlip.Tests/ThemeCoverageTests.cs', 'tests/CyrFlip.Modern.Tests/ModernHelpArtifacts.cs')
    $recordedInputs = @{}
    foreach ($entry in $freshness.inputs.PSObject.Properties) { $recordedInputs[$entry.Name] = $entry.Value }
    $stale = @($inputs | Where-Object { -not $recordedInputs.ContainsKey($_) -or (& $inputDigestOf (Join-Path $repo $_)) -ne $recordedInputs[$_] }) +
        @($recordedInputs.Keys | Where-Object { $_ -notin $inputs })
    if ($stale.Count -gt 0) {
        $reason = "$($stale.Count) capture input(s) changed since the last generator run (first: $(@($stale | Sort-Object)[0])); run scripts/help/Generate-Help.ps1, then python scripts/help/finalize.py"
        if ($Release -and $AcceptStaleCaptures) { Write-Host "Capture freshness ACCEPTED BY THE OWNER (-AcceptStaleCaptures), not fixed: $reason" -ForegroundColor Yellow }
        elseif ($Release) { Add-CheckFinding -Severity fail -Name 'capture-stale' -Reason $reason }
        else { Write-Host "Capture freshness, judged at the release only: $reason" -ForegroundColor DarkGray }
    }
    # CONTEXT-HELP 0.2 item G (S0077): every help page carries noindex and none is in the sitemap. Both are written by the
    # help regeneration (HelpArtifacts.cs, finalize.py), a release-tier run, so between releases this is only reported.
    $unindexed = @($rootFiles | Where-Object { $_.name -like '*.html' -and [IO.File]::ReadAllText($_.fullPath) -notmatch '<meta name="robots" content="noindex">' })
    $listed = if ($fixedKinds[$sitemapPath] -ne 'none') { [regex]::Matches($tail[$sitemapPath],'<loc>[^<]*/help/[^<]*</loc>').Count } else { 0 }
    if ($unindexed.Count -gt 0 -or $listed -gt 0) {
        $reason = "$($unindexed.Count) help page(s) without noindex, $listed help address(es) in site/sitemap.xml; run scripts/help/Generate-Help.ps1, then python scripts/help/finalize.py"
        if ($Release) { Add-CheckFinding -Severity fail -Name 'help-indexed' -Reason $reason }
        else { Write-Host "Help search-engine rule, judged at the release only: $reason" -ForegroundColor DarkGray }
    }
    foreach ($css in $rootCss) {
        $text = [regex]::Replace($tail[$css.fullPath], '/\*[\s\S]*?\*/', '')
        if ($text -match '@import|url\(\s*["'']?https?://') { Add-CheckFinding -Severity fail -Name 'remote-css' -Reason $css.name }
    }
} catch {
    Add-CheckFinding -Severity notverified -Name 'help-input' -Reason $_.Exception.Message
}
Complete-Check
