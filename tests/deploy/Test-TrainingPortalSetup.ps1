<#
.SYNOPSIS
    Runs the training portal's Windows setup (src/web/training/node/setup-windows.ps1) on this machine as a person
    runs it, without the tunnel, and checks what it set up: the portal running as LOCAL SERVICE, with a SID of its own
    and no privilege but passing through folders, from a start-up task, and answering as the Worker does; what it may
    open; an account from the staff list signing in and watching a video, the portal back after it is killed, the
    nightly backup as NETWORK SERVICE, an update that keeps the accounts (and moves a database from before its folder of
    its own) and leaves a tunnel set up before as it was, and the removal. First, from the script itself: when a later
    run changes nothing at Cloudflare, the task SIDs, and which Node.js and cloudflared the tasks may run.

.DESCRIPTION
    The video package is made here (a few bytes for each module, in two zip parts, as training/pipeline/package.mjs
    lays them out), and so is a staff list of two people. The setup runs in this PowerShell, Windows PowerShell 5.1
    or PowerShell 7, in folders of its own under the temporary folder, on a free port, and is removed at the end.
    Needs administrator rights (Task Scheduler, SYSTEM) and Node.js 22.16 or newer on the Path: CI runs it on its
    Windows runner, in both PowerShells. Exit code 1 when a check fails.
#>

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$training = Join-Path $repo 'src\web\training'
$setup = Join-Path $training 'node\setup-windows.ps1'
$shell = (Get-Process -Id $PID).Path
$taskPath = '\HyFib\Training\'
$origin = 'https://hc360.hyfib.com'
$curl = (Get-Command 'curl.exe' -CommandType Application | Select-Object -First 1).Path

$temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
$work = Join-Path $temp ('hc360-training-setup-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$data = Join-Path $work 'data'
$accounts = Join-Path $work 'accounts'
$zips = Join-Path $work 'zips'
New-Item -ItemType Directory -Force -Path $zips | Out-Null

$listener = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback), 0
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$base = "http://127.0.0.1:$port"

# Windows PowerShell 5.1 can turn what the setup writes to its error output into errors, which Stop would end the test at.
function Invoke-Setup([string[]] $Arguments) {
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $shell -NoProfile -ExecutionPolicy Bypass -File $setup -DataDir $data -AccountsDir $accounts -Port $port -SkipTunnel @Arguments | Out-Host }
    finally { $ErrorActionPreference = $preference }
    return $LASTEXITCODE
}

# curl.exe for the requests: Windows PowerShell's Invoke-WebRequest cannot send a Range header, and a cookie marked
# Secure is not sent over http by either PowerShell; the portal behind the tunnel is reached over https.
function Invoke-Request([string] $Path, [string[]] $Arguments = @()) {
    $body = Join-Path $work 'body'
    $headers = Join-Path $work 'headers'
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { $status = & $curl -s -o $body -D $headers -w '%{http_code}' @Arguments "$base$Path" 2>$null }
    finally { $ErrorActionPreference = $preference }
    $text = if (Test-Path -LiteralPath $body) { [System.IO.File]::ReadAllText($body) } else { '' }
    $head = if (Test-Path -LiteralPath $headers) { [System.IO.File]::ReadAllText($headers) } else { '' }
    Remove-Item -LiteralPath $body, $headers -Force -ErrorAction SilentlyContinue
    return [pscustomobject]@{ Status = [int] "$status"; Body = $text; Headers = $head }
}

function Invoke-Json([string] $Path, [hashtable] $Body, [string] $Cookie) {
    $file = Join-Path $work 'request.json'
    [System.IO.File]::WriteAllText($file, (ConvertTo-Json $Body -Compress))
    $arguments = @('-X', 'POST', '-H', 'Content-Type: application/json', '-H', "Origin: $origin", '--data-binary', "@$file")
    if ($Cookie) { $arguments += @('-H', "Cookie: hc360t=$Cookie") }
    return Invoke-Request $Path $arguments
}

# What a child PowerShell printed, as one string without white space, to look for words in. Either PowerShell wraps a
# long error to the width of the output; PowerShell 7 adds colour codes, and a "|" gutter before each wrapped line,
# which lands inside the words where a line is cut.
function ConvertTo-Said($Output) {
    $lines = @($Output | ForEach-Object { "$_" -split "`r?`n" } | ForEach-Object { ($_ -replace "\x1b\[[0-9;]*m", '') -replace '^\s*\|', '' })
    return ($lines -join '') -replace '\s', ''
}

function Get-SessionCookie($Response) {
    if ($Response.Headers -match 'hc360t=([^;\r\n]+)') { return $Matches[1] }
    return $null
}

function Wait-Answer([int] $Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if ((Invoke-Request '/training').Status -eq 200) { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

# A task's account as a SID, whichever way Task Scheduler names it.
function ConvertTo-Sid([string] $Account) {
    if ($Account -match '^S-1-') { return $Account }
    return (New-Object System.Security.Principal.NTAccount $Account).Translate([System.Security.Principal.SecurityIdentifier]).Value
}

# The rules a folder or file has for a SID: its rights, or $null.
function Get-RightsOf([string] $Path, [string] $Sid) {
    $rules = @((Get-Acl -LiteralPath $Path).GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]) | Where-Object { $_.IdentityReference.Value -eq $Sid })
    if (-not $rules.Count) { return $null }
    return ($rules | ForEach-Object { [string] $_.FileSystemRights }) -join '; '
}

# Callers count it with @(Get-PortalProcess): PowerShell unrolls what a function returns, so one process comes back as
# one object, and none as nothing, which Windows PowerShell's strict mode cannot count.
function Get-PortalProcess {
    $server = Join-Path $data 'app\node\server.mjs'
    return @(Get-CimInstance -ClassName Win32_Process -Filter "Name = 'node.exe'" | Where-Object {
            $_.CommandLine -and $_.CommandLine.IndexOf($server, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
}

# ------------------------------------------------------------------------------------------------- a later run

# Taken from the script (running it here would set up a tunnel): a later run leaves Cloudflare alone only when this
# computer set up the very tunnel and host name asked for, as the record of its last setup and the credentials say.
Write-Host 'A later run changes nothing at Cloudflare only for the tunnel this computer set up'
$ast = [System.Management.Automation.Language.Parser]::ParseFile($setup, [ref] $null, [ref] $null)
$function = $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-SetUpTunnel' }, $false) | Select-Object -First 1
if (-not $function) { throw 'setup-windows.ps1 no longer defines Get-SetUpTunnel.' }
. ([scriptblock]::Create($function.Extent.Text))
$record = Join-Path $work 'tunnel-setup.txt'
$idFile = Join-Path $work 'tunnel.json'
$id = '6ff42ae2-765d-4adf-8112-31c55c1551ef'
Assert ($null -eq (Get-SetUpTunnel $record $idFile 'hc360-training' 'training-origin.hyfib.com')) 'nothing set up yet: it sets the tunnel up'
[System.IO.File]::WriteAllText($idFile, "{`"TunnelID`":`"$id`"}")
[System.IO.File]::WriteAllText($record, "hc360-training $id training-origin.hyfib.com`r`n")
Assert ((Get-SetUpTunnel $record $idFile 'hc360-training' 'training-origin.hyfib.com') -eq $id) 'the same tunnel and host name: used as they are'
Assert ($null -eq (Get-SetUpTunnel $record $idFile 'hc360-training' 'training.hyfib.com')) 'another host name: set up again'
Assert ($null -eq (Get-SetUpTunnel $record $idFile 'hc360-other' 'training-origin.hyfib.com')) 'another tunnel: set up again'
[System.IO.File]::WriteAllText($idFile, '{"TunnelID":"0d1f0000-0000-4000-8000-000000000000"}')
Assert ($null -eq (Get-SetUpTunnel $record $idFile 'hc360-training' 'training-origin.hyfib.com')) "credentials of another tunnel than the record's: set up again"
[System.IO.File]::WriteAllText($idFile, 'not JSON')
Assert ($null -eq (Get-SetUpTunnel $record $idFile 'hc360-training' 'training-origin.hyfib.com')) 'credentials it cannot read: set up again'

Write-Host 'The task SIDs, as Task Scheduler works them out'
$functions = @{}
foreach ($found in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) { $functions[$found.Name] = $found }
foreach ($name in 'Get-TaskSid', 'Get-ProgramFilesFolder', 'Test-AdminOnlyProgram') {
    if (-not $functions.ContainsKey($name)) { throw "setup-windows.ps1 no longer defines $name." }
    . ([scriptblock]::Create($functions[$name].Extent.Text))
}
$sids = @{}
foreach ($name in 'HC360 training portal', 'HC360 training backup') {
    $sids[$name] = Get-TaskSid $taskPath $name
    $shown = [regex]::Match((& schtasks.exe /showsid /tn "$taskPath$name" | Out-String), 'S-1-5-87(-\d+){5}').Value
    Assert ($sids[$name] -eq $shown) "'$name': $($sids[$name]), as schtasks /showsid says ($shown)"
}

# The start-up tasks run Node.js and cloudflared: only from Program Files, reached through no link, where only an
# administrator may change them (nvm for Windows makes C:\Program Files\nodejs a link into the user's AppData).
Write-Host 'The tasks run programs from Program Files only'
$inProgramFiles = Get-ChildItem -LiteralPath $env:ProgramFiles -Filter '*.exe' -File -Recurse -Depth 2 -ErrorAction SilentlyContinue | Select-Object -First 1
Assert ($inProgramFiles -and (Test-AdminOnlyProgram $inProgramFiles.FullName)) "a program in Program Files ($(if ($inProgramFiles) { $inProgramFiles.FullName }))"
$own = Join-Path $work 'own-node'
New-Item -ItemType Directory -Force -Path $own | Out-Null
[System.IO.File]::WriteAllText((Join-Path $own 'node.exe'), 'not a program')
Assert (-not (Test-AdminOnlyProgram (Join-Path $own 'node.exe'))) 'not one in a folder of its own outside Program Files'
Assert (-not (Test-AdminOnlyProgram "$($env:ProgramFiles)-not\node.exe")) 'nor in a folder whose name only starts the same'
$link = Join-Path $env:ProgramFiles ('hc360-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Junction -Path $link -Target $own | Out-Null
try { Assert (-not (Test-AdminOnlyProgram (Join-Path $link 'node.exe'))) 'nor through a link in Program Files (as nvm makes)' }
finally { [System.IO.Directory]::Delete($link) }

# The setup takes Node.js from Program Files only. CI's setup-node puts it in the tool cache: when Program Files has
# none new enough, the one on the Path is copied into a folder of Program Files of the test's own, put first on the
# Path for the setup, and removed at the end.
$testNode = $null
$programNode = Join-Path $env:ProgramFiles 'nodejs\node.exe'
$programVersion = if (Test-Path -LiteralPath $programNode) { (& $programNode --version) -replace '^v', '' } else { $null }
if (-not $programVersion -or [version] $programVersion -lt [version] '22.16.0' -or ([version] $programVersion).Major -eq 23) {
    $pathNode = (Get-Command 'node.exe' -CommandType Application | Select-Object -First 1).Path
    $testNode = Join-Path $env:ProgramFiles ('hc360-test-node-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force -Path $testNode | Out-Null
    Copy-Item -LiteralPath $pathNode -Destination (Join-Path $testNode 'node.exe')
    $env:Path = "$testNode;$env:Path"
    Write-Host "Node.js for the setup: $pathNode copied to $testNode (Program Files has $(if ($programVersion) { $programVersion } else { 'none' }))"
}
else { Write-Host "Node.js for the setup: $programNode ($programVersion)" }

# ------------------------------------------------------------------------------------------------- the fixtures

$modules = Get-Content -LiteralPath (Join-Path $training 'content\modules.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$ids = @($modules | ForEach-Object { [string] $_.id })
$half = [int] [math]::Ceiling($ids.Count / 2)
$parts = @{ 1 = @($ids[0..($half - 1)]); 2 = @($ids[$half..($ids.Count - 1)]) }
foreach ($part in 1, 2) {
    $stage = Join-Path $work "stage$part"
    $wave = Join-Path $stage "HC360-Training-Videos\$part Wave $part"
    New-Item -ItemType Directory -Force -Path $wave | Out-Null
    foreach ($id in $parts[$part]) {
        [System.IO.File]::WriteAllText((Join-Path $wave "$id.mp4"), "video $id")
        [System.IO.File]::WriteAllText((Join-Path $wave "$id.srt"), "1`r`n00:00:00,000 --> 00:00:01,000`r`ncaptions $id`r`n")
    }
    Compress-Archive -Path (Join-Path $stage 'HC360-Training-Videos') -DestinationPath (Join-Path $zips "HC360-Training-Videos-part-$part-of-2.zip") -Force
}
$roster = Join-Path $work 'staff.csv'
[System.IO.File]::WriteAllText($roster, "name,department`r`nKavya Selvam,OP`r`nArul Murugan,HR`r`n")

try {
    Write-Host "A first setup: the video package, the staff list, the portal ($($PSVersionTable.PSVersion))"
    $code = Invoke-Setup @('-ZipFolder', $zips, '-Roster', $roster)
    Assert ($code -eq 0) "the setup finished (exit code $code)"
    $used = @(Get-PortalProcess | ForEach-Object { $_.ExecutablePath }) | Select-Object -First 1
    Write-Host "  the portal runs $used"
    Assert ($used -and $used.StartsWith("$($env:ProgramFiles)\", [StringComparison]::OrdinalIgnoreCase)) 'with the Node.js of Program Files'

    $portalTask = Get-ScheduledTask -TaskPath $taskPath -TaskName 'HC360 training portal' -ErrorAction SilentlyContinue
    Assert ($null -ne $portalTask) "the task 'HC360 training portal' is registered"
    if ($portalTask) {
        Assert ((ConvertTo-Sid $portalTask.Principal.UserId) -eq 'S-1-5-19') "it runs as LOCAL SERVICE ($($portalTask.Principal.UserId))"
        Assert ([string] $portalTask.Principal.ProcessTokenSidType -eq 'Unrestricted') "with its own SID ($($portalTask.Principal.ProcessTokenSidType))"
        $privileges = @($portalTask.Principal.RequiredPrivilege)
        Assert ($privileges.Count -eq 1 -and $privileges[0] -eq 'SeChangeNotifyPrivilege') "and no privilege but passing through folders ($($privileges -join ', '))"
        Assert (@($portalTask.Triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskBootTrigger' }).Count -eq 1) 'it starts with Windows'
        $repeating = @($portalTask.Triggers | Where-Object { $_.Repetition -and $_.Repetition.Interval -eq 'PT5M' })
        Assert ($repeating.Count -eq 1 -and [string]::IsNullOrEmpty($repeating[0].Repetition.Duration)) 'and every 5 minutes, for as long as Windows runs, if its launcher ended'
        Assert ($portalTask.Settings.Priority -eq 4) "at a normal program's priority ($($portalTask.Settings.Priority))"
        Assert ($portalTask.Settings.ExecutionTimeLimit -eq 'PT0S') "with no time limit ($($portalTask.Settings.ExecutionTimeLimit))"
    }
    $backupTask = Get-ScheduledTask -TaskPath $taskPath -TaskName 'HC360 training backup' -ErrorAction SilentlyContinue
    Assert ($null -ne $backupTask) "the task 'HC360 training backup' is registered"
    if ($backupTask) {
        Assert ((ConvertTo-Sid $backupTask.Principal.UserId) -eq 'S-1-5-20') "as NETWORK SERVICE ($($backupTask.Principal.UserId))"
        Assert ((@($backupTask.Principal.RequiredPrivilege) -join ',') -eq 'SeChangeNotifyPrivilege') 'with no privilege but passing through folders'
    }
    Assert ($null -eq (Get-ScheduledTask -TaskPath $taskPath -TaskName 'HC360 training tunnel' -ErrorAction SilentlyContinue)) 'no tunnel task with -SkipTunnel'

    $acl = Get-Acl -LiteralPath $data
    $who = @($acl.Access | ForEach-Object { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } | Select-Object -Unique)
    Assert ($acl.AreAccessRulesProtected -and $who.Count -eq 3 -and $who -contains 'S-1-5-18' -and $who -contains 'S-1-5-32-544') "the data folder is SYSTEM's, the Administrators' and the runner's only ($($who -join ', '))"
    Assert ((Get-Acl -LiteralPath $accounts).AreAccessRulesProtected) 'so is the accounts folder'

    Write-Host "What the portal's task and the backup's may open"
    $portalSid = $sids['HC360 training portal']
    $backupSid = $sids['HC360 training backup']
    foreach ($place in @($data, $accounts, (Join-Path $data 'cloudflared'), (Join-Path $data 'logs'), (Join-Path $data 'backups'), (Join-Path $data 'start-tunnel.cmd'), (Join-Path $data 'backup.ps1'))) {
        if (Test-Path -LiteralPath $place) { Assert ($null -eq (Get-RightsOf $place $portalSid)) "the portal: nothing in $place" }
    }
    foreach ($place in @($data, $accounts, (Join-Path $data 'logs'), (Join-Path $data 'start-portal.cmd'))) {
        Assert ($null -eq (Get-RightsOf $place $backupSid)) "the backup: nothing in $place"
    }
    Assert ((Get-RightsOf (Join-Path $data 'database') $portalSid) -match 'Modify') 'the portal changes the database'
    Assert ((Get-RightsOf (Join-Path $data 'logs\portal') $portalSid) -match 'Modify') 'and its own logs'
    foreach ($place in 'app', 'videos', 'Videos by department', 'start-portal.cmd') {
        $rights = Get-RightsOf (Join-Path $data $place) $portalSid
        Assert ($rights -match 'ReadAndExecute' -and $rights -notmatch 'Modify|Write|FullControl') "and reads $place ($rights)"
    }
    Assert ((Get-RightsOf (Join-Path $data 'backups') $backupSid) -match 'Modify') 'the backup changes the backups'
    Assert ((Get-RightsOf (Join-Path $data 'database') $backupSid) -match 'Modify') 'and the database'
    Assert (Test-Path -LiteralPath (Join-Path $data 'database\training.sqlite')) 'which is in a folder of its own'

    $processes = @(Get-PortalProcess)
    Assert ($processes.Count -eq 1) "one portal process runs ($($processes.Count))"
    if ($processes.Count -eq 1) {
        $owner = Invoke-CimMethod -InputObject $processes[0] -MethodName GetOwnerSid
        Assert ($owner.Sid -eq 'S-1-5-19') "as LOCAL SERVICE ($($owner.Sid))"
    }

    Write-Host 'A folder per department, with its videos as links to the one copy of each'
    $departments = @((Get-Content -LiteralPath (Join-Path $training 'content\departments.json') -Raw -Encoding UTF8 | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $_.Name })
    $byDepartment = Join-Path $data 'Videos by department'
    $folders = @(Get-ChildItem -LiteralPath $byDepartment -Directory -ErrorAction SilentlyContinue)
    Assert ($folders.Count -eq $departments.Count) "a folder for each of the $($departments.Count) departments ($($folders.Count))"
    $op = Join-Path $byDepartment 'OP'
    $first = @(Get-ChildItem -LiteralPath $op -Filter '*.mp4' -File -ErrorAction SilentlyContinue | Sort-Object Name) | Select-Object -First 1
    Assert ((Test-Path -LiteralPath (Join-Path $op 'README.txt')) -and $null -ne $first) "OP's folder has its videos and a README ($(if ($first) { $first.Name }))"
    if ($first) {
        $names = @(& fsutil.exe hardlink list $first.FullName)
        Assert ($names.Count -ge 2 -and @($names | Where-Object { $_ -like '*\videos\HC360-Training-Videos\*' }).Count -eq 1) "its first video is a link to the unzipped one, not a copy ($($names.Count) names)"
        Assert (Test-Path -LiteralPath ([System.IO.Path]::ChangeExtension($first.FullName, '.srt'))) 'with its captions beside it'
    }

    Write-Host 'The portal answers as the Worker does'
    Assert ((Invoke-Request '/training').Status -eq 200) 'the sign-in page: 200'
    Assert ((Invoke-Request '/training/api/me').Status -eq 401) 'who am I, without a session: 401'
    Assert ((Invoke-Request '/').Status -eq 404) 'anything outside /training: 404'

    Write-Host 'An account from the staff list signs in, chooses a password and watches a video'
    $admin = Import-Csv -LiteralPath (Join-Path $accounts 'credentials.csv') | Where-Object { $_.username -eq 'training.admin' }
    Assert ($null -ne $admin) 'credentials.csv has the training administrator'
    $people = @(Import-Csv -LiteralPath (Join-Path $accounts 'credentials.csv'))
    Assert ($people.Count -eq 3) "and the two people of the staff list ($($people.Count) rows)"
    $newPassword = 'Night-Shift-Ward-42-Kettle'
    if ($admin) {
        $login = Invoke-Json '/training/api/login' @{ username = 'training.admin'; password = $admin.temporary_password }
        $cookie = Get-SessionCookie $login
        Assert ($login.Status -eq 200 -and $login.Body -match '"mustChange":true' -and $cookie) "signs in with the temporary password ($($login.Status))"
        $change = Invoke-Json '/training/api/change-password' @{ currentPassword = $admin.temporary_password; newPassword = $newPassword } $cookie
        Assert ($change.Status -eq 200) "chooses a new password ($($change.Status) $($change.Body))"
        $video = Invoke-Request "/training/videos/$($ids[-1]).mp4" @('-H', 'Range: bytes=0-4', '-H', "Cookie: hc360t=$cookie")
        Assert ($video.Status -eq 206 -and $video.Body -eq 'video') "a part of a video from the second zip: $($video.Status) '$($video.Body)'"
        $missing = Invoke-Request '/training/videos/no-such-module.mp4' @('-H', "Cookie: hc360t=$cookie")
        Assert ($missing.Status -eq 404) "a module that does not exist: $($missing.Status)"
    }

    Write-Host 'The portal is back after its process is killed'
    foreach ($process in (Get-PortalProcess)) { Stop-Process -Id $process.ProcessId -Force }
    Start-Sleep -Seconds 2
    Assert ((Invoke-Request '/training').Status -eq 0) 'nothing answers just after'
    Assert (Wait-Answer 60) 'it answers again within a minute'

    Write-Host 'The nightly backup, run now'
    $lastRun = (Get-ScheduledTaskInfo -TaskPath $taskPath -TaskName 'HC360 training backup').LastRunTime
    Start-ScheduledTask -TaskPath $taskPath -TaskName 'HC360 training backup'
    $deadline = (Get-Date).AddSeconds(120)
    do {
        Start-Sleep -Seconds 3
        $info = Get-ScheduledTaskInfo -TaskPath $taskPath -TaskName 'HC360 training backup'
        $running = (Get-ScheduledTask -TaskPath $taskPath -TaskName 'HC360 training backup').State -eq 'Running'
    } while (($running -or $info.LastRunTime -eq $lastRun) -and (Get-Date) -lt $deadline)
    Assert ($info.LastTaskResult -eq 0) "the task ran as NETWORK SERVICE and succeeded (result $($info.LastTaskResult))"
    $copies = @(Get-ChildItem -LiteralPath (Join-Path $data 'backups') -Filter 'training-*.sqlite' -File -ErrorAction SilentlyContinue)
    Assert ($copies.Count -eq 1 -and $copies[0].Length -gt 0) "a copy of the database in backups ($($copies.Count))"

    Write-Host 'An update: the setup again, without the package or the staff list'
    # A tunnel set up before, here a stand-in task: this update, with -SkipTunnel, must leave it as it is.
    Register-ScheduledTask -TaskName 'HC360 training tunnel' -TaskPath $taskPath -Action (New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c exit 0') `
        -Trigger (New-ScheduledTaskTrigger -Once -At (Get-Date).AddDays(30)) -Principal (New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount) -Force | Out-Null
    # And a database from before it had a folder of its own, where an earlier version of the setup kept it.
    $portalTask | Disable-ScheduledTask | Out-Null
    $portalTask | Stop-ScheduledTask
    # Stopping the task ends the portal's process as well, so it may be gone by the time Stop-Process reaches it, which
    # is no failure: the setup stops it the same way.
    foreach ($process in (Get-PortalProcess)) { Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue; Wait-Process -Id $process.ProcessId -Timeout 15 -ErrorAction SilentlyContinue }
    foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $data 'database') -Filter 'training.sqlite*' -File)) { Move-Item -LiteralPath $file.FullName -Destination $data }
    $code = Invoke-Setup @()
    Assert ($code -eq 0) "the setup finished again (exit code $code)"
    Assert ((Test-Path -LiteralPath (Join-Path $data 'database\training.sqlite')) -and -not (Test-Path -LiteralPath (Join-Path $data 'training.sqlite'))) 'the database from before is moved into its folder'
    $standIn = Get-ScheduledTask -TaskPath $taskPath -TaskName 'HC360 training tunnel' -ErrorAction SilentlyContinue
    Assert ($standIn -and $standIn.State -ne 'Disabled') "a tunnel task from before is left as it was ($(if ($standIn) { $standIn.State } else { 'gone' }))"
    $before = @(Get-ChildItem -LiteralPath (Join-Path $data 'backups') -Filter '*-before-update.sqlite' -File -ErrorAction SilentlyContinue)
    Assert ($before.Count -eq 1) 'the database was copied before the update'
    Assert (@(Get-PortalProcess).Count -eq 1) 'one portal process runs, the new one'
    $again = Invoke-Json '/training/api/login' @{ username = 'training.admin'; password = $newPassword }
    Assert ($again.Status -eq 200 -and $again.Body -match '"mustChange":false') "the password chosen before the update still signs in ($($again.Status))"
    if ($admin) {
        $old = Invoke-Json '/training/api/login' @{ username = 'training.admin'; password = $admin.temporary_password }
        Assert ($old.Status -eq 401) 'the accounts were not put in again: the temporary password no longer does'
    }

    Write-Host 'A new video package replaces the one unzipped before'
    $stale = Join-Path $data 'videos\HC360-Training-Videos\9 An older package\w9-gone.mp4'
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $stale) | Out-Null
    [System.IO.File]::WriteAllText($stale, 'a video of an older package')
    $code = Invoke-Setup @('-ZipFolder', $zips)
    Assert ($code -eq 0) "the setup finished with the package again, every video in it (exit code $code)"
    Assert (-not (Test-Path -LiteralPath (Split-Path -Parent $stale))) 'nothing of the older package is left'
    Assert (-not (Test-Path -LiteralPath (Join-Path $data 'videos-incoming')) -and -not (Test-Path -LiteralPath (Join-Path $data 'videos-replaced'))) 'nor of the unzipping'
    Assert (Test-Path -LiteralPath (Join-Path $data 'Videos by department\OP\README.txt')) 'and the folders by department are made again'
    # The new videos were unzipped elsewhere and moved in, so they must have been opened to the portal again.
    $session = Get-SessionCookie (Invoke-Json '/training/api/login' @{ username = 'training.admin'; password = $newPassword })
    $video = Invoke-Request "/training/videos/$($ids[0]).mp4" @('-H', 'Range: bytes=0-4', '-H', "Cookie: hc360t=$session")
    Assert ($video.Status -eq 206 -and $video.Body -eq 'video') "the portal plays a video of the new package: $($video.Status) '$($video.Body)'"

    Write-Host 'What the setup refuses'
    $ErrorActionPreference = 'Continue'
    $inside = & $shell -NoProfile -ExecutionPolicy Bypass -File $setup -DataDir (Join-Path $repo 'training-data') -AccountsDir $accounts -Port $port -SkipTunnel 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $said = ConvertTo-Said $inside
    Assert ($code -ne 0 -and $said -match 'insidetherepository') "a data folder inside the repository (exit code $code)"
    Assert (-not (Test-Path -LiteralPath (Join-Path $repo 'training-data'))) 'and makes nothing there'
    # As in an administrator window, which does not see the drives mapped in the normal session: a letter not here.
    $unseen = @([char[]] ([int][char]'Q'..[int][char]'Z') | Where-Object { -not (Test-Path -LiteralPath "$($_):\") }) | Select-Object -First 1
    $ErrorActionPreference = 'Continue'
    $output = & $shell -NoProfile -ExecutionPolicy Bypass -File $setup -DataDir $data -AccountsDir $accounts -Port $port -SkipTunnel -ZipFolder "$($unseen):\HC360 videos" 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $said = ConvertTo-Said $output
    Assert ($code -ne 0 -and $said -match 'whichthiswindowdoesnotsee') "zips on a drive this window does not see ($($unseen):), named as such (exit code $code)"
    Assert ((Invoke-Request '/training').Status -eq 200) 'and the portal runs on, untouched'
    Assert ((Get-Content -LiteralPath $setup -Raw) -notmatch '-(ZipFolder|Roster) <') 'its messages give an example to type, not a <placeholder>'
    # A damaged package changes nothing: it is unzipped while the portal runs, before anything is stopped or replaced.
    $damaged = Join-Path $work 'damaged'
    New-Item -ItemType Directory -Force -Path $damaged | Out-Null
    [System.IO.File]::WriteAllBytes((Join-Path $damaged 'HC360-Training-Videos-part-1-of-1.zip'), [byte[]] (1..64))
    $known = Join-Path $data "videos\HC360-Training-Videos\1 Wave 1\$($ids[0]).mp4"
    $ErrorActionPreference = 'Continue'
    $output = & $shell -NoProfile -ExecutionPolicy Bypass -File $setup -DataDir $data -AccountsDir $accounts -Port $port -SkipTunnel -ZipFolder $damaged 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $said = ConvertTo-Said $output
    Assert ($code -ne 0 -and $said -match 'couldnotbeunzipped,sonothingwaschanged') "a damaged video package is refused (exit code $code)"
    Assert (Test-Path -LiteralPath $known) 'the videos unzipped before are still there'
    Assert ((Invoke-Request '/training').Status -eq 200) 'and the portal runs on'
    Assert (-not (Test-Path -LiteralPath (Join-Path $data 'videos-incoming'))) 'with nothing left half unzipped'

    # A folder the portal's account may change, made a junction (as a process of that account could), to a folder it
    # may not: the setup stops, and sets no rule through it.
    $portalTask | Disable-ScheduledTask | Out-Null
    $portalTask | Stop-ScheduledTask
    foreach ($process in (Get-PortalProcess)) { Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue; Wait-Process -Id $process.ProcessId -Timeout 15 -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
    $portalLogs = Join-Path $data 'logs\portal'
    $elsewhere = Join-Path $work 'not-the-portals'
    New-Item -ItemType Directory -Force -Path $elsewhere | Out-Null
    Rename-Item -LiteralPath $portalLogs -NewName 'portal-real'
    New-Item -ItemType Junction -Path $portalLogs -Target $elsewhere | Out-Null
    try {
        $ErrorActionPreference = 'Continue'
        $output = & $shell -NoProfile -ExecutionPolicy Bypass -File $setup -DataDir $data -AccountsDir $accounts -Port $port -SkipTunnel 2>&1
        $code = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        $said = ConvertTo-Said $output
        Assert ($code -ne 0 -and $said -match 'isalink') "a junction at logs\portal is refused (exit code $code)"
        Assert ($null -eq (Get-RightsOf $elsewhere $sids['HC360 training portal'])) 'and no rule is set where it leads'
    }
    finally {
        [System.IO.Directory]::Delete($portalLogs)
        Rename-Item -LiteralPath (Join-Path $data 'logs\portal-real') -NewName 'portal'
    }
}
catch {
    Assert $false "the checks stopped at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)"
}
finally {
    Write-Host 'The removal'
    $code = Invoke-Setup @('-Remove')
    Assert ($code -eq 0) "the removal finished (exit code $code)"
    foreach ($name in 'HC360 training portal', 'HC360 training tunnel', 'HC360 training backup') {
        Assert ($null -eq (Get-ScheduledTask -TaskPath $taskPath -TaskName $name -ErrorAction SilentlyContinue)) "the task '$name' is gone"
    }
    Assert (@(Get-PortalProcess).Count -eq 0) 'no portal process runs'
    Assert ((Invoke-Request '/training').Status -eq 0) 'nothing answers on the port'
    Assert (Test-Path -LiteralPath (Join-Path $data 'database\training.sqlite')) 'the database stays'
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    if ($testNode) { Remove-Item -LiteralPath $testNode -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($script:failures) { Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed.'
