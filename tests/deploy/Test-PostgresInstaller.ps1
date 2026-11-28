<#
.SYNOPSIS
    Checks how Install-PostgreSQL.ps1 chooses and checks EnterpriseDB's installer, in the PowerShell that runs this script.
    CI runs it in Windows PowerShell 5.1 and in PowerShell 7, the two the installers run in.

.DESCRIPTION
    Takes the functions from the script itself (running it would install PostgreSQL) and checks:
    - the installer it finds in the hospital bundle: in prerequisites\ beside the extracted package, the newest of the
      major version asked for, none from another major version;
    - when it runs an installer: the one HyFib sent the SHA-256 of, or one Windows finds validly signed by EnterpriseDB,
      and never another;
    - that the installer gets the password only through the option file, as winget does, never on its command line.
    Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

$scriptPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-PostgreSQL.ps1')).Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($scriptPath, [ref] $null, [ref] $null)
function Get-FunctionText([string] $Name) {
    $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $false))
    if ($found.Count -ne 1) { throw "Install-PostgreSQL.ps1 no longer defines $Name." }
    return $found[0].Extent.Text
}
foreach ($name in 'Find-PostgresInstaller', 'Get-InstallerMajorVersion', 'Get-InstallerProblem', 'Get-ChecksumStep') {
    . ([scriptblock]::Create((Get-FunctionText $name)))
}

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-pg-installer-' + [guid]::NewGuid().ToString('N'))
try {
    Write-Host 'The installer it finds in the hospital bundle'
    # The bundle as New-HC360HospitalBundle.ps1 makes it, with the server package extracted inside it.
    $bundle = Join-Path $root 'HC360-Hospital-1.0.0-win-x64'
    $deploy = Join-Path $bundle 'HC360-Server-1.0.0-win-x64\deploy'
    $prerequisites = Join-Path $bundle 'prerequisites'
    New-Item -ItemType Directory -Force -Path $deploy, $prerequisites | Out-Null
    Assert ($null -eq (Find-PostgresInstaller $deploy '17')) 'none in an empty prerequisites folder'
    foreach ($name in 'postgresql-17.9-1-windows-x64.exe', 'postgresql-17.10-1-windows-x64.exe', 'postgresql-16.12-1-windows-x64.exe', 'postgresql-17.10-1-windows-x64.zip', 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe') {
        Set-Content -LiteralPath (Join-Path $prerequisites $name) -Value 'x'
    }
    $found = Find-PostgresInstaller $deploy '17'
    Assert ($found -eq (Join-Path $prerequisites 'postgresql-17.10-1-windows-x64.exe')) "the newest of PostgreSQL 17, 17.10 after 17.9 (found: $found)"
    Set-Content -LiteralPath (Join-Path $prerequisites 'postgresql-17.10-2-windows-x64.exe') -Value 'x'
    $found = Find-PostgresInstaller $deploy '17'
    Assert ($found -eq (Join-Path $prerequisites 'postgresql-17.10-2-windows-x64.exe')) "EnterpriseDB's later build of the same version (found: $found)"
    $found = Find-PostgresInstaller $deploy '16'
    Assert ($found -eq (Join-Path $prerequisites 'postgresql-16.12-1-windows-x64.exe')) "PostgreSQL 16's for -Version 16 (found: $found)"
    Assert ($null -eq (Find-PostgresInstaller $deploy '18')) 'none for a major version the bundle does not carry'
    Assert ((Find-PostgresInstaller "$deploy\" '17') -eq (Join-Path $prerequisites 'postgresql-17.10-2-windows-x64.exe')) 'the same with a trailing separator'

    # A package extracted on its own, with the installer copied into a prerequisites folder inside it.
    $alone = Join-Path $root 'HC360-Server-1.0.0-win-x64'
    New-Item -ItemType Directory -Force -Path (Join-Path $alone 'deploy'), (Join-Path $alone 'prerequisites') | Out-Null
    Set-Content -LiteralPath (Join-Path $alone 'prerequisites\postgresql-17.7-1-windows-x64.exe') -Value 'x'
    $found = Find-PostgresInstaller (Join-Path $alone 'deploy') '17'
    Assert ($found -eq (Join-Path $alone 'prerequisites\postgresql-17.7-1-windows-x64.exe')) "or in prerequisites\ inside the extracted package (found: $found)"

    Write-Host 'The major version in the installer''s name'
    Assert ((Get-InstallerMajorVersion 'postgresql-17.7-1-windows-x64.exe') -eq '17') '17 for postgresql-17.7-1'
    Assert ((Get-InstallerMajorVersion 'postgresql-18.1-2-windows-x64.exe') -eq '18') '18 for postgresql-18.1-2'
    Assert ($null -eq (Get-InstallerMajorVersion 'postgresql-17-windows-x64.exe')) 'none without a minor version and build'
    Assert ($null -eq (Get-InstallerMajorVersion 'setup.exe')) 'none for another file'

    Write-Host 'When an installer may run'
    $valid = [pscustomobject]@{ Status = 'Valid'; Signer = 'CN=EnterpriseDB Corporation, O=EnterpriseDB Corporation, L=Bedford, S=Massachusetts, C=US' }
    $unchecked = [pscustomobject]@{ Status = 'UnknownError'; Signer = 'CN=EnterpriseDB Corporation, O=EnterpriseDB Corporation, L=Bedford, S=Massachusetts, C=US' }
    $unsigned = [pscustomobject]@{ Status = 'NotSigned'; Signer = '' }
    $other = [pscustomobject]@{ Status = 'Valid'; Signer = 'CN=Someone Else Ltd, O=Someone Else Ltd, C=GB' }
    $altered = [pscustomobject]@{ Status = 'HashMismatch'; Signer = 'CN=EnterpriseDB Corporation, O=EnterpriseDB Corporation, C=US' }
    $file = 'postgresql-17.7-1-windows-x64.exe'
    $hash = 'A1B2C3D4' * 8
    Assert ($null -eq (Get-InstallerProblem $file '17' $hash $null $valid)) 'signed by EnterpriseDB, as Windows checks it'
    Assert ($null -eq (Get-InstallerProblem $file '17' $hash $hash.ToLowerInvariant() $unchecked)) 'with the SHA-256 HyFib sent, where Windows cannot check the signature (no internet), in either case'
    Assert ($null -ne (Get-InstallerProblem $file '17' $hash ('FFFFFFFF' * 8) $valid)) 'never with another SHA-256 than the one HyFib sent, even signed'
    Assert ($null -ne (Get-InstallerProblem $file '17' $hash $null $unchecked)) 'never unchecked, without the SHA-256 HyFib sent'
    Assert ($null -ne (Get-InstallerProblem $file '17' $hash $null $unsigned)) 'never unsigned'
    Assert ($null -ne (Get-InstallerProblem $file '17' $hash $null $altered)) 'never changed after it was signed'
    Assert ($null -ne (Get-InstallerProblem $file '17' $hash $null $other)) 'never signed by someone else'
    Assert ($null -ne (Get-InstallerProblem $file '16' $hash $hash $valid)) 'never for another major version than -Version'
    Assert ($null -ne (Get-InstallerProblem 'setup.exe' '17' $hash $hash $valid)) 'never a file not named as EnterpriseDB names it'
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'Data checksums'
Assert ((Get-ChecksumStep 'on' @('postgres', 'template0', 'template1', 'hc360')) -eq 'on') 'left as they are when on (PostgreSQL 18 turns them on in a new cluster)'
Assert ((Get-ChecksumStep 'off' @('postgres', 'template0', 'template1')) -eq 'enable') 'turned on in a new cluster, which holds only PostgreSQL''s own databases'
Assert ((Get-ChecksumStep 'off' @(' postgres', 'template1 ', 'template0', '')) -eq 'enable') 'read from psql''s output, spaces and empty lines and all'
Assert ((Get-ChecksumStep 'off' @('postgres', 'template0', 'template1', 'hc360')) -eq 'populated') 'left for a planned stop in a cluster that holds the hospital''s database'
$installerText = [System.IO.File]::ReadAllText($scriptPath)
$stop = $installerText.IndexOf('Stop-Service')
$checksum = $installerText.IndexOf("'pg_checksums.exe'")
$restart = $installerText.IndexOf('Restart-Service')
Assert ($stop -gt 0 -and $stop -lt $checksum -and $checksum -lt $restart) 'pg_checksums runs with the service stopped, before it is started again'
Assert ($installerText.Contains("if (`$checksumStep -eq 'enable')")) 'and only in a new cluster'

Write-Host 'The password reaches the installer only through the option file'
$calls = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] -and $node.GetCommandName() -in @('Start-Process', 'winget') }, $true))
Assert ($calls.Count -eq 2) "it runs the installer itself or winget, once each (found $($calls.Count))"
foreach ($call in $calls) {
    $text = $call.Extent.Text
    Assert ($text -match '--optionfile' -and $text -notmatch '\$plain|SuperuserPassword|superpassword') "$($call.GetCommandName()) passes --optionfile, and no password"
}
$parameters = @($ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
Assert ($parameters -contains 'InstallerPath' -and $parameters -contains 'InstallerSha256') 'it takes -InstallerPath and -InstallerSha256'

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
