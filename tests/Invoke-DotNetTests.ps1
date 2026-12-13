#Requires -Version 7.2
<#
.SYNOPSIS
    Runs every .NET test as CI does, the end-to-end journeys in parts at the same time, then says how long each part took
    and which tests were slowest, and warns well before the time limit when a part comes near it.

.DESCRIPTION
    The end-to-end journeys (tests/HyFib.HealthCare360.IntegrationTests) share one server within a process and run one at a
    time (its AssemblyInfo.cs). In December 2026 they were 54 of the 55 minutes the tests took in CI, while the runner's
    other cores sat idle. So they run here as several processes at once, each with one part of them (HC360_TEST_SHARD,
    TestShard.cs) and a server and database of its own:

    - part 1 inside `dotnet test --solution`, with every other test assembly, as before;
    - parts 2 and up beside it, each in a `dotnet test --project` of its own, whose output follows once it ends.

    Each part needs a PostgreSQL server of its own: some journeys change settings of the whole server, such as
    synchronous_standby_names (StandbyModeTests), or its accounts (ScriptedRestore), which on a shared server would reach the
    parts running beside them. With -NewDatabaseServers one is made for each part, as on a CI runner. Otherwise each part
    takes HC360_TEST_DATABASE_<part> when they are set, or else starts a Docker container of its own (TestDatabase.cs).

    Before any test runs, xUnit lists the journeys whole and part by part, and the run stops unless the parts hold every
    journey exactly once. Afterwards the JUnit reports give each part's time and the slowest tests: in the run's summary on
    GitHub (GITHUB_STEP_SUMMARY), on the console elsewhere. A part that took longer than -WarnAfterMinutes adds a warning to
    the run, while there is still time before -Timeout stops one.

.PARAMETER Results
    The folder for the JUnit reports, one for each test assembly and each part, and the parts' output.

.PARAMETER Parts
    How many parts the journeys run in at the same time.

.PARAMETER Timeout
    How long each `dotnet test` may run before it is stopped as hung (Microsoft.Testing.Platform's --timeout).

.PARAMETER WarnAfterMinutes
    A part that runs longer than this warns in the run's summary.

.PARAMETER NewDatabaseServers
    Make a PostgreSQL server for each part from the runner's own (Windows only, PGBIN): a Windows service under the same
    account and with the same locale, on port 5441 and up, removed at the end.

.EXAMPLE
    ./tests/Invoke-DotNetTests.ps1 -Results "$env:RUNNER_TEMP/test-results" -NewDatabaseServers
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Results,
    [ValidateRange(1, 8)] [int] $Parts = 3,
    [string] $Timeout = '60m',
    [ValidateRange(1, 1440)] [int] $WarnAfterMinutes = 40,
    [switch] $NewDatabaseServers,
    [string] $Configuration = 'Release',
    [string] $Solution = 'HyFib.HealthCare360.slnx',
    [string] $Journeys = 'tests/HyFib.HealthCare360.IntegrationTests'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Results = [System.IO.Path]::GetFullPath($Results)
New-Item -ItemType Directory -Force -Path $Results | Out-Null
$invariant = [System.Globalization.CultureInfo]::InvariantCulture

# The journeys' test methods as xUnit's own runner in the test app lists them, for one part ("2/3") or all (""): no test runs.
function Get-Journeys([string] $Part) {
    $app = Get-ChildItem -LiteralPath (Join-Path $Journeys "bin/$Configuration") -Recurse -Filter 'HyFib.HealthCare360.IntegrationTests.dll' |
        Select-Object -First 1
    if (-not $app) { throw "The journeys are not built in $Configuration (dotnet build first)." }
    $env:HC360_TEST_SHARD = $Part
    try { $listed = & dotnet $app.FullName -list methods -noColor 2>&1 }
    finally { $env:HC360_TEST_SHARD = '' }
    if ($LASTEXITCODE -ne 0) { throw "xUnit could not list the journeys$(if ($Part) { " of part $Part" }): $($listed -join "`n")" }
    return [string[]]@($listed | ForEach-Object { "$_" -replace '\e\[[0-9;]*m', '' } | Where-Object { $_ -like 'HyFib.*' })
}

# Every journey in exactly one part, before an hour is spent finding out that some never ran.
function Assert-PartsHoldEveryJourney {
    $all = [System.Collections.Generic.HashSet[string]]::new([string[]]@(Get-Journeys ''), [StringComparer]::Ordinal)
    $parted = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $twice = [System.Collections.Generic.List[string]]::new()
    foreach ($part in 1..$Parts) {
        $listed = Get-Journeys "$part/$Parts"
        if ($listed.Count -eq 0) { throw "Part $part of $Parts holds no journey." }
        Write-Host ("Part {0} of {1}: {2} journeys" -f $part, $Parts, $listed.Count)
        foreach ($journey in $listed) { if (-not $parted.Add($journey)) { $twice.Add($journey) } }
    }
    $missing = @($all | Where-Object { -not $parted.Contains($_) })
    $unknown = @($parted | Where-Object { -not $all.Contains($_) })
    if ($all.Count -eq 0 -or $twice.Count -gt 0 -or $missing.Count -gt 0 -or $unknown.Count -gt 0) {
        throw "The parts do not hold every journey exactly once ($($all.Count) journeys; in two parts: $($twice -join ', '); in no part: $($missing -join ', '); in a part but not in the whole: $($unknown -join ', '))."
    }
    Write-Host "Every one of the $($all.Count) journeys is in exactly one of the $Parts parts."
}

$servers = [System.Collections.Generic.List[string]]::new()

# A PostgreSQL server for one part, made from the runner's own as its installer left it: a Windows service, which outlives no
# step's output as a process started here would, under the same account, with the same locale (so text sorts as there).
# Its data is thrown away after the run, so it need not survive a power cut: no flushing to the disk (fsync off).
function New-DatabaseServer([int] $Part) {
    if (-not $IsWindows -or -not $env:PGBIN) { throw '-NewDatabaseServers needs Windows and the runner''s PostgreSQL (PGBIN).' }
    $user = if ($env:PGUSER) { $env:PGUSER } else { 'postgres' }
    $password = if ($env:PGPASSWORD) { $env:PGPASSWORD } else { 'root' }
    $installed = Get-Service -Name 'postgresql*' | Select-Object -First 1
    $service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($installed.Name)'"
    $account = if ($service.StartName -eq 'LocalSystem') { @() } else { @('-U', $service.StartName) }
    $sid = if ($service.StartName -eq 'LocalSystem') { 'S-1-5-18' } else { (New-Object System.Security.Principal.NTAccount $service.StartName).Translate([System.Security.Principal.SecurityIdentifier]).Value }
    $env:PGPASSWORD = $password
    $locale = "$(& (Join-Path $env:PGBIN 'psql.exe') -X -h localhost -p 5432 -U $user -d postgres -A -t -c "SELECT datcollate FROM pg_database WHERE datname = 'template1'")".Trim()
    if ($LASTEXITCODE -ne 0 -or -not $locale) { throw 'Could not read the locale of the runner''s PostgreSQL on port 5432.' }

    $name = "hc360-journeys-$Part"
    $port = 5440 + $Part
    $data = Join-Path ($env:RUNNER_TEMP ?? [System.IO.Path]::GetTempPath()) $name
    $passwordFile = "$data-password.txt"
    [System.IO.File]::WriteAllText($passwordFile, $password)
    & (Join-Path $env:PGBIN 'initdb.exe') -D $data -U $user "--pwfile=$passwordFile" -A scram-sha-256 -E UTF8 "--locale=$locale" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "initdb failed for part $Part." }
    Remove-Item -LiteralPath $passwordFile
    Add-Content -LiteralPath (Join-Path $data 'postgresql.conf') -Value @(
        "port = $port", "listen_addresses = 'localhost'", 'fsync = off', 'full_page_writes = off', 'logging_collector = on')
    & icacls.exe $data /grant "*$($sid):(OI)(CI)F" /T /Q | Out-Null
    & (Join-Path $env:PGBIN 'pg_ctl.exe') register -N $name -D $data -S demand @account | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "pg_ctl register failed for part $Part." }
    $servers.Add($name)
    try {
        Start-Service -Name $name
        & (Join-Path $env:PGBIN 'pg_isready.exe') -h localhost -p $port -t 60 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "The PostgreSQL server of part $Part did not start on port $port." }
    }
    catch {
        Get-ChildItem -LiteralPath (Join-Path $data 'log') -File -ErrorAction SilentlyContinue | Get-Content | Write-Host
        throw
    }
    Write-Host "Part $Part runs on its own PostgreSQL server, the service $name on port $port."
    return "Host=localhost;Port=$port;Username=$user;Password=$password;Database=postgres"
}

function Remove-DatabaseServers {
    foreach ($name in $servers) {
        Stop-Service -Name $name -Force -ErrorAction SilentlyContinue
        & (Join-Path $env:PGBIN 'pg_ctl.exe') unregister -N $name | Out-Null
    }
}

# The PostgreSQL server of each part: one made here, the part's own HC360_TEST_DATABASE_<part>, or none, for a Docker container.
function Get-Databases {
    if ($NewDatabaseServers) { return [string[]]@(foreach ($part in 1..$Parts) { New-DatabaseServer $part }) }
    $named = [string[]]@(foreach ($part in 1..$Parts) { [Environment]::GetEnvironmentVariable("HC360_TEST_DATABASE_$part") ?? '' })
    $count = @($named | Where-Object { $_ }).Count
    if ($count -eq $Parts) { return $named }
    if ($count -gt 0) { throw "Name a PostgreSQL server for each of the $Parts parts (HC360_TEST_DATABASE_1 to HC360_TEST_DATABASE_$Parts), or for none." }
    if ($env:HC360_TEST_DATABASE -and $Parts -gt 1) {
        throw 'HC360_TEST_DATABASE names one PostgreSQL server for every part, and some journeys change settings of the whole server. Name one for each part (HC360_TEST_DATABASE_1 and up), or unset it for a Docker container each.'
    }
    # Empty, a part starts a Docker container of its own.
    return [string[]]@(foreach ($part in 1..$Parts) { $env:HC360_TEST_DATABASE ?? '' })
}

function Format-Minutes([TimeSpan] $Time) { '{0}m {1:00}s' -f [int][Math]::Floor($Time.TotalMinutes), $Time.Seconds }

function Read-Seconds([System.Xml.XmlElement] $Element) {
    $time = $Element.GetAttribute('time')
    if ($time) { [double]::Parse($time, $invariant) } else { 0.0 }
}

# The JUnit reports' suites (one for each test assembly and part) and test cases, with their times in seconds.
function Read-Reports {
    $suites = [System.Collections.Generic.List[object]]::new()
    $cases = [System.Collections.Generic.List[object]]::new()
    foreach ($file in Get-ChildItem -LiteralPath $Results -Recurse -Filter '*.junit.xml') {
        $report = [xml](Get-Content -LiteralPath $file.FullName -Raw)
        foreach ($suite in $report.SelectNodes('//testsuite')) {
            $suites.Add([pscustomobject]@{
                    # The suite is named by the test assembly's path.
                    Name    = [System.IO.Path]::GetFileNameWithoutExtension($suite.GetAttribute('name'))
                    Folder  = Split-Path -Leaf $file.DirectoryName
                    Tests   = [int]$suite.GetAttribute('tests')
                    Failed  = [int]$suite.GetAttribute('failures') + [int]$suite.GetAttribute('errors')
                    Seconds = Read-Seconds $suite
                })
            foreach ($case in $suite.SelectNodes('testcase')) {
                $cases.Add([pscustomobject]@{
                        Name    = $case.GetAttribute('name')
                        Seconds = Read-Seconds $case
                    })
            }
        }
    }
    return [pscustomobject]@{ Suites = $suites; Cases = $cases }
}

# How long each part and each test assembly took and the slowest tests, for the run's summary; and a warning while a part
# still has time in hand before the limit stops it.
function Write-TimeReport($Runs) {
    $reports = Read-Reports
    $lines = [System.Collections.Generic.List[string]]::new()
    $lines.Add('## Time the .NET tests took')
    $lines.Add('')
    $lines.Add("Each ``dotnet test`` below is stopped as hung after $Timeout, and warns after $WarnAfterMinutes minutes.")
    $lines.Add('')
    $lines.Add('| Run | Took | Result |')
    $lines.Add('|---|---|---|')
    foreach ($run in $Runs) { $lines.Add("| $($run.Name) | $(Format-Minutes $run.Took) | $(if ($run.ExitCode -eq 0) { 'passed' } else { "failed (exit code $($run.ExitCode))" }) |") }
    $lines.Add('')
    $lines.Add('| Test assembly | Tests | Failed | Took |')
    $lines.Add('|---|---:|---:|---|')
    $journeysName = [System.IO.Path]::GetFileName($Journeys.TrimEnd('/', '\'))
    foreach ($suite in $reports.Suites | Sort-Object Seconds -Descending) {
        # Part 1 of the journeys reports with the other test assemblies, in the results folder itself.
        $part = if ($suite.Folder -like 'journeys-*') { $suite.Folder } elseif ($suite.Name -eq $journeysName -and $Parts -gt 1) { 'journeys-1' }
        $name = $suite.Name -replace '^HyFib\.HealthCare360\.', ''
        $lines.Add("| $name$(if ($part) { " ($part)" }) | $($suite.Tests) | $($suite.Failed) | $(Format-Minutes ([TimeSpan]::FromSeconds($suite.Seconds))) |")
    }
    $lines.Add('')
    $lines.Add('| Slowest tests | Seconds |')
    $lines.Add('|---|---:|')
    foreach ($case in $reports.Cases | Sort-Object Seconds -Descending | Select-Object -First 20) {
        $lines.Add("| $($case.Name -replace '^HyFib\.HealthCare360\.', '' -replace '\|', '\|') | $($case.Seconds.ToString('0.0', $invariant)) |")
    }
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $lines }
    else { $lines | Write-Host }

    $longest = $Runs | Sort-Object Took -Descending | Select-Object -First 1
    if ($longest.Took.TotalMinutes -gt $WarnAfterMinutes) {
        Write-Host ("::warning title=The .NET tests are nearing their time limit::{0} took {1} of the {2} after which a run is stopped as hung (warned after {3} minutes). Add a part (-Parts in ci.yml) or speed up the slowest journeys: the run's summary lists them." -f $longest.Name, (Format-Minutes $longest.Took), $Timeout, $WarnAfterMinutes)
    }
}

$common = @('--no-build', '-c', $Configuration, '--timeout', $Timeout, '--report-xunit-junit')
$runs = [System.Collections.Generic.List[object]]::new()
try {
    Assert-PartsHoldEveryJourney
    # @(): PowerShell hands back a list of one as the string in it, and [0] of a string is its first letter.
    $databases = @(Get-Databases)

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $background = [System.Collections.Generic.List[object]]::new()
    foreach ($part in @(if ($Parts -ge 2) { 2..$Parts })) {
        $folder = Join-Path $Results "journeys-$part"
        $env:HC360_TEST_SHARD = "$part/$Parts"
        $env:HC360_TEST_DATABASE = $databases[$part - 1]
        $arguments = (@('test', '--project', "`"$Journeys`"") + $common + @('--results-directory', "`"$folder`"")) -join ' '
        $process = Start-Process -FilePath 'dotnet' -ArgumentList $arguments -NoNewWindow -PassThru `
            -RedirectStandardOutput "$folder.log" -RedirectStandardError "$folder.errors.log"
        $null = $process.Handle # Kept, so that its exit code can be read once it ends.
        # Its start, from here: once a process has ended, Linux no longer tells when it started.
        $background.Add([pscustomobject]@{ Part = $part; Process = $process; Started = [DateTime]::Now; Log = "$folder.log"; Errors = "$folder.errors.log" })
        Write-Host "Journeys, part $part of $Parts, started beside the rest (its output follows once it ends)."
    }

    $env:HC360_TEST_SHARD = "1/$Parts"
    $env:HC360_TEST_DATABASE = $databases[0]
    dotnet test --solution $Solution @common --results-directory $Results
    $runs.Add([pscustomobject]@{ Name = "Every test assembly, with part 1 of $Parts of the journeys"; Took = $clock.Elapsed; ExitCode = $LASTEXITCODE })

    foreach ($run in $background) {
        $run.Process.WaitForExit()
        $ended = try { $run.Process.ExitTime } catch { $null }
        if ($ended -isnot [DateTime]) { $ended = [DateTime]::Now }
        $runs.Add([pscustomobject]@{ Name = "Journeys, part $($run.Part) of $Parts"; Took = $ended - $run.Started; ExitCode = $run.Process.ExitCode })
        Write-Host "::group::Journeys, part $($run.Part) of ${Parts}: exit code $($run.Process.ExitCode)"
        Get-Content -LiteralPath $run.Log, $run.Errors | Write-Host
        Write-Host '::endgroup::'
    }
}
finally {
    $env:HC360_TEST_SHARD = ''
    Remove-DatabaseServers
}

Write-TimeReport $runs
$failed = @($runs | Where-Object ExitCode -NE 0)
if ($failed.Count -gt 0) {
    Write-Host "Failed: $(($failed | ForEach-Object Name) -join '; '). The step after this one lists the failed tests."
    exit 1
}
exit 0
