# Pharmacy, stores, purchase, billing and insurance

This part covers the money and stock side of the hospital: the pharmacy counter and its statutory registers, the stores that hold stock, purchasing from vendors, the cashier desk and billing back office, insurance and TPA claims, and doctors' revenue-share fees. It is used by pharmacists, store keepers, purchase officers, cashiers and billing staff, the accountant, the insurance desk and the finance team. Several screens work on "maker-checker": the person who raises a change cannot approve it, and a second person with the approval permission must.

Roles are named as in the role list (Pharmacist, Store keeper, Purchase officer, Cashier, Billing, Accountant, Insurance desk and so on). Hospital administrators also hold most permissions by default and are the only default holders of two approvals: stock adjustments (`inventory.adjustments.approve`) and purchase orders (`purchase.approve`).

Screens covered elsewhere and only mentioned here: the e-prescription dispensing queue (`/pharmacy/queue`), ward indents and IP issues (`/pharmacy/ward-indents`, `/pharmacy/ip-issues`) in 03-inpatient.md and 02-op-doctors-desk.md; OP billing (`/billing/op`) in 02-op-doctors-desk.md; in-patient accounts and advances (`/billing/ip`, `/billing/deposits`) in 03-inpatient.md.

## How the work flows

**Pharmacy counter**
1. The pharmacist opens **Counter sale**, searches or scans medicines, picks batches (earliest expiry first), takes payment and prints the GST invoice.
2. Prescription dispensing from the doctor's e-prescription happens in the dispensing queue (see 02-op-doctors-desk.md); the resulting invoice appears in **Invoices and returns**.
3. Later corrections go through **Invoices and returns**: collect a balance, take items back, or ask to cancel today's invoice.
4. Every H1, X and NDPS movement is written to **Drug registers** and **Narcotic accounts (NDPS)** automatically; drug safety follows through **Adverse drug reactions**, **Recall trace** and **Refill requests**.

Pharmacy sale status: **Paid** · **Part paid** · **On credit** · **Cancelled**. Refunds and cancellations wait for someone who approves refunds. The Status filter on Invoices and returns offers All, Paid, On credit and Cancelled, not Part paid (the pharmacy team's request): part-paid invoices show under All and under **Only with balance due**.
Refill request: **Waiting** → **Approved** (a new queue entry) / **Rejected** / **Cancelled**.
Adverse drug reaction: **Draft** → **Submitted** (shown as "Sent").
Narcotic shift count: **Counted** → **Witnessed**.

**Stores and purchasing**
1. Item master, categories and stores are set up first (**Item master**, **Item categories**, **Stores**).
2. Low stock shows in **Inventory reports › Reorder**, which can raise a purchase requisition. A requisition is approved, then turned into a purchase order.
3. The purchase order is approved by a second person, sent to the vendor, and goods are received on **Goods receipts** against it. Posting a receipt (after a second person checks it) puts the batches into stock.
4. Stock moves on through **Indents** (sub-store or department asks, central store issues), **Transfers** between stores, and corrections through **Stock counts** and **Adjustments**.
5. Supplier invoices are settled on **Supplier payments**.

Requisition: **Waiting for approval** → **Approved** → **Ordered**; side exits **Rejected**, **Cancelled**.
Purchase order: **Draft** → **Awaiting approval** → **Approved** → **Sent to vendor** → **Partly received** → **Closed**; side exits **Cancelled** (only before any receipt), "returned for correction" back to **Draft**, short-close.
Goods receipt: **Draft** (sent for approval) → **Posted**; **Cancelled**.
Indent: **Pending** → **Approved** → **Partially issued** → **Issued**; side exits **Rejected**, **Cancelled**, **Closed** (short-closed).
Transfer: **In transit** → **Received**; **Cancelled**.
Stock count: **Counting** → **Submitted** → **Adjusted**; **Cancelled**.
Adjustment: **Waiting for approval** → **Approved** / **Rejected**.

**Billing**
1. A cashier opens a **Cash shifts** shift, then bills and collects at OP billing or on a bill (**Bills**), and receipts are listed in **Receipts**.
2. Discounts above the giver's limit wait in **Discount approvals**; refunds are requested, approved and paid out in **Refunds**; bad bills are fixed by credit notes, debit notes or cancellation on the bill.
3. At the end of the shift the cashier declares the drawer; the accountant reads the **Day-end report**.
4. The accountant checks online and card/UPI money against the bank (**Gateway reconciliation**, **Card and UPI settlements**), posts the day book to Tally (**Tally export**), and prepares **GST e-invoices** and **GST returns**.
5. Prices are kept in **Tariffs**, **Packages** and **PM-JAY procedures**, and shown to patients through **Rate list**.

Bill: **Draft** → **Unpaid** → **Partly paid** → **Paid**; side exits **Cancelled**, **Cancelled, refunded**.
Refund: **Awaiting approval** → **Approved, to pay** → **Paid**; side exit **Rejected**.
Discount request: **Awaiting decision** → **Approved** / **Rejected** / **Withdrawn**.
Cash shift: **Open** → **Closed** (a large shortage shows **Closed — shortage awaiting supervisor**, then **Closed — shortage accepted**).
Online payment link: **Waiting for payment** → **Paid**; side exits **Failed**, **Expired**, **Cancelled**.
Chargeback: **To answer** → **Evidence sent** → **Won** / **Lost**.
Tally day: **Waiting to post** → **Posted to Tally** (or **Waiting for file import** → **Imported from file**; **Failed**).
E-invoice: **Needs an IRN** → **IRN recorded** → **IRN cancelled**.

**Insurance**
1. The patient's policy is recorded in **Patient policies** and checked by a second person.
2. For a cashless admission the desk raises a **Pre-authorisation**, submits it, answers insurer questions, and records the approval (and enhancements if the stay costs more). The stay's provisional bill goes to the insurer with an enhancement or for the final authorisation (→ see 03-inpatient.md, In-patient account).
3. After the bill is finalised, the desk raises a **Claim**, records the insurer's questions, approval and every settlement or deduction.
4. **Receivables ageing** shows what insurers still owe and for how long.

Pre-authorisation: **Draft** → **Waiting for insurer** → (**Insurer asked a question** ⇄ **Waiting for insurer**) → **Approved** / **Partly approved** / **Rejected**.
Claim: **Submitted** → (**Insurer asked a question**) → **Approved, awaiting payment** → **Partly settled** → **Settled**; side exit **Rejected**.

**Doctor fees**
1. **Sharing rules** say what share of each bill line a doctor earns (rules are approved by a second person).
2. Shares accrue automatically on finalised bills (**Fee accruals**).
3. The accountant prepares a payout for a doctor and period, a second person approves it, and it is then recorded as paid (**Doctor payouts**). **Fee statements** can be printed for the doctor.

Payout: **Awaiting approval** → **Approved, to pay** → **Paid**. Accrual: **Unpaid** → **In a payout** → **Paid**; **Reversed** (bill cancelled).

---

## Pharmacy

### 1. Pharmacy (Overview)
**Where:** Pharmacy & stores › Pharmacy › Overview · **Route:** `/pharmacy` · **Used by:** Pharmacist (`pharmacy.queue.read`, `pharmacy.sales`, `pharmacy.ip.issue`)

**Purpose.** The pharmacist's home: pending work, today's takings and the stock about to expire. Numbers refresh as prescriptions arrive.

**What it shows.**
- Tiles: **OP prescriptions waiting**, **IP prescriptions** (to issue to the wards), **Partly dispensed**, **Ward indents**, **Refill requests**, **Average wait** (prescription arrival to dispensing, today), **Sales today** (invoices and refunds), **Expiring in 90 days** (value at MRP and batch count).
- **Takings today by payment mode** (a bar chart, refunds not included).
- **Expiring soonest**: medicine with its batch under it, expiry, quantity, value at MRP and store for the ten batches expiring first within 90 days. **Export** downloads every batch expiring within 90 days in the chosen pharmacy, or in all pharmacies, as Excel, CSV or PDF (those who may download the stock reports: Pharmacist, Hospital administrator, Accountant, MIS analyst).

**What you can do.** Click a tile to open its queue (dispensing queue, IP prescriptions, ward indents, refund requests, invoices). **Counter sale** and **Dispensing queue** buttons at the top. When the user works in more than one pharmacy, a **Pharmacy** picker narrows the figures (default: all pharmacies).

**Rules and checks.** The **Sales today** tile opens **Invoices and returns** only for users who can sell.

### 2. Counter sale
**Where:** Pharmacy & stores › Pharmacy › Counter sale · **Route:** `/pharmacy/sale` · **Used by:** Pharmacist (`pharmacy.sales`)

**Purpose.** A point-of-sale for over-the-counter and walk-in sales: scan or search, pick batches, take payment and print a GST invoice. Hot keys: F2 to search or scan, F9 to complete the sale.

**What it shows.**
- A search box and a **Cart** with medicine (schedule and cold-chain flags, generic name, strength, stock), **Quantity**, **Batch** and **Amount**.
- Right-hand panels: **Customer**, **Paper sale**, **Prescription**, **Controlled medicines** (when relevant), **Bill** (discount, totals with GST, payment).
- A message offering to **Restore it** or **Discard** an unfinished cart left on this computer.

**What you can do.**
- **Add medicines** by barcode or name. Scanning the same item again adds one; out-of-stock items are refused with a hint to use another store or an indent.
- **Pick a batch** per line, or leave it to the system (earliest expiry first).
- **Customer** — **Walk-in** (optional name and mobile) or **Registered patient** (patient search; only registered patients can pay later by credit and appear in their medication history). **B2B invoice** switch for a GST-registered buyer: buyer GSTIN, legal name, address with PIN, and "Dispatched to" state (another state charges IGST, otherwise CGST and SGST).
- **Prescription** — prescriber, registration number, date and reference. Required for prescription-only medicines.
- **Paper sale** — tick **Sale written on paper during a downtime** and give the paper sale number and time; the invoice carries those, and stock comes off now.
- **Discount %** — up to the hospital limit (the screen says usually 10%).
- **Payment** — one or several of **Cash**, **Card**, **UPI**, **Credit**; for card and UPI, an RRN/approval code or UTR (or a payment taken on the terminal). Optional **Cash received** works out the change.
- **Complete sale** (F9) — posts the invoice, takes stock off and opens **Sale complete** with **Print receipt** and **New sale**. A **Print receipt automatically** switch is on the page.

**Rules and checks.**
- Schedule H, H1 and X medicines need a prescriber name. H1, X and NDPS medicines also need the buyer's name (or the patient) and a tick on "I have seen the original prescription and checked the buyer"; they go into the controlled-drug register.
- An allergy and interaction check runs against a registered patient's allergies and current medicines (or line against line for walk-ins). A blocking finding must be overridden with a written clinical reason; warnings are only shown.
- If a batch is chosen while an earlier-expiring batch still has stock, the system refuses unless a reason of at least 10 characters is given, or you pick in expiry order.
- A batch that expires within 90 days is never sold; the system passes over it, and it is greyed in the batch list. When only short-dated stock of the medicine is left, the sale is refused, and no reason changes that. A sale entered from paper has already been handed over, so it needs only **Reason for selling *medicine* short-dated** (at least 10 characters, recorded). The same holds for out-patient prescriptions (→ see 02-op-doctors-desk.md); issues to the wards keep their own rule.
- Payments must add up to the bill; credit needs a registered patient; a balance left over is shown before you complete.
- The sale can be completed only when blockers (shown under the button) are cleared.
- Leaving the screen with a cart asks first.

### 3. Invoices and returns
**Where:** Pharmacy & stores › Pharmacy › Invoices and returns · **Route:** `/pharmacy/sales` · **Used by:** Pharmacist (`pharmacy.sales`, `pharmacy.returns`)

**Purpose.** Find pharmacy invoices to reprint, take back items, collect a balance or ask for a cancellation.

**What it shows.** A list for today (or a chosen date range): time, invoice number, customer (or "Walk-in", with the Rx number), type, amount, due, returned and status. Filters: search (invoice number, name or UHID), **From**/**To**, **Pharmacy**, **Type** (prescriptions or counter sales), **Status**, **Only with balance due**. A whole invoice number is found whatever its date. Opening an invoice shows a side panel with patient, prescriber, medicines (batch, expiry, quantity and returned quantity, MRP, GST), MRP value, discount, taxable value, CGST/SGST or IGST, B2B buyer, round-off, paid, balance due, returned and refunded, a **Payments** table and a **Returns** table.

**What you can do.**
- **Take a return** (also **Returns and reprints** on Counter sale) — lists the last 30 days with a **Return items** button on each invoice, which opens the return form.
- **Print again** — prints a duplicate copy.
- **Collect ₹…** — records a payment against the balance (**Paid by** cash, card or UPI; reference or terminal; amount up to the balance).
- **Return items** — pick the quantity per medicine, whether each pack goes **Back on shelf** (expired packs never do), and a **Reason**. A return that pays money back, or writes stock off, becomes **Ask for approval** and waits for someone who approves refunds; one that only reduces the balance due is made at once. The refund first clears any balance due, then goes back the way the sale was paid (a card payment to the card, never cash).
- **Cancel invoice** — asks for approval to void the invoice, pay back the way it was paid and put stock back to the original batches (a prescription returns to the queue).
- **New counter sale** at the top.

**Rules and checks.**
- Only today's invoices can be cancelled, and not ones that already have returns; after midnight use a return.
- The person who sold the invoice or took its payment cannot ask for its cancellation or take its returns; another pharmacist must, signed in with their own login. The invoice says so.
- A return or cancellation already waiting for approval disables a second one.

### 4. Drug registers
**Where:** Pharmacy & stores › Pharmacy › Drug registers · **Route:** `/pharmacy/registers` · **Used by:** Pharmacist (`pharmacy.registers`)

**Purpose.** The statutory registers (Drugs and Cosmetics Rules, NDPS), kept automatically from every receipt, sale, issue, return, transfer and adjustment. Read-only.

**What it shows.** Two tabs. **Controlled drugs (H1, X, NDPS)**: date and time (with the movement and who recorded it under it), drug (schedule, batch, expiry), in, out, running balance, patient (with UHID; hover shows the address), prescriber and registration number, document with prescription number and remarks. **Schedule H supplies**: date, document and source, patient, prescriber with prescription number, drug with batch, quantity. Filters: **From**/**To** (defaults to the current month), **Pharmacy**, and on the controlled tab **Schedule** (H1 or X) and **Drug**.

**What you can do.** **Download CSV** for inspections (opens in Excel). A confirmation warns that the file contains patient names, UHIDs and addresses and that the download is recorded in the audit log with your name.

**Rules and checks.** At most one year can be downloaded at a time; a longer period shows a warning and disables the button.

### 5. Recall trace
**Where:** Pharmacy & stores › Pharmacy › Recall trace · **Route:** `/pharmacy/recall-trace` · **Used by:** Pharmacist (`pharmacy.registers`)

**Purpose.** From a recalled batch to every patient it reached (OP dispensing, counter sales, ward issues), and which stores still hold it.

**What it shows.** After a trace: a title with the number of patients and how much is still with patients; a table of when, how (OP, counter, ward), document, patient and UHID, phone, given, back and kept; and **Stores still holding it** with on-hand quantity and whether the batch is **Held on recall**, **On hold**, or **Not held: hold it in Stock**.

**What you can do.** Pick the **Item**, type the **Batch number on the recall notice** and press **Trace**. **Print call-back list** prints the patients to call.

**Rules and checks.** Each run is recorded with the user's name and the batch, and the list shows patient names and phone numbers. To hold unheld stock, use **Stock and batches** (screen 10).

### 6. Adverse drug reactions
**Where:** Pharmacy & stores › Pharmacy › Adverse drug reactions · **Route:** `/pharmacy/adr` · **Used by:** Doctor, Nurse, Pharmacist report (`pharmacy.adr.report`); Pharmacist, Quality manager assess and send (`pharmacy.adr.manage`)

**Purpose.** Report suspected adverse drug reactions and send them to the ADR monitoring centre (PvPI).

**What it shows.** A list of reports: number, patient, reaction, **Serious** (and "Send by" date for a serious draft), status (**Draft** or **Sent · causality**). Reporters see only the reports they raised; managers see every report in the hospital. A red banner counts serious reactions past 15 days and not yet sent. Opening a report shows reaction, dates, outcome, seriousness, drugs (suspected or concomitant, batch, dose) and, once sent, the date, causality and reference.

**What you can do.**
- **Report a reaction** — patient, the reaction, started/stopped/"Hospital learned of it" dates, outcome, weight, **Serious because** (death, life-threatening, hospitalisation, disability, congenital anomaly, required intervention, other medically important), drugs (shortcuts to medicines the patient was recently given, with dose, route, frequency, dates, dechallenge/rechallenge), tests, history and designation.
- **Correct** a draft.
- **Print the PvPI form.**
- **Assess and send** (managers) — choose the WHO-UMC causality (Certain, Probable / likely, Possible, Unlikely, Conditional / unclassified, Unassessable / unclassifiable), the date sent and the AMC or VigiFlow reference.

**Rules and checks.** A serious reaction is due within 15 days. "Sent" means the hospital records that it was sent; the screen does not itself transmit to the centre (it records the date and reference you give).

### 7. Narcotic accounts (NDPS)
**Where:** Pharmacy & stores › Pharmacy › Narcotic accounts (NDPS) · **Route:** `/pharmacy/ndps` · **Used by:** Pharmacist (`pharmacy.registers`); Nurse, Pharmacist for shift counts (`pharmacy.ndps.count`)

**Purpose.** The narcotic accounts of every drug marked NDPS or Schedule X in the item master (and morphine, fentanyl, methadone, oxycodone, codeine and hydrocodone): the store's daily account, each patient's record, the annual return, and the count at each change of shift.

**What it shows.** Four tabs. **Daily account (3H)**: for a store and date, per drug the opening, received, dispensed, other out and closing quantity. **Annual return (3J)**: per drug 1 January, received, consumed, written off, 31 December and the estimate for next year. **Patient record (3E)**: every narcotic given to a chosen patient (kept for two years, rule 52H) with date, drug and batch, quantity, prescriber and prescription. **Shift counts**: counts with store, counted by, drugs counted and status (**Waiting for a witness** or **Witnessed by …**; a difference shows in red).

**What you can do.**
- **Download CSV** on the daily and annual tabs (confirmation: the file names patients and the download is audited).
- **Count** (shift counts tab, `pharmacy.ndps.count`) — choose the store and key in the quantity counted in the cupboard for every drug; the register balance is compared after the count is saved.
- **Witness** — a second person recounts and witnesses it; if the count differs from the register an **Explanation** is required, and the pharmacist in charge is told.

**Rules and checks.** Users with only the shift-count permission see just the **Shift counts** tab. Counting is blind: the register balance is not shown while you count. A difference cannot be witnessed without an explanation.

### 8. Refill requests
**Where:** Pharmacy & stores › Pharmacy › Refill requests · **Route:** `/pharmacy/refills` · **Used by:** Pharmacist (`pharmacy.refills`)

**Purpose.** Chronic-medication refills asked for on the patient portal or raised at the counter.

**What it shows.** Requests filtered by **Status** (default **Waiting for a decision**): patient and UHID, prescription (opens the queue entry), source (**Patient portal** or **Counter**), requested, "Wants it on", notes or rejection reason, status.

**What you can do.**
- **Approve** — uses one of the prescription's authorised refills and puts the full prescription in the dispensing queue; the patient gets an SMS/WhatsApp that it is being prepared. The allergy and interaction check runs first; a blocking finding needs a reason (**Approve anyway**). If the prescriber's registration has lapsed a clinical reason is asked.
- **Reject** — with a reason the patient sees on the portal.
- **Open refill** — jumps to the queue entry (see 02-op-doctors-desk.md).

### 8a. GST registration
**Where:** Pharmacy & stores › Pharmacy › GST registration · **Route:** `/pharmacy/gst-registration` · **Used by:** Hospital admin (`pharmacy.gst.configure`)

**Purpose.** The pharmacy's own GSTIN, the names its tax invoices print, and the day it starts selling under them instead of the hospital's GSTIN.

**What it shows.** Whether a registration is set, planned for a later day or in use, and the four fields: **GSTIN**, **Start date**, **Legal name** and **Trade name** (only when it differs from the legal name).

**What you can do.**
- **Save** — the GSTIN, legal name and start date together. Starting today asks first: it cannot be taken back.
- **Cancel a planned registration** — before its start date, empty every field and save.

**Rules and checks.** The hospital's own GSTIN must be set first. The pharmacy's must be a valid GSTIN of the same state, and not the hospital's. The start date is today or later. From that day the GSTIN and the date cannot change; the names can. The pharmacy's invoices then take their own number series. Its Tally company is set apart, under **Tally export › Ledgers and voucher types**.

### 9. Medical camps
**Where:** Pharmacy & stores › Pharmacy › Medical camps · **Route:** `/pharmacy/camps` · **Used by:** Pharmacist (`pharmacy.camps`)

**Purpose.** Medicines given free of cost at medical camps (village camps, school screenings, eye camps): they leave the pharmacy's stock with no bill, and every camp's medicines can be accounted for.

**What it shows.** Camps, newest first, filtered by **State** (Open, Closed, Cancelled) and searched by name, place or number: camp day, camp, place, people seen, value given at cost and at MRP, state. Opening a camp shows its details, each medicine issued, what came back and what was given, and every issue with its batches.

**What you can do.**
- **New camp** — name, camp day, place, organiser or sponsor, doctor in charge, the pharmacy the medicines come from (the OP pharmacy; the IP pharmacy is not offered), people seen (can wait until it is closed), notes.
- **Issue medicines** — add medicines and quantities; the batch expiring first goes first, and nothing is billed. Schedule H1, X and narcotic medicines are not issued to camps. When the store has less than asked, the rest goes and the screen says what was short.
- **Take back unused** — what came home unused goes back into the batch it left, with a reason. A damaged pack is taken back and then written off with a stock adjustment.
- **Camp visitors** — opens the people recorded at the camp, for an administrator (below). Others see only how many.
- **Close camp** — with the number of people seen, never fewer than those recorded by name; left empty, it is their number. What is still out counts as given, and nothing more is issued or taken back.
- **Cancel camp** — for a camp that did not take place, once everything issued to it has been taken back and nobody is recorded at it.
- **Camp medicines report** and **Camp summary report** — open the reports for the camp's day, with export and print.

**Rules and checks.** No invoice, sale or charge is made, and nothing goes to the GST returns or Tally. The reports show the GST paid on what was given (for the accountant). The stock ledger shows each issue and return under the camp issue's number.

### 9a. Record camp visitors
**Where:** Patient services › Camp records › Record camp visitors · **Route:** `/camp-records/enter` · **Used by:** Hospital admin (`camps.records.enter`; the Excel file needs `camps.records.manage`)

**Purpose.** Keep everyone seen at a medical camp: name, age, phone numbers and vital signs.

**What it shows.** The camp (the latest open one is chosen; pick another from the list) with its day, name and place, how many are recorded and how many have no vital signs. Under it, the Excel file and the form for one person at a time. It never lists who was recorded.

**What you can do.**
- **Download Excel format** — the empty file for this camp. Fill one person in each row. The second sheet says what goes in each column. Name, age, phone number (or None) and **May we call later** are needed for everyone.
- **Choose filled file** — HC360 reads the file and shows how many people are in it, who is recorded already, and each cell to correct by its row and column. Nothing is saved yet.
- **Save … people** — saves them all. While a cell needs correcting, nobody is saved: correct it in Excel and choose the file again. A file that grew can be uploaded again; people already recorded are not added twice. Leave the tick on to add those who agreed to a call to the CRM as leads.
- **Save and next person** — for one person, or press Enter. Name, age and phone number are needed; tick **No phone** for a person who has none. **Alternate number** and **Aadhaar number** are optional. Tick **The person agreed** beside an Aadhaar number, and **Agreed that the hospital may call them** when they did. Vital signs taken later are added under **Find camp visitors** (below). The form empties for the next person.
- **Correct this entry** — beside the message that the person was saved, to put right a slip in the last person you entered.

**Rules and checks.** The same name and phone number twice at a camp is asked about first; a family can share a number. The same Aadhaar number twice is asked about too. A value that calls for a doctor at once is shown in red as the person is saved. A camp visitor is not a registered patient and has no UHID. Nobody is added once the camp is closed, so enter paper lists and upload Excel files first. The Excel file is not kept in HC360. It holds health details, so delete it once it is uploaded.

Ask for the Aadhaar number only if the person agrees, and never turn anyone away for not giving it. HC360 keeps the number encrypted; staff see its last 4 digits.

### 9b. Find camp visitors
**Where:** Patient services › Camp records › Find camp visitors · **Route:** `/camp-records` · **Used by:** Hospital admin (`camps.records.manage`)

**Purpose.** Trace a person seen at any camp, and correct their details.

**What it shows.** Everyone recorded at every camp, latest first: name, age, phone numbers (partly hidden), the camp, out-of-range vital signs marked as on the chart, and the day the record is kept until.

**What you can do.**
- **Search** — by mobile number (the person's own or the alternate one), name or the full Aadhaar number.
- **Camp**, **Without vital signs**, **Past the period kept** — narrow the list.
- **Add to CRM** — with a camp chosen: those who agreed to a call become leads in Patient relations, once each, with name, age, phone numbers and the camp. CRM staff and the front office see leads; vital signs and Aadhaar numbers are not passed on.
- **Edit** — click a person to see the numbers in full, correct details or add vital signs, also after the camp is closed.
- **Show in full** (`aadhaar.open`) — opens a person's Aadhaar number. Say why; it is recorded with your name.
- **Entered in error** — takes a person entered twice or by mistake off an open camp, with a reason.

**Rules and checks.** Records are kept 5 years from the camp's day (Privacy › Retention, Camp records), then listed for the hospital to decide on; nothing is deleted by itself. Every look at the list or a person is recorded.

---

## Stores and inventory

At a pharmacy login this menu is for the pharmacy's masters: those who keep the drug registers (`pharmacy.registers`), the item master (`inventory.items.manage`) or a store (`inventory.indents.issue`). The Pharmacist keeps the registers as delivered; once a hospital unticks them, the counter raises indents and sends stock from the shortcuts on its home. The links are hidden, not blocked. Other roles see the menu as before.

### 9. Store overview
**Where:** Pharmacy & stores › Stores and inventory › Store overview · **Route:** `/inventory` · **Used by:** Pharmacist, Store keeper, Purchase officer (`inventory.stock.read`)

**Purpose.** The store manager's dashboard: money in stock, expiry exposure and work waiting.

**What it shows.** Tiles for **Stock value at cost** (and at MRP), **Expiring in 90 days, at cost** (with the batches and their value at MRP), **Expired, not written off**, **Items to reorder**, **Indents waiting**, **Adjustments to approve**, **Transfers in transit**, **Open purchase orders**; and the **Near-expiry stock** list. A **Store** picker (default all stores).

**What you can do.** Click a tile to open the matching report, list or tab. **Send stock** (transfers) and **Raise indent** buttons for those who hold the permissions.

### 10. Stock and batches
**Where:** Pharmacy & stores › Stores and inventory › Stock and batches · **Route:** `/inventory/stock` · **Used by:** Pharmacist, Store keeper, Purchase officer (`inventory.stock.read`)

**Purpose.** Stock position per store: on hand, reserved, usable, expired and value; open an item for its batches.

**What it shows.** For the chosen store: item (with a **Reorder** flag, and its code and type under it), **On hand**, **Reserved**, **Usable**, **Blocked**, **On order**, **Expired**, **Nearest expiry**, **Reorder at**, **Value at cost**. Filters: search (name, code or barcode), **Type**, **Only items to reorder**. Opening an item shows a batch panel: batch, expiry, on hand, reserved, free, supplier, MRP, cost, GST, status (**Usable**, **Expired**, **Reserved**, **Finished**, or the hold reason), and "Set aside for documents".

**What you can do.**
- **Stock ledger** — jump to the item's stock card.
- **Tags** — print pharmacy tags for a batch.
- **Put on hold** — with a reason; a tick marks it as a manufacturer's or regulator's **recall** (released only with a second person's approval), and another tick holds the whole lot in the store. Held stock stays on the shelf but cannot be sold, dispensed, issued or transferred.
- **Release** — a plain hold is released after confirmation; a recalled batch needs **Send for approval** and a pharmacist or administrator who did not ask must approve.

**Rules and checks.** A batch held by a cold-chain excursion shows "Decide on the Cold chain screen" and cannot be released here. Hold and release need `inventory.items.manage` or `inventory.adjustments.approve`. Someone without batch rights sees "Your account cannot see batch details".

### 11. Cold chain
**Where:** Pharmacy & stores › Stores and inventory › Cold chain · **Route:** `/inventory/cold-chain` · **Used by:** Nurse, Pharmacist, Store keeper record (`inventory.cold_chain.record`); Pharmacist, Store keeper manage (`inventory.cold_chain.manage`)

**Purpose.** Refrigerator and freezer temperatures: read twice a day, and every excursion alerted to the store's in-charge.

**What it shows.** Units with store, allowed range, last reading (with out-of-range flag), **Today's checks** (**Morning** and **Evening**), and whether a data logger is feeding it (last heard). A second list, **Excursions to act on**: unit, when, reading, items stored there, action taken, batches on hold. A third, **Where each medicine is kept**: every cold-chain medicine in stock with its store, refrigerator, rack and quantity; one without a place says **Not set**.

**What you can do.**
- **Record** a reading (°C, optional time up to a set number of hours back, note); an out-of-range reading holds the stock in that unit.
- **Register** — the day's readings for a unit, with alert banners.
- **Edit** (managers) / **Add unit** — store, code, name, kind, lowest and highest allowed temperature, data logger (issue a new key; shown once), and **Take out of use** with a reason that says where the stock went.
- **Set rack** / **Change** (managers) — the refrigerator of the store and the rack a medicine is kept on.
- **Record action** — what was done about the stock (anyone who records); **Decide batches** — for each held batch either **Usable: ask for approval** (with at least a minimum-length piece of evidence, e.g. the manufacturer's stability data) or **Discard**.

**Rules and checks.** The rack only says where to look: an out-of-range reading still holds every cold-chain batch in the store, not only those in that refrigerator. A batch is released as usable only with a second person's approval and only once the unit is back in range or taken out of use. Discarding cannot be undone; its free quantity goes to a write-off that an approver must approve. A reading on a unit already out of use is kept but holds nothing.

### 12. Stock ledger
**Where:** Pharmacy & stores › Stores and inventory › Stock ledger · **Route:** `/inventory/ledger` · **Used by:** Pharmacist, Store keeper, Purchase officer (`inventory.stock.read`)

**Purpose.** The stock card: every movement with the running balance, who made it and the document behind it.

**What it shows.** Date and time, item and batch, movement (**Goods receipt**, **Issued**, **Transfer in/out**, **Returned**, **Adjustment**, **Counter sale**, **Dispensed**, **Consumed**, **Expiry write-off**, **Opening balance**), in, out, balance, unit cost, document and the user. Filters: store, item, **From**/**To** (defaults to the last 30 days), **Movement**, **Document or batch**, **Newest first**. Above the list, the **total** of every movement the filters match (not only the page): value in and out at cost and, once one item is picked, its quantity in and out. Different items are counted in different units, so their quantities are not added up.

**What you can do.** **Download for Excel** — every movement the filters match, with its store, unit, values and a total line, as a CSV file. A year at most in one file; the download is recorded in the audit trail.

### 13. Indents
**Where:** Pharmacy & stores › Stores and inventory › Indents · **Route:** `/inventory/indents` (detail `/inventory/indents/$indentId`) · **Used by:** Nurse, Pharmacist, Store keeper raise (`inventory.indents.raise`); Store keeper approve (`inventory.indents.approve`) and issue (`inventory.indents.issue`)

**Purpose.** Requests from sub-stores and departments to an issuing store. Urgent requests come first. (Ward medicine indents to the pharmacy are a different screen, see 03-inpatient.md.)

**What it shows.** Priority, number, issuing store, "For" (receiving store or department), items, requested by and when, status. Filters: indent number, issuing and requesting store, status, **Include closed**.

**What you can do.**
- **Raise indent** — choose the issuing store, whether it is for **A sub-store** (stock moves into it) or **A department (consumed)** (booked as used), priority **Routine** or **Urgent**, items with quantities and notes, remarks. A store cannot indent from itself.
- On the indent page: **Approve** (lower a quantity, or 0 to leave a line out; approval sets stock aside), **Issue items** (the set-aside stock first, then earliest expiry; enter **Collected by**; an issue slip prints), **Reject**, **Cancel** (before issue), **Short-close** (after a partial issue: what was issued stays, the balance is not supplied and set-aside stock is released). Issue slips can be reprinted.

**Rules and checks.** Approving or rejecting (`inventory.indents.approve`) and issuing (`inventory.indents.issue`) are separate permissions. The store keeper and the hospital administrator have both by default; a hospital can let a department's staff issue and keep the approval with its administrators. Nothing is issued until the indent is approved. Whoever raised an indent neither approves nor issues it.

### 14. Transfers
**Where:** Pharmacy & stores › Stores and inventory › Transfers · **Route:** `/inventory/transfers` · **Used by:** Pharmacist, Store keeper (`inventory.transfers`); stock readers can view

**Purpose.** Move stock between stores, keeping batch, expiry and MRP. Goods stay in transit until the receiving store confirms.

**What it shows.** Transfer number, from → to, sent, received, lines, status (**In transit**, **Received**, **Cancelled**). Filters: number, store, status. Opening a transfer shows items with batch, expiry, quantity and received quantity. No amount (value, cost or MRP) is shown on a transfer, on the **Send stock** form or on the printed note. Whoever approves a shortfall still sees what it is worth, and the stock ledger and the valuation still carry the values. The two transfer reports (Inter-branch transfer summary, Branch dispatch status) give quantities only.

**What you can do.**
- **Send stock** — choose from and to stores, add items, quantity (batches chosen earliest expiry first, or picked), remarks.
- **Receive** — count each line against the note. A line counted short needs a reason, and nothing is booked in until someone who approves stock adjustments, and who did not send the transfer, decides the shortfall.
- **Cancel transfer** — stock goes back to the exact batches it left.
- **Print note.**

### 15. Stock counts
**Where:** Pharmacy & stores › Stores and inventory › Stock counts · **Route:** `/inventory/counts` (sheet `/inventory/counts/$countId`) · **Used by:** Store keeper (`inventory.counts`); stock readers can view

**Purpose.** Count the shelves against the books, while the store is closed or one rack or item type at a time.

**What it shows.** List: count number, store, started, counted progress, submitted, status (**Counting**, **Submitted**, **Adjusted**, **Cancelled**). The sheet: progress, batches with a difference, short value and net difference at cost, and a table of item, batch (with supplier), expiry, book quantity, counted quantity, difference (with value) and remarks. A **Only batches not counted yet** switch and a search.

**What you can do.** **Start a count** (optionally limited to an item type or category as a cycle count); on the sheet, key counted quantities, **Save** (Ctrl+S), **Submit count**, **Cancel count**, **Print blank sheet**, and after submission **Open the adjustment**. A draft saved on the computer can be restored.

**Rules and checks.** Submitting compares counts with the books; batches not counted are left out; differences become one adjustment that another person must approve; stock does not change until then. Whoever entered counts cannot approve the resulting adjustment.

### 16. Adjustments
**Where:** Pharmacy & stores › Stores and inventory › Adjustments · **Route:** `/inventory/adjustments` · **Used by:** Store keeper raise (`inventory.counts`); approvers only by default hospital administrators (`inventory.adjustments.approve`)

**Purpose.** Stock corrections (damage, loss, expiry, count differences) that change stock only after someone other than the person who raised them approves.

**What it shows.** Adjustment number, store, reason, raised by and when, batches, value at cost, status (**Waiting for approval** default, **Approved**, **Rejected**). Filters: number, status, reason. A side panel shows book quantity, change, unit cost and value per batch, remarks, counted by, and any rejection reason.

**What you can do.** **New adjustment** (reason — **Damaged**, **Breakage**, **Expired stock**, **Lost**, **Theft**, **Physical count difference**, **Data correction**, **Other**; add a batch, remove or add a quantity, remarks); **Write off expired stock** (all expired batches of a store on one adjustment); **Approve and change stock**; **Reject** with a reason.

**Rules and checks.** Remarks are required for Other, Data correction, Theft and Loss. Each batch can appear only once. You cannot approve your own adjustment, or one built from a count you entered; a banner says another approver must open it. Controlled drugs written off are also recorded in the register. Approval cannot be undone except by another adjustment.

### 17. Inventory reports
**Where:** Pharmacy & stores › Stores and inventory › Inventory reports · **Route:** `/inventory/reports` · **Used by:** Pharmacist, Store keeper, Purchase officer (`inventory.stock.read`, `purchase.manage`)

**Purpose.** Stock reports worked out from live stock and the ledger.

**What it shows.** Five tabs. **Near expiry** (expiring within a chosen number of days) and **Expired**: item, batch, store, expiry, quantity, value at cost and MRP. **Valuation**: stock at cost and MRP, by item and store, with a filter. **Reorder**: available, on order, reorder at, suggested quantity and last cost, with the estimated purchase value. **ABC / VED / FSN**: consumption value by class A/B/C, fast/slow/non-moving, and ABC-VED control categories, for a chosen period (blank = last 12 months).

**What you can do.** On **Near expiry**, **Export** downloads the list for the chosen store and days as Excel, CSV or PDF (those who may download the stock reports: Pharmacist, Hospital administrator, Accountant, MIS analyst). On **Expired**, **Write off this store's expired stock** raises one adjustment (stock changes only after another person approves). On **Reorder**, **Create purchase requisition** puts every suggested item (up to 300) on one requisition for the chosen store, in purchase units; the approver can still reject it.

### 18. Item master
**Where:** Pharmacy & stores › Stores and inventory › Item master · **Route:** `/inventory/items` · **Used by:** Store keeper, Purchase officer edit (`inventory.items.manage`); other stock and purchase roles can view

**Purpose.** The catalogue of medicines, consumables and other stock items with HSN, GST, drug schedule and reorder levels.

**What it shows.** Code, item (flags for schedule, controlled, cold chain), type, category, GST, units, reorder level. Filters: search, **Type**, **Category**, **Schedule**, **Controlled only**, **Show inactive**.

**What you can do.** **Add item** or open one to edit: code, name, generic and brand, type, category, strength, dosage form, issue unit and purchase unit with the conversion, pack size; **Tax and regulation** (HSN, GST unit, GST rate, drug schedule, **Narcotic or psychotropic (NDPS)**, **Cold chain (2–8 °C)**, **High-alert medicine** — each dose on a ward is witnessed by a second nurse — and the telemedicine list); **Stock levels** (VED class, reorder level and quantity, minimum and maximum stock, manufacturer, barcode); for implants and devices the specification, **NPPA ceiling price** and notification; **Active**.

**Rules and checks.**
- Schedule drives rules: prescription-only for H, H1, X and NDPS; H1, X and NDPS also go in the controlled-drug register.
- Making an item **less** strictly handled (for example taking it off the cold chain or off a stricter schedule) saves the rest at once but waits for a pharmacist to approve the classification; a reason is asked.
- A higher or removed NPPA ceiling price, or another GST rate, waits for someone who approves prices (Accountant) in Approvals; a ceiling set or lowered applies at once. No pack is received or sold above a ceiling.

### 19. Item categories
**Where:** Pharmacy & stores › Stores and inventory › Item categories · **Route:** `/inventory/categories` · **Used by:** Store keeper, Purchase officer edit (`inventory.items.manage`)

**Purpose.** Groups for the item master; a category's type is the default for new items in it.

**What it shows.** Code, name, default type, description, status. **Show inactive** switch.

**What you can do.** **New category** or click a row to edit code, name, default item type, description and **Active**.

### 20. Stores
**Where:** Pharmacy & stores › Stores and inventory › Stores · **Route:** `/inventory/stores` · **Used by:** Store keeper, Purchase officer edit (`inventory.items.manage`); stock roles view

**Purpose.** The stores and sub-stores of the hospital; every batch, movement and stock document belongs to one.

**What it shows.** Code, name and location, type (**Central store**, **Pharmacy**, **Ward sub-store**, **Operation theatre**, **Laboratory**, **Canteen**, **CSSD**), department, in charge, status.

**What you can do.** **Add store** or edit (code, name, type, department, location, **Active**); **Stock** opens the store's stock list.

**Rules and checks.** A store that still holds stock cannot be deactivated. Only pharmacy-type stores can sell and dispense.

---

## Purchase

### 21. Purchase (overview)
**Where:** Pharmacy & stores › Purchase › Purchase overview · **Route:** `/purchase` · **Used by:** Store keeper, Purchase officer (`purchase.manage`, `purchase.approve`, `purchase.grn.receive`, `purchase.grn.approve`)

**Purpose.** Procurement at a glance: what waits for approval, what to send and what is due to arrive. Flow: requisition → purchase order → goods receipt.

**What it shows.** Tiles: **Requisitions to approve**, **Approved, not ordered**, **Orders to approve**, **Orders to send**, **Awaiting delivery** (sent or partly received), **Receipts not posted** (draft GRNs); and **Latest purchase orders**.

**What you can do.** Click a tile to open the filtered list. **New purchase order** and **Receive goods** buttons for those who may.

### 22. Requisitions
**Where:** Pharmacy & stores › Purchase › Requisitions · **Route:** `/purchase/requisitions` (detail `/purchase/requisitions/$requisitionId`) · **Used by:** Store keeper, Purchase officer raise (`purchase.manage`); approvers (`purchase.approve`)

**Purpose.** A store asks to buy; an approver agrees; purchase turns it into an order.

**What it shows.** Requisition number, for store, needed by, items, raised, status (**Waiting for approval**, **Approved**, **Rejected**, **Ordered**, **Cancelled**). The detail shows items, notes and the reason for rejection.

**What you can do.** **New requisition** (store, needed-by date, items in purchase units, remarks); **From the reorder list** (every item at or below its reorder level, after what is already on order, on one requisition for a chosen store). On the detail: **Approve**, **Reject** (with reason the store sees), **Cancel**, **Create purchase order** (when approved), **Open the order**.

### 23. Purchase orders
**Where:** Pharmacy & stores › Purchase › Purchase orders · **Route:** `/purchase/orders` (new `/purchase/orders/new`, detail `/purchase/orders/$orderId`) · **Used by:** Store keeper, Purchase officer (`purchase.manage`); approvers (`purchase.approve`); receivers (`purchase.grn.receive`); the pharmacist, who converts an order into a purchase entry (`purchase.entry`)

**Purpose.** Orders to vendors. Rates exclude GST; each order shows CGST + SGST or IGST from the vendor's state.

**What it shows.** Order number, vendor, deliver-to store, ordered, expected, items, value, status (**Draft**, **Awaiting approval**, **Approved**, **Sent to vendor**, **Partly received**, **Closed**, **Cancelled**). Filters: number, status, dates. The detail shows vendor, dates, credit terms, items with GST split, amount and received/pending quantity, and the **Order value** totals.

**What you can do.**
- **New purchase order** (also from an approved requisition) — vendor, store, expected delivery, credit days, items with quantity, free quantity, rate, discount and GST rate, remarks; **Save draft** (Ctrl+S) or **Save and send for approval**. The order value and the save buttons sit beside the items on a wide screen, and under them in a window narrower than 1640 px, so that the item lines fit at 1280 and 1366. A draft returned for correction shows the reviewer's note.
- **Approve** or **Return for correction** (with a note), **Send to vendor** ("Mark as sent and print"), **Print**, **Receive goods** (opens the receipt screen against this order), **Short-close** (vendor will not supply the balance), **Cancel order**.

**Rules and checks.** Whoever created, changed or submitted the order cannot approve it ("another purchase approver must approve it"). Another purchase approver finds it under Purchase orders, status **Awaiting approval**, or from **Orders to approve** on the Purchase overview; orders are not listed in Approvals, which only says how many wait. An expired vendor drug licence warns on the form and blocks receipt of medicines. Orders with receipts cannot be cancelled; short-close them.

### 24. Goods receipts
**Where:** Pharmacy & stores › Purchase › Goods receipts, and Pharmacy & stores › Pharmacy › Purchase entry for the pharmacist · **Route:** `/purchase/grns` (new `/purchase/grns/new`, detail `/purchase/grns/$grnId`) · **Used by:** Store keeper enters (`purchase.grn.receive`), and the Pharmacist for the pharmacy (`purchase.entry`); Purchase officer checks and posts (`purchase.grn.approve`)

**Purpose.** Each receipt records a vendor invoice; posting adds the batches to stock.

**Purchase entry in the Pharmacy menu.** The link, and the pharmacist's **Convert a purchase order**, need `purchase.entry`, which only the Pharmacist role has. For one administrator to share the work, create a role with that permission alone under **Administration › Roles and permissions** and give it to that person: giving it to the Hospital admin role would show the link to every administrator.

**What it shows.** GRN number, received date, vendor, vendor invoice, store, value, status (**Draft**, **Posted**, **Cancelled**). Filters: GRN or invoice number, status, received from/to. The detail shows items with their batch, expiry and MRP under them, quantity (and free), rate, GST rate with its CGST and SGST (or IGST) under it, amount and what goes into stock (unit cost).

**What you can do.**
- **Receive goods** — vendor (or choose **Against a purchase order**, which fills in pending items; the bill's other items, not on the order, are added to the same entry and marked **Not on the order**), receiving store, invoice number and date, received on, **Invoice total (as printed)** for comparison. For each item: batch number, manufacturing and expiry dates, **Strip or pack of** (how many tablets one strip on this bill holds: 10, 15, 20; empty for the item master's), quantity and free quantity in strips, rate and MRP of one strip as printed, discount, GST rate. The amount shows how many tablets go into stock, and the cost and MRP of one. **Transportation**, when the supplier charges it on the bill, is entered under SGST (or IGST) in **Invoice value**, before any GST on it, and is added before the round-off and the total. Choose **Without GST**, or the rate the supplier charged on it: that GST is then added to the CGST and SGST (or IGST) above it. **Send for approval** or **Save as draft**; the invoice value and the difference from the printed total are shown.
- On a draft: **Send for approval**, **Cancel draft**. On a posted receipt: **Print**, **Print tags**, **Purchase order**.

**Rules and checks.**
- Nothing goes into stock until someone other than the person who entered the receipt checks it against the supplier's invoice and approves it; once sent it cannot be edited (cancel and re-enter).
- One supplier bill is one entry, with every item on it. Items that are not on the purchase order are listed to whoever approves the receipt; an item that is on it is entered against its order line, up to what is pending.
- A strip or pack that differs from the item master's is shown to whoever approves the receipt. An item received against a purchase order comes in the pack it was ordered in; a bill with another pack size is entered without the order, or the item master is corrected first.
- Duplicate vendor invoice numbers are refused. An expired or missing drug licence blocks medicines. The receipt date cannot be in the future.
- Short-dated receipts need **Accept short expiry**. Rates above the purchase order's net cost are refused unless a reason is given and a second person accepts the variance. Medicines cannot be received above their NPPA ceiling price.

### 25. Supplier payments
**Where:** Pharmacy & stores › Purchase › Supplier payments · **Route:** `/purchase/payments` · **Used by:** Purchase officer, Accountant record (`purchase.payments.manage`); purchase approvers view

**Purpose.** What the hospital paid each supplier, and which purchase invoices it settled.

**What it shows.** Payment number, paid on, supplier, mode and reference, invoices settled, amount (with any advance), status (**Paid**, **Cancelled**).

**What you can do.** **Record payment** (supplier, date, mode, cheque or bank reference, amount; allocate against the supplier's open invoices with "Pay now"; the rest is an advance on account); **Cancel** a payment (with reason; the invoices it settled become open again); **Supplier ledger** opens the supplier ledger report (in Analytics, see 09-people-insights-admin.md).

**Rules and checks.** The invoices named cannot take more than the amount paid, and no invoice can be paid more than is left on it.

### 26. Vendors
**Where:** Pharmacy & stores › Purchase › Vendors · **Route:** `/purchase/vendors` · **Used by:** Store keeper, Purchase officer (`purchase.manage`); other purchase and payment roles view

**Purpose.** Suppliers with GSTIN (decides CGST + SGST or IGST), drug licence and credit terms.

**What it shows.** Code, vendor and city, GSTIN (and state, or "Unregistered"), drug licence and validity, contact, credit, rating, status. Search and **Show inactive**.

**What you can do.** **Add vendor** or edit: code, name, GSTIN and PAN (PAN must match characters 3–12 of the GSTIN), drug licence number (Form 20B/21B) and valid-until date, contact person, phone, email, address and state, PIN, credit days (default for new orders), rating (0–5), notes, **Active (can be ordered from)**. A warning shows when the licence has expired.

---

## Billing

### 27. Cashier desk
**Where:** Billing & finance › Billing › Cashier desk · **Route:** `/billing` · **Used by:** Front office, Billing, Cashier, Accountant (`billing.payments.collect`, `billing.shifts`, `billing.charges.read` or `billing.op.create`)

**Purpose.** The cashier's start screen: shift, today's collections and what needs attention.

**What it shows.** Tiles for **Net collection today**, **My shift** (cash expected), **Bills finalised** and **Discounts given**; **Today's collections** by payment mode; **My shift by payment mode**; **Discounts awaiting approval** (approvers); **Refunds awaiting approval** with **Approve**/**Reject** (approvers); **Approved refunds to pay out** with **Pay out** (cashiers); **Dues** — finalised bills with a balance, largest first.

**What you can do.** **OP billing** and **Collect IP advance** buttons (see 02 and 03); open a due bill; approve, reject or pay a refund inline; open the day-end report. A shift can be opened or closed from the bar shown on billing screens (see **Cash shifts**).

### 28. Bills
**Where:** Billing & finance › Billing › Bills · **Route:** `/billing/bills` (detail `/billing/bills/$billId`) · **Used by:** Front office, Billing, Cashier, Insurance desk, Accountant (`billing.charges.read`, `billing.op.create`, `billing.ip.manage` or `billing.payments.collect`)

**Purpose.** Find a bill to reprint, collect a balance, issue a credit note or cancel it. The bill page is the same workspace used when billing an OP visit (see 02-op-doctors-desk.md) or an IP account (see 03-inpatient.md).

**What it shows.** List: bill number, date, patient and UHID, OP/IP, payer ("Self pay" if none), bill total, paid, due, status (**Draft**, **Unpaid**, **Partly paid**, **Paid**, **Cancelled**, **Cancelled, refunded**). Filters: search, dates (**Quick range** Today / 7 days / 30 days / any date), **Type**, **Status**, **Only with balance due**. The bill page shows services, totals with GST and payer share, payments and adjustments (receipts, refunds, credit and debit notes) and warnings (free treatment by law, discount waiting for approval, returns to credit, entered after the month's GSTR-1 was filed).

**What you can do.**
- **New OP bill** (`billing.op.create`).
- On a draft: **Discount** (F4; as an amount or percentage, on the whole bill or per service, with a reason of at least 5 characters), **Finalise bill** / **Finalise and collect** (F8), **Print estimate**, **Discard draft**.
- On a finalised bill: **Collect ₹…** (F8), **Print bill (A4)** (F9), **80 mm**, **PDF**, and under the **…** menu: **Send payment link**, **Send on WhatsApp**, **Open the IP account**, **Request refund of ₹…**, **Credit note or write-off**, **Debit note**, **Cancel bill**.
- On a receipt line: **Money not received** — asks for a reversal when a cheque bounced or a card/UPI/online payment never reached the bank.
- **Credit the returns** — after a payer-shared bill is finalised, returns are credited on the bill by an approver.

**Rules and checks.**
- Finalising allocates the gap-free bill number and freezes services. A bill with a pending discount cannot be finalised until accounts decide (free-treatment patients take no payment or discount).
- A discount above the user's limit is sent for approval (see **Discount approvals**); the user is not allowed to approve it.
- **Cancel bill** needs `billing.bills.cancel` (Accountant); money already paid becomes a refund request another person must approve.
- Credit notes (wrong rate or service not given), the payer's disallowed share and write-offs (bad debt) are asked for here and issued by an approver other than the requester. Debit notes charge the patient or the payer.
- Payments with no open cash shift are blocked: open a shift first.

### 29. Receipts
**Where:** Billing & finance › Billing › Receipts · **Route:** `/billing/receipts` · **Used by:** Billing, Cashier, Insurance desk, Accountant (`billing.charges.read`, `billing.payments.collect`)

**Purpose.** Money received at the counters, terminals and online.

**What it shows.** Receipt number, received time, patient and UHID, **For** (**Bill payment**, **IP advance**, **Insurer settlement**, **Advance**), mode (payments combined), received by, amount. Filters: receipt number, dates, purpose, counter.

**What you can do.** Reprint a receipt (**80 mm** or **A4**); **Money not received** (`billing.refunds.request`) to ask a second person to reverse payments whose money did not arrive (returned cheque, never settled, chargeback, a training simulator, other).

### 30. Refunds
**Where:** Billing & finance › Billing › Refunds · **Route:** `/billing/refunds` (detail `/billing/refunds/$refundId`) · **Used by:** Billing, Cashier request (`billing.refunds.request`); Accountant approve (`billing.refunds.approve`); cashiers pay out (`billing.payments.collect`)

**Purpose.** Every refund is requested by one person, approved by another, then paid out at the counter.

**What it shows.** Tabs by status; refund number, patient, **For** (**Bill refund**, **Unused IP advance**, **Unused patient advance**), reason, requested (by and when), amount, status (**Awaiting approval**, **Approved, to pay**, **Paid**, **Rejected**). A patient filter. The default tab is the one the user works on (Awaiting approval for approvers, Approved for cashiers). The detail shows decision, payout, any online refund and any "not paid out" reversal.

**What you can do.** **Refund a patient advance** (pick the unused advance); **Approve** / **Reject** (with remarks or reason); **Pay out** — choose how the money goes back (the way it was paid, or into the patient's bank account), with a reference where needed (cash is taken from your open drawer and counted in your shift); **Print refund voucher**; **Not paid out…** — asks a second person to reverse a refund recorded as paid that did not reach the patient. Bill refunds are requested from the bill (screen 28).

**Rules and checks.** A refund goes back one way only; where a bill was paid by several modes the approver may have to reject and ask for one refund per mode, or pay into the bank account.

### 31. Discount approvals
**Where:** Billing & finance › Billing › Discount approvals · **Route:** `/billing/discount-approvals` (detail `/billing/discount-approvals/$approvalId`) · **Used by:** Accountant (`billing.discounts.approve`)

**Purpose.** Discounts above the giver's own limit wait here. An approver's own discounts are included; nobody approves their own.

**What it shows.** Tabs **Awaiting decision**, **Approved**, **Rejected**, **Withdrawn** and **Discount limits**. A request lists patient, discount (amount and share of the discountable value), reason, requested by and when, decision. The detail shows the bill as it stands before the discount.

**What you can do.** **Approve** or **Reject**, each with a reason (at least 5 characters) kept with the bill. On **Discount limits**: **Add a limit**, **Change limit** or **Remove limit** per user — a percentage of the discountable value and an optional rupee cap per bill (the lower applies).

**Rules and checks.** Users without a limit may give only the hospital default (usually 0%). Lowering a limit is saved at once; raising it (higher percentage, bigger or removed cap) waits for another approver, never the requester nor the user whose limit it is.

### 32. Payment links
**Where:** Billing & finance › Billing › Payment links · **Route:** `/billing/payment-links` · **Used by:** Billing, Cashier (`billing.payments.collect`, `billing.deposits`; view with `billing.charges.read`)

**Purpose.** Online payment requests sent to patients; receipts are recorded automatically when paid.

**What it shows.** Created, **For** (**Bill balance** or **IP advance**), started from (patient portal, link from staff, checkout), amount, paid, status (**Waiting for payment**, **Paid**, **Failed**, **Expired**, **Cancelled**, with the last error). Filter by status.

**What you can do.** **New payment link** — pick **Balance of a bill** or **Advance for an admission**, amount, **Send by SMS**, **Send on WhatsApp**; a QR code and link are shown. Row menu: **Check payment now** (or **Try recording the receipt again**), **Copy link**, **Open the bill**, **Open the IP account**.

### 33. Cash shifts
**Where:** Billing & finance › Billing › Cash shifts · **Route:** `/billing/shifts` · **Used by:** Front office, Billing, Cashier, Accountant (`billing.shifts`)

**Purpose.** Each cashier opens a shift at a counter and declares the drawer when closing it.

**What it shows.** Shifts of a day: cashier and counter, opened, closed, expected cash, declared, short or excess, status. Filters: date, status. A shift opens to show opening cash, per-mode totals, expected cash, declared cash, receipts and notes.

**What you can do.**
- **Open a shift** (from the shift bar on billing screens): counter name (as printed on receipts, remembered on this computer) and opening cash float.
- **Close this shift** (the cashier, or a supervisor): count cash, optionally with a note-and-coin calculator, and add notes.
- **Day-end report** link.

**Rules and checks.** Collecting or paying out cash needs an open shift. A shortage above the hospital's tolerance closes the shift but waits for a supervisor other than the cashier to accept it (**Closed — shortage awaiting supervisor**); if refused or expired the cashier can ask again with a reason. An excess is recorded and flagged and needs no approval.

### 34. Day-end report
**Where:** Billing & finance › Billing › Day-end report · **Route:** `/billing/day-end` · **Used by:** Front office, Billing, Cashier, Accountant (`billing.shifts`)

**Purpose.** The collection report of a day: totals by payment mode and by cashier, bills, discounts and cancellations.

**What it shows.** Warnings for shifts closed short and shifts still open (figures can still change). Tiles: **Net collection**, net with the day's reversals, **IP advances collected**, **Bills finalised**, **Discounts given**, **Bills cancelled**. Tables **By payment mode**, **Reversed today**, **By cashier** (collected, with any refunds under it, expected cash, declared, short/excess, shift status). Filters: **Date**, **Counter** (empty for all).

**What you can do.** Print the report on the hospital letterhead.

### 35. Tariffs
**Where:** Billing & finance › Billing › Tariffs · **Route:** `/billing/tariffs` · **Used by:** Billing (`billing.tariffs.manage`); readers `billing.charges.read`

**Purpose.** Price lists for walk-in, corporate, insurance, government-scheme and staff patients, with history kept.

**What it shows.** A list of plans (default and inactive flagged) and, for the selected plan, its terms and **Prices**: service, standard price, plan price, from, until (or Open). Filters: service search, "Prices in force on" date.

**What you can do.** **New tariff plan** / **Edit plan** (code, name, type **General (walk-in)**, **Corporate**, **Insurance**, **Government scheme**, **Staff**, payer, default concession %, default and active switches, room-class multipliers for room-priced services); add or edit a plan price (service, price, from, until, reason); remove a price; **Bulk price update** — **Change by a percentage** (with rounding) or **Paste a price list** (code and price per line from Excel), a preview, and the date the new prices apply from.

**Rules and checks.** A service without a plan price is charged its standard price. Changes to plan terms and prices wait for someone who approves prices (Accountant) with the reason given; until then the old terms apply. Current prices end the day before a new revision starts.

### 36. Rate list
**Where:** Billing & finance › Billing › Rate list · **Route:** `/billing/rate-list` · **Used by:** billing, cashier, front office, accountant roles (`billing.tariffs.manage`, `billing.charges.read`, `billing.op.create`, `billing.ip.manage`, `billing.payments.collect`)

**Purpose.** What a self-paying patient is charged today, laid out for display.

**What it shows.** Sections: **Registration of a new patient**, **Consultation fees** (in person, by video, follow-up), **Rooms (per day)** (bed, nursing, doctor's visit, multiplier), service categories (service, GST, patient pays), and **Packages**. Notes about local-language names appear above.

**What you can do.** **Print for display** (and the other document buttons) for notice boards.

### 37. Packages
**Where:** Billing & finance › Billing › Packages · **Route:** `/billing/packages` · **Used by:** Billing (`billing.tariffs.manage`); readers `billing.ip.manage`, `billing.charges.read`

**Purpose.** Fixed-price treatments such as normal delivery, planned surgery or day-care procedures.

**What it shows.** Package and code, price, **Used for** (**Admissions**, **Out-patient visits**, both), stay, inclusions, tariff, status. **Show inactive**.

**What you can do.** **New package** or open one: code, name, price, used-for, length of stay, **Only for tariff**, status, **PM-JAY HBP procedure** code, **Billed as** (the catalogue service of category Package that carries the price), description, and **What the package includes** (a service or a whole category, with optional maximum quantity and rupee caps; the rest is billed as excess).

**Rules and checks.** Changes to price, cover, tariff and putting a package in use wait for someone who approves prices; a reason is asked.

### 38. PM-JAY procedures
**Where:** Billing & finance › Billing › PM-JAY procedures · **Route:** `/billing/hbp` · **Used by:** Billing (`billing.tariffs.manage`); Insurance desk can view (`insurance.preauth.manage`, `insurance.claims.manage`)

**Purpose.** The AB PM-JAY Health Benefit Package master: the scheme's procedures and rates.

**What it shows.** **Procedures**: code, procedure and package, scheme rate, stay, status (and "Reserved for public hospitals"), master version; search and **Show retired**. **Imports**: master version, status (**Waiting for approval**, **Applied**, **Refused**, **Withdrawn**, **Expired**, **Not applied**), asked for, decided, SHA-256 of the file.

**What you can do.** **Import master** — choose NHA's Excel or CSV file (up to 10 MB), enter the master version (for example HBP 2022) and a reason (e.g. the circular).

**Rules and checks.** The master changes only when another person who approves prices approves the import; procedures no longer listed are retired, not deleted, and packages mapped to them keep their code until changed.

### 39. Tally export
**Where:** Billing & finance › Billing › Tally export · **Route:** `/billing/tally` · **Used by:** Accountant (`billing.tally.export`, `billing.tally.configure`)

**Purpose.** The day book of bills, receipts, refunds, credit notes, doctor fees, pharmacy, canteen and purchases, posted to Tally every night and checked against it.

**What it shows.** Tabs **Posting log**, **Day book preview** and **Ledgers and voucher types**. The log lists each day, status (**Waiting to post**, **Posted to Tally**, **Waiting for file import**, **Failed**, **Imported from file**), vouchers, reconciliation badges (**Records** and **Tally**: not checked, matched, differences, could not check), last attempt and message. The preview shows each voucher's debits and credits. The ledger tab holds the ledger names for income by department, CGST/SGST/IGST, discounts, round-off, the voucher types to create in Tally, whether patient names appear in narrations (VIP and protected patients are always UHID only), and **Pharmacy's Tally company**: the company the pharmacy's documents go to from the day it sells under its own GST registration (empty: the hospital's company).

**What you can do.** **Post to Tally** for a day or a range; **Post again**; **Open the day**; **Download the import file** (for when Tally is not connected). Ledger names are edited by `billing.tally.configure`.

**Rules and checks.** Vouchers already in Tally are updated, not duplicated. The previous day is queued automatically every night after 00:30. At most 31 days can be posted at once.

### 40. Gateway reconciliation
**Where:** Billing & finance › Billing › Gateway reconciliation · **Route:** `/billing/reconciliation` · **Used by:** Accountant (`billing.gateway.reconcile`)

**Purpose.** Online payments and refunds checked against what the payment gateway paid to the bank.

**What it shows.** A banner when reconciliation is switched off for the facility (an administrator turns it on in Settings). Tiles for what needs a look, by kind (**Paid, no receipt**, **Not settled**, **Payout failed**, **Amounts differ**, **Refund differs**) and the last settlement. Tabs **Exceptions**, **Settlements** and **Chargebacks**.

**What you can do.**
- **Exceptions** (open or resolved): **Record the receipt** (a patient paid online but was not credited), **Check again / Send the refund again**, **Mark resolved…** with what was done, and jump to the bill.
- **Settlements**: **Fetch from the gateway** for a chosen day; per day the payments, refunds, charges, GST and amount paid to the bank, and whether all matched; open a settlement to see each transaction and how it matches HC360.
- **Chargebacks**: **Open a case…** from the bank's notice; per case **Record the bank's notice…**, **Evidence sent…**, **Won…**, **Accept the loss…** (asks a second person to reverse the receipt; the bill then owes the money again). HC360 also opens a case itself when a settlement takes money back on a payment it recorded.

### 41. Card and UPI settlements
**Where:** Billing & finance › Billing › Card and UPI settlements · **Route:** `/billing/card-settlements` · **Used by:** Accountant (`billing.gateway.reconcile`)

**Purpose.** Card and UPI payments taken on terminals checked against what the acquirer paid to the bank.

**What it shows.** Summary tiles and tabs **To look at**, **Not settled** (receipts still waiting for the bank), **Payouts** (per payout date and UTR: payments, taken back, charges, GST, paid to the bank, items to look at, with the Tally journal number), **Reports** (imported reports) and **Chargebacks**. Match labels include **Matched**, **Amount differs**, **Settled, no receipt**, **Refund not in HC360**, **Chargeback**, **Another counter**, **Report withdrawn**. A date range filter applies.

**What you can do.** **Import** the acquirer's settlement report (CSV or Excel up to 10 MB; HC360 finds columns by their headings and matches each transaction with its receipt; overlapping reports do not double-count; name the acquirer; give the payout day if the report has no settlement date column); **Mark reviewed…** with what you found; **Open the bill**; open a payout to see its transactions; handle chargebacks as above.

### 42. GST e-invoices
**Where:** Billing & finance › Billing › GST e-invoices · **Route:** `/billing/einvoices` · **Used by:** Billing, Pharmacist, Accountant (`billing.einvoice`)

**Purpose.** B2B tax invoices (and credit notes) need an IRN from the Invoice Registration Portal (GST rule 48(4)).

**What it shows.** A banner when e-invoicing is not switched on for the hospital (the date it applies from is set in Hospital setup). A date-range register of B2B documents: date, document, buyer and GSTIN, value and an IRN state (**Needs an IRN**, **IRN recorded**, **IRN cancelled**, **Not needed**; **Overdue** when past the 30 days). The count needing an IRN is shown.

**What you can do.** Open a document to see the invoice, any problems the portal would refuse, and the signed QR code once recorded.
- When the portal is **connected**: **Get IRN from the portal**; **Generate e-way bill** (vehicle or transporter, distance); **Cancel IRN on the portal** (reason from the portal's list and a remark).
- When **not connected**: **Download e-invoice JSON**, upload it to the portal yourself, then **Record IRN** (IRN, acknowledgement number and date, signed QR code); **Record e-way bill**; **Record IRN cancellation**.
- A credit note goes to the portal after its invoice's IRN.

**Rules and checks.** The portal accepts an IRN cancellation only within 24 hours; after that the IRN stays and a credit note undoes the invoice. The e-way bill number is 12 digits (14 from 1 January 2027).

### 43. GST returns
**Where:** Billing & finance › Billing › GST returns · **Route:** `/billing/gst-returns` · **Used by:** Accountant (`billing.gst.returns`)

**Purpose.** GSTR-1 and GSTR-3B for the facility's GSTIN (with every facility registered under it) for a month, to check and then import into the GSTN offline tool or upload on the portal.

**What it shows.** For the chosen **Month** (default last month): **GSTR-3B** figures; GSTR-1 tables — B2B invoices (4A), B2C large (5), B2C others (7), credit and debit notes to registered buyers and to unregistered buyers on B2C large (9B), nil-rated, exempt and non-GST supplies (8), HSN summaries B2B and B2C (12), and documents issued (13). A **Filing** panel and a list of late paper entries.

**What you can do.** **Download GSTR-1 JSON**; **Record filing** (ARN of 15 characters and the filing date) once filed on the portal; **Correct** a recorded filing with a reason.

**Rules and checks.** Until filing is recorded, paper bills entered later for that month are not flagged. Once recorded, bills entered afterwards show a warning and appear under "Late paper entries: amend in this return".

---

## Insurance

### 44. Insurance desk
**Where:** Billing & finance › Insurance › Insurance desk · **Route:** `/insurance` · **Used by:** Insurance desk, Accountant (`insurance.preauth.manage`, `insurance.claims.manage`, `insurance.policies.manage`, `insurance.payers.manage`)

**Purpose.** Cashless approvals, claims and what insurers owe.

**What it shows.** Tiles: **Insurer asked a question**, **Waiting for insurer**, **Drafts**, **Partly approved** (each opens the filtered pre-authorisation list); a **Claims pending** panel (what insurers owe, and how much is over 90 days); **Questions from insurers** — pre-authorisations waiting for your answer.

**What you can do.** **New pre-authorisation**, **New claim**, **Patient policies**.

### 45. Pre-authorisations
**Where:** Billing & finance › Insurance › Pre-authorisations · **Route:** `/insurance/preauths` (detail `/insurance/preauths/$preAuthId`) · **Used by:** Insurance desk (`insurance.preauth.manage`); Billing, Insurance desk, Accountant can view (`billing.ip.manage`, `insurance.claims.manage`)

**Purpose.** Cashless approvals from insurers and TPAs.

**What it shows.** Tabs by status; number, patient, insurer, requested, approved, submitted, status (**Draft**, **Waiting for insurer**, **Insurer asked a question**, **Approved**, **Partly approved**, **Rejected**). Search by number. The detail shows the **Amounts** (requested, initially approved, final approval, approved in effect, approval reference), policy, admission, the exchange with the insurer, clinical details (ICD-10 diagnosis, coded procedures from the PM-JAY HBP master or ICD-10-PCS, expected stay, summary, documents) and **Enhancements**.

**What you can do.**
- **New pre-authorisation** — policy, optional admission (or planned admission), estimated cost, expected stay, diagnosis, procedures, clinical summary, supporting documents. A draft can be saved without an estimate but needs it before submission.
- **Edit** (draft or query), **Submit to insurer**, **Insurer asked a question** (record the question), **Answer the question**, **Rejected** (record the insurer's reason; the patient then pays as self-pay unless a new request is approved), **Approved** (approved amount and reference from the insurer's letter or portal).
- **Ask for more (enhancement)** when the stay costs more, then **Record reply** when the insurer responds; **Final approval** / **Change final approval**. The provisional bill that goes with either is made on the stay's IP account (→ see 03-inpatient.md, In-patient account). Once recorded as sent, it is also kept with the documents here.
- Open the admission's IP account.

**Rules and checks.** An approved amount waits for a second insurance desk user to check it against the letter; until then the patient pays that part of the bill (a banner says so, and the approvals inbox explains a refusal). Only one enhancement can be pending at a time.

### 46. Claims
**Where:** Billing & finance › Insurance › Claims · **Route:** `/insurance/claims` (detail `/insurance/claims/$claimId`) · **Used by:** Insurance desk, Accountant (`insurance.claims.manage`); write-off approval Accountant (`insurance.claims.writeoff.approve`)

**Purpose.** What insurers, TPAs and corporates owe on finalised bills.

**What it shows.** Tabs **All**, **Submitted**, **Insurer asked a question**, **Approved, awaiting payment**, **Partly settled**, **Settled**, **Rejected**. Claim number, patient, payer, claimed, received, outstanding, status. Search by claim number or insurer reference; payer filter. The detail shows claimed, approved, received, deducted, outstanding and last UTR, the exchange with the insurer, coding and documents, payments and deductions.

**What you can do.**
- **New claim** — choose the patient and a finalised bill with an insurer share, the amount (empty claims the whole outstanding insurer share), insurer claim number, diagnosis, procedures and documents.
- **Bill …** opens the bill; **Insurer asked a question** / **Answer the question**; **Approved** (approved amount); **Rejected**.
- **Record payment** — amount received, bank UTR, letter reference, settled-on date, and any **deductions** with reasons.
- **Save coding** — update diagnosis and procedure codes and documents.

**Rules and checks.** A deduction above the facility's write-off limit is written off only when someone who approves insurance write-offs agrees; the money received is recorded now and the insurer is still treated as owing the deducted part until then. A claim with a write-off waiting cannot be rejected.

### 47. Patient policies
**Where:** Billing & finance › Insurance › Patient policies · **Route:** `/insurance/policies` · **Used by:** Billing, Insurance desk (`insurance.policies.manage`); others can view (`insurance.preauth.manage`, `insurance.claims.manage`, `billing.ip.manage`, `billing.op.create`)

**Purpose.** A patient's insurance and scheme cover. Policy numbers are stored encrypted.

**What it shows.** After choosing a patient (by UHID, mobile or name) or typing an exact policy or card number: insurer or scheme, policy number (masked), valid from–to (or "Not valid today"), sum insured, co-pay, verified status. **Show inactive**.

**What you can do.** **Add policy** or **Edit policy**: insurer or scheme, TPA, policy or card number, member id, policy holder, relation, valid from/to, sum insured, co-pay %, active, notes. **Mark as verified** with how it was verified (after checking on the insurer's portal or by phone). Reveal the full policy number.

**Rules and checks.** Whoever recorded a policy cannot verify it ("Someone else verifies"). Revealing a policy number is recorded in the patient's access log.

### 48. Payers
**Where:** Billing & finance › Insurance › Payers · **Route:** `/insurance/payers` · **Used by:** Insurance desk (`insurance.payers.manage`); billing and insurance roles can view

**Purpose.** Insurance companies, TPAs, corporates and government schemes, and the items insurers do not pay.

**What it shows.** Payer, code, **Kind** (**Insurance company**, **TPA**, **Corporate**, **Government scheme**), contact, tariff (or Default), credit days, status. A second section, **Items insurers do not pay for** (IRDAI non-payables), by payer or every payer, with status.

**What you can do.** **Add payer** or edit: code, kind, name, contact, GSTIN, address, tariff, credit period (used for receivable ageing), default co-pay %, claims portal address, active, notes. **Add** or remove a non-payable item (one service or a whole category).

**Rules and checks.** Changes to a payer's kind, tariff, co-pay and putting it in use wait for someone who approves prices; a new payer is added out of use. A newly added non-payable item waits for approval; until then the patient does not pay for it on insured bills.

### 49. Receivables ageing
**Where:** Billing & finance › Insurance › Receivables ageing · **Route:** `/insurance/ageing` · **Used by:** Insurance desk, Accountant (`insurance.claims.manage`)

**Purpose.** What insurers, TPAs and corporates owe, by how long it has been outstanding (0–30, 31–60, 61–90, over 90 days, counted from the bill date).

**What it shows.** **Total outstanding** and a tile per age bucket; a chart and a **By payer** table (kind, credit days, each bucket, total). Filter: **As on** date.

**What you can do.** Print the report.

---

## Doctor fees

### 50. Doctor fees (overview)
**Where:** Billing & finance › Doctor fees › Doctor fees · **Route:** `/doctor-fees` · **Used by:** Accountant (`doctorfees.rules.manage`, `doctorfees.payouts.manage`)

**Purpose.** Revenue shares earned on bills, paid out monthly after TDS.

**What it shows.** Tiles **Awaiting approval**, **Approved, to pay** and **Paid** (each opens the filtered payouts); **Recent payouts** (doctor, period, net, status).

**What you can do.** **Sharing rules**, **Statements**, **Prepare payout**; click a payout to open it (see screen 53).

### 51. Sharing rules
**Where:** Billing & finance › Doctor fees › Sharing rules · **Route:** `/doctor-fees/rules` · **Used by:** Accountant (`doctorfees.rules.manage`)

**Purpose.** What share of each bill line a doctor earns.

**What it shows.** Doctor (or hospital-wide default), **Applies to** (every service, a category or one service, with the payer type), **Share**, **In force** dates, status (**Active**/**Inactive**, **Waiting for approval**). A doctor filter shows the doctor's own rules plus defaults; **Show inactive**.

**What you can do.** **New rule** or edit — doctor (empty for the hospital default), scope, **For patients paying by** a payer type, share method (**% of the billed value** or **Fixed ₹ per unit**) and amount, from/until dates, active, notes. Delete a rule.

**Rules and checks.** Notes are saved at once; the terms (whose lines, which, how much, when, in or out of use) wait for someone who approves prices, with a reason; until then the rule in use shares.

### 52. Fee accruals
**Where:** Billing & finance › Doctor fees › Fee accruals · **Route:** `/doctor-fees/accruals` · **Used by:** Accountant (`doctorfees.payouts.manage`)

**Purpose.** Each doctor's share of each finalised bill line.

**What it shows.** Earned on, doctor, service, billed value, rate, share, status (**Unpaid**, **In a payout**, **Paid**, **Reversed**). Filters: doctor, from/to, status.

### 53. Doctor payouts
**Where:** Billing & finance › Doctor fees › Doctor payouts · **Route:** `/doctor-fees/payouts` · **Used by:** Accountant (`doctorfees.payouts.manage`)

**Purpose.** Monthly settlement of doctors' fees, after deductions and TDS.

**What it shows.** Payout number, doctor, period, fees, TDS, net, paid, status (**Awaiting approval**, **Approved, to pay**, **Paid**). Filters: doctor, status. A payout opens to show fees (with line count), deductions, TDS %, net to pay, approval and payment details.

**What you can do.**
- **Prepare payout** — doctor, from/to, **TDS (%)** (empty uses the hospital setting, usually 10% under section 194J), any **Deductions** (description and amount) and notes. All of the doctor's unpaid fees in the period are included and cannot go into another payout.
- **Approve**, **Discard** a draft (fees become unpaid again), **Record payment** (**Paid by** bank transfer, cheque, UPI or cash, and a transfer or cheque reference for non-cash), **Payout advice** (print).

**Rules and checks.** The person who prepared a payout cannot approve it.

### 54. Fee statements
**Where:** Billing & finance › Doctor fees › Fee statements · **Route:** `/doctor-fees/statements` · **Used by:** Accountant (`doctorfees.payouts.manage`)

**Purpose.** A doctor's fees for a period, for sharing with the doctor.

**What it shows.** After choosing a doctor and a period: tiles **Earned**, **Reversed** (cancelled bills), **In a payout**, **Paid out**, **Unpaid**; **Fees by bill line** and **Payouts**.

**What you can do.** Print the statement.

---

## Dashboard tiles and shortcuts

**Quick actions** (home screen shortcuts):
- Pharmacy: **Dispense prescriptions** (`/pharmacy/queue`, `pharmacy.dispense`), **Counter sale** (`/pharmacy/sale`, `pharmacy.sales`), **Raise ward indent** (`/pharmacy/ward-indents`, `pharmacy.ip.indent`), and **Indent report** (`/analytics/reports/indent-report`) at a pharmacy login that keeps the registers (`pharmacy.registers` and `analytics.pharmacy.read`). A pharmacy login sees all its shortcuts in alphabetical order.
- Stores and inventory: **Raise store indent** (`/inventory/indents`, `inventory.indents.raise`), and at a pharmacy login **Stock transfers** (`/inventory/transfers`, `inventory.transfers`).
- Purchase: **Receive goods** (`/purchase/grns/new`, `purchase.grn.receive`).
- Billing: **OP billing** (`/billing/op`, `billing.op.create`), **Collect deposit** (`/billing/deposits`, `billing.deposits`).
- Insurance and Doctor fees have none.

**Home-dashboard widgets:**
- **Pharmacy queue** (all pharmacy counter staff): OP and IP prescriptions waiting and average wait, with **Open queue**.
- **Near-expiry stock** (stock readers and pharmacy counter staff; headed **Inventory reports** at a pharmacy login): stock expiring in the next 90 days, opening the Near expiry report.
- **Today's collections** (`billing.payments.collect`): net collection by payment mode, bills finalised and receipts today.
- **Discounts awaiting approval** (`billing.discounts.approve`): pending discount requests, each opening its approval.
- **Claims pending** (`insurance.claims.manage`): what insurers owe and how much is over 90 days, opening **Receivables ageing**.
