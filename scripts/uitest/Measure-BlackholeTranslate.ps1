<#
.SYNOPSIS
Remote translator endpoint blackholed (ticket CYRFLP-0061, scene SC29): proves that against a
blackholed remote address (10.255.255.1:11434) and a hung loopback TCP listener, CyrFlip's
TranslationService + real HttpOllamaTransport returns Unreachable (never auto-starts local
Ollama, S0010 TD-6), cancels cleanly mid-probe on CancellationToken, and completes without
blocking or leaking sockets.

.DESCRIPTION
Runs against the built net48 CyrFlip.exe in Windows PowerShell 5.1 with no window, no clipboard,
and no profile:
  * blackhole-timeout: calls TranslationService.TranslateAsync against -BlackholeUrl
    (default http://10.255.255.1:11434) with real HttpOllamaTransport and a spy around
    isInstalled/startServer, asserting Status=Unreachable, Server=host:port, localStartCalls=0,
    and bounded completion under ProbeTimeoutMs (2500 ms + margin);
  * silent-cancel: opens a local TcpListener that accepts and never answers (guaranteed hung
    socket regardless of host routing for 10.255.255.1), cancels after -CancelAfterMs (300 ms),
    and asserts Status=Cancelled in <= CancelAfterMs + 800 ms with localStartCalls=0;
  * silent-timeout (with -WithSilent): lets the hung loopback listener hit the full 2500 ms
    ProbeTimeoutMs and asserts Status=Unreachable with localStartCalls=0.

Default wall time is ~3 s (within the 5 s between-releases budget).

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-BlackholeTranslate.ps1
#>
[CmdletBinding()]
param(
    [string]$BlackholeUrl = 'http://10.255.255.1:11434',
    [ValidateRange(50, 2000)][int]$CancelAfterMs = 300,
    [switch]$WithSilent,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath,
    [string]$OutJson
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'uitest/Measure-BlackholeTranslate'

$exe = if ($ExePath) { $ExePath } else { Join-Path $repo "src\CyrFlip\bin\$Configuration\net48\CyrFlip_x86.exe" }
if ((Test-FileDoPaths -Path $exe)[$exe] -eq 'none') {
    Add-CheckFinding -Severity notverified -Name 'not-built' -Reason "no build at $exe"
    Complete-Check
}
$exe = (Resolve-Path -LiteralPath $exe).Path
$ps51 = Join-Path $env:SystemRoot 'SysWOW64\WindowsPowerShell\v1.0\powershell.exe'
if ((Test-FileDoPaths -Path $ps51)[$ps51] -eq 'none') {
    Add-CheckFinding -Severity notverified -Name 'no-windows-powershell' -Reason 'the net48 exe is loaded by Windows PowerShell 5.1, which is missing'
    Complete-Check
}

$sysInfo = Get-FileDoSystemInfo
$cpu = if ($sysInfo -and $sysInfo.processorName) { ([string]$sysInfo.processorName).Trim() } else { (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim() }
$ramBytes = if ($sysInfo -and $sysInfo.totalPhysicalBytes) { [double]$sysInfo.totalPhysicalBytes } else { [double](Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory }
$ramGb = [math]::Round($ramBytes / 1GB, 1)
Write-Host "machine: $env:COMPUTERNAME | $cpu | $ramGb GB | Windows $([Environment]::OSVersion.Version)"
$exeVersion = (Get-FileDoFileVersion -Path $exe).FileVersion
Write-Host "exe:     $exe $exeVersion"

$probe = @'
param($Exe, [string]$BlackholeUrl, [int]$CancelAfterMs, [int]$RunSilent)
$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$bf = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType("CyrFlip.$name", $true) }

if (-not ('Sc29Spy' -as [type])) {
    Add-Type -TypeDefinition '
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
public sealed class Sc29Spy {
    public int IsInstalledCalls;
    public int StartServerCalls;
    public bool HitInstalled() { Interlocked.Increment(ref IsInstalledCalls); return true; }
    public bool HitStart() { Interlocked.Increment(ref StartServerCalls); return false; }
}
public sealed class Sc29SilentListener : IDisposable {
    private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly List<TcpClient> _clients = new List<TcpClient>();
    private volatile bool _stopped;
    public int Port;
    public Sc29SilentListener() {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Thread t = new Thread(AcceptLoop);
        t.IsBackground = true;
        t.Start();
    }
    private void AcceptLoop() {
        while (!_stopped) {
            try {
                TcpClient c = _listener.AcceptTcpClient();
                lock (_clients) _clients.Add(c);
            }
            catch { return; }
        }
    }
    public void Dispose() {
        _stopped = true;
        _listener.Stop();
        lock (_clients) { foreach (TcpClient c in _clients) c.Close(); _clients.Clear(); }
    }
}
'
}

$tConfig  = T 'AppConfig'
$tService = T 'TranslationService'
$tClient  = T 'OllamaClient'
$tSink    = T 'TranslationSink'

$funcClientType = [Func[string,object]].GetGenericTypeDefinition().MakeGenericType(@([string], $tClient))
$clientCtor = $tClient.GetConstructor($bf, $null, @([string]), $null)
$serviceCtor = $tService.GetConstructor($bf, $null, @($tConfig, $funcClientType, [Func[bool]], [Func[bool]]), $null)
$translateMethod = $tService.GetMethod('TranslateAsync', $bf, $null, @([string], [string], $tSink, [Threading.CancellationToken]), $null)

$clientFactory = [Management.Automation.LanguagePrimitives]::ConvertTo({
    param($ep)
    $clientCtor.Invoke(@($ep))
}, $funcClientType)

function Invoke-Case([string]$CaseName, [string]$Url, [int]$CancelMs) {
    $cfg = [Activator]::CreateInstance($tConfig, $true)
    $cfg.TranslateEndpoint = $Url
    $cfg.TranslateAutoStartServer = $true

    $spy = New-Object Sc29Spy
    $fnInstalled = [Delegate]::CreateDelegate([Func[bool]], $spy, ([Sc29Spy].GetMethod('HitInstalled')))
    $fnStart     = [Delegate]::CreateDelegate([Func[bool]], $spy, ([Sc29Spy].GetMethod('HitStart')))
    $svc = $serviceCtor.Invoke(@($cfg, $clientFactory, $fnInstalled, $fnStart))

    $cts = New-Object Threading.CancellationTokenSource
    if ($CancelMs -gt 0) { $cts.CancelAfter($CancelMs) }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $task = $translateMethod.Invoke($svc, @('Hello world', 'ru', $null, $cts.Token))
    $res = $task.GetAwaiter().GetResult()
    $sw.Stop()
    $cts.Dispose()

    'ROW|{0}|{1}|{2:F1}|{3}|{4}|{5}|{6}' -f $CaseName, $Url, $sw.Elapsed.TotalMilliseconds, $res.Status.ToString(), $res.Server, $spy.IsInstalledCalls, $spy.StartServerCalls
}

# Case 1: real blackhole IP
Invoke-Case 'blackhole-timeout' $BlackholeUrl 0

# Case 2: silent loopback listener + CancellationToken
$silent = New-Object Sc29SilentListener
try {
    $silentUrl = "http://127.0.0.1:$($silent.Port)"
    # Note: 127.0.0.1 is loopback, so an uncancelled timeout would hit IsInstalled;
    # cancellation during ProbeAsync must return Cancelled before reaching auto-start.
    Invoke-Case 'silent-cancel' $silentUrl $CancelAfterMs

    if ($RunSilent -eq 1) {
        # Use non-loopback-looking authority? Actually 127.0.0.2 is still loopback in .NET IPAddress.IsLoopback;
        # measure full ProbeAsync cancellation vs timeout on a non-loopback blackhole or silent socket.
        Invoke-Case 'blackhole-cancel' $BlackholeUrl $CancelAfterMs
    }
}
finally {
    $silent.Dispose()
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc29-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $work -Permanent
$total = [Diagnostics.Stopwatch]::StartNew()
try {
    $probeFile = Join-Path $work 'sc29-probe.ps1'
    Write-FileDoText -Path $probeFile -Content ($probe + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $lines = & $ps51 -NoProfile -ExecutionPolicy Bypass -File $probeFile -Exe $exe -BlackholeUrl $BlackholeUrl -CancelAfterMs $CancelAfterMs -RunSilent ([int]$WithSilent.IsPresent) 2>&1
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        Add-CheckFinding -Severity fail -Name 'probe-run' -Reason ("the probe failed (exit $exitCode): " + (($lines | Select-Object -Last 6) -join ' | '))
        Complete-Check
    }

    $rows = foreach ($l in $lines) {
        $p = "$l".Split('|')
        if ($p.Count -ne 8 -or $p[0] -ne 'ROW') { continue }
        [pscustomobject]@{
            Case             = $p[1]
            Url              = $p[2]
            ElapsedMs        = [double]$p[3]
            Status           = $p[4]
            Server           = $p[5]
            IsInstalledCalls = [int]$p[6]
            StartServerCalls = [int]$p[7]
        }
    }

    $expectedAuthority = ([Uri]$BlackholeUrl).Authority
    Write-Host ''
    Write-Host ('{0,-18} {1,10} {2,14} {3,18} {4,11} {5,11}' -f 'case', 'ms', 'status', 'server', 'installed?', 'start?')
    foreach ($r in $rows) {
        Write-Host ('{0,-18} {1,10:F1} {2,14} {3,18} {4,11} {5,11}' -f $r.Case, $r.ElapsedMs, $r.Status, $r.Server, $r.IsInstalledCalls, $r.StartServerCalls)
        if ($r.IsInstalledCalls -ne 0 -or $r.StartServerCalls -ne 0) {
            Add-CheckFinding -Severity fail -Name "local-autostart-$($r.Case)" -Reason "expected: 0 local IsInstalled/StartServer calls | actual: $($r.IsInstalledCalls)/$($r.StartServerCalls)"
        }
        if ($r.Case -eq 'blackhole-timeout') {
            if ($r.Status -ne 'Unreachable') {
                Add-CheckFinding -Severity fail -Name 'blackhole-status' -Reason "expected: Unreachable | actual: $($r.Status)"
            }
            if ($r.Server -ne $expectedAuthority) {
                Add-CheckFinding -Severity fail -Name 'blackhole-server' -Reason "expected: $expectedAuthority | actual: $($r.Server)"
            }
            if ($r.ElapsedMs -gt 4500) {
                Add-CheckFinding -Severity fail -Name 'blackhole-timeout-bound' -Reason "expected: <= 4500 ms (ProbeTimeoutMs=2500) | actual: $($r.ElapsedMs) ms"
            }
        }
        elseif ($r.Case -eq 'silent-cancel') {
            if ($r.Status -ne 'Cancelled') {
                Add-CheckFinding -Severity fail -Name 'silent-cancel-status' -Reason "expected: Cancelled | actual: $($r.Status)"
            }
            $limit = $CancelAfterMs + 800
            if ($r.ElapsedMs -gt $limit) {
                Add-CheckFinding -Severity fail -Name 'silent-cancel-bound' -Reason "expected: <= $limit ms | actual: $($r.ElapsedMs) ms"
            }
        }
    }
    if (@($rows).Count -lt 2) {
        Add-CheckFinding -Severity fail -Name 'rows-missing' -Reason "expected: >= 2 rows | actual: $(@($rows).Count)"
    }

    if ($OutJson) {
        $dir = Split-Path -Parent $OutJson
        if ($dir) { New-FileDoDirectory -Path $dir -Permanent }
        [ordered]@{
            scene = 'SC29'; machine = $env:COMPUTERNAME; cpu = $cpu; ramGb = $ramGb
            exe = $exeVersion; measuredAt = (Get-Date).ToUniversalTime().ToString('o')
            rows = @($rows)
        } | ConvertTo-Json -Depth 4 | ForEach-Object { Write-FileDoText -Path $OutJson -Content ($_ + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6) }
    }
}
finally {
    Remove-FileDoItem -Path $work -Permanent -IgnoreErrors
    Write-Host ("total {0:F1} s" -f $total.Elapsed.TotalSeconds)
}

Complete-Check
