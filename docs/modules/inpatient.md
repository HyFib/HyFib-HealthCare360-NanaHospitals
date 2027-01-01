# Inpatient module (`inpatient`)

ADT (admission, discharge, transfer), ward and bed management with a live bed board, housekeeping, occupancy and
census statistics, automatic bed/nursing/consultant-visit charges, and nursing documentation including the medication
administration record. SRS **WB-01..06**, IPB auto charges (IPB-01), PH-03 MAR feed.

Project: `src/server/Modules/HyFib.HealthCare360.Modules.Inpatient` (references Patients, and Clinical for the ward
round). Schema `inpatient`. Tests: `tests/Modules/HyFib.HealthCare360.Modules.Inpatient.Tests` (237 unit tests); integration `WardCareTests`,
`InpatientJourneyTests`.

It implements the Platform contracts `IRoomClassDirectory` (Billing's rate list), `IAdmissionDirectory` (whether a
stay goes on, its patient, facility and own visit, read in every facility: Clinical takes no order for a stay that is
discharged or cancelled; the pharmacy indents and issues only on the patient's own stay in its facility while it goes
on; the laboratory finds the stay's tests; and a patient's maternity stay on a day, a maternity admission or a stay whose
bed history has her in a maternity ward that day, for the early warning chart Clinical scores her vital signs on) and `IWardMedicines` (what the ward gives a patient that no signed
e-prescription carries, for Clinical's prescribing safety check), and one `IDischargeHoldSource` of its own (an
unanswered early-warning escalation); it asks `IBillingStatusProvider` and every `IDischargeHoldSource` before it
completes a discharge, and `IMedicationSafetyCheck` (Clinical) before it writes a ward medication order.

## Permissions

| Permission | Purpose | Default roles |
|---|---|---|
| `inpatient.admissions.read` | Admissions, bed board, discharges, census | FrontOffice, Nurse, Doctor, HospitalAdmin, Billing, Cashier, InsuranceDesk, Dietitian, MrdOfficer |
| `inpatient.admitted.lookup` | Look up an admitted patient to issue medicines to them, and the discharges in progress, without the census and the admissions screens | Pharmacist |
| `inpatient.admissions.admit` | Admit, edit, cancel admissions | FrontOffice, Nurse, Doctor, HospitalAdmin |
| `inpatient.admissions.transfer` | Bed moves within a ward; asking another ward for a transfer; a doctor holding it also accepts one | FrontOffice, Nurse, Doctor, HospitalAdmin |
| `inpatient.admissions.discharge` | Initiate, revoke, complete discharge | Doctor, Nurse, HospitalAdmin |
| `inpatient.masters.manage` | Wards, rooms, beds | HospitalAdmin |
| `beds.manage` | Reserve, block, maintenance, send for cleaning | FrontOffice, Nurse, HospitalAdmin |
| `beds.housekeeping` | Housekeeping queue, release cleaned beds | Nurse, HospitalAdmin |
| `nursing.chart` | Notes, handovers, intake/output, risk assessments, consultant visits | Nurse, Doctor |
| `nursing.mar` | Medication chart and MAR | Nurse, Doctor |
| `nursing.restraint.order` | Order a patient's restraint, renew it after seeing them again, and end it (MHCA 2017 s.97); the nurses' checks and the debrief are `nursing.chart` | Doctor |
| `nursing.in_charge` | Ward nurse in charge: the verbal and telephone orders and nurses' stops not countersigned in time, listed and told of each; told of early-warning escalations (NEWS2, PEWS, MEWS) and transfer requests; accepts or declines transfers into the ward | HospitalAdmin (give it to the ward sisters' role) |

"Read set" below = any of `inpatient.admissions.read`, `beds.manage`, `beds.housekeeping`, `nursing.chart`, `inpatient.masters.manage`.

## Endpoints

### Ward and room masters — `/api/v1/inpatient`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/wards?includeInactive&type` | read set | → `WardDto[]` (code, name, type, floor, genderPolicy, bedServiceItemId/-Code, totalBeds, occupiedBeds, version) |
| GET | `/wards/{id}` | read set | → `WardDto` |
| POST | `/wards` | `inpatient.masters.manage` | `SaveWardRequest` → 201 `{ id }` (bed tariff must be a `BedCharge` service) |
| PUT | `/wards/{id}` | `inpatient.masters.manage` | `SaveWardRequest` (+`version`) → 204; closing a ward with occupied/reserved beds → 422 |
| GET | `/wards/{wardId}/rooms` | read set | → `RoomDto[]` |
| POST | `/rooms` | `inpatient.masters.manage` | `SaveRoomRequest` → 201 |
| PUT | `/rooms/{id}` | `inpatient.masters.manage` | `SaveRoomRequest` (+`version`) → 204 |

### Beds — `/api/v1/beds`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?wardId&status&includeInactive` | read set | → `BedDto[]` (status, statusReason, currentAdmissionId, reservedFor/Until, features, `nextStatuses`, version) |
| GET | `/available?patientId&wardType&wardId` | admit, transfer or `beds.manage` | → `AvailableBedDto[]` with `isEligible`/`ineligibleReason` (sex-segregated wards, NICU ≤ 28 days, PICU < 18 y, maternity) |
| GET | `/board?wardId` | `inpatient.admissions.read` | → `BedBoardWard[]` (counts + beds with `BedOccupant`: name/UHID/age/sex, consultant, LOS days, expected discharge; `alerts`) |
| GET | `/occupancy` | admissions.read or `beds.manage` | → `OccupancyReport` (total, by ward, by ward type; `BedCounts.occupancyPercent` = occupied ÷ beds in service) |
| GET | `/{id}` | read set | → `BedDto` |
| GET | `/{id}/history` (paged) | `inpatient.admissions.read` | → `PagedResult<BedHistoryItem>` (a restricted record's name reads "Restricted patient" without `patients.restricted.read`; the patients listed are audited, `inpatient.bed_history.viewed`) |
| POST | `/` | `inpatient.masters.manage` | `SaveBedRequest` → 201 `BedDto` |
| POST | `/bulk` | `inpatient.masters.manage` | `CreateBedsRequest` (labelPrefix, startNumber, count ≤ 100) → `BedDto[]` |
| PUT | `/{id}` | `inpatient.masters.manage` | `SaveBedRequest` (+`version`) → 204 |
| POST | `/{id}/reserve` | `beds.manage` | `ReserveBedRequest` (patientId, reservedUntil ≤ 7 days, note) → `BedDto` |
| POST | `/{id}/cancel-reservation` | `beds.manage` | → `BedDto` |
| POST | `/{id}/block` · `/{id}/maintenance` | `beds.manage` | `BedReasonRequest` (reason required) → `BedDto` |
| POST | `/{id}/unblock` · `/{id}/maintenance/complete` | `beds.manage` | → `BedDto` (maintenance ends in Cleaning) |
| POST | `/{id}/cleaning` | `beds.manage` or `beds.housekeeping` | `SendForCleaningRequest{notes?, version}` (the bed's version, from the board or `BedDto`, as the dialog opened on it) → `BedDto`. 422 `bed.occupied` while a patient is in the bed, or a stay still holds it: it goes for cleaning when they leave it (discharge, transfer, cancelled admission), and a stay releases only its own bed (`bed.other_stay`); 409 `bed.changed` when the bed changed since it was shown; 400 without a version |
| GET | `/housekeeping?status&wardId` | `beds.housekeeping` or `beds.manage` | → `HousekeepingTaskDto[]` (open tasks by default, waiting minutes) |
| POST | `/housekeeping/{taskId}/start` | `beds.housekeeping` | → `HousekeepingTaskDto` |
| POST | `/housekeeping/{taskId}/complete` | `beds.housekeeping` | `BedNoteRequest` → `HousekeepingTaskDto` (turnaround minutes; bed → Vacant). 422 `bed.in_use` while a stay still holds the bed |

Bed board alerts (`BedAlert`): `Mlc`, `Restricted` (VIP — name shown as "Restricted patient" without `patients.restricted.read`),
`HighFallRisk` (Morse ≥ 45), `PressureInjuryRisk` (Braden ≤ 12), `SeverePain` (≥ 7), `MedicationOverdue`,
`DischargeInitiated`, `DischargeDueToday`, `ReservationExpired`, `CleaningDelayed` (> 60 min), the latest early warning score
of the stay on the patient's chart: `News2Urgent` / `News2Emergency` (NEWS2), `PewsUrgent` / `PewsEmergency` (a child's
PEWS medium or high / emergency), `MewsUrgent` / `MewsEmergency` (MEWS low-medium or medium / high, pregnant or within six
weeks after a delivery); `EscalationOpen` (an early-warning escalation waits for a response), `TransferPending` (a transfer
to another ward waits for the receiving ward). `BedOccupant` carries `earlyWarning` (`EarlyWarningLatest{chart, name,
score, level, call, isComplete, recordedAt, summary}`) and `earlyWarningNote`, as the ward round and the downtime sheet
do (`EarlyWarningService.LatestAsync`, `StayEarlyWarning`):

* `earlyWarning` is the stay's latest set **that has a score**, on whichever chart scored it, with that set's time
  (`recordedAt`): a child's PEWS 9 stays, with its alert, after a temperature check PEWS cannot score. Null when no set of
  the stay has a score;
* `earlyWarningNote` says why the stay's latest observations have no score, when they have none: "The observations at
  11:30 have none of the PEWS parameters", or "PEWS is not switched on at this hospital (the chart awaits clinical
  sign-off)" for a child while the facility has not switched PEWS on (Clinical's `clinical.pews.enabled`). The tile shows
  the score's time and the note;
* both are null only with no observations this stay, the one case the screens call "no observations this stay";
* for a restricted record, or one in a sensitive category, whose chart is withheld from the user
  (`PatientAccessGuard.WithheldChartsAsync`), `earlyWarning` keeps the chart, name, score, level and call (and
  `isComplete` and `recordedAt`, as the NEWS2 fields always had) with `summary` null: it names vital signs.

When that chart is NEWS2, `news2Score`, `news2Response`, `news2Complete` and `news2At` carry the same score.

### Admissions — `/api/v1/inpatient/admissions`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?search&status&activeOnly&wardId&consultantId&from&to` (paged) | `inpatient.admissions.read` or `inpatient.admitted.lookup` | → `PagedResult<AdmissionListItem>` (search: UHID/name/phone/ABHA/Aadhaar, the attendant's Aadhaar, or admission number) |
| GET | `/{id}` | `inpatient.admissions.read` or `inpatient.admitted.lookup` | → `AdmissionDetail` (restricted-record guard + PHI audit; policy number masked) |
| POST | `/` | `inpatient.admissions.admit` | `AdmitPatientRequest` (patientId, bedId, type, source, sourceVisitId, departmentId, admitting/consultant practitioner, provisionalDiagnosis, payerType/payerId, policyNumber, isMlc/mlcNumber, expectedDischargeDate, attendant* (`attendantAadhaarNumber` needs `attendantAadhaarConsent` and the attendant's name), admittedAt ≤ 3 days back, notifyPatient) → 201 `AdmissionCreated` (id, admissionNumber, visitId, visitNumber, bedId, bedLabel). The visit named as `sourceVisitId` must be the patient's own (400) and one the Admit screen offers (staff app `modules/inpatient/sourceVisit.ts`), else 422 naming it: of the source's kind, an OPD visit for `OutPatient` and a casualty visit for `Emergency`, none for `Referral` or `Direct` (`admission.source_visit_type`); not cancelled (`admission.source_visit_cancelled`); checked in no later than the admission time (`admission.source_visit_after_admission`: a late entry cannot come from a later visit) and no more than 3 days before it (`admission.source_visit_too_old`). An admission entered as earlier counts back from its own `admittedAt`. An OPD visit so named, while still open, is completed in the same transaction with its queue token, as `VisitService` completes a visit at the desk, so it no longer shows as in consultation nor stops a check-in the same day; an emergency visit is left to the ER, whose disposition closes it. An insurer, company or government scheme as payer must be named, in use and of that kind (400 `payerId`/`payerType`), and stand behind the patient through a policy in date and verified by someone other than whoever recorded it (422 `payer.no_cover`, `payer.cover_not_verified`; billing.md, A third party pays only on a second person's word): until then the patient is admitted as paying |
| PUT | `/{id}` | `inpatient.admissions.admit` | `UpdateAdmissionRequest` (+`version`; consultant, department, diagnosis, expected discharge, policy number, MLC, attendant, `attendantAadhaarNumber` (null leaves it, empty removes it; it goes with an attendant whose name changes), notes, `changeReason?`) → 204. The payer is fixed at admission (changed in Billing). Marking the stay medico-legal, or giving an MLC its number, is saved at once. Clearing the flag, or changing or removing the MLC number it is linked by, unlinks the stay from the MLC register (and ends a victim's free treatment under BNSS s.397): the rest is saved and the answer is 202 `ApprovalRequestDto` (`inpatient.mlc_clear`, `changeReason` required), approved by someone else who keeps the register (`mrd.mlc.register`); until then the stay, its visit and the free treatment stay as they are (maker-checker slice 7; audited `admission.mlc_cleared`). `GET /{id}` shows it as `pendingMlc`. |
| POST | `/{id}/attendant-aadhaar/open` | `aadhaar.open` | `OpenAadhaarRequest { reason }` → `OpenedAadhaar { number }`: the attendant's Aadhaar number in full, audited `aadhaar.opened` (`AdmissionDetail.attendantAadhaarLast4` shows its last four digits); 422 `aadhaar.not_kept` |
| POST | `/{id}/transfer` | `inpatient.admissions.transfer` | `TransferPatientRequest` (toBedId, reason, consultant/department change, transferredAt ≤ 24 h back) → 204. A bed of the same ward only: a bed of another ward → 422 `transfer.request_required` (ask the receiving ward, *Transfer requests* below) |
| POST | `/{id}/cancel` | `inpatient.admissions.admit` | `CancelAdmissionRequest` → 204; reverses this module's charges in the same transaction (422 `admission.charges_billed` if Billing refuses; 422 `admission.restraint_active` while a restraint is active, a doctor releases it first) |
| GET | `/{id}/wristband` | `inpatient.admissions.read` | → `WristbandDto` (admissionId, uhid, patientName, gender, age, admissionNumber, wardName, bedLabel, `allergies`: `Recorded` \| `NoKnownAllergies` \| `NotRecorded`). Patients still in a bed only (422 `admission.not_in_bed`); restricted-record guard; audited "Printed a wristband". See *Wristband* below |
| GET | `/{id}/bed-history` | `inpatient.admissions.read` | → `BedAssignmentDto[]` |
| GET | `/{id}/charges` | `inpatient.admissions.read` | → `DailyChargeDto[]` (bed/nursing days posted, for reconciliation) |
| GET | `/{id}/consultant-visits` | admissions.read or `nursing.chart` | → `ConsultantVisitDto[]` |
| POST | `/{id}/consultant-visits` | `nursing.chart` | `RecordConsultantVisitRequest` (practitionerId defaults to the signed-in doctor, visitedAt, notes) → 201 `ConsultantVisitDto`; 409 within 30 min of the same doctor's visit |
| POST | `/consultant-visits/{visitId}/cancel` | `nursing.chart` | `CancelConsultantVisitRequest` → 204 (charge reversed) |
| GET | `/api/v1/patients/{patientId}/admissions` | `inpatient.admissions.read` | → `PatientAdmissionItem[]` (guard + PHI audit) |

**Wristband (FO-03).** The staff app prints the band at admission and from the admission page, reading
`/{id}/wristband` fresh for each print. The allergy status comes from the chart (Clinical's allergies and "no known
allergies" statement), so a band printed at the admission desk carries the mark even though the front office cannot
read the allergies themselves; only the status is shared. The band prints it three ways:

| `allergies` | Band |
|---|---|
| `Recorded` (an active allergy on the chart) | Black ALLERGY mark |
| `NoKnownAllergies` (a clinician recorded "no known allergies") | No mark |
| `NotRecorded` (nobody has recorded allergies or their absence) | Outlined "ALLERGIES / NOT RECORDED" mark |

A printed band does not change when the chart does. After allergies are first recorded (or "no known allergies" is
recorded), staff reprint the band from the admission page. On a ZPL or TSPL band printer the server writes the band
(see [integrations.md](integrations.md#barcode-labels-int-bar)); otherwise the staff app prints its band page.

Conflicts: 409 `admission.already_admitted`, `bed.unavailable`, `restraint.changed` (a transfer whose active restraint was checked, renewed, released or marked by the alert job at the same moment: try again), `bed.taken` (concurrent allocation; the bed's `xmin`
version and partial unique indexes on active admissions per patient/bed make double allocation impossible).

### Ward round — `GET /api/v1/inpatient/rounds?practitionerId&departmentId&cursor&pageSize`
Needs `inpatient.admissions.read` **and** `clinical.emr.read` (the round shows the clinical record). It is the ward-round
section of the doctor's worklist (EMR-01, see the Clinical module).

→ `WardRound{date, practitionerId, departmentId, patients[WardRoundPatient], total, nextCursor}`, a page at a time: the
patients admitted first come first (admission time, then id, a stable order that a new admission or a discharge between two
requests does not shuffle), `total` is how many the round has in all, and `nextCursor`, an opaque string, is what to send as
`cursor` for the next page (null on the last). `pageSize` is 1 to 200 and is 200 by default; a cursor the server did not give
is 400 on `cursor`. The bed board's order (ward and bed display order, then name or label) holds within a page. The staff
app's round shows "N of total" and loads the rest on request:

* **Whose patients**: by default the signed-in doctor's: admissions under them as consultant, and admissions they have
  recorded a visit to during the stay (`isPrimaryConsultant: false`, shown as a cross-consult). Without a doctor, the
  department's admissions. Only patients still in a bed (admitted, or discharge in progress).
* **Each patient**: admission number, UHID, name, age and sex; ward, bed and critical care; day of the stay (the
  admission day is day 1); expected discharge, provisional diagnosis, MLC; the consultant; the banner's flags (active
  allergies, critical alerts).
* **What needs attention**: `lastVisitAt` and `seenToday` (a consultant visit recorded today, IST); `lastNoteAt` (the
  latest clinical note or encounter during the stay); `resultsToReview` and `hasCriticalResults` (results of the stay
  not yet reviewed, whoever ordered them); the latest vital signs of the stay with their worst flag (`vitalsSeverity`)
  and up to three flags in words (`VitalSignsAssessor`); the stay's early warning score as on the bed board
  (`earlyWarning`, the latest set that has a score with its time: NEWS2, PEWS for a child where switched on, MEWS in
  pregnancy and for six weeks after a delivery; `earlyWarningNote`, why the latest observations have none; and
  `news2Score`, `news2Response`, `news2Complete` when it is NEWS2) and whether an escalation waits (`hasOpenEscalation`):
  the staff app's "most urgent first" order puts an emergency score or an open escalation first, and "no vitals this
  stay" shows only when there are no observations. On a doctor's round, visits and notes are the doctor's own; on a
  department's, anyone's.
* **Restricted (VIP) patients**, as on the bed board: unless the user may open restricted records, the name reads
  "Restricted patient" and the diagnosis and vital-sign details are left out (`isRestricted: true`); the early warning
  score comes as chart, name, score, level and call, with `summary` null. The bed, UHID, flags and what needs attention
  stay, and opening the chart asks for break-the-glass.
* **Confidential records** (a sensitive category, R-4: HIV, mental health, MTP, sexual violence) the user does not hold
  every category of: the name stays, as on the bed board, and the diagnosis and vital-sign details are left out
  (`isConfidential: true`), the early warning score's `summary` too. The chart's own rule decides
  (`PatientAccessGuard.WithheldChartsAsync`), so break-the-glass still running opens the record on the round too.

### The care team of a stay (for Clinical's sign-off rules)
`StayCareTeams` gives Clinical (`IStayCareTeams`) the doctors who answer for a stay: its consultant, the admitting doctor
and every doctor who recorded a consultant visit during it. Clinical uses it for who signs the discharge summary and who
acknowledges another doctor's critical result (maker-checker, slice 15; see clinical.md, *Who signs off another doctor's
work*). Recording a consultant visit (a cross-consultation) is what puts a doctor on the care team.

### Discharge — `/api/v1/inpatient/admissions/{id}/discharge`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| POST | `/initiate` | `inpatient.admissions.discharge` | `InitiateDischargeRequest` (expectedDischargeDate, notes) → `DischargeResult` (all due bed days are posted first) |
| POST | `/revoke` | `inpatient.admissions.discharge` | `RevokeDischargeRequest` → `DischargeResult` |
| GET | `/clearance` | discharge or admissions.read | → `DischargeClearanceDto` (from `IBillingStatusProvider`) |
| POST | `/complete` | `inpatient.admissions.discharge` | `CompleteDischargeRequest` (dischargeType Normal/Referred/Lama/Dama/Absconded/Expired, dischargedAt ≤ 48 h back, notes — required for LAMA/DAMA/absconded, notifyPatient; `againstAdvice` for LAMA/DAMA, `absconded` for Absconded, `certificatePendingPostMortem` for a medico-legal death; `holdOverrideReason`, a doctor's clinical reason of at least 10 characters for a planned discharge over the clinical holds, below) → 200 `DischargeResult`, or 202 `ApprovalRequestDto` for Absconded (`inpatient.absconded`) and a death pending post-mortem (`inpatient.expired_pending_postmortem`); 422 `discharge.in_theatre` while the stay has a surgery in pre-op or in progress (the detail names each case), then 422 `discharge.billing_pending` (`data.outstanding`) until Billing clears; 422 `discharge.restraint_active` while a restraint is active (not for Expired, which ends the restraint with the recorded reason). A planned discharge: 422 `discharge.early_warning_open` while an early-warning escalation of the stay has no response, 422 `discharge.results_pending` while tests drawn have no released result, each refusal carrying `data.holds` (`DischargeHoldsRefused`: every hold that applies, `{code, message, plannedDischargeOnly, overridable}`); 422 `discharge.override_doctor_only` for a reason given by someone who is not a doctor; 400 on `holdOverrideReason` for one shorter than 10 characters. Expired: 422 `discharge.death_certificate_required`, `discharge.death_certificate_unconfirmed`, `discharge.death_certificate_other_stay`, `discharge.postmortem_not_mlc`. Absconded: 422 `discharge.police_intimation_required` for a medico-legal stay. LAMA/DAMA: 422 `against_advice.doctor_required`, `against_advice.witness_is_doctor`, `witness.confirmation_unusable`. 409 `approval.already_requested` while a closing waits |
| GET | `/death-certificate` | discharge or admissions.read | → `DischargeDeathCertificateDto` (the patient's certificate: number, `settled`, `forThisStay`, `confirmedBy`, `confirmationWaitingSince`, `medicoLegalStay`, `status` in words) |
| GET | `/api/v1/inpatient/discharges/pending?wardId` | `inpatient.admissions.read` or `inpatient.admitted.lookup` | → `PendingDischargeItem[]` |

Rules: routine discharges (Normal, Referred, LAMA, DAMA) must be initiated and cleared by Billing; death and abscondence
skip billing clearance and the "discharged" SMS (a body is not held for dues), the dues left recorded on the stay's
declaration. Maker-checker (slice 8): Expired closes only with the patient's death certificate (MCCD) a second doctor
confirmed (or reported, or at a facility that asks for no confirmation); a medico-legal death whose certificate waits
for the post-mortem waits for a second doctor who confirms certificates (`mrd.deaths.confirm`). Absconded waits for the
nurse in charge (`nursing.in_charge`), with the report (last seen, who searched, police and relatives told; for a
medico-legal stay the police station and reference). LAMA and DAMA record who signed the form (patient, a relative named
with the relationship, or "refused to sign"), the doctor who explained the risks (the user signed in when a doctor, or
their confirmation at the screen, witness purpose `against_advice.doctor`) and a witness confirming with their own
credentials (purpose `discharge.against_advice`, `nursing.chart`), never the doctor, and optionally the scanned form (a
file id). The patient stays admitted while a closing waits (`GET /{id}` shows `pendingDischarge`); once closed, `GET
/{id}` shows the `declaration` (form, witness, report, certificate, dues, who recorded and who approved). An approved
closing bills the remaining bed days in its own transaction. Audited `discharge.expired`, `discharge.against_advice`,
`discharge.absconded`, `discharge.expired_pending_postmortem`. Whatever the type, a discharge is not
completed while another department still has the patient: before anything is charged or changed, `DischargeService`
asks every `IDischargeHoldSource` (Platform contract; today SpecialtyCare's theatre: a surgery of the stay received in
pre-op or under way; SpecialtyCare's blood bank: a unit being transfused; and Clinical's discharge summary, below), and
refuses with the first hold's code and every hold's message. A hold marked `PlannedDischargeOnly` holds only a planned
discharge (Normal or Referred, `DischargeRules.IsPlanned`): a death, LAMA, DAMA or an absconded patient keeps its own
rules and is not held by it. **A planned discharge waits for the signed discharge summary** (Clinical's
`DischargeSummaryDischargeHold`, NABH COP/MOM): 422 `discharge.summary_unsigned` while the stay's summary is unwritten or
a draft; signed or amended, the stay closes. On by default; `clinical.discharge.signedSummaryRequired` set to false for
the hospital or a facility turns it off, which a second administrator approves (SettingGuard). **It waits for the stay's
medicine returns and their cash refunds** too (the pharmacy's `MedicineReturnDischargeHolds`: 422
`discharge.medicine_return_open`, `discharge.medicine_refund_open`), as nothing is returned after it (docs/modules/pharmacy.md). **A planned discharge also
waits on two clinical holds** (`DischargeHold.Overridable`, `PlannedDischargeOnly`): an early-warning escalation of the
stay that nobody has answered (`EarlyWarningDischargeHolds`, this module: 422 `discharge.early_warning_open`, naming each
open escalation, its summary, level and when it was raised; the hold is on the escalation, whatever score raised it),
and tests drawn for the stay with no released result (Diagnostics' `PendingResultDischargeHolds`: 422
`discharge.results_pending`, naming the tests, the tube and when it was drawn). Unlike the others, a doctor may discharge
over these (`DischargeHolds.Decide`): a doctor (an account linked to a practitioner, holding `clinical.encounters.sign`)
gives `holdOverrideReason`, the clinical reason for going anyway (at least 10 characters; for results still to come, how
they will be followed up and by whom), and the discharge goes, audited `discharge.holds_overridden` at **Critical** with
the holds as they stood, the reason and the doctor. Without it, or with a reason from anyone else (422
`discharge.override_doctor_only`), the discharge is refused; an absolute hold beside them refuses it whatever reason is
given (its code first). The theatre, a transfusion, the discharge summary and a restraint stay absolute. Every refusal
by a hold source carries `data.holds` for the staff app's discharge dialog, which lists the holds and, when a doctor
may go over every one, takes the reason (*Discharge anyway*); `DischargeHoldOverrideTests` runs both over the API.
**The override is tied to the holds the doctor saw**: the request carries `acknowledgedHolds`, the `key` of each hold
in the refusal's `data.holds` that the dialog showed. A hold's key says what exactly it names (`occurrence`: a short
fingerprint of an early-warning hold's escalations or a pending-results hold's tests), or is its code when it names
nothing more. A hold that applies now and whose key is not among them (a new kind of hold, or an escalation or a test
that came after the doctor looked, which changes its hold's key) refuses the discharge again with 422 and every hold in
`data.holds`, however good the reason; the dialog shows the holds again, clears the reason and asks for one that covers
them. **An escalation whose vital signs are
marked entered in error** (Clinical `POST /api/v1/emr/vitals/{id}/entered-in-error`, which raises
`VitalSignsEnteredInError`) is closed with status `EnteredInError` and no response, audited `inpatient.news2_closed_entered_in_error`
at Warning, so it holds no discharge and is not reminded of; one already answered stays answered. Inpatient asks every
hold source again in its transaction,
under the stay's lock (`EncounterLocks`, held to the commit), which the theatre also takes to receive the patient in
pre-op or start the operation: a case taken into the theatre at the same moment is either seen, or finds the stay
ended. The two clinical holds are not under that lock on their writing side: collecting a lab sample and recording vital
signs do not take the stay's lock (they would serialise every bedside entry), so a tube drawn or an escalation raised in
the instant the discharge commits can be missed by the hold. The window is the length of that one transaction; the tube
and the escalation are on the chart and the ward is told as usual, only the discharge was not held. Completion closes the visit,
closes the bed assignment and sends the bed to housekeeping.

### Early-warning escalation — `/api/v1/nursing`
Vital signs are Clinical's (clinical.md, *Early warning scores*): the nursing station's *Observations (early warning)* tab
records them with ACVPU, the SpO₂ scale and, for a child, respiratory distress, and shows each entry's score by its name
on the patient's chart: NEWS2 for adults, PEWS for a child under 16 (by age band) where the facility has switched it on
(`clinical.pews.enabled`; while it is off a child's sets have no score and raise no escalation, and the screens say why),
MEWS for a woman pregnant or within six weeks after a delivery (from her pregnancy flag, the birth register or a
maternity stay, which `AdmissionDirectory.MaternityStayAsync` gives Clinical: a maternity admission, or a stay whose
bed history (`BedAssignment`) has her in a maternity ward on the day the observations were taken, whatever ward she is
in now), never NEWS2 for her. A set with no score shows why in its place. PEWS's age bands, weights, levels and
SpO₂ rows are the NHS England 2023 charts'; its respiration and heart-rate rows are provisional placeholders that do not
come from those charts, to be replaced by a transcription of the four inpatient charts that the hospital's paediatricians
sign off before PEWS is switched on (clinical.md, *Early warning scores*). When a set taken during a
stay (admitted or discharge in progress) scores at a level that calls for a doctor on its chart, `VitalSignsRecordedHandler`
raises an `EarlyWarningEscalation` in the vital signs' own transaction, one entity whatever the chart (`chart`: News2,
Pews or Mews), named by its summary ("NEWS2 6", "PEWS 9 (high)", "MEWS 4 (low-medium)"):

| Chart | `Urgent` | `Emergency` |
|---|---|---|
| NEWS2 | 5–6, or a single parameter scoring 3 | 7 or more |
| PEWS | medium (5–8) or high (9–12, or a single parameter scoring 4) | emergency (13 or more) |
| MEWS | low-medium (2–4) or medium (5–7), raised one level by reduced consciousness or oxygen | high (8 or more) |

The stay's consultant (their user accounts) and the facility's holders of `nursing.in_charge` are told at once, by UHID,
ward and bed, never the name (severity `warning` / `critical`): "NEWS2 urgent review" or "NEWS2 emergency: respond now",
and the same with PEWS or MEWS, with what the chart asks (PEWS: the nurse in charge reviews the child now and the ward's
doctor urgently, or the emergency call; MEWS: the midwife or nurse in charge and the obstetric doctor, or an obstetric
emergency with the obstetrician and anaesthetist). Audited `inpatient.news2_escalated`, `inpatient.pews_escalated` or
`inpatient.mews_escalated` (Warning / Critical). One open escalation per stay and level, whatever the chart: a later score
at the same or a lower level raises nothing more; a rise from urgent to emergency raises another. A rise within the Urgent
level (PEWS medium to high, MEWS low-medium to medium) therefore raises no second escalation and tells no more senior
doctor: kept as it is for the clinicians' sign-off (clinical.md, *Early warning scores*).

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/escalations?wardId&openOnly=true` | `nursing.chart` or `nursing.in_charge` | → `EscalationDto[]` (ward's or facility's, newest first; audited) |
| GET | `/admissions/{admissionId}/escalations` | `nursing.chart` or `nursing.in_charge` | → `EscalationDto[]` (restricted-record guard, PHI audit) |
| POST | `/escalations/{id}/respond` | `nursing.chart` or `nursing.in_charge` | `RespondToEscalationRequest{outcome (ReviewedContinueObservation, TreatmentChanged, RapidResponseCalled, TransferToCriticalCare), response, version}` → `EscalationDto`. Who responded is the signed-in user (`respondedByDoctor` when the account is a practitioner's), when is now; `minutesToRespond` from the observations. 422 `escalation.self` for whoever took the observations (the escalation brings in a second clinician), `escalation.responded` when already answered; 409 `escalation.stale` |

`EscalationDto{id, admissionId, patientId, uhid, ward, bed, vitalSignsId, vitalsRecordedAt, score, anySingleParameterThree
(NEWS2 only), isScoreComplete, summary, level, status (Open, Responded, StayEnded), raisedAt, openMinutes, respondedAt,
respondedByName, respondedByDoctor, outcome, response, minutesToRespond, version, reminderSentAt, chart (News2, Pews,
Mews), withheld}`. The response is recorded, and audited (`inpatient.<chart>_responded`), the same way for every chart.

**The escalation follows the patient** (review IP-4). An open escalation is listed on the ward the patient is in now,
with their bed, not the ward that raised it: a patient stepped up to the ICU with a NEWS2 7 waiting is on the ICU's list.
An answered one stays on the ward that raised it. When the stay ends (discharge, death, a cancelled admission) an
escalation still open is closed `StayEnded`, with "Closed with no response recorded: …" and the reason, and audited
(`inpatient.<chart>_closed_stay_ended`), so no list or reminder waits on a patient who has gone. On the ward's list, a
patient whose chart is closed to the user (`PatientAccessGuard.WithheldChartsAsync`) comes by UHID and bed with the
score and level but no summary or response (`withheld`; review IP-1).

**Reminder.** An escalation nobody has answered is told again, once, to the same people, titled "Reminder: NEWS2 …
unanswered for N min" (or PEWS …, MEWS …): 30 minutes after it was raised, for an urgent review and an emergency alike. The time counts from when the escalation was raised, so vital signs entered late do not set
one off at once; one answered first is never reminded. `EarlyWarningReminderJob` checks every 5 minutes on nodes that run
jobs, so a reminder is at most 5 minutes late; it records `reminderSentAt` on the escalation (shown on the ward's list)
and audits `inpatient.news2_reminder` (`inpatient.pews_reminder`, `inpatient.mews_reminder`; Warning). It does not widen
the circle (a duty doctor or the rapid response team) or repeat; the time-to-response stays on the record for the quality
team's audit.

Not covered: the ward's doctor is the stay's consultant, not a duty doctor, paediatrician or obstetrician on call (HC360
has no duty rota for wards).

### Transfer requests — `/api/v1/inpatient`
A move to a bed of **another ward** is a hand-off between wards. The sending ward asks with the reason and a clinical
summary; the bed asked for is **held** (reserved for the patient for 12 hours, as the bed board shows) while the request
waits; the receiving ward's nurse in charge (`nursing.in_charge`) or a doctor who may transfer patients
(`inpatient.admissions.transfer` and an account linked to a practitioner) accepts it, never whoever asked, and the move
is then made by the existing transfer (`AdmissionService.TransferAsync`: bed history, cleaning, the IP account's bed
class, `PatientTransferred`; its rules, back-dating within 24 hours included, unchanged), in one transaction with the
acceptance. Declining or cancelling releases the held bed. One waiting request per stay (partial unique index).

A **step-up or step-down to or from critical care** (ICU, NICU, PICU, HDU at either end) may be asked as urgent: the
patient moves at once and the request is `MovedAwaitingAcceptance` until the receiving ward records its acceptance,
within the hour (`acceptanceDueAt`). Past the hour the request is flagged (`isAcceptanceOverdue`), and
`CountersignOverdueJob` (every 15 minutes) tells the nurses in charge once (`inpatient.transfer_acceptance_overdue`,
Warning); an acceptance after the hour is kept as late (`wasAcceptedLate`). An urgent move cannot be declined (the patient
has moved: raise it with the sending team). A bed of the same ward needs nobody's acceptance and stays a direct transfer.

| Method | Path | Permission | Request → response |
|---|---|---|---|
| POST | `/admissions/{id}/transfer-requests` | `inpatient.admissions.transfer` | `RequestTransferRequest{toBedId, reason (≤ 300), clinicalSummary (≤ 2000), consultantPractitionerId?, departmentId?, isUrgent}` → 201 `TransferRequestDto`. 422 `transfer.same_ward`, `transfer.urgent_not_critical_care`, `admission.not_transferable`, ward eligibility (`ward.gender`…); 409 `transfer.pending`, `bed.unavailable` |
| GET | `/admissions/{id}/transfer-requests` | `inpatient.admissions.read` | → `TransferRequestDto[]` |
| GET | `/transfer-requests?wardId&openOnly=true` | admissions.read or `nursing.in_charge` | → `TransferRequestDto[]` (either end of the ward) |
| POST | `/transfer-requests/{id}/accept` | transfer or `nursing.in_charge` | `AcceptTransferRequest{note?, transferredAt? (≤ 24 h back), version}` → `TransferRequestDto`. 422 `transfer.self_accept`, `transfer.decided`; 403 `transfer.not_receiving_ward` (neither a nurse in charge nor a doctor); 409 `transfer.stale` |
| POST | `/transfer-requests/{id}/decline` | transfer or `nursing.in_charge` | `DecideTransferRequest{reason, version}` → the held bed released, the requester told; 422 `transfer.not_pending` |
| POST | `/transfer-requests/{id}/cancel` | `inpatient.admissions.transfer` | `DecideTransferRequest` → the held bed released |

Audited: `inpatient.transfer_requested`, `inpatient.transfer_urgent` (Warning), `inpatient.transfer_accepted` (Warning
when late), `inpatient.transfer_declined`, `inpatient.transfer_cancelled`. A request still waiting when the stay ends
(discharge, death, a cancelled admission) is cancelled with it and its held bed released; an urgent move whose
acceptance is still to be recorded is closed as `StayEnded` ("Closed with no acceptance recorded: …", audited
`inpatient.transfer_closed_stay_ended`), so neither stays on the receiving ward's open list or is reported overdue
(review IP-6). The ward's list and a stay's list are audited as PHI views; on either a patient whose chart is closed to
the user comes without the reason, the clinical summary and the decision note (`withheld`), and on the ward's list a
restricted record's name reads "Restricted patient"; a stay's list asks for the access the admission does (review IP-1). The staff app asks for a request from the
Transfer dialog when the bed chosen is in another ward, and lists requests under *In-patients → Transfer requests* and on
the nursing station's ward view.

### Downtime print — `GET /api/v1/inpatient/downtime-print?wardId` (`nursing.chart`)
One ward's sheet, or every ward's as a pack: census, and per patient allergies, active orders with the doses due in the
next 8 hours, pending tasks, the stay's early warning score as on the bed board (NEWS2, PEWS or MEWS, by name: the latest
set that has a score with its time, `earlyWarning`, and why the latest observations have none, `earlyWarningNote`;
`news2` when it is NEWS2) and the care plan. See downtime.md, *The downtime ward sheet*.

### Nursing care plan — `/api/v1/nursing` (all `nursing.chart`)
Per stay, problems from a short list (`CarePlanProblems`: risk of falls, risk of pressure injury, acute pain, risk of
infection, impaired mobility, poor nutrition, fluid imbalance, impaired breathing, anxiety) or `OTHER` with its own name,
goal and interventions. The list's goal and interventions (each with its frequency) are the starting point; each problem
is evaluated once a shift (progress Improving, Unchanged, Worsening, GoalMet; 409 `care_plan.evaluated` for a second
evaluation in the same shift, by a unique index) and resolved when done. The ward handover sheet
(`GET /wards/{wardId}/handovers`) carries each stay's active problems (`WardHandoverItem.carePlan`).

| Method | Path | Request → response |
|---|---|---|
| GET | `/care-plan/problems` | → `CarePlanProblemTemplate[]` |
| GET | `/admissions/{admissionId}/care-plan?activeOnly` | → `CarePlanProblemDto[]` (`lastEvaluation`, `evaluatedThisShift`) |
| POST | `/admissions/{admissionId}/care-plan` | `AddCarePlanProblemRequest{problemCode, title?, goal?, interventions?[{text, frequency}]}` → 201; 409 `care_plan.duplicate` for a listed problem already active |
| POST | `/care-plan/{id}/evaluate` | `EvaluateCarePlanProblemRequest{progress, note?}` → `CarePlanProblemDto` |
| POST | `/care-plan/{id}/resolve` | `ResolveCarePlanProblemRequest{note, version}` → `CarePlanProblemDto` |

Kept small on purpose: no care-plan templates per ward, no NANDA codes, no outcome scoring.

### Census — `GET /api/v1/inpatient/census?from&to&wardId` (`inpatient.admissions.read`)
→ `CensusReport`: hospital and per-ward `CensusSummary` (admissions, discharges, deaths, daily midnight census,
transfers in/out per ward, inpatient days, ALOS, bed occupancy rate), housekeeping tasks and average turnaround. IST
dates, default last 7 days, at most 93 days.

### Nursing — `/api/v1/nursing` (all `nursing.chart`)
| Method | Path | Request → response |
|---|---|---|
| GET | `/admissions/{admissionId}/notes?dutyDate` | → `NursingNoteDto[]` |
| POST | `/admissions/{admissionId}/notes` | `AddNursingNoteRequest` (category, note, noteFor ≤ 24 h back) → 201 (late entries flagged; notes are never edited) |
| GET | `/admissions/{admissionId}/handovers` | → `HandoverDto[]` (SBAR) |
| POST | `/admissions/{admissionId}/handovers` | `AddHandoverRequest` (situation, background, assessment, recommendation, pendingTasks) → 201 |
| POST | `/handovers/{id}/acknowledge` | → `HandoverDto` (receiving nurse only) |
| GET | `/wards/{wardId}/handovers?dutyDate&shift` | → `WardHandoverItem[]` (audited) |
| GET | `/admissions/{admissionId}/intake-output?dutyDate` | → `IntakeOutputChart` (08:00–08:00 chart day, totals, shift and route subtotals) |
| POST | `/admissions/{admissionId}/intake-output` | `AddIntakeOutputRequest` (direction, route, volumeMl 1–10 000, recordedAt) → 201 |
| POST | `/intake-output/{id}/void` | `VoidEntryRequest` → 204 (soft delete with reason) |
| GET | `/admissions/{admissionId}/assessments?type` | → `AssessmentDto[]` |
| POST | `/admissions/{admissionId}/assessments/morse` · `/braden` · `/pain` | `MorseAssessmentRequest` · `BradenAssessmentRequest` · `PainAssessmentRequest` → 201 `AssessmentDto` (score, risk, interpretation, responses) |
| GET | `/admissions/{admissionId}/safety-events` | → `NursingSafetyEventDto[]` (falls and pressure injuries) |
| POST | `/admissions/{admissionId}/safety-events` | `RecordSafetyEventRequest` (kind Fall or PressureInjury, occurredAt, location, description, immediateAction; a fall: injury None/Minor/Moderate/Major/Death on the NDNQI levels and witnessed; a pressure injury: NPIAP stage, body site, presentOnAdmission) → 201 `NursingSafetyEventDto` with the incident number it raised |

**Falls and pressure injuries** (`NursingSafetyEvent`, table `inpatient.nursing_safety_events`) are never edited (a
mistake is corrected with a nursing note). Every fall, and a pressure injury that developed in hospital, raises an incident
in the Quality register in the same save (`IIncidentRegister.ReportAsync`), graded by its harm: a fall by its injury, a
pressure injury stage 1–2 mild, stage 3 moderate, stage 4, unstageable or deep tissue severe. A pressure injury present on
admission is documented and raises none, and the pressure ulcer incidence indicator leaves it out. Both count in the
computed NABH indicators (falls and pressure ulcers per 1,000 patient days, [quality.md](quality.md)).

Reads are PHI-audited and honour restricted records; writes need the chart open (admitted, in discharge, or ≤ 24 h
after discharge). Vitals are owned by Clinical and are not duplicated here.

### Restraint — `/api/v1/nursing` (MHCA 2017 s.97, NABH COP)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/admissions/{admissionId}/restraints` | `nursing.chart` | → `RestraintEpisodeDto[]` (newest first, each with its checks, renewals, next check due, `checkOverdue`, `orderLapsed`) |
| POST | `/admissions/{admissionId}/restraints` | `nursing.restraint.order` | `OrderRestraintRequest` (type Physical or Chemical, method, reason, alternativesTried, hours 1–4, checkIntervalMinutes 15–60) → 200 `RestraintEpisodeDto`; 403 `restraint.doctor_required` from an account not linked to a doctor; 409 `restraint.already_active`; 422 `restraint.stay_closed` once the stay has ended |
| POST | `/restraints/{id}/checks` | `nursing.chart` | `RecordRestraintCheckRequest` (checkedAt, circulationOk, skinIntact, fluidsOffered, toiletingOffered, notes — required when circulation is poor or the skin broken) → `RestraintEpisodeDto`; 422 `restraint.released` |
| POST | `/restraints/{id}/renew` | `nursing.restraint.order` | `RenewRestraintRequest` (hours 1–4 from now, reason having seen the patient) → `RestraintEpisodeDto`; 422 `restraint.released` |
| POST | `/restraints/{id}/release` | `nursing.restraint.order` | `ReleaseRestraintRequest` (reason) → `RestraintEpisodeDto`; 422 `restraint.released` |
| POST | `/restraints/{id}/debrief` | `nursing.chart` | `RestraintDebriefRequest` (debrief) → `RestraintEpisodeDto`; 422 `restraint.active` before the release, `restraint.debriefed` once recorded |
| GET | `/wards/{wardId}/restraints` | `nursing.chart` | → `WardRestraintItem[]`: the ward's restrained patients, an overdue check or a lapsed order first (PHI-audited `ward.restraints.viewed`) |

**Restraints** (`RestraintEpisode`, `RestraintCheck`; tables `inpatient.restraint_episodes`, `inpatient.restraint_checks`)
are never edited. A doctor orders one, signed in as themselves, as the last resort: what is used (for a chemical
restraint the medicine, dose and route), why, and the less restrictive measures tried first; for at most four hours
(`RestraintEpisode.MaxOrderHours`) and with the nurses' checks every 15 to 60 minutes. One restraint is active per stay
at a time. The next check is due an interval after the last (or after the order); past it the check is overdue, and past
the order's time with the patient still restrained the order has lapsed: both show on the patient's chart and at the top
of the ward's list on the nursing station. Only a doctor renews (having seen the patient again, up to four hours from
then, each renewal kept with its reason) or ends it; after the release the debrief (what led to it, what may prevent the
next) is recorded once. Ordering, renewing and ending are audited (`restraint.ordered`, `restraint.renewed`,
`restraint.released`, Clinical, Warning). The staff app shows it on the nursing station's *Restraint* tab and the ward
view's *Restrained patients* list ([Restraints.tsx](../../src/web/apps/staff/src/modules/inpatient/nursing/Restraints.tsx)).

A restraint **follows the patient**. An accepted transfer to another ward (also an urgent move to or from critical care)
moves the active episode's `WardId` in the transfer's own transaction (audited `restraint.moved`, Clinical, Warning), and
the ward's list (`GET /wards/{wardId}/restraints`) shows the restrained patients whose **open** stay (Admitted or
discharge initiated) is now on that ward, so the receiving ward sees the restraint and its checks. **Discharge:**
completing a discharge (Normal, Referred, LAMA, DAMA and Absconded, also when closing is approved by a second person) is
refused with 422 `discharge.restraint_active` ("Release the restraint first") while an episode is active; a doctor
releases it, then the discharge is completed. **Cancelling the admission** is refused the same way with 422
`admission.restraint_active`. An **Expired** discharge is not refused: it ends the active episode with the recorded
reason "Patient expired: the stay ended with the restraint in place." and the requester's id and name (also when a second
doctor approves), audited `restraint.released` at **Critical** (a death with the restraint in place is a sentinel event).
Ordering a restraint takes the stay's lock (`EncounterLocks`) and reads the stay and active restraints again inside the
transaction, as the theatre and transfusion do, so an order never lands on a stay that is closing. Restraints are
re-pointed to the surviving UHID when patients are merged.

**Alerts** (`RestraintAlertService`, run every 5 minutes by `RestraintAlertJob` on nodes that run jobs; only open stays):
one notification to the facility's nurses in charge (`nursing.in_charge`; UHID, ward and bed only) for each nurse's check
that is overdue (past `CheckIntervalMinutes` since the last check, or since the order), and one when an order passes
`OrderedUntil` with no renewal or release, which also tells the ordering doctor and the stay's consultant (only a doctor
can renew or release). Each is audited `restraint.check_overdue` / `restraint.order_lapsed` (Clinical, Warning). An
overdue period is alerted once (`CheckAlertedForDue` keeps the due time it was raised for, `LapseAlertedFor` the order
time); the next missed check, or a renewal that lapses, raises a new alert. Each episode's marker is saved on its own, so
a conflicting save on one episode never drops or repeats the others.

### Medication chart and MAR — `/api/v1/nursing`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/admissions/{admissionId}/medication-orders?activeOnly` | `nursing.mar` or `nursing.chart` | → `MedicationOrderDto[]` (incl. `roundTimes`, and `stewardship`: the stewardship request that covers a line of a restricted antibiotic: its own, a prescription line's, or for a line the pharmacy made the patient's request for the antibiotic; null when there is none) |
| POST | `/admissions/{admissionId}/medication-orders` | `nursing.mar` | `AddMedicationOrderRequest` (a prescriber's own order, signed at once, or a doctor's verbal or telephone order: `orderedByPractitionerId`, `mode`, `readBack`, `emergency`, `overrideReason`; next 24 h scheduled unless the doses are held, then kept a day ahead) → 201; 422 `medication.verbal_order_required`, `medication.read_back_required`, `medication.safety_block` (a blocking safety alert and no `overrideReason`, the alerts in `data`); 400 on `orderedByPractitionerId` (no doctor) or `drugItemId` (not in the master); after the discharge, 422 `medication.discharged`; → `MedicationOrderDto` with `stewardship` set when the medicine is a restricted antibiotic (the request raised with the order; audited `medication.stewardship_requested`) |
| POST | `/admissions/{admissionId}/medication-orders/check` | `nursing.mar` | `AddMedicationOrderRequest` → `MedicationSafetyResult` (`isBlocked`, `alerts`: what the order would meet, blocking first); nothing is written |
| POST | `/medication-orders/{id}/stop` | `nursing.mar` | `StopMedicationOrderRequest` → `MedicationOrderDto`: a prescriber's stop cancels at once every dose still due, an overdue one too, and withdraws the line's stewardship request if it still waits (audited `ams.request_withdrawn`); anyone else's is asked for (`stopPending`, doses held) |
| POST | `/medication-orders/{id}/countersign` | `clinical.prescriptions.sign` | `CountersignMedicationOrderRequest` (`version`) → `MedicationOrderDto`; only the doctor named, from their own account (403 `medication.countersign_not_prescriber`); held doses are scheduled |
| POST | `/medication-orders/{id}/stop/countersign` | `clinical.prescriptions.sign` | `ConfirmStopRequest` (`version`) → the order stopped, every dose still due cancelled, a stewardship request still waiting withdrawn |
| POST | `/medication-orders/{id}/stop/decline` | `clinical.prescriptions.sign` | `DeclineStopRequest` (reason, `version`) → the order goes on; the nurse who asked is told |
| GET | `/medication-orders/awaiting-countersignature?wardId&mine&overdueOnly` | `nursing.mar` or `nursing.in_charge` | → `AwaitingCountersignatureItem[]` (what waits for a doctor: for a ward, for the signed-in doctor, past its time) |
| GET | `/drugs?search` | `nursing.mar` | → `WardDrugDto[]` (the drug master for the ward's order form, with its controlled and high-alert flags) |
| POST | `/medication-orders/{id}/schedule` | `nursing.mar` | → `ScheduleResult` (charts the next 24 h now: for a line the pharmacy has not supplied, given from ward stock; kept a day ahead from then); 422 while the doses are held |
| GET | `/admissions/{admissionId}/mar?date` | `nursing.mar` or `nursing.chart` | → `MarEntryDto[]` (day + older undocumented doses, `isOverdue`) |
| POST | `/admissions/{admissionId}/mar` | `nursing.mar` | `AddAdHocDoseRequest` (SOS/STAT; `givenNow`; `witnessConfirmationId` as below) → 201 `MarEntryDto`; after the discharge (late entries, 24 h) only a dose given before it, with its time, else 422 `medication.discharged`; none of an order that has stopped (422 `medication.not_active`) or whose doses are held; none of a restricted antibiotic past its 24 hours without stewardship approval, once rejected, or once its approval is over (422 `ams.approval_required`), whether of a chart line or a drug typed in with no order: judged when it is given now, whatever `scheduledAt` says, and one put on the chart for later (`givenNow` false) when it is recorded as given |
| POST | `/mar/{id}/record` | `nursing.mar` | `RecordAdministrationRequest` (outcome Given/Held/Refused/Missed, administeredAt, reason — required unless given, batch, `witnessConfirmationId` — required for a controlled drug or high-alert medicine given, or a dose with no order, notes, `version`) → `MarEntryDto` (`witnessName`, `needsWitness`, `heldBecause`); a held dose is not given (422 `medication.awaiting_countersignature`, `medication.stop_pending`), nor a dose of a stopped order (422 `medication.not_active`, `heldBecause` says so), nor a cancelled dose recorded at all (422 `mar.cancelled`); nor a dose of a restricted antibiotic past its 24 hours without stewardship approval, once rejected, or once its approval is over (422 `ams.approval_required`, `heldBecause` says so). For a restricted antibiotic only: a slot's `administeredAt` before the order was written, or more than the grace period (`inpatient.marGraceMinutes`) before the slot, is 400 on `administeredAt`, and an extra dose put on the chart for later is judged when it is recorded, whatever its time; every other medicine is recorded at the time given, as always (downtime back-entry unchanged) |
| GET | `/wards/{wardId}/mar/due?withinMinutes` | `nursing.mar` | → `WardMarItem[]` (ward due/overdue worklist, with each dose's `notes` and its order's `instructions`) |

A controlled drug given (an order marked controlled: Schedule H1 or X, or NDPS) or a high-alert medicine given is
witnessed by a second nurse, who proves who they are at the recording nurse's screen (ADR-014). An order that names an
item of the drug master takes both flags from it when it is made, whatever the order form or the prescription line
sent; so does the line made for a medicine the pharmacy issues that no line of the chart carries. A medicine the master
cannot class (`MarRules.DrugClass`) is always high-alert, however it reaches the chart: a ward order or a signed
e-prescription line typed in without an item of the master, a line naming an item the master no longer has, a medicine
the pharmacy issued whose item is no longer in it (its flags cannot be cleared by typing a name; an e-prescription line
stays controlled as the signing check found it). A dose with no order behind it is always witnessed. The witnesses type
their own user name and password there, and
their authenticator code when their account has one (`POST /api/v1/auth/witness`, purpose `mar.dose`, with the
patient). Whoever keeps the MAR may witness (`nursing.mar`: nurses and doctors), never the nurse recording. The answer is
a confirmation the recording nurse sends with the dose as `witnessConfirmationId`. It is good once, for that nurse, that
patient and five minutes. It is spent in the dose's own save (422 `witness.confirmation_unusable` otherwise). The dose
then names the witness's account (`WitnessUserId`) and name: not a name typed, as before (doses recorded before keep
theirs). Without one, 422 `mar.witness_required`. The witness's password never reaches this module.

**Verbal and telephone orders (maker-checker slice 5).** A ward order is signed at once only by a prescriber
(`clinical.prescriptions.sign`) writing in their own name: the practitioner named is the one linked to their account.
Anyone else, a nurse or a doctor writing another doctor's order, writes that doctor's verbal or telephone order: the
doctor, the mode and the read-back are required, the order is audited at Warning (`medication.verbal_order`), the doctor
is told, and it stays awaiting countersignature until the doctor named countersigns it from their own account. A
high-alert, controlled or chemotherapy medicine (the drug master's high-alert flag covers chemotherapy) gives no dose
until then: nothing goes on the round, and no extra dose is recorded against it, unless the nurse wrote it as an
emergency verbal order, read back, when its doses are given, each witnessed, and it stays flagged. The doctor has
`inpatient.verbalOrderCountersignHours` (default 24, 1 to 72; fixed on the order when it is written) to countersign. A
nurse's stop is asked for: the order stays on the chart with every dose held until the doctor named (or the patient's
consultant, for an order that names none) confirms it, when every dose still due is cancelled, or
declines it, when they are given again. `CountersignOverdueJob` (every 15 minutes, nodes that run jobs) tells the doctor
and the facility's holders of `nursing.in_charge` once of each order or stop past its time, audited at Warning
(`medication.countersign_overdue`, `medication.stop_countersign_overdue`); the staff app lists them under In-patients ›
Orders to countersign.

**Safety check of a ward order.** A ward order, the doctor's own or a verbal or telephone one, gets the prescribing
safety check an e-prescription line of the same medicine gets at signing (`IMedicationSafetyCheck`, kept by Clinical,
`docs/modules/clinical.md`, *Prescribing safety*): the patient's active allergies; interactions and duplicate therapy
with their current medicines, which are the signed prescriptions still within their course and the ward's own active
orders and pharmacy supplies without a prescription line (`IWardMedicines`); the maximum daily dose; and the route
against the dosage form. The frequency is read as a prescription line's (`OD`, `BD`, `TDS`, `QID`, `HS`, `SOS`, `STAT`,
`Weekly`, anything else a custom one such as `1-0-1` or `Q6H`). A frequency written in words ("twice a day", "three times
a day", "once a day") is read as its code on the round and by the dose check alike; `DoseWordsTests` keeps the two lists
together, so every word the prescription side reads as a round frequency or as so many doses a day is on the round at the
same times as its code. A medicine picked from the drug master is named, and its
form read, as the master has them. The controlled-drug notice is left out: a ward order makes no register entry. The
doctor the order is written in the name of is checked as an e-prescription's prescriber is: the doctor's own order, and
a verbal or telephone order a nurse (or another doctor) writes for them, are checked for the **ordering doctor**
(`orderedByPractitionerId`, or the signed-in doctor when none is named; the form's check asks for the same doctor). A
doctor whose medical council registration HR shows as lapsed today (`IRegistrationStanding`: at least one recorded, none
valid today; none recorded is not a lapse, as HR goes live after the doctors) gets a blocking `Registration` alert that
names the registration and when it expired. A blocking alert (an allergy, a major interaction, a dose above the maximum,
no route or a route the form contradicts, a lapsed registration) refuses the order (422 `medication.safety_block`, the
alerts in `data`) unless the request gives `overrideReason`, the clinical reason for ordering it anyway (at least 10
characters). An override is audited at Critical
(`medication.safety_override`, the reason and every alert found in its details), and a verbal order's audit and the
doctor's notice to countersign it say so. The order form runs the check when the order is first sent and shows what it
finds with the prescription's safety review: the reason for a blocking alert, and a tick that the warnings were read.

**A medicine typed in with no order** (review medication-safety-4; SRS revision 2.5). An extra dose the ward types in on
the chart with no order behind it (`POST /admissions/{admissionId}/mar` with a drug name and no `medicationOrderId`),
given now or charted for later, gets the check a ward order gets: the patient's active allergies, interactions and
duplicate therapy with their current medicines, the maximum dose (no route check: a typed medicine has no dosage form).
A blocking alert refuses it with 422 `medication.order_required`, every alert in `data`, blocking ones first, and no
reason lets the ward go over it: nobody ordered the medicine (`UnorderedMedicine`). The doctor writes the order over the
alert, where `overrideReason` is asked for and audited, and the dose is given against that order. The chart's extra-dose
dialog shows the alerts, says to ask the doctor for the order, and offers no way over them. An extra dose of an order
was checked when the order was written. The pharmacy's issue of a medicine no doctor ordered is checked the same way
([pharmacy.md](pharmacy.md), *A medicine no doctor ordered*).

**A typed-in dose's day** (SRS revision 2.7). The maximum daily dose of a medicine typed in on the chart adds the same
medicine's doses already charted as given to the patient in the 24 hours up to the dose (typed in, or against an order that is no
longer active), each as the one dose it was (`GivenInDayBeforeAsync`, `DoseCheck`'s `given`). So two typed-in doses of 2500 mg of
paracetamol, each under the 4000 mg a day alone, pass together as 5000 mg: the second is refused as above, the alert's detail
listing "a dose already given" with the first. A dose given more than 24 hours before, another medicine, and a dose whose amount
cannot be read to milligrams (it stays "not verified" and blocks nothing) do not count. The doses of an order still active are not
added: the order is already counted at its day's total, and adding its given doses again would refuse a nurse for a dose the
doctor allowed. Two nurses charting at once are judged one after the other (the patient's advisory lock).

**Antimicrobial stewardship of a ward order.** A ward order of a restricted antibiotic (WHO AWaRe plus
`ams.restricted.extra`, kept by Clinical; see its Antimicrobial stewardship section) raises the stewardship request a
prescription line of it raises (`IAntimicrobialStewardship.RequestForWardOrderAsync`, in the order's own save; audited as
`medication.stewardship_requested` at Warning). The request is the ordering doctor's (their account, else their single
staff account, and always the practitioner: they justify it, and never decide on it, though they have no single
account). The order's DTO carries the request that covers it (`stewardship`: antibiotic, AWaRe group,
`Pending`/`Approved`/`Rejected`/`Withdrawn`, `approvalDueBy`, `approvalOverdue`, `reviewDue`, the team's notes, `doseRefusal`), and the
MAR's medicines tab, the order form (in its toast, with the countersignature message of a verbal order), a prescription's
chart line and the ward's due list (`heldBecause` `ams.approval_required`) show it.

Its first doses go within 24 hours of the order. After that, once the team rejects it, or once an approval is over (the
days approved have passed, or the review stopped it: an approval is judged by the same rule for charting as for the
pharmacy's issue), a dose is not charted as given (`POST /mar/{id}/record` with outcome Given, and an extra dose given
now: 422 `ams.approval_required`, the stewardship reason; held, refused and missed outcomes are still recorded) and the
pharmacy issues none (Pharmacy's IP issue, same code). There is no emergency override, since a prescription has none.
The refusal is read at a time the server bounds (`WardStewardshipGate`), never the one the client names, so a dose cannot
be dated back to get round it. A dose of a slot the chart made is judged at the later of the time given and the slot's own
time less the grace period (`inpatient.marGraceMinutes`), and may not be dated before the order was written or more than
the grace period before the slot (400 on the time); one given before a rejection began, inside the 24 hours, is still
recorded with its time. An extra dose is judged when it is recorded as given, whatever time it names: given now, or put
on the chart for later at a time the nurse picks and recorded as given afterwards (the staff app's "Given earlier"), it
is judged at that moment, so the two steps cannot date it back either.

The refusal applies only to a restricted antibiotic: a chart line with a stewardship request of its own, or whose
medicine is on the restricted list (`IAntimicrobialStewardship.CoversAsync`). The bounds on a dose of a slot hold for
every medicine, an Access antibiotic such as amoxicillin among them (review medication-safety-6; SRS revision 2.5): one
charted as given more than the grace period before its slot is refused with 422 `mar.too_early` ("This dose is due at
…: it can be charted as given from …. If the patient needs it sooner, ask the doctor."), and one dated before its order
was written with 400 on `administeredAt` (`MedicationAdministration.Record`, `MarRules.TooEarly`). A dose given early in
a round is charted with its true time inside the grace period; a ward whose rounds start earlier has a longer one set.
An extra dose is not bounded so: an emergency dose given before the verbal order was entered, and a dose back-entered
from paper after a downtime with the time on the paper, before its order was entered (put on the chart for later at
that time, then recorded; see [downtime.md](downtime.md), Recover), are accepted as before, within the limits of its
order (*Medicines given only when required*, *Orders given less often than daily*) and, for a medicine typed in with no
order, its safety check (*A medicine typed in with no order*).

It also holds by patient and antibiotic, whatever the chart line: the pharmacy's issue of a restricted antibiotic
(indent or direct issue), a dose against a line the pharmacy made for a medicine issued with no order ("As directed"), and
a dose of a drug typed in with no order are refused unless the patient has an approved request for that antibiotic still
in force, or a pending one still inside its first 24 hours, from a prescription line or a ward order of the same
admission. So a rejected order that is then stopped does not open the way, a pharmacy line gives no dose without a
request, and an approval of an earlier stay covers nothing after a readmission, even within its days. A dose charted as
given (a slot, or an extra dose given now) is checked and saved in one transaction that reads the requests FOR SHARE, so
a rejection, a stop or a withdrawal recorded at that moment is read by the check or recorded after the dose. A line with no
request of its own shows the patient's request for the antibiotic in its stay. The chart lines of an e-prescription are covered by the
prescription's own request (the same refusal applies to charting their doses). Orders are not edited or renewed: a
changed order is a stop and a new order, which raises a new request, and the new line's doses are judged on that request:
after its 24 hours they wait for its own approval, even while the old order's approval is still in force (a known trap
when the team is slow; a prescription changed the same way behaves alike).

A request still waiting for the team ends with its line: stopping the order (a prescriber's stop, or the doctor
countersigning a nurse's), cancelling the prescription, and the end of the stay (the discharge, or an admission cancelled
in error) withdraw it (`Withdrawn`, out of the team's queue, audited `ams.request_withdrawn`). Re-ordering does not start
the 24 hours again within the stay (Clinical decides it where requests are raised): a new request within 7 days of a
rejection of the same antibiotic in the same admission starts with no first-dose window, and a second order alongside one
still waiting (raised in the last 7 days, in the same admission) runs from the earliest's 24 hours. A request of another
stay, one raised more than 7 days before, or one withdrawn takes nothing away: the new request has its own 24 hours, so
the empirical first doses go. A UHID merge moves the requests with the patient.

A restricted antibiotic is recognised by its generic name: the drug master's for a medicine picked from it, else the name
typed. A medicine typed in under a brand name alone, with no generic name (for example "Inj. Meronem 1 g"), raises no
request and is not refused: a known limit, as for prescriptions. Pick the medicine from the drug master.

**A stopped medicine is not given.** A stop, by a prescriber at once or confirmed by the doctor after a nurse asked for
it, and a cancelled prescription cancel every dose of the line still due ("Medication order stopped", "Prescription
cancelled"), an overdue one too: a dose due at 09:00 and not given when the doctor stops the medicine at 09:20 for a
rash is not given at 09:40. The ward's round no longer lists it, a cancelled dose is not recorded (422 `mar.cancelled`),
and no dose of a stopped line is given or added (422 `medication.not_active`). A dose given before the stop and not yet
recorded is added as a dose with no order, with the time it was given (witnessed, as any dose with no order). A
discharge still leaves the doses that fell due before it for the nurse to document.

**The chart a day ahead.** An e-prescription line goes on the chart at signing with no doses: its first doses are
scheduled when the pharmacy first supplies it, for the next 24 hours from the issue. A ward order's are scheduled as it is
written, from its start. From then on `MarChartAheadJob` keeps every such line a day ahead (`MedicationOrder.KeptChartedAhead`):
every quarter of an hour it charts the rounds of the next 24 hours not on the chart yet, until the line stops or ends,
whatever quantity each issue carried. So *Inj. Ceftriaxone 1 g BD × 5 days* issued as ten vials has its doses on the round,
the due list and the overdue doses for all five days, and none after the course's end. The job leaves alone a line whose
doses are held (a nurse's stop waiting for the doctor, a high-alert verbal order not countersigned), a stopped or ended
line, a line of a patient no longer admitted, an e-prescription line the pharmacy has not supplied yet, and SOS, "as
directed" and STAT lines. It charts from the time it runs, never a dose already past. Doses it charts carry no batch: the
nurse records the one given.

**What the pharmacy issues.** An issue (`MedicationDispensed`) charts the line each medicine supplies, so a medicine is
on the chart once (`MarRules.OrderSupplied`). A medicine issued for a prescription line supplies the chart line that
prescription line became. One issued with no prescription line (a ward indent, a direct issue) supplies the active line
of the same drug of the master already on the chart: the ward's own order before a line the pharmacy made, the latest
first. So furosemide 40 mg BD ordered on the ward and issued on an indent stays one line, with its own doses, and a
replacement ampoule of a STAT order charts nothing more. Only a medicine on no line of the chart gets a line of its own
(source Pharmacy): "as directed", with no dose charted, and instructions to confirm the dose and frequency with the
doctor, who orders it on the ward's chart. From then on the doctor's order is the line later issues supply. The ward's
round shows each dose's notes and its order's instructions. An indent the ward raises for an e-prescribed medicine
carries its prescription, so the pharmacy issues it for the prescription's own line (`docs/modules/pharmacy.md`,
*In-patient pharmacy*).

Frequencies understood: OD/QD/Daily, BD/BID, TDS/TID, QID/QDS, HS/Nocte, `1-0-1`-style patterns (3 or 4 parts,
fractions allowed), `Q4H`/`6 hourly`…, STAT (one dose), SOS/PRN/"As directed" (never auto-scheduled), and intervals
beyond a day ("weekly", "alternate days", `Q48H`: charted only when given, *Orders given less often than daily*).

**Medicines given only when required** (SOS, PRN, "as needed", "as required"; for "as directed" see below; review MAR-1). The order
says the least time between doses (`minIntervalHours`, 30 minutes to 72 hours) and may say the most doses in 24 hours
(`maxDosesPer24Hours`): a ward order of one is not written without the least time (400 on `minIntervalHours`), nor an
in-patient prescription line of one signed without it (clinical.md, *Clinical orders and e-prescribing*); the chart line
of a prescription line takes both from it. A frequency that only mentions it in other words ("SOS 6 hourly", "Q6H PRN",
"as reqd", "on demand", or in Hindi or Tamil; clinical.md lists the words) is refused (400 on `frequency`): it is neither
a schedule nor an order with limits, so the order is written as SOS or PRN alone, with its limits. Other text the round
can't read ("alternate days", "weekly", "every 72 hours", "8 am and 4 pm") is accepted, and charted only when given: a
regimen can be written in more ways than the round reads. No dose of the order is charted as given sooner than the least time after
another, or before one already given (a dose recorded late), nor beyond the most in any 24 hours: given now as an extra
dose, or charted for later and recorded as given then, it is refused with 422 `mar.prn_too_soon` or
`mar.prn_daily_maximum`, the message saying when the last went and when the next may. The doses that judge it are those
given within 24 hours either side, or within the least time when that is longer (`PrnLimits.Reach`: a 48-hourly order
is judged against a dose given 30 hours before). The extra-dose dialog shows the limits, and the ward's downtime sheet
and the downtime pack print them with the medicine ("SOS (as needed; at least 6 hours apart, …)"). A dose held, refused or missed is
recorded as before. The check runs in the dose's transaction under the order's advisory lock (`PrnDoseLocks`), so two
nurses charting a dose at once are judged one after the other. `MedicationOrderDto` carries `minIntervalHours`,
`maxDosesPer24Hours` and `limits` ("at least 6 hours apart, at most 4 doses in 24 hours"). A line charted before these
were asked for has no limits and is not judged; a dose with no order is witnessed, as before.

**Orders "as directed"** (SRS revision 2.7). A new ward order of "as directed" has no schedule and no interval of its own,
so it must say how soon, or how many: the least time between doses (`minIntervalHours`), the most doses in 24 hours
(`maxDosesPer24Hours`), or both. With neither it is refused (400 on `minIntervalHours`: "Enter the least time between doses or
the most doses in 24 hours"); an in-patient prescription line of it is not signed without one either (422
`prescription.as_directed_limits_missing`, clinical.md). The chart keeps to the limits exactly as it does for an order given
when required: 422 `mar.prn_too_soon` or `mar.prn_daily_maximum`. The staff app's ward-order form and the prescription editor
ask for the limits when the frequency is "As directed". An order written before this, with no limits, is not judged, and
neither is the "As directed" line the IP pharmacy makes for a medicine it issues with no order
(`MedicationOrder.FromPharmacyIssue`).

**Extra doses of an order the round schedules** (SRS revision 2.7). An order with round times (OD, BD, TDS, QID, HS, QAM,
`Q<n>H`, a pattern such as `1-0-1`, and these in words) gives so many doses a day as it has round times (`PrnLimits.RoundDosesPerDay`:
OD 1, BD 2, TDS 3, QID 4, Q6H 4, Q8H 3). An extra dose of it, given now or charted for later and recorded as given, is refused when:

* **Spacing**: a dose of the order is given nearer to it than the shortest gap between the order's round times, the gap across
  midnight counted, less the ward's grace period (`ShortestRoundGap`: BD 12 hours, TDS 6, QID 4, Q8H 8; with the 30 minutes'
  grace, BD 11 hours 30 minutes). Either side counts, so a dose recorded late is kept off one given after it. 422
  `mar.extra_too_soon`, the message saying when the last was given and from when an extra dose may go.
* **Count**: in any 24 hours that hold it, the doses of the order given, the round's own and extra ones together, and this one
  would be more than the doses a day. 422 `mar.extra_daily_maximum`, the message saying how many were given and when the next may.

A late or paper-downtime dose is judged at the time it was given, not the time it was recorded. Both messages end that a dose
sooner or more is the doctor's change to the order. The round's own doses keep the grace period's rule (*Dose timing*) and are not
judged here, though they count towards the next extra dose; STAT, an order given less often than daily (*Orders given less
often than daily*) and one given when required have their own rules. The check runs in the dose's transaction under the order's
advisory lock (`PrnDoseLocks`). An order whose frequency the round cannot read has no round times and is not judged. A pattern
such as `2-0-2` counts its round slots (3 round times), not its tablets.

**Orders given less often than daily** (review medication-safety-3; SRS revision 2.5). An order whose frequency names an
interval the round does not schedule (`DoseInterval`) is charted only when given, every dose as an extra one, and no
dose of it is charted as given that would break the interval, after another or before one already given (a dose
recorded late): given now, or charted for later and recorded as given then, it is refused with 422
`mar.interval_too_soon`, the message saying when the last went, when the next may, and that a dose sooner is the
doctor's change to the order. So weekly methotrexate cannot be charted daily. An interval in hours beyond a day
("Q48H", "every 72 hours", "36 hourly") is kept to the minute. One in days, weeks or months, or so many doses a week, is
so many doses on any so many days running, counted in days in India: "alternate days", "every other day", "Q2D" 1 on
any 2; "every 3 days" 1 on any 3; "weekly", "once a week", "every Monday" 1 on any 7; "twice weekly", "Mon, Thu" 2 on
any 7; "thrice weekly" 3 on any 7; "fortnightly" 1 on any 14; "monthly" 1 on any 28, the shortest month. Such a dose is
due on its day, not to the hour: this Wednesday's at 9 am follows last Wednesday's at 9 pm. A frequency the round
schedules ("BD", "Q24H", "1-0-1"), STAT, "as directed", and words that name no interval beyond a day ("8 am and 4 pm")
have none. The check runs with the limits above, under the order's advisory lock (`PrnLimits`, `PrnDoseLocks`).

**No dose from an expired batch** (review PH-3, the MAR half; the pharmacy's issue is checked on its side). A dose
charted as given, an extra dose given now or a dose on the round recorded as given, is refused with 422
`medication.batch_expired` ("Batch … of … expired on dd-MMM-yyyy. Give the dose from an in-date pack and record its
batch number.") when its batch had expired before the day, in IST, it was given: the batch the nurse records, else the
one the pharmacy issued the dose from, every stock row of that batch number in the facility having expired. The number
is matched trimmed and whatever its case, on the ordered item or another brand of the same generic name (the IP pharmacy
may issue one in its place); another product's batch of the same number is not looked at. A batch number may come from
several suppliers: a row of the number still in date, or with no expiry recorded, lets the dose through. An order of a medicine typed in with no drug-master item, a dose with no batch
recorded, and a batch the stores do not have (the patient's own medicine) are not checked.

**Ward lists and restricted records** (EHR-07; review IP-1). The lists a ward works from name many patients at once, so
each asks `PatientAccessGuard.WithheldChartsAsync` which of them the user may not open: a restricted (VIP) record's name
reads "Restricted patient" (`WardRoundQueries.RestrictedName`) without `patients.restricted.read`, and a record whose
chart is closed to the user (restricted, or in a sensitive category they do not hold) comes with `withheld: true` and
without what the chart would refuse: the handover sheet without its SBAR and care plan, the MAR due list and the
countersignature list without the medicine, dose, route, notes and instructions (the dose is recorded, and the order
countersigned, on the patient's chart, not from the list), the
restraint list without the method, the escalation list without the summary and response, the transfer list without the
reason, summary and decision note. The patient's own chart shows them to whoever may open it. Reading each list is
audited as a PHI view with the patients listed (`ward.handovers.viewed`, `ward.mar_due.viewed`,
`ward.countersignatures.viewed`, `ward.restraints.viewed`, `ward.escalations.viewed`, `inpatient.transfer_requests.viewed`,
`inpatient.discharges_pending.viewed`, `inpatient.admissions.searched`, `inpatient.bed_history.viewed`). The admissions
search names a restricted record by its initials ("R. K. S. (restricted)", `PatientNames.Restricted`), as the patient
search and the visit list do, so the desk can tell two patients apart. A stay's own bed history, day charges,
consultants' visits, transfer requests, billing clearance and death-certificate standing ask for the access the
admission does (`WardPrivacy.OpenStayAsync`: a restricted record needs `patients.restricted.read` or break-the-glass)
and are audited as views of the patient's record; those that carry clinical text leave it out for a chart closed to the
user (a sensitive category the user does not hold): the consultants' visits their notes, the transfer requests their
reason, summary and note.

## Integration events
| Event | Direction | Notes |
|---|---|---|
| `PatientAdmitted` | raised | on admission; includes `WardId`, `BedId`, `BedServiceItemId` (ward tariff), `PayerType` |
| `PatientTransferred` | raised | includes `FromBedId`, `ToBedId`, `ToBedServiceItemId`, `ToWardId` |
| `AdmissionCancelled` | raised | on cancellation, with the reason. The admission's visit is cancelled in the same transaction (Billing reacts to `VisitCancelled`); Dietary stops the diet order and future meals, Pharmacy cancels pending ward indents, SpecialtyCare cancels the surgeries booked during the stay and still waiting (and gives back those booked before it) and unissued blood requests, Diagnostics withdraws the tests not drawn and the studies not done |
| `DischargeInitiated` | raised | on initiation (and on direct completion of death/abscondence) |
| `DischargeRevoked` | raised | when an initiated discharge is revoked: Billing opens the IP account again, so the stay is not settled while the patient is in |
| `PatientDischarged` | raised and handled | `DischargeType` = `Normal`, `Referred`, `Lama`, `Dama`, `Absconded` or `Expired`; Diagnostics withdraws the stay's tests whose sample is not drawn. Handled here too: the stay's chart lines stop ("Patient discharged") and the doses scheduled from the discharge on are cancelled; doses that fell due before it stay for the nurse to document |
| `VisitCreated` / `VisitCompleted` / `VisitCancelled` (Patients) | raised | the in-patient visit is created with Patients' numbering (`visit`, `{FAC}V{YY}{SEQ:7}`), completed on discharge, cancelled with the admission; the OPD visit the patient was admitted from is completed at admission |
| `PrescriptionSigned` | handled | in-patient lines become medication-chart lines (no doses until dispensed), each classed by the drug master (a line typed in, or naming an item the master no longer has, is high-alert); only on the stay of the prescription's own patient |
| `PrescriptionCancelled` | handled | chart lines stopped, every dose still due cancelled, an overdue one too |
| `MedicationDispensed` | handled | the line each medicine supplies gets its next 24 h of doses (then kept a day ahead, *The chart a day ahead*); a medicine on no line of the chart gets a line with no dose, for the doctor to order (*What the pharmacy issues*); nothing is charted on a stay that is not the issue's patient's |
| `PatientsMerged` (Patients) | handled | re-points patient ids across facilities |
| `VitalSignsRecorded` (Clinical) | handled | an early-warning escalation for a patient in a bed when the set's score (NEWS2, PEWS or MEWS) calls for a doctor (*Early-warning escalation*) |

Real-time (ids/status only): `beds.changed` → `Topics.Beds(facilityId)` and `Topics.Ward(wardId)`
`{ bedId, wardId, status }`; `admissions.changed` → facility `{ admissionId, status }`;
`inpatient.discharge_initiated` → facility `{ admissionId }`.

## Charges (via `IChargePoster`)
| SourceModule | SourceReference | Service |
|---|---|---|
| `inpatient.bed` | `{admissionId}:{yyyy-MM-dd}` | bed class of the ward occupied at the census point (`BED-GEN`, `BED-SEMI`, `BED-PVT`, `BED-DLX`, `BED-ICU`, `BED-NICU`) |
| `inpatient.nursing` | `{admissionId}:{yyyy-MM-dd}` | `NURS-DAY` |
| `inpatient.visit` | consultant visit id | `VISIT-DR` or `VISIT-DR-ICU` (ICU/NICU/PICU/HDU) |

Bed and nursing charges use different source modules so the two charges of one day never collide. A local ledger
(`bed_day_charges`) records accepted charges. Day counting follows facility setting `inpatient.bedDayPolicy`:
`MidnightCensus` (default: a day is charged when the patient is in bed at midnight; a stay crossing no midnight is one
day) or `CalendarDay` (every calendar day touched, each charged once it has ended, at the bed the patient ended it in,
and the last as the stay ends; review IP-5). Due days are posted at discharge initiation and before the clearance check,
so the final bill is complete.

**The ledger follows the days owed** (`BedDayLedger`, review IP-3). The days due are worked out again on every run, and a
discharge or a transfer recorded late with an earlier time changes them. A day charged that the stay, now ended, no
longer owes is reversed (`IChargePoster.CancelAsync`, "Not owed: the stay ended before this day was due"); a bed day
charged at a bed class other than the one due is reversed and charged again at the right one; a day reversed that is due
again is charged again. Billing keeps a cancelled charge under its key, so a day charged again is posted under
`{admissionId}:{yyyy-MM-dd}:{revision}` (revision 2 and up). A day billing will not reverse, being on a finalized bill
already (`billing.charge_billed`), is credited there: one day back (quantity -1) naming the day's charge
(`ChargeRequest.ReturnOf`), under `{its key}:credit`, as the kind of room the day was charged as (`ChargeRequest.Room`,
from the stay's bed assignment at that bed class), on the stay's next bill, as billing credits a return after a bill.
Billing prices the credit from the original charge: its concession and GST, and its unit price once billing prices a
return at the original's (until then, the tariff's for that day under the stay's plan now). A day neither reversed nor
credited is left and tried again on the next run. A day the billing desk took off the bill (cancelled there, with a second person's approval) is
waived: before a day is reversed the module reads billing's state of its charges (`IBillingStatusProvider.GetStatesAsync`),
and a waived day is neither reversed nor charged again, whatever its bed class turns out to be.

## Settings, numbers, notifications, jobs, seed
* Settings: `inpatient.bedDayPolicy` (`MidnightCensus` | `CalendarDay`), `inpatient.marGraceMinutes` (5–240, default 30: a dose due shows overdue after it, and a dose of a slot is not charted as given more than it before its time), `inpatient.verbalOrderCountersignHours` (1–72, default 24; lengthening either waits for a second administrator, SettingGuard). The bed board, the round and the downtime sheet also read Clinical's `clinical.pews.enabled` for each stay's facility (off by default; clinical.md, *Early warning scores*).
* Number series: `admission` → `{FAC}IP{YY}{SEQ:6}`, yearly reset.
* Notifications (platform templates, by SMS and on WhatsApp once each WhatsApp template is switched on; in the patient's
  language): `admission.admitted` {name, ward, bed, doctor}; `discharge.completed` {name} (SMS, and on WhatsApp text only);
  `discharge.summary` {name} on WhatsApp instead of it, with the stay's signed discharge summary as the template's
  document header, when the stay has a signed summary, that template is in use and the patient's mobile number is
  verified (`VerifiedNumbers`, ASVS V6.6.1); any other discharge gets `discharge.completed` on WhatsApp. A record in a protected category gets
  neither on a number another patient shares (`SharedNumbers`): they name the ward and the doctor.
* Job: `CountersignOverdueJob` — every 15 minutes when `PlatformOptions.RunsJobs`: tells the doctor and the nurses in charge of each verbal or telephone order, and each nurse's stop, past its countersign time (once each); and the nurses in charge of each urgent transfer not accepted within the hour (once each).
* Job: `MarChartAheadJob` — every 15 minutes when `PlatformOptions.RunsJobs` (with several servers, on the one holding the job lease): keeps each medication chart line a day ahead (*The chart a day ahead*). One line that cannot be charted is logged and never stops the others.
* Job: `RestraintAlertJob` — every 5 minutes when `PlatformOptions.RunsJobs`: tells the nurses in charge, once for each overdue period, of each restraint check that is overdue, and the nurses in charge, the ordering doctor and the consultant of each restraint order that lapsed with the patient still restrained (*Restraints*).
* Job: `EarlyWarningReminderJob` — every 5 minutes when `PlatformOptions.RunsJobs`: reminds the consultant and the nurses in charge, once, of each early-warning escalation (NEWS2, PEWS or MEWS) unanswered after 30 minutes, urgent or emergency.
* Job: `BedDayChargeJob` — runs at start-up and hourly when `PlatformOptions.RunsJobs`; posts missing bed/nursing days of active and recently discharged admissions (`InpatientChargeService.StaysDueAsync`) and retries unaccepted consultant-visit charges. A day or visit billing refuses is kept by billing until it is charged: System health warns of it, the stay's final bill and discharge wait for it, and the stay's days are posted again however long ago it ended (`docs/modules/billing.md`, automatic charges); a ward's bed charge, and the one a stay in progress took with its bed, can't be taken out of use meanwhile (`docs/modules/masters.md`). Each bed day tells Billing whether the bed was in a critical-care ward (`Ward.IsCriticalCareType`: ICU, NICU, PICU, HDU) or a room, which decides its GST (room rent above ₹5,000 a day, see `docs/modules/billing.md`).
* Seed `InpatientSeeder` (Order 160, only with `SeedDemoData`): GWM General Ward — Male (12, BED-GEN), GWF General Ward — Female (12, BED-GEN), SPW Semi-Private (8 in 4 rooms, BED-SEMI), PVT Private (8 rooms, BED-PVT), DLX Deluxe (4 rooms, BED-DLX), ICU (8, BED-ICU, monitors, 4 ventilators), NICU (6, BED-NICU).

## Tables (schema `inpatient`)
`wards`, `rooms`, `beds`, `housekeeping_tasks`, `admissions`, `bed_assignments`, `bed_day_charges`,
`consultant_visits`, `nursing_notes`, `shift_handovers`, `intake_output_entries`, `nursing_assessments`,
`medication_orders`, `medication_administrations`, `early_warning_escalations`, `transfer_requests`, `care_plan_problems`,
`care_plan_evaluations`, `restraint_episodes`, `restraint_checks`. The policy number is AES-GCM encrypted (`IFieldProtector`).
