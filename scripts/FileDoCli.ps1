# Shared FileDO CLI wrapper for CyrFlip repository automation scripts (CYRFLP-0218 / CYRFLP-0467).
# Works under both PowerShell 7 (pwsh) and Windows PowerShell 5.1 (powershell).
# Probes `filedo commands --compact --json` (else `commands --json`) using a fast direct PATH scan,
# keeps the answer per executable (path, size, time) in the statistics folder
# (FILEDO_CLI_PROBE_CACHE: a file path, or off; CYRFLP-0566), asks repeated `exists` questions
# through a resident `filedo mcp` when the build offers it there (FILEDO_CLI_MCP=0 turns it off),
# passes `nohist` ONLY on operations whose `options` list includes `nohist` (FILEDO-0338),
# parses `--json` output with friction detection, records per-call JSONL statistics
# outside the repository (FILEDO_CLI_STATS_LOG override; 0/off/none/false disables;
# default filedo-stats.jsonl under SZA_PORTFOLIO_ROOT or %USERPROFILE%\.sza\portfolio
# when that folder exists), and falls back cleanly to native PowerShell/.NET when
# filedo.exe is absent (e.g. CI runners), disabled via FILEDO_CLI_DISABLE=1, or lacks
# the operation. Safe under Set-StrictMode -Version Latest.
# Verified by: scripts/checks/Test-FileDoCli.ps1

if (-not (Get-Variable -Name 'FileDoCliCache' -Scope Script -ErrorAction SilentlyContinue)) {
    $script:FileDoCliCache = $null
}
if (-not (Get-Variable -Name 'FileDoCliProbed' -Scope Script -ErrorAction SilentlyContinue)) {
    $script:FileDoCliProbed = $false
}
if (-not (Get-Variable -Name 'FileDoCliFallbackReason' -Scope Script -ErrorAction SilentlyContinue)) {
    $script:FileDoCliFallbackReason = ''
}
if (-not (Get-Variable -Name 'FileDoCliDefaultRepo' -Scope Script -ErrorAction SilentlyContinue)) {
    $script:FileDoCliDefaultRepo = ''
    try {
        if ($PSScriptRoot) {
            $repoDir = Split-Path -Parent $PSScriptRoot
            if ($repoDir) { $script:FileDoCliDefaultRepo = Split-Path -Leaf $repoDir }
        }
    } catch { }
}

function Invoke-FileDoExe {
    # FileDO writes UTF-8; an OEM console (cp866) would damage non-ASCII paths in the answer.
    param(
        [Parameter(Mandatory)][string]$Exe,
        [Parameter(Mandatory)][string[]]$Arguments,
        [string]$StdinText
    )
    # Stdin content is base64, so ASCII; a caller's $OutputEncoding could prepend a BOM.
    $OutputEncoding = [Text.Encoding]::ASCII
    $saved = $null
    try {
        $saved = [Console]::OutputEncoding
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
    } catch {
        $saved = $null
    }
    try {
        if ($PSBoundParameters.ContainsKey('StdinText')) {
            $StdinText | & $Exe @Arguments 2>&1
        } else {
            & $Exe @Arguments 2>&1
        }
    } finally {
        if ($null -ne $saved) {
            try { [Console]::OutputEncoding = $saved } catch { }
        }
    }
}

function Reset-FileDoCliCache {
    Close-FileDoMcpClient
    $global:FileDoCliMcpExistsCount = 0
    $global:FileDoCliMcpBrokenExe = ''
    $script:FileDoCliCache = $null
    $script:FileDoCliProbed = $false
    $script:FileDoCliFallbackReason = ''
}

function Resolve-FileDoStatsLogPath {
    $override = $env:FILEDO_CLI_STATS_LOG
    if (-not [string]::IsNullOrWhiteSpace($override)) {
        $trimmed = $override.Trim()
        if ($trimmed -iin @('0', 'off', 'none', 'false')) { return '' }
        return $trimmed
    }
    $pqRoot = Get-FileDoPortfolioRoot
    if (-not $pqRoot) { return '' }
    return (Join-Path $pqRoot 'filedo-stats.jsonl')
}

function Get-FileDoPortfolioRoot {
    # The existing folder of the statistics log and the probe cache, or ''.
    $pqRoot = $env:SZA_PORTFOLIO_ROOT
    if ([string]::IsNullOrWhiteSpace($pqRoot)) {
        $profileDir = $env:USERPROFILE
        if ([string]::IsNullOrWhiteSpace($profileDir)) { $profileDir = [Environment]::GetFolderPath('UserProfile') }
        if ([string]::IsNullOrWhiteSpace($profileDir)) { return '' }
        $pqRoot = [IO.Path]::Combine($profileDir, '.sza', 'portfolio')
    }
    if (-not [IO.Directory]::Exists($pqRoot)) { return '' }
    return $pqRoot
}

function ConvertTo-FileDoJsonString {
    # A JSON string literal. ConvertTo-Json costs tens of milliseconds on its first use in a process.
    param([AllowNull()][string]$Value)
    if ($null -eq $Value) { return '""' }
    $sb = [Text.StringBuilder]::new($Value.Length + 2)
    [void]$sb.Append('"')
    foreach ($ch in $Value.ToCharArray()) {
        $code = [int]$ch
        if ($code -eq 34 -or $code -eq 92) { [void]$sb.Append([char]92).Append($ch) }
        elseif ($code -lt 0x20) { [void]$sb.Append('\u').Append($code.ToString('x4')) }
        else { [void]$sb.Append($ch) }
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Get-FileDoFallbackReason {
    param([string]$Default = 'op-missing')
    if ($env:FILEDO_CLI_DISABLE -eq '1') { return 'disabled' }
    if (-not [string]::IsNullOrEmpty($script:FileDoCliFallbackReason)) { return $script:FileDoCliFallbackReason }
    return $Default
}

function Get-FileDoStatsRepoName {
    if (-not [string]::IsNullOrWhiteSpace($env:SZA_PROJECT_ROOT)) {
        try { return [IO.Path]::GetFileName($env:SZA_PROJECT_ROOT.TrimEnd('\', '/')) } catch { }
    }
    return [string]$script:FileDoCliDefaultRepo
}

function Write-FileDoStatRecord {
    param(
        [Parameter(Mandatory)][string]$Step,
        [Parameter(Mandatory)][ValidateSet('filedo', 'fallback')][string]$Way,
        [Parameter(Mandatory)][double]$Ms,
        [int]$ExitCode = 0,
        [string]$Reason = '',
        [string]$Operation = '',
        [string]$Repo = ''
    )

    try {
        $logPath = Resolve-FileDoStatsLogPath
        if ([string]::IsNullOrWhiteSpace($logPath)) { return }
        if (-not [string]::IsNullOrWhiteSpace($env:FILEDO_CLI_STATS_LOG)) {
            $dir = Split-Path -Parent $logPath
            if ($dir -and -not [IO.Directory]::Exists($dir)) {
                [void][IO.Directory]::CreateDirectory($dir)
            }
        }
        $repoName = if (-not [string]::IsNullOrWhiteSpace($Repo)) { $Repo } else { Get-FileDoStatsRepoName }
        $inv = [Globalization.CultureInfo]::InvariantCulture
        $nowUtc = ConvertTo-FileDoJsonString ([DateTime]::UtcNow.ToString('o', $inv))
        # Emit both `ts` (CYRFLP-0467) and `timestampUtc` (canon:CANONR-0751) for shared-log parity.
        $line = '{"ts":' + $nowUtc + ',"timestampUtc":' + $nowUtc +
            ',"step":' + (ConvertTo-FileDoJsonString $Step) +
            ',"operation":' + (ConvertTo-FileDoJsonString $Operation) +
            ',"way":' + (ConvertTo-FileDoJsonString $Way) +
            ',"ms":' + [Math]::Round([Math]::Max(0.0, $Ms), 2).ToString($inv) +
            ',"exitCode":' + $ExitCode.ToString($inv) +
            ',"reason":' + (ConvertTo-FileDoJsonString $Reason) +
            ',"repo":' + (ConvertTo-FileDoJsonString $repoName) +
            ',"pid":' + $PID.ToString($inv) + '}' + [Environment]::NewLine
        $utf8 = [Text.UTF8Encoding]::new($false)
        for ($attempt = 0; $attempt -lt 2; $attempt++) {
            try {
                [IO.File]::AppendAllText($logPath, $line, $utf8)
                break
            } catch [IO.IOException] {
                if ($attempt -eq 0) { Start-Sleep -Milliseconds 15 }
            }
        }
    } catch {
        # Never turn statistics telemetry into a caller failure.
    }
}

function Find-FileDoOnPath {
    param(
        [string]$SearchPath = $env:PATH
    )
    # Direct PATH scan avoids Get-Command's ~3 s cold penalty when filedo is absent.
    # On Windows only entries with an extension count: an extensionless 'filedo' (Git Bash shim)
    # opens the "Select an app" dialog and blocks the caller.
    if ([string]::IsNullOrWhiteSpace($SearchPath)) { return $null }
    $names = if ($env:OS -eq 'Windows_NT') { @('filedo.exe', 'filedo.com', 'filedo.cmd', 'filedo.bat') } else { @('filedo') }
    $sep = [IO.Path]::DirectorySeparatorChar
    foreach ($rawDir in $SearchPath.Split([IO.Path]::PathSeparator)) {
        $dir = $rawDir.Trim().Trim('"')
        if (-not $dir) { continue }
        $trimmed = $dir.TrimEnd('\', '/')
        foreach ($name in $names) {
            $candidate = "$trimmed$sep$name"
            if ([IO.File]::Exists($candidate)) { return $candidate }
        }
    }
    return $null
}

# The probe answer is kept per executable, so a script process pays for `commands` once per FileDO
# build. Layout: header, exe path, length, write ticks, operations, nohist operations, the resident
# mode's `exists` note, one tab-separated options line per operation, then `end`.
function Resolve-FileDoProbeCachePath {
    param([Parameter(Mandatory)][string]$ExePath)
    $override = $env:FILEDO_CLI_PROBE_CACHE
    if (-not [string]::IsNullOrWhiteSpace($override)) {
        $trimmed = $override.Trim()
        if ($trimmed -iin @('0', 'off', 'none', 'false')) { return '' }
        return $trimmed
    }
    $root = Get-FileDoPortfolioRoot
    if (-not $root) { return '' }
    $safe = $ExePath.ToLowerInvariant()
    foreach ($ch in [IO.Path]::GetInvalidFileNameChars()) { $safe = $safe.Replace($ch, [char]'_') }
    $safe = $safe.Replace([char]' ', [char]'_')
    if ($safe.Length -gt 100) { $safe = $safe.Substring(0, 30) + '__' + $safe.Substring($safe.Length - 68) }
    return [IO.Path]::Combine($root, "filedo-probe-$safe.tsv")
}

function Read-FileDoProbeCache {
    # The cached probe of exactly this executable, or nothing. Option lines stay unparsed until asked for.
    param(
        [Parameter(Mandatory)][string]$CachePath,
        [Parameter(Mandatory)][string]$ExePath,
        [Parameter(Mandatory)][string]$Stamp
    )
    try {
        if (-not [IO.File]::Exists($CachePath)) { return $null }
        $lines = [IO.File]::ReadAllLines($CachePath, [Text.Encoding]::UTF8)
        if ($lines.Length -lt 8 -or $lines[0] -cne 'cyrflip-filedo-probe-v1' -or $lines[$lines.Length - 1] -cne 'end') { return $null }
        if (-not [string]::Equals($lines[1], $ExePath, [StringComparison]::OrdinalIgnoreCase)) { return $null }
        if ("$($lines[2])/$($lines[3])" -cne $Stamp) { return $null }
        $ops = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($name in $lines[4].Split([char]9)) { if ($name) { [void]$ops.Add($name) } }
        if ($ops.Count -eq 0) { return $null }
        $noHistOps = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($name in $lines[5].Split([char]9)) { if ($name) { [void]$noHistOps.Add($name) } }
        return @{
            Exe            = $ExePath
            Ops            = $ops
            NoHistOps      = $noHistOps
            McpExists      = $lines[6]
            OpOptions      = @{}
            RawOptions     = @{}
            RawOptionLines = $lines
            CachePath      = $CachePath
            Stamp          = $Stamp
        }
    } catch {
        return $null
    }
}

function Write-FileDoProbeCache {
    param([Parameter(Mandatory)][hashtable]$Cache)
    $tmpPath = ''
    try {
        $path = [string]$Cache.CachePath
        if (-not $path) { return }
        $sb = [Text.StringBuilder]::new(8192)
        [void]$sb.Append("cyrflip-filedo-probe-v1`n").Append($Cache.Exe).Append("`n")
        [void]$sb.Append($Cache.Stamp.Replace('/', "`n")).Append("`n")
        [void]$sb.Append([string]::Join("`t", [string[]]@($Cache.Ops))).Append("`n")
        [void]$sb.Append([string]::Join("`t", [string[]]@($Cache.NoHistOps))).Append("`n")
        [void]$sb.Append($Cache.McpExists).Append("`n")
        if ($Cache.ContainsKey('RawOptionLines')) {
            $lines = $Cache.RawOptionLines
            for ($i = 7; $i -lt $lines.Length - 1; $i++) { [void]$sb.Append($lines[$i]).Append("`n") }
        } else {
            foreach ($entry in $Cache.RawOptions.GetEnumerator()) {
                [void]$sb.Append($entry.Key)
                foreach ($opt in $entry.Value) { [void]$sb.Append("`t").Append([string]$opt) }
                [void]$sb.Append("`n")
            }
        }
        [void]$sb.Append("end`n")
        $dir = [IO.Path]::GetDirectoryName($path)
        if ($dir -and -not [IO.Directory]::Exists($dir)) { [void][IO.Directory]::CreateDirectory($dir) }
        # Written beside and then swapped in, so a parallel reader never sees half a file.
        $tmpPath = "$path.$PID.tmp"
        [IO.File]::WriteAllText($tmpPath, $sb.ToString(), [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
        [IO.File]::Move($tmpPath, $path)
    } catch {
        # Never fail a caller because the probe cache could not be updated.
    } finally {
        if ($tmpPath -and [IO.File]::Exists($tmpPath)) {
            try { [IO.File]::Delete($tmpPath) } catch { }
        }
    }
}

function Resolve-FileDoCli {
    if ($env:FILEDO_CLI_DISABLE -eq '1') {
        $script:FileDoCliFallbackReason = 'disabled'
        return $null
    }
    if ($script:FileDoCliProbed) {
        return $script:FileDoCliCache
    }
    $script:FileDoCliProbed = $true
    $probeSw = [Diagnostics.Stopwatch]::StartNew()

    # The hot path calls no function and no cmdlet: the first call of each costs milliseconds.
    $exe = $null
    if ($env:FILEDO_CLI_EXE -and [IO.File]::Exists($env:FILEDO_CLI_EXE)) { $exe = $env:FILEDO_CLI_EXE }
    if (-not $exe) { $exe = Find-FileDoOnPath }
    if (-not $exe) {
        $delivered = if ($env:SZA_DELIVERY_ROOT) { [IO.Path]::Combine($env:SZA_DELIVERY_ROOT, 'filedo.exe') } else { '' }
        foreach ($c in $delivered, 'C:\GD\tc\SZA\_APP\filedo.exe', 'C:\GD\i\filedo.exe') {
            if ($c -and [IO.File]::Exists($c)) { $exe = $c; break }
        }
    }
    if (-not $exe) {
        $probeSw.Stop()
        $script:FileDoCliCache = $null
        $script:FileDoCliFallbackReason = 'exe-missing'
        Write-FileDoStatRecord -Step 'probe' -Way 'fallback' -Ms $probeSw.Elapsed.TotalMilliseconds -ExitCode -1 -Reason 'exe-missing' -Operation 'commands'
        return $null
    }

    $cachePath = ''
    $stamp = ''
    try {
        $info = [IO.FileInfo]::new($exe)
        $stamp = "$($info.Length)/$($info.LastWriteTimeUtc.Ticks)"
        $cachePath = Resolve-FileDoProbeCachePath -ExePath $exe
    } catch {
        $cachePath = ''
    }
    if ($cachePath) {
        $cached = Read-FileDoProbeCache -CachePath $cachePath -ExePath $exe -Stamp $stamp
        if ($null -ne $cached) {
            $probeSw.Stop()
            $script:FileDoCliFallbackReason = ''
            $script:FileDoCliCache = $cached
            Write-FileDoStatRecord -Step 'probe' -Way 'filedo' -Ms $probeSw.Elapsed.TotalMilliseconds -ExitCode 0 -Reason 'cache' -Operation 'commands'
            return $cached
        }
    }

    $ops = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $noHistOps = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $rawOptions = @{}
    try {
        # The short list first; a FileDO without the option refuses it with exit 10.
        $raw = @(Invoke-FileDoExe -Exe $exe -Arguments @('commands', '--compact', '--json'))
        $code = $LASTEXITCODE
        if ($code -eq 10) {
            $raw = @(Invoke-FileDoExe -Exe $exe -Arguments @('commands', '--json'))
            $code = $LASTEXITCODE
        }
        $text = [string]::Join("`n", [object[]]$raw).Trim()
        if ($code -ne 0 -or -not $text) {
            Write-Warning "[filedo-cli] friction on 'commands --json': exit=$code"
            $probeSw.Stop()
            $script:FileDoCliCache = $null
            $script:FileDoCliFallbackReason = 'probe-failed'
            Write-FileDoStatRecord -Step 'probe' -Way 'fallback' -Ms $probeSw.Elapsed.TotalMilliseconds -ExitCode $code -Reason 'probe-failed' -Operation 'commands'
            return $null
        }
        $manifest = $text | ConvertFrom-Json
        if ($manifest.PSObject.Properties['families']) {
            foreach ($fam in @($manifest.families)) {
                foreach ($op in @($fam.operations)) {
                    if ($op.name) {
                        $opName = [string]$op.name
                        [void]$ops.Add($opName)
                        if ($op.PSObject.Properties['options']) {
                            # A cast, not a pipeline: the sets are built only for operations asked about.
                            $rawOptions[$opName] = [string[]]@($op.options)
                            if (@($op.options) -contains 'nohist') { [void]$noHistOps.Add($opName) }
                        } else {
                            $rawOptions[$opName] = [string[]]@()
                        }
                    }
                }
            }
        }
        if ($manifest.PSObject.Properties['commands']) {
            foreach ($c in @($manifest.commands)) {
                if ($c.name) { [void]$ops.Add([string]$c.name) }
            }
        }
    } catch {
        Write-Warning "[filedo-cli] friction probing '$exe commands --json': $($_.Exception.Message)"
        $probeSw.Stop()
        $script:FileDoCliCache = $null
        $script:FileDoCliFallbackReason = 'probe-error'
        Write-FileDoStatRecord -Step 'probe' -Way 'fallback' -Ms $probeSw.Elapsed.TotalMilliseconds -ExitCode -1 -Reason 'probe-error' -Operation 'commands'
        return $null
    }

    $probeSw.Stop()
    $script:FileDoCliFallbackReason = ''
    $script:FileDoCliCache = @{
        Exe        = $exe
        Ops        = $ops
        NoHistOps  = $noHistOps
        McpExists  = ''
        OpOptions  = @{}
        RawOptions = $rawOptions
        CachePath  = $cachePath
        Stamp      = $stamp
    }
    Write-FileDoProbeCache -Cache $script:FileDoCliCache
    Write-FileDoStatRecord -Step 'probe' -Way 'filedo' -Ms $probeSw.Elapsed.TotalMilliseconds -ExitCode 0 -Operation 'commands'
    return $script:FileDoCliCache
}

function Test-FileDoCliOperation {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name
    )
    $cli = Resolve-FileDoCli
    if ($null -eq $cli) { return $false }
    return $cli.Ops.Contains($Name)
}

function Test-FileDoCliOption {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Operation,
        [Parameter(Mandatory)][string]$Option
    )
    $cli = Resolve-FileDoCli
    if ($null -eq $cli) { return $false }
    if (-not $cli.OpOptions.ContainsKey($Operation)) {
        if ($cli.ContainsKey('RawOptionLines') -and $cli.RawOptions.Count -eq 0) {
            # A cached probe: the option lines are split at the first question only.
            $lines = $cli.RawOptionLines
            for ($i = 7; $i -lt $lines.Length - 1; $i++) {
                $parts = $lines[$i].Split([char]9)
                $list = [string[]]::new($parts.Length - 1)
                [Array]::Copy($parts, 1, $list, 0, $list.Length)
                $cli.RawOptions[$parts[0]] = $list
            }
        }
        if (-not $cli.RawOptions.ContainsKey($Operation)) { return $false }
        $set = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($name in $cli.RawOptions[$Operation]) { if ($name) { [void]$set.Add($name) } }
        $cli.OpOptions[$Operation] = $set
    }
    return $cli.OpOptions[$Operation].Contains($Option)
}

# Resident `filedo mcp` for repeated `exists` questions (model: filedo:FILEDO-1487). Any trouble
# closes it and the one-shot CLI answers instead.
function Resolve-FileDoMcpThreshold {
    # The `exists` call of this process from which the resident client is used; 0 = never.
    if ($env:FILEDO_CLI_DISABLE -eq '1') { return 0 }
    if ([string]$env:FILEDO_CLI_MCP -iin @('0', 'off', 'none', 'false')) { return 0 }
    $after = [string]$env:FILEDO_CLI_MCP_AFTER
    if ($after -iin @('0', 'off', 'none', 'false')) { return 0 }
    $parsed = 0
    if ([int]::TryParse($after, [ref]$parsed)) { return [Math]::Max(0, $parsed) }
    return 3
}

function Close-FileDoMcpClient {
    $client = $ExecutionContext.SessionState.PSVariable.GetValue('global:FileDoCliMcpClient')
    $global:FileDoCliMcpClient = $null
    if ($null -eq $client) { return }
    try { $client.Stdin.Dispose() } catch { }
    try {
        if (-not $client.Process.WaitForExit(300)) { $client.Process.Kill() }
    } catch { }
    try { $client.Process.Dispose() } catch { }
}

function Read-FileDoMcpResponse {
    param(
        [Parameter(Mandatory)][Diagnostics.Process]$Process,
        [Parameter(Mandatory)][int]$ExpectedId,
        [Parameter(Mandatory)][int]$TimeoutMs
    )
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $remaining = $TimeoutMs - [int]$clock.ElapsedMilliseconds
        if ($remaining -le 0) { return $null }
        $task = $Process.StandardOutput.ReadLineAsync()
        if (-not $task.Wait($remaining)) { return $null }
        if ($null -eq $task.Result) { return $null }
        $line = $task.Result.Trim()
        if (-not $line) { continue }
        try { $json = $line | ConvertFrom-Json } catch { return $null }
        # Notifications carry no id and are skipped.
        if ($null -ne $json -and $json.PSObject.Properties['id'] -and $null -ne $json.id) {
            if ([string]$json.id -ceq [string]$ExpectedId) { return $json }
            return $null
        }
    }
}

function Start-FileDoMcpClient {
    # Returns @{ Client; Reason }: 'missing-exists' for a build whose `mcp` has no `exists` tool.
    param([Parameter(Mandatory)][string]$Exe)
    $proc = $null
    try {
        $utf8 = [Text.UTF8Encoding]::new($false)
        $psi = [Diagnostics.ProcessStartInfo]::new($Exe, 'mcp')
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardInput = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.StandardOutputEncoding = $utf8
        $proc = [Diagnostics.Process]::Start($psi)
        # UTF-8 without BOM on Windows PowerShell 5.1 and PowerShell 7 alike.
        $stdin = [IO.StreamWriter]::new($proc.StandardInput.BaseStream, $utf8)
        $stdin.AutoFlush = $true
        # A drained stderr never fills its pipe and blocks the child.
        $errTask = $proc.StandardError.ReadToEndAsync()
        $client = @{ Exe = $Exe; Process = $proc; Stdin = $stdin; ErrTask = $errTask; NextId = 3 }

        $stdin.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"filedo-cli","version":"1"}}}')
        $init = Read-FileDoMcpResponse -Process $proc -ExpectedId 1 -TimeoutMs 3000
        if ($null -eq $init -or -not $init.PSObject.Properties['result']) { throw 'invalid initialize response' }
        $stdin.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
        $stdin.WriteLine('{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}')
        $list = Read-FileDoMcpResponse -Process $proc -ExpectedId 2 -TimeoutMs 3000
        if ($null -eq $list -or -not $list.PSObject.Properties['result']) { throw 'invalid tools/list response' }
        $global:FileDoCliMcpClient = $client
        if (@($list.result.tools | Where-Object { $_.name -ceq 'exists' }).Count -eq 0) {
            Close-FileDoMcpClient
            return @{ Client = $null; Reason = 'missing-exists' }
        }
        if (-not $ExecutionContext.SessionState.PSVariable.GetValue('global:FileDoCliMcpExitRegistered')) {
            $global:FileDoCliMcpExitRegistered = $true
            # Without the event the closed stdin pipe still ends `filedo mcp` when this process ends.
            try {
                $null = Register-EngineEvent -SourceIdentifier ([Management.Automation.PsEngineEvent]::Exiting) -Action {
                    $c = $ExecutionContext.SessionState.PSVariable.GetValue('global:FileDoCliMcpClient')
                    if ($null -ne $c) { try { $c.Stdin.Dispose(); if (-not $c.Process.WaitForExit(200)) { $c.Process.Kill() } } catch { } }
                }
            } catch { }
        }
        return @{ Client = $client; Reason = '' }
    } catch {
        $global:FileDoCliMcpClient = $null
        if ($null -ne $proc) {
            try { if (-not $proc.HasExited) { $proc.Kill() }; $proc.Dispose() } catch { }
        }
        return @{ Client = $null; Reason = 'start-failed' }
    }
}

function Invoke-FileDoMcpExists {
    # `exists` answered by the resident client, shaped as Invoke-FileDoJson, or $null to ask the CLI.
    param(
        [Parameter(Mandatory)][hashtable]$Cli,
        [Parameter(Mandatory)][string[]]$Full
    )
    $threshold = Resolve-FileDoMcpThreshold
    if ($threshold -le 0 -or $Cli.McpExists -ceq 'none') { return $null }
    if ([string]$ExecutionContext.SessionState.PSVariable.GetValue('global:FileDoCliMcpBrokenExe') -ieq $Cli.Exe) { return $null }
    $global:FileDoCliMcpExistsCount = 1 + [int]$ExecutionContext.SessionState.PSVariable.GetValue('global:FileDoCliMcpExistsCount')

    $client = $ExecutionContext.SessionState.PSVariable.GetValue('global:FileDoCliMcpClient')
    if ($null -ne $client -and ($client.Exe -ine $Cli.Exe -or $client.Process.HasExited)) {
        Close-FileDoMcpClient
        $client = $null
    }
    if ($null -eq $client) {
        if ($global:FileDoCliMcpExistsCount -lt $threshold) { return $null }
        $started = Start-FileDoMcpClient -Exe $Cli.Exe
        $client = $started.Client
        if ($null -eq $client) {
            if ($started.Reason -ceq 'missing-exists') {
                # A fact of this build: later script processes do not start it to learn it again.
                $Cli.McpExists = 'none'
                Write-FileDoProbeCache -Cache $Cli
            } else {
                $global:FileDoCliMcpBrokenExe = $Cli.Exe
            }
            return $null
        }
    }

    $id = [int]$client.NextId
    $client.NextId = $id + 1
    try {
        $paths = @(foreach ($p in $Full) { ConvertTo-FileDoJsonString $p }) -join ','
        $client.Stdin.WriteLine('{"jsonrpc":"2.0","id":' + $id + ',"method":"tools/call","params":{"name":"exists","arguments":{"paths":[' + $paths + ']}}}')
        $reply = Read-FileDoMcpResponse -Process $client.Process -ExpectedId $id -TimeoutMs 10000
        $result = $reply.result
        $parsed = if ($result.PSObject.Properties['structuredContent']) { $result.structuredContent } else { @($result.content)[0].text | ConvertFrom-Json }
        if ($parsed.command -ceq 'exists' -and [int]$parsed.exitCode -eq 0) {
            return [pscustomobject]@{ Available = $true; Ok = $true; ExitCode = 0; Json = $parsed; Via = 'mcp' }
        }
    } catch { }
    Close-FileDoMcpClient
    $global:FileDoCliMcpBrokenExe = $Cli.Exe
    return $null
}

function Invoke-FileDoExists {
    # One `filedo exists` question for full paths, through the resident client when it serves.
    param([Parameter(Mandatory)][string[]]$Full)
    $cli = Resolve-FileDoCli
    if ($null -ne $cli) {
        $res = Invoke-FileDoMcpExists -Cli $cli -Full $Full
        if ($null -ne $res) { return $res }
    }
    return Invoke-FileDoJson -Operation 'exists' -Arguments (@('exists') + $Full) -NoStat
}

function Test-FileDoService {
    # Whether the resident FileDO service runs (always false under FILEDO_CLI_NO_SERVICE=1).
    if ($env:FILEDO_CLI_NO_SERVICE -eq '1') { return $false }
    try {
        if (-not ('System.ServiceProcess.ServiceController' -as [type])) {
            Add-Type -AssemblyName System.ServiceProcess
        }
        return ([System.ServiceProcess.ServiceController]::new('filedoserv').Status -eq 'Running')
    } catch {
        return $false
    }
}

function Test-FileDoWalkSafe {
    # Whether `list` / `sizes` answers can be trusted without the resident service. A build that offers
    # `list --exclude-hidden` (filedo:FILEDO-1132) also carries the earlier walk fixes (filedo:FILEDO-1094,
    # FILEDO-1108); an older build still needs the service. FILEDO_CLI_NO_SERVICE=1 forces the native walk.
    if ($env:FILEDO_CLI_NO_SERVICE -eq '1') { return $false }
    if (Test-FileDoCliOption -Operation 'list' -Option '--exclude-hidden') { return $true }
    return (Test-FileDoService)
}

function Test-FileDoPathHidden {
    param(
        [Parameter(Mandatory)][string]$FullPath,
        [Parameter(Mandatory)][int]$RootLength,
        [Parameter(Mandatory)][hashtable]$Cache
    )
    $at = $FullPath
    while ($at -and $at.TrimEnd('\', '/').Length -gt $RootLength) {
        if (-not $Cache.ContainsKey($at)) {
            # Treat entries gone since listing as hidden/skipped.
            try {
                $Cache[$at] = (([IO.File]::GetAttributes($at) -band [IO.FileAttributes]::Hidden) -ne 0)
            } catch {
                $Cache[$at] = $true
            }
        }
        if ($Cache[$at]) { return $true }
        $at = [IO.Path]::GetDirectoryName($at)
    }
    return $false
}

function Invoke-FileDoJson {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Operation,
        [Parameter(Mandatory)][string[]]$Arguments,
        [int[]]$AllowExitCodes = @(0),
        [string]$Step = '',
        [string]$StdinText,
        [switch]$NoStat
    )
    $sw = if (-not $NoStat) { [Diagnostics.Stopwatch]::StartNew() } else { $null }
    $statStep = if (-not [string]::IsNullOrWhiteSpace($Step)) { $Step } else { $Operation }
    $cli = Resolve-FileDoCli
    if ($null -eq $cli -or -not $cli.Ops.Contains($Operation)) {
        if ($null -ne $sw) {
            $sw.Stop()
            Write-FileDoStatRecord -Step $statStep -Way 'fallback' -Ms $sw.Elapsed.TotalMilliseconds -ExitCode -1 -Reason (Get-FileDoFallbackReason 'op-missing') -Operation $Operation
        }
        return [pscustomobject]@{
            Available = $false
            Ok        = $false
            ExitCode  = -1
            Json      = $null
            Raw       = ''
            Friction  = $null
        }
    }

    $argv = [System.Collections.Generic.List[string]]::new()
    foreach ($a in $Arguments) {
        if ($null -ne $a -and $a -ne '') { $argv.Add([string]$a) }
    }
    if ($cli.NoHistOps.Contains($Operation) -and $argv -notcontains 'nohist' -and $argv -notcontains 'no_history') {
        $argv.Add('nohist')
    }
    if ($argv -notcontains '--json') {
        $argv.Add('--json')
    }

    $exeParams = @{ Exe = $cli.Exe; Arguments = @($argv.ToArray()) }
    if ($PSBoundParameters.ContainsKey('StdinText')) { $exeParams['StdinText'] = $StdinText }
    $rawLines = @(Invoke-FileDoExe @exeParams)
    $exitCode = $LASTEXITCODE
    $rawText = ($rawLines | ForEach-Object { [string]$_ }) -join "`n"
    $lastLine = @($rawLines | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ }) | Select-Object -Last 1

    $parsed = $null
    $parseErr = $null
    if ($lastLine -and $lastLine.StartsWith('{')) {
        try {
            $parsed = $lastLine | ConvertFrom-Json
        } catch {
            $parseErr = $_.Exception.Message
        }
    } elseif ($lastLine) {
        $parseErr = "non-JSON output: $lastLine"
    } else {
        $parseErr = 'empty output'
    }

    $friction = $null
    if ($parseErr) {
        $friction = "JSON parse friction on '$Operation' (exit $exitCode): $parseErr"
    } elseif ($parsed.PSObject.Properties['exitCode'] -and [int]$parsed.exitCode -ne $exitCode) {
        $friction = "ExitCode mismatch on '$Operation': process=$exitCode json=$($parsed.exitCode)"
    } elseif ($AllowExitCodes -notcontains $exitCode) {
        $msg = if ($parsed.PSObject.Properties['message'] -and $parsed.message) { [string]$parsed.message } else { $lastLine }
        $friction = "Command '$Operation' exited $exitCode`: $msg"
    }

    if ($friction) {
        Write-Warning "[filedo-cli] $friction"
    }

    if ($null -ne $sw) {
        $sw.Stop()
        Write-FileDoStatRecord -Step $statStep -Way 'filedo' -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Operation $Operation
    }

    $ok = ($AllowExitCodes -contains $exitCode) -and ($null -ne $parsed)
    return [pscustomobject]@{
        Available = $true
        Ok        = $ok
        ExitCode  = $exitCode
        Json      = $parsed
        Raw       = $rawText
        Friction  = $friction
    }
}

function ConvertTo-FileDoFullPath([string]$Path) {
    if ([IO.Path]::IsPathRooted($Path)) {
        return [IO.Path]::GetFullPath($Path)
    }
    return [IO.Path]::GetFullPath((Join-Path (Get-Location).Path $Path))
}

function ConvertTo-FileDoTimeoutMs([string]$Timeout, [int]$DefaultMs = 10000) {
    if ($Timeout -match '^(\d+)ms$') { return [int]$Matches[1] }
    if ($Timeout -match '^(\d+)s$')  { return [int]$Matches[1] * 1000 }
    if ($Timeout -match '^(\d+)m$')  { return [int]$Matches[1] * 60000 }
    return $DefaultMs
}

function Get-FileDoSha256 {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Upper
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        $res = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', $full) -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or -not $res.Json.data -or -not $res.Json.data.hash) {
                throw "filedo hash failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
            }
            $hex = [string]$res.Json.data.hash
            return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
        }
        $reason = Get-FileDoFallbackReason 'op-missing'
        $hex = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
        return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'hash' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'hash'
    }
}

function Get-FileDoMd5 {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Upper
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        $res = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', $full, '--algo', 'md5') -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or -not $res.Json.data -or -not $res.Json.data.hash) {
                throw "filedo hash --algo md5 failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
            }
            $hex = [string]$res.Json.data.hash
            return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
        }
        $reason = Get-FileDoFallbackReason 'op-missing'
        $hex = (Get-FileHash -LiteralPath $full -Algorithm MD5).Hash
        return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'md5' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'hash'
    }
}

function Get-FileDoDirSha256Map {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Upper
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        $map = @{}
        $res = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', $full) -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or -not $res.Json.data) {
                throw "filedo hash failed for folder '$Path' (exit $($res.ExitCode)): $($res.Friction)"
            }
            if ($res.Json.data.PSObject.Properties['files']) {
                foreach ($entry in @($res.Json.data.files)) {
                    if (-not $entry -or -not $entry.path -or -not $entry.hash) { continue }
                    $rel = ([string]$entry.path) -replace '\\', '/'
                    $hex = [string]$entry.hash
                    $hex = if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() }
                    $map[$rel] = $hex
                    $abs = [IO.Path]::GetFullPath((Join-Path $full ($rel -replace '/', '\')))
                    $map[$abs] = $hex
                }
            }
            return $map
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        if (Test-Path -LiteralPath $full -PathType Container) {
            $basePrefix = $full.TrimEnd('\', '/') + '\'
            foreach ($f in Get-ChildItem -LiteralPath $full -Recurse -File) {
                $rel = if ($f.FullName.StartsWith($basePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $f.FullName.Substring($basePrefix.Length) -replace '\\', '/'
                } else {
                    $f.Name
                }
                $hex = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
                $hex = if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() }
                $map[$rel] = $hex
                $map[$f.FullName] = $hex
            }
        }
        return $map
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'hash-dir' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'hash'
    }
}

function Copy-FileDoItem {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$Replace,
        [switch]$Permanent,
        [string[]]$ExcludeDir = @()
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $srcFull = ConvertTo-FileDoFullPath $Source
        $dstFull = ConvertTo-FileDoFullPath $Destination
        $cleanExclude = @($ExcludeDir | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        $srcIsDir = Test-Path -LiteralPath $srcFull -PathType Container
        $canUseFileDo = (Test-FileDoCliOperation 'copy') -and (
            $cleanExclude.Count -eq 0 -or (Test-FileDoCliOption -Operation 'copy' -Option '--exclude-dir')
        )

        if ($canUseFileDo) {
            $way = 'filedo'
            if ($srcIsDir) {
                if (-not (Test-Path -LiteralPath $dstFull -PathType Container)) {
                    [void][IO.Directory]::CreateDirectory($dstFull)
                }
            } else {
                $dstParent = if (Test-Path -LiteralPath $dstFull -PathType Container) { $dstFull } else { Split-Path -Parent $dstFull }
                if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
                    [void][IO.Directory]::CreateDirectory($dstParent)
                }
            }

            $args = [System.Collections.Generic.List[string]]::new()
            $args.Add('copy')
            $args.Add($srcFull)
            $args.Add($dstFull)
            if ($Replace) { $args.Add('replace') }
            foreach ($exDir in $cleanExclude) {
                $args.Add('--exclude-dir')
                $args.Add($exDir)
            }
            if ($Permanent) { $args.Add('--permanent') }
            $allow = if ($Replace) { @(0) } else { @(0, 2) }
            $res = Invoke-FileDoJson -Operation 'copy' -Arguments $args.ToArray() -AllowExitCodes $allow -NoStat
            $exitCode = $res.ExitCode
            if (-not $res.Ok) {
                throw "filedo copy failed '$Source' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
            }
            return
        }

        $reason = if ($cleanExclude.Count -gt 0 -and (Test-FileDoCliOperation 'copy')) { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        if ($srcIsDir) {
            if (-not (Test-Path -LiteralPath $dstFull -PathType Container)) {
                [void][IO.Directory]::CreateDirectory($dstFull)
            }
            if ($cleanExclude.Count -gt 0) {
                $rcArgs = @($srcFull, $dstFull, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1', '/XD') + $cleanExclude
                & robocopy @rcArgs | Out-Null
                $rcExit = $LASTEXITCODE
                if ($rcExit -ge 8) {
                    $exitCode = $rcExit
                    throw "robocopy fallback failed '$Source' -> '$Destination' (exit $rcExit)"
                }
                $exitCode = 0
            } else {
                foreach ($child in Get-ChildItem -LiteralPath $srcFull -Force) {
                    Copy-Item -LiteralPath $child.FullName -Destination $dstFull -Recurse -Force:$Replace
                }
            }
        } else {
            $dstParent = if (Test-Path -LiteralPath $dstFull -PathType Container) { $dstFull } else { Split-Path -Parent $dstFull }
            if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
                [void][IO.Directory]::CreateDirectory($dstParent)
            }
            Copy-Item -LiteralPath $srcFull -Destination $dstFull -Force:$Replace
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'copy' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'copy'
    }
}

function Remove-FileDoItem {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Permanent,
        [switch]$IgnoreErrors
    )
    $full = ConvertTo-FileDoFullPath $Path
    if (-not (Test-Path -LiteralPath $full)) {
        return
    }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        if (Test-FileDoCliOperation 'delete') {
            $way = 'filedo'
            $args = [System.Collections.Generic.List[string]]::new()
            $args.Add('delete')
            $args.Add($full)
            $args.Add('--yes')
            if ($Permanent) { $args.Add('--permanent') }
            $res = Invoke-FileDoJson -Operation 'delete' -Arguments $args.ToArray() -AllowExitCodes @(0, 11) -NoStat
            $exitCode = $res.ExitCode
            if ($res.Ok -and -not (Test-Path -LiteralPath $full)) {
                return
            }
            if ($res.ExitCode -eq 11 -and -not (Test-Path -LiteralPath $full)) {
                return
            }
            if ($IgnoreErrors) {
                $way = 'fallback'
                $reason = 'filedo-failed'
                Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
                return
            }
            throw "filedo delete failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        if ($IgnoreErrors) {
            Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
        } else {
            Remove-Item -LiteralPath $full -Recurse -Force
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'delete' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'delete'
    }
}

function New-FileDoDirectory {
    # Creates a folder with its missing parents; an existing folder is a no-op.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Permanent
    )
    $full = ConvertTo-FileDoFullPath $Path
    if (Test-Path -LiteralPath $full -PathType Container) {
        return
    }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        if (Test-FileDoCliOperation 'mkdir') {
            $way = 'filedo'
            $argv = [System.Collections.Generic.List[string]]::new()
            $argv.Add('mkdir')
            $argv.Add($full)
            if ($Permanent) { $argv.Add('--permanent') }
            $res = Invoke-FileDoJson -Operation 'mkdir' -Arguments $argv.ToArray() -NoStat
            $exitCode = $res.ExitCode
            if ($res.Ok -and (Test-Path -LiteralPath $full -PathType Container)) {
                return
            }
            throw "filedo mkdir failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        [void][IO.Directory]::CreateDirectory($full)
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'mkdir' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'mkdir'
    }
}

function New-FileDoZip {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$IncludeRoot
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $srcFull = ConvertTo-FileDoFullPath $Source
        $dstFull = ConvertTo-FileDoFullPath $Destination
        $dstParent = Split-Path -Parent $dstFull
        if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($dstParent)
        }
        if (Test-Path -LiteralPath $dstFull) {
            Remove-FileDoItem -Path $dstFull -Permanent
        }

        if (Test-FileDoCliOperation 'backup') {
            if (-not $IncludeRoot -or (Test-FileDoCliOption -Operation 'backup' -Option '--include-root')) {
                $way = 'filedo'
                $args = [System.Collections.Generic.List[string]]::new()
                $args.Add('backup')
                $args.Add($srcFull)
                $args.Add('to')
                $args.Add($dstFull)
                if ($IncludeRoot) { $args.Add('--include-root') }
                $args.Add('y')
                $res = Invoke-FileDoJson -Operation 'backup' -Arguments $args.ToArray() -NoStat
                $exitCode = $res.ExitCode
                if ($res.Ok -and (Test-Path -LiteralPath $dstFull -PathType Leaf)) {
                    return
                }
                throw "filedo backup failed '$Source' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
            }
            $reason = 'option-missing'
        } else {
            $reason = Get-FileDoFallbackReason 'op-missing'
        }

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $srcFull,
            $dstFull,
            [System.IO.Compression.CompressionLevel]::Optimal,
            [bool]$IncludeRoot
        )
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'zip' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'backup'
    }
}

function Expand-FileDoZip {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$Force,
        [switch]$Permanent
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $srcFull = ConvertTo-FileDoFullPath $Path
        $dstFull = ConvertTo-FileDoFullPath $Destination

        if (Test-FileDoCliOperation 'restore') {
            $way = 'filedo'
            if ($Force -and (Test-Path -LiteralPath $dstFull)) {
                Remove-FileDoItem -Path $dstFull -Permanent
            }
            $argv = @('restore', $srcFull, 'to', $dstFull, 'y')
            # Older builds lack the option, so it is asked for first.
            if ($Permanent -and (Test-FileDoCliOption -Operation 'restore' -Option '--permanent')) { $argv += '--permanent' }
            $res = Invoke-FileDoJson -Operation 'restore' -Arguments $argv -NoStat
            $exitCode = $res.ExitCode
            if ($res.Ok -and (Test-Path -LiteralPath $dstFull -PathType Container)) {
                return
            }
            throw "filedo restore failed '$Path' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        if (-not (Test-Path -LiteralPath $dstFull -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($dstFull)
        }
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($srcFull)
        try {
            $rootPrefix = [IO.Path]::GetFullPath($dstFull).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            foreach ($entry in $zip.Entries) {
                $targetPath = [IO.Path]::GetFullPath((Join-Path $dstFull ($entry.FullName -replace '/', '\')))
                if (-not $targetPath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                    throw "Archive entry escapes destination: '$($entry.FullName)'"
                }
                if ([string]::IsNullOrEmpty($entry.Name)) {
                    [void][IO.Directory]::CreateDirectory($targetPath)
                } else {
                    $parent = Split-Path -Parent $targetPath
                    if ($parent -and -not (Test-Path -LiteralPath $parent -PathType Container)) {
                        [void][IO.Directory]::CreateDirectory($parent)
                    }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $targetPath, [bool]$Force)
                }
            }
        } finally {
            $zip.Dispose()
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'unzip' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'restore'
    }
}

function Move-FileDoItem {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$Replace,
        [switch]$Permanent
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $srcFull = ConvertTo-FileDoFullPath $Source
        $dstFull = ConvertTo-FileDoFullPath $Destination
        $dstParent = if (Test-Path -LiteralPath $dstFull -PathType Container) { $dstFull } else { Split-Path -Parent $dstFull }
        if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($dstParent)
        }

        if (Test-FileDoCliOperation 'move') {
            $way = 'filedo'
            $args = [System.Collections.Generic.List[string]]::new()
            $args.Add('move')
            $args.Add($srcFull)
            $args.Add('to')
            $args.Add($dstFull)
            if ($Replace) { $args.Add('--replace') }
            $args.Add('--yes')
            if ($Permanent) { $args.Add('--permanent') }
            $allow = if ($Replace) { @(0) } else { @(0, 2) }
            $res = Invoke-FileDoJson -Operation 'move' -Arguments $args.ToArray() -AllowExitCodes $allow -NoStat
            $exitCode = $res.ExitCode
            if (-not $res.Ok) {
                throw "filedo move failed '$Source' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
            }
            return
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        Move-Item -LiteralPath $srcFull -Destination $dstFull -Force:$Replace
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'move' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'move'
    }
}

function Get-FileDoArchiveEntries {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        if (Test-FileDoCliOperation 'archive list') {
            $way = 'filedo'
            $res = Invoke-FileDoJson -Operation 'archive list' -Arguments @('archive', 'list', $full) -NoStat
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or -not $res.Json.data) {
                throw "filedo archive list failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
            }
            $entries = [System.Collections.Generic.List[object]]::new()
            foreach ($e in @($res.Json.data.entries)) {
                if (-not $e) { continue }
                $entries.Add([pscustomobject]@{
                    path             = (([string]$e.path) -replace '\\', '/')
                    dir              = [bool]$e.dir
                    uncompressedSize = [long]$e.uncompressedSize
                    compressedSize   = [long]$e.compressedSize
                })
            }
            return @($entries.ToArray())
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $entries = [System.Collections.Generic.List[object]]::new()
        $zip = [IO.Compression.ZipFile]::OpenRead($full)
        try {
            foreach ($e in $zip.Entries) {
                $norm = $e.FullName -replace '\\', '/'
                $entries.Add([pscustomobject]@{
                    path             = $norm
                    dir              = $norm.EndsWith('/')
                    uncompressedSize = [long]$e.Length
                    compressedSize   = [long]$e.CompressedLength
                })
            }
        } finally {
            $zip.Dispose()
        }
        return @($entries.ToArray())
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'archive-list' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'archive list'
    }
}

function Expand-FileDoArchiveEntry {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Entry,
        [Parameter(Mandatory)][string]$OutFile,
        [switch]$Replace,
        [switch]$Permanent
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $srcFull = ConvertTo-FileDoFullPath $Path
        $outFull = ConvertTo-FileDoFullPath $OutFile
        $outParent = Split-Path -Parent $outFull
        if ($outParent -and -not (Test-Path -LiteralPath $outParent -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($outParent)
        }

        if (Test-FileDoCliOperation 'archive extract') {
            $way = 'filedo'
            $args = [System.Collections.Generic.List[string]]::new()
            $args.Add('archive')
            $args.Add('extract')
            $args.Add($srcFull)
            $args.Add('--entry')
            $args.Add($Entry)
            $args.Add('--out')
            $args.Add($outFull)
            if ($Replace) { $args.Add('--replace') }
            if ($Permanent -and (Test-FileDoCliOption -Operation 'archive extract' -Option '--permanent')) { $args.Add('--permanent') }
            $res = Invoke-FileDoJson -Operation 'archive extract' -Arguments $args.ToArray() -NoStat
            $exitCode = $res.ExitCode
            if ($res.Ok -and (Test-Path -LiteralPath $outFull -PathType Leaf)) {
                return
            }
            throw "filedo archive extract failed for '$Path' entry '$Entry' (exit $($res.ExitCode)): $($res.Friction)"
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($srcFull)
        try {
            $wantNorm = $Entry -replace '\\', '/'
            $match = $zip.GetEntry($Entry)
            if (-not $match) {
                $match = $zip.Entries | Where-Object { ($_.FullName -replace '\\', '/') -ceq $wantNorm } | Select-Object -First 1
            }
            if (-not $match) {
                throw "Archive entry '$Entry' not found in '$Path'"
            }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($match, $outFull, [bool]$Replace)
        } finally {
            $zip.Dispose()
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'archive-extract' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'archive extract'
    }
}

function Find-FileDoFile {
    <#
    .SYNOPSIS
        Full paths of files under -Root whose name matches -Name (`*.ext` or literal name), matching
        `Get-ChildItem -LiteralPath <root> -Recurse -File -Filter <name>` (excludes hidden entries).
        Uses the FileDO service index (`filedo list`) while filedoserv runs, and falls back natively
        with reason `no-service` when stopped or FILEDO_CLI_NO_SERVICE=1; see Test-FileDoWalkSafe.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$Name
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Root
        try {
            if (-not (Test-FileDoWalkSafe)) {
                $reason = 'no-service'
            } elseif (-not (Test-FileDoCliOperation 'list')) {
                $reason = Get-FileDoFallbackReason 'op-missing'
            } else {
                $argsList = @('list', $full, '--name', $Name, '--type', 'file')
                $skipsHidden = Test-FileDoCliOption -Operation 'list' -Option '--exclude-hidden'
                if ($skipsHidden) { $argsList += '--exclude-hidden' }
                $res = Invoke-FileDoJson -Operation 'list' -Arguments $argsList -NoStat
                $exitCode = $res.ExitCode
                $unreadable = if ($res.Ok -and $res.Json.PSObject.Properties['numbers'] -and $res.Json.numbers.PSObject.Properties['unreadableEntries']) {
                    [int]$res.Json.numbers.unreadableEntries
                } else { 1 }
                $isPartial = -not $res.Ok -or ($res.Json.data.PSObject.Properties['truncated'] -and $res.Json.data.truncated) -or
                    ($res.Json.data.PSObject.Properties['incomplete'] -and $res.Json.data.incomplete) -or ($unreadable -ne 0)
                if (-not $isPartial) {
                    $way = 'filedo'
                    $rootLength = $full.TrimEnd('\', '/').Length
                    $hidden = @{}
                    $rows = if ($res.Json.data.PSObject.Properties['files']) { @($res.Json.data.files) } else { @() }
                    $found = [System.Collections.Generic.List[string]]::new()
                    foreach ($entry in $rows) {
                        if (-not $entry -or -not $entry.path) { continue }
                        $path = [IO.Path]::GetFullPath([IO.Path]::Combine($full, [string]$entry.path))
                        if ($skipsHidden -or -not (Test-FileDoPathHidden -FullPath $path -RootLength $rootLength -Cache $hidden)) {
                            $found.Add($path)
                        }
                    }
                    return @($found.ToArray())
                }
                $reason = if ($res.Ok) { 'partial-result' } else { 'filedo-failed' }
            }
        } catch {
            $reason = 'error'
            Write-Warning "[filedo-cli] list of '$Root' fell back to the native walk: $($_.Exception.Message)"
        }
        $way = 'fallback'
        $exitCode = 0
        return @(Get-ChildItem -LiteralPath $full -Recurse -File -Filter $Name -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'find-file' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'list'
    }
}

function Get-FileDoList {
    <#
    .SYNOPSIS
        List files and/or directories under -Path via `filedo list` (default non-recursive `--depth 1`;
        pass -Recurse for full tree, -Force to include hidden entries). Falls back natively when
        Test-FileDoWalkSafe says no, unless -UseFullWalk.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [string]$Name = '',
        [ValidateSet('all', 'file', 'dir')][string]$Type = 'all',
        [switch]$Recurse,
        [switch]$Force,
        [switch]$UseFullWalk
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        try {
            if (-not $UseFullWalk -and -not (Test-FileDoWalkSafe)) {
                $reason = 'no-service'
            } elseif (-not (Test-FileDoCliOperation 'list')) {
                $reason = Get-FileDoFallbackReason 'op-missing'
            } else {
                $argsList = [System.Collections.Generic.List[string]]::new()
                $argsList.Add('list')
                $argsList.Add($full)
                if (-not [string]::IsNullOrWhiteSpace($Name)) {
                    $argsList.Add('--name')
                    $argsList.Add($Name)
                }
                $argsList.Add('--type')
                $argsList.Add($Type)
                if (-not $Recurse) {
                    $argsList.Add('--depth')
                    $argsList.Add('1')
                }
                if ($UseFullWalk) { $argsList.Add('--full-walk') }
                $skipsHidden = -not $Force -and (Test-FileDoCliOption -Operation 'list' -Option '--exclude-hidden')
                if ($skipsHidden) { $argsList.Add('--exclude-hidden') }

                $res = Invoke-FileDoJson -Operation 'list' -Arguments $argsList.ToArray() -NoStat
                $exitCode = $res.ExitCode
                $unreadable = if ($res.Ok -and $res.Json.PSObject.Properties['numbers'] -and $res.Json.numbers.PSObject.Properties['unreadableEntries']) {
                    [int]$res.Json.numbers.unreadableEntries
                } else { 1 }
                $isPartial = -not $res.Ok -or ($res.Json.data.PSObject.Properties['truncated'] -and $res.Json.data.truncated) -or
                    ($res.Json.data.PSObject.Properties['incomplete'] -and $res.Json.data.incomplete) -or ($unreadable -ne 0)
                if (-not $isPartial) {
                    $way = 'filedo'
                    $rootLength = $full.TrimEnd('\', '/').Length
                    $hidden = @{}
                    # filedo list returns `data.files` for --type file, `data.entries` for --type all|dir.
                    $rawItems = if ($res.Json.data.PSObject.Properties['entries']) {
                        @($res.Json.data.entries)
                    } elseif ($res.Json.data.PSObject.Properties['files']) {
                        @($res.Json.data.files)
                    } else {
                        @()
                    }
                    $out = [System.Collections.Generic.List[object]]::new()
                    foreach ($e in $rawItems) {
                        if (-not $e -or -not $e.path) { continue }
                        $rel = ([string]$e.path) -replace '\\', '/'
                        $abs = [IO.Path]::GetFullPath([IO.Path]::Combine($full, $rel))
                        if (-not $Force -and -not $skipsHidden -and (Test-FileDoPathHidden -FullPath $abs -RootLength $rootLength -Cache $hidden)) { continue }
                        $isDir = ($Type -eq 'dir') -or ($e.PSObject.Properties['isDir'] -and [bool]$e.isDir)
                        $leaf = if ($e.PSObject.Properties['name'] -and $e.name) { [string]$e.name } else { [IO.Path]::GetFileName($abs) }
                        $size = if (-not $isDir -and $e.PSObject.Properties['sizeBytes'] -and $null -ne $e.sizeBytes) { [long]$e.sizeBytes } else { [long]0 }
                        $out.Add([pscustomobject]@{
                            path      = $rel
                            fullPath  = $abs
                            name      = $leaf
                            isDir     = [bool]$isDir
                            sizeBytes = $size
                            modifiedUtc = if (-not $e.PSObject.Properties['modTime'] -or -not $e.modTime) { $null } elseif ($e.modTime -is [datetime]) { $e.modTime.ToUniversalTime() } else { [DateTimeOffset]::Parse([string]$e.modTime, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime }
                        })
                    }
                    return @($out.ToArray())
                }
                $reason = if ($res.Ok) { 'partial-result' } else { 'filedo-failed' }
            }
        } catch {
            $reason = 'error'
            Write-Warning "[filedo-cli] list of '$Path' fell back to native Get-ChildItem: $($_.Exception.Message)"
        }

        $way = 'fallback'
        $exitCode = 0
        $gciParams = @{
            LiteralPath = $full
            ErrorAction = 'SilentlyContinue'
        }
        if ($Recurse) { $gciParams['Recurse'] = $true }
        if ($Force) { $gciParams['Force'] = $true }
        if (-not [string]::IsNullOrWhiteSpace($Name)) { $gciParams['Filter'] = $Name }
        if ($Type -eq 'file') { $gciParams['File'] = $true }
        elseif ($Type -eq 'dir') { $gciParams['Directory'] = $true }

        $basePrefix = $full.TrimEnd('\', '/') + '\'
        $nativeOut = [System.Collections.Generic.List[object]]::new()
        foreach ($item in @(Get-ChildItem @gciParams)) {
            $rel = if ($item.FullName.StartsWith($basePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                $item.FullName.Substring($basePrefix.Length) -replace '\\', '/'
            } else {
                $item.Name
            }
            $isDir = [bool]$item.PSIsContainer
            $size = if ($isDir) { [long]0 } else { [long]$item.Length }
            $nativeOut.Add([pscustomobject]@{
                path      = $rel
                fullPath  = $item.FullName
                name      = $item.Name
                isDir     = $isDir
                sizeBytes = $size
                modifiedUtc = $item.LastWriteTimeUtc
            })
        }
        return @($nativeOut.ToArray() | Sort-Object -Property path)
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'list' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'list'
    }
}

function Get-FileDoSizes {
    <#
    .SYNOPSIS
        Folder size breakdown via `filedo sizes` (includes hidden files, matching `filedo sizes`).
        Falls back natively when Test-FileDoWalkSafe says no.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [ValidateRange(1, 64)][int]$Depth = 1
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        try {
            if (-not (Test-FileDoWalkSafe)) {
                $reason = 'no-service'
            } elseif (-not (Test-FileDoCliOperation 'sizes')) {
                $reason = Get-FileDoFallbackReason 'op-missing'
            } else {
                $res = Invoke-FileDoJson -Operation 'sizes' -Arguments @('sizes', $full, '--depth', [string]$Depth) -NoStat
                $exitCode = $res.ExitCode
                $unreadable = if ($res.Ok -and $res.Json.PSObject.Properties['numbers'] -and $res.Json.numbers.PSObject.Properties['unreadableEntries']) {
                    [int]$res.Json.numbers.unreadableEntries
                } else { 1 }
                $isPartial = -not $res.Ok -or ($res.Json.data.PSObject.Properties['truncated'] -and $res.Json.data.truncated) -or
                    ($res.Json.data.PSObject.Properties['incomplete'] -and $res.Json.data.incomplete) -or ($unreadable -ne 0)
                if (-not $isPartial) {
                    $way = 'filedo'
                    $folders = [System.Collections.Generic.List[object]]::new()
                    if ($res.Json.data.PSObject.Properties['folders']) {
                        foreach ($f in @($res.Json.data.folders)) {
                            if (-not $f) { continue }
                            $folders.Add([pscustomobject]@{
                                path        = (([string]$f.path) -replace '\\', '/')
                                depth       = [int]$f.depth
                                sizeBytes   = [long]$f.sizeBytes
                                fileCount   = [int]$f.fileCount
                                folderCount = [int]$f.folderCount
                            })
                        }
                    }
                    $n = $res.Json.numbers
                    $answered = if ($res.Json.data.PSObject.Properties['answeredBy']) { [string]$res.Json.data.answeredBy } else { 'filedo' }
                    return [pscustomobject]@{
                        root           = $full
                        totalBytes     = [long]$n.totalBytes
                        totalFiles     = [int]$n.totalFiles
                        totalFolders   = [int]$n.totalFolders
                        rootFilesBytes = [long]$n.rootFilesBytes
                        rootFilesCount = [int]$n.rootFilesCount
                        folders        = @($folders.ToArray() | Sort-Object -Property path)
                        answeredBy     = $answered
                    }
                }
                $reason = if ($res.Ok) { 'partial-result' } else { 'filedo-failed' }
            }
        } catch {
            $reason = 'error'
            Write-Warning "[filedo-cli] sizes of '$Path' fell back to native walk: $($_.Exception.Message)"
        }

        $way = 'fallback'
        $exitCode = 0
        $basePrefix = $full.TrimEnd('\', '/') + '\'
        $totalBytes = [long]0
        $totalFiles = 0
        $totalFolders = 0
        $rootFilesBytes = [long]0
        $rootFilesCount = 0
        $statsByDir = @{}

        foreach ($item in @(Get-ChildItem -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue)) {
            if (-not $item.FullName.StartsWith($basePrefix, [System.StringComparison]::OrdinalIgnoreCase)) { continue }
            $rel = $item.FullName.Substring($basePrefix.Length) -replace '\\', '/'
            $parts = $rel.Split('/')
            if ($item.PSIsContainer) {
                $totalFolders++
                if ($parts.Count -le $Depth -and -not $statsByDir.ContainsKey($rel)) {
                    $statsByDir[$rel] = [ordered]@{ depth = $parts.Count; sizeBytes = [long]0; fileCount = 0; folderCount = 0 }
                }
                for ($d = 1; $d -lt $parts.Count -and $d -le $Depth; $d++) {
                    $anc = ($parts[0..($d - 1)] -join '/')
                    if (-not $statsByDir.ContainsKey($anc)) {
                        $statsByDir[$anc] = [ordered]@{ depth = $d; sizeBytes = [long]0; fileCount = 0; folderCount = 0 }
                    }
                    $statsByDir[$anc].folderCount++
                }
            } else {
                $len = [long]$item.Length
                $totalBytes += $len
                $totalFiles++
                if ($parts.Count -eq 1) {
                    $rootFilesBytes += $len
                    $rootFilesCount++
                } else {
                    $maxD = [Math]::Min($parts.Count - 1, $Depth)
                    for ($d = 1; $d -le $maxD; $d++) {
                        $anc = ($parts[0..($d - 1)] -join '/')
                        if (-not $statsByDir.ContainsKey($anc)) {
                            $statsByDir[$anc] = [ordered]@{ depth = $d; sizeBytes = [long]0; fileCount = 0; folderCount = 0 }
                        }
                        $statsByDir[$anc].sizeBytes += $len
                        $statsByDir[$anc].fileCount++
                    }
                }
            }
        }

        $folderList = [System.Collections.Generic.List[object]]::new()
        foreach ($key in ($statsByDir.Keys | Sort-Object)) {
            $st = $statsByDir[$key]
            $folderList.Add([pscustomobject]@{
                path        = [string]$key
                depth       = [int]$st.depth
                sizeBytes   = [long]$st.sizeBytes
                fileCount   = [int]$st.fileCount
                folderCount = [int]$st.folderCount
            })
        }

        return [pscustomobject]@{
            root           = $full
            totalBytes     = $totalBytes
            totalFiles     = $totalFiles
            totalFolders   = $totalFolders
            rootFilesBytes = $rootFilesBytes
            rootFilesCount = $rootFilesCount
            folders        = @($folderList.ToArray())
            answeredBy     = 'native'
        }
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'sizes' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'sizes'
    }
}

function Compare-FileDoFolders {
    <#
    .SYNOPSIS
        Strict hash-verified folder comparison via `filedo compare --strict --by-hash`.
        NOTE: `--strict` makes a difference exit 1. Builds before filedo:FILEDO-1145 also need it to
        see same-size, same-mtime differing files.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Target
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $srcFull = ConvertTo-FileDoFullPath $Source
        $dstFull = ConvertTo-FileDoFullPath $Target
        $res = Invoke-FileDoJson -Operation 'compare' -Arguments @('compare', $srcFull, $dstFull, '--strict', '--by-hash') -AllowExitCodes @(0, 1, 2) -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or $res.ExitCode -eq 2 -or -not $res.Json.PSObject.Properties['numbers']) {
                throw "filedo compare failed '$Source' vs '$Target' (exit $($res.ExitCode)): $($res.Friction)"
            }
            $n = $res.Json.numbers
            return [pscustomobject]@{
                equal          = ($res.ExitCode -eq 0)
                exitCode       = [int]$res.ExitCode
                differentFiles = [int]$n.differentFiles
                onlyInSource   = [int]$n.onlyInSource
                onlyInTarget   = [int]$n.onlyInTarget
                sameFiles      = [int]$n.sameFiles
                totalSource    = [int]$n.totalSource
                totalTarget    = [int]$n.totalTarget
            }
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        $srcMap = @{}
        $dstMap = @{}
        $srcPrefix = $srcFull.TrimEnd('\', '/') + '\'
        $dstPrefix = $dstFull.TrimEnd('\', '/') + '\'
        foreach ($f in @(Get-ChildItem -LiteralPath $srcFull -Recurse -File -Force)) {
            $rel = ($f.FullName.Substring($srcPrefix.Length) -replace '\\', '/').ToLowerInvariant()
            $srcMap[$rel] = $f.FullName
        }
        foreach ($f in @(Get-ChildItem -LiteralPath $dstFull -Recurse -File -Force)) {
            $rel = ($f.FullName.Substring($dstPrefix.Length) -replace '\\', '/').ToLowerInvariant()
            $dstMap[$rel] = $f.FullName
        }
        $diff = 0; $onlySrc = 0; $onlyDst = 0; $same = 0
        foreach ($k in $srcMap.Keys) {
            if (-not $dstMap.ContainsKey($k)) {
                $onlySrc++
            } else {
                $h1 = (Get-FileHash -LiteralPath $srcMap[$k] -Algorithm SHA256).Hash
                $h2 = (Get-FileHash -LiteralPath $dstMap[$k] -Algorithm SHA256).Hash
                if ($h1 -ceq $h2) { $same++ } else { $diff++ }
            }
        }
        foreach ($k in $dstMap.Keys) {
            if (-not $srcMap.ContainsKey($k)) { $onlyDst++ }
        }
        $exitCode = if ($diff -eq 0 -and $onlySrc -eq 0 -and $onlyDst -eq 0) { 0 } else { 1 }
        return [pscustomobject]@{
            equal          = ($exitCode -eq 0)
            exitCode       = $exitCode
            differentFiles = $diff
            onlyInSource   = $onlySrc
            onlyInTarget   = $onlyDst
            sameFiles      = $same
            totalSource    = $srcMap.Count
            totalTarget    = $dstMap.Count
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'compare' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'compare'
    }
}

function Get-FileDoTextInfo {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Path,
        [switch]$OnlyMixed,
        [switch]$OnlyIssues
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $fullPaths = @($Path | ForEach-Object { ConvertTo-FileDoFullPath $_ })
        $argsList = [System.Collections.Generic.List[string]]::new()
        $argsList.Add('text-info')
        foreach ($fp in $fullPaths) { $argsList.Add($fp) }
        if ($OnlyMixed) { $argsList.Add('--only-mixed') }
        if ($OnlyIssues) { $argsList.Add('--only-issues') }
        $res = Invoke-FileDoJson -Operation 'text-info' -Arguments $argsList.ToArray() -AllowExitCodes @(0) -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or -not $res.Json.data) {
                throw "filedo text-info failed for '$($Path -join ', ')' (exit $($res.ExitCode)): $($res.Friction)"
            }
            return $res.Json.data
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        $items = [System.Collections.Generic.List[object]]::new()
        foreach ($full in $fullPaths) {
            $isDir = Test-Path -LiteralPath $full -PathType Container
            $basePrefix = $full.TrimEnd('\', '/') + '\'
            $targets = if ($isDir) {
                @(Get-ChildItem -LiteralPath $full -Recurse -File -ErrorAction SilentlyContinue)
            } elseif (Test-Path -LiteralPath $full -PathType Leaf) {
                @(Get-Item -LiteralPath $full)
            } else {
                @()
            }
            foreach ($f in $targets) {
                $bytes = [IO.File]::ReadAllBytes($f.FullName)
                $bom = $false
                $encName = 'utf-8'
                $enc = [Text.UTF8Encoding]::new($false)
                if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
                    $bom = $true
                    $enc = [Text.UTF8Encoding]::new($true)
                } elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFF -and $bytes[1] -eq 0xFE) {
                    $bom = $true; $encName = 'utf-16le'; $enc = [Text.Encoding]::Unicode
                } elseif ($bytes.Length -ge 2 -and $bytes[0] -eq 0xFE -and $bytes[1] -eq 0xFF) {
                    $bom = $true; $encName = 'utf-16be'; $enc = [Text.Encoding]::BigEndianUnicode
                }
                $raw = $enc.GetString($bytes)
                $crlfCount = ([regex]::Matches($raw, "`r`n")).Count
                $noCrLf = $raw -replace "`r`n", ''
                $lfCount = ([regex]::Matches($noCrLf, "`n")).Count
                $crCount = ([regex]::Matches($noCrLf, "`r")).Count
                $kinds = 0
                if ($crlfCount -gt 0) { $kinds++ }
                if ($lfCount -gt 0) { $kinds++ }
                if ($crCount -gt 0) { $kinds++ }
                $mixed = ($kinds -gt 1)
                $eol = if ($mixed) { 'mixed' } elseif ($crlfCount -gt 0) { 'crlf' } elseif ($lfCount -gt 0) { 'lf' } elseif ($crCount -gt 0) { 'cr' } else { 'none' }
                if ($OnlyMixed -and -not $mixed) { continue }
                if ($OnlyIssues -and -not $mixed) { continue }
                $outPath = if ($isDir -and $f.FullName.StartsWith($basePrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $f.FullName.Substring($basePrefix.Length) -replace '\\', '/'
                } else {
                    $f.FullName
                }
                $items.Add([pscustomobject]@{
                    path        = $outPath
                    sizeBytes   = [long]$bytes.Length
                    encoding    = [pscustomobject]@{ name = $encName; bom = $bom }
                    lineEndings = $eol
                    mixed       = $mixed
                    crlfCount   = $crlfCount
                    lfCount     = $lfCount
                    crCount     = $crCount
                    hasBroken   = $false
                })
            }
        }
        return [pscustomobject]@{ files = @($items.ToArray()) }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'text-info' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'text-info'
    }
}

function Invoke-FileDoReplaceText {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Path,
        [Parameter(Mandatory)][string]$OldFile,
        [Parameter(Mandatory)][string]$NewFile,
        [string]$Expect = '',
        [switch]$DryRun,
        [switch]$AllowShrink,
        [switch]$NoUndo
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $oldFull = ConvertTo-FileDoFullPath $OldFile
        $newFull = ConvertTo-FileDoFullPath $NewFile

        if (Test-FileDoCliOperation 'replace-text') {
            $way = 'filedo'
            $argsList = [System.Collections.Generic.List[string]]::new()
            $argsList.Add('replace-text')
            foreach ($p in $Path) { $argsList.Add((ConvertTo-FileDoFullPath $p)) }
            $argsList.Add('--old-file')
            $argsList.Add($oldFull)
            $argsList.Add('--new-file')
            $argsList.Add($newFull)
            if (-not [string]::IsNullOrWhiteSpace($Expect)) {
                $argsList.Add('--expect')
                $argsList.Add($Expect)
            }
            if ($DryRun) { $argsList.Add('--dry-run') }
            if ($AllowShrink) { $argsList.Add('--allow-shrink') }
            if ($NoUndo) { $argsList.Add('--no-undo') }
            $res = Invoke-FileDoJson -Operation 'replace-text' -Arguments $argsList.ToArray() -AllowExitCodes @(0) -NoStat
            $exitCode = $res.ExitCode
            if (-not $res.Ok -or -not $res.Json.data) {
                throw "filedo replace-text failed (exit $($res.ExitCode)): $($res.Friction)"
            }
            $data = $res.Json.data
            if (-not $data.PSObject.Properties['replacements'] -and $res.Json.PSObject.Properties['numbers'] -and $res.Json.numbers.PSObject.Properties['replacements']) {
                $data | Add-Member -NotePropertyName 'replacements' -NotePropertyValue ([int]$res.Json.numbers.replacements) -Force
            }
            return $data
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        $oldText = [IO.File]::ReadAllText($oldFull, [Text.UTF8Encoding]::new($false))
        $newText = [IO.File]::ReadAllText($newFull, [Text.UTF8Encoding]::new($false))
        $total = 0
        foreach ($p in $Path) {
            $full = ConvertTo-FileDoFullPath $p
            $bytes = [IO.File]::ReadAllBytes($full)
            $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
            $enc = [Text.UTF8Encoding]::new($hasBom)
            $raw = if ($hasBom) { $enc.GetString($bytes, 3, $bytes.Length - 3) } else { $enc.GetString($bytes) }
            $idx = 0
            $count = 0
            while (($idx = $raw.IndexOf($oldText, $idx, [System.StringComparison]::Ordinal)) -ge 0) {
                $count++
                $idx += $oldText.Length
            }
            if ($Expect -and $Expect -ne 'all') {
                $want = [int]$Expect
                if ($count -ne $want) {
                    throw "replace-text expected $want match(es) in '$p', found $count"
                }
            } elseif ($count -eq 0) {
                throw "replace-text found 0 matches in '$p'"
            }
            $total += $count
            if (-not $DryRun) {
                $updated = $raw.Replace($oldText, $newText)
                [IO.File]::WriteAllText($full, $updated, $enc)
            }
        }
        return [pscustomobject]@{ replacements = $total; dryRun = [bool]$DryRun }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'replace-text' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'replace-text'
    }
}

function ConvertTo-FileDoExeName([string]$Name) {
    # Full image name: builds before filedo:FILEDO-1131 match only with `.exe`, and rows are filtered by it.
    $trimmed = $Name.Trim()
    if ($trimmed.EndsWith('.exe', [System.StringComparison]::OrdinalIgnoreCase)) { return $trimmed }
    return "$trimmed.exe"
}

function Get-FileDoProcesses {
    [CmdletBinding()]
    param(
        [string[]]$Name = @(),
        # One process by PID (`--pid`); an absent PID yields an empty list.
        [int]$Id,
        # Adds sessionId and cpuSeconds (`--details`), $null where the OS denies them.
        [switch]$Details
    )
    $byId = $PSBoundParameters.ContainsKey('Id')
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $filterSet = $null
        if ($Name -and $Name.Count -gt 0) {
            $filterSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
            foreach ($n in $Name) {
                if ([string]::IsNullOrWhiteSpace($n)) { continue }
                [void]$filterSet.Add((ConvertTo-FileDoExeName $n))
            }
        }

        if ((Test-FileDoCliOperation 'query processes') -and
            (-not $byId -or (Test-FileDoCliOption -Operation 'query processes' -Option '--pid')) -and
            (-not $Details -or (Test-FileDoCliOption -Operation 'query processes' -Option '--details'))) {
            $args = @('query', 'processes')
            if ($filterSet -and $filterSet.Count -eq 1) { $args += @('--name', @($filterSet)[0]) }
            if ($byId) { $args += @('--pid', [string]$Id) }
            if ($Details) { $args += '--details' }
            $res = Invoke-FileDoJson -Operation 'query processes' -Arguments $args -NoStat
            if ($res.Available -and $res.Ok -and $res.Json.data -and $res.Json.data.PSObject.Properties['processes']) {
                $way = 'filedo'
                $exitCode = $res.ExitCode
                $out = [System.Collections.Generic.List[object]]::new()
                foreach ($p in @($res.Json.data.processes)) {
                    if (-not $p) { continue }
                    if ($filterSet -and -not $filterSet.Contains([string]$p.name)) { continue }
                    if ($byId -and [int]$p.pid -ne $Id) { continue }
                    $row = [pscustomobject]@{
                        pid             = [int]$p.pid
                        parentPid       = if ($p.PSObject.Properties['parentPid']) { $p.parentPid } else { $null }
                        name            = [string]$p.name
                        path            = if ($p.PSObject.Properties['path']) { [string]$p.path } else { $null }
                        workingSetBytes = if ($p.PSObject.Properties['workingSetBytes']) { [long]$p.workingSetBytes } else { $null }
                        startedAt       = if ($p.PSObject.Properties['startedAt']) { [string]$p.startedAt } else { $null }
                    }
                    if ($Details) {
                        $row | Add-Member -NotePropertyName sessionId -NotePropertyValue $(if ($p.PSObject.Properties['sessionId']) { [int]$p.sessionId } else { $null })
                        $row | Add-Member -NotePropertyName cpuSeconds -NotePropertyValue $(if ($p.PSObject.Properties['cpuSeconds']) { [double]$p.cpuSeconds } else { $null })
                    }
                    $out.Add($row)
                }
                return @($out.ToArray())
            }
            $exitCode = $res.ExitCode
            $reason = if (-not $res.Available) { Get-FileDoFallbackReason 'op-missing' } else { 'filedo-failed' }
        } else {
            $reason = Get-FileDoFallbackReason 'op-missing'
        }

        $nativeProcs = if ($byId) {
            @(Get-Process -Id $Id -ErrorAction SilentlyContinue | Where-Object { -not $filterSet -or $filterSet.Contains("$($_.ProcessName).exe") })
        } elseif ($Name -and $Name.Count -gt 0) {
            $shortNames = @($Name | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Trim()) })
            @(Get-Process -Name $shortNames -ErrorAction SilentlyContinue)
        } else {
            @(Get-Process -ErrorAction SilentlyContinue)
        }
        $fallback = [System.Collections.Generic.List[object]]::new()
        foreach ($p in $nativeProcs) {
            $pPath = $null
            try { $pPath = $p.Path } catch { }
            $row = [pscustomobject]@{
                pid             = [int]$p.Id
                parentPid       = $null
                name            = "$($p.ProcessName).exe"
                path            = $pPath
                workingSetBytes = [long]$p.WorkingSet64
                startedAt       = $null
            }
            if ($Details) {
                $session = $null
                try { $session = [int]$p.SessionId } catch { }
                $cpu = $null
                try { if ($null -ne $p.TotalProcessorTime) { $cpu = [double]$p.TotalProcessorTime.TotalSeconds } } catch { }
                $row | Add-Member -NotePropertyName sessionId -NotePropertyValue $session
                $row | Add-Member -NotePropertyName cpuSeconds -NotePropertyValue $cpu
            }
            $fallback.Add($row)
        }
        $exitCode = 0
        return @($fallback.ToArray())
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'processes' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query processes'
    }
}

function Invoke-FileDoProcessCountCore([string]$Name) {
    $exeName = ConvertTo-FileDoExeName $Name
    $res = Invoke-FileDoJson -Operation 'query processes' -Arguments @('query', 'processes', '--name', $exeName) -AllowExitCodes @(0) -NoStat
    if ($res.Available -and $res.Ok -and $null -ne $res.Json -and $res.Json.PSObject.Properties['data'] -and $null -ne $res.Json.data -and $res.Json.data.PSObject.Properties['processes']) {
        return @{
            Count    = @($res.Json.data.processes).Count
            Way      = 'filedo'
            ExitCode = $res.ExitCode
            Reason   = ''
        }
    }
    $why = if (-not $res.Available) { Get-FileDoFallbackReason 'op-missing' } else { 'filedo-failed' }
    $short = [IO.Path]::GetFileNameWithoutExtension($Name.Trim())
    $cnt = @(Get-Process -Name $short -ErrorAction SilentlyContinue).Count
    return @{
        Count    = $cnt
        Way      = 'fallback'
        ExitCode = 0
        Reason   = $why
    }
}

function Get-FileDoProcessCount {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $core = Invoke-FileDoProcessCountCore -Name $Name
        $way = $core.Way
        $exitCode = $core.ExitCode
        $reason = $core.Reason
        return [int]$core.Count
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'process-count' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query processes'
    }
}

function Test-FileDoProcessRunning {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $core = Invoke-FileDoProcessCountCore -Name $Name
        $way = $core.Way
        $exitCode = $core.ExitCode
        $reason = $core.Reason
        return ([int]$core.Count -gt 0)
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'process-running' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query processes'
    }
}

function Get-FileDoSystemInfo {
    [CmdletBinding()]
    param()
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $res = Invoke-FileDoJson -Operation 'query system' -Arguments @('query', 'system') -NoStat
        if ($res.Available -and $res.Ok -and $res.Json.data) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            return $res.Json.data
        }
        $reason = if (-not $res.Available) { Get-FileDoFallbackReason 'op-missing' } else { 'filedo-failed' }
        $uptimeSec = if ([Environment].GetProperty('TickCount64')) {
            [long]([Environment]::TickCount64 / 1000)
        } else {
            [long]([uint32][Environment]::TickCount / 1000)
        }
        $procName = $null
        $physCores = $null
        try {
            # Named properties only: a full read samples LoadPercentage and takes about a second.
            $cpu = Get-CimInstance Win32_Processor -Property Name, NumberOfCores -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($cpu) {
                $procName = ([string]$cpu.Name -replace '\s+', ' ').Trim()
                $physCores = [int]$cpu.NumberOfCores
            }
        } catch { }
        $exitCode = 0
        $v = [Environment]::OSVersion.Version
        return [pscustomobject]@{
            architecture           = if ([Environment]::Is64BitOperatingSystem) { 'x64' } else { 'x86' }
            osVersion              = "$($v.Major).$($v.Minor).$($v.Build)"
            processorName          = $procName
            physicalCores          = $physCores
            logicalProcessors      = [Environment]::ProcessorCount
            totalPhysicalBytes     = $null
            availablePhysicalBytes = $null
            uptimeSeconds          = $uptimeSec
        }
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'system-info' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query system'
    }
}

function Wait-FileDoPid {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][int]$ProcessId,
        [string]$Timeout = '10s'
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        # Exit 0 = exited during wait, 11 = already not running, 2 = timed out.
        $res = Invoke-FileDoJson -Operation 'wait' -Arguments @('wait', '--pid', [string]$ProcessId, '--timeout', $Timeout) -AllowExitCodes @(0, 2, 11) -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            return ($res.ExitCode -eq 0 -or $res.ExitCode -eq 11)
        }
        $reason = Get-FileDoFallbackReason 'op-missing'
        try {
            $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
            if (-not $p) { return $true }
            $ms = ConvertTo-FileDoTimeoutMs $Timeout 10000
            return $p.WaitForExit($ms)
        } catch {
            return $true
        }
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'wait-pid' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'wait'
    }
}

function Wait-FileDoPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet('exists', 'absent', 'stable', 'unlocked')][string]$Condition,
        [string]$Timeout = '10s'
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        $res = Invoke-FileDoJson -Operation 'wait' -Arguments @('wait', $full, "--$Condition", '--timeout', $Timeout) -AllowExitCodes @(0, 2) -NoStat
        if ($res.Available) {
            $way = 'filedo'
            $exitCode = $res.ExitCode
            return ($res.ExitCode -eq 0)
        }
        $reason = Get-FileDoFallbackReason 'op-missing'
        $ms = ConvertTo-FileDoTimeoutMs $Timeout 10000
        $deadline = [datetime]::UtcNow.AddMilliseconds($ms)
        while ($true) {
            $exists = Test-Path -LiteralPath $full
            if ($Condition -eq 'exists' -and $exists) { return $true }
            if ($Condition -eq 'absent' -and -not $exists) { return $true }
            if ($Condition -eq 'stable' -and $exists) { return $true }
            if ($Condition -eq 'unlocked' -and $exists) {
                try {
                    $fs = [IO.File]::Open($full, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
                    $fs.Dispose()
                    return $true
                } catch { }
            }
            if ([datetime]::UtcNow -ge $deadline) { break }
            Start-Sleep -Milliseconds 100
        }
        return $false
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'wait-path' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'wait'
    }
}

function Wait-FileDoProcess {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name,
        [switch]$Absent,
        [string]$Timeout = '10s',
        [string]$Poll = '200ms'
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $exeName = ConvertTo-FileDoExeName $Name
        $hasWaitName = (Test-FileDoCliOperation 'wait') -and
            (Test-FileDoCliOption -Operation 'wait' -Option '--name') -and
            (-not $Absent -or (Test-FileDoCliOption -Operation 'wait' -Option '--absent'))
        if ($hasWaitName) {
            $argsList = [System.Collections.Generic.List[string]]::new()
            $argsList.Add('wait')
            $argsList.Add('--name')
            $argsList.Add($exeName)
            if ($Absent) { $argsList.Add('--absent') }
            $argsList.Add('--timeout')
            $argsList.Add($Timeout)
            if (-not [string]::IsNullOrWhiteSpace($Poll) -and (Test-FileDoCliOption -Operation 'wait' -Option '--poll')) {
                $argsList.Add('--poll')
                $argsList.Add($Poll)
            }
            $res = Invoke-FileDoJson -Operation 'wait' -Arguments $argsList.ToArray() -AllowExitCodes @(0, 2) -NoStat
            if ($res.Available -and ($res.ExitCode -eq 0 -or $res.ExitCode -eq 2)) {
                $way = 'filedo'
                $exitCode = $res.ExitCode
                return ($res.ExitCode -eq 0)
            }
            $exitCode = $res.ExitCode
            $reason = if (-not $res.Available) { Get-FileDoFallbackReason 'op-missing' } else { 'filedo-failed' }
        } else {
            $reason = if (Test-FileDoCliOperation 'wait') { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        }

        $timeoutMs = ConvertTo-FileDoTimeoutMs $Timeout 10000
        $pollMs = ConvertTo-FileDoTimeoutMs $Poll 200
        if ($pollMs -lt 10) { $pollMs = 10 }
        $deadline = [datetime]::UtcNow.AddMilliseconds($timeoutMs)
        while ($true) {
            $running = Test-FileDoProcessRunning -Name $Name
            if (($Absent -and -not $running) -or (-not $Absent -and $running)) {
                $exitCode = 0
                return $true
            }
            if ([datetime]::UtcNow -ge $deadline) { break }
            Start-Sleep -Milliseconds $pollMs
        }
        $exitCode = 2
        return $false
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'wait-process' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'wait'
    }
}

function Start-FileDoDelay {
    # Pauses through `filedo wait --for`; sleeps natively on an older build or a failed call.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][ValidateRange(1, 2147483647)][int]$Milliseconds
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        if (Test-FileDoCliOption -Operation 'wait' -Option '--for') {
            $res = Invoke-FileDoJson -Operation 'wait' -Arguments @('wait', '--for', "${Milliseconds}ms") -NoStat
            $exitCode = $res.ExitCode
            if ($res.Ok) {
                $way = 'filedo'
                return
            }
            $reason = 'filedo-failed'
        } else {
            $reason = if (Test-FileDoCliOperation 'wait') { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        }
        $left = $Milliseconds - [int]$sw.Elapsed.TotalMilliseconds
        if ($left -gt 0) { Start-Sleep -Milliseconds $left }
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'delay' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'wait'
    }
}

function Stop-FileDoProcess {
    <#
    .SYNOPSIS
        Forcibly stops one process by PID, guarded by its image name and/or start time (RFC3339).
        Returns when it is stopped or already gone; throws when a guard or a safety check refuses it
        (FileDO also refuses system and other users' processes; that refusal is not retried natively).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][int]$Id,
        [string]$Name = '',
        [string]$Started = '',
        # Also stops the descendants (taskkill /T in the native path).
        [switch]$Tree
    )
    if (-not $Name -and -not $Started) { throw 'Stop-FileDoProcess needs -Name or -Started as a guard against a reused PID.' }
    $exeName = if ($Name) { ConvertTo-FileDoExeName $Name } else { '' }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $usable = (Test-FileDoCliOption -Operation 'process stop' -Option '--pid') -and
            (Test-FileDoCliOption -Operation 'process stop' -Option '--force') -and
            (-not $exeName -or (Test-FileDoCliOption -Operation 'process stop' -Option '--name')) -and
            (-not $Started -or (Test-FileDoCliOption -Operation 'process stop' -Option '--started')) -and
            (-not $Tree -or (Test-FileDoCliOption -Operation 'process stop' -Option '--tree'))
        if ($usable) {
            $way = 'filedo'
            $argv = @('process', 'stop', '--pid', [string]$Id, '--force')
            if ($exeName) { $argv += @('--name', $exeName) }
            if ($Started) { $argv += @('--started', $Started) }
            if ($Tree) { $argv += '--tree' }
            # Exit 11 = no such process. Exit 1 is both a guard mismatch and, while filedo:FILEDO-1464
            # is open, a process that has already exited: only the live process table tells them apart.
            $res = Invoke-FileDoJson -Operation 'process stop' -Arguments $argv -AllowExitCodes @(0, 1, 11) -NoStat
            $exitCode = $res.ExitCode
            # The liveness guard stays native: a second FileDO call costs the 5 s self-test (filedo:FILEDO-1460).
            if ($res.ExitCode -eq 0 -or -not (Get-Process -Id $Id -ErrorAction SilentlyContinue)) { return }
            throw "filedo process stop refused PID $Id (exit $($res.ExitCode)): $($res.Raw)"
        }

        $reason = Get-FileDoFallbackReason 'op-missing'
        $p = Get-Process -Id $Id -ErrorAction SilentlyContinue
        if (-not $p) { return }
        if ($exeName -and "$($p.ProcessName).exe" -ine $exeName) { throw "PID $Id is '$($p.ProcessName)', not '$exeName': not stopped." }
        if ($Started) {
            $want = [DateTimeOffset]::Parse($Started, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
            if ([Math]::Abs(($p.StartTime.ToUniversalTime() - $want).TotalSeconds) -ge 1) {
                throw "PID $Id did not start at $Started`: not stopped."
            }
        }
        try {
            if ($Tree) { & taskkill /T /F /PID $Id 2>&1 | Out-Null } else { Stop-Process -InputObject $p -Force -ErrorAction Stop }
        } catch {
            if (Get-Process -Id $Id -ErrorAction SilentlyContinue) { throw }
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if ($way -eq 'fallback' -and -not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'process-stop' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'process stop'
    }
}

function Stop-FileDoChild {
    # Cleanup stop of a System.Diagnostics.Process this script started: a no-op when it is null or gone,
    # and a failure is a warning, never an error thrown out of a finally block.
    param($Process)
    try {
        if ($null -eq $Process -or $Process.HasExited) { return }
        Stop-FileDoProcess -Id $Process.Id -Name $Process.ProcessName
    } catch {
        Write-Warning "Could not stop a child process: $($_.Exception.Message)"
    }
}

function Get-FileDoFileVersion {
    # Version strings of one file, as (Get-Item).VersionInfo ProductVersion / FileVersion give them.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        # Target-first form: older builds do not take the verb first (filedo:FILEDO-1169).
        $res = Invoke-FileDoJson -Operation 'info' -Arguments @($full, 'info') -NoStat
        if ($res.Ok -and $res.Json.PSObject.Properties['data'] -and $res.Json.data -and $res.Json.data.PSObject.Properties['binary']) {
            $bin = $res.Json.data.binary
            if ($bin.PSObject.Properties['productVersionText'] -and $bin.PSObject.Properties['fileVersionText']) {
                $way = 'filedo'
                $exitCode = $res.ExitCode
                return [pscustomobject]@{
                    ProductVersion = [string]$bin.productVersionText
                    FileVersion    = [string]$bin.fileVersionText
                }
            }
        }
        $reason = if (-not $res.Available) { Get-FileDoFallbackReason 'op-missing' } else { 'no-version-data' }
        $info = (Get-Item -LiteralPath $full -Force -ErrorAction Stop).VersionInfo
        return [pscustomobject]@{
            ProductVersion = [string]$info.ProductVersion
            FileVersion    = [string]$info.FileVersion
        }
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'file-version' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'info'
    }
}

function Get-FileDoAccess {
    # Owner SID and access entries (Sid, Type 'allow' / 'deny', Inherited) of one file or folder, as
    # `info --acl` gives them; Get-Acl natively. Registry keys, SDDL and writing stay with Get-Acl.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        if (Test-FileDoCliOption -Operation 'info' -Option '--acl') {
            $res = Invoke-FileDoJson -Operation 'info' -Arguments @('info', $full, '--acl') -NoStat
            $exitCode = $res.ExitCode
            $acl = if ($res.Ok -and $res.Json.PSObject.Properties['data'] -and $res.Json.data -and $res.Json.data.PSObject.Properties['acl']) { $res.Json.data.acl }
            if ($acl -and $acl.PSObject.Properties['owner'] -and $acl.owner -and $acl.owner.PSObject.Properties['sid'] -and $acl.PSObject.Properties['entries']) {
                $way = 'filedo'
                return [pscustomobject]@{
                    OwnerSid = [string]$acl.owner.sid
                    Entries  = @(foreach ($e in @($acl.entries)) { [pscustomobject]@{ Sid = [string]$e.sid; Type = [string]$e.type; Inherited = [bool]$e.inherited } })
                }
            }
            $reason = 'filedo-failed'
        } else {
            $reason = if (Test-FileDoCliOperation 'info') { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        }

        $exitCode = 0
        $native = Get-Acl -LiteralPath $full -ErrorAction Stop
        $sidType = [Security.Principal.SecurityIdentifier]
        return [pscustomobject]@{
            OwnerSid = [string]$native.GetOwner($sidType).Value
            Entries  = @(foreach ($r in $native.GetAccessRules($true, $true, $sidType)) {
                    [pscustomobject]@{ Sid = [string]$r.IdentityReference.Value; Type = $r.AccessControlType.ToString().ToLowerInvariant(); Inherited = [bool]$r.IsInherited }
                })
        }
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'access' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'info'
    }
}

function Get-FileDoThreads {
    # Thread rows of one process (`query processes --pid <n> --threads`): id, cpuSeconds and
    # contextSwitches since the thread started, state, waitReason, startAddress. $null when FileDO
    # cannot answer, so the caller keeps its own native sampling.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][int]$Id
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        if ((Test-FileDoCliOption -Operation 'query processes' -Option '--threads') -and
            (Test-FileDoCliOption -Operation 'query processes' -Option '--pid')) {
            $res = Invoke-FileDoJson -Operation 'query processes' -Arguments @('query', 'processes', '--pid', [string]$Id, '--threads') -NoStat
            $exitCode = $res.ExitCode
            $rows = @(if ($res.Ok -and $res.Json.PSObject.Properties['data'] -and $res.Json.data -and $res.Json.data.PSObject.Properties['processes']) { $res.Json.data.processes })
            if ($rows.Count -eq 1 -and $rows[0].PSObject.Properties['threads']) {
                $way = 'filedo'
                return @($rows[0].threads)
            }
            $reason = 'filedo-failed'
        } else {
            $reason = if (Test-FileDoCliOperation 'query processes') { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        }
        return $null
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'threads' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query processes'
    }
}

function Test-FileDoPaths {
    <#
    .SYNOPSIS
        Batched Test-Path -LiteralPath for file-system paths. Returns a case-insensitive map keyed by
        the paths as passed, each 'file', 'dir' or 'none'. Provider paths (HKCU:, Env:) do not belong here.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Path
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    $via = ''
    try {
        $map = @{}
        if (Test-FileDoCliOperation 'exists') {
            $way = 'filedo'
            # Batches stay well under the Windows command-line limit.
            for ($start = 0; $start -lt $Path.Count; $start += 60) {
                $batch = @($Path[$start..([Math]::Min($start + 59, $Path.Count - 1))])
                $full = @($batch | ForEach-Object { ConvertTo-FileDoFullPath $_ })
                $res = Invoke-FileDoExists -Full $full
                $exitCode = $res.ExitCode
                if ($res.PSObject.Properties['Via']) { $via = 'mcp' }
                $rows = @(if ($res.Ok -and $res.Json.data -and $res.Json.data.PSObject.Properties['paths']) { $res.Json.data.paths })
                if ($rows.Count -ne $batch.Count) { $reason = 'filedo-failed'; break }
                for ($i = 0; $i -lt $batch.Count; $i++) {
                    # A row without a yes/no answer (access denied) is left to the native check.
                    if (-not $rows[$i].PSObject.Properties['exists'] -or $rows[$i].exists -isnot [bool]) { continue }
                    $map[$batch[$i]] = if (-not $rows[$i].exists) { 'none' } elseif ($rows[$i].kind -eq 'file') { 'file' } else { 'dir' }
                }
            }
        } else {
            $reason = Get-FileDoFallbackReason 'op-missing'
        }
        foreach ($p in $Path) {
            if ($map.ContainsKey($p)) { continue }
            $map[$p] = if (Test-Path -LiteralPath $p -PathType Leaf) { 'file' } elseif (Test-Path -LiteralPath $p) { 'dir' } else { 'none' }
        }
        if ($reason) { $way = 'fallback' }
        return $map
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'exists' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $(if ($reason) { $reason } else { $via }) -Operation 'exists'
    }
}

function Get-FileDoPathInfo {
    <#
    .SYNOPSIS
        Size and write time of many paths in one FileDO process. Returns a case-insensitive map keyed by
        the paths as passed; each value has `kind` ('file', 'dir', 'none'), `sizeBytes` (0 unless a file)
        and `modifiedUtc` ([datetime] UTC to 100 ns, as LastWriteTimeUtc; $null for 'none').
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Path
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    $via = ''
    try {
        $map = @{}
        if (Test-FileDoCliOperation 'exists') {
            $way = 'filedo'
            # Batches stay well under the Windows command-line limit.
            for ($start = 0; $start -lt $Path.Count; $start += 60) {
                $batch = @($Path[$start..([Math]::Min($start + 59, $Path.Count - 1))])
                $full = @($batch | ForEach-Object { ConvertTo-FileDoFullPath $_ })
                $res = Invoke-FileDoExists -Full $full
                $exitCode = $res.ExitCode
                if ($res.PSObject.Properties['Via']) { $via = 'mcp' }
                $rows = @(if ($res.Ok -and $res.Json.data -and $res.Json.data.PSObject.Properties['paths']) { $res.Json.data.paths })
                if ($rows.Count -ne $batch.Count) { $reason = 'filedo-failed'; break }
                for ($i = 0; $i -lt $batch.Count; $i++) {
                    $row = $rows[$i]
                    if (-not $row.PSObject.Properties['exists'] -or $row.exists -isnot [bool]) { $reason = 'no-answer'; continue }
                    if (-not $row.exists) {
                        $map[$batch[$i]] = [pscustomobject]@{ kind = 'none'; sizeBytes = [long]0; modifiedUtc = $null }
                        continue
                    }
                    $isFile = $row.kind -eq 'file'
                    # A build whose rows carry no size and time is left to the native read.
                    if (-not $row.PSObject.Properties['modTime'] -or ($isFile -and -not $row.PSObject.Properties['sizeBytes'])) { $reason = 'no-size-time'; continue }
                    $map[$batch[$i]] = [pscustomobject]@{
                        kind        = if ($isFile) { 'file' } else { 'dir' }
                        sizeBytes   = if ($isFile) { [long]$row.sizeBytes } else { [long]0 }
                        modifiedUtc = if ($row.modTime -is [datetime]) { $row.modTime.ToUniversalTime() } else { [DateTimeOffset]::Parse([string]$row.modTime, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime }
                    }
                }
            }
        } else {
            $reason = Get-FileDoFallbackReason 'op-missing'
        }
        foreach ($p in $Path) {
            if ($map.ContainsKey($p)) { continue }
            $item = Get-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue
            $map[$p] = if ($null -eq $item) {
                [pscustomobject]@{ kind = 'none'; sizeBytes = [long]0; modifiedUtc = $null }
            } else {
                [pscustomobject]@{
                    kind        = if ($item.PSIsContainer) { 'dir' } else { 'file' }
                    sizeBytes   = if ($item.PSIsContainer) { [long]0 } else { [long]$item.Length }
                    modifiedUtc = $item.LastWriteTimeUtc
                }
            }
        }
        if ($reason) { $way = 'fallback' }
        return $map
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'path-info' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $(if ($reason) { $reason } else { $via }) -Operation 'exists'
    }
}

function ConvertFrom-FileDoRegistryRow {
    # One value row of `query registry` as { Kind; Value }, or $null when the row does not carry the exact
    # data (masked, cut, not terminated, or a date-like string PowerShell 7 parsed into a [datetime]).
    param([Parameter(Mandatory)]$Row)
    $p = $Row.PSObject.Properties
    if (-not $p['value'] -or -not $p['sizeBytes'] -or ($p['masked'] -and $Row.masked)) { return $null }
    $v = $Row.value
    $size = [long]$Row.sizeBytes
    $kind = $null
    $data = $null
    switch ([string]$Row.type) {
        { $_ -eq 'REG_SZ' -or $_ -eq 'REG_EXPAND_SZ' } {
            if ($v -is [string] -and $size -eq 2 * ($v.Length + 1)) {
                $kind = if ($_ -eq 'REG_SZ') { 'String' } else { 'ExpandString' }
                $data = $v
            }
        }
        'REG_DWORD' {
            if ($size -eq 4 -and ($v -is [int] -or $v -is [long])) {
                $kind = 'DWord'
                $data = [BitConverter]::ToInt32([BitConverter]::GetBytes([uint32]$v), 0)
            }
        }
        'REG_QWORD' {
            if ($size -eq 8 -and ($v -is [int] -or $v -is [long])) { $kind = 'QWord'; $data = [long]$v }
        }
        'REG_MULTI_SZ' {
            $items = @($v)
            $chars = 1
            foreach ($s in $items) { if ($s -is [string]) { $chars += $s.Length + 1 } else { $chars = -1; break } }
            if ($size -eq 2 * $chars) { $kind = 'MultiString'; $data = [string[]]$items }
        }
        'REG_BINARY' {
            if ($v -is [string] -and $v.Length -eq 2 * $size) {
                $bytes = [byte[]]::new([int]$size)
                for ($i = 0; $i -lt $bytes.Length; $i++) { $bytes[$i] = [Convert]::ToByte($v.Substring(2 * $i, 2), 16) }
                $kind = 'Binary'
                $data = $bytes
            }
        }
    }
    if ($null -eq $kind) { return $null }
    return [pscustomobject]@{ Kind = [Microsoft.Win32.RegistryValueKind]$kind; Value = $data }
}

function Get-FileDoRegistryValues {
    <#
    .SYNOPSIS
        Values of one HKCU / HKLM key in one FileDO process: a case-insensitive map name -> { Kind; Value },
        or $null when the key does not exist. -Name asks for one value ($null when it is missing too).
    .DESCRIPTION
        Kind is the RegistryValueKind and Value the data RegistryKey.GetValue gives with
        DoNotExpandEnvironmentNames; the default value is under ''. A value FileDO masks or cannot hand
        over exactly is read natively. The key is written as PowerShell or reg.exe write it (HKCU:\..,
        HKCU\.., HKEY_CURRENT_USER\..). Registry writes stay native: FileDO only reads the registry.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Key,
        [string]$Name
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        if ($Key -notmatch '^(?:(?:Microsoft\.PowerShell\.Core\\)?Registry::)?(HKCU|HKEY_CURRENT_USER|HKLM|HKEY_LOCAL_MACHINE):?\\+(.+?)\\*$') {
            throw "Not a key under HKCU or HKLM: '$Key'."
        }
        $subKey = $Matches[2]
        $isUser = @('HKCU', 'HKEY_CURRENT_USER') -contains $Matches[1]
        $map = @{}
        $inexact = @()
        $answered = $false
        if (-not (Test-FileDoCliOperation 'query registry')) {
            $reason = Get-FileDoFallbackReason 'op-missing'
        } elseif (-not $isUser -and -not [Environment]::Is64BitProcess) {
            $reason = 'wow64'   # a 32-bit host sees another HKLM view than the 64-bit filedo.exe
        } else {
            $argv = @('query', 'registry', "$(if ($isUser) { 'HKCU' } else { 'HKLM' })\$subKey", '--limit', '5000')
            if ($Name) { $argv += @('--value', $Name) }
            $res = Invoke-FileDoJson -Operation 'query registry' -Arguments $argv -AllowExitCodes @(0, 11) -NoStat
            $exitCode = $res.ExitCode
            $data = if ($res.Ok -and $res.Json.PSObject.Properties['data']) { $res.Json.data }
            $status = if ($data -and $data.PSObject.Properties['status']) { [string]$data.status } else { '' }
            if ($exitCode -eq 11 -and $status -eq 'not-found') {
                $way = 'filedo'
                $exitCode = 0
                return $null
            }
            $cut = @('truncated', 'incomplete' | Where-Object { $data -and $data.PSObject.Properties[$_] -and $data.$_ }).Count -gt 0
            if ($exitCode -eq 0 -and $status -eq 'found' -and -not $cut) {
                $answered = $true
                foreach ($row in @(if ($data.PSObject.Properties['values']) { $data.values })) {
                    $rowName = if ($row.name -eq '(Default)') { '' } else { [string]$row.name }
                    $value = ConvertFrom-FileDoRegistryRow -Row $row
                    if ($null -eq $value) { $inexact += $rowName } else { $map[$rowName] = $value }
                }
                if ($inexact.Count -eq 0) { $way = 'filedo'; return $map }
                $reason = 'inexact-value'
            } else {
                $reason = 'filedo-failed'
            }
        }

        $exitCode = 0
        $hive = if ($isUser) { [Microsoft.Win32.Registry]::CurrentUser } else { [Microsoft.Win32.Registry]::LocalMachine }
        $native = $hive.OpenSubKey($subKey)
        if ($null -eq $native) { return $null }
        try {
            foreach ($n in $native.GetValueNames()) {
                if (($Name -and $n -ne $Name) -or ($answered -and $inexact -notcontains $n)) { continue }
                $map[$n] = [pscustomobject]@{
                    Kind  = $native.GetValueKind($n)
                    Value = $native.GetValue($n, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                }
            }
        } finally {
            $native.Dispose()
        }
        if ($Name -and $map.Count -eq 0) { return $null }
        return $map
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'registry' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query registry'
    }
}

function Get-FileDoRegistryValue {
    # One value as (Get-ItemProperty <key> -Name <name> -ErrorAction SilentlyContinue).<name> gives it:
    # $null when the key or the value is missing, REG_EXPAND_SZ expanded.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Key,
        [Parameter(Mandatory)][string]$Name
    )
    $found = Get-FileDoRegistryValues -Key $Key -Name $Name
    if ($null -eq $found) { return $null }
    $entry = $found[$Name]
    if ($entry.Kind -eq 'ExpandString') { return [Environment]::ExpandEnvironmentVariables($entry.Value) }
    if ($entry.Value -is [array]) { return , $entry.Value }
    return $entry.Value
}

function Test-FileDoRegistryKey {
    # Whether an HKCU / HKLM key exists, as Test-Path on the registry provider answers it.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Key
    )
    return ($null -ne (Get-FileDoRegistryValues -Key $Key))
}

function Get-FileDoRegistrySubKeys {
    # Names of the direct subkeys of one HKCU / HKLM key; nothing when the key is missing.
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Key
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        if ($Key -notmatch '^(?:(?:Microsoft\.PowerShell\.Core\\)?Registry::)?(HKCU|HKEY_CURRENT_USER|HKLM|HKEY_LOCAL_MACHINE):?\\+(.+?)\\*$') {
            throw "Not a key under HKCU or HKLM: '$Key'."
        }
        $subKey = $Matches[2]
        $isUser = @('HKCU', 'HKEY_CURRENT_USER') -contains $Matches[1]
        if (-not (Test-FileDoCliOperation 'query registry')) {
            $reason = Get-FileDoFallbackReason 'op-missing'
        } elseif (-not $isUser -and -not [Environment]::Is64BitProcess) {
            $reason = 'wow64'
        } else {
            $res = Invoke-FileDoJson -Operation 'query registry' -Arguments @('query', 'registry', "$(if ($isUser) { 'HKCU' } else { 'HKLM' })\$subKey", '--limit', '5000') -AllowExitCodes @(0, 11) -NoStat
            $exitCode = $res.ExitCode
            $data = if ($res.Ok -and $res.Json.PSObject.Properties['data']) { $res.Json.data }
            $status = if ($data -and $data.PSObject.Properties['status']) { [string]$data.status } else { '' }
            if ($exitCode -eq 11 -and $status -eq 'not-found') {
                $way = 'filedo'
                $exitCode = 0
                return
            }
            $cut = @('truncated', 'incomplete' | Where-Object { $data -and $data.PSObject.Properties[$_] -and $data.$_ }).Count -gt 0
            if ($exitCode -eq 0 -and $status -eq 'found' -and -not $cut) {
                $way = 'filedo'
                if ($data.PSObject.Properties['subkeys']) { return @($data.subkeys | ForEach-Object { [string]$_ }) }
                return
            }
            $reason = 'filedo-failed'
        }

        $exitCode = 0
        $hive = if ($isUser) { [Microsoft.Win32.Registry]::CurrentUser } else { [Microsoft.Win32.Registry]::LocalMachine }
        $native = $hive.OpenSubKey($subKey)
        if ($null -eq $native) { return }
        try {
            return @($native.GetSubKeyNames())
        } finally {
            $native.Dispose()
        }
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'registry' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'query registry'
    }
}

function ConvertFrom-FileDoBytes {
    # Decodes exact file bytes with the BOM detection the native readers use.
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][byte[]]$Bytes,
        [Parameter(Mandatory)][string]$As,
        [Parameter(Mandatory)][Text.Encoding]$Encoding
    )
    if ($As -eq 'Bytes') { return , $Bytes }
    $reader = [IO.StreamReader]::new([IO.MemoryStream]::new($Bytes, $false), $Encoding, $true)
    try {
        if ($As -eq 'Text') { return $reader.ReadToEnd() }
        if ($As -eq 'Raw') {
            $text = $reader.ReadToEnd()
            if ($Bytes.Length -eq 0) { return $null }
            return $text
        }
        $lines = [System.Collections.Generic.List[string]]::new()
        while ($null -ne ($line = $reader.ReadLine())) { $lines.Add($line) }
        return , $lines.ToArray()
    } finally {
        $reader.Dispose()
    }
}

function Read-FileDoFiles {
    <#
    .SYNOPSIS
        Reads one or many files in one FileDO process. Returns a case-insensitive map keyed by the
        paths as passed. FileDO only hands over the exact bytes; decoding happens here.
    .DESCRIPTION
        -As picks the native call each value equals:
          Text         [IO.File]::ReadAllText (string; '' for an empty file)
          Raw          Get-Content -Raw       (string; $null for an empty file)
          Lines        [IO.File]::ReadAllLines (string[])
          ContentLines @(Get-Content)         (string[]; no elements for an empty file)
          Bytes        [IO.File]::ReadAllBytes (byte[])
        -Encoding is used for a file without a BOM (default UTF-8, as ReadAllText and PowerShell 7
        Get-Content). To equal Get-Content without -Encoding under Windows PowerShell 5.1 pass
        ([Text.Encoding]::Default). A path FileDO cannot read is read natively, so a missing or
        locked file throws the native exception. Relative paths start at the PowerShell location.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string[]]$Path,
        [ValidateSet('Text', 'Raw', 'Lines', 'ContentLines', 'Bytes')][string]$As = 'Text',
        [Text.Encoding]$Encoding = [Text.Encoding]::UTF8
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $map = @{}
        if (Test-FileDoCliOption -Operation 'read-text' -Option '--base64') {
            $way = 'filedo'
            # Batches stay well under the Windows command-line limit.
            for ($start = 0; $start -lt $Path.Count; $start += 60) {
                $batch = @($Path[$start..([Math]::Min($start + 59, $Path.Count - 1))])
                $full = @($batch | ForEach-Object { ConvertTo-FileDoFullPath $_ })
                $argv = @('read-text') + $full + @('--base64', '--max-bytes', '256MB')
                $res = Invoke-FileDoJson -Operation 'read-text' -Arguments $argv -AllowExitCodes @(0, 10, 11, 12) -NoStat
                $exitCode = $res.ExitCode
                # One file is answered in `data` itself, several in `data.parts`.
                $data = if ($res.Ok -and $res.Json.PSObject.Properties['data']) { $res.Json.data }
                $parts = @(if ($data) { if ($data.PSObject.Properties['parts']) { $data.parts } else { $data } })
                if ($parts.Count -ne $batch.Count) { $reason = 'filedo-failed'; continue }
                for ($i = 0; $i -lt $batch.Count; $i++) {
                    if (-not $parts[$i].PSObject.Properties['base64']) { $reason = 'filedo-failed'; continue }
                    $bytes = [Convert]::FromBase64String([string]$parts[$i].base64)
                    $map[$batch[$i]] = ConvertFrom-FileDoBytes -Bytes $bytes -As $As -Encoding $Encoding
                }
            }
        } else {
            $reason = if (Test-FileDoCliOperation 'read-text') { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        }
        foreach ($p in $Path) {
            if ($map.ContainsKey($p)) { continue }
            $full = ConvertTo-FileDoFullPath $p
            $map[$p] = switch ($As) {
                'Text' { [IO.File]::ReadAllText($full, $Encoding) }
                'Bytes' { , [IO.File]::ReadAllBytes($full) }
                'Lines' { , [IO.File]::ReadAllLines($full, $Encoding) }
                'Raw' { Get-Content -LiteralPath $full -Raw -ErrorAction Stop -Encoding $(ConvertTo-FileDoGcEncoding $Encoding) }
                'ContentLines' { , [string[]]@(Get-Content -LiteralPath $full -ErrorAction Stop -Encoding $(ConvertTo-FileDoGcEncoding $Encoding)) }
            }
        }
        if ($reason) { $way = 'fallback' }
        return $map
    } catch {
        $exitCode = 1
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'read-text' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'read-text'
    }
}

function ConvertTo-FileDoGcEncoding([Text.Encoding]$Encoding) {
    # Get-Content -Encoding takes an Encoding object on PowerShell 7 and only a name on 5.1.
    if ($PSVersionTable.PSVersion.Major -ge 6) { return $Encoding }
    switch ($Encoding.CodePage) {
        65001 { return 'UTF8' }
        1200 { return 'Unicode' }
        1201 { return 'BigEndianUnicode' }
        default { return 'Default' }
    }
}

function Write-FileDoText {
    <#
    .SYNOPSIS
        Creates, replaces or appends to one file with exact bytes; the content goes to FileDO as
        base64 on stdin, so neither its length nor the console encoding matters.
    .DESCRIPTION
        -Mode Replace (default) equals [IO.File]::WriteAllText / WriteAllBytes, Append equals
        AppendAllText, Create equals opening with FileMode.CreateNew. -Content is encoded with
        -Encoding (default UTF-8 without BOM); -Bom adds the preamble of that encoding (UTF-8 when the
        default), and an encoding object that has a preamble writes it as the native call does.
        Append writes the preamble only into a new or empty file. Nothing is added after the text:
        for Set-Content pass the text with its trailing [Environment]::NewLine. A missing parent
        folder, a read-only or hidden target and any FileDO refusal go to the native call, which
        throws as it always did.
    #>
    [CmdletBinding(DefaultParameterSetName = 'Content')]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory, ParameterSetName = 'Content')][AllowEmptyString()][string]$Content,
        [Parameter(Mandatory, ParameterSetName = 'Bytes')][AllowEmptyCollection()][byte[]]$Bytes,
        [ValidateSet('Create', 'Replace', 'Append')][string]$Mode = 'Replace',
        [Parameter(ParameterSetName = 'Content')][Text.Encoding]$Encoding = [Text.UTF8Encoding]::new($false),
        [Parameter(ParameterSetName = 'Content')][switch]$Bom
    )
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $way = 'fallback'
    $exitCode = 0
    $reason = ''
    try {
        $full = ConvertTo-FileDoFullPath $Path
        $file = [IO.FileInfo]::new($full)
        if ($PSCmdlet.ParameterSetName -eq 'Content') {
            if ($Bom -and $Encoding.GetPreamble().Length -eq 0) { $Encoding = [Text.UTF8Encoding]::new($true) }
            $body = $Encoding.GetBytes($Content)
            $head = [byte[]]@(if ($Mode -ne 'Append' -or -not $file.Exists -or $file.Length -eq 0) { $Encoding.GetPreamble() })
            $data = [byte[]]::new($head.Length + $body.Length)
            [Array]::Copy($head, 0, $data, 0, $head.Length)
            [Array]::Copy($body, 0, $data, $head.Length, $body.Length)
        } else {
            $data = $Bytes
        }

        $guarded = $file.Exists -and (($file.Attributes -band ([IO.FileAttributes]'ReadOnly, Hidden, System, ReparsePoint')) -ne 0)
        if ($guarded) {
            $reason = 'attributes'
        } elseif ((Test-FileDoCliOption -Operation 'write-text' -Option '--stdin') -and
            (Test-FileDoCliOption -Operation 'write-text' -Option '--base64') -and
            (Test-FileDoCliOption -Operation 'write-text' -Option "--$(if ($Mode -eq 'Append') { 'append' } else { 'replace' })")) {
            $argv = @('write-text', $full, '--stdin', '--base64', '--max-bytes', '256MB')
            if ($Mode -eq 'Append') { $argv += '--append' } elseif ($Mode -eq 'Replace') { $argv += '--replace' }
            $res = Invoke-FileDoJson -Operation 'write-text' -Arguments $argv -StdinText ([Convert]::ToBase64String($data)) -AllowExitCodes @(0, 10, 11, 12) -NoStat
            $exitCode = $res.ExitCode
            if ($res.ExitCode -eq 0) {
                $way = 'filedo'
                return
            }
            # A refusal (10, 11, 12) wrote nothing; any other failure may have appended a part.
            if ($Mode -eq 'Append' -and @(10, 11, 12) -notcontains $res.ExitCode) {
                throw "filedo write-text --append failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
            }
            $reason = 'filedo-failed'
        } else {
            $reason = if (Test-FileDoCliOperation 'write-text') { 'option-missing' } else { Get-FileDoFallbackReason 'op-missing' }
        }

        $exitCode = 0
        $fileMode = switch ($Mode) { 'Create' { 'CreateNew' } 'Append' { 'Append' } default { 'Create' } }
        if ($Mode -eq 'Replace') {
            [IO.File]::WriteAllBytes($full, $data)
        } else {
            $stream = [IO.FileStream]::new($full, [IO.FileMode]$fileMode, [IO.FileAccess]::Write, [IO.FileShare]::Read)
            try { $stream.Write($data, 0, $data.Length) } finally { $stream.Dispose() }
        }
    } catch {
        if ($exitCode -eq 0) { $exitCode = 1 }
        if (-not $reason) { $reason = 'error' }
        throw
    } finally {
        $sw.Stop()
        Write-FileDoStatRecord -Step 'write-text' -Way $way -Ms $sw.Elapsed.TotalMilliseconds -ExitCode $exitCode -Reason $reason -Operation 'write-text'
    }
}
