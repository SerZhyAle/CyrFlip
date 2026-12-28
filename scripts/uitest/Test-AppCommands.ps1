<#
    Test-AppCommands.ps1 - the APP-COMMANDS cases that need the real program (ticket S0107).

    Drives the built CyrFlip.exe from outside, the way a script does: `Start-Process -Wait -PassThru` and the exit
    code, plus the --result file. It STOPS a running CyrFlip (`CyrFlip.exe quit`) and starts it again, so a person
    runs it, at the desk. The setting "Let other programs ask CyrFlip to work with my files, screen, clipboard or
    the network" is read and put back as it was.

      C1  commands --json with nothing running: exit 0, equals docs/cli-commands.json, no CyrFlip process left
      C2  version exit 0; status with nothing running exit 11
      C10 quit with nothing running exit 0 (oneshot); show starts the tray copy and exits 0 (start); status refuse 11
      C3  with the tray copy running: status 0 and the number of CyrFlip processes is the same afterwards
      C4  an unknown verb, an unknown option, an oversized argument: exit 10, and status still 0
      C8  the setting off: clipboard send exits 12 (or 11 when its module is off), status still 0
      C11 status --result writes the data whole
      C13 /launcher-settings still reaches the running copy (no answer, exit 0)
      L1-L5 (ticket S0109, nothing running) text convert / text flip-case / layout list work in the process and leave no
            process or tray icon behind; layout current and layout switch exit 11
      L6-L8 (ticket S0109, copy running) layout switch exits 12 with the setting off; layout list carries `current` on
            every object, at most one of them true; the same layouts in the same order as the one-shot list
      L9  (asks a person) layout switch by code, by KLID and by next in Notepad, a browser and a console, and once against
            an elevated window - described, not driven
      K1-K4 (ticket CYRFLP-0224, nothing running, the setting off) window list and screenshot full work in the process,
            each writes its own app-commands.log line; screenshot full --clipboard exits 12 and captures nothing; no
            process is left
      K5  (ticket CYRFLP-0224, copy running, the setting off) window list exits 0, the process count is unchanged, and the
            one-shot line reaches the log beside the running copy's writer
      C6  (asks a person) open a CyrFlip dialog, then status answers 11 inside the bound
      C5, C9 (asks a person) a hung or an elevated first instance - described, not driven

    Exit codes: 0 every driven case passed; 1 a case failed; 2 the exe was not found.
#>
[CmdletBinding()]
param(
    [string] $Exe = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'src\CyrFlip\bin\Release\net48\CyrFlip_x86.exe'),
    [switch] $SkipPersonCases
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if ((Test-FileDoPaths -Path $Exe)[$Exe] -eq 'none') { Write-Host "app-commands: COULD NOT VERIFY (1) - $Exe not found; build first."; exit 2 }

$failed = 0
function Run([string[]] $arguments, [int] $timeoutSec = 30) {
    # A start Windows itself refuses is that check's failure (-2), never the end of the run.
    try { $p = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru -WindowStyle Hidden }
    catch { Write-Host "  could not start: $($_.Exception.Message)"; return -2 }
    if (-not $p.WaitForExit($timeoutSec * 1000)) { Stop-FileDoChild $p; return -1 }
    return $p.ExitCode
}
function Expect([string] $case, [int] $expected, [int] $actual) {
    if ($expected -eq $actual) { Write-Host "PASS $case - expected $expected | actual $actual" -ForegroundColor Green }
    else { Write-Host "FAIL $case - expected $expected | actual $actual" -ForegroundColor Red; $script:failed++ }
}
function CyrFlipCount { Get-FileDoProcessCount -Name 'CyrFlip' }
function ReadRaw([string] $path) { (Read-FileDoFiles -Path $path -As Raw)[$path] }
function Exists([string] $path) { [int]((Test-FileDoPaths -Path $path)[$path] -ne 'none') }

$commandLog = Join-Path $env:LOCALAPPDATA 'CyrFlip\app-commands.log'
function WindowListLines {
    if (-not (Exists $commandLog)) { return 0 }
    return @((Read-FileDoFiles -Path $commandLog -As ContentLines)[$commandLog] |
        Where-Object { $_ -match ' - window list origin=cli pid=\d+ status=done exit=0( count=\d+)?$' }).Count
}

$key = 'HKCU:\Software\CyrFlip'
$setting = Get-FileDoRegistryValue $key EnableExternalCommands
try {
    # --- nothing running ---
    Run @('quit') | Out-Null
    Start-Sleep -Milliseconds 1500
    Expect 'C10 quit with nothing running' 0 (Run @('quit'))
    $out = Join-Path $env:TEMP ('cyrflip-cmd-' + [guid]::NewGuid().ToString('N') + '.json')
    $manifestLines = @(& $Exe commands --json)
    Write-FileDoText -Path $out -Content (($manifestLines -join [Environment]::NewLine) + [Environment]::NewLine)
    $same = ((ReadRaw $out).Trim() -eq (ReadRaw (Join-Path $repo 'docs\cli-commands.json')).Trim())
    Expect 'C1 commands --json equals the manifest' 1 ([int]$same)
    Expect 'C1 no process left' 0 (CyrFlipCount)
    Expect 'C2 version' 0 (Run @('version'))
    Expect 'C2 status with nothing running' 11 (Run @('status'))

    # --- the layout and text group with nothing running (ticket S0109) ---
    $privet = -join ([char[]](0x43F, 0x440, 0x438, 0x432, 0x435, 0x442))
    $textResult = Join-Path $env:TEMP ('cyrflip-text-' + [guid]::NewGuid().ToString('N') + '.json')
    Expect 'L1 text convert, no instance' 0 (Run @('text', 'convert', '--text', 'ghbdtn', '--from', 'en', '--to', 'ru', '--result', $textResult))
    $data = ReadRaw $textResult | ConvertFrom-Json
    Expect 'L1 text convert gives the converted text' 1 ([int]($data.text -ceq $privet -and $data.changed -eq $true))
    Expect 'L2 text flip-case, no instance' 0 (Run @('text', 'flip-case', '--text', 'hELLO', '--result', $textResult))
    $data = ReadRaw $textResult | ConvertFrom-Json
    Expect 'L2 text flip-case gives Hello' 1 ([int]($data.text -ceq 'Hello' -and $data.changed -eq $true))
    Expect 'L2 an empty text is a usage error' 10 (Run @('text', 'flip-case', '--text', ''))
    Expect 'L2 the same layout twice is a usage error' 10 (Run @('text', 'convert', '--text', 'a', '--from', 'en', '--to', 'en'))
    $oneShotList = Join-Path $env:TEMP ('cyrflip-layouts-' + [guid]::NewGuid().ToString('N') + '.json')
    Expect 'L3 layout list, no instance' 0 (Run @('layout', 'list', '--result', $oneShotList))
    $oneShot = ReadRaw $oneShotList | ConvertFrom-Json
    Expect 'L3 the list is not empty' 1 ([int]($oneShot.count -gt 0 -and @($oneShot.layouts).Count -eq $oneShot.count))
    Expect 'L3 no current without a running copy' 0 (@($oneShot.layouts | Where-Object { $null -ne $_.PSObject.Properties['current'] }).Count)
    Expect 'L4 layout current, no instance' 11 (Run @('layout', 'current'))
    Expect 'L4 layout switch, no instance' 11 (Run @('layout', 'switch', '--to', 'next'))
    Expect 'L5 no process left' 0 (CyrFlipCount)
    Remove-FileDoItem -Path $textResult -Permanent -IgnoreErrors

    # --- the looking verbs with nothing running and the setting off (ticket CYRFLP-0224) ---
    Set-ItemProperty -Path $key -Name EnableExternalCommands -Value 0 -Type DWord
    $linesBefore = WindowListLines
    $windowsResult = Join-Path $env:TEMP ('cyrflip-windows-' + [guid]::NewGuid().ToString('N') + '.json')
    Expect 'K1 window list, no instance, setting off' 0 (Run @('window', 'list', '--result', $windowsResult))
    $windows = ReadRaw $windowsResult | ConvertFrom-Json
    Expect 'K1 the list names windows' 1 ([int]($windows.count -gt 0))
    Expect 'K1 the process wrote its own log line' ($linesBefore + 1) (WindowListLines)
    $shot = Join-Path $env:TEMP ('cyrflip-full-' + [guid]::NewGuid().ToString('N') + '.png')
    Expect 'K2 screenshot full, no instance, setting off' 0 (Run @('screenshot', 'full', '--out', $shot))
    Expect 'K2 the picture is on disk' 1 (Exists $shot)
    $clipShot = Join-Path $env:TEMP ('cyrflip-full-clip-' + [guid]::NewGuid().ToString('N') + '.png')
    Expect 'K3 screenshot full --clipboard is refused while the setting is off' 12 (Run @('screenshot', 'full', '--out', $clipShot, '--clipboard'))
    Expect 'K3 nothing was captured' 0 (Exists $clipShot)
    Expect 'K4 no process left' 0 (CyrFlipCount)
    Remove-FileDoItem -Path $windowsResult -Permanent -IgnoreErrors
    Remove-FileDoItem -Path $shot -Permanent -IgnoreErrors

    # --- start ---
    Expect 'C10 show starts the tray copy' 0 (Run @('show') 40)
    $before = CyrFlipCount
    Expect 'C3 status with the copy running' 0 (Run @('status'))
    Expect 'C3 processes unchanged' $before (CyrFlipCount)

    # --- strict parsing ---
    Expect 'C4 unknown verb' 10 (Run @('launch-rockets'))
    Expect 'C4 unknown option' 10 (Run @('status', '--verbose'))
    # Over CyrFlip's 32 KiB per argument in UTF-8 bytes (34,000), under the Windows command line limit of 32,767 characters.
    $oversized = [string]::new([char]0x44F, 17000)
    Expect 'C4 oversized argument' 10 (Run @('scenario', 'run', '--name', $oversized))
    Expect 'C4 status afterwards' 0 (Run @('status'))

    # --- the setting ---
    Set-ItemProperty -Path $key -Name EnableExternalCommands -Value 0 -Type DWord
    Run @('quit') | Out-Null; Start-Sleep -Milliseconds 1500; Run @('show') 40 | Out-Null
    $send = Run @('clipboard', 'send')
    if ($send -eq 12 -or $send -eq 11) { Expect 'C8 setting off refuses clipboard send' $send $send } else { Expect 'C8 setting off refuses clipboard send' 12 $send }
    Expect 'C8 safe verbs still work' 0 (Run @('status'))

    # --- result file ---
    $result = Join-Path $env:TEMP ('cyrflip-status-' + [guid]::NewGuid().ToString('N') + '.json')
    Expect 'C11 status --result' 0 (Run @('status', '--result', $result))
    $data = ReadRaw $result | ConvertFrom-Json
    Expect 'C11 result holds the pid' 1 ([int]($data.pid -gt 0))
    Remove-FileDoItem -Path $result -Permanent -IgnoreErrors
    Remove-FileDoItem -Path $out -Permanent -IgnoreErrors

    # --- the layout group with the copy running and the setting off (ticket S0109) ---
    Expect 'L6 layout switch is refused while the setting is off' 12 (Run @('layout', 'switch', '--to', 'next'))
    Expect 'L6 layout switch with a bad value is 12 too, the gate comes first' 12 (Run @('layout', 'switch', '--to', 'banana'))

    # --- a looking verb beside the running copy, the setting off (ticket CYRFLP-0224) ---
    $running = CyrFlipCount
    $linesBefore = WindowListLines
    Expect 'K5 window list beside the running copy, setting off' 0 (Run @('window', 'list'))
    Expect 'K5 processes unchanged' $running (CyrFlipCount)
    Expect 'K5 the one-shot line reaches the log beside the running copy''s writer' ($linesBefore + 1) (WindowListLines)
    $liveList = Join-Path $env:TEMP ('cyrflip-layouts-live-' + [guid]::NewGuid().ToString('N') + '.json')
    Expect 'L7 layout list with the copy running' 0 (Run @('layout', 'list', '--result', $liveList))
    $live = ReadRaw $liveList | ConvertFrom-Json
    $withCurrent = @($live.layouts | Where-Object { $null -ne $_.PSObject.Properties['current'] }).Count
    Expect 'L7 current is on every object' $live.count $withCurrent
    Expect 'L7 at most one layout is current' 1 ([int](@($live.layouts | Where-Object { $_.current -eq $true }).Count -le 1))
    $sameOrder = (($live.layouts | ForEach-Object { $_.klid }) -join ',') -ceq (($oneShot.layouts | ForEach-Object { $_.klid }) -join ',')
    Expect 'L8 the running copy and the one-shot process list the same layouts in the same order' 1 ([int]$sameOrder)
    $current = Run @('layout', 'current')
    if ($current -eq 0 -or $current -eq 11) { Expect 'L8 layout current answers 0, or 11 with no window' $current $current } else { Expect 'L8 layout current answers 0, or 11 with no window' 0 $current }
    Remove-FileDoItem -Path $liveList -Permanent -IgnoreErrors
    Remove-FileDoItem -Path $oneShotList -Permanent -IgnoreErrors

    # --- the shipped spelling ---
    Expect 'C13 /launcher-settings reaches the running copy' 0 (Run @('/launcher-settings'))

    if (-not $SkipPersonCases) {
        Read-Host 'C6: open any CyrFlip dialog (for example About > a confirmation), then press Enter here'
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $busy = Run @('status')
        $clock.Stop()
        Expect 'C6 status with a dialog open' 11 $busy
        Write-Host ("  answered in {0} ms" -f $clock.ElapsedMilliseconds)
        Write-Host 'C5: suspend CyrFlip in Process Explorer, run "CyrFlip.exe status" - expect 11 within about 2 s, never a hang.'
        Write-Host 'C9: start CyrFlip as administrator, run "CyrFlip.exe status" from a normal console - expect 12 (elevation).'
        Write-Host 'L9: turn the setting on, click into Notepad, then from another console run "layout switch --to <other code>", "--to <its KLID>" and "--to next",'
        Write-Host '    each followed by "layout current" - expect 0 and the new layout. Repeat in a browser and in a console window (from a console the'
        Write-Host '    window is the console). Once against an elevated Notepad: expect exit 0 and no change (UIPI). Record the date and what it did not cover.'
        Write-Host 'W1: with the setting on or off (CYRFLP-0224), open any own settings window (and a sign-in dialog with a password field) and run "CyrFlip.exe window read --window-title <title> --result <json>" - expect 0, headings/buttons/switches with states, and password fields carrying password=true with no value.'
        Write-Host 'W2: run "CyrFlip.exe screenshot window --window-title <title> --control <name> --out <png>" (and again with --covered while another window covers it) - expect 0, cropped image matching the control/group bounds, and control/controlKind in result.'
    }
}
finally {
    if ($null -eq $setting) { Remove-ItemProperty -Path $key -Name EnableExternalCommands -ErrorAction SilentlyContinue }
    else { Set-ItemProperty -Path $key -Name EnableExternalCommands -Value $setting -Type DWord }
}

if ($failed -gt 0) { Write-Host "app-commands: FAIL ($failed)"; exit 1 }
Write-Host 'app-commands: PASS'
exit 0
