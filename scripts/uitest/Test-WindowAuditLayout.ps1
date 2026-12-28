<#
.SYNOPSIS
`window audit-layout` (ticket CYRFLP-0231) over two real windows with deliberate faults - a WinForms one and a WPF one.

.DESCRIPTION
What xUnit cannot reach: the UI Automation trees of real controls, the fonts Windows lets another process read, a
window stretched for a display it is not aware of, and pixels. Each window is opened by WindowAuditFixture.ps1 without
being activated, audited with `--checks all`, and its findings are compared with the whole expected list: a fault
missed and a finding too many both fail. The WPF window also carries a caption shortened with an ellipsis, which must
be counted and not reported, and a stretched label, which must not be reported at all.

The last observation of the ticket, CyrFlip's own settings window in the 13 languages, is
`Render-SettingsPages.ps1 -Audit <CyrFlip.exe> -Language <name>`, once a language.

Operator-typed (desktop-bound). No mouse or key is synthesized; no setting is read or written.

.PARAMETER Exe
The CyrFlip executable to ask: the last local build by default.

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Test-WindowAuditLayout.ps1 -Exe bin\SingleFile\CyrFlip.exe
#>
[CmdletBinding()]
param([string]$Exe)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
. (Join-Path $repo 'scripts\FileDoCli.ps1')
if (-not $Exe) { $Exe = Join-Path $repo 'bin\SingleFile\CyrFlip.exe' }
if ((Test-FileDoPaths -Path $Exe)[$Exe] -eq 'none') {
    Write-Host "window-audit: COULD NOT VERIFY (no $Exe - run .\build.ps1 once or pass -Exe)"
    exit 2
}
$Exe = (Resolve-Path -LiteralPath $Exe).ProviderPath

$expected = @{
    winforms = @(
        'caption-too-long button Assign shortcut'
        'caption-too-long button Outside window'
        'caption-too-long checkbox Remember the layout'
        'caption-too-long combobox Search'
        'caption-too-long text Ctrl+Shift+F12'
        'controls-overlap button Overlap two'
        'low-contrast text Pale text on white'
        'outside-container button Sticks out'
        'outside-window button Outside window'
        'unnamed-control button '
    )
    wpf      = @(
        'caption-too-long combobox A very long selected value'
        'controls-overlap button Overlap two'
        'controls-overlap combobox A very long selected value'
        'low-contrast text Pale text on white'
        'outside-container button Sticks out'
        'outside-window button Outside window'
        'text-cut text Ctrl+Shift+F12'
        'text-past-control button Assign shortcut'
        'text-past-control button Outside window'
        'text-past-control checkbox Remember the layout'
        'unnamed-control button '
        'unnamed-control combobox '
        'unnamed-control edit '
    )
}

$work = Join-Path $repo 'temp\window-audit'
New-FileDoDirectory -Path $work -Permanent
$hostExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$oldProfile = $env:LOCALAPPDATA
$env:LOCALAPPDATA = Join-Path $work 'profile' # the looking verbs log there, not into the person's profile
$failed = 0
$windows = @()
try {
    foreach ($kind in 'winforms', 'wpf') {
        $title = "CyrFlip audit fixture $kind $PID"
        $windows += Start-Process $hostExe -WindowStyle Hidden -PassThru -ArgumentList ('-NoProfile -STA -ExecutionPolicy Bypass ' +
            "-File `"$PSScriptRoot\WindowAuditFixture.ps1`" -Kind $kind -Title `"$title`" -Seconds 120")
        & $Exe window wait --window-title $title --timeout-ms 30000 --still-ms 500 | Out-String | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "window-audit: FAIL ($kind) - the fixture window did not appear (exit $LASTEXITCODE)"
            $failed++
            continue
        }

        $report = Join-Path $work "$kind.json"
        $marked = Join-Path $work "$kind.png"
        Remove-FileDoItem -Path $report -Permanent -IgnoreErrors
        Remove-FileDoItem -Path $marked -Permanent -IgnoreErrors
        & $Exe window audit-layout --window-title $title --checks all --result $report --out $marked | Out-String | Out-Null
        $auditExit = $LASTEXITCODE
        $outCheck = Test-FileDoPaths -Path @($report, $marked)
        if ($auditExit -ne 0 -or $outCheck[$report] -eq 'none') {
            Write-Host "window-audit: FAIL ($kind) - the audit answered exit $auditExit"
            $failed++
            continue
        }

        $data = (Read-FileDoFiles -Path $report -As Raw)[$report] | ConvertFrom-Json
        $got = @($data.findings | ForEach-Object { '{0} {1} {2}' -f $_.rule, $_.kind, $_.name } | Sort-Object)
        $want = @($expected[$kind] | Sort-Object)
        $missed = @($want | Where-Object { $got -cnotcontains $_ })
        $extra = @($got | Where-Object { $want -cnotcontains $_ })
        $shortened = if ($kind -eq 'wpf') { 1 } else { 0 }
        $problems = @()
        if ($missed) { $problems += $missed | ForEach-Object { "missed: $_" } }
        if ($extra) { $problems += $extra | ForEach-Object { "not expected: $_" } }
        if ($data.shortened -ne $shortened) { $problems += "shortened on purpose: expected $shortened, got $($data.shortened)" }
        if ($data.pass) { $problems += 'the window passed' }
        if ($outCheck[$marked] -eq 'none') { $problems += 'no marked picture' }

        if ($problems) {
            $failed++
            Write-Host "window-audit: FAIL ($kind)"
            $problems | ForEach-Object { Write-Host "    $_" }
        }
        else { Write-Host "window-audit: $kind - $($got.Count) findings, as expected; marked picture $marked" }
    }
}
finally {
    $env:LOCALAPPDATA = $oldProfile
    foreach ($process in $windows) { Stop-FileDoChild $process }
}

if ($failed) { Write-Host 'window-audit: FAIL'; exit 1 }
Write-Host 'window-audit: PASS'
exit 0
