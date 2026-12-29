# In-patient (IP) — admission to discharge

This part follows an in-patient stay from the admission desk to the cleaned, empty bed. It covers the census, the bed board, admitting a patient, the admission record, transfers, housekeeping and ward setup, and the nursing station. In the nursing station, nurses and doctors chart medicines, observations, notes, handovers, care plans, fluids, risk scores and restraint. It also covers the discharge summary and the in-patient side of billing (IP accounts and advances), the ward pharmacy, dietary and antibiotic approvals. The users are the front office and admission desk, ward nurses and nurses in charge, doctors, housekeeping, the IP billing desk and cashiers, the insurance desk, IP pharmacists, dietitians and kitchen staff, and the antibiotic stewardship team. A link, button or tile you lack the permission for is not shown. The hospital administrator holds every permission named here.

## How the work flows

1. **Decide to admit.** A doctor advises admission in the OPD or in casualty (→ see 02-op-doctors-desk.md and 05-emergency-and-specialty-care.md). HC360 keeps no separate admission request. The front office, a nurse or a doctor opens **Admit patient** directly, from the menu, the bed board, the census or **Admissions**. A patient who is not yet registered is registered first (→ see 01-op-front-desk.md, Register patient).
2. **Allocate a bed and admit.** On **Admit patient**, enter:
   - the patient;
   - the admission type and where the patient came from, linked to the OP or ER visit;
   - the doctors;
   - a vacant bed that passes the ward rules;
   - the payer and the policy number;
   - the attendant.

   HC360 then:
   - gives the admission (IP) number and an IP visit number;
   - prints the A5 admission slip and the wristband;
   - texts the patient the ward, the bed and the doctor;
   - opens the patient's IP account in Billing.
3. **Collect the advance and confirm the payer.** The cashier collects the advance on **Collect IP advance**, or with **Collect advance** on the IP account. The **Deposit note** on Admit patient is only a note. The insurance desk raises the cashless pre-authorisation in Insurance (→ see 07-pharmacy-stores-and-finance.md). The pre-authorisation then shows on the IP account's **Payer and insurance** tab. That tab also makes the provisional bill, which goes to the insurer for an enhancement or the final authorisation. Admit patient has no pre-authorisation step.
4. **Ward care.**
   - **Medicines.** On the **Nursing station**, signed e-prescriptions appear on the medication chart by themselves. Ward orders, including the doctor's verbal and telephone orders, are added there, and the doctor countersigns them (**Orders to countersign**). Doses are recorded on the MAR during the **Medication round**.
   - **Observations.** Observations are scored with NEWS2, PEWS or MEWS. A worrying score escalates to a doctor.
   - **Other charting.** Notes, SBAR handovers, care plans, intake and output, risk scores, falls and pressure injuries, restraint and blood transfusions are also charted on the Nursing station.
   - **Doctors.** Doctors see their patients on the ward round in the EMR worklist (→ see 02-op-doctors-desk.md) and record consultant visits, which are charged.
   - **Ward supplies.**
     - Medicines come from the IP pharmacy through **Ward indents** and are charged to the IP account.
     - Diets are ordered on **Diet orders** and served through **Meal plans** and **Kitchen production**.
     - Restricted antibiotics wait for **Antibiotic approvals**.
   - **Charging.** Bed and nursing days are charged at the midnight census.
5. **Transfers.** Use **Transfer** on the admission record.
   - A move within the same ward happens at once.
   - A move to another ward becomes a **Transfer request**, and the receiving ward accepts it.
   - An urgent step-up or step-down to or from critical care moves the patient at once, and the receiving ward accepts within the hour.
6. **Discharge.**
   1. The doctor writes and signs the **Discharge summary**.
   2. **Start discharge** tells billing and charges every bed and nursing day so far.
   3. Billing prepares the final bill, settles the advance and clears the stay on the IP account's **Discharge billing** tab. Instead of clearing it, the billing manager can approve a discharge with dues.
   4. **Complete discharge** checks the holds and ends the stay. It sends the discharge SMS and sends the bed for cleaning.
   5. Housekeeping marks the bed clean on **Housekeeping**, and the bed becomes vacant again.
7. **Other ways a stay ends.**
   - **Referred to another hospital** works like a normal discharge: the stay ends as Discharged, with Referred recorded as the discharge type.
   - **LAMA** and **DAMA** need the discharge started first. They record who signed the form, the doctor who explained the risks, and a witness.
   - **Absconded** waits for the nurse in charge. For an MLC stay, the police must be told.
   - **Death** needs a death certificate that a second doctor has confirmed. A medico-legal death whose certificate waits for the post-mortem needs a second doctor's approval.
   - **Cancel admission** is for an admission made in error, or a patient who never arrived.
   - Absconded and Death skip billing clearance, and the dues are recorded on the stay.

**Status lifecycles**

- **Admission:**
  - Main path: In hospital → Discharge in progress → Discharged.
  - Discharge in progress → Left against advice (LAMA) or Discharged against advice (DAMA).
  - In hospital or Discharge in progress → Absconded or Expired. Either can wait for approval.
  - Discharge in progress → In hospital (**Revoke discharge**).
  - In hospital → Cancelled.
- **Bed:**
  - Main path: Vacant → (Reserved →) Occupied → Cleaning → Vacant.
  - Out of service: Blocked, and Maintenance. A bed leaves Maintenance through Cleaning.
- **Transfer request:**
  - Waiting for the receiving ward → Accepted, moved; or Declined; or Cancelled; or Closed: the stay ended.
  - An urgent move: Moved (urgent), acceptance due → Accepted, moved. It is flagged **Acceptance overdue** after the hour.
- **IP account (Billing):**
  - In hospital → Discharge in progress → Discharged, dues open → Settled.
  - Admission cancelled.
- **Medication order:**
  - Active → Stopped or Completed.
  - A verbal or telephone order is **Awaiting countersignature** until the doctor countersigns it.
  - A nurse's stop is **Stop pending: doses held** until the doctor confirms or declines it.
- **Restricted antibiotic:**
  - Waiting for approval (→ Approval overdue) → Approved → Review due → Reviewed: *decision*.
  - Or Not approved.
  - Or Withdrawn, when its order ends before the team decides.
- **Ward indent:** Pending → Partially issued → Issued, or Cancelled.
- **Diet order:** Active → Stopped or Completed.
- **Meal:** To deliver → Delivered (→ Returned) or Not taken. A meal can also be Cancelled.

## Screens

### 1. In-patient census
**Where:** In-patient › In-patients › Census · **Route:** `/inpatient` · **Used by:** doctors, nurses, front office, billing, cashiers, insurance desk, MRD officers, dietitians (`inpatient.admissions.read`)

**Purpose.** Shows the figures for the whole hospital or one ward over a period: occupancy, admissions, discharges, length of stay and bed turnaround. It also lists the discharges waiting for billing.

**What it shows.**
- **Subtitle:** "*from* to *to* · figures by IST calendar day".
- **Filters:**
  - Period presets: Today, **Last 7 days** (the default), Last 30 days, This month.
  - **From** and **To**.
  - **Ward**: Whole hospital, or one ward.
- **Cards:**
  - **Occupied now**: "x of y beds in service".
  - **Vacant now**: "n being cleaned · n reserved".
  - **Admissions**.
  - **Discharges**: "Including n deaths", or "No deaths".
  - **Pending discharges**: "Waiting for billing clearance".
  - **Average stay**: in days, of the patients discharged.
  - **Bed occupancy rate**: with the in-patient days from the midnight census.
  - **Bed turnaround**: whole hospital only. "Discharge to clean bed", with the number of beds cleaned.
- **Daily movement:** a chart of admissions and discharges per day, with an "In bed at midnight" line.
- **Pending discharges:** a list, oldest first ("Ask billing to clear the ones waiting longest.").
  - Columns: Patient (with ward · bed), Expected, Waiting. Waiting turns red at 3 hours or more.
  - When the list is empty: "No discharges in progress".
- **By ward:** a table, whole hospital only.
  - Columns: Ward and type, Occupied now (occupied / in service, with %), Admissions, Discharges, Transfers in / out, IP days, Avg stay, Occupancy rate.

**What you can do.**
- **Open beds from a card:**
  - Click **Occupied now** or **Vacant now** to open the bed board filtered to those beds (with `inpatient.bedboard.read`).
  - Click **Pending discharges** to scroll to the list.
  - Click **Bed turnaround** to open Housekeeping. This works for users with housekeeping or bed-management rights.
- **Open a row:**
  - Click a pending discharge to open its admission record.
  - Click a ward row to narrow the census to that ward.
- **Bed board** opens the bed board. It needs `inpatient.bedboard.read`.
- **Admit patient** opens Admit patient. It needs `inpatient.admissions.admit`.
- **Downtime pack (all wards)** prints an A4 "Downtime ward sheet" for every ward, under the hospital letterhead. It needs `nursing.chart`. The sheet holds:
  - the ward census;
  - for each patient: bed, name, UHID, age/sex, IP number, day of stay, consultant and MLC;
  - diagnosis and allergies. A missing allergy record prints as "ALLERGIES NOT RECORDED — ask before giving any medicine".
  - isolation;
  - the latest early warning score, marked URGENT REVIEW or EMERGENCY RESPONSE;
  - a medicines table:
    - flags CD, High alert and "Held: awaiting doctor";
    - the doses due in the next 8 hours;
    - a "Given by / time" column to sign on paper.
  - pending tasks and the care plan.

  The footer says: "Keep with the paper MAR; enter what is done here when HC360 is back."

**Rules and checks.**
- **Date range:**
  - **To** cannot be later than today.
  - The range is at most 93 days. A longer range is cut to the 93 days that end on **To**.
  - If From is after To, the two dates are swapped.
- **Counting:** occupancy counts only beds in service. Blocked beds and beds under maintenance are left out.
- **Ward types:** General ward, Semi-private, Private room, Deluxe room, ICU, NICU (newborn), PICU (children), HDU, Maternity, Isolation, Day care, Emergency.
- **Updates:** the figures update by themselves as patients are admitted, moved and discharged.

### 2. Bed board
**Where:** In-patient › In-patients › Bed board · **Route:** `/inpatient/beds` · **Used by:**
- viewing: doctors, nurses, billing, cashiers, insurance desk, MRD officers and dietitians (`inpatient.bedboard.read`). The front office admits patients without it: Admit patient lists the vacant beds itself. A hospital that wants an IP coordinator, not reception, to watch the board gives that role `inpatient.bedboard.read`; give it `inpatient.admissions.read` too, for the ward list and a bed's history;
- bed status changes: nurses and front office (`beds.manage`);
- cleaning: nurses (`beds.housekeeping`).

**Purpose.** Shows a live picture of every bed, ward by ward. From here you admit a patient to a bed, and reserve, block, repair or send beds for cleaning.

**What it shows.**
- **Subtitle:** "Live · n occupied, n vacant of n beds · updated HH:MM". The board refreshes by itself every 60 seconds, and also has a Refresh button.
- **Filters:**
  - **Ward**.
  - **Find**: "Bed, room, patient name, UHID or IP number".
  - A state legend with counts. Click a state in it to filter.
- **Each ward section** shows:
  - type · Floor · Nurse station;
  - "n vacant · occupied/in service occupied (%)", with a bar. The bar turns amber at 70–90% and red at 90% or more.
- **Each bed tile** shows:
  - the bed label, a state chip and the room;
  - for an occupied bed: the patient's name, age/sex · Day n · consultant, and the latest early warning score (for example NEWS2 6).
  - for any other bed, a line such as:
    - "Ready for a patient";
    - "Held until …";
    - "Waiting n" (cleaning);
    - the reason for a block or repair.
  - equipment chips: O₂, Ventilator, Monitor;
  - up to 3 alert badges, then "+n".
- **Bed states:**

  | State | Meaning |
  |---|---|
  | **Vacant** | "Clean and ready for a patient". |
  | **Occupied** | A patient is in the bed. |
  | **Reserved** | "Held for an expected patient". |
  | **Cleaning** | "Waiting for or under terminal cleaning". |
  | **Blocked** | Out of service. |
  | **Maintenance** | "Under repair; goes to cleaning afterwards". Out of service. |

- **Alerts on a tile:**
  - **Records:** MLC; Restricted.
  - **Risk scores:**
    - Fall risk: Morse 45 or more.
    - Pressure risk: Braden 12 or less; turn the patient two-hourly.
    - Severe pain: 7 or more.
  - **Medicines:** Medicine overdue.
  - **Discharge:** Discharging; Discharge due (expected date today or earlier).
  - **Bed:** Reservation lapsed; Cleaning delayed (over 60 minutes).
  - **Early warning, NEWS2:** urgent at 5–6, or a 3 in one parameter; emergency at 7 or more.
  - **Early warning, PEWS:** urgent at 5–12, or a 4 in one parameter; emergency at 13 or more.
  - **Early warning, MEWS:** urgent at 2–7; emergency at 8 or more.
  - **Ward:** Escalated; Transfer asked.
- **Bed drawer** (click a bed). It shows:
  - Since, Reason, Held until, Equipment ("Standard bed" when there is none) and Cleaning;
  - the bed's alerts;
  - for an occupant: UHID, Age / sex, Admission, Admitted · day, Consultant, Expected discharge and Payment by;
  - buttons **Open admission**, **Nursing chart** and **Patient profile**;
  - "Recent patients in this bed" (the last 10).
- **Empty states:**
  - "No wards set up yet", with **Set up wards and beds**.
  - "No bed matches", with **Clear filters**.

**What you can do.**
- **Housekeeping (n)** opens the cleaning queue. It is shown to housekeeping and bed-management users.
- **Admit patient** opens Admit patient with no bed chosen.
- **Admit a patient here** opens Admit patient with this bed filled in. It works on a Vacant or Reserved bed and needs `inpatient.admissions.admit`.
- **Start cleaning** and **Mark as cleaned** work on a Cleaning bed and need `beds.housekeeping`. When you mark a bed cleaned:
  - you can add a note;
  - the dialog says: "The bed becomes vacant and appears on the admission desk immediately."
- **Send for cleaning** puts a Vacant or Blocked bed in the cleaning queue. You can add a note. The dialog says: "Housekeeping sees it in the cleaning queue." Housekeeping users have only this action; `beds.manage` users have it too.
- **Reserve bed** (`beds.manage`) asks for:
  - **Reserve for**: the patient. Required.
  - **Hold until**: required. The default is now + 4 hours, and the hold can be at most 7 days. "After this time anyone may be admitted to the bed".
  - **Note**: optional, up to 300 characters.
- **Cancel reservation** (`beds.manage`) releases a Reserved bed, after you confirm.
- **Block bed** (`beds.manage`) asks for a **Reason** (required). The dialog says: "A blocked bed is out of service and does not count as available."
- **Unblock (make vacant)** (`beds.manage`) makes a Blocked bed vacant again, after you confirm.
- **Send for maintenance** (`beds.manage`) asks for a **Reason** (required). The dialog says: "After the repair the bed goes to cleaning before anyone uses it."
- **Repair done (send for cleaning)** (`beds.manage`) sends a bed under maintenance for cleaning, after you confirm.

**Rules and checks.**
- **Allowed moves:**
  - Vacant → Occupied, Reserved, Cleaning, Blocked or Maintenance.
  - Reserved → Occupied or Vacant.
  - Occupied → Cleaning.
  - Cleaning → Vacant, Blocked or Maintenance.
  - Blocked → Vacant, Cleaning or Maintenance.
  - Maintenance → Cleaning or Blocked.
- **Occupied beds:** an Occupied bed has no status buttons. Only a discharge, a transfer or a cancelled admission releases it.
- **Reasons:** a reason must be at least 3 characters.
- **Stale board:** **Send for cleaning** is refused if the bed changed after the board was last shown.
- **Occupancy:** occupied ÷ (all beds − blocked − maintenance).

### 3. Admit patient
**Where:** In-patient › In-patients › Admit patient. It also opens from the bed board, the census and Admissions. · **Route:** `/inpatient/admit` · **Used by:** doctors, nurses, front office (`inpatient.admissions.admit`)

**Purpose.** Admits a registered patient to a vacant bed under a consultant, then prints the slip and the wristband. Subtitle: "Choose the patient, the doctors and a vacant bed. Press Ctrl+S to admit."

**What it shows.**
- **Patient**:
  - a picker: "Find the patient by UHID, mobile or name.";
  - **New patient? Register first**. It needs `patients.register` and opens Register patient (→ see 01-op-front-desk.md).
  - An "Already admitted" warning with **Open admission** when the patient already has an active stay.
- **Admission**:
  - **Admission type**: Planned (elective) (the default), Emergency, Day care, Maternity, Transfer from another hospital.
  - **Came from**: Advised in OPD (the default), From casualty / ER, Referred by a doctor or hospital, Direct admission.
  - **Referred by**: required for a referral.
  - **From visit**: for OPD or ER, the patient's OP or ER visits from the 3 days before admission that were not cancelled. The latest is preselected, and "Not linked" is allowed.
  - **Department**.
  - **Admitting doctor**: the signed-in doctor by default.
  - **Consultant in charge**: required. The admitting doctor by default.
  - **Provisional diagnosis**: up to 500 characters.
  - **Expected discharge**: today or later.
  - The **Medico-legal case (MLC)** switch, with **MLC number** (required when the switch is on).
  - The **Admitted earlier (last 3 days)** switch, with **Admitted at**.
- **Bed**:
  - "Ward rules (male/female, NICU, PICU, maternity) are checked for you."
  - Search: "Bed or room number".
  - Oxygen, Ventilator and Monitor toggles.
  - Ward chips that show how many beds are eligible.
  - A bed that is not allowed is shown greyed out as "Not allowed", with the reason on hover.
  - If no bed is free: "No vacant beds right now".
- **Payment and attendant**:
  - **Payment by**: Self (cash / card / UPI) (the default), Insurance / TPA, Corporate, Government scheme, Staff, Charity.
  - **Policy / TPA card number**: for Insurance, Corporate or Government. "Stored encrypted".
  - **Deposit note**: "Collected at the IP billing counter".
  - **Attendant name**, **Relation to patient**, **Attendant mobile**.
  - **Attendant Aadhaar number** (optional). "Kept encrypted; staff see the last 4 digits." It needs the attendant's name, and the tick **The person agreed**.
  - **Other notes**.
  - **Send the admission SMS (ward, bed and doctor) to the patient**: on by default.
- **Summary panel**:
  - Patient, Bed, Consultant, Payment.
  - **Print the slip and wristband after admitting**: on by default. This computer remembers your choice.

**What you can do.**
- **Admit patient** (Ctrl+S) admits the patient and opens a "Patient admitted" dialog. The dialog:
  - shows the **Admission number** and the IP visit number;
  - offers **Print slip**, **Print wristband**, **Open admission** and **Admit another**.
  - If the print switch is on, the wristband prints first, then the slip.
- **Admission slip** (A5):
  - The letterhead and a UHID barcode.
  - Admission no, IP visit no, Admitted on, Ward and bed, Consultant, Admitting doctor, Department, Type, Source, Diagnosis, Payment by, Policy (masked), MLC, Expected discharge, Attendant, Notes.
  - Signature lines: "Admitted by" and "Patient / attendant signature".
- **Wristband** (sent straight to the wristband printer):
  - Name, UHID, age/sex, IP number, ward/bed, and a UHID barcode.
  - The allergy mark:
    - a black **ALLERGY** mark when allergies are recorded;
    - an outlined "ALLERGIES NOT RECORDED" mark when none are recorded;
    - no mark for no known allergies.
- **Cancel** goes back to the bed board, or to Admissions for a user without the bed board.

**Rules and checks.**
- **One active stay:** **Admit patient** is disabled while the patient already has an active stay.
- **Visits:** the patient's recent visits must load before admitting. If they fail, a warning with **Try again** appears. Linking the ER visit carries the free treatment due to an MLC victim under BNSS 2023 s.397.
- **Choosing a bed:**
  - The patient must be chosen first.
  - "Choose a vacant bed." is required.
  - If the bed is taken, reserved for someone else or made unavailable meanwhile, your choice is cleared.
- **Field checks:**
  - **Policy / TPA card number** accepts letters, digits, spaces, / and -.
  - **Attendant mobile** must be 10 digits.
- **Deposit note:** this is only a note, saved into the admission notes as "Deposit: …". The advance itself is collected in Billing (screen 14).
- **Unfinished admissions:** this computer keeps an unfinished admission as a draft and offers it back next time. Leaving the page with unsaved changes asks you first.
- **What the admission starts:**
  - The IP account in Billing opens automatically.
  - Bed and nursing days are charged from the census.

### 4. Admissions
**Where:** In-patient › In-patients › Admissions · **Route:** `/inpatient/admissions` · **Used by:** everyone with `inpatient.admissions.read`

**Purpose.** Lists the patients in hospital now, or every admission, so you can find a stay and open it.

**What it shows.**
- **Subtitle:**
  - "Patients in hospital now, newest first", the default;
  - or "All admissions, newest first".
- **Filters:**
  - Search: "UHID, IP number, name or mobile".
  - Ward, Consultant, Status.
  - Admitted from / to.
  - **Include discharged**. It is disabled once a status is chosen.
- **Columns:**
  - IP number, admitted: the IP number, with the time admitted under it.
  - Patient: age/sex, UHID, and an MLC badge.
  - Ward · bed, Consultant.
  - Day: amber after day 10.
  - Payment, Status.
- 25 rows per page.

**What you can do.**
- Click a row to open the admission record.
- **Admit patient** opens Admit patient.

**Rules and checks.**
- **Statuses:** In hospital, Discharge in progress, Discharged, Cancelled, Absconded, Expired, Left against advice (LAMA), Discharged against advice (DAMA).

### 5. Admission record
**Where:** Opened from Admissions, the bed board, the census or a nursing chart · **Route:** `/inpatient/admissions/$admissionId` · **Used by:**
- viewing: everyone with `inpatient.admissions.read`;
- changes: `inpatient.admissions.admit`, `inpatient.admissions.transfer` and `inpatient.admissions.discharge` (doctors and nurses; front office for admit and transfer).

**Purpose.** One stay's record. From here you edit the stay, transfer the patient, start, complete or revoke the discharge, record a death or an abscondence, cancel the admission, and see the bed history, visits, charges and diet.

**What it shows.**
- **Banner:**
  - The patient banner, with the alerts "Medico-legal case" and "Discharge in progress".
  - A "Restricted record" warning on a restricted patient. Emergency access is asked for from Patients (→ see 01-op-front-desk.md).
- **Stay header:**
  - Status; IP number · ward, bed; Day; Admitted; consultant.
  - Badges:
    - **MLC *number***;
    - "MLC change waiting for approval";
    - "Absconded/Death: closing waits for approval".
- **A notice while a closing waits:**
  - Absconded: the nurse in charge decides. "If the patient comes back, withdraw the request".
  - A death waiting for the post-mortem: a second doctor decides.
- **"Discharge in progress"** (with the time it started):
  - **Billing cleared**: "The final bill is settled. The discharge can be completed."
  - Or **Waiting for billing clearance**:
    - the reason, or the outstanding ₹;
    - "Ask the patient's family to visit the IP billing counter";
    - **Check again**. The section also checks by itself every 60 seconds.
  - The discharge notes.

**What you can do.**
- **History** shows who changed the stay and when, field by field, and the approvals asked for on it.
- **Transfer** (Admitted, `inpatient.admissions.transfer`). The dialog asks for:
  - **Move to bed**: any eligible bed other than the current one; the ward rules apply.
  - **Reason for transfer**: required, at least 3 characters. Quick reasons:
    - Needs ICU care;
    - Step down from ICU;
    - Isolation needed;
    - Patient asked for a room change;
    - Bed needs maintenance;
    - Moved to the right speciality ward.
  - **Department** and **Consultant in charge** stay as they are unless you change them.

  The move depends on where the bed is:
  - **Same ward:** the patient moves at once. You can tick **The patient moved earlier (within the last 24 hours)** and give **Moved at**. The button reads "Transfer to *bed*".
  - **Another ward:** the dialog says "*ward* is asked to accept the patient, and bed *x* is held until it decides." **Clinical summary for the receiving ward** is required. The button reads "Ask *ward* to accept".
  - **To or from ICU, NICU, PICU or HDU:** you can tick **Urgent step-up or step-down: move now, the receiving ward accepts within the hour**. The button then reads "Move now to *bed*".

  The bed charge follows the new ward from the next census.
- **Start discharge** (Admitted, `inpatient.admissions.discharge`):
  - The dialog says: "Billing is told to prepare the final bill, and every bed and nursing day up to now is charged. The patient stays in the bed until the discharge is completed."
  - Fields: **Expected discharge date**; **Discharge notes for billing and nursing**.
  - The toast says how many pending bed and nursing day charges were posted.
- **Complete discharge** (Discharge in progress, `inpatient.admissions.discharge`). **Record death or abscondence** opens the same dialog while the stay is In hospital. The dialog asks **How did the stay end?**:
  - **Normal discharge, Referred to another hospital, LAMA, DAMA.** These need the discharge started first ("Start the discharge first so billing can prepare the final bill."). **Send the discharge SMS to the patient** is offered for these.
  - **Death:**
    - The dialog shows the death certificate's status: confirmed, waiting for a second doctor, or "No death certificate yet".
    - For an MLC stay with no death record, a switch appears: "Medico-legal death: the certificate waits for the post-mortem (a second doctor approves closing the stay)".
    - With that switch on, notes are required: "Record who declared the death and the police intimation."
  - **LAMA / DAMA:**
    - "The form for leaving against medical advice": The patient signed, A relative signed (name and relationship required), or Refused to sign.
    - The doctor who explained the risks: the signed-in doctor, or that doctor confirming with their own user name and password.
    - A witness, "a nurse or doctor of the ward, not the doctor", confirms with their own credentials.
    - An optional scanned signed form (PDF or image, stored encrypted).
  - **Absconded:**
    - An MLC stay shows a warning to inform the police.
    - **Last seen at** (required) and **Who searched, and where** (required).
    - **The police were told** (forced on for an MLC stay), with **Police station** and **Police reference (diary or GD entry)**. Both are required for an MLC stay.
    - **The relatives were told**, with **Relative told**.
  - **Notes** are required for LAMA, DAMA and Absconded: "Who was informed and which form was signed".
  - **The patient left earlier (within the last 48 hours)**, with **Left at**.
  - The button reads **Complete discharge**, **Record death**, or **Ask for approval** (Absconded, or a death waiting for the post-mortem).
  - When done: "The bed has been sent for cleaning."
- **Revoke discharge** (Discharge in progress, `inpatient.admissions.discharge`) asks for a reason. "Billing is told to stop the final bill."
- **Edit details** (active stay, `inpatient.admissions.admit`) opens a drawer.
  - It says: "The payer cannot be changed here; the insurance desk changes it in Billing."
  - Fields:
    - Department;
    - **Consultant in charge** (required);
    - Provisional diagnosis;
    - Expected discharge date;
    - **New policy / TPA card number** ("On file: *masked*. Leave blank to keep it.");
    - **Remove the policy number on file**;
    - the MLC switch and MLC number;
    - the attendant fields. Changing the attendant's name takes the old attendant's Aadhaar number off; **Remove the attendant's Aadhaar number** takes it off too;
    - Notes.
- **Cancel admission** (Admitted, `inpatient.admissions.admit`):
  - Asks for a reason of at least 5 characters. "Only for an admission made in error or a patient who never arrived. This cannot be undone."
  - Cancels the IP visit and reverses the bed and nursing charges.
  - Stops the diet order and the meals not yet served.
  - Cancels pending ward-pharmacy indents, surgeries still waiting (→ see 04-operation-theatre.md) and pending blood requests.
  - Sends the bed for cleaning.
- **More actions** also holds:
  - **Nursing chart**: opens this patient on the Nursing station.
  - **Patient profile**.
  - **Print admission slip**.
  - **Print wristband**: active stay only.

**Rules and checks.**
- **Billing clearance:** the routine outcomes (Normal, Referred, LAMA, DAMA) wait for billing clearance. If billing is pending, the dialog says "Billing clearance is pending — ₹x is still outstanding." Clearance comes from the IP account's **Discharge billing** tab (screen 13).
- **Holds that cannot be overridden:** the theatre, a running transfusion, an unsigned discharge summary and an active restraint. Each is marked "Finish this first."
- **Holds a doctor can override:** an unanswered early-warning escalation, and tests drawn but not yet resulted. A signed-in doctor enters **Clinical reason to discharge anyway** (at least 10 characters; it is audited), then clicks **Discharge anyway**.
- **Approvals for closing a stay:**
  - Absconded waits for the nurse in charge (`nursing.in_charge`).
  - A medico-legal death waiting for the post-mortem waits for a second doctor who confirms certificates.
  - Absconded and Death skip billing clearance, and the dues are recorded on the stay.
- **Death certificate:** a death needs a death certificate a second doctor has confirmed (→ see 05-emergency-and-specialty-care.md, Medical records).
- **Witness and doctor:** for LAMA or DAMA, the witness must not be the doctor who explained the risks.
- **MLC changes:**
  - Setting MLC on, or giving a number, is saved at once.
  - Clearing the MLC flag, or changing or removing its number, needs **Why the stay is no longer medico-legal**. The save button becomes **Ask for approval**, and a keeper of the MLC register approves. Until then the stay stays medico-legal and free treatment under BNSS s.397 goes on. Your other changes are saved.
- **Conflicts:** if someone else saved the stay first, you see "Someone else changed this admission".

#### Tab: Details
- **Fields:** IP number, IP visit number, Admitted, Admission type, Came from, Referred by, Department, Admitting doctor, Consultant in charge, Ward and bed, Expected discharge, Payment by, Policy / TPA card (masked), Attendant, Provisional diagnosis, Notes.
- **After the stay ends:**
  - A banner with the outcome.
  - The details of the declaration: Form, Risks explained by, Witness, Scanned form, Last seen, Searched by, Police told, Relatives told, the death certificate (or "Pending post-mortem"), Dues left at closing, Recorded by, Approved by.
- **A cancelled stay:** a banner with the reason.

#### Tab: Bed history
- **Columns:**
  - Ward · bed;
  - Why: Admitted, or Transferred: reason;
  - From;
  - To, or **Now**;
  - Stay.

#### Tab: Consultant visits
- **Columns:** Visited, Doctor, Charge, Notes.
  - The Charge column shows code VISIT-DR, or VISIT-DR-ICU in critical care.
  - If the charge has not been posted: "Charge pending", with "Billing will retry within the hour."
- **Record consultant visit** (`nursing.chart`):
  - **Doctor**: you, or the consultant, by default.
  - **The visit was earlier (within 48 hours)**.
  - **Visit notes**.
  - Then **Record visit**.

  It works while the stay is active, or within 24 hours of a discharge (not for a cancelled stay). Doctors can also record a visit from the EMR ward round (→ see 02-op-doctors-desk.md).
- **Cancel** on a row asks for a reason. The visit charge is reversed.

#### Tab: Charges so far
- **Summary:** "n bed days, n nursing days and n consultant visits charged so far. Amounts, discounts and deposits are on the IP bill in Billing."
- **Columns:**
  - Day;
  - Charge: Bed day or Nursing day;
  - Service;
  - Posted;
  - Status: **On bill** or **Reversed**.
- **When empty:** "Bed and nursing days are charged at the midnight census (and when discharge starts)."

#### Tab: Diet
- **Access:** shown only with `dietary.orders.read`. Changes need `dietary.orders.manage` and an active stay.
- **Current diet:**
  - The diet name · food preference.
  - Meal rounds, restrictions, and food allergies in red.
  - The fluid limit and calorie target.
  - "Kitchen:" instructions.
  - From / until · ordered by.
  - "Needs a dietitian's review" for a diet made from a clinical order.
  - A notice when a change is scheduled ("From *date* the diet changes to …"), with **Withdraw change**.
- **Actions:**
  - **Mark reviewed**.
  - **Change diet**: opens the diet order dialog; see screen 18.
  - **Stop**: asks for a reason. The meals not yet served are cancelled.
  - **Withdraw**: for a scheduled change.
- **No diet:**
  - With no active diet: "No diet is active now, so no meals are planned."
  - With none ever: "No diet ordered — The patient gets no hospital meals until a diet is ordered."
  - Both offer **Order diet**.
- **History table:** Diet, From, Until, Ordered, Status.

### 6. Transfer requests
**Where:** In-patient › In-patients › Transfer requests · **Route:** `/inpatient/transfers` · **Used by:** everyone with `inpatient.admissions.read`, and nurses in charge (`nursing.in_charge`)

**Purpose.** Ward-to-ward moves waiting for the receiving ward. Subtitle: "Moves between wards: the receiving ward's nurse in charge or a doctor accepts; urgent moves to or from critical care are accepted within the hour."

**What it shows.**
- A **Ward** filter.
- **One card per request.** Each card shows:
  - the patient (UHID) and an **Urgent** badge;
  - the status:
    - "Waiting for the receiving ward";
    - "Moved (urgent), acceptance due";
    - **Acceptance overdue**, in red;
  - from ward/bed → to ward/bed;
  - who asked and when; "accept by"; "bed held until";
  - the reason and the clinical summary. These are withheld on a restricted record.
- **Closed requests** show "Accepted, moved", Declined, Cancelled, or "Closed: the stay ended".
- The list refreshes every 60 seconds. The same list appears in the Nursing station's ward overview.

**What you can do.**
- **Accept and move**, or **Record acceptance** for an urgent move already made. This is for the nurse in charge (`nursing.in_charge`), or a doctor with the transfer permission.
- **Decline** works on a pending request and asks for a reason. The held bed is released, and the sending ward is told why.
- **Cancel request** works on a pending request and asks for a reason. It is for the sending side (`inpatient.admissions.transfer`).

**Rules and checks.**
- **Bed hold:** the target bed is held until the receiving ward decides.
- **Urgent moves:** an urgent move to or from critical care happens first and must be accepted within the hour. After that it shows **Acceptance overdue**, and the nurses in charge are told.
- **Message to the nurses in charge:** a new request tells every nurse in charge at the facility. For a restricted record, or one in a sensitive category, the message leaves out the reason.

### 7. Housekeeping
**Where:** In-patient › In-patients › Housekeeping. It also opens from the bed board's **Housekeeping (n)**. · **Route:** `/inpatient/housekeeping` · **Used by:**
- cleaning: nurses (`beds.housekeeping`);
- viewing: bed managers (`beds.manage`).

**Purpose.** The terminal-cleaning queue. Subtitle: "Beds waiting for terminal cleaning, oldest first. Target: clean within 60 minutes."

**What it shows.**
- **Cards:** Waiting, Being cleaned, Over 60 minutes.
- A **Ward** filter.
- **Columns:**
  - Bed and ward;
  - Reason: After discharge, After transfer, Cancelled admission, After maintenance, or Requested;
  - Waiting, with a red "late" badge, and the time requested under it;
  - Status: Waiting, or Cleaning since;
  - Notes.
- **When empty:** "Beds appear here automatically after a discharge, transfer or repair."

**What you can do.**
- **Start** marks the bed as being cleaned.
- **Mark clean** asks for an optional **Cleaning note** (for example "Mattress replaced, linen changed"). The bed becomes vacant, and the toast shows the turnaround time.

**Rules and checks.**
- **Who can clean:** only `beds.housekeeping` users can start and complete cleaning. Other users see "Only housekeeping staff can start and complete cleaning."

### 8. Wards and beds
**Where:** In-patient › In-patients › Wards and beds · **Route:** `/inpatient/setup` · **Used by:** the hospital administrator (`inpatient.masters.manage`; no other role has it by default)

**Purpose.** Sets up wards, rooms and beds, with each ward's tariff and admission rules. Subtitle: "Bed status (vacant, occupied…) is managed on the bed board."

**What it shows.**
- **Wards table** (with a **Show closed** switch):
  - Ward, with its code, type and tariff (or "No tariff") under the name, and a **Selected** badge;
  - Beds: occupied / total;
  - Active or Closed;
  - Edit.
- **The selected ward:**
  - type · gender policy · floor · tariff;
  - a warning when no tariff is set: "Set a bed tariff so bed days in this ward are charged automatically."
- **Rooms** (optional):
  - Columns: Room, Description, Beds, and Isolation, Not in use or Standard.
- **Beds:**
  - Columns: Bed, Room, Status (or "Out of service"), Equipment, Order.

**What you can do.**
- **Add ward** or Edit opens a drawer with these fields:
  - **Code**: required, for example GWM. Letters, digits and dashes.
  - **Name**: required.
  - **Ward class**.
  - **Admits**: Any patient, Male patients only, or Female patients only.
  - Floor, Block / wing, Nurse station, Ward phone.
  - **Bed tariff (charged per day)**: "Changing it re-prices new stays only."
  - Department, Display order, Notes.
  - **Ward is open**: "Close a ward only after moving its patients out."
- **Add room** asks for:
  - **Room number** (required);
  - Description;
  - **Isolation room**;
  - **In use**.
- **Add bed** asks for:
  - **Bed label**: required. "Unique in the hospital".
  - Room, or "Open ward (no room)".
  - Oxygen point, Ventilator, Cardiac monitor.
  - Display order.
  - **In service**.
- **Add many beds** asks for:
  - **Label prefix**: the ward code by default.
  - **First number**: continues the ward's series.
  - **How many**: 1–100.
  - Room, and the equipment for every bed.
  - A preview line: "Creates n beds: GWM-01…".

**Rules and checks.**
- **Access:** without the permission, users see "You cannot change wards and beds".
- **Out of service:** an occupied or reserved bed cannot be taken out of service.
- **Admission rules:** a ward's gender rule and type (NICU, PICU, maternity) decide who can be admitted to its beds.

### 9. Nursing station
**Where:** In-patient › In-patients › Nursing station · **Route:** `/nursing` · **Used by:** doctors and nurses (`nursing.chart`, `nursing.mar`)

**Purpose.** The ward's working screen. Nurses run the medication round, read the ward's escalations, restraints, transfers and handovers, and open each patient's chart.

**What it shows.**
- **Header:**
  - Title "Nursing station". Subtitle: "*shift* · duty date *date* · *ward*".
  - Shifts: Morning (8 am – 2 pm), Evening (2 pm – 8 pm), Night (8 pm – 8 am). The hours before 8 am belong to the previous duty date.
- **Ward:** "Choose your ward". This device remembers the ward. If there is only one ward, it is chosen automatically.
- **Left list:**
  - Search: "Bed, name or UHID".
  - **Medication round (n due)** for `nursing.mar` users, or **Ward overview** for others.
  - One button per patient: bed, name, age/sex · Day, a badge for doses due within 60 minutes (red if overdue), and up to 2 alerts.
- **Patient chart:**
  - A banner: bed · Day · consultant · payer, with the alerts, and **Admission**, which opens the admission record.
  - "This patient is no longer on the ward", with **Show the ward**, once the patient has left.
- **Default tab:** MAR for `nursing.mar` users; otherwise Notes.

**What you can do.**
- **Bed board** opens the bed board.
- **Print downtime sheet** (`nursing.chart`) prints the A4 downtime sheet for this ward (see screen 1).
- Click a patient to open the patient's chart on the tabs below.

**Rules and checks.**
- **Access:** without `inpatient.admissions.read`, users see "You cannot see the ward's patient list".
- **Tab permissions:**
  - **MAR** and **Medicines** need `nursing.chart` or `nursing.mar`.
  - **Blood** needs `bloodbank.transfuse`.
  - The other tabs need `nursing.chart`.
  - Ordering a restraint needs `nursing.restraint.order` (doctors).
- **Restricted records:** on a restricted record, the ward lists hide the medicine, the handover text and the escalation details. You see a note to open the patient's chart, which asks for the access that chart needs.
- **Updates:** the screen updates by itself as other staff record doses and observations.

#### Ward overview (no patient open)
The sections appear in this order:
- **Early-warning escalations waiting for a response** (`nursing.chart`). Each card shows **Urgent** or **Emergency**, the score summary, the UHID · bed · observation time, and how long it has waited and any reminder sent.
  - **Record response** (see the Observations tab).
  - **Open bed n**.
- **Restrained patients** (`nursing.chart`):
  - Checks overdue and orders that ran out come first.
  - "Every check on time", or "n overdue".
  - **Open**.
- **Transfer requests** for the ward (as on screen 6).
- **Medication round** (`nursing.mar`). The description reads "n doses to give, n overdue".
  - Window: Due in 30 min, Due in 1 hour (the default), Due in 2 hours, or Due in 4 hours.
  - Doses are grouped bed by bed, in bed order.
  - Each dose shows the time, an "n min late" badge, the medicine, dose · route, and any hold reason and notes.
  - **Given** and **Not given** open the record-dose dialog (see the MAR tab). **Given** is hidden for a held dose.
  - When nothing is due: "No doses due — Doses appear here as their time approaches, and stay until they are recorded."
- **Handover sheet** (`nursing.chart`):
  - **Duty date**: Today, Yesterday, or the day before.
  - **From shift**: All shifts, Morning, Evening, Night. The default is the shift before the current one.
  - The description reads "n patients handed over, n not yet acknowledged".
  - Each card adds the patient's care plan in one line. **Acknowledge** on each.

#### Tab: MAR
- **Day:** step through the days with the arrows (no future days). The header reads "n to record" or "All doses recorded".
- **Columns:**
  - Due.
  - Medicine, with an "SOS / STAT" badge.
  - Status: Overdue, Due, Given, Held, Refused, Missed or Cancelled, with any hold reason:
    - "Held: awaiting countersignature";
    - "Held: stop pending";
    - "Not to be given: medicine stopped";
    - "Held: antimicrobial stewardship approval needed".
  - Recorded: time, by, reason, Witness.
- **Given** and **Not given** on a due dose open **Record dose**. **Given** is hidden when the dose is held. The dialog offers:
  - Outcomes: **Given**, **Held**, **Refused**, **Missed**. Every outcome except Given needs a reason.
  - Quick reasons:
    - Held: Nil by mouth; Low blood pressure; Low pulse; Doctor advised to hold; Medicine not available on the ward.
    - Refused: Patient refused; Patient vomited; Patient asleep, family asked to wait.
    - Missed: Patient away for a procedure; Patient not on the ward; Dose not available in time.
  - For Given:
    - **Given earlier (not just now)** / **Given at**;
    - **Batch number**;
    - for a controlled or high-alert drug, a witness.
  - The witness panel, "Witness (a second nurse, at this screen)": the second nurse types their own user name and password (and an authenticator code when asked), then **Confirm witness**. "Nothing is signed in, and the password is not kept."
  - "The entry is signed with your name and the time of recording. It cannot be edited afterwards."
  - If someone recorded the dose meanwhile: "Already recorded".
- **SOS / STAT dose:**
  - **Medicine**: an active order that is not held, or "A dose with no order (witnessed)", which then needs **Medicine name**. The order's limits are shown.
  - **Dose** (required), **Route**, **Why was it needed?**
  - **Given now**, or **Give at**.
  - **Batch number**, **Notes**.
  - A witness for a dose with no order, a controlled drug or a high-alert drug.
  - Buttons: **Record as given** / **Add to chart**.
- **When empty:** "Doses are scheduled when the pharmacy issues the medicine, or when a ward order is added on the Medicines tab."
- **Rules:**
  - A dose shows as overdue once its time plus the hospital's grace period has passed (30 minutes by default).
  - An SOS or "as directed" order keeps its limits: its minimum gap between doses, its daily maximum, or both.
  - An extra dose of an order with round times is refused if:
    - it is too near another dose of the order: nearer than the shortest gap between the round times, less the grace period; or
    - it goes over the order's doses a day in any 24 hours, round and extra doses together.

    "A dose sooner or more is the doctor's change to the order: ask the doctor to change it."
  - A dose with no order gets the prescribing safety check, which counts the same medicine's doses of the last 24 hours towards its maximum daily dose. A blocking alert stops it, and the doctor writes the order over the alert.

#### Tab: Medicines
- **Filter:** **Active medicines only**, on by default.
- **Columns:**
  - **Medicine:** name and strength, **Controlled** and **High alert** badges, the generic name, instructions.
  - **Dose:** dose · route · **frequency** and the round times ("At 8:00 am, …"). Two special cases:
    - "Issued by the pharmacy: no dose until the doctor orders it";
    - "Only when needed (not scheduled): *limits*".
  - **Period:** the start, then "until …", "n days" or "Until stopped".
  - **From:**
    - the source: E-prescription, Issued by pharmacy, or Transcribed on ward; or the mode: Verbal order or Telephone order;
    - an **Emergency** badge;
    - the doctor, and "Written by *nurse*".
  - **Status:** Active, Stopped or Completed, plus what waits on the doctor:
    - Awaiting countersignature, or Countersignature overdue;
    - Stop pending: doses held, or Stop pending: overdue;
    - "*doctor* countersigns by *time*. No dose until then.";
    - "Countersigned by …";
    - the stewardship state.
- **When empty:** "Signed in-patient e-prescriptions appear here automatically. Write a doctor's verbal or telephone order with Add ward order."
- **Row menu:**
  - **Countersign**, **Confirm stop** and **Decline stop**: only for the doctor named on the order (see screen 10).
  - **Schedule next 24 hours** (`nursing.mar`): for an active scheduled order whose doses are not held.
  - **Stop medicine** (`nursing.mar`): asks for a reason. "A doctor's stop is made at once: doses not yet due are cancelled, overdue ones stay on the chart to be recorded. A nurse's stop waits for the doctor's countersignature, and the doses are held until then."
- **Add ward order** (`nursing.mar`) opens "Add ward medication order". The dialog has these parts.
  - **Who signs:**
    - A prescriber (`clinical.prescriptions.sign`) ordering in their own name: "Written in your own name, the order is signed at once."
    - Anyone else writes the doctor's verbal or telephone order, and the doctor countersigns it.
  - **Medicine from the drug master** ("Type the name, generic or code"): the drug master sets the controlled and high-alert flags.
    - A controlled or high-alert drug shows **Witnessed**: every dose is witnessed.
    - A medicine typed in, not picked from the drug master, is **Handled as high-alert**.
  - **Main fields:**
    - **Medicine** (required), Strength, Generic name;
    - **Dose** (required);
    - Route: Oral, IV, IM, SC, Sublingual, Topical, Inhalation, Nebulisation, Rectal, Nasogastric;
    - **How often** (required): OD, BD, TDS, QID, HS, 1-0-1, 1-1-1, Q4H, Q6H, Q8H, STAT, SOS, As directed;
    - **For (days)**: 1–90, 5 by default; blank means until stopped;
    - **Ordered by**: "Blank: you".
  - **SOS / PRN:** **Least hours between doses** (required, 0.5–72), **Most doses in 24 hours** (1–48).
  - **As directed:** the same two fields, at least one of them required.
  - **Verbal or telephone order:**
    - **How the doctor gave the order**: Verbal (face to face) or Telephone.
    - **I read the order back to the doctor, who confirmed it**: required.
    - For a high-risk medicine: **Emergency: give it before the doctor countersigns (each dose witnessed)**.
  - **Other fields:**
    - Instructions;
    - **Controlled drug (Schedule H1 / X, narcotic): needs a witness when given**;
    - **Start later or earlier than now**, with **Start at** (within the last 24 hours or the next 7 days).
  - **Buttons:** **Add verbal order** / **Add to chart**.
- **Rules:**
  - **Safety check:** saving runs the same prescribing safety check as an e-prescription. A blocking alert needs a clinical reason to order anyway (at least 10 characters; it is audited). Warnings are reviewed in the same panel. Changing the medicine runs the check again.
  - **SOS wording:** "SOS 6 hourly" is refused. Write SOS (or PRN) alone and give the hours between doses.
  - **Verbal orders:**
    - A verbal order for a high-alert, controlled or chemotherapy medicine gives no dose until it is countersigned, unless it is taken as an emergency order.
    - The doctor must countersign within the hospital's time (24 hours by default). Past that, the doctor and the nurses in charge are told.
  - **Restricted antibiotics** carry a stewardship request (AWaRe group Access, Watch or Reserve). The first doses go for 24 hours while it waits. After that, until it is approved, the pharmacy issues no more and no dose is charted. If it is rejected, no dose is issued or charted.
  - **Schedule ahead:** the chart is kept a day ahead.

#### Tab: Observations (early warning)
- **Escalations waiting for a response** appear on top.
- **Form** (`nursing.chart`):
  - Respiration (/min, 4–80);
  - SpO₂ (%, 30–100);
  - Systolic BP (40–300) / Diastolic BP (20–200) mmHg;
  - Pulse (/min, 20–300);
  - Temperature (°C, 25–45);
  - **Consciousness (ACVPU)**: A — Alert, C — New confusion, V — Responds to voice, P — Responds to pain, U — Unresponsive;
  - **Respiratory distress (children, PEWS)**: None, Mild, Moderate, Severe;
  - **On supplemental oxygen**;
  - **SpO₂ scale 2 (doctor prescribed target 88–92%)**.

  Then **Save observations**.
- **Scoring:** each set is scored on the patient's chart.
  - NEWS2 for adults.
  - PEWS for children under 16, by age band, where the hospital has switched it on.
  - MEWS while pregnant and for six weeks after a delivery.
  - A set that cannot be scored says why.
- **"Observations this stay" table:** Time, Resp., Distress, SpO₂, Air / O₂, BP, Pulse, ACVPU, Temp., Score. Hover over the score to see its parts.
- **Record response** on an open escalation:
  - **Outcome**:
    - Reviewed: plan unchanged, closer observation;
    - Reviewed: treatment started or changed;
    - Rapid response team called;
    - Moving to critical care.
  - **What was done**: required, at least 3 characters.
- **Answered escalations** show who responded (marked doctor), when, and after how many minutes.
- **Rules:**
  - A score that calls for a doctor raises an escalation to the ward's doctor and the nurses in charge. The toast reads "*score*: escalated", with the advice.
  - "Whoever took the observations cannot record the response."
  - An escalation not answered after 30 minutes is sent again to the consultant and the nurses in charge.
  - An unanswered escalation holds the discharge until a doctor overrides it.

#### Tab: Blood
- **Access:** needs `bloodbank.transfuse`.
- **What it does:** lists the blood units issued to the patient. Two staff check each unit at the bedside before it starts. Observations are recorded while it runs, and its end is recorded (→ see 05-emergency-and-specialty-care.md, Blood bank).
- **Discharge:** a running transfusion holds the discharge.

#### Tab: Notes
- **Note type:** General (the default), Observation, Procedure, Incident, Patient education.
- **Writing a note:**
  - **Nursing note**: 3–4000 characters. "Observation, care given, response, plan…".
  - **About an earlier time (last 24 hours)**, with **The note is about**. Such a note is saved as a **Late entry**.
  - **Save note (Ctrl+Enter)**.
- **List:** **This duty date** or **Whole stay**. Each note shows:
  - the type (Incident in red);
  - the time it is about;
  - the shift · who wrote it · when;
  - a **Late entry** badge where it applies.
- **Rules:**
  - Notes are never edited; a correction is a new note.
  - An unsaved note is kept on this computer, with **Restore** / **Discard**. Leaving with an unsaved note asks you first.

#### Tab: Handover
- **"Hand over this patient (SBAR)":**
  - **S — Situation** (required, at least 3 characters);
  - **B — Background**;
  - **A — Assessment**;
  - **R — Recommendation**;
  - **Pending tasks**.

  Then **Give handover (Ctrl+Enter)**. A draft is kept on this computer.
- **Handover cards:** each shows the shift, who handed over and when, and then one of:
  - **Acknowledge**. Acknowledging shows "You now have responsibility for this patient.";
  - "Received by *nurse* *time ago*";
  - "Waiting for the receiving nurse".

#### Tab: Care plan
- **Add a problem:**
  - **Problem**: from the hospital's list, or **Other…**.
  - For Other…, **Problem name**, **Goal**, **Intervention** and **How often** are all required.
  - Then **Add to plan**.
- **"Care plan — Evaluate each problem once a shift."** Each active problem shows:
  - **Evaluated this shift** or **Due this shift**;
  - the goal, and the interventions with their frequency;
  - the last evaluation.
- **Evaluating a problem:**
  - **Progress**: Improving, Unchanged, Worsening, Goal met.
  - **Note**.
  - **Evaluate**: once per shift.
  - **Resolve**: the note defaults to "Goal met".
- **Resolved problems** are listed separately.
- **Elsewhere:** the active problems also appear on the handover sheet and the downtime sheet.

#### Tab: Intake / output
- **Day:** "Today (from 8 am)", or "*date* 8 am to next day 8 am".
- **Totals:** **Intake**, **Output**, **Balance (intake − output)**, and a balance by shift.
- **Entries:** Time, Entry, Volume, Running balance, By.
- **Adding an entry:**
  - **Intake** or **Output**.
  - The route:
    - Intake: Oral, IV fluid, IV medicine, Blood product, Tube feed, Other.
    - Output: Urine, Drain, Vomit, Stool, NG aspirate, Blood loss, Other.
  - **Volume (ml)**: required. Quick buttons for 50, 100, 150, 200, 250 and 500.
  - **Details**: for example "RL 500 ml" or "Catheter bag".
  - **Earlier time**, with **At**.
  - Then **Add intake** / **Add output**.
- **Void entry:** removes a wrong entry from the balance. A reason is required. Then add the correct entry.

#### Tab: Risk scores
- **Cards:** one per scale, with the latest score and risk (No risk, Low, Moderate, High, Very high), or "Not assessed yet". **New assessment** opens the form.
- **History:** When, Scale, Score, Risk, Action, By.
- **Fall risk — Morse scale:**
  - Fell in the last 3 months (25).
  - More than one diagnosis (15).
  - IV line or heparin lock (20).
  - Forgets own limits (15).
  - **Walking aid**: None, bed rest or nurse assisted (0); Crutches, cane or walker (15); Holds on to furniture to walk (30).
  - **Gait**: Normal, bed rest or wheelchair (0); Weak (10); Impaired (20).
- **Pressure-injury risk — Braden scale:**
  - Items: Sensory perception, Moisture, Activity, Mobility, Nutrition, Friction and shear.
  - "Lower scores mean higher risk."
- **Pain:**
  - **Scale**: Numeric (0–10); Wong-Baker faces (even scores only); FLACC (infants and patients who cannot speak).
  - **Score** (required).
  - **Where** and **What it feels like**.
- **Scoring rules:** the form shows the score and the action while you answer, and the server stores the official score. The bed board shows Fall risk at Morse 45 or more, Pressure risk at Braden 12 or less, and Severe pain at 7 or more.
- **Falls and pressure injuries:**
  - **Record a fall or pressure injury** asks:
    - **What**: A fall, or A pressure injury found.
    - The time: **When the patient fell** or **When it was found**.
    - For a fall:
      - **Injury**: None; Minor (dressing, ice, cleaning); Moderate (sutures, steri-strips, splint); Major (fracture, surgery, casting); Death.
      - **Someone saw the fall**.
    - For a pressure injury:
      - **Stage**: Stage 1 to 4, Unstageable, or Deep tissue injury.
      - **Where on the body**.
      - **Present on admission (found at the admission skin check)**.
    - **Where**, **What happened** and **What was done**.
  - The table shows What, When, and Incident (the incident number, or "Present on admission").
  - "This is also reported to the quality team as an incident when you record it." This does not apply to a pressure injury present on admission (→ see 08-support-and-quality.md).

#### Tab: Restraint
- **When none:** "Not restrained during this stay — A restraint is the last resort, ordered by a doctor."
- **Order a restraint** (`nursing.restraint.order`; offered only when none is active):
  - **Type**: Physical, or Chemical (rapid tranquillisation).
  - **For how many hours**: 1–4, 2 by default.
  - **Nurses check every**: 15, 30 or 60 min; 15 by default.
  - **What is used**, or **Medicine, dose and route**.
  - **Why: the harm it prevents**: required.
  - **Less restrictive measures tried first**: "Talking down, a sitter, removing the trigger".
- **Episode card:**
  - **Restrained** or **Ended**.
  - **Check overdue**; **Order ran out: renew or release**.
  - Tried first, Ordered, Checks, Ended, Debrief.
- **Record a check** (`nursing.chart`):
  - **When**.
  - **Circulation good beyond the holders (colour, warmth, pulse)**.
  - **Skin intact under the holders**.
  - **Fluids offered**, **Toilet offered**.
  - **How the patient is, and what was done**: required when a concern is found ("Poor circulation or broken skin: say what you found and what was done.").
- **Checks table:** When, Found (with a **Concern** badge), By.
- **Doctor's actions:**
  - **Renew the order**: **Why it is still needed, having seen the patient** (at least 10 characters), and **For how many more hours** (1–4).
  - **Release the patient**: **Why the restraint can end** (at least 3 characters).
- **Record the debrief** (`nursing.chart`), after it ends: **What led to the restraint, and what may prevent the next one** (at least 10 characters).
- **Rules:**
  - The order follows the Mental Healthcare Act 2017 s.97 and NABH, and runs at most 4 hours. The doctor sees the patient again to renew it.
  - The nurses in charge are told of overdue checks. The ordering doctor and the consultant are told when an order runs out with the patient still restrained.
  - An active restraint holds the discharge.

### 10. Orders to countersign
**Where:** In-patient › In-patients › Orders to countersign · **Route:** `/nursing/countersignatures` · **Used by:** doctors and nurses (`nursing.mar`), and nurses in charge (`nursing.in_charge`)

**Purpose.** Lists the verbal and telephone medication orders, and the nurses' stops, that wait for the doctor's countersignature. Subtitle: "… Past the hospital's time, they are flagged and the doctor and the ward's nurse in charge are told."

**What it shows.**
- **Show**:
  - **Mine to countersign**: for prescribers only, and their default.
  - **One ward**, with a **Ward** select.
  - **Every ward**: the default for everyone else.
- **Past their time only**.
- **Columns:**
  - **Patient**: with UHID · ward, bed.
  - **Medicine**: with **Controlled** / **High alert**. A restricted record shows "Medicine not shown".
  - **Waiting**:
    - the state: Awaiting countersignature, Countersignature overdue, Stop pending: doses held, or Stop pending: overdue;
    - an **Emergency** badge;
    - who wrote the order, or who asked to stop it and why.
  - **Doctor**: "The patient's consultant" when no doctor is named.
  - **Countersign by**: the due time, or "Asked *time*" for a stop.
- **When empty:** "Nothing to countersign", or "Nothing past its time".

**What you can do.**
- **Countersign** opens a dialog. It shows the order and says it was written in your name by the nurse and read back to you. "Countersigning makes it your signed order, and its doses go on the round."
- **Confirm stop**: "Countersigned, it stops in your name." The doses held since the stop was asked for are cancelled.
- **Decline stop** asks for a reason. "Declined, the medicine goes on and its doses are given again; the nurse who asked is told why."
- **Open the chart** (`nursing.mar` or `nursing.chart`) opens the patient on the Nursing station's Medicines tab.

**Rules and checks.**
- **Who countersigns:** only the doctor named on the order can countersign it, or answer a stop. They do it from their own sign-in.
- **What is signed:** the order is signed as it was shown. If it changed meanwhile, the countersignature is refused.
- **Time limit:** the countersign time is a hospital setting, 24 hours by default. Overdue orders are flagged and announced to the doctor and the nurses in charge.

### 11. Discharge summary
**Where:** Opened from the patient's chart in the EMR: the Admissions tab › **Discharge summary** (→ see 02-op-doctors-desk.md) · **Route:** `/emr/patients/$patientId/discharge/$admissionId` · **Used by:** doctors write it (`clinical.discharge_summary.write`); staff who can open the patient's chart read it

**Purpose.** The discharge summary of one stay. The doctor fills it from the record, drafts it, signs it, amends it, and prints it or downloads it as a PDF.

**What it shows.**
- **Header:** the clinical banner. "Discharge summary", with the admission number · admitted · discharged (or "still admitted") · consultant.
- **Sections:**
  - **Diagnosis**: **Final diagnosis**, with ICD-10 codes (**Add ICD-10 code**).
  - **Presenting complaints**.
  - **Course in hospital**: "Summary of treatment and response, in plain words".
  - **Procedures and surgeries**.
  - **Key investigations**.
  - **Condition at discharge**.
  - **Medicines on discharge**: "Name, dose, how often and for how long".
  - **Advice**: "Diet, activity, wound care and warning signs".
  - **Follow-up instructions**.
  - **Follow-up date**.
- **Status line:**
  - "Not saved yet";
  - "Unsaved changes (kept on this computer)";
  - **Signed** or **Signed and amended**, with who signed and when.
- **When there is no summary:** someone without write rights sees "No discharge summary yet — The treating doctor writes it before discharge."

**What you can do.**
- **Fill from the record** fills only the empty sections, from the record's diagnoses, procedures, investigations and discharge medicines. "Review everything before signing."
- **Save draft (Ctrl+S)**.
- **Sign** asks you to confirm. "Signing makes this the official summary given to the patient and closes the medical-records deficiency. Later corrections are recorded as amendments with a reason."
- **Amend** opens a signed summary for changes.
  - **Record amendment** asks for a reason.
  - **Cancel amendment** drops your changes.
- **Print (A4)** and **Download PDF** give the same document the patient receives. Besides what the doctor wrote, it prints from the stay's records:
  - **the title**, by how the stay ended: "Discharge summary", "Discharge summary — left against medical advice", "Discharge summary — transferred", "Summary of stay — absconded" or "Death summary";
  - **Stay:** the IP number, the kind of admission, when and how the patient was admitted and discharged, the length of stay and critical-care days, the referring doctor, and every ward and bed with the reason for each move;
  - **Insurance and medico-legal**, for a stay a payer covers or an MLC stay: the payer, TPA, policy number (masked), member ID and pre-authorisation; for an MLC stay, its number, the police station and the injury. The cause of an injury from a sexual offence or an acid attack is never printed;
  - **Coding (medical records):** the provisional diagnosis at admission, and the MRD's codes ("verified *date*", "coded, awaiting verification" or "pending with medical records");
  - **Critical care:** each period, and why the patient was moved there;
  - **Operations:** each one as the theatre recorded it, with its implants (lot and serial number) and the procedure codes. Until the surgeon signs the note: "operation note not signed yet";
  - **Outcome**, when the stay did not end in a routine discharge: the death, the LAMA or DAMA form, the transfer or the absconding report;
  - the number to call in an emergency, and a line for the patient or attendant to sign: "I have received this summary and it has been explained to me."

  What is not on record prints as "not recorded". No amount is printed.
- **Download ABDM record** and **Link to patient's ABHA** appear on a signed summary while ABDM health records are switched on. They need `abdm.export`.

**Rules and checks.**
- **Discharge hold:** an unsigned discharge summary holds the discharge ("Finish this first").
- **Drafts:** a draft is kept on this computer while you type.
- **Conflicts:** if the summary was saved in another window, you see "This summary was changed in another window". Your text is kept.

### 12. In-patient accounts
**Where:** Billing & finance › Billing › In-patient accounts · **Route:** `/billing/ip` · **Used by:** billing, cashiers, insurance desk, accountants (`billing.ip.manage`, `billing.charges.read`)

**Purpose.** Lists the in-patient accounts, with each patient's advance, package and payer. Open an account for the running bill and the discharge billing. Subtitle: "Running bills, advances, packages and discharge billing".

**What it shows.**
- **Search:** "Admission number, UHID, mobile or name".
- **Status:**
  - "In hospital or with dues": the default;
  - In hospital, Discharge in progress, Discharged, dues open, Settled, or Admission cancelled.
- **Columns:**
  - Patient: UHID · admission number.
  - Admitted.
  - Payer: with a **Package** badge.
  - Estimate.
  - Advance held.
  - Status.
- 25 rows per page.
- **When empty:** "An account opens automatically when a patient is admitted."

**What you can do.**
- Click a row to open the IP account.
- **Advance** (`billing.deposits`) opens **Collect IP advance** for a patient in hospital or in discharge (see screen 14).

**Rules and checks.**
- **Access:** without the permission, users see "No access".

### 13. In-patient account
**Where:** Opened from In-patient accounts. Billing notifications also open it, through `/billing/ip-accounts/<id>`, which redirects here. · **Route:** `/billing/ip/$accountId` · **Used by:** as screen 12; managing needs `billing.ip.manage` (billing, insurance desk)

**Purpose.** One admission's billing: the running bill, advances and bills, the package, the payer and pre-authorisations, and discharge billing and clearance.

**What it shows.**
- **Header:**
  - "*patient* · *admission number*".
  - The status and when admitted or discharged.
  - The package name.
- **Banners:**
  - The patient banner and the cashier's shift bar.
  - **Free treatment by law**: "This stay is free of cost (…). No advance is taken, and its bills come to nothing."
  - **Admission cancelled**: "No new advance or package can be added…". Any advance held is refunded through the refund flow.

**What you can do.**
- **Print provisional bill** prints the stay's charges so far on A4, for the family: "Provisional, for services up to the time above: not a final bill or a tax invoice."
  - Every charge is listed under its head: **General**, **Lab**, **Pharmacy**, **Rooms** and **X-ray and scan**. Charges of the theatre, the ICU, the doctors, nursing and diet are under General.
  - The pharmacy's part shows the medicines issued to the ward and the patient's credit bills at the pharmacy counter separately.
  - It ends with an abstract: the total of each head, and the overall total. It shows no advance and no balance; those are on the advance receipt.
- **Advance by link** (`billing.payments.collect` or `billing.deposits`) sends the family a payment link (→ see 07-pharmacy-stores-and-finance.md, Payment links).
- **Collect advance** (`billing.deposits`) opens the advance dialog (see screen 14).

**Rules and checks.**
- **No advance taken:** advances are taken only while the stay is in hospital or in discharge, and never for a free-treatment stay.
- **Late charges:** services can still be charged after discharge, until the account is settled.

#### Tab: Running bill
- **Cards:**
  - **Services so far**: n items, and returns.
  - **Estimated payable by patient**.
  - **Advance held**: "Paid on bills ₹".
  - **Estimated balance to pay**, or **Estimated refund**: "Estimate given: ₹".
- **Views:**
  - **By category**: Category, Items, Amount, Discount, GST, Net.
  - **By day**: a chart.
  - **All services**: Date, Service, Qty, Rate, Net, Billed.
- **Add services** (`billing.charges.manage`) adds a service by hand: type two or more letters of its name or code. **Add and pick another** keeps the window, and the service date, for the next one. The services then print on the provisional and final bills. Bed and nursing charges come by themselves, and lab, scan, theatre and pharmacy charges from their own departments.
- **Cancel this charge** works on a line not yet billed. Some cancellations go for approval ("Asked for approval").

#### Tab: Bills and advances
- **"Bills of this admission"**.
- **"Advance and payments"**: "Received ₹ · adjusted against bills ₹ · refunded ₹". Each receipt can be reprinted.
- **"Refunds of the advance"**.

#### Tab: Package
- **Package vs actuals:**
  - Package price;
  - Actual services;
  - Covered by the package;
  - Billed beyond the package;
  - Hospital gain or Hospital loss;
  - "Package used: n%".
- **Choosing a package** (`billing.ip.manage`): the button is **Ask for approval**. A package is a concession, and someone who may approve discounts decides it. Until then, services are billed at their own prices.
- **Remove package** takes effect at once.

#### Tab: Payer and insurance
- **Payer:**
  - Paid by;
  - Insurer / corporate / scheme;
  - Tariff;
  - Policy;
  - Estimate given;
  - Room class (for pricing);
  - Attending doctor;
  - Notes.
- **Change payer or estimate** (`billing.ip.manage`, active stay) opens "Payer and estimate". The dialog asks:
  - **Paid by** (required).
  - **Insurer, corporate or scheme** (required).
  - **Policy**: "Record new policies on the Insurance → Policies screen".
  - **Tariff**: "Default for the payer".
  - **Estimate given to the patient**.
  - **Price the services not yet billed again on the new tariff**.
  - A reason for another payer or plan, for the approver.
  - Notes.

  A change of payer or plan goes for approval ("Asked for approval"). Otherwise you see "IP account updated".
- **Pre-authorisations** ("Cashless approvals of the insurer for this admission") appear for insurance and IP-billing users.
  - Columns: Number, Insurer, Requested, Approved, Status.
  - A row opens the pre-authorisation (→ see 07-pharmacy-stores-and-finance.md, Insurance).
- **Provisional bill for the insurer** appears for a stay paid by insurance, a corporate or a government scheme. "The stay's charges as its final bill would have them now, under the heads of the cashless form, for an enhancement or the final authorisation. Not a bill: it takes no bill number and no GST invoice number."
  - **Sent for**: Enhancement (the default while the patient is in hospital), Final authorisation (the default from the start of the discharge) or Reply to a query.
  - The figures:
    - **Charges so far (A)**;
    - **Not payable by the insurer (B)**: the items on the payer's or the hospital's non-payable list;
    - **Presented to the insurer (C = A − B)**;
    - **Approved so far (D)**: by the pre-authorisation, if there is one;
    - **Further approval to ask (E = C − D)**;
    - **Family's estimated share**: "Not payable, and the co-pay of *x*% on what is presented; the room-rent deduction is not estimated".
  - A table splits A, B and C by head of the cashless form: room, nursing and diet; ICU; medicines; and so on.
  - **Print preview** and **Download PDF** give it as it would be sent now, stamped "PREVIEW — NOT RECORDED".
  - **Record as sent** (`billing.ip.manage` or `insurance.preauth.manage`) numbers it *IP number*/PB/1, then /PB/2 and so on. Its PDF is kept here and with the pre-authorisation's documents. "A provisional bill recorded as sent keeps its number: it cannot be taken back."
  - The bills sent: Sent (the number), For, As at, Presented (C), Approved so far (D), Further asked (E), each with a download button. When there are none: "None sent yet".
  - **No provisional bill now** gives the reason when there can be none, for example: "The final bill of this stay is finalized: send the final bill to the payer, not a provisional bill."
  - It prints in English, and changes neither the running bill nor the draft final bill.

#### Tab: Discharge billing
- **"Discharge clearance":** **Cleared for discharge**, or **Not cleared yet** with the reason. The rows:
  - Services not billed yet;
  - Final bill: Finalised, Not finalised, Not yet, or Not needed;
  - Returns to credit on the final bill;
  - Patient's share still due;
  - Advance held;
  - **Outstanding**.

  A **Discharge with dues approved** banner appears when it applies. Clearance refreshes every 60 seconds.
- **"Billing steps"** (`billing.ip.manage`): "Interim bills are for self-pay stays; insured and package stays are billed on the final bill." Until then, an insurer is sent the provisional bill (→ Tab: Payer and insurance).
  - **Interim bill**: **Services up to** (blank means everything so far). **Draft interim bill** opens the bill to finalise and collect (→ see 07-pharmacy-stores-and-finance.md, Bills).
  - **Prepare final bill**, or **Bill late services** once a final bill exists: opens the bill to check, discount and finalise.
  - **Credit the returns on the final bill**.
  - **Settle with the advance**: "The advance … is adjusted against the open bills of this admission, oldest first. Any unused advance becomes a refund request for approval." The result shows **Open the final bill** and **Open the refund**.
  - **Approve discharge with dues** (`billing.discounts.approve`; accountants) asks for a reason. "The patient may leave; the dues stay on the account and are recorded against your name." The approval covers the current outstanding amount. If the dues grow, it is withdrawn.
- **Rules:**
  - **Settle with the advance** works only after the discharge has started, and once the final bill is ready or none is needed.
  - Clearance here is what the ward's **Complete discharge** waits for.

### 14. Collect IP advance
**Where:** Billing & finance › Billing › Collect IP advance · **Route:** `/billing/deposits` · **Used by:** billing and cashiers (`billing.deposits`)

**Purpose.** Collects an advance (deposit) for an admitted patient in any payment mode, and prints the advance receipt. Subtitle: "Advance (deposit) for an admitted patient, in any payment mode".

**What it shows.**
- **"Find the admitted patient":**
  - Search: "Admission number, UHID, mobile or name".
  - The patients in hospital or in discharge: Patient, Payer, Estimate, Advance held, Status.
  - When nobody matches: "Advances can be collected only while the patient is in hospital."
- **"Advances collected today":** Time, Receipt, Patient, Mode, Amount, each with a reprint button.

**What you can do.**
- **Collect** opens the "Collect IP advance" dialog:
  - It shows the patient, UHID, admission, advance held and estimate, and the **Advance amount**.
  - Split the amount across cash, card, UPI or cheque. Or use **Card / UPI terminal** or **Send payment link**.
  - **Estimated surgery cost (approx.)** (optional): what the family was told the surgery may cost. The receipt shows a surgery cost only when it is filled in here. It stays on the admission for the next advance; clear it to take it off.
  - **Note on the receipt** (optional).
  - Then **Collect ₹x** (Ctrl+Enter).
- When the advance is received:
  - The dialog shows the amount, the receipt number and any change to give back.
  - Print it on the **Receipt printer** or as an **A4 receipt**. The receipt shows the advance paid so far. With a surgery estimate it also shows the approximate cost, the balance, and a note that the final amount may increase or decrease.

**Rules and checks.**
- **No open shift:** you see "No open shift — Open your cash counter shift so this advance is counted in your drawer." with **Open shift**, for users with `billing.shifts`.
- **Terminal without a receipt:** "Paid on the terminal, but no receipt yet … do not take the money again."
- **Users who cannot list admissions** see "Your role cannot list admissions. Collect the advance from the patient's IP account screen."

#### IP advance list
**Where:** Billing & finance › Billing › IP advance list, or **IP advance list** on Collect IP advance · **Route:** `/billing/advances` · **Used by:** the front office, billing, cashiers, the insurance desk and accountants (`billing.charges.read`, `billing.payments.collect` or `billing.deposits`)

**Purpose.** Every advance taken for in-patients in a period, laid out as the hospital's earlier system had it.

**What it shows.**
- **Search:** "Advance no., IP no., UHID, mobile or name".
- **Period:** Today (the default), Yesterday, This week (from Monday), This month, or Choose dates. **Rows a page:** 25, 50 or 100.
- **Total** of every advance found, not only the page's, with what of it was not received.
- **Columns:** Advance no.; Date, with who took it and at which counter; Patient, with age and sex; UHID and IP no.; Doctor and ward (the ward the patient is in, or was in last); Mode; Amount.

**What you can do.**
- **Print list** prints every advance of the period on A4, numbered, with the total.
- **Download for Excel** saves the same list as a CSV file, at most one year at a time. The download is recorded in the audit log.
- The print button on a row reprints that advance's receipt. Click a row to open the IP account.
- **Receipts for WhatsApp** (`billing.advances.send`; the hospital administrator) lists the advance receipts waiting to go on WhatsApp. Choose the receipts you have checked, or **Choose all**, then **Approve and send**. **Hold** keeps one back, with a reason; it can be sent later from **Held back**. **Remind to check every** sets how often you are told that receipts wait: 30 minutes, 1 hour (the default), 2 hours or 4 hours.

**Rules and checks.**
- **WhatsApp:** the SMS of an advance goes when the money is taken; its WhatsApp receipt goes only after someone who did not take the money approves it. Under the advance number the list says whether it waits, was sent or is held back. Nothing waits while the "Payment receipt" message for WhatsApp is switched off in Notification templates.
- An advance cannot be edited or cancelled here. Money that did not arrive is reversed on **Receipts**, with a second person's approval, and stays on the list with "not received" under the amount.
- A restricted (VIP) patient is named by initials to anyone who may not open the record.

### 15. Ward indents
**Where:** Pharmacy & stores › Pharmacy › Ward indents · **Route:** `/pharmacy/ward-indents` · **Used by:**
- raising indents: nurses and pharmacists (`pharmacy.ip.indent`);
- issuing: pharmacists (`pharmacy.ip.issue`).

**Purpose.** The wards' requests to the IP pharmacy, STAT first, then the oldest. The subtitle depends on the user:
- for pharmacists: "Requests from the wards, STAT first. Open one to issue the medicines.";
- for nurses: "Your requests to the IP pharmacy and what has been issued."

**What it shows.**
- **Search:** "Patient name, UHID or indent number".
- **Status:** "Still to issue" (the default), or one status.
- **Include finished**.
- **Columns:**
  - Urgency: STAT or Routine;
  - Indent;
  - Patient;
  - Ward / bed when raised;
  - Items;
  - Raised;
  - Status: Pending, Partially issued, Issued, Cancelled.
- 25 rows per page.

**What you can do.**
- **Raise ward indent** (`pharmacy.ip.indent`) opens a dialog:
  - **Admitted patient**: "Name, UHID, mobile or admission number". The ward and bed are shown.
  - **Urgency**: Routine, or STAT (needed now).
  - **Add medicine or consumable**: search by name or scan the barcode.
  - The lines: Item, Quantity, Note for the pharmacist.
  - **Remarks**: for example "Post-operative, needs before 6 pm".
- Click a row to open the indent (screen 16).

**Rules and checks.**
- **STAT** indents go to the top of the IP pharmacy's list.
- **Duplicate items:** an item already on the indent is not added twice. "Change its quantity instead."
- **Prescribed medicines:** a medicine that an active e-prescription line of the patient names is indented for that prescription. The prescription's IP queue then does not issue it again.

### 16. Ward indent (issue)
**Where:** Opened from Ward indents · **Route:** `/pharmacy/ward-indents/$indentId` · **Used by:** pharmacists to issue (`pharmacy.ip.issue`); nurses and pharmacists to view and cancel

**Purpose.** One indent. The pharmacist issues the medicines to the ward and charges them to the patient's IP account.

**What it shows.**
- **Header:**
  - The patient banner, with **All indents**.
  - "Indent *no*", the status and a **STAT** badge.
  - "Raised from *ward, bed*", and who raised it and when.
  - The remarks.
  - A **Cancelled** banner with the reason.
- **"Issue to the ward"**: "Batches are suggested earliest expiry first. Everything issued is charged to the IP account at MRP."
  - **Issue from**: the store picker.
  - Columns: Item, To issue, Issue now, Batch, Charge.
- **For a nurse, the same lines:** Item, Requested, Issued, Still to come, Note.
- **"Issued so far":** Issue, When, Lines, Charged, By. A row opens it in IP issues and returns.

**What you can do.**
- **Issue ₹x to the ward (F9)**. The dialog "Issued to the ward" then shows:
  - the issue number and the amount "charged to the IP account";
  - "Send to *ward, bed*";
  - **Print ward slip** and **Back to indents**.
- **Cancel indent** (nurse or pharmacist) asks for a reason, for example "Doctor stopped the medicine, raised twice".

**Rules and checks.**
- **Controlled medicines:** tick **I have checked the controlled medicines: …** before issuing.
- **Safety alerts:** an alert about a medicine not ordered is reviewed before issuing.
- **Expiry order:**
  - Picking a later-expiry batch ahead of an earlier one needs a reason, or **pick in expiry order**.
  - A short-dated batch needs a reason, and the result warns "Sent short-dated".
- **Patient moved:** if the patient has moved since the indent was raised, the result warns "The patient has moved — send the medicines to the new bed". If the bed could not be checked, it asks you to check it before sending.

### 17. IP issues and returns
**Where:** Pharmacy & stores › Pharmacy › IP issues and returns · **Route:** `/pharmacy/ip-issues` · **Used by:** pharmacists (`pharmacy.ip.issue`); nurses can view (`pharmacy.ip.indent`)

**Purpose.** The medicines sent to the wards and charged to in-patient accounts. Ward returns restock the batch and credit the IP bill.

**What it shows.**
- **Filters:** **Issue number** and **Patient**.
- **Columns:** Issued, Issue no., Patient, UHID, Against, Lines, Charged, By.
- **Issue drawer:**
  - Patient, Patient UHID, Issued, Issued by, Charged to the IP account.
  - The lines: Medicine, Batch, Expiry, Qty, MRP, Amount.
  - **Ward returns**: Return, When, Items, Reason, Credit.
- **When empty:** "Issues appear here when the IP pharmacy sends medicines to a ward."

**What you can do.**
- **Print slip**.
- **Take back from the ward** (`pharmacy.ip.issue`). For each line:
  - **Qty back**;
  - **Restock**. An expired batch shows "Expired: not restocked".
  - the Credit.

  **Reason** is required (for example "Going home, medicine stopped"). Then confirm.
- **Refund in cash** (`pharmacy.ip.refund`), on a return of medicine the patient has paid for. Give the reason and ask for approval. The hospital administrator approves it in Approvals (`pharmacy.ip.refund.approve`). Then hand over the cash and **Print receipt**: the patient's receipt, and below a line to cut along the hospital's copy, which the patient or attendant signs.

**Rules and checks.**
- **Everything restocked:** the return is recorded at once, and the credit goes to the IP account.
- **Not everything restocked:**
  - The return "Waits for another pharmacist".
  - Nothing is credited or written off until a second pharmacist approves.
  - A controlled drug is entered in the register (→ see 07-pharmacy-stores-and-finance.md, Drug registers).
  - While a return waits, **Take back from the ward** is disabled.
- **No returns after the discharge:** "The patient was discharged from admission …. No medicine is taken back after the discharge." So a planned discharge waits until every return is decided and every refund of paid medicine is handed over or billed.

### 18. Diet orders
**Where:** Support services › Dietary › Diet orders · **Route:** `/dietary` · **Used by:**
- viewing: doctors, nurses, billing, dietitians, canteen managers (`dietary.orders.read`);
- changes: doctors, nurses, dietitians (`dietary.orders.manage`).

**Purpose.** The dietitian's round list: the diet of every admitted patient, ward by ward. Orders that need review are flagged.

**What it shows.**
- **Filters:**
  - **Ward**.
  - **Status**: Active (the default), Stopped, Completed.
  - **Needs review (n)**: orders made from clinical orders that need a dietitian's review.
- **Columns:**
  - **Patient**: ward · bed.
  - **Diet**:
    - the diet, with a Veg, Non-veg, Egg or Jain badge;
    - "Scheduled from *date*" and **Review** badges;
    - the meal rounds, and the end date.
  - **Restrictions and allergies**: allergies in red.
  - **Since**.
  - **Ordered by**: Doctor, Dietitian, Nurse, or Clinical order.

**What you can do.**
- **New diet order**: pick the admission, then the diet order dialog opens. It needs `dietary.orders.manage` and `inpatient.admissions.read`.
- **The diet order dialog** (also **Change diet**) asks:
  - **Diet** (required).
  - **Starts**: Today or Tomorrow.
  - **Food preference**: Vegetarian, Non-vegetarian, Eggetarian, or Jain (no root vegetables).
  - **Restrictions**: up to 10.
  - **Allergies (food)**: "Shown in red on the meal list and the kitchen sheet".
  - **Fluid limit (ml/day)**, **Calories (kcal/day)**.
  - **Meal rounds**: Early morning tea 06:00, Breakfast 08:00, Mid-morning 11:00, Lunch 13:00, Evening snack 16:30, Dinner 19:30, Bedtime milk 21:30.
  - **Instructions for the kitchen**.
  - **Ordered by (doctor)**: "Leave empty when you order it yourself".
- **The row menu** (`dietary.orders.manage`, active orders):
  - **Mark reviewed**.
  - **Change diet**.
  - **Stop diet**: asks for a reason. The meals not yet served are cancelled.
  - **Withdraw change**: for a change scheduled for a later day. The diet in force carries on.
- Click a row to open the admission's Diet tab (screen 5).

**Rules and checks.**
- **Replacing a diet:** a new order replaces the current one from its start day, and the meal plan updates at once.
  - Nil by mouth from today cancels the next meal at once.
  - A change from tomorrow leaves the rest of today's meals as they are.
- **Scheduled changes:** a change already scheduled is not lost. The dialog says which order it replaces.

### 19. Meal plans
**Where:** Support services › Dietary › Meal plans · **Route:** `/dietary/meal-plans` · **Used by:** nurses, dietitians, canteen managers (`dietary.meals.manage`); diet-order readers can view

**Purpose.** Ward-wise meal plans: who gets what at each round. Meal delivery is marked on the ward.

**What it shows.**
- **Subtitle:** the date and the round (or "all rounds").
- **Filters:** **Date**, **Ward**, and the meal-round toolbar.
- **One section per ward:** "n meals · n to deliver".
  - Columns: Round (when all rounds are shown), Bed, Patient, Diet, Status.
  - Diet shows the preference, restrictions, instructions, and "Allergy: …" in red.
  - Status: To deliver, Delivered, Not taken, Returned, or Cancelled, with the time and remarks.

**What you can do.**
- **Update plan** (`dietary.meals.manage`): "Adds meals for active diet orders and cancels meals no longer needed". It works from yesterday up to two days ahead.
- **Print list**: prints the ward's meal list.
- **Mark all n delivered**: when a round and a ward are chosen. You confirm first.
- **Delivered** and **Not taken** on a meal. Not taken asks for a reason: "The reason helps the dietitian adjust the diet."
- **Returned** on a delivered meal.

**Rules and checks.**
- **Refresh:** plans also refresh by themselves every hour.
- **No plan:** when no meals are planned, you see "Use Update plan to plan meals from the active diet orders."

### 20. Kitchen production
**Where:** Support services › Dietary › Kitchen production · **Route:** `/dietary/kitchen` · **Used by:** nurses, dietitians, canteen managers (`dietary.meals.manage`)

**Purpose.** The cooking list: for each round and diet, how many veg, non-veg, egg and Jain meals to cook. Subtitle: "*date* · counts include every planned meal not cancelled".

**What it shows.**
- **Date**.
- **Cards:** Meals, Vegetarian, Non-vegetarian, Egg, Jain.
- **One table per round, with its time:** Diet, Veg, Non-veg, Egg, Jain, Total, Special notes.
- **When empty:** "Nothing to cook — No meals are planned for this day yet."

**What you can do.**
- **Print cooking list**.

**Rules and checks.**
- **Source:** the counts come from the meal plans (screen 19).

### 21. Diet types
**Where:** Support services › Dietary › Diet types · **Route:** `/dietary/diet-types` · **Used by:** dietitians (`dietary.masters.manage`); diet-order readers can view

**Purpose.** The diet master: the diets that doctors and dietitians can order.

**What it shows.**
- **Columns:**
  - Diet;
  - Category;
  - Usual rounds;
  - Charge: the service code, or "Not charged";
  - Status: In use or Not in use.
- **Show diets not in use**.

**What you can do.**
- **Add diet** or Edit (`dietary.masters.manage`) asks:
  - **Code**, **Name**.
  - **Category**: Regular; Therapeutic (diabetic, renal, cardiac…); Modified consistency (soft, liquid…); Tube feed; Nil by mouth.
  - Display order, Description.
  - **Daily diet charge**: "Charged once a day when diet charges are switched on for the hospital".
  - **Usual meal rounds**.
  - **In use**.

**Rules and checks.**
- **Daily charge:** a diet's charge reaches the IP bill only when diet charges are switched on for the hospital.

### 22. Antibiotic approvals
**Where:** Clinical › Antimicrobial stewardship › Antibiotic approvals · **Route:** `/ams` · **Used by:**
- viewing: doctors, nurses, pharmacists, pathologists, quality managers (`clinical.ams.read`);
- deciding: the stewardship team, pathologists by default (`clinical.ams.approve`).

**Purpose.** Restricted antibiotics waiting for approval or review, from e-prescriptions and ward orders.

**What it shows.**
- **Subtitle:** the last 30 days:
  - prescriptions per AWaRe group;
  - the median hours to a decision;
  - how many were decided late;
  - the share with a culture sent;
  - how many courses were narrowed.
- **Tabs:** **Waiting for approval**, **Review due**, **Last 30 days**.
- **My prescriptions only**.
- **Columns:**
  - **Status**: Waiting for approval, Approval overdue, Approved, Review due, Reviewed: *decision*, Not approved, Withdrawn.
  - **Antibiotic**: with its group.
  - **Patient**: marked IP and ward order.
  - **Prescribed**: by whom, and when.
  - **Culture**: the organism and its susceptibility.

**What you can do.**
- Click a row to open the request. It shows the antibiotic, the dose, the route and the days, and the justification. It also shows any decision, any culture result (marked red if resistant) and any review.
- **Send the justification** (the prescriber, on a waiting request) asks:
  - **Infection site**: Respiratory, Urinary tract, Bloodstream, Intra-abdominal, Skin and soft tissue, Bone and joint, Central nervous system, Surgical site, Febrile neutropenia, Other.
  - **Indication**: required.
  - **Empirical (no culture result yet)**.
  - **Culture sent before the first dose**.
- **Approve** (the steward; never on their own prescription) asks for **Approve for (days)**, 1–42.
- **Do not approve** needs **Notes**. The toast says "the pharmacy will not issue it".
- **Record the review** (the steward or the prescriber, when a review is due):
  - **Review decision**: Continue; Narrow (de-escalate); Broaden (escalate); Switch to oral; Stop.
  - **Notes**: required for any change of antibiotic. Name what the patient goes on to.

**Rules and checks.**
- **While waiting:** the first doses go for 24 hours while the request waits.
- **After 24 hours:** the request shows **Approval overdue**, and the pharmacy issues no more until it is approved.
- **Rejected:** no dose is issued or charted.
- **Order ends first:** a request whose order ends before the decision is **Withdrawn**.
- **On the ward chart:** the state shows on the Nursing station's Medicines tab (screen 9).

## Dashboard tiles and shortcuts

**Quick actions**

| Action | Opens | Needs | Description shown |
|---|---|---|---|
| **Admit patient** | `/inpatient/admit` | `inpatient.admissions.admit` | "Choose a bed and print the wristband" |
| **Medication round** | `/nursing` | `nursing.mar` | "Doses due now on your ward" |
| **Collect deposit** | `/billing/deposits` | `billing.deposits` | "Advance for an admitted patient" |
| **Raise ward indent** | `/pharmacy/ward-indents` | `pharmacy.ip.indent` | "Ask the IP pharmacy for medicines" |
| **Meal round** | `/dietary/meal-plans` | `dietary.meals.manage` | "Mark meals delivered ward by ward" |

**Home-dashboard widgets**

- **Ward occupancy** (wide; `inpatient.admissions.read` or `beds.manage`; not at a pharmacy login):
  - "Live. Blocked and maintenance beds are not counted as in service."
  - Each ward's occupancy and vacant beds, busiest first.
  - A **Bed board** button.
- **Pending discharges** (wide; `inpatient.admissions.read`, or at a pharmacy login `inpatient.admitted.lookup`, whose rows open nothing):
  - "n waiting for billing clearance", longest wait first.
  - Waits of 3 hours or more show in red.
  - Up to 6 rows, then "And n more on the census page."
- ***Meal* round** (dietary; `dietary.meals.manage` or `dietary.orders.read`):
  - Today's round in progress: meals delivered against meals planned, ward by ward.
  - The diets waiting for review.

Antimicrobial stewardship has no quick actions or widgets. The pharmacy and billing modules' other tiles are described in 07-pharmacy-stores-and-finance.md.
