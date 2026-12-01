# HealthCare360 gap review and zero-loss backup strategy: 28 November 2026 (HEAD `0dcc1f88`)

## The answer in short

- **HC360 cannot lose nothing today.** Its backups are careful, but every protection it has is periodic or
  asynchronous. A committed bill can exist only on the server's own disk for up to 24 hours (default install),
  15 minutes (WAL archive) or the standby's lag (standby).
- **Zero loss of acknowledged database commits is achievable** with one change of principle: a commit is not
  acknowledged until its WAL is on a second machine or disk. A kill test on a real PostgreSQL (section 2) lost 0 of
  about 100,000 acknowledged commits that way, and 25,000 to 67,000 with the methods HC360 uses now.
- **Three stores are outside that guarantee and need their own fix:** uploaded documents, encryption keys, and work
  still in the browser.
- **A recovery can itself corrupt the record.** After a failover nothing holds the outbox, moves the number series or
  reports which transactions were lost, and two servers can both act as primary.
- **Application gaps:** of the 21 November review's 15 P0 items, 12 are fixed with tests, 2 are partly fixed and 1 is
  open (the department switches).

## How this review was done

- **Starting point.** The code and scripts at HEAD, not `DEPLOYMENT.md` or `TRACEABILITY.md`.
- **Who read what.** Four read-only reviewers, one scope each:
  1. PostgreSQL durability settings, backup schedules and alerts;
  2. correctness after a restore, a point-in-time recovery (PITR) or a failover;
  3. the 21 November review's items, re-checked against the code;
  4. data lost before it reaches the database: browser, desktop shell, lab agent, webhooks, uploads, downtime.
- **Re-traced by the lead in the code:** document writes without a flush; the fence reading "unreadable" as "not
  replaced"; the failover's only liveness check; the restore marker written by `Restore-HC360.ps1` alone; the
  lock-screen sign-out deleting drafts; the ASTM end-of-transmission path; the absence of any synchronous replication
  setting; the PostgreSQL installer's option file.
- **Measured.** `tools/durability/rpo-kill-test.sh`: four writers log an id only after PostgreSQL acknowledged its
  commit; every server process is killed at once and the data directory deleted; the survivor is recovered and the
  acknowledged ids missing from it are counted.
- **Not done.**
  - No HC360 build or test was run.
  - The kill test ran on PostgreSQL 16 on Linux over a local socket, not on PostgreSQL 17 on the Windows Server Node.
  - Findings marked *inferred* rest on how NTFS or a device behaves, which was not tested.
  - The P1 and P2 re-check relied in places on commit titles plus a reading of the file (PF/ESI, dialysis, SMART, RPM).
- **What would show these findings are right.**
  - For each gap: a failing test written to its scenario before the fix.
  - For the strategy: the kill test repeated on the Server Node and its standby, and the power pulled on the primary
    during the pilot with the lost-transaction count read afterwards.

Severity is as in the 21 November review: **P0** likely harm to a patient, a statutory failure or data loss; **P1**
medium; **P2** low.

## 1. Where data can be lost today

"Default" is the guided installer with the second backup copy it requires. "Best" adds
`Enable-HC360Replication.ps1 -WalArchive -StandbyAddress`, a NAS second copy and the off-site bucket.

| Failure | Database: default | Database: best | Documents | Keys |
|---|---|---|---|---|
| HC360 process crash | 0 | 0 | 0 | 0 |
| Power cut | 0, if the disk honours flushes | 0 | Seconds of uploads: row kept, file may be empty (*inferred*) | A key file being rotated |
| Data disk dies | Up to 24 hours | Standby lag; 15 minutes from the archive alone | Up to 24 hours, in both | Up to 24 hours |
| Server stolen or burnt | Everything, if the second copy is a disk in or on the same machine | Standby lag | Up to 24 hours | Up to 24 hours |
| Ransomware with admin rights | Everything but an unplugged USB disk (up to 7 days) | About 16 minutes, from WAL on a WORM share | Up to 24 hours | Up to 24 hours |
| Bad rows noticed 3 days later | Whole-database restore; 3 days of everyone's work rolled back | PITR to the minute, still whole-database | Not affected | Not affected |
| Silent disk corruption | Not detected: no data checksums on PostgreSQL 17 | Same | Live files are never re-read | Not detected |

Evidence: no `synchronous_standby_names` or `synchronous_commit` anywhere in the repository;
`Enable-HC360Replication.ps1:757` (`archive_timeout = '15min'`), `:376` (archive command, own disk only);
`Backup.cs:425-443` (documents only in the nightly backup); `Install-PostgreSQL.ps1:134-142` (no checksum option).

## 2. The kill test

Each run: about 22 seconds of four writers, then every PostgreSQL process killed and the data directory deleted.
"Stall" freezes the receiving side for 3 seconds before the crash, as a WiFi or switch fault would.

| Strategy | Acknowledged commits | Lost |
|---|---|---|
| WAL archive, 15 s timeout standing for HC360's 15 min | 243,644 and 234,870 | **66,816** and **58,049** |
| Asynchronous standby, link healthy | 220,147 | 0 |
| Asynchronous standby, link stalled 3 s (what HC360 sets up) | 232,394 and 206,460 | **26,814** and **24,772** |
| Synchronous standby, link healthy | 123,811 and 97,965 | 0 and 0 |
| Synchronous standby, link stalled 3 s | 100,578 (none during the stall) | 0 |
| Synchronous WAL receiver on a second disk, no second server | 98,822 | 0 |
| Synchronous WAL receiver, stalled 3 s | 119,744 (none during the stall) | 0 |

What it shows:

- An asynchronous standby loses nothing only while its link is perfect. It loses everything acknowledged during a stall.
- With a synchronous receiver, the writers wait during the stall and nothing acknowledged is lost. That is the price:
  the hospital pauses instead of losing data.
- A second server is not required. `pg_receivewal --synchronous` writing to a disk in another room gave the same result.
- Throughput roughly halved at this artificial rate. A hospital's load is thousands of times lower; measure it with
  `tools/HyFib.HealthCare360.LoadTest` before deciding.
- One synchronous run failed in the test harness (the survivor was stopped before it was counted). Two repeats gave 0.

## 3. Recommended zero-loss strategy

No system loses nothing under every failure. What can be promised, and tested, is this:

| Failure | Target | How |
|---|---|---|
| Any single disk, server, power or software failure | **0 acknowledged commits, 0 documents** | Layers 1 to 4 |
| The whole building (fire, theft of both machines) | Minutes | Layer 5 |
| Ransomware | Minutes, from a copy the server cannot delete | Layer 5 |
| A person's or a bug's wrong change | Recover to the minute before it | Layer 6 |

**Layer 1: the disk under the database.** RAID-1 on power-loss-protected SSDs, a UPS with a clean shutdown, and data
checksums (PostgreSQL 18, or `initdb --data-checksums`; turning them on later needs downtime). Make RAID-1 and
checksums preflight failures, not warnings.

**Layer 2: synchronous WAL to two receivers.** Set
`synchronous_standby_names = 'ANY 1 (hc360_standby, hc360_vault)'` with `synchronous_commit = on`.
- `hc360_standby` is the standby server.
- `hc360_vault` is `pg_receivewal --synchronous` running on the NAS or a third machine in another room.
- Either one acknowledging is enough, so one of them can be down without stopping the hospital.

**Layer 3: a decision only the hospital can make.** When neither receiver answers, PostgreSQL holds every commit.
- *Strict:* the hospital stops and switches to the downtime procedure. Nothing is ever lost.
- *Degrade:* after a set number of seconds HC360 drops to asynchronous, raises a critical alert and SMS, and records
  the unprotected interval. Loss is then possible only during an alarmed interval.
- Recommendation: degrade after 30 seconds, with the alert, for wards and the emergency room. The medical
  superintendent should sign whichever is chosen.

**Layer 4: documents and keys, which the WAL does not carry.**
- Write each upload with write-through and a flush before its row commits (`FileStore.cs:125`), and the same in the
  key mover (`FieldKeyMover.cs:476-479`).
- Before the row commits, also put the encrypted file into the second copy's `blobs\` folder. `BackupStore` already
  names and verifies files that way, so the nightly backup finds it present.
- A key rotation completes only once a verified backup holding the new key is on the second copy. Today a failed
  catch-up backup still settles it (`BackupAfterChange.cs:12-16`).
- Give the standby the documents and the keys, so that a failover does not start by restoring last night's backup.

**Layer 5: off site and immutable.** Ship sealed WAL to the Object Lock bucket as well as the nightly backup (today
only the nightly goes: `BackupOffsite.cs`). Site-loss RPO becomes the upload interval. Make "no off-site copy" critical,
not a warning (`BackupOffsite.cs:378`).

**Layer 6: recovery that keeps the record true.** Fix section 4's items R1 to R5, and extend the weekly test restore
to replay a base backup plus WAL, so the archive is proven before it is needed.

**Proof before go-live.** Run the kill test on the Server Node pair; pull the primary's power during the pilot under
`LoadTest`; run `Invoke-HC360RestoreDrill.ps1` from the off-site copy alone. Record the three results in the go-live
checklist.

## 4. Gaps found

### P0: data loss or a contradictory record

| # | Area | Gap | Evidence |
|---|---|---|---|
| D1 | Replication | No synchronous replication. Commits not yet streamed are lost with the primary. | No setting in the repository; `Enable-HC360Replication.ps1:714,767`; section 2 |
| D2 | Documents | Protected only by the nightly backup, and not on the standby. After a failover or PITR, rows point at files that do not exist. | `Backup.cs:425-443`, `Invoke-HC360Failover.ps1:297-298` |
| D3 | Documents | The file is written without a flush, then the row is committed durably. A power cut can leave a row with an empty file, which the next backup copies. (*effect inferred*) | `FileStore.cs:125-128`, `FieldKeyMover.cs:476-479` |
| D4 | Keys | Field keys are bound to the machine, and the standby holds none. A disk lost after a rotation whose catch-up backup failed leaves data nobody can read. | `FieldProtection.cs:455-457`, `BackupAfterChange.cs:12-16,33-35` |
| D5 | Second copy | The installer and System health compare drive letters only. A second internal disk or partition passes, so theft or fire takes the database and every backup. | `Install-HC360Server.ps1:480-485,577`, `SystemHealthBackups.cs` (`SecondCopyFault`) |
| R1 | Failover | Split brain. The only check is `pg_isready` from the standby; a timeout counts as "gone". The fence is a file on a share, and an unreadable share reads as "not replaced". Two servers can both issue UHIDs and bills. | `Invoke-HC360Failover.ps1:248-254,289-293`, `PrimaryFence.cs:55-65,165-177` |
| R2 | Failover | Transactions the old primary acknowledged but had not shipped are discarded when it is rebuilt. The script prints the lag; nothing lists what was lost. | `Invoke-HC360Failover.ps1:238-245`, `New-HC360Standby.ps1:340-344` |
| R3 | Failover, PITR | Only `Restore-HC360.ps1` writes the restore marker. After a failover or PITR the outbox is not held (SMS, WhatsApp, ABDM transfers and refunds go again) and the audit trail reports tampering for ever. | `Restore-HC360.ps1:226-232`, `NumberSeriesStartupCheck.cs:131-141`, `AuditSealer.cs:219-224` |
| R4 | Failover | With no shared second copy the standby has no number high-water mark and starts without a warning. Numbers issued in the lag window are issued again. | `NumberSeriesStartupCheck.cs:112-116`, `NumberSeriesHighWaterMark.cs:218-221` |
| E1 | Shared ward PCs | "Not Asha? Sign out" on the lock screen deletes every user's saved drafts without asking. So does another person signing in. | `LockScreen.tsx:172-177,410-411`, `session.ts:366`, `drafts.ts:89-93,136-141` |
| E2 | Laboratory | An analyser message that ends without a terminator record is processed "best effort" after every frame was acknowledged. If the save fails, the analyser believes the results were sent. | `AstmSession.cs:161-166` |

### P1: medium

- **Backups**
  - The WAL archive is copied without a flush, never read back and never restore-tested. A hole shows only at a real
    restore (*inferred*). `Enable-HC360Replication.ps1:376`, `WalArchive.cs:374-392`.
  - No data checksums on PostgreSQL 17, the default. `Install-PostgreSQL.ps1:34,134-142`.
  - Off-site and WAL archiving being off raise a warning or nothing. `BackupOffsite.cs:378`, `SystemHealth.cs:218-219`.
  - Alerts come from inside HC360. A dead server sends none unless the optional outside heartbeat is set, and a stale
    backup is critical only after 36 hours. `SystemHealthAlerts.cs`, `SystemHealth.cs:228`.
  - Weak recovery-key custody is a warning; losing the key loses every backup. `RecoveryKeyCustody.cs:134-150`.
- **Recovery**
  - The outbox hold releases everything at once; staff cannot list or cancel single messages. `OutboxHold.cs:96-151`.
  - Nothing stops an older backup being restored over a newer database, and a failed marker write only warns.
    `Restore-HC360.ps1:139-197,227-232`.
  - After a restore the settlement job re-fetches only yesterday and today. `GatewayReconciliationJob.cs:309`.
  - `DocumentIntegrityCheck` runs only from the command line and the drill, and never finds files with no row.
    `DocumentIntegrityCheck.cs:36-66`, `ServerCli.cs:959-968`.
- **Before the database**
  - Closing the HC360 Desktop window never asks the page about unsaved work. `MainWindow.xaml.cs:763-773`.
  - No drafts on the MAR dose dialog, intake and output, assessments, care plan, restraints, vital signs, the culture
    dialog, OT counts and recovery, or consultant visits.
  - The idempotency key is remembered only after a failure is seen, and in `sessionStorage`. A crash mid-save makes the
    retry a new request. `client.ts:165-187`, `rememberedKeys.ts:8-13`.
  - The lab agent has no spool and reports dropped bytes to nobody. `Relay.cs:141-161`, `InstrumentRelay.cs:116-123`.
  - Clinical paper records from a downtime (doses, vitals, notes) are closed by a count, not checked dose by dose.
    `Quality/Domain/Downtime.cs:67-73`.

### P2: low

- A draft that cannot be saved to browser storage fails silently (`drafts.ts:163-165`).
- The offline copy cannot be opened after the app restarts during an outage (`vault.ts:129-137`; documented).
- The nightly archive is renamed into place on the server without a flush (`Backup.cs:467-516`).
- `hc360.settings.json` is in no backup (`BackupArchive.cs:132-157`).

## 5. The 21 November review, re-checked at HEAD

| Result | P0 (15) | P1 (32) | P2 (14) |
|---|---|---|---|
| Fixed, with a test | 12 | 30 | 8 |
| Partly fixed | 2 | 1 | 2 |
| Open | 1 | 0 | 3 (waiting on the hospital) |
| Not individually verified | 0 | 1 | 1 (OTP lockout) |

- **Open, P0 #15:** the department switches. `FeatureKeys.cs` still has only the portal, telehealth and ABDM. From
  wave 3 a live EMR fills worklists in departments still on paper.
- **Partly fixed, P0 #2:** SDK 11.0.100 and several 11.0.x packages still build a net10.0 product. A script now checks
  the bundled runtime, but the readiness assessment was not repeated on this build.
- **Partly fixed, P0 #14:** an old tube number still matches for 3 days by default, flagged rather than blocked.
  Migrated databases only.
- **Partly fixed, P1:** the paediatric early warning score ships switched off, with bands its own code calls
  provisional (`Pews.cs:40`).
- **P0 #3 (second copy):** now a critical alert and an installer gate. D5 above is what remains of it.
- **Documents ahead of the code:** `TRACEABILITY.md:405-409` counts all 14 code-defect P0 items as fixed. Two are
  partial.

## 6. Order of work

1. **Before any go-live:** D5 (second copy on another machine), D3 (flush uploads), E1 (keep other users' drafts), R3
   (marker on failover and PITR), data checksums. All are small.
2. **Before the standby is relied on:** D1 with the Layer 3 decision, R1, R2, R4, D2 and D4.
3. **Before wave 3:** the department switches (P0 #15), drafts on the nursing forms, the desktop close prompt.
4. **Before wave 4:** E2 and the lab agent's dropped-byte report.
5. **Then:** WAL off site, the PITR test restore, the per-message outbox release, the downtime dose checklist.

## 7. What was not determined

- Which server the workstations reach during a network split (name or fixed address). It decides how bad R1 is.
- Whether the standby is installed with the anchor mirror and the shared second copy.
- What EnterpriseDB's installer sets for `fsync` and `full_page_writes`; PostgreSQL's defaults were assumed.
- Whether `pg_receivewal --synchronous` behaves on Windows as it did here.
- How each analyser model behaves after repeated refusals, and whether it keeps unsent results.
- Whether `bill.version` stops a duplicate payment after a crash mid-save.

## 8. What is pending to be implemented

Sources: `TRACEABILITY.md`, `MODULE-ROLLOUT-PLAN.md` §2 and §9, `RELEASE-1.0.0-READINESS.md` §2, §7 and §8, each module
document's "Not built" and "Not covered yet" notes, and sections 4 and 5 above. Items are grouped by who can close them.

### 8.1 HyFib engineering: needed for a wave

| Work | Size | Needed by |
|---|---|---|
| Department switches (rollout plan items 1 to 6): switch catalogue and profiles; every route group under a switch; staff app and portal; background services; seams; one CI run per wave | About 38 switches; 225 route groups (1,661 endpoints); 43 screen manifests; 29 background services; 41 event kinds and 18 contracts with no stand-in | Wave 3 |
| Screens for supplier returns (purchase debit notes) | One screen group | Wave 1 (a procedure covers it until then) |
| Screens for payable adjustments and stock levels per store | | Wave 1 to 2 |
| Screens for HR statutory payroll: EPF, ESIC, bank files, TDS challans, Form 16, Form 24Q, gratuity, bonus, tax declarations | Server built | Wave 6 |
| Screens for doctors' TDS (26Q, 16A) and tax profiles | Server built | Wave 6 |
| Screens for quality audit templates, starting an audit, an HAI case entered by hand, SMART app registration | Server built | Wave 6 to 7 |
| Admin screens for about 45 to 55 settings (`lab.requirePaymentBeforeCollection`, `inpatient.bedDayPolicy`, `doctorfees.tds.percent`, …) | | Each setting's wave |
| A printed document for a debit note | | Wave 1 |
| Durability and recovery fixes: D1 to D5, R1 to R4, E1, E2 and the section 4 P1 items | Section 6 gives the order | Section 6 |
| Follow-ups of M9 and P6: the admission is not checked on coding, medical-record, and birth and death register entries; FHIR reads and delta checks do not read across a merge | | Wave 3 to 5 |
| The 14 November review's ten hardening items (readiness report, section D) | None is a blocker | Before 1.1 |
| The .NET 11 SDK and 11.0.x packages on a net10.0 product: revert, or repeat the readiness assessment on this build | | Release 1.0.0 |
| The "going back" drill (rollout plan item 8): written, not yet run | One drill | Before 1.0.1 |
| The same SMS, WhatsApp, e-mail or in-app alert sent twice after redelivery (accepted for now) | Fix per handler in `OUTBOX-IDEMPOTENCY-2026-11-25.md` | Accepted for 1.0.0 |

### 8.2 Not built, by each module document's own account

- **Statutory reporting** is still done by hand outside HC360: IHIP line list, Ni-kshay notification and the chemist's
  anti-TB sale notice, VigiFlow (PvPI), MvPI's ADRMS, bio-medical waste forms to the Board, Form 3F and 3G.
- **Insurance (NHCX):**
  - not built: the payer certificate lookup, the API calls and callbacks, and message signing;
  - not built: loading a pre-authorisation, claim or eligibility check from Billing and recording the insurer's answer.
- **Payments:** PayU and other gateways; Cashfree's in-page checkout.
- **Emergency:** a waiting-area tracking display, trauma scores beyond ESI, a supplementary wound certificate with a
  reserved opinion, the examination report's own form.
- **Stewardship:** a time-out for antibiotics that are not restricted; days of therapy per 1,000 patient-days; the IV
  route of fosfomycin and minocycline.
- **Registration lapse:** a second person's approval of the doctor's override; OPD sessions and bookings are not checked
  against the registration.
- **Support services:**
  - bio-medical waste: liquid waste and the training register;
  - mortuary: embalming, the post-mortem, freezer temperature logs and charges;
  - ambulance: GPS, the crew's patient care record, fuel and maintenance logs;
  - linen: RFID, an outsourced laundry's challan, linen charges;
  - housekeeping: cleaner assignment by area or shift, cleaning-material stock, surface swab cultures.
- **Privacy:** deleting clinical records after their retention period; cross-border transfer rules; the Data Protection
  Board's consent-manager format.
- **Other:** a ward duty rota; the e-way bill API; staff fingerprint sign-in; opening the offline copy after an app
  restart during an outage.

### 8.3 Blocked on outside parties (the 10 Blocked rows, and the release blockers)

| Item | What is missing | Who acts |
|---|---|---|
| EHR-08 ABDM records | Sandbox and production credentials; HFR and HIP registration (the HPR check runs on a simulator until then) | NHA, requested by the hospital |
| PP-06 Hindi and Tamil | Native-speaker review | The hospital or HyFib |
| FO-01..06 Registration in 60 s | Timed with a stopwatch at the desk | The hospital, at acceptance |
| MRD-01..06 ICD | WHO ICD-API credentials; the licensed ICD-10 ClaML file | The hospital |
| INT-BIO Aadhaar | AUA or sub-AUA licence, ASA, certified readers; for staff sign-in an Aadhaar Data Vault and a management decision | The hospital |
| SEC-06 ASVS L2 | Sign-off (130 Met, 61 Partial, 8 Gap) | The hospital's security officer |
| PERF-01..04 | Runs on the Server Node, its database and its workstations over the hospital network | The hospital or HyFib |
| GST e-invoice | An IRP/GSP sandbox run | The hospital |
| R2 Release signing key | `ReleaseKeys.Trusted` is still empty, so a tagged release stops | HyFib |
| R6, R10 | Dependabot alerts read; CodeQL alerts 23 and 24 dismissed | HyFib repository admin |
| S1 | Authenticode signing certificate (checksums by a second channel until then) | HyFib |
| Tally and laboratory | Answers T2, T9, T16, T18 to T21, N13, L1 to L3; T10's formats, the price list, the outsourced tests | The hospital |

### 8.4 Decisions only the hospital can make

| Decision | Gate |
|---|---|
| MFA for clinical roles | Wave 3 |
| Whether one user may confirm every role's part of the WHO surgical checklist | Wave 5 |
| PEWS bands, transcribed from the NHS England 2023 charts and signed by the paediatricians | Wave 5 |
| Theni municipality's Professional Tax slabs | Wave 6 |
| Synchronous replication (D1), decided on 1 December 2026: **strict**. A save waits until the standby has it, and saving pauses while it cannot confirm one. No second receiver (a "vault"): the hospital accepts that a restart of the standby pauses saving hospital-wide, with a clear message on every workstation. IT on-call is told by SMS, at several numbers, which the hospital sets later. Built (section 9). Still open: whether the standby's Windows updates only download, and are installed by hand between `-Asynchronous` and `-Synchronous`, or restart it at night with a few minutes' pause (DEPLOYMENT.md section 9, "Strict replication"); and how long the wards wait before IT lets saves go on without the standby | Before relying on the standby |
| Documents between backups (D2), decided on 1 December 2026: **one OneDrive folder**, and no NAS or USB disk. Each document is saved twice before its record, the standby's documents folder is kept filled from that second copy, and System health checks both. Answered the same day: OneDrive for Business, uploaded to through Microsoft Graph with an app registration by the Microsoft 365 admin; while the internet is down, HC360 keeps each document on the server and uploads it once the internet is back, with a critical alert meanwhile; the hospital signs off, under the DPDP Act, documents kept encrypted in Microsoft's cloud, the keys staying on the server. Built (section 9). Still open: the Microsoft 365 administrator's steps (DEPLOYMENT.md section 8, "Documents in OneDrive"): the account kept for HC360, the app registration with Sites.Selected, its grant on that OneDrive, and each server's certificate uploaded | Before relying on the standby |
| With no NAS or USB disk: where the backups' second copy (D5) and the failover's record beside it (R1) go, as both need a place the two servers reach | Before relying on the standby |
| WAL archiving on or off | Before relying on the standby |
| A second backup copy on another machine, and a dedicated server instead of a desk PC in daily use | Go-live |
| The rollout plan's eight questions (`MODULE-ROLLOUT-PLAN.md` §10): first department, signatories, departments that exist, wave 1 pharmacy registration, a training PC, legacy pharmacy access, quiet hours, branches | Wave 1 |
| Backup sizing measured on the Nana server (`incremental-backup.md`, Appendix A) | Go-live, then after a month |

## 9. Implementation status (28 November 2026)

Each fix is one commit on `hyfib/beautiful-gauss-ohsfnt`, with its tests. "Here" means the tests ran in the review
container: Linux, the .NET 11 runtime rolled forward, PostgreSQL 16, PowerShell 7.6. "CI" means they need Windows.

| Gap | What changed | Tests | Ran |
|---|---|---|---|
| E1 | Drafts stay for their own user when someone else signs them out of a locked screen or signs in; their own sign-out still clears theirs; others' go after 14 days, or oldest first when the computer is full | `drafts.test.ts`, `LockScreen.test.tsx`, `useFormDraft.test.ts` | Here: the core and portal suites, and the staff app's draft, shell and offline tests |
| D4 | The backup after a key rotation or a failover is settled only by one that succeeded and reached the second copy; tried again hourly; `backup.key_not_backed_up` critical meanwhile | `BackupAfterChangeTests` | Here |
| Checksums | `Install-PostgreSQL.ps1` turns them on in a new cluster; the preflight reports them; `database.checksums_off` warns | `Test-PostgresInstaller.ps1`, `Test-ServerNodePreflight.ps1`, `DatabaseChecksumWarningTests` | Here; the installer itself CI |
| R1 | The failover refuses while HC360 answers on the old primary, and promotes only with `-OldPrimaryIsOff` | `Test-StandbyScripts.ps1` (the decision, the port probe); `Test-StandbyReplication.ps1` (a real failover) | The decision here; the failover CI |
| D3 | `DurableFile` flushes a document before its row commits, and before the key mover renames its copy; an architecture test holds it | `DurableFileTests`, `DocumentWriteTests` | Here |
| R3 | The database records the cluster timeline it last started on; a start on a newer one (a failover, a point-in-time recovery) holds the messages, raises the series and records the break, once | `ClusterTimelineTests`, `NumberSeriesHighWaterMarkTests`, `NumberSeriesRestoreTests` | Here, against a restored copy standing in for the promoted standby |
| R4 | With no high-water mark, each series goes 100 past the database's own last number, and System health names them | `NumberSeriesHighWaterTests`, `NumberSeriesRestoreTests` | Here |
| D5 | A second copy on another partition of the server's disk is refused by the installer and reported by System health; an internal second disk gets a note | `Test-InstallerSecondaryBackup.ps1`, `BackupDiskTests` | The decisions here; Windows' disk queries CI |
| E2 | An analyser message ended without a terminator and not stored is kept encrypted in `lab\unstored`, tried again every minute while the line is idle, and `lab.results_kept` is critical after five minutes | `AstmSessionTests`, `LabMessageSpoolTests` | Here |
| R2 | `Export-HC360LostWork.ps1`, run on the old primary once it is the new standby, lists the saves it made after the standby took over that the new primary does not have, with the rows they left, and copies their documents. It reads the old primary's WAL (`pg_waldump`) and rows (`xmin`), its data folder started read-only, and lists nothing if that WAL is incomplete | `Test-LostWorkScript.ps1`; `Test-StandbyReplication.ps1` (a real failover) | The functions here, and the script's core on PostgreSQL 16 failovers with HC360's schema: a savepoint, a rollback, a transaction open across the cut, an event sealed after it, an id reused on the new primary, a missing WAL file. The script itself CI, whose first run found that PostgreSQL 17 on Windows refuses `wal_keep_size` above 2097151 (fixed) |
| D2 | Every document copied to the hospital's OneDrive folder through Microsoft Graph before its row commits, checked by its QuickXorHash (rclone's vectors), signed in with a certificate per server and no secret; a copy not made within 15 seconds lets the save go on, and a background job copies it, newest first, with `documents.copy_failing` critical after ten minutes; a key rotation copies again; the standby's documents folder filled every minute by `documents mirror` (a scheduled task), checked by hash, with its status read by the primary; `Enable-HC360DocumentCopy.ps1` sets it up only once HC360's `documents check` passes on the hospital's tenant | `QuickXorHashTests`, `OneDriveFolderTests`, `DocumentCopyWarningsTests`, `DocumentMirrorTests`, `DocumentCopyCheckTests`, `DocumentCopyTests` (integration, a fake Graph), `Test-DocumentCopyScript.ps1` | Here, against a fake Graph; the hospital's tenant once set up |
| D1 | Strict replication: `Enable-HC360Replication.ps1 -Synchronous` and `-Asynchronous`, recorded in the hospital database; the failover and a rebuilt standby never wait for a standby they lack. Standby mode: while no standby confirms saves, saves of patient data are refused at once with a clear message on every workstation, bookkeeping (sign-in, viewing, audits, alerts, messages) commits on the primary alone, saves left on the primary alone are counted, and System health and IT on-call are told at once. IT on-call alerts go to several numbers | `StandbyModeTests` (unit, and integration on a PostgreSQL whose standby never connects); `Test-StandbyScripts.ps1`; `Test-StandbyReplication.ps1` (a real pair: a save waits, a cancel commits locally, a promoted standby does not wait); `AlertReadinessTests`, `WifiMonitorTests`, `AlertingTests`; the staff app's banner tests | Here, but for the real pair, CI |

Still open, in the order of section 6:
- **D1's two operating choices** in section 8.4: the standby's Windows updates, and how long the wards wait. The
  hospital also enters IT's on-call numbers (`alerts.oncallPhone`), and runs the quarterly drill's new step, which
  checks that saving pauses and comes back.
- **D2's set-up at the hospital** (section 8.4): the Microsoft 365 administrator's steps, then
  `Enable-HC360DocumentCopy.ps1` on the primary and, with `-Standby`, on the standby. The same OneDrive folder, which both
  servers reach, could also hold the backups' second copy and the failover's record (the question in section 8.4 with no
  NAS or USB disk), if the hospital wants it.
- The section 4 P1 items.
