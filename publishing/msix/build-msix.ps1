<#
    Builds an MSIX package for CyrFlip (Microsoft Store / sideload).

    What it does:
      1. Takes CyrFlip.exe from the released ZIP, or from an explicitly pre-built output (-NoBuild), or publishes
         it from the files on disk (-FromDisk, a local build: .\build-msix.ps1 -FromDisk).
      2. Derives a Store-legal 4-part version (revision forced to 0) from the exe's YY.M.D.HHmm stamp.
      3. Stages the exe + THIRD-PARTY-NOTICES.txt, copies the logo PNGs the identity generator cut (assets/identity/msix/, PRODUCT-IDENTITY).
      4. Fills the AppxManifest.xml placeholders (Identity Name / Publisher / version). The identity
         comes from publishing/msix/identity.json, read first - a run that finds no file stops before it builds.
      5. Packs it into publishing/msix/dist/CyrFlip-<version>-x64.msix with makeappx (-SelfSign: ...-selfsigned.msix).
      6. Reads <Identity>, PublisherDisplayName, the version and the file list back OUT of the packed
         archive and compares them with the values the build reserved (WINDOWS-STORE rules 1-4).

    For the STORE you submit the UNSIGNED .msix - Microsoft re-signs it during certification, so
    you don't need a paid code-signing certificate. The identity in publishing/msix/identity.json IS the set of
    frozen Store anchors reserved in Partner Center (Product > Product identity): Name SZA.CyrFlip,
    Publisher CN=F98ACEDB-1E22-4C39-AF63-F9FCFE807DCD, display name SZA (S0038 RP-2, S0100). They are
    never changed; the script used to default to a test identity Partner Center rejects.

    For LOCAL testing, add -SelfSign: it creates a self-signed cert whose subject equals the Publisher,
    signs the package, and prints how to trust + install it. Add -TestIdentity as well to sideload beside
    an installed Store build (a separate package family, with its own data folder) - with the Store
    identity a self-signed package cannot install over the Store-signed one.

    Examples:
      # Store-ready package, from the ZIP the tag's release run published:
      .\build-msix.ps1 -ReleaseZip ..\CyrFlip-26.6.11.1700-windows-x64.zip -Version 26.6.11.1700

      # Local sideload test of the tag's own build, beside the Store install (self-signed):
      .\build-msix.ps1 -NoBuild -Version 26.6.11.1700 -SelfSign -TestIdentity
#>
[CmdletBinding()]
param(
    # Frozen anchors (hard invariant 1): left empty, they default to the Store identity in publishing/msix/identity.json,
    # never to anything else. A value passed here still goes through the read-back, which compares the
    # packed archive with the file - so another value fails closed, except under -TestIdentity.
    [string] $IdentityName,
    [string] $Publisher,
    [string] $PublisherDisplayName,
    [string] $Configuration       = 'Release',
    [string] $ReleaseZip,
    [string] $Version,
    [switch] $NoBuild,
    # A local build of the files on disk, committed or not: publishes the mainline itself, stamps the current
    # time when -Version is left out, and asks for no tag. The release chain never passes it.
    [switch] $FromDisk,
    [switch] $SelfSign,
    # A local test identity, for a sideload beside the Store build - never for Partner Center.
    [switch] $TestIdentity
)
$ErrorActionPreference = 'Stop'

# The reserved Store anchors, read from publishing/msix/identity.json before anything else is resolved or built
# (S0100): a missing or unreadable file, or a missing field, stops the run here. They are held
# independently of the parameters: whatever a caller passes, the package CyrFlip offers to Partner
# Center is compared against THESE (WINDOWS-STORE rule 1 - a change orphans every installed copy).
# Only -TestIdentity, a local sideload family of its own, may differ.
$IdentityFile = Join-Path $PSScriptRoot 'identity.json'
if (-not (Test-Path -LiteralPath $IdentityFile)) {
    throw "Store identity file not found: $IdentityFile. It pins the frozen Store anchors; nothing is built without it."
}
try { $StoreIdentity = [IO.File]::ReadAllText($IdentityFile) | ConvertFrom-Json }
catch { throw "Store identity file $IdentityFile is not valid JSON: $($_.Exception.Message)" }
foreach ($field in 'IdentityName', 'Publisher', 'PublisherDisplayName', 'StoreId', 'PackageFamilyName') {
    $value = $StoreIdentity.$field
    if ($value -isnot [string] -or [string]::IsNullOrWhiteSpace($value)) {
        throw "Store identity file $IdentityFile has no usable '$field' (a non-empty string is required)."
    }
}
if (-not $StoreIdentity.PackageFamilyName.StartsWith($StoreIdentity.IdentityName + '_', [StringComparison]::Ordinal)) {
    throw "Store identity file ${IdentityFile}: PackageFamilyName '$($StoreIdentity.PackageFamilyName)' does not start with '$($StoreIdentity.IdentityName)_'."
}
$ReservedIdentityName         = $StoreIdentity.IdentityName
$ReservedPublisher            = $StoreIdentity.Publisher
$ReservedPublisherDisplayName = $StoreIdentity.PublisherDisplayName
Write-Host "Store identity (publishing\msix\identity.json): $ReservedIdentityName / $ReservedPublisher / $ReservedPublisherDisplayName, Store ID $($StoreIdentity.StoreId)" -ForegroundColor DarkGray

if (-not $IdentityName)         { $IdentityName         = $ReservedIdentityName }
if (-not $Publisher)            { $Publisher            = $ReservedPublisher }
if (-not $PublisherDisplayName) { $PublisherDisplayName = $ReservedPublisherDisplayName }

if ($TestIdentity) {
    if (-not $SelfSign) { throw '-TestIdentity is for a self-signed local sideload only - add -SelfSign.' }
    $IdentityName = 'SerZhyAle.CyrFlip.Test'
    $Publisher = 'CN=SerZhyAle'
    $PublisherDisplayName = 'SerZhyAle (test)'
}

$MsixDir   = $PSScriptRoot
$RepoRoot  = Split-Path (Split-Path $MsixDir -Parent) -Parent
. (Join-Path $RepoRoot 'scripts\FileDoCli.ps1')
$Csproj    = Join-Path $RepoRoot 'src\CyrFlip.Modern\CyrFlip.Modern.csproj'
$OutDir    = Join-Path $RepoRoot "src\CyrFlip.Modern\bin\$Configuration\net10.0-windows\win-x64\publish"
$LogoDir   = Join-Path $RepoRoot 'assets\identity\msix'
$Stage     = Join-Path $MsixDir 'stage'
$Dist      = Join-Path $MsixDir 'dist'
$Manifest  = Join-Path $MsixDir 'AppxManifest.xml'
$ExtractedRelease = $null
# A refused package must not leave its unpacked copy in the temp folder.
trap { if ($ExtractedRelease) { Remove-FileDoItem -Path $ExtractedRelease -Permanent -IgnoreErrors }; break }

function Find-SdkTool([string] $name) {
    $kitsBin = 'C:\Program Files (x86)\Windows Kits\10\bin'
    $escaped = [regex]::Escape($name)
    $tool = if ((Test-FileDoPaths -Path $kitsBin)[$kitsBin] -eq 'dir') {
        Find-FileDoFile -Root $kitsBin -Name $name |
            Where-Object { $_ -match "[\\/]10[\\/]bin[\\/][^\\/]+[\\/]x64[\\/]$escaped$" } |
            Sort-Object -Descending | Select-Object -First 1
    } else { $null }
    if (-not $tool) { throw "$name not found. Install the Windows 10/11 SDK (winget install Microsoft.WindowsSDK)." }
    return $tool
}

# --- 1. Select the payload -------------------------------------------------
if ($FromDisk -and ($ReleaseZip -or $NoBuild)) { throw '-FromDisk publishes its own exe - do not pass -ReleaseZip or -NoBuild with it.' }
if ($FromDisk -and -not $Version) { $Version = (Get-Date).ToString('yy.M.d.HHmm') }
if (-not $Version -or $Version -notmatch '^\d{2}\.(?:[1-9]|1[0-2])\.(?:[1-9]|[12]\d|3[01])\.\d{4}$') {
    throw 'Pass -Version YY.M.D.HHmm from the release tag.'
}
if ($ReleaseZip -and $NoBuild) { throw 'Use either -ReleaseZip or -NoBuild, not both.' }
if ($FromDisk) {
    # The temporary publish folder is removed with the same cleanup as a ZIP extraction.
    $ExtractedRelease = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-msix-' + [Guid]::NewGuid().ToString('N'))
    & dotnet publish $Csproj -c $Configuration -r win-x64 "-p:Version=$Version" -o $ExtractedRelease --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)." }
    $Exe = Join-Path $ExtractedRelease 'CyrFlip.exe'
    $PayloadFolder = $ExtractedRelease
}
elseif ($ReleaseZip) {
    if ((Test-FileDoPaths -Path $ReleaseZip)[$ReleaseZip] -eq 'none') { throw "Release ZIP not found: $ReleaseZip" }
    $ExtractedRelease = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-msix-' + [Guid]::NewGuid().ToString('N'))
    Expand-FileDoZip -Path $ReleaseZip -Destination $ExtractedRelease -Force -Permanent
    $LegacyExe = @(Find-FileDoFile -Root $ExtractedRelease -Name 'CyrFlip_x86.exe')
    if ($LegacyExe.Count -gt 0) { throw 'Release ZIP contains CyrFlip_x86.exe - MSIX packages only the x64 mainline CyrFlip.exe.' }
    $Exe = @(Find-FileDoFile -Root $ExtractedRelease -Name 'CyrFlip.exe')
    if ($Exe.Count -ne 1) { throw "Release ZIP must contain exactly one CyrFlip.exe (found $($Exe.Count))." }
    $Exe = $Exe[0]
    $PayloadFolder = Split-Path $Exe -Parent
}
elseif ($NoBuild) {
    $Exe = Join-Path $OutDir 'CyrFlip.exe'
    $legacyOutput = Join-Path $OutDir 'CyrFlip_x86.exe'
    $outputState = Test-FileDoPaths -Path $Exe, $legacyOutput
    if ($outputState[$Exe] -eq 'none') {
        throw "CyrFlip.exe not found at $Exe. Check out tag v$Version into a clean tree and run " +
            "'dotnet publish src\CyrFlip.Modern\CyrFlip.Modern.csproj -c $Configuration -r win-x64 -p:Version=$Version' first - the preflight's own build " +
            "lives in a temporary worktree that is gone once release.ps1 finishes."
    }
    if ($outputState[$legacyOutput] -ne 'none') {
        throw "Output folder $OutDir contains CyrFlip_x86.exe - MSIX packages only the x64 mainline CyrFlip.exe."
    }
    $PayloadFolder = $OutDir
}
else {
    throw 'Pass -ReleaseZip, -NoBuild with a build of the tag''s own commit, or -FromDisk for a local build of the files on disk.'
}

# --- 2. Store-legal version (revision must be 0) ----------------------------
# Exe is stamped YY.M.D.HHmm. Map to Major.Minor.Build.0 within the 0..65535 per-part limit:
#   Major = YY, Minor = M*100+D, Build = HHmm, Revision = 0  (monotonic over time, unique per minute).
$versionInfo = Get-FileDoFileVersion -Path $Exe
$fileVer = $versionInfo.FileVersion
if ([version]$fileVer -ne [version]$Version) {
    throw "Payload FileVersion '$fileVer' does not match release tag version '$Version'."
}
# Which commit the exe was built from, not only which version it says (S0038 RP-3; release.yml checks
# the same): a Release build of any tree passes the FileVersion gate, and would go to the Store as code
# no tag names. -FromDisk is that build on purpose, so it has no tag to be compared with.
if ($versionInfo.ProductVersion -match 'debug-trace') {
    throw "Payload ProductVersion '$($versionInfo.ProductVersion)' carries debug-trace instrumentation - Store packages must use the normal Release build."
}
if (-not $FromDisk) {
    $tagCommit = (git -C $RepoRoot rev-parse --verify --quiet "v$Version^{commit}")
    if ($LASTEXITCODE -ne 0 -or -not $tagCommit) { throw "Tag v$Version is not known here - run 'git fetch --tags' first." }
    $wantProduct = "$Version+$($tagCommit.Trim())"
    if ($versionInfo.ProductVersion -ne $wantProduct) {
        throw "Payload ProductVersion '$($versionInfo.ProductVersion)' is not '$wantProduct' - it was not built from tag v$Version."
    }
}
$p = $fileVer.Split('.')
if ($p.Count -lt 4) { throw "Unexpected exe version '$fileVer' (want YY.M.D.HHmm)." }
$yy = [int]$p[0]; $m = [int]$p[1]; $d = [int]$p[2]; $hhmm = [int]$p[3]
$MsixVersion = "$yy.$($m*100+$d).$hhmm.0"
Write-Host "Exe version $fileVer  ->  MSIX version $MsixVersion" -ForegroundColor Green

# --- 3. Stage payload -------------------------------------------------------
if ((Test-FileDoPaths -Path $Stage)[$Stage] -ne 'none') { Remove-FileDoItem -Path $Stage -Permanent }
New-FileDoDirectory -Path (Join-Path $Stage 'Assets') -Permanent
Copy-FileDoItem -Source $Exe -Destination $Stage -Replace -Permanent
# Apache-2.0 notice for the vendored Material Icons glyphs (ICON-EXTERNAL rule 5): the copy inside the
# release ZIP when building from one, else the repository's own. Missing = a failed build.
$payloadNotices = Join-Path $PayloadFolder 'THIRD-PARTY-NOTICES.txt'
$repoNotices = Join-Path $RepoRoot 'THIRD-PARTY-NOTICES.txt'
$noticesState = Test-FileDoPaths -Path $payloadNotices, $repoNotices
$notices = if ($noticesState[$payloadNotices] -ne 'none') { $payloadNotices } else { $repoNotices }
if ($noticesState[$notices] -eq 'none') { throw 'THIRD-PARTY-NOTICES.txt not found in the release payload or the repository root.' }
$StagedNotices = Join-Path $Stage 'THIRD-PARTY-NOTICES.txt'
Copy-FileDoItem -Source $notices -Destination $StagedNotices -Replace -Permanent

# Carried x64 FileDO (CYRFLP-0262, canon "Carried FileDO"): reuse from the release ZIP when present,
# else stage fresh via scripts/Stage-FileDo.ps1 (allowing local build only on -FromDisk).
$StageFileDoDir = Join-Path $Stage 'filedo'
$PayloadFileDoDir = Join-Path $PayloadFolder 'filedo'
$RequiredCarriedFiles = @('filedo.exe', 'filedo.carried', 'LICENSE', 'THIRD-PARTY-NOTICES.txt', 'filedo-version.txt')
$carriedExe = Join-Path $PayloadFileDoDir 'filedo.exe'
$carriedState = Test-FileDoPaths -Path @($RequiredCarriedFiles | ForEach-Object { Join-Path $PayloadFileDoDir $_ })
if ($ReleaseZip -and $carriedState[$carriedExe] -eq 'file') {
    New-FileDoDirectory -Path $StageFileDoDir -Permanent
    foreach ($cf in $RequiredCarriedFiles) {
        $srcCf = Join-Path $PayloadFileDoDir $cf
        if ($carriedState[$srcCf] -ne 'file') {
            throw "Release ZIP payload is missing filedo\$cf (CYRFLP-0262)."
        }
        Copy-FileDoItem -Source $srcCf -Destination (Join-Path $StageFileDoDir $cf) -Replace -Permanent
    }
}
else {
    $stageFileDoArgs = @{
        Destination = $StageFileDoDir
        NoticesPath = $StagedNotices
    }
    if ($FromDisk) { $stageFileDoArgs.AllowLocalBuild = $true }
    & (Join-Path $RepoRoot 'scripts\Stage-FileDo.ps1') @stageFileDoArgs
    if ($LASTEXITCODE -ne 0) { throw "scripts/Stage-FileDo.ps1 failed (exit $LASTEXITCODE)." }
}

if ($ExtractedRelease) {
    try { Remove-FileDoItem -Path $ExtractedRelease -Permanent } catch { Write-Warning "Could not remove temporary release extraction: $ExtractedRelease" }
    $ExtractedRelease = $null
}

# Copy the logo PNGs: renditions of the product mark, cut at their native sizes by the identity generator
# (dotnet run --project tools/IconGen; PRODUCT-IDENTITY 0.3, CYRFLP-0139) and listed with their SHA-256 in
# assets/identity/identity-manifest.json. They are never resampled here. Includes the Square44x44Logo
# targetsize/altform set (ICON-RENDER rule 9) resolved through resources.pri.
$TargetSizes = @(16, 24, 32, 48, 256)
$MsixLogoFiles = [System.Collections.Generic.List[string]]@(
    'Square44x44Logo.png', 'StoreLogo.png', 'Square71x71Logo.png', 'Square150x150Logo.png'
)
foreach ($sz in $TargetSizes) {
    $MsixLogoFiles.Add("Square44x44Logo.targetsize-$sz.png")
    $MsixLogoFiles.Add("Square44x44Logo.targetsize-${sz}_altform-unplated.png")
    $MsixLogoFiles.Add("Square44x44Logo.targetsize-${sz}_altform-lightunplated.png")
}
$logoState = Test-FileDoPaths -Path @($MsixLogoFiles | ForEach-Object { Join-Path $LogoDir $_ })
foreach ($logo in $MsixLogoFiles) {
    $from = Join-Path $LogoDir $logo
    if ($logoState[$from] -eq 'none') { throw "MSIX logo not found: $from - run the identity generator: dotnet run --project tools/IconGen" }
    Copy-FileDoItem -Source $from -Destination (Join-Path $Stage "Assets\$logo") -Replace -Permanent
}
Write-Host "Copied $($MsixLogoFiles.Count) logo assets."

# --- 4. Fill the manifest placeholders --------------------------------------
# Encoding.Default is what Get-Content / Set-Content use per host: UTF-8 on PowerShell 7, ANSI on 5.1.
$xml = (Read-FileDoFiles -Path $Manifest -As Raw -Encoding ([Text.Encoding]::Default))[$Manifest]
$xml = $xml.Replace('__IDENTITY_NAME__',     $IdentityName)
$xml = $xml.Replace('__PUBLISHER__',         $Publisher)
$xml = $xml.Replace('__PUBLISHER_DISPLAY__', $PublisherDisplayName)
$xml = $xml.Replace('__VERSION__',           $MsixVersion)
# AppxManifest.xml must be at the package root.
$StagedManifest = Join-Path $Stage 'AppxManifest.xml'
# Equals Set-Content -Encoding UTF8: a trailing newline, and a BOM on Windows PowerShell only.
Write-FileDoText -Path $StagedManifest -Content ($xml + [Environment]::NewLine) -Encoding ([Text.UTF8Encoding]::new($PSVersionTable.PSVersion.Major -lt 6))

# --- 4b. Index Square44x44Logo targetsize/altform qualifiers into resources.pri (ICON-RENDER rule 9) ---
$makepri = Find-SdkTool 'makepri.exe'
$priConfig = Join-Path ([IO.Path]::GetTempPath()) ('CyrFlip-priconfig-' + [Guid]::NewGuid().ToString('N') + '.xml')
try {
    & $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed (exit $LASTEXITCODE)." }
    & $makepri new /pr $Stage /cf $priConfig /mn $StagedManifest /in $IdentityName /of (Join-Path $Stage 'resources.pri') /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makepri new failed (exit $LASTEXITCODE)." }
}
finally {
    if ((Test-FileDoPaths -Path $priConfig)[$priConfig] -ne 'none') { Remove-FileDoItem -Path $priConfig -Permanent -IgnoreErrors }
}
Write-Host 'Generated resources.pri.'

# --- 5. Pack ----------------------------------------------------------------
New-FileDoDirectory -Path $Dist -Permanent
# WINDOWS-STORE rule 2: the unsigned Store upload and the locally self-signed package never share
# one output name - sharing is how a signed build overwrites, or gets mistaken for, the upload.
$MsixName = "CyrFlip-$MsixVersion-x64$(if ($SelfSign) { '-selfsigned' }).msix"
$MsixPath = Join-Path $Dist $MsixName
$makeappx = Find-SdkTool 'makeappx.exe'
& $makeappx pack /d $Stage /p $MsixPath /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed (exit $LASTEXITCODE)." }
Write-Host "Packed: $MsixPath" -ForegroundColor Green

# --- 6. Optional self-sign for local sideload testing -----------------------
if ($SelfSign) {
    Write-Host 'Self-signing for local testing..' -ForegroundColor Cyan
    $cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq $Publisher } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher `
            -KeyUsage DigitalSignature -FriendlyName 'CyrFlip MSIX test cert' `
            -CertStoreLocation 'Cert:\CurrentUser\My' `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
        Write-Host "Created test cert: $($cert.Thumbprint)"
    }
    $signtool = Find-SdkTool 'signtool.exe'
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $MsixPath
    if ($LASTEXITCODE -ne 0) { throw "signtool failed (exit $LASTEXITCODE)." }

    $cer = Join-Path $Dist 'CyrFlip-test-cert.cer'
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    Write-Host ''
    Write-Host 'Signed. To install locally, trust the cert once (RUN AS ADMIN):' -ForegroundColor Yellow
    Write-Host "  Import-Certificate -FilePath `"$cer`" -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
    Write-Host 'Then install the package:'
    Write-Host "  Add-AppxPackage `"$MsixPath`""
}
else {
    Write-Host ''
    Write-Host 'Unsigned package ready for the Store (Microsoft re-signs on certification).' -ForegroundColor Yellow
    Write-Host 'For a LOCAL test build instead, re-run with -SelfSign.'
}

# --- 7. Read the packed archive back (WINDOWS-STORE rules 1-4, conformance rung 3) -----------
# The package is proven Store-valid out of the packed file, not out of the values that were
# substituted into the manifest: the archive is what Partner Center receives. Any mismatch
# throws, so a bare build can no longer produce a Store-invalid package silently.
$archiveEntries = @(Get-FileDoArchiveEntries -Path $MsixPath)
$readbackManifest = Join-Path ([IO.Path]::GetTempPath()) ("cyrflip-msix-manifest-" + [Guid]::NewGuid().ToString('N') + '.xml')
try {
    $entryNames = @($archiveEntries | ForEach-Object { $_.path })
    if ($SelfSign) {
        if ($entryNames -notcontains 'AppxSignature.p7x') {
            throw "Read-back: the self-signed package carries no AppxSignature.p7x - signtool did not sign it."
        }
    }
    elseif ($entryNames -contains 'AppxSignature.p7x') {
        throw "Read-back: $MsixName carries AppxSignature.p7x - the Store upload must be unsigned (Microsoft signs at certification)."
    }
    if ($entryNames -notcontains 'THIRD-PARTY-NOTICES.txt') {
        throw 'Read-back: THIRD-PARTY-NOTICES.txt is not in the packed archive (WINDOWS-STORE rule 4).'
    }
    foreach ($carriedEntry in @('filedo/filedo.exe', 'filedo/filedo.carried', 'filedo/LICENSE', 'filedo/THIRD-PARTY-NOTICES.txt', 'filedo/filedo-version.txt')) {
        if ($entryNames -notcontains $carriedEntry) {
            throw "Read-back: $carriedEntry is not in the packed archive (CYRFLP-0262, canon Carried FileDO)."
        }
    }
    if ($entryNames -notcontains 'resources.pri') {
        throw 'Read-back: resources.pri is not in the packed archive (ICON-RENDER rule 9).'
    }
    foreach ($logo in $MsixLogoFiles) {
        if ($entryNames -notcontains "Assets/$logo") {
            throw "Read-back: Assets/$logo is not in the packed archive (ICON-RENDER rule 9)."
        }
    }
    if ($entryNames -notcontains 'AppxManifest.xml') { throw 'Read-back: no AppxManifest.xml in the packed archive.' }
    Expand-FileDoArchiveEntry -Path $MsixPath -Entry 'AppxManifest.xml' -OutFile $readbackManifest -Replace -Permanent
    $manifestXmlRaw = (Read-FileDoFiles -Path $readbackManifest)[$readbackManifest]
    $packedManifest = [xml]$manifestXmlRaw
    $identity = $packedManifest.Package.Identity
    # Reserved values, not the parameter values: the bare-build trap was a script defaulting to a
    # self-sign placeholder publisher and producing a Store-invalid package that agreed with itself.
    $wantName         = if ($TestIdentity) { $IdentityName }         else { $ReservedIdentityName }
    $wantPublisher    = if ($TestIdentity) { $Publisher }            else { $ReservedPublisher }
    $wantDisplayName  = if ($TestIdentity) { $PublisherDisplayName } else { $ReservedPublisherDisplayName }
    if ($identity.Name -ne $wantName) {
        throw "Read-back: packed Identity Name '$($identity.Name)' is not the reserved '$wantName'."
    }
    if ($identity.Publisher -ne $wantPublisher) {
        throw "Read-back: packed Identity Publisher '$($identity.Publisher)' is not the reserved '$wantPublisher'."
    }
    if ($identity.Version -ne $MsixVersion) {
        throw "Read-back: packed Identity Version '$($identity.Version)' is not the derived '$MsixVersion'."
    }
    $displayName = $packedManifest.Package.Properties.PublisherDisplayName
    if ($displayName -ne $wantDisplayName) {
        throw "Read-back: packed PublisherDisplayName '$displayName' is not the reserved '$wantDisplayName'."
    }
    $apps = @($packedManifest.Package.Applications.Application)
    if ($apps.Count -ne 1 -or $apps[0].Executable -ne 'CyrFlip.exe') {
        throw "Read-back: AppxManifest.xml must declare exactly one Application (CyrFlip.exe); carried filedo.exe stays private (SIBLING-INVOCATION 0.3 rule 7)."
    }
    if ($manifestXmlRaw -match 'Alias="[^"]*filedo') {
        throw "Read-back: AppxManifest.xml must not register a filedo execution alias (SIBLING-INVOCATION 0.3 rule 7)."
    }
}
finally { Remove-FileDoItem -Path $readbackManifest -Permanent -IgnoreErrors }
$signatureState = if ($SelfSign) { 'AppxSignature.p7x present (signed - local test only)' } else { 'no AppxSignature.p7x (unsigned, Store-ready)' }
Write-Host "Read-back OK: Identity $wantName / $wantPublisher / $MsixVersion, PublisherDisplayName '$wantDisplayName', THIRD-PARTY-NOTICES.txt packed, $signatureState." -ForegroundColor Green

# --- 8. Release ledger (RELEASE-LEDGER 0.1, RELEASE_AND_DISTRIBUTION section 10) -------------
# The last step of a successful build records it in releases\builds.json through scripts\release-ledger.ps1:
# the Store package of release version $Version, flavor msix (the ZIP kept by build.ps1/release.ps1 is the
# default flavor). A -SelfSign/-TestIdentity sideload is a local variant of the same release and is recorded
# with a note, never left out. The ledger never fails a build: a non-zero exit is one yellow line, and the
# exit code this script ends with is left as it was (this is the last statement that touches it).
$savedExit = if (Test-Path variable:global:LASTEXITCODE) { $global:LASTEXITCODE } else { 0 }
try {
    $ledgerNote = if ($SelfSign) { 'self-signed local package, not for the Store' } else { 'unsigned, Store-ready' }
    # A -FromDisk package is a test build: the ledger's 'release' rows stay the published versions.
    $ledgerKind = if ($FromDisk) { 'test' } else { 'release' }
    if ($FromDisk) { $ledgerNote = "local build of the files on disk, $ledgerNote" }
    $ledgerOut = @(& pwsh -NoProfile -File (Join-Path $RepoRoot 'scripts\release-ledger.ps1') build -Package cyrflip -Kind $ledgerKind -Version $Version -Flavor msix -Artifact "publishing/msix/dist/$MsixName" -Note $ledgerNote 2>&1)
    if ($LASTEXITCODE -eq 0) { Write-Host "  release ledger: $ledgerKind build $Version (msix) recorded (releases\)" }
    else { Write-Host "  release ledger: not recorded (exit $LASTEXITCODE): $($ledgerOut | Select-Object -Last 1)" -ForegroundColor Yellow }
} catch {
    Write-Host "  release ledger: not recorded ($($_.Exception.Message))" -ForegroundColor Yellow
} finally {
    $global:LASTEXITCODE = $savedExit
}
