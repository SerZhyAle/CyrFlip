# "Send logs to the author", end to end - the part xUnit cannot reach.
#
# SupportBundleTests proves what goes into the archive and MailSenderTests proves which rung of the
# ladder answers which MAPI code. Neither can prove the one thing that matters at the end: that a
# real mail client opened with the archive actually attached. That needs a human at the keyboard, so
# this script does the mechanical half and tells you exactly what to look at for the rest.
#
#   .\scripts\uitest\Test-SupportBundle.ps1              # you press the button, it checks the result
#   .\scripts\uitest\Test-SupportBundle.ps1 -NoUi        # it builds the bundle itself, no clicking
#
# -NoUi drives SupportBundle.CreateDefault in the built exe by reflection, against the real log
# folder and the real registry - so the disk half (whitelist, tail, report, retention) is verifiable
# unattended, and the mail half stays the human's. It runs that part through Windows PowerShell,
# because loading a net48 WinExe into pwsh 7 is not something to rely on.
#
# What it does:
#   1. reports whether a clipboard-history.log exists at all - if it does not, this run cannot prove
#      the exclusion rule and says so instead of printing a green tick for a vacuous check;
#   2. waits for a new archive to appear in the reports folder while you press the button;
#   3. opens the archive and checks the whole listing: report.txt present, clipboard-history.log
#      absent, truncation markers where a file was cut, and no more than five archives left over;
#   4. prints report.txt's head so you can see what is about to leave the machine.
#
# It deliberately never injects a canary into clipboard-history.log: that file is the user's real
# clipboard history, and writing test junk into it would corrupt what the app reads back.
[CmdletBinding()]
param(
    [int]$WaitSeconds = 180,
    [switch]$NoUi,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
# Windows PowerShell needs the assembly loaded by name; pwsh 7 already has ZipFile in the runtime
# and answers "cannot find the type" to the same call, so a failure here is not fatal.
try { Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction Stop } catch { }

Import-Module (Join-Path $PSScriptRoot 'CyrFlip.UiTest.psm1') -Force
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts\checks\CheckVerdict.psm1') -Force

$defaultExe = Join-Path $repo "src\CyrFlip\bin\$Configuration\net48\CyrFlip_x86.exe"
$banner = Get-CyrFlipSubjectBanner -ExePath $defaultExe
Set-CheckSubject "uitest/Test-SupportBundle $($banner.SubjectAxis)"
Write-Host "Subject: $($banner.BannerText)" -ForegroundColor Cyan

$dataFolder = Get-CyrFlipDataFolder   # portable, Store (S0016) or a pre-S0016 Store build
$packaged = $dataFolder.Packaged
$logDir = $dataFolder.Path

$reportsDir = Join-Path $logDir 'reports'

"log folder        : $logDir$(if ($packaged) { '  (MSIX layout)' })"
"reports folder    : $reportsDir"

$history = Join-Path $logDir 'clipboard-history.log'
$initPaths = if ($NoUi) { @($history, $reportsDir, $defaultExe) } else { @($history, $reportsDir) }
$initState = Test-FileDoPaths -Path $initPaths
if ($initState[$history] -ne 'none') {
    $size = (Get-FileDoPathInfo -Path $history)[$history].sizeBytes
    "clipboard history : present ($size bytes) - the exclusion check below is meaningful"
} else {
    Write-Warning 'clipboard-history.log is absent: the exclusion check cannot fail in this run.'
    Write-Warning 'Enable the clipboard manager, copy something, then run this script again.'
    Add-CheckFinding -Severity notverified -Name 'clipboard-history-absent' -Reason 'clipboard-history.log is absent: exclusion check cannot fail in this run'
}

$before = @()
if ($initState[$reportsDir] -ne 'none') { $before = @(Get-FileDoList -Path $reportsDir -Name 'CyrFlip-logs-*.zip' -Type file) }
$beforePaths = @($before | ForEach-Object { $_.fullPath })
"archives before   : $($before.Count)"

''
if ($NoUi) {
    $exe = [System.IO.Path]::GetFullPath($defaultExe)
    if ($initState[$defaultExe] -eq 'none') { throw "Build it first - not found: $exe" }
    "driving           : $exe (reflection, no UI)"

    # SupportBundle is internal, so this goes through reflection; AppConfig.Load() is what the live
    # app hands it, registry and all, which is the point of running against the real machine.
    $driver = @"
`$ErrorActionPreference = 'Stop'
`$asm = [Reflection.Assembly]::LoadFrom('$exe')
`$flags = [Reflection.BindingFlags]'Public,NonPublic,Static'
`$config = `$asm.GetType('CyrFlip.AppConfig').GetMethod('Load', `$flags).Invoke(`$null, @())
`$result = `$asm.GetType('CyrFlip.SupportBundle').GetMethod('CreateDefault', `$flags).Invoke(`$null, @(`$config, [DateTime]::Now))
`$result.GetType().GetField('ArchivePath').GetValue(`$result)
"@
    $driverFile = Join-Path ([System.IO.Path]::GetTempPath()) ('cyrflip-bundle-' + [Guid]::NewGuid().ToString('N') + '.ps1')
    Write-FileDoText -Path $driverFile -Content $driver
    try {
        $created = & "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File $driverFile
        if ($LASTEXITCODE -ne 0) { throw "the driver exited with $LASTEXITCODE" }
    } finally {
        Remove-FileDoItem -Path $driverFile -Permanent -IgnoreErrors
    }
    $made = [string]($created | Select-Object -Last 1)
    $madeInfo = (Get-FileDoPathInfo -Path $made)[$made]
    if ($madeInfo.kind -ne 'file') { throw "The driver left no archive at '$made'." }
    $fresh = [pscustomobject]@{ Name = [IO.Path]::GetFileName($made); Length = $madeInfo.sizeBytes; FullName = $made }
} else {
    'Now in CyrFlip: tray -> Settings -> "About and extras" -> "Send logs to the author..".'
    'Leave the dialog open when it appears - this script only needs the archive on disk.'
    ''

    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    $fresh = $null
    while ((Get-Date) -lt $deadline) {
        if ((Test-FileDoPaths -Path $reportsDir)[$reportsDir] -ne 'none') {
            $now = @(Get-FileDoList -Path $reportsDir -Name 'CyrFlip-logs-*.zip' -Type file)
            $new = @($now | Where-Object { $beforePaths -notcontains $_.fullPath })
            if ($new.Count -gt 0) {
                $picked = $new | Sort-Object modifiedUtc | Select-Object -Last 1
                $fresh = [pscustomobject]@{ Name = $picked.name; Length = $picked.sizeBytes; FullName = $picked.fullPath }
                break
            }
        }
        Start-Sleep -Milliseconds 500
    }

    if ($null -eq $fresh) { throw "No new archive appeared in $reportsDir within $WaitSeconds s." }
}

''
"archive           : $($fresh.Name)"
"size              : $([math]::Round($fresh.Length / 1KB, 1)) KB"

$archiveEntries = @(Get-FileDoArchiveEntries -Path $fresh.FullName | Where-Object { -not $_.dir })
$inspectDir = Join-Path ([IO.Path]::GetTempPath()) ("cyrflip-support-inspect-" + [Guid]::NewGuid().ToString('N'))
try {
    $names = @($archiveEntries | ForEach-Object { $_.path })
    'contents          :'
    foreach ($entry in $archiveEntries) {
        "                    {0,-26} {1,8} bytes" -f $entry.path, $entry.uncompressedSize
    }

    $failures = New-Object System.Collections.Generic.List[string]
    if ($names -notcontains 'report.txt') { $failures.Add('report.txt is missing from the archive') }
    if ($names -contains 'clipboard-history.log') { $failures.Add('CLIPBOARD HISTORY IS IN THE ARCHIVE - hard rule broken') }

    # A truncated file has to say so in its own first line; a silently shortened log reads as complete.
    $idx = 0
    foreach ($entry in $archiveEntries) {
        if ($entry.uncompressedSize -lt 400KB) { continue }
        $idx++
        $tmpLog = Join-Path $inspectDir "cap-$idx.log"
        Expand-FileDoArchiveEntry -Path $fresh.FullName -Entry $entry.path -OutFile $tmpLog -Replace -Permanent
        $first = [string](@((Read-FileDoFiles -Path $tmpLog -As ContentLines -Encoding ([Text.Encoding]::Default))[$tmpLog]) | Select-Object -First 1)
        if (-not $first.StartsWith('[Diag] LOG TRUNCATED | ') -and $first -notlike '--- truncated:*') {
            $failures.Add("$($entry.path) is at the size cap but carries no truncation marker")
        }
    }

    if ($names -contains 'report.txt') {
        $tmpReport = Join-Path $inspectDir 'report.txt'
        Expand-FileDoArchiveEntry -Path $fresh.FullName -Entry 'report.txt' -OutFile $tmpReport -Replace -Permanent
        $text = (Read-FileDoFiles -Path $tmpReport -As Text)[$tmpReport]
        ''
        'report.txt (head) :'
        ($text -split "`r?`n" | Select-Object -First 12) | ForEach-Object { "                    $_" }
    }
} finally {
    Remove-FileDoItem -Path $inspectDir -Permanent -IgnoreErrors
}

$after = @(Get-FileDoList -Path $reportsDir -Name 'CyrFlip-logs-*.zip' -Type file)
"archives after    : $($after.Count)"
if ($after.Count -gt 5) { $failures.Add("retention kept $($after.Count) archives, expected at most 5") }

foreach ($f in $failures) {
    Add-CheckFinding -Severity fail -Name 'support-bundle-defect' -Reason $f
}

''
if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Host "FAIL: $_" -ForegroundColor Red }
} else {
    Write-Host 'PASS: archive contents, truncation markers and retention are as specified.' -ForegroundColor Green
}

''
if ($NoUi) {
    'This run covered the disk half only - no dialog was shown and no message was prepared.'
    'Run the script without -NoUi and press the button to cover the list below.'
    Complete-Check
}
'Left for your eyes - nothing in this repo can assert it:'
'  1. press "Create the message" and confirm the compose window opened at all;'
'  2. the recipient is sza@ukr.net and the subject names the version, the OS and the UI language;'
'  3. THE ARCHIVE IS ATTACHED. If instead you got the "does not accept an attachment from a link"'
'     notice, this machine has no Simple MAPI client (new Outlook and webmail do not register one)'
'     and the mailto: rung answered - that is the designed fallback, not a bug;'
'  4. nothing was sent until you pressed Send yourself.'

Complete-Check
