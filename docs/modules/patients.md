# Patients module (registration and check-in)

Patient registration with its duplicate check (FO-01), and the check-in that opens a visit and its queue token (PMS-03).
This page covers those two rules and the endpoints they run on, and the privacy rules of the patient's documents and
visitor passes ([below](#privacy-documents-and-visitor-passes)); the record's other parts are described where they are
used: privacy and restricted records in [privacy.md](privacy.md), paper registration while HC360 is down in
[downtime.md](downtime.md), family links in [portal.md](portal.md), appointment check-in in [scheduling.md](scheduling.md).

| | |
|---|---|
| Project | `src/server/Modules/HyFib.HealthCare360.Modules.Patients` (layer 2, references Platform only) |
| Schema | `patients` (among others `patients`, `visits`, `queue_tokens`) |
| Requirements | FO-01..06, PMS-03 |
| Tests | `tests/Modules/HyFib.HealthCare360.Modules.Patients.Tests` (`DuplicateRegistrationTests`, `CheckInRuleTests`, `OpenVisitClashTests`, `OpenVisitDuplicatesTests`); integration `PatientDuplicateTests`, `PatientDuplicateCheckTests`, `DuplicateRegistrationConfirmationTests`, `CheckInRaceTests` |

## Registration and likely duplicates

Registration (`PatientRegistrationService.RegisterAsync`) looks for the person among the records already there before it
issues a UHID. It matches on the ABHA number and the Aadhaar number (a record holding either is a hard refusal, 409
`patient.abha_in_use` / `patient.aadhaar_in_use`, as one number belongs to one person), and scores likenesses:

| Score | Likeness |
|---|---|
| 90 | Same mobile number and first name |
| 85 | Same first name and date of birth (the first name in any case) |
| 75 | Same mobile number and an age within a year |
| 50 | Same mobile number (possibly a family member): shown by the live check, does not hold the registration |

A strong match (75 or more) holds the registration: 409 `patient.possible_duplicate`, with the matches in `data`
(`DuplicateCandidate`: id, UHID, name, sex, age, masked mobile number, score, reason; a restricted record's name by its
initials).

**Confirming somebody else** (`DuplicateConfirmation`). The desk that has looked at the matches and finds the patient is
somebody else sends the registration again with `confirmedNotDuplicate: true`, a `notDuplicateReason` of at least 10
characters (at most 500), and `notDuplicateOf`, the ids of the records it was shown:

* Without a reason of 10 characters, nobody is registered: 400 `patient.not_duplicate_reason`, field
  `notDuplicateReason`.
* A strong match that is not among the records shown (another desk registered the person a moment before) is shown
  again: 409 `patient.possible_duplicate` with every match, and nothing is registered until the desk confirms again.
  A confirmation that names no records (no `notDuplicateOf`, or an empty one) was shown none: every strong match is
  shown the same way, so no client confirms, unseen, a record it never showed (a script, an old client, the load test).
* With the reason, the patient is registered, and the audit trail keeps a warning, `patient.not_duplicate_confirmed`,
  on the new record: who confirmed, the reason, and each record overridden by UHID, score and reason. Warning, not
  Critical, is the deliberate choice: desk overrides are audited at Warning in HC360 (the relaxed overrides of
  [MAKER-CHECKER.md](../security/MAKER-CHECKER.md), the OT recovery and lab QC overrides), Critical being kept for a
  clinical safety override such as the prescription's; and family members sharing one mobile number make this a routine
  desk action, not a clinical risk. The reason, the records shown and the confirming user are what a reviewer needs, and
  the entry keeps all three.
* Anyone who may register patients (`patients.register`) may confirm: HC360 has no narrower permission for it
  (`patients.merge` is for merging records, which the medical records officer and the administrator hold). A
  confirmation when no strong match is found needs nothing and records nothing. CRM lead conversion
  (`registerPatient.notDuplicateReason`, `notDuplicateOf`, [engagement.md](engagement.md)) goes through the same rule.

**Two desks at once.** The identifier check, the duplicate check and the insert run in one transaction under PostgreSQL
advisory locks (`FrontDeskLocks.Registration`), one for each identity the check matches on, normalised as the check
compares it: the mobile number, the first name in lower case with the date of birth (worked out from the age when only
the age is given), and the ABHA and Aadhaar numbers by their blind indexes (never as digits). Two desks registering the
same person at the same moment, however each typed the name or the number, take turns: one record is made, and the
other desk is shown it as a likely duplicate. A daughter registered on her mother's number shares only the number's
lock. The keys are taken in ascending order, so two registrations never wait on each other.

## Check-in

A check-in (`VisitService.CreateAsync`, from the visit screen, the appointment's check-in, or a video consultation)
opens a visit and, for a department, a daily queue token. An out-patient has **one open visit** (waiting or in
consultation), and so one token, per facility, department and hospital day (India); a visit with no department counts as
the same visit as another with none. A second check-in is answered 409 `visit.already_open` with
`data: { visitId, visitNumber, token }`, its message naming the visit and the token the patient already holds.

**Two desks at once.** The look for the open visit and the save run in one transaction under the patient's advisory lock
(`FrontDeskLocks.CheckIn`): the second desk finds the first's visit, never a second visit or token. The look reads the
hospital day of the very instant the visit is saved at (one reading of the clock), so a check-in at the stroke of
midnight looks on the day it saves on. The database holds the rule as well, for a path that takes no lock: the partial
unique index `ux_visits_one_open_out_patient_visit_per_day` on `(patient_id, facility_id, department_id, visit_date)
WHERE type = 'OutPatient' AND status IN ('Open', 'InProgress') AND is_deleted = false AND visit_date >= DATE
'2026-11-22'`, nulls not distinct, over the stored column `visit_date` (`(visited_at AT TIME ZONE 'Asia/Kolkata')::date`).
A save it refuses is rolled back (with whatever other modules did in the same save) and answered with the same 409. A
visit entered from paper counts on the day written on it.

**Duplicates from before the rule.** The race the rule closes may already have left a patient two open visits on one
day, in a pilot or training database or in imported data. The index holds from the day of the release that brings it
(`VisitConfiguration.OneOpenVisitPerDayFromDate`, set to the release day when its migration is made; 22 November 2026
until then), so open visits from before that day never stop it: they stay as they are, for the desk to close one of each
pair (complete or cancel it) from the visit list. A database that kept running the release before after that day (a
pilot or a training copy, which took no lock at check-in) may hold such pairs on or after it, which the index would
refuse. Nothing is changed for them silently: before it builds the index, the migration runs the check
`OpenVisitDuplicates.FindSql` (open out-patient visits of one patient on one hospital day in one facility and department,
from the index's first day, as the index reads them) and, when it finds any, stops the upgrade with an error naming each
patient's visits by UHID, day, department and visit number and pointing to
[DEPLOYMENT.md](../deployment/DEPLOYMENT.md#before-upgrading-two-open-visits-of-one-patient-on-one-day)
(`OpenVisitDuplicates.StopUpgradeSql`). The migration is rolled back and the new release does not start (migrations run
at start-up): the previous version is put back, as DEPLOYMENT.md says, the desk closes the visits with it, and the
upgrade is run again. The check names the patient, facility and department where it can, and finds a pair whose
facility or patient row is missing too, named by its id, so nothing the index would refuse slips past it. The check-in's
own look holds on every day.

## Merging two records with open visits

A merge (one person asks, `POST /api/v1/patients/{id}/merge`; another approves, `POST /api/v1/approvals/{id}/approve`)
moves the duplicate's visits onto the record kept. When both records have an open out-patient visit on the same
hospital day in the same facility and department (the patient was checked in under both UHIDs), the merge would give one
patient two open visits and two tokens there, which the rule above forbids. That is checked before anything is moved
(`OpenVisitClash`): the approval is answered 409 `patient.merge_open_visits`, naming the visits
(`data.visits[]: { duplicateVisitId, duplicateVisitNumber, keptVisitId, keptVisitNumber, day }`) and saying to close one
of the two first, and nothing changes. The request is not failed: it stays waiting (`IApprovalAction.LeavesWaiting`),
and once the desk completes or cancels one of the two visits, the same request is approved and the merge is made.

The approval looks for those visits under both records' check-in locks (`FrontDeskLocks.CheckIn`, the keys in ascending
order), in its own transaction: a check-in under either UHID at that moment is either seen by the look, and the merge
waits with `patient.merge_open_visits` as above, or waits until the merge commits. The approver never gets the
database's refusal as a conflict that says nothing.

The merge raises `PatientsMerged` in its transaction, and every module moves the duplicate's work to the record kept.
Scheduling moves its appointments and waitlist requests (FO-2): the patient keeps one booking at any one time (a
duplicate's booking at the same time as one of the record kept is cancelled as a duplicate booking) and waits once for a
doctor; see [scheduling.md](scheduling.md#booking-rules-and-concurrency).

## A patient who has died

A patient is marked deceased by a death certificate, an expired discharge, or the record's own mark (`IsDeceased` on
the record's edit, which a second person approves). Each goes through `Patient.SetDeceased`, which raises
`PatientDeceased` in the same transaction when a living patient is marked (FO-4): Scheduling cancels the bookings from
the time of death on and closes the waitlist requests, with no message to the family
([scheduling.md](scheduling.md#booking-rules-and-concurrency)). Taking the mark back (a certificate made on the wrong
patient) raises nothing and restores nothing: the desk books again. New visits and bookings for a deceased patient are
refused, as before.

## Endpoints

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| POST | `/api/v1/patients/duplicates` | `patients.register` | `DuplicateCheckRequest` (firstName, lastName, dateOfBirth, phone, abhaNumber, aadhaarNumber) → `DuplicateCandidate[]` (the five likeliest) |
| POST | `/api/v1/patients` | `patients.register` | `RegisterPatientRequest` (… `confirmedNotDuplicate`, `notDuplicateReason`, `notDuplicateOf[]`, `whatsAppOptIn`, `privacyNoticeGiven`, `paper`) → 201 `PatientCreated { id, uhid }`; 409 `patient.possible_duplicate`, `patient.abha_in_use`, `patient.aadhaar_in_use`; 400 `patient.not_duplicate_reason` |
| POST | `/api/v1/visits` | `visits.manage` | `CreateVisitRequest` → 201 `VisitDetail` (with `token`); 409 `visit.already_open { visitId, visitNumber, token }` |

## Audit

| Action | Severity | When |
|---|---|---|
| `patient.not_duplicate_confirmed` | Warning (deliberate: a routine desk override, as above) | A patient registered over strong matches the desk confirmed are somebody else: the reason and the records (UHID, score, reason) |
| `patient.merged` | Warning | A duplicate merged into the record kept, after a second person approved it |

## Privacy: documents and visitor passes

- `GET /api/v1/patients/{id}/documents`, `POST /api/v1/patients/{id}/documents` (attaching) and
  `DELETE /api/v1/patients/documents/{id}` follow the chart rule (`PatientAccessGuard.EnsureCanOpenDocumentsAsync`, which
  applies `EnsureCanOpenChartAsync`): a record in a sensitive category (HIV, mental health, MTP, sexual violence) the user
  does not hold, or a restricted (VIP) record, is refused with 403 `patient.restricted`, so nothing of the documents
  shows. Files by id (`/api/v1/files/{id}`, `/meta`) follow the same rule, judged by the record kept when the file's patient
  was merged (`EnsureCanOpenDocumentsOfRecordKeptAsync`). `POST /api/v1/files` with category `patient-document` (what the
  Documents tab sends) and a `patientId` the user may not open is refused before anything is stored. Uploads of other
  categories (the lab's outside reports, cardiology studies, insurance pre-authorisation and claim attachments, signed
  LAMA/DAMA and consent forms) are not checked there: those screens are served by their own modules under their own rules
  (the VIP-only serve rule), so a lab technician or the insurance desk can still upload for a patient in a sensitive category. The staff app hides the attach form when the documents answer `patient.restricted`.
- The refusal of the documents is one neutral text, "This record is restricted: only staff allowed to open it can see this.",
  naming no category, document or role. The break-the-glass sentence is added to it, and `breakGlassAvailable` is true,
  only for a user who holds `patients.break_glass`. The chart's own refusal is neutral too ("This is a restricted record.
  Request emergency access (break-the-glass) if it is clinically necessary."): it never names the record's category, and
  neither does a screen that leaves something out for that reason (the patient's journey card says only that the record
  is restricted).
- Who can break the glass: doctors and nurses by default (`patients.break_glass`, audited as critical). The front office and
  the insurance desk cannot, so for them documents of a restricted or sensitive record stay hidden.
- `GET /api/v1/front-office/visitor-passes` shows a restricted (VIP) patient's name as initials ("R. K. S. (restricted)")
  to a user who may not open restricted records (no `patients.restricted.read`, no break-the-glass for that patient). A
  pass of a patient merged into a restricted record is judged by the record kept, following the merge links to the end of the
  chain, at most 10 hops (`PatientAccessGuard.RecordKeptAsync`, `HiddenNamesAsync`). The staff app prints the pass from this response.
- The UHID stays in the visitor passes and in the privacy-request register, as patient search and the visit list show it:
  the masking of a restricted patient hides the name, not the UHID (the breach list keeps the masked phone and the has-email flag, as patient search does).

See also [privacy.md](privacy.md) and the restricted records in [SECURITY.md](../security/SECURITY.md).
