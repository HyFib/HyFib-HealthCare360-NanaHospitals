<#
.SYNOPSIS
    Checks that Install-HC360Server.ps1 will not finish an install whose settings have no second copy of the backups
    (HealthCare360:Backup:SecondaryDirectory) unless -NoSecondaryBackup acknowledges the risk, in the PowerShell that runs
    this script. CI runs it in Windows PowerShell 5.1 and in PowerShell 7, the two the installer runs in.

.DESCRIPTION
    Runs the installer's own statements: its check of the second copy and the two statements that act on it, taken from
    the script itself behind a param block (running the installer would install HC360), as Test-InstallerSettings.ps1 runs
    its "$changed" statement. $PSBoundParameters then holds the parameters each case gives. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$installer = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Server.ps1')).Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($installer, [ref] $null, [ref] $null)
$functions = 'Read-SettingsFile', 'ConvertTo-SettingTable', 'Get-NormalVolumePath', 'Get-VolumeKey', 'Get-VolumeDisk', 'Get-UncHost', 'Get-ThisMachineNames', 'Test-ThisMachineHost', 'Get-HC360Variable', 'Test-PathOverlap', 'Get-SecondaryBackupCheck', 'Write-NoSecondaryBackupWarning'
foreach ($function in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    if ($functions -contains $function.Name) { . ([scriptblock]::Create($function.Extent.Text)) }
}
foreach ($name in $functions) {
    if (-not (Get-Command -Name $name -CommandType Function -ErrorAction SilentlyContinue)) { throw "Install-HC360Server.ps1 no longer defines $name." }
}

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

Write-Host "PowerShell $($PSVersionTable.PSVersion) ($($PSVersionTable.PSEdition))"

Write-Host 'The installer takes -NoSecondaryBackup, a switch, and -SecondaryBackupDir stays optional'
$parameters = @{}
foreach ($parameter in $ast.ParamBlock.Parameters) { $parameters[$parameter.Name.VariablePath.UserPath] = $parameter }
Assert ($parameters.ContainsKey('NoSecondaryBackup') -and $parameters['NoSecondaryBackup'].StaticType -eq [System.Management.Automation.SwitchParameter]) '-NoSecondaryBackup is a switch'
Assert ($parameters.ContainsKey('SecondaryBackupDir')) '-SecondaryBackupDir exists'
Assert ($parameters.ContainsKey('SyncedBackupDir') -and $parameters.ContainsKey('BackupStagingDir') -and $parameters.ContainsKey('OneDriveAccount')) '-SyncedBackupDir, -BackupStagingDir and -OneDriveAccount exist'

# The installer's own statements: the check, the refusal, and the warning or note.
$statements = @($ast.EndBlock.Statements)
$at = -1
for ($i = 0; $i -lt $statements.Count; $i++) {
    $s = $statements[$i]
    if ($s -is [System.Management.Automation.Language.AssignmentStatementAst] -and $s.Left.Extent.Text -eq '$secondary') { if ($at -ge 0) { throw 'The installer checks the second copy twice.' }; $at = $i }
}
if ($at -lt 0 -or $at + 3 -ge $statements.Count) { throw 'Install-HC360Server.ps1 no longer checks the second copy in a "$secondary = ..." statement.' }
$check = $statements[$at]
$refusal = $statements[$at + 1]
$notice = $statements[$at + 2]
$note = $statements[$at + 3]
Assert ($refusal.Extent.Text -match 'throw') 'the statement after the check refuses with a throw'
Assert ($notice.Extent.Text -match 'Write-NoSecondaryBackupWarning') 'and the one after prints the warning'
Assert ($note.Extent.Text -match '\$secondary\.Note') 'and the next prints the note'
$run = [scriptblock]::Create(
    'param([hashtable] $settingsBefore, [string] $DataDir, [string] $SecondaryBackupDir, [switch] $NoSecondaryBackup, [string] $SyncedBackupDir, [string] $BackupStagingDir) ' + [Environment]::NewLine +
    $check.Extent.Text + [Environment]::NewLine + $refusal.Extent.Text + [Environment]::NewLine + $notice.Extent.Text + [Environment]::NewLine + $note.Extent.Text + [Environment]::NewLine + '$secondary')

$text = [System.IO.File]::ReadAllText($installer)
$checkAt = $text.IndexOf($check.Extent.Text)
Assert ($checkAt -ge 0) 'the check is found in the script'
foreach ($later in 'Stopping the running service for upgrade', 'robocopy $PackagePath', 'Write-Step "Copying server files', 'Write-Step "Configuring') {
    $laterAt = $text.IndexOf($later)
    Assert ($laterAt -gt $checkAt) "the check comes before: $later"
}
Assert ($text -match 'if \(\$secondary\.GoingWithout\) \{ Write-NoSecondaryBackupWarning \}\s*\r?\nWrite-Host ''''') 'the warning is printed again at the end of the install, where the operator reads the result'
Assert ($text -match 'WriteEntry\(\$EventSource,[^\r\n]*-NoSecondaryBackup') 'and -NoSecondaryBackup is recorded in the Application event log'

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-secondary-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
# The installer reads the machine's variables through a lookup, which the cases replace: no variable of this process is touched.
$machineVariables = @{}
$lookup = { param($VariableName) $machineVariables[$VariableName] }
# A script block as a default value is evaluated for it, so this one returns the lookup.
$PSDefaultParameterValues['Get-SecondaryBackupCheck:Lookup'] = { $lookup }
$PSDefaultParameterValues['Get-SecondaryBackupCheck:LocalNames'] = @('testbox', 'testbox.corp.local')
# And the physical disk under each drive letter, which the cases set: none known by default, as where Windows does not say.
$disks = @{}
$diskOf = { param($Path) $disks[(Get-VolumeKey $Path)] }
$PSDefaultParameterValues['Get-SecondaryBackupCheck:DiskOf'] = { $diskOf }
try {
    $dataDir = 'C:\ProgramData\HyFib\HealthCare360'

    # One run of the installer's statements on a settings file ('' for none yet) with the parameters given.
    function Test-Install([string] $SettingsJson, [hashtable] $Parameters = @{}, [string] $Data = $dataDir) {
        $path = Join-Path $root ([guid]::NewGuid().ToString('N') + '.json')
        if ($SettingsJson) { [System.IO.File]::WriteAllText($path, $SettingsJson, (New-Object System.Text.UTF8Encoding $false)) }
        $before = ConvertTo-SettingTable (Read-SettingsFile $path)
        $outcome = [pscustomobject] @{ Refused = $false; Message = ''; Output = ''; Result = $null }
        try {
            $all = @(& $run -settingsBefore $before -DataDir $Data @Parameters 6>&1)
            $outcome.Result = $all | Where-Object { $_ -isnot [System.Management.Automation.InformationRecord] } | Select-Object -Last 1
            $outcome.Output = ($all | Where-Object { $_ -is [System.Management.Automation.InformationRecord] } | ForEach-Object { "$_" }) -join "`n"
        }
        catch { $outcome.Refused = $true; $outcome.Message = $_.Exception.Message }
        return $outcome
    }

    $withNas = '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "\\\\NAS\\HC360-Backups" } } }'
    $withoutNas = '{ "HealthCare360": { "Backup": { "Enabled": true, "Directory": "C:\\hc360\\backups" } } }'
    $blankNas = '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "" } } }'
    $spaceNas = '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "   " } } }'
    $relativeNas = '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "backups2" } } }'
    $training = '{ "HealthCare360": { "SeedDemoData": true } }'

    Write-Host 'A default install, with no settings file yet'
    $outcome = Test-Install '' @{}
    Assert $outcome.Refused 'is refused'
    Assert ($outcome.Message -match 'SecondaryDirectory' -and $outcome.Message -match '-SecondaryBackupDir' -and $outcome.Message -match '-NoSecondaryBackup') 'and says what to pass'
    Assert ($outcome.Message -match 'own disk') 'and why: the backups would stay on the server''s own disk'

    Write-Host 'A default install whose settings have no second copy (an upgrade of an older install)'
    Assert (Test-Install $withoutNas @{}).Refused 'is refused'
    Assert (Test-Install $blankNas @{}).Refused 'a blank setting counts as none'
    Assert (Test-Install $spaceNas @{}).Refused 'a whitespace setting counts as none'

    Write-Host 'A folder given'
    Assert (-not (Test-Install '' @{ SecondaryBackupDir = '\\NAS\HC360-Backups' }).Refused) 'a share passes on a fresh install'
    Assert (-not (Test-Install $withoutNas @{ SecondaryBackupDir = 'E:\HC360-Backups' }).Refused) 'a folder on another drive passes on an upgrade that had none'
    Assert (-not (Test-Install '' @{ SecondaryBackupDir = 'e:/HC360-Backups' }).Refused) 'a forward slash is a full path too'
    Assert (Test-Install $withNas @{ SecondaryBackupDir = '' }).Refused 'an empty -SecondaryBackupDir would replace the setting with none: refused'
    Assert (Test-Install $withNas @{ SecondaryBackupDir = '   ' }).Refused 'a whitespace -SecondaryBackupDir is none: refused'
    Assert (Test-Install '' @{ SecondaryBackupDir = 'backups2' }).Refused 'a relative path is refused'
    Assert (Test-Install '' @{ SecondaryBackupDir = '\HC360-Copy' }).Refused 'a path with a root but no drive is refused'
    Assert (Test-Install '' @{ SecondaryBackupDir = 'E:HC360-Copy' }).Refused 'a path with a drive but no root is refused'
    $sameDisk = Test-Install '' @{ SecondaryBackupDir = 'C:\HC360-Copy' }
    Assert ($sameDisk.Refused -and $sameDisk.Message -match 'own disk') 'a folder on the data folder''s disk is refused: it is no second copy'
    Assert (Test-Install '' @{ SecondaryBackupDir = 'c:\hc360-copy' }).Refused 'whatever its case'
    Assert (Test-Install '' @{ SecondaryBackupDir = 'D:\HC360-Copy' } 'D:\HC360').Refused 'and on the data folder of another drive too'
    Assert (Test-Install '{ "HealthCare360": { "Backup": { "Directory": "E:\\backups" } } }' @{ SecondaryBackupDir = 'E:\copy' }).Refused 'and on the disk of the backup folder set'
    $machineVariables['HC360_HealthCare360__Backup__Directory'] = 'D:\backups'
    Assert (Test-Install $withoutNas @{ SecondaryBackupDir = 'D:\copy' }).Refused 'and on the disk of the backup folder the machine environment variable sets, which the service uses over the file'
    Assert (-not (Test-Install $withoutNas @{ SecondaryBackupDir = 'E:\copy' }).Refused) 'while another disk than that one passes'
    $machineVariables.Clear()

    Write-Host 'A re-run or an upgrade that already has the setting'
    $outcome = Test-Install $withNas @{}
    Assert (-not $outcome.Refused -and $outcome.Output -notmatch 'WARNING|changes nothing') 'keeps working without the parameter, saying nothing'
    Assert (Test-Install $relativeNas @{}).Refused 'unless the setting is a relative path'
    Assert (-not (Test-Install $withNas @{ SecondaryBackupDir = 'F:\Other' }).Refused) 'and a new folder given replaces it'

    Write-Host '-NoSecondaryBackup'
    $outcome = Test-Install '' @{ NoSecondaryBackup = $true }
    Assert (-not $outcome.Refused) 'lets a fresh install through'
    Assert ($outcome.Output -match 'WARNING' -and $outcome.Output -match 'own disk' -and $outcome.Output -match 'live server') 'with a prominent warning that says the backups stay on the server''s own disk'
    $outcome = Test-Install $withoutNas @{ NoSecondaryBackup = $true }
    Assert (-not $outcome.Refused -and $outcome.Output -match 'WARNING') 'lets an upgrade without a second copy through, with the warning'
    $outcome = Test-Install $withNas @{ NoSecondaryBackup = $true }
    Assert (-not $outcome.Refused -and $outcome.Output -match 'changes nothing' -and $outcome.Output -notmatch 'WARNING') 'with a second copy set changes nothing, and says so instead of warning'
    Assert (Test-Install '' @{ SecondaryBackupDir = 'E:\HC360-Backups'; NoSecondaryBackup = $true }).Refused 'with -SecondaryBackupDir is a contradiction: refused'
    $outcome = Test-Install $relativeNas @{ NoSecondaryBackup = $true }
    Assert (-not $outcome.Refused -and $outcome.Output -match 'WARNING') 'with a second copy that is no copy still warns'

    Write-Host 'A share on this computer is no second copy'
    foreach ($local in '\\localhost\C$\HC360-Copy', '\\LOCALHOST\share', '\\127.0.0.1\share', '\\127.5.6.7\share', '\\.\C:\copy', '\\?\C:\copy', '\\?\UNC\localhost\share', '\\.\share', '\\testbox\share', '\\TESTBOX\share', '\\testbox.corp.local\share', '\\[::1]\share', '\\0--1.ipv6-literal.net\share') {
        $outcome = Test-Install '' @{ SecondaryBackupDir = $local }
        Assert $outcome.Refused "$local is refused"
    }
    $outcome = Test-Install '' @{ SecondaryBackupDir = '\\localhost\C$\HC360-Copy' }
    Assert ($outcome.Message -match 'this server itself') 'and the message says it is a share on this server'
    Assert (-not (Test-Install '' @{ SecondaryBackupDir = '\\?\D:\copy' } 'C:\HC360').Refused) '\\?\D:\copy is the D: drive: another disk, accepted'
    Assert (-not (Test-Install '' @{ SecondaryBackupDir = '\\?\UNC\NAS\HC360' }).Refused) 'and \\?\UNC\NAS\HC360 is the share on NAS'
    Assert (-not (Test-Install '' @{ SecondaryBackupDir = '\\NAS2\testbox-copy' }).Refused) 'a share on another server, with this name in it, is accepted'

    Write-Host 'The folder given is checked and stored as one value'
    $outcome = Test-Install '' @{ SecondaryBackupDir = '  \\NAS\HC360  ' }
    Assert (-not $outcome.Refused -and $outcome.Result.Directory -eq '\\NAS\HC360' -and $outcome.Result.Replace) 'surrounding spaces are trimmed before the check and not stored'
    $outcome = Test-Install '' @{ SecondaryBackupDir = ' backups2' }
    Assert $outcome.Refused 'a relative path with a leading space is still refused'
    $outcome = Test-Install $withNas @{}
    Assert ($outcome.Result.Replace -eq $false) 'an upgrade that gives no folder keeps the setting: nothing is replaced'

    Write-Host '-NoSecondaryBackup on an upgrade whose setting is faulty clears it, so that System health reports it'
    foreach ($bad in $relativeNas, '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "C:\\copy" } } }', '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "\\\\localhost\\share" } } }') {
        $outcome = Test-Install $bad @{ NoSecondaryBackup = $true }
        Assert (-not $outcome.Refused -and $outcome.Output -match 'WARNING' -and $outcome.Output -match 'cleared' -and $outcome.Result.Directory -eq '' -and $outcome.Result.Replace) 'the setting is cleared (an empty value replaces it), and the note says so'
    }
    $outcome = Test-Install $withoutNas @{ NoSecondaryBackup = $true }
    Assert (-not $outcome.Refused -and $outcome.Result.Directory -eq '') 'with none set the value written is empty'

    Write-Host 'The machine''s environment variable, as the service reads it (the machine scope only)'
    $machineVariables['HC360_HealthCare360__Backup__SecondaryDirectory'] = '\\NAS\HC360-Backups'
    Assert (-not (Test-Install '' @{}).Refused) 'a second copy set only there is accepted'
    $machineVariables['HC360_HealthCare360__Backup__SecondaryDirectory'] = 'backups2'
    Assert (Test-Install $withNas @{}).Refused 'one that is a relative path overrides the settings file, and is refused'
    $outcome = Test-Install $withNas @{ NoSecondaryBackup = $true }
    Assert (-not $outcome.Refused -and $outcome.Output -match 'machine environment variable' -and $outcome.Output -match 'WARNING') 'and with -NoSecondaryBackup the note says the variable has to be removed'
    $machineVariables.Clear()
    $name = 'HC360_HealthCare360__Backup__SecondaryDirectory'
    $saved = [Environment]::GetEnvironmentVariable($name)
    try {
        [Environment]::SetEnvironmentVariable($name, '\\NAS\HC360-Backups')
        Assert ($null -eq (Get-HC360Variable 'HealthCare360:Backup:SecondaryDirectory')) 'a variable of the installer''s own session is not read (the service never gets it)'
        $seen = $null
        $null = Get-HC360Variable 'HealthCare360:Backup:SecondaryDirectory'
        $lookedUp = Get-HC360Variable 'HealthCare360:Backup:SecondaryDirectory' { param($VariableName) $script:seen = $VariableName; ' x ' }
        Assert ($seen -eq $name -and $lookedUp -eq 'x') 'the lookup is asked for HC360_ with the setting''s name, and its answer is trimmed'
    }
    finally { [Environment]::SetEnvironmentVariable($name, $saved) }
    Assert (Test-Install '' @{}).Refused 'with no variable and no setting, a default install is refused'

    Write-Host 'A training or test server (SeedDemoData)'
    Assert (-not (Test-Install $training @{}).Refused) 'needs no second copy, as System health asks for none there'
    $machineVariables['HC360_HealthCare360__SeedDemoData'] = 'true'
    Assert (-not (Test-Install '' @{}).Refused) 'also when the machine environment variable says so'
    $machineVariables.Clear()
    $savedSeed = [Environment]::GetEnvironmentVariable('HC360_HealthCare360__SeedDemoData')
    try {
        [Environment]::SetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', 'true')
        Assert (Test-Install '' @{}).Refused 'but not a variable set only in the installer''s own session'
    }
    finally { [Environment]::SetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', $savedSeed) }
    Assert (Test-Install '{ "HealthCare360": { "SeedDemoData": false } }' @{}).Refused 'a live server is not one'

    Write-Host 'The other scripts agree'
    $deploy = Join-Path $PSScriptRoot '..\..\deploy\windows'
    $preflight = [System.IO.File]::ReadAllText((Join-Path $deploy 'Test-HC360ServerNode.ps1'))
    Assert ($preflight -match 'the installer refuses to finish without one' -and $preflight -match '-NoSecondaryBackup') 'the preflight says the installer refuses to finish without a second copy, and names the acknowledgement'
    $standby = [System.IO.File]::ReadAllText((Join-Path $deploy 'New-HC360Standby.ps1'))
    Assert ($standby -match 'Install-HC360Server\.ps1 -Standby [^\r\n]*-SecondaryBackupDir') 'the standby script''s help names -SecondaryBackupDir'
    Assert ($standby -match '''\s+\.\\Install-HC360Server\.ps1 -Standby -HospitalCaFile [^\r\n]*-SecondaryBackupDir') 'and the next step it prints does too'
    $postgres = [System.IO.File]::ReadAllText((Join-Path $deploy 'Install-PostgreSQL.ps1'))
    Assert ($postgres -match 'Install-HC360Server\.ps1 -CreateDatabase -SecondaryBackupDir') 'the PostgreSQL installer''s next step names -SecondaryBackupDir'
    Write-Host 'Another drive letter is not another disk when it is a partition of the same one'
    $system = [pscustomobject] @{ Id = 'SATA-0001'; Number = 0; BusType = 'SATA'; Name = 'WDC WD10EZEX' }
    $usb = [pscustomobject] @{ Id = 'USB-0042'; Number = 2; BusType = 'USB'; Name = 'Seagate Expansion' }
    $second = [pscustomobject] @{ Id = 'SATA-0002'; Number = 1; BusType = 'SATA'; Name = 'ST2000DM008' }
    $disks['C:'] = $system
    $disks['D:'] = $system
    $disks['E:'] = $usb
    $disks['F:'] = $second
    try {
        $partition = Test-Install '' @{ SecondaryBackupDir = 'D:\HC360-Copy' }
        Assert ($partition.Refused -and $partition.Message -match 'another partition of this server''s own disk' -and $partition.Message -match 'disk 0') 'a folder on another partition of the data folder''s disk is refused: it is no second copy'
        Assert (Test-Install $withoutNas @{ SecondaryBackupDir = 'D:\copy' }).Refused 'and so is one on another partition of the backup folder''s disk'
        $removable = Test-Install '' @{ SecondaryBackupDir = 'E:\HC360-Backups' }
        Assert (-not $removable.Refused -and $removable.Output -notmatch 'inside this server') 'a USB disk passes, saying nothing'
        $inside = Test-Install '' @{ SecondaryBackupDir = 'F:\HC360-Backups' }
        Assert (-not $inside.Refused) 'a second disk inside the server passes: it outlives the database''s disk'
        Assert ($inside.Output -match 'inside this server' -and $inside.Output -match 'fire' -and $inside.Output -match 'off site') 'with a note that a fire, a theft or ransomware takes both, and what to add'
        $disks.Remove('G:')
        Assert (-not (Test-Install '' @{ SecondaryBackupDir = 'G:\HC360-Backups' }).Refused) 'a drive Windows names no disk for passes on its letter, as before'
        Assert (-not (Test-Install '' @{ SecondaryBackupDir = '\\NAS\HC360-Backups' }).Refused) 'a share is not asked about its disk'
        $acknowledged = Test-Install '' @{ NoSecondaryBackup = $true }
        Assert (-not $acknowledged.Refused -and $acknowledged.Output -match 'WARNING') '-NoSecondaryBackup still goes without one, with the warning'
    }
    finally { $disks.Clear() }

    Write-Host 'A folder the OneDrive client syncs (-SyncedBackupDir, SRS BKS-01) is a case of its own'
    $oneDrive = 'C:\Users\hc360backup\OneDrive - Nana Hospitals\HC360-Backups'
    $disks['C:'] = $system
    try {
        $outcome = Test-Install '' @{ SyncedBackupDir = $oneDrive }
        Assert (-not $outcome.Refused) 'a synced folder on the data folder''s own disk passes: it leaves the server through OneDrive, not by its disk'
        Assert ($outcome.Result.Kind -eq 'SyncedFolder' -and $outcome.Result.ReplaceKind -and $outcome.Result.Directory -eq $oneDrive -and $outcome.Result.Replace) 'and is written as the second copy, of kind SyncedFolder'
        Assert ($outcome.Result.Staging -eq "$dataDir\backup-staging" -and $outcome.Result.Ending -eq $oneDrive) 'with backup-staging in the data folder as its staging folder'
        Assert ($outcome.Output -match 'OneDrive' -and $outcome.Output -match 'signed in' -and $outcome.Output -match 'Always keep on this device') 'and a note on keeping OneDrive signed in and the lab PC''s copy downloaded'
    }
    finally { $disks.Clear() }
    $outcome = Test-Install '' @{ SyncedBackupDir = '\\NAS\OneDrive' }
    Assert ($outcome.Refused -and $outcome.Message -match 'not a share') 'a share is no synced folder'
    Assert (Test-Install '' @{ SyncedBackupDir = 'OneDrive\HC360' }).Refused 'nor is a relative path'
    $outcome = Test-Install '' @{ SyncedBackupDir = 'C:\ProgramData\HyFib\HealthCare360\onedrive' }
    Assert ($outcome.Refused -and $outcome.Message -match 'recovery key') 'one inside the data folder would upload the keys: refused'
    Assert (Test-Install '' @{ SyncedBackupDir = 'C:\ProgramData' }).Refused 'and so is one that holds it'
    $outcome = Test-Install '' @{ SyncedBackupDir = 'E:\OneDrive - Nana Hospitals\HC360-Backups' }
    Assert ($outcome.Refused -and $outcome.Message -match 'same drive' -and $outcome.Message -match '-BackupStagingDir') 'a synced folder on another drive than the staging folder is refused, naming -BackupStagingDir'
    $outcome = Test-Install '' @{ SyncedBackupDir = 'E:\OneDrive - Nana Hospitals\HC360-Backups'; BackupStagingDir = 'E:\HC360-Staging' }
    Assert (-not $outcome.Refused -and $outcome.Result.Staging -eq 'E:\HC360-Staging') 'and passes with a staging folder on its drive'
    $outcome = Test-Install '' @{ SyncedBackupDir = $oneDrive; BackupStagingDir = "$oneDrive\staging" }
    Assert ($outcome.Refused -and $outcome.Message -match 'outside the synced folder') 'a staging folder inside the synced folder is refused'
    Assert (Test-Install '' @{ SyncedBackupDir = $oneDrive; SecondaryBackupDir = '\\NAS\HC360' }).Refused '-SyncedBackupDir with -SecondaryBackupDir is a contradiction: refused'
    Assert (Test-Install '' @{ SyncedBackupDir = $oneDrive; NoSecondaryBackup = $true }).Refused 'and with -NoSecondaryBackup too'
    $syncedSettings = '{ "HealthCare360": { "Backup": { "SecondaryDirectory": "C:\\Users\\hc360backup\\OneDrive - Nana Hospitals\\HC360-Backups", "SecondaryKind": "SyncedFolder" } } }'
    $outcome = Test-Install $syncedSettings @{}
    Assert (-not $outcome.Refused -and $outcome.Result.Kind -eq 'SyncedFolder' -and -not $outcome.Result.ReplaceKind -and $outcome.Result.Ending -eq $oneDrive) 'a re-run keeps the synced folder without the parameter'
    $outcome = Test-Install $syncedSettings @{ SecondaryBackupDir = '\\NAS\HC360' }
    Assert (-not $outcome.Refused -and $outcome.Result.Kind -eq 'Disk' -and $outcome.Result.ReplaceKind) 'and -SecondaryBackupDir later makes the second copy a disk or share again'
    $installerText = [System.IO.File]::ReadAllText($installer)
    Assert ($installerText -match 'Grant-SyncedBackupAccess \$secondary\.Ending \$secondary\.Staging \$OneDriveAccount') 'the installer grants the service access to the synced folder and its staging folder'
    Assert ($installerText -match 'Set-Setting \$settings ''HealthCare360:Backup:SecondaryKind'' \$secondary\.Kind') 'and writes the kind'

    $failover = [System.IO.File]::ReadAllText((Join-Path $deploy 'Invoke-HC360Failover.ps1'))
    Assert ($failover -match 'Install-HC360Server\.ps1 needs -SecondaryBackupDir, or -NoSecondaryBackup') 'the failover script names -SecondaryBackupDir when no second copy is set'
    Assert ($failover -match 'could not be reached: run this again with -RecordOnly') 'and says the second copy could not be reached, not to give it again, when writing there failed'
}
finally {
    $PSDefaultParameterValues.Remove('Get-SecondaryBackupCheck:Lookup')
    $PSDefaultParameterValues.Remove('Get-SecondaryBackupCheck:LocalNames')
    $PSDefaultParameterValues.Remove('Get-SecondaryBackupCheck:DiskOf')
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

if ($script:failures -gt 0) { Write-Host "$script:failures check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed.'
