# HyFib HealthCare360 — Software Requirements Specification (SRS)

| Item | Value |
|---|---|
| Product | HyFib HealthCare360 (HC360) — Hospital Information & Management System |
| Customer | Nana Hospitals |
| Document revision | **2.9 — no exception for short-dated stock at the pharmacy counter** |
| Status | Baseline for implementation |
| Owner | HyFib Product Engineering |

---

## Revision 2.9 (28 December 2026) — no exception for short-dated stock at the pharmacy counter

The hospital answered on 28 December 2026 that the counter always refuses a batch that expires within 90 days. It changes
PH-01 and PH-02 and adds no requirement of its own.

* **The exception of revision 2.8 is gone (PH-01, PH-02).** A medicine of which the store has only stock that expires within
  90 days is not sold, to a walk-in customer or on a prescription, and a reason does not change that. A sale entered from
  paper after a downtime has already been handed over, so it still needs only the reason, which the server audits. Issues
  to the wards keep their rule.

## Revision 2.8 (24 December 2026) — short-dated stock at the pharmacy counter

The hospital answered on 23 December 2026 that the pharmacy counter refuses batches that expire within 90 days. HyFib
decided how on 24 December: what the refusal covers, and the one exception to it. It changes PH-01 and PH-02 and adds no
requirement of its own.

* **The counter does not sell a batch that expires within 90 days (PH-01, PH-02).** This covers walk-in sales and
  out-patient prescriptions. The pharmacist may sell one, with a written reason that the server audits, when the store has
  nothing longer-dated of the medicine and the batch lasts the course. Issues to the wards keep their rule. Until then the
  counter only marked such a batch, and a prescription asked a batch to last its course up to 30 days.

## Revision 2.7 (9 December 2026) — extra doses of round orders, orders as directed, and a typed-in dose's day

HyFib decided on 9 December 2026 how three gaps in the limits on doses beyond the round are closed. Each is a path by
which a medicine could be given more often, or in a larger total, than its order or its maximum allows. They change PH-03
and ERX-02 and add no requirement of their own.

* **An extra dose of an order the round schedules keeps to its count and its spacing (PH-03).** An order the round
  schedules (OD, BD, TDS, QID, HS, QAM, Q<n>H, a pattern such as 1-0-1, and the same frequencies written in words)
  gives so many doses a day as it has round times. An extra dose of it, given now or charted for later and recorded as
  given, is refused when, in any 24 hours that hold it, the doses of the order given (the round's and extra ones
  together) and this one would be more than the doses a day, or when it falls nearer another given dose than the shortest
  gap between the order's round times (the one across midnight counted) less the ward's grace period. A dose recorded late,
  or written up from paper after a downtime, is judged at the time it was given. The round's own doses keep the grace
  period's rule and are not judged by this one, and STAT is left out. The refusal says the rule, when the next dose may go,
  and that a dose sooner or more is the doctor's change to the order. Until then a nurse could chart any number of extra
  doses of a twice-a-day order.
* **A new order "as directed" carries its limits (PH-03, ERX-02).** A ward order, or an in-patient prescription line, of
  "as directed" names the least time between doses or the most doses in 24 hours (or both), as a medicine given when
  required (SOS, PRN) does, and the chart keeps to them as it does for that medicine. An order written before this, with
  no limits, stays as it is and is not judged; so does the line the IP pharmacy makes for a medicine it issues with no
  order. The dose check counts an order as directed at the most its limits allow.
* **A typed-in dose adds the same medicine given in the 24 hours before it (ERX-02, PH-03).** The maximum daily dose
  check of a medicine typed in on the chart with no order adds the same medicine's doses already charted as given in the
  24 hours before it (typed in, or against an order no longer active), each as the one dose it was. A total over the
  maximum is a blocking alert, and no reason lets the ward go over it: the doctor writes an order. A dose given more than
  24 hours before, another medicine, and a dose whose amount cannot be read (which stays "not verified") do not count.
  Until then two typed-in doses of 2500 mg of paracetamol could each pass the maximum of 4000 mg a day.

## Revision 2.6 (6 December 2026) — overtime marked on the reader, approved twice and paid once; pay by the hour

Nana Hospitals pays its staff on the hours they work and the overtime they do. On 6 December 2026 it asked HyFib to
build overtime around the attendance reader. Staff mark the reader when they go out of the hospital for any overtime
activity, and when they stay on. Overtime is applied for in HC360 and approved maker-checker style by the HR department
and the Operations department managers, both approvals mandatory. Until then overtime was kept by hand, on sheets beside
the punches, and some of it was worked away from the hospital, where no punch showed it. Staff paid by the hour lose the
time they fall short of their schedule, and approved overtime is paid with the salary, once, up to what the reader
proves. The requirements below have IDs of their own, traced in TRACEABILITY.md under *Revision 2.6*.

| ID | Requirement | Priority |
|---|---|---|
| HR-09 | Overtime is marked on the attendance reader: staff press OT-In when overtime begins, also when they leave the hospital for an overtime job (a camp, a patient transfer), and OT-Out when it ends or they are back. Worked time is the union of the regular duty and the marked overtime, so no minute counts twice and the time at home between a duty and a call-in does not count. Overtime on a holiday or week off counts from 30 minutes, however short, and a short call-in leaves the day a day off. An OT-In with no OT-Out counts nothing until its return time is corrected, and an OT-Out with no OT-In is flagged for the approvers. The live attendance board reads the overtime keys as attendance does. | Must |
| HR-10 | Overtime is applied for in HC360, by the employee or by HR on the employee's behalf: the day, the times, what it was for, on the premises or away (and where), and why. It is applied for within a set number of days of the day worked (7 by default), never overlapping another request of the employee, and never for staff exempt from attendance, whose overtime no reader proves. It is approved first by an Operations department manager and then by HR. Both approvals are needed, from two different people, neither the one who asked nor the employee. A rejection gives its reason, the people concerned are told at each step, and a request is withdrawn only while it waits. | Must |
| HR-11 | Before payroll, HR reconciles each month's overtime employee-day by employee-day: what the reader proves against what was approved and what still waits, with the days that need a look (overtime proved but not applied for, approved but not proved, approved beyond the proof, still waiting, an OT-In never closed). The terms overtime is worked out on (the hours in a month, the multiple of the hourly wage, the block it counts in, the days to apply within) are kept as versions from the first of a month, added by those who approve payroll and never for a month already paid. | Must |
| HR-12 | Approved overtime is paid with the month's salary. For each employee-day, the smaller of the minutes approved and the minutes the reader proves is paid, in whole blocks, at the terms' multiple of the hourly wage: the salary structure's wages divided by the standard monthly hours, as the structure and the terms in force on the day worked have them. Overtime approved after its month's payroll is paid by the next payroll; for an employee who has left, whom no later payroll pays, by their full and final settlement, worked out the same way. Each request is paid once: by one payroll, whose approval settles it and whose reopening frees it, or by the settlement, which settles it when it is settled and then takes no more overtime for the employee. The payslip, and the settlement's statement, list each request they pay (approved, proved, paid, rate, amount), and the request shows the payroll or the settlement that paid it. Overtime is never a fixed monthly line of a salary structure, and whoever asked for overtime a payroll pays does not approve that payroll. | Must |
| HR-13 | A salary structure is paid by the month or by the hour. By the month, a day absent or on unpaid leave is a day's loss of pay. By the hour, every minute short of the schedule (late beyond the grace period, an early exit, absence, unpaid leave) is a loss of pay at the month's pay divided by the standard monthly hours, so full attendance still pays the full month and the deduction is within a rupee of the hours short at the hourly rate. The attendance sheet shows each day's minutes short. A day worked out before minutes short were recorded holds the payroll of an employee paid by the hour until the month's attendance is worked out again. | Must |

## Revision 2.5 (5 December 2026) — a medicine is checked on every path to the patient

HyFib decided on 5 December 2026 how three medication defects that the end-to-end test and the code review of 4 December
found are closed (docs/reviews/FUNCTIONAL-E2E-2026-12-04.md, docs/reviews/CODE-REVIEW-2026-12-04.md):

* **No dose is charted before its slot's grace period (PH-03; medication-safety-6).** A dose of a slot on the medication
  chart, of any medicine, is recorded as given no earlier than the ward's grace period before its slot
  (`inpatient.marGraceMinutes`: 30 minutes, or 5 to 240 as the hospital sets it); earlier is refused. An extra dose, and
  a dose written up from paper after a downtime, are not bounded this way. Until then only a restricted antibiotic was
  bounded, so an 8 pm dose of anything else could be charted as given at 7:50 am.
* **A medicine with no prescription is checked as a prescription is (ERX-02, PH-03; medication-safety-4).** A dose the
  ward gives with no order, and a ward indent or direct issue with no prescription, pass the allergy and interaction
  checks of ERX-02. When one blocks, the dose or the issue is refused, and the doctor writes an order over the alert,
  where the reason is asked for and audited. Until then these paths had no check, and amoxicillin was charted and issued
  for a patient with a recorded penicillin anaphylaxis.
* **An extra dose keeps to its order's interval (PH-03; medication-safety-3).** An extra dose of an order whose
  frequency names an interval the ward round does not schedule (weekly, alternate days, every 72 hours) is refused
  within that interval, as the limits of a medicine given only when required already refuse; the doctor changes the
  order instead. Until then weekly methotrexate could be charted every day.

## Revision 2.4 (5 December 2026) — receipts for online payments, and batches in expiry order

HyFib decided on 5 December 2026 two questions that the end-to-end functional test of 4 December left open
(docs/reviews/FUNCTIONAL-E2E-2026-12-04.md):

* **A receipt for every online payment (PP-02).** The patient can open and print from the portal the receipt for money
  paid online before any bill exists (an appointment's prepayment), on the appointment's page and under Bills. Until
  then the portal showed receipts only inside a bill, so this one was never shown.
* **The server keeps batches in expiry order (PH-01, PH-02, PH-03).** On OP dispensing, counter sales and in-patient
  issues, a batch the screen names is refused while a usable batch of the same medicine in the same store expires
  earlier and has stock the issue leaves behind, judged by the same shelf-life rule. The pharmacist may still give the
  later batch, for example the box in their hand, with a written reason that the server audits. Until then the server
  took any usable batch a screen named, so the expiry order rested on the browser alone.

## Revision 2.3 (5 December 2026) — templates, WhatsApp Web, OneDrive backup, mandatory OP steps, roster, reports, tasks

Nana Hospitals asked HyFib on 5 December 2026 for seven enhancements. Each has its own requirements below, with IDs
of their own, traced in TRACEABILITY.md under *Revision 2.3*.

### 2.3.A Document templates on every generated document

<!-- stream A: TPL- requirements go in this subsection only -->

| ID | Requirement | Priority |
|---|---|---|
| TPL-01 | Each kind and type of generated document has named template variants, for every facility or for one. Every save of a variant adds a version that is never changed, with who saved it and when; one variant of a type is the default at each facility; a variant is taken out of use, never deleted. On upgrade, the template each kind had (the `print.<key>` settings) becomes the first version of its default variant, so documents print as before. | Must |
| TPL-02 | A template holds only bounded, typed options, never markup: the letterhead printed, pre-printed stationery with the space it needs, or none; margins; the logo; up to three header lines and a footer line of plain text; a closing note; the paper (A4, A5, Letter, 80 mm roll) and orientation; the text size; which optional sections print, from each type's own list, while the sections the law asks for always print (GSTIN, HSN/SAC and the GST breakup on tax invoices, Schedule H1 and X tags on prescriptions); signatories; the number of copies and their labels; the word printed across a reprint. | Must |
| TPL-03 | The first print of a financial document (bill, credit note, receipt, refund voucher, pharmacy invoice) is entered in an issued-document register as its original: type, record, number, facility, template version, when and by whom it was issued, and the SHA-256 of what it printed. Every later print uses the original's template version and is marked as a reprint, with its count and time, on every page and copy, so it can never pass for the original; two first prints at once leave exactly one original; each original and reprint is audited. | Must |
| TPL-04 | Staff choose when they print the template variant, where a type has two or more in use, and the copy, where the document makes two or more: every document and PDF endpoint takes the choice, and the staff app's own prints follow the template's options. | Must |
| TPL-05 | Bills, receipts and pharmacy invoices meet CGST rules 46, 46A, 48 and 49: the recipient's name, GSTIN, address and state with its code where the recipient is registered, the place of supply, whether tax is payable on reverse charge, HSN/SAC and the tax breakup; titled tax invoice, bill of supply or invoice-cum-bill of supply by the supply; copies labelled original for recipient and duplicate for supplier for services, and original, duplicate for transporter and triplicate for supplier for goods. | Must |
| TPL-06 | Every document the server makes prints through the template system, with the template of its own type. | Must |
| TPL-07 | Each type of generated document has its own template slot (OP, IP final and interim bills, credit notes, payment receipts, refund vouchers, pharmacy invoices, purchase orders and goods receipts, prescriptions, discharge summaries, lab, radiology, cardiology and check-up reports, birth, death, medical, fitness, MLC and wound certificates, reports to the police and court, the MTP forms and Form F, the MIS report PDFs and others), and falls back to its kind's default, then the built-in defaults. | Must |
| TPL-08 | Hospital setup › Print templates, for holders of `admin.print.manage` only: each type's variants and their versions; adding and editing a variant, each save a new version; making one the default; taking one out of use and back; a preview with sample data rendered by the server; and each variant's history, with who saved each version and when. | Must |

### 2.3.B WhatsApp through the hospital's linked WhatsApp Business app, with no API

<!-- stream B: WAW- requirements go in this subsection only -->

The hospital asked to send WhatsApp messages to patients and others through its own WhatsApp Business account, logged
in on the web, with no WhatsApp API. HC360 does it as an additional, unofficial WhatsApp provider: automating WhatsApp
Web breaches WhatsApp's terms of service, and WhatsApp can restrict or ban the number for it. The WhatsApp Business
Cloud API remains the supported provider. The guide is docs/modules/whatsapp-web.md.

| ID | Requirement | Priority |
|---|---|---|
| WAW-01 | A WhatsApp provider `whatsapp-web`, chosen in the WhatsApp settings like any other, sends text, documents with a caption, and template messages through the hospital's linked WhatsApp Business app; a template message goes as the text HC360 rendered from the hospital's own approved template, since WhatsApp Web has no templates. | Must |
| WAW-02 | A long-lived WhatsApp Web session runs only on the server that runs the background jobs, in a browser profile kept under the HC360 data folder, restricted to the account HC360 runs as and never logged, since it holds the linked device's keys. It reports the states Starting, NeedsQr, Linked, Disconnected, LoggedOut, Failed and Stopped, starts again with back-off when the browser fails, and shares its state, when it last changed and the current QR code (only while valid) through the database. It does not start until an administrator has acknowledged the risk statement, and who acknowledged it, when and which version is stored. | Must |
| WAW-03 | A message is sent by opening the recipient's chat through WhatsApp's click-to-chat address, waiting for the message box and sending; a document goes through the attach menu's file input with its caption. A number not on WhatsApp fails the message for good; a session not linked, a browser busy or a daily cap reached leaves it to the outbox to try later. Every page selector and timing is a versioned setting with shipped defaults. | Must |
| WAW-04 | Sending is paced and capped to lower the risk of a ban: a minimum interval between messages plus a random extra wait, a daily cap and a daily cap per number, with conservative defaults held to safe bounds; the existing WhatsApp opt-out and opt-in rules apply. | Must |
| WAW-05 | Each message is sent as close to exactly once as a browser allows: a ledger keyed by the message's reference records Pending, Sending, Sent and Failed as they happen, a message already sent is never sent again, and a retry that finds one left in Sending looks for it among the chat's recent outgoing messages before sending it again. | Must |
| WAW-06 | Delivered and read ticks seen on WhatsApp Web are passed to the notification log as delivery receipts, from the moment of sending and through a light periodic re-check of recent messages. | Should |
| WAW-07 | While idle, the session opens only unread chats whose last message is a STOP or START keyword of the existing opt-out policy and records the keyword with the sender's number as an inbound message, so the policy acts on it; no other message content is read, stored or processed. | Must |
| WAW-08 | Administrators choose the provider with its risks shown, acknowledge the risks, and on a WhatsApp Web screen see the session's state, the live QR code to link the device, Relink, Log out, a test message to a number they enter, and the pace and caps in force; System health warns when the risks are not acknowledged, the session is not running, it has waited to be linked or been disconnected longer than a set time, the daily cap is reached, or the custom selectors are older than the shipped ones. | Must |
| WAW-09 | Where staff see a failed WhatsApp notification, they can send it by hand through a wa.me link with the message's text filled in. | Could |
| WAW-10 | The code, the screens and the guide state plainly that automating WhatsApp Web breaches WhatsApp's terms of service, that the number can be restricted or banned, and that the Cloud API remains the supported provider; the guide covers linking, risks, limits and troubleshooting. | Must |

### 2.3.C Backups through the hospital's OneDrive folder and the lab machine

<!-- stream C: BKS- requirements go in this subsection only -->

The hospital's words: "There is no external hard drive for the backup, we will be having two machines - one is high
end machine in the hospitals and lab machine - and one drive account for backup syncing once the application pasted
the files or folders in the one drive folder." These refine DED-16's secondary target for a site with no external disk
or NAS (DEPLOYMENT.md section 8, *Backups in the hospital's OneDrive folder*).

| ID | Requirement | Priority |
|---|---|---|
| BKS-01 | The backups' second copy shall be able to go to a folder the OneDrive client syncs on the Server Node, in place of a disk or NAS. Every file HC360 puts there shall be written in a staging folder outside the synced folder, on its volume, and moved in whole by a rename, so the client never uploads part of a file, and shall not be changed in place once there; the backups shall be in its `db` folder and the stored documents in its `files` folder; and no key, recovery key or settings file shall ever be put there. The installer shall refuse, before it changes anything, a synced folder that is a share or a relative path or that holds or is inside HC360's data or backup folder, and a staging folder on another volume or inside the synced folder; and shall give the service account Modify on both folders, and the OneDrive account Modify on the staging folder. | Must |
| BKS-02 | A copy in a synced folder shall count as having left the server only on evidence from off the machine: Microsoft Graph showing that OneDrive holds every file of the newest backup at its size and QuickXorHash, asked every half hour, or a lab PC's witness (BKS-04) reporting a recent backup whole. System health shall warn when OneDrive has not been shown to hold the newest backup within 12 hours of it, or no lab PC holds a backup newer than 36 hours (both settable), each critical, and told to IT on-call, once neither shows a recent copy; and shall raise a critical warning while neither is set up. The files kept beside the backups that change (the erasure ledger's copy, the number series' high-water mark's copy, the warm standby's fence record) shall be replaced whole; the high-water mark's copy at most every 15 minutes, and a restore shall move each number series past that copy by a margin that covers the minutes it may be behind. | Must |
| BKS-03 | Each backup in a synced folder shall have a manifest, written after every file it names and never changed: the path, size, SHA-256 and QuickXorHash of each of its files, its documents named in document lists that consecutive backups share, each written once; and `db\latest.json`, replaced last, shall name the newest manifest and its SHA-256. A manifest holds no key. | Must |
| BKS-04 | The lab agent shall be able to act as the backups' witness on the lab PC: every hour (settable), read `latest.json`, trust only the manifest of the SHA-256 it names, check every file of the newest backup in the lab PC's own copy of the synced folder against it (size and SHA-256), without opening a file OneDrive has not downloaded, and go back to older backups until one is whole; copy that backup into a vault outside OneDrive, each file once and checked as it is copied, keeping the newest backups within a quota and never removing the newest it holds; and report what it found to the server with the lab agent's device credential, which only an enrolled, unrevoked agent has. Its installer shall let the agent read the synced folder, keep the folder's files on the PC, and refuse a vault inside any OneDrive folder. | Must |
| BKS-05 | Administration › Backups shall show those who manage backups the synced folder, its newest backup's manifest, whether OneDrive has been shown to hold that backup (when, or why not), each lab PC's latest witness report (the backup it found whole, its vault's backups, use and quota, and its problems), and the System health warnings of BKS-02. | Must |
| BKS-06 | A backup shall restore from a copy of the synced folder, or from the lab PC's vault written out as the folder's layout, by the documented restore; the restore drill shall first check the copy against the backup's manifest (each file's size and SHA-256) and name the files missing or different; and the steps, including a drill machine installed so that it never writes its own backups into the hospital's folder, shall be in DEPLOYMENT.md. | Must |
| BKS-07 | The backup period the privacy notice and the erasure answer count shall include the synced folder's own retention (every backup of 7 days, the last of 4 weeks and of 3 months, by default) plus the days OneDrive keeps a removed file in its recycle bins (93); and the lab PC's vault shall keep no backup made longer ago than the server keeps its own, as the server says in answer to each witness report, but the newest it holds. | Must |

### 2.3.D The outpatient journey's steps are mandatory

<!-- stream D: OPW- requirements go in this subsection only -->

| ID | Requirement | Priority |
|---|---|---|
| OPW-01 | Every out-patient visit shall record how the patient came: checked in from their appointment, or registered at the front desk as a walk-in. Where the steps are mandatory, an out-patient check-in that says neither shall be refused; a walk-in shall never name an appointment, and a visit entered from paper shall keep what the paper says. | Must |
| OPW-02 | Vital signs taken for an out-patient visit shall be linked to that visit, so that its vital-signs step is known to be done; vital signs taken outside a visit shall not resolve it. | Must |
| OPW-03 | Where the steps are mandatory, the doctor shall not start the consultation of an out-patient visit before its vital signs are recorded, except for an emergency or priority token, a teleconsultation, or a visit for which a nurse or doctor has recorded why the vital signs were not taken, the reason kept on the visit and audited. | Must |
| OPW-04 | Where the steps are mandatory, the doctor shall not finish the consultation of an out-patient visit until it has an outcome: a prescription for the visit signed, or a record that no medicines were prescribed, with the advice given if any. | Must |
| OPW-05 | Where the steps are mandatory, the visit's pharmacy step shall be done only when each of its out-patient prescriptions is dispensed, or closed saying why the rest was not dispensed (the patient declined it, bought it outside, or it is not in stock). An over-the-counter sale shall stand outside any visit, and a Schedule H, H1 or X medicine shall not be sold over the counter without a prescription. | Must |
| OPW-06 | Where the steps are mandatory, both bills of the visit shall be settled before it completes: the consultation bill (paid, on the payer's credit, or its charge waived with a reason; a free follow-up needs none) and the pharmacy bill for the medicines dispensed (paid, or on credit to the visit's payer). | Must |
| OPW-07 | Where the steps are mandatory, an out-patient visit shall not be completed while any step is outstanding, and the refusal shall list every step outstanding. The steps shall be mandatory unless the facility turns them off, and turning them off shall wait for a second administrator. Where they are mandatory, a visit whose doctor has finished shall complete by itself once no step is outstanding. | Must |
| OPW-08 | A hospital administrator, and no one else, shall be able to let a pending step go with a reason; the override shall be kept on the visit with what was pending, the reason, who let it go and when, audited as critical, and shown with the visit's steps. | Must |
| OPW-09 | Staff who see visits shall see each step of an out-patient visit (done, pending, overridden or not needed) with who did it and when, the current step and what its completion still needs, from the server (`GET /api/v1/visits/{id}/journey`) and in the staff app, whose screens shall send what each step needs and show the server's reason when a step is refused. | Must |

### 2.3.E A roster for every staff member and doctor

<!-- stream E: ROS- requirements go in this subsection only -->

| ID | Requirement | Priority |
|---|---|---|
| ROS-01 | HR plans a roster period, a department's or the whole facility's, of up to 62 days (a month, say): a draft, then published for the staff, then locked once attendance and payroll rely on it. A change to a published period needs a reason and is kept as a revision: who made it, when, and each day's duty before and after; the staff whose duties change are told. A locked period cannot be changed. Staff see only published rosters. | Must |
| ROS-02 | Every staff member on the facility's rolls can be rostered, doctors included: a doctor is the employee record linked to the practitioner whose appointments Scheduling books. A consultant who is not on the payroll is entered as an employee of employment type Consultant, linked to the practitioner. | Must |
| ROS-03 | Roster rules are set for the facility and for each staff category, each a warning or a block: the fewest hours of rest between duties (8 when none is set, in place of the fixed 8 hours), the most hours of duty a day and a week (8 and 48 when none is set, the Tamil Nadu Shops and Establishments Act's limits, as warnings because 12-hour hospital shifts are common), the most night duties in a row (4 when none is set), a duty on approved leave and a duty on a day the council registration has lapsed. A draft holds breaches until it is published; publishing is refused while a block stands and needs a reason that acknowledges the warnings; a published roster never takes a block. | Must |
| ROS-04 | HR sets coverage minimums per department, shift and staff category (an ICU's nights: two nursing staff, one doctor). A coverage view shows each day's staff against each minimum and the days short of it; publishing a period with a gap needs the publisher's reason. | Must |
| ROS-05 | A rotation pattern, a repeating sequence of shift codes (OFF for a week off), is applied to a group of a department's staff, each from a step of their own, to fill a draft period, with a save's checks; days already planned are kept unless the planner overwrites them. | Should |
| ROS-06 | From self-service, a staff member asks to swap one of their published duties with a colleague's in the department, or asks HR for a change to one. The colleague agrees to a swap, then HR approves it in the approvals inbox; an approved request changes the published roster as a revision, with the rules checked again, and both people are told. Self-service shows the staff member's own published roster. | Must |
| ROS-07 | A doctor's OPD slots follow the roster. Approved leave always takes the slots away. On a day a published roster of the session's facility rosters the doctor, OPD slots exist only within their duties on shifts that allow OPD; on a day no published roster covers, the doctor's weekly schedule applies unchanged, so a hospital that does not roster doctors loses no slots. Bookings that an approved leave or a change to a published roster leaves outside duty are flagged and their patients told, as for a leave entered in Scheduling. Booking refuses a slot outside duty whatever the client sends. | Must |
| ROS-08 | The roster board shows a month across departments, staff paged on the server (no cap on how many), filtered by department, staff category and name, with each day's conflicts and coverage gaps, the month's periods with their publish and lock actions, revision history and rotation; HR has an inbox of swap requests, and each staff member their own roster. | Must |
| ROS-09 | Other modules can ask who is on duty now in a department, of a staff category, through the Platform contract (for routing tasks). | Could |

### 2.3.F Pharmacy, front-office and MIS reports for the pharmacist, front office and administrator

<!-- stream F: RPT- requirements go in this subsection only -->

| ID | Requirement | Priority |
|---|---|---|
| RPT-01 | The pharmacist, the front office and the hospital administrator shall be able to open and download (Excel, CSV and PDF) every pharmacy, front-office and MIS report in the system, through the permission `analytics.pharmacy.read`; the accountant keeps the non-patient ones through `analytics.finance.read`; no other role may. | Must |
| RPT-02 | A report that lists patients (the Schedule H register and patient-wise sales) shall need its own permission (`analytics.pharmacy.patients.read`), name a restricted or VIP patient by initials and withhold the address, be audited for the report and for each patient it lists, and never be scheduled. | Must |
| RPT-03 | A Purchase report shall list each posted supplier invoice in the period with supplier, GSTIN, gross, discount, taxable value, CGST, SGST, IGST, round off and total, by facility, store and supplier. | Must |
| RPT-04 | A Purchase return report shall list each posted debit note in the period with the supplier invoice it is against, the reason, taxable value, CGST, SGST, IGST and total. | Must |
| RPT-05 | A Consolidated Purchase List shall total what was bought item by item: quantity, free quantity, average rate, taxable value, GST and value, by item and manufacturer. | Must |
| RPT-06 | Payments to suppliers shall be recorded (date, mode, reference, amount) against purchase invoices, the part not set against an invoice staying as an advance, and a Supplier Payment report shall list them with the invoices they settled. | Must |
| RPT-07 | A Supplier Ledger report shall show, for each supplier, the balance brought forward, purchase invoices, purchase returns, payable adjustments and payments in date order with a running balance owed; purchases less returns shall equal the ledger's purchase movement. | Must |
| RPT-08 | A Receipt report shall list every goods receipt in the period whatever its state, with purchase order, supplier invoice, lines, quantity received, quantity free, taxable value and total. | Must |
| RPT-09 | A Detailed Purchase report shall list each goods receipt line with invoice, item, manufacturer, HSN, batch, expiry, quantity, free quantity, rate, MRP, discount, taxable value, CGST, SGST, IGST and total. | Must |
| RPT-10 | A Sales report shall list each pharmacy invoice in the period (cancelled ones left out) with gross, discount, taxable value, CGST, SGST, IGST, round off, net, returned, collected and due; net less returned shall equal collected plus due. | Must |
| RPT-11 | A Sales return report shall list each return with the invoice it is against, the reason, taxable value, tax, the refund, how much was set against what was due and how the rest was paid back. | Must |
| RPT-12 | A Sales Collection report shall total what the pharmacy counters took by day or by cashier: cash, card, UPI, refunds, net collected and credit given. | Must |
| RPT-13 | A Sales report product wise shall total sales by item and batch: quantity sold, returned and net, discount, taxable value, CGST, SGST, IGST and net value, by item and manufacturer. | Must |
| RPT-14 | A Detailed Sales report shall list each invoice line with item, manufacturer, HSN, batch, expiry, quantity, MRP, discount, taxable value, tax, net value and what was returned. | Must |
| RPT-15 | A Schedule H register report shall carry for every Schedule H supply the record Rule 65 of the Drugs and Cosmetics Rules 1945 asks for: date, patient name and address, prescriber name, registration number and address, prescription, drug, batch, expiry and quantity; the Pharmacy screen, its CSV and the report shall read one query. | Must |
| RPT-16 | A Sales - Sales Return Patient Wise report shall total what each registered patient bought and gave back in the period, with counter customers as one row. | Must |
| RPT-17 | Margin reports shall give the gross margin of what was sold day by day (the existing Pharmacy sales and margin report) and item by item and batch by batch, as net sales less the cost fixed when it was sold, so that a later change of a batch's rate does not move it. | Must |
| RPT-18 | A Purchase Margin by Invoice report shall show for each supplier invoice what the goods cost against their MRP with the GST taken out, the expected margin and margin %. | Must |
| RPT-19 | A Sales Tax report shall give the outward supplies (invoices less credit notes) by invoice, by GST rate and by HSN code with its unit, with taxable value, CGST, SGST and IGST. | Must |
| RPT-20 | A Purchase Tax report shall give the inward supplies (supplier invoices less debit notes) by invoice, by GST rate and by HSN code with its unit. | Must |
| RPT-21 | A GST report shall set the tax charged on sales against the tax paid on purchases by GST rate or by HSN code and give the net GST payable or to carry forward. | Must |
| RPT-22 | An item shall carry its GST unit quantity code (UQC), defaulted from its base unit until set, which the HSN summaries and the GST return use instead of a blanket NOS. | Must |
| RPT-23 | A pharmacy invoice line shall keep the unit cost of the goods sold when it was sold, for the margin reports. | Must |
| RPT-24 | A supplier's opening balance (what was owed when the books began in HC360) shall be saved and shall open the supplier ledger. | Must |
| RPT-25 | The report screens shall let the user choose a supplier, an item and a manufacturer, searched by name, as inputs of the pharmacy reports. | Must |
| RPT-26 | The reports shall agree with each other and with the transactions: purchases less returns with the supplier ledger, sales less returns with collections plus what is due, the GST by invoice, rate and HSN with the invoice lines, and margin with net sales less cost. | Must |
| RPT-27 | Every money figure of a report shall be rounded to the paisa, a totals row shall sum what is printed, and Excel, CSV and PDF shall carry the same figures as the screen. | Must |
| RPT-28 | The Schedule H register's CSV on the Pharmacy screen shall carry the same Rule 65 columns as the report and withhold a restricted patient's address. | Must |
| RPT-29 | A page of the module documentation shall map each of the 51 reports the hospital asked for to its report id, inputs, columns and data, marking those built in the second part (MIS, indent and stock). | Should |
| RPT-30 | A Sales report by product consolidated shall total what was sold in the period by product, all batches together: quantity sold, returned and net, taxable value, GST and net value, by facility, store, item and manufacturer. | Must |
| RPT-31 | A Top N report by product shall list the N products (20 unless changed) that sold the most net units in the period, with their net value and share of all sales. | Must |
| RPT-32 | A Top N report by amount shall list the N products that brought in the most net value in the period, with their net quantity and share of all sales; its figures shall be the sales report's. | Must |
| RPT-33 | A Batch Wise Product Sold vs Current Stock report shall set, for each batch, the quantity sold and returned in the period against the quantity on hand now and the days of stock that leaves at the rate sold. | Must |
| RPT-34 | A Product Sold vs Current Stock report shall set, for each product, the quantity sold and returned in the period against the quantity on hand now and the days of stock that leaves at the rate sold. | Must |
| RPT-35 | A Supplier Wise Medicine Purchase report shall total what was bought from each supplier item by item: quantity, free quantity, average rate, taxable value, GST and value, agreeing with the Consolidated Purchase List. | Must |
| RPT-36 | A Medicine Wise Supplier Purchase report shall show, for each item, what each supplier charged: invoices, quantity, free quantity, lowest, highest and average rate, how far above the cheapest, value and when last bought. | Must |
| RPT-37 | A Purchase Analysis report shall give supplier invoices less debit notes by supplier and month (or by month), with taxable value, GST, purchases, returns, net purchases and the change on the month before. | Must |
| RPT-38 | A Product Inward Analysis report shall give, for each product, what came in over the period in base units: purchases (free quantity included), transfers in, returns to stock, positive adjustments and opening stock, with their value at cost. | Must |
| RPT-39 | A Sales and Sales return HSN report shall give, by HSN code, unit and GST rate, the sales and the returns (quantity, taxable value and GST) and what remains after the returns, agreeing with the Sales Tax report by HSN. | Must |
| RPT-40 | A Sales HSN Wise Tax Report with UQC shall give the outward supplies by HSN code with its unit quantity code, as one query with the Sales Tax report's HSN view. | Must |
| RPT-41 | A Manufacturer Wise report shall give, for each manufacturer on the item master, its products, purchases, sales and the stock held at cost and at MRP. | Must |
| RPT-42 | A Free-Qty-Details report shall list each goods receipt line that carried free quantity with its supplier, invoice, GRN, quantity paid for, free quantity (also in base units) and value. | Must |
| RPT-43 | An Audit report shall show who did what to the pharmacy's, purchase's and stores' documents in the period (invoices cancelled, returns, price changes, stock adjustments and write-offs, receipts, debit notes, supplier payments) with the reason, and shall read no patient data and no patient-access audit event. | Must |
| RPT-44 | An Indent report shall list the indents raised in the period with the issuing and requesting store, priority, state, and the quantity asked, approved, issued and still pending. | Must |
| RPT-45 | An Inter-Branch Transfer Summary report shall give the stock transfers between the hospital's stores by sending and receiving store: transfers, quantity and value sent, received, short on receipt and in transit. | Must |
| RPT-46 | A Branch Requisition Status report shall give each store's indents by state (waiting, partly issued, issued, rejected, cancelled, short-closed) with the age of the oldest open one, or each indent with its age. | Must |
| RPT-47 | A Branch Dispatch Status report shall list what each store dispatched in the period, indent issues and stock transfers, and whether each was received, with how long what is in transit has been out. | Must |
| RPT-48 | A Closing Stock report shall give the stock by store, item and batch at the end of a chosen day, with value at cost and at MRP: today the batches on hand, an earlier day the stock ledger replayed to that day. | Must |
| RPT-49 | A Stock update History report shall list the manual changes to stock in the period (adjustments with their reasons, count variances, expiry write-offs, opening stock) with the quantity and value changed, who raised and who posted each. | Must |
| RPT-50 | A Stock Valuation report shall value the stock on hand at purchase rate and at MRP, with the margin locked in it, by item, store or item category. | Must |
| RPT-51 | A Location wise stock report shall give the stock by the location written on each store (the item has no finer location than its store), with the items, batches and value. | Must |
| RPT-52 | A Warehouse wise stock report shall give each store's items, batches, value at cost and at MRP and share of the hospital's stock. | Must |
| RPT-53 | A Stock Transaction report shall list every stock movement of the period with the document, the quantity in or out and the running balance, by store and item. | Must |
| RPT-54 | A Product Analysis report shall give each product's opening stock, what came in and went out by kind, its closing stock (opening plus in less out) and what it sold for and earned. | Must |
| RPT-55 | An Overall Medicine Inventory Surplus report shall list the items each store holds above its maximum level, with the excess and its value. | Must |
| RPT-56 | An Overall Medicine Inventory Deficit report shall list the items each store is short of (under the minimum or at or below the reorder level), with the shortfall and the quantity to order as the reorder list gives it. | Must |
| RPT-57 | An Expiry Report- Distributorwise shall list the batches expired or expiring within the chosen days under the supplier they were bought from. | Must |
| RPT-58 | A Non moving Medicines report shall list the items in stock that have had no issue, sale, dispense or consumption in the chosen number of days, with their value. | Must |
| RPT-59 | A Low Stock Supplier Wise report shall group the items each store is short of by the supplier each was last bought from, with what to order. | Must |
| RPT-60 | An Excess Stock Supplier Wise report shall group the items each store holds above its maximum by the supplier each was last bought from, with the excess and its value. | Must |


### 2.3.G Task assignment and tracking across the journey

<!-- stream G: TSK- requirements go in this subsection only -->

The hospital asked for "task assignment tracking modules to track end to end operation in the application". The Tasks
module keeps one list of work for the hospital, so that every step of a patient's visit has an owner, a due time and a
record of how long it took.

| ID | Requirement | Priority |
|---|---|---|
| TSK-01 | Keep a task (work item) for each step of work: its kind, title, priority, status (open, in progress, blocked, done, cancelled), the person or role queue it is with, department, optional patient, the record that caused it, due time, start and completion times and escalation level. Every change adds a history line saying who did what and when, and tasks carry comments. | Must |
| TSK-02 | Open and close the outpatient journey's tasks by themselves from the journey's own events (OPW-): a visit opening gives "Record vitals" to the nurse queue; the visit's vitals recorded, or why they were not, closes it and gives "Consultation" to the visit's doctor; the consultation's outcome closes it and, for a signed prescription, gives "Dispense" to the pharmacist queue; the visit's prescriptions dispensed or accounted for close it; "Settle bill" goes to the cashier queue while the consultation bill is due, and that bill settled closes it; a step let go by an override cancels its task; a cancelled visit cancels what is open, and so does a completed one where the steps are enforced. A discharge in progress has its own task. An event delivered twice opens and closes nothing twice. | Must |
| TSK-03 | Let staff raise a task by hand and work it: create, assign or reassign, take from a queue, start, block with a reason, complete, cancel with a reason, reopen and comment. Only the assignee, the members of the queue it waits in, and supervisors may work a task; a task the system opened is cancelled or reopened by a supervisor only, as it closes by itself when the work is recorded; and a task a user may not see is not found. | Must |
| TSK-04 | Give each kind of task a service level in minutes, from facility settings with defaults, and a due time from it. An overdue task is escalated by a periodic job: level 1 tells the assignee (or the queue's members) and the supervisors, level 2 tells the hospital administrator, each once, by an in-app notification. | Must |
| TSK-05 | Offer the task lists and actions through the API, each endpoint with its permission: my tasks, my queues, all tasks (supervisors), filters by status, kind, department, patient and overdue, a task's detail with its history and comments, and the lifecycle actions. A patient's name and number are shown only to those who may open the patient's chart, and opening a task about a patient is audited. | Must |
| TSK-06 | Show a visit's tasks end to end, in order, with the wait and turnaround of each step; and summarise turnaround by kind of task over a date range (count, average, median, 90th percentile, average wait, late). | Should |
| TSK-07 | Push a task's change to the people it concerns as it happens, without sending the patient's details over the realtime connection. | Should |
| TSK-08 | Give staff a Tasks screen: my tasks, my queues and (for supervisors) all tasks, a detail drawer with history and comments and the actions the user may take, a form to raise a task, a turnaround screen, and a count of the user's open tasks beside the menu entry. | Must |
| TSK-09 | List the personal data held in tasks in the privacy catalogue, so that a patient's access and erasure requests cover it. | Must |

## Revision 2.2 (25 November 2026) — no disk encryption

HyFib decided on 25 November 2026 that HC360 does not require BitLocker on the Server Node. SEC-05 keeps encryption in
transit and HC360's own encryption at rest (fields, backups, documents), and no longer asks for full-disk encryption:
nothing installs, checks or reports BitLocker or the TPM, and the preflight no longer fails Windows Home for want of
it. HC360's keys are on the same disk as the data, so whoever takes the server or its disk can read the records: the
server's physical security takes its place, and the hospital accepts the risk in writing before go-live
(docs/security/SECURITY.md, "Disk encryption").

## Revision 2.1 (12 November 2026) — a cabled LAN

Nana Hospitals told HyFib on 12 November 2026 that the Server Node and every workstation are on the hospital's cabled
LAN. Revision 2.0 assumed WiFi (A-09). Revision 2.1 keeps every WiFi requirement for a node on WiFi, and makes the
requirements about a node's link apply to its network cable too:
* DED-06: every server monitors its own network cables, each on its own, as well as its WiFi, and a WiFi card beside
  a cable that is up is not its link;
* DED-07: a workstation's connection indicator shows its cable, or its WiFi signal;
* DED-15: the installer keeps every network card at full power, the cable's as well as the WiFi's;
* DED-17: the health dashboard shows the server's link: its cable and its speed, or its WiFi;
* A-09: the Server Node's link is a network cable where the hospital is cabled, otherwise WiFi.

## 0. Revision 2.0 — what changed and why

The original brief described HC360 as a hospital software suite (core clinical, administrative, specialised/support modules, and ten integrations). Revision 2.0 changes the delivery and runtime model:

1. **HC360 is a native Windows application.** Staff use the *HC360 Desktop* app (installed Windows program with Start-menu entry, taskbar presence, native printing, device access). A browser is not required on staff workstations.
2. **A dedicated machine runs HC360.** A single dedicated Windows machine (the *HC360 Server Node*) hosts the application server, the database, background jobs, and the integration gateway. It runs unattended as Windows services that start at boot, without anyone signing in.
3. **The dedicated machine connects over WiFi.** The Server Node and the workstations sit on the hospital WiFi LAN. Because WiFi is a shared, intermittently-degraded medium, revision 2.0 adds explicit requirements for:
   * zero-configuration discovery of the server on the LAN (no IP typing at each desk),
   * encrypted traffic on the LAN (TLS even inside the hospital; private hospital CA with certificate pinning),
   * tolerance to WiFi drops (safe retries with idempotency keys, auto-reconnect, draft auto-save, offline banners),
   * continuous monitoring of the Server Node's own WiFi link (signal, link speed, disconnects) with alerts,
   * continued hospital operation when the **internet** is down (only outbound integrations such as SMS/WhatsApp/payment gateway are queued and retried),
   * WiFi security posture checks (warn when a node joins an open/WEP/WPA-Personal network).
4. **Same UI everywhere.** The Desktop app renders the HC360 web UI served by the Server Node, so updating the server updates every workstation. Tablets on the staff WiFi may use a browser (reduced device features). Patients use the Patient Portal.
5. **All-in-one mode.** Small facilities may install Server + Desktop on the same dedicated machine.

Anything in the original brief that implied a cloud-hosted SaaS or a browser-only product is superseded by §3 and §4.

---

## 1. Introduction

### 1.1 Purpose
Define the functional and non-functional requirements for HC360, the integrated hospital software for Nana Hospitals covering clinical care, administration, support services and third-party integrations.

### 1.2 Scope
HC360 digitises the full patient journey — enquiry → appointment → registration → consultation → diagnostics → pharmacy → admission → procedures → billing/insurance → discharge → follow-up — plus the hospital back office (inventory, assets, HR, finance hand-off, quality, analytics).

### 1.3 Definitions
| Term | Meaning |
|---|---|
| UHID | Unique Hospital ID (medical record number) assigned at registration |
| OP / IP / ER | Out-patient / In-patient / Emergency |
| EHR / EMR | Electronic Health Record (longitudinal, shareable) / Electronic Medical Record (encounter-level physician record) |
| ABHA | Ayushman Bharat Health Account number (India ABDM) |
| TPA | Third-Party Administrator for insurance claims |
| LIS / RIS / PACS | Laboratory Information System / Radiology Information System / Picture Archiving & Communication System |
| CSSD | Central Sterile Services Department |
| MHC | Master Health Checkup (preventive health packages) |
| IRMS | Incident Reporting & Risk Management System (see §11 A-01) |
| MIS / BI | Management Information System reports / Business Intelligence |
| Server Node | The dedicated WiFi-connected Windows machine that runs HC360 server components |
| Workstation | Any Windows PC running HC360 Desktop |

### 1.4 Standards & references
HL7 FHIR R4 (ABDM/NRCeS profiles), HL7 v2.5.1, ASTM E1381/E1394 (LIS2-A2), DICOM / DICOMweb (QIDO-RS, WADO-RS, STOW-RS), ICD-10 (WHO 2019) and ICD-11 MMS, ICD-10-PCS / ICHI for procedures, SNOMED CT (optional), LOINC (lab), NABH 6th edition (2025), Digital Personal Data Protection Act 2023 (India), IT Act 2000 & SPDI Rules, HIPAA Security Rule (aligned), OWASP ASVS 4.0.3 Level 2, WCAG 2.2 AA, GST (India), TRAI DLT (SMS).

---

## 2. Overall description

### 2.1 Product perspective
HC360 is a client-server product with three runtime surfaces:

| Surface | Users | Technology | Runs on |
|---|---|---|---|
| **HC360 Server** | — | ASP.NET Core 10 (Windows Service), PostgreSQL 17 | Dedicated Server Node (WiFi) |
| **HC360 Desktop** | Hospital staff | .NET 10 WPF shell + WebView2 hosting the React 19 staff UI | Windows 10 22H2+/11 workstations (WiFi/LAN) |
| **HC360 Web (staff)** | Staff on tablets | Same React UI in a browser (PWA) | Staff WiFi devices |
| **Patient Portal** | Patients / families | React 19 mobile-first web app (PWA) | Internet (via hospital's published URL) |

### 2.2 User classes and roles
Super Administrator, Hospital Administrator, Front Office Executive, Appointment Desk, Doctor (Consultant/Resident/Visiting), Nurse, Ward In-charge, Lab Technician, Pathologist, Radiographer, Radiologist, Cardiology Technician, Cardiologist, Pharmacist, Store Keeper, Purchase Officer, Billing Executive, Cashier, Insurance/TPA Desk, Accountant, MRD Officer/Clinical Coder, OT Coordinator, Anaesthetist, Dialysis Technician, Physiotherapist, Blood Bank Officer, Dietitian, Kitchen/Canteen Manager, CSSD Technician, Biomedical/Asset Engineer, HR Manager, CRM Executive, Quality Manager, MIS/BI Analyst, Patient (portal). Roles are configurable; permissions are granular (§7.1).

### 2.3 Operating environment
* **Server Node:** Windows 11 Pro/Enterprise 24H2+ or Windows Server 2022/2025, x64. See §3.2 for sizing.
* **Workstations:** Windows 10 22H2 or Windows 11, 8 GB RAM minimum, Microsoft Edge WebView2 Runtime (pre-installed on Windows 11), 1366×768 minimum resolution (1920×1080 recommended), WiFi 5 or better.
* **Peripherals:** thermal receipt printers (80 mm ESC/POS), laser printers (A4/A5), barcode label printers (ZPL/TSPL), 1D/2D barcode scanners (USB-HID keyboard wedge or serial), fingerprint scanners (UIDAI-certified RD service), card POS terminals, webcams/headsets for telehealth.

### 2.4 Design and implementation constraints
* Runs entirely on-premises; the hospital owns all data. Internet is needed only for outbound integrations, the patient portal and telehealth with remote patients.
* Must operate on a single Server Node and scale out (§7.4) without re-architecture.
* Uses open, licence-cost-free runtime components (no per-seat runtime licences).

### 2.5 Assumptions and dependencies
* Hospital WiFi supports WPA2-Enterprise or WPA3 with client isolation disabled on the staff SSID (workstations must reach the Server Node).
* Multicast DNS (UDP 5353) is permitted on the staff SSID; otherwise the server address is set once per workstation.
* Accounts with external providers (SMS/DLT, WhatsApp Business, payment gateway, POS acquirer, Tally, PACS, analysers) are procured by the hospital.

---

## 3. Deployment, network & dedicated machine requirements (NEW in 2.0)

### 3.1 Deployment topology
```
                         Internet (optional)
                               │  (SMS · WhatsApp · Payment gateway · ICD API · Portal users)
                     ┌─────────┴─────────┐
                     │ Hospital router / │
                     │ firewall          │
                     └─────────┬─────────┘
                               │
            ┌──────────── Hospital WiFi LAN (Staff SSID, WPA3-Enterprise) ─────────────┐
            │                                                                          │
   ┌────────┴────────┐    ┌───────────────┐   ┌───────────────┐   ┌────────────────┐
   │ HC360 SERVER    │    │ Workstation   │   │ Workstation   │   │ Tablet (browser)│
   │ NODE (dedicated)│◄──►│ Front office  │   │ Doctor / Lab  │   │ Ward rounds     │
   │ • HC360 Server  │TLS │ HC360 Desktop │   │ HC360 Desktop │   │ HC360 Web (PWA) │
   │ • PostgreSQL    │    └───────────────┘   └───────────────┘   └────────────────┘
   │ • Jobs/Gateway  │
   │ • mDNS advert   │◄── Lab analysers / PACS / biometric devices (Device VLAN)
   └─────────────────┘
```

### 3.2 Server Node sizing
| Profile | Beds / concurrent users | CPU | RAM | Storage | Network |
|---|---|---|---|---|---|
| Small | ≤ 50 beds / ≤ 25 users | 6 cores (i5/Ryzen 5) | 16 GB | 512 GB NVMe | WiFi 6 (802.11ax) |
| Medium | ≤ 150 beds / ≤ 75 users | 8 cores | 32 GB | 1 TB NVMe (mirrored) | WiFi 6E + Ethernet fallback |
| Large | ≤ 300 beds / ≤ 150 users | 12+ cores | 64 GB | 2 TB NVMe RAID-1 + NAS backup | WiFi 6E/7 + Ethernet |

All profiles: a UPS of at least 30 minutes, an external backup target (USB drive or NAS), and a locked room or cabinet (no disk encryption is required: revision 2.2).

### 3.3 Requirements
| ID | Requirement | Priority |
|---|---|---|
| DED-01 | The server components shall install as Windows Services (auto-start, delayed start, automatic restart on failure) and run without an interactive logon. | Must |
| DED-02 | The Server Node shall advertise itself via mDNS/DNS-SD (`_hc360._tcp.local`) with TXT records for version, facility code and TLS certificate fingerprint. | Must |
| DED-03 | HC360 Desktop shall discover servers automatically (mDNS), fall back to `localhost` (all-in-one) and to a manually configured address, and remember the last good server. | Must |
| DED-04 | All client-server traffic, including on the LAN, shall use TLS 1.2+ (TLS 1.3 preferred). On first start the server shall generate a private hospital CA and a server certificate whose SANs cover the host name, `<host>.local` and current IPs, unless an administrator supplies a certificate. | Must |
| DED-05 | Workstations shall enrol with the server once (administrator enrolment code). After that the Desktop app pins the server certificate fingerprint and refuses unknown certificates. | Must |
| DED-06 | Every server (each of several, SCAL-01) shall monitor its own network link every 30 seconds: each of its network cables (link state and speed) and its WiFi (SSID, BSSID, signal quality, receive/transmit rates, authentication type). It shall log drops or degraded periods, and alert administrators in-app and by SMS/WhatsApp when the link or one of its cables is lost or the WiFi signal stays below a threshold, and when a cable is back, saying when it was lost (in-app when the WiFi is back). While a cable is up, the WiFi is not the server's link: its drops and signal raise no alert. | Must |
| DED-07 | Workstations shall display a connection indicator (their link: network cable, or WiFi signal; server reachability, real-time channel state) and a non-blocking banner when connectivity is lost or degraded. | Must |
| DED-08 | Every state-changing request shall carry an idempotency key. The server shall return the original result for a retried key, so a WiFi retry never duplicates a bill, payment, order or dispense. | Must |
| DED-09 | The client shall retry transient failures with exponential backoff and jitter; real-time channels shall reconnect automatically and refresh stale data on reconnect. | Must |
| DED-10 | Forms with free text (clinical notes, discharge summaries, incident reports) shall auto-save drafts locally every 5 seconds and restore them after a disconnect or crash; drafts are cleared on sign-out. | Must |
| DED-11 | Loss of internet shall not interrupt in-hospital operation. Outbound messages (SMS, WhatsApp, e-mail, payment status polls, Tally posting) shall queue in a transactional outbox and retry until delivered or expired. | Must |
| DED-12 | Nodes shall warn administrators when connected to open, WEP or WPA-Personal networks, or to a network whose SSID differs from the approved staff SSID list. | Should |
| DED-13 | The server shall serve the staff UI and Patient Portal itself (no separate web server) and compress responses (Brotli/Gzip) to reduce WiFi airtime. | Must |
| DED-14 | The installer shall configure Windows Firewall to allow HC360 only on Private/Domain profiles and only on the configured port (default 7360), plus mDNS. | Must |
| DED-15 | The installer shall disable network adapter power saving (cable and WiFi) and system sleep on the Server Node and set Windows Update active hours so updates do not reboot the node during clinical hours. | Should |
| DED-16 | Automated encrypted database backups shall run nightly (and on demand) to a local path and a secondary target, with retention policy and restore verification. | Must |
| DED-17 | A health dashboard shall show server uptime, network link status (network cable and its speed, or WiFi), database size and connections, disk space, backup status, outbox backlog, integration status, UPS/battery status (when exposed by Windows), and certificate expiry. | Must |
| DED-18 | The Desktop app shall update itself from the Server Node (signed package) so workstations do not need internet access. | Should |
| DED-19 | Support an all-in-one installation (Server + Desktop on one machine) for small facilities. | Must |
| DED-20 | Optional secondary Server Node (warm standby) using PostgreSQL streaming replication, with documented manual failover. | Could |

---

## 4. Functional requirements

Priority uses MoSCoW. "Must" items make up the release-1 scope.

### 4.1 Core clinical software

#### 4.1.1 Electronic Health Records (EHR)
| ID | Requirement | Priority |
|---|---|---|
| EHR-01 | Keep a longitudinal record per patient (UHID): demographics, encounters, vitals, allergies, problems/diagnoses (ICD-10/11), medications, orders and results, procedures, immunisations, documents and discharge summaries. | Must |
| EHR-02 | Show a patient timeline across OP, IP, ER, telehealth and health-checkup encounters, filterable by type, department and date. | Must |
| EHR-03 | Show allergy, critical-alert and infection-control flags in a persistent patient banner on every clinical screen. | Must |
| EHR-04 | Attach documents (scans, external reports, consent forms) with type, date and source, stored encrypted-at-rest. | Must |
| EHR-05 | Share records with other providers through HL7 FHIR R4 read APIs (Patient, Encounter, Observation, Condition, AllergyIntolerance, MedicationRequest, DiagnosticReport, DocumentReference), subject to consent. | Must |
| EHR-06 | Record patient consent (treatment, data sharing, telehealth, research) with version, timestamp, witness and revocation. | Must |
| EHR-07 | Provide break-the-glass access to restricted records, with a mandatory reason, time-limited access and a flagged audit entry. | Must |
| EHR-08 | Link ABHA numbers and export discharge summaries/reports as ABDM-compliant FHIR bundles (behind a feature flag). | Should |

#### 4.1.2 Telehealth / Telemedicine
| ID | Requirement | Priority |
|---|---|---|
| TEL-01 | Book telehealth appointments; the patient receives a secure, time-limited join link by SMS/WhatsApp/portal. | Must |
| TEL-02 | Run 1:1 video consultations (WebRTC) between the doctor (Desktop) and the patient (portal), with audio-only fallback and in-session chat. | Must |
| TEL-03 | Provide a virtual waiting room; the doctor admits the patient. | Must |
| TEL-04 | The doctor documents the EMR and e-prescribes during the call; the prescription is shared with the patient afterwards. | Must |
| TEL-05 | Record session metadata (start, end, duration, participants, connection quality). Media is not recorded unless consent is captured. | Must |
| TEL-06 | Configure ICE servers (STUN/TURN) for patients outside the hospital network. | Must |

#### 4.1.3 Remote Patient Monitoring (RPM)
| ID | Requirement | Priority |
|---|---|---|
| RPM-01 | Enrol patients in RPM programmes (hypertension, diabetes, cardiac, post-discharge) with assigned devices and a care team. | Must |
| RPM-02 | Ingest readings (BP, heart rate, SpO₂, glucose, weight, temperature, ECG summary) through an authenticated device/gateway API and FHIR Observation. | Must |
| RPM-03 | Set per-patient thresholds; when a reading breaches one, raise an alert to the care team (in-app, SMS/WhatsApp) and track acknowledgement. | Must |
| RPM-04 | Show trend charts and adherence (days with readings). | Must |
| RPM-05 | Detect device silence (no readings for N hours) and notify. | Should |

#### 4.1.4 E-Prescribing
| ID | Requirement | Priority |
|---|---|---|
| ERX-01 | Doctors prescribe from the drug master (generic + brand, strength, form, route, frequency, duration, instructions) with favourites and templates. | Must |
| ERX-02 | Check allergies, duplicate therapy, drug–drug interactions (configurable interaction table) and maximum doses before signing. | Must |
| ERX-03 | Signing sends the prescription electronically to the OP or IP pharmacy queue; paper prescriptions are not needed for dispensing. | Must |
| ERX-04 | Print or share the prescription (bilingual, doctor registration number, digital signature, QR code for verification). | Must |
| ERX-05 | Support refill authorisations for chronic medication and repeat prescriptions. | Should |
| ERX-06 | Flag narcotic/psychotropic (Schedule H1/X) drugs and require an extra confirmation and register entry. | Must |

#### 4.1.5 Medical Imaging
| ID | Requirement | Priority |
|---|---|---|
| IMG-01 | Radiology orders (X-ray, CT, MRI, USG, mammography, fluoroscopy) with modality worklist and scheduling. | Must |
| IMG-02 | Integrate with PACS through DICOMweb (QIDO-RS/WADO-RS) and DICOM MWL, and open the viewer for a study from the patient record. | Must |
| IMG-03 | Radiologists report with templates, critical-finding flags and verification/sign-off; reports appear in the EHR. | Must |
| IMG-04 | Track TAT (order → acquisition → report) and repeat/reject reasons. | Should |
| IMG-05 | AI-assisted triage hooks: accept AI findings from external engines as preliminary annotations; they are never auto-verified. | Could |

### 4.2 Administrative & management software

#### 4.2.1 Practice Management (PMS)
| ID | Requirement | Priority |
|---|---|---|
| PMS-01 | Doctor schedules (sessions, slot duration, capacity, leave/blocks) per facility and department. | Must |
| PMS-02 | Appointment booking (walk-in, phone, online, telehealth), rescheduling, cancellation and no-show tracking. | Must |
| PMS-03 | Front-desk check-in creates a visit and queue token; the doctor's queue updates in real time. | Must |
| PMS-04 | Basic billing for consultations and procedures at the front desk (see OP Billing). | Must |

#### 4.2.2 Hospital Management System (HMS)
| ID | Requirement | Priority |
|---|---|---|
| HMS-01 | A single integrated application covering all modules, masters, users and facilities (multi-branch). | Must |
| HMS-02 | Role-based home dashboards (administrator, doctor, nurse, front office, billing, pharmacy, lab). | Must |
| HMS-03 | Masters: facilities, departments, specialities, practitioners, services and tariffs, wards/beds, stores, items, payers. | Must |
| HMS-04 | A system configuration centre (numbering formats, print templates, integrations, notification templates, feature flags). | Must |

#### 4.2.3 Medical Billing
| ID | Requirement | Priority |
|---|---|---|
| MB-01 | Capture charges automatically from orders, dispenses, procedures, bed occupancy and visits (charge capture). | Must |
| MB-02 | Price services by tariff plan (general, corporate, insurance/TPA, government schemes) with package pricing. | Must |
| MB-03 | Assign diagnosis/procedure codes (ICD-10, ICD-10-PCS) to encounters for claims. | Must |
| MB-04 | Record payments in cash, card (POS), UPI, net banking, payment gateway, cheque and insurance, with split payments. | Must |
| MB-05 | Support refunds, credit notes, discounts (with approval limits), write-offs and cancellation with reason and approval. | Must |
| MB-06 | Produce GST-compliant invoices (pharmacy, canteen) and exempt healthcare service receipts. | Must |

#### 4.2.4 Healthcare CRM
| ID | Requirement | Priority |
|---|---|---|
| CRM-01 | Manage leads/enquiries (source, interest, status) and convert them to patients or appointments. | Must |
| CRM-02 | Follow-up reminders (post-consultation, vaccination, chronic review, health checkup due) with task assignment. | Must |
| CRM-03 | Run campaigns (SMS/WhatsApp) to consented segments with DLT templates, delivery tracking and opt-out. | Must |
| CRM-04 | Show a patient 360° view (visits, spend, feedback, communications, pending follow-ups). | Should |
| CRM-05 | Track referring doctors and referral sources. | Should |

### 4.3 Specialised & support software

#### 4.3.1 Laboratory Information System (LIS) / Laboratory Management
| ID | Requirement | Priority |
|---|---|---|
| LIS-01 | Test master (parameters, units, method, specimen, container, reference ranges by age/sex, critical ranges, LOINC), panels and profiles. | Must |
| LIS-02 | Order → sample collection → barcode label → accession → receipt in lab → processing → result entry → verification → report. | Must |
| LIS-03 | Barcode-labelled samples; rejection with reason and recollection workflow. | Must |
| LIS-04 | Receive results from analysers (HL7 v2 ORU / ASTM) with auto-validation rules; delta checks against previous results. | Must |
| LIS-05 | Flag and notify critical values; notification is mandatory and documented. | Must |
| LIS-06 | Quality control: QC lots, Levey-Jennings charts, Westgard rules (1-2s, 1-3s, 2-2s, R-4s), QC failure lockout. | Must |
| LIS-07 | Deliver reports as PDF with QR verification, via portal, WhatsApp and e-mail; track TAT. | Must |
| LIS-08 | Outsourced tests to reference labs, with tracking. | Should |

#### 4.3.2 Pharmacy Management (OP & IP)
| ID | Requirement | Priority |
|---|---|---|
| PH-01 | The OP pharmacy queue receives e-prescriptions; the pharmacist dispenses with batch/expiry selection (FEFO, which the server checks for every batch the screen names; a later batch needs the pharmacist's reason, audited; one expiring within 90 days is always refused), substitution (with doctor consent) and counselling notes. | Must |
| PH-02 | OP counter sales (with or without prescription as the schedule allows), GST invoice, returns; batches in expiry order, and none expiring within 90 days, as in PH-01. | Must |
| PH-03 | IP pharmacy: ward indents, patient-wise issue to the IP account (batches in expiry order as in PH-01; an indent or issue with no prescription checked as in ERX-02), returns from wards, and a medication administration record (MAR) feed (no dose charted before its slot's grace period; a dose with no order checked as in ERX-02, its day's total counting the same medicine given in the 24 hours before; an extra dose kept to its order's interval, or, for an order the round schedules, to its doses a day and the spacing of its round times; an order "as directed" kept to the limits it is written with). | Must |
| PH-04 | Stock per pharmacy store, reorder levels, near-expiry and expired stock reports, stock transfer. | Must |
| PH-05 | Prescription refills for chronic patients, with reminders. | Should |
| PH-06 | Schedule H/H1/X registers, narcotics balance tracking. | Must |

#### 4.3.3 Patient Portal
| ID | Requirement | Priority |
|---|---|---|
| PP-01 | Patient login by mobile OTP, also from a link staff send to the registered number by SMS or WhatsApp (the link only sends the code to that number); link family members. | Must |
| PP-02 | View appointments, prescriptions, lab/radiology reports, discharge summaries, bills and receipts, including the receipt for money paid online before any bill; download PDFs. | Must |
| PP-03 | Book, reschedule or cancel appointments online and pay online (payment gateway). | Must |
| PP-04 | Join telehealth consultations. | Must |
| PP-05 | Submit feedback, and request records or refills. | Must |
| PP-06 | Bilingual UI (English, Hindi; extensible). | Should |

### 4.4 Additional hospital modules

| ID | Module | Key requirements | Priority |
|---|---|---|---|
| FO-01..06 | **Front Office** | Quick registration (≤ 60 s, duplicate detection by phone/name/DOB/ABHA), full registration, UHID card/wristband printing, visit creation, queue tokens with display-board feed, enquiries, visitor passes, MLC (medico-legal) flag, photo capture. | Must |
| OA-01..05 | **Online Doctor Appointment** | Public doctor directory (speciality, languages, fees, availability), real-time slot booking, payment at booking or at the hospital, SMS/WhatsApp confirmation and reminders (24 h, 2 h), waitlist. | Must |
| OPB-01..07 | **OP Billing** | Bill consultations/investigations/procedures, pull pending orders for a visit, packages, discounts with approval, multi-mode payments, due collection, refunds, day-end cash closing by counter/cashier. | Must |
| IPB-01..08 | **IP Billing** | Admission advance/deposits, running bill, auto bed/nursing/doctor-visit charges, package vs actuals, interim bills, insurance/patient split, discharge billing clearance, final bill, refund of excess deposit. | Must |
| LAB-* | **Laboratory Management** | See LIS-01..08. | Must |
| OPP-* / IPP-* | **OP / IP Pharmacy** | See PH-01..06. | Must |
| WB-01..06 | **Ward & Bed Management** | Ward/room/bed masters by class (general, semi-private, private, ICU, NICU), live bed board (vacant/occupied/reserved/cleaning/blocked), admission bed allocation, transfers, housekeeping turnaround, occupancy statistics. | Must |
| INS-01..07 | **Insurance Management** | Payers, TPAs, corporate tie-ups, policy verification, pre-authorisation (initial, enhancement, final), claim submission with documents, query/deduction/settlement tracking, receivable ageing. | Must |
| RAD-* | **Radiology** | See IMG-01..05. | Must |
| CAR-01..04 | **Cardiology** | ECG, 2D-Echo, TMT, Holter orders; device upload (PDF/DICOM/SCP-ECG), structured reports, cardiologist sign-off. | Must |
| OT-01..07 | **Operation Theatre** | OT and surgeon calendar, surgery booking, pre-op checklist, WHO surgical safety checklist (sign-in/time-out/sign-out), anaesthesia record, intra-op notes, implants and consumables to the IP bill, OT utilisation. | Must |
| OT-08 | **Operation Theatre: recovery room (PACU)** | Recovery record per surgery after the WHO Sign-out: time in and out, the receiving nurse, the anaesthetist's handover, airway and oxygen, observations at intervals (vital signs, consciousness, pain 0–10, PONV) and the modified Aldrete score; discharge to the ward at 9 or more or on the anaesthetist's override with a reason, to ICU/HDU at any score; the surgery and the patient's journey show the patient in recovery, and the ward has the patient back only after the discharge from recovery. | Must |
| INV-01..08 | **Inventory Management** | Item master (drug, consumable, general, implant), stores, purchase requisition → PO → GRN (batch, expiry, MRP), stock ledger, indents and issues, transfers, reorder, stock audit, vendor master, and ABC/VED/FSN analysis. | Must |
| MRD-01..06 | **Medical Records – ICD integration** | ICD-10/ICD-11 search (local cache and WHO ICD-API), coding at discharge, chart deficiency tracking, record requests and issue/return, retention and archival, disease/morbidity indices. | Must |
| MHC-01..05 | **Master Health Checkup** | Package master (tests, consultations, age/sex rules), package booking, itinerary tracking across departments, consolidated report with doctor summary, corporate health checkups. | Must |
| EMR-01..07 | **EMR – Physician Desktop** | Doctor worklist (queue, appointments, IP rounds, results to review), SOAP notes with templates by speciality, vitals, diagnoses (ICD), orders (lab/rad/procedures), e-prescription, follow-up, referral, voice dictation (AI assistant), previous visit summary. | Must |
| MIS-01..05 | **MIS Reports** | Standard reports (census, revenue by department/doctor/service, collections, pending dues, lab TAT, pharmacy sales, bed occupancy, ALOS, discharges, mortality), date filters, export to Excel/CSV/PDF, scheduled e-mail. | Must |
| CSSD-01..05 | **CSSD** | Instrument set master, requests from departments, receiving soiled items, wash/pack/sterilise cycles (autoclave, ETO, plasma) with batch/load and indicator results, issue with expiry, recall by load. | Must |
| DIET-01..05 | **Dietary** | Diet orders from doctors/dietitians (diet type, restrictions, allergies), ward-wise meal planning, kitchen production lists, delivery tracking, and diet charges to the IP bill. | Must |
| CAN-01..05 | **Canteen** | Menu and pricing, POS billing (staff/patient attendants/visitors), staff credit with payroll deduction, daily sales and stock consumption, and food ordered to the bed: a food-ordering QR code generated for each bed (in bulk, printed as cards for the rooms) that opens the canteen menu on the orderer's phone, with what is delivered charged to the patient's IP bill. | Must |
| AST-01..06 | **Asset Management** | Asset register (tag/barcode, location, custodian), purchase/warranty/AMC/CMC, preventive maintenance schedules, breakdown tickets, calibration records, depreciation, condemnation. | Must |
| PHY-01..04 | **Physiotherapy** | Assessment, treatment plan (modalities, exercises, number of sessions), session scheduling and attendance, progress notes, charges. | Must |
| HR-01..08 | **HRMS** | Employee master, departments/designations, shift rostering, biometric attendance, leave management, payroll (earnings, deductions, PF/ESI/PT/TDS inputs), payslips, credential/licence expiry tracking. | Must |
| BB-01..07 | **Blood Bank** | Donor registration and screening, donation, component separation, TTI testing, inventory by group/component with expiry, cross-match, issue/return, transfusion reaction reporting. | Must |
| DIA-01..05 | **Dialysis** | Dialysis patient enrolment, machine and station master (with sero-status segregation), session scheduling, pre/intra/post parameters, dialyser reuse tracking, and session charges. | Must |
| FB-01..04 | **Feedback** | OP/IP/portal feedback forms (ratings, NPS, comments), QR code at points of care, low-score alerts with complaint escalation and closure, and analytics. | Must |
| DFA-01..05 | **Doctor Fee Accounting** | Revenue-sharing rules per doctor/service/payer (percentage or fixed), fee accrual from bills, deductions, payout statements, TDS, and period close and payout. | Must |
| IRMS-01..06 | **IRMS** | Incident reporting (clinical, medication error, fall, needle-stick, equipment, security), severity grading, investigation/RCA, CAPA tracking, risk register with likelihood × impact scoring, and NABH quality indicators. | Must |
| AIV-01..06 | **AI Voice Assistant** | Push-to-talk voice commands ("open patient UHID 1234", "today's appointments", "book follow-up in 2 weeks"), clinical dictation → structured SOAP note draft + ICD suggestions. The clinician must review everything; nothing is auto-signed. Provider-pluggable, off by default, audited. | Must |
| BI-01..05 | **Managed BI Services** | KPI dashboards (operational, financial, clinical quality), drill-down, KPI definitions catalogue, a read-only reporting replica/extract, scheduled data extracts for external BI tools (Power BI), and data-refresh monitoring. | Must |

---

## 5. Integration requirements

| ID | Integration | Requirement | Priority |
|---|---|---|---|
| INT-SMS | **SMS** | Pluggable providers (MSG91, Twilio, generic HTTP). DLT entity/template IDs per template, OTP, appointment/billing/report notifications, delivery receipts, and outbox retries. | Must |
| INT-TALLY | **Tally** | Push day-book vouchers (sales, receipts, payments, journals for doctor fees) to Tally Prime over its XML HTTP interface (port 9000), with ledger mapping, retry, reconciliation and an export-file fallback. | Must |
| INT-BAR | **Barcode** | Code-128/QR generation for UHID cards, wristbands, sample labels, pharmacy and asset tags. ZPL/TSPL raw printing and scanner input (HID/serial) through Desktop. | Must |
| INT-ICD | **ICD/ICP** | A local ICD-10 catalogue (seeded, or imported from the hospital's licensed WHO ClaML file) plus online lookup through the WHO ICD-API (ICD-11 MMS), and procedure coding (ICD-10-PCS/ICHI) with a local procedure catalogue (seeded, or imported from the CMS ICD-10-PCS order file). | Must |
| INT-BIO | **Biometric** | Staff attendance from biometric terminals (ZKTeco-style push/pull), fingerprint login/verification at workstations through the RD service, and patient identity verification (optional). | Must |
| INT-PACS | **PACS** | DICOMweb QIDO/WADO/STOW, modality worklist, viewer launch URL templates, and study-to-order reconciliation by accession number. | Must |
| INT-WA | **WhatsApp** | WhatsApp Business Cloud API with template messages, document messages (reports, bills), webhook delivery status and opt-in tracking. | Must |
| INT-LAB | **Laboratory equipment** | TCP/IP and serial (via Desktop) interfaces for HL7 v2.x and ASTM E1381/E1394 analysers, uni-/bi-directional (host query), instrument-to-test mapping, and a raw message log. | Must |
| INT-POS | **POS** | Card/UPI POS terminals through a provider adapter (cloud-POS API or local device API): push the amount to the terminal, poll status and reconcile. | Must |
| INT-PG | **Payment gateway** | Razorpay/PayU-style adapter: order creation, hosted checkout, webhook signature verification, payment links over SMS/WhatsApp, refunds and reconciliation. | Must |

Every integration: configurable per facility, credentials encrypted at rest, a "simulator" provider for training/testing, message logs with PHI masking, health status on the dashboard, and outbox-based retries.

---

## 6. User experience requirements

| ID | Requirement |
|---|---|
| UX-01 | Fluent 2 design language (the Windows 11 look), light/dark/high-contrast themes following Windows settings. |
| UX-02 | Keyboard-first operation: global command palette (Ctrl+K), module shortcuts, Enter-to-save, Esc-to-close, and full tab order. |
| UX-03 | Global patient search (UHID, name, phone, ABHA) from anywhere in ≤ 2 keystrokes. |
| UX-04 | A persistent patient context banner on patient screens (name, UHID, age/sex, allergies, alerts, payer). |
| UX-05 | Role-based navigation: users see only the modules they are permitted to use. |
| UX-06 | The common journeys (register → token; book appointment; OP bill + payment; dispense prescription; admit to bed) take at most 3 screens. |
| UX-07 | Consistent page anatomy: header (title, breadcrumbs, primary actions), filters, data table, detail drawer. |
| UX-08 | Inline validation with clear messages. Unsaved-change guards. Destructive actions need confirmation. |
| UX-09 | Print-ready documents (receipts 80 mm/A5, prescriptions, reports A4, labels) with facility letterhead. |
| UX-10 | WCAG 2.2 AA: contrast, focus visibility, screen-reader labels, and target sizes ≥ 24 px. |
| UX-11 | Screen lock after idle (configurable, default 10 minutes) with quick unlock (PIN/biometric), without losing context. |
| UX-12 | Every list has loading skeletons, empty states with a next action, and error states with a retry. |

---

## 7. Non-functional requirements

### 7.1 Security
| ID | Requirement |
|---|---|
| SEC-01 | Authentication: username + password (min 12 chars, breached/common-password deny list, PBKDF2-SHA512 hashing), optional/enforced TOTP MFA per role, and lockout after 5 failures (15-minute lock with exponential backoff). |
| SEC-02 | Short-lived access tokens (≤ 15 min) with rotating refresh tokens (reuse detection revokes the token family) held in `HttpOnly; Secure; SameSite=Strict` cookies. Absolute session limit of 12 hours (one shift). |
| SEC-03 | Granular permission-based authorisation enforced server-side on every endpoint, scoped by facility. Deny by default. |
| SEC-04 | A tamper-evident audit trail (hash-chained) of logins, PHI reads (chart open, report view, print, export), data changes (before/after for sensitive fields), permission changes and break-glass access. It is append-only and kept permanently by default; super administrators may set a period of whole years instead, one asking and another approving, never fewer than 8 years (the period of the books of account whose changes it records; ADR-015). It cannot be edited through the application. Months older than the period are removed only by a purge a second super administrator approves, which exports them and re-anchors the chain first. |
| SEC-05 | Encryption in transit (TLS 1.2+ everywhere, HSTS, certificate pinning in Desktop) and at rest (AES-256-GCM field encryption with a blind index for identifiers such as Aadhaar/ABHA/policy numbers, encrypted backups, encrypted document store). Full-disk encryption of the Server Node is not required (revision 2.2): its physical security takes its place. |
| SEC-06 | OWASP ASVS L2: validate all input server-side, use parameterised queries only, output encoding, strict CSP, security headers, rate limiting (login/OTP/public APIs), anti-automation on the portal, and generic error messages. |
| SEC-07 | Secrets (DB password, integration keys, signing keys) are never in source control. They are stored in DPAPI-protected configuration or environment and rotated through the admin UI. |
| SEC-08 | Only enrolled devices may use privileged staff features. Each device can be revoked. |
| SEC-09 | Desktop hardening: WebView2 limited to the enrolled server origin, context isolation, no arbitrary navigation, native bridge methods allow-listed per origin, and downloads restricted. |
| SEC-10 | Logs never contain PHI or secrets. Structured logging uses redaction. |
| SEC-11 | Dependency and container scanning in CI. Security patches are applied within 30 days (critical: 7 days). |
| SEC-12 | AI features are disabled by default. When enabled they minimise the data sent to the provider (no identifiers), are logged, and require a clinician to review the output. |

### 7.2 Privacy & compliance
PRV-01 The system follows DPDP Act 2023 principles: purpose limitation, consent records, data-principal rights (access, correction and erasure requests where law allows), breach notification support. PRV-02 Retention: medical records at least 3 years for OP and 5 years for IP (or as state rules and NABH require; configurable), MLC records permanently, audit logs permanently by default or for the whole years super administrators set, never fewer than 8 (ADR-015). PRV-03 Minimum necessary: role-scoped field visibility; masked identifiers in lists. PRV-04 Export or transfer of records is itself audited. PRV-05 Consent managers (DPDP Act s.6(7) to (9); Rules 2025 r4): consent artefacts from a consent manager registered with the Board are accepted only when signed by it, recorded with their purpose, data items and validity, honoured as the patient's consent while in force, shown to the patient, and withdrawn at either end with the withdrawal sent to the other. PRV-06 Significant Data Fiduciary duties (s.10; r13): a Data Protection Officer based in India, named on the privacy notice; a register of data protection impact assessments (processing activity, data, purpose, risks, mitigations, review date within twelve months, approved by someone other than its author); the yearly independent data audit; reminders before each review date. PRV-07 Erasure and backups (s.8(7), s.12(3)): the privacy notice and the answer to an erasure request say how long erased data stays in backups; a database restored from a backup made before an erasure has the erasure applied again before it is used. PRV-08 Children (s.9; r10 to r12): for a patient under 18, anything outside health care that needs consent waits for a parent's or lawful guardian's verifiable consent (identity and relationship recorded, verified by a code to the guardian's mobile number or by their identity document); no marketing or targeted campaign ever reaches a child, and no behavioural monitoring of children; the health-care exemption of the Fourth Schedule is documented.

### 7.3 Performance (Medium profile, Server Node on WiFi 6)
PERF-01 95th percentile API latency ≤ 300 ms for reads and ≤ 600 ms for writes at 75 concurrent users. PERF-02 Patient search ≤ 500 ms over 1 million patients. PERF-03 Initial UI load ≤ 3 s on first run and ≤ 1 s when cached. PERF-04 Real-time updates (queue, bed board, critical alerts) reach clients within 2 s. PERF-05 Typical list payloads are paginated and compressed to under 100 KB.

### 7.4 Scalability
SCAL-01 Stateless API nodes (horizontal scale behind a reverse proxy). SCAL-02 Real-time scale-out through a Redis backplane (optional). SCAL-03 A read-replica connection for MIS/BI queries. SCAL-04 Time-partitioned high-volume tables (audit, RPM readings, messages). SCAL-05 Background workers run separately (`--role worker`). SCAL-06 Multi-facility data model (single database, facility-scoped) for hospital chains. SCAL-07 A modular monolith with enforced module boundaries, so modules can be extracted into services later.

### 7.5 Availability & reliability
REL-01 Target 99.5 % availability during hospital operation. Services restart automatically on failure. REL-02 RPO ≤ 24 h with nightly backups (≤ 15 min with WAL archiving enabled), RTO ≤ 4 h on the same hardware. REL-03 Graceful degradation: integration failures never block clinical workflows. REL-04 Optimistic concurrency on all editable records. Conflicts are shown to the user and never silently overwritten.

### 7.6 Maintainability
MNT-01 Every module has a clear owner folder in the server and UI code bases, with automated tests. MNT-02 Code style is enforced (analyzers, ESLint, Prettier) and CI gates on build, tests, lint and vulnerability scan. MNT-03 Database changes are delivered as versioned migrations and applied automatically at start-up (with backup first). MNT-04 Configuration lives in files plus the admin UI, never hard-coded. MNT-05 Architecture Decision Records document the key choices.

### 7.7 Observability
OBS-01 Structured logs (rolling files and Windows Event Log for errors). OBS-02 OpenTelemetry metrics and traces (OTLP export optional). OBS-03 Health endpoints (`/health/live`, `/health/ready`). OBS-04 A correlation ID across client, server and integration logs.

---

## 8. Data requirements (key entities)
Patient, PatientIdentifier, Visit, QueueToken, Appointment, Schedule, Encounter, Vital, Diagnosis, Allergy, ClinicalNote, Order/OrderItem, Prescription/PrescriptionItem, LabSample, LabResult, QcRun, ImagingStudy, RadiologyReport, CardiologyReport, Admission, Ward/Room/Bed, BedTransfer, Surgery, DialysisSession, PhysioPlan/Session, BloodDonor/BloodUnit/CrossMatch, DietOrder, Item/Batch/Stock/StockLedger, PurchaseOrder/GRN, Indent, Asset/MaintenanceTicket, SterilizationLoad, ServiceItem, Tariff, Charge, Bill/BillItem, Payment/Receipt, Refund, Deposit, Payer/TPA/Policy, PreAuthorization, Claim, DoctorShareRule/DoctorPayout, Employee/Attendance/Leave/PayrollRun, Lead/FollowUp/Campaign, Feedback, Incident/Capa/Risk, KPI, AuditEvent, User/Role/Permission/Device, OutboxMessage, IntegrationLog, StoredFile.

---

## 9. Acceptance & traceability
Each requirement ID maps to a module folder in `src/server/Modules/*`, `src/web/apps/staff/src/modules/*` and to automated tests ([TRACEABILITY.md](TRACEABILITY.md) records the mapping and each requirement's status). Release-1 acceptance requires: all "Must" items implemented, and end-to-end journeys passing (register → appointment → consult → lab → pharmacy → bill; admit → bed → charges → discharge bill → insurance claim), with a security checklist (ASVS L2) signed off.

---

## 10. Out of scope for release 1
Native mobile apps (the Portal is a PWA), full ERP accounting (Tally remains the book of accounts), PACS image storage (a third-party PACS is integrated), and fully automated insurance adjudication.

## 11. Assumptions & open questions
| # | Topic | Assumption made | Needs confirmation |
|---|---|---|---|
| A-01 | IRMS | "Incident Reporting & Risk Management System" (NABH quality/safety). | Confirm this is the intended meaning, not e.g. a referral-management system. |
| A-02 | SMS provider | MSG91 adapter + generic HTTP adapter; the DLT registration is the hospital's. | Provider and DLT entity ID. |
| A-03 | Payment gateway | Razorpay-compatible adapter first. | Gateway choice and merchant account. |
| A-04 | POS | Cloud-POS style adapter (push-to-terminal); the vendor-specific SDK is added during onboarding. | Acquirer/terminal model. |
| A-05 | PACS | A DICOMweb-capable PACS is available (e.g. Orthanc, dcm4chee or a vendor PACS). | PACS vendor and endpoints. |
| A-06 | Analysers | HL7 v2.3.1/2.5.1 or ASTM over TCP; serial analysers go through a workstation's Desktop bridge. | Analyser list and protocols. |
| A-07 | Biometric | ZKTeco-compatible attendance terminals; UIDAI RD-service fingerprint readers at desks. | Device models. |
| A-08 | AI provider | Anthropic Claude through the API for text structuring; speech-to-text is pluggable (Windows speech on Desktop, or a cloud/on-prem STT). | Data-processing agreement, enable/disable policy. |
| A-09 | Server connectivity | The Server Node's primary link is a network cable to the hospital's switch where the hospital is cabled, as Nana Hospitals is (revision 2.1); otherwise WiFi. | On a cabled LAN, confirm the server's switch port runs at 1 Gbps and the switches pass client-to-server traffic and mDNS. On WiFi, confirm the WiFi controller/SSID policy allows client-to-server traffic and mDNS. |
