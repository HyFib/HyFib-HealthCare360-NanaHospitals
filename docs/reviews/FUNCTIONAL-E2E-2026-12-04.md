# End-to-end functional test, 4 December 2026

This tests HC360 as a hospital uses it. The product code is as at `6ecb348f`: the later commits on this branch add only
tests, test harnesses and reports, and a lint setting that reads the harnesses as Node scripts. The real staff app and
patient portal ran in Chromium against the real server, PostgreSQL and Redis, and each member of staff signed in with
their own role. Each journey started from an empty database that the server migrated and seeded, on an instance with a
clock of its own. Every file then ran a second time, again from an empty database. Each step was judged by what it left
behind (the database, the audit trail, the queued messages and the printed documents), not only by what the screen
said.

_Added on 5 December 2026:_ the hospital answered both questions under "Next steps" yes. Both are built, and the
runs after them are in "5 December 2026: the two decisions, built and proved", at the end. Each statement here that
the section supersedes is marked where it stands.

_Added later on 5 December 2026:_ the five new defects (N1, N2, N4, N5 and N7) and the code review's defects that these
journeys reproduce are fixed. [FIXES-2026-12-05.md](FIXES-2026-12-05.md) says how.

Claude only: 5 agents each wrote and ran one journey. The session read every spec and every failure, and rewrote the
tests that were weak or that drove the step under test through the API. 3 more agents, independent of them, then tried
to refute every failure: one reproduced the new defects on an instance of its own, one looked for flaws in the tests,
and one checked what the requirements ask. Bugs planted in separate builds checked that the suite fails when it should.
The suite is in `src/web/e2e/journeys/`, and `src/web/e2e/README.md` says how to run it.

## Summary

- **Both release-1 journeys pass end to end through the screens** (SRS §9): register → appointment → consultation → lab
  → pharmacy → bill, and admission → bed → charges → discharge bill → insurance claim. Some of the insurance steps
  were arranged through the API (see "Not covered"). Casualty → triage → medico-legal case → admission passes too, as
  do sign-in to the portal by mobile code and the patient's documents with their PDFs. Booking and paying online on the
  portal works, but the patient is never shown that it did (N5).
- **73 scenarios ran twice each: 57 passed both times and 16 failed both times.** No scenario passed in one run and
  failed in the other. Every failure is a defect in the product, and three independent refuters found each one real.
- **Five new defects, all in the screens.** The police intimation for a medico-legal case cannot be printed (N7, high).
  After booking and paying on the portal, the patient is shown nothing (N5, medium). Three are low: "Check in now"
  after a desk booking does not check the patient in (N1), the first "Check safety" on a new prescription shows no
  result (N2), and billing at `/lab` sees an empty page, not a refusal (N4).
- **Six of the code review's defects reproduce through the screens.** These are medication-safety-1 (the dose parser),
  -3 (weekly methotrexate charted again the same day), -4 (amoxicillin reaches a patient with penicillin anaphylaxis, by
  an SOS dose and by a ward indent) and -6 (the 8 pm dose charted at 7:50 am), and platform-integrity-1 and -2 (the
  merge). diagnostics-03 reproduces only through the API, because the screen refuses the sheet. medication-safety-2
  does not reproduce: the server works out the doses per day from the interval when it saves the line.
- **The suite fails when it should.** With the break-glass audit entry removed, both break-glass tests fail at the audit
  check, and the test without break-glass still passes. With the expiry order reversed in the browser's batch
  allocator, the OPD journey fails at the batch it dispenses. With the same reversal in the server's allocator instead,
  nothing fails, because the screens never ask the server to choose a batch. _Since 5 December the server checks
  every batch the screens name, and refuses the browser's wrong batch before the sale (see the section of that
  date)._

## How it was done

1. **The stack.**
   - One instance per journey: a server run from a published Release build, with a PostgreSQL 16 cluster and a Redis 7
     of its own, on Linux with 4 cores and 15 GB.
   - The server and its database read the time from the instance's clock file (libfaketime). A journey can move its
     hospital's clock past midnight without moving another's.
   - Chromium (Chrome for Testing 158) through Playwright 1.65.
   - The build targets .NET 10 and ran on .NET 11 (`DOTNET_ROLL_FORWARD=Major`).
   - The README lists where this differs from a hospital's server: Linux rather than Windows, Chromium rather than Edge
     for PDFs, no SMS gateway, and settings for a test machine.
2. **Scenarios.** They come from the SRS acceptance criteria, in order of harm to patients and money.
   - First the release-1 journeys, a portal booking paid online, and casualty to admission.
   - Then the rules that protect patients and money: dose and allergy checks, restricted records, role refusals,
     double submits, midnight edges, and the code review's confirmed defects.
3. **Driving and judging.**
   - The step under test always goes through the screens, as the role that does it.
   - What a test needs beforehand may be arranged through the API, never through SQL.
   - Each step is then judged in four places: the database, the audit trail (who, what, which patient), the outbox
     (the message queued for the patient), and the printed text of slips, bills and PDFs. QR codes are decoded and
     followed.
   - Every 5xx answer and page error is attached to its test, and the server's error log is kept for each file.
4. **Twice, from empty.** `run.mjs` runs each file on an instance fresh from an empty database, then the whole journey
   again.
5. **Review by the session.** The session read all 22 spec files and every failure, with its screenshot and evidence.
   It made 9 corrections, and the refuters' findings led to 6 more (see "Corrections in review").
6. **Refutation.** Every failure went to 3 agents, each with one lens:
   - reproducing each new defect on an instance of its own;
   - whether the test is correct;
   - what the requirement asks, and how severe the defect is.

   A defect stands when 2 of the 3 find it real.

7. **Planted bugs.** Each planted bug went into a build of its own, and the journey that should catch it ran against
   that build. Two went into the server. A third went into the staff app, because the first could not be reached from
   the screens.
8. **The API journeys.** The integration tests' `OutpatientJourneyTests`, `PatientPipelineTests` and
   `InpatientJourneyTests` ran on the same code, for comparison.

## Results

| Journey   | File              | Tests  | Run 1                    | Run 2                    |
| --------- | ----------------- | ------ | ------------------------ | ------------------------ |
| opd       | `journey`         | 1      | 1 passed                 | 1 passed                 |
| opd       | `walkin`          | 1      | 1 passed                 | 1 passed                 |
| opd       | `returning`       | 2      | 2 passed                 | 2 passed                 |
| opd       | `booking-checkin` | 1      | **1 failed**             | **1 failed**             |
| portal    | `signin`          | 3      | 3 passed                 | 3 passed                 |
| portal    | `signin-expiry`   | 2      | 2 passed                 | 2 passed                 |
| portal    | `signin-limits`   | 1      | 1 passed                 | 1 passed                 |
| portal    | `documents`       | 3      | 3 passed                 | 3 passed                 |
| portal    | `booking`         | 2      | 1 passed, **1 failed**   | 1 passed, **1 failed**   |
| casualty  | `journey`         | 3      | 1 passed, **2 failed**   | 1 passed, **2 failed**   |
| casualty  | `dispositions`    | 3      | 3 passed                 | 3 passed                 |
| casualty  | `merge`           | 3      | **3 failed**             | **3 failed**             |
| inpatient | `ip-journey`      | 1      | 1 passed                 | 1 passed                 |
| inpatient | `bed-days`        | 2      | 2 passed                 | 2 passed                 |
| inpatient | `insurance`       | 1      | 1 passed                 | 1 passed                 |
| inpatient | `mar`             | 5      | 1 passed, **4 failed**   | 1 passed, **4 failed**   |
| safety    | `prescribing`     | 11     | 8 passed, **3 failed**   | 8 passed, **3 failed**   |
| safety    | `restricted`      | 3      | 3 passed                 | 3 passed                 |
| safety    | `restricted-lab`  | 1      | **1 failed**             | **1 failed**             |
| safety    | `roles`           | 19     | 18 passed, **1 failed**  | 18 passed, **1 failed**  |
| safety    | `idempotency`     | 4      | 4 passed                 | 4 passed                 |
| safety    | `midnight`        | 1      | 1 passed                 | 1 passed                 |
| **All**   |                   | **73** | 57 passed, **16 failed** | 57 passed, **16 failed** |

Each of the 16 failures is a defect in the product, found real by all three refuters. Six tests fail on the five new
defects (N7 fails two). Ten fail on the code review's defects: medication-safety-1 and -4 and platform-integrity-1 fail
two each, and medication-safety-3 and -6, platform-integrity-2 and diagnostics-03 one each.

## New defects

| ID  | Severity | Defect                                                                                                                                                                                                                                                                                                                                                                                                                                                                                | Where                                                                                                                                                                                                       | Fix                                                                                                                               | Refuters                                                                                                       |
| --- | -------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------- |
| N7  | High     | **The medico-legal intimation cannot be printed.** Both print buttons, in the case's Medico-legal tab and in the MLC register, ask for `/api/v1/emergency/cases/{id}/mlc/document/document`, which answers 404, and the screen says "Not found". `…/mlc/document` serves the document (200). Casualty must write the police intimation by hand.                                                                                                                                       | `apps/staff/src/modules/emergency/api.ts:692`: the address already ends in `/document`, and `printServerDocument` (`lib/documents.ts:20-22`) adds it again.                                                 | ``mlcDocument: (id) => `${base}/cases/${id}/mlc` ``                                                                               | 3 of 3. One rates it medium: the intimation's facts are recorded, and a handwritten intimation meets the duty. |
| N5  | Medium   | **After booking and paying on the portal, the patient is shown nothing.** The booking sheet closes with neither "Appointment booked" nor "Payment received". The appointment is confirmed and paid online, the gateway order captured and a receipt issued; only the SMS and WhatsApp message tell the patient. A patient who sees nothing may book and pay again.                                                                                                                    | `apps/portal/src/modules/doctors/BookingSheet.tsx:199-201`: with one seat per slot, the booked slot leaves the list, the selected slot becomes empty, and the sheet returns nothing before its "done" view. | Show the done view whatever the slot (`if (!slot && phase.name !== 'done') return null;`), or keep the slot chosen at "Continue". | 3 of 3                                                                                                         |
| N1  | Low      | **"Check in now", offered after a desk booking, does not check the patient in.** The check-in dialog shows for about 50 ms and goes, because the success dialog first navigates to `/scheduling`, and the check-in dialog belongs to the booking page. The appointment stays Booked; "Check in" in the appointment's drawer works. The test catches the dialog at a different moment in each run: once it is gone before the test can press its button, once before the test sees it. | `apps/staff/src/routes/_app/scheduling/book.tsx:559-569`, `modules/scheduling/BookingSuccessDialog.tsx:96-99`                                                                                               | Close only the success dialog, without navigating, before `desk.run('checkIn')`, as the registration page does.                   | 3 of 3                                                                                                         |
| N2  | Low      | **The first "Check safety" on a new prescription shows no result.** Saving the draft refetches the patient's prescriptions, the editor gives way to a spinner while the new draft loads, and the result is lost; a second press shows it. The server ran the check, and signing still needs a check on screen.                                                                                                                                                                        | `apps/staff/src/modules/emr/PrescriptionEditor.tsx:628-646`, `routes/_app/emr/encounters/$encounterId.tsx:316`                                                                                              | Put the saved draft in the query cache before invalidating (`setQueryData`), or keep the editor once it has shown.                | 3 of 3                                                                                                         |
| N4  | Low      | **Billing at `/lab` sees an empty "Laboratory" page,** not the refusal the other screens show. No lab data is shown, but the page subscribes to the lab's live updates, which the server refuses and logs as an error.                                                                                                                                                                                                                                                                | `apps/staff/src/routes/_app/lab/index.tsx:28-30`                                                                                                                                                            | Show the shared refusal (`NoAccess`) when the user holds none of the lab overview's permissions, and do not subscribe.            | 3 of 3                                                                                                         |

**High** means harm to a patient, or a statutory duty missed, with no way round in the app. **Medium** misleads a
patient or puts money at risk, with a way round. **Low** costs an extra step or shows a misleading screen, and nothing
wrong is recorded. Two more candidates did not survive: the log noise (N3, 1 of 3) and a receipt for an online payment
(N6, 0 of 3). Both are under "Observations".

## Known defects, reproduced end to end

| ID                   | Through the screens?                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 | Test                          |
| -------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------- |
| medication-safety-1  | **Yes.** "1,500 mg" four times a day of paracetamol, and "100 mg/kg" three times a day for a 20 kg child, both show "Safety check passed". Each is 6 g a day.                                                                                                                                                                                                                                                                                                                                        | `safety/prescribing`          |
| medication-safety-4  | **Yes, both paths.** For a patient with recorded penicillin anaphylaxis, a witnessed SOS dose of amoxicillin with no order is charted Given at the ward screen (201). For the same allergy, a ward indent for amoxicillin with no prescription is raised by the nurse (THWI26000001) and issued by the pharmacist (THIPI26000001, ₹98.00) without a warning, while the pharmacist's screen shows "Allergies: Penicillin (anaphylaxis)" in its header. The charge is posted to the patient's account. | `inpatient/mar`               |
| medication-safety-3  | **Yes.** A weekly methotrexate 15 mg order, charted from the SOS/STAT dialog because a weekly order has no rounds, is accepted a second time the same day.                                                                                                                                                                                                                                                                                                                                           | `inpatient/mar`               |
| medication-safety-6  | **Yes.** With the clock at 07:50, the nurse presses Given on the 8:00 pm row, and it is charted as given at 07:50.                                                                                                                                                                                                                                                                                                                                                                                   | `inpatient/mar`               |
| platform-integrity-1 | **Yes.** After a merge requested and approved through the screens, the ER case, the MLC entry and the wound certificate stay on the merged-away record, and a death in casualty leaves the surviving patient alive.                                                                                                                                                                                                                                                                                  | `casualty/merge`              |
| platform-integrity-2 | **Yes.** Approving the merge answers 500 when the casualty record's emergency dialysis session is complete and the registered patient is still booked for the same shift. The server log shows the unique violation on `ux_dialysis_sessions_patient_slot`.                                                                                                                                                                                                                                          | `casualty/merge`              |
| diagnostics-03       | **Through the API only.** The lab screen refuses the restricted patient's sheet, and offers no way to enter the result. `POST /api/v1/lab/results` still enters it (200), and its answer carries the patient's previous result for the test, which the sheet refuses. Verify and Reopen have no check either.                                                                                                                                                                                        | `safety/restricted-lab`       |
| medication-safety-2  | **No.** A 1,000 mg SOS line with at least 2 hours between doses is stopped as above the maximum daily dose. The screen sends no doses per day for it: the server works them out from the interval when it saves the line (`PrescriptionService.ToItem`), so no client of the prescription API reaches the defect. The ward's own orders carry no interval to the check (see "Not covered").                                                                                                          | `safety/prescribing` (passes) |

All three refuters found each reproduction real. They rate medication-safety-1 and -4 and platform-integrity-1 high, and
diagnostics-03, medication-safety-6 and platform-integrity-2 medium. Two rate medication-safety-3 high and one medium: a
nurse must first chart an extra dose, but daily methotrexate is a known fatal error. They added:

- **medication-safety-4:** the ward indent test first recorded no allergy, so it tested an indent with no prescription,
  which the product allows. With the allergy recorded it still fails (correction 12).
- **medication-safety-6:** the defect is in the specification as well as the code. `docs/modules/inpatient.md` (lines
  527-533) bounds the time only for restricted antibiotics, and records every other medicine at the time the nurse
  gives it. None of its reasons (a dose given early in a round, an emergency dose before the order, back-entry after a
  downtime) needs the 8 pm dose marked as given 12 hours early. Doing so leaves the evening dose looking given, or
  doubles the morning one.
- **platform-integrity-2:** `docs/modules/specialtycare.md` (line 349) intends the merge to succeed, with the
  merged-away record's clashing sessions cancelled. For a clash the merge cannot settle, `docs/modules/patients.md`
  (lines 100-113) sets the pattern: check before anything moves, answer 409 and leave the request waiting. The approver
  gets a bare 500 instead. The transaction rolls back, so nothing is corrupted, but the record cannot be merged and
  nobody is told why.
- **diagnostics-03:** the API is the faithful way to show it, since no screen offers result entry on a refused sheet,
  and SEC-03 asks the server to authorize whatever the screen does. It needs a lab user who may enter results, and the
  result's identifier.
- **medication-safety-2:** the refuters corrected the reason it does not reproduce, as the table now gives it. One rates
  what remains on the ward's own orders medium (see "Not covered").

## Planted bugs

| Bug planted                                            | Where                                                            | Run against         | Result                                                                                                                                                                                |
| ------------------------------------------------------ | ---------------------------------------------------------------- | ------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Break-glass access writes no audit entry               | `Modules.Patients/Services/PatientQueries.cs`, `BreakGlassAsync` | `safety/restricted` | **Caught.** EHR-07/R-3 and R-4 fail at the audit check: 0 entries where 1 is expected. The billing refusal, which uses no break-glass, still passes.                                  |
| Expiry order reversed in the server's batch allocator  | `Modules.SupplyChain/Domain/FefoAllocator.cs:47`                 | `opd/journey`       | **Not caught, and cannot be from the screens.** The dispensing screen works out the expiry order itself and sends each batch it chose, and the server uses a batch it is given first. |
| Expiry order reversed in the browser's batch allocator | `apps/staff/src/modules/inventory/fefo.ts:95`                    | `opd/journey`       | **Caught.** Step f fails at "FEFO: the batches that expire first are drawn first": all 9 tablets came from the batch that expires later.                                              |

The second row shows that the expiry order a pharmacist relies on is the browser's. The server's allocator, which its
unit tests cover, decides only for a client that names no batch. The server accepts any usable batch a client names:
by design for a batch scanned or picked by hand, but the dispensing screen names one on every line. The server still
refuses expired and short-dated batches, so a fault in the browser's allocator would not reach a patient. It would
hand out the later stock first and leave the earlier batch to expire on the shelf, and the server would not notice.
Either the dispense request should tell a batch the pharmacist picked from one the screen suggested, so that the server
can check the suggestion, or `fefo.test.ts` should be treated as the guard it is. _On 5 December the hospital chose
a server check of every batch a screen names, with a written and audited reason for a later one. With the browser's
allocator reversed again, the server now refuses the sale (see the section of that date)._

The planted builds were not committed. Each was one change: `ThenBy(c => c.ExpiryDate)` to
`ThenByDescending(c => c.ExpiryDate)`; the audit entry in `BreakGlassAsync` removed; and the comparison in `fefoOrder`
reversed.

## What passed

- **Out-patients** (`opd`):
  - The printed UHID card, token slip and prescription. The prescription's QR code was followed to the portal's
    "Genuine document" page, which shows the prescription number and the doctor, and not the patient's name.
  - The OP bill: registration, the doctor's fee and the lab test, with no tax.
  - The lab test: the lab collects and receives the sample and enters the result, and the pathologist verifies and
    releases the report, each under their own name in the audit trail.
  - Dispensing on the pharmacy's own GST invoice, from the batch that expires first, with the stock ledger to match.
  - The patient's journey, every stage done.
  - Walk-ins, a returning patient found by UHID and by mobile, and the duplicate warning.
- **The portal** (`portal`):
  - Sign-in by a code that works once. After five wrong codes even the right one is refused.
  - A code still works at four minutes and is refused after five. A fourth code for one number within 15 minutes is
    refused.
  - An unknown number is answered as a known one is, and creates no record.
  - Reports and prescriptions with their PDFs. Another patient's documents and appointments are refused by ID.
  - Rescheduling a paid booking moves it and keeps the payment; cancelling refunds it.
  - A booking for today, checked in at the desk, after which the visit's documents reach the patient.
- **Casualty** (`casualty`):
  - An unknown patient through triage, the MLC, ER orders and charges, to a bed.
  - Discharge from casualty, with the consultation summary printed.
  - LAMA with the signed declaration, the doctor and a witness.
  - A death in casualty waits for a second doctor; then the patient is deceased and nothing new can be booked.
- **In-patients** (`inpatient`):
  - Admission, bed, advance, transfer, charges, bed days, discharge summary and discharge bill, and the bed freed.
  - One bed day for 23:50 to 00:10, and one for 00:20 to 00:40.
  - The insurance journey from payer admission to the claim with its documents.
  - The 8:00 am dose charted at 7:50, with dose, time and nurse.
- **Safety** (`safety`):
  - An allergy, duplicate therapy, an interaction and the maximum daily dose each stop signing until the doctor
    acknowledges or gives a reason, and the override is audited.
  - A Schedule H1 medicine needs a confirmation to sign and to dispense, and enters the register.
  - A restricted patient shows as initials, and the chart opens only by break-the-glass with a reason, time-limited and
    audited.
  - None of six screens tried is offered in the menu to a role without access, and the same check finds each one for
    a role that holds it. At its address, five refuse with a message (billing at `/lab` is N4). The API answers 403,
    and no role's home page makes a refused call of its own.
  - A double click, a retry with the same key, a payment sent twice and a dispense from two tabs each happen once.
  - Visits at 23:58 and 00:02 belong to their own hospital day, with their own numbers.

## The API journeys

The integration tests' journeys ran on the same code with a PostgreSQL 18 container: all 14 passed in 3 min 18 s
(`OutpatientJourneyTests`, `PatientPipelineTests` and `InpatientJourneyTests`). They call the API without the apps, so
they cannot see a defect that lives in a screen, such as a confirmation that never shows or a print address that is
wrong. Of the defects above, those in screens were invisible to them, and the known defects lie outside their
scenarios.

## Corrections in review

The session found these in the agents' tests and fixed them before the final runs:

1. `opd/booking-checkin` was reported as passing twice. Its first run had failed, and the test asserted only that a
   check-in dialog appeared, which it did for a moment. It now completes the check-in and judges the database. It fails
   in both runs (N1).
2. The weight-based dose test expected 15 mg/kg three times a day for a 20 kg child to be stopped. That dose is safe, so
   a correct check would pass it. The test now uses 100 mg/kg.
3. The MAR tests for medication-safety-3, -4 and -6 charted the dose through the API, because the agent believed the
   witness had to sign in separately. The ward screen's witness panel takes the second nurse's user name and password.
   The tests now go through the screen.
4. The medication-safety-6 test depended on the time of day: before 8 am it would have passed for the wrong reason,
   because a dose in the future is refused. It now moves the clock to 07:50 and charts the 8:00 pm dose.
5. The passing MAR test charted the 8:00 am dose at 03:09. That is itself an instance of medication-safety-6, so the
   test would have broken once that is fixed. It now charts at 07:50.
6. The ward indent test waited 1.5 s, then accepted "the screen does not offer the issue". The screen said so while the
   button was still loading. The test now waits for the server's answers, and fails in both runs.
7. The portal's privacy checks looked for another patient's data after fixed pauses. They now wait until the page has
   settled.
8. The idempotency tests counted rows 3 s after the first appeared. They now wait until every request has its answer.
9. The QR helper defaulted to a folder on the test machine. It now uses `E2E_PYLIB` only when it is set.

The refuters found six more. Each file was fixed and run twice again:

10. The role-refusal tests looked for the module in the menu as a link. The staff app's menu items are buttons, so "no
    menu item" could not fail, and one case looked for "Consultation", which the menu calls "Doctor's desk". Once the
    check was real, it showed the pharmacist under Billing. That is by design: the pharmacist keeps the pharmacy's GST
    e-invoices (`billing.einvoice`). The tests now ask where the menu leads. A module shown as one item is followed, a
    module with more is opened, and the refused screen must not be among them. For each screen, a control test finds
    it for a role that holds it.
11. The home-page tests expected no refused call at all. Two kinds are the product's design. The offline copy asks for
    the downtime pack and three worklists whatever the role, and skips a refusal. The demo accounts are linked to no
    employee record (403 `hr.self.not_linked`), which "My HR" expects. The tests now excuse those two and nothing else,
    and they start listening only once the page loaded at sign-in has settled.
12. The ward indent test recorded no allergy, so it tested something the product allows: an indent with no
    prescription (`docs/modules/pharmacy.md`). It now records the penicillin anaphylaxis, as the SOS test does. It
    still fails, because amoxicillin is still issued.
13. The restricted-lab test accepts 404 as well as 403. A refusal that does not say the record exists is just as
    correct.
14. The dialysis merge test required the merge to succeed with two sessions in progress at once, which cannot happen to
    one person. It now uses the case that can: the emergency session completed on the casualty record, while the
    registered patient's booking for the same shift still stands. A clean refusal that names the dialysis sessions
    passes too; a server error does not.
15. The portal booking test also failed on a receipt for the online payment, which no requirement names (N6). It now
    records whether the portal offers one, and fails only on N5. _Since 5 December PP-02 names the receipt, and the
    test requires it (see the section of that date)._

The session also made a mistake of its own while running the fixed files again. It gave the runner two files separated
by a space, and the runner quietly ran only the first, so the second file's results came from the earlier version of its
test. The session then checked every file's results against the last change to the file or to a helper in its folder.
Five were older: `safety/restricted-lab`, and the four OPD files, older than the change to the QR helper in
correction 9. Both journeys ran twice again, and the results above are from those runs. `run.mjs` now refuses an
argument or a file it does not know.

## Observations, not judged as defects

- ER charges are billed at the OP counter on the ER visit, and do not move to the IP account on admission.
- The MLC flag is not carried to the admission.
- Medicines are sold on the pharmacy's own GST invoice, not on the OP bill (MB-06).
- The online consultation fee is kept as an advance receipt, with no bill, and the portal shows the patient no receipt
  for it: the appointment page offers none, and "Bills" lists receipts only under a bill. No requirement names a receipt
  for an online payment (PP-02, PP-03), so whether the portal should offer one is the hospital's decision (N6).
  _Decided on 5 December: it does, on the appointment's page and under Bills (see the section of that date)._
- The server logs two expected events as errors (N3, one refuter in three). A live-update subscription it refuses is
  logged with a stack trace (`Realtime.cs:159`, 3 per run of the role tests, from the refused screens that subscribe,
  such as N4). A request the browser abandons (answered 499) is logged as "An error occurred using a transaction" (4
  times in the casualty journey). Nothing is wrong on screen or in the data, but on a hospital's server every error
  goes to the Windows Event Log (`HospitalLogging.cs:59`), where these can bury real ones.

## Not covered

- **Medication:**
  - medication-safety-5 (a recalled batch charted on the MAR), and the nursing side of the allergy banner;
  - medication-safety-2 on the ward's own orders. A ward order carries no interval or doses per day to the check
    (`WardMedicine`). A new SOS order on the ward gets only a notice that its dose was not verified, not a block, and an
    SOS order already on the chart is left out of a new prescription's daily total without a word.
- **Diagnostics:** diagnostics-01 and -02. The training analyser sends no flags, so they need a raw HL7 message.
- **Privacy:** authz-privacy-01 (the pharmacy recall trace), and a maker approving their own request.
- **Money:**
  - a cash shift across midnight;
  - the token and receipt series, and the day-end report at 05:20;
  - UPI, card, insurance and discounts on the OP bill;
  - the bed-day job after a clock jump, and the calendar-day bed-day policy.
- **Downtime and back-entry.**
- **Portal:** PP-04 (telehealth), PP-05 (refills, records requests and feedback), PP-06 (Hindi and Tamil), and the
  per-address code limit.
- **Casualty:**
  - DAMA, referral out and absconded;
  - the POCSO and sexual-assault MLC variants;
  - dispensing to a deceased patient (the dispensing code has no check for it).
- **Partly through the API:**
  - In the insurance journey, only the enhancement, the final bill, the discharge summary and the claim go through the
    screens.
  - `safety/midnight` opens its visits through the API.
- **Beyond a Linux test machine:** Windows, Edge's PDFs, the SMS, e-mail and WhatsApp gateways, HC360 Desktop, more
  than one server node, and performance.

## How to reproduce

From `src/web`, after the setup in `src/web/e2e/README.md`, run each journey on its own slot:

```bash
node e2e/run.mjs opd 1
node e2e/run.mjs portal 2
node e2e/run.mjs casualty 3
node e2e/run.mjs inpatient 4
node e2e/run.mjs safety 5
```

With both runs, a journey takes about 8 minutes (out-patients) to 18 minutes (safety) on 4 cores, and two journeys
can run at once. The results land in `$E2E_ROOT/results/<journey>/`: Playwright's report
with each test's evidence, the screens of failed tests, and the server's errors. They were not committed.

## Next steps

1. **Fix in order of harm.**
   - First medication-safety-1, -4, -3 and -6.
   - Then N7 and platform-integrity-1, then diagnostics-03.
   - Then N5 and platform-integrity-2.
   - Last N1, N2, N4 and the error-log noise (N3).

   Each failing test here then becomes the check that the fix holds: it should pass with no change to the test.

2. **Decide two questions.** Should the portal offer a receipt for an online payment (N6)? Should the server check the
   expiry order of the batches the dispensing screen names (see "Planted bugs")? _Both answered yes on 5 December,
   and built: see "5 December 2026: the two decisions, built and proved"._
3. **Cover what this run did not.** Start with medication-safety-5, medication-safety-2 on the ward's own orders, and
   downtime with back-entry from paper.
4. **Run the suite every night** on the main branch, two journeys at a time, and keep each night's results.

## 5 December 2026: the two decisions, built and proved

The hospital answered both questions under "Next steps" yes. The portal now gives a receipt for an online payment
(N6), and the server checks the expiry order of the batches the screens name (see "Planted bugs"). Both decisions are
in the SRS, revision 2.4 (PP-02, PH-01), and in the module docs (`94e7cfd6`). Each was built test-first: the new tests
failed before the code that makes them pass. The product code is now as at `15df6c18`; the commits after it change
only tests and this report.

### What was built

- **The receipt of an online payment (PP-02, PP-03, MB-06).**
  - The portal shows it on the appointment's page and under Bills, in "Online payments".
  - It is the hospital's A4 receipt, made by the server in the patient's language, with a number from the counter's
    receipt series and the gateway's payment ID.
  - The patient sees only receipts linked to their mobile number. Another patient's receipt is refused (403,
    `portal.patient_denied`), whether asked for by its ID, as a PDF or in either list.
  - Each download is on the patient's access audit.
- **The expiry order of a batch the screen names (PH-01 to PH-03).**
  - Covers OP dispensing, IP issues and counter sales.
  - The server refuses a named batch (`stock.expiry_order`) while another usable batch of the medicine in the same
    store expires earlier and has stock the issue does not take. "Usable" follows the same shelf-life rule as the rest
    of the issue.
  - A later batch can still go out with the pharmacist's written reason, which is audited (`stock.later_batch_issued`).
  - The screens show the refusal under the lines, with "Pick in expiry order" and a box for the reason.
  - Store-to-store indents are unchanged.
  - The check works out the order itself rather than asking the allocator, so a fault in the allocator cannot switch it
    off.

### Planted bugs, again

Each bug went into a build of its own, one change at a time, and was reverted after its run. A bug in the server went
into a copy of the published server with one module rebuilt. The bug in the staff app went into a copy with the staff
app rebuilt. The receipt's patient check stands in three places, so each was removed on its own, then all three
together.

| Bug planted                                                                        | Where                                              | Run against                                                                                              | Result                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| ---------------------------------------------------------------------------------- | -------------------------------------------------- | -------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Expiry order reversed in the browser's batch allocator                             | `apps/staff/src/modules/inventory/fefo.ts:95`      | `fefo.test.ts`, `opd/journey`                                                                            | **Caught twice, and now by the server.** 2 of the 9 `fefo.test.ts` tests fail. In the journey, the screen named the batch that expires later, and the server refused the sale (422, `stock.expiry_order`). The pharmacist was told: "Batch B26037N (expires 31 Jan 2027) has 20 left and expires before batch B26037 (expires 29 Feb 2028). Give batch B26037N first, or give the reason for batch B26037." No tablet left the shelf. On 4 December the sale went through, and only the test's own check noticed.                                                                                                      |
| Expiry order reversed in the server's allocator                                    | `Modules.SupplyChain/Domain/FefoAllocator.cs:47`   | The SupplyChain unit tests, `OutpatientJourneyTests`, `BatchExpiryOrderTests`, `WardIssueShelfLifeTests` | **Caught by the server's own tests, and the new check holds.** 3 unit tests fail, two in `FefoAllocatorTests` and one in `StockConsumptionTests`. So do 2 of the 6 `OutpatientJourneyTests`: in the new patient's journey and in the portal booking's, the server chose B26037, the batch that expires later, where B26037N was due. All 3 `BatchExpiryOrderTests` pass, because the check works out the order itself. The 4 `WardIssueShelfLifeTests` pass too: none leaves the server a choice between two batches with stock. As on 4 December, no journey can show this bug, because the screens name every batch. |
| The new check reversed: it refuses a batch when a later one has stock              | `Modules.SupplyChain/Services/StockService.cs:306` | The SupplyChain unit tests, `BatchExpiryOrderTests`, `opd/journey`                                       | **Caught by the integration tests and the journey.** All 3 `BatchExpiryOrderTests` fail: the counter sale, the ward issue and the dispensing each took the later batch (201) where a refusal (422) was due. The unit tests do not reach the check, and show only the 4 known failures. In the journey, the screen named B26037N, the batch that expires first, and the server refused the sale (422). The pharmacist was told that batch B26037 (expires 29 Feb 2028) "expires before batch B26037N (expires 31 Jan 2027)". No invoice printed, and step f failed there.                                               |
| The receipt's patient check removed, for a receipt asked for by its ID or as a PDF | `PortalReceiptEndpoints.cs`, `FindVisibleAsync`    | `PortalReceiptTests`                                                                                     | **Caught.** The other patient's receipt came back (200) with its number, and the test fails at the first of its six requests.                                                                                                                                                                                                                                                                                                                                                                                                                                                                                          |
| The same, for the list by patient                                                  | `PortalReceiptEndpoints.cs`, `List`                | `PortalReceiptTests`                                                                                     | **Caught.** Asked for by the other patient's ID, the list held their receipt (200). Their receipts by ID and as PDFs were still refused, so the test fails at the list.                                                                                                                                                                                                                                                                                                                                                                                                                                                |
| The same, for the list by appointment                                              | `PortalReceiptEndpoints.cs`, `List`                | `PortalReceiptTests`                                                                                     | **Caught, though nothing leaked.** The list for the other patient's appointment came back 200 but empty, because the list's query keeps to the patient's own receipts whatever the guards say. The test asks for the refusal (403), so it fails there.                                                                                                                                                                                                                                                                                                                                                                 |
| All three of the receipt's patient checks removed                                  | `PortalReceiptEndpoints.cs`                        | `PortalReceiptTests`, `portal/documents`                                                                 | **Caught by both.** `PortalReceiptTests` fails at its first request, as with the first check alone. In the documents journey, the API still refused the other patient's report, prescription, bill and appointment, then served their receipt (200), and the privacy test failed there. The journey's other two tests passed.                                                                                                                                                                                                                                                                                          |

Two results say more than "caught". With the server's allocator reversed, the new check still made every refusal its
tests expect, because it works out the order itself. With only the appointment's guard removed, nothing leaked,
because the list's query keeps to the patient's own receipts; the test failed all the same, because it asks for the
refusal.

### The out-patient and portal journeys, from an empty database

| Journey | File              | Tests | Run 1                                                    | Run 2                                        | Run 3                       | Run 4                       |
| ------- | ----------------- | ----- | -------------------------------------------------------- | -------------------------------------------- | --------------------------- | --------------------------- |
| opd     | `journey`         | 1     | 1 passed                                                 | 1 passed                                     |                             |                             |
| opd     | `walkin`          | 1     | 1 passed                                                 | 1 passed                                     |                             |                             |
| opd     | `returning`       | 2     | 2 passed                                                 | 2 passed                                     |                             |                             |
| opd     | `booking-checkin` | 1     | **1 failed** (N1)                                        | **1 failed** (N1)                            |                             |                             |
| portal  | `booking`         | 2     | 1 passed, **1 failed** (N5, and a fault in the new step) | 1 passed, **1 failed** (N5)                  | 1 passed, **1 failed** (N5) | 1 passed, **1 failed** (N5) |
| portal  | `documents`       | 3     | 3 passed                                                 | 3 passed                                     |                             |                             |
| portal  | `signin`          | 3     | 3 passed                                                 | 2 passed, **1 failed** (a fault in the test) | 3 passed                    | 3 passed                    |
| portal  | `signin-expiry`   | 2     | 2 passed                                                 | 2 passed                                     |                             |                             |
| portal  | `signin-limits`   | 1     | 1 passed                                                 | 1 passed                                     |                             |                             |

Each file ran on an instance fresh from an empty database. The only failures in the product are the known N1 and N5,
as on 4 December.

- **The receipt.** N5's two checks are soft, so the booking test goes on to the receipt step, and that step passed in
  runs 2, 3 and 4.
  - The appointment's page and "Online payments" show the receipt with its number from the counter's series (such as
    THRC260000001), ₹600.00 and the gateway's payment ID.
  - The server answers `/api/v1/portal/receipts/{receipt_id}/pdf` with the PDF, which says "Advance for appointment
    THAP260000004" and carries the patient's UHID.
  - The documents journey tries another patient's receipt by its ID, as a PDF and in both lists. All four are refused
    with 403 in both runs.
- **Dispensing.** In both runs of the OPD journey, the screen named the batches that expire first, and the server took
  them (201). Nothing was refused for expiry order, and the 9 tablets came from the right batches.
- **Server errors.** The one server error, in the OPD journey's first run, is the abandoned-request noise (N3). It sits
  beside requests answered 499 after the check-in.

Two failures were faults in the tests, and both are fixed:

1. **The receipt step, run 1.** It checked the address the PDF was downloaded from. The portal fetches the server's
   PDF with the patient's token and saves it from a blob, so that address is a blob URL. The step now checks the
   server's answer for that receipt (`bdcad071`). It then passed three runs in a row.
2. **The unknown-number test, run 2** ("PP-01, SEC-06: an unknown mobile is answered as a known one is").
   - It timed the code's five minutes from before the portal page loaded, with 5 seconds to spare.
   - In run 2, a planted-bug instance was starting on the same 4 cores, and the browser took 5 seconds to send the
     request. The server had set the expiry right.
   - The code's lifetime is now timed from the challenge the server recorded, for an unknown number and a known one
     alike (`936aa835`). The test passed in runs 3 and 4.
   - This is the first scenario to pass in one run and fail in the next. The cause was the machine's load, not the
     product.

### How it was run

- As on 4 December, with one addition: `CHROMIUM_PATH=/opt/pw-browsers/chromium`. On this machine Playwright has no
  headless shell of its own, and without the setting every test fails at launch.
- Each planted bug ran on an instance of its own, with its own `E2E_ROOT` and slot, so it shared no folder or port with
  the clean runs.
  - For a bug in the server, the instance used a copy of the published server with the one module rebuilt from the
    planted source in a separate worktree.
  - For the bug in the staff app, the copy had the staff app rebuilt into its `wwwroot`.
- No planted change was committed. After each one, `git status` showed the tree clean.
- The integration tests ran on PostgreSQL 16.15, the machine's own, given to them through `HC360_TEST_DATABASE` as CI
  gives them its runner's server. On 4 December the API journeys had a PostgreSQL 18 container of their own; Docker's
  daemon is not running on this machine.
- Every unit and integration suite with a failure also ran on `94e7cfd6`, in a worktree of its own, and its failures
  were compared with the final code's, case by case.

### Seen in passing, not judged

- On the dispensing screen at 1366 × 768, "70 in stock" is drawn over "Paracetamol · 500 mg · Tablet" in the line's
  medicine cell (`routes/_app/pharmacy/queue/$entryId.tsx:969`). It predates these changes.
- 12 integration tests in `TelehealthGuestRejoinTests` fail on the final code and on `94e7cfd6` alike. The video
  call's hub refuses a guest's `JoinAsGuest` as unauthorized, though the module's docs give it to whoever holds the
  link. This run did not look into why. No earlier report records it.
- `BackupDiskTests` failed once in the final code's full run. A backup's file name gives the second it started
  (`Platform/Jobs/Backup.cs:396`), and the test makes backups one after another. When two start in the same second,
  the second is refused because its file "already exists". Run alone three times, the test failed all three times on
  `94e7cfd6` and twice on the final code.

### Still open

- N1, N5 and the other defects above are unchanged. The decisions did not touch them.
- The reason for a later batch is covered by the screens' unit tests (`expiryOrder.test.ts`) and the server's
  integration tests (`BatchExpiryOrderTests`), not by a journey.

### The other suites

- **The API journeys** (`OutpatientJourneyTests`, `PatientPipelineTests` and `InpatientJourneyTests`): 14 of 14, in
  3 min 2 s.
- **The integration tests**, all of them, on the final code: 2,005 tests in 41 min 41 s, 1,978 passed, 1 skipped and
  26 failed.
  - 24 fail the same way on `94e7cfd6`:
    - 10 are tests of open defects in the 4 December code review, written to fail until the defects are fixed:
      platform-integrity-1 and -2, diagnostics-01 to -04, medication-safety-3 to -5, and authz-privacy-01.
    - 12 are the `TelehealthGuestRejoinTests` (see "Seen in passing").
    - 2 are `DatabasePasswordTests`, which need a database server that asks for a password. This machine's PostgreSQL
      trusts local connections, so the tests were given a connection without one.
  - 1 was caused by these changes. `StaffAccessFixtureTests`, whose 6 tests pass on `94e7cfd6`, found the three
    receipt endpoints missing from the staff app's copy of the server's routes. The copy was regenerated
    (`2109170a`), and all 6 pass again.
  - 1 is a race in `BackupDiskTests` (see "Seen in passing").
- **The unit tests:** every unit test project of the solution that runs on Linux, 23 of its 25 (`Desktop.Tests` and
  `LabAgent.Tests` are for Windows).
  - `Platform.Tests`: 2,292 tests, 2,283 passed and 9 skipped.
  - The architecture tests: 205 of 205. The roles inventory was regenerated for the three new receipt endpoints, so
    1,786 endpoints are guarded and the patient reaches 64 of them.
  - `LoadTest.Tests`: 65 of 65.
  - The 18 module projects, `Integrations.Tests` and `Setup.Tests`: 10,758 tests, 10,697 passed, 8 skipped and 53
    failed. Each of the 53 fails the same way on `94e7cfd6`, the code before these changes:
    - 7 are tests of open defects, written to fail until the defects are fixed: medication-safety-1 (4 cases) and
      medication-safety-2 in `Modules.Clinical.Tests`, and medication-safety-3 and -6 in `Modules.Inpatient.Tests`.
    - 23 are `Setup.Tests`' checks of Windows folder permissions (`BundleAccessTests`), which cannot pass on Linux.
    - 23 convert a double in their test data to a decimal, which comes out differently on the .NET 11 runtime this
      machine runs (98.63 arrives as 98.629999999999995): 5 in Analytics, 4 each in Interop and SupplyChain, 3 each in
      Diagnostics and `Integrations.Tests`, 2 in Quality, and 1 each in Billing and Pharmacy.
- **The apps' unit tests:**
  - The portal: 368 of 368.
  - The staff app: 3,669 of 3,669, in 469 files. The five files that read the copy of the server's routes ran again
    after it was regenerated: 100 of 100.
