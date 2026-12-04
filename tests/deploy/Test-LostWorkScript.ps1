<#
.SYNOPSIS
    Checks Export-HC360LostWork.ps1's own functions (SRS DED-20): how it reads where the new primary's timeline began, the
    transactions the old primary committed after that in pg_waldump's listing, which rows and documents they left, and
    the queries and files it makes of them. CI runs it in Windows PowerShell 5.1 and in PowerShell 7, the two the script
    runs in.

.DESCRIPTION
    Takes the functions from the script itself and applies them to what PostgreSQL 16 printed in a failover made for the
    purpose: pg_controldata of the old primary's data folder, the new primary's timeline history, and pg_waldump's listing
    of the old primary's WAL after the switch. CI's Windows job then runs the script itself after a real failover
    (Test-StandbyReplication.ps1). Exit code 1 when a check fails.
#>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-ScriptFunctions([string] $Script) {
    $path = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..\deploy\windows\$Script")).Path
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref] $null, [ref] $null)
    $found = @{}
    foreach ($function in $ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) { $found[$function.Name] = $function.Extent.Text }
    return $found
}

$installer = Get-ScriptFunctions 'Install-HC360Server.ps1'
$failover = Get-ScriptFunctions 'Invoke-HC360Failover.ps1'
$lostWork = Get-ScriptFunctions 'Export-HC360LostWork.ps1'
foreach ($text in $lostWork.Values) { . ([scriptblock]::Create($text)) }

$script:failures = 0
function Assert([bool] $Condition, [string] $Message) {
    if ($Condition) { Write-Host "  ok    $Message" }
    else { Write-Host "  FAIL  $Message" -ForegroundColor Red; $script:failures++ }
}

function Test-Throws([scriptblock] $Action, [string] $Expected) {
    try { & $Action; return $false }
    catch { return $_.Exception.Message -like "*$Expected*" }
}

Write-Host 'It finds PostgreSQL and HC360''s settings as the installer and the failover do'
foreach ($name in 'Get-PgCtlDataDirectory', 'Get-PostgresSetting', 'Read-TextLines', 'Find-PostgresService', 'Select-PostgresService', 'Read-SettingsFile', 'Find-Setting') {
    Assert ($lostWork.ContainsKey($name) -and $lostWork[$name] -ceq $installer[$name]) "it has the installer's $name"
}
Assert ($lostWork.ContainsKey('Get-PgCtlBinDirectory') -and $lostWork['Get-PgCtlBinDirectory'] -ceq $failover['Get-PgCtlBinDirectory']) 'it has Invoke-HC360Failover.ps1''s Get-PgCtlBinDirectory'

Write-Host 'WAL positions'
Assert ((ConvertTo-Lsn '0/30061C8') -eq 0x30061C8) 'as the timeline history writes them'
Assert ((ConvertTo-Lsn '0/030061C8') -eq (ConvertTo-Lsn '0/30061C8')) 'and as pg_waldump does, zero-padded'
Assert ((ConvertTo-Lsn '1/0') -gt (ConvertTo-Lsn '0/FFFFFFFF') -and (ConvertTo-Lsn 'A/1') -eq 42949672961) 'the part before the slash counts 4 GB'
Assert (Test-Throws { ConvertTo-Lsn '0x30061C8' } 'is not a WAL position') 'anything else is refused'

Write-Host 'What pg_controldata says of the old data folder'
$controlData = @(
    'pg_control version number:            1300',
    'Catalog version number:               202307071',
    'Database system identifier:           7714137228858157777',
    'Database cluster state:               shut down',
    'pg_control last modified:             Tue Dec  1 01:12:28 2026',
    'Latest checkpoint location:           0/50000E8',
    'Latest checkpoint''s REDO location:    0/50000E8',
    'Latest checkpoint''s REDO WAL file:    000000010000000000000005',
    'Latest checkpoint''s TimeLineID:       1',
    'Latest checkpoint''s PrevTimeLineID:   1',
    'Latest checkpoint''s oldestXID''s DB:   1')
$read = ConvertFrom-ControlData $controlData
Assert ($read.SystemIdentifier -ceq '7714137228858157777' -and $read.State -ceq 'shut down' -and $read.CheckpointLsn -ceq '0/50000E8' -and $read.Timeline -eq 1) 'its cluster, state, last checkpoint and timeline'
Assert ($read.Timeline -is [int]) 'the timeline as a number'
Assert (Test-Throws { ConvertFrom-ControlData @($controlData | Where-Object { $_ -notlike 'Database system identifier*' }) } "did not give 'Database system identifier'") 'an output without the cluster''s identifier is refused'

Write-Host 'Where the new primary''s timeline began'
$history2 = ConvertFrom-TimelineHistory @('1	0/30061C8	no recovery target specified', '')
Assert ($history2.Count -eq 1 -and $history2[0].Parent -eq 1 -and $history2[0].SwitchLsn -ceq '0/30061C8') 'a history file of one line'
$history3 = ConvertFrom-TimelineHistory @('# written by hand', '1	0/30061C8	no recovery target specified', '2	0/5000000	no recovery target specified')
Assert ($history3.Count -eq 2 -and $history3[1].Parent -eq 2 -and $history3[1].SwitchLsn -ceq '0/5000000') 'one of two, past a comment'
Assert (Test-Throws { ConvertFrom-TimelineHistory @('one 0/30061C8') } 'is not a line of a timeline history file') 'a line of anything else is refused'
Assert ((Get-HistoryTimeline 'C:\pgdata\pg_wal\00000002.history') -eq 2 -and (Get-HistoryTimeline '0000000A.history') -eq 10) 'the timeline a history file is of, in hexadecimal'
Assert (Test-Throws { Get-HistoryTimeline '00000002.partial' } 'is not a timeline history file') 'of nothing else'
Assert ((Get-SwitchPoint $history2 @() 1 2) -ceq '0/30061C8') 'the old primary on timeline 1, the new on 2: where 2 began'
Assert ((Get-SwitchPoint $history3 (ConvertFrom-TimelineHistory @('1	0/30061C8	no recovery target specified')) 2 3) -ceq '0/5000000') 'the old on 2, whose own history agrees, the new on 3: where 3 began'
Assert (Test-Throws { Get-SwitchPoint $history3 (ConvertFrom-TimelineHistory @('1	0/4000000	no recovery target specified')) 2 3 } 'not one cluster''s history') 'an old timeline 2 that began elsewhere is another history: refused'
Assert (Test-Throws { Get-SwitchPoint $history2 @() 2 2 } 'it is not of a primary this one took over from') 'an old folder on the same timeline, or a later one, is refused'
Assert (Test-Throws { Get-SwitchPoint $history2 @() 3 5 } 'did not begin from timeline 3') 'and one on a timeline the new one did not begin from'

$wal = Join-Path ([System.IO.Path]::GetTempPath()) ('hc360-lost-work-test-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Force -Path (Join-Path $wal 'pg_wal') | Out-Null
    foreach ($file in '00000002.history', '00000003.history', '000000030000000000000005', '00000003000000000000000A.partial') {
        [System.IO.File]::WriteAllText((Join-Path (Join-Path $wal 'pg_wal') $file), '')
    }
    Assert ((Split-Path -Leaf (Find-TimelineHistory (Join-Path $wal 'pg_wal'))) -ceq '00000003.history') 'the newest history file in pg_wal is the highest timeline''s'
    Assert ($null -eq (Find-TimelineHistory (Join-Path $wal 'nowhere'))) 'none where there is none'

    Write-Host 'The old data folder, moved aside'
    $root = Join-Path $wal 'PostgreSQL'
    foreach ($folder in 'data', 'data.before-standby-20261130-101010', 'data.before-standby-20261201-090000', 'data.before-standby-copy', 'other.before-standby-20261202-000000') {
        New-Item -ItemType Directory -Force -Path (Join-Path $root $folder) | Out-Null
    }
    Assert ((Split-Path -Leaf (Find-OldDataDirectory (Join-Path $root 'data'))) -ceq 'data.before-standby-20261201-090000') 'the newest New-HC360Standby.ps1 moved aside beside the data folder'
    Assert ($null -eq (Find-OldDataDirectory (Join-Path $root 'pgdata'))) 'none beside a data folder that has none'
}
finally {
    Remove-Item -LiteralPath $wal -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'The transactions pg_waldump shows committed after the switch'
# What PostgreSQL 16's pg_waldump wrote (--rmgr=Transaction, TZ=UTC0) after a link was cut: an insert, an update, a
# delete, a transaction with a savepoint, one rolled back, one rolled back to a savepoint, then the end of the WAL. The
# prepared transaction's commit is written as PostgreSQL writes one.
$dump = @(
    'rmgr: Transaction len (rec/tot):     34/    34, tx:        733, lsn: 0/03006250, prev 0/03006210, desc: COMMIT 2026-12-01 00:41:38.647073 UTC',
    'rmgr: Transaction len (rec/tot):     34/    34, tx:        734, lsn: 0/030062C8, prev 0/03006278, desc: COMMIT 2026-12-01 00:41:38.648732 UTC',
    'rmgr: Transaction len (rec/tot):     34/    34, tx:        735, lsn: 0/03006328, prev 0/030062F0, desc: COMMIT 2026-12-01 00:41:38.649358 UTC',
    'rmgr: Transaction len (rec/tot):     46/    46, tx:        736, lsn: 0/03006480, prev 0/03006440, desc: COMMIT 2026-12-01 00:41:38.650141 UTC; subxacts: 737',
    'rmgr: Transaction len (rec/tot):     34/    34, tx:        738, lsn: 0/03006538, prev 0/030064F8, desc: ABORT 2026-12-01 00:41:38.650709 UTC',
    'rmgr: Transaction len (rec/tot):     34/    34, tx:        740, lsn: 0/03006678, prev 0/03006638, desc: ABORT 2026-12-01 00:41:38.650980 UTC',
    'rmgr: Transaction len (rec/tot):     34/    34, tx:        739, lsn: 0/030066A0, prev 0/03006678, desc: COMMIT 2026-12-01 00:41:38.651031 UTC',
    'rmgr: Transaction len (rec/tot):     82/    82, tx:          0, lsn: 0/030066F0, prev 0/030066A0, desc: COMMIT_PREPARED 742: 2026-12-01 00:41:39.000001 UTC; subxacts: 743 744; inval msgs: catcache 7',
    'rmgr: Standby     len (rec/tot):     50/    50, tx:          0, lsn: 0/03006740, prev 0/030066F0, desc: RUNNING_XACTS nextXid 745 latestCompletedXid 744 oldestRunningXid 745',
    'pg_waldump: error: error in WAL record at 0/30066C8: invalid record length at 0/3006740: expected at least 24, got 0')
$commits = ConvertFrom-WalDump $dump
Assert ($commits.Count -eq 6) "the six commits, not the two transactions rolled back (found $($commits.Count))"
Assert ((@($commits | ForEach-Object { $_.Xid }) -join ',') -ceq '733,734,735,736,739,742') 'in the order they committed, a prepared transaction by its own id'
Assert ((@($commits[3].SubXids) -join ',') -ceq '737' -and (@($commits[5].SubXids) -join ',') -ceq '743,744' -and @($commits[0].SubXids).Count -eq 0) 'with the ids of their savepoints'
Assert ($commits[0].Lsn -ceq '0/03006250' -and $commits[0].At -eq [DateTimeOffset]::new(2026, 12, 1, 0, 41, 38, [TimeSpan]::Zero).AddTicks(6470730)) 'where and when each committed, in UTC to the microsecond'
Assert (((Get-CommittedXids $commits) -join ',') -ceq '733,734,735,736,737,739,742,743,744') 'every id their rows can carry: theirs and their savepoints'''
Assert ((ConvertFrom-WalDump @('pg_waldump: error: could not find a valid record after 0/3006740')).Count -eq 0) 'no commit in a listing with none'
Assert (Test-Throws { ConvertFrom-WalDump @('rmgr: Transaction len (rec/tot):     34/    34, tx:        733, lsn: 0/03006250, prev 0/03006210, desc: COMMIT 2026-12-01 06:11:38.647073 IST') } 'not in UTC') 'a time in another zone than UTC is refused'
Assert (Test-Throws { ConvertFrom-WalDump @('rmgr: Transaction len (rec/tot):     34/    34, tx:        733, lsn: 0/03006250, prev 0/03006210, desc: COMMIT at 00:41') } 'cannot read') 'a commit written otherwise is refused, not passed over'

Write-Host 'The rows they left'
$counts = @(
    [pscustomobject] @{ table_name = 'audit.audit_events'; xid = '736'; row_count = '1' },
    [pscustomobject] @{ table_name = 'audit.audit_events'; xid = '737'; row_count = '2' },
    [pscustomobject] @{ table_name = 'patients.patients'; xid = '737'; row_count = '1' },
    [pscustomobject] @{ table_name = 'public.notes'; xid = '733'; row_count = '1' })
$left = Measure-RowsLeft $commits $counts
Assert ($left.ByTransaction['736'] -ceq 'audit.audit_events 3; patients.patients 1') 'a savepoint''s rows are its transaction''s'
Assert ($left.ByTransaction['733'] -ceq 'public.notes 1' -and $left.ByTransaction['735'] -ceq '') 'a transaction that left no row (it deleted one) is listed, with none'
Assert ($left.ByTable['audit.audit_events'] -eq 3 -and $left.ByTable['patients.patients'] -eq 1 -and $left.ByTable.Count -eq 3) 'and the rows by table'
Assert (Test-Throws { Measure-RowsLeft $commits @([pscustomobject] @{ table_name = 'public.notes'; xid = '738'; row_count = '1' }) } 'is not one of those that committed') 'rows of a transaction that did not commit after the switch are refused'

Write-Host 'The queries'
Assert ((New-LostXidsSql ([long[]] @(733, 737))) -ceq "WITH lost AS MATERIALIZED (SELECT x FROM unnest('{733,737}'::xid[]) AS x)") 'the ids, once, for every query to read'
$tables = @([pscustomobject] @{ table_schema = 'audit'; table_name = 'audit_events'; quoted = 'audit.audit_events' }, [pscustomobject] @{ table_schema = 'public'; table_name = 'Odd''s'; quoted = 'public."Odd''s"' })
$countSql = New-RowCountSql $tables ([long[]] @(733))
Assert ($countSql -like "*SELECT 'audit.audit_events' AS table_name, t.xmin::text AS xid, count(*) AS row_count FROM audit.audit_events t WHERE t.xmin IN (SELECT x FROM lost) GROUP BY 2*" -and $countSql -like "*UNION ALL*FROM public.""Odd's"" t*") 'every table counted by transaction, its name quoted as PostgreSQL quoted it'
Assert ($countSql -like "*SELECT 'public.Odd''s' AS table_name*") 'and named as a string, its quote doubled'
Assert ((New-RowExportSql $tables[0] ([long[]] @(733))) -like '*SELECT t.xmin::text AS hc360_lost_xid, t.* FROM audit.audit_events t WHERE t.xmin IN (SELECT x FROM lost)*') 'the rows of a table, whole, with the transaction that wrote each'
$present = New-AuditPresentSql @([pscustomobject] @{ id = '3'; occurred_utc = '2026-12-01 01:10:29.690699' })
Assert ($present -like "*VALUES (3, '2026-12-01 01:10:29.690699+00'::timestamptz)*" -and $present -like '*e.id = v.id AND e.occurred_at = v.occurred_at*') 'an audit event is on the new primary only with the same id and time: an id is reused there'
Assert (Test-Throws { New-AuditPresentSql @([pscustomobject] @{ id = '3); DROP TABLE x; --'; occurred_utc = '2026-12-01' }) } '') 'an id that is not a number is refused'
Assert ((New-LostWorkSql ([long[]] @(733)) ([long[]] @())) -like "*e.id = ANY ('{}'::bigint``[``])*") 'no saves to list: an empty list, with its columns'
Assert ((New-AuditCandidatesSql ([long[]] @(733))) -like '*SELECT e.id, *, e.action FROM audit.audit_events e WHERE e.xmin IN (SELECT x FROM lost)*') 'the audit events those transactions wrote, each with its action'
$saves = @('patient.registered', 'document.uploaded', 'record.copy_issued', 'abdm.consent_decided', 'auth.password_changed', 'user.mfa_reset')
Assert (@($saves | Where-Object { -not (Test-SaveToEnterAgain $_) }).Count -eq 0) 'saves are saves to enter again: a record''s copy issued and an ABDM consent too, though filed as record access (phi)'
$reads = @('patient.accessed', 'auth.login', 'auth.login_failed', 'auth.login_locked', 'auth.logout', 'ward.handovers.viewed', 'patient.searched', 'analytics.report.exported')
Assert (@($reads | Where-Object { Test-SaveToEnterAgain $_ }).Count -eq 0) 'a sign-in, or a record viewed, searched or exported, is not: lost-work.csv leaves it out (code review DL-10)'
Assert ((New-DocumentsPresentSql @('0193A000-0000-7000-8000-0000000000D2')) -like "*'{0193a000-0000-7000-8000-0000000000d2}'::uuid``[``]*") 'documents by id'
Assert (Test-Throws { New-DocumentsSql @("x'); DROP TABLE x; --") } '') 'an id that is not one is refused'
$transactions = New-TransactionsSql @($commits[3]) @{ '736' = 'audit.audit_events 3' }
Assert ($transactions -like "*(0, '736', '2026-12-01 00:41:38.650141+00'::timestamptz, '0/03006480', '737', 'audit.audit_events 3')*") 'the transactions, their times read by PostgreSQL in the database''s time zone'
Assert ((ConvertTo-SqlLiteral "O'Brien") -ceq "'O''Brien'") 'a string''s quotes doubled'

Write-Host 'Where the old primary''s WAL ends'
Assert (Test-ReplayEnded '0/7304B508' 'RecoveryRetrieveRetryInterval' '0/7304B508') 'replay waits for more WAL, at the position of the look before: the end'
Assert (Test-ReplayEnded '0/7304B508' '' '0/7304B508' $false) 'held still with no record after it, which pg_waldump shows: the end too'
Assert (-not (Test-ReplayEnded '0/7304B508' '' '0/7304B508')) 'not a position held still alone'
Assert (-not (Test-ReplayEnded '0/7304B508' '' '0/7304B508' $true)) 'not while a record follows, which the startup process is at (a long record on a slow disk)'
Assert (-not (Test-ReplayEnded '0/7304B508' 'RecoveryConflictSnapshot' '0/7304B508' $true)) 'not while replay waits for a query'
Assert (-not (Test-ReplayEnded '0/7304C000' 'RecoveryRetrieveRetryInterval' '0/7304B508' $false)) 'not while the position still moves'
Assert (-not (Test-ReplayEnded '' 'RecoveryRetrieveRetryInterval' '')) 'not before anything was replayed'
Assert (Test-WalDumpListsRecord @('rmgr: Heap        len (rec/tot):     54/    54, tx:        771, lsn: 0/7304B508, prev 0/7304B4D0, desc: INSERT off: 4, flags: 0x00')) 'pg_waldump''s record'
Assert (-not (Test-WalDumpListsRecord @('pg_waldump: error: error in WAL record at 0/7304B508: invalid record length at 0/7304B540: expected at least 24, got 0'))) 'none at the end of the WAL'
Assert (-not (Test-WalDumpListsRecord @("pg_waldump: error: could not find file ""000000010000000000000074"": No such file or directory"))) 'none past the last WAL file'
Assert (-not (Test-WalDumpListsRecord @('pg_waldump: error: could not find a valid record after 0/66000000'))) 'none after the last record, as PostgreSQL 16 says it at a WAL file''s end'
Assert ((Get-LostRange '0/7304B508' '0/74000028') -ceq 'range') 'the WAL past the switch point is read'
Assert ((Get-LostRange '0/7304B508' '0/7304B508') -ceq 'none') 'none past it: the standby had it all'
Assert (Test-Throws { Get-LostRange '0/7304B508' '0/73000000' } 'before the new primary''s timeline began') 'a data folder whose WAL ends before the switch point is refused, not taken to have lost nothing'

Write-Host 'Files and folders'
Assert ((Get-SafeFileName 'public.a:b/c') -ceq 'public.a_b_c') 'a table''s name as a file name'
Assert ((Get-DocumentPath '2026\12\0193a0000000700080000000000000d2.bin') -ceq [System.IO.Path]::Combine('2026', '12', '0193a0000000700080000000000000d2.bin')) 'a document where HC360 stored it'
Assert ((Get-DocumentPath '2026/12/0193a0000000700080000000000000d2.bin') -ceq [System.IO.Path]::Combine('2026', '12', '0193a0000000700080000000000000d2.bin')) 'written with forward slashes too'
Assert ($null -eq (Get-DocumentPath '..\..\Windows\win.ini') -and $null -eq (Get-DocumentPath '2026\12\..\..\..\x.bin') -and $null -eq (Get-DocumentPath 'C:\keys\hc360.key')) 'nothing else is copied'
$settings = [pscustomobject] @{ HealthCare360 = [pscustomobject] @{ Cluster = [pscustomobject] @{ SharedDirectory = 'D:\HC360-Shared' } } }
Assert ((Get-DocumentsDirectory 'C:\ProgramData\HyFib\HealthCare360' $settings) -ceq [System.IO.Path]::Combine('D:\HC360-Shared', 'files')) 'the documents of nodes that share a folder are there, on a drive this session may not have'
Assert ((Get-DocumentsDirectory 'C:\ProgramData\HyFib\HealthCare360' ([pscustomobject] @{})) -ceq [System.IO.Path]::Combine('C:\ProgramData\HyFib\HealthCare360', 'files')) 'else in HC360''s data folder'

Write-Host 'The old database, started read-only'
$options = New-ReadOnlyOptions 49152
foreach ($setting in 'port=49152', 'listen_addresses=localhost', 'hot_standby=on', 'primary_conninfo=', 'restore_command=', 'archive_mode=off', 'recovery_target_time=', 'recovery_target_timeline=current', 'wal_keep_size=2097151') {
    Assert (" $options " -like "* -c $setting *") "-c $setting"
}
# PostgreSQL on Windows stops at start-up on a size above 2097151 memory units (MAX_KILOBYTES: a long is 32 bits there),
# where PostgreSQL on Linux takes it: the old database did not start on Windows, which CI's failover found.
$sizes = @([regex]::Matches($options, '-c (wal_keep_size|shared_buffers)=(\d+)') | ForEach-Object { [long] $_.Groups[2].Value })
Assert ($sizes.Count -eq 2 -and @($sizes | Where-Object { $_ -gt 2097151 }).Count -eq 0) 'no size PostgreSQL refuses on Windows'

Write-Host 'What PostgreSQL said, when the old database does not start'
$data = Join-Path ([System.IO.Path]::GetTempPath()) ("hc360-lost-work-test-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path (Join-Path $data 'log') | Out-Null
try {
    $since = Get-Date
    $before = Join-Path $data 'log\postgresql-2026-11-30_000000.log'
    [System.IO.File]::WriteAllLines($before, [string[]] @('2026-11-30 00:00:00 IST LOG:  an older start'))
    (Get-Item -LiteralPath $before).LastWriteTime = $since.AddHours(-1)
    [System.IO.File]::WriteAllLines((Join-Path $data 'log\postgresql-2026-12-01_103000.log'), [string[]] @('2026-12-01 10:30:00 IST FATAL:  could not open file "global/pg_control": Permission denied', ''))
    $said = Get-StartFailureLog $data $since.AddSeconds(-1)
    Assert (($said -join "`n") -like '*postgresql-2026-12-01_103000.log: 2026-12-01 10:30:00 IST FATAL:  could not open file "global/pg_control": Permission denied*') 'its log written since it was started, by name'
    Assert (-not (($said -join "`n") -like '*an older start*')) 'not an older one'
    Assert ((Get-StartFailureLog (Join-Path $data 'none') $since).Count -eq 0) 'nothing, when it wrote nothing'
}
finally {
    Remove-Item -LiteralPath $data -Recurse -Force -ErrorAction SilentlyContinue
}
$networkService = Get-TemporaryServiceAccount 'NT AUTHORITY\NetworkService'
Assert (($networkService -join ' ') -ceq '-U NT AUTHORITY\NetworkService') 'it runs as PostgreSQL''s account, NT AUTHORITY\NetworkService'
$others = @(foreach ($account in 'LocalSystem', '.\postgres', 'NT SERVICE\postgresql-x64-17') { $arguments = Get-TemporaryServiceAccount $account; $arguments.Count })
Assert (($others -join ',') -ceq '0,0,0') 'else as LocalSystem: no password to give'
$port = Get-FreePort
Assert ($port -gt 0 -and $port -lt 65536) "a free port of localhost ($port)"

if ($script:failures) {
    Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
    exit 1
}
Write-Host 'Every check passed.'
