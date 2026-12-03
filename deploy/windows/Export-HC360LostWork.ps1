#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    After a failover, lists the work the old primary saved that its standby never received (SRS DED-20): the saves the
    hospital must enter again on the new primary, the rows they left, and the documents saved meanwhile.

.DESCRIPTION
    A standby takes over from the last change it received. Whatever the old primary saved after that, while the link
    between the two servers was down or before the old primary was switched off, is not on the new primary: it is in the
    old primary's data folder alone, which New-HC360Standby.ps1 -ReplaceExistingData moved aside
    (data.before-standby-<time>). Run this on that machine once it is the new primary's standby
    (docs/deployment/DEPLOYMENT.md, "Making the old primary the new standby"). It changes nothing in the new primary or
    its standby, and leaves the old data folder with the data it had.

    What was lost is read from PostgreSQL's own records, not guessed from times:
      1. Where the standby took over: the new primary's timeline history (pg_wal\0000000N.history) gives the point of the
         old primary's WAL, on its timeline, where the new timeline began. The old data folder must be of the same cluster
         (system identifier), on that earlier timeline.
      2. The old data folder is started read-only, on a private port of localhost, as a standby that follows nothing and
         reads no archive. PostgreSQL replays the WAL it has, as far as it is whole, and keeps every WAL file.
      3. The transactions the old primary committed after that point: its WAL from there to where PostgreSQL stopped
         replaying, read with pg_waldump. Every WAL file in between must be readable, or nothing is listed: a list without
         them would look complete and not be.
      4. The rows those transactions wrote, in every table: a row's current version carries the id of the transaction
         that wrote it (xmin), or of one of its savepoints. A transaction rolled back, whole or to a savepoint, wrote
         nothing that is listed. One that began before the standby took over and committed after is listed whole.
      5. The saves to enter again: HC360 writes an audit event in the transaction of every save, and the events of those
         transactions that the new primary does not have (by id and time) are the list. An event saved before the
         standby took over and only sealed after it is on the new primary already, and is left out. So are sign-ins and
         records viewed, searched or exported, told by their actions (a record's copy issued, or an ABDM consent, is a
         save filed in the same audit category as a read, and stays): nothing to enter again, they are counted in
         summary.txt and kept, with every other event, in rows\audit.audit_events.csv.
      6. The documents of those transactions that the new primary does not have are copied from the old primary's
         documents folder, encrypted as HC360 keeps them.
    Rows those transactions deleted are not listed, as their values can no longer be read; the list of saves shows the
    deletions staff made.

    It writes, in a folder only Administrators and SYSTEM can open, as it holds patient data:
      lost-work.csv      the saves to enter again, oldest first: when, who, what, and the patient's UHID and name
      transactions.csv   each transaction committed after the standby took over: when, and the rows it left by table
      rows\<table>.csv   those rows as the old primary left them, whole, with the id of the transaction that wrote each
      documents.csv      the documents saved meanwhile, with their files in documents\
      summary.txt        what was found, and how to read the above
    Times are in the old database's time zone (its TimeZone setting).

.EXAMPLE
    .\Export-HC360LostWork.ps1

    On the old primary, once it is the new primary's standby: reads the newest data folder moved aside beside this
    machine's PostgreSQL data folder, and writes the list to lost-work\<time> in HC360's data folder.
#>
[CmdletBinding()]
param(
    # The postgres password: the old primary's database has the new primary's accounts. Asked for when not given.
    [securestring] $PostgresSuperuserPassword,
    # The old primary's postgres password, if it was changed on the new primary since the failover: by default the same.
    [securestring] $OldPostgresSuperuserPassword,
    [string] $PostgresSuperuser = 'postgres',
    # The port of this machine's PostgreSQL: the new primary's standby, or the new primary itself.
    [int] $Port = 5432,
    # The old primary's data folder: by default the newest <data>.before-standby-<time> beside this machine's PostgreSQL
    # data folder.
    [string] $OldDataDirectory,
    # The new primary's timeline history file (pg_wal\0000000N.history): by default the newest in this machine's pg_wal.
    [string] $TimelineHistory,
    [string] $DatabaseName = 'hc360',
    # HC360's data folder on this machine, where the old primary kept its settings and documents.
    [string] $DataDirectory = (Join-Path $env:ProgramData 'HyFib\HealthCare360'),
    # Where to write the list, a folder that does not exist yet: by default lost-work\<time> in HC360's data folder.
    [string] $OutputDirectory,
    # How long PostgreSQL may take to replay the old WAL before the old database is read.
    [ValidateRange(60, 86400)] [int] $StartTimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# What this script pipes to psql is UTF-8, as psql reads it.
$OutputEncoding = New-Object System.Text.UTF8Encoding $false

# The Windows service the old database runs as while it is read: this script's own, removed at the end.
$ServiceName = 'hc360-lost-work'

function Write-Step([string] $Message) { Write-Host "==> $Message" -ForegroundColor Cyan }

# ---------------------------------------------------------------- PostgreSQL's files and HC360's settings (as in Install-HC360Server.ps1)
# These are the installer's own functions, kept the same (tests/deploy/Test-LostWorkScript.ps1 checks).

# The data folder in a PostgreSQL service's command line: pg_ctl runservice -N "name" -D "folder".
function Get-PgCtlDataDirectory([string] $CommandLine) {
    if ($CommandLine -match '(?:^|\s)-D\s*"([^"]+)"') { return $Matches[1] }
    if ($CommandLine -match '(?:^|\s)-D\s*([^\s"]+)') { return $Matches[1] }
    return $null
}

# A setting of PostgreSQL's configuration as the server reads it: the last line that sets it, postgresql.auto.conf
# (ALTER SYSTEM) after postgresql.conf. $null when neither sets it.
function Get-PostgresSetting([string[]] $Conf, [string[]] $AutoConf, [string] $Name) {
    $value = $null
    foreach ($line in @($Conf) + @($AutoConf)) {
        if ($line -match "^\s*$Name\s*=?\s*(?:'(?<quoted>(?:[^']|'')*)'|(?<plain>[^\s#']+))") {
            $value = if ($Matches.ContainsKey('quoted')) { $Matches['quoted'].Replace("''", "'") } else { $Matches['plain'] }
        }
    }
    return $value
}

# A text file's lines; none when there is no file.
function Read-TextLines([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return , @() }
    return , [string[]][System.IO.File]::ReadAllLines($Path)
}

# The PostgreSQL service of this machine that runs and listens on $Port, with the files its sign-in rules are in; $null
# when there is none.
function Find-PostgresService([int] $Port) {
    return Select-PostgresService @(Get-CimInstance -ClassName Win32_Service) $Port
}

# Of $Services (Name, PathName and State, as Win32_Service has them), the PostgreSQL service that runs and is set to
# listen on $Port. A stopped one is passed over: after an upgrade to a new PostgreSQL version, the old version's service
# often stays, stopped, set to the same port.
function Select-PostgresService([object[]] $Services, [int] $Port) {
    foreach ($service in $Services) {
        if ($service.State -ne 'Running' -or $service.PathName -notmatch 'pg_ctl(\.exe)?"?\s+runservice') { continue }
        $data = Get-PgCtlDataDirectory $service.PathName
        if (-not $data -or -not (Test-Path -LiteralPath (Join-Path $data 'postgresql.conf'))) { continue }
        $conf = Read-TextLines (Join-Path $data 'postgresql.conf')
        $auto = Read-TextLines (Join-Path $data 'postgresql.auto.conf')
        $configured = Get-PostgresSetting $conf $auto 'port'
        if (-not $configured) { $configured = '5432' }
        if (($configured -as [int]) -ne $Port) { continue }
        $files = @{}
        foreach ($setting in @(@('hba_file', 'pg_hba.conf'), @('ident_file', 'pg_ident.conf'))) {
            $file = Get-PostgresSetting $conf $auto $setting[0]
            if (-not $file) { $file = $setting[1] }
            $files[$setting[0]] = if ([System.IO.Path]::IsPathRooted($file)) { $file } else { Join-Path $data $file }
        }
        return [pscustomobject]@{ Name = $service.Name; DataDirectory = $data; HbaFile = $files['hba_file']; IdentFile = $files['ident_file'] }
    }
    return $null
}

# The settings file, or an empty one when there is none yet. It is read as UTF-8, as the server reads it: Windows
# PowerShell reads a file without a byte order mark as ANSI otherwise.
function Read-SettingsFile([string] $Path) {
    $text = if (Test-Path -LiteralPath $Path) { Get-Content -LiteralPath $Path -Raw -Encoding UTF8 }
    if (-not $text -or -not $text.Trim()) { return [pscustomobject]@{} }
    try { $settings = $text | ConvertFrom-Json }
    catch { throw "$Path is not valid JSON: $($_.Exception.Message) Correct it and run the installer again (Windows PowerShell does not accept comments in it). Nothing has been changed." }
    if ($settings -isnot [System.Management.Automation.PSCustomObject]) {
        throw "$Path does not hold a JSON object. Correct it and run the installer again. Nothing has been changed."
    }
    return $settings
}

# The property that holds the setting $Key, nested ("Backup": { "Directory": ... }) or with colons in its name
# ("Backup:Directory": ...), as the server reads either; $null when the file does not have it.
function Find-Setting($Node, [string] $Key) {
    if ($Node -isnot [System.Management.Automation.PSCustomObject]) { return $null }
    foreach ($property in $Node.PSObject.Properties) {
        if ($property.Name -eq $Key) { return $property }
        if ($Key.StartsWith($property.Name + ':', [System.StringComparison]::OrdinalIgnoreCase)) {
            $found = Find-Setting $property.Value $Key.Substring($property.Name.Length + 1)
            if ($found) { return $found }
        }
    }
    return $null
}

# The folder of pg_ctl.exe in a PostgreSQL service's command line, where psql.exe and pg_isready.exe are too.
function Get-PgCtlBinDirectory([string] $CommandLine) {
    if ($CommandLine -match '^\s*"([^"]*pg_ctl(?:\.exe)?)"' -or $CommandLine -match '^\s*(\S*pg_ctl(?:\.exe)?)\s') {
        return Split-Path -Parent $Matches[1]
    }
    return $null
}

# ---------------------------------------------------------------- what PostgreSQL's records say (tests/deploy/Test-LostWorkScript.ps1)

# A WAL position as PostgreSQL writes it (0/30061C8, or 0/030061C8 as pg_waldump does), as a number to compare.
function ConvertTo-Lsn([string] $Text) {
    if ($Text -notmatch '^\s*([0-9A-Fa-f]{1,8})/([0-9A-Fa-f]{1,8})\s*$') { throw "'$Text' is not a WAL position, such as 0/30061C8." }
    return [uint64]::Parse($Matches[1].PadLeft(8, '0') + $Matches[2].PadLeft(8, '0'), [System.Globalization.NumberStyles]::HexNumber, [System.Globalization.CultureInfo]::InvariantCulture)
}

# What pg_controldata, in English, says of a data folder: its cluster (system identifier), its state, and the timeline and
# WAL position of its last checkpoint.
function ConvertFrom-ControlData([string[]] $Lines) {
    $values = @{}
    foreach ($line in $Lines) {
        if ($line -match '^(?<name>[^:]+):\s+(?<value>.*?)\s*$') { $values[$Matches['name'].Trim()] = $Matches['value'] }
    }
    $names = [ordered] @{
        SystemIdentifier = 'Database system identifier'
        State = 'Database cluster state'
        CheckpointLsn = 'Latest checkpoint location'
        Timeline = "Latest checkpoint's TimeLineID"
    }
    $found = [ordered] @{}
    foreach ($key in $names.Keys) {
        if (-not $values.ContainsKey($names[$key])) { throw "pg_controldata did not give '$($names[$key])'." }
        $found[$key] = $values[$names[$key]]
    }
    if ($found['Timeline'] -notmatch '^\d+$') { throw "pg_controldata gave the timeline '$($found['Timeline'])'." }
    $found['Timeline'] = [int] $found['Timeline']
    return [pscustomobject] $found
}

# The lines of a timeline history file (pg_wal\0000000N.history): for each earlier timeline, the WAL position where the
# next one began.
function ConvertFrom-TimelineHistory([string[]] $Lines) {
    $points = @()
    foreach ($line in $Lines) {
        if ($line -match '^\s*(#|$)') { continue }
        if ($line -notmatch '^\s*(?<parent>\d+)\s+(?<lsn>[0-9A-Fa-f]{1,8}/[0-9A-Fa-f]{1,8})(\s|$)') { throw "'$line' is not a line of a timeline history file." }
        $points += [pscustomobject] @{ Parent = [int] $Matches['parent']; SwitchLsn = $Matches['lsn'] }
    }
    return , $points
}

# The timeline a history file is of: 00000002.history is timeline 2's.
function Get-HistoryTimeline([string] $Path) {
    $name = Split-Path -Leaf $Path
    if ($name -notmatch '^([0-9A-Fa-f]{8})\.history$') { throw "$Path is not a timeline history file (0000000N.history)." }
    return [Convert]::ToInt32($Matches[1], 16)
}

# The newest timeline history file in a pg_wal folder, the one of the highest timeline; $null when there is none.
function Find-TimelineHistory([string] $WalFolder) {
    $files = @(Get-ChildItem -LiteralPath $WalFolder -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^[0-9A-F]{8}\.history$' } | Sort-Object Name)
    if ($files.Count -eq 0) { return $null }
    return $files[-1].FullName
}

# Where the timeline this machine's PostgreSQL is on ($CurrentTimeline, its history $New) left the old primary's
# ($OldTimeline): the WAL position where it began, of the old primary's timeline. Throws when the old data folder is not of
# a timeline this one comes from: the branch points the two have in common ($Old, the old timeline's own history) must be
# the same.
function Get-SwitchPoint([object[]] $New, [object[]] $Old, [int] $OldTimeline, [int] $CurrentTimeline) {
    if ($OldTimeline -ge $CurrentTimeline) {
        throw "The old data folder is on timeline $OldTimeline, and this machine's PostgreSQL on timeline $($CurrentTimeline): it is not of a primary this one took over from. Give the old primary's data folder, moved aside after the failover, with -OldDataDirectory."
    }
    $point = @($New | Where-Object { $_.Parent -eq $OldTimeline })
    if ($point.Count -ne 1) {
        throw "This machine's PostgreSQL (timeline $CurrentTimeline) did not begin from timeline $OldTimeline, which the old data folder is on: its history begins from timeline(s) $((@($New | ForEach-Object { $_.Parent }) -join ', '))."
    }
    foreach ($earlier in $Old) {
        $same = @($New | Where-Object { $_.Parent -eq $earlier.Parent -and (ConvertTo-Lsn $_.SwitchLsn) -eq (ConvertTo-Lsn $earlier.SwitchLsn) })
        if ($same.Count -ne 1) {
            throw "The old data folder's timeline $OldTimeline began at $($earlier.SwitchLsn) of timeline $($earlier.Parent), which this machine's history does not say: the two are not one cluster's history."
        }
    }
    return $point[0].SwitchLsn
}

# The transactions that pg_waldump's listing of the Transaction resource manager, its times in UTC (TZ=UTC0), shows
# committed: each one's id, the ids of its savepoints (subtransactions), and the WAL position and time of its commit.
# A transaction rolled back, whole or to a savepoint, is not among them.
function ConvertFrom-WalDump([string[]] $Lines) {
    $commits = New-Object System.Collections.Generic.List[object]
    $formats = [string[]] @('yyyy-MM-dd HH:mm:ss.FFFFFFzzz', 'yyyy-MM-dd HH:mm:sszzz')
    foreach ($line in $Lines) {
        if ($line -notmatch '^rmgr: Transaction\s.*\sdesc: (?<kind>\S+)') { continue }
        if ($Matches['kind'] -cne 'COMMIT' -and $Matches['kind'] -cne 'COMMIT_PREPARED') { continue }
        if ($line -cnotmatch '\stx:\s*(?<tx>\d+), lsn: (?<lsn>[0-9A-F]+/[0-9A-F]+), .*\sdesc: COMMIT(?:_PREPARED (?<prepared>\d+):)? (?<at>\d{4}-\d\d-\d\d \d\d:\d\d:\d\d(?:\.\d{1,6})?) (?<zone>[^;\s]+)(?<rest>.*)$') {
            throw "pg_waldump wrote a commit this script cannot read: $line"
        }
        $xid = if ($Matches['prepared']) { [long] $Matches['prepared'] } else { [long] $Matches['tx'] }
        $lsn = $Matches['lsn']
        $zone = $Matches['zone']
        $time = $Matches['at']
        $rest = $Matches['rest']
        if ($zone -notin 'UTC', 'GMT', 'UCT') { throw "pg_waldump wrote a commit's time in the time zone $zone, not in UTC: $line" }
        $at = [DateTimeOffset]::ParseExact("$time+00:00", $formats, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::None)
        $subXids = @()
        if ($rest -match ';\s*subxacts:(?<subs>(?:\s+\d+)+)') { $subXids = @($Matches['subs'].Trim() -split '\s+' | ForEach-Object { [long] $_ }) }
        $commits.Add([pscustomobject] @{ Xid = $xid; Lsn = $lsn; At = $at; SubXids = $subXids })
    }
    return , $commits.ToArray()
}

# The ids of the transactions $Commits, and of their savepoints, in order.
function Get-CommittedXids([object[]] $Commits) {
    $xids = New-Object 'System.Collections.Generic.SortedSet[long]'
    foreach ($commit in $Commits) {
        [void] $xids.Add($commit.Xid)
        foreach ($sub in $commit.SubXids) { [void] $xids.Add($sub) }
    }
    return , [long[]] @($xids)
}

# What the transactions $Commits left, from the rows found of each ($Counts: table_name, xid, row_count, the xid being a
# transaction's or one of its savepoints'): by transaction, "table rows; table rows", and the rows by table.
function Measure-RowsLeft([object[]] $Commits, [object[]] $Counts) {
    $topOf = @{}
    foreach ($commit in $Commits) {
        $topOf[[string] $commit.Xid] = [string] $commit.Xid
        foreach ($sub in $commit.SubXids) { $topOf[[string] $sub] = [string] $commit.Xid }
    }
    $byTransaction = @{}
    $byTable = New-Object 'System.Collections.Generic.SortedDictionary[string,long]' ([System.StringComparer]::Ordinal)
    foreach ($row in $Counts) {
        $top = $topOf[[string] $row.xid]
        if (-not $top) { throw "Rows were found of transaction $($row.xid), which is not one of those that committed after the standby took over." }
        if (-not $byTransaction.ContainsKey($top)) { $byTransaction[$top] = New-Object 'System.Collections.Generic.SortedDictionary[string,long]' ([System.StringComparer]::Ordinal) }
        foreach ($tally in $byTransaction[$top], $byTable) {
            $before = [long] 0
            if ($tally.ContainsKey($row.table_name)) { $before = $tally[$row.table_name] }
            $tally[$row.table_name] = $before + [long] $row.row_count
        }
    }
    $text = @{}
    foreach ($commit in $Commits) {
        $key = [string] $commit.Xid
        $text[$key] = ''
        if ($byTransaction.ContainsKey($key)) { $text[$key] = (@($byTransaction[$key].GetEnumerator() | ForEach-Object { "$($_.Key) $($_.Value)" }) -join '; ') }
    }
    return [pscustomobject] @{ ByTransaction = $text; ByTable = $byTable }
}

# A text as an SQL string literal.
function ConvertTo-SqlLiteral([string] $Text) { return "'" + $Text.Replace("'", "''") + "'" }

# The SQL that names the transactions' ids for the queries after it: WITH lost (x) AS (...).
function New-LostXidsSql([long[]] $Xids) {
    return "WITH lost AS MATERIALIZED (SELECT x FROM unnest('{$($Xids -join ',')}'::xid[]) AS x)"
}

# The database's tables, a partitioned one whole: schema, name, and the name quoted for SQL. Unlogged tables are not
# among them: a standby cannot read them, and their rows never reach one.
function New-TablesSql {
    return @'
SELECT n.nspname AS table_schema, c.relname AS table_name, format('%I.%I', n.nspname, c.relname) AS quoted
FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition AND c.relpersistence = 'p'
  AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_toast%' AND n.nspname NOT LIKE 'pg\_temp\_%'
ORDER BY 1, 2
'@
}

# How many rows of each table ($Tables, as New-TablesSql gives them) the transactions $Xids wrote, by transaction or
# savepoint: table_name, xid, row_count. Every table is read whole: a transaction that began before the standby took over
# wrote some of its rows before then.
function New-RowCountSql([object[]] $Tables, [long[]] $Xids) {
    $parts = foreach ($table in $Tables) {
        "SELECT $(ConvertTo-SqlLiteral "$($table.table_schema).$($table.table_name)") AS table_name, t.xmin::text AS xid, count(*) AS row_count FROM $($table.quoted) t WHERE t.xmin IN (SELECT x FROM lost) GROUP BY 2"
    }
    return "$(New-LostXidsSql $Xids)`nSELECT * FROM (`n$(@($parts) -join "`nUNION ALL`n")`n) AS found ORDER BY 1, 2"
}

# The rows of $Table that the transactions $Xids wrote, whole, each with the id of the transaction that wrote it.
function New-RowExportSql([object] $Table, [long[]] $Xids) {
    return "$(New-LostXidsSql $Xids)`nSELECT t.xmin::text AS hc360_lost_xid, t.* FROM $($Table.quoted) t WHERE t.xmin IN (SELECT x FROM lost) ORDER BY t.xmin::text::bigint"
}

# The audit events the transactions $Xids wrote, or changed (an event is sealed after it is saved): id, time in UTC, and
# action.
function New-AuditCandidatesSql([long[]] $Xids) {
    return "$(New-LostXidsSql $Xids)`nSELECT e.id, to_char(e.occurred_at AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS.US') AS occurred_utc, e.action FROM audit.audit_events e WHERE e.xmin IN (SELECT x FROM lost) ORDER BY 1"
}

# Whether an audit event of $Action records a save that staff must enter again: not a sign-in or sign-out (auth.login...,
# auth.logout), nor a record viewed, searched or exported (patient.accessed, *.viewed, *.searched, *.exported). Those
# only record that someone did so, and commit on the primary alone while saving is paused for the standby, so after a
# failover they are many. Told by the action, not the category: a save's only event may be filed in the same category as
# a read (a record's copy issued, an ABDM consent decided).
function Test-SaveToEnterAgain([string] $Action) {
    if ($Action -ceq 'patient.accessed' -or $Action -ceq 'auth.logout' -or $Action.StartsWith('auth.login', [System.StringComparison]::Ordinal)) { return $false }
    foreach ($read in '.viewed', '.searched', '.exported') {
        if ($Action.EndsWith($read, [System.StringComparison]::Ordinal)) { return $false }
    }
    return $true
}

# Which of the audit events $Events (id, occurred_utc) the database has, with the same id and time: their ids.
function New-AuditPresentSql([object[]] $Events) {
    $values = @($Events | ForEach-Object { "($([long] $_.id), $(ConvertTo-SqlLiteral ([string] $_.occurred_utc + '+00'))::timestamptz)" }) -join ",`n"
    return "SELECT v.id FROM (VALUES $values) AS v (id, occurred_at)`nWHERE EXISTS (SELECT 1 FROM audit.audit_events e WHERE e.id = v.id AND e.occurred_at = v.occurred_at) ORDER BY 1"
}

# The saves to enter again: the audit events $EventIds the transactions $Xids wrote, oldest first, with the patient.
function New-LostWorkSql([long[]] $Xids, [long[]] $EventIds) {
    return "$(New-LostXidsSql $Xids)" + @"

SELECT to_char(e.occurred_at, 'YYYY-MM-DD HH24:MI:SS') AS "time", e.user_name AS "user", e.category, e.action,
       p.uhid, p.full_name AS patient, e.entity_type, e.entity_id, e.summary, e.id AS audit_event, e.xmin::text AS xid
FROM audit.audit_events e LEFT JOIN patients.patients p ON p.id = e.patient_id
WHERE e.id = ANY ('{$($EventIds -join ',')}'::bigint[]) AND e.xmin IN (SELECT x FROM lost)
ORDER BY e.occurred_at, e.id
"@
}

# The documents the transactions $Xids saved, or changed: their ids.
function New-DocumentCandidatesSql([long[]] $Xids) {
    return "$(New-LostXidsSql $Xids)`nSELECT f.id::text AS id FROM platform.stored_files f WHERE f.xmin IN (SELECT x FROM lost) ORDER BY 1"
}

# Which of the documents $Ids the database has: their ids.
function New-DocumentsPresentSql([string[]] $Ids) {
    $checked = @($Ids | ForEach-Object { ([guid] $_).ToString() })
    return "SELECT f.id::text AS id FROM platform.stored_files f WHERE f.id = ANY ('{$($checked -join ',')}'::uuid[]) ORDER BY 1"
}

# The documents $Ids, oldest first, with the patient and where HC360 stored each.
function New-DocumentsSql([string[]] $Ids) {
    $checked = @($Ids | ForEach-Object { ([guid] $_).ToString() })
    return @"
SELECT f.id::text AS document, f.file_name, f.category, f.content_type, f.size_bytes, p.uhid, p.full_name AS patient,
       to_char(f.created_at, 'YYYY-MM-DD HH24:MI:SS') AS saved, f.encryption_key_id, f.storage_path, f.xmin::text AS xid
FROM platform.stored_files f LEFT JOIN patients.patients p ON p.id = f.patient_id
WHERE f.id = ANY ('{$($checked -join ',')}'::uuid[])
ORDER BY f.created_at, f.id
"@
}

# The transactions $Commits, oldest first, with their times in the database's time zone and the rows each left
# ($RowsLeft: by transaction id, "table rows; ...").
function New-TransactionsSql([object[]] $Commits, [hashtable] $RowsLeft) {
    $values = for ($i = 0; $i -lt $Commits.Count; $i++) {
        $commit = $Commits[$i]
        $at = $commit.At.UtcDateTime.ToString('yyyy-MM-dd HH:mm:ss.ffffff', [System.Globalization.CultureInfo]::InvariantCulture) + '+00'
        "($i, $(ConvertTo-SqlLiteral ([string] $commit.Xid)), $(ConvertTo-SqlLiteral $at)::timestamptz, $(ConvertTo-SqlLiteral $commit.Lsn), $(ConvertTo-SqlLiteral (@($commit.SubXids) -join ' ')), $(ConvertTo-SqlLiteral $RowsLeft[[string] $commit.Xid]))"
    }
    return @"
SELECT v.xid, to_char(v.committed_at, 'YYYY-MM-DD HH24:MI:SS') AS committed, v.commit_lsn, v.savepoints, v.rows_left
FROM (VALUES $(@($values) -join ",`n")) AS v (n, xid, committed_at, commit_lsn, savepoints, rows_left)
ORDER BY v.n
"@
}

# A name made safe as a file name: characters Windows does not take in one are replaced.
function Get-SafeFileName([string] $Name) {
    return [regex]::Replace($Name, '[\\/:*?"<>|\x00-\x1F]', '_')
}

# Where the old primary stored a document, under its documents folder, or $null when $StoragePath is not one HC360 writes
# (yyyy\MM\<id>.bin): no other file is copied.
function Get-DocumentPath([string] $StoragePath) {
    if ($StoragePath -notmatch '^(\d{4})[\\/](\d{2})[\\/]([0-9A-Fa-f]{32}\.bin)$') { return $null }
    return [System.IO.Path]::Combine($Matches[1], $Matches[2], $Matches[3])
}

# The newest data folder New-HC360Standby.ps1 -ReplaceExistingData moved aside beside $Data
# (<data>.before-standby-yyyyMMdd-HHmmss); $null when there is none.
function Find-OldDataDirectory([string] $Data) {
    $parent = Split-Path -Parent $Data
    $leaf = Split-Path -Leaf $Data
    $found = @(Get-ChildItem -LiteralPath $parent -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name.StartsWith("$leaf.before-standby-", [System.StringComparison]::OrdinalIgnoreCase) -and $_.Name -match '\.before-standby-\d{8}-\d{6}$' } |
        Sort-Object Name)
    if ($found.Count -eq 0) { return $null }
    return $found[-1].FullName
}

# Where HC360 kept its documents on this machine: files in its data folder, or in the folder several nodes share.
function Get-DocumentsDirectory([string] $DataDirectory, $Settings) {
    $shared = Find-Setting $Settings 'HealthCare360:Cluster:SharedDirectory'
    if ($shared -and $shared.Value) { return [System.IO.Path]::Combine([Environment]::ExpandEnvironmentVariables([string] $shared.Value), 'files') }
    return [System.IO.Path]::Combine($DataDirectory, 'files')
}

# The options the old database is started with: read-only, as a standby that follows nothing, reads no archive and stops
# at no recovery target, on $Port of localhost alone. It keeps every WAL file (wal_keep_size), so that it can be read again:
# 2097151 MB, 2 TB, the most PostgreSQL takes on Windows, where a size in memory units stops there (MAX_KILOBYTES, as a
# long is 32 bits). A larger one, which PostgreSQL on Linux takes, stops it on Windows as it starts.
function New-ReadOnlyOptions([int] $Port) {
    $settings = @("port=$Port", 'listen_addresses=localhost', 'hot_standby=on', 'primary_conninfo=', 'primary_slot_name=',
        'restore_command=', 'archive_mode=off', 'recovery_target=', 'recovery_target_lsn=', 'recovery_target_name=',
        'recovery_target_time=', 'recovery_target_xid=', 'recovery_target_timeline=current', 'recovery_min_apply_delay=0',
        'wal_keep_size=2097151', 'shared_buffers=128MB', 'cluster_name=hc360-lost-work')
    return (@($settings | ForEach-Object { "-c $_" }) -join ' ')
}

# The account the old database runs as while it is read: PostgreSQL's own, when it needs no password (LocalSystem or
# NT AUTHORITY\...), as it ran before; else LocalSystem, as an account of another service (NT SERVICE\...) belongs to that
# service, and any other would need its password. Its arguments to pg_ctl register.
function Get-TemporaryServiceAccount([string] $Account) {
    if ($Account -and $Account -match '^NT AUTHORITY\\') { return , @('-U', $Account) }
    return , @()
}

# What PostgreSQL said since $Since, oldest first, when the old database did not start or stopped as it started. As a
# service it writes to Windows' Application event log until its own log is open, and when it cannot open it; then to the
# log folder of $DataDirectory (logging_collector).
function Get-StartFailureLog([string] $DataDirectory, [datetime] $Since) {
    $lines = New-Object System.Collections.Generic.List[string]
    try {
        $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'PostgreSQL'; StartTime = $Since } -MaxEvents 20 -ErrorAction Stop)
        [array]::Reverse($events)
        foreach ($entry in $events) {
            # Without PostgreSQL's message file registered, Windows has no text for the event: what PostgreSQL wrote is its data.
            $text = "$($entry.Message)"
            if (-not $text.Trim()) { $text = (@($entry.Properties | ForEach-Object { "$($_.Value)" }) -join ' ') }
            foreach ($line in ($text -split '\r?\n')) { if ($line.Trim()) { $lines.Add("    Application event log: $($line.Trim())") } }
        }
    }
    catch {
        # No such event source, no event since, or not Windows: nothing from there.
    }
    $newest = Get-ChildItem -LiteralPath (Join-Path $DataDirectory 'log') -File -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -ge $Since } | Sort-Object LastWriteTime | Select-Object -Last 1
    if ($newest) {
        foreach ($line in @(Get-Content -LiteralPath $newest.FullName -Tail 20 -ErrorAction SilentlyContinue)) {
            if ("$line".Trim()) { $lines.Add("    $($newest.Name): $line") }
        }
    }
    return , $lines.ToArray()
}

# A TCP port of localhost that nothing listens on now.
function Get-FreePort {
    $listener = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback), 0
    $listener.Start()
    try { return $listener.LocalEndpoint.Port }
    finally { $listener.Stop() }
}

# Makes $Path, a folder, and all it will hold, open to SYSTEM and Administrators alone.
function Set-PrivateFolderAcl([string] $Path) {
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    $inherit = [System.Security.AccessControl.InheritanceFlags] 'ContainerInherit, ObjectInherit'
    foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
        $acl.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule -ArgumentList (New-Object System.Security.Principal.SecurityIdentifier $sid), 'FullControl', $inherit, 'None', 'Allow'))
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

# ---------------------------------------------------------------- reading the two databases

# A PostgreSQL program in $Bin: name.exe on Windows.
function Get-PgTool([string] $Bin, [string] $Name) {
    foreach ($path in (Join-Path $Bin "$Name.exe"), (Join-Path $Bin $Name)) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { return $path }
    }
    throw "$Name was not found in $Bin, beside PostgreSQL's pg_ctl."
}

# Runs $Program with $Arguments with $Variables set for it alone (it inherits them), and messages in English, which this
# script reads. Its output lines; its exit code in $LASTEXITCODE.
function Invoke-WithEnvironment([string] $Program, [string[]] $Arguments, [hashtable] $Variables) {
    $all = @{ LC_ALL = 'C'; LC_MESSAGES = 'C'; LANGUAGE = 'en' }
    foreach ($name in $Variables.Keys) { $all[$name] = $Variables[$name] }
    $saved = @{}
    foreach ($name in $all.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
        Set-Item -LiteralPath "Env:\$name" -Value $all[$name]
    }
    try { return , @(& $Program @Arguments) }
    finally {
        foreach ($name in $saved.Keys) {
            if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "Env:\$name" -ErrorAction SilentlyContinue }
            else { Set-Item -LiteralPath "Env:\$name" -Value $saved[$name] }
        }
    }
}

# What pg_controldata says of the data folder $Data.
function Get-ControlData([string] $Bin, [string] $Data) {
    $lines = Invoke-WithEnvironment (Get-PgTool $Bin 'pg_controldata') @($Data) @{}
    if ($LASTEXITCODE -ne 0) { throw "pg_controldata could not read $Data (above)." }
    return ConvertFrom-ControlData $lines
}

# Runs $Sql with psql in database $Database on localhost:$Port as $User. With $OutFile, writes the result there as CSV in
# UTF-8 with a byte order mark (Excel then shows names in any script); without, returns its rows as text, | between fields.
function Invoke-Psql([string] $Psql, [int] $Port, [string] $Database, [string] $User, [securestring] $Password, [string] $Sql, [string] $OutFile) {
    $env:PGPASSWORD = [System.Net.NetworkCredential]::new('', $Password).Password
    $env:PGCLIENTENCODING = 'UTF8'
    try {
        $script = "SET statement_timeout = 0;`n$Sql"
        if ($OutFile) { $script | & $Psql -X -h localhost -p $Port -U $User -d $Database -v ON_ERROR_STOP=1 -q --csv -o $OutFile -f - }
        else { $output = @($script | & $Psql -X -h localhost -p $Port -U $User -d $Database -v ON_ERROR_STOP=1 -q -A -t -f -) }
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL on port $Port refused a query in database ${Database}: psql said why above." }
    }
    finally {
        Remove-Item Env:\PGPASSWORD, Env:\PGCLIENTENCODING -ErrorAction SilentlyContinue
    }
    if (-not $OutFile) { return , $output }
    $bytes = [System.IO.File]::ReadAllBytes($OutFile)
    $stream = [System.IO.File]::Create($OutFile)
    try {
        $stream.Write([byte[]] @(0xEF, 0xBB, 0xBF), 0, 3)
        $stream.Write($bytes, 0, $bytes.Length)
    }
    finally { $stream.Dispose() }
}

# The rows of $Sql's result as objects, read from a CSV file in $Work that is deleted after.
function Get-PsqlRows([string] $Psql, [int] $Port, [string] $Database, [string] $User, [securestring] $Password, [string] $Sql, [string] $Work) {
    $file = Join-Path $Work ([guid]::NewGuid().ToString('N') + '.csv')
    try {
        Invoke-Psql $Psql $Port $Database $User $Password $Sql $file
        return , @(Import-Csv -LiteralPath $file -Encoding UTF8)
    }
    finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
}

# Reads the old primary's data folder $OldData, and writes to $Output the work it saved after the standby took over.
# This machine's PostgreSQL (the new primary or its standby) runs on $CurrentPort from $CurrentData, whose pg_wal has the
# new timeline's history ($HistoryFile, by default the newest there). $StartOld starts the old database read-only on
# $ReadPort once standby.signal is in its folder, $TestOld says whether it still runs, $StopOld stops it. Returns what was
# found.
# Whether PostgreSQL has replayed all the WAL the old data folder holds. The replay position has not moved since the
# look before, and either its startup process waits for more WAL (RecoveryRetrieveRetryInterval), which it does only
# once neither the archive, pg_wal nor a primary has a further record, or pg_waldump finds no record after that position
# ($Followed false: Test-WalDumpListsRecord). A position held still is not the end by itself: a long record on a slow
# disk holds it while the replay goes on (pg_waldump then lists that record), and an end taken there would leave the
# work saved after it out of a list that looked whole. A replay that never gets there stops at -StartTimeoutSeconds.
function Test-ReplayEnded([string] $Replayed, [string] $WaitEvent, [string] $Before, $Followed = $null) {
    if (-not $Replayed -or $Replayed -ne $Before) { return $false }
    return [bool] ($WaitEvent -eq 'RecoveryRetrieveRetryInterval' -or $Followed -eq $false)
}

# Whether pg_waldump's output lists a record: its records start "rmgr:"; at the end of the WAL it lists none and says
# why (an invalid record length, a WAL file that is not there).
function Test-WalDumpListsRecord([string[]] $Lines) {
    return [bool] (@($Lines | Where-Object { "$_" -match '^rmgr:' }).Count -gt 0)
}

# What the old primary's WAL holds past $Switch, where the new primary's timeline began: 'none' when it ends there,
# 'range' when it goes on. One that ends before is refused: the standby received that WAL from the old primary, so this
# data folder is not the old primary's as it was when the standby took over (an older copy, or a damaged one), and it
# cannot show that nothing was lost.
function Get-LostRange([string] $Switch, [string] $End) {
    $from = ConvertTo-Lsn $Switch
    $to = ConvertTo-Lsn $End
    if ($to -lt $from) {
        throw "The old database's WAL ends at $End, before the new primary's timeline began at $($Switch): the standby received WAL from the old primary that this data folder does not hold. It is not the old primary's data folder as it was when the standby took over (an older copy, or a damaged one), so nothing is listed. Give the data folder the old primary last ran on."
    }
    if ($to -eq $from) { return 'none' }
    return 'range'
}

function Export-LostWork {
    param(
        [string] $Bin, [string] $OldData, [string] $CurrentData, [string] $HistoryFile, [int] $CurrentPort, [int] $ReadPort,
        [string] $Database, [string] $User, [securestring] $Password, [securestring] $OldPassword, [string] $DocumentsFolder,
        [string] $Output, [int] $StartTimeoutSeconds, [scriptblock] $StartOld, [scriptblock] $TestOld, [scriptblock] $StopOld,
        [scriptblock] $WhyStopped
    )
    $psql = Get-PgTool $Bin 'psql'
    $waldump = Get-PgTool $Bin 'pg_waldump'
    $isReady = Get-PgTool $Bin 'pg_isready'
    $work = Join-Path $Output 'work'
    New-Item -ItemType Directory -Force -Path $work | Out-Null

    Write-Step "Reading the old primary's data folder, $OldData"
    foreach ($folder in $OldData, $CurrentData) {
        if (-not (Test-Path -LiteralPath (Join-Path $folder 'PG_VERSION'))) { throw "$folder is not a PostgreSQL data folder: it has no PG_VERSION." }
    }
    $oldVersion = (Get-Content -LiteralPath (Join-Path $OldData 'PG_VERSION') -TotalCount 1).Trim()
    $currentVersion = (Get-Content -LiteralPath (Join-Path $CurrentData 'PG_VERSION') -TotalCount 1).Trim()
    if ($oldVersion -ne $currentVersion) { throw "The old data folder is of PostgreSQL $oldVersion, and this machine's of PostgreSQL $($currentVersion): read it with PostgreSQL $oldVersion's programs." }
    $old = Get-ControlData $Bin $OldData
    $current = Get-ControlData $Bin $CurrentData
    if ($old.SystemIdentifier -ne $current.SystemIdentifier) {
        throw "The old data folder is of another cluster (system identifier $($old.SystemIdentifier)) than this machine's PostgreSQL ($($current.SystemIdentifier)): the new primary was not copied from it."
    }
    Write-Host "    PostgreSQL $oldVersion, cluster $($old.SystemIdentifier), timeline $($old.Timeline), $($old.State), last checkpoint at $($old.CheckpointLsn)"

    if (-not $HistoryFile) {
        $HistoryFile = Find-TimelineHistory (Join-Path $CurrentData 'pg_wal')
        if (-not $HistoryFile) { throw "This machine's pg_wal ($(Join-Path $CurrentData 'pg_wal')) has no timeline history file: copy the newest 0000000N.history from the new primary's pg_wal, and give it with -TimelineHistory." }
    }
    $currentTimeline = Get-HistoryTimeline $HistoryFile
    $oldHistoryFile = Join-Path (Join-Path $OldData 'pg_wal') ('{0:X8}.history' -f $old.Timeline)
    $oldHistory = @()
    if ($old.Timeline -gt 1 -and (Test-Path -LiteralPath $oldHistoryFile)) { $oldHistory = ConvertFrom-TimelineHistory (Read-TextLines $oldHistoryFile) }
    $switch = Get-SwitchPoint (ConvertFrom-TimelineHistory (Read-TextLines $HistoryFile)) $oldHistory $old.Timeline $currentTimeline
    Write-Host "    The new primary's timeline $currentTimeline began at $switch of timeline $($old.Timeline) ($(Split-Path -Leaf $HistoryFile)): the standby had every change the old primary made before that point."

    Write-Step "Starting the old database read-only, on port $ReadPort of localhost"
    $signal = Join-Path $OldData 'standby.signal'
    $madeSignal = $false
    if (-not (Test-Path -LiteralPath $signal)) {
        [System.IO.File]::WriteAllBytes($signal, [byte[]] @())
        $madeSignal = $true
    }
    try {
        & $StartOld
        # PostgreSQL replays the WAL it has, as far as it is whole, then waits for more (Test-ReplayEnded): where it
        # stopped is the end of the old primary's work.
        $deadline = [DateTime]::UtcNow.AddSeconds($StartTimeoutSeconds)
        $end = $null
        $seen = $null
        while (-not $end) {
            if ([DateTime]::UtcNow -gt $deadline) { throw "The old database did not finish replaying its WAL within $StartTimeoutSeconds seconds (-StartTimeoutSeconds). Its log, in the log folder of $OldData, says how far it got." }
            if (-not (& $TestOld)) {
                $why = if ($WhyStopped) { "$(& $WhyStopped)" } else { '' }
                if (-not $why) { $why = "Its log, in the log folder of $OldData, says why; if it wrote none there, Windows' Application event log does." }
                throw "The old database stopped while it started read-only. $why"
            }
            & $isReady -h localhost -p $ReadPort -q
            if ($LASTEXITCODE -ne 0) { Start-Sleep -Seconds 1; continue }
            $state = (Invoke-Psql $psql $ReadPort 'postgres' $User $OldPassword "SELECT pg_is_in_recovery()::text, coalesce(pg_last_wal_replay_lsn()::text, ''), coalesce((SELECT wait_event FROM pg_stat_activity WHERE backend_type = 'startup'), '')")[0] -split '\|'
            if ($state[0] -ne 'true') { throw 'The old database started as a primary, not read-only: it is stopped now. Nothing was listed.' }
            $followed = $null
            if ($state[1] -and $state[1] -eq $seen -and $state[2] -ne 'RecoveryRetrieveRetryInterval') {
                # Held still, and not waiting for WAL: whether a record follows, which the replay is still at.
                $after = @(& $waldump --path (Join-Path $OldData 'pg_wal') --timeline ([string] $old.Timeline) --start $state[1] --limit 1 2>&1 | ForEach-Object { "$_" })
                $followed = Test-WalDumpListsRecord $after
            }
            if (Test-ReplayEnded $state[1] $state[2] $seen $followed) { $end = $state[1]; break }
            $seen = $state[1]
            Start-Sleep -Seconds 1
        }
        $identifier = "$((Invoke-Psql $psql $ReadPort 'postgres' $User $OldPassword 'SELECT system_identifier FROM pg_control_system()')[0])".Trim()
        if ($identifier -ne $old.SystemIdentifier) { throw "The old database says it is cluster $identifier, and pg_controldata said $($old.SystemIdentifier)." }
        if ("$((Invoke-Psql $psql $ReadPort 'postgres' $User $OldPassword "SELECT count(*) FROM pg_database WHERE datname = $(ConvertTo-SqlLiteral $Database)")[0])".Trim() -ne '1') {
            throw "The old database has no database $Database (-DatabaseName)."
        }
        $zone = "$((Invoke-Psql $psql $ReadPort $Database $User $OldPassword 'SHOW TimeZone')[0])".Trim()
        Write-Host "    It replayed the old primary's WAL up to $end, and waits for more: that is all it has."
        $range = Get-LostRange $switch $end

        $commits = @()
        if ($range -eq 'range') {
            Write-Step "Reading the transactions the old primary committed after $switch"
            $lines = Invoke-WithEnvironment $waldump @('--path', (Join-Path $OldData 'pg_wal'), '--timeline', [string] $old.Timeline, '--start', $switch, '--end', $end, '--rmgr=Transaction') @{ TZ = 'UTC0' }
            if ($LASTEXITCODE -ne 0) {
                throw "pg_waldump could not read all of the old primary's WAL from $switch to $end (above): a WAL file is missing or damaged. Nothing is listed, as a list without that WAL would look whole and not be."
            }
            $commits = ConvertFrom-WalDump $lines
        }

        $summary = New-Object System.Collections.Generic.List[string]
        $summary.Add('Work the old primary saved after the standby took over')
        $summary.Add('')
        $summary.Add("Old primary's data folder: $OldData")
        $summary.Add("    cluster $($old.SystemIdentifier), PostgreSQL $oldVersion, timeline $($old.Timeline), $($old.State)")
        $summary.Add("New primary: timeline $currentTimeline, which began at $switch of timeline $($old.Timeline).")
        if ($range -eq 'range') { $summary.Add("The old primary's WAL was read from $switch to $end, where it ends.") }
        else { $summary.Add("The old primary's WAL ends at $($end): the standby had received all of it.") }
        $summary.Add('')
        $result = [ordered] @{
            Output = $Output; Switch = $switch; End = $end; OldTimeline = $old.Timeline; CurrentTimeline = $currentTimeline; TimeZone = $zone
            Transactions = $commits.Count; RowsByTable = @{}; LostWork = 0; Documents = 0; Copied = 0; Missing = 0
        }
        if ($commits.Count -eq 0) {
            $summary.Add('Nothing: the old primary committed no transaction after the standby took over. No work needs to be entered again.')
        }
        else {
            $xids = Get-CommittedXids $commits
            Write-Step "Finding the rows $($commits.Count) transaction(s) left, in every table of $Database"
            $tables = Get-PsqlRows $psql $ReadPort $Database $User $OldPassword (New-TablesSql) $work
            $counts = @()
            if ($tables.Count -gt 0) { $counts = Get-PsqlRows $psql $ReadPort $Database $User $OldPassword (New-RowCountSql $tables $xids) $work }
            $rowsLeft = Measure-RowsLeft $commits $counts
            $result.RowsByTable = $rowsLeft.ByTable

            $rowsFolder = Join-Path $Output 'rows'
            New-Item -ItemType Directory -Force -Path $rowsFolder | Out-Null
            foreach ($table in $tables) {
                $name = "$($table.table_schema).$($table.table_name)"
                if ($rowsLeft.ByTable.ContainsKey($name)) {
                    Invoke-Psql $psql $ReadPort $Database $User $OldPassword (New-RowExportSql $table $xids) (Join-Path $rowsFolder ((Get-SafeFileName $name) + '.csv'))
                }
            }
            $transactionsFile = Join-Path $Output 'transactions.csv'
            Invoke-Psql $psql $ReadPort $Database $User $OldPassword (New-TransactionsSql $commits $rowsLeft.ByTransaction) $transactionsFile
            $listed = @(Import-Csv -LiteralPath $transactionsFile -Encoding UTF8)
            $summary.Add("$($commits.Count) transaction(s) committed after the standby took over, from $($listed[0].committed) to $($listed[-1].committed) ($zone).")
            if ($rowsLeft.ByTable.Count -gt 0) {
                $summary.Add('Rows they left, by table (rows\<table>.csv):')
                $width = (@($rowsLeft.ByTable.Keys | ForEach-Object { $_.Length }) | Measure-Object -Maximum).Maximum
                foreach ($entry in $rowsLeft.ByTable.GetEnumerator()) { $summary.Add("    $($entry.Key.PadRight($width))  $($entry.Value)") }
            }
            else { $summary.Add('They left no row: they deleted rows, or changed only PostgreSQL''s own catalogs.') }

            $hc360 = (Invoke-Psql $psql $ReadPort $Database $User $OldPassword "SELECT (to_regclass('audit.audit_events') IS NOT NULL AND to_regclass('patients.patients') IS NOT NULL)::text, (to_regclass('platform.stored_files') IS NOT NULL)::text")[0] -split '\|'
            $summary.Add('')
            if ($hc360[0] -eq 'true') {
                Write-Step 'Listing the saves the new primary does not have'
                $candidates = Get-PsqlRows $psql $ReadPort $Database $User $OldPassword (New-AuditCandidatesSql $xids) $work
                $present = @{}
                if ($candidates.Count -gt 0) {
                    foreach ($row in (Get-PsqlRows $psql $CurrentPort $Database $User $Password (New-AuditPresentSql $candidates) $work)) { $present[[string] $row.id] = $true }
                }
                $lost = @($candidates | Where-Object { -not $present.ContainsKey([string] $_.id) })
                $lostIds = [long[]] @($lost | Where-Object { Test-SaveToEnterAgain ([string] $_.action) } | ForEach-Object { [long] $_.id })
                Invoke-Psql $psql $ReadPort $Database $User $OldPassword (New-LostWorkSql $xids $lostIds) (Join-Path $Output 'lost-work.csv')
                $result.LostWork = $lostIds.Count
                $summary.Add("Saves to enter again on the new primary (lost-work.csv): $($lostIds.Count).")
                if ($present.Count -gt 0) { $summary.Add("    $($present.Count) audit event(s) these transactions changed, saved before the standby took over, are on the new primary already and left out.") }
                if ($lost.Count -gt $lostIds.Count) { $summary.Add("    $($lost.Count - $lostIds.Count) sign-in(s) and record view(s) recorded meanwhile are left out: nothing to enter again (rows\audit.audit_events.csv has them).") }
            }
            else { $summary.Add("Database $Database has no HC360 audit events (audit.audit_events, patients.patients): no list of saves was made.") }

            if ($hc360[1] -eq 'true') {
                Write-Step 'Copying the documents the new primary does not have'
                $rows = Get-PsqlRows $psql $ReadPort $Database $User $OldPassword (New-DocumentCandidatesSql $xids) $work
                $candidates = @($rows | ForEach-Object { [string] $_.id })
                $present = @{}
                if ($candidates.Count -gt 0) {
                    foreach ($row in (Get-PsqlRows $psql $CurrentPort $Database $User $Password (New-DocumentsPresentSql $candidates) $work)) { $present[[string] $row.id] = $true }
                }
                $lostDocuments = @($candidates | Where-Object { -not $present.ContainsKey($_) })
                $documents = @()
                if ($lostDocuments.Count -gt 0) { $documents = Get-PsqlRows $psql $ReadPort $Database $User $OldPassword (New-DocumentsSql $lostDocuments) $work }
                $copied = 0
                $missing = 0
                foreach ($document in $documents) {
                    $relative = Get-DocumentPath $document.storage_path
                    $copy = "not copied: HC360 does not store documents as '$($document.storage_path)'"
                    if ($relative) {
                        $source = Join-Path $DocumentsFolder $relative
                        if (Test-Path -LiteralPath $source -PathType Leaf) {
                            $target = Join-Path (Join-Path $Output 'documents') $relative
                            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                            Copy-Item -LiteralPath $source -Destination $target
                            $copy = Join-Path 'documents' $relative
                            $copied++
                        }
                        else {
                            $copy = "missing: there is no $source"
                            $missing++
                        }
                    }
                    $document | Add-Member -NotePropertyName copy -NotePropertyValue $copy
                }
                $columns = 'document', 'file_name', 'category', 'content_type', 'size_bytes', 'uhid', 'patient', 'saved', 'encryption_key_id', 'copy', 'xid'
                $csv = if ($documents.Count -gt 0) { @($documents | Select-Object $columns | ConvertTo-Csv -NoTypeInformation) } else { @(($columns | ForEach-Object { """$_""" }) -join ',') }
                [System.IO.File]::WriteAllLines((Join-Path $Output 'documents.csv'), [string[]] $csv, (New-Object System.Text.UTF8Encoding $true))
                $result.Documents = $documents.Count
                $result.Copied = $copied
                $result.Missing = $missing
                $summary.Add("Documents saved meanwhile (documents.csv): $($documents.Count), $copied copied to documents\, encrypted as HC360 stores them$(if ($missing) { "; $missing not found in $DocumentsFolder" }).")
            }

            $summary.Add('')
            $summary.Add('How to read this folder:')
            $summary.Add('    lost-work.csv     the saves to enter again on the new primary, oldest first: who saved what, for which patient (UHID);')
            $summary.Add('                      not sign-ins, nor records viewed, searched or exported.')
            $summary.Add('                      Check each against the new primary before entering it: staff may have entered it again already.')
            $summary.Add('    transactions.csv  every transaction the old primary committed after the standby took over, and the rows it left.')
            $summary.Add('    rows\             those rows, whole, as the old primary left them; hc360_lost_xid is the transaction that wrote each.')
            $summary.Add('    documents.csv     the documents saved meanwhile; documents\ has their files, as HC360 stored them (encrypted).')
            $summary.Add('Rows these transactions deleted are not listed: their values can no longer be read. lost-work.csv shows the deletions')
            $summary.Add('staff made. Times are in the time zone ' + $zone + '.')
            $summary.Add('')
            $summary.Add('This folder holds patient data: only Administrators and SYSTEM can open it. Delete it, and the old data folder,')
            $summary.Add('once the work is entered again.')
        }
        [System.IO.File]::WriteAllLines((Join-Path $Output 'summary.txt'), [string[]] $summary, (New-Object System.Text.UTF8Encoding $true))
        $result['Summary'] = [string[]] $summary
        return [pscustomobject] $result
    }
    finally {
        try { & $StopOld }
        catch { Write-Warning "The old database could not be stopped: $($_.Exception.Message)" }
        if ($madeSignal) { Remove-Item -LiteralPath $signal -Force -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- this machine
Write-Step 'Finding this machine''s PostgreSQL and the old primary''s data folder'
$postgres = Find-PostgresService $Port
if (-not $postgres) { throw "No running PostgreSQL service on this machine listens on port $Port. Start it, or give its port with -Port." }
$service = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($postgres.Name)'"
$bin = Get-PgCtlBinDirectory $service.PathName
$pgCtl = Get-PgTool $bin 'pg_ctl'
$data = $postgres.DataDirectory.TrimEnd('\')
if (-not $OldDataDirectory) {
    $OldDataDirectory = Find-OldDataDirectory $data
    if (-not $OldDataDirectory) {
        throw "There is no data folder moved aside beside $data (data.before-standby-<time>), where New-HC360Standby.ps1 -ReplaceExistingData leaves the old primary's. Give the old primary's data folder with -OldDataDirectory."
    }
}
$OldDataDirectory = (Resolve-Path -LiteralPath $OldDataDirectory).Path.TrimEnd('\')
if ($OldDataDirectory -eq $data) { throw "$OldDataDirectory is the data folder of this machine's running PostgreSQL ($($postgres.Name)): give the old primary's, moved aside." }
Write-Host "    This machine's PostgreSQL: service $($postgres.Name) ($($service.StartName)), data folder $data"

$settings = [pscustomobject] @{}
try { $settings = Read-SettingsFile (Join-Path $DataDirectory 'config\hc360.settings.json') }
catch { Write-Warning "HC360's settings could not be read ($($_.Exception.Message)): its documents are looked for in $(Join-Path $DataDirectory 'files')." }
$documentsFolder = Get-DocumentsDirectory $DataDirectory $settings
Write-Host "    The old primary's documents: $documentsFolder"

if (-not $PostgresSuperuserPassword) { $PostgresSuperuserPassword = Read-Host -AsSecureString "Password of PostgreSQL user '$PostgresSuperuser'" }
if (-not $OldPostgresSuperuserPassword) { $OldPostgresSuperuserPassword = $PostgresSuperuserPassword }

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $DataDirectory "lost-work\$(Get-Date -Format 'yyyyMMdd-HHmmss')" }
if (Test-Path -LiteralPath $OutputDirectory) { throw "$OutputDirectory exists already: give a new folder with -OutputDirectory." }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
Set-PrivateFolderAcl $OutputDirectory
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

# The old database runs as a service of its own while it is read: as PostgreSQL's account, which its folder lets in.
$readPort = Get-FreePort
$register = @('register', '-N', $ServiceName, '-D', $OldDataDirectory, '-S', 'demand', '-W') + (Get-TemporaryServiceAccount $service.StartName) + @('-o', (New-ReadOnlyOptions $readPort))
$removeService = {
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        & $pgCtl unregister -N $ServiceName | Out-Null
    }
}.GetNewClosure()
# What PostgreSQL said, should it not start or stop as it starts: the closures below read it through a variable they capture.
$readStartLog = ${function:Get-StartFailureLog}
$started = @{ At = Get-Date }
$startOld = {
    # Left by a run that was stopped half way.
    & $removeService
    & $pgCtl @register | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "pg_ctl could not register the service $ServiceName (above)." }
    $started.At = (Get-Date).AddSeconds(-2)
    try { Start-Service -Name $ServiceName -ErrorAction Stop }
    catch {
        $said = & $readStartLog $OldDataDirectory $started.At
        $why = if ($said.Count) { "PostgreSQL said:`r`n$($said -join "`r`n")" } else { "PostgreSQL wrote nothing about it in Windows' Application event log or in the log folder of $OldDataDirectory." }
        throw "The old database did not start read-only ($($_.Exception.Message.TrimEnd('.'))). $why"
    }
}.GetNewClosure()
$testOld = { $running = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue; return [bool] ($running -and $running.Status -eq 'Running') }.GetNewClosure()
$whyStopped = {
    $said = & $readStartLog $OldDataDirectory $started.At
    if ($said.Count) { return "PostgreSQL said:`r`n$($said -join "`r`n")" }
    return ''
}.GetNewClosure()

try {
    $found = Export-LostWork -Bin $bin -OldData $OldDataDirectory -CurrentData $data -HistoryFile $TimelineHistory -CurrentPort $Port -ReadPort $readPort `
        -Database $DatabaseName -User $PostgresSuperuser -Password $PostgresSuperuserPassword -OldPassword $OldPostgresSuperuserPassword `
        -DocumentsFolder $documentsFolder -Output $OutputDirectory -StartTimeoutSeconds $StartTimeoutSeconds -StartOld $startOld -TestOld $testOld -StopOld $removeService `
        -WhyStopped $whyStopped
}
catch {
    # What was written before the failure must not pass for the whole list.
    [System.IO.File]::WriteAllText((Join-Path $OutputDirectory 'INCOMPLETE.txt'), "This list is incomplete: Export-HC360LostWork.ps1 stopped before the end.`r`n$($_.Exception.Message)`r`nRun it again once that is put right.`r`n", (New-Object System.Text.UTF8Encoding $true))
    throw
}

Write-Host ''
foreach ($line in $found.Summary) { Write-Host $line }
Write-Host ''
Write-Host "Written to $OutputDirectory" -ForegroundColor Green
if ($found.Transactions -gt 0) {
    Write-Host 'Next: give lost-work.csv to the departments it names, to enter the work again on the new primary, each save checked'
    Write-Host 'there first. Keep this folder and the old data folder until that is done.'
}
