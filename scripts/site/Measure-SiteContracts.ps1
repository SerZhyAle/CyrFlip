<#
.SYNOPSIS
    Measures the rendered site/ site against the rules of SITE-STRUCTURE and SITE-EXPERIENCE that a machine can
    read off a page (ticket S0049), and says which rules deviate and by how much.
.DESCRIPTION
    Serves site/ on a loopback port and loads every page in headless Chrome (an iframe at 360, 1920 and 2560 px,
    both themes): landmarks, headings, lang/dir, skip link, inline styles, contrast, touch targets, full width,
    the origins a page contacts and what the privacy page names, language-control targets, and - with the
    preference forced both ways - motion. A source pass reads the link graph, the sitemap, the forwarders and the
    page scripts. scripts/site/measure/ holds the pieces; nothing in site/ is written.

    What a browser cannot give is not measured here and stays manual (SITE-CHECKLIST): a real Tab walk (the
    automation key does not move focus), the accessible names a screen reader announces, the published host's
    answers, and every box that reads text for meaning (SITE-REPRESENTATION).

    Operator-typed (scripts/checks/check-placement.jsonl): it needs a browser, so no runner of the build or CI calls
    it. Verdict per CHECK-VERDICT: a rule that deviates is an advisory (exit 3) while the deviation is a dated
    exception in the contracts registry, and a failure (exit 1) with -Strict; a run that could not measure is
    NOT VERIFIED (exit 2).
.PARAMETER KitSha256
    The SHA-256 of the catalog's current kit file; without it the kit is not compared (SITE-EXPERIENCE rule 1).
.PARAMETER DeclaredOrigins
    The third-party hosts the product declares (SITE-EXPERIENCE rule 14).
.PARAMETER Strict
    A deviating rule fails instead of advising.
#>
[CmdletBinding()]
param(
    [string]$KitSha256 = '-',
    [string[]]$DeclaredOrigins = @('api.github.com'),
    [string]$SiteBase = 'https://serzhyale.github.io/CyrFlip/',
    [string]$Chrome,
    [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'cyrflip-site-measure'),
    [int]$TimeoutSeconds = 420,
    [string[]]$Pages,
    [switch]$Strict
)

Import-Module "$PSScriptRoot/../checks/CheckVerdict.psm1" -Force
Set-CheckSubject 'site-measurement'
$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path "$PSScriptRoot/../..").Path
. (Join-Path $repo 'scripts\FileDoCli.ps1')
$docs = Join-Path $repo 'site'
$measure = Join-Path $PSScriptRoot 'measure'
$python = (Get-Command python, py -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $Chrome) {
    $chromeCandidates = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
        "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe") | Where-Object { $_ }
    if ($chromeCandidates.Count -gt 0) {
        $chromeExists = Test-FileDoPaths -Path $chromeCandidates
        $Chrome = $chromeCandidates | Where-Object { $chromeExists[$_] -ne 'none' } | Select-Object -First 1
    }
}
if (-not $python) { Add-CheckFinding -Severity notverified -Name 'python' -Reason 'python not found on PATH' }
if (-not $Chrome) { Add-CheckFinding -Severity notverified -Name 'chrome' -Reason 'no Chrome or Edge found; pass -Chrome' }
if (-not $python -or -not $Chrome) { Complete-Check }

New-FileDoDirectory -Path $OutDir -Permanent
foreach ($stale in 'static', 'full', 'motion', 'motion-baseline', 'findings') { Remove-FileDoItem -Path (Join-Path $OutDir "$stale.json") -Permanent -IgnoreErrors }

$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
$base = "http://127.0.0.1:$port"

$allPagePaths = @(Get-FileDoList -Path $docs -Name '*.html' -Type file -Recurse | ForEach-Object { $_.path } | Sort-Object)
if ($Pages.Count -gt 0) {
    $missing = @($Pages | Where-Object { $allPagePaths -notcontains $_ })
    if ($missing.Count -gt 0) {
        Add-CheckFinding -Severity notverified -Name 'requested-pages' -Reason "Unknown pages: $($missing -join ', ')"
        Complete-Check
    }
    $selectedPagePaths = @($Pages | Select-Object -Unique)
    Write-Host "Requested browser sample: $($selectedPagePaths -join ', '); this is not full-corpus evidence."
}
else { $selectedPagePaths = $allPagePaths }
$pagesJsonPath = Join-Path $OutDir 'pages.json'
$pagesJsonEnc = [Text.UTF8Encoding]::new($PSVersionTable.PSVersion.Major -lt 6)
Write-FileDoText -Path $pagesJsonPath -Content ((ConvertTo-Json -InputObject @($selectedPagePaths)) + [Environment]::NewLine) -Encoding $pagesJsonEnc

$server = $null
$browsers = @()
try {
    & $python (Join-Path $measure 'measure-static.py') $docs (Join-Path $OutDir 'static.json') $SiteBase
    if ($LASTEXITCODE -ne 0) { throw 'the source pass failed' }

    $server = Start-Process -FilePath $python -ArgumentList @((Join-Path $measure 'measure-server.py'), $port, $docs, $OutDir, $SiteBase) -WindowStyle Hidden -PassThru
    $up = $false
    for ($i = 0; $i -lt 40 -and -not $up; $i++) {
        try { $up = (Invoke-WebRequest "$base/harness/measure-run.html" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200 } catch { Start-FileDoDelay -Milliseconds 250 }
    }
    if (-not $up) { throw 'the local server did not answer' }

    $passes = @(
        @{ name = 'full'; mode = 'full'; flag = $null },
        @{ name = 'motion'; mode = 'motion'; flag = '--force-prefers-reduced-motion' },
        @{ name = 'motion-baseline'; mode = 'motion'; flag = '--force-prefers-no-reduced-motion' })
    foreach ($pass in $passes) {
        $profileDir = Join-Path $OutDir "chrome-$($pass.name)"
        $argList = @('--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', "--user-data-dir=$profileDir", '--window-size=2600,1500')
        if ($pass.flag) { $argList += $pass.flag }
        $argList += "$base/harness/measure-run.html?mode=$($pass.mode)&name=$($pass.name)"
        $proc = Start-Process -FilePath $Chrome -ArgumentList $argList -WindowStyle Hidden -PassThru
        $browsers += $proc
        $result = Join-Path $OutDir "$($pass.name).json"
        [void](Wait-FileDoPath -Path $result -Condition exists -Timeout "${TimeoutSeconds}s")
        try { Stop-FileDoProcess -Id $proc.Id -Name $proc.ProcessName -Tree } catch { }
        if ((Test-FileDoPaths -Path @($result))[$result] -eq 'none') { Add-CheckFinding -Severity notverified -Name "pass-$($pass.name)" -Reason "headless browser produced no result within $TimeoutSeconds s" }
    }

    $fullResult = Join-Path $OutDir 'full.json'
    if ((Test-FileDoPaths -Path @($fullResult))[$fullResult] -ne 'none') {
        & $python (Join-Path $measure 'measure-report.py') $OutDir (Join-Path $docs 'assets/sza-kit.css') $KitSha256 ($DeclaredOrigins -join ',') ([Uri]$SiteBase).Host
        if ($LASTEXITCODE -ne 0) { throw 'the report pass failed' }
        $severity = if ($Strict) { 'fail' } else { 'advisory' }
        $findingsPath = Join-Path $OutDir 'findings.json'
        foreach ($f in ((Read-FileDoFiles -Path @($findingsPath) -As Raw)[$findingsPath] | ConvertFrom-Json)) {
            if ($null -eq $f.ok) { Add-CheckFinding -Severity notverified -Name "$($f.rule) $($f.group)" -Reason $f.text }
            elseif (-not $f.ok) { Add-CheckFinding -Severity $severity -Name "$($f.rule) $($f.group)" -Reason $f.text }
        }
    }
}
catch {
    Add-CheckFinding -Severity notverified -Name 'measurement' -Reason $_.Exception.Message
}
finally {
    if ($server) { try { Stop-FileDoProcess -Id $server.Id -Name $server.ProcessName } catch { } }
    foreach ($b in $browsers) { try { Stop-FileDoProcess -Id $b.Id -Name $b.ProcessName -Tree } catch { } }
    foreach ($pass in 'full', 'motion', 'motion-baseline') { Remove-FileDoItem -Path (Join-Path $OutDir "chrome-$pass") -Permanent -IgnoreErrors }
}
Complete-Check
