[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'FileDoCli.ps1')
$coverage = Join-Path $PSScriptRoot 'Get-AuditCoverage.ps1'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-audit-' + [guid]::NewGuid().ToString('N') + '.json')

function Assert-Exit {
    param([int] $Expected, [string] $Case)
    # Equals Set-Content -Encoding UTF8: a trailing newline, and a BOM under Windows PowerShell only.
    $json = ($data | ConvertTo-Json -Depth 12) + [Environment]::NewLine
    Write-FileDoText -Path $temporary -Content $json -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $null = & $coverage -Manifest $temporary -IncludeClassB
    if ($LASTEXITCODE -ne $Expected) { throw "$Case expected exit $Expected; got $LASTEXITCODE" }
    Write-Output "$Case : exit $Expected"
}

try {
    # The fixture is built from the files tracked now, so it cannot go stale: an empty manifest
    # makes the checker name every file it expects.
    $data = [pscustomobject]@{ slices = @() }
    Write-FileDoText -Path $temporary -Content ($data | ConvertTo-Json) -Bom:($PSVersionTable.PSVersion.Major -lt 6)
    $files = @(& $coverage -Manifest $temporary -IncludeClassB |
        Where-Object { $_ -like 'UNCOVERED *' } | ForEach-Object { $_.Substring('UNCOVERED '.Length) })
    if ($files.Count -lt 2) { throw "fixture needs at least 2 files; got $($files.Count)" }
    $data.slices = @(
        [pscustomobject]@{ id = 'one'; class = 'A'; state = 'closed'; files = @($files[0]) }
        [pscustomobject]@{ id = 'two'; class = 'A'; state = 'closed'; files = @($files | Select-Object -Skip 1) }
    )

    Assert-Exit 0 'all closed'

    $data.slices[0].state = 'open'
    Assert-Exit 1 'one open'
    $data.slices[0].state = 'closed'

    $file = [string]$data.slices[0].files[0]
    $data.slices[0].files = @($data.slices[0].files | Where-Object { $_ -ne $file })
    Assert-Exit 2 'one missing'
    $data.slices[0].files = @($file) + @($data.slices[0].files)

    $data.slices[1].files = @($file) + @($data.slices[1].files)
    Assert-Exit 2 'one duplicate'
}
finally { Remove-FileDoItem -Path $temporary -Permanent -IgnoreErrors }
exit 0
