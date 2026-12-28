# People (HR), insights and administration

This part covers the screens that run the hospital as an organisation rather than a patient's visit. **Human resources** holds the staff master, duty roster, attendance, overtime, leave, payroll and licence tracking, plus a self-service area every member of staff uses. **Analytics** gives managers the headline figures, MIS reports, dashboards and scheduled e-mails. **Approvals** is the inbox where a second person decides a change that someone else asked for. **Administration**, **Hospital setup**, **Privacy** and **Printers** are the controls that IT, the hospital administrator, the grievance officer and the Data Protection Officer use to keep the system, the masters and the DPDP Act duties in order.

Most screens here are shown only to people who hold the matching permission, so a given user sees a short menu. Roles named below are the default roles; hospital administrators (Hospital admin) and the super administrator (Super admin) hold most of the administration permissions, and a few (system management, roles, backups, integrations) are super-administrator only by default. A role's permissions can be changed under **Administration › Roles and permissions**.

## How the work flows

### My HR (self-service)
1. The employee opens **My HR** for today's duty, leave balance and licences, and the pages for roster, leave, attendance, overtime and payslips.
2. They ask for what they need: leave, an attendance correction, overtime, or a roster swap or change.
3. Their reporting manager (**My team**) or HR decides. Approved months of payslips appear under **My payslips**.

### Employees and licences
1. HR adds the employee (**Employees › Add employee**); the employee code is issued on saving.
2. Payment details and some pay-related changes are asked for, then approved by a second person (see Approvals).
3. Licences are added on the employee's **Credentials** tab; **Credentials and licences** lists what is expiring.
4. When someone leaves, HR uses **Separate employee**.
- Employee status: **Active**, **On probation**, **Serving notice**, **Suspended** → **Separated** (separation has its own action and cannot be undone from the screen).
- Licence status: Valid → **Expires in 30 days** → **Expires in 7 days** → **Expired**. Reminders go out 30 and 7 days before and on the day.

### Duty roster and shifts
1. Set up **Shifts**, then **Roster rules and coverage** (rest and hours limits, minimum staff per shift, rotation patterns).
2. Plan a month on **Duty roster** (create a roster period, assign shifts, check conflicts, save).
3. **Review and publish** the period; staff then see it in **My roster**. Later changes need a reason and are recorded as revisions.
4. **Lock roster** when the month is final; attendance and payroll rely on a locked roster.
- Roster period: **Draft** → **Published** → **Locked**.
- Swap or change request: **Waiting for the colleague** → **Waiting for HR** → **Approved** / **Rejected by HR** (also **Declined by the colleague**, **Cancelled**, **Lapsed**). A change asked of HR skips the colleague step.

### Attendance
1. Terminals send punches; HC360 works out each day from punches, roster, leave and holidays (run every night for the previous two days, or on demand).
2. HR watches **Today** and the **Daily sheet**, and fixes missed punches under **Corrections**.
3. Before payroll, check the **Month summary**: absences and missed punches become loss of pay unless corrected.
- Correction request: **Waiting for approval** → **Approved** / **Rejected** / **Withdrawn**. Approving recomputes the day at once.

### Overtime
1. The employee presses OT-In and OT-Out on the attendance reader and applies for overtime in **My overtime**.
2. Operations approves first, then HR, two different people.
3. **Overtime reconciliation** compares what the reader shows with what was approved; payroll pays the smaller of the two.
- **Waiting for Operations** → **Waiting for HR** → **Approved** (or **Rejected** / **Cancelled**).

### Leave
1. Staff apply (or HR applies for them). The reporting manager or HR approves; the balance is checked again at approval.
2. Balances are credited each year (**Leave balances**), using the rules set under **Leave types** and the **Holidays** list.
- **Waiting for approval** → **Approved** / **Rejected**; **Approved** or waiting leave can become **Cancelled** (withdrawn by the employee, or cancelled by HR).

### Payroll
1. HR creates the month's payroll (**New payroll**) and adds inputs (one-off earnings or deductions, loss-of-pay or TDS overrides).
2. **Process payroll**, check payslips and fix any with errors.
3. A second person (never the one who made the month) **Approves**; then **Mark as paid** (with the bank reference) and **Lock payroll**.
- Payroll run: **Collect inputs** (Draft) → **Processed** → **Approved** → **Paid** → **Locked**. An approved run can be **Reopened** to correct inputs.

### Analytics
1. Managers read the **Executive dashboard** for headline figures, then open the **MIS reports** behind them.
2. Useful reports are saved onto **Dashboards**, e-mailed on a schedule (**Scheduled e-mails**), or written as files for Power BI (**BI extracts**).
3. The administrator sets targets in **KPI targets**; the owner role is told when a figure turns amber or red.

### Approvals (maker-checker)
Some changes are too sensitive for one person: a price, a refund, a patient merge, a salary change, a colleague's mobile number. The person who needs the change **asks** for it, with a reason. Until a second person approves, **what is in force stays in force**. The person who asked can never approve it, and for pay and leave changes neither can the employee concerned. The second person opens the request in **Approvals**, reads what changes, and either **Approves** (the change is made then) or **Rejects** with a reason. The person who asked may **Withdraw** it.
- **Waiting for approval** → **Approved** / **Rejected** / **Withdrawn**.
- A request not decided in time shows as expired.
- **Approved, not made**: the approval was given but the change could no longer be made (for example the record changed meanwhile). Nothing was changed, and the screen says why.

### Administration and setup
1. Install the hospital: **Facilities and letterhead**, **Departments**, **Specialities**, **Doctors and clinical staff**, **Services and prices**, then **Number formats** and **Print templates** before the first numbers are issued.
2. Create staff accounts and roles (**Users**, **Roles and permissions**); enrol workstations (**Devices**).
3. Connect outside services (**Integrations**, **Settings**, **Notification templates**) and test each one; use the simulator while training.
4. Watch **System health**, **Backups** and the **Audit log**.

### Privacy (DPDP Act)
1. A request about personal data is **logged** (front desk, e-mail, letter, phone) or arrives from the patient portal.
2. The privacy officer **starts** it, **confirms identity**, assigns an owner, then gets the data summary, corrections or erasure done and **answers** by the reply-by date.
- Request: **New** → **In progress** → **Completed** / **Partly completed** / **Declined** (or **Withdrawn**).
- Breach: **Board not told yet** → **Board told** → **Report sent** → **Closed** (closing waits for the Data Protection Officer).

## Screens

## Human resources

### 1. HR overview
**Where:** People › Human resources › HR overview · **Route:** `/hr` · **Used by:** HR manager (`hr.employees.read`, `hr.employees.manage`, `hr.attendance.manage`, `hr.roster.manage`, `hr.leave.approve`, `hr.payroll.process`, `hr.payroll.approve`, `hr.credentials.manage`; any one opens it). Staff with only self-service are sent to **My HR**.

**Purpose.** The HR manager's morning page: headcount, today's attendance, and what is waiting.
**What it shows.** Cards for **Employees**, **Present today** (with the absent count), **On leave today**, **Licences due** (expired or expiring in 30 days) and **Waiting for approval**; lists of **Leave waiting for approval**, **Attendance corrections waiting**, **Licences expiring soon**, and the latest **Payroll** run with its status. Each card shows only if you hold the matching permission.
**What you can do.** **Add employee** — opens the new-employee form. **Update from punches** — recomputes today's attendance from the terminal punches. Approve or reject leave and attendance corrections straight from the lists (a rejection asks for a reason). **Open payroll** — goes to Payroll runs.
**Rules and checks.** Nobody can approve their own request; the leave balance is checked again on approval.

### 2. My HR
**Where:** People › Human resources › My HR · **Route:** `/hr/me` · **Used by:** all staff roles (`hr.self`)

**Purpose.** A member of staff's own HR page.
**What it shows.** Today's duty (or **No shift planned**), days present this month, leave left per leave type, leave requests waiting; **My roster** for the next two weeks; **My details** (employee code, designation, department, reporting manager, joining date, terminal PIN, bank account, PAN and UAN, all masked where sensitive); **My licences and certificates**. Sub-tabs lead to My roster, Leave, Attendance, Overtime, Payslips and (for managers) My team.
**What you can do.** **Apply for leave**; **Correct my attendance** (opens the correction request).
**Rules and checks.** Bank account and PAN cannot be changed here; ask HR.

### 3. Apply for leave
**Where:** opened from My HR and My leave; also a home quick action "Apply for leave" · **Route:** `/hr/me/apply-leave` · **Used by:** all staff (`hr.self`)

**Purpose.** Send a leave request to your reporting manager or HR.
**What it shows.** Your balance for the year and the request form.
**What you can do.** Pick **Type of leave**, **From** and **Starting** (full day or second half), the end date and **Ending** (first half or full), a **Reason**, and attach a **Supporting document** (PDF or photo up to 10 MB, for example a medical certificate).
**Rules and checks.** Only active leave types that apply to you (some are for one gender) are offered. A document is needed when the leave type asks for one above a number of days. Holidays and weekly offs are removed from the count except for leave types that count calendar days.

### 4. My leave
**Where:** My HR sub-tab · **Route:** `/hr/me/leave` · **Used by:** all staff (`hr.self`)

**Purpose.** Your balance, requests and the holiday list.
**What it shows.** Balance for the chosen **Year**; **My requests** (leave, dates, days, reason, applied, status); **Holidays** for the year (restricted holidays marked optional).
**What you can do.** **Apply for leave**; **Withdraw** a request.
**Rules and checks.** You can withdraw a pending request, or approved leave that has not started yet; HR can cancel approved leave at any time.

### 5. My attendance
**Where:** My HR sub-tab · **Route:** `/hr/me/attendance` · **Used by:** all staff (`hr.self`)

**Purpose.** See how your days were counted and ask for corrections.
**What it shows.** For the chosen **Month**/**Year**: **Present**, **On leave**, **Absent**, **Late arrivals**, **Missed punches**; the day-by-day list; **My correction requests** with their status. Attendance is worked out every night for the previous two days.
**What you can do.** **Correct a day** — choose the **Day**, **What happened** (**Missed punch** or **On official duty**), the times and a **Reason**, then **Send for approval**. **Withdraw** a waiting request.
**Rules and checks.** A day can be corrected only within the last 45 days.

### 6. My overtime
**Where:** People › Human resources › My overtime · **Route:** `/hr/me/overtime` · **Used by:** all staff (`hr.self`); also a home quick action

**Purpose.** Apply for overtime and follow its approval.
**What it shows.** **My requests** with the overtime asked for, what for, both decisions, and what the attendance reader shows.
**What you can do.** **Apply for overtime** — **Day the overtime starts**, **Start time**, **End time** (an earlier end time means the next morning; the hours are shown), **What the overtime is for** (Procedure, Emergency, Camp, Patient transfer, Staff cover, Shift handover, Festival duty, Other), **Where** (On the premises / Away from the hospital), **Place**, **Reason** (at least 10 characters). **Cancel request** while it is still pending.
**Rules and checks.** Press OT-In and OT-Out on the attendance reader when the overtime starts and ends. Operations approves first, then HR, two different people. A request can be applied for only within the number of days set in Overtime terms.

### 7. My payslips
**Where:** My HR sub-tab · **Route:** `/hr/me/payslips` · **Used by:** all staff (`hr.self`)

**Purpose.** View and print your salary slips.
**What it shows.** Month, salary, gross, deductions and net pay of approved months.
**What you can do.** Open a payslip to view or print it.
**Rules and checks.** A month appears only after payroll for it is approved.

### 8. My roster
**Where:** People › Human resources › My roster · **Route:** `/hr/me/roster` · **Used by:** all staff (`hr.self`)

**Purpose.** See your published duties and ask for a swap or change.
**What it shows.** Duties in the chosen month (day, duty, time) and **Swap and change requests**, including those colleagues sent you.
**What you can do.** **Ask to swap** — choose a colleague's duty in your department and give a reason. **Ask for a change** — ask HR to move one of your duties to another shift or a week off. A colleague can accept or **Decline**; you can **Cancel request** while the colleague has not answered.
**Rules and checks.** Only published rosters are shown. A reason of at least 10 characters is required; your colleague and HR see it. Once a request waits for HR, only HR can reject it.

### 9. My team
**Where:** My HR sub-tab, shown to reporting managers · **Route:** `/hr/me/team` · **Used by:** anyone with direct reports (`hr.self`)

**Purpose.** Decide leave and attendance corrections of the people who report to you.
**What it shows.** **Leave requests** and **Attendance corrections** of your reportees, filtered by **Waiting for my decision**, **Approved**, **Rejected**, **Withdrawn**.
**What you can do.** **Approve** or reject (with a reason) each request.
**Rules and checks.** If nobody reports to you the page says so; HR sets reporting managers on the employee record. You cannot decide your own request.

### 10. Employees
**Where:** People › Human resources › Employees · **Route:** `/hr/employees` (also `/hr/employees/new`, `/hr/employees/$employeeId`, `/hr/employees/$employeeId/edit`) · **Used by:** HR manager (`hr.employees.read` to view, `hr.employees.manage` to change)

**Purpose.** The staff master: who is on the rolls, their job, pay and statutory details.
**What it shows.** A list with **Code**, **Name**, **Department**, **Employment**, **Joined**, **Mobile** (masked), **Sign-in**, **Status**; filters for department, designation, employment type (Permanent, Contract, Consultant, Intern, Trainee), status, and **Include separated**. An employee's page has tabs **Details**, **Pay and statutory**, **Credentials**, **Leave**, **Attendance** (attendance managers), **Salary** and **Payslips** (payroll viewers).
**What you can do.**
- **Add employee** — personal details, address and emergency contact, job (department, designation, employment type, joining and confirmation dates, usual shift, fixed weekly off, terminal PIN, **Exempt from attendance**), **Sign-in and doctor link**, and pay and statutory details (PAN, UAN, PF member number, ESI number, disability certificate). The employee code is issued on saving.
- **Edit** — change the record.
- **Change payment details** (More actions) — new bank, account number (typed twice), IFSC and a reason; it is **asked for approval**.
- **Separate employee** (More actions) — last working day (today or earlier), reason (Resignation, Termination, Retirement, End of contract, Death, Absconding, Other) and note.
- On the Credentials tab add and edit licences; on Leave, **Adjust balance** and **Encash leave**; on Salary, **Revise salary** (annual CTC, pay heads, PF/ESI/professional tax, pay basis); on Attendance, **Correct a day**.
**Rules and checks.** Bank account, IFSC and PAN are stored encrypted and shown masked. A change of payment mode or bank account, turning on attendance exemption for an existing employee, a salary revision and a leave balance credit each wait for a second approver. Nobody edits, separates or links their own record, or changes their own pay. A separated record is kept for statutory retention and cannot be edited. A last working day still to come is refused ("Record the separation on or after that day."); until then, HR sets the employee's status to **Serving notice** under **Edit**. Separation cancels pending leave, removes shifts after the last working day and asks administrators to disable the sign-in; the final salary is paid in the month's payroll. If another current employee is already paid into the same account, you must tick that you checked it is a genuine joint account.

### 11. Duty roster
**Where:** People › Human resources › Duty roster · **Route:** `/hr/roster` · **Used by:** HR manager (`hr.roster.manage`, or `hr.attendance.manage` to view)

**Purpose.** Plan a month of duties for every department, staff and doctors alike.
**What it shows.** A month board (staff by day) filtered by **Department**, **Staff category** and name, showing **Days shown** **1 to 15** or **16** to the month's end (the half with today first), or the **Whole month**, which scrolls sideways; changes not yet saved stay while you switch; shift chips; days **Below coverage minimum**; locked days shaded; doctors marked because a published roster decides their OPD slots. A **Roster periods** panel lists the periods of the month.
**What you can do.**
- Choose a shift (or **Week off**) and click days to assign it; Shift+click adds a second duty on one day.
- **Check conflicts**, **Undo changes**, **Copy a week** (from one week into another), **Save roster**.
- In the periods panel: **New roster period** (department or whole facility, up to 62 days), **Apply rotation** (fill a draft from a rotation pattern for chosen staff), **Review and publish**, **History** (every revision, who and why), **Lock roster**.
**Rules and checks.** Clashes (overlapping duties, a shift and a week off on one day, duplicates, rostering outside employment) always block saving. Rest hours, daily and weekly hours, nights in a row and duty on approved leave follow **Roster rules and coverage** as warnings or blocks; warnings need a go-ahead (**Save anyway**). A shift on a day the employee's medical or nursing council registration has lapsed saves only with a reason of at least 10 characters, which is audited. Publishing is refused while a block stands, and needs a reason that acknowledges every warning and every coverage gap. A published period can still be changed, but each change needs a reason, is kept as a revision and the staff are told. A locked period is read-only, not even by a swap.

### 12. Shifts
**Where:** People › Human resources › Shifts · **Route:** `/hr/shifts` · **Used by:** HR manager (`hr.roster.manage` to change; roster, attendance or employee viewers can read)

**Purpose.** Define the shift timings used by the roster and by attendance (late, early exit, overtime).
**What it shows.** **Shift**, **Name**, **Timing**, **Duration**, **Grace**, **Half / full day**, **Night**, **OPD**, **Status**.
**What you can do.** **Add shift** or edit: code, name, start and end, break minutes, grace for late, half-day and full-day minutes, overtime after (minutes extra), **Night shift (ends the next day)**, **Doctors see outpatients on this shift**, **In use**, and a colour for the roster.
**Rules and checks.** Where a doctor is on a published roster, OPD slots open only within shifts that allow OPD. A change to a shift does not look again at bookings already made.

### 13. Roster swap requests
**Where:** People › Human resources › Roster swap requests · **Route:** `/hr/roster-swaps` · **Used by:** HR manager (`hr.roster.manage`)

**Purpose.** Decide swaps colleagues have agreed and changes staff asked for.
**What it shows.** Requests with reason, when asked and status, filterable by status.
**What you can do.** **Approve** or **Reject** (with a reason; both people are told and the roster stays as it is).
**Rules and checks.** The two people involved cannot approve their own request. Approval applies the swap to the published roster as a revision and re-checks the rules. A request whose duties changed since it was asked is refused and must be asked afresh. Waiting requests are also in **Approvals**.

### 14. Roster rules and coverage
**Where:** People › Human resources › Roster rules and coverage · **Route:** `/hr/roster-setup` · **Used by:** HR manager (`hr.roster.manage`)

**Purpose.** Set what a roster is checked against before it is published, and the patterns that fill a draft.
**What it shows.** Three sections: **Rules** (rows for everyone and per staff category), **Coverage minimums**, **Rotation patterns**.
**What you can do.** **Rules** — change the fewest hours of rest, most hours a day, most hours a week (Monday to Sunday), most night shifts in a row, and how strict (warn or block) each is, plus duty on approved leave and on lapsed registration; **Use the rules for everyone instead** removes a category's own rules. **Add minimum** — the fewest staff of a category a department needs on a shift every day (for example ICU nights: 2 nurses). **Add rotation** — a repeating sequence of shift codes, `OFF` for a week off, at most 56 steps.
**Rules and checks.** Until set, defaults apply: 8 hours of rest, 8 hours a day, 48 hours a week (Tamil Nadu Shops and Establishments Act, as warnings), 4 nights in a row. Overlaps and duplicates are always errors. Days below a minimum show on the month board, and publishing them needs a reason.

### 15. Attendance: Today
**Where:** People › Human resources › Attendance › Today tab · **Route:** `/hr/attendance/today` · **Used by:** HR manager (`hr.attendance.manage`)

**Purpose.** A live board of who is in, late or absent.
**What it shows.** Employee, shift, status, since, last punch, with statuses **Late, not in**, **Absent**, **In**, **Expected**, **Left**, **On leave**, **On duty outside**, **No shift**, **Off**; search, department and status filters.
**What you can do.** Click a status card to show only those. If a terminal has not been heard from, a banner offers **Check the terminals**.
**Rules and checks.** Punches from an unreachable terminal are not on the board until it is reached.

### 16. Attendance: Daily sheet
**Where:** Attendance › Daily sheet tab · **Route:** `/hr/attendance` · **Used by:** HR manager (`hr.attendance.manage`)

**Purpose.** The computed attendance of one date.
**What it shows.** Counts and a table of each employee's day with status (**Present**, **Absent**, **Half day**, **On leave**, **Holiday**, **Week off**, **On duty**) and flags such as **Late**, **Left early**, **Missed punch**, **Overtime**, **Worked on off day**, **No shift planned**, **Corrected**. Filter by **Date**, **Department**, **Status**.
**What you can do.** **Correct attendance** (on an employee's day); recompute from punches.
**Rules and checks.** Computed from terminal punches, roster, leave and holidays; last night's run covers the previous two days.

### 17. Attendance: Month summary
**Where:** Attendance › Month summary tab · **Route:** `/hr/attendance/summary` · **Used by:** HR manager (`hr.attendance.manage`)

**Purpose.** Check the month before payroll.
**What it shows.** Per employee: **Present** (with the days recorded under it), **Leave** (paid, with unpaid under it), **Absent** (with days off under it), **Late**, **Overtime** (with the **OT-In to OT-Out** time under it), **Short hours**, **Shifts worked** (with the **Night duties** under it), **Missed punches**; filter by month, year, department and **Only people who need attention**.
**What you can do.** Recompute the month; **Download CSV**.
**Rules and checks.** Absences and missed punches become loss of pay unless corrected.

### 18. Attendance: Corrections
**Where:** Attendance › Corrections tab · **Route:** `/hr/attendance/regularisations` · **Used by:** HR manager (`hr.attendance.manage`)

**Purpose.** Decide missed-punch and official-duty corrections.
**What it shows.** Employee, day, correction kind (with the times asked for under it), reason, asked on, status (**Waiting for approval**, **Approved**, **Rejected**, **Withdrawn**).
**What you can do.** **Approve** or reject; **Correct for an employee** (raise one on their behalf).
**Rules and checks.** Approving recomputes the day immediately. Nobody decides a correction of their own attendance.

### 19. Attendance: Punches
**Where:** Attendance › Punches tab · **Route:** `/hr/attendance/punches` · **Used by:** HR manager (`hr.attendance.manage`; assigning PINs needs `hr.employees.manage`)

**Purpose.** The raw in/out records from the terminals.
**What it shows.** **Punches by day** (time, employee, PIN, in/out, source terminal) and **Unknown PINs** (punches, first and last seen).
**What you can do.** **Assign to employee** a PIN that matches no one.
**Rules and checks.** First punch of the day is the in-time, last is the out-time. Punches from an unknown PIN are kept and counted once the PIN is assigned (usually an enrolment typo).

### 20. Overtime
**Where:** People › Human resources › Overtime · **Route:** `/hr/overtime` · **Used by:** an Operations manager (`hr.overtime.operations`), HR manager (`hr.overtime.approve`), attendance managers (`hr.attendance.manage`)

**Purpose.** Approve overtime in two steps.
**What it shows.** Tabs **Operations approval**, **HR approval**, **All requests** (filter by status, from date, department, employee). Each request shows the overtime asked for, what for, what the reader shows, and both decisions.
**What you can do.** **Approve** (optional note) or **Reject** (reason shown to the employee) at your step; **Raise on behalf** for an employee.
**Rules and checks.** Two different approvers, neither the requester nor the employee, even for an administrator who holds both permissions. Approval says the overtime may be paid; the attendance reader shows whether it was worked.

### 21. Overtime reconciliation
**Where:** Overtime › Reconciliation tab · **Route:** `/hr/overtime/reconciliation` · **Used by:** HR manager (`hr.attendance.manage`)

**Purpose.** Compare, day by day, what the reader shows with what was approved.
**What it shows.** Totals (**Shown by the reader**, **Approved**, **Waiting for approval**, **To be paid**, **Days to look at**) and per employee **Reader**, **Approved**, **Pending**, **Payable**. Exceptions are **Unapproved** (not paid), **No evidence**, **Short of approved**, **Pending**, **OT-In not closed**.
**What you can do.** Choose month and year; **Download CSV**; fix an unclosed OT-In through a missed-punch correction.
**Rules and checks.** Payroll pays the smaller of the two, in whole blocks.

### 22. Leave requests
**Where:** People › Human resources › Leave · **Route:** `/hr/leave` · **Used by:** HR manager (`hr.leave.approve`)

**Purpose.** Decide staff leave.
**What it shows.** Employee, leave, dates, days, reason, applied, status; filters **Waiting for approval**, **Approved**, **Rejected**, **Cancelled**, employee, and dates. Links to the document attached.
**What you can do.** Approve or reject; **Apply for an employee**; **Cancel** approved leave (reason shown to the employee); download the supporting document.
**Rules and checks.** The balance is checked again when you approve; nobody approves their own request or cancels their own leave as HR (it is withdrawn under My HR). HR acts only for employees of the facility they are working in.

### 23. Leave balances
**Where:** Leave › Balances tab · **Route:** `/hr/leave/balances` · **Used by:** HR manager (`hr.leave.approve`, `hr.employees.read`)

**Purpose.** Yearly quota, carry-forward, adjustments and leave taken.
**What it shows.** Choose an employee to see **Carried over**, **Credited**, **Adjusted**, **Taken**, **Waiting**, **Available** per leave type.
**What you can do.** **Credit leave** for the year (every current employee gets the yearly quota, pro-rated for joiners, plus carry-forward); **Adjust balance** (days to add or remove, with a reason).
**Rules and checks.** A manual credit waits for a second approver; a debit is made at once. Nobody adjusts their own balance.

### 24. Holidays
**Where:** Leave › Holidays tab · **Route:** `/hr/leave/holidays` · **Used by:** HR manager (`hr.attendance.manage`, `hr.leave.approve`; staff can see the list under My leave)

**Purpose.** The hospital's closed days.
**What it shows.** Date, day, holiday, kind (**National holiday**, **Festival holiday**, **Restricted (optional, a working day)**) per year.
**What you can do.** **Add holiday**; remove one (attendance managers).
**Rules and checks.** Restricted holidays are optional and count as working days.

### 25. Leave types
**Where:** Leave › Leave types tab · **Route:** `/hr/leave/types` · **Used by:** HR manager (`hr.employees.manage` to change)

**Purpose.** The quota and rules for each kind of leave.
**What it shows.** Per year days, carry-forward limit, rules (half days, calendar days), maximum per request, document-needed-above days, status.
**What you can do.** **Add leave type** or edit: code, name, keeps a yearly balance, days per year, carry-forward, most days in a request, document needed above (days), only for (gender), paid or unpaid (unpaid is loss of pay), half days, counts holidays and weekly offs, encashment (in service, at most days a year, days kept), in use.
**Rules and checks.** Changes apply to new requests and the next yearly credit.

### 26. Payroll
**Where:** People › Human resources › Payroll › Payroll runs tab · **Route:** `/hr/payroll` and `/hr/payroll/runs/$runId` · **Used by:** HR manager (`hr.payroll.process` to prepare, `hr.payroll.approve` to approve)

**Purpose.** One payroll a month, from inputs to bank file.
**What it shows.** Runs of the year with **Month**, **Status**, **Employees**, **Gross**, **Deductions**, **Net pay**, **Paid on**, and the number of payslips with errors. A run's page shows a step bar (**Collect inputs › Processed › Approved › Paid › Locked**), totals, **Payroll inputs** and the **Payslips** list (search, **Only payslips with errors**).
**What you can do.**
- **New payroll** — choose month and notes.
- On a run: **Add input** (one-off earning or deduction, loss-of-pay days override, TDS override, pay below minimum wage exception; or **Import CSV** with lines `employeeCode,componentCode,amount,description`), **Process payroll** / **Process again**, **Delete** (before approval), **Approve**, **Reopen**, **Mark as paid** (paid on date, bank reference; each employee gets a "salary credited" notification), **Bank transfer file**, **Lock payroll**, **Overtime reconciliation**.
**Rules and checks.** Whoever made the month (processed it, or entered or removed an input of it) cannot approve it. **Approve** is disabled while any payslip has errors. An earning, override or earnings import, a deduction taken off and a salary revision each wait for a second approver; a deduction added is made at once. Payslips below the state minimum wage are held. The bank file holds full account numbers, the download is audited, and it pays the accounts fixed at approval. Locking closes the month and its attendance for good.

### 27. Pay heads
**Where:** Payroll › Pay heads tab · **Route:** `/hr/payroll/components` · **Used by:** HR manager (`hr.payroll.process`)

**Purpose.** The earnings and deductions used in salary structures and monthly inputs.
**What it shows.** Pay head, kind, default, taxable, in PF wages, order, status; statutory heads are marked as calculated by the payroll engine.
**What you can do.** **Add pay head** (code, order and name on the payslip, kind, **Worked out as** fixed or percent of basic, counts in PF wages, taxable income, in use).
**Rules and checks.** PF, ESI, professional tax and TDS are worked out by payroll.

### 28. Professional tax
**Where:** Payroll › Professional tax tab · **Route:** `/hr/payroll/professional-tax` · **Used by:** HR manager (`hr.payroll.approve` to change)

**Purpose.** State slab tables for professional tax.
**What it shows.** Each state with its income bands and tax.
**What you can do.** **Add state**, **Edit slabs** (state, collected every month or half-yearly, income bands, optional February tax).
**Rules and checks.** Each band runs up to one rupee below the next; the last has no upper limit. Verify with the local body before go-live and whenever rates change.

### 29. PF and ESI rates
**Where:** Payroll › PF and ESI rates tab · **Route:** `/hr/payroll/statutory-rates` · **Used by:** HR manager (`hr.payroll.approve` to change)

**Purpose.** Rates and wage ceilings of PF, ESI, EPS and EDLI.
**What it shows.** Rate sets by effective date (PF ceiling, PF employee/employer, ESI ceiling and rates, EPS/EDLI ceiling, EPS rate); the first row is today's.
**What you can do.** **Add a notified change**, edit a set.
**Rules and checks.** A change applies from the first of a month; payroll uses the set in force for each month.

### 30. Minimum wages
**Where:** Payroll › Minimum wages tab · **Route:** `/hr/payroll/minimum-wages` · **Used by:** HR manager (`hr.payroll.approve` to change)

**Purpose.** State minimum wages by staff category.
**What it shows.** State, staff category, effective month and minimum monthly wage.
**What you can do.** **Set a minimum wage** (state, staff category, applies from, amount; 0 means none from then on).
**Rules and checks.** Until set, payslips cannot be compared and are held. Lowering or clearing a wage, or changing one for a month whose payroll is not yet approved, waits for a second approver.

### 31. Overtime terms
**Where:** Payroll › Overtime terms tab · **Route:** `/hr/payroll/overtime-policy` · **Used by:** HR manager (`hr.payroll.approve` to change)

**Purpose.** How overtime is paid.
**What it shows.** **In force today**, the **Defaults**, and **Versions**: standard hours of a month, rate multiple of the hourly wage, block in minutes, apply-within days.
**What you can do.** **Add version** (applies from the first of a month).
**Rules and checks.** Versions are added, never edited; overtime already paid keeps its terms. Terms below the statutory minimum cannot be saved.

### 32. Credentials and licences
**Where:** People › Human resources › Credentials and licences · **Route:** `/hr/credentials` · **Used by:** HR manager (`hr.credentials.manage`, `hr.employees.read`)

**Purpose.** Track council registrations and life-support certificates.
**What it shows.** Employee, credential (medical council registration, nursing council registration, BLS, ACLS, other), number, valid until, status, soonest expiry first; filters for search, **Expiring** (7, 30, 60, 90 days or all), type and department.
**What you can do.** Edit a credential, for example after renewal (changing the expiry restarts the reminders). New credentials are added on the employee's record.
**Rules and checks.** Reminders at 30 and 7 days and on expiry. A lapsed medical or nursing council registration stops the person being rostered without a reason, and blocks prescribing. A renewal after a gap must be added as a new credential, not by editing the old one.

### 33. Designations
**Where:** People › Human resources › Designations · **Route:** `/hr/designations` · **Used by:** HR manager (`hr.employees.read`; `hr.employees.manage` to change)

**Purpose.** Posts used on employee records, payslips and NABH staffing returns.
**What it shows.** Code, designation, staff category (Medical, Nursing, Paramedical, Administrative, Support), grade, status.
**What you can do.** **Add designation** or edit.
**Rules and checks.** The staff category drives which roster rules apply.

### 34. Attendance terminals
**Where:** People › Human resources › Attendance terminals · **Route:** `/hr/devices` and `/hr/devices/$deviceId` · **Used by:** HR manager (`hr.attendance.manage`)

**Purpose.** Register and monitor fingerprint and face terminals.
**What it shows.** Terminal, serial number, model, connection, last contact, allowed address; a **Connecting a terminal** guide for IT (ADMS push address, JSON punch upload and its headers). A terminal's page shows its status, firmware, punches held, enrolled people, fingerprints and faces, and **People enrolled on the terminal** with who is not linked, who has left and **Staff who cannot punch here**.
**What you can do.** **Register terminal** (serial, name, place, model, department, how punches reach HC360, IP address and port for ones HC360 reads, polling minutes); **Read now**; **Set the terminal's clock** (to the hospital's time); **People and memory**; **Punch on the training terminal**; **Issue a new key**; **Assign to employee**; **Read again**.
**Rules and checks.** Only attendance records are taken; fingerprints never leave the terminal. A terminal's key is shown once and kept as a fingerprint; punches are accepted only from its allowed address. Setting the clock does not change punches already made and is audited.

## Analytics

### 35. Executive dashboard
**Where:** Insights › Analytics › Executive dashboard · **Route:** `/analytics` · **Used by:** MIS analyst, Accountant, MRD officer, Quality manager (`analytics.mis.read`, `analytics.finance.read`, `analytics.clinical.read`); also a home widget "Hospital at a glance"

**Purpose.** The hospital's headline figures for a period.
**What it shows.** KPI tiles compared with the previous period, a **Daily trend** chart of the chosen figure, **Reports for this period** and **Dashboards**. The figures depend on the reader's role; someone without any gets **No headline figures for your role**.
**What you can do.** Choose a period (default this month to date); refresh; click a figure to open the report behind it; go to **Dashboards**, **KPI definitions** or **MIS reports**.
**Rules and checks.** Pharmacy-only readers are not given the headline figures.
**Outside the hospital.** Where IT has published it, the people given it by name (`analytics.executive.remote`) open it on their own phone or computer, at an address of its own. Those given its reports (`analytics.executive.reports`) see the same figures with their targets and daily trends, the reports they may open here with the same filters, except those that list patients, and the monthly report. Those given the monthly report (`analytics.executive.monthly`) see that alone: out-patients, in-patients, discharges and length of stay of a month against the month before, by facility and department. They pass Cloudflare's sign-in (or are on the hospital's Tailscale network), then sign in with their HC360 user name, password and authenticator code. It shows nothing else of HC360 and ends after 15 minutes without use. Signed-in devices, under My account and security, lists it as *Executive dashboard (over the internet)*.

### 36. MIS reports
**Where:** Insights › Analytics › MIS reports · **Route:** `/analytics/reports` and `/analytics/reports/$reportId` · **Used by:** any analytics reader (`analytics.mis.read`, `.finance.read`, `.clinical.read`, `.pharmacy.read`, `.pharmacy.patients.read`, `.consumables.read`); also a home quick action

**Purpose.** The report catalogue: census, occupancy, turnaround, revenue, collections, GST, payroll cost, claims, pharmacy purchase, sales, stock and more.
**What it shows.** Reports grouped by area (Out-patient, In-patient and beds, Revenue and collections, Laboratory and radiology, Pharmacy and stores, OT dialysis and blood bank, Quality and safety, Patient experience, People, Tax payroll and claims, and the pharmacy groups), with search. A report page shows its inputs (period presets Today to Last financial year, or **Custom dates**, plus facility, department and similar), the result as table or chart, and **How it is calculated**.
**What you can do.** **Export** to Excel, CSV or PDF; **E-mail regularly** (creates a schedule); **Add to dashboard**; **Reset inputs**; shortcuts to **Dashboards**, **Scheduled e-mails**, **BI extracts**.
**Rules and checks.** You see only reports your permissions cover. Dates are hospital days in IST; cancelled and deleted records are left out. Reports that list patients (marked **Patient list**) need the clinical reader permission, cannot be scheduled or put on a dashboard, and every view and export is audited per patient. A consolidated all-facilities view is only for users with no facility restriction.

### 37. KPI definitions
**Where:** Insights › Analytics › KPI definitions · **Route:** `/analytics/kpis` · **Used by:** any analytics reader

**Purpose.** A glossary of how each figure is calculated.
**What it shows.** **Executive dashboard KPIs** (KPI, how calculated, figures from, detail in) and **MIS reports** definitions, with search.
**What you can do.** Search; follow the link to a report.
**Rules and checks.** Reports you cannot open are marked.

### 38. KPI targets
**Where:** Insights › Analytics › KPI targets · **Route:** `/analytics/kpi-targets` · **Used by:** hospital administrators (`analytics.kpi_targets.manage`)

**Purpose.** Set a target and thresholds for each KPI of the facility.
**What it shows.** KPI, **Target**, **Amber at**, **Red at**, who is **Told**, and **This month so far** with its status.
**What you can do.** Set or change a target; remove it. Choose the role to tell when the KPI turns amber or red.
**Rules and checks.** Thresholds must lie on the bad side of the target and red beyond amber. The dashboard shows each figure against its target.

### 39. Dashboards
**Where:** Insights › Analytics › Dashboards · **Route:** `/analytics/dashboards` and `/analytics/dashboards/$dashboardId` · **Used by:** any analytics reader to view; MIS analyst (`analytics.dashboards.manage`) to create and change

**Purpose.** Saved boards of favourite reports side by side.
**What it shows.** Dashboards (templates, yours, and those shared with you); a board shows its tiles with a period for every tile and saved periods.
**What you can do.** **New dashboard** (name, description, **Share with colleagues**), **Create and add tiles**; on a board **Add tiles**, arrange and size them, **Save dashboard**, **Make a copy**, refresh; delete a dashboard.
**Rules and checks.** Colleagues can view a shared board; only the owner changes it. If someone else saved first you must reload. Patient-level reports cannot be tiles.

### 40. Scheduled e-mails
**Where:** Insights › Analytics › Scheduled e-mails · **Route:** `/analytics/schedules` · **Used by:** MIS analyst, hospital administrators (`analytics.schedules.manage`)

**Purpose.** E-mail reports automatically as Excel, CSV or PDF.
**What it shows.** Counts (active schedules, last e-mail, failed in the last 7 days) and each schedule with when, recipients, last sent, owner, status.
**What you can do.** **New schedule** (name, report, report inputs, **How often** daily, weekly or monthly, day and time in IST, file type, **Send to** up to a limit of addresses); **Send now**; **Delivery history**; delete.
**Rules and checks.** The report runs with the schedule owner's access. Only addresses of the hospital may be added. Patient-level reports cannot be scheduled.

### 41. BI extracts
**Where:** Insights › Analytics › BI extracts · **Route:** `/analytics/extracts` · **Used by:** MIS analyst, hospital administrators (`analytics.schedules.manage`)

**Purpose.** Write reports as CSV files to a shared folder for Power BI and similar tools.
**What it shows.** Counts (active, **Late**, **Not refreshing**, last refresh), the **Extract folder** path IT shares read-only with the BI tool, and each extract with file, refreshed, data as of, owner, status.
**What you can do.** **New extract**; **Refresh now**; **Refresh history**; copy the folder or file path; delete.
**Rules and checks.** If HC360 cannot write the folder, extracts do not refresh until that is fixed. Extracts cover this financial year by default. A refresh log file lists every extract's freshness.

## Approvals

### 42. Approvals
**Where:** Administration › Approvals · **Route:** `/approvals` and `/approvals/$approvalId` · **Used by:** anyone who may ask for or decide a change of any kind (the list of permissions is in the app; for example `billing.refunds.approve`, `masters.prices.approve`, `admin.grants.approve`, `hr.payroll.approve`, `hr.leave.approve`, `hr.roster.manage`, `privacy.breaches.approve`, `patients.merge`)

**Purpose.** The maker-checker inbox: a change one person asked for and another approves.
**What it shows.** Tabs **To decide** and **Asked by me**, with **Change**, **Reason**, **Asked**, **Status** (**Waiting for approval**, **Approved**, **Rejected**, **Withdrawn**, **Approved, not made**). A request page shows the title, details of what changes, the reason, who asked and when, when it expires, who decided with their note, and **Made** (for example the credit note number).
**What you can do.** **Approve** (optional note), **Reject** (reason required), **Withdraw** (the person who asked); **Open ...** to jump to the record (the bill, patient, admission, user, role, service, setting and so on) when you may see it.
**Rules and checks.** You never decide your own request. The request is made only when approved; if the record changed meanwhile it is **Approved, not made** and nothing changes. A change to a restricted patient's record or bill can be approved only by someone who may open that record: anyone else is refused, and the request keeps waiting. Kinds that arrive here, by area:
- **Billing and insurance:** credit and debit notes, refunds, money not received, write-offs, charges cancelled, discount limits, packages and tariff plans, a stay billed to another payer or package, a cashier's shift closed short, insurance write-offs and pre-authorised amounts.
- **Masters and prices:** a service's price, a doctor's consultation fee or registration and signature, doctor fee-sharing rules.
- **Patients and clinical:** patient merges, identity changes, deceased status, VIP restriction lifted, sensitive category removed, late back-entry of paper records, a visit cancelled after the doctor started it; allergy removed, DNR taken off, drug-safety limits loosened; emergency and in-patient absconding or death closures; lab report corrections and failed-QC overrides; death certificates.
- **Pharmacy, stores and purchase:** invoice cancellations and returns, ward returns not restocked, goods receipts into stock or above the purchase order, purchase returns, recalled or cold-chain batches released, transfers received short, supplier payable adjustments.
- **Not here:** purchase orders and requisitions are approved on the order or the requisition itself (Purchase orders or Requisitions, status **Awaiting approval**). A purchase approver sees at the top of **To decide** how many wait, with buttons that open them.
- **HR:** salary bank account or payment mode, salary structure, payroll earnings and overrides, imported inputs, deductions taken off, minimum wage, leave credit and encashment, attendance exemption, roster swaps.
- **Access and administration:** access given to a user, permissions added to a role and a role turned back on, when the person giving them may not approve grants or gives them to themselves; temporary passwords for an account with no mobile number or e-mail address, two-step verification resets, practitioner links, another administration desktop, a setting loosened, audit trail retention and purge.
- **Privacy, quality and others:** a breach closed or patients taken off its notification list, a data protection impact assessment, sentinel events closed, bulk campaigns scheduled, SMART on FHIR clients, analyser devices, canteen, ambulance, blood bank and dialysis items.

## Administration

### 43. Users
**Where:** Administration › Administration › Users · **Route:** `/admin/users` · **Used by:** Hospital admin (`admin.users.read`, `admin.users.manage`)

**Purpose.** Staff accounts, their roles and sign-in security.
**What it shows.** Name, roles, **Two-step**, last sign-in, status (including **Locked** and **Deactivated**); filters for search, role and status.
**What you can do.** **Add user** (user name, full name, e-mail, mobile, roles, **Works in** facilities or all facilities, **Linked doctor / practitioner**, a reason, **Account is active**); edit; **Reset password**; **Reset two-step verification**; **Sign out everywhere**; **Sign out everyone** (super administrator, `admin.system.manage`; ends every staff and patient portal session).
**Rules and checks.** A new user, and roles and facilities you add, are given when you save: a hospital admin or super admin needs nobody's approval, and the reason goes to the audit trail. What someone asked for before shows as **Waiting for approval**, already filled in: save to give it. These still wait for another administrator who may approve grants (see Approvals): access you give yourself, another user's e-mail or mobile number, a link to a doctor on an existing account, a two-step reset, and a password reset for an account with no mobile number or e-mail address. A temporary password is sent to the user's own mobile and e-mail and shown to nobody; on a training or test server it is shown once. The user must change it at next sign-in.

### 44. Roles and permissions
**Where:** Administration › Administration › Roles and permissions · **Route:** `/admin/roles` · **Used by:** Hospital admin and super admin (`admin.users.read` to view, `admin.roles.manage` to change)

**Purpose.** Define what each role may do.
**What it shows.** Role, **Built-in** marker, description, number of permissions, users, **In use** switch. A role's panel lists its permissions in groups with a filter.
**What you can do.** **New role** (name, description, permissions, reason); edit permissions; turn a role on or off (**Role turned off** removes what it gives from everyone who holds it); delete a role.
**Rules and checks.** Give users roles, not individual permissions. Added permissions, and turning a role back on, need nobody's approval when a hospital admin or super admin saves them, except on a role you hold yourself, which waits for another administrator. You can give only the administration permissions you hold. Changes apply within two minutes. A role with every permission cannot be edited. Users who have only a deleted role lose access.

### 45. Devices
**Where:** Administration › Administration › Devices · **Route:** `/admin/devices` · **Used by:** Hospital admin (`admin.devices.manage`)

**Purpose.** Enrol and revoke the computers, tablets, kiosks, TV screens and lab PCs running HC360 Desktop or the lab agent.
**What it shows.** Device, WiFi, last seen, address, app version, enrolled, status.
**What you can do.** **Enrol a device** (device type, note, code valid for) — creates an enrolment code shown with **Show the code**; edit name, department, location; **Revoke** a lost, stolen or replaced device.
**Rules and checks.** A revoked device must be enrolled again with a new code. Another administration desktop waits for a second approver.

### 46. System health
**Where:** Administration › Administration › System health · **Route:** `/admin/system` · **Used by:** Hospital admin (`admin.system.read`); removing a server needs Super admin (`admin.system.manage`); also a home widget

**Purpose.** The state of the server, database, storage and links.
**What it shows.** Database, storage, **Backups** (last success and failure), **Messages waiting to send**, **Critical alerts** (across the page: open alerts, then the last 30 days' alerts with when each was raised and cleared, and its outcome) and **Alert drills**, **Security certificates** (hospital CA and server certificate expiry), **Encryption keys**, **Power** (UPS), server details, network and WiFi signal over time (last 6 hours, 24 hours, 7 days), the integrations summary, and each server when there are several.
**What you can do.** Refresh; download the **Hospital CA certificate**; acknowledge alerts; start and acknowledge an alert drill; rotate the data encryption key and sign-in token key, retire old data keys (needs your password); remove a server; **Open integrations**.
**Rules and checks.** Certificates go amber and then red as expiry nears. The server should stay above 60% signal. The original data key is always kept, because searching by Aadhaar depends on it.

### 47. Simulator records
**Where:** Administration › Administration › Simulator records · **Route:** `/admin/simulator-records` · **Used by:** Hospital admin to view (`admin.system.read`); Super admin to sweep and sign off (`admin.system.manage`)

**Purpose.** Before go-live, find the records the integration simulators made while the database was used for training, so they are corrected.
**What it shows.** Kinds of record found, severity, found, still open, when made, newest references (one under another); **To correct** lists with links.
**What you can do.** **Sweep now**; correct each listed record; **Sign off this sweep** with a description of what was done (10 to 1000 characters).
**Rules and checks.** The records look real. Sign-off is kept in the audit trail and covers the records of that sweep.

### 48. Audit log
**Where:** Administration › Administration › Audit log · **Route:** `/admin/audit` · **Used by:** Hospital admin, Quality manager (`admin.audit.read`)

**Purpose.** Every sign-in, record access and change.
**What it shows.** When, user, action, summary, network address, severity; filters for search, from date, category (Security, Patient access, Data change, Admin, Clinical, Billing, Integration, System) and severity. A row opens its detail, including whether it is sealed in the tamper-evident chain.
**What you can do.** **Verify integrity** (checks the sealed chain); **Export for auditors** (a period's sealed records with hashes and anchors, checkable offline).
**Rules and checks.** Entries cannot be edited or deleted. New entries are sealed within a minute.

### 49. Settings
**Where:** Administration › Administration › Settings · **Route:** `/admin/settings` · **Used by:** Hospital admin (`admin.settings.manage`)

**Purpose.** Hospital-wide configuration (idle lock time, SMS, WhatsApp, e-mail and payment provider keys, and so on).
**What it shows.** Setting, value, what it applies to, changed.
**What you can do.** **Add setting** or edit one (dotted name, value or **Secret**, description); jump to **Features**.
**Rules and checks.** Changes take effect within five minutes. Secrets are stored encrypted and never shown again. A setting that loosens a control or changes where money, patients' data or alerts go **waits for a second administrator** (give a reason).

### 50. Integrations
**Where:** Administration › Administration › Integrations · **Route:** `/admin/integrations` and `/admin/integrations/configure/$name` · **Used by:** Super admin (`admin.integrations.manage`)

**Purpose.** Status and testing of SMS, WhatsApp, e-mail, payments, card/UPI POS, Tally, PACS, lab analysers, labels, ICD lookup and biometric attendance. A tab bar links the screens 50 to 54.
**What it shows.** Counts **Working**, **Need attention**, **Off or not set up**; a row per integration with status, last worked, last problem and failures in 24 hours; **Laboratory analysers** and **Modality worklist** status.
**What you can do.** **Send a test** (mobile, e-mail, DLT template, message, or a sample label depending on the integration); **Settings** (opens its settings page, the values are held in **Settings**); **View log**; **Refresh**. A home quick action **Test an integration** leads here.
**Rules and checks.** Some integrations need no settings and just a test. Set an integration's provider to **Simulator** to practise without sending anything real.

### 51. Integration log
**Where:** Integrations › Integration log tab · **Route:** `/admin/integrations/logs` · **Used by:** Super admin (`admin.integrations.manage`)

**Purpose.** Every message, payment call and analyser message, newest first.
**What it shows.** When, integration, operation, direction, result, time taken, reference; details with provider, correlation id and request and response summaries.
**What you can do.** Filter by search, integration, result and date.
**Rules and checks.** Phone numbers, e-mail addresses and credentials are masked.

### 52. Simulator inbox
**Where:** Integrations › Simulator (training) tab · **Route:** `/admin/integrations/simulator` · **Used by:** Super admin (`admin.integrations.manage`); also a home quick action

**Purpose.** See what the simulators would have sent.
**What it shows.** Two tabs: messages (SMS, WhatsApp, e-mail, Tally, labels) and payments, POS sales and attendance punches.
**What you can do.** Search and filter by channel or kind.
**Rules and checks.** Nothing on this page was really sent, charged, printed or posted. Recipients are stored masked.

### 53. WhatsApp inbox
**Where:** Integrations › WhatsApp inbox tab · **Route:** `/admin/integrations/inbound` · **Used by:** Super admin (`admin.integrations.manage`)

**Purpose.** Messages patients sent to the hospital's WhatsApp number.
**What it shows.** Received, from, WhatsApp name, message, choice (opt-out or opt-in), result; filter **All messages**, **Opt-outs (STOP)**, **Opt-ins (START)**, **Other messages**.
**What you can do.** Read and filter.
**Rules and checks.** A STOP reply stops WhatsApp messages to that number except sign-in codes; START resumes them. Messages appear once the WhatsApp webhook is set up in Meta.

### 54. WhatsApp Web
**Where:** Integrations › WhatsApp Web tab · **Route:** `/admin/integrations/whatsapp-web` · **Used by:** Super admin (`admin.integrations.manage`; changing settings needs `admin.settings.manage`)

**Purpose.** Send WhatsApp through the hospital's own WhatsApp Business app linked as a device.
**What it shows.** **Risks**, **Linked device** with a QR code to scan (Linked devices, Link a device), what to do, details, messages sent today, and **Pace and limits**.
**What you can do.** **Acknowledge the risks** (your name and time are recorded); link by QR; **Relink**; **Log out**; **Send test** to a mobile number; **Open the WhatsApp settings**.
**Rules and checks.** It is unofficial and against WhatsApp's terms; the Meta WhatsApp Cloud API is the supported way. It sends only when it is the chosen WhatsApp provider. Slow, small sending lowers the ban risk but does not remove it.

### 55. Notification templates
**Where:** Administration › Administration › Notification templates · **Route:** `/admin/notification-templates` · **Used by:** CRM executive, Hospital admin (`admin.notifications.manage`)

**Purpose.** The SMS, WhatsApp, e-mail and in-app messages HC360 sends.
**What it shows.** Message, channel, **Document header**, language, used by, status; filters for search and channel. Tabs **Templates** and **Delivery log**.
**What you can do.** **New template** or edit: message key, channel, language, which facility, subject, message with placeholders like `{{name}}`, DLT template id, WhatsApp template name and document header, description, **In use**.
**Rules and checks.** Patients get their language when a version exists, otherwise English. A template not in use falls back to the next version that fits; if none fits the message is not sent on that channel. Sign-in codes always go. On Indian SMS routes the message must match its approved DLT text.

### 56. Notification delivery log
**Where:** Administration › Administration › Notification delivery log · **Route:** `/admin/notification-logs` · **Used by:** CRM executive, Hospital admin (`admin.notifications.manage`)

**Purpose.** Every message sent to patients and staff, newest first.
**What it shows.** When, message, channel, status, sent; filters for message key (for example `lab.report_ready`), channel and status.
**What you can do.** Read and filter, to answer "I never got the message".
**Rules and checks.** Mobile numbers and e-mail addresses are masked.

### 57. AI assistant
**Where:** Administration › Administration › AI assistant · **Route:** `/admin/ai` · **Used by:** Hospital admin (`ai.settings.manage`); the usage list also needs `admin.users.read`

**Purpose.** Control voice and typed commands, dictation and see AI use.
**What it shows.** Tabs **Usage** and **Settings**. Status shows whether AI is on, provider, model and why it is off, and voice in browsers (speech server). Usage lists each AI call: when, person, what for (marked "For a patient" when it was), service, tokens in/out, time taken, result.
**What you can do.** Filter usage by what for, person and date; change AI **Settings** (the form on the Settings tab). A home quick action **AI usage** leads here.
**Rules and checks.** AI is off until you turn it on. What was said or written is never stored: only who, when, what for, tokens and time. Everyday commands answered by built-in rules are not AI calls. HC360 Desktop always dictates with offline Windows speech.

### 58. Backups
**Where:** Administration › Administration › Backups · **Route:** `/admin/backups` · **Used by:** Super admin (`admin.backups.manage`)

**Purpose.** Encrypted copies of the database.
**What it shows.** Started, type, status, size, contents, checked, second copy, off site, and the file or error. Where documents are copied to a personal account's OneDrive, **Documents in OneDrive** shows the account, whether it is connected, how many documents have no copy yet, how much space is left, and what is wrong.
**What you can do.** **Back up now**; **Recovery key** (shown for safekeeping). A system administrator (`admin.system.manage`) also presses **Connect OneDrive**, which gives a code the account's owner types at Microsoft's page, or **Disconnect**.
**Rules and checks.** Each backup holds the database, the encryption key for identifiers and documents, and the stored documents. Keep a copy on a second disk or NAS, one off site, and the recovery key offline with two people. Restoring is done with a PowerShell script from the server, not from this screen.

## Hospital setup

### 59. Facilities and letterhead
**Where:** Administration › Hospital setup › Facilities and letterhead · **Route:** `/setup/facilities` · **Used by:** Hospital admin (`masters.manage`)

**Purpose.** The hospital and its branches, with the name, address, registrations and logo that documents print.
**What it shows.** Facility, code, city, phone, GSTIN, status.
**What you can do.** **Add facility** or edit: name, code, legal name, address, contact, GSTIN, PAN, registration number, NABH number, ABDM facility id (HFR), logo, letterhead line, **In use**; **Preview letterhead**.
**Rules and checks.** The code starts every UHID and bill number and cannot be changed once saved. The state must be one of India's. Staff sign in only to a facility in use, and the one you are signed in to stays in use.

### 60. Departments
**Where:** Hospital setup › Departments · **Route:** `/setup/departments` · **Used by:** Hospital admin (`masters.manage`)

**Purpose.** What patients are registered and queued to, and where charges are booked.
**What it shows.** Department, code, kind, speciality, token, status; filters for search, kind and not-in-use.
**What you can do.** **Add department** or edit: name, code, kind, speciality, head of department, location, phone, token prefix (up to 4 letters, for example GM for GM-012), position in lists, **In use**.
**Rules and checks.** A code is fixed, because billing, the lab and radiology find departments by it. A department is never deleted; switch **In use** off and it takes no new visits.

### 61. Specialities
**Where:** Hospital setup › Specialities · **Route:** `/setup/specialties` · **Used by:** Hospital admin (`masters.manage`)

**Purpose.** The medical specialities of doctors and departments; patients choose one when booking online.
**What it shows.** Speciality, code, status.
**What you can do.** **Add speciality** or edit (name, code, description, **In use**).
**Rules and checks.** One not in use is hidden from new choices.

### 62. Doctors and clinical staff
**Where:** Hospital setup › Doctors and clinical staff · **Route:** `/setup/practitioners` · **Used by:** Hospital admin (`masters.manage`)

**Purpose.** Who can be booked and chosen for visits, their fees, registration and signature.
**What it shows.** Name (with the code and qualification under it), role, department, fee (new / follow-up), booking (online or video), status; filters for search, role, department, speciality, not in use.
**What you can do.** **Add doctor or clinician** or edit: name and role, qualifications, medical council, registration number and HPR ID (checked with the registry), department, speciality, fee for a new visit and follow-up, follow-up window in days, **Patients can book online**, **Offers video consultations**, contact, languages, about, photo, signature, **In use**, and which facilities they consult at.
**Rules and checks.** A changed fee, and a registration or signature change for a linked doctor, wait for a second approver; the fee in force is charged meanwhile. Taking a doctor out of use shows the work still ahead (bookings to move or cancel). The signature prints on prescriptions, reports and discharge summaries.

### 63. Services and prices
**Where:** Hospital setup › Services and prices · **Route:** `/setup/services` · **Used by:** Hospital admin (`masters.manage`)

**Purpose.** Everything the hospital charges for, with base price and GST.
**What it shows.** Service, code, category, base price, GST, status; filters for search, category and not in use.
**What you can do.** **Add service** or edit: name (and local-language name), code, short name, category, department, base price, GST, SAC code, discounts allowed, **The billing counter can change the price**, description, **Needs no swab, needle or instrument counts** (operations), **In use**. Tariff plan prices are set under Tariffs.
**Rules and checks.** A new price or GST rate, counter pricing, discounts, or putting a service in use **waits for someone who may approve prices**, with a reason; the price in force stays until then. Most hospital services are GST exempt (SAC 999312).

### 64. Number formats
**Where:** Hospital setup › Number formats · **Route:** `/setup/numbering` · **Used by:** Hospital admin (`admin.numbering.manage`)

**Purpose.** How UHIDs, bills, receipts and other issued numbers look.
**What it shows.** Area, number, format, next number, restarts, last issued; marked **Fixed format**, **Customised** or **Shared by all facilities**.
**What you can do.** Edit a format with insertable parts in braces, **Start again from 1** (yearly or by period), **Next number**, **Restore default**; the editor shows the next number it will issue.
**Rules and checks.** Set formats before the first numbers are issued: a change applies only to new numbers. A format that restarts must contain its period's date so no number repeats. Some formats are fixed by law. A save is refused while numbers of that kind are being issued.

### 65. Print templates
**Where:** Hospital setup › Print templates · **Route:** `/setup/print-templates` · **Used by:** Hospital admin (`admin.print.manage`)

**Purpose.** How each document prints.
**What it shows.** Documents with area, what they print with and templates in use.
**What you can do.** **New template** or edit: name, applies to, default, top of the page (letterhead or pre-printed stationery), space at top and foot, logo, paper and orientation, margins, text size, header lines, footer, closing note, **Signatories**, copies per print and copy labels, the reprint word, and **Sections that print**; **Preview** and **Preview a reprint**; **Make default**; version **History**.
**Rules and checks.** Every save is a new version; documents printed afterwards follow it, and reprints of bills and receipts keep to the version they were printed with. Copy labels the law names cannot be changed. A reprint never says it is the original.

### 66. Features
**Where:** Hospital setup › Features · **Route:** `/setup/features` · **Used by:** Hospital admin (`admin.settings.manage`)

**Purpose.** Turn parts of HC360 on or off for the whole hospital.
**What it shows.** 41 switches, by section. As shipped, all are on except **ABDM health records**; a hospital that goes live in waves starts with only the first wave's switches on.
- **Patient services:** Front office; Appointments; Health check-ups.
- **Pharmacy and stores:** Stores and purchase; Pharmacy; Equipment and assets.
- **Billing and finance:** Billing; Insurance and TPA; Doctor fees.
- **Clinical:** EMR and e-prescribing; Emergency; Medical records (MRD); Antimicrobial stewardship.
- **Diagnostics:** Laboratory; Radiology; Cardiology; Blood bank.
- **In-patient:** Wards, beds and nursing.
- **Theatre and therapies:** Operation theatre; Dialysis; Physiotherapy; MTP register.
- **Support services:** CSSD; Dietary; Canteen; Linen; Housekeeping; Bio-medical waste; Mortuary; Ambulance.
- **Engagement and quality:** CRM; Feedback; Quality (IRMS).
- **People:** HR, attendance and payroll.
- **Insights:** MIS and BI; AI assistant.
- **Outside the hospital:** Patient portal; Video consultations; ABDM health records; Remote monitoring; FHIR API for other providers.

With each switch: what the feature does, what stops **When it is off**, which switches it needs, and which need it.

**What you can do.** Turn a feature on or off; turning off asks first and says what will stop.
**Rules and checks.**
- A change applies at once; other computers update their menus within a few minutes.
- **Only five switches stop anything yet.** Each of the others says "Not enforced yet: its screens and API keep working while it is off. The change is recorded all the same."
  - **Patient portal**, **Video consultations** and **ABDM health records**: while off, the feature is hidden from the menu, quick actions and widgets, a screen opened anyway explains why, and the server refuses it.
  - **Dialysis** and **Blood bank**: while off, the screens stay in the menu. Instead of their lists they say "Dialysis is turned off" or "The blood bank is turned off", and nothing can be saved on them.
- **Before turning off the blood bank**, end the units being transfused. A running unit holds its patient's discharge, and the ward can end it only while the blood bank is on. A doctor's blood order is still saved and printed, but no blood request is made for it, then or after the blood bank is turned back on.
- **A switch can need others.** It cannot be turned on before them ("Turn on Billing first."), nor can they be turned off while it is on ("Turn off Dietary first."):
  - **Appointments** needs **Front office**, and **Video consultations** needs **Appointments**.
  - **Health check-ups** needs **Front office** and **Billing**.
  - **Pharmacy** needs **Stores and purchase**.
  - **Insurance and TPA**, **Doctor fees** and **Wards, beds and nursing** each need **Billing**. **Dietary** needs **Wards, beds and nursing**.
  - **Emergency** needs **Front office** and **EMR and e-prescribing**. **Antimicrobial stewardship** needs **EMR and e-prescribing**.
- To switch a feature off for one branch only, save the setting for that facility under **Settings**; what a switch needs holds there too. To keep something from some people only, change roles instead.

## Privacy

### 67. Privacy requests
**Where:** Administration › Privacy › Privacy requests (and Log a privacy request) · **Route:** `/privacy/requests`, `/privacy/requests/new`, `/privacy/requests/$requestId` · **Used by:** MRD officer, Quality manager (`privacy.requests.read`, `privacy.requests.manage`); Front office can log only (`privacy.requests.log`); also a home quick action and widget

**Purpose.** Handle patients' requests about their personal data under the DPDP Act: **Access**, **Correction**, **Erasure** and **Grievance**.
**What it shows.** A queue with number, type, patient, reply-by (with the date received), identity check, owner and status, filterable by type, status, request number, and **Showing requests** (all or mine). A request page shows the request, the requester and how it arrived, identity check, owner and status, and panels for the **Data summary**, **Changes asked for** (corrections), **Erasure**, the timeline and the nominee on record.
**What you can do.** **Log a request** (type, channel — front desk, e-mail, letter, phone — who is asking and their relation, details; the requester gets the number by SMS or e-mail); **Start**; **Confirm identity** (how checked, no ID numbers); **Assign** / **Reassign** an owner; **Add note** (never shown to the patient); accept or **Decline** each change asked for (reason shown to the patient); **Print summary**; **Erase selected** (what can go now) and see what must be kept; **Answer the request** with an outcome (Completed, Partly completed, Declined) and a reply.
**Rules and checks.** The reply-by date comes from Privacy settings. Nothing can be erased until identity and authority to act are checked. Medical records and bills are kept as the law requires. Accepting a correction records the decision; the record is edited in the patient's registration details. A request about a restricted (VIP) record opens only for staff allowed to open those records. The grievance officer is alerted when a request is logged.

### 68. Data breaches
**Where:** Administration › Privacy › Data breaches · **Route:** `/privacy/breaches`, `/privacy/breaches/new`, `/privacy/breaches/$breachId`, `/privacy/breaches/$breachId/edit` · **Used by:** Quality manager (`privacy.breaches.manage`); closing is approved by the Data Protection Officer (`privacy.breaches.approve`)

**Purpose.** The register of personal data breaches, with the Board and notice deadlines.
**What it shows.** Number, title, became aware, report to the Board (72-hour clock), CERT-In (6 hours, **Overdue** flag), status, people affected. A breach page shows what happened, impact and response, the notice to people, and the Board's dates and reference, with **Still to fill in** prompts.
**What you can do.** **Record a breach**; **Edit**; **Board told**; **Extension granted**; **Report sent to the Board**; **CERT-In told**; add the people affected; **Send notices** (SMS with a link to the full notice in the patient portal, e-mail where there is an address); **Print report for the Board**; **Close**. The people affected are listed with patient (UHID under the name), contact (mobile ending, and whether there is an e-mail) and notice.
**Rules and checks.** Record what is known now and add later. Each step is blocked until its earlier step or required facts are recorded (the button explains). Closing needs the detailed report recorded with the Board's reference and then **waits for the Data Protection Officer**, not you. Notices cannot be recalled once sent. A closed breach cannot be changed.

### 69. Retention
**Where:** Administration › Privacy › Retention · **Route:** `/privacy/retention` · **Used by:** Hospital admin (`privacy.retention.manage`); the audit-trail section needs `admin.system.manage`

**Purpose.** How long each kind of data is kept and what happens after.
**What it shows.** **How long data is kept** (what; kept for, with what happens after it; why; last clean-up), **Recent clean-ups**, the **Audit trail** period, and **Waiting for review** (out-patient and in-patient charts past retention, and erasure requests with records kept by law: request with how long its records are kept, patient with UHID, review).
**What you can do.** Change a period; **Preview clean-up** (what would be removed); **Run clean-up now**; **Ask to change** the audit-trail period (permanently, or 8 years at least) or **Ask to purge** old audit months.
**Rules and checks.** Periods can be made longer, never shorter than law or policy allows. The clean-up runs every night after 2 am and cannot be undone. Medical records are never deleted automatically: the medical records team reviews them under Medical records. Audit period changes and purges wait for another super administrator, and months are exported first.

### 70. Consent managers
**Where:** Administration › Privacy › Consent managers · **Route:** `/privacy/consent-managers` · **Used by:** Hospital admin (`privacy.consent_managers.manage`)

**Purpose.** Platforms registered with the Data Protection Board through which patients give and withdraw consent.
**What it shows.** Name, code, Board registration, consents in force, status.
**What you can do.** **Register a consent manager** (name, registration number, code, address for withdrawals; on training servers the built-in simulator); **Stop accepting**.
**Rules and checks.** HC360 makes the signing secret and shows it once. Patients see and withdraw each consent in the portal under Your privacy › Consents.

### 71. Significant data fiduciary
**Where:** Administration › Privacy › Significant data fiduciary · **Route:** `/privacy/sdf` · **Used by:** Quality manager (`privacy.sdf.manage`); the DPO approves assessments (`privacy.sdf.approve`)

**Purpose.** The extra duties of a notified Significant Data Fiduciary (DPDP Act s.10).
**What it shows.** Designation and the Data Protection Officer's details, **Data protection impact assessments**, and **Data audits**.
**What you can do.** Record the designation and DPO (name, e-mail, phone, postal address, based in India); **New assessment** (processing activity, whose data, data processed, review by, purpose, risks with likelihood and impact, measures and who is responsible), **Save as draft**, **Send for approval**; **Record the audit** (period, independent auditor, completed on, scope, findings).
**Rules and checks.** One assessment per processing activity, reviewed within twelve months, approved by someone other than whoever sends it. A data audit is due every twelve months by an independent auditor.

### 72. Privacy settings
**Where:** Administration › Privacy › Privacy settings · **Route:** `/privacy/settings` · **Used by:** Hospital admin (`privacy.settings.manage`)

**Purpose.** Whom patients contact about their personal data and how fast they are answered.
**What it shows.** **Grievance officer** details, the **Response period**, and a preview of **What patients see**.
**What you can do.** Edit title, name, e-mail, phone and postal address, and **Answer requests within (days)**.
**Rules and checks.** The period can be at most 90 days (the DPDP Rules 2025 limit); 30 is typical. A new period sets reply-by dates for requests received from then on only. Empty contact details fall back to the hospital's own.

## Printers

### 73. Printers on this computer
**Where:** Administration › Printers › Printers on this computer (HC360 Desktop only) · **Route:** `/workstation/printers` · **Used by:** Hospital admin (`integrations.printers.setup`); others reach it from their user menu to see printers and print a test

**Purpose.** Choose the printer for each kind of print on this computer, and set up the barcode scanner.
**What it shows.** The computer's printers per kind of print (including labels and wristbands) and a **Barcode scanner** section.
**What you can do.** Pick a printer for each kind (or **Not set: ask with the print dialog**); for label and band printers choose the language (ZPL, TSPL or Windows driver), resolution (203 or 300 dpi), label size and, for bands, the UHID format; send a test print; **Undo changes**; set the scanner's COM port, speed, data bits, parity and stop bits and **Try a scan**.
**Rules and checks.** In a browser it shows only "Printers are set up in HC360 Desktop" and every print uses the print dialog. The printers apply to everyone who uses HC360 on this computer. A printer no longer found is flagged and its prints show the dialog until set again. If IT sets the scanner by policy, change it through IT.
**At a terminal** (a vCloudPoint zero client, or a thin client of a Remote Desktop or Citrix server) the screen is **Printers on this terminal**: it names the terminal and the computer that serves it, and the printers chosen apply to that terminal only. A terminal with no printers set shows the print dialog, never another terminal's printers. If another terminal goes by the same name, the screen says HC360 cannot tell them apart, every print there shows the print dialog and the printers cannot be set. There is no scanner setting at a terminal: scanners there work in keyboard mode.

*(SMART on FHIR authorisation page `/smart/authorize`: a consent page shown to an outside app that asks to read records; not a menu screen.)*

## Dashboard tiles and shortcuts

**Quick actions on the home page**
- **Apply for leave** (`hr.self`) — opens Apply for leave: "See your balance and send a request".
- **Apply for overtime** (`hr.self`) — opens My overtime: "Send the day and hours for approval".
- **MIS reports** (any analytics reader) — "Census, occupancy, revenue, TAT… with Excel and PDF export".
- **Test an integration** (`admin.integrations.manage`) — opens Integrations.
- **Simulator inbox** (`admin.integrations.manage`) — training messages and payments that were not really sent.
- **AI usage** (`ai.settings.manage`) — is AI on, and who used it.
- **Log a privacy request** (`privacy.requests.log`) — access, correction, erasure or a grievance about personal data.

**Home dashboard widgets**
- **Pending approvals** (HR; leave, attendance, overtime approvers and all staff) — what is waiting for you, with counts.
- **Hospital at a glance** (MIS, clinical and finance readers) — this month so far compared with the same number of days before; links to the Executive dashboard.
- **System health** (`admin.system.read`) — servers, database and last backup, with a **Details** link.
- **Privacy requests** (`privacy.requests.read`) — past the reply-by date, due in the next 7 days, waiting for an identity check, and (for breach managers) breach reports to the Board overdue.
