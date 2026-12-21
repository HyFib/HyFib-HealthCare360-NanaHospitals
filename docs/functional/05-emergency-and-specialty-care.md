# Emergency, blood bank, dialysis, physiotherapy, MTP and medical records

This part covers the clinical units that keep their own boards and registers beside the out-patient and in-patient journeys. They are the emergency department (ER board and MLC register), the blood bank, the dialysis unit, physiotherapy, termination of pregnancy under the MTP Act, and the medical records department (coding, chart completion, record requests, the ICD catalogues, birth and death registers and disease surveillance). The users are emergency doctors and nurses (the front desk watches the ER board), blood bank officers with the ward doctors and nurses who ask for blood, dialysis technicians and nurses, physiotherapists, and the MRD officer, who also keeps the MTP register.

## How the work flows

### Emergency

1. **Arrival.** The front desk registers the patient (a new patient can be registered with **Age only** when the date of birth is not known) and checks them in with **Visit type** **Emergency** (→ see 01-op-front-desk.md, Register patient and Check in). The desk can also switch on **Medico-legal case (MLC)** and type an **MLC number**. The emergency visit opens a case on the **ER board** at once, as **Not triaged**. Its arrival reads **Referred in** when the check-in's **Referred by** is a doctor or a hospital, otherwise **Walked in**; the triage's **Arrival** corrects it (108 ambulance, brought by police). The ER screens have no registration of their own, and there is no separate unknown-patient registration.
2. **Bay.** A nurse or doctor opens the case and puts the patient in a free bay (**Put in bay**).
3. **Triage.** The nurse fills in the **Triage** tab: chief complaint, the ESI decision points and the vitals. HC360 shows the ESI level as they type. **Save triage** puts the level on the board and the vitals on the patient's chart. Triage can be repeated; the board shows the latest.
4. **First look.** The doctor opens the case and, on the **Doctor** tab, clicks **I am seeing this patient**. This records the door-to-doctor time and starts the visit.
5. **Treatment.** Investigations, medicines and notes for the emergency visit are written in the doctor's EMR consultation (→ see 02-op-doctors-desk.md, EMR consultation). Blood is asked for with **Request blood** (Blood bank, below). The ER board itself holds no orders or notes.
6. **Medico-legal case, when it is one.** On the **Medico-legal** tab the doctor enters the case in the MLC register (who brought the patient, the alleged cause, the injuries, the police station). The register gives it an MLC number. The doctor informs the police and records **Police informed now** within the hour. The doctor writes the **Wound certificate** and signs it. For a sexual assault, the doctor records the medical examination and, within seven days, the report sent to the investigating officer. A visit the desk marked MLC at check-in shows **MLC** on the board, but it reaches the MLC register only when a doctor enters it here.
7. **Disposition.** On the **Doctor** tab the doctor records where the patient goes:
   - **Discharged**: the case and the emergency visit close.
   - **Admitted**: the ER case closes. The patient is then admitted on **Admit patient** with the source **From casualty / ER**; the stay goes on as its own visit (→ see 03-inpatient.md, Admit patient).
   - **To the operation theatre**: there is no disposition of that name. Record **Admitted**, admit the patient, and book the operation with priority **Emergency** (→ see 04-operation-theatre.md, Book surgery).
   - **Referred to another hospital**: the hospital is named.
   - **Left against medical advice** (LAMA): with the declaration. It records who signed or refused, the doctor who explained the risks, and a witness who confirms with their own password.
   - **Absconded**: asked for, and another doctor approves it (→ see 09-people-insights-admin.md, Approvals).
   - **Died**: closes at once only with the patient's death certificate (MCCD, Form 4), certified on **Deaths** (below) and confirmed by a second doctor where the hospital asks for that. Without it, the doctor either waits for the certificate and records the death again once it is confirmed, or asks for the post-mortem path (medico-legal deaths) or the emergency override, which a second doctor approves.
   - A medico-legal death or abscondence also needs the police intimation, unless the MLC register already records it.
8. **Off the board.** A closed case leaves the board and frees its bay. Its medico-legal entry stays in the **MLC register**, where the MRD officer can view and print it.

**Status lifecycles**
- **ER case:** **Not triaged** → **ESI 1–5** (triaged; can be triaged again) → seen by a doctor → closed as **Discharged** · **Admitted** · **Referred to another hospital** · **Left against medical advice**. Side exits:
  - **Absconded**: shows **Closing as absconded, waiting for approval**, then closes on approval. It stays open if the request is rejected, withdrawn or out of date (the patient came back).
  - **Died**: closes at once with a settled certificate. Through the post-mortem path or the override it shows **Closing as died, waiting for approval**, then closes on approval. Waiting for the certificate records nothing, and the case stays as it was.
  - A closed case cannot be reopened.
- **MLC entry:** entered (MLC number; can be corrected) → **police informed** (facts locked). After one hour without the intimation it is overdue. For a sexual assault: examination recorded (can be corrected) → **report sent** to the investigating officer (due within 7 days of the examination).
- **Wound certificate:** saved (draft, can be changed) → **signed** (never changes).
- **Bay:** free → taken → free again. It is freed by **Free the bay**, by a move, by the disposition, or by asking for an abscondence.

### Blood bank

**Getting blood to a patient (request → cross-match → issue → transfusion → reaction)**

1. **Ask for blood.** A doctor or nurse fills in **Request blood** (component, units, urgency, indication). A doctor's blood order in the EMR (whole blood, PRBC, FFP, platelets or cryoprecipitate) creates the same request; a Stat order becomes an **Emergency** request. An emergency request alerts the blood bank at once. The ward sends the patient's sample to the blood bank.
2. **Emergency only.** If waiting for a cross-match would endanger life, the treating doctor opens the request and uses **Authorise uncrossmatched release** (O Rh(D)-negative red cells, or AB plasma for an ungrouped patient).
3. **Group the sample.** The blood bank officer opens the request from **Blood requests** (emergencies first) and records the patient's group, with when and by whom the sample was drawn. A patient the blood bank has not grouped before waits for a second sample, drawn separately and grouped by another officer (the two-sample rule). In an emergency the doctor can **Authorise blood on one sample** instead.
4. **Cross-match.** From **Compatible units** (first expiry first) the officer uses **Record cross-match**. A compatible result reserves the unit for the patient, valid for 72 hours from when the sample was drawn.
5. **Issue.** An officer scans the bag under **Issue a unit**, names the ward staff collecting it and uses **Issue unit and print slip**. One officer may not group, cross-match and issue the same unit. The issue slip goes with the bag.
6. **Transfuse on the ward.** On **Nursing station › Blood**, two staff do the **Bedside check** (wristband, bag, consent, baseline observations; the second person confirms with their own user name and password), then **Start transfusion**, record **Observations** at 15 minutes and later, and **End transfusion** (completed or stopped). → see 03-inpatient.md, Nursing station (Blood tab).
7. **Unused unit.** The bag goes back to the blood bank: **Return** on the request page. It goes back to stock only within 30 minutes of issue with the cold chain kept; otherwise it is discarded.
8. **Reaction.** The ward stops the transfusion and uses **Reaction** on the issued unit (request page). Reporting marks the transfusion stopped, puts the donation's other units on hold, alerts the blood bank and opens an incident in the Quality register.
9. **Investigate.** The blood bank works it on **Transfusion reactions**: **Start investigation** → **Classify** → **Close** with the HvPI classification, imputability and findings. Lowering a reaction waits for the blood bank medical officer's approval.

**From donor to stock**

1. **Donors** → **Register donor** → **Screen donor** (measurements and questionnaire).
2. Eligible → **Collect donation** within 12 hours of the screening → the donation (bag) page opens.
3. **Separate components** (plasma, platelets and cryoprecipitate within 8 hours of collection) → the units are created in quarantine and their labels print.
4. **Grouping and TTI screening**: one officer enters the group and the five markers (**Save results**); another officer checks them and uses **Verify results** → the units leave quarantine and count as stock on **Blood stock**.
5. A reactive marker discards every unit of the donation, defers the donor and alerts officers to recall the donor.
6. Day to day: **Blood stock** and **Blood units** (find, relabel, discard, release a hold). Every night units past expiry become **Expired**.

**Status lifecycles**

- **Blood request:** **Waiting for sample** → **Grouped — cross-matching** → **Ready to issue** (every unit asked for is reserved) → **Partly issued** → **Issued**. Side exits: **Cancelled** (by hand, when its EMR order is cancelled, or at discharge for a request made during the stay), only while no unit has been issued; **Closed** (by the blood bank, or when its EMR order is cancelled), from **Partly issued**, when no more units are to come. A unit returned from the ward no longer counts as issued, so the request reopens for it, unless it was closed. **Second sample needed** shows beside the status while the two-sample rule waits.
- **Blood unit:** **Quarantine — not for issue** → **Available** (results verified) → **Reserved (cross-matched)** → **Issued**; returned in time with the cold chain kept → **Available** again. Side exits **Discarded** (by hand, reactive screening, returned late or warm, donation implicated by a reaction) and **Expired** (nightly). **Reserved** goes back to **Available** when the request is cancelled or closed, a repeat cross-match is incompatible, the patient's grouping is held, or a reaction hold falls on the unit. **On hold (reaction)** is a flag shown beside the status.
- **Donation:** **Collected — to separate** → **Separated**; side exit **Discarded** (reactive screening). Its screening: **Results pending** → **Awaiting verification** → **Cleared** (or **Released by one officer** where no second officer is on duty); side exit **Reactive**.
- **Transfusion (ward):** **Not started** → **Running** → **Transfused** or **Stopped**; side exit **Returned**.
- **Transfusion reaction:** **Reported** → **Under investigation** → **Closed**.
- **Donor:** **Can donate** · **Can donate from *date*** (minimum interval) · **Deferred until *date*** · **Permanently deferred**.

### Dialysis

The dialysis unit sees its patients on a weekly schedule. Each patient is dialysed only on a machine kept for their infection (sero) category, and every machine is disinfected after every session.

1. **Enrol the patient.** **Dialysis patients** › **Enrol patient** → choose a registered patient (registration → 01-op-front-desk.md) → fill in the dialysis profile (dry weight, usual shift, dialysis days, access, dialyzer reuse) → **Enrol patient**. A new patient is **Awaiting serology** until their infection status is recorded from a verified lab result (**Change infection status**; lab results → 06-diagnostics.md).
2. **Set up the machines** (dialysis technician). **Dialysis machines** › **Add machine**, each machine dedicated to one sero category.
3. **Book.** On the **Dialysis board**, patients due that day appear under **Due today, not booked** → **Book** (or **Book session** on the board or on the patient's profile). Doctors' dialysis orders from the EMR appear under **Ordered, not booked** → **Book** books a session for the order. A machine can be chosen now or later (**Waiting for a machine** › **Assign machine**).
4. **Before dialysis.** Open the session → weight, blood pressure, pulse, temperature, target ultrafiltration → **Save pre-dialysis assessment**.
5. **Connect and start.** Choose a free, disinfected machine of the patient's category and the patient's dialyzer (or register a new one), enter the heparin → **Connect and start dialysis**. The machine shows **In use**.
6. **During dialysis.** **Add reading** every hour (blood pressure, pulse, blood flow, pressures).
7. **Complete.** Weight and blood pressure after, fluid removed, complications → **Complete dialysis** → **Complete session**. The session is billed and the machine now needs disinfection.
8. **Disinfect.** **Record disinfection** on the board or the machines list. Until then the machine cannot take the next patient.

Side paths: **Cancel or mark missed** before the start. A doctor's **Dialysis** order in the EMR waits on the board until its sessions are booked (→ see 02-op-doctors-desk.md, Orders). Its line in the EMR goes **In progress** when the first session booked for it starts, and **Completed** once the sessions ordered are given. If the doctor cancels the line, the sessions still booked for it are cancelled. A change of infection status may wait for a second person (→ 09-people-insights-admin.md, Approvals). Sero-negative patients are re-screened every 90 days.

**Status lifecycles**
- Dialysis session: **Scheduled** → **On dialysis** → **Completed**. While Scheduled the page steps through Machine assigned → Before dialysis → Connected. Side exits, only while Scheduled: **Cancelled** · **Missed (did not come)**.
- Machine: **Available** → **In use** (session started) → **Available** + **Needs disinfection** (session completed) → **Disinfected** (recorded). Side states: **Under maintenance** · **Retired** · inactive (hidden from the board).
- Infection status: **Awaiting serology** → **HBsAg positive** / **HCV positive** / **HIV positive** (made at once) or → **Sero-negative** (waits for a second person). From a positive status to sero-negative or to another positive status → waits for a second person. **Sero-negative** → re-screening recorded at once (due every 90 days).
- Dialyzer: registered (Use 0 of N) → one use per session → **Discarded** (by hand with a reason, or automatically when its uses run out). Single-use patients get a new dialyzer every session.
- Session charge: **Not billed yet** → **Billed** (on completion). If posting fails: **Billing failed** → **Retry billing** → **Billed**.
- Doctor's dialysis order: open (on the board while it has sessions to book; a cancelled or missed session gives its place back) → completed (every session ordered given). Side exit: cancelled, when the doctor cancels its EMR line; its sessions not yet started are cancelled with the reason "Order cancelled: *reason*". The order itself charges nothing: each session is charged when it is completed.

### Physiotherapy

1. **Referral.** A doctor orders physiotherapy with the consultation's orders (→ 02-op-doctors-desk.md, EMR consultation, orders; for admitted patients → 03-inpatient.md). The referral appears on its own in **Physiotherapy referrals**, with the number of sessions ordered. A doctor or physiotherapist can also raise one by hand (**New referral**).
2. **Assess.** The physiotherapist opens the referral → **Record assessment** (initial assessment).
3. **Plan.** **Write treatment plan**: modalities, number of sessions, sessions a week, minutes per session, start date.
4. **Book sessions.** A run of sessions a set number of days apart, up to what the plan allows.
5. **Treat.** Each day the **Physiotherapy worklist** lists the booked sessions. **Record** each one as it is given (it is billed), or move or close it.
6. **Complete.** Once all planned sessions are done, **Complete referral** with a discharge summary, or revise the plan to add sessions. Review and discharge assessments can be added along the way. For a doctor's order, the line in the EMR goes **In progress** with the first session given, and is **Completed** with the referral (→ see 02-op-doctors-desk.md, Orders).

**Status lifecycles**
- Referral: **New — to be assessed** → **Assessed — plan needed** (first assessment) → **In treatment** (plan written) → **Completed** (discharge summary). Side exit: **Cancelled**, only before any session has been given (this also happens when the doctor's order is cancelled before any treatment; and cancelling a referral made from a doctor's order cancels the order's line, with the reason).
- Session: **Scheduled** (can be moved) → **Attended** · **Missed** · **Cancelled**.

### Termination of pregnancy

These screens keep the records the MTP Act asks for: the woman's consent (Form C), the doctors' opinion (Form I), the admission register (Form III) and the monthly report (Form II). They are confidential. Only authorised people see them, and every case opened, printed or exported is recorded in the audit log.

0. **Before the first case** (administrator, → 09-people-insights-admin.md): enter the facility's MTP certificate of approval (Form B) under Administration › Settings. Give the gynaecologists named in it the right to certify. No role has that right by default.
1. **Open MTP case.** The certifying doctor records the woman, her age, the weeks of pregnancy, the consent, the grounds, the rule 3B category (21–24 weeks) or the Medical Board's reference (beyond 24 weeks), and the opinion. The case gets its register serial number and is **Certified, not yet done**. Her patient record moves into the confidential MTP category.
2. **Second opinion** (over 20 weeks). A second registered doctor records their own opinion, either signed in as themselves or by confirming at the same screen with their own user name and password.
3. **Record termination.** Date, method, who performed it, discharge and result. The case is **Terminated**, enters the admission register and can no longer change.
4. **MTP register.** The MRD officer reviews the month's register and the Form II counts, and downloads the register.

**Status lifecycle**
- MTP case: **Certified, not yet done** (over 20 weeks it first waits for the second doctor's opinion) → **Terminated** (locked). Side exit: **Cancelled** (she withdrew her consent or went elsewhere; the case is in no register). **Correct details** works only while the case is Certified, not yet done.

### Medical records

**Discharge → coding → verification**
1. Admitting a patient opens their chart in medical records automatically (→ see 03-inpatient.md, Admit patient). Discharging them (→ see 03-inpatient.md, Admission record, **Complete discharge**) stamps the discharge time on the chart, sets its **Complete by** date to 7 days later, and adds the stay to the **Coding queue** as **To code**.
2. The MRD coder opens the episode from **Coding queue** (or **Overview**, or the **Code discharges** shortcut), adds the doctors' coded diagnoses with one click, codes anything uncoded from the discharge summary, marks the principal diagnosis, adds ICD-10-PCS procedures and clicks **Save codes**. The episode moves to **To verify**.
3. A different coder opens it and clicks **Verify**. Verified coding is what insurance claims take (→ see 07-pharmacy-stores-and-finance.md, Claims) and what the **Morbidity report** counts when based on **Verified MRD coding**.

**Chart completion → archive → retention**
1. In **Patient charts** (overdue charts are also listed on **Overview**), open the chart and click **Check for gaps**. It raises automatic deficiencies: unsigned notes, a missing diagnosis, a missing or unsigned discharge summary, pending coding. **Add deficiency** raises anything else and assigns it to a doctor.
2. Doctors see their deficiencies on their worklist (→ see 02-op-doctors-desk.md, My worklist) and put them right. For example, signing the discharge summary closes its deficiency. MRD can also **Resolve** one with a note.
3. When nothing is open, MRD clicks **Mark complete**. This starts the retention period: 3 years for an out-patient chart, 5 years for an in-patient chart, permanently for a medico-legal case. **Archive** then records where the file is kept.
4. If MRD keeps the file of an out-patient, emergency or check-up visit, or holds an old paper-only file, it opens a chart for it by hand with **New chart**.
5. **Retention period over** lists charts past their keep-until date for the privacy review (→ see 09-people-insights-admin.md, Retention).

**Record request → issue → return or copy**
1. **Record requests** › **New request**: who is asking, their department and the purpose. A patient can also ask through the patient portal. Those requests carry **From portal** (→ see 08-support-and-quality.md, patient portal).
2. **Issue** either lends the file until a **Return by** date or gives a copy. A copy can be issued as documents: each one is made into a PDF and kept exactly as handed over, and **Copy** prints the evidence certificate. A copy for the patient or a court is due within 72 hours of the request.
3. Click **Returned** when a lent file comes back. A lent file past its date shows **Overdue** and counts on the **Files not returned** tile. **Check a copy** tells whether a file someone brings back is one the hospital issued.

**Births and deaths → Registrar**
1. A doctor, nurse or MRD officer records each birth against the mother on **Births** (Form 1, or Form 3 for a still birth). A doctor certifies each death on **Deaths** (medical certificate of cause of death, Form 4), which marks the patient deceased.
2. If the hospital requires it, the certifying doctor asks a second doctor to confirm the certificate. The second doctor confirms it in Approvals (→ see 09-people-insights-admin.md, Approvals).
3. Within 21 days the MRD officer reports each birth and death to the Registrar through the Civil Registration System (CRS). They record the date and the registration number with **Report to Registrar**. After that the entry is locked here. The month's register can be downloaded as CSV.

**Notifiable diseases (IDSP)**
1. Cases are raised automatically: a doctor's diagnosis with a listed ICD-10 code puts a case on the week's P form, and a released positive lab result puts it on the L form (→ see 02-op-doctors-desk.md and 06-diagnostics.md). **Add a case** covers cases the system cannot catch.
2. An outbreak-prone disease alerts the surveillance officers at once. They inform the district surveillance unit within 24 hours.
3. When the week is over, they download each form's line list, upload it to IHIP and click **Record report** by the Monday after. They send a nil report too when there were no cases.
4. Tuberculosis cases do not go on the forms. Each one is notified on Ni-kshay and then closed here with **Record Ni-kshay ID**.

The medico-legal case (MLC) register is under Emergency (the MLC register screen in this part). MRD officers hold `mrd.mlc.register` for it, and they approve **Medico-legal flag cleared** requests for a stay in Approvals.

**Status lifecycles**
- Coding episode: **To code** (badge **Pending**) → **To verify** (**Coded**) → **Verified**. Saving new codes on a verified episode sends it back to **To verify**.
- Chart: **Incomplete** ⇄ **Deficient** (while deficiencies are open) → **Complete** → **Archived**. Side path: a deficiency added to a **Complete** chart turns it back to **Deficient**.
- Record request: **Requested** → **Issued** → **Overdue** (a lent file past its return date) → **Returned**. Side exit: **Requested** → **Cancelled**. A copy, or a request issued as documents, stays **Issued** because there is nothing to return.
- Birth: **Not yet reported** → **Reported**. Side exit: **Entered in error**, only before reporting and only by the person who recorded it.
- Death certificate: **Not yet reported** (**Not yet confirmed** → confirmed, if the hospital requires confirmation) → **Reported**. Side exits: **Entered in error** (unconfirmed certificate, by the certifier), or **Ask to void** → second doctor approves → **Entered in error** (confirmed certificate).
- IDSP case: **Open** → reported on the week's form. Side exit: **Discarded**, with a reason. A tuberculosis case is **Open** until its Ni-kshay ID is recorded.

## Screens

The screens are grouped by unit and numbered through the whole part.

## Emergency

### 1. ER board
**Where:** Clinical › Emergency › ER board · **Route:** `/emergency` · **Used by:** Doctor, Nurse, Front office (`clinical.er.board`; also opens for `clinical.er.triage`, `clinical.er.disposition` or `clinical.er.mlc`). Triage and bays: Doctor, Nurse (`clinical.er.triage`). First look and disposition: Doctor (`clinical.er.disposition`). Medico-legal entries: Doctor (`clinical.er.mlc`). **Bays…**: administrators only by default (`masters.manage`).

**Purpose.** Everyone in the emergency department now, most urgent first, and each patient's case: triage, bay, the doctor's decision and the medico-legal record.

**What it shows.**
- Header line: "*n* in the department · *n* waiting for triage · ESI 1: n · ESI 2: n · …".
- One row per open case:
  - **Triage**: **Not triaged**, or **ESI n · *name***. The levels are 1 Resuscitation, 2 Emergent, 3 Urgent, 4 Less urgent, 5 Non-urgent.
  - **Patient**: name; UHID, age, gender and arrival (Walked in, 108 ambulance, Private ambulance, Brought by police, Referred in). A **Closing as absconded/died, waiting for approval** badge shows when it applies.
  - **Bay**.
  - **Complaint**: the latest triage's, otherwise the reason given at check-in.
  - **In ER**: time since arrival.
  - **Doctor**: the first doctor, with the door-to-doctor time. Before a doctor sees the patient it reads "Waiting", or a red **Needs a doctor now**: an unseen ESI 1 at once, an unseen ESI 2 after 10 minutes.
  - **MLC**: **MLC *number***. It turns red as **MLC: police not told** when an hour has passed since the register entry without the police intimation.
- Order: not triaged first, then ESI 1 to 5, earliest arrival first within each.
- A restricted (VIP) patient you may not open shows initials only.
- With nobody in: "Nobody in the emergency department". The board refreshes every minute and at once when anyone changes a case.

**What you can do.**
- Click a row to open the **case window**:
  - Title: "*name* · *UHID*" with the ESI badge.
  - A line with the arrival time and mode, who saw the patient and when, the disposition, or "*disposition*: waiting for approval (Doctor tab)".
  - The **Bay** panel, the tabs **Triage**, **Doctor** and **Medico-legal**, and **Close**.
- **Bay** panel (Doctor, Nurse; open cases only):
  - It reads "In bay *code* since …", "Not in a bay." or "Left the department."
  - **Put in bay** / **Move to bay** lists the free bays in use as "*code* · *area*". Then **Put in bay** or **Move**.
  - **Free the bay**: "The patient is still in the department" (gone for a scan, moved to a chair).
- **Bays…** (header) opens **ER bays**:
  - Each bay's code, area, the patient in it (with any closing that waits) and an **In use** tick.
  - **New bay** (code) and **Area** (Resuscitation, Acute care, Minor injuries, Observation, Isolation room), then **Add bay**.

**Rules and checks.**
- A bay holds one patient. A bay someone else filled a moment ago is refused: "Bay X has a patient in it. Move them first, or choose another bay."
- A bay out of use takes no new patient; a patient already in it stays until moved. Bay codes are unique. Bays are not charged.
- A case opens as the patient's chart does. A restricted record, or one in a sensitive category you do not hold (for example a sexual-assault case), does not open for you.
- Front office staff see the board and can open a case, but cannot change it.
- If check-in named a doctor, the emergency consultation is charged to the visit (→ see 02-op-doctors-desk.md, OP billing).
- The case window offers no emergency access. Once emergency access to the patient's record has been granted elsewhere (→ see 01-op-front-desk.md), the case opens.

#### Tab: Triage
- Shows every triage so far: time, who, **ESI n**, the complaint, and "(algorithm n: *reason*)" where the level was changed.
- The form (Doctor, Nurse; open case only):
  - **Chief complaint** (required) and **Arrival**.
  - Decision points: **A · Needs a life-saving intervention now**, **B · High-risk situation**, **B · New confusion, lethargy or disorientation**, **B · Severe pain or distress**.
  - **C · Resources expected (labs, imaging, IV fluids or drugs, a specialist, a procedure)**: **None**, **One** or **Many** (Many is the default).
  - Vitals, all optional: **Pulse /min**, **Breathing /min**, **SpO2 %**, **Temp °C**, **BP systolic**, **BP diastolic**, **GCS (3–15)**, **Pain (0–10)**.
- As you type, a bar shows the level the algorithm gives, with its reasons (amber for ESI 1 and 2).
- **Level**: **As the algorithm gives**, or ESI 1 to 5. A different level needs **Why this level** (required); both levels are kept.
- **Save triage** shows "Triaged: The level is on the board; the vitals are on the chart."
- Rules. The algorithm is the Emergency Severity Index, version 4:
  - A (a life-saving intervention, or GCS 8 or less) gives 1.
  - B gives 2: a high-risk situation; new confusion or GCS below 15; severe distress or pain 7 or more; a fever of 38 °C or more in a baby under three months.
  - C: no resources gives 5 and one gives 4. Many gives 3, or 2 when the pulse, the breathing rate or the SpO2 (below 92 %) is in the danger zone for the age; the reason then reads "consider level 2".
- The vitals are saved once to the patient's vitals chart. The complaint becomes the visit's reason if it had none. A closed case cannot be triaged.

#### Tab: Doctor
- **I am seeing this patient** (Doctor; shown until a doctor has seen the patient): records the first doctor and the time, and starts the visit. Later doctors do not change it.
- **Disposition**: **Discharged**, **Admitted**, **Referred to another hospital**, **Left against medical advice**, **Absconded**, **Died**.
  - **Referred to** (required for a referral).
  - **Notes**: required for LAMA, Absconded and Died. For Died: "The cause of death as declared, and who declared it." For Admitted the hint reads "Then admit the patient from the bed board; the stay goes on as its own visit."
  - LAMA, **The form for leaving against medical advice** (required):
    - **The patient signed**, **A relative signed** (with **Relative's name** and **Relationship to the patient**, both required), or **Refused to sign**.
    - The doctor who explained the risks: you, when you are signed in as a doctor. Otherwise that doctor confirms with their own user name and password.
    - A **Witness**: a nurse or doctor of the department, not that doctor, who confirms with their own user name and password.
    - **Scanned signed form (optional)**.
  - Died:
    - **Time of death (as declared)** (required; typed, never filled in for you).
    - A bar shows the death certificate as it stands: **No death certificate yet**, "… not yet confirmed", "… confirmed", or "… names a stay on the ward".
    - Without a confirmed certificate, **Without a confirmed death certificate** offers three ways. **Wait for the certificate: close the case once it is confirmed** records nothing now. **Medico-legal: the certificate waits for the post-mortem (a second doctor approves)** is offered only for a medico-legal case with no certificate. **Close without the certificate: emergency override** needs a **Clinical reason for closing without the certificate** (at least 10 characters; audited).
  - Absconded or Died in a medico-legal case whose police intimation is not in the MLC register: **Police station**, **Police told at** and **Who informed them** (all required), and **Reference (GD/DD entry)**. If the register already records the intimation, it is shown and used.
- **Record disposition** shows "Disposition recorded: The patient is off the board and the emergency visit is closed." For an abscondence, or a death through the post-mortem path or the override, the button reads **Ask for approval** and the case stays on the board. While the death waits for its certificate, the button cannot be used.
- While a closing waits: a **Waiting for approval** bar says what was asked, by whom and when, and who decides, with **Open the request**.
- After closing: the disposition, who made it and when, the hospital referred to, the notes and the LAMA declaration. For a death or abscondence it also shows the time of death and the certificate (or "pending"), the police told, and who approved.
- Staff without the disposition permission see only "Seen by *doctor*." or "Not yet seen by a doctor."

Rules and checks:
- The patient must be triaged first, except when they absconded or died.
- **Absconded**: another doctor of the department approves ("Emergency case closed as absconded", `clinical.er.disposition`); the one who asked never does.
  - Asking frees the bay. The patient stays on the board marked **Closing as absconded, waiting for approval**.
  - If the patient comes back, withdraw the request. The approval fails anyway if, after it was asked for, the patient was put in a bay, triaged again, or had vitals, an order or a note recorded.
- **Died** closes at once only with a settled certificate: confirmed by a second doctor, already reported, or at a hospital that asks for no confirmation. The declared time must be within 10 minutes of the certificate's. The patient is then marked deceased.
  - The post-mortem path ("Emergency death closed pending post-mortem") and the override ("Emergency death closed without its certificate") are approved by a second doctor holding `mrd.deaths.confirm` (Doctor), never the one who asked.
  - A certificate that names a ward stay is refused, even through the override: correct the certificate, or close the stay it names. The time of death cannot be in the future, or more than a day before the arrival.
  - A visit the desk marked MLC at check-in counts as medico-legal here, even before it has a register entry.
- The police time cannot be in the future, or more than 5 minutes before the arrival.
- While a closing waits, the case cannot be closed any other way.

#### Tab: Medico-legal
- The entry's summary: "MLC *no* · identified *time* by *doctor*", plus " · a child: POCSO Act" and " · treated free of cost (BNSS s.397)" where they apply. It ends with "police informed *time* (*mode*), received by *name*", or "police not yet informed" ("…: overdue").
- **Enter in the MLC register** / **Correct the MLC entry** (Doctor; until the police are informed):
  - **Brought by**: Came alone, Relative or friend, Police, Member of the public (Good Samaritan), Ambulance.
  - **Name (police: name and number)**: required except for Came alone and a Good Samaritan, who "need not give their name or any other details (Motor Vehicles Act, s.134A)".
  - **Alleged cause**: Road traffic accident, Assault, Sexual assault, Burns, Acid attack, Poisoning, Fall, Hanging, Drowning, Animal or snake bite, Firearm injury, Industrial accident, Not known, Other.
  - **Where it happened**, **Police station** (required), **Your council registration no.**
  - **Injuries as examined** (required; "Kind, site, size, and whether simple or grievous.").
  - For a sexual assault: **Is the patient under 18?** (required when the date of birth is not known). A known child shows "Under 18: the Protection of Children from Sexual Offences Act 2012 applies."
  - Saving shows "MLC register updated: Inform the police station and record who received it."
- The police intimation (Doctor; once the entry exists and until the police are informed):
  - For a child's sexual assault, **Reported to (POCSO s.19)** (required): **Special Juvenile Police Unit** or **Local police**.
  - **Informed by**: Phone, Written, In person.
  - **Received by (officer and number)** (required) and **GD/DD entry no.**
  - **Police informed now** records the current time.
- **Medical examination (BNSS 2023, s.184)** (sexual assault only):
  - **Examining doctor** (required, from the practitioner list), **Consent given by** (required), **Examination began** and **Examination ended** (required).
  - For a child: **Who was present** (Parent, A person the child trusts, A woman nominated by the head of the hospital) and **Their name** (required).
  - **Record the examination** / **Correct the examination**. Then **Investigating officer (rank, name and police station)** (required) and **Report sent now**.
- **Wound certificate**:
  - **Examined** (required), **Marks of identification** (required), **Alleged history**.
  - Each **Injury n**: **Injury** (kind), **Site** (required), **Size (cm)**, **Description** (required), **Weapon**, **Age of injury** (required), and **Nature**. Nature is **Simple (BNS s.114)**, **Grievous (BNS s.116)** with **Kind of grievous hurt** (required), or **Opinion reserved** with **Reserved pending** (required).
  - **Add an injury**, **Remarks**, then **Save the certificate**, **Sign as the examining doctor** and **Print the wound certificate** (an unsigned certificate prints as a draft).
- **Medico-legal report for a court…**:
  - **Court (or authority)** (required), **Case number**, **In reply to (summons or requisition)**, then **Make and print**.
  - The report is printed from the record, never typed again: the case as registered, the police intimation, the injuries of the signed wound certificate (a draft is left out), a sexual-assault examination, the outcome in the emergency department and the doctor's declaration. Its issue goes on the patient's record with the court's name.
- **Print the intimation**: the police intimation (MLC certificate).

Rules and checks:
- The MLC number comes from the register's own series (by default facility code + MLC + year + running number, restarting each calendar year). It replaces any number typed at check-in, and the visit is marked MLC.
- After **Police informed now** the entry's facts cannot change. The police are to be told within one hour of the entry.
- A sexual assault puts the patient's record in the confidential sexual-violence category. Only Doctor, Nurse and MRD officer hold it by default; others cannot open the case.
- A sexual assault or an acid attack is treated free of cost (BNSS 2023 s.397). Billing and the pharmacy charge nothing for this visit, for the stay the patient is admitted to from it, or for a later visit the desk links to the entry by its MLC number, and no advance is asked. The bills name the law and the MLC entry, never the offence.
- POCSO applies to a sexual assault on a child: under 18 by the date of birth, or as the doctor says when it is not known. A girl is examined by a woman doctor, and the person present is named. An examination recorded before the case was known to be a child's shows which safeguard it lacks; the report still goes to the investigating officer.
- The examination report is due within 7 days of the examination (BNSS s.184(6)). After it is sent, the examination cannot change.
- Wound certificate:
  - It needs at least one injury, each with its site, description and age, and the marks of identification. A grievous injury names its kind (BNS s.116 (a)–(h)). A reserved opinion says what it waits for. A fracture or dislocation is never simple.
  - Only the examining doctor signs it, from a sign-in linked to a doctor in the practitioner list. Once signed it never changes.
  - The message after signing mentions a supplementary certificate for a reserved opinion, but there is no screen for one.
- Printing the intimation or the wound certificate, and making the court report, need `clinical.er.mlc` or `mrd.mlc.register`. The print buttons also show to nurses and front office staff, whose prints are refused.
- Staff without `clinical.er.mlc` see "Not a medico-legal case." when the case has no register entry, even if the desk marked the visit MLC at check-in.

### 2. MLC register
**Where:** Clinical › Emergency › MLC register · **Route:** `/emergency/mlc` · **Used by:** Doctor (`clinical.er.mlc`), MRD officer (`mrd.mlc.register`)

**Purpose.** The hospital's medico-legal case register: every MLC entry, whether the police were told, and, for a sexual assault, whether the examination report went to the investigating officer.

**What it shows.**
- **From** and **To** dates (not after today). Left empty, the register shows the last 30 days; the period can be up to a year.
- Columns:
  - **MLC no.**, with the time identified under it.
  - **Patient** (name · UHID).
  - **Alleged cause**, with "a child (POCSO)" and "examined without the s.27 safeguards" where they apply.
  - **Police informed**: the police station, and under it the time and who received it, or **Not yet** / **Overdue**.
  - **Doctor, report**: the doctor, and under it "Report sent *time*", or **Due** / **Overdue** with the time.
  - A print icon.
- With no entries: "No medico-legal cases in these days".

**What you can do.**
- Print icon: prints that case's police intimation. Each print is recorded in the audit log.

**Rules and checks.**
- Read-only. Entries are made and corrected on the ER board's case (**Medico-legal** tab); a row does not open the case.
- A visit marked MLC only at the check-in desk is not in this register until a doctor enters it.
- Clearing an in-patient stay's medico-legal flag waits for the MRD officer's approval ("Medico-legal flag cleared", `mrd.mlc.register`; → see 03-inpatient.md and 09-people-insights-admin.md, Approvals).

## Blood bank

### 3. Blood stock
**Where:** Diagnostics › Blood bank › Blood stock · **Route:** `/blood-bank` · **Used by:** Doctor, Nurse, Blood bank officer (`bloodbank.read`)

**Purpose.** The blood bank's home page: stock by group and component, units about to expire, open requests, and a quick look-up of any bag by its unit number.

**What it shows.**
- "As of *time*" in the header, and **Request blood** for staff who may ask for blood.
- Four summary cards: **Emergency requests** (red, "Needs action now", when any are open), **Open requests**, **In quarantine** ("Awaiting grouping or TTI results"), **Expiring within 3 days** ("Use these first"). The request cards open **Blood requests**; **In quarantine** opens **Blood units** filtered to quarantine.
- **Stock by group and component**: a row per blood group (Bombay rows only when there is such stock) and columns WB, PRBC, FFP, PLT, CRYO. Each cell shows the units available in large type, plus reserved, in-quarantine and expiring counts, and is marked **low** or **none**. Low means fewer than WB 1, PRBC 4, FFP 4, PLT 2, CRYO 2. A cell opens **Blood units** filtered to the available units of that group and component.
- **Expiring within 3 days**: Expires, Unit, Component, Group, Status, soonest first ("First expiry, first out"). A row opens the unit on **Blood units**.
- **Find a unit**: scan or type a unit number and press Enter to see the unit's card: group, status, screening, **On hold (reaction)** with the reason, component and volume, expiry, collected, stored at, issued, and the discard reason.
- Units on hold after a reaction are not counted as available or expiring. The page updates live as the blood bank works.

**What you can do.**
- **Request blood** opens the Request blood screen.
- On the unit card: **Print label**; **Open the reserving request** (or **Open the request** for an issued unit); **Release hold** and **Discard unit** (as on Blood units).

**Rules and checks.**
- **Discard unit** needs `bloodbank.inventory.manage`; **Release hold** needs `bloodbank.reactions.investigate` (both Blood bank officer).
- Every night units in stock past their expiry become **Expired** and lose their reservations, and blood bank officers get an in-app summary of expired units and units expiring within 3 days.

### 4. Blood requests
**Where:** Diagnostics › Blood bank › Blood requests · **Route:** `/blood-bank/requests` · **Used by:** Doctor, Nurse, Blood bank officer (`bloodbank.read`)

**Purpose.** The blood bank's work queue, emergencies first, and the ward's view of what it asked for.

**What it shows.**
- Columns: **Urgency** (Routine, Urgent, Emergency), **Patient** (name, UHID, request number), **Asked for** (e.g. 2 × PRBC), **Progress** (issued and reserved, with a bar), **Patient group** (the blood bank's grouping, or "Not grouped"), **Needed by** (red once passed, while the request is open), **Requested**, **Status** (with **Second sample needed** where it applies).
- Filters: **Search** (request number, patient name, UHID or mobile), **Status** (open requests by default), **Include issued, closed and cancelled**, **Only units issued by one officer (for review)**. 25 per page; updates live.
- With nothing open: "No open blood requests".

**What you can do.**
- **Request blood** (with `bloodbank.requests.create`) opens the Request blood screen.
- Open a row → the Blood request page.

**Rules and checks.**
- A doctor's blood order in the EMR arrives here as a request for the ordered quantity; a Stat order becomes **Emergency**. Cancelling the order cancels the request, or closes it if a unit has been issued. (Ordering → see 02-op-doctors-desk.md.)
- A request whose units have all been issued, or that was closed, leaves the default list: switch on **Include issued, closed and cancelled** to find it, for example to return a unit or report a reaction.
- **Only units issued by one officer (for review)** lists requests where a unit went out on one officer's checks alone (no second officer on duty), for the medical officer's review.

### 5. Request blood
**Where:** Diagnostics › Blood bank › Request blood (also the **Request blood** button on Blood stock and Blood requests, and the home quick action) · **Route:** `/blood-bank/requests/new` · **Used by:** Doctor, Nurse, Blood bank officer (`bloodbank.requests.create`)

**Purpose.** Ask the blood bank for a component for a patient, with the clinical reason kept for transfusion audits.

**What you can do.**
- Fill in the form and **Send request** (Ctrl+S also sends):
  - **Patient** (required; search and pick).
  - **Component**: Whole blood, Packed red cells (PRBC) (default), Fresh frozen plasma (FFP), Platelet concentrate, Cryoprecipitate.
  - **Units** (required, 1 to 20); **Needed by** (leave blank for "as soon as ready"); **Urgency**: Routine, Urgent or Emergency.
  - **Indication** (required, up to 1000 characters).
  - **Latest haemoglobin (g/dL)** (1–25) and **Latest platelet count (per µL)** (0–20,00,000), both optional.
- The request gets its number and the status **Waiting for sample**, and its page opens. The message reminds you to send the patient's sample for grouping and cross-match (for an emergency: "The blood bank has been alerted.").
- **Cancel** goes back to **Blood requests**; leaving with unsaved entries asks first.

**Rules and checks.**
- Choosing **Emergency** shows a red **Emergency request** note: the blood bank is alerted at once (an in-app alert to the staff who issue blood), a doctor can authorise uncross-matched O Rh(D)-negative red cells if waiting would endanger life, and the sample must still be sent immediately.
- For an admitted patient the request joins the stay and its charges go to the running IP bill. A request made before admission (in casualty or OPD) joins the stay when the patient is admitted.

### 6. Blood request (record page)
**Where:** opened from **Blood requests**, after **Send request**, from a row on **Transfusion reactions**, or from an alert · **Route:** `/blood-bank/requests/$id` · **Used by:** Doctor, Nurse, Blood bank officer to view (`bloodbank.read`); grouping and cross-match Blood bank officer (`bloodbank.crossmatch.perform`); issue, return and close Blood bank officer (`bloodbank.units.issue`); cancel and the doctor's authorisations Doctor, Nurse, Blood bank officer (`bloodbank.requests.create`; authorisations only from an account linked to a doctor); reporting a reaction Doctor, Nurse, Blood bank officer (`bloodbank.reactions.report`)

**Purpose.** One request from sample to bedside: the patient's grouping, compatible units, cross-matches, issues, returns and reactions. Ward staff see it update as the blood bank works.

**What it shows.**
- Patient banner (an **Emergency blood request** alert while an emergency request is open); title (component, units), request number, who asked, needed by; **Urgency** and **Status** badges; "x of y issued · z reserved (cross-matched)"; a **Cancelled** or **Closed** bar with the reason.
- **Patient's blood group**: the blood bank's own grouping ("Not grouped" until then), who grouped it, when and by whom the sample was drawn. Warnings: **A second sample is needed**, **The samples disagree: possible wrong blood in tube**, **The group differs from the patient's earlier requests**; or "Group confirmed on two samples". The group recorded at registration is never used for transfusion. **Compatible groups** lists what the patient can receive.
- **Request**: **Indication**, **Haemoglobin before**, **Platelets before**, **Encounter** (In-patient (charges go to the IP bill) or Out-patient visit), **Origin** (From a doctor's order or Requested directly).
- Blood bank only, while open: **Compatible units** (in date, ABO/Rh compatible, first expiry first, **Reserved** for this request; when none, advice to check quarantine, arrange replacement donors or contact another blood bank) and **Issue a unit**.
- **Cross-matches**: unit, result, method, by whom, **Valid for issue** ("Until … (n h left)" or "Expired …: repeat before issue"), billing.
- **Issued units**: unit, component, when, by whom and to whom, **With the patient** / **Returned to stock** / **Returned, discarded**, badges **Uncross-matched** and **One officer — for review**, billing.

**What you can do.**
- **Cancel request** (open, nothing issued): a reason (No longer needed, Patient transferred, Requested by mistake, Duplicate request); reserved units go back to stock. If the request came from a doctor's order, the order's line is cancelled too, with the reason.
- **Close request** (blood bank; open, with a unit already issued): for when no more units are to come. A reason (No longer needed, No more compatible units, Patient transferred, Patient discharged); reserved units go back to stock, and the units issued stay on the record and the bill. If the request came from a doctor's order, the order's line is marked completed.
- Emergency requests, treating doctor only (others are told to ask the doctor to authorise it signed in as themselves): **Authorise uncrossmatched release**, or **Authorise blood on one sample** while a second sample is awaited. Each needs a **Clinical reason** (at least 10 characters) and the tick "I, *name*, am treating this patient…"; a banner then names the doctor and the time.
- Group a sample (blood bank): **Record the patient's group**, **Group another sample** (a fresher sample), **Group the second sample**, **Group a new sample** or **Group a fresh sample** (after a hold), **Record a sample that disagrees**. Each asks **ABO and Rh(D) group**, **Drawn at** (from the tube or form, not when it reached the blood bank) and **Drawn by**, all required → **Save group**. Once every unit is issued or the request is closed, only a sample its group still waits for is grouped, as the blood issued may be at the bedside or already given.
- **Record cross-match** (or **Cross-match again**) on a compatible unit: **Method** (Immediate spin, Anti-human globulin (AHG / Coombs) (default), Gel card, Electronic), **Result** (required: Compatible or Incompatible), **Remarks** → **Save cross-match**. Compatible reserves the unit; incompatible frees a reserved one. A cross-match charge is posted; a cross-match cannot be ordered in the EMR.
- Issue: pick a cross-matched unit or **Scan the unit label** of the bag in hand; the screen shows "All checks passed for *patient*" or **Do not issue this unit** with the reasons. Enter **Handed to (ward staff collecting the unit)** (required; check their identity card) → **Issue unit and print slip** (an uncross-matched unit asks **Issue uncross-matched blood?** → **Issue under emergency release**). The 80 mm **Blood issue slip** prints: patient, UHID, the blood bank's group, unit barcode, component, group, volume, expiry, the cross-match (or "EMERGENCY RELEASE — NOT CROSS-MATCHED"), issued by and collected by. The component is charged. For a doctor's order, the first unit issued puts the line in the EMR **In progress**, and the last of the units asked for completes it. The line stays completed if a unit comes back.
- In **Issued units**: reprint the slip; **Return** (blood bank): **Kept at the right temperature (approved transport box, not left out)** and **Notes**; the dialog says **Goes back to stock** or **Will be discarded** and why → **Accept return**.
- **Reaction** on an issued unit → **Report a transfusion reaction**, headed "First: stop the transfusion" (keep the line open with normal saline, check identity against the label, inform the doctor, send the bag with fresh blood and urine samples): **Reaction started** (required; not in the future or before the issue), **Volume transfused (ml)**, **Transfusion stopped** (on by default), **Signs and symptoms** (required; tick all seen), **Vital signs at the time**, **Actions taken**, **Severity** (Mild, Moderate, Severe, Life-threatening, Death) → **Report reaction**.

**Rules and checks.**
- The issue slip asks for the transfusion to start within 30 minutes of issue; the bedside check refuses a start only 4 hours after issue.
- Every issue is checked again by the system. Red cells need a compatible cross-match valid for 72 hours from when the sample was drawn (a compatible result cannot be recorded on an older sample: group a fresh one first); plasma, platelets and cryoprecipitate need a plasma-compatible group. Never issued: an expired unit, one not cleared by screening or awaiting the second officer's verification, one **On hold (reaction)**, one reserved for another patient, or the wrong component.
- Two-sample rule (on unless switched off): a first grouping for red cells or plasma waits for a second sample drawn at another time and grouped by another officer; platelets and cryoprecipitate go on one sample. Samples that disagree (possible wrong blood in tube), or a group that differs from the patient's earlier requests, hold the request: its reserved units go back to stock, and the blood bank and the requesting doctor are told. While held, only an authorised emergency release can go (O Rh(D)-negative red cells, AB plasma). A draw time cannot be in the future, more than 7 days old, or the same minute as the first sample.
- Second officer: whoever grouped the patient and cross-matched the unit does not also issue it; whoever grouped the patient does not issue a component given on the group alone (plasma, platelets, cryoprecipitate); the doctor who authorised an emergency release does not issue it. A facility with one officer on duty can switch this off (setting `bloodbank.separateVerifier`); the issue then goes ahead as **Issued on your checks alone** and is listed for the medical officer's review.
- Return: back to stock only within 30 minutes of issue, with the cold chain kept and the unit in date, and never for thawed FFP or cryoprecipitate; a restocked unit's charge is withdrawn. A unit started on the ward cannot be returned. A unit with a reported reaction, or from a donation a closed reaction implicates, is always discarded.
- Reporting a reaction stops a running transfusion, puts every other unit of the same donation **On hold (reaction)** (wards are told not to give or to stop those units, and the blood bank to recall them), alerts the blood bank and opens an incident in the Quality register (→ see 08-support-and-quality.md, Incidents).

### 7. Blood units
**Where:** Diagnostics › Blood bank › Blood units · **Route:** `/blood-bank/units` · **Used by:** Doctor, Nurse, Blood bank officer (`bloodbank.read`); discarding Blood bank officer (`bloodbank.inventory.manage`); releasing a hold Blood bank officer (`bloodbank.reactions.investigate`)

**Purpose.** Every unit (bag) with its status, screening and expiry, soonest expiry first: find a bag, reprint its label, discard it or release a hold.

**What it shows.**
- Columns: **Unit, stored at** (the unit number, with where it is stored under it), **Component** (with volume), **Group**, **Expiry** (Expired, Expires in n h, Expires in n days, or the date), **Status** (with **On hold (reaction)** and its reason on a line under it), **Screening** (TTI pending, TTI cleared, or Reactive with the markers).
- Filters: **Unit number** (scan or type), **Status**, **Component**, **Group**. 25 per page; updates live.

**What you can do.**
- Print icon: the unit's 50 × 25 mm label for the label printer (group, component, volume, barcode, expiry, storage condition; "QUARANTINE NOT FOR ISSUE" while not cleared).
- Unlock icon (held units only): **Release the hold on unit …?** → **Clinical reason** (required, at least 10 characters) → **Release hold**. The unit can then be cross-matched and issued again.
- Bin icon (units in quarantine, available, reserved or expired): **Discard unit …?** with a reason (presets: Bag leak or damage, Haemolysed, Clots seen, Lipaemic, Failed quality check, Expired) → **Discard**. A reserved unit's request then needs another unit.

**Rules and checks.**
- Release a hold only when the investigation shows the donation is not implicated. It is refused once the reaction is closed as possible, probable or definite (the donation's units in stock are then discarded); closing it below possible lifts the hold by itself.
- A discarded unit can never be issued; the reason stays on its record.

### 8. Blood donors
**Where:** Diagnostics › Blood bank › Donors · **Route:** `/blood-bank/donors` · **Used by:** Blood bank officer (`bloodbank.donors.manage`)

**Purpose.** The confidential donor register: find a donor, see whether they can donate, register new donors.

**What it shows.**
- Columns: **Donor** (donor number), **Name** (age / gender), **Group** ("not lab-confirmed" for a group the donor told us), **Mobile** (masked), **Last donated** (with the number of donations under it), **Status** (**Can donate**, **Can donate from *date***, **Deferred until *date***, **Permanently deferred**).
- Filters: **Search** (donor number, name or mobile), **Group**, **Only donors not deferred**. 25 per page.

**What you can do.**
- **Register donor**: **First name** (required), **Last name**, **Gender** (required), **Date of birth** (required), **Mobile number** (required, 10 digits; used to call the donor back, for example after a reactive test), **Blood group (as told by the donor)**, **Email**, **Occupation**, **Address**, **City / town**, **District**, **State**, **PIN code**, **Donor agrees to be contacted for future donation drives** (on by default), **Notes**. The donor gets a donor number and the Donor record opens.
- Open a row → the Donor record.

**Rules and checks.** Donor details are confidential: mobile numbers are masked in the list and each donor record opened is audited. A donor already registered is refused as a duplicate.

### 9. Donor record
**Where:** opened from **Blood donors** · **Route:** `/blood-bank/donors/$id` · **Used by:** Blood bank officer (`bloodbank.donors.manage`)

**Purpose.** One donor's details, screenings and donations: screen the donor, collect a donation, defer the donor.

**What it shows.**
- Header: name, donor number, age, gender, number of donations, last donation; group badge (confirmed by the laboratory, or "not lab-confirmed").
- A banner: **Permanently deferred** or **Deferred until *date*** with the reason; or "Can donate whole blood again from *date*" (at least 90 days for men, 120 for women); or "Screened eligible at *time*: collect up to 350/450 ml within 12 hours of screening".
- **Donor details** (date of birth, mobile, email, address, occupation, contact for drives, notes, Active or Inactive); **Screenings** (when and by whom, **Outcome**, Hb · weight · BP · pulse · temperature, the reasons, or "Donated" / "Up to n ml"); **Donations** (bag, collected, bag type and volume, group, screening, status; a row opens the Donation (bag) record).

**What you can do.**
- **Screen donor** (not while deferred or inactive): **Measurements**, all required: **Haemoglobin (g/dL)**, **Weight (kg)**, **Systolic BP (mmHg)**, **Diastolic BP (mmHg)**, **Pulse (/min)**, **Temperature (°C)**, each showing Pass or Fail as it is typed. **Questionnaire**: No or Yes to every question; each says what Yes means (permanent deferral, or deferral for n days); some apply to women only. **Likely outcome** previews the result. **Save screening** records **Eligible to donate** (with the largest bag allowed), **Deferred until *date*** or **Permanently deferred**, with the reasons; a deferral goes on the donor. From an eligible result: **Collect donation now**.
- **Collect donation** (shown instead of **Screen donor** while an unused eligible screening under 12 hours old exists): **Bag number** (scan the pre-printed bag barcode, or leave blank to generate one), **Bag** (Single, Double, Triple (default), Quadruple), **Volume** (350 ml or 450 ml), **Donation** (Voluntary, or Replacement (for a patient), which requires **Replacement for patient**), **Collected at** (blank = now), **Donor reaction**, **Notes** → **Record donation**. The Donation (bag) record opens.
- **Edit**: the registration fields and **Active donor**; the group is locked once the laboratory has confirmed it.
- More actions (…): **Screen again** (while an eligible screening waits); **Defer donor**: **Permanent deferral** switch, **Deferred until** (a future date; required unless permanent), **Reason** (required) → **Defer donor**.

**Rules and checks.**
- Eligibility (NBTC 2017): haemoglobin at least 12.5 g/dL; weight at least 45 kg (55 kg for a 450 ml bag); age 18–65 (first-time donors up to 60); BP 100–140 / 60–90 mmHg; pulse 60–100; temperature up to 37.5 °C; at least 90 days (men) or 120 days (women) since the last whole-blood donation; questionnaire deferrals.
- A collection needs an eligible screening from the last 12 hours ("Screen the donor again before collecting" otherwise); 450 ml only for donors of 55 kg or more.

### 10. Donations
**Where:** Diagnostics › Blood bank › Donations · **Route:** `/blood-bank/donations` · **Used by:** Blood bank officer (`bloodbank.inventory.manage`)

**Purpose.** Collected bags and their laboratory work: separation within 8 hours, grouping and TTI results, and the second officer's verification that releases units from quarantine.

**What it shows.**
- Columns: **Bag**, **Donor** (name · donor number), **Collected**, **Bag · volume** (and Voluntary or Replacement), **Group**, **Screening** (**Results pending**, **Awaiting verification**, **Released by one officer**, **Cleared**, **Reactive**), **Status** (**Collected — to separate**, **Separated**, **Discarded**).
- Filters: **Bag number** (scan or type the full number), **Status**, **Only those awaiting results**, **Verification** (All, Awaiting verification, Released by one officer (for review)). 25 per page; updates live.

**What you can do.** Open a row → the Donation (bag) record.

**Rules and checks.** **Released by one officer (for review)** lists donations released where the facility had no second officer on duty, for the medical officer's review.

### 11. Donation (bag) record
**Where:** opened from **Donations**, from a donor's **Donations** list, or after **Record donation** · **Route:** `/blood-bank/donations/$id` · **Used by:** Blood bank officer (`bloodbank.inventory.manage`; releasing a hold `bloodbank.reactions.investigate`)

**Purpose.** Work one bag through separation and screening until its units can go to stock.

**What it shows.**
- Header: bag number, donor, when and by whom collected, status badge; **Print all labels** (once there are units); **Open donor**.
- **Collection**: bag type and volume, Voluntary or Replacement, when separated, donor reaction, notes.
- **Grouping and TTI screening**: the group and the five markers (**HIV 1 & 2**, **Hepatitis B (HBsAg)**, **Hepatitis C (HCV)**, **Syphilis**, **Malaria**), who recorded them and who verified them. Banners: **Reactive screening result**, **Awaiting verification**, **Released on one officer's word**.
- **Separate components** (while **Collected — to separate**): the bag's limit and the time left in the 8-hour window.
- **Units**: unit number, component, group, expiry, status (with **On hold (reaction)**), screening, stored at; print, release-hold and discard icons as on Blood units.

**What you can do.**
- Enter results: **ABO and Rh(D) group of the donation** (required) and each marker Pending, Non-reactive or Reactive → **Save results** (pending markers can be completed later). With a reactive marker: **Record a reactive result?** → **Record reactive result**.
- **Correct results** (only the officer who entered them, before verification); **Cancel correction**.
- **Verify results** (another officer, after checking the group and every marker against the worksheet and the analyser's printout) → **Verify and release**: the units leave quarantine. With no second officer on duty: **Verify my results (no second officer)**, listed for the medical officer's review.
- Separate: tick each component (each shows its shelf life and expiry), adjust its volume (5–600 ml) and storage location (e.g. Fridge 2, shelf B) → **Prepare n units and print labels**. The units are created in quarantine and their labels print.

**Rules and checks.**
- A unit leaves quarantine only when the donation is grouped, all five markers are non-reactive and another officer has verified the results.
- A reactive marker discards every unit of the donation, defers the donor (permanently for HIV, hepatitis B or C; for a period otherwise) and alerts officers to recall the donor. It cannot be undone.
- If another officer saved results meanwhile, the panel reloads them ("The results changed meanwhile") and asks you to check them again.
- Separation: whole blood alone, or packed red cells with other components; a single bag stays whole blood; at most 2, 3 or 4 components from a double, triple or quadruple bag; plasma, platelets and cryoprecipitate only within 8 hours of collection. Shelf life from collection: whole blood and PRBC 35 days, FFP and cryoprecipitate 365 days, platelets 5 days.

### 12. Transfusion reactions
**Where:** Diagnostics › Blood bank › Transfusion reactions · **Route:** `/blood-bank/reactions` · **Used by:** Doctor, Nurse, Blood bank officer to view (`bloodbank.read`); investigating Blood bank officer (`bloodbank.reactions.investigate`)

**Purpose.** Haemovigilance: reactions reported from the wards, investigated and classified by the blood bank under the Haemovigilance Programme of India (HvPI).

**What it shows.**
- Columns: **Reported** (time and by whom), **Patient · unit** (name, UHID, unit number), **Severity**, **Signs**, **Classification** (type, imputability, and "lowered by …" once a lowering is approved), **Status** (**Reported**, **Under investigation**, **Closed**).
- Filter: **Status**. 25 per page; updates live. A row opens the Blood request page the reaction was reported on; reactions are reported there, from the issued unit.

**What you can do** (blood bank officer).
- **Start investigation** on a **Reported** reaction.
- **Classify** (under investigation): **Classification (HvPI)** (Not classified yet, Febrile non-haemolytic, Allergic (minor), Anaphylactic / anaphylactoid, Acute haemolytic, Delayed haemolytic, Circulatory overload (TACO), Acute lung injury (TRALI), Bacterial contamination, Hypotensive, Other), **Severity**, **Imputability** (Not assessed, Excluded, Unlikely, Possible, Probable, Definite (certain)), **Why it is lowered** → **Record classification**, or **Ask the medical officer** when it lowers the reaction.
- **Close** → **Close the investigation**: **Classification (HvPI)** (required), **Severity**, **Imputability** (required, must be assessed), **Investigation findings** (required: clerical check, repeat grouping, DAT, culture, conclusion), **Reported to the Haemovigilance Programme of India** → **Close investigation**.

**Rules and checks.**
- A first assessment, or raising the severity or imputability, is recorded at once. Lowering either can take the reaction out of haemovigilance reporting, so it needs a reason and waits for the blood bank medical officer (`bloodbank.reactions.approve`), never the officer who asked. It goes to **Approvals** as "Transfusion reaction lowered" (→ see 09-people-insights-admin.md, Approvals). Meanwhile the row shows **Lowering waits for approval**; to close with a lowered classification, record it first and close once it is approved.
- Closing as **Possible**, **Probable** or **Definite** implicates the donation: its units in stock are discarded, and units on the ward stay on hold and are discarded when returned. Closing below **Possible** lifts the holds, unless another reaction to the same donation is still open.
- A hospital lets the investigating officer lower a reaction alone only by switching off the setting `bloodbank.reactionDowngradeApproval`.

## Dialysis

### 13. Dialysis board
**Where:** Clinical › Dialysis › Dialysis board · **Route:** `/dialysis` · **Used by:** Doctor, Nurse, Dialysis technician (`dialysis.read`; booking, assigning and disinfection need `dialysis.sessions.manage`, held by the same roles)

**Purpose.** The unit's day at a glance. Every machine is grouped by the sero category it is kept for, with each shift's sessions on it. The board also lists sessions still without a machine, enrolled patients due that day but not booked, and doctors' EMR dialysis orders with sessions still to book.

**What it shows.**
- Subtitle: the day and the shift, plus "Machines are grouped by the sero category they are dedicated to."
- Day controls: previous and next day (Alt+← / Alt+→), **Today**, **Date**. **Shift** tabs: **All shifts**, Morning, Afternoon, Evening, Night.
- Count cards: **Scheduled**, **On dialysis**, **Completed**, **Missed** ("Did not come"), **Need disinfection** ("Before the next patient"), **Ordered, not booked** ("Doctors' EMR orders, any day").
- One section per sero category ("Only *category* patients may be dialysed on these machines.") with a tile per machine: code, station, status, category, disinfection state (**Needs disinfection** or **Disinfected** *time ago*), and the day's sessions by shift (click one to open the session). An idle machine reads "Out of service" or "Free all day".
- **Ordered, not booked (n)**, shown while there is one: doctors' EMR dialysis orders with sessions still to book, for any day, stat and urgent first, then the oldest.
  - "A session booked for an order counts towards it; the order's line in the EMR is completed once the sessions ordered are given."
  - Columns: Priority (Routine, Urgent, Immediate (stat)), Patient, UHID, Ordered (the service, and for example "2 of 3 sessions to book · 1 booked"), Ordered by (the doctor, the order number and how long ago), Doctor's notes.
  - Click a row to open the patient's dialysis profile.
- **Waiting for a machine (n)**: booked sessions with no machine. Columns: Patient, UHID, Shift, Status. When empty: "Every booked session has a machine".
- **Due today, not booked (n)**: enrolled patients whose weekly schedule includes the day. Columns: Patient, UHID, Sero status (with "Re-screening due"), Usual shift. Click a row to open the patient's dialysis profile. When empty: "Everyone due is booked".
- With no machines set up: "No active dialysis machines — Add machines under Dialysis → Machines, each dedicated to one sero category."

**What you can do.**
- On an ordered row (`dialysis.sessions.manage`): **Book** opens **Book a dialysis session** for that order. If the patient is not enrolled yet, **Enrol first** opens their dialysis profile instead.
- **Book session** (header), **Book** on a due patient, or **Book** on an ordered row opens **Book a dialysis session**:
  - **Patient** (required; "Only patients enrolled in the dialysis unit can be booked."). An unenrolled patient shows **Not enrolled in the dialysis unit** with an **Enrol patient** button, and booking is blocked. An enrolled patient shows their sero status, dry weight and usual shift.
  - **Doctor's order**, when the patient has EMR dialysis orders with sessions to book:
    - One choice per order: its number, the service, how many sessions are still to book, the priority unless routine, and the ordering doctor.
    - The last choice is **Not for an EMR order (the unit's own schedule)**.
    - The order the dialog was opened from is chosen, else the first (stat and urgent first, then the oldest).
    - Hint: "Booked for *order*, it counts towards the *n* sessions ordered. The order's line in the EMR is completed once they are given." With no order chosen: "Not counted towards any doctor's order."
    - Booking waits while the orders load ("Checking the doctor's orders…"). If they can't be loaded: "The doctor's orders could not be loaded — A session booked now counts towards no order. To book it for one, close and book again."
  - **Date** (required, not in the past) and **Shift** (required; "Use the usual shift").
  - **Machine (optional now)**, with a suggested machine. Machines that cannot take the patient are listed greyed out, each with the reason.
  - **Book session** shows "Dialysis session booked", or "Dialysis session booked for order *number*", and opens the new session. Each session gets a number: facility code, DL, year and a running number.
- **Assign machine**, on a waiting session (only while Scheduled), opens **Assign a machine**: pick a machine of the patient's category → **Assign machine**.
- **Record disinfection**, on a machine tile that needs disinfection and is not in use, opens **Record disinfection of *machine***: "Disinfect after every session, as per the machine manual. The machine cannot take the next patient until this is recorded." Pick a one-click method (Heat disinfection; Heat with citric acid; Chemical (peracetic acid); Chemical (sodium hypochlorite); Surface wipe-down and hot rinse) or type a **Method** (required) → **Record disinfection**.

**Rules and checks.**
- A patient can go only on a machine dedicated to exactly their sero category. Patients awaiting serology have their own machines.
- Machines under maintenance, retired, inactive or already booked for that shift cannot be chosen. A machine that is running a session or needs disinfection can still be booked, with a warning.
- With no free machine of the category: "No free … machine in this shift. Book without a machine and assign one later."
- Overdue re-screening (a sero-negative patient whose last test is over 90 days old) brings up the warning **The sero re-screening is overdue**. Booking then needs a **Clinical reason to book without a current result** (at least 10 characters; audited and kept on the session).
  - The warning says "only the nephrologist or the dialysis medical officer" may book. The server accepts the reason only from the patient's nephrologist or a consultant, signed in as themselves. Anyone else is refused, including a dialysis medical officer who is neither: "Only the patient's nephrologist or a Consultant, signed in as themselves, may go ahead with an overdue re-screening; a resident or a visiting doctor may not. Ask the nephrologist." (→ REVIEW-NOTES.md, item 14)
- Booking for a doctor's order is refused once the order has no session left to book:
  - every session is booked or given: "All *n* session(s) ordered on *order* are booked or given. Book this session without the order, or ask for a new one.";
  - the order is complete: "Dialysis order *order* is complete: every session ordered has been given. A further session needs a new order.";
  - the doctor cancelled it: "Dialysis order *order* was cancelled in the EMR."
- A cancelled or missed session gives its place on the order back.
- Booking while viewing a past day fills in today's date. The board refreshes every minute and whenever someone else changes it. New and cancelled EMR orders show up at the next refresh.

### 14. Dialysis sessions
**Where:** Clinical › Dialysis › Sessions · **Route:** `/dialysis/sessions` · **Used by:** Doctor, Nurse, Dialysis technician (`dialysis.read`)

**Purpose.** Find any past or future dialysis session.

**What it shows.**
- Filters: search ("Search by patient name, UHID or session number."), **From**, **To**, and **Status** (All, Scheduled, On dialysis, Completed, Cancelled, Missed (did not come)).
- Columns: Date, shift (the shift under the date), Patient (with the UHID under the name), Machine, On / off (times, or "running"), Status, Session (number), Billing (**Not billed yet** / **Billed** / **Billing failed** / **Charge withdrawn**). 25 rows per page.
- When nothing matches: "No sessions match — Change the dates or status, or book a session from the board."

**What you can do.**
- Click a row to open the session (screen 15). Sessions are booked from the board, not here.

**Rules and checks.**
- Read-only list.

### 15. Dialysis session (haemodialysis record)
**Where:** opened from the Dialysis board, Dialysis sessions or a patient's Dialysis profile · **Route:** `/dialysis/sessions/$id` · **Used by:** Doctor, Nurse, Dialysis technician (`dialysis.read`; recording needs `dialysis.sessions.manage`, held by the same roles)

**Purpose.** The record of one haemodialysis session, from the pre-dialysis weight to completion and billing.

**What it shows.**
- The patient banner, with an alert when the patient is not sero-negative. Title "Haemodialysis · *date*"; subtitle: shift · session number · machine (or "not assigned") · dry weight · "for the doctor's order *number*" when it was booked for one. Sero and status badges.
- Progress steps: **Machine assigned → Before dialysis → Connected → On dialysis → Completed**.
- Banners: missed or cancelled, with the reason; "Assign a machine of the patient’s sero category"; **Booked or started on an overdue re-screening** (who did it and why).
- Sections that appear as the session moves on: **Before dialysis**, **Connect and start**, **During dialysis**, **After dialysis**, and **Summary** with the billing panel.

**What you can do.**
- While Scheduled: **Assign machine** / **Change machine**, and **Cancel or mark missed**. The cancel dialog, "Cancel this session?", asks for a **Reason** (required; quick picks Patient did not come, Admitted to ICU, Machine breakdown, Rescheduled at patient request). It also has a tick box, **The patient did not come (record as missed)** ("Leave unticked if the unit cancelled the session."). **Save**.
- **Before dialysis** (while Scheduled):
  - Required: **Weight before (kg)**, **Systolic BP**, **Diastolic BP**, **Pulse (/min)**.
  - Optional: **Temperature (°C)**, and **Target ultrafiltration (ml)** with a suggestion "Use N ml" (kg above dry weight × 1,000; "The goal is a clinical decision.").
  - **Save pre-dialysis assessment**.
- **Connect and start**:
  - **Machine**.
  - **Dialyzer**: one of the patient's own (each shows "Use n of m"), or **Register a new dialyzer (first use)** with **Serial number** (required), brand, model and surface area.
  - **Heparin loading dose (units)** and **Heparin per hour (units)**.
  - **Connect and start dialysis** shows "Dialysis started — The machine is now in use."
  - If the machine still needs disinfection, a **Record disinfection of *machine*** button appears here.
- **During dialysis**: **Add reading** with **Time** (required, not in the future), blood pressure, pulse, blood flow, UF rate, venous, arterial and transmembrane pressures, and notes. Readings appear in a table, with a trend chart once there are two. With none yet: "No readings yet — Record blood pressure, pulse and machine pressures every hour."
- **After dialysis**:
  - Required: **Weight after (kg)**, **Systolic BP**, **Diastolic BP**.
  - Optional: pulse, **Fluid removed (ml)** (blank means the weight lost) and **Complications during the session** (tick list). **Notes on complications** is required when Other is ticked.
  - **Complete dialysis** asks for confirmation ("The end time is recorded as now, the machine is freed (it then needs disinfection) and the session is billed.") → **Complete session**.
- **Summary**: start and end times, duration, weights, fluid removed against the target, blood pressure and pulse after, dialyzer use, heparin, complications, performed by, re-screening, and **Kt/V** "Not recorded (pre and post urea are not captured)". **Retry billing** appears if the charge failed. **Open the board** to record the disinfection.

**Rules and checks.**
- Starting needs the pre-dialysis assessment first: "Record the pre-dialysis weight and blood pressure first." People without recording rights see "The dialysis nurse or technician starts the session."
- The machine must be of the patient's category, free and disinfected: "Record the disinfection of machine X before connecting the next patient."
- A dialyzer must be the patient's own, not discarded, with uses left. HBsAg-positive patients, patients awaiting serology and single-use patients need a new dialyzer every session.
- With an overdue re-screening, starting needs a **Clinical reason to start without a current result** (at least 10 characters; audited). As at booking, the screen names the nephrologist or the dialysis medical officer, but the server accepts the reason only from the patient's nephrologist or a consultant.
- Completing bills the session, plus a new dialyzer on its first use. For an admitted patient the charges go to the IP bill (→ 03-inpatient.md). If posting fails: "The clinical record is saved. Retry when billing is available again; nothing is billed twice."
- A session booked for a doctor's order moves the order's line in the EMR on. The first such session to start puts the line **In progress**. The one that completes the sessions ordered also completes the line, with its session number as the line's reference.
- Entries are range-checked, for example weight 0.5–350 kg, target ultrafiltration up to 6,000 ml, fluid removed up to 8,000 ml. Leaving with unsaved entries asks first.

### 16. Dialysis patients
**Where:** Clinical › Dialysis › Dialysis patients · **Route:** `/dialysis/patients` · **Used by:** Doctor, Nurse, Dialysis technician (`dialysis.read`; enrolling needs `dialysis.patients.manage`, held by the same roles)

**Purpose.** The unit's patients, with their sero status, weekly schedule and access ("Patients enrolled in the unit, with their sero status, weekly schedule and access.").

**What it shows.**
- Filters: search (Name, UHID or mobile), **Sero status**, **Include inactive**.
- Columns: Patient (age/sex; "Inactive"), UHID, Sero status (with "Re-screening due"), Schedule (days · shift), Access, Dry weight, Dialyzer ("Single use" or "Up to N uses"), Nephrologist. 25 rows per page.

**What you can do.**
- **Enrol patient** opens "Enrol a patient in the dialysis unit": choose the patient ("Register the patient first if they are new to the hospital.", → 01-op-front-desk.md) → **Continue**. This opens the patient's dialysis profile to fill in (screen 17).
- Click a row to open the patient's Dialysis profile.

**Rules and checks.**
- Only registered patients can be enrolled. Inactive patients are hidden unless **Include inactive** is ticked.

### 17. Dialysis profile
**Where:** opened from Dialysis patients, the board's **Due today, not booked** and **Ordered, not booked** lists, or **Enrol patient** · **Route:** `/dialysis/patients/$patientId` · **Used by:** Doctor, Nurse, Dialysis technician (`dialysis.read`; editing and status changes need `dialysis.patients.manage`; booking and dialyzers need `dialysis.sessions.manage`; all held by the same roles)

**Purpose.** One patient's dialysis prescription, infection status, dialyzers and session history.

**What it shows.**
- Patient not yet enrolled: "Enrol in the dialysis unit" with the profile form. People without editing rights see "Not enrolled in the dialysis unit — A doctor, dialysis nurse or technician can enrol the patient."
- Patient enrolled: title **Dialysis profile**, "Enrolled *date* · days · shift" (· inactive), a sero badge, and tabs **Profile**, **Dialyzers**, **Sessions**.

**What you can do.**
- **Change infection status** (header) opens a dialog. While a change waits for approval the button is disabled and reads **Status change waiting for approval**.
  - "Now *status*. Change to": the other statuses (never back to Awaiting serology). A sero-negative patient also gets "Sero-negative again (record a re-screening)".
  - **Result** (required): a verified lab result from the last 90 days for that infection. Going to sero-negative needs one of the HBsAg, hepatitis C and HIV screens, and the latest of each must be non-reactive. With no such result: "No verified result for this infection from the last 90 days. Order the test first."
  - **Reason** (required, at least 5 characters).
  - A bar says **Waits for a second person** or **Made at once**.
  - The button reads **Ask for the change**, **Record re-screening** or **Change status**.
- **Book session** (active patients only) opens the booking dialog for this patient (see screen 13).

#### Tab: Profile
- **Sero status and machine segregation**: the status is shown here, never typed ("The infection status changes only with the verified lab result (Change infection status); off a positive status it waits for a second person."). For Awaiting serology the note asks for HBsAg, anti-HCV and HIV to be sent. A warning appears when the test is more than 3 months old.
- **Dialysis prescription**: **Dry weight (kg)** (required, 10–250), **Usual shift**, **Session length (minutes)** (required, 60–720, default 240), **Dialysis days** (required, default Mon/Wed/Fri; "Patients due on a day but not booked show on the board.").
- **Vascular access**: Access (AV fistula (AVF) / AV graft (AVG) / Dialysis catheter), Site, Created on (not in the future).
- **Dialyzer reuse**: Policy (Single use / Reuse (reprocessed for this patient)) and **Maximum uses per dialyzer** (1–20, default 8). The maximum is fixed at 1 for single use, HBsAg positive or awaiting serology.
- **Care**: Nephrologist, Primary diagnosis, Anticoagulation notes, **Active in the dialysis unit** ("Inactive patients are not shown as due and cannot be booked.").
- **Enrol patient** / **Save profile**. Without editing rights the tab is read-only. If someone else saved in the meantime, the save is refused and **Reload** is offered.

#### Tab: Dialyzers
- The patient's dialyzers: Serial, Dialyzer (brand · model · m²), Uses ("n of m used" with a bar), Last used, Status (**Discarded** with the reason, or "N uses left"). **Show discarded** switch.
- **Register dialyzer**: **Serial number** (required), surface area (0.1–3 m²), brand, model ("The dialyzer is labelled with the patient's name and used for this patient only.").
- Discard (row icon) asks "Discard dialyzer X?" ("A discarded dialyzer can never be used again.") with a required reason. Quick picks: Failed pressure or leak test, Fibre bundle volume too low, Visible clotting, Damaged housing.
- A dialyzer is discarded automatically when its last use is reached.

#### Tab: Sessions
- The patient's sessions: Date, Shift, Machine, On / off, Status, Session. Click a row to open it. With none: "No sessions yet".

**Rules and checks.**
- Moving onto a positive status from sero-negative or awaiting serology happens at once. Every move to sero-negative, and every move between positive statuses, waits for a second person, never the one who asked. That person approves **Dialysis infection status change** on the Approvals screen (Doctor, `dialysis.infection_status.approve`; → 09-people-insights-admin.md). The patient stays as they are until then. The facility setting **Second person for a dialysis patient's infection status** (on by default) can switch the second person off.
- A sero-negative re-screening is recorded at once. The next one falls due 90 days after the oldest of the three results.
- After a change, only machines of the new category can be assigned ("Infection status changed … only machines of that category can be assigned.").

### 18. Dialysis machines
**Where:** Clinical › Dialysis › Machines · **Route:** `/dialysis/machines` · **Used by:** Doctor, Nurse, Dialysis technician (`dialysis.read`); adding and editing machines Dialysis technician only (`dialysis.machines.manage`)

**Purpose.** The unit's machines. "Each machine is dedicated to one sero category and must be disinfected after every session."

**What it shows.**
- **Show inactive** switch.
- Columns: Machine (code, station), Dedicated to, Status (Available, In use, Under maintenance, Retired; or "Inactive"), Disinfection (state and last method), Last used, Model.

**What you can do.**
- **Add machine**, or click a row, opens the drawer **Add dialysis machine** / **Machine *code***:
  - **Code** (required; letters, digits and hyphens, up to 16, e.g. HD-01) and Station / chair.
  - **Dedicated to** (required, default Sero-negative).
  - **Model** (required), Manufacturer, Serial number.
  - Status, and **Active** ("Inactive machines are hidden from the board and cannot be booked.").
- **Record disinfection** (row action; `dialysis.sessions.manage`) works as on the board, for an active machine that is not in use.

**Rules and checks.**
- "'In use' is set by starting a session." The status cannot be changed while the machine is in use.
- Changing the category of a machine that is in use or needs disinfection gives "Disinfect the machine first", and saving is blocked. Otherwise a warning reads "From now on only … patients can be dialysed on X. Label the machine accordingly."

## Physiotherapy

### 19. Physiotherapy worklist
**Where:** Clinical › Physiotherapy › Physiotherapy worklist · **Route:** `/physio` · **Used by:** Doctor, Nurse, Physiotherapist (`physio.read`); recording sessions Physiotherapist only (`physio.treatment.manage`)

**Purpose.** The day's booked physiotherapy sessions, recorded as they are given ("Record each session as it is given").

**What it shows.**
- Day controls (Alt+← / Alt+→), **Date**, and a **Status** filter (All or one session status).
- Columns: Time, Patient, UHID, Session ("n of N"), Status, Therapist. Click a row to open the referral.
- With nothing booked: "No sessions for this day — Sessions are booked from each referral's treatment plan."

**What you can do.**
- **New referral** (Doctor, Physiotherapist; `physio.referrals.manage`) opens **Refer to physiotherapy** (see screen 20).
- On a Scheduled session (Physiotherapist):
  - **Record** opens **Record session n**, pre-filled from the plan:
    - **Given in this session** (modalities; required).
    - Pain before and after (0–10), Duration (1–240 minutes).
    - **Progress note** (required).
    - **Record session** shows "Session recorded — The modalities given are billed."
  - **Move to another time**: **New date and time** (required) → **Move session**.
  - **Did not come / cancel** asks "Close session n for *patient*?":
    - **Reason** (required). Quick picks: Patient did not come, Patient unwell, Therapist unavailable, Patient discharged.
    - Tick box **The patient did not come (record as missed)**, ticked by default ("Untick if the department cancelled it.").

**Rules and checks.**
- Only Scheduled sessions can be recorded, moved or closed.
- Recording bills the modalities given. For an admitted patient the charges go to the IP bill.
- The list refreshes every minute and whenever someone else changes it.

### 20. Physiotherapy referrals
**Where:** Clinical › Physiotherapy › Physiotherapy referrals · **Route:** `/physio/referrals` · **Used by:** Doctor, Nurse, Physiotherapist (`physio.read`); new referrals Doctor, Physiotherapist (`physio.referrals.manage`)

**Purpose.** Every referral to the department ("From doctors' orders and manual referrals; immediate and urgent first.").

**What it shows.**
- Filters: search (Name, UHID or mobile), **Status** ("All open" or one status), **Include completed and cancelled**.
- Columns: Priority (Routine, Urgent, Immediate (stat)), Patient (age/sex, **In-patient** badge), Reason (or the ordered service; "N sessions prescribed"), Referred by, Referred, Status.
- With no open referrals: "No open referrals — Physiotherapy orders placed by doctors appear here automatically."

**What you can do.**
- Click a row to open the referral (screen 21).
- **New referral** opens **Refer to physiotherapy** (it notes that most referrals arrive automatically from doctors' orders):
  - **Patient** (required).
  - **Priority** (default Routine).
  - **Reason for referral** (required, up to 1,000 characters).
  - **Sessions prescribed** (1–100, optional).
  - **Referred by** (defaults to you, if you are a practitioner).
  - **Create referral** opens the new referral.

**Rules and checks.**
- A doctor's Physiotherapy order (→ 02-op-doctors-desk.md, orders) creates a referral on its own. The order's quantity becomes the sessions prescribed, and its priority and notes carry over. Cancelling the order cancels the referral if no treatment has been given.
- A referral for a patient who is currently admitted is attached to that stay, and its charges go to the IP bill.

### 21. Physiotherapy referral
**Where:** opened from Physiotherapy referrals or the worklist · **Route:** `/physio/referrals/$id` · **Used by:** Doctor, Nurse, Physiotherapist (`physio.read`); treatment actions Physiotherapist (`physio.treatment.manage`); cancelling Doctor, Physiotherapist (`physio.referrals.manage`)

**Purpose.** One patient's course of physiotherapy: assessments, the treatment plan, the sessions and the discharge. It is a single page of sections, not tabs.

**What it shows.**
- Patient banner. Title **Physiotherapy referral**, with "Referred *when* by *doctor* · order *no.* · therapist *name*", plus priority and status badges.
- A **Next** bar saying what to do, for example "Assess the patient first: treatment is never planned without an assessment.", "Book the remaining N sessions of the plan.", or "All planned sessions are done. Complete the referral with a discharge summary, or revise the plan to add sessions."
- **Referral**: Reason, Service ordered, Sessions prescribed, Encounter ("In-patient (charges go to the IP bill)" or "Out-patient visit"), Discharge summary, Closed.
- **Assessments (n)**: each assessment, expandable.
- **Treatment plan** (revision n): Modalities, Frequency, Start, Precautions, Goals, Exercise programme. Progress reads "x of N sessions given · y booked ahead · z missed · w left to book".
- **Sessions (n)**: #, When, Status (with an attended session's billing under it), Given / missed reason, Pain ("before → after (change)"), Progress note, Therapist.
- **Pain over the course of treatment** chart, once two sessions are attended.

**What you can do.** The main button follows the next step. The other actions are under the more-actions menu.
- **Record assessment**:
  - Type: Initial assessment first, then Review or Discharge assessment.
  - **Pain now (0–10)**, pain location, **Chief complaint** (required).
  - **Range of motion** rows: joint, movement, side, active and passive degrees (**Add joint movement**).
  - **Muscle power (MRC scale)** rows: muscle group, side, grade 0–5 (**Add muscle group**).
  - Functional status, goals, notes → **Save assessment**.
- **Write treatment plan** / **Revise treatment plan**:
  - **Modalities** (at least one): IFT, TENS, therapeutic ultrasound, SWD, hot pack, cold pack, traction, exercises, mobilisation, chest physiotherapy, gait training, wax bath, laser, other.
  - Sessions planned (1–100; blank means the sessions prescribed), **Sessions a week** (1–14, default 3), **Minutes per session** (10–180, default 30), **Start date**.
  - Exercise programme, precautions, goals → **Save plan**.
- **Book sessions**:
  - **First session** (default tomorrow 10:00).
  - **Number of sessions** (1–30, and no more than the plan allows).
  - **Days apart** (suggested from the plan's frequency).
  - A preview of the dates → **Book sessions**.
- Session rows: **Record**, **Move**, **Close** (as on the worklist), and **Retry billing** when billing failed.
- **Complete referral**: **Discharge summary** (at least 10 characters).
- **Cancel referral**: a reason, with quick picks Patient declined physiotherapy, Referred elsewhere, Ordered by mistake, Patient discharged. "Only possible before any treatment was given. Booked sessions are closed."

**Rules and checks.**
- There is no plan without an assessment. The first assessment moves the referral to **Assessed — plan needed**, and the plan moves it to **In treatment**.
- A plan cannot allow fewer sessions than are already booked. Booking beyond the plan needs a revised plan first ("To add more, revise the plan first."). Cancelled sessions do not count towards the plan.
- **Complete referral** is offered only once the referral is Assessed or In treatment. Its dialog notes "Remaining booked sessions should be closed first."
- Cancelling is refused once a session has been given: "Treatment has already been given; complete the referral instead of cancelling it."

## Termination of pregnancy

### 22. Terminations of pregnancy (MTP cases)
**Where:** Clinical › Termination of pregnancy › MTP cases · **Route:** `/mtp` · **Used by:** MRD officer (`mtp.read`); doctors granted `mtp.certify` (no role holds it by default)

**Purpose.** The list of MTP cases: "The woman's consent (Form C), the doctors' opinion (Form I) and the termination, as the admission register (Form III) records it."

**What it shows.**
- Banner **Confidential (MTP Act s.5A)**: "The woman's name and particulars are revealed to no one but a person authorised by law. Every case opened, printed or exported is recorded in the audit log with your name."
- **Status** filter (Certified, not yet done / Terminated / Cancelled). **Show every woman** appears when the list is filtered to one woman.
- Columns: Serial no., Woman (name, UHID), Pregnancy (weeks), Certified, Terminated on, Status. Click a row to open the case.
- With no cases: "A case is opened once the woman's consent and the doctors' opinion are taken."

**What you can do.**
- **Open MTP case** (`mtp.certify`) opens a dialog:
  - **Woman** (required; "Opening the case puts her record in the confidential MTP category.").
  - **Age (years)** (required, 10–60), **Length of pregnancy (weeks)** (required, 1–42), **Date of consent** (required, not in the future). The rule for that length of pregnancy is shown.
  - **She is mentally ill** tick box. Consent: **Her own consent** or **Consent of her guardian**, the latter with **Guardian's name** and **Relation to the woman** (both required). A guardian's consent is required under 18 or when she is mentally ill.
  - **Grounds of the opinion** (required, one or more): risk to her life; grave injury to her physical or mental health; pregnancy caused by rape; failure of a contraceptive device or method; substantial risk of a serious foetal abnormality.
  - **Category (rule 3B)**, required for 21–24 weeks. **Medical Board's opinion (reference)**, required beyond 24 weeks.
  - **Doctor who formed the opinion** rows: doctor, registration no., opinion on (**Add a doctor**, up to 3; over 20 weeks only the first doctor).
  - **Open case** shows "MTP case opened" with the next step, and opens the case. The case gets the next MTP serial number: facility code, MTP, year and a 4-digit number that restarts each year.

**Rules and checks.**
- Up to 20 weeks, one doctor's opinion. 21–24 weeks, two doctors and a rule 3B category. Beyond 24 weeks, only for a substantial foetal abnormality, with the Medical Board's opinion.
- Failure of a contraceptive is a ground only up to 20 weeks. The two opinions must come from different doctors (different registration numbers).
- Only for a female patient: "A termination of pregnancy is recorded for a woman."
- No case can be opened until the facility's certificate of approval is set: "Enter the place's MTP certificate of approval … under Administration › Settings before recording a termination."
- The dialog reminds that the signed consent and Form I are kept in the case file.

### 23. MTP case
**Where:** opened from MTP cases or the MTP register · **Route:** `/mtp/$caseId` · **Used by:** MRD officer (`mtp.read`: view and print); doctors granted `mtp.certify` (all actions)

**Purpose.** One case: the consent and opinion (Forms C and I), the second opinion, and the termination (Form III).

**What it shows.**
- Confidential banner. Title "MTP case *serial*", subtitle "*woman* · *UHID* · certificate of approval *no.*", and a status badge.
- Banners:
  - Cancelled, with the reason.
  - **Waiting for the second doctor's opinion** (over 20 weeks). The second doctor records it from their own sign-in, or confirms at this screen with their own user name and password. The first doctor never types it.
  - **Certified, not yet done** ("Record the termination once it is done; it then enters the admission register and the case cannot change.").
- **Consent and opinion (Forms C and I)**: Age, Consent, Length of pregnancy, Grounds, Category (rule 3B), Medical Board's opinion, Opinion formed by (each doctor, and whether the doctor recorded it themselves), Certified.
- **Termination (Form III)**, once done: Terminated on, Method, Performed by, Discharged on, Result, Remarks.

**What you can do.** Every action except printing needs `mtp.certify` and a case that is Certified, not yet done.
- **Record second opinion** (when one is awaited) opens **Second doctor's opinion**:
  - Choose **The second doctor confirms here with their own user name and password** (default) or **I am the second doctor, signed in as myself**.
  - With the first choice, the second doctor types their credentials in the panel ("Nothing is signed in, and the password is not kept.").
  - **Opinion on** (required, not after today) → **Record second opinion**.
- **Record termination** (when no opinion is awaited) opens **Record the termination**:
  - **Date of termination** (required; not before the consent and the opinions, not after today).
  - **Method** (required): Medical method of abortion, Vacuum aspiration, Dilatation and evacuation, or Other (Other needs **Remarks**).
  - **Performed by** (required), **Date of discharge** (on or after the termination), **Result and condition at discharge**, **Remarks**.
  - **Record termination** shows "Termination recorded … is entered in the admission register."
- **Correct details** reopens the case form as **Correct MTP case *serial*** → **Save**. Saving a correction sets aside a recorded second opinion: that doctor records it again.
- **Cancel the case** asks "Cancel MTP case X?" (for when she withdrew her consent or went elsewhere; "The case is closed and stays in no register."). Reason quick picks: She withdrew her consent, She went to another hospital.
- **Print forms** (print or download a PDF) is always available.

**Rules and checks.**
- Over 20 weeks the termination cannot be recorded until the second opinion is in.
- The second doctor must be an active doctor whose own practitioner record has a registration number, and must also hold the MTP certify right. It can never be the certifying doctor or the doctor of the first opinion.
- Once terminated, nothing on the case can change ("The termination is recorded in the register; the case cannot change."). A cancelled case is closed.
- If the woman is admitted when the case is opened, the case is linked to that stay.

### 24. MTP admission register
**Where:** Clinical › Termination of pregnancy › MTP register · **Route:** `/mtp/register` · **Used by:** MRD officer (`mtp.register`)

**Purpose.** The month's admission register (Form III) and the month's report to the Chief Medical Officer of the district (Form II).

**What it shows.**
- Subtitle with the facility's certificate of approval number, and the confidential banner.
- **Month** picker (no later than the current month).
- A warning when cases certified in the month are not yet done: "N cases certified this month are not yet done. Record the termination, or cancel the case, so the register is complete."
- Register columns:
  - Serial no. (with the admitted date; click to open the case).
  - Woman (name; UHID, age, religion, guardian; address).
  - Pregnancy (weeks; reasons: grounds · category).
  - Terminated (date and method, or "Not yet done"; discharged date · result).
  - Doctors ("Opinion:" who formed the opinion; "Performed:" who performed it), Remarks.
- With no rows: "No terminations this month — A case enters the register once it is certified; its termination is recorded on the case."
- **Monthly report (Form II)**: "N terminations done in the month, for the Chief Medical Officer of the district", with counts by Length of pregnancy, Religion, Age, Method and Reasons.

**What you can do.**
- **Download CSV** asks "Download the register?" ("The file contains the women's names, UHIDs and addresses, which the MTP Act keeps secret. The download is recorded in the audit log with your name. Keep it on a secure computer and delete it once it has been used.") → **Download** → "Register downloaded".

**Rules and checks.**
- The register holds the terminations done in the month and the cases certified in it that are not yet done. Cancelled cases are in no register.
- The admitted date is the woman's admission when she was admitted, otherwise the certification date.
- **Download CSV** is disabled when the month has no rows.

## Medical records

### 25. Overview
**Where:** Clinical › Medical records › Overview · **Route:** `/mrd` · **Used by:** MRD officer (`mrd.coding`, `mrd.records`)

**Purpose.** The medical records department's work at a glance: coding waiting, charts overdue and files not returned.

**What it shows.**
- Page **Medical records** ("Coding, chart completion, record requests and statistics").
- The three count tiles of the home-dashboard widget: **Waiting for coding**, **Overdue charts** and **Files not returned** (see Dashboard tiles).
- **Next to code** ("Oldest discharged episodes first"): up to eight episodes waiting, each with the patient, status badge, UHID, **In-patient**/**Out-patient** and the episode date. **Coding queue** opens the full list. Empty: "Nothing waiting for coding."
- **Overdue charts** ("Incomplete or deficient past the completion date"): up to eight charts, each with its open deficiencies and due date. **All charts** opens Patient charts filtered to overdue ones. Empty: "No overdue charts."

**What you can do.**
- Click a tile, an episode or a chart to open it.

**Rules and checks.**
- Each panel and tile shows only to holders of its permission: the coding ones need `mrd.coding`, the chart and file ones need `mrd.records`.

### 26. Coding queue
**Where:** Clinical › Medical records › Coding queue · **Route:** `/mrd/coding` · **Used by:** MRD officer (`mrd.coding`)

**Purpose.** The clinical coding worklist: discharged episodes waiting for ICD-10 coding, then coding waiting for a second coder to verify it.

**What it shows.**
- Filters:
  - **Status**: **All (to code first)**, **To code**, **To verify**, **Verified**.
  - **Episode from** and **Episode to**.
- Columns: **Patient** (name · UHID), **Episode** (**In-patient stay** or **Out-patient encounter**), **Episode date**, **Coded**, **Verified**, **Status**.
- Order: episodes to code first, then those to verify, oldest episode first. 25 per page.
- Empty: **Nothing to code**, "Episodes are added automatically when a patient is discharged."

**What you can do.**
- Click a row to open the episode (Coding episode).

**Rules and checks.**
- An episode joins the queue only when an in-patient is discharged. There is no button to add one by hand. The **Episode** column can read **Out-patient encounter**, but how such an episode would arrive is unclear.
- If the coder may not open a patient's chart, the patient shows by UHID only. A restricted (VIP) patient shows by initials.

### 27. Coding episode
**Where:** opened from Coding queue or Overview · **Route:** `/mrd/coding/$codingId` · **Used by:** MRD officer (`mrd.coding`)

**Purpose.** Code one episode, with ICD-10 diagnoses and ICD-10-PCS procedures, starting from the doctors' diagnoses. A second coder then verifies it.

**What it shows.**
- Header:
  - Patient, UHID, episode type and date.
  - Status badge: **Pending**, **Coded** or **Verified**.
  - **Clinical chart** and, for a stay, **Discharge summary**. These need `clinical.emr.read` and open the patient's EMR (→ see 02-op-doctors-desk.md; 03-inpatient.md, discharge summary).
- **Codes** ("Exactly one principal diagnosis. Procedures are coded in ICD-10-PCS."):
  - **Add diagnosis (ICD-10)**: offers only codes valid for claims.
  - **Add procedure (ICD-10-PCS)**.
  - A table with **Principal**, **Code**, **Title**, **Type** and a remove button.
  - **Coder's notes**.
- **Doctors' diagnoses** ("Recorded clinically for this episode"): each diagnosis with its type, whether it is primary, and its source. A diagnosis without a code carries **No code**.
- A green banner on a verified episode: saving new codes clears the verification.

**What you can do.**
- **Add all coded**, or **+** beside one diagnosis: copies the doctors' coded diagnoses into the codes. The first diagnosis becomes principal. A working diagnosis without a code has to be found and coded by the coder.
- Search the pickers by code (E11.9 or e119), words or shorthand (T2DM, HTN). Choose the **Principal** diagnosis. Remove a line.
- **Save codes (Ctrl+S)**: saves the codes and notes. The status becomes **Coded** ("A second coder can now verify it.").
- **Verify**: confirm "Verify this coding?". The status becomes **Verified**, and the coding is now used for insurance claims and the morbidity index.

**Rules and checks.**
- Saving stays off until all of these hold:
  - At least one diagnosis.
  - Exactly one principal diagnosis.
  - No procedure as principal.
  - No code twice.
  - At most 40 codes.
- In the diagnosis search, an asterisk (*) code carries **Not primary**. A dagger (†) code is the underlying disease.
- **Verify** is off in each of these cases ("A different coder must verify your coding."):
  - The codes are not saved yet.
  - There are unsaved changes.
  - The episode is already verified.
  - You saved the codes yourself.
- Saving new codes on a verified episode sends it back to **Coded** and takes it out of insurance claims until it is verified again.
- If someone else saved the episode in the meantime, your save is refused ("This coding was changed by someone else").

### 28. Patient charts
**Where:** Clinical › Medical records › Patient charts · **Route:** `/mrd/records` · **Used by:** MRD officer (`mrd.records`; **New chart** also needs `clinical.emr.read`)

**Purpose.** Track each chart's completion, deficiencies, archiving and retention. "Charts are completed within 7 days of discharge. Deficiencies are assigned to the treating doctor."

**What it shows.**
- Filters:
  - **Patient**: UHID, mobile, name or paper file number.
  - **Status**: **Incomplete**, **Deficient**, **Complete**, **Archived**.
  - Switches **Overdue only** and **Retention period over**.
- Columns:
  - **Patient**, with a red **MLC** badge for a medico-legal case.
  - **Episode**: **In-patient**, **Out-patient**, or **Paper *file number* · in-patient/out-patient**.
  - **Discharged**.
  - **Due**, with **Overdue** when late.
  - **Open deficiencies**.
  - **Keep until**: a date, or **Permanently**.
  - **Status**.

**What you can do.**
- Click a row to open the chart.
- **New chart**: opens a chart by hand. The dialog asks for:
  - **Patient** (required).
  - **Chart of**, one of two kinds:
    - **An encounter in the record**: choose the **Encounter** (required). Only out-patient, emergency, teleconsultation and check-up encounters are offered.
    - **A paper file**:
      - **File number** (required; letters, digits, / . -).
      - **Episode**: **Out-patient** or **In-patient stay**.
      - **Visit day**, or **Admitted on** and **Discharged on** (required).
      - **What the file holds**.
  - **Responsible doctor**: the encounter's doctor when left empty.
  - **Complete by**.
  - **Medico-legal case (MLC)**.

  **Open chart** opens the new chart.

**Rules and checks.**
- An in-patient chart opens itself at admission, so a stay is never offered here.
- A second chart for the same encounter, or for a paper file number already charted, is refused.
- A paper chart cannot be checked for gaps: MRD raises its deficiencies by hand. Its retention counts from the episode.
- **Retention period over** lists charts past their keep-until date (the privacy retention review links here). Medico-legal charts are never due. Nothing on this screen destroys a chart.

### 29. Patient chart
**Where:** opened from Patient charts or Overview · **Route:** `/mrd/records/$recordId` · **Used by:** MRD officer (`mrd.records`)

**Purpose.** One chart: its deficiencies, completion, archive location and retention.

**What it shows.**
- Facts:
  - **Status**, with **Overdue** when late.
  - **Admitted** and **Discharged**. A paper chart shows **Paper file**, **Visit day** or **Admitted**, **Discharged** and **The file holds** instead.
  - **Complete by**, **Completed**.
  - **Keep until**, or **Permanently (medico-legal)**.
  - **Archived at** (location · time).
  - **Medico-legal case**.
- While deficiencies are open: "Resolve the n open deficiencies before completing the chart. Doctors see theirs on their worklist."
- **Deficiencies (n open)**, open ones first:
  - **Deficiency**: its type and the details.
  - **Assigned to**, **Due**.
  - **Raised**, marked "· automatic" when found by the check.
  - **Status**: **Open**, or **Resolved** with its note.

**What you can do.**
- **Clinical chart**: opens the patient's EMR (needs `clinical.emr.read`).
- **Check for gaps**: checks the patient's record for unsigned encounters and notes, a missing diagnosis, a missing or unsigned discharge summary, and pending coding. It adds what it finds as automatic deficiencies and closes those since put right. A message gives the count of open deficiencies, or "Nothing is missing."
- **Add deficiency** opens a dialog with:
  - **What is missing**: Discharge summary missing or unsigned, Encounter not signed, Note not signed, Diagnosis missing, Consent missing, Signature missing, Coding pending, Other.
  - **Details for the doctor** (required).
  - **Assign to doctor**: defaults to the chart's doctor.
  - **Due by**.

  The deficiency appears on the doctor's worklist (→ see 02-op-doctors-desk.md, My worklist).
- **Resolve** on an open deficiency, with an optional note.
- **Mark complete**: asks for confirmation, then completes the chart. "The retention period starts now: out-patient charts are kept 3 years, in-patient charts 5 years, medico-legal charts permanently."
- **Archive** (complete charts only): **Storage location** (required): rack and shelf, box number or e-archive reference.

**Rules and checks.**
- **Mark complete** stays off while any deficiency is open.
- Resolving the last open deficiency returns the chart to **Incomplete**. MRD still completes it.
- Adding a deficiency to a **Complete** chart turns it back to **Deficient**.
- An **Archived** chart takes no new deficiencies and no resolutions. **Check for gaps** and **Add deficiency** are hidden on it.

### 30. Record requests
**Where:** Clinical › Medical records › Record requests · **Route:** `/mrd/requests` · **Used by:** MRD officer (`mrd.records`)

**Purpose.** Requests for patient files from departments, insurers, courts and patients. Issue the file on loan with a return date, or issue a copy, and track returns and late copies.

**What it shows.**
- A warning when copies for a patient or a court are waiting past 72 hours, with **Show them**.
- Filters:
  - **Status**: **Requested**, **Issued**, **Overdue (not returned)**, **Returned**, **Cancelled**.
  - **Copies waiting past 72 hours**.
- Columns:
  - **Request** number, with when it was requested.
  - **Patient**, with **From portal** for a request the patient made in the portal.
  - **Requested by** (· department), with the purpose.
  - **Copy by**, with **Late** when overdue, and "Return by *date*" for a file lent.
  - **Status**.

**What you can do.**
- **New request** ("New record request") asks for:
  - **Patient** (required).
  - **Requested by** (required).
  - **Department**.
  - **Purpose**: Patient care, Legal / court, Insurance claim, Research, Audit, Copy for the patient, Other.
  - **Details**: which admission or period, court order number.

  **Record request** gives the request its number.
- **Issue** (requested ones only) works in one of two ways:
  - *Lending the file*: give a **Return by** date (3 days ahead for Patient care, 7 for other purposes). Or tick **Give a copy of documents instead of lending the file**.
  - *Issuing a copy* (Copy for the patient, Legal / court, or a portal request): tick the **Documents for the copy** from the patient's signed or released documents (prescriptions, discharge summaries, MLC intimations, lab, radiology and cardiology reports). Each ticked document is made into a PDF at once and kept exactly as handed over, with its SHA-256. Tick none for a copy given on paper. The button reads **Issue n documents**.
- **Copy** (copies issued as documents) shows each file with its SHA-256 and a **Download**, byte for byte as issued. **Certificate PDF** and **Print certificate** give the certificate under the Bharatiya Sakshya Adhiniyam 2023, s.63(4), to be signed by the person in charge of the server and an expert.
- **Returned**: confirms the lent file is back in medical records.
- **Cancel** (the ✕ on a requested one): reason required.
- **Check a copy**:
  - Choose a file, or paste a SHA-256 from a certificate. A chosen file's SHA-256 is worked out on this computer, and the file is not sent anywhere.
  - **Check** names the copy, patient, recipient and date that issued the file, or says no copy issued by this hospital has it.

**Rules and checks.**
- A copy for the patient or a legal authority is due within 72 hours of the request (MCI Regulations 2002, reg. 1.3.2). **Late** marks a copy issued after that, or still waiting.
- A copy, and a request issued as documents, have no return date and never go overdue. Only a lent file can be marked **Returned**.
- If any document cannot be made into a PDF, nothing is issued.
- Only **Requested** requests can be issued or cancelled.

### 31. ICD catalogue
**Where:** Clinical › Medical records › ICD catalogue · **Route:** `/mrd/icd` · **Used by:** MRD officer (`mrd.coding`: add and edit codes); Doctor, Nurse (`clinical.emr.read`: search only); Hospital admin (`mrd.catalogue.import`: import)

**Purpose.** The diagnosis code list doctors and coders pick from: search it, maintain it, and load the full WHO and CMS files.

**What it shows.**
- **Catalogues**: one entry each for **ICD-10 (WHO 2019)**, **ICD-10-PCS procedures** and **ICD-11 MMS, saved from the WHO online search**. Each gives:
  - The codes in use and how many are codable.
  - Codes withdrawn.
  - The last import (file, when, by whom), or "The starter list only (n codes). Import the WHO file for the full catalogue."
- **Chapters** (ICD-10 only): chapters with their blocks. Clicking a block searches from its first code.
- Filters:
  - **Search**: code, words or shorthand.
  - **Classification**: **ICD-10 (WHO 2019)**, or **ICD-11 MMS, saved from WHO online**.
  - **Codable only**.
  - **Show switched-off codes** (coders).
- Columns:
  - **Code**, with a † (dagger) or * (asterisk) mark explained on hover.
  - **Title**, with search words and **Includes:** terms.
  - **Block**.
  - **Codable**: Yes, or **Category**.
  - **Source**: **Starter list**, **Imported file**, **WHO online**, **Added or edited here**.
  - **Status**, when switched-off codes are shown.

**What you can do.**
- **Search WHO online** (doctors and coders; type at least 2 characters). Words search ICD-11 MMS; a code such as E11 searches ICD-10. Coders can **Add** a result to the local catalogue. A result already held shows **In catalogue**.
- **Add code**, or click a row (coders), opens a drawer with:
  - **Code** (required; cannot be changed later).
  - **Title** (required).
  - **Classification**, **Search words**.
  - **Valid for coding and claims (most specific code)**.
  - **Active (offered in searches)**.
- **Import catalogue** (administrators): import the full catalogue file.
  - The file is either the WHO ICD-10 2019 ClaML file (.xml, or the .zip WHO provides) or the CMS ICD-10-PCS order file (.txt or .zip), at most 100 MB.
  - **Check file** first: it shows what would be added, updated, brought back and withdrawn, and the file's SHA-256, without changing anything.
  - **Import** then makes the changes. **Import another file** starts again.

**Rules and checks.**
- For a code from the starter list or the WHO file, the search words and **Active** can be changed freely. Changing the title, or whether it is codable, makes it the hospital's own code, and later imports leave it alone.
- A switched-off code is not offered in searches. Records that already hold it keep it.
- An import withdraws codes missing from the new file; it does not delete them.
- The same code twice is refused.
- The hospital imports its own licensed copy of the WHO file; HC360 does not ship it. One import runs at a time and can take minutes.

### 32. Procedure catalogue
**Where:** Clinical › Medical records › Procedure catalogue · **Route:** `/mrd/procedure-codes` · **Used by:** MRD officer (`mrd.coding`: add and edit codes); Doctor, Nurse (`clinical.emr.read`: search only)

**Purpose.** The ICD-10-PCS and hospital procedure codes offered in clinical coding and in the doctor's procedure notes.

**What it shows.**
- **Search**: a code (0DTJ4ZZ), words or shorthand (lap chole, LSCS).
- **Show switched-off codes** (coders).
- Up to 100 codes: the best matches for the search, otherwise the first by category.
- Columns: **Code**, **Title** (with search words), **Category**, **System**, **Status** (when switched-off codes are shown), **Source**.

**What you can do.**
- **Add code**, or click a row (coders), opens a drawer with:
  - **Code** (required) and **Title** (required).
  - **Code system**: ICD-10-PCS unless the hospital codes the procedure in another system.
  - **Category**: a speciality grouping.
  - **Search words**.
  - **Active (offered in searches)**.
- The CMS ICD-10-PCS file is imported on the **ICD catalogue** screen (linked from the page).

**Rules and checks.**
- Codes are saved in capitals. The same code twice in one system is refused.
- Changing the code, title, system or category of a file or starter-list code makes it the hospital's own, and later imports leave it alone.
- Switched-off codes are not offered in coding or in doctors' notes.

### 33. Morbidity report
**Where:** Clinical › Medical records › Morbidity report · **Route:** `/mrd/morbidity` · **Used by:** MRD officer (`mrd.records`)

**Purpose.** The disease (morbidity) index: how many episodes and patients had each diagnosis in a period, by sex and age band.

**What it shows.**
- Filters:
  - **From** and **To**: the last 30 days unless changed.
  - **Group by**: **ICD-10 code**, **Block (disease group)**, **Chapter**.
  - **Based on**: **Doctors' diagnoses (all episodes)** or **Verified MRD coding**.
- Tiles: **Episodes**, the number of codes, blocks or chapters, **Male / female**, **Children (0–14)**, **Elderly (65+)**.
- **Most frequent**: a bar chart of the top 15.
- Table: the code, block or chapter, **Title**, **Episodes**, **Patients**, **M / F**, **0–14**, **15–44**, **45–64**, **65+**.

**What you can do.**
- **Download CSV**: the full table for spreadsheets and state health returns, including other or unknown sex and unknown age.

**Rules and checks.**
- The period can be up to one year, and must start on or before its end.
- Each episode counts once in a row, and each patient once.
- **Doctors' diagnoses** leaves out differential diagnoses.
- **Verified MRD coding** counts only coding a second coder verified, and leaves procedures out.

### 34. Births
**Where:** Clinical › Medical records › Births · **Route:** `/mrd/births` · **Used by:** Doctor, Nurse, MRD officer (`mrd.births.record`: record a birth); MRD officer (`mrd.vital.register`: the register and the report to the Registrar)

**Purpose.** Record each birth in the hospital, live or still, against the mother's record. Medical records keeps the month's birth register and reports each birth to the Registrar within 21 days.

**What it shows.**
- Users without the register permission see **Births** with **Record a birth** and a note: "The birth register is kept by medical records".
- **Birth register** (`mrd.vital.register`):
  - **Month** picker, with the month's count of live and still births.
  - A warning for births past the 21 days: "a late registration needs a late fee, and after 30 days the permission of the prescribed authority (RBD Act s.13)".
  - Columns:
    - **Serial no.**, with the time of birth.
    - **Birth**: outcome, sex, weight, child's name.
    - **Mother**: name and UHID.
    - **Father**.
    - **Report by**, with **Overdue** when late.
    - **Status**: **Not yet reported** or **Reported**.
    - **Reported on**, **Registration no.**

**What you can do.**
- **Record a birth** opens "Birth report (Form 1)", or "Still birth report (Form 3)" for a still birth. It asks for:
  - **Mother** (required).
  - **Date and time of birth** (required).
  - **Outcome**: Live birth or Still birth.
  - **Sex** (required).
  - **Birth weight (g)**: 300 to 7,000.
  - **Length of pregnancy (weeks)**: 20 to 45, required for a still birth.
  - **Method of delivery** (required) and **Attended by** (required).
  - For a live birth: **Child's name** and **Baby's own record**. For a still birth: **Cause of the foetal death** (required).
  - **Father's name**.
  - **Mother's age (years)** (required).
  - **Children born alive to her, including this one**.
  - **Informant** (required).

  **Record birth** gives the birth its register serial number and opens it.
- **Report to Registrar** on a row (see Birth).
- **Download CSV**: the month's register, after a confirmation. The download is recorded in the audit log with your name.

**Rules and checks.**
- A still birth is a foetus of at least 28 weeks born dead. An earlier loss is not reported as a birth.
- The birth cannot be after now. The baby's own record cannot be the mother's.
- Births entered in error are left out of the register.

### 35. Birth
**Where:** opened from Births (and after recording one) · **Route:** `/mrd/births/$birthId` · **Used by:** as Births (`mrd.births.record`, `mrd.vital.register`)

**Purpose.** One birth's report (Form 1, or Form 3 for a still birth): correct it until it is reported, then report it to the Registrar.

**What it shows.**
- Header: **Birth** or **Still birth** with its serial number, the mother and UHID, the time of birth, and the status badge.
- Banners:
  - **Not yet reported**, with the report-by date.
  - **Overdue**, once the 21 days are over.
  - **Entered in error**, with its reason.
- The Form 1 / Form 3 facts:
  - Date and time, outcome, sex, child's name, baby's record.
  - Mother and her age, father, informant.
  - Weight, weeks of pregnancy, method of delivery, attended by.
  - Children born alive, cause of the foetal death.
- **Registration**: **To be reported by**, **Reported on**, **Registration no.**

**What you can do.**
- **Report to Registrar** (`mrd.vital.register`): **Reported on** (required; from the day of birth to today) and **Registration no.** (required; as CRS gave it). Then **Record report**.
- **Correct** (`mrd.births.record`): the recording form again.
- **Entered in error**: reason required, with presets "Recorded against the wrong mother" and "Recorded twice". The entry is kept, but it leaves the register and is not reported.
- **Print Form 1** / **Print Form 3**.

**Rules and checks.**
- **Report to Registrar**, **Correct** and **Entered in error** apply only while the birth is not yet reported. Once it is reported, a correction goes through the Registrar (RBD Act s.15).
- Only the person who recorded the birth can mark it entered in error.

### 36. Deaths
**Where:** Clinical › Medical records › Deaths · **Route:** `/mrd/deaths` · **Used by:** Doctor (`mrd.deaths.certify`: certify a death); MRD officer (`mrd.vital.register`: the register and the report to the Registrar)

**Purpose.** The doctor certifies the cause of a death in the hospital (medical certificate of cause of death, MCCD, Form 4). Medical records keeps the month's death register and reports each death to the Registrar within 21 days.

**What it shows.**
- Users without the register permission see **Deaths** with **Certify a death** and a note: "The death register is kept by medical records".
- **Death register** (`mrd.vital.register`):
  - **Month** picker, with the month's deaths and how many were medico-legal.
  - A warning for deaths past the 21 days.
  - Columns:
    - **Serial no.**, with the time of death.
    - **Deceased**: name, UHID, sex, age.
    - **Underlying cause**, with the manner (and **MLC** for a medico-legal case) and "Certified by *doctor*" under it.
    - **Report by**, with **Overdue** or **Not yet confirmed** under it where they apply.
    - **Registration no.**, with "Reported *date*" under it.
    - **Status**.

**What you can do.**
- **Certify a death** opens "Medical certificate of cause of death (Form 4)". It asks for:
  - **Deceased** (required).
  - **Date and time of death** (required).
  - **Age (years)**: asked only when the record has no date of birth.
  - **Part I**: lines **(a) Immediate cause** to **(d) Underlying cause**, each with the condition and its onset before death. Line (a) is required, and no blank lines are allowed between entries.
  - **Part II: other significant conditions contributing to death**.
  - **Manner of death** (required): Natural, Accident, Suicide, Homicide, Pending investigation.
  - **Medico-legal case**: "The police were informed (MLC)".
  - **If a woman aged 15 to 49, pregnancy**: required for such a woman.
  - **Your medical council registration no.** (required). **Certified by** is the signed-in doctor.

  **Certify death** marks the patient deceased and opens the certificate.
- **Report to Registrar** on a row (as on the certificate page).
- **Download CSV**: after a confirmation; the download is audited.

**Rules and checks.**
- **Pending investigation** is allowed only for a medico-legal case.
- The time of death can be neither after now nor before the patient's birth. A patient has one certificate.
- A certificate still waiting for a second doctor's confirmation has no **Report to Registrar** button.

### 37. Death certificate
**Where:** opened from Deaths (and after certifying) · **Route:** `/mrd/deaths/$deathId` · **Used by:** Doctor (`mrd.deaths.certify`, `mrd.deaths.confirm`); MRD officer (`mrd.vital.register`)

**Purpose.** One death certificate: its confirmation by a second doctor, corrections, the report to the Registrar, and the printout.

**What it shows.**
- Header: serial number, the deceased and UHID, the time of death, and the status badge.
- Banners, when they apply:
  - **Not yet confirmed**: a second doctor confirms the certificate before the death is reported.
  - The approval still waiting, while a confirmation or a void request is open.
  - **Not yet reported** or **Overdue**.
  - **Entered in error**.
- **Medical certificate of cause of death (Form 4)**:
  - The deceased, sex, age, time of death.
  - The Part I table: line, **Condition**, **Interval between onset and death**.
  - Part II, **Manner of death**, **Medico-legal case**, pregnancy.
  - **Certified by**, with the doctor's registration number and the time.
  - **Confirmed by**, or "Not yet confirmed by a second doctor".
- **Registration**: **To be reported by**, **Reported on**, **Registrar's registration no.**

**What you can do.**
- **Ask for confirmation**: shown to the certifying doctor while the certificate is unconfirmed and no request is waiting. Another doctor confirms it in Approvals (→ see 09-people-insights-admin.md, Approvals).
- **Report to Registrar** (`mrd.vital.register`): **Reported on** and **Registration no.**, as for a birth.
- **Correct** (`mrd.deaths.certify`): the certifying form again. A doctor other than the certifier enters their own registration number. A correction takes away any confirmation, and confirmation is asked again.
- **Entered in error** (unconfirmed certificate) or **Ask to void** (confirmed certificate): reason required, with presets "Certified for the wrong patient" and "Certified twice".
  - **Entered in error** takes the certificate out of the register at once and takes back the deceased mark.
  - **Ask to void** waits for another confirming doctor to approve. Until then the certificate and the deceased status stand.
- **Print certificate**.

**Rules and checks.**
- If the hospital requires confirmation (a hospital setting, on by default), a second doctor confirms the certificate before it can be reported. This is the approval **Death certificate** (`mrd.deaths.confirm`), and the certifier can never confirm their own certificate.
- While a confirmation or a void request is waiting, **Correct**, **Entered in error** and **Report to Registrar** are hidden.
- Only the certifying doctor marks the certificate entered in error or asks to void it. Voiding is the approval **Confirmed death certificate voided** (`mrd.deaths.confirm`, another doctor).
- Once reported, the certificate cannot change here; a correction goes through the Registrar.
- The patient stays deceased if one of their emergency cases was closed as died.

### 38. Notifiable diseases (IDSP)
**Where:** Clinical › Medical records › Notifiable diseases · **Route:** `/mrd/idsp` · **Used by:** MRD officer, Quality manager (`mrd.idsp.report`)

**Purpose.** The disease surveillance register. It holds:
- the cases the hospital's diagnoses and lab results raised;
- each week's P and L forms, to upload to IHIP and record as reported (a nil report too);
- the outbreak-prone cases;
- tuberculosis cases to notify on Ni-kshay.

**What it shows.**
- **Reports overdue**: names the weeks (e.g. 2026-W43) whose forms are late.
- **Outbreak-prone cases, last two weeks**.
- **Tuberculosis: notify on Ni-kshay**: each case with the patient, **Diagnosed** (ICD code, or test and result) and **Waiting** (days). Below it, **Notified on Ni-kshay, last 90 days**, with each **Ni-kshay ID** and its date.
- **Weeks**: this week and the eight before it. For each week:
  - **P form** and **L form**: the case counts, each with **Reported** once reported.
  - **Due**, with **Overdue**, or "n added since" when cases arrived after the report.
- A week, opened by clicking it, has two sections: **P form (presumptive)** and **L form (laboratory-confirmed)**. Each section shows:
  - A status line: "Reported on … with n cases / no cases (nil report), IHIP …", "Not yet reported", or "The week is not over".
  - Its cases:
    - **Disease**, with **Outbreak-prone** where it applies, and the source: **Diagnosis**, **Lab result** or **Added by hand**.
    - **Patient**, **Address**, **Onset**.
    - **Diagnosed** or **Result**.
    - **Status**.

  Below the two forms, a **Discarded** list.
- When an alert opens the screen, the case shows at the top with what to do: inform the district surveillance unit within 24 hours, or notify it on Ni-kshay.

**What you can do.**
- **Add a case** ("Add a notifiable case") asks for:
  - **Patient** (required) and **Disease** (required).
  - **Date of onset**.
  - **Test** and **Result**: only for a result from an outside laboratory.

  With a result the case goes on this week's L form; without one, on the P form. The dialog warns for an outbreak-prone disease, and for TB (notified on Ni-kshay, not on the forms).
- **Download CSV** (on each form): the line list for the IHIP upload, after a confirmation. It names the patients with their addresses and mobile numbers, and the download is audited.
- **Record report** / **Report again**: **Sent on** (required; after the week's Sunday and not in the future) and **IHIP reference**. A form with no cases is recorded as a nil report.
- **Discard** (open cases): reason required. If the week was already reported, correct the case on IHIP too.
- **Record Ni-kshay ID**, or **Correct** for a notified case: the **Ni-kshay ID** (letters and digits) and **Notified on** (from the first diagnosis to today).
- **Dismiss** closes the alert banner. **All weeks** goes back from a week.

**Rules and checks.**
- A case opens automatically when:
  - a doctor records a diagnosis (not a differential) with a listed ICD-10 code: it goes on the week's P form;
  - a released positive test confirms it: it goes on the L form.
- The same disease in the same patient within 30 days is one case (within a year for TB).
- Weeks run Monday to Sunday, and the forms are due the Monday after. **Record report** stays off until the week has ended.
- Cases added after a report show "n added since: report again".
- An outbreak-prone disease alerts every holder of `mrd.idsp.report` at once, without patient details. Each new TB case alerts them to notify it on Ni-kshay.
- Not built: sending to IHIP or Ni-kshay (both are done by hand on their portals), and the S (syndromic) form.

## Dashboard tiles and shortcuts

Quick actions and home-dashboard widgets show only to staff who hold their permission.

**Emergency**

- No quick actions or home-dashboard widgets.

**Blood bank**

- **Quick action: Request blood.** "Component, units and urgency for a patient"; opens **Request blood**. Seen by Doctor, Nurse, Blood bank officer (`bloodbank.requests.create`).
- **Widget: Blood stock** (two columns wide). "Packed red cells available now, by group": the eight ABO/Rh(D) groups with the packed red cells available, flagged **Low** or **None**. It adds a red line "n emergency requests open" when there are any, and "Expiring within 3 days: n" with the first three units (or "No units expire in the next 3 days."). **Inventory** opens **Blood stock**. Seen by Doctor, Nurse, Blood bank officer (`bloodbank.read`).

**Dialysis**

- **Quick action: Dialysis board.** "Today’s machines, shifts and sessions"; opens the **Dialysis board**. Seen by Doctor, Nurse, Dialysis technician (`dialysis.sessions.manage`).
- **Widget: Dialysis today** (button **Board**). Today's counts of **Scheduled**, **On dialysis**, **Completed** and **Missed**. It alerts "N machines need disinfection" and "N patients are due today but not booked", or says "All machines are disinfected and every due patient is booked." Seen by Doctor, Nurse, Dialysis technician (`dialysis.sessions.manage`).

**Physiotherapy**

- **Quick action: Physiotherapy worklist.** "Today’s sessions to record"; opens the **Physiotherapy worklist**. Seen by Physiotherapist (`physio.treatment.manage`).
- **Widget: Physiotherapy today** (button **Worklist**). "N to see · M done", then up to six waiting sessions (time, patient, "session n of N", status), each opening its referral. Otherwise "Everyone booked for today has been seen." or "No sessions booked for today." Seen by Physiotherapist (`physio.treatment.manage`).

**Termination of pregnancy**

- No quick actions or home-dashboard widgets.

**Medical records**

- **Quick action: Code discharges.** "ICD-10 coding waiting after discharge"; opens the **Coding queue**. Seen by MRD officer (`mrd.coding`).
- **Widget: Medical records** (two columns wide). Three count tiles, each opening its list; a count that could not load shows a dash. The same tiles head the MRD **Overview**. Seen by MRD officer (`mrd.coding` or `mrd.records`).
  - **Waiting for coding** ("Discharged episodes"): opens the **Coding queue**.
  - **Overdue charts** ("Past their completion date"): opens **Patient charts** filtered to overdue.
  - **Files not returned** ("Issued files past due"): opens **Record requests** filtered to **Overdue**.
