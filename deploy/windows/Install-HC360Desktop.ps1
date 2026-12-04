#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs HC360 Desktop on a hospital workstation, kiosk or waiting-area TV PC.

.DESCRIPTION
    - Installs the Microsoft Edge WebView2 Runtime if it is missing (Windows 11 has it), from Microsoft's installer in the
      package folder, or in the prerequisites folder beside it (the hospital bundle's, or the workstation kit's), once
      Windows finds it validly signed by Microsoft: the Evergreen Standalone Installer
      (MicrosoftEdgeWebView2RuntimeInstallerX64.exe) needs no internet, the Evergreen Bootstrapper
      (MicrosoftEdgeWebview2Setup.exe) downloads the runtime. The release's package carries neither; the hospital bundle
      carries the standalone installer.
    - Copies HC360 Desktop to Program Files and creates Start menu (and optionally desktop) shortcuts.
    - Registers hc360:// links so other applications can open HC360 screens.
    - Optionally writes a machine policy that pins the server and its CA fingerprint (no setup questions for staff),
      turns on kiosk mode and starts HC360 at sign-in (queue TVs, registration kiosks). %ProgramData%\HyFib and its
      folder, %ProgramData%\HyFib\HC360Desktop, are made for administrators to change and users to read, always; a
      folder another account made first is put aside, never taken over, and so is a policy.json another account owns.
      HC360 Desktop takes a policy.json only when Administrators, SYSTEM or TrustedInstaller own it and nobody else may
      change it.
    - Prepares the folder where HC360 keeps this computer's printers (Printers on this computer), so the printers set
      there are the same for every Windows account on the computer.
    - Sets up self-update from the Server Node (SRS DED-18): installs the updater beside HC360 Desktop
      ("<install folder> Updater") and registers the "HC360 Desktop update" scheduled task, which runs it as SYSTEM at
      start-up, at each sign-in and every 4 hours. HC360 Desktop downloads a newer version the server offers into
      %ProgramData%\HyFib\HC360Desktop\Updates; the updater installs it, after checking HyFib's signature itself, while
      HC360 Desktop is closed, and puts the previous version back if that fails. Users may start the task (HC360
      Desktop's "Restart to update") but not change it. -NoAutoUpdate turns self-update off in the machine policy, for
      computers whose software IT distributes itself.
    Installing again with some of -ServerUrl, -CaFingerprint, -Kiosk, -StartPath and -NoAutoUpdate changes those
    entries of the machine policy (policy.json) and keeps the others, a "printers" entry included.

.EXAMPLE
    # Reception workstation, pre-configured
    .\Install-HC360Desktop.ps1 -ServerUrl https://HC360-SRV:7360/ -CaFingerprint 'AB12 CD34 ...'

.EXAMPLE
    # Waiting-area TV showing the OPD queue board
    .\Install-HC360Desktop.ps1 -ServerUrl https://HC360-SRV:7360/ -CaFingerprint 'AB12...' -Kiosk -StartPath '/display/queue' -StartWithWindows
#>
[CmdletBinding()]
param(
    # The extracted HC360 Desktop package. By default the folder this script is in, as HC360-Desktop-<version>-win-x64.zip
    # extracts it (the script beside HC360Desktop.exe, in a folder of any name), else a "desktop" folder beside that folder.
    [string] $PackagePath,
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'HyFib\HC360 Desktop'),
    [string] $ServerUrl,
    [string] $CaFingerprint,
    [switch] $Kiosk,
    [string] $StartPath,
    [switch] $StartWithWindows,
    [switch] $DesktopShortcut,
    # HC360 Desktop does not update itself from the server; IT upgrades it with this script or its own tools.
    [switch] $NoAutoUpdate
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Exe = 'HC360Desktop.exe'
$UpdaterExe = 'HC360DesktopUpdater.exe'
$UpdateTaskPath = '\HyFib\'
$UpdateTaskName = 'HC360 Desktop update'

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

# The update task's triggers: at each start-up and each sign-in, before HC360 Desktop is open, and every 4 hours from
# now for as long as Windows runs (SRS DED-18).
function New-DesktopUpdateTriggers {
    return @(
        (New-ScheduledTaskTrigger -AtStartup),
        (New-ScheduledTaskTrigger -AtLogOn),
        (New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Hours 4)))
}

# Registers the "HC360 Desktop update" task: SYSTEM runs the updater, which installs the package HC360 Desktop staged
# once it has verified it itself, while HC360 Desktop is closed. Authenticated users may read and start the task, for
# HC360 Desktop's "Restart to update", and not change it: what it runs and trusts is fixed here.
function Register-DesktopUpdateTask([string] $Updater, [string] $InstallDir, [string] $TaskPath = '\HyFib\', [string] $TaskName = 'HC360 Desktop update') {
    $action = New-ScheduledTaskAction -Execute $Updater -Argument "apply --install-dir `"$($InstallDir.TrimEnd('\'))`""
    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 30)
    Register-ScheduledTask -TaskName $TaskName -TaskPath $TaskPath -Action $action -Trigger (New-DesktopUpdateTriggers) -Principal $principal `
        -Settings $settings -Force -Description 'Installs the update of HC360 Desktop it downloaded from the HC360 server, once HyFib''s signature checks out (SRS DED-18).' | Out-Null
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $task = $scheduler.GetFolder($TaskPath.TrimEnd('\')).GetTask($TaskName)
    # The DACL (4) in SDDL; read and execute (GRGX) for Authenticated Users goes first, with the other explicit entries.
    $dacl = $task.GetSecurityDescriptor(4)
    if ($dacl -notmatch ';;;AU\)') { $task.SetSecurityDescriptor(($dacl -replace '^(D:[A-Z]*)', '$1(A;;GRGX;;;AU)'), 0) }
}

# The updater's folder: only administrators and SYSTEM may change it, because SYSTEM runs what is in it.
function Set-UpdaterAcl([string] $Path) {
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
    Set-Acl -LiteralPath $Path -AclObject $acl
}

# The machine policy already on this computer, as an ordered table of its entries, so installing again with some of the
# options changes those and keeps the rest (the pinned server and CA, kiosk mode, the self-update opt-out, printers).
function Read-MachinePolicy([string] $Path) {
    $policy = [ordered]@{}
    if (-not (Test-Path -LiteralPath $Path)) { return $policy }
    $text = Get-Content -LiteralPath $Path -Raw
    if (-not $text -or -not $text.Trim()) { return $policy }
    try { $existing = $text | ConvertFrom-Json }
    catch { throw "$Path is not valid JSON: $($_.Exception.Message) Correct it and run the installer again. Nothing has been changed." }
    if ($existing -isnot [System.Management.Automation.PSCustomObject]) {
        throw "$Path does not hold a JSON object. Correct it and run the installer again. Nothing has been changed."
    }
    foreach ($property in $existing.PSObject.Properties) { $policy[$property.Name] = $property.Value }
    return $policy
}

# Whether $Owner is one a file or folder IT relies on may have: Administrators, SYSTEM or TrustedInstaller. Anyone else
# could change its rights back, whatever they are. HC360 Desktop takes a policy.json only with one of these owners.
function Test-TrustedOwner([System.Security.Principal.SecurityIdentifier] $Owner) {
    $trusted = @('S-1-5-32-544', 'S-1-5-18', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
    return ($null -ne $Owner) -and ($trusted -contains $Owner.Value)
}

# Whether an administrator wrote the machine policy at $Path: a policy.json anyone else made (anyone may make files in
# ProgramData) is not IT's.
function Test-PolicyOwner([string] $Path) {
    try { return (Test-TrustedOwner ((Get-Acl -LiteralPath $Path).GetOwner([System.Security.Principal.SecurityIdentifier]))) }
    catch { return $false }
}

# The rights of %ProgramData%\HyFib\HC360Desktop, which holds IT's machine policy: SYSTEM and Administrators may do
# anything, users may read, nothing is inherited from the folder above, and Administrators own it. The folders in it that
# every user writes to (printers, staged updates) add that themselves.
function New-MachineFolderAcl {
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

# Gives $Path the rights of New-MachineFolderAcl, made now with them when it is not there. One someone else made before
# the installer ran, or a junction or a link, is not taken over: it is renamed <name>.not-from-an-administrator-<time>,
# nothing in it is used, and a new one is made. One a local administrator's own account owns, with an HC360 installer's
# rights (nothing inherited), is an earlier installation's, and Administrators own it from now on.
function Set-MachineFolderAcl([string] $Path) {
    if (Test-Path -LiteralPath $Path) {
        $keep = $false
        if (-not (Test-ReparsePoint $Path)) {
            $acl = Get-Acl -LiteralPath $Path
            $owner = $acl.GetOwner([System.Security.Principal.SecurityIdentifier])
            $keep = (Test-TrustedOwner $owner) -or ($acl.AreAccessRulesProtected -and (Get-UnsplitAdministratorSids) -contains $owner.Value)
        }
        if (-not $keep) {
            $aside = (Split-Path -Leaf $Path) + ".not-from-an-administrator-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
            Write-Warning "$Path was made by someone else before the installer ran, or is a junction: it is renamed $aside, nothing in it is used, and a new one is made."
            Rename-Item -LiteralPath $Path -NewName $aside
        }
    }
    if (-not (Test-Path -LiteralPath $Path)) {
        New-ProtectedDirectory $Path (New-MachineFolderAcl)
        if (-not (Test-MadeHere $Path)) { throw "$Path was made by someone else while the installer made it: run the installer again." }
    }
    Set-Acl -LiteralPath $Path -AclObject (New-MachineFolderAcl)
}

# Removes $Path when it is a junction or a link, which Get-Acl and Set-Acl would go through to another folder: the link
# alone, never what it points at. The installer then makes the folder itself.
function Remove-ReparsePoint([string] $Path) {
    if ((Test-Path -LiteralPath $Path) -and (Test-ReparsePoint $Path)) {
        Write-Warning "$Path is a junction or a link: it is removed, and the folder made in its place."
        [System.IO.Directory]::Delete($Path)
    }
}

# The machine policy's rights: everyone may read it, only administrators may change it, and Administrators own it, as
# HC360 Desktop requires of a policy it takes.
function New-PolicyAcl {
    $acl = New-Object System.Security.AccessControl.FileSecurity
    $acl.SetAccessRuleProtection($true, $false)
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule('BUILTIN\Administrators', 'FullControl', 'Allow')))
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule('NT AUTHORITY\SYSTEM', 'FullControl', 'Allow')))
    $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule('BUILTIN\Users', 'Read', 'Allow')))
    $acl.SetOwner((New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)))
    return , $acl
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
# The folder of the HC360 Desktop package to install: -PackagePath when it is given; otherwise the folder this script is
# in, as the release's HC360-Desktop-<version>-win-x64.zip extracts it (the script beside HC360Desktop.exe, in a folder
# of any name), else a "desktop" folder beside that folder. The full path, or $null when that folder holds no
# HC360Desktop.exe: a -PackagePath that holds none is never replaced by another folder.
function Resolve-DesktopPackage([string] $PackagePath, [string] $ScriptFolder, [string] $Exe = 'HC360Desktop.exe') {
    $candidates = if ($PackagePath) { @($PackagePath) } else { @($ScriptFolder, (Join-Path $ScriptFolder '..\desktop')) }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $candidate $Exe) -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidate).ProviderPath
        }
    }
    return $null
}

# Microsoft's WebView2 Runtime installer copied into the package folder, or $null: the Evergreen Standalone Installer
# first, which installs the runtime without the internet, else the Evergreen Bootstrapper, which downloads it.
function Find-WebView2Installer([string] $Folder) {
    # The package folder, then the prerequisites folder beside it: the hospital bundle's, or the workstation kit's, when
    # the package was extracted inside one.
    $folders = @($Folder)
    $parent = Split-Path -Parent ([System.IO.Path]::GetFullPath($Folder.TrimEnd('\', '/')))
    if ($parent) { $folders += Join-Path $parent 'prerequisites' }
    foreach ($pattern in @('MicrosoftEdgeWebView2RuntimeInstallerX64*.exe', 'MicrosoftEdgeWebview2Setup*.exe')) {
        foreach ($candidate in $folders) {
            $found = Get-ChildItem -LiteralPath $candidate -Filter $pattern -File -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -First 1
            if ($found) { return $found }
        }
    }
    return $null
}

# Why Microsoft's WebView2 installer must not run, or $null when it may: it runs as Administrator, so only once Windows
# finds it validly signed by Microsoft. $Signature has the Status and the Signer (the signing certificate's subject)
# that Get-AuthenticodeSignature reports.
function Get-WebView2InstallerProblem([string] $Name, $Signature) {
    if ("$($Signature.Status)" -ne 'Valid') {
        return "Windows does not find $Name validly signed (signature status: $($Signature.Status)), so it was not run. Download Microsoft's installer again from https://developer.microsoft.com/microsoft-edge/webview2/."
    }
    if ("$($Signature.Signer)" -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)') {
        return "$Name is signed by '$($Signature.Signer)', not by Microsoft, so it was not run."
    }
    return $null
}

$package = Resolve-DesktopPackage $PackagePath $PSScriptRoot $Exe
if (-not $package) {
    $looked = if ($PackagePath) { "'$PackagePath'" } else { "'$PSScriptRoot' or '$(Join-Path $PSScriptRoot '..\desktop')'" }
    throw "HC360 Desktop package not found: no $Exe in $looked. Extract HC360-Desktop-<version>-win-x64.zip to a folder of its own and run this script from that folder, or give -PackagePath."
}
$PackagePath = $package
if ($ServerUrl -and $ServerUrl -notmatch '^https://') { throw 'The server address must start with https://' }
if ($StartPath -and ($StartPath -notmatch '^/' -or $StartPath -match '^//|://')) { throw 'StartPath must be an app path such as /display/queue' }
$policyPath = Join-Path $env:ProgramData 'HyFib\HC360Desktop\policy.json'

# ---------------------------------------------------------------- the machine folder
# It holds IT's machine policy, so only administrators may change it: %ProgramData%\HyFib above it, then the folder
# itself, made, or put aside and made again, before anything is read from it. Only then is a policy.json that someone
# else wrote told apart, as they can no longer put one there: it is not IT's, HC360 Desktop would not take it, and it is
# put aside, not kept.
$machineDir = Split-Path -Parent $policyPath
Set-HyFibFolderAcl (Split-Path -Parent $machineDir) -PutAside
Set-MachineFolderAcl $machineDir
if (Test-Path -LiteralPath $policyPath) {
    $policyOwner = $null
    if (-not (Test-ReparsePoint $policyPath)) { $policyOwner = (Get-Acl -LiteralPath $policyPath).GetOwner([System.Security.Principal.SecurityIdentifier]) }
    if ($null -ne $policyOwner -and -not (Test-TrustedOwner $policyOwner) -and (Get-UnsplitAdministratorSids) -contains $policyOwner.Value) {
        # Written by hand by an administrator's own account (User Account Control off): IT's, and Administrators own it.
        Write-Warning "$policyPath belongs to $($policyOwner.Value), a local administrator's own account: taken as IT's, and Administrators own it from now on."
        Set-Acl -LiteralPath $policyPath -AclObject (New-PolicyAcl)
    }
    elseif (-not (Test-PolicyOwner $policyPath) -or (Test-ReparsePoint $policyPath)) {
        $aside = "policy.not-from-an-administrator-$(Get-Date -Format 'yyyyMMdd-HHmmss').json"
        Write-Warning "$policyPath was not written by an administrator, or is a link, so it is not IT's machine policy: it is renamed $aside, and not used."
        Rename-Item -LiteralPath $policyPath -NewName $aside
    }
}
$policy = Read-MachinePolicy $policyPath

# ---------------------------------------------------------------- WebView2 runtime
$webView2Key = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
$webView2 = if (Test-Path $webView2Key) { Get-ItemProperty -Path $webView2Key -ErrorAction SilentlyContinue } else { $null }
$webView2Version = if ($webView2 -and ($webView2.PSObject.Properties.Name -contains 'pv')) { $webView2.pv } else { $null }
$hasWebView2 = $webView2Version -and $webView2Version -ne '0.0.0.0'
if (-not $hasWebView2) {
    $webView2Installer = Find-WebView2Installer $PackagePath
    if (-not $webView2Installer) {
        throw "The Microsoft Edge WebView2 Runtime is not installed, and no installer for it is in $PackagePath or in the prerequisites folder beside it. On a computer with the internet, download Microsoft's Evergreen Standalone Installer (x64) from https://developer.microsoft.com/microsoft-edge/webview2/, copy MicrosoftEdgeWebView2RuntimeInstallerX64.exe into that folder, and run this script again: it installs the runtime from it without the internet."
    }
    $signature = Get-AuthenticodeSignature -FilePath $webView2Installer.FullName
    $signer = ''
    if ($signature.SignerCertificate) { $signer = $signature.SignerCertificate.Subject }
    $problem = Get-WebView2InstallerProblem $webView2Installer.Name ([pscustomobject]@{ Status = "$($signature.Status)"; Signer = $signer })
    if ($problem) { throw $problem }
    Write-Step "Installing the Microsoft Edge WebView2 Runtime ($($webView2Installer.FullName))"
    $process = Start-Process -FilePath $webView2Installer.FullName -ArgumentList '/silent', '/install' -Wait -PassThru
    $webView2 = if (Test-Path $webView2Key) { Get-ItemProperty -Path $webView2Key -ErrorAction SilentlyContinue } else { $null }
    if (-not ($webView2 -and ($webView2.PSObject.Properties.Name -contains 'pv') -and $webView2.pv -and $webView2.pv -ne '0.0.0.0')) {
        throw "The WebView2 Runtime installer ended (exit code $($process.ExitCode)), but the runtime is not installed. HC360 Desktop cannot run without it: install it by hand, then run this script again."
    }
}

# ---------------------------------------------------------------- files
# An update being installed would move the folder while it is copied.
if (Get-ScheduledTask -TaskPath $UpdateTaskPath -TaskName $UpdateTaskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskPath $UpdateTaskPath -TaskName $UpdateTaskName -ErrorAction SilentlyContinue
}
$running = Get-Process -Name 'HC360Desktop' -ErrorAction SilentlyContinue
if ($running) {
    Write-Step 'Closing running copies of HC360 Desktop'
    $running | Stop-Process -Force
}

Write-Step "Copying HC360 Desktop to $InstallDir"
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
robocopy $PackagePath $InstallDir /MIR /XF 'MicrosoftEdgeWebview2Setup*.exe' 'MicrosoftEdgeWebView2RuntimeInstaller*.exe' 'Install-HC360Desktop.ps1' /NFL /NDL /NJH /NJS /NP /R:2 /W:2 | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying files failed (robocopy exit code $LASTEXITCODE)." }
$exePath = Join-Path $InstallDir $Exe

# ---------------------------------------------------------------- shortcuts
$shell = New-Object -ComObject WScript.Shell
function New-Shortcut([string] $Path) {
    $link = $shell.CreateShortcut($Path)
    $link.TargetPath = $exePath
    $link.WorkingDirectory = $InstallDir
    $link.IconLocation = "$exePath,0"
    $link.Description = 'HyFib HealthCare360'
    $link.Save()
}
New-Shortcut (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\HealthCare360.lnk')
if ($DesktopShortcut) { New-Shortcut (Join-Path $env:PUBLIC 'Desktop\HealthCare360.lnk') }

# ---------------------------------------------------------------- hc360:// links
Write-Step 'Registering hc360:// links'
$protocol = 'HKLM:\SOFTWARE\Classes\hc360'
New-Item -Path "$protocol\shell\open\command" -Force | Out-Null
Set-ItemProperty -Path $protocol -Name '(default)' -Value 'URL:HealthCare360'
Set-ItemProperty -Path $protocol -Name 'URL Protocol' -Value ''
New-Item -Path "$protocol\DefaultIcon" -Force | Out-Null
Set-ItemProperty -Path "$protocol\DefaultIcon" -Name '(default)' -Value "`"$exePath`",0"
Set-ItemProperty -Path "$protocol\shell\open\command" -Name '(default)' -Value "`"$exePath`" `"%1`""

# ---------------------------------------------------------------- machine policy
$wrotePolicy = $false
if ($ServerUrl -or $CaFingerprint -or $Kiosk -or $StartPath -or $NoAutoUpdate) {
    Write-Step 'Writing the machine policy'
    if ($ServerUrl) { $policy.serverUrl = $ServerUrl.TrimEnd('/') + '/' }
    if ($CaFingerprint) { $policy.caFingerprint = ($CaFingerprint -replace '[\s:]', '').ToUpperInvariant() }
    if ($Kiosk) { $policy.kiosk = $true; $policy.disableDevTools = $true }
    if ($StartPath) { $policy.startPath = $StartPath }
    if ($NoAutoUpdate) { $policy.autoUpdate = $false }
    $policy | ConvertTo-Json -Depth 10 | Set-Content -Path $policyPath -Encoding UTF8
    $wrotePolicy = $true
}
# Everyone may read the policy; only administrators may change it, and Administrators own it, as HC360 Desktop requires.
# Set for the policy written now, and again for one an administrator wrote before (by hand, or with an older installer),
# never for one someone else owns: that one was put aside above.
if ($wrotePolicy -or ((Test-Path -LiteralPath $policyPath) -and (Test-PolicyOwner $policyPath))) {
    Set-Acl -LiteralPath $policyPath -AclObject (New-PolicyAcl)
}

# ---------------------------------------------------------------- this computer's printers
# HC360 Desktop saves the printers of this computer (labels, wristbands, receipts, documents) for whoever is signed in
# to Windows, so every user may change the files in this folder. HC360 offers the change only to staff allowed to set
# up printers. To fix the printers instead, add a "printers" entry to policy.json (see docs/deployment/DEPLOYMENT.md).
Write-Step 'Preparing the folder for this computer''s printers'
$printersDir = Join-Path $env:ProgramData 'HyFib\HC360Desktop\Workstation'
Remove-ReparsePoint $printersDir
New-Item -ItemType Directory -Force -Path $printersDir | Out-Null
$printersAcl = Get-Acl -Path $printersDir
$usersSid = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinUsersSid, $null)
$printersAcl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($usersSid, 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
Set-Acl -Path $printersDir -AclObject $printersAcl

# ---------------------------------------------------------------- self-update from the Server Node (SRS DED-18)
# HC360 Desktop downloads a newer version the server offers into the staging folder, which every user may write to; the
# updater, run by the task as SYSTEM from a folder only administrators may change, verifies HyFib's signature itself and
# installs it while HC360 Desktop is closed. With -NoAutoUpdate the policy turns this off, and the task does nothing.
$updaterSource = Join-Path $PackagePath $UpdaterExe
if (Test-Path -LiteralPath $updaterSource) {
    Write-Step 'Setting up self-update from the HC360 server'
    $updaterDir = "$($InstallDir.TrimEnd('\')) Updater"
    New-Item -ItemType Directory -Force -Path $updaterDir | Out-Null
    Set-UpdaterAcl $updaterDir
    Copy-Item -LiteralPath $updaterSource -Destination (Join-Path $updaterDir $UpdaterExe) -Force
    Remove-Item -LiteralPath (Join-Path $updaterDir "$UpdaterExe.old") -ErrorAction SilentlyContinue

    $stagingDir = Join-Path $env:ProgramData 'HyFib\HC360Desktop\Updates'
    Remove-ReparsePoint $stagingDir
    New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null
    $stagingAcl = Get-Acl -Path $stagingDir
    $stagingAcl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($usersSid, 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
    Set-Acl -Path $stagingDir -AclObject $stagingAcl

    Register-DesktopUpdateTask -Updater (Join-Path $updaterDir $UpdaterExe) -InstallDir $InstallDir
    if ($NoAutoUpdate) { Write-Host '    Self-update is turned off in the machine policy (-NoAutoUpdate).' }
}
else {
    Write-Warning "The package has no $UpdaterExe, so HC360 Desktop will not update itself from the server: upgrade it with this script."
}

# ---------------------------------------------------------------- start with Windows (kiosks / TV boards)
$runKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
if ($StartWithWindows) {
    Set-ItemProperty -Path $runKey -Name 'HC360Desktop' -Value "`"$exePath`""
}
else {
    Remove-ItemProperty -Path $runKey -Name 'HC360Desktop' -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host 'HC360 Desktop is installed. Open "HealthCare360" from the Start menu.' -ForegroundColor Green
if (-not $ServerUrl) {
    Write-Host 'On first start it finds the hospital server on the WiFi and asks for an enrolment code (Administration > Devices).'
}
