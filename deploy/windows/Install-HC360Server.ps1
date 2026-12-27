#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs (or upgrades) the HyFib HealthCare360 Server Node on the hospital's dedicated server machine, on a network
    cable or on WiFi.

.DESCRIPTION
    - Copies the published server to Program Files (the data folder is kept across upgrades).
    - Creates the PostgreSQL database and its two accounts (optional, -CreateDatabase): hc360_owner, which owns the schema and
      applies the database updates, and hc360_app, the least-privilege account the server works as, which reads and writes
      rows but cannot change a table or the audit trail's triggers (hc360-database-roles.sql). On a database installed
      before the split, which hc360_app owns, -CreateDatabase hands it to hc360_owner as it is.
    - Creates hc360_restore, the account the weekly test restores of the backups sign in as, which may create databases
      and read PostgreSQL's settings and nothing else, and writes its connection (ConnectionStrings:BackupRestoreTest),
      protected: with -CreateDatabase, or on an upgrade given -PostgresSuperuserPassword, where PostgreSQL is on this
      machine. Once made, its setting and password are kept on every run.
    - Has the service sign in to PostgreSQL with its Windows account (SSPI), so the settings file holds no database
      password (-DatabaseSignIn Windows, the default). The switch is made once the server has started as it was, and is
      undone if the server then cannot reach the database. Needs PostgreSQL on this machine; -DatabaseSignIn Password
      goes back to a password.
    - Writes the site configuration (%ProgramData%\HyFib\HealthCare360\config\hc360.settings.json), readable only by
      SYSTEM, Administrators and the service's own virtual account, with the database password protected by DPAPI for
      this machine (SRS SEC-07). Every setting already in the file is kept, including those added by hand. Of the
      installer's own, one the file has changes only when its parameter is given again (-HttpsPort, -PortalHttpsPort,
      -FacilityCode, -FacilityName, -SecondaryBackupDir, -CreateDatabase); pg_dump follows the newest PostgreSQL found.
    - Refuses to finish an install whose settings end up with no HealthCare360:Backup:SecondaryDirectory (-SecondaryBackupDir,
      a NAS share or a USB disk): with none, every backup stays on the server's own disk and is lost with it. A re-run or
      upgrade whose settings already have one needs no parameter. -NoSecondaryBackup acknowledges the risk and goes ahead
      with a prominent warning and an Application event log entry (System health reports it as critical on a live server). The second copy
      must be a full path on another disk or a share, not on this server's own disk; a training or test server (SeedDemoData) needs none.
    - With -SyncedBackupDir in place of -SecondaryBackupDir, the second copy is a folder the OneDrive client syncs on this server
      (SRS BKS-01): on this server's own disk, outside HC360's data folder, with a staging folder on its drive (-BackupStagingDir,
      by default backup-staging in the data folder) that HC360 writes each file in before it moves it into the synced folder.
      The installer gives the service account Modify on both, and the OneDrive account (-OneDriveAccount, by default the
      synced folder's owner) Modify on the staging folder, as a file moved in keeps the rights it had there and the
      OneDrive client must read it to upload it. OneDrive must stay signed in on this server (a locked session, never signed out).
    - Registers the "HC360Server" Windows service (virtual account NT SERVICE\HC360Server, delayed auto-start,
      automatic restart on failure) and its Event Log source.
    - Has Windows restart this machine's PostgreSQL service when its process fails, and registers the "HC360 database
      watchdog" scheduled task, which starts PostgreSQL again as SYSTEM, within a minute, when the database itself
      crashed or was killed: PostgreSQL's service reports a clean stop then, so Windows would leave it stopped (SRS
      DED-01). A stop by a person or a script is left alone.
    - Opens HTTPS for the staff app (7360) and for the patient portal, which has an address of its own (7361), and mDNS
      (UDP 5353) in Windows Firewall for Private/Domain networks only. Serial analysers reach the server through their
      lab agent on 7360. With -LabPorts it also opens the ports network analysers connect
      to (Lab setup > Analysers > Connection), limited to -LabAnalyserAddresses when given.
    - Tunes the machine for an always-on server: no sleep, hibernation, disk spin-down or WiFi power saving, on mains
      and on the UPS's battery in a power cut (what Windows does at critical battery is left as it is, so the server
      can still shut down cleanly), its network cards, cable and WiFi, never powered down (from the next restart of
      Windows, so that a remote session over them does not drop), and Windows Update's active hours set to
      -UpdateActiveHoursStart..-UpdateActiveHoursEnd (default 06:00-23:00), so updates do not restart the server during
      clinical hours (SRS DED-15).
    - With -HospitalCaFile, installs the hospital CA exported on another Server Node ("certificates export-ca"), so
      workstations that pinned it trust this server too (a warm standby, or replacement hardware).
    - Offers the release's HC360 Desktop package to the enrolled workstations, which then update themselves from the
      server (SRS DED-18): HC360-Desktop-<version>-win-x64.zip, with its .manifest.json and .manifest.sig, from beside
      the server package (the folder it was extracted to, or the one above), or from -DesktopPackage. The server takes
      it in only when HyFib signed it (desktop publish); otherwise workstations are upgraded with Install-HC360Desktop.ps1.
    - Registers the "HC360 certificate probe" scheduled task, which checks every day, as SYSTEM, the certificate the
      staff address serves, as HC360 Desktop and the lab agents check it, against the CA fingerprint printed at the end,
      and writes what needs attention to the Application event log (SRS DED-04). It runs it once and shows what it found.
      A standby has none until a failover.
    - Starts the service, waits until it is healthy and prints the CA fingerprint staff will verify on workstations.
      With -NoStart the service is left stopped, and does not start with Windows, for a node of several servers whose
      settings (its role, the shared folder, the database) must be in place before it first starts: running the installer
      again without -NoStart then starts it, has it start with Windows, and changes the database sign-in if it must
      (docs/deployment/DEPLOYMENT.md, section 10).
    - With -RolloutProfile (and -CreateDatabase), a hospital database made in this run starts with only the feature
      switches the rollout profile lists on, every other one off (rollout\<site>\wave-<N>.json in the release's deploy
      folder; docs/deployment/MODULE-ROLLOUT-PLAN.md, section 3.5). This version checks the profile before anything
      changes, and the server applies it once it is ready, before the service changes how it signs in to the database;
      each switch it changes is audited (feature.changed). A database that was there already (an upgrade, a training or
      a test server) keeps its switches as they are: Hospital setup > Features changes them.

    With -Standby it installs HC360 on a warm standby Server Node (SRS DED-20), whose PostgreSQL New-HC360Standby.ps1 made
    a read-only copy of the primary's: everything above, but the service is registered disabled and never started, so
    HC360 never runs against the standby, and the database is left as it is (no -CreateDatabase, no change of its
    sign-in). Upgrade the standby the same way, with -Standby, whenever the primary is upgraded. Without -Standby, the
    installer stops when this machine's PostgreSQL is a standby, and, on a standby that was promoted, until the data
    encryption keys are put back from the latest backup ("backup restore"): HC360 would otherwise make a new key that
    cannot read the hospital's data. docs/deployment/DEPLOYMENT.md, "Failing over to the standby".

.EXAMPLE
    .\Install-HC360Server.ps1 -CreateDatabase -SecondaryBackupDir '\\NAS\HC360-Backups' -PostgresSuperuserPassword (Read-Host -AsSecureString "postgres password")

.EXAMPLE
    # A new hospital whose database starts with the first wave's switches only (docs/deployment/MODULE-ROLLOUT-PLAN.md)
    .\Install-HC360Server.ps1 -CreateDatabase -RolloutProfile .\rollout\nana-theni\wave-0.json -SecondaryBackupDir '\\NAS\HC360-Backups'

.EXAMPLE
    # The backups' second copy in the hospital's OneDrive, which the lab PC syncs and witnesses (docs/deployment/DEPLOYMENT.md, section 8)
    .\Install-HC360Server.ps1 -SyncedBackupDir 'C:\Users\hc360backup\OneDrive - Nana Hospitals\HC360-Backups'

.EXAMPLE
    # Upgrade in place (keeps configuration, database and data)
    .\Install-HC360Server.ps1 -PackagePath ..\server

.EXAMPLE
    # On a warm standby, after New-HC360Standby.ps1
    .\Install-HC360Server.ps1 -Standby -HospitalCaFile E:\hc360-hospital-ca.pfx -SecondaryBackupDir '\\NAS\HC360-Backups'
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string] $PackagePath = (Join-Path $PSScriptRoot '..\server'),
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server'),
    [string] $DataDir = (Join-Path $env:ProgramData 'HyFib\HealthCare360'),
    [int] $HttpsPort = 7360,
    [int] $PortalHttpsPort = 7361,
    [string] $FacilityCode = 'NH',
    [string] $FacilityName = 'Nana Hospitals',
    [switch] $CreateDatabase,
    [string] $PostgresHost = 'localhost',
    [int] $PostgresPort = 5432,
    [string] $PostgresSuperuser = 'postgres',
    [securestring] $PostgresSuperuserPassword,
    [string] $DatabaseName = 'hc360',
    [string] $SecondaryBackupDir,
    # Acknowledges that no second copy of the backups is kept: they stay on the server's own disk, and are lost with it.
    [switch] $NoSecondaryBackup,
    # The backups' second copy in a folder the OneDrive client syncs on this server, in place of -SecondaryBackupDir (SRS BKS-01).
    [string] $SyncedBackupDir,
    # Where HC360 writes each file bound for -SyncedBackupDir before moving it in: on its drive, outside it. By default
    # backup-staging in the data folder.
    [string] $BackupStagingDir,
    # The Windows account whose OneDrive syncs -SyncedBackupDir: by default the folder's owner.
    [string] $OneDriveAccount,
    [switch] $SkipPowerTuning,
    # The hours (0-23) Windows Update must not restart the server in, at most 18 apart as Windows allows. Restarts for
    # updates then happen overnight, from -UpdateActiveHoursEnd to -UpdateActiveHoursStart.
    [ValidateRange(0, 23)] [int] $UpdateActiveHoursStart = 6,
    [ValidateRange(0, 23)] [int] $UpdateActiveHoursEnd = 23,
    [switch] $SkipFirewall,
    # Ports network (TCP) analysers connect to, as set in Lab setup > Analysers > Connection, e.g. 5100,5200.
    [int[]] $LabPorts,
    # The analysers' fixed IP addresses, so only they can reach those ports.
    [string[]] $LabAnalyserAddresses,
    # How the service signs in to PostgreSQL: with its Windows account (no password anywhere), or with a password.
    [ValidateSet('Windows', 'Password')] [string] $DatabaseSignIn = 'Windows',
    # A warm standby Server Node: HC360 is installed with its service disabled, and never started.
    [switch] $Standby,
    # Installs HC360 and leaves its service stopped, not starting with Windows, until the installer runs again without it
    # once the node's settings are in place (several servers).
    [switch] $NoStart,
    # The hospital CA exported on the primary (or the old server) with "certificates export-ca", and its password.
    [string] $HospitalCaFile,
    [securestring] $HospitalCaPassword,
    # The HC360 Desktop package to offer to workstations, when it is not beside the server package.
    [string] $DesktopPackage,
    # A rollout profile (rollout\<site>\wave-<N>.json): a database made in this run (-CreateDatabase) starts with only the
    # feature switches it lists on. A database that was there already keeps its switches.
    [string] $RolloutProfile
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ServiceName = 'HC360Server'
$ServiceAccount = "NT SERVICE\$ServiceName"
$ExeName = 'HyFib.HealthCare360.Server.exe'
$EventSource = 'HyFib HealthCare360'

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

function New-RandomSecret([int] $Bytes = 24) {
    $buffer = New-Object byte[] $Bytes
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($buffer)
    # URL-safe, no quotes or semicolons (safe inside a connection string)
    return [Convert]::ToBase64String($buffer).TrimEnd('=').Replace('+', 'A').Replace('/', 'B')
}

# Local health probe: "live" when the server is up, "ready" when it also reaches the database. The certificate is issued
# by the hospital's private CA, which this machine does not have to trust, so validation is skipped for this one
# localhost request only. PowerShell 7 skips it itself. Windows PowerShell 5.1 cannot skip it with a script block: .NET
# Framework runs the certificate check on a thread with no PowerShell runspace, so every such request failed ("There is
# no Runspace available to run scripts in this thread"), with TLS 1.2 as with TLS 1.3. The installer then waited 3
# minutes for a server that was up, and left the database sign-in on its password (the install test,
# tests/deploy/Test-BundleInstall.ps1). In 5.1 curl.exe asks, part of Windows since 2018 and of every Windows this
# installer runs on.
function Test-ServerHealth([int] $Port, [string] $Probe = 'live') {
    $uri = "https://localhost:$Port/health/$Probe"
    if ($PSVersionTable.PSVersion.Major -ge 6) {
        try { return (Invoke-WebRequest -Uri $uri -SkipCertificateCheck -TimeoutSec 5).StatusCode -eq 200 }
        catch { return $false }
    }
    $curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $curl) { return $false }
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { return ("$(& $curl.Source -sk --ssl-no-revoke --max-time 5 -o NUL -w '%{http_code}' $uri 2>$null)".Trim() -eq '200') }
    catch { return $false }
    finally { $ErrorActionPreference = $preference }
}

function Find-PostgresBin {
    $candidates = Get-ChildItem -Path (Join-Path $env:ProgramFiles 'PostgreSQL') -Directory -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.Name -replace '\D', '') } -Descending |
        ForEach-Object { Join-Path $_.FullName 'bin' }
    foreach ($bin in $candidates) {
        if (Test-Path (Join-Path $bin 'psql.exe')) { return $bin }
    }
    return $null
}

# Waits up to 3 minutes for the server to be up and to reach the database.
function Wait-ServerReady([int] $Port) {
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 3
        if (Test-ServerHealth -Port $Port -Probe 'ready') { return $true }
        Write-Host '    waiting for the server to start...'
    }
    return $false
}

function Stop-HC360Service {
    $service = Get-Service -Name $ServiceName
    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
}

# Has Windows restart the service $Name when its process ends unexpectedly, or it stops with an error: after 5 seconds,
# 15 seconds, then every minute, counting again after a day without a failure (SRS DED-01). Install-PostgreSQL.ps1 has
# the same function.
function Set-RestartOnFailure([string] $Name) {
    sc.exe failure $Name reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
    if ($LASTEXITCODE -eq 0) { sc.exe failureflag $Name 1 | Out-Null }
    if ($LASTEXITCODE -ne 0) { Write-Warning "Windows did not take the restart-on-failure settings of the service $Name (sc.exe exit code $LASTEXITCODE)." }
}

# The triggers of the database watchdog task: every minute from now for as long as Windows runs, and at each start-up.
function New-EveryMinuteTriggers {
    return @((New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 1)), (New-ScheduledTaskTrigger -AtStartup))
}

# SHA-256 of a certificate file in upper-case hex: for the hospital CA, the fingerprint staff compare on HC360 Desktop.
function Get-CertificateFingerprint([string] $Path) {
    $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $Path
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return -join ($sha.ComputeHash($certificate.RawData) | ForEach-Object { $_.ToString('X2') }) }
    finally { $sha.Dispose(); $certificate.Dispose() }
}

# The daily certificate probe (SRS DED-04, docs/deployment/CA-ROLLOVER.md): HC360's own program, run as SYSTEM, checks
# $Address as HC360 Desktop and the lab agents check it, against the hospital CA fingerprint they pinned, and writes what
# needs attention to the Application event log. It needs no database, so it tells while HC360 is down too. Returns the
# fingerprint the task checked for before, or $null when there was no such task.
function Register-CertificateProbe([string] $Exe, [string] $Address, [string] $Fingerprint, [string] $At,
    [string] $TaskName = 'HC360 certificate probe', [string] $TaskPath = '\HyFib\') {
    $before = Get-CertificateProbePin $TaskName $TaskPath
    $action = New-ScheduledTaskAction -Execute $Exe -Argument "certificates probe $Address --ca-fingerprint $Fingerprint --event-log"
    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    # -StartWhenAvailable: on a day the server was off at that time, it checks once the server starts. The first run is
    # the next $At to come: one already past today would count as missed, and run at once beside the run this installer
    # starts itself.
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
    $first = [datetime]::Today.Add([timespan]::Parse($At))
    if ($first -le (Get-Date)) { $first = $first.AddDays(1) }
    Register-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Action $action -Trigger (New-ScheduledTaskTrigger -Daily -At $first) `
        -Principal $principal -Settings $settings -Force `
        -Description 'Checks the certificate HyFib HealthCare360 serves as its workstations and lab agents check it, and writes what needs attention to the Application event log (SRS DED-04).' | Out-Null
    return $before
}

# The hospital CA fingerprint the certificate probe task checks for, or $null when there is no such task.
function Get-CertificateProbePin([string] $TaskName = 'HC360 certificate probe', [string] $TaskPath = '\HyFib\') {
    $task = Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -ErrorAction SilentlyContinue
    if (-not $task) { return $null }
    foreach ($action in @($task.Actions)) {
        if ("$($action.Arguments)" -match "--ca-fingerprint\s+['""]?([0-9A-Fa-f]{64})\b") { return $Matches[1].ToUpperInvariant() }
    }
    return $null
}

# Runs the certificate probe task now, as Task Scheduler runs it every day, and returns its result once it has ended: the
# probe's exit code (0 nothing to do, 1 a certificate to plan for, 2 act now), another code when the task could not run the
# probe, or $null when it did not end within $Seconds.
function Invoke-CertificateProbeTask([string] $TaskName = 'HC360 certificate probe', [string] $TaskPath = '\HyFib\', [int] $Seconds = 120) {
    $now = Get-Date
    # A run already under way (the day's, or one Task Scheduler caught up) ends first: Task Scheduler starts no second one
    # beside it (-MultipleInstances IgnoreNew), so this run would never come.
    while ("$((Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath).State)" -eq 'Running' -and (Get-Date) -lt $now.AddSeconds($Seconds)) {
        Start-Sleep -Seconds 2
    }
    # The run is told by what Task Scheduler reports changing, not by comparing its clock with this one: Windows
    # PowerShell and PowerShell 7 read its times differently.
    $before = Get-ScheduledTaskInfo -TaskName $TaskName -TaskPath $TaskPath
    Start-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath
    do {
        Start-Sleep -Seconds 2
        $info = Get-ScheduledTaskInfo -TaskName $TaskName -TaskPath $TaskPath
        $state = "$((Get-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath).State)"
        $ran = "$($info.LastRunTime)" -ne "$($before.LastRunTime)" -or $info.LastTaskResult -ne $before.LastTaskResult
        # 267009 (0x41301): Task Scheduler's "still running".
        if ($ran -and $state -ne 'Running' -and $info.LastTaskResult -ne 267009) { return $info.LastTaskResult }
    } while ((Get-Date) -lt $now.AddSeconds($Seconds))
    return $null
}

# The newest HC360 Desktop package of a release beside the server package (SRS DED-18): in the folder the server package
# was extracted to, or the one above it, where the release's files were downloaded. Null when there is none. Whether it
# is signed is for the server to check (desktop publish).
# Why Windows would not take these active hours, or $null. Windows allows at most 18 of them, and they may run past
# midnight (22 to 6).
function Get-ActiveHoursProblem([int] $Start, [int] $End) {
    $span = ($End - $Start + 24) % 24
    if ($span -eq 0) { return "-UpdateActiveHoursStart and -UpdateActiveHoursEnd are both $Start`: give the hours Windows Update must not restart the server in." }
    if ($span -gt 18) { return "Windows allows at most 18 active hours, and $Start to $End is $span. Leave the server a quieter time for updates." }
    return $null
}

# Windows Update's active hours, set by policy (which the Settings app cannot undo) and as the machine's own setting
# (for editions that ignore the policy). The keys are parameters for the tests.
function Set-UpdateActiveHours([int] $Start, [int] $End,
    [string] $PolicyKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate',
    [string] $SettingsKey = 'HKLM:\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings') {
    foreach ($key in $PolicyKey, $SettingsKey) {
        if (-not (Test-Path -LiteralPath $key)) { New-Item -Path $key -Force | Out-Null }
    }
    Set-ItemProperty -LiteralPath $PolicyKey -Name SetActiveHours -Value 1 -Type DWord
    Set-ItemProperty -LiteralPath $PolicyKey -Name ActiveHoursStart -Value $Start -Type DWord
    Set-ItemProperty -LiteralPath $PolicyKey -Name ActiveHoursEnd -Value $End -Type DWord
    Set-ItemProperty -LiteralPath $SettingsKey -Name ActiveHoursStart -Value $Start -Type DWord
    Set-ItemProperty -LiteralPath $SettingsKey -Name ActiveHoursEnd -Value $End -Type DWord
}

# Keeps the machine awake, its disk spinning and its WiFi adapter at full power, on mains (AC) and on battery (DC): in a
# power cut Windows applies the battery values while the USB UPS carries the node, just when it must keep the hospital
# running (SRS DED-15). The critical-battery action is left as it is, so the UPS can still shut the node down cleanly
# before it runs out, which protects the database. $PowerCfg runs powercfg and returns its exit code; the tests pass one
# that records the calls instead. Returns whether Windows took every setting.
function Set-AlwaysOnPower([scriptblock] $PowerCfg = { powercfg.exe @args | Out-Null; $LASTEXITCODE }) {
    # Wireless Adapter Settings > Power Saving Mode in the active plan, where 0 is Maximum Performance.
    $wifiPowerSaving = 'SCHEME_CURRENT 19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 12bbebe6-58d6-4636-95bb-3217ef867c1a'
    $settings = @(
        '/change standby-timeout-ac 0', '/change standby-timeout-dc 0',
        '/change hibernate-timeout-ac 0', '/change hibernate-timeout-dc 0',
        '/change disk-timeout-ac 0', '/change disk-timeout-dc 0',
        "/setacvalueindex $wifiPowerSaving 0", "/setdcvalueindex $wifiPowerSaving 0",
        # Applies the values set above to the active plan now.
        '/setactive SCHEME_CURRENT')
    $taken = $true
    foreach ($setting in $settings) {
        $arguments = $setting -split ' '
        $exitCode = & $PowerCfg @arguments
        if ($exitCode -ne 0) {
            Write-Warning "Windows did not take the power setting 'powercfg $setting' (exit code $exitCode)."
            $taken = $false
        }
    }
    return $taken
}

# Has Windows never turn off a network card to save power, a cable's as well as a WiFi's: workstations reach HC360
# through it (SRS DED-15; at Nana Hospitals, Theni, the Server Node is on a cable). Other physical cards (Bluetooth and
# the like) are left alone. Set-NetAdapterPowerManagement has no -AllowComputerToTurnOffDevice (Microsoft documents
# none: the setting is a read-only property of the card's power settings), so the settings are read, changed and given
# back to the card, as Microsoft's Q&A answer for Windows 11 does. The call with that parameter, made for WiFi cards
# before, stopped there: the installer warned and changed nothing. A card is not restarted, so that a remote session
# over it does not drop: the setting applies from the next restart of Windows. $Adapters are Get-NetAdapter -Physical's;
# the tests pass their own and stand in for the NetAdapter cmdlets, so the machine's cards are left alone.
function Set-AdapterAlwaysOn([object[]] $Adapters) {
    foreach ($adapter in $Adapters) {
        # NdisPhysicalMedium: 9 is WiFi (native 802.11), 14 a cable (802.3).
        $wifi = $adapter.NdisPhysicalMedium -eq 9 -or $adapter.InterfaceDescription -match 'Wi-?Fi|Wireless|802\.11'
        if (-not $wifi -and $adapter.NdisPhysicalMedium -ne 14) { continue }
        $kind = if ($wifi) { 'WiFi adapter' } else { 'Network card' }
        try {
            $power = Get-NetAdapterPowerManagement -Name $adapter.Name -ErrorAction Stop
            $allowed = [string]$power.AllowComputerToTurnOffDevice
            if ($allowed -eq 'Disabled') { Write-Host "    $kind '$($adapter.Name)' is already never powered down to save power." }
            elseif ($allowed -eq 'Unsupported') { Write-Host "    $kind '$($adapter.Name)' has no power saving that Windows could turn off." }
            else {
                $power.AllowComputerToTurnOffDevice = 'Disabled'
                $power | Set-NetAdapterPowerManagement -NoRestart -ErrorAction Stop
                Write-Host "    $kind '$($adapter.Name)' will never be powered down to save power, from the next restart of Windows."
            }
        }
        catch { Write-Warning "Could not change power management for '$($adapter.Name)': $($_.Exception.Message)" }
    }
}

# Opens HC360 in Windows Firewall on Private and Domain networks only, never on Public ones (SRS DED-14), and for the
# server's $Program alone: the staff app's HTTPS port, the patient portal's, and mDNS (UDP 5353) for discovery. HC360's
# rules from before are replaced. With $LabPorts it also opens the ports network analysers connect to, in a group of
# their own, so an upgrade without -LabPorts leaves that rule as it is; with $LabAnalyserAddresses, to those addresses
# only. Then it warns about each network marked Public, where workstations cannot connect. The tests stand in for the
# firewall cmdlets, so the machine's firewall is left alone.
function Set-HC360Firewall([int] $HttpsPort, [int] $PortalHttpsPort, [string] $Program, [int[]] $LabPorts, [string[]] $LabAnalyserAddresses) {
    Get-NetFirewallRule -Group 'HyFib HealthCare360' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -DisplayName 'HC360 Server (HTTPS)' -Group 'HyFib HealthCare360' -Direction Inbound -Protocol TCP -LocalPort $HttpsPort `
        -Program $Program -Profile Private, Domain -Action Allow | Out-Null
    New-NetFirewallRule -DisplayName 'HC360 Server (patient portal, HTTPS)' -Group 'HyFib HealthCare360' -Direction Inbound -Protocol TCP -LocalPort $PortalHttpsPort `
        -Program $Program -Profile Private, Domain -Action Allow | Out-Null
    New-NetFirewallRule -DisplayName 'HC360 Server discovery (mDNS)' -Group 'HyFib HealthCare360' -Direction Inbound -Protocol UDP -LocalPort 5353 `
        -Program $Program -Profile Private, Domain -Action Allow | Out-Null
    if ($LabPorts) {
        # A group of its own, so an upgrade without -LabPorts leaves the analysers' rule as it is.
        Get-NetFirewallRule -Group 'HyFib HealthCare360 lab analysers' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        $labRule = @{
            DisplayName = 'HC360 Server (network lab analysers)'
            Group = 'HyFib HealthCare360 lab analysers'
            Direction = 'Inbound'
            Protocol = 'TCP'
            LocalPort = $LabPorts
            Program = $Program
            Profile = @('Private', 'Domain')
            Action = 'Allow'
        }
        if ($LabAnalyserAddresses) { $labRule.RemoteAddress = $LabAnalyserAddresses }
        New-NetFirewallRule @labRule | Out-Null
        Write-Host "    Network analysers may connect on port(s) $($LabPorts -join ', ')."
    }
    $public = Get-NetConnectionProfile | Where-Object NetworkCategory -eq 'Public'
    foreach ($netProfile in $public) {
        Write-Warning "The network '$($netProfile.Name)' ($($netProfile.InterfaceAlias)) is marked Public, so workstations cannot connect. Mark the hospital network as Private: Set-NetConnectionProfile -InterfaceAlias '$($netProfile.InterfaceAlias)' -NetworkCategory Private"
    }
}

function Find-DesktopPackage([string] $PackagePath) {
    $pattern = '^HC360-Desktop-(?<numbers>\d+\.\d+\.\d+(?:\.\d+)?)(?:-[0-9A-Za-z.-]+)?-win-[a-z0-9]+\.zip$'
    $extracted = Split-Path -Parent ([System.IO.Path]::GetFullPath($PackagePath))
    $folders = @($extracted, (Split-Path -Parent $extracted)) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Container) } | Select-Object -Unique
    $found = @(foreach ($folder in $folders) {
            Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match $pattern }
        })
    if ($found.Count -eq 0) { return $null }
    $newest = $found | Sort-Object -Property @{ Expression = { $null = $_.Name -match $pattern; [version] $Matches['numbers'] } }, Name -Descending | Select-Object -First 1
    return $newest.FullName
}

# The SID of the Windows service $Name's own account (NT SERVICE\<name>), whether or not the service is there yet: the
# SHA-1 of its name in capitals, in UTF-16, as five numbers after S-1-5-80.
function Get-ServiceSid([string] $Name) {
    $sha = [System.Security.Cryptography.SHA1]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($Name.ToUpperInvariant())) }
    finally { $sha.Dispose() }
    $parts = for ($i = 0; $i -lt 20; $i += 4) { [BitConverter]::ToUInt32($hash, $i) }
    return 'S-1-5-80-' + ($parts -join '-')
}

# The accounts a folder of HC360's, and what is in it, may belong to: Administrators, SYSTEM, LOCAL SERVICE, NETWORK
# SERVICE, TrustedInstaller, and the services of HC360 and of this computer's PostgreSQL. Nobody signs in as any of them.
function Get-TrustedSids {
    if (-not (Test-Path -LiteralPath variable:script:TrustedSids)) {
        $services = @('TrustedInstaller', 'HC360Server', 'HC360LabAgent') + @(Get-Service -Name 'postgresql*' -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
        $script:TrustedSids = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-19', 'S-1-5-20') + @($services | ForEach-Object { Get-ServiceSid $_ })
    }
    return $script:TrustedSids
}

# Whether $Owner is one of Get-TrustedSids. Anything a user made, an administrator's own account included, could have been
# made before the installer ran, by someone who can then change its rights back.
function Test-TrustedOwner([System.Security.Principal.SecurityIdentifier] $Owner) {
    return ($null -ne $Owner) -and ((Get-TrustedSids) -contains $Owner.Value)
}

# What in $Path, $Path included, someone could have put there before the installer protected it: a junction or a link
# (never gone through), an item an account Test-TrustedOwner does not trust owns, or one that rights of its own, or
# inherited ones, let such an account change. Their full paths. An item a local administrator's own account owns (User
# Account Control off, or the built-in Administrator) is an earlier installation's when $Path's rights are an HC360
# installer's (nothing inherited), and the account's programs never run split (Get-UnsplitAdministratorSids): it is
# listed in $script:Adopted instead, for Administrators to own from now on.
function Get-ForeignItems([string] $Path) {
    $script:Adopted = New-Object System.Collections.Generic.List[string]
    $protected = $false
    if (-not (Test-ReparsePoint $Path)) {
        try { $protected = (Get-Acl -LiteralPath $Path).AreAccessRulesProtected } catch { $protected = $false }
    }
    $pending = New-Object System.Collections.Generic.Stack[string]
    $pending.Push($Path)
    while ($pending.Count -gt 0) {
        $at = $pending.Pop()
        try {
            if (Test-ReparsePoint $at) { $at; continue }
            $item = Get-Item -LiteralPath $at -Force
            $acl = Get-Acl -LiteralPath $at
        }
        catch { $at; continue }
        # Listed once, for the first reason; what is in it is looked at all the same, and no link is gone through.
        $owner = $acl.GetOwner([System.Security.Principal.SecurityIdentifier])
        $others = @(Get-OtherWriters $acl)
        if (-not (Test-TrustedOwner $owner) -and -not ($protected -and $null -ne $owner -and (Get-UnsplitAdministratorSids) -contains $owner.Value)) { $at }
        elseif ($others.Count -gt 0) { $at }
        elseif (-not (Test-TrustedOwner $owner)) { $script:Adopted.Add($at) }
        if ($item.PSIsContainer) { foreach ($child in @(Get-ChildItem -LiteralPath $at -Force)) { $pending.Push($child.FullName) } }
    }
}

# The entries of $Acl, its own and inherited ones, that let an account Test-TrustedOwner does not trust change the item now.
# Not those for what is put in the folder later alone, nor CREATOR OWNER's and OWNER RIGHTS', which name no account.
function Get-OtherWriters($Acl) {
    $writes = [System.Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    return @($Acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object {
            "$($_.AccessControlType)" -eq 'Allow' -and -not ($_.PropagationFlags -band [System.Security.AccessControl.PropagationFlags]::InheritOnly) -and
            $_.IdentityReference.Value -notin @('S-1-3-0', 'S-1-3-4') -and -not (Test-TrustedOwner $_.IdentityReference) -and ($_.FileSystemRights -band $writes) })
}

# An account as a message names it: COMPUTER\name, or its SID when Windows knows no name for it.
function Get-AccountName($Sid) {
    if ($null -eq $Sid) { return 'no account' }
    try { return $Sid.Translate([System.Security.Principal.NTAccount]).Value } catch { return "$Sid" }
}

# Why Get-ForeignItems lists $Path, in the words a message puts after its name.
function Get-ForeignReason([string] $Path) {
    try {
        if (Test-ReparsePoint $Path) { return 'a junction or a link' }
        $acl = Get-Acl -LiteralPath $Path
    }
    catch { return "its rights cannot be read: $($_.Exception.Message)" }
    $reasons = @()
    $owner = $acl.GetOwner([System.Security.Principal.SecurityIdentifier])
    if (-not (Test-TrustedOwner $owner)) { $reasons += "belongs to $(Get-AccountName $owner)" }
    $writers = @(Get-OtherWriters $acl | ForEach-Object { Get-AccountName $_.IdentityReference } | Select-Object -Unique)
    if ($writers.Count -gt 0) { $reasons += "may be changed by $($writers -join ', ')" }
    return ($reasons -join ', ')
}

# The administrators' own accounts (their SIDs) that an entry of the folder's own, not an inherited one, lets change it,
# when they are all that is wrong with it: what File Explorer leaves when an administrator opens a folder closed to users
# and clicks Continue, which gives their own account full control of the folder and all that is in it, for good.
function Get-AdministratorsOwnRights($Acl) {
    if (-not (Test-TrustedOwner $Acl.GetOwner([System.Security.Principal.SecurityIdentifier]))) { return }
    $writers = @(Get-OtherWriters $Acl)
    if (@($writers | Where-Object { $_.IsInherited -or (Get-AdministratorSids) -notcontains $_.IdentityReference.Value }).Count -gt 0) { return }
    return @($writers | ForEach-Object { $_.IdentityReference.Value } | Select-Object -Unique)
}

# What the installer says when it takes $Path over for none of what $Foreign (Get-ForeignItems) lists: the first item and
# why, and what to do. An administrator's own right on the folder itself (Get-AdministratorsOwnRights) is explained. With
# -FromPackage, $Path is the program folder, whose files all come from the package again: there the message gives the
# command that takes the right out. A program of that account may have changed the hospital's keys in the data folder
# meanwhile, so there HyFib is asked first.
function Get-ForeignRefusal([string] $Path, [string[]] $Foreign, [switch] $FromPackage) {
    $own = @()
    try { if (-not (Test-ReparsePoint $Path)) { $own = @(Get-AdministratorsOwnRights (Get-Acl -LiteralPath $Path)) } } catch { $own = @() }
    $refusal = "{0} item(s) in {1}, the first {2} ({3}), are junctions or links, or belong to someone other than administrators, HC360 or PostgreSQL, or may be changed by them, so the installer takes none of it over." -f $Foreign.Count, $Path, $Foreign[0], (Get-ForeignReason $Foreign[0])
    if ($own.Count -gt 0) { $refusal += " File Explorer gives an administrator's own account such a right, for good, when it opens the folder and Continue is clicked." }
    $refusal += " On a first installation nothing there is HC360's: delete the folder or move it aside, then run the installer again; never take it over."
    if ($own.Count -eq 0 -or -not $FromPackage) { return "$refusal On a computer where HC360 runs already, ask HyFib before changing anything: the data folder holds the hospital's keys." }
    $line = [Environment]::NewLine
    $command = "icacls ""$Path"" /remove:g $(@($own | ForEach-Object { "*$_" }) -join ' ')"
    return "$refusal On a computer where HC360 runs already, take that right out, in PowerShell as Administrator:$line$line    $command$line$($line)Then run the installer, or the update, again."
}

# Administrators own each item Get-ForeignItems took as an earlier installation's, with a warning naming it.
function Set-AdoptedOwner {
    foreach ($item in @($script:Adopted)) {
        Write-Warning "$item belongs to a local administrator's own account: taken as an earlier installation's, and Administrators own it from now on."
        icacls.exe $item /setowner '*S-1-5-32-544' /C /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Administrators could not be made the owner of $item (icacls exit code $LASTEXITCODE)." }
    }
}

# Whether $Path is a junction or a link (a reparse point). Get-Acl, Set-Acl, New-Item and Get-ChildItem go through one to
# what it points at, so a folder that is one would have the installer protect, and trust, a folder someone else chose.
function Test-ReparsePoint([string] $Path) {
    return ([int] [System.IO.File]::GetAttributes($Path) -band [int] [System.IO.FileAttributes]::ReparsePoint) -ne 0
}

# The members of the local Administrators group (their SIDs), and the account running this, when it is an administrator:
# an item one of them owns was made by an administrator, as files are when User Account Control is off or with the
# built-in Administrator account.
function Get-AdministratorSids {
    if (-not (Test-Path -LiteralPath variable:script:AdministratorSids)) {
        $sids = New-Object System.Collections.Generic.List[string]
        try {
            $name = (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([System.Security.Principal.NTAccount]).Value.Split('\')[-1]
            $group = [ADSI]"WinNT://$env:COMPUTERNAME/$name,group"
            foreach ($member in @($group.Invoke('Members'))) {
                $bytes = $member.GetType().InvokeMember('objectSid', 'GetProperty', $null, $member, $null)
                $sids.Add((New-Object System.Security.Principal.SecurityIdentifier($bytes, 0)).Value)
            }
        }
        catch { Write-Verbose "The members of Administrators could not be read: $($_.Exception.Message)" }
        $me = [System.Security.Principal.WindowsIdentity]::GetCurrent()
        if ((New-Object System.Security.Principal.WindowsPrincipal $me).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) { $sids.Add($me.User.Value) }
        $script:AdministratorSids = $sids.ToArray()
    }
    return $script:AdministratorSids
}

# The accounts among Get-AdministratorSids whose own files show that an administrator made them: those whose programs
# always run with full rights, so that no program of theirs runs unelevated and could make a file theirs while keeping
# the right to change its rights. That is every administrator when User Account Control is off (EnableLUA 0), and else
# the built-in Administrator when Admin Approval Mode does not filter it (FilterAdministratorToken 0). An administrator
# whose programs run split, unelevated and elevated, is not among them: what an unelevated program of theirs made is no
# administrator's doing.
function Get-UnsplitAdministratorSids {
    if (-not (Test-Path -LiteralPath variable:script:UnsplitAdministratorSids)) {
        $policy = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -ErrorAction SilentlyContinue
        $lua = 1
        $filter = 0
        if ($policy -and $policy.PSObject.Properties.Name -contains 'EnableLUA') { $lua = [int] $policy.EnableLUA }
        if ($policy -and $policy.PSObject.Properties.Name -contains 'FilterAdministratorToken') { $filter = [int] $policy.FilterAdministratorToken }
        $builtIn = @(Get-CimInstance -ClassName Win32_UserAccount -Filter 'LocalAccount=True' -ErrorAction SilentlyContinue |
                Where-Object { $_.SID -like 'S-1-5-21-*-500' } | ForEach-Object { $_.SID })
        $script:UnsplitAdministratorSids = @(Get-AdministratorSids | Where-Object { $lua -eq 0 -or ($filter -eq 0 -and $builtIn -contains $_) })
    }
    return $script:UnsplitAdministratorSids
}

# Makes the folder $Path with $Acl in one step, so that nothing can be put in it, nor its rights changed, before it has
# them. Its parent must be there.
function New-ProtectedDirectory([string] $Path, $Acl) {
    if ($PSVersionTable.PSEdition -eq 'Core') { $null = [System.IO.FileSystemAclExtensions]::Create((New-Object System.IO.DirectoryInfo $Path), $Acl) }
    else { $null = [System.IO.Directory]::CreateDirectory($Path, $Acl) }
}

# Whether $Path, made by New-ProtectedDirectory just now, is the folder made: not a junction someone else put there in
# the meantime, and owned by Administrators, or by the administrator running this when their programs never run split
# (Get-UnsplitAdministratorSids).
function Test-MadeHere([string] $Path) {
    if (Test-ReparsePoint $Path) { return $false }
    return (Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier]).Value -in (@('S-1-5-32-544') + @(Get-UnsplitAdministratorSids))
}

# Administrators and SYSTEM alone, nothing inherited, owned by Administrators: a folder of HC360's while it is made.
function New-AdministratorsAcl {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm('O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)')
    return , $acl
}

# %ProgramData%\HyFib, which holds HC360's folders: anyone may make a folder in ProgramData, and whoever owned this one
# could put a folder of their own in place of HC360's. Owned by Administrators: administrators and SYSTEM may change it,
# users may read this folder alone (what is in it has rights of its own).
function New-HyFibFolderAcl {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm('O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;;0x1200a9;;;BU)')
    return , $acl
}

# Gives %ProgramData%\HyFib the rights of New-HyFibFolderAcl, made now with them when it is not there. One that is a
# junction or a link, or that an account other than Administrators, SYSTEM, TrustedInstaller or a local administrator owns,
# is never taken over: with -PutAside it is renamed HyFib.not-from-an-administrator-<time> and made anew; without, the
# installer stops (the server's, whose data may be in it). One a local administrator's own account owns is an earlier
# installation's, and Administrators own it from now on.
function Set-HyFibFolderAcl([string] $Path = (Join-Path $env:ProgramData 'HyFib'), [switch] $PutAside) {
    if (Test-Path -LiteralPath $Path) {
        $problem = $null
        if (Test-ReparsePoint $Path) { $problem = 'is a junction or a link' }
        else {
            $owner = (Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier])
            if (Test-TrustedOwner $owner) { }
            elseif ((Get-UnsplitAdministratorSids) -contains $owner.Value) { Write-Warning "$Path belongs to $($owner.Value), a local administrator's own account: taken as an earlier installation's, and Administrators own it from now on." }
            else { $problem = "belongs to $($owner.Value), not to administrators" }
        }
        if ($problem) {
            if (-not $PutAside) {
                throw "$Path $problem, so the installer protects nothing through it and takes nothing in it over. On a first installation, delete it (a junction with rmdir) or move it aside; never take it over. On a computer where HC360 runs already, ask HyFib first: HC360's data is in it. Then run the installer again."
            }
            $aside = (Split-Path -Leaf $Path) + ".not-from-an-administrator-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
            Write-Warning "$Path $($problem): it is renamed $aside, nothing in it is used, and a new one is made."
            Rename-Item -LiteralPath $Path -NewName $aside
        }
    }
    if (-not (Test-Path -LiteralPath $Path)) {
        New-ProtectedDirectory $Path (New-HyFibFolderAcl)
        if (-not (Test-MadeHere $Path)) { throw "$Path was made by someone else while the installer made it: run the installer again." }
    }
    Set-Acl -LiteralPath $Path -AclObject (New-HyFibFolderAcl)
}

# The rights of a folder of HC360's: SYSTEM and Administrators may do anything, the service account may read it (and
# change what is in it with -ServiceWrite), nothing is inherited from the folder above, and Administrators own it. With
# -UsersRead everyone who signs in to this computer may read it too: the program folder, which holds the release's files, no
# secret and no data. File Explorer asks an administrator to Continue at a folder closed to users, and gives their own
# account full control of it for good: the next update would then stop at the program folder (Get-ForeignRefusal).
function New-RestrictedAcl([string] $Account, [switch] $ServiceWrite, [switch] $UsersRead) {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $none = [System.Security.AccessControl.PropagationFlags]::None
    foreach ($identity in @('NT AUTHORITY\SYSTEM', 'BUILTIN\Administrators')) {
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($identity, 'FullControl', $inherit, $none, 'Allow')))
    }
    $rights = if ($ServiceWrite) { 'Modify' } else { 'ReadAndExecute' }
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($Account, $rights, $inherit, $none, 'Allow')))
    if ($UsersRead) {
        $users = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinUsersSid, $null)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($users, 'ReadAndExecute', $inherit, $none, 'Allow')))
    }
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)))
    return , $acl
}

# Prepares $Path, a folder of HC360's, before anything is read from it or written to it, and says whether it was made now.
# Made now, it has administrators' rights alone from the start, so nothing can be in it that the installer did not put
# there. There already, it must hold nothing someone else could have put there (Get-ForeignItems), or the installer stops
# and takes none of it over; it is not moved aside either, as the data folder holds the hospital's keys. What a local
# administrator's own account owns in a folder an HC360 installer protected is an earlier installation's: Administrators
# own it from now on. -FromPackage says that $Path is the program folder, for what the refusal advises (Get-ForeignRefusal).
function Initialize-ServerFolder([string] $Path, [switch] $FromPackage) {
    if (-not (Test-Path -LiteralPath $Path)) {
        $parent = Split-Path -Parent $Path
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
        New-ProtectedDirectory $Path (New-AdministratorsAcl)
        if (Test-MadeHere $Path) { return $true }
    }
    $foreign = @(Get-ForeignItems $Path)
    if ($foreign.Count -gt 0) { throw (Get-ForeignRefusal $Path $foreign -FromPackage:$FromPackage) }
    Set-AdoptedOwner
    return $false
}

# Gives $Path, prepared by Initialize-ServerFolder, the rights of New-RestrictedAcl. With -Everything, Administrators own
# all that is in it too: what the installer itself put there (a folder made now, the program files it copied), which an
# administrator's own account owns when User Account Control is off.
function Set-RestrictedAcl([string] $Path, [switch] $ServiceWrite, [switch] $UsersRead, [switch] $Everything) {
    Set-Acl -LiteralPath $Path -AclObject (New-RestrictedAcl $ServiceAccount -ServiceWrite:$ServiceWrite -UsersRead:$UsersRead)
    if ($Everything) {
        icacls.exe $Path /setowner '*S-1-5-32-544' /T /C /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Warning "Administrators could not be made the owner of everything in $Path (icacls exit code $LASTEXITCODE)." }
    }
}

# robocopy's switches to copy every file: it leaves one of the same size and time as it is otherwise, whatever is in it.
# Newer versions of Windows count a file changed at another moment apart (/IM), a switch an older robocopy stops at.
function Get-EveryFileSwitches {
    if ((robocopy.exe /? | Out-String) -match '/IM\b') { return @('/IS', '/IT', '/IM') }
    return @('/IS', '/IT')
}

# Lets the service write the backups' second copy in a folder the OneDrive client syncs (SRS BKS-01): Modify on the synced
# folder, inherited by what is in it, and on its staging folder, which only SYSTEM, Administrators, the service and the
# OneDrive account may use. A file moved into the synced folder by a rename keeps the rights it had in the staging folder,
# so the OneDrive account, which must read each file to upload it, has Modify there too. The account is the one given, or
# the synced folder's owner (its parent's while it does not exist yet), which OneDrive made as that account.
function Grant-SyncedBackupAccess([string] $Folder, [string] $Staging, [string] $Account) {
    if (-not $Account) {
        $existing = $Folder
        while ($existing -and -not (Test-Path -LiteralPath $existing)) { $existing = Split-Path -Parent $existing }
        if ($existing) { $Account = (Get-Acl -LiteralPath $existing).Owner }
    }
    if (-not $Account -or $Account -match '^(BUILTIN\\Administrators|NT AUTHORITY\\SYSTEM)$') {
        throw "Whose OneDrive syncs $Folder cannot be told from its owner ($Account): give -OneDriveAccount, the Windows account signed in to OneDrive on this server."
    }
    if (-not (Test-Path -LiteralPath $Folder)) { New-Item -ItemType Directory -Force -Path $Folder | Out-Null }
    icacls.exe $Folder /grant "$($ServiceAccount):(OI)(CI)M" /C /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "The service could not be given access to $Folder (icacls exit code $LASTEXITCODE)." }
    if (-not (Test-Path -LiteralPath $Staging)) { New-Item -ItemType Directory -Force -Path $Staging | Out-Null }
    $acl = New-RestrictedAcl $ServiceAccount -ServiceWrite
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($Account, 'Modify', $inherit, [System.Security.AccessControl.PropagationFlags]::None, 'Allow')))
    Set-Acl -LiteralPath $Staging -AclObject $acl
    Write-Host "    $ServiceAccount may write $Folder and $Staging; $Account, whose OneDrive syncs it, may read what HC360 moves in."
}

# ---------------------------------------------------------------- site settings (hc360.settings.json)
# The file belongs to the site and survives upgrades: the installer changes only its own settings in it, and keeps the
# rest as they are, such as HealthCare360:Pdf:BrowserPath, a reporting replica and protected (dpapi:) values. Settings are
# named as the server reads them, Section:Name.

# The settings file, or an empty one when there is none yet. It is read as UTF-8, as the server reads it: Windows
# PowerShell reads a file without a byte order mark as ANSI otherwise.
function Read-SettingsFile([string] $Path) {
    $text = if (Test-Path -LiteralPath $Path) { Get-Content -LiteralPath $Path -Raw -Encoding UTF8 }
    if (-not $text -or -not $text.Trim()) { return [pscustomobject]@{} }
    try { $settings = $text | ConvertFrom-Json }
    catch { throw "$Path is not valid JSON: $($_.Exception.Message) Correct it and run the installer again (Windows PowerShell does not accept comments in it). Nothing has been changed." }
    if ($settings -isnot [System.Management.Automation.PSCustomObject]) {
        throw "$Path does not hold a JSON object. Correct it and run the installer again. Nothing has been changed."
    }
    return $settings
}

# Every setting as the server reads it: its name (Section:Name, array items by index) and its value as text. A null
# value holds nothing to keep, and is left out.
function ConvertTo-SettingTable($Node, [string] $Key = '', [hashtable] $Table = @{}) {
    if ($Node -is [System.Management.Automation.PSCustomObject]) {
        foreach ($property in $Node.PSObject.Properties) {
            $name = if ($Key) { "${Key}:$($property.Name)" } else { $property.Name }
            $null = ConvertTo-SettingTable $property.Value $name $Table
        }
    }
    elseif ($Node -is [System.Collections.IList]) {
        for ($i = 0; $i -lt $Node.Count; $i++) { $null = ConvertTo-SettingTable $Node[$i] "${Key}:$i" $Table }
    }
    elseif ($null -ne $Node) {
        if ($Table.ContainsKey($Key)) { throw "The setting $Key is in hc360.settings.json twice, once with ':' in a name. The server does not start like that: keep one of them." }
        $Table[$Key] = "$Node"
    }
    return $Table
}

# The property that holds the setting $Key, nested ("Backup": { "Directory": ... }) or with colons in its name
# ("Backup:Directory": ...), as the server reads either; $null when the file does not have it.
function Find-Setting($Node, [string] $Key) {
    if ($Node -isnot [System.Management.Automation.PSCustomObject]) { return $null }
    foreach ($property in $Node.PSObject.Properties) {
        if ($property.Name -eq $Key) { return $property }
        if ($Key.StartsWith($property.Name + ':', [System.StringComparison]::OrdinalIgnoreCase)) {
            $found = Find-Setting $property.Value $Key.Substring($property.Name.Length + 1)
            if ($found) { return $found }
        }
    }
    return $null
}

# A path without its device prefix: '\\?\C:\x' and '\\.\C:\x' are 'C:\x', '\\?\UNC\host\share' is '\\host\share'.
function Get-NormalVolumePath([string] $Path) {
    if ($Path -match '^[\\/]{2}[?.][\\/](.*)$') {
        $rest = $Matches[1]
        if ($rest -match '^UNC[\\/](.*)$') { return '\\' + $Matches[1] }
        return $rest
    }
    return $Path
}

# The volume a full path is on ('C:', or '\\server\share'), or $null for a path that is not a full one: a relative path, one
# with only a root ('\HC360'), or one with a drive but no root ('C:HC360').
function Get-VolumeKey([string] $Path) {
    $Path = Get-NormalVolumePath $Path
    if ($Path -match '^([A-Za-z]):[\\/]') { return $Matches[1].ToUpperInvariant() + ':' }
    if ($Path -match '^[\\/]{2}([^\\/]+)[\\/]+([^\\/]+)') { return ('\\' + $Matches[1] + '\' + $Matches[2]).ToLowerInvariant() }
    return $null
}

# The physical disk a full path on a drive letter is on, as Windows reports it (Get-Partition, then Get-Disk): Id (the
# disk's unique id), Number, BusType (USB, SATA, NVMe, RAID, ...) and Name; $null for a share, or where Windows does not
# say (a drive letter of no partition, such as a mapped or SUBST drive).
function Get-VolumeDisk([string] $Path) {
    $key = Get-VolumeKey $Path
    if (-not $key -or $key.StartsWith('\\')) { return $null }
    try {
        $disk = Get-Partition -DriveLetter $key.Substring(0, 1) -ErrorAction Stop | Select-Object -First 1 | Get-Disk -ErrorAction Stop | Select-Object -First 1
        if ($disk) {
            $id = if ($disk.UniqueId) { "$($disk.UniqueId)" } else { "disk $($disk.Number)" }
            return [pscustomobject] @{ Id = $id; Number = $disk.Number; BusType = "$($disk.BusType)"; Name = "$($disk.FriendlyName)" }
        }
    }
    catch { Write-Verbose "The disk under $key could not be read: $($_.Exception.Message)" }
    return $null
}

# The server name of a UNC path ('\\host\share'), or $null for any other.
function Get-UncHost([string] $Path) {
    $Path = Get-NormalVolumePath $Path
    if ($Path -match '^[\\/]{2}([^\\/]+)[\\/]+([^\\/]+)') { return $Matches[1] }
    return $null
}

# The names and addresses this computer answers to, lower case: its own name, its DNS names and its addresses.
function Get-ThisMachineNames {
    $names = @($env:COMPUTERNAME, [Environment]::MachineName)
    try {
        $dns = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
        $names += $dns.HostName
        if ($dns.DomainName) { $names += ($dns.HostName + '.' + $dns.DomainName) }
    }
    catch { Write-Verbose "The DNS name of this computer could not be read: $($_.Exception.Message)" }
    try {
        $entry = [System.Net.Dns]::GetHostEntry('')
        $names += $entry.HostName
        foreach ($address in $entry.AddressList) { $names += $address.IPAddressToString }
    }
    catch { Write-Verbose "The addresses of this computer could not be read: $($_.Exception.Message)" }
    return @($names | Where-Object { $_ } | ForEach-Object { $_.ToLowerInvariant() } | Select-Object -Unique)
}

# Whether the server of a UNC path is this computer: localhost, 127.x.x.x, ::1, '.', '?', its name, DNS names or addresses.
function Test-ThisMachineHost([string] $HostName, [string[]] $LocalNames) {
    $h = $HostName.Trim().TrimEnd('.').ToLowerInvariant()
    if ($h -in @('', '?', 'localhost', '::1', '[::1]', '0--1.ipv6-literal.net') -or $h.EndsWith('.localhost')) { return $true }
    if ($h -match '^127\.\d{1,3}\.\d{1,3}\.\d{1,3}$') { return $true }
    return $h -in @($LocalNames)
}

# A setting as the server's service reads it: the HC360_ environment variable is added after the settings file, so it wins.
# Only the machine's variables count (the service gets those, never the installer's own session or the operator's own);
# $Lookup is how the installer reads one, which a test replaces. $null when the variable is not set (Windows has no empty
# variable: setting one empty removes it).
function Get-HC360Variable([string] $SettingName, [scriptblock] $Lookup) {
    if ($null -eq $Lookup) { $Lookup = { param($VariableName) [Environment]::GetEnvironmentVariable($VariableName, 'Machine') } }
    $name = 'HC360_' + $SettingName.Replace(':', '__')
    $value = & $Lookup $name
    if ($value -and "$value".Trim()) { return "$value".Trim() }
    return $null
}

# Whether one of two full paths is the other or inside it, ignoring case and the separator used.
function Test-PathOverlap([string] $A, [string] $B) {
    $first = (Get-NormalVolumePath "$A".Trim()).Replace('/', '\').TrimEnd('\') + '\'
    $second = (Get-NormalVolumePath "$B".Trim()).Replace('/', '\').TrimEnd('\') + '\'
    return $first.StartsWith($second, [System.StringComparison]::OrdinalIgnoreCase) -or $second.StartsWith($first, [System.StringComparison]::OrdinalIgnoreCase)
}

# What the install does about the backups' second copy: Problem (why it cannot finish, or $null), GoingWithout (it ends
# with none, as -NoSecondaryBackup acknowledges), Note (what -NoSecondaryBackup changes when a second copy is set, or
# that it cleared a faulty one), and Directory and Replace (what to write as HealthCare360:Backup:SecondaryDirectory: the
# folder given, trimmed as it was checked, or an empty value that replaces a faulty one).
# The second copy is the backups' one copy off the server's own disk: with none, a disk failure loses the database and
# every backup together. Where it ends up is the machine's environment variable, else the folder given, else the one
# the settings already have (a re-run or an upgrade). It must be a full path on another disk or a share: a relative path
# means a different folder to the service, one on this server's disk is no second copy, and neither is a share on this
# computer itself. Another drive letter is not another disk when it is a partition of the same physical disk, which
# $DiskOf tells (Get-VolumeDisk; a test replaces it). A disk inside the server passes, with a note: it outlives the
# database's disk, but not a fire, a theft or ransomware. A training or test server (HealthCare360:SeedDemoData) needs
# none, as System health does not ask for one there.
# A folder the OneDrive client syncs (-SyncedBackupDir, HealthCare360:Backup:SecondaryKind SyncedFolder, SRS BKS-01) is
# its own case: it is on this server's disk by design, and leaves the server only once OneDrive has uploaded it, which
# System health checks (the cloud check, the lab PC's witness). It must be a full path on a drive of this server, apart
# from the data and backup folders (OneDrive would upload the keys), with a staging folder on its drive and outside it.
# Kind (what to write as HealthCare360:Backup:SecondaryKind, with ReplaceKind), Ending and Staging (the folder and its
# staging folder as the service will have them) say what the installer grants the service access to.
function Get-SecondaryBackupCheck {
    # An advanced function, so that a test sets its Lookup, LocalNames and DiskOf through $PSDefaultParameterValues.
    [CmdletBinding()]
    param([hashtable] $Before, [string] $DataDir, [bool] $GivenBound, [string] $Given, [bool] $Acknowledged, [scriptblock] $Lookup, [string[]] $LocalNames,
        [scriptblock] $DiskOf, [bool] $SyncedBound, [string] $Synced, [string] $Staging)
    $Given = "$Given".Trim()
    $result = [pscustomobject] @{ Problem = $null; GoingWithout = $false; Note = $null; Directory = $Given; Replace = $GivenBound; Kind = 'Disk'; ReplaceKind = $false; Ending = $null; Staging = $null }
    if ($SyncedBound -and (($GivenBound -and $Given) -or $Acknowledged)) {
        $result.Problem = "-SyncedBackupDir and $(if ($Acknowledged) { '-NoSecondaryBackup' } else { '-SecondaryBackupDir' }) contradict each other: give one."
        return $result
    }
    if ($Acknowledged -and $GivenBound -and $Given) {
        $result.Problem = '-NoSecondaryBackup and -SecondaryBackupDir contradict each other: give one.'
        return $result
    }
    $seed = Get-HC360Variable 'HealthCare360:SeedDemoData' $Lookup
    if ($null -eq $seed) { $seed = $Before['HealthCare360:SeedDemoData'] }
    if ("$seed".Trim() -eq 'true') { return $result }

    $givenName = '-SecondaryBackupDir'
    if ($SyncedBound) {
        $GivenBound = $true
        $Given = "$Synced".Trim()
        $givenName = '-SyncedBackupDir'
        $result.Directory = $Given
        $result.Replace = $true
    }
    # The kind as the service has it: its machine environment variable, else the parameter given, else the settings file.
    $kind = Get-HC360Variable 'HealthCare360:Backup:SecondaryKind' $Lookup
    if ($null -eq $kind) {
        if ($GivenBound) { $kind = if ($SyncedBound) { 'SyncedFolder' } else { 'Disk' }; $result.ReplaceKind = $true }
        else { $kind = $Before['HealthCare360:Backup:SecondaryKind'] }
    }
    $result.Kind = if ("$kind".Trim() -eq 'SyncedFolder') { 'SyncedFolder' } else { 'Disk' }

    $ending = Get-HC360Variable 'HealthCare360:Backup:SecondaryDirectory' $Lookup
    $fromVariable = $null -ne $ending
    if ($fromVariable) { $where = 'the HC360_HealthCare360__Backup__SecondaryDirectory machine environment variable' }
    elseif ($GivenBound) { $ending = $Given; $where = $givenName }
    else { $ending = $Before['HealthCare360:Backup:SecondaryDirectory']; $where = 'HealthCare360:Backup:SecondaryDirectory in hc360.settings.json' }
    $ending = "$ending".Trim()
    $result.Ending = $ending

    $fault = $null
    if ($ending) {
        if ($null -eq $LocalNames) { $LocalNames = @(Get-ThisMachineNames) }
        # The backups' own folder as the service has it: its machine environment variable wins over the settings file, as for the second copy.
        $backupDir = Get-HC360Variable 'HealthCare360:Backup:Directory' $Lookup
        if ($null -eq $backupDir) {
            $backupDir = if ($Before['HealthCare360:Backup:Directory']) { [string] $Before['HealthCare360:Backup:Directory'] } else { $DataDir.TrimEnd('\', '/') + '\backups' }
        }
        $uncHost = Get-UncHost $ending
        if ($result.Kind -eq 'SyncedFolder') {
            $stagingDir = "$Staging".Trim()
            if (-not $stagingDir) { $stagingDir = "$($Before['HealthCare360:Backup:SyncedFolder:StagingDirectory'])".Trim() }
            if (-not $stagingDir) { $stagingDir = $DataDir.TrimEnd('\', '/') + '\backup-staging' }
            $result.Staging = $stagingDir
            $key = Get-VolumeKey $ending
            if (-not $key -or $null -ne $uncHost) {
                $fault = "The second copy of the backups, '$ending' ($where), is a folder the OneDrive client syncs, so it must be a full path on a drive of this server (C:\Users\...\OneDrive - ...\HC360-Backups), not a share or a relative path."
            }
            elseif ((Test-PathOverlap $ending $DataDir) -or (Test-PathOverlap $ending $backupDir)) {
                $fault = "The second copy of the backups, '$ending' ($where), overlaps HC360's data folder or backup folder: OneDrive would upload the recovery key and the field keys. Give the backups a folder of their own in the OneDrive."
            }
            elseif ((Get-VolumeKey $stagingDir) -ne $key) {
                $fault = "The staging folder '$stagingDir' must be on the same drive as the synced folder '$ending' ($key), so that HC360 moves each finished file in by a rename the OneDrive client cannot catch half done: give -BackupStagingDir, a folder on $key outside the synced folder."
            }
            elseif (Test-PathOverlap $stagingDir $ending) {
                $fault = "The staging folder '$stagingDir' must be outside the synced folder '$ending': the OneDrive client would upload files still being written. Give -BackupStagingDir, a folder on $key outside the synced folder."
            }
            else {
                $result.Note = "The second copy of the backups is '$ending', a folder the OneDrive client syncs: it is off this server only once OneDrive has uploaded it, and System health says whether it has (the cloud check, the lab PC's witness). Keep OneDrive signed in on this server, in a locked session, never signed out; on the lab PC set the folder to 'Always keep on this device' (docs/deployment/DEPLOYMENT.md, section 8)."
            }
        }
        elseif (-not (Get-VolumeKey $ending)) {
            $fault = "The second copy of the backups, '$ending' ($where), is not a full path (a drive letter, or \\server\share): the service would read it from its own folder."
        }
        elseif ($null -ne $uncHost -and (Test-ThisMachineHost $uncHost $LocalNames)) {
            $fault = "The second copy of the backups, '$ending' ($where), is a share on this server itself: that is no second copy."
        }
        elseif ((Get-VolumeKey $ending) -in @((Get-VolumeKey $DataDir), (Get-VolumeKey $backupDir))) {
            $fault = "The second copy of the backups, '$ending' ($where), is on this server's own disk, with the backups it should protect: that is no second copy."
        }
        elseif ($null -eq $uncHost) {
            if ($null -eq $DiskOf) { $DiskOf = { param($Path) Get-VolumeDisk $Path } }
            $copyDisk = & $DiskOf $ending
            if ($copyDisk) {
                $ownDisks = @(@((& $DiskOf $DataDir), (& $DiskOf $backupDir)) | Where-Object { $_ })
                if (@($ownDisks | Where-Object { $_.Id -eq $copyDisk.Id }).Count -gt 0) {
                    $fault = "The second copy of the backups, '$ending' ($where), is on another partition of this server's own disk ($($copyDisk.Name), disk $($copyDisk.Number)), with the backups it should protect: that is no second copy."
                }
                elseif ($copyDisk.BusType -notin 'USB', 'iSCSI', '1394', 'SD', 'MMC') {
                    $result.Note = "The second copy of the backups, '$ending', is on $($copyDisk.Name) (disk $($copyDisk.Number), $($copyDisk.BusType)), a disk inside this server: it outlives a failure of the database's disk, but not a fire, a theft or ransomware, which take both. Add a copy that leaves the building: USB disks taken off site in turn, or the off-site bucket (docs/deployment/DEPLOYMENT.md, section 8)."
                }
            }
        }
    }

    if ($Acknowledged) {
        if ($ending -and -not $fault) { $result.Note = "-NoSecondaryBackup changes nothing here: the second copy $ending ($where) is kept." }
        else {
            $result.GoingWithout = $true
            if ($fault) {
                # System health only sees a blank setting as none: a faulty one left in the file would keep copying to the same disk, in silence.
                $result.Directory = ''
                $result.Replace = $true
                $result.Note = if ($fromVariable) { "The faulty second copy is set as the machine environment variable HC360_HealthCare360__Backup__SecondaryDirectory, which the installer does not change: remove it, or System health stays silent about it." }
                               else { "The faulty second copy '$ending' ($where) was cleared, so that System health reports that there is none." }
            }
        }
        return $result
    }
    if ($fault -and $result.Kind -eq 'SyncedFolder') { $result.Problem = $fault + ' Only if the hospital accepts having no second copy, pass -NoSecondaryBackup.'; return $result }
    if ($fault) { $result.Problem = $fault + ' Give -SecondaryBackupDir <a NAS share or a USB disk>. Only if the hospital accepts the risk, pass -NoSecondaryBackup.'; return $result }
    if (-not $ending) {
        $result.Problem = 'HC360 would keep every backup on this server''s own disk: no HealthCare360:Backup:SecondaryDirectory is set. If that disk fails, the database and all its backups are lost together. ' +
            'Run the installer with -SecondaryBackupDir <a NAS share or a USB disk>, for example -SecondaryBackupDir ''\\NAS\HC360-Backups'' (docs/deployment/DEPLOYMENT.md, section 3). ' +
            'Only if the hospital accepts that risk, pass -NoSecondaryBackup. (On a training or test server, set the machine environment variable HC360_HealthCare360__SeedDemoData to true before installing, or pass -NoSecondaryBackup.)'
    }
    return $result
}

function Write-NoSecondaryBackupWarning {
    Write-Host ''
    Write-Host '!!! WARNING: NO SECOND COPY OF THE BACKUPS (-NoSecondaryBackup) !!!' -ForegroundColor Red
    Write-Host '    Every backup stays on this server''s own disk. If the disk fails, the database and every backup are lost together.' -ForegroundColor Red
    Write-Host '    On a live server System health reports this as critical until HealthCare360:Backup:SecondaryDirectory is set:' -ForegroundColor Red
    Write-Host '    run this installer again with -SecondaryBackupDir.' -ForegroundColor Red
    Write-Host ''
}

# Sets one of the installer's own settings, and returns its name when that changes the file. A setting the file has is
# replaced only with -Replace, where it is; a missing one is added, in nested sections.
function Set-Setting($Settings, [string] $Key, $Value, [switch] $Replace) {
    $setting = Find-Setting $Settings $Key
    if ($setting) {
        if ($Replace -and "$($setting.Value)" -cne "$Value") {
            $setting.Value = $Value
            return $Key
        }
        return
    }
    $node = $Settings
    $names = $Key -split ':'
    for ($i = 0; $i -lt $names.Count - 1; $i++) {
        $section = $node.PSObject.Properties[$names[$i]]
        if (-not $section) {
            $node | Add-Member -NotePropertyName $names[$i] -NotePropertyValue ([pscustomobject]@{})
            $section = $node.PSObject.Properties[$names[$i]]
        }
        elseif ($section.Value -isnot [System.Management.Automation.PSCustomObject]) {
            $section.Value = [pscustomobject]@{}
        }
        $node = $section.Value
    }
    $node | Add-Member -NotePropertyName $names[-1] -NotePropertyValue $Value
    return $Key
}

# The settings as JSON. ConvertTo-Json can lose a value without a word (Windows PowerShell cuts off what lies deeper
# than -Depth), so every setting but $Changed must read back exactly as it was in $Before, or this stops.
function ConvertTo-SettingsJson($Settings, [hashtable] $Before, [string[]] $Changed) {
    $json = $Settings | ConvertTo-Json -Depth 100
    $after = ConvertTo-SettingTable ($json | ConvertFrom-Json)
    $lost = @($Before.Keys | Where-Object { $Changed -notcontains $_ -and $after[$_] -cne $Before[$_] })
    if ($lost) {
        throw "PowerShell $($PSVersionTable.PSVersion) cannot write the settings back without changing $($lost -join ', '). Run the installer in the other PowerShell (powershell.exe or pwsh.exe). hc360.settings.json was left as it was."
    }
    return $json
}

# Writes the settings over the file, which keeps its ACL, as UTF-8 with the byte order mark Windows PowerShell 5.1 needs.
function Save-SettingsFile($Settings, [hashtable] $Before, [string[]] $Changed, [string] $Path) {
    $json = ConvertTo-SettingsJson $Settings $Before $Changed
    $encoding = if ($PSVersionTable.PSVersion.Major -ge 6) { 'utf8BOM' } else { 'UTF8' }
    Set-Content -LiteralPath $Path -Value $json -Encoding $encoding
}

# ---------------------------------------------------------------- database sign-in (pg_hba.conf, pg_ident.conf)
# The service signs in to PostgreSQL with its Windows account (SSPI), so there is no database password to keep, change or
# lose (ASVS V13.2.1). The installer writes one block in pg_hba.conf and one in pg_ident.conf, each between a
# "# BEGIN HyFib HealthCare360" and a "# END HyFib HealthCare360" line, and writes them again on every run: a change made
# to them by hand is lost.

# The lines of a PostgreSQL configuration file without the installer's block.
function Remove-InstallerBlock([string[]] $Lines, [string] $Name) {
    $kept = @()
    $inside = $false
    foreach ($line in $Lines) {
        if (-not $inside -and $line.StartsWith('# BEGIN HyFib HealthCare360')) { $inside = $true }
        elseif ($inside) { if ($line.StartsWith('# END HyFib HealthCare360')) { $inside = $false } }
        else { $kept += $line }
    }
    if ($inside) {
        throw "$Name has a '# BEGIN HyFib HealthCare360' line without its '# END HyFib HealthCare360' line. Correct the file and run the installer again."
    }
    return , $kept
}

# pg_hba.conf with the block that lets $Role sign in only with the Windows account pg_ident.conf maps to it under $Map,
# and only from this machine. It goes before the first rule: PostgreSQL follows the first rule a connection matches. When
# another script's marked block comes first (Enable-HC360Replication.ps1's), it goes before that block, not inside it.
function Set-HbaBlock([string[]] $Lines, [string] $Role, [string] $Map) {
    if ($Role -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') {
        throw "The database account '$Role' cannot be named in pg_hba.conf as it is: use an account named with letters, digits and underscores."
    }
    $block = @(
        '# BEGIN HyFib HealthCare360. Install-HC360Server.ps1 writes this block on every run: changes to it are lost.',
        "# $Role signs in only with the HC360 service's Windows account (SSPI, mapped in pg_ident.conf), from this machine.",
        "local   all   $Role                  reject",
        "host    all   $Role   127.0.0.1/32   sspi   map=$Map",
        "host    all   $Role   ::1/128        sspi   map=$Map",
        "host    all   $Role   all            reject",
        '# END HyFib HealthCare360'
    )
    $rest = Remove-InstallerBlock $Lines 'pg_hba.conf'
    $first = 0
    while ($first -lt $rest.Count -and $rest[$first] -match '^\s*(#|$)') { $first++ }
    for ($i = 0; $i -lt $first; $i++) { if ($rest[$i].StartsWith('# BEGIN ')) { $first = $i; break } }
    # In @(), so that one line is an array of one, not a string the block would be added to.
    $head = @(if ($first -gt 0) { $rest[0..($first - 1)] })
    $tail = @(if ($first -lt $rest.Count) { $rest[$first..($rest.Count - 1)] })
    return , ($head + $block + $tail)
}

# pg_ident.conf with the block that maps the Windows account $WindowsAccount, named as PostgreSQL names it
# (ConvertTo-SspiName), to the database account $Role under $Map.
function Set-IdentBlock([string[]] $Lines, [string] $Map, [string] $WindowsAccount, [string] $Role) {
    if ($WindowsAccount.Contains('"')) { throw "The Windows account '$WindowsAccount' cannot be named in pg_ident.conf." }
    $block = @(
        '# BEGIN HyFib HealthCare360. Install-HC360Server.ps1 writes this block on every run: changes to it are lost.',
        "$Map   `"$WindowsAccount`"   $Role",
        '# END HyFib HealthCare360'
    )
    $rest = Remove-InstallerBlock $Lines 'pg_ident.conf'
    return , (@($rest) + $block)
}

# A Windows account written DOMAIN\name, such as NT SERVICE\HC360Server, as PostgreSQL's SSPI sign-in names it: name@DOMAIN.
# PostgreSQL compares it without regard to case.
function ConvertTo-SspiName([string] $Account) {
    $parts = $Account.Split('\')
    if ($parts.Count -ne 2 -or -not $parts[0] -or -not $parts[1]) { throw "'$Account' is not a Windows account written DOMAIN\name." }
    return "$($parts[1])@$($parts[0])"
}

# The data folder in a PostgreSQL service's command line: pg_ctl runservice -N "name" -D "folder".
function Get-PgCtlDataDirectory([string] $CommandLine) {
    if ($CommandLine -match '(?:^|\s)-D\s*"([^"]+)"') { return $Matches[1] }
    if ($CommandLine -match '(?:^|\s)-D\s*([^\s"]+)') { return $Matches[1] }
    return $null
}

# A setting of PostgreSQL's configuration as the server reads it: the last line that sets it, postgresql.auto.conf
# (ALTER SYSTEM) after postgresql.conf. $null when neither sets it.
function Get-PostgresSetting([string[]] $Conf, [string[]] $AutoConf, [string] $Name) {
    $value = $null
    foreach ($line in @($Conf) + @($AutoConf)) {
        if ($line -match "^\s*$Name\s*=?\s*(?:'(?<quoted>(?:[^']|'')*)'|(?<plain>[^\s#']+))") {
            $value = if ($Matches.ContainsKey('quoted')) { $Matches['quoted'].Replace("''", "'") } else { $Matches['plain'] }
        }
    }
    return $value
}

# A text file's lines; none when there is no file.
function Read-TextLines([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return , @() }
    return , [string[]][System.IO.File]::ReadAllLines($Path)
}

# Writes a PostgreSQL configuration file, keeping its ACL, as UTF-8 without a byte order mark: PostgreSQL would read one
# as part of the first line.
function Write-TextLines([string] $Path, [string[]] $Lines) {
    [System.IO.File]::WriteAllLines($Path, $Lines, (New-Object System.Text.UTF8Encoding $false))
}

# The files a change of the database sign-in writes, as they are before it, so a failed change can put them back
# (Restore-SignInFiles). A file that does not exist yet is noted as missing.
function Save-SignInFiles([string[]] $Paths) {
    $saved = @{}
    foreach ($path in $Paths) {
        $saved[$path] = if (Test-Path -LiteralPath $path) { , [System.IO.File]::ReadAllBytes($path) } else { $null }
    }
    return $saved
}

# Puts the files Save-SignInFiles saved back as they were, byte for byte, and removes those that did not exist.
function Restore-SignInFiles([hashtable] $Saved) {
    foreach ($path in $Saved.Keys) {
        if ($null -eq $Saved[$path]) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
        else { [System.IO.File]::WriteAllBytes($path, [byte[]] $Saved[$path]) }
    }
}

# The PostgreSQL service of this machine that runs and listens on $Port, with the files its sign-in rules are in; $null
# when there is none.
function Find-PostgresService([int] $Port) {
    return Select-PostgresService @(Get-CimInstance -ClassName Win32_Service) $Port
}

# Of $Services (Name, PathName and State, as Win32_Service has them), the PostgreSQL service that runs and is set to
# listen on $Port. A stopped one is passed over: after an upgrade to a new PostgreSQL version, the old version's service
# often stays, stopped, set to the same port.
function Select-PostgresService([object[]] $Services, [int] $Port) {
    foreach ($service in $Services) {
        if ($service.State -ne 'Running' -or $service.PathName -notmatch 'pg_ctl(\.exe)?"?\s+runservice') { continue }
        $data = Get-PgCtlDataDirectory $service.PathName
        if (-not $data -or -not (Test-Path -LiteralPath (Join-Path $data 'postgresql.conf'))) { continue }
        $conf = Read-TextLines (Join-Path $data 'postgresql.conf')
        $auto = Read-TextLines (Join-Path $data 'postgresql.auto.conf')
        $configured = Get-PostgresSetting $conf $auto 'port'
        if (-not $configured) { $configured = '5432' }
        if (($configured -as [int]) -ne $Port) { continue }
        $files = @{}
        foreach ($setting in @(@('hba_file', 'pg_hba.conf'), @('ident_file', 'pg_ident.conf'))) {
            $file = Get-PostgresSetting $conf $auto $setting[0]
            if (-not $file) { $file = $setting[1] }
            $files[$setting[0]] = if ([System.IO.Path]::IsPathRooted($file)) { $file } else { Join-Path $data $file }
        }
        return [pscustomobject]@{ Name = $service.Name; DataDirectory = $data; HbaFile = $files['hba_file']; IdentFile = $files['ident_file'] }
    }
    return $null
}

# Restarts PostgreSQL, which then reads pg_hba.conf and pg_ident.conf again, and waits until it takes connections.
function Restart-Postgres($Postgres, [int] $Port) {
    Restart-Service -Name $Postgres.Name -Force
    $isReady = if ($pgBin) { Join-Path $pgBin 'pg_isready.exe' } else { $null }
    if ($isReady -and (Test-Path -LiteralPath $isReady)) {
        & $isReady -h localhost -p $Port -t 60 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL ($($Postgres.Name)) did not take connections within a minute of restarting." }
    }
    else {
        Start-Sleep -Seconds 10
    }
}

# ---------------------------------------------------------------- warm standby (SRS DED-20)
# A standby Server Node has a read-only copy of the primary's database (New-HC360Standby.ps1), and HC360 installed with its
# service disabled (-Standby). HC360 must never run against the copy, and, once the copy is promoted, must not start
# before the data encryption keys are back: it would make a new key that cannot read what the database holds.

# Whether PostgreSQL's data folder $DataDirectory is a standby's, or a recovery's in progress.
function Test-StandbyDatabase([string] $DataDirectory) {
    return (Test-Path -LiteralPath (Join-Path $DataDirectory 'standby.signal')) -or (Test-Path -LiteralPath (Join-Path $DataDirectory 'recovery.signal'))
}

# Why the installer stops before changing anything, or $null when it goes on. $DatabaseIsStandby: this machine's PostgreSQL
# is a standby. $ServiceStartType: the installed HC360 service's start type (Disabled after -Standby), or $null.
# $HasDataKey: keys\field-master.key is in the data folder.
function Get-StandbyProblem([bool] $Standby, [bool] $CreateDatabase, [bool] $DatabaseIsStandby, [string] $ServiceStartType, [bool] $HasDataKey) {
    if ($Standby -and $CreateDatabase) {
        return "-CreateDatabase cannot be given with -Standby: a standby's database is the copy of the primary's that New-HC360Standby.ps1 made."
    }
    if ($Standby) { return $null }
    if ($DatabaseIsStandby) {
        return "This machine's PostgreSQL is a warm standby (standby.signal in its data folder), which HC360 must not run against. To install or upgrade HC360 on the standby, run the installer with -Standby. To fail over to it, promote its PostgreSQL first (docs/deployment/DEPLOYMENT.md, 'Failing over to the standby')."
    }
    if ($ServiceStartType -eq 'Disabled' -and -not $HasDataKey) {
        return "HC360 was installed here as a warm standby (its service is disabled) and has no data encryption key yet. Put the keys and documents back from the latest backup first: & '<install folder>\HyFib.HealthCare360.Server.exe' backup restore --in <backup.hc360bak>. Started without them, HC360 would make a new key that cannot read the hospital's encrypted data (docs/deployment/DEPLOYMENT.md, 'Failing over to the standby')."
    }
    return $null
}

# Why -RolloutProfile cannot be used, checked before anything changes, or $null when it can (or none was given).
# $ProfileFound: there is a file at $RolloutProfile.
function Get-RolloutProfileProblem([string] $RolloutProfile, [bool] $CreateDatabase, [bool] $Standby, [bool] $NoStart, [bool] $ProfileFound) {
    if (-not $RolloutProfile) { return $null }
    if ($Standby) {
        return "-RolloutProfile cannot be given with -Standby: a standby's database is the copy of the primary's, its feature switches with it."
    }
    if (-not $CreateDatabase) {
        return "-RolloutProfile needs -CreateDatabase: a rollout profile is for a hospital database the installer makes. The feature switches of a database HC360 runs on already are changed in Hospital setup > Features."
    }
    if ($NoStart) {
        return "-RolloutProfile cannot be given with -NoStart: the profile is applied once the server has started on the new database. Run the installer without -NoStart, or without -RolloutProfile and set the switches in Hospital setup > Features once the node runs."
    }
    if (-not $ProfileFound) {
        return "There is no rollout profile at $($RolloutProfile): give one of the release's, rollout\<site>\wave-<N>.json in its deploy folder."
    }
    return $null
}

# What becomes of the rollout profile once the service has started: 'none' without one; 'keep' when the database was
# there already, which keeps its feature switches (MODULE-ROLLOUT-PLAN.md, section 3.2); 'apply' for a database made in
# this run, once the server is ready; 'not-ready' when it is not.
function Get-RolloutProfileStep([bool] $HasProfile, [bool] $DatabaseCreated, [bool] $Ready) {
    if (-not $HasProfile) { return 'none' }
    if (-not $DatabaseCreated) { return 'keep' }
    if (-not $Ready) { return 'not-ready' }
    return 'apply'
}

# Runs one statement as the PostgreSQL superuser.
# ---------------------------------------------------------------- the two database accounts
# hc360_owner owns the schema (start-up's migrations and the audit trail's triggers run as it); hc360_app is the account the
# server works as, with rows to read and write and nothing else (docs/deployment/DEPLOYMENT.md, "Two database accounts").
$OwnerRole = 'hc360_owner'
$AppRole = 'hc360_app'
$RolesSqlFile = 'hc360-database-roles.sql'

# The statement that makes the account $Role, able to sign in with $Password, or gives it that password if it exists.
function Get-RoleSql([string] $Role, [string] $Password) {
    if ($Role -notmatch '^[a-z_][a-z0-9_]*$') { throw "The database account '$Role' must be named with lower-case letters, digits and underscores." }
    if ($Password -notmatch '^[A-Za-z0-9_-]+$') { throw "The password for '$Role' must be letters, digits, '-' and '_' only." }
    return "DO `$`$ BEGIN IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '$Role') THEN CREATE ROLE $Role LOGIN PASSWORD '$Password'; ELSE ALTER ROLE $Role LOGIN PASSWORD '$Password'; END IF; END `$`$;"
}

# psql's arguments that run hc360-database-roles.sql in $Database: the two accounts named first, in the session's settings
# the file reads, then the file itself, which stops at its first error.
function Get-RolesSqlArguments([string] $Server, [int] $Port, [string] $Superuser, [string] $Database, [string] $SqlFile) {
    foreach ($role in @($OwnerRole, $AppRole)) {
        if ($role -notmatch '^[a-z_][a-z0-9_]*$') { throw "The database account '$role' must be named with lower-case letters, digits and underscores." }
    }
    if (-not (Test-Path -LiteralPath $SqlFile)) { throw "$SqlFile was not found beside the installer." }
    return @('-h', $Server, '-p', $Port, '-U', $Superuser, '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-q',
        '-c', "SELECT set_config('hc360.owner_role', '$OwnerRole', false), set_config('hc360.app_role', '$AppRole', false)",
        '-f', $SqlFile)
}

# The connection string the server signs in with as $Role.
function New-HospitalConnectionString([string] $Server, [int] $Port, [string] $Database, [string] $Role, [string] $Password) {
    $value = "Host=$Server;Port=$Port;Database=$Database;Username=$Role"
    if ($Password) { $value += ";Password=$Password" }
    if ($Role -eq $OwnerRole) { return "$value;Maximum Pool Size=5;Timeout=15;Command Timeout=60" }
    return "$value;Maximum Pool Size=200;Timeout=15;Command Timeout=60"
}

function Invoke-SuperuserSql([string] $Server, [int] $Port, [string] $Sql) {
    if (-not $PostgresSuperuserPassword) { $script:PostgresSuperuserPassword = Read-Host -AsSecureString "Password for PostgreSQL user '$PostgresSuperuser'" }
    $env:PGPASSWORD = [System.Net.NetworkCredential]::new('', $PostgresSuperuserPassword).Password
    try {
        & (Join-Path $pgBin 'psql.exe') -h $Server -p $Port -U $PostgresSuperuser -d postgres -v ON_ERROR_STOP=1 -q -c $Sql
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL refused: $Sql" }
    }
    finally {
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- the test restores' account
# Once a week the nightly upkeep restores the newest backup into a scratch database, to check it restores
# (docs/deployment/DEPLOYMENT.md, section 8, "Test restores"). hc360_app may not create databases, so the test restores
# sign in as an account of their own: it may sign in, create databases (which it then owns, and drops) and read
# PostgreSQL's settings (pg_read_all_settings), to check the disk has room for the restored copy, and nothing else, not
# even connect to the hospital's database. Its password is made here, and kept in the settings file, protected with DPAPI.
$RestoreRole = 'hc360_restore'
$RestoreSetting = 'ConnectionStrings:BackupRestoreTest'

# The statements that make $Role the test restores' account, with the hospital's database $Database. With $Password, it
# is made with that password, or given it when it exists (Get-RoleSql); without one, an account that exists keeps its own.
function Get-RestoreRoleSql([string] $Role, [string] $Password, [string] $Database) {
    if ($Role -notmatch '^[a-z_][a-z0-9_]*$') { throw "The database account '$Role' must be named with lower-case letters, digits and underscores." }
    if ($Database -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { throw "The database '$Database' cannot be named in a statement as it is: use letters, digits and underscores." }
    $make = if ($Password) { (Get-RoleSql $Role $Password) + ' ' } else { '' }
    # Quietly: on a run after the first, PostgreSQL tells of the membership granted before, on psql's error output.
    return "SET client_min_messages TO warning; ${make}ALTER ROLE $Role LOGIN CREATEDB NOSUPERUSER NOCREATEROLE NOREPLICATION NOBYPASSRLS; GRANT pg_read_all_settings TO $Role; REVOKE ALL ON DATABASE $Database FROM $Role;"
}

# ConnectionStrings:BackupRestoreTest: the test restores' account, signed in to the maintenance database (postgres), from
# which it makes and drops its scratch databases.
function New-RestoreTestConnectionString([string] $Server, [int] $Port, [string] $Role, [string] $Password) {
    return "Host=$Server;Port=$Port;Database=postgres;Username=$Role;Password=$Password;Timeout=15"
}

# Whether $Server names this machine, as the server decides it for the database (DatabaseSignIn.IsOnThisMachine).
function Test-LoopbackHost([string] $Server) {
    return @('localhost', '127.0.0.1', '::1', '[::1]') -contains "$Server".Trim()
}

# What the installer does about the test restores' account: 'standby', nothing (the primary's account comes with a
# failover, when the installer runs again without -Standby); 'remote', nothing (PostgreSQL is on another server, which the
# installer does not manage); 'make' a new account and its setting; 'check' an account whose setting the file has, and
# make it again if PostgreSQL lost it; 'keep' the setting as it is (no superuser password to check the account with); or
# 'ask' for the superuser password, without which no account can be made.
function Get-RestoreAccountStep([bool] $Standby, [bool] $OnThisMachine, [bool] $HasSetting, [bool] $HasSuperuser) {
    if ($Standby) { return 'standby' }
    if (-not $OnThisMachine) { return 'remote' }
    if ($HasSetting -and $HasSuperuser) { return 'check' }
    if ($HasSetting) { return 'keep' }
    if ($HasSuperuser) { return 'make' }
    return 'ask'
}

# ---------------------------------------------------------------- checks
Write-Step 'Checking prerequisites'
if (-not (Test-Path (Join-Path $PackagePath $ExeName))) {
    throw "The server package was not found at '$PackagePath' (expected $ExeName). Run Publish-HC360.ps1 or point -PackagePath at the extracted package."
}
$os = Get-CimInstance Win32_OperatingSystem
Write-Host "    $($os.Caption) build $($os.BuildNumber), $([math]::Round($os.TotalVisibleMemorySize / 1MB, 1)) GB RAM"
if ([int]$os.BuildNumber -lt 19041) { throw 'Windows 10 2004 / Windows Server 2022 or newer is required.' }
$pgBin = Find-PostgresBin
if (-not $pgBin) {
    Write-Warning 'PostgreSQL was not found under Program Files. Install it first (Install-PostgreSQL.ps1) or backups will need -PgDumpPath configured manually.'
}


# ---------------------------------------------------------------- HC360's folders, before anything is read from them
# %ProgramData%\HyFib first, where the data folder is unless -DataDir puts it elsewhere (Set-HyFibFolderAcl); then the data
# and program folders, made now with administrators' rights alone, or checked for anything someone else put there.
$hyFib = Join-Path $env:ProgramData 'HyFib'
if ([System.IO.Path]::GetFullPath((Split-Path -Parent $DataDir)).TrimEnd('\') -eq [System.IO.Path]::GetFullPath($hyFib).TrimEnd('\')) { Set-HyFibFolderAcl $hyFib }
$dataDirMade = Initialize-ServerFolder $DataDir
$null = Initialize-ServerFolder $InstallDir -FromPackage
# A warm standby (SRS DED-20): HC360 never runs against the standby's database, nor without its keys once it is promoted.
$localPostgres = Find-PostgresService $PostgresPort
$installedService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$standbyProblem = Get-StandbyProblem $Standby.IsPresent $CreateDatabase.IsPresent ($localPostgres -and (Test-StandbyDatabase $localPostgres.DataDirectory)) `
    $(if ($installedService) { "$($installedService.StartType)" } else { $null }) (Test-Path -LiteralPath (Join-Path $DataDir 'keys\field-master.key'))
if ($standbyProblem) { throw $standbyProblem }
if ($HospitalCaFile -and -not (Test-Path -LiteralPath $HospitalCaFile)) { throw "There is no file at $($HospitalCaFile): give the CA exported with 'certificates export-ca'." }
# A rollout profile is for a database made in this run, and this version must know every switch it names: the package's
# own server checks it before anything changes (features check reads the file alone, without the database).
$rolloutProblem = Get-RolloutProfileProblem $RolloutProfile $CreateDatabase.IsPresent $Standby.IsPresent $NoStart.IsPresent ([bool] $RolloutProfile -and (Test-Path -LiteralPath $RolloutProfile -PathType Leaf))
if ($rolloutProblem) { throw $rolloutProblem }
if ($RolloutProfile) {
    $RolloutProfile = (Resolve-Path -LiteralPath $RolloutProfile).Path
    & (Join-Path $PackagePath $ExeName) features check --profile $RolloutProfile | ForEach-Object { Write-Host "    $_" }
    if ($LASTEXITCODE -ne 0) { throw "The rollout profile $RolloutProfile cannot be used with this version of HC360: the reasons are above." }
}

# Checked before anything changes: settings that cannot be read, or written back as they are, stop the installer while
# the installed version runs. They are read again once the service has stopped.
$settingsPath = Join-Path $DataDir 'config\hc360.settings.json'
$settings = Read-SettingsFile $settingsPath
$settingsBefore = ConvertTo-SettingTable $settings
$null = ConvertTo-SettingsJson $settings $settingsBefore @()

# The backups' second copy: refused before anything changes, so a default install cannot finish with every backup on the
# disk they protect.
$secondary = Get-SecondaryBackupCheck $settingsBefore $DataDir $PSBoundParameters.ContainsKey('SecondaryBackupDir') $SecondaryBackupDir $NoSecondaryBackup.IsPresent -SyncedBound $PSBoundParameters.ContainsKey('SyncedBackupDir') -Synced $SyncedBackupDir -Staging $BackupStagingDir
if ($secondary.Problem) { throw $secondary.Problem }
if ($secondary.GoingWithout) { Write-NoSecondaryBackupWarning }
if ($secondary.Note) { Write-Host $secondary.Note -ForegroundColor Yellow }

# Without -HttpsPort (an upgrade, or a run for -LabPorts) the server keeps its port, and the firewall and checks follow it.
$installedPort = $settingsBefore['HealthCare360:HttpsPort'] -as [int]
if ($installedPort -and -not $PSBoundParameters.ContainsKey('HttpsPort')) { $HttpsPort = $installedPort }
$installedPortalPort = $settingsBefore['HealthCare360:PortalHttpsPort'] -as [int]
if ($installedPortalPort -and -not $PSBoundParameters.ContainsKey('PortalHttpsPort')) { $PortalHttpsPort = $installedPortalPort }
if ($PortalHttpsPort -eq $HttpsPort) { throw "The patient portal needs a port of its own: -PortalHttpsPort and -HttpsPort are both $HttpsPort." }
if (-not $SkipPowerTuning) {
    # Without the parameters an upgrade keeps the active hours set before (by this installer, or by IT through the policy).
    $activeHoursBefore = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -ErrorAction SilentlyContinue
    if ($activeHoursBefore -and $activeHoursBefore.PSObject.Properties['ActiveHoursStart'] -and $activeHoursBefore.PSObject.Properties['ActiveHoursEnd']) {
        if (-not $PSBoundParameters.ContainsKey('UpdateActiveHoursStart')) { $UpdateActiveHoursStart = [int] $activeHoursBefore.ActiveHoursStart }
        if (-not $PSBoundParameters.ContainsKey('UpdateActiveHoursEnd')) { $UpdateActiveHoursEnd = [int] $activeHoursBefore.ActiveHoursEnd }
    }
    $activeHoursProblem = Get-ActiveHoursProblem $UpdateActiveHoursStart $UpdateActiveHoursEnd
    if ($activeHoursProblem) { throw "$activeHoursProblem Nothing has been changed." }
}

# ---------------------------------------------------------------- stop an existing service (upgrade)
$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne 'Stopped') {
    Write-Step 'Stopping the running service for upgrade'
    Stop-Service -Name $ServiceName -Force
    $existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
}

# ---------------------------------------------------------------- files
Write-Step "Copying server files to $InstallDir"
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
# Every file comes from the package again, those that look the same included: an account whose right on the folder was taken
# out since (Get-ForeignRefusal) may have changed one and kept its size and time.
robocopy $PackagePath $InstallDir /MIR (Get-EveryFileSwitches) /NFL /NDL /NJH /NJS /NP /R:2 /W:2 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying files failed (robocopy exit code $LASTEXITCODE)." }

foreach ($sub in @('', 'config', 'keys', 'certs', 'files', 'logs', 'backups', 'temp')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $DataDir $sub) | Out-Null
}

# ---------------------------------------------------------------- service account must exist before ACLs reference it
if (-not $existing) {
    Write-Step "Registering the Windows service '$ServiceName'"
    New-Service -Name $ServiceName `
        -BinaryPathName "`"$(Join-Path $InstallDir $ExeName)`"" `
        -DisplayName 'HyFib HealthCare360 Server' `
        -Description 'HyFib HealthCare360 hospital information system (API, staff app, patient portal, background jobs).' `
        -StartupType Automatic | Out-Null
}
# On a warm standby the service is disabled: HC360 must never run against the standby's read-only database. With -NoStart
# it is started by hand only, so that a restart of the machine before the node's settings are in place does not start it
# as a whole Server Node, with keys of its own, against the hospital's database.
$startMode = if ($Standby) { 'disabled' } elseif ($NoStart) { 'demand' } else { 'delayed-auto' }
sc.exe config $ServiceName obj= $ServiceAccount start= $startMode | Out-Null
Set-RestartOnFailure $ServiceName

# The data folder made in this run holds only what the installer put there: Administrators own all of it. A data folder
# there before keeps its owners (the service's files among them); the program files were all copied now.
Set-RestrictedAcl -Path $DataDir -ServiceWrite -Everything:$dataDirMade
Set-RestrictedAcl -Path $InstallDir -UsersRead -Everything
if ($secondary.Kind -eq 'SyncedFolder' -and $secondary.Ending -and -not $secondary.GoingWithout) {
    Write-Step 'Giving the service access to the synced folder of the backups'
    Grant-SyncedBackupAccess $secondary.Ending $secondary.Staging $OneDriveAccount
}

if (-not [System.Diagnostics.EventLog]::SourceExists($EventSource)) {
    [System.Diagnostics.EventLog]::CreateEventSource($EventSource, 'Application')
}
if ($secondary.GoingWithout) {
    # A record of who accepted the risk, and when, beyond the console.
    try {
        [System.Diagnostics.EventLog]::WriteEntry($EventSource, "The installer was run by $([Environment]::UserDomainName)\$([Environment]::UserName) with -NoSecondaryBackup: this server keeps every backup on its own disk, with no second copy. If the disk fails, the database and all its backups are lost together.", 'Warning', 4101)
    }
    catch { Write-Warning "The Application event log entry for -NoSecondaryBackup could not be written: $($_.Exception.Message)" }
}

# ---------------------------------------------------------------- database
# Until it stopped, the service could still change the settings (a new database password from System health).
$settings = Read-SettingsFile $settingsPath
$settingsBefore = ConvertTo-SettingTable $settings

$connectionString = $null
$ownerConnectionString = $null
# Only a database made in this run takes the rollout profile: one that was there already keeps its feature switches.
$databaseCreated = $false
if ($CreateDatabase) {
    if (-not $pgBin) { throw 'PostgreSQL client tools (psql.exe) were not found.' }
    if (-not $PostgresSuperuserPassword) { $PostgresSuperuserPassword = Read-Host -AsSecureString "Password for PostgreSQL user '$PostgresSuperuser'" }
    Write-Step "Creating database '$DatabaseName', its owner '$OwnerRole' and the account the server works as, '$AppRole'"
    $appPassword = New-RandomSecret
    $ownerPassword = New-RandomSecret
    $env:PGPASSWORD = [System.Net.NetworkCredential]::new('', $PostgresSuperuserPassword).Password
    try {
        $psql = Join-Path $pgBin 'psql.exe'
        foreach ($account in @(@($OwnerRole, $ownerPassword), @($AppRole, $appPassword))) {
            & $psql -h $PostgresHost -p $PostgresPort -U $PostgresSuperuser -d postgres -v ON_ERROR_STOP=1 -q -c (Get-RoleSql $account[0] $account[1])
            if ($LASTEXITCODE -ne 0) { throw "Creating the database account $($account[0]) failed." }
        }
        $exists = & $psql -h $PostgresHost -p $PostgresPort -U $PostgresSuperuser -d postgres -tAc "SELECT 1 FROM pg_database WHERE datname = '$DatabaseName'"
        if ($exists -ne '1') {
            & $psql -h $PostgresHost -p $PostgresPort -U $PostgresSuperuser -d postgres -v ON_ERROR_STOP=1 -q -c "CREATE DATABASE $DatabaseName OWNER $OwnerRole ENCODING 'UTF8'"
            if ($LASTEXITCODE -ne 0) { throw 'Creating the database failed.' }
            $databaseCreated = $true
        }
        # The accounts' rights: the owner owns everything (a database hc360_app owned before the split included), hc360_app
        # reads and writes rows (hc360-database-roles.sql).
        & $psql -h $PostgresHost -p $PostgresPort -U $PostgresSuperuser -d $DatabaseName -v ON_ERROR_STOP=1 -q -c 'REVOKE ALL ON SCHEMA public FROM PUBLIC;'
        if ($LASTEXITCODE -ne 0) { throw 'Preparing the database failed.' }
        $rolesArguments = Get-RolesSqlArguments $PostgresHost $PostgresPort $PostgresSuperuser $DatabaseName (Join-Path $PSScriptRoot $RolesSqlFile)
        & $psql @rolesArguments
        if ($LASTEXITCODE -ne 0) { throw "Setting up the database accounts ($RolesSqlFile) failed." }
        # Then pg_trgm, as the owner, which owns the database now: a trusted extension, which a database's owner may make.
        # So the owner owns it, as in a database Restore-HC360.ps1 restores, where the owner runs the nightly dump's
        # COMMENT ON EXTENSION pg_trgm. One the superuser made before stays as it is.
        & $psql -h $PostgresHost -p $PostgresPort -U $PostgresSuperuser -d $DatabaseName -v ON_ERROR_STOP=1 -q -c "SET ROLE $OwnerRole; CREATE EXTENSION IF NOT EXISTS pg_trgm;"
        if ($LASTEXITCODE -ne 0) { throw 'Enabling the pg_trgm extension failed.' }
    }
    finally {
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    }
    $connectionString = New-HospitalConnectionString $PostgresHost $PostgresPort $DatabaseName $AppRole $appPassword
    $ownerConnectionString = New-HospitalConnectionString $PostgresHost $PostgresPort $DatabaseName $OwnerRole $ownerPassword
}
elseif ($Standby -and -not $settingsBefore['ConnectionStrings:Hospital']) {
    # The standby's database is a copy of the primary's, with its accounts and its pg_hba.conf and pg_ident.conf: once
    # promoted, it takes the service's Windows account as the primary does, so the connection has no password.
    $connectionString = "Host=$PostgresHost;Port=$PostgresPort;Database=$DatabaseName;Username=hc360_app;Maximum Pool Size=200;Timeout=15;Command Timeout=60"
}
elseif (-not $settingsBefore['ConnectionStrings:Hospital']) {
    throw 'No database is configured yet. Re-run with -CreateDatabase (recommended) or create hc360.settings.json with ConnectionStrings.Hospital.'
}

# ---------------------------------------------------------------- the test restores' account
# Made where PostgreSQL is on this machine and the superuser's password is at hand (-CreateDatabase, or
# -PostgresSuperuserPassword on an upgrade); its setting and password are kept on every run after, while the account
# exists. On another server, which this installer does not manage, it is made by hand (DEPLOYMENT.md section 8).
$restoreConnectionString = $null
$databaseAt = $null
if ($CreateDatabase) {
    $databaseAt = @{ host = $PostgresHost; port = "$PostgresPort"; database = $DatabaseName }
}
elseif (-not $Standby) {
    $shownAt = @(& (Join-Path $InstallDir $ExeName) database sign-in show --data-dir $DataDir)
    if ($LASTEXITCODE -eq 0) { $databaseAt = ($shownAt -join "`n") | ConvertFrom-StringData }
}
$hasRestoreSetting = [bool] (Find-Setting $settings $RestoreSetting)
$restoreStep = Get-RestoreAccountStep $Standby.IsPresent ([bool] ($databaseAt -and (Test-LoopbackHost $databaseAt['host']))) $hasRestoreSetting `
    ([bool] ($PostgresSuperuserPassword -and $pgBin))
if (-not $Standby -and -not $databaseAt) {
    Write-Warning "Where the database is could not be read from $settingsPath, so the account the weekly test restores sign in as is left as it is."
}
elseif ($restoreStep -eq 'remote') {
    if ($hasRestoreSetting) { Write-Host "    The weekly test restores sign in as the account $RestoreSetting names, kept as it is." }
    else {
        Write-Warning "PostgreSQL is on $($databaseAt['host']), not on this machine, so the installer does not make the account the weekly test restores of the backups sign in as: HC360 cannot check that server's disk has room for the restored copy. Make the account there by hand, as docs/deployment/DEPLOYMENT.md says (section 8, 'Test restores'): until then each test restore fails, and says so."
    }
}
elseif ($restoreStep -eq 'keep') {
    Write-Host "    The weekly test restores sign in as the account $RestoreSetting names, kept as it is."
}
elseif ($restoreStep -eq 'ask') {
    Write-Warning "The weekly test restores of the backups need a database account of their own that may create databases ($RestoreRole), and making it needs the PostgreSQL superuser's password: run the installer again with -PostgresSuperuserPassword. Until then each test restore fails, and says so."
}
elseif ($restoreStep -in @('make', 'check')) {
    Write-Step "Setting up '$RestoreRole', the account the weekly test restores of the backups sign in as"
    $restoreServer = $databaseAt['host']
    $restorePort = [int] $databaseAt['port']
    $env:PGPASSWORD = [System.Net.NetworkCredential]::new('', $PostgresSuperuserPassword).Password
    try {
        $psql = Join-Path $pgBin 'psql.exe'
        $roleExists = (& $psql -h $restoreServer -p $restorePort -U $PostgresSuperuser -d postgres -tAc "SELECT 1 FROM pg_roles WHERE rolname = '$RestoreRole'") -eq '1'
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL could not be asked whether the account $RestoreRole exists." }
        # The setting keeps its password while its account exists. A new one is made for a new setting, or for an account
        # PostgreSQL lost (installed again, say): the old password cannot be read back out of the protected setting.
        $restorePassword = if ($restoreStep -eq 'make' -or -not $roleExists) { New-RandomSecret } else { $null }
        # Never echoed: the statement holds the password.
        & $psql -h $restoreServer -p $restorePort -U $PostgresSuperuser -d postgres -v ON_ERROR_STOP=1 -q -c (Get-RestoreRoleSql $RestoreRole $restorePassword $databaseAt['database'])
        if ($LASTEXITCODE -ne 0) { throw "Setting up the database account $RestoreRole failed." }
        if ($restorePassword) {
            $restoreConnectionString = New-RestoreTestConnectionString $restoreServer $restorePort $RestoreRole $restorePassword
            Write-Host "    $RestoreRole may create databases and read PostgreSQL's settings, and nothing else. Its password goes into $RestoreSetting, protected."
        }
        else {
            Write-Host "    $RestoreRole may create databases and read PostgreSQL's settings, and nothing else. $RestoreSetting is kept, with its password."
        }
    }
    catch {
        Write-Warning "$($_.Exception.Message) Until it is set up, each weekly test restore fails, and says so (docs/deployment/DEPLOYMENT.md, section 8, 'Test restores')."
    }
    finally {
        Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- configuration
# The installer's own settings. One the file has changes only when its parameter is given again, so an upgrade keeps the
# port, facility and backup folders as they are; pg_dump follows the newest PostgreSQL found. One it lacks is added.
Write-Step "Configuring $settingsPath"
$changed = @(
    if ($CreateDatabase) { Set-Setting $settings 'ConnectionStrings:Hospital' $connectionString -Replace }
    if ($CreateDatabase) { Set-Setting $settings 'ConnectionStrings:HospitalOwner' $ownerConnectionString -Replace }
    elseif ($connectionString) { Set-Setting $settings 'ConnectionStrings:Hospital' $connectionString }
    Set-Setting $settings 'HealthCare360:HttpsPort' $HttpsPort -Replace:$PSBoundParameters.ContainsKey('HttpsPort')
    Set-Setting $settings 'HealthCare360:PortalHttpsPort' $PortalHttpsPort -Replace:$PSBoundParameters.ContainsKey('PortalHttpsPort')
    Set-Setting $settings 'HealthCare360:DefaultFacilityCode' $FacilityCode -Replace:$PSBoundParameters.ContainsKey('FacilityCode')
    Set-Setting $settings 'HealthCare360:DefaultFacilityName' $FacilityName -Replace:$PSBoundParameters.ContainsKey('FacilityName')
    Set-Setting $settings 'HealthCare360:Backup:Enabled' $true
    Set-Setting $settings 'HealthCare360:Backup:Directory' (Join-Path $DataDir 'backups')
    Set-Setting $settings 'HealthCare360:Backup:SecondaryDirectory' $secondary.Directory -Replace:$secondary.Replace
    if ($secondary.Kind -eq 'SyncedFolder' -or ($secondary.ReplaceKind -and $settingsBefore.ContainsKey('HealthCare360:Backup:SecondaryKind'))) {
        Set-Setting $settings 'HealthCare360:Backup:SecondaryKind' $secondary.Kind -Replace:$secondary.ReplaceKind
    }
    if ($secondary.Kind -eq 'SyncedFolder' -and "$BackupStagingDir".Trim()) { Set-Setting $settings 'HealthCare360:Backup:SyncedFolder:StagingDirectory' $secondary.Staging -Replace }
    if ($pgBin) { Set-Setting $settings 'HealthCare360:Backup:PgDumpPath' (Join-Path $pgBin 'pg_dump.exe') -Replace }
    else { Set-Setting $settings 'HealthCare360:Backup:PgDumpPath' 'pg_dump' }
    # Only when the test restores' account was given a new password: otherwise the setting, and its password, are kept.
    if ($restoreConnectionString) { Set-Setting $settings 'ConnectionStrings:BackupRestoreTest' $restoreConnectionString -Replace }
)
if ($changed) {
    Save-SettingsFile $settings $settingsBefore $changed $settingsPath
    Write-Host "    Set $($changed -join ', ')."
}
else {
    Write-Host '    Nothing to change.'
}

# The database password, and any other secret in the file, is kept protected with DPAPI for this machine, so a copy of
# the file is no use elsewhere (SRS SEC-07). A value carried over from an earlier install is already protected.
$exe = Join-Path $InstallDir $ExeName
& $exe settings protect --data-dir $DataDir | ForEach-Object { Write-Host "    $_" }
if ($LASTEXITCODE -ne 0) { throw "Protecting the secrets in $settingsPath failed (exit code $LASTEXITCODE)." }

# ---------------------------------------------------------------- the hospital CA of another Server Node
# Workstations and lab agents trust only the hospital CA they pinned. A warm standby or replacement hardware that has it
# serves them as the first server did, with a certificate of its own issued by that CA (SRS DED-20). The service is
# stopped here, so it issues that certificate when it starts.
if ($HospitalCaFile) {
    Write-Step "Installing the hospital CA from $HospitalCaFile"
    if (-not $HospitalCaPassword) { $HospitalCaPassword = Read-Host -AsSecureString 'Password of the CA file' }
    $env:HC360_CA_PASSWORD = [System.Net.NetworkCredential]::new('', $HospitalCaPassword).Password
    try {
        & $exe certificates import-ca --in $HospitalCaFile --data-dir $DataDir | ForEach-Object { Write-Host "    $_" }
        if ($LASTEXITCODE -ne 0) { throw "The hospital CA could not be installed from $HospitalCaFile (exit code $LASTEXITCODE)." }
    }
    finally {
        Remove-Item Env:\HC360_CA_PASSWORD -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- disk encryption, no longer checked
# HC360 does not require BitLocker (docs/security/SECURITY.md, "Disk encryption"). Earlier builds registered a daily
# check of it, whose command the server no longer has, and kept what it found in config\disk-encryption.json.
Get-ScheduledTask -TaskName 'HC360 disk encryption check' -TaskPath '\HyFib\' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
Remove-Item -LiteralPath (Join-Path $DataDir 'config\disk-encryption.json') -Force -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- HC360 Desktop for the workstations (SRS DED-18)
# Workstations update themselves from the server, which needs HC360 Desktop's package for that: the one the release has
# beside the server package. The server checks HyFib's signature before it takes the package in, and nothing changes
# when it refuses one: the workstations then keep their version until Install-HC360Desktop.ps1 upgrades them.
if (-not $DesktopPackage) { $DesktopPackage = Find-DesktopPackage $PackagePath }
if ($DesktopPackage) {
    Write-Step "Offering $(Split-Path -Leaf $DesktopPackage) to the workstations"
    & $exe desktop publish --package $DesktopPackage --data-dir $DataDir | ForEach-Object { Write-Host "    $_" }
    switch ($LASTEXITCODE) {
        0 { }
        2 { Write-Warning 'The server does not offer this HC360 Desktop package to workstations (the reason is above). Upgrade them with Install-HC360Desktop.ps1, or offer a signed package later with: HyFib.HealthCare360.Server.exe desktop publish --package <zip>' }
        default { Write-Warning "The HC360 Desktop package could not be offered to workstations (exit code $LASTEXITCODE)." }
    }
}
else {
    Write-Host '==> No HC360 Desktop package beside the server package: workstations are not offered an update. Offer one with: HyFib.HealthCare360.Server.exe desktop publish --package <zip>' -ForegroundColor Cyan
}

# ---------------------------------------------------------------- firewall
if (-not $SkipFirewall) {
    Write-Step 'Configuring Windows Firewall (Private and Domain networks only)'
    Set-HC360Firewall -HttpsPort $HttpsPort -PortalHttpsPort $PortalHttpsPort -Program (Join-Path $InstallDir $ExeName) `
        -LabPorts $LabPorts -LabAnalyserAddresses $LabAnalyserAddresses
}

# ---------------------------------------------------------------- always-on server
if (-not $SkipPowerTuning) {
    Write-Step 'Tuning power settings for an always-on server'
    if (Set-AlwaysOnPower) {
        Write-Host '    The server will not sleep, hibernate, stop its disk or save power on its WiFi adapter, on mains or on the UPS''s battery.'
    }
    Set-AdapterAlwaysOn @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue)
    Set-UpdateActiveHours $UpdateActiveHoursStart $UpdateActiveHoursEnd
    Write-Host ("    Windows Update will not restart the server between {0:00}:00 and {1:00}:00." -f $UpdateActiveHoursStart, $UpdateActiveHoursEnd)
}

# ---------------------------------------------------------------- start and verify
if ($Standby) {
    Write-Step 'Leaving HyFib HealthCare360 stopped and disabled: this is a warm standby'
    $ready = $false
}
elseif ($NoStart) {
    Write-Step 'Leaving HyFib HealthCare360 stopped (-NoStart): run the installer again once its settings are in place'
    $ready = $false
}
else {
    Write-Step 'Starting HyFib HealthCare360'
    Start-Service -Name $ServiceName
    $ready = Wait-ServerReady -Port $HttpsPort
    if (-not $ready) {
        Write-Warning "The service was not ready, up and reaching the database, within 3 minutes. Check $DataDir\logs and the Windows Application event log."
    }
}

# ---------------------------------------------------------------- the rollout profile (MODULE-ROLLOUT-PLAN.md, section 3.5)
# A database made in this run starts with the profile's feature switches only. They are set once the server has made its
# tables, and before the service changes how it signs in to the database: the command signs in as the settings say now.
$rolloutWarning = $null
switch (Get-RolloutProfileStep ([bool] $RolloutProfile) $databaseCreated $ready) {
    'apply' {
        Write-Step "Setting the feature switches as the rollout profile $(Split-Path -Leaf $RolloutProfile) has them"
        & $exe features apply --profile $RolloutProfile | ForEach-Object { Write-Host "    $_" }
        if ($LASTEXITCODE -ne 0) {
            $rolloutWarning = "The rollout profile was not applied (exit code $LASTEXITCODE, the reason is above): every feature switch is at its default, on. Before anyone uses HC360, turn off in Hospital setup > Features what $(Split-Path -Leaf $RolloutProfile) does not list."
            Write-Warning $rolloutWarning
        }
    }
    'not-ready' {
        $rolloutWarning = "The server was not ready, so the rollout profile was not applied: every feature switch is at its default, on. Once HC360 runs, turn off in Hospital setup > Features what $(Split-Path -Leaf $RolloutProfile) does not list."
        Write-Warning $rolloutWarning
    }
    'keep' {
        Write-Warning "The database $DatabaseName was there already, so it keeps its feature switches: the rollout profile was not applied. Hospital setup > Features changes them."
    }
}

# ---------------------------------------------------------------- database sign-in
# The service signs in to PostgreSQL with its Windows account (SSPI), and the settings file then holds no database
# password (ASVS V13.2.1). The switch is made only once the server has started as it was, so an upgrade's database changes
# are done first. Then the server must reach the database within 3 minutes, or the settings file, pg_hba.conf and
# pg_ident.conf go back as they were, and the service signs in with its password as before.
Write-Step 'Checking how the service signs in to the database'
$signIn = $null
$postgres = $null
if ($Standby) {
    Write-Host '    A standby: its database, pg_hba.conf and pg_ident.conf are copies of the primary''s, and are left as they are.'
}
else {
    $shown = @(& $exe database sign-in show --data-dir $DataDir)
    if ($LASTEXITCODE -eq 0) { $signIn = ($shown -join "`n") | ConvertFrom-StringData }
    else { Write-Warning 'The database sign-in could not be read from the settings file, so it is left as it is.' }
}
if ($signIn -and $signIn['on-this-machine'] -ne 'yes') {
    Write-Host "    PostgreSQL is reached at $($signIn['host']), not on this machine: the service signs in with its password."
}
elseif ($signIn) {
    $postgres = Find-PostgresService ([int] $signIn['port'])
    if (-not $postgres) { Write-Warning "No PostgreSQL service on this machine listens on port $($signIn['port']), so the database sign-in is left as it is." }
}

if ($NoStart) {
    # Changing it means stopping and starting the server: it waits until the server has started with its own settings.
    if ($postgres) { Write-Host '    Left as it is (-NoStart): run the installer again without -NoStart, once the settings are in place, to change it.' }
}
elseif ($postgres) {
    $role = $signIn['username']
    $databasePort = [int] $signIn['port']
    $withPassword = $signIn['sign-in'] -eq 'password'
    $hbaBefore = Read-TextLines $postgres.HbaFile
    $identBefore = Read-TextLines $postgres.IdentFile
    if ($DatabaseSignIn -eq 'Windows') {
        $hbaAfter = Set-HbaBlock $hbaBefore $role 'hc360'
        $identAfter = Set-IdentBlock $identBefore 'hc360' (ConvertTo-SspiName $ServiceAccount) $role
    }
    else {
        $hbaAfter = Remove-InstallerBlock $hbaBefore 'pg_hba.conf'
        $identAfter = Remove-InstallerBlock $identBefore 'pg_ident.conf'
    }
    $filesChange = ($hbaAfter -join "`n") -cne ($hbaBefore -join "`n") -or ($identAfter -join "`n") -cne ($identBefore -join "`n")

    if ($DatabaseSignIn -eq 'Windows' -and $withPassword -and -not $ready) {
        Write-Warning 'The service still signs in to the database with its password: it is switched to its Windows account only once the server is ready. Run the installer again when it is.'
    }
    elseif ($DatabaseSignIn -eq 'Windows' -and $withPassword) {
        Write-Step 'Switching the service to sign in to the database with its Windows account'
        $saved = Save-SignInFiles @($settingsPath, $postgres.HbaFile, $postgres.IdentFile)
        $switched = $false
        try {
            Stop-HC360Service
            Write-TextLines $postgres.HbaFile $hbaAfter
            Write-TextLines $postgres.IdentFile $identAfter
            & $exe database sign-in windows --data-dir $DataDir | ForEach-Object { Write-Host "    $_" }
            if ($LASTEXITCODE -ne 0) { throw "The settings file could not be changed (exit code $LASTEXITCODE)." }
            Restart-Postgres $postgres $databasePort
            Start-Service -Name $ServiceName
            $switched = Wait-ServerReady -Port $HttpsPort
            if (-not $switched) { throw 'The server did not reach the database with its Windows account within 3 minutes.' }
        }
        catch {
            Write-Warning "$($_.Exception.Message) Putting the settings file, pg_hba.conf and pg_ident.conf back as they were: the service signs in with its password, as before. $DataDir\logs says why the Windows sign-in failed."
            # The files go back even when the service does not stop: it reads its settings only when it starts.
            try { Stop-HC360Service } catch { Write-Warning "The service did not stop: $($_.Exception.Message)" }
            try { Restore-SignInFiles $saved }
            finally {
                try { Restart-Postgres $postgres $databasePort } finally { Start-Service -Name $ServiceName }
            }
            $ready = Wait-ServerReady -Port $HttpsPort
        }
        if ($switched) {
            Write-Host "    The service signs in to the database with its Windows account ($ServiceAccount): the settings file holds no database password."
            if ($PostgresSuperuserPassword -and $pgBin) {
                try {
                    Invoke-SuperuserSql $signIn['host'] $databasePort "ALTER ROLE $role PASSWORD NULL"
                    Write-Host "    The database account $role has no password any more."
                }
                catch {
                    Write-Warning "The old password of $role could not be removed ($($_.Exception.Message)). PostgreSQL no longer accepts it anyway: it takes that account only from this service's Windows account."
                }
            }
            else {
                Write-Host "    PostgreSQL no longer accepts the old password of ${role}: it takes that account only from this service's Windows account."
            }
        }
    }
    elseif ($DatabaseSignIn -eq 'Password' -and -not $withPassword) {
        if (-not $pgBin) { throw 'PostgreSQL client tools (psql.exe) were not found, so the database account cannot be given a password.' }
        Write-Step 'Switching the service to sign in to the database with a password'
        # The rules that take only the Windows account go last, once the settings file holds the password: until then the
        # service can still sign in as it did. If the server then does not reach the database, the files go back, and
        # the service signs in with its Windows account as before; the account's new password is then never used.
        if (-not $PostgresSuperuserPassword) { $PostgresSuperuserPassword = Read-Host -AsSecureString "Password for PostgreSQL user '$PostgresSuperuser'" }
        $appPassword = New-RandomSecret
        $saved = Save-SignInFiles @($settingsPath, $postgres.HbaFile, $postgres.IdentFile)
        Stop-HC360Service
        try {
            Invoke-SuperuserSql $signIn['host'] $databasePort "ALTER ROLE $role PASSWORD '$appPassword'"
            $env:HC360_DATABASE_PASSWORD = $appPassword
            & $exe database sign-in password --data-dir $DataDir | ForEach-Object { Write-Host "    $_" }
            if ($LASTEXITCODE -ne 0) { throw "The settings file could not be changed (exit code $LASTEXITCODE)." }
            Write-TextLines $postgres.HbaFile $hbaAfter
            Write-TextLines $postgres.IdentFile $identAfter
            Restart-Postgres $postgres $databasePort
            Start-Service -Name $ServiceName
            $ready = Wait-ServerReady -Port $HttpsPort
            if (-not $ready) { throw 'The server did not reach the database with its new password within 3 minutes.' }
            Write-Host '    The service signs in to the database with its password, protected in the settings file.'
        }
        catch {
            Write-Warning "$($_.Exception.Message) Putting the settings file, pg_hba.conf and pg_ident.conf back as they were: the service signs in with its Windows account, as before. $DataDir\logs says why."
            try { Stop-HC360Service } catch { Write-Warning "The service did not stop: $($_.Exception.Message)" }
            try { Restore-SignInFiles $saved }
            finally {
                try { Restart-Postgres $postgres $databasePort } finally { Start-Service -Name $ServiceName }
            }
            $ready = Wait-ServerReady -Port $HttpsPort
        }
        finally {
            Remove-Item Env:\HC360_DATABASE_PASSWORD -ErrorAction SilentlyContinue
        }
    }
    elseif ($filesChange) {
        # pg_hba.conf or pg_ident.conf lost the block (PostgreSQL reinstalled, say), or still has one it no longer needs.
        Write-Step 'Writing the database sign-in rules again'
        Stop-HC360Service
        try {
            Write-TextLines $postgres.HbaFile $hbaAfter
            Write-TextLines $postgres.IdentFile $identAfter
            Restart-Postgres $postgres $databasePort
        }
        finally {
            Start-Service -Name $ServiceName
        }
        $ready = Wait-ServerReady -Port $HttpsPort
        if (-not $ready) { Write-Warning "The service was not ready, up and reaching the database, within 3 minutes. Check $DataDir\logs." }
    }
    else {
        $how = if ($withPassword) { 'with its password' } else { "with its Windows account ($ServiceAccount)" }
        Write-Host "    The service signs in to the database $how."
    }
}

# ---------------------------------------------------------------- database restarts
# A standby's PostgreSQL needs starting again after a crash as much as the primary's.
if ($Standby) { $postgres = $localPostgres }
# Windows restarts a service whose process ends unexpectedly. PostgreSQL's service process (pg_ctl) reports a clean stop
# even when the database itself crashes or is killed, so Windows would then leave it stopped: the watchdog task checks
# every minute, as SYSTEM, and starts it again when its data folder says it was not shut down cleanly (SRS DED-01,
# REL-01). Someone who stops PostgreSQL shuts it down cleanly, and it stays stopped.
if ($postgres) {
    Write-Step "Having Windows start PostgreSQL ($($postgres.Name)) again when it fails"
    Set-RestartOnFailure $postgres.Name
    $watchArguments = "database watchdog --service `"$($postgres.Name)`" --pgdata `"$($postgres.DataDirectory.TrimEnd('\'))`" --data-dir `"$($DataDir.TrimEnd('\'))`""
    $watchAction = New-ScheduledTaskAction -Execute $exe -Argument $watchArguments
    $watchTriggers = New-EveryMinuteTriggers
    $watchPrincipal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $watchSettings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
    Register-ScheduledTask -TaskName 'HC360 database watchdog' -TaskPath '\HyFib\' -Action $watchAction -Trigger $watchTriggers `
        -Principal $watchPrincipal -Settings $watchSettings -Force `
        -Description 'Starts PostgreSQL again when it stopped without being shut down, for HyFib HealthCare360 (SRS DED-01).' | Out-Null

    # One check now, as SYSTEM, to see that the task can read the PostgreSQL service and its data folder.
    $watchRecord = Join-Path $DataDir 'config\database-watchdog.json'
    $since = Get-Date
    Start-ScheduledTask -TaskName 'HC360 database watchdog' -TaskPath '\HyFib\'
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and -not ((Test-Path -LiteralPath $watchRecord) -and (Get-Item -LiteralPath $watchRecord).LastWriteTime -ge $since)) {
        Start-Sleep -Seconds 2
    }
    if ((Test-Path -LiteralPath $watchRecord) -and (Get-Item -LiteralPath $watchRecord).LastWriteTime -ge $since) {
        $watched = Get-Content -LiteralPath $watchRecord -Raw | ConvertFrom-Json
        if ($watched.clusterState -eq 'Unknown') {
            Write-Warning "The database watchdog cannot read PostgreSQL's data folder ($($postgres.DataDirectory)) as SYSTEM, so it cannot tell a clean stop from a crash: it starts PostgreSQL whenever it finds it stopped. To keep PostgreSQL stopped, set its service to start manually first."
        }
        else {
            Write-Host "    The database watchdog checks PostgreSQL every minute."
        }
    }
    else {
        Write-Warning "The 'HC360 database watchdog' scheduled task did not run within a minute. Check it in Task Scheduler (HyFib folder): System health warns until it runs."
    }
}

# ---------------------------------------------------------------- the certificate probe (SRS DED-04)
# Every day HC360's own program checks, as SYSTEM, the staff address as the workstations and lab agents do: against the
# hospital CA whose fingerprint is printed below, which they pin. Run apart from the server, it still tells when HC360 is
# down or cannot send its own alerts, and when what the devices are served is not what the server holds; what needs
# attention goes to the Application event log, where monitoring tools read it. An hour after Windows Update may last
# restart the server, or once it starts when it was off then. A standby serves nothing until a failover, when this
# installer runs there again without -Standby.
$caPath = Join-Path $DataDir 'certs\hc360-hospital-ca.crt'
$caFingerprint = if (Test-Path -LiteralPath $caPath) { Get-CertificateFingerprint $caPath } else { $null }
if ($Standby) {
    $probeTask = Get-ScheduledTask -TaskName 'HC360 certificate probe' -TaskPath '\HyFib\' -ErrorAction SilentlyContinue
    if ($probeTask) {
        $probeTask | Unregister-ScheduledTask -Confirm:$false
        Write-Host '    The daily certificate probe is removed: a standby serves nothing until a failover.'
    }
}
elseif ($caFingerprint -and -not $NoStart) {
    Write-Step 'Registering the daily certificate probe'
    $probeAddress = "https://$($env:COMPUTERNAME.ToLowerInvariant()):$HttpsPort/"
    $probeAt = '{0:00}:10' -f (($UpdateActiveHoursStart + 1) % 24)
    $pinnedBefore = Register-CertificateProbe $exe $probeAddress $caFingerprint $probeAt
    if ($pinnedBefore -and $pinnedBefore -ne $caFingerprint) {
        $previousCaPath = Join-Path $DataDir 'certs\hc360-hospital-ca-previous.crt'
        if ((Test-Path -LiteralPath $previousCaPath) -and (Get-CertificateFingerprint $previousCaPath) -eq $pinnedBefore) {
            Write-Host '    The hospital CA was switched to the next one (certificates switch-ca): the probe now checks for the new CA.'
        }
        else {
            $wasPinned = ($pinnedBefore -split '(.{4})' | Where-Object { $_ }) -join ' '
            $isNow = ($caFingerprint -split '(.{4})' | Where-Object { $_ }) -join ' '
            Write-Warning "The certificate probe checked for the hospital CA ${wasPinned}, but the server's CA is ${isNow}: devices that pinned the first do not connect. If the CA was replaced (certificates new-ca), or made again because its files were lost, set every device up again (docs/deployment/CA-ROLLOVER.md). The probe now checks for the server's CA."
        }
    }
    if (-not $ready) {
        Write-Host "    It checks $probeAddress every day at $probeAt."
    }
    else {
        $probed = Invoke-CertificateProbeTask
        if ($null -eq $probed) {
            Write-Warning "The 'HC360 certificate probe' scheduled task did not end within two minutes. Check it in Task Scheduler (HyFib folder)."
        }
        elseif ($probed -eq 0) {
            Write-Host "    It found the certificate devices are served good, and checks $probeAddress again every day at $probeAt."
        }
        elseif ($probed -eq 1 -or $probed -eq 2) {
            Write-Warning "The certificate probe found what needs attention in what $probeAddress serves, and wrote it to the Application event log:"
            & $exe certificates probe $probeAddress --ca-fingerprint $caFingerprint | ForEach-Object { Write-Host "    $_" }
        }
        else {
            Write-Warning ("The 'HC360 certificate probe' scheduled task did not run the probe (result 0x{0:X8}). Check it in Task Scheduler (HyFib folder)." -f $probed)
        }
    }
}

if ($caFingerprint) {
    $grouped = ($caFingerprint -split '(.{4})' | Where-Object { $_ }) -join ' '
    Write-Host ''
    Write-Host 'Hospital CA fingerprint (staff compare this when setting up HC360 Desktop):' -ForegroundColor Green
    Write-Host "    $grouped"
}

# What the installer and the server it ran wrote into a data folder made in this run (settings, keys, certificates): an
# administrator's own account owns it when User Account Control is off, so Administrators own it from now on.
if ($dataDirMade) {
    icacls.exe $DataDir /setowner '*S-1-5-32-544' /T /C /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Warning "Administrators could not be made the owner of everything in $DataDir (icacls exit code $LASTEXITCODE): run icacls ""$DataDir"" /setowner *S-1-5-32-544 /T /C." }
}

$initialPassword = Join-Path $DataDir 'initial-admin-password.txt'
if (Test-Path $initialPassword) {
    Write-Host ''
    Write-Host 'First-time administrator sign-in:' -ForegroundColor Yellow
    Get-Content $initialPassword | ForEach-Object { Write-Host "    $_" }
    Write-Host "    Sign in and set a new password: HC360 then deletes $initialPassword." -ForegroundColor Yellow
    Write-Host '    Never open that folder in File Explorer: Continue there gives your own account full control of it, for good. Use PowerShell as Administrator.' -ForegroundColor Yellow
}

# The warnings once more, where the operator reads the result: the missing second copy's last, just above it.
if ($rolloutWarning) { Write-Warning $rolloutWarning }
if ($secondary.GoingWithout) { Write-NoSecondaryBackupWarning }
Write-Host ''
if ($Standby) {
    Write-Host "HyFib HealthCare360 is installed as a warm standby: its service is disabled, and starts only after a failover." -ForegroundColor Green
    Write-Host '    docs/deployment/DEPLOYMENT.md, "Failing over to the standby", has the steps. Upgrade this machine with -Standby whenever the primary is upgraded.'
    if (-not (Test-Path -LiteralPath $caPath)) {
        Write-Warning "This standby has no hospital CA yet: after a failover every workstation would have to be set up again. Export it on the primary ('certificates export-ca') and run the installer again with -Standby -HospitalCaFile."
    }
}
elseif ($NoStart) {
    Write-Host 'HyFib HealthCare360 is installed, and its service is stopped and does not start with Windows (-NoStart).' -ForegroundColor Green
    Write-Host 'Put its settings in place, then run this installer again without -NoStart: it starts the service and has it start with Windows.' -ForegroundColor Green
}
else {
    Write-Host "HyFib HealthCare360 is available at https://$($env:COMPUTERNAME):$HttpsPort/" -ForegroundColor Green
    Write-Host "The patient portal is at https://$($env:COMPUTERNAME):$PortalHttpsPort/portal/" -ForegroundColor Green
}
