# Clinical module (`clinical`)

EHR / EMR physician desktop, e-prescribing, clinical orders, discharge summaries, medical records with ICD coding (MRD)
and master health checkups (MHC). Project: `src/server/Modules/HyFib.HealthCare360.Modules.Clinical` (layer 4,
references Patients, Scheduling and SupplyChain; the last two read-only, for the doctor's appointments on the worklist
and the prescribers' drug search). Database schema: `clinical`.
Tests: `tests/Modules/HyFib.HealthCare360.Modules.Clinical.Tests`.

| Requirement | Where |
|---|---|
| EHR-01 longitudinal record | Encounters, vitals, allergies, diagnoses/problems, notes, procedures (see *Procedures*), immunisations, orders, prescriptions, discharge summaries; `GET /emr/patients/{id}/timeline` |
| EHR-02 timeline by type/kind of care/department/date | `GET /emr/patients/{id}/timeline?types=&encounterTypes=&from=&to=&departmentId=` |
| EHR-03 banner flags | `GET /emr/patients/{id}/summary` (allergies with `allergyStatus`, alerts, problems, current medicines, last vitals + flags) for the chart; `GET /emr/patients/{id}/flags` (allergies and alerts alone, `clinical.flags.read`) for every other clinical screen's banner (see *Banner flags on every clinical screen*); `GET /emr/patients/{id}/allergies/status`, "no known allergies"; real-time `clinical.flags.changed` on `patient:{id}` |
| EHR-04/06/07 documents, consent, break-the-glass | Patients module (documents: see *Patient documents (EHR-04)*; consents: see *Consents (EHR-06)*); every clinical read goes through `PatientAccessGuard` + `IAuditLogger.PatientRecordAccessedAsync` (`ClinicalAccess`) |
| INT-BIO patient identity verification | Patients module: checking a patient's identity with their Aadhaar fingerprint (see *Identity checks (INT-BIO)*) |
| EMR-01 worklist | `GET /emr/worklist` (queue, the doctor's appointments, open encounters, unsigned notes, draft prescriptions, results to review, chart deficiencies) and the ward round `GET /inpatient/rounds` (Inpatient module); see *The doctor's worklist (EMR-01)* |
| EMR-02..07 | Encounters (SOAP, follow-up, referral, sign, amend), templates, vitals, diagnoses (ICD), orders, prescriptions, favourites; voice dictation into a SOAP draft with ICD suggestions (*Dictate with AI*, AI module); the previous visit summary on the encounter workspace (`GET /emr/encounters/{id}/previous-visit`) |
| ERX-01..06 | Prescriptions, favourites/templates, safety checks, signing → `PrescriptionSigned`, the printed A5 prescription and its PDF with QR verification, refills/repeat, Schedule H1/X confirmation + register. ERX-04: bilingual (English/Hindi) directions, the prescriber's council registration number, the doctor's own DSC signature from HC360 Desktop (see *Signing with the doctor's DSC*) and the QR code that re-verifies it |
| MRD-01..06 | ICD-10 / ICD-10-PCS catalogues + ranked search + WHO ICD-API lookup, coding at discharge, chart deficiencies, record requests, retention/archival, morbidity index |
| MHC-01..05 | Packages (billable service items), bookings, itinerary, doctor summary, consolidated report, corporate batches |
| IMG-02/03 (the record's part) | Released lab, imaging and cardiology reports open from the chart's timeline and orders, with an imaging study's images and the PACS viewer; see *Results on the patient's record* |

All paths below are under `/api/v1`. Lists accept `page`, `pageSize`, `search` where noted. Updates carry `version`
(PostgreSQL `xmin`); a stale version returns 409. Dates in query strings are IST calendar dates.

## Permissions

| Permission | Purpose | Default roles |
|---|---|---|
| `clinical.emr.read` | Read the clinical record | Doctor, Nurse, MrdOfficer |
| `clinical.flags.read` | See allergies and alerts on the patient banner, without the chart | Doctor, Nurse, MrdOfficer, Pharmacist, LabTechnician, Pathologist, Radiographer, Radiologist, CardiologyTechnician, Cardiologist, OtCoordinator, DialysisTechnician, Physiotherapist, BloodBankOfficer, Dietitian |
| `clinical.emr.write` | Encounters, diagnoses, notes, procedures, referrals, checkup summaries, result acknowledgement | Doctor |
| `clinical.encounters.sign` | Sign/amend encounters, sign notes | Doctor |
| `clinical.vitals.record` | Record vitals | Doctor, Nurse |
| `clinical.allergies.manage` | Record/update allergies | Doctor, Nurse |
| `clinical.alerts.manage` | DNR, fall-risk, isolation, infection-control, pregnancy alerts (DNR is put on, and asked to come off, only by a holder of `clinical.encounters.sign`: a doctor) | Doctor, Nurse |
| `clinical.immunizations.record` | Record immunisations | Doctor, Nurse |
| `clinical.orders.place` | Place/cancel orders | Doctor |
| `clinical.templates.manage` | Templates, order sets, interaction and dose tables | Doctor, HospitalAdmin |
| `clinical.prescriptions.write` | Draft/check/repeat prescriptions | Doctor |
| `clinical.prescriptions.sign` | Sign/cancel prescriptions | Doctor |
| `clinical.prescriptions.refill` | Issue an authorised refill | Doctor, Pharmacist |
| `clinical.drug_safety.approve` | Approve, as the pharmacy and therapeutics committee, a drug interaction switched off or made less severe, or a maximum dose raised or switched off, that someone else asked for | Pharmacist, HospitalAdmin |
| `clinical.discharge_summary.write` | Draft/sign/amend discharge summaries (a planned discharge waits for the signed summary: `DischargeSummaryDischargeHold`, below) | Doctor |
| `mrd.coding` | Clinical coding and verification | MrdOfficer |
| `mrd.records` | Charts, deficiencies, record requests, archival, morbidity report | MrdOfficer, HospitalAdmin |
| `mrd.births.record` | Record births in the hospital (Form 1; Form 3 for a still birth) | Doctor, Nurse, MrdOfficer |
| `mrd.deaths.certify` | Certify the cause of death (MCCD, Form 4) | Doctor |
| `mrd.deaths.confirm` | Confirm, as a second doctor, a death certificate another doctor certified, before it is reported; approve an emergency death closed without its certificate (pending the post-mortem, or through the emergency override) | Doctor |
| `mrd.vital.register` | The births and deaths registers, and reporting them to the Registrar | MrdOfficer, HospitalAdmin |
| `mrd.idsp.report` | Notifiable diseases (IDSP): the cases, the weekly P and L forms to IHIP, the outbreak alerts | MrdOfficer, QualityManager |
| `clinical.er.board` | The ER board and the cases on it | Doctor, Nurse, FrontOffice, HospitalAdmin |
| `clinical.er.triage` | Triage emergency patients on the ESI, and put them in a bay, move them and free it | Nurse, Doctor |
| `clinical.er.disposition` | See emergency patients and decide where they go; approve another doctor's request to close a case as absconded | Doctor |
| `clinical.er.mlc` | Enter medico-legal cases in the MLC register and record the police intimation, a sexual-assault victim's examination and its report, and write and sign the wound certificate | Doctor |
| `clinical.ams.approve` | Approve or reject restricted antibiotics and review antibiotic courses (grant it to the ID physician and clinical pharmacist the hospital names) | Pathologist |
| `clinical.ams.read` | The stewardship queue and report | Doctor, Nurse, Pharmacist, Pathologist, QualityManager |
| `mrd.mlc.register` | The MLC register | MrdOfficer, HospitalAdmin |
| `mrd.catalogue.import` | Import the WHO ICD-10 and CMS ICD-10-PCS catalogue files (changes every user's code lists) | HospitalAdmin |
| `healthcheck.manage` | Bookings and corporate batches; reads the packages | HospitalAdmin, FrontOffice |
| `healthcheck.packages.manage` | Create and edit health packages (until this permission existed, `healthcheck.manage` did: a role of the hospital's own that keeps the packages needs it added) | HospitalAdmin |

## Endpoints

### EMR — physician desktop (`/emr`, tag EMR)

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/emr/worklist?date&practitionerId&departmentId` | emr.read | → `EmrWorklist` (defaults: today and the signed-in doctor; department optional; restricted patients masked, see below). `appointments`: the doctor's bookings for the day in slot order, or the department's when no doctor is chosen, without cancelled and rescheduled ones; each with its status, visit type, video flag, and once checked in the visit, queue token and encounter. On a queue entry and a booking, `encounterId` and `encounterStatus` are the visit's latest note, whoever wrote it, and `consultEncounterId` the note *Start* or *Continue* opens: the signed-in doctor's own note on the visit; else the visit's open note when they cover for its author or supervise the resident who wrote it; or none, when they start their own beside a colleague's open note (one open note per visit and doctor); for an account that writes for a doctor (a scribe, a nurse), the visit's latest note, as before. *Open note* on a patient seen opens the visit's latest note |
| POST | `/emr/results/{id}/acknowledge` | emr.write | `AcknowledgeResultRequest{note}` → 204. Another doctor's **critical** result: only a doctor on the same stay's care team or one the ordering doctor handed over to (403 `result.not_covering`; see *Who signs off another doctor's work*) |
| GET / POST | `/emr/handovers`, `/emr/handovers/{id}/end` | emr.read / emr.write | The signed-in doctor's handovers now, given and received (`DoctorHandoverDto[]`); `RecordHandoverRequest{toPractitionerId, until, patientId?, note?}` → `DoctorHandoverDto` (recorded by the doctor who hands over, from an account linked to them, 403 `handover.doctor_only`; to another active doctor, for up to 7 days); `EndHandoverRequest{version}` ends it early (either doctor, 403 `handover.not_party`) |
| GET | `/emr/patients/{patientId}/summary` | emr.read | → `PatientClinicalSummary` (patient, `allergiesEverRecorded`, `allergyStatus` (`Recorded`\|`NoKnownAllergies`\|`NotRecorded`), allergies, alerts, activeProblems, currentMedications, lastVitals+flags, recentEncounters(5), resultsAwaitingReview) |
| GET | `/emr/patients/{patientId}/flags` | flags.read or emr.read | → `PatientFlags{allergyStatus, allergies[AllergySummary], alerts[AlertSummary]}`: the summary's flags alone (same rule, same order: most severe first, alerts in force today). The safety facts' guard, as the allergy and alert lists have it (`ClinicalAccess.OpenSafetyFactsAsync`): closed (403 `patient.restricted`) only for a restricted (VIP) record, not for one in a sensitive category, whose allergies the pharmacist, the laboratory and imaging still need (`SafetyFlagsOnConfidentialRecordTests`); a PHI-access audit entry ("Viewed allergies and alerts"); 404 for an unknown patient |
| GET | `/emr/patients/{patientId}/timeline?types=Encounter,Vitals,…&encounterTypes=OutPatient,InPatient,…&from&to&departmentId&page` | emr.read | → `PagedResult<TimelineEntry>` (types: Encounter, Vitals, Diagnosis, Prescription, Order, Note, Immunization, Document, DischargeSummary, Result, Procedure). `encounterTypes` (OutPatient, InPatient, Emergency, Telehealth, HealthCheckup) and `departmentId` keep the matching encounters and the entries recorded in one of them; documents and entries recorded outside an encounter then drop out. An unknown name is a 400 on `types` or `encounterTypes`. A `Result`'s `id` is the released report's id in its department and `reportKind` (`Laboratory`, `Radiology`, `Cardiology`; null on other entries) says which (see *Results on the patient's record*) |
| GET | `/emr/patients/{patientId}/medications` | emr.read | → `CurrentMedication[]` |
| GET | `/emr/patients/{patientId}/encounters?type&page` | emr.read | → `PagedResult<EncounterListItem>` |
| POST | `/emr/encounters` | emr.write | `StartEncounterRequest{patientId, visitId?, admissionId?, type?, departmentId?, practitionerId?, templateId?, chiefComplaint?}` → 201 `EncounterDetail` (409 `encounter.already_open` with `encounterId`; 400 on `admissionId` unless it is this patient's own stay, which the orders and prescriptions made in the encounter take). A doctor starts an encounter in their own name, whatever the sign-off settings: `practitionerId` is for an account not linked to a doctor, or linked to a nurse's or therapist's practitioner record (a scribe), and another doctor's from a doctor's account (a consultant, resident or visiting doctor, `PractitionerKinds.Doctors`) is refused (403 `encounter.own_name`). With `visitId`, this call starts the visit and puts its queue token in service (from waiting, called, skipped or no-show; a token in service or closed is left as it is) in the same transaction, and pushes the change to the queue screens: the worklist's *Start* is this one call, with no `POST /queue/{id}/start` beside it. Sent together, the two raced for the visit and the one saved second was refused with 409 "changed by someone else". A write to the visit, its token or its appointment saved first, such as the front desk starting the token from the queue screen, makes the start read them again and start over, up to three tries (`ConsultationStartTests`). Two starts of the doctor's note on one visit at the same moment make one encounter: the database refuses the second, which then answers the 409 with the first's id (see *One open encounter per visit and doctor*) |
| GET | `/emr/encounters/{id}` | emr.read | → `EncounterDetail` (SOAP, follow-up, referral, amendments; `signedByName`, the doctor who signed it, and `amendedByName`, who made the latest amendment, which the printed consultation summary names; `mayWrite` and `maySign`, what the signed-in user may do with the open note, false for both once it is signed). The workspace shows another doctor's open note, which `mayWrite` false says the user may not write, to read: no Save or Sign, its fields and diagnoses locked, with *Start my own note* for the visit; a scribe's (`maySign` false) is saved, not signed |
| GET | `/emr/encounters/{id}/previous-visit` | emr.read | → `PreviousVisitResponse{previous}`: the previous visit summary the encounter workspace shows (EMR-02..07), of the patient's latest signed or amended encounter that started before this one, at any facility; null when there is none. Never the encounter itself, a later one or one still in progress. `PreviousVisitSummary{encounterId, type, status, startedAt, practitionerName, departmentName, chiefComplaint, diagnoses[], assessment, plan, followUpDate, followUpAdvice, medicines[{drugName, strength, dose, frequency, durationDays, instructions}], vitals}`. Diagnoses leave out the differential ones (only considered, not found); medicines are those of its signed prescriptions (a draft is not what the patient was given); `vitals` is the last set recorded in it, flagged for the patient's age on that day. Each read is recorded as "Viewed previous visit" (`PreviousVisitTests`) |
| PUT | `/emr/encounters/{id}` | emr.write | `UpdateEncounterRequest{chiefComplaint, historyOfPresentIllness, examination, assessment, plan, followUpDate, followUpAdvice, referral*, version}`. By the encounter's author, a doctor covering for them, or a scribe (403 `encounter.not_author`; see *Who signs off another doctor's work*). A follow-up date set or moved is between today and two years ahead (400 on `followUpDate`); one left as it was is kept, however old the note (`EncounterFollowUpRule`) |
| POST | `/emr/encounters/{id}/sign` | encounters.sign | `SignEncounterRequest{version}` → `EncounterDetail`. By the author or a doctor covering for them, as themselves (403 `encounter.not_author`, or `encounter.doctor_required` from a scribe). For an out-patient note, a follow-up date that has passed by the day of signing is refused (422 `encounter.follow_up_passed`); a note of a stay, or an in-patient one, books no follow-up and is not checked: the follow-up is booked for a date after the day of signing, so the note would book none and no one would be told; the doctor moves the date or takes it off (the workspace asks before signing, and its sign dialog says when a date of today books no follow-up visit) |
| POST | `/emr/encounters/{id}/amend` | encounters.sign | `AmendEncounterRequest{reason, …content, version}` → 200 `EncounterDetail` from the encounter's author; → 202 `ApprovalRequestDto` (`clinical.encounter_amend`) from any other doctor, made when the author or the head of the encounter's department approves (see *Who signs off another doctor's work*). Either way the original is kept in the amendment history. The follow-up date is checked only where the amendment sets or moves it, so a note corrected after its follow-up date keeps the follow-up it booked (moving the date moves the follow-up, taking it off cancels it); an approval made after a date it moves has passed changes nothing (422 `encounter.follow_up_passed`) |
| GET / POST | `/emr/patients/{patientId}/vitals` | emr.read / vitals.record | `RecordVitalsRequest{encounterId?, visitId? (the visit the set is taken for: the patient's own, and the encounter's when both are given, else 400 on `visitId`; without it, the encounter's visit, else the patient's one open out-patient visit or teleconsultation of the day; see *The out-patient journey's clinical steps*), recordedAt?, temperature, temperatureUnit, pulse, respiratoryRate, systolicBp, diastolicBp, spO2, onSupplementalOxygen, heightCm, weightKg, painScore, bloodGlucose, glucoseTiming, gcs, notes, consciousness? (ACVPU: Alert, NewConfusion, Voice, Pain, Unresponsive), spO2Scale (Scale1 default; Scale2 only when a doctor prescribed a target of 88–92 %), respiratoryDistress? (None, Mild, Moderate, Severe: a child's work of breathing, scored on PEWS)}` → `VitalsDto` with `flags`, `earlyWarning` (the set's score on the patient's chart: NEWS2, PEWS where switched on, or MEWS), `earlyWarningNote` (why it has none: PEWS not switched on, or none of the chart's parameters taken), `obstetricStage` (Pregnant, Postnatal, or null) and `news2` (the same score when the chart is NEWS2, else null); see *Early warning scores* below |
| POST | `/emr/patients/{patientId}/vitals/preview` | vitals.record | same request → `VitalFlag[]` (nothing saved) |
| POST | `/emr/vitals/{id}/entered-in-error` | vitals.record | `EnteredInErrorRequest{reason}` |
| POST | `/emr/visits/{visitId}/vitals-not-taken` | vitals.record | `VitalsNotTakenRequest{reason}` (5 to 300 characters) → 201 `VitalsNotTakenDto`; why an out-patient visit's vital signs were not taken (SRS OPW-03), once per visit: 409 `vitals.not_taken_recorded`, 422 `vitals.already_recorded` (a set is recorded for the visit), `opd.not_outpatient`, `visit.closed`; audited `vitals.not_taken` (Warning) |
| POST | `/emr/visits/{visitId}/no-medicines` | prescriptions.sign | `NoMedicinesPrescribedRequest{note?}` (up to 500 characters) → 201 `NoMedicinesPrescribedDto`; the consultation ends with no medicines prescribed (SRS OPW-04), once per visit: 409 `prescription.no_medicines_recorded`, 422 `prescription.signed_for_visit` (a prescription is signed for the visit), `prescription.draft_open` (sign or cancel the draft first), `opd.not_outpatient`, `visit.closed` |
| GET / POST | `/emr/patients/{patientId}/allergies` | emr.read / allergies.manage | `RecordAllergyRequest{allergen, type, reaction, severity, onsetDate, notes}` → `AllergyDto` (409 `allergy.duplicate`). Recording an allergy removes a "no known allergies" statement in the same save |
| PUT | `/emr/allergies/{id}` | allergies.manage | `UpdateAllergyRequest{reaction, severity, status, statusReason, notes, version, changeReason?}`. Re-activating an allergy also removes a "no known allergies" statement. A higher severity, active again, the reaction and notes → 200 `AllergyDto` at once. An active allergy made inactive, resolved or entered in error (reason in `statusReason`), or given a lower severity (reason in `changeReason`, 400 without it), → 202 `ApprovalRequestDto` (`clinical.allergy_change`): a prescriber (`clinical.prescriptions.sign`) who did not ask approves it, and the allergy stays as it is in every check and on the banner until then (maker-checker slice 7; made only over the allergy as asked, `approval.stale`; audited `allergy.changed_with_approval`). The allergy list shows what waits (`pendingChange`); another such change while one waits is 409 `approval.already_requested` |
| GET | `/emr/patients/{patientId}/allergies/status` | emr.read | → `AllergyStatusDto{status: Recorded\|NoKnownAllergies\|NotRecorded, recordedAt?, recordedByName?}` (see *No known allergies*); restricted-record guard and PHI audit like the allergy list |
| POST | `/emr/patients/{patientId}/allergies/none` | allergies.manage | no body → 200 `AllergyStatusDto` (`NoKnownAllergies`). 409 `allergy.active_exist` (`data.activeAllergies`) while an active allergy exists; idempotent (repeats return the existing statement); 422 `patient.merged` on a merged-away UHID; publishes `clinical.flags.changed` |
| GET / POST | `/emr/patients/{patientId}/alerts` | emr.read / alerts.manage | `RaiseAlertRequest{type, title?, detail?, severity?, expiresOn?, deliveredOn?}` → `PatientAlertDto` (with `deliveredOn`). DNR only by a doctor (`clinical.encounters.sign`; 403 `alert.dnr_doctor_only`) and with no end date (400): it records the treating doctor's documented decision, at once. A pregnancy flag's end date is the expected delivery date; `deliveredOn` (pregnancy flags only, today or within the last six weeks, else 400) records the day she delivered elsewhere or before the birth register has it: the title reads "Postnatal: delivered …" and the flag ends six weeks after it unless an end date is given. Both put her vital signs on the maternity early warning chart (*Early warning scores*). A pregnancy flag (with or without `deliveredOn`) on a patient registered as male → 400 on `type`. The list shows a DNR asked to come off (`pendingChange`) |
| POST | `/emr/alerts/{id}/deactivate` | alerts.manage | `DeactivateAlertRequest{reason}` → 200 `PatientAlertDto`. DNR: only a doctor asks (403 `alert.dnr_doctor_only`), → 202 `ApprovalRequestDto` (`clinical.dnr_lift`), and a second doctor (`clinical.encounters.sign`, never the one who asked) takes it off; it stays on the banner and the wristband until then, as taking it off overrides a documented end-of-life decision (maker-checker slice 7; audited `alert.dnr_lifted`) |
| GET | `/emr/patients/{patientId}/diagnoses?encounterId&problemsOnly` | emr.read | → `DiagnosisDto[]` |
| POST | `/emr/encounters/{encounterId}/diagnoses` | emr.write | `AddDiagnosisRequest{icdCode?, title?, type, isPrimary, onsetDate, status, notes}`. An open encounter's diagnoses are written as its note is, as they print on its summary under its doctor's name: by its author, a doctor covering for them, or a scribe (403 `encounter.not_author`) |
| PUT | `/emr/diagnoses/{id}` | emr.write | `UpdateDiagnosisRequest{type, isPrimary, status, onsetDate, notes, version}`. One of another doctor's open encounter is changed as its note is (403 `encounter.not_author`); one of a signed encounter, the patient's problem list, by anyone who may |
| GET / POST | `/emr/patients/{patientId}/notes` | emr.read / emr.write | `WriteNoteRequest{encounterId?, admissionId?, type, title?, body}` → `ClinicalNoteDto`. The encounter and the admission must be this patient's (400 on `encounterId` or `admissionId`). Once signed, a note is served by the FHIR API to providers the patient's consent covers ([interop.md](interop.md#documentreference)); a counselling note only under a consent that names counselling notes |
| PUT | `/emr/notes/{id}` | emr.write | `EditNoteRequest{type, title, body, version}` (author only, unsigned only) |
| POST | `/emr/notes/{id}/sign` | encounters.sign | `SignNoteRequest{version}` |
| POST | `/emr/notes/{id}/addendum` | emr.write | `AddendumRequest{body}` → new note with `amendsNoteId`, kept by the facility where it is written. A signed note other than a counselling note also downloads as an ABDM health document carrying every addendum signed to it, wherever written, and links to the patient's ABHA from the note ([interop.md](interop.md#the-documents)); an addendum goes only with its note |
| GET / POST | `/emr/patients/{patientId}/immunizations` | emr.read / immunizations.record | `RecordImmunizationRequest{encounterId, vaccineName, vaccineCode, doseNumber, administeredOn, route, site, batchNumber, manufacturer, expiryDate, administeredBy, isExternal, nextDueOn, notes}`. A dose keeps the facility it was recorded at (the user's, else the encounter's, else the patient's registered facility): the custodian of its ABDM immunisation record ([interop.md](interop.md#the-documents)); the history itself is the patient's in every facility. An `encounterId` must be one of this patient's encounters (422 `immunization.encounter_not_patients`) |
| POST | `/emr/immunizations/{id}/entered-in-error` | immunizations.record | `EnteredInErrorRequest{reason}` |
| GET | `/emr/vaccines` | immunizations.record | → `VaccineChoiceDto[]{code, name, route}`: the card codes the form offers (`VaccineCodes`: the National Immunisation Schedule and the usual adult, travel and private vaccines). A dose recorded with one of them is sent to other providers as its SNOMED CT vaccine code ([interop.md](interop.md#immunization)); choosing one in the form names the vaccine and fills in its usual route |
| GET / POST | `/emr/patients/{patientId}/procedures?includeEnteredInError` | emr.read / emr.write | `RecordProcedureRequest{encounterId?, performedAt, code?, display?, performerPractitionerId?, performerName?, side, bodySite?, outcome?, notes?}` → 201 `ProcedureDto` (see *Procedures*); the list is newest first, from every facility, with a PHI-access audit entry ("Viewed procedures") |
| PUT | `/emr/procedures/{id}` | emr.write | `CorrectProcedureRequest{…same fields, reason}` → `ProcedureDto` (`Amended`); 422 `procedure.entered_in_error` once voided |
| POST | `/emr/procedures/{id}/entered-in-error` | emr.write | `EnteredInErrorRequest{reason}` → `ProcedureDto` (`EnteredInError`); 422 `procedure.already_voided` |
| GET | `/emr/templates?specialtyCode&search&includeInactive` | emr.read | → `TemplateListItem[]` (shared + own personal) |
| GET | `/emr/templates/{id}` | emr.read | → `TemplateDto` (SOAP defaults, complaints, default orders, medicines) |
| POST / PUT | `/emr/templates`, `/emr/templates/{id}` | templates.manage | `SaveTemplateRequest`. Saving replaces the default medicines; the template's audit event lists them as they were and as they are (`medications`) |
| GET / POST / DELETE | `/emr/favourites`, `/emr/favourites/{id}` | emr.read / emr.write or prescriptions.write | `SaveFavouriteRequest{kind: Order|Drug, label, serviceItemId?, drugItemId?, dose defaults…}` |
| GET | `/emr/drugs?search&take` | prescriptions.write | → `PrescribableDrug[]` (see *Drug search*); `take` defaults to 20, capped at 50 |

#### Procedures

`ProcedureRecord` (`clinical.procedure_records`) holds the procedures done for the patient as structured data (EHR-01), apart
from the free-text "Procedure" note and MRD coding. A record has the time it was done, a code from the procedure
catalogue (`mrd/procedure-codes`, ICD-10-PCS; a code not in the catalogue is a 400 on `code`) or a description alone
(`display`, which otherwise defaults to the code's title), the performer (a practitioner, or a name for someone from
elsewhere; neither means the recording doctor), side, site, outcome and notes, and optionally the encounter it was done
in (its admission and visit are copied). A correction changes the fields and leaves the record `Amended` with the reason
(the previous values are in the data-change audit); a record made in error is `EnteredInError` with the reason, kept
for the audit trail but off the timeline. Operations completed in the theatre arrive on their own (`Source`
`OperationTheatre`, see *Events*). The chart's *Procedures* tab lists, records, corrects and voids them.

A procedure that reveals what a sensitive diagnosis would puts the patient's record in its category in the same save,
recorded, corrected to it or completed in theatre (`SensitiveCategories.FromIcd10Pcs`): one ending a pregnancy (ICD-10-PCS
root operation Abortion, `10A`, every approach and device; the catalogue's suction evacuation is one) the MTP category,
as an O04 diagnosis does; electroconvulsive therapy (`GZB`) the mental health category, as an F20–F69 diagnosis does.
A record is never taken out of a category here (a doctor does that with a reason). A procedure named in words without a
code puts the record in no category; the MTP register does for a termination. The `SensitiveProcedures` migration puts
the records already kept in the category, leaving out procedures marked as entered in error.

#### Results on the patient's record (IMG-02, IMG-03)

A lab, imaging or cardiology report is on the chart once Diagnostics releases it (`DiagnosticReportReleased`, see
*Events*): as a *Result* on the timeline, which names the report and its department (`id`, `reportKind`), and on its
order line, which the release completes with the report's id as `resultReference`. Clinical keeps only that id and
kind (`ResultReview`): it may not read Diagnostics' tables. The chart opens the report in a dialog (`ResultDialog`, the
worklist's result review without the note and *Acknowledge*) through the department's own endpoints, so their
permissions, released-only rule, restricted-record guard and PHI audit apply as on the department's screens:

| Report | The chart asks | It shows | Permission |
|---|---|---|---|
| Lab | `GET /lab/reports/{id}` | The results with their flags and reference ranges; Print and Download PDF of the printed report (`…/document`, `…/pdf`); *Full report* opens the lab report screen | `lab.orders.read` |
| Imaging | `GET /radiology/reports/{id}` for the study, then `GET /radiology/studies/{studyId}` and `…/report` | The signed report as the study screen shows it, with Print and Download PDF; once the study is linked with PACS (`pacsLinkedAt`), its series, thumbnails and image viewer (`…/images`) and *Open in PACS viewer* (`…/viewer`); *Open study* opens the study screen | Report: `radiology.studies.read` or `radiology.reports.write` (both endpoints allow them). Images and viewer: `radiology.images.view` |
| Cardiology | `GET /cardiology/reports/{id}` for the study, then `GET /cardiology/studies/{studyId}` | The signed report with Print and Download PDF; *Open in PACS viewer* once the PACS holds the study's DICOM files; *Open study* opens the study screen | `cardiology.studies.read` (or `cardiology.studies.manage`, `cardiology.reports.verify`) |

* The timeline opens a result's report only for staff who may open that department's reports; for anyone else a result
  leads to the *Orders* tab, as before. A completed order line, on the chart's *Orders* tab and in the consultation,
  offers *View report* on the same terms. Images and the PACS viewer are offered only for a study linked with PACS, and
  only to staff who may see images (not nurses, by default).
* Restricted (VIP) records: the chart opens only through the restricted-record guard, and each department endpoint
  checks it again, so no report, study or image is shown without access; the dialog then says the record is restricted.
  The report-to-study look-ups return ids and the report's status only.
* The departments read in the signed-in facility, as on their screens: a result released at another of the hospital's
  facilities is on the timeline, which spans every facility, but its report opens there only; the dialog says so.
* The doctor's worklist shows the same report in its result review, with the note and *Acknowledge*.

### Clinical orders and e-prescribing (`/clinical`)

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| POST | `/clinical/orders` | orders.place | `PlaceOrderRequest{patientId, encounterId?, visitId?, admissionId?, priority, clinicalNotes, items[{serviceItemId, notes, quantity?}], orderSetId?, confirmDuplicates}` → 201 `OrderDto` (409 `order.duplicate` lists pending duplicates). The `admissionId`, sent or taken from the encounter, must be this patient's own stay in the user's facility (`StayOwnership`, asked of Inpatient through `IAdmissionDirectory`): 400 on `admissionId` for another patient's, another facility's or none, before anything is stored. `quantity` (default 1) may exceed 1 only for blood components (≤ 10 units) and physiotherapy/dialysis (≤ 30 sessions); a service listed twice is rejected (422) rather than merged. A service its department charges by itself as it gives it is not ordered (the Platform contract `IChargeOnlyServices`): a new dialyzer, which the dialysis unit charges at its first use; the operation theatre's tariff (its time, the surgeon's and the anaesthetist's fees, implants and consumables), which it charges with each operation; and a cross-match, which the blood bank charges for each unit it cross-matches. 400 on `items`, naming the service and why, asked before the category, so the theatre's implants and consumables (seeded as consumables, which the EMR does not order) are refused with the reason too. Nothing is ordered on an encounter that has ended, whether named or taken from the encounter note: 422 `admission.closed` (the patient was discharged, however the stay ended) or `admission.cancelled`, asked of Inpatient through `IAdmissionDirectory`, and 422 `visit.closed` or `visit.cancelled` for the visit; each names the admission or visit. The order is made under the visit's and the stay's lock (`EncounterLocks`, held to its commit) and reads the visit's row FOR SHARE, so a cancellation or discharge at the same moment either sees the order and withdraws it, or the order sees the encounter closed; a visit closed at the desk at the same moment is waited for the same way |
| GET | `/clinical/orders?patientId&encounterId&visitId&admissionId&status&page` | emr.read | → `PagedResult<OrderDto>` |
| GET | `/clinical/orders/{id}` | emr.read | → `OrderDto` |
| POST | `/clinical/orders/{id}/cancel`, `/clinical/orders/items/{itemId}/cancel` | orders.place | `CancelOrderRequest{reason}` |
| POST | `/clinical/orders/items/{itemId}/status` | orders.place | `UpdateOrderItemStatusRequest{status: InProgress|Completed, resultReference}`, for the work no department closes on the order: procedures at the bedside or in clinic, operations, diets and consultations (`ClinicalOrderService.ClinicianClosedCategories`, the lines the staff app offers *Mark as done* for). A laboratory, imaging or cardiology line is completed by its released report; a dialysis line by the dialysis unit as it gives the sessions ordered; a physiotherapy line by the physiotherapist, *In progress* from the first session given and completed with the referral; and a blood line by the blood bank, *In progress* from the first unit issued and completed when the units ordered all are, or when it closes the request with some of them issued (`ServiceOrderStarted`, `ServiceOrderCompleted`): 422 `order_item.department_closes`, the line left as it was and still cancellable while pending. A dialysis or a blood line in progress can be cancelled too: the sessions given or units issued stay on the record and the bill, and the sessions still booked are cancelled, or the units reserved go back to stock. The staff app does not offer a physiotherapy line in progress for cancelling, as the course goes on once a session is given. On a completed physiotherapy or blood line it offers *View referral* or *View blood request*, for staff who may read the department's records. A department that ends a line's work itself, before any of it is given or its result is reported, cancels the line, with its reason (`ServiceOrderWithdrawn`) |
| GET / POST / PUT | `/clinical/order-sets[/{id}]` | emr.read / templates.manage | `SaveOrderSetRequest{code, name, specialtyCode, description, serviceItemIds, isActive, version?}` |
| POST | `/clinical/prescriptions` | prescriptions.write | `CreatePrescriptionRequest{patientId, encounterId?, visitId?, admissionId?, isInpatient, practitionerId?, notes, advice, refillsAllowed, items[PrescriptionItemRequest]}` → 201 `PrescriptionDto` (Draft); the `admissionId` must be the patient's own stay in the user's facility and still going on (400 on `admissionId` for another patient's, another facility's or none; 422 `admission.closed` / `admission.cancelled`), as for an order. An out-patient prescription names its visit (or an encounter of one) where the facility enforces the out-patient steps: 400 on `visitId` otherwise (SRS OPW-04) |
| GET | `/clinical/prescriptions?patientId&encounterId&status&page` | emr.read | → `PagedResult<PrescriptionListItem>` |
| GET / PUT | `/clinical/prescriptions/{id}` | emr.read / prescriptions.write | `UpdatePrescriptionRequest{notes, advice, refillsAllowed, items, version}` (drafts only) |
| POST | `/clinical/prescriptions/{id}/check` | prescriptions.write | → `SafetyCheckResponse{isBlocked, requiresAcknowledgement, hasControlledDrugs, alerts[SafetyAlert]}` |
| POST | `/clinical/prescriptions/{id}/sign` | prescriptions.sign | `SignPrescriptionRequest{overrideReason?, acknowledgeWarnings, confirmControlledDrugs, version}` → `SignPrescriptionResult{prescription, alerts}`; 422 `prescription.safety_block` / `prescription.warnings_unacknowledged` / `prescription.controlled_confirmation_required` with `data` = alerts (a prescriber whose medical council registration HR shows as lapsed gets a blocking `Registration` alert, see *Prescribing safety*); 422 `prescription.registration_missing` when the prescriber's practitioner record has no medical council registration number, which every prescription carries (MCI ethics regulations 2002, 1.4.1; refills too). The number and council are kept on the prescription as signed, and every copy shows them (the print, the portal, the QR check and the bytes the doctor signs with their DSC), whatever the practitioner record says later; 422 `prescription.generic_missing`, naming the medicine, when a line has no generic name: every physician prescribes by generic name (MCI ethics regulations 2002, 1.5, as amended in 2016), so the print names each medicine by it (a refill too); 403 `prescription.not_prescriber`; 422 `prescription.as_directed_limits_missing`, naming the medicine, when an in-patient line "as directed" (a custom frequency of those words) names neither the least time between doses nor the most doses in 24 hours (`minIntervalHours`, `dosesPerDay`; SRS revision 2.7), which the ward keeps to as it does a medicine given when required; 422 `prescription.prn_interval_missing`, naming the medicine, when an in-patient line given only when required (SOS, or a custom PRN, "as needed" or "as required") does not say the least time between doses (`minIntervalHours` on `PrescriptionItemRequest`, 30 minutes to 72 hours; for no other medicine): the ward gives the next dose no sooner (inpatient.md, *Medicines given only when required*; review MAR-1). A custom frequency that only mentions it in other words ("SOS 6 hourly", "PRN for pain") is refused (400 on `customFrequency`): the doctor chooses SOS and gives the limits. The words, in any spacing, case or punctuation (`DoseCalculator.MentionsWhenRequired`, and `mentionsWhenRequired` in the staff app): SOS, PRN, as needed, as required (or "as reqd", or "as req" as words of their own; not "as requested"), when needed, when required, whenever, if needed, if required, if necessary, as necessary, need-based and on demand, and in Hindi and Tamil the printed directions' SOS ("आवश्यकता होने पर", "தேவைப்படும்போது") and "need" or "if needed" ("ज़रूरत", "தேவைப்பட்டால்", "தேவையானால்", "தேவைக்கேற்ப"). An in-patient line with such a frequency is not signed either (422 `prescription.prn_free_text`, naming the medicine and the text): the request refuses it, but a repeat of a line written before that carries it to the draft. Such a line's `dosesPerDay` is the most doses in 24 hours, a whole number; the dose check and the quantity count it at that most, or at what the least time allows (24 hours over the least time, rounded up), whichever is fewer. A repeat and a refill keep both |
| POST | `/clinical/prescriptions/{id}/cancel` | prescriptions.sign | `CancelPrescriptionRequest{reason}` |
| POST | `/clinical/prescriptions/{id}/repeat` | prescriptions.write | → 201 new Draft (review C-1). An in-patient repeat goes on the source's stay: it is charted and issued there, and is refused (422 `admission.closed` / `admission.cancelled`) once the stay has ended, and a repeat of a restricted antibiotic keeps the stay's stewardship decisions. It goes on the source's encounter and visit only while that visit still goes on (`PrescriptionService.CarriesVisit`): while it is open (checked in or in consultation, as a stay's visit is until discharge), and an out-patient or telehealth visit only on the day, in IST, it began. A teleconsultation's visit is never completed, and an out-patient one is closed only at the queue or the desk, so one open from an earlier day is over in all but name; an emergency, day-care or health check-up visit is closed by its own flow. A repeat in the same teleconsultation keeps the telemedicine rules, and one made after the visit is over (an out-patient repeat months later, whether or not the visit was closed) goes on no old encounter or visit. A refill likewise |
| POST | `/clinical/prescriptions/{id}/refill` | prescriptions.refill | `RefillPrescriptionRequest{overrideReason?, acknowledgeWarnings, confirmControlledDrugs}` → 201 `SignPrescriptionResult` (new signed prescription, `refillOfPrescriptionId`, in the original prescriber's name). Where the DSC is required its `finalCopyAvailable` is false: only that prescriber can make it printable, by signing it with their DSC (*Signing with the doctor's DSC*). 422 `prescription.generic_missing`, before the safety check, when a medicine still has no generic name once the drug master has named its own: one typed in without it before a prescription had to name it. A refill can't be edited, so the message says to repeat the prescription as a new draft and enter the generic name there 422 `prescription.refill_controlled` when a medicine is a controlled drug (Schedule H1 or X, or NDPS, as the drug master says at refill): the doctor writes a new prescription (maker-checker slice 5). A blocking alert found at refill is overridden (`overrideReason`) only by the doctor who wrote the prescription, signed in as themselves: anyone else gets 422 `prescription.refill_needs_prescriber` with `data` = alerts, nothing is used up, the doctor is told ("Refill held for your decision") and the refusal is audited (`prescription.refill_blocked`); another doctor repeats the prescription as their own. 422 `prescription.prn_interval_missing` for an in-patient line given only when required that predates its least time between doses, and 422 `prescription.prn_free_text` for one whose frequency says so only in words ("Q6H PRN"): a refill can't be edited, so the message says to repeat the prescription and enter the limits there. The refill records who issued it (`refilledByName`, `signedByUserId`; audited `prescription.refilled`) |
| GET | `/clinical/prescriptions/{id}/print` | emr.read | → `PrescriptionPrintModel` (letterhead, prescriber qualification + council registration, patient, diagnoses, known allergies, lines with English/Hindi directions, advice, follow-up, `verificationToken`, `verificationPath`, `verificationUrl`) — print `verificationUrl` as the QR code (see *QR verification links*) |
| GET | `/clinical/prescriptions/{id}/document` | emr.read | → `PrintableDocumentDto{title, fileName, pageSize: "A5", landscape, html}`: the printed prescription for the staff app to print (see *Prescription and discharge summary documents*). Same rules as `/print`: signed only (422 `prescription.not_printable`), where the hospital requires the doctor's DSC a valid DSC signature (422 `prescription.digital_signature_required`, `…_untrusted` or `…_invalid`, see *Facility setting*), restricted-record guard, audit "Printed prescription {number}" |
| GET | `/clinical/prescriptions/{id}/pdf` | emr.read | → `application/pdf` attachment `prescription-{number}.pdf`, the same document. Same rules; audit "Downloaded prescription {number} as a PDF"; 503 `pdf.unavailable` when the server cannot make PDFs |
| GET | `/clinical/prescriptions/{id}/signing-content` | prescriptions.sign | → `PrescriptionSigningContent{prescriptionId, prescriptionNumber, format, content (base64 canonical bytes), contentHash, patientName, patientUhid, itemCount}` for HC360 Desktop to sign. The prescribing doctor only (403 `prescription.not_prescriber`, also for another doctor who may sign prescriptions); the bytes name the patient, so the restricted-record guard applies and each fetch is in the PHI access audit ("Fetched prescription {number} to sign with a DSC"); 422 `prescription.signature_off` while the setting is off, `prescription.signature_not_set_up` while the DSC trust folder holds no root (before the doctor enters a PIN), `prescription.not_signed` for a draft or cancelled one; 409 `prescription.already_digitally_signed` |
| POST | `/clinical/prescriptions/{id}/digital-signature` | prescriptions.sign | `AttachDigitalSignatureRequest{signature}` (DER detached CMS, base64, ≤ 64 KB) → `PrescriptionDigitalSignatureDto`. Same rules as `signing-content`, and 422 `prescription.signature_invalid` (the check failed, also for a signing time or a certificate extension that cannot be read; the detail says why), `prescription.signature_time` (signed more than 15 minutes before, or more than 5 minutes after, the server's clock) or `prescription.signature_untrusted` (the certificate does not chain to a root in the DSC trust folder: not a DSC, whatever the policy), `prescription.signer_mismatch` (the certificate is issued to someone other than the prescribing doctor: see *DSC trust folder*) or `prescription.certificate_unsupported` (a name longer than 200 characters, a subject or issuer longer than 1,000, or a serial or thumbprint longer than 128: HC360 cannot keep it). Audited as `prescription.digitally_signed`. Queues the "prescription shared" message if the patient was not told at signing (*Facility setting*) |
| GET | `/clinical/prescriptions/{id}/digital-signature` | emr.read | → `PrescriptionDigitalSignatureDto{state: NotSigned|Valid|Invalid|Untrusted, policy: Off|Optional|Required, signedAt, signerName, signerSubject, certificateSerialNumber, certificateIssuer, certificateThumbprint, contentHash, contentMatchesRecord, chainStatus, chainTrusted, message, finalCopyAvailable}`, re-checked on every read. `chainStatus` is "Trusted" or why the chain does not hold, built against the trust folder as it is now; when the signature itself does not check out the chain is not built and it reads "Not checked: the signature does not check out", never the "Trusted" stored at signing. `finalCopyAvailable`: the DSC rules let the prescription be printed, downloaded and shared (always unless the policy is `Required`, and then only with a Valid signature). `PrescriptionDto` carries the same `finalCopyAvailable` |
| GET | `/clinical/prescriptions/{id}/signature.p7s` | emr.read | → `application/pkcs7-signature` attachment `prescription-{number}.p7s`; 404 until signed with a DSC |
| GET | `/clinical/prescriptions/{id}/signed-content` | emr.read | → `application/json` attachment `prescription-{number}.json`: the exact bytes the DSC signed. They name the patient, so each download is in the PHI access audit ("Downloaded the signed content of prescription {number}") |
| GET / POST / PUT | `/clinical/drug-interactions[/{id}]` | emr.read, templates.manage or drug_safety.approve / templates.manage | `SaveDrugInteractionRequest{drugA, drugB, severity, effect, management, isActive, version?, reason?}`; a change that switches the interaction off, lowers its severity or moves it to another pair answers 202 `ApprovalRequestDto` (`clinical.drug_interaction`; 400 on `reason` without one); the list's `approvalWaitingSince` shows one waiting |
| GET / POST / PUT | `/clinical/dose-limits[/{id}]` | emr.read, templates.manage or drug_safety.approve / templates.manage | `SaveDoseLimitRequest{genericName, maxDailyDoseMg, route, notes, isActive, version?, reason?}`; switching it off, raising it, or moving it to another drug or a narrower route answers 202 (`clinical.dose_limit`) |
| GET | `/clinical/controlled-drug-register?from&to&page` | prescriptions.sign or mrd.records | → `PagedResult<ControlledDrugRegisterDto>`. A line of a patient whose chart the user may not open (a restricted record without `patients.restricted.read`, or a sensitive category the user does not hold; EHR-07) shows the patient's initials and no UHID; the medicine, prescriber and quantity stay (review C-4). Every page read is audited (`clinical.controlled_register.viewed`, with the patients shown in full and those shown by initials) |
| GET | `/clinical/discharge-summaries/by-admission/{admissionId}` | emr.read | → `DischargeSummaryDto` |
| PUT | `/clinical/discharge-summaries/by-admission/{admissionId}` | discharge_summary.write | `SaveDischargeSummaryRequest{patientId, encounterId?, practitionerId?, admittedAt?, dischargedAt?, diagnoses, diagnosisCodes[], presentingComplaints, courseInHospital, procedures, investigationsSummary, conditionAtDischarge, medications, advice, followUpDate, followUpInstructions, version?}`. An admission or an encounter of another patient is refused, in any facility and ended or not (400 on `admissionId`, `StayOwnership`, or on `encounterId`) |
| GET | `/clinical/discharge-summaries/by-admission/{admissionId}/prefill?patientId` | discharge_summary.write | → `DischargeSummaryPrefill` (from diagnoses, orders, prescriptions). The chart opened (guard and PHI audit) is `patientId`'s, and the stay read is that patient's own: 400 on `admissionId` for another patient's, before anything is read; and only that patient's records of a stay HC360 does not know are read |
| POST | `/clinical/discharge-summaries/{id}/sign` / `/amend` | discharge_summary.write | `SignDischargeSummaryRequest{version}` / `AmendDischargeSummaryRequest{reason, …, version}`. Signed and amended only by the stay's consultant or a doctor on its care team, as themselves (403 `discharge_summary.not_care_team`, or `discharge_summary.doctor_required` from an account not linked to a doctor; see *Who signs off another doctor's work*). `DischargeSummaryDto` carries `signedByName` and `amendedByName` (who made the latest amendment); the printed summary keeps its signer's name and signature and names the doctor who amended it beside the amendment ("amended 26 Sep 2026, 11:00 am (Dr Ravi Kumar: dose corrected)") |
| GET | `/clinical/discharge-summaries/{id}/print` | emr.read | → `DischargeSummaryPrint` |
| GET | `/clinical/discharge-summaries/{id}/document` | emr.read | → `PrintableDocumentDto` (`pageSize: "A4"`): the printed discharge summary. Same rules as `/print`: drafts print too, marked "DRAFT — not signed"; restricted-record guard; audit "Printed discharge summary" |
| GET | `/clinical/discharge-summaries/{id}/pdf` | emr.read | → `application/pdf` attachment `discharge-summary-{UHID}-{yyyy-MM-dd}.pdf`, the same document. Same rules; audit "Downloaded discharge summary as a PDF"; 503 `pdf.unavailable` |

A signed or amended summary, and a signed prescription, also download as ABDM health records (NRCeS FHIR documents)
from the Interop module: `GET /abdm/bundles/discharge-summaries/{id}` and `GET /abdm/bundles/prescriptions/{id}`,
permission `abdm.export`, while ABDM health records are switched on. Like the printed copy, the download does not need
the patient's record-sharing consent, and a restricted record needs the right to open it. A cancelled prescription is
not exported, and a prescription is exported only under the DSC rule of its printout
([interop.md](interop.md#abdm-health-records-ehr-08)).

Public (anonymous, rate limit policy `public`): `GET /public/prescriptions/verify/{token}` → `PrescriptionVerification{found, status: Valid|Cancelled, doctor, qualification, registrationNumber, facility, issuedOn, itemCount, prescriptionNumber, digitalSignature?: {state: Valid|Invalid|Untrusted, signerName, certificateSerialNumber, certificateIssuer, signedAt, contentHash, chainTrusted, message}, signaturePath}` — no patient data; the DSC signature, and its chain to the DSC trust folder's roots, are verified again for each answer. `GET /public/prescriptions/verify/{token}/signature.p7s` → the .p7s (404 without a DSC signature).

#### The prescribing-safety tables are loosened by two people (maker-checker slice 5)

The interactions and maximum doses make the alerts every prescriber in the hospital gets before signing (a Major
interaction and a dose above the maximum block signing). A change that adds or strengthens an alert (a new row, a higher
severity, a lower maximum, every route instead of one, switching a row on) or changes only its words is saved at once and
audited (`clinical.drug_interaction_saved`, `clinical.dose_limit_saved`). One that switches an alert off or weakens it
waits: whoever keeps the tables asks with the reason, and someone else who holds `clinical.drug_safety.approve` (the
pharmacy and therapeutics committee: pharmacists and hospital administrators) approves in the Approvals inbox, never the
one who asked (`approval.self`). The request shows the row now and as asked, and what it switches off for prescribers
(`DrugSafetyApprovals`, `DrugSafetyChanges`). The row is changed only if it is still as it was asked against
(`approval.stale`), audited at Warning with both names. Only what alerts now counts: a row already switched off alerts
nobody, so changing it waits for nothing (and switching it on is stricter).

#### QR verification links

`verificationPath` is the server-relative verification API above; it resolves only on the hospital LAN and is kept for
compatibility. `verificationUrl` is the absolute page a phone can open anywhere:
`{portal.baseUrl}/portal/verify/prescription/{token}` (the patient portal's public page, which calls the verification
API). It is null until the prescription is signed or while `portal.baseUrl` is not configured. `portal.baseUrl` is the
hospital's public https address (for example `https://care.nanahospitals.in`); patient links are `{base}/portal/...`.

#### Prescription and discharge summary documents

The server lays out both documents (ADR-012) from the data of the print models, as the staff app's print templates
did (`Documents/PrescriptionDocument.cs`, `Documents/DischargeSummaryDocument.cs`, shared parts and style in
`Documents/ClinicalDocumentParts.cs`). The staff app prints the HTML from `/document`; the PDFs for staff, the portal and
messages are made from the same HTML, so every copy is the same.

| | Prescription | Discharge summary |
|---|---|---|
| Page | A5, or A4 when the **Prescriptions** print template says so | A4 |
| Content | Letterhead with the facility logo and the prescriber's block on the right (name, qualification, specialty, council registration as signed); patient strip (patient, UHID, age / sex, date signed); known allergies (in red, or "none recorded"); diagnosis; ℞ and one row per medicine: the generic name in capitals with the strength and the Schedule H1/X tag ("PARACETAMOL 650 mg"), then the product the doctor chose and its form ("Dolo 650 · Tablet"; the form alone when the product is named by its generic, the shorter name's words beginning the longer's; a line signed before a generic name was asked for prints its name and strength as it did), dose with English directions and the route unless oral, the Hindi line under it (`lang="hi"`), instructions, duration ("Once" for STAT, whole weeks from 14 days), quantity; advice; follow-up; refills allowed; the QR code with the prescription number; "Digitally signed by {certificate name} ({registration no.}) — certificate {serial}, {time}" and "SHA-256 {hash of the signed bytes}" while the doctor's DSC signature checks out (re-checked for every copy: Valid), with the registration number and the prescriber's name, qualification and council as the doctor signed them (from the signed bytes, not the practitioner master as it is today); else, and for an Invalid or Untrusted signature, "Signed electronically on …" (signing in HC360 is not a digital signature under the IT Act); the prescriber's signature image above the name | Letterhead with the facility logo and the consultant's block; "Signed …" (and "amended … (reason)"); patient strip with the admission and discharge dates; diagnosis with ICD-10 codes, presenting complaints, course in hospital, procedures, investigations, condition at discharge, medicines on discharge, advice, follow-up; the emergency line; the consultant's signature image above the name |
| Footer on every page | "Asha Rao · UHID NH-000123 · Prescription NHRX260000123", and "Page X of Y" | "Asha Rao · UHID NH-000123 · Discharge summary · Discharged 25 Sep 2026", and "Page X of Y" |
| Language (PP-06) | English with the patient's language after every label ("Medicine / दवा", "Medicine / மருந்து"), and each duration and the directions in it under them (ERX-04): Tamil when the record's preferred language is Tamil, Hindi for everyone else; medicine names, doses and codes as written | The headings and labels in the patient's language (English for staff; on the portal and in messages the patient's, see print-templates.md); the doctor's text as written |
| File name | `prescription-{number}.pdf` | `discharge-summary-{UHID}-{yyyy-MM-dd}.pdf`: the discharge date in IST, else the signing or admission date |
| Not final | Only signed prescriptions are printed. A draft or cancelled copy would say "DRAFT — not valid for dispensing" or "CANCELLED — do not dispense" at the top and in the footer | A draft says "DRAFT — not signed" at the top and in the footer, and has no signature image |

* The QR code opens `verificationUrl` (see *QR verification links*). Without `portal.baseUrl` the verification code is
  printed without a QR code, as on the lab reports.
* The logo and signatures come from the file store (`DocumentAssets`: PNG, JPEG, WebP or SVG up to 300 KB); a missing
  image is left out. The signature image is printed only once the document is signed.
* Both follow their print template (Hospital setup › Print templates: **Prescriptions**, **Clinical notes**). On
  pre-printed stationery only the doctor's block is printed at the top and the page leaves the blank space set for the
  stationery; the logo can be left off; a closing note ends the document. The consultation summary and the operation
  note, which the staff app prints, follow **Clinical notes** too. See `docs/modules/print-templates.md`.
* Every value is HTML-encoded, and the doctor's text keeps its line breaks.

#### Signing with the doctor's DSC (ERX-04)

Under the IT Act 2000 and the CCA's rules a prescription is digitally signed only with the doctor's own Digital
Signature Certificate (DSC). The doctor first signs the prescription in HC360 as before (safety checks, the pharmacy
queue); then, in HC360 Desktop, **Sign with DSC** on the prescription:

1. The staff app fetches `signing-content`: the prescription's canonical bytes (below), made by the server.
2. It calls the bridge method `dsc.signPrescription` (only from the staff app's own pages). HC360 Desktop reads the
   prescription out of the bytes itself, lists the current user's Windows "My" store and keeps the certificates that
   can sign now: a private key, valid today, key usage digitalSignature or nonRepudiation, not a CA's. A DSC on a USB token
   (ePass, Proxkey, SafeNet…) is there through its vendor's CSP/KSP, so no vendor code is involved. The doctor picks
   one in the Windows certificate dialog, which shows the prescription number, patient, doctor and medicines, and the
   token asks for its PIN.
3. HC360 Desktop returns a **detached CMS/PKCS#7 SignedData** (RFC 5652): SHA-256, the signing time as a signed
   attribute, the signer's certificate and the CA certificates above it that the computer has (the token's software
   installs them; never the root), PKCS#1 v1.5 for RSA keys
   (`System.Security.Cryptography.Pkcs`, MIT; `WindowsInterop/DigitalSignatures/DetachedCms.cs`, shared with the
   server).
4. The server rebuilds the bytes itself and checks the signature (`DetachedCms.Verify`): exactly one signer, SHA-256 or
   stronger, a signature that matches the bytes, a signing time within 15 minutes before and 5 minutes after the
   server's clock, a person's certificate (not a CA's) valid at that time whose key usage allows signing, and one that
   chains to a root in the DSC trust folder (below). It keeps the signature, the bytes, their SHA-256 and the
   certificate's name, subject, serial, issuer and thumbprint on the prescription (`clinical.prescriptions`:
   `digital_signature`, `signed_content`, `signed_content_hash`, `digitally_signed_at`, `signer_*`). A certificate whose
   details do not fit those columns is refused (`prescription.certificate_unsupported`), never cut short. The data
   audit records the two byte columns by their length and SHA-256, not their content, which names the patient.

**DSC trust folder.** Under the IT Act a DSC is issued by a Certifying Authority the CCA licensed, under a CCA India
root. A signature is accepted only from a certificate that chains, at the signing time, to a root certificate in the
server's DSC trust folder: `HealthCare360:Clinical:DscTrustDirectory` in the server's configuration (a relative path
from the data folder), by default `certs\dsc-trust` in the data folder (`DscTrustStore`, `DscTrustAnchors`). The chain
is built with custom root trust: never the operating system's roots, which hold every public web CA and, on a domain,
the hospital's enterprise CA (whose user certificates may sign), and never a root the signature carries. **IT installs**
the CCA India root certificates there (`.cer`, `.crt`, `.der` or `.pem`), downloaded from cca.gov.in with their
thumbprints checked against the ones the CCA publishes; if signatures arrive without their CA's certificate, the
licensed CAs' certificates can go there too (they are used to build chains, never trusted on their own). HC360 does
not ship the roots. The folder is read again when its files change. It is in neither the database nor the backups, so
a reinstall, a restore on new hardware or a failover to the standby needs the roots copied again (DEPLOYMENT.md,
sections 4, 8 and 9). A folder the server cannot read (its permissions, a disk error) trusts nothing, as an empty one
does, and is not an error: every check then reports the signatures as Untrusted, and where the DSC is required those
prescriptions are refused with 422 `prescription.digital_signature_untrusted`, never a 500. While DSC signing is on
(`clinical.prescriptions.signature` not off, at any facility) System health warns when the folder holds no root
(`prescriptions.dsc_trust_empty`, critical where the DSC is required), when it cannot be read
(`prescriptions.dsc_trust_unreadable` with the reason, critical where the DSC is required) or when it holds files that
are not certificates (`prescriptions.dsc_trust_unreadable`, a warning); Clinical adds these through Platform's
`IHealthWarningSource` (`DscTrustHealthWarnings`). While it holds no root, or cannot be read, DSC signing is refused
before the doctor enters a PIN (`prescription.signature_not_set_up`, saying which). The chain is built offline (no
certificate downloads); revocation is checked as below. A
self-signed certificate (`New-SelfSignedCertificate`), a domain user certificate or any other certificate that may sign
is refused (`prescription.signature_untrusted`), whatever the setting.

**Revocation (a revoked or expired DSC never signs).** Before a signature is accepted, the certificate must be valid
today (422 `prescription.certificate_expired`) and not revoked (422 `prescription.certificate_revoked`; the refusal is
audited `prescription.dsc_refused`). `DscRevocationCheck` asks, in order:

1. **The CA, when it can be reached**: Windows' (or OpenSSL's) own revocation checking with the CCA India roots as the
   only trust, OCSP where the certificate names a responder, else the CA's CRL, with a 5-second time-out; after a failure
   it does not try again for 10 minutes, so a server with no route to the CAs does not make every doctor wait
   (`DscOnlineRevocation`; `HealthCare360:Clinical:DscOnlineRevocation` false switches it off). Revoked refuses.
2. **The CA's CRL fetched now**, from the certificate's CRL distribution points, believed only when its signature checks
   out against the issuing CA's certificate (from the trust folder or the certificates the signature carries), and
   saved in the **CRL cache**.
3. **The cached CRL** (`DscCrlCache`): `HealthCare360:Clinical:DscCrlDirectory`, by default `certs\dsc-crl` in the data
   folder. Used however old when the CA cannot be reached, and its date and age recorded ("Not revoked on the CRL of 6 Nov
   2026 10:00 (26 hours old)", "… past its next update of …"). `DscCrlRefreshJob` fetches every CRL address HC360 has
   seen, and those of the licensed CAs' certificates in the trust folder, every six hours where the server runs jobs;
   IT may copy CRLs (DER or PEM `.crl`) there by hand for a server with no route to the CAs. A CRL is parsed by HC360
   (`CertificateRevocationList`, RFC 5280) and believed only from the CA that signed it.

With no CRL cached and the CA out of reach the signature is accepted, recorded as "Revocation not checked …". How
revocation was checked is kept with the signature (`clinical.prescriptions.signer_revocation_status`) and shown on the
chart's *Digital signature* section (`revocationStatus`) and the QR page. A signature is checked for revocation when it
is made, not again later: a DSC revoked after it signed leaves the signature as it was. System health shows the cached
CRLs and their age (`prescriptions.dsc_crl_age`, info), warns of one past its next update (`prescriptions.dsc_crl_stale`)
and of none cached (`prescriptions.dsc_crl_missing`), while DSC signing is on.

**The doctor's own DSC.** The printed copy pairs the certificate's name with the prescriber's registration number, so
the certificate must be the prescribing doctor's: its common name, the name an Indian DSC is issued in (as on the
holder's PAN or Aadhaar), must contain every word of the doctor's name in HC360 (`DscSignerName`). Case, spacing,
punctuation, titles ("Dr", "Prof", "Shri", "Smt"…) and the order of the words do not count, and the certificate may
carry more words (a middle name): "MEERA RAJESH SHAH" signs for "Dr. Meera Shah". A colleague's DSC, or an
organisation's Class 3 certificate on a shared workstation ("NANA HOSPITALS PRIVATE LIMITED"), is refused with
`prescription.signer_mismatch`, which names both. An initial in HC360 ("Dr. M. Shah") does not match a full name on the
DSC: the administrator writes the doctor's name in full under Hospital setup › Doctors and clinical staff. Only the
prescribing doctor's own account may sign (403 `prescription.not_prescriber`); the staff app offers **Sign with DSC**
to them alone, and tells anyone else who must sign.

**Immutable once signed.** A signed prescription never changes (its medicines, advice and refills are fixed at
signing), so the signature stays valid; a second signature is refused (409). A changed prescription is a new one —
*Repeat* makes a draft to sign, and DSC-sign, again. Cancelling is still possible: the verification page then says
"cancelled". Every check (`GET …/digital-signature`, the public page) verifies the signature again over the stored
bytes, compares their SHA-256, and rebuilds the bytes from the stored prescription (with the patient and doctor as
signed), so a change made in the database outside HC360 shows as **Invalid** ("The prescription was changed after it
was signed. Do not dispense it."). Merging the patient's duplicate record is not such a change: the merge moves the
prescription to the surviving record, and the check follows the merged record (`patients.merged_into_patient_id`, through
later merges too) from the record the bytes name to the one the prescription is on now; a prescription moved to any
other patient is Invalid. A signature whose certificate no longer chains to a root in the trust folder (a root removed
since) is **Untrusted**: the prescription is as signed, but it is not presented as a DSC signature: the printed copy, the
PDF and the copy sent to the patient say "Signed electronically", as for an Invalid one.

**Canonical bytes** (`Domain/PrescriptionCanonicalForm.cs`, format `hc360.prescription.v1`): RFC 8785 (JCS) JSON
restricted to strings, integers, booleans and null — UTF-8 without BOM, no whitespace, members sorted by name, strings
escaped only where JSON requires (`\" \\ \b \f \n \r \t`, other control characters `\u00xx`) and otherwise as they are,
no Unicode normalisation; quantities as decimal strings without trailing zeros, times as UTC to the second, ids as
lower-case GUIDs. Content: `format`; `facility` {id, name}; `patient` {id, uhid, name}; `prescriber` {id, name,
qualification, registrationNumber, registrationCouncil}; `prescription` {id, number, encounterId, visitId, admissionId,
isInpatient, signedAt, refillsAllowed, refillOfPrescriptionId, notes, advice, verificationToken, items[{sequence,
drugName, genericName, strength, dosageForm, route, dose, frequency, customFrequency, durationDays, quantity,
instructions, isControlledDrug, controlledSchedule}]}. Why this and not the PDF: the PDF is a rendering of these
values that changes with the print template, logo and renderer, and it carries the signature line and QR code
itself, so it cannot be signed before it exists. The encounter's diagnoses and follow-up are left out because they
belong to the encounter and may change later; the patient (record id, UHID, name) and the doctor are kept as signed.

**Facility setting** `clinical.prescriptions.signature` (JSON string; per facility, else hospital-wide):

| Value | Effect |
|---|---|
| `"off"` (default; anything unrecognised) | Nothing changes: no DSC signing, no badge or section in the staff app |
| `"optional"` | Doctors may sign with their DSC; prescriptions without one print and are shared as before |
| `"required"` | A prescription is issued (printed, downloaded, shared) only with a **valid** DSC signature (`PrescriptionFinalCopies`). `/print`, `/document`, `/pdf` and the portal's PDF are refused with 422 `prescription.digital_signature_required` until the prescribing doctor signs it with their DSC, `prescription.digital_signature_untrusted` while its certificate no longer chains to a root in the trust folder (a DSC HC360 cannot confirm counts as none), and `prescription.digital_signature_invalid` when the signature does not check out (the record was changed after signing). The portal shows the prescription without its print, PDF or QR code and says, in English and Hindi, that the doctor has not digitally signed it yet; its 422 carries a few words for the patient, and the portal words each code in the patient's language. The "prescription shared" message (WhatsApp, and the SMS after a video consultation) is not sent at signing but when the DSC signature is attached, or, if the hospital stops requiring the DSC first, then (below). The pharmacy queue is not held back |

The patient is told once per prescription (`patient_notified_at`, raised as `PrescriptionSharedWithPatient`): at
signing, unless the DSC was required then, else when the DSC signature is attached — whatever the setting is by then. A
prescription the patient was told about at signing is not announced again when the doctor later adds a DSC. Where the DSC
was required at signing the message is held (`patient_notice_held_at`); if the hospital stops requiring the DSC (the
facility's setting or the hospital-wide one made `"optional"` or `"off"`, or the facility's own value removed) before
the doctor signs with it, the prescription can be issued without it, and the held message goes within about five
minutes: `PrescriptionNoticeReleaseJob` (where `PlatformOptions.RunsJobs` is set) has `PrescriptionNoticeRelease` look
through the held messages every five minutes and send those of facilities that no longer require the DSC, at most 200
a time. It sends each once (sending it, or finding the patient has no
mobile number, lets it go; a cancelled prescription's is dropped) and only for prescriptions held in the last 7 days: a
week on, the pharmacy has dispensed the prescription or the course is over, and the message would be no news (the
prescription is on the portal either way). A DSC added later still sends a message never sent. However it is sent
(at signing, with the DSC, by the job), the message goes as the prescription's facility: its templates, name and
WhatsApp account, not those of the job (which has no signed-in user) or of the facility the doctor has since switched to. The PDF
with that message is made when the message goes out, from the signature as it checks out then; if the DSC rules no
longer let the prescription be issued (the setting or the trust folder changed in between), the message goes without
its PDF, or, on a WhatsApp template with a document header, is dropped (the patient finds the prescription on the
portal).

**Refills where the DSC is required.** A refill (ERX-05) is a new prescription in the original prescriber's name, so it
needs that doctor's DSC before it can be printed or given to the patient; the pharmacy queue is not held back. The staff
app's refill dialog then reads "Issue refill" (not "… and print") and does not print: the prescriber is taken to the
refill to sign it with their DSC; a pharmacist or a colleague is told which doctor must sign it. After a doctor signs
a prescription in HC360, the confirmation offers **Sign with DSC…** instead of Print and PDF, which would be refused.

In the staff app the prescription shows a **DSC** badge ("DSC signed", "DSC signature invalid", "DSC issuer not
verified", "DSC signature required", "Not DSC signed") and a *Digital signature* section with the state, signer,
certificate serial, issuer, thumbprint, SHA-256 and chain, the .p7s and signed-data downloads, and **Sign with DSC**
for the prescribing doctor alone — in HC360 Desktop only (a browser cannot reach the token; it says so; HC360 Desktop
saves the .p7s like other HC360 documents). Anyone else who may sign prescriptions is told that only the prescriber can
sign it with their DSC. Where the DSC is required, Print and PDF are offered only once the prescription has a valid DSC
signature, and a signature that no longer checks out says the prescription is not printed or shared until it is
resolved. The QR page shows the signature as re-checked, whether the certificate chains to the CCA
India root (it says "the signature checks out" only then), the hash, how revocation was checked when it signed, and a .p7s
download, never the patient or the medicines.

**Checking a signature with OpenSSL alone.** Download the .p7s (from the QR page or the chart) and the signed data
(`signed-content`, from the chart: it names the patient), then:

```
openssl cms -verify -binary -inform DER -in prescription-NHRX260000123.p7s \
  -content prescription-NHRX260000123.json -noverify -out /dev/null
# CMS Verification successful
sha256sum prescription-NHRX260000123.json   # the hash printed on the prescription and shown on the QR page
```

`-noverify` skips the certificate chain; to check it too, pass the CCA India root instead: `-CAfile cca-india-root.pem
-purpose any` (the .p7s carries the licensed CA's certificate when the doctor's computer had it; otherwise add that with
`-certfile`). `PrescriptionSignatureOpensslTests` runs exactly these commands
against a signature made by HC360's code wherever `openssl` is installed.

#### No known allergies

A clinician can record that the patient has **no known allergies** (`NoKnownAllergiesStatement`, table
`clinical.no_known_allergies`: patientId, recordedAt, recordedByUserId, recordedByName). It is patient-wide like
allergies; a unique index on live rows (`ux_no_known_allergies_patient`, `is_deleted = false`) allows one statement per
patient, and removed statements stay soft-deleted as history. The status shown on the banner
(`NoKnownAllergiesStatement.StatusOf`, unit-tested) is:

| Chart | `status` | `recordedAt` / `recordedByName` |
|---|---|---|
| at least one active allergy (a leftover statement never hides it) | `Recorded` | the most recently recorded active allergy and its author |
| no active allergy, statement recorded | `NoKnownAllergies` | the statement |
| neither (including only inactive, resolved or entered-in-error allergies) | `NotRecorded` | null |

The statement cannot be recorded while an active allergy exists (409 `allergy.active_exist`). Recording an allergy, or
re-activating one, soft-deletes the statement in the same save. A patient merge keeps at most one live statement (the
surviving record's first) and none when either record has an active allergy.

#### Banner flags on every clinical screen

The chart reads its banner from the summary. Every other clinical screen, whose staff often may not read the chart,
reads `GET /emr/patients/{id}/flags` with `clinical.flags.read`, so the lab, imaging, pharmacy, theatre, dialysis,
physiotherapy, blood bank and dietitians see the same allergies and alerts as the doctor. The front office, billing,
insurance and CRM desks do not hold the permission by default (data minimisation); administrators can grant it. The flags
are the safety facts every carer needs, so a record in a sensitive category (HIV, mental health, MTP, sexual violence)
still shows them to staff who may not open its chart, as the allergy and alert lists do; only a restricted (VIP) record
closes them, as it closes the patient's details.

In the staff app, `PatientBannerWithFlags` (`src/modules/emr`) adds the flags to a screen's own banner. It is used on lab
orders, sample result entry and reports, imaging and cardiology studies, pharmacy dispensing and ward indents, the
nursing station, admissions, OT bookings, dialysis, physiotherapy, blood requests, teleconsultations, remote monitoring,
health checkups, the patient profile and the billing banners. `PatientFlagsStrip` shows the flags alone where a dialog
or counter acts on a patient without a banner: sample collection, the pharmacy counter and diet orders. Both:
* say "Checking allergies…" while loading, and "Allergies and alerts hidden: restricted record" or "… could not be
  loaded" when they cannot be had, so a missing flag is never read as "no allergies";
* show the clinical alerts toned by severity (critical in red), ahead of the screen's own (bed alerts, MLC, emergency),
  without repeating a label;
* refresh on `clinical.flags.changed` (topic `patient:{id}`, which every staff member may follow).

#### The banner's payer (UX-04)

The banner's payer line ("Payer: Insurance · Star Health", "Last payer: Self-pay") comes from the server:
`GET /api/v1/patients/{id}/payer` (Patients module, `visits.read`) → `{current: {visitId, isCurrentVisit, payerType,
payerId, payerName, policyNumber, validUntil} | null}`. The rule (`PatientPayerRule`) is the patient's *primary
payer*: the payer is recorded on each visit and admission, not on the patient, so it is the payer of the newest open
visit (checked in or in consultation); when none is open, of the newest visit that was not cancelled
(`isCurrentVisit: false`, shown as "Last payer"); and none when the patient has had no visit in the facility. Billing
(`IPayerDirectory`) adds, for a payer other than self-pay, the payer's name for staff who may look payers up, and for
staff who may read policies the masked number and last valid day of the patient's policy with that payer that is
active and in date today (the longest valid, as billing picks it). Both checks are the insurance endpoints' own, so the
Super Admin's wildcard (`*`) passes them. Screens that know the payer better (an admission's) show their own. `usePatientPayer` (`src/modules/patients/payer.ts`) only words it; it shares the patient's visits'
query key, so whatever refreshes the visits refreshes the payer.

#### Drug search

`GET /emr/drugs?search&take` lets prescribers, who hold no inventory permission, search the SupplyChain drug master:
active items of type Drug matched on code, barcode, name, generic or brand (`InventoryQueries.Search`), in name order.
`PrescribableDrug{id, code, name, genericName, brandName, strength, dosageForm, schedule (None|Otc|G|H|H1|X),
isControlled, controlledSchedule, requiresPrescription, isColdChain, baseUnit, available, nearestExpiry}`:
* `isControlled` is true for Schedule H1/X and NDPS items (the lines needing explicit confirmation and the register);
  `controlledSchedule` is then `X` for Schedule X, else `H1`.
* `available` / `nearestExpiry` sum the issuable stock of the signed-in facility's active pharmacy stores
  (`InventoryQueries.AvailabilityAsync`); both are null when the facility has no pharmacy store, `available` is 0 when
  out of stock.
* Fill a `PrescriptionItemRequest` with `drugItemId = id`, `drugName = name`, `genericName`, `strength`, `dosageForm`,
  `isControlledDrug = isControlled`, `controlledSchedule`. The server takes the controlled flag and the generic name from
  the drug master for a line that names one of its drugs (the master's generic, when it has one, replaces what was sent);
  a medicine typed in keeps what the doctor wrote, and needs a generic name to be signed.

### Medical records (`/mrd`, tag Medical Records)

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/mrd/icd-codes?search&chapter&billableOnly&release&includeInactive&limit` | emr.read or mrd.coding or mrd.catalogue.import | → ranked `IcdCodeDto[]` (code prefix incl. "e119" → E11.9, title words, shorthand keywords). Active codes only, unless `includeInactive=true`: the catalogue screen's "Show switched-off codes", so MRD can find a code switched off or withdrawn and switch it back on (PUT with `isActive: true`, audited like any edit). The pickers never ask for them |
| GET | `/mrd/icd-codes/online?search&release&limit` | emr.read or mrd.coding | → `OnlineIcdResult[]` via `IIcdLookup` (422 `icd.online_unavailable` / `icd.online_failed`) |
| GET | `/mrd/icd-classification` | emr.read or mrd.coding or mrd.catalogue.import | chapters with their blocks (the imported WHO file's, else the built-in list) |
| POST / PUT | `/mrd/icd-codes[/{id}]` | mrd.coding | `SaveIcdCodeRequest{code, title, release, isBillable, keywords, fromOnlineLookup, isActive}` (see "Catalogue import" for what an edit means to later imports) |
| GET | `/mrd/catalogue` | emr.read or mrd.coding or mrd.catalogue.import | → `CatalogueStatusDto`: per catalogue the active, codable, withdrawn and switched-off codes, codes by source, the last import; the 10 latest imports |
| POST | `/mrd/catalogue/imports` | mrd.catalogue.import | multipart `file` (at most 100 MB) and `dryRun` → `CatalogueImportResult` (200 for a dry run, 201 for an import; 400 `file` with the reason; 409 `catalogue.import_running`) |
| GET / POST / PUT | `/mrd/procedure-codes[/{id}]` | emr.read or mrd.coding / mrd.coding | `?search&category&includeInactive&limit` (switched-off codes as for ICD) / `SaveProcedureCodeRequest` |
| GET | `/mrd/codings?status&from&to&page` | mrd.coding | coding worklist (pending first). A patient whose chart the coder may not open is listed by UHID, a restricted (VIP) one by initials, without the coder's notes (`ListPrivacy`) |
| POST | `/mrd/codings` | mrd.coding | `CreateCodingRequest{patientId, encounterId?, admissionId?, visitId?, episodeDate?, notes}`; an episode of another patient is refused (400 on `admissionId`, `encounterId` or `visitId`), as its suggestions read its diagnoses by the coding's patient |
| GET / PUT | `/mrd/codings/{id}` | mrd.coding | `SaveCodingRequest{entries[{kind, code, isPrimary}], notes, version}` (catalogue codes only; categories with subdivisions rejected). Coding again replaces the codes; the coding's audit event lists them as they were and as they are (`entries`). Opening, coding, verifying and the suggestions are behind the chart's guard (403 `patient.restricted`) and in the PHI access audit ("Viewed clinical coding", "Coded the episode", "Verified the coding", "Viewed coding suggestions") |
| POST | `/mrd/codings/{id}/verify` | mrd.coding | `VerifyCodingRequest{version}` (a different coder must verify); insurance claims then take the coding (MB-03) |
| GET | `/mrd/codings/{id}/suggestions` | mrd.coding | → `CodingSuggestion[]`: the chart's diagnoses, so the chart's guard and the PHI audit apply; only the coding's patient's, whatever episode an older coding names |
| GET | `/mrd/reports/morbidity?from&to&groupBy=code|block|chapter&source=clinical|coded` | mrd.records | → `MorbidityReport` (episodes, patients, sex and age bands, most episodes first; ≤ 1 year). Each episode counts once per row and each patient once; ages are the patient's on the day of the episode (the day the coded episode ended, or the day the doctor recorded the diagnosis). `clinical` takes the doctors' ICD-coded diagnoses except differentials; `coded` the facility's codings a second coder verified, by the day the episode ended, every diagnosis line counted and procedures left out (`MorbidityIndexTests`) |
| GET / POST | `/mrd/records` | mrd.records | list (`status`, `overdue`, `retentionDue`, `assignedPractitionerId`, `search`: a patient or a paper file's number; a patient whose chart the user may not open by UHID, a restricted (VIP) one by initials, without the paper file's note) / `CreateMedicalRecordRequest`, of the patient's own encounter, visit or stay (400 on `encounterId` or `visitId` for one that is not the patient's, on `admissionId` for another patient's stay), or with `paper{fileNumber, isInpatient, episodeFrom, episodeTo, note}` of a file that exists only on paper (no encounter, admission or visit; 409 `chart.paper_exists` for a number already charted in the facility). A paper chart is lent and returned, completed and archived like any other; its retention counts from the episode (the discharge day of a stay, which a stay's file must give, or the visit day); it cannot be scanned (422 `chart.paper`): MRD raises its deficiencies by hand |
| GET | `/mrd/records/{id}` | mrd.records | → `MedicalRecordDto` with deficiencies. This and every change of the chart below (deficiencies, scan, completion, archiving) are behind the chart's guard (403 `patient.restricted`) |
| POST | `/mrd/records/{id}/deficiencies` | mrd.records | `AddDeficiencyRequest{type, description, assignedPractitionerId, dueDate}` |
| POST | `/mrd/records/deficiencies/{deficiencyId}/resolve` | mrd.records or emr.write | `ResolveDeficiencyRequest{note}` |
| POST | `/mrd/records/{id}/scan` | mrd.records | detects unsigned encounters/notes, missing diagnosis, missing/unsigned discharge summary, pending coding; auto-closes fixed ones. Only the chart's patient's records are read, whatever episode the chart names |
| POST | `/mrd/records/{id}/complete`, `/archive` | mrd.records | `ArchiveMedicalRecordRequest{location}`; completion sets `retainUntil` (OP 3 y, IP 5 y, MLC permanent) |
| GET / POST | `/mrd/record-requests` | mrd.records | `CreateRecordRequestRequest{patientId, medicalRecordId?, requestedByName, requestingDepartment, purpose, details}`; status filter `Overdue` supported; a patient whose chart the user may not open is listed (and answered) by UHID, a restricted (VIP) one by initials, without the request's details and cancel reason; for a restricted patient, who asked (`requestedByName`) is shown by initials too when the request is the patient's own (from the portal, or under the patient's name), a third party keeping their name; `copyOverdue=true` lists the copies still waiting past their 72 hours, the longest-waiting first. A copy for the patient (purpose `PatientCopy`, or asked through the portal) or for a legal authority (`Legal`) is due 72 hours after the request (Indian Medical Council (Professional Conduct, Etiquette and Ethics) Regulations 2002, reg. 1.3.2): `RecordRequestDto.copyDueAt`, and `copyLate` when it went, or is still waiting, past that. The records screen shows both and warns while any copy waits past its 72 hours |
| GET | `/mrd/record-requests/{id}/documents` | mrd.records | → `RecordDocumentEntry[]{kind, id, title, date, visitId, admissionId}`: the patient's documents a copy can hold, newest first (signed prescriptions the DSC rules let the hospital issue, signed or amended discharge summaries, MLC intimations, released lab, radiology and cardiology reports; a radiology or cardiology report goes by its study's id). Listing them opens the chart (PHI audit, restricted records guarded) |
| POST | `/mrd/record-requests/{id}/issue` / `return` / `cancel` | mrd.records | `IssueRecordRequest{dueBackOn, documents?: [{kind, id}]}` (at most 50, each once) / — / `CancelRecordRequest{reason}`. A chart lent out is due back on `dueBackOn`, a week from today when none is given; a copy (for the patient or a legal authority) and a request issued with documents are due back only on a date given, so they never show as overdue. With documents, see *Copies of the record as evidence*: 503 `pdf.unavailable` when a PDF can't be made, 422 `record_copy.document_unavailable` for a document that is not the patient's or not signed or released, 400 for a kind nobody prints, 422 `record_copy.document_not_kept` for a PDF the file store can't keep (over 25 MB); nothing is issued then |
| GET | `/mrd/record-requests/{id}/files/{fileId}` | mrd.records | A file of the copy, byte for byte as issued (`application/pdf`), after its SHA-256 is checked; 409 `record_copy.altered` when the stored file no longer matches (recorded as a critical security event) |
| GET | `/mrd/record-requests/{id}/certificate/document`, `/certificate/pdf` | mrd.records | The certificate under the Bharatiya Sakshya Adhiniyam 2023, s.63(4), to print and sign; 422 `record_copy.no_files` for a request not issued with documents |
| POST | `/mrd/record-copies/verify` | mrd.records | `VerifyRecordCopyRequest{sha256}` (either case, spaces or colons allowed) → `RecordCopyMatch[]`: the copies that issued a file with that SHA-256, or none |

#### Copies of the record as evidence (Bharatiya Sakshya Adhiniyam 2023, s.63)
A printout or file of an electronic record is evidence only with a certificate under s.63(4), in the form of the Act's
Schedule: Part A signed by the person in charge of the computer (or of the activity), Part B by an expert, each stating
the hash of the electronic record, with a hash report enclosed. A copy is made so that the certificate is true of it:

* **Made once.** When a request is issued with documents, each document is built as the hospital prints it, in English,
  and made into a PDF then. A PDF made again of the same page differs in its bytes (the browser stamps it), so the
  copy is the file kept: `RecordCopyFile` holds each file's SHA-256 (of its bytes), its size, and the server that made
  it (HC360's server ID, machine, system and HC360 version). The documents come from the modules that print them, through
  `IRecordDocumentSource` (Platform): Clinical's prescriptions, discharge summaries and MLC intimations, and
  Diagnostics' reports. Every document is built and made into a PDF before anything is saved, so a copy is issued
  whole or not at all; a file already kept when a later one can't be is removed with the rows rolled back, so no
  file's content is left on the disk that no row names.
* **Kept as issued.** Every download is the file kept, checked against its SHA-256 first. The database refuses to change
  or delete a copy's rows (`clinical.protect_record_copy_files`), and the issue is recorded in the audit log
  (`record.copy_issued`, PHI) with every file's hash, where the sealed chain keeps them. A document corrected after the
  copy was issued does not change the copy.
* **The certificate.** Part A and Part B of the Schedule, each with the server ticked as the source and SHA256 as the
  algorithm, HC360's server ID and what it knows of the server, and every file's hash; then the hash report: the copy,
  the patient, who asked and why, when it was issued and by whom, and each file with its size and SHA-256. The
  signatories' names, the server's make, model and serial number, and the date, time and place of signing are left to
  be written in. It is printed for each submission the hospital makes.
* **Checking a file.** The records screen works out a file's SHA-256 on the clerk's computer (the file is not sent),
  or takes the value from a certificate, and the server says which copy issued it, or that none did.

#### Births and deaths (Registration of Births and Deaths Act 1969, as amended in 2023)
A birth in the hospital is recorded against the mother (Form 1; Form 3 for a still birth, a foetus of at least 28 weeks
born dead, with the cause of the foetal death). A death is recorded with its medical certificate of cause of death
(MCCD, Form 4): Part I, lines (a) to (d), the immediate cause first and the underlying cause last, with the interval of
each; Part II, other significant conditions; the manner of death (pending investigation only for a medico-legal case);
and, for a woman aged 15 to 49, whether she was pregnant or within six weeks of the end of a pregnancy. The certifying
doctor is the signed-in user, with their council registration number. Certifying a death marks the patient deceased,
and so does an admission discharged as *Expired* (`ExpiredDischargeHandler`, on `PatientDischarged`) and an emergency case
closed as died (from the certificate's time of death, or else the declared one, see *The emergency department*); a
certificate entered in error takes the mark it made back, unless an emergency case of the patient closed as died stands.
Only the person who recorded a birth, or the doctor who certified a death, can
mark it entered in error (403 `vital.not_own_entry` for anyone else; `canMarkInError` on the record says whether the
user may). Each event is to be reported to the Registrar within 21 days (`dueBy`), today
through the Civil Registration System; medical records enters the registration number it gives, after which the entry
cannot change here (422 `vital.reported`: a correction goes through the Registrar). Reads go through the chart check and
are audited; the registers' CSV export is audited.

A death certificate is confirmed by a second doctor before it is reported (maker-checker, kind
`mrd.death_certificate`, `DeathCertificateApproval`): certifying it (or correcting it, which takes any confirmation
away) asks in the same transaction, and a doctor with `mrd.deaths.confirm`, never the one who certified it, confirms the
certificate as it then stands from their Approvals (`approval.stale` if it changed since it was asked for). The request
names the register number, the time of death, Part I and II, the manner, the medico-legal mark, pregnancy and the
certifier, but not the patient: the confirming doctor opens the certificate, as the patient's record, to see who it is,
and one who may not open a restricted patient's record does not confirm it (the request stays for another). The
confirming doctor is printed on Form 4 with the registration number of their practitioner record (403
`death.registration_missing` when it has none). The death itself is recorded at once (the patient is deceased, and the
mortuary, hearse and bookings follow); only the report waits: 422 `death.not_confirmed` until it is confirmed, the
certificate prints "NOT YET CONFIRMED" and the register shows it. While the request waits, the certificate is not
corrected or marked entered in error (409 `death.confirmation_waiting`): the certifying doctor withdraws the request, or
the confirming doctor returns it. A certificate saved before the facility asked for confirmations, or whose request was
returned, withdrawn or ran out (seven days), is asked for again by its certifier (`POST /mrd/deaths/{id}/confirmation`).
A certificate a second doctor confirmed is marked entered in error only when a second doctor agrees (maker-checker, slice
8, kind `mrd.death_certificate_void`, `DeathCertificateVoidApproval`): its certifier asks with the reason (202), another
holder of `mrd.deaths.confirm` approves, never the one who asked, and until then the certificate and the patient's
deceased status stand, and the certificate is neither corrected nor reported (409 `death.void_waiting`; the record shows
`voidWaitingSince`). Approved, it leaves the register and the deceased mark is taken back only when no other certificate
stands for the patient and no emergency case of theirs was closed as died (audited `death.voided` with both names; the
outcome says why the patient stays deceased). An unconfirmed certificate is marked at once, as before, with the same
exception for an emergency death; a reported one not at all (`vital.reported`). The ward closing a stay as expired reads the certificate's standing through
`DeathCertificateStandings` (Inpatient's `/discharge/death-certificate`), and so does the emergency department closing a
case as died (`deathCertificate` on an open case).
A facility with one doctor sets `mrd.deathCertificateConfirmation` to `false`: one doctor's certificate is then reported
as certified.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/mrd/births?year&month` · `/mrd/births/export` | mrd.vital.register | → `BirthRegister` (rows with `dueBy`, `overdue`; live and still births) / CSV |
| GET | `/mrd/births/{id}` · `/document` | mrd.births.record or mrd.vital.register | → `BirthRecordDto` / the printable Form 1 or Form 3 |
| POST · PUT | `/mrd/births` · `/mrd/births/{id}` | mrd.births.record | `SaveBirthRequest` (mother, baby's record, time of birth, outcome, sex, weight, weeks, method, attendant, names, mother's age, live children, informant, still-birth cause; PUT with `version`) |
| GET | `/mrd/deaths?year&month` · `/mrd/deaths/export` | mrd.vital.register | → `DeathRegister` (rows with the underlying cause, `dueBy`, `overdue`) / CSV |
| GET | `/mrd/deaths/{id}` · `/document` | mrd.deaths.certify, mrd.deaths.confirm or mrd.vital.register | → `DeathRecordDto` (with `confirmationRequired`, `confirmationWaitingSince`, `confirmedBy`, `confirmerRegistrationNumber`, `confirmedAt`) / the printable MCCD |
| POST · PUT | `/mrd/deaths` · `/mrd/deaths/{id}` | mrd.deaths.certify | `SaveDeathRequest` (patient, time of death, age when no date of birth, causes, other conditions, manner, medico-legal, pregnancy, registration number; PUT with `version`). 409 `death.exists` for a second certificate; asks a second doctor's confirmation; PUT 409 `death.confirmation_waiting` while one waits |
| POST | `/mrd/deaths/{id}/confirmation` | mrd.deaths.certify, only the certifying doctor | `AskDeathConfirmationRequest{version}`: asks for the certificate as it stands. 403 `vital.not_own_entry`; 422 `death.confirmation_off`, `death.confirmed`; 409 `approval.already_requested` |
| POST | `/mrd/{births\|deaths}/{id}/report` | mrd.vital.register | `ReportToRegistrarRequest{reportedOn, registrationNumber, version}`; a death 422 `death.not_confirmed` until a second doctor confirms it |
| POST | `/mrd/{births\|deaths}/{id}/entered-in-error` | as GET of one, and only by whoever recorded or certified it | `VitalEntryErrorRequest{reason, version}`: out of the register; a death's deceased mark is taken back; 403 `vital.not_own_entry`; 409 `death.confirmation_waiting` while a confirmation waits. A confirmed death certificate → 202 `ApprovalRequestDto` (`mrd.death_certificate_void`), made when a second doctor approves; 409 `death.void_waiting` while it waits; 422 `vital.reported` once reported |

#### Notifiable diseases (IDSP, `/idsp`, tag Disease Surveillance, permission `mrd.idsp.report`)
A diagnosis (not a differential) whose ICD-10 code is on the IDSP list (`IdspDiseases`) opens a case on the week's
presumptive (P) form, in the same save as the diagnosis. A released lab result that is positive (flagged outside the
normal answers, or a culture that grew an organism) of a test that confirms a listed disease, by its lab-master code,
its LOINC, or the organism grown, confirms the case on the laboratory (L) form, in the same save as the release. The
same disease in the same patient within 30 days is the same case, so a diagnosis and its confirming test are one case,
on both forms, each in the week it happened. A confirming result amended to negative takes the case off the L form (a
case opened by that result alone is discarded). Outbreak-prone diseases (cholera, measles, diphtheria, AES, meningitis,
AFP, plague, anthrax, rabies, mpox) alert every holder of `mrd.idsp.report` at once, through the outbox, after the save,
with no patient details in the alert. The week runs Monday to Sunday by the date in India, numbered as ISO 8601 numbers
weeks; its forms are due the Monday after. The officer uploads the line list to IHIP and records the report here, with
no cases too (a nil report), once the week is over; cases that come in after the report show as not reported, and the
form is reported again. A case the system cannot catch (AFP, a disease diagnosed without a code, a result from an outside
laboratory) is added by hand; a case ruled out is discarded with its reason. Rows show contact details as PRV-03 lets the
user see them, and a restricted patient's row initials only to a user who may not open the record; every view and
export is audited. Not built: sending to IHIP (the line list is uploaded by hand), and the S (syndromic) form, which is
for health workers in the community.

**Tuberculosis (Ni-kshay).** TB is notifiable to Ni-kshay, the NTEP case register, by every clinical establishment that
diagnoses or treats it (Health Ministry notification of 16 March 2018; not notifying is punishable under BNS s.271 and
272, formerly IPC s.269 and 270). It is caught as an IDSP disease is (`IdspDiseases.Tuberculosis`): a diagnosis A15–A19,
or *Mycobacterium tuberculosis* grown, opens a case, and a later one within a year (treatment runs six months or more) is
the same case. It is not on the IHIP forms. Each new case alerts the holders of `mrd.idsp.report` to notify it on
Ni-kshay ("Notify on Ni-kshay: Tuberculosis", no patient details), and it waits on the register, longest first, until
its Ni-kshay ID and the day it was notified are recorded (from the day of its first diagnosis or result to today;
recording again corrects them). A case diagnosed elsewhere and treated here is added by hand, as disease `TB`, and
alerts as any new case does. Not built: sending to Ni-kshay (each case is notified by hand on the portal), and the
chemist's notification of anti-TB medicines sold.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/idsp/diseases` | mrd.idsp.report | → `IdspDiseaseDto[]` (code, name, outbreak-prone, notified on Ni-kshay, ICD-10 codes): the IDSP list and tuberculosis |
| GET | `/idsp/weeks` | mrd.idsp.report | → `IdspOverview` (this week and the eight before it, with P and L counts, reported, overdue; outbreak-prone cases of the last two weeks) |
| GET | `/idsp/weeks/{year}/{week}` · `/export?form=Presumptive\|Laboratory` | mrd.idsp.report | → `IdspWeekDto` (both forms' cases and reports, the discarded cases) / the line list CSV |
| PUT | `/idsp/weeks/{year}/{week}/{form}` | mrd.idsp.report | `ReportIdspWeekRequest{reportedOn, reference, version?}`: the form as sent; 422 `idsp.week_not_over` before the week ends |
| GET | `/idsp/cases/{id}` | mrd.idsp.report | → `IdspCaseRow` |
| POST | `/idsp/cases` | mrd.idsp.report | `AddIdspCaseRequest{patientId, diseaseCode, onsetDate, testName, testResult}`; 409 `idsp.case_exists` within 30 days (a year for TB) |
| POST | `/idsp/cases/{id}/discard` | mrd.idsp.report | `DiscardIdspCaseRequest{reason, version}` |
| GET | `/idsp/tuberculosis` | mrd.idsp.report | → `IdspTuberculosisDto{toNotify, notified}`: TB cases waiting for their Ni-kshay ID (longest first), and those notified in the last 90 days; audited |
| POST | `/idsp/cases/{id}/nikshay` | mrd.idsp.report | `RecordNikshayRequest{nikshayId, notifiedOn, version}` → `IdspCaseRow`; 422 `idsp.not_nikshay` for another disease, `idsp.case_discarded` |

#### Coding for insurance claims

Once a second coder has verified a coding, Billing's insurance claims use it (MB-03), through the Platform contract
`IVerifiedCodingSource` that this module implements. A claim on an in-patient bill takes its admission's coding; a claim
on any other bill takes the out-patient coding of its visit or of an encounter in that visit. A new claim takes the verified codes
where the insurance desk typed none, ahead of the pre-authorisation's provisional codes, and the claim screen offers them
while the claim's codes differ. The claim gets each code with its catalogue title, or the codes alone when the titles do
not fit in the 1,000 characters each of the claim's two code fields holds. A coding that is coded but not yet verified
is never used, and re-coding a verified coding withdraws it until it is verified again.

#### Catalogue import

HC360 ships a starter list of common ICD-10 and ICD-10-PCS codes. A hospital can load the full catalogues from files it
supplies, in Medical records > ICD catalogue > Import or with the server command
`HyFib.HealthCare360.Server.exe catalogue import --file <file> [--dry-run]` on the Server Node.

* **Files accepted.** The WHO ICD-10 2019 ClaML file (`icd102019en.xml`, or the `icd102019en.xml.zip` WHO provides) and
  the CMS ICD-10-PCS order file (`icd10pcs_order_YYYY.txt`, or its zip). The file is recognised by its content. A zip
  must hold exactly one catalogue file; the `__MACOSX/` folder and `._` files a Mac adds are ignored. A file with fewer
  than 5,000 ICD-10 categories, or an order file with fewer than 40,000 valid codes, is refused as partial.
* **Licensing.** HC360 does not include the WHO file. The hospital obtains its own copy under its WHO licence and
  imports it; the import record keeps the file name, its SHA-256 and the title and version the file states, which serve
  as the attribution of the source. The CMS ICD-10-PCS order file is in the public domain.
* **Dry run.** `dryRun=true` (or `--dry-run`) reads the file and reports what would be added, updated, brought back and
  withdrawn, and changes nothing. Check the file this way first.
* **What an import changes.** A code in the file is added, or brought in line with it: title, chapter, block, whether it
  is codable, dagger or asterisk, inclusion terms. Search words are kept. Starter-list PCS codes keep their everyday
  titles. An ICD-10 import also replaces the chapters and blocks used by the browser and the morbidity index.
* **Withdrawals.** A code from the starter list or an earlier import that the file no longer has, and that is in use, is
  withdrawn: switched off with the date, never deleted. A later file that has it again brings it back. Diagnoses,
  codings and discharge summaries that already have a withdrawn code keep it and can be saved again; it cannot be added
  to a record that does not have it.
* **What is left alone.** Codes MRD added by hand or saved from the WHO online search; starter or imported codes MRD
  edited by hand (code, title, whether it is codable, PCS category), which become `Source = Manual`; and a withdrawn code
  MRD switched back on, which also becomes `Manual`. Switching a code off or changing its search words is not such an
  edit: the import keeps updating the code, and a code MRD switched off stays off.
* **Record.** Each import is saved in one transaction with a `CatalogueImport` row (file, SHA-256, counts, who, when,
  upload or server console) and the audit entry `mrd.catalogue.imported`. Only one import runs at a time (a PostgreSQL
  advisory lock). Every server node and the server command see a new import at once: the cached chapters and blocks are
  tagged with the latest import and read again when it changes.

### Health checkups (`/health-checkups`, tag Health Checkups)

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/health-checkups/packages?search&includeInactive`, `/{id}` | healthcheck.manage, healthcheck.packages.manage or emr.read | → `PackageDto` |
| GET | `/health-checkups/packages/{id}/eligibility?patientId` | healthcheck.manage or emr.read | → `PackageEligibility{isEligible, reason, excludedItems}` |
| POST / PUT | `/health-checkups/packages[/{id}]` | healthcheck.packages.manage | `SavePackageRequest{code "HC-…", name, description, gender, minAgeYears, maxAgeYears, price, isActive, items[{kind, serviceItemId?, departmentCode?, gender, minAgeYears}], version?, reason?}` → 201 `PackageDto` (a new package out of use at ₹0, `pendingPrice` while its price waits) / 200 `PackageDto` (saved at once) / 202 `ApprovalRequestDto` (its price or putting it in use asked for, `masters.service_price`) / 409 `approval.already_requested` (another price while one waits). Also creates/updates the package's `org.service_items` row (category HealthCheckup): see *A check-up's price* below. Saving replaces the items; the package's audit event lists them as they were and as they are (`items`) |
| GET / POST | `/health-checkups/bookings` | healthcheck.manage or emr.read / healthcheck.manage | `BookCheckupRequest{patientId, packageId, scheduledDate, visitId?, notes}` (a `visitId` makes it a walk-in: checked in and charged at once) → `BookingDto` (itinerary + one ClinicalOrder for the included lab/radiology/cardiology tests, which the EMRs open on the patient are told of once the booking commits: `clinical.order.placed`, *Real-time* below; and told of each test once Diagnostics releases it, which completes its line, and the order with the last: `clinical.order.changed`, as for a doctor's order, `DiagnosticReportReleased` below; `CheckupResultsReachEmrTests`). Not on a visit closed at the desk or cancelled: 422 `visit.closed` / `visit.cancelled`, asked under the visit's lock as an order asks it. The list (and a corporate batch's bookings) shows a patient whose chart the user may not open without the doctor's summary and recommendations, the cancel reason and the notes of the booking and its stops, and a restricted (VIP) one by initials (`HealthCheckupService.ToListDto`); the package, the stops and the UHID stay, so the desk still checks the patient in |
| GET | `/health-checkups/bookings/{id}` | healthcheck.manage or emr.read | → `BookingDto`, at the desk of any facility. Every `BookingDto` names the facility that booked the check-up (`facilityId`, and `facilityName`, null for a facility no longer on record), which bills it: the staff app offers a visit to link at check-in only at that facility's desk (`CheckupCheckedInAtAnotherFacilityTests`) |
| POST | `/health-checkups/bookings/{id}/check-in` | healthcheck.manage | `CheckInCheckupRequest{visitId?}` — posts the package charge (see *Package billing*), at the facility that booked the check-up whichever facility's desk checks the patient in; refused if Billing refuses the charge, if the package has no service item (422 `package.not_billable`), if the visit is another patient's, or of another facility than the one that booked the check-up (400 on `visitId`; `CheckupCheckedInAtAnotherFacilityTests`), or if it is closed or cancelled (422 `visit.closed` / `visit.cancelled`). A corporate batch's booking is charged on a visit billed to its company: a linked visit billed to anyone else is refused (400 on `visitId`), and without one a health check-up visit billed to the company is opened (see *Corporate check-ups*) |
| POST | `/health-checkups/bookings/{id}/itinerary/{itemId}/complete` / `skip` | healthcheck.manage, emr.write or vitals.record | `CompleteStopRequest{notes}` / `SkipStopRequest{reason}`. `skip` marks the stop not done and cancels the tests the booking's order has for that stop and not done yet, as a doctor cancels a line (`ServiceOrderCancelled`, "Health checkup stop skipped: …", kept to the 300 characters a line's reason has): the department cancels the work, or keeps it and tells its staff when it is too far along, and the package charge stands. From whichever facility the desk works at, the tests are cancelled in the departments of the facility that booked the check-up (`CheckupClosedAtAnotherFacilityTests`). A stop keeps the lines of its own tests from the booking (`ItineraryItem.OrderItemIds`), not found again from its department: a consultation stop has none, even in the department of a test, and a stop planned before stops kept them has none known, so its tests are left to their departments, as before. In a transaction; the EMRs open on the patient are told once it commits (`clinical.order.changed`, *Real-time* below), and not when no test was left to cancel (`SkippedCheckupStopTests`) |
| PUT | `/health-checkups/bookings/{id}/summary` | emr.write | `CheckupSummaryRequest{summary, recommendations}` (reviewing doctor) |
| POST | `/health-checkups/bookings/{id}/complete` | healthcheck.manage or emr.write | all stops done/skipped + summary required |
| POST | `/health-checkups/bookings/{id}/cancel` / `no-show` | healthcheck.manage | cancels the package charge, then the booking and the remaining tests (`ServiceOrderCancelled`); 422 `booking.package_billed` (booking unchanged) when the charge is on a finalised bill. From whichever facility the desk works at: the tests are cancelled in the laboratory, radiology and cardiology of the facility that booked them (`CheckupClosedAtAnotherFacilityTests`). The EMRs open on the patient are told once it commits (`clinical.order.changed`, *Real-time* below), and not when no test was left to cancel |
| GET | `/health-checkups/bookings/{id}/report` | healthcheck.manage or emr.read | → `CheckupReport{booking, patient, letterhead, reviewingDoctor, order}` |
| GET | `/health-checkups/bookings/{id}/report/document`, `/report/pdf` | healthcheck.manage or emr.read | The full check-up report (summary, then every released lab, radiology and cardiology result) as a printable document or PDF. Served by the Diagnostics module, which reads the results; see [diagnostics.md](diagnostics.md) |
| GET / POST | `/health-checkups/corporate-batches`, `GET /{id}` | healthcheck.manage | `CorporateBatchRequest{payerId, contactPerson, contactPhone, reference, packageId, scheduledDate, patientIds[≤500], notes}` → `CorporateBatchResult{batchId, batchNumber, booked, skipped[{patientId, reason}]}`. `payerId` is the company: an active corporate payer of the payer master, else 400 on `payerId`. The batch (`CorporateBatchDto.payerId`, `corporateName` as the payer master names it) and each booking (`BookingDto.corporatePayerId`) carry it. Every employee the package's sex and age rules allow is booked once (a repeated id counts once), under the batch, with their own itinerary and tests; the others (wrong sex or age, already booked for the package that day, unknown or inactive record) are reported with the reason and not booked. The batch is one save: once it commits, the EMRs open on each employee booked are told of their tests (`clinical.order.placed`), sent by the outbox, so the batch's answer does not wait on them (*Real-time* below). Nothing is charged until each employee checks in, and then to the company (see *Corporate check-ups*; `CorporateCheckupTests`) |
| GET | `/health-checkups/corporate-payers` | healthcheck.manage | → `CorporatePayer[]{id, name, contactPerson, phone}`: the payer master's active corporate payers by name, the companies a batch can be booked for (through `IPayerDirectory.ListCorporateAsync`, so the check-up desk needs no billing or insurance permission) |

#### A check-up's price

A check-up's price is its billable service's price (category HealthCheckup), and changes only when two people agree
(maker-checker), as any service's price does ([masters.md](masters.md), `ServicePrices`). Saving a package saves its
name, description, eligibility and lines at once, and asks for its service's new price, and for putting it in use
(`masters.service_price`, approved by someone else who holds `masters.prices.approve`); `reason` goes to the approver.
Taking a package out of use is made at once. A new package is made out of use at ₹0 and goes live at the price
approved; while it is out of use it is not booked (422 `package.not_in_use`), as its service could not be charged at
check-in. The package shows, and is booked and charged at, the price in use until a new one is approved, and follows its
service whichever screen set the service's price or use: the package's form, the services master, or an approval of
either (`ServicePriceChanged`, handled in the same transaction). `PackageDto.pendingPrice` holds what waits; while it
waits, a save must ask for the same price (409).

#### Package billing

A checkup is billed as **one charge** through `IChargePoster` (Billing), posted when the patient **checks in** — when the
front desk collects the package fee — or at booking for a walk-in booked with a visit:

| Field | Value |
|---|---|
| `SourceModule` / `SourceReference` | `healthcheck.package` / the booking id (`booking.Id.ToString()`); posting is idempotent on this key |
| `ServiceItemId`, `Quantity` | the package's HC-* service item, 1 |
| `PatientId`, `VisitId`, `PractitionerId` | the booking's patient, the check-in visit (if any; for a corporate batch, the visit billed to the company), none |
| `FacilityId` | the facility that booked the check-up, whose departments do its tests, whichever facility's desk checks the patient in. Billing bills a charge with no visit there, on that facility's tariff, and one with a visit at the visit's facility, which is always the booking's: a desk of another facility links only its own facility's visits, and such a visit is refused (400 on `visitId`) |
| `Description`, `ServiceDate` | "*package name* (*booking number*)", the check-in time |

Billing is always asked before the booking changes, and the charge is committed with the booking in one unit of work
(IChargePoster never saves). Cancelling or marking a no-show calls `CancelAsync` for the same key first; if the charge is
on a finalised bill the booking is left unchanged and the call returns 422 `booking.package_billed` (billing cancels the
bill or issues a credit note, then the booking can be cancelled). The component tests carry `PackageBookingId` on
`ServiceOrderPlaced` and are never priced individually. Diagnostics can gate on the charge through
`IBillingStatusProvider.GetStatesAsync("healthcheck.package", [bookingId])`.

#### Corporate check-ups

A company that sends its employees for check-ups is a **corporate payer** of Billing's payer master (Insurance → Payers,
category Corporate), with its tariff plan, co-pay and credit days. A batch names it by `payerId`, looked up through
`IPayerDirectory.FindAsync` (Platform), and every booking of the batch is billed to it:

* **Booking**: only an active corporate payer can be the company. The batch keeps the payer's id and its name as the
  payer master has it; ineligible employees (age, sex, inactive record, already booked that day) are reported with the
  reason and not booked.
* **Check-in**: Billing bills a visit to the visit's payer, so the package is charged on a visit billed to the company.
  Without a linked visit, the check-in opens a health check-up visit (type `HealthCheckup`, payer `Corporate` and the
  company, referral `Corporate`, no token) at the facility that booked the check-up, as the Patients module numbers and raises a visit: `VisitCreated` charges a
  first visit's registration fee on it too. A linked visit must be billed to the company (400 on `visitId` otherwise).
  The visit and the charge are committed with the check-in in one transaction, or not at all.
* **Billing**: the OP bill of that visit has the company as payer; with the payer's co-pay at 0 the whole bill is the
  company's share, recovered as a corporate claim, and nothing is due from the employee.

Batches booked before batches named their payer have only the company's name; their check-ups are billed to the
visit's payer as before.

### Patient portal (`/portal`, permission `portal.access`, scoped by `PortalPatientScope`)

| Method | Path | Response |
|---|---|---|
| GET | `/portal/prescriptions?patientId&page` | `PagedResult<PortalPrescriptionListItem>` (signed/cancelled only) |
| GET | `/portal/prescriptions/{id}` | `PortalPrescriptionDetail` (bilingual directions, doctor registration, QR `verificationToken` and `verificationUrl`, see *QR verification links*, `finalCopyAvailable`, `digitalSignatureState`). Where the hospital requires the doctor's DSC and the prescription has no valid one, `finalCopyAvailable` is false and the token and URL are null: the portal offers no print, PDF or QR code and says why (`digitalSignatureState` `NotSigned`: the doctor has not digitally signed it yet) |
| GET | `/portal/prescriptions/{id}/pdf` | `application/pdf` attachment `prescription-{number}.pdf`: the printed prescription. Signed only: 404 for a draft, 422 `prescription.not_printable` for a cancelled one, and where the hospital requires the doctor's DSC and it has no valid one, 422 `prescription.digital_signature_required` ("Your doctor has not digitally signed this prescription yet."), `…_untrusted` or `…_invalid` ("This prescription cannot be issued right now. Please contact the hospital."); the portal words each by its code in the patient's language; audit "Downloaded prescription {number} as a PDF (patient portal)"; 503 `pdf.unavailable` |
| GET | `/portal/health-records?patientId` | `PortalHealthRecord{allergies, problems, recentEncounters (no free-text notes), immunizations, dischargeSummaries}` |
| GET | `/portal/discharge-summaries/{id}` | `DischargeSummaryDto` (signed only) |
| GET | `/portal/discharge-summaries/{id}/pdf` | `application/pdf` attachment `discharge-summary-{UHID}-{yyyy-MM-dd}.pdf`: the printed discharge summary (signed or amended only, 404 for a draft); audit "Downloaded discharge summary as a PDF (patient portal)"; 503 `pdf.unavailable` |
| POST | `/portal/record-requests` | `PortalRecordRequest{patientId, purpose, details}` → 201 |

## The emergency department
Every emergency visit opens a case (`EmergencyCase`, from `VisitCreated` in the visit's own transaction), so the ER
board (`GET /api/v1/emergency/board`) never misses an arrival. The board lists the open cases, untriaged first, then by
ESI level and arrival, with the minutes in the department, door to triage and door to doctor, and the MLC flag (red when
the police have not been told within the hour). It refreshes on the facility event `er.changed`. A restricted patient
the user may not open shows initials.

* **Triage** (`POST /cases/{id}/triage`, `clinical.er.triage`) follows the Emergency Severity Index, version 4. The
  nurse answers decision points A (life-saving intervention), B (high-risk situation, new confusion, severe pain or
  distress) and C (resources expected: none, one, many); the measured vitals add to them: a GCS of 8 or less is
  unresponsive (A), a GCS under 15 is altered and a pain score of 7 or more is severe (B), a fever of 38 °C in a baby
  under three months is high risk (B), and for many resources a pulse or breathing rate above the age's danger zone
  (180/50 under three months, 160/40 to three years, 140/30 to eight, 100/20 above) or SpO2 below 92 % gives
  "consider level 2" (D). `/triage/preview` shows the level and the reasons as the nurse types. A level other than the
  algorithm's needs a reason, and both are kept. The triage vitals are written to the patient's vitals chart once.
  Triage can be repeated; the board shows the latest.
* **The doctor** (`clinical.er.disposition`) marks when they first see the patient (`/seen`, which starts the visit),
  and records the disposition (`/disposition`, `DispositionRequest`): discharged, admitted, referred to another hospital
  (named), LAMA, absconded or died (these three with notes). The case leaves the board and the emergency visit closes; an
  admitted patient's stay goes on as the admission's own visit. A patient must be triaged first, unless they died or
  absconded. The answer is 200 `EmergencyCaseDetail` with the case closed, or 202 `ApprovalRequestDto` for a closing a
  second person decides (below).
  LAMA goes with `againstAdvice` (maker-checker, slice 8; 400 without it, 422 `er.lama_witness_required`): who signed
  the form (the patient, a relative named with the relationship, or "refused to sign"), the doctor who explained the
  risks (the doctor signed in, or their confirmation at the screen, `against_advice.doctor`), a witness who confirms
  with their own credentials (purpose `er.lama`, `clinical.er.triage`; never the doctor, `against_advice.witness_is_doctor`)
  and optionally the scanned form; the case keeps them (`againstAdvice` on `EmergencyCaseDetail`).
* **A death or an abscondence is not on one person's word** (wave 3, as a stay on the ward closes: Inpatient's
  `DischargeService`). The case (`EmergencyCase.ClosingLacks`/`Lacks`/`Dispose`, `ErDeath`, `ErDepartureRules`) never
  closes as died or absconded on notes alone. What any closing needs is said first (422 `er.closed` for a case closed
  meanwhile, 400 `notes` without them), then what the death or the abscondence rests on:
  * A death goes with `diedAt`, the time of death as declared (400 without it; not in the future, nor more than a day
    before the arrival), and closes at once only with the patient's death certificate (MCCD, Form 4) a second doctor
    confirmed, or reported, or at a facility that asks for no confirmation (`DeathCertificateStandings`). Without a
    certificate: 422 `er.death_certificate_required`; with one not yet confirmed, `er.death_certificate_unconfirmed` (with
    the number and since when its confirmation waits); one naming a stay on the ward, `er.death_certificate_other_stay`
    (whatever way of closing is asked for, the override included). One death, one time: with a certificate, the time
    declared agrees with the certificate's time of death within 10 minutes (`ErDeath.CertificateTimeTolerance`), or the
    closing is refused, 400 on `diedAt`, naming both times. The open case shows the certificate as it stands
    (`deathCertificate`: number, `settled`, what the doctor is told, its `diedAt`, and `otherStay` for one naming a stay).
  * With no certificate at all, a **medico-legal death whose post-mortem is pending** (`certificatePendingPostMortem`; 422
    `er.postmortem_not_mlc` for a case that is not medico-legal) is asked for (202, kind
    `clinical.er_death_pending_postmortem`, `ErDeathPendingPostMortemApproval`), as on the ward. Without a confirmed
    certificate, **any other death** closes only through the **emergency override** (`overrideReason`, the doctor's
    clinical reason, at least 10 characters; 400 shorter): asked for (202, kind `clinical.er_death_without_certificate`,
    `ErDeathOverrideApproval`), its reason audited at once at Critical (`er.died_override_asked`). Either is approved by a
    second doctor who confirms death certificates (`mrd.deaths.confirm`), never the one who asked; the case then shows its
    certificate pending (`departure.deathCertificatePending`, with `certificatePendingPostMortem` or
    `certificateOverrideReason`). A certificate confirmed meanwhile makes the approval fail (`approval.stale`): the case is
    then closed at once with it; the way it was asked for is checked again (`ErDeath`, a certificate made since agreeing
    with the time declared). The request tells the second doctor what they decide on: the closing (`Status`), the
    `Time of death (declared)`, the `Death certificate` as it stands (not yet issued, or the one not yet confirmed with its
    time of death), the clinical reason, the police told and the notes, on the approval's page.
  * An **abscondence** is asked for (202, kind `clinical.er_absconded`, `ErAbscondedApproval`) and approved by another
    doctor of the department (`clinical.er.disposition`), never the one who asked; if the patient comes back, the request
    is withdrawn or rejected. Asking **releases the patient's bay** (the case stays on the board without one; a death keeps
    its bay), so a patient who comes back and is put in any bay, even the one they left, changes the case and a later
    approval is 422 `approval.stale`, and freeing the bay afterwards cannot stale the request. The board row
    (`closingWaiting`) and the bay view (a death's bay) say *Closing as absconded/died, waiting for approval*, so whoever
    sees the patient back withdraws or rejects it. An abscondence is also `approval.stale` when a vital sign, an order, a
    note of the visit's encounters or a triage was recorded after it was asked for (`EmergencyCase.SeenSinceAsked`): the
    patient was seen since.
  * **Who approves.** An abscondence needs another holder of `clinical.er.disposition` (the Doctor role only, unlike the
    ward, where a nurse in-charge may approve one); a death pending the post-mortem or through the override needs a
    holder of `mrd.deaths.confirm` other than the asker. A facility with one doctor (`mrd.deathCertificateConfirmation` off)
    therefore needs a second holder of `clinical.er.disposition` (ER abscondence) or `mrd.deaths.confirm` (death pending
    post-mortem) to close those cases; otherwise the case stays on the board until the 7-day request expires and is asked
    for again (it fails closed). Who may approve an ER abscondence beyond doctors (for example a senior nurse) is left for
    the hospital to decide.
  * A **medico-legal case** (its visit marked MLC, or in the MLC register) that ends in a death or an abscondence needs the
    police told first: `policeIntimation {policeStation, intimatedAt, informedBy, reference?}` (who informed the police,
    and the officer who took it; the GD or DD entry, if the station gave one), 422 `er.police_intimation_required` without
    it. The police are told after the patient arrived and not in the future: an `intimatedAt` more than 5 minutes before
    the arrival (another case's, or a mistyped date), or ahead of the server's clock, is 400 on
    `policeIntimation.intimatedAt`, as the MLC register's own intimation is checked against the case's identification.
    When the MLC register already records the intimation (`/mlc/intimation`), that one stands and nothing is typed again;
    an intimation recorded with the closing is checked and kept all the same (one typed when asking is kept though the
    register records its own before the approval).
  * Until it is approved the case stays open on the board, and shows the request waiting (`pendingDisposition`: the
    approval, who asked and when). Every closing of the case (`DisposeAsync`) is made under the case's lock (its visit's,
    `EncounterLocks`), held to the commit, with the case read again under it: while a death or an abscondence waits for
    approval, the case is closed no other way and no other closing is asked for (409 `approval.already_requested`, also for
    a discharge, an admission, a referral or LAMA), so two doctors asking at the same moment, one as absconded and one as
    died, leave one request, and a patient who died is not discharged meanwhile. Whoever asked withdraws it (the patient
    came back), or it is decided first. A case changed since the doctor loaded it is 409 `concurrency`. A rejected or
    withdrawn request changes nothing. Approved, in the approval's transaction (the approver must be able to open the
    patient's record): only the case as it was asked for is closed (`ApprovalRequest.SubjectVersion`,
    `EmergencyCase.StaleApproval`): one moved to a bay, triaged again or seen since makes the approval fail (422
    `approval.stale`), so a patient thought gone who came back and was put in a bay stays on the board. Otherwise the case
    closes as asked at the time it was asked for (`er.changed` is published after the commit, so the board and bays
    update at once), the visit closes, the police intimation and the approver are kept on the
    case (`departure`), and the closing is audited with both names (`er.died_pending_postmortem`, `er.died_override` at
    Critical, `er.absconded`). A case closed meanwhile makes it fail (`er.closed`), as does one that has since become
    medico-legal without the police told.
  * Closed as died, at once or on approval, the patient is marked deceased (`PatientDeaths.MarkDeceasedAsync`) from the
    certificate's time of death, or, without a certificate, the declared one, so bookings and messages to them stop; a
    death closed at once is audited `er.died` with its certificate. An absconded patient is not. The department's closing
    is its own declaration of the death: a certificate entered in error later (at once, or a confirmed one with a second
    doctor's agreement) does not take back the deceased mark while a case of the patient closed as died stands
    (`VitalRegistrationService`; the void's outcome says the patient stays deceased). A patient wrongly closed as died in the
    ER (a certificate made on the wrong patient, the case closed on it) stays deceased too, as an ER case cannot be
    reopened: it is corrected through the two-person deceased-status change on the patient record (Patients module); the
    void's *What it reaches* and its outcome say so.
  * On the case's *Doctor* tab (`DispositionSection`) a death asks for the time of death and shows the certificate as it
    stands, with its time of death. The time of death and the police's time start empty and must be entered: nobody
    declares a time by leaving the form as it opened. A time declared more than 10 minutes from the certificate's, or a
    police time before the arrival, is said before anything is sent. Without a confirmed certificate the doctor waits for
    it (nothing is sent), or chooses the post-mortem path (a medico-legal case with no certificate) or the emergency
    override with its reason; a certificate naming a stay on the ward offers neither (it is corrected first). A
    medico-legal case takes the police intimation unless the register records it. A closing that waits says *Ask for
    approval*, and the case shows it waiting (who decides it, and the request) in the dialog's header and on the tab.
* **Bays** (`ErBay`, `clinical.er_bays`). The department treats patients in bays (resuscitation, acute, minor, observation,
  isolation), each with a code painted on it, kept by whoever keeps the masters (`POST /bays`, `PUT /bays/{bayId}`,
  `masters.manage`; the board's *Bays…*). `GET /bays` lists them in board order with who is in each (initials for a
  restricted patient), how many are free and taken. The nurse or doctor (`clinical.er.triage`) puts a patient in a free
  bay or moves them to another (`PUT /cases/{id}/bay {bayId, version}`), and frees it while the patient stays in the
  department (`POST /cases/{id}/bay/release`); the disposition frees it. A bay holds one patient: a taken bay is refused
  (409 `er.bay_taken`, naming the case in it), and a unique index on an open case's bay settles two nurses at once; a bay
  out of use takes no patient (422 `er.bay_inactive`), and one already in it stays until moved. The board shows each
  patient's bay. Bays are not charged.
* **Medico-legal cases** (`PUT /cases/{id}/mlc`, `clinical.er.mlc`): the doctor enters the case in the MLC register,
  numbered `mlc-register`: who brought the patient, named unless a member of the public (a Good Samaritan is not
  compelled to give their name or other details, for the MLC form either: Motor Vehicles Act 1988, s.134A, and Central
  Motor Vehicles Rules 1989, rule 168), the alleged cause (road accident, assault, sexual assault, burns, poisoning…),
  where and when, the injuries as examined, the police station, and the doctor's council registration.
  The visit is marked MLC with the number (and the chart is kept without a retention limit). The police intimation
  (`/mlc/intimation`) records when, how, who received it and the GD/DD entry; after it the entry's facts cannot change
  (422 `mlc.intimated`). `/mlc/document` prints the intimation; `GET /mlc?from&to` is the register
  (`clinical.er.mlc` or `mrd.mlc.register`).
* **The wound certificate** (`WoundCertificate`, `clinical.wound_certificates`, one per MLC entry;
  `PUT /cases/{id}/mlc/wound-certificate`, first save creates, `clinical.er.mlc`). When the patient was examined, two marks
  of identification, the alleged history, and each injury numbered 1, 2, 3…: its kind (abrasion, contusion, laceration,
  incised, stab, chop, fracture, dislocation, burn, firearm, bite), site with its distance from a landmark, size,
  description, the weapon in the doctor's opinion (blunt, sharp, sharp-pointed, heavy sharp, firearm, thermal, chemical,
  bite, not known), its age, and its **nature under the Bharatiya Nyaya Sanhita 2023**: simple hurt (s.114), grievous
  hurt naming its kind of s.116 ((a) emasculation to (h) hurt that endangers life or leaves the sufferer in severe pain or
  unable to follow their ordinary pursuits for fifteen days), or the opinion reserved, saying what it waits for (an
  X-ray, a scan). A fracture or dislocation is never simple (s.116(g)). The examining doctor signs it from their own
  sign-in (`POST …/wound-certificate/sign`; an account linked to a doctor in the practitioner master, 403
  `wound_certificate.doctor_only`), whose name and registration are printed; signed, it does not change (422
  `wound_certificate.signed`). `GET …/wound-certificate/document` prints it (a draft is marked "Draft: not signed"),
  with the doctor's signature image, audited as PHI access.
* **The medico-legal report for a court** (`POST /cases/{id}/mlc/court-report {court, caseReference?, requisition?}`,
  `clinical.er.mlc` or `mrd.mlc.register`) → `PrintableDocumentDto`, made from the record and never typed again: the court
  and the case or requisition it answers; the MLC entry as registered; the police intimation; the examination and
  injuries of the **signed** wound certificate (a draft is left out and the report says no signed certificate is on the
  record); a sexual-assault victim's examination (BNSS s.184); the treatment's outcome in the department; the doctor's
  signature and space for the Medical Superintendent's. Each issue is on the patient's record, naming the court.
* **Sexual assault** (Bharatiya Nagarik Suraksha Sanhita 2023, s.184, formerly CrPC s.164A). The victim's medical
  examination is recorded (`POST /cases/{id}/mlc/examination`, `clinical.er.mlc`): by a doctor in the practitioner
  master, whose name, registration and gender come from it; its exact start and end; and who consented, the patient or
  a person competent to consent for them. It may be corrected until its report goes to the investigating officer
  (`/mlc/report`: who, when), due within seven days of the examination (s.184(6)); the register shows it due, overdue
  or sent, and the printed intimation carries the examination.
* **A child** (the Protection of Children from Sexual Offences Act 2012). The patient is a child when under 18 on the
  day of the incident, or of the case when that is not known. A date of birth under 18 makes the patient a child
  whatever is said; the doctor may say a patient with an older (perhaps estimated) one is a child; without one, the
  doctor says (400 `childVictim` until they do). A sexual assault on a child is a POCSO case:
  * the intimation names the Special Juvenile Police Unit or the local police (s.19(1); 400 `reportedTo` until it does),
    and the printed intimation is addressed accordingly;
  * a girl is examined by a woman doctor (s.27(2); 422 `pocso.woman_doctor`);
  * a parent, a person the child trusts, or a woman the head of the hospital nominates is present, named
    (s.27(3)–(4); 400 `attendantName`).
  * A case found to be a child's only after its examination was recorded keeps the examination as it was done. The
    case (`missingSafeguards`), the register and the printed intimation show which of s.27's safeguards it lacks; the
    doctor corrects the examination if it was recorded wrongly. Its report still goes to the investigating officer.

  No police requisition is asked for before emergency care (POCSO Rules 2020, r.6(3)): the ER treats first.
* **The victim's record is confidential.** Entering a sexual assault in the register puts the patient's record in the
  sexual-violence category (`patients.sensitive.sexual_violence`; doctors, nurses and medical records hold it), as a
  diagnosis of sexual abuse does: nothing may make a victim's identity known (Bharatiya Nyaya Sanhita 2023, s.72; POCSO
  Act s.23). An emergency case opens as the chart does: the board lists the patient, but the case, its MLC and the
  examination open only to staff holding each of the record's categories (403 `patient.restricted`), or by
  break-the-glass.
* **Free treatment** (Bharatiya Nagarik Suraksha Sanhita 2023, s.397, formerly CrPC s.357C; BNS s.200 punishes the
  person in charge of a hospital that does not give it). Every hospital treats the victim of rape or another sexual
  offence, or of an acid attack (cause `AcidAttack`, BNS s.124), free of cost. The register marks who is such a victim
  (`FreeTreatment`): an entry for a sexual assault or an acid attack marks the case's visit (`visit.freeTreatmentReason`,
  "BNSS 2023 s.397, MLC no. …", naming the law and the entry, never the offence), and:
  * the stay the patient is admitted to from it, at admission or when the cause is entered later;
  * a later visit the desk links to the entry by its MLC number (a follow-up for the same case, at check-in or on the
    admission). The entry must be the same patient's: another patient's visit given the number is billed as usual.

  Billing, the pharmacy and the lab then charge nothing and ask nothing first (see billing.md, pharmacy.md and
  diagnostics' payment gate). A cause corrected to another unmarks the visits it marked; a bill already finalised stays
  as issued.
* **Not built:** a tracking display for the waiting area; trauma scores beyond ESI; a supplementary wound certificate
  giving a reserved opinion (the signed one stays as it was; the opinion is given on paper, or the court report says it
  is reserved); the examination report's own form (the hospital's proforma is used, and HC360 keeps when it was made and
  sent).

## Antimicrobial stewardship
Antibiotics are classified on the WHO AWaRe list (2023) by their generic name (`Aware`; a combination needs every part,
and the most specific name wins). The hospital's restricted-antibiotic policy needs the stewardship team's approval for
every Reserve antibiotic and, by default, for carbapenems, piperacillin–tazobactam, cefoperazone–sulbactam, vancomycin
and teicoplanin; the facility setting `ams.restricted.extra` (comma-separated names) adds others.

* **Approval.** Signing a prescription with a restricted antibiotic opens an `AntimicrobialApproval` per line, in the
  prescriber's transaction, and alerts the `clinical.ams.approve` holders. The prescriber gives the justification
  (`POST /api/v1/ams/approvals/{id}/justification`: site, indication, empirical or targeted, culture sent). Someone other
  than the prescriber approves it for 1–42 days or rejects it with the alternative (`/decision`).
* **The pharmacy.** First doses go out while the approval waits, for 24 hours from prescribing; after that, always once
  rejected, and once an approval is over (the days approved have passed, or the review stopped the course), the OP
  dispense and the IP issue against the prescription are refused with 422 `ams.approval_required` (the Platform contract
  `IAntimicrobialStewardship`). An approval is judged by the same rule everywhere, at the counter, the ward's issue and
  the MAR: in force within the days approved and not stopped at its review (`AntimicrobialApproval.InForce`), each with
  its own reason (rejected; waited more than 24 hours; approval over; withdrawn).
* **Ward orders.** A ward medication order of a restricted antibiotic (Inpatient's `MarService.AddOrderAsync`: the
  doctor's own order, or a verbal or telephone one) raises the same `AntimicrobialApproval` through the Platform contract
  (`IAntimicrobialStewardship.RequestForWardOrderAsync`, staged in the order's own save, the same restricted list
  including `ams.restricted.extra`, the generic name read from the drug master when the medicine was picked from it), in
  the same queue. It is marked as a ward order (`AntimicrobialApprovalDto.wardOrder`, `wardOrderId` on the row;
  `prescriptionNumber` reads "Ward order"; `PrescriptionLineId` holds the order's id as its unique key), the 24 hours run
  from the order, and the prescriber is the doctor the order is in the name of: the request records their account when
  they have a single one and always the practitioner (`PrescribedByPractitionerId`), so the doctor justifies it, a nurse
  who wrote their verbal order does not, and neither the account nor the practitioner can approve it. The justification,
  the team's decision, the 72-hour and the culture reviews are a prescription line's. The same rule as the prescription's
  for going ahead: the first doses within 24 hours of the order, then, once rejected, or once the approval is over, the
  pharmacy's IP issue (`WardIssueRefusalAsync`) and charting a dose as given on the MAR (`DoseRefusalAsync`) are refused
  with 422 `ams.approval_required`. The MAR asks only about a medicine stewardship covers (`CoversAsync`: a line with a
  request of its own, or a restricted antibiotic) and bounds the time a dose is judged at: a slot the chart made at the
  later of the time given and the slot less the grace period, an extra dose when it is recorded as given (see Inpatient's
  MAR section). A dose dated after the 24 hours but before a rejection is refused as a pending one is (`ChartingRefusal`);
  a dose of a slot given before the rejection, inside the 24 hours, is still recorded.
* **By patient and antibiotic.** A chart line with no request of its own (a line the pharmacy made for a medicine issued
  with no order, a dose of a drug typed in with no order) and the pharmacy's issue to a patient are judged on the patient and
  the antibiotic: refused unless the patient has an approved request for it (in force: not stopped at its review, within
  the days approved), or a pending one with its first 24 hours still running, from a prescription line or a ward order of
  the same admission. An approval of an earlier stay covers nothing in the next one, even within its days: a readmitted
  patient's restricted antibiotic goes through stewardship again. The match is on the drug master's item or generic name,
  else the item's name. `RequestsForMedicinesAsync` returns the request that covers each chart line (its own, else the
  patient's best for the antibiotic in the line's stay) with `DoseRefusal`, for the chart. The pharmacy's checks
  (`IssueRefusalAsync`, `WardIssueRefusalAsync`) and the MAR's (`DoseRefusalAsync`) read the requests FOR SHARE, in the
  transaction of the issue or of the dose charted as given, so whatever ends a request (a decision, a review that stops it, a
  withdrawal, a merge) and an issue or a dose relying on it at the same moment take turns.
* **Withdrawn.** A request still waiting for the team ends with its line: a ward order stopped (Inpatient calls
  `IAntimicrobialStewardship.WithdrawForStoppedLineAsync` in the stop's save, for a ward order's request or the
  prescription line its chart line came from), a prescription cancelled, and the end of the stay (the discharge, or an
  admission cancelled in error) withdraw it (`AntimicrobialApprovalCloser`, in the raising module's transaction): status
  `Withdrawn`, `withdrawnAt` and `withdrawnReason` on the DTO, out of the waiting and review queues (still listed in the
  last 30 days), audited `ams.request_withdrawn`. Nothing is justified, decided or reviewed on it (422 `ams.withdrawn`),
  and it covers no dose or issue. A request already decided is not withdrawn.
* **Re-ordering.** The 24 hours are decided where requests are raised (`FirstDoseWindow`, for a prescription's line and a
  ward order alike), from the patient's other requests for the same antibiotic in the same stay: the same admission, or
  for an out-patient prescription with no admission the same visit (`AntimicrobialApproval.VisitId`). A new request
  within 7 days of a rejection there starts with no first-dose window (`FirstDoseDueBy` at the request's own time,
  `FollowsRejection`: approval is needed before any dose), and the window of a request raised while another there is still
  waiting (raised in the last 7 days, not withdrawn) runs from the earliest's; when that window has already closed, the
  refusal says the earlier request waited more than 24 hours, not that it was rejected. A request of another stay, one
  more than 7 days old, or a withdrawn one carries nothing over: the new request has its own 24 hours. A UHID merge
  repoints the requests to the surviving patient (`PatientsMergedHandler`). Without Clinical,
  `NoAntimicrobialStewardship` stands in: no request, no refusal. There is no emergency override: a prescription has none.
* **Known limit.** Antibiotics are matched on their generic name (the drug master's, else the name written): a medicine
  typed in on the ward, or on a prescription, under a brand name alone with no generic name (for example
  "Inj. Meronem 1 g") raises no request and is refused nothing. Pick the medicine from the drug master.
* **Review.** A course falls due for review 72 hours after prescribing (the antibiotic time-out) or as soon as a
  culture result is released for the patient (the laboratory calls `AntimicrobialCultureReview` on release), with the
  isolate and the antibiotic's result on its antibiogram. The team or the prescriber records the decision: continue,
  narrow, broaden, switch to oral or stop; a change names the new antibiotic, and continuing one the isolate resists
  needs a reason.
* **Report** (`GET /api/v1/ams/report?from&to`): restricted antibiotics by AWaRe group, approved, rejected, waiting
  and withdrawn; the median hours to a decision and the decisions made late (more than 24 hours after the request itself
  was raised, or still waiting past them, or withdrawn undecided past them: a request whose first-dose window carried
  over from an earlier one is counted from its own creation, not the carried deadline); the share with a culture sent;
  the reviews by decision.
* **Not built:** a time-out for antibiotics that are not restricted; days of therapy per 1000 patient-days (it needs
  the MAR's administrations); IV route of fosfomycin and minocycline (Reserve only intravenously) is not distinguished.

## The doctor's worklist (EMR-01)

*My worklist* (`/emr`) is the doctor's home screen. The filters (date, department, doctor) apply to every list, and
the side panel keeps results to review, unsigned encounters and notes, draft prescriptions and chart deficiencies. A
result to review opens the report itself, with an imaging study's images and the PACS viewer (see *Results on the
patient's record*), a note and *Acknowledge*. The main panel has three tabs, kept in the address (`?view=appointments`,
`?view=rounds`):

* **Queue**: today's tokens for the department, as before. F2 calls the next patient. *Start*, on a waiting or called
  token, makes one call: `POST /emr/encounters` for the visit starts the visit and puts the token in service on the
  server, in the same transaction, then opens the note (`worklistStart.test.tsx`).
* **Appointments**: the day's bookings in slot order, with a count of those still to come, arrived, seen and absent.
  A booking not arrived 15 minutes after its slot is marked *Late*; an arrived one shows its token. *Start* or
  *Continue* opens the consultation from the visit exactly as the queue does (the encounter's start puts the token in
  service), and a video booking links to the video consultations. The department's view adds each booking's doctor.
* **Ward round** (needs `inpatient.admissions.read` as well): the doctor's in-patients from
  `GET /api/v1/inpatient/rounds`, a page at a time (the count of all shown, the rest loaded on request; inpatient.md, *Ward round*), in the bed board's walking order or *most urgent first* (critical vital signs or a
  critical result, then abnormal vital signs, results waiting and patients not yet seen today). Each row shows the bed
  and ward, the day of the stay and provisional diagnosis, the safety flags, MLC, a discharge in progress and
  *Cross-consult* for another consultant's patient; whether the doctor has seen the patient today (a recorded
  consultant visit) and when they last wrote a note; results to review; and the latest vital signs' worst flag, with
  the flags in a tooltip. *Record visit* records the consultant visit, which is charged to the in-patient bill (the
  same dialog as on the admission). A row opens the chart. The round always shows the patients in hospital now.

**Restricted (VIP) patients** follow the bed board in every list, unless the user may open restricted records
(`patients.restricted.read`). They are named "Restricted patient", with a *Restricted* badge, and their clinical text
is left out: the complaint, booking reason and note title, a result's name and a deficiency's description. The
round also leaves out the diagnosis and vital-sign details. The token, time, bed, UHID and safety flags stay, so the
patient is still called and seen. Opening the chart asks for break-the-glass access.

**Confidential records** (a sensitive category, R-4: HIV, mental health, MTP, sexual violence) are treated the same way
for a user who does not hold every category the record is in, except that the name stays, as on the bed board: a
*Confidential* badge (`isConfidential`), and the same clinical text left out (a result reads "Confidential record").
Whether a list withholds a record is the chart's own rule (`PatientAccessGuard.WithheldChartsAsync`): break-the-glass
still running opens it on the lists too, as does `patients.restricted.read`.

The page header sums it up: the people waiting, the in-patients still to see, and the results to review.

**Dictating the note.** On the encounter workspace, *Dictate with AI* turns the doctor's dictation into a SOAP draft
with ICD-10 suggestions, which the doctor checks and inserts into the note (AI module, see `docs/modules/ai.md`). The
signing checklist warns while a placeholder from the draft (`[NAME_1]`) remains in the note.

## One open encounter per visit and doctor

Starting an encounter for a visit looks for the doctor's unsigned encounter on it and, when there is one, answers 409
`encounter.already_open` with its `encounterId`; the worklist then opens that note instead (`useStartEncounter`). Two
starts at the same moment (two tabs or two devices, or a double click that got through) both looked before either saved,
and each made a note. The database holds the rule as well: the partial unique index
`ux_encounters_one_open_per_visit_and_doctor` on `(visit_id, practitioner_id) WHERE visit_id IS NOT NULL AND status =
'InProgress' AND is_deleted = false AND started_at >= TIMESTAMPTZ '2026-11-23 00:00:00+05:30'`. The second start's save
is refused and rolled back; it then reads again, finds the first start's encounter and answers the same 409 with its id
(`EncounterConfiguration.SecondOpenEncounter`, `ConsultationStartTests`). A stay's encounters, which have no visit, are
not held to it, nor is a signed, amended or deleted encounter.

**Duplicates from before the rule.** The race the rule closes may already have left a doctor two unsigned encounters on
one visit, in a pilot or training database. The index holds from the start of the day (India) of the release that brings
it (`EncounterConfiguration.OneOpenPerVisitFromDate`, set to the release day when its migration is made; 23 November 2026
until then), so encounters started before that day never stop it: they stay as they are, for the doctor to sign one of
each pair. A database that kept running the release before after that day may hold such pairs started on or after it,
which the index would refuse. Nothing is changed for them silently, as they are the doctor's notes: before it builds the
index, the migration runs the check `OpenEncounterDuplicates.FindSql` (unsigned encounters of one doctor on one visit,
started from the index's first day, as the index reads them) and, when it finds any, stops the upgrade with an error
naming each doctor's encounters by UHID, visit number, doctor and the times they were started, and pointing to
[DEPLOYMENT.md](../deployment/DEPLOYMENT.md#before-upgrading-two-unsigned-encounters-of-one-doctor-on-one-visit)
(`OpenEncounterDuplicates.StopUpgradeSql`). The migration is rolled back and the new release does not start (migrations
run at start-up): the previous version is put back, the doctor signs the encounters with it, and the upgrade is run
again. The check names the patient, visit and doctor where it can, and finds a pair whose visit or doctor row is missing
too, named by its id, so nothing the index would refuse slips past it.

## Who signs off another doctor's work (maker-checker, slice 15)

Three acts let one doctor answer for another's patient. Each is strict by default; the hospital relaxes one only for
the whole hospital or a facility, through its setting, and switching a setting off waits for a second administrator
(SettingGuard; switching it back on is at once):

| Act | The rule | Setting (default on) |
|---|---|---|
| Sign or amend a discharge summary | Only the stay's consultant or a doctor on its care team signs it, or amends it once signed, as themselves: signing records the signer's own practitioner, never the consultant's in their place, and an account not linked to a doctor does not sign or amend (403 `discharge_summary.not_care_team`, `discharge_summary.doctor_required`). An amendment answers for the stay as the signature does: the summary keeps its signer's name and signature, and names the doctor who amended it beside the amendment (`amendedByName`) | `clinical.dischargeSummary.careTeamOnly` |
| Write and sign an open encounter, and its diagnoses | The encounter is its author's: they write and sign it, or a doctor covering for them, on the care team of the encounter's stay with them, handed the patient over by them while the handover runs, or, for a resident's note, the consultant supervising them (403 `encounter.not_author`; see below). The covering doctor signs as themselves (`signedByPractitionerId`, `signedByName`, the name on the printed consultation summary). An account not linked to a doctor, or linked to a nurse's or therapist's practitioner record, writes the note it was given (a scribe) but never signs it (403 `encounter.doctor_required`). The detail says which (`mayWrite`, `maySign`), and the worklist opens each doctor's own note on a visit (`consultEncounterId`) | `clinical.encounters.amendByAuthorOnly` |
| Amend a signed encounter | Its author (the doctor it was signed as, or the account that signed it) amends at once. Any other doctor asks (202, `clinical.encounter_amend`); the author or the head of the encounter's department (`Department.HeadPractitionerId`) approves, anyone else holding `clinical.encounters.sign` is refused (403 `encounter.amend_approver`, the request still waiting). Made only over the encounter as asked (`approval.stale`), recorded as the asking doctor's amendment "(approved by …)", the original kept in the amendment history, audited `encounter.amended_with_approval` | `clinical.encounters.amendByAuthorOnly` |
| Acknowledge another doctor's critical result | The ordering doctor, a doctor on the care team of the patient's stay in a bed now when the ordering doctor is on it too, or a doctor the ordering doctor handed this patient (or all their patients) over to, while the handover runs (403 `result.not_covering`). An acknowledgement on someone's behalf is audited `result.acknowledged_covering`. Results that are not critical, and results no doctor ordered, are anyone's to acknowledge, as before | `clinical.criticalResults.coveringOnly` |

Switching `clinical.encounters.amendByAuthorOnly` off lets any doctor amend another's signed encounter, and so write and
sign another's open one as well (`EncounterAuthorshipTests`). Whatever the settings, a doctor (a consultant, resident or
visiting doctor) starts an encounter in their own name only (403 `encounter.own_name`): only a scribe names the treating
doctor.

**A resident's note** is completed and signed, as themselves, by the consultant supervising them. HC360 keeps no list of
which consultant supervises which resident, so these are the consultants who answer for the patient the resident saw: the
consultant of the stay the note is written on, the doctor the patient came to see on the note's visit, and the head of
the note's department, who also approves another doctor's amendment of it (`ClinicalSignOff.SupervisesResident`). A
consultant (or visiting doctor), never another resident; and only a resident's note: a consultant's is written by its
author or a doctor covering for them. Without it a resident's note could be finished only by the resident or on a
handover, while the consultant who sees the patient with the resident answers for it. Any other doctor writes their
own note for the patient (*Start my own note*; one open note per visit and doctor).

**The care team** of a stay is its consultant, the admitting doctor, and every doctor who recorded a consultant visit
during it (a cross-consultation, a round for a colleague). The Inpatient module keeps the stay and gives it to
Clinical through `IStayCareTeams` (`StayCareTeams`), as Inpatient references Clinical and not the other way round.

**Handovers** (`DoctorHandover`, `clinical.doctor_handovers`; `/emr/handovers`, the worklist's *Hand over…*): the
doctor who hands over records it from their own sign-in, to another active doctor, for all their patients or one, for
up to 7 days; either doctor ends it early. The pure rules are in `ClinicalSignOff` (`ClinicalSignOffTests`); the API,
the approvals and the settings are tested end to end (`ClinicalSignOffTests`, integration).

**A planned discharge waits for the signed discharge summary** (NABH COP/MOM): Clinical's `DischargeSummaryDischargeHold`
is one of the Inpatient discharge's `IDischargeHoldSource`s, marked `PlannedDischargeOnly`. While the stay's summary is
unwritten or a draft, a discharge home or a referral is refused with 422 `discharge.summary_unsigned`; once it is signed
(or amended after signing) the stay closes. A death, LAMA, DAMA or an absconded patient is not held by it: they keep
their own rules. On by default; `clinical.discharge.signedSummaryRequired` set to false for the hospital or a facility
turns it off, which a second administrator approves (SettingGuard). Tested end to end in `DischargeSummaryHoldTests`.

## Consents (EHR-06)

Consents are the Patients module's `PatientConsent` records (`/api/v1/patients/{id}/consents`): one consent history
per patient, which Engagement (campaigns, messages) and Interop (record sharing) read. Staff record and withdraw them
on the patient profile and in the chart's **Consents** tab.

* **Recording** (`patients.consents`): the consent, the decision (given or refused), who signed (the patient, or a
  named relative or guardian with the relation), the witness, the form's version and notes.
* **What a record-sharing consent covers.** A given *Sharing records with other care providers* consent shares the
  whole record with every partner account, or only what the patient chose: which partner accounts may read
  (`GET /api/v1/patients/consents/sharing-partners`, `patients.consents`: other providers' integration accounts, given
  `fhir.read` by a role the hospital made), what for (the HL7 v3 purposes of use: treatment, emergency treatment, care
  coordination, insurance or scheme claims, public health, research, the patient's own request), which kinds of
  records (visits and diagnoses, allergies, medicines, lab results, scan and heart test reports, vital signs,
  documents; a patient's home-monitoring readings go with the vital signs, a home glucose with the lab results and an
  ECG patch's rhythm with the heart tests, as the labels say), the records' first and last days, and the last day it lets anyone read. It is recorded as
  `CaptureConsentRequest.sharingScope` and listed as `ConsentDto.sharingScope`, the accounts by name. 400 when a scope
  comes with another consent or a refusal, or its records end before they start; 400 `consent.sharing_ended` for a last
  day already past; 400 `consent.sharing_partner` for an account that is not a partner. The FHIR API applies it to
  every read and search ([interop.md](interop.md#consent-and-access-rules)).
* **Withdrawing** (`patients.consents`, a reason of up to 300 characters): only a consent that was given and not
  withdrawn; a refusal has nothing to withdraw (422 `consent.not_granted`), and a withdrawal is final
  (422 `consent.revoked`). The consent stays in the list, marked withdrawn, with when, by whom
  (`RevokedByUserId`) and why. To agree again, a new consent is recorded.
* **Standing permissions and one-off consents** (`PatientConsent.IsStandingPermission`). Sharing records, SMS and
  WhatsApp updates, health offers, video consultations, research and photographs hold until withdrawn, so withdrawing
  one, or recording a refusal, ends every earlier grant of the type ("The patient refused when asked again."). General
  treatment, high-risk procedure, anaesthesia and transfusion consents belong to one stay or operation: each is
  withdrawn on its own.
* **What stops at once**: record sharing with other providers (Interop), health-offer campaigns, feedback requests
  and follow-up reminders (Engagement). For the others, HC360 records the withdrawal and the screen tells staff what to
  do (for a procedure consent: tell the treating doctor; the procedure must not go ahead without a new consent).
* **Access**: listing, recording and withdrawing follow the record's restricted-record rules (403
  `patient.restricted`), and every listing is in the audit trail ("Viewed consents"). Withdrawals from the portal
  (the patient), WhatsApp STOP replies (no user) and opt-out links go through the same `PatientConsent.Revoke`.

## Patient documents (EHR-04)

Scans, outside reports, referral letters and signed forms attached to the record are the Patients module's
`PatientDocument` records, each with its type, the date on the document and where it came from. The file itself is
uploaded first to the file store (`POST /api/v1/files`), which keeps it encrypted at rest. Staff attach them on the
patient profile's **Documents** tab, and open them there and on the chart's.

| Method | Path | Permission | Notes |
|---|---|---|---|
| GET | `/patients/{patientId}/documents` | patients.documents | → `PatientDocumentDto[]{id, fileId, type, title, documentDate, source, notes, createdAt, fileName, contentType, sizeBytes}`, newest first; audit "Listed documents" |
| POST | `/patients/{patientId}/documents` | patients.documents | `AttachDocumentRequest{fileId, type, title, documentDate?, source?, notes?}` → 201 `{id}`. `type`: IdProof, InsuranceCard, ExternalReport, ReferralLetter, Consent, Prescription, DischargeSummary, Imaging, Photo, Other. `title` (required) and `source` (such as the outside lab or hospital) up to 200 characters, `notes` up to 1,000, none with control characters; `documentDate` not after today in the hospital (IST). 400 on `fileId` for a file not uploaded; 422 `document.other_patient` for a file uploaded for another patient |
| DELETE | `/patients/documents/{documentId}` | patients.documents | → 204. The document leaves the list; the encrypted file is kept |

* **Access**: listing, attaching and removing follow the record's restricted-record rules (403 `patient.restricted`
  until break-the-glass, or with `patients.restricted.read`), and a patient who does not exist is a 404
  (`patient.not_found`). Each document attached or removed is in the audit trail as a data change
  (`PatientDocument.create`, `PatientDocument.delete`), with the patient, who and when.

## Identity checks (INT-BIO)

The front desk can check that a patient is the holder of the Aadhaar number they give, with their fingerprint: the
Patients module's `PatientIdentityCheck` records (`/api/v1/patients/{id}/identity-checks`), on the patient profile's
**Identity** tab. UIDAI answers through the hospital's AUA (`IAadhaarAuthenticator`; the protocol, the settings and the
simulator are in [integrations.md](integrations.md#aadhaar-authentication-int-bio-patient-identity)). It is off until
an administrator sets up `integrations.aadhaar`.

| Method | Path | Permission | Notes |
|---|---|---|---|
| GET | `/patients/identity-checks/setup` | `patients.identity.verify` | `AadhaarCaptureSetup {provider, problem, environment, fingerDataType, fingerCount, timeoutSeconds, training}`: what the workstation's reader is asked for, or why checks are not available |
| GET | `/patients/{id}/identity-checks` | `patients.read` | The last 50 checks, newest first (`IdentityCheckDto`). Restricted-record rules apply (403 `patient.restricted`), and every listing is in the audit trail ("Viewed identity checks") |
| POST | `/patients/{id}/identity-checks` | `patients.identity.verify` | `VerifyIdentityRequest {aadhaarNumber, pidData, consent}` → `IdentityCheckDto`. See below |

`patients.identity.verify` ("Check a patient's identity with their Aadhaar fingerprint (UIDAI) or their ABHA (a code from ABDM)") is given to
FrontOffice and HospitalAdmin.

* **The request.** `aadhaarNumber` is the 12-digit Aadhaar number or 16-digit Virtual ID as the patient gives it
  (spaces and dashes allowed; an Aadhaar number must pass the Verhoeff check). `pidData` is the capture HC360 Desktop's
  fingerprint reader returned, encrypted for UIDAI (at most 2 MB). `consent` must be true: the patient agreed after
  being told what the check is for and that they may show another identity document instead (400 otherwise).
* **Refused before UIDAI is asked**: a merged record (422 `patient.merged`: check the surviving one); another Aadhaar
  number than the one on the record (422 `patient.aadhaar_mismatch`, naming its last 4 digits); a number linked to
  another patient (409 `patient.aadhaar_in_use`, naming the UHID). When UIDAI could not be asked (not set up, a capture
  that could not be used, a training capture sent to `uidai`), the answer is 422 `patient.identity_check_failed` with
  the reason, and nothing is kept.
* **Kept.** Every check UIDAI (or the simulator) answered: `outcome` (`Verified`, `NotVerified`, `Failed`), the
  message, the number's last 4 digits, `usedVirtualId`, the provider, UIDAI's error code, HC360's transaction id,
  UIDAI's response code, the reader's provider and model, who checked and when. Never the number or the capture. The
  check is audited (`patient.identity_checked`, a warning when the fingerprint did not match).
* **Linked.** A verified Aadhaar number is then linked to a record that had none (`linkedAadhaar`: last 4 digits and
  blind index only, though registration keeps the full number: UIDAI allows a number used for authentication to be kept
  only in an Aadhaar Data Vault; audited as `patient.aadhaar_linked`). The database keeps one record per Aadhaar
  number (`ux_patients_aadhaar_index`). If another desk linked the number to another record while UIDAI answered, the
  check is still kept but the number is not linked, and the answer is 409 `patient.aadhaar_in_use`, naming that UHID.
  Registration and editing give the same answer when they lose such a race.
* **Merging** records moves their identity checks to the surviving record.

## Prescribing safety (ERX-02/06)

Checks run in `Domain/Safety` (pure, unit-tested) against the prescription, the patient's current medicines (signed
prescriptions still within their course, and what the ward gives that no signed prescription carries: active ward
orders and pharmacy supplies without a prescription line, from Inpatient's `IWardMedicines`, named "already prescribed
on the ward chart"; all facilities) and active drug/other allergies:

| Check | Result |
|---|---|
| Allergy — ingredient matches allergen (combination products split; Indian/US spellings and salts normalised) | Major, **blocking** |
| Class allergy — penicillins, cephalosporins, carbapenems, sulfonamides, NSAIDs (aspirin included), fluoroquinolones, macrolides, tetracyclines, aminoglycosides, opioids, ACE inhibitors | Major, **blocking** |
| Cross-sensitivity (penicillin ↔ cephalosporin/carbapenem) | Moderate/Minor warning |
| Interaction table — Major / Moderate / Minor | Major **blocking**; others warnings |
| Duplicate therapy (same ingredient in two products, including current medicines; two NSAIDs) | Moderate warning |
| Maximum daily dose, **summed per ingredient** across the new lines and current medicines; for a medicine typed in on the ward chart with no order, also the same medicine's doses already given in the 24 hours before it, each as one dose (`SafetyCheckInput.GivenDoses`, SRS revision 2.7); a medicine "as directed" counts at the most its limits allow | Major, **blocking** |
| Dose not computable although a limit exists: a dose the reader cannot read exactly (`DoseCalculator.ParseDose`), such as a number grouped in a way it cannot be sure of (`1,5 mg`), a unit it does not know in a dose or a strength (`500 मिलीग्राम`, `5000 units`), or digits other than 0 to 9 (`५०० mg`, `१-०-१`); a daily total or a rate per kilogram (`30 mg/kg/day`, `1 mcg/kg/min`), or a dose per kilogram of a combination; or a dose per kilogram with no weight recorded for the patient, when the warning asks for the patient to be weighed. `1,500 mg` and `1 000 mg` are read as 1,500 and 1,000 mg, `100 µg` as 0.1 mg with the micro sign or the Greek mu (`μg`), and a dose per kilogram (`15 mg/kg`, `15 mg/kg/dose`) is worked out from the weight last recorded with the patient's vitals, at any facility and however long ago, leaving out a reading marked entered in error; the maximum-dose alert shows the weight and the day it was taken (`Paracetamol syrup: 8000 mg/day (100 mg/kg × 20 kg, weighed on 5 Dec 2026)`). None is ever read as another number (review medication-safety-1) | Minor warning (never silently skipped) |
| Methotrexate on a daily schedule | Major, **blocking** |
| Route against the dosage form (the drug master's form for one of its medicines, else the line's, else its name): a line with no route; an injection with a route an injection is not ordered by (Oral, Nasogastric, Rectal, Topical…; its solution may be nebulised, inhaled or put into the nose, as adrenaline, acetylcysteine and colistin are nebulised and midazolam given into the nose); a tablet, capsule or syrup given IV, IM or SC. A form the master calls injectable (an injectable suspension) is an injection. `Other` stays open for intrathecal, intra-articular and similar | Major, **blocking** |
| Schedule H1/X medicine | Info + explicit `confirmControlledDrugs` + controlled-drug register entry |
| The prescriber's medical council registration has lapsed today (India), as HR records it (`IRegistrationStanding`, *The prescriber's registration* below): one alert over every line, first, kind `Registration`, naming the registration, its number and when it expired ("REGISTRATION: Dr. Arun Kumar's Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026, and no renewal is on record.") | Major, **blocking** |

The editor fills a line's route from the drug master's dosage form when the form leaves no doubt (tablet: Oral, cream:
Topical, inhaler or nebuliser: Inhalation, IV infusion: IV) and leaves it empty when it does not (an injection: IV, IM
or SC is the doctor's choice; a solution; drops); a line is not saved without a route, and one the form contradicts is
refused as the server refuses it. The route goes to the pharmacy label and the nurse's medication chart.

Blocking alerts need `overrideReason` (≥ 10 characters; audited as `prescription.safety_override`, severity Critical);
every other warning needs `acknowledgeWarnings`. The alerts shown at signing are stored on the prescription
(`safety_alerts` jsonb). Only the prescribing doctor can sign.

**The prescriber's registration.** A doctor practises, and so prescribes, only while registered with a medical council
(the Tamil Nadu Medical Council, TNMC, another State Medical Council or the national register). The check, the dry run
(`POST …/check`) and signing (`POST …/sign`) ask HR, through the Platform contract `IRegistrationStanding`, whether the
prescriber's registration has lapsed today in India (`PrescriptionSafetyService.PrescriberAlertAsync`,
`PrescriberRegistrationCheck`):
* *Lapsed* means HR records at least one `MedicalCouncilRegistration` credential on the employee record that links the
  practitioner that has expired before today, and none is valid today: a credential is valid from its issue date (when
  recorded) to its expiry date (one expiring today is still valid; one with no expiry date is for life; a renewal issued
  after today does not cover today). A renewal counts however HR recorded it, as a new credential or as new dates on the old one,
  except that an edit never moves the issue date past the old expiry: a renewal after a gap is a new credential, so the gap
  stays a lapse (`docs/modules/hr.md`, *A lapsed council registration*). A gap between an expiry and a later-dated renewal
  is lapsed until the renewal's issue date. A registration not yet in force (issued after today, with nothing expired) is
  treated exactly like none on record: it blocks nothing.
* **No registration recorded is not a lapse**, and nothing is blocked for want of one: HR goes live in wave 6, after the
  doctors start prescribing in wave 3, and the doctors' registrations are entered then. Without the HR module,
  Platform's stand-in (`NullRegistrationStanding`) knows of none.
* The alert is an ordinary blocking alert: 422 `prescription.safety_block` with it in `data`, and the doctor signs only
  with `overrideReason` (≥ 10 characters), audited as `prescription.safety_override` at Critical with the alert in its
  details. It covers every line, so the pharmacy holds each line until a pharmacist has read it, as for any alert a line
  is signed over.
* Pharmacy's own refills (a refill authorisation recorded on a dispensed prescription, a refill request approved) are issued
  in the same doctor's name and are checked the same way, with the same override (`docs/modules/pharmacy.md`, *Refill rules*).
* The override reason counts trimmed: at least 10 characters once its spaces are taken off, checked by the sign and refill
  requests' validators and again when signing, so a reason of nine spaces and an "x" signs nothing.
* Not built: the doctor who is lapsed overrides their own block with a reason and no second person, as HC360 asks for none on
  a prescribing safety override; the Critical audit entry is what is reviewed. A doctor's OPD sessions and appointment
  booking (Scheduling) are not checked: patients can still be booked, and the prescriptions are blocked at signing.
* A refill is issued in the original prescriber's name and is checked for that doctor's registration: only that doctor,
  signed in as themselves, overrides it; anyone else's refill is refused and sent back to them
  (`prescription.refill_needs_prescriber`).
* The practitioner record's own registration number (`prescription.registration_missing`) is a separate rule: it is what
  the prescription prints, while HR's credential says whether the registration is still in force.

The same checks serve a ward's medication order (`IMedicationSafetyCheck`, `WardMedicationSafety`): Inpatient asks before
it writes one, and refuses it on a blocking alert unless the order gives its own override reason (see
`docs/modules/inpatient.md`, *Safety check of a ward order*). The ward's frequency in words is read as a prescription
line's (`WardFrequency`); the controlled-drug notice is left out. The doctor the order is written in the name of (the
`prescriberId` Inpatient passes: the doctor's own order, or the ordering doctor of a verbal or telephone order a nurse
writes) is checked as an e-prescription's prescriber is, with the same `Registration` alert.

They also serve what the pharmacy hands over (`IDispensingSafetyCheck`, `DispensingMedicationSafety`): a refill of an
earlier prescription, when it is queued and again when it is dispensed, an e-prescription dispensed more than a day after
it was signed, and a counter sale. The medicines are checked together, so two lines of one sale meet each other; for a
registered patient also against their active allergies and current medicines: signed prescriptions but the one handed over
(the one a refill repeats, or the one dispensed; for a Clinical refill prescription, `RefillOfPrescriptionId`, the source it repeats too, as at signing, and the pharmacy's sales of the source, which `MedicineDispensed.PrescriptionId` identifies), the ward's, and what the pharmacy dispensed to them in the last 30 days,
which the pharmacy passes (`MedicineDispensed`: this module does not read its sales), each medicine once (one of the same
ingredients as a medicine already counted is not counted again) and named in an alert as dispensed on its invoice. For a
walk-in customer, line against line only. A medicine of the drug master is named, and its form read, as the master has
them. For a prescription dispensed late (`SigningOverridesAcknowledged`), a finding its prescriber overrode at signing for
a line (a blocking alert the prescription was signed over, kept with it) is reported again acknowledged
(`acknowledgedAtSigning`), not blocking. An interaction or duplicate-therapy finding is matched by its ingredient pair and
kind (`interaction:warfarin|aspirin`), not by the ids of the two medicines, so one met again under another id (the sale item
of a refill's earlier course, the refill's own line) is still known; an allergy is matched by its line. Anything new blocks. The pharmacy is given the allergies (to the drug, its class, a
cross-sensitivity), the interactions and duplicate therapy; dose and route are not checked (a sale has neither, and a
prescription's were checked at signing). What the pharmacy does with what it finds is in `docs/modules/pharmacy.md`.

## The out-patient journey's clinical steps (SRS 2.3.D)

Clinical reports two steps of an out-patient visit's journey to Patients (`ClinicalJourneySource`, the Platform contract
`IOutpatientJourneySource`; the journey, its setting `patients.outpatientJourney.mandatory` and its gates are in
[patients.md](patients.md#the-out-patient-journeys-steps-are-mandatory-srs-23d-opw-)), and enforces the gates that are
its own while the facility enforces the steps.

**Vitals (OPW-02, OPW-03).** A set of vital signs names the visit it was taken for (`vital_signs.visit_id`): the visit the
vitals screen sends (`visitId`), else the encounter's, else the patient's one open out-patient visit or teleconsultation
of the hospital day (`OutpatientVisits.OpenTodayAsync`; none with two, as a guess is not made). The step is Done by the
first set of the visit not entered in error ("Vital signs recorded", by whom and when), or by a nurse's or doctor's record
of why they were not taken (`clinical.vitals_not_taken`, one per visit, audited `vitals.not_taken` as Warning; "Not
taken: the patient refused"). With neither, it is not applicable for an emergency or priority token and for a
teleconsultation, and pending otherwise (`opd.vitals_pending`). The doctor's first encounter for an open visit is refused
while it is pending (`EncounterService`, 422 `opd.vitals_required`), as is the start of the queue token (Patients).

**The consultation's outcome (OPW-04).** Done by the first prescription for the visit the doctor signed (not in-patient,
not a refill, not cancelled; "Prescription NHRX… signed"), or by the doctor's "no medicines prescribed"
(`clinical.no_medicines_prescribed`, one per visit, with the advice given instead if any). Pending otherwise
(`opd.consultation_outcome_pending`), naming a draft still to be signed or cancelled. The finish of the queue token is
refused while it is pending (Patients, 422 `opd.consultation_outcome_required`). Where the facility enforces the steps an
out-patient prescription is written on a visit (400 on `visitId` otherwise), and a repeat once its visit is over goes on
the patient's one open visit of the day, as its outcome. A refill is not a consultation's outcome.

**Events.** `VitalSigns.MarkRecorded` raises `VisitVitalsResolved` (with `vitalSignsId`) for a set taken for a visit, and
a "not taken" record raises it with `notTakenReason`. Signing a visit's out-patient prescription raises
`VisitConsultationConcluded` (with `prescriptionId`), and "no medicines prescribed" raises it with
`noMedicinesPrescribed: true`. Both new tables are moved to the record kept by a merge (`PatientsMergedHandler`) and are in
the personal-data catalogue.

## Events

Raised:

| Event | When |
|---|---|
| `ServiceOrderPlaced` (Platform) | one per order line on placement (encounter orders, order sets, health-checkup tests); carries the line's `Quantity`, and `PackageBookingId` (so `IsPackageComponent`) on health-checkup tests, which Billing charges once under the package. An order refuses to place if its source and package link disagree (`order.package_link`) |
| `ServiceOrderCancelled` (Platform) | line or order cancelled, checkup cancelled / no-show, a check-up's stop marked not done (its tests not done yet); and a line Diagnostics withdraws because its visit or stay closed before the work began (`ClinicalOrderService.WithdrawLinesAsync`, with the reason: "Visit cancelled: …", "Admission cancelled: …", "Patient discharged before the sample was collected"), so the department cancels the work and its charge as it does for the clinician's own cancellation. A line withdrawn, or a check-up's tests cancelled with the booking or with their stop, is pushed to the EMRs open on the patient once that change commits (*Real-time* below) |
| `PrescriptionSigned` (Platform) | prescription signed or refill issued (lines with snapshot and quantity) |
| `PrescriptionCancelled` (Platform) | signed prescription cancelled |
| `PrescriptionSharedWithPatient` (Platform) | an out-patient was told their prescription is ready (the "prescription shared" message): at signing, or, where the DSC was required then, once it was signed with the DSC; once per prescription (`patient_notified_at`). Virtual Care adds its SMS after a video consultation |
| `EncounterSigned`, `EncounterAmended` (Clinical.Domain) | encounter signed / amended (follow-up and referral data for CRM, doctor fees). Engagement starts the follow-up and chronic-review calls from a signed note, and keeps the follow-up in step with an amendment |
| `DischargeSummarySigned` (Clinical.Domain) | discharge summary first signed |
| `HealthCheckupCompleted` (Clinical.Domain) | checkup completed; Engagement schedules the next check-up's recall |
| `ImmunizationRecorded`, `ImmunizationEnteredInError` (Clinical.Domain) | dose recorded (with the recording facility and `nextDueOn`) / marked as entered in error; Engagement keeps the next dose's reminder |
| `VisitVitalsResolved` (Platform) | vital signs recorded for a visit (`vitalSignsId`), or why they were not taken (`notTakenReason`): the visit's vitals step (SRS OPW-02, OPW-03) |
| `VisitConsultationConcluded` (Platform) | a visit's out-patient prescription signed (`prescriptionId`; not a refill), or "no medicines prescribed" recorded (`noMedicinesPrescribed`): the consultation's outcome (SRS OPW-04) |

Handled (same transaction):

| Event | Action |
|---|---|
| `PatientsMerged` (Patients) | re-points every clinical row (all facilities, including soft-deleted) to the surviving patient; keeps at most one "no known allergies" statement, and none when an active allergy exists. A DSC-signed prescription stays Valid: its signed bytes keep the duplicate's record, which the check follows to the survivor (*Signing with the doctor's DSC*) |
| `VisitCancelled` (Patients) | `HealthCheckupVisitCancelledHandler`: the check-ups checked in on the visit are cancelled as their own cancellation does (package charge, then the tests not done, then the booking, with "Visit cancelled: …"), under the visit's lock. A check-up whose package charge is on a finalised bill is kept with its tests, since the patient has paid for them, and `healthcheck.manage` holders are told to cancel the bill or issue a credit note first. Diagnostics leaves a check-up's tests to its booking |
| `PatientAdmitted` | opens the MRD chart of the admission |
| `PatientDischarged` | sets chart discharge time and due date (+7 days), queues ICD coding (Pending), stamps the discharge summary |
| `DiagnosticReportReleased` | completes the order line, with the report's id as its `resultReference`, and adds/re-opens a "result to review" for the ordering doctor (a test ordered at the lab counter has no clinical order: the review goes to the hospital doctor the counter order names, the event's `ReferringPractitionerId`, at the facility the report was made at; a review filed before that was carried is given its doctor and facility by the next release or amendment on the report), which is the report's *Result* on the timeline: one per report, however many of its tests are released, together (one announcement per test in the same save) or one after another. A critical result the doctor has not acknowledged keeps the review critical, whatever is released with it or after it. The line completed, on a doctor's order or on the one a health check-up's booking placed, is pushed to the EMRs open on the patient once the release commits, once for the order however many of its tests are released together (*Real-time* below); a report released again, corrected or with an addendum, changes nothing on the line and pushes nothing |
| `ServiceOrderStarted`, `ServiceOrderCompleted` (SpecialtyCare) | `ServiceOrderProgressHandler`: the department has begun the line's work (the first dialysis session booked for the order started, the first physiotherapy session given, the first unit of blood issued), and has given all of it (the sessions ordered, the physiotherapy referral completed, the units of blood requested issued or their request closed with some of them issued), with the reference it names (the last session's number, the referral's or the blood request's id, which the staff app opens) as the line's `resultReference`. The line moves to *In progress* only from *Ordered*, and is completed only while open: a line cancelled meanwhile stays cancelled, and one completed stays so (a unit of blood returned unused reopens the request, not the line). A line moved is pushed to the EMRs open on the patient once the department's save commits (*Real-time* below) |
| `ServiceOrderWithdrawn` (SpecialtyCare, Diagnostics) | `ServiceOrderProgressHandler`: the department ended the line's work before any of it was given (a physiotherapy referral, a blood request or a surgery cancelled, by its staff or because the patient's stay ended) or its result was reported (a laboratory test, an imaging study or a cardiology study cancelled). An open line is cancelled (and the order, once all its lines are) with the department's reason ("Physiotherapy referral cancelled: …", "Lab test cancelled: …", kept to the 300 characters a line's reason has); the department has ended its own work, so no `ServiceOrderCancelled` goes back to it. A line already closed stays as it is: the department ends its work in this way too when the line was cancelled here. A line it cancels is pushed to the EMRs open on the patient, as one moved is (*Real-time* below) |
| `SurgeryCompleted` (SpecialtyCare) | `SurgeryCompletedHandler` records the operation as a `ProcedureRecord` (source `OperationTheatre`, performed at knife to skin, the surgeon as performer, the booking's side), once per booking (unique `surgery_booking_id`), in the latest encounter of the admission (or visit) that began before it ended. The booking's code is kept only when the procedure catalogue has it, since theatres often book with the hospital's tariff code |

Real-time (ids only): `clinical.order.placed` / `clinical.order.changed` (facility), `pharmacy.prescription.signed` /
`pharmacy.prescription.cancelled` (`pharmacy:{facilityId}`), `clinical.flags.changed` / `clinical.vitals.recorded`
(`patient:{id}`). In-app notifications: referral to the referred doctor on signing; critical vitals to the treating doctor.

`clinical.order.placed` and `clinical.order.changed` carry `{id, patientId}`, and the EMR's orders panel reads the patient's
orders again on either (`useLiveOrders`). The order endpoints send theirs after their own commit. A department changes a
line inside its own transaction, through the handlers above (`ServiceOrderProgressHandler`,
`DiagnosticReportReleasedHandler`), Diagnostics withdraws lines inside the transaction of the visit or stay closing
(`ClinicalOrderService.WithdrawLinesAsync`), and a check-up's tests not yet done are cancelled when the check-up is
cancelled, marked a no-show, or goes with the visit it was checked in on, and a stop's own when the stop is marked not
done (`HealthCheckupService`). Each change is queued in the outbox in that transaction (`ClinicalOrderRealtime`: type
`clinical.order.changed`, local lane, expires after 10 minutes) and sent once it commits: once per order however many of
its lines the save moves, never before the change can be read, never for a change rolled back, and not at all when
nothing on the order changed. A check-up's tests are placed with its booking, whether the desk books it or a company's
batch does (`HealthCheckupService`), and queued the same way (type `clinical.order.placed`, local lane, expires after 10
minutes): told once per order once the booking commits, and never for a booking refused or rolled back. A batch of up to
500 employees answers once it commits, without waiting on its pushes, which the outbox sends one after another.

## Number series

| Key | Format | Reset |
|---|---|---|
| `clinical-order` | `{FAC}OR{YY}{SEQ:7}` | yearly, per facility |
| `prescription` | `{FAC}RX{YY}{SEQ:7}` | yearly, per facility |
| `healthcheck-booking` | `{FAC}HC{YY}{SEQ:6}` | yearly, per facility |
| `healthcheck-batch` | `{FAC}HCB{YY}{SEQ:4}` | yearly, per facility |
| `mrd-request` | `{FAC}RR{YY}{SEQ:6}` | yearly, per facility |
| `birth-register` | `{FAC}BRN{YY}{SEQ:5}` | yearly, per facility |
| `death-register` | `{FAC}DTH{YY}{SEQ:5}` | yearly, per facility |
| `mlc-register` | `{FAC}MLC{YY}{SEQ:5}` | yearly, per facility |

Every number is taken in the transaction of the record that carries it, so a record refused or failing to save gives its
number back and the registers keep no gap: the birth, death and MLC registers (`RegisterTransaction`,
`ClinicalRegisterNumberTests`), an order (under its encounter's lock), a check-up booking, a record request. A corporate
batch goes back to a savepoint when one employee's booking is refused after taking its numbers, so the batch's other
bookings keep theirs and the refused one leaves none behind.

## Notification templates

Uses the platform template `prescription.shared` (WhatsApp) for OP prescriptions after signing (where the hospital
requires the doctor's DSC, once signed with it; once per prescription). The message names the prescription's PDF only
when the patient's mobile number is verified (`VerifiedNumbers`, ASVS V6.6.1); to any other number it goes without it.
No new templates.

Documents that messages can carry (`INotificationDocumentSource`, made when the message is sent):

| Kind | Document | Used by |
|---|---|---|
| `clinical.prescription` | The printed prescription's PDF, with the DSC signature as it checks out when the message goes out; none once the prescription is cancelled, nor while the DSC rules do not let it be issued (the message then goes without it, or is dropped on a template with a document header) | `prescription.shared`: WhatsApp sends it in the template's document header when the template is marked `whatsAppDocumentHeader` |
| `clinical.discharge-summary` | The signed (or amended) discharge summary's PDF; none for a draft | Nothing in this module queues a message with it yet |

## Seed data (`ClinicalSeeder`, Order 300, idempotent)

* 594 WHO ICD-10 (2019) codes across all 22 chapters with chapter/block, billable flag and clinical shorthand keywords.
* 96 ICD-10-PCS procedure codes (general surgery, obstetrics/gynaecology, orthopaedics, urology/nephrology, cardiology,
  GI, critical care, ENT/eye/dental, transfusion, imaging).
* 60 drug–drug interactions (36 Major, 22 Moderate, 2 Minor) and 48 maximum adult daily doses.
* 13 templates (GM ×4, PED ×2, ORTH ×2, OBG ×2, CARD ×2, ENT) and 5 order sets (fever, diabetes review, chest pain,
  pre-op, first ANC).
* Health packages, each also registered as a service item (category HealthCheckup): `HC-BASIC`, `HC-EXEC`,
  `HC-WOMEN`, `HC-SENIOR`, `HC-DIABETES`, `HC-CARDIAC`, built from LAB-CBC, LAB-FBS, LAB-PPBS, LAB-HBA1C, LAB-LIPID,
  LAB-LFT, LAB-KFT, LAB-TFT, LAB-URINE-RE, LAB-ESR, LAB-CRP, LAB-VITD, LAB-VITB12, LAB-PSA, LAB-ELECTROLYTES,
  RAD-XR-CHEST, RAD-USG-ABD, RAD-USG-PELVIS, RAD-MAMMO, CARD-ECG, CARD-ECHO, CARD-TMT and CONS-NEW. Codes not yet
  seeded by Diagnostics are skipped (logged) and added on a later start unless the hospital has edited the entry.

## Early warning scores (NEWS2, PEWS, MEWS)

Every set of vital signs is scored on the early warning chart for the patient as they were on the hospital day it was
taken (India time, never the UTC date: a set at 00:30 IST is on that day) (`EarlyWarning`, `Domain/EarlyWarning.cs`):

| Patient | Chart | Class |
|---|---|---|
| Pregnant, or within six weeks (42 days) after a delivery, whatever her age | the national maternity early warning score (MEWS), never NEWS2 | `Domain/Mews.cs` |
| Under 16 | a paediatric early warning score (PEWS) on the chart for the child's age band, only where the hospital has switched PEWS on (`clinical.pews.enabled`, below); otherwise no score | `Domain/Pews.cs` |
| Everyone else (an unknown date of birth too, as for the vital-sign flags) | NEWS2 | `Domain/News2.cs` |

`VitalsDto.earlyWarning` = `EarlyWarningScore{chart (News2 | Pews | Mews), name ("NEWS2" | "PEWS" | "MEWS"), band (NEWS2's
SpO₂ scale, PEWS's age band, MEWS's "pregnant" or "postnatal"), total, level (the chart's own words), call (None | Urgent
| Emergency: what HC360 escalates), isComplete, parts[{parameter, value, points}], missing[], concerns[], summary ("NEWS2
6", "PEWS 9 (high)", "MEWS 4 (low-medium)"), advice}`. It is null when none of the parameters the chart scores was taken
(only a weight, say), or for a child while PEWS is not switched on; `VitalsDto.earlyWarningNote` then says which ("None of
the PEWS parameters were taken", "PEWS is not switched on at this hospital (the chart awaits clinical sign-off)"), and the
observation chart shows it in place of a score. A set missing parameters is still scored (a missing parameter can only
add) and marked incomplete. `VitalsDto.news2` keeps the NEWS2 score of a set NEWS2 scored, and is null otherwise. Each
recorded set raises `VitalSignsRecorded` with its score (`EarlyWarning`; the NEWS2 fields when NEWS2 scored it), which
Inpatient turns into an early-warning escalation for a patient in a bed (inpatient.md, *Early-warning escalation*); a set
with no score raises none.

**Which chart, and when.** The chart follows the patient on the day the set was taken (age on that day) and the obstetric
stage then, which is kept with the set (`VitalSigns.obstetricStage`), so a set reads the same later as when it was
recorded and its escalation. HC360 holds a woman pregnant or recently delivered from what it records (`Obstetrics`,
`Services/ObstetricRecords.cs`), counting the hospital's calendar days:

* **postnatal** for six weeks after a delivery: a birth of the birth register recorded against her as the mother (at any
  of the hospital's facilities; not one entered in error), or the day she delivered recorded on her pregnancy flag
  (`deliveredOn`: delivered elsewhere, or before the birth register has it). A delivery wins over a pregnancy flag nobody
  took off; a set entered for a time before a delivery recorded since is in pregnancy;
* **pregnant** while a pregnancy flag is on her (`PatientAlert` of type Pregnancy, put on by a doctor or nurse with the
  expected delivery date as its end date), until six weeks after that date (overdue, or delivered and not yet recorded:
  the maternity chart either way). A pregnancy flag put on by the day of her latest recorded delivery (a birth of the
  register, or `deliveredOn`) was that pregnancy's, left on after it, and is ignored: from day 43 after the delivery she
  is back on NEWS2 whatever the flag says, and a new pregnancy takes a new flag. Registering a birth raises no event
  Clinical could act on, so the flag itself is not ended: this date rule alone keeps a stale flag from counting;
* **in a maternity stay** on that day (Inpatient's, through `IAdmissionDirectory.MaternityStayAsync`: a maternity
  admission, or a stay whose bed history has her in a maternity ward that day, whatever ward she is in now, at any
  facility, never a cancelled one): pregnant with no flag needed, or
  postnatal once she has delivered during the stay (a birth of the register, or `deliveredOn`).

A patient registered as male is never scored on MEWS: a pregnancy flag (or `deliveredOn`) is refused on his record (400
on `type`), and one already there, or a maternity admission, changes nothing. A pregnant girl under 16 is scored on MEWS.

**NEWS2** (Royal College of Physicians, *National Early Warning Score (NEWS) 2*, 2017): respiration rate, oxygen
saturation on scale 1 (or scale 2, for a patient in hypercapnic respiratory failure whose doctor prescribed a target of
88–92 %: 88–92 % scores 0, and above 92 % scores 1–3 only on oxygen), air or supplemental oxygen (2), systolic pressure,
pulse, consciousness on ACVPU (anything but Alert scores 3, new confusion included) and temperature. `News2Score{total,
anySingleParameterThree, response (Routine | Urgent | Emergency), isComplete, scale, parts, missing, summary}`: urgent at
5–6 or any single parameter scoring 3, emergency at 7 or more. Its level in the chart's words: low (0–4), low-medium (a
single 3), medium (5–6), high (7 or more). Unchanged for adults.

**PEWS: switched off until the paediatricians sign it off (`clinical.pews.enabled`).** PEWS follows the model of NHS
England's national PEWS: four age charts (0–11 months, 1–4 years, 5–12 years, 13 years and over, to the 16th birthday);
each parameter scores 0 (white), 1 (yellow), 2 (orange) or 4 (pink); the total gives the level: 0 none, 1–4 low, 5–8
medium, 9–12 high, 13 or more emergency, and a single parameter scoring 4 makes it high whatever the total. Medium and
high call for an urgent review (the nurse in charge, and the ward's doctor), emergency for the emergency response.

* *From the national charts* (NHS England, System-wide Paediatric Observations Tracking with the RCPCH and the RCN,
  *National PEWS observation and escalation charts*, November 2023): the age bands, the weights (0, 1, 2, 4), the levels
  and the SpO₂ rows: SpO₂ ≤91 % 4, 92–94 % 1, 95 % and over 0, at every age.
* *Provisional placeholders, NOT from the charts:* the respiration and heart-rate rows of every age band. They were set
  from paediatric normal ranges and checked against no published chart:

  | Age | Respiration /min: 4 · 2 · 1 · **0** · 1 · 2 · 4 (placeholder) | Heart rate /min: 4 · 2 · 1 · **0** · 1 · 2 · 4 (placeholder) |
  |---|---|---|
  | 0–11 months | ≤19 · 20–24 · 25–29 · **30–49** · 50–59 · 60–69 · ≥70 | ≤79 · 80–89 · 90–109 · **110–159** · 160–169 · 170–179 · ≥180 |
  | 1–4 years | ≤14 · 15–17 · 18–19 · **20–34** · 35–39 · 40–49 · ≥50 | ≤69 · 70–79 · 80–89 · **90–139** · 140–149 · 150–169 · ≥170 |
  | 5–12 years | ≤9 · 10–11 · 12–14 · **15–24** · 25–29 · 30–34 · ≥35 | ≤49 · 50–59 · 60–69 · **70–119** · 120–129 · 130–139 · ≥140 |
  | 13 years and over | ≤7 · 8–9 · 10–11 · **12–20** · 21–24 · 25–29 · ≥30 | ≤39 · 40–49 · 50–59 · **60–99** · 100–109 · 110–129 · ≥130 |

  They must be replaced by a transcription of the four NHS England 2023 inpatient charts, signed off by the hospital's
  paediatricians, before PEWS is used. Every band is kept in `Pews.cs` as data, so the transcription is a change to that
  file alone, with `PewsTests` (which lists every boundary) changed alongside.
* Also scored: respiratory distress (`respiratoryDistress`, recorded on the ward's observation form: none 0, mild 1,
  moderate 2, severe 4; the chart cannot be scored without it, and nothing else HC360 records stands for it); any
  supplemental oxygen 2; AVPU alert 0, new confusion or voice 2, pain or unresponsive 4.
* *Left for the transcription:* blood pressure and capillary refill time, which add nothing to the score here (blood
  pressure and temperature are recorded and flagged for age, `VitalSignsAssessor`; capillary refill time is not
  recorded), and the chart's high-flow and CPAP oxygen row (any supplemental oxygen scores 2 here).

The setting `clinical.pews.enabled` (`EarlyWarningSettings.PewsEnabled`; per facility, or for the whole hospital, through
the administration settings) is **off unless set to `true`**. While it is off, a child's vital signs get no PEWS and raise
no escalation, and the observation chart, the ward round, the bed board and the downtime sheet say why: "PEWS is not
switched on at this hospital (the chart awaits clinical sign-off)". Switch it on for a facility only once its
paediatricians have signed off the transcribed charts; then everything above applies. MEWS is not switched: its bands are
the development paper's.

**MEWS** (*Development of a national maternity early warning score: centile based score development and Delphi informed
escalation pathways*, BMJ Medicine 2024;3:e000748, doi:10.1136/bmjmed-2023-000748; the score NHS England adopted as the
national MEWS). Six vital signs each score 0, 1 or 2 by the centiles of healthy pregnancy, so the normal changes of
pregnancy (a faster pulse, a lower pressure) do not score:

| Vital sign | 2 | 1 | **0** | 1 | 2 |
|---|---|---|---|---|---|
| Respiration /min | ≤6 | 7–8 | **9–21** | 22–24 | ≥25 |
| SpO₂ % | ≤92 | 93–94 | **≥95** | | |
| Temperature °C | ≤34.8 | 34.9–35.5 | **35.6–37.2** | 37.3–37.5 | ≥37.6 |
| Pulse /min, pregnant | ≤62 | 63–70 | **71–112** | 113–121 | ≥122 |
| Pulse /min, postnatal (table 3) | ≤50 | 51–57 | **58–98** | 99–107 | ≥108 |
| Systolic mmHg | ≤93 | 94–100 | **101–135** | 136–144 | ≥145 |
| Diastolic mmHg | ≤56 | 57–61 | **62–88** | 89–96 | ≥97 |

The total (0–12) gives the level: 0–1 low, 2–4 low-medium, 5–7 medium, 8 or more high. Low-medium and medium call for an
urgent review (the midwife or nurse in charge and the obstetric doctor; a senior obstetric doctor at medium), high for the
emergency response (an obstetric emergency).

*Deviation from the paper's escalation pathway, kept for the obstetricians to sign off.* The paper's Delphi pathway sends
a score of 0 with an additional concern to the midwife, with hourly observations, and calls a doctor only from a total of
2; its additional concern is the staff's or the woman's own concern. HC360 deliberately escalates more cautiously: it
takes reduced consciousness (ACVPU other than alert) and supplemental oxygen as additional concerns (`concerns`; the
staff's or the woman's concern is escalated by hand) and raises the level one step for them, to low-medium at least, so a
woman scoring 0 who is not alert or needs oxygen raises an Urgent escalation to the consultant and the nurses in charge.
This stays until the obstetricians decide (`Mews.cs`, `MewsTests`).

**Clinical sign-off.** The bands and levels are kept as data in `Pews.cs` and `Mews.cs`, so the hospital's clinicians check
them, and correct them, in one place (their unit tests, `PewsTests` and `MewsTests`, list every boundary). Before use:

* the paediatricians sign off the transcription of the four NHS England 2023 PEWS charts that replaces the placeholder
  respiration and heart-rate rows, with how blood pressure, capillary refill time and the high-flow/CPAP row count; until
  then `clinical.pews.enabled` stays off;
* the obstetricians confirm MEWS's escalation actions against the national chart in use, and sign off (or reverse) the
  more cautious escalation at a total of 0 or 1 described above;
* kept as they are, for sign-off: newborns are scored on the PEWS 0–11 months chart (when PEWS is on), although a
  postnatal ward often uses a newborn chart; a pregnant girl under 16 is scored on MEWS (pregnancy wins over age); and a
  rise within HC360's Urgent level (PEWS medium to high, MEWS low-medium to medium) raises no second escalation, because
  one escalation is kept open per stay and level (inpatient.md, *Early-warning escalation*).

Not recorded, so not scored: capillary refill time, high-flow or CPAP as such, and the carer's, nurse's or midwife's
concern (on both charts a concern escalates by itself: the nurse escalates by hand).
