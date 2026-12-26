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

## The out-patient journey's steps are mandatory (SRS 2.3.D, OPW-)

An out-patient visit, and a teleconsultation, goes through its steps in order: **check-in** (from an appointment, or a
walk-in the front desk registers as one), **vital signs** before the doctor starts, the consultation's **outcome** (a
signed prescription for the visit, or "no medicines prescribed"), the **pharmacy** (every medicine of the visit's
prescriptions dispensed, or the rest declined, bought outside or not in stock), and both **bills** settled (the
consultation's, charged at check-in, and the pharmacy's). The server enforces them; the screens only show them.
Admissions, the emergency department and health check-ups keep their own journeys.

**Who reports which step.** Patients reports the check-in and puts the journey together
(`OutpatientJourneyService`); each other step is reported by the module that owns its facts through the Platform contract
`IOutpatientJourneySource` (`Platform/Contracts/OutpatientJourneyContracts.cs`), as discharge holds are: Clinical the
vitals and the consultation (`ClinicalJourneySource`), Pharmacy the pharmacy and its bill (`PharmacyJourneySource`), Billing
the consultation bill (`BillingJourneySource`). A step reports Pending (with a hold code), Done (who and when), or Not
applicable; Patients applies the overrides recorded on the visit and the gates.

**The setting.** `patients.outpatientJourney.mandatory` (hospital-wide or per facility) is **on unless set to false**,
as it ships. Off, nothing is refused and the journey is only shown. Turning it off waits for a second administrator
(`SettingGuard`); turning it on is at once.

**Origin (OPW-01).** Every out-patient visit says how the patient came: `Visit.Origin` is `Appointment` for a check-in
from an appointment (whatever the request says) or `WalkIn`. With the rule on, `POST /api/v1/visits` for an out-patient
visit with no appointment and no origin is answered 400 with the field `origin` ("Check the patient in from their
appointment, or register them as a walk-in."); a visit entered from paper keeps what the paper says. The validator refuses
an appointment's visit marked walk-in, and a walk-in marked as from an appointment. Visits from before the rule have no
origin; their check-in step reads "Checked in (whether booked or a walk-in was not recorded)".

**The gates.** Each service that takes a step asks `OutpatientJourneyService.RefusalAsync` at its gate, for an open (or
in-progress) visit the journey covers, while the facility enforces the steps:

| Gate | Where | Needs | Refused with (422) |
|---|---|---|---|
| The doctor starts the consultation | `POST /api/v1/queue/{id}/start`; the first doctor's encounter for the visit (`EncounterService`) | Vitals | `opd.vitals_required` |
| The doctor finishes the consultation | `POST /api/v1/queue/{id}/complete` | Vitals, consultation | `opd.consultation_outcome_required` |
| The visit is completed | `POST /api/v1/visits/{id}/complete` | Every step | `opd.journey_incomplete` |

A refusal names every step still outstanding in its message ("Visit OP-2026-000123 cannot be completed yet. Consultation:
… Consultation bill: …") and in its data: `data: { visitId, gate, outstanding: [{ step, code, message }] }`, each `code`
the step's hold code (`opd.vitals_pending`, `opd.consultation_outcome_pending`, `opd.pharmacy_pending`,
`opd.consultation_bill_pending`, `opd.pharmacy_bill_pending`). The completion is checked under the visit's lock
(`EncounterLocks`), which an override takes too.

**When the visit closes.** With the rule on, the doctor's finish completes an out-patient visit only when nothing is
outstanding (a consultation with no medicines and a free follow-up, say); otherwise the visit stays in progress for the
pharmacy and the bills, the appointment stays in consultation, and the front desk completes the visit once they are done.
With the rule off, the finish completes the visit as before.

A visit left in progress that way also completes by itself. `OutpatientVisitCloserJob` runs every 2 minutes on nodes that run
jobs and calls `OutpatientVisitCloser.RunOnceAsync`, which completes an out-patient visit or teleconsultation that is in
progress at a facility enforcing the steps, was visited in the last 7 days, whose doctor is done (its queue token is
completed, or, with no token, the consultation is done or overridden) and which has no step outstanding for the visit's
completion. It goes oldest first, at most 200 a run. Each visit is completed as the desk completes it: under the visit's lock,
the journey read again, the token finished, `VisitCompleted` raised, and the queue screens told. The audit entry
(`patients.visit.completed`) says the visit was completed automatically once every step was resolved. A visit that fails is
logged and skipped, and the others carry on.

**Exceptions to the vitals (OPW-03).** An emergency or priority token and a teleconsultation need no vitals before the
doctor (the step is not applicable). Otherwise a nurse or doctor may record why they were not taken
(`POST /api/v1/emr/visits/{visitId}/vitals-not-taken`, see [clinical.md](clinical.md)), which stands for the vitals.

**Overrides (OPW-08).** `POST /api/v1/visits/{id}/journey/overrides` `{ step, reason }` (permission
`visits.journey.override`, held by the hospital administrator only) lets a **pending** step go with a reason (10 to 500
characters): recorded on the visit (`patients.visit_journey_overrides`, one per visit and step, with the hold code and what
was pending), audited as **Critical** (`visit.journey_overridden`) and raised as `VisitJourneyHoldOverridden`. The step
then shows as Overridden, with who, when and why. Refused: the check-in (400, field `step`), a visit the journey does not
cover (422 `opd.not_outpatient`), a closed visit (422 `visit.closed`), a facility that does not enforce the steps (422
`opd.journey_not_mandatory`), a step done or not needed (422 `opd.nothing_to_override`), one already overridden (409
`opd.already_overridden`).

**The journey (OPW-09).** `GET /api/v1/visits/{id}/journey` (`visits.read`) answers `VisitJourneyDto`: `covered` (an
out-patient visit or teleconsultation), `mandatory` (the facility enforces the steps), `currentStep` (the first pending
step, null when none), `steps[]` (`step`, `status` Pending/Done/Overridden/NotApplicable, `summary`, `holdCode`,
`byUserId`, `byName`, `at`, `override { holdCode, pending, reason, byUserId, byName, at }`) and `outstanding[]` (what the
completion still needs, as a refusal lists it). It is the authority on a visit's steps: the journey's events tell other
modules a step was resolved, but a step with several facts (two prescriptions, two invoices) is complete only when all are.

**In the staff app.** The patient's page shows the steps of their out-patient visit in progress under the journey card
(`OutpatientStepsCard`, for `visits.read`): each step's status, who did it and when, the current step, and any override
with its reason. Where the steps are mandatory, a pending step offers what lets it go on: "Vital signs not taken…"
(`clinical.vitals.record`), "No medicines prescribed…" (`clinical.prescriptions.sign`) and "Override…"
(`visits.journey.override`). The front desk's check-in registers the patient as a walk-in (`origin: WalkIn`; a booking is
checked in from its appointment), and closing a visit's prescription at the pharmacy asks why the rest was not dispensed.
The queue, the visit list and the other screens show a refusal's message, with the steps outstanding, as they show any
other refusal.

Each desk's own screen for one visit also shows where the visit stands (`OutpatientStepStatus`, for `visits.read`; it
reads the same query as the card, so it adds no request when both are open): "Next: Vital signs" or "All steps done", the
messages of what is still outstanding, and whether the facility enforces the steps. It shows nothing for a visit the steps
do not cover. Never a list's rows, so a long list sends no request per row.

| Desk | Where the current step shows |
| --- | --- |
| Front desk | The check-in dialog, once the patient is checked in (beside the token and visit number) |
| Nurse | The Vitals section of the encounter workspace, above the vitals entry (`clinical.vitals.record`) |
| Doctor | The head of the encounter workspace, beside the note's status |
| Pharmacy | A prescription's page in the queue (`/pharmacy/queue/{entryId}`), when the entry has a visit |
| Billing | The bill workspace (`BillWorkspace`), when the bill has a visit |

A screen whose own actions change a step reads the journey again when they settle: the vitals are recorded, the encounter
is signed, a prescription is signed, a pharmacy entry is dispensed or closed, and a bill is finalised or paid. Others'
changes arrive with the facility's `visits.changed` event, and the query refreshes every minute.

**Events.** Each is raised by the module that owns the fact, in the transaction that records it (Platform contract):
`VisitVitalsResolved` and `VisitConsultationConcluded` (Clinical), `VisitPharmacyResolved` and `VisitBillSettled`
for the pharmacy bill (Pharmacy), `VisitBillSettled` for the consultation bill (Billing), `VisitJourneyHoldOverridden`
(Patients).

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
| GET | `/api/v1/patients/{id}/aadhaar` | `patients.read` | → `PatientAadhaarDto { last4, inFull }` (*Aadhaar numbers*, below) |
| POST | `/api/v1/patients/{id}/aadhaar` | `patients.aadhaar.record` | `RecordPatientAadhaarRequest { aadhaarNumber, consent }` → `PatientAadhaarDto`; 400 without consent; 409 `patient.aadhaar_in_use`; 422 `patient.aadhaar_other`, `patient.merged` |
| POST | `/api/v1/patients/{id}/aadhaar/open` | `aadhaar.open` | `OpenAadhaarRequest { reason }` → `OpenedAadhaar { number }`; 422 `aadhaar.not_kept` |
| POST | `/api/v1/front-office/visitor-passes/{id}/aadhaar/open` | `aadhaar.open` | As above, for an attendant's pass |
| POST | `/api/v1/visits` | `visits.manage` | `CreateVisitRequest` (… `origin`: `Appointment` or `WalkIn`) → 201 `VisitDetail` (with `token`, `origin`); 409 `visit.already_open { visitId, visitNumber, token }`; 400 `origin` (an out-patient visit with neither an appointment nor an origin, where the steps are mandatory) |
| GET | `/api/v1/visits/{id}/journey` | `visits.read` | → `VisitJourneyDto` (the out-patient journey, above) |
| POST | `/api/v1/visits/{id}/journey/overrides` | `visits.journey.override` | `OverrideJourneyStepRequest { step, reason }` → `VisitJourneyDto`; 409 `opd.already_overridden`; 422 `opd.nothing_to_override`, `opd.journey_not_mandatory`, `opd.not_outpatient`, `visit.closed` |
| POST | `/api/v1/visits/{id}/complete` | `visits.manage` | → `VisitDetail`; 422 `opd.journey_incomplete { visitId, gate, outstanding[] }` while a step is outstanding |

## Aadhaar numbers

Optional at every desk, and kept in full, encrypted, once *The person agreed* is ticked beside it (SECURITY.md, "Aadhaar numbers"). The
number is on the patient's record alone (`Patient.AadhaarCipher`, `AadhaarLast4`, `AadhaarIndex`, `AadhaarConsentAt`, `AadhaarConsentBy`):

- **Registration and Edit patient** take it with `aadhaarConsent`. A first number is saved at once. Another number, or
  taking one off, is an identity change and waits for approval past the correction window (`patients.identity`).
- **OP check-in, admission and a new lab order** show the last four digits, or *Add Aadhaar* where none is on record
  (`PatientAadhaarService`). Another number than the one on record is refused there and corrected under Edit.
- **Records made before December 2026** have only the last four digits (`inFull` false). Entering the same number again adds
  the rest; a different one is refused by its index.
- **A merge** moves the whole number to the record kept when that one has none.
- **An attendant's pass** with Aadhaar as the ID keeps the number the same way (`aadhaarConsent` needed); any other pass or ID
  keeps the last four characters. An attendant's number can also be on the admission ([inpatient.md](inpatient.md)).

## Audit

| Action | Severity | When |
|---|---|---|
| `patient.aadhaar_recorded` | Info | A first Aadhaar number, or the rest of one, added to a record: its last four digits |
| `aadhaar.opened` | Warning (PHI access) | An Aadhaar number opened in full: whose and why, never the number |
| `patient.not_duplicate_confirmed` | Warning (deliberate: a routine desk override, as above) | A patient registered over strong matches the desk confirmed are somebody else: the reason and the records (UHID, score, reason) |
| `patient.merged` | Warning | A duplicate merged into the record kept, after a second person approved it |
| `visit.journey_overridden` | Critical | A pending step of an out-patient visit let go by the hospital administrator: the step, its hold code, what was pending, and the reason |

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

## Management and repair visits

People who come to meet the management, and people who come for repair work, are kept in the visitor register
(`VisitorPass`, table `patients.visitor_passes`), told apart by `kind` (`Patient`, `Management`, `Repair`; every pass issued
before is `Patient`). They take their number from the same series as the visitor passes and name no patient.

| Method | Path | Permission | Request → response |
|---|---|---|---|
| POST | `/api/v1/front-office/hospital-visits` | `frontoffice.visitors` | `RecordHospitalVisitRequest` (kind, visitorName, organisation, phone, personToMeet, purpose, location, idProofType, idProofNumber, validHours 1 to 168) → 201 id, passNumber, validUntil. A management visit needs `personToMeet` and `purpose`; a repair needs `purpose` (what needs repair) and `location`. Only the last four characters of the ID number are kept |
| POST | `/api/v1/front-office/hospital-visits/{id}/repair-done` | `frontoffice.visitors` | `FinishRepairRequest` (workDone, finished) → 204, and checks the person out, also after the pass ran out; 422 `visitor.not_repair`, `visitor.closed` |
| GET | `/api/v1/front-office/visitor-passes?activeOnly&kind&from&to&search&page` | `frontoffice.visitors` | → paged `VisitorPassDto`, latest first. `from` and `to` are hospital dates of when the person came in. The active list keeps a repair whose pass ran out until its work is recorded |

Checking a repair out like a visitor (`/visitor-passes/{id}/checkout`) is refused with 422 `visitor.work_needed`; revoking it
is allowed, for a pass issued by mistake.

See also [privacy.md](privacy.md) and the restricted records in [SECURITY.md](../security/SECURITY.md).
