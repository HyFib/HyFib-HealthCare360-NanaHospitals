<#
.SYNOPSIS
    Checks the installers' set-up of HC360 Desktop's self-update from the Server Node (SRS DED-18), in the PowerShell
    that runs this script. CI runs it in Windows PowerShell 5.1 and in PowerShell 7, the two the installers run in.

.DESCRIPTION
    Takes the functions from the installers themselves (running them would install HC360):
    - Find-DesktopPackage (Install-HC360Server.ps1): which HC360 Desktop package beside the server package the server
      is given to offer, in folders like a release's.
    - Set-UpdaterAcl and Register-DesktopUpdateTask (Install-HC360Desktop.ps1): the updater's folder is open to change
      by administrators and SYSTEM only, and a throwaway task registered as the update task is runs as SYSTEM, at
      start-up, at sign-in and every 4 hours, and may be started by users. Those parts need administrator rights, which
      CI has; without them they are skipped.
    - Read-MachinePolicy (Install-HC360Desktop.ps1): installing again keeps the machine policy's other entries.
    - Resolve-DesktopPackage (Install-HC360Desktop.ps1): the workstation installer finds the package it was extracted with,
      from a zip made as Publish-HC360.ps1 makes it and extracted to a folder of any name, as DEPLOYMENT.md section 5 runs
      it.
    - Find-WebView2Installer (Install-HC360Desktop.ps1): Microsoft's standalone WebView2 installer, which needs no
      internet, is taken before the bootstrapper, which downloads the runtime, from the package folder or the
      prerequisites folder beside it (the hospital bundle's, the workstation kit's); Get-WebView2InstallerProblem runs it
      only when Windows finds it validly signed by Microsoft.
    Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Get-FunctionText([string] $Script, [string] $Name) {
    $path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..\deploy\windows\$Script")).Path
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref] $null, [ref] $null)
    $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $false))
    if ($found.Count -ne 1) { throw "$Script no longer defines $Name." }
    return $found[0].Extent.Text
}

. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Server.ps1' 'Find-DesktopPackage')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'New-DesktopUpdateTriggers')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'Register-DesktopUpdateTask')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'Set-UpdaterAcl')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'Read-MachinePolicy')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'Resolve-DesktopPackage')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'Find-WebView2Installer')))
. ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' 'Get-WebView2InstallerProblem')))

# Review DK-2, DK-3 and DK-9: the folders the installers protect. Each installer is a script of its own, so each one's
# functions are taken in a scope of their own.
$writes = [System.Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
function Get-Writers($Acl) {
    @($Acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) |
            Where-Object { $_.IdentityReference.Value -notin @('S-1-5-32-544', 'S-1-5-18') -and ($_.FileSystemRights -band $writes) } |
            ForEach-Object { "$($_.IdentityReference.Value):$($_.FileSystemRights)" })
}
$elevated = (New-Object System.Security.Principal.WindowsPrincipal ([System.Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
    [System.Security.Principal.WindowsBuiltInRole]::Administrator)
# A folder as a user who made it first would leave it: owned by Users, a file in it they may change. Needs administrator
# rights, to give it that owner.
function New-PlantedFolder([string] $File = 'appsettings.json') {
    $planted = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-planted-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $planted | Out-Null
    Set-Content -LiteralPath (Join-Path $planted $File) -Value '{}'
    icacls.exe (Join-Path $planted $File) /grant '*S-1-5-32-545:(M)' /Q | Out-Null
    icacls.exe $planted /setowner '*S-1-5-32-545' /T /Q | Out-Null
    return $planted
}

foreach ($installer in 'Install-HC360Server.ps1', 'Install-HC360LabAgent.ps1', 'Install-HC360Desktop.ps1') {
    & {
        Write-Host "$($installer): %ProgramData%\HyFib is administrators', which users may only read and look into"
        . ([scriptblock]::Create((Get-FunctionText $installer 'New-HyFibFolderAcl')))
        . ([scriptblock]::Create((Get-FunctionText $installer 'Set-HyFibFolderAcl')))
        $acl = New-HyFibFolderAcl
        Assert ($acl.AreAccessRulesProtected -and $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'nothing inherited, and Administrators own it'
        Assert (@(Get-Writers $acl).Count -eq 0) 'only administrators and SYSTEM may change it'
        $users = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-545' })
        Assert ($users.Count -eq 1 -and "$($users[0].InheritanceFlags)" -eq 'None') 'users read this folder alone, nothing in it by inheritance'
        $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot "..\..\deploy\windows\$installer") -Raw
        Assert ($text -match '(?m)^\s*(if .*\{ )?Set-HyFibFolderAcl') 'the installer protects it'
    }
}

$common = @('Get-ServiceSid', 'Get-TrustedSids', 'Test-TrustedOwner', 'Get-ForeignItems', 'Set-AdoptedOwner', 'Test-ReparsePoint', 'Get-AdministratorSids', 'Get-UnsplitAdministratorSids',
    'New-ProtectedDirectory', 'Test-MadeHere', 'New-AdministratorsAcl')

Write-Host 'The server installer: Administrators own its folders, and it takes over nothing someone else made (DK-9)'
& {
    $ServiceAccount = 'NT AUTHORITY\LOCAL SERVICE'
    foreach ($name in $common + @('Get-OtherWriters', 'Get-AccountName', 'Get-ForeignReason', 'Get-AdministratorsOwnRights', 'Get-ForeignRefusal',
            'New-RestrictedAcl', 'Initialize-ServerFolder', 'Set-RestrictedAcl', 'Get-EveryFileSwitches')) { . ([scriptblock]::Create((Get-FunctionText 'Install-HC360Server.ps1' $name))) }
    $acl = New-RestrictedAcl $ServiceAccount -ServiceWrite
    Assert ($acl.AreAccessRulesProtected -and $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'nothing inherited, and Administrators own it'
    Assert (@(Get-Writers (New-RestrictedAcl $ServiceAccount)).Count -eq 0) 'without -ServiceWrite, only administrators and SYSTEM may change it'
    function Get-UsersRights($Acl) {
        @($Acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-545' } |
                ForEach-Object { "$($_.FileSystemRights) [$($_.InheritanceFlags)]" }) -join ' | '
    }
    $program = New-RestrictedAcl $ServiceAccount -UsersRead
    Assert ((Get-UsersRights $program) -eq 'ReadAndExecute, Synchronize [ContainerInherit, ObjectInherit]' -and @(Get-Writers $program).Count -eq 0) "with -UsersRead users may read it and all that is in it, and change nothing (found: $(Get-UsersRights $program))"
    Assert ((Get-UsersRights $acl) -eq '') 'without it they may not even read it'
    Assert ((Get-ServiceSid 'TrustedInstaller') -eq 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464') "a service's SID is worked out as Windows does (TrustedInstaller's: $(Get-ServiceSid 'TrustedInstaller'))"
    foreach ($trusted in 'S-1-5-32-544', 'S-1-5-18', 'S-1-5-19', 'S-1-5-20', (Get-ServiceSid 'HC360Server'), (Get-ServiceSid 'TrustedInstaller')) {
        Assert (Test-TrustedOwner (New-Object System.Security.Principal.SecurityIdentifier($trusted))) "$trusted may own what is in it"
    }
    foreach ($untrusted in 'S-1-5-32-545', 'S-1-5-80-0', (Get-ServiceSid 'SomeOtherService')) {
        Assert (-not (Test-TrustedOwner (New-Object System.Security.Principal.SecurityIdentifier($untrusted)))) "$untrusted may not (ALL SERVICES, another service, Users)"
    }
    Assert (-not (Test-TrustedOwner ([System.Security.Principal.WindowsIdentity]::GetCurrent().User))) 'nor the administrator running it, under their own account'
    $text = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Server.ps1') -Raw
    $initAt = $text.IndexOf('$dataDirMade = Initialize-ServerFolder $DataDir')
    Assert ($initAt -gt 0 -and $initAt -lt $text.IndexOf('$settings = Read-SettingsFile $settingsPath')) 'it checks the data folder before it reads anything from it'
    Assert ($text -match 'On a first installation nothing there is HC360''s: delete the folder or move it aside') 'its refusal says to delete or move a first installation''s folder, never to take it over'
    $programRights = @([regex]::Matches($text, '(?m)^Set-RestrictedAcl -Path \$InstallDir .*$') | ForEach-Object { $_.Value })
    $dataRights = @([regex]::Matches($text, '(?m)^Set-RestrictedAcl -Path \$DataDir .*$') | ForEach-Object { $_.Value })
    Assert ($programRights.Count -eq 1 -and $programRights[0] -match ' -UsersRead\b') 'users may read the program folder, so File Explorer never asks an administrator to Continue there'
    Assert ($dataRights.Count -eq 1 -and $dataRights[0] -notmatch 'UsersRead') 'and not the data folder, which holds the hospital''s keys'

    # An update of 26 December 2026 stopped at an administrator's own full control of the program folder, most likely File
    # Explorer's doing, and said neither whose it was nor how to put it right. Folders with such rights, without making
    # them: Get-Acl answers here.
    & {
        $administrator = 'S-1-5-21-1111111111-2222222222-3333333333-1001'
        $second = 'S-1-5-21-1111111111-2222222222-3333333333-1002'
        function Get-AdministratorSids { return @($administrator, $second) }
        function Get-UnsplitAdministratorSids { return @() }
        function Get-Acl([string] $LiteralPath) {
            $folder = $LiteralPath -eq $opened
            $rights = if ($folder) { New-Object System.Security.AccessControl.DirectorySecurity } else { New-Object System.Security.AccessControl.FileSecurity }
            $rights.SetSecurityDescriptorSddlForm($(if ($folder) { $folderRights } else { $fileRights }))
            return , $rights
        }
        function Get-Refusal([switch] $FromPackage) {
            try { $null = Initialize-ServerFolder $opened -FromPackage:$FromPackage; return '' } catch { return $_.Exception.Message }
        }
        $opened = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-opened-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $opened | Out-Null
        Set-Content -LiteralPath (Join-Path $opened 'server.dll') -Value 'x'
        try {
            $installed = 'O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)'
            $inherited = 'O:BAD:AI(A;ID;FA;;;BA)(A;ID;FA;;;SY)'
            $folderRights = $installed; $fileRights = $inherited
            Assert ((Get-Refusal -FromPackage) -eq '') 'a program folder with an installer''s rights is taken'

            $folderRights = "$installed(A;OICI;FA;;;$administrator)"; $fileRights = "$inherited(A;ID;FA;;;$administrator)"
            $refused = Get-Refusal -FromPackage
            $command = @($refused -split '\r?\n' | Where-Object { $_ -match '^\s+icacls ' } | ForEach-Object { $_.Trim() })
            Assert ($refused -match '^2 item\(s\)' -and $refused.Contains("the first $opened (may be changed by $administrator)")) "an administrator's own right on it: the refusal says whose (found: $($refused -replace '\s+', ' '))"
            Assert ($refused -match 'File Explorer .* Continue is clicked') 'and where it comes from'
            Assert ($command.Count -eq 1 -and $command[0] -eq "icacls ""$opened"" /remove:g *$administrator") "and gives the command that takes it out, on a line of its own (found: $($command -join ' | '))"
            $refused = Get-Refusal
            Assert ($refused -match 'File Explorer' -and $refused -notmatch 'icacls' -and $refused -match 'ask HyFib before changing anything: the data folder holds the hospital''s keys') 'for the data folder it says to ask HyFib instead'

            $folderRights = "$installed(A;OICI;FA;;;$administrator)(A;OICI;0x1301bf;;;$second)"; $fileRights = "$inherited(A;ID;FA;;;$administrator)(A;ID;0x1301bf;;;$second)"
            Assert ((Get-Refusal -FromPackage).Contains("/remove:g *$administrator *$second")) 'two administrators'' own rights: one command for both'

            $others = @(
                @{ Folder = "$installed(A;OICI;FA;;;$administrator)(A;OICI;0x1301bf;;;BU)"; About = 'Users may change it too' },
                @{ Folder = "$installed(A;OICI;FA;;;S-1-5-21-1111111111-2222222222-3333333333-1003)"; About = 'the account is no administrator' },
                @{ Folder = "O:BAD:AI(A;OICIID;FA;;;BA)(A;OICIID;FA;;;SY)(A;OICIID;FA;;;$administrator)"; About = 'the right is inherited from the folder above' },
                @{ Folder = "O:$($administrator)D:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;FA;;;$administrator)"; About = 'the account owns it' },
                @{ Folder = $installed; About = 'only a file in it may be changed' })
            foreach ($case in $others) {
                $folderRights = $case.Folder; $fileRights = "$inherited(A;ID;FA;;;$administrator)"
                $refused = Get-Refusal -FromPackage
                Assert ($refused -match 'takes none of it over' -and $refused -notmatch 'icacls' -and $refused -match 'ask HyFib before changing anything') "$($case.About): refused, with no command"
            }
            Assert ($refused.Contains("the first $(Join-Path $opened 'server.dll') (may be changed by $administrator)")) 'which names the file'
        }
        finally { Remove-Item -LiteralPath $opened -Recurse -Force }
    }
    Assert ((Get-AccountName (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18'))) -match '\\' -and (Get-AccountName $null) -eq 'no account') 'an account Windows knows is named'

    # Once such a right is out, the folder is trusted again: no file changed meanwhile may stay, one of the same size and
    # time included. The installer's own copy command, on two folders of this test's.
    $installerAst = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Server.ps1')).Path, [ref] $null, [ref] $null)
    $copies = @($installerAst.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] -and $node.Extent.Text -match '^robocopy \$PackagePath \$InstallDir ' }, $true))
    Assert ($copies.Count -eq 1) 'one command copies the package''s files to the program folder'
    if ($copies.Count -eq 1) {
        & {
            $folders = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-copy-' + [guid]::NewGuid().ToString('N'))
            $PackagePath = Join-Path $folders 'package'
            $InstallDir = Join-Path $folders 'installed'
            New-Item -ItemType Directory -Path $PackagePath, $InstallDir | Out-Null
            try {
                $written = [datetime]::new(2026, 12, 25, 18, 0, 0, [System.DateTimeKind]::Utc)
                foreach ($file in (Join-Path $PackagePath 'server.dll'), (Join-Path $InstallDir 'server.dll'), (Join-Path $InstallDir 'planted.dll')) {
                    [System.IO.File]::WriteAllText($file, $(if ($file.StartsWith($PackagePath)) { 'release' } else { 'changed' }))
                    [System.IO.File]::SetLastWriteTimeUtc($file, $written)
                    Start-Sleep -Milliseconds 50
                }
                . ([scriptblock]::Create($copies[0].Extent.Text)) | Out-Null
                $copied = $LASTEXITCODE
                Assert ($copied -lt 8 -and [System.IO.File]::ReadAllText((Join-Path $InstallDir 'server.dll')) -eq 'release') "which replaces a changed file of the same size and time too (robocopy exit code $copied)"
                Assert (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'planted.dll'))) 'and takes away what is not in the package'
                function robocopy.exe { return '                 /IS :: Include Same files.', '                 /IT :: Include Tweaked files.' }
                Assert (((Get-EveryFileSwitches) -join ' ') -eq '/IS /IT') 'an older robocopy is not given the switch it does not know'
            }
            finally { Remove-Item -LiteralPath $folders -Recurse -Force }
        }
    }

    # Review: a junction anywhere in the folder is never gone through.
    $root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-junction-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path (Join-Path $root 'target') | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $root 'folder') | Out-Null
    cmd.exe /c mklink /J "$(Join-Path $root 'folder\keys')" "$(Join-Path $root 'target')" | Out-Null
    try {
        Assert (@(Get-ForeignItems (Join-Path $root 'folder')) -contains (Join-Path $root 'folder\keys')) 'a junction in the folder is foreign'
        Assert (@(Get-ForeignItems (Join-Path $root 'folder\keys')) -contains (Join-Path $root 'folder\keys')) 'and so is the folder itself when it is one'
    }
    finally {
        if (Test-Path -LiteralPath (Join-Path $root 'folder\keys')) { [System.IO.Directory]::Delete((Join-Path $root 'folder\keys')) }
        Remove-Item -LiteralPath $root -Recurse -Force
    }

    if (-not $elevated) {
        Write-Host '  skip  folders made, planted, and an earlier installation''s: they need administrator rights (CI has them)' -ForegroundColor Yellow
    }
    else {
        $planted = New-PlantedFolder
        try {
            $refused = $null
            try { $null = Initialize-ServerFolder $planted } catch { $refused = $_.Exception.Message }
            Assert ($refused -match 'takes none of it over') "it stops at a folder someone else made (found: $refused)"
            Assert ((Get-Acl -LiteralPath (Join-Path $planted 'appsettings.json')).GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-545') 'and adopts nothing in it'
        }
        finally { Remove-Item -LiteralPath $planted -Recurse -Force }

        # Review: what an inherited right lets Users change is foreign too, though nothing explicit says so.
        $inherits = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-inherits-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path "$inherits\inside" | Out-Null
        try {
            icacls.exe $inherits /setowner '*S-1-5-32-544' /T /Q | Out-Null
            icacls.exe $inherits /grant '*S-1-5-32-545:(OI)(CI)(M)' /Q | Out-Null
            Assert (@(Get-ForeignItems $inherits) -contains "$inherits\inside") 'an item Users may change by an inherited right is foreign'
        }
        finally { Remove-Item -LiteralPath $inherits -Recurse -Force }

        # The program folder as File Explorer leaves it, for real: refused, and taken once the refusal's command has run.
        $opened = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-opened-' + [guid]::NewGuid().ToString('N'))
        try {
            $null = Initialize-ServerFolder $opened -FromPackage
            Set-Content -LiteralPath (Join-Path $opened 'server.dll') -Value 'x'
            Set-RestrictedAcl -Path $opened -UsersRead -Everything
            Assert ((Initialize-ServerFolder $opened -FromPackage) -eq $false) 'a program folder as the installer leaves it is taken by the next one'
            $own = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
            icacls.exe $opened /grant "*$($own.Value):(OI)(CI)F" /Q | Out-Null
            $refused = ''
            try { $null = Initialize-ServerFolder $opened -FromPackage } catch { $refused = $_.Exception.Message }
            $command = @($refused -split '\r?\n' | Where-Object { $_ -match '^\s+icacls ' })
            Assert ($refused -match '^2 item\(s\)' -and $refused.Contains((Get-AccountName $own)) -and $command.Count -eq 1) "with this administrator's own right on it, it is refused, with their name and the command (found: $($refused -replace '\s+', ' '))"
            if ($command.Count -eq 1) { . ([scriptblock]::Create($command[0])) | Out-Null }
            Assert ((Initialize-ServerFolder $opened -FromPackage) -eq $false) 'which, run as given, puts it right'
            Assert ((Get-UsersRights (Get-Acl -LiteralPath (Join-Path $opened 'server.dll'))) -match '^ReadAndExecute' -and @(Get-Writers (Get-Acl -LiteralPath (Join-Path $opened 'server.dll'))).Count -eq 0) 'and leaves the other rights as they were'
        }
        finally { if (Test-Path -LiteralPath $opened) { Remove-Item -LiteralPath $opened -Recurse -Force } }

        # Review: User Account Control off, or the built-in Administrator: what the installer itself made belongs to the
        # administrator's own account.
        $made = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-made-' + [guid]::NewGuid().ToString('N'))
        try {
            Assert ((Initialize-ServerFolder $made) -eq $true) 'a folder not there is made now, and said so'
            $madeAcl = Get-Acl -LiteralPath $made
            Assert ($madeAcl.AreAccessRulesProtected -and @(Get-Writers $madeAcl).Count -eq 0) 'with administrators'' rights alone from the start'
            $me = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            Set-Content -LiteralPath (Join-Path $made 'hc360.settings.json') -Value '{}'
            icacls.exe (Join-Path $made 'hc360.settings.json') /setowner "*$me" /Q | Out-Null
            if ((Get-UnsplitAdministratorSids) -contains $me) {
                Write-Host '    (this administrator''s programs never run split: User Account Control off, or the built-in Administrator)'
                Assert (@(Get-ForeignItems $made).Count -eq 0) 'a file the administrator''s own account owns, in a folder an HC360 installer protected, is not foreign'
                Assert (@($script:Adopted) -contains (Join-Path $made 'hc360.settings.json')) 'it is taken as an earlier installation''s'
                Assert ((Initialize-ServerFolder $made) -eq $false) 'an installer run again goes on'
                Assert ((Get-Acl -LiteralPath (Join-Path $made 'hc360.settings.json')).GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'and Administrators own it from then on'
            }
            else {
                # Review: with a split token an unelevated program of this administrator could have made the file, keeping
                # the right to change its rights: it is not taken as an earlier installation's.
                Write-Host '    (this administrator''s programs run split, unelevated and elevated: User Account Control on)'
                Assert (@(Get-ForeignItems $made) -contains (Join-Path $made 'hc360.settings.json')) 'a file the administrator''s own account owns is foreign, as an unelevated program of theirs could have made it'
                Assert (@($script:Adopted).Count -eq 0) 'and nothing is adopted'
                icacls.exe (Join-Path $made 'hc360.settings.json') /setowner '*S-1-5-32-544' /Q | Out-Null
            }
            Set-RestrictedAcl -Path $made -ServiceWrite -Everything
            Assert ((Get-Acl -LiteralPath $made).GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'a folder made now gets its rights, and Administrators own all of it'
        }
        finally { if (Test-Path -LiteralPath $made) { Remove-Item -LiteralPath $made -Recurse -Force } }

        $unprotected = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-unprotected-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $unprotected | Out-Null
        try {
            icacls.exe $unprotected /setowner '*S-1-5-32-544' /Q | Out-Null
            icacls.exe $unprotected /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' /Q | Out-Null
            icacls.exe $unprotected /inheritance:e /Q | Out-Null
            Set-Content -LiteralPath (Join-Path $unprotected 'x.json') -Value '{}'
            icacls.exe (Join-Path $unprotected 'x.json') /setowner "*$([System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value)" /Q | Out-Null
            Assert (@(Get-ForeignItems $unprotected) -contains (Join-Path $unprotected 'x.json')) 'in a folder no HC360 installer protected, it is foreign'
        }
        finally { Remove-Item -LiteralPath $unprotected -Recurse -Force }
    }
}

Write-Host 'The lab agent may save its configuration, the hospital CA''s rollover in it, and adopts none planted (DK-2)'
& {
    $ServiceAccount = 'NT AUTHORITY\LOCAL SERVICE'
    foreach ($name in $common + @('New-AgentAcl', 'Initialize-AgentFolder', 'Set-AgentAcl')) { . ([scriptblock]::Create((Get-FunctionText 'Install-HC360LabAgent.ps1' $name))) }
    $acl = New-AgentAcl -ServiceWrite
    $service = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-19' })
    Assert ($service.Count -eq 1 -and ($service[0].FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::Modify) -eq [System.Security.AccessControl.FileSystemRights]::Modify) 'its service account may change what is in its configuration folder'
    Assert ($acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'Administrators own it'
    Assert (@(Get-Writers (New-AgentAcl)).Count -eq 0) 'its program folder: only administrators and SYSTEM may change it'
    $installer = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360LabAgent.ps1') -Raw
    $putAside = $installer.IndexOf('$null = Initialize-AgentFolder $DataDir -PutAside')
    Assert ($putAside -gt 0 -and $putAside -lt $installer.IndexOf('$existing = Stop-Agent')) 'it checks its configuration folder before anything else, putting a planted one aside'
    Assert ($installer.IndexOf('if (-not $enrol -and -not (Test-Path -LiteralPath $ConfigPath))', $putAside) -gt $putAside) 'and asks for an enrolment again when it put one aside'
    Assert ($installer -match 'Set-AgentAcl -Path \$DataDir -ServiceWrite\r?\n' -and $installer -match 'Set-AgentAcl -Path \$InstallDir\r?\n') 'the configuration folder, not the program folder, gets -ServiceWrite'
    Assert ($installer -match "icacls\.exe \`$ConfigPath /setowner '\*S-1-5-32-544'") 'what enrol writes belongs to Administrators'
    if (-not $elevated) {
        Write-Host '  skip  a folder someone else made: it needs administrator rights (CI has them)' -ForegroundColor Yellow
    }
    else {
        $planted = New-PlantedFolder 'agent.json'
        try {
            $null = Initialize-AgentFolder $planted -PutAside 3>$null
            Assert (-not (Test-Path -LiteralPath (Join-Path $planted 'agent.json'))) 'a planted agent.json is not adopted: the folder is put aside and made anew'
            $aside = @(Get-ChildItem -LiteralPath (Split-Path -Parent $planted) -Directory -Filter "$(Split-Path -Leaf $planted).not-from-an-administrator-*")
            Assert ($aside.Count -eq 1) 'it is kept aside, renamed'
            Assert ((Get-Acl -LiteralPath $planted).AreAccessRulesProtected) 'and the new folder has administrators'' rights from the start'
            $aside | Remove-Item -Recurse -Force
        }
        finally { Remove-Item -LiteralPath $planted -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host 'HC360 Desktop''s machine folder and policy are administrators'', and a planted one is never adopted (DK-3)'
& {
    foreach ($name in 'Test-TrustedOwner', 'Test-PolicyOwner', 'New-MachineFolderAcl', 'Set-MachineFolderAcl', 'New-PolicyAcl', 'Test-ReparsePoint', 'Get-AdministratorSids', 'Get-UnsplitAdministratorSids', 'New-ProtectedDirectory', 'Test-MadeHere') {
        . ([scriptblock]::Create((Get-FunctionText 'Install-HC360Desktop.ps1' $name)))
    }
    foreach ($acl in @((New-MachineFolderAcl), (New-PolicyAcl))) {
        Assert ($acl.AreAccessRulesProtected -and $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') "$($acl.GetType().Name): nothing inherited, and Administrators own it"
        Assert (@(Get-Writers $acl).Count -eq 0) "$($acl.GetType().Name): only administrators and SYSTEM may change it (found: $(Get-Writers $acl))"
    }
    $installer = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Desktop.ps1') -Raw
    $protectAt = $installer.IndexOf('Set-MachineFolderAcl $machineDir')
    $plantedAt = $installer.IndexOf('elseif (-not (Test-PolicyOwner $policyPath) -or (Test-ReparsePoint $policyPath))')
    Assert ($protectAt -ge 0 -and $plantedAt -gt $protectAt -and $plantedAt -lt $installer.IndexOf('$policy = Read-MachinePolicy $policyPath')) 'it protects the folder, then tells a planted policy apart, then reads it'
    Assert ($installer -match 'if \(\$wrotePolicy -or \(\(Test-Path -LiteralPath \$policyPath\) -and \(Test-PolicyOwner \$policyPath\)\)\)') 'and gives the policy''s rights only to one it wrote, or an administrator''s'
    Assert ($installer -notmatch '/setowner') 'it takes nothing over'
    Assert ($installer -match 'Remove-ReparsePoint \$printersDir' -and $installer -match 'Remove-ReparsePoint \$stagingDir') 'and goes through no link at the folders users write to'
    if (-not $elevated) {
        Write-Host '  skip  a folder someone else made: it needs administrator rights (CI has them)' -ForegroundColor Yellow
    }
    else {
        $planted = New-PlantedFolder 'policy.json'
        try {
            Set-MachineFolderAcl $planted 3>$null
            Assert (-not (Test-Path -LiteralPath (Join-Path $planted 'policy.json'))) 'a planted policy.json is not adopted: the folder is put aside and made anew'
            Assert ((Get-Acl -LiteralPath $planted).GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'and the new folder is administrators'''
            Get-ChildItem -LiteralPath (Split-Path -Parent $planted) -Directory -Filter "$(Split-Path -Leaf $planted).not-from-an-administrator-*" | Remove-Item -Recurse -Force
        }
        finally { Remove-Item -LiteralPath $planted -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host 'Installing again with -NoAutoUpdate keeps the rest of the machine policy'
$policyFile = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-policy-' + [guid]::NewGuid().ToString('N') + '.json')
try {
    Assert ((Read-MachinePolicy $policyFile).Count -eq 0) 'no policy yet reads as an empty one'
    Set-Content -LiteralPath $policyFile -Encoding UTF8 -Value '{ "serverUrl": "https://hc360-srv:7360/", "caFingerprint": "AB12", "kiosk": true, "printers": { "label": { "name": "Zebra ZD421", "dpi": 203 } } }'
    $policy = Read-MachinePolicy $policyFile
    $policy.autoUpdate = $false
    $policy | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $policyFile -Encoding UTF8
    $after = Get-Content -LiteralPath $policyFile -Raw | ConvertFrom-Json
    Assert ($after.autoUpdate -eq $false) 'self-update is turned off'
    Assert ($after.serverUrl -eq 'https://hc360-srv:7360/' -and $after.caFingerprint -eq 'AB12') 'the pinned server and CA stay'
    Assert ($after.kiosk -eq $true) 'kiosk mode stays'
    Assert ($after.printers.label.name -eq 'Zebra ZD421' -and $after.printers.label.dpi -eq 203) 'the printers entry stays whole'

    Set-Content -LiteralPath $policyFile -Encoding UTF8 -Value '{ "serverUrl": '
    $refused = $false
    try { $null = Read-MachinePolicy $policyFile } catch { $refused = $_.Exception.Message -match 'not valid JSON' }
    Assert $refused 'a policy that is not JSON stops the installer before it changes anything'
}
finally {
    Remove-Item -LiteralPath $policyFile -Force -ErrorAction SilentlyContinue
}

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-update-install-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    Write-Host 'The server installer finds the HC360 Desktop package of its release'
    # As an administrator downloads a release and extracts the server package: <downloads>\HC360-Server-1.2.0-win-x64\server.
    $downloads = Join-Path $root 'downloads'
    $extracted = Join-Path $downloads 'HC360-Server-1.2.0-win-x64'
    $server = Join-Path $extracted 'server'
    New-Item -ItemType Directory -Force -Path $server, (Join-Path $extracted 'deploy') | Out-Null
    Assert ($null -eq (Find-DesktopPackage $server)) 'none when the release has no HC360 Desktop package'

    foreach ($name in @('HC360-Server-1.2.0-win-x64.zip', 'HC360-LabAgent-1.2.0-win-x64.zip', 'HC360-Desktop-1.2.0-win-x64.manifest.json', 'HC360-Desktop-latest.zip')) {
        Set-Content -LiteralPath (Join-Path $downloads $name) -Value 'x'
    }
    Assert ($null -eq (Find-DesktopPackage $server)) 'other packages and files are not taken for it'

    Set-Content -LiteralPath (Join-Path $downloads 'HC360-Desktop-1.2.0-win-x64.zip') -Value 'x'
    Assert ((Find-DesktopPackage $server) -eq (Join-Path $downloads 'HC360-Desktop-1.2.0-win-x64.zip')) 'the one in the folder the release was downloaded to'
    Assert ((Find-DesktopPackage "$server\") -eq (Join-Path $downloads 'HC360-Desktop-1.2.0-win-x64.zip')) 'also when the package path ends in a backslash'

    Set-Content -LiteralPath (Join-Path $extracted 'HC360-Desktop-1.10.0-win-x64.zip') -Value 'x'
    Set-Content -LiteralPath (Join-Path $downloads 'HC360-Desktop-1.9.0-win-x64.zip') -Value 'x'
    Assert ((Find-DesktopPackage $server) -eq (Join-Path $extracted 'HC360-Desktop-1.10.0-win-x64.zip')) 'the newest, by version number (1.10.0 after 1.9.0), beside the extracted package too'

    Write-Host 'The workstation installer finds the HC360 Desktop package it was extracted with'
    # The desktop package as Publish-HC360.ps1 makes it: the published folder, with the installer and the updater copied
    # in, zipped from inside (Compress-Archive -Path <folder>\*), so the zip holds HC360Desktop.exe and the installer side
    # by side at its root, with no "desktop" folder.
    $published = Join-Path $root 'artifacts\desktop'
    New-Item -ItemType Directory -Force -Path (Join-Path $published 'runtimes') | Out-Null
    foreach ($name in @('HC360Desktop.exe', 'HC360DesktopUpdater.exe', 'Install-HC360Desktop.ps1', 'runtimes\WebView2Loader.dll')) {
        Set-Content -LiteralPath (Join-Path $published $name) -Value 'x'
    }
    $desktopZip = Join-Path $root 'artifacts\HC360-Desktop-1.2.0-win-x64.zip'
    Compress-Archive -Path (Join-Path $published '*') -DestinationPath $desktopZip
    # Extracted to the folder Explorer's "Extract All" names after the zip, and to folders IT names otherwise; the installer
    # is run from there (DEPLOYMENT.md section 5).
    foreach ($folderName in @('HC360-Desktop-1.2.0-win-x64', 'desktop', 'HC360 Desktop 1.2.0')) {
        $extractedTo = Join-Path $root "workstation\$folderName"
        Expand-Archive -LiteralPath $desktopZip -DestinationPath $extractedTo
        $expected = (Resolve-Path -LiteralPath $extractedTo).ProviderPath
        Assert ((Resolve-DesktopPackage '' $extractedTo) -eq $expected) "from the folder the zip was extracted to, named '$folderName'"
    }

    # The server package's deploy folder carries the installer too: from there, a "desktop" folder beside it.
    $serverRelease = Join-Path $root 'server-release'
    $deployFolder = Join-Path $serverRelease 'deploy'
    $desktopBeside = Join-Path $serverRelease 'desktop'
    New-Item -ItemType Directory -Force -Path $deployFolder, $desktopBeside | Out-Null
    Set-Content -LiteralPath (Join-Path $deployFolder 'Install-HC360Desktop.ps1') -Value 'x'
    Assert ($null -eq (Resolve-DesktopPackage '' $deployFolder)) 'none from a folder without HC360Desktop.exe and no "desktop" folder beside it holding one'
    Set-Content -LiteralPath (Join-Path $desktopBeside 'HC360Desktop.exe') -Value 'x'
    Assert ((Resolve-DesktopPackage '' $deployFolder) -eq (Resolve-Path -LiteralPath $desktopBeside).ProviderPath) 'else the "desktop" folder beside the script''s folder, as a full path'

    $workstationPackage = (Resolve-Path -LiteralPath (Join-Path $root 'workstation\HC360-Desktop-1.2.0-win-x64')).ProviderPath
    Assert ((Resolve-DesktopPackage $workstationPackage $deployFolder) -eq $workstationPackage) '-PackagePath, when given, before the script''s own folder'
    Assert ($null -eq (Resolve-DesktopPackage $deployFolder $workstationPackage)) 'a -PackagePath without HC360Desktop.exe is refused, never replaced by the script''s folder'
    Push-Location -LiteralPath $workstationPackage
    try { Assert ((Resolve-DesktopPackage '.' $deployFolder) -eq $workstationPackage) 'a relative -PackagePath is read from the current location' }
    finally { Pop-Location }

    Write-Host 'The workstation installer runs Microsoft''s offline WebView2 installer before the bootstrapper'
    $webView2Folder = Join-Path $root 'webview2'
    New-Item -ItemType Directory -Force -Path $webView2Folder | Out-Null
    Assert ($null -eq (Find-WebView2Installer $webView2Folder)) 'none when neither installer is in the package folder'
    Set-Content -LiteralPath (Join-Path $webView2Folder 'MicrosoftEdgeWebview2Setup.exe') -Value 'x'
    Assert ((Find-WebView2Installer $webView2Folder).Name -eq 'MicrosoftEdgeWebview2Setup.exe') 'the bootstrapper when it is the only one (it downloads the runtime)'
    Set-Content -LiteralPath (Join-Path $webView2Folder 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe') -Value 'x'
    Assert ((Find-WebView2Installer $webView2Folder).Name -eq 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe') 'the standalone installer before the bootstrapper (it needs no internet)'

    # The package extracted inside the hospital bundle or the workstation kit, whose prerequisites folder has the installer.
    $kit = Join-Path $root 'workstation-kit'
    $inKit = Join-Path $kit 'HC360-Desktop-1.2.0-win-x64'
    New-Item -ItemType Directory -Force -Path $inKit, (Join-Path $kit 'prerequisites') | Out-Null
    Assert ($null -eq (Find-WebView2Installer $inKit)) 'none in the kit before the installer is put there'
    Set-Content -LiteralPath (Join-Path $kit 'prerequisites\MicrosoftEdgeWebView2RuntimeInstallerX64.exe') -Value 'x'
    Assert ((Find-WebView2Installer $inKit).FullName -eq (Join-Path $kit 'prerequisites\MicrosoftEdgeWebView2RuntimeInstallerX64.exe')) 'the standalone installer in the prerequisites folder beside the package'
    Set-Content -LiteralPath (Join-Path $inKit 'MicrosoftEdgeWebview2Setup.exe') -Value 'x'
    Assert ((Find-WebView2Installer $inKit).Name -eq 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe') 'and still before a bootstrapper in the package folder'

    Write-Host 'The WebView2 installer runs only signed by Microsoft'
    $microsoft = 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US'
    Assert ($null -eq (Get-WebView2InstallerProblem 'w.exe' ([pscustomobject]@{ Status = 'Valid'; Signer = $microsoft }))) 'validly signed by Microsoft'
    Assert ($null -ne (Get-WebView2InstallerProblem 'w.exe' ([pscustomobject]@{ Status = 'NotSigned'; Signer = '' }))) 'never unsigned'
    Assert ($null -ne (Get-WebView2InstallerProblem 'w.exe' ([pscustomobject]@{ Status = 'HashMismatch'; Signer = $microsoft }))) 'never changed after it was signed'
    Assert ($null -ne (Get-WebView2InstallerProblem 'w.exe' ([pscustomobject]@{ Status = 'Valid'; Signer = 'CN=Microsoft Corporation Fan Club, O=Not Microsoft, C=US' }))) 'never signed by someone else'
    Assert ($null -ne (Get-WebView2InstallerProblem 'w.exe' ([pscustomobject]@{ Status = 'Valid'; Signer = 'CN=Tools, O=Microsoft Corporation Fan Club, C=US' }))) 'nor by an organisation whose name only starts like Microsoft''s'

    $principal = New-Object System.Security.Principal.WindowsPrincipal ([System.Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Write-Host '  skip  the updater folder''s permissions and the update task: they need administrator rights (CI has them)' -ForegroundColor Yellow
    }
    else {
        Write-Host 'Only administrators and SYSTEM may change the updater'
        $updater = Join-Path $root 'HC360 Desktop Updater'
        New-Item -ItemType Directory -Force -Path $updater | Out-Null
        Set-UpdaterAcl $updater
        $acl = Get-Acl -LiteralPath $updater
        $rules = @($acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))
        $system = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
        $admins = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)
        $users = New-Object System.Security.Principal.SecurityIdentifier([System.Security.Principal.WellKnownSidType]::BuiltinUsersSid, $null)
        $writes = [System.Security.AccessControl.FileSystemRights]'Write, Delete, ChangePermissions, TakeOwnership'
        Assert $acl.AreAccessRulesProtected 'nothing is inherited from the folder above'
        Assert ($acl.GetOwner([System.Security.Principal.SecurityIdentifier]) -eq $admins) 'Administrators own it'
        Assert (@($rules | Where-Object { $_.IdentityReference -ne $system -and $_.IdentityReference -ne $admins -and ($_.FileSystemRights -band $writes) }).Count -eq 0) 'nobody else may change it'
        Assert (@($rules | Where-Object { $_.IdentityReference -eq $users -and ($_.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::ReadAndExecute) -eq [System.Security.AccessControl.FileSystemRights]::ReadAndExecute }).Count -eq 1) 'users may run it (for Restart to update)'

        Write-Host 'The update task runs the updater as SYSTEM, at start-up, at sign-in and every 4 hours'
        $taskPath = '\HC360Test\'
        $taskName = 'Desktop update ' + [guid]::NewGuid().ToString('N').Substring(0, 8)
        $install = 'C:\Program Files\HyFib\HC360 Desktop\'
        Register-DesktopUpdateTask -Updater "$env:SystemRoot\System32\cmd.exe" -InstallDir $install -TaskPath $taskPath -TaskName $taskName
        try {
            $task = Get-ScheduledTask -TaskName $taskName -TaskPath $taskPath
            Assert ($task.Actions[0].Execute -eq "$env:SystemRoot\System32\cmd.exe") 'it runs the updater'
            Assert ($task.Actions[0].Arguments -eq 'apply --install-dir "C:\Program Files\HyFib\HC360 Desktop"') "for the install folder, quoted, without a trailing backslash (found: $($task.Actions[0].Arguments))"
            Assert ($task.Principal.UserId -match 'SYSTEM$' -and "$($task.Principal.RunLevel)" -eq 'Highest') 'as SYSTEM'
            $classes = @($task.Triggers | ForEach-Object { $_.CimClass.CimClassName })
            Assert ($classes -contains 'MSFT_TaskBootTrigger' -and $classes -contains 'MSFT_TaskLogonTrigger') "at start-up and at sign-in (found: $($classes -join ', '))"
            $repeating = @($task.Triggers | Where-Object { $_.Repetition -and $_.Repetition.Interval -eq 'PT4H' })
            Assert ($repeating.Count -eq 1 -and [string]::IsNullOrEmpty($repeating[0].Repetition.Duration)) 'and every 4 hours for as long as Windows runs'
            Assert ("$($task.Settings.MultipleInstances)" -eq 'IgnoreNew') "one run at a time (found: $($task.Settings.MultipleInstances))"

            $scheduler = New-Object -ComObject Schedule.Service
            $scheduler.Connect()
            $dacl = $scheduler.GetFolder($taskPath.TrimEnd('\')).GetTask($taskName).GetSecurityDescriptor(4)
            Assert ($dacl -match '\(A;;[^;)]+;;;AU\)') "authenticated users may start it (found: $dacl)"
            Assert ($dacl -notmatch '\(A;;[^;)]*(GA|GW|FA|FW|WD|WO)[^;)]*;;;AU\)') 'and not change it'

            # Installing again does not add the users' permission twice.
            Register-DesktopUpdateTask -Updater "$env:SystemRoot\System32\cmd.exe" -InstallDir $install -TaskPath $taskPath -TaskName $taskName
            $dacl = $scheduler.GetFolder($taskPath.TrimEnd('\')).GetTask($taskName).GetSecurityDescriptor(4)
            Assert ([regex]::Matches($dacl, ';;;AU\)').Count -eq 1) 'installing again leaves one permission for users'
        }
        finally {
            Unregister-ScheduledTask -TaskName $taskName -TaskPath $taskPath -Confirm:$false
        }
    }
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
