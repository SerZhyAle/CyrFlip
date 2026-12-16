# Shared FileDO CLI wrapper for CyrFlip repository automation scripts (CYRFLP-0218 / FILEDO-0312).
# Works under both PowerShell 7 (pwsh) and Windows PowerShell 5.1 (powershell).
# Probes `filedo commands --json` once per process, passes `nohist` ONLY on operations
# whose `options` list includes `nohist` (FILEDO-0338), parses `--json` output with
# friction detection, and falls back cleanly to native PowerShell when filedo.exe is
# absent (e.g. CI runners), disabled via FILEDO_CLI_DISABLE=1, or lacks the operation.
# Verified by: scripts/checks/Test-FileDoCli.ps1

$script:FileDoCliCache = $null
$script:FileDoCliProbed = $false

function Reset-FileDoCliCache {
    $script:FileDoCliCache = $null
    $script:FileDoCliProbed = $false
}

function Resolve-FileDoCli {
    if ($env:FILEDO_CLI_DISABLE -eq '1') {
        return $null
    }
    if ($script:FileDoCliProbed) {
        return $script:FileDoCliCache
    }
    $script:FileDoCliProbed = $true

    $candidates = [System.Collections.Generic.List[string]]::new()
    if ($env:FILEDO_CLI_EXE) { $candidates.Add($env:FILEDO_CLI_EXE) }
    $cmd = Get-Command filedo -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($cmd -and $cmd.Source) { $candidates.Add($cmd.Source) }
    $candidates.Add('C:\GD\tc\SZA\_APP\filedo.exe')
    $candidates.Add('C:\GD\i\filedo.exe')

    $exe = $null
    foreach ($c in $candidates) {
        if ($c -and (Test-Path -LiteralPath $c -PathType Leaf)) {
            $exe = $c
            break
        }
    }
    if (-not $exe) {
        $script:FileDoCliCache = $null
        return $null
    }

    $ops = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $noHistOps = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    try {
        $raw = & $exe commands --json 2>&1
        $code = $LASTEXITCODE
        $text = ($raw | Out-String).Trim()
        if ($code -ne 0 -or -not $text) {
            Write-Warning "[filedo-cli] friction on 'commands --json': exit=$code"
            $script:FileDoCliCache = $null
            return $null
        }
        $manifest = $text | ConvertFrom-Json
        if ($manifest.PSObject.Properties['families']) {
            foreach ($fam in @($manifest.families)) {
                foreach ($op in @($fam.operations)) {
                    if ($op.name) {
                        $opName = [string]$op.name
                        [void]$ops.Add($opName)
                        if ($op.PSObject.Properties['options'] -and (@($op.options) -contains 'nohist')) {
                            [void]$noHistOps.Add($opName)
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
        $script:FileDoCliCache = $null
        return $null
    }

    $script:FileDoCliCache = @{
        Exe       = $exe
        Ops       = $ops
        NoHistOps = $noHistOps
    }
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

function Invoke-FileDoJson {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Operation,
        [Parameter(Mandatory)][string[]]$Arguments,
        [int[]]$AllowExitCodes = @(0)
    )
    $cli = Resolve-FileDoCli
    if ($null -eq $cli -or -not $cli.Ops.Contains($Operation)) {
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

    $rawLines = @(& $cli.Exe @($argv.ToArray()) 2>&1)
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
    $full = ConvertTo-FileDoFullPath $Path
    $res = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', $full)
    if ($res.Available) {
        if (-not $res.Ok -or -not $res.Json.data -or -not $res.Json.data.hash) {
            throw "filedo hash failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
        }
        $hex = [string]$res.Json.data.hash
        return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
    }
    $hex = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
    return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
}

function Get-FileDoMd5 {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Upper
    )
    $full = ConvertTo-FileDoFullPath $Path
    $res = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', $full, '--algo', 'md5')
    if ($res.Available) {
        if (-not $res.Ok -or -not $res.Json.data -or -not $res.Json.data.hash) {
            throw "filedo hash --algo md5 failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
        }
        $hex = [string]$res.Json.data.hash
        return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
    }
    $hex = (Get-FileHash -LiteralPath $full -Algorithm MD5).Hash
    return $(if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() })
}

function Get-FileDoDirSha256Map {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [switch]$Upper
    )
    $full = ConvertTo-FileDoFullPath $Path
    $map = @{}
    $res = Invoke-FileDoJson -Operation 'hash' -Arguments @('hash', $full)
    if ($res.Available) {
        if (-not $res.Ok -or -not $res.Json.data) {
            throw "filedo hash failed for folder '$Path' (exit $($res.ExitCode)): $($res.Friction)"
        }
        foreach ($entry in @($res.Json.data.files)) {
            if (-not $entry -or -not $entry.path -or -not $entry.hash) { continue }
            $rel = ([string]$entry.path) -replace '\\', '/'
            $hex = [string]$entry.hash
            $hex = if ($Upper) { $hex.ToUpperInvariant() } else { $hex.ToLowerInvariant() }
            $map[$rel] = $hex
            $abs = [IO.Path]::GetFullPath((Join-Path $full ($rel -replace '/', '\')))
            $map[$abs] = $hex
        }
        return $map
    }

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
}

function Copy-FileDoItem {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$Replace,
        [switch]$Permanent
    )
    $srcFull = ConvertTo-FileDoFullPath $Source
    $dstFull = ConvertTo-FileDoFullPath $Destination

    if (Test-FileDoCliOperation 'copy') {
        $srcIsDir = Test-Path -LiteralPath $srcFull -PathType Container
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
        if ($Permanent) { $args.Add('--permanent') }
        $allow = if ($Replace) { @(0) } else { @(0, 2) }
        $res = Invoke-FileDoJson -Operation 'copy' -Arguments $args.ToArray() -AllowExitCodes $allow
        if (-not $res.Ok) {
            throw "filedo copy failed '$Source' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
        }
        return
    }

    if (Test-Path -LiteralPath $srcFull -PathType Container) {
        if (-not (Test-Path -LiteralPath $dstFull -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($dstFull)
        }
        foreach ($child in Get-ChildItem -LiteralPath $srcFull -Force) {
            Copy-Item -LiteralPath $child.FullName -Destination $dstFull -Recurse -Force:$Replace
        }
    } else {
        $dstParent = if (Test-Path -LiteralPath $dstFull -PathType Container) { $dstFull } else { Split-Path -Parent $dstFull }
        if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
            [void][IO.Directory]::CreateDirectory($dstParent)
        }
        Copy-Item -LiteralPath $srcFull -Destination $dstFull -Force:$Replace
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

    if (Test-FileDoCliOperation 'delete') {
        $args = [System.Collections.Generic.List[string]]::new()
        $args.Add('delete')
        $args.Add($full)
        $args.Add('--yes')
        if ($Permanent) { $args.Add('--permanent') }
        $res = Invoke-FileDoJson -Operation 'delete' -Arguments $args.ToArray() -AllowExitCodes @(0, 11)
        if ($res.Ok -and -not (Test-Path -LiteralPath $full)) {
            return
        }
        if ($res.ExitCode -eq 11 -and -not (Test-Path -LiteralPath $full)) {
            return
        }
        if ($IgnoreErrors) {
            Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
            return
        }
        throw "filedo delete failed for '$Path' (exit $($res.ExitCode)): $($res.Friction)"
    }

    if ($IgnoreErrors) {
        Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}

function New-FileDoZip {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$IncludeRoot
    )
    $srcFull = ConvertTo-FileDoFullPath $Source
    $dstFull = ConvertTo-FileDoFullPath $Destination
    $dstParent = Split-Path -Parent $dstFull
    if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
        [void][IO.Directory]::CreateDirectory($dstParent)
    }
    if (Test-Path -LiteralPath $dstFull) {
        Remove-FileDoItem -Path $dstFull -Permanent
    }

    # Note: `filedo backup <dir> to <zip>` packs the folder's contents at archive root,
    # so -IncludeRoot falls back to Compress-Archive to preserve the top-level folder prefix.
    if (-not $IncludeRoot -and (Test-FileDoCliOperation 'backup')) {
        $res = Invoke-FileDoJson -Operation 'backup' -Arguments @('backup', $srcFull, 'to', $dstFull, 'y')
        if ($res.Ok -and (Test-Path -LiteralPath $dstFull -PathType Leaf)) {
            return
        }
        throw "filedo backup failed '$Source' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
    }

    if (-not $IncludeRoot -and (Test-Path -LiteralPath $srcFull -PathType Container)) {
        $items = @(Get-ChildItem -LiteralPath $srcFull -Force | ForEach-Object { $_.FullName })
        if ($items.Count -gt 0) {
            Compress-Archive -LiteralPath $items -DestinationPath $dstFull
            return
        }
    }
    Compress-Archive -LiteralPath $srcFull -DestinationPath $dstFull
}

function Expand-FileDoZip {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$Force
    )
    $srcFull = ConvertTo-FileDoFullPath $Path
    $dstFull = ConvertTo-FileDoFullPath $Destination

    if (Test-FileDoCliOperation 'restore') {
        if ($Force -and (Test-Path -LiteralPath $dstFull)) {
            Remove-FileDoItem -Path $dstFull -Permanent
        }
        $res = Invoke-FileDoJson -Operation 'restore' -Arguments @('restore', $srcFull, 'to', $dstFull, 'y')
        if ($res.Ok -and (Test-Path -LiteralPath $dstFull -PathType Container)) {
            return
        }
        throw "filedo restore failed '$Path' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
    }

    if (-not (Test-Path -LiteralPath $dstFull -PathType Container)) {
        [void][IO.Directory]::CreateDirectory($dstFull)
    }
    Expand-Archive -LiteralPath $srcFull -DestinationPath $dstFull -Force:$Force
}

function Get-FileDoProcessCount {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name
    )
    $exeName = if ($Name.EndsWith('.exe', [System.StringComparison]::OrdinalIgnoreCase)) { $Name } else { "$Name.exe" }
    $res = Invoke-FileDoJson -Operation 'query processes' -Arguments @('query', 'processes', '--name', $exeName)
    if ($res.Available -and $res.Ok -and $res.Json.data) {
        return @($res.Json.data.processes).Count
    }
    $short = [IO.Path]::GetFileNameWithoutExtension($Name)
    return @(Get-Process -Name $short -ErrorAction SilentlyContinue).Count
}

function Test-FileDoProcessRunning {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Name
    )
    return ((Get-FileDoProcessCount -Name $Name) -gt 0)
}

function Get-FileDoSystemInfo {
    [CmdletBinding()]
    param()
    $res = Invoke-FileDoJson -Operation 'query system' -Arguments @('query', 'system')
    if ($res.Available -and $res.Ok -and $res.Json.data) {
        return $res.Json.data
    }
    $uptimeSec = if ([Environment].GetProperty('TickCount64')) {
        [long]([Environment]::TickCount64 / 1000)
    } else {
        [long]([uint32][Environment]::TickCount / 1000)
    }
    return [pscustomobject]@{
        architecture           = if ([Environment]::Is64BitOperatingSystem) { 'x64' } else { 'x86' }
        osVersion              = [Environment]::OSVersion.Version.ToString()
        logicalProcessors      = [Environment]::ProcessorCount
        totalPhysicalBytes     = $null
        availablePhysicalBytes = $null
        uptimeSeconds          = $uptimeSec
    }
}

function Wait-FileDoPid {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][int]$ProcessId,
        [string]$Timeout = '10s'
    )
    # Exit 0 = exited during wait, 11 = already not running, 2 = timed out.
    $res = Invoke-FileDoJson -Operation 'wait' -Arguments @('wait', '--pid', [string]$ProcessId, '--timeout', $Timeout) -AllowExitCodes @(0, 2, 11)
    if ($res.Available) {
        return ($res.ExitCode -eq 0 -or $res.ExitCode -eq 11)
    }
    try {
        $p = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
        if (-not $p) { return $true }
        $ms = ConvertTo-FileDoTimeoutMs $Timeout 10000
        return $p.WaitForExit($ms)
    } catch {
        return $true
    }
}

function Wait-FileDoPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet('exists', 'absent', 'stable', 'unlocked')][string]$Condition,
        [string]$Timeout = '10s'
    )
    $full = ConvertTo-FileDoFullPath $Path
    $res = Invoke-FileDoJson -Operation 'wait' -Arguments @('wait', $full, "--$Condition", '--timeout', $Timeout) -AllowExitCodes @(0, 2)
    if ($res.Available) {
        return ($res.ExitCode -eq 0)
    }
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
}
