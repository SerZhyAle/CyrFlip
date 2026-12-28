<#
.SYNOPSIS
    Fast (<=5 s) AST gate enforcing FileDO helper usage across repository PowerShell scripts
    (built from the CYRFLP-0582 inventory; ticket CYRFLP-0624).

.DESCRIPTION
    Parses every .ps1 and .psm1 file in the repository (outside generated, vendor, plan, and temp
    folders) and verifies:
      1. Zero PowerShell parse errors (including helper and check scripts).
      2. Every native file, process, or registry step (cmdlet, static .NET IO/Process/
         FileVersionInfo/Thread call, .Kill/.CloseMainWindow/.OpenSubKey/.CreateSubKey, or
         .VersionInfo) carries a recorded reason. Scripts that never load scripts/FileDoCli.ps1
         (or the UI test module) receive no default preload excuse.

    Uses scripts/FileDoCli.ps1 (Get-FileDoList) with automatic native fallback when filedo.exe is
    absent or FILEDO_CLI_DISABLE=1. Safe under Set-StrictMode -Version Latest in PowerShell 7 and 5.1.

.NOTES
    Exit codes (CHECK-VERDICT):
      0 = PASS
      1 = FAIL (parse error or unexplained native step)
      2 = COULD NOT VERIFY (missing helper, missing root, or no matching scripts)
#>
[CmdletBinding()]
param(
    [string]$Only = '',       # one script, as a repository-relative forward-slash path
    [string]$Root = '',       # default: walk up from $PSScriptRoot to build.ps1
    [string]$Reason = '',     # list steps classified under one reason
    [switch]$Unexplained,     # list unexplained steps in inventory format
    [switch]$Table            # print the reason table with file:line locations
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDir = $PSScriptRoot
$toolsDir = Split-Path -Parent $scriptDir
if (-not $Root) {
    $Root = $scriptDir
    while ($Root -and -not [IO.File]::Exists((Join-Path $Root 'build.ps1'))) {
        $Root = Split-Path -Parent $Root
    }
}

Import-Module (Join-Path $scriptDir 'CheckVerdict.psm1') -Force
Set-CheckSubject 'script-filedo'

$fileDoHelper = Join-Path $toolsDir 'FileDoCli.ps1'
if (-not (Test-Path -LiteralPath $fileDoHelper -PathType Leaf)) {
    Add-CheckFinding -Severity notverified -Name 'helper-missing' -Reason "scripts/FileDoCli.ps1 not found at $fileDoHelper"
    Complete-Check
}
. $fileDoHelper

if (-not $Root) {
    Add-CheckFinding -Severity notverified -Name 'root-missing' -Reason 'Could not locate repository root containing build.ps1'
    Complete-Check
}
$Root = [IO.Path]::GetFullPath($Root)
$rootState = Test-FileDoPaths -Path @($Root)
if ($rootState[$Root] -ne 'dir') {
    Add-CheckFinding -Severity notverified -Name 'root-not-found' -Reason "Scan root does not exist: $Root"
    Complete-Check
}

$rxSkip = [regex]::new('^(PLAN|temp|bin|obj|artifacts|packages|vscode-extension|site|node_modules|\.git)/', 'IgnoreCase,Compiled')
$self = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($s in @('scripts/FileDoCli.ps1', 'scripts/FileDoStats.ps1', 'scripts/checks/Test-FileDoCli.ps1', 'scripts/checks/Test-ScriptFileDo.ps1')) {
    [void]$self.Add($s)
}

$files = [Collections.Generic.List[string]]::new()
if ($Only) {
    $normOnly = ($Only -replace '\\', '/').TrimStart('.', '/')
    if ($rxSkip.IsMatch($normOnly)) {
        Add-CheckFinding -Severity notverified -Name 'only-skipped' -Reason "Script '$normOnly' lies in a skipped directory"
        Complete-Check
    }
    $onlyFull = Join-Path $Root ($normOnly -replace '/', [IO.Path]::DirectorySeparatorChar)
    if ((Test-FileDoPaths -Path @($onlyFull))[$onlyFull] -ne 'file') {
        Add-CheckFinding -Severity notverified -Name 'only-missing' -Reason "no script matches '$Only'"
        Complete-Check
    }
    $files.Add($normOnly)
} else {
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($pat in '*.ps1', '*.psm1') {
        foreach ($entry in @(Get-FileDoList -Path $Root -Name $pat -Type file -Recurse -Force)) {
            if (-not $entry -or -not $entry.path) { continue }
            $rel = ([string]$entry.path) -replace '\\', '/'
            if ($rxSkip.IsMatch($rel)) { continue }
            if ($seen.Add($rel)) { $files.Add($rel) }
        }
    }
    $files.Sort([StringComparer]::OrdinalIgnoreCase)
}

if ($files.Count -eq 0) {
    Add-CheckFinding -Severity notverified -Name 'no-scripts' -Reason "no script matches '$Only'"
    Complete-Check
}

function New-OrdinalSet([string[]]$Items) {
    $set = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $Items) { [void]$set.Add($item) }
    return $set
}

$fileCmdSet = New-OrdinalSet @(
    'Test-Path', 'New-Item', 'Remove-Item', 'Copy-Item', 'Move-Item', 'Rename-Item', 'Get-Item', 'Get-ChildItem',
    'Get-Content', 'Set-Content', 'Add-Content', 'Out-File', 'Get-FileHash', 'Resolve-Path', 'Expand-Archive',
    'Compress-Archive', 'Clear-Content', 'Select-String', 'Tee-Object', 'Export-Csv', 'Import-Csv', 'Export-Clixml',
    'Import-Clixml', 'Get-Acl', 'Set-Acl', 'ls', 'dir', 'gci', 'cat', 'type', 'rm', 'del', 'cp', 'copy', 'mv', 'move',
    'md', 'mkdir', 'ni', 'ri', 'gc', 'sc', 'rd', 'rmdir', 'icacls', 'robocopy', 'xcopy', 'tar', 'findstr'
)
$processCmdSet = New-OrdinalSet @(
    'Start-Sleep', 'Wait-Process', 'Stop-Process', 'Get-Process', 'taskkill', 'tasklist', 'Get-CimInstance', 'Get-WmiObject',
    'Get-Service', 'Get-PSDrive', 'Get-Volume', 'Get-Disk', 'Get-WinEvent', 'Get-Counter', 'Get-ComputerInfo'
)
$registryCmdSet = New-OrdinalSet @('Get-ItemProperty', 'Get-ItemPropertyValue', 'Set-ItemProperty', 'New-ItemProperty', 'Remove-ItemProperty', 'reg', 'reg.exe')
$aclCmdSet = New-OrdinalSet @('Get-Acl', 'Set-Acl', 'icacls')
$regDirectSet = New-OrdinalSet @('Set-ItemProperty', 'New-ItemProperty', 'Remove-ItemProperty', 'reg', 'reg.exe', '.CreateSubKey()')
$objectCmdSet = New-OrdinalSet @('Import-Csv', 'Export-Csv', 'Import-Clixml', 'Export-Clixml')
$memberSet = New-OrdinalSet @('Kill', 'CloseMainWindow', 'OpenSubKey', 'CreateSubKey')
$windowFnSet = New-OrdinalSet @('Restore-AuditProfile', 'Enter-AuditProfile', 'Stop-CyrFlipApp')
$sampleFnSet = New-OrdinalSet @('Stop-AuditProbe', 'Get-AuditResourceSample', 'Get-AppResourceUsage', 'Send-VictimCommand')
$sleepSet = New-OrdinalSet @('Start-Sleep', '[Threading.Thread]::Sleep', '[System.Threading.Thread]::Sleep')
$gateFileSet = New-OrdinalSet @(
    'scripts/checks/Test-ReleaseAutomation.ps1', 'scripts/checks/Test-StoreChannelPreflight.ps1', 'scripts/checks/Test-SettingsShotsVerification.ps1',
    'scripts/help/Test-ContextHelp.ps1', 'scripts/audit/Test-SceneCoverage.ps1', 'scripts/release/Render-ReleaseNotes.ps1',
    'scripts/release/Invoke-ReleaseChain.ps1', 'publishing/msix/Invoke-StoreChannelPreflight.ps1', 'publishing/msix/Invoke-StoreSubmission.ps1'
)

$rxModulePrefix = [regex]::new('^Microsoft\.PowerShell\.\w+\\', 'IgnoreCase,Compiled')
$rxHelperCall = [regex]::new('^[A-Z][a-z]+-FileDo\w+$', 'IgnoreCase,Compiled')
$rxFileDoWord = [regex]::new('filedo', 'IgnoreCase,Compiled')
$rxImportMod = [regex]::new('Import-Module.*(CyrFlip\.|uiTest|rig|\$module)', 'IgnoreCase,Compiled')
$rxType = [regex]::new('^(System\.)?(IO\.(File|Directory|FileInfo|DirectoryInfo|FileStream|StreamReader|StreamWriter|DriveInfo|Compression\.\w+)|Diagnostics\.(Process|FileVersionInfo)|Threading\.Thread)$', 'IgnoreCase,Compiled')
$rxProvider = [regex]::new('((?<!\$)Env:|Function:|Variable:|Cert:)', 'IgnoreCase,Compiled')
$rxRegistry = [regex]::new('HKCU|HKLM|HKEY_|Registry::|(?:-Path |-LiteralPath |New-Item |Remove-Item |Get-Item )"?\$(?:script:)?(?:key|regKey|regPath|appKey|AppKey|RunKey|keyPath|providerPath|State\.KeyPath)\b', 'IgnoreCase,Compiled')
$rxFallbackFn = [regex]::new('^(Get-R0PathStates|Get-R0Entries|Test-HarnessPaths|Test-LedgerPaths|Get-LagPathKinds|Get-StageFileVersion|Get-StageSha256Upper|Test-StagePaths|Get-StageFileLength|Get-UiKitPathKinds|Get-UiKitFileSize|Read-UiKitFiles|Read-Bytes|Read-LangFile|Test-RunPaths|Get-ChainPathKinds|Read-ChainRaw|Get-CyrFlipProcess)$', 'IgnoreCase,Compiled')
$rxFallbackSrc = [regex]::new('if \(\$(texts|sysInfo|selfProc|me|deckTexts)\b|Win32_OperatingSystem', 'IgnoreCase,Compiled')
$rxFallbackNeg = [regex]::new('(-not|!)\s*\(?.*filedo|\$null\s*-eq', 'IgnoreCase,Compiled')
$rxFileDoCli = [regex]::new('FileDoCli', 'IgnoreCase,Compiled')
$rxPreloadVar = [regex]::new('\$fileDo(Helper|Path|Cli)\b', 'IgnoreCase,Compiled')
$rxIdentityLit = [regex]::new('-LiteralPath \$Identity\b', 'IgnoreCase,Compiled')
$rxArchive = [regex]::new('^\[(System\.)?IO\.Compression', 'IgnoreCase,Compiled')
$rxWindowSrc = [regex]::new('MainWindowHandle|CloseMainWindow|^\$liveProc = ', 'IgnoreCase,Compiled')
$rxSampleSrc = [regex]::new('Test-Path \$layoutFile|Get-Process -Id \$inst\.Id', 'IgnoreCase,Compiled')
$rxFaultSrc = [regex]::new('\$denied|\$refused|more\.bin', 'IgnoreCase,Compiled')
$rxChild = [regex]::new('\[(System\.)?Diagnostics\.Process\]::(Start|GetCurrentProcess)|\.Kill\(\)', 'IgnoreCase,Compiled')

$reasons = [ordered]@{
    preload  = @('Runs before the helper is loaded, or inside the assembly loader callback', '-')
    fallback = @('The native fallback itself: runs only without FileDO or without the helper', '-')
    provider = @('`Function:`, `Env:`, `Variable:`, `Cert:` - not files', '-')
    registry = @('Registry write, export or import; FileDO only reads the registry (filedo:FILEDO-0959, by design)', 'CYRFLP-0567')
    acl      = @('An access list written (a deny entry staged as the fault), compared as SDDL, or read from a registry key: `info --acl` reads files and folders only', 'filedo gap (registry keys, SDDL)')
    objects  = @('CSV or CLIXML read and written as PowerShell objects', '-')
    search   = @('Text search, outside the own-programs rule', '-')
    resolve  = @('`Resolve-Path`: path resolution in memory, no file step to replace', '-')
    gate     = @('5 s limit of the fast gates: a helper probe in every script process', 'filedo:FILEDO-1460 (closed), CYRFLP-0566')
    archive  = @('Zip built for a test, and unpacking of the FileDO binary being staged', '-')
    window   = @('Window handles and `CloseMainWindow`, and the `Get-Process` that feeds them; FileDO has no window command', '-')
    sample   = @('Sampled or polled inside a measured interaction, where a FileDO process would change what is measured', '-')
    fault    = @('The native refusal or the raw fill is the thing under test', '-')
    child    = @('Starts or ends a child process with its own streams, not a file step', '-')
    sleep    = @('UI settle and measurement pauses', '-')
}

$astPredicate = [Func[System.Management.Automation.Language.Ast, bool]]{
    param($n)
    ($n -is [System.Management.Automation.Language.CommandAst]) -or
    ($n -is [System.Management.Automation.Language.InvokeMemberExpressionAst]) -or
    ($n -is [System.Management.Automation.Language.MemberExpressionAst])
}

$rows = [Collections.Generic.List[object]]::new()
$helperFiles = 0
$helperCalls = 0
$helperUi = 0
$parseErrors = 0
$native = 0
$nativeOutsideScripts = 0
$collectRows = [bool]($Reason -or $Unexplained -or $Table)
$openRows = [Collections.Generic.List[object]]::new()

foreach ($rel in $files) {
    $tokens = $null
    $errs = $null
    $fullPath = Join-Path $Root ($rel -replace '/', [IO.Path]::DirectorySeparatorChar)
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($fullPath, [ref]$tokens, [ref]$errs)
    if ($errs.Count -gt 0) {
        $parseErrors++
        Add-CheckFinding -Severity fail -Name "parse:$rel" -Reason "${rel}: $($errs[0].Message)"
    }
    if ($self.Contains($rel)) { continue }

    $nodes = $ast.FindAll($astPredicate, $true)
    $here = 0
    $load = [int]::MaxValue
    $steps = [Collections.Generic.List[object]]::new()

    foreach ($node in $nodes) {
        if ($node -is [System.Management.Automation.Language.CommandAst]) {
            $startLine = $node.Extent.StartLineNumber
            if ($node.InvocationOperator -eq 'Dot' -and $startLine -lt $load -and $rxFileDoWord.IsMatch($node.Extent.Text)) {
                $load = $startLine
            }
            $rawName = $node.GetCommandName()
            if (-not $rawName) { continue }
            $name = if ($rawName.StartsWith('Microsoft.PowerShell.', [StringComparison]::OrdinalIgnoreCase)) {
                $rxModulePrefix.Replace($rawName, '')
            } else {
                $rawName
            }
            if ($name -ieq 'Import-Module' -and $startLine -lt $load -and $rxImportMod.IsMatch($node.Extent.Text)) {
                $load = $startLine
            }
            if ($rxHelperCall.IsMatch($name)) { $here++ }
            if ($fileCmdSet.Contains($name) -or $processCmdSet.Contains($name) -or $registryCmdSet.Contains($name)) {
                $steps.Add([pscustomobject]@{ Node = $node; What = $name })
            }
        } elseif ($node -is [System.Management.Automation.Language.InvokeMemberExpressionAst]) {
            $memberName = $node.Member.Extent.Text
            if ($node.Static) {
                $exprText = $node.Expression.Extent.Text.Trim('[', ']')
                if ($rxType.IsMatch($exprText)) {
                    $steps.Add([pscustomobject]@{ Node = $node; What = "[$exprText]::$memberName" })
                }
            } elseif ($memberSet.Contains($memberName)) {
                $steps.Add([pscustomobject]@{ Node = $node; What = ".$memberName()" })
            }
        } elseif ($node.Member.Extent.Text -eq 'VersionInfo') {
            $steps.Add([pscustomobject]@{ Node = $node; What = '.VersionInfo' })
        }
    }

    if ($here -gt 0) {
        $helperFiles++
        $helperCalls += $here
        if ($rel -like 'scripts/uitest/*') { $helperUi += $here }
    }
    if ($steps.Count -eq 0) { continue }

    $lines = $ast.Extent.Text -split "`r?`n"
    $isGateFile = $gateFileSet.Contains($rel)
    $isRenderSettings = $rel -like '*Render-SettingsPages.ps1'
    $isOutsideScripts = $rel -notlike 'scripts/*'

    foreach ($s in $steps) {
        $n = $s.Node
        $line = $n.Extent.StartLineNumber
        $src = if ($line -ge 1 -and $line -le $lines.Length) { $lines[$line - 1].Trim() } else { '' }
        $text = $n.Extent.Text
        $what = $s.What

        # Scope chain: enclosing function, and whether an enclosing if / else branch is the helper-less fallback.
        $fn = '-'
        $fallback = $false
        $p = $n.Parent
        $child = $n
        while ($null -ne $p) {
            if ($fn -eq '-' -and $p -is [System.Management.Automation.Language.FunctionDefinitionAst]) {
                $fn = $p.Name
            }
            if ($p -is [System.Management.Automation.Language.IfStatementAst]) {
                $hasFileDoCond = $false
                foreach ($cl in $p.Clauses) {
                    if ($rxFileDoWord.IsMatch($cl.Item1.Extent.Text)) {
                        $hasFileDoCond = $true
                        break
                    }
                }
                if ($hasFileDoCond) {
                    $inElse = $null -ne $p.ElseClause -and [object]::ReferenceEquals($p.ElseClause, $child)
                    $inNegated = $false
                    $earlier = $false
                    foreach ($cl in $p.Clauses) {
                        $condText = $cl.Item1.Extent.Text
                        $isCond = [object]::ReferenceEquals($cl.Item1, $child)
                        $isBody = [object]::ReferenceEquals($cl.Item2, $child)
                        if ($earlier -and ($isCond -or $isBody)) { $inNegated = $true }
                        if ($rxFileDoWord.IsMatch($condText)) { $earlier = $true }
                        if ($isBody -and $rxFallbackNeg.IsMatch($condText)) { $inNegated = $true }
                        if ($isCond -and $rxFileDoCli.IsMatch($condText)) { $inNegated = $true }
                    }
                    if ($inElse -or $inNegated) { $fallback = $true }
                }
            }
            $child = $p
            $p = $p.Parent
        }

        $why = ''
        if ($what -eq 'Test-Path' -and $rxPreloadVar.IsMatch($src)) { $why = 'preload' }
        elseif ($what -eq 'Test-Path' -and ($fn -like 'Find-Shared*' -or $rxIdentityLit.IsMatch($src) -or $isRenderSettings)) { $why = 'preload' }
        elseif ($aclCmdSet.Contains($what)) { $why = 'acl' }
        elseif ($regDirectSet.Contains($what)) { $why = 'registry' }
        elseif (($what -eq 'New-Item' -or $what -eq 'Remove-Item') -and $rxRegistry.IsMatch($text)) { $why = 'registry' }
        elseif ($rxProvider.IsMatch($text)) { $why = 'provider' }
        elseif ($objectCmdSet.Contains($what)) { $why = 'objects' }
        elseif ($what -eq 'Select-String') { $why = 'search' }
        elseif ($what -eq 'Resolve-Path') { $why = 'resolve' }
        elseif ($fallback -or $rxFallbackFn.IsMatch($fn) -or $rxFallbackSrc.IsMatch($src)) { $why = 'fallback' }
        elseif ($rxArchive.IsMatch($what)) { $why = 'archive' }
        elseif ($rxWindowSrc.IsMatch($src) -or ($what -eq 'Get-Process' -and $windowFnSet.Contains($fn))) { $why = 'window' }
        elseif ($sampleFnSet.Contains($fn) -or $rxSampleSrc.IsMatch($src)) { $why = 'sample' }
        elseif ($rxFaultSrc.IsMatch($src) -or $fn -eq 'Write-AuditVolumeFiller') { $why = 'fault' }
        elseif ($rxChild.IsMatch($what)) { $why = 'child' }
        elseif ($isGateFile) { $why = 'gate' }
        elseif ($sleepSet.Contains($what)) { $why = 'sleep' }
        # A script that never loads the helper gets no preload excuse.
        elseif ($load -ne [int]::MaxValue -and $line -lt $load -and $fn -eq '-') { $why = 'preload' }

        $native++
        if ($isOutsideScripts) { $nativeOutsideScripts++ }

        if ($collectRows) {
            $row = [pscustomobject]@{ File = $rel; Line = $line; Fn = $fn; What = $what; Why = $why; Src = $src }
            $rows.Add($row)
            if (-not $why) { $openRows.Add($row) }
        } elseif (-not $why) {
            $openRows.Add([pscustomobject]@{ File = $rel; Line = $line; Fn = $fn; What = $what; Why = $why; Src = $src })
        }
    }
}

Write-Host "files=$($files.Count) parseErrors=$parseErrors native=$native helperCalls=$helperCalls in $helperFiles files (uitest $helperUi)"
if ($Table -or $Reason -or $Unexplained) {
    Write-Host "native outside scripts/: $nativeOutsideScripts"
}

if ($Unexplained) {
    foreach ($r in $openRows) {
        $snip = $r.Src.Substring(0, [Math]::Min(150, $r.Src.Length))
        Write-Host ('{0}:{1} [{2}] {3} | {4}' -f $r.File, $r.Line, $r.Fn, $r.What, $snip)
    }
}
if ($Reason) {
    foreach ($r in $rows | Where-Object { $_.Why -eq $Reason }) {
        $snip = $r.Src.Substring(0, [Math]::Min(150, $r.Src.Length))
        Write-Host ('{0}:{1} [{2}] {3} | {4}' -f $r.File, $r.Line, $r.Fn, $r.What, $snip)
    }
}
if ($Table) {
    Write-Host '| Places | Where | Reason | FileDO ticket |'
    Write-Host '| ---: | --- | --- | --- |'
    foreach ($g in @($rows | Where-Object { $_.Why } | Group-Object Why | Sort-Object Count -Descending)) {
        $where = ($g.Group | Group-Object File | ForEach-Object {
            $lineNums = (@($_.Group.Line) | Sort-Object -Unique) -join ','
            '`' + ($_.Name -replace '^scripts/', '') + ':' + $lineNums + '`'
        }) -join '; '
        Write-Host "| $($g.Count) | $where | $($reasons[$g.Name][0]) | $($reasons[$g.Name][1]) |"
    }
}

foreach ($r in $openRows) {
    $snip = $r.Src.Substring(0, [Math]::Min(150, $r.Src.Length))
    Add-CheckFinding -Severity fail -Name "native:$($r.File):$($r.Line)" -Reason ("$($r.File):$($r.Line) [$($r.Fn)] $($r.What) | $snip")
}

Complete-Check
