# Out-patient (OP) — doctor's desk, prescriptions, OP billing and dispensing

This part follows an out-patient from the doctor's call to a paid bill and medicines in hand. It covers:
- the doctor's desk in the EMR: the worklist, the patient's chart, the consultation, prescriptions, note templates, order sets, the controlled drug register and the drug safety tables;
- the OP billing counter;
- the pharmacy's dispensing of e-prescriptions;
- video consultations.

Doctors use most of these screens. Nurses record vitals and read charts; front-office, billing and cashier staff run OP billing; pharmacists dispense; the medical records officer reads charts and the controlled drug register.

## How the work flows

### An out-patient visit, from the doctor's call to the follow-up
1. **Before the doctor.** The front desk checks the patient in: the OP visit opens and the patient gets a queue token for the department (→ see 01-op-front-desk.md). The consultation fee, and on a first visit the registration fee, wait on the visit unbilled. The complaint noted at the desk is carried into the consultation.
2. **Vitals.** A nurse records the vital signs from the patient's chart (**Record vitals**, → 2. Patient chart). Where the facility enforces the out-patient steps (the shipped setting), the consultation cannot start until the visit has vitals, or a recorded reason they were not taken (**Vital signs not taken…**, → see 01-op-front-desk.md, Patient profile).
3. **Call.** On **My worklist** the doctor presses **Call next patient (F2)**, or **Call** on a row. The token becomes **Called** and the waiting-area display announces it.
4. **Start.** **Start** on the patient's row opens the consultation. In one step the doctor's note starts, the visit starts and the token goes **In service**.
5. **Consult.** The doctor writes the complaint and history (a note template can pre-fill them), records or reviews the vitals, writes the examination, assessment and plan, and adds ICD-10 diagnoses. Where AI is switched on, **Dictate with AI** can draft the note for the doctor to check.
6. **Orders.** The doctor adds tests and procedures (one by one, from favourites, from the template or from an order set) and presses **Place order**. Tests and procedures are charged to the visit as soon as they are ordered, ready for the cashier. Each line goes straight to its department:
   - lab, imaging and cardiology tests to Diagnostics (→ see 06-diagnostics.md);
   - surgery to the OT list (→ see 04-operation-theatre.md);
   - physiotherapy and blood to their departments (→ see 05-emergency-and-specialty-care.md).
7. **Prescription.** The doctor writes the e-prescription, presses **Check safety**, settles any alerts and presses **Sign prescription**. The prescription appears at once in the pharmacy's **Dispensing record**; for an out-patient its PDF can also go to the patient on WhatsApp.
8. **Follow-up and referral.** The doctor sets the follow-up date and advice, and refers to another department, doctor or hospital if needed.
9. **Sign.** **Sign encounter** locks the note. Signing books the follow-up reminder (→ see 08-support-and-quality.md, Follow-up calls) and notifies a referred doctor.
10. **Finish.** Back on the worklist, **Finish** frees the queue for the next patient. Where steps are enforced, **Finish** needs the consultation's outcome: a signed prescription for the visit, or **No medicines prescribed…** recorded on the patient profile (→ see 01-op-front-desk.md, Patient profile).
11. **Bill.** The cashier opens the visit in **OP billing**, bills the waiting services (consultation, tests, procedures), collects the payment and prints the receipt.
12. **Medicines.** The pharmacist opens the prescription from the **Dispensing record**, picks the batches, bills the medicines on the pharmacy's own invoice, takes the payment and hands them over with labels.
13. **Tests.** Lab, imaging and cardiology do the work and release the reports (→ see 06-diagnostics.md).
14. **Results.** Released reports appear under **Results to review** on the worklist and on the home dashboard, critical ones first. The doctor reads each one and presses **Acknowledge**.
15. **Follow-up.** CRM reminds the patient before the follow-up date (→ see 08-support-and-quality.md, Follow-up calls). At the next visit the consultation's **Previous visit** panel shows what was found and prescribed last time.

The visit is complete when all its out-patient steps are done (→ see 01-op-front-desk.md).

### A video consultation
1. The front desk books a video appointment (→ see 01-op-front-desk.md, Book appointment), or staff create one on **Video consultations**. The patient gets a join link by SMS or WhatsApp.
2. The patient opens the link, or the patient portal (→ see 08-support-and-quality.md, Video consultations), and waits in the virtual waiting room.
3. The doctor joins, records the patient's consent to a video consultation if none is on file, and presses **Admit**. The first admit starts the consultation: a Telehealth visit opens and the teleconsultation fee goes to the cashier.
4. After **End consultation** the doctor writes the note and the e-prescription in the EMR as a **Teleconsultation** encounter. Telemedicine rules limit what can be prescribed (→ 3. Consultation, Section: Prescription).

### Status lifecycles
- **Queue token:** **Waiting** → **Called** → **In service** → **Completed**. Side exits: **Skipped**, **No show**, **Cancelled** (→ see 01-op-front-desk.md).
- **Out-patient steps of a visit:** Check-in → Vital signs → Consultation → Pharmacy → Consultation bill → Pharmacy bill. Screens show **Next: *step*** or **All steps done**, with **Steps enforced** or **Steps advisory**.
- **Consultation (encounter):** **Not signed** → **Signed** → **Signed, amended**. An amendment by a doctor other than the note's author waits for approval before it applies.
- **Order:** **Active** → **Completed**, or **Cancelled**. Each line: **Pending** → **In progress** → **Completed**; side exit **Cancelled**.
- **Prescription:** **Draft** → **Signed** → **Cancelled**. A draft can also be cancelled (discarded). **Repeat** makes a new draft; a refill makes a new signed prescription.
- **Dispensing record entry:** **Waiting** → **Partially dispensed** → **Dispensed**. Side exits: closed early (**Dispensed** if anything was given, otherwise **Cancelled**); **Cancelled** when the doctor cancels the prescription.
- **OP bill:** **Draft** → **Unpaid** → **Partly paid** → **Paid**. Side exits: a draft can be discarded; a final bill can be **Cancelled**, then **Cancelled, refunded** once the money is returned.
- **Video consultation:** **Scheduled** → **Patient waiting** → **In progress** → **Completed**. Side exits: **Cancelled**; **Missed** (set automatically an hour after the booked end).

## Screens

### 1. My worklist
**Where:** Clinical › Doctor's desk › My worklist (also the home shortcut **My patients**) · **Route:** `/emr` · **Used by:** Doctor, Nurse, MRD officer (`clinical.emr.read`); calling and finishing tokens need `queue.manage` (Doctor, Nurse, Front office); starting a consultation needs `clinical.emr.write` (Doctor)

**Purpose.** The doctor's day in one place: the department queue, the day's appointments, the in-patients on the ward round, and the unfinished work (results to read, unsigned notes, draft prescriptions, chart deficiencies).

**What it shows.**
- Title **My worklist** and a summary line: the date (or Today), how many are waiting, the in-patients still to see ("x of y in-patients to see", or "all y in-patients seen"), the results to review, and the reminder "F2 calls the next patient".
- Filters:
  - **Open a patient's chart** — find any patient and open their chart;
  - **Date** — up to today;
  - **Department** — **My department** by default;
  - **Doctor** — **Me** for a user linked to a doctor record, otherwise **All doctors**.
- Tabs **Queue (n)**, **Appointments (n)** and **Ward round (n)**. Ward round appears only with `inpatient.admissions.read`.
- Side lists:
  - **Results to review (n)** — "Critical first. Acknowledge after reading." Each shows the report title, a **Critical** badge where it applies, the patient, UHID and how long ago it was released. Empty: "Nothing to review."
  - **Unsigned encounters (n)** — patient, UHID, when it started and the complaint. Empty: "All encounters are signed."
  - **Draft prescriptions (n)** — "Not yet sent to the pharmacy" (only when there are any).
  - **Unsigned notes (n)** (only when there are any).
  - **Chart deficiencies (n)** — "Raised by medical records; complete them in the chart" (only when there are any): the kind of deficiency, a description and the due date.
- Restricted (VIP) and confidential patients show as "Restricted patient", without clinical text; the token, UHID and safety flags stay visible.

**What you can do.**
- **Call next patient (F2)** — calls the next waiting token of the chosen department (`queue.manage`; today only; a department must be chosen). With no one waiting: "No one is waiting — New check-ins appear here automatically."
- **Hand over…** — hands your patients to a covering doctor (users linked to a doctor record) → Dialog: Hand over my patients.
- Click a result → Dialog: Result review.
- Click an unsigned encounter → its consultation (→ 3. Consultation); a draft prescription → the prescription (→ 4. Prescription); an unsigned note → the chart's **Notes** tab.
- On a chart deficiency: **Done** (`clinical.emr.write`) tells medical records it has been put right ("Marked as done — Medical records will review the chart.", → see 05-emergency-and-specialty-care.md, Medical records); **Open chart**.

**Rules and checks.**
- The queue updates by itself as the front desk checks patients in.
- A doctor works in their own note. **Start** or **Continue** opens the doctor's own note for the visit; a colleague's open note on the same visit stays theirs. A visit can have one open note per doctor.
- Opening a restricted patient's chart asks for emergency access (→ 2. Patient chart, Panel: Restricted record).

#### Tab: Queue
- Caption: "In service first, then called, then waiting by priority."
- Columns:
  - **Token**;
  - **Patient** — name, age and sex, UHID; on a line under them, badges **Allergy**, **Alert** (a critical alert), **Restricted**, **Confidential**, the priority (Emergency in red, Priority in amber) and **Follow-up**;
  - **Reason**;
  - **Waiting** — minutes, in red from 45 minutes; the time the token was issued once it has been called;
  - **Status** — **Note open** or **Note signed** once a note exists, otherwise the token status (Waiting, Called, In service, Completed, Skipped, No show, Cancelled).
- Row actions:
  - **Call** (`queue.manage`; waiting tokens) — "Call to the room".
  - **Start** / **Continue** (`clinical.emr.write`; not for Completed, Cancelled or No-show tokens) — starts or reopens the doctor's note on the visit. If the doctor already has an unsigned note for it: "Continuing the open encounter — An unsigned encounter already exists for this visit." A failure shows "Could not start the encounter".
  - **Open note** (`clinical.emr.write`; a finished token with a note).
  - **Finish** (`queue.manage`; In service) — "Consultation over: free the queue for the next patient".
  - Clicking the row opens the patient's chart.
- Where steps are enforced, the first **Start** on a visit is refused until the vitals are in ("The consultation cannot start yet. Vitals: …"), and **Finish** until the consultation's outcome is recorded ("The consultation cannot be finished yet. …").
- Empty: "No one in your queue yet" (or "No queue on this day") — "Checked-in patients for your department appear here automatically. Use the patient finder above to open any chart."

#### Tab: Appointments
- A summary such as "9 appointments: 4 to come, 3 arrived, 2 seen, 1 did not come" (parts with nothing are left out; "No appointments").
- Columns:
  - **Time** — with a **Video** badge for a video booking, and **Late** when the patient has not arrived 15 minutes after the slot (today only);
  - **Patient** (with **Follow-up**);
  - **Reason**;
  - **Doctor** (only when no doctor is chosen);
  - **Status** — Booked, Confirmed, Arrived · *token*, With the doctor · *token*, Seen, Did not come; with "Note open" or "Note signed".
- Row actions:
  - **Start** / **Continue** once the patient has arrived (checked in with a visit);
  - **Open note** once seen;
  - **Video** on a video booking (today, while video consultations are switched on, not a no-show) — opens the **Video consultations** list (→ 12. Video consultations), not this patient's call. With video consultations switched off, a video booking is seen like any other.
- Cancelled and moved bookings are not listed.
- Empty: "No appointments today" — "Booked consultations appear here in slot order. Walk-in patients are in the queue."

#### Tab: Ward round
- A summary such as "8 in-patients: 3 not seen today, 1 needs attention now, 2 with results to review".
- More than 200 in-patients come 200 at a time: "Showing *n* of *N* in-patients, the first admitted first. The counts above are of those shown." **Show more patients** adds the next 200. The number on the tab counts them all.
- **Order**: **Ward and bed**, or **Most urgent first** — emergency early-warning scores, open escalations, critical vitals and critical results first; then urgent scores and abnormal vitals; then results waiting and patients not yet seen today.
- When the date is not today: "The ward round always shows the patients in hospital now, and who has been seen today."
- Columns:
  - **Bed** — the bed (or **No bed**), the ward, **Critical care**;
  - **Patient** — badges **MLC**, **Discharge in progress** and **Cross-consult** ("Admitted under *doctor*. You have seen this patient during the stay."); a line with the day of the stay (or "Admitted today"), the provisional diagnosis and the expected date of going home;
  - **Today** (**Today (any doctor)** in the department view) — "Seen at *time*" or "Not seen today"; the early-warning score (NEWS2, PEWS or MEWS, "· escalated"); **Vitals critical** or **Vitals abnormal** (the flags on hover); **Critical result** or "n results to review"; when the last note and vitals were recorded ("No note this stay", "no vitals this stay").
- **Record visit** (`nursing.chart`; today) records the doctor's ward visit: "The visit is charged to the in-patient bill" (→ see 03-inpatient.md, Admission record). Clicking a row opens the chart.
- Empty: "No in-patients under your care" or "No in-patients in this department". With neither a department nor a doctor chosen: "Choose a department or a doctor above to see their in-patients."

#### Dialog: Result review
- Title: the report's title. Badges **Critical** and the kind (Laboratory, Radiology, Cardiology); the patient, UHID and "Released *date*".
- For a critical result: "Critical findings — Act on this report and record what you did."
- The report itself:
  - lab — a **Results** table (Test; Result with its flag, such as Low, High, Critical low, Critical high, Abnormal; Reference), with print and PDF;
  - radiology — the report, with the images or the PACS viewer for staff with `radiology.images.view` (otherwise "The images are not in HC360 yet.");
  - cardiology — the report, with buttons to open the recordings in PACS.
- Fields:
  - **You cover this patient because** (required, at least 10 characters) — asked only for a critical lab result the doctor did not order; hint "…for example, on call for ward 4 tonight."
  - **Note (optional)** (up to 500 characters) — "For example: patient informed, treatment changed".
- Buttons: **Open chart**; **Full report** (lab, → see 06-diagnostics.md, Lab report); **Open study** (imaging or cardiology, → see 06-diagnostics.md); **Close**; **Acknowledge** (`clinical.emr.write`) — "Result acknowledged".
- When the report cannot be shown: "This patient's record is restricted. Open the chart and ask for access to read the report."; "This report cannot be opened here. It may be from another facility, or have been withdrawn; check with the *department* department."; "You may not open lab reports. Ask the lab department for this one."

#### Dialog: Hand over my patients
- "The covering doctor may acknowledge the critical results you ordered until the handover ends. It is recorded on each result they acknowledge."
- Fields: **Covering doctor** (required); **Until** (required; "Up to 7 days"; 12 hours from now by default); **Note** (up to 500 characters).
- **Handovers now** lists the current handovers ("*from* → *to*, until …"), each with **End**.
- Buttons **Close** and **Hand over** — "Handed over — *doctor* covers your patients until …".
- While the handover lasts, the covering doctor may also write and sign the absent doctor's open notes.

### 2. Patient chart
**Where:** opened from My worklist (a row, **Open a patient's chart**, **Open chart** on a deficiency), the consultation (**Open full chart**), the patient profile (**Open clinical chart**, → see 01-op-front-desk.md, Patient profile), result review, a video consultation (**Open chart**), the **Chart** link on a prescription, and the medical-records and approval screens; it has no menu link of its own · **Route:** `/emr/patients/$patientId` · **Used by:** Doctor, Nurse, MRD officer (`clinical.emr.read`); each recording action needs its own permission, noted against it

**Purpose.** The patient's whole clinical record — out-patient, in-patient, emergency, teleconsultation and health check-up, from every facility — with a safety banner, a one-screen summary and a tab for each part of the record.

**What it shows.**
- The patient banner (→ Panel: Patient banner) and the chart summary (→ Panel: Chart summary).
- When a consultation is still open: "An encounter from *date, time* (*doctor*) is not signed yet." with **Continue it**.
- "N results are waiting for the doctor's review." with **Open worklist**.
- Fourteen tabs: **Timeline** (opens first), **Encounters**, **Vitals**, **Allergies**, **Alerts**, **Diagnoses**, **Notes**, **Procedures**, **Immunisations**, **Orders**, **Prescriptions**, **Documents**, **Consents**, **Admissions**. The chosen tab and the timeline filters are kept when the page is reloaded or its link is shared.

**What you can do.**
- **Start encounter** (Doctor, `clinical.emr.write`; not for a deceased patient) → Dialog: Start encounter.
- **Record vitals** (Doctor, Nurse; `clinical.vitals.record`) → the vitals form (→ Tab: Vitals).
- More actions (…): **Record allergy** (`clinical.allergies.manage`), **Add patient alert** (`clinical.alerts.manage`), **Patient profile** (→ see 01-op-front-desk.md, Patient profile).

**Rules and checks.**
- A restricted (VIP) record, or a sensitive category the user's role does not cover (HIV, mental health, MTP, sexual violence), shows the **Restricted record** panel instead of the chart (→ Panel: Restricted record).
- Every opening of the chart, and each tab's data, is recorded as an access to the record.
- The banner and summary refresh by themselves when anyone records an allergy, an alert or vitals.
- Buttons the user may not use are hidden.

#### Panel: Patient banner
- Photo or initials, name, **UHID**, age and sex, blood group, and the category when it is not General.
- **Restricted** ("Restricted record — access is audited") and **Deceased** badges.
- "Payer: *type* · *payer*" from the open visit, or "Last payer: …".
- Allergies:
  - red **Allergies:** with the list, and the severity for severe reactions and anaphylaxis, e.g. "(anaphylaxis)";
  - green **No known allergies** only when a clinician has recorded that;
  - amber **Allergies not recorded** otherwise.
- Alerts as badges: red for critical, amber for warnings, light for information.
- The same banner heads the consultation, prescription and discharge summary pages. Dispensing and video consultations show the same allergy and alert badges ("Checking allergies…", "Allergies and alerts hidden: restricted record"). Staff without `clinical.flags.read` (front office, billing, insurance, CRM) see the patient's identity only.

#### Panel: Restricted record (emergency access)
- "Access to this patient's clinical record is restricted…". The user's name, reason and the screens opened are recorded.
- **Request emergency access** (Doctor, Nurse; `patients.break_glass`): **Reason for emergency access** (required, at least 15 characters) → "Emergency access granted — Until *time*. This access is recorded."
- Access lasts 30 minutes and is audited as critical. The staff who read the audit log (hospital administrator, quality manager) are notified: "Emergency access to a restricted record".
- Others read: "Ask the treating doctor or the duty medical officer to open this record."
- The same panel guards the prescription and discharge summary pages.

#### Panel: Chart summary
- **Alerts and allergies** — alerts in force (with "Until *date*") and active allergies (type, severity, reaction); "No active alerts.", "No known allergies." or "Allergies have not been recorded yet."; **Manage** opens the Allergies tab.
- **Active problems** — ICD-10 code and title, "Chronic" or the diagnosis type, "since *date*"; **All diagnoses**.
- **Current medicines (n)** — up to 8, then "and N more": medicine and strength with an **H1**/**X** badge, dose, frequency, until when, the prescriber and prescription number; **Prescriptions**.
- **Latest vitals** — BP, Pulse, SpO₂, Temp (°C and °F), RR, Glucose, Pain, GCS, Weight · BMI, "Recorded *ago* (*date*)"; flags ↑ ↓ ‼ with the reason on hover, critical values in red. "No vitals recorded yet." with **Record vitals**; **Trends**.
- **Recent encounters** — the last 5, with **Unsigned**, **Signed** or **Amended**, the type, department, doctor and diagnoses (or complaint); a click opens the consultation.

#### Tab: Timeline
- Buttons to show only some kinds of entry: Encounters, Vitals, Diagnoses, Prescriptions, Orders, Results, Procedures, Notes, Immunisations, Documents, Discharge summaries (none pressed shows all).
- Filters: **Kind of care** (OP, IP, ER, Telehealth, Check-up), **From** and **To** (not in the future), **Department**; **Clear filters**.
- Entries newest first, grouped by day, 30 at a time: time, title (e.g. "OP consultation"), a two-line summary, **Unsigned** on an open consultation and **Critical** on a critical result.
- A click opens the entry:
  - a consultation, or anything made in one (vitals, diagnosis, prescription, order, note), opens that consultation;
  - procedures, immunisations and documents open their tab; discharge summaries open the Admissions tab;
  - a **Result** opens its released report in a dialog (values and flags with reference ranges, or the signed imaging or cardiology report, with print, PDF and images) for staff who may read that kind of report (`lab.orders.read`, `radiology.studies.read`, `cardiology.studies.read`); others go to the Orders tab.
- Filtering by kind of care or department keeps only the entries of matching consultations. A result from another facility opens only there.
- Empty: "No clinical history yet" or "Nothing matches these filters".

#### Tab: Encounters
- 15 per page: **Date**, **Type** (Out-patient (OP), In-patient, Emergency, Teleconsultation, Health check-up), **Department**, **Doctor**, **Complaint / diagnosis**, **Status** (Unsigned, Signed, Amended). A row opens the consultation.

#### Tab: Vitals
- **Record vitals**.
- **Trend** chart of blood pressure, pulse, SpO₂, temperature, respiratory rate, blood glucose, weight and pain score: the last 100 readings, adult ranges dashed; shown from the second recording.
- Table, 20 per page: Recorded, BP, Pulse, SpO₂ (with O₂), Temperature (°C/°F), RR, Weight/BMI, Glucose, Pain, Notes.
- **Mark as entered in error** ("What was wrong"): the set stays in the audit trail but leaves the summaries.
- The **Record vitals** form:
  - **Temperature** with **Unit** °F (default) or °C (the value converts); **Pulse**; **Blood pressure (mmHg)** systolic and diastolic; **SpO₂** with **On oxygen**; **Respiratory rate**; **Weight**; **Height**; **BMI (calculated)** ("Asian-Indian cut-offs: 23 overweight, 25 obese"); **Blood glucose** with **Taken** (Random, Fasting, After food); **Pain score** (0–10); **GCS**; **Recorded at** (blank = now); **Notes**.
  - At least one measurement is needed. Impossible values are refused (for example a pulse outside 20–300, a temperature outside 77–113 °F, SpO₂ outside 30–100), and the diastolic must be below the systolic.
  - Values are checked against the usual range for the patient's age as you type ("Checking ranges…"): abnormal in amber, critical in red with a red **Critical** bar. After saving critical values: "Critical values recorded … The treating doctor has been notified."
  - **Record vitals** (or Enter) saves.
- A set recorded from the chart belongs to no consultation. It counts for the patient's open OP visit or teleconsultation of the day when there is exactly one — this is how a nurse's vitals complete the visit's Vital signs step.

#### Tab: Allergies
- **Record allergy**; **Record no known allergies** (only while nothing is recorded or active); **Show inactive and resolved**.
- After **Record no known allergies** (it asks you to confirm the patient or family was asked; refused while an allergy is active): "No known allergies — Recorded by *name* on *date*. Recording an allergy replaces this statement."
- Table: Allergen, Type, Severity, Reaction, Since, Status (Active, Inactive, Resolved, Entered in error; "Change asked for approval: …" while a change waits), Recorded.
- **Record allergy**: **Allergen** (required; a generic drug or a class such as Penicillins), **Type** (Drug, Food, Environmental, Other), **Severity** (Mild, Moderate, Severe, Anaphylaxis), **Reaction**, **Since**, **Notes**. It applies at once to the banner and to the prescribing checks. A duplicate is refused ("This allergy is already recorded…") with **Open it**.
- Editing (click a row; `clinical.allergies.manage`): **Severity**, **Reaction**, **Notes**, **Status** (Active; Inactive (no longer relevant); Resolved (tolerates it now); Entered in error), and **Reason** (required unless the status is Active).
- A higher severity, a reactivation, or a new reaction or note is saved at once. Taking an allergy out of the safety checks, or lowering its severity (with **Why the severity is lower**), becomes **Ask for approval**: a second prescriber (`clinical.prescriptions.sign`, not the person who asked) approves it (→ see 09-people-insights-admin.md, Approvals). Meanwhile the row reads "Waiting for approval … Open the request". An entry marked in error cannot change again.

#### Tab: Alerts
- **Add alert**; **Show history**.
- Table: Alert, Level (Critical, Warning, Info), Since, Until, Status (Active, Expired, Inactive with the reason).
- **Add alert**:
  - **Alert** — Do not resuscitate (DNR) (doctors only, `clinical.encounters.sign`), Fall risk, Isolation precautions, Infection control, Pregnant, Other alert;
  - **Title** (required for Other); **Details** (required for infection control: the organism);
  - **Banner colour** — Critical, Warning, Information (DNR, isolation and infection control default to red);
  - **Until (optional)**; **Delivered on** (Pregnant only; within the last 6 weeks).
- **Deactivate** asks for a reason.
- A DNR alert has no end date. To remove it a doctor uses **Ask to take off**, and it stays until a second doctor approves ("Asked to take off by *name*: waiting for a second doctor").
- Pregnant: **Until** is the expected date of delivery; the patient's early-warning score uses MEWS, and the postnatal chart applies for 6 weeks after delivery. Refused for a male patient.

#### Tab: Diagnoses
- **Problem list only (active and chronic)** — on by default.
- Table: ICD-10, Diagnosis ("· primary"), Type (Provisional, Final, Differential), Status (Active, Chronic, Resolved), Since, Resolved, Recorded.
- Doctors change the status from the row menu: **Mark active**, **Mark chronic**, **Mark resolved**.
- Diagnoses are added only in a consultation. One on another doctor's unsigned consultation can be changed only by that doctor or a doctor covering for them.

#### Tab: Notes
- **Write note** (Doctor) — a note written here belongs to no consultation.
- The note composer: **Note type** (Progress note, Procedure note, Referral letter, Counselling note, Other note), **Title** (optional), **Note** (required, up to 20,000 characters), **Insert template** (Progress note (SOAP), Procedure note, Counselling note, Referral letter), **Dictate** (HC360 Desktop only), **Save note**. Unsaved text is kept on the computer and offered back (**Restore it** / **Discard**).
- List, 20 per page: title, type, **Signed *date*** or **Not signed**, author, time and text; addenda indented under their note.
- Actions:
  - **Edit** your own unsigned note (**Save changes**);
  - **Sign** your own unsigned note (`clinical.encounters.sign`) — it is then locked;
  - **Addendum** on a signed note (`clinical.emr.write`), signed separately;
  - ABDM actions on signed notes other than addenda and counselling notes (→ Panel: ABDM record actions).

#### Tab: Procedures
- **Record procedure** (Doctor); **Show entries marked in error**.
- Table: Done at, Procedure (code, description, side, site, outcome), Done by, From (Chart or Operation theatre), Status (Entered in error, Corrected). Row actions **Correct** and **Mark as entered in error** ("What was wrong").
- **Record procedure**: **Procedure code (ICD-10-PCS)** (optional), **Procedure** (required without a code), **Done at** (required, not in the future), **Side** (Not applicable, Left, Right, Both sides), **Site**, **Done by** (blank = you), **Outcome**, **Notes**.
- A coded termination of pregnancy or ECT moves the patient's record into the MTP or mental-health sensitive category.

#### Tab: Immunisations
- **Record immunisation** (Doctor, Nurse; `clinical.immunizations.record`); **Show entries marked in error**.
- Table: Given on, Vaccine and dose number, Batch/expiry, Where (This hospital, or Elsewhere (card)), Next due, Status (entries in error struck through).
- **Record immunisation**: **Given elsewhere (copied from a vaccination card)**; **Vaccine** (required); **Dose number** (1–10); **Given on** (required, not in the future); **Card code** (fills in the name and route); **Route** (IM by default); **Site**; **Batch number** and **Batch expiry** (required for doses given here); **Manufacturer**; **Given by**; **Next dose due** (after this dose); **Notes**.
- An expired batch is refused ("Report it as an incident instead."). **Mark as entered in error**. ABDM actions only for doses given here.

#### Tab: Orders
- **Order tests** (Doctor) opens the **New order** composer: "Orders placed here are not linked to an encounter. Prefer ordering from the encounter." It works as in the consultation (→ 3. Consultation, Section: Orders); **Close composer**.
- **Status** filter: All, Active, Completed, Cancelled.
- The order cards are the same as in the consultation, with **Cancel pending**, **Cancel this line**, **Mark as done**, **View report**, **View referral** and **View blood request**.

#### Tab: Prescriptions
- **Current medications (n)** — lines signed in the last year, at any facility, whose course has not ended: Medicine (H1/X badge, generic name), Dose, Course, Prescribed by (with the prescription number).
- **All prescriptions**, drafts included (→ 3. Consultation, List: Prescriptions).

#### Tab: Documents
- A read-only list (Title, Type, Document date, Added, Source); a row opens the document. Documents are added on the patient profile (→ see 01-op-front-desk.md, Patient profile). Without access: "Documents are not available to you".

#### Tab: Consents
- The consents panel of the patient profile (→ see 01-op-front-desk.md, Patient profile): the WhatsApp opt-in (**Record WhatsApp opt-in**); **Record consent** and **Withdraw** (Doctor, Nurse, Front office; `patients.consents`); columns Consent, Decision (Given, Refused, Withdrawn), Recorded, Signed by (witness), Version.

#### Tab: Admissions
- Needs `inpatient.admissions.read`; otherwise "Admissions are not available to you".
- Table: Admission no., Admitted, Discharged, Ward, Consultant, Stay (days), Status.
- A row, or **Discharge summary**, opens the stay's discharge summary (→ see 03-inpatient.md, Discharge summary).

#### Dialog: Start encounter
- **Type** (Out-patient (OP), Emergency, In-patient, Teleconsultation, Health check-up); **Department** (blank = your own); **Admission** (In-patient only; required; a current stay); **Treating doctor** (only for an account not linked to a doctor — a scribe, or a nurse writing for a doctor — and then required); **Template**; **Chief complaint** (optional).
- **Start** opens the new consultation (→ 3. Consultation).
- A doctor always starts in their own name ("A doctor starts an encounter in their own name. Leave the treating doctor out, or ask that doctor to start it.").
- A consultation started here is not tied to the patient's OP visit or queue token. For a checked-in patient, start from My worklist instead.

#### Panel: ABDM record actions
- On a signed consultation (not in-patient), a signed prescription, a signed note and an immunisation given here:
  - **Download ABDM record** — the record as a FHIR file;
  - **Link to patient's ABHA** (confirm with **Link**) — sends the record to the patient's ABHA address and PHR app.
- Within about 2 minutes: "Linked to the patient's ABHA", "ABDM did not link the record" or "ABDM has not answered yet". Failed links are retried from the patient profile's **ABDM records** (→ see 01-op-front-desk.md, Patient profile).
- Shown only while the **ABDM health records** feature is switched on (off as shipped; → see 09-people-insights-admin.md) and to users with `abdm.export` (the MRD officer, as shipped).

### 3. Consultation (encounter)
**Where:** opened from My worklist (**Start**, **Continue**, **Open note**, **Unsigned encounters**) and from the chart (**Start encounter**, **Continue it**, the Encounters and Timeline tabs, **Recent encounters**) · **Route:** `/emr/encounters/$encounterId` · **Used by:** Doctor writes and signs (`clinical.emr.write`, `clinical.encounters.sign`); Nurse and MRD officer read (`clinical.emr.read`); Doctor and Nurse record vitals here (`clinical.vitals.record`)

**Purpose.** The doctor's note of one consultation, and everything done in it: complaint and history, vitals, examination, diagnoses, orders, the e-prescription, clinical notes, follow-up and referral, then signing and printing.

**What it shows.**
- The patient banner (→ 2. Patient chart, Panel: Patient banner).
- A header with the encounter type as its heading (**Out-patient (OP)**, **In-patient**, **Emergency**, **Teleconsultation**, **Health check-up**); the start date and time, doctor and department; the status **Not signed**, **Signed** or **Signed, amended**; "Signed *date*"; and **Open full chart**.
- For an OP visit, the out-patient steps strip: **Next: *step*** or **All steps done**, **Steps enforced** or **Steps advisory**, and the steps still outstanding.
- The **Previous visit** panel (→ Panel: Previous visit).
- Eight sections, in this order, each reached with Alt+1 to Alt+8 (and, on wide screens, from a list on the right): **Complaint and history**, **Vitals**, **Examination and plan**, **Diagnoses (n)**, **Orders**, **Prescription**, **Clinical notes**, **Follow-up and referral**. An amended note also shows **Amendment history (n)**.
- Banners:
  - another doctor's note — "This note is *doctor*'s — Its doctor writes and signs it, or a doctor covering for them: on the same stay's care team, on a handover, or for a resident's note the consultant the patient is under. Your own findings go in a note of your own." with **Start my own note**;
  - a scribe's view — "You write this note for *doctor*, who signs it.";
  - "Unsaved changes to this note from *time* were found on this computer." with **Restore them** / **Discard**;
  - "This encounter was changed in another window — Your text is kept on this screen. Save again to replace the other version.";
  - "Some codes from the AI draft were not added" with **Go to Diagnoses** / **Dismiss**.
- "Unsaved changes are kept on this computer" while there are changes not yet saved.

**What you can do.**
- **Save** (Ctrl+S) — stores the note; it reads **Saved** when nothing has changed. Unsigned notes only.
- **Sign encounter** (`clinical.encounters.sign`; a doctor who may write the note) → Dialog: Sign this encounter?
- **Amend** (a signed note; `clinical.encounters.sign`) — opens the note for correction, then **Record amendment** (→ Dialog: Record the amendment) or **Cancel amendment**. **Record amendment** is available once something has changed.
- **Print** menu: **Consultation summary (A4)** (→ Print: Consultation summary); **Prescription *number* (A5)** and **Prescription *number* as PDF** for each signed prescription; "No signed prescription yet" when there is none.
- **Dictate with AI** → Dialog: Dictate with AI.
- **Download ABDM record** and **Link to patient's ABHA** on a signed consultation that is not in-patient (→ 2. Patient chart, Panel: ABDM record actions).
- **Start my own note** on another doctor's note.

**Rules and checks.**
- Who may write: the note's doctor, or a doctor covering for them (on the same stay's care team, on a handover, or the consultant for a resident's note). An account writing for a doctor (a scribe) writes, and the doctor signs. Everyone else reads. There is no co-signature of consultation notes.
- Leaving with unsaved text asks "Leave without saving the note?" — "Your unsaved text is kept on this computer and offered again when you reopen this encounter. Save it with Ctrl+S to store it on the server." (**Leave**). An order cart not yet sent also asks before leaving.
- A signed note is locked; corrections are made as amendments.

#### Panel: Previous visit
- "Previous visit — The last signed visit before this one", from any facility.
- At a glance: date, status, type, department, doctor, and the diagnoses (or the complaint); a click opens that consultation.
- Details: Complaint, Assessment, Plan, Follow-up ("On *date* · *advice*"), Medicines from its signed prescriptions (or "None prescribed"), and its vitals. Differential diagnoses are left out.
- "No signed visit before this one." / "Could not load the previous visit".

#### Section: Complaint and history (Alt+1)
- **Template** — "Pre-fills the note; you can edit everything". It lists **My templates** first, then the templates of each speciality, then **General** (→ 5. Clinical note templates).
  - If you have already written in parts the template fills: "Apply "*name*"?" — "You have already written *fields*. Keep your text and fill only the empty parts, or replace those parts with the template?" with **Cancel**, **Replace** and **Keep my text, fill the rest**.
  - Then: "Template "*name*" applied — Its investigations and medicines can be added below."
  - The template's follow-up interval sets the follow-up date only when none is chosen yet.
- "Common:" quick picks — the template's common complaints; a click adds one to the chief complaint ("Fever, cough"), never twice.
- **Chief complaint** (up to 1,000 characters; "e.g. Fever for 3 days with cough"). For a checked-in patient it starts with the complaint noted at the front desk.
- **History of present illness** (up to 8,000 characters).
- Every note box has a **Dictate** button in HC360 Desktop (Windows speech recognition in Indian English): "Speak; the text is added at the end".

#### Section: Vitals (Alt+2)
- "Values outside the usual range for the patient's age are flagged as you type."
- With `clinical.vitals.record` (Doctor, Nurse): the out-patient steps strip, the **Record vitals** form (→ 2. Patient chart, Tab: Vitals), and the sets recorded in this consultation. A set recorded here belongs to this consultation and its visit.
- Others see the latest vitals.

#### Section: Examination and plan (Alt+3)
- **Examination** (up to 8,000; "General and systemic examination").
- **Assessment** (up to 4,000; "Clinical impression").
- **Plan** (up to 8,000; "Investigations, treatment and counselling").

#### Section: Diagnoses (Alt+4)
- "ICD-10 coded; the first primary diagnosis prints on the prescription."
- **Add diagnosis** — "Code, words or shorthand (E11.9, dengue, T2DM, HTN). Press Enter to add." A diagnosis with no match can be added as free text; it shows **No code**.
  - **Type**: Provisional (default), Final, Differential.
  - **Status**: Active, Chronic, Resolved.
  - **Primary** — on by default while the note has no primary diagnosis.
- "Known problems:" — up to 8 of the patient's active problems not yet on this note; a click adds one as Final.
- The list: code and title, notes, and badges **Primary**, the type, the status (when not Active) and **No code**.
- Row menu: **Make primary**, **Mark as *type***, **Mark resolved**, **Mark chronic (keep on problem list)**, **Mark active**. Diagnoses cannot be deleted.
- Empty: "No diagnosis yet. Add at least a provisional diagnosis before signing."
- On another doctor's open note the diagnoses are read-only.

#### Section: Orders (Alt+5)
"Lab, imaging and procedures go straight to the departments and billing."

- The order composer (`clinical.orders.place`, Doctor):
  - Tabs **All**, **Lab**, **Imaging**, **Cardiology**, **Procedures** (procedures and surgery), **Other** (physiotherapy, dialysis, diet, blood bank, consultation).
  - **Add test or procedure** — "Type at least 2 letters; Enter adds the highlighted service." Each suggestion shows the name, category, code and price. "No service matches "*text*"." Services a department charges by itself are not offered: the theatre's time, fees, implants and consumables, the blood bank's cross-match, and a new dialyzer.
  - **Order sets** — "*set name* (n)" adds all the set's services (→ 6. Order sets).
  - **Template investigations (n)** — adds the chosen template's tests.
  - Favourites: a ★ chip adds that service; ✕ removes the favourite after "Remove *service* from favourites?" ("It no longer appears as a one-click order here. Orders already placed are not changed."). ★ on a cart line: "Save as a favourite".
  - Cart lines: name, category and code; **Note for the department** (up to 500); a quantity for blood (units, up to 10) and for physiotherapy or dialysis (sessions, up to 30), otherwise 1; remove. Each service can be in the cart once. "No services added yet."
  - **Priority**: Routine, Urgent, **STAT (immediately)**.
  - **Clinical notes for the departments** (up to 1,000; "e.g. ? dengue, fever 3 days").
  - **Place order (n)** — "Order *number* placed — n services sent to the departments." Order numbers run in an unbroken series.
  - If a service is already ordered and still pending: "Already ordered and still pending — *service* (order N, time)… Order them again only if a repeat test is really needed." with **Order again anyway** / **Go back**.
  - If one of these is in the cart anyway, for example from a favourite or an order set made earlier, **Place order** is refused: "*Service* cannot be ordered from the EMR: *why*." The *why* says who charges it:
    - theatre time: "the operation theatre charges its time with each operation, from the time the patient spends in theatre";
    - the surgeon's fee: "the operation theatre charges it with each operation, for the surgeon who operates";
    - the anaesthetist's fee: "the operation theatre charges it with each operation, for the anaesthetist who gives the anaesthesia";
    - an implant: "the operation theatre charges each implant it records on an operation, at its invoice price";
    - theatre consumables: "the operation theatre charges the consumables it records on an operation, at their cost";
    - a cross-match: "the blood bank charges it for each unit it cross-matches for a blood order; order the blood component instead";
    - a dialyzer: "the dialysis unit charges a new dialyzer at its first use".
- The orders list (this consultation's orders; the chart's Orders tab shows the same cards):
  - each order: number, status (Active, Completed, Cancelled), **STAT** or **Urgent**, time, doctor, "health check-up" for check-up orders, and the clinical notes;
  - each line: service, × quantity, category, note, status (**Pending**, In progress, Completed, Cancelled) and any cancel reason;
  - **View report** on a line whose lab, imaging or cardiology report is released (for staff who may read it) — opens the report;
  - **View referral** on a completed physiotherapy line (`physio.read`) — opens its referral (→ see 05-emergency-and-specialty-care.md, Physiotherapy referral);
  - **View blood request** on a completed blood line (`bloodbank.read`) — opens its request (→ see 05-emergency-and-specialty-care.md, Blood request);
  - the list updates by itself as departments work.
  - Empty: "No orders — Tests and procedures ordered in this encounter appear here."
- Changing an order (`clinical.orders.place`):
  - **Cancel pending** (an active order with pending lines) — "Cancel the pending lines of *number*?" If a line of the order is already in progress, it reads "Cancel the open lines of *number*?" and warns "Lines already in progress are cancelled too. The performing departments and billing are told immediately." If one of those lines is physiotherapy, the warning also says "A physiotherapy course with a session given is not stopped by this: tell the physiotherapist."
  - **Mark as done** (line menu; procedure, surgery, diet and consultation lines) — "Record where the result or procedure note can be found (optional)": **Result reference** (up to 64) → "Marked as done".
  - **Cancel this line** (line menu; pending lines, and dialysis or blood lines in progress) — **Reason** (required, up to 300); "The performing department and billing are told immediately."; **Cancel order** → "Cancelled".
    - For a dialysis line in progress the dialog says "The sessions already given stay on the record and the bill. The dialysis unit's sessions still booked for it are cancelled."
    - For a blood line in progress it says "The units already issued stay on the record and the bill. The blood bank issues no more, and the units reserved for it go back to stock."
- Where each kind of line goes:
  - Lab, imaging and cardiology → the department's worklist. The department charges the test, and the line completes when the report is released (→ see 06-diagnostics.md).
  - Procedure → charged to the visit at once; the doctor marks it done.
  - Surgery → a surgery request on the OT list, with the ordering doctor as surgeon; the OT coordinator confirms the team, anaesthesia and slot. Cancelling the line cancels the booking unless surgery has started (→ see 04-operation-theatre.md).
  - Physiotherapy → a physiotherapy referral for the sessions ordered (→ see 05-emergency-and-specialty-care.md, Physiotherapy referrals). The line goes **In progress** with the first session given, and is **Completed** when the physiotherapist completes the referral.
  - Blood (whole blood, packed cells, plasma, platelets, cryoprecipitate) → a blood request for the units; STAT makes it an emergency request (→ see 05-emergency-and-specialty-care.md, Blood requests). The line goes **In progress** with the first unit issued, and is **Completed** once the units ordered are issued, or the blood bank closes the request with some of them issued.
  - Diet → the stay's diet order from today, for in-patients only (→ see 03-inpatient.md, Diet orders).
  - Dialysis → a request on the Dialysis board's **Ordered, not booked** list for the sessions ordered (→ see 05-emergency-and-specialty-care.md, Dialysis board).
    - The line goes **In progress** when the first session booked for it starts. It is **Completed** once the sessions ordered are given, with the last session's number as its reference.
    - Ordering charges nothing: the dialysis unit charges each session when it is completed.
    - Cancelling the line, even in progress, cancels the sessions still booked for it.
  - Consultation → no module picks it up, and it is not charged when ordered. The line stays **Pending** until the doctor marks it done or cancels it. The consultation is charged through the visit, or on the ward through the consultant-visit record.
- When the lab, radiology, cardiology, the operation theatre, physiotherapy or the blood bank cancels what a line asked for, or the end of the patient's stay does, the line becomes **Cancelled** with the reason. A sample the lab rejects leaves its line **Pending**: the test is still to be done.
- Nothing can be ordered on a visit or stay that has ended.
- There is no admission order here: admission is arranged at the admission desk (→ see 03-inpatient.md, Admit patient).

#### Section: Prescription (Alt+6)
"Safety checks run against allergies, current medicines, interactions and maximum doses before signing."

The editor appears for doctors (`clinical.prescriptions.write`) and opens the doctor's own unsigned draft for this consultation, or a new one. Under it are the consultation's signed and cancelled prescriptions (→ List: Prescriptions).

- What it shows:
  - Quick adds: **Template medicines (n)**; up to 12 favourite medicines (★); **Continue *medicine*** for up to 6 of the patient's current medicines (dose, frequency and prescriber on hover).
  - Medicine rows (at most 30): **Medicine**, **Dose**, **Frequency**, **Days**, **Quantity**, **Instructions**, a details arrow, and **Remove this medicine** (when there is more than one row). A controlled medicine has a red edge.
  - Under each row, the directions as they will print, e.g. "PARACETAMOL 500 mg — 1 tab · three times a day (TDS) · 5 days · after food", with a **Schedule H1** or **Schedule X** badge and **Save as favourite**.
  - **Advice for the patient** ("Printed on the prescription (diet, rest, warning signs)"; up to 2,000); **Note for the pharmacist or nurse** (up to 1,000); **Refills allowed** (0–12; "0 for none").
  - "Draft *number* · saved" or "· unsaved changes", and the unsaved-changes banner (**Restore them** / **Discard**).
- The fields of a medicine row:
  - **Medicine** — suggestions under **Your favourites** (with the usual dose), **From the template**, and **Pharmacy drug master** (generic, strength and form; "In stock: N …" or "Out of stock"; Schedule H1, Schedule X and cold-chain tags). Choosing one fills in the generic name, strength, form, route and controlled status. A medicine not in the list can be typed.
  - **Dose** (required, free text).
  - **Frequency** — OD, BD, TDS, QID, HS, **SOS** (only when required), **STAT** (once, immediately), **Weekly**, **Custom** (e.g. 1-0-1, 8 hourly). A new row starts at BD for 5 days. SOS, or a custom frequency of "as directed", adds **Least hours between doses** (0.5–72) and **Most doses in 24 hours** (1–24), both printed.
  - **Days** — 1, 3, 5, 7, 10, 14, 30 or typed (1–365); always 1 for STAT.
  - **Quantity** — worked out from dose × frequency × days where possible; can be typed over; must be typed for liquids and doses that cannot be counted.
  - **Instructions** — free text, or After food, Before food, With food, Empty stomach, At bedtime, Apply locally, Dissolve in water.
  - Details: **Generic name / composition** (required), **Strength**, **Form**, **Route** (required: Oral, IV, IM, SC, Topical, Inhalation, Sublingual, Rectal, Nasal, Eye, Ear, Vaginal, Other; filled in from the form), **Controlled medicine**, **Schedule** (H1 or X).
- What you can do:
  - **Add medicine**.
  - **Save draft** — "Draft saved — *number* · not yet sent to the pharmacy". The first save numbers the prescription (the facility code, RX, the year and a running number).
  - **Check safety** (later **Check again**) — saves, then checks:
    - **Safety check passed**;
    - **Stop: n problems block signing** (red; severity, kind and medicines) — change the prescription, or give a **Clinical reason for overriding** (at least 10 characters; "Overrides are recorded and reviewed");
    - **n warnings to review** (amber) — tick **I have reviewed these warnings and want to continue**;
    - Schedule H1/X medicines — "Signing enters them in the controlled-drug register under your name"; tick **I confirm I am prescribing these Schedule H1/X medicines**.
  - **Sign prescription** (`clinical.prescriptions.sign`) — available only after a current safety check with everything settled; its hint says what is still missing. On success the prescription "is now in the pharmacy queue", and the editor gives way to **Print (A5)**, **Download PDF** and **Write another prescription**. Where the hospital requires a DSC, the doctor is then asked to sign with it (**Sign with DSC…**, → 4. Prescription).
  - If no medicine is needed and the steps are enforced, record **No medicines prescribed…** on the patient profile so that the Consultation step completes (→ see 01-op-front-desk.md, Patient profile).
- Rules and checks:
  - Each row needs a medicine, a dose, a frequency, days (except STAT), a quantity when it cannot be worked out, a generic name ("the prescription names every medicine by it"), and a route that suits the form ("An injection is not given by the oral route.", "A medicine taken by mouth is not given IV.").
  - A custom frequency that only says SOS or PRN is refused: choose SOS and give its limits. An in-patient SOS needs the least hours between doses. An in-patient medicine "as directed" needs one of the two: "Enter the least hours between doses or the most doses in 24 hours: the ward keeps to the limits."
  - The same generic on two rows warns "…Check before signing."
  - The safety check compares the prescription with the patient's active allergies and current medicines (signed and still in course; for an in-patient, also the ward medicines):
    - blocking (signing only with a reason): an allergy to an ingredient or to its drug class; a Major interaction (→ 8. Drug safety tables); a total daily dose above the maximum, adding the new and current medicines for each ingredient; methotrexate prescribed daily (**High-alert medicine**); a route that does not suit the form; the doctor's council registration has lapsed;
    - warnings: possible cross-sensitivity (penicillins with cephalosporins or carbapenems); Moderate or Minor interactions; duplicate therapy (the same ingredient twice, two NSAIDs); **Dose could not be checked**;
    - doses per kg use the last recorded weight. There is no kidney-function, age or pregnancy check.
  - The controlled status comes from the drug master: a typed medicine can be marked controlled, but the master's flag cannot be cleared.
  - Only the doctor who wrote the draft can sign it ("Only the prescribing doctor (…) can sign this prescription."); another doctor may edit it. Signing is refused if the doctor's record has no council registration number. There is no co-signature.
  - A change after the check needs a new check: "The prescription changed after the safety check. Check it again before signing." / "The safety check found something new since you reviewed it…"
  - Teleconsultation (Telemedicine Practice Guidelines 2020): medicines on the **Prohibited List** (Schedule X, NDPS) are refused; **List A** medicines are refused in a first teleconsultation that was not by video; **List B**, unlisted and typed medicines are allowed only in a follow-up (the same doctor saw the patient in person within 6 months, for the same ICD-10 category). The refusal names each medicine.
  - Signing sends the prescription to the pharmacy queue (→ 10. Dispensing record), writes its H1/X lines into the controlled drug register (→ 7. Controlled drug register), and completes the visit's Consultation step. For an out-patient the PDF goes to the patient on WhatsApp ("prescription shared"); where DSC is required, only after the DSC signature.
  - A signed prescription cannot be edited: cancel it and write a new one, or **Repeat** it (→ 4. Prescription).
  - Unsaved changes ask before leaving. A draft changed in another window: "Save again to replace the other one."

#### List: Prescriptions
Shown in the consultation (its signed and cancelled prescriptions; empty "Signed prescriptions of this encounter appear here.") and on the chart's Prescriptions tab (all, drafts included; empty "Prescriptions written in encounters appear here.").
- Columns: Prescription, date (the number, with the date and OP or IP under it), Status, Medicines, Doctor; 20 per page. A row opens the prescription (→ 4. Prescription).
- Row menu:
  - **Open**;
  - **Print (A5)** and **Download PDF** (signed);
  - **Download ABDM record** and **Link to patient's ABHA** (signed; ABDM switched on; `abdm.export`);
  - **Repeat as a new draft** (`clinical.prescriptions.write`; not drafts);
  - **Issue refill** (`clinical.prescriptions.refill`; signed);
  - **Cancel prescription** (`clinical.prescriptions.sign`; with a reason) — "Prescription cancelled — The pharmacy has been told."

#### Section: Clinical notes (Alt+7)
- "Procedure, counselling and progress notes of this encounter." The same note composer and list as the chart's Notes tab (→ 2. Patient chart, Tab: Notes), for this consultation only.
- Empty: "Notes written in this encounter appear here."

#### Section: Follow-up and referral (Alt+8)
- **Follow-up on** — a date from today to two years ahead; presets **3 days**, **1 week**, **2 weeks**, **1 month**, **3 months**; **No follow-up** clears it. The caption reads "*date* · in N days".
- **Follow-up advice** (up to 1,000; "e.g. Review with CBC report; come earlier if fever persists").
- Referral: **Refer to department** ("No internal referral"); **Refer to doctor** ("Any doctor"; "Choose a department first"); or **Or refer outside** (up to 300; "Hospital or specialist").
- **Reason for referral** (up to 1,000) — "Required when referring. The referred doctor is notified when you sign."
- Checks: "Choose a follow-up date between today and two years ahead." (a date already saved is kept as it is); "Give the reason for the referral."
- After signing (notes that are not in-patient):
  - a follow-up date after the visit becomes a CRM follow-up task due that day, and the patient gets an SMS reminder 2 days before (a hospital setting; → see 08-support-and-quality.md, Follow-up calls). An amendment moves or cancels the task;
  - a patient with a chronic problem also gets a chronic review task 3 months on (a hospital setting), unless the doctor asked to see them on or after that date;
  - the patient's open follow-up and chronic review tasks due within 30 days of this visit (or already overdue) are closed as visited.
- A referred doctor gets an in-app notification, "New referral", when the note is signed.

#### Dialog: Sign this encounter?
- Before it opens:
  - the note needs a chief complaint or an assessment ("Nothing to sign yet — Record at least the chief complaint or the assessment.");
  - for an OP consultation, a follow-up date that has already passed must be changed or removed ("Choose a new follow-up date — The follow-up date has passed, so signing would book no follow-up. Choose a new date, or take it off.");
  - fields with errors must be corrected ("Correct the highlighted fields first").
- "Signing saves and locks the note. Later corrections are recorded as amendments with a reason."
- A checklist of reminders (none of them stops signing):
  - AI placeholders still in the note;
  - "n diagnoses recorded", or "No diagnosis recorded (medical records will flag the chart)";
  - "A prescription draft is not signed and has not reached the pharmacy", or "No unsigned prescription";
  - "All notes are signed", or "n notes are not signed";
  - the follow-up: "No follow-up date", "Follow-up on *date*", or "*date*, today: no follow-up visit is booked for it".
- **Sign encounter** saves any changes and signs: "Encounter signed — The note is locked. Later corrections are recorded as amendments."

#### Dialog: Record the amendment
- "The signed note is replaced by your corrected text. The original is kept word for word in the amendment history with your name and reason."
- **What is corrected and why** (required, 10–500 characters). **Go back** / **Record amendment**.
- By the note's own doctor: applied at once — "Amendment recorded — The previous text is kept in the amendment history."
- By another doctor: "Amendment sent for approval — The author of this note, or the head of the department, decides. The note stays as it is till then." (→ see 09-people-insights-admin.md, Approvals).
- **Amendment history (n)** — "The text before each amendment, kept word for word."

#### Dialog: Dictate with AI
- Offered to doctors with `ai.dictation.use`, on a note they may write that is not locked, and only while AI is switched on and set up for the hospital (a cloud AI service needs a data-processing agreement with the facility; otherwise a model inside the hospital). Tooltip: "Speak or type the consultation; AI drafts the note for you to check".
- "Step 1 of 2: dictate" — speak (where the computer offers voice input), type or paste (10 to 20,000 characters); **Specialty** (optional; "Helps the AI use the right terms; filled in from the encounter's department"); **Make SOAP draft** ("This can take up to a minute").
- "Step 2 of 2: check the draft":
  - "Check every part before inserting";
  - names and numbers were taken out before the dictation left the hospital and appear as placeholders: replace each one. Any left in the note are pointed out again before signing;
  - where the note already has text: **Add below what's written** or **Replace what's written**;
  - the draft in editable boxes, one per part of the SOAP note;
  - "Suggested ICD-10 codes": ticked codes are added as provisional diagnoses (the first becomes primary if there is none); codes not in the hospital's ICD list are skipped.
- **Insert into note** puts the draft into the note; the doctor then saves and signs as usual.
- Cancelling asks "Discard this dictation?" — the dictation is not kept anywhere.

#### Print: Consultation summary (A4)
- The letterhead with the doctor and department; the patient, UHID, age and sex, and the date; allergies; chief complaint; history; vital signs; examination; diagnoses (primary and provisional marked, differentials left out); assessment; plan; investigations ordered (not cancelled; with their priority); medicines from the signed prescriptions; follow-up ("Review on *date*. *advice*"); referral; and a signature line.

### 4. Prescription
**Where:** opened from the prescriptions list in the consultation or the chart's Prescriptions tab, from **Draft prescriptions** on My worklist, from the controlled drug register, or by **Sign with DSC…** after signing · **Route:** `/emr/prescriptions/$prescriptionId` · **Used by:** Doctor (`clinical.prescriptions.write`, `clinical.prescriptions.sign`, `clinical.prescriptions.refill`); Nurse and MRD officer read (`clinical.emr.read`)

**Purpose.** One prescription: finish and sign a draft; print, repeat, refill, cancel or DSC-sign a signed one.

**What it shows.**
- The patient banner; the title "Prescription *number*" with the doctor, **In-patient** or **Out-patient**, and the date; the path **Chart › Prescriptions**.
- The status **Draft**, **Signed** or **Cancelled**, and a DSC badge: **DSC signed**, **DSC signature required**, **Not DSC signed**, **DSC issuer not verified** or **DSC signature invalid**.
- A draft, for doctors: the section **Draft** — "Not yet sent to the pharmacy. Check safety, then sign." — with the same editor as the consultation (→ 3. Consultation, Section: Prescription).
- Otherwise **Medicines (n)**: the generic name in capitals with the strength, the product and form, a Schedule badge, the directions and **Quantity**; **Advice**; **Note for the pharmacy**.
- Banners: **Cancelled *date*** with the reason; **A refill** ("Issued by … in …'s name, as an authorised refill of an earlier prescription"); **Signed with a safety override** with the reason.
- **Digital signature** (signed or cancelled prescriptions; hidden where DSC is not used): **Not signed with a DSC**, or the verdict (**Signed with a DSC**, **The certificate is not confirmed as a DSC**, **The DSC signature does not check out**) with **Signed by**, **Signed on**, **Certificate serial**, **Issued by**, **Thumbprint**, **SHA-256 of the signed data**, **Certificate chain** and **Revocation, when it signed**. **Signature (.p7s)** and **Signed data (.json)** download the signature and what was signed.

**What you can do.**
- **Print (A5)** / **Download PDF** (signed; a template and the number of copies can be chosen where the hospital has several). The A5 prescription carries:
  - the letterhead; the doctor's name, qualification and council registration;
  - the patient's name, UHID, age and sex, with allergies in red;
  - the first primary diagnosis;
  - the medicines by generic name, with directions in English and Hindi;
  - advice, follow-up and refills;
  - a verification QR code (no patient data in it);
  - "Digitally signed by …" or "Signed electronically on …".
- **Repeat** (`clinical.prescriptions.write`; signed or cancelled) — a new draft with the same medicines: "Draft *number* created — Review the medicines, then check and sign it." It stays on the same visit only while that visit continues (for OP, the same day).
- **Refill (n left)** (`clinical.prescriptions.refill`; signed, with refills left) → **Issue a refill** ("n of m refills remaining"). The safety check runs again and its alerts are settled in the dialog. **Issue refill and print** (or **Issue refill** where DSC is required) issues a new signed prescription in the original doctor's name, straight to the pharmacy queue.
- **Cancel** (`clinical.prescriptions.sign`; not already cancelled) → **Reason** (required, up to 300) → **Cancel prescription**. A signed prescription "is withdrawn from the pharmacy queue. Medicines already dispensed are not affected."; a draft "is discarded".
- **Sign with DSC** — the prescribing doctor, in HC360 Desktop with the DSC token inserted (choose the certificate, then enter the token PIN). In a browser: "To sign with your DSC, open this prescription in HC360 Desktop with your DSC token inserted."

**Rules and checks.**
- Only signed prescriptions print. Where DSC is required, printing, the PDF and WhatsApp sharing wait for a valid DSC signature.
- The DSC must be the prescriber's own and chain to an installed CCA India root certificate. Messages: "Not signed — No certificate was chosen."; **Update HC360 Desktop**; **The DSC could not sign**.
- Refills:
  - never for controlled medicines (H1, X or NDPS) — the doctor writes a new prescription for them;
  - none once used up; each refill uses one;
  - never for an in-patient SOS or "as directed" medicine written without its limits — the doctor repeats the prescription as a new draft and enters them;
  - a blocking alert at refill can be overridden only by the original prescriber;
  - where DSC is required, a refill prints only after its prescriber signs it with the DSC.
- Any doctor with sign permission can cancel. Cancelling sets the refills to 0, and the QR code then shows **Cancelled**.
- A signed prescription cannot be edited.

### 5. Clinical note templates
**Where:** Clinical › Doctor's desk › Clinical note templates · **Route:** `/emr/templates` · **Used by:** Doctor (`clinical.templates.manage`)

**Purpose.** Starting points for a consultation note, by speciality: the note text, common complaints, default orders and default medicines.

**What it shows.**
- Title "Clinical note templates" — "Starting points for an encounter's note, by speciality: the note text, common complaints, default orders and medicines."
- Filters: **Template** ("Name or code"), **Speciality** (All specialities), **Show inactive**.
- Columns: **Template** (name and code), **Speciality** (or General), **Shared with** (**Only me**, or "Every doctor"), **Order**, **Active** (Active or Inactive).
- Empty: "No templates match" — "Add a template to give doctors a starting point for their notes."

**What you can do.**
- **New template**, or click a row to edit it → Drawer: Template.

**Rules and checks.**
- A personal template is listed and editable only by the doctor who owns it, and offered only to them (under **My templates** in the consultation).
- The consultation offers active templates only.

#### Drawer: Template
- **Code** (required, up to 32; "Capital letters, digits and hyphens, e.g. GM-DM."; stored in capitals; a code already in use is refused).
- **Name** (required, up to 200); **Speciality** ("General (no speciality)"); **Display order** ("Lower numbers come first in the encounter's list.").
- **Personal (only I see it)** — "Otherwise it is shared with every doctor" (shown only to users linked to a doctor). **Active (offered in encounters)**.
- Note text — "Filled into the encounter's empty note fields when chosen.": **Chief complaint** (up to 1,000), **History of present illness**, **Examination**, **Assessment** and **Plan** (up to 4,000 each), **Follow-up advice** (up to 1,000), **Follow up in (days)** (1–365), **Common complaints** ("One per line, offered as quick picks (at most 30)").
- Default orders: **Tests and services** (at most 30).
- Default medicines (up to 20; **Add medicine**): **Medicine** (required; from favourites, the drug master, or typed), **Strength**, **Route** ("Not stated" or a route), **Dose** (required), **Frequency** (OD, BD, TDS, QID, HS, SOS, STAT, Weekly, Custom), **Custom frequency** (required for Custom; "e.g. 1-0-1"), **Days** (required, 1–365; 5 by default), **Instructions** (up to 300). "No medicines proposed."
- **Save** / **Cancel** — "Template added" or "Template saved". If someone else saved it first: "Someone else changed this template — Reload to see their change, then make yours again. Nothing was saved." (**Reload**).

### 6. Order sets
**Where:** Clinical › Doctor's desk › Order sets · **Route:** `/emr/order-sets` · **Used by:** Doctor (`clinical.templates.manage`)

**Purpose.** Groups of tests and services ordered together from a consultation, for example a diabetes work-up.

**What it shows.**
- Subtitle: "Groups of tests and services ordered together from an encounter, e.g. a diabetes work-up."
- Filters: **Order set** search; **Speciality** ("Sets for every speciality are listed too."); **Show inactive**.
- Columns: **Order set** (name and code), **Speciality** (or "Every speciality"), **Services** ("n services" and the first three names), **Description**, **Active**.
- Empty: "No order sets match" — "Add an order set so doctors can order a work-up in one go."

**What you can do.**
- **New order set**, or click a row → Drawer: Order set:
  - **Code** (required; capital letters, digits and hyphens), **Name** (required, up to 200);
  - **Speciality** — "Doctors of this speciality see it first; with none, every doctor sees it.";
  - **Description** (up to 500; "e.g. Baseline work-up for newly diagnosed diabetes");
  - **Services** (1 to 40; prices are not shown here);
  - **Active (offered when ordering)**.
- **Save** — "Order set added" or "Order set saved". If someone else saved it first: "Someone else changed this order set…".

**Rules and checks.**
- Active sets appear in the consultation's **Order sets** menu (→ 3. Consultation, Section: Orders). Choosing a set puts its services in the cart; the doctor can still remove lines before placing the order.

### 7. Controlled drug register
**Where:** Clinical › Doctor's desk › Controlled drug register · **Route:** `/emr/controlled-drugs` · **Used by:** Doctor (`clinical.prescriptions.sign`), MRD officer (`mrd.records`)

**Purpose.** The prescribing register of Schedule H1 and X medicines under the Drugs and Cosmetics Rules: one line for each controlled medicine on each signed prescription.

**What it shows.**
- "Schedule H1 and X medicines prescribed, with the confirming doctor (Drugs and Cosmetics Rules)."
- **From** and **To** (the last 30 days by default).
- Newest first, 25 per page: **Signed**, **Prescription**, **Patient** (name and UHID), **Medicine**, **Schedule**, **Quantity**, **Doctor**.
- Empty: "No controlled medicines prescribed in this period".

**What you can do.**
- Change the dates; page through; click a line to open its prescription (→ 4. Prescription).

**Rules and checks.**
- Lines are written when a doctor signs a prescription after confirming its H1/X medicines; nobody types them. Refills add no lines, and cancelling a prescription does not remove them.
- **To** cannot be after today, nor **From** after **To**.
- Patients whose chart the user may not open appear as initials, without the UHID.
- Every view of the register is recorded. There is no print or export.
- The pharmacy keeps its own dispensing registers (→ see 07-pharmacy-stores-and-finance.md, Drug registers and Narcotic accounts (NDPS)).

### 8. Drug safety tables
**Where:** Clinical › Doctor's desk › Drug safety tables · **Route:** `/emr/drug-safety` · **Used by:** Doctor maintains them (`clinical.templates.manage`); Pharmacist reads them and approves weakening changes for the pharmacy and therapeutics committee (`clinical.drug_safety.approve`)

**Purpose.** The hospital's own list of drug–drug interactions and maximum adult daily doses, checked on every prescription.

**What it shows.**
- "Checked on every prescription before signing. Major interactions and doses above the limit block signing unless the doctor gives a reason. Switching an alert off or weakening it waits for approval by the pharmacy and therapeutics committee."
- Tab **Interactions**: filters **Drug** and **Severity** (All, Major, Moderate, Minor); columns **Drugs** ("*A* + *B*"), **Severity** (**Major (blocks)**, Moderate, Minor), **Effect**, **What to do**, **Active** (with "Change waiting for approval"); Major first, 25 per page.
- Tab **Maximum daily doses**: filter **Drug**; "Limits are summed per ingredient across the new prescription and the patient's current medicines."; columns **Generic**, **Maximum per day** (mg or g), **Route** (Any), **Notes**, **Active**.

**What you can do** (`clinical.templates.manage`).
- **Add interaction**, or edit one: **First drug (generic)** and **Second drug (generic)** (required, different), **Severity** (Major (blocks signing), Moderate (warning), Minor (warning); Moderate by default), **Effect** (required), **What to do**, **Active (checked on prescriptions)**. Drugs are matched as whole words against each medicine's composition. Saving: "It applies to every prescription checked from now on."
- **Add dose limit**, or edit one: **Generic name** (required), **Maximum per day (mg)** (above 0), **Route** (blank = any), **Notes**, **Active**.
- A weakening change shows **Waits for approval**, asks **Why** (required) and saves with **Ask for approval**; the row "stays as it is until the pharmacy and therapeutics committee approves."

**Rules and checks.**
- Applied at once: a new row, a stronger severity, a lower maximum, widening to all routes, switching a row on, and changes of wording.
- Waits for approval (for an active row): switching an interaction off, lowering its severity or moving it to other drugs; raising a dose limit, switching it off, moving it to another generic, or narrowing its route. An inactive row changes at once.
- A second person with `clinical.drug_safety.approve` (never the one who asked) approves in Approvals (→ see 09-people-insights-admin.md, Approvals). The asker may withdraw the request. The change is applied only if the row has not changed meanwhile.
- A duplicate drug pair, or a duplicate dose limit, is refused.
- Pharmacists see the tables read-only.

### 9. OP billing
**Where:** Billing & finance › Billing › OP billing (also the home shortcut **OP billing**, and the **OP billing** buttons on Cashier desk and Bills) · **Route:** `/billing/op` · **Used by:** Front office, Billing, Cashier (`billing.op.create`); finalising a bill needs `billing.bills.finalize` (Billing, Cashier); taking payment needs `billing.payments.collect`

**Purpose.** The OP cash counter: find the patient, turn the visit's unbilled services into a bill, apply a package, a payer change or a discount, finalise it (the bill number is issued), collect the payment, and print the bill and receipt. The other billing screens (Cashier desk, Bills, Receipts, Refunds, Discount approvals, Cash shifts, Day-end report) are in 07-pharmacy-stores-and-finance.md.

**What it shows.**
- **Counter settings** and **Next patient** (Alt+N).
- The cash-shift bar (`billing.shifts`): **Shift open** (counter, since when, cash expected, receipts, **Close shift**), or **No open shift** — "Open your cash counter shift before collecting or paying out money" with **Open shift**.
- **Patient** search (UHID, 10-digit mobile number, or at least 3 letters of the name) and **Or visit / bill number** with Enter (a bill, or a visit from the last 60 days; "No visit or bill with that number").
- The patient banner with the payer, and chips **Unpaid bills: ₹… on N bills** and **Advance held: ₹…**. A VIP patient shows **Restricted record** with **Patient profile**; a merged duplicate shows **Merged record** ("Bill the surviving record").
- The visit's out-patient steps strip.
- The page updates by itself as new charges arrive.

**What you can do.**
- The usual order: choose the visit → **Start bill** → check and add services → package or discount → **Finalise and collect** (F8) → collect and print. Each step is described in the blocks below.

**Rules and checks.**
- Without `billing.op.create`: "You don't have access to OP billing".
- What reaches the visit unbilled, by itself:
  - the consultation fee at check-in (₹0 for a free follow-up);
  - the registration fee on a first visit;
  - lab, imaging and cardiology tests and procedures, when the doctor orders them;
  - other departments' charges for the visit.
- The consultation and the investigations (lab, imaging and cardiology tests) come out as **separate bills**, each with its own number and payment. Registration, procedures and everything else go with the consultation. A visit billed at a package, or under an insurer's pre-authorisation, stays on one bill.
- Not billed here: OP medicines (the pharmacy's own invoice, → 11. Dispense a prescription) and in-patient services (→ see 03-inpatient.md, In-patient account).
- Where the out-patient steps are enforced, the visit cannot complete until the consultation bill is paid or waived.
- **Free treatment by law** (BNSS 2023 s.397: a visit the MLC register marks as a victim of a sexual offence or an acid attack): "Every service on the bill comes to nothing: take no payment and give no discount."

#### Visits and services to bill
- For an admitted patient, an information bar: in-patient services are "billed from the IP account, not here", with **IP accounts**.
- **Unpaid bills**, each with **Collect ₹…** — "Collect the balance before or together with today's bill".
- Visit cards (recent OP visits, **Earlier visit**, and **Services without a visit**): visit number, date and time, type, department, doctor, "free follow-up", status, and **Draft bill open** (or **2 draft bills open**) where there is one.
- The visit's unbilled services: a tick box, description (a **Return** badge for returned items), quantity × rate, category, doctor, date and amount. Footer: "N of M selected · ₹*total*". The ticks lock while a draft bill is open.
- Buttons: **Start bill** (disabled with nothing ticked), **Continue the consultation bill** and **Continue the investigation bill** (**Continue the draft bill** for one started before the two were separate), **Change payer**, **Add charge** (Billing role), **Start a bill without a visit**.
- Billing staff (`billing.charges.manage`) can cancel an unbilled charge (✕); **Asked for approval** shows while a cancellation waits.

#### The bill
- **Bill *number*** (or **Draft consultation bill**, **Draft investigation bill**, **Draft bill**) with its status: **Draft**, **Unpaid**, **Partly paid**, **Paid**, **Cancelled**, **Cancelled, refunded**; **All visits and bills** goes back to the list.
- **This visit also has an investigation bill** (or **a consultation bill**), with what it comes to or is still due on it, and a button that opens it.
- Banners: **Discount of ₹… is waiting for approval** (**Check now**); **Free treatment by law**; **Entered after its month's GSTR-1 was filed**; returns waiting to be credited (**Credit the returns**); **Cancelled**; **Waiting for approval**.
- Services table: code, category, doctor, date, SAC code and implant details; badges **Return** and **Patient pays**; **Amount** with "*qty* × *rate*" under it; **Discount**; **Net** with what the package covers ("Package ₹…") and the GST ("GST *rate* · ₹…", or "GST exempt") under it; a bin on each line of a draft.
- Totals:
  - the big figure **Amount payable** (**Payable by patient** on a draft), with **Balance due**, **Fully paid**, **Refundable to patient**, **To refund** or **Free of cost by law**;
  - "*insurer* pays ₹… · co-pay …%" for an insured patient;
  - lines for Services, Covered by package, Tariff concession, Discount (with its reason), Taxable value, CGST, SGST, Round off (the patient's share to the rupee), Bill total, Payable by *payer*, Payable by patient; after finalising, Credit notes and write-offs, Paid and Refunded;
  - the tariff plan used.
- Payments and adjustments: receipts (number, time, what for, mode, amount, reprint), refunds (→ see 07-pharmacy-stores-and-finance.md, Refunds) and credit notes (type, reason, GST, print or PDF).

#### Adding services to a draft
- **Add a service** (F2): search (at least 2 letters); **Qty** (above 0, up to 3 decimals); **Price (₹)** only where the price may be changed; **Doctor** (optional); **Add** or Enter. The price line shows where the price comes from ("Standard price", "Tariff price (*plan*)", "Special price", "Free follow-up"), the GST and amount, and "no discount on this service" where that applies.
- **Pick up new services** adds services charged since the draft was started: "N new services added" or "No new services".
- A service of the other kind goes to the visit's other bill, and a message says so: a blood test added on the consultation bill goes to the investigation bill, started if there is none.

#### Package
- **Bill at a package…**: the active OP packages of the bill's tariff plan or of any plan. Choose one and give a **Reason** (at least 5 characters) → **Ask for approval**. A discount approver decides in the Approvals inbox (→ see 09-people-insights-admin.md, Approvals). Until then the services are charged in full and the bill cannot be finalised.
- Once approved, the consultation and the investigations are on one bill, and a package panel shows **Package price**, **Services at full price**, **Covered by the package** and **Billed beyond the package**. **Change package…** asks for approval again; **Remove package** applies at once ("Every service on the bill is charged in full again.").

#### Discount (F4)
- **Discount on the whole bill** (₹ or %), or **Discount on individual services** (₹ or % on each service marked **Can discount**; MRP items cannot be discounted).
- **Reason for the discount** (required, at least 5 characters; shown to the approver and printed on the bill).
- A preview: **Discount given**, **Of the discountable value**, **You can give without approval**, a **Within your limit** or **Needs approval** badge, and the new amount payable beside the old one struck through.
- Within the user's limit: **Apply discount**. Above it: **Ask for approval** — an Accountant decides on Discount approvals (→ see 07-pharmacy-stores-and-finance.md, Discount approvals), and the bill cannot be finalised meanwhile. A new request replaces one still waiting. **Remove all discounts** takes them off.
- Each user's limit is set on Discount approvals; the hospital default is 0% as shipped.

#### Change payer
- On a visit card, before a draft bill exists: **Paid by** — Self pay, Insurance, Corporate, Government scheme, Staff, Charity; then the **Insurer**, **Company** or **Scheme** (the patient's policy must have been verified by a second person); **Reason** (optional).
- The visit's unbilled services are repriced. A change of payer kind, or a change that makes the bill cheaper, waits for approval. Not possible once a final bill exists for the visit.

#### Add or cancel a charge (Billing role)
- **Add charge**: **Service**, **Quantity** (required), **Price each** (where editable), **Service date** (not in the future), **Department**, **Doctor**, **Description on the bill**. The charge waits unbilled on the visit. **Add and pick another** keeps the window for the next service. Implants cannot be charged by hand.
- Cancelling a charge (✕) asks "Why is it cancelled?" (at least 5 characters). OT, procedure, implant and bed-day charges, and any charge above ₹1,000 (as shipped), wait for a discount approver. Cancelling a charge does not cancel the order it came from.

#### Finalise
- **Finalise and collect** (F8), or **Finalise bill** when nothing is to be collected here: "The bill number is allocated now and the services can no longer be changed". An online prepayment is adjusted against the bill. Bill numbers run without gaps.
- Not possible with no services, or while a discount or package request waits. The discount is checked again against the limit of the person finalising, and an approval lapses if the draft changed after it.
- Front office staff see "Ask a cashier to finalise this bill; your role can prepare it but not allocate the bill number."
- With a balance due, **Collect payment** opens next. With nothing to collect, the bill prints where automatic printing is on (→ Counter settings and cash shift).
- **Discard draft** (More menu) returns the services to unbilled, cancels services and a package line added on the draft, and uses no bill number.

#### Dialog: Collect payment (F8, or **Collect ₹…**)
- The patient, UHID, bill number and **Amount due**. **Advance available** with **Use ₹…** (recorded on its own receipt).
- Modes:
  - **Cash**;
  - **Card** — **Card last 4 digits**, network (optional);
  - **UPI** — **UPI reference (UTR)**;
  - **Bank transfer** and **Wallet** — **Transaction reference**;
  - **Cheque** — **Cheque no.** (6 digits), **Bank**, **Cheque date** (not post-dated, not older than 3 months).
- **Split with another mode** (up to 10 parts); **Make it ₹…** fills in the rest. **Cash handed over by the patient** works out the **Change to return** (and warns if it is less than due). Running figures **Entered**, **Due** and **Left to collect**.
- More than the balance is refused. A part payment leaves the bill **Partly paid**.
- Card or UPI terminal: **Paid by** card or UPI QR, **Amount**, **Terminal**, **Send to terminal**, **Cancel on the terminal**, **Try again**, **Record from the slip** (RRN and approval code). "Paid, but no receipt yet" means the money has arrived: do not collect again.
- **Send payment link**: the amount, **Send by SMS** or **Send on WhatsApp**, **Create link**; then a QR code, **Copy link** and **Check payment**. The receipt is recorded by itself when the patient pays.
- **Note on the receipt**; **Collect ₹…** (Ctrl+Enter) → **Payment recorded**, with the receipt number, the change to return, and the balance or "The bill is fully paid".
- **Hold and print bill** (a self-paying patient's bill): takes no payment now and prints the bill with the pay mode **Hold**. Nothing else changes: the balance stays due, and **Collect ₹…** on the bill takes it later. Collect or clear an amount already typed first.
- **Print receipt**: an 80 mm receipt, an A4 receipt, an A4 bill with GST details, an A4 PDF, or the bill on the receipt printer. **Done**.
- Pressing **Collect** again after a network error never records the payment twice.

#### Printing and sending
- A draft: **Print estimate** (A4, marked DRAFT) and PDF. A final bill: **Print bill (A4)**, 80 mm, and PDF; F9 prints. A template and the number of copies can be chosen.
- The A4 bill is a **Tax invoice** when any line carries GST, otherwise a **Bill of supply**, and says which it is: **Consultation bill** or **Investigation bill**.
- A self-paying patient's bill prints the pay mode: **Hold** while any amount is due, **Full paid** once nothing is. The totals beside the bill say which it prints now (**Pay mode on the bill**). A bill printed on hold is printed again after the payment.
- More (…): **Send payment link**; **Send on WhatsApp** — the PDF to the patient's verified mobile number (refused with no mobile, an unverified one, or after the patient replied STOP; sent by itself once paid where that setting is on).

#### After finalising
- **Request refund of ₹…** (Billing, Cashier): the amount and a reason; another person approves it, then the money is paid out (→ see 07-pharmacy-stores-and-finance.md, Refunds).
- **Credit note or write-off** (payer credit notes on insured bills), **Debit note**, **Credit the returns** and **Money not received** (for a non-cash payment that did not arrive; never for cash) are asked for here and decided by another person, an Accountant, in the Approvals inbox (→ see 09-people-insights-admin.md, Approvals). Until then they show **Waiting for approval**.
- **Cancel bill** (`billing.bills.cancel`; with a reason): the services return to unbilled, a package line is cancelled, and money already paid becomes a refund request. Refused after a credit note, with an open insurance claim, with a live GST e-invoice (IRN), or once the bill is in a filed GSTR-1 (a credit note is used instead).

#### Counter settings and cash shift
- **Counter settings** (kept on this computer): **Counter name**, **Card / UPI terminal id**, **Receipts print on** (80 mm without asking, or A4 choosing the printer), **Print the receipt as soon as a payment is recorded** (on by default).
- **Open shift**: **Counter** (required) and **Opening cash in the drawer**. As shipped, no counter collection or terminal payment is possible without an open shift. **Close shift** (→ see 07-pharmacy-stores-and-finance.md, Cash shifts).
- Cash limit (Income-tax Act s.269ST): ₹2,00,000 or more in cash from one patient in a day, on one bill or in one payment is refused. Wallet payments count as cash.

### 10. Dispensing record
**Where:** Pharmacy & stores › Pharmacy › Dispensing record (also the home shortcut **Dispense prescriptions**) · **Route:** `/pharmacy/queue` · **Used by:** Pharmacist (`pharmacy.queue.read`, `pharmacy.dispense` or `pharmacy.ip.issue`)

**Purpose.** The e-prescriptions waiting to be dispensed, oldest first. A prescription arrives here the moment the doctor signs it.

**What it shows.**
- A subtitle saying the list updates by itself and that **F2** opens the next prescription.
- Tabs **Out-patients (n)** and **In-patients (n)**.
- Filters: **Search** (name, UHID, mobile, prescription number); **Status** — **Still to dispense** (waiting and partly dispensed; the default), **Waiting**, **Partly dispensed**, **Dispensed**, **Closed or cancelled**; **Include finished** (not while a status is chosen).
- 50 per page:
  - **Waiting** — minutes, red and bold from 20 minutes; a dash once finished;
  - **Patient** — name, age and gender, UHID;
  - **Prescription** — number and **Signed** time;
  - **Prescriber**;
  - **Items** — the count, or "x of y left";
  - **Notes** — **Controlled**, **Safety override**, **Refill**;
  - **Status** — **Waiting**, **Partially dispensed**, **Dispensed**, **Cancelled**.
- Empty: **No one is waiting**, **No in-patient prescriptions waiting** or **No prescription matches**.
- Restricted patients appear as initials, "(restricted)"; the UHID and prescription number stay visible.

**What you can do.**
- **Open next (F2)** — opens the oldest prescription in the current tab, status filter and search. F2 works anywhere on the page, even in the search box. "No one is waiting" when there is none.
- Click a row → 11. Dispense a prescription.
- **Counter sale** (`pharmacy.sales`) → see 07-pharmacy-stores-and-finance.md, Counter sale.

**Rules and checks.**
- Only signed prescriptions appear. The list refreshes by itself when a doctor signs, another counter dispenses, or a prescription is closed or cancelled.
- Out-patients and in-patients are kept apart. In-patient prescriptions are issued to the ward and charged to the IP account (→ see 03-inpatient.md).

### 11. Dispense a prescription
**Where:** opened from the dispensing queue (a row, or F2), from **Next prescription** after a hand-over, and from the pharmacy overview and refill requests (→ see 07-pharmacy-stores-and-finance.md) · **Route:** `/pharmacy/queue/$entryId` · **Used by:** Pharmacist — viewing needs any queue permission; dispensing to out-patients and acknowledging overrides need `pharmacy.dispense`; issuing to the ward needs `pharmacy.ip.issue`; closing needs either; refills need `pharmacy.refills`

**Purpose.** Make up one prescription: the quantities and batches, a scan check and any substitution; for an out-patient, the payment, the pharmacy invoice and labels; for an in-patient, the issue to the ward. Part supply is allowed: what is left stays in the queue.

**What it shows.**
- The patient banner: name, UHID, age and gender, phone, blood group, category, VIP or deceased, payer, allergies (or "no known allergies") and alerts.
- **Prescription *number*** with its status, and **In-patient: issue to the ward** or **Refill** where they apply; the prescriber with **Reg.** (the registration number) or **Prescriber not recorded**; **Signed *time* · waiting since *how long***; **Refills: x of y left until *date***.
- The visit's out-patient steps strip.
- Banners: **Updated at another counter** (**OK**); **Fully dispensed** or **Closed** with the reason; store problems (**No pharmacy store is set up**, **Your account cannot see the pharmacy store list**, **Could not load the stores** with **Retry**); **Prescribed over a safety alert**.
- On the left: **Medicines**, and for out-patients **Paper sale** and **Counselling**. On the right: **Controlled medicines**, **Bill** (out-patients) or **Issue to the ward** (in-patients), the checks and the main button.

**What you can do.**
- Set quantities and batches, scan, swap a product and give reasons (→ the sections below).
- **Dispense and bill ₹*amount* (F9)** for an out-patient, or **Issue to ward (F9)** for an in-patient.
- **More actions**: **Open patient profile**, **Authorise refills**, **Request a refill**, **Close prescription**, **Dispensed on paper (downtime)** (→ Menu: More actions).

**Rules and checks.**
- The main button works only when:
  - the entry is open and the user holds the permission;
  - a store is chosen;
  - at least one line has a quantity and batches;
  - every override on the lines has been acknowledged and no line has a problem;
  - any batch given out of expiry order has a reason;
  - the controlled-medicines tick is given (where shown);
  - the allergy and interaction check has been answered;
  - for an out-patient, also: a discount of 0–100%, payments equal to the bill (except under free treatment), and complete paper-sale details if that is ticked.
- Messages: **Fix the highlighted lines to continue.**; "Your account can view this prescription but cannot dispense" (or "…issue to the ward").
- The hand-over is also refused for:
  - a restricted antibiotic without a stewardship approval (a request still pending in its first 24 hours lets it through; → see 03-inpatient.md, Antibiotic approvals);
  - a price above the NPPA ceiling;
  - a discount above the hospital limit (10% as shipped);
  - a missing controlled-medicine confirmation;
  - payments that no longer match after a stock or price change (the bill is refreshed).
- Opening the entry is access-checked and recorded. Leaving with unsaved choices asks first.
- On hand-over:
  - stock comes off the chosen batches;
  - controlled lines go into the controlled-drug register with the patient, prescriber and registration number;
  - an out-patient gets a pharmacy tax invoice (the hospital code, PH, the year and a number);
  - an in-patient issue gets an issue number and is charged to the IP running bill;
  - the patient's medication history is updated;
  - the visit's Pharmacy and Pharmacy bill steps complete once nothing is left to give or to pay.

#### Section: Prescribed over a safety alert
- Shown for lines the doctor signed over a blocking alert (an allergy, a contraindicated interaction, a dose above the maximum): the **Prescriber's reason** and the lines with their alerts.
- **What you did about *medicine*** (optional) and **Acknowledge** → "Acknowledged by *name* on *time*".
- An unacknowledged line cannot be dispensed or issued. The doctor who signed cannot acknowledge it. Without `pharmacy.dispense`: "A pharmacist acknowledges this before it is dispensed." A refill approved over a lapsed registration is flagged in the same way.

#### Section: Medicines
- Columns:
  - **Prescribed** — the medicine, generic name, strength and form, directions; **Controlled**, schedule and cold-chain badges; "Giving *product* (substitution)" or "(same generic)"; under them "*n* left to give" ("of *prescribed*" once some was given) and "*n* in stock" or **Out of stock**;
  - **Give now** — filled in with the most that can be given (the smaller of what is left and the stock that can be given); 0 shows **Skipped**; under it the amount (out-patient, after discount) or charge (in-patient, at MRP);
  - **Batch** — chips with batch, expiry and quantity (MRP and supplier on hover); **FEFO** (**Earliest expiry first**, suggested) or **Picked** (**Or take one batch (the pack in hand)**); unusable batches are greyed (on hold, expired, no free stock, expiring within 90 days for an out-patient, or expiring before the course ends for an in-patient);
  - ⇄ **Give a generic equivalent (brand substitution)**.
- What is left to give sits under the medicine and the amount under the quantity so that the lines fit beside the bill at a 1280 px window (PC check of 21 Dec 2026).
- Shelf life, out-patient: a batch that expires within 90 days is never given. When only short-dated stock is left, the line says "What is in stock expires within 90 days: not sold at the counter" and starts at nothing to give; the other medicines can still be given. A prescription entered from a paper sale needs only **Reason for selling *medicine* short-dated** (at least 10 characters, recorded), asked for beside the bill.
- Shelf life, in-patient: the days covered, at least to the end of tomorrow and at most 7 days.
- **Scan to check a medicine**: "*medicine* is on this prescription"; "…is not being given on this prescription"; "batch *n* picked"; "Pick another batch, or put this one aside"; "Nothing in this store has the code …". Barcode tags are printed from the stock screens (→ see 07-pharmacy-stores-and-finance.md).
- **Dispensing from** — the store, where there are several (remembered on the computer, separately for OP and IP).
- Line problems, in red: "Only n remain to be supplied on this line."; "Batch X expires on *date*, within 90 days. Pick a longer-dated batch: there is stock."; "Only n in stock expires after 90 days. Lower the quantity: the counter does not sell short-dated stock."; "Everything in stock expires within 90 days. The counter does not sell it."; "Only n in stock that lasts the N-day course. Lower the quantity to supply part now."; "Out of stock (no batch lasts the N-day course)."; "Batch X has only n…"; "The chosen batch is no longer in this store."; "Choose the product to give: this line has no item from the drug master."; a missing substitution reason or consent.
- In-patient short-dated stock: **Issue short-dated stock?** with a **Reason** and **Issue with this reason**; the expiry prints on the slip.
- A different form or release (for example SR instead of plain): **Clinical reason for giving *product* for *medicine*** (at least 10 characters), **Reason for the substitution of …** and the tick **The prescriber agreed to giving …**.

#### Dialog: Give another product for *medicine*
- "Only a product with the same generic name and strength can be given." **Search by generic name**; each result shows the stock, MRP, nearest expiry and **Equivalent** or **Different medicine**.
- A different generic or strength cannot be chosen. A brand for a generic prescription: "Same generic as prescribed: no consent needed." Replacing a brand the doctor named needs **Reason for the substitution** and **The prescriber agreed to this substitution**.
- **Use this product**, **Cancel**, **Give the prescribed item**. The invoice notes "Substituted with the prescriber's consent for: …".

#### Section: Paper sale (out-patients)
- **Sale written on paper during a downtime**: **Sale number on the paper** (required) and **Sold on the paper at** (required; not in the future; at most 72 hours back). Stock comes off now, and the checks are judged as at the paper time.

#### Section: Counselling (out-patients)
- **Advice given to the patient**, printed on the invoice as **Advice**.

#### Section: Controlled medicines
- Lists the H1, X and narcotic lines; tick **I have checked the prescription, the patient's identity and the quantity**. The pharmacy registers are in 07-pharmacy-stores-and-finance.md (Drug registers; Narcotic accounts (NDPS)).

#### Section: Bill (out-patients)
- **Discount %** (0–100; "Up to the hospital limit (usually 10%)").
- **MRP value**, **Discount (x%)**, **Taxable value**, **CGST (included)**, **SGST (included)**, **Round off**, **To collect**.
- Payment: **Cash**, **Card** (**RRN or approval code**), **UPI** (**UPI reference (UTR)**), **Credit (pay later)**; **Amount** (blank = the balance); **Take on terminal** or **Already paid on the terminal**; **Split payment** (up to 6 parts); **Cash received (optional)** works out **Return ₹…**.
- The payments must equal the bill exactly (**Payments match the bill**). **Credit (pay later)** leaves a balance due (→ see 07-pharmacy-stores-and-finance.md, Invoices and returns).
- Free treatment by law: "These medicines are given free of cost (…). Take no payment."; the invoice says so.

#### Section: Issue to the ward (in-patients)
- **Charged to the IP account at MRP**, with the total. No discount, payment, counselling or paper sale (→ see 03-inpatient.md).

#### Section: Checks before the hand-over
- The allergy and interaction check (out-patients; it runs for a refill, or when the prescription is dispensed more than a day after it was signed):
  - **The allergy and interaction check stops this** — needs a **Clinical reason for dispensing it anyway** (at least 10 characters);
  - warnings need no reason;
  - findings the doctor already overrode do not block;
  - if it cannot run: "could not be run now. It runs again when you dispense."
- Expiry order: "*medicine*: batch *earlier* goes first" → **Pick in expiry order**, or **Reason for giving batch *n* of *medicine*** (at least 10 characters; recorded).
- **Print receipt** (on) and **Print labels** (off), remembered on the computer.

#### Dialog: Dispensed / Issued to the ward
- Out-patient: the patient, **Invoice *number***, the amount, **Paid ₹… · ₹… due**, and **Tell the patient what the allergy and interaction check found** where it found something. In-patient: **Issue *number*** and the amount charged to the IP account.
- **Print receipt** — the 80 mm **PHARMACY TAX INVOICE**: patient, prescriber and registration number, prescription number and date, batch, expiry, HSN, quantity × MRP, GST %, CGST and SGST, round-off, payments, balance, any substitution note, advice, pharmacist and store.
- **Print slip** (A5 ward slip, in-patients). **Print labels** — 50 × 25 mm, one per medicine: patient, medicine and quantity, directions, batch, expiry, date and hospital.
- **Next prescription** opens the next one in the same tab (or returns to the queue with "No one else is waiting"). Closing the dialog returns to the queue.

#### Menu: More actions
- **Open patient profile** (→ see 01-op-front-desk.md, Patient profile).
- **Authorise refills** (`pharmacy.refills`; an original OP prescription, not cancelled, with no controlled lines):
  - **Number of refills** (at least 1 and at least those already used; at most 12), **Valid until** (after today; 90 days ahead by default), **Authorised by** (at least 3 characters); "For chronic medication only."
  - If the prescriber's registration has lapsed: **The prescriber's registration has lapsed**, **Clinical reason for going ahead** (10–1,000 characters) and **Record the refills anyway** (recorded).
  - Result: "n refills authorised until *date*".
- **Request a refill** (a dispensed OP prescription with refills left and still valid): **Preferred pickup date** (within 30 days), **Notes**, **Raise request**. The request is approved under Refill requests (→ see 07-pharmacy-stores-and-finance.md, Refill requests) and comes back to the queue as entry *prescription*/R*n*.
- **Close prescription** (open entries):
  - **Reason** (at least 3 characters); for a visit's own OP prescription, **Why the rest was not dispensed** — **The patient declined it**, **The patient bought it outside** or **It is not in stock**;
  - partly supplied lines count as supplied, and lines not started are cancelled;
  - the entry becomes **Dispensed** if anything was given, otherwise **Cancelled**, and the visit's Pharmacy step completes.
- **Dispensed on paper (downtime)** (open OP entries; `pharmacy.dispense`): **Dispensed on the paper at** (required), and **Sale number on the paper** and/or **Note** (at least one); **Close as dispensed**. Enter the paper sale through Counter sale first (→ see 07-pharmacy-stores-and-finance.md, Counter sale).

#### A finished prescription
- A banner and a table of Medicine, Prescribed, Given and Status. No controls and no label reprint; invoices are reprinted from Invoices and returns (→ see 07-pharmacy-stores-and-finance.md).

### 12. Video consultations
**Where:** Virtual care › Virtual care › Video consultations (only while video consultations are switched on); also the home shortcut **Video consultations**, the home tile, and **Video** on a video appointment in My worklist · **Route:** `/telehealth` · **Used by:** Doctor, Nurse, Front office (`telehealth.sessions.read`); joining a call: Doctor (`telehealth.consult`); creating, re-sending links and cancelling: Doctor, Nurse, Front office (`telehealth.sessions.manage`)

**Purpose.** Who is booked for a video consultation, who is in the virtual waiting room, whether the join link was sent, and the way into each call. Patients join from the SMS/WhatsApp link or the patient portal and wait until the doctor admits them.

**What it shows.**
- A warning bar when someone is waiting: "*patient* is waiting for *doctor*." or "*n* patients are waiting for their doctors." Doctors get **Join**, which opens the first consultation with someone waiting (not on Last 7 days).
- Tabs **Today**, **Next 7 days**, **Last 7 days**.
- Filters: **Only my consultations** (on for users linked to a doctor), **Doctor** (**All doctors**), **Status** (**Any status**, **Scheduled**, **Patient waiting**, **In progress**, **Completed**, **Cancelled**, **Missed**).
- Columns: **Time** (with the day), **Patient** (name, age and sex, UHID, appointment number), **Doctor**, **Status** (a waiting patient shows "waiting n min" in red; a completed consultation its length), **Join link** (**Sent** or **Not sent**).
- Empty: "No video consultations today", with a hint. The list updates by itself.
- A restricted patient shows as "Restricted patient"; for a sensitive category the name is hidden.

**What you can do.**
- Open a consultation (a row, or … › **Open**) → 13. Video consultation.
- **Join** / **Rejoin** (doctors; Scheduled, Patient waiting or In progress).
- **New video consultation** (`telehealth.sessions.manage`):
  - **Patient** (required), **Department**, **Doctor** (required; yourself if you are a doctor), **Date and time** (required; 10 minutes from now by default), **Length** (10, 15, 20, 30, 45 or 60 minutes; 15 by default);
  - **Send the join link to the patient by SMS/WhatsApp now** (on by default);
  - **Create consultation** — it is **Scheduled** and the link is shown.
- Video appointments booked at the desk create their consultation and send the link by themselves (→ see 01-op-front-desk.md, Book appointment).
- The link dialog: **Link sent to the patient**, or **Share the link with the patient** ("The link could not be sent automatically. Read it out or send it from the hospital phone."); the full link and how long it works; "Any earlier link for this consultation no longer works."; **Copy link**, **Done**.
- **Send a new link** (… menu; open consultations).
- **Cancel consultation** (… menu; Scheduled or Patient waiting): **Reason** (required, up to 300; "To cancel the appointment too, cancel it from the appointment desk instead."); **Keep it** / **Cancel consultation** → "Video consultation cancelled – The join link no longer works."

**Rules and checks.**
- Missing fields: "Choose the patient.", "Choose the doctor.", "Choose the date and time."
- A consultation in progress or closed cannot be cancelled. Cancelling it does not cancel the appointment; cancelling the appointment cancels a consultation that has not started.
- The link works from 30 minutes before the time (a hospital setting) until 2 hours after the booked end, or until the consultation closes or a new link is sent.
- Anyone with the link can ask to join, but only the doctor admits. Five failed tries on one link, or twenty from one network address, block joining for 15 minutes.
- For a patient in a protected category whose mobile number is shared with others, the link is not sent; the patient joins from the portal.
- A consultation that never started is marked **Missed** an hour after its booked end.
- With video consultations switched off: "Video consultations are turned off" — book in person. Existing bookings stay so that they can be moved or cancelled.

### 13. Video consultation (call screen)
**Where:** opened from Video consultations (a row, **Join**, **Rejoin**, or **Join** on the waiting bar) or **Join** on the home tile · **Route:** `/telehealth/$sessionId` · **Used by:** Doctor runs the call (`telehealth.consult`); Nurse and Front office see the record, send a new link or cancel (`telehealth.sessions.read`, `telehealth.sessions.manage`)

**Purpose.** The doctor's console for one video consultation: see who is waiting, check identity, record consent, admit, talk by video, audio or chat, and end. A closed consultation shows its record and chat transcript.

**What it shows.**
- **Video consultation**, with the time and doctor.
- The patient banner (name, UHID, sex, age, masked phone, payer, allergies and alerts, updated live) with **Patient profile** (→ see 01-op-front-desk.md, Patient profile), **Open chart** (in a new tab, or a second window in HC360 Desktop) and, once the visit exists, **Notes and prescription** (opens the patient's chart in a new tab).
- For a doctor on an open consultation (Scheduled, Patient waiting, In progress): the video area, call controls and notices, and side tabs **Waiting room**, **Chat** and **Details**. "Preparing the call…" while it loads.
- For everyone else, and for closed consultations: the consultation record (→ The consultation record).
- "This patient record is restricted" for a restricted record.

**What you can do.**
- The doctor joins on opening; the computer asks for the camera and microphone.
- **Admit** (from the waiting room) — asks for consent first when none is on record (→ Dialog: Consent to a video consultation). The first admit makes the consultation **In progress**, starts the clock and creates the visit.
- **End consultation** (In progress) → **End the consultation?** — "The call closes for everyone and the patient's link stops working. Notes and the prescription are written against the visit afterwards."; **Call quality notes (optional)** (up to 500); **Continue the call** / **End consultation**. It becomes **Completed**, with its length: "Consultation ended – Write the notes and the prescription against the visit."
- **Leave** (before the start). Leaving during the call asks **Leave the video call?** ("…the patient waits for you to come back. To finish, choose End consultation instead."; **Stay in the call** / **Leave call**). **Rejoin** reconnects.
- **Send a new link** and **Cancel consultation**, as on Video consultations.

**Rules and checks.**
- Only doctors run calls; any doctor with `telehealth.consult` in the same branch can. In another branch: "This consultation belongs to another branch. Switch facility first." The usual chart access rules apply.
- No start (by **Admit** or **Start consultation**) without the patient's consent to a video consultation on record — given in the portal, on the desk's consents panel, or here. Withdrawing consent during a call does not stop it.
- Starting opens a **Telehealth** visit once (self-pay, no token), moves the appointment to "in consultation", and adds the teleconsultation charge at the doctor's fee for the cashier (→ 9. OP billing). If that fails: "The visit was not created – … Notes and prescriptions need the visit." with **Try again**.
- The note and e-prescription are written in the EMR as a **Teleconsultation** encounter (→ 3. Consultation). **Notes and prescription** opens the chart's Encounters tab; a consultation started there with **Start encounter** is not tied to the video visit (how the two are linked is unclear). Telemedicine rules are checked when the prescription is signed, and the patient gets an SMS that the prescription is in the portal.
- **End consultation** is possible only once the consultation is in progress; cancelling only before. Admits, declines and removals are recorded.
- If video consultations are switched off during a call: "Video consultations have been turned off – A call already running can be finished, but nobody else can join."

#### Video area and controls
- The patient's video large and your own small (mirrored), or a camera-off tile; the name in the corner; **Click to hear *name*** when sound is blocked.
- Messages:
  - **Joining the consultation…**;
  - **Waiting for *patient* to join** ("…from *n* minutes before the time…");
  - the waiting list with **Decline** / **Admit**;
  - **Connecting video with *name*…**;
  - **The connection was interrupted. Reconnecting…** (up to 3 tries);
  - **The video could not connect** ("The network may be blocking it. Try again, or continue by chat and phone.") with **Try again**;
  - **Waiting for *name* to reconnect**; "*name* · audio only";
  - **Could not join the consultation** with **Try again**;
  - **The consultation has ended.**;
  - "Connection to the server lost. Reconnecting… the call may continue."
- Controls: **Mute** / **Unmute** (Ctrl+Shift+M); **Camera off** / **Camera on** (Ctrl+Shift+O); **Audio only** (recorded on the consultation); a quality indicator (**Good**, **Fair**, **Poor**, **Measuring…**, **Not connected**; hover for delay, loss and speed); **End consultation** or **Leave**.
- Quality is measured every 5 seconds: **Poor** above 400 ms delay, above 5% loss or video below 150 kbps; **Fair** above 200 ms, above 2% or below 350 kbps. The worst figures are kept.

#### Notices under the video
- Camera and microphone problems, each with **Try again**: blocked ("Allow it (in HC360 Desktop or the browser site settings)…"), none found, a page that is not secure (https), or no camera / camera in use — then audio only ("The patient hears you but cannot see you.").
- After two poor readings: "The connection is weak. Switching to audio only usually keeps the call going." with **Switch to audio only**.
- No consent on record: **Record consent**.
- Recording: **Ask for consent** or **Not recording** (→ Dialog: Consent to record).
- **The visit was not created**, with **Try again**.

#### Tab: Waiting room
- A red counter of people waiting.
- **In this call**: the people admitted (**Patient (portal)** or **Guest (SMS link)**, "admitted hh:mm, in the call" or "…not connected since hh:mm").
- The waiting list: each join is listed separately, with the name the person typed, how they came, when, and how long they have waited (red after 10 minutes).
- A warning when someone is already admitted while others wait. Empty: "No one is waiting", with the link status ("Link sent n times, last at …", "It works until …", or "The link has not been sent yet").
- Actions: **Admit** / **Decline**; **Admit everyone…** (two or more waiting; "Admit all *n* people waiting?" lists the names); **Remove from call** (asks first; the person leaves on all their devices); **Send a new link** (`telehealth.sessions.manage`; nobody waiting).
- Guests appear only by the name they gave. A declined person who tries again appears as new. HC360 Desktop shows a background notice "Someone is in the waiting room for your video consultation." (no names).

#### Tab: Chat
- Messages with the sender and time, your own on the right; an unread counter. Empty: "No messages yet. Use chat for spellings, instructions or when the audio is poor."
- **Send** (Enter; Shift+Enter for a new line; up to 2,000 characters). "Chat opens when you join". Messages are kept with the consultation; "Message not sent" on failure.

#### Tab: Details
- **Status**, **Booked for**, **Appointment**, **Started**, **Ended**, **Duration** (running), **Visit** ("Created: write notes and the prescription against it", "Created when the consultation starts", or "No visit"), **Recording consent** ("Patient agreed at …", "Patient declined at …", "Not asked"), **Audio only** ("Used during the call"), **Quality notes**, **Cancelled because**, **Join link**, **Chat messages**, and a **Who joined** table (role, admitted at, **Joined**, **Left** or "In the call", **Worst connection**).
- **Start consultation** (doctor, before the visit exists) — starts the clock and creates the visit even with nobody admitted. **Recording consent**. **Send a new link**.

#### Dialog: Consent to a video consultation
- "No consent on record – *patient* has not consented to be seen by video. Ask them, by phone or in the chat, and note their answer before you admit them."
- **What the patient was told and agreed to** (required, up to 800; filled in with wording based on the Telemedicine Practice Guidelines 2020).
- **The patient agrees** saves the consent to the patient's consents (until withdrawn), then admits the chosen people; **Not now**.

#### Dialog: Consent to record
- "Do you agree to this consultation being recorded for your medical record?"; **What the patient was asked and agreed to** (at least 10 characters); **Patient agrees** / **Patient declines** / **Not now**.
- HC360 itself never records the call. **Not recording** hides the notice.

#### The consultation record
- Shown for closed consultations, and to staff who are not doctors. Nurses and front office on an open consultation read: "Only doctors run video consultations. You can send the patient a new link or cancel the consultation here."
- **Consultation** facts, with **Send a new link** (open) and **Cancel consultation** (open, not in progress), both needing `telehealth.sessions.manage`.
- **Chat transcript** — "Kept with the consultation record"; read-only.

## Dashboard tiles and shortcuts

**Quick actions (home page shortcuts)**
- **My patients** — "Today's queue, results and unsigned work" → My worklist (`clinical.emr.read`).
- **OP billing** — "Bill a visit and collect payment" → OP billing (`billing.op.create`).
- **Dispense prescriptions** — "Open the e-prescription queue" → Dispensing record (`pharmacy.dispense`).
- **Video consultations** — "See who is waiting and join" → Video consultations (`telehealth.consult`; only while video consultations are switched on).
- The same modules also offer **Collect deposit** (→ see 03-inpatient.md), **Counter sale** (→ see 07-pharmacy-stores-and-finance.md) and **Raise ward indent** (→ see 03-inpatient.md).

**Home dashboard widgets**
- **Results to review (n)** (`clinical.emr.write`; users linked to a doctor) — "n with critical findings" or "Newest released reports for your patients"; up to 6 reports, each opening the result review (→ 1. My worklist, Dialog: Result review); **Open worklist**. Empty: "Nothing to review. New reports appear here when the lab releases them."
- Clinical task tiles (`clinical.emr.write`; users linked to a doctor) — **Waiting for you** ("Today's queue"), **Unsigned encounters**, **Unsigned notes**, **Draft prescriptions**, **Results to review**, **Chart deficiencies** ("Assigned by medical records"). Each tile opens My worklist.
- **Today's collections** (`billing.payments.collect`) — for staff who run cash shifts (`billing.shifts`): today's net collection across counters (after refunds), IP advances, bills finalised, a bar for each payment mode, "N shifts still open" and **Day-end report**; for others, the total and count of today's receipts, with **Receipts**.
- **Discounts awaiting approval** (`billing.discounts.approve`) — the 5 oldest requests (patient, amount, reason, who asked, when); a click opens the decision; **All requests** (→ see 07-pharmacy-stores-and-finance.md, Discount approvals).
- **Pharmacy queue** (pharmacy counter staff, e.g. `pharmacy.dispense` or `pharmacy.sales`) — tiles **OP waiting**, **IP prescriptions**, **Ward indents** and today's sales (amount and count); the average wait; the 5 oldest out-patient prescriptions (items left, **Controlled**, minutes waiting, red from 20); **Open queue**. The tiles and **Open queue** open the queue; the rows do not.
- **My video consultations today** (users linked to a doctor) or **Video consultations today** (`telehealth.sessions.read`; only while video consultations are switched on) — the numbers waiting (red when above 0), in progress, to come and done; up to 5 open consultations, waiting ones first (patient, time, doctor, wait); **Join** for doctors, the status for others; **Open** goes to the list.
