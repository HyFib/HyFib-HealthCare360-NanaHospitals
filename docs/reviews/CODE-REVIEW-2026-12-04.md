# End-to-end code review, 4 December 2026

Risk-driven review of HC360 at `6ecb348f`. Claude only, no Codex (the user's choice): 13 agents ran in four stages, then the
session checked the highest-severity results by hand.

_Added on 5 December 2026:_ main fixed these findings (see "Still open after the fixes", at the end).
[FIXES-2026-12-05.md](FIXES-2026-12-05.md) reports what was added on top for the seven that the functional test
reproduced: the rules decided on 5 December for medication-safety-4 and -6, stricter checks for medication-safety-1 and
-3, two gaps of platform-integrity-1, and a test of the class behind diagnostics-03.

## How it was done

1. **Risk map.** Five risk areas were chosen by harm and by where `fix:` commits clustered in the last 12 months: medication
   safety, diagnostics, finance (billing and payroll), authorization and privacy, and platform and data integrity.
2. **Baseline.** Release build with analyzers, NuGet and pnpm audits, typecheck, lint, every unit test project, and a
   regression check of the three earlier reports in this folder.
3. **Trace.** One reviewer per area followed 5 or 6 high-risk flows from the React form to the API endpoint, authorization,
   service, EF mapping and migration.
4. **Adversarial verification.** A second, independent reviewer tried to refute each finding by looking for guards
   elsewhere in the stack. It refuted none but lowered 8 severities, so a test that fails was required as proof. The
   session also read the code for both high findings and for finance-01 and diagnostics-01.
5. **Proof.** For each confirmed critical, high or medium finding, a regression test was added that fails on the current
   code for the stated reason. The tests are committed on this branch **without fixes**, so the affected test projects
   are red until each defect is fixed.

## Findings

Severity is the value after verification. "Test" is the regression test that fails today.

### High

| ID | Defect | Where | Test |
|---|---|---|---|
| medication-safety-1 | The dose parser reads `"1,500 mg"` as **1 tablet** and `"15 mg/kg"` as **15 mg**. The regex is anchored at the start with an optional unit, so it stops at the comma or the slash. The maximum-daily-dose check then passes overdoses silently ("checks passed"), including paediatric mg/kg doses. It should return null (dose not verified) instead of guessing. | `Modules.Clinical/Domain/Safety/DoseCalculator.cs:32` | `DoseCalculatorTests` (2 tests), `PrescriptionSafetyCheckerTests.Medication_safety_1_*` |
| medication-safety-4 | Two paths get a medicine to an in-patient with **no allergy or interaction check**: a nurse types an extra dose on the MAR with no order (`MarService.AddAdHocAsync`), or an IP ward indent or direct issue is raised without a prescription. Amoxicillin is charted as given to a patient with a recorded penicillin anaphylaxis. | `Modules.Pharmacy/Services/InpatientPharmacyService.cs:133`, `Modules.Inpatient/Services/MarService.cs:770-833` | `ExpiredBatchDoseTests.Medication_safety_4_*` |
| platform-integrity-1 | The patient merge does not re-point **`EmergencyCase`, the MLC register, wound certificates or IDSP notifiable cases**. The Clinical handler moves 19 entity types, but none of these, and no other module handles them. Results: an ER death stays on the merged-away UHID, so the survivor stays "alive" for bookings and dispensing. Sexual-assault confidentiality is not applied to the surviving record, and MLC intimations drop out of the medico-legal record. | `Modules.Clinical/Services/Handlers/PatientsMergedHandler.cs:18-36` | `EmergencyDepartureTests.Platform_integrity_1_*` |

### Medium

| ID | Defect | Where | Test |
|---|---|---|---|
| medication-safety-2 | SOS and PRN lines skip the maximum-daily-dose check when the limit is a minimum interval. `DoseCheck.DailyMgByComponent` calls `DosesPerDay` without `minIntervalHours`, and `SafetyDrug` has no field to carry it. | `Modules.Clinical/Services/PrescriptionSafetyService.cs:109`, `DoseCheck.cs:93-95` | `PrescriptionSafetyCheckerTests.Medication_safety_2_*` |
| medication-safety-3 | Ad-hoc extra doses of non-PRN orders (weekly, "as directed", Q48H) have no interval or count limit. **Weekly methotrexate can be charted daily.** `PrnRefusalAsync` returns null unless the order is when-required. | `Modules.Inpatient/Services/MarService.cs:780`, `:670-673` | `PrnLimitsTests.Medication_safety_3_*`, `ExpiredBatchDoseTests.Medication_safety_3_*` |
| medication-safety-5 | The MAR checks only batch expiry. A batch that is recalled, blocked or on cold-chain hold after it reached the ward is still charted as given. `IsRecalled`, `IsBlocked` and `ColdChainHoldReason` are enforced only at store issue. | `Modules.Inpatient/Services/MarService.cs:702-731` | `ExpiredBatchDoseTests.Medication_safety_5_*` |
| medication-safety-6 | A scheduled dose can be charted as given hours before its slot (only antibiotics have a window), or backdated with no limit. Backdating also bypasses the expiry check. | `Modules.Inpatient/Domain/Medication.cs:544-547` | `MedicationTests.Medication_safety_6_*` |
| diagnostics-01 | The alert for an unmatched critical analyser result shows a **restricted patient's name, UHID and value** to every user with `LabResultsEnter`. The patient-mismatch `Detail` text names the sample's patient. `WithoutSamplePatient` already redacts that text for the list (commit 9df87b0c), but the alert path does not call it. | `Modules.Diagnostics/Services/CriticalValueNotifier.cs:143-160` | `DiagnosticsWorkListPrivacyTests.Diagnostics_01_*` |
| diagnostics-02 | Critical-value in-app alerts to verifiers name restricted and sensitive-category patients with the value (`Describe` returns "FullName (Uhid)"). | `CriticalValueNotifier.cs:48`, `:100`, `:120` | `DiagnosticsWorkListPrivacyTests.Diagnostics_02_*` |
| diagnostics-03 | Lab result **Enter, Verify and Reopen** skip `PatientAccessGuard`, which `Sheet` applies. A user refused the VIP sheet can still enter results and read the response. | `Modules.Diagnostics/Features/LabResults/LabResultEndpoints.cs:150-157` | `DiagnosticReportGuardTests.Diagnostics_03_*` |
| diagnostics-04 | The delta check ignores history kept under a merged duplicate record, so a wrong-patient tube can be auto-validated or bulk-verified with no delta warning. | `Modules.Diagnostics/Services/ResultEvaluator.cs:31`, `:48-50`, `:77` | `DiagnosticsMergeTests.Diagnostics_04_*` |
| authz-privacy-01 | The pharmacy recall trace returns restricted patients' **full names and unmasked phone numbers** to any holder of `PharmacyPermissions.Registers`. No `PatientAccessGuard` or contact masking is applied. | `Modules.Pharmacy/Features/Registers/RecallTraceEndpoints.cs:74-180` | `StoreControlsTests.Authz_privacy_01_*` |
| platform-integrity-2 | Merge approval returns **500** (a unique violation on `ux_dialysis_sessions_patient_slot`) when both records have a completed or in-progress dialysis session in the same shift. The duplicate then cannot be merged. | `Modules.SpecialtyCare/Services/PatientMergeHandler.cs:51-59` | `AuditedChangeTests.Platform_integrity_2_*` |
| finance-01 | Attendance recompute reads the closed payroll months **once**, at the start of a long compute (`AttendanceService.cs:31`). It never takes `PayrollRunLocks.LockMonthsAsync`. A payroll approved while the compute runs is then paid on loss-of-pay figures that differ from the attendance register. The session confirmed in the code that this is a race window: a month that is already closed is skipped. | `Modules.HR/Services/AttendanceService.cs:31`, `:120-128` | None. It needs a deterministic two-connection race, so it was not written. |

### Low (confirmed, no test written)

- **diagnostics-05:** the delta-check history is capped at 1000 rows across the whole batch before grouping, so some results
  silently lose their previous value (`ResultEvaluator.cs:24`, `:48-54`).
- **diagnostics-06:** an HL7 `SN` value `^2^+` (2+) is imported as `2` (`Integrations/Laboratory/Hl7/Hl7ResultMapper.cs:121-126`).
- **finance-02:** an approved payroll whose bank file has been downloaded can be reopened, re-approved and exported again.
  Nothing records the export (`Modules.HR/Domain/PayrollRun.cs:146-160`, `PayrollService.cs:338-379`).
- **authz-privacy-02:** staff withdrawal of a consent-manager artefact skips the restricted-record guard
  (`Modules.Privacy/Features/Dpdp/DpdpEndpoints.cs:78-80`).
- **authz-privacy-03:** the DSAR start, verify, assign, notes, corrections and close endpoints skip the guard that Get, Assess
  and Erase apply (`Modules.Privacy/Features/Requests/RequestEndpoints.cs:25-50`).
- **platform-integrity-3:** editing the ABHA number skips the registration locks, and `ix_patients_abha_number_index` is not
  unique, so two UHIDs can hold one ABHA (`Modules.Patients/Services/PatientRegistrationService.cs:267`).
- **platform-integrity-4:** the three "still open" items in `OUTBOX-IDEMPOTENCY-2026-11-25.md` are still open: an SMS or
  WhatsApp message can be resent, in-app alerts can be duplicated, and there is no idle-in-transaction bound.

## Patterns behind the findings

- **Restricted-record checks are added endpoint by endpoint, so sibling endpoints get missed** (diagnostics-01/02/03,
  authz-privacy-01/02/03). The most recent fix, 9df87b0c, covered the unmatched list but not the alert built from the same
  row. A route-level filter, or an architecture test that fails when a `PatientId`-bearing endpoint has no
  `PatientAccessGuard`, would close the whole class.
- **The merge handlers list entities by hand** (platform-integrity-1/2, diagnostics-04). An architecture test that lists every
  entity type with a `PatientId` and checks each is re-pointed by some `IDomainEventHandler<PatientsMerged>`, or explicitly
  exempted, would stop the next new entity from being missed.
- **Medication-safety checks run at prescribing, but not on every path that leads to administration** (medication-safety-3/4/5/6).

## Baseline

- **Build:** Release build is clean (0 warnings with `TreatWarningsAsErrors` and `AnalysisModeSecurity=All`). The sandbox
  needed `-p:EnableWindowsTargeting=true` for the Desktop projects.
- **Dependencies:** no vulnerable NuGet packages (`dotnet list package --vulnerable --include-transitive`) and no known pnpm
  vulnerabilities (`pnpm audit --prod`).
- **Web:** typecheck passes. Lint has 0 errors and 7 `react-refresh/only-export-components` warnings.
- **.NET unit tests:** all 18 module projects, Platform, Architecture, Integrations, LabAgent and Setup were run. There were
  about 45 failures, all attributed to the environment:
  - 20 are double-to-decimal `[Theory]` data mismatches. The tests target net10, but only the .NET 11 runtime was available,
    so they ran with roll-forward. Re-run them on net10 to confirm. Either way, double literals that feed decimal money
    assertions are fragile; `GstCalculatorTests.Invoice_totals_round_to_the_rupee` (`-0.48999999999999488`) deserves a look.
  - 25 are Windows-only APIs (DPAPI, ACLs) in LabAgent and Setup.
- **Incomplete:** the staff-app vitest suite (468 files) and the full integration suite did not finish within the 15-minute
  limit on 4 cores. No failures were seen before the cutoff.
- **Earlier reports:** of the 15 P0 items in GAP-REVIEW-2026-11-21, about 8 are fixed and 3 partly fixed. Three are still
  open: P0-2 (net10 on SDK 11 pin), P0-5 (HR credential gating of prescribing and rostering, not found) and P0-15
  (department switches). All the GAP-REVIEW-2026-11-28 D, R and E items have code. Most P1 and P2 items were not
  re-traced.

## Not covered

The reviewers named these as out of reach. Use them as the scope of the next review:

- OT anaesthesia drug charting
- NDPS controlled-drug register balances under concurrency
- OP sale returns and `SaleAdjustmentService`
- FHIR/SMART patient-scope confinement
- audit-chain tamper evidence
- refresh-token reuse detection
- Tally, GST-return and e-invoice rounding
- gateway reconciliation and chargebacks
- the staff React forms and their Zod schemas for lab, registration and scheduling
- Quartz jobs and backup/restore argument handling

## Still open after the fixes (5 December 2026)

The findings above are fixed on branch `hyfib/kind-archimedes-q5m5h6`, each with a test that fails without its fix. These
items remain:

- **Double-to-decimal casts in product code.** On the .NET 11 runtime a double converts to the decimal of its exact binary
  value (`(decimal)101.3` is `101.29999999999999715782905696`); .NET 10 rounded to 15 significant digits. The tests now read
  their data through `tests/Shared/ExactDecimal.cs`, but 21 product casts remain, for example `ReportBuilding.Round1`,
  `ReportShaping` (line 134, not rounded at all), `Depreciation`, `DowntimeEndpoints`, `Feedback.Average`. Under .NET 11 a
  midpoint such as 2.45 would round down instead of up, and a report cell could print 28 digits. The product runs on .NET 10,
  so nothing is wrong today. Before any move to .NET 11: route these through one helper and add an architecture test that
  forbids `decimal.op_Explicit(double)`, `Convert.ToDecimal(double)` and `new decimal(double)` in product IL.
- **A retention run stopped at shutdown never finishes.** `RetentionService.RunAsync` saves its run record at the start and
  its end time and summary audit at the end, with the job's stopping token. When the host stops mid-run, the final save is
  cancelled: the run keeps `FinishedAt = null` and has no `privacy.retention.run` audit entry. Each batch removed is still
  audited, and nothing waits on an unfinished run. EF Core logs the cancelled commit as "An error occurred using a
  transaction" (event 20205) without the exception; the integration tests show it about one run in three, when a short test
  ends while the job's start-up run is going. Possible fix: on cancellation, save the end time and "stopped while the
  server shut down" with `CancellationToken.None`.
- **A second source of the same log line is unidentified.** One occurrence on 4 December was at 01:47 IST, before the
  retention job's 02:00 start, so another background job cancelled at shutdown the same way is the likely source. Not traced.
- **Windows-only tests not run here.** The two LabAgent failures are DPAPI (`ProtectedData`), Windows-only by design. The
  Desktop tests target Windows and do not build on Linux; the change to `PrinterSetupTests.cs` (one cast replaced with
  `ExactDecimal.From`) was checked by reading only. CI on Windows is the check for both.
- **Merge decisions to confirm.** When both records have a data protection nominee, or both have a verified guardian
  consent, the record kept's stands and the duplicate's stays with the duplicate, with a warning audit
  (`privacy.records_moved`) for the data protection officer. The keep reasons in each module's `*PatientMergeMap.cs` (166
  columns) are worth a review by the module owners.
- **Suites not run in full.** Only the integration test classes touching the changes were run (about 140 tests), plus
  every .NET unit and architecture test project that builds on Linux. The full integration suite and the staff-app vitest
  suite were not run here; CI is the check.
