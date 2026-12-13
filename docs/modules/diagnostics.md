# Diagnostics module (`diagnostics`)

Laboratory information system with quality control, radiology / medical imaging with PACS, and cardiology diagnostics.
SRS **LIS-01..08**, **IMG-01..05**, **CAR-01..04**. Work is created from clinicians' orders (`ServiceOrderPlaced`) or at
the lab counter, charged through Billing (`IChargePoster`), and every released report raises
`DiagnosticReportReleased` for the EHR, the patient portal and patient notifications.

Project: `src/server/Modules/HyFib.HealthCare360.Modules.Diagnostics` (references Patients, and Clinical for the health
check-up report). Schema `diagnostics`.
Tests: `tests/Modules/HyFib.HealthCare360.Modules.Diagnostics.Tests` (about 550 unit tests: range/flag evaluation, delta
check, auto-validation (the analyser's flags, status and unit included), today's QC per analyser, Westgard rules, sample
state machine, unmatched analyser results, tube planning, payment gate, report release/amendment,
imaging and cardiology workflows, DICOM formatting, worklist entries, PACS study matching, the linking schedule, the
image rate limit, critical call register, seeded catalogue checks incl. LOINC check digits, EF model,
QR verification links, report id → study look-ups, and the printed documents: content, released-only rules, encoding of
hostile text, footers and file names), and the end-to-end `LabVerificationTests` in `tests/HyFib.HealthCare360.IntegrationTests`
(a critical value is not verified until the call to the clinician is documented, before or with the verification; while
today's QC of an assay is rejected its results are verified only with a pathologist's override, which is audited and bound
to that run, or once QC passes again; a result entered again after the sheet was read is not verified until the new
value has been seen, and nothing else in the request is; a verification naming two tubes verifies nothing unless it is a
bulk one; a bulk verification naming an abnormal result, or a value phoned and entered again as a normal one, verifies
nothing and says which, and one of normal results verifies them), and `LabAnalyserTests` (an analyser's results are auto-validated only on the QC
that analyser ran today and are held with the reasons when it flags them, reports them preliminary or in another unit;
results it sends without a sample id, for an unknown sample or with another value for a verified test are acknowledged
(a serial analyser's frame by frame over its lab agent's relay, the last frame once the results are kept) and kept for
the lab to assign or discard, and an identical resend changes nothing), and `DiagnosticsEmrOrderTests` (a scan, an ECG or
a test its department cancels cancels the doctor's order line, with the department's reason, and the doctor's open EMR is
told; the report of the order's other test leaves that line cancelled, a rejected sample leaves its test's line open, and
an order the doctor cancels keeps the doctor's reason).

## Permissions

| Permission | Purpose | Default roles |
|---|---|---|
| `lab.orders.read` | Lab orders, samples, results, reports, TAT, cumulative history | LabTechnician, Pathologist, Doctor, Nurse |
| `lab.orders.create` | Walk-in / outside-referral registration, cancel tests, retry charges | LabTechnician, FrontOffice |
| `lab.samples.collect` | Pending-collection list, collect, print labels | LabTechnician, Nurse |
| `lab.samples.receive` | Receive by barcode, reject, recollect, send out to reference labs | LabTechnician, Pathologist |
| `lab.results.enter` | Worklist, result entry, external reports; assigning or discarding unmatched analyser results | LabTechnician, Pathologist |
| `lab.results.verify` | Verify, release, amend, reopen; critical calls; QC lockout override | Pathologist |
| `lab.qc.manage` | QC lots, runs, reviews | LabTechnician, Pathologist |
| `lab.masters.manage` | Test master, ranges, analysers, reference labs | Pathologist, HospitalAdmin |
| `radiology.studies.read` | Imaging studies and released radiology reports | Doctor, Nurse, Radiographer, Radiologist |
| `radiology.worklist` | Schedule/perform studies, MWL, PACS linking; told about studies PACS holds under another patient | Radiographer, Radiologist |
| `radiology.reports.write` | Draft and submit radiology reports | Radiologist |
| `radiology.reports.verify` | Sign off, release, addenda; report templates | Radiologist |
| `radiology.images.view` | A study's images from PACS, in HC360 and in the PACS viewer | Doctor, Radiographer, Radiologist (not Nurse: nurses act on the report) |
| `radiology.form_f.record` | Record the woman's PCPNDT Form F details and declaration before an ultrasound in pregnancy | Radiographer, Radiologist |
| `radiology.form_f.sign` | Complete Form F with the result and the performing doctor's declaration (grant it to gynaecologists who scan) | Radiologist |
| `radiology.form_f.register` | The month's Form F register and its CSV for the Appropriate Authority | Radiologist, HospitalAdmin |
| `cardiology.studies.read` | Cardiology studies and released reports | Doctor, Nurse, CardiologyTechnician |
| `cardiology.studies.manage` | Perform ECG/Echo/TMT/Holter/ABPM, upload device output | CardiologyTechnician |
| `cardiology.reports.verify` | Report and sign off cardiology studies | Cardiologist (give cardiologists the Doctor role too; grant this to Doctor where physicians report ECGs) |
| `diagnostics.critical.alerts` | Receive in-app critical value / critical finding alerts | Doctor, Nurse |

`lab.orders.create`, `radiology.studies.read`, `cardiology.studies.read` and `diagnostics.critical.alerts` were added to
the specified set so read access, counter registration and critical alerts can be granted separately.

Report visibility: users without `lab.results.enter`/`lab.results.verify` (lab) or the department's own permissions
(radiology/cardiology) see **released** results only. Every patient-level read goes through `PatientAccessGuard`
(restricted/VIP records) and writes a PHI access audit entry.

## Endpoints

All lists take the standard `PageQuery` (`page`, `pageSize`, `search`, `sort`, `desc`) and return `PagedResult<T>`.
Worklists are ordered by urgency (STAT, urgent, routine) with an explicit rank, because enums are stored as text.

### Laboratory masters — `/api/v1/lab`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/tests?section&orderable&includeInactive` | orders.read, orders.create or masters.manage | → `PagedResult<LabTestListItem>` (code, name, section, specimen, container, resultType, unit, isPanel, isProvisional, price, preparation) |
| GET | `/tests/{id}` | same | → `LabTestDetail` (all master fields, `components`, `ranges`, version) |
| POST | `/tests` | `lab.masters.manage` | `SaveLabTestRequest` (code, name, section, specimenType, container, method, tatHours, loinc, loincName (the code's LOINC name, which ABDM health records give it; only with a code, at most 255 characters; a changed code sent with the old name is refused, 400 on `loincName`), serviceItemId, isOrderable, isPanel, resultType, unit, decimals, options, instrumentChannelCodes, qcGroup, deltaThresholdPercent, allowAutoValidation, preparation, drawSeparately, interpretation, defaultReferralLabId) → 201 `{ id }` |
| PUT | `/tests/{id}` | `lab.masters.manage` | `SaveLabTestRequest` (+`version`, `reason`) → 204; **202** with the approval request when `allowAutoValidation` goes off → on and the lab asks for a second pathologist (see *Second pathologist for the lab's safety settings*): the rest is saved, automatic verification stays off until another pathologist approves. A new test asked with it on is created with it off and asked for the same way. Where the lab asks for a second pathologist, a change of `resultType` between a number and an answer, text or culture is refused (400 on `resultType`) while the test has critical limits the new type is not read against (a number's critical low and high, or critical answers): it would stop the lab calling the doctor for them, so they are taken away under the ranges first, which another pathologist approves (DX-6) |
| PUT | `/tests/{id}/components` | `lab.masters.manage` | `SetComponentsRequest` (`ComponentEntry[]` testId/groupName, version) → 204; cycles are refused |
| PUT | `/tests/{id}/ranges` | `lab.masters.manage` | `SetRangesRequest` (`ReferenceRangeDto[]`: gender, ageFromDays, ageToDays, low, high, criticalLow, criticalHigh, text, normalValues, criticalValues; version; `reason`) → 204; **202** with the approval request (`lab.safety_limits`) when a critical limit is loosened for any patient and the lab asks for a second pathologist: nothing changes until another pathologist approves; 400 on `reason` without one |
| GET | `/instruments?includeInactive` | masters.manage or qc.manage | → `LabInstrumentDto[]` |
| POST · PUT | `/instruments` · `/instruments/{id}` | `lab.masters.manage` | `SaveLabInstrumentRequest` (code, name, manufacturer, model, section, protocol Hl7/Astm, isBidirectional, autoValidationEnabled, location, isActive, version, `reason`) → 201 / 204; codes are unique across facilities (409 `lab.instrument_code_exists`); **202** when `autoValidationEnabled` goes off → on and the analyser's facility asks for a second pathologist (as for a test) |
| GET | `/instruments/channels` | masters.manage or qc.manage | → `AnalyserChannelDto[]`: the channels the facility's analysers in use send that no active test maps now (see *Channels no test maps*), by analyser and channel code: first and last sent, times, last value and unit, `mapping` (how to write it in a test's channels, the analyser's own code first; null when it cannot be written) and `ignored` (reason, by whom, when) |
| POST | `/instruments/channels/{id}/ignore` | `lab.masters.manage` | `IgnoreAnalyserChannelRequest` (reason, 5 to 300 characters) → 204; 422 `lab.channel_mapped` (a test maps it now), 409 `lab.channel_ignored`; audited as `IgnoredAnalyserChannel.create` |
| DELETE | `/instruments/channels/{id}/ignore` | `lab.masters.manage` | → 204, the channel waits to be mapped again; 404 when it is not ignored; audited as `IgnoredAnalyserChannel.delete` |
| GET | `/referral-labs?includeInactive` | masters.manage, samples.receive or orders.read | → `ReferralLabDto[]` |
| POST · PUT | `/referral-labs` · `/referral-labs/{id}` | `lab.masters.manage` | `SaveReferralLabRequest` (code, name, contact, accreditationNumber, tatDays) → 201 / 204 |

### Lab orders — `/api/v1/lab`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/orders?from&to&status&priority&patientClass&patientId` | `lab.orders.read` | → `PagedResult<LabOrderListItem>` (accession, UHID, patient, class, source, priority, status, tests, reportStatus); sort keys `orderedAt`, `accessionNumber`, `priority`, `status`. A patient's list holds the orders of the records merged into the patient too, each with the UHID it was made under (*Merged patient records*) |
| GET | `/orders/{id}` | `lab.orders.read` | → `LabOrderDetail` (items `LabOrderItemDto` incl. chargeId/chargeError, packageBookingId, quantity; samples `LabSampleDto`) |
| POST | `/orders` | `lab.orders.create` | `CreateLabOrderRequest` (patientId, visitId?, testIds, priority, source WalkIn/OutsideReferral, orderingPractitionerId?, referringDoctorName, clinicalNotes) → 201 `LabOrderCreated` (id, accessionNumber, samples with barcodes, chargeWarnings) |
| POST | `/orders/{id}/charges/retry` | `lab.orders.create` | → `ChargeRetryOutcome` (posted, failures) |
| POST | `/orders/items/{itemId}/cancel` | `lab.orders.create` | `CancelLabItemRequest` (reason) → 204; 422 `lab.item_completed` / `lab.item_partly_verified` once results are verified. The line of a test a clinician ordered is cancelled too, with the reason (`ServiceOrderWithdrawn`; see *Events*) |
| GET | `/patients/{patientId}/history?labTestId` | `lab.orders.read` | → `PatientLabHistory[]` (cumulative verified results per analyte for trend charts), with those of the records merged into the patient (*Merged patient records*) |
| GET | `/tat?from&to&section` | `lab.orders.read` | → `LabTatReport` (order→release and receipt→verification median/P90, % within target TAT, rejection rate by reason) |
| GET | `/critical-calls?from&to&kind` | lab.orders.read, radiology.studies.read or cardiology.studies.read | → `PagedResult<CriticalCallDto>` (critical call register) |

### Samples — `/api/v1/lab`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/samples/pending-collection?section&priority&patientClass` | samples.collect or orders.read | → `PagedResult<PendingCollectionItem>` (barcode, container, tests, patient preparation, isRecollection) |
| POST | `/orders/{id}/collect` | `lab.samples.collect` | `CollectSamplesRequest` (sampleIds? — all pending when empty, ≤ 50; collectedAt ≤ now + 5 min; collectionSite; consents? [itemId, basis Patient/Representative/CourtOrder, givenBy, relation, reference]) → `SampleLabel[]` for barcode printing; 422 `lab.payment_pending` (OP/external, `data.tests` lists unpaid tests); 422 `lab.consent_required` (an HIV test without its consent, `data.tests` lists them with the tube each is in: see *Consent before an HIV test*) |
| GET | `/orders/{id}/labels?sampleId` | samples.collect or samples.receive | → `SampleLabel[]` (reprint) |
| GET | `/samples/by-barcode/{barcode}` | samples.receive, results.enter or orders.read | → `SampleLookup`; 422 `lab.tube_number_mistyped` (a number whose check digit does not match) or `lab.tube_number_before_check_digit` (the exact number of a tube made before check digits, after the grace period) |
| POST | `/samples/receive` | `lab.samples.receive` | `ReceiveSamplesRequest` (barcodes) → `ReceiveOutcome[]` (per barcode; one bad label never blocks the rack) |
| POST | `/samples/{id}/reject` | `lab.samples.receive` | `RejectSampleRequest` (reason, remarks — required for Other, recollect) → `SampleRejected` (recollection barcode) |
| POST | `/samples/{id}/recollect` | `lab.samples.receive` | → `SampleRejected` (new linked tube) |

**Consent before an HIV test.** The HIV and AIDS (Prevention and Control) Act 2017, s.5, lets no HIV test be
undertaken without the informed consent of the person tested or their representative, given after pre-test
counselling; of the exceptions in s.6, the one a hospital laboratory meets is a court's order. An HIV test's tube is
therefore not drawn until that is recorded on the test (`HivTestConsent`): the patient consented, a representative did
(named, with the relation), or a court ordered it (its number); the consent form's number is kept when there is one. A
test is an HIV test by its LOINC code (HIV antibody screens, the HIV-1 immunoblot and viral load) or by "HIV" as a word
of its code or name, and a panel is one when an analyte is, or a panel within it, as deep as the laboratory expands
panels. The consent is recorded once, at collection, and stands for a repeat sample; the order shows it on the test
(`consentBasis`, `consentRecordedAt`). The collect dialog asks for it when the server holds the tube back, unless the
collector leaves that tube out and draws the others. Blood donors are screened under the blood bank's own donor
consent.

**Tube labels (LIS-02/03).** After collection, and on reprint, the staff app prints one label per tube from
`SampleLabel`, without a dialog, on the workstation's label printer: name, age/sex, UHID, STAT or the accession
number, the sample barcode (Code 128), tube and bench, tests and collection time. On a ZPL or TSPL printer the server
writes the label (`lab-tubes`); otherwise the 50 × 25 mm label page prints. See [integrations.md](integrations.md#barcode-labels-int-bar).

### Results and verification — `/api/v1/lab`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/worklist?section&status&priority` | results.enter or results.verify | → `PagedResult<WorklistItem>` (STAT first, then tubes with unverified critical values; pending/entered/verified/critical counts) |
| GET | `/samples/{id}/results` | results.enter or results.verify | → `ResultSheet` (`ResultSheetLine`: value, flag, isCritical, referenceText, previous value, delta %, autoValidated, what the analyser said (instrumentCode, instrumentUnit, instrumentFlags, instrumentStatus, instrumentComment, and instrumentValue, its own word for an answer read as one of the test's), heldReasons (why it was not auto-validated), isCalculated and formula (a result HC360 calculated from others: see Calculated results), suggestedValue (a value the sheet fills in for a person to confirm: an arterial blood gas's FiO2, `21`; never stored until entered), susceptibilities, hasCriticalCall, told (what the doctor was last told of the result when it is not its value now: the call that corrects it is due, see *Critical values*), version) |
| POST | `/results` | `lab.results.enter` | `EnterResultsRequest` (`ResultEntry[]`: resultId, value, remarks, organism, colonyCount, susceptibilities) → `ResultSheetLine[]` (flags, reference text and delta computed server-side) |
| POST | `/results/verify` | `lab.results.verify` | `VerifyResultsRequest` (results `VerifiedResult[]`: resultId and the version of the line the screen showed, every one required; qcOverrideReason, criticalCall `CriticalCallDetails`, release, acknowledgedTubeNumberNoticeIds: the results whose tube-number notice the sheet showed; bulk: the worklist's "Verify normal results", which documents no call and acknowledges no notice) → `VerificationOutcome`; 400 for a result sent without its version; 409 `lab.result_changed` (a result changed since it was shown, before the request or while it ran, data.results: id, testName, sampleId; see *Verification signs off what was seen*); 422 `lab.verify_one_sample` (a verification other than a bulk one naming the results of several samples), `lab.bulk_not_normal` (a bulk verification naming a result that is not normal, data.results: id, testName, value, sampleId, reasons), `lab.qc_lockout` (data: locked assays), `lab.critical_call_required` (data.results: id, testName, value, flag, told; see *Critical values*) or `lab.tube_number_notice` (a result on a tube whose number may have been mistyped, not in acknowledgedTubeNumberNoticeIds; see *Tube numbers*). Each refusal verifies nothing |
| POST | `/results/{id}/reopen` | `lab.results.verify` | `ReopenResultRequest` (reason) → 204 (unreleased results only; released ones are amended) |
| POST | `/results/{id}/critical-calls` | results.verify or results.enter | `CriticalCallDetails` (informedPersonName, role, informedPractitionerId, method, informedAt, readBackConfirmed = true, notes) → 201; for a critical result, or one phoned before at another value (the call that corrects it); 422 `lab.not_critical` otherwise |

### Unmatched analyser results — `/api/v1/lab/unmatched-results`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?status&search` | results.enter or results.verify | → `PagedResult<UnmatchedResultDto>` (analyser, sample barcode as sent, the tube and patient when known, the result it was for, channel, value, the analyser's unit, flags, status and comment, resulted and received times, reason, detail, status, who resolved it and how), newest first; `status` Open (default), Assigned or Discarded; `search` is a sample barcode, an analyser code or a channel code |
| POST | `/{id}/assign` | `lab.results.enter` | `AssignUnmatchedResultRequest` (resultId) → 204; the value is entered on that result as an analyser's, never auto-validated nor verified in bulk, with why in its held reasons (`ResultSheetLine.assignedFromUnmatched`; see *Bulk verification verifies normal results only*); a tube-number notice the result held stays (DX-8). Why a person chose the test goes when a value is entered again; the doubt about the sample (the analyser named another patient, or was given a tube number that does not check) stays with the test whatever value it is given later, typed in, amended or sent by an analyser, which is then never auto-validated over it; 422 `lab.result_verified` (a pathologist reopens it first), `lab.unmatched_value_invalid`, `lab.unmatched_resolved`, `lab.unmatched_withdrawn` (the analyser's withdrawal of a verified result, which is only discarded), or the result entry refusals (`lab.item_cancelled`, `lab.result_released`, `lab.sample_not_in_lab`); audited `lab.unmatched.assigned` |
| POST | `/{id}/discard` | `lab.results.enter` | `DiscardUnmatchedResultRequest` (reason, 5 to 300 characters) → 204; 422 `lab.unmatched_resolved`; audited `lab.unmatched.discarded` |

### Reports — `/api/v1/lab/reports`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?status&from&to` | `lab.orders.read` | → `PagedResult<LabReportListItem>` |
| GET | `/{id}` | `lab.orders.read` | → `LabReportView` (letterhead, patient, sections → tests → result lines, signatories, amendment history, auto-validation note, QR `verificationCode` + `verificationPath` + `verificationUrl`) |
| GET | `/{id}/document` | `lab.orders.read` | → `PrintableDocumentDto` (title, fileName, pageSize `A4`, landscape, html): the A4 report for the staff app to print. Same released-only rule and guard as `/{id}`; audit "Printed lab report …" |
| GET | `/{id}/pdf` | `lab.orders.read` | → the same report as `application/pdf` (`lab-report-<number>.pdf`); 503 `pdf.unavailable` when the server can't make PDFs. Audit "Downloaded lab report … as a PDF" |
| POST | `/{id}/release` | `lab.results.verify` | → `ReleaseOutcome` (releasedItemIds, isPartial, verificationCode); a released HIV result outside its normal answers puts the patient's record in the HIV category (R-4): an HIV test's result, or one reported under an HIV panel (a band of an HIV confirmation), not another test beside an HIV test in a panel |
| POST | `/{id}/amend` | `lab.results.verify` | `AmendReportRequest` (reason, `AmendmentChange[]` resultId/value/remarks, criticalCall) → 204; revision + 1, old → new values recorded and re-announced; the released results HC360 calculated from a corrected one are calculated again in the same amendment (422 `lab.calculated_result` when one cannot be: correct it too); an HIV result corrected to reactive puts the record in the HIV category, and one corrected to non-reactive leaves it there. Where the facility sets `lab.separateVerifier`: 202 `ApprovalRequestDto` (kind `diagnostics.lab_amendment`), every check made and nothing changed; another pathologist makes it by approving, on the report as it was asked for (`approval.stale` otherwise). `LabReportView.amendmentWaitingSince` says one waits, and each `LabAmendmentView.requestedBy` names who asked |

### Quality control — `/api/v1/lab/qc`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/lots?includeInactive&labTestId` | qc.manage or results.verify | → `QcLotDto[]` |
| POST · PUT | `/lots` · `/lots/{id}` | `lab.qc.manage` | `SaveQcLotRequest` (labTestId, material, level, lotNumber, expiryDate, targetMean, targetSd, unit, instrumentCode) → 201 / 204; targets are frozen once runs exist |
| GET | `/lots/{id}/levey-jennings?from&to` | qc.manage or results.verify | → `LeveyJenningsChart` (mean, SD, ±1/2/3 SD limit lines, points with z-score, outcome, violations) |
| GET | `/runs?labTestId&lotId&outcome&from&to` | qc.manage or results.verify | → `PagedResult<QcRunDto>` |
| POST | `/runs` | `lab.qc.manage` | `RecordQcRunRequest` (lotId, value, runAt) → 201 `QcRunDto` (Westgard outcome and violations) |
| POST | `/runs/{id}/review` | `lab.qc.manage` | `ReviewQcRunRequest` (note, correctiveAction — required for a rejected run) → `QcRunDto` |
| GET | `/status` | qc.manage, results.verify or results.enter | → `QcStatusRow[]` (today's latest run per lot, locked, overridden) |
| POST | `/overrides` | `lab.results.verify` | `QcOverrideRequest` (labTestId, reason) → `{ overrides }` (audited); **202** with the approval request (`lab.qc_override`) where the lab asks for a second pathologist: the assay stays locked until another holder of `lab.results.verify` approves it, over the same rejected runs (`approval.stale` after a newer run) |

### External quality assessment — `/api/v1/lab/eqas`
Proficiency testing for NABL 112 and ISO 15189 7.3.7.3. Every change is audited (`lab.eqas.*`).

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/schemes?includeInactive` | qc.manage or results.verify | → `EqasSchemeDto[]` (name, provider, participantCode, roundsPerYear) |
| POST · PUT | `/schemes` · `/schemes/{id}` | `lab.qc.manage` | `SaveEqasSchemeRequest` → 201 / 204; names are unique (409 `eqas.scheme_exists`) |
| GET | `/rounds?schemeId&labTestId&performance&overdue&needsCapa&from&to` | qc.manage or results.verify | → `PagedResult<EqasRoundDto>` (the register: round, due date, reported value, assigned value and SD, peer group, z-score, performance, overdue, needsCapa, CAPA number and its status now, acceptance) |
| GET | `/summary` | qc.manage or results.verify | → `EqasSummary` (overdue, due within a week, unacceptable without CAPA, last 12 months by performance, up to 10 rounds needing attention) for the lab dashboard |
| POST | `/rounds` | `lab.qc.manage` | `ScheduleEqasRoundRequest` (schemeId, labTestId — a numeric analyte, roundCode, dueDate, sampleReceivedOn) → 201 id; one round code per scheme and analyte (409 `eqas.round_exists`) |
| PUT | `/rounds/{id}/result` | `lab.qc.manage` | `ReportEqasResultRequest` (value, reportedOn, version) → `EqasRoundDto`; not after the evaluation (`eqas.evaluated`) |
| PUT | `/rounds/{id}/evaluation` | `lab.qc.manage` | `EvaluateEqasRoundRequest` (assignedValue, assignedSd > 0, peerGroup, evaluatedOn, version) → `EqasRoundDto` with z = (x − X) / σpt to two decimals and its band |
| PUT | `/rounds/{id}/capa` | `lab.qc.manage` | `LinkEqasCapaRequest` (capaId, version) → `EqasRoundDto`; the action must be in the facility's CAPA register (Quality module, `ICapaRegister`); 422 `eqas.no_capa_register` without the Quality module |
| POST | `/rounds/{id}/accept` | `lab.results.verify` | `AcceptEqasRoundRequest` (note — required unless acceptable, version) → `EqasRoundDto`; an unacceptable round only once its CAPA is linked (`eqas.capa_required`) |

### Outsourcing — `/api/v1/lab/outsourcing`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?pendingOnly&referralLabId` | orders.read or samples.receive | → `PagedResult<OutsourcedItem>` (dueAt from the reference lab TAT, isOverdue) |
| POST | `/items/{itemId}/send` | `lab.samples.receive` | `SendOutRequest` (referralLabId, dispatchReference) → 204 |
| POST | `/items/{itemId}/receive` | `lab.results.enter` | `ReceiveExternalReportRequest` (externalReference, reportFileId — uploaded via `/api/v1/files`, same patient) → 204 |

### Radiology studies — `/api/v1/radiology`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/studies?from&to&status&modality&patientId` | studies.read, worklist or reports.write | → `PagedResult<ImagingStudyListItem>`; a patient's list holds the studies of the records merged into the patient too (*Merged patient records*) |
| GET | `/studies/{id}` | same | → `ImagingStudyDetail` (milestones, contrast, dose, StudyInstanceUID, PACS link, repeats, packageBookingId, quantity) |
| POST | `/studies/{id}/schedule` | `radiology.worklist` | `ScheduleStudyRequest` (scheduledAt, room, stationAeTitle) → `ImagingStudyDetail`. This and every other change of a study below (arrive, start, acquire, repeats, cancel, reconcile) answers with the study's detail, so it is made only for a user who may open the patient's record, as the study's page opens (`PatientAccessGuard.EnsureCanOpenAsync`; 403 `patient.restricted` for a restricted record without break-the-glass) |
| POST | `/studies/{id}/arrive` · `/start` | `radiology.worklist` | → `ImagingStudyDetail` |
| POST | `/studies/{id}/acquire` | `radiology.worklist` | `AcquireStudyRequest` (contrastUsed, contrastAgent — required with contrast, volume, doseNote, notes) → `ImagingStudyDetail` |
| POST | `/studies/{id}/repeats` | `radiology.worklist` | `RecordRepeatRequest` (reason, note) → `ImagingStudyDetail` |
| POST | `/studies/{id}/cancel` | `radiology.worklist` | `CancelStudyRequest` (reason) → `ImagingStudyDetail`; refused once reported, and an ultrasound in pregnancy once its scan has begun (422 `form_f.scan_performed`, audited at Warning `form_f.cancel_refused`; see PCPNDT Form F). The study's order line is cancelled too, with the reason (`ServiceOrderWithdrawn`; see *Events*) |
| POST | `/studies/{id}/reconcile` | `radiology.worklist` | → `ImagingStudyDetail`. Links the study with PACS by accession number (or study UID); refused with the fail-closed codes under Workflow rules |
| POST | `/pacs/reconcile` | `radiology.worklist` | → `PacsReconciliationSummary` (the facility's recent unlinked studies, finished scans first, batches of 50) |
| GET | `/studies/{id}/viewer` | `radiology.images.view` | → `ViewerLink`. Before linking, the same PACS patient check as linking. 422 `pacs.not_configured`, `pacs.viewer_not_configured`, `pacs.accession_too_long`, or a linking code. Guard; audit "Opened images of …" |
| GET | `/studies/{id}/images` | `radiology.images.view` | → `StudyImagesDto` (the series PACS lists for the study's UID). 422 `pacs.not_linked` until linked. Guard; audit "Viewed the images of …" every time |
| GET | `/studies/{id}/images/series/{seriesUid}` | `radiology.images.view` | → `ImageSeriesDetail` (the series' objects in instance-number order, with frame counts, up to 2000) |
| GET | `/studies/{id}/images/series/{seriesUid}/thumbnail` | `radiology.images.view`, rate limit `radiology-images` | → JPEG or PNG at 160 px: the PACS's series thumbnail, or the middle image rendered small |
| GET | `/studies/{id}/images/series/{seriesUid}/instances/{instanceUid}/rendered?frame&size` | `radiology.images.view`, rate limit `radiology-images` | → JPEG or PNG; `size` 64–2048 (default 1024), `frame` 1–10000 for multi-frame objects |
| GET · POST | `/studies/{id}/ai-findings` | GET: reports.write/verify · POST: `radiology.worklist` | `SubmitAiFindingRequest` (engine, version, finding, confidence, isUrgent) → `AiFindingDto`. The GET opens only for a user who may open the patient's record, as the study does (403 `patient.restricted`), and audits "Viewed the AI findings of imaging study …". The POST is the AI engine's, for every study it reads, a restricted record's too: its account needs no restricted-read, so a VIP's study keeps its triage (the urgent alert and the worklist's priority), and the answer is only the finding it posted |
| POST | `/ai-findings/{findingId}/review` | reports.write or reports.verify | `ReviewAiFindingRequest` (acknowledge, note) → `AiFindingDto`; only for a user who may open the record of the finding's study |
| GET | `/worklist/mwl?date&station&modality` | `radiology.worklist` | → `ModalityWorklistCheckItem[]`: the signed-in facility's worklist for one day as the DICOM worklist server offers it (PN names, `yyyyMMdd`/`HHmmss`, sex M/F/O, XR sent as CR, 2.25 UIDs), with each patient's age, for checking what a modality should see. A restricted patient the user may not open reads "Restricted patient" here, without the date of birth (`isRestricted`); the modality itself gets both, for the images. Audited as a work list |
| GET | `/reporting-worklist?modality` | reports.write or reports.verify | → `PagedResult<ImagingStudyListItem>` (urgent AI findings, then STAT, then oldest acquisition) |
| GET | `/reports/{reportId}` | studies.read, worklist or reports.write (same as `/studies`) | → `ReportStudyRef` (studyId, reportId, status). Opens a report from the doctor's worklist (`WorklistResult.reportId`) or the patient's chart (a timeline result's `id`, a completed order line's `resultReference`) by its study; 404 when the report or its study is not visible in the facility. Ids only, so no PHI audit (opening the study audits) |
| GET | `/tat?from&to&modality` | studies.read or reports.verify | → `RadiologyTatReport` (order→acquisition→report median/P90 per modality, repeat rate and reasons) |

### Radiology reports — `/api/v1/radiology`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/studies/{id}/report` | studies.read, reports.write or reports.verify | → `RadiologyReportDto` (findings, impression, critical flag, status, addenda) |
| GET | `/studies/{id}/report/print` | same | → `RadiologyReportView` (letterhead, signatories, QR `verificationCode` + `verificationPath` + `verificationUrl`) |
| GET | `/studies/{id}/report/document` | same | → `PrintableDocumentDto`: the A4 report for the staff app to print. Released report only for users without reports.write/verify; guard; audit "Printed radiology report …" |
| GET | `/studies/{id}/report/pdf` | same | → the same report as `application/pdf` (`radiology-report-<accession>.pdf`); 503 `pdf.unavailable`. Audit "Downloaded radiology report … as a PDF" |
| PUT | `/studies/{id}/report` | `radiology.reports.write` | `SaveRadiologyReportRequest` (templateId, technique, clinicalHistory, comparison, findings, impression, isCriticalFinding, criticalFindingNote, version) → `RadiologyReportDto` |
| POST | `/studies/{id}/report/submit` | `radiology.reports.write` | → `RadiologyReportDto` |
| POST | `/studies/{id}/report/verify` | `radiology.reports.verify` | `SignReportRequest` (criticalCall — required for a critical finding, release = true) → `RadiologyReportDto`; 422 `radiology.critical_call_required` |
| POST | `/studies/{id}/report/release` | `radiology.reports.verify` | → `RadiologyReportDto` |
| POST | `/studies/{id}/report/addenda` | `radiology.reports.verify` | `AddAddendumRequest` (text, reason, isCriticalFinding, criticalCall) → `RadiologyReportDto` |
| GET | `/templates?modality&bodyPart&includeInactive` | reports.write or reports.verify | → `ReportTemplateDto[]` (matching body part first) |
| POST · PUT | `/templates` · `/templates/{id}` | `radiology.reports.verify` | `SaveReportTemplateRequest` → 201 / 204 |
| GET | `/procedures?modality&includeInactive` | studies.read, worklist or reports.verify | → `ImagingProcedureDto[]` |
| POST · PUT | `/procedures` · `/procedures/{id}` | reports.verify or `masters.manage` | `SaveImagingProcedureRequest` (code, modality, bodyPart, serviceItemId, durationMinutes, requiresContrast, patientPreparation, requiresFormF — kept only for an ultrasound) → 201 / 204 |

The report's changes (save, submit, verify, release, addenda) answer with the report, so they are made only for a user who
may open the patient's record, as the report opens (403 `patient.restricted` for a restricted record without
break-the-glass). A cancelled study's report goes no further (DX-4): submitting, signing, releasing it or adding to it is
refused (422 `imaging.cancelled`), so a draft written before the clinician cancelled the order and sent on from a screen
opened before is never released to the record and the portal, or sent to the patient. The draft itself was never
editable once the study was cancelled (422 `imaging.not_reportable`).

### PCPNDT Form F — `/api/v1/radiology`

Every ultrasound in pregnancy needs Form F (PCPNDT Act s.29; Rules 9 and 10). A procedure marked `requiresFormF` (the
seeded `RAD-USG-OBS` and `RAD-USG-ANOMALY`) passes the flag to each study ordered from it. Such a study is not started or
acquired until the woman's details and her declaration are recorded (422 `form_f.required`), and its report is not signed
until the form is completed (422 `form_f.incomplete`). A completed form cannot change (422 `form_f.completed`). A form is
recorded only once the facility's `pcpndt.registrationNumber` is set (422 `form_f.not_registered`), and only for an
ultrasound of a woman. The form's number is taken in the same transaction as the form is first saved, so the register
the Appropriate Authority inspects has no gap: a declaration whose save fails gives its number back (T4).

Cancelling the study closes a declared form as cancelled, only before the scan (maker-checker, slice 9). Once the study
is started, acquired or found in PACS (`ImagingStudy.PregnancyScanPerformed`), cancelling it is refused (422
`form_f.scan_performed`) and the form is completed with the result; the clinician withdrawing the order then leaves the
study and its form as they are and tells the radiologists (`radiology.reports.verify`). Each refusal is audited at
Warning (`form_f.cancel_refused`), with the reason given. A completed form is never corrected in HC360.

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/studies/{id}/form-f` | form_f.record, .sign or .register | → `StudyFormF { form: FormFDto \| null }`; guard; audit "Viewed PCPNDT Form F …" |
| PUT | `/studies/{id}/form-f` | form_f.record or .sign | `SaveFormFDeclarationRequest` (age, husband or father, address, phone, living sons and daughters, LMP or weeks, referral and referring doctor, indications, womanDeclared = true, version: null on the first save) → `FormFDto` |
| POST | `/studies/{id}/form-f/complete` | `radiology.form_f.sign` | `CompleteFormFRequest` (result, conveyedTo, conveyedOn, mtpIndicated, mtpIndication, doctorDeclared = true, version) → `FormFDto`; only once the study is acquired; the signer is recorded as the performing doctor |
| GET | `/studies/{id}/form-f/document` · `/pdf` | as GET | → the printable Form F (Sections A, B and D) / its PDF; audited |
| GET | `/form-f/register?year&month` | `radiology.form_f.register` | → `FormFRegister` (completed forms by date of the ultrasound, and the month's forms not yet completed). Statutory, so every woman is named in full, whatever her record; each view is audited (`radiology.form_f.register.viewed`, with the women shown) |
| GET | `/form-f/register/export?year&month` | `radiology.form_f.register` | → CSV for the Appropriate Authority, complete like the register; audited as a PHI export (`radiology.form_f.exported`) |

### Cardiology — `/api/v1/cardiology`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/studies?from&to&status&studyType&patientId` | studies.read, studies.manage or reports.verify | → `PagedResult<CardiologyStudyListItem>`; a patient's list holds the studies of the records merged into the patient too (*Merged patient records*) |
| GET | `/studies/{id}` | same | → `CardiologyStudyDetail` (device files, each with `pacs` {status, message, sentAt} once sent to the PACS; report, packageBookingId, quantity) |
| POST | `/studies/{id}/schedule` · `/start` | `cardiology.studies.manage` | `ScheduleCardiologyRequest` / `StartCardiologyRequest` (deviceName) → `CardiologyStudyDetail` |
| POST | `/studies/{id}/files` | `cardiology.studies.manage` | `AttachDeviceFilesRequest` (fileIds uploaded via `/api/v1/files`; must belong to this patient) → `CardiologyStudyDetail`. Device output may be a PDF, images, DICOM or SCP-ECG (stored as `application/x-scp-ecg`, `.scp`); the staff app shows PDFs and images and offers the others for saving, to open in an ECG or DICOM viewer |
| POST | `/studies/{id}/pacs` | `cardiology.studies.manage` | → `CardiologyStudyDetail`: sends the DICOM device files the PACS set up now does not hold yet (STOW-RS; see *Cardiology to the PACS* below). 422 `cardiology.no_dicom_files`, `cardiology.in_pacs` (every DICOM file is in the PACS), `cardiology.cancelled`, `pacs.unavailable` (the integration is off or not set up; nothing sent). Guard; audit `cardiology.pacs.sent` |
| GET | `/studies/{id}/viewer` | studies.read, studies.manage or reports.verify | → `ViewerLink` (url, studyInstanceUid) once the PACS set up now holds one of the study's files; 422 `cardiology.not_in_pacs`, `pacs.viewer_not_configured`, `pacs.accession_too_long`. Guard; audit "Opened images of {accession}" |
| POST | `/studies/{id}/complete` | `cardiology.studies.manage` | `CompleteCardiologyRequest` (notes) → `CardiologyStudyDetail`; 422 `cardiology.no_tracing` without device output |
| POST | `/studies/{id}/cancel` | `cardiology.studies.manage` | `CancelCardiologyRequest` (reason) → `CardiologyStudyDetail`. The study's order line is cancelled too, with the reason (`ServiceOrderWithdrawn`; see *Events*). This and every other change of a study and its report (schedule, start, files, complete, report save, submit, verify, release) answers with the study's detail and its report, so it is made only for a user who may open the patient's record, as the study's page opens (403 `patient.restricted` for a restricted record without break-the-glass). A cancelled study's report is not submitted, signed or released (422 `cardiology.cancelled`, DX-4) |
| PUT | `/studies/{id}/report` | studies.manage or reports.verify | `SaveCardiologyReportRequest` (ecg: rate/rhythm/PR/QRS/QT/QTc/axis/ST-T/interpretation; echo: LVEF/chambers/valves/RWMA/diastolic function/pericardium/conclusion; tmt: protocol/duration/METs/max HR/%target/BP response/result; holter; abpm; conclusion; recommendations; isCriticalFinding) → `CardiologyStudyDetail` |
| POST | `/studies/{id}/report/submit` | studies.manage or reports.verify | → `CardiologyStudyDetail` |
| POST | `/studies/{id}/report/verify` | `cardiology.reports.verify` | `SignCardiologyReportRequest` (criticalCall, release = true) → `CardiologyStudyDetail`; 422 `cardiology.critical_call_required` |
| POST | `/studies/{id}/report/release` | `cardiology.reports.verify` | → `CardiologyStudyDetail` |
| GET | `/studies/{id}/report/print` | studies.read, studies.manage or reports.verify | → `CardiologyReportView` (only the measurements of the study type; QR `verificationCode` + `verificationPath` + `verificationUrl`) |
| GET | `/studies/{id}/report/document` | same | → `PrintableDocumentDto`: the A4 report for the staff app to print. Released report only for users without studies.manage/reports.verify; guard; audit "Printed cardiology report …" |
| GET | `/studies/{id}/report/pdf` | same | → the same report as `application/pdf` (`cardiology-report-<accession>.pdf`); 503 `pdf.unavailable`. Audit "Downloaded cardiology report … as a PDF" |
| GET | `/reporting-worklist?studyType` | `cardiology.reports.verify` | → `PagedResult<CardiologyStudyListItem>` |
| GET | `/reports/{reportId}` | studies.read, studies.manage or reports.verify (same as `/studies`) | → `ReportStudyRef` (studyId, reportId, status). Opens a report from the doctor's worklist or the patient's chart by its study; 404 when the report or its study is not visible in the facility. Ids only, so no PHI audit |

### Patient portal — `/api/v1/portal/reports` (permission `portal.access`, `PortalPatientScope`, PHI audit)
| Method | Path | Response |
|---|---|---|
| GET | `/?patientId` | `PortalReportItem[]` (lab, radiology and cardiology reports released to the patient or their linked family members) |
| GET | `/lab/{id}` · `/radiology/{id}` · `/cardiology/{id}` | `LabReportView` (released tests only) · `RadiologyReportView` · `CardiologyReportView` |
| GET | `/lab/{id}/pdf` · `/radiology/{id}/pdf` · `/cardiology/{id}/pdf` | The released report as `application/pdf`, the same document the hospital prints and sends; 404 until released; 503 `pdf.unavailable`. Audit "Downloaded … report … as a PDF (patient portal)" |

The lab id is the lab report's; the radiology and cardiology ids are the study's (as in `PortalReportItem.id`). The
reports of a record merged into a patient the account sees are listed and opened as that patient's (*Merged patient
records*): `PortalReportItem.patientId` and the view's `patient.id` are the patient's, while the report keeps the UHID and
name it was issued under; the PHI audit names the record each report is kept under.

### Health check-up report — `/api/v1/health-checkups/bookings` (mapped by this module)
Bookings belong to Clinical, which serves the report's data at `GET /bookings/{id}/report`. The document is made here
because it includes the diagnostics results. Same permissions as Clinical's `/report`, the chart's guard and a PHI
access audit entry; the results are read after the guard. The report carries every released result of the package, an
HIV test's among them, so it opens as the chart does (DX-3): a restricted (VIP) record, or one in a sensitive category the
user holds no permission of, is refused without break-the-glass (403 `patient.restricted`, in words that name no category:
`PatientAccessGuard.EnsureCanOpenDocumentsAsync`), so the desk, which books check-ups, does not print such a report.

| Method | Path | Permission | Response |
|---|---|---|---|
| GET | `/{id}/report/document` | `healthcheck.manage` or `clinical.emr.read` | `PrintableDocumentDto`: the full check-up report for the staff app to print. Audit "Printed health check-up report …" with the booking number |
| GET | `/{id}/report/pdf` | same | The same report as `application/pdf` (`health-checkup-report-<booking no.>.pdf`); 503 `pdf.unavailable`. Audit "Downloaded health check-up report … as a PDF" |

### Public QR verification (anonymous, rate limit policy `public`)
`GET /api/v1/lab/reports/verify/{code}`, `/api/v1/radiology/reports/verify/{code}`, `/api/v1/cardiology/reports/verify/{code}`
→ `ReportAuthenticity` (valid, report number, facility, patient initials, released at, test names, revision). No result
values are revealed. Codes are 20 symbols from a 32-symbol alphabet without 0/O/1/I (100 bits); malformed codes are
refused before the database is queried.

**QR links on printed reports.** `LabReportView`, `RadiologyReportView` and `CardiologyReportView` carry
`verificationPath` (the server-relative API above, which resolves only on the hospital LAN; kept for compatibility) and
`verificationUrl`, the absolute page to print as the QR code: `{portal.baseUrl}/portal/verify/{lab|radiology|cardiology}/{code}`,
the patient portal's public verification page, which calls the API. `verificationUrl` is null until the report has a
code (release) or while `portal.baseUrl` is not configured. `portal.baseUrl` is the hospital's public https address
(for example `https://care.nanahospitals.in`); patient links are `{base}/portal/...`.

## Documents

The reports a patient receives are laid out on the server, one HTML template each (`Documents/`, ADR-012). The staff
app prints that HTML (`GET …/document`), and the server turns the same HTML into the PDF that is downloaded
(`GET …/pdf`) or sent with the "report ready" message. So the printed copy, the download and the copy sent to the
patient are the same. When the server can't make PDFs, the `/pdf` endpoints answer 503 with code `pdf.unavailable` and
printing still works.

The lab, radiology and cardiology reports share one A4 frame (`ReportDocumentFrame`): the letterhead with the facility
logo, the report's title, a red banner on a copy that is not final, the patient block, the report itself, notes, the
signatories with their qualification, registration number and signature image, the QR code that proves the report is
genuine (the code alone while `portal.baseUrl` is not set) and the end line. Every page has a footer with the patient,
UHID and report number, and "Page X of Y". Values are encoded, so text typed into a report can never become markup.
The frame follows the **Reports** print template (Hospital setup › Print templates): pre-printed stationery, the logo,
and a closing note at the end (see `docs/modules/print-templates.md`).

The frame, the report titles, the patient block, the lab table's headings, notes and banners, and the radiology and
cardiology section headings are in the language the report is made in (PP-06): English for staff, the patient's on the
portal and in the "report ready" message (print-templates.md, *The patient's language*). Test and section names,
values, units, reference intervals, flag codes, the modality and the cardiology measurements stay as written.

**High and low arrows** (Nana Hospitals, L7: "Reports view in High, Low in arrow mark"). On the lab report (and the lab
results of the health check-up report), a high flag reads `↑ H` or `↑ HH` and a low one `↓ L` or `↓ LL`, in the Flag
column. The letter stays, with its words in the flag's tooltip and in the report's language, so the meaning never rests
on the arrow (and screen readers skip the arrow, `aria-hidden`). The staff app's flags show the same (`FlagChip`, the
result sheet, the report preview and the amendment dialog). The arrows print in a font the document carries: Inter's
two arrows, cut down to them (`DocumentFonts.Arrows`, "HC360 Arrows", SIL OFL 1.1), embedded in every document that has
one, so they render whatever fonts the server or the reader's computer has.

| Document | Made from | File name | What it prints |
|---|---|---|---|
| Lab report | `LabReportView` | `lab-report-<accession>` | Tests by section with value, flag, unit and reference interval; cultures with organism and antibiogram; interpretations, amendments; notes for partial, auto-verified and amended reports. Banner "Preliminary copy for the laboratory: not released" on an unreleased copy. A high result's flag has an up arrow before its letter and a low one's a down arrow (`↑ H`, `↑ HH`, `↓ L`, `↓ LL`; none beside `A` or `C`) |
| Radiology report | `RadiologyReportView` | `radiology-report-<accession>` | Study, modality and body part; clinical history, technique, comparison, findings and impression (empty sections left out); the critical finding note; signed addenda. Note: the report is a professional opinion. Banner "Signed, not yet released" or "Draft: not signed by the radiologist" |
| Cardiology report | `CardiologyReportView` | `cardiology-report-<accession>` | Titled "ECG report", "Echo report", "TMT report", "Holter report" or "ABPM report" ("Cardiology report" for other tests). The measurements of the study type with units (unrecorded ones left out), conclusion and recommendations, the critical finding note. Device recordings are not printed; a note says how many are stored with the report. Banner "Signed, not yet released" or "Draft: not signed by the cardiologist" |
| Health check-up report | Clinical's `CheckupReport` and the booking's diagnostics results | `health-checkup-report-<booking no.>` | Patient, booking, package (and company), check-up date and completion; the doctor's summary and recommendations; the package's investigations with their status; the stations of the day with their notes. Then every released lab, radiology and cardiology result of the booking (work items with its `PackageBookingId`), printed exactly as in its own report under its report number and release time; then "Results pending" with the investigations not yet released; then the signatories of those results and the reviewing doctor (or a space for one), and the end line. Until the check-up is completed, a banner gives its status, for example "In progress — not final" |

Released-only rules: on the staff copies, users without the department's entry or verification permissions get
released content only, as on the report endpoints, and a value that is not verified is never printed on a released lab
copy. Portal downloads and the copies sent with messages are released reports only. The health check-up report prints
released results only, whoever asks: a test or report that is not released is listed under "Results pending" by name,
never with a value, and cancelled work is left out. Its results are read in the user's facility, like every
diagnostics screen.

## Work lists and restricted patients (EHR-07)

The department's lists show a patient whose chart the user may not open as the bed board, the doctor's worklist, the
ward round and the OPD queue show them (`WorkListPrivacy`, from `PatientAccessGuard.WithheldChartsAsync`): the lab
worklist and its critical-results card, the tubes to draw, the order (accession) list, the report list, the tests sent
out, the unmatched analyser results, a tube found by its barcode at the receiving desk, the critical call register, the
radiology and cardiology study lists and reporting worklists, and the modality worklist's JSON.

* A restricted (VIP) record reads "Restricted patient" (`isRestricted`). The UHID, the age and sex, the accession and
  tube numbers and the test or study stay, so the bench still matches the sample and the patient by UHID and barcode.
  Its clinical free text goes (a critical call's finding reads "Restricted record", and its notes go), and so does what
  would name the patient another way: a patient mismatch's detail among the unmatched results loses the sample's
  patient's name and UHID (what the analyser sent, and whom it named, stay for the lab to judge the mismatch), and the
  modality worklist's JSON loses the date of birth (the age shows, as on the lists).
* A record in a sensitive category the user does not hold (HIV, mental health, MTP, sexual violence) keeps its name and
  UHID (`isConfidential`), so the patient is still served, and what the department's own pages show of it (a critical
  call's finding). Only free text the bench does not need goes (a critical call's notes). Nothing says why: the row is
  marked, not with the category.
* Whoever holds restricted-read, or has break-the-glass running for the patient, sees the list as before.
* Every list view is recorded as the visit list is (A-1, `visit.searched`): a PHI-access entry with what was listed or
  searched for, the filters, the page, how many matched and the patients shown (`lab.worklist.searched`,
  `lab.collection.searched`, `lab.orders.searched`, `lab.reports.searched`, `lab.outsourced.searched`,
  `lab.unmatched.searched`, `diagnostics.critical_calls.searched`, `radiology.studies.searched`,
  `radiology.reporting_worklist.searched`, `radiology.modality_worklist.searched`, `cardiology.studies.searched`,
  `cardiology.reporting_worklist.searched`). The screens fetch their lists again every minute and on live events, so the
  same view by the same user (the same list, search, filters and page, showing the same patients) is recorded once in 15
  minutes, on any server (`IClusterStore`); a new search, page or patient on the page records a new entry. A view counts
  only once its entry is written, so a request that fails or is cancelled on the way (a refetch cancels the one still
  running) leaves the next view to be recorded; should the store not answer, the view is recorded again.

The PCPNDT Form F register is not one of these lists. It is statutory: the register and its export for the Appropriate
Authority name every woman in full, with her husband or father and the result, whatever her record, to the holders of
`radiology.form_f.register`, as the MTP register does. Every view is audited (`radiology.form_f.register.viewed`, with
the women shown) and every export (`radiology.form_f.exported`).

The screens mark a masked row with a "Restricted" or "Confidential" badge, as the ward screens do (`RecordPrivacyBadge`),
and the send-out and receive-report dialogs show the UHID beside the name, so an outside report is checked against it.
Opening the record from a row is guarded as before: a restricted record's sheet, study or report asks for break-the-glass.

## Workflow rules

* **Tube planning**: tests share a tube when container, specimen, bench (section) and destination (in-house or reference
  lab) match, and only while the tube is still Pending. Timed specimens (`drawSeparately`: LAB-PPBS, LAB-GCT, LAB-ABG) always get
  their own tube. So the glucose tests that share the analyser's glucose channel (GLU: fasting, post-prandial and the
  glucose challenge test) never share a tube, and a GLU result goes on the test its tube was drawn for. An arterial
  blood gas (specimen `ArterialBlood`, a heparinised blood-gas syringe: container `Heparin`) is a syringe of its own
  moment and of the FiO2 the patient breathed then, so two on one order are two syringes.
* **Tube numbers** (the "barcode") are numeric and unique across facilities: exactly 10 digits, never with a leading
  zero, the last a check digit (series `lab.sample`, `{SEQ:9}{CHK}`: 1000000005, 1000000018 and on). Where the lab uses no
  barcodes (Nana Hospitals), the technician writes the number on the tube and types it on the analyser as its sample id;
  the analyser's results come back under it and are matched to the tube by the exact number, as a scanned barcode is.
  The check digit (Damm's, see [numbering.md](numbering.md#how-a-number-is-made)) catches every number typed with one
  digit wrong and every one with two neighbouring digits swapped: such a number is no tube's number, so it never
  finds another patient's tube, such as the one drawn just before (`TubeNumbers`). Every place that finds a tube by a
  number someone typed or an analyser sent checks it first:
  - analyser results: kept among the unmatched results as `MistypedTubeNumber`, and no tube changes or is received;
  - host queries: answered with no order, so the analyser shows no patient for the number;
  - `GET /samples/by-barcode/{barcode}`: 422 `lab.tube_number_mistyped`;
  - `POST /samples/receive`: that number's outcome is not received;
  - the worklist's and collection list's search: finds no tube by that number (a patient or accession still matches; the worklist's search matches the patient's name or UHID and the order's accession number, the collection list's the same for tubes still to be drawn).

  Staff read: "1000012352 is not a tube number: its last digit, the check digit, does not match the others. A digit was
  typed wrong, or two were swapped. Check the number written on the tube and type it again." The staff app's scan boxes
  (result entry, receipt, assigning an unmatched result) warn as soon as such a number is typed: "The last digit does
  not match the others: check the tube number."

  **Tubes numbered before the check digit** (a database from before November 2026) keep their numbers and are found by
  them exactly for a grace period (below). On upgrade the seeder brings the series to `{SEQ:9}{CHK}` and counts its counter in tens of the old
  numbers, so the next tube is above every number issued (a counter at 1000012346 goes on from 1000012350), and writes
  when it did so to `lab.tubeCheckDigitSince` (see *Settings*): only a tube made before then is found by a number whose
  check digit does not match. New numbers start just above the old ones, so a new tube's number typed with its last
  digit wrong can be an old tube's exact number; such a number finds neither tube while a tube made since has a number
  it could be a mistyping of (`TubeNumbers.Near`). An old tube's own number typed wrong cannot be caught (it had no
  check digit): while old tubes are in the lab, check the patient's name the analyser or the screen shows.

  **Grace period.** A number that does not check finds an old tube only for `lab.tubeLegacyGraceDays` days (default 3)
  after `lab.tubeCheckDigitSince`; after that it finds no tube at all (a mistyped number gets the usual "not a tube
  number" answer, and the tube is still found by its patient or its order number on the worklist). A number that checks is
  never affected. A value of `lab.tubeLegacyGraceDays` that is not a whole number counts as 3, a negative one as 0 (no
  grace) and one above 30 as 30; a setting that cannot be read is logged as a warning. The period is compared as a
  difference of times, so a nonsense `lab.tubeCheckDigitSince` near the largest time does not stop the look-ups.
  **Analyser results for an old tube are never auto-validated**, whatever the test's and the analyser's auto-validation
  settings: the result waits for a pathologist with the held reason "The tube number has no check digit, so a mistyped
  number could have found this tube: check the patient's name on the analyser against the tube's label before
  verifying." (an old tube is one made before `lab.tubeCheckDigitSince`).
  **Never verified in bulk, acknowledged per result.** The doubt is about the tube, so when any result on a tube carries
  the notice (this one, or the reverse slip below) every Entered line of that tube is flagged on its result sheet line
  (`tubeNumberNotice`), a value HC360 calculates from the analyser's results (globulin, indirect bilirubin, LDL...) and a
  value typed in again included: a value typed on the sheet does not clear the notice. The worklist's "Verify normal
  results" leaves such lines out and says so, the sheet does not mark them "Ready to verify" and shows the notice as the
  review hint. The server refuses to verify a flagged result unless its id is in `acknowledgedTubeNumberNoticeIds`
  (`lab.tube_number_notice`, 422): the sample's own result sheet sends the ids of the flagged lines it showed, a bulk
  verification sends none (and refuses a flagged result as not normal, `lab.bulk_not_normal`), and there is no
  all-or-nothing flag. Each flagged result verified writes a Warning audit
  entry (`lab.result.tube_number_notice_verified`). The pathologist verifies after checking the patient's name on the
  analyser against the tube's label.
  **The reverse slip.** A number that checks but is one slip (a digit wrong, two swapped) from the number of a tube made
  before the switch that is still Collected, Received or InProcess is doubtful too: the analyser may have been given the old
  tube's number typed wrong. Its result is held with the notice "The tube number is one digit away from a tube numbered
  before the check digit that is still in the lab ..." and is never verified in bulk. This rule is not bound by the grace
  period: it holds for as long as `lab.tubeCheckDigitSince` is set and the old tube is still in the lab, because after the
  grace period the old tube's own number no longer finds it, and a slip of it that checks would otherwise land on a new
  tube. Early in the grace period it holds some new tubes' results, because the old tubes still in the lab sit one slip from
  the first new numbers; the pathologist verifies them as above.
  **After the grace period** the exact number of an old tube is answered "... is the number of a tube made before tube
  numbers had a check digit. It can no longer be found by that number ... Find the tube by its patient or its order"
  (`lab.tube_number_before_check_digit` on by-barcode; an analyser's result under it is kept as a mistyped tube number
  with that reason). The worklist search finds the tube by its patient's name or UHID, or its order's accession number (the
  lab orders list finds it by its patient too; the collection list only tubes still to be drawn), and the "Assign the
  analyser's result to a test" dialog has a second box, "Or find the tube by its patient or order", that uses the
  worklist's search. Receipt takes
  numbers only, so an old tube still only Collected once the grace period is over cannot be received by its number: reject
  it and draw it again.
* **Sample state machine**: Pending → Collected → Received → InProcess → Completed; Rejected from Collected/Received/
  InProcess (reason; remarks required for Other) with a linked recollection tube; Cancelled when every test on it is
  cancelled. A second scan at receipt returns 409 `sample.already_received`; receipt before collection is refused.
* **Payment gate** (`lab.requirePaymentBeforeCollection`, default true): OP and external patients must have paid each test
  (`IBillingStatusProvider.GetStatesAsync("diagnostics.lab", itemIds)` = Paid). IP, ER and day-care work is never held,
  nor is that of a visit treated free of cost by law (the victim of a sexual offence or an acid attack, BNSS 2023
  s.397, marked from the MLC register), and health-checkup package components are settled with the package.
* **Interpretation**: the reference interval is chosen by sex and age in days (sex-specific first, then the narrowest age
  band); an unknown age only matches all-age intervals. Flags are computed on the unrounded value (a potassium of 6.54
  prints "6.5" but is CriticalHigh against 6.5). Comparator values (`<0.005`, `>600`, `≤`/`≥`) and digits grouped the
  Indian way (`1,20,000`, `1,23,456.7`) or the Western way (`120,000`, `123,456.7`) are parsed. A comma anywhere else is
  not grouping (DX-5): a decimal comma (`3,5`, `0,3`) or a slip (`12,34`) is not a number, and neither is a space between
  digits, so `3,5` is never stored as 35, flagged against the interval as that, and verified in bulk or automatically. A
  value typed in so is refused (400, "write decimals with a point (3.5, not 3,5) ..."), and an analyser's is kept among
  the unmatched results as `InvalidValue`, where it cannot be put on a test. An analyser never groups digits (HL7's NM and
  ASTM's numbers are digits and a point), so any comma it sends is refused the same way, grouping or not: from one set to
  a decimal comma, "2,345" is 2.345, not 2345. Only a person may group digits. The result sheet reads typed numbers the
  same way (`parseNumericResult`); both are tested against `src/web/apps/staff/src/modules/lab/numericResults.json`. Answer-type
  results flag Abnormal/Critical from the interval's normal/critical answer lists.
  An answer written as strip readers and immunoassay analysers write it is read as the test's own answer
  (`AnalyserAnswers`) when it names the same grade and exactly one of the test's answers does: `-`, `Neg`, `Negative`,
  `Absent` or `Not detected` for Nil or Negative, `+-`, `+/-`, `±` or `TR` for Trace, `+`, `++`, `+++`, `++++` (or
  `+1`…`+4`) for 1+ to 4+, `Pos`, `Present` or `Detected` for Positive, `Norm` for Normal. A value entered by hand is
  read the same way (Nana Hospitals writes `-` for nil, `+-` for trace and `++` for 2+), and on the result sheet those
  keys typed into a test's answer list choose its answer (`+` then `-` within a second is Trace). The server and the
  staff app are tested against one list of words (`src/web/apps/staff/src/modules/lab/answerWords.json`). A grade the test does not offer (`1+`
  for a test answered Negative or Positive) or a concentration (`250 mg/dL`) is not turned into an answer: that needs
  the strip maker's chart, so the result waits among the unmatched results. An analyser's own word for an answer read
  this way is kept on the result (`instrumentValue`, shown on the result sheet as "Analyser sent “NEG”").
* **Delta check**: % change against the patient's last verified result of the analyte within `lab.deltaCheckWindowDays`
  (default 30); threshold per test or `lab.deltaCheckPercent` (default 50). A change away from zero is always flagged.
* **Auto-validation** (`AutoValidationPolicy`, analyser results): numeric, in range (Normal), test and analyser allow it,
  QC accepted today on that analyser (below), delta passed, and the analyser raised no flag (none or `N`), sent the
  value in the test's unit and reported it as final. A unit is the test's however it is spelt (`AnalyserUnits`):
  whatever the case, the spaces and the micro sign (`mg/dl` is `mg/dL`, `µIU/mL` is `uIU/mL`); powers of ten written
  10³, `10^3`, `10*3` (UCUM), `10E3`, `x10^3` or HORIBA's `1E03`; `K/uL` and `10^9/L` for 10³/µL, `M/uL` and `10^12/L`
  for 10⁶/µL; `/cumm` and `/mm3` for `/µL` (so the H500's `1E03/mm3` is 10³/µL); `µm3` for fL; `s`, `sec` and
  `seconds`; `mm/h` for `mm/hr`; `mg%` for mg/dL and `gm%` for g/dL; `IU/L` for U/L. Only spellings of the same quantity in the same scale are taken as the test's unit: g/L, mmol/L or
  mEq/L against g/dL, mg/dL or mmol/L are not. The staff app's review hints read units with the same rule, and both are
  tested against one list of spellings (`src/web/apps/staff/src/modules/lab/unitSpellings.json`). An analyser that
  sends no unit is not compared. The final status is
  `F` (ASTM R.9, HL7 OBX-11), or none, which many ASTM analysers send; `P` (preliminary), `S` (partial), `C`
  (correction), HL7 `R` (not verified on the analyser) or any other is not taken as final. Anything else waits for a
  pathologist: the reasons are stored on the result (`heldReasons`) and the result sheet shows them under the test,
  with the analyser's flag, status, unit and comment among the hints that keep a result out of bulk verification.
* **Calculated results** (`ResultFormulas`, `CalculatedResults`, `ResultCalculator`; Nana Hospitals N7). Some analytes
  are calculated, not measured, from others on the same order and sample. The formulas are kept in code, keyed by test
  code (the lab renames a test freely; its code is what the formula means):

  | Test | Formula | Calculated when |
  |---|---|---|
  | `IBIL` Bilirubin, indirect (unconjugated) | `TBIL` − `DBIL` (mg/dL) | the direct is not above the total |
  | `GLOB` Globulin (calculated) | `TP` − `ALB` (g/dL) | the albumin is below the total protein |
  | `AGR` Albumin/globulin ratio | `ALB` ÷ `GLOB` | the globulin is above zero |
  | `VLDL` VLDL cholesterol (calculated) | `TG` ÷ 5 (mg/dL) | the triglycerides are below 400 mg/dL |
  | `LDL` LDL cholesterol (calculated) | `CHOL` − `HDL` − `TG` ÷ 5 (mg/dL) | the triglycerides are below 400 mg/dL |
  | `ABG-PF` P/F ratio (pO2/FiO2) | `ABG-PO2` ÷ (`ABG-FIO2`/100) (mmHg) | a FiO2 from 21 to 100 % was entered |
  | `ABG-AAGRAD` A-a gradient | (`ABG-FIO2`/100 × (Patm − 47) − `ABG-PCO2`/0.8) − `ABG-PO2` (mmHg) | the same, the gradient is not below zero, and Patm is 400 - 800 mmHg |

  VLDL and LDL follow Friedewald (Friedewald WT, Levy RI, Fredrickson DS, Clin Chem 1972;18(6):499-502), which does
  not hold from 400 mg/dL of triglycerides up. The A-a gradient is the alveolar gas equation (water vapour 47 mmHg at
  37 °C, respiratory quotient 0.8; Curran-Everett D, Adv Physiol Educ 2006;30(2):58-62) with Patm the laboratory's
  barometric pressure, `lab.barometricPressureMmHg` (760, sea level, while none is set). The FiO2 is the one a person
  entered for the sample: HC360 never assumes room air. The result sheet fills in 21 (room air) on an arterial blood
  gas still awaiting its FiO2, with a note to change it if the patient was on oxygen; it is saved, and the ratio and
  the gradient calculated, only when the technician saves it. A FiO2 typed as a fraction (0.40) is refused with why. After results are entered by hand, sent by an analyser or assigned from
  the unmatched results, the results a formula fills on the same tubes are calculated in the same unit of work, the
  globulin before the ratio that reads it. A calculated result is stored as a result entered by nobody, rounded to the
  test's decimals, then read against its reference interval and flagged like any result. Its first held reason marks it
  calculated and shows the verifier the formula and the inputs it was worked from ("Calculated by HC360: Total protein
  − Albumin = 7.2 − 4.1 = 3.1 g/dL."); the result sheet line says so (`isCalculated`, `formula`), with "Calculated" as
  its status and the note under the test. No column was added: the marker is the held reason. A calculated result is
  never auto-validated; a person verifies it. It is calculated again whenever an input changes before it is verified,
  and an input reopened and corrected after it was verified takes it back to unverified (audited
  `lab.result.reopened`). One that can no longer be calculated (an input withdrawn, the triglycerides now 400 mg/dL or
  more) loses the value it had and waits, with why ("Not calculated: …"); so does one whose input is beyond the
  measuring range (`<0.10`), in another unit than the formula's, or impossible (a direct bilirubin above the total).
  A value measured by an analyser or typed in for the test stands: the formula leaves it alone, so an analyser that
  measures VLDL or LDL wins over the calculation. An amendment of a released input calculates the released results
  calculated from it again, in the same amendment, with old → new values ("Globulin (calculated): 3.1 g/dL -> 2.7 g/dL,
  calculated from the corrected results").
* **Westgard QC**: z-scores against the lot targets; 1-2s warning; 1-3s, 2-2s, R-4s, 4-1s and 10x reject (all rules are
  always checked, limits are strict). Tests in the same QC group (FBS/PPBS share `GLU`) share QC. While today's latest run
  of any lot of the assay is rejected, verification is locked (`lab.qc_lockout`) unless a pathologist records an override
  reason (audited, bound to that run). A rejected run needs a corrective action at review. Where the lab asks for a
  second pathologist, an override given while verifying covers only the results verified with it (`QcOverride.LabResultIds`):
  the next result of the assay is locked again; the override for the day is asked for on the QC screen and approved by
  another pathologist (see below).
* **QC per analyser** (ISO 15189: QC shows the measuring system works, and the analyser is the system). A QC lot names
  the analyser it is run on (`instrumentCode`), and each run keeps it. An analyser's result is auto-validated only when
  that analyser ran QC on the assay today and no lot of the assay has a rejected latest run today, overridden or not:
  the EM 360's accepted QC never lets a back-up analyser's results through, and auto-validation never verifies what a
  pathologist could verify only with an override. A lot tied to no analyser lets no analyser's results auto-validate,
  so name the analyser on every lot. The lockout stays per assay, whichever analyser failed: a value typed in or
  carried over from another analyser cannot be traced to the failing one with certainty, and a lockout too wide costs an
  audited override where one too narrow would let a failing analyser's result out unchecked.
* **Second pathologist for the lab's safety settings** (maker-checker slice 15; on where `lab.separateVerifier` is on, the
  setting whose switching off already waits for a second administrator). One pathologist could otherwise open a failed
  assay, widen the limits that make the lab call the doctor, or let analyser results out unseen, and then verify what
  that let through. So: an override of failed QC for the day waits for another holder of `lab.results.verify`
  (`lab.qc_override`, `QcOverrideApproval`), made only over the rejected runs it was asked against, and audited with both
  names; the override at verification covers only the results verified. A critical limit loosened for any patient (a
  critical low lowered or taken away, a critical high raised or taken away, a critical answer no longer critical,
  compared for each sex and at every age a band starts or ends: `CriticalLimitChanges`) and automatic verification
  switched on for a test or an analyser wait for another pathologist (`lab.safety_limits`, `LabSafetyLimits`), the
  record as it was asked (`approval.stale` otherwise); narrowing or adding a limit and switching automatic verification
  off are made at once. The test master is the whole hospital's, so it is guarded when the hospital or any facility asks
  for a second pathologist; an analyser when its own facility does.
* **Who acknowledges a critical result** (Clinical, `POST /api/v1/emr/results/{id}/acknowledge`). Where the lab asks
  for a second pathologist, a critical lab result is acknowledged by the doctor who ordered it, or by another doctor
  (a practitioner of kind consultant, resident or visiting linked to the account) who records that they cover the
  patient and why (`coveringReason`, at least 10 characters; kept on the review and audited at Warning as
  `result.critical.covering_acknowledged`). Anyone else is refused (`result.critical_doctor_only`).
* **External quality assessment** (NABL 112, ISO 15189 7.3.7.3): rounds per analyte and scheme with the reported value,
  the provider's assigned value (target or peer mean) and SD, the z-score of ISO 13528 and its band (|z| ≤ 2 acceptable,
  ≤ 3 warning, above unacceptable). An unacceptable round is accepted only with its corrective action linked from the
  Quality module's CAPA register; a round not reported by its due date is overdue, and both are on the lab dashboard.
* **Critical values**: verifying a critical result (or signing a critical imaging/cardiology finding) requires a
  documented call with read-back (`CriticalCallLog`). For a lab result the call counts only for the value it was made
  for (`CriticalCalls`): the register keeps each call's finding as text ("Potassium 7.2 mmol/L (CriticalHigh)"), and the
  last call made is what the doctor or ward was last told. A value phoned and then changed before verification
  (entered again, rerun, reopened) needs a new call, even when the new value is not critical: the ward may have acted on
  the first value, and the new call corrects what it was told. Its finding says so ("Potassium 2.7 mmol/L (Low),
  correcting Potassium 7.2 mmol/L (CriticalHigh)"). The same value with another flag (critical limits changed since)
  keeps its call. Until then verification is refused with 422 `lab.critical_call_required`, whose `data.results` give,
  for each result, the value now and `told`, the finding of the last call when that was another value; the result
  sheet's `hasCriticalCall` is true only for a call made for the value as it is now, and its `told` gives the finding
  of the last call when that was another value (shown on the sheet before verifying; such a result is never verified in
  bulk). The ordering doctor gets the `lab.critical` /
  `diagnostics.critical_finding` SMS in the same transaction, plus in-app alerts to the doctor's user and to holders of
  `diagnostics.critical.alerts` after commit. Critical results are never auto-validated. An analyser result the analyser
  flagged critical (`HH`, `LL` or `AA`, HL7 OBX-8 or ASTM R.7) that is kept among the unmatched results is on no test,
  so no pathologist hears of it: holders of `lab.results.enter` are told to match it now, with the analyser, sample id
  and channel, through the outbox in the transaction that keeps it (once, as a resend keeps nothing more). A failed
  look-up of the patient for an alert after commit sends the alert without the name; it never fails the caller.
* **Verification signs off what was seen** (L5). A verification names, for each result, the version of the line the
  screen showed (`VerifiedResult.version`: the result's concurrency token, `ResultSheetLine.version`, which moves on with
  every change to the result: a value entered again by hand, by an analyser or from the unmatched results, its flag,
  unit or remarks, what the analyser said with it, a value calculated again, withdrawn or reopened). A result still to
  verify whose version is not the one named has changed since the pathologist saw it: nothing in the request is
  verified, and the refusal (409 `lab.result_changed`) names it ("Potassium on tube 1000012342 changed since the results
  were opened, so nothing was verified ..."). The save checks the versions again: when a result named changed while the
  request ran, it is refused the same way, the results read again to name the ones that moved (another row changed at
  that moment, the accession or its report, is the usual 409 `concurrency`). A result verified meanwhile is not signed
  off again, whatever version is named. A request without versions (an old screen's) is refused (400). A verification
  names the results of one sample, as its result sheet shows them: one naming results of several samples, other than a
  bulk verification, verifies nothing (422 `lab.verify_one_sample`). The result sheet keeps each ticked line with the
  version it had when ticked ("Select normal results" and "Select all entered" too) and sends those. The worklist is
  live: when a refresh brings a ticked line at another version (entered again, by hand or by an analyser), the line is
  unticked and the sheet says which results changed after they were selected, so the pathologist looks at them again; on
  a refusal it reads the sheet again and does the same. The versions of the request kept for a critical call or a QC
  override are the ones ticked.
* **Bulk verification verifies normal results only** (L5). The worklist's "Verify normal results" verifies, across the
  ticked tubes, only results that are normal (`BulkVerification`): entered and flagged Normal against an interval that
  applies, the delta check passed, not a culture, no remarks, and nothing from the analyser to look at (no flag or `N`,
  final, in the test's unit, no comment), on a tube with no tube-number notice, not put on its test by hand from the
  unmatched results (`ResultSheetLine.assignedFromUnmatched`, DX-1: a person chose the tube, perhaps over the analyser's
  word that the sample was another patient's, and the reasons saying so show only on the sheet), not calculated by HC360
  from such a result (`ResultSheetLine.calculatedFromAssigned`: a globulin worked from an albumin put on its test by hand,
  read from the results of its order and tube as the tube-number notice is), and no call that told
  the doctor another value (`ResultSheetLine.told`: a critical value phoned and entered again since, normal or not, needs
  the call that corrects it). Anything flagged, critical, without an interval, delta-failed or with remarks waits for its
  sample's own result sheet. The dialog plans with that rule (`isReadyForBulkVerify`) and sends the request as a bulk verification
  (`bulk`, with each result at the version of the plan it showed); a result that changes after the plan was shown (a live
  refresh), or is entered since, is left out and named ("Changed after the samples were read"). The server applies the
  same rule itself, whatever the client sent, and when the request names any result that is not normal it verifies
  nothing and names them with why (422 `lab.bulk_not_normal`: "Potassium 5.9 mmol/L on tube 1000012342 (flagged high)",
  "... (the doctor was told another value)", "... (put on this test by hand from the unmatched results; the analyser
  named another patient for the sample)", "... (calculated from a result put on its test by hand from the unmatched
  results)"). The dialog then leaves those out and reads the samples again. Both sides
  are tested against one list of cases (`src/web/apps/staff/src/modules/lab/bulkVerification.json`). A bulk verification
  documents no critical call and acknowledges no tube-number notice (400); a QC override and release work as for any
  verification. Verifying an abnormal result on its sample's sheet is unchanged: the critical call, the QC override and
  the tube-number notice are asked for there as before.
* **Release**: tests are released as soon as they are verified (a CBC is not held back by a culture); the report is
  "Released" and `isPartial` while other tests are pending. Each released test raises `DiagnosticReportReleased` with
  the clinical `OrderItemId`. The QR code is assigned at first release. Corrections after release are numbered
  amendments with the reason and old → new values, re-announced as "(amended)"; a correction of an input carries the
  results calculated from it (see Calculated results). The original report is revision 0 and prints its number alone;
  every amendment (the first included) prints "number (revision N)" wherever the number is shown: the printed and PDF
  report (patient block, title and every page footer, through one rule, `LabReportDocument.Number`), the health check-up
  report's lab results, the record's documents list, the portal's copy and print title, and the staff app's report page
  title, breadcrumb and preview.
* **Counter orders and the doctor**: a test ordered at the lab counter (walk-in or outside referral) has no clinical
  order, so the doctor it names (`orderingPractitionerId`, picked in the counter screen as "Doctor of this hospital")
  travels on `DiagnosticReportReleased.ReferringPractitionerId`, with the facility, and Clinical files the released
  report on that doctor's results to review, as for a clinical order. The doctor must be an active doctor (consultant,
  resident or visiting) who consults at the lab's facility (no facilities listed means all); the counter's lookup offers
  doctor kinds only and the server refuses anyone else (422 on `orderingPractitionerId`). Free text
  (`referringDoctorName`) stays for an outside doctor, who is not in HC360.
* **Who hears of an amendment**: the patient is sent the corrected report (`lab.report_amended`) in the amendment's
  transaction, as the first one went (`lab.report_ready`): the same channels, the PDF on the same terms, in the patient's
  language, and the same rules for a deceased patient and for a record in a protected category whose number another
  patient shares (`ReportDelivery`), so they do not keep the wrong report. The ordering doctor is alerted in the app
  ("Lab report amended: …"). Where no doctor in HC360 can be alerted (the order links none: a walk-in, or an outside
  referral whose doctor is named in words; or the linked doctor has no staff account), holders of `lab.results.verify`
  at the report's facility are alerted instead, through the outbox, naming the doctor to phone: "Lab report amended:
  NHLR2600042: tell the doctor" and "Revision 1 of report NHLR2600042 corrects released results, and no doctor in HC360 is
  alerted of it. Phone Dr. S. Murugan, Bodinayakanur, the doctor named on the order, and tell them the changes." (or,
  when the order names none, to ask the patient who their doctor is). A correction that waits for a second pathologist
  sends both when it is approved, not before.
* **Charges**: posted when the item/study is created (`diagnostics.lab`, `diagnostics.radiology`,
  `diagnostics.cardiology`; SourceReference = item/study id; quantity from the order; departments LAB, RAD, CDX) and
  reversed on cancellation. A billing failure never blocks clinical work: the error is stored and can be retried.
  Health-checkup package components (`ServiceOrderPlaced.PackageBookingId`) are never charged per test/study.
* **Closed visits and stays** (`EncounterClosedHandlers`, in the closing's unit of work and transaction, under the
  encounter's lock `EncounterLocks`, held to the commit, as an order takes it): work that had not begun when its
  encounter closed is withdrawn with its charge, so it neither waits on a worklist nor stays on the bill. An order being
  placed at the same moment is committed first and withdrawn with the rest, or finds the encounter closed. A health
  check-up's tests are left to their booking, which the visit's cancellation cancels with its package charge (see
  [clinical.md](clinical.md)). A cancelled
  visit withdraws its tests whose sample is not drawn (status Ordered: never drawn, or waiting to be drawn again after a
  rejected tube) and its imaging studies not done (ordered, scheduled or arrived) and cardiology studies not done (ordered
  or scheduled), with the reason "Visit cancelled: …". A cancelled admission withdraws the same of its stay (by admission
  or by its visit), with "Admission cancelled: …"; its in-patient visit's own cancellation is left to it. A discharge,
  however the stay ended, withdraws the stay's tests whose sample is not drawn, with "Patient discharged before the
  sample was collected"; a test already drawn carries on, so its result reaches the record. A clinician's test or study
  is withdrawn by cancelling its order line (`ClinicalOrderService.WithdrawLinesAsync`), which cancels it here as the
  clinician's cancellation does (tube, analyser order, charge, Form F); a test registered at the lab counter is cancelled
  the same way directly. A charge already on a finalized bill (a final bill settled before the discharge) cannot be
  reversed: the refusal is logged and the bill is credited by the billing desk, as for any late cancellation.
* **Tests drawn hold a planned discharge** (`PendingResultDischargeHolds`, this module's `IDischargeHoldSource`; the
  rule is `PendingResults`). A test of the stay (ordered on the admission, or on its own in-patient visit, which it reads
  from Inpatient's `IAdmissionDirectory`) that is drawn and has no released result (Collected, InLab, ResultsEntered or
  Verified) holds the stay's planned discharge (home, or referred): Inpatient refuses it with 422
  `discharge.results_pending`, naming each tube's tests, the tube (container and number) and when it was drawn, and a test
  with no tube on record by its accession. Released or cancelled, a test holds nothing; one not drawn holds nothing either
  (the discharge withdraws it, above). The hold is one a doctor may go over (`Overridable`): a doctor discharges anyway,
  saying how the pending results will be followed up and by whom, and Inpatient audits it at Critical (see
  [inpatient.md](inpatient.md), *Discharge*). A death, a patient who left against advice or absconded is not held
  (`PlannedDischargeOnly`). Only the stay's own patient's orders count: an order of another patient tagged with this admission (a wrong
  admission sent by a client) does not hold the stay and is not named on its screen or audit. Read in every facility,
  removed rows left out.
* **Merged patient records** (`MergedRecords`, Patients). When front office merges a duplicate UHID into another record,
  this module keeps the duplicate's records where they were made: lab orders, tubes, results and reports, imaging studies,
  Form F and radiology reports, cardiology studies and reports, call logs. Nothing is rewritten. A tube's barcode label, a
  DICOM image (its PatientID) and a printed report carry the UHID they were issued under, so the analyser's identity
  check (*Patient identity check*), the PACS link and viewer (*PACS*), the modality worklist, the critical call register,
  the Form F register and form, and the public QR verification page (the initials of the patient it was issued to) keep
  giving the answer they gave before the merge. The ABDM export follows the merge links forward, from a record to the one
  kept ([interop.md](interop.md)). The record kept shows the duplicate's records as its own, read across the merge links
  back from it: its own and those of every record merged into it, a duplicate of a duplicate too, at most 10 merges back
  and never round a loop; a record deleted in the application is not followed (the merge link is indexed for this,
  `ix_patients_merged_into_patient_id`). They show in:
  * a patient's lab orders (`/lab/orders?patientId`), the cumulative results (`/lab/patients/{id}/history`), the imaging
    studies and the cardiology studies (`?patientId`), each item with its own UHID;
  * the released reports offered for a copy of the record (MRD-04, `DiagnosticsRecordDocuments`), printed under their own UHID;
  * the patient portal's reports (*Patient portal*);
  * the lab orders of the patient's journey (Analytics) and the dialysis unit's serology results (SpecialtyCare);
  * the DPDP data summary's *Tests and reports* ([privacy.md](privacy.md)).

  Staff see a duplicate's records there only when they may open its clinical record, by the chart's rule
  (`PatientAccessGuard.WithheldChartsAsync`): a restricted (VIP) or sensitive-category duplicate stays hidden from a user
  who may open the record kept but not it, as the ABDM export refuses it (break-the-glass on the duplicate opens it). A
  merge carries the duplicate's restriction and categories to the record kept, so this matters once one of them is lifted
  from the record kept and not from the duplicate, or for a break-the-glass on the record kept alone. The portal shows them as it shows the patient, except that a duplicate in a protected
  category is shown only on the patient's own number while no other patient has it (`SharedNumbers`, Patients). A report
  opened from the record kept opens by its own record's rules, as before.

  A merged record takes no new work: the lab counter, clinical orders and health check-ups refuse it (422
  `patient.merged`), so a new test goes to the record kept. Work begun under the duplicate before the merge (a tube in the
  lab, a scan scheduled) carries on under it and shows with the record kept as it is done. Not read across: the delta check and the reference intervals,
  which compare a value with the record its tube was drawn for and store the previous value on the result, printed on the
  report; the departments' worklists and searches by UHID or name, which find work by the identity on the tube or request;
  the critical call register, the Form F register and the QR verification page, which stay as issued; and the FHIR read API,
  which serves a record under the patient it is kept under.
* **Unmapped services**: a clinical lab order for a service without a test set-up creates a provisional free-text test and
  alerts `lab.masters.manage` holders, so the order is never lost; radiology infers modality and body part from the code.
* **Modality worklist entries** (`ModalityWorklistSource`, read by the DICOM worklist server in Integrations): one
  entry per study that is ordered, scheduled, arrived or started. The step starts at arrival, else at the
  appointment, else when ordered (hospital time). Each entry carries the UHID, the name as `FAMILY^GIVEN^MIDDLE` (a
  patient registered without a surname goes whole in the family component), birth date, sex, the accession number,
  the Study Instance UID assigned at ordering (`2.25.…`), the modality code (XR as CR), the station and room, the
  procedure, body part, ordering doctor, priority (STAT, HIGH, ROUTINE) and the clinical order number. The Requested
  Procedure ID is the accession number, or, when that is longer than DICOM's 16 characters, a 16-character code made
  from the study's id; the accession number itself is never shortened. Keep facility codes to five letters so
  accession numbers fit. The source filters by facility, kinds of study, days and start times, station, UHID and
  accession number (DICOM wildcards become `ILIKE`) and the start of the family name in the database, and returns
  entries nearest to a given time first, a page at a time.
* **PACS** (`IPacsClient`, optional): a study is looked for in PACS by accession number, or by its study UID when the
  accession number is too long for DICOM (the worklist then gave the modality that UID). PACS is searched without the
  patient ID, so every study under the accession is seen. Linking and the viewer link before linking are **fail
  closed** (`PacsStudyMatch`): exactly one PACS study must match, with a patient ID equal to the UHID. Refusals:
  * `pacs.study_not_found`: nothing in PACS yet (not reported by the job);
  * `pacs.ambiguous_study`: several studies under the accession;
  * `pacs.patient_id_missing`: the study has no patient ID;
  * `pacs.patient_mismatch`: the study is under another patient ID;
  * `pacs.patient_unknown`: the patient's UHID could not be read;
  * `pacs.invalid_uid`: PACS sent a study UID that is not valid;
  * `pacs.unreachable`, `pacs.not_configured`: PACS cannot be used.

  The staff app shows the patient-safety refusals (ambiguous, missing or other patient ID) as a warning with the
  reason. Linking stores the study UID and the series and object counts, and moves a study still ordered, scheduled,
  arrived or in progress to Acquired, because images in PACS show the scan was done.
* **Linking on a schedule** (`PacsLinkJob`, nodes that run jobs only): every five minutes (the first run waits one
  interval), for each active facility with `radiology.pacs.autoLink` on, it reads up to 500 unlinked studies ordered in
  the last three days that are not cancelled or reported and not waiting for an appointment still to come, and looks
  for up to 50 of them in PACS with the facility's own PACS settings: finished scans first, then scans under way,
  arrivals, appointments that have started and unscheduled orders; within each, studies never looked for, then those
  looked for longest ago. A study is looked for again only after ten minutes. When PACS cannot be used, the facility's
  run stops at the first study. Holders of `radiology.worklist` get one in-app alert per study for an ambiguous,
  unidentified or other-patient study. What the job remembers is kept in memory, so a restart means one more look and
  one more alert. "Link recent studies" on the worklist does the same for the signed-in facility at once.
* **Images** (`StudyImageService`): once a study is linked, the study page shows its series with thumbnails and an image
  viewer (step through the images and frames of a series, zoom, keyboard shortcuts), and "Open in PACS viewer". The
  EMR shows the same images and "Open in PACS viewer" with a released imaging report, from the doctor's results to
  review and the patient's chart, to holders of `radiology.images.view`, once the study is linked (clinical.md,
  *Results on the patient's record*). The study comes from HC360's database, never from the caller: a series must be
  one PACS lists for the study's UID and an object one it lists for that series, so nobody can reach another study's
  images by naming its UIDs.
  These lists are kept for five minutes; a UID missing from them is looked up again once. Opening the series list
  always writes a PHI access audit entry; thumbnails and images write one per person and study in 15 minutes. Images
  are fetched from PACS by the server (JPEG or PNG only, 16 MB per image, 2 MB per thumbnail), never cached by the
  browser (`Cache-Control: no-store`), and limited per person by the `radiology-images` rate-limit policy (6 at once,
  32 waiting, then 429). Without a PACS client the endpoints return
  `pacs.not_configured` and the workflow continues.
* **Cardiology to the PACS** (INT-PACS, STOW-RS): echo machines and other cardiology systems that are not on the
  network export DICOM files, which the technician attaches to the study. **Send to PACS** on the study page sends them
  (`IPacsClient.StoreAsync`, one file at a time, so a study's files are never all in memory), filed under the patient's
  UHID, name (PN, as on the worklist), birth date and sex, the accession number (when it fits DICOM's 16 characters)
  and the study's name, with a study UID HC360 makes from the study's id (`DicomConventions.UidFrom`; kept as
  `CardiologyStudy.StudyInstanceUid`), so every file of the study goes under one study, whenever it is sent. The values
  the machine recorded are kept in each object (see *Sending (STOW-RS)* in [integrations.md](integrations.md)). Only
  `application/dicom` files go; PDFs, pictures and SCP-ECG stay in HC360. Each file's outcome is a
  `CardiologyPacsObject` row (status Stored, Refused, Failed or NotDicom, the PACS's reason, when it was sent, and the
  PACS it was sent to, from `IPacsClient.StoreDestinationAsync`): the page shows it under the file, a file not stored
  is sent again by the next **Send again to PACS**, and one stored is not. An outcome counts only for the PACS it came
  from: after a change of PACS (or of its STOW-RS address), or once the simulator used while training is replaced, the
  page shows the files as not sent, the viewer is not offered, and **Send to PACS** sends them to the new one. While
  the integration is off, the outcomes are shown as they are. Once the PACS holds a file, **Open in PACS viewer** opens the configured viewer link for the study UID and
  accession number. Sending is audited (`cardiology.pacs.sent`, with the files and their SOP instance UIDs), as
  patient data leaves HC360.

## Events

| Direction | Event | Notes |
|---|---|---|
| Handled | `ServiceOrderPlaced` (Category Laboratory / Radiology / Cardiology) | Creates a lab accession item (one accession per clinical order), an imaging study or a cardiology study inside the ordering transaction; idempotent on `OrderItemId` (unique index + change-tracker check). Package components and `Quantity` are honoured. |
| Handled | `ServiceOrderCancelled` | Cancels the matching test/study and reverses its charge; verified/reported work is not undone — the department is alerted to review it. The work is found at whichever facility it was ordered, as dialysis, surgery, physiotherapy and the blood bank find theirs: the line may be cancelled from another facility's desk (a health check-up is cancelled, marked a no-show, or has a stop marked not done, from whichever facility its desk works at, and a closing visit withdraws its work wherever it was ordered). The test's results, its tube and the tube's other tests, its accession and a scan's Form F are read there too, so a test with a verified result is kept, a tube still wanted for another test is not cancelled, and the alert and the worklist push go to the work's facility (`CheckupClosedAtAnotherFacilityTests`). |
| Handled | `VisitCancelled` (Patients), `AdmissionCancelled`, `PatientDischarged` | Withdraws the work that had not begun: see *Closed visits and stays* above. A cancelled in-patient visit is left to its admission's event. |
| Raised | `DiagnosticReportReleased` | Per released lab test, radiology report or cardiology report (and on amendment/addendum), with `Kind`, `OrderItemId`, title and `HasCriticalFindings`, and the optional `ReferringPractitionerId` (the hospital doctor the lab order or study names: the clinical order's doctor, or the one picked at the lab counter) and `FacilityId`. Clinical files the report for the clinical order's doctor, else for `ReferringPractitionerId`, so a counter order's result (critical ones flagged) reaches the referring doctor's results to review. A counter order that names only an outside doctor in words reaches no doctor in HC360, and at first release nothing tells the desk to hand the report over (open point); the desk is alerted to phone that doctor only when the report is amended (see below). |
| Raised | `ServiceOrderWithdrawn` | A test or study a clinician ordered is cancelled (`LabOrderItem.Cancel`, `ImagingStudy.Cancel`, `CardiologyStudy.Cancel`), with its order line and the reason: "Lab test cancelled: …", "Imaging study cancelled: …", "Cardiology study cancelled: …". Clinical cancels the line with that reason, and sends no `ServiceOrderCancelled` back. It is raised whoever cancels: when the clinician cancelled the line, or a closed visit or stay withdrew it, the line is closed already and keeps the reason it has. Cancelling again raises nothing, nor does a test registered at the lab counter, which has no line, nor a rejected tube, whose test waits for another. |

Realtime (`Topics.Lab(facilityId)`): `lab.order.created`, `lab.order.cancelled`, `lab.sample.collected`,
`lab.sample.received`, `lab.sample.rejected`, `lab.sample.recollection`, `lab.results.entered`, `lab.results.received`
(analyser), `lab.results.unmatched` (analyser results kept aside, assigned or discarded), `lab.results.verified`,
`lab.results.reopened`, `lab.critical`, `lab.report.released`, `lab.report.amended`, `lab.qc.run`, `lab.qc.override`,
`lab.outsourcing.sent`, `lab.outsourcing.received`, `radiology.study.changed`,
`radiology.worklist.changed`, `radiology.ai.finding`, `cardiology.study.changed`. Pushes and staff alerts raised inside
event handlers go through the outbox (`diagnostics.realtime`, `diagnostics.staff-alert`) so they are sent only after commit.

## Notification templates

| Key | Channels | Placeholders | Use |
|---|---|---|---|
| `lab.report_ready` | SMS, WhatsApp (platform defaults), Email (seeded here) | `name`, `reference`, `hospital` | Any diagnostic report released (lab, radiology, cardiology); skipped for deceased patients |
| `lab.report_amended` | SMS, WhatsApp, Email (seeded here in English, Hindi and Tamil; WhatsApp seeded *Not in use* until Meta approves `lab_report_amended`) | `name`, `reference`, `hospital` | A released lab report corrected (amended), with the corrected report; the same rules as `lab.report_ready` |
| `lab.critical` | SMS (platform default) | `patient`, `uhid`, `test`, `value` | Critical lab value to the ordering doctor |
| `diagnostics.critical_finding` | SMS (seeded here) | `patient`, `uhid`, `study`, `finding` | Critical imaging/cardiology finding to the ordering doctor |

**The report's PDF with "report ready".** The message names the released report as a notification document; the PDF is
made when the message is sent, so the patient gets the report as it is then, and it is never stored. The e-mail carries
it as an attachment, and the WhatsApp message carries it when its template has a document header and the patient's
mobile number is verified (`VerifiedNumbers`, ASVS V6.6.1: a number typed one digit wrong, or one the telco gave to
someone new, gets the notice without the report; see portal.md, *A number nobody has verified*). The e-mail keeps the PDF
either way. SMS never carries it. Only released content is ever made into these PDFs.

**A protected record on a shared number.** A record in a protected category gets no SMS or WhatsApp, with or without the
PDF, when another patient has its number (`SharedNumbers`, Patients). The record is read as the release or amendment holds
it (DX-2): a reactive HIV result puts the record in the HIV category in the same save that queues "report ready" (or
"report amended"), so the first reactive report is not sent to the family's phone either.

| Document kind | Id | Made by |
|---|---|---|
| `diagnostics.lab-report` | Lab report | `LabReportDocumentSource` |
| `diagnostics.radiology-report` | Imaging study | `RadiologyReportDocumentSource` |
| `diagnostics.cardiology-report` | Cardiology study | `CardiologyReportDocumentSource` |

## Settings

| Key | Default | Meaning |
|---|---|---|
| `lab.requirePaymentBeforeCollection` | `true` | OP/external collection requires payment |
| `lab.deltaCheckPercent` | `50` | Facility delta threshold when the test has none |
| `lab.deltaCheckWindowDays` | `30` | How far back the previous result is looked for |
| `lab.tubeCheckDigitSince` | none | Hospital-wide, written by the seeder (not by hand): when this database's tube numbers started ending in a check digit (UTC). Only a tube made before then is found by a number whose check digit does not match (see *Tube numbers*). Unset on a database that never numbered a tube without one. Any change waits for a second administrator, since moving it later lets a mistyped tube number find another patient's tube again |
| `lab.tubeLegacyGraceDays` | `3` | Hospital-wide: days after `lab.tubeCheckDigitSince` in which a number whose check digit does not match may still find a tube numbered before the check digit; after them it finds none (see *Tube numbers*). Any change waits for a second administrator, since a longer period lets a mistyped number find another patient's old tube |
| `lab.barometricPressureMmHg` | `760` | The laboratory's barometric pressure in mmHg, the Patm of the arterial blood gas's A-a gradient (alveolar gas equation). 760 is sea level; at about 300 m, as at Theni, it is about 733. A value outside 400 - 800 leaves the gradient uncalculated, with why. Read when a gradient is calculated, so a change applies from the next result entered |
| `radiology.pacs.autoLink` | `true` | Link the facility's new imaging studies with PACS every five minutes (`PacsLinkJob`) |
| `pcpndt.registrationNumber` | none | The facility's PCPNDT registration (Form B), printed on every Form F. Until it is set, no Form F is recorded and ultrasounds in pregnancy cannot start |
| `diagnostics.reports.sendPdf` | `true` | Send the report's PDF with the "report ready" e-mail, and with the WhatsApp message when its template has a document header. When `false`, patients are told the report is ready and open it on the portal. Use a WhatsApp template without a document header then: a template with one can't go without its PDF, so the WhatsApp message is skipped (the notification log says why) while the SMS and e-mail still go |

## Number series

| Key | Format | Reset | Scope |
|---|---|---|---|
| `lab.accession` | `{FAC}LB{YY}{SEQ:7}` (e.g. `NHLB260000123`) | Yearly | Facility |
| `lab.sample` | `{SEQ:9}{CHK}` (tube number: 10 digits ending in a check digit, from 1000000005, no leading zero) | Never | Global (analysers look samples up by this number only) |
| `radiology.accession` | `{FAC}RD{YY}{SEQ:7}` | Yearly | Facility |
| `cardiology.accession` | `{FAC}CD{YY}{SEQ:7}` | Yearly | Facility |
| `radiology.form-f` | `{FAC}FF{YY}{SEQ:6}` | Yearly | Facility |

## Seed data

`DiagnosticsSeeder` (Order 200, idempotent — only missing codes are added, so laboratory edits are never overwritten)
creates ServiceItems (SAC 999316) and masters with 2026 INR tariffs:

* **Laboratory** (with analytes, age/sex reference intervals, critical limits, LOINC codes, analyser channels):
  LAB-CBC ₹350 (Hb, TLC, DLC N/L/M/E/B and immature granulocytes in % and as absolute counts, RBC, PCV, MCV, MCH, MCHC,
  RDW-CV, RDW-SD, platelets, MPV, plateletcrit, PDW, P-LCR: every parameter the Yumizen H500 sends, see *The Yumizen
  H500's parameters* below), LAB-FBS ₹80, LAB-PPBS ₹80, LAB-GCT ₹80 (glucose challenge test, 50 g, 1 hour: fluoride
  plasma in its own tube, read on the glucose channel GLU with the glucose QC; 140 mg/dL or more is a positive screen,
  per ACOG Practice Bulletin 190 and the ADA's two-step approach, a default the lab reviews), LAB-HBA1C ₹550,
  LAB-LIPID ₹600 (TC, TG, HDL, LDL, VLDL), LAB-LFT ₹650, LAB-KFT ₹700 (urea, creatinine, uric acid, Na, K, Cl),
  LAB-ELECTROLYTES ₹450 (Na, K, Cl and bicarbonate: HCO3, mmol/L, adult 22 - 29 after Tietz, measured on the EXIAS e|1
  and entered by hand as the lab enters its other electrolytes, with the channel `HCO3` should it ever be interfaced),
  LAB-TFT ₹600 (T3, T4, TSH), LAB-URINE-RE ₹150, LAB-ESR ₹120, LAB-CRP ₹500, LAB-DENGUE-NS1 ₹700, LAB-MALARIA ₹350,
  LAB-WIDAL ₹250, LAB-HBSAG ₹350, LAB-HIV ₹450, LAB-HCV ₹600, LAB-VITD ₹1,400 (one test under every name the i-CHROMA
  and the doctors give it, each a channel: `VITD`, `VIT-D`, `VIT D-25`, `VIT-D3`, `VIT D3`, `VIT 25 OH`; the order screen
  finds tests by code, name and short name only, so those names are not search words there: open, see
  NANA-THENI-ANSWERS-LAB.md), LAB-VITB12 ₹1,000, LAB-PSA ₹800,
  LAB-COAG ₹700 (PT, INR, APTT; PT and APTT in seconds, as the Wondfo OCG-102 reports them. Open: a "Control" time
  printed beside the patient's PT and APTT, the normal plasma time the laboratory compares them with. It belongs to a
  reagent or control lot and changes with it, so it needs a value stored with the lot (a migration) and the report
  line to carry it; the proposal is in docs/deployment/NANA-THENI-ANSWERS-LAB.md), LAB-BLOOD-GROUP ₹150, LAB-STOOL-RE ₹150, LAB-CULTURE-URINE ₹700, LAB-ABG ₹1,200
  (arterial blood gas, last in the catalogue so that a database seeded before keeps every test's place: pH, pCO2,
  bicarbonate and base excess under *Acid-base*; pO2, sO2, FiO2, P/F ratio and A-a gradient under *Oxygenation*. Arterial
  blood in a heparinised syringe, drawn on its own, TAT 1 hour. Adult intervals pH 7.35 - 7.45, pCO2 35 - 45 mmHg, pO2
  80 - 100 mmHg (room air), HCO3 22 - 26 mmol/L, BE -2 to +2 mmol/L (Habib T et al., S Afr Fam Pract 2025;67(1):e1-e7,
  table 1); critical pH below 7.21 or above 7.59, pCO2 below 19 or above 67 mmHg, pO2 below 43 mmHg (Kost GJ, JAMA
  1990;263(5):704-707); sO2 95 - 100 %, the interval commonly printed (no cited source); P/F ratio flagged at 300 or
  less (the Berlin definition of ARDS, JAMA 2012;307(23):2526-2533); A-a gradient up to 15 mmHg on room air (Sood P et
  al., Indian J Crit Care Med 2010;14(2):57-64). The FiO2 is entered by a person and has no interval. The blood gas
  analyser is not interfaced, so the results are entered by hand; each measured analyte has the channel a blood gas
  analyser names it by (`pH`, `pCO2`, `HCO3`, `BE`, `pO2`, `sO2`, `FiO2`) should one be. Defaults the laboratory
  reviews; a child's results are read against no interval).
* **Radiology** (procedures with modality, body part, duration, contrast, preparation): RAD-XR-CHEST ₹400,
  RAD-XR-SPINE-LS ₹700, RAD-USG-ABD ₹1,200, RAD-USG-PELVIS ₹1,000, RAD-CT-HEAD ₹3,000, RAD-CT-ABD ₹6,500 (contrast),
  RAD-MRI-BRAIN ₹7,500, RAD-MRI-SPINE ₹8,000, RAD-MAMMO ₹2,000.
* **Cardiology**: CARD-ECG ₹250, CARD-ECHO ₹2,000, CARD-TMT ₹2,000, CARD-HOLTER ₹3,000, CARD-ABPM ₹2,500.
* **Report templates**: TPL-DX-CHEST, TPL-DX-LSSPINE, TPL-US-ABDOMEN, TPL-US-PELVIS-F, TPL-CT-HEAD, TPL-CT-ABDOMEN,
  TPL-MR-BRAIN, TPL-MR-LSSPINE, TPL-MG-BIRADS (one per seeded procedure).
* **Notification templates**: `lab.report_ready` (Email), `diagnostics.critical_finding` (SMS), and `lab.report_amended`
  (SMS, WhatsApp and Email, each in English, Hindi and Tamil; the WhatsApp ones *Not in use* until an administrator
  switches them on once Meta has approved them). Only a template missing for its key, channel and language is added.
* **Tube numbers, on a database from before**: the series `lab.sample` is brought to `{SEQ:9}{CHK}` with its counter
  counted in tens of the old numbers, in one statement, and `lab.tubeCheckDigitSince` is written in the same
  transaction; audited `numbering.tube_check_digit` (a warning) with the format and counter before and after (see
  *Tube numbers*). A database whose tube numbers have their check digit, or that never numbered a tube, is left as it is.

`DiagnosticsDemoSeeder` (Order 210, only with `SeedDemoData`): analysers XN550 (Sysmex XN-550, ASTM; earlier demo
databases that have it as HL7 are corrected), EM360 (Erba EM 360), CL900I (Mindray CL-900i), reference lab MRL, and
two-level QC lots for glucose (FBS/PPBS), creatinine, potassium and haemoglobin with 21 days of Westgard-evaluated runs
for Levey-Jennings charts.

## Analyser interface

The protocols, the gateway and the lab agent are in the Integrations module
([integrations.md](integrations.md#laboratory-analysers-int-lab)). Diagnostics owns the analysers and what they are
sent and receive.

**Lab setup › Analysers** lists the facility's analysers (`/api/v1/lab/instruments`). For each one, staff with
`integrations.lab.connections` (HospitalAdmin) set up its connection in the Connection drawer: a network port the
analyser connects to (with its fixed IP address, which is required), or a COM port on a lab PC whose HC360 lab agent
relays it, with the line settings from the analyser's interface manual. Staff with `integrations.lab.status`
(LabTechnician, Pathologist, HospitalAdmin) see whether each analyser and its agent are connected and how many orders
wait for it. The screen warns when the laboratory gateway is off, and when a network analyser set up without its
address takes results from any device (`openToAnyDevice`; System health warns of it too, `lab.analyser_any_address`,
ASVS V13.2.1). A device that connects to a network analyser's port from an address that is not its IP is refused before
anything it sends is read, and listed with the analyser's status (`status.refusedAddresses`: address, times, first and
last, on every server), in Lab setup and on System health for a day (`lab.analyser_address_refused`). Serial analysers
relayed by an enrolled lab agent and the training analyser have no address to pin and are unchanged. **Bidirectional** on the analyser is the one switch for host queries and order
download; Lab setup › Analysers shows only the signed-in facility's analysers and agents. For training, an analyser's
connection can be the **training analyser (simulator)**: nothing connects, and *Send results* takes a received
sample's results on screen and sends them as that analyser would, so they are checked and released like any analyser's
(see [integrations.md](integrations.md#training-analyser-transport-simulator)).

`IInstrumentResultSink` is implemented by `InstrumentResultSink` (registered in `AddServices`):

* `ReceiveAsync` maps the instrument code + channel (`XN550:HGB` beats a generic `HGB`) to the analyte, finds the tube
  by barcode in the analyser's facility (none for a tube number whose check digit does not match: see *Tube numbers*),
  checks that the patient the analyser named for it, if any, can be the tube's
  (see *Patient identity check* below), receives a collected tube automatically (the other bidirectional analysers
  that run its tests are then sent its order, once a result goes on it), records unverified results with the
  analyser's unit, flags, status and comment, auto-validates when allowed (else stores why not) and raises critical
  alerts. A result that cannot go on an open test is kept (see *Unmatched analyser results*) and the message is
  acknowledged; only an analyser that Lab setup does not have, or has switched off, is refused, and a failure to store
  (the database away) refuses the whole message, so the analyser sends it again and nothing is stored twice.
  Each sample is stored whole or not at all, in a DI scope (so a `DbContext`) of its own that the gateway opens per
  sample, and the sink clears its change tracker when a sample fails, whether by an exception (even from
  `SaveChanges`) or by a refusal: a failed sample stores nothing, the message's other samples are stored, and a later
  save can never write half of it. When the analyser sends the message again, the stored samples change nothing
  (`HoldsReading`) and the failed one is stored. The critical-value alert is looked up and sent after the sample is
  committed: if that fails the sample stays stored (the failure is logged as an error naming the sample), and the
  message is not refused for it.
* `GetOrderForSampleAsync` answers host queries with the channels still pending for the barcode (collected, received or
  in-process tubes of the analyser's facility), and with no order for a tube number whose check digit does not match.
* `GetOrderToSendAsync` builds an order to send unasked: the tests of a received or in-process tube that this analyser
  runs and that are not yet verified, with the UHID, priority, collection time and specimen type. It is called when the
  order is sent, so a test cancelled or resulted meanwhile is left out.
* `GetInstrumentAsync` returns the analyser as Lab setup registers it (facility, active, bidirectional, protocol).

**Unmatched analyser results** (`UnmatchedLabResult`, table `diagnostics.lab_unmatched_results`, facility-scoped). An
analyser result is never acknowledged and lost, nor refused so that the analyser sends it for ever and holds up the
results behind it. One that cannot go on an open test is kept with all the analyser said, and the analyser is
acknowledged:

| Reason | When |
|---|---|
| `NoSampleId` | The analyser named no sample (an ASTM order record without O.3 or O.4, an HL7 order with none of the sample-id fields, results without an order record) |
| `UnknownSample` | No tube of the analyser's facility has the barcode |
| `SampleNotInLab` | The tube is not collected yet, rejected or cancelled |
| `NoMatchingTest` | None of the tube's tests maps any channel the message sent for it (when some do, the others are only logged, as analysers send whole profiles; a channel no test maps at all is listed under *Channels no test maps*) |
| `DiffersFromVerified` | The test is verified and the analyser sent another value, or the same value with another unit, flags, status or comment (a correction, status `C`), or for a result typed in or from another analyser. Only the reading on the test sent again (after a lost acknowledgement) changes nothing |
| `InvalidValue` | The value is not one the test can hold (not a number for a numeric test, not one of its answers, nor one of them as analysers write it) |
| `RepeatedInMessage` | The message gave the test twice, the second time with another value or the same value read otherwise; the first is on the test |
| `Withdrawn` | The analyser withdrew its result (HL7 OBX-11 `W` posted in error, `D` deleted) for a test verified, or released, with its value: the result stands until a person checks it, and reopens or amends it. Never assigned to a test, only discarded |
| `PatientMismatch` | The analyser named another patient for the sample than the tube's: another registered patient's UHID, or no UHID to go by and a name that cannot be the tube patient's (see *Patient identity check*). Every value of the message is kept, and nothing of the tube changes, not even what the message withdraws |
| `MistypedTubeNumber` | The sample id is 10 digits whose last digit, the check digit, does not match the others: a tube number typed on the analyser with a digit wrong or two neighbouring digits swapped (see *Tube numbers*). No tube changes, not even the one whose number it is closest to. Assigned by hand, the result waits for a pathologist with a second held reason, "The analyser sent a tube number whose check digit does not match, so a person chose the tube: … was typed on the analyser." |

**Withdrawn results and results not obtained.** The gateway passes on what an analyser says of a test instead of a
value (`InstrumentResult.Kind`, read from the protocol's status: HL7 OBX-11 `W` and `D` withdraw a result, HL7 and ASTM
`X` could not obtain one; ASTM `W` is a validity warning on a value). A withdrawal clears that analyser's value from a
test not yet verified: the test is pending again, with "… withdrew its result …: run the test again or enter the result
by hand" in `heldReasons`, shown under the test on the result sheet, and the audit trail keeps the value. A verified
value of its own stands, and the withdrawal is kept as `Withdrawn` above; its values kept aside for that sample id on
that channel are discarded with the reason, so none is assigned. A result not obtained is noted the same way on a test
not yet verified. Neither is kept aside as a value, and neither changes anything when sent again or when the analyser
has no value on the test (one typed in, or from another analyser, is left as it is).

The same result sent again for the same sample id (the same channel, value, unit, flags, status, comment and time, as
stored) is kept once; one differing in any of them is kept too, and results without a sample id are each kept, since
two samples' results cannot be told from a resend. **Lab › Unmatched analyser results** lists them, newest first, and the
lab overview and result entry show how many wait. Someone with `lab.results.enter` assigns one to a sample's test (found
by the tube's barcode; not a verified one, which a pathologist reopens first): it goes through result entry, interpreted
and delta-checked, with the analyser's reading and the time it measured the sample (never later than the assignment),
and is never auto-validated, since a person chose where it goes. Or
discards it with a reason (a control run, a duplicate, a rerun on its own tube). Both are audited
(`lab.unmatched.assigned`, `lab.unmatched.discarded`), and the rows keep who did it and when.

**Patient identity check** (`PatientIdentity`, LIS-04). The tube is found by its barcode, so a misread or swapped
barcode would put one patient's values on another's tube. When the analyser also names the sample's patient, that
patient must be able to be the tube's before any result goes on it:

* **What is read.** The gateway's mappers pass on the patient with each sample's results (`InstrumentResultMessage.Patient`,
  see [integrations.md](integrations.md#laboratory-analysers-int-lab)): HL7 PID-3 (the id HC360 assigned, else a
  medical record number no other authority assigned, else the only bare id) and PID-5; ASTM the first of P.3, P.4 and
  P.5 the analyser filled, and P.6. A sample sent under two patients makes two messages, each checked on its own.
* **The UHID decides.** An id is looked up among the registered patients (without spaces, in capitals). The tube
  patient's UHID, or that of a record merged with theirs, is the same patient whatever the name, since names get
  corrected after an order is sent. Another registered patient's UHID is another patient even when the names agree:
  two patients of one name are exactly the mix-up the check is for. An id no registered patient has (the analyser's own
  patient number, a sample, visit or accession number, a placeholder, a typo) says nothing, and the name decides.
* **Names are compared part by part**, only without a UHID to go by: letters only, in capitals, accents and punctuation
  dropped, titles (Mr, Mrs, Dr, Smt, Shri, "Baby of" a newborn) and the placeholders of an empty name field (Unknown,
  None, Patient) left out, in any order. Each part of the name with fewer parts must match a part of its own in the
  other: the same part, an initial of it, or a shortening of it of three letters or more (analysers cut a long name at
  the length of their field); initials written together (`KV`) may be read as separate ones. So `SHARMA^RAVI`,
  `R. Sharma`, `Ravi K Sharma` and `Ravi Kumar Sharm` can all be Ravi Kumar Sharma, while `Ravi Verma` and
  `Meera Sharma` cannot. A name that only lacks parts is not another patient's, nor is one with no part to compare
  (another script than the Latin one, digits only).
* **On a mismatch** every value of the message is kept as `PatientMismatch`, with the tube and its patient on the
  row and a detail naming whom the analyser sent ("EM360 sent sample 000000123 for patient NAN26000999 (VERMA MEERA),
  not the sample's patient Ravi Kumar Sharma (NAN26000123)."); a critical one alerts whoever matches results, as any
  value kept aside does. Nothing of the tube changes: a collected tube is not received, no orders go to other analysers,
  and a result the message withdraws or could not obtain is not applied to the tube's tests either, since it may concern
  another patient's sample (the analyser's values kept aside for that sample id on that channel are still discarded, as
  the analyser withdrew them). The check comes as soon as the tube is found, before whether it is in the lab, so a
  misread barcode that lands on a rejected tube shows as the patient mismatch it is. The analyser is acknowledged, a
  resend is kept once, and the server log gets a warning with the analyser and the barcode only (and the channels of
  anything withdrawn or not obtained), never the names or ids. A message that names no patient (no PID or P record, or
  empty ones), or names one who can be the tube's, is taken as before.
* **Assigning one anyway** (the analyser held stale details, and the tube is right) goes through result entry like
  any unmatched result, and the result waits for a pathologist with a second held reason, "The analyser named another
  patient for the sample:" and the detail, so whoever verifies it sees what was overridden. The audit entry
  `lab.unmatched.assigned` records the reason.

What it can and cannot catch: HC360's own orders give a bidirectional analyser the UHID and name of the tube it scans
(P.3 and P.6, PID-3 and PID-5), and it usually sends those back. A barcode misread on such an analyser therefore comes
back with the patient of the tube the misread barcode belongs to, and passes the check. It catches a mismatch where the
analyser's patient came from somewhere else: typed in at the analyser (an emergency or downtime sample, a
unidirectional analyser), a worklist loaded by rack position, results reassigned on the analyser, a sample number reused
while the analyser still holds the earlier patient. Before an analyser goes live, send it a sample under another
registered patient's UHID and confirm the result waits as *Not this sample's patient*. Then watch how many of each
analyser's results wait so: a steady share from one analyser means it puts something other than the patient's name in
its name field (the ward, the doctor), which is a setting on the analyser to correct, not a run of wrong patients.

**Channels no test maps** (`AnalyserChannel`, table `diagnostics.lab_analyser_channels`, facility-scoped, not in the
data audit: the analyser's own messages, counted on each). Analysers send whole profiles, so a channel that maps a test
the tube did not need is expected and only logged. A channel that no active test in the catalogue maps at all is a
value the analyser measures and no report shows: a new analyser's own codes, an assay loaded on it that Lab setup has
no test for, or a test mapped under another code. For each message, once it is handled, `AnalyserChannelSightings`
notes every channel of the readings that went on no test of the tube (all of them when the message named no known
sample in the lab) that no active test maps, by analyser and channel: first and last sent, how often, the last value
and unit. One statement per message (`INSERT … ON CONFLICT`), after the results are saved; it never fails the message,
and two messages at once only count a channel twice. The first time an analyser sends a channel, holders of
`lab.masters.manage` in its facility get one notification naming every new channel (link: Lab setup › Analysers).
Whether a channel is mapped is worked out when the list is read, so mapping it in a test is all it takes for it to
leave the list (and un-mapping it brings it back). **Lab setup › Analysers** counts the channels to map on each
analyser and lists them with what each last read and the mapping to add to the right test (`H500:RDW-CV`). A mapping
may hold single spaces inside, as some analysers name their tests (`VIT D-25`, `ICHROMA:VIT 25 OH`); a channel whose code
holds characters a mapping cannot (`/`, `:`, a space at an end or two in a row) is said to be unmappable, for the
analyser's engineer to send under another code. Whoever manages the masters can decide that a channel goes on no report (a research
parameter, a flag sent as a channel), with the reason (`IgnoredAnalyserChannel`, audited), and take that back.

**The Yumizen H500's parameters** (Nana Hospitals, H500-1 and H500-2: "Analyser sent all parameter to test code", "The
parameter are commonly used to patient clinical diagnosis"; N6: "PCT-Plateletcrit, PLT – Platelet All parameters are show
patient reports"). The CBC (LAB-CBC) has an analyte for each parameter the H500 reports for a CBC or DIF, and the
analytes' channels are the H500's own codes, so its results go on them as they come:

| H500 code | Analyte | Unit | Adult interval (default, for the lab to review) |
|---|---|---|---|
| WBC, RBC, HGB, HCT, MCV, MCH, MCHC, PLT | TLC, RBC, HB, PCV, MCV, MCH, MCHC, PLT | as before | as before |
| NEU%, LYM%, MON%, EOS%, BAS% | NEUT, LYMPH, MONO, EOS, BASO (which keep NEUT%, LYMPH%, MONO%, EO% and BASO% as second codes) | % | as before |
| IMG% / IMG# | IG / IG-ABS, immature granulocytes | % / 10³/µL | 0.0 - 0.6 / 0.00 - 0.06 |
| NEU#, LYM#, MON#, EOS#, BAS# | NEUT-ABS, LYMPH-ABS, MONO-ABS, EOS-ABS, BASO-ABS, absolute counts | 10³/µL | 2.00 - 7.00, 1.00 - 3.00, 0.20 - 1.00, 0.02 - 0.50, 0.02 - 0.10 |
| RDW-CV / RDW-SD | RDW-CV / RDW-SD | % / fL | 11.6 - 14.0 / 39.0 - 46.0 |
| MPV, PCT, PDW, P-LCR | MPV, PCT (plateletcrit), PDW, P-LCR | fL, %, fL, % | 8.6 - 15.5, 0.150 - 0.620, 8.3 - 25.0, 11.9 - 66.9 |

The intervals are adults' only (a child's result prints without one rather than against an adult's), from Dacie and
Lewis Practical Haematology (12th ed., 2017) for the absolute counts and RDW, Sachdev et al. 2014 (945 healthy Indian
adults, doi:10.4103/0377-4929.134676) for the platelet indices, and Monteiro et al. 2021 (doi:10.7754/Clin.Lab.2020.200439)
for the immature granulocytes; the code comments name them. The lab enters its own, by sex (N3). The platelet indices were
measured on a Sysmex: check them, and PDW's unit (the H500 may send it in %), against HORIBA's intervals for the H500. The
H500's research-use parameters (ALY#/%, LIC#/%, MIC, MAC, and the others it sends with research output on) and its large
platelet count (P-LCC, for which no adult interval was found to cite) go on no report: Lab setup › Analysers lists them
among the channels no test maps, where the lab ignores them, or maps them to a test it adds. HORIBA writes the counts'
unit `1E03/mm3` (`1E06/mm3` for red cells) and cell volumes in `µm3`: both read as the tests' units (10³/µL, 10⁶/µL, fL),
so they hold no result back from auto-validation.

On a database seeded before these analytes, the seeder adds them to the CBC it has, each after the analyte the seed puts
before it (the CBC's own analytes keep their order): the lab cannot have taken out an analyte it never had. In the same
run, once (`DiagnosticsSeeder.ChannelsAdded`, when it creates `NEUT-ABS`), the analytes it has get the codes they gained
since: the differential's H500 codes (NEU%, LYM%, MON%, EOS%, BAS%) before their own, as the H500's host queries ask
for a test's first code, and the names of vitamin D on LAB-VITD. A code a test maps already (plainly or as an
analyser's own) or that the lab ignored is left out, and a code the lab takes off a test later is never put back.

**Order download** (`AnalyserOrders`, LIS-04). In the same unit of work as the change, Diagnostics adds one
`lab.analyser.order` outbox message (`InstrumentOrderRequest`: barcode, action, analysers with channel codes), so
nothing is sent unless the change is saved:

| Change | Action | Analysers told |
|---|---|---|
| A tube is received at the lab counter, or automatically by an analyser's results | `New` | Every active bidirectional analyser of the tube's facility that runs one of its tests, except the analyser whose results received it |
| A verified result is reopened (rerun) | `Rerun` | Those that run that test, for a tube still in the lab |
| A test is cancelled, or a received tube is rejected | `Cancel` | Those that run the tests, for a tube that reached the lab (the recollection is ordered when it arrives) |

`AnalyserRouting` decides who runs what: an analyser runs an analyte when the test maps the analyser's own channel
(`INSTR:CH`), or maps a plain code (`CH`) and the analyser works on the tube's bench. Plain codes are never sent to an
analyser on another bench, so a haematology analyser is not sent a chemistry order because both use plain codes. Host
queries still accept plain codes from any bench, because there the analyser already holds the tube.
