<#
.SYNOPSIS
    Makes a warm standby of the CI runner's PostgreSQL with the scripts themselves, Enable-HC360Replication.ps1 and
    New-HC360Standby.ps1, run in Windows PowerShell 5.1 as on a Server Node, then checks that it streams over TLS, that
    HC360 refuses to run against it, that it can be promoted, and that -Remove closes everything again (SRS DED-20, REL-02).

.DESCRIPTION
    The runner's own PostgreSQL service is the primary (port 5432). The standby is a second PostgreSQL on the same machine:
    a new cluster (initdb) on port 5433, registered as a Windows service under the same account, as Install-PostgreSQL.ps1
    leaves a standby machine. Both machines' address is 127.0.0.1. The primary's pg_hba.conf is first made as
    Install-PostgreSQL.ps1 leaves it (no rules for replication), and listen_addresses localhost only.
    Then, in order:
      - Enable-HC360Replication.ps1 on the primary, with WAL archiving to a folder; and again, which changes nothing. The
        account HC360's base backups sign in as takes the runner's Windows account (standing in for the HC360 service's)
        over SSPI, for replication only.
      - New-HC360Standby.ps1 for the standby, which reads no archive: the primary's is encrypted (SRS REL-02).
      - A row written on the primary is read on the standby; the standby takes no write; the primary takes the replication
        account over TLS only, and for replication only.
      - Enable-HC360Replication.ps1 -Synchronous makes replication strict: a save waits for the standby, and with the
        standby stopped it waits until cancelled, when PostgreSQL says it is on the primary alone; HC360's account sees
        through the function whether a standby confirms saves. -Asynchronous lets saves go on without it, and the hospital
        database still says replication should be strict.
      - The built HC360 server, given the standby's database, stops at once and says why. An account like HC360's reads how
        far behind the standby is through the function Enable-HC360Replication.ps1 made, though pg_stat_replication hides it.
      - Invoke-HC360Failover.ps1 refuses to promote the standby while the primary answers; with the primary stopped, it
        promotes it and records the promotion. Before that, with the standby stopped, the primary saves work it never
        receives: a patient registered in a savepoint, a document, an audit event sealed, a row changed, a transaction
        rolled back. Export-HC360LostWork.ps1, given the old primary's data folder, lists the saves the promoted standby
        does not have and no other, copies the document, and leaves the folder as it was. The standby takes writes; HC360,
        given the old primary's database and the record beside the backups' second copy, stops at once and says it was
        replaced (SRS DED-20).
      - Enable-HC360Replication.ps1 -Remove on the primary, which leaves the WAL archive; -NoWalArchive, which ends it; and
        -WalArchive alone, with no standby (SRS REL-02), then -NoWalArchive again.
    Needs administrator rights and a PostgreSQL service it may restart: CI runs it last in its Windows job. Everything it
    makes is removed again. Exit code 1 when a check fails.

.PARAMETER Server
    The built HyFib.HealthCare360.Server.exe.
#>
param([Parameter(Mandatory)] [string] $Server)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$installer = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Server.ps1')).Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($installer, [ref] $null, [ref] $null)
$functions = 'Get-PgCtlDataDirectory', 'Get-PostgresSetting', 'Read-TextLines', 'Write-TextLines', 'Find-PostgresService', 'Select-PostgresService', 'Test-StandbyDatabase',
    'ConvertTo-SspiName'
foreach ($function in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($functions -contains $function.Name) { . ([scriptblock]::Create($function.Extent.Text)) }
}
# What PostgreSQL wrote while the test ran, in the event log and a data folder's newest log file, read as
# Export-HC360LostWork.ps1 reads it: the standby's folder goes when the test ends, and its log with it.
$lostWork = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Export-HC360LostWork.ps1')).Path
$lostWorkAst = [System.Management.Automation.Language.Parser]::ParseFile($lostWork, [ref] $null, [ref] $null)
foreach ($function in $lostWorkAst.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($function.Name -eq 'Get-StartFailureLog') { . ([scriptblock]::Create($function.Extent.Text)) }
}

$testStarted = Get-Date
$script:failures = 0
$script:stopped = $false
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Wait-Until([scriptblock] $Condition, [int] $Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $deadline) { return $false }
        Start-Sleep -Milliseconds 500
    }
    return $true
}

$primary = Find-PostgresService 5432
if (-not $primary) { throw 'There is no running PostgreSQL service on port 5432.' }
$primaryService = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($primary.Name)'"
$bin = Split-Path -Parent ([regex]::Match($primaryService.PathName, '^\s*"?([^"]*pg_ctl(?:\.exe)?)').Groups[1].Value)
$superuser = if ($env:PGUSER) { $env:PGUSER } else { 'postgres' }
$superPassword = if ($env:PGPASSWORD) { $env:PGPASSWORD } else { 'root' }
$replicationPassword = 'Ci-replication-' + [guid]::NewGuid().ToString('N')
$base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
$work = Join-Path $base ('hc360-standby-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$standbyRoot = Join-Path $work 'PostgreSQL'
$standbyData = Join-Path $standbyRoot 'data'
$archive = Join-Path $work 'wal-archive'
$standbyName = 'hc360-standby-ci'
$standbyPort = 5433
$hbaBefore = [System.IO.File]::ReadAllBytes($primary.HbaFile)
$identBefore = if (Test-Path -LiteralPath $primary.IdentFile) { [System.IO.File]::ReadAllBytes($primary.IdentFile) } else { $null }
# The runner's account stands in for the HC360 service's, which takes the base backups: the CI job lets it sign in with SSPI.
$runner = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
Write-Host "Primary: PostgreSQL service $($primary.Name) ($($primaryService.StartName)), data folder $($primary.DataDirectory)"

# What PostgreSQL on $Port wrote while the test ran: its newest entries in the event log, and the end of its newest log
# file. It never throws: it is called before the clean-up.
function Get-ServerLog([int] $Port) {
    try {
        $data = if ($Port -eq $standbyPort) { $standbyData } else { $primary.DataDirectory }
        $lines = @(foreach ($line in (Get-StartFailureLog $data $testStarted)) { $line })
        if ($lines.Count -eq 0) { $lines = @("    (nothing in the event log since the test began, nor in $(Join-Path $data 'log'))") }
        $lines
    }
    catch { "    (its log could not be read: $($_.Exception.Message))" }
}

# psql with $Arguments: its exit code, what it printed, and what it said on stderr, shown as psql shows it. Once in CI
# (run 46769059894), a connection to the standby, which had answered a moment before, hung for 60 seconds, as long as
# PostgreSQL's authentication_timeout gives a connection to sign in, and the server then closed it without a word: psql
# said "connection to server at ... failed: server closed the connection unexpectedly". The server's log would say which
# side stalled, but it went with the standby's folder. That alone is tried again, three tries in all, each said with how
# long it took and the server's log. A connection lost during a statement, one refused, and an error in the SQL are
# answers, and are not tried again.
function Invoke-Psql([int] $Port, [string[]] $Arguments) {
    # Windows PowerShell stops at a native command's stderr when it is redirected with ErrorActionPreference Stop.
    $ErrorActionPreference = 'Continue'
    for ($try = 1; ; $try++) {
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $items = @(& (Join-Path $bin 'psql.exe') @Arguments 2>&1)
        $code = $LASTEXITCODE
        $clock.Stop()
        $output = @($items | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" })
        $errors = @($items | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" })
        $dropped = $code -eq 2 -and ($errors -join "`n") -match 'connection to server at .+ failed: server closed the connection unexpectedly'
        if (-not $dropped -or $try -ge 3) {
            $errors | ForEach-Object { Write-Host $_ }
            return [pscustomobject]@{ ExitCode = $code; Output = $output; Errors = $errors; Dropped = $dropped }
        }
        Write-Host ("  note  PostgreSQL on port {0} closed the connection before answering, {1:0.0} s into the call (try {2} of 3): {3}" -f $Port, $clock.Elapsed.TotalSeconds, $try, $errors[0]) -ForegroundColor Yellow
        Get-ServerLog $Port | ForEach-Object { Write-Host $_ }
        Start-Sleep -Seconds 1
    }
}

function Invoke-Sql([int] $Port, [string] $Sql) {
    $env:PGPASSWORD = $superPassword
    $psql = Invoke-Psql $Port @('-X', '-h', 'localhost', '-p', "$Port", '-U', $superuser, '-d', 'postgres', '-v', 'ON_ERROR_STOP=1', '-q', '-A', '-t', '-c', $Sql)
    if ($psql.ExitCode -ne 0) { throw "psql failed on port ${Port}: $Sql" }
    return $psql.Output
}

# The exit code of psql with $ConnInfo running $Sql, its errors shown; the password from $Password, for this call only.
# A refusal is the server's answer: a connection closed before the server answered, three times over, is neither.
function Test-SignIn([string] $ConnInfo, [string] $Sql, [string] $Password) {
    $env:PGPASSWORD = $Password
    $signInPort = if ($ConnInfo -match '\bport=(\d+)') { [int] $Matches[1] } else { 5432 }
    try {
        $psql = Invoke-Psql $signInPort @('-X', '-d', $ConnInfo, '-A', '-t', '-c', $Sql)
        if ($psql.Dropped) { throw "PostgreSQL on port $signInPort closed the connection before answering, three times: neither a sign-in nor a refusal ($ConnInfo)" }
        return $psql.ExitCode
    }
    finally { $env:PGPASSWORD = $superPassword }
}

function Restart-Primary {
    Restart-Service -Name $primary.Name -Force
    & (Join-Path $bin 'pg_isready.exe') -h localhost -p 5432 -t 60 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'The primary did not take connections within a minute of restarting.' }
}

# Runs a deploy script in Windows PowerShell 5.1 with no way to ask for anything, as an administrator would run it, and
# returns its exit code. $Secrets become SecureString parameters, from environment variables of that run alone.
function Invoke-DeployScript([string] $Script, [string] $Arguments, [hashtable] $Secrets) {
    $path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..\deploy\windows\$Script")).Path
    $secretArguments = @($Secrets.Keys | ForEach-Object { "-$_ (ConvertTo-SecureString `$env:HC360_CI_$_ -AsPlainText -Force)" }) -join ' '
    # Warnings and a failure are written as text: on its own, Windows PowerShell writes them to a redirected error stream
    # as serialized objects (CLIXML). Native commands' own errors still go straight to the log.
    $command = "`$ProgressPreference = 'SilentlyContinue'; try { & '$path' $Arguments $secretArguments 3>&1 | ForEach-Object { `"WARNING: `$_`" }; exit 0 } " +
        "catch { 'FAILED: ' + `$_.Exception.Message; `$_.InvocationInfo.PositionMessage; exit 1 }"
    foreach ($name in $Secrets.Keys) { Set-Item -Path "Env:\HC360_CI_$name" -Value $Secrets[$name] }
    try {
        Write-Host "  run   $Script $Arguments"
        & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand ([Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($command))) |
            ForEach-Object { Write-Host "        $_" }
        return $LASTEXITCODE
    }
    finally {
        foreach ($name in $Secrets.Keys) { Remove-Item -Path "Env:\HC360_CI_$name" -ErrorAction SilentlyContinue }
    }
}

# Starts the built HC360 server with $Variables in its environment, and waits up to two minutes for it to stop: its exit code
# ($null when it still ran, and was stopped) and what it said.
function Invoke-Server([hashtable] $Variables) {
    foreach ($name in $Variables.Keys) { Set-Item -Path "Env:\$name" -Value $Variables[$name] }
    try {
        $out = Join-Path $work ('hc360-' + [guid]::NewGuid().ToString('N').Substring(0, 8) + '.out.txt')
        $err = [System.IO.Path]::ChangeExtension($out, '.err.txt')
        $process = Start-Process -FilePath (Resolve-Path -LiteralPath $Server).Path -RedirectStandardOutput $out -RedirectStandardError $err -PassThru -NoNewWindow
        # Without its handle taken now, a process started this way has no exit code once it has ended.
        $null = $process.Handle
        $stopped = $process.WaitForExit(120000)
        if (-not $stopped) { Stop-Process -Id $process.Id -Force }
        return [pscustomobject]@{
            ExitCode = if ($stopped) { $process.ExitCode } else { $null }
            Said = (Get-Content -LiteralPath $out, $err -Raw -ErrorAction SilentlyContinue) -join "`n"
        }
    }
    finally {
        foreach ($name in $Variables.Keys) { Remove-Item -Path "Env:\$name" -ErrorAction SilentlyContinue }
    }
}

# What HC360 is given to start with: its own data folder, ports no other test uses, and the database to run against.
function New-ServerVariables([string] $DataFolder, [int] $DatabasePort) {
    return @{
        HealthCare360__DataDirectory = $DataFolder
        HC360_HealthCare360__DataDirectory = $DataFolder
        HC360_HealthCare360__HttpsPort = '17360'
        HC360_HealthCare360__PortalHttpsPort = '17361'
        HC360_ConnectionStrings__Hospital = "Host=localhost;Port=$DatabasePort;Database=postgres;Username=$superuser;Password=$superPassword"
    }
}

$superuserSecret = @{ PostgresSuperuserPassword = $superPassword }
$bothSecrets = @{ PostgresSuperuserPassword = $superPassword; ReplicationPassword = $replicationPassword }
try {
    Write-Host 'The primary, as Install-PostgreSQL.ps1 leaves it'
    # Install-PostgreSQL.ps1 writes pg_hba.conf without rules for replication, which the runner's has, and listens on
    # localhost only.
    $hba = foreach ($line in (Read-TextLines $primary.HbaFile)) { if ($line -match '^\s*(local|host\w*)\s+replication\s') { "#ci $line" } else { $line } }
    Write-TextLines $primary.HbaFile $hba
    $null = Invoke-Sql 5432 "ALTER SYSTEM SET listen_addresses = 'localhost'"
    Restart-Primary
    Assert ((Invoke-Sql 5432 'SHOW listen_addresses') -eq 'localhost') 'it listens on localhost only'

    Write-Host 'Enable-HC360Replication.ps1 on the primary'
    # The runner has no hc360 database: the function HC360 reads the standby's lag through goes in postgres.
    $enable = "-StandbyAddress 127.0.0.1 -ListenAddress 127.0.0.1 -Port 5432 -PostgresSuperuser $superuser -WalArchiveDirectory '$archive' -HC360ServiceAccount '$runner' -DatabaseName postgres"
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' $enable $bothSecrets) -eq 0) 'it runs to the end'
    Assert ((Invoke-Sql 5432 'SHOW listen_addresses') -eq 'localhost,127.0.0.1') 'PostgreSQL listens on the address towards the standby too, after a restart'
    Assert ((Invoke-Sql 5432 'SHOW ssl') -eq 'on') 'TLS is on'
    Assert ((Invoke-Sql 5432 "SELECT rolreplication::text || rolsuper::text || rolcanlogin::text || (rolpassword LIKE 'SCRAM-SHA-256`$4096:%')::text FROM pg_authid WHERE rolname = 'hc360_replicator'") -eq 'truefalsetruetrue') 'the replication account may replicate and sign in, nothing more, with a SCRAM verifier'
    Assert ((Invoke-Sql 5432 "SELECT active::text || wal_status FROM pg_replication_slots WHERE slot_name = 'hc360_standby'") -eq 'falsereserved') 'the slot keeps WAL for the standby'
    Assert ((Invoke-Sql 5432 'SHOW max_slot_wal_keep_size') -eq '20GB') 'up to 20 GB'
    $replicationRules = "SELECT type || ' ' || array_to_string(database, ',') || ' ' || array_to_string(user_name, ',') || ' ' || coalesce(address, '') || ' ' || auth_method FROM pg_hba_file_rules WHERE 'replication' = ANY (database) ORDER BY line_number"
    $baseBackupRules = 'host replication hc360_basebackup 127.0.0.1 sspi; host replication hc360_basebackup ::1 sspi; host replication hc360_basebackup all reject'
    Assert ((@(Invoke-Sql 5432 $replicationRules) -join '; ') -eq "hostssl replication hc360_replicator 127.0.0.1 scram-sha-256; $baseBackupRules") 'pg_hba.conf takes replication from the standby alone, over TLS, with a password, and the base backup account from this machine alone, with SSPI'
    Assert ((Invoke-Sql 5432 "SELECT rolreplication::text || rolsuper::text || rolcanlogin::text || (rolpassword IS NULL)::text FROM pg_authid WHERE rolname = 'hc360_basebackup'") -eq 'truefalsetruetrue') 'the base backup account may replicate and sign in, nothing more, and has no password'
    Assert ((Invoke-Sql 5432 "SELECT sys_name || ' ' || pg_username FROM pg_ident_file_mappings WHERE map_name = 'hc360_basebackup'") -eq "$(ConvertTo-SspiName $runner) hc360_basebackup") 'pg_ident.conf maps the HC360 service''s Windows account (here the runner''s) to it'
    Assert ((Test-SignIn 'host=localhost port=5432 user=hc360_basebackup dbname=replication replication=true' 'IDENTIFY_SYSTEM' '') -eq 0) 'that account signs in with SSPI and no password, for replication, as HC360''s base backups do'
    Assert ((Test-SignIn 'host=localhost port=5432 user=hc360_basebackup dbname=postgres' 'SELECT 1' '') -ne 0) 'and opens no database'
    $rule = Get-NetFirewallRule -Group 'HyFib HealthCare360 replication'
    $address = $rule | Get-NetFirewallAddressFilter
    $port = $rule | Get-NetFirewallPortFilter
    Assert (@($rule).Count -eq 1 -and "$($address.RemoteAddress)" -eq '127.0.0.1' -and "$($port.LocalPort)" -eq '5432' -and "$($rule.Profile)" -eq 'Domain, Private') 'Windows Firewall opens 5432 to the standby''s address alone, on Private and Domain networks'
    $keyAcl = Get-Acl -LiteralPath (Join-Path $primary.DataDirectory 'hc360-server.key')
    $readers = @($keyAcl.Access | ForEach-Object { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
    $serviceSid = if ($primaryService.StartName -eq 'LocalSystem') { 'S-1-5-18' } else { (New-Object System.Security.Principal.NTAccount $primaryService.StartName).Translate([System.Security.Principal.SecurityIdentifier]).Value }
    Assert ($keyAcl.AreAccessRulesProtected -and -not @($readers | Where-Object { $_ -notin @('S-1-5-18', 'S-1-5-32-544', $serviceSid) })) "the TLS key is readable by SYSTEM, Administrators and PostgreSQL's account alone (found: $($readers -join ', '))"
    $archived = @(Get-ChildItem -LiteralPath $archive -File | Where-Object { $_.Name -match '^[0-9A-F]{24}$' })
    Assert ($archived.Count -ge 1) "WAL is archived ($($archived.Count) file(s) in the archive)"
    Assert ((Invoke-Sql 5432 'SELECT failed_count FROM pg_stat_archiver') -eq '0') 'with no failure'
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' $enable $bothSecrets) -eq 0) 'it runs again'
    Assert (@((Read-TextLines $primary.HbaFile) | Where-Object { $_ -like '# BEGIN HC360 replication*' }).Count -eq 1) 'and pg_hba.conf still has one block'

    Write-Host 'A standby machine, as Install-PostgreSQL.ps1 leaves it'
    New-Item -ItemType Directory -Force -Path $standbyRoot | Out-Null
    $passwordFile = Join-Path $work 'initdb-password.txt'
    [System.IO.File]::WriteAllText($passwordFile, $superPassword)
    & (Join-Path $bin 'initdb.exe') -D $standbyData -U $superuser "--pwfile=$passwordFile" -A scram-sha-256 -E UTF8 --locale=C | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'initdb failed.' }
    Remove-Item -LiteralPath $passwordFile
    [System.IO.File]::AppendAllText((Join-Path $standbyData 'postgresql.conf'), "`nport = $standbyPort`nlisten_addresses = 'localhost'`n")
    & icacls.exe $standbyData /grant "*$($serviceSid):(OI)(CI)F" /T /Q | Out-Null
    $account = if ($primaryService.StartName -eq 'LocalSystem') { @() } else { @('-U', $primaryService.StartName) }
    & (Join-Path $bin 'pg_ctl.exe') register -N $standbyName -D $standbyData -S auto @account | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'pg_ctl register failed.' }
    Start-Service -Name $standbyName
    & (Join-Path $bin 'pg_isready.exe') -h localhost -p $standbyPort -t 60 | Out-Null
    Assert ($LASTEXITCODE -eq 0) "its PostgreSQL runs as the service $standbyName on port $standbyPort"

    Write-Host 'New-HC360Standby.ps1 on the standby'
    $certificate = Join-Path $primary.DataDirectory 'hc360-server.crt'
    $arguments = "-PrimaryAddress 127.0.0.1 -PrimaryPort 5432 -Port $standbyPort -PrimaryCertificate '$certificate' -PostgresSuperuser $superuser"
    Assert ((Invoke-DeployScript 'New-HC360Standby.ps1' $arguments $bothSecrets) -eq 0) 'it runs to the end'
    Assert ((Invoke-Sql $standbyPort 'SELECT pg_is_in_recovery()') -eq 't') 'the standby is in recovery: read-only, following the primary'
    Assert ((Invoke-Sql $standbyPort "SELECT status || ' ' || slot_name FROM pg_stat_wal_receiver") -eq 'streaming hc360_standby') 'it streams through the slot'
    Assert (Wait-Until { (Invoke-Sql 5432 "SELECT r.state || ' ' || s.ssl::text || ' ' || r.usename FROM pg_stat_replication r JOIN pg_stat_ssl s USING (pid) WHERE r.application_name = 'hc360_standby'") -eq 'streaming true hc360_replicator' } 30) 'the primary streams to it over TLS, as the replication account'
    Assert ((Invoke-Sql 5432 "SELECT active FROM pg_replication_slots WHERE slot_name = 'hc360_standby'") -eq 't') 'the slot is in use'
    $null = Invoke-Sql 5432 'CREATE ROLE hc360_lag_ci NOLOGIN'
    Assert ((Invoke-Sql 5432 "SET ROLE hc360_lag_ci; SELECT state || ' ' || (replay_behind_bytes IS NOT NULL)::text FROM public.hc360_replication_status() WHERE application_name = 'hc360_standby'") -eq 'streaming true') 'an account without extra rights, as HC360''s is, reads how far behind the standby is through the function Enable-HC360Replication.ps1 made'
    Assert ((Invoke-Sql 5432 "SET ROLE hc360_lag_ci; SELECT coalesce(state, 'hidden') FROM pg_stat_replication WHERE application_name = 'hc360_standby'") -eq 'hidden') 'which pg_stat_replication hides from it'
    $conninfo = Invoke-Sql $standbyPort 'SHOW primary_conninfo'
    Assert ($conninfo -like "*sslmode='verify-ca'*" -and $conninfo -like '*hc360-standby/replication.pgpass*' -and $conninfo -notlike '*hc360-replication-*') 'it trusts the primary''s certificate alone, and reads its password from its own file, not the one used meanwhile'
    Assert ((Invoke-Sql $standbyPort 'SHOW listen_addresses') -eq 'localhost' -and (Invoke-Sql $standbyPort 'SHOW port') -eq "$standbyPort") 'it listens on localhost, on its own port'
    Assert ((Invoke-Sql $standbyPort 'SHOW archive_mode') -eq 'off' -and "$(Invoke-Sql $standbyPort 'SHOW restore_command')" -eq '') 'it archives nothing, and reads no archive: the primary''s is encrypted with a key only HC360 there holds'
    $passFile = Join-Path $standbyRoot 'hc360-standby\replication.pgpass'
    $passReaders = @((Get-Acl -LiteralPath $passFile).Access | ForEach-Object { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
    Assert (-not @($passReaders | Where-Object { $_ -notin @('S-1-5-18', 'S-1-5-32-544', $serviceSid) })) "its password file is readable by SYSTEM, Administrators and PostgreSQL's account alone (found: $($passReaders -join ', '))"
    Assert (-not (Get-ChildItem -LiteralPath $env:TEMP -Filter 'hc360-replication-*.pgpass' -ErrorAction SilentlyContinue)) 'the temporary password file is gone'
    Assert (@(Get-ChildItem -LiteralPath $standbyRoot -Directory -Filter 'data.before-standby-*').Count -eq 1) 'the data folder that was there is kept aside'
    Assert ((Get-CimInstance -ClassName Win32_Service -Filter "Name='$standbyName'").StartMode -eq 'Auto') 'its service starts automatically again'
    Assert (Test-StandbyDatabase $standbyData) 'Install-HC360Server.ps1 sees a standby there (and needs -Standby)'

    Write-Host 'What the primary writes, the standby has'
    $null = Invoke-Sql 5432 "CREATE TABLE hc360_standby_ci (id int PRIMARY KEY, note text); INSERT INTO hc360_standby_ci VALUES (1, 'written on the primary')"
    Assert (Wait-Until { try { (Invoke-Sql $standbyPort 'SELECT note FROM hc360_standby_ci WHERE id = 1') -eq 'written on the primary' } catch { $false } } 30) 'a row written on the primary is read on the standby'
    $env:PGPASSWORD = $superPassword
    # Refused as a standby refuses a write: SQLSTATE 25006, read_only_sql_transaction.
    $write = Invoke-Psql $standbyPort @('-X', '-h', 'localhost', '-p', "$standbyPort", '-U', $superuser, '-d', 'postgres', '-q', '-v', 'VERBOSITY=verbose',
        '-c', "INSERT INTO hc360_standby_ci VALUES (2, 'written on the standby')")
    Assert ($write.ExitCode -ne 0 -and ($write.Errors -join ' ') -match '\b25006\b') 'the standby takes no write'
    $replication = "host=127.0.0.1 port=5432 user=hc360_replicator dbname=replication replication=true"
    Assert ((Test-SignIn "$replication sslmode=require" 'IDENTIFY_SYSTEM' $replicationPassword) -eq 0) 'the replication account streams over TLS'
    Assert ((Test-SignIn "$replication sslmode=disable" 'IDENTIFY_SYSTEM' $replicationPassword) -ne 0) 'not without TLS'
    Assert ((Test-SignIn 'host=127.0.0.1 port=5432 user=hc360_replicator dbname=postgres sslmode=require' 'SELECT 1' $replicationPassword) -ne 0) 'and it opens no database'
    Assert ((Test-SignIn "$replication sslmode=require" 'IDENTIFY_SYSTEM' 'not-the-password-at-all') -ne 0) 'not with another password'

    Write-Host 'Strict replication: Enable-HC360Replication.ps1 -Synchronous, then -Asynchronous'
    $strict = "-Port 5432 -PostgresSuperuser $superuser -DatabaseName postgres"
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' "$strict -Synchronous" $superuserSecret) -eq 0) '-Synchronous runs to the end, the standby streaming'
    Assert ((Invoke-Sql 5432 'SHOW synchronous_standby_names') -eq 'FIRST 1 (hc360_standby)' -and (Invoke-Sql 5432 "SELECT current_setting('hc360.strict_replication', true)") -eq 'on') 'saves wait for the standby, and the hospital database records that they should'
    Assert ((Invoke-Sql 5432 "SET ROLE hc360_lag_ci; SELECT sync_state FROM public.hc360_replication_status() WHERE application_name = 'hc360_standby'") -eq 'sync') 'an account without extra rights, as HC360''s is, sees through the function that the standby confirms saves'
    $null = Invoke-Sql 5432 "INSERT INTO hc360_standby_ci VALUES (10, 'confirmed by the standby')"
    Assert (Wait-Until { try { (Invoke-Sql $standbyPort 'SELECT note FROM hc360_standby_ci WHERE id = 10') -eq 'confirmed by the standby' } catch { $false } } 30) 'a save it confirmed is on the standby'
    Stop-Service -Name $standbyName -Force
    try {
        $waitLog = Join-Path $work 'sync-wait.err.txt'
        $env:PGPASSWORD = $superPassword
        $insert = "INSERT INTO hc360_standby_ci VALUES (11, 'waited for the standby')"
        $waiting = Start-Process -FilePath (Join-Path $bin 'psql.exe') -ArgumentList "-X -h localhost -p 5432 -U $superuser -d postgres -c `"$insert`"" `
            -RedirectStandardError $waitLog -RedirectStandardOutput "$waitLog.out" -PassThru -NoNewWindow
        Assert (Wait-Until { (Invoke-Sql 5432 "SELECT count(*) FROM pg_stat_activity WHERE wait_event = 'SyncRep'") -eq '1' } 30) 'with the standby stopped, a save waits for it'
        Assert ((Invoke-Sql 5432 "SET ROLE hc360_lag_ci; SELECT count(*) FROM public.hc360_replication_status() WHERE sync_state = 'sync'") -eq '0') 'and HC360''s account sees that no standby confirms saves'
        $null = Invoke-Sql 5432 "SELECT pg_cancel_backend(pid) FROM pg_stat_activity WHERE wait_event = 'SyncRep'"
        $null = $waiting.WaitForExit(30000)
        Assert ((Get-Content -LiteralPath $waitLog -Raw) -like '*canceling wait for synchronous replication*') 'cancelled, PostgreSQL says the save is on the primary alone, as HC360 then must'
    }
    finally {
        Start-Service -Name $standbyName
        & (Join-Path $bin 'pg_isready.exe') -h localhost -p $standbyPort -t 60 | Out-Null
    }
    Assert (Wait-Until { (Invoke-Sql 5432 "SELECT count(*) FROM pg_stat_replication WHERE application_name = 'hc360_standby' AND sync_state = 'sync'") -eq '1' } 60) 'back, the standby confirms saves again'
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' "$strict -Asynchronous" $superuserSecret) -eq 0) '-Asynchronous runs to the end'
    Assert ("$(Invoke-Sql 5432 'SHOW synchronous_standby_names')" -eq '' -and (Invoke-Sql 5432 "SELECT current_setting('hc360.strict_replication', true)") -eq 'on') 'saves go on without the standby, and the hospital database still says they should wait, for HC360 to warn'
    if ("$(Invoke-Sql 5432 'SHOW synchronous_standby_names')") {
        # So that the saves made below with the standby stopped do not wait for ever.
        $null = Invoke-Sql 5432 "ALTER SYSTEM SET synchronous_standby_names = ''"
        $null = Invoke-Sql 5432 'SELECT pg_reload_conf()'
    }

    Write-Host 'HC360 against the standby'
    $atStandby = Invoke-Server (New-ServerVariables (Join-Path $work 'hc360-data') $standbyPort)
    Assert ($null -ne $atStandby.ExitCode -and $atStandby.ExitCode -ne 0) "the server stops at start-up (exit code $(if ($null -ne $atStandby.ExitCode) { $atStandby.ExitCode } else { 'none: still running after 2 minutes' }))"
    Assert ($atStandby.Said -like '*read-only warm standby*') 'and says it is a read-only warm standby'
    if ($atStandby.Said -notlike '*read-only warm standby*') { Write-Host $atStandby.Said }

    Write-Host 'Failing over: Invoke-HC360Failover.ps1 on the standby'
    $witness = Join-Path $work 'nas'
    New-Item -ItemType Directory -Force -Path $witness | Out-Null
    $standbyHc360 = Join-Path $work 'hc360-standby-data'
    # HC360 is not running on the old primary here: its port is one nothing listens on.
    $failover = "-Port $standbyPort -PostgresSuperuser $superuser -DataDirectory '$standbyHc360' -SecondaryBackupDir '$witness' -Hc360Port 9"
    Assert ((Invoke-DeployScript 'Invoke-HC360Failover.ps1' "$failover -OldPrimaryIsOff" $superuserSecret) -ne 0) 'it refuses while the old primary still answers, whatever the operator says'
    Assert ((Invoke-Sql $standbyPort 'SELECT pg_is_in_recovery()') -eq 't' -and -not (Test-Path -LiteralPath (Join-Path $witness 'hc360-primary.json'))) 'and changes nothing'
    $oldTimeline = [int] (Invoke-Sql 5432 'SELECT timeline_id FROM pg_control_checkpoint()')
    $systemIdentifier = Invoke-Sql 5432 'SELECT system_identifier FROM pg_control_system()'

    # Tables like HC360's, which Export-HC360LostWork.ps1 reads, and a patient, an audit event and a document the standby has.
    $lostWorkHc360 = Join-Path $work 'hc360-lost-work-data'
    $documents = Join-Path $lostWorkHc360 'files\2026\12'
    New-Item -ItemType Directory -Force -Path $documents | Out-Null
    $patientBefore = '0193a000-0000-7000-8000-0000000000c1'
    $patientAfter = '0193a000-0000-7000-8000-0000000000c2'
    $documentBefore = '0193a000-0000-7000-8000-0000000000d1'
    $documentAfter = '0193a000-0000-7000-8000-0000000000d2'
    $audit = 'INSERT INTO audit.audit_events (occurred_at, category, action, patient_id, user_name, summary) VALUES (clock_timestamp(), ''clinical'''
    $null = Invoke-Sql 5432 (@(
        'CREATE SCHEMA audit; CREATE SCHEMA patients; CREATE SCHEMA platform;',
        'CREATE TABLE patients.patients (id uuid PRIMARY KEY, uhid text NOT NULL, full_name text NOT NULL);',
        'CREATE TABLE audit.audit_events (id bigint GENERATED ALWAYS AS IDENTITY, occurred_at timestamptz NOT NULL, category text NOT NULL, action text NOT NULL, entity_type text, entity_id text, patient_id uuid, user_name text, summary text, hash text, PRIMARY KEY (id, occurred_at));',
        'CREATE TABLE platform.stored_files (id uuid PRIMARY KEY, file_name text NOT NULL, content_type text NOT NULL, size_bytes bigint NOT NULL, storage_path text NOT NULL, category text NOT NULL, patient_id uuid, created_at timestamptz NOT NULL, encryption_key_id text);',
        "INSERT INTO patients.patients VALUES ('$patientBefore', 'UH-CI-1', 'Saved Before');",
        "$audit, 'patient.registered', '$patientBefore', 'ci.nurse', 'Registered before the standby was cut off');",
        "INSERT INTO platform.stored_files VALUES ('$documentBefore', 'before.pdf', 'application/pdf', 6, '2026\12\$($documentBefore.Replace('-', '')).bin', 'document', '$patientBefore', now(), 'k1');") -join ' ')
    [System.IO.File]::WriteAllText((Join-Path $documents "$($documentBefore.Replace('-', '')).bin"), 'before')
    Assert (Wait-Until { try { (Invoke-Sql $standbyPort 'SELECT count(*) FROM platform.stored_files') -eq '1' } catch { $false } } 30) 'the standby has a patient, an audit event and a document the primary saved'

    Write-Host 'The standby is cut off, and the primary saves work it never receives'
    Stop-Service -Name $standbyName -Force
    $null = Invoke-Sql 5432 "UPDATE audit.audit_events SET hash = 'sealed after the cut' WHERE summary = 'Registered before the standby was cut off'"
    $null = Invoke-Sql 5432 "BEGIN; INSERT INTO patients.patients VALUES ('$patientAfter', 'UH-CI-2', 'Saved After'); SAVEPOINT s; $audit, 'patient.registered', '$patientAfter', 'ci.nurse', 'Registered while the standby was cut off'); RELEASE SAVEPOINT s; COMMIT;"
    $null = Invoke-Sql 5432 "BEGIN; INSERT INTO platform.stored_files VALUES ('$documentAfter', 'after.pdf', 'application/pdf', 5, '2026\12\$($documentAfter.Replace('-', '')).bin', 'document', '$patientAfter', now(), 'k1'); $audit, 'document.uploaded', '$patientAfter', 'ci.doctor', 'Uploaded a document while the standby was cut off'); COMMIT;"
    [System.IO.File]::WriteAllText((Join-Path $documents "$($documentAfter.Replace('-', '')).bin"), 'after')
    $null = Invoke-Sql 5432 "BEGIN; $audit, 'patient.registered', '$patientAfter', 'ci.nurse', 'Rolled back'); ROLLBACK;"
    $null = Invoke-Sql 5432 "UPDATE hc360_standby_ci SET note = 'changed while the standby was cut off' WHERE id = 1"

    Stop-Service -Name $primary.Name -Force
    try {
        Start-Service -Name $standbyName
        & (Join-Path $bin 'pg_isready.exe') -h localhost -p $standbyPort -t 60 | Out-Null
        # As a standby set up again from a strict primary has it: pg_basebackup copies postgresql.auto.conf.
        $null = Invoke-Sql $standbyPort "ALTER SYSTEM SET synchronous_standby_names = 'FIRST 1 (hc360_standby)'"
        $null = Invoke-Sql $standbyPort 'SELECT pg_reload_conf()'
        Assert ((Invoke-DeployScript 'Invoke-HC360Failover.ps1' $failover $superuserSecret) -ne 0) 'with the old primary silent, it still refuses until the operator says it is off or off the network'
        Assert ((Invoke-Sql $standbyPort 'SELECT pg_is_in_recovery()') -eq 't') 'and changes nothing'
        Assert ((Invoke-DeployScript 'Invoke-HC360Failover.ps1' "$failover -OldPrimaryIsOff" $superuserSecret) -eq 0) 'with the old primary stopped and -OldPrimaryIsOff, it promotes the standby'
        $waitsFor = "$(Invoke-Sql $standbyPort 'SHOW synchronous_standby_names')"
        Assert ($waitsFor -eq '') "and saves there wait for no standby, though it was copied from a strict primary (found: '$waitsFor')"
        if ($waitsFor) {
            # So that the checks after it do not wait for ever.
            $null = Invoke-Sql $standbyPort "ALTER SYSTEM SET synchronous_standby_names = ''"
            $null = Invoke-Sql $standbyPort 'SELECT pg_reload_conf()'
        }

        Write-Host 'Export-HC360LostWork.ps1 on the old primary''s data folder'
        $lostWork = Join-Path $work 'lost-work'
        $export = "-Port $standbyPort -PostgresSuperuser $superuser -OldDataDirectory '$($primary.DataDirectory)' -DatabaseName postgres -DataDirectory '$lostWorkHc360' -OutputDirectory '$lostWork'"
        Assert ((Invoke-DeployScript 'Export-HC360LostWork.ps1' $export $superuserSecret) -eq 0) 'it runs to the end'
        $saves = @(Import-Csv -LiteralPath (Join-Path $lostWork 'lost-work.csv') -Encoding UTF8)
        Assert ((@($saves | ForEach-Object { $_.summary }) -join '; ') -ceq 'Registered while the standby was cut off; Uploaded a document while the standby was cut off') "it lists the two saves made while the standby was cut off, oldest first; not the event saved before and sealed after, nor the one rolled back (found: $(@($saves | ForEach-Object { $_.summary }) -join '; '))"
        Assert ($saves.Count -gt 0 -and $saves[0].uhid -ceq 'UH-CI-2' -and $saves[0].patient -ceq 'Saved After' -and $saves[0].user -ceq 'ci.nurse') 'with the patient, by UHID and name, and who saved it'
        $transactions = @(Import-Csv -LiteralPath (Join-Path $lostWork 'transactions.csv') -Encoding UTF8)
        $withRows = @($transactions | Where-Object { $_.rows_left })
        Assert ($withRows.Count -eq 4) "four transactions left rows: the sealing, the registration, the document and the note (found $($withRows.Count) of $($transactions.Count))"
        Assert (@($withRows | Where-Object { $_.rows_left -ceq 'audit.audit_events 1; patients.patients 1' -and $_.savepoints }).Count -eq 1) 'the registration among them, with the savepoint its audit event was saved in'
        $note = @(Import-Csv -LiteralPath (Join-Path $lostWork 'rows\public.hc360_standby_ci.csv') -Encoding UTF8)
        Assert ($note.Count -eq 1 -and $note[0].note -ceq 'changed while the standby was cut off') 'the row changed while the standby was cut off is in rows\, whole'
        $listed = @(Import-Csv -LiteralPath (Join-Path $lostWork 'documents.csv') -Encoding UTF8)
        $copy = Join-Path $lostWork "documents\2026\12\$($documentAfter.Replace('-', '')).bin"
        Assert ($listed.Count -eq 1 -and $listed[0].file_name -ceq 'after.pdf' -and (Test-Path -LiteralPath $copy) -and [System.IO.File]::ReadAllText($copy) -ceq 'after') 'the document saved while the standby was cut off is copied; not the one it had'
        $listAcl = Get-Acl -LiteralPath $lostWork
        $listReaders = @($listAcl.Access | ForEach-Object { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
        Assert ($listAcl.AreAccessRulesProtected -and -not @($listReaders | Where-Object { $_ -notin @('S-1-5-18', 'S-1-5-32-544') })) "the list is open to SYSTEM and Administrators alone (found: $($listReaders -join ', '))"
        Assert (-not (Test-Path -LiteralPath (Join-Path $primary.DataDirectory 'standby.signal')) -and -not (Get-Service -Name 'hc360-lost-work' -ErrorAction SilentlyContinue)) 'the old data folder is left as it was, and the service that read it is gone'
    }
    finally {
        if (Get-Service -Name 'hc360-lost-work' -ErrorAction SilentlyContinue) {
            Stop-Service -Name 'hc360-lost-work' -Force -ErrorAction SilentlyContinue
            & (Join-Path $bin 'pg_ctl.exe') unregister -N 'hc360-lost-work' | Out-Null
        }
        # The runner's PostgreSQL is a primary: it must not start as a standby whatever failed.
        Remove-Item -LiteralPath (Join-Path $primary.DataDirectory 'standby.signal') -Force -ErrorAction SilentlyContinue
        Start-Service -Name $primary.Name
        & (Join-Path $bin 'pg_isready.exe') -h localhost -p 5432 -t 60 | Out-Null
    }
    Assert ((Invoke-Sql $standbyPort 'SELECT pg_is_in_recovery()') -eq 'f') 'the standby is a primary now'
    $record = Get-Content -LiteralPath (Join-Path $witness 'hc360-primary.json') -Raw | ConvertFrom-Json
    Assert ("$($record.systemIdentifier)" -eq $systemIdentifier -and [int] $record.timeline -gt $oldTimeline -and "$($record.primary)" -eq $env:COMPUTERNAME) "it records, beside the backups' second copy, the cluster, its new timeline and this machine (timeline $($record.timeline))"
    Assert ((Get-Content -LiteralPath (Join-Path $standbyHc360 'config\hc360-primary.json') -Raw) -eq (Get-Content -LiteralPath (Join-Path $witness 'hc360-primary.json') -Raw)) 'and the same in HC360''s data folder on the promoted server'

    Write-Host 'HC360 against the old primary, which the standby replaced'
    $oldPrimary = New-ServerVariables (Join-Path $work 'hc360-old-primary-data') 5432
    $oldPrimary['HC360_HealthCare360__Backup__SecondaryDirectory'] = $witness
    $atOldPrimary = Invoke-Server $oldPrimary
    Assert ($null -ne $atOldPrimary.ExitCode -and $atOldPrimary.ExitCode -ne 0) "the server stops at start-up (exit code $(if ($null -ne $atOldPrimary.ExitCode) { $atOldPrimary.ExitCode } else { 'none: still running after 2 minutes' }))"
    Assert ($atOldPrimary.Said -like '*replaced by a promoted standby*') 'and says its database was replaced by the promoted standby, so two servers never take patient data at once'
    if ($atOldPrimary.Said -notlike '*replaced by a promoted standby*') { Write-Host $atOldPrimary.Said }

    $null = Invoke-Sql $standbyPort "INSERT INTO hc360_standby_ci VALUES (2, 'written after the failover')"
    Assert ((Invoke-Sql $standbyPort 'SELECT note FROM hc360_standby_ci WHERE id = 2') -eq 'written after the failover') 'the promoted standby takes writes'
    Assert (-not (Test-StandbyDatabase $standbyData)) 'Install-HC360Server.ps1 no longer sees a standby there'
    Assert (Wait-Until { (Invoke-Sql 5432 "SELECT active FROM pg_replication_slots WHERE slot_name = 'hc360_standby'") -eq 'f' } 30) 'the old primary''s slot is no longer in use'

    Write-Host 'Enable-HC360Replication.ps1 -Remove on the primary'
    Stop-Service -Name $standbyName -Force
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' "-StandbyAddress 127.0.0.1 -ListenAddress 127.0.0.1 -Port 5432 -PostgresSuperuser $superuser -DatabaseName postgres -Remove" $superuserSecret) -eq 0) 'it runs to the end'
    Assert ("$(Invoke-Sql 5432 'SHOW synchronous_standby_names')" -eq '' -and "$(Invoke-Sql 5432 "SELECT coalesce(current_setting('hc360.strict_replication', true), '')")" -eq '') 'strict replication goes with the standby'
    Assert ((Invoke-Sql 5432 "SELECT to_regprocedure('public.hc360_replication_status()') IS NULL") -eq 't') 'the function that showed the standby''s lag is gone'
    Assert ((Invoke-Sql 5432 "SELECT count(*) FROM pg_replication_slots WHERE slot_name = 'hc360_standby'") -eq '0') 'the slot is gone'
    Assert ((Invoke-Sql 5432 "SELECT count(*) FROM pg_roles WHERE rolname = 'hc360_replicator'") -eq '0') 'the replication account is gone'
    Assert ((@(Invoke-Sql 5432 $replicationRules) -join '; ') -eq $baseBackupRules) 'pg_hba.conf takes no replication from the standby, and still the base backup account''s'
    Assert (-not (Get-NetFirewallRule -Group 'HyFib HealthCare360 replication' -ErrorAction SilentlyContinue)) 'the firewall rule is gone'
    Assert ((Invoke-Sql 5432 'SHOW listen_addresses') -eq 'localhost' -and (Invoke-Sql 5432 'SHOW ssl') -eq 'off') 'PostgreSQL listens on localhost only again, without TLS'
    Assert ((Invoke-Sql 5432 'SHOW archive_mode') -eq 'on') 'and still archives the WAL, which needs no standby'

    Write-Host 'Enable-HC360Replication.ps1 -NoWalArchive, then -WalArchive with no standby (SRS REL-02)'
    $noArchive = "-Port 5432 -PostgresSuperuser $superuser -NoWalArchive"
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' $noArchive $superuserSecret) -eq 0) '-NoWalArchive runs to the end'
    Assert ((Invoke-Sql 5432 'SHOW archive_mode') -eq 'off') 'PostgreSQL archives no more'
    Assert ((Invoke-Sql 5432 "SELECT count(*) FROM pg_hba_file_rules WHERE 'replication' = ANY (database)") -eq '0' -and (Invoke-Sql 5432 "SELECT count(*) FROM pg_roles WHERE rolname = 'hc360_basebackup'") -eq '0' -and (Invoke-Sql 5432 "SELECT count(*) FROM pg_ident_file_mappings WHERE map_name = 'hc360_basebackup'") -eq '0') 'and the base backup account, its rules and its mapping are gone'
    $archiveAlone = Join-Path $work 'wal-archive-alone'
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' "-WalArchive -WalArchiveDirectory '$archiveAlone' -Port 5432 -PostgresSuperuser $superuser -HC360ServiceAccount '$runner'" $superuserSecret) -eq 0) '-WalArchive with no standby runs to the end'
    Assert ((Invoke-Sql 5432 'SHOW archive_mode') -eq 'on' -and @(Get-ChildItem -LiteralPath $archiveAlone -File | Where-Object { $_.Name -match '^[0-9A-F]{24}$' }).Count -ge 1) 'PostgreSQL archives the WAL to the folder'
    Assert ((@(Invoke-Sql 5432 $replicationRules) -join '; ') -eq $baseBackupRules) 'pg_hba.conf takes the base backup account alone, from this machine'
    Assert ((Invoke-Sql 5432 "SELECT count(*) FROM pg_roles WHERE rolname = 'hc360_replicator'") -eq '0' -and (Invoke-Sql 5432 "SELECT count(*) FROM pg_replication_slots WHERE slot_name LIKE 'hc360%'") -eq '0' -and -not (Get-NetFirewallRule -Group 'HyFib HealthCare360 replication' -ErrorAction SilentlyContinue)) 'and nothing of a standby: no replication account, slot or firewall rule'
    Assert ((Invoke-Sql 5432 'SHOW listen_addresses') -eq 'localhost' -and (Invoke-Sql 5432 'SHOW ssl') -eq 'off') 'PostgreSQL still listens on localhost only, without TLS'
    Assert ((Test-SignIn 'host=localhost port=5432 user=hc360_basebackup dbname=replication replication=true' 'IDENTIFY_SYSTEM' '') -eq 0) 'HC360''s base backups sign in as before'
    $folderAcl = Get-Acl -LiteralPath $archiveAlone
    $folderReaders = @($folderAcl.Access | ForEach-Object { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique)
    $runnerSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    Assert ($folderAcl.AreAccessRulesProtected -and -not @($folderReaders | Where-Object { $_ -notin @('S-1-5-18', 'S-1-5-32-544', $serviceSid, $runnerSid) })) "the archive folder opens to SYSTEM, Administrators, PostgreSQL's account and HC360's alone (found: $($folderReaders -join ', '))"
    Assert ((Invoke-DeployScript 'Enable-HC360Replication.ps1' $noArchive $superuserSecret) -eq 0 -and (Invoke-Sql 5432 'SHOW archive_mode') -eq 'off') '-NoWalArchive turns it off again'
}
catch {
    $script:stopped = $true
    throw
}
finally {
    # The clean-up removes the standby's folder, and its log with it: when a check failed, what both wrote is shown first.
    if ($script:failures -or $script:stopped) {
        foreach ($logPort in 5432, $standbyPort) {
            Write-Host "What PostgreSQL on port $logPort wrote while the test ran:"
            Get-ServerLog $logPort | ForEach-Object { Write-Host $_ }
        }
    }
    # Whatever failed, the runner's PostgreSQL is left as it was, and the standby removed.
    if (Get-Service -Name $standbyName -ErrorAction SilentlyContinue) {
        Stop-Service -Name $standbyName -Force -ErrorAction SilentlyContinue
        & (Join-Path $bin 'pg_ctl.exe') unregister -N $standbyName | Out-Null
    }
    Get-NetFirewallRule -Group 'HyFib HealthCare360 replication' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    # pg_hba.conf first: each new connection reads it on Windows, so the statements below can sign in again.
    [System.IO.File]::WriteAllBytes($primary.HbaFile, $hbaBefore)
    if ($null -ne $identBefore) { [System.IO.File]::WriteAllBytes($primary.IdentFile, $identBefore) }
    try {
        # No save, the clean-up's own first, may wait for a standby that is gone.
        $null = Invoke-Sql 5432 'ALTER SYSTEM RESET synchronous_standby_names'
        $null = Invoke-Sql 5432 'SELECT pg_reload_conf()'
        $null = Invoke-Sql 5432 "SELECT pg_drop_replication_slot(slot_name) FROM pg_replication_slots WHERE slot_name = 'hc360_standby' AND NOT active"
        $null = Invoke-Sql 5432 'DROP TABLE IF EXISTS hc360_standby_ci'
        $null = Invoke-Sql 5432 'DROP SCHEMA IF EXISTS audit, patients, platform CASCADE'
        $null = Invoke-Sql 5432 'DROP ROLE IF EXISTS hc360_replicator'
        $null = Invoke-Sql 5432 'DROP ROLE IF EXISTS hc360_basebackup'
        $null = Invoke-Sql 5432 'DROP FUNCTION IF EXISTS public.hc360_replication_status()'
        $null = Invoke-Sql 5432 'DROP ROLE IF EXISTS hc360_lag_ci'
        $null = Invoke-Sql 5432 'ALTER DATABASE postgres RESET hc360.strict_replication'
        foreach ($setting in 'listen_addresses', 'ssl', 'ssl_cert_file', 'ssl_key_file', 'archive_mode', 'archive_command', 'archive_timeout', 'max_slot_wal_keep_size', 'synchronous_commit') {
            $null = Invoke-Sql 5432 "ALTER SYSTEM RESET $setting"
        }
    }
    catch { Write-Warning "The runner's PostgreSQL could not be put back as it was: $($_.Exception.Message)" }
    try { Restart-Primary } catch { Write-Warning $_.Exception.Message }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
