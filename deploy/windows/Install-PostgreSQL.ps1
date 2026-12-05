#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs PostgreSQL on the HC360 Server Node, reachable from this machine only, and tunes it for the hardware.

.DESCRIPTION
    Installs the EDB PostgreSQL build silently (the superuser password is passed through a temporary option file readable
    only by Administrators, never on the command line), from EnterpriseDB's installer when one is here, so the server
    needs no internet:
      - -InstallerPath, or else the one in the hospital bundle: prerequisites\postgresql-<version>-<build>-windows-x64.exe
        beside the extracted package (in the folder it was extracted to, or in the one above);
      - it runs only when its SHA-256 is -InstallerSha256 (the guided installer passes the value from the bundle's
        prerequisites\SHA256SUMS.txt, which the operator compared with HyFib's), or else when Windows finds it validly
        signed by EnterpriseDB;
    and with winget, which downloads it, when there is no installer here. Then:
      - listens on localhost only (HC360 is the only client; workstations never talk to the database),
      - enforces scram-sha-256 password authentication,
      - sizes memory settings from the installed RAM,
      - logs slow statements without their parameter values, which can be patient details,
      - turns on data checksums in a new cluster (pg_checksums), so PostgreSQL notices a page the disk damaged instead of
        reading it as good and copying it into every backup; one that already holds a database is left for a planned stop,
      - has Windows restart the service when its process fails (SRS DED-01). Install-HC360Server.ps1 then adds the
        "HC360 database watchdog" task, which also starts it again when the database itself crashed.

.EXAMPLE
    .\Install-PostgreSQL.ps1 -SuperuserPassword (Read-Host -AsSecureString 'New postgres password')

.EXAMPLE
    # A server without the internet, with EnterpriseDB's installer copied from another computer
    .\Install-PostgreSQL.ps1 -SuperuserPassword (Read-Host -AsSecureString 'New postgres password') -InstallerPath D:\postgresql-17.7-1-windows-x64.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [securestring] $SuperuserPassword,
    [ValidateSet('16', '17', '18')] [string] $Version = '17',
    [int] $Port = 5432,
    # EnterpriseDB's installer (postgresql-<version>-<build>-windows-x64.exe). By default the hospital bundle's, when the
    # package was extracted from one; else winget downloads it.
    [string] $InstallerPath,
    # The installer's SHA-256 as HyFib sent it (the bundle's prerequisites\SHA256SUMS.txt, compared another way): an
    # installer with it runs even where Windows cannot check EnterpriseDB's signature, one without it never does.
    [string] $InstallerSha256
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

# Has Windows restart the service $Name when its process ends unexpectedly, or it stops with an error: after 5 seconds,
# 15 seconds, then every minute, counting again after a day without a failure (SRS DED-01). Install-HC360Server.ps1 has
# the same function.
function Set-RestartOnFailure([string] $Name) {
    sc.exe failure $Name reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
    if ($LASTEXITCODE -eq 0) { sc.exe failureflag $Name 1 | Out-Null }
    if ($LASTEXITCODE -ne 0) { Write-Warning "Windows did not take the restart-on-failure settings of the service $Name (sc.exe exit code $LASTEXITCODE)." }
}

# EnterpriseDB's installer for PostgreSQL $Version in the hospital bundle: in prerequisites\ in the folder the package was
# extracted to, or in the one above (the bundle's own folder). The newest when there are several; $null when none.
function Find-PostgresInstaller([string] $ScriptFolder, [string] $Version) {
    $pattern = '^postgresql-(?<numbers>' + [regex]::Escape($Version) + '(?:\.\d+)+)-(?<build>\d+)-windows-x64\.exe$'
    $extracted = Split-Path -Parent ([System.IO.Path]::GetFullPath($ScriptFolder.TrimEnd('\', '/')))
    $folders = @(@($extracted, (Split-Path -Parent $extracted)) | Where-Object { $_ } | ForEach-Object { Join-Path $_ 'prerequisites' } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -Unique)
    $found = @(foreach ($folder in $folders) { Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match $pattern } })
    if ($found.Count -eq 0) { return $null }
    $newest = $found | Sort-Object -Descending -Property @{ Expression = { $null = $_.Name -match $pattern; [version] $Matches['numbers'] } },
        @{ Expression = { $null = $_.Name -match $pattern; [int] $Matches['build'] } } | Select-Object -First 1
    return $newest.FullName
}

# The major version an EnterpriseDB installer's name says (postgresql-17.7-1-windows-x64.exe: 17), or $null.
function Get-InstallerMajorVersion([string] $FileName) {
    if ($FileName -match '^postgresql-(?<major>\d+)(?:\.\d+)+-\d+-windows-x64\.exe$') { return $Matches['major'] }
    return $null
}

# Why the installer must not run, or $null when it may: it is PostgreSQL $Version's, and has the SHA-256 HyFib sent
# (-InstallerSha256), or, without one, Windows finds it validly signed by EnterpriseDB. $Signature has the Status and
# the Signer (the signing certificate's subject) that Get-AuthenticodeSignature reports.
function Get-InstallerProblem([string] $FileName, [string] $Version, [string] $ActualSha256, [string] $ExpectedSha256, $Signature) {
    if ((Get-InstallerMajorVersion $FileName) -ne $Version) {
        return "$FileName is not EnterpriseDB's installer for PostgreSQL $Version (postgresql-$Version.<minor>-<build>-windows-x64.exe)."
    }
    if ($ExpectedSha256) {
        if ($ActualSha256.ToUpperInvariant() -ne $ExpectedSha256.Trim().ToUpperInvariant()) {
            return "$FileName's SHA-256 is $ActualSha256, not the $ExpectedSha256 HyFib sent: it is not the installer HyFib checked. Do not use it: copy the bundle again."
        }
        return $null
    }
    if ("$($Signature.Status)" -ne 'Valid') {
        return "Windows does not find $FileName validly signed (signature status: $($Signature.Status)). Use EnterpriseDB's installer as downloaded from https://www.enterprisedb.com/downloads/postgres-postgresql-downloads, or the hospital bundle's with the SHA-256 HyFib sent (-InstallerSha256)."
    }
    if ("$($Signature.Signer)" -notmatch '\bEnterpriseDB\b') {
        return "$FileName is signed by '$($Signature.Signer)', not by EnterpriseDB: it is not PostgreSQL's Windows installer."
    }
    return $null
}

# What to do about data checksums, PostgreSQL's check of every page it reads ($Checksums: SHOW data_checksums): 'on' when
# they are on already (PostgreSQL 18 turns them on in a new cluster; EnterpriseDB's 16 and 17 do not), 'enable' in a new
# cluster, which holds only PostgreSQL's own databases ($Databases), and 'populated' in one that holds another. pg_checksums
# turns them on with the cluster stopped, reading and writing every page: seconds in a new cluster, as long as reading the
# whole database in one in use, so that one is left for a planned stop (DEPLOYMENT.md) and the preflight reports it.
function Get-ChecksumStep([string] $Checksums, [string[]] $Databases) {
    if ($Checksums -eq 'on') { return 'on' }
    $own = @($Databases | Where-Object { $_ -and $_.Trim() -notin 'postgres', 'template0', 'template1' })
    if ($own.Count -gt 0) { return 'populated' }
    return 'enable'
}

# What Windows says of the installer's Authenticode signature: its status, and who signed it.
function Get-InstallerSignature([string] $Path) {
    $signature = Get-AuthenticodeSignature -FilePath $Path
    $signer = ''
    if ($signature.SignerCertificate) { $signer = $signature.SignerCertificate.Subject }
    return [pscustomobject]@{ Status = "$($signature.Status)"; Signer = $signer }
}

$plain = [System.Net.NetworkCredential]::new('', $SuperuserPassword).Password
if ($plain.Length -lt 12) { throw 'Use a PostgreSQL superuser password of at least 12 characters.' }

if ($InstallerPath) {
    $InstallerPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallerPath)
    if (-not (Test-Path -LiteralPath $InstallerPath -PathType Leaf)) { throw "There is no installer at $InstallerPath." }
}
else { $InstallerPath = Find-PostgresInstaller $PSScriptRoot $Version }

if ($InstallerPath) {
    $installerName = Split-Path -Leaf $InstallerPath
    $actualSha256 = (Get-FileHash -LiteralPath $InstallerPath -Algorithm SHA256).Hash
    $signature = Get-InstallerSignature $InstallerPath
    Write-Host "    $installerName, SHA-256 $actualSha256"
    Write-Host "    Signature: $($signature.Status)$(if ($signature.Signer) { ", $($signature.Signer)" })"
    $problem = Get-InstallerProblem $installerName $Version $actualSha256 $InstallerSha256 $signature
    if ($problem) { throw $problem }
}
elseif ($InstallerSha256) {
    throw "No PostgreSQL $Version installer is here to check against -InstallerSha256: give it with -InstallerPath."
}
elseif (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    throw "No PostgreSQL installer is here, and winget is not available to download one. Copy EnterpriseDB's installer (postgresql-$Version.<minor>-<build>-windows-x64.exe, from https://www.enterprisedb.com/downloads/postgres-postgresql-downloads) to this server and give it with -InstallerPath, or install ""App Installer"" from the Microsoft Store."
}

$optionFile = Join-Path $env:TEMP ("pg-options-{0}.txt" -f [guid]::NewGuid().ToString('N'))
try {
    Set-Content -Path $optionFile -Encoding ASCII -Value @(
        'mode=unattended',
        'unattendedmodeui=none',
        "superpassword=$plain",
        "serverport=$Port",
        'enable-components=server,commandlinetools',
        'disable-components=pgAdmin,stackbuilder'
    )
    $acl = Get-Acl $optionFile
    $acl.SetAccessRuleProtection($true, $false)
    $acl.Access | ForEach-Object { [void]$acl.RemoveAccessRule($_) }
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule('BUILTIN\Administrators', 'FullControl', 'Allow')))
    Set-Acl -Path $optionFile -AclObject $acl

    if ($InstallerPath) {
        # The same option file winget passes it (--override below), so both install PostgreSQL the same way.
        Write-Step "Installing PostgreSQL $Version from $installerName (this takes a few minutes)"
        $process = Start-Process -FilePath $InstallerPath -ArgumentList @('--optionfile', "`"$optionFile`"") -Wait -PassThru
        if ($process.ExitCode -ne 0) {
            throw "The PostgreSQL installer failed with exit code $($process.ExitCode). Its log, install-postgresql.log, is in $env:TEMP."
        }
    }
    else {
        Write-Step "Installing PostgreSQL $Version with winget (this takes a few minutes)"
        winget install --exact --id "PostgreSQL.PostgreSQL.$Version" --accept-package-agreements --accept-source-agreements --silent `
            --override "--optionfile `"$optionFile`""
        if ($LASTEXITCODE -ne 0) { throw "winget failed with exit code $LASTEXITCODE." }
    }
}
finally {
    Remove-Item $optionFile -Force -ErrorAction SilentlyContinue
}

$root = Join-Path $env:ProgramFiles "PostgreSQL\$Version"
$bin = Join-Path $root 'bin'
$data = Join-Path $root 'data'
if (-not (Test-Path (Join-Path $bin 'psql.exe'))) { throw "PostgreSQL was not found at $root after installation." }

Write-Step 'Restricting PostgreSQL to this machine and tuning memory'
$ramMb = [math]::Floor((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1MB)
$sharedBuffers = [math]::Max(256, [math]::Floor($ramMb / 4))
$effectiveCache = [math]::Max(512, [math]::Floor($ramMb / 2))
$maintenance = [math]::Min(1024, [math]::Max(128, [math]::Floor($ramMb / 16)))

$env:PGPASSWORD = $plain
try {
    $psql = Join-Path $bin 'psql.exe'
    $statements = @(
        "ALTER SYSTEM SET listen_addresses = 'localhost'",
        "ALTER SYSTEM SET password_encryption = 'scram-sha-256'",
        "ALTER SYSTEM SET shared_buffers = '${sharedBuffers}MB'",
        "ALTER SYSTEM SET effective_cache_size = '${effectiveCache}MB'",
        "ALTER SYSTEM SET maintenance_work_mem = '${maintenance}MB'",
        "ALTER SYSTEM SET work_mem = '16MB'",
        "ALTER SYSTEM SET max_connections = 300",
        "ALTER SYSTEM SET wal_compression = on",
        # On Windows the default wal_sync_method (open_datasync) is safe only while the disk's write cache is off or kept
        # through a power cut; the server may have no UPS, and Windows often leaves the cache on. PostgreSQL's documentation
        # (Reliability) says to turn the cache off or use fsync (or fdatasync): fsync flushes it at every commit. ALTER
        # SYSTEM replaces the value each run, so running this again changes nothing.
        "ALTER SYSTEM SET wal_sync_method = 'fsync'",
        "ALTER SYSTEM SET log_min_duration_statement = 2000",
        # Slow statements are logged for tuning, but never their parameter values: those can be patient details.
        "ALTER SYSTEM SET log_parameter_max_length = 0",
        "ALTER SYSTEM SET log_parameter_max_length_on_error = 0",
        "ALTER SYSTEM SET timezone = 'Asia/Kolkata'"
    )
    foreach ($sql in $statements) {
        & $psql -h localhost -p $Port -U postgres -d postgres -v ON_ERROR_STOP=1 -q -c $sql
        if ($LASTEXITCODE -ne 0) { throw "Failed: $sql" }
    }

    $checksums = "$(& $psql -h localhost -p $Port -U postgres -d postgres -X -A -t -q -c 'SHOW data_checksums')".Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Failed: SHOW data_checksums' }
    $databases = @(& $psql -h localhost -p $Port -U postgres -d postgres -X -A -t -q -c 'SELECT datname FROM pg_database')
    if ($LASTEXITCODE -ne 0) { throw 'Failed: listing the databases' }
    $checksumStep = Get-ChecksumStep $checksums $databases
}
finally {
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
}

# Only local connections, always with scram-sha-256.
$hba = Join-Path $data 'pg_hba.conf'
Copy-Item $hba "$hba.bak" -Force
Set-Content -Path $hba -Encoding ASCII -Value @(
    '# HyFib HealthCare360: the database is used only by the HC360 service on this machine.',
    '# TYPE  DATABASE  USER  ADDRESS        METHOD',
    'local   all       all                  scram-sha-256',
    'host    all       all   127.0.0.1/32   scram-sha-256',
    'host    all       all   ::1/128        scram-sha-256'
)

$service = Get-Service | Where-Object { $_.Name -like "postgresql*$Version*" } | Select-Object -First 1
if ($service) {
    if ($checksumStep -eq 'enable') {
        # A new cluster: pg_checksums takes seconds, with the service stopped (it refuses a running cluster). Should it
        # fail, the cluster is left as it was, and PostgreSQL starts again without checksums: the preflight reports it.
        Write-Step "Turning on data checksums, with $($service.Name) stopped"
        Stop-Service -Name $service.Name -Force
        & (Join-Path $bin 'pg_checksums.exe') --enable --pgdata $data
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "pg_checksums could not turn on data checksums (exit code $LASTEXITCODE): PostgreSQL runs without them, and damage the disk does to a page goes unnoticed. Run it again with the service stopped: & '$(Join-Path $bin 'pg_checksums.exe')' --enable --pgdata '$data'"
        }
    }

    Write-Step "Restarting $($service.Name)"
    Restart-Service -Name $service.Name -Force
    Set-Service -Name $service.Name -StartupType Automatic
    Set-RestartOnFailure $service.Name
}

if ($checksumStep -eq 'populated') {
    Write-Warning "Data checksums are off, and this PostgreSQL already holds a database, so they were not turned on: pg_checksums reads and writes every page with the database stopped, which takes as long as reading it. Plan a stop, take a backup, then run with the service stopped: & '$(Join-Path $bin 'pg_checksums.exe')' --enable --pgdata '$data' (docs/deployment/DEPLOYMENT.md)."
}

Write-Host ''
Write-Host "PostgreSQL $Version is ready on localhost:$Port. Next: .\Install-HC360Server.ps1 -CreateDatabase -SecondaryBackupDir <a NAS share or a USB disk> (or -SyncedBackupDir <the folder OneDrive syncs>, DEPLOYMENT.md section 8)" -ForegroundColor Green
