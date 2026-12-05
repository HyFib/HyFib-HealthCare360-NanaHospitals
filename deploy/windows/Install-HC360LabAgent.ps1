#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs (or upgrades) the HC360 lab agent on the PC a serial lab analyser is cabled to.

.DESCRIPTION
    The lab agent relays a serial analyser's COM port to the HC360 server, which runs the analyser's protocol. It is a
    Windows service, so it keeps relaying when nobody is signed in to the PC.
    - Copies the agent to Program Files.
    - Registers the "HC360LabAgent" service: its own virtual account (NT SERVICE\HC360LabAgent), automatic start, and
      restart on failure. Registers its Event Log source.
    - With -EnrolmentCode: enrols this PC with the server. The server must present a certificate from the hospital CA
      whose fingerprint you give (the server installer prints it). The device secret is protected for this PC, and the
      configuration folder can be read only by SYSTEM, Administrators and the agent's service account, which may change
      it, so that it saves the hospital CA's rollover (CA-ROLLOVER.md).
    - With -BackupSyncedFolder: sets up the backup witness (SRS BKS-04, DEPLOYMENT.md section 8). The server copies its
      backups into a folder the OneDrive client syncs; the same OneDrive account on this PC brings them here. The witness
      checks each backup against the manifest the server wrote, copies the newest whole one into a vault outside OneDrive
      (-BackupVaultDir, within -BackupVaultQuotaGb, 120 GB by default), and reports to the server, which shows it in
      Administration > Backups and System health. The installer makes the vault with the agent's rights, lets the agent's
      service account read the synced folder, and sets the folder to "Always keep on this device" (its files downloaded,
      never online-only). With -BackupDatabaseOnly, for a disk smaller than the documents, only the backups' db folder is
      checked and kept: in OneDrive > Settings > Account > Choose folders, sync only that folder to this PC.
      -NoBackupWitness stops it; the vault is left as it is.
    - Starts the service.
    Then, in HC360: Lab setup > Analysers > Connection, choose "Serial port through a lab agent", this agent and the COM
    port.

.EXAMPLE
    # First installation: create the code in Administration > Devices > Enrol a device (device type: Lab analyser agent)
    .\Install-HC360LabAgent.ps1 -ServerUrl https://HC360-SRV:7360/ -CaFingerprint 'AB12 CD34 ...' -EnrolmentCode ABCD-EFGH `
        -AgentName 'Haematology PC'

.EXAMPLE
    # Upgrade in place (the enrolment is kept)
    .\Install-HC360LabAgent.ps1

.EXAMPLE
    # The backup witness, on the lab PC signed in to OneDrive with the account the server's backups go to
    .\Install-HC360LabAgent.ps1 -BackupSyncedFolder 'C:\Users\lab\OneDrive - Nana Hospitals\HC360-Backups' -BackupVaultDir D:\HC360-Vault

.EXAMPLE
    # Remove the agent (revoke the device in Administration > Devices as well)
    .\Install-HC360LabAgent.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string] $PackagePath = $PSScriptRoot,
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HyFib\HC360 Lab Agent'),
    [string] $ServerUrl,
    [string] $CaFingerprint,
    [string] $EnrolmentCode,
    [string] $AgentName = "$env:COMPUTERNAME lab agent",
    [string] $BackupSyncedFolder,
    [string] $BackupVaultDir,
    [ValidateRange(1, 100000)] [int] $BackupVaultQuotaGb = 120,
    [switch] $BackupDatabaseOnly,
    [switch] $NoBackupWitness,
    [switch] $Uninstall
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$ServiceName = 'HC360LabAgent'
$ServiceAccount = "NT SERVICE\$ServiceName"
$ExeName = 'HC360LabAgent.exe'
$EventSource = 'HyFib HC360 Lab Agent'
$DataDir = Join-Path $env:ProgramData 'HyFib\HC360LabAgent'
$ConfigPath = Join-Path $DataDir 'agent.json'

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }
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
    $writes = [System.Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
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
        $others = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object {
                "$($_.AccessControlType)" -eq 'Allow' -and -not ($_.PropagationFlags -band [System.Security.AccessControl.PropagationFlags]::InheritOnly) -and
                $_.IdentityReference.Value -notin @('S-1-3-0', 'S-1-3-4') -and -not (Test-TrustedOwner $_.IdentityReference) -and ($_.FileSystemRights -band $writes) })
        if (-not (Test-TrustedOwner $owner) -and -not ($protected -and $null -ne $owner -and (Get-UnsplitAdministratorSids) -contains $owner.Value)) { $at }
        elseif ($others.Count -gt 0) { $at }
        elseif (-not (Test-TrustedOwner $owner)) { $script:Adopted.Add($at) }
        if ($item.PSIsContainer) { foreach ($child in @(Get-ChildItem -LiteralPath $at -Force)) { $pending.Push($child.FullName) } }
    }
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

# Only SYSTEM, Administrators and the agent's own service account; nothing inherited from the parent folder, and owned by
# Administrators. -ServiceWrite lets the agent change what is in the folder: the configuration folder, where it saves the
# hospital CA's rollover in agent.json (CA-ROLLOVER.md), writing a new file beside it and putting it in its place.
function New-AgentAcl([switch] $ServiceWrite) {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    $none = [System.Security.AccessControl.PropagationFlags]::None
    foreach ($identity in @('NT AUTHORITY\SYSTEM', 'BUILTIN\Administrators')) {
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($identity, 'FullControl', $inherit, $none, 'Allow')))
    }
    $rights = if ($ServiceWrite) { 'Modify' } else { 'ReadAndExecute' }
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($ServiceAccount, $rights, $inherit, $none, 'Allow')))
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)))
    return , $acl
}

# Prepares $Path, a folder of the agent's, before anything is read from it or written to it, and says whether it was made
# now (with administrators' rights alone from the start). One there already must hold nothing someone else could have put
# there (Get-ForeignItems): an agent.json with a server of their own in it, say. Nothing of such a folder is taken over:
# with -PutAside it is renamed <name>.not-from-an-administrator-<time> and made anew (the PC is then enrolled again);
# without, the installer stops. What a local administrator's own account owns in a folder an HC360 installer protected is
# an earlier installation's: Administrators own it from now on.
function Initialize-AgentFolder([string] $Path, [switch] $PutAside) {
    if (Test-Path -LiteralPath $Path) {
        $foreign = @(Get-ForeignItems $Path)
        if ($foreign.Count -eq 0) {
            Set-AdoptedOwner
            return $false
        }
        if (-not $PutAside) {
            throw ("{0} item(s) in {1}, the first {2}, are junctions or links, or belong to someone other than administrators and services, or may be changed by them, so the installer takes none of it over. Delete the folder, then run the installer again." -f $foreign.Count, $Path, $foreign[0])
        }
        $aside = (Split-Path -Leaf $Path) + ".not-from-an-administrator-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
        Write-Warning ("{0} holds what someone other than administrators owns or may change ({1}): it is renamed {2}, nothing in it is used, and a new one is made." -f $Path, $foreign[0], $aside)
        Rename-Item -LiteralPath $Path -NewName $aside
    }
    $parent = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
    New-ProtectedDirectory $Path (New-AdministratorsAcl)
    if (-not (Test-MadeHere $Path)) { throw "$Path was made by someone else while the installer made it: run the installer again." }
    return $true
}

# Gives $Path, prepared by Initialize-AgentFolder, the rights of New-AgentAcl, and Administrators own everything in it: what
# the installer put there, which an administrator's own account owns when User Account Control is off.
function Set-AgentAcl([string] $Path, [switch] $ServiceWrite) {
    Set-Acl -LiteralPath $Path -AclObject (New-AgentAcl -ServiceWrite:$ServiceWrite)
    icacls.exe $Path /setowner '*S-1-5-32-544' /T /C /Q | Out-Null
}

# The backup witness's settings from the parameters (SRS BKS-04), checked before anything changes: $null when they leave it
# as it is, else the arguments of 'HC360LabAgent.exe witness' and the two folders (none when it is stopped). Both folders are
# full paths on this PC's drives, and the vault is outside OneDrive and apart from the synced folder: OneDrive would bring a
# deletion or an encryption into it.
function Get-BackupWitnessPlan([string] $SyncedFolder, [string] $VaultDir, [int] $QuotaGb, [switch] $DatabaseOnly, [switch] $Off, [string] $ConfigPath) {
    if ($Off) {
        if ($SyncedFolder) { throw 'Give -BackupSyncedFolder or -NoBackupWitness, not both.' }
        return [pscustomobject]@{ Arguments = @('witness', '--off', '--config', $ConfigPath); SyncedFolder = $null; VaultDir = $null }
    }
    if (-not $SyncedFolder) {
        if ($VaultDir -or $DatabaseOnly) { throw 'Give -BackupSyncedFolder, this PC''s copy of the backups'' OneDrive folder, with -BackupVaultDir or -BackupDatabaseOnly.' }
        return $null
    }
    if (-not $VaultDir) { $VaultDir = "$env:SystemDrive\HC360-Vault" }
    $synced = $SyncedFolder.Trim().TrimEnd('\')
    $vault = $VaultDir.Trim().TrimEnd('\')
    foreach ($path in @($synced, $vault)) {
        if ($path -notmatch '^[A-Za-z]:\\[^\\]') {
            throw "$path is not a full path on a drive of this PC: the backup witness needs folders of its own, such as C:\Users\lab\OneDrive - Nana Hospitals\HC360-Backups and D:\HC360-Vault."
        }
    }
    if ($vault -ieq $synced -or $vault.StartsWith("$synced\", [System.StringComparison]::OrdinalIgnoreCase) -or $synced.StartsWith("$vault\", [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "The vault $vault and the synced folder $synced must not be one inside the other: OneDrive would bring a deletion or an encryption into the vault."
    }
    if (@($vault.Split('\') | Where-Object { $_ -like 'OneDrive*' }).Count -gt 0) {
        throw "The vault $vault is in a OneDrive folder: give a folder OneDrive does not sync, such as D:\HC360-Vault."
    }
    $arguments = @('witness', '--synced-folder', $synced, '--vault', $vault, '--quota-gb', [string] $QuotaGb, '--config', $ConfigPath)
    if ($DatabaseOnly) { $arguments += '--database-only' }
    return [pscustomobject]@{ Arguments = $arguments; SyncedFolder = $synced; VaultDir = $vault }
}

# Prepares the backup witness's folders. The vault is made with the agent's rights (New-AgentAcl -ServiceWrite: SYSTEM,
# Administrators, and the agent's service account, which may change what is in it); one there already must be a folder of
# its own (no junction or link) that administrators or services own, and is left as it is, as setting its rights again
# would go through every file in it. The agent's service account may read the synced folder, which is set to "Always keep
# on this device" (attrib +P -U), its files downloaded rather than online-only: the witness never downloads one. With
# -DatabaseOnly, its db folder alone. Returns whether the synced folder is on this PC yet.
function Set-BackupWitnessFolders([string] $SyncedFolder, [string] $VaultDir, [switch] $DatabaseOnly) {
    if (Test-Path -LiteralPath $VaultDir) {
        if (Test-ReparsePoint $VaultDir) { throw "The vault $VaultDir is a junction or a link: give a folder of its own." }
        $owner = (Get-Acl -LiteralPath $VaultDir).GetOwner([System.Security.Principal.SecurityIdentifier])
        if (-not (Test-TrustedOwner $owner)) { throw "The vault $VaultDir belongs to $($owner.Value), not to administrators: give a new folder, or delete this one first." }
    }
    else {
        $parent = Split-Path -Parent $VaultDir
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
        New-ProtectedDirectory $VaultDir (New-AgentAcl -ServiceWrite)
        if (-not (Test-MadeHere $VaultDir)) { throw "$VaultDir was made by someone else while the installer made it: run the installer again." }
    }

    if (-not (Test-Path -LiteralPath $SyncedFolder)) { return $false }
    icacls.exe $SyncedFolder /grant "*$(Get-ServiceSid $ServiceName):(OI)(CI)RX" /C /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "The lab agent could not be let read $SyncedFolder (icacls exit code $LASTEXITCODE)." }
    $pinned = if ($DatabaseOnly) { Join-Path $SyncedFolder 'db' } else { $SyncedFolder }
    if (Test-Path -LiteralPath $pinned) {
        attrib.exe -U +P $pinned | Out-Null
        attrib.exe -U +P (Join-Path $pinned '*') /S /D | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "$pinned could not be set to ""Always keep on this device"" (attrib exit code $LASTEXITCODE): right-click it in File Explorer and choose it, or the witness reports its files as not downloaded."
        }
    }
    return $true
}

function Stop-Agent {
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Stopped') {
        Write-Step 'Stopping the running lab agent'
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    }
    return $service
}

# ---------------------------------------------------------------- uninstall
if ($Uninstall) {
    if (Stop-Agent) {
        Write-Step "Removing the '$ServiceName' service"
        sc.exe delete $ServiceName | Out-Null
    }
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    Write-Host ''
    Write-Host "The lab agent is removed. Its enrolment is still in $DataDir." -ForegroundColor Green
    Write-Host 'If this PC no longer relays analysers, delete that folder and revoke the device in Administration > Devices.'
    return
}

# ---------------------------------------------------------------- checks
if (-not (Test-Path (Join-Path $PackagePath $ExeName))) {
    throw "The lab agent package was not found at '$PackagePath' (expected $ExeName). Extract HC360-LabAgent-<version>-win-x64.zip and run this script from it."
}
$enrol = -not [string]::IsNullOrWhiteSpace($EnrolmentCode)
if ($enrol) {
    if (-not $ServerUrl -or $ServerUrl -notmatch '^https://') { throw 'Give the server address, for example -ServerUrl https://HC360-SRV:7360/' }
    if (-not $CaFingerprint) { throw 'Give the hospital CA fingerprint that the server installer printed, for example -CaFingerprint "AB12 CD34 ..."' }
}
elseif (-not (Test-Path $ConfigPath)) {
    throw 'This PC is not enrolled yet. Create a code in Administration > Devices (device type: Lab analyser agent), then run again with -ServerUrl, -CaFingerprint and -EnrolmentCode.'
}
$witness = Get-BackupWitnessPlan -SyncedFolder $BackupSyncedFolder -VaultDir $BackupVaultDir -QuotaGb $BackupVaultQuotaGb -DatabaseOnly:$BackupDatabaseOnly -Off:$NoBackupWitness -ConfigPath $ConfigPath

# ---------------------------------------------------------------- folders, before anything is read from them
# %ProgramData%\HyFib, then the configuration and program folders: made now with administrators' rights alone, or checked
# for anything someone else put there (Initialize-AgentFolder). A configuration folder put aside means enrolling again.
Set-HyFibFolderAcl -PutAside
$null = Initialize-AgentFolder $DataDir -PutAside
$null = Initialize-AgentFolder $InstallDir
if (-not $enrol -and -not (Test-Path -LiteralPath $ConfigPath)) {
    throw "The lab agent's configuration was not an administrator's, so it was put aside (above). Enrol this PC again: create a code in Administration > Devices, then run again with -ServerUrl, -CaFingerprint and -EnrolmentCode."
}

$existing = Stop-Agent

# ---------------------------------------------------------------- files
Write-Step "Copying the lab agent to $InstallDir"
robocopy $PackagePath $InstallDir /MIR /XF 'Install-HC360LabAgent.ps1' /NFL /NDL /NJH /NJS /NP /R:2 /W:2 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying files failed (robocopy exit code $LASTEXITCODE)." }
$exePath = Join-Path $InstallDir $ExeName

# ---------------------------------------------------------------- service (its account must exist before the folder rights name it)
if (-not $existing) {
    Write-Step "Registering the Windows service '$ServiceName'"
    New-Service -Name $ServiceName `
        -BinaryPathName "`"$exePath`"" `
        -DisplayName 'HyFib HC360 Lab Agent' `
        -Description 'Relays serial laboratory analysers to the HyFib HealthCare360 server. Runs without anyone signed in.' `
        -StartupType Automatic | Out-Null
}
sc.exe config $ServiceName obj= $ServiceAccount start= auto | Out-Null
sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
sc.exe failureflag $ServiceName 1 | Out-Null

if (-not [System.Diagnostics.EventLog]::SourceExists($EventSource)) {
    [System.Diagnostics.EventLog]::CreateEventSource($EventSource, 'Application')
}

Set-AgentAcl -Path $InstallDir
Set-AgentAcl -Path $DataDir -ServiceWrite

# ---------------------------------------------------------------- enrolment
if ($enrol) {
    Write-Step 'Enrolling this PC with the HC360 server'
    & $exePath enrol --server $ServerUrl --code $EnrolmentCode --ca-fingerprint $CaFingerprint --name $AgentName --config $ConfigPath
    if ($LASTEXITCODE -ne 0) { throw 'Enrolment failed; the reason is shown above. Create a new code if this one has expired.' }
    # Written by an administrator's own account when User Account Control is off: Administrators own it from now on.
    icacls.exe $ConfigPath /setowner '*S-1-5-32-544' /C /Q | Out-Null
}

# ---------------------------------------------------------------- backup witness (SRS BKS-04)
$syncedHere = $true
if ($witness) {
    if ($witness.SyncedFolder) {
        Write-Step 'Setting up the backup witness'
        $syncedHere = Set-BackupWitnessFolders -SyncedFolder $witness.SyncedFolder -VaultDir $witness.VaultDir -DatabaseOnly:$BackupDatabaseOnly
    }
    else { Write-Step 'Stopping the backup witness' }
    & $exePath @($witness.Arguments)
    if ($LASTEXITCODE -ne 0) { throw 'The backup witness was not set up; the reason is shown above.' }
    $witnessFile = Join-Path $DataDir 'backup-witness.json'
    if (Test-Path -LiteralPath $witnessFile) { icacls.exe $witnessFile /setowner '*S-1-5-32-544' /C /Q | Out-Null }
}

# ---------------------------------------------------------------- start
Write-Step 'Starting the lab agent'
Start-Service -Name $ServiceName
(Get-Service -Name $ServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))

Write-Host ''
Write-Host 'The HC360 lab agent is running.' -ForegroundColor Green
Write-Host 'Next, in HC360: Lab setup > Analysers > Connection, choose "Serial port through a lab agent", this agent and the COM port.'
Write-Host 'The agent shows as online there within a minute. Problems are written to Event Viewer > Windows Logs > Application (source "HyFib HC360 Lab Agent").'
if ($witness -and $witness.SyncedFolder) {
    Write-Host ''
    Write-Host "The backup witness checks $($witness.SyncedFolder) every hour and keeps the newest whole backup in $($witness.VaultDir). Administration > Backups shows what it found."
    Write-Host 'Keep this PC signed in to Windows (locked is fine) with OneDrive running: OneDrive syncs only while its user is signed in.'
    if (-not $syncedHere) {
        Write-Warning "OneDrive has not brought $($witness.SyncedFolder) to this PC yet. Sign in to OneDrive here with the account the server's backups go to, let it sync, then run the installer again with the same parameters: it lets the lab agent read the folder and keeps its files on this PC."
    }
}
