# Code review of HR time and pay, 9 December 2026

Risk-driven review of the HR time and pay features that only CI had checked, at `86afd995`:

* rostering from PR #451 (stream E: `7d67aa70` "HR rosters all staff and doctors, and doctors' OPD slots follow the roster",
  docs `aa91aa1b`);
* biometric attendance from PR #453 (merge `689f3ff1`): shifts from punches, the live board, the terminal's people and
  memory, night duties;
* overtime and the full and final settlement from PR #455 (merge `6a80b5ea`), and the follow-ups on main `30814538`,
  `4c3a31c3`, `853caa07`, `b6b77b44`, `cce9be5f` and `7d6dc92d`.

Code: `Modules.HR` (Attendance, Overtime, Payroll, Rostering, Statutory) and `Modules.Scheduling` (OPD slots that follow
the roster). Docs: `docs/modules/hr.md`, `docs/modules/scheduling.md`, `docs/modules/statutory-returns.md`.

Result: **no finding of medium or higher severity**, so no failing test and no fix was committed at the time of the review.
Four low findings are listed below. One of them (rostering-1) was reproduced with a temporary integration test that was not
committed. Three of the four were fixed afterwards, each with its test (see "Fixed"); rostering-2 stays open.

## How it was done

1. **Risk map.** The same areas as the review of 4 December, narrowed to time and pay: money (pay, loss of pay, overtime
   pay, rates and hourly wages, the full and final settlement, payment twice by payroll and settlement, rounding); rules as
   the docs state them (minimum wage, overtime terms, PF/ESI treatment of the overtime head); time (IST dates, night
   shifts across midnight, late and out-of-order punches, the day after the last working day, month ends); concurrency
   (two approvals at once, `PayrollRunLocks`, recompute while a payroll is approved, terminals that send again);
   authorization (who asks for, approves and pays overtime, approving one's own, maker-checker, who reads whose pay);
   biometric privacy and terminal identity (`docs/security/SECURITY.md`); rostering (slots that follow the roster,
   bookings left outside duty, double booking, leave).
2. **Trace.** Each flow was followed from the endpoint and its permission through the service, the domain rules, the
   EF query and, for the ledger change, the migration. The docs were read for what each rule is meant to do; no rule of
   law was added that the docs or SRS do not state.
3. **Second pass.** For each finding the review looked for a guard elsewhere that refutes it: locks, row versions
   (`xmin`), unique indexes, checks in the other module, the web form. The guards found are under "Checked and not a
   defect". Two candidates were lowered to low this way: rostering-1 (the docs say a separation is recorded as it
   happened, with the status *On notice* for the notice period) and overtime-1 (it needs attendance data that contradicts
   the recorded last working day).
4. **Proof.** A finding of medium or higher severity needed a regression test that fails on the current code, then a
   fix made test-first and reverted once to see the test fail. None was confirmed at that severity. Rostering-1 was run
   once as a temporary integration test (below) to confirm what the code reading said; the test was then deleted.

## Findings

Severity is the value after the second pass.

### High

None.

### Medium

None.

### Low (confirmed)

| ID | Defect | Where | Test |
|---|---|---|---|
| rostering-1 | **Fixed in `c632cd25`.** **A separation recorded ahead of the last working day takes the doctor out of HR's duty at once.** `Employee.Separate` sets the status to Separated and lets the practitioner link go the moment it is recorded, and checks only that the last working day is not before joining; the separation dialog has a minimum date and no maximum. `DoctorDutySource.DutyAsync` reads only employees who are linked and not separated, so for the rest of the notice period the doctor's approved leave and published roster no longer limit their OPD slots, and a booking on a leave day is accepted. The on-duty list (ROS-09) drops them the same way, and the terminal roll lists them as left. From the code (not run): days after the last working day that the published roster had closed (a week off, a duty without OPD) open to booking again, because the roster entries after it are removed without telling Scheduling and `EmployeeSeparated` has no handler; bookings already made for those days are not told. New bookings stop only when the practitioner is made inactive in masters (`AppointmentBookingService.cs:300`). Lowered from medium: the docs and `SeparateAsync` say a separation is recorded as it happened, and the status *On notice* covers the notice period, so this needs a future date that nothing refuses. | `Modules.HR/Domain/Employee.cs:195-213`, `Services/DoctorDutySource.cs:27`, `:105`, `Features/Attendance/BiometricDeviceEndpoints.cs:89`, `Services/EmployeeService.cs:318`, `src/web/apps/staff/src/modules/hr/SeparateDialog.tsx:127-130` | Temporary probe, not committed: a consultant with daily morning sessions (16 slots), linked to an employee, with approved LOP leave 20 days ahead (0 slots that day). After a separation with a last working day 40 days ahead, the leave was still approved and the day showed all 16 slots again. |
| overtime-1 | **Fixed in `a7fea415`.** **The leaving month's payroll and the full and final settlement disagree on overtime after the last working day.** `OvertimeSelection.ForPayroll` bounds a request by the joining date and the payroll's month only, so the leaving month's payroll pays approved overtime read on a day after the last working day. The settlement refuses the same request ("is after the last working day, so the settlement does not pay it"). It needs an approved request and reader evidence for a day after the recorded last working day: attendance worked out before the separation was recorded (`ComputeBatchAsync` skips the days after the leaving date but does not delete them), with punches on that day. The ledger still stops payment twice. | `Modules.HR/Domain/OvertimeSettlement.cs:58-67`, `Services/StatutoryService.cs:626-630` | None |
| settlement-1 | **Fixed in `b1357e22`.** **The settlement takes the last working day from the request.** `WorkOutFullAndFinalAsync` uses `r.LastWorkingDay ?? employee.LeavingDate`, and `SettleFullAndFinalAsync` goes through it, so a settlement can be recorded on a day other than the recorded leaving date. A later day lets it settle overtime read after the leaving date; an earlier one leaves approved overtime between the two days to be paid by nothing once the leaving month's payroll is approved (after the settlement, overtime is neither asked for nor finally approved). The leave year debited and the statement's figures move with it. Settling only needs payroll approval and the existing maker-checker. | `Modules.HR/Services/StatutoryService.cs:536`, `:656-700` | None |
| rostering-2 | **Open.** **OPD duty is not kept per facility.** `DoctorDuty.Allows` checks the facility for "rostered that day" but accepts OPD duty from any facility's roster, as `DutyAsync` reads the cells without their facility. Reachable only for a doctor in two facilities' published periods on one day (a transfer in the middle of a period), since roster entries are saved under the employee's own facility. | `Platform/Contracts/DoctorDutyContracts.cs:29-31`, `Modules.HR/Services/DoctorDutySource.cs:51-57` | None |

### Fixed

| ID | Commit | What was done | Test |
|---|---|---|---|
| rostering-1 | `c632cd25` | `Employee.Separate` refuses a last working day after today in the facility's time zone (`TimeProvider.LocalToday()`, IST) with the field error the joining-date check gives, saying that the day is still to come, that the employee is put on notice and that the separation is recorded on or after that day. Today and earlier days after joining are accepted. `EmployeeService.SeparateAsync` is the only path that records a separation (no import or approval action does). The separation dialog has a maximum of today beside its minimum and refuses a later day when sent. The four far-future separations in `EmployeeRecordReviewTests` moved to 2025 and 2026 days. | `EmployeeTests.Separation_cannot_be_ahead_of_today_and_leaves_the_record_as_it_was`, `EmployeeTests.Separation_is_recorded_for_today_and_for_the_joining_day`, `EmployeeRecordReviewTests.A_last_working_day_still_to_come_is_refused_and_today_or_an_earlier_day_is_recorded`, `SeparateDialog.test.tsx` (two tests) |
| settlement-1 | `b1357e22` | Settling (`SettleFullAndFinalAsync`) refuses a requested last working day that differs from the recorded leaving date (`settlement.last_day_differs`, 422); the same date or none settles on the recorded one. An employee with no leaving date is refused (`settlement.not_leaving`), also when the status says separated but no date was recorded (it used to settle on the request's day or today). The statement without `/settle` still works out on any day, to preview it. | `LeaveEncashmentTests.Settling_is_on_the_recorded_leaving_date_and_a_requested_day_that_differs_is_refused_though_the_statement_can_be_worked_out_on_it` |
| overtime-1 | `a7fea415` | `OvertimeSelection.ForPayroll` stops at the day after the leaving date (the morning after the last night), and the payroll pays only requests whose attendance day is on or before the leaving date (`OvertimeSelection.ReadUpTo`), as the settlement does. | `OvertimeEndToEndTests.The_leaving_months_payroll_does_not_pay_overtime_read_on_a_day_after_the_last_working_day_and_nor_does_the_settlement`, `OvertimeSettlementTests.A_leavers_payroll_does_not_select_overtime_worked_after_their_leaving_date_as_the_settlement_does_not_pay_it`, `OvertimeSettlementTests.A_payroll_pays_a_request_read_on_a_day_up_to_the_leaving_date_only`, and the SQL check in `OvertimeSettlementTests.The_selection_is_one_postgresql_query` |

What a fix would need (rostering-2 is still open; the others were done as the first option):

* rostering-1: one rule for a last working day still to come. Either refuse it (the status *On notice* until then;
  four separations in `EmployeeRecordReviewTests` are on far-future days and would need other dates), or keep a
  separated employee on the rolls until the last working day wherever the status is read, which for the duty source
  also means keeping the practitioner link until then.
* overtime-1: read the leaving date on the attendance day in the payroll's overtime, as the settlement does, or have the
  separation say which approved overtime falls after the last working day.
* settlement-1: settle on the recorded leaving date, or refuse a request whose last working day differs from it.
* rostering-2: carry the facility with each OPD duty interval.

## Checked and not a defect

What the second pass found, by risk:

* **Two approvals at once.** Overtime, leave and swap requests carry a row version (`xmin`), so the second of two
  decisions saved together fails.
* **HR approval against payroll approval.** HR's approval locks the work date's payroll month
  (`PayrollRunLocks.LockMonthsAsync`) and sends processed runs from that month back; payroll approval re-works the
  payslips under the same lock and refuses a stale run (`payroll.stale`).
* **Payroll and settlement paying one request.** One live ledger row per request (`ux_overtime_settlements_request`);
  the payroll's approval answers 409 `payroll.overtime_settled`, and the settlement 409 `settlement.overtime_settled`.
  A reopened payroll's rows are removed; if the settlement pays the request meanwhile, the payroll's next approval finds
  the payslip stale.
* **HR approval against the settlement.** The settlement refuses while a request waits (`settlement.overtime_waiting`),
  and HR's approval refuses after it (`overtime.settled_on_leaving`).
* **Separation against payroll approval.** The send-back loads and saves the runs, so the row version turns the race into
  a concurrency error for one of the two.
* **Approving one's own.** Both overtime stages compare user ids with the employee's, the asker's and the other
  approver's; payroll and settlement maker-checker include whoever asked for the overtime they pay; one's own
  attendance correction is refused (`hr.attendance_own`); a swap's parties do not approve it.
* **Booking against a roster or leave change.** Booking takes the doctor's advisory lock shared before it works out the
  slots; HR's change takes it exclusive in its own transaction (`DoctorDutyListener`). Either the booking waits and is
  refused, or HR's change waits and tells the patient. Roster saves, period publishing, leave approval and leave
  cancelling all tell Scheduling.
* **Late and repeated punches.** A unique index on terminal, PIN and time drops a punch sent again; a late punch works
  out its day and the day before (the night shift's out-punch); a closed month is not worked out again, and HR are told.
  The nightly run works out the two days before its date, so a same-morning out-punch is still read.
* **Terminal identity and privacy.** ADMS needs a registered serial and the terminal's IP, with forwarded headers trusted
  only from configured proxies; the JSON API needs the serial and a key compared by hash in fixed time. The terminal's
  user records are read without password or card number, and terminals are only read, never cleared.
* **Night shifts across midnight.** Overtime is read on its attendance day (`OvertimeDays`): morning overtime after a
  night shift on the night's day, also on the morning after the last working day's night (`cce9be5f`).
* **Loss of pay by the hour.** Days outside employment are not payable, missing days are charged and reported, a stale
  day blocks the payslip, and the result is clamped to the days employed.
* **Amounts.** Overtime is paid in whole blocks, up to what the reader proves less what was paid for the day before, at
  the structure and terms in force on the day, rounded to the paisa.
* **Who reads pay.** Overtime lists and the reconciliation carry minutes, not amounts.

## Patterns behind the findings

* **"Separated" read as "gone".** The duty source, the on-duty list and the terminal roll read the status; attendance and
  payroll read the leaving date. Both agree when a separation is recorded on or after the last working day, as the docs
  intend. They parted when it was recorded ahead of it, which nothing refused (rostering-1, now refused).
* **Two payers, two selections.** Payroll and the settlement both pay overtime, and the ledger keeps them from paying a
  request twice, but each decided what is payable by its own rule at the edges of employment (overtime-1, settlement-1,
  both now fixed so that the two agree).

## Baseline

At `86afd995`, with nothing changed:

| Check | Result |
|---|---|
| `dotnet build tests/Modules/HyFib.HealthCare360.Modules.HR.Tests -c Release` | 0 errors |
| `dotnet build tests/Modules/HyFib.HealthCare360.Modules.Scheduling.Tests -c Release` | 0 errors |
| `dotnet build tests/HyFib.HealthCare360.IntegrationTests -c Release` | 0 warnings, 0 errors |
| HR unit tests | 871 passed |
| Scheduling unit tests | 195 passed |
| `OvertimeEndToEndTests` (overtime, the settlement's overtime) | 21 passed |
| `AttendanceSheetTests` | 1 passed |
| `AttendanceBoardTests` | 1 passed |
| `PayrollApprovalReviewTests` | 9 passed |
| `LeaveEncashmentTests` (settlement, encashment) | 3 passed |
| `EmployeeRecordReviewTests` (separation) | 10 passed |
| `RosterDoctorDutyTests` | 1 passed |
| `dotnet format whitespace . --folder --verify-no-changes` | no changes |

## Not covered

* Races were reasoned from the locks, row versions and indexes in the code. None was run as a two-connection test.
* `PunchAllocator` and `ShiftDetector` (overlapping punch windows, shifts found from punches) and `AttendanceNow` (the
  live board's reading of punches so far) were skimmed only, resting on their unit tests.
* The staff app was not traced, except the separation dialog's date limits.
* Rules were checked against the docs only, not against the law: PF and ESI treatment of overtime, minimum wage, and
  limits on overtime hours.
* Migrations were read only for the ledger change (`20261207003055`: nullable payroll and payslip, downgrade refused while
  the settlement's rows exist).
* The whole integration suite was not run (it takes about 55 minutes); only the classes above.
