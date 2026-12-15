<#
.SYNOPSIS
    Checks the arithmetic of the memory sampler (deploy/windows/Measure-HC360Memory.ps1): how one reading is read from
    Windows' process counters, the summary of a measure, and the judgement that the server's memory stays level. CI runs
    it in Windows PowerShell 5.1 and in PowerShell 7.

.DESCRIPTION
    Takes the script's functions from the script itself (running it would measure this machine) and checks them against
    readings made up for the purpose, with answers worked out by hand. Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\deploy\windows\Measure-HC360Memory.ps1')).Path
$ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref] $null, [ref] $null)
foreach ($name in 'Get-TrendSlope', 'Get-Median', 'ConvertTo-MemorySample', 'Get-MeasureSummary', 'Get-MemoryVerdict', 'Format-MB', 'Format-MemoryReport') {
    $function = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true))
    if ($function.Count -ne 1) { throw "Measure-HC360Memory.ps1 no longer defines $name." }
    . ([scriptblock]::Create($function[0].Extent.Text))
}

# The script's constants, which the verdict reads.
$text = [System.IO.File]::ReadAllText($path)
$FlatMBPerHour = 20
$FlatSharePerHour = 0.05
$MinimumJudgedMinutes = 20

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}
function Near([double] $Actual, [double] $Expected, [double] $Tolerance) { return [math]::Abs($Actual - $Expected) -le $Tolerance }

# The script is checked out with CRLF line endings on Windows (.gitattributes), so a line may end in a carriage return.
Assert ($text -match '(?m)^\$FlatMBPerHour = 20\r?$') 'the script calls level a growth under 20 MB an hour'
Assert ($text -match '(?m)^\$FlatSharePerHour = 0\.05\r?$') 'or under 5% of what the server holds'
Assert ($text -match '(?m)^\$MinimumJudgedMinutes = 20\r?$') 'and judges no window shorter than 20 minutes'
Assert ($text -notmatch 'Set-ItemProperty|Stop-Process|Restart-Service|ALTER SYSTEM|psql') 'it changes nothing on the machine and does not open the database'

Write-Host 'One reading, from the rows Windows gives'
$MB = [double] 1MB
$rows = @(
    [pscustomobject]@{ Name = 'HyFib.HealthCare360.Server'; WorkingSetPrivate = 400 * $MB; PrivateBytes = 520 * $MB; WorkingSet = 610 * $MB; HandleCount = 1200; ThreadCount = 40 },
    [pscustomobject]@{ Name = 'postgres'; WorkingSetPrivate = 10 * $MB; PrivateBytes = 12 * $MB; WorkingSet = 30 * $MB; HandleCount = 100; ThreadCount = 3 },
    [pscustomobject]@{ Name = 'postgres#1'; WorkingSetPrivate = 6 * $MB; PrivateBytes = 8 * $MB; WorkingSet = 20 * $MB; HandleCount = 90; ThreadCount = 3 },
    [pscustomobject]@{ Name = 'postgres#2'; WorkingSetPrivate = 4 * $MB; PrivateBytes = 5 * $MB; WorkingSet = 18 * $MB; HandleCount = 80; ThreadCount = 3 },
    [pscustomobject]@{ Name = 'pg_ctl'; WorkingSetPrivate = 99 * $MB; PrivateBytes = 99 * $MB; WorkingSet = 99 * $MB; HandleCount = 9; ThreadCount = 1 }
)
$one = ConvertTo-MemorySample $rows 2.5 8000 'HyFib.HealthCare360.Server' 'postgres'
Assert ($one.ServerPrivateMB -eq 400 -and $one.ServerCommittedMB -eq 520 -and $one.ServerWorkingSetMB -eq 610) "the server's private working set, committed memory and working set, in MB"
Assert ($one.ServerHandles -eq 1200 -and $one.ServerThreads -eq 40) 'its handles and threads'
Assert ($one.DatabaseProcesses -eq 3 -and $one.DatabasePrivateMB -eq 20) "PostgreSQL's three processes and their private working sets added up, pg_ctl left out"
Assert ($one.Minute -eq 2.5 -and $one.AvailableMB -eq 8000) 'the minute and the machine''s available memory'
$stopped = ConvertTo-MemorySample @($rows[1]) 3 8000 'HyFib.HealthCare360.Server' 'postgres'
Assert ($null -eq $stopped.ServerPrivateMB -and $stopped.DatabaseProcesses -eq 1) 'a server that is not running reads as no value, not as 0 MB'

Write-Host 'The median and the trend'
Assert ((Get-Median @(5, 1, 3)) -eq 3 -and (Get-Median @(4, 1, 3, 2)) -eq 2.5) 'the median of an odd and of an even count'
Assert ($null -eq (Get-Median @())) 'no median of nothing'
Assert (Near (Get-TrendSlope @(0, 1, 2, 3) @(10, 12, 14, 16)) 2 1e-9) 'a straight line: slope 2'
Assert (Near (Get-TrendSlope @(0, 1, 2, 3, 4, 5, 6, 7) @(10, 12, 14, 16, 90, 20, 22, 24)) 2 1e-9) 'one burst does not move it'
Assert ((Get-TrendSlope @(1) @(5)) -eq 0 -and (Get-TrendSlope @(2, 2) @(5, 9)) -eq 0) 'no trend from one reading, or from readings at one minute'

# An hour and a quarter at a sample a minute: a minute at rest (300 MB), the users starting, then the server holding.
function New-Run([double] $GrowthPerMinute) {
    $run = New-Object System.Collections.Generic.List[object]
    for ($m = 0; $m -le 75; $m++) {
        $server = 300.0
        if ($m -ge 1 -and $m -lt 11) { $server = 300 + 20 * ($m - 1) }
        elseif ($m -ge 11) { $server = 500 + $GrowthPerMinute * ($m - 11) + $(if ($m % 2 -eq 0) { 3 } else { -3 }) }
        $connections = $(if ($m -lt 1) { 8 } else { 22 })
        $run.Add([pscustomobject]@{ Minute = [double] $m; ServerPrivateMB = $server; ServerCommittedMB = $server + 100; ServerWorkingSetMB = $server + 150
                ServerHandles = 1000; ServerThreads = 40; DatabaseProcesses = $connections; DatabasePrivateMB = 5.0 * $connections; AvailableMB = 9000 })
    }
    return $run.ToArray()
}

Write-Host 'A level run'
$level = New-Run 0
$summary = Get-MeasureSummary $level 'ServerPrivateMB' 1 11
Assert ($summary.AtRest -eq 300) 'at rest: the median of the minute before the users'
Assert ($summary.AfterWarmup -eq 497) 'after the warm-up: the first judged sample'
Assert ((Near $summary.Steady 500 3) -and $summary.Peak -eq 503) 'steady about 500 MB, at most 503'
Assert ((Near $summary.GrowthPerHour 0 1) -and $summary.JudgedMinutes -eq 64) 'no growth over the 64 judged minutes'
Assert ((Get-MemoryVerdict $summary) -like 'level*') 'judged level'

Write-Host 'A run that grows'
$growing = Get-MeasureSummary (New-Run 1) 'ServerPrivateMB' 1 11
Assert (Near $growing.GrowthPerHour 60 1) '1 MB a minute is 60 MB an hour'
Assert ((Get-MemoryVerdict $growing) -like 'GROWING*') 'judged growing: over 20 MB and over 5% of about 560 MB'
$slow = Get-MeasureSummary (New-Run 0.25) 'ServerPrivateMB' 1 11
Assert ((Get-MemoryVerdict $slow) -like 'level*') '15 MB an hour is under the 20 MB limit'
$big = @(New-Run 0.375 | ForEach-Object { $_.ServerPrivateMB = $_.ServerPrivateMB * 4; $_ })
Assert ((Get-MemoryVerdict (Get-MeasureSummary $big 'ServerPrivateMB' 1 11)) -like 'level*') 'a server holding about 2 GB may grow by 5% of it (about 104 MB) an hour: 90 MB an hour is level'

Write-Host 'A run too short to judge'
$short = @($level | Where-Object { $_.Minute -le 25 })
Assert ((Get-MemoryVerdict (Get-MeasureSummary $short 'ServerPrivateMB' 1 11)) -like 'not judged*') '14 minutes after the warm-up is too few'
Assert ((Get-MemoryVerdict (Get-MeasureSummary @($level | Where-Object { $_.Minute -le 8 }) 'ServerPrivateMB' 1 11)) -like 'not judged*') 'and none at all says so'

Write-Host 'The report'
$report = Format-MemoryReport $level 1 11 20 'HC360-SRV'
Assert ($report -match 'with 20 users') 'names the users'
Assert ($report -match '\*\*level') 'gives the verdict in bold'
Assert ($report -match 'Each user adds about 9\.\d MB to the server and 3\.5 MB to PostgreSQL') 'each user: (497 - 300) / 20 MB to the server, (110 - 40) / 20 MB to PostgreSQL''s processes'
Assert ($report -match '\| PostgreSQL processes \(connections and its own\) \| 8 \| 22 \| 22 \| 22 \| 0 \| - \|') "PostgreSQL's processes at rest and with the users, and no after-the-users column without an end"

Write-Host 'A run that grows while the users work and drops once they stop'
# 1 MB a minute until minute 61, when the users stop and the server falls back to 350 MB.
$dropping = @(New-Run 1 | ForEach-Object { if ($_.Minute -ge 61) { $_.ServerPrivateMB = 350.0 }; $_ })
$masked = Get-MeasureSummary $dropping 'ServerPrivateMB' 1 11
Assert ((Get-MemoryVerdict $masked) -like 'GROWING*') 'judged to the end, the fall after the users stop slows the trend (to about 41 MB an hour) but does not hide it'
Assert ($null -eq $masked.AfterLoad) 'and nothing counts as after the users'
$windowed = Get-MeasureSummary $dropping 'ServerPrivateMB' 1 11 61
Assert ((Near $windowed.GrowthPerHour 60 1) -and $windowed.JudgedMinutes -eq 49) 'judged to minute 61: 60 MB an hour over 49 minutes'
Assert ((Get-MemoryVerdict $windowed) -like 'GROWING*') 'judged growing'
Assert ($windowed.AfterLoad -eq 350) 'after the users: the median of minutes 61 to 75'
$windowedReport = Format-MemoryReport $dropping 1 11 20 'HC360-SRV' 61
Assert ($windowedReport -match 'to minute 61, when the users stopped') 'says where the judging stopped'
Assert ($windowedReport -match '\| 350 \|') 'shows the server after the users left'

Write-Host 'A run whose users stop before the warm-up ends'
$early = Format-MemoryReport $level 1 11 20 'HC360-SRV' 4
Assert ($early -match 'Not judged: the users stopped at minute 4, before the warm-up ended at minute 11') 'says it is too short, not "from minute 11 to minute 4"'

if ($script:failures -gt 0) {
    Write-Host "$script:failures check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'All checks passed.'
