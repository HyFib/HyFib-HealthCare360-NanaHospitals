# Out-patient (OP) — registration, appointments and front office

This part covers the front-desk side of an out-patient visit:
- finding or registering the patient (UHID, ABHA, the duplicate check and merging duplicates);
- booking appointments and keeping doctors' OPD schedules;
- checking patients in with a queue token;
- running the queue and the waiting-area display;
- the other front-office desks: ABHA scan and share, enquiries, visitor passes and health check-ups.

The Front office role uses most of these screens. Nurses, doctors, CRM executives and the medical records officer use some of them. What happens once the patient reaches the doctor (consultation, prescription, OP billing and pharmacy) is in → see 02-op-doctors-desk.md.

## How the work flows

### A patient's out-patient visit
1. **Find the patient first.** Press **Ctrl+K**, or use Patients › **Find patient**. Search by UHID, 10-digit mobile number, ABHA number or name. A patient who has been before must not be registered again.
2. **Register a new patient** (Patients › **Register patient**).
   - HC360 looks for possible duplicates while you type and again when you save.
   - The UHID (the facility code followed by 8 digits) is issued on saving. Print the UHID card, and verify the mobile number by a code if the patient agrees.
   - If ABDM is switched on, a patient who scanned the hospital's QR code with their ABHA app can be registered from **ABHA scan and share** with the form already filled in.
   - Duplicates found later are joined with **Merge duplicate…**, which a second person approves.
3. **Appointment or walk-in.**
   - **With an appointment.** The booking was made earlier by phone, at the desk, on the website, at a kiosk, on WhatsApp or in the patient portal. On the day, the desk checks the patient in from **Today's appointments**.
   - **Walk-in.** Use **Check in** on the patient profile, or **Check in now** right after registration.
4. **Check-in** opens the OP visit (visit number) and gives the patient a queue token for the department. The token number can go to the patient by SMS/WhatsApp. Print the token slip.
5. **Queue.** The department's **Patient queue** calls the next token (F2), and the waiting-area display shows and announces it. Then **Start consultation**, and **Finish** when done.
6. **Doctor.** Vital signs, consultation, orders and prescription → see 02-op-doctors-desk.md, Consultation.
7. **Billing and pharmacy.** The consultation bill, the pharmacy bill and dispensing → see 02-op-doctors-desk.md.
8. **The visit closes** when the work is done, or the desk closes it.

**Status lifecycles**
- Appointment: **Booked** → **Confirmed** → **Checked in** → **With doctor** → **Completed**.
  - Side exits: **Cancelled**, **No-show** and **Rescheduled**. A rescheduled booking is kept as history and a new booking is made at the new time.
- Visit: **Open** → **In progress** → **Completed**.
  - Side exit: **Cancelled**. A cancelled visit cannot be reopened.
- Queue token: **Waiting** → **Called** → **In service** → **Completed**.
  - Side exits: **Skipped** (**Not present**) and **No-show**, both of which can be **Put back** into the queue; **Cancelled** (its visit was cancelled).
- Out-patient journey (shown on the patient profile and on **Patients in hospital**): Checked in → Called → In consultation → Consultation signed → Visit closed.
  - Investigations done, Medicines dispensed, Billed and Paid are tracked alongside.
- Out-patient steps: Check-in → Vital signs → Consultation → Pharmacy → Consultation bill → Pharmacy bill.
  - These are enforced only where the facility makes them compulsory ("Steps enforced"); otherwise they are advice ("Steps advisory").

### Other desk work
- Waitlist request: **Waiting** → **Slot offered** → **Booked**. Side exits: **Cancelled**, **Expired**.
- Health check-up: **Booked** → **Checked in** → **In progress** → **Completed**. Side exits: **Did not come**, **Cancelled**.
  - Each station: pending → **Done**, or **Not done** with a reason.
- Enquiry: **Open** → **In progress** → **Resolved** or **Converted**.
- Visitor pass: **Active** → **Checked out**, **Expired** or **Revoked**.
  - Repair work: **Active** or **Expired** → **Checked out**, only once what was done is recorded.
- ABHA share: **Waiting** → **Registered** or **Dismissed**.
- Downtime UHID: **Not entered** → **Entered** or **Voided**.

## Screens

### 1. Find patient
**Where:** Patient services › Patients › **Find patient** · **Route:** `/patients` · **Used by:** nearly every clinical and desk role — Doctor, Nurse, Front office, Billing, Cashier, Insurance desk, Pharmacist, lab and imaging staff, MRD officer and others (`patients.read`)

**Purpose.** "Search by UHID, mobile number, ABHA number or name". Check here before registering anyone.

**What it shows.**
- Search box ("UHID, 10-digit mobile, ABHA or name").
- **Gender** filter: All, Male, Female, Other, Unknown.
- **Category** filter: General, Staff, Staff dependent, Senior citizen, Vip, Corporate, Insurance, Government scheme, Below poverty line, Charity, International.
- Columns:
  - UHID;
  - Name, with a shield for a restricted record and a **Deceased** badge;
  - Age / Sex;
  - Mobile (partly hidden);
  - Category;
  - Last visit ("No visits");
  - Registered.
- 25 per page.
- Empty: "No patients match your search — Check the UHID or mobile number, or register the patient as new."

**What you can do.**
- **Register patient** — shown to staff who may register.
- Click a row to open the patient profile (screen 3).

### 2. Register patient
**Where:** Patient services › Patients › **Register patient**. Also opened from Front office, Book appointment, Enquiries and ABHA scan and share. · **Route:** `/patients/register` · **Used by:** Nurse, Front office, Billing, Insurance desk (`patients.register`)

**Purpose.** Creates the patient's record and issues the UHID. "A UHID is issued on saving. Press Ctrl+S to save."

**What it shows.**

**Patient details**
- Title: Mr, Mrs, Ms, Master, Baby, Dr.
- **First name** (required, letters only), Middle name, Last name / surname.
- **Gender** (required): Male, Female, Other.
- **Date of birth or age** (required): the date of birth, or the age only, in years (0–130) and months (0–11).
- Blood group ("Not known").
- Relation (S/o, D/o, W/o, H/o, F/o, M/o, Guardian) and Father / husband / guardian name.
- Marital status.
- Patient category (General unless changed).

**Contact**
- Mobile ("Used for SMS/WhatsApp updates and patient portal sign-in"), Alternate phone, Email, Preferred language.
- Switch "Patient agrees to WhatsApp reminders and updates on this number". It needs a mobile number.
- Switch "Patient was given the privacy notice". The notice version is recorded.
- Address: House / street, Area / locality, City / town / village, District, State, PIN code (6 digits).

**Emergency contact**
- Name, Phone, Relationship.

**Health IDs**
- ABHA number (14 digits), stored encrypted.
- ABHA address (name@abdm).
- Aadhaar (optional). It is kept encrypted, and staff see its last 4 digits. When you type a number, tick **The person agreed** beside it. Your name and the time are kept with it.

**Other**
- Occupation, Religion, Nationality (Indian unless changed).
- "Restricted record (VIP, staff or high-profile patient)".
- Notes for the front desk.

**Side panel**
- Photo: **Take photo**, **Upload**, **Remove**.
- **Possible matches**, updated while you type. Each shows "Likely same" (a strong match) or "Similar", with **Open this record**.
- Matching starts once there is a name of 2+ characters together with a last name or date of birth, or a mobile, ABHA or Aadhaar number.

**What you can do.**
- **Register and issue UHID** (or Ctrl+S), or **Cancel**.
- **Paper form**: for a patient registered on paper while HC360 could not be reached.
  - Enter the downtime UHID written on the form ("UHID on the form", required) and "Registered on the form at" (required).
  - The record keeps that UHID and that time (→ screens 5 and 6).
- **Draft**: a half-filled form is kept on this computer. Coming back offers **Restore it** or **Discard**.
- **From an ABHA share**: "Filled in from the ABHA shared at token *n* … Check the details with the patient before saving." The share leaves its queue once the patient is registered.
- **From an enquiry**: the name and phone are already filled in.

**Dialogs**
- **"This patient may already be registered"** — the duplicate check on saving. It lists the matching records.
  - To go on, answer "Why is this a different person?" (10–500 characters; kept in the audit trail) and choose **It's a different person, register**.
  - Or choose **Go back**.
- **"Patient registered"**
  - Shows the UHID in large type, and the mobile number with **Verified** or **Not verified**.
  - Buttons: **Verify mobile**, **Print UHID card**, **Open profile**, **Register another**, **Check in now**.
- **Verify mobile**
  1. **Send code** sends a 6-digit code by SMS, and by WhatsApp where switched on.
  2. The patient reads the code out.
  3. Type it in and confirm.
  - At most 3 codes go to a number in 15 minutes.
  - It is optional. Until the number is verified, the patient portal also asks for the date of birth or UHID, and documents are sent without attachments.

**Rules and checks.**
- Without the WhatsApp consent, reminders, feedback requests and offers are not sent. Bills and reports still go, unless the number has replied STOP.
- A restricted record is opened only by authorised staff, and every opening is audited.
- A paper registration is accepted only within the registration back-entry window: 90 days, unless the administrator has set less. Older paper needs an approved late back-entry (screen 6).

#### Check-in dialog (walk-in visit)
Opened from **Check in** on the patient profile and from **Check in now** after registration. Used by Doctor, Nurse and Front office (`visits.manage`). Title: "Check in *name*".

**Fields**
- **Aadhaar**: the last 4 digits of the number on record, or **Add Aadhaar** when there is none (Nurse, Front office). It is optional, with the tick **The person agreed**.
- **Department** (required: "Choose a department.").
- Doctor ("Any available doctor").
- Visit type: **Out-patient (OP)**, **Emergency**, **Day care**, **Health check-up**.
- Payment by: Self (cash / card / UPI), Insurance, Corporate, Government scheme, Staff, Charity.
- Queue priority: Normal, Priority, Emergency ("Priority: senior citizens, pregnant women, differently-abled").
- Reason for visit.
- Referred by: Self / walk-in, Doctor, Hospital, Health camp, Online, Corporate, Advertisement, Other — with the referrer's name.
- "Medico-legal case (MLC)". When it is on, the MLC number is required.
- "Send the token number to the patient by SMS/WhatsApp" (on unless turned off).

**Saving**
- **Check in and issue token** shows "Checked in": the token number, department · doctor, the visit number, and the next out-patient step ("Next: …") with "Steps enforced" or "Steps advisory".
- Then **Print token slip** or **Done**.
- An out-patient visit made here is marked as a walk-in. A patient who has an appointment is checked in from the appointment instead (screen 7), so the booking and the visit are linked.

### 3. Patient profile
**Where:** opened from Find patient, the search box (Ctrl+K) and most patient lists · **Route:** `/patients/$patientId` · **Used by:** everyone who may read patients (`patients.read`); each action needs its own permission, noted against it

**Purpose.** The patient's front-office record: identity, visits, consents, ID checks, portal access and documents.

**What it shows.**
- The patient banner: name, UHID, age and sex, and flags.
- **A restricted (VIP) record** keeps its details hidden.
  - Doctors and nurses (`patients.break_glass`) see "Reason for emergency access" (at least 15 characters) and **Request emergency access**.
  - The access is time-limited ("Emergency access granted — Until *time*") and recorded.
  - Everyone else sees "Ask the treating doctor or the duty medical officer to open this record."
- **Banners**
  - "Merged record" with **Open the surviving record**: this UHID was merged into another.
  - "Change waiting for approval": an identity change, the deceased status or a lifted restriction is waiting for a second person. It says who decides. The record keeps its present values until then.
  - Merge requests waiting for approval.
- **Journey** card (`visits.read`; not at a pharmacy login)
  - The current out-patient visit, casualty visit or in-patient stay as a row of stages (In progress / Completed / Cancelled).
  - Lines for operations and lab orders.
  - It refreshes every minute.
- **Out-patient steps** card (`visits.read`, while an OP visit is open; not at a pharmacy login)
  - Check-in, Vital signs, Consultation, Pharmacy, Consultation bill, Pharmacy bill.
  - Each step shows Pending, Done, Overridden or Not needed, and the current step is marked.
- **Pharmacy bills** card (a pharmacy login only, in place of the two above)
  - The pharmacy's own invoices for the patient, of every date, and what was issued to them in the wards. A row opens it.

**What you can do.**
- **Check in** (Doctor, Nurse, Front office — `visits.manage`; not offered for a deceased patient) opens the check-in dialog (screen 2).
- **Edit** (needs `patients.register` and `patients.contact.read`) opens screen 4.
- **History** shows who changed the record and when, field by field, and the approvals asked for.
- **More** menu:
  - **Open clinical chart** (Doctor, Nurse, MRD officer — `clinical.emr.read`) → see 02-op-doctors-desk.md.
  - **Book appointment** (`scheduling.appointments.book`) opens screen 8 with this patient chosen.
  - **Admit** (`inpatient.admissions.admit`) → see 03-inpatient.md.
  - **Print UHID card**.
  - **Merge duplicate…** (MRD officer and the hospital administrator — `patients.merge`).
- **Out-patient step buttons**, shown when the facility makes the steps compulsory:
  - **Vital signs not taken…** — Doctor or Nurse, with a reason of at least 5 characters.
  - **No medicines prescribed…** — Doctor, with optional advice.
  - **Override…** — hospital administrator only, with a reason of 10–500 characters. It is recorded as a critical audit event.

#### Tab: Overview
- All the registration details.
- Phone numbers, email and address are shown in full only to staff who contact or bill patients (`patients.contact.read`): Doctor, Nurse, Front office, Billing, Cashier, Insurance desk, MRD officer, CRM executive. Everyone else sees them partly hidden.

#### Tab: Visits
- Columns: Date, Visit, Type, Department, Doctor, Token, Status. 10 per page.
- Row menu (Doctor, Nurse, Front office — `visits.manage`). It is offered only on open or in-progress visits that are not in-patient stays.
  - **Close visit**: "Mark the visit … as completed. Its queue token is finished and leaves the queue." Confirm with **Close visit**.
  - **Cancel visit**:
    - A reason is required, up to 300 characters ("For example: the wrong patient was checked in"). It is kept with your name and the time.
    - The queue token is cancelled and charges not yet billed are withdrawn.
    - Once the doctor has started the visit, the cancellation waits for approval: "a front-office supervisor or the treating doctor decides" (→ see 09-people-insights-admin.md, Approvals).

#### Tab: Consents
Used by Doctor, Nurse and Front office (`patients.consents`).
- A WhatsApp opt-in bar with **Record WhatsApp opt-in**.
- **Record consent**, by group:
  - Treatment: General treatment, High-risk procedure, Anaesthesia, Blood transfusion.
  - Records and messages: Privacy notice given, Sharing records with other care providers, SMS and WhatsApp updates, Health offers and news.
  - Other: Video consultations, Photographs, Research.
- The consent form:
  - Whether consent was given or refused.
  - For sharing, the scope: the whole record, or limited by who, what for, which records, which dates and until when.
  - Who signed: the patient, or someone on their behalf (name and relation).
  - Witness, form version (1.0 unless changed) and notes, then **Save**.
- Table: Consent, Decision (Given / Refused / Withdrawn), Recorded, Signed by, Version.
- **Withdraw** needs a reason. The consent stays in the table as history.
- Sharing the whole record without a signed form needs a second member of staff to type their own user name and password on the same screen.

#### Tab: Identity
**Check identity with fingerprint** — Front office (`patients.identity.verify`), in HC360 Desktop with a UIDAI-certified fingerprint reader.
1. Enter the Aadhaar number or Virtual ID and tick the patient's consent.
2. **Capture fingerprint**.
3. **Check with UIDAI**. Where it is configured, a training simulator answers instead.
- Results: Verified, Not verified or Could not check. Only the last 4 digits are kept.

**Check ABHA with ABDM** — only when ABDM is switched on.
1. A code is sent through the ABHA number or the mobile number on record: **Send code**.
2. Type the code and choose **Check code**.
- Results: Waiting for the code, Matches the record, Differs from the record, Not checked, Code expired.

#### Tab: Portal access
- The tab shows only while the patient portal is switched on under Hospital setup › Features. With the portal off, a link to this tab opens **Overview** instead.
- **Send portal link** by SMS and/or WhatsApp (`patients.register`).
  - It is refused for patients in a sensitive category, for records with no mobile number, and when the portal has no public address.
  - Opening the link sends a sign-in code to the same number.
- **Share with a family member** (`patients.consents`).
  - Enter their mobile number and relation, who agreed (the patient or a guardian), and tick that their ID was checked.
  - Codes go to both numbers and are typed in "Enter the two codes".
- A table of family members who see the records, or whose sharing has ended. **Stop sharing** needs a reason.

#### Tab: Documents
Used by Doctor, Nurse, Front office, Insurance desk and MRD officer (`patients.documents`).
- **Attach** a document:
  - the file: PDF, JPG or PNG, up to 25 MB;
  - the Type: Id proof, Insurance card, External report, Referral letter, Consent, Prescription, Discharge summary, Imaging, Photo, Other;
  - Title, Document date and Source.
- Table: Title, Type, Document date, Added, Source, Size.
- Click a row to view the document. **Remove** takes it off the record.

#### Tab: ABDM records
Shown only when ABDM is switched on, to doctors (`abdm.records.request`) and the MRD officer (`abdm.export`).
- Requests linking records to the patient's ABHA, made automatically or by staff. **Link again** resends one.
- **Ask for records through ABDM** (Doctor):
  - Give the purpose, the kinds of record, From / To dates, and Keep until (at most 1 year).
  - Status: Sent, Waiting for the patient, Granted, Denied, Revoked, Expired, Not sent. **Ask again** resends.
- Records received are listed.

#### Cards below the tabs
These are covered in → see 09-people-insights-admin.md, Privacy.
- **Privacy** (`privacy.requests.log` / `privacy.requests.read`): the nominee, and **Log a request for this patient**.
- **Guardian consent**, for patients under 18 (DPDP Act section 9).
- **Sensitive categories** ("Confidential record"; Doctor — `patients.sensitive.manage`): HIV, Mental health, MTP, Sexual violence.
  - **Change categories** needs a reason of 10+ characters.
  - Removing a category needs another doctor's approval.

#### Merge duplicate record (dialog)
1. Choose the record to keep. The two records are shown side by side.
2. Give a reason (10+ characters) and tick "… I understand this cannot be undone."
3. **Ask to merge into *UHID***. A second person approves the merge (→ see 09-people-insights-admin.md, Approvals).
- When it is approved, the duplicate's visits, tokens, consents, documents, identity checks, appointments and waitlist requests move to the record kept.
- The duplicate stays only as a pointer ("Merged record").

### 4. Edit patient
**Where:** patient profile › **Edit** · **Route:** `/patients/$patientId/edit` · **Used by:** Nurse, Front office, Billing, Insurance desk (`patients.register` together with `patients.contact.read`)

**Purpose.** Corrects or updates a registration.

**What it shows.**
- The registration form, filled in, with any change that is already waiting for approval.
- **Record status**:
  - **Remove ABHA *masked number***;
  - **Remove Aadhaar ending *last 4 digits***;
  - **Record is active**;
  - **Patient has died**, with **Date and time of death** (required).
- **Asked for approval** appears when a change needs a second person. It shows "Who decides" and asks for a **Reason for the change** (required, up to 500 characters; "The person who approves it reads this.").

**What you can do.**
- **Save changes**. When part of the change needs approval, the button reads **Ask for approval**.
- **Cancel**.
- **Change mobile number** / **Add mobile number**:
  1. Type the new number and choose **Send code**. A 6-digit code goes by SMS to the new number only.
  2. The patient reads the code out. Type it and confirm.
  - The code "Works until *time*". **Send a new code** is available after a short wait: three codes to a number in 15 minutes.
  - A change still waiting for its code carries on at the code step when the dialog is opened again.

**Rules and checks.**
- **A first Aadhaar number** saves at once. So does the full number of a patient whose record has only its last 4 digits.
- **Name, sex, date of birth, ABHA number or address, and another Aadhaar number.** The desk that registered the patient can correct these at once, within a day and before the patient is seen. After that the change waits for someone who approves identity changes: the MRD officer or the hospital administrator (`patients.identity.approve`).
- **Lifting the VIP restriction** waits for someone else who may open restricted records.
- **Marking the patient as died, or taking it back,** waits for someone who approves identity changes. A death certified by a doctor is taken back only by marking the certificate as entered in error.
- Everything else saves at once ("Another person decides it; until then the record keeps its present details. The rest is saved.").
- Once a patient is marked as died, their open appointments end and their waitlist requests close. No reminders or offers are sent to them.
- **Who cannot edit.**
  - Staff without `patients.register` see "You cannot edit patients' details".
  - Staff who only see contacts partly hidden see "You cannot edit this patient's details" and are asked to go to the front desk.
- **If someone else saved first:** "Someone else updated this record — The latest details have been loaded. Please make your change again."

### 5. Downtime UHIDs
**Where:** Patient services › Patients › **Downtime UHIDs** · **Route:** `/patients/downtime` · **Used by:** MRD officer and the hospital administrator (`patients.downtime`)

**Purpose.** "UHIDs kept with each desk's paper forms for when HC360 cannot be reached, and which have been entered since". The records officer prepares the kits. The registration desks do not see this screen.

**What it shows.**
- **Kits**, with these columns:
  - Kit: its name, when it was issued and by whom;
  - UHIDs: the first and last in the kit;
  - Entered, for example "12 of 25 entered, 1 voided";
  - Status: **Accounted for**, or "*n* not entered".
- **Paper forms**: blank A4 forms laid out like HC360's own screens, each with **Print**:
  - Patient registration;
  - OP consultation and prescription;
  - Laboratory and imaging requisition;
  - Medication administration record;
  - Bill and receipt;
  - Back-entry tally.

**What you can do.**
- **Issue UHIDs** opens "Issue downtime UHIDs":
  - **Kit**: where it is kept, for example "Main reception, kit 2" (required).
  - **Number of UHIDs**: about a day's registrations at that desk, from 1 to 200.
  - **Issue**. The UHIDs are taken from the UHID series at once, so HC360 will never give them to anyone else. The new kit then opens.
- **Open a kit** to see its progress and to **Print sheet**: each UHID with its barcode, to keep with the paper forms.
  - Each UHID shows #, UHID and Status.
  - **Not entered**.
  - **Entered**: shows the patient, when they were registered on paper, and who entered them.
  - **Voided**: shows the reason.
- **Void** a UHID that was never used.
  - "A voided UHID can no longer be entered. Void only a number that was not given to a patient: a spoilt or lost label, or a kit withdrawn."
  - **Reason** is required.

**Rules and checks.**
- Patients registered on paper are entered later through **Register patient › Paper form**, using the kit's UHID (screen 2).
- After a downtime, void the UHIDs that were never used, so that nothing is left **Not entered**.

### 6. Downtime continuity
**Where:** Patient services › Patients › **Downtime continuity** · **Route:** `/patients/continuity` · **Used by:** Doctor, Nurse, Front office, Billing, Cashier and MRD officer, each seeing only their own sections (any of `patients.downtime_pack`, `patients.downtime`, `patients.back_entry`)

**Purpose.** "What the hospital prints and holds to keep working when HC360 cannot be reached, and how paper is entered afterwards".

**What it shows and what you can do, by section.**

**Pre-downtime pack** — Doctor, Nurse, MRD officer (`patients.downtime_pack`)
- The pack contains:
  - the census by ward, with diagnoses, allergies and isolation;
  - each in-patient's medication sheet, with the doses due in the next 24 hours;
  - pending lab and imaging orders;
  - the OT list;
  - the downtime numbers each counter holds.
- HC360 also makes a pack every night.
- **Print pack now** ("Making the pack…") and **Print again**. The pack is also shown on screen and kept, so the computer's offline copy picks it up (→ see 00-getting-around.md).

**Visit, bill and receipt numbers** — MRD officer (`patients.downtime`)
- Blocks of numbers held by each counter. Columns: Counter, Numbers, Entered, and State (**With the counter**, **All accounted for**, **Returned**).
- **Issue numbers** opens "Issue downtime numbers":
  - **Numbers for**: Visit numbers, OP bill numbers, IP bill numbers, Receipt numbers or Pharmacy sale numbers;
  - **Counter**: for example "OPD billing counter 1";
  - **How many**: about a day's work at that counter, at most 500;
  - then **Issue**.
- **Open a block** to see each number's status (Not entered / Entered / Voided) and to **Print sheet**.
- **Return block** opens "Return the block": "Every number not entered is voided as returned unused, and the return is recorded in the audit trail. Enter any paper still to come first." A note is optional.

**Back-entry windows** — staff who enter paper (`patients.back_entry`)
- For each kind of record: the window in force, the default and the most allowed. "Set by the administrator in Settings; lengthening one waits for a second administrator."
- Default windows:

  | Record | Default window |
  |---|---|
  | Registration | 90 days |
  | Visit, bill, receipt, pharmacy sale, admission time | 72 hours |
  | Bed transfer | 24 hours |
  | Consultant's ward visit | 48 hours |
  | Nursing notes and intake/output | 24 hours |

**Late back-entry**
- Approvals from the last 30 days: Records, Asked / approved, Used ("*n* of *m*"), and State ("Usable until *time*", or "Used or expired").
- **Ask for a late back-entry**: "Paper older than its window is entered only after someone else approves. Ask once for the batch, with the count from the back-entry tally."
  - Fields: Record, Earliest time on the papers, Latest time on the papers, How many records, Why late (up to 500 characters).
  - Then **Ask for approval**.

**Rules and checks.**
- Each counter uses its numbers in order, one for each paper, with the date and time written on it.
- HC360 refuses a number that is already entered, voided, or not issued for that kind of record.
- A late back-entry is approved by someone else who holds `patients.back_entry.approve` (MRD officer or the hospital administrator), never by the person who asked.
  - The approval lets that person enter up to that many records of that type, dated within the span, for 3 days.

### 7. Today's appointments
**Where:** Patient services › Appointments › **Today's appointments** · **Route:** `/scheduling` · **Used by:** Doctor, Nurse, Front office and CRM executive (`scheduling.appointments.read`). Changing bookings needs `scheduling.appointments.manage` (Nurse, Front office, CRM executive).

**Purpose.** The desk's live list of a day's appointments, from which bookings are checked in, confirmed, rescheduled, marked as no-show or cancelled.

**What it shows.**
- **Header**: "Appointments", the date, and "· updates live" for today. Buttons: **Calendar** and **Book appointment** (F2).
- **Filters**:
  - **Date**, with previous/next day (Alt+← / Alt+→) and **Today**;
  - **Department** and **Doctor**;
  - **Search** ("Name, UHID, mobile or appointment number"; press / to jump to it).
- **Status buttons with counts**: All, Booked, Confirmed, Checked in, With doctor, Completed, No-show, Cancelled. "*n* video" appears when there are video consultations.
- **Columns**:
  - Time. "Not arrived" shows in red when an open booking is more than 15 minutes past its time.
  - Patient: name, age/sex, UHID and partly hidden mobile.
  - Doctor: with department and room.
  - Visit: New visit or Follow-up, a **Video** badge, and how it was booked (At the desk, Phone call, Website, Patient portal, Kiosk, WhatsApp).
  - Fee: in ₹, with Not paid, Paid online or Pay at hospital.
  - Status.

**What you can do.**
- **Row button.** Each row has one main button: **Check in** for today's open bookings, or **Confirm** for future bookings not yet confirmed.
- **Row menu**: **Check in**, **Confirm**, **Reschedule**, **Mark as no-show**, **Print appointment slip**, **Cancel appointment**.
  - An action that is not allowed is greyed out, with the reason shown. For example: "Only today's appointments can be checked in. Reschedule it to today first."
- **Appointment panel** — click a row to open "Appointment *number*":
  - the status, department and room, and **Video consultation** where it applies; for a moved booking, a link to the new booking;
  - **Patient**: Name, UHID, Mobile;
  - **Booking**: Visit, Booked through, Booked, Confirmed, Reason, Notes, and Reminders ("24 h reminder *time*", "2 h reminder *time*", or "Not sent yet");
  - **Payment**: Consultation fee, Status, Paid;
  - **What happened**: Checked in, Completed, No-show recorded, Cancelled or Moved, Reason, Details, and Earlier times;
  - buttons: **Check in**, **Confirm**, **Reschedule**, **No-show**, **Cancel**, **Print slip**, **Patient profile**.

**Dialogs**
- **Check in *patient*** ("*time* with *doctor* · UHID …")
  - Fields:
    - Payment by: Self (cash / card / UPI), Insurance, Corporate, Government scheme, Staff, Charity;
    - Queue priority: Normal / Priority / Emergency;
    - Reason for visit (up to 500 characters);
    - **Issue a queue token** — on by default, and not offered for video consultations.
  - **Check in** then shows "Checked in": the token number, department · doctor, and the visit number.
    - For a video consultation the message is "Visit created for the video consultation. The doctor admits the patient from the waiting room."
    - If the patient was already checked in as a walk-in today, the appointment is linked to that visit.
  - Buttons: **Open patient**, **Print token slip**, **Done**.
- **Cancel this appointment?**
  - Fields:
    - **Reason**: Patient's request, Doctor unavailable, Hospital request, Duplicate booking, Payment not received, Other reason.
    - Details: optional, up to 300 characters. For Other reason it is required and reads "Describe the reason".
    - "Tell the patient by SMS/WhatsApp".
  - Result: "Appointment cancelled — The freed slot is offered to patients on the waitlist."
- **Reschedule**
  - Fields:
    - Doctor (from the same department);
    - Visit: In person / Video consultation;
    - the slot picker (as in screen 8);
    - "Reason for the change (optional)";
    - "Send the new time to the patient by SMS/WhatsApp".
  - **Move to *day*, *time*** then shows "Appointment moved", with the new appointment number and a print button.
- **Mark as no-show?** ("*patient* did not come for the *time* appointment with *doctor*. It will be recorded as a no-show.") — **Mark as no-show**.

**Rules and checks.**
- Only **Booked** or **Confirmed** bookings can be changed.
  - Check-in is allowed on the appointment day only.
  - A no-show can be recorded only after the appointment time.
  - **Confirm** applies only to **Booked**.
- Rescheduling makes a new booking at the new time and marks the old one **Rescheduled**, keeping its history. The freed slot is offered to the waitlist.
- Doctors can see and book appointments but cannot change bookings (they do not hold `scheduling.appointments.manage`).
- **Restricted patients.** For staff who may not open the patient's chart:
  - a restricted (VIP) patient appears by initials with "(restricted)" and the UHID;
  - the booking's reason and notes are left out;
  - the desk still books and manages these bookings.
- The list updates live when other desks, the patient portal or check-ins change a booking.

### 8. Book appointment
**Where:** Patient services › Appointments › **Book appointment**. Also opened by F2 on Appointments, a free slot on the Calendar, and **Book appointment** on the patient profile. · **Route:** `/scheduling/book` · **Used by:** Doctor, Nurse, Front office, CRM executive (`scheduling.appointments.book`)

**Purpose.** "Find the patient, choose the doctor and a free slot. Ctrl+Enter books."

**What you can do.**
1. **Patient**
   - Search with at least 3 characters of the UHID, mobile number or name.
   - **Register new patient** if they are not found.
   - "Already booked:" lists up to 3 of the patient's upcoming bookings.
2. **Doctor**
   - Choose the **Department**. Its doctors are listed with their free slots for the day ("No OPD on this day", "Fully booked on this day").
   - A video icon marks doctors who offer video consultations.
3. **Date and time**
   - Choose In person or **Video consultation**. Video is offered only for doctors who offer it, while video consultations are switched on.
   - Use the date strip (**Go to date**, earlier and later dates; "On leave" days are marked). Slots are grouped into morning, afternoon and evening.
   - HC360 jumps to the first day with a free slot. On a day with nothing free it says "The next day with a free slot is *day*", or "Try later dates, or add the patient to the waitlist."
   - Full slots stay visible. Leave and blocked time are explained ("*doctor* is on leave", "Not available").

**Summary panel**
- Shows the Patient, Doctor, When, and Visit (Video consultation, or In person · Room).
- **Visit type**: New visit / Follow-up.
- **Booked through**: At the desk, Phone call, WhatsApp, Website, Kiosk. This computer remembers the last choice.
- **Reason for visit (optional)** ("e.g. fever for 3 days").
- **Note for the desk (optional)**.
- **Send confirmation by SMS/WhatsApp**.
- **Book appointment** (Ctrl+Enter).

**"Appointment booked"**
- Shows the date and time in large type, to read out on the phone.
- For video consultations: "The video link is sent to the patient by SMS/WhatsApp."
- Buttons: **Check in now** (for today's booking), **Print slip**, **New booking**, **Done**.

**Rules and checks.**
- A full slot can be booked only by staff with `scheduling.appointments.manage` (Nurse, Front office, CRM executive): "This slot is full. Booking it adds one extra patient (overbooking)."
- A patient cannot hold two bookings at the same time, with any doctor at any branch. The refusal offers **Open that appointment**.
- The fee quoted is the doctor's new-visit or follow-up fee at the time of booking.
- Where slots come from:
  - the doctor's schedules (screen 11);
  - minus leave and blocked time;
  - minus time outside the doctor's duty in HR: approved leave, or a published roster with no OPD duty.
- Video consultations can be booked only while the video-consultation (telehealth) switch is on (→ see 02-op-doctors-desk.md, Video consultations).

### 9. Calendar
**Where:** Patient services › Appointments › **Calendar**, or **Calendar** on Appointments · **Route:** `/scheduling/calendar` · **Used by:** Doctor, Nurse, Front office, CRM executive (`scheduling.appointments.read`)

**Purpose.** Shows a day grid for each doctor, or one doctor's week. It shows booked blocks, free and full slots, leave and blocked time.

**What it shows.**
- "Appointment calendar", with **Day** / **Week** tabs. Week needs one doctor chosen.
- Previous / next (Alt+← / Alt+→), **Date**, **Today**, **Department** and **Doctor**.
- One column per doctor, or per day in week view. Each column shows:
  - seats booked out of capacity, or "No OPD";
  - leave or blocked time, with the reason;
  - bookings, coloured by status;
  - free and full slots.
- Legend: Booked, Confirmed, Checked in / with doctor, Completed, No-show, Free slot (click to book), Full slot.
- Empty states:
  - "Choose a department or a doctor".
  - "No OPD sessions — No doctor in this selection has sessions on these days. Set them up under Doctor schedules."

**What you can do.**
- Click a free slot to book it. This opens Book appointment with that slot chosen (staff who may book).
- Click a booking to open the appointment panel. It has the same actions as screen 7.

### 10. Waitlist
**Where:** Patient services › Appointments › **Waitlist** · **Route:** `/scheduling/waitlist` · **Used by:**
- seeing the list: Doctor, Nurse, Front office, CRM executive (`scheduling.appointments.read`);
- adding and booking: the same roles (`scheduling.appointments.book`);
- removing: Nurse, Front office, CRM executive (`scheduling.appointments.manage`).

**Purpose.** "Patients waiting for a slot. Offered slots are booked here as soon as the patient agrees."

**What it shows.**
- Filters: Department, Doctor, Status ("Waiting or offered" unless changed).
- Columns:
  - Patient and Doctor;
  - Wants: the dates and the preferred time of day;
  - Status: **Waiting**, **Slot offered** ("Slot: *time*"), **Booked**, **Cancelled** or **Expired**. "Dates have passed" is added when the requested dates are over;
  - Came by and Added.
- Empty: "No one is waiting — When a doctor's days are full, add the patient here and book them when a slot opens."

**What you can do.**
- **Add to waitlist** ("When a matching slot is freed, the patient is told by SMS/WhatsApp and the desk books it.")
  - Fields: Patient, Department, Doctor.
  - **From** (today or later) and **To**, at most 60 days apart.
  - Preferred time: Any time, Morning (before 12 pm), Afternoon (12–4 pm), Evening (after 4 pm).
  - Request came by.
  - Video consultation ("Only for doctors who offer video consultations").
  - Notes (up to 500 characters).
  - Result: "Added to the waitlist — *patient* will be offered the first matching slot that opens with *doctor*."
- **Book** (or click the row) opens "Book for *patient*":
  - the slot picker, starting from the offered slot;
  - Visit: New visit / Follow-up;
  - Reason for visit (optional);
  - **Book *day*, *time***, then the booking confirmation as in screen 8.
- **Remove** (×) asks "Remove from the waitlist?" and confirms with **Remove**.

**Rules and checks.**
- A freed slot is offered to the patient, never booked automatically.
- A patient waits only once for any one doctor.
- When a booking is cancelled or moved, its slot is offered to the first matching patient on the waitlist.

### 11. Doctor schedules
**Where:** Patient services › Appointments › **Doctor schedules** · **Route:** `/scheduling/schedules` · **Used by:** viewing — Doctor, Nurse, Front office, CRM executive; changing — Front office and the hospital administrator (`scheduling.schedules.manage`)

**Purpose.** "Weekly OPD sessions, leave, blocked time and extra sessions. Slots for booking come from here."

**What it shows.**
- Filters: Department, Doctor, **Show inactive sessions**.
- **Weekly sessions**: each doctor's sessions by weekday, with times, marked "Video too" or "Video only" where they apply.
  - Empty: "No sessions set up — Add each doctor's OPD sessions so patients can be booked."
- **Sessions changed or deleted with bookings to move**: Doctor, Session, What happened (**Deleted**, **Changed**, **Turned off**, **Withdrawn or cut**) and Bookings.
- **Leave, blocked time and extra sessions** for the next 90 days:
  - Doctor;
  - What: **Leave**, **Blocked time** or **Extra session**;
  - Dates;
  - Time: "Whole day" or the times;
  - Reason;
  - Applies at: This branch or All branches.

**What you can do.**
- **Add session** opens "Add OPD session".
  - **Department** and **Doctor**.
  - **Days**: several weekdays can be chosen at once.
  - **Starts** and **Ends**.
  - **Slot length**: 5, 10, 15, 20, 30, 45, 60, 90 or 120 minutes.
  - **Patients per slot**: 1–20. A running total is shown ("*n* slots from … · up to *n* patients per session").
  - **Consultation**: In person, In person and video, or Video only.
  - Room (for example "OPD 3").
  - **From**, and Until (optional).
  - **Session is active** ("Inactive sessions produce no slots; existing bookings stay.").
  - Notes.
  - The button reads **Add session** or **Add *n* sessions**.
- **Click a session** to edit it (**Save**) or remove it ("Remove this session?").
- **Add leave or block** opens "What is it?":
  - **Leave** — "The doctor is away. No appointments on these days."
  - **Blocked time** — "Time taken out of OPD, such as a surgery list or a meeting."
  - **Extra session** — "An additional OPD session, such as a camp or a Sunday clinic." It has its own department, slot length, patients per slot, room and consultation mode.
  - For all three: Doctor, From and To (at most one year apart), **Whole day** (turn it off for half-day leave, then give From time and To time), **Reason** (required) and **Applies at every branch**.
- **Affected appointments.** After a save that leaves bookings without a doctor, a list of the affected appointments opens: When, Patient, Status.
  - Staff who manage bookings move or cancel each one. "*n* still to handle" counts what is left.
  - **Handle later** or **Done**.
  - Staff who do not manage bookings see "Ask the front office to move these appointments."

**Rules and checks.**
- A doctor's sessions may never overlap, at any branch ("Overlaps another session").
- Nothing is moved to another doctor automatically.
- Patients whose bookings are affected are told by SMS and WhatsApp, with a link to choose another time.
  - After a change to a weekly session, they are told ten minutes later. A replacement session added in the meantime saves them the message.
- Approved leave in HR, and days a published roster gives the doctor no OPD duty, also produce no slots.

### 12. Front office overview
**Where:** Patient services › Front office › **Overview** · **Route:** `/front-office` · **Used by:** Front office (`frontoffice.dashboard`)

**Purpose.** "Registrations, check-ins and queues for today. Updates as it happens."

**What it shows.**
- Figures:
  - New registrations (today);
  - OP visits (completed · open);
  - Waiting now ("Tokens not yet called");
  - Average wait ("Token issue to call, today");
  - Open enquiries;
  - Visitors inside (the active passes; a repair person counts until what was done is recorded, even past the pass's time).
- **Department queues** ("Waiting patients and the token being served"): for each department, "Now: *token*" or "Not started", the number waiting, and a bar showing how many have been served.
- **Visits by type**, for today.

**What you can do.**
- **Register patient**.
- **Open queue**.

### 13. Today's visits
**Where:** Patient services › Front office › **Today's visits** · **Route:** `/front-office/visits` · **Used by:** everyone with `visits.read` (Doctor, Nurse, Front office, Billing, Cashier and other clinical and desk roles)

**Purpose.** Lists every check-in of the day ("Today's check-ins, live"), or of an earlier period.

**What it shows.**
- Filters:
  - Search ("Name, UHID or visit number");
  - From and To dates, up to today;
  - Department;
  - Type: out-patient, emergency, day care, telehealth, health check-up, in-patient;
  - Status: Open, In progress, Completed, Cancelled.
- Columns:
  - Token, time: the token, with the time of the visit under it;
  - Patient, with an **MLC** badge for medico-legal cases;
  - UHID and Department;
  - Doctor ("Any" when no doctor was chosen);
  - Type and Payer;
  - Status. While a visit is open this shows its token's status.
- Empty: "No visits match — Patients appear here as soon as they are checked in."

**What you can do.**
- Click a visit to open the patient's **Visits** tab.
- Use the row menu, **Close visit** / **Cancel visit** (`visits.manage`). It works as on the patient profile (screen 3).

### 14. Patients in hospital
**Where:** Patient services › Front office › **Patients in hospital** · **Route:** `/front-office/in-hospital` · **Used by:** `visits.read` roles

**Purpose.** "Today's open out-patient visits, casualty and the patients in a bed, with where each is in their journey".

**What it shows.**
- **Show**: Everyone / Out-patients / Casualty (ER) / In-patients.
- **Department**, and **Ward** for staff who may read the ward list.
- Columns:
  - Patient;
  - Visit or stay;
  - Arrived;
  - Where they are: the journey's stages;
  - In this stage: how long they have been at that stage.
- Every stage comes from the records: the token, triage, the doctor's note, the lab, the pharmacy, the bill and the ward. Nobody sets a stage by hand.
- The list refreshes every minute, and whenever a visit or casualty case changes.
- Empty: "Nobody in the hospital matches — Patients appear here as soon as they are checked in, arrive in casualty or are admitted."

**Rules and checks.**
- Restricted patients appear by their initials only.
- Viewing the list is not audited. Opening a patient is audited.

### 15. Patient queue
**Where:** Patient services › Front office › **Queue**, or the Home shortcut **Patient queue** · **Route:** `/front-office/queue` · **Used by:** viewing — `visits.read` roles; calling — Doctor, Nurse, Front office (`queue.manage`)

**Purpose.** Calls patients in order. "Press F2 to call the next patient. The waiting-area screen updates automatically."

**What it shows.**
- Settings, remembered on this computer:
  - **Department** (required: "Choose your department");
  - **Doctor**;
  - **Room / counter** (for example "Room 3"). The display board announces it.
- **Show finished**.
- **Now serving**: the token in large type, with the patient's name, age/sex, UHID, status and reason for the visit.
- **Waiting (*n*)**:
  - Columns: Token, Patient (with a **Priority** or **Emergency** badge), Checked in, Waiting, Reason.
  - Priority patients come first.
  - Empty: "The queue is empty — Checked-in patients appear here in order, with priority patients first."

**What you can do.**
- **Call next patient (*n* waiting)** (F2). If nobody is waiting: "No one is waiting".
- On a called token:
  - **Start consultation**;
  - **Recall** ("Announce this token again");
  - **Not present**, which skips the token.
- On a token in service: **Finish**.
- **Open patient**.
- In the list:
  - **Call** a particular token out of turn;
  - **Put back** a skipped or no-show token into the queue.

### 16. Queue display board (waiting-area screen)
**Where:** Patient services › Front office › **Queue display board** · **Route:** `/display/queue`. It opens full-screen, outside the menu frame. · **Used by:** Front office (`queue.display`), on the computer that drives the waiting-area TV

**Purpose.** Shows big token numbers on the waiting-area TV and announces each call.

**What it shows.**
- Setup screen: "Queue display setup — Choose the departments this screen shows. The choice is kept in the link, so you can bookmark it or set it as the kiosk start page." Tick the departments, then **Start display**.
- The board, one card per department:
  - up to four tokens being served, each with its room and the patient's first name and surname initial. Restricted patients are shown by initials only;
  - "Please wait. Your token will be called soon." when nobody has been called;
  - "Next:" followed by up to six waiting tokens.

**What you can do.**
- Turn the voice on or off. After a chime it says "Token *n*, please go to *room*".
- **Full screen**.

**Rules and checks.**
- The board needs a signed-in session. Without one it goes to the sign-in page.
- It updates live as tokens are called.

### 17. ABHA scan and share
**Where:** Patient services › Front office › **ABHA scan and share** · **Route:** `/front-office/abha-shares` · **Used by:** Nurse, Front office, Billing, Insurance desk (`patients.register`) — only when ABDM is switched on

**Purpose.** "Patients who scanned the hospital's QR code with their ABHA app today, by token number."

**What it shows.**
- Columns:
  - Token: the four digits the patient's app shows, with the counter under them;
  - Name: with age/sex and partly hidden mobile;
  - ABHA: the address and masked number;
  - Record: for a patient already known, "Matched by ABHA address / ABHA number / mobile";
  - Status: **Waiting**, **Registered** or **Dismissed**, with when it was shared under it.
- With ABDM switched off, the screen only says that the feature is off.

**What you can do.**
- **A known patient:** **Open record**, then **Done**.
- **A new patient:** **Register**, for staff who see contact details. This opens Register patient filled in from the ABHA: name, date of birth (or age), sex, mobile, ABHA number and address, and address. Check it with the patient before saving.
- **Take off queue** asks "Take this share off the queue? … If they scan again they get a new token." Confirm with **Take off**.

### 18. Enquiries
**Where:** Patient services › Front office › **Enquiries** · **Route:** `/front-office/enquiries` · **Used by:** Front office, CRM executive (`frontoffice.enquiries`)

**Purpose.** "Walk-in, phone and WhatsApp questions, with the answer given".

**What it shows.**
- Tabs: **Open**, **In progress**, **Resolved**, **Converted**, **All**.
- Search: "Name or phone".
- Columns: Received, Name, Phone, About, Via, Details, Status.

**What you can do.**
- **New enquiry**, or click a row to open one. Fields:
  - **Name** (required);
  - Phone;
  - **About**: General, Appointment, Doctor availability, Billing, Insurance, Health package, Admission, Complaint, Other;
  - **Received via**: Walk-in, Phone, WhatsApp, Email, Website;
  - **What did they ask?** (required, up to 2,000 characters);
  - **Answer given / action taken** (up to 2,000 characters);
  - **Status**.
- **Save** ("Enquiry recorded" / "Enquiry updated").
- **Register as patient** (`patients.register`) opens Register patient with the name and phone filled in.

**Rules and checks.**
- The status is set by hand. Registering a patient from an enquiry does not change the enquiry, so set **Converted** yourself and save.

### 19. Visitor passes
**Where:** Patient services › Front office › **Visitor passes** · **Route:** `/front-office/visitors` · **Used by:** Nurse, Front office (`frontoffice.visitors`)

**Purpose.** "Who is let in: patients' visitors, people who come to meet the management, and repair work." Passes expire on their own.

**What it shows.**
- Search ("Pass number, visitor or an attendant's Aadhaar"), **Kind** (Patients' visitors, Management visitors, Repair work) and **Active passes only**. A search also finds a management or repair visit by the company, by whom they came to meet, and by the purpose or the repair.
- With **Active passes only** off: **Came in from** and **Came in until**, to look back over days.
- Columns: Pass; Visitor, with the kind (Visitor, Attendant, Management visitor or Repair work) and the company under the name; Visiting, place (the patient and ward / bed; whom a management visitor came to meet and why; or what needs repair, where, and what was done); Valid until; Status.
- Repair work stays on the active list, as **Expired**, after its pass runs out, until what was done is recorded.
- Status is one of **Active**, **Checked out**, **Expired** or **Revoked**.

**What you can do.**
- **Issue pass** opens "Issue visitor pass". Fields:
  - Patient being visited ("Optional for general visitors");
  - **Visitor name** (required);
  - Phone;
  - Relation to patient;
  - Ward / bed;
  - ID proof: Aadhaar, Driving licence, Voter ID, PAN card, Passport, Employee ID, Other, or none;
  - ID number ("Only the last 4 characters are kept"). For an attendant who shows Aadhaar the full number is kept, encrypted, with the tick **The person agreed**;
  - Purpose;
  - **Valid for**: 2, 4, 8 or 12 hours, or 1, 2, 3 or 7 days. The default is 4 hours, or 24 hours for an attendant;
  - "Attendant (stays with the in-patient)".
- **Management or repair visit** opens "Record a management or repair visit". Fields:
  - They came for: **Meeting the management** or **Repair work**. For someone who meets the management about repair work, choose Repair work and enter whom they met;
  - **Visitor name** (required);
  - Company or organisation;
  - Phone;
  - **Came to meet** (required for the management), or Called or met by (repair work);
  - **Purpose**, or **What needs repair** (required);
  - Place, or **Place of work** (required for repair work);
  - ID proof: Driving licence, Voter ID, PAN card, Company ID, Other, or none, and its number ("Only the last 4 characters are kept");
  - **Valid for**: as for a pass. The default is 4 hours, or 8 hours for repair work.
  - **Save and print** gives the visit a pass number and prints a slip headed "MANAGEMENT VISITOR" or "REPAIR WORK".
- **Issue and print** prints the pass on an 80 mm slip. The slip shows "VISITOR PASS" or "ATTENDANT PASS", the patient visited, the ward / bed and the time it is valid until.
- On each pass:
  - **Show in full** (`aadhaar.open`, the hospital administrator), for an attendant's Aadhaar number: say why; it is recorded with your name;
  - print it again;
  - **Check out**;
  - **Work done**, for repair work, in place of Check out. Enter **What was done** and whether the work is finished, or someone has to come again. **Save and check out** records when they left;
  - **Visit details**, for a management or repair visit: everything recorded, with the times in and out and who recorded it;
  - **Revoke**. This asks "Revoke this pass? *visitor* will no longer be allowed into the ward with pass *number*."

**Rules and checks.**
- Repairs to equipment are also followed as breakdown tickets under Equipment and assets, which are for the equipment and not for who came.

### 20. Today's check-ups
**Where:** Patient services › Health check-ups › **Today's check-ups** · **Route:** `/health-checkups` · **Used by:** Front office runs the desk (`healthcheck.manage`); Doctor, Nurse and MRD officer can view it (`clinical.emr.read`)

**Purpose.** The check-up desk's day: who is expected, who is on the floor and where they go next.

**What it shows.**
- "Today's bookings, live", or another date using previous and next day.
- Counts by status.
- Filters: Search ("Name, UHID or booking number") and Status.
- Columns:
  - Patient;
  - Package, booking: the package, with the booking number under it;
  - Stations (a progress bar), with the time checked in under it;
  - Next station;
  - Status: **Booked**, **Checked in**, **In progress**, **Completed**, **Cancelled** or **Did not come**.

**What you can do.**
- **Book check-up**.
- Click a booking to open it (screen 22).

### 21. Book health check-up
**Where:** Health check-ups › **Book check-up** · **Route:** `/health-checkups/book` · **Used by:** Front office (`healthcheck.manage`)

**Purpose.** Books a package for a registered patient on a date. "The day's stations and the tests are planned from the package; tests are covered by the package price."

**What you can do.**
1. **Patient**: search for them. "Register new patients first under Patients › Register patient."
2. **Package**: choose one. Each package shows:
   - its name and price;
   - its code and who it is for (Everyone / Men / Women, and ages);
   - the number of tests and consultations;
   - "no billing item yet" when it cannot be billed.
3. **Date and notes**:
   - **Check-up date**: from today up to six months ahead.
   - "The patient is here now: check in after booking (adds the package fee to the bill)".
   - Notes, for example "fasting since 10 pm, wheelchair needed".
4. **Summary**: HC360 checks whether the package suits the patient.
   - "Not suitable for this patient", with the reason.
   - "Not included for this patient (age or sex)", listing the tests that will be left out.
5. **Book check-up**, or **Book and check in**. The result reads "Booked *number*", or "Checked in; the package fee is on the bill."

### 22. Check-up booking
**Where:** opened from Today's check-ups or from a corporate batch · **Route:** `/health-checkups/bookings/$bookingId` · **Used by:** Front office (desk actions), Doctor and Nurse (stations), Doctor (the summary)

**Purpose.** One booking: check-in, the station checklist, the doctor's summary, completion and the full report.

**What it shows.**
- The package name, then the booking number, date, company (for a corporate booking), check-in time and status.
- **Stations**, in order:
  - the next one ("Next: *department* — *test*") and a progress bar;
  - each closed station with its note, or "Not done: *reason*".
- **Doctor's review**: Consolidated summary and Recommendations ("Not written yet" until then).

**What you can do.**
- **Check in** (Booked only) opens "Check in for the health check-up".
  - **Link to today's visit** is optional: "The bill follows the visit's payer (self, insurance or corporate)." It is offered only at the desk of the facility that booked the check-up.
  - Checking in puts the package fee on the patient's bill. A corporate batch's check-up is billed to the company instead.
  - The fee is billed at the facility that booked the check-up, where its tests are done, whichever facility's desk checks the patient in.
  - Then "Send the patient to the first station."
- **Close each station** (Front office, Doctor, Nurse):
  - **Done**, with an optional note for the doctor;
  - **Not done**, with a required reason ("The reason appears on the report.").
    - The station's tests not done yet are cancelled with that reason: they leave the department's worklist, the patient's orders and the report's list of investigations. The package charge stays.
- **Write the doctor's review** (Doctor — `clinical.emr.write`).
  - **Consolidated summary** (required) and **Recommendations**.
  - A draft is kept on the computer (**Restore it**), and "Last saved *time*" is shown.
- **Complete check-up** (Front office or Doctor).
  - It works only when the patient is checked in, every station is closed and the summary is written. The button's tip lists what is still missing.
  - "The report becomes final and the patient can be handed the consolidated report."
- **Print draft report** / **Print full report**, or download it as a PDF ("The doctor's summary and recommendations with all released results").
- **Results and orders** (Doctor, Nurse, MRD officer) opens the patient's chart on its orders tab (→ see 02-op-doctors-desk.md and 06-diagnostics.md).
- **Did not come** (Booked only).
- **Cancel** (open bookings; a reason is required): "The booked tests are cancelled. Book again if the patient comes on another day." The remaining tests and the package charge are cancelled.

**Rules and checks.**
- **Package fee already on a finalised bill.** Cancelling, or marking "did not come", is refused until billing cancels that bill or issues a credit note.
- **A booking made at another facility.** Cancelled, or marked "did not come", from this desk, its tests are cancelled in the laboratory, radiology and cardiology of the facility that booked it; a station marked **Not done** from this desk cancels that station's tests there. A test whose results that laboratory has begun to verify stays, and its pathologists are told to review it.
- **Billing refusals at check-in** are explained on screen, for example:
  - the package has no billing item;
  - the UHID was merged: "Book and check in the checkup on the surviving patient record."
- **Checking in a booking made at another facility.** **Link to today's visit** is not offered: "This check-up was booked at *booking facility*, so its fee is billed there, to the patient: a visit of this facility cannot be linked to it. To bill it to an insurer or a company, check the patient in at *booking facility*, on a visit there." A visit chosen before the session moved to another facility (from another window of the app) is dropped the same way. The server refuses such a visit all the same: "Visit *number* is at *this facility*, and this check-up is billed at *booking facility*, where it was booked. Check in without linking a visit: the package is billed at *booking facility*." Checked in without a visit, the package fee goes on the bill of the facility that booked the check-up.

### 23. Health packages
**Where:** Health check-ups › **Packages** · **Route:** `/health-checkups/packages` · **Used by:** Front office (`healthcheck.manage`), to read; the hospital administrator (`healthcheck.packages.manage`), to edit

**Purpose.** "Each package is also a billable service: the patient pays the package price once, the tests are not charged separately."

**What it shows.**
- Search, and **Show packages no longer offered**.
- Columns:
  - Package;
  - For;
  - Includes ("*n* items");
  - Price;
  - Billing: whether it is registered as a billable service;
  - Status: **Offered** or **Not offered**.

**What you can do.**
- Click a package to read what it holds and costs.
- With permission to edit packages (`healthcheck.packages.manage`): **New package**, or click a package to edit it (screen 24).

### 24. Health package editor
**Where:** Packages › **New package**, or a package from the list · **Route:** `/health-checkups/packages/$packageId` · **Used by:** the hospital administrator (`healthcheck.packages.manage`); the front office (`healthcheck.manage`) reads it

**Purpose.** Sets a package's code, price, who it is for, and the tests and consultations it includes. Whoever books check-ups but may not edit packages sees the same details with nothing to change: "You can read this package but not change it."

**What you can do.**
- Enter the package details:
  - **Code**, which looks like HC-EXEC;
  - **Name**;
  - **Price (₹, incl. GST if any)**;
  - **For**: Everyone, Men or Women;
  - minimum and maximum age (years);
  - Description for patients;
  - **Offered for booking**.
- Add the **tests and consultations**:
  - **Add a test**: laboratory, radiology, cardiology, procedure, physiotherapy or dietary items;
  - **Or a consultation in** a department.
  - Each line can be limited to one sex ("Only for") and a minimum age ("From age"), for example a PSA test for men over 50. Remove a line with ×.
- **Save package (Ctrl+S)**. A package needs at least one test or consultation.

**Rules and checks.**
- Saving also registers the package as a billable service.
- A new price, or offering a package for booking again, waits for someone who may approve prices: the Accountant or the hospital administrator by default.
  - Fill in "Reason for a new price, for the approver".
  - Until it is approved, the current price stays in force.

### 25. Corporate batches
**Where:** Health check-ups › **Corporate batches** · **Route:** `/health-checkups/corporate` · **Used by:** Front office (`healthcheck.manage`)

**Purpose.** "Book one package for a company's employees on one day. Each employee checks in on their own, and the company is billed for each check-up."

**What it shows.**
- Search ("Company or batch number").
- Columns: Company, Date, Package, Booked, Not booked, Contact, Created.

**What you can do.**
- **New batch**. Fields:
  - **Company**, chosen from the corporate payers. If it is missing: "No company yet: add it as a corporate payer under Insurance → Payers first.";
  - Purchase order / agreement;
  - Contact person and Contact phone;
  - **Package**;
  - **Check-up date**: from today up to one year ahead;
  - **Add employee**: up to 500. Employees must already be registered patients;
  - Notes.
- The total is shown ("₹*amount*, billed to *company* …"). **Book *n* employees** then shows "Batch *number* booked".
- Any employees not booked are listed with the reason, for example their age or sex does not suit the package.
- **Open batch**.

### 26. Corporate batch
**Where:** Corporate batches › **Open batch**, or a row in the list · **Route:** `/health-checkups/corporate/$batchId` · **Used by:** Front office

**Purpose.** Tracks one company's check-up day: who is booked and how far each employee has got.

**What it shows.**
- The company, batch number, date and package.
- Booked, Not booked (ineligible), Contact, Reference and Created.
- **Employees**: Employee, Stations progress, Booking, Status.

**What you can do.**
- Click an employee to open their check-up booking (screen 22).

## Dashboard tiles and shortcuts

**Home shortcuts**

| Shortcut | What it says | Seen by (default roles) |
|---|---|---|
| **Register patient** | New UHID with duplicate check | Nurse, Front office, Billing, Insurance desk |
| **Find patient** | By UHID, mobile or name | nearly every clinical and desk role |
| **Book appointment** | Find a free slot with a doctor | Doctor, Nurse, Front office, CRM executive |
| **Patient queue** | Call the next token | Doctor, Nurse, Front office |
| **Book health check-up** | Package, date and the day's itinerary | Front office |

**Home tiles**
- **Front-office figures** (Front office; full width): the six figures from screen 12.
- **Department queues** (Front office): the token being served and the number waiting in each department.
- **Appointments today** (Doctor, Nurse, Front office, CRM executive; full width).
  - Shows Appointments today, Yet to arrive, Checked in, Completed and No-shows. Each opens Today's appointments, filtered.
  - A doctor also sees "Your OPD today: *n* booked of *n* · *n* checked in · *n* seen · *n* free slots".
- **Doctors' OPD today** (same roles): booked patients against available seats, for each doctor with OPD today.
- **Today's health check-ups** (Front office): Expected, In progress, Completed and Did not come, plus who is on the check-up floor and how far they have got.
