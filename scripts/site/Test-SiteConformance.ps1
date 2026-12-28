<#
.SYNOPSIS
    Verifies site conformance with PAGE-CONTENT 1.1, PAGE-STYLE 1.0, and SITE-FAMILY-MAP 1.1 contracts.
.DESCRIPTION
    Checks all acceptance criteria A1-A15 from PLAN/S0017_contract-product-web-pages-sync.md across
    rendered HTML pages, stylesheets, assets, READMEs, and pointer files.
.PARAMETER Online
    When specified, queries served resources via HTTP to verify published assets.
.PARAMETER Manual
    When specified, prints reminders for manual visual and browser checks.
#>
[CmdletBinding()]
param(
    [switch]$Online,
    [switch]$Manual
)

Import-Module "$PSScriptRoot/../checks/CheckVerdict.psm1" -Force
Set-CheckSubject "site-conformance"

$ErrorActionPreference = 'Stop'
$script:failures = 0
$script:passes = 0

function Assert-Check {
    param(
        [string]$Name,
        [bool]$Condition,
        [string]$Message = ''
    )
    if ($Condition) {
        Write-Host "  [PASS] $Name" -ForegroundColor Green
        $script:passes++
    } else {
        Write-Host "  [FAIL] ${Name}: $Message" -ForegroundColor Red
        Add-CheckFinding -Severity Fail -Name $Name -Reason $Message
        $script:failures++
    }
}

$repoRoot = (Resolve-Path "$PSScriptRoot/../..").Path
. (Join-Path $repoRoot 'scripts\FileDoCli.ps1')
Push-Location $repoRoot

try {
    Write-Host "Running CyrFlip Site Conformance Checks (S0017)...`n" -ForegroundColor Cyan

    $uikitCheckPaths = @($uikitFiles | ForEach-Object { "site/assets/uikit/$_", "site/help/uikit/$_" }) + @('site/en/index.html')
    $siteExists = Test-FileDoPaths -Path $uikitCheckPaths

    # Batch-read all site HTML and static files once through FileDoCli (CYRFLP-0549).
    $allSiteHtml = @(Get-FileDoList -Path "site" -Name '*.html' -Type file -Recurse)
    $allHtml = @($allSiteHtml | Where-Object {
        $_.fullPath -notmatch '[\\/]help[\\/]' -and
        $_.fullPath -notmatch '[\\/]en[\\/]index\.html'
    })
    $landingPages = @(
        "site/index.html",
        "site/ru/index.html",
        "site/uk/index.html",
        "site/ar/index.html",
        "site/bn/index.html",
        "site/de/index.html",
        "site/es/index.html",
        "site/fr/index.html",
        "site/hi/index.html",
        "site/it/index.html",
        "site/pt/index.html",
        "site/ur/index.html",
        "site/zh/index.html"
    )
    $preloadPaths = [System.Collections.Generic.List[string]]::new()
    $preloadSeen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $fixedReadPaths = @(
        '.gitattributes',
        'site/assets/uikit/VERSION.json',
        'site/style.css',
        'site/assets/sza-kit.css',
        'site/404.html',
        'README.md',
        'README_RU.md',
        'README_UK.md'
    ) + $landingPages
    if ($siteExists['site/en/index.html'] -ne 'none') { $fixedReadPaths += 'site/en/index.html' }
    foreach ($p in $fixedReadPaths) {
        $full = ConvertTo-FileDoFullPath $p
        if ($preloadSeen.Add($full)) { $preloadPaths.Add($full) }
    }
    foreach ($h in $allSiteHtml) {
        $full = ConvertTo-FileDoFullPath $h.fullPath
        if ($preloadSeen.Add($full)) { $preloadPaths.Add($full) }
    }
    $script:fileTexts = Read-FileDoFiles -Path $preloadPaths.ToArray() -As Raw
    function Get-LoadedText([string]$Path) {
        $full = ConvertTo-FileDoFullPath $Path
        if (-not $script:fileTexts.ContainsKey($full)) {
            $loaded = Read-FileDoFiles -Path @($full) -As Raw
            $script:fileTexts[$full] = $loaded[$full]
        }
        return $script:fileTexts[$full]
    }

    # A1. Vendored sza-kit.css (PAGE-STYLE 3.19) & Sza.UiKit.Web 0.1.0
    Write-Host "=== A1. sza-kit.css & Sza.UiKit.Web Vendoring & .gitattributes ===" -ForegroundColor Yellow
    $gitAttrContent = Get-LoadedText ".gitattributes"
    $hasKitNoText = ($gitAttrContent -match 'site/assets/sza-kit\.css\s+-text') -and ($gitAttrContent -match 'site/help/sza-kit\.css\s+-text')
    Assert-Check "sza-kit.css (assets & help) has -text in .gitattributes" $hasKitNoText "Missing '-text' attribute in .gitattributes"
    $hasUikitNoText = ($gitAttrContent -match 'site/assets/uikit/\*\*\s+-text') -and ($gitAttrContent -match 'site/help/uikit/\*\*\s+-text')
    Assert-Check "Sza.UiKit.Web folders have -text in .gitattributes" $hasUikitNoText "Missing uikit '-text' attributes in .gitattributes"

    $kitPath = "site/assets/sza-kit.css"
    $hash = Get-FileDoMd5 -Path $kitPath
    $expectedHash = "949ea22b1c6431234bb1856068dc5555"
    Assert-Check "sza-kit.css md5 is $expectedHash" ($hash -eq $expectedHash) "Found hash $hash"
    $expectedSha256 = '928a87116d52188c22d516c434f2b462d986698287d36c42f7859bca5dfcd710'
    $kitSha256 = Get-FileDoSha256 -Path $kitPath
    Assert-Check 'site/assets/sza-kit.css matches PAGE-STYLE 3.19 SHA-256' ($kitSha256 -eq $expectedSha256) "Found $kitSha256"
    $helpKitSha256 = Get-FileDoSha256 -Path 'site/help/sza-kit.css'
    Assert-Check 'site/help/sza-kit.css matches PAGE-STYLE 3.19 SHA-256' ($helpKitSha256 -eq $expectedSha256) "Found $helpKitSha256"

    $uikitFiles = @('tokens.css', 'glyphs.css', 'sza-uikit.css', 'sza-uikit.js', 'sza-uikit.mjs', 'VERSION.json', 'LICENSE.txt', 'COVERAGE.md')
    $assetUikitHashes = Get-FileDoDirSha256Map -Path 'site/assets/uikit'
    $helpUikitHashes = Get-FileDoDirSha256Map -Path 'site/help/uikit'
    $uikitParity = $true
    $uikitDetail = @()
    foreach ($uf in $uikitFiles) {
        $aPath = "site/assets/uikit/$uf"
        $hPath = "site/help/uikit/$uf"
        if ($siteExists[$aPath] -eq 'none' -or $siteExists[$hPath] -eq 'none') {
            $uikitParity = $false
            $uikitDetail += "missing:$uf"
            continue
        }
        $aHash = if ($assetUikitHashes.ContainsKey($uf)) { $assetUikitHashes[$uf] } else { Get-FileDoSha256 -Path $aPath }
        $hHash = if ($helpUikitHashes.ContainsKey($uf)) { $helpUikitHashes[$uf] } else { Get-FileDoSha256 -Path $hPath }
        if ($aHash -ne $hHash) {
            $uikitParity = $false
            $uikitDetail += "mismatch:$uf"
        }
    }
    Assert-Check 'All 8 Sza.UiKit.Web files match byte-for-byte in site/assets/uikit and site/help/uikit' $uikitParity ($uikitDetail -join ', ')
    $stamp = Get-LoadedText 'site/assets/uikit/VERSION.json' | ConvertFrom-Json
    $stampOk = ($stamp.library -eq 'Sza.UiKit.Web') -and ($stamp.version -eq '0.1.0') -and ($stamp.governingContract -eq 'PAGE-STYLE 3.15')
    Assert-Check 'Sza.UiKit.Web VERSION.json stamp matches 0.1.0 / PAGE-STYLE 3.15' $stampOk "Got $($stamp.library) $($stamp.version) ($($stamp.governingContract))"

    if ($Online) {
        try {
            $onlineUrl = "https://serzhyale.github.io/CyrFlip/assets/sza-kit.css"
            $onlineBytes = (Invoke-WebRequest -Uri $onlineUrl -UseBasicParsing).Content
            if ($onlineBytes -is [string]) {
                $onlineBytes = [System.Text.Encoding]::UTF8.GetBytes($onlineBytes)
            }
            $md5 = [System.Security.Cryptography.MD5]::Create()
            $onlineHash = [System.BitConverter]::ToString($md5.ComputeHash($onlineBytes)).Replace("-", "").ToLower()
            Assert-Check "Served sza-kit.css matches reference md5" ($onlineHash -eq $expectedHash) "Online hash $onlineHash"
        } catch {
            Assert-Check "Served sza-kit.css reachable" $false $_.Exception.Message
        }
    }

    # A2. sza-lang Normalization
    Write-Host "`n=== A2. sza-lang Forward-Tolerant Normalization ===" -ForegroundColor Yellow
    $indexPath = "site/index.html"
    $indexContent = Get-LoadedText $indexPath
    $hasNormalizingScript = ($indexContent -match "l==='uk'") -and ($indexContent -match "l='ua'") -and ($indexContent -match "l!=='ru'&&l!=='en'&&l!=='ua'")
    Assert-Check "index.html normalizes 'uk' -> 'ua' and validates ru|en|ua" $hasNormalizingScript "Normalization logic missing or altered"

    # A3 & A4. Family Grid across 13 Landing Pages
    Write-Host "`n=== A3 & A4. Family Grid (16 Sibling Tools) across 13 Landing Pages ===" -ForegroundColor Yellow
    $expectedSiblings = @(
        "https://fastmediasorter.sza.od.ua/",
        "https://serzhyale.github.io/FastMediaSorter_Lite/",
        "https://serzhyale.github.io/FastMediaSorter_WEB/",
        "https://serzhyale.github.io/doc-html-translate/",
        "https://serzhyale.github.io/FileDO/",
        "https://serzhyale.github.io/universal-agent-kit/",
        "https://serzhyale.github.io/OneClickRunner/",
        "https://serzhyale.github.io/StreamsPlayer/",
        "https://serzhyale.github.io/StreamsPlayer_Android/",
        "https://serzhyale.github.io/DeviceInfo_Android/",
        "https://serzhyale.github.io/Tourist_Android/",
        "https://serzhyale.github.io/Filler_Android/",
        "https://knc.sza.od.ua/",
        "https://serzhyale.github.io/sza-windows-suite/",
        "https://serzhyale.github.io/internal_IP_manager/",
        "https://sza.od.ua"
    )
    foreach ($lp in $landingPages) {
        $c = Get-LoadedText $lp
        $hasGrid = $c -match 'class="tools-grid"'
        $gridLinks = [regex]::Matches($c, 'href="([^"]+)"') | ForEach-Object { $_.Groups[1].Value } | Where-Object {
            $expectedSiblings -contains $_
        }
        $count = ($gridLinks | Select-Object -Unique).Count
        Assert-Check "$lp has tools-grid with 16 family links" ($hasGrid -and $count -eq 16) "Found $count family links in $lp"
    }

    # A5. Pre-paint Script Resolver Order (52 Rendered HTML Pages)
    Write-Host "`n=== A5. Pre-paint Script Preceding Stylesheet in All 52 Rendered Pages ===" -ForegroundColor Yellow
    Assert-Check "Found 52 rendered HTML pages (51 plus the not-found page)" ($allHtml.Count -eq 52) "Found $($allHtml.Count) rendered pages"
    foreach ($h in $allHtml) {
        $c = Get-LoadedText $h.fullPath
        $scriptPos = $c.IndexOf('<script')
        $linkPos = $c.IndexOf('<link rel="stylesheet"')
        $ok = ($scriptPos -ge 0) -and ($linkPos -ge 0) -and ($scriptPos -lt $linkPos)
        Assert-Check "$($h.fullPath.Substring($repoRoot.Length + 1)) pre-paint script before stylesheet" $ok "scriptPos=$scriptPos, linkPos=$linkPos"
    }

    # A6. Copy Button Fallback & Localization
    Write-Host "`n=== A6. Copy Button Parity across 13 Landing Pages ===" -ForegroundColor Yellow
    foreach ($lp in $landingPages) {
        $c = Get-LoadedText $lp
        $hasExecCommand = $c -match 'execCommand'
        $hasDoneClass = $c -match '\.classList\.add\(''done''\)'
        Assert-Check "$lp has fallback copy and .done class" ($hasExecCommand -and $hasDoneClass) "Missing fallback or done class"
    }

    # A7. Standalone EN Redirect Stub
    Write-Host "`n=== A7. site/en/index.html Redirect Stub ===" -ForegroundColor Yellow
    $enStub = "site/en/index.html"
    $hasEnStub = ($siteExists[$enStub] -ne 'none')
    if ($hasEnStub) {
        $stubContent = Get-LoadedText $enStub
        $setsEn = $stubContent -match "localStorage\.setItem\('sza-lang',\s*'en'\)"
        $redirects = $stubContent -match 'location\.replace\('
        Assert-Check "site/en/index.html sets sza-lang=en and redirects" ($setsEn -and $redirects) "Stub logic incorrect"
    } else {
        Assert-Check "site/en/index.html exists" $false "File not found"
    }

    # A8. No Unversioned Releases Href in docs. Since S0124 the rule matches the release-facts model
    # (S0024 F16, owner decision 2026-11-10; SITE-CHECKLIST section G, EX 0.6 item E): the landings
    # state the release with the versioned /releases/tag/v<version> and /releases/download/v<version>/...
    # points beside the durable /releases/latest point, and only the bare, unversioned listing page
    # is refused.
    Write-Host "`n=== A8. Release Links Point to a Versioned Release or /latest ===" -ForegroundColor Yellow
    $allDocsHtml = $allSiteHtml
    $badReleases = @()
    foreach ($h in $allDocsHtml) {
        $c = Get-LoadedText $h.fullPath
        $matches = [regex]::Matches($c, 'href="https://github\.com/SerZhyAle/CyrFlip/releases(?!/latest"|/tag/v[0-9][a-zA-Z0-9_\-\.]*"|/download/v[0-9][a-zA-Z0-9_\-\.]*/[^"]*")[^"]*"')
        if ($matches.Count -gt 0) {
            $badReleases += $h.fullPath
        }
    }
    Assert-Check "No unpinned /releases href in docs" ($badReleases.Count -eq 0) "Found bad links in: $($badReleases -join ', ')"

    # A9. Monochrome Brand Header (No brand-icon)
    Write-Host "`n=== A9. Monochrome Brand Header (No brand-icon) ===" -ForegroundColor Yellow
    $hasBrandIcon = @()
    foreach ($h in $allDocsHtml) {
        if ((Get-LoadedText $h.fullPath) -match 'brand-icon') {
            $hasBrandIcon += $h.fullPath
        }
    }
    Assert-Check "No brand-icon class in docs/*.html" ($hasBrandIcon.Count -eq 0) "Found brand-icon in: $($hasBrandIcon -join ', ')"

    # A10. Expand All / Collapse All on site/index.html
    Write-Host "`n=== A10. Expand / Collapse All Controls in index.html ===" -ForegroundColor Yellow
    $hasExpand = ($indexContent -match 'id="expandAll"') -and ($indexContent -match 'id="collapseAll"')
    $hasDetails00 = $indexContent -match '<span class="secnum">00</span>'
    $hasDetails03 = $indexContent -match '<span class="secnum">03</span>'
    Assert-Check "index.html has expand/collapse controls and 00-03 details" ($hasExpand -and $hasDetails00 -and $hasDetails03) "Missing controls or details 00-03"

    # A11. Landing Copy: Audience, Outcome Cards <= 6, Caveats
    Write-Host "`n=== A11. Landing Copy Outcome Regrouping (<= 6 Cards) & Caveat ===" -ForegroundColor Yellow
    foreach ($lp in $landingPages) {
        $c = Get-LoadedText $lp
        $cardMatches = [regex]::Matches($c, 'class="card"')
        $cardCount = $cardMatches.Count
        $hasCaveat = ($c -match 'class="whatfor"') -and ($c -match 'trust\.html')
        Assert-Check "$lp has <= 6 cards (found $cardCount) and unsigned caveat" ($cardCount -le 6 -and $hasCaveat) "Cards=$cardCount, Caveat=$hasCaveat"
    }

    # A12. Share-card tags are static on every landing (a script that rewrites them shows scrapers and visitors two texts)
    Write-Host "`n=== A12. Static OG/Twitter Metadata on the Landing Pages ===" -ForegroundColor Yellow
    foreach ($lp in $landingPages) {
        $c = Get-LoadedText $lp
        $hasTags = ($c -match 'property="og:title"') -and ($c -match 'property="og:description"') -and ($c -match 'name="twitter:title"')
        $rewrites = ($c -match 'setLang') -or ($c -match 'META\s*=\s*\{') -or ($c -match "querySelector\('meta\[property=""og:")
        Assert-Check "$lp carries og/twitter tags and no script rewrites them" ($hasTags -and -not $rewrites) "Tags=$hasTags, Rewrites=$rewrites"
    }

    # A13. Touch Targets (44px) & Prefers-Reduced-Motion
    Write-Host "`n=== A13. Touch Targets (44px) & Reduced Motion ===" -ForegroundColor Yellow
    $cssContent = Get-LoadedText "site/style.css"
    $hasCoarseMedia = ($cssContent -match 'pointer:\s*coarse') -and ($cssContent -match 'min-height:\s*44px')
    $hasReducedMotion = $indexContent -match 'prefers-reduced-motion'
    Assert-Check "site/style.css has pointer:coarse 44px rule and index.html respects reduced motion" ($hasCoarseMedia -and $hasReducedMotion) "CSS or JS rule missing"

    # A14. Privacy Pages Language Links (13 Hreflangs & 13-Locale Langbar)
    Write-Host "`n=== A14. 13 Hreflangs and 13-Locale Langbar on All 13 Privacy Pages ===" -ForegroundColor Yellow
    $privacyPages = @($allSiteHtml | Where-Object { $_.name -ieq 'privacy.html' })
    Assert-Check "Found 13 privacy pages" ($privacyPages.Count -eq 13) "Found $($privacyPages.Count) pages"
    foreach ($pp in $privacyPages) {
        $c = Get-LoadedText $pp.fullPath
        $hreflangCount = ([regex]::Matches($c, '<link rel="alternate" hreflang="(?!x-default")')).Count
        $hasXDefault = $c -match '<link rel="alternate" hreflang="x-default" href="https://serzhyale\.github\.io/CyrFlip/privacy\.html">'
        $hasLangbar = $c -match '<nav class="langbar"'
        Assert-Check "$($pp.fullPath.Substring($repoRoot.Length + 1)) has 13 hreflangs, x-default and langbar" ($hreflangCount -eq 13 -and $hasXDefault -and $hasLangbar) "Hreflangs=$hreflangCount, XDefault=$hasXDefault, Langbar=$hasLangbar"
    }

    # A15. READMEs: No 'Related project' & Author section
    Write-Host "`n=== A15. READMEs Integrity (No Related project heading) ===" -ForegroundColor Yellow
    $readmes = @("README.md", "README_RU.md", "README_UK.md")
    foreach ($r in $readmes) {
        $c = Get-LoadedText $r
        $hasRelated = $c -match '(?m)^##\s*(Related project|Связанный проект|Пов''язаний проєкт)'
        $hasAuthorHub = $c -match 'sza\.od\.ua'
        Assert-Check "$r has no Related project heading and references sza.od.ua" (-not $hasRelated -and $hasAuthorHub) "Related heading found or sza.od.ua missing"
    }

    # A16. S0052 offline gates apply to every published HTML file, including forwarders.
    Write-Host "`n=== A16. Site Experience Source Gates ===" -ForegroundColor Yellow
    $experienceErrors = @{
        main = @(); h1 = @(); skip = @(); locale = @(); inline = @(); nav = @(); headings = @()
    }
    # PAGE-STYLE 3.1 consolidation item 4: offline context help has its own frame and
    # no script. scripts/help/Test-ContextHelp.ps1 checks that corpus in build/preflight.
    foreach ($page in @($allSiteHtml | Where-Object { $_.fullPath -notmatch '[\\/]help[\\/]' })) {
        $html = Get-LoadedText $page.fullPath
        $name = $page.fullPath.Substring($repoRoot.Length + 1)
        $mainTags = [regex]::Matches($html, '<main\b[^>]*>')
        if ($mainTags.Count -ne 1 -or $mainTags[0].Value -notmatch '\bid="main-content"' -or
            [regex]::Matches($html, '</main>').Count -ne 1) { $experienceErrors.main += $name }
        if ([regex]::Matches($html, '<h1\b').Count -ne 1) { $experienceErrors.h1 += $name }
        if ($html -notmatch '<body>\s*<a\b[^>]*class="skip-link"[^>]*href="#main-content"') { $experienceErrors.skip += $name }
        $pageDir = [IO.Path]::GetDirectoryName($page.fullPath)
        $expectedLang = if ($pageDir -eq (Join-Path $repoRoot 'site')) { 'en' } else { [IO.Path]::GetFileName($pageDir) }
        $htmlTag = [regex]::Match($html, '<html\b[^>]*>').Value
        if ($htmlTag -notmatch "\blang=`"$expectedLang`"" -or
            (($expectedLang -in @('ar', 'ur')) -ne ($htmlTag -match '\bdir="rtl"'))) { $experienceErrors.locale += $name }
        if ($html -match '<[a-zA-Z][^>]*\sstyle\s*=') { $experienceErrors.inline += $name }
        foreach ($nav in [regex]::Matches($html, '<nav\b[^>]*>')) {
            if ($nav.Value -notmatch '\baria-label(?:ledby)?="[^\"]+"') { $experienceErrors.nav += $name }
        }
        $previousLevel = 0
        foreach ($heading in [regex]::Matches($html, '<h([1-6])\b')) {
            $level = [int]$heading.Groups[1].Value
            if ($level -gt $previousLevel + 1) { $experienceErrors.headings += $name; break }
            $previousLevel = $level
        }
    }
    foreach ($rule in @('main', 'h1', 'skip', 'locale', 'inline', 'nav', 'headings')) {
        Assert-Check "All HTML pages pass $rule source gate" ($experienceErrors[$rule].Count -eq 0) ($experienceErrors[$rule] -join ', ')
    }
    $wrapperCaps = [regex]::Matches($cssContent, '(?s)([^{}]+)\{([^{}]*)\}') | Where-Object {
        $_.Groups[1].Value -match '(?<![\w-])(?:\.wrap|\.container|\.site-header|main|body|html)\s*(?:,|$)' -and
        ($_.Groups[2].Value -match 'max-width\s*:\s*(?!none\b)' -or $_.Groups[2].Value -match 'margin(?:-inline)?\s*:[^;{}]*\bauto\b')
    }
    Assert-Check 'Page stylesheet does not cap or center page wrappers' ($wrapperCaps.Count -eq 0) ($wrapperCaps.Value -join ', ')

    # A17. PAGE-STYLE 4.3 (3.14, CYRFLP-0152): icon-only theme button across all 52 rendered HTML pages.
    Write-Host "`n=== A17. Icon-Only Theme Toggle (PAGE-STYLE 3.14) ===" -ForegroundColor Yellow
    $appThemePath = 'M12 22c5.52 0 10-4.48 10-10S17.52 2 12 2 2 6.48 2 12s4.48 10 10 10zm1-17.93c3.94.49 7 3.85 7 7.93s-3.05 7.44-7 7.93V4.07z'
    $themeErrors = @{ markup = @(); svg = @(); unicode = @(); runtime = @() }
    foreach ($h in $allHtml) {
        $c = Get-LoadedText $h.fullPath
        $name = $h.fullPath.Substring($repoRoot.Length + 1)
        if ($c -match [char]0x25D0) { $themeErrors.unicode += $name }
        $mBtn = [regex]::Match($c, '<button\s+type="button"\s+class="theme-btn"\s+id="themeBtn"\s+aria-label="([^"]+)"\s+title="([^"]+)">(.*?)</button>', 'Singleline')
        if (-not $mBtn.Success -or [string]::IsNullOrWhiteSpace($mBtn.Groups[1].Value) -or [string]::IsNullOrWhiteSpace($mBtn.Groups[2].Value)) {
            $themeErrors.markup += $name
        }
        else {
            $inner = $mBtn.Groups[3].Value
            $plainText = ([regex]::Replace($inner, '<[^>]+>', '')).Trim()
            if ($inner -notmatch [regex]::Escape($appThemePath) -or $plainText.Length -ne 0) {
                $themeErrors.svg += $name
            }
        }
        if ($c -notmatch "themeBtn\.setAttribute\('aria-label'," -or $c -notmatch "themeBtn\.setAttribute\('title',") {
            $themeErrors.runtime += $name
        }
    }
    Assert-Check 'No retired U+25D0 glyph in rendered pages' ($themeErrors.unicode.Count -eq 0) ($themeErrors.unicode -join ', ')
    Assert-Check 'Theme toggle carries type=button, aria-label and title on all 52 pages' ($themeErrors.markup.Count -eq 0) ($themeErrors.markup -join ', ')
    Assert-Check 'Theme toggle renders icon-only catalog app.theme SVG on all 52 pages' ($themeErrors.svg.Count -eq 0) ($themeErrors.svg -join ', ')
    Assert-Check 'Theme toggle runtime script updates both aria-label and title on all 52 pages' ($themeErrors.runtime.Count -eq 0) ($themeErrors.runtime -join ', ')
    $notFoundContent = Get-LoadedText 'site/404.html'
    Assert-Check 'site/404.html refreshes theme labels on language switch' ($notFoundContent -match '(?s)function setLang\(l\)\{.*?themeMeta\(\);.*?\}') 'setLang missing themeMeta()'
    $kitCssText = [string](Get-LoadedText 'site/assets/sza-kit.css')
    $hasNativeThemeRules = ($kitCssText -match '\.theme-btn\{padding:0\}') -and
                           ($kitCssText -match '\.theme-btn svg\{width:var\(--ui-glyph\);height:var\(--ui-glyph\)\}')
    $hasRetiredAdapter = $cssContent -match 'body\s+\.theme-btn'
    Assert-Check 'Current sza-kit provides zero-padding square .theme-btn rules and site/style.css retires the S0076 adapter' ($hasNativeThemeRules -and -not $hasRetiredAdapter) "Native=$hasNativeThemeRules, RetiredAdapterPresent=$hasRetiredAdapter"

    # Summary
    Write-Host "`n========================================================" -ForegroundColor Cyan
    Write-Host "Site Conformance Results: $($script:passes) passed, $($script:failures) failed." -ForegroundColor $(if ($script:failures -eq 0) { 'Green' } else { 'Red' })
    Write-Host "========================================================`n" -ForegroundColor Cyan

    if ($Manual) {
        Write-Host "Manual Verification Checklist:" -ForegroundColor Magenta
        Write-Host "  1. View index.html in browser with sza-lang=uk, de, xx in localStorage."
        Write-Host "  2. Test theme switcher persistence across all 40 pages."
        Write-Host "  3. Verify touch target sizing (44px min) on 360px viewport."
        Write-Host "  4. Test keyboard focus outlines (:focus-visible) on all navigation controls.`n"
    }

    Complete-Check
} finally {
    Pop-Location
}
