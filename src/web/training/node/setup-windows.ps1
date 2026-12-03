#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Sets up the HC360 staff training portal on this Windows computer, with the Cloudflare Tunnel that brings
    https://hc360.hyfib.com/training to it. README.md in this folder explains each step; this script does them all.

.DESCRIPTION
    Run it in an administrator PowerShell. It can be run again at any time, and each step checks what is there
    already: after "git pull", to start the new version of the portal; with a new video package; or to put back what
    was changed by hand.

    1. Node.js 22.16 or newer (the portal's database needs node:sqlite's StatementSync.columns) and cloudflared:
       found, or installed with winget when -InstallPrerequisites is given.
    2. The tunnel (not with -SkipTunnel): "cloudflared tunnel login" once, in the browser (choose hyfib.com); the
       tunnel -TunnelName, created when it is missing; -Hostname routed to it; and its config.yml, checked. Once this
       computer has set the tunnel up, a later run changes nothing at Cloudflare and needs neither the login nor the
       network for it (-OverwriteDns sets it up there again).
    3. The first accounts, from HR's staff list (-Roster): user names and temporary passwords in
       <AccountsDir>\credentials.csv, for HR. A staff list is used once; HR adds later staff in the portal. And a new
       video package (-ZipFolder): every HC360-Training-Videos*.zip part checked and unzipped into a folder of its own,
       while the portal still runs; if one cannot be unzipped, nothing is changed.
    4. The portal, stopped if it runs, its database copied to the backups, then the portal copied from this repository
       to <DataDir>\app: the running portal does not change when the repository's folder does (another branch, a file
       being edited) until this script runs again.
    5. The videos: the new package, if any, put in place of the one unzipped before, in <DataDir>\videos; every
       module's video looked for; and <DataDir>\Videos by department made again: a folder per department with its
       videos in the order to watch them, as links to those videos, so it takes no more disk space.
    6. The database, <DataDir>\database\training.sqlite: its migrations, and the accounts of step 3.
    7. Starting with Windows, whether or not anyone signs in, from scheduled tasks (Task Scheduler, folder
       HyFib\Training): "HC360 training portal", the portal, which answers the internet through the tunnel, as LOCAL
       SERVICE, and "HC360 training tunnel" as SYSTEM, each starting its program again 10 seconds after it stops;
       "HC360 training backup", a copy of the database every night at 02:30 as NETWORK SERVICE, the newest 30 kept; and
       no sleep or hibernation on mains power.
    8. The checks: the portal on 127.0.0.1, then through the tunnel at https://<Hostname>/training.

    <DataDir> and <AccountsDir> are made private to SYSTEM, the Administrators and you: the database holds each
    person's progress, credentials.csv their temporary passwords, and the tunnel's credentials let whoever has them
    serve hc360.hyfib.com/training. The portal's task, and the backup's, each run with an identity of their own (the task
    SID, "NT TASK\HyFib-Training-<task>") and only the right to pass through folders, and may read or change only
    what they need: the portal reads the portal's copy and the videos, and changes the database and its own logs; the
    backup reads the portal's copy, and changes the database and the backups. Neither can read the tunnel's
    credentials or the accounts' files, or change what SYSTEM runs. This makes a fault in the portal that let someone
    run code there much less useful to them than SYSTEM was, but it is not a wall: their token is still LOCAL SERVICE's,
    in the groups Users and Authenticated Users (so it reads what those may read), and such a process can get the
    account's usual privileges back by registering a task of its own ("FullPowers"), then SYSTEM with a known
    "potato" attack. A dedicated standard user account would close that; it is not done here.

    A run of this script changes the rules of a folder the portal's or the backup's account may change only when that
    account has none there yet, and stops, changing nothing, if it finds a link (a junction, a symbolic or hard link) in
    one: before anything else touches those folders, every process of those accounts that names <DataDir> is stopped.

    Node.js and cloudflared must be installed for all users in Program Files, not reached through a link (as nvm's
    C:\Program Files\nodejs is): the tasks run them, so only an administrator may be able to change them.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File src\web\training\node\setup-windows.ps1 -ZipFolder C:\hc360-zips -Roster C:\hc360-accounts\staff.csv -InstallPrerequisites

    The first run: installs Node.js and cloudflared, sets up the tunnel (a browser opens for the Cloudflare login),
    makes the accounts, unzips the videos from C:\hc360-zips, sets up the start-up tasks and checks it all.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File src\web\training\node\setup-windows.ps1

    After "git pull": copies the new version of the portal, applies its migrations, starts it again and checks it.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File src\web\training\node\setup-windows.ps1 -Remove

    Stops the portal and the tunnel and removes the scheduled tasks. The data, the accounts' files and the tunnel stay.
#>
[CmdletBinding()]
param(
    # The folder with the video package's zip files (HC360-Training-Videos-part-1-of-6.zip and the others). Leave it
    # out when the videos are in <DataDir>\videos already. An administrator window does not see the drives mapped in
    # your normal session (a network drive): copy the zips to a folder on C: first.
    [string] $ZipFolder,
    # HR's staff list: a CSV file with the columns name and department (../README.md, "One-time setup", step 7).
    [string] $Roster,
    # The portal's own folder: the database, the videos, the logs, the backups and the tunnel's files.
    [string] $DataDir = 'C:\hc360-training',
    # Where credentials.csv (user names and temporary passwords) and users.sql are written. Keep it safe.
    [string] $AccountsDir = 'C:\hc360-accounts',
    # Where the nightly copies of the database go (default <DataDir>\backups): better another disk, or a share the
    # computer's own account (DOMAIN\COMPUTER$, as which NETWORK SERVICE reaches a share) may write to.
    [string] $BackupDir,
    # The tunnel's address. The demo's Worker on hc360.hyfib.com sends /training there: training-origin.hyfib.com unless
    # the GitHub repository variable TRAINING_ORIGIN says https://<another Hostname>.
    [string] $Hostname = 'training-origin.hyfib.com',
    [string] $TunnelName = 'hc360-training',
    # The port on 127.0.0.1 the portal answers on. Only the tunnel reaches it.
    [ValidateRange(1024, 65535)] [int] $Port = 8790,
    # Installs Node.js LTS and cloudflared with winget (into Program Files) when they are missing there, and Node.js when
    # it is too old.
    [switch] $InstallPrerequisites,
    # Sets up the portal without the tunnel (and without cloudflared): to try it on this computer first. A tunnel set up
    # before is left as it is.
    [switch] $SkipTunnel,
    # Sets the tunnel up at Cloudflare again, even when this computer did before, and lets "cloudflared tunnel route dns"
    # replace a DNS record <Hostname> has already: only when that name is for this portal alone.
    [switch] $OverwriteDns,
    # Stops the portal and the tunnel and removes the scheduled tasks. The data, the accounts' files and the tunnel stay.
    [switch] $Remove
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Expand-Archive and Invoke-WebRequest are many times slower in Windows PowerShell while they draw a progress bar.
$ProgressPreference = 'SilentlyContinue'
# Cloudflare takes TLS 1.2 and newer, which Windows PowerShell does not always offer by itself.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$TaskPath = '\HyFib\Training\'
$PortalTask = 'HC360 training portal'
$TunnelTask = 'HC360 training tunnel'
$BackupTask = 'HC360 training backup'
# The accounts the tasks run as: the portal, which answers the internet, as LOCAL SERVICE; the backup as NETWORK SERVICE,
# which reaches a share as the computer itself; the tunnel (cloudflared, as its own Windows service runs) as SYSTEM.
$LocalService = 'S-1-5-19'
$NetworkService = 'S-1-5-20'
$System = 'S-1-5-18'
# node:sqlite's StatementSync.columns(), which node/bindings.mjs uses, came in Node.js 22.16 and 23.11.
$MinimumNode = [version] '22.16.0'
$MinimumNode23 = [version] '23.11.0'

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }
function Write-Done([string] $Message) { Write-Host "    $Message" }

# A path as PowerShell resolves it here, also for one that does not exist yet, without a trailing backslash.
function Get-FullPath([string] $Path) {
    return [System.IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)).TrimEnd('\')
}

# A path given to this script, made full; one on a drive this window does not see is named, with what to do, rather
# than failing with "Cannot find drive". An administrator window does not see the drive letters mapped in your normal
# session: a network drive, subst, some cloud drives.
function Resolve-GivenPath([string] $Path, [string] $Name) {
    if ($Path -match '^([A-Za-z]):' -and -not (Test-Path -LiteralPath "$($Matches[1]):\")) {
        throw "$Name ($Path) is on drive $($Matches[1].ToUpper()):, which this window does not see. An administrator window does not see the drives mapped in your normal session (a network drive, subst, some cloud drives). Use a folder on C: instead; for the video zips, copy them to one first, for example C:\hc360-zips."
    }
    return Get-FullPath $Path
}

# A folder this script makes private and writes start-up scripts (.cmd) for: a folder of its own on a local disk, in
# plain ASCII and without the characters cmd.exe gives a meaning to, outside the repository (its files name people).
function Assert-OwnFolder([string] $Path, [string] $Name, [string] $Repository) {
    if ($Path -notmatch '^[A-Za-z]:\\[\x20-\x7E]+$' -or $Path -match '[%!^&|<>"()]') {
        throw "$Name must be a folder on a local disk, like C:\hc360-training, written in plain letters and digits without % ! ^ & | < > ( ) or quotes: $Path"
    }
    $taken = @($env:SystemRoot, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData, $env:USERPROFILE, (Split-Path -Parent $env:USERPROFILE))
    foreach ($folder in $taken) {
        if ($folder -and $Path -ieq $folder.TrimEnd('\')) { throw "$Name cannot be ${Path}: use a folder of its own, like C:\hc360-training." }
    }
    if ($Path -ieq $Repository -or $Path.StartsWith("$Repository\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "$Name ($Path) is inside the repository. Choose a folder outside it: its files name people and hold passwords."
    }
}

# Only SYSTEM, the Administrators and the person running this may open the folder and what it holds.
function Set-PrivateAcl([string] $Path) {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $none = [System.Security.AccessControl.PropagationFlags]::None
    $identities = @(
        (New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-18'),
        (New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-544'),
        [System.Security.Principal.WindowsIdentity]::GetCurrent().User)
    foreach ($identity in $identities) {
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($identity, 'FullControl', $inherit, $none, 'Allow')))
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

# The SID Task Scheduler puts in a task's processes, "NT TASK\<task path, with - for \>": S-1-5-87 and the SHA-1 of that
# name in capitals (UTF-16), as five numbers, as "schtasks /showsid" shows it. Worked out, not looked up, so that
# folders are opened to a task before it is registered (as Get-ServiceSid in deploy\windows\Enable-HC360Replication.ps1).
function Get-TaskSid([string] $TaskPath, [string] $TaskName) {
    $name = ($TaskPath + $TaskName).Trim('\').Replace('\', '-')
    $sha = [System.Security.Cryptography.SHA1]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($name.ToUpperInvariant())) } finally { $sha.Dispose() }
    $parts = for ($i = 0; $i -lt 20; $i += 4) { [BitConverter]::ToUInt32($hash, $i) }
    return 'S-1-5-87-' + ($parts -join '-')
}

# Lets a task's own SID read (ReadAndExecute) or change (Modify) a folder and what it holds, or one file (-File). The
# folder's other rules stay; one set before for the same SID is replaced. Set again on each run: it also passes the
# rule on to what was moved in since (a moved file keeps the rules of the folder it came from).
function Grant-TaskAccess([string] $Path, [string] $Sid, [string] $Rights, [switch] $File) {
    # The rules only: the owner is left as it is.
    $type = if ($File) { 'System.Security.AccessControl.FileSecurity' } else { 'System.Security.AccessControl.DirectorySecurity' }
    $acl = New-Object $type -ArgumentList $Path, ([System.Security.AccessControl.AccessControlSections]::Access)
    $identity = New-Object System.Security.Principal.SecurityIdentifier $Sid
    $acl.PurgeAccessRules($identity)
    $inherit = if ($File) { [System.Security.AccessControl.InheritanceFlags]::None } else { [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit' }
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($identity, $Rights, $inherit, [System.Security.AccessControl.PropagationFlags]::None, 'Allow')))
    Set-Acl -LiteralPath $Path -AclObject $acl
}

# A folder the portal's or the backup's account may change holds no link, nor is one: this script (as an administrator)
# opens the database there and sets the folders' rules, and a link put there by those accounts could send what it
# writes, or the rules it sets, to another file or folder (C:\Windows, say).
function Assert-NoLink([string] $Folder) {
    if (-not (Test-Path -LiteralPath $Folder)) { return }
    $top = Get-Item -LiteralPath $Folder -Force
    $items = @($top)
    if (-not ($top.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { $items += @(Get-ChildItem -LiteralPath $Folder -Force -Recurse -ErrorAction SilentlyContinue) }
    foreach ($item in $items) {
        $linked = ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -or ($item -is [System.IO.FileInfo] -and $item.LinkType -eq 'HardLink')
        if ($linked) { throw "$($item.FullName) is a link, which this setup never makes: something has changed a folder the portal's or the backup's account may change. Nothing was changed. Look at it, and remove the link, before running this again." }
    }
}

# Lets a task's SID change a folder (Assert-NoLink first): only when that SID has no rule of its own there yet, that is
# when this script made the folder or has not opened it to that task before. A folder the task could already change is
# left as it is: its rules are never set again, so a link the task put there could not carry them elsewhere.
function Initialize-TaskFolder([string] $Path, [string] $Sid) {
    Assert-NoLink $Path
    $own = @((Get-Acl -LiteralPath $Path).GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq $Sid })
    if (-not $own.Count) { Grant-TaskAccess $Path $Sid 'Modify' }
}

function New-Folder([string] $Path) {
    $created = -not (Test-Path -LiteralPath $Path)
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    return $created
}

# Text with Windows line ends, in UTF-8 (without a byte order mark unless -Bom: cloudflared's YAML and cmd.exe want
# none; Windows PowerShell reads a .ps1 without one as ANSI).
function Write-TextFile([string] $Path, [string] $Text, [switch] $Bom) {
    $lines = $Text -split "`r?`n"
    [System.IO.File]::WriteAllText($Path, (($lines -join "`r`n").TrimEnd() + "`r`n"), (New-Object System.Text.UTF8Encoding($Bom.IsPresent)))
}

# A string as a single-quoted PowerShell literal.
function ConvertTo-PsLiteral([string] $Value) { return "'" + $Value.Replace("'", "''") + "'" }

# Runs a program with its output shown here, and returns its exit code. Windows PowerShell turns a program's error
# output into errors where it captures it, and -ErrorAction Stop would end the script at the first: hence Continue.
function Invoke-Program([string] $Exe, [string[]] $Arguments) {
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $Exe @Arguments 2>&1 | ForEach-Object { Write-Host "    $_" } }
    finally { $ErrorActionPreference = $preference }
    return $LASTEXITCODE
}

# A program's standard output, as one string; what it writes to its error output is shown.
function Get-ProgramOutput([string] $Exe, [string[]] $Arguments) {
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = & $Exe @Arguments 2>&1 | ForEach-Object {
            if ($_ -is [System.Management.Automation.ErrorRecord]) { Write-Host "    $_"; return }
            "$_"
        }
        return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Text = (@($lines) -join "`n").Trim() }
    }
    finally { $ErrorActionPreference = $preference }
}

function Update-PathFromRegistry {
    $machine = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    $user = [Environment]::GetEnvironmentVariable('Path', 'User')
    $env:Path = (@($machine, $user) | Where-Object { $_ }) -join ';'
}

function Install-WithWinget([string] $Id) {
    $winget = Get-Command 'winget.exe' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $winget) { throw "winget is not on this computer: install $Id by hand (README.md in this folder, What you need), then run this again." }
    Write-Done "winget install $Id"
    $code = Invoke-Program $winget.Path @('install', '--id', $Id, '--exact', '--silent', '--accept-source-agreements', '--accept-package-agreements')
    # winget says so in words when the package was there already or wants a restart; whether it worked is checked next.
    if ($code -ne 0) { Write-Done "winget exit code $code" }
    Update-PathFromRegistry
}

function Get-NodeVersion([string] $Node) {
    $result = Get-ProgramOutput $Node @('--version')
    if ($result.Text -match 'v(\d+)\.(\d+)\.(\d+)') { return [version] "$($Matches[1]).$($Matches[2]).$($Matches[3])" }
    return $null
}

function Test-NodeVersion($Version) {
    if (-not $Version) { return $false }
    if ($Version.Major -eq 23) { return $Version -ge $MinimumNode23 }
    return $Version -ge $MinimumNode
}

# The Program Files folders (64-bit and 32-bit), as this PowerShell, 64- or 32-bit, names them.
function Get-ProgramFilesFolder {
    return @($env:ProgramW6432, $env:ProgramFiles, ${env:ProgramFiles(x86)} | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\') } | Select-Object -Unique)
}

# Whether a program the scheduled tasks may run is one only an administrator can change: in Program Files, and reached
# through no link on the way (nvm for Windows makes C:\Program Files\nodejs a link to a folder in the user's AppData).
# One in a person's own folders (nvm, fnm, scoop, a winget link), or elsewhere on the disk, could be replaced by them,
# and would then run as the task.
function Test-AdminOnlyProgram([string] $Path) {
    $full = [System.IO.Path]::GetFullPath($Path)
    $root = Get-ProgramFilesFolder | Where-Object { $full.StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
    if (-not $root) { return $false }
    $item = Get-Item -LiteralPath $full -Force -ErrorAction SilentlyContinue
    while ($item) {
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { return $false }
        if ($item.FullName.TrimEnd('\') -ieq $root) { return $true }
        $item = if ($item -is [System.IO.FileInfo]) { $item.Directory } else { $item.Parent }
    }
    return $false
}

# The first Node.js in Program Files (Test-AdminOnlyProgram) that is new enough, on the Path or where its installer puts
# it; else the first one found, or $null. AdminOnly says whether it may be used; the version is read only when it may.
function Find-Node {
    $paths = @(Get-Command 'node.exe' -CommandType Application -All -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
    foreach ($folder in (Get-ProgramFilesFolder)) { $paths += Join-Path $folder 'nodejs\node.exe' }
    $first = $null
    foreach ($path in ($paths | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        $adminOnly = Test-AdminOnlyProgram $path
        $found = [pscustomobject]@{ Path = $path; AdminOnly = $adminOnly; Version = $(if ($adminOnly) { Get-NodeVersion $path }) }
        if ($adminOnly -and (Test-NodeVersion $found.Version)) { return $found }
        if (-not $first -or (-not $first.AdminOnly -and $adminOnly)) { $first = $found }
    }
    return $first
}

# cloudflared in Program Files (Test-AdminOnlyProgram), on the Path or where its installer puts it: its path, or $null.
# $script:cloudflaredElsewhere names one found anywhere else, for the message.
function Find-Cloudflared {
    $paths = @(Get-Command 'cloudflared.exe' -CommandType Application -All -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
    foreach ($folder in (Get-ProgramFilesFolder)) { $paths += Join-Path $folder 'cloudflared\cloudflared.exe' }
    $script:cloudflaredElsewhere = $null
    foreach ($path in ($paths | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { continue }
        if (Test-AdminOnlyProgram $path) { return $path }
        if (-not $script:cloudflaredElsewhere) { $script:cloudflaredElsewhere = $path }
    }
    return $null
}

function Invoke-Node([string[]] $Arguments, [string] $Failure) {
    $code = Invoke-Program $script:node (@('--disable-warning=ExperimentalWarning') + $Arguments)
    if ($code -ne 0) { throw "$Failure (node exit code $code)." }
}

# The portal, and with -Tunnel the tunnel, stopped and kept from starting again until their tasks are registered anew.
# Stopping a task ends its launcher (cmd.exe), not always the program the launcher started: those are found by their
# command line. Without -Tunnel a tunnel set up before runs on, as it was.
function Stop-Training([switch] $Tunnel) {
    $names = @($PortalTask)
    $marks = @($appDir)
    if ($Tunnel) { $names += $TunnelTask; $marks += $tunnelConfig }
    foreach ($name in $names) {
        $task = Get-ScheduledTask -TaskPath $TaskPath -TaskName $name -ErrorAction SilentlyContinue
        if (-not $task) { continue }
        $task | Disable-ScheduledTask | Out-Null
        $task | Stop-ScheduledTask
    }
    $ours = @(Get-CimInstance -ClassName Win32_Process -Filter "Name = 'node.exe' OR Name = 'cloudflared.exe'" | Where-Object {
            $line = $_.CommandLine
            $line -and @($marks | Where-Object { $line.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 }).Count -gt 0
        })
    # And anything else the portal's or the backup's account runs that names <DataDir>: those accounts may change folders
    # this script then works in, and nothing of theirs may be changing them meanwhile.
    $ours += @(Get-CimInstance -ClassName Win32_Process | Where-Object {
            $_.CommandLine -and $_.CommandLine.IndexOf($DataDir, [StringComparison]::OrdinalIgnoreCase) -ge 0 -and
            @($ours | Where-Object ProcessId -EQ $_.ProcessId).Count -eq 0 -and
            @('S-1-5-19', 'S-1-5-20') -contains (Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid -ErrorAction SilentlyContinue).Sid
        })
    foreach ($process in $ours) {
        Write-Done "Stopping $($process.Name) (process $($process.ProcessId))"
        Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue
        Wait-Process -Id $process.ProcessId -Timeout 15 -ErrorAction SilentlyContinue
    }
}

# The id of the tunnel this computer set up before, when it is still the one asked for: the record the last setup wrote
# (name, id and host name) agrees with the credentials file beside it. Else $null: the tunnel is set up at Cloudflare.
function Get-SetUpTunnel([string] $Record, [string] $Credentials, [string] $Name, [string] $HostName) {
    if (-not (Test-Path -LiteralPath $Record) -or -not (Test-Path -LiteralPath $Credentials)) { return $null }
    try { $id = [string] (Get-Content -LiteralPath $Credentials -Raw | ConvertFrom-Json).TunnelID }
    catch { return $null }
    if (-not $id) { return $null }
    if ((Get-Content -LiteralPath $Record -Raw).Trim() -ne "$Name $id $HostName") { return $null }
    return $id
}

# A task, as $Account (a SID): SYSTEM, or LOCAL SERVICE or NETWORK SERVICE with a SID of its own (Get-TaskSid) and no
# privilege but the one to pass through folders (Task Scheduler takes away the others, SeImpersonatePrivilege included).
# It starts in $WorkingDirectory, which the account must be able to open.
function Register-TrainingTask([string] $Name, [string] $Execute, [string] $Argument, [object[]] $Triggers,
    [timespan] $TimeLimit, [int] $RestartCount, [string] $Description, [string] $Account, [string] $WorkingDirectory) {
    $action = New-ScheduledTaskAction -Execute $Execute -Argument $Argument -WorkingDirectory $WorkingDirectory
    if ($Account -eq $System) { $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest }
    else {
        $principal = New-ScheduledTaskPrincipal -UserId $Account -LogonType ServiceAccount -RunLevel Limited -ProcessTokenSidType Unrestricted `
            -RequiredPrivilege 'SeChangeNotifyPrivilege'
    }
    # Priority 4 is a normal program's. Task Scheduler's own, 7, would run the program, and what it starts, below normal.
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -DontStopOnIdleEnd `
        -MultipleInstances IgnoreNew -ExecutionTimeLimit $TimeLimit -RestartCount $RestartCount -RestartInterval (New-TimeSpan -Minutes 1) -Priority 4
    Register-ScheduledTask -TaskName $Name -TaskPath $TaskPath -Action $action -Trigger $Triggers -Principal $principal `
        -Settings $settings -Description $Description -Force | Out-Null
}

# At start-up, and every 5 minutes from now: with IgnoreNew, the later ones only start the task when it is not running
# (its launcher ended), as the HC360 installer's database watchdog does.
function New-KeepRunningTriggers {
    return @((New-ScheduledTaskTrigger -AtStartup), (New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)))
}

function Get-HttpStatus([string] $Url) {
    try { return [int] (Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 20).StatusCode }
    catch {
        $exception = $_.Exception
        if ($exception.PSObject.Properties['Response'] -and $exception.Response) { return [int] $exception.Response.StatusCode }
        return 0
    }
}

# The portal answers as it should: its sign-in page, and 401 for "who am I" without a session.
function Wait-Portal([string] $Base, [int] $Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ($true) {
        $page = Get-HttpStatus "$Base/training"
        $me = Get-HttpStatus "$Base/training/api/me"
        if ($page -eq 200 -and $me -eq 401) { return "$Base/training answered 200, and /training/api/me 401" }
        if ((Get-Date) -ge $deadline) { throw "$Base/training answered $page and /training/api/me $me (0: no answer), not 200 and 401." }
        Start-Sleep -Seconds 3
    }
}

function Show-LogTail([string] $Path) {
    if (Test-Path -LiteralPath $Path) {
        Write-Host "    The end of $Path`:"
        Get-Content -LiteralPath $Path -Tail 15 | ForEach-Object { Write-Host "      $_" }
    }
}

# ------------------------------------------------------------------------------------------------- the paths

$repoTraining = Split-Path -Parent $PSScriptRoot
$repository = Get-FullPath (Join-Path $repoTraining '..\..\..')
if (-not (Test-Path -LiteralPath (Join-Path $repoTraining 'worker.mjs'))) { throw "This script must run from the repository's src\web\training\node folder: $PSScriptRoot" }
$DataDir = Resolve-GivenPath $DataDir '-DataDir'
$AccountsDir = Resolve-GivenPath $AccountsDir '-AccountsDir'
Assert-OwnFolder $DataDir '-DataDir' $repository
Assert-OwnFolder $AccountsDir '-AccountsDir' $repository
$BackupDir = if ($BackupDir) { Resolve-GivenPath $BackupDir '-BackupDir' } else { Join-Path $DataDir 'backups' }
if ($Hostname -notmatch '^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$') { throw "-Hostname must be a host name such as training-origin.hyfib.com: $Hostname" }
if ($TunnelName -notmatch '^[A-Za-z0-9][A-Za-z0-9_-]*$') { throw "-TunnelName must be letters, digits, - and _: $TunnelName" }

$appDir = Join-Path $DataDir 'app'
$appServer = Join-Path $appDir 'node\server.mjs'
$videos = Join-Path $DataDir 'videos'
$byDepartment = Join-Path $DataDir 'Videos by department'
$package = Join-Path $videos 'HC360-Training-Videos'
# A new package is unzipped here first, while the portal runs (the same disk, so it is then moved into place at once).
$incoming = Join-Path $DataDir 'videos-incoming'
$logs = Join-Path $DataDir 'logs'
$portalLogs = Join-Path $logs 'portal'
$backupLogs = Join-Path $logs 'backup'
# The database has a folder of its own, the one place in <DataDir> the portal's account may change. Before it, it was
# <DataDir>\training.sqlite, moved here by the first run that finds it there.
$databaseDir = Join-Path $DataDir 'database'
$database = Join-Path $databaseDir 'training.sqlite'
$oldDatabase = Join-Path $DataDir 'training.sqlite'
$portalSid = Get-TaskSid $TaskPath $PortalTask
$backupSid = Get-TaskSid $TaskPath $BackupTask
$tunnelDir = Join-Path $DataDir 'cloudflared'
$tunnelConfig = Join-Path $tunnelDir 'config.yml'
$tunnelCredentials = Join-Path $tunnelDir 'tunnel.json'
$tunnelRecord = Join-Path $tunnelDir 'tunnel-setup.txt'
$usersSql = Join-Path $AccountsDir 'users.sql'
$credentials = Join-Path $AccountsDir 'credentials.csv'
$loaded = Join-Path $AccountsDir 'users.sql.loaded'
$local = "http://127.0.0.1:$Port"

if ($Remove) {
    Write-Step 'Stopping the training portal and the tunnel, and removing their scheduled tasks'
    Stop-Training -Tunnel
    foreach ($name in @($PortalTask, $TunnelTask, $BackupTask)) {
        $task = Get-ScheduledTask -TaskPath $TaskPath -TaskName $name -ErrorAction SilentlyContinue
        if ($task) { $task | Unregister-ScheduledTask -Confirm:$false; Write-Done "Removed the task '$name'." }
    }
    Write-Done "Left as they are: $DataDir (the database, the videos, the backups, the logs), $AccountsDir, and the tunnel"
    Write-Done "$TunnelName with its DNS record ('cloudflared tunnel delete $TunnelName' deletes the tunnel; the record"
    Write-Done "$Hostname is removed in Cloudflare's dashboard, hyfib.com > DNS)."
    return
}
if ($ZipFolder) {
    $ZipFolder = Resolve-GivenPath $ZipFolder '-ZipFolder'
    if (-not (Test-Path -LiteralPath $ZipFolder -PathType Container)) { throw "-ZipFolder is not a folder: $ZipFolder" }
}
if ($Roster) {
    $Roster = Resolve-GivenPath $Roster '-Roster'
    if (-not (Test-Path -LiteralPath $Roster -PathType Leaf)) { throw "-Roster is not a file: $Roster" }
}
# Decided before anything opens the database (opening it creates it).
$freshDatabase = -not (Test-Path -LiteralPath $database) -and -not (Test-Path -LiteralPath $oldDatabase)
$problems = New-Object System.Collections.Generic.List[string]

# ------------------------------------------------------------------------------------------------- 1. programs

Write-Step 'Node.js and cloudflared'
$found = Find-Node
if (-not $found -or -not $found.AdminOnly -or -not (Test-NodeVersion $found.Version)) {
    $have = if (-not $found) { 'no Node.js' }
    elseif (-not $found.AdminOnly) { "Node.js only at $($found.Path), outside Program Files or reached through a link (nvm, a person's own copy), where others than an administrator may change it" }
    else { "Node.js $($found.Version) ($($found.Path))" }
    if (-not $InstallPrerequisites) {
        throw "The portal needs Node.js $MinimumNode or newer installed for all users in Program Files (the start-up tasks run it), and this computer has $have. Run this again with -InstallPrerequisites, or install the LTS from https://nodejs.org."
    }
    Install-WithWinget 'OpenJS.NodeJS.LTS'
    $found = Find-Node
    if (-not $found -or -not $found.AdminOnly -or -not (Test-NodeVersion $found.Version)) {
        throw "Node.js $MinimumNode or newer is still not found in Program Files (before: $have). Install the LTS from https://nodejs.org, then run this again."
    }
}
$node = $found.Path
Write-Done "Node.js $($found.Version): $node"
if ($node -match '[%!^&|<>"]') { throw "Node.js is in a folder the start-up script cannot name ($node): install it in its usual place." }

$cloudflared = $null
if (-not $SkipTunnel) {
    $cloudflared = Find-Cloudflared
    if (-not $cloudflared) {
        $where = if ($script:cloudflaredElsewhere) { "cloudflared is only at $script:cloudflaredElsewhere, outside Program Files or reached through a link, where others than an administrator may change it, and the tunnel's task runs it as SYSTEM." } else { 'cloudflared is not on this computer.' }
        if (-not $InstallPrerequisites) { throw "$where Run this again with -InstallPrerequisites, or install it for all users (README.md in this folder, What you need)." }
        Install-WithWinget 'Cloudflare.cloudflared'
        $cloudflared = Find-Cloudflared
        if (-not $cloudflared) { throw "cloudflared is still not found in Program Files ($where) Install it by hand (README.md in this folder, What you need), then run this again." }
    }
    if ($cloudflared -match '[%!^&|<>"]') { throw "cloudflared is in a folder the start-up script cannot name ($cloudflared): install it in its usual place." }
    Write-Done "$((Get-ProgramOutput $cloudflared @('--version')).Text): $cloudflared"
}

# ------------------------------------------------------------------------------------------------- the folders

Write-Step 'The folders'
# <DataDir>'s rules are set when it is made, and not again: set again, they would pass on into the folders the portal's
# and the backup's accounts may change, and through any link there. <AccountsDir> is theirs to nobody but those three.
if (New-Folder $DataDir) { Set-PrivateAcl $DataDir }
elseif (-not (Get-Acl -LiteralPath $DataDir).AreAccessRulesProtected) { Write-Warning "$DataDir is not private (its rules were changed): make it private to SYSTEM, the Administrators and you." }
New-Folder $AccountsDir | Out-Null
Set-PrivateAcl $AccountsDir
foreach ($folder in @($DataDir, $AccountsDir)) { Write-Done "$folder (SYSTEM, the Administrators and $([Environment]::UserName) only)" }
foreach ($folder in @($logs, $portalLogs, $backupLogs, $videos, $tunnelDir, $databaseDir)) { New-Folder $folder | Out-Null }
if ((New-Folder $BackupDir) -and -not $BackupDir.StartsWith('\\')) { Set-PrivateAcl $BackupDir }
Write-Done "Backups: $BackupDir"

# ------------------------------------------------------------------------------------------------- 2. the tunnel

if (-not $SkipTunnel) {
    Write-Step "The tunnel $TunnelName to $Hostname"
    $tunnelId = Get-SetUpTunnel $tunnelRecord $tunnelCredentials $TunnelName $Hostname
    if ($tunnelId -and -not $OverwriteDns) {
        Write-Done "This computer set up the tunnel $TunnelName ($tunnelId) and $Hostname before: nothing to change at Cloudflare."
    }
    else {
        $cert = Join-Path $env:USERPROFILE '.cloudflared\cert.pem'
        if (-not (Test-Path -LiteralPath $cert)) {
            Write-Done 'A browser opens: sign in to Cloudflare and choose hyfib.com (once on this computer).'
            $code = Invoke-Program $cloudflared @('tunnel', 'login')
            if ($code -ne 0 -or -not (Test-Path -LiteralPath $cert)) { throw "cloudflared tunnel login did not finish (exit code $code): run this again." }
        }

        $list = Get-ProgramOutput $cloudflared @('tunnel', 'list', '--output', 'json', '--name', $TunnelName)
        if ($list.ExitCode -ne 0) { throw "cloudflared could not list the tunnels (exit code $($list.ExitCode))." }
        $tunnelId = $null
        if ($list.Text -and $list.Text -ne 'null') {
            # Assigned first: Windows PowerShell's ConvertFrom-Json writes an array as one object, which foreach then enumerates.
            $tunnels = $list.Text | ConvertFrom-Json
            foreach ($tunnel in $tunnels) {
                if ($tunnel -and $tunnel.name -eq $TunnelName) { $tunnelId = [string] $tunnel.id }
            }
        }
        if (-not $tunnelId) {
            if (Test-Path -LiteralPath $tunnelCredentials) { Remove-Item -LiteralPath $tunnelCredentials -Force }
            $code = Invoke-Program $cloudflared @('tunnel', 'create', '--credentials-file', $tunnelCredentials, $TunnelName)
            if ($code -ne 0) { throw "cloudflared could not create the tunnel $TunnelName (exit code $code)." }
            $tunnelId = [string] (Get-Content -LiteralPath $tunnelCredentials -Raw | ConvertFrom-Json).TunnelID
            Write-Done "Created the tunnel $TunnelName ($tunnelId)."
        }
        else { Write-Done "The tunnel $TunnelName is there already ($tunnelId)." }

        # Its credentials file: the one written here before; or the one "cloudflared tunnel create" wrote in your profile,
        # when the tunnel was made by hand (README.md, step 4); or fetched again from Cloudflare.
        $credentialsId = $null
        if (Test-Path -LiteralPath $tunnelCredentials) {
            try { $credentialsId = [string] (Get-Content -LiteralPath $tunnelCredentials -Raw | ConvertFrom-Json).TunnelID } catch { $credentialsId = $null }
        }
        if ($credentialsId -ne $tunnelId) {
            $byHand = Join-Path $env:USERPROFILE ".cloudflared\$tunnelId.json"
            if (Test-Path -LiteralPath $byHand) { Copy-Item -LiteralPath $byHand -Destination $tunnelCredentials -Force }
            else {
                $code = Invoke-Program $cloudflared @('tunnel', 'token', '--cred-file', $tunnelCredentials, $tunnelId)
                if ($code -ne 0) { throw "cloudflared could not fetch the credentials of the tunnel $TunnelName (exit code $code)." }
            }
            Write-Done "Its credentials: $tunnelCredentials"
        }

        $route = @('tunnel', 'route', 'dns')
        if ($OverwriteDns) { $route += '--overwrite-dns' }
        $code = Invoke-Program $cloudflared ($route + @($tunnelId, $Hostname))
        if ($code -ne 0) {
            throw "cloudflared could not point $Hostname at the tunnel (exit code $code). If $Hostname has a DNS record already and is for this portal alone, run this again with -OverwriteDns."
        }
        Write-TextFile $tunnelRecord "$TunnelName $tunnelId $Hostname"
    }

    Write-TextFile $tunnelConfig @"
# The Cloudflare Tunnel of the HC360 training portal: written by setup-windows.ps1, which writes it again on each run.
# Only /training and what is under it reach the portal; anything else gets 404 from Cloudflare.
tunnel: $tunnelId
credentials-file: '$($tunnelCredentials.Replace("'", "''"))'
ingress:
  - hostname: $Hostname
    path: '^/training(/.*)?`$'
    service: http://127.0.0.1:$Port
  - service: http_status:404
"@
    $code = Invoke-Program $cloudflared @('tunnel', '--config', $tunnelConfig, 'ingress', 'validate')
    if ($code -ne 0) { throw "cloudflared does not accept $tunnelConfig (exit code $code)." }
    Write-Done "Its configuration: $tunnelConfig"
}

# ------------------------------------------------------------------------------------------------- 3. the accounts

if ($Roster) {
    Write-Step 'The accounts, from the staff list'
    if (Test-Path -LiteralPath $credentials) {
        Write-Done "$credentials is there already: the accounts were made from a staff list before, and are kept. HR adds"
        Write-Done 'new staff in the portal (Staff accounts); to make every account again, move that folder away first.'
    }
    else {
        Invoke-Node @((Join-Path $repoTraining 'scripts\roster.mjs'), $Roster, $AccountsDir) 'The accounts could not be made from the staff list'
    }
}

# ------------------------------------------------------------------------------------------------- 3. a new package

# Unzipped while the portal still runs, into a folder of its own: a part that cannot be unzipped (damaged, cut short)
# changes nothing, and the portal runs on with the videos it has. Step 5 puts the package in place.
if ($ZipFolder) {
    Write-Step "The video package in $ZipFolder"
    $zips = @(Get-ChildItem -LiteralPath $ZipFolder -Filter 'HC360-Training-Videos*.zip' -File | Sort-Object Name)
    if ($zips.Count -eq 0) { throw "There is no HC360-Training-Videos*.zip in $ZipFolder." }
    $parts = @()
    $counts = @()
    foreach ($zip in $zips) {
        if ($zip.Name -match '-part-(\d+)-of-(\d+)\.zip$') { $parts += [int] $Matches[1]; $counts += [int] $Matches[2] }
    }
    $partCount = @($counts | Select-Object -Unique)
    if ($partCount.Count -gt 1) { throw "$ZipFolder holds parts of more than one video package: keep only the newest one's." }
    if ($partCount.Count -eq 1) {
        $missing = @(1..$partCount[0] | Where-Object { $parts -notcontains $_ })
        if ($missing.Count) { throw "Part $($missing -join ', ') of $($partCount[0]) is not in $ZipFolder." }
    }
    # The videos are stored in the zips as they are, so unzipped they take about the zips' size, beside the old ones.
    $need = [long] ($zips | Measure-Object -Property Length -Sum).Sum
    $drive = Get-PSDrive -Name $DataDir.Substring(0, 1) -PSProvider FileSystem
    if ($drive.Free -lt $need * 1.1) {
        throw "Unzipping the video package needs about $([math]::Ceiling($need * 1.1 / 1GB)) GB free on $($drive.Name):, and it has $([math]::Floor($drive.Free / 1GB)) GB. Make room, then run this again."
    }
    if (Test-Path -LiteralPath $incoming) { Remove-Item -LiteralPath $incoming -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $incoming | Out-Null
    try {
        foreach ($zip in $zips) {
            Write-Done "Unzipping $($zip.Name) ($([math]::Round($zip.Length / 1MB)) MB)"
            Expand-Archive -LiteralPath $zip.FullName -DestinationPath $incoming -Force
        }
        if (-not (Test-Path -LiteralPath (Join-Path $incoming 'HC360-Training-Videos') -PathType Container)) {
            throw "they hold no HC360-Training-Videos folder: are they the video package?"
        }
    }
    catch {
        Remove-Item -LiteralPath $incoming -Recurse -Force -ErrorAction SilentlyContinue
        throw "The video package in $ZipFolder could not be unzipped, so nothing was changed and the portal runs on as it was: $($_.Exception.Message)"
    }
}

# ------------------------------------------------------------------------------------------------- 4. the portal

Write-Step "The portal: $appDir"
Stop-Training -Tunnel:(-not $SkipTunnel)
# What still listens on the port is not ours: the portal could not start.
$listener = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
    $owner = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
    $what = if ($owner) { "$($owner.ProcessName) (process $($owner.Id))" } else { "process $($listener.OwningProcess)" }
    throw "Port $Port is taken by $what. Stop it (a portal started by hand?) or choose another -Port, then run this again."
}

# The folders the portal's and the backup's accounts may change, checked now that nothing of theirs runs, and again
# before each step that works in them.
$taskFolders = @($databaseDir, $portalLogs, $backupLogs)
if (-not $BackupDir.StartsWith('\\')) { $taskFolders += $BackupDir }
foreach ($folder in $taskFolders) { Assert-NoLink $folder }
# A database from before its folder of its own: copied there (new files, with the folder's rules), with its write-ahead
# log, now that the portal is stopped; then the old one is removed.
if ((Test-Path -LiteralPath $oldDatabase) -and -not (Test-Path -LiteralPath $database)) {
    # Copied under names of their own first, then renamed: the database and its log arrive together or not at all, and
    # the old ones are removed only when all are in place.
    $parts = @('', '-wal', '-shm' | Where-Object { Test-Path -LiteralPath "$oldDatabase$_" })
    try {
        foreach ($suffix in $parts) { Copy-Item -LiteralPath "$oldDatabase$suffix" -Destination "$database$suffix.moving" }
        foreach ($suffix in $parts) { Rename-Item -LiteralPath "$database$suffix.moving" -NewName (Split-Path -Leaf "$database$suffix") }
    }
    catch {
        foreach ($suffix in $parts) { Remove-Item -LiteralPath "$database$suffix.moving", "$database$suffix" -Force -ErrorAction SilentlyContinue }
        throw "The database could not be moved into $databaseDir, so it was left where it was: $($_.Exception.Message) Run this again."
    }
    foreach ($suffix in $parts) { Remove-Item -LiteralPath "$oldDatabase$suffix" -Force }
    Write-Done "The database moved to $databaseDir, the folder the portal's own account may change."
}
$env:HC360_TRAINING_DATA = $databaseDir
$env:HC360_TRAINING_PORT = "$Port"
if (-not $freshDatabase -and (Test-Path -LiteralPath $appServer)) {
    # With the version that made it, before the new one changes it.
    $before = Join-Path $BackupDir ('training-{0:yyyy-MM-dd-HHmmss}-before-update.sqlite' -f (Get-Date))
    Invoke-Node @($appServer, '--backup', $before) 'The database could not be copied before the update'
}
$robocopy = Join-Path $env:SystemRoot 'System32\robocopy.exe'
$output = & $robocopy $repoTraining $appDir /MIR /XD test e2e node_modules /XF setup-windows.ps1 /NFL /NDL /NJH /NJS /NP /R:2 /W:2
if ($LASTEXITCODE -ge 8) { $output | ForEach-Object { Write-Host "    $_" }; throw "The portal could not be copied to $appDir (robocopy exit code $LASTEXITCODE)." }
Write-Done "Copied from $repoTraining"

# ------------------------------------------------------------------------------------------------- 5. the videos

Write-Step "The videos: $videos"
if ($ZipFolder) {
    # The new package takes the place of the one unzipped before: a video of an older package left beside the new
    # ones could be the one the portal finds first. Two renames on the same disk; if the second fails, the old
    # package is put back.
    $replaced = Join-Path $DataDir 'videos-replaced'
    if (Test-Path -LiteralPath $replaced) { Remove-Item -LiteralPath $replaced -Recurse -Force }
    try {
        if (Test-Path -LiteralPath $package) { Move-Item -LiteralPath $package -Destination $replaced }
        Move-Item -LiteralPath (Join-Path $incoming 'HC360-Training-Videos') -Destination $package
    }
    catch {
        if (-not (Test-Path -LiteralPath $package) -and (Test-Path -LiteralPath $replaced)) { Move-Item -LiteralPath $replaced -Destination $package }
        throw "The new videos could not take the place of the old ones, which are back as they were: $($_.Exception.Message) Run this again."
    }
    Remove-Item -LiteralPath $incoming -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $replaced -Recurse -Force -ErrorAction SilentlyContinue
    Write-Done "The new package is in place of the videos unzipped before."
}
$videoRoot = if (Test-Path -LiteralPath $package -PathType Container) { $package } else { $videos }
$env:HC360_TRAINING_VIDEOS = $videoRoot
$modules = Get-Content -LiteralPath (Join-Path $appDir 'content\modules.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$moduleIds = @($modules | ForEach-Object { [string] $_.id })
# The portal finds <id>.mp4 in the folder or up to two folders down (node/bindings.mjs, FolderR2).
$present = @{}
Get-ChildItem -LiteralPath $videoRoot -Filter '*.mp4' -File -Recurse -Depth 2 -ErrorAction SilentlyContinue | ForEach-Object { $present[$_.BaseName] = $true }
$absent = @($moduleIds | Where-Object { -not $present.ContainsKey($_) })
if ($absent.Count -eq 0) { Write-Done "All $($moduleIds.Count) modules' videos are in $videoRoot." }
else {
    $problem = "$($absent.Count) of the $($moduleIds.Count) modules' videos are not in $videoRoot (such as $(($absent | Select-Object -First 3) -join ', ')): staff see 'not uploaded yet' for them. Run this again with -ZipFolder and the folder that holds the HC360-Training-Videos zip files, for example -ZipFolder 'C:\hc360-zips'."
    Write-Warning $problem
    $problems.Add($problem)
}
# A folder per department with its videos in the order to watch them, made again on each run: hard links to the videos
# above, so no more disk space (scripts/department-folders.mjs). For HR, or to copy one department's folder to a USB
# stick; watching there counts for nothing in the portal. Not having them does not stop the portal.
if ($absent.Count -lt $moduleIds.Count) {
    try {
        Invoke-Node @((Join-Path $appDir 'scripts\department-folders.mjs'), $videoRoot, $byDepartment) 'The folders of videos by department could not be made'
    }
    catch {
        Write-Warning $_.Exception.Message
        $problems.Add($_.Exception.Message)
    }
}

# ------------------------------------------------------------------------------------------------- 6. the database

Write-Step "The database: $database"
foreach ($folder in $taskFolders) { Assert-NoLink $folder }
Invoke-Node @($appServer, '--migrate') 'The database could not be brought up to date'
if (Test-Path -LiteralPath $usersSql) {
    if ($freshDatabase -or -not (Test-Path -LiteralPath $loaded)) {
        Invoke-Node @($appServer, '--apply', $usersSql) 'The accounts could not be put in the database'
        Write-TextFile $loaded "users.sql was put in $database on $(Get-Date -Format 'yyyy-MM-dd HH:mm'). setup-windows.ps1 puts it in again only into a new database."
        Write-Done "The accounts of $usersSql are in. User names and temporary passwords: $credentials"
    }
    else { Write-Done "The accounts of $usersSql are in already." }
}
elseif ($freshDatabase) {
    $problem = "The database has no accounts: run this again with -Roster and HR's staff list, a CSV file with the columns name and department, for example -Roster 'C:\hc360-accounts\staff.csv'."
    Write-Warning $problem
    $problems.Add($problem)
}

# ------------------------------------------------------------------------------------------------- 7. start-up

Write-Step 'Starting with Windows'
# What the portal's task (LOCAL SERVICE, with its own SID) and the backup's (NETWORK SERVICE, the same) may use; nothing
# else in <DataDir> or <AccountsDir> is open to them. The videos have a second folder of links to them, and each file's
# rules are the last folder's to pass them on: both folders give the portal the same.
foreach ($folder in @($appDir, $videos, $byDepartment)) {
    if (Test-Path -LiteralPath $folder) { Grant-TaskAccess $folder $portalSid 'ReadAndExecute' }
}
Grant-TaskAccess $appDir $backupSid 'ReadAndExecute'
Initialize-TaskFolder $databaseDir $portalSid
Initialize-TaskFolder $portalLogs $portalSid
Initialize-TaskFolder $databaseDir $backupSid
Initialize-TaskFolder $backupLogs $backupSid
if (-not $BackupDir.StartsWith('\\')) { Initialize-TaskFolder $BackupDir $backupSid }
Write-Done "The portal runs as LOCAL SERVICE ($portalSid), the backup as NETWORK SERVICE ($backupSid): each reads and changes only its own folders."

$portalLog = Join-Path $portalLogs 'portal.log'
$portalScript = Join-Path $DataDir 'start-portal.cmd'
Write-TextFile $portalScript @"
@echo off
rem The HC360 training portal. The scheduled task "$PortalTask" runs this as LOCAL SERVICE from Windows' start-up.
rem Written by setup-windows.ps1, which writes it again on each run. The portal starts again 10 seconds after it stops.
set "HC360_TRAINING_DATA=$databaseDir"
set "HC360_TRAINING_VIDEOS=$videoRoot"
set "HC360_TRAINING_PORT=$Port"
set "LOG=$portalLog"
:run
if exist "%LOG%" for %%F in ("%LOG%") do if %%~zF GEQ 10485760 move /y "%LOG%" "%LOG%.1" >nul
>>"%LOG%" echo %date% %time% Starting the portal
"$node" --disable-warning=ExperimentalWarning "$appServer" >>"%LOG%" 2>&1
>>"%LOG%" echo %date% %time% The portal stopped, exit code %errorlevel%
ping -n 11 127.0.0.1 >nul
goto run
"@
Grant-TaskAccess $portalScript $portalSid 'ReadAndExecute' -File
Register-TrainingTask $PortalTask 'cmd.exe' "/d /c `"$portalScript`"" (New-KeepRunningTriggers) ([TimeSpan]::Zero) 999 `
    "The HC360 staff training portal on http://127.0.0.1:$Port/training, as LOCAL SERVICE (setup-windows.ps1). Logs: $portalLogs" $LocalService $appDir
Write-Done "The task '$PortalTask'"

if (-not $SkipTunnel) {
    $tunnelLog = Join-Path $logs 'tunnel.log'
    Write-TextFile (Join-Path $DataDir 'start-tunnel.cmd') @"
@echo off
rem The Cloudflare Tunnel of the HC360 training portal. The scheduled task "$TunnelTask" runs this as SYSTEM from
rem Windows' start-up. Written by setup-windows.ps1, which writes it again on each run. The tunnel starts again 10
rem seconds after it stops.
set "LOG=$tunnelLog"
:run
if exist "%LOG%" for %%F in ("%LOG%") do if %%~zF GEQ 10485760 move /y "%LOG%" "%LOG%.1" >nul
>>"%LOG%" echo %date% %time% Starting the tunnel
"$cloudflared" tunnel --no-autoupdate --config "$tunnelConfig" run >>"%LOG%" 2>&1
>>"%LOG%" echo %date% %time% The tunnel stopped, exit code %errorlevel%
ping -n 11 127.0.0.1 >nul
goto run
"@
    Register-TrainingTask $TunnelTask 'cmd.exe' "/d /c `"$(Join-Path $DataDir 'start-tunnel.cmd')`"" (New-KeepRunningTriggers) ([TimeSpan]::Zero) 999 `
        "The Cloudflare Tunnel that brings https://$Hostname/training to the HC360 training portal (setup-windows.ps1). Logs: $logs" $System $DataDir
    Write-Done "The task '$TunnelTask'"
}

$backupScript = Join-Path $DataDir 'backup.ps1'
$backupText = @'
# The nightly copy of the HC360 training portal's database. The scheduled task "@TASK@" runs this as NETWORK SERVICE.
# Written by setup-windows.ps1, which writes it again on each run. The newest 30 copies are kept.
$ErrorActionPreference = 'Stop'
$env:HC360_TRAINING_DATA = @DATA@
$backups = @BACKUPS@
$log = @LOG@
New-Item -ItemType Directory -Force -Path $backups | Out-Null
$file = Join-Path $backups ('training-{0:yyyy-MM-dd-HHmmss}.sqlite' -f (Get-Date))
# Windows PowerShell turns node's error output into errors, which Stop would end this at.
$ErrorActionPreference = 'Continue'
$output = & @NODE@ --disable-warning=ExperimentalWarning @SERVER@ --backup $file 2>&1
$code = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
Add-Content -LiteralPath $log -Encoding UTF8 -Value ('{0:yyyy-MM-dd HH:mm:ss} exit code {1}: {2}' -f (Get-Date), $code, (@($output | ForEach-Object { "$_" }) -join ' '))
if ($code -ne 0) { exit $code }
Get-ChildItem -LiteralPath $backups -Filter 'training-*.sqlite' -File | Sort-Object Name -Descending | Select-Object -Skip 30 | Remove-Item -Force
exit 0
'@
$backupText = $backupText.Replace('@TASK@', $BackupTask).Replace('@DATA@', (ConvertTo-PsLiteral $databaseDir)).Replace('@BACKUPS@', (ConvertTo-PsLiteral $BackupDir))
$backupText = $backupText.Replace('@LOG@', (ConvertTo-PsLiteral (Join-Path $backupLogs 'backup.log'))).Replace('@NODE@', (ConvertTo-PsLiteral $node)).Replace('@SERVER@', (ConvertTo-PsLiteral $appServer))
Write-TextFile $backupScript $backupText -Bom
Grant-TaskAccess $backupScript $backupSid 'ReadAndExecute' -File
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
Register-TrainingTask $BackupTask $powershell "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$backupScript`"" `
    @(New-ScheduledTaskTrigger -Daily -At '02:30') (New-TimeSpan -Hours 1) 2 "A copy of the HC360 training portal's database every night, the newest 30 kept in $BackupDir, as NETWORK SERVICE (setup-windows.ps1)." `
    $NetworkService $appDir
Write-Done "The task '$BackupTask' (every night at 02:30, into $BackupDir)"

# Awake on mains power: asleep, the portal and the tunnel are offline. On battery, Windows' own settings stay.
foreach ($setting in @('standby-timeout-ac', 'hibernate-timeout-ac')) {
    $code = Invoke-Program 'powercfg.exe' @('/change', $setting, '0')
    if ($code -ne 0) { Write-Warning "Windows did not take 'powercfg /change $setting 0' (exit code $code)." }
}
Write-Done 'No sleep or hibernation on mains power. A laptop still sleeps when its lid is closed (Control Panel > Power Options).'

Start-ScheduledTask -TaskPath $TaskPath -TaskName $PortalTask
if (-not $SkipTunnel) { Start-ScheduledTask -TaskPath $TaskPath -TaskName $TunnelTask }

# ------------------------------------------------------------------------------------------------- 8. the checks

Write-Step 'The checks'
try { Write-Done (Wait-Portal $local 90) }
catch { Show-LogTail $portalLog; throw "The portal did not start: $($_.Exception.Message)" }
if (-not $SkipTunnel) {
    try {
        Clear-DnsClientCache -ErrorAction SilentlyContinue
        Write-Done (Wait-Portal "https://$Hostname" 180)
    }
    catch {
        Show-LogTail $tunnelLog
        $problem = "The portal does not answer through the tunnel yet: $($_.Exception.Message) Open https://$Hostname/training in a browser: if it shows the sign-in page, the tunnel works (Cloudflare can turn away scripts). Otherwise see the tunnel's log, $tunnelLog; if the tunnel or its DNS record was changed at Cloudflare, run this again with -OverwriteDns."
        Write-Warning $problem
        $problems.Add($problem)
    }
}

Write-Step 'Done'
Write-Done "The portal: $local/training on this computer$(if (-not $SkipTunnel) { ", https://$Hostname/training through the tunnel" })."
if (Test-Path -LiteralPath $credentials) { Write-Done "User names and temporary passwords: $credentials. Give them to HR, and keep the file safe." }
if (Test-Path -LiteralPath $byDepartment) { Write-Done "Videos by department: $byDepartment (copy a department's folder to share it)." }
Write-Done "Logs: $logs. Backups: $BackupDir (every night at 02:30; copy them off this computer too)."
Write-Done "Task Scheduler, folder HyFib\Training: the portal (LOCAL SERVICE)$(if (-not $SkipTunnel) { ', the tunnel (SYSTEM)' }) and the backup (NETWORK SERVICE)."
Write-Done 'After a git pull, run this script again (without -ZipFolder and -Roster): it updates the portal and restarts it.'
if (-not $SkipTunnel) {
    Write-Host ''
    Write-Host 'Once, if it is not done yet:'
    if ($Hostname -ne 'training-origin.hyfib.com') {
        Write-Host "  - In GitHub, Settings > Secrets and variables > Actions > Variables: the repository variable TRAINING_ORIGIN = https://$Hostname"
    }
    Write-Host '  - Actions > Demo site > Run workflow. It sends hc360.hyfib.com/training to this computer and checks it.'
    Write-Host '  - Open https://hc360.hyfib.com/training and sign in as training.admin (its temporary password is in credentials.csv).'
    Write-Host "  $env:USERPROFILE\.cloudflared\cert.pem lets whoever has it manage hyfib.com's tunnels and DNS: keep it, or delete it"
    Write-Host '  when this computer no longer needs to change the tunnel (cloudflared tunnel login makes it again).'
}
if ($problems.Count) {
    Write-Host ''
    Write-Host 'To put right:' -ForegroundColor Yellow
    foreach ($problem in $problems) { Write-Host "  - $problem" -ForegroundColor Yellow }
    exit 1
}
