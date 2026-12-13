# Release 1.0.0: readiness report

**Status: not released, and not ready for patients.** Updated on 9 December 2026, for the candidate `86afd995`,
`main` after #456. Its CI run on `main` (#1656) passed all six jobs. The update of 25 November was for `71468cc5`,
`main` after #401. The assessment below was made on 18 November, for `31eb025f`, `main` after #377.

**The release workflow on `main`, on 12 December.** Started by hand on `main` at `a91b0eaf`, after #504 (23 of
Dependabot's updates), its run #72 (48977032446) passed. It is the first release build of `main` since `86afd995`, and
the first to hold #489, SDK 11.0.101 (#498), Serilog.Sinks.File 8.0.0 (#505) and #504. It ran 17,417 tests, none failed
and 12 skipped: CI's 10, and two that need PostgreSQL with Windows sign-in, which CI ran on the same commit (#1788). It
signed HC360 Desktop's package with a throwaway key, checked every file a release would attach, and made the unsigned
hospital bundle `HC360-Hospital-1.0.0-win-x64-unsigned-a91b0eafc2`, kept until 26 December. Its files were downloaded
into a cloud container and checked again, the signature with OpenSSL: the server and HC360 Desktop carry the version
`1.0.0+a91b0eaf…` and ship .NET 10.0.16 and Serilog.Sinks.File 8.0.0. It shows the build, not the release: it is
unsigned, as no release key exists (R2), the tag's steps did not run, and nothing of it has been installed yet. #497 and
#507, merged after it, change the server. *Recommendation*, step 2, R2, sections 3.2 and 4, and *Appendix: sources* say
what was checked. Nothing else in this report was re-checked.

**#489, and `main` after it, on 12 December.** The branch of 9 December's last commits, after `2b5455f0`, were merged
into `main` in #489, at `cefe9cd9` (`2c6af228`), with no approving review. CI's run on `main` at that merge (#1777)
passed every job: 17,417 tests, none failed and 10 skipped. HC360 Desktop's 296 tests ran on Windows with none skipped,
so the check `40e0da24` added to `SigningScriptTests` has now run, and passed. Six of Dependabot's updates followed
(#498 to #501, #503 and #505). #505 changes what ships: Serilog.Sinks.File 8.0.0, which the server and HC360 Desktop
use. #498 moves the SDK that builds HC360 to 11.0.101, and #500 and #501 update the SBOM tool and the workflows'
actions, the release workflow's among them. CI's run on `main` after them (#1784, on `f9fee924`) passed every job, with
the same counts. The release workflow had not built `main` since #489; it has since (above). Dependabot's eight
alerts are the same advisories under new numbers, and none is fixed (R6). R2's facts were read again and stand.
*Recommendation*, step 2, and section 4 were corrected: the release workflow does not start by itself on the pull
request that sets the key or the version, so it is started by hand there. *Appendix: sources* says what was checked.
Nothing else in this report was re-checked.

**R10, on 11 and 12 December, and R6, on 12 December.** Code scanning is now CodeQL's advanced setup only, and
GitHub takes the CodeQL workflow's results again; SECURITY.md now rules on all 13 medium findings of run #1661.
Dependabot has three more alerts, for `css-what` in the SBOM tool, which wait by the same rule as the other five;
SECURITY.md now names them. R6, R10 and *Appendix: sources* say what was checked. Nothing else in this report was
re-checked.

**The branch of 9 December.** The branch `hyfib/optimistic-fermi-g3akja` starts from `86afd995`. It fixes the findings
in the code that *What the fixes left open* lists, builds the department switches' first phase, and does the
housekeeping that *Where the blockers stand* asks for. CI passed on it at `2b5455f0`, in pull request #460. It was then
built as the release candidate, `1.0.0-rc.1`, and tested: that found a defect that would have kept the candidate's HC360
Desktop package off its own server, fixed in `40e0da24` (and on `main`, separately, in `b6f46302`). On 11 December
`main` was merged into the branch (`efdba15b`), and #460 was merged into `main` at that head (`ee2a504c`), with no
approving review. The commits after `2b5455f0` followed in #489, from `hyfib/optimistic-fermi-g3akja-followup`, which
was merged into `main` on 12 December at `cefe9cd9` (`2c6af228`), also with no approving review. *What the branch of
9 December changes* lists each change with its commits, how it was checked, and what it leaves open.

**The update of 9 December.** It records the reviews of 4 December, the fixes of what they found, and the other pull
requests merged from 4 to 7 December (#446 to #456). They are in *What changed since 25 November*, *Where the blockers stand*, and
sections 1, 1.2, 7 and 8. It does not assess the gap review of 28 November
([GAP-REVIEW-2026-11-28.md](../reviews/GAP-REVIEW-2026-11-28.md)): the code review of 4 December found code for all its
D, R and E items, and its one open P0, the department switches, is D below. The other sections still describe
`71468cc5` or `31eb025f`, as they say.

- **Three reviews on 4 December**, all made by Claude agents with no person:
  - a code review of five risk areas, which found 3 high, 11 medium and 7 low defects;
  - a functional test through the screens, which found 5 new defects and reproduced 7 of the code review's;
  - a visual regression test, which found 4 places where text now wraps.
- **Every high and medium defect of the code review and of the functional test is fixed on `main`** (#450, #452).
  Their descriptions say each fix has a test that fails without it. The code review's lows are fixed by #450's
  commits too.
- **The restricted-record guard now covers the whole staff API**, checked by an architecture test (#452, #456).
  82 more endpoints check. 68 cases are **the hospital's to decide**, because a check would stop the desk that does the
  work.
- **No person has reviewed the fixes of 5 and 6 December.** Each fix report says so. The engineering lead's gate
  (section 7) is that review.
- **New features merged since 25 November** (#451, #453, #455): document templates, WhatsApp Web, OneDrive backups,
  mandatory out-patient steps, rosters, 51 reports, task tracking, biometric attendance and overtime. None of them was
  in the reviews of 4 December, except where the fixes of 5 and 6 December touched them.
- **An unsigned hospital bundle of `86afd995` exists.** The release workflow, started by hand on 8 December (run
  47964451319), built, tested and packaged it. It is for a test server only.

On 9 December, these things stand between this candidate and patients:

1. **The release signing key (R2).** Only HyFib can make it. Until it exists, no release can be tagged.
2. **A person's review of the fixes of 4 to 6 December**, and the engineering lead's sign-off for each wave
   (section 7).
3. **The hospital's decisions.** These were open on 25 November and are still open: one person confirming every role's
   part of the WHO surgical checklist, MFA for clinical roles, and Theni's Professional Tax slabs. These are new: the 68
   restricted-record cases, records received through ABDM for a merged duplicate, and how the portal returns from two
   payments started close together (section 1.2).
4. **The department switches (D)**, before wave 3. At `86afd995` the feature catalogue still holds only the portal,
   telehealth and ABDM. The branch of 9 December builds the first phase: a switch for each department, with only
   dialysis and the blood bank enforced so far.
5. **The hospital's own evidence** (section 7): the machine's preflight, the UPS and backup copies, the load test on
   its hardware, a restore drill, the ASVS sign-off, and the staff's acceptance of each wave's journeys. None of these
   is evidenced in the repository yet.

**The update of 25 November.** It records the gap review of 21 November
([GAP-REVIEW-2026-11-21.md](../reviews/GAP-REVIEW-2026-11-21.md)) and the pull requests that fixed it. They are in
*What changed since 21 November*, *Where the blockers stand*, and sections 1, 1.1, 1.2, 2, 5, 7 and 8. The other
sections still describe `31eb025f`, unless they say otherwise.

- **Every blocker and high finding of 18 November is fixed**, and so is every medium and low one (section 1.1).
- **The gap review found 62 more gaps in the code.** 56 are fixed and 2 were found to be no defect. 1 is fixed in part,
  with the rest accepted: outbox redelivery, whose patient-record re-send is fixed while duplicate notifications remain
  (section 8). 3 wait on the hospital's decision (section 1.2).
- **CI.** CI passed on the final head of each of these pull requests before it merged. The candidate is `main` at
  `71468cc5`. A CI run on `main` at that commit had not finished when this was written, so none is cited here.

The assessment of 18 November added what the earlier ones did not have:

- an independent review of the code on the paths where a defect harms a patient, money or privacy: medication, the
  laboratory, identity and access, and billing;
- mechanical scans of the whole server for the faults that hit hospital systems;
- mutation testing of the safety rules, to see whether the tests catch a fault (section 3.5).

**The review found 3 blockers and 12 high-severity defects** (section 1.1). Each was traced in the code by the
reviewer, then checked again by the author of this report. None of them was caught by the tests of 18 November, and
none was in the known limits. Each is now fixed with a test (section 1.1).

On 25 November, three things stood between that candidate and patients:

1. **What the code reviews left open (G and D).** Three decisions are the hospital's: one person confirming every
   role's part of the WHO surgical checklist, MFA for clinical roles, and Theni's Professional Tax slabs. The department
   switches are needed before wave 3 (section 1.2).
2. **The release signing key (R2).** Only HyFib can make it. Until it exists, no release can be tagged.
3. **The hospital's own evidence** (section 7): the machine's preflight, the UPS and backup disks, the load test on its
   hardware, a restore drill, the ASVS sign-off, and the staff's acceptance of each wave's journeys. None of these is
   evidenced in the repository yet.

This report replaces the assessment of 16 November, whose candidate was `31cae7c0`. It was written from:

- the candidate's CI run on `main`, its CodeQL run, the daily security audit on it, and the 8 CI runs on `main` since
  16 November;
- the repository's tags and releases, and its open issues and pull requests;
- the code at the candidate: four area reviews, the scans in section 3.4, and the mutation tests in section 3.5;
- [TRACEABILITY.md](../requirements/TRACEABILITY.md), [ASVS-L2.md](../security/ASVS-L2.md),
  [NANA-THENI-READINESS.md](NANA-THENI-READINESS.md), and the hospital's answers
  ([accounts](NANA-THENI-ANSWERS-ACCOUNTS.md), [laboratory](NANA-THENI-ANSWERS-LAB.md)).

The appendix lists every source. What could not be checked is marked **to confirm**.

This report covers the first release to Nana Hospitals, Theni: the version, the evidence that it works, what stops it,
and how it is built, installed and undone. [MODULE-ROLLOUT-PLAN.md](MODULE-ROLLOUT-PLAN.md) covers what goes live
after it, one department at a time.

## What the branch of 9 December changes

Written on 9 December 2026. The branch `hyfib/optimistic-fermi-g3akja` starts from `86afd995`. Claude agents made them,
with no person. CI passed on it at `2b5455f0`, in pull request #460, which was merged on 11 December at `efdba15b`
(`ee2a504c`). The commits after `2b5455f0` come from the signed release's rehearsal; they followed in #489, which was
merged on 12 December at `cefe9cd9` (`2c6af228`) once CI passed on it. The tests named under *How it was checked* ran
on the branch in a container. Each fix's commit message and report name the test that fails without the fix.

### Fixed in the code

These are the findings that *What the fixes left open* lists below, with the visual regression test's 4, and one that
the demo's re-recording found.

| Finding | What the branch does | Commits |
|---|---|---|
| A frequency written in words never reaches the ward round | "Twice a day", "three times daily" and the other words get their round times, so the order's doses show due and missed | `aff1b749`, `dcba55c2` |
| Approving a discharge, or a lab report's correction, changes a restricted record without the check | The check is made when an approval makes its change. It covers those two and 26 more kinds of approval: billing, insurance, clinical flags, patients' records, the pharmacy, the OT, dialysis and the ambulance. An approver who may not open the record gets 403 `patient.restricted`, and the request waits for one who may. The guard's test now reads what each approval changes | `2369755c` |
| 28 GETs read a record named in the query string with no check | The guard's test now sees ids in the query string. The day's narcotic account (Form 3H) names a restricted patient by the initials on screen. 23 need no check, each with its reason. 4 are left to the hospital (below) | `cc844404` |
| The ward round lists at most 200 patients, and says nothing of the rest | The round comes a page at a time, in the order of admission. It says "Showing n of N in-patients", and a button loads the next page | `b2b2d934`, `3cd6efa9` |
| A transfer request's message gives every ward in-charge the UHID and the reason | The reason is left out when the record is restricted, merged into a restricted record, or in a sensitive category | `4512d078` |
| medication-safety-3's residual: an extra dose of a round-scheduled or "as directed" order has no limit | An extra dose of a round order is kept to the order's doses a day and the spacing of its round times. A new in-patient order "as directed" must carry its least time between doses or its most doses in 24 hours (SRS revision 2.7) | `c8f51799`, `86ba8e51` |
| medication-safety-4's residual: an issue with no order has no maximum-dose check | A medicine typed onto the chart with no order adds the same medicine given in the 24 hours before to its maximum daily dose | `5fac52cc` |
| diagnostics-03's residual: a duplicate's results merged into a VIP record stay open | The guard treats a duplicate merged into a restricted record as restricted, in every check and list it makes | `93e6d0e9` |
| N4: a user whose only lab permission is `lab.qc.manage` has the lab overview's live updates refused | The lab's live updates admit `lab.qc.manage` | `be36221f` |
| Stock transaction, Stock update history and the Schedule H register show "This page could not be shown" whenever they have rows (on `main` since 5 December) | Their totals row's "Total" sits in a date-and-time column, and formatting it threw. Text that is not a date is now shown as written, in any column | `7e19d3d7` |
| The visual regression test's 4 regressions | The result flag stays on one line, in the sheet and the Lipid profile's report (1 and 2). Doctor schedules' session cards keep their lines, and the bookings button covers no text (3). Backups' buttons stay beside its title (4). A browser check now counts the lines of each | `5e8b1434`, `38916e3e`, `888f89bc`, `cd70af2a`, `354b9075` |

### Found on the pull request, and fixed

| Finding | What the branch does | Commits |
|---|---|---|
| The pull request's review: a typed-in dose's maximum counted a dose given in the day twice, or not at all. The ward chart chose which doses to add by the order's status, not as the safety check chooses the current medicines. A dose given on an order charted from a signed e-prescription, then stopped, was counted twice: 4500 mg of paracetamol instead of 3500 mg, which refused a dose the patient could have. The doses of an order left active past its end were counted nowhere | The ward chart sends every dose given in the 24 hours with the order and prescription line it was given under, and the check adds only those that no current medicine it counts already carries | `3922ee75` |
| CI on the pull request: a lab report kept under a VIP patient's merged duplicate, refused for ABDM export, was audited on the duplicate only, not on the restricted record kept, where its reviewers look | The refusal is audited under every patient of the merge chain it refuses | `2b5455f0` |

### Found by the signed release's rehearsal, and fixed

The branch was built as the release candidate, `1.0.0-rc.1`, and tested (*How it was checked*). The signing itself
needs Windows: CI rehearses it with a throwaway key (`Test-ReleaseSigning.ps1`), and the script, the workflow and the
server's checks of what it signs were read against each other. That found:

| Defect | What the branch does | Commits |
|---|---|---|
| A release candidate's own server refuses its HC360 Desktop package. The signing script named its minor version's first release as the oldest server a package works with, so `1.0.0-rc.1` needed server `1.0.0`, and HC360 puts a pre-release before its release. The release would have been signed and published, but its installer would have warned "The server does not offer this HC360 Desktop package to workstations", and no workstation would have been offered it | A pre-release of a minor version's first release needs its own version or later; every other release keeps X.Y.0. `main` made the same fix separately (`b6f46302`, gap 4 of [the signing plan](RELEASE-1.0.0-SIGNING-PLAN.md)); the merge with `main` keeps its script, and its cases in `Test-ReleaseSigning.ps1`, which CI runs in PowerShell 5.1 and 7. `SigningScriptTests` checks the rule with the server's own check | `40e0da24`; `b6f46302` on `main` |
| The desktop update tests made their packages for server `1.0.0`, so they fail on a release candidate's build | They make them for the server's own version | `0b4ee623` |
| SECURITY.md told whoever replaces the key to type it into the repository's Actions secrets, which a workflow run on any branch can read | It names the `release-signing` environment's secrets, as DEPLOYMENT.md does | `09277311` |
| The narcotic account's restricted-name test (`cc844404`) wrote morphine for 2019 in a store of its own, but the year's NDPS return counts every store's, and NdpsTests checks 2019's exactly. Whenever the new test ran first, NdpsTests found 5 more received and 1 more consumed; CI passed only by the order the tests ran | The new test uses 2018, and NdpsTests says that 2019 is its own. Both pass together | `45b521a3` |
| The peak mix's test ordered a walk-in lab test for any of the first 50 patients of the shared test database, dropping only VIPs. Recording a death keeps a record active, so the list shows deceased patients, and other tests mark some deceased; when the pick landed on one, the lab refused the order (422 `patient.inactive`), and the test failed a full run while passing alone. The load test picked its patients the same way, so a run on data with deaths in it counted those orders as failed requests | The test orders for a patient of its own, and the load test leaves deceased patients out. A new test marks a patient deceased and shows the order refused and the patient left out; it fails without the change | `037af0bd`, `e9748dd8` |

### Built: the department switches, phase 1

D, and MODULE-ROLLOUT-PLAN.md items 1 and 2 (`515b370a`, `b3f793ce`, `1171f46f`):

- **41 switches**, one for each department, with what each needs. Turning one on while something it needs is off is
  refused. So is turning one off while something that needs it is on. Both hold hospital-wide and at each branch. All
  are on by default except ABDM, so an upgrade turns nothing off.
- **Rollout profiles** for Theni's waves 0 to 7 (`deploy/rollout/nana-theni/`), the server's `features show`, `check`
  and `apply`, and the installer's `-RolloutProfile`.
- **An architecture test names every route group**: 32 are under a switch, 78 stay on, and 239 wait for their
  department's switch. The test lets that last number only go down.
- **Only dialysis and the blood bank are enforced.** Switched off, they answer 503 `feature.disabled`, and an EMR blood
  order makes no blood bank request. The other 36 switches change, and the change is audited, but their departments keep
  working. The Features screen says "Not enforced yet" beside them.
- **Not built:** items 3 to 6 of the plan. These are the screens, the background jobs, the other seams between
  departments, and a CI run for each profile.

### Reviewed: rosters, attendance and overtime

[CODE-REVIEW-2026-12-09-hr-time.md](../reviews/CODE-REVIEW-2026-12-09-hr-time.md) (`a135e4f9`) reviewed #451, #453 and
#455. It found nothing of medium or higher severity, and 4 low findings. 3 are fixed, each with a test:

- a separation dated ahead of the last working day took a doctor off duty at once (`c632cd25`);
- the full and final settlement took the last working day from the request (`b1357e22`);
- the leaving month's payroll and the settlement disagreed on overtime after the last working day (`a7fea415`).

rostering-2 is open: OPD duty is not kept per facility.

### Housekeeping

- **R6** (`d3994f11`, `299f41b9`): SECURITY.md names GHSA-c6wh-w8c3-cv3g with the other four. It says why they wait:
  the SBOM tool pins glob at exactly 13.0.6.
- **picomatch** (`ce1abc51`, `19b9457c`): GitHub withdrew GHSA-fc5q-39xc-vjpf on 18 November, so the exception is
  removed. `pnpm audit --audit-level low` found no known vulnerability on 9 December.
- **The outbox** (`2d36b122`): OUTBOX-IDEMPOTENCY-2026-11-25.md marks its three open rows fixed by #450, with the
  tests. Two things remain:
  - a handler that ignores cancellation for more than 2 minutes can run twice;
  - `outbox_sends` is never cleared.
- **The merge decisions sheet** (`9f20d9fa`): [MERGE-DECISIONS-2026-12-09.md](../reviews/MERGE-DECISIONS-2026-12-09.md)
  is generated from the source, for each module owner to tick and sign. It counts 170 columns (132 moved, 38 kept), not
  the 166 the fix reports gave.
- **The demo** (`bbf07043`, `6c339d27`, `11dc305c`, `f3f077d0`, `72aa9bd6`): recorded again on 9 December, from the
  branch. The story now registers a walk-in as one, closes a consultation without medicines with an outcome, and has
  the patient confirm their record in the portal. The walk opens a menu item with a count badge, and each role has 75
  minutes. 12 roles, 1,711 screens walked, no unrecorded calls, no browser errors and 30 of 30 guided places. A second
  build from the same recordings is the same 16 files, byte for byte.
  - **The screens the visual test could not compare on 4 December** were compared (`e5b37f17`). Every data artifact is
    gone, and nothing regressed. This morning's data shows their new parts only empty.
  - **It found three pharmacy reports that fail** whenever they have rows: Stock transaction, Stock update history and
    the Schedule H register (`7e19d3d7`, in the table above).

### How it was checked

On 9 December, on the branch, in a cloud container with PostgreSQL 16, and by CI on pull request #460.

- **Build.** The solution builds in Release with no warning, and the staff app and the portal build. The analytics
  module was built again after its last change (`7e19d3d7`, a comment), with no warning.
- **Unit tests.** Every unit-test project ran: 11,847 tests passed and 9 were skipped, in 24 projects. The 19 modules'
  projects passed in full (10,231 tests). 25 tests need Windows and failed here for that reason alone. 23 of them, in
  the setup tests, start `cmd.exe`, and 2, in the lab agent's, use DPAPI. The branch changes neither project. The
  desktop tests run only on Windows.
- **Architecture tests:** 226 of 226. They include the guard's test, which now reads the ids in a query string and
  what each approval changes, and the test that names every route group's switch.
- **Platform tests:** 2,407 passed, 3 skipped.
- **Integration tests:** 665 of 665, in one run on the branch's last build. They are the 136 classes the branch's
  changes touch: each class whose code a change reaches, and each test file the branch changes. The whole suite was not
  run. CI's Windows job runs it.
- **Web.** Format and types are clean, and lint has no error (7 warnings, as at `86afd995`). Every test passed: core
  185, ui 67, portal 373, staff 4,083. `pnpm audit --audit-level low` found nothing.
- **Formatting.** `dotnet format` finds nothing to change in the C# files the branch changes.
- **The demo.** `verify.mjs` walked the new recording on the built site: every role's screens, with no unrecorded call
  and no browser error, and every guided place. The visual test compared the screens of 4 December on it.
- **CI on the pull request**, at `2b5455f0`. CI run 48332319717 passed every job: the required *Server and desktop
  (.NET)* and *Web apps (TypeScript)*, the installer's job in PowerShell 5.1 and 7 (it applies each rollout profile, and
  rehearses the signing with a throwaway key), the accessibility job, the SBOMs and the patch windows. The install test
  (48332319638) and CodeQL (48332319539) passed. The release workflow's run for the pull request (48332319654), which
  builds, tests and packages as a tag's would but signs nothing, passed.
- **The release candidate.** A copy of the branch at `40e0da24`, with `<Version>` and `<InformationalVersion>` set to
  `1.0.0-rc.1`, built in Release with no warning, the Windows projects included. The server, the platform and HC360
  Desktop carry 1.0.0.0 as their assembly and file versions and `1.0.0-rc.1+40e0da24…` as their product version, so the
  server reports `1.0.0-rc.1`. Every test project that runs on Linux ran on it, 26 in all: 16,774 tests passed, 13 were
  skipped and 31 failed. 25 of the 31 need Windows, as above. The 19 modules' projects passed in full (10,233 tests).
  The integration suite ran in full: 2,291 tests passed, 1 was skipped and 6 failed:
  - 4 desktop update tests, which made their packages for server `1.0.0` (fixed in `0b4ee623`: all 5 then pass, at
    `1.0.0-rc.1` and at `1.0.0`);
  - the NDPS return's test, because a test this branch added wrote morphine in the same year (fixed in `45b521a3`);
  - the peak mix's test, which ordered for any of the first 50 patients and picked one another test had marked deceased
    (fixed in `037af0bd` and `e9748dd8`).

  After those fixes the integration suite ran in full again, on the branch at `e9748dd8`: 2,298 tests passed, 1 was
  skipped and none failed.
- **The merge with `main`**, on 11 December, at `88a3c1e0`: built in Release with no warning, the Windows projects
  included (56 projects). The load test's own tests (66) and the integration classes these commits change
  (`LoadTestTests`, `PeakMixTests`, `PharmacyRestrictedNameTests`, `NdpsTests`, `DesktopUpdateTests`: 20 tests) passed.
  The integration suite then ran in full on it: 2,303 tests passed, 1 was skipped and none failed.
- **Run on Windows since, by CI (12 December):** the check `40e0da24` adds to `SigningScriptTests`. HC360 Desktop's
  tests, `SigningScriptTests` among them, passed with none skipped (296) on #489 at `cefe9cd9` (run 48936675112) and
  on `main` at its merge, `2c6af228` (run #1777). `Test-ReleaseSigning.ps1` checks the same rule with `main`'s cases
  (`b6f46302`): CI ran it, in PowerShell 5.1 and 7, on #460 at `efdba15b`, and again in both those runs, and it passed
  each time.

### What it leaves open

- **For the hospital to decide, added:** 4 restricted-record cases, so 72 in all (SECURITY.md, Restricted records):
  - a patient's insurance policies list;
  - the exports of the pharmacy's three statutory registers, which name every patient in full for the drug inspector.
- **For the module owners to decide:**
  - **A round dose charted soon after an extra dose of the same order is not judged against it.** For example, a BD
    extra dose at 19:30 is followed by the 20:00 round dose. Either the round dose is judged against the extra doses, or
    an extra dose is judged against the next due round time.
  - **The "As directed" line the IP pharmacy charts** for a medicine it issues with no prescription has no limits, and
    is not judged.
  - **The department switches' choices**, each listed in the phase's commits and in `docs/modules/features.md`. For
    example, a unit being transfused still holds the discharge while the blood bank is off. Also, a blood order placed
    while it is off is never sent to the blood bank later.
- **Findings left, not fixed:**
  - rostering-2;
  - the approvals inbox shows each request's summary as written when it was asked for, even to an approver who may not
    open the record;
  - sensitive categories are not followed through a merge;
  - about 38 lists read the restriction directly and do not follow merges, the downtime sheet and the HAI device
    register among them;
  - break-the-glass on a record kept also opens a restricted duplicate merged into it;
  - a search by an insurance policy's number is out of the guard test's reach;
  - 36 departments' switches are not enforced, as above;
  - on the dispensing screen at 1366×768, the medicine's lines run under the column beside them, and its stock count is
    drawn over the strength and dose. It is in the published demo too (VISUAL-REGRESSION-2026-12-04.md, addendum).
- **Not done:**
  - R10: the code-scanning alerts could not be read, because the API refused this session.
  - Dependabot's #457 (the CodeQL action, 4.39.4 to 4.39.5) and #458 (Scalar, the Anthropic SDK and Firely). Both pass
    their checks and change no file the branch changes. They were merged on 11 December, before #460.

## What changed since 25 November

Written on 9 December 2026, from the review reports in `docs/reviews/`, the pull requests and GitHub's runs. This
update did not re-run the reviews or re-check their findings in the code. It reports what they say, and marks what it
could not check.

| | 25 November (`71468cc5`) | 9 December (`86afd995`) |
|---|---|---|
| CI on `main` at the candidate | Still running when written | Run #1656 passed all six jobs. Tests not counted |
| CodeQL on `main` at the candidate | Not read | Run #1583 passed. Its alerts could not be read (R10) |
| Daily security audit | #29, on `31eb025f` | #48, on `86afd995`, 8 December: passed |
| A hospital bundle of the candidate | None | Unsigned, from the release workflow started by hand (run 47964451319, 8 December): build, tests, packages and bundle passed. Signing and the release were skipped, as they are for any run but a tag's |
| The code review of 4 December | Not done | 3 high, 11 medium, 7 low: all fixed (#449, #450, #452) |
| The functional test of 4 December | Not done | 5 new defects: all fixed (#452) |
| Staff endpoints that address a patient's record with no restricted-record check | Not counted | None unreviewed. 68 left to the hospital, each named in SECURITY.md (#456) |
| Endpoints, tables, migrations, requirements | As in the update of 25 November | Not counted again |

### The reviews of 4 December

All three were made by Claude agents. No person took part.

- **The code review** ([CODE-REVIEW-2026-12-04.md](../reviews/CODE-REVIEW-2026-12-04.md)), at `6ecb348f`. Five risk
  areas: medication safety, diagnostics, finance, authorization and privacy, and platform and data integrity. A second
  reviewer tried to refute each finding. It refuted none, but lowered 8 severities. Each confirmed finding of medium or
  higher got a test that failed on the code. The 3 high findings:
  - **medication-safety-1.** The dose reader read "1,500 mg" as one tablet and "15 mg/kg" as 15 mg, so the
    maximum-dose check passed overdoses, children's included.
  - **medication-safety-4.** A dose typed onto the chart with no order, and a ward indent or issue with no
    prescription, reached the patient with no allergy or interaction check. Amoxicillin was charted for a patient with
    a recorded penicillin anaphylaxis.
  - **platform-integrity-1.** A patient merge left the emergency case, the MLC register, wound certificates and IDSP
    cases on the duplicate. A death in casualty left the record kept "alive" for bookings and dispensing.

  The 11 mediums covered PRN and interval doses, recalled batches on the MAR, early or backdated doses, restricted
  patients named in lab alerts and the recall trace, lab results changed without the restricted-record check, the delta
  check across a merge, a merge that failed on a dialysis clash, and a payroll race. The report gives each.
- **The functional test** ([FUNCTIONAL-E2E-2026-12-04.md](../reviews/FUNCTIONAL-E2E-2026-12-04.md)). The real staff app
  and portal ran in Chromium against the real server and PostgreSQL, with each member of staff signed in in their own
  role. 73 scenarios each ran twice, from an empty database: 57 passed both times and 16 failed both times. No scenario
  passed once and failed once.
  - **Both release-1 journeys of SRS §9 passed through the screens.** Some insurance steps were arranged through the
    API.
  - **5 new defects, all in the screens:**
    - N7, high: the police intimation for a medico-legal case could not be printed;
    - N5, medium: after booking and paying on the portal, the patient was shown nothing;
    - N1, N2 and N4, low.
  - **6 of the code review's defects reproduced through the screens**, and a seventh, diagnostics-03, through the API.
- **The visual regression test** ([VISUAL-REGRESSION-2026-12-04.md](../reviews/VISUAL-REGRESSION-2026-12-04.md)).
  4 regressions, 3 of them medium, each where text no longer fits and now wraps. 4 screens could not be compared,
  because the demo's recording is older than what they ask for. **This update found no record that the 4 regressions
  are fixed: to confirm.**

### The fixes

- **#449** (`6ecb348f`, 4 December): the MAR's batch check, the payroll month lock and the unmatched result's privacy,
  three P1 gaps left in the merged review fixes.
- **#450** (`6a3be080`, 5 December): every finding of the code review, each in a commit of its own. It also sends each
  patient message, in-app alert, report e-mail and WhatsApp STOP confirmation at most once when an outbox message is
  delivered again, and bounds the claim's idle time (`8b8f2d1f`, `1a464d47`, `00cd01dc`, `33b88624`). Those were the
  three items OUTBOX-IDEMPOTENCY-2026-11-25.md left open, and section 8 accepted. That report is not updated, and this
  update did not re-check them: **to confirm** before the risk is removed from section 8.
- **#452** (`9d62b9d6`, 5 December), [FIXES-2026-12-05.md](../reviews/FIXES-2026-12-05.md):
  - the functional test's 5 new defects;
  - stricter versions of four of #450's fixes:
    - a dose is read exactly or not at all, and a dose per kilogram is worked out from the patient's weight;
    - an interval order keeps its interval exactly, however it is written;
    - a culture finds a catheter moved by a merge;
    - the data summary counts what a merge keeps;
  - tests of whole classes: every document address the staff app prints, every dose the repository writes, every
    table a merge keeps, and every staff endpoint that addresses a patient's record.

  Each fix, reverted in its own build, failed its own tests. The journeys passed twice from an empty database.
- **The two decisions of 5 December** (SRS revision 2.5), which replace #450's rules:
  - **a medicine no doctor ordered is refused when the check blocks it.** No reason at the ward or the pharmacy lets it
    through; the doctor writes the order over the alert;
  - **a dose on the round is refused more than the ward's grace period before its time**: 30 minutes by default, 5 to
    240 as the hospital sets it (`inpatient.marGraceMinutes`). No dose of any medicine is dated before its order.

  Records the defects already left in a database are listed, not changed: each department puts them right from
  [FIXES-2026-12-05-queries.sql](../reviews/FIXES-2026-12-05-queries.sql) (section 7).
- **#454** (`86ebf7e3`, 6 December), [FIXES-2026-12-06.md](../reviews/FIXES-2026-12-06.md):
  - a row clicked just after typing in a list's search box was lost, on 72 pages;
  - the front office's and the pharmacist's home pages asked for figures the server refuses them;
  - main's eight task actions did not check restricted records;
  - the portal kept the bill or appointment being paid in the browser's storage (a CodeQL alert).
- **#456** (`86afd995`, 7 December), [FIXES-2026-12-06-guard.md](../reviews/FIXES-2026-12-06-guard.md). It reviewed,
  one at a time, the 280 endpoints the guard's test had accepted without review:
  - 82 now check, each with an integration test of the refusal, break-the-glass and the permission;
  - 6 pages show a restricted patient by the initials;
  - 11 were found not to address a record;
  - 113 need no check, each with its reason;
  - 68 are left to the hospital.

  The baseline is gone, and a new endpoint that addresses a record with no check fails the test. The roles that may
  neither open a restricted record nor break the glass lose these actions for a restricted patient (SECURITY.md,
  section 3, item 16). CI's test step now has 90 minutes, not 60, because the integration tests take 55: a change for
  the reviewer to keep or not.

### Merged alongside, and not reviewed

- **#447** (4 December): billing review fixes B-1 to B-17, from a billing review of its own.
- **#448** (4 December): 21 open pull requests merged together, with the fixes their combination needed.
- **#451** (5 December), SRS revision 2.3: document templates, WhatsApp Web, OneDrive backups, mandatory out-patient
  steps, rosters, 51 reports and task tracking.
- **#453** (6 December): attendance from the biometric terminals.
- **#455** (7 December): overtime and the full and final settlement.

The fixes of 5 and 6 December touched #451 where they met it. Otherwise these features are covered by CI only.

### What the fixes left open

From [FIXES-2026-12-05.md](../reviews/FIXES-2026-12-05.md), [FIXES-2026-12-06.md](../reviews/FIXES-2026-12-06.md) and
[FIXES-2026-12-06-guard.md](../reviews/FIXES-2026-12-06-guard.md), "Still open". Section 1.2 gives the wave each stops.
The branch of 9 December fixes the findings in the code and the residuals, except the merge decisions, which wait
for the module owners (*What the branch of 9 December changes*).

- **For the hospital to decide:**
  - the 68 restricted-record cases (SECURITY.md, Restricted records, "Left to the hospital");
  - records received through ABDM for a merged duplicate: they stay with the duplicate, and the record kept does not
    list them;
  - two payments started within the hour on one number, in two tabs or on two phones: the gateway's hosted page can
    return the first payment to the second one's page. The webhook still records each payment on its own bill.
- **Findings in the code:**
  - **A frequency written in words** ("twice a day") is never put on the ward round. No dose of such an order shows due
    or missed, and extra doses are its only path, with no limit.
  - **Two endpoints change a restricted record without the check that asking for the change has**: approving a lab
    report's correction, and approving a discharge. The guard's test does not follow changes applied through the
    approvals inbox (59 files).
  - **28 GETs read a patient's record named in the query string**, with no check. One of them, the list of a patient's
    insurance policies, shows the policies of a restricted patient to billing and the insurance desk.
  - **The ward round lists at most 200 patients**, admitted first, and says nothing of the rest: the newest admissions
    are left off.
  - **A transfer request's notification carries the UHID and the reason** to every ward in-charge, though the transfer
    list leaves the reason out for a restricted patient.
- **Residuals the fix reports list:**
  - medication-safety-3: an extra dose of a round-scheduled or "as directed" order is not limited;
  - medication-safety-4: an issue with no order has no maximum-dose check;
  - diagnostics-03: results of a duplicate merged into a VIP record stay open;
  - N4: a user whose only lab permission is `lab.qc.manage` sees the lab overview, and its live updates are refused;
  - the merge decisions in each module's `*PatientMergeMap.cs` (166 columns), for the module owners to confirm.
- **Before any move to .NET 11**, not for 1.0.0: 21 casts from double to decimal in product code would round
  differently. The product runs on .NET 10.

## What changed since 21 November

Written on 25 November 2026.

| | 18 November (`31eb025f`) | 25 November (`71468cc5`) |
|---|---|---|
| .NET tests on the candidate | 12,473: 12,463 passed, 10 skipped | Not counted. CI passed on each pull request's final head; the run on `main` at `71468cc5` had not finished |
| Endpoints, in route groups | 1,671 in 227 | 1,695 in 228 |
| Tables, in schemas | 441 in 23 | 444 in 23 |
| Database migrations | 149 | 171 |
| Requirements | 173 Done, 10 Blocked | The same |
| The review of 18 November | 3 blockers, 12 high, 14 medium, 3 low: all open | All fixed |
| The gap review of 21 November | Not done | 62 gaps in the code: 56 fixed, 2 no defect, 1 fixed in part with the rest accepted (outbox redelivery), 3 wait on the hospital |

The figures are counted with MODULE-ROLLOUT-PLAN.md's commands, at each commit.

**Before the gap review: the fixes of 19 November** (#381, merge `c1a27c00`).

- 12 of the 15 blockers and highs were fixed in full, each with a test:
  - M1 `127f3dc2`, M2 `0ca7089a`, M4 `f027e7cf`, M5 `57362cdb`;
  - L2 `46ddee04`, L3 `d137bbbe`;
  - P1 `4d433b9c`, P2 `912b0fc8`, P3 `af3b02d2` and `cf8a6074`;
  - B1 `2668bafe`, B2 `fc06680d`, B3 `950b1569`.
- M3 (`6bd828cc`), L1 (`61fc7e35`, `2697a1d1`) and B4 (`4326e4e4`) were fixed in part. The gap review listed what
  remained, and #385 and #387 fixed it.
- B5 was fixed in passing by `2668bafe`: debit notes are posted to the Tally day book.

**The gap review** (`09dcd4af`, 21 November, at `f26a6308`). Five reviewers read the code and tests of every area the
review of 18 November did not reach, and checked its fixes.

- It ranked 15 items P0, 32 P1 and 17 P2.
- Two of them are not code defects: the department switches (a separate project, below) and the stale TRACEABILITY.md
  (corrected with this update). That leaves 62 gaps in the code.

**The fixes, merged in pull requests #383 to #401.** Each came with tests. Dates are UTC.

| Pull request | Merged | Merge commit | What it fixed |
|---|---|---|---|
| #383 | 21 November | `0f186161` | The .NET 11 build: a release refuses any package (server, Desktop, its updater, lab agent) whose runtime is older than its ASP.NET Core packages (P0 2) |
| #384 | 21 November | `3e9f6bd2` | Surgery needs recorded procedure and anaesthesia consent; a first blood group is confirmed on a second sample; a restraint follows the patient across transfer and discharge (P0 6, 7, 8) |
| #385 | 21 November | `15d806c9` | Cold-chain stock quarantined on an excursion; a second backup copy is a go-live gate; an ER death or abscondence closes only on what the ward demands; a lapsed TNMC or TNNMC registration blocks prescribing and rostering; results on tubes numbered before the check digit are never auto-validated (P0 1, 3, 4, 5, 14) |
| #386 | 22 November | `08ed2137` | Telehealth guests are admitted one by one, by name; AI text reaches a cloud model only under the agreement, never for VIP or sensitive patients (P0 12, 13) |
| #387 | 22 November | `50da379b` | CSSD loads released and recalled by each sterilizer's biological indicators; restricted antibiotics on ward orders go through stewardship (M3); a late return of an interim-billed item is credited to whoever paid (B4) (P0 9, 10, 11) |
| #388 | 22 November | `5ac34c6e` | M7, M8, M10, P4, P5; no double check-in; the duplicate override audited; a doctor's stranded patients told; a goods receipt above its order's rate held for a second person; concurrent stock issues tested |
| #389 | 22 November | `970c544b` | L4, L5, L6, L7 and P6 |
| #390 | 24 November | `f54ebb23` | M6, M9; the cross-match window runs from the sample's draw; a transfusion reaction stops the transfusion and holds its donation; dialysis serology from results only; OT counts; MEWS in pregnancy and PEWS behind a switch; discharge holds on escalations and pending results |
| #399 | 24 November | `3037d9f5` | B6 (canteen sales in GSTR-1 and GSTR-3B); mortuary release; the 48-hour waste alert; an incident closed only on verified CAPA; PF and ESI rates and the minimum wage; RPM alerts escalated; SMART tokens re-checked |
| #401 | 25 November | `71468cc5` | The P2 items: dates and ages on IST dates; NEWS2 reminders; a limit on a portal account's bookings; recording consent; job heartbeats; outbox redelivery ([OUTBOX-IDEMPOTENCY-2026-11-25.md](../reviews/OUTBOX-IDEMPOTENCY-2026-11-25.md)); attendance terminals; Expiry adjustments; incident reviewers; at most ten sign-in codes a day to one number. Portal feedback and the income-tax rates were checked and found right, with a test |

**What is still open.**

- **The hospital's decisions** (section 1.2):
  - whether one user may confirm every role's part of the WHO surgical checklist;
  - whether clinical roles must use MFA;
  - Theni municipality's Professional Tax slabs. The seed uses ₹430 for ₹30,001 to ₹45,000, and Greater Chennai's
    sources differ (₹425 or ₹430).
- **The department switches** (MODULE-ROLLOUT-PLAN.md, items 1 to 6). A separate project, needed before wave 3.
- **Follow-ups the fixes recorded:**
  - an outbox message delivered again can send the same SMS, WhatsApp message or e-mail, or show the same in-app alert,
    twice. Low harm, and documented in OUTBOX-IDEMPOTENCY-2026-11-25.md (section 8);
  - PEWS is off (`clinical.pews.enabled`) until its respiration and heart-rate bands are transcribed from the NHS
    England 2023 charts and signed off by the hospital's paediatricians;
  - the admission sent by the client (M9) is not yet checked on coding, medical-record, and birth and death register
    entries;
  - FHIR reads and delta checks do not yet read across a merge (P6).
- **Waiting on outside parties**, unchanged: ABDM credentials, an IRP or GSP sandbox, the WHO ICD-API and the licensed
  ICD-10 file, UIDAI onboarding, the ASVS sign-off, the translation review, load timings on the hospital's machine, the
  release signing key (R2), and the hospital's open Tally and laboratory questions.

## What changed since 16 November

| | 16 November (`31cae7c0`) | 18 November (`31eb025f`) |
|---|---|---|
| .NET tests on the candidate | 12,164: 12,154 passed, 10 skipped | 12,473: 12,463 passed, 10 skipped |
| Endpoints, in route groups | 1,671 in 227 | The same |
| Tables, in schemas | 441 in 23 | The same |
| Database migrations | 149 | The same: none since 14 November |
| Requirements | 173 Done, 10 Blocked | The same |
| The code reviewed for harm | Not done | Medication, laboratory, identity and access, billing: 3 blockers, 12 high, 14 medium |

Merged since, in pull requests #363 to #379:

- **The hospital's answers.**
  - The Tally day book follows the accountant's answers (#376).
  - The laboratory follows the lab's answers (#377): 10-digit tube numbers, the Yumizen H500's parameters, calculated
    results, the blood gas, and ↑ and ↓ beside the flags.
  - What is still open is in the two answers documents.
- **Version updates** (#363, #364, #366, #375): GitHub Actions; six npm packages; 22 NuGet packages, among them
  EF Core and ASP.NET Core 10.0.15, Quartz 4.7.2 and WebView2; and jsdom 31.
  - The report of 16 November advised leaving version updates until after 1.0.0. These stay within .NET 10, and CI
    passed on each.
  - The .NET 11 updates (#362, #367 to #370) were merged on 19 November, after this report's candidate. CI passed on
    the result (`f26a6308`): SDK 11.0.100 builds HC360 for .NET 10 and its packages still carry runtime 10.0.15. The
    release now refuses a package that carries an older runtime than its ASP.NET Core packages
    (`tools/release/Test-BundledRuntime.ps1`).
- **An advisory accepted** (#379): GHSA-fc5q-39xc-vjpf, a ReDoS in picomatch 4.0.7. Only build and test tools use
  picomatch, and no fixed version exists. It is accepted in `src/web/pnpm-workspace.yaml` until 2 December (section 8).
- **This report** (#374).

## Where the blockers stand

As of 9 December, at `86afd995`. The update of 25 November, at `71468cc5`, is kept in the rows it does not change.
A row that names the branch of 9 December says what that branch changes. It is on `main`: #460 merged it on
11 December, and #489 its last commits on 12 December.

| # | State | Shown by | Still needed |
|---|---|---|---|
| C | **Closed.** The 3 blockers and 12 high-severity defects of 18 November are fixed, each with a test, and so are the mediums and lows | Section 1.1's *Fixed in* column; #381, #385, #387, #388, #389, #390 and #401 | — |
| G | **Open, on the hospital's decisions.** The gap review of 21 November: 56 fixed, 2 no defect, 1 fixed in part (outbox redelivery, whose rest #450 fixes, as the branch of 9 December confirmed in the outbox report: section 8), 3 waiting on the hospital | GAP-REVIEW-2026-11-21.md; *What changed since 21 November*; #383 to #401 | The hospital decides the WHO checklist's roles, MFA for clinical roles, and Theni's Professional Tax slabs (section 1.2) |
| N (new) | **Fixed in the code, not reviewed by a person.** The reviews of 4 December: the code review's 3 high, 11 medium and 7 low, and the functional test's 5 new defects | *What changed since 25 November*; #449, #450, #452, #454, #456 | A person reviews the fixes of 4 to 6 December, and the engineering lead signs each wave's findings (section 7) |
| H (new) | **Open, on the hospital's decisions.** 68 restricted-record cases; records received through ABDM for a merged duplicate; the portal's return from two payments started close together | FIXES-2026-12-06-guard.md, "Left to the hospital"; FIXES-2026-12-06.md, "Still open" | The hospital decides each, before the wave it touches (section 1.2) |
| F (new) | **Fixed on `main` since #460 (11 December), not reviewed by a person.** Findings the fixes left: frequencies written in words never reach the ward round; two approvals change a restricted record without the check; 28 GETs read a record named in the query string with no check; the ward round's silent limit of 200; a transfer request's notification names a restricted patient with the reason. One of the 28, the insurance policy list, is left to the hospital instead, with the pharmacy's three register exports | *What changed since 25 November*, "What the fixes left open"; *What the branch of 9 December changes* | A person reviews #460 and #489 (section 7). The findings the branch leaves are listed there |
| D | **Open; the first phase is on `main` since #460 (11 December).** At `86afd995` the feature catalogue (`FeatureCatalog.cs`) still holds only the portal, telehealth and ABDM. The branch adds a switch for each department, 41 in all, and enforces dialysis's and the blood bank's. 239 route groups still wait for their department's switch | MODULE-ROLLOUT-PLAN.md, items 1 to 6; GAP-REVIEW-2026-11-28.md, P0 #15; *What the branch of 9 December changes* | The other departments' switches enforced, with the screens, the background jobs and the seams (items 2 to 6), before wave 3. Until then, roles keep the other departments closed (section 5) |
| R2 | **Open.** `ReleaseKeys.Trusted` is still empty. Read on 9 December, and again on 12 December: there is no tag and no release; the repository's one ruleset (24160288) guards `main`, so nothing yet keeps the `v*.*.*` tags to the release managers (DEPLOYMENT.md, step 6); whether the `release-signing` environment exists could not be read (HTTP 403). A tag would stop at the signing job. The release workflow itself works: run 47964451319 built an unsigned bundle of `86afd995` on 8 December, and run #72 (48977032446) one of `a91b0eaf` on 12 December, after signing HC360 Desktop's package with a throwaway key and checking it. The branch of 9 December fixes a defect that would have kept a release candidate's HC360 Desktop package off its own server (`40e0da24`, on `main` since #489) | `src/shared/HyFib.HealthCare360.WindowsInterop/Updates/ReleaseKeys.cs`; Actions › Release; Settings › Rules › Rulesets | A repository administrator sets up the `release-signing` environment and the tag ruleset (DEPLOYMENT.md, section 1, "The release signing environment", steps 1 to 4, 6 and 7). Then **HyFib makes the key pair** on a computer it controls (`Sign-HC360Release.ps1 -NewKey`), which stores the private key as the environment's secret, keeps a copy offline, and prints the public key, which is merged into `ReleaseKeys.cs` (SECURITY.md, *Release signing key*). The first version each workstation installs must already trust it |
| R6 | **Closed again on #490.** Dependabot's alerts were read on 12 December: 8 open, all medium, all in `.github/sbom/package-lock.json`, the SBOM tool that runs inside the release build. Nothing that ships contains them, and moderate ones wait for the tool's next update by rule (SECURITY.md, "Tools that do not ship"). Five are through `glob` and `minimatch`: the branch of 9 December named the last of them, GHSA-c6wh-w8c3-cv3g (`d3994f11`, `299f41b9`). Three came on 10 December, through `css-what` 6.2.2, which the tool reaches through cheerio, and that section did not name them. **#490 names them**, and why they wait: the release build never runs the part of the tool that uses `css-what`, and the fix, `css-what` 8.1.0, is in no release of cheerio-select yet. **Renumbered later on 12 December, not fixed:** #493 moved the SBOM tool to `tools/sbom` (`a99e39fe`), so GitHub marked these eight alerts fixed and opened the same advisories again, as #53 to #60. cdxgen 12.9.3 (#500) still locks glob 13.0.6, minimatch 10.2.6 and css-what 6.2.2, and all eight are open | Dependabot alerts #53 to #60 (#35 to #37 and #48 to #52 before the move); SECURITY.md, "Tools that do not ship"; *Appendix: sources*, 12 December | — |
| R10 | **To confirm, in part.** Since 11 December code scanning is the advanced setup only: CodeQL default setup reads `not-configured`, and the organisation's *GitHub recommended* configuration, which had turned it on, is no longer attached. From 16 October (#74) GitHub had refused every upload of the CodeQL workflow, so code scanning held only default setup's results, without the workflow's `security-extended` queries, its path filter or the suppressions in the source. It takes them now: run #1661 on `964ebd04` uploaded all four languages, and on #480 and #485, pushed since, no default setup job ran and the check named *CodeQL* passed. The alerts are still refused to this reader, so whether 23 and 24 are closed is not known | CodeQL runs #1655 (before) and #1661 (after), both on `964ebd04`; *Appendix: sources*, 11 and 12 December | Someone allowed to manage security alerts reads the open alerts. They dismiss 23 and 24 if still open, and, with SECURITY.md's reasons, the medium alerts its table rules false positives, which now reach code scanning: all 13 on run #1661. The 13th, `js/file-access-to-http` in `src/web/e2e/lib/stack.mjs`, the end-to-end stack's health check, was ruled on 12 December: the file data is the test instance's own record, and only its `localhost` address reaches the request, as the URL |
| S1 | Unchanged. The programs are not signed (Authenticode) | — | Send the checksums by a second channel with each release; a code-signing certificate later |

R1, R3 to R5 and R7 to R9 were closed before 16 November, and stay closed. The report of 16 November gives each.

## 1. The answer in one page

**Can HC360 be used in production? Not yet.** _9 December:_ the reviews of 4 December found 3 more high defects in
medication safety and the patient merge, and 5 in the screens. Each is fixed on `main` at `86afd995`, but no person has
reviewed those fixes, the hospital owes six decisions, and the fixes left five findings open (section 1.2). The signing
key still does not exist. The rest of this section is as written on 25 November.

On 18 November an independent review of `31eb025f` found defects that
would harm patients, money or privacy in normal use. On 21 November a second review, of the areas the first did not
reach, found 62 more gaps. By 25 November every one of those defects is fixed at `71468cc5`, except three that wait on
the hospital's decision. Still, no release can be made until the signing key exists, and none of the hospital's gates
is evidenced yet.

**What the evidence shows is sound.** As found on 18 November, at `31eb025f`. These were not checked again on
25 November; CI passed on the final head of each pull request since.

- **CI run #1215 passed all six jobs.** 12,473 tests ran against a real PostgreSQL, with none failing. Both release-1
  journeys of SRS §9 pass. So do the watchdog, the certificate probe, the warm standby and the desktop updater checks.
- **Static analysis.** No high or critical CodeQL finding is open. The 13 medium ones are ruled false positives in
  SECURITY.md. The package audits find nothing in what ships.
- **The scans** (section 3.4):
  - no money held in floating point;
  - no SQL built from input;
  - no unfinished-code markers (TODO, FIXME, `NotImplementedException`) in what ships;
  - every swallowed exception is narrow and counted;
  - business dates are in IST throughout, with three small exceptions.
- **The reviewers checked the controls that matter most against the code.**
  - **Pharmacy and stores:**
    - stock cannot go negative;
    - expired, blocked and recalled batches are never dispensed;
    - Schedule H, H1, X and NDPS sales need a prescription and the buyer's identity;
    - the drug registers are append-only;
    - every unsafe request carries an idempotency key, so a retry is not applied twice.
  - **Laboratory:**
    - auto-validation holds back critical, abnormal, calculated and delta-failed results;
    - a critical value needs a documented read-back call before verification;
    - verified results are never overwritten by an analyser.
  - **Access:**
    - tokens are signed with ES256 only;
    - an ended session is refused on its next request;
    - the portal's one-time codes are limited and single-use;
    - every portal endpoint checks the patient's scope.
  - **Billing:**
    - every bill balances to the paisa, and so does its Tally voucher;
    - a refund is bounded by what was paid, and a second person approves it;
    - card and UPI payments are recorded once;
    - two concurrent edits of a bill conflict rather than both apply.
- **Mutation testing** (section 3.5). Of 137 faults seeded one at a time into six safety rules, the tests caught 88
  (64%).
  - They caught every fault in the rule that decides what laboratory results are released without a person (14 of
    14), and in the money rounding and the GST split (5 of 5).
  - The faults they missed are at boundaries and in rarer paths. Section 3.5 lists them, with the tests to add.

**What stops it.**

- The signing key (R2).
- The hospital's gates and sign-offs (section 7), none of which is evidenced yet.
- For the waves they touch: the hospital's three decisions (wave 3, 5 and 6) and the department switches (before
  wave 3). Section 1.2 gives each.

The 15 defects of section 1.1 no longer stop it: each is fixed with a test.

**Recommendation**

1. **HyFib's own steps:** make the signing key (R2), read Dependabot's alerts (R6), and have the two CodeQL alerts
   dismissed (R10).
2. **Make a release candidate.** Tag `v1.0.0-rc.1` on a commit of `main` whose own CI run on `main` passed, that holds
   the branch of 9 December (#460 and #489: every commit of `main` from `2c6af228` on), the release key and the version
   `1.0.0-rc.1` ([the signing plan](RELEASE-1.0.0-SIGNING-PLAN.md), step 4), once a person has reviewed the fixes of 4
   to 6 December and that branch. A pull request that sets the key or the version does not start the release workflow:
   it starts by itself for a pull request only when the workflow, the publish script or the release tools change. Run it
   by hand on the branch that holds both, before that branch is merged (Actions › Release › Run workflow). It builds and
   tests the candidate as the tag's run will, rehearses its signing with a throwaway key, and makes an unsigned bundle.
   Run by hand on `main` at `a91b0eaf` on 12 December (run #72), it passed: the first release build with #489, SDK
   11.0.101 (#498), Serilog.Sinks.File 8.0.0 (#505) and Dependabot's 23 NuGet updates (#504). Until the key exists, the
   unsigned bundle of `a91b0eaf` (run 48977032446, kept until 26 December), or a newer run's, serves the test server of
   the go-live checklist's phases D and E, in place of the bundle of `86afd995` (run 47964451319). Install it on the
   Theni machine for wave 0, with no patient data: the preflight, the second backup copy, the load test and the restore
   drill.
3. **Go live with wave 1** once the hospital's gates in section 7 are signed. Wave 1 needs no open finding closed.
4. **Before each later wave:** settle what section 1.2's last column names for it, add the tests section 3.5 names for
   the rules that wave uses, and have its staff accept its journeys.

### 1.1 What the code review found

**How it was done.**
- Four reviewers each read one area's code and tests at `31eb025f`. They looked for defects with a concrete path to
  harm, and recorded what they found sound.
- Every blocker and high finding below was then traced again in the code by the author of this report.
- The medium findings are as the reviewers reported them.

**Where they stand on 25 November.** Every finding below is fixed, each with a test. The tables give the commit of each
blocker and high fix, and the lists the pull request of each medium and low one. The gap review of 21 November checked
the fixes of 19 November against the code and found three only partly done (M3, L1, B4); #385 and #387 finished them.

**Severity.**
- *Blocker*: likely in normal use to harm a patient, put a result on the wrong patient, corrupt a statutory record, or
  show a restricted patient's record to staff not entitled to it.
- *High*: real harm under specific but plausible conditions, or a statutory failure.

**Blockers**

| # | Area | What happens | Where | Stops | Fixed in |
|---|---|---|---|---|---|
| M1 | Medication | The medication chart (MAR) schedules only 24 hours of an order's doses each time the pharmacy issues it. The in-patient issue proposes the whole course, for example 10 vials for 5 days. From the second day the order is active but has no doses: nothing shows as due or overdue, and no missed dose is recorded. Doses come back only if a nurse presses *Schedule next 24 hours* on each order, each day | `Modules.Inpatient/Services/MarService.cs:53, 77–92, 666–681`; the quantity the issue proposes, `src/web/apps/staff/src/routes/_app/pharmacy/queue/$entryId.tsx:339` | Wave 5 | `127f3dc2` (#381) |
| L1 | Laboratory | A mistyped tube number puts a whole analyser run on another patient's tube. Theni uses no barcodes: the technician types the 10-digit number on the H500 and the C150. The numbers are sequential, with no check digit, so one wrong or swapped digit usually names a real tube drawn minutes before or after. The host query then sends that patient's order, the analyser echoes their UHID, and the patient check passes. Where the test and the analyser allow auto-validation, the results can be verified without a person seeing them | `Modules.Diagnostics/DiagnosticsNumberSeries.cs:22–28`; `Services/InstrumentResultSink.cs:105–143, 238–258, 592–602` | Wave 4 | `61fc7e35`, `2697a1d1` (#381); tubes numbered before the check digit, `a5225a2e` (#385) |
| P1 | Privacy | The visit list and its search, a visit's details, a patient's visit history and payer, and the OPD queue show restricted (VIP) patients' full names, with no masking and no access log. The queue and a visit's details also show complaints. This reaches 22 of the 24 roles that read visits: all but the two that may open restricted records. SECURITY.md promises that "lists don't name them", and patient search and the doctor's worklist do mask them | `Modules.Patients/Features/Visits/VisitEndpoints.cs:13–25, 60–125, 140–181`; `Features/Queue/QueueEndpoints.cs:56, 92–106` | Wave 2 | `4d433b9c` (#381) |

**High**

| # | Area | What happens | Where | Stops | Fixed in |
|---|---|---|---|---|---|
| M2 | Medication | When an order is stopped, an overdue dose of it stays due. It shows as an ordinary overdue dose, and it is accepted as given after the stop. Only doses scheduled from the stop on are cancelled, and the check before a dose never looks at the order's status | `MarService.cs:404–411, 966–973`; `Modules.Inpatient/Domain/Medication.cs:152–167` | Wave 5 | `0ca7089a` (#381) |
| M3 | Medication | Ward medication orders (the doctor's own, verbal or telephone) get no allergy, interaction, dose or antimicrobial check. Later e-prescriptions do not see them as current medicines either | `MarService.cs:122–217`; `Modules.Clinical/Services/PrescriptionSafetyService.cs:41–56` | Wave 5 | `6bd828cc` (#381); the stewardship check, `a03837a0` (#387) |
| M4 | Medication | A pharmacy sale entered from paper after a downtime writes its controlled-drug register line at the paper's time, but with the stock balance at the time it is entered. From then on, the H1, X and NDPS running balances, Form 3H and the narcotic count are wrong. The register is append-only, so the line cannot be corrected | `Modules.Pharmacy/Services/DispensingService.cs:443–444, 486`; `ControlledDrugRegisterService.cs:53, 64`; `NdpsService.cs:252–262` | **Wave 1** | `f027e7cf` (#381) |
| M5 | Medication | Every issue against a ward indent, and every direct issue, charts a new "As directed" order with a dose due at once, even when the drug is already on the chart. The ward's due list does not show the note to confirm it with the doctor | `MarService.cs:684–711`; `Modules.Pharmacy/Services/InpatientPharmacyService.cs:336–343` | Wave 5 | `57362cdb` (#381) |
| L2 | Laboratory | A critical value phoned to the ward before verification can be changed, then verified on the old call: the check asks only whether the result was ever called. If the new value is not critical, the ward is never told that the value it was given was wrong | `Modules.Diagnostics/Services/LabResultService.cs:183–190` | Wave 4 | `46ddee04` (#381) |
| L3 | Laboratory | An amended report is never sent to the patient. For walk-in and outside-referral orders, no one is told at all. The patient's "report ready" message is sent only at first release, and the doctor's notice needs a doctor named on the order | `Services/LabReportService.cs:305–335, 354, 412–418` | Wave 4 | `d137bbbe` (#381) |
| P2 | Privacy | Merging a VIP's duplicate into an unrestricted record lifts the restriction without the restriction-lift approval. The merge carries the sensitive categories, ABHA and Aadhaar over, but not the VIP flag, and nothing refuses to merge a restricted record | `Modules.Patients/Services/PatientRegistrationService.cs:425–447, 536–571` | Wave 2 | `912b0fc8` (#381) |
| P3 | Access | Taking a facility away from a user leaves their open sessions working in it for up to 12 hours. Only deactivating a user ends their sessions, and a refresh issues the same facility again. At a hospital with one facility the usual step is deactivation, which does end sessions, so the risk at Theni is lower | `Platform/Identity/AccessAdminEndpoints.cs:494–501, 532–537`; `AuthService.cs:777–875`; `PlatformServiceCollectionExtensions.cs:213–229` | Wave 1, as it touches every wave | `af3b02d2`, `cf8a6074` (#381) |
| B1 | Billing | A bill cancelled after a credit note, a write-off, or a rejected claim's deduction is reversed again in full. Tally's ledgers end up wrong. GSTR-1 drops the invoice but still counts its credit notes, so it under-reports the GST | `Modules.Billing/Services/BillService.cs:421–457`; `TallyService.cs:164–179`; `GstReturnService.cs:144–167` | Wave 2 | `2668bafe` (#381) |
| B2 | GST | A bill's place of supply follows the payer's GSTIN state. So taxable lines billed to a payer registered in another state carry IGST: room rent above ₹5,000 a day, for example. IGST Act s.12(4) puts health services where they are performed, so the tax is CGST and SGST of Tamil Nadu | `Services/BillPlaceOfSupply.cs`; `Domain/Bills.cs:300–315` | Wave 2, the first that bills payers | `fc06680d` (#381) |
| B3 | Accounts | Paper bills, receipts from the manual book and paper pharmacy sales entered after their day went to Tally never reach Tally. They are dated by the paper, and nothing sends the day again | `BillService.cs:387`; `ReceiptService.cs:80–107`; `DispensingService.cs:486`; `TallyJobs.cs:144–169` | Wave 1 if it uses Tally; wave 2 | `950b1569` (#381) |
| B4 | Billing | A ward return after an insured or package stay's final bill becomes a supplementary bill on self-pay terms, with a negative amount. That amount is refundable to the patient, though the insurer or the package paid for the medicine. The refund still needs a second person's approval | `Services/IpBillingService.cs:554–569`; `Modules.Pharmacy/Services/InpatientPharmacyService.cs:640–656` | Wave 5 | `4326e4e4` (#381); interim bills, `17e3b3eb` (#387) |

**Medium, as the reviewers reported them**

- **Medication:**
  - **M6.** An in-patient e-prescription line typed in, not picked from the drug master, is charted as neither
    high-alert nor controlled unless "Controlled" is ticked, so its doses need no witness. *Fixed in #390
    (`01852e4a`): it is charted high-alert, so its doses need a witness.*
  - **M7.** Refills approved by a pharmacist, and counter sales to a registered patient, get no allergy or interaction
    check. *Fixed in #388 (`8cb823b8`).*
  - **M8.** The substitution rule ignores dosage form and release: a tablet for an injection, or a plain tablet for a
    modified-release one. *Fixed in #388 (`8cb823b8`).*
  - **M9.** The admission named by the client is not checked against the patient on prescriptions, indents and direct
    issues. *Fixed in #390 (`01852e4a`, `c92f9b1c`) for the pharmacy and Clinical's orders, in-patient prescriptions
    and encounters. Coding, medical-record, and birth and death register entries are not checked yet.*
  - **M10.** The NDPS accounts and the shift count recognise an essential narcotic only by the item's optional generic
    name. Wave 1's item master must give it on every narcotic. *Fixed in #388 (`8cb823b8`): the accounts go by the
    item's classification (controlled, NDPS, or Schedule X), and by the generic name only for an essential narcotic
    kept on another schedule.*
- **Laboratory:**
  - **L4.** Results of orders registered at the lab counter never reach the ordering doctor's review list. *Fixed in
    #389 (`ab88467d`).*
  - **L5.** Verification is not tied to the value the pathologist reviewed, and "verify normal results only" is
    enforced only in the browser. *Fixed in #389 (`ad4aaee4`).*
  - **L6.** A sample that fails partway through an analyser message can be half saved by the next sample's save.
    *Fixed in #389 (`f9d61db7`).*
  - **L7.** The first amended copy of a report prints without its revision number. *Fixed in #389 (`ab88467d`).*
- **Privacy:**
  - **P4.** A patient's documents list applies the VIP rule but not the sensitive-category rule. *Fixed in #388
    (`01c13f1e`).*
  - **P5.** VIP names are not masked in the visitor-pass list or the privacy-request register. *Fixed in #388
    (`01c13f1e`).*
  - **P6.** A merge leaves the duplicate's laboratory and imaging records under the duplicate, by design. So the
    surviving record's lab history, its portal and its DPDP summary miss them. *Fixed in #389 (`8503cf33`): the record
    kept shows them, to those who may open the duplicate. FHIR reads and delta checks do not read across a merge yet.*
- **Billing:**
  - **B5.** Debit notes are never posted to Tally, though GSTR-1 and the IRP get them. *Fixed in #381 (`2668bafe`).*
  - **B6.** The canteen's taxable sales are not in HC360's GSTR-1, GSTR-3B or their JSON. *Fixed in #399
    (`c5c68dcd`).*

**Low, from the scans** (section 3.4):

- The age at death in the mortuary register and the age on a medico-legal document are worked out from UTC dates. The
  medico-legal age also divides days by 365.2425. Either can be a year short around a birthday, for an event between
  midnight and 05:30 IST.
- ABDM's consent records give the date their data is erased as a UTC date (`AbdmConsentRequestService.cs:214`).

*All three fixed in #401 (`36bff0bb`, `a542ff90`): the ages are counted in completed years on the IST date, and the
erase date is the end of the IST day.*

### 1.2 Which wave each finding stops

Waves as in [MODULE-ROLLOUT-PLAN.md](MODULE-ROLLOUT-PLAN.md). Updated on 25 November, at `71468cc5`.

- **Every finding a wave touches is fixed, or decided, before the wave goes live.** No wave is accepted with a blocker,
  a high or a P0 open, and none is in the accepted risks (section 8).
- **A decision the hospital owes** is made before the wave it touches, and written down by whoever section 7 names.
- **A medium or P1 finding** that is ever found open again is fixed before its wave, or the wave's department in-charge
  signs a written procedure for it. Today none is open.

The gap review's own findings are named here as it named them. Their pull requests are in *What changed since
21 November*.

| Wave | Goes live | Fixed: the review of 18 November | Fixed: the gap review of 21 November | Still open before it goes live |
|---|---|---|---|---|
| 0 Foundation | Install, preflight, load test, restore drill; no patient data | — | The .NET 11 build's runtime check (#383); a second backup copy as a go-live gate (#385); background jobs that stop are warned of on System health (#401) | R2, for the tag. The second backup copy set up (section 7) |
| 1 Pharmacy and stores | Stores, pharmacy | M4, P3, B3; M7, M8, M10 | Cold-chain quarantine (#385); the goods receipt's rate, and concurrent stock issues tested (#388); Expiry adjustments only on expired batches (#401) | None in the code. The item master classifies every narcotic and psychotropic (section 5) |
| 2 Front office and OP billing | Front office, appointments, billing, doctor fees | P1, P2, B1, B2, B3; B5, P4, P5 | No double check-in, the duplicate override audited, a doctor's leave told to the stranded patients (#388) | None |
| 3 Doctors | EMR and e-prescribing, emergency | M8 (e-prescriptions dispensed) | An ER death or abscondence, a lapsed council registration (#385); the medico-legal age (#401) | **The department switches** (D). **MFA for clinical roles**: the hospital's decision |
| 4 Diagnostics | Laboratory, radiology, cardiology | L1, L2, L3; L4 to L7, P6 | L1's tubes numbered before the check digit (#385) | None |
| 5 In-patient | Wards and nursing, insurance, theatre | M1, M2, M3, M5, B4; M6, M9 | OT consent, the two-sample rule, restraints (#384); CSSD, M3's stewardship check, B4's interim bills (#387); the cross-match window, transfusion reactions, dialysis serology, OT counts, early warning in pregnancy and childhood, discharge holds (#390); NEWS2 reminders after a move (#401) | **One user confirming every role's part of the WHO checklist**: the hospital's decision. PEWS stays off until its bands are transcribed and signed off |
| 6 Back office | HR, support services, quality, MRD | B6 (the canteen) | B6, the mortuary's release, the 48-hour waste alert, incidents and CAPA, PF, ESI and the minimum wage (#399); attendance terminals, incident reviewers, the age at death (#401); the income-tax rates checked (#401) | **Theni's Professional Tax slabs**: the hospital confirms them |
| 7 Outside and insights | Portal, video, ABDM, MIS | — | Telehealth guests, and AI text, which also matters whenever AI is switched on (#386); RPM escalation and paging, SMART tokens (#399); the portal's booking limit, recording consent, ABDM's erase date and transfer, sign-in codes, outbox redelivery (#401); portal feedback checked (#401) | Duplicate SMS, WhatsApp, e-mail and in-app alerts on redelivery (accepted, section 8). ABDM's credentials |

**Updated on 9 December, at `86afd995`.** The table above is as of 25 November. Since then, the reviews of
4 December and their fixes add what follows. A wave is not accepted with any of it open, except as section 7 says.

| Wave | Fixed since 25 November (#449 to #456) | Still open before it goes live, added on 9 December |
|---|---|---|
| 0 Foundation | — | R2. A person's review of the fixes of 4 to 6 December, for the waves going live. R6's fifth advisory named, and, added on 12 December, its three `css-what` advisories (#490) |
| 1 Pharmacy and stores | medication-safety-4 (no medicine reaches a patient over a blocking alert without a doctor's order); the recall trace masks restricted patients (authz-privacy-01); the pharmacy's 5 actions on a restricted record check (#456) | medication-safety-4's residual: an issue with no order has no maximum-dose check. Records the old build left (FIXES-2026-12-05-queries.sql) listed and put right, if the database was used before |
| 2 Front office and OP billing | N1 (check-in after a desk booking), the home page's figures, the list-search race (#454) | **The hospital decides** the front office's 6 cases (check-in, cancel and complete, admitting, reserving a bed, a visitor's pass), the OPD queue's 6 and billing's 3 (FIXES-2026-12-06-guard.md, "Left to the hospital") |
| 3 Doctors | medication-safety-1 (doses read exactly, per kilogram from the weight), -2 (SOS limits), N2 (the first safety check), N7 (the police intimation prints); platform-integrity-1 (the ER case, MLC and death follow a merge) | The department switches (D) and MFA, as before |
| 4 Diagnostics | diagnostics-01 to -06: restricted patients kept off lab alerts, result entry guarded, the delta check per test and across a merge, HL7 `2+` read; N4; the laboratory's 6 actions on a restricted record check | **The hospital decides** the laboratory's 5 cases. Approving a lab report's correction changes a restricted record with no check. diagnostics-03's residual: a duplicate's results merged into a VIP record stay open |
| 5 In-patient | medication-safety-3 (interval orders kept exactly), -5 (recalled and held batches refused on the MAR), -6 (no dose before the grace period, none before its order); platform-integrity-2 (the dialysis clash); the wards' 9, nursing's 1 and the OT's 22 actions check | **A frequency written in words never reaches the ward round.** Approving a discharge changes a restricted record with no check. The ward round's silent limit of 200. medication-safety-3's residual (extra doses of round-scheduled and "as directed" orders). **The hospital decides** the wards' 3, the OT's 5, physiotherapy's 4, the blood bank's 7, dialysis's 1, dietary's 4 and insurance's 4 cases. The insurance policy list shows a restricted patient's policies (a query-string GET) |
| 6 Back office | finance-01 and -02 (the payroll month lock, bank file exports recorded) | **The hospital decides** medical records' 3, the mortuary's 1 and CSSD's 1 cases. Rosters, attendance and overtime (#451, #453, #455) reviewed by no one but CI |
| 7 Outside and insights | N5 (the portal shows the booking it paid for); the portal no longer keeps a payment in the browser; authz-privacy-02 and -03 (consent and privacy requests guarded); platform-integrity-3 (one ABHA number per record); outbox messages sent at most once (#450, to confirm: section 8) | **The hospital decides** ABDM records for a merged duplicate, the return from two payments started close together, and the cases of video consultations (4), remote monitoring (4), CRM (3), complaints and feedback (3) and the ABHA share (1) |

**The branch of 9 December** fixes these, before the waves they stop:

- **Wave 1:** medication-safety-4's residual.
- **Wave 4:** the lab report correction's check, diagnostics-03's residual, and N4's live updates.
- **Wave 5:** frequencies written in words, the discharge approval's check, the ward round's limit,
  medication-safety-3's residual, and the transfer request's message.
- **Wave 6:** rosters, attendance and overtime are reviewed (rostering-2 stays open).

The insurance policy list joins the hospital's decisions (wave 5), with the pharmacy's three register exports
(wave 1). The module owners decide one new item for wave 5: whether a round dose charted soon after an extra dose of
the same order is judged against it.

**Fixing L1.** A check digit inside the 10 digits (9 digits and a Damm or Verhoeff digit, checked before the tube is
looked up) catches every single wrong digit and every swap of two neighbouring digits. While tube numbers are typed by
hand, also keep auto-validation off on those analysers. Have the technician check the patient's name on the analyser's
screen against the tube's label before each run.

*How it was fixed.* Tube numbers now end in a Damm check digit, and a mistyped one is refused (`61fc7e35`,
`2697a1d1`, #381). A result on a tube numbered before the switch, or on a new tube one slip away from an old one still
in the lab, is never auto-validated: the pathologist acknowledges its tube-number notice result by result. The old
numbers stop being found after `lab.tubeLegacyGraceDays`, 3 days by default (`a5225a2e`, #385). The advice to check
the patient's name on the analyser's screen still stands.

## 2. What the release is

| | |
|---|---|
| Product and version | HyFib HealthCare360 1.0.0 (`Directory.Build.props`) |
| Candidate commit | `71468cc5` (`main`, 25 November 2026, after #401). Assessed on 18 November at `31eb025f` |
| Built by | `release.yml`, on a tag `v*.*.*`, on a Windows runner |
| Packages | `HC360-Server-<version>-win-x64.zip`: the server, self-contained, with the staff app, the portal and the deployment scripts · `HC360-Desktop-<version>-win-x64.zip`: HC360 Desktop with its updater and installer, and its `.manifest.json` and `.manifest.sig` when signed · `HC360-LabAgent-<version>-win-x64.zip`: the lab agent for PCs with serial analysers · `SHA256SUMS.txt` · one CycloneDX SBOM for each package and web app |
| The server machine needs | Windows 10 2004 or later; PostgreSQL 17, from `Install-PostgreSQL.ps1`; Microsoft Edge, for PDFs |
| Workstations need | Windows 10 or 11 with the WebView2 runtime (Windows 11 has it) |
| What it holds | The whole product: 18 modules, 1,695 endpoints in 228 route groups, 444 tables in 23 schemas, 171 database migrations, 43 groups of staff screens (counted at `71468cc5` with MODULE-ROLLOUT-PLAN.md's commands) |
| Requirements | 183: 173 Done, 10 Blocked, none Partial or Missing ([TRACEABILITY.md](../requirements/TRACEABILITY.md)) |

**Known limits.** These belong in the release notes:

- **Built on the server, with no screen yet.** These come from the production-readiness review of 14 November:
  - supplier returns (purchase debit notes), payable adjustments, and stock levels for each store;
  - HR's statutory payroll: EPF, ESIC, bank files, TDS challans, Form 16, Form 24Q, gratuity, bonus, and employees'
    tax declarations;
  - doctors' TDS returns (26Q and 16A) and their tax profiles;
  - quality audit templates and starting an audit, an HAI case entered by hand, and registering SMART apps;
  - about 45 to 55 settings with no admin screen, among them `lab.requirePaymentBeforeCollection`,
    `inpatient.bedDayPolicy` and `doctorfees.tds.percent`.
- **In the accounts since 18 November.** Debit notes are posted to Tally (B5, #381), and the canteen's sales are in
  GSTR-1 and GSTR-3B (B6, #399). A debit note still has no printed document (TRACEABILITY.md).
- **The HPR registry check** runs against its simulator until the hospital is connected to ABDM's HPR service, so a
  real doctor shows as not found.
- **The review of 14 November's ten hardening items** (section D) are open. None is a blocker.
- **Hindi and Tamil** have not been reviewed by native speakers (PP-06).
- **The ASVS L2 checklist**, as assessed on 30 September, has 130 requirements Met, 61 Partial and 8 Gap, and it is
  not signed (SEC-06).
- **The hospital's open answers.**
  - Tally: T2, T9, T16, T18 to T21 and N13 are unanswered, and the formats of T10 and the Tally partner's sample JSON
    were not received.
  - The laboratory: L1 to L3 are unanswered, and the price list and the list of outsourced tests were not received.
  - Both answers documents give the detail.

**A first release has no upgrade to test.** Its 171 migrations run on an empty database. The way an upgrade is undone
(section 6) first matters at 1.0.1.

**No release notes exist.** For 1.0.0 they should say:

- that this is the first release;
- what it contains (TRACEABILITY.md);
- its known limits (above, the Blocked rows, S1 and S2, and what section 1.2 leaves open);
- what the hospital must provide (the *Who must act* column of TRACEABILITY.md).

## 3. The evidence

### 3.1 CI on the candidate

CI run #1215, on `31eb025f`, 18 November 2026, 05:14 to 06:23 UTC. Every job passed.

| Job | What it checks | Result |
|---|---|---|
| Server and desktop (.NET), on Windows | C# formatting; package restore and audit; the build, with warnings as errors; every .NET test against a real PostgreSQL, the end-to-end journeys among them. Then: the database watchdog starts a crashed PostgreSQL again; the certificate probe runs as SYSTEM from Task Scheduler; a warm standby streams from the primary and takes over; the desktop updater is published as the release publishes it | 12,473 tests: 12,463 passed, 0 failed, 10 skipped, in 40 min. The end-to-end tests took 38 min 46 s. Every later check passed |
| Server installer, in PowerShell 5.1 and 7 | Sixteen scripts: the settings file, the database sign-in, the two database accounts, the restore marker, the restore drill's decisions, the backup sizing arithmetic, restarts after a failure, `-NoStart`, Windows Update's active hours, power settings, firewall rules, the standby scripts, the desktop's self-update, release signing with a throwaway key, the release's version and tag check, and the server preflight | Passed |
| Web apps (TypeScript) | A secret scan of the change's history; the package audit; formatting; type checking; lint; unit tests; the demo; the build | Passed. The audit passes because #379 accepts GHSA-fc5q-39xc-vjpf |
| Accessibility (WCAG 2.2 AA) | The staff app and the portal, in Chromium | Passed |
| SBOMs (CycloneDX) | The SBOMs the release attaches | Passed |
| Security patch windows (SEC-11) | No advisory past its patch window, and none unrecorded | Passed |

**The release-1 journeys of SRS §9 are among them.** Both passed in run #1215:

- `OutpatientJourneyTests.A_new_patient_is_registered_seen_tested_treated_and_billed`: register → appointment →
  consult → lab → pharmacy → bill;
- `InpatientJourneyTests.An_insured_patient_is_admitted_charged_for_the_stay_discharged_and_the_insurer_settles_the_claim`:
  admit → bed → charges → discharge bill → insurance claim.

**What CI's tests did not reach.** On 18 November, none of the 15 findings of section 1.1 was caught by a test. Each
fix since came with one. Each is a hand-over
between two parts of the product that the tests take one at a time, for example:

- the pharmacy's issue and the ward's chart (M1, M5);
- a downtime's paper and the registers or Tally (M4, B3);
- a cancellation and the credit notes before it (B1);
- a merge and the VIP rule (P2).

These are what the staff's acceptance of each wave's journeys is for (section 7).

**The skipped tests** state their own reason. Some need Redis, which a single-server hospital does not use. Others need
`openssl`, or another operating system. Which ten were skipped is in the run's test reports, which were not read here
(*to confirm*).

### 3.2 How stable the tests are

| CI runs on `main` since 16 November (#1194 to #1215) | Count |
|---|---|
| Passed | 7 |
| Failed | 1 |

The one failure, #1210 at the merge of #376, was the package audit and the security patch windows. It failed on
GHSA-fc5q-39xc-vjpf, an advisory that reached the npm audit on 17 November, and #379 accepted it. No test has failed on
`main` since #1186.

Two lessons came from the pull request of #377:

- **A test failed after midnight IST.** `GstComplianceTests`'s hand-recorded e-way bill test failed at 18:47 UTC,
  17 minutes after midnight IST: it typed e-way bills as generated before their invoices. It was fixed in `0a01ec87`,
  in that pull request. The same test also checked a 14-digit e-way bill number that would have been accepted from
  1 January 2027; that check is fixed too.
- **The end-to-end tests once ran past the 60-minute limit.** They usually take 35 to 40 minutes. On one run they took
  over 60, on a runner whose build was 30% slower than usual, across midnight IST, and `dotnet test --timeout 60m`
  stopped them. The next run took 35 minutes. Watch how close the suite comes to the limit as it grows. The limit is now
  90 minutes (`ci.yml`). On 12 December the end-to-end tests (`HyFib.HealthCare360.IntegrationTests`) took 58 min 15 s
  on `main` at `2c6af228` (run #1777), 56 min 5 s at `f9fee924` (run #1784) and 58 min 1 s at `a91b0eaf` (run #1788).
  The release build of `a91b0eaf` (release run #72) ran them in 47 min 31 s; `Publish-HC360.ps1` sets no limit.

### 3.3 Checks that run on a schedule

- **Security audit**, every day at 06:00 IST. Run #29 on `31eb025f`, 18 November, passed.
- **Load test**, every Monday at 02:00 IST. Run #41 on 16 November, on `381fa7c3`, passed, as did runs #45 and #47
  (23 and 30 November). Run #48 on 7 December, on `86ebf7e3`, failed: the server refused 686 of the 690 OPD visits
  of the run (400), as they did not say how the patient came, which the out-patient steps ask since `9fabd273`
  (5 December). The fault was the load tool's, not the server's: its visits say the patient walked in from `f9e19433`
  (#492), and the peak mix's test takes its steps with the out-patient steps on, as they ship. Runs #51 and #52, on
  #489 at `e3acf800` and at its final head, `cefe9cd9`, passed. It runs on a shared runner with front-office accounts
  only, so its timings are only reported. They decide nothing about the hospital's machine.
- **CodeQL** runs on every change, with the `security-extended` queries. Until 11 December default setup was on as
  well (R10), so GitHub refused these results and the jobs checked them themselves, listing them in their summaries.
  On the candidate (run #1138):
  - **C#:** 12 findings, none high or critical open, and 1 high suppressed in the source (`IdentitySeeder.cs:162`).
  - **TypeScript:** 4 findings, none high or critical open, and 2 high suppressed (`payments.ts:194`,
    `offlineUnlock.ts:238`).
  - **Actions:** none.
  - The 13 medium findings are the ones SECURITY.md's table rules false positives.
- **Dependabot.** The five .NET 11 updates were merged on 19 November (SDK 11.0.100, building for .NET 10). #498
  moved the SDK to 11.0.101 on 12 December, still building for .NET 10. The alerts are R6.

### 3.4 The scans

These were run on the whole server (`src/server`, `src/shared`, migrations left out) at the candidate.

| Looked for | Found | Verdict |
|---|---|---|
| A business date taken from UTC or the server's clock (`DateTime.Now`, `UtcNow.Date`, `DateOnly.FromDateTime(….UtcDateTime)`) | 5 places. 3 are wrong: the mortuary's age at death, the medico-legal document's age, and ABDM's erase date (section 1.1, Low). The backup generations' names in UTC are internal, and the certificate check's local time is correct. `HospitalDateTests` already refuses the commonest form | Sound, but for the three |
| Money or a quantity in `double` or `float` | None in billing, pharmacy, stores, HR or payments. One ratio in asset depreciation | Sound |
| SQL built from strings | 10 raw SQL calls, none built from input. 5 commands put identifiers in their text: database and table names HC360 makes itself, a fixed channel, and a checked password verifier | Sound |
| Exceptions swallowed | 6 empty `catch` blocks, each of one narrow type (`JsonException`, `CryptographicException`, `OperationCanceledException`, `SemaphoreFullException`). The two that read audit anchors and the erasure ledger count each unreadable line | Sound |
| Endpoints open without sign-in | 50, in 27 files: sign-in, health, webhooks, report and prescription QR verification, device and lab agent push, and public lists. `EndpointAuthorizationTests` reviews the list | Sound by name. The identity review read the sign-in and portal ones |
| Unfinished code: TODO, FIXME, HACK, `NotImplementedException` | None in what ships, server or web | Sound |
| `async void`, and warnings turned off | None, and 4 `#pragma` lines, each with its reason | Sound |
| Waiting on async work synchronously | 7 places: settings and configuration read through synchronous wrappers, and one short lock | Low risk |

### 3.5 Mutation testing

Mutation testing changes a rule in a small way and checks that some test fails. A change no test notices is a fault the
tests would let through.

**How it was done.**

- Each fault was a one-line change to a rule at `31eb025f`, made one at a time.
- After each change, the module's whole unit test project was built and run, and then the file was put back.
- A fault counts as caught when any test failed.
- The baselines passed before and after: Diagnostics 917 tests, Billing 828, Pharmacy 118.
- Stryker.NET 5.1.0 was tried first and set aside. With xUnit v3 on Microsoft Testing Platform it could not capture
  coverage, and it reported every fault in `ResultInterpreter.cs` as missed. The faults made by hand disprove that.

| Rule | File | Faults | Caught | Score |
|---|---|---|---|---|
| What laboratory results may be released without a person | `Modules.Diagnostics/Domain/Laboratory/Rules/AutoValidationPolicy.cs` | 14 | 14 | 100% |
| Money: rounding to the paisa, and splitting GST into CGST and SGST | `Money` (`ValueObjects.cs`) | 5 | 5 | 100% |
| The calculated results' formulas | `ResultFormulas.cs` | 24 | 17 | 71% |
| The reference interval, by age and sex | `ReferenceRangeSelector.cs` | 15 | 9 | 60% |
| Bill totals: concessions, discounts, packages, the payer's share | `Modules.Billing/Domain/BillTotalsCalculator.cs` | 36 | 21 | 58% |
| Calculated results: inputs, refusals, taking a result back | `CalculatedResults.cs` | 12 | 7 | 58% |
| A pharmacy sale: returns, cancellation, who may refund | `Modules.Pharmacy/Domain/PharmacySale.cs` | 12 | 6 | 50% |
| The flags: H, L, HH and LL from a value | `ResultInterpreter.cs` | 19 | 9 | 47% |
| **All** | | **137** | **88** | **64%** |

Eleven of the missed faults change nothing a test could see, such as a guard repeated a line later. Without them, 88
of 126 were caught (70%).

**What the score says.** Two of the rules are fully pinned by their tests:
- **auto-validation**, the gate between a result and its release: dropping any one of its conditions fails a test;
- **the paisa rounding and the GST split.**

Each fault the tests missed is not a defect: the code as it stands was right in every case. Each is a place where a
later change could break the rule without a test noticing. They cluster at boundaries (a value exactly at a limit) and
in rarer paths.

**The missed faults that matter, and the tests to add before the wave that uses each rule**

| Missed | What a test should hold | Where | Wave |
|---|---|---|---|
| CR8, CR7 | A calculated result is never taken from an input on another tube, or on another ordered item, of the same order | `CalculatedResults.cs:124, 127` | 4 |
| CR10, CR11 | A verified calculated result goes back to unverified when its input is withdrawn, or when it can no longer be calculated | `CalculatedResults.cs:78, 104` | 4 |
| CR4 | A formula never writes into a result kept in another unit | `CalculatedResults.cs:95` | 4 |
| RI6 | A value read against an interval with no numeric limits is not flagged Normal. Normal is the only flag auto-validation accepts | `ResultInterpreter.cs:104` | 4 |
| RI8 to RI11, RI14 | Values written "<=x" or "≤x"; values exactly at a "<x" or ">x" limit; critical text typed in another case | `ResultInterpreter.cs:124–198` | 4 |
| RS15 | A critical answer listed only for the female interval still counts when a patient is read against both | `ReferenceRangeSelector.cs:81` | 4 |
| RF7, RF8, RF10, RF11, RF19, RF22, RF23 | Each formula's refusal exactly at its limit. For example, changing the globulin check from `<= 0` to `< 0` would divide by zero when globulin is exactly 0 | `ResultFormulas.cs` | 4 |
| PH11, PH12 | Whoever sold an invoice, or took its payment, cannot cancel or refund it: the separation of duties | `PharmacySale.cs:180` | 1 |
| PH1, PH7, PH8 | An item that expires today; each half of the "has returns" check before a cancellation | `PharmacySale.cs:209, 257` | 1 |
| BT27, BT8, BT6, BT7, BT2, BT3, BT14 | A discount larger than the bill or the line; a concession on a line that allows none; a discount on a free-treatment bill; a package cover above the gross or below zero; a co-pay outside 0 to 100% | `BillTotalsCalculator.cs:99–135, 203` | 2 |

### 3.6 What CI does not prove, and what does

| Claim | Not shown by CI because | Shown by | Who |
|---|---|---|---|
| The release workflow works when tagged | It has run only on pull requests and by hand. They publish nothing, and sign only with a throwaway key (the `rehearse` job, from `518c8e72` on `main`) | A run on `v1.0.0-rc.1`, with every file attached, whose server offers its own HC360 Desktop package | HyFib |
| The installers work on the hospital's PC | CI uses its own Windows image, with no files downloaded | The preflight report, then System health after the install | Hospital IT, with HyFib |
| The server is fast enough there | GitHub's runners are not the hospital's machine | The load test at 75 users (PERF-01), with the peak mix of billing, pharmacy, lab, ward and portal steps (LOAD-TESTS.md), run on the real 6-core desk PC as a site task, and `pg_test_fsync` | Hospital IT, with HyFib |
| The data survives a lost disk | — | A backup restored on another PC. The weekly test restore also checks each backup, from the first week | Hospital IT |
| Each wave's journeys work as the staff work | The tests take one part at a time; the findings of section 1.1 lie between parts | Each wave's staff run their own day's work on the training server, with the downtime kit once, and sign it | Each department's in-charge |
| The analysers' results reach the right patient | The analysers are simulated | A day of real samples on the H500 and the C150, with typed tube numbers checked against the worklist (L1) | The laboratory in-charge |
| The day book is right in Tally | Tally is simulated | One day posted and imported into the hospital's Tally company, checked by the accountant | The accountant |
| Workstations update themselves | No key is trusted (R2) | The second release, offered by the server and taken by a workstation | HyFib |
| It is secure enough to hold patients | A test suite is not an audit | The ASVS L2 checklist, signed; an independent security test by a CERT-In-empanelled auditor | The hospital's security officer |
| The pharmacy's registers are right | — | Three days in parallel, reconciled and signed, including one downtime drill (M4) | The pharmacist-in-charge, then the Drugs Inspector |

## 4. How a release is built and shipped

| Step | What happens | State |
|---|---|---|
| 1. Tag `vX.Y.Z` | Starts `release.yml`. It refuses a commit CI has not passed on `main`: the newest CI run of a push of that commit decides, so a re-run that passed counts. It checks that the tag names the version | The version check is tested in CI. The CI check has not run yet: it runs only on a tag. So tag a commit of `main` whose own CI run passed |
| 2. `Publish-HC360.ps1` | Web apps: install from the lockfile, type check, tests, build. .NET: every test. It publishes the server (self-contained, web apps included), HC360 Desktop and the lab agent, stops if the developer settings reach the server package, and writes `SHA256SUMS.txt` | Passed end to end on #333 and on #361; since then by hand on `main` at `86afd995` (8 December) and at `a91b0eaf` (run #72, 12 December), and in the last run of each pull request that changed the release, up to #493 and #501 (12 December). It does not start by itself on `main`, nor on a pull request that changes none of `release.yml`, `Publish-HC360.ps1` and `tools/release/`: #489 had no run. Start it by hand there (Actions › Release › Run workflow) |
| 3. `Sign-HC360Release.ps1` | Signs HC360 Desktop's manifest (ECDSA P-256) with `HC360_RELEASE_SIGNING_KEY`. Without the secret, it builds unsigned and says so in the job summary | Tested in CI with a throwaway key, and rehearsed with one in every release run that is not a tag's (on `main`: run #72, 12 December); never run for real |
| 4. Check the signature | `desktop verify` with the keys built into this version, when the package was signed. An unsigned package stops a tagged release | **No key is built in (R2)**: until the key exists, no release can be made |
| 5. Patch windows | No advisory past its window, and none unrecorded | Works |
| 6. SBOMs | CycloneDX, for each package and web app. They, and HC360 Desktop's manifest and signature, are added to `SHA256SUMS.txt` | Works |
| 7. Attach to the GitHub release | Zips, manifests, signature, SBOMs, checksums | Not yet run |
| — | Authenticode signature on the programs | **None (S1)** |

## 5. Installing 1.0.0 at Theni (waves 0 and 1)

Follow [NANA-THENI-READINESS.md](NANA-THENI-READINESS.md), section 4. This release adds seven things to it, and
[NANA-THENI-GO-LIVE-CHECKLIST.md](NANA-THENI-GO-LIVE-CHECKLIST.md) has both in one order:

1. **In step 1, before anything runs.** Check the files against `SHA256SUMS.txt` and the copy HyFib sent another
   way (S1). Unblock the checked zip, and let the window run scripts (R4; DEPLOYMENT.md section 1).
2. **After step 7 (install HC360).** Under Hospital setup › Features, turn the **patient portal** and **video
   consultations** off. They are on by default, and they belong to wave 7. ABDM is already off by default.
3. **Accounts.** Give roles to pharmacy and stores staff and to administrators only. Without department switches,
   roles are what keeps the other departments closed in wave 1.
4. **Integrations.** Leave SMS, WhatsApp, payments and Tally unset unless wave 1 uses them. A live server refuses the
   simulators (DEPLOYMENT.md, *Going live on a database used for training*).
5. **Supplier returns.** Before wave 1, decide how the stores return expired or damaged stock to a supplier: on paper,
   posted once a screen exists, or through screens HyFib builds first. Payable adjustments and stock levels for each
   store wait the same way. The item master's own reorder levels work.
6. **The item master and the downtime kit (M4, M10).**
   - Class every narcotic and psychotropic in the item master as controlled (NDPS) or Schedule X. Since #388 the NDPS
     accounts go by that classification (M10). An essential narcotic kept on another schedule, a codeine syrup on H1
     for example, is found by its generic name, so give it as Form 3H names it.
   - M4 is fixed (#381). The parallel run's downtime drill checks the registers after paper sales of H1, X and NDPS
     drugs are entered.
7. **A second copy of the backups** (#385). The installer refuses to finish without `-SecondaryBackupDir`, a NAS share
   or another disk, unless `-NoSecondaryBackup` records that the risk is accepted. System health reports a missing or
   useless second copy as critical on a live server.

**Why wave 1 needs no other new code.** In wave 1, no live department hands work to one that is not live:

- the EMR is not used, so no orders and no prescriptions are signed;
- nobody is admitted, so no ward charges or medication chart lines are made;
- the stores' movements of register drugs go to the pharmacy's registers, and both are live.

The background services of other departments find nothing to work on. The pharmacy's refill reminders do run: decide
in wave 1 whether they send SMS.

The seams in MODULE-ROLLOUT-PLAN.md, section 3.4, begin at wave 2, with one: an emergency visit registered at the
front office opens a case on the ER board, which goes live in wave 3. Close those cases at wave 3's take-on. From
wave 3 the seams are many.

## 6. Undoing it

- **Wave 1 itself.** The pharmacy's present software runs alongside HC360 during the parallel run. Undoing the go-live
  means going back to entering in it alone. Print what was entered in HC360 that day from its registers, and enter it
  by hand.
- **Upgrades from 1.0.1 onwards.** The way back is the previous package and the backup HC360 takes before an update.
  - Never use the previous package alone. On a database a newer version changed, start-up stops and changes nothing
    (rollout item 7).
  - DEPLOYMENT.md section 7, *Going back*, gives the steps.
  - Rehearse each upgrade on a restored copy first.
- **HC360 Desktop.** Until R2 is closed, every new version is installed on each workstation with
  `Install-HC360Desktop.ps1`.

## 7. Go or no-go: the checklist

| Gate | Evidence | Signed by |
|---|---|---|
| The wave's findings fixed | Each finding of section 1.2's two *Fixed* columns, closed with a test on `main` (done for every wave on 25 November); CI green on the tagged commit | HyFib engineering lead |
| The fixes of 4 to 6 December, and the branch of 9 December, reviewed (added 9 December; the branch on 12 December) | A person other than their author reads the diffs of #449, #450, #452, #454 and #456, and of #460 and #489, which merged the branch with no approving review, for the waves going live, against the review reports, and records what they found. Claude wrote and checked them; no person has | HyFib engineering lead |
| The wave's open findings of 9 December | Each item of section 1.2's last column, as updated on 9 December, fixed with a test, or covered by a written procedure the department's in-charge signs | HyFib engineering lead, and the department's in-charge for a procedure |
| The restricted-record cases left to the hospital (before the wave each touches) | The hospital's decision on each of the 68 (SECURITY.md, Restricted records, "Left to the hospital", and section 3, item 16), written down. Where it wants a check, HyFib adds it first | The hospital's security officer |
| ABDM records for a merged duplicate, and the portal's return from two payments (before wave 7) | The hospital's decision on each, written down | The hospital's named decision-maker |
| Records the old defects left (any database used before `86afd995`, the training database included) | `docs/reviews/FIXES-2026-12-05-queries.sql` run read-only; each listed record put right by its department, or noted as none | Each department's in-charge |
| The department switches (before wave 3) | MODULE-ROLLOUT-PLAN.md items 1 to 6 built and tested, so a live EMR fills no worklist of a department still on paper | HyFib engineering lead |
| MFA for clinical roles (before wave 3) | The hospital's decision, written down. Clinical roles it names are listed in the server's `MfaRequiredRoles` setting | The hospital's security officer |
| The WHO surgical checklist's roles (before wave 5) | The hospital's decision on whether one user may confirm every role's part, written down. Today one user may; if a different person is wanted for each role, HyFib changes HC360 first | The OT in-charge, with the hospital's named decision-maker |
| PEWS (before a child is scored, wave 5) | `clinical.pews.enabled` stays off until the bands are transcribed from the NHS England 2023 charts and signed | The hospital's paediatricians |
| Professional Tax slabs (before wave 6) | Theni municipality's slabs confirmed against its notification, and the seed corrected if they differ | The accountant, with HR |
| The blockers closed | The `release-signing` environment set up; R2's key in `ReleaseKeys.cs`; CI green on the tagged commit; GHSA-c6wh-w8c3-cv3g and the three `css-what` advisories named in SECURITY.md with the SBOM tool's other moderate advisories (R6); the open CodeQL alerts read, and 23 and 24 dismissed (R10) | HyFib engineering lead |
| The release workflow works | A green run on `v1.0.0-rc.1`, with every file attached and `SHA256SUMS.txt` matching them. Its server, installed on a test PC, says it offers HC360 Desktop `1.0.0-rc.1` to the enrolled workstations, and its `desktop verify` refuses a copy of the package, or of its manifest, with one byte changed (exit code 2) | HyFib engineering lead |
| The checksums reached IT by a second channel | IT's note of the values compared | Hospital IT officer |
| The machine is fit | The preflight with no Fail, and a decision against each Warn | Hospital IT officer |
| UPS and backup disks | The preflight: *UPS on USB* passes; the USB disk is listed for backup copies; the second backup copy is set (`-SecondaryBackupDir`) and System health shows no critical warning for it | Hospital IT officer |
| The server physically secured, and the hospital's signed acceptance that its disks are not encrypted | Gate C of the go-live checklist | Hospital IT officer and hospital administrator |
| Fast enough | The load test at 75 users meets PERF-01 | Hospital IT officer and HyFib |
| The data survives a lost disk | The first night's backup verified, and restored on another PC | Hospital IT officer |
| Alerts reach a person | The SMS sender registered on DLT, the on-call numbers set, the outside monitor live, and the alert drill's timings (NANA-THENI-READINESS.md, steps 12 to 16) | Hospital IT head |
| Secure enough to hold patients | The ASVS L2 checklist, signed (SEC-06) | The hospital's security officer |
| The item master is right | The H1 and X list reviewed; every narcotic and psychotropic classed as controlled (NDPS) or Schedule X, and each essential narcotic on another schedule given its generic name (M10, section 5) | Pharmacist-in-charge |
| Supplier returns decided | How the stores return stock to suppliers in wave 1, written down (section 5) | Pharmacist-in-charge and the stores in-charge |
| The wave's journeys accepted | The wave's staff ran a day's work on the training server, including a downtime drill, and signed it | Each department's in-charge |
| Go | Every row above | The hospital's named decision-maker |

After go-live, the pharmacist-in-charge signs the parallel run (NANA-THENI-READINESS.md, section 2).

## 8. Risks accepted with 1.0.0

| Risk | Why it is accepted | Until |
|---|---|---|
| A 6-core desk PC where the SRS asks for 8 cores, kept in daily use | The load test decides; the readiness document's conditions apply | The hospital decides on a dedicated server (readiness document, section 6) |
| Up to a day of entries lost if the disk fails | The backup runs nightly at 01:30. WAL archiving, which now works on a single server and is encrypted, would bring the loss down to 15 minutes (DEPLOYMENT.md, section 9) | The hospital decides whether to archive the WAL to the take-home disk |
| Every workstation upgraded by hand | Only if R2 is put off | R2 is closed |
| Programs not signed | The second channel for the checksums (S1) | A code-signing certificate |
| Features with no screen (section 2) | Each belongs to a later wave, except supplier returns (section 5) | Their screens are built, wave by wave |
| The same message sent twice by an outbox handler that ignores cancellation for more than 2 minutes; `outbox_sends` never cleared | The repeat-work gaps are fixed by #450. The branch of 9 December confirmed each against OUTBOX-IDEMPOTENCY-2026-11-25.md, with its test, and recorded it there (`2d36b122`). What remains needs a handler that runs past its claim's idle time, and the table only grows | Each is fixed |
| A wave's open decision not yet made (MFA for clinical roles, the WHO checklist's roles, Theni's Professional Tax slabs) | Only until the wave it touches; section 7 gates each. Blocker, high and P0 findings are never accepted: each is fixed first | The hospital decides |
| PEWS off: children under 16 get no early warning score | Its respiration and heart-rate bands are provisional, checked against no published chart; while it is off the screens say why a child has no score | The paediatricians sign the bands |
| The fixes' recorded follow-ups: the admission sent is not checked on coding, medical-record and birth and death register entries (M9); FHIR reads and delta checks do not read across a merge (P6) | Recorded as follow-ups when M9 and P6 were fixed (#390, #389) | Each is fixed |
| The ASVS L2 checklist's Partial and Gap rows | The security officer's sign-off decides each | SEC-06 is signed |
| Translations not reviewed | Patients first see them in wave 7 | The reviewers |

## Appendix: sources

For the update of 12 December 2026, after the release workflow's run on `main`:

- GitHub, read on 12 December, from 14:34 to 14:45 UTC:
  - Release run #72 (48977032446): started by hand (*Run workflow*) by MK-AIFy at 12:58 UTC on `main` at `a91b0eaf`;
    passed at 14:34 UTC.
    - *Build, test and package* (150640794032, 12:58 to 14:33 UTC) printed
      `total: 17417, failed: 0, succeeded: 17405, skipped: 12, duration: 48m 07s`, with HC360 Desktop's tests
      `+296/x0/?0` and the end-to-end tests `+2335/x0/?9` in 47 min 31 s. Its two skips more than CI's are the two tests
      of `WindowsDatabaseSignInTests`, which skip unless `HC360_TEST_WINDOWS_SIGN_IN` names a database that takes
      Windows sign-in. CI's .NET job sets one up, and ran them on `a91b0eaf`: `HyFib.HealthCare360.Platform.Tests`
      printed `+2412/x0/?0` in run #1788 and `+2410/x0/?2` here.
    - *Rehearse signing with a throwaway key* (150669762789) printed
      `Signed HC360-Desktop-1.0.0-win-x64.zip (HC360 Desktop 1.0.0, 83843484 bytes) with release key 610ffb4283749e16.`
      Then `Test-ReleaseFiles.ps1` found: `SHA256SUMS.txt` lists 12 files, each there and matching; the release attaches
      13; the manifest describes the zip, for servers 1.0.0 and later; the signature verifies over the manifest's bytes
      with key `610ffb4283749e16`.
    - *Hospital bundle* (150669763156): `Test-ReleaseFiles.ps1`, unsigned (10 files listed, 11 attached), then
      `New-HC360HospitalBundle.ps1`, with EnterpriseDB's PostgreSQL 17.12-4 and Microsoft's WebView2 Runtime 1.3.327.23,
      each checked as signed by its maker. The bundle's zip is 945,130,141 bytes, SHA-256
      `52b8c245279d5aaba704ac295293f3932dff3ae69aea46b2acb9059ef003cfe3`.
    - *Sign HC360 Desktop* and *Attach the packages to the GitHub release* were skipped, as in every run that is not a
      tag's. Artifacts: `release-packages` (454,730,792 bytes, kept until 19 December),
      `HC360-Hospital-1.0.0-win-x64-unsigned-a91b0eafc2` (until 26 December) and
      `rehearsal-throwaway-signature-not-for-release` (2,716 bytes, until 26 December).
  - CI on `main` at `a91b0eaf`: run #1788 (48972364523), six jobs, all passed. The .NET job (150625863775) installed SDK
    11.0.101 and printed `total: 17417, failed: 0, succeeded: 17407, skipped: 10, duration: 58m 55s`, with HC360
    Desktop's tests `+296/x0/?0` and the end-to-end tests `+2335/x0/?9` in 58 min 1 s. CodeQL #1716 passed.
  - Pull request #504 (Dependabot: the NuGet group, 23 updates): merged at 12:08 UTC by MK-AIFy, at `964da9da`, as
    `a91b0eaf`; no review was submitted. From `f9fee924` it changes only `Directory.Packages.props`.
  - Merged after `a91b0eaf`, from 13:19 to 14:34 UTC, by MK-AIFy, none with a review: #506 (this report), #497
    (`6d943ecc`), #510, #511, #508, #509 and #507 (`14c24883`). #497 and #507 change the server: a check-up's tests are
    cancelled at the facility that booked it, and a check-up is billed there; #507 changes the staff app too. #508 and
    #511 change documents, and #509 and #510 tests. CI #1791 and CodeQL #1719 passed on `6d943ecc`. CI on `14c24883`
    (#1802) was running.
- Checked in a cloud container, on the artifacts of run #72 and of run 47964451319 (`86afd995`), downloaded once the
  environment's network allowed GitHub's artifact storage:
  - Each zip's SHA-256 equals the digest GitHub records for it. `sha256sum -c` passes for the 10 files of
    `SHA256SUMS.txt`, in the packages and in the bundle, which holds the same file, and for
    `prerequisites/SHA256SUMS.txt`. The bundle's 10 HC360 files are the packages' own, byte for byte. Its `bundle.json`
    names the commit `a91b0eaf…` and run 48977032446, and `START-HERE.txt` says it is unsigned and never for the live
    server.
  - `HyFib.HealthCare360.Server.exe`, `HyFib.HealthCare360.Platform.dll`, `HC360Desktop.exe` and `HC360Desktop.dll`
    carry the product version `1.0.0+a91b0eafc2944ee0ada2866487140b0820ab1dc4`; run 47964451319's carry
    `1.0.0+86afd995…`.
  - The rehearsal's manifest gives the desktop zip's size and SHA-256 as the package has them. OpenSSL verifies its
    signature (ECDSA P-256, SHA-256) with the throwaway public key the job kept, whose SHA-256 begins with the key id,
    `610ffb4283749e16`. The same manifest with its version changed fails.
  - Against run 47964451319's SBOMs: the server's lists 77 of its 288 components changed and none added or removed,
    among them the .NET and ASP.NET Core runtimes and EF Core, 10.0.15 to 10.0.16, Serilog.Sinks.File 7.0.0 to 8.0.0,
    the Anthropic SDK 13.12.0 to 13.17.0, Quartz 4.8.1 to 4.9.2, Scalar 3.2.0 to 3.4.3 and Polly 8.4.2 to 8.7.0. HC360
    Desktop's lists 26 of 33 changed, among them its runtimes, 10.0.16, Serilog 4.2.0 to 4.4.2 and Serilog.Sinks.File
    8.0.0. The lab agent's lists all 56 changed (its runtime and the Microsoft.Extensions and System packages), and
    HC360 Setup's its 2 (the runtime). The portal's and the staff app's list the same components. In the server and in
    HC360 Desktop, `System.Private.CoreLib.dll` is 10.0.16 and `Serilog.Sinks.File.dll` 8.0.0. The packages add the
    rollout plan's eight files (`deploy/rollout/nana-theni/wave-0.json` to `wave-7.json`) and 23 documents.

For the update of 12 December 2026, after #489:

- GitHub, read on 12 December, from 11:00 to 11:40 UTC:
  - Pull request #489: merged at 06:48 UTC by MK-AIFy, at `cefe9cd9`, as `2c6af228`; no review was submitted. On its
    final head, CI run #1766 (48936675112), load test #52 (48936675225) and CodeQL #1694 passed.
  - CI on `main` at `2c6af228`: run #1777 (48943496393), six jobs, all passed. The .NET job (150533765706) printed
    `total: 17417, failed: 0, succeeded: 17407, skipped: 10, duration: 58m 16s`, with HC360 Desktop's tests
    `+296/x0/?0` and the end-to-end tests `+2335/x0/?9` in 58 min 15 s. The installer's job ran
    `Test-ReleaseSigning.ps1` in PowerShell 5.1 and 7, as it did on #489's final head. CodeQL #1705 passed.
  - `git log --first-parent 2c6af228..f9fee924`: Dependabot's #500, #499, #501, #503, #505 and #498, merged from
    08:11 to 09:31 UTC.
  - CI on `main` at `f9fee924`: run #1784 (48958158311), six jobs, all passed. The .NET job (150580904552) installed
    SDK 11.0.101 and printed `total: 17417, failed: 0, succeeded: 17407, skipped: 10, duration: 57m 00s`; the
    end-to-end tests took 56 min 5 s. CodeQL #1712 passed.
  - The release workflow's last runs: #71 (48940449231), for #501 at `29a840d6`, and #70 (48930251552), for #493 at
    `bbfc1e15`. Neither head holds `2c6af228`, #498 or #505. On a pull request it runs only when `release.yml`,
    `deploy/windows/Publish-HC360.ps1` or `tools/release/` change. #489 changed none of them (eleven files: tests, two
    documents and the load test's tool), and has no run. #460 changed `Publish-HC360.ps1`; its last run, #68
    (48698519133), at its final head `efdba15b`, passed. Since #361 (15 November), the last run of each pull request
    with one passed.
  - Dependabot's alerts: #53 to #60 open, all medium, in `tools/sbom/package-lock.json`, created at 06:12 UTC. #35 to
    #37 and #48 to #52 were marked fixed in the same minute, when #493, merged at 06:12 UTC, moved `.github/sbom` to
    `tools/sbom` (`a99e39fe`). #53 to #60 carry the advisories of #35, #36, #37, #48, #49, #50, #51 and #52, in that
    order.
  - Tags and releases: none. Rulesets: one, 24160288, on `main`. Code scanning's alerts and the repository's
    environments: refused to this reader (HTTP 403).
- At `f9fee924`: `ReleaseKeys.Trusted` holds only a commented example. `Directory.Packages.props` pins
  Serilog.Sinks.File 8.0.0, which the server's and HC360 Desktop's projects reference. `global.json` asks for SDK
  11.0.101. `tools/sbom/package-lock.json` locks cdxgen 12.9.3, glob 13.0.6, minimatch 10.2.6, cheerio 1.2.0 and
  css-what 6.2.2. `SigningScriptTests` has two facts and a theory, none skipped or conditional.

For R6, on 12 December 2026:

- Dependabot's open alerts, read on 12 December: #35 to #37, #48 and #49, as on 9 December, and #50 to #52, created on
  10 December. All eight are medium and transitive, in `.github/sbom/package-lock.json`, and none was fixed or
  dismissed after 9 December. #50 to #52 are css-what's GHSA-9j36-46c5-8qff (`stringify()`, CWE-674),
  GHSA-2xp8-p559-r942 (`parse()`, CWE-674) and GHSA-4x64-245j-54h4 (CWE-116), each scored 5.3. Each covers css-what
  from 2.0.0 or 3.0.0 to 8.0.0, except the empty 6.2.0, and is fixed in 8.1.0.
- `.github/sbom/package-lock.json` locks css-what 6.2.2, under cdxgen 12.9.0, cheerio 1.2.0, cheerio-select 2.1.0 and
  css-select 5.2.2 (`npm ls css-what --package-lock-only`). `src/web/pnpm-lock.yaml` and
  `.github/demo-site/package-lock.json` have no css-what.
- `npm audit --package-lock-only` in `.github/sbom`: the same eight advisories, all moderate and none high or critical,
  so the `--audit-level=high` check passes. The only fix it offers is cdxgen 8.6.2, four major versions back.
- The npm registry: css-what 8.1.0 came out on 2 December. The newest cheerio-select, 2.1.0, asks for css-what ^6.1.0;
  the newest cheerio, 1.2.0, asks for cheerio-select ^2.1.0; the newest cdxgen, 12.9.3, pins cheerio 1.2.0.
- cdxgen 12.9.0's published package: only `lib/helpers/utils.js` imports cheerio, and only `getGoPkgLicense` and
  `getGoPkgVCSUrl` use it, to read go.dev with the selectors `#LICENSE > h2`, `section.License > h2`,
  `div.UnitMeta-repo` and `a`. Only Go parsers call them, and `createGoBom` runs only for the `go` or `oci` types or
  when Go files are found. `.github/scripts/sbom.mjs` runs cdxgen with `--type js`, and the repository has no
  `go.mod`, `go.sum` or `Gopkg.lock`.

For R10, on 11 and 12 December 2026:

- GitHub, read on 11 December:
  - CodeQL default setup (`code-scanning/default-setup`): `configured` at 14:02 UTC (actions, C#, JavaScript and
    TypeScript, Python; the default queries; last changed 25 November), and `not-configured` from 14:07 UTC, after a
    repository administrator switched code scanning to advanced setup. The repository's security configuration,
    *GitHub recommended* (default setup enabled, not enforced), reads `removed` since.
  - Before the switch, every upload of the CodeQL workflow was refused, "CodeQL analyses from advanced configurations
    cannot be processed when the default setup is enabled": on #476 (`5af6293a`), on `main` (run #1655 on `964ebd04`)
    and in the weekly run (#1582, 7 December), in all four languages. The check named *CodeQL* ended neutral, "Error
    when processing the SARIF file", on each of the 65 pull requests read from #74 (16 October) to #476. #70 to #73,
    on 12 October, have no such check.
  - After it: run #1661 (48799055583), started by hand on `main` at `964ebd04`, says "Analysis upload status is
    complete" in all four jobs, where #1655 on the same commit said "failed", and no job warned that its results were
    refused. On #480 (`dceda337`) and #485 (`e18ca2ba`), pushed after the switch, no default setup job ran and the
    check named *CodeQL* passed, "No new alerts in code changed by this pull request": on #485 once all four languages
    were uploaded, on #480 with its C# job still running when read.
  - Code scanning's alerts and analyses: still refused to this reader (HTTP 403).
- The 13 medium findings in run #1661's annotations, set on 12 December against SECURITY.md's table of CodeQL alerts,
  at `964ebd04` and at `b01c7295` (`main` then): the table rules 12 of them false positives, file by file
  (`cs/log-forging` 6, `cs/exposure-of-sensitive-information` 4, `js/http-to-file-access`, `js/missing-origin-check`).
  It does not name the 13th, `js/file-access-to-http` in `src/web/e2e/lib/stack.mjs` (line 153), and nothing else in
  `docs` or `.github` does.
- The 13th, ruled on 12 December in SECURITY.md's table:
  - CodeQL's `js/file-access-to-http` follows file data to a request's URL or to what is written to it
    (`FileAccessToHttpCustomizations.qll`). For `https.request`, the URL is the first argument and the data is what
    goes to `write` or `end` (`NodeJSLib.qll`, `NodeHttpUrlRequest`), in `github/codeql` on 12 December.
  - `get` in `src/web/e2e/lib/stack.mjs` requests `${instance.staff}${path}` and sends no body (`req.end()`).
    `instance` comes from `readInstance`, which parses `instance.json`; the stack writes that file, with `staff` set to
    `https://localhost:` and the instance's port.
  - The same finding was raised before the CA certificate was read: run #1549, on `d97e25ab` in #452, flagged
    `request(url, …)` at the old line 90, which read no certificate. `8730aade` replaced its
    `rejectUnauthorized: false` (CodeQL's high `js/disabling-certificate-validation`) with the instance's CA, and the
    finding moved to line 153.
  - `instancesFolder` refuses an `E2E_ROOT` that is not the user's, that others can write to, or that is in a folder
    others could change. No workflow runs `src/web/e2e`, and `Publish-HC360.ps1` builds only `src/web/apps`.

For the update of 9 December 2026:

- `git log --first-parent 71468cc5..86afd995`, and the pull requests #446 to #456: their titles, merge commits and
  descriptions (#450's list of commits).
- The review reports of 4 to 6 December in `docs/reviews/`: CODE-REVIEW-2026-12-04.md, FUNCTIONAL-E2E-2026-12-04.md,
  VISUAL-REGRESSION-2026-12-04.md, FIXES-2026-12-05.md, FIXES-2026-12-06.md, FIXES-2026-12-06-guard.md and
  FIXES-2026-12-06-probe.md. Their findings were not re-checked in the code for this update.
- GitHub, read on 8 and 9 December:
  - CI run #1656 (47838673111) on `86afd995`: six jobs, all passed. Its test counts were not read.
  - CodeQL run #1583 on `86afd995`: passed. Code scanning's alerts: refused to this reader (HTTP 403).
  - Security audit run #48 on `86afd995`, 8 December: passed.
  - Release run 47964451319, started by hand on `main` at `86afd995` on 8 December: *Build, test and package* and
    *Hospital bundle* passed; *Sign HC360 Desktop* and *Attach the packages to the GitHub release* skipped. Artifacts:
    `HC360-Hospital-1.0.0-win-x64-unsigned-86afd99511` (kept until 22 December) and `release-packages` (until
    15 December).
  - Dependabot's open alerts: #35, #36, #37, #48 and #49, all medium, all in `.github/sbom/package-lock.json`.
  - Releases and tags: none. Open pull requests: Dependabot's #457 and #458. Environments: refused to this reader, so
    whether `release-signing` exists is not known.
- GitHub, read on 9 December for the branch: pull request #460 at `2b5455f0`, where CI run 48332319717, the install test
  48332319638 and CodeQL 48332319539 passed, and so did the release workflow's run for the pull request (48332319654),
  which builds, tests and packages as a tag's would but signs nothing. Rulesets: one, 24160288 (*main: CI must pass*),
  on `main`. Tags and releases: none.
- At `86afd995`: `ReleaseKeys.Trusted` holds only a commented example; `.github/security-advisories.json` records no
  advisories; `FeatureCatalog.cs` holds three switches (the portal, telehealth, ABDM); `src/web/pnpm-workspace.yaml`
  still ignores GHSA-fc5q-39xc-vjpf.

For the update of 25 November 2026:

- `git log --first-parent 31eb025f..71468cc5`: the merges of #381, #380, the .NET 11 updates, and #383 to #401. Each
  merge commit is named in *What changed since 21 November*.
- GitHub's check runs on each pull request's final head (#381 `6a84190b`, #383 `bb75644e`, #384 `ab30d7dd`, #385
  `6765c1a1`, #386 `c36d13c3`, #387 `155e3663`, #388 `7033a037`, #389 `6883771e`, #390 `c94b2bc6`, #399 `076438e4`,
  #401 `c7e5a34e`): 12 or 13 runs succeeded on each, and one on each was *neutral*. On #401's head the neutral one is
  the check named *CodeQL*, GitHub's code scanning (R10); the others' names were not read.
- The CI run on `main` at `71468cc5`: still running when read, so not cited.
- GAP-REVIEW-2026-11-21.md, OUTBOX-IDEMPOTENCY-2026-11-25.md, and the fix commits' own messages.
- At `71468cc5`: `ReleaseKeys.Trusted` holds only a commented example; `.github/security-advisories.json` records no
  advisories; the figures in section 2, by MODULE-ROLLOUT-PLAN.md's commands; TRACEABILITY.md's verdicts, 173 Done and
  10 Blocked.

From GitHub, on 18 November 2026:

- Releases and tags: none. Open issues: none. Open pull requests at `31eb025f`: Dependabot's #362 and #367 to #370 (.NET 11), merged on 19 November.
- CI on the candidate: run #1215 (44242861292, `31eb025f`, a push to `main`), with six jobs, all passed.
  - The .NET job (134594673331) printed `total: 12473, failed: 0, succeeded: 12463, skipped: 10, duration: 39m 58s`.
  - Its test step ran from 05:40 to 06:20 UTC, and the end-to-end tests took 38 min 46 s.
- CI on `main` since 16 November: #1194, #1195, #1196, #1197, #1203, #1213 and #1215 passed. #1210 (44225819854,
  `d8955eed`) failed at the package audit and the patch windows, on GHSA-fc5q-39xc-vjpf.
- On the pull request of #377:
  - Run 44136025766 on `0043849c`: the end-to-end tests stopped at 1 h 00 min 01 s, and `GstComplianceTests` failed
    at 18:47 UTC.
  - Run 44154024477 on `0a01ec87`: the .NET tests passed, with the end-to-end tests taking 35 min.
- Security audit: run #29 (44262097984), 18 November, on `31eb025f`, passed. Load test: run #41 (43778619774), 16
  November, on `381fa7c3`, passed. Run #47 (46338724113), 30 November, on `a9c22859`, passed: "OPD visit and token"
  687 requests, none failed. Run #48 (47732401653), 7 December, on `86ebf7e3`, failed: 690 requests, 686 failed,
  "Failed requests by status: 400: 686". Run #49 (48920362530), 12 December, on #489 at `0f1ecac2`: 293, 290 failed,
  all 400. Run #51 (48930848747), 12 December, on #489 at `e3acf800`, with `f9e19433`: 264, none failed. Run #52
  (48936675225), 12 December, on #489 at `cefe9cd9`: 309, none failed.
- CodeQL on the candidate: run #1138 (44242861427). Its jobs' summaries: C# (134594674102) 12 findings, 0 high or
  critical, 1 suppressed; TypeScript (134594673897) 4 findings, 0 high or critical, 2 suppressed; Actions
  (134594674049) none. Each says "The results are not uploaded to code scanning".

From the repository, at `31eb025f`:

- `src/shared/HyFib.HealthCare360.WindowsInterop/Updates/ReleaseKeys.cs`: `Trusted` holds only a commented example.
- `.github/security-advisories.json`: no advisories. `src/web/pnpm-workspace.yaml`: `auditConfig.ignoreGhsas` holds
  GHSA-fc5q-39xc-vjpf, with its reason and 2 December.
- TRACEABILITY.md's summary: 183 requirements, 173 Done, 10 Blocked. ASVS-L2.md: 130 Met, 61 Partial, 8 Gap, 54 N/A,
  assessed on 30 September.
- The figures in section 2: the commands in MODULE-ROLLOUT-PLAN.md's appendix, run at the candidate.
- `docs/security/roles.json`: 24 of the 32 roles read visits by default (`visits.read`); 2 of them,
  SuperAdmin and HospitalAdmin, may open restricted records (`patients.restricted.read`).
- `git log --merges 31cae7c0..31eb025f`: pull requests #363 to #379.

The code review (section 1.1), at `31eb025f`:

- Four reviewers each read one area's code and tests: medication (Clinical, Pharmacy, Inpatient, Supply chain),
  the laboratory (Diagnostics and the laboratory integrations), identity and access (Patients, Privacy, the Platform's
  identity, authorization and auditing, the portal, ABDM), and billing (Billing, payments, Tally, GST).
- The author of this report traced each blocker and high finding again, at the lines given.
- The reviewers also listed what they did not reach. These parts were not reviewed:
  - medicines given outside the medication chart (emergency, theatre, dialysis, chemotherapy, blood);
  - QC internals, EQAS, outsourcing, and the lab agent's authentication;
  - FHIR and SMART token issuance, and ABDM's receiving side;
  - acquirer settlement matching, chargebacks, PM-JAY, doctors' fees and TDS.
