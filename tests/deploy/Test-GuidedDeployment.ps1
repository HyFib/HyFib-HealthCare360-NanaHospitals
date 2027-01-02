<#
.SYNOPSIS
    Checks the guided installer (Invoke-HC360Deployment.ps1), in the PowerShell that runs this script. CI runs it in
    Windows PowerShell 5.1 and in PowerShell 7, the two the installers run in.

.DESCRIPTION
    Takes the functions from the script itself (running it would install HC360) and checks:
    - its steps, in the go-live checklist's order, for a live server and for the load test's server, each run by a
      function the script defines;
    - its record: written, read back, and the step it goes on from;
    - the release check, against SHA256SUMS.txt as Publish-HC360.ps1 writes it, and against the hospital bundle's
      prerequisites\SHA256SUMS.txt; a live server only from a release whose HC360 Desktop package the server verifies;
    - the bundle's PostgreSQL installer, given to Install-PostgreSQL.ps1 with the SHA-256 the operator compared;
    - the preflight report, as Test-HC360ServerNode.ps1 writes it;
    - what stops an installation, and what the checks after the installation and after the restart find;
    - the CA fingerprint, the same as Install-HC360Server.ps1's;
    - the test server's settings: demonstration data on, two-step verification off, the rest kept;
    - the workstation kit's commands, which parse and use only the installers' own parameters;
    - the scripts it runs, called with parameters they have;
    - the rollout profile a live server's new database starts with: the first wave's, beside it in the release or in
      the repository, unless one is named; none for the load test's server;
    - an update (-Mode Update): which of two builds is later, what stops it before it changes anything, how long it waits,
      and what it does when the new build does not run: the one before back, or, on a database the new one changed, the new
      one back in, and never a hospital left without HC360 unsaid;
    - that it removes nothing, and records no transcript (the installer's output shows the first administrator password).
    Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Get-ScriptAst([string] $Script) {
    $path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..\deploy\windows\$Script")).Path
    return [System.Management.Automation.Language.Parser]::ParseFile($path, [ref] $null, [ref] $null)
}

function Get-FunctionText([string] $Script, [string] $Name) {
    $found = @((Get-ScriptAst $Script).FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $false))
    if ($found.Count -ne 1) { throw "$Script no longer defines $Name." }
    return $found[0].Extent.Text
}

function Get-ScriptParameters([string] $Script) {
    return @((Get-ScriptAst $Script).ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath })
}

$functions = @('Get-DeploymentSteps', 'New-StepResult', 'New-DeploymentState', 'ConvertTo-RecordValue', 'Read-DeploymentState', 'Format-RecordTime', 'Save-DeploymentState',
    'Set-StepResult', 'Get-NextStep', 'Find-ReleaseSums', 'Test-ReleaseChecksums', 'Get-ReleaseCheckProblems',
    'Find-PrerequisiteSums', 'Get-PrerequisiteCheckProblems', 'Get-BundledPostgresInstaller', 'Test-DesktopSignedManifest', 'Get-DesktopSignatureProblem',
    'Read-PreflightReport', 'Get-PreflightVerdict', 'Get-PreflightAttention', 'Test-ComputerNameReady', 'Get-ComputerNameChangeProblem',
    'Get-InstallGuardProblems', 'ConvertTo-RuntimeVersion', 'Get-PostInstallProblems', 'Get-AfterRestartProblems',
    'Get-CertificateFingerprint', 'Format-Fingerprint', 'Set-TestServerSettings', 'New-WorkstationKitText', 'New-KitAcl', 'Get-ReleaseFolderProblem', 'Get-FinalPath', 'Initialize-NativeCalls', 'Get-LongPath', 'Test-UnsplitAdministrator', 'Get-GivenFolderProblem',
    'Get-SecondCopyParameters', 'Get-SecondCopyProblem', 'Get-RolloutProfileParameters',
    'ConvertTo-ProductBuild', 'Compare-ProductBuild', 'Get-HC360Setting', 'Get-InstalledServerKind', 'Get-UpdateProblems', 'Wait-UpdatedServer', 'Get-RunningBuildProblem',
    'Confirm-Operator', 'Get-NotRunningText', 'Restore-PreviousServer', 'Invoke-UpdateStep', 'Invoke-UpdateDesktopStep', 'Invoke-Update')
foreach ($name in $functions) { . ([scriptblock]::Create((Get-FunctionText 'Invoke-HC360Deployment.ps1' $name))) }
. ([scriptblock]::Create(((Get-FunctionText 'Install-HC360Server.ps1' 'Get-CertificateFingerprint') -replace '^function Get-CertificateFingerprint', 'function Get-InstallerFingerprint')))

Write-Host 'The steps follow the go-live checklist, each run by a function the script defines'
$live = @(Get-DeploymentSteps 'Live')
$test = @(Get-DeploymentSteps 'TestServer')
$liveIds = @($live | ForEach-Object { $_.Id })
$testIds = @($test | ForEach-Object { $_.Id })
Assert (($liveIds -join ',') -eq 'release,preflight,postgresql,guard,install,verify,restart,after-restart,kit,handover') "a live server's steps, in order (found: $($liveIds -join ', '))"
Assert (($testIds -join ',') -eq 'release,preflight,postgresql,guard,install,verify,handover') "the load test's server's steps, in order (found: $($testIds -join ', '))"
$defined = @((Get-ScriptAst 'Invoke-HC360Deployment.ps1').FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object { $_.Name })
$update = @(Get-DeploymentSteps 'Update')
Assert ((@($update | ForEach-Object { $_.Id }) -join ',') -eq 'server,release,update,verify,desktop,updater,handover') "an update's steps, in order (found: $(@($update | ForEach-Object { $_.Id }) -join ', '))"
Assert ((@($update | Where-Object { -not $_.Extra } | ForEach-Object { $_.Id }) -join ',') -eq 'server,release,update') 'of which only those up to HC360 itself stop it'
$missing = @(@($live) + @($test) + @($update) | Where-Object { $defined -notcontains $_.Action } | ForEach-Object { $_.Action } | Select-Object -Unique)
Assert ($missing.Count -eq 0) "each step's function is defined (missing: $($missing -join ', '))"

$root = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-guided-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $root | Out-Null
try {
    Write-Host 'The record is written, read back, and says which step to go on from'
    $statePath = Join-Path $root 'deployment-state.json'
    Assert ($null -eq (Read-DeploymentState $statePath)) 'no record yet reads as none'
    $state = New-DeploymentState 'Live' 'HC360-SRV'
    Assert ((Get-NextStep $live $state).Id -eq 'release') 'a new record starts at the first step'
    Set-StepResult $state 'release' 'done' 'Asha' 'checked'
    Set-StepResult $state 'preflight' 'failed' 'Asha' 'a Fail'
    $state['CaFingerprint'] = 'AB' * 32
    Save-DeploymentState $state $statePath
    $back = Read-DeploymentState $statePath
    Assert ($back['Mode'] -eq 'Live' -and $back['CaFingerprint'] -eq ('AB' * 32)) 'its mode and the CA fingerprint read back'
    Assert ($back['Steps']['release']['Status'] -eq 'done' -and $back['Steps']['release']['By'] -eq 'Asha') 'a step''s result, and who ran it, read back'
    Assert ((Get-NextStep $live $back).Id -eq 'preflight') 'it goes on from a step that failed'
    foreach ($step in $live) { Set-StepResult $back $step.Id 'done' 'Asha' '' }
    Assert ($null -eq (Get-NextStep $live $back)) 'nothing is left once every step is done'
    Set-StepResult $back 'restart' 'waiting' 'Asha' 'restarting'
    Assert ((Get-NextStep $live $back).Id -eq 'restart') 'it goes on from a step waiting for a restart'
    # PowerShell 7 reads a time written as text into a DateTime, Windows PowerShell 5.1 does not: both must read it as text.
    $asked = '2026-11-23T10:00:00.0000000+05:30'
    $back['RestartRequestedAt'] = $asked
    Save-DeploymentState $back $statePath
    $again = Read-DeploymentState $statePath
    $readBack = $again['RestartRequestedAt']
    $sameInstant = $readBack -is [string] -and ([datetimeoffset]::Parse($readBack, [System.Globalization.CultureInfo]::InvariantCulture)).UtcDateTime -eq ([datetimeoffset]::Parse($asked, [System.Globalization.CultureInfo]::InvariantCulture)).UtcDateTime
    Assert $sameInstant "a time reads back as text, for the same moment (found: $readBack, a $($readBack.GetType().Name))"
    Assert ($again['Steps']['release']['At'] -is [string]) 'and so does each step''s time'
    Assert ((Format-RecordTime '2026-11-23T10:05:00') -eq '2026-11-23 10:05' -and (Format-RecordTime 'not a time') -eq 'not a time') 'times are shown as yyyy-MM-dd HH:mm'

    Write-Host 'The release files are checked against SHA256SUMS.txt as Publish-HC360.ps1 writes it'
    $download = Join-Path $root 'download'
    $extracted = Join-Path $download 'HC360-Server-1.2.0-win-x64'
    $deploy = Join-Path $extracted 'deploy'
    New-Item -ItemType Directory -Force -Path $deploy | Out-Null
    Assert ($null -eq (Find-ReleaseSums $deploy)) 'none is found when there is none'
    foreach ($name in @('HC360-Server-1.2.0-win-x64.zip', 'HC360-Desktop-1.2.0-win-x64.zip', 'HC360-LabAgent-1.2.0-win-x64.zip')) {
        Set-Content -LiteralPath (Join-Path $download $name) -Value $name
    }
    # As the release writes it: the lower-case SHA-256, two spaces and the name; and a line for a file not downloaded.
    $lines = @(Get-ChildItem -LiteralPath $download -Filter '*.zip' | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name })
    $lines += ('{0}  {1}' -f ('0' * 64), 'HC360-Server-1.2.0-win-x64.cdx.json')
    Set-Content -LiteralPath (Join-Path $download 'SHA256SUMS.txt') -Value $lines -Encoding ASCII
    $sums = Find-ReleaseSums $deploy
    Assert ($sums -eq (Join-Path $download 'SHA256SUMS.txt')) 'it is found in the folder the release was downloaded to'
    $rows = @(Test-ReleaseChecksums $sums)
    Assert ($rows.Count -eq 4 -and @($rows | Where-Object { $_.Present -and $_.Matches }).Count -eq 3) 'the three packages match, and the file not downloaded is listed as not here'
    Assert (@(Get-ReleaseCheckProblems $rows -RequireDesktop).Count -eq 0) 'nothing stops a release whose files match'
    Set-Content -LiteralPath (Join-Path $download 'HC360-Desktop-1.2.0-win-x64.zip') -Value 'changed'
    $problems = @(Get-ReleaseCheckProblems @(Test-ReleaseChecksums $sums) -RequireDesktop)
    Assert ($problems.Count -eq 1 -and $problems[0] -match 'HC360-Desktop-1\.2\.0-win-x64\.zip does not match') "a changed file stops it (found: $($problems -join ' | '))"
    Remove-Item -LiteralPath (Join-Path $download 'HC360-Desktop-1.2.0-win-x64.zip')
    $problems = @(Get-ReleaseCheckProblems @(Test-ReleaseChecksums $sums) -RequireDesktop)
    Assert (@($problems | Where-Object { $_ -match 'Desktop''s package' }).Count -eq 1) 'a live server needs HC360 Desktop''s package beside it'
    Assert (@(Get-ReleaseCheckProblems @(Test-ReleaseChecksums $sums)).Count -eq 0) 'the load test''s server does not'

    Write-Host 'The hospital bundle''s installers are checked against prerequisites\SHA256SUMS.txt'
    Assert ($null -eq (Find-PrerequisiteSums $sums)) 'a release not in a bundle has none'
    Assert ($null -eq (Find-PrerequisiteSums $null)) 'nor does a package without SHA256SUMS.txt'
    $prerequisites = Join-Path $download 'prerequisites'
    New-Item -ItemType Directory -Force -Path $prerequisites | Out-Null
    foreach ($name in @('postgresql-17.9-1-windows-x64.exe', 'postgresql-17.10-1-windows-x64.exe', 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe')) {
        Set-Content -LiteralPath (Join-Path $prerequisites $name) -Value $name
    }
    $lines = @(Get-ChildItem -LiteralPath $prerequisites -Filter '*.exe' | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name })
    $lines += ('{0}  {1}' -f ('1' * 64), 'postgresql-16.12-1-windows-x64.exe')
    Set-Content -LiteralPath (Join-Path $prerequisites 'SHA256SUMS.txt') -Value $lines -Encoding ASCII
    $prerequisiteSums = Find-PrerequisiteSums $sums
    Assert ($prerequisiteSums -eq (Join-Path $prerequisites 'SHA256SUMS.txt')) 'the bundle''s is found beside the release''s'
    $prerequisiteRows = @(Test-ReleaseChecksums $prerequisiteSums)
    Assert (@(Get-PrerequisiteCheckProblems $prerequisiteRows).Count -eq 0) 'nothing stops installers that match, nor one listed but not here'
    $installer = Get-BundledPostgresInstaller $prerequisiteSums $prerequisiteRows '17'
    $expected = (Get-FileHash -LiteralPath (Join-Path $prerequisites 'postgresql-17.10-1-windows-x64.exe') -Algorithm SHA256).Hash
    Assert ($null -ne $installer -and $installer.File -eq 'postgresql-17.10-1-windows-x64.exe' -and $installer.Path -eq (Join-Path $prerequisites 'postgresql-17.10-1-windows-x64.exe')) "PostgreSQL 17's newest installer goes to Install-PostgreSQL.ps1 (found: $(if ($installer) { $installer.File }))"
    Assert ($null -ne $installer -and $installer.Sha256 -eq $expected) 'with the SHA-256 from prerequisites\SHA256SUMS.txt, which the operator compared with HyFib''s'
    Assert ($null -eq (Get-BundledPostgresInstaller $prerequisiteSums $prerequisiteRows '16')) 'none for a version listed but not here'
    Assert ($null -eq (Get-BundledPostgresInstaller $null $prerequisiteRows '17')) 'none without the bundle''s checksums'
    Set-Content -LiteralPath (Join-Path $prerequisites 'postgresql-17.10-1-windows-x64.exe') -Value 'changed'
    $prerequisiteRows = @(Test-ReleaseChecksums $prerequisiteSums)
    $problems = @(Get-PrerequisiteCheckProblems $prerequisiteRows)
    Assert ($problems.Count -eq 1 -and $problems[0] -match 'postgresql-17\.10-1-windows-x64\.exe does not match') "a changed installer stops the release check (found: $($problems -join ' | '))"
    $installer = Get-BundledPostgresInstaller $prerequisiteSums $prerequisiteRows '17'
    Assert ($null -ne $installer -and $installer.File -eq 'postgresql-17.9-1-windows-x64.exe') 'and is never given to Install-PostgreSQL.ps1'

    Write-Host 'A live server only from a release whose HC360 Desktop package the server verifies'
    $signedRows = @(
        [pscustomobject]@{ File = 'HC360-Desktop-1.2.0-win-x64.zip'; Present = $true; Matches = $true },
        [pscustomobject]@{ File = 'HC360-Desktop-1.2.0-win-x64.manifest.json'; Present = $true; Matches = $true },
        [pscustomobject]@{ File = 'HC360-Desktop-1.2.0-win-x64.manifest.sig'; Present = $true; Matches = $true })
    Assert (Test-DesktopSignedManifest $signedRows 'HC360-Desktop-1.2.0-win-x64.zip') 'a package with its manifest and signature, listed and matching, is a signed release''s'
    Assert (-not (Test-DesktopSignedManifest @($signedRows[0]) 'HC360-Desktop-1.2.0-win-x64.zip')) 'one without them is not (an unsigned build)'
    Assert (-not (Test-DesktopSignedManifest @($signedRows[0], $signedRows[1]) 'HC360-Desktop-1.2.0-win-x64.zip')) 'nor one with its manifest but no signature'
    $changed = @($signedRows[0], $signedRows[1], [pscustomobject]@{ File = 'HC360-Desktop-1.2.0-win-x64.manifest.sig'; Present = $true; Matches = $false })
    Assert (-not (Test-DesktopSignedManifest $changed 'HC360-Desktop-1.2.0-win-x64.zip')) 'nor one whose signature does not match SHA256SUMS.txt'
    Assert ($null -eq (Get-DesktopSignatureProblem $true 0 'HC360-Desktop-1.2.0-win-x64.zip is HC360 Desktop 1.2.0, signed by HyFib and unchanged')) 'a package the server verifies as signed with a key the release trusts'
    # Without its manifest, the server's check ends with exit code 1 ("missing"), as it did in the install test on Windows.
    $problem = Get-DesktopSignatureProblem $false 1 ''
    Assert ($null -ne $problem -and $problem -match 'not a signed release' -and $problem -match 'TestServer') "an unsigned build is refused as one, and the test server named instead (found: $problem)"
    $problem = Get-DesktopSignatureProblem $true 2 'Refused: signed with a key this release does not trust.'
    Assert ($null -ne $problem -and $problem -match 'not a signed release') 'a package signed with a key the release does not trust is refused'
    Assert ($null -ne (Get-DesktopSignatureProblem $true 1 'The file is in use.')) 'and one that could not be read'
    $releaseStep = (Get-FunctionText 'Invoke-HC360Deployment.ps1' 'Invoke-ReleaseStep')
    Assert ($releaseStep -match "\`$live = \`$Mode -eq 'Live' -or \(\`$Mode -eq 'Update' -and \`$script:UpdateFacts\.Kind -eq 'Live'\)" -and $releaseStep -match 'if \(\$live\) \{' -and $releaseStep -match 'desktop verify --package') 'the release step has the server verify the package for a live server, installed or updated'
    Assert ($releaseStep -match 'prerequisites\\SHA256SUMS\.txt' -and $releaseStep -match 'Get-PrerequisiteCheckProblems') 'and checks the bundle''s installers, whose values the operator compares too'
    Write-Host 'The health probes reach the server from Windows PowerShell 5.1'
    # In Windows PowerShell 5.1 a script block given as the certificate check runs on a thread with no PowerShell runspace,
    # so every request to the server failed, and the installer waited 3 minutes for a server that was up (the install
    # test, Test-BundleInstall.ps1). curl.exe asks instead.
    foreach ($probe in @(@('Invoke-HC360Deployment.ps1', 'Test-HealthReady'), @('Install-HC360Server.ps1', 'Test-ServerHealth'))) {
        $body = Get-FunctionText $probe[0] $probe[1]
        Assert ($body -match 'curl\.exe -CommandType Application' -and $body -match '-sk --ssl-no-revoke' -and $body -notmatch 'ServerCertificateValidationCallback') "$($probe[1]) ($($probe[0])) asks curl.exe in 5.1, and gives .NET Framework no script block as the certificate check"
    }
    $postgresStep = (Get-FunctionText 'Invoke-HC360Deployment.ps1' 'Invoke-PostgresStep')
    Assert ($postgresStep -match '-InstallerPath \$installer\.Path -InstallerSha256 \$installer\.Sha256') 'the PostgreSQL step gives Install-PostgreSQL.ps1 the bundle''s installer and its SHA-256'

    Copy-Item -LiteralPath (Join-Path $download 'SHA256SUMS.txt') -Destination $extracted
    Assert ((Find-ReleaseSums $deploy) -eq (Join-Path $extracted 'SHA256SUMS.txt')) 'one in the folder the package was extracted to comes first'

    Write-Host 'The preflight report is read as Test-HC360ServerNode.ps1 writes it'
    $addCheck = Get-FunctionText 'Test-HC360ServerNode.ps1' 'Add-Check'
    Assert ($addCheck -match 'Verdict = \$Verdict' -and $addCheck -match 'Check = \$Check' -and $addCheck -match 'Found = \$Found') 'the preflight still writes Verdict, Check and Found for each check'
    Assert ((Get-ScriptAst 'Test-HC360ServerNode.ps1').Extent.Text -match "'PostgreSQL wal_sync_method'") 'and still names its check "PostgreSQL wal_sync_method"'
    $report = [ordered]@{
        ReportVersion = 1; ComputerName = 'HC360-SRV'; Summary = [ordered]@{ Pass = 2; Warn = 1; Fail = 0; Unknown = 1; Info = 1 }
        Checks = @(
            [pscustomobject][ordered]@{ Verdict = 'Pass'; Area = 'Storage'; Check = 'PostgreSQL wal_sync_method'; Found = 'fsync'; Needed = 'fsync or fdatasync'; Note = '' },
            [pscustomobject][ordered]@{ Verdict = 'Warn'; Area = 'Hardware'; Check = 'Processor cores'; Found = '6 cores'; Needed = '8 cores'; Note = 'The load test decides' },
            [pscustomobject][ordered]@{ Verdict = 'Unknown'; Area = 'Storage'; Check = 'Disk write cache'; Found = 'Not read'; Needed = 'Off, or flushed at every commit'; Note = '' },
            [pscustomobject][ordered]@{ Verdict = 'Info'; Area = 'Network'; Check = 'Address'; Found = '10.0.5.10'; Needed = ''; Note = '' },
            [pscustomobject][ordered]@{ Verdict = 'Pass'; Area = 'Windows'; Check = 'Time zone'; Found = 'India Standard Time'; Needed = 'India Standard Time'; Note = '' })
    }
    $reportPath = Join-Path $root 'preflight.json'
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding UTF8
    $read = Read-PreflightReport $reportPath
    Assert ((Get-PreflightVerdict $read 'PostgreSQL wal_sync_method') -eq 'Pass') 'a check''s verdict is found by its name'
    Assert ($null -eq (Get-PreflightVerdict $read 'No such check')) 'a check the report does not have reads as none'
    $attention = @(Get-PreflightAttention $read | ForEach-Object { $_.Check })
    Assert (($attention -join ',') -eq 'Processor cores,Disk write cache') "Warn and Unknown need a decision, Pass and Info do not (found: $($attention -join ', '))"
    Assert ((Test-ComputerNameReady 'hc360-srv' 'HC360-SRV') -and -not (Test-ComputerNameReady 'DESKTOP-RMI9PCM' 'HC360-SRV')) 'the computer''s name must be the one the workstations will reach, in any case'
    Write-Host 'The server keeps the name the computer has'
    $guidedParam = @((Get-ScriptAst 'Invoke-HC360Deployment.ps1').ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'ComputerName' })[0]
    Assert ($null -ne $guidedParam -and "$($guidedParam.DefaultValue)" -eq '$env:COMPUTERNAME') "the server's name is this computer's own name unless given (found: $(if ($guidedParam) { $guidedParam.DefaultValue }))"
    Assert ((Get-ScriptAst 'Invoke-HC360Deployment.ps1').Extent.Text -notmatch 'Rename-Computer') 'the guided installer never asks for the computer to be renamed'
    # HC360-Setup.exe runs the guided installer with powershell.exe -File, where Windows PowerShell has no $PSScriptRoot
    # yet while it reads the parameters.
    $needRoot = @((Get-ScriptAst 'Invoke-HC360Deployment.ps1').ParamBlock.Parameters | Where-Object { $_.DefaultValue -and $_.DefaultValue.Extent.Text -match 'PSScriptRoot' } | ForEach-Object { $_.Name.VariablePath.UserPath })
    Assert ($needRoot.Count -eq 0) "no parameter's default needs `$PSScriptRoot, which a script run with -File does not have yet in Windows PowerShell (found: $($needRoot -join ', '))"
    $named = New-DeploymentState 'TestServer' 'DESKTOP-RMI9PCM'
    Assert ($null -eq (Get-ComputerNameChangeProblem $named 'DESKTOP-RMI9PCM')) 'the same name goes on'
    Assert ($null -eq (Get-ComputerNameChangeProblem $named 'desktop-rmi9pcm')) 'in any case, as Windows reads names'
    Set-StepResult $named 'preflight' 'done' 'IT' 'ok'
    Assert ($null -eq (Get-ComputerNameChangeProblem $named 'NANA-SERVER')) 'before HC360 is installed, a new name only replaces the recorded one'
    Set-StepResult $named 'install' 'done' 'IT' 'Installed'
    $problem = Get-ComputerNameChangeProblem $named 'NANA-SERVER'
    Assert ($null -ne $problem -and $problem -match 'named DESKTOP-RMI9PCM' -and $problem -match 'now named NANA-SERVER') "once HC360 is installed, a renamed computer stops it, and the name it had is named (found: $problem)"
    Assert ($null -eq (Get-ComputerNameChangeProblem (New-DeploymentState 'Live' '') 'NANA-SERVER')) 'a record without a name goes on'

    Write-Host 'An installation stops while anything of an earlier one is here'
    $clean = [pscustomobject]@{ ServiceExists = $false; DataFolder = 'C:\ProgramData\HyFib\HealthCare360'; DataFolderExists = $false; DatabaseExists = $false; SeedDemoData = $null }
    Assert (@(Get-InstallGuardProblems 'Live' $clean).Count -eq 0) 'nothing stops it on a clean machine'
    $cases = @(
        @{ Property = 'ServiceExists'; Value = $true; Pattern = 'installed here already'; About = 'the HC360 service' },
        @{ Property = 'DataFolderExists'; Value = $true; Pattern = 'data folder is here'; About = 'an earlier data folder' },
        @{ Property = 'DatabaseExists'; Value = $true; Pattern = 'hc360 database already'; About = 'an hc360 database' },
        @{ Property = 'DatabaseExists'; Value = $null; Pattern = 'could not be read'; About = 'a database that could not be read' },
        @{ Property = 'SeedDemoData'; Value = 'true'; Pattern = 'HC360_HealthCare360__SeedDemoData'; About = 'the demonstration-data variable' }
    )
    foreach ($case in $cases) {
        $facts = $clean.PSObject.Copy()
        $facts.($case.Property) = $case.Value
        $found = @(Get-InstallGuardProblems 'Live' $facts)
        Assert ($found.Count -eq 1 -and $found[0] -match $case.Pattern) "$($case.About) stops a live installation"
    }
    $withVariable = $clean.PSObject.Copy()
    $withVariable.SeedDemoData = 'true'
    Assert (@(Get-InstallGuardProblems 'TestServer' $withVariable).Count -eq 0) 'the demonstration-data variable does not stop the load test''s server'
    $service = $clean.PSObject.Copy()
    $service.ServiceExists = $true
    Assert ((@(Get-InstallGuardProblems 'Live' $service)[0]) -match 'Removing the test server') 'and the way to remove a test server is named'

    Write-Host 'The checks after the installation'
    $rule = { param($name, $networks) [pscustomobject]@{ Name = $name; Enabled = 'True'; Profile = $networks } }
    $good = [pscustomobject]@{
        ServiceStatus = 'Running'; ServiceStartType = 'Automatic'; SeedDemoData = $null
        FirewallRules = @((& $rule 'HC360 Server (HTTPS)' 'Domain, Private'), (& $rule 'HC360 Server (patient portal, HTTPS)' 'Domain, Private'), (& $rule 'HC360 Server discovery (mDNS)' 'Domain, Private'))
        InstalledRuntime = '10.0.15+f3c1a2b'; PackagedRuntime = '10.0.15+f3c1a2b'
        Ready = $true; ReadySeconds = 40; ReadyWaitSeconds = 600; LogFolder = 'C:\ProgramData\HyFib\HealthCare360\logs'
    }
    Assert (@(Get-PostInstallProblems 'Live' $good '10.0.15').Count -eq 0) 'nothing is wrong with a good installation'
    $delayed = $good.PSObject.Copy(); $delayed.ServiceStartType = 'AutomaticDelayedStart'
    Assert (@(Get-PostInstallProblems 'Live' $delayed '10.0.15').Count -eq 0) 'a delayed automatic start, as PowerShell 7 names it, is automatic'
    $bad = @(
        @{ Change = { param($f) $f.ServiceStatus = 'Stopped' }; Pattern = 'not Running'; About = 'a stopped service' },
        @{ Change = { param($f) $f.ServiceStartType = 'Manual' }; Pattern = 'not automatic'; About = 'a service started by hand' },
        @{ Change = { param($f) $f.FirewallRules = @($f.FirewallRules[0], $f.FirewallRules[1]) }; Pattern = 'has 2 rule'; About = 'a missing firewall rule' },
        @{ Change = { param($f) $f.FirewallRules = @((& $rule 'HC360 Server (HTTPS)' 'Any'), $f.FirewallRules[1], $f.FirewallRules[2]) }; Pattern = 'not Private and Domain only'; About = 'a rule for every network' },
        @{ Change = { param($f) $f.FirewallRules = @((& $rule 'HC360 Server (HTTPS)' 'Domain, Private, Public'), $f.FirewallRules[1], $f.FirewallRules[2]) }; Pattern = 'not Private and Domain only'; About = 'a rule for Public networks' },
        @{ Change = { param($f) $f.InstalledRuntime = '10.0.14+a'; $f.PackagedRuntime = '10.0.14+a' }; Pattern = 'older than 10\.0\.15'; About = 'a runtime older than 10.0.15' },
        @{ Change = { param($f) $f.PackagedRuntime = '10.0.16+b' }; Pattern = 'did not copy this release'; About = 'a program folder that is not this release''s' },
        @{ Change = { param($f) $f.SeedDemoData = 'true' }; Pattern = 'SeedDemoData is set'; About = 'the demonstration-data variable on a live server' },
        @{ Change = { param($f) $f.Ready = $false; $f.ReadySeconds = 600 }; Pattern = 'did not answer https://localhost:7360/health/ready within 10 minutes.*HealthCare360\\logs'; About = 'a service that runs but does not serve, as on the first install test on Windows' }
    )
    foreach ($case in $bad) {
        $facts = $good.PSObject.Copy()
        & $case.Change $facts
        $found = @(Get-PostInstallProblems 'Live' $facts '10.0.15')
        Assert (@($found | Where-Object { $_ -match $case.Pattern }).Count -eq 1) "$($case.About) is found (found: $($found -join ' | '))"
    }
    Assert ((ConvertTo-RuntimeVersion '10.0.15+3f1c') -eq [version] '10.0.15' -and $null -eq (ConvertTo-RuntimeVersion '') -and $null -eq (ConvertTo-RuntimeVersion 'not a version')) 'the runtime''s version is read from its product version'

    Write-Host 'The checks after the restart'
    $asked = (Get-Date).AddMinutes(-10).ToString('o')
    $task = { param($name, $result) [pscustomobject]@{ Name = $name; Present = $true; LastRunTime = ''; LastTaskResult = $result } }
    $after = [pscustomobject]@{
        LastBoot = (Get-Date).AddMinutes(-5).ToString('o'); ServiceStatus = 'Running'
        Tasks = @((& $task 'HC360 database watchdog' 0), (& $task 'HC360 certificate probe' 0))
        Adapters = @([pscustomobject]@{ Name = 'Ethernet'; AllowComputerToTurnOffDevice = 'Disabled' }, [pscustomobject]@{ Name = 'Wi-Fi'; AllowComputerToTurnOffDevice = 'Unsupported' })
    }
    Assert (@(Get-AfterRestartProblems $after $asked).Count -eq 0) 'nothing is wrong after a good restart'
    $restartCases = @(
        @{ Change = { param($f) $f.LastBoot = (Get-Date).AddMinutes(-20).ToString('o') }; Pattern = 'has not restarted'; About = 'a restart that did not happen' },
        @{ Change = { param($f) $f.ServiceStatus = 'Stopped' }; Pattern = 'did not start with Windows'; About = 'HC360 not started with Windows' },
        @{ Change = { param($f) $f.Tasks = @((& $task 'HC360 database watchdog' 267011), $f.Tasks[1]) }; Pattern = 'has not run yet'; About = 'a task that has not run yet' },
        @{ Change = { param($f) $f.Tasks = @($f.Tasks[0], (& $task 'HC360 certificate probe' 1)) }; Pattern = 'CA-ROLLOVER'; About = 'a certificate that needs attention' },
        @{ Change = { param($f) $f.Tasks = @($f.Tasks[0], [pscustomobject]@{ Name = 'HC360 certificate probe'; Present = $false; LastRunTime = $null; LastTaskResult = $null }) }; Pattern = 'is missing'; About = 'a missing task' },
        @{ Change = { param($f) $f.Adapters = @([pscustomobject]@{ Name = 'Ethernet'; AllowComputerToTurnOffDevice = 'Enabled' }) }; Pattern = 'turn these network cards off to save power: Ethernet'; About = 'a network card Windows may turn off' }
    )
    foreach ($case in $restartCases) {
        $facts = $after.PSObject.Copy()
        & $case.Change $facts
        $found = @(Get-AfterRestartProblems $facts $asked)
        Assert (@($found | Where-Object { $_ -match $case.Pattern }).Count -eq 1) "$($case.About) is found (found: $($found -join ' | '))"
    }

    Write-Host 'The CA fingerprint is the one Install-HC360Server.ps1 prints'
    $ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest('CN=HC360 test CA', $ecdsa, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $certificate = $request.CreateSelfSigned([DateTimeOffset]::Now.AddDays(-1), [DateTimeOffset]::Now.AddDays(30))
    # PEM, as the server writes the hospital CA (and serves it at /api/v1/system/ca-certificate).
    $caPath = Join-Path $root 'hc360-hospital-ca.crt'
    $pem = "-----BEGIN CERTIFICATE-----`n" + [Convert]::ToBase64String($certificate.RawData, [Base64FormattingOptions]::InsertLineBreaks) + "`n-----END CERTIFICATE-----`n"
    [System.IO.File]::WriteAllText($caPath, $pem)
    $expected = -join ([System.Security.Cryptography.SHA256]::Create().ComputeHash($certificate.RawData) | ForEach-Object { $_.ToString('X2') })
    Assert ((Get-CertificateFingerprint $caPath) -eq $expected) 'the SHA-256 of the certificate, read from a PEM file'
    Assert ((Get-CertificateFingerprint $caPath) -eq (Get-InstallerFingerprint $caPath)) 'the same as the installer''s'
    Assert ((Format-Fingerprint ('0123456789ABCDEF' * 4)) -eq ('0123 4567 89AB CDEF ' * 4).Trim()) 'printed in groups of four'

    Write-Host 'The test server''s settings: demonstration data on, two-step verification off, the rest kept'
    $settingsPath = Join-Path $root 'hc360.settings.json'
    Set-Content -LiteralPath $settingsPath -Encoding UTF8 -Value '{ "ConnectionStrings": { "Hospital": "dpapi:AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA", "HospitalOwner": "dpapi:AQAAAB==" }, "HealthCare360": { "FacilityCode": "NH", "Backup": { "Directory": "D:\\HC360-Backups", "Retain": [14, 8, 12] }, "Security": { "AccessTokenMinutes": 10 } } }'
    Set-TestServerSettings $settingsPath
    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    Assert ($settings.HealthCare360.SeedDemoData -eq $true) 'demonstration data is switched on'
    Assert ($settings.HealthCare360.Security.EnforceMfa -eq $false) 'two-step verification is switched off'
    Assert ($settings.HealthCare360.Security.AccessTokenMinutes -eq 10 -and $settings.HealthCare360.FacilityCode -eq 'NH') 'the other settings stay'
    Assert ($settings.ConnectionStrings.Hospital -eq 'dpapi:AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA' -and $settings.HealthCare360.Backup.Directory -eq 'D:\HC360-Backups') 'protected values and paths stay as they were'
    Assert (@($settings.HealthCare360.Backup.Retain).Count -eq 3) 'a list stays a list'
    Set-Content -LiteralPath $settingsPath -Encoding UTF8 -Value '{ "ConnectionStrings": { "Hospital": "dpapi:AQAA" } }'
    Set-TestServerSettings $settingsPath
    $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
    Assert ($settings.HealthCare360.SeedDemoData -eq $true -and $settings.HealthCare360.Security.EnforceMfa -eq $false) 'the sections are made where the file has none'

    # Review DK-1: the kit, and the CA fingerprint it names, is installed as Administrator on every workstation.
    # Review: START-HERE.txt's way by hand runs the guided installer without HC360-Setup.exe, so it checks the release's
    # folder itself before anything runs.
    Write-Host 'The guided installer runs nothing from a folder others may change'
    $userFolder = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-release-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $userFolder | Out-Null
    try {
        Set-Content -LiteralPath (Join-Path $userFolder 'SHA256SUMS.txt') -Value ''
        $problem = Get-ReleaseFolderProblem $userFolder
        Assert ($problem -match 'can be changed by someone other than administrators' -and $problem -match 'START-HERE\.txt') "a folder in the user's profile, which the user may change, is refused for that (found: $problem)"
        Assert ((Get-FinalPath $userFolder) -eq (Get-LongPath $userFolder)) 'a temporary folder, short names and all, is reached by its own path'
        Assert ((Get-LongPath 'C:\PROGRA~1') -eq 'C:\Program Files' -or -not (Test-Path 'C:\PROGRA~1')) 'short (8.3) names are written out before the paths are compared'
        Assert ($null -ne (Get-FinalPath $userFolder)) 'Windows tells where it finds the folder'
        $link = "$userFolder-link"
        cmd.exe /c mklink /J "$link" "$userFolder" | Out-Null
        try {
            $problem = Get-ReleaseFolderProblem $link
            Assert ($problem -match 'junction or a link') "a folder reached through a junction is refused (found: $problem)"
        }
        finally { if (Test-Path -LiteralPath $link) { [System.IO.Directory]::Delete($link) } }
        Assert ((Get-ReleaseFolderProblem '\\localhost\C$\HC360-Release') -match 'not on a fixed disk') 'and one on a share'
        # Review (PR #445): a record or kit folder of one's own inside the bundle would be taken for something added to it on
        # the run after the restart, so it is refused at once; outside the bundle, and the defaults, are not.
        $release = 'C:\HC360-Release\HC360-Hospital-1.0.0-win-x64-20261204-100000\HC360-Hospital-1.0.0-win-x64'
        $deployFolder = "$release\HC360-Server-1.0.0-win-x64\deploy"
        $inside = Get-GivenFolderProblem "$release\my-record" "$deployFolder\..\deployment-record" $release '-RecordDir'
        Assert ($inside -match '-RecordDir .* is inside the release''s folder' -and $inside -match 'Leave -RecordDir out') "a -RecordDir inside the bundle is refused at the start (found: $inside)"
        Assert ($null -ne (Get-GivenFolderProblem "$release\HC360-Server-1.0.0-win-x64\kit" "$deployFolder\..\workstation-kit" $release '-KitDir')) 'and so is a -KitDir inside the package'
        Assert ($null -eq (Get-GivenFolderProblem 'D:\HC360-Records\live' "$deployFolder\..\deployment-record" $release '-RecordDir')) 'a -RecordDir outside the bundle is used, on every run'
        Assert ($null -eq (Get-GivenFolderProblem "$release\HC360-Server-1.0.0-win-x64\deployment-record" "$deployFolder\..\deployment-record" $release '-RecordDir')) 'and the default, given by name, is too'
        $guided = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Invoke-HC360Deployment.ps1') -Raw
        $givenAt = $guided.IndexOf('Get-GivenFolderProblem $RecordDir')
        Assert ($givenAt -gt 0 -and $givenAt -lt $guided.IndexOf('New-Item -ItemType Directory -Force -Path $RecordDir, $EvidenceDir')) 'the guided installer checks them before it writes anything'
    }
    finally { Remove-Item -LiteralPath $userFolder -Recurse -Force }
    $guidedText = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Invoke-HC360Deployment.ps1') -Raw
    $checkAt = $guidedText.IndexOf('$folderProblem = Get-ReleaseFolderProblem $releaseFolder')
    Assert ($checkAt -gt 0 -and $checkAt -lt $guidedText.IndexOf('New-Item -ItemType Directory -Force -Path $RecordDir, $EvidenceDir')) 'it checks before it writes or runs anything'

    Write-Host 'Only administrators may change the workstation kit'
    $kitAcl = New-KitAcl
    $kitRules = @($kitAcl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier]))
    $kitWrites = [System.Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    $kitTrusted = @('S-1-5-32-544', 'S-1-5-18')
    Assert $kitAcl.AreAccessRulesProtected 'nothing is inherited from the folder above'
    Assert ($kitAcl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'Administrators own it'
    Assert (@($kitRules | Where-Object { $kitTrusted -notcontains $_.IdentityReference.Value -and ($_.FileSystemRights -band $kitWrites) }).Count -eq 0) 'nobody else may change it'
    Assert (@($kitRules | Where-Object { $_.IdentityReference.Value -eq 'S-1-5-32-545' }).Count -eq 1) 'users may read it, to copy it'
    $kitStep = Get-FunctionText 'Invoke-HC360Deployment.ps1' 'Invoke-KitStep'
    $protectAt = $kitStep.IndexOf('[System.IO.Directory]::CreateDirectory($KitDir, (New-KitAcl))')
    Assert ($protectAt -ge 0 -and $protectAt -lt $kitStep.IndexOf('Copy-Item')) 'the kit step makes the kit folder with those rights before it copies anything into it'
    # Review: a kit folder there already, someone else's at a -KitDir of theirs, is never adopted: it is renamed aside.
    Assert ($kitStep -match 'Rename-Item -LiteralPath \$KitDir' -and $kitStep -notmatch '/setowner' -and $kitStep -notmatch '/reset') 'a kit folder there already is renamed aside, not taken over'
    Assert ($kitStep -match 'ReparsePoint') 'and a link there is refused'
    $madeAt = $kitStep.IndexOf('$kitMine -notcontains $kitOwner')
    Assert ($madeAt -gt $protectAt -and $madeAt -lt $kitStep.IndexOf('Copy-Item')) 'and the folder it made is checked to be its own (making one there already does nothing) before anything goes in'

    Write-Host 'The workstation kit''s commands parse, and use only the installers'' own parameters'
    $fingerprint = 'AB12CD34' * 8
    $kit = New-WorkstationKitText 'https://HC360-SRV:7360/' $fingerprint 'HC360-SRV' '2026-11-23 10:00'
    Assert ($kit -match [regex]::Escape((Format-Fingerprint $fingerprint))) 'it carries the CA fingerprint in groups of four'
    Assert ($kit -match 'Test-NetConnection HC360-SRV -Port 7360') 'and the check that the workstation reaches the server'
    $commands = @($kit -split "`r?`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ -like '.\Install-*' })
    Assert ($commands.Count -eq 3) "it has three installation commands (found $($commands.Count))"
    $known = @{ 'Install-HC360Desktop.ps1' = @(Get-ScriptParameters 'Install-HC360Desktop.ps1'); 'Install-HC360LabAgent.ps1' = @(Get-ScriptParameters 'Install-HC360LabAgent.ps1') }
    foreach ($command in $commands) {
        $errors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($command, [ref] $null, [ref] $errors)
        $call = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true))[0]
        $script = Split-Path ($call.GetCommandName() -replace '\\', '/') -Leaf
        $unknown = @($call.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] -and $known[$script] -notcontains $_.ParameterName } | ForEach-Object { $_.ParameterName })
        Assert ($errors.Count -eq 0 -and $known.ContainsKey($script) -and $unknown.Count -eq 0) "$script's command parses, and its parameters exist (unknown: $($unknown -join ', '))"
    }
}
finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'The scripts it runs are called with parameters they have'
$guided = Get-ScriptAst 'Invoke-HC360Deployment.ps1'
$seen = @{}
$unknownParameters = @()
foreach ($call in $guided.FindAll({ param($node) $node -is [System.Management.Automation.Language.CommandAst] }, $true)) {
    $match = [regex]::Match($call.CommandElements[0].Extent.Text, '(Install-HC360Server|Install-PostgreSQL|Test-HC360ServerNode)\.ps1')
    if (-not $match.Success) { continue }
    $script = $match.Groups[1].Value + '.ps1'
    $seen[$script] = $true
    $parameters = @(Get-ScriptParameters $script)
    foreach ($parameter in @($call.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] })) {
        if ($parameters -notcontains $parameter.ParameterName) { $unknownParameters += "$script -$($parameter.ParameterName)" }
    }
}
Assert ($seen.Count -eq 3) "it runs Install-PostgreSQL.ps1, Test-HC360ServerNode.ps1 and Install-HC360Server.ps1 (found: $(@($seen.Keys) -join ', '))"
Assert ($unknownParameters.Count -eq 0) "every parameter it gives them exists (unknown: $($unknownParameters -join ', '))"

Write-Host 'The second copy of the backups: the hospital''s OneDrive folder by default, or a USB disk or NAS share (SRS BKS-01), with parameters the installer has'
$installerParameters = @(Get-ScriptParameters 'Install-HC360Server.ps1')
$defaults = @{}
foreach ($parameter in (Get-ScriptAst 'Invoke-HC360Deployment.ps1').ParamBlock.Parameters) {
    if ($parameter.DefaultValue) { $defaults[$parameter.Name.VariablePath.UserPath] = $parameter.DefaultValue.Extent.Text.Trim('''', '"') }
}
Assert ($defaults['SyncedBackupDir'] -eq 'D:\OneDrive - Nana Hospitals\HC360-Backups' -and $defaults['BackupStagingDir'] -eq 'D:\HC360-Staging' -and $defaults['OneDriveAccount'] -eq '$env:COMPUTERNAME\hc360backup' -and -not $defaults.ContainsKey('SecondaryBackupDir')) 'by default the hospital''s answer of 5 December 2026: its OneDrive folder, the staging folder on its drive and the hc360backup account, and no USB disk'
$synced = Get-SecondCopyParameters '' 'D:\OneDrive - Nana Hospitals\HC360-Backups' 'D:\HC360-Staging' 'SERVER\hc360backup'
Assert ($synced.Count -eq 3 -and $synced['SyncedBackupDir'] -eq 'D:\OneDrive - Nana Hospitals\HC360-Backups' -and $synced['BackupStagingDir'] -eq 'D:\HC360-Staging' -and $synced['OneDriveAccount'] -eq 'SERVER\hc360backup' -and -not $synced.ContainsKey('SecondaryBackupDir')) 'without -SecondaryBackupDir, the OneDrive folder, its staging folder and OneDrive''s account'
$disk = Get-SecondCopyParameters 'E:\HC360-Backups' 'D:\OneDrive - Nana Hospitals\HC360-Backups' 'D:\HC360-Staging' 'SERVER\hc360backup'
Assert ($disk.Count -eq 1 -and $disk['SecondaryBackupDir'] -eq 'E:\HC360-Backups') 'with it, the USB disk or NAS share alone, in place of the OneDrive folder'
$bare = Get-SecondCopyParameters '' 'D:\OneDrive\HC360-Backups' '' ''
Assert ($bare.Count -eq 1 -and $bare['SyncedBackupDir'] -eq 'D:\OneDrive\HC360-Backups') 'the staging folder and the account only when set: the installer has its own defaults for both'
$unknownSecondCopy = @(@($disk.Keys) + @($synced.Keys) | Where-Object { $installerParameters -notcontains $_ })
Assert ($unknownSecondCopy.Count -eq 0) "Install-HC360Server.ps1 has each of them (unknown: $($unknownSecondCopy -join ', '))"
Assert ($null -eq (Get-SecondCopyProblem $false '' @() 'D:\OneDrive - Nana Hospitals\HC360-Backups')) 'the defaults go'
Assert ($null -eq (Get-SecondCopyProblem $false '' @('SyncedBackupDir', 'BackupStagingDir', 'OneDriveAccount') 'D:\OneDrive\HC360-Backups')) 'another OneDrive folder, with its staging folder and account, goes'
Assert ($null -eq (Get-SecondCopyProblem $true 'E:\HC360-Backups' @() 'D:\OneDrive - Nana Hospitals\HC360-Backups')) 'a USB disk or NAS share given alone goes'
Assert ($null -ne (Get-SecondCopyProblem $true 'E:\HC360-Backups' @('SyncedBackupDir') 'D:\OneDrive\HC360-Backups')) 'both kinds of second copy given are refused'
Assert ($null -ne (Get-SecondCopyProblem $true 'E:\HC360-Backups' @('BackupStagingDir') 'D:\OneDrive - Nana Hospitals\HC360-Backups')) 'a USB disk with a staging folder is refused'
Assert ($null -ne (Get-SecondCopyProblem $true 'E:\HC360-Backups' @('OneDriveAccount') 'D:\OneDrive - Nana Hospitals\HC360-Backups')) 'a USB disk with OneDrive''s account is refused'
Assert ($null -ne (Get-SecondCopyProblem $true '' @() 'D:\OneDrive - Nana Hospitals\HC360-Backups')) 'an empty -SecondaryBackupDir is refused'
Assert ($null -ne (Get-SecondCopyProblem $false '' @('SyncedBackupDir') '')) 'an empty -SyncedBackupDir, with no USB disk or NAS share, is refused'

Write-Host 'The rollout profile: the first wave''s for a live server''s new database, none for the load test''s server'
$rolloutRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-rollout-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    $released = Join-Path $rolloutRoot 'release\deploy'
    $repository = Join-Path $rolloutRoot 'repository\deploy'
    $empty = Join-Path $rolloutRoot 'empty\deploy'
    foreach ($folder in @((Join-Path $released 'rollout\nana-theni'), (Join-Path $repository 'rollout\nana-theni'), (Join-Path $repository 'windows'), $empty)) {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
    }
    Set-Content -LiteralPath (Join-Path $released 'rollout\nana-theni\wave-0.json') -Value '{}' -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $repository 'rollout\nana-theni\wave-0.json') -Value '{}' -Encoding ASCII
    $fromRelease = Get-RolloutProfileParameters 'Live' $false '' $released
    Assert ($null -ne $fromRelease -and $fromRelease['RolloutProfile'] -eq [System.IO.Path]::GetFullPath((Join-Path $released 'rollout\nana-theni\wave-0.json'))) 'a live server: the first wave''s, beside it in the release''s deploy folder'
    $fromRepository = Get-RolloutProfileParameters 'Live' $false '' (Join-Path $repository 'windows')
    Assert ($null -ne $fromRepository -and $fromRepository['RolloutProfile'] -eq [System.IO.Path]::GetFullPath((Join-Path $repository 'rollout\nana-theni\wave-0.json'))) 'or in the repository''s deploy\rollout'
    Assert ($null -eq (Get-RolloutProfileParameters 'Live' $false '' $empty)) 'none there: the install step stops, rather than start a live server with every department on'
    $named = Get-RolloutProfileParameters 'Live' $true 'E:\wave-1.json' $released
    Assert ($named.Count -eq 1 -and $named['RolloutProfile'] -eq 'E:\wave-1.json') 'the one named, when one is'
    Assert ((Get-RolloutProfileParameters 'Live' $true '' $released).Count -eq 0) '-RolloutProfile '''' names none: every switch at its default'
    Assert ((Get-RolloutProfileParameters 'TestServer' $false '' $released).Count -eq 0) 'none for the load test''s server, whose journeys need every department'
    $unknownRollout = @(@($fromRelease.Keys) | Where-Object { $installerParameters -notcontains $_ })
    Assert ($unknownRollout.Count -eq 0) "Install-HC360Server.ps1 has it (unknown: $($unknownRollout -join ', '))"
}
finally {
    Remove-Item -LiteralPath $rolloutRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'An update: which build is later'
$commitOne = '6e621244edf96996ebb6cd76b8b7b55c1e002732'
$commitTwo = '86afd99511aa99940fa606d09fedcf46aa009311'
function New-Build([string] $Text) { return (ConvertTo-ProductBuild $Text) }
$read = New-Build "1.0.0+build.83.$commitOne"
Assert ($read.Version -eq '1.0.0' -and $read.Build -eq 83 -and $read.Commit -eq $commitOne -and $read.Text -eq '1.0.0 (build 83)') "a release build's version, number and commit are read apart (found: $($read.Text), $($read.Commit))"
$read = New-Build "1.0.0-rc.1+$commitOne"
Assert ($read.Version -eq '1.0.0-rc.1' -and $null -eq $read.Build -and $read.Commit -eq $commitOne -and $read.Text -eq '1.0.0-rc.1') 'and a build''s made without a number'
Assert ((New-Build '1.0.0+build.83').Build -eq 83 -and $null -eq (New-Build '1.0.0+build.83').Commit -and (New-Build '1.0.0').Version -eq '1.0.0') 'with or without a commit'
Assert ($null -eq (New-Build '') -and $null -eq (New-Build 'not a version')) 'and none from what is no version'
$order = @(
    @("1.0.0+build.83.$commitOne", "1.0.0+build.84.$commitTwo", 'newer', 'a higher number'),
    @("1.0.0+build.84.$commitOne", "1.0.0+build.83.$commitTwo", 'older', 'a lower one'),
    @("1.0.0+build.83.$commitOne", "1.0.0+build.83.$commitOne", 'same', 'the same'),
    @("1.0.0+build.90.$commitOne", "1.0.0-rc.1+build.95.$commitTwo", 'newer', 'a release candidate''s later number, after builds of its release'),
    @("1.0.0+$commitTwo", "1.0.0+build.83.$commitOne", 'newer', 'a build with a number, over one from before builds had them'),
    @("1.0.0+build.83.$commitOne", "1.0.0+$commitTwo", 'older', 'one without, over one with'),
    @("1.0.0+$commitOne", "1.0.0+$commitOne", 'same', 'the same commit without a number'),
    @("1.0.0+$commitOne", "1.0.0+$commitTwo", 'unknown', 'two commits without numbers'),
    @("1.0.0+$commitOne", "1.1.0+$commitTwo", 'newer', 'a higher version without numbers'),
    @("1.1.0+$commitOne", "1.0.0+$commitTwo", 'older', 'a lower version without numbers'))
foreach ($case in $order) {
    $found = Compare-ProductBuild (New-Build $case[0]) (New-Build $case[1])
    Assert ($found -eq $case[2]) "$($case[3]): $($case[2]) (found: $found)"
}

Write-Host 'An update: the live server or a test server, from its settings'
$sections = '{ "HealthCare360": { "SeedDemoData": true, "Role": "all", "Backup": { "Directory": "D:\\B" } } }' | ConvertFrom-Json
$oneKey = '{ "HealthCare360:SeedDemoData": "true", "HealthCare360": { "HttpsPort": 8443 } }' | ConvertFrom-Json
$liveSettings = '{ "HealthCare360": { "SeedDemoData": false } }' | ConvertFrom-Json
Assert ((Get-HC360Setting $sections 'HealthCare360:Backup:Directory') -eq 'D:\B' -and (Get-HC360Setting $oneKey 'HealthCare360:HttpsPort') -eq 8443) 'a setting is found by its path'
Assert ($null -eq (Get-HC360Setting $sections 'HealthCare360:Role:Name') -and $null -eq (Get-HC360Setting $sections 'Other:Role') -and $null -eq (Get-HC360Setting $null 'HealthCare360:Role')) 'and none where there is none'
Assert ((Get-InstalledServerKind $sections $null) -eq 'TestServer' -and (Get-InstalledServerKind $oneKey $null) -eq 'TestServer') 'demonstration data in the settings file: a test server'
Assert ((Get-InstalledServerKind $liveSettings 'true') -eq 'TestServer' -and (Get-InstalledServerKind $sections 'false') -eq 'Live') 'the machine variable comes before the file, as HC360 reads them'
Assert ((Get-InstalledServerKind $liveSettings $null) -eq 'Live' -and (Get-InstalledServerKind $null $null) -eq 'Live') 'and anything else is the live server, which takes only a signed release'

Write-Host 'An update: what stops it before anything changes'
$ready = [pscustomobject]@{
    ServiceExists = $true; ServiceStatus = 'Running'; ServiceStartType = 'Automatic'; InstallDir = 'C:\Program Files\HyFib\HealthCare360\Server'
    Installed = (New-Build "1.0.0+$commitTwo"); Package = (New-Build "1.0.0+build.83.$commitOne"); Direction = 'newer'; Kind = 'TestServer'; Role = 'all'; SharedDirectory = ''; HttpsPort = 7360
    SettingsProblem = $null; FreeBytes = 50GB; NeededBytes = 2GB
}
Assert (@(Get-UpdateProblems $ready).Count -eq 0) 'nothing stops a newer build on a server of its own'
$stops = @(
    @{ Change = { param($f) $f.ServiceExists = $false }; Pattern = 'not installed on this computer'; About = 'no HC360 here' },
    @{ Change = { param($f) $f.Installed = $null }; Pattern = 'by hand'; About = 'program files that are not where the installer puts them' },
    @{ Change = { param($f) $f.Package = $null }; Pattern = 'package''s build'; About = 'a package that does not say its build' },
    @{ Change = { param($f) $f.ServiceStartType = 'Disabled' }; Pattern = 'warm standby'; About = 'a warm standby' },
    @{ Change = { param($f) $f.ServiceStartType = 'Manual' }; Pattern = '-NoStart'; About = 'a server installed with -NoStart' },
    @{ Change = { param($f) $f.Role = 'api' }; Pattern = 'one of several'; About = 'one server of several' },
    @{ Change = { param($f) $f.SharedDirectory = '\\files\hc360' }; Pattern = 'one of several \(they share'; About = 'one of several that each do everything (role all), by the folder they share' },
    @{ Change = { param($f) $f.Direction = 'older' }; Pattern = 'never goes back'; About = 'an older build' },
    @{ Change = { param($f) $f.SettingsProblem = 'Invalid JSON' }; Pattern = 'settings file cannot be read'; About = 'settings that cannot be read' },
    @{ Change = { param($f) $f.FreeBytes = 1GB }; Pattern = 'not enough room'; About = 'too little free space' })
foreach ($case in $stops) {
    $facts = $ready.PSObject.Copy()
    & $case.Change $facts
    $found = @(Get-UpdateProblems $facts)
    Assert ($found.Count -eq 1 -and $found[0] -match $case.Pattern) "$($case.About) (found: $($found -join ' | '))"
}
foreach ($direction in 'same', 'unknown') {
    $facts = $ready.PSObject.Copy(); $facts.Direction = $direction
    Assert (@(Get-UpdateProblems $facts).Count -eq 0) "a build that is $direction does not: the update step tells"
}

Write-Host 'An update: how long it waits for the new build'
$script:looks = 0
$waited = Wait-UpdatedServer { $script:looks++; [pscustomobject]@{ Ready = $script:looks -ge 3; Status = 'Running'; ProcessId = 41 } } 1 0
Assert ($waited.Ready -and $script:looks -eq 3) 'until it answers'
$script:looks = 0
$waited = Wait-UpdatedServer { $script:looks++; [pscustomobject]@{ Ready = $false; Status = 'Running'; ProcessId = $script:looks } } 1 0
Assert (-not $waited.Ready -and $script:looks -eq 5 -and $waited.Reason -match 'each time Windows starts it') 'not on, when it ends each time it starts'
$waited = Wait-UpdatedServer { [pscustomobject]@{ Ready = $false; Status = 'Running'; ProcessId = 41 } } 0 0
Assert (-not $waited.Ready -and $waited.Reason -match 'did not answer within 0 minutes') 'and no longer than it is given'
Assert ($null -eq (Get-RunningBuildProblem ([pscustomobject]@{ Version = '1.0.0'; Build = 83 }) $ready.Package)) 'the build that answers is the package''s'
Assert ((Get-RunningBuildProblem ([pscustomobject]@{ Version = '1.0.0'; Build = $null }) $ready.Package) -match 'answers as 1\.0\.0, not as 1\.0\.0 \(build 83\)') 'one that says no number, the build before, is not'
Assert ($null -ne (Get-RunningBuildProblem $null $ready.Package)) 'nor one that says nothing'

Write-Host 'An update: the new build, or the one before back, or said plainly'
# The server as the update sees it: whose program files are in, whether they run, and what was done to them, in order.
$PreviousDir = 'previous'; $InstallDir = 'installed'; $PackageServerDir = 'package'; $DataDir = 'data'; $UpdateMinutes = 30
$script:HttpsPort = 7360
function Copy-ProgramFiles([string] $From, [string] $To) {
    $script:done.Add("copy $From")
    if ($To -ne 'installed') { return }
    if ($script:copyFails -and $From -eq 'previous') { throw 'A file is in use.' }
    $script:files = if ($From -eq 'previous') { 'before' } else { 'new' }
}
function Test-SameProgramFiles([string] $One, [string] $Other) { return $script:files -eq 'before' }
function Test-HealthReady([int] $Port) { return $script:runs[$script:files] }
function Read-ServerNow { throw 'Wait-UpdatedServer is given what it sees here.' }
function Wait-UpdatedServer([scriptblock] $Read, [int] $Minutes) { return [pscustomobject]@{ Ready = $script:runs[$script:files]; Seconds = 5; Reason = 'it ends each time Windows starts it' } }
function Get-RunningBuild([int] $Port) { if ($script:files -eq 'new') { return [pscustomobject]@{ Version = '1.0.0'; Build = 83 } } else { return [pscustomobject]@{ Version = '1.0.0'; Build = $null } } }
function Stop-HC360 { $script:done.Add('stop') }
function Start-HC360 { $script:done.Add('start'); if ($script:secondStart -and $script:files -eq 'new') { $script:runs['new'] = $true } }
function Invoke-ServerUpgrade {
    $script:done.Add('install')
    if ($script:installerSays) { throw $script:installerSays }
    $script:files = 'new'
}
function Write-Step([string] $Message) { }
function Invoke-Case([bool] $NewRuns, [bool] $BeforeRunsAfter, [string] $InstallerSays, [bool] $CopyFails, [bool] $SecondStart) {
    $script:done = New-Object System.Collections.Generic.List[string]
    $script:files = 'before'
    $script:runs = @{ before = $BeforeRunsAfter; new = $NewRuns }
    $script:installerSays = $InstallerSays; $script:copyFails = $CopyFails; $script:secondStart = $SecondStart
    $script:UpdateFacts = $ready
    return (Invoke-UpdateStep 3>$null)
}
$result = Invoke-Case $true $true '' $false $false
Assert ($result.Status -eq 'done' -and $script:files -eq 'new' -and ($script:done -join ', ') -eq 'copy installed, install' -and $result.Note -match 'runs 1\.0\.0 \(build 83\)') "the new build runs: the one before is kept first, then the installer runs ($($script:done -join ', '))"
$result = Invoke-Case $false $true '' $false $false
Assert ($result.Status -eq 'failed' -and $script:files -eq 'before' -and ($script:done -join ', ') -eq 'copy installed, install, stop, copy previous, start' -and $result.Note -match 'is back and runs') "the new build does not run: the one before is put back and started ($($result.Note))"
$result = Invoke-Case $false $true 'Give -SecondaryBackupDir a full path.' $false $false
Assert ($result.Status -eq 'failed' -and $script:files -eq 'before' -and $script:done -notcontains 'stop' -and $result.Note -match 'was not changed') "the installer refuses before it changes anything: HC360 is not stopped ($($result.Note))"
$result = Invoke-Case $false $false '' $false $false
Assert ($result.Status -eq 'failed' -and $script:files -eq 'new' -and $result.Note -match '^HC360 IS NOT RUNNING' -and $result.Note -match 'Going back') "neither runs, the database being the new build's: the new one goes back in, and the message opens with it ($($result.Note.Substring(0, 60)))"
$result = Invoke-Case $false $false '' $false $true
Assert ($result.Status -eq 'done' -and $script:files -eq 'new' -and $result.Note -match 'at its second start') 'the new build runs at its second start: updated'
$result = Invoke-Case $false $true '' $true $false
Assert ($result.Status -eq 'failed' -and $result.Note -match '^HC360 IS NOT RUNNING' -and $result.Note -match 'A file is in use') 'putting the one before back fails: said, with where its files are'
$same = $ready.PSObject.Copy(); $same.Direction = 'same'
$script:done = New-Object System.Collections.Generic.List[string]; $script:files = 'new'; $script:runs = @{ before = $true; new = $true }; $script:UpdateFacts = $same
$result = Invoke-UpdateStep
Assert ($result.Status -eq 'done' -and $script:done.Count -eq 0 -and $result.Note -match 'already') 'the build that runs already: nothing is touched, and HC360 does not stop'

Write-Host 'An update: HC360 Desktop on this computer, and who must open it again'
& {
    $folder = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-guided-desktop-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $DesktopDir = Join-Path $folder 'installed'
    $script:UpdateFacts = $ready
    function Find-ReleaseSums { return (Join-Path $folder 'SHA256SUMS.txt') }
    function Test-ReleaseChecksums { return [pscustomobject]@{ File = 'HC360-Desktop-1.0.0-win-x64.zip'; Present = $true; Matches = $true } }
    function Get-ProgramBuild { if (Test-Path -LiteralPath (Join-Path $DesktopDir 'updated.txt')) { return $ready.Package } else { return $ready.Installed } }
    New-Item -ItemType Directory -Path $DesktopDir, (Join-Path $folder 'package') | Out-Null
    try {
        Assert ((Invoke-UpdateDesktopStep).Note -match 'not installed on this computer') 'not installed here: nothing to do'
        # A package whose installer only leaves a mark.
        Set-Content -LiteralPath (Join-Path $folder 'package\Install-HC360Desktop.ps1') -Value "param([switch] `$StartWithWindows) Set-Content -LiteralPath '$(Join-Path $DesktopDir 'updated.txt')' -Value 'updated'" -Encoding UTF8
        Compress-Archive -Path (Join-Path $folder 'package\*') -DestinationPath (Join-Path $folder 'HC360-Desktop-1.0.0-win-x64.zip')
        Set-Content -LiteralPath (Join-Path $DesktopDir 'HC360Desktop.exe') -Value 'x'
        $result = Invoke-UpdateDesktopStep
        Assert ($result.Status -eq 'done' -and $result.Note -match 'is 1\.0\.0 \(build 83\)' -and $result.Note -match 'closed it for everyone who had it open here.*ask them to open it again') "updated: it says that everyone's was closed, and must be opened again ($($result.Note))"
        $result = Invoke-UpdateDesktopStep
        Assert ($result.Status -eq 'done' -and $result.Note -match 'already' -and $result.Note -notmatch 'closed') 'the build that is there already: nobody''s was closed'
    }
    finally { Remove-Item -LiteralPath $folder -Recurse -Force }
}

Write-Host 'An update: one question, then every step'
$script:Operator = 'HOSPITAL\it'
$script:DeploymentState = New-DeploymentState 'Update' 'HC360-SRV'
function Save-DeploymentState($State, [string] $Path) { }
function Step-Good { $script:ran.Add('good'); return (New-StepResult 'done' 'Good.') }
function Step-Bad { $script:ran.Add('bad'); return (New-StepResult 'failed' 'Bad.') }
function Step-Throws { $script:ran.Add('throws'); throw 'It broke.' }
function New-TestStep([string] $Id, [string] $Action, [bool] $Extra) { return [pscustomobject]@{ Id = $Id; Title = $Id; Checklist = '-'; Action = $Action; Extra = $Extra } }
$script:ran = New-Object System.Collections.Generic.List[string]
$Confirmed = $false
function Read-Host { return 'no' }
$code = Invoke-Update @((New-TestStep 'a' 'Step-Good' $false)) 'x'
Assert ($code -eq 1 -and $script:ran.Count -eq 0) 'without a YES nothing runs'
$Confirmed = $true
$code = Invoke-Update @((New-TestStep 'a' 'Step-Good' $false), (New-TestStep 'b' 'Step-Throws' $false), (New-TestStep 'c' 'Step-Good' $true)) 'x' 3>$null
Assert ($code -eq 1 -and ($script:ran -join ',') -eq 'good,throws' -and $script:DeploymentState['Steps']['b']['Note'] -eq 'It broke.') "a step up to HC360 itself that fails stops it, exit code 1 (ran: $($script:ran -join ','))"
$script:ran.Clear()
$code = Invoke-Update @((New-TestStep 'a' 'Step-Good' $false), (New-TestStep 'b' 'Step-Bad' $true), (New-TestStep 'c' 'Step-Good' $true)) 'x' 3>$null
Assert ($code -eq 0 -and ($script:ran -join ',') -eq 'good,bad,good' -and $script:DeploymentState['Steps']['b']['Status'] -eq 'failed') 'one after it does not: HC360 is updated, exit code 0, and what is left is recorded'

Write-Host 'What an update keeps and adds goes with the uninstaller'
$guidedPaths = (Get-ScriptAst 'Invoke-HC360Deployment.ps1').Extent.Text
$uninstaller = (Get-ScriptAst 'Uninstall-HC360Server.ps1').Extent.Text
foreach ($name in 'HyFib\HC360 Update', 'Start Menu\Programs\Update HealthCare360.lnk') {
    Assert ($guidedPaths.Contains($name) -and $uninstaller.Contains($name)) "$name"
}
Assert ($guidedPaths.Contains('HyFib\HealthCare360\Server.previous') -and $uninstaller.Contains('.previous"')) 'and the program files of the build before'

Write-Host 'It removes nothing, and records no transcript'
$text = $guided.Extent.Text
foreach ($forbidden in @('dropdb', 'dropuser', 'DROP DATABASE', 'DROP ROLE', 'Uninstall-HC360Server', 'RemoveData', 'Remove-NetFirewallRule', 'Unregister-ScheduledTask', 'sc.exe delete')) {
    Assert ($text -notmatch [regex]::Escape($forbidden)) "it never runs $forbidden"
}
$removals = @([regex]::Matches($text, 'Remove-Item[^\r\n]*') | ForEach-Object { $_.Value } | Where-Object { $_ -notmatch 'Env:\\PGPASSWORD' })
Assert ($removals.Count -eq 0) "it removes nothing but the password it puts in its own environment (found: $($removals -join ' | '))"
Assert ($text -notmatch 'Start-Transcript') 'it keeps no transcript, which would hold the first administrator password the installer shows'

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
