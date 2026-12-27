# Nana Hospitals, Theni: the test release and the load test, end to end

**Status: to use from 13 December 2026.** Written from `main` at `86afd995` and brought up to date with `main` at `b883c9bb`.
Section 11, of 26 December 2026, is how the test server is updated, and the record of its updates.

This is wave 0 of the rollout: HC360 installed on the hospital's own server machine as a **test server**, with no
patient data, loaded the way a busy hour loads it, measured against SRS §7.3, and then removed. It is phase E of the
[go-live checklist](NANA-THENI-GO-LIVE-CHECKLIST.md), worked out in full: which bundle, which accounts, which data each
part of the load test needs, which runs to make, what to watch on the server while they run, what passes, and what the
load test still does not cover.

Where this document and a script disagree, the script decides. Where it and the go-live checklist disagree, the
checklist decides: tell HyFib. The detail of each command stays in [LOAD-TESTS.md](../testing/LOAD-TESTS.md) and
[DEPLOYMENT.md](DEPLOYMENT.md); this document puts it in order and adds what they leave open.

## 1. Where things stand on 13 December 2026

Read from the repository and its GitHub Actions runs on that date, not from the site.

| | State | What it means for the test release |
|---|---|---|
| **The load test on `main`** | **Failing since 5 December.** The weekly run of 7 December ([run 47732401653](https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/actions/runs/47732401653)) had 686 of its 690 *OPD visit and token* requests refused with 400, 9.2% of all requests, against a limit of 1%. Every other step met its target. The cause: since `9fabd273` an out-patient visit must say how the patient came (an appointment or a walk-in), and the load test sent nothing. CI missed it because the integration tests run with that rule off, while HC360 ships with it on | **Fixed on `main` by `f9e19433`** (12 December): the load test sends `origin: WalkIn`, and the integration tests run every peak step with the rule on. The load test passes in CI from that commit. Run the load test from `main` at or after it: from an older checkout, step 6 fails on any hardware |
| An installable test bundle | **Exists.** The Release workflow run by hand on 12 December ([run 48977032446](https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/actions/runs/48977032446)) built `HC360-Hospital-1.0.0-win-x64-unsigned-a91b0eafc2` from `a91b0eaf`, which includes the fix. The artifact expires on **26 December 2026**. It is unsigned: `ReleaseKeys.Trusted` is still empty (see RELEASE-1.0.0-SIGNING-PLAN.md) | Take the newest successful Release run's bundle instead: build 89's, which the test server runs since 26 December, is kept until 8 January 2027 (section 11). When none is left, run Release by hand again (Actions › Release › Run workflow, on `main`), which takes about two hours |
| A signed release | **None.** `ReleaseKeys.Trusted` is empty (R2) | Irrelevant to the test server: the guided installer installs a test server from an unsigned bundle and refuses a live one. It blocks phase F, not this |
| The install on a new Windows machine | The *Install test* workflow passed on 5 December | Evidence that the bundle installs and the test server comes off cleanly, before the hospital's own run |
| The load test over a million patients | Met PERF-01, PERF-02 and PERF-05 on a 4-core development VM in October (LOAD-TESTS.md) | Says the code has room. **It is not the go-live evidence:** only a run on the hospital's machine, over its network, is |
| The peak mix (billing, pharmacy, lab, ward, portal) | **Run against the whole server in the integration tests**, every step of every role, with the out-patient journey rule on. Never yet run against a real installation | The first peak run may still stop on a permission or fixture the hospital's own setup lacks. Section 5 lists each, so the first run can be the one that counts |

## 2. The items to take care of

Every item, in the order it is needed. *Evidence* is what to keep on the go-live record; none of it holds patient data.

| # | Item | Owner | Evidence |
|---|---|---|---|
| T1 | Check out `main` at `f9e19433` or later on the load-test laptop | HyFib | The laptop's `git log -1`, which contains `f9e19433` (`git merge-base --is-ancestor f9e19433 HEAD` exits 0) |
| T2 | Download the newest successful Release run's bundle, `HC360-Hospital-<version>-build<number>-win-x64-unsigned-<commit>` (GitHub keeps it for 14 days), and send its SHA-256 to the hospital IT officer by a second channel (e-mail from a known HyFib address, or read out by phone) | HyFib | The SHA-256, sent and received |
| T3 | The server machine prepared: go-live checklist phase C done, Gate C signed (UPS on USB, 1 Gbps cable, Private network, Windows activated and updated, IST time zone) | Hospital IT | Two preflight JSON reports (C2, C6) |
| T4 | A **load-test laptop** on the hospital LAN, not the server: .NET SDK 11.0.100, the .NET 10 runtime (ASP.NET Core 10.0.15 or later), the source at T1's commit | Hospital IT with HyFib | `dotnet --list-sdks` and `dotnet --list-runtimes` |
| T5 | A **second workstation** for the real-time stopwatch test (PERF-04) and the staff app's load time (PERF-03): a ward PC on the hospital's WiFi | Hospital IT | Its name and connection |
| T6 | A password for the load-test accounts, 12 characters or more, kept in the password safe and never on a command line | Hospital IT | Kept in the safe |
| T7 | The busiest hour of the present software: bills, pharmacy sales and lab orders per hour on the busiest day of the last month, from its day book or its printouts | Pharmacist-in-charge, accountant, lab in-charge | The three counts and the date they came from (section 4) |
| T8 | Two hours booked on the server machine when nobody needs it, with its desk user's everyday programs left open (it is a desk PC in daily use) | Hospital administrator | The booked slot |
| T9 | Someone to sign Gate E: the hospital IT officer and HyFib | Both | Gate E signed |

## 3. Install the test server

Phase E of the go-live checklist, with the bundle of T2. Everything here is removed in step 9.

1. **Check and extract the bundle** on the server (checklist D1). In the download folder, as Administrator:

   ```powershell
   (Get-FileHash .\HC360-Hospital-<version>-build<number>-win-x64-unsigned-<commit>.zip -Algorithm SHA256).Hash
   ```

   *Pass:* the value HyFib sent at T2. Then `Unblock-File` the zip, extract it, and follow its `START-HERE.txt`.
2. **PostgreSQL and the preflight** (checklist D2 to D4): `HC360-Setup-<version>-win-x64.exe` starts the guided
   installer, whose `release`, `preflight` and `postgresql` steps install PostgreSQL 17 from the bundle without the
   internet and run `pg_test_fsync`. *Keep:* the `pg_test_fsync` figures, and the third preflight report.
3. **The test server** (checklist E1), from the extracted package's `deploy` folder:

   ```powershell
   .\Invoke-HC360Deployment.ps1 -Mode TestServer
   ```

   It installs with `-NoSecondaryBackup`, switches demonstration data on and two-step verification off, all inside the
   data folder step 9 deletes. The installer's warning, and event 4101 in the Application log, are expected: write the
   date on the go-live record so the entry is never taken for the live server's.
4. **Leave the request limits as they ship** (DEPLOYMENT.md section 3, *Request limits*). Each account may make 200
   requests in 10 seconds: give one account to every ten virtual users or so (section 5) rather than raising it, so a
   429 in a run is a real finding, since staff meet the same limit. Sign-in allows 10 a minute from one address, and
   the load test signs every account in from one laptop: it waits when it must, so a run with 17 accounts takes about
   two minutes longer to start.
5. **Synthetic patients and the registration accounts** (checklist E2), as Administrator on the server. The database
   lets in only the service's account, so the first four lines let yours in for this step and the last three put
   `pg_ident.conf` back. Without them the commands stop with `28000: SSPI authentication failed for user "hc360_app"`:

   ```powershell
   $pg = "$env:ProgramFiles\PostgreSQL\17"
   Copy-Item "$pg\data\pg_ident.conf" "$pg\data\pg_ident.conf.before-loadtest"
   Add-Content "$pg\data\pg_ident.conf" '', "hc360   `"$env:USERNAME@$env:USERDOMAIN`"   hc360_app"
   & "$pg\bin\pg_ctl.exe" reload -D "$pg\data"

   $server = "$env:ProgramFiles\HyFib\HealthCare360\Server\HyFib.HealthCare360.Server.exe"
   & $server loadtest patients --count 1000000
   $env:HC360_LOADTEST_PASSWORD = Read-Host 'The load test accounts password (T6)'
   & $server loadtest accounts --count 8

   [IO.File]::WriteAllBytes("$pg\data\pg_ident.conf", [IO.File]::ReadAllBytes("$pg\data\pg_ident.conf.before-loadtest"))
   Remove-Item "$pg\data\pg_ident.conf.before-loadtest"
   & "$pg\bin\pg_ctl.exe" reload -D "$pg\data"
   ```

   *Pass:* `there are 1,000,000 now`, `loadtest01` to `loadtest08`, and
   `Select-String -SimpleMatch "$env:USERNAME@" "$pg\data\pg_ident.conf"` prints nothing. Deceased patients are left
   out of the load test's patient pool. About 25 minutes for a million patients on a CI runner. Run in parts if needed: each run adds after the last.
6. **The hospital CA on the laptop, checked** (checklist E3):

   ```powershell
   curl.exe --insecure -o hc360-hospital-ca.crt https://DESKTOP-RMI9PCM:7360/api/v1/system/ca-certificate
   $ca = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (Resolve-Path .\hc360-hospital-ca.crt).Path
   -join ([System.Security.Cryptography.SHA256]::Create().ComputeHash($ca.RawData) | ForEach-Object { $_.ToString('X2') })
   ```

   *Pass:* the fingerprint the installer printed, without its spaces.

## 4. Size the load from the hospital's own numbers

SRS PERF-01 states its targets at 75 concurrent users. Nana Hospitals has 40 staff on HC360 at once (readiness,
section 6). Neither number says how many requests a second the server must answer. The present software's busiest
hour does (T7).

- With the defaults (`--think 3s`), 75 users made **24.9 requests a second** in CI's run of 7 December: about 90,000 an
  hour. Each sale, bill or order a person makes is several requests (find the patient, open them, the transaction, the
  receipt): about 5 to 8.
- **Compare.** Multiply T7's busiest-hour transactions by 8 and divide by 3,600. If that is well under 25 requests a
  second, the 75-user run is a fair margin over the hospital's peak, and the targets mean what they say. If it is
  close, shorten `--think` (2 s, then 1 s) until the run's requests a second is at least twice the hospital's peak, and
  write the figure used on the record.
- **Split the users the way the hospital's desks are split.** The default peak mix divides virtual users among the
  roles by the weights of their steps: about a third registration, the rest billing, pharmacy, lab, ward and portal.
  That is a whole hospital. For wave 1, where only the pharmacy and stores are live, run the wave 1 mix of section 6
  too, with the pharmacy's share raised to match T7.

## 5. Every part of the load test, and what it needs

The load test leaves out any part it has no accounts or data for, and says why under *Not run* in its report. A
Gate E run must have nothing under *Not run* but the parts deliberately left out. Each part needs the following,
set up on the test server before the run.

| Part (option) | HC360 role for its accounts | Accounts for 75 users | Data it needs on the test server | Set up by |
|---|---|---|---|---|
| Registration and OPD (`--accounts`) | Front Office: made by `loadtest accounts` | `loadtest01` to `loadtest08` | The synthetic patients (step 5); an active department (demonstration data has them) | Step 5 |
| Billing (`--billing-accounts`) | **Billing** (opens a counter shift, starts, finalises and receipts bills) | 2 (`bill01`, `bill02`) | An active service with a price above 0 in Masters › Services (demonstration data has them); patients registered during the run | Administration › Users |
| Pharmacy (`--pharmacy-accounts`) | **Pharmacist** | 4 (`pharm01` to `pharm04`: R2 uses two, R3 all four) | Medicines in stock that need no prescription, with an MRP: demonstration data stocks every store. If the accounts may not list the stores, give `--pharmacy-store <id>` | Administration › Users |
| Laboratory (`--lab-accounts`) | **Lab Technician** | 2 (`lab01`, `lab02`) | Orderable tests (demonstration data); and **samples received and awaiting results**: none are seeded. Order and receive about 300 before each run, since result entry uses them up | Lab › Orders, then collect and receive |
| Ward (`--ward-accounts`) | **Nurse** | 1 (`ward01`) | **Admitted patients with doses due within 4 hours**: none are seeded. Admit 20 synthetic patients to one demonstration ward and chart a scheduled medicine every 4 to 6 hours for each, as a doctor. Give the ward with `--ward <id>`. Doses that need a witness are left alone | Admissions, then a Doctor account |
| Patient portal (`--portal-tokens`, `--portal-server`) | none: a patient's own sign-in | 10 tokens | The portal on (Hospital setup › Features; it is on unless switched off), 10 test patients with a mobile number, each signed in to the portal just before the run; their access tokens one to a line in a file. **They last 15 minutes or less**: keep each portal round to a 1-minute ramp and 10 minutes measured | The portal, at `https://DESKTOP-RMI9PCM:7361/portal/` |

Every account made in Administration › Users starts with a temporary password that must be changed at first sign-in,
and the load test refuses an account in that state (it stops with `restriction: ...` before any load). So make each one
with a temporary password other than T6, sign in to it once in the staff app, and change the password to T6: the load
test signs in all roles with the one in `HC360_LOADTEST_PASSWORD`. Do it on the day of the runs, since a temporary
password expires after a few hours. On the test server the administrator is shown each new account's temporary password
(a test server with demonstration data still shows it), and its roles are given at once.

**The first peak run is a dress rehearsal.** Make it at 10 users for 2 minutes with every part on. Read *Not run* and
*Failed requests by status*: a 403 is a permission the role lacks, a 404 or 409 a fixture missing or used up, a 400 a
request the API refuses (report it to HyFib with the response). Put each right, then make the runs of section 6.

## 6. The runs

From the laptop, in the source folder, after `$env:HC360_LOADTEST_PASSWORD = Read-Host 'The load test accounts password'`.
`$common` stands for the options every run shares:

```powershell
$common = @('--server', 'https://DESKTOP-RMI9PCM:7360/', '--ca', '.\hc360-hospital-ca.crt', '--test-server')
$front  = 'loadtest01,loadtest02,loadtest03,loadtest04,loadtest05,loadtest06,loadtest07,loadtest08'
$lt = 'tools/HyFib.HealthCare360.LoadTest'
```

Run them in this order, with section 7's recording on. Between runs, top up what the last one used: lab samples, due
doses and portal tokens.

| Run | What it decides | Command |
|---|---|---|
| **R1. Registration desk, 75 users, 10 min** | PERF-01 and PERF-02 over a million patients, on this machine | `dotnet run --project $lt -c Release -- run @common --accounts $front --users 75 --ramp 2m --duration 10m --report r1-registration.md --json r1.json` |
| **R2. The hospital's peak, 75 users, 10 min** | PERF-01 for every desk at once: the run that decides Gate E (release report, section 8) | `dotnet run --project $lt -c Release -- run @common --accounts $front --billing-accounts bill01,bill02 --pharmacy-accounts pharm01,pharm02 --lab-accounts lab01,lab02 --ward-accounts ward01 --portal-tokens .\portal-tokens.txt --portal-server https://DESKTOP-RMI9PCM:7361/ --users 75 --ramp 1m --duration 10m --report r2-peak.md --json r2.json` |
| **R3. Wave 1: pharmacy and the desk** | That the pharmacy counter holds when it is most of the load, as in wave 1 | `dotnet run --project $lt -c Release -- run @common --accounts loadtest01,loadtest02 --pharmacy-accounts pharm01,pharm02,pharm03,pharm04 --weights "Pharmacy counter sale=90,Pharmacy stock lookup=60" --users 40 --ramp 1m --duration 10m --report r3-wave1.md --json r3.json` |
| **R4. An hour without a break, 75 users** | That nothing grows until it fails: memory, connections, the outbox, the slowest step | R2 without the portal, `--duration 60m --report r4-soak.md --json r4.json` |
| **R5. The backup during the load** | That the nightly backup and the users can share the machine | R1 with `--duration 15m --report r5-backup.md`, and **Back up now** (Administration › Backups) two minutes after measuring starts |
| **R6. Twice the hospital's users** | Where the machine stops coping, so the margin is known rather than assumed | R2 with `--users 150 --targets report --report r6-headroom.md` (report only: it is not a target) |
| **R7. 20 users connected for an hour: memory** | That the server's memory stays level with every user connected, as HC360 Desktop holds a real-time connection open all day | R2 without the portal, `--users 20 --realtime --duration 60m --report r7-memory.md --json r7.json`, with the memory recording below on the server |

*Pass* for R1 to R5: exit code 0, every target met and fewer than 1% of requests failed; nothing under *Not run* but
what the run leaves out on purpose (the portal in R4, the roles R3 does not name). R6 passes by being recorded. R7
passes when the memory summary says **level** and its report shows 20 connections open at the end.

**R7's memory recording, on the server.** From an Administrator PowerShell window on DESKTOP-RMI9PCM, in the extracted
package's `deploy` folder, a minute before R7 starts. It only reads Windows' process counters: it changes nothing
and does not open the database. It stops by itself after 75 minutes and writes a `.csv` of every reading and a `.md`
summary (at rest, after the warm-up, steady, peak, growth an hour, and what each user adds) to the folder:

```powershell
.\Measure-HC360Memory.ps1 -DurationMinutes 75 -Users 20 -LoadMinutes 61 -OutputFolder C:\HC360-LoadEvidence
```

**Not measured by the load test, measured by hand on the same day:**

- **PERF-03, the staff app's load time.** On T5's ward PC, over the WiFi, in Edge: clear the cache, open
  `https://DESKTOP-RMI9PCM:7360/`, time to the sign-in form; then again from the cache. *Pass:* 3 s or less the first
  time, 1 s or less from the cache.
- **PERF-04, real-time updates.** On the laptop and T5's PC side by side, during R2: call a patient from the queue, move
  a bed, and record a critical lab value on one, and time each to the other's screen with a stopwatch. *Pass:* each
  within 2 s.

## 7. What to record on the server while it runs

The load test sees only what the laptop sees. A top-line pass with the server's CPU at 95% is not a margin. Record
these on the server for every run, from an Administrator PowerShell window opened before the run:

```powershell
New-Item -ItemType Directory -Force C:\HC360-LoadEvidence | Out-Null
$counters = '\Processor(_Total)\% Processor Time', '\Memory\Available MBytes',
  '\PhysicalDisk(_Total)\Avg. Disk sec/Write', '\PhysicalDisk(_Total)\Current Disk Queue Length',
  '\Network Interface(*)\Bytes Total/sec', '\Process(HyFib.HealthCare360.Server)\Working Set - Private'
typeperf $counters -si 5 -f CSV -o "C:\HC360-LoadEvidence\$(Get-Date -Format yyyyMMdd-HHmm)-perf.csv"
```

And from PostgreSQL, before and after each run (17 is the version `Install-PostgreSQL.ps1` installs):

```powershell
$bin = "$env:ProgramFiles\PostgreSQL\17\bin"
& "$bin\psql.exe" -h localhost -U postgres -d hc360 -Atc "SELECT state, count(*) FROM pg_stat_activity WHERE datname = 'hc360' GROUP BY state"
& "$bin\psql.exe" -h localhost -U postgres -d hc360 -Atc "SELECT relname, seq_scan, idx_scan FROM pg_stat_user_tables ORDER BY seq_scan DESC LIMIT 15"
```

The statements over 2 s are already in PostgreSQL's log (`log_min_duration_statement = 2000`, set by
`Install-PostgreSQL.ps1`): look in `%ProgramFiles%\PostgreSQL\17\data\log` after each run.

| Reading | Healthy through a 75-user run | If not |
|---|---|---|
| Processor, whole machine | Below 70% on average, with the desk user's programs open | The 6-core desk PC is short of headroom: the case for the dedicated server (B1) |
| Available memory | Above 2 GB throughout | Too little memory for PostgreSQL's cache and the server together |
| Avg. Disk sec/Write | Below 10 ms | The disk commits slowly: compare with `pg_test_fsync`; an NVMe SSD should manage it |
| Disk queue length | Below 2 on average | The disk is the bottleneck |
| Server's private bytes (R4) | Level after the first 10 minutes, apart from a few minutes' rise each hour | Growth over the hour is a leak: send HyFib the CSV |
| PostgreSQL connections | Well below 200 (the server's pool) and 300 (`max_connections`) | Connections held too long under load |
| Sequential scans of a large table | Not growing during the run on the patient, visit, bill or stock tables | A query not served by an index: send HyFib the table's name |
| Statements over 2 s in the log | None | Send HyFib the log lines |
| HC360's System health | Nothing red during or after | Read what it names |

## 8. What the load test covers, and what it does not

By SRS requirement and by wave. *Covered* means a load-test step drives that area's API under load.

| Area | Wave | Under load | Otherwise checked by | Left open |
|---|---|---|---|---|
| Registration, patient search, OPD visit and token | 2 (and pharmacy registrations in 1) | **Covered** (R1, R2) | `LoadTestTests`, `PatientSearchPlanTests` on every pull request | — |
| OP billing and receipts | 2 | **Covered** (R2) | Integration tests | Card and UPI terminals, Tally export |
| Pharmacy counter sale and stock lookup | 1 | **Covered** (R2, R3) | Integration tests | Prescription dispensing against an EMR order (wave 3); NDPS and H1 sales, which need a prescription and the buyer's identity |
| **Stores: indents, goods receipts, transfers, stock ledger** | **1** | **Not covered** | Integration tests (function, not load) | **A gap for wave 1.** Stores' volume is low beside the counter's; time a goods receipt of 50 lines by hand during R3, and if it takes more than a few seconds, tell HyFib before go-live |
| Laboratory orders, worklist, result entry | 4 | **Covered** (R2) | Integration tests | Analyser messages through the lab agent (one analyser's sample by hand, checklist I6) |
| Ward medication round (MAR) | 5 | **Covered** (R2) | Integration tests | Admissions, transfers, the bed board, discharge |
| Patient portal record views | 7 | **Covered** (R2) | Integration tests | Portal sign-in by OTP and proof of work (cannot be automated by design) |
| EMR: consultation, prescription with drug-safety checks | 3 | **Not covered** | Integration tests | Load at wave 3: add the doctor's steps to the load test before then |
| Radiology, PACS, cardiology | 4 | **Not covered** | Integration tests | Image traffic is the network's, not the server's: measure at wave 4 |
| Emergency, theatre, blood bank, dialysis | 3, 5 | **Not covered** | Integration tests | Low volume at Theni; time by hand in their waves |
| Reports and dashboards (MIS) | 7 | **Not covered** | Integration tests | A month's report run during R2 is the realistic risk: run one by hand during R4 and note its time and R4's p95 beside it |
| Real-time updates (PERF-04) | 2 on | Server share in `RealtimeLatencyTests` | Stopwatch on site (section 6) | 40 desktops each holding a live connection: R7 holds one for each of its 20 users (`--realtime`), R2 holds none |
| Staff app load time (PERF-03) | all | Browser only | `load-budget.spec.ts` in CI | Timed by hand on site (section 6) |
| Nightly backup beside the users | 0 | **R5** | Restore drill (checklist H) | — |
| HR, payroll, support services, quality | 6 | **Not covered** | Integration tests | Batch work, outside clinic hours |

The load test was built for the SRS's registration counter, then widened to the peak mix. The rows marked *Not
covered* in waves 1 to 4 are what HyFib adds to it next, in wave order: stores first, then the EMR.

## 9. Remove the test server

Checklist E6 and LOAD-TESTS.md, *Removing the test server*: `Uninstall-HC360Server.ps1 -RemoveData`, clear the
machine variable, drop the `hc360` database, any `hc360_restore_test_…` and the three `hc360` roles. *Pass:* its
step 4 prints `False`, nothing, and `0`. The laptop's `hc360-hospital-ca.crt` is useless from then on: the live server
makes a new CA. Keep `C:\HC360-LoadEvidence` (it holds no patient data) with the go-live record, then delete it from the
server.

## 10. The evidence, and what vouches for it

None of it rests on HyFib's word, or on this document's.

| Evidence | Run or step | Vouched for by |
|---|---|---|
| The bundle's SHA-256, compared two ways | 3.1 | IT's own `Get-FileHash`, against a value sent by a second channel |
| `pg_test_fsync` figures, three preflight reports | 3.2 | PostgreSQL's own tool; Windows, read by the preflight |
| The busiest hour of the present software | T7 | The present software's own day book, and the in-charges who read it |
| `r1` to `r6` reports (`.md` and `.json`) | R1 to R6 | The load test's exit code against SRS §7.3, on the hospital's machine |
| The performance counters and PostgreSQL's readings | Section 7 | Windows and PostgreSQL, not HC360 |
| The PERF-03 and PERF-04 times | Section 6 | A stopwatch and a second person |
| The removal check | Section 9 | PostgreSQL's catalogue and Windows |

**Gate E.** PERF-01 met for the peak mix (R2) on this machine, with the server's readings healthy (section 7), and
the margin over the hospital's busiest hour written down (section 4). Signed by the hospital IT officer: __________
and HyFib: __________ Date: __________

## 11. Updating the test server, and the record of its updates

Until section 9 removes it, the test server takes each new build with one click (DEPLOYMENT.md section 7, "Updating with
one click"). It holds no patient data: choose an hour when nobody tests on it.

1. **Look at the rights on HC360's folders**, on the server, in PowerShell as Administrator:

   ```powershell
   icacls "$env:ProgramFiles\HyFib\HealthCare360\Server"
   icacls "$env:ProgramData\HyFib\HealthCare360"
   ```

   *Pass:* nobody's own account is listed. One that is stops the update: DEPLOYMENT.md section 3, "HC360's folders and
   File Explorer", says what to do about it first.
2. **Download the bundle** to *Downloads* on the server, signed in to GitHub: Actions › Release › the newest
   successful run, its artifact `HC360-Hospital-…`. The run's page shows the artifact's SHA-256; HyFib sends it by a
   second channel too, as at T2. If the browser shows *Page not found* after the sign-in, look in its downloads before
   trying again: the download may have started all the same.
3. **Ask everyone to save their work and close HC360**, terminal users included. Then start *Update HealthCare360*
   from the Start menu and paste the SHA-256. *Pass:* it ends with
   `HC360 on this computer is now <version> (build <number>)`.
4. **Check it.** The sign-in page shows the new build, and the backup made just before the change opens, in PowerShell
   as Administrator:

   ```powershell
   $server = "$env:ProgramFiles\HyFib\HealthCare360\Server\HyFib.HealthCare360.Server.exe"
   $backup = Get-ChildItem "$env:ProgramData\HyFib\HealthCare360\backups" -Filter *.hc360bak | Sort-Object LastWriteTime | Select-Object -Last 1
   & $server backup verify --in $backup.FullName --key original
   ```

   *Pass:* `PreMigration backup of 'hc360' taken …` and `The backup decrypts in full and matches its manifest.` An
   update that changed no table made no such backup, and this checks the last nightly one. Once an administrator has
   made a new recovery key (Administration › Backups), leave `--key original` out, and type the key when it asks.
5. **Ask everyone to open HC360 Desktop again.** The update closes it in every session on the server's computer, and
   nothing opens it by itself.
6. **Delete what a refused try left**: its folder in `C:\HC360-Release`, about 2.5 GB. Keep the folders of the build
   that runs and of the one before it, for DEPLOYMENT.md section 7, "Going back".
7. **Add the update to the record** below.

### The record

| Date (IST) | From | To | The bundle | Result |
|---|---|---|---|---|
| 26 December 2026, 04:11 | 1.0.0 from `86afd995`, installed on 11 December | 1.0.1 (build 89) from `a525dd2a` ([what changed](https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/compare/86afd99511...a525dd2ab7)) | `HC360-Hospital-1.0.1-build89-win-x64-unsigned-a525dd2ab7` of [Release run 51827419532](https://github.com/HyFib/HyFib-HealthCare360-NanaHospitals/actions/runs/51827419532), 946,364,918 bytes, SHA-256 `b90ad38fed0b295f44cf76aa9178f1099f06ebdc82b5084d771d1a4fa23fa378`, kept until 8 January 2027 | **Done, at the second try.** All seven steps passed. HC360 stopped at 04:11:30, and the new build answered at 04:12:37. All 15 settings and the hospital CA are as they were. The backup made just before the change was read back in full at 04:38 |

### What went wrong on 26 December 2026, and what prevents it now

The changes to the installer, the guided installer and the server came with the pull request that added this section:
the builds after it have them.

| What happened | Why | What prevents it |
|---|---|---|
| The first try, at 04:00, was refused: "3360 item(s) in C:\Program Files\HyFib\HealthCare360\Server …, or may be changed by them". HC360 ran on, on the build before | An administrator's own Windows account had full control of the program folder: given on 11 December, after the installation, most likely by *Continue* in File Explorer. The installer refuses such a folder, and this was its first run since | Users may read the program folder, so File Explorer asks nothing there. The installer copies every program file anew, even one that looks the same. Step 1 looks before the download |
| It took ten more minutes to find whose right it was and to take it out | The refusal named the first item, but neither the account nor what to do | The refusal names the account, says where such a right comes from and, for the program folder, gives the command that takes it out |
| `backup verify`, run by a script after the update, waited and said nothing | It asked for the recovery key where it writes its result, which the script kept: nobody saw the question | It asks where somebody sees it. Where nobody would, it says how to give the key, and stops. Step 4 needs no key typed |
| HC360 Desktop was closed in every session on the server's computer, and stayed closed | The update replaces its program files, and nothing opens it again | The update says so at its end, and step 5 |
| GitHub showed *Page not found* after the sign-in for the download | The download had started all the same | Step 2: look in the browser's downloads. The SHA-256 says whether the file is whole |
| The refused try left about 2.5 GB on the disk | Each try extracts the bundle into a folder of its own, which holds its record | Step 6 |
