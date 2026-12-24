#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs HC360 from a hospital bundle on a new Windows machine, the way the go-live checklist installs the server, and
    checks the result. CI runs it on a fresh GitHub-hosted runner (.github/workflows/install-test.yml).

.DESCRIPTION
    NEVER RUN IT ON A HOSPITAL MACHINE. It removes the machine's PostgreSQL first, so that PostgreSQL comes from the
    bundle as on a new server, then installs HC360 and HC360 Desktop, and removes HC360 again. It refuses to run anywhere
    but a GitHub-hosted runner.

    The operator's answers to the guided installer are given by this script (a Read-Host of its own), and every other
    command is the one START-HERE.txt, the guided installer and LOAD-TESTS.md give. In order:
      1. runs HC360-Setup from the bundle, as START-HERE.txt says, with -Plan: it must ask Windows for Administrator
         rights (its manifest), check the server package against SHA256SUMS.txt, extract it inside the bundle, and start
         the guided installer, for a test server when the bundle is unsigned;
      2. runs the guided installer for a live server from the bundle, in a record of its own: an unsigned bundle must
         stop at its first step, the release check, with nothing installed;
      3. removes the runner's own PostgreSQL, and gives the machine the time zone and network profile the checklist
         asks for (C3, C5);
      4. runs the guided installer for the test server (-Mode TestServer), the load test's server of checklist E1. Its
         preflight fails on a CI machine for want of a server's hardware: when those are its only
         failures, the step is recorded as done, with them in its note, and the guided installer runs again from the
         next step, as an operator does once the record says why;
      5. checks the server: every step done, HC360 running and starting with Windows, /health/ready, the hospital CA the
         server hands out against the fingerprint in the record, the scheduled tasks, the firewall rules, the version,
         and the installers the bundle carries as signed by EnterpriseDB and Microsoft;
      6. installs HC360 Desktop as START-HERE.txt says for a trial workstation, and checks it;
      7. updates that server, given the next build's bundle (-NextBundleRoot): first from a copy whose settings stop HC360 as
         it starts, which must end with the build before back and running; then from the zip, as a hospital downloads it,
         with HC360-Setup beside it: a wrong SHA-256 must change nothing, the right one updates the server and HC360
         Desktop; then once more from the Start menu's program, which finds nothing to change;
      8. removes the test server as LOAD-TESTS.md says ("Removing the test server"), and runs the guided installer's
         guard step again: it must find nothing left of it.
    Exit code 1 when a check fails. The records, the preflight reports and, when a step fails, the logs go to
    -EvidenceDir for the workflow to keep. They hold no password.
#>
[CmdletBinding()]
param(
    # The folder New-HC360HospitalBundle.ps1 made the bundle in (its -OutputDir).
    [Parameter(Mandatory)] [string] $BundleRoot,
    # The folder the next build's bundle was made in, to update the server to. Without it the update is not tested.
    [string] $NextBundleRoot,
    # Where the records and logs are copied.
    [string] $EvidenceDir = (Join-Path ([System.IO.Path]::GetTempPath()) 'hc360-install-test-evidence')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This test removes PostgreSQL and installs HC360 on the machine it runs on: it runs only on a GitHub-hosted runner, never on a hospital machine.'
}

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}
function Write-Part([string] $Message) { Write-Host ''; Write-Host "=== $Message" -ForegroundColor Cyan }

# The guided installer's own functions for its record and the CA fingerprint, so that this script reads and writes the
# record exactly as it does.
$guidedPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Invoke-HC360Deployment.ps1')).Path
$guidedAst = [System.Management.Automation.Language.Parser]::ParseFile($guidedPath, [ref] $null, [ref] $null)
foreach ($name in 'ConvertTo-RecordValue', 'Read-DeploymentState', 'Save-DeploymentState', 'Set-StepResult', 'Get-CertificateFingerprint', 'Format-Fingerprint', 'Test-HealthReady', 'ConvertTo-ProductBuild', 'Get-ProgramBuild', 'Get-RunningBuild') {
    $found = @($guidedAst.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $false))
    if ($found.Count -ne 1) { throw "Invoke-HC360Deployment.ps1 no longer defines $name." }
    . ([scriptblock]::Create($found[0].Extent.Text))
}
$desktopInstallerAst = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Install-HC360Desktop.ps1')).Path, [ref] $null, [ref] $null)
. ([scriptblock]::Create(@($desktopInstallerAst.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-WebView2InstallerProblem' }, $false))[0].Extent.Text))

# ---------------------------------------------------------------- the operator's answers

# The guided installer and the uninstaller ask with Read-Host. This function answers in their place: a function is found
# before the cmdlet of the same name, in every script this one runs. An unknown question stops the test.
$global:HC360TestPassword = 'Ci-' + [guid]::NewGuid().ToString('N').Substring(0, 24)
$global:HC360TestStepAnswers = New-Object System.Collections.Generic.Queue[string]
function global:Read-Host {
    [CmdletBinding()]
    param([Parameter(Position = 0)] $Prompt, [switch] $AsSecureString, [switch] $MaskInput)
    $text = "$Prompt".Trim()
    if ($AsSecureString) {
        Write-Host "    [answered] $text : (the test's PostgreSQL password)"
        return (ConvertTo-SecureString $global:HC360TestPassword -AsPlainText -Force)
    }
    $answer = $null
    if ($text -like 'Your name*') { $answer = 'CI install test' }
    elseif ($text -like 'Run this step now*') {
        $answer = 'y'
        if ($global:HC360TestStepAnswers.Count -gt 0) { $answer = $global:HC360TestStepAnswers.Dequeue() }
    }
    elseif ($text -like 'Type YES*') { $answer = 'YES' }
    elseif ($text -like 'Type DELETE HOSPITAL DATA*') { $answer = 'DELETE HOSPITAL DATA' }
    if ($null -eq $answer) { throw "The install test has no answer for the question: $text" }
    Write-Host "    [answered] $text : $answer"
    return $answer
}

# Runs the guided installer with this script's answers. Its exit code says nothing when it ends well (it does not call
# exit then): its record says what each step did.
function Invoke-Guided([string] $Deploy, [hashtable] $Parameters) {
    try { & (Join-Path $Deploy 'Invoke-HC360Deployment.ps1') @Parameters }
    catch { Write-Host "    The guided installer stopped: $($_.Exception.Message)" -ForegroundColor Yellow }
}

function Get-StepStatus($State, [string] $Id) {
    if ($null -eq $State -or -not $State['Steps'].Contains($Id)) { return $null }
    return $State['Steps'][$Id]['Status']
}

function Get-StepNote($State, [string] $Id) {
    if ($null -eq $State -or -not $State['Steps'].Contains($Id)) { return '(not run)' }
    return "$($State['Steps'][$Id]['Note'])"
}

function Save-Evidence([string] $Path, [string] $Name) {
    if (Test-Path -LiteralPath $Path) {
        $target = Join-Path $EvidenceDir $Name
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $Path -Destination $target -Recurse -Force
    }
}

# One request to the server on this machine from Windows PowerShell 5.1 (.NET Framework) the way the installers made it
# before: a script block as the certificate check, which .NET Framework runs on a thread with no PowerShell runspace. Its
# status code, or the error and its cause, kept in the diagnostics to show why the installers ask curl.exe instead.
function Invoke-FrameworkRequest([string] $Path, [string[]] $Protocols) {
    $value = 0
    foreach ($name in $Protocols) {
        if ([enum]::GetNames([System.Net.SecurityProtocolType]) -notcontains $name) { return "($name is unknown to .NET Framework here)" }
        $value = $value -bor [int] [System.Net.SecurityProtocolType] $name
    }
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType] $value
    $previous = [System.Net.ServicePointManager]::ServerCertificateValidationCallback
    try {
        [System.Net.ServicePointManager]::ServerCertificateValidationCallback = { param($sender, $certificate, $chain, $errors) $true }
        return "$([int] (Invoke-WebRequest -Uri "https://localhost:7360$Path" -UseBasicParsing -DisableKeepAlive -TimeoutSec 15).StatusCode)"
    }
    catch {
        $cause = $_.Exception.InnerException
        $text = $_.Exception.Message
        if ($cause) { $text += " / $($cause.Message)"; if ($cause.InnerException) { $text += " / $($cause.InnerException.Message)" } }
        return $text
    }
    finally { [System.Net.ServicePointManager]::ServerCertificateValidationCallback = $previous }
}

# One request with curl.exe (Windows' own TLS, Schannel), with its extra arguments: the status code, or curl's error.
function Invoke-CurlRequest([string] $Path, [string[]] $Extra) {
    $curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $curl) { return '(no curl.exe)' }
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { return ((@(& $curl.Source -sS -k --ssl-no-revoke --max-time 15 -o NUL -w '%{http_code}' @Extra "https://localhost:7360$Path" 2>&1) | ForEach-Object { "$_".Trim() } | Where-Object { $_ }) -join ' ') }
    finally { $ErrorActionPreference = $preference }
}

# Downloads a file from the server on this machine: with curl.exe, else PowerShell 7. Whether it was downloaded.
function Save-FromServer([string] $Path, [string] $OutFile) {
    $curl = Get-Command curl.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    $preference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($curl) { & $curl.Source -sS -k --ssl-no-revoke --max-time 30 -o $OutFile "https://localhost:7360$Path" 2>&1 | Out-Null }
        if (-not (Test-Path -LiteralPath $OutFile)) {
            $pwsh = Get-Command pwsh.exe -ErrorAction SilentlyContinue
            if ($pwsh) { & $pwsh.Source -NoProfile -Command "Invoke-WebRequest -Uri 'https://localhost:7360$Path' -SkipCertificateCheck -OutFile '$OutFile'" 2>&1 | Out-Null }
        }
    }
    finally { $ErrorActionPreference = $preference }
    return (Test-Path -LiteralPath $OutFile)
}

# What the server and Windows say, written to the job's log and kept with the records: the service and its port, which
# clients reach /health/ready (curl.exe and PowerShell 7 with TLS 1.2 alone and with TLS 1.3: devices that know only TLS
# 1.2 must reach the server too), the server's newest log, and the Application event log's errors.
function Write-Diagnostics([string] $Name) {
    $lines = New-Object System.Collections.Generic.List[string]
    $service = Get-CimInstance Win32_Service -Filter "Name='HC360Server'" -ErrorAction SilentlyContinue
    if ($service) { $lines.Add("Service HC360Server: $($service.State), process $($service.ProcessId), account $($service.StartName)") } else { $lines.Add('Service HC360Server: not installed') }
    $listening = @(Get-NetTCPConnection -LocalPort 7360 -State Listen -ErrorAction SilentlyContinue)
    $lines.Add("Listening on 7360: $(if ($listening.Count) { "yes, process $($listening[0].OwningProcess)" } else { 'no' })")
    $lines.Add("OS: $((Get-CimInstance Win32_OperatingSystem).Caption) build $((Get-CimInstance Win32_OperatingSystem).BuildNumber); .NET Framework release $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release)")
    $lines.Add("/health/ready, the guided installer's own check (Test-HealthReady): $(Test-HealthReady)")
    $lines.Add("/health/ready, Windows PowerShell 5.1 with a script block as the certificate check (the installers' old way): $(Invoke-FrameworkRequest '/health/ready' @('Tls12'))")
    $lines.Add("/health/ready, curl.exe, its defaults: $(Invoke-CurlRequest '/health/ready' @())")
    $lines.Add("/health/ready, curl.exe, TLS 1.2 only: $(Invoke-CurlRequest '/health/ready' @('--tlsv1.2', '--tls-max', '1.2'))")
    $lines.Add("/health/ready, curl.exe, TLS 1.3: $(Invoke-CurlRequest '/health/ready' @('--tlsv1.3'))")
    $pwsh = Get-Command pwsh.exe -ErrorAction SilentlyContinue
    if ($pwsh) {
        foreach ($protocol in 'Tls12', 'Tls13') {
            $seven = & $pwsh.Source -NoProfile -Command "try { (Invoke-WebRequest -Uri 'https://localhost:7360/health/ready' -SkipCertificateCheck -SslProtocol $protocol -TimeoutSec 15).StatusCode } catch { `$_.Exception.Message }"
            $lines.Add("/health/ready, PowerShell 7, $protocol only: $seven")
        }
    }
    $logs = Join-Path $env:ProgramData 'HyFib\HealthCare360\logs'
    $newest = @(Get-ChildItem -LiteralPath $logs -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1)
    if ($newest.Count) {
        $errors = @(Get-Content -LiteralPath $newest[0].FullName -Encoding UTF8 | Where-Object { $_ -match '"@l":"(Error|Fatal)"' } | Select-Object -Last 15)
        $lines.Add("The server's newest log, $($newest[0].Name): its last errors ($($errors.Count)), then its last 20 lines:")
        foreach ($line in $errors) { $lines.Add("  $line") }
        foreach ($line in @(Get-Content -LiteralPath $newest[0].FullName -Tail 20 -Encoding UTF8)) { $lines.Add("  $line") }
    }
    else { $lines.Add("No server log in $logs") }
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddHours(-2); Level = 1, 2 } -MaxEvents 15 -ErrorAction SilentlyContinue)
    $lines.Add("Application event log, errors of the last 2 hours: $($events.Count)")
    foreach ($event in $events) { $lines.Add("  $($event.TimeCreated.ToString('HH:mm:ss')) $($event.ProviderName) $($event.Id): $((("$($event.Message)" -split "`r?`n")[0]))") }
    $lines | ForEach-Object { Write-Host "    $_" }
    Set-Content -LiteralPath (Join-Path $EvidenceDir "$Name.txt") -Value $lines -Encoding UTF8
}

# Every table of HC360's database with its number of rows, and the database changes it has had.
function Get-DatabaseFacts {
    $env:PGPASSWORD = $global:HC360TestPassword
    try {
        $rows = @{}
        $sql = "SELECT table_schema || '.' || table_name || '|' || (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', table_schema, table_name), false, true, '')))[1]::text FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')"
        foreach ($line in @(& (Join-Path $postgresBin 'psql.exe') -h localhost -U postgres -d hc360 -Atc $sql)) { $name, $count = "$line" -split '\|'; if ($count) { $rows[$name] = [long] $count } }
        return $rows
    }
    finally { Remove-Item -LiteralPath Env:\PGPASSWORD -ErrorAction SilentlyContinue }
}

New-Item -ItemType Directory -Force -Path $EvidenceDir | Out-Null
$bundles = @(Get-ChildItem -LiteralPath $BundleRoot -Directory -Filter 'HC360-Hospital-*')
if ($bundles.Count -ne 1) { throw "$BundleRoot holds $($bundles.Count) bundles, not one." }
$bundle = $bundles[0].FullName
$manifest = Get-Content -LiteralPath (Join-Path $bundle 'bundle.json') -Raw | ConvertFrom-Json
# A bundle from before builds were numbered.
if ($manifest.PSObject.Properties.Name -notcontains 'Build') { $manifest | Add-Member -NotePropertyName 'Build' -NotePropertyValue $null }
$server = "HC360-Server-$($manifest.Version)-$($manifest.Runtime)"
$desktop = "HC360-Desktop-$($manifest.Version)-$($manifest.Runtime)"
$serverPackage = Join-Path $bundle $server
$deploy = Join-Path $serverPackage 'deploy'
$record = Join-Path $serverPackage 'deployment-record'
$statePath = Join-Path $record 'deployment-state.json'
$postgresBin = Join-Path $env:ProgramFiles 'PostgreSQL\17\bin'
Write-Host "Bundle $($bundles[0].Name): HC360 $($manifest.Version), signed: $($manifest.Signed), commit $($manifest.Commit)"

try {
    Write-Part '1. HC360-Setup, double-clicked as START-HERE.txt says: it checks and extracts the server package, and starts the guided installer'
    $setup = Join-Path $bundle "HC360-Setup-$($manifest.Version)-$($manifest.Runtime).exe"
    Assert (Test-Path -LiteralPath $setup) "HC360-Setup is in the bundle: $(Split-Path -Leaf $setup)"
    $setupText = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($setup))
    Assert ($setupText.Contains('level="requireAdministrator"')) 'it has Windows ask for Administrator rights as it starts (its manifest)'
    # Review DK-1: what the bundle holds runs as Administrator. In the runner's temporary folder, which its user may
    # change, HC360-Setup runs nothing; in C:\HC360-Release made as START-HERE.txt says, for administrators alone, it goes on.
    $ErrorActionPreference = 'Continue'
    $refused = @(& $setup -Plan --no-pause 2>&1 | ForEach-Object { "$_" })
    $refusedCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Assert ($refusedCode -eq 1 -and @($refused | Where-Object { $_ -match 'not only by administrators|not administrators'' alone' }).Count -ge 1) "it refuses a bundle folder others may change (exit code $refusedCode)"
    Assert (-not (Test-Path -LiteralPath $serverPackage)) 'and extracts nothing there'
    # START-HERE.txt's step 1: C:\HC360-Release made with administrators' rights in one step (or Administrators' already),
    # and the bundle in a new folder of its own there, named after it and the time.
    $release = 'C:\HC360-Release'
    $releaseAcl = New-Object System.Security.AccessControl.DirectorySecurity
    $releaseAcl.SetSecurityDescriptorSddlForm('O:BAD:PAI(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;BU)')
    if (-not (Test-Path -LiteralPath $release)) { $null = [System.IO.Directory]::CreateDirectory($release, $releaseAcl) }
    Assert ((Get-Acl -LiteralPath $release).GetOwner([System.Security.Principal.SecurityIdentifier]).Value -eq 'S-1-5-32-544') 'C:\HC360-Release is the Administrators'''
    Set-Acl -LiteralPath $release -AclObject $releaseAcl
    $target = Join-Path $release ((Split-Path -Leaf $bundle) + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $target | Out-Null
    Copy-Item -LiteralPath $bundle -Destination $target -Recurse
    $bundle = Join-Path $target (Split-Path -Leaf $bundle)
    $serverPackage = Join-Path $bundle $server
    $deploy = Join-Path $serverPackage 'deploy'
    $record = Join-Path $serverPackage 'deployment-record'
    $statePath = Join-Path $record 'deployment-state.json'
    $setup = Join-Path $bundle (Split-Path -Leaf $setup)
    # -Plan is passed on to the guided installer, which lists its steps and changes nothing; --no-pause is HC360-Setup's own.
    $ErrorActionPreference = 'Continue'
    $planned = @(& $setup -Plan --no-pause 2>&1 | ForEach-Object { "$_" })
    $plannedCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $planned | ForEach-Object { Write-Host "    | $_" }
    Assert ($plannedCode -eq 0) "it ends with the guided installer's exit code: 0 (found $plannedCode)"
    Assert (@($planned | Where-Object { $_ -match 'matches its SHA-256 in SHA256SUMS\.txt' }).Count -eq 1) 'it checked the server package against SHA256SUMS.txt'
    Assert (Test-Path -LiteralPath (Join-Path $deploy 'Invoke-HC360Deployment.ps1')) "it extracted the server package, with the guided installer in $server\deploy"
    $mode = if ($manifest.Signed) { 'Live' } else { 'TestServer' }
    Assert (@($planned | Where-Object { $_ -match "The guided installer's steps for a $mode installation" }).Count -eq 1) "and ran the guided installer, for a $mode installation from this bundle"

    Write-Part '2. A live server from this bundle: an unsigned build stops at the release check'
    $liveRecord = Join-Path $env:RUNNER_TEMP 'live-record'
    Invoke-Guided $deploy @{ Mode = 'Live'; RecordDir = $liveRecord }
    $live = Read-DeploymentState (Join-Path $liveRecord 'deployment-state.json')
    if ($manifest.Signed) {
        Write-Host '  skip  the bundle is signed: a live server may be installed from it'
    }
    else {
        Assert ((Get-StepStatus $live 'release') -eq 'failed') "its release step did not pass (found: $(Get-StepStatus $live 'release'))"
        $note = Get-StepNote $live 'release'
        Assert ($note -match 'not a signed release') "because HC360 Desktop's package is not signed with a key this release trusts ($note)"
        Assert ($null -ne $live -and @($live['Steps'].Keys).Count -eq 1) 'and no step after it ran'
    }
    Assert ($null -eq (Get-Service -Name 'HC360Server' -ErrorAction SilentlyContinue)) 'HC360 is not installed'
    Save-Evidence $liveRecord 'live-record'

    Write-Part '3. A new machine: no PostgreSQL, the time zone and network profile the checklist asks for'
    foreach ($service in @(Get-Service -Name 'postgresql*' -ErrorAction SilentlyContinue)) { Stop-Service -Name $service.Name -Force -ErrorAction SilentlyContinue }
    foreach ($root in @(Get-ChildItem -LiteralPath (Join-Path $env:ProgramFiles 'PostgreSQL') -Directory -ErrorAction SilentlyContinue)) {
        $uninstaller = Join-Path $root.FullName 'uninstall-postgresql.exe'
        if (Test-Path -LiteralPath $uninstaller) {
            Write-Host "    Removing the runner's PostgreSQL $($root.Name)"
            $process = Start-Process -FilePath $uninstaller -ArgumentList '--mode', 'unattended' -Wait -PassThru
            Write-Host "    Its uninstaller ended with exit code $($process.ExitCode)"
        }
    }
    $deadline = (Get-Date).AddMinutes(3)
    while (@(Get-Service -Name 'postgresql*' -ErrorAction SilentlyContinue).Count -gt 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5 }
    foreach ($service in @(Get-Service -Name 'postgresql*' -ErrorAction SilentlyContinue)) { sc.exe delete $service.Name | Out-Null }
    Remove-Item -LiteralPath (Join-Path $env:ProgramFiles 'PostgreSQL') -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath 'HKLM:\SOFTWARE\PostgreSQL' -Recurse -Force -ErrorAction SilentlyContinue
    foreach ($variable in 'PGBIN', 'PGDATA', 'PGROOT', 'PGUSER', 'PGPASSWORD', 'PGHOST', 'PGPORT') {
        Remove-Item -LiteralPath "Env:\$variable" -ErrorAction SilentlyContinue
        [Environment]::SetEnvironmentVariable($variable, $null, 'Machine')
    }
    Assert (-not (Test-Path -LiteralPath (Join-Path $postgresBin 'psql.exe'))) 'no PostgreSQL under Program Files'
    Assert (@(Get-Service -Name 'postgresql*' -ErrorAction SilentlyContinue).Count -eq 0) 'and no PostgreSQL service'
    Set-TimeZone -Id 'India Standard Time'
    try { Get-NetConnectionProfile | Where-Object { $_.NetworkCategory -eq 'Public' } | Set-NetConnectionProfile -NetworkCategory Private }
    catch { Write-Host "    The network profile could not be made Private: $($_.Exception.Message)" -ForegroundColor Yellow }

    Write-Part '4. The guided installer for the test server (checklist E1), from the bundle'
    # No -ComputerName: the server keeps the name this machine has, as at the hospital.
    $guided = @{ Mode = 'TestServer'; ConcurrentUsers = 10 }
    Invoke-Guided $deploy $guided
    $state = Read-DeploymentState $statePath
    Assert ((Get-StepStatus $state 'release') -eq 'done') "the release check passed: $(Get-StepNote $state 'release')"
    if ((Get-StepStatus $state 'preflight') -eq 'failed') {
        # What a CI machine cannot have: a server's processor, memory and disks, a UPS.
        $expected = @('Processor cores', 'Memory', 'System disk size', 'System disk type', 'System disk mirrored', 'Free space', 'Second disk for backup copies',
            'Disk write cache', 'UPS on USB', 'Network profile')
        $report = Get-Content -LiteralPath (Join-Path $record 'evidence\preflight-1.json') -Raw | ConvertFrom-Json
        $failed = @($report.Checks | Where-Object { $_.Verdict -eq 'Fail' })
        $unexpected = @($failed | Where-Object { $expected -notcontains $_.Check })
        foreach ($check in $failed) { Write-Host "    preflight Fail: $($check.Check): $($check.Found)" }
        Assert ($unexpected.Count -eq 0) "the preflight's only failures are what a CI machine lacks (other: $(@($unexpected | ForEach-Object { "$($_.Check): $($_.Found)" }) -join '; '))"
        if ($unexpected.Count -eq 0) {
            Set-StepResult $state 'preflight' 'done' 'CI install test' ("On a GitHub-hosted runner, which lacks them: " + (@($failed | ForEach-Object { $_.Check }) -join ', ') + '. Report in evidence\preflight-1.json.')
            Save-DeploymentState $state $statePath
            Invoke-Guided $deploy $guided
            $state = Read-DeploymentState $statePath
        }
    }
    foreach ($id in 'preflight', 'postgresql', 'guard', 'install', 'verify', 'handover') {
        Assert ((Get-StepStatus $state $id) -eq 'done') "step $($id): $(Get-StepNote $state $id)"
    }
    $installed = (Get-StepStatus $state 'verify') -eq 'done'
    Write-Host '    What the server and Windows say:'
    Write-Diagnostics 'diagnostics-after-install'
    Save-Evidence (Join-Path $env:ProgramData 'HyFib\HealthCare360\logs') 'server-logs'

    Write-Part '5. The server'
    Save-Evidence $record 'test-server-record'
    $fingerprint = $null
    if ($state) { $fingerprint = $state['CaFingerprint'] }
    if ($installed) {
        $service = Get-Service -Name 'HC360Server'
        Assert ($service.Status -eq 'Running' -and "$($service.StartType)" -eq 'Automatic') "HC360 runs, and starts with Windows ($($service.Status), $($service.StartType))"
        Assert (Test-HealthReady) 'https://localhost:7360/health/ready answers 200, as the guided installer asks it'
        $caPath = Join-Path $env:RUNNER_TEMP 'hospital-ca.pem'
        if (-not (Save-FromServer '/api/v1/system/ca-certificate' $caPath)) { Write-Host '    The CA could not be fetched.' -ForegroundColor Yellow }
        $served = $null
        if (Test-Path -LiteralPath $caPath) { try { $served = Get-CertificateFingerprint $caPath } catch { $served = "unreadable: $($_.Exception.Message)" } }
        Assert ($fingerprint -and $served -eq $fingerprint) "the CA the server hands out is the one in the record ($(if ($fingerprint) { Format-Fingerprint $fingerprint }))"
        $tasks = @(Get-ScheduledTask -TaskPath '\HyFib\' -ErrorAction SilentlyContinue | ForEach-Object { $_.TaskName })
        $missing = @('HC360 database watchdog', 'HC360 certificate probe' | Where-Object { $tasks -notcontains $_ })
        Assert ($missing.Count -eq 0) "its scheduled tasks are registered (missing: $($missing -join ', '))"
        Assert ($tasks -notcontains 'HC360 disk encryption check') 'no disk encryption check is registered: BitLocker is not required'
        $rules = @(Get-NetFirewallRule -Group 'HyFib HealthCare360' -ErrorAction SilentlyContinue)
        Assert ($rules.Count -eq 3) "its firewall rules are there ($($rules.Count))"
        $exe = Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server\HyFib.HealthCare360.Server.exe'
        $version = "$((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)"
        Assert ($version -like "$($manifest.Version)*") "it is HC360 $($manifest.Version) (found: $version)"
        Assert (Test-Path -LiteralPath (Join-Path $postgresBin 'psql.exe')) 'PostgreSQL 17 came from the bundle''s installer'
    }
    $postgresInstaller = @(Get-ChildItem -LiteralPath (Join-Path $bundle 'prerequisites') -Filter 'postgresql-17.*-windows-x64.exe')
    foreach ($installer in $postgresInstaller) {
        $signature = Get-AuthenticodeSignature -FilePath $installer.FullName
        Write-Host "    $($installer.Name): signature $($signature.Status), $(if ($signature.SignerCertificate) { $signature.SignerCertificate.Subject })"
    }
    $webView2 = Join-Path $bundle 'prerequisites\MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
    $signature = Get-AuthenticodeSignature -FilePath $webView2
    $signer = ''
    if ($signature.SignerCertificate) { $signer = $signature.SignerCertificate.Subject }
    $problem = Get-WebView2InstallerProblem 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe' ([pscustomobject]@{ Status = "$($signature.Status)"; Signer = $signer })
    Assert ($null -eq $problem) "Install-HC360Desktop.ps1 would run the bundle's WebView2 installer: $(if ($problem) { $problem } else { "signed by $signer" })"

    Write-Part '6. A trial workstation, as START-HERE.txt says'
    if ($installed -and $fingerprint) {
        $desktopFolder = Join-Path $bundle $desktop
        Expand-Archive -LiteralPath (Join-Path $bundle "$desktop.zip") -DestinationPath $desktopFolder
        $serverUrl = "https://$($env:COMPUTERNAME):7360/"
        try {
            & (Join-Path $desktopFolder 'Install-HC360Desktop.ps1') -ServerUrl $serverUrl -CaFingerprint (Format-Fingerprint $fingerprint)
            $desktopDone = $true
        }
        catch { Write-Host "    Install-HC360Desktop.ps1 stopped: $($_.Exception.Message)" -ForegroundColor Yellow; $desktopDone = $false }
        Assert $desktopDone 'Install-HC360Desktop.ps1 ran to its end'
        Assert (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'HyFib\HC360 Desktop\HC360Desktop.exe')) 'HC360 Desktop is in Program Files'
        $policyPath = Join-Path $env:ProgramData 'HyFib\HC360Desktop\policy.json'
        $policy = $null
        if (Test-Path -LiteralPath $policyPath) { $policy = Get-Content -LiteralPath $policyPath -Raw | ConvertFrom-Json }
        Assert ($null -ne $policy -and "$($policy.ServerUrl)" -eq $serverUrl) "its machine policy names the server ($(if ($policy) { $policy.ServerUrl }))"
        Assert ($null -ne (Get-ScheduledTask -TaskPath '\HyFib\' -TaskName 'HC360 Desktop update' -ErrorAction SilentlyContinue)) 'its update task is registered'
    }
    else { Write-Host '  skip  HC360 is not installed' }

    Write-Part '7. The next build: one that does not run, then the update from its zip'
    if (-not $NextBundleRoot) { Write-Host '  skip  no -NextBundleRoot' }
    elseif (-not $installed) { Write-Host '  skip  HC360 is not installed' }
    else {
        $serverExe = Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server\HyFib.HealthCare360.Server.exe'
        $desktopExe = Join-Path $env:ProgramFiles 'HyFib\HC360 Desktop\HC360Desktop.exe'
        $settingsFile = Join-Path $env:ProgramData 'HyFib\HealthCare360\config\hc360.settings.json'
        $nextBundle = @(Get-ChildItem -LiteralPath $NextBundleRoot -Directory -Filter 'HC360-Hospital-*')[0].FullName
        $next = Get-Content -LiteralPath (Join-Path $nextBundle 'bundle.json') -Raw | ConvertFrom-Json
        $before = Get-RunningBuild
        Assert ($null -ne $before -and "$($before.Build)" -eq "$($manifest.Build)" -and $next.Build -gt $manifest.Build) "HC360 says which build it is: $($before.Version) (build $($before.Build)); the next is $($next.Build)"

        # A build that ends as it starts: its own settings file, which the package brings, is no JSON. The guided installer
        # is run by hand here, on a package extracted beside the bundle's files, as HC360-Setup refuses a changed one.
        $brokenBundle = Join-Path $release ('broken-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        Copy-Item -LiteralPath $nextBundle -Destination $brokenBundle -Recurse
        $brokenPackage = Join-Path $brokenBundle $server
        Expand-Archive -LiteralPath (Join-Path $brokenBundle "$server.zip") -DestinationPath $brokenPackage
        Set-Content -LiteralPath (Join-Path $brokenPackage 'server\appsettings.json') -Value '{ "HealthCare360": ' -Encoding ASCII
        $global:LASTEXITCODE = 0
        Invoke-Guided (Join-Path $brokenPackage 'deploy') @{ Mode = 'Update'; Confirmed = $true }
        $brokenCode = $LASTEXITCODE
        $state = Read-DeploymentState (Join-Path $brokenPackage 'deployment-record\update-state.json')
        Save-Evidence (Join-Path $brokenPackage 'deployment-record') 'update-that-fails-record'
        Assert ($brokenCode -eq 1 -and (Get-StepStatus $state 'update') -eq 'failed') "a build that does not run fails the update, exit code $($brokenCode): $(Get-StepNote $state 'update')"
        Assert ((Get-StepNote $state 'update') -match 'is back and runs') 'and says that the one before is back'
        $after = Get-RunningBuild
        Assert ((Test-HealthReady) -and $null -ne $after -and "$($after.Build)" -eq "$($manifest.Build)") "which it is: HC360 answers as build $(if ($after) { $after.Build })"
        Assert ((Get-ProgramBuild $serverExe).Build -eq $manifest.Build) 'with its own program files'

        # The zip in the administrator's Downloads, HC360-Setup beside it, and the SHA-256 typed in.
        $downloads = Join-Path $env:USERPROFILE 'Downloads'
        New-Item -ItemType Directory -Force -Path $downloads | Out-Null
        $nextZip = Join-Path $downloads "$($next.Bundle).zip"
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($nextBundle, $nextZip, [System.IO.Compression.CompressionLevel]::NoCompression, $true)
        $downloadedSetup = Join-Path $downloads 'HC360-Setup.exe'
        Copy-Item -LiteralPath (Join-Path $nextBundle "HC360-Setup-$($next.Version)-$($next.Runtime).exe") -Destination $downloadedSetup
        $settingsBefore = Get-Content -LiteralPath $settingsFile -Raw
        $rowsBefore = Get-DatabaseFacts
        Write-Host "    The database before: $($rowsBefore.Count) tables, $(($rowsBefore.Values | Measure-Object -Sum).Sum) rows"
        $foldersBefore = @(Get-ChildItem -LiteralPath $release).Count
        $ErrorActionPreference = 'Continue'
        $refused = @(('0' * 64) | & $downloadedSetup --no-pause 2>&1 | ForEach-Object { "$_" })
        $refusedCode = $LASTEXITCODE
        $updated = @((Get-FileHash -LiteralPath $nextZip -Algorithm SHA256).Hash | & $downloadedSetup --no-pause 2>&1 | ForEach-Object { "$_" })
        $updatedCode = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        Assert ($refusedCode -eq 1 -and @($refused | Where-Object { $_ -match 'is not the file HyFib sent' }).Count -eq 1) "with a wrong SHA-256 it runs nothing (exit code $refusedCode)"
        $updated | ForEach-Object { Write-Host "    | $_" }
        Set-Content -LiteralPath (Join-Path $EvidenceDir 'update-from-zip.txt') -Value $updated -Encoding UTF8
        Assert (@($updated | Where-Object { $_ -match [regex]::Escape("Found $($next.Bundle).zip") }).Count -eq 1) 'it finds the zip by itself'
        Assert ($updatedCode -eq 0) "with the right one it updates HC360 with no more questions, and ends with exit code 0 (found $updatedCode)"
        Assert (@(Get-ChildItem -LiteralPath $release).Count -eq $foldersBefore + 1) 'from one new folder in C:\HC360-Release: the refused zip left none'
        $after = Get-RunningBuild
        Assert ((Test-HealthReady) -and $null -ne $after -and "$($after.Build)" -eq "$($next.Build)") "HC360 answers as build $(if ($after) { $after.Build })"
        Assert ((Get-ProgramBuild $desktopExe).Build -eq $next.Build) "and HC360 Desktop on this computer is build $((Get-ProgramBuild $desktopExe).Build)"
        $settingsAfter = Get-Content -LiteralPath $settingsFile -Raw | ConvertFrom-Json
        Assert ($settingsAfter.HealthCare360.SeedDemoData -eq $true -and $settingsAfter.HealthCare360.DefaultFacilityCode -eq ($settingsBefore | ConvertFrom-Json).HealthCare360.DefaultFacilityCode) 'its settings are as they were: still a test server'
        Assert ((Get-ProgramBuild (Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server.previous\HyFib.HealthCare360.Server.exe')).Build -eq $manifest.Build) 'the program files of the build before are kept'

        # What was in the database before is there after: a table with fewer rows, or gone, is listed for a person to judge.
        $rowsAfter = Get-DatabaseFacts
        Write-Host "    The database after: $($rowsAfter.Count) tables, $(($rowsAfter.Values | Measure-Object -Sum).Sum) rows"
        $less = @($rowsBefore.Keys | Sort-Object | Where-Object { -not $rowsAfter.ContainsKey($_) -or $rowsAfter[$_] -lt $rowsBefore[$_] } | ForEach-Object { "$_ $($rowsBefore[$_]) -> $(if ($rowsAfter.ContainsKey($_)) { $rowsAfter[$_] } else { 'gone' })" })
        foreach ($line in $less) { Write-Host "    fewer rows: $line" -ForegroundColor Yellow }
        Assert ($rowsBefore.Count -gt 100 -and $less.Count -eq 0) "no table lost a row in the update ($($rowsAfter.Count - $rowsBefore.Count) new tables)"
        $backups = @(Get-ChildItem -LiteralPath (Join-Path $env:ProgramData 'HyFib\HealthCare360\backups') -Recurse -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
        foreach ($backup in $backups) { Write-Host "    backup: $($backup.Name), $([math]::Round($backup.Length / 1MB, 1)) MB, $($backup.LastWriteTime)" }
        Assert ($backups.Count -gt 0) 'HC360 kept a backup from before it changed the database'
        Write-Diagnostics 'diagnostics-after-update'

        $updater = Join-Path $env:ProgramFiles 'HyFib\HC360 Update\HC360-Update.exe'
        $shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Update HealthCare360.lnk'
        Assert ((Test-Path -LiteralPath $updater) -and (Test-Path -LiteralPath $shortcut)) 'the next update is in the Start menu'
        $process = (Get-CimInstance Win32_Service -Filter "Name='HC360Server'").ProcessId
        $ErrorActionPreference = 'Continue'
        $again = @((Get-FileHash -LiteralPath $nextZip -Algorithm SHA256).Hash | & $updater --no-pause 2>&1 | ForEach-Object { "$_" })
        $againCode = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        $again | ForEach-Object { Write-Host "    | $_" }
        Assert ($againCode -eq 0 -and @($again | Where-Object { $_ -match 'already: nothing to change' }).Count -eq 1) "started from there with the same zip, it finds nothing to change (exit code $againCode)"
        Assert ((Get-CimInstance Win32_Service -Filter "Name='HC360Server'").ProcessId -eq $process) 'and HC360 did not stop for it'
        Remove-Item -LiteralPath $nextZip, $downloadedSetup -Force
    }

    Write-Part '8. The test server removed as LOAD-TESTS.md says, then the guided installer''s guard'
    if ($installed) {
        & (Join-Path $PSScriptRoot '..\..\deploy\windows\Uninstall-HC360Server.ps1') -RemoveData -Confirm:$false
        [Environment]::SetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', $null, 'Machine')
        $env:PGPASSWORD = $global:HC360TestPassword
        try {
            $databases = @(& (Join-Path $postgresBin 'psql.exe') -h localhost -U postgres -d postgres -Atc "SELECT datname FROM pg_database WHERE datname = 'hc360' OR starts_with(datname, 'hc360_restore_test_')")
            foreach ($database in $databases) { & (Join-Path $postgresBin 'dropdb.exe') -h localhost -U postgres --force $database }
            foreach ($role in 'hc360_app', 'hc360_owner', 'hc360_restore') { & (Join-Path $postgresBin 'dropuser.exe') -h localhost -U postgres --if-exists $role }
            $left = "$(& (Join-Path $postgresBin 'psql.exe') -h localhost -U postgres -d postgres -Atc "SELECT (SELECT count(*) FROM pg_database WHERE datname LIKE 'hc360%') + (SELECT count(*) FROM pg_roles WHERE rolname LIKE 'hc360%')")".Trim()
        }
        finally { Remove-Item -LiteralPath Env:\PGPASSWORD -ErrorAction SilentlyContinue }
        Assert (-not (Test-Path -LiteralPath (Join-Path $env:ProgramData 'HyFib\HealthCare360'))) 'its data folder is gone'
        Assert ($null -eq [Environment]::GetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', 'Machine')) 'the demonstration-data variable is not set'
        Assert ($left -eq '0') "no HC360 database or account is left (found: $left)"
        Assert ($null -eq (Get-Service -Name 'HC360Server' -ErrorAction SilentlyContinue)) 'the HC360 service is gone'
        Assert (-not (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'HyFib\HC360 Update')) -and -not (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'HyFib\HealthCare360\Server.previous'))) 'and what the update kept and added'

        # A new record, whose first steps are the ones done above, as when the live server is installed on this machine:
        # the guided installer goes on from its guard, which must find nothing; its install step is then declined.
        $done = Read-DeploymentState $statePath
        Move-Item -LiteralPath $statePath -Destination (Join-Path $record 'deployment-state-test-server.json')
        $fresh = [ordered]@{ Version = 1; Mode = 'TestServer'; ComputerName = $env:COMPUTERNAME; Started = (Get-Date).ToString('o'); CaFingerprint = $null; RestartRequestedAt = $null; Steps = [ordered]@{} }
        foreach ($id in 'release', 'preflight', 'postgresql') { $fresh['Steps'][$id] = $done['Steps'][$id] }
        Save-DeploymentState $fresh $statePath
        $global:HC360TestStepAnswers.Enqueue('y')
        $global:HC360TestStepAnswers.Enqueue('n')
        Invoke-Guided $deploy $guided
        $after = Read-DeploymentState $statePath
        Assert ((Get-StepStatus $after 'guard') -eq 'done') "the guard finds nothing of the test server: $(Get-StepNote $after 'guard')"
        Assert ($null -eq (Get-StepStatus $after 'install')) 'and the install step was declined, not run'
        Save-Evidence $record 'after-removal-record'
    }
    else { Write-Host '  skip  HC360 is not installed' }
}
catch {
    Write-Host "  FAIL  the test stopped: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host $_.ScriptStackTrace
    $script:failures++
}
finally {
    if ($script:failures) {
        Save-Evidence (Join-Path $env:ProgramData 'HyFib\HealthCare360\logs') 'server-logs'
        Save-Evidence (Join-Path $env:TEMP 'install-postgresql.log') 'install-postgresql.log'
        foreach ($log in @(Get-ChildItem -LiteralPath $env:TEMP -Filter 'bitrock_installer*.log' -ErrorAction SilentlyContinue)) { Save-Evidence $log.FullName $log.Name }
    }
    # The bundle copied into C:\HC360-Release for the test; the runner is thrown away after, but the test leaves nothing.
    if (Test-Path -LiteralPath 'C:\HC360-Release') { Remove-Item -LiteralPath 'C:\HC360-Release' -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.' -ForegroundColor Green
exit 0
