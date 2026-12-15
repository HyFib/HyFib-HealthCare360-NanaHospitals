#Requires -Version 5.1
<#
.SYNOPSIS
    Records the memory HC360 takes on the Server Node while users work, and says whether it stays level
    (docs/testing/LOAD-TESTS.md, "Memory with every user connected").

.DESCRIPTION
    Reads only, from Windows' own process counters, as Task Manager shows them: nothing is changed, nothing is installed,
    and the database is not opened. Every -IntervalSeconds it records:

    - the HC360 server's private working set (Task Manager's Memory column), private bytes (what it has committed),
      working set, handles and threads;
    - PostgreSQL's processes: how many there are (one for each open database connection, and a few of its own), and their
      private working sets added up. PostgreSQL's shared buffers are shared memory and are not in that sum: they are a
      cache of a fixed size (shared_buffers, which Install-PostgreSQL.ps1 sets to a quarter of the machine's memory);
    - the machine's available memory.

    Start it a minute before the users (or the load test) start: the first -BaselineMinutes are the server at rest. The
    next -WarmupMinutes are left out of the judgement while the users start and the caches fill. Over the rest, until
    the users stop, the trend of the server's committed memory (the median of the slopes between every two readings, so
    an hourly job's burst does not decide it) says how fast it grows: level when it grows by less than 20 MB, or 5% of
    what it holds, in an hour. Committed memory is what the server holds; its private working set, which Task Manager
    shows, is only the part Windows keeps in RAM, and falls when Windows trims it. The users stop -LoadMinutes after
    the rest (the load test's ramp and duration), or when -LoadEndFile appears; what is recorded after that is kept,
    and shown as what the server holds once they have gone, but it is not judged: memory given back when users leave
    would hide growth while they worked.

    Writes hc360-memory-<machine>-<date>.csv (every sample) and .md (the summary) in -OutputFolder. Neither holds
    anything but process sizes and counts, so both can be sent to HyFib as they are.

.EXAMPLE
    .\Measure-HC360Memory.ps1 -DurationMinutes 75 -Users 20 -LoadMinutes 61
    .\Measure-HC360Memory.ps1 -StopFile C:\HC360-LoadEvidence\stop -Users 20
#>
[CmdletBinding()]
param(
    [int] $DurationMinutes = 75,
    [int] $IntervalSeconds = 15,
    [int] $BaselineMinutes = 1,
    [int] $WarmupMinutes = 10,
    [int] $Users = 20,
    [string] $StopFile,
    [double] $LoadMinutes = 0,
    [string] $LoadEndFile,
    [string] $OutputFolder = (Get-Location).Path,
    [string] $ServerProcess = 'HyFib.HealthCare360.Server',
    [string] $DatabaseProcess = 'postgres'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Level: grows by less than this in an hour, or by less than this share of what the server holds, whichever is more.
$FlatMBPerHour = 20
$FlatSharePerHour = 0.05
# Too short a window after the warm-up to tell growth from noise.
$MinimumJudgedMinutes = 20

# The trend of y against x: the median of the slopes between every two readings (Theil-Sen). A burst that lasts some
# minutes, such as an hourly job's, moves it far less than it moves a least-squares line, so steady growth still shows.
function Get-TrendSlope([double[]] $X, [double[]] $Y) {
    $n = $X.Count
    if ($n -lt 2 -or $n -ne $Y.Count) { return 0.0 }
    $slopes = New-Object System.Collections.Generic.List[double]
    for ($i = 0; $i -lt $n - 1; $i++) {
        for ($j = $i + 1; $j -lt $n; $j++) {
            if ($X[$j] -ne $X[$i]) { $slopes.Add(($Y[$j] - $Y[$i]) / ($X[$j] - $X[$i])) }
        }
    }
    if ($slopes.Count -eq 0) { return 0.0 }
    $sorted = $slopes.ToArray()
    [Array]::Sort($sorted)
    $middle = [math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

function Get-Median([double[]] $Values) {
    if ($Values.Count -eq 0) { return $null }
    $sorted = @($Values | Sort-Object)
    $middle = [math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2 -eq 1) { return [double] $sorted[$middle] }
    return ([double] $sorted[$middle - 1] + [double] $sorted[$middle]) / 2
}

# One reading's sizes from Win32_PerfFormattedData_PerfProc_Process rows (Name, WorkingSetPrivate, PrivateBytes,
# WorkingSet, HandleCount, ThreadCount): the server's own row and PostgreSQL's rows added up. A process name repeated
# by Windows carries #1, #2... after it. PostgreSQL's helper programs (pg_ctl and the like) have names of their own.
function ConvertTo-MemorySample([object[]] $Rows, [double] $Minute, [double] $AvailableMB, [string] $Server, [string] $Database) {
    $MB = [double] 1MB
    $own = @($Rows | Where-Object { $_.Name -eq $Server -or $_.Name -like "$Server#*" })
    $db = @($Rows | Where-Object { $_.Name -eq $Database -or $_.Name -like "$Database#*" })
    $serverPrivate = $null; $serverCommitted = $null; $serverWorkingSet = $null; $handles = $null; $threads = $null
    if ($own.Count -gt 0) {
        $serverPrivate = [double] ($own | Measure-Object -Property WorkingSetPrivate -Sum).Sum / $MB
        $serverCommitted = [double] ($own | Measure-Object -Property PrivateBytes -Sum).Sum / $MB
        $serverWorkingSet = [double] ($own | Measure-Object -Property WorkingSet -Sum).Sum / $MB
        $handles = [int] ($own | Measure-Object -Property HandleCount -Sum).Sum
        $threads = [int] ($own | Measure-Object -Property ThreadCount -Sum).Sum
    }
    $dbPrivate = 0.0
    if ($db.Count -gt 0) { $dbPrivate = [double] ($db | Measure-Object -Property WorkingSetPrivate -Sum).Sum / $MB }
    return [pscustomobject]@{
        Minute             = [math]::Round($Minute, 3)
        ServerPrivateMB    = $serverPrivate
        ServerCommittedMB  = $serverCommitted
        ServerWorkingSetMB = $serverWorkingSet
        ServerHandles      = $handles
        ServerThreads      = $threads
        DatabaseProcesses  = $db.Count
        DatabasePrivateMB  = [math]::Round($dbPrivate, 1)
        AvailableMB        = [math]::Round($AvailableMB, 0)
    }
}

# What a measure did: at rest, once the users had all started, at its highest, steady over the last quarter of the
# judged window (its median, so one collection's swing does not decide it), its growth an hour over that window, and
# once the users had gone. The judged window runs from $JudgeFrom to $JudgeUntil, when the users stopped.
function Get-MeasureSummary([object[]] $Samples, [string] $Property, [double] $RestUntil, [double] $JudgeFrom, [double] $JudgeUntil = [double]::PositiveInfinity) {
    $present = @($Samples | Where-Object { $null -ne $_.$Property })
    if ($present.Count -eq 0) { return $null }
    $rest = @($present | Where-Object { $_.Minute -lt $RestUntil } | ForEach-Object { [double] $_.$Property })
    $judged = @($present | Where-Object { $_.Minute -ge $JudgeFrom -and $_.Minute -lt $JudgeUntil })
    $after = @($present | Where-Object { $_.Minute -ge $JudgeUntil } | ForEach-Object { [double] $_.$Property })
    $values = @($present | ForEach-Object { [double] $_.$Property })
    $summary = [ordered]@{
        Measure        = $Property
        AtRest         = Get-Median $rest
        Peak           = ($values | Measure-Object -Maximum).Maximum
        AfterWarmup    = $null
        Steady         = $null
        GrowthPerHour  = $null
        JudgedMinutes  = 0.0
        AfterLoad      = Get-Median $after
    }
    if ($judged.Count -ge 2) {
        $x = @($judged | ForEach-Object { [double] $_.Minute })
        $y = @($judged | ForEach-Object { [double] $_.$Property })
        $span = $x[$x.Count - 1] - $x[0]
        $lastQuarter = @($judged | Where-Object { $_.Minute -ge ($x[$x.Count - 1] - $span / 4) } | ForEach-Object { [double] $_.$Property })
        $summary.AfterWarmup = $y[0]
        $summary.Steady = Get-Median $lastQuarter
        $summary.GrowthPerHour = (Get-TrendSlope $x $y) * 60
        $summary.JudgedMinutes = $span
    }
    return [pscustomobject] $summary
}

# Level, growing, or too short a window to say: the judgement on the server's committed memory.
function Get-MemoryVerdict($Summary) {
    if ($null -eq $Summary -or $null -eq $Summary.GrowthPerHour) { return 'not judged: no samples after the warm-up' }
    if ($Summary.JudgedMinutes -lt $MinimumJudgedMinutes) {
        return "not judged: $([math]::Round($Summary.JudgedMinutes)) minutes after the warm-up, fewer than $MinimumJudgedMinutes"
    }
    $limit = [math]::Max($FlatMBPerHour, $FlatSharePerHour * $Summary.Steady)
    if ($Summary.GrowthPerHour -le $limit) { return "level (grows $([math]::Round($Summary.GrowthPerHour, 1)) MB an hour; limit $([math]::Round($limit, 1)))" }
    return "GROWING ($([math]::Round($Summary.GrowthPerHour, 1)) MB an hour; limit $([math]::Round($limit, 1)))"
}

function Format-MB($Value) {
    if ($null -eq $Value) { return '-' }
    return ('{0:N0}' -f [double] $Value)
}

function Format-MemoryReport([object[]] $Samples, [double] $RestUntil, [double] $JudgeFrom, [int] $UserCount, [string] $Machine, [double] $JudgeUntil = [double]::PositiveInfinity) {
    $server = Get-MeasureSummary $Samples 'ServerPrivateMB' $RestUntil $JudgeFrom $JudgeUntil
    $committed = Get-MeasureSummary $Samples 'ServerCommittedMB' $RestUntil $JudgeFrom $JudgeUntil
    $database = Get-MeasureSummary $Samples 'DatabasePrivateMB' $RestUntil $JudgeFrom $JudgeUntil
    $connections = Get-MeasureSummary $Samples 'DatabaseProcesses' $RestUntil $JudgeFrom $JudgeUntil
    $handles = Get-MeasureSummary $Samples 'ServerHandles' $RestUntil $JudgeFrom $JudgeUntil
    $available = Get-MeasureSummary $Samples 'AvailableMB' $RestUntil $JudgeFrom $JudgeUntil
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("## Memory on $Machine with $UserCount users")
    $lines.Add('')
    $lines.Add("Server's committed memory: **$(Get-MemoryVerdict $committed)**")
    $lines.Add('')
    $lines.Add('| Measure | At rest | After the warm-up | Steady (last quarter) | Peak | Growth an hour | After the users left |')
    $lines.Add('|---|--:|--:|--:|--:|--:|--:|')
    foreach ($row in @(
            @('HC360 server, private working set (MB)', $server),
            @('HC360 server, committed (MB)', $committed),
            @('PostgreSQL processes, private working sets (MB)', $database),
            @('PostgreSQL processes (connections and its own)', $connections),
            @('HC360 server, handles', $handles),
            @('Machine, available memory (MB)', $available))) {
        $s = $row[1]
        if ($null -eq $s) { $lines.Add("| $($row[0]) | - | - | - | - | - | - |"); continue }
        $lines.Add("| $($row[0]) | $(Format-MB $s.AtRest) | $(Format-MB $s.AfterWarmup) | $(Format-MB $s.Steady) | $(Format-MB $s.Peak) | $(Format-MB $s.GrowthPerHour) | $(Format-MB $s.AfterLoad) |")
    }
    $lines.Add('')
    if ($null -ne $committed -and $null -ne $committed.Steady -and $null -ne $committed.AtRest -and $UserCount -gt 0) {
        $total = $committed.Steady
        if ($null -ne $database -and $null -ne $database.Steady) { $total += $database.Steady }
        if ($committed.Steady -ge $committed.AtRest) {
            $serverEach = ($committed.Steady - $committed.AtRest) / $UserCount
            $dbEach = 0.0
            if ($null -ne $database -and $null -ne $database.Steady -and $null -ne $database.AtRest) { $dbEach = ($database.Steady - $database.AtRest) / $UserCount }
            $lines.Add("Each user adds about $([math]::Round($serverEach, 1)) MB to the server and $([math]::Round($dbEach, 1)) MB to PostgreSQL's processes; with $UserCount users the two take $(Format-MB $total) MB in all, beside PostgreSQL's shared buffers.")
        } else {
            $lines.Add("With $UserCount users the server and PostgreSQL's processes take $(Format-MB $total) MB in all, beside PostgreSQL's shared buffers. The server held more at rest, with start-up work it had not yet handed back, so no figure for each user can be taken from this run.")
        }
        $lines.Add('')
    }
    $until = if ([double]::IsPositiveInfinity($JudgeUntil)) { 'the end' } else { "minute $([math]::Round($JudgeUntil, 1)), when the users stopped" }
    $judged = if ($JudgeUntil -le $JudgeFrom) { "Not judged: the users stopped at minute $([math]::Round($JudgeUntil, 1)), before the warm-up ended at minute $($JudgeFrom)" } else { "Judged from minute $($JudgeFrom) to $($until)" }
    $lines.Add("$($judged): the first $RestUntil minute(s) are the server at rest, the next $($JudgeFrom - $RestUntil) the users starting and the caches filling. $($Samples.Count) samples.")
    return ($lines -join [Environment]::NewLine)
}

# The functions above are what tests/deploy/Test-MemorySampler.ps1 checks; the rest measures.
if (-not (Test-Path -LiteralPath $OutputFolder)) { New-Item -ItemType Directory -Path $OutputFolder -Force | Out-Null }
$judgeFrom = [double] ($BaselineMinutes + $WarmupMinutes)
$judgeUntil = if ($LoadMinutes -gt 0) { [double] ($BaselineMinutes + $LoadMinutes) } else { [double]::PositiveInfinity }
$stamp = Get-Date -Format 'yyyyMMdd-HHmm'
$machine = $env:COMPUTERNAME
$csv = Join-Path $OutputFolder "hc360-memory-$machine-$stamp.csv"
$md = Join-Path $OutputFolder "hc360-memory-$machine-$stamp.md"

Write-Host "Recording memory every $IntervalSeconds s for up to $DurationMinutes minutes into $csv"
if ($StopFile) { Write-Host "Create $StopFile to stop earlier." }
$samples = New-Object System.Collections.Generic.List[object]
$clock = [System.Diagnostics.Stopwatch]::StartNew()
$names = "Name = '$ServerProcess' OR Name LIKE '$ServerProcess#%' OR Name = '$DatabaseProcess' OR Name LIKE '$DatabaseProcess#%'"
try {
    while ($clock.Elapsed.TotalMinutes -lt $DurationMinutes) {
        if ($StopFile -and (Test-Path -LiteralPath $StopFile)) { break }
        if ($LoadEndFile -and [double]::IsPositiveInfinity($judgeUntil) -and (Test-Path -LiteralPath $LoadEndFile)) {
            $judgeUntil = $clock.Elapsed.TotalMinutes
            Write-Host "The users stopped at minute $([math]::Round($judgeUntil, 1)): what follows is recorded, not judged."
        }
        $rows = @(Get-CimInstance -ClassName Win32_PerfFormattedData_PerfProc_Process -Filter $names -Property Name, WorkingSetPrivate, PrivateBytes, WorkingSet, HandleCount, ThreadCount)
        $availableMB = [double] (Get-CimInstance -ClassName Win32_PerfFormattedData_PerfOS_Memory -Property AvailableMBytes).AvailableMBytes
        $sample = ConvertTo-MemorySample $rows $clock.Elapsed.TotalMinutes $availableMB $ServerProcess $DatabaseProcess
        $samples.Add($sample)
        $sample | Export-Csv -LiteralPath $csv -NoTypeInformation -Append
        if ($null -eq $sample.ServerPrivateMB) { Write-Warning "$ServerProcess is not running." }
        $wait = $IntervalSeconds * 1000 - ($clock.ElapsedMilliseconds % ($IntervalSeconds * 1000))
        Start-Sleep -Milliseconds ([int] $wait)
    }
}
finally {
    if ($samples.Count -gt 0) {
        $report = Format-MemoryReport $samples.ToArray() $BaselineMinutes $judgeFrom $Users $machine $judgeUntil
        [System.IO.File]::WriteAllText($md, $report + [Environment]::NewLine)
        Write-Host ''
        Write-Host $report
        Write-Host ''
        Write-Host "Written: $csv and $md"
    }
}
