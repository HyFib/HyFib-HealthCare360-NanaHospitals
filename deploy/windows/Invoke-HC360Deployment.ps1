#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    The guided installer: sets up the HC360 Server Node step by step, in the order of the go-live checklist, and keeps a
    record of every step. With -Mode Update, puts a newer build on a server that runs HC360 already, in one go.

.DESCRIPTION
    Runs, in order, the steps of docs/deployment/NANA-THENI-GO-LIVE-CHECKLIST.md that a script can do on the server, and
    asks the operator before each one. The release's own scripts do the installing (Install-PostgreSQL.ps1,
    Install-HC360Server.ps1), exactly as when they are run by hand: this script keeps the order, checks each result, and
    stops at the first step that does not pass.

    For the hospital's server (-Mode Live):
      release        Checks the release files against SHA256SUMS.txt, and the hospital bundle's installers against
                     prerequisites\SHA256SUMS.txt. For a live server, checks too that HC360 Desktop's package is signed
                     with a key this release trusts: an unsigned build installs a test server, never the live one. Records
                     that the operator compared the values with the ones HyFib sent another way (checklist A5, D1).
      preflight      Runs Test-HC360ServerNode.ps1, and stops on a Fail. The server keeps the name this computer has: it
                     goes into HC360's certificate, the workstation kit and every workstation's set-up, so once HC360 is
                     installed the guided installer stops if the name has changed.
      postgresql     Installs PostgreSQL with Install-PostgreSQL.ps1 unless it is installed, from the bundle's installer
                     when it has one (no internet needed), measures how fast the disk commits (pg_test_fsync), and runs the
                     preflight again for wal_sync_method (D2 to D4).
      guard          Stops while anything of an earlier installation is here: the HC360 service, its data folder, an
                     hc360 database, or, for a live server, the machine variable that switches demonstration data on. It
                     removes nothing: a test server is removed as LOAD-TESTS.md, "Removing the test server", says (E6).
      install        Runs Install-HC360Server.ps1 -CreateDatabase, with the second copy of the backups in the hospital's
                     OneDrive folder (or -SecondaryBackupDir's USB disk or NAS share), and records the hospital CA
                     fingerprint (F1). The new database starts with the feature switches of the first wave's rollout
                     profile only (rollout\nana-theni\wave-0.json beside this script, or -RolloutProfile;
                     docs/deployment/MODULE-ROLLOUT-PLAN.md).
      verify         Checks that HC360 answers /health/ready (waiting up to 10 minutes: its first start migrates the
                     database), the service, the firewall rules, the .NET runtime the server carries, and the variable (F2).
      restart        Restarts Windows, which the network cards' power setting waits for (F3).
      after-restart  Checks that HC360 started with Windows, the scheduled tasks' results and the network cards (F3).
      kit            Makes the workstation kit beside the package: the HC360 Desktop and lab agent packages, the bundle's
                     WebView2 installer, and the command for each kind of workstation with the server's address and the
                     CA fingerprint filled in.
      handover       Lists what is done by hand next: the first sign-in, the alerts, the backups and the rest (G to L).

    For the load test's server (-Mode TestServer; LOAD-TESTS.md, checklist E1): the same steps up to install, which
    passes -NoSecondaryBackup and no rollout profile (the load test needs every department), then switches
    demonstration data on and two-step verification off in the settings file and restarts HC360; then verify, and a
    handover with the load test's steps and the removal that follows them.

    For a server that runs HC360 already (-Mode Update), the live one or a test server, asked once and not before each step:
      server         Reads which build runs, and whether it is the live server or a test server (demonstration data, in
                     its settings). Stops, with nothing changed, on a warm standby, one server of several, an older build
                     than the one that runs, or too little free space.
      release        Checks the release files as above; a live server only from a signed release.
      update         Keeps the program files that run now in Server.previous, beside them, runs Install-HC360Server.ps1 as an
                     upgrade (DEPLOYMENT.md section 7: the settings and data stay, and the new version backs the database
                     up before it changes it), and waits until HC360 answers and says it is the new build. When it
                     does not, puts the program files of before back and starts them.
      verify         The checks after an installation, above.
      desktop        Updates HC360 Desktop where it is installed on this computer. It closes it for whoever has it open,
                     terminal users included, and says so: each opens it again.
      updater        Puts HC360-Setup in Program Files as "Update HealthCare360" in the Start menu, for the next update.
      handover       Says which build runs now.

    The record (-RecordDir) holds deployment-state.json (update-state.json for an update), with each step's result, when, and who ran it, and in evidence\
    the checksum results, the preflight reports, pg_test_fsync's figures, the checks and the CA fingerprint. It holds no
    password: the installers' screen output, which shows the first administrator password, is not written to it. It names
    this machine and its addresses, and holds no patient data: keep it with the site's records.

    Run it again at any time: it goes on from the first step not done, and runs again a step that did not pass. -Plan
    lists the steps and what each has done, and changes nothing.

.EXAMPLE
    .\Invoke-HC360Deployment.ps1 -Plan

.EXAMPLE
    # The second copy of the backups in the hospital's OneDrive folder, set up first (DEPLOYMENT.md section 8): these are
    # the defaults
    .\Invoke-HC360Deployment.ps1 -ConcurrentUsers 40 -SyncedBackupDir 'D:\OneDrive - Nana Hospitals\HC360-Backups' -BackupStagingDir 'D:\HC360-Staging' -OneDriveAccount "$env:COMPUTERNAME\hc360backup"

.EXAMPLE
    # A USB disk or a NAS share in place of the OneDrive folder
    .\Invoke-HC360Deployment.ps1 -ConcurrentUsers 40 -SecondaryBackupDir 'E:\HC360-Backups'

.EXAMPLE
    # The load test's server, removed afterwards as LOAD-TESTS.md says, before the live installation
    .\Invoke-HC360Deployment.ps1 -Mode TestServer

.EXAMPLE
    # A newer build on a server that runs HC360 already, as HC360-Setup.exe does it
    .\Invoke-HC360Deployment.ps1 -Mode Update
#>
[CmdletBinding()]
param(
    # Live: the hospital's server. TestServer: a server for the load test, with demonstration data (LOAD-TESTS.md).
    # Update: a newer build on either, once HC360 is installed.
    [ValidateSet('Live', 'TestServer', 'Update')] [string] $Mode = 'Live',
    # For an update: go ahead without asking. HC360-Setup.exe gives it once the operator has given it the SHA-256 HyFib
    # sent, and the bundle's zip matched it.
    [switch] $Confirmed,
    # The name the workstations reach the server by: this computer's own name, which it keeps (it is not renamed). Given,
    # it must be this computer's name: a check that the installation runs on the computer meant.
    [string] $ComputerName = $env:COMPUTERNAME,
    # The most staff using HC360 at once, for the preflight's sizing.
    [ValidateRange(1, 1000)] [int] $ConcurrentUsers = 40,
    [string] $FacilityCode = 'NH',
    [string] $FacilityName = 'Nana Hospitals',
    # The second copy of the backups, for a live server: a USB disk or a NAS share, never this server's own disk, in place
    # of the OneDrive folder below.
    [string] $SecondaryBackupDir,
    # By default, as the hospital answered on 5 December 2026 (no USB disk or NAS): the folder the OneDrive client syncs on
    # this server, the staging folder on its drive and the Windows account OneDrive runs as, Install-HC360Server.ps1's
    # -SyncedBackupDir, -BackupStagingDir and -OneDriveAccount (DEPLOYMENT.md section 8, "Backups in the hospital's
    # OneDrive folder").
    [string] $SyncedBackupDir = 'D:\OneDrive - Nana Hospitals\HC360-Backups',
    [string] $BackupStagingDir = 'D:\HC360-Staging',
    [string] $OneDriveAccount = "$env:COMPUTERNAME\hc360backup",
    # The rollout profile a live server's new database starts with (docs/deployment/MODULE-ROLLOUT-PLAN.md, section 3.5):
    # by default the first wave's, rollout\nana-theni\wave-0.json beside this script; '' for none, every feature switch at
    # its default. The load test's server takes none unless one is given.
    [string] $RolloutProfile,
    [ValidateSet('16', '17', '18')] [string] $PostgresVersion = '17',
    # The oldest .NET runtime the server may carry: the security release of 10 November 2026.
    [version] $MinimumRuntime = '10.0.15',
    # Where the record goes: deployment-state.json, and the evidence in evidence\. By default deployment-record, beside
    # the package's deploy folder.
    [string] $RecordDir,
    # Where the workstation kit goes (live server). By default workstation-kit, beside the package's deploy folder.
    [string] $KitDir,
    # Lists the steps and what each has done, and changes nothing.
    [switch] $Plan,
    # Starts a new record; the old one is kept under a new name.
    [switch] $Reset
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Whether the record and the kit were given a folder of their own (-RecordDir, -KitDir), before the defaults below.
$recordDirGiven = [bool] $RecordDir
# Whether a rollout profile was named, '' (none) included, before the default below.
$rolloutProfileGiven = $PSBoundParameters.ContainsKey('RolloutProfile')
$kitDirGiven = [bool] $KitDir
# Here, not as the parameters' defaults: Windows PowerShell leaves $PSScriptRoot empty while it reads the parameters of a
# script run with -File, as HC360-Setup.exe runs this one.
if (-not $RecordDir) { $RecordDir = Join-Path $PSScriptRoot '..\deployment-record' }
if (-not $KitDir) { $KitDir = Join-Path $PSScriptRoot '..\workstation-kit' }
# Full paths, a relative one read from the current location (as PowerShell, not .NET, sees it).
$RecordDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($RecordDir)
$KitDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($KitDir)
$DataDir = Join-Path $env:ProgramData 'HyFib\HealthCare360'
$InstallDir = Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server'
$ServiceName = 'HC360Server'
$SeedVariable = 'HC360_HealthCare360__SeedDemoData'
$ServerTasks = @('HC360 database watchdog', 'HC360 certificate probe')
$EvidenceDir = Join-Path $RecordDir 'evidence'
# How long the checks after the installation wait for HC360 to answer /health/ready.
$ReadyMinutes = 10
# How long an update waits: the new version backs the database up, then changes it, before it answers.
$UpdateMinutes = 30
# The program files an update replaced, beside the server's: what it puts back when the new ones do not run.
$PreviousDir = Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server.previous'
$ServerExe = 'HyFib.HealthCare360.Server.exe'
$DesktopDir = Join-Path $env:ProgramFiles 'HyFib\HC360 Desktop'
$UpdaterDir = Join-Path $env:ProgramFiles 'HyFib\HC360 Update'
# The program files this package brings.
$PackageServerDir = Join-Path $PSScriptRoot '..\server'
# The port HC360 answers on: its settings' for an update.
$script:HttpsPort = 7360
# What an update found on this server (Get-UpdateFacts).
$script:UpdateFacts = $null
$script:PostgresPassword = $null
$script:DeploymentState = $null
$script:Operator = $null

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

# ---------------------------------------------------------------- what each step decides (no side effects)

# What gives Install-HC360Server.ps1 the second copy of the backups on a live server: the USB disk or NAS share when one
# is given; otherwise the folder OneDrive syncs, with its staging folder and OneDrive's account.
function Get-SecondCopyParameters([string] $SecondaryBackupDir, [string] $SyncedBackupDir, [string] $BackupStagingDir, [string] $OneDriveAccount) {
    if ($SecondaryBackupDir) { return @{ SecondaryBackupDir = $SecondaryBackupDir } }
    $parameters = @{ SyncedBackupDir = $SyncedBackupDir }
    if ($BackupStagingDir) { $parameters['BackupStagingDir'] = $BackupStagingDir }
    if ($OneDriveAccount) { $parameters['OneDriveAccount'] = $OneDriveAccount }
    return $parameters
}

# What gives Install-HC360Server.ps1 its rollout profile: the one named ('' for none); otherwise, for a live server, the
# first wave's, beside this script (the release's deploy folder) or in the repository's deploy\rollout. $null when a
# live server's is not there. The load test's server takes none unless one is named: its journeys need every department.
function Get-RolloutProfileParameters([string] $Mode, [bool] $Given, [string] $RolloutProfile, [string] $ScriptRoot) {
    if ($Given) {
        if ($RolloutProfile) { return @{ RolloutProfile = $RolloutProfile } }
        return @{}
    }
    if ($Mode -ne 'Live') { return @{} }
    foreach ($folder in @((Join-Path $ScriptRoot 'rollout'), (Join-Path $ScriptRoot '..\rollout'))) {
        $firstWave = Join-Path $folder 'nana-theni\wave-0.json'
        if (Test-Path -LiteralPath $firstWave -PathType Leaf) { return @{ RolloutProfile = [System.IO.Path]::GetFullPath($firstWave) } }
    }
    return $null
}

# Why the second copy's parameters do not go together; $null when they do. $OneDriveGiven names the OneDrive folder's
# parameters given on the command line, not left at their defaults.
function Get-SecondCopyProblem([bool] $SecondaryGiven, [string] $SecondaryBackupDir, [string[]] $OneDriveGiven, [string] $SyncedBackupDir) {
    $given = @($OneDriveGiven | Where-Object { $_ })
    if ($SecondaryGiven -and -not $SecondaryBackupDir) {
        return '-SecondaryBackupDir needs a USB disk or a NAS share. Leave it out for the hospital''s OneDrive folder.'
    }
    if ($SecondaryGiven -and $given.Count -gt 0) {
        return "-SecondaryBackupDir (a USB disk or NAS share) and $(($given | ForEach-Object { "-$_" }) -join ', ') (the folder OneDrive syncs) are two kinds of second copy of the backups: give one."
    }
    if (-not $SecondaryGiven -and -not $SyncedBackupDir) {
        return 'Give -SyncedBackupDir the folder OneDrive syncs, or -SecondaryBackupDir a USB disk or a NAS share: a live server keeps a second copy of its backups.'
    }
    return $null
}

# The steps for a mode, in order: an id, what the operator is asked to run, the checklist steps it covers, and the
# function that runs it.
function Get-DeploymentSteps([string] $Mode) {
    $steps = New-Object System.Collections.Generic.List[object]
    if ($Mode -eq 'Update') {
        # What comes after HC360 itself is updated (Extra) stops nothing when it does not pass: HC360 runs by then.
        $steps.Add([pscustomobject]@{ Id = 'server'; Title = 'Read which build this server runs'; Checklist = '-'; Action = 'Invoke-UpdateServerStep'; Extra = $false })
        $steps.Add([pscustomobject]@{ Id = 'release'; Title = 'Check the release files against SHA256SUMS.txt'; Checklist = 'A5, D1'; Action = 'Invoke-ReleaseStep'; Extra = $false })
        $steps.Add([pscustomobject]@{ Id = 'update'; Title = 'Update HC360, and go back if the new build does not run'; Checklist = '-'; Action = 'Invoke-UpdateStep'; Extra = $false })
        $steps.Add([pscustomobject]@{ Id = 'verify'; Title = 'Check the server after the update'; Checklist = 'F2'; Action = 'Invoke-VerifyStep'; Extra = $true })
        $steps.Add([pscustomobject]@{ Id = 'desktop'; Title = 'Update HC360 Desktop on this computer'; Checklist = '-'; Action = 'Invoke-UpdateDesktopStep'; Extra = $true })
        $steps.Add([pscustomobject]@{ Id = 'updater'; Title = 'Put the next update in the Start menu'; Checklist = '-'; Action = 'Invoke-UpdaterStep'; Extra = $true })
        $steps.Add([pscustomobject]@{ Id = 'handover'; Title = 'Say which build runs'; Checklist = '-'; Action = 'Invoke-UpdateHandoverStep'; Extra = $true })
        return $steps.ToArray()
    }
    $steps.Add([pscustomobject]@{ Id = 'release'; Title = 'Check the release files against SHA256SUMS.txt'; Checklist = 'A5, D1'; Action = 'Invoke-ReleaseStep' })
    $steps.Add([pscustomobject]@{ Id = 'preflight'; Title = 'Read the machine with the preflight'; Checklist = 'C2, C6'; Action = 'Invoke-PreflightStep' })
    $steps.Add([pscustomobject]@{ Id = 'postgresql'; Title = 'Install PostgreSQL, and measure how fast the disk commits'; Checklist = 'D2 to D4'; Action = 'Invoke-PostgresStep' })
    $steps.Add([pscustomobject]@{ Id = 'guard'; Title = 'Make sure nothing of an earlier installation is here'; Checklist = 'E6'; Action = 'Invoke-GuardStep' })
    if ($Mode -eq 'Live') {
        $steps.Add([pscustomobject]@{ Id = 'install'; Title = 'Install HC360'; Checklist = 'F1'; Action = 'Invoke-InstallStep' })
        $steps.Add([pscustomobject]@{ Id = 'verify'; Title = 'Check what the installer set up'; Checklist = 'F2'; Action = 'Invoke-VerifyStep' })
        $steps.Add([pscustomobject]@{ Id = 'restart'; Title = 'Restart Windows'; Checklist = 'F3'; Action = 'Invoke-RestartStep' })
        $steps.Add([pscustomobject]@{ Id = 'after-restart'; Title = 'Check HC360 after the restart'; Checklist = 'F3'; Action = 'Invoke-AfterRestartStep' })
        $steps.Add([pscustomobject]@{ Id = 'kit'; Title = 'Make the workstation kit'; Checklist = 'G3, I1, I6'; Action = 'Invoke-KitStep' })
        $steps.Add([pscustomobject]@{ Id = 'handover'; Title = 'List what is done by hand next'; Checklist = 'G to L'; Action = 'Invoke-HandoverStep' })
    }
    else {
        $steps.Add([pscustomobject]@{ Id = 'install'; Title = 'Install the test server, with demonstration data'; Checklist = 'E1'; Action = 'Invoke-InstallStep' })
        $steps.Add([pscustomobject]@{ Id = 'verify'; Title = 'Check what the installer set up'; Checklist = 'E1'; Action = 'Invoke-VerifyStep' })
        $steps.Add([pscustomobject]@{ Id = 'handover'; Title = 'List the load test''s steps, and the removal after them'; Checklist = 'E2 to E6'; Action = 'Invoke-HandoverStep' })
    }
    return $steps.ToArray()
}

# A step's result: done, waiting (for something outside this script, such as a restart) or failed, with a note.
function New-StepResult([string] $Status, [string] $Note) { return [pscustomobject]@{ Status = $Status; Note = $Note } }

# A new record's state.
function New-DeploymentState([string] $Mode, [string] $ComputerName) {
    return [ordered]@{
        Version = 1; Mode = $Mode; ComputerName = $ComputerName; Started = (Get-Date).ToString('o')
        CaFingerprint = $null; RestartRequestedAt = $null; Steps = [ordered]@{}
    }
}

# A value read from the record as it was written: PowerShell 7 reads a time written as text into a DateTime, Windows
# PowerShell 5.1 does not, so a time is turned back into its round-trip text.
function ConvertTo-RecordValue($Value) {
    if ($Value -is [datetime]) { return $Value.ToString('o') }
    return $Value
}

# The record's state from deployment-state.json, or $null when there is none, as ordered tables that steps can update.
function Read-DeploymentState([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $json = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    $state = [ordered]@{}
    foreach ($property in $json.PSObject.Properties) { $state[$property.Name] = ConvertTo-RecordValue $property.Value }
    $steps = [ordered]@{}
    if ($state.Contains('Steps') -and $null -ne $state['Steps']) {
        foreach ($step in $state['Steps'].PSObject.Properties) {
            $entry = [ordered]@{}
            foreach ($field in $step.Value.PSObject.Properties) { $entry[$field.Name] = ConvertTo-RecordValue $field.Value }
            $steps[$step.Name] = $entry
        }
    }
    $state['Steps'] = $steps
    return $state
}

# A time from the record as yyyy-MM-dd HH:mm, or the text as it is when it is not a time.
function Format-RecordTime([string] $Value) {
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParse($Value, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind, [ref] $parsed)) {
        return $parsed.ToString('yyyy-MM-dd HH:mm')
    }
    return $Value
}

function Save-DeploymentState($State, [string] $Path) {
    ConvertTo-Json -InputObject $State -Depth 8 | Set-Content -LiteralPath $Path -Encoding UTF8
}

# Records a step's result in the state.
function Set-StepResult($State, [string] $Id, [string] $Status, [string] $Operator, [string] $Note) {
    $State['Steps'][$Id] = [ordered]@{ Status = $Status; At = (Get-Date).ToString('o'); By = $Operator; Note = $Note }
}

# The first step not done, or $null when every step is.
function Get-NextStep($Steps, $State) {
    foreach ($step in $Steps) {
        $entry = $State['Steps'][$step.Id]
        if ($null -eq $entry -or $entry['Status'] -ne 'done') { return $step }
    }
    return $null
}

# SHA256SUMS.txt beside the extracted package: in the folder it was extracted to, or in the one above, where the release
# was downloaded. $null when neither has one.
function Find-ReleaseSums([string] $DeployFolder) {
    $extracted = Split-Path -Parent ([System.IO.Path]::GetFullPath($DeployFolder.TrimEnd('\', '/')))
    foreach ($folder in @($extracted, (Split-Path -Parent $extracted))) {
        if (-not $folder) { continue }
        $candidate = Join-Path $folder 'SHA256SUMS.txt'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    }
    return $null
}

# Each file SHA256SUMS.txt lists: whether it is beside it, and whether it matches.
function Test-ReleaseChecksums([string] $SumsPath) {
    $folder = Split-Path -Parent $SumsPath
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($line in @(Get-Content -LiteralPath $SumsPath)) {
        $parts = @("$line".Trim() -split '\s+', 2)
        if ($parts.Count -lt 2 -or -not $parts[1]) { continue }
        $expected = $parts[0]
        $name = $parts[1].TrimStart('*')
        $path = Join-Path $folder $name
        $present = Test-Path -LiteralPath $path -PathType Leaf
        $actual = $null
        if ($present) { $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
        $rows.Add([pscustomobject]@{ File = $name; Present = $present; Matches = [bool] ($present -and $actual -eq $expected); Expected = $expected.ToUpperInvariant(); Actual = $actual })
    }
    return $rows.ToArray()
}

# What stops the release check: a file that does not match, no file of the release beside SHA256SUMS.txt, or, for a live
# server, no HC360 Desktop package, which the server offers to the workstations and the kit carries. Empty when nothing
# does.
function Get-ReleaseCheckProblems($Rows, [switch] $RequireDesktop) {
    $problems = New-Object System.Collections.Generic.List[string]
    $present = @($Rows | Where-Object { $_.Present })
    foreach ($row in @($present | Where-Object { -not $_.Matches })) {
        $problems.Add("$($row.File) does not match its line in SHA256SUMS.txt. Do not use it: download it again and check it.")
    }
    if ($present.Count -eq 0) { $problems.Add('None of the files SHA256SUMS.txt lists is beside it.') }
    if ($RequireDesktop -and -not @($present | Where-Object { $_.File -like 'HC360-Desktop-*.zip' })) {
        $problems.Add('HC360 Desktop''s package (HC360-Desktop-<version>-win-x64.zip) is not beside SHA256SUMS.txt. Put it there with its .manifest.json and .manifest.sig: the server offers it to the workstations, and the workstation kit carries it.')
    }
    return $problems.ToArray()
}

# The hospital bundle's prerequisites\SHA256SUMS.txt, beside the release's SHA256SUMS.txt; $null when the release did
# not come in a bundle (New-HC360HospitalBundle.ps1).
function Find-PrerequisiteSums([string] $ReleaseSums) {
    if (-not $ReleaseSums) { return $null }
    $candidate = Join-Path (Split-Path -Parent $ReleaseSums) 'prerequisites\SHA256SUMS.txt'
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
    return $null
}

# What stops the check of the bundle's installers: one that does not match its line. One that is not there does not:
# Install-PostgreSQL.ps1 then uses winget, and a workstation with WebView2 needs no installer for it.
function Get-PrerequisiteCheckProblems($Rows) {
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($row in @($Rows | Where-Object { $_.Present -and -not $_.Matches })) {
        $problems.Add("prerequisites\$($row.File) does not match its line in prerequisites\SHA256SUMS.txt. Do not use it: copy the bundle again and check it.")
    }
    return $problems.ToArray()
}

# The bundle's PostgreSQL $Version installer, among the rows checked against prerequisites\SHA256SUMS.txt: its path, and
# the SHA-256 the operator compared with HyFib's at the release step, for Install-PostgreSQL.ps1. The newest when there
# are several; $null when the bundle has none that matches its line.
function Get-BundledPostgresInstaller([string] $PrerequisiteSums, $Rows, [string] $Version) {
    if (-not $PrerequisiteSums) { return $null }
    $pattern = '^postgresql-(?<numbers>' + [regex]::Escape($Version) + '(?:\.\d+)+)-(?<build>\d+)-windows-x64\.exe$'
    $matching = @($Rows | Where-Object { $_.Present -and $_.Matches -and $_.File -match $pattern })
    if ($matching.Count -eq 0) { return $null }
    $newest = $matching | Sort-Object -Descending -Property @{ Expression = { $null = $_.File -match $pattern; [version] $Matches['numbers'] } },
        @{ Expression = { $null = $_.File -match $pattern; [int] $Matches['build'] } } | Select-Object -First 1
    return [pscustomobject]@{ File = $newest.File; Path = (Join-Path (Split-Path -Parent $PrerequisiteSums) $newest.File); Sha256 = $newest.Expected }
}

# Whether HC360 Desktop's package has its signed manifest beside it, as a signed release has: <package>.manifest.json and
# <package>.manifest.sig, each listed in SHA256SUMS.txt and matching.
function Test-DesktopSignedManifest($Rows, [string] $DesktopFile) {
    $base = [System.IO.Path]::GetFileNameWithoutExtension($DesktopFile)
    foreach ($name in "$base.manifest.json", "$base.manifest.sig") {
        if (-not @($Rows | Where-Object { $_.File -eq $name -and $_.Present -and $_.Matches })) { return $false }
    }
    return $true
}

# Why a live server must not be installed from this release's HC360 Desktop package, or $null when it may: the package
# must have its signed manifest ($HasSignedManifest), and "HyFib.HealthCare360.Server.exe desktop verify" must find it
# signed with a key this release trusts (exit code 0; 2 when it refuses the signature).
function Get-DesktopSignatureProblem([bool] $HasSignedManifest, [int] $ExitCode, [string] $Output) {
    $unsigned = 'An unsigned build installs a test server (-Mode TestServer, checklist E), never the hospital''s live server: install that from HyFib''s signed release (checklist A1).'
    if (-not $HasSignedManifest) {
        return "This is not a signed release: HC360 Desktop's package has no signed manifest beside it (.manifest.json and .manifest.sig, listed in SHA256SUMS.txt). $unsigned"
    }
    if ($ExitCode -eq 0) { return $null }
    if ($ExitCode -eq 2) { return "This is not a signed release: HC360 Desktop's package is not signed with a key this release trusts ($Output). $unsigned" }
    return "HC360 Desktop's package could not be checked (exit code $ExitCode): $Output"
}

# A preflight report (Test-HC360ServerNode.ps1 -OutFile).
function Read-PreflightReport([string] $Path) { return (Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json) }

# One check's verdict in a preflight report, by its name, or $null when the report has no such check.
function Get-PreflightVerdict($Report, [string] $Check) {
    $found = @($Report.Checks | Where-Object { $_.Check -eq $Check })
    if ($found.Count -eq 0) { return $null }
    return "$($found[0].Verdict)"
}

# The preflight's checks that need a decision: Fail, Warn and Unknown.
function Get-PreflightAttention($Report) { return @($Report.Checks | Where-Object { $_.Verdict -in @('Fail', 'Warn', 'Unknown') }) }

# Whether this computer has the name the workstations will reach it by (Windows ignores the case).
function Test-ComputerNameReady([string] $Current, [string] $Wanted) {
    return [string]::Equals($Current, $Wanted, [System.StringComparison]::OrdinalIgnoreCase)
}

# Why the installation must not go on under this computer's name, or $null when it may. Once HC360 is installed (the
# record's install step done), its certificate, the workstation kit and every workstation reach the server by the name it
# had then. Before that, a new name only replaces the recorded one.
function Get-ComputerNameChangeProblem($State, [string] $Current) {
    $recorded = "$($State['ComputerName'])"
    if (-not $recorded -or (Test-ComputerNameReady $Current $recorded)) { return $null }
    $install = $null
    if ($State['Steps'].Contains('install')) { $install = $State['Steps']['install'] }
    if ($null -eq $install -or $install['Status'] -ne 'done') { return $null }
    return "HC360 was installed here when this computer was named $recorded; it is now named $Current. HC360's certificate, the workstation kit and every workstation reach the server as $recorded, so the server keeps that name: name the computer $recorded again and restart, then run this script again."
}

# What stops an installation, from what was read on this machine: ServiceExists, DataFolder and DataFolderExists,
# DatabaseExists ($null when it could not be read) and SeedDemoData (the machine variable's value). Nothing is removed:
# each problem says how to remove what is in the way. Empty when nothing does.
function Get-InstallGuardProblems([string] $Mode, $Facts) {
    $problems = New-Object System.Collections.Generic.List[string]
    $removal = 'If it was the load test''s server, remove it as LOAD-TESTS.md, "Removing the test server", says. If it is the hospital''s own installation, update it instead, with HC360-Setup.exe or -Mode Update (DEPLOYMENT.md section 7).'
    if ($Facts.ServiceExists) { $problems.Add("HC360 is installed here already (the HC360Server service). $removal") }
    if ($Facts.DataFolderExists) { $problems.Add("An earlier installation's data folder is here ($($Facts.DataFolder)), and its keys, certificates and settings would be kept. $removal") }
    if ($Facts.DatabaseExists -eq $true) { $problems.Add("PostgreSQL has an hc360 database already, which -CreateDatabase would keep. $removal") }
    elseif ($null -eq $Facts.DatabaseExists) { $problems.Add('Whether PostgreSQL has an hc360 database could not be read: check the postgres password, and that PostgreSQL is running.') }
    if ($Mode -eq 'Live' -and $Facts.SeedDemoData) {
        $problems.Add("The machine environment variable HC360_HealthCare360__SeedDemoData is set (to '$($Facts.SeedDemoData)'). A live server would seed demonstration data into the hospital's database, and the installer would not ask for a second copy of the backups. Clear it as LOAD-TESTS.md says, open a new PowerShell window, and run this script again.")
    }
    return $problems.ToArray()
}

# The version in a file's product version ("10.0.15+3f1c..." gives 10.0.15), or $null.
function ConvertTo-RuntimeVersion([string] $ProductVersion) {
    if (-not $ProductVersion) { return $null }
    $core = @($ProductVersion.Trim() -split '[+\s-]', 2)[0]
    $parsed = $null
    if ([version]::TryParse($core, [ref] $parsed)) { return $parsed }
    return $null
}

# What the checks after the installation found wrong, from ServiceStatus, ServiceStartType, FirewallRules (Name,
# Enabled, Profile), InstalledRuntime, PackagedRuntime and SeedDemoData. Empty when nothing is.
function Get-PostInstallProblems([string] $Mode, $Facts, [version] $MinimumRuntime) {
    $problems = New-Object System.Collections.Generic.List[string]
    $status = "$($Facts.ServiceStatus)"
    if ($status -ne 'Running') { $problems.Add("The HC360Server service is $(if ($status) { $status } else { 'not installed' }), not Running.") }
    if ("$($Facts.ServiceStartType)" -notin @('Automatic', 'AutomaticDelayedStart')) { $problems.Add("The HC360Server service's start type is '$($Facts.ServiceStartType)', not automatic.") }
    $rules = @($Facts.FirewallRules)
    if ($rules.Count -ne 3) { $problems.Add("The firewall group 'HyFib HealthCare360' has $($rules.Count) rule(s), not the 3 the installer makes (staff app, patient portal, mDNS).") }
    foreach ($rule in $rules) {
        $profiles = @("$($rule.Profile)" -split ',\s*')
        if ("$($rule.Enabled)" -ne 'True') { $problems.Add("The firewall rule '$($rule.Name)' is not enabled.") }
        if ($profiles -contains 'Public' -or $profiles -contains 'Any' -or -not ($profiles -contains 'Private' -and $profiles -contains 'Domain')) {
            $problems.Add("The firewall rule '$($rule.Name)' is for $($rule.Profile) networks, not Private and Domain only.")
        }
    }
    $installed = ConvertTo-RuntimeVersion $Facts.InstalledRuntime
    $packaged = ConvertTo-RuntimeVersion $Facts.PackagedRuntime
    if (-not $installed) { $problems.Add('The .NET runtime the server carries could not be read (Microsoft.AspNetCore.dll in its program folder).') }
    elseif ($installed -lt $MinimumRuntime) { $problems.Add("The server carries .NET runtime $installed, older than $($MinimumRuntime): install a release built with $MinimumRuntime or later.") }
    if ($installed -and $packaged -and $installed -ne $packaged) { $problems.Add("The program folder carries runtime $installed but this package carries $($packaged): the installation did not copy this release.") }
    if ($Mode -eq 'Live' -and $Facts.SeedDemoData) { $problems.Add('The machine environment variable HC360_HealthCare360__SeedDemoData is set: clear it, then restart the HC360Server service.') }
    if (-not $Facts.Ready) {
        $problems.Add("HC360 did not answer https://localhost:$(if ($Facts.PSObject.Properties.Name -contains 'HttpsPort') { $Facts.HttpsPort } else { 7360 })/health/ready within $([math]::Round($Facts.ReadyWaitSeconds / 60)) minutes: its service runs, but it is not serving, or cannot reach its database. Read the newest file in $($Facts.LogFolder) and the Windows Application event log, put it right, then run this script again.")
    }
    return $problems.ToArray()
}

# What the checks after the restart found wrong, from LastBoot, ServiceStatus, Tasks (Name, Present, LastTaskResult) and
# Adapters (Name, AllowComputerToTurnOffDevice), given when the restart was asked for. Empty when nothing is.
function Get-AfterRestartProblems($Facts, [string] $RestartRequestedAt) {
    $problems = New-Object System.Collections.Generic.List[string]
    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    $roundtrip = [System.Globalization.DateTimeStyles]::RoundtripKind
    if ($RestartRequestedAt -and $Facts.LastBoot) {
        if ([datetime]::Parse($Facts.LastBoot, $culture, $roundtrip) -le [datetime]::Parse($RestartRequestedAt, $culture, $roundtrip)) {
            $problems.Add('Windows has not restarted since the restart was asked for.')
        }
    }
    if ("$($Facts.ServiceStatus)" -ne 'Running') { $problems.Add('HC360 is not running after the restart: it did not start with Windows.') }
    foreach ($task in @($Facts.Tasks)) {
        if (-not $task.Present) { $problems.Add("The scheduled task '$($task.Name)' (Task Scheduler, HyFib folder) is missing: run Install-HC360Server.ps1 again."); continue }
        $result = [int64] $task.LastTaskResult
        if ($result -eq 0) { continue }
        if ($result -eq 267011) { $problems.Add("'$($task.Name)' has not run yet. The watchdog runs at start-up and every minute: wait a few minutes, then run this script again."); continue }
        $why = 'see the Application event log, source HyFib HealthCare360.'
        if ($task.Name -eq 'HC360 certificate probe') { $why = 'the certificate the devices are served needs attention: see the Application event log, and docs/deployment/CA-ROLLOVER.md.' }
        $problems.Add(("'{0}' last ended with result {1} (0x{2:X}): {3}" -f $task.Name, $result, $result, $why))
    }
    $on = @($Facts.Adapters | Where-Object { "$($_.AllowComputerToTurnOffDevice)" -eq 'Enabled' })
    if ($on.Count -gt 0) { $problems.Add("Windows may still turn these network cards off to save power: $(($on | ForEach-Object { $_.Name }) -join ', ').") }
    return $problems.ToArray()
}

# SHA-256 of a certificate file in upper-case hex, as Install-HC360Server.ps1 computes the hospital CA fingerprint.
function Get-CertificateFingerprint([string] $Path) {
    $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $Path
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return -join ($sha.ComputeHash($certificate.RawData) | ForEach-Object { $_.ToString('X2') }) }
    finally { $sha.Dispose(); $certificate.Dispose() }
}

# A fingerprint in groups of four, as the installer prints it.
function Format-Fingerprint([string] $Fingerprint) { return (($Fingerprint -split '(.{4})' | Where-Object { $_ }) -join ' ') }

# Switches demonstration data on and two-step verification off in a test server's settings file (LOAD-TESTS.md, step 1),
# keeping every other setting as it is.
function Set-TestServerSettings([string] $Path) {
    $settings = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($settings.PSObject.Properties.Name -notcontains 'HealthCare360' -or $null -eq $settings.HealthCare360) {
        $settings | Add-Member -NotePropertyName 'HealthCare360' -NotePropertyValue ([pscustomobject]@{}) -Force
    }
    $hc360 = $settings.HealthCare360
    $hc360 | Add-Member -NotePropertyName 'SeedDemoData' -NotePropertyValue $true -Force
    if ($hc360.PSObject.Properties.Name -notcontains 'Security' -or $null -eq $hc360.Security) {
        $hc360 | Add-Member -NotePropertyName 'Security' -NotePropertyValue ([pscustomobject]@{}) -Force
    }
    $hc360.Security | Add-Member -NotePropertyName 'EnforceMfa' -NotePropertyValue $false -Force
    ConvertTo-Json -InputObject $settings -Depth 32 | Set-Content -LiteralPath $Path -Encoding UTF8
}

# The workstation kit's instructions: the command for each kind of workstation, with the server's address and the
# hospital CA fingerprint filled in (DEPLOYMENT.md sections 5 and 6).
function New-WorkstationKitText([string] $ServerUrl, [string] $Fingerprint, [string] $ComputerName, [string] $MadeAt) {
    $grouped = Format-Fingerprint $Fingerprint
    $lines = @(
        "HC360 workstation kit for $ServerUrl, made $MadeAt by Invoke-HC360Deployment.ps1",
        '',
        'Hospital CA fingerprint (compare it with the one on the go-live record):',
        "    $grouped",
        '',
        'For each workstation (docs/deployment/NANA-THENI-GO-LIVE-CHECKLIST.md, steps G3 and I1):',
        '  1. Make its enrolment code: Administration > Devices > Enrol a device. After the first workstation, each code',
        '     waits for a second administrator''s approval.',
        '  2. Copy this kit to the workstation. Check the HC360-Desktop zip against SHA256SUMS.txt, run Unblock-File on it, and',
        '     extract it to a folder of its own inside the kit: there HC360 Desktop''s installer finds the kit''s WebView2',
        '     installer (prerequisites\) when the workstation needs it.',
        '  3. Open PowerShell as Administrator in that folder, and run:',
        '       Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned',
        "       Test-NetConnection $ComputerName -Port 7360",
        '       (Get-ItemProperty ''HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'' -ErrorAction SilentlyContinue).pv',
        '     The first must end with "TcpTestSucceeded : True". If the second prints nothing, WebView2 is missing: the',
        '     installer adds it from the kit''s prerequisites\ folder, or from MicrosoftEdgeWebView2RuntimeInstallerX64.exe',
        '     copied into the extracted folder.',
        '  4. Then the line for the kind of workstation, below. HC360 Desktop asks for the code when it first starts.',
        '',
        'Reception, OPD, pharmacy, stores, wards, billing and administration:',
        "    .\Install-HC360Desktop.ps1 -ServerUrl $ServerUrl -CaFingerprint '$grouped' -DesktopShortcut",
        '',
        'Waiting-area TV (queue board) or registration kiosk, full screen and starting with Windows:',
        "    .\Install-HC360Desktop.ps1 -ServerUrl $ServerUrl -CaFingerprint '$grouped' -Kiosk -StartPath '/display/queue' -StartWithWindows",
        '',
        'Lab PC with serial analysers, in the extracted HC360-LabAgent zip, with a code for a Lab analyser agent:',
        "    .\Install-HC360LabAgent.ps1 -ServerUrl $ServerUrl -CaFingerprint '$grouped' -EnrolmentCode '<code>' -AgentName 'Lab PC'"
    )
    return ($lines -join [Environment]::NewLine)
}

# Which build a program is, from its product version: "1.0.0+build.83.<commit>" from the Release workflow,
# "1.0.0+<commit>" from a build made without a number, as HC360 reads its own (ProductBuild.cs). $null when it has none.
function ConvertTo-ProductBuild([string] $ProductVersion) {
    if ("$ProductVersion".Trim() -notmatch '^(?<version>\d+\.\d+\.\d+(?:\.\d+)?(?:-[0-9A-Za-z.-]+)?)(?:\+(?:build\.(?<build>\d{1,9})(?=\.|$)\.?)?(?<commit>[0-9a-f]{7,64})?)?$') { return $null }
    $build = $null
    if ($Matches['build']) { $build = [int] $Matches['build'] }
    $commit = $null
    if ($Matches['commit']) { $commit = $Matches['commit'] }
    $text = $Matches['version']
    if ($build) { $text += " (build $build)" }
    return [pscustomobject]@{ Version = $Matches['version']; Build = $build; Commit = $commit; Text = $text }
}

# How the build in the package stands to the one installed: 'same', 'newer', 'older', or 'unknown' when neither says. The
# Release workflow's numbers count up, whatever the version, so two numbers decide. A build with a number is later than
# one without: HC360 had none before.
function Compare-ProductBuild($Installed, $Package) {
    if ($Installed.Build -and $Package.Build) {
        if ($Installed.Build -eq $Package.Build) { return 'same' }
        if ($Package.Build -gt $Installed.Build) { return 'newer' }
        return 'older'
    }
    if ($Installed.Commit -and $Installed.Commit -eq $Package.Commit -and $Installed.Version -eq $Package.Version) { return 'same' }
    $before = [version] ($Installed.Version -split '-')[0]
    $after = [version] ($Package.Version -split '-')[0]
    if ($after -gt $before) { return 'newer' }
    if ($after -lt $before -or $Installed.Build) { return 'older' }
    if ($Package.Build) { return 'newer' }
    return 'unknown'
}

# A setting of HC360's settings file, by its path ("HealthCare360:Role"), written as sections or as one key; $null when
# the file has none.
function Get-HC360Setting($Settings, [string] $Path) {
    $node = $Settings
    $left = $Path
    while ($null -ne $node) {
        $property = @($node.PSObject.Properties | Where-Object { $_.Name -eq $left })
        if ($property.Count -gt 0) { return $property[0].Value }
        $name, $left = $left -split ':', 2
        $property = @($node.PSObject.Properties | Where-Object { $_.Name -eq $name })
        if (-not $left -or $property.Count -eq 0 -or $property[0].Value -isnot [System.Management.Automation.PSCustomObject]) { return $null }
        $node = $property[0].Value
    }
    return $null
}

# Whether the HC360 installed here is a test server ('TestServer') or the hospital's live server ('Live'): a test server
# has demonstration data switched on, by the machine variable, which comes first, or in its settings file.
function Get-InstalledServerKind($Settings, [string] $Variable) {
    $seed = "$(Get-HC360Setting $Settings 'HealthCare360:SeedDemoData')"
    if ($Variable) { $seed = $Variable }
    if ($seed.Trim() -eq 'true') { return 'TestServer' }
    return 'Live'
}

# What stops an update before it changes anything, from what was read on this server (Get-UpdateFacts). Empty when nothing
# does.
function Get-UpdateProblems($Facts) {
    $problems = New-Object System.Collections.Generic.List[string]
    if (-not $Facts.ServiceExists) {
        $problems.Add('HC360 is not installed on this computer, so there is nothing to update. Run HC360-Setup.exe from the bundle to install it (START-HERE.txt).')
        return $problems.ToArray()
    }
    if (-not $Facts.Package) { $problems.Add('The package''s build cannot be read (server\HyFib.HealthCare360.Server.exe).') }
    if (-not $Facts.Installed) { $problems.Add("HC360's program files are not in $($Facts.InstallDir), or their version cannot be read: update this server by hand (DEPLOYMENT.md section 7).") }
    if ($Facts.SettingsProblem) { $problems.Add("HC360's settings file cannot be read ($($Facts.SettingsProblem)).") }
    if ("$($Facts.ServiceStartType)" -eq 'Disabled') { $problems.Add('The HC360Server service is disabled, as on a warm standby: upgrade a standby by hand, with Install-HC360Server.ps1 -Standby (DEPLOYMENT.md section 9).') }
    elseif ("$($Facts.ServiceStartType)" -eq 'Manual') { $problems.Add('The HC360Server service is started by hand only, as when it was installed with -NoStart: put its settings in place and run Install-HC360Server.ps1 by hand first.') }
    if ($Facts.Role -and "$($Facts.Role)" -ne 'all') { $problems.Add("This server is one of several (its role is '$($Facts.Role)'): upgrade them by hand, in the order DEPLOYMENT.md section 10 gives.") }
    elseif ($Facts.SharedDirectory) { $problems.Add("This server is one of several (they share $($Facts.SharedDirectory)): the others must be stopped before one of them changes the database. Upgrade them by hand, in the order DEPLOYMENT.md section 10 gives.") }
    if ($Facts.Direction -eq 'older') { $problems.Add("This server runs $($Facts.Installed.Text), later than the $($Facts.Package.Text) in this bundle. An update never goes back: DEPLOYMENT.md section 7, 'Going back', says how to.") }
    if ($null -ne $Facts.FreeBytes -and $Facts.FreeBytes -lt $Facts.NeededBytes) {
        $problems.Add(("There is not enough room on the disk: {0:N1} GB free, and the update needs {1:N1} GB for the new program files, the ones it keeps and a backup of the database." -f ($Facts.FreeBytes / 1GB), ($Facts.NeededBytes / 1GB)))
    }
    return $problems.ToArray()
}

# Waits up to $Minutes for the updated HC360 to answer /health/ready. $Read gives what it sees now: Ready, Status (the
# service's) and ProcessId. It gives up early when HC360 keeps ending instead of starting: Windows starts it again each
# time, so it is on its fifth process, or it has not run for 3 minutes. Whether it is ready, after how many seconds, and
# why not.
function Wait-UpdatedServer([scriptblock] $Read, [int] $Minutes, [int] $EverySeconds = 5) {
    $started = Get-Date
    $lastRan = $started
    $processes = New-Object System.Collections.Generic.HashSet[int]
    $told = $started
    while ($true) {
        $now = & $Read
        $at = Get-Date
        $seconds = [int] ($at - $started).TotalSeconds
        if ($now.Ready) { return [pscustomobject]@{ Ready = $true; Seconds = $seconds; Reason = $null } }
        if ("$($now.Status)" -eq 'Running') { $lastRan = $at }
        if ($now.ProcessId) { $null = $processes.Add([int] $now.ProcessId) }
        if ($processes.Count -ge 5) { return [pscustomobject]@{ Ready = $false; Seconds = $seconds; Reason = 'it ends each time Windows starts it' } }
        if (($at - $lastRan).TotalSeconds -ge 180) { return [pscustomobject]@{ Ready = $false; Seconds = $seconds; Reason = 'its service does not stay running' } }
        if ($seconds -ge $Minutes * 60) { return [pscustomobject]@{ Ready = $false; Seconds = $seconds; Reason = "it did not answer within $Minutes minutes" } }
        if (($at - $told).TotalSeconds -ge 30) { Write-Host "    HC360 is starting: it backs the database up before it changes it. $([math]::Round($seconds / 60, 1)) of up to $Minutes minutes."; $told = $at }
        Start-Sleep -Seconds $EverySeconds
    }
}

# Why the HC360 that answers is not the build of the package, or $null when it is: $Running is what it says of itself
# (Version and Build, from /api/v1/system/info), $null when it said nothing.
function Get-RunningBuildProblem($Running, $Package) {
    if (-not $Running) { return 'it answers, but does not say which build it is' }
    if ("$($Running.Version)" -ne $Package.Version -or ($Package.Build -and "$($Running.Build)" -ne "$($Package.Build)")) {
        $says = "$($Running.Version)"
        if ($Running.Build) { $says += " (build $($Running.Build))" }
        return "it answers as $says, not as $($Package.Text)"
    }
    return $null
}

# ---------------------------------------------------------------- what is read from this machine

function Get-PostgresBin { return (Join-Path $env:ProgramFiles "PostgreSQL\$PostgresVersion\bin") }

# The postgres user's password, asked once per run. -New asks twice, for a new installation of PostgreSQL.
function Get-PostgresPassword([switch] $New) {
    if ($script:PostgresPassword) { return $script:PostgresPassword }
    if ($New) {
        $first = Read-Host -AsSecureString '    A new password for PostgreSQL''s postgres user (12 characters or more; keep it in the password safe)'
        $second = Read-Host -AsSecureString '    The same password again'
        if ([System.Net.NetworkCredential]::new('', $first).Password -cne [System.Net.NetworkCredential]::new('', $second).Password) {
            throw 'The two passwords differ. Nothing was installed.'
        }
    }
    else { $first = Read-Host -AsSecureString '    The password of PostgreSQL''s postgres user' }
    $script:PostgresPassword = $first
    return $first
}

function Get-InstallGuardFacts {
    $database = $null
    $psql = Join-Path (Get-PostgresBin) 'psql.exe'
    if (Test-Path -LiteralPath $psql) {
        $env:PGPASSWORD = [System.Net.NetworkCredential]::new('', (Get-PostgresPassword)).Password
        try {
            $answer = & $psql -h localhost -U postgres -d postgres -w -Atc "SELECT count(*) FROM pg_database WHERE datname = 'hc360'"
            if ($LASTEXITCODE -eq 0) { $database = ("$answer".Trim() -ne '0') }
        }
        finally { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue }
    }
    return [pscustomobject]@{
        ServiceExists = [bool] (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)
        DataFolder = $DataDir
        DataFolderExists = (Test-Path -LiteralPath $DataDir)
        DatabaseExists = $database
        SeedDemoData = [Environment]::GetEnvironmentVariable($SeedVariable, 'Machine')
    }
}

# Whether HC360 answers https://localhost:7360/health/ready with 200: up, and reaching its database. The certificate is the
# hospital CA's, which this machine need not trust, so it is not checked, for this one localhost request. As
# Install-HC360Server.ps1's probe: Windows PowerShell 5.1 cannot skip the check with a script block (.NET Framework runs
# it on a thread with no PowerShell runspace, and the request fails), so in 5.1 curl.exe asks.
function Test-HealthReady([int] $Port = 7360) {
    $uri = "https://localhost:$Port/health/ready"
    if ($PSVersionTable.PSVersion.Major -ge 6) {
        try { return (Invoke-WebRequest -Uri $uri -SkipCertificateCheck -TimeoutSec 10 -UseBasicParsing).StatusCode -eq 200 }
        catch { return $false }
    }
    $curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $curl) { return $false }
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { return ("$(& $curl.Source -sk --ssl-no-revoke --max-time 10 -o NUL -w '%{http_code}' $uri 2>$null)".Trim() -eq '200') }
    catch { return $false }
    finally { $ErrorActionPreference = $preference }
}

# Waits up to $Minutes for HC360 to answer /health/ready: its first start migrates the database, and a test server's
# restart seeds the demonstration data. Whether it did, and after how many seconds.
function Wait-HealthReady([int] $Minutes) {
    $started = Get-Date
    $waiting = $false
    while ($true) {
        $seconds = [int] ((Get-Date) - $started).TotalSeconds
        if (Test-HealthReady $script:HttpsPort) { return [pscustomobject]@{ Ready = $true; Seconds = $seconds } }
        if ($seconds -ge $Minutes * 60) { return [pscustomobject]@{ Ready = $false; Seconds = $seconds } }
        if (-not $waiting) { Write-Host "    Waiting for HC360 to answer https://localhost:$($script:HttpsPort)/health/ready (up to $Minutes minutes)"; $waiting = $true }
        Start-Sleep -Seconds 5
    }
}

# What HC360 says of itself (GET /api/v1/system/info, which needs no sign-in): Version and Build, or $null when it does not
# answer. Asked as Test-HealthReady asks, for the same reasons.
function Get-RunningBuild([int] $Port = 7360) {
    $uri = "https://localhost:$Port/api/v1/system/info"
    $text = $null
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($PSVersionTable.PSVersion.Major -ge 6) { $text = (Invoke-WebRequest -Uri $uri -SkipCertificateCheck -TimeoutSec 15 -UseBasicParsing).Content }
        else {
            $curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            if ($curl) { $text = "$(& $curl.Source -sk --ssl-no-revoke --max-time 15 $uri 2>$null)" }
        }
        if (-not $text) { return $null }
        $info = $text | ConvertFrom-Json
        $build = $null
        if ($info.PSObject.Properties.Name -contains 'build') { $build = $info.build }
        if (-not $info.version) { return $null }
        return [pscustomobject]@{ Version = "$($info.version)"; Build = $build }
    }
    catch { return $null }
    finally { $ErrorActionPreference = $preference }
}

function Get-ProgramBuild([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    return (ConvertTo-ProductBuild (Get-Item -LiteralPath $Path).VersionInfo.ProductVersion)
}

# A setting as HC360 reads it: the machine variable first (HC360_HealthCare360__Role), then its settings file.
function Get-ServerSetting($Settings, [string] $Path) {
    $value = [Environment]::GetEnvironmentVariable('HC360_' + $Path.Replace(':', '__'), 'Machine')
    if ($value) { return $value }
    return (Get-HC360Setting $Settings $Path)
}

# What an update needs to know of this server and of the package it runs from. It changes nothing.
function Get-UpdateFacts {
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    $settings = $null
    $settingsProblem = $null
    if ($service) {
        try { $settings = Get-Content -LiteralPath (Join-Path $DataDir 'config\hc360.settings.json') -Raw -ErrorAction Stop | ConvertFrom-Json }
        catch { $settingsProblem = $_.Exception.Message }
    }
    $installed = Get-ProgramBuild (Join-Path $InstallDir $ServerExe)
    $package = Get-ProgramBuild (Join-Path $PackageServerDir $ServerExe)
    $direction = $null
    if ($installed -and $package) { $direction = Compare-ProductBuild $installed $package }
    $size = [long] 0
    foreach ($file in @(Get-ChildItem -LiteralPath $PackageServerDir -Recurse -File -Force -ErrorAction SilentlyContinue)) { $size += $file.Length }
    $free = $null
    try { $free = (New-Object System.IO.DriveInfo ([System.IO.Path]::GetPathRoot($InstallDir))).AvailableFreeSpace } catch { Write-Verbose "The free space could not be read: $($_.Exception.Message)" }
    $port = (Get-HC360Setting $settings 'HealthCare360:HttpsPort') -as [int]
    return [pscustomobject]@{
        ServiceExists = [bool] $service
        ServiceStatus = $(if ($service) { "$($service.Status)" } else { $null })
        ServiceStartType = $(if ($service) { "$($service.StartType)" } else { $null })
        InstallDir = $InstallDir; Installed = $installed; Package = $package; Direction = $direction
        Kind = (Get-InstalledServerKind $settings ([Environment]::GetEnvironmentVariable($SeedVariable, 'Machine')))
        Role = (Get-ServerSetting $settings 'HealthCare360:Role')
        SharedDirectory = "$(Get-ServerSetting $settings 'HealthCare360:Cluster:SharedDirectory')".Trim()
        HttpsPort = $(if ($port) { $port } else { 7360 })
        SettingsProblem = $settingsProblem
        FreeBytes = $free; NeededBytes = 2 * $size + 1GB
    }
}

# The service's state and process, and whether HC360 answers.
function Read-ServerNow {
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
    return [pscustomobject]@{
        Ready = (Test-HealthReady $script:HttpsPort)
        Status = $(if ($service) { "$($service.State)" } else { $null })
        ProcessId = $(if ($service) { [int] $service.ProcessId } else { 0 })
    }
}

# Makes $To hold just the program files $From does (robocopy /MIR, as Install-HC360Server.ps1 copies them).
function Copy-ProgramFiles([string] $From, [string] $To) {
    robocopy $From $To /MIR /NFL /NDL /NJH /NJS /NP /R:5 /W:2 | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "Copying the program files from $From to $To failed (robocopy exit code $LASTEXITCODE)." }
}

# Whether two folders hold the same program files: robocopy, only listing, finds nothing to copy or remove.
function Test-SameProgramFiles([string] $One, [string] $Other) {
    robocopy $One $Other /MIR /L /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
    return ($LASTEXITCODE -eq 0)
}

function Stop-HC360 {
    $service = Get-Service -Name $ServiceName
    if ("$($service.Status)" -ne 'Stopped') {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(90))
    }
}

# A server that ends as it starts makes Start-Service fail: whether HC360 runs is for Wait-UpdatedServer to find.
function Start-HC360 {
    try { Start-Service -Name $ServiceName }
    catch { Write-Host "    $($_.Exception.Message)" }
}

# Installs this package over the HC360 that is here (DEPLOYMENT.md section 7).
function Invoke-ServerUpgrade { & (Join-Path $PSScriptRoot 'Install-HC360Server.ps1') | Out-Host }

function Get-PostInstallFacts {
    $readiness = Wait-HealthReady $ReadyMinutes
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    $rules = @(Get-NetFirewallRule -Group 'HyFib HealthCare360' -ErrorAction SilentlyContinue | ForEach-Object {
            [pscustomobject]@{ Name = $_.DisplayName; Enabled = "$($_.Enabled)"; Profile = "$($_.Profile)" }
        })
    $installed = Join-Path $InstallDir 'Microsoft.AspNetCore.dll'
    $packaged = Join-Path $PSScriptRoot '..\server\Microsoft.AspNetCore.dll'
    $status = $null; $startType = $null
    if ($service) { $status = "$($service.Status)"; $startType = "$($service.StartType)" }
    $installedVersion = $null; $packagedVersion = $null
    if (Test-Path -LiteralPath $installed) { $installedVersion = (Get-Item -LiteralPath $installed).VersionInfo.ProductVersion }
    if (Test-Path -LiteralPath $packaged) { $packagedVersion = (Get-Item -LiteralPath $packaged).VersionInfo.ProductVersion }
    return [pscustomobject]@{
        ServiceStatus = $status; ServiceStartType = $startType; FirewallRules = $rules
        InstalledRuntime = $installedVersion; PackagedRuntime = $packagedVersion
        SeedDemoData = [Environment]::GetEnvironmentVariable($SeedVariable, 'Machine')
        Ready = $readiness.Ready; ReadySeconds = $readiness.Seconds; ReadyWaitSeconds = $ReadyMinutes * 60; LogFolder = (Join-Path $DataDir 'logs'); HttpsPort = $script:HttpsPort
    }
}

function Get-AfterRestartFacts {
    $tasks = @(foreach ($name in $ServerTasks) {
            $task = Get-ScheduledTask -TaskName $name -TaskPath '\HyFib\' -ErrorAction SilentlyContinue
            $result = $null; $lastRun = $null
            if ($task) { $info = $task | Get-ScheduledTaskInfo; $result = [int64] $info.LastTaskResult; $lastRun = "$($info.LastRunTime)" }
            [pscustomobject]@{ Name = $name; Present = [bool] $task; LastRunTime = $lastRun; LastTaskResult = $result }
        })
    $adapters = @(Get-NetAdapterPowerManagement -ErrorAction SilentlyContinue | ForEach-Object {
            [pscustomobject]@{ Name = $_.Name; AllowComputerToTurnOffDevice = "$($_.AllowComputerToTurnOffDevice)" }
        })
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    return [pscustomobject]@{
        LastBoot = (Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime.ToString('o')
        ServiceStatus = $(if ($service) { "$($service.Status)" } else { $null })
        Tasks = $tasks; Adapters = $adapters
    }
}

function Save-Evidence([string] $FileName, $Value) {
    ConvertTo-Json -InputObject $Value -Depth 8 | Set-Content -LiteralPath (Join-Path $EvidenceDir $FileName) -Encoding UTF8
}

# The operator types YES to confirm what the prompt says was done.
function Confirm-Operator([string] $Prompt) { return ((Read-Host "    $Prompt").Trim() -eq 'YES') }

# Runs the preflight into the record and reads its report, or $null when it wrote none.
function Invoke-Preflight([string] $FileName) {
    $out = Join-Path $EvidenceDir $FileName
    & (Join-Path $PSScriptRoot 'Test-HC360ServerNode.ps1') -ConcurrentUsers $ConcurrentUsers -OutFile $out | Out-Host
    if (-not (Test-Path -LiteralPath $out)) { return $null }
    return (Read-PreflightReport $out)
}

# ---------------------------------------------------------------- the steps

function Invoke-ReleaseStep {
    # An update of the live server is held to what a live server's installation is.
    $live = $Mode -eq 'Live' -or ($Mode -eq 'Update' -and $script:UpdateFacts.Kind -eq 'Live')
    $sums = Find-ReleaseSums $PSScriptRoot
    if (-not $sums) { return (New-StepResult 'failed' 'SHA256SUMS.txt is not beside the package (in the folder it was extracted to, or the one above). Put the release''s SHA256SUMS.txt there, with the files it lists.') }
    $rows = @(Test-ReleaseChecksums $sums)
    $prerequisiteSums = Find-PrerequisiteSums $sums
    $prerequisiteRows = @()
    if ($prerequisiteSums) { $prerequisiteRows = @(Test-ReleaseChecksums $prerequisiteSums) }
    $shown = @($rows | Select-Object File, Present, Matches) + @($prerequisiteRows | ForEach-Object { [pscustomobject]@{ File = "prerequisites\$($_.File)"; Present = $_.Present; Matches = $_.Matches } })
    $shown | Format-Table -AutoSize | Out-String | Write-Host
    Save-Evidence 'release-checksums.json' $rows
    if ($prerequisiteSums) { Save-Evidence 'prerequisite-checksums.json' $prerequisiteRows }
    $problems = @(Get-ReleaseCheckProblems $rows -RequireDesktop:$live) + @(Get-PrerequisiteCheckProblems $prerequisiteRows)
    if ($problems.Count -gt 0) { return (New-StepResult 'failed' ($problems -join ' ')) }
    if (-not @($rows | Where-Object { $_.Present -and $_.File -like 'HC360-Server-*.zip' })) {
        Write-Warning 'The server''s zip is not beside SHA256SUMS.txt, so the files extracted from it cannot be checked here. Check a zip before extracting it (checklist D1).'
    }
    if ($live) {
        # The server checks the package with the release keys built into it, as it does before it offers the package to
        # the workstations: an unsigned build (a pull request's, or one made by hand) stops here.
        $desktop = @($rows | Where-Object { $_.Present -and $_.File -like 'HC360-Desktop-*.zip' })[0]
        $signed = Test-DesktopSignedManifest $rows $desktop.File
        $output = ''
        $exitCode = -1
        if ($signed) {
            $exe = Join-Path $PSScriptRoot '..\server\HyFib.HealthCare360.Server.exe'
            $previous = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                $output = (@(& $exe desktop verify --package (Join-Path (Split-Path -Parent $sums) $desktop.File) 2>&1) | ForEach-Object { "$_".Trim() } | Where-Object { $_ }) -join ' '
                $exitCode = $LASTEXITCODE
            }
            finally { $ErrorActionPreference = $previous }
        }
        $problem = Get-DesktopSignatureProblem $signed $exitCode $output
        if ($problem) { return (New-StepResult 'failed' $problem) }
        Write-Host "    $output"
    }
    if ($Mode -eq 'Update') {
        return (New-StepResult 'done' ("{0} file(s) matched {1}. {2} confirmed that the bundle's zip has the SHA-256 HyFib sent another way." -f @($rows | Where-Object { $_.Present }).Count, $sums, $script:Operator))
    }
    $lists = 'SHA256SUMS.txt'
    if ($prerequisiteSums) { $lists = 'SHA256SUMS.txt and in prerequisites\SHA256SUMS.txt' }
    Write-Host "    Compare each value in $lists with the one HyFib sent another way: by e-mail from a known HyFib address, or read out by phone (checklist A5)."
    if (-not (Confirm-Operator 'Type YES once they are the same')) {
        return (New-StepResult 'failed' "The values in $lists were not confirmed against the ones HyFib sent another way.")
    }
    $note = "{0} file(s) matched {1}" -f @($rows | Where-Object { $_.Present }).Count, $sums
    if ($prerequisiteSums) { $note += (", {0} installer(s) matched {1}" -f @($prerequisiteRows | Where-Object { $_.Present }).Count, $prerequisiteSums) }
    return (New-StepResult 'done' "$note, and the values were compared with the ones HyFib sent another way.")
}

function Invoke-PreflightStep {
    if (-not (Test-ComputerNameReady $env:COMPUTERNAME $ComputerName)) {
        return (New-StepResult 'failed' "This computer is named $env:COMPUTERNAME, not $($ComputerName): run the guided installer on the computer named $ComputerName, or leave out -ComputerName to install HC360 here under this computer's own name.")
    }
    $report = Invoke-Preflight 'preflight-1.json'
    if ($null -eq $report) { return (New-StepResult 'failed' 'The preflight wrote no report.') }
    $attention = @(Get-PreflightAttention $report)
    $failed = @($attention | Where-Object { $_.Verdict -eq 'Fail' })
    if ($failed.Count -gt 0) {
        return (New-StepResult 'failed' ("The preflight failed: {0}. Put them right (checklist C3 to C5), then run this script again." -f (($failed | ForEach-Object { $_.Check }) -join ', ')))
    }
    if ($attention.Count -gt 0) {
        Write-Host '    To decide on, and write the decision on the go-live record:'
        foreach ($check in $attention) { Write-Host "      [$($check.Verdict)] $($check.Check): $($check.Found)" }
        if (-not (Confirm-Operator 'Type YES once a decision for each is written on the go-live record')) {
            return (New-StepResult 'failed' 'The preflight''s Warn and Unknown checks were not decided.')
        }
    }
    return (New-StepResult 'done' ("Preflight: {0} Pass, {1} Warn, {2} Unknown, no Fail; report in evidence\preflight-1.json." -f $report.Summary.Pass, $report.Summary.Warn, $report.Summary.Unknown))
}

function Invoke-PostgresStep {
    $bin = Get-PostgresBin
    if (Test-Path -LiteralPath (Join-Path $bin 'psql.exe')) {
        Write-Host "    PostgreSQL $PostgresVersion is installed already, and is kept as it is."
    }
    else {
        $password = Get-PostgresPassword -New
        $prerequisiteSums = Find-PrerequisiteSums (Find-ReleaseSums $PSScriptRoot)
        $installer = $null
        if ($prerequisiteSums) { $installer = Get-BundledPostgresInstaller $prerequisiteSums @(Test-ReleaseChecksums $prerequisiteSums) $PostgresVersion }
        if ($installer) {
            Write-Host "    From the bundle, without the internet: $($installer.File), with the SHA-256 compared with HyFib's at the release step."
            & (Join-Path $PSScriptRoot 'Install-PostgreSQL.ps1') -SuperuserPassword $password -Version $PostgresVersion -InstallerPath $installer.Path -InstallerSha256 $installer.Sha256 | Out-Host
        }
        else {
            & (Join-Path $PSScriptRoot 'Install-PostgreSQL.ps1') -SuperuserPassword $password -Version $PostgresVersion | Out-Host
        }
    }
    $fsync = Join-Path $bin 'pg_test_fsync.exe'
    if (Test-Path -LiteralPath $fsync) {
        Write-Host '    Measuring how fast the disk commits (pg_test_fsync, about a minute)'
        & $fsync -s 3 -f (Join-Path $env:ProgramData 'pg_test_fsync.out') | Tee-Object -FilePath (Join-Path $EvidenceDir 'pg_test_fsync.txt') | Out-Host
    }
    $report = Invoke-Preflight 'preflight-2.json'
    $verdict = $null
    if ($report) { $verdict = Get-PreflightVerdict $report 'PostgreSQL wal_sync_method' }
    if ($verdict -ne 'Pass') {
        return (New-StepResult 'failed' "The preflight's 'PostgreSQL wal_sync_method' check is '$verdict', not Pass: PostgreSQL must flush the disk's write cache at every commit (DEPLOYMENT.md section 2).")
    }
    return (New-StepResult 'done' "PostgreSQL $PostgresVersion, with wal_sync_method passing; pg_test_fsync's figures are in evidence\pg_test_fsync.txt.")
}

function Invoke-GuardStep {
    $facts = Get-InstallGuardFacts
    $problems = @(Get-InstallGuardProblems $Mode $facts)
    Save-Evidence 'guard.json' ([ordered]@{ Facts = $facts; Problems = $problems })
    if ($problems.Count -gt 0) { return (New-StepResult 'failed' ($problems -join ' ')) }
    return (New-StepResult 'done' 'Nothing of an earlier installation is here.')
}

function Invoke-InstallStep {
    $rollout = Get-RolloutProfileParameters $Mode $rolloutProfileGiven $RolloutProfile $PSScriptRoot
    if ($null -eq $rollout) {
        return (New-StepResult 'failed' "This release has no rollout profile for the first wave (rollout\nana-theni\wave-0.json beside this script). Give -RolloutProfile <file>, or -RolloutProfile '' to start with every feature switch at its default.")
    }
    $password = Get-PostgresPassword
    Write-Host '    The installer''s own output follows. It shows the first administrator password: put that in the hospital''s password safe, never on the go-live record. This record does not keep it.' -ForegroundColor Yellow
    if ($Mode -eq 'Live') {
        $secondCopy = Get-SecondCopyParameters $SecondaryBackupDir $SyncedBackupDir $BackupStagingDir $OneDriveAccount
        & (Join-Path $PSScriptRoot 'Install-HC360Server.ps1') -CreateDatabase -FacilityCode $FacilityCode -FacilityName $FacilityName `
            @secondCopy @rollout -PostgresSuperuserPassword $password | Out-Host
    }
    else {
        & (Join-Path $PSScriptRoot 'Install-HC360Server.ps1') -CreateDatabase -FacilityCode $FacilityCode -FacilityName $FacilityName `
            -NoSecondaryBackup @rollout -PostgresSuperuserPassword $password | Out-Host
        Set-TestServerSettings (Join-Path $DataDir 'config\hc360.settings.json')
        Write-Step 'Restarting HC360 with demonstration data on and two-step verification off (the load test''s server)'
        Restart-Service -Name $ServiceName
    }
    $caFile = Join-Path $DataDir 'certs\hc360-hospital-ca.crt'
    if (-not (Test-Path -LiteralPath $caFile)) { return (New-StepResult 'failed' "The installer ended without the hospital CA ($caFile).") }
    $fingerprint = Get-CertificateFingerprint $caFile
    $script:DeploymentState['CaFingerprint'] = $fingerprint
    Set-Content -LiteralPath (Join-Path $EvidenceDir 'ca-fingerprint.txt') -Value (Format-Fingerprint $fingerprint) -Encoding ASCII
    Write-Host ''
    Write-Host "    Hospital CA fingerprint, for the go-live record: $(Format-Fingerprint $fingerprint)" -ForegroundColor Green
    $switches = if ($rollout.Count -gt 0) { "feature switches as $(Split-Path -Leaf $rollout['RolloutProfile']) has them" } else { 'every feature switch at its default' }
    return (New-StepResult 'done' "Installed ($Mode), with $switches. Hospital CA fingerprint $(Format-Fingerprint $fingerprint).")
}

function Invoke-VerifyStep {
    $facts = Get-PostInstallFacts
    $kind = $Mode
    if ($Mode -eq 'Update') { $kind = $script:UpdateFacts.Kind }
    $problems = @(Get-PostInstallProblems $kind $facts $MinimumRuntime)
    Save-Evidence 'post-install.json' ([ordered]@{ Facts = $facts; Problems = $problems })
    if ($problems.Count -gt 0) { return (New-StepResult 'failed' ($problems -join ' ')) }
    return (New-StepResult 'done' "HC360 answers /health/ready ($($facts.ReadySeconds) s after this check began); HC360Server running and starting automatically; 3 firewall rules, Private and Domain only; .NET runtime $($facts.InstalledRuntime).")
}

function Invoke-RestartStep {
    $asked = $script:DeploymentState['RestartRequestedAt']
    if ($asked) {
        $boot = (Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime
        $askedAt = [datetime]::Parse($asked, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind)
        if ($boot -gt $askedAt) { return (New-StepResult 'done' "Windows restarted at $($boot.ToString('yyyy-MM-dd HH:mm')).") }
    }
    $script:DeploymentState['RestartRequestedAt'] = (Get-Date).ToString('o')
    Write-Host '    Windows needs one restart: the network cards stop being powered down from then on, and it shows HC360 starting with Windows.'
    if (-not (Confirm-Operator 'Type YES to restart Windows now (save your work in other windows first)')) {
        return (New-StepResult 'waiting' 'Restart Windows, then run this script again.')
    }
    $note = 'Windows is restarting: run this script again once it is back.'
    Set-StepResult $script:DeploymentState 'restart' 'waiting' $script:Operator $note
    Save-DeploymentState $script:DeploymentState (Join-Path $RecordDir 'deployment-state.json')
    Restart-Computer
    return (New-StepResult 'waiting' $note)
}

function Invoke-AfterRestartStep {
    $facts = Get-AfterRestartFacts
    $problems = @(Get-AfterRestartProblems $facts $script:DeploymentState['RestartRequestedAt'])
    Save-Evidence 'after-restart.json' ([ordered]@{ Facts = $facts; Problems = $problems })
    if ($problems.Count -gt 0) { return (New-StepResult 'failed' ($problems -join ' ')) }
    return (New-StepResult 'done' 'HC360 started with Windows; the database watchdog and the certificate probe each ended with result 0; no network card may be turned off to save power.')
}

# Windows' own calls the checks below need: the final path of a folder, the long form of a path, and how the running
# token was elevated.
function Initialize-NativeCalls {
    if (-not ('HC360.Native' -as [type])) {
        Add-Type -Namespace HC360 -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, System.IntPtr security, uint disposition, uint flags, System.IntPtr template);
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file, char[] path, uint length, uint flags);
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern uint GetLongPathNameW(string shortPath, char[] longPath, uint length);
[System.Runtime.InteropServices.DllImport("advapi32.dll", SetLastError = true)]
public static extern bool GetTokenInformation(System.IntPtr token, int informationClass, out int information, int length, out int returned);
'@
    }
}

# The path Windows reaches $Folder by, through any substituted drive, link or mount point (GetFinalPathNameByHandle,
# without its \\?\), or $null when it cannot tell.
function Get-FinalPath([string] $Folder) {
    Initialize-NativeCalls
    $handle = [HC360.Native]::CreateFileW($Folder, 0x80, 7, [System.IntPtr]::Zero, 3, 0x02000000, [System.IntPtr]::Zero)
    try {
        if ($handle.IsInvalid) { return $null }
        $buffer = New-Object char[] 32768
        $length = [HC360.Native]::GetFinalPathNameByHandleW($handle, $buffer, [uint32] $buffer.Length, 0)
        if ($length -eq 0 -or $length -ge $buffer.Length) { return $null }
        $path = New-Object string ($buffer, 0, [int] $length)
        if ($path.StartsWith('\\?\UNC\')) { return '\\' + $path.Substring(8) }
        if ($path.StartsWith('\\?\')) { return $path.Substring(4) }
        return $path
    }
    finally { $handle.Dispose() }
}

# $Path in its long form, short (8.3) names such as RUNNER~1 written out, as GetFinalPathNameByHandle gives it.
function Get-LongPath([string] $Path) {
    Initialize-NativeCalls
    $buffer = New-Object char[] 32768
    $length = [HC360.Native]::GetLongPathNameW($Path, $buffer, [uint32] $buffer.Length)
    if ($length -eq 0 -or $length -ge $buffer.Length) { return $Path }
    return New-Object string ($buffer, 0, [int] $length)
}

# Whether the account running this is an administrator whose programs never run split, unelevated and elevated (its token
# is elevated by default: User Account Control off, or the built-in Administrator unfiltered). Only then does an item it
# owns show that an administrator made it: an unelevated program of an account that runs split could make one that keeps
# it the right to change its rights.
function Test-UnsplitAdministrator {
    Initialize-NativeCalls
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not (New-Object System.Security.Principal.WindowsPrincipal $identity).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) { return $false }
    $type = 0
    $returned = 0
    # TokenElevationType (18): 1 default (no split token), 2 full (elevated from a split one), 3 limited.
    if (-not [HC360.Native]::GetTokenInformation($identity.Token, 18, [ref] $type, 4, [ref] $returned)) { return $false }
    return $type -eq 1
}

# Why the package this script runs from must not be used, or $null: what it holds runs as Administrator, so only
# administrators may change it (review DK-1), as HC360-Setup.exe checks before it starts this script. $Folder is the
# release's folder: on a fixed disk of this computer, reached by its own path (no substituted drive, link or mount point),
# and it, and everything in it, owned by Administrators, SYSTEM, TrustedInstaller or the administrator running this (only
# when their programs never run split: Test-UnsplitAdministrator), with
# no rights of anyone else's to change it, and no junction or link in it. A bundle's folder (with bundle.json) holds only
# what the bundle lists, and the folders extracted from its zips. The folders above it must be owned by Administrators,
# SYSTEM or TrustedInstaller, without anyone else's right to delete, rename or re-own what is in them.
function Get-ReleaseFolderProblem([string] $Folder) {
    $trusted = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
    $runningAs = @(if (Test-UnsplitAdministrator) { [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value })
    $owners = @('S-1-3-0', 'S-1-3-4')
    # Write, append, extended and other attributes, delete what is in it, delete, change rights, take ownership; generic.
    $changes = 0x0002 -bor 0x0004 -bor 0x0010 -bor 0x0040 -bor 0x0100 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x40000000 -bor 0x10000000
    # Delete what is in it, delete, change rights, take ownership; generic.
    $replaces = 0x0040 -bor 0x10000 -bor 0x40000 -bor 0x80000 -bor 0x40000000 -bor 0x10000000
    $instead = 'Install nothing from it: extract the bundle as START-HERE.txt says in step 1, into a new folder in C:\HC360-Release, and run this from there.'
    function Get-Other([string] $Item, [int] $Mask, [string[]] $MayOwn) {
        try { $acl = Get-Acl -LiteralPath $Item }
        catch { return "its rights cannot be read" }
        $owner = $acl.GetOwner([System.Security.Principal.SecurityIdentifier])
        if ($MayOwn -notcontains $owner.Value) { return "its owner, $($owner.Value)" }
        foreach ($rule in @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))) {
            if ("$($rule.AccessControlType)" -ne 'Allow' -or ($rule.PropagationFlags -band [System.Security.AccessControl.PropagationFlags]::InheritOnly)) { continue }
            $who = $rule.IdentityReference.Value
            if ($trusted -contains $who -or $owners -contains $who) { continue }
            if (([int] $rule.FileSystemRights -band $Mask) -ne 0) { return $who }
        }
        return $null
    }
    function Test-Link([string] $Item) { return ([int] [System.IO.File]::GetAttributes($Item) -band [int] [System.IO.FileAttributes]::ReparsePoint) -ne 0 }

    $full = [System.IO.Path]::GetFullPath($Folder).TrimEnd('\')
    $root = [System.IO.Path]::GetPathRoot($full)
    if ($full.StartsWith('\\') -or -not $root -or "$((New-Object System.IO.DriveInfo $root).DriveType)" -ne 'Fixed') { return "$full is not on a fixed disk of this computer. $instead" }
    for ($at = $full; $at.Length -gt 3; $at = Split-Path -Parent $at) {
        if (Test-Link $at) { return "$at is a junction or a link: the folder checked could be another than the one run from. $instead" }
    }
    if ((Get-FinalPath $full) -ne (Get-LongPath $full)) { return "$full is reached through a substituted drive, a link or a mount point: the folder checked could be another than the one run from. $instead" }

    $pending = New-Object System.Collections.Generic.Stack[string]
    $pending.Push($full)
    while ($pending.Count -gt 0) {
        $item = $pending.Pop()
        if ($item -ne $full -and (Test-Link $item)) { return "$item is a junction or a link: a folder of the release may be none. $instead" }
        $who = Get-Other $item $changes ($trusted + $runningAs)
        if ($who) { return "$item can be changed by someone other than administrators ($who), so what this script would run as Administrator could have been changed. $instead" }
        if (Test-Path -LiteralPath $item -PathType Container) { foreach ($child in @(Get-ChildItem -LiteralPath $item -Force)) { $pending.Push($child.FullName) } }
    }

    $manifest = Join-Path $full 'bundle.json'
    if (Test-Path -LiteralPath $manifest -PathType Leaf) {
        $listed = @('bundle.json', 'SHA256SUMS.txt', 'START-HERE.txt', 'prerequisites\SHA256SUMS.txt')
        try { $listed += @((Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json).Files | ForEach-Object { "$($_.File)" -replace '/', '\' }) }
        catch { return "$manifest cannot be read: the bundle is not whole. $instead" }
        $extracted = @($listed | Where-Object { $_ -notmatch '\\' -and $_ -like '*.zip' } | ForEach-Object { [System.IO.Path]::GetFileNameWithoutExtension($_) })
        foreach ($entry in @(Get-ChildItem -LiteralPath $full -Force)) {
            if ($entry.PSIsContainer -and ($extracted -contains $entry.Name -or $extracted -contains ($entry.Name -replace '\.extracting$', ''))) { continue }
            if ($entry.PSIsContainer -and $entry.Name -eq 'prerequisites') {
                foreach ($inside in @(Get-ChildItem -LiteralPath $entry.FullName -Force)) {
                    if ($inside.PSIsContainer -or $listed -notcontains "prerequisites\$($inside.Name)") { return "$($inside.FullName) is not a file of the bundle (bundle.json does not list it): someone may have put it there. $instead" }
                }
                continue
            }
            if ($entry.PSIsContainer -or $listed -notcontains $entry.Name) { return "$($entry.FullName) is not a file of the bundle (bundle.json does not list it): someone may have put it there. $instead" }
        }
    }

    for ($above = Split-Path -Parent $full; $above; $above = Split-Path -Parent $above) {
        if (Get-Other $above $replaces $trusted) { return "$above, a folder above the release's, is not administrators' alone: someone else could put another folder in place of it. $instead" }
        if ($above.Length -le 3) { break }
    }
    return $null
}

# Why a folder given as $Name (-RecordDir, -KitDir) may not be used, or $null: inside the release's folder only its
# default ($Default, beside the package) may be, as HC360-Setup.exe and this script take anything else there for a file
# someone added to the release, and would not go on after the restart. Outside the release's folder any folder may be.
function Get-GivenFolderProblem([string] $Path, [string] $Default, [string] $ReleaseFolder, [string] $Name) {
    $full = [System.IO.Path]::GetFullPath($Path).TrimEnd('\')
    $release = [System.IO.Path]::GetFullPath($ReleaseFolder).TrimEnd('\')
    if ($full -ieq [System.IO.Path]::GetFullPath($Default).TrimEnd('\')) { return $null }
    if ($full -ieq $release -or $full.StartsWith($release + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        return "$Name $full is inside the release's folder ($release), where HC360-Setup.exe and this script take anything they do not expect for something added, and would not go on after the restart. Leave $Name out (the default, beside the package, is expected there), or give a folder outside $release."
    }
    return $null
}

# The workstation kit's rights: what is in it is installed as Administrator on every workstation, with the CA fingerprint
# it names, so only administrators may change it, wherever -KitDir puts it. Users may read it, to copy it. Nothing is
# inherited from the folder above, and Administrators own it.
function New-KitAcl {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $none = [System.Security.AccessControl.PropagationFlags]::None
    foreach ($sid in @([System.Security.Principal.WellKnownSidType]::LocalSystemSid, [System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid)) {
        $identity = New-Object System.Security.Principal.SecurityIdentifier($sid, $null)
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($identity, 'FullControl', $inherit, $none, 'Allow')))
    }
    $users = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinUsersSid, $null)
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($users, 'ReadAndExecute', $inherit, $none, 'Allow')))
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)))
    return , $acl
}

function Invoke-KitStep {
    $fingerprint = $script:DeploymentState['CaFingerprint']
    if (-not $fingerprint) { return (New-StepResult 'failed' 'The hospital CA fingerprint is not in the record: run the install step again.') }
    $sums = Find-ReleaseSums $PSScriptRoot
    if (-not $sums) { return (New-StepResult 'failed' 'SHA256SUMS.txt, and the packages beside it, are no longer beside the package.') }
    $source = Split-Path -Parent $sums
    # A new folder, made with administrators' rights in one step: a kit folder there already (an earlier run's, or one
    # someone else made at -KitDir) is renamed aside, never adopted, and a link there is refused.
    if (Test-Path -LiteralPath $KitDir) {
        if (([int] [System.IO.File]::GetAttributes($KitDir) -band [int] [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            return (New-StepResult 'failed' "$KitDir is a junction or a link: the kit goes into no folder through one. Remove it (rmdir), then run this step again.")
        }
        $aside = (Split-Path -Leaf $KitDir) + ".previous-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
        Write-Host "    The kit folder there already is renamed $aside; the kit is made afresh."
        Rename-Item -LiteralPath $KitDir -NewName $aside
    }
    $kitParent = Split-Path -Parent $KitDir
    if (-not (Test-Path -LiteralPath $kitParent)) { New-Item -ItemType Directory -Force -Path $kitParent | Out-Null }
    if ($PSVersionTable.PSEdition -eq 'Core') { $null = [System.IO.FileSystemAclExtensions]::Create((New-Object System.IO.DirectoryInfo $KitDir), (New-KitAcl)) }
    else { $null = [System.IO.Directory]::CreateDirectory($KitDir, (New-KitAcl)) }
    # It does nothing when the folder is there already: made by someone else meanwhile, or a link put there.
    $kitOwner = (Get-Acl -LiteralPath $KitDir).GetOwner([System.Security.Principal.SecurityIdentifier]).Value
    $kitMine = @('S-1-5-32-544') + @(if (Test-UnsplitAdministrator) { [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value })
    if ((([int] [System.IO.File]::GetAttributes($KitDir) -band [int] [System.IO.FileAttributes]::ReparsePoint) -ne 0) -or $kitMine -notcontains $kitOwner) {
        return (New-StepResult 'failed' "$KitDir was made by someone else while this step made it, or is a link: remove it, then run this step again.")
    }
    if (@(Get-ChildItem -LiteralPath $KitDir -Force).Count -gt 0) {
        return (New-StepResult 'failed' "$KitDir was not empty once made: someone else made it meanwhile. Run this step again.")
    }
    $files = @(Get-ChildItem -LiteralPath $source -File | Where-Object { $_.Name -like 'HC360-Desktop-*' -or $_.Name -like 'HC360-LabAgent-*.zip' -or $_.Name -eq 'SHA256SUMS.txt' })
    foreach ($file in $files) { Copy-Item -LiteralPath $file.FullName -Destination $KitDir -Force }
    # Microsoft's WebView2 installer, for workstations without WebView2 (Install-HC360Desktop.ps1 finds it there), with the
    # bundle's checksums of its installers.
    $webView2 = Join-Path $source 'prerequisites\MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
    if (Test-Path -LiteralPath $webView2 -PathType Leaf) {
        $kitPrerequisites = Join-Path $KitDir 'prerequisites'
        New-Item -ItemType Directory -Force -Path $kitPrerequisites | Out-Null
        Copy-Item -LiteralPath $webView2 -Destination $kitPrerequisites -Force
        $prerequisiteSums = Join-Path $source 'prerequisites\SHA256SUMS.txt'
        if (Test-Path -LiteralPath $prerequisiteSums -PathType Leaf) { Copy-Item -LiteralPath $prerequisiteSums -Destination $kitPrerequisites -Force }
        $files += Get-Item -LiteralPath $webView2
    }
    $text = New-WorkstationKitText "https://$($ComputerName):7360/" $fingerprint $ComputerName (Get-Date -Format 'yyyy-MM-dd HH:mm')
    Set-Content -LiteralPath (Join-Path $KitDir 'INSTALL-WORKSTATIONS.txt') -Value $text -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $EvidenceDir 'workstation-kit.txt') -Value $text -Encoding UTF8
    return (New-StepResult 'done' "The kit is in $KitDir ($($files.Count) package file(s), and INSTALL-WORKSTATIONS.txt).")
}

function Invoke-HandoverStep {
    $fingerprint = $script:DeploymentState['CaFingerprint']
    $grouped = if ($fingerprint) { Format-Fingerprint $fingerprint } else { '(not recorded)' }
    if ($Mode -eq 'Live') {
        $next = @(
            'Next, by hand (docs/deployment/NANA-THENI-GO-LIVE-CHECKLIST.md):',
            '  G1      Sign in at https://localhost:7360/ as admin: a new password and two-step verification.',
            '  G2, G3  Enrol IT''s workstation, and install HC360 Desktop there from the kit (INSTALL-WORKSTATIONS.txt).',
            '  G4      The backup recovery key, with two holders.',
            '  G5-G8   Accounts, alerts and the clock, wave 1''s switches, the letterhead.',
            '  G9-G12  Prove the second copy of the backups, the cable alarm and the alert drill; read System health.',
            '  H       The off-site copy, the lab PC''s part in the backups (with -SyncedBackupDir), and a restore drill on another PC.',
            '  I       The other wave 1 workstations, their printers, and the certificate probe from IT''s machine.',
            '  J, K    Wave 1''s data and decisions, go or no-go, and the parallel run.',
            '  Each wave''s go-live turns on, on the Features screen, the switches its rollout profile lists',
            '  (docs/deployment/MODULE-ROLLOUT-PLAN.md, section 6; docs/modules/features.md).'
        )
    }
    else {
        $exe = Join-Path $InstallDir 'HyFib.HealthCare360.Server.exe'
        $next = @(
            'Next, the load test (docs/testing/LOAD-TESTS.md; checklist E2 to E6):',
            "  E2  On this server: & '$exe' loadtest patients --count 1000000",
            "      then, with HC360_LOADTEST_PASSWORD set: & '$exe' loadtest accounts --count 8",
            '  E3  On the load test laptop: fetch the CA (https://<this server>:7360/api/v1/system/ca-certificate), and check its fingerprint.',
            '  E4  Run the load test with 75 users, then the peak mix: both must end with exit code 0.',
            '  E5  Train wave 1''s staff here, if this server is the training server.',
            '  E6  Remove this test server completely (LOAD-TESTS.md, "Removing the test server") before the live installation.'
        )
    }
    $next | ForEach-Object { Write-Host $_ }
    Write-Host ''
    Write-Host "  Hospital CA fingerprint: $grouped"
    Write-Host "  The record: $RecordDir"
    return (New-StepResult 'done' 'Handed over to the steps done by hand.')
}

# ---------------------------------------------------------------- the steps of an update (-Mode Update)

function Invoke-UpdateServerStep {
    $facts = Get-UpdateFacts
    $script:UpdateFacts = $facts
    $script:HttpsPort = $facts.HttpsPort
    $problems = @(Get-UpdateProblems $facts)
    Save-Evidence 'update-server.json' ([ordered]@{ Facts = $facts; Problems = $problems })
    if ($problems.Count -gt 0) { return (New-StepResult 'failed' "Nothing was changed. $($problems -join ' ')") }
    $what = if ($facts.Kind -eq 'Live') { 'the hospital''s live server' } else { 'a test server (demonstration data is on)' }
    $note = "This is $what. It runs $($facts.Installed.Text); this bundle has $($facts.Package.Text)."
    if ($facts.Direction -eq 'unknown') { $note += ' Neither says its build''s number, so which is later cannot be told: HC360 itself refuses to start on a database a later one changed.' }
    return (New-StepResult 'done' $note)
}

# How a message opens when the hospital is left without HC360.
function Get-NotRunningText { return 'HC360 IS NOT RUNNING: call HyFib now, and use the paper forms of the downtime kit.' }

# Puts back the program files the update replaced, and starts them. When they do not start, which is what they do on a
# database the new build changed, the new ones go back in: the database is theirs. The step's result, with $Problem, why
# the update did not go through.
function Restore-PreviousServer([string] $Problem) {
    $facts = $script:UpdateFacts
    Write-Warning "The update did not go through: $Problem."
    if ((Test-SameProgramFiles $PreviousDir $InstallDir) -and (Test-HealthReady $script:HttpsPort)) {
        return (New-StepResult 'failed' "The update did not go through: $Problem. HC360 was not changed, and runs $($facts.Installed.Text) as before.")
    }
    Write-Step "Putting $($facts.Installed.Text) back"
    Stop-HC360
    Copy-ProgramFiles $PreviousDir $InstallDir
    Start-HC360
    $back = Wait-UpdatedServer { Read-ServerNow } 10
    if ($back.Ready) {
        return (New-StepResult 'failed' "The update did not go through: $Problem. $($facts.Installed.Text) is back and runs, with everything entered before. Send HyFib the newest file in $(Join-Path $DataDir 'logs').")
    }
    Write-Step "$($facts.Installed.Text) does not start on this database: putting $($facts.Package.Text) back in"
    Stop-HC360
    Copy-ProgramFiles $PackageServerDir $InstallDir
    Start-HC360
    $again = Wait-UpdatedServer { Read-ServerNow } 10
    if ($again.Ready -and -not (Get-RunningBuildProblem (Get-RunningBuild $script:HttpsPort) $facts.Package)) {
        return (New-StepResult 'done' "HC360 runs $($facts.Package.Text), at its second start. At the first: $Problem.")
    }
    return (New-StepResult 'failed' "$(Get-NotRunningText) The update did not go through ($Problem), and $($facts.Installed.Text) does not start on the database the new build changed. Nothing is lost: the backup made just before that is the newest in $(Join-Path $DataDir 'backups'), or the folder the settings name, and DEPLOYMENT.md section 7, 'Going back', has the steps. Why is in the newest file in $(Join-Path $DataDir 'logs') and the Windows Application event log.")
}

function Invoke-UpdateStep {
    $facts = $script:UpdateFacts
    if ($facts.Direction -eq 'same' -and (Test-HealthReady $script:HttpsPort) -and -not (Get-RunningBuildProblem (Get-RunningBuild $script:HttpsPort) $facts.Package)) {
        return (New-StepResult 'done' "This server runs $($facts.Package.Text) already: nothing to change.")
    }
    Write-Step "Keeping the program files that run now in $PreviousDir"
    try { Copy-ProgramFiles $InstallDir $PreviousDir }
    catch { return (New-StepResult 'failed' "Nothing was changed. $($_.Exception.Message)") }
    $problem = $null
    try {
        Invoke-ServerUpgrade
        Write-Step "Waiting for $($facts.Package.Text) to answer (up to $UpdateMinutes minutes)"
        $wait = Wait-UpdatedServer { Read-ServerNow } $UpdateMinutes
        if (-not $wait.Ready) { $problem = "the new build does not run: $($wait.Reason)" }
        else { $problem = Get-RunningBuildProblem (Get-RunningBuild $script:HttpsPort) $facts.Package }
    }
    catch { $problem = "the installer stopped ($($_.Exception.Message.TrimEnd('.')))" }
    if ($problem) {
        try { return (Restore-PreviousServer $problem) }
        catch { return (New-StepResult 'failed' "$(Get-NotRunningText) The update did not go through ($problem), and putting $($facts.Installed.Text) back did not either ($($_.Exception.Message.TrimEnd('.'))). Its program files are in $PreviousDir.") }
    }
    return (New-StepResult 'done' "HC360 runs $($facts.Package.Text), and answers /health/ready. It ran $($facts.Installed.Text) before, whose program files are kept in $PreviousDir until the next update.")
}

function Invoke-UpdateDesktopStep {
    $exe = Join-Path $DesktopDir 'HC360Desktop.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { return (New-StepResult 'done' 'HC360 Desktop is not installed on this computer.') }
    $sums = Find-ReleaseSums $PSScriptRoot
    $source = Split-Path -Parent $sums
    $row = @(Test-ReleaseChecksums $sums | Where-Object { $_.Present -and $_.Matches -and $_.File -like 'HC360-Desktop-*.zip' }) | Select-Object -First 1
    if (-not $row) { return (New-StepResult 'failed' 'HC360 Desktop''s package is not beside SHA256SUMS.txt, so HC360 Desktop on this computer was not updated. It keeps working.') }
    $installed = Get-ProgramBuild $exe
    if ($installed -and (Compare-ProductBuild $installed $script:UpdateFacts.Package) -eq 'same') { return (New-StepResult 'done' "HC360 Desktop here is $($installed.Text) already.") }
    $folder = Join-Path $source ([System.IO.Path]::GetFileNameWithoutExtension($row.File))
    Expand-Archive -LiteralPath (Join-Path $source $row.File) -DestinationPath $folder -Force
    # Without -StartWithWindows the installer takes HC360 Desktop out of what starts with Windows: a kiosk or a TV keeps it.
    $keep = @{}
    $run = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue
    if ($run -and $run.PSObject.Properties.Name -contains 'HC360Desktop') { $keep['StartWithWindows'] = $true }
    & (Join-Path $folder 'Install-HC360Desktop.ps1') @keep | Out-Host
    $now = Get-ProgramBuild $exe
    return (New-StepResult 'done' "HC360 Desktop on this computer is $(if ($now) { $now.Text } else { 'updated' }), with its settings as they were. The update closed it for everyone who had it open here, terminal users included: ask them to open it again.")
}

# HC360-Setup, in Program Files, where only administrators may change it: the next update starts from there, and finds the
# bundle's zip where it was downloaded (HC360-Setup.exe, ReleaseZip.cs). It may be what runs this update, and Windows does
# not replace a program that runs, so the one there is renamed first.
function Invoke-UpdaterStep {
    $sums = Find-ReleaseSums $PSScriptRoot
    $row = @(Test-ReleaseChecksums $sums | Where-Object { $_.Present -and $_.Matches -and $_.File -like 'HC360-Setup-*.exe' }) | Select-Object -First 1
    if (-not $row) { return (New-StepResult 'done' 'HC360-Setup is not beside the package, so the Start menu was left as it is.') }
    New-Item -ItemType Directory -Force -Path $UpdaterDir | Out-Null
    $target = Join-Path $UpdaterDir 'HC360-Update.exe'
    if (Test-Path -LiteralPath $target) { Move-Item -LiteralPath $target -Destination "$target.old" -Force }
    Copy-Item -LiteralPath (Join-Path (Split-Path -Parent $sums) $row.File) -Destination $target
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut((Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Update HealthCare360.lnk'))
    $link.TargetPath = $target
    $link.WorkingDirectory = $UpdaterDir
    $link.IconLocation = "$target,0"
    $link.Description = 'Updates the HC360 server on this computer from a bundle HyFib sent. For administrators.'
    $link.Save()
    return (New-StepResult 'done' "The next update starts from 'Update HealthCare360' in the Start menu, once its bundle's zip is downloaded.")
}

function Invoke-UpdateHandoverStep {
    Write-Host ''
    Write-Host "  HC360 on this computer is now $($script:UpdateFacts.Package.Text)." -ForegroundColor Green
    Write-Host '  Staff see it on the sign-in page and in the account menu. Ask them to close HC360 and open it again.'
    Write-Host "  The record: $RecordDir"
    return (New-StepResult 'done' "Updated to $($script:UpdateFacts.Package.Text).")
}

# An update, start to end: one question, then every step. Its exit code: 0 once HC360 runs the new build, 1 when it does not.
function Invoke-Update($Steps, [string] $StatePath) {
    if (-not $Confirmed) {
        Write-Host '    HC360 stops for everyone while it updates, usually for 5 to 10 minutes. Ask staff to save their work first.' -ForegroundColor Yellow
        if (-not (Confirm-Operator 'Type YES to update now, if the bundle''s zip had the SHA-256 HyFib sent you another way (START-HERE.txt, step 1)')) {
            Write-Host '    Nothing was changed.'
            return 1
        }
    }
    $behind = New-Object System.Collections.Generic.List[string]
    foreach ($step in $Steps) {
        Write-Step $step.Title
        try { $result = @(& $step.Action) | Where-Object { $_ -and $_.PSObject.Properties.Name -contains 'Status' } | Select-Object -Last 1 }
        catch { $result = New-StepResult 'failed' $_.Exception.Message }
        if (-not $result) { $result = New-StepResult 'failed' 'The step gave no result.' }
        Set-StepResult $script:DeploymentState $step.Id $result.Status $script:Operator $result.Note
        Save-DeploymentState $script:DeploymentState $StatePath
        if ($result.Status -eq 'done') { Write-Host "    $($result.Note)" -ForegroundColor Green; continue }
        Write-Warning $result.Note
        if (-not $step.Extra) { return 1 }
        $behind.Add($result.Note)
    }
    if ($behind.Count -gt 0) {
        Write-Host ''
        Write-Warning 'HC360 is updated and runs. Still to put right:'
        foreach ($note in $behind) { Write-Host "    - $note" -ForegroundColor Yellow }
    }
    return 0
}

# ---------------------------------------------------------------- the run

$statePath = Join-Path $RecordDir $(if ($Mode -eq 'Update') { 'update-state.json' } else { 'deployment-state.json' })
$steps = Get-DeploymentSteps $Mode
$oneDriveGiven = @(@('SyncedBackupDir', 'BackupStagingDir', 'OneDriveAccount') | Where-Object { $PSBoundParameters.ContainsKey($_) })
$secondCopyProblem = Get-SecondCopyProblem $PSBoundParameters.ContainsKey('SecondaryBackupDir') $SecondaryBackupDir $oneDriveGiven $SyncedBackupDir
if ($secondCopyProblem) { throw $secondCopyProblem }

if ($Plan) {
    $existing = Read-DeploymentState $statePath
    Write-Host "The guided installer's steps for a $Mode installation on $($ComputerName):"
    foreach ($step in $steps) {
        $entry = $null
        if ($existing) { $entry = $existing['Steps'][$step.Id] }
        $status = 'to do'
        if ($entry) { $status = '{0} ({1}, {2})' -f $entry['Status'], (Format-RecordTime $entry['At']), $entry['By'] }
        Write-Host ('  {0,-14} {1,-58} checklist {2,-11} {3}' -f $step.Id, $step.Title, $step.Checklist, $status)
    }
    return
}

# Before anything runs from the package: HC360-Setup.exe checks the bundle's folder the same way, and this covers the
# package run by hand, as START-HERE.txt also says. The folder checked is the release's, with SHA256SUMS.txt (the
# bundle's, with the installers in prerequisites\ it runs), else the package's.
$releaseSums = Find-ReleaseSums $PSScriptRoot
$releaseFolder = if ($releaseSums) { Split-Path -Parent $releaseSums } else { Join-Path $PSScriptRoot '..' }
$folderProblem = Get-ReleaseFolderProblem $releaseFolder
if (-not $folderProblem -and $recordDirGiven) { $folderProblem = Get-GivenFolderProblem $RecordDir (Join-Path $PSScriptRoot '..\deployment-record') $releaseFolder '-RecordDir' }
if (-not $folderProblem -and $kitDirGiven) { $folderProblem = Get-GivenFolderProblem $KitDir (Join-Path $PSScriptRoot '..\workstation-kit') $releaseFolder '-KitDir' }
if ($folderProblem) { throw $folderProblem }

New-Item -ItemType Directory -Force -Path $RecordDir, $EvidenceDir | Out-Null
# Every update starts a record of its own: it reads this server afresh.
if (($Reset -or $Mode -eq 'Update') -and (Test-Path -LiteralPath $statePath)) {
    $kept = Join-Path $RecordDir ('{0}-{1}.json' -f [System.IO.Path]::GetFileNameWithoutExtension($statePath), (Get-Date -Format 'yyyyMMdd-HHmmss'))
    Move-Item -LiteralPath $statePath -Destination $kept
    Write-Host "    The earlier record's state is kept as $kept."
}
$script:DeploymentState = Read-DeploymentState $statePath
if (-not $script:DeploymentState) { $script:DeploymentState = New-DeploymentState $Mode $ComputerName }
elseif ($script:DeploymentState['Mode'] -ne $Mode) {
    throw "The record in $RecordDir is for a $($script:DeploymentState['Mode']) installation, not $Mode. Run with -Reset to start a new record (the old one is kept), or give another -RecordDir."
}
else {
    $nameProblem = Get-ComputerNameChangeProblem $script:DeploymentState $ComputerName
    if ($nameProblem) { throw $nameProblem }
    $script:DeploymentState['ComputerName'] = $ComputerName
}

if ($Mode -eq 'Update') {
    $script:Operator = "$env:USERDOMAIN\$env:USERNAME"
    exit ([int] (Invoke-Update $steps $statePath | Select-Object -Last 1))
}

$script:Operator = "$(Read-Host 'Your name, for the record')".Trim()
if (-not $script:Operator) { throw 'The record needs the name of whoever runs the steps.' }

while ($true) {
    $step = Get-NextStep $steps $script:DeploymentState
    if (-not $step) {
        Write-Host 'Every step of the guided installer is done.' -ForegroundColor Green
        break
    }
    Write-Step "$($step.Title) (checklist $($step.Checklist))"
    $answer = "$(Read-Host '    Run this step now? Type y to run it, anything else to stop here')".Trim()
    if ($answer -notmatch '^(y|yes)$') {
        Write-Host '    Stopped. Run this script again to go on from this step.'
        break
    }
    try { $result = @(& $step.Action) | Where-Object { $_ -and $_.PSObject.Properties.Name -contains 'Status' } | Select-Object -Last 1 }
    catch { $result = New-StepResult 'failed' $_.Exception.Message }
    if (-not $result) { $result = New-StepResult 'failed' 'The step gave no result.' }
    Set-StepResult $script:DeploymentState $step.Id $result.Status $script:Operator $result.Note
    Save-DeploymentState $script:DeploymentState $statePath
    if ($result.Status -eq 'done') {
        Write-Host "    Done. $($result.Note)" -ForegroundColor Green
        continue
    }
    if ($result.Status -eq 'waiting') {
        Write-Host "    $($result.Note)" -ForegroundColor Yellow
        break
    }
    Write-Warning "This step did not pass. $($result.Note)"
    Write-Host '    Put it right, then run this script again: it starts from this step.'
    exit 1
}
