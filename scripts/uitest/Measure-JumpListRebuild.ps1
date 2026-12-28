<#
.SYNOPSIS
Jump List rebuild x200 (ticket CYRFLP-0061, scene SC33): measures LauncherJumpList.Apply(tasks)
latency and GDI / USER / kernel handle + managed heap deltas across 200 consecutive rebuilds on
the built exe, isolated under a per-run explicit AppUserModelID so the user's real taskbar Jump
List is untouched and the throwaway CustomDestinations store is deleted via Clear() at the end.

.DESCRIPTION
Runs in Windows PowerShell 5.1 (-sta, matching LauncherJumpList's STA requirement):
  * binds the child process to a unique AppUserModelID ("CyrFlip.Audit.SC33.<guid>") via
    SetCurrentProcessExplicitAppUserModelID before any Shell COM call;
  * builds synthetic LauncherScenario tasks targeting C:\Windows\System32\notepad.exe (zero SMB
    probes) through LauncherJumpList.BuildTasks;
  * runs -Warmup calls, snapshots GDI, USER, kernel handles and managed heap after GC, runs
    -Iterations timed calls to LauncherJumpList.Apply, snapshots again, and cleans up with
    LauncherJumpList.Clear() in finally;
  * fails (exit 1) if any Apply/Clear call fails or if GDI / USER / kernel handles climb by
    more than 10 net handles across the measured window.

.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-JumpListRebuild.ps1
.EXAMPLE
pwsh -NoProfile -File scripts\uitest\Measure-JumpListRebuild.ps1 -Iterations 5 -Warmup 1
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 2000)][int]$Iterations = 200,
    [ValidateRange(0, 100)][int]$Warmup = 10,
    [ValidateRange(1, 20)][int]$ScenarioCount = 5,
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [string]$ExePath,
    [string]$OutJson
)

$ErrorActionPreference = 'Stop'
$fileDoCli = Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1'
. $fileDoCli
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts\checks\CheckVerdict.psm1') -Force
Set-CheckSubject 'uitest/Measure-JumpListRebuild'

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
param($Exe, [int]$Iterations, [int]$Warmup, [int]$ScenarioCount, [string]$FileDoCliPath)
$ErrorActionPreference = 'Stop'
. $FileDoCliPath
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$bf = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
function T([string]$name) { $asm.GetType("CyrFlip.$name", $true) }

if (-not ('Sc33Native' -as [type])) {
    Add-Type -TypeDefinition '
using System;
using System.Runtime.InteropServices;
public static class Sc33Native {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SetCurrentProcessExplicitAppUserModelID(string AppID);
    [DllImport("user32.dll")]
    public static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
    [DllImport("kernel32.dll")]
    public static extern bool GetProcessHandleCount(IntPtr hProcess, out uint pdwHandleCount);
    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();
}
'
}

$appId = 'CyrFlip.Audit.SC33.' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$hr = [Sc33Native]::SetCurrentProcessExplicitAppUserModelID($appId)
if ($hr -ne 0) { throw "SetCurrentProcessExplicitAppUserModelID failed: HRESULT 0x$($hr.ToString('X8'))" }

$tDiagLog  = T 'DiagnosticLog'
$tScenario = T 'LauncherScenario'
$tJumpList = T 'LauncherJumpList'
$tTaskSpec = T 'LauncherJumpList+TaskSpec'
$tProbes   = T 'LauncherPathProbes'

$logFolder = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc33-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $logFolder
$tDiagLog.GetProperty('OverrideFolder', $bf).SetValue($null, $logFolder)

$listType = [Collections.Generic.List[object]].GetGenericTypeDefinition().MakeGenericType(@($tScenario))
$scenarios = [Activator]::CreateInstance($listType)
for ($i = 1; $i -le $ScenarioCount; $i++) {
    $s = [Activator]::CreateInstance($tScenario)
    $s.Name = "Audit Scenario $i"
    $s.Path = 'C:\Windows\System32\notepad.exe'
    $s.Order = $i
    $scenarios.Add($s)
}
$translate = [Management.Automation.LanguagePrimitives]::ConvertTo({ param($k) $k }, [Func[string, string]])
$buildTasks = $tJumpList.GetMethod('BuildTasks', $bf)
$tasks = $buildTasks.Invoke($null, @($scenarios, $Exe, $translate, $null, $false, $true))

$applyMethod = $tJumpList.GetMethod('Apply', $bf)
$clearMethod = $tJumpList.GetMethod('Clear', $bf)

function Snap {
    [GC]::Collect(); [GC]::WaitForPendingFinalizers(); [GC]::Collect()
    $proc = [Sc33Native]::GetCurrentProcess()
    $gdi = [Sc33Native]::GetGuiResources($proc, 0)
    $usr = [Sc33Native]::GetGuiResources($proc, 1)
    [uint32]$kh = 0
    [void][Sc33Native]::GetProcessHandleCount($proc, [ref]$kh)
    $managed = [GC]::GetTotalMemory($true)
    [pscustomobject]@{ Gdi = [int]$gdi; User = [int]$usr; Kernel = [int]$kh; Managed = [long]$managed }
}

try {
    for ($i = 0; $i -lt $Warmup; $i++) {
        $ok = [bool]$applyMethod.Invoke($null, (, $tasks))
        if (-not $ok) { throw "LauncherJumpList.Apply returned false during warmup ($i)" }
    }
    $before = Snap

    $times = New-Object double[] $Iterations
    $failCount = 0
    $sw = New-Object Diagnostics.Stopwatch
    for ($i = 0; $i -lt $Iterations; $i++) {
        $sw.Restart()
        $ok = [bool]$applyMethod.Invoke($null, (, $tasks))
        $sw.Stop()
        $times[$i] = $sw.Elapsed.TotalMilliseconds
        if (-not $ok) { $failCount++ }
    }
    $after = Snap
    $cleared = [bool]$clearMethod.Invoke($null, @())

    $sorted = $times | Sort-Object
    $med = $sorted[[int][Math]::Floor(($sorted.Count - 1) / 2)]
    $p95 = $sorted[[int][Math]::Floor(($sorted.Count - 1) * 0.95)]
    $max = $sorted[$sorted.Count - 1]
    $sum = 0.0; foreach ($t in $times) { $sum += $t }

    'RESULT|{0}|{1}|{2:F2}|{3:F2}|{4:F2}|{5:F1}|{6}|{7}|{8}|{9}|{10}|{11}|{12}|{13}|{14}|{15}' -f `
        $Iterations, $tasks.Count, $med, $p95, $max, $sum, $failCount, $cleared, `
        ($after.Gdi - $before.Gdi), ($after.User - $before.User), ($after.Kernel - $before.Kernel), ($after.Managed - $before.Managed), `
        $after.Gdi, $after.User, $after.Kernel, $appId
}
finally {
    try { [void]$clearMethod.Invoke($null, @()) } catch { }
    Remove-FileDoItem -Path $logFolder -Permanent -IgnoreErrors
}
'@

$work = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-sc33-driver-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-FileDoDirectory -Path $work -Permanent
$total = [Diagnostics.Stopwatch]::StartNew()
try {
    $probeFile = Join-Path $work 'sc33-probe.ps1'
    Write-FileDoText -Path $probeFile -Content ($probe + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $lines = & $ps51 -sta -NoProfile -ExecutionPolicy Bypass -File $probeFile -Exe $exe -Iterations $Iterations -Warmup $Warmup -ScenarioCount $ScenarioCount -FileDoCliPath $fileDoCli 2>&1
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        Add-CheckFinding -Severity fail -Name 'probe-run' -Reason ("the probe failed (exit $exitCode): " + (($lines | Select-Object -Last 6) -join ' | '))
        Complete-Check
    }

    $resLine = $lines | Where-Object { "$_" -like 'RESULT|*' } | Select-Object -First 1
    if (-not $resLine) {
        Add-CheckFinding -Severity fail -Name 'no-result' -Reason ('probe returned no RESULT line: ' + (($lines | Select-Object -Last 4) -join ' | '))
        Complete-Check
    }
    $p = "$resLine".Split('|')
    $res = [pscustomobject]@{
        Iterations  = [int]$p[1]
        Tasks       = [int]$p[2]
        MedianMs    = [double]$p[3]
        P95Ms       = [double]$p[4]
        MaxMs       = [double]$p[5]
        TotalLoopMs = [double]$p[6]
        Failures    = [int]$p[7]
        Cleared     = [bool]::Parse($p[8])
        GdiDelta    = [int]$p[9]
        UserDelta   = [int]$p[10]
        KernelDelta = [int]$p[11]
        HeapDelta   = [long]$p[12]
        EndGdi      = [int]$p[13]
        EndUser     = [int]$p[14]
        EndKernel   = [int]$p[15]
        AppId       = $p[16]
    }

    Write-Host ''
    Write-Host ("iterations=$($res.Iterations) tasks=$($res.Tasks) median=$($res.MedianMs) ms p95=$($res.P95Ms) ms max=$($res.MaxMs) ms loop=$($res.TotalLoopMs) ms")
    Write-Host ("deltas after warmup: GDI=$($res.GdiDelta) USER=$($res.UserDelta) Kernel=$($res.KernelDelta) Heap=$([math]::Round($res.HeapDelta / 1KB, 1)) KB cleared=$($res.Cleared)")

    if ($res.Failures -gt 0) {
        Add-CheckFinding -Severity fail -Name 'apply-failed' -Reason "expected: 0 Apply failures | actual: $($res.Failures) of $($res.Iterations)"
    }
    if (-not $res.Cleared) {
        Add-CheckFinding -Severity fail -Name 'clear-failed' -Reason 'expected: LauncherJumpList.Clear() returns True | actual: False'
    }
    $maxHandleGrowth = [Math]::Max(10, [int]($res.Iterations / 10))
    if ($res.GdiDelta -gt $maxHandleGrowth -or $res.UserDelta -gt $maxHandleGrowth -or $res.KernelDelta -gt $maxHandleGrowth) {
        Add-CheckFinding -Severity fail -Name 'handle-growth' -Reason "expected: handle deltas <= $maxHandleGrowth | actual: GDI=$($res.GdiDelta) USER=$($res.UserDelta) Kernel=$($res.KernelDelta)"
    }

    if ($OutJson) {
        $dir = Split-Path -Parent $OutJson
        if ($dir) { New-FileDoDirectory -Path $dir -Permanent }
        [ordered]@{
            scene = 'SC33'; machine = $env:COMPUTERNAME; cpu = $cpu; ramGb = $ramGb
            exe = $exeVersion; measuredAt = (Get-Date).ToUniversalTime().ToString('o')
            result = $res
        } | ConvertTo-Json -Depth 4 | ForEach-Object { Write-FileDoText -Path $OutJson -Content ($_ + [Environment]::NewLine) -Bom:($PSVersionTable.PSVersion.Major -lt 6) }
    }
}
finally {
    Remove-FileDoItem -Path $work -Permanent -IgnoreErrors
    Write-Host ("total {0:F1} s" -f $total.Elapsed.TotalSeconds)
}

Complete-Check
