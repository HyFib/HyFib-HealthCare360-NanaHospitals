# Load tests (SRS §7.3)

The load test signs staff in, has them search, open and register patients and list visits and appointments as a busy
registration and OPD counter does, and compares the server's answers with the targets in SRS §7.3. It is
`tools/HyFib.HealthCare360.LoadTest`, a console program that needs nothing but .NET.

| Target | What the load test measures |
|---|---|
| PERF-01: p95 within 300 ms for reads and 600 ms for writes, at 75 concurrent users | Opening a patient, the patient banner, a patient's visits, today's appointments, the visit list, who am I (reads); registering a patient (write) |
| PERF-02: patient search within 500 ms over a million patients | Search by name (the trigram index), by mobile number and by UHID, over the synthetic patients below |
| PERF-05: lists paginated and compressed, under 100 KB | The largest page (200) of the patient, search, visit and appointment lists, as sent: compressed (br or gzip) and under 100 KB |

Each virtual user pauses between steps for half to one and a half times `--think` (3 s), as a person reads the screen;
about a third of the steps are searches and one in ten registers a patient. The users start evenly over `--ramp`, and
only their requests after the last one has started are measured, for `--duration`. A request that fails (HTTP 400 or
above, or no answer) counts as failed, never as fast. More than 1% failed requests fail the run whatever the timings.

Not measured by the load test: PERF-03 (the staff app's load time, which a browser measures; see "The staff app's load
time" below) and PERF-04 (real-time updates within 2 s). PERF-04's server share is measured by `RealtimeLatencyTests` in the integration tests, which time a queue call, a
bed change and a critical lab value from the request to the event arriving at a screen subscribed to the hub; on site,
time the same three changes from one workstation to a second one on the hospital's WiFi (a stopwatch is enough at 2 s).

## Running it against a test Server Node

Use a server set up for testing, on the hospital's hardware: the figures mean something only there. Never the live
server — the load test registers patients.

1. Install HC360 as for a hospital (DEPLOYMENT.md). A test machine with no NAS or USB disk has no second copy of the
   backups to give, and the installer refuses to finish without one: set the machine environment variable
   `HC360_HealthCare360__SeedDemoData` to `true` before installing, or pass `-NoSecondaryBackup`. Then add `"SeedDemoData": true` under `HealthCare360` in
   `config\hc360.settings.json` and restart the service: the test server then has demonstration data, which the
   commands below require. Do it before anyone registers a patient there: the database is then marked as made for
   testing, and stays so. HC360 does not start with demonstration data on a database that holds patients and is not
   (a hospital's records). Turn two-step verification off for the test (`HealthCare360:Security:EnforceMfa` false).
2. From an elevated prompt on the server, add synthetic patients and the load test's accounts. Where the server signs in
   to PostgreSQL with its Windows account (DEPLOYMENT.md, *How the server signs in to the database*: the installer's way
   when PostgreSQL is on the same machine, and `pg_ident.conf` then holds the installer's block), keep the first four
   lines and the last three: they let your account in for the run, then put `pg_ident.conf` back as it was. Where the
   server signs in with a password, leave them out.
   ```powershell
   $pg = 'C:\Program Files\PostgreSQL\17'
   Copy-Item "$pg\data\pg_ident.conf" "$pg\data\pg_ident.conf.before-loadtest"
   Add-Content "$pg\data\pg_ident.conf" '', "hc360   `"$env:USERNAME@$env:USERDOMAIN`"   hc360_app"
   & "$pg\bin\pg_ctl.exe" reload -D "$pg\data"

   $server = 'C:\Program Files\HyFib\HealthCare360\Server\HyFib.HealthCare360.Server.exe'
   & $server loadtest patients --count 1000000
   $env:HC360_LOADTEST_PASSWORD = Read-Host 'A password for the load test accounts (12 characters or more)'
   & $server loadtest accounts --count 8

   [IO.File]::WriteAllBytes("$pg\data\pg_ident.conf", [IO.File]::ReadAllBytes("$pg\data\pg_ident.conf.before-loadtest"))
   Remove-Item "$pg\data\pg_ident.conf.before-loadtest"
   & "$pg\bin\pg_ctl.exe" reload -D "$pg\data"
   ```
   - `loadtest patients` adds patients after any added before, so it can run in parts. Their UHIDs start with `LT`,
     their mobile numbers run from +91 90000 00001, and registering them sends nothing to anyone. About 700 are added a
     second on a CI runner, so a million take some 25 minutes; the database grows with the patients and their audit
     trail.
   - `loadtest accounts` makes `loadtest01` to `loadtest08`, Front Office accounts with that password, and prints their
     names. Run again, it gives the same accounts the new password. Each account may make 200 requests in 10 seconds,
     so make one for every ten users or so.
   - Both refuse on a server without demonstration data.
   - Both sign in to PostgreSQL as the server does, but as the Windows account that runs them. The Windows sign-in lets
     `hc360_app` in with the service's account alone (`HC360Server@NT SERVICE` in `pg_ident.conf`), so without the
     first four lines they stop at `The HC360 database could not be reached: 28000: SSPI authentication failed for user
     "hc360_app"` (exit code 3). The added line maps your account, named as PostgreSQL's SSPI sign-in names it
     (`name@DOMAIN`), to `hc360_app` under the installer's map. It is outside the installer's block, so no run of the
     installer takes it out: the last three lines do, so run them even when a command fails. 17 is the version
     `Install-PostgreSQL.ps1` installs unless told otherwise.
3. From a workstation on the hospital network, with the .NET SDK:
   ```powershell
   $env:HC360_LOADTEST_PASSWORD = Read-Host 'The load test accounts password'
   dotnet run --project tools/HyFib.HealthCare360.LoadTest -c Release -- run `
       --server https://HC360-SRV:7360/ --ca .\hc360-hospital-ca.crt `
       --accounts loadtest01,loadtest02,loadtest03,loadtest04,loadtest05,loadtest06,loadtest07,loadtest08 --test-server `
       --users 75 --ramp 2m --duration 10m --report load-test.md
   ```
   `HC360-SRV` stands for the server's computer name (at Nana Hospitals, the name it has: `DESKTOP-RMI9PCM`). `--ca` is
   the hospital CA certificate (from `https://HC360-SRV:7360/api/v1/system/ca-certificate`): the load test trusts the
   server only through it, as HC360 Desktop does. Sign-in allows 10 a minute from one address, so the load
   test waits when it must.

The report lists each step's p50, p95, p99 and slowest time against its target, the lists' sizes, and the failed
requests by status. Exit code 0 means every target was met, 1 that one was missed or more than 1% of requests failed.
`--targets report` reports a missed target without failing. `--targets payloads` fails a run whose lists are over 100 KB
(PERF-05) and only reports the timings: a page's size is the same on any machine.

Run the load test on a different machine from the server, or the load test's own work slows the server down. One
workstation is enough for 75 users. Remove the test server afterwards ("Removing the test server" below): synthetic
patients are not meant to be kept.

## The hospital's peak: billing, pharmacy, the lab, the wards and the portal

With only `--accounts` the load test runs the registration desk's steps above. With accounts for other roles it runs the
mix of a busy hour, each virtual user keeping to one role as staff keep to their desks, the users dividing among the roles
by the weights of their steps:

| Role (option) | Steps measured |
|---|---|
| Registration (`--accounts`) | the desk's steps above, and **OPD visit and token** (a walk-in's visit in a department, with its queue token) |
| Billing (`--billing-accounts`) | find a bill; start a bill, add a service, finalise it, and the **billing receipt** (cash), in that order for each clerk |
| Pharmacy (`--pharmacy-accounts`) | stock lookup; the **pharmacy counter sale** of one medicine that needs no prescription |
| Laboratory (`--lab-accounts`) | worklist; **lab order** (walk-in); open a result sheet and **lab result entry** on a sample awaiting results |
| Ward (`--ward-accounts`) | the medication round's due doses; **MAR administration** of a due dose (doses that need a witness are left alone) |
| Patient portal (`--portal-tokens`, `--portal-server`) | sign-in check, health records, lab and imaging reports, bills, appointments |

Give each role's account the permissions of that desk (Administration › Users); `loadtest accounts` makes only the
registration desk's. Before the run: the pharmacy needs medicines in stock, the lab needs samples received and awaiting
results (order and receive some), and the ward needs admitted patients with scheduled doses. A step the server has nothing
for is left out, and the report's "Not run" list says why; the report also shows each area's requests and its slowest
step, beside every step's p50, p95, p99 and slowest time. The portal signs in by a code sent to the patient's phone and a
proof of work, which a load test cannot answer: sign in to the portal for a few test patients just before the run, put
their access tokens in a file (one a line; they last 15 minutes or less, so keep `--ramp` and `--duration` short or run in
rounds), and give the portal's own address, which has a port of its own (`https://HC360-SRV:7361/`).

`--weights "Billing receipt=30,Lab order=0"` changes any step's weight (the defaults are `PeakMix.Defaults` in the load
test, and the registration desk's in `Operations.All`), 0 leaving the step out. The steps that depend on one another
(a bill, a result sheet, a dose) follow their order for each user, so their weights are shares among the steps a user may
take next.

```powershell
dotnet run --project tools/HyFib.HealthCare360.LoadTest -c Release -- run `
    --server https://HC360-SRV:7360/ --ca .\hc360-hospital-ca.crt --test-server `
    --accounts loadtest01,loadtest02 --billing-accounts bill01,bill02 --pharmacy-accounts pharm01 `
    --lab-accounts lab01 --ward-accounts ward01 --users 75 --ramp 2m --duration 10m --report peak.md
```

The requests of the steps beyond registration were checked against the API's contracts in the unit tests, and have not yet
run against a live server in CI: the first run on the test server may need an account's permissions or a fixture set right,
and says so in "Not run" or as failed requests by status. **Running the peak mix on the hospital's own 6-core desk PC (the
Server Node it will really use) is a site task** for hospital IT with HyFib: it is the run that decides PERF-01 there
(RELEASE-1.0.0-READINESS.md, section 8); GitHub's runners and a development machine only compare runs with each other.

## Removing the test server

The live server starts on a database and a data folder of its own (DEPLOYMENT.md, *Going live on a database used for
training*). Where the test server ran on the machine that becomes the live server, as at Nana Hospitals, Theni, remove it
completely before the live installation. Installing over it is not enough: `-CreateDatabase` keeps a database it finds,
and HC360 reads the demonstration-data switch from the machine's environment as well as from its settings file. As
Administrator on the server, in the release's `deploy` folder:

1. Remove HC360 with its data folder: the test's keys, certificates, settings, documents and backups. PostgreSQL's
   database is left alone.

   ```powershell
   .\Uninstall-HC360Server.ps1 -RemoveData
   ```

   Type `DELETE HOSPITAL DATA` when it asks.
2. Clear the machine environment variable the test server may have been installed with. Left in place, the live server
   reads it too: it would seed demonstration data into the live database, and the installer would not ask for a second
   copy of the backups.

   ```powershell
   [Environment]::SetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', $null, 'Machine')
   ```

3. Drop the test database, any scratch database a test restore left (`hc360_restore_test_…`) and HC360's three database
   accounts, with PostgreSQL's own tools (17 is the version `Install-PostgreSQL.ps1` installs unless told otherwise):

   ```powershell
   $bin = "$env:ProgramFiles\PostgreSQL\17\bin"
   $env:PGPASSWORD = [System.Net.NetworkCredential]::new('', (Read-Host -AsSecureString 'postgres password')).Password
   $databases = & "$bin\psql.exe" -h localhost -U postgres -d postgres -Atc "SELECT datname FROM pg_database WHERE datname = 'hc360' OR starts_with(datname, 'hc360_restore_test_')"
   foreach ($database in $databases) { & "$bin\dropdb.exe" -h localhost -U postgres --force $database }
   foreach ($role in 'hc360_app', 'hc360_owner', 'hc360_restore') { & "$bin\dropuser.exe" -h localhost -U postgres --if-exists $role }
   ```

4. Check that nothing is left. The three lines print `False`, nothing, and `0`:

   ```powershell
   Test-Path "$env:ProgramData\HyFib\HealthCare360"
   [Environment]::GetEnvironmentVariable('HC360_HealthCare360__SeedDemoData', 'Machine')
   & "$bin\psql.exe" -h localhost -U postgres -d postgres -Atc "SELECT (SELECT count(*) FROM pg_database WHERE datname LIKE 'hc360%') + (SELECT count(*) FROM pg_roles WHERE rolname LIKE 'hc360%')"
   Remove-Item Env:\PGPASSWORD
   ```

PostgreSQL stays installed with its settings, so `Install-PostgreSQL.ps1` is not run again. The live installation
(`-CreateDatabase`) makes a new database, new accounts and a new hospital CA: set up again, with the new CA fingerprint
and a new enrolment code, any HC360 Desktop or lab agent that was set up against the test server (DEPLOYMENT.md
section 5).

## Memory with every user connected

Each workstation running HC360 Desktop holds a real-time connection to the server (`/hubs/events`) for as long as the
app is open, and a busy day keeps them open for hours. `--realtime` has each virtual user hold one too, the whole run:
it opens with the user's token, sends SignalR's ping every 15 s, and opens again when the server closes it (when the
token it opened with expires, every 10 minutes). The report counts the connections opened, opened again, failed and
open at the end.

`deploy/windows/Measure-HC360Memory.ps1` records, on the Server Node, the server's private working set (Task Manager's
Memory column) and committed memory, PostgreSQL's processes (one for each database connection) and their private
memory, handles and the machine's available memory, every 15 s. It only reads Windows' process counters. Start it a
minute before the users: the first minute is the server at rest, the next 10 minutes are the warm-up (users starting,
caches filling) and are left out, and over the rest, until the users stop, the trend of the server's committed memory
(the median of the slopes between every two readings, so an hourly job's burst does not decide it) says how fast it
grows. It is **level** when it grows by less than 20 MB, or 5% of what the server holds, in an hour; a judgement needs
at least 20 minutes after the warm-up. Committed memory is what the server holds; Task Manager's Memory column is only
the part Windows keeps in RAM, and can be far lower when Windows trims it. PostgreSQL's shared buffers are a cache of a fixed size (a quarter of the machine's memory,
set by `Install-PostgreSQL.ps1`) and are not in its processes' private memory.

```powershell
# On the server, a minute before the run:
.\deploy\windows\Measure-HC360Memory.ps1 -DurationMinutes 75 -Users 20 -LoadMinutes 61 -OutputFolder C:\HC360-LoadEvidence
# From the laptop:
dotnet run --project tools/HyFib.HealthCare360.LoadTest -c Release -- run --server https://hc360-srv:7360/ --ca .\hc360-hospital-ca.crt `
  --accounts loadtest01,loadtest02,loadtest03,loadtest04,loadtest05,loadtest06,loadtest07,loadtest08 --test-server `
  --users 20 --realtime --ramp 1m --duration 60m --report memory-run.md
```

The summary (`hc360-memory-<machine>-<date>.md`) gives each reading at rest, after the warm-up, steady (the median of
the last quarter), at its peak and its growth an hour, and what each user adds to the server and to PostgreSQL.

## In CI

`.github/workflows/load.yml` runs the same steps on a GitHub runner: it starts PostgreSQL and the server with
demonstration data, as in production, adds synthetic patients and eight load test accounts, and runs the load test. It runs every Monday (100,000 patients, 75 users,
5 minutes), by hand (Actions › Load test › Run workflow, with the numbers to use), and on a pull request that changes
the load test (20,000 patients, 2 minutes). The runner is a shared machine that also runs the server and the database,
so its timings only compare runs with each other: they are reported in the run's summary, not enforced. The lists'
sizes are enforced (`--targets payloads`): a list whose largest page is over 100 KB as sent fails the run, as do failed
requests. Every run holds a real-time connection for each user (`--realtime`; a run by hand can turn it off) and
records memory around the load test, a minute at rest before it and a minute after: the summary is in the run's
summary and the readings in its `memory-…` artifact. For a verdict on memory, run it by hand with 20 users and 60
minutes: a pull request's 2 minutes are too short to judge.

`tests/HyFib.HealthCare360.IntegrationTests/LoadTestTests.cs` checks on every pull request that each step of the load
test works against the whole server, for a load test account and the front office, and that a short run has no failed
request. With 200 synthetic patients the patient list's largest page is full, and it must be sent compressed under
100 KB; the other lists are held to the size their rows would take on a full page.

`tests/HyFib.HealthCare360.IntegrationTests/PatientSearchPlanTests.cs` holds PERF-02 on every pull request without a
million patients: it asks PostgreSQL for the plan of each kind of search the front desk types (a UHID or its start, a
mobile number, the last digits of either, words of the name) and fails when a column the search looks in is not
matched by an index. Without one, every search of that kind reads the whole register.

## A run over a million patients (October 2026)

What one run showed on a development machine, before the hospital's own: a 4-core, 16 GB Linux virtual machine running
the server, PostgreSQL 17 and the load test together, so the figures are the server's worst case rather than a Server
Node's. The server ran as in production with demonstration data, from this repository's build, with the steps above
(`loadtest patients --count 1000000`, `loadtest accounts --count 4`, then `run --targets report`).

The first run, 20 users for 3 minutes, missed PERF-02: searching by mobile number took 897 ms at p95 and by UHID 948 ms
(by name, 272 ms). Each read the whole register: there was no index for the alternate mobile number, and the UHID index
could not serve a search by its start, nor either index one by its last digits. On their own, with the machine idle,
the two searches took 151 ms and 166 ms; under load they queued behind each other. (Other builds were running on the
machine during that run, which made it slower still.)

With the indexes added (migration `PatientSearchIndexes`) the same searches take 0.5 ms and 0.6 ms on their own. The
runs after it, with the machine otherwise idle:

| Run | Search by name | by mobile | by UHID | Slowest other read (p95) | Register (p95) | Failed |
|---|--:|--:|--:|--:|--:|--:|
| 20 users, 3 minutes | 156 ms | 9 ms | 78 ms | 11 ms | 15 ms | 0 |
| 75 users, 5 minutes (7,435 requests) | 171 ms | 9 ms | 93 ms | 13 ms | 15 ms | 0 |

Every PERF-01, PERF-02 and PERF-05 target was met in both, the largest page of every list at most 14 KB as sent. This
says the code meets the targets with room to spare on modest hardware; the run that decides go-live is still the one
on the hospital's Server Node, over its WiFi, with the load test on a workstation.

## The staff app's load time (PERF-03)

PERF-03 asks for the staff app within 3 s the first time and within 1 s from the browser's cache. One run in October
2026 timed it with Playwright's Chromium against the HC360 server (as installed: HTTPS, compression, the cache headers
of Program.cs), on the same development machine: from navigating to the address to the sign-in form taking typing,
seven times each, in a fresh browser profile (first run) and then again in it (cached). The second profile is a busy
WiFi link to a modest workstation, set through the Chrome DevTools protocol: 20 Mbit/s down, 40 ms round trip, the CPU
four times slower.

| Profile | First run (median, max) | Cached (median, max) | Transferred, first run |
|---|--:|--:|--:|
| Unthrottled | 414 ms, 984 ms | 195 ms, 222 ms | 595 KB |
| WiFi 20 Mbit/s, 40 ms, CPU × 4 | 1,621 ms, 1,817 ms | 817 ms, 898 ms | 595 KB |

Most of the time is the browser parsing and running the code, not the transfer, and the cached second is the tighter
target. `apps/staff/a11y/load-budget.spec.ts`, in the browser checks CI runs on every pull request, holds the code the
sign-in page fetches to 620 KB as the server compresses it (516 KB in that run), about where the throttled cached load
would reach a second. On site, open the staff app on a ward workstation over the hospital's WiFi, once after clearing
the browser's cache and once again, and time each to the sign-in form.
