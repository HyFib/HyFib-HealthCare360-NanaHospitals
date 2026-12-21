# Operation theatre (OT) and sterile supply (CSSD)

The operation theatre module follows a surgery from the doctor's order, or a booking at the OT desk, until the patient leaves the recovery room. It covers the theatre slot and its clash checks, consent, the pre-operative checklist, the WHO Surgical Safety Checklist, counts, the anaesthesia record, the operation note, implants and consumables, and the charges that reach the patient's bill. CSSD (central sterile services department) receives used trays, washes and sterilizes them, issues sterile packs to the OT and wards, and recalls packs when a sterilizer load fails. Both modules record who received each implant and each sterile pack, so the hospital can find every patient affected by a recall.

## How the work flows

### A surgery from start to finish

1. **The surgery is asked for.** There are two ways.
   - **A doctor's order.** A doctor orders a surgery service in the EMR orders, from a consultation (→ see 02-op-doctors-desk.md) or for an admitted patient (→ see 03-inpatient.md). The OT receives it at once as a booking **Waiting for a slot**, and the ordering doctor becomes the operating surgeon. If the patient is in a bed, the booking belongs to the admission, whatever visit it was ordered from. The record shows **Origin: From a doctor's order**. New requests appear automatically under **Waiting for a slot** on the OT calendar.
   - **A booking at the OT desk.** The OT coordinator or a doctor uses **Book surgery**. They can give a theatre and time at once, or save the booking as a request without a slot. The record shows **Origin: Booked at the OT desk**. If the patient is in a bed, the booking joins the current admission.
   - If the order is cancelled in the EMR, its booking is cancelled too. The one exception is a case already in pre-op with implants or consumables recorded: the OT desk must postpone or cancel that one itself. The other way round, cancelling the booking cancels its line on the doctor's order, with the reason; postponing it does not.
2. **Consent.** The patient's consents are recorded at the front office (→ see 01-op-front-desk.md, the patient's consents), not in the OT. The OT reads them every time it checks.
   - A consent to the operation (high-risk procedure) is always needed.
   - A consent to anaesthesia is also needed, unless the surgeon gives local or topical anaesthesia.
   - A consent counts only if it was given after the booking, has not been withdrawn, and is not already relied on by another operation.
   - Until consent holds, four things wait: the consent item of the pre-op checklist, the WHO Sign-in, the WHO Time-out and the incision. In an emergency the operating surgeon may go ahead without consent, with a second doctor agreeing (see the Consent panel under screen 4).
3. **PAC (pre-anaesthesia check-up).** There is no PAC screen in the OT. The PAC appears in two places only:
   - an item on the pre-operative checklist: "Pre-anaesthesia check-up (PAC) done and patient declared fit"
   - **Patient not fit (PAC)**, one of the ready reasons for postponing

   These screens do not show where the check-up itself is written up.
4. **Slot and clash checks.**
   - A slot is given only once the team is known: the operating surgeon, plus an anaesthetist (a different doctor) unless the anaesthesia is local or topical.
   - The same theatre, patient, surgeon, anaesthetist, assistant surgeon or assisting nurse cannot be booked into two operations at overlapping times, across all the group's hospitals.
   - Back-to-back cases are allowed: one can end at 10:00 and the next start at 10:00.
   - The booking screens show the day's other bookings as a guide. The real check happens on saving, so two people saving at the same moment cannot both take the slot.
   - Changing the team later checks the booked slot again.
5. **The day of surgery.** This is the **Day of surgery** tab of the surgery record. The steps run in this order:
   1. pre-operative checklist (ward or pre-op nurse)
   2. patient received in pre-op (optional)
   3. WHO Sign-in
   4. WHO Time-out
   5. surgery started (knife to skin)
   6. WHO Sign-out
   7. patient out of theatre: surgery completed and charges posted
   8. recovery room, then discharge from recovery to the ward, ICU or HDU

   Counts are kept throughout the operation.
6. **Records written alongside:**
   - the anaesthesia record (anaesthetist)
   - the operation note (operating surgeon)
   - implants and consumables (OT nurse or coordinator)
   - the recovery chart (recovery nurse)
7. **Billing and traceability.** See the sections below. The OT register is a report under Insights (→ see 09-people-insights-admin.md).

### Surgery status

**Waiting for a slot** → **Scheduled** → **In pre-op** → **In surgery** → **Completed**

- **In pre-op** is optional. A scheduled case can go straight to the WHO Sign-in, and the stepper then shows the reception step as **Skipped**.
- **Postponed** is a side exit from Waiting for a slot, Scheduled or In pre-op. A postponed case goes back to **Scheduled** when it is given a new slot.
- **Cancelled** is a side exit at any point before surgery starts. It is final: the booking cannot be scheduled again, and a new booking is needed.
- From the WHO Sign-out until the patient is discharged from recovery, the lists show the case as **In recovery**, whatever its theatre status.
- The billing status runs alongside: **Not billed yet** → **Billed**. It can also show **Billing failed** (retry it) or **Charge withdrawn**.

### What postponing resets

The WHO checks are valid only on the day they are done, so postponing starts them again. The pre-operative checklist is kept.

| Reset by **Postpone** | Kept |
|---|---|
| The theatre slot is freed | The surgical plan and team |
| "Received in pre-op" is cleared | The pre-operative checklist, with who ticked each item and when, so staff can judge what to check again |
| The WHO Sign-in, Time-out and Sign-out answers and times | Counts already recorded (they are not cleared) |
| The operating surgeon's reason for signing out without counts | |
| An emergency consent waiver: consent is taken for the new day, or waived again | |
| Implants and consumables recorded in pre-op are given back: their charges are withdrawn and OT store items return to stock. The postponement is refused if a bill holding one of them is already final; the message names the item. | |

The postponement count goes up by one, and the reason shows in a banner on the record.

**Move to another slot** has the same effect on the WHO checklist and on an emergency waiver for a case that is already scheduled.

### How charges reach the bill

| Charge | When it is posted | Amount |
|---|---|---|
| Procedure | When the surgery is completed | The catalogue price of the planned procedure, posted under the operating surgeon. A procedure typed in words, not picked from the catalogue, posts no procedure charge. |
| Theatre time | When the surgery is completed | Per hour at the theatre's rate: a **Minor** theatre has the minor hourly rate, and every other type the major rate. Time runs from wheels-in (the WHO Sign-in) to wheels-out. The first hour is the minimum, then time is billed in half-hour slabs (61–90 minutes bills 1.5 hours). |
| Surgeon's fee | When the surgery is completed | The operating surgeon's fee |
| Anaesthetist's fee | When the surgery is completed | Not charged when the surgeon gives local or topical anaesthesia |
| Each implant or consumable | As soon as it is recorded | The price entered on the line (billed at actual cost). Withdrawn if the line is removed before the incision. |

The theatre posts these charges itself. A doctor orders the operation only: theatre time, the two fees, implants and consumables cannot be ordered in the EMR (→ see 02-op-doctors-desk.md, Consultation).

**Where the charges go:**
- A booking that belongs to an admission bills to the stay's running IP bill (→ see 03-inpatient.md, IP billing).
- A booking with an out-patient or day-care visit bills to that visit (→ see 02-op-doctors-desk.md, OP billing).
- A booking made at the OT desk for a patient who is not admitted has neither. Its charges wait as the patient's unbilled charges until the OP billing desk bills them.
- Billing staff cannot simply delete an OT, procedure or implant charge. Cancelling one needs approval (→ see 07-pharmacy-stores-and-finance.md).

**When posting fails:**
- The clinical step is saved anyway; clinical work never waits for billing.
- The record shows **Billing failed** with the reason.
- Anyone with `ot.bookings.manage` presses **Retry billing**: on the record's banner, on the **Details and billing** tab, or, for item lines, on the **Implants and consumables** tab.
- A retry never bills a line twice.

### Admission and discharge around a surgery

- **Admitted after the booking:** cases still waiting (Waiting for a slot, Scheduled or Postponed) join the stay, so their charges go to the IP bill.
- **Discharged, or admission cancelled:**
  - waiting cases booked during the stay are cancelled, and with them their lines on the doctor's orders
  - cases booked before the stay go back to having no admission, and keep their slot
- **When the discharge is refused:**
  - while a case of the stay is in pre-op, signed in or in surgery ("complete, postpone or cancel it before the discharge")
  - from the WHO Sign-out until the recovery room discharges the patient
- Meanwhile the ward's bed board shows the patient as "In pre-op", "In theatre" or "In recovery · *bed*" (→ see 03-inpatient.md, Discharge).

### Sterile supply (CSSD)

1. **Request.** A department (OT, ward or labour room) asks for sets on **Requests**. Urgent requests alert CSSD.
2. **Soiled receipt.** Used trays come back to CSSD on **Soiled receipt**, and every instrument is counted against the set's count sheet. A difference alerts the recall team.
3. **Wash.** Trays go through a washer-disinfector on **Wash cycles**. The cycle passes at A0 3000 if the trays are clean on inspection.
4. **Sterilize.** Trays are packed into a sterilizer load on **Sterilizer loads**. Each pack is numbered and labelled. Staff record the cycle, the chemical indicator and any biological indicator (BI), then release the load.
5. **Shelf.** Released packs go on the shelf in **Sterile stock**, dated with the release date plus the set's shelf life.
6. **Issue.** CSSD scans packs out to a department on **Issue packs**, against a request where there is one.
7. **Use.** The department records the patient each pack was used on, under **Issued packs**.
8. **Return.** The used tray comes back soiled (step 2), linked to its issue.
9. **Recall.** If a load fails after release, or a BI fails, its packs, and those of every load in the look-back, are recalled on **Recalls**.

**Lifecycles:**
- **Request:** **Open** → **Partly issued** → **Issued**. Side exit **Cancelled**, while it is open or partly issued; packs already issued stay issued.
- **Wash cycle:** **In the washer** → **Passed**, or **Failed** (A0 below 3000, trays not clean, or aborted).
- **Sterilizer load:** **Loaded (not started)** → **Running** → **Cycle complete** → **Released**. Side exit **Failed**, for any of:
  - parameters out of range
  - a failed chemical indicator or integrator
  - an abort
  - a failed BI
  - being caught in another load's look-back recall
- **Pack:** **In sterilizer** → **On shelf** → **Issued** → **Returned soiled**. Side exits **Recalled**, and **Reprocess** (its load failed before release).
- **Issued pack:** **Issued** → **Used on patient** → **Returned**. Side exit **Recalled**.

### Tracing implants and packs back to the patient

- **Implants.**
  - Every implant line on a surgery carries its lot/batch number or serial number (one of them is required), plus the manufacturer, brand and expiry.
  - For a manufacturer's recall, **Implant trace** (screen 6) finds every patient who received an implant from a lot, or a single device by its serial number, together with the surgery it was used in.
- **Sterile packs.**
  - Each pack's number is printed as a barcode on its label. It links the pack to its sterilizer load, and to its wash cycle where one was named.
  - When the pack is used, the department records the patient under **Issued packs**.
  - If the load fails after release, or its BI fails, the load's **Where the packs went** tab and **Recalls** list every issue, the departments still holding packs, and the patients already treated (**Patients exposed**, for infection-control review).
- **Limit on pack tracing.** Packs are traced to the patient and the time of use, not to a surgery booking. The surgery record has no place to note the packs used.

## Screens

### 1. OT calendar

**Where:** Clinical › Operation theatre › OT calendar · **Route:** `/ot` · **Used by:** OT coordinator, Doctor, Nurse (`ot.read`); booking: OT coordinator, Doctor (`ot.bookings.manage`); utilisation: OT coordinator, MIS analyst (`ot.reports.read`)

**Purpose.** The theatre board for a day or a week. It shows who is operating where, what is waiting for a slot, and how well the theatres were used.

**What it shows.**
- Subtitle: the day shown (marked "today" when it is) and the hint "Alt+← and Alt+→ move a day/week."
- **Day** view:
  - One column per theatre, headed with its code · name, type and number of cases.
  - The board runs from 8 am to 8 pm, and widens to whole hours when a case falls outside that range.
  - Each case is a block coloured by status. Its left edge is red for an emergency or orange for an urgent case.
  - A block shows the time, EMERGENCY or Urgent, the status, the patient's age/sex, procedure · SIDE, surgeon · anaesthesia, and SI / TO / SO pills for the WHO Sign-in, Time-out and Sign-out.
  - Overlapping cases share the column side by side.
  - A red **Now** line marks the current time.
- **Week** view: Monday to Sunday rows for each theatre, with a chip for each case.
- Legend: "Colour shows status: Scheduled, In pre-op, In surgery, Completed. Left edge: red emergency, orange urgent. SI / TO / SO: WHO Sign-in, Time-out, Sign-out."
- **Waiting for a slot (n)**: "Requests and postponed cases for this period, emergencies first."
  - Columns: Priority, Patient (age/sex), Procedure (with side), Surgeon ("Not chosen" if none), Booking, Status.
  - When empty: "Nothing is waiting for a slot — New requests from doctors' orders appear here automatically."
- **Theatre utilisation** (needs `ot.reports.read`). Completed cases only, measured wheels-in to wheels-out.
  - Cards:
    - **Utilisation**: theatre time used out of planned time
    - **First case on time**: in the room within 15 minutes of the slot
    - **Average turnover**: between consecutive cases
    - **Cases completed**: with the numbers cancelled and postponed
  - A bar chart per theatre.
  - A table: Theatre, Completed, Cancelled, Postponed, Booked, Actual, Utilisation, First case on time, Turnover.
  - Note on screen: "Actual time runs from wheels-in (WHO Sign-in) to wheels-out. Gaps longer than 2 hours are idle time, not turnover."
- With no theatres set up: "No operation theatres are set up — Add theatres under OT → Theatres…"

**What you can do.**
- **Move through dates and filter:**
  - previous and next arrows, **Today** and **Date**
  - **Show**: Day or Week
  - **Theatre**: All theatres, or one
  - **Only my cases**: shown only to users linked to a practitioner record
- **Book from the board** (`ot.bookings.manage`): click an empty time in a theatre's column (it snaps to 15 minutes), or that theatre's **+** button ("Book *code* on this day"). Book surgery opens with the theatre and start time filled in.
- **Open a case:** click its block or chip to open the surgery record. In the week view, click a day's heading to open that day.
- **Schedule:** on a row under Waiting for a slot. Opens the surgery record with the schedule dialog.
- **Print OT list:** an A4 list of the day, per theatre.
  - Columns: Time, Patient (UHID, age/sex), Procedure with side, Surgeon, Anaesthetist (technique), Priority.
  - Footer: "Confirm the side and site at the WHO Time-out for every case."
  - Not available in the week view.
- **Book surgery:** the header button opens screen 2.
- **Utilisation period:** "The day/week shown" or "Last 30 days". **Planned OT time per theatre per day:** 6, 8 (default), 10, 12 or 24 hours.

**Rules and checks.**
- The board refreshes by itself whenever any booking changes.

### 2. Book surgery

**Where:** Clinical › Operation theatre › Book surgery · **Route:** `/ot/book` · **Used by:** OT coordinator, Doctor (`ot.bookings.manage`)

**Purpose.** Book an operation with its procedure, team and theatre time, or save it as a request for the OT coordinator to schedule.

**What it shows.**
- Subtitle: "Patient, procedure, team and theatre time. Double booking is checked before saving. Ctrl+S saves."
- A summary panel: Patient, Procedure, Side, Anaesthesia · priority, When.
- **Already booked that day:**
  - The day's bookings for the same theatre, surgeon or patient, each with the reason it is listed.
  - An overlap is highlighted with "The chosen time overlaps a booking — The same theatre, surgeon or patient cannot be booked twice at once. Change the time or the theatre."
  - Otherwise: "Nothing else is booked that day for this theatre, surgeon or patient."
- An unsaved draft on this computer is offered back: "An unsaved booking … was found on this computer."

**What you can do.**
- **Patient** (required): search by UHID, mobile number or name.
- **Procedure and team:**
  - **Planned procedure** (required): pick it from the service catalogue (name · code) or type it in words.
    - Picked from the catalogue, the hint says "From the service catalogue · ₹price. The procedure charge is posted when surgery is completed."
    - Otherwise the hint says "Type to search the service catalogue, or enter the procedure in words."
  - **Operative side** (required; there is no default): **No side (midline or not applicable)**, **Left**, **Right** or **Both sides (bilateral)**. Hint: "Side LEFT is read back at the WHO Time-out. Mark the site before surgery."
  - **Level or digit**: a spinal level, finger, toe or tooth. The surgeon then marks the site.
  - **Diagnosis**.
  - **Operating surgeon**: required when giving a slot now.
  - **Anaesthesia**: General anaesthesia (GA) (the default), Spinal, Epidural, Regional block, Local (given by the surgeon), Sedation or Topical (given by the surgeon).
  - **Anaesthetist**: required when giving a slot now, except for local or topical anaesthesia. Must be a different doctor from the surgeon.
  - **Assistant surgeons**: optional, up to 10.
  - **Assisting nurse / OT in-charge**: "A nurse or OT technician. Named in the OT register with their qualification and registration."
  - **Priority**: Elective, Urgent or Emergency. "Emergency cases are listed first everywhere."
  - **Preferred date**: shown only when saving without a slot. "The OT coordinator gives the slot."
  - **Notes for the OT team**: special equipment, implants to arrange, isolation, blood to reserve.
- **Theatre and time:**
  - The switch **Give a slot now** is on by default: "The slot is held for this patient, surgeon and anaesthetist."
  - With it on, these are required:
    - **Theatre**
    - **Date** (today or later)
    - **Start time** ("Hospital time (IST)")
    - **Expected duration (minutes)**: 15–1440 in 15-minute steps, with preset buttons from 30m to 4h

    The screen shows "From HH:MM to HH:MM (duration)".
  - With it off: "Saved as a request. The OT coordinator gives the slot later."
- **Book surgery** (with a slot) or **Save request** (also Ctrl+S): creates the booking and its booking number, then opens the surgery record.
  - With a slot, the toast reads "Surgery booked · *number* — The slot is protected against double booking."
  - Without one: "Surgery requested · *number* — The OT coordinator will give it a theatre and time."
- **Save as a request without a slot**: offered after a clash.
- **Cancel**: leaves the screen. Unsaved changes are asked about first.

**Rules and checks.**
- A missing side is refused: "Choose the operative side, or 'No side' for a midline procedure."
- **Clash on saving.** The screen shows "This slot clashes with another booking — Choose another time or theatre, or save it as a request and schedule it later." It lists each clash with its time and an **Open that booking** link:
  - theatre already booked
  - surgeon already operating
  - anaesthetist already allocated
  - patient already has a surgery
  - assisting surgeon or nurse already in another operation
- **Refused slots:**
  - a start more than an hour in the past
  - a slot longer than 24 hours
  - an inactive theatre
  - an inactive catalogue procedure
- **The theatre's own charges are not operations.** The procedure search leaves out theatre time, the surgeon's and anaesthetist's fees, implants and consumables. A booking that an older doctor's order made for one of them can be saved again only with the real operation as its procedure. Otherwise it is refused, for example: "Surgeon fee is not an operation: the operation theatre charges it with each operation, for the surgeon who operates."
- A patient who is in a bed has the booking joined to the current admission, so its charges go to the IP bill.

### 3. Surgeries

**Where:** Clinical › Operation theatre › Surgeries · **Route:** `/ot/bookings` · **Used by:** OT coordinator, Doctor, Nurse (`ot.read`)

**Purpose.** "Every booking with its WHO checklist progress."

**What it shows.**
- Columns:
  - When, theatre: date and time, "Prefers *date*" or "No slot yet", with the theatre under it
  - Patient (age/sex)
  - Procedure, surgeon: the procedure, with the side badge and the surgeon under it
  - Priority
  - WHO checklist: SI / TO / SO
  - Status: shows **In recovery** from the Sign-out until discharge from recovery; the billing badge under it
  - Booking number
- 25 rows per page; sort by When, Priority, Status or Booking.

**What you can do.**
- **Search** by patient name, UHID, mobile or booking number. Filter by **From**, **To**, **Status** and **Theatre**.
- Open a row to go to its surgery record.
- **Book surgery** opens screen 2.

**Rules and checks.**
- When nothing matches: "No surgery matches your search", or "No surgeries match these filters — Clear the dates or status to see more."
- The approvals inbox's **Find the surgery** link, for an implant correction, opens this list searched by the booking number (→ see 09-people-insights-admin.md, Approvals).

### 4. Surgery record

**Where:** opened from the OT calendar, Surgeries, the Today's surgeries tile or Implant trace · **Route:** `/ot/bookings/$id` · **Used by:** OT coordinator, Doctor, Nurse (`ot.read`); the permission each action needs is given with it

**Purpose.** Everything about one operation: plan, slot, consent, the day-of-surgery steps, counts, anaesthesia, recovery, operation note, materials and billing.

**What it shows.**
- The patient banner with clinical alerts, plus "Emergency surgery" and a consent warning when one applies: "Consent to the operation not recorded", "Patient refused consent to the operation" or "Patient withdrew consent to the operation".
- **Title:** the procedure.
- **Subtitle:** booking number · theatre (or "No theatre") · slot (or "prefers *date*" / "no slot yet") · anaesthesia.
- **Badges:** side, priority and status.
- **Banners:**
  - **Cancelled**, with the reason
  - "Postponed (n times) — *reason* The WHO checklist was reset; it is done again on the new day."
  - billing failed, with **Retry billing**
- **Seven tabs:** **Day of surgery**, **Counts**, **Anaesthesia**, **Recovery**, **Operation note**, **Implants and consumables**, **Details and billing**. The record opens on the step that is next to do.
- A booking that does not exist shows "This surgery booking was not found".
- A restricted (VIP) patient's record shows "Restricted record". Emergency access is given from the patient's profile (→ see 01-op-front-desk.md).
- The record updates live when someone else changes the case.

**What you can do** (header actions; all need `ot.bookings.manage`).
- **Schedule surgery** (when Waiting for a slot or Postponed). Opens the dialog "Schedule surgery".
  - Fields: theatre, date, start time and expected duration, with the "Already booked that day" preview.
  - If the team is incomplete: "Complete the surgical team first — … A slot is only given once the team is known. Close this and use Edit plan."
  - Buttons **Cancel** / **Schedule**. Toast "Surgery scheduled". A clash shows the clash alert.
- **Edit plan.** Opens the dialog "Edit surgical plan · the booked slot is re-checked for the new team", with the same procedure and team fields as Book surgery. **Preferred date** appears only when the case has no slot. Warnings appear when they apply:
  - **"The WHO checklist will be done again"**: the side, level or procedure changed after the WHO Sign-in. Saving voids the Sign-in and Time-out and tells the theatre team in-app. Only the operating surgeon or the anaesthetist of the case can save it.
  - **"Anaesthesia or priority changed after the Sign-in"**: again, only the case's surgeon or anaesthetist can save it. The checklist stands. If the anaesthesia changes to local or topical after a Sign-in done under an anaesthetist, the consent to anaesthesia is still needed.
  - A change of operating surgeon ends an emergency consent waiver.
  - **Reason for the change**: required when asked for.
  - Buttons **Save plan** / **Save and redo the checklist**. Toast "Surgical plan saved", or "Surgical plan saved: do the WHO checklist again".
- **More actions** menu:
  - **Move to another slot** (when Scheduled): the schedule dialog, titled "Move to another slot", with the button **Move surgery**. Toast "Surgery moved". It warns that an emergency consent waiver ends.
    - When WHO checks are already recorded for the slot, it also warns **The WHO checklist will be done again**: "Checks of the *WHO Sign-in and WHO Time-out* are recorded for this slot. Moving the operation to another theatre or start resets the WHO checklist and the time into theatre, because its checks are valid only for the slot they are done for. The pre-operative checklist is kept." The time into theatre is named only once it has been recorded.
  - **Postpone** (when Waiting for a slot, Scheduled or In pre-op): "Postpone this surgery?"
    - Dialog text: "The theatre slot is freed and the WHO checklist is reset, because its checks are valid only on the day they are done. The pre-operative checklist is kept."
    - Reason required (at least 3 characters; Ctrl+Enter confirms). Ready reasons: Patient not fit (PAC), Theatre time over-ran, Surgeon unavailable, Blood not arranged, Patient request.
    - Buttons **Go back** / **Postpone**. Toast "Surgery postponed — The slot is free again. Schedule it when a new date is agreed."
  - **Cancel surgery** (before surgery starts): "Cancel this surgery?"
    - Dialog text: "The booking is closed and cannot be scheduled again. Book a new surgery if it is needed later."
    - Reason required. Ready reasons: Surgery no longer needed, Patient declined surgery, Patient transferred, Booked by mistake.
    - The red **Cancel surgery** button confirms.

**Rules and checks.**
- **When the plan can change.** Only while Waiting for a slot, Scheduled, In pre-op or Postponed: "The surgical plan cannot be changed once surgery has started or the booking is closed." After the incision, what was found goes in the operation note.
- **Cancelling.** Not possible after the start: "A surgery that has started or is closed cannot be cancelled."
- **Postpone and cancel** give back implants and consumables recorded in pre-op: charges are withdrawn and store items return to stock. Both are refused if a bill holding one of those items is already final.
- **Audit.** Plan changes after the Sign-in, consent waivers and counts waivers are audited.
- **Unsaved work.** Leaving with unsaved changes asks first.

#### Tab: Day of surgery

On the left is a rail of eight steps. Each shows as done (with its time), **Next to do**, still to come, **Skipped**, or stopped (for a cancelled case). The chosen step's panel is on the right.

The consent panel (below) appears on the pre-op checklist step. It also appears on the Sign-in, Time-out and Start steps, until the incision, while consent is holding them up or has been waived.

#### Step: Theatre and time booked

*OT coordinator.*
- **With a slot:** shows Theatre, Starts, Ends and Booked time.
- **Without one:** shows the warning "Waiting for a theatre and time" or "Postponed — needs a new slot", with the reason and preferred date, and "The WHO checklist starts once the surgery is scheduled."
- Button **Schedule surgery** or **Move to another slot** (`ot.bookings.manage`).

#### Step: Pre-operative checklist

*Ward or pre-op nurse.*

The panel shows "n of m checked". Each item can be set to **Done**, **Not applicable** (only where allowed, with a reason) or **Not done yet**:
1. Informed consent for surgery and anaesthesia signed
2. Pre-anaesthesia check-up (PAC) done and patient declared fit
3. Nil-by-mouth (NPO) status confirmed and time of last intake recorded
4. Identity band on the patient matches the case sheet
5. Allergies checked and documented
6. Operative site marked by the operating surgeon. Not applicable is allowed, but not when a side or level is booked.
7. Investigations reviewed (CBC, coagulation, renal function, ECG, imaging as applicable)
8. Blood grouped, cross-matched and reserved. Not applicable is allowed.
9. Jewellery, dentures, hearing aids and prostheses removed. Not applicable is allowed.
10. Pre-medication / prophylactic antibiotic given as ordered. Not applicable is allowed.

- **Saving.** **Save checklist (n changes)** needs `ot.checklists.record` (Nurse, Doctor, OT coordinator). "Your name and the time are recorded against every item you change."
- **Without the permission:** "Only nurses, doctors and OT coordinators record the checklist. You can view it."
- **The consent item** can be **Done** only when consent is recorded or waived; ticking it is not enough.
- **The site-mark item.** When a side or level is booked, the surgeon marks the site and records it here from their own sign-in. Others cannot set it to **Done** (it needs `ot.surgery.perform`).
- **When it can be changed.** Editable while Waiting for a slot, Scheduled, In pre-op or Postponed; locked after the WHO Sign-in.
- **If someone else saved meanwhile:** "The checklist changed meanwhile — It has been reloaded…"
- The checklist is complete when every item is Done or Not applicable. The WHO Sign-in waits for it.

#### Step: Received in pre-op

*Pre-op holding area.*
- Instruction: "Confirm the identity band against the case sheet, then receive the patient into the pre-operative holding area."
- Button **Receive patient in pre-op** (`ot.checklists.record`). The status becomes **In pre-op**.
- Only a scheduled case can be received ("Schedule the surgery first." / "The patient has already been received.").
- The step is optional, but implants and consumables can only be recorded from In pre-op onwards. A case that is not received cannot record them before the incision.

#### Step: WHO Sign-in

*Before induction of anaesthesia.*

The panel starts with an identity box: patient, procedure, operative side or level, team and anaesthesia. Then come the items, each ticked, or marked **Not applicable to this patient** with a reason where that is allowed:
- Patient has confirmed identity, site, procedure and consent
- Site marked. Not applicable is allowed. When a side or level is booked, this needs the site mark recorded on the pre-op checklist.
- Anaesthesia machine and medication check complete
- Pulse oximeter on the patient and functioning
- Known allergy reviewed
- Difficult airway / aspiration risk assessed
- Risk of >500 ml blood loss (7 ml/kg in children) assessed

How it is confirmed:
- Footer: "Read each item aloud with the team. Confirmed items cannot be withdrawn…"
- Button **Confirm n items**, or **Confirm and complete WHO Sign-in** (`ot.checklists.record`).
- When complete, the panel shows "… complete — Completed at … and locked. Items cannot be changed."
- The Sign-in time is the wheels-in time used for theatre-time billing and utilisation.

When it is allowed:
- The case must be Scheduled or In pre-op: "Schedule the surgery first. The checklist is done on the day of surgery."
- The pre-op checklist must be complete, and consent must hold.
- While something is missing, the panel shows "Not yet — *reason*".

After an earlier Sign-in was voided by a change of side, level or procedure, a banner shows "Checklist voided: before → after — Changed by … : reason". The Sign-in must be done again, with the site marked again, before the incision.

#### Step: WHO Time-out

*Before skin incision.* It needs the Sign-in complete and consent. Items:
- All team members introduced by name and role
- Surgeon, anaesthetist and nurse confirm patient, site and procedure
- Surgeon reviews critical steps, expected duration and anticipated blood loss
- Anaesthesia team reviews patient-specific concerns
- Nursing team confirms sterility (including indicator results) and equipment
- Antibiotic prophylaxis given within the last 60 minutes. Not applicable is allowed.
- Essential imaging displayed. Not applicable is allowed.

#### Step: Surgery started

*Knife to skin.*
- Button **Start surgery (incision now)** (`ot.surgery.perform`). Others see "The operating surgeon records the start of surgery."
- Confirmation: "Start surgery now? … The incision time is recorded as now and cannot be changed."
- Toast "Surgery started — Incision time recorded." The step then shows "Incision at … · n ago", and the status becomes **In surgery**.
- Until the Sign-in and Time-out are complete and consent holds, the step shows "Surgery cannot start yet". The message reads "Surgery cannot start until the WHO Sign-in and WHO Time-out are complete.", or names the missing consent.

#### Step: WHO Sign-out

*Before the patient leaves the theatre.* Only while In surgery: "The Sign-out is done at the end of surgery, after it has started." Items:
- Name of the procedure recorded
- Instrument, sponge and needle counts are correct:
  - "Confirmed from the counts recorded with a second member of staff…"
  - It can be confirmed only when the counts tally (see **Counts**).
  - If counts are required and none were recorded: "Counts are required for this procedure — … Only the operating surgeon, signed in as themselves, may go ahead without them, with a clinical reason of at least 10 characters: it is audited and kept on the checklist." The record then shows "Signed out without counts on the operating surgeon's clinical reason (name); audited."
  - Marking it not applicable without that reason is possible only for procedures ticked **Needs no swab, needle or instrument counts** in the service master (→ see 09-people-insights-admin.md, Hospital setup › Services).
- Specimens labelled (labels read aloud, including patient name). Not applicable is allowed.
- Equipment problems identified and addressed
- Key concerns for recovery and management reviewed

The Sign-out closes the counts, and from then on the case shows as **In recovery**.

#### Step: Patient out of theatre

*Surgery complete.*
- Button **Complete surgery (patient out)** (`ot.surgery.perform`). Others see "The operating surgeon completes the surgery."
- Confirmation: "Complete this surgery? The WHO Sign-out is complete. Wheels-out time is recorded as now and the OT charges are posted to the patient's bill."
- The message afterwards says what happened to the OT charges:
  - posted: "Surgery completed — OT charges were posted to the bill.";
  - none due: "Surgery completed — No OT charges were due for this booking.";
  - posting failed: "Surgery completed, but the OT charges were not posted", with the reason and "The surgery is recorded." It then says "Use Retry billing on this record" (to staff with `ot.bookings.manage`) or "The OT desk retries billing from this record", and ends "when billing is available again; nothing is billed twice.";
  - the record could not be read back: "Surgery completed — Check Details and billing to see whether the OT charges were posted."
- Afterwards the step shows Out of theatre, Time in theatre and Surgery (incision to end).
- It needs the case In surgery with the Sign-out done: "Surgery cannot be completed until the WHO Sign-out is complete."
- Completing also records the operation as a procedure on the patient's clinical record.
- The surgery is completed even when billing fails. The record then shows the **Billing failed** banner with **Retry billing**.

#### Consent panel (shown on the steps above)

**"Consent to the operation"** lists each consent the case needs, with:
- its state: Recorded, Not recorded, Recorded before this booking, Withdrawn, Refused, Not needed, or Relied on by another operation
- its time
- "Recorded by X; signed form attached" (or "no signed form attached")

**When consent is missing:**
- A refusal given before the booking shows the warning "Refused before this operation was booked".
- The blocking banner reads: "Consent not recorded — Record the patient's consent under the patient's consents at the front office. "Consent signed", the WHO Sign-in and Time-out and the incision wait for it." There are matching titles for a refusal or a withdrawal.
- Once the front office has recorded it (→ see 01-op-front-desk.md), press **Check again**.

**Going ahead in an emergency:**
- **Go ahead without consent (emergency)** is shown to the operating surgeon of an Emergency booking: "Only when the operation cannot wait and no one can consent for the patient."
- The form shows the emergency doctrine warning and asks for:
  - **Why the operation cannot wait for consent**: required, at least 10 characters
  - a second doctor (**Agreed by**), who types their own user name and password at the same screen. Nothing is signed in, and the password is not kept.
- Buttons **Go back** / **Go ahead without consent**. Toast "Going ahead without consent — Recorded with your name, the second doctor's and the reason."
- The banner afterwards: "Going ahead without consent (emergency) — Waived by the operating surgeon X on …, Y agreeing at the surgeon's screen. Reason: …"

**Rules for the waiver:**
- Only while consent is not recorded, and the case is Waiting for a slot, Scheduled or In pre-op.
- Never over a refusal or a withdrawal. An emergency does not override them; record the new consent at the front office.
- The priority must be Emergency: "Only an emergency operation goes ahead without the patient's consent. Record the consent at the front office, or mark the booking an emergency if it is one."
- The signed-in user must be the operating surgeon.
- The waiver ends on postponement, on a move to another slot, or on a change of surgeon. It is audited as critical.

#### Tab: Counts

**Tally table.**
- Columns: What (Swabs, Needles, Instruments) / Initial / Added / Expected back / Final / Tallies.
- When empty: "Nothing counted yet. Record the initial count of each category before the incision."

**Record a count** (`ot.checklists.record`):
- **What is counted**.
- **Count**: Initial count, Added during the operation, or Final count.
- **How many were counted** (or **added**): 0–9999, and at least 1 for an addition.
- A witness: "Second member of the team (scrub or circulating nurse), at this screen". They type their own user name and password, and confirm one count only.
- Button **Record the count**.

**Log:** Time, What, Count, Number, Counted by, Witnessed by.

**When a count does not tally:**
- A final count that does not tally opens a discrepancy. The banner reads "A count did not tally — The WHO Sign-out waits until it is settled…", and a card shows "*Category*: n counted, m expected".
- To settle it, choose the outcome: **Found**, **X-ray taken: no retained item**, or **Retained item: report a never event**.
- Required fields:
  - **Where it was found** or **What was done**
  - **X-ray result**, for the X-ray outcome
  - **Harm to the patient**, for a retained item: Near miss, No harm, Mild, Moderate, Severe harm or Death
- Buttons **Settle the count** / **Report and settle**.
- A retained item is raised in the incident register as a sentinel never event, and the quality team is alerted. Toast "Count settled; incident *no* raised for the quality team" (→ see 08-support-and-quality.md, incidents).

**Rules:**
- Counts are recorded on the day of surgery (Scheduled, In pre-op or In surgery) until the Sign-out: "The counts closed with the WHO Sign-out."
- For "counts are correct" at the Sign-out:
  - something must have been counted
  - every category counted at the start must have been counted again at the end
  - no discrepancy may be open
- Once that Sign-out item is answered, no more counts can be added.
- Without the permission: "Only the theatre's nurses and doctors record counts. You can view them."

#### Tab: Anaesthesia

Written by the anaesthetist (`ot.anaesthesia.record`, Doctor). Not kept for cases Waiting for a slot or Cancelled: "The anaesthesia record is kept for scheduled surgeries."

**Fields:**
- **ASA physical status**: I–VI, each with its description ("Needed before signing.")
- **Emergency surgery (ASA 'E')**
- **Technique**
- **Airway**: None (spontaneous breathing), Face mask, Supraglottic airway (LMA / i-gel), Endotracheal tube, or Tracheostomy
- **Anaesthesia started** / **Anaesthesia ended**: the end must be after the start
- **Airway details**: Mallampati, tube size, Cormack–Lehane grade, attempts
- **Drugs given**: Time, Drug, Dose, Route (IV by default); **Add drug**
- **Fluids and blood**: Time, Fluid, Volume (1–10,000 ml); **Add fluid**
- **Estimated blood loss (ml)** and **Urine output (ml)**: 0–20,000
- **Complications**
- **Recovery and handover notes**

**Intra-operative vitals** ("Chart every 5–15 minutes. Late entries are placed in time order."):
- Time: not in the future.
- Values: heart rate 20–250, systolic 40–300, diastolic 20–200, SpO₂ 40–100, EtCO₂ 0–150, temperature 30–45 °C, respiratory rate 0–80. At least one value is needed.
- **Add reading**. A trend chart and a table show the readings.

**Saving and signing:**
- **Save draft** (Ctrl+S).
- **Sign and lock** needs the ASA grade. Confirmation: "Sign the anaesthesia record? … locked. Check the drugs, fluids and vitals first — nothing can be changed after signing."
- After signing the record shows "Signed and locked", and readings can no longer be added.
- Others see "Draft in progress by the anaesthetist." or "Not started yet." and "Only the anaesthetist writes this record."
- An unsaved draft on this computer is offered back.

#### Tab: Recovery

**Before the patient arrives:**
- Before the Sign-out: "The patient comes to recovery after the WHO Sign-out."
- Signed out, but no recovery record (the patient left recovery before it was kept here): "No recovery record: the patient left recovery before it was kept here."

**Receive in recovery** (`ot.checklists.record`):
- **Airway**
- **Oxygen**: Room air, Nasal cannula, Face mask (the default), Venturi mask or Non-rebreather mask
- **Litres per minute**
- **Systolic before anaesthesia (mmHg)**: if left empty, the first systolic on the anaesthesia chart is used

The receiving nurse and the time are recorded. Others see "Waiting for the recovery nurse to receive the patient."

**Details:** Time in, Received by, Airway, Oxygen, Systolic before anaesthesia, Time out.

**Handover from the anaesthetist:**
- Enter the **Handover notes**.
- The anaesthetist presses **Record my handover**.
- Anyone else records it with the anaesthetist confirming at the same screen ("The anaesthetist, at this screen"), then presses **Record the handover**.
- If the surgeon gave the anaesthetic, no handover is needed before the discharge.

**Observations** ("Chart them every 5 minutes at first, then every 15."):
- Pulse, BP, SpO₂ (with **On oxygen**), respiration and temperature
- Consciousness: Alert, fully awake / Rouses to voice / Responds to pain only / Unresponsive
- Breathing: Breathes deeply and coughs / Shallow or laboured / Apnoeic
- Limbs (0–4), pain (0–10)
- PONV: None / Nausea / Vomiting

Button **Record observations**. The table shows who recorded each set.

**Modified Aldrete score** ("9 or more of 10 to go back to the ward; ICU or HDU at any score"):
- Points for Activity, Respiration, Circulation, Consciousness and O₂ saturation.
- Worked out from observations no more than 15 minutes old. "Missing: …" lists any sign not recorded.
- Warning: "Not yet fit for the ward on the score".

**Discharge from recovery:**
- Choose **To**: Ward, ICU or HDU. Then press **Discharge to the …**.
- It needs the surgery completed and the handover recorded.
- The ward needs a score of 9 or more.
- **Anaesthetist's override** (`ot.anaesthesia.record`): **Reason** is required; then **Send to the ward below the score**. The override is audited.
- The banner afterwards: "Discharged to the X at … — By Y, modified Aldrete score n of 10. Override by Z: reason".

The ward has the patient back only once recovery discharges them. Until then the stay cannot be discharged (→ see 03-inpatient.md).

#### Tab: Operation note

Written by the operating surgeon (`ot.surgery.perform`) once surgery has started: "The operation note is written once surgery has started."

**Fields:**
- **Pre-operative diagnosis**: filled in from the booking
- **Post-operative diagnosis**
- **Procedure performed**: required; filled in with the procedure and side
- **Findings**
- **Procedure details**
- **Specimens**: Specimen, Sent to (Histopathology, Microbiology, Cytology, Frozen section, Other) and Label; up to 30; **Add specimen**
- **Drains**
- **Estimated blood loss (ml)**
- **Complications**
- **Post-operative orders** ("Orders for recovery and the ward"). **Insert order headings** adds: Monitoring, Position, IV fluids, Analgesia, Antibiotics, Diet, Drains / catheter, Investigations, Call the surgeon if.

**Saving, signing and printing:**
- **Save draft** (Ctrl+S).
- **Sign and lock**, after the confirmation "Sign the operation note?"
- **Print draft** or **Print**: an A4 note.
  - It has a header block (patient, UHID, booking, theatre, times, surgeon, anaesthetist, side), then the diagnoses, procedure, findings, details, specimens table, drains, blood loss, complications and boxed post-operative orders.
  - Footer: "Signed by … on …", or "DRAFT — NOT SIGNED".
- The footer on screen says "Signing locks the note. The post-op orders are not sent to the nursing station: recovery and the ward read them on this record or the printed note."
- Others see the note, or "The operating surgeon has not written the operation note yet."
- An unsaved draft on this computer is offered back.

#### Tab: Implants and consumables

"Items from the OT store are issued from its stock. Everything is billed at the actual price as soon as it is recorded." Items can be recorded from In pre-op until the surgery is completed: "Implants and consumables are recorded from pre-op (after the patient is received) until the surgery is completed."

**Table:**
- Type
- Item: brand · manufacturer · specification, and "From OT store" or "Consignment / patient-supplied"
- Lot / serial, Expiry, Qty, Amount, Recorded, Billing
- A Total row

**Record item** (`ot.materials.record`: Nurse, OT coordinator, Doctor) opens the dialog "Record implant or consumable":
- **Type**: implant or consumable.
- **Where it came from**: one of two paths.
  - **OT store (issued from stock):**
    - **Item from the OT store**: scan or type. Only items in stock can be issued; out-of-stock items are greyed out.
    - **Batch**: the earliest-expiring batch is chosen for you. "Pick the lot printed on the pack you are using."
    - The manufacturer comes from the item master.
  - **Consignment or patient-supplied:**
    - **Item** (required)
    - **Brand** and **MRP on the pack (₹ a unit)**: required for an implant
    - **Specification**
    - **NPPA ceiling price (₹ a unit, with GST)**: implants only
    - **Manufacturer or importer**: required for an implant
- **Expiry date**: never in the past (an expired item "must not be used").
- **Lot / batch number** and **Serial number**: an implant needs one of them, "needed for device recalls".
- **Quantity**: 1–1000, with a warning when stock is short.
- **Price per unit (₹)**: no more than the MRP or the NPPA ceiling. The dialog shows the **Amount billed**.
- Buttons **Issue, record and bill** (store item) or **Record and bill**.
  - On success the toast reads "… recorded — ₹x added to the bill and issued from the OT store".
  - If billing failed: "Billing failed; it can be retried."
- **Store problems** that stop it:
  - "No OT store is set up — Ask the stores team to set one up under Inventory → Stores…"
  - "More than one OT store is active"
  - "The OT store could not issue this item…", with next steps

  → see 07-pharmacy-stores-and-finance.md for the stores.

**Remove and withdraw charge** (before the incision only): "Use this only for an item recorded by mistake…". The charge is withdrawn, and a store item goes back into OT store stock.

**Correct** (after the incision, lines are corrected, not removed). Opens "Correct *item*":
- Fields: Lot or batch, Serial number, Expiry date, Quantity (0 = not used) and **Reason**.
- Button **Ask for approval**. Toast "Correction asked for — The OT in-charge approves it; the line stays as it is until then."
- The OT in-charge (`ot.materials.approve`, OT coordinator) decides it in the approvals inbox, and is never the person who asked (→ see 09-people-insights-admin.md, Approvals).
- Badges on the line:
  - "Correction waiting for the OT in-charge: …"
  - "Corrected: replaced by the line below · reason (approved by X)"
  - "Corrected: not used"
  - "Corrected line"
- If the charge is already on a final bill, the approval fails and a credit note is asked for (→ see 07-pharmacy-stores-and-finance.md).

**Retry billing** (`ot.bookings.manage`) appears on the banner "n items could not be billed — … retry when billing is available."

#### Tab: Details and billing

**Booking details:**
- Booking number, Procedure, Procedure code, Operative side, Level or digit, Diagnosis
- Operating surgeon, Assistants (shown as a number), Anaesthetist, Assisting nurse / OT in-charge, Anaesthesia
- Theatre, Slot, Preferred date

**Times:** Received in pre-op, In theatre (Sign-in), Incision, Out of theatre, Time in theatre, Out of recovery (with the time and where to).

**Other rows:**
- The consent summary.
- **Origin**: "From a doctor's order" or "Booked at the OT desk".
- **Encounter**: "In-patient (charges go to the IP bill)" or "Out-patient / day care visit". It is blank when the booking has neither.
- Notes for the OT team.

**Billing:**
- The section reads "Theatre time, procedure, surgeon and anaesthetist fees are posted when surgery is completed."
- It shows the charge status: Not billed yet, Billed, Billing failed or Charge withdrawn.
- If posting failed: "The charge could not be posted to the bill — *error*. The clinical record is saved. Retry when billing is available again; nothing is billed twice."
- **Retry billing** (`ot.bookings.manage`) ends with the toast "Charges posted to the bill" or "Billing is still not available".

### 5. Theatres

**Where:** Clinical › Operation theatre › Theatres · **Route:** `/ot/theatres` · **Used by:** OT coordinator, Doctor, Nurse (`ot.read`); adding and editing: OT coordinator (`ot.theatres.manage`)

**Purpose.** "Rooms that take bookings, with their type and major equipment (used when choosing a theatre)."

**What it shows.** Columns:
- Code, Name, Type, Location
- Equipment: the first four, then "+n more"
- Order
- Status: Active or Inactive

**What you can do.**
- **Add theatre**, or click a row (`ot.theatres.manage`). A drawer opens with:
  - **Code**: required; up to 16 letters, digits or hyphens, saved in capitals (for example OT-1)
  - **Name**: required
  - **Type**: Major, Minor, Cardiac, Orthopaedic or Emergency
  - **Location**: "Block, floor"
  - **Major equipment**: one item per line
  - **Order on the board**
  - **Takes new bookings**: "Inactive theatres keep their history but cannot be booked."

  Toasts: "Theatre added" or "Theatre saved".

**Rules and checks.**
- The type sets the theatre-time rate: a Minor theatre bills the minor hourly rate, and every other type the major rate.
- An inactive theatre cannot be given new slots.

### 6. Implant trace

**Where:** Clinical › Operation theatre › Implant trace · **Route:** `/ot/implants` · **Used by:** OT coordinator (`ot.theatres.manage`)

**Purpose.** "For a manufacturer recall: find every patient who received an implant from a lot, or a single device by serial number."

**What it shows.**
- Banner: "Results identify patients. Every search is recorded in the audit log with your name."
- Results: Patient and UHID, Mobile, Implant · manufacturer, Lot / serial, Surgery (booking number), Implanted.
- When nothing is found: "No patient received this implant — … Lot and serial numbers are matched exactly."

**What you can do.**
- **Trace**: enter a **Lot / batch number**, a **Serial number**, or both.
- Open a row to go to that surgery's record; its **Implants and consumables** tab shows the line.

**Rules and checks.**
- Matches are exact.
- The mobile number is masked, and a restricted patient's name shows as initials.
- Every search is audited.

### 7. CSSD overview

**Where:** Support services › CSSD › Overview · **Route:** `/cssd` · **Used by:** CSSD technician, Nurse, OT coordinator, Quality manager (`cssd.read`)

**Purpose.** The "Central sterile supply" dashboard for a period.

**What it shows.**
- **From** / **To**: the last 30 days by default, up to a year.
- Cards, each opening its list:
  - **Loads** (n released)
  - **Failed loads** (rate and count)
  - **Biological indicators to read**
  - **Packs issued**
  - **Open requests**
  - **Count differences** (soiled receipts)
  - **Open recalls**
  - **Expiring in 2 days** ("Issue these first")
- **Loads by method**: passed and failed loads for each method.
- **Sterile stock by set** ("Packs on the shelf that are within their sterile date"):
  - Columns: Set, On shelf (red at 0), Expiring soon.
  - A row opens Sterile stock for that set.
  - When empty: "No sets set up — Add instrument sets and their count sheets first."

**What you can do.**
- **Requests** (`cssd.requests`): opens CSSD requests.
- **Issue packs** (`cssd.process`): opens Issue packs.

### 8. CSSD requests

**Where:** Support services › CSSD › Requests · **Route:** `/cssd/requests` · **Used by:** Nurse, OT coordinator, CSSD technician (`cssd.requests`); issuing: CSSD technician (`cssd.process`); viewing: Quality manager (`cssd.read`)

**Purpose.** Departments ask CSSD for sterile sets, and CSSD issues packs against the request.

**What it shows.**
- Subtitle: "Open requests: urgent first, then oldest", or "All requests".
- Filters: **Department**, **Status** (Open, Partly issued, Issued, Cancelled), **Include closed**.
- Columns:
  - Request: number, with an **Urgent** badge
  - Department: who asked, and how long ago
  - Sets: name × quantity, and "(n issued)"
  - Needed by
  - Status: with the cancel reason
- When empty: "Departments request sterile sets here; CSSD sees them immediately."

**What you can do.**
- **Request sets** opens "Request sterile sets":
  - **For department**: required; remembered on this computer
  - **Sets**: each set shows how many are on the shelf; quantity 1–50; **Add another set**
  - **Needed by**: "Leave blank if not time-bound"
  - **Priority**: Routine, or **Urgent (alerts CSSD)**
  - **Notes**: for example the list and theatre

  **Send request**. The toast reads "Request *no* sent to CSSD", with "CSSD has been alerted." for an urgent one.
- **Issue** (CSSD): opens Issue packs with the request and department filled in.
- **Cancel**: reason required. "CSSD stops preparing the sets for this request." Toast "Request cancelled".

**Rules and checks.**
- Only Open or Partly issued requests can be issued against or cancelled. Packs already issued stay issued.
- Each pack issued counts towards its set's line until that line is filled.

### 9. Soiled receipt

**Where:** Support services › CSSD › Soiled receipt · **Route:** `/cssd/receipts` · **Used by:** CSSD technician to receive (`cssd.process`); Nurse, OT coordinator, Quality manager to view (`cssd.read`)

**Purpose.** Receive used trays from the OT and wards, and count every instrument against the set's count sheet.

**What it shows.**
- "Used trays received" between **From** and **To** (the last 7 days by default). Switch **Only with count differences**.
- Columns:
  - Received
  - From: department; handed over by → received by
  - Trays: set: received/expected, with any differences in red
  - Count: **Differences** or **Complete**

**What you can do.**
- **Receive trays** opens "Receive soiled trays":
  - **From department** (required) and **Handed over by**.
  - **Add a tray**: choose the instrument set, once for each tray. For each tray:
    - **Returned pack (links the return to its issue)**: optional; lists the department's issued packs
    - the count sheet: Instrument, Expected, **Received** and **Damaged**
    - **Instrument not on the sheet**: adds an extra, named line
  - **Notes**.
  - Press **Receive trays**, or **Receive with differences** when counts differ.
    - All counted: "Trays received — All instruments accounted for."
    - With differences: "Received with count differences — The recall team has been alerted."

**Rules and checks.**
- An instrument not counted counts as not received, so a tray never passes by omission.
- Damaged pieces are part of the received count, and extra instruments need a name.
- When counts differ, the dialog warns: "Recount before saving. If an instrument is really missing after surgery, inform the OT in charge now: it may be retained in a patient."
- A count difference alerts the recall team (`cssd.recalls`).

### 10. Wash cycles

**Where:** Support services › CSSD › Wash cycles · **Route:** `/cssd/washes` · **Used by:** CSSD technician (`cssd.process`); Nurse, OT coordinator, Quality manager to view (`cssd.read`)

**Purpose.** Record each washer-disinfector cycle: "Trays are washed and disinfected here before they are packed for the sterilizer."

**What it shows.**
- Newest first.
- **Find** by cycle number or washer. **Status**: In the washer, Passed or Failed.
- Columns: Cycle, Washer (trays · programme), Started, A0, Status (with the failure reason).
- 25 rows per page.

**What you can do.**
- **New wash cycle**:
  - **Washer-disinfector**: required; remembered on this computer
  - **Programme**
  - **Trays in this cycle**: a set and its number of trays, at most 200 in all
  - **Operator**
  - **Notes**

  The cycle gets its number and opens. Toast "Wash cycle *no* started — Record the result from the printout when it ends."
- Open a row to go to the wash cycle record.

### 11. Wash cycle (record)

**Where:** opened from Wash cycles · **Route:** `/cssd/washes/$washId` · **Used by:** CSSD technician (`cssd.process`); others with `cssd.read` to view

**Purpose.** One wash cycle's result, and the packs made from its trays.

**What it shows.**
- **Cycle record**: Status, Started (and by whom), Completed, Disinfection, A0 ("at least 3000 needed"), Inspection (Clean or Not clean), Notes.
- **Trays washed**: Set, Trays.
- **Packs made from these trays** ("The sterilizer loads that named this wash cycle"): Pack, Set, Sterilizer load, Status.
- A failed cycle shows: "Wash cycle failed — *reason* Wash the trays again in a new cycle before packing them."

**What you can do** (while **In the washer**; `cssd.process`).
- **Record result** opens "Record wash cycle *no*" ("Disinfection must reach A0 3000, for example 90 °C held for 5 minutes"):
  - **Disinfection temperature (°C)**: 20–100
  - **Held for (minutes)**: 0–120
  - **Inspection of the trays**: **Clean**, or **Not clean (soil or residue left)**

  The dialog works out the A0 as you type ("A0 n reaches 3000", or "A0 n is below 3000 — The cycle fails…"). The button reads **Record result**, or turns red as **Record as failed**. Toasts: "Wash cycle *no* passed — The trays can be packed and loaded." or "Wash cycle *no* failed".
- **Abort**: reason required. "The cycle fails and its trays are washed again in a new cycle."

**Rules and checks.**
- The cycle passes only at A0 3000 or more with the trays clean.
- A sterilizer load can name, for each set, the passed wash cycle its trays came from. Each tray washed makes one pack.

### 12. Sterilizer loads

**Where:** Support services › CSSD › Sterilizer loads · **Route:** `/cssd/loads` · **Used by:** CSSD technician (`cssd.process`, `cssd.release`); Nurse, OT coordinator, Quality manager to view (`cssd.read`)

**Purpose.** "Open a load to record the cycle, indicators and release."

**What it shows.**
- Red banners for a sterilizer that is out of use, or that has "no passed BI test cycle on record".
- Filters:
  - **Find**: cycle number or sterilizer
  - **Status**: Loaded (not started), Running, Cycle complete, Released or Failed
  - **Method**: Steam (autoclave), Ethylene oxide (ETO) or Hydrogen peroxide plasma
  - **Biological indicator to read**
- Columns:
  - Cycle, with badges **Implants**, **BI test cycle**, **Released early** and **Look-back recall**
  - Sterilizer (method · packs)
  - Loaded
  - Indicators (CI, BI)
  - Status

**What you can do.**
- **New load** (`cssd.process`) opens "New sterilizer load":
  - **Sterilizer**: required; remembered on this computer.
  - **Programme / cycle**.
  - **Method**, with its validated range:
    - steam: 121 °C for 15 min, 126 °C for 10 min or 134 °C for 3 min, never above 138 °C
    - ethylene oxide: 37–63 °C for at least 60 minutes
    - plasma: 40–60 °C for at least 24 minutes
  - **BI test cycle with no packs (an empty chamber with a biological indicator)**.
  - **Sets in this load**: the set, the **Wash cycle** of the set (optional) and the number of packs; at most 200. The sets must match the method.
  - **Load contains implants**: switched on, and locked on, when an implant set is in the load ("released once its biological indicator passes").
  - **Biological indicator in this load**: always on, with a Class 5 integrator, for an implant load.
  - **Operator** and **Notes**.

  Press **Create load (n packs)**, or **Create BI test cycle**. Packs are numbered `<cycle>-001` onwards. Toast "Load *no* created — n packs numbered. Print the labels before sealing."
- Open a row to go to the load record.

**Rules and checks** (the dialog warns before saving).
- **New sterilizer** (a name no load has used yet): only an empty BI test cycle may run in it until one passes. If it is a sterilizer already in use, check the spelling of its name.
- **Sterilizer out of use** after a failed BI: it takes only empty BI test cycles until enough of them pass in a row.
- **"No BI test on *sterilizer* for this load"**: the sterilizer has had no BI test cycle today (or within the hospital's interval). Put a BI in this load, or it will be held after the cycle until it is released early on a clinical reason.
- A sterilizer runs one cycle at a time.

### 13. Sterilizer load (record)

**Where:** opened from Sterilizer loads, Recalls or the CSSD overview · **Route:** `/cssd/loads/$loadId` · **Used by:** CSSD technician (`cssd.process`; release and BI need `cssd.release`); others with `cssd.read` to view

**Purpose.** Run, record, release or abort one load, and see where its packs went.

**What it shows.**
- Title "Load *no*". Subtitle: sterilizer · method · programme · number of packs, or "BI test cycle (no packs)".
- **Cycle record**:
  - Status, Loaded (and by whom), Started, Completed
  - Temperature, Exposure, Pressure
  - Indicators: Chemical and Biological
  - Biological read: time and lot
  - Released: time and by whom
  - Implants, Biological indicator in the load, Class 5 integrator
  - Sterilizer's last BI test
  - Notes
- **Hold banners** on a completed load:
  - "Held: implant load waiting for its biological indicator"
  - "Held: no current biological indicator test on this sterilizer"
  - "Never to be released: a later biological indicator of this sterilizer failed"
- **Failure banners**:
  - "Load failed"
  - or a recall: this load failed after release, its BI failed, or it is in the look-back of another load. The look-back banner has **Open load *no***.
- **Early release banner**: "Released early, before its biological indicator result" or "… with the sterilizer's BI test overdue".
- Tab **Packs (n)**: Pack, Set, Washed in, Use by, Status.
- Tab **Where the packs went**:
  - Cards: Issues of this load (or "Issues in this recall"), Flagged for recall, Acknowledged (x/y), **Patients exposed** ("For infection-control review"), Shelf packs withdrawn.
  - For a look-back: the loads it took in (Load, Ran, In the recall, Packs withdrawn).
  - Each issue: Pack, Department, Used on (the patient), Status, Recall.

**What you can do.**
- **Print pack labels**: one 50 × 25 mm label per pack, without a print dialog. Each label has the set name, the pack number as a barcode (scanned at issue and at use), the method and the use-by date. Until the load is released the label says it is not yet released.
- **Start cycle** (when Loaded; `cssd.process`). It is refused:
  - while the sterilizer is out of use or not yet qualified (except for a BI test cycle)
  - while the sterilizer is running another cycle
- **Record cycle result** (when Running):
  - Fields: **Temperature (°C)**, **Exposure (minutes)**, **Pressure (kPa)**, **Chemical indicator** (**Passed (colour changed)** or **Failed**) and **Class 5 integrator** (None in this load / Integrator passed / Integrator failed).
  - The dialog says "These parameters fail the load" or "Within the validated range."
  - Out-of-range values or a failed indicator fail the load at once: "Load *no* failed — Send the packs back for reprocessing."
  - Otherwise: "Cycle *no* complete — Ready to release.", or "… Read its biological indicator once it has incubated."
- **Release packs** (when Cycle complete; `cssd.release`):
  - Confirmation: "Release load *no*? The n packs go on the shelf, dated today plus each set's shelf life. The chemical indicator passed and the parameters are within range."
  - Toast: "Load *no* released — n packs are on the shelf. Reprint labels to show the use-by date."
  - Not available while the load is held.
- **Release early** (on the hold banner, where allowed; `cssd.release`):
  - **Clinical reason** is required, at least 10 characters.
  - An implant load can go out early only with its BI in the load and a passed Class 5 integrator. A load in a look-back never can.
  - Toast: "Load *no* released early — Record the patient each pack is used on: if a biological indicator fails, the recall names them."
  - Audited.
- **Biological indicator** (`cssd.release`; while the BI of a completed or released load is pending):
  - Fields: **Result** (**Passed (no growth)** or **Failed (growth)**) and **Indicator lot**.
  - A failure warns "This starts a recall" (released load) or "The load will fail". It also warns that every load run on the sterilizer since its last passing BI is recalled with it, and that the sterilizer takes only BI test cycles until one passes.
- **Abort** (when Loaded, Running or Cycle complete; `cssd.process`): reason required (for example a power failure or a door seal fault). "The load fails and its packs go back for reprocessing."

**Rules and checks.**
- **Implant loads** are released only once their BI passes, or by early release as above.
- **Loads without their own BI** are released only if the sterilizer had a valid BI test cycle, not failed, on the load's day or within the hospital's interval. Otherwise they are held.
- **A failed BI** recalls, in one step, every load of that sterilizer since its last passing BI:
  - released loads are failed, and their packs recalled from the shelf and the wards
  - loads not yet released are failed

  The sterilizer goes out of use until empty BI test cycles pass, and one critical alert goes to the recall team (`cssd.recalls`).
- **An unread BI** stops counting once it is past the maximum incubation time (48 hours by default), and the release team is told to read it.

### 14. Sterile stock

**Where:** Support services › CSSD › Sterile stock · **Route:** `/cssd/packs` · **Used by:** CSSD technician, Nurse, OT coordinator, Quality manager (`cssd.read`)

**Purpose.** The packs on the shelf, soonest expiry first, and packs in other states.

**What it shows.**
- Filters:
  - **Set**
  - **Status**: On shelf by default; also In sterilizer, Issued, Returned soiled, Recalled and Reprocess
  - **Expiring within 2 days**
- Columns:
  - Pack, Set, Cycle
  - Use by: marked "Expired: reprocess", or "Last day" / "n days left" when within 2 days
  - Status
- When empty: "Packs appear here when a sterilizer load is released."

**What you can do.**
- **Issue packs** (`cssd.process`): opens screen 15.

**Rules and checks.**
- The use-by date is the release date plus the set's **Sterile for (days)**.
- An expired pack cannot be issued; send it for reprocessing.

### 15. Issue packs

**Where:** Support services › CSSD › Issue packs · **Route:** `/cssd/issue` · **Used by:** CSSD technician (`cssd.process`)

**Purpose.** "Scan each pack label, or pick the soonest-expiring packs. Expired and recalled packs cannot be issued."

**What it shows.**
- Sections:
  - **To**
  - **Request *no***: shown when a request is chosen; each set line with what is still outstanding
  - **Scan packs**
  - **Or pick from the shelf**: soonest expiry first; Pack, Set, Use by
  - **Issue (n packs)**: the packs chosen, grouped by set
- Without `cssd.process`: "Only CSSD staff issue packs — Request sterile sets from the Requests page; CSSD issues them to your department."

**What you can do.**
- Fill in **Department** (required), **Against request** (optional; lists that department's open requests) and **Received by** (the person collecting).
- **Pack number**: scan the label, or type the number, then press Enter. A pack is refused with one of:
  - "Pack *no* is not on the shelf (not released, already issued or recalled)."
  - "Pack *no* expired on *date*. Send it for reprocessing."
  - "Pack *no* is already in this issue."
- **Add n soonest-expiring** on a request line. The line shows "Covered" when it is complete. If the shelf is short: "Not enough sterile packs — Only x of y are on the shelf." You can also press **+** on a shelf row.
- **Issue n packs**: at most 100 at a time. The "Packs issued" confirmation then offers:
  - **Print issue slip**: an A5 "CSSD sterile pack issue" slip with the department and receiver; Set, Pack, Cycle and Use by; and signature lines "Issued by (CSSD)" and "Received by"
  - **Issue more**

**Rules and checks.**
- One expired, unreleased or recalled pack refuses the whole issue.
- If another counter issued the same pack meanwhile, scan again.
- Packs count towards the request's lines. Extra packs are issued but not counted against the request.

### 16. Issued packs

**Where:** Support services › CSSD › Issued packs · **Route:** `/cssd/issues` · **Used by:** Nurse, OT coordinator, CSSD technician, Quality manager (`cssd.read` or `cssd.recalls`); recording use: Nurse, OT coordinator, CSSD technician (`cssd.requests` or `cssd.process`)

**Purpose.** "Record the patient each pack was used on, so a recall can reach every patient."

**What it shows.**
- Filters: **Department**, **Open recalls only**.
- Columns:
  - Pack: number and set
  - Issued to: department, time and receiver
  - Use by
  - Status: Issued, Used on patient (with the time), Returned or Recalled
  - Recall: **Recall open** or **Acknowledged**

**What you can do.**
- **Used on patient** (for an issued pack with no recall) opens "Record use of *pack*":
  - **Used on patient**: required; search for the patient
  - **Used earlier (within 7 days)**, with **Used at**

  Press **Record use**. Toast "*pack* recorded as used — On *patient*."
- **Acknowledge** a recall (`cssd.recalls`): **Action taken** is required.
  - For a pack used on a patient: "Record that infection control has been informed and what follow-up was arranged."
  - Otherwise, for example: "Pack returned to CSSD unopened".

  Toast "Recall acknowledged".
- **Issue packs** (`cssd.process`): the header button opens screen 15.

### 17. Recalls

**Where:** Support services › CSSD › Recalls · **Route:** `/cssd/recalls` · **Used by:** Nurse, OT coordinator, CSSD technician, Quality manager (`cssd.recalls`)

**Purpose.** "Packs from loads that failed after release", and what has been done about each one.

**What it shows.**
- Banner: "n recalled packs need action — Withdraw unused packs and return them to CSSD." When some were already used: "n were already used on patients: inform infection control."
- **Open recalls** ("Acknowledge each pack once the action is done"):
  - Columns: Pack (and set), Department, Status (flagged "Used on a patient" where it was), Recalled, Reason.
  - When empty: "Recalls appear here when a biological indicator fails: its load and every load of its sterilizer since the last passing BI."
- **Loads that failed after release**: Cycle (marked "Look-back of a failed BI" where so), Sterilizer, Released, Failure. A row opens that load's **Where the packs went** tab.

**What you can do.**
- **Load report**: opens the load's **Where the packs went** tab.
- **Acknowledge** (`cssd.recalls`): enter the **Action taken**, as on Issued packs.

### 18. Instrument sets

**Where:** Support services › CSSD › Instrument sets · **Route:** `/cssd/sets` · **Used by:** CSSD technician (`cssd.masters.manage`); Nurse, OT coordinator, Quality manager to view (`cssd.read`)

**Purpose.** "Trays and packs with their count sheets, method and sterile shelf life."

**What it shows.**
- Switch **Show sets not in use**.
- Columns:
  - Set: name, code, an **Implant set** badge, category
  - Method, Instruments
  - Sterile for: days
  - On shelf
  - Status: In use or Not in use

**What you can do.**
- **Add set**, or click a row (`cssd.masters.manage`). A drawer opens with:
  - **Code**: required; letters, digits or dashes, up to 24
  - **Name**: required
  - **Category**
  - **Owner department**: blank means Shared
  - **Sterilization method**
  - **Sterile for (days)**: 1–365, "From the release date"
  - **Count sheet**: each instrument with its quantity (1–500). **Add instrument**. "Each instrument once, with how many are in the tray. Changes apply to trays packed from now on."
  - **Notes**
  - **Implant set (screws, plates, prostheses): every load with it waits for its biological indicator**
  - **In use**

  Press **Add set** or **Save**. Toasts: "Set added" or "Set saved".
- **Unmarking an implant set** needs a **Reason for unmarking the implant set**, at least 10 characters: "New loads of this set will no longer wait for their biological indicator. Audited."

**Rules and checks.**
- A set needs at least one instrument on its count sheet. An instrument listed twice is refused.
- The count sheet is what **Soiled receipt** checks returned trays against.
- A load's sets must match its sterilization method.

## Dashboard tiles and shortcuts

| Kind | Name | Who sees it | What it does |
|---|---|---|---|
| Quick action | **Book surgery**: "Theatre, team and time with clash check" | `ot.bookings.manage` (OT coordinator, Doctor) | Opens Book surgery |
| Quick action | **Request sterile sets**: "Ask CSSD for trays and packs" | `cssd.requests` (Nurse, OT coordinator, CSSD technician) | Opens CSSD requests |
| Quick action | **Issue sterile packs**: "Scan packs out to a department" | `cssd.process` (CSSD technician) | Opens Issue packs |
| Home tile (double width) | **Today's surgeries** | `ot.read` (OT coordinator, Doctor, Nurse) | See below |
| Home tile (double width) | **Sterile supply (CSSD)** | `cssd.read` (CSSD technician, Nurse, OT coordinator, Quality manager) | See below |

**Today's surgeries:**
- Counts: Booked today, In surgery now, Completed, Emergency (not yet completed; shown only when there are any) and Waiting for a slot (shown only when there are any).
- Up to six cases still to finish: time, patient · theatre · procedure — side, priority, status and WHO pills. Each row opens its record.
- **OT calendar** button.
- When empty: "No surgeries are booked for today." or "All of today's surgeries are complete."

**Sterile supply (CSSD):**
- For the last 30 days: Open requests, Biological indicators to read, Packs expiring in 2 days, Load failures (n of m).
- A banner "n recalled packs not yet acknowledged — Withdraw them and confirm the action taken.", with **Open recalls**.
- **CSSD** button to the overview.

The menu search also finds these screens by everyday words:
- OT calendar: "operation theatre", "OT list", "utilisation"
- Surgeries: "WHO checklist", "sign-in", "time-out", "operation note", "anaesthesia"
- Implant trace: "recall", "lot number", "serial number", "device"
- Sterilizer loads: "autoclave", "biological indicator", "ETO", "plasma"
- Wash cycles: "washer-disinfector", "A0"
- Instrument sets: "count sheet", "trays"
