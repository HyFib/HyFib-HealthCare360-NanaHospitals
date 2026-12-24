#Requires -Version 5.1
<#
.SYNOPSIS
    Makes the hospital bundle: one folder with everything the HC360 Server Node, its workstations and the lab PC are
    installed from, with no internet needed at the hospital.

.DESCRIPTION
    From a release's packages (the artifacts folder Publish-HC360.ps1 fills, after the release workflow has signed
    HC360 Desktop and added the SBOMs), it makes, in -OutputDir:

      HC360-Hospital-<version>-win-x64\                         a signed release
      HC360-Hospital-<version>-win-x64-unsigned-<commit>\       any other build: a test server, never the live one
                                                                (both with -build<number> after the version, given -BuildNumber)
        START-HERE.txt   what to check, what to extract where, what to run, and what this bundle may be used for
        HC360-Setup-<version>-win-x64.exe  double-clicked, starts the server's installation: the guided installer
        bundle.json      the version, the commit, signed or not, and each file's SHA-256 and where it came from
        SHA256SUMS.txt   with every file it lists: the server, HC360 Desktop (with its signed manifest, when it has one)
                         and lab agent packages and their SBOMs, exactly as the release has them
        prerequisites\
          postgresql-<version>-<build>-windows-x64.exe  EnterpriseDB's PostgreSQL installer (Install-PostgreSQL.ps1)
          MicrosoftEdgeWebView2RuntimeInstallerX64.exe   Microsoft's WebView2 Runtime installer (Install-HC360Desktop.ps1)
          SHA256SUMS.txt                                 their SHA-256, in the release's format

    The two installers are downloaded, or taken from -PostgresInstaller and -WebView2Installer, and kept only when Windows
    finds them validly signed by EnterpriseDB and by Microsoft. PostgreSQL is EnterpriseDB's newest build of
    -PostgresVersion, unless -PostgresInstaller gives one. At the hospital the guided installer (Invoke-HC360Deployment.ps1)
    checks both SHA256SUMS.txt files, has the operator compare their values with the ones HyFib sends another way, and
    installs PostgreSQL from the bundle.

    Whether the bundle is a signed release is HC360 Desktop's: signed when its manifest and the manifest's signature are
    among the release's files (tools/release/Sign-HC360Release.ps1). Until HyFib's release signing key exists, every
    bundle is unsigned, says so in its name and in START-HERE.txt, and the guided installer refuses to install a live
    server from it.

    In GitHub Actions it gives the steps after it name, path and signed, and writes the files' SHA-256 to the job
    summary, for HyFib to send to the hospital another way.

    Windows only (Get-AuthenticodeSignature), in Windows PowerShell 5.1 and PowerShell 7. Exit code 1 when it fails.

.EXAMPLE
    # After Publish-HC360.ps1, as the release workflow runs it
    .\tools\release\New-HC360HospitalBundle.ps1 -ArtifactsDir .\artifacts -OutputDir .\artifacts-bundle

.EXAMPLE
    # With installers downloaded beforehand, on a computer whose downloads go through a proxy
    .\tools\release\New-HC360HospitalBundle.ps1 -PostgresInstaller D:\postgresql-17.7-1-windows-x64.exe -WebView2Installer D:\MicrosoftEdgeWebView2RuntimeInstallerX64.exe
#>
[CmdletBinding()]
param(
    # The release's packages and SHA256SUMS.txt; by default the repository's artifacts folder.
    [string] $ArtifactsDir,
    # Where the bundle's folder is made; by default the repository's artifacts-bundle folder. Emptied first.
    [string] $OutputDir,
    [ValidateSet('16', '17', '18')] [string] $PostgresVersion = '17',
    # EnterpriseDB's installer, instead of downloading the newest build of -PostgresVersion.
    [string] $PostgresInstaller,
    # Microsoft's Evergreen Standalone Installer (x64), instead of downloading it.
    [string] $WebView2Installer,
    # The commit the packages were built from; by default the workflow's, else the repository's HEAD.
    [string] $Commit = $env:GITHUB_SHA,
    # The build's number, which the packages were built with (Directory.Build.props, HC360BuildNumber); 0 for none.
    [ValidateRange(0, [int]::MaxValue)] [int] $BuildNumber = $(if ($env:HC360BuildNumber) { [int] $env:HC360BuildNumber } else { 0 }),
    # Markdown for the job summary, and name=value outputs for the steps after (name, path, signed).
    [string] $SummaryPath = $env:GITHUB_STEP_SUMMARY,
    [string] $OutputPath = $env:GITHUB_OUTPUT
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$PackagePattern = '^HC360-(?<kind>Server|Desktop|LabAgent)-(?<version>\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)-(?<runtime>win-[a-z0-9]+)\.zip$'
$SetupPattern = '^HC360-Setup-(?<version>\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)-(?<runtime>win-[a-z0-9]+)\.exe$'
$PostgresPattern = '^postgresql-(?<major>\d+)\.(?<minor>\d+)-(?<build>\d+)-windows-x64\.exe$'
$WebView2Name = 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
# Microsoft's link to the Evergreen Standalone Installer for x64, as the WebView2 download page gives it.
$WebView2Url = 'https://go.microsoft.com/fwlink/?linkid=2124701'
# The oldest minor version of each major version the newest build is looked for from.
$PostgresFloor = @{ '16' = 11; '17' = 7; '18' = 1 }
$UserAgent = 'HyFib-HC360-bundle/1.0 (PowerShell)'
$Utf8 = New-Object System.Text.UTF8Encoding $false

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

# ---------------------------------------------------------------- what is decided (no side effects but reading files)

# Each file SHA256SUMS.txt lists, beside it: whether it is there, and whether it matches.
function Test-SumsFile([string] $SumsPath) {
    $folder = Split-Path -Parent $SumsPath
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($line in @(Get-Content -LiteralPath $SumsPath)) {
        $parts = @("$line".Trim() -split '\s+', 2)
        if ($parts.Count -lt 2 -or -not $parts[1]) { continue }
        $name = $parts[1].TrimStart('*')
        $path = Join-Path $folder $name
        $present = Test-Path -LiteralPath $path -PathType Leaf
        $actual = $null
        if ($present) { $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
        $rows.Add([pscustomobject]@{ File = $name; Present = $present; Matches = [bool] ($present -and $actual -eq $parts[0]); Sha256 = $parts[0].ToLowerInvariant() })
    }
    return $rows.ToArray()
}

# The release's packages among its files: the version and runtime their names share, and whether HC360 Desktop's package
# is signed (its manifest and signature are release files), and HC360-Setup.exe. Problems when the release is not whole: a
# file SHA256SUMS.txt lists that is missing or does not match, a package or HC360-Setup.exe missing, or of different
# versions.
function Get-ReleaseFacts($Rows) {
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($row in @($Rows)) {
        if (-not $row.Present) { $problems.Add("$($row.File) is listed in SHA256SUMS.txt but is not in the release folder.") }
        elseif (-not $row.Matches) { $problems.Add("$($row.File) does not match its line in SHA256SUMS.txt.") }
    }
    $packages = @(@($Rows) | Where-Object { $_.File -match $PackagePattern } | ForEach-Object {
            $null = $_.File -match $PackagePattern
            [pscustomobject]@{ Kind = $Matches['kind']; Version = $Matches['version']; Runtime = $Matches['runtime']; File = $_.File }
        })
    foreach ($kind in 'Server', 'Desktop', 'LabAgent') {
        $count = @($packages | Where-Object { $_.Kind -eq $kind }).Count
        if ($count -ne 1) { $problems.Add("SHA256SUMS.txt lists $count HC360-$kind package(s), not one.") }
    }
    $versions = @($packages | ForEach-Object { "$($_.Version)-$($_.Runtime)" } | Select-Object -Unique)
    if ($versions.Count -gt 1) { $problems.Add("The packages are of different versions: $($versions -join ', ').") }
    $version = $null
    $runtime = $null
    $signed = $false
    if ($packages.Count -gt 0) {
        $version = $packages[0].Version
        $runtime = $packages[0].Runtime
        $desktop = "HC360-Desktop-$version-$runtime"
        $names = @(@($Rows) | ForEach-Object { $_.File })
        $signed = ($names -contains "$desktop.manifest.json") -and ($names -contains "$desktop.manifest.sig")
    }
    $setups = @(@($Rows) | Where-Object { $_.File -match $SetupPattern } | ForEach-Object { $_.File })
    $setup = $null
    if ($setups.Count -ne 1) { $problems.Add("SHA256SUMS.txt lists $($setups.Count) HC360-Setup program(s), not one.") }
    elseif ($version -and $setups[0] -ne "HC360-Setup-$version-$runtime.exe") { $problems.Add("$($setups[0]) is not of the packages' version, $version-$runtime.") }
    else { $setup = $setups[0] }
    return [pscustomobject]@{ Version = $version; Runtime = $runtime; Signed = $signed; Setup = $setup; Problems = $problems.ToArray() }
}

# The bundle's name: a signed release's says only its version, and its build's number when it has one; any other build
# says it is unsigned too, and its commit.
function Get-BundleName([string] $Version, [string] $Runtime, [bool] $Signed, [string] $Commit, [int] $BuildNumber = 0) {
    $name = "HC360-Hospital-$Version-$Runtime"
    if ($BuildNumber -gt 0) { $name = "HC360-Hospital-$Version-build$BuildNumber-$Runtime" }
    if ($Signed) { return $name }
    $short = 'local'
    if ($Commit) { $short = $Commit.Substring(0, [math]::Min(10, $Commit.Length)) }
    return "$name-unsigned-$short"
}

# EnterpriseDB's download address for PostgreSQL <major>.<minor>, build <build>.
function Get-PostgresInstallerUrl([string] $Major, [int] $Minor, [int] $Build) {
    return "https://get.enterprisedb.com/postgresql/postgresql-$Major.$Minor-$Build-windows-x64.exe"
}

# EnterpriseDB's newest build of PostgreSQL $Major: from minor version $FromMinor up, the highest build (1 to 4) of each
# minor version $Exists finds, until three minor versions in a row have none (ten before the first is found). $null when
# none is found. $Exists is given an address and says whether EnterpriseDB has a file there.
function Find-NewestPostgresBuild([string] $Major, [int] $FromMinor, [scriptblock] $Exists) {
    $best = $null
    $misses = 0
    for ($minor = $FromMinor; $minor -lt $FromMinor + 60; $minor++) {
        $found = $null
        foreach ($build in 1..4) {
            $url = Get-PostgresInstallerUrl $Major $minor $build
            if (& $Exists $url) { $found = [pscustomobject]@{ Version = "$Major.$minor"; Build = $build; Url = $url; File = "postgresql-$Major.$minor-$build-windows-x64.exe" } }
        }
        if ($found) { $best = $found; $misses = 0; continue }
        $misses++
        if (($best -and $misses -ge 3) -or (-not $best -and $misses -ge 10)) { break }
    }
    return $best
}

# Why a downloaded or given installer must not go into the bundle, or $null: Windows must find it validly signed by its
# maker, and it must be the full installer (the WebView2 bootstrapper, about 2 MB, needs the internet). $Signature has
# Get-AuthenticodeSignature's Status and the signing certificate's subject (Signer).
function Get-PrerequisiteProblem([string] $Kind, [string] $Name, [long] $Length, $Signature) {
    if ($Kind -eq 'PostgreSQL') {
        if ($Name -notmatch $PostgresPattern) { return "$Name is not named as EnterpriseDB names its PostgreSQL installers (postgresql-<major>.<minor>-<build>-windows-x64.exe)." }
        $maker = '\bEnterpriseDB\b'
        $makerName = 'EnterpriseDB'
        $smallest = 100MB
    }
    else {
        $maker = '(^|,\s*)O=Microsoft Corporation(,|$)'
        $makerName = 'Microsoft'
        $smallest = 50MB
    }
    if ("$($Signature.Status)" -ne 'Valid') { return "Windows does not find $Name validly signed (signature status: $($Signature.Status))." }
    if ("$($Signature.Signer)" -notmatch $maker) { return "$Name is signed by '$($Signature.Signer)', not by $makerName." }
    if ($Length -lt $smallest) { return "$Name is $([math]::Round($Length / 1MB, 1)) MB: not the full installer, which is over $($smallest / 1MB) MB." }
    return $null
}

# A checksum file's lines, as the release writes SHA256SUMS.txt: the lower-case SHA-256, two spaces and the name.
function Format-SumsLines($Files) {
    return @(@($Files) | ForEach-Object { '{0}  {1}' -f $_.Sha256.ToLowerInvariant(), $_.File })
}

# START-HERE.txt: what to check, what to extract where, and what to run, for a signed release or an unsigned build.
function New-StartHereText([string] $BundleName, [string] $Version, [string] $Runtime, [bool] $Signed, [string] $Commit, [string] $MadeAt, [string] $MadeBy, [string] $PostgresFile, [string] $SetupFile, [int] $BuildNumber = 0) {
    $server = "HC360-Server-$Version-$Runtime"
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("HyFib HealthCare360 $Version$(if ($BuildNumber -gt 0) { " (build $BuildNumber)" }), hospital bundle $BundleName")
    $lines.Add("Made $MadeAt from commit $Commit, by $MadeBy.")
    $lines.Add('')
    if ($Signed) {
        foreach ($line in @(
                'This is HyFib''s signed release. It installs the hospital''s live server (go-live checklist phase F), the',
                'workstations and the lab PC, and the test server before them (phase E).')) { $lines.Add($line) }
    }
    else {
        foreach ($line in @(
                'THIS IS AN UNSIGNED BUILD, NOT A RELEASE.',
                '  Use it for:  the test server and its load test (go-live checklist phase E), training, and trying',
                '               HC360 Desktop on a test PC.',
                '  Never for:   the hospital''s live server (phase F): the guided installer refuses it. Nor for',
                '               workstations that stay: HC360 Desktop installed from it can never update itself, and must',
                '               be installed again by hand from the signed release.',
                '  The signed release comes from HyFib''s release workflow once its release signing key is set up (A1).')) { $lines.Add($line) }
    }
    foreach ($line in @(
            '',
            'HC360 runs on this computer already? Then this bundle updates it, and steps 1 and 2 are done for you: leave the',
            "bundle's zip in Downloads, start 'Update HealthCare360' from the Start menu, or, when it is not there yet,",
            "$SetupFile from Downloads too, and paste the SHA-256 HyFib sent you. HC360 stops for everyone for",
            'a few minutes. It updates HC360 and HC360 Desktop on this computer, keeps the settings and the data, and puts the',
            'build before back when the new one does not run.',
            '',
            '1. Check the bundle before anything else, on the computer it was copied to. In Windows PowerShell as',
            '   Administrator, in the folder with the bundle''s zip:',
            "     Get-FileHash .\$BundleName.zip -Algorithm SHA256",
            '   The SHA-256 must be the one HyFib sent you another way: an e-mail from a known HyFib address, or read out',
            '   by phone. Then extract it, in the same window, into a new folder of its own in C:\HC360-Release, a folder',
            '   only administrators may change: every user may change a new folder in C:\, and what is in this one runs as',
            '   Administrator. C:\HC360-Release is made with those rights, or, there already, must belong to Administrators;',
            '   the new folder is named after the bundle and the time, so nobody can have made it first:',
            '     $release = ''C:\HC360-Release''',
            '     $acl = New-Object System.Security.AccessControl.DirectorySecurity',
            '     $acl.SetSecurityDescriptorSddlForm(''O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;BU)'')',
            '     if (-not (Test-Path -LiteralPath $release)) { $null = [System.IO.Directory]::CreateDirectory($release, $acl) }',
            '     $rights = Get-Acl -LiteralPath $release',
            '     if (((Get-Item -LiteralPath $release -Force).Attributes -band ''ReparsePoint'') -or $rights.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -ne ''S-1-5-32-544'' -or -not $rights.AreAccessRulesProtected -or @($rights.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object { "$($_.AccessControlType)" -eq ''Allow'' -and $_.IdentityReference.Value -notin @(''S-1-5-32-544'', ''S-1-5-18'') -and ([int] $_.FileSystemRights -band 0x500D0156) }).Count -gt 0) { throw ''C:\HC360-Release is not a folder of the Administrators'''' own, which only administrators may change. Rename it aside, restart the computer or sign the other users out, then start step 1 again.'' }',
            "     `$target = Join-Path `$release ('$BundleName-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))",
            '     if (Test-Path -LiteralPath $target) { throw "$target is there already. Rename it aside, restart the computer or sign the other users out, then start step 1 again." }',
            "     Unblock-File .\$BundleName.zip",
            "     Expand-Archive .\$BundleName.zip -DestinationPath `$target",
            "     `$bundle = Join-Path `$target '$BundleName'",
            '     $bundle',
            '   The last line shows the bundle''s folder. Unblock-File tells Windows the zip is checked, so that it does not',
            '   block the scripts in it. HC360-Setup.exe and the guided installer install nothing from a folder anyone but',
            '   administrators owns or may change, from one inside such a folder, or with files in it the bundle does not list.',
            '',
            "2. The server. In File Explorer, open the bundle's folder that step 1 showed and double-click",
            "   $SetupFile, and let it make changes to this computer. It checks the server package against",
            '   SHA256SUMS.txt, extracts it beside itself, and starts the guided installer, which asks before each step, or,',
            '   where HC360 runs already, once before it updates it:')) { $lines.Add($line) }
    if ($Signed) {
        foreach ($line in @(
                '   for the hospital''s live server, with its settings for 40 staff at once and the second copy of the backups',
                '   in the folder OneDrive syncs, D:\OneDrive - Nana Hospitals\HC360-Backups: set up OneDrive first, as the',
                '   go-live checklist''s step C4 says.')) { $lines.Add($line) }
    }
    else { $lines.Add('   for a test server, which is all this build installs.') }
    foreach ($line in @(
            '   If Windows says it protected your PC, the zip was not unblocked in step 1: choose More info, then Run anyway.',
            '   For other settings, run it in PowerShell as Administrator, with them:',
            '     cd $bundle')) { $lines.Add($line) }
    if ($Signed) { $lines.Add("     .\$SetupFile -ConcurrentUsers 60 -SecondaryBackupDir 'F:\HC360-Backups'") }
    else { $lines.Add("     .\$SetupFile -ConcurrentUsers 60") }
    foreach ($line in @(
            '   Or the same by hand, in PowerShell as Administrator:',
            '     cd $bundle',
            "     Expand-Archive .\$server.zip -DestinationPath .\$server",
            "     cd .\$server\deploy",
            '     Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned',
            '     .\Invoke-HC360Deployment.ps1 -Plan')) { $lines.Add($line) }
    if ($Signed) { $lines.Add("     .\Invoke-HC360Deployment.ps1 -ConcurrentUsers 40 -SyncedBackupDir 'D:\OneDrive - Nana Hospitals\HC360-Backups'") }
    else { $lines.Add('     .\Invoke-HC360Deployment.ps1 -Mode TestServer') }
    foreach ($line in @(
            '   The guided installer checks SHA256SUMS.txt and prerequisites\SHA256SUMS.txt (compare their values with the',
            "   ones HyFib sent), installs PostgreSQL from prerequisites\$PostgresFile without the",
            "   internet, installs HC360, and keeps its record in $server\deployment-record.",
            '   The steps around it, done by hand, are in',
            "   $server\docs\deployment\NANA-THENI-GO-LIVE-CHECKLIST.md.",
            '')) { $lines.Add($line) }
    $desktop = "HC360-Desktop-$Version-$Runtime"
    if ($Signed) {
        foreach ($line in @(
                '3. Workstations and the lab PC. The guided installer''s kit step makes the workstation kit,',
                "   $server\workstation-kit: HC360 Desktop, the lab agent, the WebView2 installer, and the",
                '   command for each kind of workstation with the server''s address and its CA fingerprint filled in.')) { $lines.Add($line) }
    }
    else {
        foreach ($line in @(
                '3. A trial workstation: a test PC, not one that stays. In PowerShell as Administrator, in the bundle''s',
                '   folder, with the address of the test server and the CA fingerprint the guided installer printed:',
                "     Expand-Archive .\$desktop.zip -DestinationPath .\$desktop",
                "     cd .\$desktop",
                "     .\Install-HC360Desktop.ps1 -ServerUrl 'https://<test server>:7360/' -CaFingerprint '<CA fingerprint>'",
                '   It installs the WebView2 Runtime from prerequisites\ when the PC does not have it.')) { $lines.Add($line) }
    }
    foreach ($line in @(
            '',
            'In this bundle:',
            ('  {0,-30}{1}' -f $SetupFile, 'starts the server''s installation (step 2)'),
            '  SHA256SUMS.txt                HyFib''s packages, HC360-Setup and their SBOMs, as the release has them',
            '  prerequisites\                EnterpriseDB''s PostgreSQL installer, and Microsoft''s WebView2 Runtime installer',
            '                                for workstations without it, both checked as signed by their makers',
            '  prerequisites\SHA256SUMS.txt  their checksums',
            '  bundle.json                   each file''s SHA-256, and where it came from')) { $lines.Add($line) }
    return ($lines.ToArray() -join "`r`n") + "`r`n"
}

# The output folder is emptied before the bundle is made, but only when it holds nothing but earlier bundles.
function Assert-OutputFolder([string] $OutputDir) {
    if (-not (Test-Path -LiteralPath $OutputDir)) { return }
    $other = @(Get-ChildItem -LiteralPath $OutputDir -Force | Where-Object { -not ($_.PSIsContainer -and $_.Name -like 'HC360-Hospital-*') })
    if ($other.Count -gt 0) {
        throw "$OutputDir holds files other than earlier bundles ($(@($other | Select-Object -First 3 | ForEach-Object { $_.Name }) -join ', ')): give an empty or a new folder."
    }
}

# Makes the bundle's folder in $OutputDir from the release's files and the checked installers ($Prerequisites: File, Path,
# Source, Signer, Version), and returns its name, folder and files.
function New-HospitalBundle([string] $ArtifactsDir, [string] $OutputDir, $Release, $Rows, $Prerequisites, [string] $Commit, [string] $MadeAt, [string] $MadeBy, [int] $BuildNumber = 0) {
    $name = Get-BundleName $Release.Version $Release.Runtime $Release.Signed $Commit $BuildNumber
    $bundle = Join-Path $OutputDir $name
    $prerequisiteDir = Join-Path $bundle 'prerequisites'
    Assert-OutputFolder $OutputDir
    if (Test-Path -LiteralPath $OutputDir) { Remove-Item -LiteralPath $OutputDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $prerequisiteDir | Out-Null

    $files = New-Object System.Collections.Generic.List[object]
    foreach ($row in @($Rows)) {
        Copy-Item -LiteralPath (Join-Path $ArtifactsDir $row.File) -Destination $bundle
        $files.Add([ordered]@{ File = $row.File; Sha256 = $row.Sha256; Source = 'release' })
    }
    Copy-Item -LiteralPath (Join-Path $ArtifactsDir 'SHA256SUMS.txt') -Destination $bundle

    $installers = New-Object System.Collections.Generic.List[object]
    foreach ($prerequisite in @($Prerequisites)) {
        $target = Join-Path $prerequisiteDir $prerequisite.File
        if ([System.IO.Path]::GetFullPath($prerequisite.Path) -ne [System.IO.Path]::GetFullPath($target)) { Copy-Item -LiteralPath $prerequisite.Path -Destination $target }
        $sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()
        $installers.Add([pscustomobject]@{ File = $prerequisite.File; Sha256 = $sha256 })
        $files.Add([ordered]@{ File = "prerequisites/$($prerequisite.File)"; Sha256 = $sha256; Source = $prerequisite.Source; Signer = $prerequisite.Signer; Version = $prerequisite.Version })
    }
    [System.IO.File]::WriteAllText((Join-Path $prerequisiteDir 'SHA256SUMS.txt'), ((Format-SumsLines $installers.ToArray()) -join "`r`n") + "`r`n", $Utf8)

    $postgres = @($Prerequisites | Where-Object { $_.File -match $PostgresPattern } | ForEach-Object { $_.File })
    $postgresFile = 'postgresql-<version>-windows-x64.exe'
    if ($postgres.Count -gt 0) { $postgresFile = $postgres[0] }
    [System.IO.File]::WriteAllText((Join-Path $bundle 'START-HERE.txt'), (New-StartHereText $name $Release.Version $Release.Runtime $Release.Signed $Commit $MadeAt $MadeBy $postgresFile $Release.Setup $BuildNumber), $Utf8)

    $manifest = [ordered]@{
        Product = 'HyFib HealthCare360'; Bundle = $name; Version = $Release.Version; Runtime = $Release.Runtime
        Build = $(if ($BuildNumber -gt 0) { $BuildNumber } else { $null })
        Signed = $Release.Signed; Commit = $Commit; MadeAt = $MadeAt; MadeBy = $MadeBy; Files = $files.ToArray()
    }
    [System.IO.File]::WriteAllText((Join-Path $bundle 'bundle.json'), ((ConvertTo-Json -InputObject $manifest -Depth 6) + "`n"), $Utf8)
    return [pscustomobject]@{ Name = $name; Path = $bundle; Files = $files.ToArray() }
}

# ---------------------------------------------------------------- downloads and signatures (Windows, the network)

# Whether a file is at $Url: a successful answer that is not a web page, and not a small one. Only the headers are read.
# A failed connection is tried twice more; an answer, whatever it says, is not.
function Test-DownloadExists([string] $Url) {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $client = New-Object System.Net.Http.HttpClient
        $client.Timeout = [TimeSpan]::FromSeconds(60)
        $client.DefaultRequestHeaders.UserAgent.ParseAdd($UserAgent)
        try {
            $response = $client.GetAsync($Url, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            try {
                if (-not $response.IsSuccessStatusCode) { return $false }
                $type = $response.Content.Headers.ContentType
                if ($type -and $type.MediaType -like 'text/*') { return $false }
                $length = $response.Content.Headers.ContentLength
                return ($null -eq $length -or $length -gt 50MB)
            }
            finally { $response.Dispose() }
        }
        catch {
            if ($attempt -eq 3) { throw "$Url could not be reached: $($_.Exception.Message)" }
            Start-Sleep -Seconds (5 * $attempt)
        }
        finally { $client.Dispose() }
    }
}

# Downloads $Url to $Path, trying twice more when the download fails.
function Save-Download([string] $Url, [string] $Path) {
    $previous = $ProgressPreference
    $ProgressPreference = 'SilentlyContinue'
    try {
        for ($attempt = 1; $attempt -le 3; $attempt++) {
            try {
                Invoke-WebRequest -Uri $Url -OutFile $Path -UseBasicParsing -UserAgent $UserAgent
                return
            }
            catch {
                Remove-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
                if ($attempt -eq 3) { throw "$Url could not be downloaded: $($_.Exception.Message)" }
                Start-Sleep -Seconds (10 * $attempt)
            }
        }
    }
    finally { $ProgressPreference = $previous }
}

# What Windows says of a file's Authenticode signature: its status, and who signed it.
function Get-FileSignature([string] $Path) {
    $signature = Get-AuthenticodeSignature -FilePath $Path
    $signer = ''
    if ($signature.SignerCertificate) { $signer = $signature.SignerCertificate.Subject }
    return [pscustomobject]@{ Status = "$($signature.Status)"; Signer = $signer }
}

# Downloads an installer into $Folder (or copies the one given), and keeps it only when Get-PrerequisiteProblem finds
# nothing wrong with it.
function Get-Prerequisite([string] $Kind, [string] $Given, [string] $Url, [string] $Name, [string] $Folder, [string] $Version) {
    $path = Join-Path $Folder $Name
    if ($Given) {
        Write-Step "$Kind installer: $Given"
        Copy-Item -LiteralPath $Given -Destination $path -Force
        $source = 'given: ' + (Split-Path -Leaf $Given)
    }
    else {
        Write-Step "Downloading the $Kind installer: $Url"
        Save-Download $Url $path
        $source = $Url
    }
    $signature = Get-FileSignature $path
    $length = (Get-Item -LiteralPath $path).Length
    $problem = Get-PrerequisiteProblem $Kind $Name $length $signature
    if ($problem) {
        Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        throw "The $Kind installer was not put in the bundle: $problem"
    }
    if (-not $Version) { $Version = "$((Get-Item -LiteralPath $path).VersionInfo.ProductVersion)".Trim() }
    Write-Host "    $Name, $([math]::Round($length / 1MB)) MB, version $Version, signed by $($signature.Signer)"
    return [pscustomobject]@{ File = $Name; Path = $path; Source = $source; Signer = $signature.Signer; Version = "$Version" }
}

# ---------------------------------------------------------------- the run

$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if (-not $ArtifactsDir) { $ArtifactsDir = Join-Path $repo 'artifacts' }
if (-not $OutputDir) { $OutputDir = Join-Path $repo 'artifacts-bundle' }
$ArtifactsDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsDir)
$OutputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
foreach ($given in @($PostgresInstaller, $WebView2Installer) | Where-Object { $_ }) {
    if (-not (Test-Path -LiteralPath $given -PathType Leaf)) { throw "There is no installer at $given." }
}
if ($PostgresInstaller) { $PostgresInstaller = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PostgresInstaller) }
if ($WebView2Installer) { $WebView2Installer = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WebView2Installer) }
if (-not $Commit) {
    $Commit = "$(& git -C $repo rev-parse HEAD 2>$null)".Trim()
    if (-not $Commit) { $Commit = 'unknown' }
}
$madeBy = 'tools/release/New-HC360HospitalBundle.ps1'
if ($env:GITHUB_ACTIONS -eq 'true') { $madeBy = "$($env:GITHUB_SERVER_URL)/$($env:GITHUB_REPOSITORY)/actions/runs/$($env:GITHUB_RUN_ID)" }
$madeAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-dd HH:mm') + ' UTC'

Assert-OutputFolder $OutputDir
Write-Step "The release's files in $ArtifactsDir"
$sumsPath = Join-Path $ArtifactsDir 'SHA256SUMS.txt'
if (-not (Test-Path -LiteralPath $sumsPath -PathType Leaf)) { throw "There is no SHA256SUMS.txt in $($ArtifactsDir): run Publish-HC360.ps1 first." }
$rows = @(Test-SumsFile $sumsPath)
$release = Get-ReleaseFacts $rows
if ($release.Problems.Count -gt 0) { throw ("The release in $ArtifactsDir is not whole: " + ($release.Problems -join ' ')) }
Write-Host "    HC360 $($release.Version) ($($release.Runtime)), $($rows.Count) files, $(if ($release.Signed) { 'HC360 Desktop signed' } else { 'NOT signed' })"

# The installers are fetched into a folder of their own, then copied into the bundle, which is made last.
$staging = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-bundle-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $staging | Out-Null
try {
    if ($PSVersionTable.PSVersion.Major -lt 6) {
        Add-Type -AssemblyName System.Net.Http
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12
    }
    $prerequisites = New-Object System.Collections.Generic.List[object]
    if ($PostgresInstaller) {
        $name = Split-Path -Leaf $PostgresInstaller
        if ($name -notmatch $PostgresPattern -or $Matches['major'] -ne $PostgresVersion) { throw "$name is not EnterpriseDB's installer for PostgreSQL $PostgresVersion." }
        $prerequisites.Add((Get-Prerequisite 'PostgreSQL' $PostgresInstaller $null $name $staging "$($Matches['major']).$($Matches['minor'])"))
    }
    else {
        Write-Step "Finding EnterpriseDB's newest build of PostgreSQL $PostgresVersion"
        $newest = Find-NewestPostgresBuild $PostgresVersion $PostgresFloor[$PostgresVersion] { param($url) Test-DownloadExists $url }
        if (-not $newest) { throw "EnterpriseDB has no PostgreSQL $PostgresVersion installer at $(Get-PostgresInstallerUrl $PostgresVersion $PostgresFloor[$PostgresVersion] 1) or after it. Download one by hand and give it with -PostgresInstaller." }
        $prerequisites.Add((Get-Prerequisite 'PostgreSQL' $null $newest.Url $newest.File $staging $newest.Version))
    }
    $prerequisites.Add((Get-Prerequisite 'WebView2' $WebView2Installer $WebView2Url $WebView2Name $staging $null))

    Write-Step "Making the bundle in $OutputDir"
    $bundle = New-HospitalBundle $ArtifactsDir $OutputDir $release $rows $prerequisites.ToArray() $Commit $madeAt $madeBy $BuildNumber
}
finally {
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
}

$kind = 'SIGNED RELEASE'
if (-not $release.Signed) { $kind = 'UNSIGNED BUILD: a test server, never the live one' }
Write-Host ''
Write-Host "The hospital bundle $($bundle.Name) ($kind) is in $($bundle.Path)" -ForegroundColor Green

if ($OutputPath) {
    Add-Content -LiteralPath $OutputPath -Encoding ascii -Value @("name=$($bundle.Name)", "path=$($bundle.Path)", "signed=$(([string] $release.Signed).ToLowerInvariant())")
}
if ($SummaryPath) {
    $summary = New-Object System.Collections.Generic.List[string]
    $summary.Add("### Hospital bundle $($bundle.Name)")
    $summary.Add('')
    if ($release.Signed) { $summary.Add("HC360 $($release.Version), HyFib's **signed release**: the live server, its workstations and the test server.") }
    else { $summary.Add("HC360 $($release.Version) from ``$Commit``, an **unsigned build**: for a test server, training and a trial workstation, **never the live server** (the guided installer refuses it).") }
    $summary.Add('')
    $summary.Add('Send the hospital these SHA-256 values another way (an e-mail from a known HyFib address, or by phone), with the zip''s, below; the guided installer has the operator compare them.')
    $summary.Add('')
    $summary.Add('| File | SHA-256 |')
    $summary.Add('| --- | --- |')
    foreach ($file in $bundle.Files) { $summary.Add("| ``$($file.File)`` | ``$($file.Sha256)`` |") }
    $summary.Add('')
    Add-Content -LiteralPath $SummaryPath -Encoding utf8 -Value $summary.ToArray()
}
