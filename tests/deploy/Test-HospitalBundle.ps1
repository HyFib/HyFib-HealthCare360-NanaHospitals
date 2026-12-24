<#
.SYNOPSIS
    Checks the hospital bundle (tools/release/New-HC360HospitalBundle.ps1), in the PowerShell that runs this script. CI runs
    it in Windows PowerShell 5.1 and in PowerShell 7.

.DESCRIPTION
    Takes the functions from the script itself (running it downloads installers) and checks:
    - the release it takes: whole (every file SHA256SUMS.txt lists is there and matches, one package of each kind, one
      version), and signed only when HC360 Desktop's signed manifest is among its files;
    - the bundle's name, which says when it is unsigned;
    - EnterpriseDB's newest PostgreSQL build, found from the addresses EnterpriseDB uses;
    - the installers it keeps: validly signed by their makers, and the full installers;
    - the bundle it makes: the release's files, prerequisites\ with its SHA256SUMS.txt, START-HERE.txt and bundle.json;
    - that the scripts installed from it find what they need in it, as they look for it: the guided installer its two
      SHA256SUMS.txt files and the PostgreSQL installer, Install-PostgreSQL.ps1 and the preflight the PostgreSQL
      installer, Install-HC360Server.ps1 HC360 Desktop's package, Install-HC360Desktop.ps1 the WebView2 installer;
    - START-HERE.txt's commands, which parse and use the guided installer's own parameters: the live server's for a
      signed release only;
    - that it empties no folder that holds anything but earlier bundles.
    Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Get-ScriptAst([string] $RelativePath) {
    $path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..\$RelativePath")).Path
    return [System.Management.Automation.Language.Parser]::ParseFile($path, [ref] $null, [ref] $null)
}

function Get-FunctionText([string] $RelativePath, [string] $Name) {
    $found = @((Get-ScriptAst $RelativePath).FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $false))
    if ($found.Count -ne 1) { throw "$RelativePath no longer defines $Name." }
    return $found[0].Extent.Text
}

$bundler = 'tools\release\New-HC360HospitalBundle.ps1'
# Its constants, as the script sets them.
foreach ($assignment in (Get-ScriptAst $bundler).EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and $_.Left.Extent.Text -in @('$PackagePattern', '$SetupPattern', '$PostgresPattern', '$WebView2Name', '$Utf8') }) {
    . ([scriptblock]::Create($assignment.Extent.Text))
}
foreach ($name in 'Test-SumsFile', 'Get-ReleaseFacts', 'Get-BundleName', 'Get-PostgresInstallerUrl', 'Find-NewestPostgresBuild', 'Get-PrerequisiteProblem',
    'Format-SumsLines', 'New-StartHereText', 'Assert-OutputFolder', 'New-HospitalBundle') {
    . ([scriptblock]::Create((Get-FunctionText $bundler $name)))
}
# The functions the scripts installed from the bundle look for its files with.
$guided = 'deploy\windows\Invoke-HC360Deployment.ps1'
foreach ($name in 'Find-ReleaseSums', 'Test-ReleaseChecksums', 'Get-ReleaseCheckProblems', 'Find-PrerequisiteSums', 'Get-PrerequisiteCheckProblems', 'Get-BundledPostgresInstaller') {
    . ([scriptblock]::Create((Get-FunctionText $guided $name)))
}
. ([scriptblock]::Create((Get-FunctionText 'deploy\windows\Install-PostgreSQL.ps1' 'Find-PostgresInstaller')))
. ([scriptblock]::Create((Get-FunctionText 'deploy\windows\Install-HC360Server.ps1' 'Find-DesktopPackage')))
. ([scriptblock]::Create((Get-FunctionText 'deploy\windows\Install-HC360Desktop.ps1' 'Find-WebView2Installer')))
. ([scriptblock]::Create((Get-FunctionText 'deploy\windows\Test-HC360ServerNode.ps1' 'Get-BundledPostgresInstallers')))

# A release folder as Publish-HC360.ps1 and the release workflow leave it: packages, HC360-Setup, an SBOM and SHA256SUMS.txt.
function New-FakeRelease([string] $Folder, [string] $Version, [switch] $Signed) {
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    $names = @("HC360-Server-$Version-win-x64.zip", "HC360-Desktop-$Version-win-x64.zip", "HC360-LabAgent-$Version-win-x64.zip", "HC360-Setup-$Version-win-x64.exe",
        "HC360-Server-$Version-win-x64.cdx.json")
    if ($Signed) { $names += @("HC360-Desktop-$Version-win-x64.manifest.json", "HC360-Desktop-$Version-win-x64.manifest.sig") }
    foreach ($name in $names) { Set-Content -LiteralPath (Join-Path $Folder $name) -Value "contents of $name" }
    $lines = @($names | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath (Join-Path $Folder $_) -Algorithm SHA256).Hash.ToLowerInvariant(), $_ })
    Set-Content -LiteralPath (Join-Path $Folder 'SHA256SUMS.txt') -Value $lines -Encoding ASCII
}

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-bundle-test-' + [guid]::NewGuid().ToString('N'))
try {
    Write-Host 'The release it takes'
    $artifacts = Join-Path $root 'artifacts'
    New-FakeRelease $artifacts '1.0.0'
    $rows = @(Test-SumsFile (Join-Path $artifacts 'SHA256SUMS.txt'))
    $release = Get-ReleaseFacts $rows
    Assert ($rows.Count -eq 5 -and @($rows | Where-Object { $_.Present -and $_.Matches }).Count -eq 5) 'every file SHA256SUMS.txt lists is read and matches'
    Assert ($release.Problems.Count -eq 0 -and $release.Version -eq '1.0.0' -and $release.Runtime -eq 'win-x64') "a whole release: HC360 1.0.0, win-x64 ($($release.Problems -join ' '))"
    Assert ($release.Setup -eq 'HC360-Setup-1.0.0-win-x64.exe') "with its HC360-Setup program (found: $($release.Setup))"
    Assert (-not $release.Signed) 'unsigned without HC360 Desktop''s signed manifest'
    $signedArtifacts = Join-Path $root 'signed'
    New-FakeRelease $signedArtifacts '1.0.0' -Signed
    Assert ((Get-ReleaseFacts @(Test-SumsFile (Join-Path $signedArtifacts 'SHA256SUMS.txt'))).Signed) 'signed with HC360 Desktop''s manifest and its signature'
    $candidate = Join-Path $root 'rc'
    New-FakeRelease $candidate '1.0.0-rc.1'
    $facts = Get-ReleaseFacts @(Test-SumsFile (Join-Path $candidate 'SHA256SUMS.txt'))
    Assert ($facts.Problems.Count -eq 0 -and $facts.Version -eq '1.0.0-rc.1') 'a release candidate''s version, with its label'

    $broken = Join-Path $root 'broken'
    New-FakeRelease $broken '1.0.0'
    Set-Content -LiteralPath (Join-Path $broken 'HC360-Desktop-1.0.0-win-x64.zip') -Value 'changed'
    Remove-Item -LiteralPath (Join-Path $broken 'HC360-Server-1.0.0-win-x64.cdx.json')
    $problems = @((Get-ReleaseFacts @(Test-SumsFile (Join-Path $broken 'SHA256SUMS.txt'))).Problems)
    Assert (@($problems | Where-Object { $_ -match 'HC360-Desktop-1\.0\.0-win-x64\.zip does not match' }).Count -eq 1) 'a changed file stops it'
    Assert (@($problems | Where-Object { $_ -match 'cdx\.json is listed in SHA256SUMS\.txt but is not' }).Count -eq 1) 'and a missing one'
    $mixed = Join-Path $root 'mixed'
    New-FakeRelease $mixed '1.0.0'
    Rename-Item -LiteralPath (Join-Path $mixed 'HC360-LabAgent-1.0.0-win-x64.zip') -NewName 'HC360-LabAgent-1.0.1-win-x64.zip'
    $lines = @(Get-ChildItem -LiteralPath $mixed -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name })
    Set-Content -LiteralPath (Join-Path $mixed 'SHA256SUMS.txt') -Value $lines -Encoding ASCII
    $problems = @((Get-ReleaseFacts @(Test-SumsFile (Join-Path $mixed 'SHA256SUMS.txt'))).Problems)
    Assert (@($problems | Where-Object { $_ -match 'different versions' }).Count -eq 1) "packages of two versions stop it (found: $($problems -join ' | '))"
    Set-Content -LiteralPath (Join-Path $mixed 'SHA256SUMS.txt') -Value @($lines | Where-Object { $_ -notmatch 'LabAgent' }) -Encoding ASCII
    $problems = @((Get-ReleaseFacts @(Test-SumsFile (Join-Path $mixed 'SHA256SUMS.txt'))).Problems)
    Assert (@($problems | Where-Object { $_ -match '0 HC360-LabAgent package' }).Count -eq 1) 'and a release without the lab agent'
    $noSetup = Join-Path $root 'no-setup'
    New-FakeRelease $noSetup '1.0.0'
    $sumsPath = Join-Path $noSetup 'SHA256SUMS.txt'
    Set-Content -LiteralPath $sumsPath -Value @(Get-Content -LiteralPath $sumsPath | Where-Object { $_ -notmatch 'HC360-Setup' }) -Encoding ASCII
    $problems = @((Get-ReleaseFacts @(Test-SumsFile $sumsPath)).Problems)
    Assert (@($problems | Where-Object { $_ -match 'lists 0 HC360-Setup program' }).Count -eq 1) "and one without HC360-Setup (found: $($problems -join ' | '))"
    Rename-Item -LiteralPath (Join-Path $noSetup 'HC360-Setup-1.0.0-win-x64.exe') -NewName 'HC360-Setup-0.9.0-win-x64.exe'
    $lines = @(Get-ChildItem -LiteralPath $noSetup -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name })
    Set-Content -LiteralPath $sumsPath -Value $lines -Encoding ASCII
    $problems = @((Get-ReleaseFacts @(Test-SumsFile $sumsPath)).Problems)
    Assert (@($problems | Where-Object { $_ -match 'HC360-Setup-0\.9\.0-win-x64\.exe is not of the packages'' version' }).Count -eq 1) 'or with HC360-Setup of another version'

    Write-Host 'The bundle''s name says when it is unsigned'
    Assert ((Get-BundleName '1.0.0' 'win-x64' $true '0ddad72e2a81aa99940fa606d09fedcf46aa0093') -eq 'HC360-Hospital-1.0.0-win-x64') 'a signed release: its version only'
    Assert ((Get-BundleName '1.0.0' 'win-x64' $false '0ddad72e2a81aa99940fa606d09fedcf46aa0093') -eq 'HC360-Hospital-1.0.0-win-x64-unsigned-0ddad72e2a') 'any other build: unsigned, and its commit'
    Assert ((Get-BundleName '1.0.0' 'win-x64' $false '') -eq 'HC360-Hospital-1.0.0-win-x64-unsigned-local') 'one without a commit'
    Assert ((Get-BundleName '1.0.0' 'win-x64' $false '0ddad72e2a81aa99940fa606d09fedcf46aa0093' 83) -eq 'HC360-Hospital-1.0.0-build83-win-x64-unsigned-0ddad72e2a') 'and the build''s number, when it has one'
    Assert ((Get-BundleName '1.0.0' 'win-x64' $true '0ddad72e2a81aa99940fa606d09fedcf46aa0093' 83) -eq 'HC360-Hospital-1.0.0-build83-win-x64') 'as a signed release''s does'

    Write-Host 'EnterpriseDB''s newest PostgreSQL build'
    Assert ((Get-PostgresInstallerUrl '17' 7 1) -eq 'https://get.enterprisedb.com/postgresql/postgresql-17.7-1-windows-x64.exe') 'at EnterpriseDB''s address for each version and build'
    $script:asked = 0
    $available = @('17.7-1', '17.8-1', '17.9-1', '17.9-2', '17.10-1')
    $exists = { param($url) $script:asked++; $null = $url -match 'postgresql-(\d+\.\d+-\d+)-windows'; $available -contains $Matches[1] }
    $newest = Find-NewestPostgresBuild '17' 7 $exists
    Assert ($null -ne $newest -and $newest.Version -eq '17.10' -and $newest.Build -eq 1 -and $newest.File -eq 'postgresql-17.10-1-windows-x64.exe') "the newest minor version, 17.10 after 17.9 (found: $(if ($newest) { $newest.File }))"
    Assert ($script:asked -le 40) "in a bounded number of requests ($($script:asked))"
    $available = @('17.7-1', '17.8-1', '17.8-2')
    $newest = Find-NewestPostgresBuild '17' 7 $exists
    Assert ($null -ne $newest -and $newest.File -eq 'postgresql-17.8-2-windows-x64.exe') "EnterpriseDB's later build of the newest version (found: $(if ($newest) { $newest.File }))"
    $available = @('17.7-1', '17.9-1')
    $newest = Find-NewestPostgresBuild '17' 7 $exists
    Assert ($null -ne $newest -and $newest.Version -eq '17.9') 'past a minor version EnterpriseDB has no build of'
    $available = @('17.12-1')
    $newest = Find-NewestPostgresBuild '17' 7 $exists
    Assert ($null -ne $newest -and $newest.Version -eq '17.12') 'from the floor up to the first one found'
    $available = @()
    $script:asked = 0
    Assert ($null -eq (Find-NewestPostgresBuild '17' 7 $exists)) 'none when EnterpriseDB has none'
    Assert ($script:asked -le 40) "and it stops looking ($($script:asked) requests)"

    Write-Host 'The installers it keeps'
    $edb = [pscustomobject]@{ Status = 'Valid'; Signer = 'CN=EnterpriseDB Corporation, O=EnterpriseDB Corporation, L=Bedford, S=Massachusetts, C=US' }
    $microsoft = [pscustomobject]@{ Status = 'Valid'; Signer = 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US' }
    Assert ($null -eq (Get-PrerequisiteProblem 'PostgreSQL' 'postgresql-17.7-1-windows-x64.exe' 350MB $edb)) 'EnterpriseDB''s installer, validly signed by EnterpriseDB'
    Assert ($null -ne (Get-PrerequisiteProblem 'PostgreSQL' 'postgresql-17.7-1-windows-x64.exe' 350MB $microsoft)) 'never a PostgreSQL installer signed by another'
    Assert ($null -ne (Get-PrerequisiteProblem 'PostgreSQL' 'postgresql-17.7-1-windows-x64.exe' 350MB ([pscustomobject]@{ Status = 'NotSigned'; Signer = '' }))) 'never an unsigned one'
    Assert ($null -ne (Get-PrerequisiteProblem 'PostgreSQL' 'postgresql-17.7-1-windows-x64.exe' 1MB $edb)) 'never a file too small to be the installer'
    Assert ($null -ne (Get-PrerequisiteProblem 'PostgreSQL' 'setup.exe' 350MB $edb)) 'never one not named as EnterpriseDB names them'
    Assert ($null -eq (Get-PrerequisiteProblem 'WebView2' $WebView2Name 180MB $microsoft)) 'Microsoft''s standalone WebView2 installer, validly signed by Microsoft'
    Assert ($null -ne (Get-PrerequisiteProblem 'WebView2' $WebView2Name 2MB $microsoft)) 'never the bootstrapper, which needs the internet'
    Assert ($null -ne (Get-PrerequisiteProblem 'WebView2' $WebView2Name 180MB ([pscustomobject]@{ Status = 'HashMismatch'; Signer = $microsoft.Signer }))) 'never one changed after it was signed'
    Assert ($null -ne (Get-PrerequisiteProblem 'WebView2' $WebView2Name 180MB $edb)) 'never one signed by another'

    Write-Host 'The bundle it makes'
    $staging = Join-Path $root 'staging'
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    $postgresFile = 'postgresql-17.10-1-windows-x64.exe'
    Set-Content -LiteralPath (Join-Path $staging $postgresFile) -Value 'postgresql installer'
    Set-Content -LiteralPath (Join-Path $staging $WebView2Name) -Value 'webview2 installer'
    $prerequisites = @(
        [pscustomobject]@{ File = $postgresFile; Path = (Join-Path $staging $postgresFile); Source = (Get-PostgresInstallerUrl '17' 10 1); Signer = $edb.Signer; Version = '17.10' },
        [pscustomobject]@{ File = $WebView2Name; Path = (Join-Path $staging $WebView2Name); Source = 'https://go.microsoft.com/fwlink/?linkid=2124701'; Signer = $microsoft.Signer; Version = '142.0.3595.80' })
    $output = Join-Path $root 'artifacts-bundle'
    $commit = '0ddad72e2a81aa99940fa606d09fedcf46aa0093'
    $made = New-HospitalBundle $artifacts $output $release $rows $prerequisites $commit '2026-11-24 10:00 UTC' 'https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/actions/runs/1'
    $bundle = Join-Path $output 'HC360-Hospital-1.0.0-win-x64-unsigned-0ddad72e2a'
    Assert ($made.Name -eq 'HC360-Hospital-1.0.0-win-x64-unsigned-0ddad72e2a' -and $made.Path -eq $bundle -and (Test-Path -LiteralPath $bundle -PathType Container)) "its folder, named as an unsigned build ($($made.Name))"
    $inBundle = @(Get-ChildItem -LiteralPath $bundle -File | ForEach-Object { $_.Name } | Sort-Object)
    $expectedFiles = @(@($rows | ForEach-Object { $_.File }) + 'SHA256SUMS.txt', 'START-HERE.txt', 'bundle.json' | Sort-Object)
    Assert (($inBundle -join ',') -eq ($expectedFiles -join ',')) "the release's files, SHA256SUMS.txt, START-HERE.txt and bundle.json (found: $($inBundle -join ', '))"
    Assert (@(Test-SumsFile (Join-Path $bundle 'SHA256SUMS.txt') | Where-Object { -not $_.Matches }).Count -eq 0) 'the release''s files still match SHA256SUMS.txt'
    $prerequisiteRows = @(Test-SumsFile (Join-Path $bundle 'prerequisites\SHA256SUMS.txt'))
    Assert ($prerequisiteRows.Count -eq 2 -and @($prerequisiteRows | Where-Object { $_.Present -and $_.Matches }).Count -eq 2) 'prerequisites\SHA256SUMS.txt lists both installers, which match'
    $manifest = Get-Content -LiteralPath (Join-Path $bundle 'bundle.json') -Raw | ConvertFrom-Json
    Assert ($manifest.Signed -eq $false -and $manifest.Commit -eq $commit -and $manifest.Version -eq '1.0.0' -and @($manifest.Files).Count -eq 7) 'bundle.json: unsigned, its commit and version, and seven files'
    $postgresEntry = @($manifest.Files | Where-Object { $_.File -eq "prerequisites/$postgresFile" })
    Assert ($postgresEntry.Count -eq 1 -and $postgresEntry[0].Source -like 'https://get.enterprisedb.com/*' -and $postgresEntry[0].Signer -eq $edb.Signer -and $postgresEntry[0].Version -eq '17.10') 'and where each installer came from, who signed it, and its version'

    Write-Host 'The scripts installed from it find what they need in it'
    # The server package extracted inside the bundle, as START-HERE.txt says, and HC360 Desktop's package on a workstation.
    $serverPackage = Join-Path $bundle 'HC360-Server-1.0.0-win-x64'
    $deploy = Join-Path $serverPackage 'deploy'
    New-Item -ItemType Directory -Force -Path $deploy, (Join-Path $serverPackage 'server') | Out-Null
    $sums = Find-ReleaseSums $deploy
    Assert ($sums -eq (Join-Path $bundle 'SHA256SUMS.txt')) 'the guided installer finds the release''s SHA256SUMS.txt'
    $releaseRows = @(Test-ReleaseChecksums $sums)
    Assert (@(Get-ReleaseCheckProblems $releaseRows -RequireDesktop).Count -eq 0) 'and nothing in it stops a live server''s release check (the server''s check of the signature apart)'
    $prerequisiteSums = Find-PrerequisiteSums $sums
    Assert ($prerequisiteSums -eq (Join-Path $bundle 'prerequisites\SHA256SUMS.txt')) 'it finds the bundle''s prerequisites\SHA256SUMS.txt'
    $guidedRows = @(Test-ReleaseChecksums $prerequisiteSums)
    Assert (@(Get-PrerequisiteCheckProblems $guidedRows).Count -eq 0) 'whose installers match, read as the guided installer reads them'
    $installer = Get-BundledPostgresInstaller $prerequisiteSums $guidedRows '17'
    Assert ($null -ne $installer -and $installer.Path -eq (Join-Path $bundle "prerequisites\$postgresFile") -and $installer.Sha256 -eq (Get-FileHash -LiteralPath (Join-Path $bundle "prerequisites\$postgresFile") -Algorithm SHA256).Hash) 'and it gives Install-PostgreSQL.ps1 the bundle''s installer with its SHA-256'
    Assert ((Find-PostgresInstaller $deploy '17') -eq (Join-Path $bundle "prerequisites\$postgresFile")) 'Install-PostgreSQL.ps1 finds the installer by itself too'
    Assert ((@(Get-BundledPostgresInstallers $deploy) -join ',') -eq $postgresFile) 'and the preflight sees it'
    Assert ((Find-DesktopPackage (Join-Path $serverPackage 'server')) -eq (Join-Path $bundle 'HC360-Desktop-1.0.0-win-x64.zip')) 'Install-HC360Server.ps1 finds HC360 Desktop''s package to offer the workstations'
    $desktop = Join-Path $bundle 'HC360-Desktop-1.0.0-win-x64'
    New-Item -ItemType Directory -Force -Path $desktop | Out-Null
    $webView2 = Find-WebView2Installer $desktop
    Assert ($null -ne $webView2 -and $webView2.FullName -eq (Join-Path $bundle "prerequisites\$WebView2Name")) 'Install-HC360Desktop.ps1 finds the WebView2 installer from HC360 Desktop''s package extracted in the bundle'

    Write-Host 'START-HERE.txt'
    $text = Get-Content -LiteralPath (Join-Path $bundle 'START-HERE.txt') -Raw
    Assert ($text -match 'THIS IS AN UNSIGNED BUILD, NOT A RELEASE' -and $text -match 'Never for:\s+the hospital''s live server') 'an unsigned build says so, and that it never installs the live server'
    Assert ($text -match [regex]::Escape("Get-FileHash .\$($made.Name).zip -Algorithm SHA256") -and $text -match 'another way') 'it has the zip checked against the SHA-256 HyFib sent another way first'
    # Review DK-1: what is extracted runs as Administrator, and every user may change a new folder in C:\. The bundle goes
    # into a new folder named after it and the time, in a C:\HC360-Release made with administrators' rights in one step, or
    # Administrators' already; nothing there before is taken over (a user could have made the bundle's folder first, with
    # a DLL in it that HC360-Setup.exe would load).
    $sddl = 'O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;BU)'
    $replace = $text.IndexOf("`$acl.SetSecurityDescriptorSddlForm('$sddl')")
    $createdAt = $text.IndexOf('[System.IO.Directory]::CreateDirectory($release, $acl)')
    $owned = $text.IndexOf("GetOwner([System.Security.Principal.SecurityIdentifier]).Value -ne 'S-1-5-32-544'")
    $fresh = $text.IndexOf("if (Test-Path -LiteralPath `$target) { throw")
    $extract = $text.IndexOf('Expand-Archive')
    Assert ($replace -ge 0 -and $createdAt -gt $replace -and $owned -gt $createdAt -and $fresh -gt $owned -and $extract -gt $fresh) 'it makes C:\HC360-Release with its rights in one step, refuses one that is not Administrators'' or a new folder that is there already, and only then extracts'
    Assert ($text -match [regex]::Escape("Join-Path `$release ('$($made.Name)-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))")) 'into a folder named after the bundle and the time'
    Assert ($text -match 'Expand-Archive \.\\\S+\.zip -DestinationPath \$target') 'and extracts there'
    Assert ($text -notmatch '/setowner' -and $text -notmatch '/reset' -and $text -notmatch '/inheritance:r') 'it takes nothing over, and relies on no icacls'
    Assert ($text -match 'Rename it aside, restart the computer or sign the other users out, then start step 1 again') 'and says what to do when it refuses'
    # Review: a C:\HC360-Release made by main's earlier START-HERE.txt inherits C:\'s Authenticated Users: Modify, and a
    # DELETE handle opened under it outlives any change of rights: such a folder is refused, not given new rights.
    Assert ($text -match '-not \$rights\.AreAccessRulesProtected' -and $text -match "-notin @\('S-1-5-32-544', 'S-1-5-18'\) -and \(\[int\] \`$_\.FileSystemRights -band 0x500D0156\)") 'it refuses a C:\HC360-Release that inherits rights, or lets anyone but administrators and SYSTEM change or delete it'
    Assert ($text -notmatch 'Set-Acl -LiteralPath \$release') 'and gives an existing one no new rights'
    $parsed = New-Object System.Security.AccessControl.DirectorySecurity
    $parsed.SetSecurityDescriptorSddlForm($sddl)
    Assert ($parsed.AreAccessRulesProtected -and $parsed.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'those rights: nothing inherited, owned by Administrators'
    Assert (@($parsed.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -notin @('S-1-5-32-544', 'S-1-5-18') -and ($_.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership') }).Count -eq 0) 'and only administrators and SYSTEM may change it'
    Assert ($text -match 'In Windows PowerShell as\s+Administrator, in the folder with the bundle''s zip') 'it has that done in Windows PowerShell as Administrator, whose .NET makes a folder with its rights in one step'
    Assert ($text -match [regex]::Escape("prerequisites\$postgresFile")) 'it names the PostgreSQL installer the guided installer uses'
    Assert ($text -match 'NANA-THENI-GO-LIVE-CHECKLIST\.md') 'it points to the go-live checklist in the package'
    $guidedParameters = @((Get-ScriptAst $guided).ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
    $desktopParameters = @((Get-ScriptAst 'deploy\windows\Install-HC360Desktop.ps1').ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
    function Get-Commands([string] $Text) { return @($Text -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^(Get-FileHash|Unblock-File|Expand-Archive|cd |Set-ExecutionPolicy|\.\\Invoke-HC360Deployment\.ps1|\.\\Install-HC360Desktop\.ps1|\.\\HC360-Setup-)' }) }
    # Each command parses, and gives the script it runs only parameters the script has.
    function Get-CommandProblems($Commands) {
        $problems = @()
        foreach ($command in $Commands) {
            $errors = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseInput($command, [ref] $null, [ref] $errors)
            if (@($errors).Count -gt 0) { $problems += "does not parse: $command"; continue }
            $call = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true))[0]
            $known = $null
            # HC360-Setup passes its arguments on to the guided installer.
            if ($call.GetCommandName() -like '*Invoke-HC360Deployment.ps1' -or $call.GetCommandName() -like '*HC360-Setup-*.exe') { $known = $guidedParameters }
            if ($call.GetCommandName() -like '*Install-HC360Desktop.ps1') { $known = $desktopParameters }
            if ($null -eq $known) { continue }
            $problems += @($call.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] -and $known -notcontains $_.ParameterName } | ForEach-Object { "-$($_.ParameterName) in: $command" })
        }
        return $problems
    }
    $commands = Get-Commands $text
    Assert ($commands.Count -eq 14) "its commands: check, unblock and extract the zip, HC360-Setup with settings, the server's five by hand, the guided installer's plan and run, and the trial workstation's three (found $($commands.Count))"
    Assert ($text -match 'double-click\s+HC360-Setup-1\.0\.0-win-x64\.exe' -and $text -match 'for a test server, which is all this build installs') 'it has HC360-Setup double-clicked first, for a test server from an unsigned build'
    Assert ($text -match 'Update HealthCare360' -and $text.IndexOf('HC360 runs on this computer already?') -lt $text.IndexOf('1. Check the bundle')) 'and says first how the bundle updates a server that runs HC360 already'
    $problems = @(Get-CommandProblems $commands)
    Assert ($problems.Count -eq 0) "each parses, and uses only the scripts' own parameters ($($problems -join ' | '))"
    Assert ($text -match [regex]::Escape(".\Install-HC360Desktop.ps1 -ServerUrl")) 'an unsigned build: a trial workstation installed by hand (the test server has no kit step)'
    Assert ($text -match '\.\\Invoke-HC360Deployment\.ps1 -Mode TestServer' -and $text -notmatch 'SecondaryBackupDir') 'an unsigned build: the test server''s command only'
    $signedRows = @(Test-SumsFile (Join-Path $signedArtifacts 'SHA256SUMS.txt'))
    $signedOutput = Join-Path $root 'signed-bundle'
    $signedMade = New-HospitalBundle $signedArtifacts $signedOutput (Get-ReleaseFacts $signedRows) $signedRows $prerequisites $commit '2026-11-24 10:00 UTC' 'tools/release/New-HC360HospitalBundle.ps1'
    $signedText = Get-Content -LiteralPath (Join-Path $signedMade.Path 'START-HERE.txt') -Raw
    Assert ($signedMade.Name -eq 'HC360-Hospital-1.0.0-win-x64' -and $signedText -notmatch 'UNSIGNED' -and $signedText -match '-SecondaryBackupDir' -and $signedText -notmatch '-Mode TestServer') 'a signed release: named by its version, and the live server''s command'
    Assert ($signedText -match [regex]::Escape("-SyncedBackupDir 'D:\OneDrive - Nana Hospitals\HC360-Backups'") -and $signedText -notmatch 'E:\\HC360-Backups') 'with the second copy of the backups in the hospital''s OneDrive folder, not a USB disk (its answer of 5 December 2026)'
    Assert ($signedText -match 'double-click\s+HC360-Setup-1\.0\.0-win-x64\.exe' -and $signedText -match 'for the hospital''s live server') 'and HC360-Setup double-clicked for the live server'
    $problems = @(Get-CommandProblems (Get-Commands $signedText))
    Assert ($problems.Count -eq 0 -and $signedText -match 'workstation-kit') "whose commands parse and use the scripts' own parameters, and the workstations from the kit ($($problems -join ' | '))"
    Assert ((Test-Path -LiteralPath (Join-Path $signedMade.Path 'HC360-Desktop-1.0.0-win-x64.manifest.sig')) -and (Get-Content -LiteralPath (Join-Path $signedMade.Path 'bundle.json') -Raw | ConvertFrom-Json).Signed) 'with HC360 Desktop''s signed manifest, and bundle.json says signed'

    Write-Host 'The build''s number, which HC360 shows staff'
    $numbered = New-HospitalBundle $artifacts (Join-Path $root 'numbered-bundle') $release $rows $prerequisites $commit '2026-12-24 10:00 UTC' 'x' 83
    $numberedManifest = Get-Content -LiteralPath (Join-Path $numbered.Path 'bundle.json') -Raw | ConvertFrom-Json
    Assert ($numbered.Name -eq 'HC360-Hospital-1.0.0-build83-win-x64-unsigned-0ddad72e2a' -and $numberedManifest.Build -eq 83) "is in the bundle's name and bundle.json ($($numbered.Name))"
    Assert ((Get-Content -LiteralPath (Join-Path $numbered.Path 'START-HERE.txt') -TotalCount 1) -like 'HyFib HealthCare360 1.0.0 (build 83), hospital bundle*') 'and in START-HERE.txt'
    Assert ($null -eq $manifest.Build) 'and bundle.json gives none for a build made without one'

    Write-Host 'It empties no folder that holds anything but earlier bundles'
    $again = New-HospitalBundle $artifacts $output $release $rows $prerequisites 'ffffffffff1234' '2026-11-24 11:00 UTC' 'x'
    Assert (@(Get-ChildItem -LiteralPath $output).Count -eq 1 -and $again.Name -like '*-unsigned-ffffffffff') 'a new bundle replaces an earlier one in its folder'
    $busy = Join-Path $root 'busy'
    New-Item -ItemType Directory -Force -Path $busy | Out-Null
    Set-Content -LiteralPath (Join-Path $busy 'important.txt') -Value 'keep me'
    $refused = $false
    try { New-HospitalBundle $artifacts $busy $release $rows $prerequisites $commit 'x' 'x' | Out-Null } catch { $refused = $_.Exception.Message -match 'holds files other than earlier bundles' }
    Assert ($refused -and (Test-Path -LiteralPath (Join-Path $busy 'important.txt'))) 'a folder with other files is refused, and left as it was'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
