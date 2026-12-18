# HR module (HRMS + biometric attendance)

Project: `src/server/Modules/HyFib.HealthCare360.Modules.HR` · schema `hr` · depends on Platform only (layer 2).
Covers SRS **HR-01..08** (employee master, designations, shift rostering, biometric attendance, leave, payroll with
PF/ESI/PT/TDS, payslips, credential expiry), **HR-09..13** (overtime marked on the attendance reader, applied for in HC360
and approved by Operations then HR, reconciled against the reader month by month and paid once with the salary; pay by
the hour), **INT-BIO** (ZKTeco-style attendance terminals) and **ROS-01..09** (roster periods, rules, coverage, rotations, swaps, and doctors' OPD slots following the
roster).

## Permissions

| Permission | Default roles | Purpose |
|---|---|---|
| `hr.employees.read` | HrManager, HospitalAdmin | View employees, designations, credentials |
| `hr.employees.manage` | HrManager, HospitalAdmin | Add/edit employees, bank details, designations, leave policies; separation |
| `hr.attendance.manage` | HrManager, HospitalAdmin | Terminals, attendance, holidays, regularisation approvals |
| `hr.roster.manage` | HrManager, HospitalAdmin | Shifts and duty roster: periods (publish, lock), rules, coverage minimums, rotations; approves swap and change requests (never their own) |
| `hr.leave.approve` | HrManager, HospitalAdmin | Approve leave for anyone; credit/adjust balances |
| `hr.payroll.process` | HrManager, HospitalAdmin | Salary structures, inputs, processing |
| `hr.payroll.approve` | HrManager, HospitalAdmin | Approve/reopen/pay/lock payroll, bank file, PT slabs |
| `hr.credentials.manage` | HrManager, HospitalAdmin | Licences/certifications; receives expiry alerts |
| `hr.overtime.operations` | HospitalAdmin | The first of overtime's two approvals, an Operations Department manager's: grant it to the role the Operations managers have |
| `hr.overtime.approve` | HrManager, HospitalAdmin | The second and final approval of overtime, HR's |
| `hr.self` | all staff roles | Self-service (own published roster, swap and change requests) and reporting-manager approvals |

Reporting managers approve their direct reportees' leave and regularisations through `/me/team/...` with `hr.self`.
The service re-checks the reporting line. HR (`hr.leave.approve` / `hr.attendance.manage`) can decide requests only
for employees of the facility they are working in, and apply for leave, ask for a correction or cancel leave on an
employee's behalf only for those employees too (403 `hr.not_approver`). Nobody can approve their own request, nor decide
a correction of their own attendance asked for by a colleague (403 `hr.attendance_own`), nor (as HR) cancel their own
leave (403 `hr.leave_own`: it is withdrawn under My HR). Payroll follows maker-checker: nobody who made the month approves
it (403 `payroll.maker_checker`): whoever processed it at any time (`payroll_runs.processed_by_user_ids`), entered or took
off one of its inputs (soft-deleted ones included), or asked for a change to it that was approved (an earning, an
override, an import, a deduction taken off, a leave encashment). What an approval made is saved by its approver, who
checked it; it was made by whoever asked for it, so the approver of an input may still approve the month.

**Maker-checker (slice 11, MAKER-CHECKER.md).** These wait in the approvals inbox (`platform.approval_requests`) for a
second person, never the one who asked (`approval.self`) and never the employee whose pay or leave it is; until approved,
what is in force stays in force, and the approval is audited with both names:

| Kind | Asked by | Approved by | What waits |
|---|---|---|---|
| `hr.bank_details` | `hr.employees.manage` | `hr.payroll.approve`, not the employee (`hr.bank_details_own`) | A salary's bank account, IFSC, bank or payment mode (cash, cheque, bank transfer); a new employee's first account too. Audited with the account masked to its last four digits; the employee is told |
| `hr.salary_structure` | `hr.payroll.process` | `hr.payroll.approve` | A salary structure (revision); made only over the latest structure as asked (`approval.stale`) |
| `hr.payroll_input` | `hr.payroll.process` | `hr.payroll.approve` | An additional earning, a loss-of-pay override or a TDS override. A deduction is added at once |
| `hr.payroll_import` | `hr.payroll.process` | `hr.payroll.approve` | An imported file with an earning in it, as a whole. A file of deductions only is imported at once |
| `hr.payroll_input_remove` | `hr.payroll.process` | `hr.payroll.approve` | A deduction another module posted (canteen credit), or another person entered, taken off. One's own entry, and an earning or override, are removed at once |
| `hr.minimum_wage` | `hr.payroll.approve` | `hr.payroll.approve` | A state's minimum wage lowered or cleared, or changed for a month whose payroll is not yet approved. A raise for a month still to come is made at once |
| `hr.leave_adjust` | `hr.leave.approve` | `hr.leave.approve`, not the employee (`hr.leave_own`) | A manual leave credit. A debit is made at once; the yearly credit (by rule) stays automatic |
| `hr.attendance_exempt` | `hr.employees.manage` | `hr.payroll.approve`, not the employee (`hr.pay_own`) | An existing employee exempted from attendance (loss of pay only for unpaid leave), asked for by saving the record with `isAttendanceExempt` on; until approved, attendance decides the pay. A new employee's exemption is made with the record, as their payment mode is, and shown ("Attendance") to whoever approves their salary structure, through which alone it reaches pay; taking an exemption away is made at once. Approved, a payroll already processed with the employee goes back to draft. Audited `employee.attendance_exempted` with both names |

Nobody makes a change to their own pay or salary structure, nor approves one (403 `hr.pay_own`), nor adjusts their own
leave balance or decides their own leave request (403 `hr.leave_own`). Nobody edits or separates their own employee record,
nor links their own sign-in to an employee record (403 `hr.employee_own`): the link is how their own pay and leave are kept
from them. HR staff take leave too: they apply under My HR like anyone else (the HR leave screens and the HR overview
offer *Apply for my leave*), their reporting manager or someone else who decides leave is told, not they, and their own
request shows no decision buttons to them. A sign-in is linked to one current record at most; a separated record keeps its link, so its full and final
settlement is still kept from its employee, and a rejoiner's new record takes the same sign-in (the unique index counts
records not separated). `GET /api/v1/hr/payroll/pending-changes?runId&employeeId`
and `GET /api/v1/hr/leave/balances/pending?employeeId` list what waits; `EmployeeDetail.pendingPaymentDetails` the
payment details asked for.

**Overtime is approved twice (maker-checker slice 17, MAKER-CHECKER.md).** An overtime request is approved first by an
Operations Department manager (`hr.overtime.operations`) and then by HR (`hr.overtime.approve`). The two approvers are two
different people, and neither is the one who asked for the overtime nor the employee whose overtime it is. These rules
are checked on the request itself, by user id, so a hospital administrator who holds both permissions still needs a
second person: 403 `overtime.self`, `overtime.own` and `overtime.same_approver`. The decisions are kept on the request,
as a leave request's are, not in the approvals inbox: both approvers' names, times and notes, data-audited. A request
says the overtime may be paid; it does not prove the work. The attendance reader does (*Overtime*, below).

## Endpoints

All list endpoints accept `page, pageSize, search, sort, desc` and return `{ items, page, pageSize, totalCount }`.

### Employees and masters
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/hr/employees` | employees.read | filters `departmentId, designationId, status, employmentType, includeSeparated`; sort `code,name,joiningDate,department` → `EmployeeListItem` (phone masked) |
| GET | `/api/v1/hr/employees/{id}` | employees.read | → `EmployeeDetail` (bank account, IFSC and PAN masked only) |
| POST | `/api/v1/hr/employees` | employees.manage | `SaveEmployeeRequest` (optional `bank`) → 201 `EmployeeCreated {id, employeeCode, bankApprovalId}`: the payment mode is saved, a bank account given waits (`hr.bank_details`) |
| PUT | `/api/v1/hr/employees/{id}` | employees.manage | `SaveEmployeeRequest` (`version` required; `pan`: null = keep, "" = remove) → 204; a payment mode other than the one in force, or `isAttendanceExempt` turned on, is asked for in the same save → 202 the approval request (`hr.bank_details` or `hr.attendance_exempt`, one at a time: 400 on `isAttendanceExempt` for both), the rest saved; one's own record → 403 `hr.employee_own` |
| PUT | `/api/v1/hr/employees/{id}/bank-details` | employees.manage | `UpdateBankDetailsRequest {paymentMode, bankName, accountNumber, ifsc, confirmSharedAccount, reason, version}` (no account keeps the one on record) → 202 the approval request (`hr.bank_details`); 409 `employee.bank_account_shared` when another current employee is paid into the same account, `approval.already_requested` while a change waits |
| POST | `/api/v1/hr/employees/{id}/separate` | employees.manage | `SeparateEmployeeRequest {lastWorkingDay, reason, note, version}` → 200 `SeparationOutcome {warnings}`; one's own record → 403 `hr.employee_own`. A separation is recorded as it happened, whatever was paid already. It records an exit that has happened: a last working day after today (the facility's day, India Standard Time) is refused with 400 `validation` on `lastWorkingDay` ("still to come"), and one before the joining date likewise. Until the day comes the employee is put on notice (status *On notice*) and is separated on or after it; today and any earlier day are recorded. Roster entries after the last working day are removed; pending leave is cancelled, approved leave starting after it is cancelled and leave running past it ends with it, all the days after it given back to the balance (the full and final settlement pays out encashable leave), so the balance agrees with the leave register. Days of paid leave in a month whose payroll is approved, paid or locked were paid with that month: they go back too, and their pay is recovered in the full and final settlement with the other days after the last working day (audited `leave.separation_paid_days`). A processed payroll of the last working day's month or after goes back to draft. The warnings name what a payroll already approved paid for days after the last working day, to recover in the full and final settlement: those leave days, and the full salary of an approved month with days after the last working day (the month it falls in, unless it is that month's last day, and any after it). The practitioner link is let go (a clinician who rejoins is linked by the new record, whose registrations are the ones read for prescribing); a lapse that lifts is audited `employee.practitioner_link_lapse_lifted`, and a separated doctor's lapse stops blocking prescribing from then, until their sign-in is disabled (user administrators are told to). The sign-in link stays |
| GET/POST/PUT | `/api/v1/hr/designations[/{id}]` | read: employees.read or .manage; write: employees.manage | `SaveDesignationRequest {code, name, category, grade, isActive, version}` |
| GET | `/api/v1/hr/credentials` | credentials.manage or employees.read | `expiringWithinDays, type, departmentId` → `CredentialDto` (with `stage`, `daysToExpiry`), soonest expiry first |
| GET/POST | `/api/v1/hr/employees/{employeeId}/credentials` | GET: credentials.manage or employees.read; POST: credentials.manage | `SaveCredentialRequest {type, name, number, issuingAuthority, issuedOn, expiresOn, fileId, notes}` |
| PUT/DELETE | `/api/v1/hr/credentials/{id}` | credentials.manage | changing `expiresOn` restarts the reminder cycle. Medical and nursing council registrations also decide whether the clinician may be rostered and may prescribe (*A lapsed council registration*) |

### Shifts and roster
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/hr/shifts` | roster.manage, attendance.manage or employees.read | → `ShiftDto[]` |
| POST/PUT | `/api/v1/hr/shifts[/{id}]` | roster.manage | `SaveShiftRequest {code, name, startTime, endTime, breakMinutes, graceMinutes, isNightShift, allowsOpd, halfDayMinutes?, fullDayMinutes?, overtimeThresholdMinutes, color}`; `allowsOpd` (true unless set; the seeded night shift `NGT` false): whether a doctor on the shift sees outpatients (*Doctors' slots follow the roster*, below) |
| GET | `/api/v1/hr/roster?from&to&departmentId&employeeId` | roster.manage or attendance.manage | ≤ 62 days → `RosterEntryDto[]` (each with its `periodId`) |
| GET | `/api/v1/hr/roster/board?from&to&departmentId&category&search&page&pageSize` | roster.manage or attendance.manage | ≤ 42 days → `PagedResult<RosterBoardRowDto {employeeId, employeeCode, employeeName, departmentId, departmentName, designationName, category, isDoctor, entries[]}>`: the staff on the rolls in the range (or with duties in it), of the department and staff category (from the designation), searched by name or code, by department then name; 50 a page, at most 100. The month board's rows, with no cap on staff |
| POST | `/api/v1/hr/roster/check` | roster.manage | `SaveRosterRequest` → `RosterCheckResult {canSave, hasWarnings, conflicts, needsOverrideReason}` (dry run; `needsOverrideReason` when someone's council registration has lapsed on a day they are put on a shift) |
| PUT | `/api/v1/hr/roster` | roster.manage | `SaveRosterRequest {assignments[{employeeId,date,shiftId or isWeekOff,notes}], replaceExisting=true, acknowledgeWarnings, replacing?[{id,version}], overrideReason?, changeReason?, remove?[{id,version}]}` → `RosterSaveResult`; 409 `roster.conflicts` (errors), `roster.registration_lapsed` (give `overrideReason`, at least 10 characters; `data` lists the lapsed registrations and the warnings, to answer together) or `roster.warnings` (acknowledge to save), `data` = `RosterConflictDto[]`; 422 `roster.reason_required` (a published period changes only with `changeReason`, at least 10 characters) or `roster.period_locked`; 400 on `overrideReason` shorter than 10 characters. `remove` takes away, in the same save, the entries of cells the planner cleared, at the versions seen |
| POST | `/api/v1/hr/roster/copy-week` | roster.manage | `CopyRosterWeekRequest {sourceWeekStart, targetWeekStart, departmentId, acknowledgeWarnings, overrideReason?, changeReason?}`, with a save's checks and refusals |
| DELETE | `/api/v1/hr/roster/{id}?reason` | roster.manage | 204; `reason` needed in a published period, refused in a locked one |
| GET/POST | `/api/v1/hr/roster/periods[?from&to&departmentId]` | GET roster.manage or attendance.manage; POST roster.manage | `CreateRosterPeriodRequest {departmentId?, fromDate, toDate, name?}` (≤ 62 days; no department: the whole facility) → 201; 409 `roster.period_overlap` when a period of the same department (or the facility) covers any of its days |
| GET | `/api/v1/hr/roster/periods/{id}`, `/{id}/revisions` | roster.manage or attendance.manage | `RosterPeriodDto {departmentId, fromDate, toDate, name, status, publishedAt, lockedAt, revisionCount, entries, version}`; `RosterRevisionDto[] {number, kind (Published, Changed, Swap, Locked), reason, changedByName, changedAt, acknowledged, changes[{employeeId, employeeName, date, before, after}]}` |
| GET | `/api/v1/hr/roster/periods/{id}/review` | roster.manage | → `RosterPeriodReview {canPublish, needsReason, conflicts, gaps}`: every rule breach in the period (blocks and warnings) and every coverage gap |
| POST | `/api/v1/hr/roster/periods/{id}/publish` | roster.manage | `{version, reason?}` → `RosterPeriodDto`; 422 `roster.publish_blocked` (a block stands, `data` the conflicts), `roster.publish_unacknowledged` (warnings or gaps, and no reason), `roster.period_not_draft` |
| POST | `/api/v1/hr/roster/periods/{id}/lock` | roster.manage | `{version}` → `RosterPeriodDto`; 422 `roster.period_not_published` |
| POST | `/api/v1/hr/roster/periods/{id}/rotation` | roster.manage | `ApplyRotationRequest {patternId, members[{employeeId, startStep}], from?, to?, overwrite}` → `RosterSaveResult`; a draft only (422 `roster.rotation_not_draft`), members of the period's department |
| GET/POST/PUT/DELETE | `/api/v1/hr/roster/rotations[/{id}]` | roster.manage | `SaveRotationPatternRequest {name, steps[] (shift codes, OFF for a week off; at most 56), isActive, version?}` (PUT with the version); 400 on a code that is not an active shift |
| GET/PUT/DELETE | `/api/v1/hr/roster/rules[/{scope}]` | roster.manage | `scope` `default` (everyone at the facility) or a staff category; `SaveRosterRulesRequest {minimumRestHours, restSeverity, maxHoursPerDay?, dailySeverity, maxHoursPerWeek?, weeklySeverity, maxConsecutiveNights?, nightsSeverity, leaveSeverity, registrationSeverity, version?}` (the first save creates the set); DELETE takes a category's own rules away (422 `roster.rules_default` for `default`) |
| GET | `/api/v1/hr/roster/coverage?from&to&departmentId&shortOnly` | roster.manage or attendance.manage | ≤ 62 days → `CoverageDayDto[] {date, departmentId, shiftId, shiftCode, category, required, rostered, isShort}` |
| GET/POST/PUT/DELETE | `/api/v1/hr/roster/coverage/minimums[/{id}]` | GET roster.manage or attendance.manage; writes roster.manage | `CreateCoverageMinimumRequest {departmentId, shiftId, category, minimum (1 to 50)}` (409 `roster.minimum_exists`), `UpdateCoverageMinimumRequest {minimum, version}` |
| GET | `/api/v1/hr/roster/swaps?status` | roster.manage | → `RosterSwapDto[]`: the facility's swap and change requests, with the approval that decides each (`approvalId`, `approvalVersion`) |

**Roster periods (ROS-01).** A period is a department's roster, or the whole facility's (no department), for up to 62
days; periods of one department (or of the facility) never overlap, and a cell belongs to its department's period
covering the day, else the facility's (`RosterPeriodRules.For`; each cell records it, `RosterEntry.PeriodId`). A period
is `Draft`, then `Published`, then `Locked`:
* **Draft:** planned freely; rule breaches are reported as warnings and wait for publishing.
* **Publishing** (`POST /publish`) is refused while a block stands, and needs a reason that acknowledges every warning
  and every coverage gap (the review lists them). The reason, and what it acknowledged, are revision 1; the staff on the
  roster are told (`Roster published`); audited `roster.published`.
* **Published:** a change (a save, a copied week, a removal, an approved swap) needs `changeReason` (at least 10
  characters) and is a revision: who, when, the reason, and each cell before and after. A block is never saved into it;
  warnings are acknowledged as before. The staff whose duties change are told, with the reason.
* **Locked** (`POST /lock`, from published): read-only, because attendance and payroll rely on it (422
  `roster.period_locked`); audited `roster.locked`.

Saves, publishing and locking take the facility's roster lock (`RosterLocks`), so a publish never misses a save made at
the same moment. Staff see only published (or locked) rosters in self-service; a cell planned before periods existed is
shown as before, and a day no period covers is planned as before periods existed.

**Rules (ROS-03, `RosterRuleBook`, `RosterConflictDetector`).** Overlapping duties, a shift and a week off on the same
day, duplicates and rostering outside employment are always **errors**. The others are set per facility, for everyone
(`default`) and per staff category (from the designation), each `Warn` or `Block`:
* the fewest hours of rest between the end of one day's duty and the start of the next day's (in place of the fixed 8 h);
* the most hours of duty a day and a week (net of breaks, counted on the day a duty starts; weeks run Monday to Sunday);
* the most night shifts on consecutive days;
* a duty on a day of approved leave, and a duty on a day the council registration has lapsed (as a warning it still
  needs the planner's `overrideReason`, below).

A category with no rules of its own follows the facility's; a facility with none set has the defaults: 8 h rest, 8 h a
day and 48 h a week (the Tamil Nadu Shops and Establishments Act, as warnings because 12-hour hospital shifts are
common), 4 nights in a row, every one a warning. A contiguous double duty on one date is allowed.

**Coverage (ROS-04).** A minimum is the fewest staff of a category a department needs on a shift every day (an ICU's
nights: two nursing staff, one doctor). The staff who count are rostered on that shift that day, of the department and
the category, and not on approved leave (`CoverageCalculator`). `GET /coverage` lists each day against each minimum; the
board marks the days short; publishing with a gap needs the reason.

**Rotations (ROS-05, `RotationGenerator`).** A pattern is a repeating sequence of shift codes (`OFF` for a week off),
one step a day. Applied to a draft period for some of its department's staff, each from a step of their own, it fills
the chosen days (the whole period by default) with a save's checks; days already planned are kept unless `overwrite`.
Audited `roster.rotation_applied`.

**Swaps and changes (ROS-06, `RosterSwapService`).** From self-service a staff member asks to swap one of their own
published duties still to come with a colleague's in the same department (colleagues' published duties are listed by
`GET me/roster/colleagues`), or asks HR to change one (to another shift, or a week off), with a reason of at least 10
characters. The colleague agrees or declines (`POST me/roster/swaps/{id}/accept` or `decline`); the requester may
withdraw while the colleague has not answered (`cancel`). Once agreed (a change: at once), the request waits in the
approvals inbox as kind `hr.roster_swap`, for a `hr.roster.manage` holder other than the two people. Approving applies it
to the published roster as a revision (kind `Swap`), with the rules checked again; a request whose duties changed since
it was asked is refused (`approval.stale`) and must be asked afresh. Both people are told at each step. One open request
per duty (`roster.swap_open`); not with oneself, across facilities, for a past day, or in a draft or locked period
(`roster.swap_*`). Once a request waits for HR, the requester cannot withdraw it from self-service: HR rejects it.

**Doctors on the roster (ROS-02).** A doctor is the employee record linked to the practitioner (`Employee.PractitionerId`,
one live record at most); the board marks them. A consultant not on the payroll is entered as an employee of
employment type `Consultant`, linked to the practitioner; payroll runs then list them as having no salary structure (a
warning). A practitioner with no employee record is not rostered, and their weekly schedule alone decides their slots.

**Doctors' slots follow the roster (ROS-07).** HR implements `IDoctorDutySource` (below). Approved leave (half days split
at 13:00) always takes a doctor's slots away. On a day a published or locked period of a facility has the doctor in it
(any cell, a week off included), their OPD slots at that facility are only within their duties on shifts that allow OPD
(a night shift's into the next morning); on any other day their weekly schedule applies unchanged. Approving a leave,
cancelling an approved one, publishing a period and changing a published one tell Scheduling's listener in the same
transaction (`DoctorDutyNotices`), which flags the bookings left outside duty and tells their patients, as for a leave
entered in Scheduling (`docs/modules/scheduling.md`). A change to a shift's hours or `allowsOpd` does not look again at
bookings already made.

**A lapsed council registration.** A shift on a day the employee's medical council registration (a doctor's: the Tamil
Nadu Medical Council, TNMC, another State Medical Council or the national register) or nursing council registration (a
nurse's: the Tamil Nadu Nurses and Midwives Council, TNNMC) has lapsed is kind `RegistrationLapsed`, severity
`Override`. The roster is saved only with `overrideReason`, the planner's reason for rostering them anyway (at least 10
characters once trimmed; the check reports `needsOverrideReason`). Each employee rostered over it is audited
`roster.registration_override` at **Critical**, with the reason, the days and the registration found. The reason
neither acknowledges the warnings nor saves an error. A week off needs no registration. The duty roster screen (a save,
and *Copy last week*) asks for the reason in a dialog that lists the lapsed registrations with the save's warnings;
saving with the reason confirms those warnings too.

What *lapsed* means (`CouncilRegistrations`, the same rule as the prescribing check's, `IRegistrationStanding` below):
* HR records at least one credential of the type (`MedicalCouncilRegistration` or `NursingCouncil`) for the person that
  has expired before the day, and none of them is valid on the day. A credential is valid from its `issuedOn` (when
  recorded) up to and including its `expiresOn`; one with no `expiresOn` is for life. A renewal issued after the day does
  not cover it, so a gap between expiry and a later-dated renewal is lapsed. A registration entered in advance with
  nothing expired before it (issued after the day, with no earlier one on record) is **not yet in force and is treated
  exactly like no registration on record**: not a lapse, and it blocks nothing. The message names the one that expired
  last, its number and its expiry date.
* A shift is judged on every date it covers: a night duty from 21:00 to 07:00 starting on the expiry day runs into the
  first lapsed day and is held (`RosterConflictDetector`).
* Duties already on the roster before a registration lapsed are not flagged again, as for the other roster rules: only new
  or changed cells are checked. HR's reminders at 30 days, 7 days and expiry are the signal for those.
* A renewal after a gap is a new credential. Editing a council registration in place so that its `issuedOn` moves past its
  old `expiresOn` (`PUT /api/v1/hr/credentials/{id}`) is refused: 422 `credential.renewal_as_new`, asking for the
  renewal to be added as a new credential, so the gap stays on record as a lapse. An edit that keeps the issue date on or
  before the old expiry (a later `expiresOn`, a corrected name or number) is an ordinary edit and counts as a renewal.
  Credentials recorded in any facility count; a removed one does not.
* **Lifting a lapse is audited, whatever way it is done.** HR works out the employee's lapses (`CouncilRegistrations.LapsesOn`,
  today in India) before and after every credential create (`POST /employees/{id}/credentials`), update (`PUT`) and
  delete (`DELETE`), and when an employee record's `practitionerId` is moved or cleared (`PUT /employees/{id}`, away from a
  practitioner whose registration has lapsed). A council whose registration had lapsed and no longer does is audited at
  Warning, naming the action (added, edited, removed, practitioner link changed), the lapsed registration, the new
  credential and who did it: `credential.registration_lapse_lifted` (added or edited, including a different `type`),
  `credential.registration_removed`, `employee.practitioner_link_lapse_lifted`. An edit that leaves the registration lapsed
  (an expiry corrected to another day in the past) lifts nothing and is not audited here. A renewal entered as a new
  credential is audited too: the entry is the review's trail, not a refusal. Saving a medical or nursing council registration
  with no `expiresOn` (a registration for life) needs `notes` that say so ("lifetime" or "for life"; a bare "life", as in
  "wildlife", does not): 400 on `notes` otherwise. No renewal certificate is asked for. Not built: a second person's approval
  of the change, or a notice to the medical superintendent when an overridden prescription carries a registration alert (the
  Critical audit entry is what is reviewed).
* A doctor's OPD sessions and appointment booking (Scheduling) are not checked against the registration: patients can still
  be booked with a lapsed doctor, whose prescriptions are then blocked at signing (`docs/modules/clinical.md`).
* **No registration recorded is not a lapse.** HR goes live in wave 6, after the doctors start prescribing in wave 3, so
  until a doctor's or nurse's registration is entered in HR nothing is blocked for want of one. Entering each
  clinician's registrations, with their expiry dates, is part of HR's go-live.

### Biometric attendance (INT-BIO)

INT-BIO's other parts are elsewhere: checking a patient's identity with their Aadhaar fingerprint is in the Patients
module ([clinical.md](clinical.md#identity-checks-int-bio)); staff fingerprint sign-in at workstations is not built,
because it needs an Aadhaar AUA licence and an Aadhaar Data Vault (see
[integrations.md](integrations.md#not-implemented-here)). Attendance terminals match fingerprints on the terminal and
send HC360 only the punch.

| Method | Path | Permission | Notes |
|---|---|---|---|
| GET | `/api/v1/hr/biometric-devices` | attendance.manage | `BiometricDeviceDto` incl. `isOnline` (heard from in the last 10 min; a terminal HC360 reads: read successfully within its quiet window, below), `connection`, `pullAddress`, `pullPort`, `pullEveryMinutes`, `lastPullAt`, `lastPullError`, `clockOffsetSeconds`, `offlineSince`, and what a terminal HC360 reads last said about itself: `firmware`, `reportedModel`, `userCount`/`userCapacity`, `fingerprintCount`/`fingerprintCapacity`, `faceCount`/`faceCapacity`, `recordCount`/`recordCapacity`, `infoReadAt` (each null when it never said) |
| GET | `/api/v1/hr/biometric-devices/{id}/users` | attendance.manage | Reads the people enrolled on a terminal HC360 reads, now → `TerminalUsersResult {success, error, readAt, users, notEnrolled}`: `users` = `TerminalUserDto {pin, name, isAdministrator, isDisabled, employeeId, employeeCode, employeeName, employeeStatus, leavingDate (a leaver's), unmatchedPunches}`, `notEnrolled` = `NotEnrolledEmployeeDto {employeeId, employeeCode, employeeName, pin}` (*The people on a terminal*, below). A terminal that pushes, is switched off in HC360 or is being read at that moment → `success: false` with why |
| GET | `/api/v1/hr/biometric-devices/reading` | attendance.manage | → `AttendanceTerminalReading {provider, problem}`: how this facility's terminals are read (`zkteco`, `simulator`), or why they cannot be |
| POST | `/api/v1/hr/biometric-devices` | attendance.manage | `SaveBiometricDeviceRequest {serialNumber, name, location, departmentId, model, allowedIpAddress, isActive, connection (Push \| Pull), pullAddress, pullPort (4370), pullEveryMinutes (10, at most 1440)}` → 201 `DeviceKeyIssued {deviceId, serialNumber, apiKey}`; the key is shown once and stored as a SHA-256 hash. A terminal HC360 reads gets no key (`apiKey` null) |
| PUT | `/api/v1/hr/biometric-devices/{id}` | attendance.manage | serial number is immutable |
| POST | `/api/v1/hr/biometric-devices/{id}/rotate-key` | attendance.manage | → new `DeviceKeyIssued` (audited) |
| POST | `/api/v1/hr/biometric-devices/{id}/read` | attendance.manage | Reads the terminal now → `TerminalPullResult {success, error, read, earlier, punches: PunchIngestResult, clockOffsetSeconds}` |
| POST | `/api/v1/hr/biometric-devices/{id}/set-clock` | attendance.manage | Sets a terminal HC360 reads to the hospital's time → `TerminalClockResult {success, error}`; audited as `biometric_device.clock_set` |
| POST | `/api/v1/hr/biometric-devices/{id}/training-punch` | attendance.manage | `TrainingPunchRequest {pin}` → 204: a punch now on the training terminal (simulator only); 422 `biometric.training_punch` with the reason otherwise |
| GET | `/iclock/cdata?SN=…&options=all` | **anonymous**, rate limit `device` (per serial number) | ADMS handshake (text). Requests attendance logs only; operation logs and photos are suppressed and fingerprint templates are never requested |
| POST | `/iclock/cdata?SN=…&table=ATTLOG&Stamp=…` | **anonymous**, `device` | body `PIN\tYYYY-MM-DD HH:MM:SS\tstatus\tverify…` per line, ≤ 1 MB → `OK: n`; other tables → `OK` (not stored) |
| GET | `/iclock/getrequest?SN=…` | **anonymous**, `device` | → `OK` (HC360 never sends terminal commands) |
| POST | `/api/v1/hr/attendance/device-punches` | **anonymous**, `device` (per key); headers `X-Device-Serial`, `X-Device-Key` | `DevicePunchBatch {punches[{pin, punchedAt (ISO with offset), direction?, verifyMode?}]}` (≤ 1000) → `PunchIngestResult {accepted, duplicates, unknownPins, rejected}` |

Only registered, active serial numbers are served. A device can optionally be pinned to one IP address. Unknown
serials get 403, and the attempt is written to `integrations.integration_logs`. Punches are de-duplicated per device.
Punches more than 10 min in the future or more than 90 days old are refused. Punches from PINs that are not yet
mapped are kept and linked when HR assigns the PIN. Terminal times are interpreted in IST.

**Terminals HC360 reads (pull).** A terminal that cannot push is registered with `connection: Pull`, its IP address
on the device network and port. `BiometricPullService` reads it through the Platform's `IAttendanceTerminalClient`
(ZKTeco/eSSL protocol on TCP 4370, or the training simulator; see
[integrations.md](integrations.md#biometric-attendance-terminals-int-bio), settings `integrations.biometric`):

* `BiometricPullJob` reads every active terminal whose interval has passed, once a minute at most, four terminals at a
  time so an unreachable one waiting out its timeout does not hold up the others; Read now does the same at once. One
  read of a terminal runs at a time, across nodes (advisory lock per terminal).
* A terminal keeps every punch, so a read returns them all. Punches from more than two days before the latest one
  already read (`pulled_up_to`), or more than 90 days old, are left out (`earlier`); the rest go through the same intake
  as pushed punches (source `Pull`), which leaves out those already received.
* After a read, `clockOffsetSeconds` says how far the terminal's clock is out. More than two minutes is pointed out on
  the screen, and HR can set the terminal's clock to the hospital's time.
* A read that fails keeps its reason in `lastPullError`. Reads update the terminal with set-based updates, as pushes do,
  so reading every few minutes does not fill the audit trail.
* Addresses are IP addresses only, and never a loopback, link-local (cloud metadata), multicast or broadcast address.
* A terminal set to be read sends nothing, so it gets no device key, and punches pushed in its name (ADMS or the punch
  API, even with a key it had while it pushed) are refused and logged as `device.refused`.
* A read also asks the terminal what it holds and has room for (people, fingerprints, faces, attendance records), its
  firmware and its model name, kept on the terminal (`BiometricDeviceDto` above); what it does not say this time keeps its
  value from before, and a terminal that cannot give its firmware or model still has its punches read. When the room for
  attendance records or for people is 90 % used (`BiometricDevice.MemoryWarningPercent`), `hr.attendance.manage` holders
  of its facility are told once, with what to do: clear the old attendance records on the terminal (HC360 has its punches
  up to the last read; a full terminal stops keeping punches, or overwrites the oldest, as set on it), or remove the
  people who have left. `memory_warned_at` records the warning; it clears once the terminal has room again, so it warns
  again the next time it fills. The terminals screen shows the warning on the terminal's row.

**Quiet terminals.** An active terminal that was working and is not heard from for 30 minutes (a terminal HC360 reads:
two missed reads plus five minutes, if longer) is reported once to `hr.attendance.manage` holders of its facility, with
why when a read failed, and logged as `terminal.quiet`. `offlineSince` records it; it clears, and `terminal.back` is
logged, as soon as the terminal calls or is read again.

**The people on a terminal** (HR → Attendance terminals → *People and memory*, `/hr/devices/{id}`, for a terminal HC360
reads). The page shows what the terminal holds and how full it is, and reads the people enrolled on it when it opens and
when HR presses *Read again*, never in the background. The read takes the terminal's lock, as a punch read does, so the
two never run together (terminals often take one connection at a time): the one that finds the terminal being read is
refused ("The terminal is being read already"), and `BiometricPullJob` tries a refused punch read again the next minute.
Each person is matched to the employee whose terminal PIN is their number (`TerminalRoll`):
* **linked**, with a link to the employee and their status when it is not active (on probation, on notice, suspended);
* **not linked**: no employee has the number, with the punches waiting for one (`unmatchedPunches`) and *Assign to
  employee*, which gives an employee the PIN and links those punches (as on the punches screen);
* **left**: the employee is separated, with their leaving date: remove them from the terminal;
* **switched off** on the terminal, which refuses their punches. The terminal's administrators (anyone with a role
  above a normal user) are marked.

*Staff who cannot punch here* lists the employees expected to punch on the terminal (not separated or suspended, not
exempt from attendance, and of the terminal's department when it has one) whose PIN is not enrolled on it or who have no
PIN, with what to do: enrol them with their PIN, or give them one first. Only each person's number, name and role are
read; the password and card number the terminal sends with them are skipped and never kept, and fingerprints and faces
are never asked for. HC360 does not enrol or remove anyone: that is done on the terminal or in its own software. The
integration log records counts only (`terminal.users`). The people on a terminal that pushes are not read (ADMS sends
them only when it is told to, and HC360 sends no terminal commands).

### Attendance and regularisation
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/hr/attendance?from&to&employeeId&departmentId&status` | attendance.manage | → `AttendanceDayDto` (status, first in/last out, worked/late/early/OT minutes, the minutes marked on the reader (`overtimeWindowMinutes`) and short of the schedule (`shortfallMinutes`, null when not known), day fractions, flags) |
| GET | `/api/v1/hr/attendance/today?departmentId` | attendance.manage | → `AttendanceBoardDto {asOf, date, rows: AttendanceBoardRow[], terminals: BoardTerminalDto[]}`: the live board (*Today*, below) |
| GET | `/api/v1/hr/attendance/summary?year&month&departmentId` | attendance.manage | → `AttendanceSummaryRow[]` (the pre-payroll check sheet), with `nightShifts` and `shifts: [{code, days}]` (*Shifts worked*, below), and the month's `overtimeWindowMinutes`, `shortfallMinutes` (on the days where they are known) and `shortfallUnknownDays` (the days worked out before short hours were recorded, until worked out again) |
| POST | `/api/v1/hr/attendance/compute` | attendance.manage | `ComputeAttendanceRequest {from, to (≤ today, ≤ 62 days), employeeId?}` → `{employeeDays, skippedMonths}`: the months of the range whose payroll is approved, paid or locked ("November 2026"), whose days are left as they are; the screens say so |
| GET | `/api/v1/hr/attendance/punches?employeeId&from&to` | attendance.manage | ≤ 31 days → `PunchDto[]` |
| GET | `/api/v1/hr/attendance/unmatched-pins` | attendance.manage | PINs seen on terminals without an employee |
| GET | `/api/v1/hr/attendance/regularisations?status` | attendance.manage | → `RegularisationDto` |
| POST | `/api/v1/hr/attendance/regularisations/{id}/approve` · `/reject` | attendance.manage (or the reporting manager via `/me/team`) | `DecisionRequest {note}` (note required to reject); approval recomputes the day; one's own attendance → 403 `hr.attendance_own` |
| POST | `/api/v1/hr/employees/{employeeId}/regularisations` | attendance.manage | `RequestRegularisationRequest {date, kind: MissedPunch|OnDuty, requestedIn, requestedOut, reason}` (HR of the employee's facility, or the reporting manager) |

A correction is not asked for, nor approved, for a day of a month whose payroll is approved, paid or locked (422
`attendance.payroll_closed`; a locked day, 422 `attendance.locked`): that month's pay no longer changes, so the day is
settled with arrears in a later payroll instead. A missed punch corrected with an out-time and no in-time is placed by the
day's shift: an out-time at or before the shift's start is the next morning's (a night shift's 07:00 out-punch), so it falls
in the night's punch window; with an in-time, an out-time at or before it is the next day's.

Attendance recomputed after the month's payroll was processed (a correction approved, leave decided, punches that came late,
the nightly run) sends that payroll back to draft when a day's loss of pay changes, so it is processed again before it can be
approved. Days of a month whose payroll is approved, paid or locked are not computed again at all (late punches, the nightly
catch-up, a recompute by hand): that month's pay is settled. A recompute by hand names those months (`skippedMonths`), and late
punches for them are kept, named in the integration log (`punches.closed_month`) and told to the attendance managers
(`hr.attendance.manage`), as a terminal gone quiet is; any difference is settled with arrears.
Leave and corrections take the month's payroll lock before they look at its status, so one approved at the same moment is
seen. Punches dated before today (a terminal off line sends its backlog late) recompute their days, and the day before each (a
night shift's out-punch), as they arrive; the punches are acknowledged whatever happens, and a recompute that fails is logged
(`punches.recompute_failed` on the integrations dashboard, with the days to compute by hand). For a terminal HC360 reads,
whose punches are saved in the read's transaction, the recompute runs in a savepoint, so its failure is rolled back alone and
the punches stay.

Daily rules (`AttendanceCalculator`, unit-tested):
- The first punch is in and the last punch is out. Worked time is the span minus the shift break.
- A single punch is a missed punch, absent until regularised.
- Worked time ≥ full-day minutes is Present, ≥ half-day minutes is HalfDay, otherwise Absent (without a shift, 7 and 4
  hours).
- Late is counted from shift start once the grace period is exceeded, and early exit likewise.
- Overtime is worked time beyond the day's schedule once it passes the threshold (30 minutes without a shift). The
  schedule is the shift's net minutes, or the full day (7 hours) with no shift.
- On a holiday or week off, every minute worked is overtime once it reaches the threshold, however short. A one-hour
  call-in counts its hour, and the day stays a day off when it is less than a half day: it is flagged `Overtime`, not
  `WorkedOnOffDay`, so the month's shift tally does not count it as a duty (or a night duty).
- Approved leave, including half days, and on-duty override punches.

The fractions `presentDays + paidLeaveDays + unpaidLeaveDays + absentDays + offDays` always add up to 1 and drive
loss-of-pay. `shortfallMinutes` is how far a working day falls short of its schedule, recorded for staff paid by the
hour:
- the minutes expected after leave that were not worked, once they are more than the shift's grace period, plus the
  unpaid part of the leave. The schedule is the one overtime is counted beyond, so no day is both short and in overtime;
- a full day's unpaid leave, or an absent day, is short by the whole schedule;
- a day off, a full day's paid leave, or a day on duty is 0;
- a day worked out before 6 December 2026 has none recorded: null, not known, rather than 0.

Night shifts are handled by `PunchAllocator` (each day owns a punch window around its shift).

**Overtime on the reader** (`OvertimeWindows`, unit-tested). Staff press **OT-In** on the attendance terminal when
overtime begins, also when they leave the hospital for an overtime job (a camp, a patient transfer), and **OT-Out** when
it ends or they are back. Only these two keys carry a meaning: OT-In is punch state 4 and OT-Out state 5. The in/out
states of the other keys cannot be relied on (staff press whichever is nearest, ADMS reads a missing state as 0, the
training simulator sends 255), so every other punch is read as before. A day's punches become regular punches and
overtime windows:
- an OT-In opens a window;
- an OT-Out, or the next regular punch, closes it;
- an OT-Out with no window open closes one begun at the punch before it (the employee stayed on after the out-punch);
- the same overtime key pressed again within 10 minutes is ignored.

Worked time is the union of the regular span and the closed windows, so a minute is never counted twice and the evening
at home is never counted:
- "In 07:55, OT-In 16:02, OT-Out 20:10" is 07:55–20:10;
- "In 08:00, out 16:00, OT-In 21:00, OT-Out 01:00" is 08:00–16:00 plus 21:00–01:00.

Whether the employee was in when a window began is read from the parity of the regular punches before it. The break is
taken off only when there was regular duty. An overtime job past midnight, or past the day's punch window, keeps the
OT-Out that ends it, up to 16 hours after the OT-In; the next morning's in-punch is never taken. Shifts are read from
the regular punches only, so a night call-in does not make a day look like a night shift. The flags:
- `OvertimeWindow` (256): an overtime window was closed. `overtimeWindowMinutes` is the time inside closed windows,
  for reports;
- `OvertimeUnclosed` (512): an OT-In with no OT-Out. Its minutes are not counted until the return time is corrected (a
  missed-punch correction adds the time, which closes the window);
- `OvertimeStartInferred` (1024): an OT-Out with no OT-In before it, the overtime taken to begin at the punch before
  it. The approvers see the flag beside the request and check the start against what was asked.

A processed payroll goes back to draft when a day's loss of pay changes (as before), when a day's known short hours
change, or when the overtime a day proves changes on a day with approved overtime.
Day planning order: rostered shift (wins even on holidays), rostered week off, holiday, fixed weekly off, then the shift
read from the punches for an employee with other shifts (auto shift, below), or else the default shift.

**Auto shift: the shift read from the punches** (`ShiftDetector`, unit-tested). Staff who rotate through shifts without
being rostered in HC360 (a nurse on mornings, evenings and nights) have their other shifts on their employee record
(*Other shifts worked*, `autoShiftIds` on `SaveEmployeeRequest` and `EmployeeDetail`: at most 6; a shift added must be
active, one already chosen stays when it is retired). Without them, a night worked by someone whose usual shift is a day
shift is split in two: the evening's in-punch on one day and the next morning's out-punch on the next, two missed punches.
With them, on every day no roster entry decides, the shift worked is read from the punches among those shifts and the
usual one:
* Each shift is tried. Its arrival is the punch nearest its start, within 4 hours, that the days before have not kept;
  its departure is the later punch nearest its end, within the shift's punch window.
* The shift whose start and end are nearest its arrival and departure wins. Each punch it would pass over before its
  arrival counts an hour against it, a departure it cannot find 12 hours, and taking the day before's out-punch 12 hours
  more, so a run of nights is read as nights (not as mornings that begin with the night's out-punch) and an evening
  followed by a morning shift stays an evening. A shift whose punch window would not hold its arrival is not chosen.
* Days are read in date order, and each keeps its punches up to its departure. Punches within 10 minutes of each other
  are one punch pressed again, so a night's out-punch pressed twice is not read as the next day's arrival.
* A day nothing is read on keeps the usual shift if its punch window is empty and does not reach back over punches the
  day before kept, and has no shift otherwise. A holiday or week off keeps its kind: a shift read on it is work on a day
  off.
* A day computed on a shift read this way is flagged `AutoShift` (128; "Shift from punches" on the screens) and keeps the
  shift (`shiftId`), so the sheet, the month's shift counts and the live board say which shift it was.

Staff with no other shifts are planned as before, on the roster or their usual shift. A rotation (ROS-05, above) puts
rotating staff on the roster instead, and a roster entry always wins over a shift read from the punches: auto shift is
for the staff HR does not roster. Rostering stays the way to plan shifts the punches cannot tell apart (two with nearly
the same start and end). Not built: a floating weekly off for rotating staff who are not rostered; their days off are
the fixed weekly off, holidays and leave.

**Today: the live board** (`AttendanceBoardService`, `AttendanceNow`; HR → Attendance → *Today*). A day's attendance is
computed only once it is over, so the board reads the punches as they come in, for everyone whose attendance is kept (on
the rolls today, not exempt), optionally of one department. Days are planned as the computation plans them (roster,
weekly off, holidays, the shift read from the punches, approved corrections), so the board and the next morning's sheet
agree. The day shown is the one whose punch window holds the moment: a night nurse still on duty at 03:00 is shown on
last night's shift. With punches (one pressed twice within 10 minutes counted once), the overtime keys are read as the
computation reads them: an OT-In nothing has closed yet is **In** (on overtime, on the premises or away on an overtime
job) and keeps the day it began on, so a call-in past midnight stays on its day until a later day's punch shows its
OT-Out was forgotten; an overtime closed after the day's last duty punch has **Left**. Otherwise an odd number of duty
punches (the regular punches that closed no overtime) is **In** and an even number **Left**, with the arrival's lateness
and an early exit past the grace period. The board does not tell overtime on the premises from an overtime job away:
both are In. With none: **On duty outside**
(approved on-duty), **Off** (a holiday or week off with no shift), **On leave**, **No shift** (a working day with nothing
planned), and then the shift's times decide: **Expected** until its grace period is over, **Late, not in** until it ends,
and **Absent**. `terminals` lists the facility's active terminals and whether each is heard from, since punches made on
a quiet one are not on the board yet; the board names the quiet ones. When punches come in (pushed, or read from a
terminal once the read commits), the facility's screens are told `hr.attendance.punched` on `facility:{id}` with only
their count (`{punches}`), and the board refetches; it also refetches every minute, so *Expected* turns *Late* on time.

**Shifts worked** (the month summary, `ShiftTally`). Each row counts the days the employee worked (present, a half day,
or a holiday or week off worked) on each shift, rostered or read from the punches, told apart by code, most first
(`shifts`), and how many of them were on a night shift (`nightShifts`, the shift's `isNightShift`): what the night-duty
allowance and the roster review need. A double duty counts as a day on each of its shifts, and as one night duty when
one of them is a night shift, whichever is rostered first: a computed day keeps the double duty's other shifts
(`AttendanceDay.CombinedShiftIds`) beside the shift it is planned on. Days computed before HC360 kept them count only
the shift they are planned on until computed again (`POST /api/v1/hr/attendance/compute`), which a month whose payroll
is approved is not. Leave, absence and days off are not counted. A shift deleted since still counts under its code. The
screen shows *Night duties* and *Shifts worked*, and its CSV has a *Night duties* column and a *Days on {code}* column
for each shift worked that month. The allowance itself is paid as before, through the `NIGHT` pay head (a fixed amount
in the salary structure, or an additional earning entered for the month): payroll does not work it out from these
counts.

### Overtime (HR-09..12)
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/hr/me/overtime` | hr.self | → `PagedResult<OvertimeRequestDto>`: one's own requests, from every facility, waiting ones first |
| POST | `/api/v1/hr/me/overtime` | hr.self | `RaiseOvertimeRequest {workDate, startTime, endTime, category, location, place?, reason}` → 201 id |
| POST | `/api/v1/hr/me/overtime/{id}/cancel` | hr.self | withdraws a waiting request (whoever asked for it, or the employee) → 204 |
| GET | `/api/v1/hr/overtime?status&from&to&employeeId&departmentId` | attendance.manage | → `PagedResult<OvertimeRequestDto>` of the signed-in facility |
| POST | `/api/v1/hr/overtime` | attendance.manage | `RaiseOvertimeOnBehalfRequest {employeeId, …}`: HR applies for an employee of its facility → 201 id |
| GET | `/api/v1/hr/overtime/operations` | overtime.operations | the first queue: requests waiting for Operations, oldest day first |
| POST | `/api/v1/hr/overtime/{id}/operations/approve` · `/reject` | overtime.operations | `{note?}` · `{reason}` (≥ 10 characters) → 204 |
| GET | `/api/v1/hr/overtime/hr` | overtime.approve | the second queue: requests Operations approved, waiting for HR, oldest day first |
| POST | `/api/v1/hr/overtime/{id}/hr/approve` · `/reject` | overtime.approve | `{note?}` · `{reason}` (≥ 10 characters) → 204 |
| GET | `/api/v1/hr/overtime/reconciliation?year&month` | attendance.manage | → `OvertimeReconciliationDto`: per employee-day, the reader's evidence against the approvals, with exceptions and totals |
| GET | `/api/v1/hr/payroll/overtime-policies` | payroll.process | → `{default, inForce, today, versions}` |
| POST | `/api/v1/hr/payroll/overtime-policies` | payroll.approve | `AddOvertimePolicyRequest {effectiveFrom (1st of a month), standardMonthlyHours 100–300, rateMultiplier 1–4, blockMinutes 1/5/10/15/30/60, applyWithinDays 0–31, notes?}` → 201 |

`OvertimeRequestDto` carries the request, who decided each stage (name, time, note), the rejection's stage and reason,
and the reader's evidence for its day: `evidence: {computed, workedMinutes, overtimeMinutes, flags,
overtimeWindowMinutes, date?}`, the worked time, the overtime beyond the schedule, and the minutes marked inside OT-In/OT-Out
windows (*Overtime on the reader*, above), read on the attendance day the request is read on (*Applying*, below), with
that day as `date` when it is not the request's own; and `paidIn: {payrollRunId, year, month}`, the payroll whose approval paid it,
none until one has (*Overtime* under the payroll calculators, below).

**Applying.** Staff mark overtime on the reader and also apply for it, under My HR → Overtime:
- the day the overtime starts, and the times (an end earlier than the start is the next morning's). The request is read
  where the reader puts its OT-In: on the attendance day whose punch window holds the moment it starts (`OvertimeDays`).
  Overtime the morning after a night shift is asked for on that morning and read on the night's attendance, as payroll,
  the approvers' evidence and the reconciliation all read it; the approvers are shown that day;
- what it was for: `Procedure`, `Emergency`, `Camp`, `PatientTransfer`, `StaffCover`, `ShiftHandover`, `FestivalDuty` or
  `Other`;
- whether it was on the premises or away (`OnPremises`, `OffPremises`; the place, up to 200 characters, is required
  away);
- the reason, 10–500 characters.

The request is refused in these cases:
- 422 `overtime.too_short`: shorter than 30 minutes, or than the payment block if that is longer;
- 422 `overtime.too_long`: longer than 16 hours (another request covers the rest);
- 422 `overtime.too_late`: more than the terms' days after the day worked (7 by default);
- 422 `overtime.too_early`: more than 31 days ahead;
- 422 `overtime.place_required`: away from the hospital without saying where;
- 422 `overtime.not_employed`: for a day the employee was not on the rolls, unless the overtime is read on a night they
  were (the morning after a night shift on their last working day, read on that night once it is worked out);
- 422 `overtime.attendance_exempt`: for an employee exempt from attendance, whose overtime no reader can prove;
- 422 `overtime.settled_on_leaving`: for an employee whose full and final settlement has been settled
  (`hr.full_and_final_settlements`): nothing would pay it, as no payroll pays an employee who has left and the settlement
  is settled once;
- 409 `overtime.overlap`: overlapping another waiting or approved request of the employee, compared as actual times
  across midnight.

HR applies on an employee's behalf only for an employee of the facility it is working in (403 `hr.not_approver`). The
request still needs both approvals, and HR, having asked, approves neither. The employee's Operations approvers
(`hr.overtime.operations` holders of the facility) are told of each request.

**Deciding.** Operations decides first, HR second:
- a rejection needs a reason, which the employee is told;
- a request is decided once at each stage (422 `overtime.not_pending`);
- HR does not approve a request of an employee whose full and final settlement has been settled (422
  `overtime.settled_on_leaving`, as above; the settlement waits for the requests waiting when it is settled, so only one
  asked for at that very moment comes here);
- approvers see and decide the requests of the facility they are signed in at;
- a waiting request is withdrawn only by whoever asked for it or by the employee (403 `overtime.cancel_forbidden`). A
  manager who finds it wrong rejects it, so the refusal is on the record.

Operations' approval is told to HR's approvers (`hr.overtime.approve` holders) and to the employee; HR's decision, or a
rejection at either stage, to the employee, and to whoever applied on the employee's behalf. HR's approval takes the
month's payroll lock first and, in the same transaction, sends the processed payrolls from the work date's month back to
draft (`PayrollReprocessing`), so they are processed again with the overtime approved.

**Reconciliation** (HR → Overtime → Reconciliation) works through a month employee-day by employee-day, each request on
the attendance day it is read on (overtime asked for the 1st after the last night of the month before is in that month).
It shows what the reader proves, what was approved, what is still waiting, and what is payable: the smaller of the first
two, in whole blocks of the terms in force on the day. It flags each day that needs a look:
- `Unapproved`: the reader proves at least one block, and nobody applied for it;
- `NoEvidence`: overtime is approved for a computed day that shows none;
- `ShortOfApproved`: more was approved than the reader proves;
- `Pending`: a request for the day is still waiting;
- `Unclosed`: an OT-In nothing closed, listed even when nobody applied, so its return time is corrected first.

Each row carries the day's attendance flags (an unclosed OT-In, an inferred start).

**Terms** (HR → Payroll → Overtime terms) are kept as versions, each from the first of a month. A version is added and
never edited, so what a month was worked out on stays explainable. Without a version, the defaults apply:
- 208 hours make a month: 26 days of 8 hours, the divisor of the hourly wage;
- overtime is worth **2×** the hourly wage, the Code on Wages 2019 s.14 minimum for an employee it covers. The terms
  accept 1–4×; a multiple below 2× is lawful only for staff the Code does not cover, which HC360 does not check;
- overtime counts in blocks of 30 minutes; a part block does not count;
- it can be applied for up to 7 days after the day worked.

A version for a month whose payroll, or a later month's, is approved, paid or locked is refused (422
`overtime.policy_closed_month`), and so are two versions from one date (409 `overtime.policy_exists`). Adding a version
sends the processed payrolls from its month back to draft, and is audited as `payroll.overtime_policy_added`.

**Paying** (HR-12). Approved overtime is paid with the salary, by the first payroll approved after HR's approval, up to
what the reader proves and never twice (*Overtime* under the payroll calculators, below). An employee who has left is on
no later payroll's rolls, so their approved overtime that no payroll paid is paid by their full and final settlement,
worked out the same way, and settling it settles the requests ([statutory-returns.md](statutory-returns.md)). The two agree on where an employee's overtime ends: a request read on an attendance day after the last working day is paid by neither (the leaving month's payroll leaves it out, as the settlement warns it is not paid), while the morning after the last night is read on the night's day and is paid. In the staff app the payslip,
on screen and printed, lists each request it pays (the day, approved, what the reader shows, paid, hourly wage, rate and
amount, and why a request was paid less than approved); the run's payslips have an *Overtime* column and the run links
to its month's reconciliation; an approved request shows *Paid in {month}*, *Paid in the full and final settlement* or
*Not paid yet*.

**Going live.** Before the first month paid this way:
1. Grant `hr.overtime.operations` to the Operations department managers' role: by default only the hospital
   administrator holds it. `hr.overtime.approve` stays with HR.
2. Show staff the terminal's keys: OT-In when overtime begins, also when leaving the hospital for an overtime job, and
   OT-Out when it ends or on return.
3. Check the `OT` pay head (seeded as an earning left out of wages): its name is the payslip line's.
4. Revise the salary structure of each employee paid by the hour to `payBasis: Hourly`, from the first open month (a
   revision, approved by a second person).
5. Work the open months' attendance out again (`POST /api/v1/hr/attendance/compute`): days worked out before 6 December
   2026 have no minutes short, and hold the payslips of staff paid by the hour.
6. Revise without it any structure that pays overtime as a monthly `OT` line: payroll warns of a second payment until then.
7. Overtime already paid by hand (a payroll input) is unknown to the settlements: do not approve requests for it.
8. Run the first month beside the hand-kept overtime sheets: the month's reconciliation against the sheets, and the
   payslips' overtime against what the sheets would have paid. Differences are the reader's evidence or the sheets' errors,
   and each should be explained before the payroll is approved.

### Leave and holidays
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/hr/leave/types` | hr.self, leave.approve or employees.read | → `LeaveTypeDto[]` |
| POST/PUT | `/api/v1/hr/leave/types[/{id}]` | employees.manage | `SaveLeaveTypeRequest {code, name, annualQuota, carryForwardCap, isEncashable, isPaid, allowHalfDay, tracksBalance, countsNonWorkingDays, maxDaysPerRequest, documentRequiredAfterDays, applicableGender, isActive, inServiceEncashmentDaysPerYear, minimumBalanceAfterEncashment}` |
| GET | `/api/v1/hr/holidays?year` | hr.self, attendance.manage or leave.approve | facility holidays → `HolidayDto[]` |
| POST/DELETE | `/api/v1/hr/holidays[/{id}]` | attendance.manage | `SaveHolidayRequest {date, name, kind: National|Festival|Restricted}` (restricted holidays are working days) |
| GET | `/api/v1/hr/leave/balances?employeeId&year` | leave.approve or employees.read | → `LeaveBalanceDto {opening, credited, adjusted, availed, encashed, closing, pending, available}` |
| POST | `/api/v1/hr/leave/balances/credit` | leave.approve | `CreditLeaveRequest {year}` → `CreditLeaveResult`; carry-forward (capped) + pro-rated quota; re-runnable |
| POST | `/api/v1/hr/leave/balances/adjust` | leave.approve | `AdjustLeaveBalanceRequest {employeeId, leaveTypeId, year, days (±, half days), reason}` (comp-off credits, corrections; audited): a debit → 204; a credit → 202 (`hr.leave_adjust`); one's own → 403 `hr.leave_own` |
| GET | `/api/v1/hr/leave/balances/pending?employeeId` | leave.approve or employees.read | → `PendingLeaveAdjustment[]` |
| POST | `/api/v1/hr/leave/encashments` | payroll.process | `EncashLeaveRequest {employeeId, leaveTypeId, year, days, payYear, payMonth, reason}` → 202 (`hr.leave_encash`), approved by someone else who holds payroll.approve; one's own → 403 `hr.pay_own`; refused by the policy `leave.encash_not_allowed` / `leave.encash_over_cap` / `leave.encash_below_minimum`, for a leaver `leave.encash_leaving`, for an approved month `payroll.closed`, for a month to come `payroll.future_month` |
| GET | `/api/v1/hr/leave/encashments?employeeId` · `/pending?employeeId` | payroll.process, payroll.approve or employees.read | → `LeaveEncashmentDto[]` (in service and on leaving) · `PendingLeaveEncashment[]` |
| GET | `/api/v1/hr/leave/encashments/encashable?employeeId&year` | payroll.process or payroll.approve | → `EncashableLeaveDto[]`: per type that pays out in service, the cap, encashed this year, waiting, the most days now and the daily rate |
| GET | `/api/v1/hr/leave/requests?status&employeeId&from&to` | leave.approve | → `LeaveRequestDto` (pending first) |
| POST | `/api/v1/hr/employees/{employeeId}/leave-requests` | leave.approve | `ApplyLeaveRequest {leaveTypeId, fromDate, fromSession, toDate, toSession, reason, attachmentFileId}` (HR on behalf) |
| POST | `/api/v1/hr/leave/requests/{id}/approve` · `/reject` · `/cancel` | leave.approve | `DecisionRequest` / `CancelLeaveRequest {reason}` |

Rules: days exclude holidays and week offs (fixed or rostered) unless the type counts calendar days (maternity).
Starting in the second half or ending in the first half removes half a day. Pending requests reserve balance.
Overlapping requests are refused; an employee's applications take turns (a transaction-scoped advisory lock per
employee), so two sent at once cannot both pass the overlap and balance checks. The balance is re-checked at approval.
Documents are required above `documentRequiredAfterDays`. Leave cannot cross the new year. Decisions on past dates
recompute attendance immediately, and a payroll already processed for those days goes back to draft (for someone exempt
from attendance, a decision on unpaid leave does it directly). Leave is not applied for, approved or cancelled on days of
a month whose payroll is approved, paid or locked (422 `leave.payroll_closed`): it would change the balance and not the
pay already settled; HR settle such days with a balance adjustment and arrears instead. A change to a year's balance
(leave approved or cancelled, an adjustment, an encashment, the full and final settlement) is carried into the next year
already opened: its opening balance is the capped carry-forward of what is left now, not of what was left when the year
was credited.

**Leave encashment (HR-05).** A leave type that is encashable is paid out on leaving, in the full and final settlement;
it is paid out while in service only when the type names `inServiceEncashmentDaysPerYear` (the yearly cap; none
seeded, so each hospital opts in). An in-service encashment is asked for by HR who process payroll and approved by
someone else who approves payroll, never the employee. It is checked against the policy when asked and again when
approved (`LeaveEncashmentPolicy`): whole days unless the type allows half days; what was encashed in service this year
plus what waits stays within the cap; and the balance left, after leave and encashments still waiting, stays at or
above `minimumBalanceAfterEncashment`. Its days are reserved while it waits, as pending leave is (shown in the balance's
`pending`). Approved, the days are debited (`LeaveBalance.Encashed`), the amount (days × the month's wages ÷ 30, the
full and final settlement's wages) is posted into the month's payroll inputs as the `LEAVE_ENC` earning, and the
encashment is kept in `hr.leave_encashments` with its approval and earning. In-service encashment is taxable salary:
s.10(10AA) exempts leave encashment only on retirement or leaving, so `LEAVE_ENC` is a taxable pay head. It is kept
out of PF and ESI wages (*Manipal Academy of Higher Education v. Provident Fund Commissioner*, Supreme Court, 2008). One
encashment waits per employee at a time. An employee with a leaving date is refused (`leave.encash_leaving`): their
leave is settled in the full and final settlement, which debits what it pays out ([statutory-returns.md](statutory-returns.md)).

### Payroll
| Method | Path | Permission | Body → Response |
|---|---|---|---|
| GET | `/api/v1/hr/payroll/components` | payroll.process or .approve | → `SalaryComponentDto[]` |
| POST/PUT | `/api/v1/hr/payroll/components[/{id}]` | payroll.process | `SaveSalaryComponentRequest {code, name, kind, calculationType: Fixed|PercentOfBasic, defaultValue, isTaxable, sortOrder, isActive, wageTreatment?: Wages|Excluded|PaidOnLeaving}` (none keeps it; BASIC and deductions are `Wages`); PF/ESI/PT/TDS are reserved. The overtime pay head `OT` is an earning, counted in wages or left out of them, never a deduction or `PaidOnLeaving` (422 `payroll.overtime_head_invalid`) |
| GET | `/api/v1/hr/payroll/professional-tax` | payroll.process or .approve | → `ProfessionalTaxScheduleDto[]` |
| PUT | `/api/v1/hr/payroll/professional-tax/{stateCode}` | payroll.approve | `SaveProfessionalTaxRequest {stateName, frequency: Monthly|HalfYearly, deductionMonths, bands[{incomeFrom, incomeTo, amount, februaryAmount}]}` replaces the state's table (audited) |
| GET | `/api/v1/hr/payroll/statutory-rates` | payroll.process or .approve | → `StatutoryRatesDto {default, changes[]}` |
| PUT | `/api/v1/hr/payroll/statutory-rates/{yyyy-MM-01}` | payroll.approve | `SaveStatutoryRatesRequest` (PF, ESI, EPS, EDLI rates and ceilings from that month; audited, version-checked) |
| GET | `/api/v1/hr/payroll/minimum-wages?stateCode=` | payroll.process or .approve | → `MinimumWageDto[]` {stateCode, category, effectiveFrom, monthlyWage} |
| PUT | `/api/v1/hr/payroll/minimum-wages/{stateCode}/{category}/{yyyy-MM-01}` | payroll.approve | `SaveMinimumWageRequest {monthlyWage, notes, version}` → 204; lowered, or for a payroll not yet approved → 202 (`hr.minimum_wage`) |
| GET/POST | `/api/v1/hr/employees/{employeeId}/salary-structures` | GET: process/approve; POST: payroll.process | `SaveSalaryStructureRequest {effectiveFrom, annualCtc, monthlyTds, pfApplicable, pfOnActualBasic, esiApplicable, professionalTaxState, notes, lines[{salaryComponentId, value}], payBasis?: Monthly|Hourly}` (Monthly when left out) → 202 (`hr.salary_structure`); once approved, the new structure closes the previous one. A line under the overtime pay head `OT` is refused (400, field `lines`): overtime is paid from approved requests. The pay heads and their amounts are in the structure's audit event (`lines`) |
| GET | `/api/v1/hr/payroll/runs?year` | process or approve | → `PayrollRunDto` (incl. `payslipsWithErrors`) |
| GET | `/api/v1/hr/payroll/runs/{id}` | process or approve | → `PayrollRunDto` |
| POST | `/api/v1/hr/payroll/runs` | payroll.process | `CreatePayrollRunRequest {year, month, notes}` (one per facility and month, not in the future) |
| DELETE | `/api/v1/hr/payroll/runs/{id}` | payroll.process | Draft/Processed only, and not while it holds an input another module posted (the canteen's staff credit, a leave encashment), which is not posted again: 422 `payroll.has_posted_inputs` (process it again instead) |
| POST | `/api/v1/hr/payroll/runs/{id}/process` | payroll.process | → `PayrollProcessResult {payslips, skipped, payslipsWithErrors, messages}` (re-runnable until approved) |
| POST | `/api/v1/hr/payroll/runs/{id}/approve` | payroll.approve | maker-checker: never by anyone who made the month, nor by whoever asked for overtime it pays (403 `payroll.maker_checker`); refused while the run is in draft (422 `payroll.not_processed`), when its payslips worked out again differ from the ones processed (422 `payroll.stale`, and the run goes back to draft), while any payslip has errors (a payslip paid by bank transfer with no account in force and something to pay is one: the bank file would leave it out), or when a payee paid by bank transfer has no account in force at approval (422 `payroll.no_bank_account`). Approved, it settles each overtime request its payslips pay (`hr.overtime_settlements`); overtime it pays that another payroll approved at the same moment settled refuses it (409 `payroll.overtime_settled`, naming the requests: approve again, and the payslips are worked out again without them) |
| POST | `/api/v1/hr/payroll/runs/{id}/reopen` | payroll.approve | `ReopenPayrollRequest {reason}` (Approved → Processed); removes the overtime settlements its approval wrote, freeing the requests |
| POST | `/api/v1/hr/payroll/runs/{id}/mark-paid` | payroll.approve | `MarkPayrollPaidRequest {paidOn, reference}`; notifies employees |
| POST | `/api/v1/hr/payroll/runs/{id}/lock` | payroll.approve | Paid → Locked; also locks the month's attendance |
| GET | `/api/v1/hr/payroll/runs/{id}/bank-transfer.csv` | payroll.approve | Approved/Paid/Locked only; CSV `EmployeeCode,BeneficiaryName,AccountNumber,IFSC,Amount,Narration` with decrypted accounts; never stored, every export audited, CSV-injection safe. The accounts are the ones in force when the run was approved, fixed on its payslips then (`payslips.bank_account_cipher`, `payroll_runs.bank_details_fixed_at`); a run approved before that has none (422 `payroll.bank_details_not_fixed`: reopen and approve again) |
| GET/POST | `/api/v1/hr/payroll/runs/{id}/inputs` | GET: process/approve; POST: payroll.process | `SavePayrollInputRequest {employeeId, kind: Earning|Deduction|LopDaysOverride|TdsOverride, componentCode, description, amount}`: a deduction → 201 its id; anything else → 202 (`hr.payroll_input`) |
| POST | `/api/v1/hr/payroll/runs/{id}/inputs/import` | payroll.process | `ImportPayrollInputsRequest {csv}`: `employeeCode,componentCode,amount[,description]`; all-or-nothing, 400 with line-numbered errors; with an earning in it → 202 `{imported: 0, approval}` (`hr.payroll_import`) |
| DELETE | `/api/v1/hr/payroll/inputs/{inputId}` | payroll.process | before approval only; a deduction another module posted or another person entered → 202 (`hr.payroll_input_remove`); an earning another module posted (a leave encashment, whose days are debited) → 422 `payroll.posted_earning` (recover it with a deduction and credit the days back) |
| GET | `/api/v1/hr/payroll/pending-changes?runId&employeeId` | process or approve | → `PendingPayChange[]`: a run's inputs, or an employee's salary structures, waiting for approval |
| GET | `/api/v1/hr/payroll/runs/{id}/payslips?errorsOnly&search` | process or approve | → `PayslipListItem` (with `overtimeMinutes`, `overtimeAmount`) |
| GET | `/api/v1/hr/payroll/payslips/{id}` | process or approve | → `PayslipDto` (payslip JSON: earnings, deductions, employer PF/ESI, masked PAN/account, warnings; `payBasis` and the `shortfallMinutes` charged; the overtime paid, `overtimeMinutes`, `overtimeAmount` and `overtimeItems[{requestId, workDate, approvedMinutes, evidencedMinutes, paidMinutes, hourlyWage, multiplier, amount}]`) |

Run states: `Draft → Processed ⇄ (re-process) → Approved → Paid → Locked`, with `Approved → Processed` via reopen.
A processed run goes back to `Draft` when something its payslips were worked out with changes before it is approved: an
input added or taken off (by hand, by an import, by an approval, or posted by another module: the canteen's staff credit,
a leave encashment), attendance or leave that changes loss of pay (or the minutes short of an employee paid by the hour,
or the overtime proved on a day with approved overtime), overtime approved by HR for a day of the month or before it,
overtime terms, a salary structure, a minimum wage, the statutory rates,
or an employee's designation, employment type, attendance exemption, disability, joining date or separation. It is
processed again before it can be approved. Processing, approval, deletion and every input change take the month's lock (a
transaction-scoped advisory lock per run), so an input saved while the payslips are worked out waits for them and then
sends the month back. Not every change sends a month back (a professional-tax slab, a pay head), and one saved while the
month is being processed can miss it, so approval does not rely on it: under the month's lock it works the payslips out
again from what is in force then, and when any employee's gross, deductions, TDS, net, employer's PF or ESI, loss-of-pay
days or minimum-wage comparison (the minimum, the shortfall, whether there is one to compare with) differ from the ones
processed, or what the TDS of the month and the next ones reads from the payslip (the standard gross, basic and HRA, and
whether TDS was worked out without a PAN), the overtime paid and the requests paying it, the pay basis or the minutes
short charged, or someone is paid now and was not then (or the other way), the month goes back to
draft and the approval is refused (422 `payroll.stale`, naming the payslips that changed): it is processed again, then
approved. The minimum-wage hold itself, and the payment details, are checked as they stand at approval, not compared.

One difference does not refuse approval: TDS alone. A payslip whose TDS differs, with everything else as processed (gross,
the deductions other than TDS, net plus TDS, the employer's PF and ESI, the loss of pay, the minimum-wage comparison, and what
the TDS projection reads from the month's pay: the standard gross, basic and HRA, the employee's PF and the professional
tax), is approved as processed. TDS is the year's tax spread over its months (s.192): a tax declaration saved since
(employees save theirs under My HR at any time, most in January to March), or an earlier month worked out again, changes
this month's projection, and the months left in the year take the difference up. Not in March, the year's last month, nor
in the month an employee leaves in: no month is left to take it up, so there a TDS difference refuses approval like any
other. Nor when pay moved between basic and HRA with the same gross (a salary revision that raced the processing): only TDS
changes, through the HRA exemption, but the payslip would pay the old split. Nor when a PAN was added or taken off since:
without one, TDS is at least 20 % of the income (s.206AA), a rule of its own rather than a projection the months left
correct. Nor when the overtime paid, the requests paying it, the pay basis or the minutes short differ: the approval
settles the requests of the payslips as processed, and pays them.

Employees are told "salary credited" when the run is marked paid only for payslips that paid something (net pay above zero,
and for a bank transfer an account fixed at approval).

Calculators (pure, unit-tested):
* **LOP** (`LopCalculator`): calendar-day basis. LOP = absent days + unpaid leave within the employment period. Days
  with no computed attendance count as absent and are reported. Attendance-exempt staff lose pay only for unpaid
  leave. A `LopDaysOverride` input wins.
* **Pay basis** (`PayBasis` on the salary structure; the payslip keeps the basis of the structure in force at the month's
  end). `Monthly`, the default and what every structure saved before 6 December 2026 is: the loss of pay above, a day
  for each day absent or on unpaid leave, half for half a day; time short within a day counted as present is not
  deducted. `Hourly`: **loss of pay by the hour** (`HourlyLopCalculator`). The minutes short of the schedule
  (`shortfallMinutes` of each attendance day: late beyond grace, an early exit, the part of the schedule not worked,
  unpaid leave) are added up over the month and charged at the month's pay ÷ the standard monthly hours of the overtime
  terms in force at the month's end (208 by default), as days of loss of pay: minutes ÷ 60 × days in month ÷ standard
  monthly hours, kept to four decimals (`payable_days` and `lop_days` are numeric(8,4)). The calculator is then the same
  for both bases, full attendance pays the full month in any month, and the deduction is within a rupee of the hours
  short at the hourly rate (₹0.33 at most on ₹2,00,000 a month; two decimals could be ₹33 out). A day with no computed
  attendance is a standard day short (the standard monthly hours ÷ 26: 480 minutes by default) and reported;
  attendance-exempt staff lose a standard day for each day of unpaid leave; a `LopDaysOverride` wins. A day worked out
  before minutes short were recorded (before 6 December 2026: `shortfallMinutes` null, *not known* on the attendance
  sheet) is not charged, and the payslip is an error that holds the approval until the month's attendance is worked out
  again: read as no time short, it would pay an absent day in full. The payslip keeps the `shortfallMinutes` charged. A
  month with two structures charges each its own days on its own basis, and the payslip records the payable days and loss
  of pay its parts were paid on, added up, on which the minimum wage is compared too (a `LopDaysOverride` stays as typed,
  the parts sharing it by their days on the rolls). Minutes short worked out again send a processed
  payroll back to draft only for an employee paid by the hour that month; for everyone else they are a figure on the
  sheet. The basis is part of the structure, so changing it is a revision approved by a second person
  (`hr.salary_structure`), who is shown the basis whenever it is by the hour or differs from the structure in force.
  In the staff app the salary structure's revision sets the basis (Monthly unless chosen), an hourly payslip shows the
  basis and its short hours, and the attendance sheet and month summary show the minutes short (*Not known* for a day
  worked out before they were recorded; the summary's CSV has them in minutes).
* **Overtime** (`OvertimePay`, HR-12). The employee's approved requests are paid with the salary as one earning,
  "Overtime (6.5 h)", under the `OT` pay head's name and wage treatment (seeded `Excluded`: PF counts it only in the half
  rule, and the minimum wage, compared with the structure's regular wages, does not count it; with no `OT` head, as
  "Overtime", left out of wages, Code on Wages s.2(y)). For each attendance day the requests read on it (the night's, for
  overtime the morning after a night shift: *Applying*, above) are paid together the smaller of the minutes they were
  approved for and the minutes the attendance proves (`overtimeMinutes`, beyond the schedule, less what another payroll
  already paid for the day), in whole blocks (`OvertimeReconciliation.Payable`, the
  reconciliation's own rule), shared out in the order they start, at the terms' multiple of the hourly wage: the
  structure's wages for a full month under the Code on Wages (the half rule included; the `OT` head and pay on leaving
  left out) ÷ the standard monthly hours, to the paisa. The structure and the terms are those in force on the day worked,
  so November's overtime paid with December's salary is paid as November would have paid it.

  A payroll pays the requests, approved and not settled by another payroll, asked for days from the employee's joining to
  its month's end, so overtime approved after its month's payroll is paid by the next one; an employee who left is on no
  later payroll's rolls, and their full and final settlement pays it (`PayableOvertime`, the same code, less
  everything already paid for the day). A day whose attendance is not
  worked out yet is not paid and is warned about (the first payroll after it is worked out pays it); so are more approved
  than proved, an OT-In never closed and an overtime start not marked. A request whose month's payroll is closed and
  that the reader proves nothing for is left out silently: the warning would come back every month to no purpose, and
  the month's reconciliation shows it. The payslip lists each request (`overtimeItems`: approved, proved, paid, the rate,
  the amount). An `OT` earning entered for the month, or an `OT` line of a structure saved before overtime was paid from
  requests, is warned about as a possible second payment; a structure saved now cannot have one.

  **Paid once.** Approving the payroll settles every request its payslips pay something for (`hr.overtime_settlements`:
  the request, the payroll, the payslip, the minutes and the amount; one in force per request, a unique index), so no
  other payroll selects it again. Settling an employee's full and final settlement settles the requests it pays the same
  way, with no payroll or payslip (the month is that of the last working day), so no payroll selects them either. Two
  payers settling a request at the same moment cannot both settle it: the second is refused (409
  `payroll.overtime_settled`, which names the settlement when it was the other; 409 `settlement.overtime_settled` for the
  settlement) and, done again, works its pay out again without it. Reopening a payroll removes its settlements, so the
  requests are paid by it when it is approved again, or by another payroll; a settlement's stay.
  Whoever asked for overtime a payroll pays (the employee, or HR on the employee's behalf) does not approve that payroll
  (403 `payroll.maker_checker`), nor settle the full and final settlement that pays it (403 `settlement.maker_checker`);
  the two who approved the request may.
* **Rates and ceilings are configuration, effective-dated** (`StatutoryRateSet`, table `statutory_rate_settings`). Today's
  values are the defaults, in force from July 2019: PF 12 % + 12 % on a ₹15,000 ceiling; ESI 0.75 % + 3.25 % on a ₹21,000
  ceiling, ₹25,000 for an employee recorded as a person with a disability (ESIC notification); the ECR's EPS rate 8.33 % and
  its EPS and EDLI wage ceilings of ₹15,000. A notified change is saved from the first day of the month it takes effect, with
  `PUT /api/v1/hr/payroll/statutory-rates/{yyyy-MM-01}` (`SaveStatutoryRatesRequest {pfWageCeiling, pfEmployeeRate,
  pfEmployerRate, esiWageCeiling, esiDisabilityWageCeiling, esiEmployeeRate, esiEmployerRate, epsWageCeiling,
  edliWageCeiling, epsRate, notes, version}`, rates as fractions; `payroll.approve`; first save without a version, edits with
  the version; audited as `payroll.statutory_rates_changed`, Warning, with the values before and after);
  `GET /api/v1/hr/payroll/statutory-rates` lists the defaults and the changes. A payroll month uses the set in force on its
  first day (a set saved for the defaults' own date replaces them), so a month processed again later does not change; the ECR
  reads the set in force for its wage month. The TDS projection of a year's PF (the employee's tax screen) projects month by
  month, each at the ceiling and rate in force for it. The screen is **HR → Payroll → Statutory rates**.
* **PF** (`ProvidentFund`): 12 % of the month's PF wages, capped at the ₹15,000 wage ceiling unless `pfOnActualBasic`
  (which now means actual wages), rounded to the rupee. The employer share is reported. PF wages follow the Code on
  Social Security 2020, s.2(88), in force since 21 November 2025. Each earning's `wageTreatment` says how it counts:
  * `Wages`: basic pay, dearness allowance, retaining allowance, and any other pay the definition does not leave out
    (a special allowance, for instance). The default for a new earning.
  * `Excluded`: the pay clauses (a) to (i) leave out: bonus, house rent, conveyance, special expenses of the job,
    overtime, commission. What these come to above half of all the month's pay is added to wages.
  * `PaidOnLeaving`: gratuity, retrenchment compensation and other payments on leaving (clauses (j), (k)): neither
    wages nor counted in the half.

  For example, ₹20,000 of pay with ₹8,000 of wages and ₹12,000 left out gives PF wages of ₹10,000. The seeded house rent
  (`HRA`), conveyance (`CONV`) and overtime (`OT`) are `Excluded`; the other seeded earnings are wages. One-off inputs
  count as their pay head does, which they name by its code: a pay head with payroll inputs keeps its code (its name can
  change). Payroll months before November 2025, the month the Code came into force, keep PF on earned basic, as it was
  paid and filed then, when processed late or reopened.
* **ESI** (`EmployeeStateInsurance`): 0.75 % of earned gross (employer 3.25 %) when *contracted* gross is within the
  ceiling in force (₹21,000; ₹25,000 for an employee with `hasDisability`), rounded up to the next rupee. The ESI wage
  leaves out leave encashment (`LEAVE_ENC`) and pay on leaving (`PaidOnLeaving` heads: gratuity, retrenchment
  compensation; ESI Act s.2(22)(d), Code on Social Security s.2(88)(j), (k)): ₹15,000 basic and ₹5,000 encashed pay ESI on
  ₹15,000, ₹113 and ₹488. The disability
  flag is on the employee (`SaveEmployeeRequest.hasDisability`) and needs the certificate number (UDID or medical board number)
  as its evidence; the issuer (`disabilityIssuedBy`), the date it is valid until (`disabilityValidUntil`, for a temporary
  certificate) and the scanned certificate (`disabilityCertificateFileId`, a file in the encrypted store, as a credential keeps
  one) complete it. The ₹25,000 ceiling stops applying to payroll months after the valid-until date: the payslip warns, and
  processing says how many employees' certificates have lapsed. Someone covered earlier in the contribution period
  (April–September, October–March: a payslip of the period with ESI deducted) stays covered to its end after a raise above the
  ceiling (s.2(9) proviso).
* **Minimum wage** (`MinimumWages`, table `minimum_wage_settings`): a state's minimum monthly wage per staff category,
  effective-dated and keyed by **state code**, as professional-tax slabs are. The state of a payslip is the professional-tax
  state of the employee's salary structure (the state rule the module already keeps); the category is that of the employee's
  designation. A zone within a state is not modelled: enter the state's rate for the zone the hospital is in.
  `PUT /api/v1/hr/payroll/minimum-wages/{stateCode}/{category}/{yyyy-MM-01}` (`SaveMinimumWageRequest {monthlyWage, notes,
  version}`, 0 = none from then on; `payroll.approve`), `GET .../minimum-wages?stateCode=`. A second state's minimum never
  reaches the first state's payslips. A change that **lowers** a minimum (or clears it), or takes effect for a month whose
  payroll is not yet approved (a draft or processed run from that month on), waits for a second person who approves payroll
  (202, `hr.minimum_wage`, never the one who asked); a raise for a month still to come is made at once. Both are audited as
  `payroll.minimum_wage_changed` with the values, and with both names when it waited. The screen is **HR → Payroll → Minimum
  wages**.

  What is compared: the **regular earned wages** (the salary structure's earnings under the Code's definition, as for PF,
  without the month's one-off arrears or incentives, which could hide a shortfall) against the minimum pro-rated by the days
  paid, so loss of pay is not underpayment. **Trainees** (employment type Trainee: an apprentice or trainee is paid a stipend,
  not wages, Apprentices Act 1961) are not compared, and processing says how many. Interns and everyone else are compared.
  A payslip below the minimum is **held** (`minimumWageHeld`, `minimumWageShortfall`), says by how much, and the payroll cannot
  be approved (422 `payroll.below_minimum_wage`, naming the employees). So is a payslip that **cannot be compared** with a
  minimum (`minimumWageUnchecked`): no designation (or a deleted one), no state on the salary structure, or no minimum set for
  the state and category; processing says how many and why ("3 employee(s) have no minimum-wage category: their payslips are
  held until one is set or an exception is approved") and points to the screens. An exception is a payroll input of kind
  `MinimumWageException` (amount = the shortfall accepted up to, description = the reason, at least 10 characters; for a payslip
  with nothing to be compared with, any amount), which waits for a second person who approves payroll (`hr.payroll_input`,
  never the one who asked, never for one's own pay) and is audited with both names and the reason (`payroll.input_added`);
  once approved and the payroll processed again, the payslip is released. The bonus register and the full-and-final
  settlement default their minimum wage from these settings (the employee's state and category, in force for the year's last
  month or the last working day); a minimum wage typed for either overrides.
* **Professional tax** (`ProfessionalTaxCalculator`): state slab table. Monthly states apply to the month's gross,
  with an optional February amount. Half-yearly states (Tamil Nadu) apply in the deduction months to the half-year's
  gross from earlier payslips, judged on the employee's own time on the rolls in the half-year (`HalfYearService`):
  * with no earlier payslip of the half-year, the month's gross is projected over the months of the half-year they were
    on the rolls in, not six (a joiner of 1 August first paid in September on ₹15,000: ₹30,000, ₹180, not ₹90,000);
  * fewer than 60 days on the rolls in the half-year pay none for it (the half-yearly profession tax is levied on those
    who hold their appointment for at least sixty days in the half-year; verify with the local body, as the slabs);
  * a leaver pays in the month of their last working day, on the half-year's income to then, when no deduction month of
    the half-year has come yet (they are not paid in the one to come).
* **TDS** (`PayrollTaxContext`, `TdsProjector`, `IncomeTaxCalculator`): computed every month under s.192, not typed:
  the year's tax under the employee's regime and declaration (new regime if none), on the salary paid so far this
  financial year, this month's and the structure's full month for each month left to March (or the last working day),
  less the TDS already deducted (here and by a previous employer), spread over this and the months left. Rates come
  from the dated table `IncomeTaxRates` (FY 2024-25 to 2026-27). Without a PAN, at least 20 % (s.206AA). This month's
  `TdsOverride` still wins; a year without rates falls back to the structure's `monthlyTds` with a warning. See
  [statutory-returns.md](statutory-returns.md).
* **Payslip** (`PayrollCalculator`): earnings are pro-rated by payable ÷ calendar days, and %-of-basic heads follow
  basic. One-off inputs are not pro-rated. Negative net pay is an error that blocks approval. A salary structure revised
  during the month pays each structure for its own days (`StructurePart`): the earlier one from the month's start to the
  day before the revision, the new one from it, each less the loss of pay of its own days (a loss-of-pay override is
  shared by the days each covers). A revision from 16 April of ₹20,000 basic to ₹30,000 pays ₹10,000 + ₹15,000 = ₹25,000.
  The statutory settings, deductions and contracted gross are the structure's in force at the month's end.

### Statutory returns, TDS and separation dues (`/api/v1/hr/statutory`)

The ECR, ESIC file, Form 24Q (FVU input), Form 16 Part B, bank upload files for SBI, HDFC and ICICI, tax declarations
and computation (both regimes), gratuity, the bonus register and the full and final statement, with the employer's TAN,
EPFO and ESIC codes and the TDS challans. Endpoints, rules and file layouts (with sources and dates) are in
[statutory-returns.md](statutory-returns.md). Employees see and change their own declaration and computation at
`GET/PUT /api/v1/hr/me/tax-declarations/{fy}` and `GET /api/v1/hr/me/tax-computation/{fy}`, whichever facility they are
signed in at: their record, declaration, salary structure and payslips are read from every facility, and a new declaration
is kept with their record's facility.

### Self-service (`/api/v1/hr/me`, permission `hr.self`)
`GET profile` · `GET roster?from&to` (published and locked periods only) · `GET roster/colleagues?from&to` ·
`GET/POST roster/swaps` · `POST roster/swaps/{id}/accept`, `decline` or `cancel` · `GET attendance?from&to` · `GET credentials` · `GET leave/balances?year` ·
`GET/POST leave/requests` · `POST leave/requests/{id}/cancel` · `GET/POST attendance/regularisations` ·
`POST attendance/regularisations/{id}/cancel` · `GET/POST overtime` · `POST overtime/{id}/cancel` ·
`GET payslips` (approved months only) · `GET payslips/{id}` ·
`GET team/leave-requests?status` · `POST team/leave-requests/{id}/approve|reject` · `GET team/regularisations?status` ·
`POST team/regularisations/{id}/approve|reject`. The employee is always resolved from the signed-in user (403
`hr.self.not_linked` when the user has no employee record).

## Domain events
| Event | Raised when | Notes |
|---|---|---|
| `EmployeeJoined(EmployeeId, EmployeeCode, FacilityId, UserId)` | employee created | for canteen credit accounts and user provisioning |
| `EmployeeSeparated(EmployeeId, EmployeeCode, FacilityId, UserId, LastWorkingDay, Reason)` | separation | pending leave is cancelled and approved leave ended at the last working day, future roster is removed, the practitioner link is let go, user administrators are asked to disable the sign-in |

No integration events are handled.

## Services for other modules
Both are scoped services registered by `HRModule.AddServices` in namespace `HyFib.HealthCare360.Modules.HR.Services`.

**`IEmployeeDirectory`** is a read-only lookup that returns identification only. It never returns bank, PAN,
statutory, contact or salary data, so callers need no HR permission.

| Method | Returns |
|---|---|
| `FindByCodeAsync(string code, CancellationToken)` | `EmployeeDirectoryEntry?` for a code such as `NH00042`. The code is trimmed and upper-cased. Anything other than 1–24 ASCII letters or digits returns `null` without querying the database. |
| `FindByIdAsync(Guid employeeId, CancellationToken)` | `EmployeeDirectoryEntry?`, so a caller can re-check an id it stored earlier. |

`EmployeeDirectoryEntry(EmployeeId, EmployeeCode, FullName, FacilityId, DepartmentId, DepartmentName,
DesignationName, IsActive)`:
* `IsActive` is true only when all of these hold:
  * the status is Active, Probation or OnNotice;
  * the joining date is on or before today (IST);
  * today is not after the last working day.
* Suspended and separated employees are therefore inactive, and callers should refuse new credit for them.
* Codes carry the facility prefix and are unique across the group. Deductions also post to the employee's own
  facility. For both reasons the lookup ignores the caller's facility filter. A caller that must restrict to its own
  site compares `FacilityId`.
* Soft-deleted employees are never returned.

Canteen staff credit (SupportServices, CAN-03) uses both services; SupportServices (layer 6) references HR (layer 2):
1. A staff-credit sale looks the staff code up with `IEmployeeDirectory.FindByCodeAsync`. Unknown codes and inactive
   employees are refused, and the bill carries the name from HR.
2. Month-end settlement posts each employee's balance with `PayrollInputService.PostDeductionAsync(employeeId, year,
   month, "CANTEEN", amount, description, "canteen:{period}:{code}")`. Balances that cannot be posted (employee not in
   HR, payroll month already approved) are left outstanding and listed in the settlement result.

**`PayrollInputService.PostDeductionAsync(employeeId, year, month, componentCode, amount, description,
sourceReference)`** records a payroll deduction, for example canteen staff credit (CAN-03):
* It creates the month's draft run if needed.
* It is idempotent on `sourceReference`.
* A month already processed goes back to draft, so it is not approved on payslips without the deduction (the canteen marks
  the credit recovered as soon as it is posted). It runs in the caller's transaction when there is one (the canteen's
  settlement) and takes the month's lock there.
* Once the month is approved, it returns 422 `payroll.closed`.
* The month it posted to is not deleted while it holds the deduction (`payroll.has_posted_inputs`): the canteen does not
  post it again.

**`IDoctorDutySource`** (Platform contract, `Platform/Contracts/DoctorDutyContracts.cs`, ROS-07 and ROS-09): HR registers
`DoctorDutySource` in place of Platform's stand-in (`NullDoctorDutySource`: no doctor rostered, no leave known).
* `DutyAsync(practitionerIds, from, to, ct)` → for each practitioner HR knows, `DoctorDuty {Rostered (facility, day),
  OpdDuty, Leave}`; `DoctorDuty.Allows(facilityId, date, start, end)` is the rule above. A practitioner HR does not roster
  and who has no approved leave is left out. Scheduling reads it for slots, booking, reminders, the waitlist and stranded
  bookings.
* `OnDutyAsync(facilityId, departmentId, staffCategory?, at, ct)` → `OnDutyStaff[] {employeeId, name, userId,
  practitionerId, staffCategory, shiftCode, from, to}`: who a published roster has on duty at that moment in the
  department, of the category when one is given, less those on approved leave then. For routing work to whoever is on
  duty (task tracking); no endpoint.
* HR tells `IDoctorDutyListener` (implemented by Scheduling) of each change to doctors' duty, inside its transaction.

**`IRegistrationStanding`** (Platform contract, `Platform/Contracts/RegistrationContracts.cs`) answers, for the modules
that may not reference HR, whether a practitioner's council registration has lapsed on a day. HR registers
`RegistrationStanding` in place of Platform's stand-in (`NullRegistrationStanding`, which knows of no registration and
so finds none lapsed while HR is not loaded).
* `LapsedOnAsync(practitionerId, council, day, ct)` → `LapsedRegistration(Name, Number, ExpiredOn)?`, with
  `council` `Medical` (credential type `MedicalCouncilRegistration`) or `Nursing` (`NursingCouncil`).
* It reads the credentials of the employee record that links the practitioner (`Employee.PractitionerId`, one live
  record at most), in any facility, with the rule above: null while one is valid, and when none is recorded.
* `LapsedRegistration.Describe()` words it for an alert: "Tamil Nadu Medical Council registration no. 54321 expired on
  15 Oct 2026".
* Clinical asks it when an e-prescription is checked and signed (a refill too), and for a ward medication order, the
  ordering doctor's (`docs/modules/clinical.md`, *Prescribing safety*). Pharmacy asks it when refills are recorded on a
  prescription (only an authorisation that grants more) and when a refill request is approved (`RefillService`,
  `docs/modules/pharmacy.md`, *Refill rules*).

## Background jobs (only when `PlatformOptions.RunsJobs`; cluster-safe through PostgreSQL advisory locks)
* `AttendanceComputationJob`: after 01:30 IST, recomputes the previous two days for every facility, and after nights it
  did not run (the server was off, the run failed) catches up from the first day on which someone whose attendance is
  computed (on the rolls, not exempt) has none, at most 62 days back, so a day computed by hand after an outage does not
  hide the days before it. Days of months whose payroll is approved are neither looked at nor computed.
* `CredentialExpiryAlertJob`: after 08:00 IST. Each credential alerts once at 30 days, once at 7 days and once on
  expiry. The employee receives a personal notice and `hr.credentials.manage` holders receive one summary per
  facility.
* `BiometricPullJob`: every minute, reads the terminals HC360 reads whose interval has passed (four at a time, each
  under its own lock), and reports terminals that have gone quiet and those whose memory is nearly full.

## Notifications
In-app only (`NotifyUsersAsync` / `NotifyPermissionHoldersAsync`): leave and regularisation requests (to the manager,
or HR when there is no manager), decisions (to the employee), overtime applied for (to the facility's
`hr.overtime.operations` holders), approved by Operations (to its `hr.overtime.approve` holders and the employee),
approved by HR or rejected (to the employee, and to whoever applied on the employee's behalf), a roster published (to its staff), a published roster
changed (to each staff member whose duties change, with the reason), a swap asked for, agreed, declined, approved or
rejected (to the two people), salary bank account changed (to the employee, as a
fraud alert), salary credited, credential expiry, separated employee (to `admin.users.manage` holders), an attendance
terminal not heard from (to `hr.attendance.manage` holders, once per outage), an attendance terminal whose memory is
nearly full (to `hr.attendance.manage` holders, once until it has room again), and punches a terminal sent late for a
month whose payroll is approved (to `hr.attendance.manage` holders). No SMS templates.

Realtime: `hr.attendance.punched` on the facility topic (`facility:{id}`) when punches come in, carrying only their count
(`{punches}`); the live board refetches on it.

## Number series
`hr.employee`: `{FAC}00{SEQ:3}`, per facility, never resets (e.g. `NH00042`; past 999 the running number grows, `NH001000`). Until Dec 2026 the default was `{FAC}EMP{SEQ:5}` (`NHEMP00042`): at start-up a series still on that default moves to the new one and keeps counting, codes already issued are kept, and a format an administrator set is left alone.

## Seed data (`HrSeeder`, order 110, idempotent)
23 designations, leave types (CL 12, SL 12 with 30 carry-forward, EL 15 with 45 carry-forward and encashable, ML
182 calendar days for women, CO, LOP unpaid), pay heads (BASIC, HRA 40 %, CONV, MEDICAL, SPECIAL, NIGHT, OT,
ARREARS, INCENTIVE, LEAVE_ENC (taxable, outside PF and ESI wages); deductions CANTEEN, ADVANCE, LOAN, UNIFORM, OTHER_DED; statutory PF/ESI/PT/TDS), professional
tax for **TN** (half-yearly, collected in Sep and Mar: ₹0 / 180 / 430 / 930 / 1,025 / 1,250 at ₹21,001 / 30,001 /
45,001 / 60,001 / 75,001) and **KA** (₹200 a month from ₹25,000, ₹300 in February), and shifts GEN 09:00–17:30, MOR
07:00–14:00, EVE 14:00–21:00 and NGT 21:00–07:00 per facility (NGT does not allow OPD when seeded; a shift a hospital
already had keeps allowing it). National holidays (26 Jan, 1 May, 15 Aug, 2 Oct) are
seeded for this year and next. Five demo employees with salary structures are added only when `SeedDemoData` is on.
**Verify the professional-tax slabs with the local body before go-live.**

## Security and privacy
* Bank account, IFSC and PAN are AES-GCM encrypted with `IFieldProtector` and marked `[SensitiveData]`. Screens show
  them masked only. Blind indexes detect shared salary accounts and duplicate PANs. Changing bank details or the
  payment mode waits for a second person who approves payroll (never the employee), is audited with both names and the
  account's last four digits, and the employee is always notified. A change waiting keeps its account encrypted in the
  approval request.
* Only the bank-transfer CSV contains decrypted values. It requires `hr.payroll.approve` and an approved run, and
  every export is audited (PRV-04).
* Punches (`attendance_punches`) and computed days (`attendance_days`) are `[NotAudited]`. Regularisations, leave,
  payroll and masters are data-audited.
* Terminals send only attendance logs. From the terminals it reads, HC360 reads the attendance records, the clock, the
  firmware and model name and how full the memory is, and, only when HR opens a terminal's page, each enrolled person's
  number, name and role (shown, never stored; the password and card number sent with them are skipped). Biometric
  templates and faces never reach the server (DPDP data minimisation). The integration log keeps counts of people,
  never their numbers or names, and the realtime punch event carries a count only.
