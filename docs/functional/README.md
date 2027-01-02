# HC360 functional guide: every screen, part by part

This guide explains each screen of HyFib HealthCare360 (HC360): what it is for, what it shows, what can be done on it and the rules behind it. The out-patient department (OP), in-patients (IP) and the operation theatre (OT) are covered in full. The guide also covers the rest of the hospital:
- emergency and specialty care;
- diagnostics;
- pharmacy and stores;
- billing and insurance;
- support services and quality;
- HR, analytics and administration.

It describes the staff app as it stood at commit `0cb5989de` (11 December 2026), and it was written from the code:
- the screens and their menu entries (`src/web/apps/staff/src`);
- the server rules behind them (`src/server`);
- the default roles (`docs/security/roles.json`).

Where a screen and the server behave differently, the guide says what actually happens.

## How to read it

Each part opens with **How the work flows**: the process from start to finish, and the statuses a record moves through. One entry per screen follows:

- **Where** is the menu path (section › module › link) or the screen it opens from. **Route** is the screen's address in the app. **Used by** lists the roles that can use it by default, with the permission in `code`.
- **Purpose** says what the screen is for.
- **What it shows** lists the lists, columns, tabs, panels and banners.
- **What you can do** lists the buttons, menus and dialogs, with the permission each one needs.
- **Rules and checks** covers what HC360 refuses or warns about, the limits it applies, and what happens by itself.

Dialogs, tabs and panels follow their screen as sub-entries.

Conventions:

- **Bold** text is a label as it appears on the screen. Text in quotation marks is a message as the screen shows it. *Italics* stand for a value, such as *date* or *number*.
- Roles are the defaults HC360 ships with. An administrator can change them under Administration › Roles and permissions. A menu link the user has no permission for is hidden, not greyed out.
- "As shipped" marks the default value of a setting the hospital can change.
- Keyboard shortcuts are in brackets, for example **Call next patient (F2)**.
- "→ 5. Admission record" points to another screen in the same part. "→ see 03-inpatient.md, Diet orders" points to a screen in another part.

## The parts

| Part | What it covers | Screens |
|---|---|---|
| [00 Getting around](00-getting-around.md) | Sign-in and two-step verification, the menu, search (Ctrl+K), notifications, My account, the lock screen, Home, Tasks | 13 |
| [01 OP front desk](01-op-front-desk.md) | Patients and registration, appointments and doctor schedules, front office, the patient queue, health check-ups | 26 |
| [02 OP doctor's desk](02-op-doctors-desk.md) | The doctor's worklist, the patient chart, the consultation, prescriptions, OP billing, dispensing, video consultations | 13 |
| [03 In-patient](03-inpatient.md) | Census, bed board, admission, transfers, the nursing station, discharge, IP billing, ward indents, diet, antibiotic approvals | 22 |
| [04 Operation theatre](04-operation-theatre.md) | OT calendar, booking, the surgery record, theatres, implant trace, sterile supply (CSSD) | 18 |
| [05 Emergency and specialty care](05-emergency-and-specialty-care.md) | ER board and MLC register, blood bank, dialysis, physiotherapy, termination of pregnancy (MTP), medical records | 38 |
| [06 Diagnostics](06-diagnostics.md) | Laboratory, radiology, cardiology | 25 |
| [07 Pharmacy, stores and finance](07-pharmacy-stores-and-finance.md) | Pharmacy counter and registers, inventory, purchase, billing, GST and Tally, insurance, doctor fees | 54 |
| [08 Support and quality](08-support-and-quality.md) | Ambulance, bio-medical waste, canteen (with food ordered from the beds), housekeeping, linen, mortuary, equipment, CRM, feedback, quality and safety, remote monitoring, the patient portal | 58 |
| [09 People, insights and administration](09-people-insights-admin.md) | HR and payroll, analytics, approvals, administration, hospital setup, privacy, printers | 73 |
| [10 Menu map](10-menu-map.md) | All 263 menu links: route, the roles that see each one, and what each role sees | — |

Parts 00 to 06 describe each screen in detail, with its fields, limits and messages. Parts 07 to 09 are shorter: each screen's purpose, its main actions and its key rules.

To see what one role sees, use the last table of the [menu map](10-menu-map.md#what-each-role-sees).

## End-to-end journeys

Five common paths through the hospital, step by step, with the screen used at each step. The roles shown are the defaults.

### 1. An out-patient visit

| Step | Who | Screen |
|---|---|---|
| Find the patient by UHID, mobile number, ABHA number or name, or register a new patient. The UHID is issued on saving. | Front office | [Find patient](01-op-front-desk.md#1-find-patient), [Register patient](01-op-front-desk.md#2-register-patient) |
| Book an appointment, or take the patient as a walk-in. | Front office | [Book appointment](01-op-front-desk.md#8-book-appointment) |
| Check the patient in. The OP visit opens, the consultation fee waits on it unbilled, and the patient gets a queue token. | Front office | [Today's appointments](01-op-front-desk.md#7-todays-appointments), or **Check in** on the [Patient profile](01-op-front-desk.md#3-patient-profile) |
| Record vital signs. As shipped, the consultation cannot start without them, or a recorded reason they were not taken. | Nurse | [Patient chart](02-op-doctors-desk.md#2-patient-chart) (**Record vitals**) |
| Call the token, start the consultation, write the note, order tests, then sign both the e-prescription and the note. | Doctor | [My worklist](02-op-doctors-desk.md#1-my-worklist), [Consultation](02-op-doctors-desk.md#3-consultation-encounter) |
| Bill the consultation and the tests, and take the payment. | Cashier, Billing | [OP billing](02-op-doctors-desk.md#9-op-billing) |
| Dispense the medicines and bill them on the pharmacy's invoice. | Pharmacist | [Dispensing record](02-op-doctors-desk.md#10-dispensing-record), [Dispense a prescription](02-op-doctors-desk.md#11-dispense-a-prescription) |
| Collect samples and run the tests; scan and report any imaging. | Lab, radiology | Journey 5 below |
| Read and acknowledge the results. | Doctor | [My worklist](02-op-doctors-desk.md#1-my-worklist) (**Results to review**) |
| Remind the patient before the follow-up date. | CRM executive | [Follow-up calls](08-support-and-quality.md#20-follow-up-calls) |

As shipped, a visit is complete only when all six of its out-patient steps are done: check-in, vital signs, consultation, pharmacy, the consultation bill and the pharmacy bill. A video consultation follows the same path on the doctor's side, through [Video consultations](02-op-doctors-desk.md#12-video-consultations) and the [call screen](02-op-doctors-desk.md#13-video-consultation-call-screen).

### 2. An in-patient stay

| Step | Who | Screen |
|---|---|---|
| Advise admission in the OPD or casualty. HC360 keeps no separate admission request. | Doctor | [Consultation](02-op-doctors-desk.md#3-consultation-encounter), [ER board](05-emergency-and-specialty-care.md#1-er-board) |
| Admit the patient: choose a vacant bed, the doctors and the payer. HC360 issues the IP number, prints the admission slip and wristband, and opens the IP account. | Front office, Nurse or Doctor | [Admit patient](03-inpatient.md#3-admit-patient); the [Bed board](03-inpatient.md#2-bed-board) for those who watch the beds |
| Collect the advance. | Cashier, Billing | [Collect IP advance](03-inpatient.md#14-collect-ip-advance) |
| Raise the cashless pre-authorisation for an insured patient. | Insurance desk | [Pre-authorisations](07-pharmacy-stores-and-finance.md#45-pre-authorisations) |
| Ward care: the medication chart and doses (MAR), observations with early-warning scores, notes and handovers. | Nurse | [Nursing station](03-inpatient.md#9-nursing-station) |
| Countersign verbal and telephone orders. | Doctor | [Orders to countersign](03-inpatient.md#10-orders-to-countersign) |
| See the patient on the ward round. | Doctor | [My worklist](02-op-doctors-desk.md#1-my-worklist) (**Ward round**) |
| Get ward medicines from the IP pharmacy. They are charged to the IP account. | Nurse raises, Pharmacist issues | [Ward indents](03-inpatient.md#15-ward-indents), [Ward indent (issue)](03-inpatient.md#16-ward-indent-issue) |
| Order the diet; plan and cook the meals. | Doctor, Nurse, Dietitian; Canteen manager | [Diet orders](03-inpatient.md#18-diet-orders), [Meal plans](03-inpatient.md#19-meal-plans), [Kitchen production](03-inpatient.md#20-kitchen-production) |
| Approve restricted antibiotics. | Pathologist (the stewardship team) | [Antibiotic approvals](03-inpatient.md#22-antibiotic-approvals) |
| Move the patient to another ward; the receiving ward accepts. | Nurse | [Admission record](03-inpatient.md#5-admission-record) (**Transfer**), [Transfer requests](03-inpatient.md#6-transfer-requests) |
| Write and sign the discharge summary. | Doctor | [Discharge summary](03-inpatient.md#11-discharge-summary) |
| Start the discharge. Billing is told, and every bed and nursing day so far is charged. | Doctor or Nurse | [Admission record](03-inpatient.md#5-admission-record) |
| For an insured stay, send the insurer the provisional bill, for an enhancement or the final authorisation. | Billing, Insurance desk | [In-patient account](03-inpatient.md#tab-payer-and-insurance) (**Payer and insurance**) |
| Prepare the final bill, settle the advance and clear the stay. | Billing | [In-patient account](03-inpatient.md#13-in-patient-account) (**Discharge billing**) |
| Complete the discharge. HC360 checks the holds, ends the stay and sends the bed for cleaning. | Doctor or Nurse | [Admission record](03-inpatient.md#5-admission-record) |
| Mark the bed clean; it becomes vacant again. | Nurse | [Housekeeping](03-inpatient.md#7-housekeeping) |
| Submit the insurance claim. | Insurance desk | [Claims](07-pharmacy-stores-and-finance.md#46-claims) |

Bed and nursing days are charged by the midnight census. LAMA, DAMA, referral, abscondence and death are covered under "Other ways a stay ends" in [03 In-patient](03-inpatient.md#how-the-work-flows).

### 3. A planned surgery

| Step | Who | Screen |
|---|---|---|
| Ask for the surgery: a doctor orders a surgery service, or the OT desk books it. | Doctor, OT coordinator | [Consultation](02-op-doctors-desk.md#3-consultation-encounter) (**Orders**), [Book surgery](04-operation-theatre.md#2-book-surgery) |
| Record the patient's consent to the operation and to anaesthesia. | Front office | [Patient profile](01-op-front-desk.md#tab-consents) (**Consents** tab) |
| Give a theatre and a time once the surgeon and anaesthetist are named. HC360 refuses a clash for the theatre, the patient or anyone in the team. | OT coordinator | [OT calendar](04-operation-theatre.md#1-ot-calendar), [Book surgery](04-operation-theatre.md#2-book-surgery) |
| Admit the patient, if not already in a bed. | Front office | [Admit patient](03-inpatient.md#3-admit-patient) |
| Issue the sterile packs. | CSSD technician | [Issue packs](04-operation-theatre.md#15-issue-packs) |
| On the day: the pre-op checklist, WHO Sign-in and Time-out, the incision, WHO Sign-out, then out of theatre and into recovery. OT charges post to the bill as the patient leaves theatre. | Ward and OT nurses, surgeon, anaesthetist | [Surgery record](04-operation-theatre.md#4-surgery-record) (**Day of surgery**) |
| Write the anaesthesia record, the operation note, the implants and consumables used, and the recovery chart. | Anaesthetist, surgeon, OT nurse | [Surgery record](04-operation-theatre.md#4-surgery-record) |
| Return to the ward; the stay continues to discharge. | — | Journey 2 |
| Trace an implant or a sterile pack back to the patient, or recall a lot. | OT coordinator, CSSD technician | [Implant trace](04-operation-theatre.md#6-implant-trace), [Recalls](04-operation-theatre.md#17-recalls) |

### 4. An emergency

| Step | Who | Screen |
|---|---|---|
| Register the patient (**Age only** when the date of birth is unknown) and check them in as **Emergency**, marking a medico-legal case if needed. The case appears on the ER board as **Not triaged**. | Front office | [Register patient](01-op-front-desk.md#2-register-patient), [Patient profile](01-op-front-desk.md#3-patient-profile) |
| Put the patient in a bay and triage them: the ESI level and the vitals. | Nurse | [ER board](05-emergency-and-specialty-care.md#1-er-board) |
| Take the patient (**I am seeing this patient**), then order tests and medicines in the EMR. | Doctor | [ER board](05-emergency-and-specialty-care.md#1-er-board), [Consultation](02-op-doctors-desk.md#3-consultation-encounter) |
| Ask for blood. | Doctor | [Request blood](05-emergency-and-specialty-care.md#5-request-blood) |
| For a medico-legal case: enter it in the MLC register, record within the hour that the police were told, and write the wound certificate. | Doctor | [ER board](05-emergency-and-specialty-care.md#1-er-board) (**Medico-legal** tab), [MLC register](05-emergency-and-specialty-care.md#2-mlc-register) |
| Record where the patient goes: discharged, admitted, referred, left against advice, absconded or died. | Doctor | [ER board](05-emergency-and-specialty-care.md#1-er-board) |
| Admit the patient from casualty (journey 2). For an operation, admit them first, then book it with priority **Emergency** (journey 3). | Front office, OT coordinator | [Admit patient](03-inpatient.md#3-admit-patient), [Book surgery](04-operation-theatre.md#2-book-surgery) |
| Certify a death (MCCD). | Doctor | [Deaths](05-emergency-and-specialty-care.md#36-deaths), [Death certificate](05-emergency-and-specialty-care.md#37-death-certificate) |

### 5. Laboratory and imaging tests

| Step | Who | Screen |
|---|---|---|
| Order the tests from a consultation, the ward or the ER, or create an order for a walk-in patient. | Doctor; Front office, Lab technician | [Consultation](02-op-doctors-desk.md#3-consultation-encounter) (**Orders**), [New lab order](06-diagnostics.md#3-new-lab-order) |
| Out-patients and walk-ins pay before the sample is drawn. | Cashier, Billing | [OP billing](02-op-doctors-desk.md#9-op-billing) |
| Draw and label the tubes. | Lab technician; Nurse on the ward | [Sample collection](06-diagnostics.md#5-sample-collection) |
| Receive the tubes in the lab and reject unfit samples. | Lab technician | [Receive samples](06-diagnostics.md#6-receive-samples) |
| Enter results, or take them from the analysers. | Lab technician | [Result entry](06-diagnostics.md#7-result-entry), [Unmatched analyser results](06-diagnostics.md#8-unmatched-analyser-results) |
| Verify and release the results. Before verifying a critical value, phone it to the doctor and log the call. | Pathologist | [Result entry](06-diagnostics.md#7-result-entry), [Critical call register](06-diagnostics.md#15-critical-call-register) |
| Print or share the report. | Lab staff | [Lab report](06-diagnostics.md#10-lab-report) |
| Imaging: schedule the study, mark the patient arrived and do the scan. For an ultrasound in pregnancy, PCPNDT Form F comes first. | Radiographer | [Imaging worklist](06-diagnostics.md#17-imaging-worklist) |
| Report, sign and release the study. | Radiologist | [Reporting worklist](06-diagnostics.md#18-reporting-worklist), [Imaging study](06-diagnostics.md#19-imaging-study) |
| Read and acknowledge the reports. | Doctor | [My worklist](02-op-doctors-desk.md#1-my-worklist) (**Results to review**) |

## Mismatches found while writing

Reading the code for this guide turned up places where a screen said something the system does not do. Most have been fixed, and the guide describes the fixed screens; one found later is still open. It also found role defaults that leave a task with nobody, which are still open too. All are listed in [REVIEW-NOTES.md](REVIEW-NOTES.md).
