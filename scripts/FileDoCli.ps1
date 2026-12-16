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
    $opOptions = @{}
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
                        $optSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
                        if ($op.PSObject.Properties['options']) {
                            foreach ($opt in @($op.options)) {
                                if ($opt) { [void]$optSet.Add([string]$opt) }
                            }
                            if ($optSet.Contains('nohist')) {
                                [void]$noHistOps.Add($opName)
                            }
                        }
                        $opOptions[$opName] = $optSet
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
        OpOptions = $opOptions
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

function Test-FileDoCliOption {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Operation,
        [Parameter(Mandatory)][string]$Option
    )
    $cli = Resolve-FileDoCli
    if ($null -eq $cli -or -not $cli.OpOptions.ContainsKey($Operation)) { return $false }
    return $cli.OpOptions[$Operation].Contains($Option)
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

    if ((Test-FileDoCliOperation 'backup') -and (-not $IncludeRoot -or (Test-FileDoCliOption -Operation 'backup' -Option '--include-root'))) {
        $args = [System.Collections.Generic.List[string]]::new()
        $args.Add('backup')
        $args.Add($srcFull)
        $args.Add('to')
        $args.Add($dstFull)
        if ($IncludeRoot) { $args.Add('--include-root') }
        $args.Add('y')
        $res = Invoke-FileDoJson -Operation 'backup' -Arguments $args.ToArray()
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

function Move-FileDoItem {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [switch]$Replace,
        [switch]$Permanent
    )
    $srcFull = ConvertTo-FileDoFullPath $Source
    $dstFull = ConvertTo-FileDoFullPath $Destination
    $dstParent = if (Test-Path -LiteralPath $dstFull -PathType Container) { $dstFull } else { Split-Path -Parent $dstFull }
    if ($dstParent -and -not (Test-Path -LiteralPath $dstParent -PathType Container)) {
        [void][IO.Directory]::CreateDirectory($dstParent)
    }

    if (Test-FileDoCliOperation 'move') {
        $args = [System.Collections.Generic.List[string]]::new()
        $args.Add('move')
        $args.Add($srcFull)
        $args.Add('to')
        $args.Add($dstFull)
        if ($Replace) { $args.Add('--replace') }
        $args.Add('--yes')
        if ($Permanent) { $args.Add('--permanent') }
        $allow = if ($Replace) { @(0) } else { @(0, 2) }
        $res = Invoke-FileDoJson -Operation 'move' -Arguments $args.ToArray() -AllowExitCodes $allow
        if (-not $res.Ok) {
            throw "filedo move failed '$Source' -> '$Destination' (exit $($res.ExitCode)): $($res.Friction)"
        }
        return
    }

    Move-Item -LiteralPath $srcFull -Destination $dstFull -Force:$Replace
}

function Get-FileDoArchiveEntries {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path
    )
    $full = ConvertTo-FileDoFullPath $Path
    if (Test-FileDoCliOperation 'archive list') {
        $res = Invoke-FileDoJson -Operation 'archive list' -Arguments @('archive', 'list', $full)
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
}

function Expand-FileDoArchiveEntry {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Entry,
        [Parameter(Mandatory)][string]$OutFile,
        [switch]$Replace
    )
    $srcFull = ConvertTo-FileDoFullPath $Path
    $outFull = ConvertTo-FileDoFullPath $OutFile
    $outParent = Split-Path -Parent $outFull
    if ($outParent -and -not (Test-Path -LiteralPath $outParent -PathType Container)) {
        [void][IO.Directory]::CreateDirectory($outParent)
    }

    if (Test-FileDoCliOperation 'archive extract') {
        $args = [System.Collections.Generic.List[string]]::new()
        $args.Add('archive')
        $args.Add('extract')
        $args.Add($srcFull)
        $args.Add('--entry')
        $args.Add($Entry)
        $args.Add('--out')
        $args.Add($outFull)
        if ($Replace) { $args.Add('--replace') }
        $res = Invoke-FileDoJson -Operation 'archive extract' -Arguments $args.ToArray()
        if ($res.Ok -and (Test-Path -LiteralPath $outFull -PathType Leaf)) {
            return
        }
        throw "filedo archive extract failed for '$Path' entry '$Entry' (exit $($res.ExitCode)): $($res.Friction)"
    }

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
}

function Get-FileDoProcesses {
    [CmdletBinding()]
    param(
        [string[]]$Name = @()
    )
    $filterSet = $null
    if ($Name -and $Name.Count -gt 0) {
        $filterSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($n in $Name) {
            if (-not $n) { continue }
            $exeN = if ($n.EndsWith('.exe', [System.StringComparison]::OrdinalIgnoreCase)) { $n } else { "$n.exe" }
            [void]$filterSet.Add($exeN)
        }
    }

    if (Test-FileDoCliOperation 'query processes') {
        $args = if ($filterSet -and $filterSet.Count -eq 1) {
            $single = @($filterSet)[0]
            @('query', 'processes', '--name', $single)
        } else {
            @('query', 'processes')
        }
        $res = Invoke-FileDoJson -Operation 'query processes' -Arguments $args
        if ($res.Available -and $res.Ok -and $res.Json.data) {
            $out = [System.Collections.Generic.List[object]]::new()
            foreach ($p in @($res.Json.data.processes)) {
                if (-not $p) { continue }
                if ($filterSet -and -not $filterSet.Contains([string]$p.name)) { continue }
                $out.Add([pscustomobject]@{
                    pid             = [int]$p.pid
                    parentPid       = if ($p.PSObject.Properties['parentPid']) { $p.parentPid } else { $null }
                    name            = [string]$p.name
                    path            = if ($p.PSObject.Properties['path']) { [string]$p.path } else { $null }
                    workingSetBytes = if ($p.PSObject.Properties['workingSetBytes']) { [long]$p.workingSetBytes } else { $null }
                    startedAt       = if ($p.PSObject.Properties['startedAt']) { [string]$p.startedAt } else { $null }
                })
            }
            return @($out.ToArray())
        }
    }

    $nativeProcs = if ($Name -and $Name.Count -gt 0) {
        $shortNames = @($Name | Where-Object { $_ } | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
        @(Get-Process -Name $shortNames -ErrorAction SilentlyContinue)
    } else {
        @(Get-Process -ErrorAction SilentlyContinue)
    }
    $fallback = [System.Collections.Generic.List[object]]::new()
    foreach ($p in $nativeProcs) {
        $pPath = $null
        try { $pPath = $p.Path } catch { }
        $fallback.Add([pscustomobject]@{
            pid             = [int]$p.Id
            parentPid       = $null
            name            = "$($p.ProcessName).exe"
            path            = $pPath
            workingSetBytes = [long]$p.WorkingSet64
            startedAt       = $null
        })
    }
    return @($fallback.ToArray())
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
    $procName = $null
    $physCores = $null
    try {
        $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cpu) {
            $procName = ([string]$cpu.Name -replace '\s+', ' ').Trim()
            $physCores = [int]$cpu.NumberOfCores
        }
    } catch { }
    return [pscustomobject]@{
        architecture           = if ([Environment]::Is64BitOperatingSystem) { 'x64' } else { 'x86' }
        osVersion              = [Environment]::OSVersion.Version.ToString()
        processorName          = $procName
        physicalCores          = $physCores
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
