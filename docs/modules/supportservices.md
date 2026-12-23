# Support Services module (`supportservices`)

CSSD (sterile instrument supply with recall by load), dietary (diet orders, ward-wise meal plans, kitchen production,
delivery tracking, optional diet charges), the canteen (POS with GST, staff credit with payroll deduction, food ordered
from a QR card at the bed and charged to the stay), bio-medical waste, the mortuary, the ambulance fleet, linen and
laundry, and housekeeping beyond the bed turnaround.
SRS **CSSD-01..05**, **DIET-01..05**, **CAN-01..05**. Maker-checker: a canteen bill's cancellation and an ambulance
trip's waiver wait for a second person (see *Second person* below).

Project: `src/server/Modules/HyFib.HealthCare360.Modules.SupportServices` (references Patients and Inpatient — layer 6 → 5,
for the admission's current ward and bed). Schema `supportservices`.
Tests: `tests/Modules/HyFib.HealthCare360.Modules.SupportServices.Tests` (223 unit tests; the CSSD biological monitoring
in `SterilizerMonitoringTests`, food ordered from the beds in `RoomOrderTests`), and in `tests/HyFib.HealthCare360.IntegrationTests` `DietChargeTests` (diet charges on the
IP bill with the setting on, and none with it off), `CanteenCancellationApprovalTests`, `RoomFoodOrderTests` (a bed's QR
card ordered from without signing in, delivered and charged to the IP bill; a card renewed, retired or on an empty bed),
`AmbulanceWaiverApprovalTests`,
`BioMedicalWasteTests`, `HousekeepingTests` and `CssdBiologicalMonitoringTests` (a failed BI's look-back recall through the
API; an implant load held for its BI and released early; requalification only by empty BI test cycles run after the
failure, and no BI result on a load the look-back failed; a new sterilizer name's qualification; two facilities with a
sterilizer of one name; a released load with an invalid cycle record recalling its own packs; a BI unread past the longest
incubation; a release racing a failed BI on the sterilizer's lock; the CSSD tests that load a sterilizer qualify it first,
`CssdSterilizers`); screen tests in
`src/web/apps/staff/src/modules/housekeeping/supportServices.test.tsx`, `src/web/apps/staff/src/modules/cssd/*.test.tsx` and
`src/web/apps/staff/src/modules/canteen/roomOrders.test.tsx` (the room orders board and the bed QR codes), and the portal's
bed ordering page in `src/web/apps/portal/src/modules/roomOrder/roomOrder.test.tsx`.

## Permissions

| Permission | Purpose | Default roles |
|---|---|---|
| `cssd.read` | View sets, wash cycles, loads, packs, issues, reports | CssdTechnician, Nurse, OtCoordinator, QualityManager, HospitalAdmin |
| `cssd.requests` | Request sterile sets; record packs used on patients | Nurse, OtCoordinator, CssdTechnician, HospitalAdmin |
| `cssd.process` | Soiled receipts, wash cycles, loads, issues | CssdTechnician, HospitalAdmin |
| `cssd.release` | Release loads (early, on a clinical reason, when the biological indicator rules hold one), record biological indicators (triggers recalls); told of a BI unread past the longest incubation | CssdTechnician, HospitalAdmin |
| `cssd.recalls` | Receive recall/discrepancy alerts; acknowledge recalled packs | CssdTechnician, OtCoordinator, Nurse, QualityManager, HospitalAdmin |
| `cssd.masters.manage` | Instrument sets and count sheets | CssdTechnician, HospitalAdmin |
| `dietary.orders.read` | Diet orders and ward meal plans | Dietitian, Nurse, Doctor, CanteenManager, HospitalAdmin, Billing |
| `dietary.orders.manage` | Write, stop, review diet orders | Doctor, Dietitian, Nurse |
| `dietary.meals.manage` | Generate plans, production list, record deliveries | Dietitian, CanteenManager, Nurse, HospitalAdmin |
| `dietary.masters.manage` | Diet master | Dietitian, HospitalAdmin |
| `canteen.sales.create` | POS billing, staff credit repayments | CanteenManager |
| `canteen.sales.cancel` | Ask for today's bills to be cancelled | CanteenManager, HospitalAdmin |
| `canteen.cancellations.approve` | Approve a bill's cancellation another asked for, never one's own sale (the money goes back) | CanteenManager, Accountant, HospitalAdmin |
| `canteen.menu.manage` | Menu, prices, stock | CanteenManager, HospitalAdmin |
| `canteen.reports.read` | Sales reports | CanteenManager, HospitalAdmin, Accountant |
| `canteen.credit.manage` | Staff credit balances, statements, payroll export and settlement | CanteenManager, HrManager, HospitalAdmin |
| `canteen.roomqr.manage` | Make, print, renew and retire the food-ordering QR codes at the beds | HospitalAdmin |
| `canteen.roomorders.manage` | The room orders board: take on, send out, hand over at the bed (charges the stay) and cancel food ordered from the beds | CanteenManager, HospitalAdmin |
| `bmw.record` | Weigh and bar-code bags of bio-medical waste where it is generated | Nurse, LabTechnician, CssdTechnician, OtCoordinator, QualityManager, HospitalAdmin |
| `bmw.manage` | Hand waste over to the treatment facility, the register and the annual report (Form IV) | QualityManager, HospitalAdmin |
| `mortuary.manage` | Receive and release bodies, the mortuary register and the release slip | Nurse, HospitalAdmin |
| `mortuary.configure` | Set up the cold-storage slots | HospitalAdmin |
| `ambulance.dispatch` | Take ambulance calls, send vehicles and record each trip; the trip log | FrontOffice, Nurse, HospitalAdmin |
| `ambulance.waivers.approve` | Approve the waiver of a completed trip's charge another asked for | Accountant, HospitalAdmin |
| `ambulance.fleet` | Keep the ambulance fleet and its certificates | HospitalAdmin |
| `linen.ward` | Send a ward's soiled linen to the laundry and report what it has lost | Nurse, HospitalAdmin |
| `linen.manage` | Issue, receive, wash and condemn linen; ward par levels; the linen list | StoreKeeper, HospitalAdmin |
| `housekeeping.request` | Ask for a spill, terminal or routine cleaning | Nurse, Doctor, HospitalAdmin |
| `housekeeping.work` | Do the scheduled and asked-for cleaning against the checklists | Nurse, HospitalAdmin |
| `housekeeping.verify` | Verify cleaning someone else did; the housekeeping report | Nurse, QualityManager, HospitalAdmin |
| `housekeeping.manage` | The areas cleaned on a schedule, their frequency and checklists | QualityManager, HospitalAdmin |

HC360 has no housekeeping role: a hospital gives its housekeeping staff a role holding `housekeeping.work`, and its
supervisors one holding `housekeeping.verify`.

## CSSD — `/api/v1/cssd`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/sets?includeInactive&search` | `cssd.read` or `cssd.requests` | → `InstrumentSetDto[]` (method, shelfLifeDays, isImplantSet, count sheet `items`, instrumentCount, packsAvailable) |
| GET | `/sets/{id}` | same | → `InstrumentSetDto` |
| POST | `/sets` | `cssd.masters.manage` | `SaveInstrumentSetRequest` (code, name, category, ownerDepartmentId, method Steam/EthyleneOxide/Plasma, shelfLifeDays, isImplantSet, items[name, quantity]) → 201. `isImplantSet`: the set holds implants, so every load with a pack of it is an implant load; omitted, a new set is not one |
| PUT | `/sets/{id}` | `cssd.masters.manage` | `SaveInstrumentSetRequest` (+`version`) → 204. Saving replaces the count sheet; the set's audit event lists it as it was and as it is (`items`) |
| GET | `/requests?status&departmentId&openOnly` | `cssd.read` or `cssd.requests` | → `CssdRequestDto[]` (urgent first) |
| POST | `/requests` | `cssd.requests` | `CreateCssdRequestRequest` (departmentId, requiredBy, priority, lines[setId, quantity]) → 201 `CssdRequestDto` (urgent requests alert CSSD) |
| POST | `/requests/{id}/cancel` | `cssd.requests` | `CancelCssdRequestRequest` → 204 while the request is open or part issued (packs already issued stay issued); 422 `cssd.request_closed` once it is issued or cancelled |
| GET | `/receipts?from&to&discrepanciesOnly` | `cssd.read` | → `SoiledReceiptDto[]` |
| POST | `/receipts` | `cssd.process` | `ReceiveSoiledRequest` (departmentId, lines[setId, setIssueId?, counts[itemName, received, damaged]]) → 201 `SoiledReceiptDto` (count check; discrepancies alert `cssd.recalls` holders) |
| GET | `/packs?setId&status&expiringWithinDays` | `cssd.read` or `cssd.process` | → `SterilePackDto[]` (available by default, soonest expiry first) |
| GET | `/issues?departmentId&loadId&openRecalls` (paged) | `cssd.read` or `cssd.recalls` | → `PagedResult<SetIssueDto>` |
| POST | `/issues` | `cssd.process` | `IssuePacksRequest` (departmentId, cssdRequestId?, issuedToName, packIds ≤ 100) → `SetIssueDto[]` (expired/unreleased/recalled packs refused, and with them the whole issue; 409 `cssd.pack_taken` if a pack was issued concurrently). A `cssdRequestId` must be an open or part-issued request of the same department (400 otherwise). Each pack counts towards its set's line until the line is filled, so the request goes Open → PartiallyIssued → Issued; a pack beyond the line, or of a set not asked for, is issued to the department but not counted. The request's version guards its line counts: a counter issuing against it while another does gets 409 `cssd.request_changed` and scans again, so no pack goes uncounted (`CssdRequestTests`, `CssdRequestIssueTests`) |
| POST | `/issues/{id}/use` | `cssd.requests` or `cssd.process` | `RecordPackUseRequest` (patientId, usedAt) → 204 (traceability) |
| POST | `/issues/{id}/acknowledge-recall` | `cssd.recalls` | `AcknowledgeRecallRequest` (action) → 204 |
| GET | `/reports/summary?from&to` | `cssd.read` | → `CssdSummary` (loads, released, failed, failure rate, BI pending, by method, packs issued, open requests, discrepancy receipts, open recalls, stock by set, expiring ≤ 2 days) |

### Wash cycles — `/api/v1/cssd/wash-cycles`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?status&setId&from&to&search` (paged) | `cssd.read` or `cssd.process` | → `PagedResult<WashCycleListItem>` (`setId`: cycles that washed that set, as the load dialog offers them) |
| GET | `/{id}` | same | → `WashCycleDto` (printout, A0, inspection, trays, and the packs made from them with their load) |
| POST | `/` | `cssd.process` | `StartWashCycleRequest` (washerName, program, operatorName, notes, trays[setId, quantity] ≤ 200) → 201 `WashCycleDto` (`{FAC}CW{YY}{SEQ:6}`) |
| POST | `/{id}/complete` | `cssd.process` | `CompleteWashCycleRequest` (temperatureC, holdMinutes, inspectedClean) → `WashCycleDto` |
| POST | `/{id}/abort` | `cssd.process` | `AbortWashCycleRequest` (reason) → `WashCycleDto` |

**Wash cycles (CSSD-04).** Trays received soiled go through a washer-disinfector before they are packed. A cycle is
Running until its result is recorded from the washer's printout: the temperature held during thermal disinfection and
for how long, and whether the trays were clean on inspection. It passes when the disinfection reaches A0 3000
(ISO 15883-1: each second counts 10^((T − 80) / 10), so 90 °C held for 5 minutes gives 3000) and the trays are clean;
otherwise, or when the operator aborts it, it fails and the trays are washed again in a new cycle. A sterilizer load
may name, for each set, the passed cycle its trays were washed in. The load is refused when that cycle has not passed
(`cssd.wash_not_passed`), did not wash the set (`cssd.wash_set_mismatch`), or has fewer trays of the set left than the
load packs (`cssd.wash_trays_used`): each tray washed makes one pack, and only the packs of a load that failed before
release (Reprocess) are packed again from the same cycle. Loads naming the same cycle take turns, so two loads saved
together cannot both pack its last tray. Each pack keeps the link, so a pack traces back through its load to its wash,
and a wash cycle lists the packs made from its trays. Naming the wash cycle is optional.

### Sterilizer loads — `/api/v1/cssd/loads`, sterilizers — `/api/v1/cssd/sterilizers`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?status&method&biologicalPending&from&to&search` (paged) | `cssd.read` or `cssd.process` | → `PagedResult<LoadListItem>` (carriesBiologicalIndicator, null for a load made before HC360 recorded it; earlyRelease, recalledByLoadId); `biologicalPending`: loads with a BI in them whose BI is still to be read, and loads made before that was recorded whose BI is unread, as the list showed them then |
| GET | `/{id}` | same | → `LoadDto` (parameters, indicators, class5Integrator, packs with expiry and releasedEarly, carriesBiologicalIndicator, earlyRelease and earlyReleaseReason, recalledByLoadId and recalledByCycleNumber, `hold`: why a completed load cannot be released now (code, message, canReleaseEarly, earlyReleaseNeedsIntegrator), `sterilizer`: its sterilizer's status, `loadsRecalledInLookBack`: the loads its failed BI failed or recalled) |
| GET | `/{id}/recall` | `cssd.read` or `cssd.recalls` | → `RecallReport` (every issue of the load with department, status, patient, acknowledgement; for a load whose BI failed, `loads` and `issues` take in every load its look-back recalled; a load recalled by another's look-back names it, `recalledByLoadId`). `recallRequired`: the load failed after release, or its failed BI (an empty BI test cycle's too) failed or recalled other loads |
| POST | `/` | `cssd.process` | `CreateLoadRequest` (sterilizerName, method, program, containsImplants, operatorName, packs[setId, quantity, washCycleId?] ≤ 200, carriesBiologicalIndicator; sets must match the method; a named wash cycle must have passed and washed at least that many trays of the set not yet packed) → 201 `LoadDto`; packs numbered `{cycle}-001…` and linked to their wash cycle. An implant set in the load makes it an implant load whatever `containsImplants` says; an implant load must carry a BI (422 `cssd.implant_needs_bi`); no packs is a BI test cycle, which must carry a BI (400, or 422 `cssd.load_empty`); a sterilizer out of use takes nothing else (422 `cssd.sterilizer_out_of_use`), nor one with no passed empty BI test cycle on record (422 `cssd.sterilizer_not_qualified`). 422 `facility.required` without a selected facility |
| POST | `/{id}/start` | `cssd.process` | → `LoadDto`; 422 `cssd.sterilizer_out_of_use` or `cssd.sterilizer_not_qualified` for a load with packs while its sterilizer takes only empty BI test cycles; 422 `cssd.sterilizer_running` while another cycle of the same sterilizer is running (a sterilizer runs one cycle at a time); 422 `facility.required` without a selected facility |
| POST | `/{id}/complete` | `cssd.process` | `CompleteLoadRequest` (temperatureC, pressureKpa, exposureMinutes, chemicalIndicator, class5Integrator?) → `LoadDto`; out-of-range parameters, a failed CI or a failed Class 5 integrator fail the load at once |
| POST | `/{id}/release` | `cssd.release` | → `LoadDto` (packs dated release date + shelf life); 422 with the hold's code while the load is held: `cssd.implant_quarantine`, `cssd.bi_overdue` or `cssd.load_in_lookback`; `cssd.test_cycle` for a BI test cycle (nothing to release); `facility.required` without a selected facility |
| POST | `/{id}/release-early` | `cssd.release` | `EarlyReleaseRequest` (reason, at least 10 characters) → `LoadDto`, the load and its packs marked as released early, audited `cssd.release_early` at Critical. Only a held load (422 `cssd.not_held`); an implant load only when it carries its BI and a Class 5 integrator recorded as passed (422 `cssd.integrator_not_passed`; one without a BI, 422 `cssd.implant_quarantine`: abort it and run it again with one); never a load in a look-back (422 `cssd.load_in_lookback`); `facility.required` without a selected facility |
| POST | `/{id}/biological-indicator` | `cssd.release` | `BiologicalIndicatorRequest` (result, lot) → `LoadDto`; a failure in a valid cycle recalls every load of the sterilizer at the load's facility since its last passing BI (see below); a failure on a released load whose cycle record does not show a valid cycle recalls that load's own packs. 422 `cssd.bi_load_in_lookback` for a load another's look-back failed (its result is never recorded, nor counted); `facility.required` without a selected facility |
| POST | `/{id}/abort` | `cssd.process` | `FailLoadRequest` (reason) → `LoadDto` (a completed BI test cycle once a load of its sterilizer went out after it: 422 `cssd.test_cycle_relied_on`) |
| GET | `/api/v1/cssd/sterilizers` | `cssd.read` or `cssd.process` | → `SterilizerStatusDto[]`, the selected facility's sterilizers (none without one): name, key, method, lastLoadedAt, lastBiTest, biTestDue (a load without a BI started now would be held), outOfUse (failedLoadId, failedCycleNumber, failedAt, passes so far and passesNeeded, message; failedLoadId null: no passed empty BI test cycle on record yet), the facility's biIntervalDays, requalificationPasses and biMaxIncubationHours |

Load states: Loaded → Running → Completed → Released, or Failed. Validated minimums: steam 121 °C/15 min, 126 °C/10 min,
134 °C/3 min (≤ 138 °C); ethylene oxide 37–63 °C ≥ 60 min; plasma 40–60 °C ≥ 24 min.

**Biological monitoring (CSSD-04/05; AAMI ST79, NABH).** Each load names its sterilizer by a typed name; the server tells
loads of one sterilizer by the name's letters and digits in capitals (`sterilizer_key`, computed by the database), so
"Autoclave 1" and "autoclave-1" are one sterilizer, and by the load's facility: two facilities' sterilizers of one name are
two sterilizers, whatever facility the caller is in (none, for a Super Administrator signed in to no facility). A *BI test
cycle* is a load with a biological indicator (BI) in it (`carriesBiologicalIndicator`, or any load a BI result is recorded
for); its BI tests the sterilizer only when the cycle ran within its validated parameters with its chemical indicator (and
integrator) passed. An *empty* BI test cycle (no packs) is the only one that qualifies or requalifies a sterilizer.
0. *Qualification.* A sterilizer with no passed empty BI test cycle on record (a name no load has used yet, a new spelling
   of one such as "Autoclave 01" for "Autoclave 1", or any sterilizer after the upgrade that brought this) takes only an
   empty BI test cycle until one passes (422 `cssd.sterilizer_not_qualified`), as ST79 expects of a sterilizer new to
   service. The load dialog says so and makes the load an empty BI test cycle.
1. *Implant loads.* A load is an implant load when any set in it is an implant set (`InstrumentSet.isImplantSet`), or the
   operator marks it so; the operator can mark one, never unmark one its contents make so (a set made an implant set later
   makes the load one at release). An implant load carries a BI and is released only once that BI passes. A save of a set
   (PUT) that leaves `isImplantSet` out keeps the set's flag; unmarking an implant set needs `implantUnmarkReason` (at least
   10 characters; 422 `cssd.implant_unmark_reason`) and is audited `cssd.implant_set_unmarked` at Critical, because new loads
   of it then go out on their chemical indicator. The staff app sends the flag and asks for the reason when it is switched off.
2. *Early release of an implant load* (the emergency path): before its BI result, on a clinical reason of at least 10
   characters, when the load carries its BI and a Class 5 integrator recorded as passed with the cycle; audited at Critical;
   the load (`earlyRelease` BeforeBiologicalIndicator) and its packs (`releasedEarly`) are marked. If its BI then fails, the
   recall alert says the load went out early and names the patients its packs were used on. An implant load without a BI
   (its set was made an implant set after it was packed) has no BI that could fail: it never goes out early, and is aborted
   and run again with one.
3. *Minimum BI frequency.* A load without a BI of its own is released only when its sterilizer ran a valid BI test cycle,
   its BI not failed, no later than the load and on the load's hospital day (India) or the days before it within
   `cssd.biIntervalDays` (1 by default: a BI on each day the sterilizer is used, as ST79 prefers). A BI still unread longer
   after its cycle completed than `cssd.biMaxIncubationHours` (48 by default) no longer counts, and the facility's
   `cssd.release` holders are told once to read it (a warning alert, audited `cssd.bi_overdue`; the job checks every 15
   minutes). A load carrying a BI goes out on its chemical indicator and follows its own BI. Otherwise it is held
   (`cssd.bi_overdue`) until released early on a clinical reason (`earlyRelease` BiologicalIndicatorOverdue, audited at
   Critical; no integrator needed). Only a load that is Completed or Released counts as the sterilizer's BI test: one
   aborted after it completed counts for neither the day's BI test nor requalification, and its BI is not on the list of
   BIs to read. A completed BI test cycle is aborted only while no load of its sterilizer has been released since it
   completed (`cssd.test_cycle_relied_on`): after that its BI is recorded instead, and a failed one recalls those loads. Nor
   is one aborted once its pass counted towards a requalification on record (`cssd.test_cycle_requalified`): the record keeps
   the sterilizer's return to use as it was. A sterilizer runs one cycle at a time: no cycle starts while another of the
   same sterilizer is running (`cssd.sterilizer_running`; the check takes its turn on the sterilizer), so the empty BI test
   cycles a requalification counts in a row were run one after the other, never side by side. A load aborted, or failed on its parameters or indicators, takes no BI result
   (`cssd.bi_load_failed`): it does not test the sterilizer, so it starts no look-back. A load made before the upgrade (`carriesBiologicalIndicator` null) is held in words that say its BI may be
   incubating: record its BI result, or run it again.
4. *Look-back and out of use.* A failed BI of a valid cycle recalls, in one transaction, every load of the sterilizer at
   its facility started after its last passing BI (all of them when it has none) up to the BI test cycle that brought it back
   into use: released loads are failed and recalled (shelf and ward packs Recalled, every issue flagged, used and returned
   packs too, their patients listed for infection control), running and completed ones are failed and never released (packs
   back for reprocessing), and each is marked `recalledByLoadId`. One critical audit entry (`cssd.recall`) and one critical
   in-app alert to the facility's `cssd.recalls` holders cover the whole recall, and are made for every failed BI in a valid cycle, even when no other load or pack is found to recall: the sterilizer is out of use all the same. The sterilizer is then out of use: it takes
   only empty BI test cycles until as many of them as `cssd.requalificationPasses` asked for when the failure was recorded
   (1 by default; kept on the failed load, so a later change of the setting applies only to later failures) pass in a row,
   counting only test cycles started after the failed BI was recorded. Production loads never count, whatever their own BI
   shows, nor a load the look-back failed, whose own BI result is then refused (`cssd.bi_load_in_lookback`). A test cycle
   that fails its parameters, its indicators or its BI starts the count again; one aborted is left out. One still running,
   or whose BI is still incubating, holds the count until its result is in: it may yet fail, so the passes after it are
   not in a row with those before it until it is read. When enough have passed, the failed load keeps when (`requalifiedAt`, audited
   `cssd.sterilizer_requalified`), so its look-back window stays as it was. AAMI ST79 advises three passes after a failure
   with no cause found: set the facility setting to 3.
5. *A released load whose cycle record no longer shows a valid cycle* (a row from before exposure was recorded, or a
   parameter table tightened since): if its BI fails, its own packs are recalled and every issue flagged with one critical
   alert and audit entry, as for any released load; its BI does not test the sterilizer, so there is no look-back and the
   sterilizer stays in use.

A new load, a start, a release, a BI result and an abort take their turn on the sterilizer (a transaction-scoped advisory
lock), so a load cannot start or go out while a failed BI of the same sterilizer is being recorded, nor while the BI test
cycle it goes out on is being aborted; a load the look-back takes in is
held (`cssd.load_in_lookback`) and never released, early or not. Each of them is made in a selected facility. What each
reads of a sterilizer's history is bounded, so it does not grow with the years (a failed BI in an invalid cycle never needs requalifying and leaves it; the sterilizer list and its banners leave out a sterilizer with no load in the last 90 days; the overdue-BI job reads each facility with its own incubation limit applied in the query): the BI test cycles since the start of the
BI interval; each failed BI not yet requalified, with the empty BI test cycles run since it was recorded and the last passing
BI before it; and the latest BI test cycle and the latest qualifying test cycle on record.

**After the upgrade that brought biological monitoring** (once, at each facility): run an empty BI test cycle in each
sterilizer (Sterilizer loads › New load, *BI test cycle with no packs*) and record its BI when it is read: until one passes,
the sterilizer takes nothing else. Mark the implant sets in the instrument set master (*Implant set*) before they are next
loaded: sets are not marked by the upgrade, and a load is an implant load by its sets only once they are. Loads made before
the upgrade whose BI is unread stay on the list of BIs to read; their BI counts once it is recorded. The upgrade records,
on each failed BI recorded before it, when the sterilizer came back into use (`requalified_at`: the start of the first
passing BI after it, else the failure's own recorded time), so such a failure holds no load that ran after it: only the
sterilizer's qualification test cycle is asked for.

**Pack labels (CSSD-04).** From a load the staff app prints a label per pack, without a dialog, on the workstation's
label printer: set name, the pack number as Code 128 (scanned at issue and use), method and use-by date. Until the
load is released the label says NOT RELEASED in white on black. The staff app's load screen says why a completed load
is held and offers *Release early* (the clinical reason) where the rules allow it; the loads list shows a sterilizer out
of use or not yet qualified, and the load dialog takes only an empty BI test cycle into one, or into a name no load has
used yet. A failed load's page shows the recall its look-back made, an empty BI test cycle's included. On a ZPL or TSPL printer the server writes the label
(`cssd-packs`); otherwise the label page prints. See [integrations.md](integrations.md#barcode-labels-int-bar).

## Dietary — `/api/v1/dietary`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/diet-types?includeInactive` | any dietary orders/masters permission | → `DietTypeDto[]` |
| POST | `/diet-types` | `dietary.masters.manage` | `SaveDietTypeRequest` (code, name, category, chargeServiceItemId, defaultMealSlots) → 201 |
| PUT | `/diet-types/{id}` | `dietary.masters.manage` | `SaveDietTypeRequest` (+`version`) → 204 |
| GET | `/orders?status&wardId&needsReview` | `dietary.orders.read` | → `DietOrderDto[]` (active by default: an order replaced from a day that has come is left out, though the hourly job may not have closed it yet) |
| GET | `/orders/{id}` | `dietary.orders.read` | → `DietOrderDto` |
| GET | `/admissions/{admissionId}/orders` | `dietary.orders.read` | → `DietOrderDto[]` |
| POST | `/orders` | `dietary.orders.manage` | `CreateDietOrderRequest` (admissionId, dietTypeId, preference Vegetarian/NonVegetarian/Eggetarian/Jain, restrictions, allergyNotes, instructions, fluidRestrictionMl, calorieTargetKcal, mealSlots, startDate) → 201; supersedes the admission's current order from `startDate` and replans today (and tomorrow if planned). From today, the current order closes at once (nil-by-mouth cancels the next meal); from a later day it stays active, with `endDate` the day before and `stopReason` naming the change, so the rest of today's meals are served as ordered, and the hourly job closes it once that day has passed. A change already scheduled after `startDate` is not replaced by a feeding order: the new order ends the day before it (`endDate`, `stopReason` "Ends before the diet change scheduled from …"); 422 `diet.change_scheduled`, naming the diet, for a feeding order from the very day a change is scheduled. Nil by mouth replaces the changes scheduled on or after its `startDate` (they never start) and comes back with `needsReview` |
| POST | `/orders/{id}/stop` | `dietary.orders.manage` | `StopDietOrderRequest` → `DietOrderDto` (its meals not yet served are cancelled; another order of the stay still in force today keeps its meals). A change stopped before its first day is withdrawn: the order it was to replace stays in force on its days, until the next change still scheduled. 422 `diet.not_active` for an order that has ended |
| POST | `/orders/{id}/review` | `dietary.orders.manage` | → `DietOrderDto` (clears `needsReview`) |
| POST | `/meal-plans/generate` | `dietary.meals.manage` | `GenerateMealPlanRequest` (date: yesterday…+2 days) → `MealPlanResult` (added, cancelled, planned, charges posted, moved to a new bed) |
| GET | `/meal-plans?date&wardId&slot` | `dietary.meals.manage` or `dietary.orders.read` | → `WardMealPlan[]` (ward-wise `PlannedMealDto` lines with bed, diet, preference, restrictions, allergies, delivery status) |
| GET | `/meal-plans/production?date` | `dietary.meals.manage` | → `ProductionSummary` (per round and diet: veg/non-veg/egg/Jain counts, special notes "bed: restrictions (allergy: …)"; rounds in service order, diets by code). Counts the facility's planned meals of the date (`KitchenProduction`): cancelled ones are left out, a nil-by-mouth patient has none, and after a diet change the rounds already served stay with the old diet and the rest are counted under the new one, once the plan is regenerated; a stopped order drops out (`KitchenProductionTests`, `KitchenProductionListTests`, `DietProductionTests`) |
| POST | `/meals/{id}/delivery` | `dietary.meals.manage` | `RecordDeliveryRequest` (Delivered/NotTaken — reason required/Returned, remarks, `version`) → `PlannedMealDto` |
| POST | `/meal-plans/deliveries` | `dietary.meals.manage` | `BulkDeliveryRequest` (date, slot, wardId, status Delivered) → `BulkDeliveryResult` |

Meal rounds (IST): 06:00 early morning, 08:00 breakfast, 11:00 mid-morning, 13:00 lunch, 16:30 evening, 19:30
dinner, 21:30 bedtime. Planning is idempotent and plans the orders in force on the day (`DietOrder.IsEffectiveOn`:
active, started and not past the end a later order set), so a diet change, a manual regeneration and the hourly job
agree: meals are added only for rounds not yet served, planned meals are cancelled when the order stops or changes
(nil-by-mouth cancels the next meal immediately), meals still to be served go to the ward and bed the patient lies in
now, and served meals are never changed. Delivery: Planned → Delivered or NotTaken; Delivered → Returned.

**Transfers.** A transfer (`PatientTransferred`, raised by Inpatient) moves the patient's meals still to be served after
the move to the new ward and bed, in the transfer's own transaction (`DietPatientTransferredHandler`); meals already
served, or due before the move, stay where the patient was. The hourly plan takes any meal planned at an old bed to the
patient's current one as well. Without it the meals stayed on the old ward's round, at the old bed, for its next
patient (`MealRelocationTests`, `MealsAfterTransferTests`).

**A change from a later day** ("nil by mouth from the day of surgery") leaves today's meals, and the next days' up to
the change, as ordered (`DietChangeFromLaterDayTests`, `DietChangeAheadTests`). The admission's diet panel shows the
diet served today and the change waiting beside it.

**A scheduled change is never lost to a feeding order** (`DietSchedule`, `DietScheduleTests`, `DietChangeAheadTests`).
Orders follow one another: each is in force until the day before the next one starts. A diet ordered before a change
already scheduled ends the day before it, and the change still starts then; one ordered from the change's own day is
refused (422 `diet.change_scheduled`), as it would replace the change without anyone deciding so. A clinical diet order
(from today) before a scheduled change ends the day before it too, and is flagged for the dietitian's review. Before, a
nearer order closed the scheduled one, which never started: nil by mouth from the day of surgery was lost to a diet
ordered today, and the patient was fed that day.

**Nil by mouth is the other way round.** Ordered by hand or from a clinical order, it replaces the changes scheduled on or
after its first day, which never start, and it is flagged for the dietitian's review, to plan the feeding again. A doctor's
nil-by-mouth order at night, with a soft diet scheduled for tomorrow and tomorrow's soft meals already planned, empties
tomorrow's plan for the patient: breakfast is not taken to a patient going to theatre.

**Withdrawing and cancelling give days back.** A change stopped before its day is withdrawn: the order before it (the diet
in force, or an earlier change still scheduled) is in force again on its days, up to the next change still scheduled
(before, that order kept the end the change gave it, and the stay had no diet and no meals from then on). A clinical diet
order cancelled by the clinician gives the stay back the orders it replaced when it was written (the ones it closed in the
same save), each until the next change still scheduled, flagged for the dietitian's review; before, the stay was left with
no diet. Either way, the meals of the order back in force that were cancelled when it was replaced or cut short are
planned again (the same rows, to the patient's bed now) for the rounds still to come, unless another meal has the round;
before, a round an order had once was never planned again, so the stay got no meals on those days. A meal cancelled on
discharge stays cancelled. The order dialog says what a new order does to a scheduled change before it is written ("This replaces the change
to … scheduled from …" for nil by mouth); the admission's diet panel and the dietitian's list mark the change as scheduled
and offer Withdraw for it, not Stop, naming the order that keeps its days; and the Stop dialog says that today's remaining
meals are cancelled too, pointing nil by mouth from a later day to Change diet.

## Canteen — `/api/v1/canteen`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/menu?category&availableOnly` | `canteen.sales.create` or `canteen.menu.manage` | → `MenuItemDto[]` |
| POST | `/menu` | `canteen.menu.manage` | `SaveMenuItemRequest` (code, name, category, price, gstRate 0/5/12/18/28, hsnSac (4, 6 or 8 digits; empty = SAC 996333), priceIncludesGst, isVeg, isAvailable, trackStock) → 201 |
| PUT | `/menu/{id}` | `canteen.menu.manage` | `SaveMenuItemRequest` (+`version`) → 204 |
| POST | `/menu/{id}/stock` | `canteen.menu.manage` | `StockMovementRequest` (Receipt/Adjustment/Wastage, quantity, reason) → `MenuItemDto` |
| POST | `/sales` | `canteen.sales.create` | `CreateSaleRequest` (customerType Staff/Attendant/Visitor/Patient, customerName, employeeCode + name (StaffCredit), patientId, paymentMode Cash/Upi/Card/StaffCredit, paymentReference, terminalSaleId?, lines[menuItemId, quantity]) → 201 `CanteenSaleDto` (bill number, taxable, CGST, SGST, gross, round-off, net, lines with HSN/SAC code and GST rate; for a bill paid on the terminal also `approvalCode`, `cardLast4` and `terminalSaleId`) |
| POST | `/terminal-sales` | `canteen.sales.create` | `{amount, terminalId, mode Card/Upi, patientId?}` → `CounterTerminalSale` (id, counter, provider, terminalId, transactionId, amount, mode, status, approvalCode, cardLast4, rrn, message, usedFor, createdAt, completedAt). Pushes the amount to the terminal |
| GET | `/terminal-sales/{id}` | same | → `CounterTerminalSale` (polls the terminal) |
| POST | `/terminal-sales/{id}/cancel` | same | → `CounterTerminalSale`; a sale the customer paid first stays approved |
| GET | `/terminal-sales/unused` | same | → `CounterTerminalSale[]`: approved, no bill records it yet and the accountants have not closed it, within 2 days, newest first |
| GET | `/sales?date&status&paymentMode&employeeCode&search` (paged) | sales.create or reports.read | → `PagedResult<CanteenSaleListItem>` |
| GET | `/sales/{id}` | same | → `CanteenSaleDto` with `pendingCancellation` (a cancellation waiting) and `ownSale` (the reader sold it) |
| POST | `/sales/{id}/cancel` | `canteen.sales.cancel` | `CancelSaleRequest` → 202 the approval request (`canteen.sale_cancel`); the bill stands until approved. Same business day only (422 `canteen.day_closed`, `canteen.sale_cancelled`) |
| GET | `/reports/daily?date` | `canteen.reports.read` | → `DailySalesSummary` (bills, cancelled, taxable, CGST, SGST, round-off, net; by payment mode, customer type, category; item consumption and closing stock, the stock at the end of that day, worked back from the stock now through the bills, cancellations and stock movements since (`CanteenClosingStock`); `byHsnSac`: quantity, taxable, CGST, SGST and total per HSN/SAC code and GST rate, for the GSTR-1 HSN summary) |

A bill is paid when it is made, so its cancellation pays money back and waits for a second person (maker-checker): any
canteen user who may cancel asks with a reason (the cashier who sold it included), and someone who holds
`canteen.cancellations.approve` approves it from the approvals inbox, never the one who asked (`approval.self`) nor the
cashier who sold the bill (403 `canteen.cancel_own_sale`; the seller is the account that made the bill). Approved, the
money goes back the way it was paid, whole: cash from the till, a card or UPI bill to the card or UPI under its
reference (never from the till), a staff credit bill off the employee's ledger (a reversal entry); packaged stock comes
back; the bill keeps who asked, who approved and how the money went back (`refundMode`, `refundAmount`), and the audit
trail has `canteen.sale_cancelled` with both names. Approved only over the bill as asked, on its business day
(`approval.stale` otherwise). The day's report counts a cancelled bill and leaves it out of the takings.

A card or UPI bill's `paymentReference` (the RRN or approval code from the charge slip, or the UPI reference) is how
Billing's card and UPI settlement matches the acquirer's transaction with the bill; a bill without one is listed there
as not settled. See *Card and UPI reconciliation* in [billing.md](billing.md).

**Card and UPI on the terminal.** The canteen takes card and UPI payments on the hospital's Pine Labs terminal through
the Platform contract `ICounterTerminal`, which Billing implements (see
[integrations.md](integrations.md#cardupi-pos-int-pos)). The counter starts the sale on `/terminal-sales` for the bill's
total and follows it until the customer has paid, and `CreateSaleRequest.terminalSaleId` then saves the bill with it.
The bill's net amount must equal the terminal sale's, and `terminalSaleId` is refused unless the mode is Card or Upi.
Nothing is typed: `paymentReference` becomes the terminal's RRN (else the approval code), and the bill keeps
`approvalCode`, `cardLast4` and `terminalSaleId` (columns of `canteen_sales`; `CanteenSaleDto` has them).
* The terminal sale is recorded in the same database transaction as the bill, once. Another bill naming it is refused
  (409 `pos.sale_used`). A sale that is not the canteen's, not approved or of another amount is refused: 422
  `pos.sale_unknown`, `pos.sale_pending`, `pos.sale_not_paid`, `pos.sale_amount`, `pos.sale_mode`, `pos.sale_closed`
  (the accountants closed it).
* A sale approved on the terminal that no bill records within the facility's `billing.pos.recheck` time (15 minutes by
  default) is raised in Billing › Gateway reconciliation as an unrecorded payment, and the accountants are alerted
  once. Recording it on a bill later clears it; once an accountant resolves it instead (the money refunded on the
  terminal), it is no longer offered to the counter or recorded.
* Billing's settlement match finds the bill by its RRN or approval code, and never matches it with a Billing receipt.

On the canteen's bill screen, **Take on terminal** asks for the card or UPI and the terminal id (remembered on the
computer) and sends the bill's total. Once approved, **Finish the bill** saves the bill with the payment. The cart is
locked while a terminal payment is attached. The dialog also lists **Already paid on the terminal** with **Use this
payment**, for a payment taken before the screen was closed.

### Staff credit — `/api/v1/canteen/staff-credit`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/balances?outstandingOnly` | `canteen.credit.manage` | → `StaffBalanceDto[]` |
| GET | `/statement?employeeCode&period=yyyy-MM` | `canteen.credit.manage` | → `StaffStatement` (opening, purchases, credits, closing, running balance lines) |
| GET | `/export?period=yyyy-MM` | `canteen.credit.manage` | → `text/csv` for HR payroll deduction (formula-safe, audited) |
| POST | `/settlements` | `canteen.credit.manage` | `SettleStaffCreditRequest` (period, payroll reference, employeeCodes?) → `SettlementResult` (period, employees, amount, skipped[]). Posts each balance to HR payroll as a `CANTEEN` deduction in one transaction; idempotent per employee and month; the month must have ended. Balances of employees missing from HR or in an approved payroll month stay outstanding and are listed in `skipped`. Settlements of one month take turns under a transaction lock on the month, across facilities (an employee is found in any facility, so a settlement posts to several facilities' payroll runs, whose locks two canteens could otherwise take in opposite orders), and read what is settled once they hold it, employees in code order; a month already deducted is refused, 409 `canteen.period_settled` (`StaffCreditSettlementTests`) |
| POST | `/payments` | `canteen.credit.manage` or `canteen.sales.create` | `StaffPaymentRequest` (employeeCode, amount, reference) → `StaffBalanceDto` |

GST: 5 % restaurant GST by default, prices GST-inclusive (taxable = price × 100 ÷ 105); tax per line, split equally into
CGST/SGST (CGST takes the odd paisa); bill rounded to the nearest rupee with a round-off line. Each menu item may carry an
HSN code (packaged goods) or SAC; food and drink made in the canteen without one is billed under SAC 996333 (services
provided by canteens, `MenuItem.DefaultSac`). The code, like the name, price and rate, is copied onto the bill line when
the bill is made. The receipt is a tax invoice (CGST Rules, rule 46): the facility's legal name, address and GSTIN from
the facility master (the GSTIN line is left out when none is configured), bill number and date, each line's HSN/SAC code
and GST rate, taxable value, CGST, SGST (also by rate) and the total; a bill with only nil-rated items is titled "Bill of
supply", and one with both "Invoice-cum-bill of supply" (rules 49 and 46A). Staff credit is only for
active employees in the HR directory (unknown codes → field error on `employeeCode`, separated staff → 422
`canteen.employee_inactive`); the bill carries the employee's name from HR, and the outstanding balance must stay within
`supportservices.canteen.staffCreditLimit`.

### Food ordered from the beds — `/api/v1/canteen/room-qr`, `/api/v1/canteen/room-orders`, `/api/v1/public/room-orders` (CAN-05)

An administrator makes a food-ordering QR code for each bed, for a whole ward at once (a room with four beds gets four
codes, so every order belongs to one stay), and prints them as cards for the rooms, four to an A4 sheet: the hospital,
"Order food to this bed", the code, how to order, "What is delivered is added to the patient's hospital bill.", the ward,
room and bed, and the date of the card. A code holds the patient portal's page for its bed,
`{portal.baseUrl}/portal/room-order/{token}` (16 random bytes, base64url), so codes print only once `portal.baseUrl` is
set (`portalReady`). Whoever has the card orders from the canteen's menu on their own phone without signing in, for the
patient or for the attendant staying with them. The canteen works the orders from the room orders board (staff app,
Canteen › Room orders; it updates itself on the facility's `canteen.roomOrder.changed` event): it takes an order on,
sends it out and hands it over at the bed. Handing it over takes the items out of the canteen's stock and charges each
line to the stay of the patient admitted in the bed, in one transaction. Nothing is charged before that, and nothing for
an order cancelled or turned down at the bed.

* **What a card opens.** The menu (the items available and offered to the rooms, `MenuItem.offeredToRooms`, on unless
  the item is kept for the counter; an item whose tracked stock is 0 shows as sold out) with the bed's ward, room and
  bed, and never the patient. An order is for the stay of whoever is admitted in the bed when it is placed; a bed with
  nobody in it shows the menu as `closed: "noPatient"` and takes no order. A code renewed, retired, unknown or
  malformed gets one 404 (`roomorder.invalid_link`), so codes cannot be probed. The whole group needs the Canteen
  feature (503 `feature.disabled` while it is off) and is under the "public" rate limit; placing an order also takes a
  proof of work (`roomorder`, SRS SEC-06).
* **What limits a card's photo.** Someone admitted in the bed, at most 3 orders open for the bed
  (`roomorder.too_many_open`), the stay's orders from the bed within `supportservices.roomOrders.dailyLimit` a hospital
  day (`roomorder.daily_limit`), and delivery to the bed itself, where an order nobody asked for is turned down at no
  charge. The phone that placed an order follows it and may cancel it while the kitchen has not taken it on
  (`roomorder.taken_on` after); it keeps only the orders' ids, for a day, and an order is answered only with the bed's
  code and only while the stay it was placed for is the bed's.
* **The patient's diet.** An order for the patient is refused while the patient's current diet keeps them from food (nil
  by mouth, enteral feeding: 422 `roomorder.patient_diet`); one for the attendant is not. The board shows the diet of an
  open order for the patient with its food, marked **Check diet** ("Ask the ward before serving") when it is not a
  regular diet or names restrictions or allergies, and the room's isolation.
* **Transfers and discharge.** An order follows the admission: the board shows the bed the patient is in now, and the
  bed it was ordered from. Discharge or a cancelled admission cancels the stay's open orders (`StayEnded`), at no charge.
  Placing an order, moving it on, delivering and cancelling it take their turn on the stay (`EncounterLocks`) with its
  transfer, discharge and cancellation, and read the stay once they hold it: an order placed as the stay ends is either
  cancelled with it or refused (`roomorder.no_patient`), never left open or charged to a stay that has ended.
* **How a line is charged.** Under the room-order service of the item's GST rate (`FOOD-ROOM-0`, `-5`, `-12`, `-18`,
  `-28`: SAC 996333, no discount, price not editable; seeded), as one unit at the line's taxable value, so Billing's GST
  brings it to the menu's amount: the menu price × quantity for a price with GST added, and for one that includes it the
  price with the GST taken out, a paisa lower where Billing's GST on it would come to more (`RoomOrderPricing`). The
  charge never comes to more than the menu said, and the IP bill prints it as "Masala dosa × 2 (room order …)". A room
  order is not a GST document: the in-patient bill is the invoice.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/canteen/room-qr?wardId` | `canteen.roomqr.manage` | → `RoomQrListDto` (`portalReady`, the beds with ward, room, bed, critical care and isolation, and each bed's code: id, url, in use, issued at, version) |
| POST | `/canteen/room-qr/generate` | `canteen.roomqr.manage` | `{bedIds}` (at most 1,000) → the codes made, one for each bed without one |
| POST | `/canteen/room-qr/{id}/rotate` · `/activate` · `/deactivate` | `canteen.roomqr.manage` | `{version}` → the code: a new token (the old card stops working), back in use, or retired |
| GET | `/canteen/room-orders?view&date` | `canteen.roomorders.manage` | → `RoomOrderDto[]`: the open orders, oldest first, or those `Delivered` or `Cancelled` on a hospital day, whenever they were placed (today's by default; at most 500), with the bed to deliver to, the bed ordered from, the patient (a restricted patient by the initials, as in the other worklists), the diet, the lines and amounts |
| GET | `/canteen/room-orders/{id}` | `canteen.roomorders.manage` | → `RoomOrderDto` |
| POST | `/canteen/room-orders/{id}/accept` · `/dispatch` · `/deliver` | `canteen.roomorders.manage` | `{version}` → `RoomOrderDto`. Placed → Accepted → OnTheWay → Delivered; delivering charges the stay (`chargedAmount`) |
| POST | `/canteen/room-orders/{id}/cancel` | `canteen.roomorders.manage` | `{reason (3 to 300), notAccepted, version}` → `RoomOrderDto`: the kitchen cannot make it, or (`notAccepted`, not for an order still placed: `roomorder.not_sent`) it was taken to the bed and turned down there |
| GET | `/public/room-orders/{token}` | anonymous | → `PublicRoomMenuDto` (hospital, ward, room, bed, `closed`, `dailyLimit`, `maxLines` 20, `maxQuantity` 20, items with price, GST rate, whether the price includes it, veg, sold out) |
| POST | `/public/room-orders/{token}/orders` | anonymous, proof of work | `PlaceRoomOrderRequest` (`for` Patient/Attendant, lines of menu item and quantity 1 to 20, each item once, at most 20; notes up to 200) → `PublicRoomOrderDto` (number, status, amount, lines; `canCancel`) |
| GET | `/public/room-orders/{token}/orders/{orderId}` | anonymous | → `PublicRoomOrderDto` (with `chargedAmount` once delivered, `cancelledAs` once cancelled) |
| POST | `/public/room-orders/{token}/orders/{orderId}/cancel` | anonymous | → `PublicRoomOrderDto` (only while placed) |

## Bio-medical waste — `/api/v1/bmw` (BMW Management Rules 2016, as amended in 2018)
Each bag or container is weighed and bar-coded where the waste is generated (`bmw-bag` number), in its Schedule I
colour: yellow (anatomical, soiled, discarded medicines, chemical, lab and cytotoxic; each yellow bag also names its
Schedule I sub-category, see below), red (contaminated recyclable
plastics), white (sharps, in translucent puncture-proof containers) or blue (glassware and metallic implants). Bags wait
in the storage area until the common bio-medical waste treatment facility (CBWTF) collects them; untreated waste is not
kept beyond 48 hours, so older bags are flagged, and each handover counts the bags that were. A bag labelled in error is
voided with its reason before it leaves. The month's register (day by category, in kg) is what the hospital publishes on
its website; the year's totals, with the authorisation (`bmw.authorisationNumber`) and the CBWTF (`bmw.cbwtf`) set under
Administration › Settings, are for the annual report (Form IV) due to the State Pollution Control Board by 30 June.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/bags?from&to` · `/bags/pending` | `bmw.record` or `bmw.manage` | → `WasteBagDto[]` (at most 92 days) / `PendingWaste` (oldest first, totals by colour, `overdue`) |
| POST | `/bags` | `bmw.record` | `RecordWasteBagRequest{category, departmentId?, source?, weightKg, collectedAt?, yellowSubCategory?}` (more than 0, at most 50 kg; not in the future nor over a week old; `yellowSubCategory` required for a yellow bag and refused for the other colours, 400 `yellowSubCategory`) → the bag with its bar code |
| POST | `/bags/{id}/void` | `bmw.record` or `bmw.manage` | `VoidWasteBagRequest{reason, version}`; 422 `bmw.bag_not_pending` once handed over |
| GET | `/bags/{id}/label` | `bmw.record` or `bmw.manage` | → `WasteBagLabel` (bar code, category, colour, symbol, where filled, weight, date, HCF identifier, hospital); 422 `bmw.hcf_id_required` until `bmw.hcfId` or `bmw.authorisationNumber` is set |
| GET · POST | `/handovers` | `bmw.manage` | → the last week's `WasteHandoverDto[]` (with each bag's two weights and `mismatchedBags`) / `HandOverWasteRequest{bags: [{barcode, weightKg}], cbwtf?, vehicleNumber, receivedBy, receiptNumber?}`: every bag must be waiting and is weighed again at the handover, once; the handover counts those kept beyond 48 hours and those whose weight differs |
| GET | `/register?year&month` · `/register/export` | `bmw.manage` | → `WasteMonth` (by colour, `yellowBySubCategory`, `overdueBags`) / CSV (with the sub-category totals) |
| GET | `/annual?year` | `bmw.manage` | → `WasteYear` (Form IV totals by colour and yellow sub-category, average a day, handovers, late and voided bags) |
| GET | `/annual/form-iv?year` | `bmw.manage` | → `FormIv`: the form's numbered items answered from the year's records, with a line per yellow sub-category generated (3) and handed over (4(i)) |
| GET · POST | `/accidents?year` · `/accidents` | `bmw.manage` · `bmw.record` or `bmw.manage` | → the year's `WasteAccidentDto[]` / `RecordWasteAccidentRequest` (Form I's items) → 201 |
| GET | `/accidents/{id}/form-i` | `bmw.manage` | → `FormI`: the form's numbered items answered from the record |

**Yellow sub-categories (Schedule I).** A yellow bag records which of the eight sub-categories it holds: (a) human
anatomical waste, (b) animal anatomical waste, (c) soiled waste, (d) expired or discarded medicines, (e) chemical waste,
(f) chemical liquid waste, (g) discarded linen, mattresses and beddings contaminated with blood or body fluid, (h)
microbiology, biotechnology and other clinical laboratory waste. It is required for a new yellow bag and refused for the
other colours; a yellow bag recorded before the sub-categories were kept has none and is totalled as "Sub-category not
recorded" (no data step: the column is nullable, and the register shows them as such). The month's register, the CSV, the
year's totals and Form IV (items 3 and 4(i)) total the yellow bags by sub-category, on the weights at handover for what
was handed over.

**The 48-hour limit (Rule 8).** Untreated waste is not kept beyond 48 hours from when the bag was collected (the
`HandoverDueAt`, 48 hours on, shown in India time). `BmwOverdueJob` (every 15 minutes, on nodes that run jobs) tells each
facility's BMW nodal officer (the holders of `bmw.manage`) of the bags newly past it, once per bag: the bags that went
overdue at a facility since the last run are one in-app alert (warning, link `/bmw`) on the outbox, saved in the same
transaction that marks each bag with `overdueAlertedAt` and audits it (`bmw.overdue`, warning), so a bag is never marked
without its alert nor alerted twice. The storage area and the monthly register show such a bag as overdue, with its open
alert (`overdueAlertOpen`) and the month's `overdueBags`; handing the bag over (or voiding it) closes the alert
(`overdueAlertClosedAt`; the handover is audited `bmw.overdue_closed`) and the handover counts it in `lateBags`.

**Labels.** Every bag's label (Schedule IV, as amended in 2018) carries the bar code, the category in white on black
with its symbol (biohazard; cytotoxic for yellow), the hospital's HCF identifier (`bmw.hcfId`, the identifier for the
CPCB bar-code system; the authorisation number when it is not set), the weight and the date, and where it was filled.
The staff app prints it on the workstation's label printer through `POST /api/v1/integrations/labels/waste-bags` (ZPL or
TSPL; the weight, the date and the HCF identifier are never cut short, and a label too small for them is refused), or on
the printer's Windows driver.

**The weighed handover.** Each bag is scanned and weighed again on the scale in front of the CBWTF's driver, and both
weights are kept per bag (`handoverWeightKg`); a bag whose weight at handover differs from where it was filled by more
than 5% (at least 100 g) is flagged (`weightMismatch`) and counted on the handover (`mismatchedBags`): opened, added to,
or swapped. The handover's total is the weights at handover, what the CBWTF signs for.

**Form I and Form IV.** An accident (a needle-stick or sharps injury, a spill, an exposure, a fire, waste mixed, an
accident while carrying waste) is recorded with Form I's items: when, what, the sequence of events, whether the
authority was told, the waste involved, the persons affected and the effects, the emergency measures, the steps to
alleviate and to prevent recurrence, and who reported it. Form I and Form IV are generated from the records, item by
item in the forms' numbering; what HC360 does not record (the emergency control policy, on-site treatment, training
given, incinerator emissions, liquid waste) is answered "To be filled by the occupier", never left to look answered.
Form IV counts the beds (active beds), the waste generated and handed over by category, the bags late and weighed
differently, and the year's accidents with the persons affected and the remedial action.

Not built: liquid waste, the training register, sending the forms to the Board (they are printed to sign).

## Mortuary — `/api/v1/mortuary`
The administrator sets up the cold-storage slots (a label per chamber door; a slot holding a body cannot be taken out of
use). A body is received into a free slot (`mortuary-body` number) with who brought it, its identification marks and
the belongings that came with it. A patient who died in the hospital comes in only once the death is on record (the
cause of death certified, or the stay discharged as expired); their name, sex, age and time of death are the patient's,
and the body is medico-legal if their last visit was. A body brought dead or by the police is described (an
unidentified one as "Unknown male, about 40"), and a medico-legal or police body names its police station. A body kept
beyond 72 hours unreleased is shown as unclaimed, for the police to be told.

What a release stands on. (1) **The MCCD.** The body of a patient who died in the hospital goes to the relatives, or for
donation, only once the medical certificate of cause of death (Form 4/4A, issued in Clinical's death certificates) is
issued and settled: confirmed by a second doctor where the facility asks for it, or reported to the Registrar
(422 `mortuary.mccd_missing` / `mortuary.mccd_unconfirmed`). A medico-legal body goes to the police for the post-mortem
without it, and to the relatives on the police's clearance. **Medico-legal means any of three things:** the body is marked
medico-legal, it was brought dead or by the police (the police's case: Indian hospitals register brought-dead cases as
medico-legal, so such a body goes to the relatives only on the police's clearance in parts with a witness, to the police on
the officer's details, and is never donated), or the hospital's own certificate calls the death medico-legal (the MCCD's
`medicoLegal`, whatever the last visit's MLC flag says). For such a body the MCCD is never the authority: relatives need the
police's clearance and a witness, and donation is refused (`mortuary.mlc_donation`). The certificate is therefore always read
for a patient's body; the release dialog shows the flag (`medicoLegal`). An unclaimed body goes to the municipality on the
police's clearance. The certificate is read through the Platform contract `IDeathCertificateStatusSource` (Clinical
implements it). A body brought dead or by the police is not received for a patient the hospital has in a bed, whose stay it
closed as expired, or whose death it certified (422 `mortuary.died_in_hospital`): that body is received as an in-hospital
death and released on its MCCD, so the source cannot be used to skip the certificate. (2) **The bill.** The release shows the patient's bill
(`GET /bodies/{id}/release-check`) as settled, dues approved by management (the IP account's "discharge with dues"
approval on every stay that still owes) or dues outstanding, and records it (`billStatus`, `duesAmount`), read through
`IBillingStatusProvider.GetBillStandingAsync`. Dues are counted as the discharge clearance counts them: for each stay whose IP
account is not closed, its unbilled services (a final bill not yet finalized, or still in draft, included: a patient who died
on the ward is usually not billed yet) plus the patient's due on its bills, so a stay with unbilled charges is dues
outstanding, never settled; dues on finalized or part-paid bills of a closed stay and of the outpatient department count too
(an outpatient bill has no approval to leave with dues). **A body is never refused or delayed for dues.** Dues outstanding with no
approval are audited at Warning on the release and flagged to the billing staff (`billing.ip.manage`) by an in-app alert.
(3) **The tag.** The release records the two identifiers read from the tag on the body, and is refused when either does
not match the body's record, so the wrong body is never handed over (422 `mortuary.tag_mismatch`): the tag number and
the patient's UHID, or for a body with no patient record the name and age on the tag (the witness flow is unchanged). The
refusal says which identifier did not match, never the record's value, so the mismatch cannot be fixed by retyping what the
message says.
(4) **The police's clearance** of a medico-legal body to the relatives (and of an unclaimed body to the municipality) is
structured: the police station, the inquest or FIR number (with its digits), the officer's name and number, and the
date (neither in the future nor before the death, or before the body's receipt where the time of death is not known; India
dates), each required and none blank or placeholder text ("N/A", "xxx", "pending"; a run of one repeated letter is a
placeholder, but "111" is a real buckle number, and "B2" a real station); it is kept on the
release in parts (`clearance`, with `policeClearance` the same in one line), shown on the release register and printed
on the slip.

A body leaves to someone named, on the authority its case needs: relatives with their relationship and identity proof,
and only an identified body; a medico-legal body to relatives only on the police's clearance (station, inquest or FIR
number, officer, date); the police for a post-mortem on the officer's name, number and station; the municipality, for an unclaimed
body, on the police's clearance; a medical college for body donation, never a medico-legal body. The release frees the
slot, keeps the slot it was in for the register, and prints the release slip with the belongings handed over.

A release on the police's clearance (a medico-legal body, a body brought dead or by the police, or one the MCCD calls
medico-legal, to the relatives; an unclaimed body to the municipality) is
witnessed by a second member of the mortuary staff at the screen, with their own user name and password (maker-checker,
slice 9; `POST /api/v1/auth/witness`, purpose `mortuary.release`, `mortuary.manage`), never the one who releases it. The
body record (`releaseWitnessName`) and the slip name the witness, and every release is audited `mortuary.body_released`
with who released it and who witnessed.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/slots` | `mortuary.manage` or `mortuary.configure` | → `MortuarySlotDto[]` (who is in each, `unclaimed`) |
| PUT | `/slots` | `mortuary.configure` | `SaveSlotsRequest{slots: [{id?, code, chamber?, isActive, version?}]}` (new slots without an id; changed ones with their version); 422 `mortuary.slot_occupied` |
| GET | `/bodies?status&from&to` | `mortuary.manage` | → `BodyDto[]`: in storage, or received in the period (at most a year; default the last 30 days) |
| POST | `/bodies` | `mortuary.manage` | `ReceiveBodyRequest{source, patientId?, name?, identified, sex?, ageYears?, diedAt?, broughtBy?, isMlc, mlcNumber?, policeStation?, identificationMarks?, belongings?, slotId}`; 422 `mortuary.death_not_recorded`, `mortuary.died_in_hospital`, 409 `mortuary.slot_occupied` / `mortuary.already_in` |
| GET | `/bodies/{id}` | `mortuary.manage` | → `BodyDto` (a patient's body through the patient access guard) |
| POST | `/bodies/{id}/release` | `mortuary.manage` | `ReleaseBodyRequest{to, receivedBy, relationship?, idProof?, clearance?{station, caseNumber, officerName, officerNumber, date}, belongingsHandedOver, notes?, version, witnessConfirmationId?, tag{tagNumber, uhid?, name?, ageYears?}}`; 400 for a clearance part or tag part missing or a placeholder; 422 `mortuary.released`, `mortuary.unidentified`, `mortuary.mlc_donation`, `mortuary.mccd_missing`, `mortuary.mccd_unconfirmed`, `mortuary.tag_mismatch`, `mortuary.witness_required`, `mortuary.witness_is_releaser`, `witness.confirmation_unusable` |
| GET | `/bodies/{id}/release-check` | `mortuary.manage` | → `ReleaseCheckDto{mccdRequiredFor[], clearanceRequiredFor[], medicoLegal, mccd?{serialNumber, settled, words}, billStatus?, duesAmount?, duesApproved}`: what the release dialog shows before the body goes |
| GET | `/bodies/{id}/slip/document` | `mortuary.manage` | → the release slip (`PrintableDocumentDto`), audited for a patient |

Not built: embalming, the post-mortem itself, freezer temperature logging, and mortuary charges.

## Ambulance — `/api/v1/ambulance`
The administrator keeps the fleet: each vehicle's registration, kind (basic or advanced life support, patient transport,
hearse), the dates its fitness certificate, insurance and pollution certificate run to, and its odometer, which only goes
forward. A call is taken with the caller, the pickup and, for anything but an emergency, where the trip goes; a
registered patient is linked (a body transport only for a patient whose death is on record). A vehicle is sent only
while all three certificates are on record and in force, only if it suits the trip (an emergency needs BLS or ALS, a body
goes only in the hearse, the hearse carries no patient), only while it is not out on another trip, and with a technician
or paramedic for an emergency or a transfer. The crew's steps follow in order: reached the pickup, patient on board,
back, when the odometer gives the kilometres run. A completed trip for a registered patient is charged on their bill in
the same save: the base fare for the vehicle's kind (`AMB-BLS`, `AMB-ALS`, `AMB-PTS`, `AMB-HEARSE`) covers the first 10
km, and `AMB-KM` each kilometre beyond. Waiving the charge (a free scheme transfer, a staff member's family) waits for a
second person (maker-checker, slice 15): the desk asks with the reason, at completion (`waiveReason`) or afterwards, and
the charge stays on the bill until someone who holds `ambulance.waivers.approve` approves it, never the one who asked;
then the trip's charges are withdrawn from the bill (the module cancels its own charges) and the trip keeps the reason,
who asked and who waived it. A charge already on a final bill cannot be withdrawn: the approval fails and a credit note
is asked for at the billing desk. A hospital lets the desk waive alone only by switching `ambulance.waiverApproval` off
(a second administrator approves, SettingGuard); the waiver is then made at once and audited at Warning
(`ambulance.charge_waived`). A trip with no registered patient is not charged, and its reason is kept as given. The
trip log gives the period's trips, kilometres, and the median call-to-dispatch and call-to-patient times of emergencies.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET · POST | `/vehicles` | `ambulance.dispatch` or `ambulance.fleet` · `ambulance.fleet` | → `AmbulanceVehicleDto[]` (with `lapsed` certificates and the trip it is out on) / `SaveVehicleRequest{id?, registrationNumber, kind, fitnessValidUntil?, insuranceValidUntil?, pollutionValidUntil?, odometerKm, isActive, version?}`; 409 `ambulance.duplicate` |
| GET · POST | `/trips` | `ambulance.dispatch` | → open trips, oldest call first / `RequestTripRequest{purpose, patientId?, patientName?, callerName, callerPhone, pickupAddress, dropAddress?, complaint?}` |
| POST | `/trips/{id}/dispatch` | `ambulance.dispatch` | `DispatchRequest{vehicleId, driverName, crewName?, version}`; 422 `ambulance.papers_lapsed`, 409 `ambulance.vehicle_busy` |
| POST | `/trips/{id}/at-scene` · `/left-scene` | `ambulance.dispatch` | `TripStepRequest{version}`; 422 `ambulance.out_of_order` |
| POST | `/trips/{id}/complete` | `ambulance.dispatch` | `CompleteTripRequest{endOdometerKm, waiveReason?, version}`: posts the charges, and with a `waiveReason` asks for the waiver (the trip comes back with `waiverPending`); 422 `ambulance.no_tariff` when a fare is missing from the catalogue |
| POST | `/trips/{id}/waive` | `ambulance.dispatch` | `WaiveTripChargeRequest{reason, version}` → 202 the approval request (`ambulance.charge_waiver`), or 200 the trip where the desk waives alone; 422 `ambulance.not_completed`, `ambulance.nothing_charged`, `ambulance.already_waived` |
| POST | `/trips/{id}/cancel` | `ambulance.dispatch` | `CancelTripRequest{reason, version}`; not once the patient is on board |
| GET | `/trips/log?from&to` | `ambulance.dispatch` | → `TripLog` (at most 92 days; default the last week) |

Not built: GPS tracking, the crew's patient care record, fuel and maintenance logs.

## Linen and laundry — `/api/v1/linen`
Linen is counted in pieces at three places: clean in the linen store, in use on each ward (against the ward's par level,
the clean pieces it should hold), and soiled at the laundry. Every movement is counted: new linen received into the
store, issued to a ward, sent back soiled by the ward, washed back to the store, condemned (torn, stained beyond washing
or worn out, from the store or the laundry), or lost at a ward's count. No place gives up more than it holds
(`linen.short`). Soiled linen from an isolation room or soaked in blood or body fluids is sent as infected and kept apart
at the laundry; it is washed only by thermal disinfection, and a batch counts as disinfected only at 71 °C held for 3
minutes or 65 °C for 10 (HTM 01-04); below that the batch is refused (`linen.not_disinfected`) to be washed again.
Each item has its expected life in washes; the washes so far per piece in circulation show how near the stock is to it.
A ward records soiled returns and losses; the rest is the linen store's and the laundry's.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET · POST | `/items` | `linen.ward` or `linen.manage` · `linen.manage` | → `LinenItemDto[]` (with average washes) / `SaveLinenItemRequest{id?, code, name, lifeWashes, isActive, version?}` |
| GET | `/wards` | `linen.ward` or `linen.manage` | → the facility's wards in use |
| GET | `/stock` | `linen.ward` or `linen.manage` | → `LinenStock` (each item at the store, wards, laundry and infected; each ward against its par) |
| POST | `/par` | `linen.manage` | `SetParRequest{wardId, lines: [{linenItemId, quantity}]}` |
| GET · POST | `/movements?from&to&kind` | `linen.ward` or `linen.manage` | → the period's movements (at most 92 days) / `RecordLinenRequest{kind, wardId?, infected, process?, temperatureC?, holdMinutes?, condemnReason?, from?, notes?, lines}`; a ward may record only `SoiledReturn` and `Lost` |

Not built: RFID tags on pieces, an outsourced laundry's challan, linen charges.

## Housekeeping — `/api/v1/housekeeping`
Beyond the bed turnaround (Inpatient's terminal cleaning of a bed after discharge, which keeps an unclean bed off the
admission desk's list), housekeeping cleans areas on a schedule and answers the wards.

**Areas on a schedule.** The quality manager sets up each area (code, name, the ward it belongs to, its risk zone: high
for theatres, ICUs and isolation, moderate for wards, low for corridors and offices), how often it is cleaned (daily, so
many times a day up to six, or weekly on set days) and its checklist. The day's board lists every cleaning due with
what was done about it; a cleaning is recorded against the area's checklist, every item answered and one not done saying
why, once per slot.

**Asked for by the wards.** A ward asks for a spill (blood or body fluid, chemical, mercury), a terminal cleaning (a room
or bed after discharge, death or isolation) or anything else. Housekeeping is told at once (a spill as critical); the
response time, from the request to someone on the way (or the cleaning done, if nobody said), is measured against the
kind's target: 15 minutes for a spill, an hour for a terminal cleaning, two hours for anything else, and a late one is
flagged while it waits and afterwards. Each kind is done against its own checklist (a spill: area cordoned, PPE, spill
kit, 1% sodium hypochlorite, waste in the yellow bag; a terminal cleaning: linen and curtains, surfaces top to bottom,
bed and mattress, equipment, floor, waste and sharps).

**Verified by someone else.** Every cleaning, scheduled or asked for, is verified by a supervisor (`housekeeping.verify`)
who did not do it (403 `housekeeping.verify_own`). One found not clean is sent back with what was not clean, the cleaner
is told, and it is done again and checked again.

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET · POST · PUT | `/areas` · `/areas/{id}` | any housekeeping permission · `housekeeping.manage` | → `CleaningAreaDto[]` / `SaveCleaningAreaRequest{code, name, wardId?, riskZone, frequency, timesPerDay, weekDays?, checklist, isActive, version?}`; 409 `housekeeping.code_in_use` |
| GET | `/board?date` | `housekeeping.work`, `.verify` or `.manage` | → `CleaningBoard` (slots due with their latest record; due, not done, to verify, sent back) |
| POST | `/areas/{id}/cleanings` | `housekeeping.work` | `RecordCleaningRequest{date, slot, checklist: [{item, done, note?}], notes?}` (today, or yesterday after midnight); 409 `housekeeping.slot_done` |
| POST | `/cleanings/{id}/verify` | `housekeeping.verify` | `VerifyCleaningRequest{passed, remarks?, version}` (remarks required when not clean); 403 `housekeeping.verify_own` |
| GET · POST | `/requests?open&from&to` · `/requests` | any housekeeping permission · `housekeeping.request` or `.manage` | → open requests by kind, oldest first (or the period's) / `RaiseCleaningRequest{kind, wardId?, location, details?}` → 201 |
| POST | `/requests/{id}/acknowledge` · `/complete` · `/verify` · `/cancel` | `housekeeping.work` · `.work` · `.verify` · `.request` or `.manage` | `{version}` · `CompleteCleaningRequest{checklist, notes?, version}` · `VerifyCleaningRequest` · `CancelCleaningRequest{reason, version}` |
| GET | `/report?from&to` | `housekeeping.verify` or `.manage` | → `HousekeepingReport` (requests by kind: count, median response, late, sent back; scheduled cleanings due, done, verified, sent back) |

Not built: assigning a cleaner to an area or a shift, stock of cleaning materials, and swab cultures of surfaces.

## Integration events
| Event | Direction | Notes |
|---|---|---|
| `ServiceOrderPlaced` (Category `Dietary`, with `AdmissionId`) | handled | creates the diet order (service code `DIET-DIABETIC` or `DIABETIC` → diet type; otherwise NORMAL flagged for review), supersedes the current order, replans today; idempotent per order item |
| `ServiceOrderCancelled` | handled | stops the diet order created from that order item and cancels meals not yet served |
| `PatientDischarged` | handled | completes active diet orders and cancels meals served after the discharge time; cancels the stay's open room orders |
| `AdmissionCancelled` | handled | cancels the stay's open room orders |
| `PatientsMerged` (Patients) | handled | re-points patient ids on diet orders, planned meals, pack issues, canteen bills and room orders |

No integration events are raised.

## Charges (via `IChargePoster`)
| SourceModule | SourceReference | When |
|---|---|---|
| `supportservices.ambulance` | `{tripId}:base`, `{tripId}:km` | when a trip for a registered patient is completed and not waived: the base fare for the vehicle's kind, and `AMB-KM` × kilometres beyond the first 10 |
| `supportservices.roomorder` | `{orderId}:{lineId}` | when the canteen hands a room order over at the bed: each line under the room-order service of its GST rate, at its taxable value (see *Food ordered from the beds*) |
| `supportservices.diet` | `{dietOrderId}:{yyyy-MM-dd}` | once per admission per day when facility setting `supportservices.diet.chargesEnabled` is true and the diet type has a charge service; a day already charged under an earlier order of the same admission is skipped, also when that order was superseded the same day (checked with `IBillingStatusProvider.GetStatesAsync`). Posted and saved when the day's plan is generated (`DailyMealPlanJob` or `POST /meal-plans/generate`) |

## Settings, numbers, notifications, jobs, seed
* Settings: `cssd.biIntervalDays` (whole days a sterilizer's BI test cycle covers the loads without a BI of their own after it, 1 to 7, default 1; lengthening it waits for a second administrator), `cssd.requalificationPasses` (empty BI test cycles in a row that must pass after a failed BI, 1 to 10, default 1; the count in force when a failure is recorded applies to it; AAMI ST79 advises 3 after a failure with no cause found; lowering it waits for a second administrator), `cssd.biMaxIncubationHours` (hours within which a BI is read, 1 to 168, default 48; one unread past it no longer counts as its sterilizer's BI test and CSSD is told; raising it waits for a second administrator), `supportservices.diet.chargesEnabled` (bool, default false; explained on the staff app's Settings page), `supportservices.canteen.staffCreditLimit` (decimal, default 3000; 0 = no limit), `supportservices.roomOrders.dailyLimit` (decimal, default 2000: the most a stay's orders from its bed may come to in a hospital day, GST included; 0 = no limit; raising it waits for a second administrator), `bmw.authorisationNumber`, `bmw.cbwtf`, `bmw.hcfId` (the HCF identifier on every bag's label), `ambulance.waiverApproval` (bool, on unless false; switching it off waits for a second administrator).
* Number series (yearly): `cssd-wash` → `{FAC}CW{YY}{SEQ:6}`, `cssd-cycle` → `{FAC}CS{YY}{SEQ:6}`, `cssd-request` → `{FAC}CQ{YY}{SEQ:6}`, `canteen-bill` → `{FAC}CN{YY}{SEQ:7}`, `canteen-room-order` → `{FAC}RO{YY}{SEQ:6}`, `mortuary-body` → `{FAC}MB{YY}{SEQ:5}`, `ambulance-trip` → `{FAC}AT{YY}{SEQ:6}`, `linen-movement` → `{FAC}LN{YY}{SEQ:6}`. Every number is taken in the transaction of the record it numbers (the bio-medical waste bags and handovers, the mortuary register, ambulance trips and linen movements included), so a save refused or failed after the number was drawn gives it back and leaves no gap in the register (`WasteHandoverNumberTests`, `SupportRegisterNumberTests`).
* Notifications: in-app only — CSSD recall (critical, to the failed load's facility; one per failed BI, for its whole look-back: how far back it goes, the loads recalled and failed, packs and issues, the patients, the loads released early with the patients their packs were used on, and the sterilizer out of use; or, for a released load whose cycle record does not show a valid cycle, its own packs) and count discrepancy (warning) to `cssd.recalls`; a BI unread past the longest incubation (warning, once per load) to `cssd.release`; urgent request (warning) to `cssd.process`. The recall alert and the unread-BI alert go through the outbox (`supportservices.cssd-alert`, local lane), queued in the transaction of the recall or of the mark that the BI's holders were told: neither is saved without its alert, and an alert that fails to go out is tried again.
* Jobs: `DailyMealPlanJob` — at start-up and hourly when `PlatformOptions.RunsJobs`: generates/refreshes today's and tomorrow's plans for every facility and posts today's diet charges when enabled. `BiologicalIndicatorOverdueJob` — at start-up and every 15 minutes when `PlatformOptions.RunsJobs`: tells each facility's `cssd.release` holders of each BI a load carries that is still unread past `cssd.biMaxIncubationHours`, once.
* Seed `SupportServicesSeeder` (Order 170, every installation, idempotent by code): service items `DIET-STD` (Rs. 300/day), `DIET-THER` (Rs. 450/day), `DIET-ENT` (Rs. 400/day), and the ambulance fares `AMB-BLS` (Rs. 1,000), `AMB-ALS` (Rs. 2,500), `AMB-PTS` (Rs. 800), `AMB-HEARSE` (Rs. 1,200) and `AMB-KM` (Rs. 25 a km), SAC 999315; the room-order services `FOOD-ROOM-0`, `-5`, `-12`, `-18` and `-28` (no price of their own, SAC 996333); 13 diet types (NORMAL, SOFT, SEMI-SOLID, LIQUID, CLEAR-LIQUID, DIABETIC, RENAL, CARDIAC, HIGH-PROTEIN, LOW-FAT, BLAND, RT-FEED, NPO); a linen list for the default facility (bed sheet, draw sheet, pillow cover, patient gown, OT gown, towel, blanket, with their expected washes); 8 instrument sets for the default facility (MAJOR-TRAY, MINOR-TRAY, LSCS-SET, DELIVERY-SET, DRESSING-SET, SUTURE-SET, CATH-SET, LAPARO-SET); a 28-item canteen menu (idli, dosa, meals, thali, biryani, tea, coffee, snacks, juices, sweets, packaged water and biscuits with tracked stock; HSN 220190 for water, 190531 for biscuits and 080119 for tender coconut, SAC 996333 for everything made in the canteen).

## Tables (schema `supportservices`)

Bio-medical waste: `waste_bags` (unique `barcode`; `handover_weight_kg`), `waste_handovers` (unique `number`;
`mismatched_bags`), `waste_accidents`.

Housekeeping: `cleaning_areas` (unique `code` per facility), `cleaning_records` (one standing cleaning per area, day and
slot; one sent back makes way for the next), `cleaning_requests`.

Canteen bills keep `cancel_requested_by(_name)`, `cancelled_by_name`, `refund_mode` and `refund_amount`, and
`approval_code`, `card_last4` and `terminal_sale_id` when paid on the terminal; ambulance trips keep
`charge_waived_by(_name)`, `charge_waived_at` and `waiver_requested_by_name`.

Ambulance: `ambulance_vehicles` (unique registration), `ambulance_trips` (unique `number` per facility; one open trip per vehicle).

Linen: `linen_items` (unique `code` per facility), `linen_holdings` (one count per item at each place; never below 0),
`linen_movements` (unique `number` per facility), `linen_movement_lines`.

Mortuary: `mortuary_slots` (unique `code` per facility), `body_records` (unique `number` per facility; one body in
storage per slot).

`instrument_sets` (`is_implant_set`), `instrument_set_items`, `cssd_requests`, `cssd_request_lines`, `soiled_receipts`,
`soiled_receipt_lines`, `wash_cycles`, `wash_cycle_trays`, `sterilization_loads` (`sterilizer_key`, generated from
`sterilizer_name` and indexed with `facility_id` and `started_at`; `carries_biological_indicator`, null for loads made
before it; `class5_integrator`, `early_release`, `early_release_reason`, `recalled_by_load_id`; for a failed BI
`requalification_passes` and `requalified_at`; `bi_overdue_alerted_at`, with a partial index on `completed_at` of the BIs
still to read), `sterile_packs` (with `wash_cycle_id`, `released_early`),
`set_issues`, `diet_types`, `diet_orders`,
`planned_meals`, `menu_items` (`offered_to_rooms`), `canteen_stock_movements`, `canteen_sales`, `canteen_sale_lines`,
`staff_credit_entries`.

Food ordered from the beds: `room_order_points` (a bed's QR code: unique `token` and unique `bed_id`, in use or retired),
`room_orders` (unique `order_number`; the admission, patient and bed it was placed from, `for`, status and its times,
`business_date`, notes, who delivered or cancelled it and why), `room_order_lines` (item name, HSN/SAC, price, GST rate
and amount as ordered).
