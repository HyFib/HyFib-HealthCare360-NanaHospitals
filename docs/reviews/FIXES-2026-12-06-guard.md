# The restricted-record guard's baseline, reviewed

6 December 2026. `PatientAccessGuardTests` came with PR #452 ([FIXES-2026-12-05.md](FIXES-2026-12-05.md)). It reads each
staff endpoint's compiled code. An endpoint that addresses a patient's record must reach the restricted-record guard
(`PatientAccessGuard`, e.g. `EnsureCanOpenAsync`), in its handler or in an endpoint filter around it, or be listed in
`PatientAccessGuardTests.Lists.cs`: in `NeedsNoCheck`, with why it need not (4 endpoints), or in `Unchecked`, a
baseline of 280 accepted without review. This round reviewed the 280 one by one. It follows
[FIXES-2026-12-06.md](FIXES-2026-12-06.md) on the same branch, from `1151eb02`, and takes PR #454's task actions as
the pattern: one place finds the record and checks it, and an integration test shows the refusal, break-the-glass and
the permission.

One session decided each endpoint and wrote or checked every change. Subagents, each in a worktree of its own,
drafted the changes and tests of the OT, the laboratory, physiotherapy, the wards and nursing, billing, the blood bank
and dialysis, CRM and feedback, insurance with video consultations and remote monitoring, dietary and medical records,
and ABDM and CSSD. The session read each diff, ran each module's tests itself without and with the change, and made
each commit. No person has reviewed the changes yet.

## Summary

- **The baseline is gone.** Of the 280:
  - **82 endpoints now check**, each with an integration test of the refusal (403 `patient.restricted`, nothing
    changed), of break-the-glass, and of the permission;
  - **6 pages now show a restricted patient by the initials**, as patient search does, so they no longer address the
    record: an ABHA share, a CSSD recall, two of the dietary orders' pages, and the downtime UHID and number registers;
  - **11 were found not to address a record** once the test told a generic method's instantiations apart (`4fb966e6`);
  - **113 need no check**, each listed in `NeedsNoCheck` with a reason that names the code that makes it safe;
  - **68 are left to the hospital**, below.

  `Unchecked` is removed. A new test fails if SECURITY.md does not name each endpoint left to the hospital, or names
  one that is not.
- **68 cases are the hospital's to decide.** Each acts for a restricted (VIP) patient, or names them, for staff who work
  on every patient from a list or a search, which mostly shows such a patient by the initials: checking a patient in,
  the OPD queue, a ward accepting a transfer, the tube labels the phlebotomist prints, the OT coordinator's schedule,
  the meals the kitchen serves, the blood bank issuing a unit. A check would stop most of these roles from doing it for
  such a patient at all. Each is in `NeedsNoCheck`, marked `Undecided`, and named in SECURITY.md (Restricted records,
  "Left to the hospital"). Section 3, item 16, asks the hospital to decide them.
- **What changes for staff.** Where the guard was added, the roles that may neither open a restricted record nor break
  the glass can no longer do these actions for a restricted patient: the front office, lab technicians and
  pathologists, pharmacists, the OT coordinator, physiotherapists, cashiers and billing, the medical records officer,
  the CRM executive, the blood bank officer, the dialysis technician, and the insurance desk. Each was already refused
  the page the action is on, so no screen they use changes. SECURITY.md section 3, item 16, lists what each loses.
- **Each guard was proved test-first.** Each module's new tests failed on the code without the guard, every case, and
  pass with it. The module's existing suites pass with it, and so do every unit-test project and the existing
  integration tests that make a record restricted ("Proof").
- **CI's first run stopped at the test step's 60-minute limit.** The new tests waited to sign in, and a dietary test
  failed after dinner time in India; both are fixed. Main's integration tests alone take 55 of the 60 minutes, so the
  step now has 90, a change to CI for the reviewer to keep or not. The second run finished in time with one test
  failed, the ward round's: it read the round of the doctor every test shares, and a round lists 200 patients. The test
  now has a consultant of its own ("Proof").
- **The test's walk was fixed twice.** It follows a filter class made for each request (`AddEndpointFilter<T>()`, or a
  filter factory), with a self-test (`e73ca57f`). It tells a generic method's instantiations apart (`4fb966e6`): it kept
  one finding for all of them, so what an endpoint was found to read depended on the order the endpoints were read. A
  test now reads them in reverse and requires the same findings.
- **Still open:** two blind spots of the test, each with endpoints that do not check today (a patient named in the
  query string; a change applied when its approval is given), and what the review found in passing ("Still open").
  The approvals and the query string were closed on 9 December 2026 ("Still open").

## How each endpoint was decided

Each handler was read down to the database, with the screen that calls it and the roles that hold its permission by
default (`docs/security/roles.json`). By default only the hospital administrator (and the super administrator) may
open a restricted record (`patients.restricted.read`), and only doctors and nurses may break the glass
(`patients.break_glass`).

- **It checks** when it shows or changes clinical or identifying data of a record that may be restricted, and each role
  that holds its permission has a way in, or reaches it only from a page that already checks: the record's own page,
  or the page of a sibling action that checks. The check sits where its module's other checks are: in the service that
  finds the record, as `TaskService.ReachAsync` does, or in one endpoint filter, as the OT's bookings do
  (`OtBookingAccess.ForThoseWhoMayOpen`).
- **It need not check** when the link to the patient is incidental (it answers with ids, numbers or counts), it shows
  only the caller's own data, it masks a restricted patient by its own check (`HiddenNamesAsync`,
  `WithheldChartsAsync`), or it meets the record only on the way to what it changes: a bed, a vehicle, a package, a
  schedule. Its reason says which, and names the code.
- **It is left to the hospital** when a role with no way in does it for a restricted patient from a list or a search
  that masks them, so a check would stop that role from doing it at all, or when the code or a test says that serving
  the patient masked is by design. The lists that mask such a patient keep what the work needs: "The token, bed, UHID
  and safety flags stay, so the patient is still seen to" (SECURITY.md, Restricted records).
  `SpecialtyCareListPrivacyTests` has the doctor and the blood bank officer issue blood to a VIP without opening the
  record.
- **A page that names patients**, where refusing would be wrong (a register, a recall, a meal plan), now shows a
  restricted patient by the initials, as patient search does, with a test.

## The commits

One commit per module, in the order made, then the report and the fixes CI's runs called for. "Guarded" counts the
endpoints that now check; "Masked" the pages that now show initials and so left the list; the last two columns count
the entries added to `NeedsNoCheck`.

| Commit | Module | Guarded | Masked | Need no check | Left to the hospital | Tests |
|---|---|---|---|---|---|---|
| `e73ca57f` | The test: a filter class made per request | | | | | `PatientAccessGuardTests` (self-test) |
| `4bc13dd1` | Pharmacy | 5 | | 1 | | `PharmacyActionsOnRestrictedRecordTests` (5) |
| `4fb966e6` | The test: a generic method's instantiations | 11 found not to address a record | | | | `PatientAccessGuardTests` (reads in reverse) |
| `a4b47723` | Doctor fees | | | 6 | | |
| `d02a57ba` | Canteen | | | 3 | | |
| `7272696f` | Health checkups | | | 1 | | |
| `4353cae9` | SMART apps | | | 1 | | |
| `6708b2e0` | Ambulance | | | 1 | | |
| `845fc82f` | Doctors' handovers, vitals preview | | | 3 | | |
| `4aece7a0` | Beds | | | | 1 | |
| `0a000c35` | Physiotherapy | 5 | | 1 | 4 | `PhysioActionsOnRestrictedRecordTests` (5) |
| `ee7a4b0a` | OPD queue | | | | 6 | |
| `14418262` | Front office | | | 4 | 1 | |
| `76c27151` | Mortuary | | | | 1 | |
| `7f85f60b` | IDSP | | | 2 | | |
| `836950a3` | Privacy office | | | 8 | | |
| `b1fe6377` | Scheduling | | | 18 | | |
| `cff49557` | Laboratory | 6 | | 1 | 5 | `LabActionsOnRestrictedRecordTests` (7) |
| `7617866a` | Quality | | | 17 | | |
| `bcd5c1cc` | OT | 22 | | | 5 | `OtActionsOnRestrictedRecordTests` (22) |
| `c4a50cad` | Patients: registering, the downtime UHID register | | 1 | 2 | | `DowntimeRegisterPrivacyTests` (1) |
| `c2e44b6e` | Downtime: the visit number register | | 1 | 2 | | `DowntimeRegisterPrivacyTests` (1) |
| `5492c1d7` | Visits | | | | 3 | `VisitCancelApprovalTests` (1 added: a cancel request names a restricted patient by the initials) |
| `be635dd7` | Wards (inpatient) | 9 | | | 4 | `InpatientActionsOnRestrictedRecordTests` (9) |
| `4cc6c6f9` | Nursing | 1 | | | | `NursingActionsOnRestrictedRecordTests` (1) |
| `4b13fd03` | Billing | 3 | | 17 | 3 | `BillingActionsOnRestrictedRecordTests` (3) |
| `ce901722` | ABDM | | 1 | 1 | 1 | `AbdmActionsOnRestrictedRecordTests` (1) |
| `e950617c` | CSSD | | 1 | 4 | 1 | `CssdActionsOnRestrictedRecordTests` (1) |
| `fc6c4f5a` | Dietary | | 2 | 1 | 4 | `DietaryActionsOnRestrictedRecordTests` (1) |
| `51333d72` | Medical records | 2 | | | 3 | `MrdActionsOnRestrictedRecordTests` (2) |
| `8135367b` | CRM | 4 | | 5 | 3 | `CrmActionsOnRestrictedRecordTests` (5) |
| `094f001e` | Feedback | 1 | | 2 | 3 | `FeedbackActionsOnRestrictedRecordTests` (1) |
| `31f96aef` | Blood bank | 7 | | 5 | 7 | `BloodBankActionsOnRestrictedRecordTests` (7); in `BloodCrossMatchWindowAndReactionHoldTests` the nurse now breaks the glass before trying to start the held unit for a restricted patient |
| `94e6be9f` | Dialysis | 9 | | 3 | 1 | `DialysisActionsOnRestrictedRecordTests` (9) |
| `e73bbbb9` | Insurance | 1 | | 2 | 4 | `InsuranceActionsOnRestrictedRecordTests` (1) |
| `58d5692a` | Remote monitoring | 5 | | 2 | 4 | `RpmActionsOnRestrictedRecordTests` (5) |
| `e7e0bf58` | Video consultations | 2 | | | 4 | `TelehealthActionsOnRestrictedRecordTests` (2) |
| `dbbeb903` | The baseline removed, this report | | | | | `PatientAccessGuardTests` (SECURITY.md names each left) |
| `482b4337` | The ward round's query tests, which CI's build found broken ("Proof") | | | | | `WardRoundQueryTests` (the Inpatient module's unit tests) |
| `4cd816b7` | The new tests' sign-ins, which made CI's run time out ("Proof") | | | | | `RestrictedRecordActors`, `PhysioActionsOnRestrictedRecordTests`, `BloodBankActionsOnRestrictedRecordTests`; `HospitalServer.CreateStaffAccountAsync` returns the account signed in |
| `1763646b` | The dietary test, which failed after dinner time in India ("Proof") | | | | | `DietaryActionsOnRestrictedRecordTests` |
| `a7267d07` | CI's test step given 90 minutes ("Proof") | | | | | |
| `9e536da9` | The ward round test, which failed on CI's second run ("Proof") | | | | | `WardRoundTests` |
| | **Total** | **82** | **6** | **113** | **68** | |

Each commit's message names the endpoints that gained the check or were listed, and why. The lab's seven cases cover
six endpoints: assigning an analyser's result is checked for the tube's patient too. CRM's fifth case is the audience
preview of a campaign, which now names a restricted patient by the initials; it is a POST, so it is listed as needing
no check rather than leaving the list.

## Proof

Each module's new tests were run on the code without its change (its `src` reverted, the tests kept), then with it,
with the module's existing suites. The commits made together were proved together.

| Commits | Without the change | With it |
|---|---|---|
| Pharmacy | 5 of 5 failed | 29 tests pass, the 5 among them |
| Laboratory | each of the 7 failed on the refusal | 19 tests pass, the 7 among them; so do the 46 tests that assign an analyser's result |
| OT and physiotherapy | 27 of 27 failed | 32 tests pass, the 27 among them; so do 56 tests of the OT's and the list-privacy suites |
| Downtime registers and visits | 3 of 3 failed | 60 tests pass, the 3 among them |
| Wards and nursing | 10 of 10 failed | 57 tests pass, the 10 among them |
| Billing, ABDM, CSSD, dietary, medical records, CRM, feedback | 14 of 14 failed | 121 tests pass, the 14 among them |
| Blood bank, dialysis, insurance, remote monitoring, video consultations | 24 of 24 failed | 137 of 149 tests pass, the 24 among them; the other 12 are `TelehealthGuestRejoinTests`, which fail in this container without this round's change too, and pass on CI ("Still open") |
| All of this round's tests, at the last module commit (`e7e0bf58`) | | 120 of 120 pass, in 22 classes: the 19 this round added, the two suites it changed (`VisitCancelApprovalTests`, `BloodCrossMatchWindowAndReactionHoldTests`), and `TaskActionsOnRestrictedRecordTests` |

The refusals failed with 200, 201, 202 or 204 where 403 `patient.restricted` was expected; the masks failed with the full
name where the initials were expected.

`dotnet test --project tests/HyFib.HealthCare360.ArchitectureTests -c Release` passes with this commit: 217 tests, none
failed or skipped. The new test was seen to fail on a route SECURITY.md leaves out and on one it names that is not left
to the hospital. No route's permission changed (the 22 permission lines this round touched keep their permissions), so
`serverAccess.json`, `roles.json` and `ROLES.md` were not regenerated: `RolesInventoryTests` and
`StaffAccessFixtureTests` (6 of 6) pass with them as they are.

CI's build of the PR found a test this round had broken: `WardRoundQueryTests`, in the Inpatient module's unit tests,
built the early warning service without the guard that `4cc6c6f9` gave it (CS7036). The modules' unit-test projects
had not been built here. `482b4337` passes the guard. Then, at it, these were run here:

- **The 19 modules' unit-test projects, `Platform.Tests` and `Integrations.Tests`:** 13,794 tests. 13,783 pass, and 11
  are skipped: Windows features, a browser not installed here, and a check that cannot fail when run as root. The six
  restore tests of `Platform.Tests` failed at first, while PostgreSQL was down after the container restarted, and pass
  once it was started.
- **The 61 integration test classes that came before this round and make a record restricted**, which the new checks
  could have refused. They were found by what makes one: a VIP flag, a sensitive category, or a diagnosis or procedure
  code that puts the record in one. This round changed none of them: 289 of 289 pass.
- **`ArchitectureTests`:** 217 of 217 pass.

`Desktop.Tests` and `LabAgent.Tests` build only on Windows. Neither they, `Setup.Tests` nor `LoadTest.Tests` reference
a server module.

CI's first run of the tests, at `482b4337`, stopped at the test step's 60-minute limit with one test failed. Each of
the three causes is fixed:

- **The new tests waited to sign in.** The integration tests run one at a time. This round's made some 240 new
  accounts, and each signed in where the test server's requests share an address, which allows ten sign-ins a minute:
  past the tenth, each waited for the next minute. Here the 22 classes took 27m52s. `4cd816b7` uses the session that
  setting an account's password opens (`HospitalServer.CreateStaffAccountAsync` now returns the account signed in, from
  the test's own address), and the physiotherapy and blood bank tests make their physiotherapist and blood bank officer
  once a test, where the action needs one. A test's sign-ins and witnesses' confirmations now come to ten at most, the
  OT handover's, all from its own address, so none waits; a witness's confirmation past the tenth would be refused, not
  delayed. The 22 classes then took 6m25s here, 120 of 120 passing. Two of their tests still waited a minute for the
  shared address, as they can on main: `BloodCrossMatchWindowAndReactionHoldTests` signs a new blood bank officer in
  there in each test, and the CSSD technician's account is made there on first use.
- **The dietary test failed after dinner time in India.** It read today's meal plan, and a day's plan adds no round
  whose time has passed: after 19:30 India time, when the normal diet's last round (dinner) is served, it had no meals
  for the patient (`meals should not be empty`; CI ran it at 20:01). Run here at `fa7f9c58` at 21:03 India time, it
  failed the same way. `1763646b` reads tomorrow's plan, as `DietProductionTests` and `MealsAfterTransferTests` do.
- **The limit itself.** Main's integration tests took 53m27s and 55m16s on CI that day (2,103 and 2,122 tests), and a
  run that crosses midnight in India waits up to 7 minutes more. This round adds 120 tests, about 5 minutes on CI.
  `a7267d07` gives the test step 90 minutes, and its comment the figures. A hung run still fails long before the
  runner's six hours. It is a change to CI, for the reviewer to keep or not.

CI's second run, at `91636336`, finished in time: the integration tests took 46m59s, 2,211 of 2,221 passing and 9
skipped. One failed: `WardRoundTests`, whose patient was not on the doctor's round (`Sequence contains no matching
element`). A round lists at most 200 of a doctor's patients, those admitted first (`WardRoundQueries`), and the test
admitted its patient, the newest, under the seeded doctor, in whose care other tests leave theirs. This round's tests
leave 23 there: 14 of the ward actions', 6 of the blood bank's, 2 of the nursing escalation's and 1 of the dietary
test's. No commit of this round changes the round or what it calls. Run here at `91636336`, the test passes alone, and
fails the same way, at the same line, after 200 patients are admitted under that doctor. `9e536da9` admits the patient
under a consultant of the test's own, and the doctor opens that consultant's round, as a doctor covering for a colleague
does: after the same 200, it passes. The round's limit, seen from the ward, is in "Found in passing".

## Left to the hospital

SECURITY.md (Restricted records, "Left to the hospital") names the 68 by desk, with what a check would stop, and the
last commit's message lists them. Since 9 December 2026 it names four more, found in the query string: the list of a
patient's insurance policies and the exports of the pharmacy's three statutory registers ("Still open"). By desk, as
reviewed on 6 December:

| Desk | Endpoints |
|---|---|
| Front office (check-in, visit cancel and complete, admitting, reserving a bed, a visitor's pass) | 6 |
| OPD queue (call, skip, requeue, start, complete) | 6 |
| Wards (accepting, declining and cancelling a transfer) | 3 |
| Laboratory (an order at the counter, drawing tubes and their labels, rejecting a tube or asking for a new one) | 5 |
| OT coordinator (booking, scheduling, postponing, cancelling, receiving a patient) | 5 |
| Physiotherapy (referring, and moving, recording and closing a session from the worklist) | 4 |
| Mortuary (the cold-storage slots) | 1 |
| Billing (a payment link, a chargeback's loss, money the gateway took) | 3 |
| ABHA scan and share (marking a share done) | 1 |
| CSSD (the patient a pack was used on) | 1 |
| Dietary (ordering, reviewing and stopping a diet; a meal delivered) | 4 |
| Medical records (asking for, cancelling and returning a paper chart) | 3 |
| CRM (a follow-up call, a lead linked to a patient, a marketing opt-out) | 3 |
| Complaints and feedback (opening and registering a complaint, phoned-in feedback) | 3 |
| Blood bank (asking for blood, emergency release, issuing, a reaction, a return, classifying and closing a reaction) | 7 |
| Dialysis (booking a session) | 1 |
| Insurance (a policy's full number; recording, changing and verifying a policy) | 4 |
| Video consultations (booking, calling off, sending the link again, ending a call) | 4 |
| Remote monitoring (enrolling, a reading, acknowledging and resolving an alert) | 4 |
| **Total** | **68** |

Two need a word more:

- **The blood bank end to end.** The tests have the doctor and the blood bank officer issue blood to a VIP, take a
  reaction and take the unit back without opening the record (`SpecialtyCareListPrivacyTests`). Grouping and
  cross-matching the sample, authorising a single sample and cancelling the request now check, as opening the request
  already did. If the blood bank is to serve such a patient end to end, those and the request's page must give way too.
- **Remote monitoring's alerts.** The doctors and nurses who work the alert queue may break the glass. A check there
  would ask them to break it first, not stop them.

## Still open

### The test's blind spots

- **A patient named in the query string.** The test sees a record named in the route or in a change's body, not in the
  query string. The list of a patient's insurance policies (`GET /api/v1/insurance/policies?patientId=`) shows a
  restricted patient's policies (payer, member id, holder's name, validity, sum insured, verification notes) to billing
  and the insurance desk, though opening one of them by its id now checks; the search by policy number
  (`GET /api/v1/insurance/policies/search`) shows the same to whoever has the number. The test's own walk, run by a
  scratch test (not committed) over the ids the query string carries, finds 28 GETs that read a patient's record that
  way and neither check nor withhold: 3 name the patient; 6 name a record that may be a patient's (an RPM enrolment's
  devices, a visit's or stay's tariff quote, a bill's payment links, an admission's invasive devices, an incident's
  CAPAs and MVPI reviews); 19 filter a list by a store, a ward, a department, a theatre, a doctor, a CSSD load, a form
  or a user. Besides the policies, the two that name the patient say little: the beds the patient may be given say only
  which wards may take them, and the feedback list gives ratings without the comment or the name. No change that reads a
  patient's record takes an id from the query string without the check.

  *Closed on 9 December 2026.* The test now sees the ids the query string gives: each `Guid`, or array of them, that a
  handler takes and that neither the route nor a body, form, header or the services give, as minimal APIs bind such a
  parameter from the query string, and those of an `[AsParameters]` object (`PatientAccessGuardTests.QueryIds`, with a
  self-test). It found the same 28 GETs, each decided as above ("How each endpoint was decided"):
  - **One now shows a restricted patient by the initials.** The day's narcotic account on screen (Form 3H,
    `GET /api/v1/pharmacy/ndps/daily`) named every patient in full to the pharmacist, though the registers on screen
    beside it show a restricted patient by the initials. It now does the same, the UHID kept
    (`PharmacyRestrictedNameTests`).
  - **23 need no check**, each listed with why: they answer with counts, ids, numbers or the price of a service, or mask
    a restricted patient by their own check (the downtime sheet, the HAI device register, the MvPI reports by the
    initials the form carries). The beds a patient may be given and the feedback list are among them.
  - **Four are left to the hospital**, and SECURITY.md names them. The list of a patient's policies is read from the
    policies page by billing and the insurance desk (and may be by the front office, the cashiers and the accountant)
    for a patient picked in the patient search, as the four insurance actions already left to the hospital are; of the
    roles that read policies only the administrator may open a restricted record, so a check would stop the others
    from seeing such a patient's policies at all. The exports of the pharmacy's three statutory registers (the
    controlled-drug register, the Schedule H register and Form 3H) name every patient in full for the drug inspector, by
    design (`RegisterEndpoints`, `PharmacyRestrictedNameTests`), though the registers on screen show a restricted
    patient by the initials; a check would stop the pharmacists from exporting a register at all.

  The search by policy number takes a number, not an id, so the test still does not see it. It finds the same policies
  for the insurance desk, billing and the accountant from the same page, and goes with the list.
- **A change applied when its approval is given.** The approvals inbox applies a change asked for elsewhere through
  `IApprovalAction`, which the modules implement in 59 files, so the test does not follow it. Deciding checks only the
  approver's permission (`ApprovalService`). The interface asks each action to check again what asking checked, and
  says a refusal about the checker, such as a record they may not open, leaves the request waiting; which actions do so
  for a restricted record is not known. Two do not: approving a lab report's correction (`LabAmendmentApproval`,
  `LabReportService.AmendApprovedAsync`) and approving a discharge (`DischargeService.ApplyApprovedAsync`) change a
  restricted patient's record without the check that asking for them has.

  *Closed on 9 December 2026.* The test now reads each approval's action as it reads an endpoint's handler, and fails
  one that reads or changes a patient's record without the check, unless `ApprovalsNeedNoCheck` lists it with why it
  need not. It found 36 kinds that did so. In 28 of them an approver the record refuses changed a restricted patient's
  record, these two among them (the discharges are two kinds, absconded and expired pending post-mortem). Each now
  checks where the change is made, as asking checks, with an integration test: such an approver gets 403
  `patient.restricted`, the request stays waiting and nothing changes; once they break the glass the change is made.
  The 29th, lifting the restriction itself, checks too, though only those who may open a restricted record approve it.
  Seven are listed with why they need not; two of them are asked from endpoints left to the hospital (lowering a
  transfusion reaction, cancelling a visit the doctor has started). SECURITY.md (Restricted records) names the 28.
- **A check on one path counts as a check.** Issuing a paper chart (`POST /api/v1/mrd/record-requests/{id}/issue`)
  checks only when the copy holds documents (`RecordCopyService.IssueAsync`). Issuing the paper chart itself is the case
  of asking for it and returning it, which are left to the hospital.
- **Records the test cannot tie to a patient.** Receiving tubes by barcode (`POST /api/v1/lab/samples/receive`) names
  them by strings, and sending an outsourced test (`POST /api/v1/lab/outsourcing/items/{itemId}/send`) works on an
  order's item, which carries no `PatientId` of its own. Neither answer names the patient.

### Found in passing

- **The ward round says nothing of the patients past its 200th.** It lists a doctor's patients, or a department's
  (`?departmentId=`), admitted first, at most 200 (`WardRoundQueries.Limit`). Past that, the newest admissions, those
  likeliest to need seeing first, are left off with nothing on the page to say so. The tests meet it first: eight other
  checks read the seeded doctor's round, in `WardCareTests` and `InpatientJourneyTests`. They passed on CI, as they run
  earlier, but each patient a test leaves in that doctor's care brings them nearer to failing as `WardRoundTests` did,
  on main as on this branch.
- **A transfer's reason goes out by UHID.** Asking for a transfer notifies every holder of `nursing.in_charge` in the
  facility (by default the hospital administrator; in practice the ward in-charges the hospital names) with the UHID,
  the wards and the reason (`TransferService.RequestAsync`). The transfer list leaves the reason out for a restricted
  patient; the notification does not. Like the critical-value alerts of 5 December, a text sent outside an endpoint's
  answer is out of the test's reach. *Closed on 9 December 2026:* for a restricted record, one merged into a restricted
  record, or one in a sensitive category, the message leaves the reason out, as the list does for a nurse in charge who
  may not open it; the UHID, the wards and the bed stay (`WardListPrivacyTests`).
- **A duplicate merged into a restricted record was not restricted.** Diagnostics keeps a duplicate's tubes, results
  and reports under its own id after a merge, and the guard judged them by the duplicate alone
  (`PatientAccessGuard.EnsureCanOpenAsync`), so the bench entered and verified a result held there for a user who may not
  open the record kept. Patient names followed the merge (`HiddenNamesAsync`); the checks did not. *Closed on
  9 December 2026:* whether a patient is restricted is decided in one place in the guard (`RestrictedAsync`), which
  follows the merge links to the record kept for its checks, its work lists and its names alike; break-the-glass on the
  record kept, or on the duplicate, opens it. A merge into an unrestricted record changes nothing
  (`RestrictedMergeTests`).
- **`TelehealthGuestRejoinTests` fails in the Linux container this round ran in**: 12 of its 13 tests, on `e73bbbb9`
  before this round's video-consultation change, and the same with it. Each stops where the guest joins the call:
  "Failed to invoke 'JoinAsGuest' because user is unauthorized". On `689f3ff1`, main's merge of PR #453, which the
  branch starts from, the same 12 fail there on the same refusal, and no commit of this branch since changes the
  video-consultation module, the server's host or those tests. CI's .NET job, on Windows, runs the whole suite with
  PostgreSQL, these tests among them, and passed on main (`86ebf7e3`), so the refusal is particular to that container:
  nothing shows a guest refused elsewhere. Why it happens there is not known; the hub class is marked
  `[AllowAnonymous]`.

## How to reproduce

The integration tests need PostgreSQL 16, and `HC360_TEST_DATABASE` names a server where they may create and drop
databases.

```
dotnet test --project tests/HyFib.HealthCare360.ArchitectureTests -c Release
dotnet test --project tests/HyFib.HealthCare360.IntegrationTests -c Release -- \
  --filter-class HyFib.HealthCare360.IntegrationTests.OtActionsOnRestrictedRecordTests
```

Each module's tests are the classes the table above names. A change reverted: reverse what its commit changed under
`src`, run its tests, and put `src` back.

```
git diff <commit>^ <commit> -- src | git apply -R
git checkout HEAD -- src
```
