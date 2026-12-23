# Support services, patient relations, quality, remote monitoring and the patient portal

This part covers the services that keep the hospital running around the wards (ambulance, bio-medical waste, canteen, housekeeping, linen, mortuary, equipment), the teams that look after patients' experience (patient relations, feedback and complaints), the quality and patient-safety team (incidents, corrective actions, risks, indicators, infection surveillance, audits, downtime), remote patient monitoring, and the patient portal that patients use on their own phones. Users range from ward nurses and store keepers to the quality manager, CRM executives and biomedical engineers, and, on the portal, the patients themselves.

In the staff menu, Support services, Engagement & quality (patient relations, feedback, quality) and Virtual care (remote monitoring) are three separate sections. CSSD is covered in `04-operation-theatre.md` and Dietary in `03-inpatient.md`. Video consultations (staff side) are in `02-op-doctors-desk.md`; the patient's side of them is described under the portal below. Staff roles below list the default roles; a hospital administrator holds every permission, and a hospital can change who holds what under Administration (`09-people-insights-admin.md`).

## How the work flows

**Ambulance.** Call taken (**Dispatch** tab) → vehicle and crew sent → reached the pickup → patient on board → vehicle back with the odometer reading → trip charged to the patient's bill (waiver, if asked for, waits for a second person). Requested → Dispatched → At scene → On board / left scene → Completed (or Cancelled before the patient is on board).

**Bio-medical waste.** Bag weighed and bar-coded where the waste is made → waits in the storage area → handed over to the treatment facility (each bag weighed again) → monthly register → annual report (Form IV). Accidents (needle-stick, spill, exposure) are logged for Form I. Waiting bags are flagged after 48 hours.

**Canteen.** Menu and prices set → bill at the counter (cash, UPI, card, or staff credit) → day report → staff credit settled with payroll at month end. A cancelled bill: Asked for → Approved by someone other than the cashier → money goes back the way it came.

**Food to the bed.** The administrator makes a food-ordering QR code for every bed and prints the cards for the rooms → whoever is at the bed scans the card and orders from the canteen menu on their phone, without signing in → the order reaches the canteen's **Room orders** → accepted, made, sent out → handed over at the bed, which adds it to the patient's in-patient bill. Order: New → Being made → On the way → Delivered (or Cancelled: from the room before the kitchen takes it on, by the canteen, not accepted at the bed, or because the stay ended; nothing is charged for a cancelled order).

**Housekeeping.** Ward asks for a cleaning (spill, terminal, routine) → housekeeping acknowledges ("On the way") → cleaner records the checklist ("Done, to verify") → a supervisor who did not do it verifies; "Sent back" if not clean and it is done again. Scheduled areas follow the same path from the day's schedule. Request status: Waiting → On the way → Done, to verify → Verified (or Sent back, Cancelled).

**Linen.** New linen received into the store → issued to wards → ward sends soiled linen back (infected linen kept apart) → laundry washes → washed back to the store; torn or worn-out linen is condemned; wards report losses at their count.

**Mortuary.** Slots set up by the administrator → body received into a free slot → released to relatives, police, a medical college or the municipality after the checks (certificate, bill standing, tag match, police clearance with a witness where needed) → release slip printed.

**Equipment.** Asset registered with a tag → preventive maintenance and calibration planned → a ward reports a breakdown → ticket Open → Assigned → In progress → Resolved → Closed → equipment later condemned on a second person's approval, then disposed of.

**Patient relations.** Enquiry captured as a lead → called back → qualified ("Interested") → converted to a patient and appointment (or marked Lost). Follow-up calls come from staff or automatically (after consultation, discharge, vaccination, chronic review, check-up due). Campaigns go out only to patients who agreed to marketing messages. Lead stages: New → Contacted → Interested → Converted (or Lost). Follow-up call: To call → Calling again → Done (or Cancelled). Campaign: Draft → Scheduled → Sending → Completed (or Cancelled).

**Feedback and complaints.** Patient answers a form (QR poster, kiosk, SMS link, portal, or staff on a call) → a low score raises a complaint automatically → owner assigned → Open → Being handled → Resolved → Closed (Resolved can be reopened). Deadline 24 hours for high priority and 72 hours otherwise; overdue complaints are escalated automatically.

**Quality and safety.** Anyone reports an incident (named or anonymous) → quality manager reviews and grades → investigation (5 whys or fishbone) → corrective/preventive actions (CAPA) → closed. Incident: Reported → Under review → Investigation → Actions in progress → Closed (a closed one can be reopened). CAPA: Open → In progress → Completed → Verified effective (or sent back for rework, or Cancelled). Sentinel events need a completed root-cause analysis, and closing one waits for a second person. Audits: Scheduled → In progress → Completed → Closed.

**Remote monitoring.** Programme set up with default limits → patient enrolled with a care team → device registered, given to the patient and its key issued → readings arrive from the device (or staff enter them) → out-of-range readings raise alerts → care team acknowledges and resolves. Alert: Open → Seen (acknowledged) → Resolved. A critical alert nobody acknowledges climbs to the department head after about 15 minutes and to the escalation contacts after about 30.

**Patient portal.** Patient signs in with a mobile number and one-time code → sees home → books or manages appointments, joins video consultations, reads reports and prescriptions, pays bills, requests records, gives feedback, manages privacy and family access.

## Screens

## Support services

### 1. Ambulance
**Where:** Support services › Ambulance › Ambulance · **Route:** `/ambulance` · **Used by:** Front office, Nurse (`ambulance.dispatch`); fleet kept by hospital administrators (`ambulance.fleet`); charge waivers approved by Accountant (`ambulance.waivers.approve`)

**Purpose.** Take an ambulance call, send a suitable vehicle, follow the trip step by step and keep the fleet and its papers.
**What it shows.** Three tabs: **Dispatch** (open trips, oldest call first), **Trip log** (period report with kilometres and call-to-dispatch and call-to-patient times) and **Fleet** (vehicles with fitness, insurance and pollution certificate dates, and whether each is free, on a trip or out of service). Dispatch and Trip log appear only with dispatch rights.
**What you can do.**
- **Take a call** — trip type, patient (a registered patient links the trip to their bill, or type a name), caller name and phone, pickup address, drop address (needed unless it is an emergency pickup), complaint.
- **Send** — choose vehicle, driver and, for an emergency or transfer, a technician or paramedic.
- **Reached**, **On board**, **Back** — record each step; **Back** asks for the odometer reading and can **Ask to waive the charge** with a reason (for example a free scheme transfer).
- **Cancel** a trip with a reason (not once the patient is on board). **Waive charge** can also be asked for after completion.
- **Add a vehicle** / **Edit** (registration, kind, certificate dates, odometer, in service) — fleet rights only.
**Rules and checks.** A vehicle is sent only if all three certificates are on record and in force, it suits the trip (emergency needs basic or advanced life support; a body goes only in the hearse; the hearse carries no patient), and it is not out on another trip. Steps must follow in order. The odometer only goes forward. A completed trip for a registered patient is charged on the bill: base fare by vehicle kind covers the first 10 km, then a per-km rate. A waiver waits for someone who approves waivers, never the person who asked (via the approvals inbox, `09-people-insights-admin.md`); a charge already on a final bill cannot be withdrawn and needs a credit note at billing.

### 2. Bio-medical waste
**Where:** Support services › Bio-medical waste › Bio-medical waste · **Route:** `/bmw` · **Used by:** Nurse, Lab technician, CSSD technician, OT coordinator, Quality manager (`bmw.record`); Quality manager as nodal officer (`bmw.manage`)

**Purpose.** Track every bag of bio-medical waste from where it is generated to handover to the treatment facility, in line with the BMW Rules 2016.
**What it shows.** Tabs: **Storage area** (bags waiting, totals by colour, bags **Over 48 h**) and **Accidents (Form I)** for everyone; **Handovers**, **Monthly register**, **Annual report** for managers only.
**What you can do.**
- **Weigh a bag** — colour (yellow, red, white, blue), the ward or department, weight in kg, and for a yellow bag its Schedule I sub-category; the bag gets a bar code, and **Label** prints it.
- **Void** a bag labelled in error, with a reason (only before handover).
- **Hand over bags** — scan each bag, weigh it again on the scale in front of the driver, enter treatment facility, vehicle number, received by, receipt number.
- **Monthly register** — day-by-category weights; **Download CSV** (the month's register is to be published on the hospital's website).
- **Annual report** — year totals and **Print Form IV** (due to the State Pollution Control Board by 30 June).
- Record an **accident** (needle-stick, spill, exposure, fire, waste mixed) for Form I.
**Rules and checks.** Weight is more than 0 and at most 50 kg; the collection time cannot be in the future or over a week old. Yellow bags need a sub-category; other colours must not have one. Untreated waste is not kept beyond 48 hours: bags past it are flagged and the nodal officer is alerted once; the handover counts late bags. A bag whose weight at handover differs by more than 5% (at least 100 g) is flagged. Labels need the hospital's bar-code identifier or authorisation number to be set under Administration › Settings. Liquid waste, the training register and sending forms to the Board are not built.

### 3. Canteen billing
**Where:** Support services › Canteen › Billing · **Route:** `/canteen` · **Used by:** Canteen manager (`canteen.sales.create`)

**Purpose.** Quick point-of-sale for the canteen counter with GST receipts.
**What it shows.** Menu items by category on the left (find by name or code), the bill on the right with taxable value, CGST, SGST, round off and **To pay**, and a **Today's bills** list. Keys: F2 finds an item, Enter adds the first match, F9 charges the bill.
**What you can do.** Add items and change quantities; choose the customer (staff, attendant, visitor, patient) and **Paid by** (cash, UPI, card or staff credit); enter cash received; print the receipt (can be automatic); **Take on terminal** for card or UPI on the payment terminal (then **Finish the bill**); reuse a payment listed under **Already paid on the terminal**; reprint a bill; **Clear** the cart.
**Rules and checks.** Prices include 5% GST by default (each item can carry its own rate and HSN/SAC code); the bill is rounded to the nearest rupee. The receipt is a tax invoice. A staff-credit bill needs the employee code of an active employee and must keep the balance within the credit limit. The cart is locked while a terminal payment is attached, and the terminal amount must equal the bill. Items no longer on the menu are left out. Staff without canteen billing rights see "Canteen billing is for canteen staff".

### 4. Canteen bills
**Where:** Support services › Canteen › Bills · **Route:** `/canteen/sales` · **Used by:** Canteen manager, Accountant (`canteen.sales.create` or `canteen.reports.read`)

**Purpose.** Find, reprint and cancel canteen bills.
**What it shows.** A list filtered by bill number (full or last digits), date, payment mode, status (**Completed**, **Cancelled**) and employee code. Opening a bill shows lines with GST, payment details and any cancellation request.
**What you can do.** **New bill** (goes to billing); **Reprint**; ask for a same-day cancellation with a reason (`canteen.sales.cancel`).
**Rules and checks.** Cancellation is allowed only on the bill's own business day and waits for someone with cancellation approval, never the cashier who sold it nor the person who asked (approvals inbox). Approved, the money goes back the way it was paid (cash from the till, card or UPI to the same payment, staff credit off the employee's ledger) and packaged stock returns. The bill stands until approved.

### 5. Canteen menu
**Where:** Support services › Canteen › Menu · **Route:** `/canteen/menu` · **Used by:** Canteen manager (`canteen.menu.manage`; billing staff can view)

**Purpose.** Keep the menu, prices, GST, HSN/SAC codes and availability.
**What it shows.** Items searchable by name or code and filtered by category, with price, GST (the HSN/SAC code under it), availability and stock (**Not tracked** for items whose stock is not counted).
**What you can do.** **Add item** or edit one (code, name, category, price, GST rate 0/5/12/18/28, HSN/SAC, price includes GST, veg, available, track stock); the **Stock** button records a receipt, adjustment or wastage with a reason for stock-tracked items.
**Rules and checks.** HSN/SAC must be 4, 6 or 8 digits; blank means SAC 996333 for food made in the canteen. A bill copies the name, price, rate and code at the time it is made, so later menu changes do not alter past bills.

### 6. Canteen day report
**Where:** Support services › Canteen › Day report · **Route:** `/canteen/report` · **Used by:** Canteen manager, Accountant (`canteen.reports.read`)

**Purpose.** The day's takings and tax summary.
**What it shows.** For the chosen date: net sales, taxable value, CGST, SGST, round off, cancelled bills (not in the totals), collections by payment mode, by customer type, by category, an HSN/SAC summary for the GSTR-1 return, items sold with closing stock of packaged items, and **Bills of the day**.
**What you can do.** Change the date; **Print report**.
**Rules and checks.** Cancelled bills are counted separately and left out of the takings.

### 7. Staff credit
**Where:** Support services › Canteen › Staff credit · **Route:** `/canteen/credit` · **Used by:** Canteen manager, HR manager (`canteen.credit.manage`)

**Purpose.** Manage canteen purchases that staff pay by salary deduction.
**What it shows.** Total **Owed by staff**, a balance per employee (find by code or name; **Only employees with a balance**), each employee's monthly statement, and a **Payroll file** panel.
**What you can do.** **Record payment** when an employee pays back; **Download CSV** of balances for HR's salary deduction; **Settle a month with payroll** to post each balance to HR as a canteen deduction.
**Rules and checks.** Only active employees in the HR directory can buy on credit, within the credit limit. A month can be settled only after it has ended and only once; employees missing from HR or in an already approved payroll month stay outstanding and are listed as skipped.

### 8. Room orders
**Where:** Support services › Canteen › Room orders · **Route:** `/canteen/room-orders` · **Used by:** Canteen manager (`canteen.roomorders.manage`)

**Purpose.** Make and deliver the food ordered with the QR cards at the beds, and charge it to the patient's in-patient bill.
**What it shows.** Tabs **To deliver** (the open orders, oldest first, with how long ago each was placed; new ones appear as they are placed), **Delivered** and **Cancelled** (for the date they were delivered or cancelled on, whenever they were placed; Delivered with the day's total charged). Each order shows its number and status (**New**, **Being made**, **On the way**), where to take it (ward · room · bed, and the bed it was ordered from when the patient has moved since), the patient (initials for a restricted patient), the items, who it is for (the patient or the attendant), the patient's diet order, marked **Check diet** when the ward is to be asked before serving, the note for the kitchen and the amount. Delivered orders show who handed them over and what went on the bill; cancelled ones say why and by whom.
**What you can do.** **Accept** a new order, **Send out** one that is ready, **Delivered** once it is handed over at the bed; **Cancel** an order with a reason, ticking "It was taken to the bed and turned down there" for food refused at the bed.
**Rules and checks.** Nothing is charged until the order is handed over at the bed: an order cancelled, or turned down at the bed, costs nothing. Each line goes on the bill at the price and GST it was ordered at, as the service "Food to the room" at its GST rate. Food for the patient is not taken, or handed over, while the patient's diet order is nil by mouth or tube feeding; food for the attendant is. An order follows the patient to a new bed. Discharge or a cancelled admission cancels the stay's open orders. The order number has its own series (`{FAC}RO{YY}{SEQ:6}`).

### 9. Room QR codes
**Where:** Support services › Canteen › Room QR codes · **Route:** `/canteen/room-qr` · **Used by:** Hospital admin (`canteen.roomqr.manage`)

**Purpose.** Make a food-ordering QR code for every bed at once and print the cards to put up in the rooms.
**What it shows.** Every bed of the facility by ward and room, with its code (**No code**, **In use**, **Retired**); filter by ward. Critical care beds (ICU, HDU, neonatal) are listed only when **Show ICU, HDU and neonatal beds** is on.
**What you can do.** **Make codes for N beds** (every listed bed without a code, in one go); **Print N cards** (one card per listed bed with a code in use, labelled ward · room · bed, to print or save as PDF); for one bed, **Print card**, **New code** (the card at the bed stops working at once: for a card gone missing or copied), **Retire** (no ordering from that bed) and **Put back in use**.
**Rules and checks.** The cards need the hospital's public portal address (`portal.baseUrl`, an https address) set under Administration › Settings; until then the page warns. A code names a bed, not a patient: what is ordered is charged to whoever is admitted in the bed at the time, and a bed with nobody in it offers nothing to order. Orders already placed go on when a code is renewed or retired.

### 10. Housekeeping
**Where:** Support services › Housekeeping › Housekeeping · **Route:** `/housekeeping` · **Used by:** Doctor, Nurse (`housekeeping.request`); Nurse (`housekeeping.work`); Nurse, Quality manager (`housekeeping.verify`); Quality manager (`housekeeping.manage`)

**Purpose.** Cleaning beyond the bed turnaround: cleaning the wards ask for, the day's scheduled cleaning against checklists, and the areas themselves. (Terminal cleaning of a bed after discharge is in `03-inpatient.md`.)
**What it shows.** Tabs **Requests** (open requests by kind, oldest first, with response time against target and a **Late** flag), **Today's schedule** (cleanings due, done, to verify, sent back; for work, verify or manage rights) and **Areas** (cleaned on a schedule, with risk zone, frequency, checklist).
**What you can do.**
- **Ask for a cleaning** — Spill, Terminal cleaning or Routine, where, and details (for a spill: blood or body fluid, chemical, mercury).
- Acknowledge a request, then **Done** to record its checklist (every item answered; one not done needs a reason).
- **Verify** — **Clean**, or **Not clean: clean again** with what was not clean.
- Record a scheduled cleaning from the schedule tab.
- Add or edit an area: code, name, ward, risk (high, moderate, low), daily or weekly, times a day, days, checklist, **In use**.
**Rules and checks.** Response targets: 15 minutes for a spill, one hour for a terminal cleaning, two hours for anything else. A supervisor cannot verify cleaning they did themselves. A cleaning not found clean goes back and is done and checked again. Each schedule slot can be recorded once. Cleaner assignment, cleaning-material stock and surface swab cultures are not built.

### 11. Linen and laundry
**Where:** Support services › Linen and laundry › Linen and laundry · **Route:** `/linen` · **Used by:** Nurse (`linen.ward`); Store keeper (`linen.manage`)

**Purpose.** Count linen between the store, the wards and the laundry.
**What it shows.** Tabs **Stock** (each item at the store, wards, laundry and infected; each ward against its par level; **Near end of life** warnings), **Movements** and **Linen list**.
**What you can do.** Wards record soiled returns and losses. The linen store also records received, issued, washed and condemned movements; sets **Ward par levels** (clean pieces each ward should hold); and adds or edits items on the **Linen list** (code, name, expected life in washes).
**Rules and checks.** A place cannot give up more than it holds. Linen from isolation rooms or soaked in blood or body fluids is marked **Infected** and is washed only by thermal disinfection: the batch must reach 71 °C for 3 minutes or 65 °C for 10, otherwise it is refused and washed again. RFID tags, an outside laundry's challan and linen charges are not built.

### 12. Mortuary
**Where:** Support services › Mortuary › Mortuary · **Route:** `/mortuary` · **Used by:** Nurse (`mortuary.manage`); slots set up by hospital administrators (`mortuary.configure`)

**Purpose.** Receive a body into cold storage and release it on the right authority.
**What it shows.** Tabs **Cold storage** (slots, who is in each, **Free**, **Unclaimed** after 72 hours), **Register** (all received, in storage, released) and **Set up slots** (administrators).
**What you can do.**
- **Receive a body** — received from (a patient who died in the hospital, brought dead, police case), name, whether identified, sex, age, time of death, brought by, medico-legal case details and police station, identification marks, belongings, slot.
- **Release** — released to (relatives, police, medical college, municipality), receiver, relationship and ID proof, police clearance details where needed, the tag number and UHID or name read from the body's tag, belongings handed over; **Release and print the slip**.
- **Add slots** (chamber door labels, e.g. A-1, A-2).
**Rules and checks.** A hospital death can be received only once the death is certified or the stay discharged as expired. The release dialog shows the medical certificate of cause of death (**MCCD**), the **Medico-legal** flag and the patient's bill standing; relatives and donation need the MCCD issued and settled; a medico-legal body goes to relatives only on police clearance and never for donation. The tag must match the record, so the wrong body is never handed over. A release on police clearance needs a second staff member to confirm with their own user name and password (never the releaser). A body is never refused or delayed for unpaid dues; the billing staff are told instead. Embalming, post-mortem records, freezer temperature logging and mortuary charges are not built.

### 13. Equipment overview
**Where:** Support services › Equipment and assets › Equipment overview · **Route:** `/assets` · **Used by:** Biomedical engineer (`assets.manage`, `assets.maintenance`); Nurse, Store keeper, Purchase officer (`assets.read`)

**Purpose.** A biomedical dashboard of the equipment base.
**What it shows.** Tiles for **Assets**, **Open breakdowns**, **PM overdue**, **Calibration due**, **Warranties ending** and **Contracts ending** (AMC/CMC, next 30 days), **Downtime this month** and **Book value**; panels **Fleet status**, **Falling due in 30 days** and **Open breakdowns**.
**What you can do.** **Add asset** (asset managers) and **Report breakdown** (anyone with asset access).
**Rules and checks.** Overdue work stays listed until recorded.

### 14. Asset register (and asset page)
**Where:** Support services › Equipment and assets › Asset register · **Route:** `/assets/register`, asset page `/assets/$assetId` · **Used by:** as above (`assets.read` to view, `assets.manage` to change)

**Purpose.** Every piece of equipment with tag, location, warranty and upkeep.
**What it shows.** A list searched by tag, name, model or serial number (a scanned tag plus Enter opens the asset) and filtered by category, status, criticality and department; **Include condemned and disposed**. The asset page has tabs **Overview**, **Maintenance**, **Calibration**, **Breakdowns**, **AMC / CMC** and **Depreciation**, with status **In use**, **Under maintenance**, **Idle**, **Condemned** or **Disposed**.
**What you can do.** **Add asset**; **Edit**; **Print asset tag** (bar-coded); **Mark idle (not in use)** / **Back in use**; **Report breakdown**; **Add maintenance plan** and **Record visit**; **Record calibration**; **Add AMC / CMC**; **Request condemnation**; **Record disposal**.
**Rules and checks.** Depreciation (straight line or written-down value) needs a purchase or installation date. A failed calibration puts the asset under maintenance until a later passing certificate, and only when no breakdown ticket is open. Condemned or disposed assets cannot be edited, repaired or put back in use.

### 15. Breakdown tickets
**Where:** Support services › Equipment and assets › Breakdown tickets · **Route:** `/assets/tickets` · **Used by:** anyone with asset access reports; Biomedical engineer works them (`assets.maintenance`)

**Purpose.** Report equipment that is not working and follow the repair.
**What it shows.** Tickets filtered by ticket or asset tag, status, priority, and **Include resolved and closed**; each ticket shows reported, assigned, work started, resolved and closed times, downtime, resolution, root cause and repair cost.
**What you can do.** **Report breakdown** (asset, issue, priority, whether the asset is down); engineers **Assign engineer**, **Start work**, **Mark resolved** (what was done, root cause, repair cost, engineer or outside vendor), **Close ticket** or **Reopen**.
**Rules and checks.** Status runs Open → Assigned → In progress → Resolved → Closed. Priority defaults from the asset's criticality; marking the asset down puts it under maintenance and alerts biomedical engineering. Resolving the last open ticket returns the asset to use, unless its latest calibration failed. Downtime counts towards uptime.

### 16. Maintenance and calibration
**Where:** Support services › Equipment and assets › Maintenance and calibration · **Route:** `/assets/maintenance` · **Used by:** Biomedical engineer (`assets.maintenance`)

**Purpose.** See what preventive maintenance, calibration, warranty and contract dates fall due.
**What it shows.** Sections **Preventive maintenance**, **Calibration** and **Warranties and contracts**, with **All plans** and **Look ahead** filters; paused plans are marked **Paused**.
**What you can do.** **Record visit** (outcome Completed, Completed with issues, Not done; findings; cost) and **Record calibration** (agency, certificate number, next due date, result Passed, Failed or Adjusted and passed).
**Rules and checks.** Recording a visit moves the next due date on. Only the latest calibration certificate counts. A daily reminder summary goes to engineers, as a warning when anything is overdue.

### 17. Condemnation
**Where:** Support services › Equipment and assets › Condemnation · **Route:** `/assets/condemnations` · **Used by:** Biomedical engineer (`assets.manage`); requested by `assets.maintenance`/`assets.manage` holders

**Purpose.** Decide and record the end of life of equipment beyond economical repair.
**What it shows.** Requests filtered as **Awaiting decision**, **Condemned**, **Rejected** or **All requests**, with the asset, book value when requested, the reason, the decision and disposal details.
**What you can do.** **Request condemnation** (equipment, reason of at least 10 characters); **Approve** with committee remarks (the equipment becomes Condemned) or **Reject** with a reason (it stays in service and the requester sees why); **Record disposal** (date, amount received, how).
**Rules and checks.** The person who requested cannot decide it; someone else with asset rights must. Disposal is recorded only for condemned assets.

## Patient relations (CRM)

### 18. CRM overview
**Where:** Engagement & quality › Patient relations › CRM overview · **Route:** `/crm` · **Used by:** CRM executive, Front office (any CRM permission)

**Purpose.** The patient-relations team's home page.
**What it shows.** Tiles **Calls due today**, **Overdue calls**, **Open leads**, **Call-backs due**, **Campaigns going out**; lists **Leads to call back**, **Calls for today** and **Top referring doctors this month**.
**What you can do.** **New lead**, **Add follow-up call**, **New campaign**, open **Patient 360**, **Open the call list**, **See all**, **All doctors**.

### 19. Leads (and lead page)
**Where:** Engagement & quality › Patient relations › Leads · **Route:** `/crm/leads`, `/crm/leads/$leadId` · **Used by:** CRM executive, Front office (`crm.leads.manage`)

**Purpose.** Capture and work enquiries from the website, calls, camps and referrals, and convert them to patients.
**What it shows.** A **Pipeline** board (columns by stage; drag a card or use its move button) and a **List**; filters for search (name, lead number or last 4+ digits of the mobile), stage, source, **Mine**, **Call-back due**. The lead page shows contact, enquiry, owner, next call, last contacted and the timeline of calls, messages and notes (newest first).
**What you can do.** **New lead**; **Log a call or note** (call, SMS, WhatsApp, e-mail, visit, note, with outcome and next call time); **Change stage**; **Edit**; **Convert to patient** (register a new patient or link an existing one, optionally with an appointment); **Call back now**; mark **Lost** with a reason and reopen it later.
**Rules and checks.** A new lead with a mobile number already on an open lead is refused as a duplicate. Any contact except a note moves a New lead to Contacted. Lost needs a reason; a lost lead reopens only as New or Contacted; Converted is reached only by converting. Booking an appointment for the patient converts an open lead automatically when the names match. Registering a patient from a lead applies the normal duplicate check (patient registration is in `01-op-front-desk.md`).

### 20. Follow-up calls
**Where:** Engagement & quality › Patient relations › Follow-up calls · **Route:** `/crm/follow-ups` · **Used by:** CRM executive (`crm.followups.manage`)

**Purpose.** A worklist of patients to call, with the outcome of each call recorded.
**What it shows.** Calls filtered by patient (name or UHID), reason, priority and stage, with quick filters **Due today**, **Overdue**, **Mine**, **Upcoming**, **High**. Status: **To call**, **Calling again**, **Done**, **Cancelled**.
**What you can do.** **Add follow-up call** (patient, visit, reason, due date, assignee, priority, notes); open a call to record an attempt (outcomes include Spoke to the patient, Appointment booked, Not interested, Wrong number, Patient has passed away, Not reachable, Asked to call back later, Other) and the next call date; send a reminder now; cancel with a reason.
**Rules and checks.** The due date cannot be in the past. Not reachable and call-back-later keep the call open; the third Not reachable closes it; call-back-later never uses up attempts. Calls are added automatically after discharge (2 days later), after a signed consultation with a follow-up date, for vaccination doses, chronic reviews and health check-up recalls, and a reminder SMS goes once to the patient before the due date in the 10:00-21:00 window. A restricted (VIP) patient the viewer may not open is shown by initials.

### 21. Referring doctors (and doctor page)
**Where:** Engagement & quality › Patient relations › Referring doctors · **Route:** `/crm/referrals`, `/crm/referrals/$doctorId` · **Used by:** CRM executive (`crm.referrals.manage`)

**Purpose.** See who refers patients to the hospital, counted from each visit's "Referred by" text.
**What it shows.** Tabs **Doctors** (referrals and last referral in the period, search by name, clinic or area, **Include inactive**) and **Names not matched** (the most frequent "referred by" texts matching no doctor). The doctor page shows referrals in the period, month by month, departments, kind of visit and details (phone, e-mail, council registration, area, other spellings).
**What you can do.** **Add doctor** or **Edit**; from an unmatched name, **Add as a new doctor** or **Link to an existing doctor…** as another spelling.
**Rules and checks.** Each text counts for one doctor (the longest matching name wins). The registration number must be unique. Only counts are shown, never the referred patients.

### 22. Campaigns
**Where:** Engagement & quality › Patient relations › Campaigns · **Route:** `/crm/campaigns`, `/crm/campaigns/new`, `/crm/campaigns/$campaignId` · **Used by:** CRM executive (`crm.campaigns.manage`, `crm.campaigns.send`); approved by hospital administrators (`crm.campaigns.approve`)

**Purpose.** SMS and WhatsApp campaigns to patients who agreed to hear from the hospital.
**What it shows.** A list filtered by name, stage and channel. The campaign page shows the message, who receives it (audience filters and a count of consenting patients), sending times, and delivery (recipients, delivered to the gateway, waiting, failed, opted out since).
**What you can do.** **New campaign** (name, channel, message, audience by age, gender, city, last visit dates, departments, with a preview count and a sample); **Schedule…** a send time; **Back to draft** before sending starts; **Cancel campaign** with a reason.
**Rules and checks.** Only patients with active marketing consent are counted or sent to, and consent is checked again when each message goes. Sending happens only between 10:00 and 21:00; a message not sent by 21:00 is dropped. Every message carries the hospital name and a personal opt-out link. Scheduling needs a future time, at least one consenting patient and a message template with the opt-out link, and then waits for a second person (a hospital administrator) who did not write or ask for it. Only drafts can be edited. Messages already queued are still delivered after a cancel.

### 23. Patient 360
**Where:** Engagement & quality › Patient relations › Patient 360 · **Route:** `/crm/patients`, `/crm/patients/$patientId` · **Used by:** CRM executive (`crm.patient360.read`)

**Purpose.** One view of a patient's relationship with the hospital.
**What it shows.** Find the patient by UHID, mobile or name (at least 3 characters). The patient page shows **Visits**, **Spend** (billed, paid, bills), **Feedback** (responses, average rating, last recommendation score, sentiment, low scores), **Communication** (marketing and SMS-update consent, campaigns received) with a communications history, **Recent complaints**, **Open follow-up calls** and how the patient first came to the hospital.
**What you can do.** **Add follow-up call**, **Record feedback**, **Record complaint**, open the **Patient record**, and **Stop marketing messages** (with how the patient asked).
**Rules and checks.** A protected (VIP) record shows "This record is restricted" unless access is allowed. Each view is written to the audit log as record access. Stopping marketing messages stops campaign SMS and WhatsApp at once; messages about care (appointments, reports, bills) continue. Anonymous QR and kiosk answers are never linked to a patient.

## Patient feedback

### 24. Feedback analytics
**Where:** Engagement & quality › Patient feedback › Feedback analytics · **Route:** `/feedback` · **Used by:** CRM executive, Quality manager (`feedback.read`)

**Purpose.** Would patients recommend the hospital, what they rate high and low, and how fast complaints are resolved.
**What it shows.** For a chosen period, form and department: **Responses**, **Net promoter score**, **Average rating** (each response counts once), **Low scores**, **Complaints still open**, **Resolved on time** (with average turnaround); charts for NPS (promoters 9-10 minus detractors 0-6), month by month, ratings by aspect (below 3 needs attention), how patients feel (worked out from comments, ratings and the score), departments (select one to read its responses) and how feedback arrives (QR posters, kiosks, SMS links, portal, staff).
**What you can do.** **Record feedback**, jump to **Responses**, **Complaints** and **Forms and QR codes**.

### 25. Feedback responses
**Where:** Engagement & quality › Patient feedback › Feedback responses · **Route:** `/feedback/responses` · **Used by:** CRM executive, Quality manager (`feedback.read`; sending and recording need `feedback.manage` or `crm.followups.manage`)

**Purpose.** Read every answer, whatever channel it came through.
**What it shows.** Responses filtered by form, department, channel (Kiosk, QR poster, Patient portal, SMS link, Taken by staff), sentiment and **Low scores only**; opening one shows its ratings, comment and any complaint raised.
**What you can do.** **Send feedback link** (a personal link for one of the patient's visits, by SMS); **Record feedback** on a patient's behalf (for example during a follow-up call).
**Rules and checks.** A low score (any aspect rated 2 or less, or a recommendation score of 6 or less) raises a complaint automatically; priority is High for a 1-star rating or a score of 3 or less. A linked patient's name is shown only to staff who may open the record, and the view is audited. Personal links are single use and expire after 14 days.

### 26. Complaints (and complaint page)
**Where:** Engagement & quality › Patient feedback › Complaints · **Route:** `/feedback/complaints`, `/feedback/complaints/$complaintId`, `/feedback/complaints/new` · **Used by:** CRM executive, Quality manager (`feedback.complaints.manage`)

**Purpose.** Handle each complaint to a deadline.
**What it shows.** Complaints filtered by number, stage, priority, source (Low feedback score, In person, Phone call, E-mail, Patient portal), department and raised date; quick filters **Open**, **Past the deadline**, **Mine**, **Not assigned**. The complaint page shows what the complainant said, the deadline (resolve by, turnaround, escalated), handling (owner, priority, department), the complainant, and the resolution.
**What you can do.** **Record a complaint** (the quick action opens it directly, `/feedback/complaints/new`); **Assign to me** or change owner, priority and department; move it to **Being handled**; resolve with a note; close it once the complainant is satisfied; reopen it with a reason; **Open the feedback response** it came from.
**Rules and checks.** Deadline is 24 hours for High priority and 72 hours for Normal, from when it was raised; raising the priority tightens it, lowering never extends one already promised. Open → Being handled; Open or Being handled → Resolved (note required); Resolved → Closed, or back to Being handled. A complaint past its deadline is escalated once (within about 15 minutes) to the quality manager and the owner is told.

### 27. Feedback forms and QR codes
**Where:** Engagement & quality › Patient feedback › Feedback forms and QR codes · **Route:** `/feedback/forms`, `/feedback/forms/new`, `/feedback/forms/$formId` · **Used by:** CRM executive, Quality manager (`feedback.read` to view, `feedback.manage` to change)

**Purpose.** Design questionnaires and print their QR posters and kiosk cards.
**What it shows.** Forms filtered by use (Out-patients, In-patients after discharge, Patient portal, General for QR posters and kiosks) and **Show inactive forms**. A form page shows its questions and a **QR code** panel (poster link, kiosk link).
**What you can do.** **New form** (code, title, type, which aspects patients rate — doctor, nursing care, front desk, billing, cleanliness, food, overall — whether to ask the recommendation score and a comment, intro and thank-you text, department; a preview shows what patients see); **Print poster**; **Print kiosk card**; **Change QR code**.
**Rules and checks.** The code is unique in the facility and a form must ask at least one question. **Change QR code** issues a new link and retires old posters, so reprint them. Answers are anonymous unless the patient asks for a call-back.

## Quality and safety

### 28. Quality dashboard
**Where:** Engagement & quality › Quality and safety › Quality dashboard · **Route:** `/quality` · **Used by:** Quality manager (any quality management permission)

**Purpose.** The quality manager's overview. People without management rights who open it see a page asking them to report incidents.
**What it shows.** For a chosen period (including last 3 months, last 12 months, this financial year): **Incidents reported**, **Sentinel events**, **Open incidents**, **Actions overdue**, **Risks due for review**, **Indicators off target**; charts of incidents by month, seriousness and kind; open incidents by stage; most overdue actions; highest risks; indicators off target.
**What you can do.** **Report an incident**, **My reports and actions**, open any listed item.

### 29. Report an incident
**Where:** Engagement & quality › Quality and safety › Report an incident · **Route:** `/quality/report` · **Used by:** all staff roles (`quality.incidents.report`)

**Purpose.** Let anyone report a near miss, fall, medication error or other event, without blame.
**What it shows.** A form: kind of incident, when it happened (hospital time), where, department, patient involved (optional), description (at least 20 characters), what was done straight away, witnesses, how serious (Near miss, No harm, Mild harm, Moderate harm, Severe harm, Death), whether it is one of the "never events", **Treat as a sentinel (very serious) event**, **A medical device was involved**, and an option to report anonymously. After sending: report number with **Copy number**.
**What you can do.** Send the report; **My reports**; **Report another incident**.
**Rules and checks.** Severe, Death, a never event, or a person's flag makes it a sentinel event and alerts the quality team at once. An anonymous report stores no reporter, and alerts never name the reporter. Some modules raise incidents automatically (transfusion reaction, adverse drug reaction, missed dose, fall, pressure injury).

### 30. My reports and actions
**Where:** Engagement & quality › Quality and safety › My reports and actions · **Route:** `/quality/my-reports` (also `/quality/capas/mine`, "My actions") · **Used by:** all staff roles (`quality.incidents.report`)

**Purpose.** See incidents you reported and corrective actions you own.
**What it shows.** **Actions assigned to me** and **Incidents I reported** (anonymous reports are not listed by design). My actions covers all hospitals of the group.
**What you can do.** Start an action and mark it done (the quality team checks later); **Report an incident**.

### 31. Incidents (and incident page)
**Where:** Engagement & quality › Quality and safety › Incidents · **Route:** `/quality/incidents`, `/quality/incidents/$incidentId` · **Used by:** Quality manager (`quality.incidents.manage`; `quality.incidents.approve` for sentinel closure)

**Purpose.** Review, grade, investigate and close reported incidents.
**What it shows.** A list filtered by report number or words, stage (**All open**, **Everything**, **Not assigned**), kind, seriousness, department, dates and **Sentinel events only**. The page shows what happened, patient, staff involved, the next allowed steps, investigation, linked actions, and any device adverse event reports.
**What you can do.** **Review and re-grade**; assign a reviewer (moves it to Under review); move it forward (Under review → Investigation → Actions in progress → Closed); run the root-cause analysis (5 whys or fishbone with causes by people, process, equipment, environment, communication, policy); **Plan an action** (CAPA); **Report to MvPI** for a device-related incident; reopen with a reason; **Open the patient's record**.
**Rules and checks.** Closing and reopening need a note. Leaving Investigation needs a completed analysis (a problem statement, findings, at least one root cause, 3 whys or 2 factors). Closing needs every action verified effective or cancelled. A sentinel event closes only after a completed analysis, and closing it (or re-grading it down) waits for a second person with approval rights who is neither the asker nor the incident's reporter (approvals inbox).

### 32. Device adverse events (MvPI)
**Where:** Engagement & quality › Quality and safety › Device adverse events (MvPI) · **Route:** `/quality/mvpi` · **Used by:** Quality manager (`quality.incidents.manage`)

**Purpose.** Keep the hospital's copy of adverse events with medical devices reported to the Materiovigilance Programme of India on its MDAE form.
**What it shows.** A register of reports (Draft or sent), newest event first.
**What you can do.** **Report a device adverse event** (from an incident, for a patient, or with no patient): patient by initials only, event and seriousness, device details (filled from devices billed to the patient where possible), reporter. Print or save the MDAE form; record when it was sent and MvPI's reference; start a follow-up report.
**Rules and checks.** A draft can be saved half written, but a report is recorded as sent only when the details MvPI needs are present. A sent report cannot change; later facts go on a follow-up report, and only its reference can be corrected, with a reason. Sending to MvPI online is not built: the printed or PDF form is sent.

### 33. Corrective actions (CAPA)
**Where:** Engagement & quality › Quality and safety › Corrective actions (CAPA) · **Route:** `/quality/capas`, `/quality/capas/$capaId` · **Used by:** Quality manager (`quality.capa.manage`); owners work their own

**Purpose.** Track corrective and preventive actions to completion and check they worked.
**What it shows.** Actions filtered by number or words, status, source (incident, risk, audit, complaint, indicator breach, other) and **Overdue only**. An action page shows owner, due date, source, what was done, and the effectiveness check.
**What you can do.** **Plan an action** (corrective or preventive, owner, due date); the owner or manager starts it and marks it done; a manager verifies effectiveness or sends it back for rework; cancel with a reason; **Open the incident**.
**Rules and checks.** Completing an action schedules an effectiveness check about 30 days later. Effective can be recorded only on or after that date; not effective can be recorded any day and sends it back to In progress. Verification is by someone other than the owner or the person who completed it. An action is overdue when open or in progress past its due date.

### 34. Risk register
**Where:** Engagement & quality › Quality and safety › Risk register · **Route:** `/quality/risks` · **Used by:** Quality manager (`quality.risks.manage`)

**Purpose.** Score and review hospital risks.
**What it shows.** A 5 x 5 **Heat map of open risks** (click a cell to filter; switch between **Before controls** and **After controls**) and a list filtered by search, category, rating, status (default all except closed), department and **Review overdue**.
**What you can do.** **Add a risk** (likelihood, impact, residual likelihood and impact, existing controls, mitigation plan, owner, review date); **Review** a risk with a note and next review date; **Close** it.
**Rules and checks.** Score is likelihood x impact: 1-4 Low, 5-9 Medium, 10-16 High, 20-25 Extreme. Residual risk must be scored as a pair and cannot exceed the inherent risk.

### 35. Quality indicators (and indicator page)
**Where:** Engagement & quality › Quality and safety › Quality indicators · **Route:** `/quality/indicators`, `/quality/indicators/$indicatorId` · **Used by:** Quality manager (`quality.indicators.manage`)

**Purpose.** Define and track NABH quality indicators against targets.
**What it shows.** Indicators by category with the latest value and **On target** / **Off target** / **No value yet**. The indicator page shows latest, target, average, trend (latest against the previous three), a trend chart, definition (numerator, denominator, unit, multiplier, direction) and recorded values.
**What you can do.** **Add indicator**; **Record** or **Record value** for a period; edit; delete a value; open the **Scorecard**.
**Rules and checks.** Value = numerator ÷ denominator × multiplier. Indicators the system can measure itself (for example emergency and OPD waiting times, lab turnaround, medication errors per 1,000 patient days) are computed and take no hand-entered value; the rest are typed in. Quarters start January, April, July and October; the year starts 1 April.

### 36. Quality scorecard
**Where:** Engagement & quality › Quality and safety › Quality indicators › **Scorecard** · **Route:** `/quality/indicators/scorecard` · **Used by:** Quality manager (`quality.indicators.manage`)

**Purpose.** A one-page summary of all active indicators for a month, for the quality committee.
**What it shows.** Every active indicator's value against target for the chosen month and year, grouped as **On target**, **Off target**, **Not recorded** and **No target**.
**What you can do.** Change month and year; **Print**.

### 37. Infection surveillance (HAI)
**Where:** Engagement & quality › Quality and safety › Infection surveillance (HAI) · **Route:** `/quality/hai` · **Used by:** Quality manager (`quality.hai.manage`); Doctor, Nurse (`quality.hai.devices`)

**Purpose.** Survey CLABSI, CAUTI, VAP and surgical site infections against the CDC/NHSN definitions, with device days.
**What it shows.** **Cases** (suspected cases to review), **Rates, last 12 months** (columns CLABSI, CAUTI, VAP, SSI, device use and to review; the note above the table says the first three are per 1,000 device days and surgical site infections per 100 operations), and **Devices in place** (central lines, urinary catheters, ventilation). Nurses and doctors without management rights see only devices.
**What you can do.** **Record a device** when it goes in and when it comes out, with why; the infection team raises and reviews a case against its checklist, then confirms it or rules it out with a reason, and can reopen it.
**Rules and checks.** A case can be confirmed only when the checklist meets the definition. A positive culture in a patient with a relevant device or recent operation raises a suspected case automatically and alerts the infection team. A device day is a calendar day with the device in place for any part of it, the day of insertion being day 1. Cases are clinical records: they open only for staff who may open the patient's chart.

### 38. Internal audits
**Where:** Engagement & quality › Quality and safety › Internal audits · **Route:** `/quality/audits` · **Used by:** Quality manager (`quality.audits.manage`); any staff member who is the lead auditor of an audit (menu opens with `quality.incidents.report`)

**Purpose.** Run NABH internal audits by chapter checklist.
**What it shows.** The **Schedule** (filter by status, including **Not cancelled**) and **Audits I lead**; an audit shows its checklist items with findings and any CAPA raised.
**What you can do.** **Schedule an audit** (checklist, date, lead auditor, department or area, recurrence); the lead auditor records each item compliant, not compliant (with what was found) or not applicable, then completes the audit; the quality team raises a CAPA for each non-compliance, then closes or cancels the audit.
**Rules and checks.** Completing needs every item answered and a CAPA for every non-compliance. Completing a recurring audit schedules the next. It closes only when every CAPA it raised is verified or cancelled. An audit that raised actions cannot be cancelled. Compliance = compliant items ÷ items that apply.

### 39. Downtime
**Where:** Engagement & quality › Quality and safety › Downtime · **Route:** `/quality/downtime` · **Used by:** Quality manager (`quality.downtime.manage`)

**Purpose.** Log when the hospital worked without HC360, and drills of the downtime procedure. (Downtime UHIDs and paper registration are in `01-op-front-desk.md`.)
**What it shows.** Last 12 months: unplanned downtime (total and longest), availability (unplanned only), mean time to restore, mean time to back-entry (and how many are waiting), drills (and the date of the last), then the log of events.
**What you can do.** **Record downtime** (unplanned, planned or drill; cause such as server, network, power, software, cyber incident or maintenance; what could not be used; started and ended; what was done); end an ongoing event; sign off the back-entry with the number of paper records entered.
**Rules and checks.** Start and end cannot be in the future. Back-entry can be signed off only after the downtime has ended, and once.

## Remote monitoring

### 40. Remote monitoring (and enrolment page)
**Where:** Virtual care › Virtual care › Remote monitoring · **Route:** `/rpm`, `/rpm/enrollments/$enrollmentId` · **Used by:** Doctor, Nurse (`rpm.read`, `rpm.manage`)

**Purpose.** Follow patients who monitor themselves at home (blood pressure, glucose, oxygen and so on).
**What it shows.** Tiles **Critical alerts**, **Open alerts**, **Patients monitored**, **No reading today**, **Silent devices** (no contact for a day) and **Readings, last 24 h**; **Alerts needing attention** (critical first) and **Monitored patients** (search by name, UHID or mobile; filter by programme and status: Active, Paused, Completed, Withdrawn). The enrolment page shows alerts, readings and **Trends** (green normal, amber out of range, red critical), **Adherence** over 30 days, care team, devices, alert limits, goals and notes.
**What you can do.** **Enrol patient** (programme, care team and primary clinician, start date, goals); **Record reading** by hand; set **Alert limits**; **Give a device**, **Move or take back** a device; change status, care team and goals (withdrawing needs a reason); **Download ABDM record** and **Link to patient's ABHA**; **Delete enrolment** (only one made by mistake with no readings or alerts).
**Rules and checks.** A new enrolment takes the programme's default limits. A paused enrolment keeps readings but raises no alerts. A patient cannot be enrolled twice in a programme. The screen warns when an alert would page nobody by SMS (no care team, no mobile number, or a member no longer active). A restricted (VIP) patient's details stay closed to staff who may not open the chart.

### 41. Monitoring alerts
**Where:** Virtual care › Virtual care › Monitoring alerts · **Route:** `/rpm/alerts` · **Used by:** Doctor, Nurse (`rpm.read`; acting needs `rpm.alerts.manage`)

**Purpose.** Work the alert queue.
**What it shows.** Alerts filtered by status (**New or seen** by default) and severity, critical first, with the reading, occurrences and how far up the escalation ladder it has climbed.
**What you can do.** Mark an alert as seen (acknowledge) while someone is looking, and resolve it with what was done.
**Rules and checks.** One active alert per enrolment and reading type; repeats are counted and a warning that turns critical is escalated. Care-team members with a mobile number are paged by SMS or WhatsApp. A critical alert left unacknowledged is escalated to the primary clinician's department head (about 15 minutes) and then to the escalation contacts (about 30 minutes). Acknowledging or resolving stops escalation.

### 42. Monitoring devices
**Where:** Virtual care › Virtual care › Monitoring devices · **Route:** `/rpm/devices` · **Used by:** Doctor, Nurse (`rpm.read`, `rpm.manage`)

**Purpose.** Keep the devices that send readings from home.
**What it shows.** Devices (search by serial number or patient; show devices in use, including retired, or **Not given to a patient**) with type, patient, last contact and a **Silent** marker.
**What you can do.** **Register device** (serial number, type such as BP monitor, glucometer, pulse oximeter, weight scale, thermometer or ECG patch, maker, model); the key is shown once; **Issue a new key**; give or take back a device; **Retire device**.
**Rules and checks.** A device may only report what it measures. A reading taken before the device was assigned to the patient is rejected. Retiring a device stops its key working.

### 43. Monitoring programmes
**Where:** Virtual care › Virtual care › Monitoring programmes · **Route:** `/rpm/programs` · **Used by:** Doctor, Nurse (`rpm.read`; changing needs `rpm.manage`)

**Purpose.** Define each programme's standard alert limits and expected reading frequency.
**What it shows.** Programmes (hypertension, diabetes, cardiac, post-discharge are provided) with kind and expected readings per day.
**What you can do.** **Add programme** and edit one (click a row).
**Rules and checks.** Changes apply to new enrolments; existing enrolments keep their own limits.

## Patient portal

The portal is a separate, mobile-first app for patients, in English, Hindi and Tamil (switchable at any time). Patients see the records of the people registered on their mobile number, and family on other numbers if linked. If the hospital switches the portal or video consultations off, the pages say so; document checks, feedback and unsubscribe links, and the food-ordering cards at the beds, still work.

### 44. Sign-in and portal links
**Where:** Patient portal · **Route:** `/sign-in`, `/link/$token`, `/` · **Used by:** patients (`portal.access` once signed in)

**Purpose.** Sign in with a mobile number and one-time code; no password.
**What it shows.** **Sign in**: enter the 10-digit mobile number the hospital has, then the 6-digit code sent by SMS (**Verify and sign in**; **Send a new code** after a wait that grows; **Change number**). Links to the privacy notice and **Check a prescription or report**. A link sent by staff (`/link/$token`) shows the hospital and the masked number and offers **Send code**.
**What you can do.** Request and enter a code; leave through the link.
**Rules and checks.** The page never says whether a number is registered. A browser check runs silently before a code is asked for or given. Too many codes asked show a wait message. A link works for 7 days and itself signs nobody in. Records on a number the hospital has not verified are not shown until the patient confirms with the date of birth or UHID (**Confirm details**, limited tries per day). Idle sign-out happens after 20 minutes without activity (never during a video call).

### 45. Home
**Where:** Patient portal · **Route:** `/home` · **Used by:** patients

**Purpose.** What needs attention now and the most used actions.
**What it shows.** A greeting and whose records are shown; a ready video consultation with **Join now**; a notice for records waiting to be confirmed; **Next appointment**; **Bills to pay** with the amount; **Recent reports** and **Recent prescriptions**.
**What you can do.** **Book an appointment**, **Video consultation**, **See reports**, **Pay bills**, **Prescriptions**, **Health records**; switch family member from the header.

### 46. Find a doctor (and booking)
**Where:** Patient portal · **Route:** `/doctors`, `/doctors/$doctorId` · **Used by:** anyone (signing in is needed only to confirm a booking)

**Purpose.** Find a doctor and book a visit or video consultation.
**What it shows.** Search by name or speciality, filters (speciality, language, branch, video only), and doctor cards with fee and next free time. A doctor page shows about, fees (first visit, follow-up within the follow-up period), weekly OPD timings and a booking panel: how (at the hospital or video call), branch, day strip, time slots by morning, afternoon and evening.
**What you can do.** **Book a time**; confirm the appointment (for whom, visit type First visit or Follow-up, reason, payment **Pay online now** or **Pay at the hospital**, video consent for video visits); **Sign in to book**; join a waiting list when no times are free; reschedule from an existing appointment.
**Rules and checks.** Online booking closes a set number of minutes before a time and opens a set number of days ahead (shown on the page). Choosing a time while signed out goes to sign-in and returns to the same time. A video appointment needs the patient's agreement to a video consultation.

### 47. Appointments
**Where:** Patient portal · **Route:** `/appointments`, `/appointments/$appointmentId` · **Used by:** patients

**Purpose.** Manage appointments.
**What it shows.** Tabs **Upcoming** and **Past**, plus **Waiting list** entries. An appointment shows number, date and time, where (hospital or video), visit type, fee and payment (**Not paid yet**, **Paid online**, **Pay at the hospital**), status (Booked, Confirmed, Checked in, With the doctor, Completed, Cancelled, Missed, Moved to another time) and, if paid online, the payment receipt.
**What you can do.** **Pay** online; **Change time** (reschedule); **Cancel appointment** with an optional reason; **Go to the video consultation**; **Leave waiting list**; **Book now** when a waiting-list time opens up; **Book an appointment**.
**Rules and checks.** Pay, change and cancel show only when the hospital allows them for that appointment. While video is switched off, a video appointment can only be cancelled. Patients are asked to arrive 15 minutes early. If a payment window is closed early the patient can try again or **Check payment status**; money taken for a failed payment is returned by the bank.

### 48. Video consultations
**Where:** Patient portal · **Route:** `/video`, `/video/$sessionId`; guest link `/telehealth/$sessionId` · **Used by:** patients; anyone holding the SMS or WhatsApp join link

**Purpose.** See the doctor from home. (The doctor's side is in `02-op-doctors-desk.md`.)
**What it shows.** Sessions **Upcoming** and **Earlier** with status (Scheduled, In the waiting room, In progress, Completed, Cancelled, Missed) and when joining opens. Joining shows a device check (camera and microphone preview, level bar, test sound), then the waiting room, then the call with chat.
**What you can do.** **Join now**; **Join the waiting room** or **Join with audio only**; **Leave** and rejoin while the consultation is open; **Book a video consultation**. A link holder first enters their own name (2 to 60 characters).
**Rules and checks.** The doctor admits the patient. Problems with permission, a missing or busy camera, an insecure page or an unsupported browser are explained in plain words. A guest the doctor declines or removes cannot rejoin; too many failed joins block new ones for 15 minutes. A call already on screen is never cut off if the hospital switches video off.

### 49. Reports
**Where:** Patient portal · **Route:** `/reports`, `/reports/$kind/$reportId` · **Used by:** patients

**Purpose.** Read released lab, scan and heart test reports.
**What it shows.** Reports filtered by **All**, **Lab tests**, **Scans and X-rays**, **Heart tests**. A lab report shows each result with its normal range, a plain-words flag (Normal, Below normal, Above normal, Much lower or higher: needs attention), the previous result and a summary of how many are outside range; culture reports show the germ and which antibiotics work. Reports show who signed them, any later changes, and a verification code and QR.
**What you can do.** **Download PDF** (the hospital's official copy) or print.
**Rules and checks.** Reports appear as soon as they are released and the patient is also sent an SMS. A report with results still pending is marked "Some results pending". Reports in protected categories show only on the patient's own number.

### 50. Prescriptions
**Where:** Patient portal · **Route:** `/prescriptions`, `/prescriptions/$prescriptionId` · **Used by:** patients

**Purpose.** View prescriptions and ask for refills.
**What it shows.** Prescriptions with status (Valid, Cancelled by the doctor), doctor, medicines (dose, how often, days, quantity, instructions) and a QR code the pharmacist scans.
**What you can do.** **Download PDF** or print; **Request a refill** (preferred collection date within 30 days, note to the pharmacy); see refill history (Waiting for the pharmacy, Approved, Not approved, Cancelled).
**Rules and checks.** Where the hospital requires the doctor's digital signature and there is none yet, the page shows no print, PDF or QR code and says the doctor has not signed it. A refill is offered only while refills remain and the prescription is valid.

### 51. Bills
**Where:** Patient portal · **Route:** `/bills`, `/bills/$billId`, `/payment-return` · **Used by:** patients

**Purpose.** See bills, pay online and keep receipts.
**What it shows.** Bills filtered **To pay** or **All bills**, with **Amount due**; a bill shows services and items, discounts, GST, round off, the insurer's share and the patient's share, paid so far and amount due, receipts, **Online payments** (with the gateway payment ID) and **Refunds** with where each stands (Asked for, Approved, Paid, With your bank, Credited and so on).
**What you can do.** **Pay** online; **Download PDF** or print a bill; print a receipt; **Check payment status**.
**Rules and checks.** The portal never handles card numbers or UPI PINs; the server confirms each payment with the gateway. A hospital in training mode takes no real money. If online payment is unavailable the patient can pay at the billing counter, quoting the bill number.

### 52. Health records
**Where:** Patient portal · **Route:** `/records`, `/records/discharge/$summaryId`, `/records/request` · **Used by:** patients

**Purpose.** A summary of the patient's recorded health information.
**What it shows.** Allergies, health conditions, recent visits (OPD, hospital stay, emergency, video, check-up), vaccinations and discharge summaries. A discharge summary shows diagnosis, stay, procedures, tests, condition, medicines to take home, advice and follow-up.
**What you can do.** Download or print a discharge summary; **Book the follow-up visit**; **Request a copy of your records** (purpose: own records, insurance claim, treatment elsewhere, legal matter, other; and what is needed, up to 1000 characters).
**Rules and checks.** The request is sent to the hospital; this screen does not release records itself. Which staff screen handles it was not checked (medical records are in `05-emergency-and-specialty-care.md`).

### 53. Feedback (My feedback)
**Where:** Patient portal · **Route:** `/my-feedback`, `/my-feedback/$formId` · **Used by:** patients

**Purpose.** Give feedback and follow a complaint.
**What it shows.** Available feedback forms by hospital and **Feedback you have given**, with average rating, would-recommend score and, for low scores, the complaint number and its status (Received, Being looked into, Resolved, Closed).
**What you can do.** **Give feedback** (star ratings, recommendation 0-10, comment, **Please call me back about this** with a phone number).
**Rules and checks.** At least one question must be answered. The hospital sees this feedback is from the patient so it can follow up. Leaving a phone number is required for a call-back.

### 54. Profile, family and message choices
**Where:** Patient portal · **Route:** `/profile`, `/profile/preferences`, `/profile/family` · **Used by:** patients

**Purpose.** Details, language, message choices and family access.
**What it shows.** Name, age, gender, date of birth, blood group, mobile number; language; links to family members, messages, privacy and **Check a document**; **Sign out**.
**What you can do.** Change language; in **preferences**, choose health offers, service updates by SMS and WhatsApp; in **family**, add a relative on another number (their UHID, number and relation, then the code sent to them), **Remove** a relative, or **Stop sharing** with an account that sees your records.
**Rules and checks.** Consent to messages can be given only by the patient on a sign-in that identifies them; switching off works from any account that sees the patient. The WhatsApp choice can be changed only from the patient's own number. Details are corrected at the hospital front desk or by a correction request.

### 55. Your privacy
**Where:** Patient portal · **Route:** `/my-privacy`, `/my-privacy/data`, `/my-privacy/requests`, `/my-privacy/requests/new`, `/my-privacy/requests/$requestId`, `/my-privacy/nominee`, `/my-privacy/consents`, `/my-privacy/notices/$noticeId` · **Used by:** patients

**Purpose.** Exercise rights under the Digital Personal Data Protection Act 2023.
**What it shows.** Breach notices first, then: **the data we hold** (a summary by kind of record with purpose and how long it is kept; print or save as PDF), requests, nominee, consents given through a consent manager (in force, withdrawn, ended, not started), and whom to contact.
**What you can do.** Raise a **correction**, **erasure** or **concern** request (for yourself, a child or a family member) and follow its reply; **Withdraw** a request; name, replace or remove a **nominee**; **Withdraw this consent**; read a breach notice in full.
**Rules and checks.** A nominee can be named only by the patient on a verified number that is theirs alone. New requests are limited until earlier ones are answered. Privacy staff handle requests in `09-people-insights-admin.md`.

### 56. Public pages (privacy notice, rate list, check a document)
**Where:** Patient portal · **Route:** `/privacy`, `/rates`, `/verify`, `/verify/prescription/$token`, `/verify/$kind/$code` · **Used by:** anyone, no sign-in

**Purpose.** Open information a patient or pharmacist can read without an account.
**What it shows.** The privacy notice in plain language (what is used, why, who sees it, how long, rights, grievance officer); the **Rate list** each facility displays at its counter (registration, consultation fees in person and by video, rooms per day, packages; search; choose a branch); **Check a document**: choose prescription, lab report, scan report or heart test report and enter or scan the code to see whether it is genuine.
**What you can do.** Search the rate list; **Download PDF** or print it; check a document.
**Rules and checks.** The check shows authenticity details only, never results; a cancelled prescription is shown as cancelled and must not be used to dispense; a revised report says to use the latest copy. A prescription signed with a digital certificate also shows the signer and whether the certificate chains to the licensed authority.

### 57. Link pages (feedback links and unsubscribe)
**Where:** Patient portal · **Route:** `/feedback/$token`, `/feedback/form/$token`, `/unsubscribe/$token` · **Used by:** anyone holding the link, no sign-in

**Purpose.** Let a patient answer feedback or stop marketing messages from a link, with no account.
**What it shows.** The personal feedback link (sent by SMS after a visit or stay) shows the form for that visit. The QR poster form (`/feedback/form/$token`) works the same way anonymously; with `?kiosk=true` on a kiosk tablet it resets itself after each response. The unsubscribe link asks for one tap to confirm.
**What you can do.** Submit feedback; confirm **unsubscribe**.
**Rules and checks.** A personal link is single use and expires after 14 days; a QR or kiosk answer is anonymous unless the patient asks for a call-back. Opening an unsubscribe link changes nothing until the patient confirms. A link that is not valid shows one generic message.

### 58. Food ordering at the bed (the bed's QR card)
**Where:** Patient portal · **Route:** `/room-order/$token` · **Used by:** anyone at the bed with the card, no sign-in

**Purpose.** Order food from the canteen to the bed; what is delivered goes on the patient's hospital bill.
**What it shows.** The bed (ward · room · bed) and the hospital; the canteen's menu by section, with veg or non-veg marks, prices ("+ 5% GST" where GST is added) and items sold out; the order being put together with its total, the note that nothing is paid now, and the most a bed can order in a day; below, the orders placed from this phone and where each stands (sent to the canteen, being made, on the way, delivered with what was added to the bill, or cancelled and why).
**What you can do.** Choose items and how many; say who the food is for (the patient, or the attendant staying with them); add a note for the kitchen (200 characters); **Place order**; **Cancel order** until the canteen takes it on.
**Rules and checks.** A browser check runs before the order goes. An order holds up to 20 items and up to 20 of each; a bed has at most 3 orders on the way at once, and a stay up to ₹2,000 of room orders a day (the hospital's setting). Food for the patient is not taken while the patient is nil by mouth or on tube feeding; food for the attendant still is. A bed with nobody admitted, a card no longer in use and a canteen switched off each show a notice instead of the menu. The page shows nothing about the patient, and the phone remembers its orders for a day.

## Dashboard tiles and shortcuts

Quick actions (shown on the home dashboard when the user holds the permission):
- **Take an ambulance call** — `/ambulance` (`ambulance.dispatch`): record the call and send a vehicle.
- **Weigh a waste bag** — `/bmw` (`bmw.record`): bar-code and weigh a bag.
- **Canteen billing** — `/canteen` (`canteen.sales.create`): quick sale with GST receipt.
- **Ask for a cleaning** — `/housekeeping` (`housekeeping.request`): a spill, a terminal cleaning or anything else.
- **Report equipment breakdown** — `/assets/tickets` (`assets.read`): tell biomedical engineering.
- **Today's follow-up calls** — `/crm/follow-ups` (`crm.followups.manage`).
- **Record a complaint** — `/feedback/complaints/new` (`feedback.complaints.manage`).
- **Report an incident** — `/quality/report` (`quality.incidents.report`).
- **Video consultations** — `/telehealth` (`telehealth.consult`, when video is on).

Dashboard widgets:
- **Canteen today** (`canteen.reports.read`).
- **Equipment needing attention** (`assets.maintenance` or `assets.manage`, wide).
- **Feedback NPS this month** (`feedback.read`).
- **Open incidents** (`quality.incidents.manage`).
- **Video consultations today** or **My video consultations today** (`telehealth.sessions.read`, wide, when video is on).
- **Remote monitoring alerts** (`rpm.read`, wide).

Linen and laundry, Mortuary and the CRM, Patient 360 and campaign screens have no quick action or widget.
