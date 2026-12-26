# Pharmacy module (`pharmacy`) — OP and IP pharmacy

The e-prescription queue; OP dispensing with FEFO batches, generic substitution, partial supply and counselling;
counter (OTC) sales; GST invoices with split payments and dues; returns and same-day cancellation; IP ward indents,
issues to admitted patients (charged to the IP account) and ward returns; Schedule H/H1/X and NDPS registers;
chronic-medication refills with reminders; and the pharmacist dashboard. SRS **PH-01..06** (with ERX-03/06, PP-05).

Project: `src/server/Modules/HyFib.HealthCare360.Modules.Pharmacy` (references SupplyChain for stock and Patients).
Schema `pharmacy`. Tests: `tests/Modules/HyFib.HealthCare360.Modules.Pharmacy.Tests` (95 unit and EF-model tests);
`PharmacyJourneyTests` in `tests/HyFib.HealthCare360.IntegrationTests` drives the journey end to end (an e-prescription
signed over an allergy, acknowledged, dispensed, paid and returned with approval; a ward indent for a narcotic issued,
charged and returned, with the stock ledger, the NDPS register and the running bill in step); `DrugPriceCeilingTests`
proves the ceilings; `PharmacyDispensingSafetyTests` proves the allergy and interaction check of a refill, a counter sale
and an e-prescription dispensed after a day (what its prescriber overrode at signing acknowledged), each blocking finding
overridden only with a reason audited at Critical, warnings going ahead carried in the response and audited as shown, the
pharmacy's own dispensings counted among what the patient takes, and the dosage form and release of a substitute;
`PharmacyRefundApprovalTests` in `tests/HyFib.HealthCare360.IntegrationTests` proves the refunds and write-offs that wait
for a second person, over the real API; `IpStayCheckTests` proves that an indent and an issue go only on the patient's
own stay while it goes on (*The patient's own stay*).
All stock movements go through SupplyChain's `StockService` (see `supplychain.md`) in the same transaction as the
pharmacy document. The pharmacy never changes batch quantities itself. A pharmacy store's stock positions and its
reorder, near-expiry and expired-stock reports (PH-04) are SupplyChain's stock screen (`/api/v1/inventory/stock`) and
inventory reports, read with the store's id; `PharmacyStockReportTests` in `tests/HyFib.HealthCare360.IntegrationTests`
proves them on stock received with chosen batches and expiry dates.

## Permissions

| Permission | Purpose | Default roles |
|---|---|---|
| `pharmacy.queue.read` | E-prescription queue and pharmacy stock | Pharmacist, HospitalAdmin |
| `pharmacy.dispense` | Dispense prescriptions (FEFO, substitution, counselling); close queue entries | Pharmacist, HospitalAdmin |
| `pharmacy.sales` | Counter sales, GST invoices, collection of dues | Pharmacist, HospitalAdmin |
| `pharmacy.returns` | Sales returns and same-day invoice cancellation; a cancellation, and a return paying money out or writing stock off, waits for someone who approves refunds | Pharmacist, HospitalAdmin |
| `pharmacy.ip.issue` | Issue to admitted patients, ward returns, cancel ward indents; approve another pharmacist's ward return not restocked | Pharmacist, HospitalAdmin |
| `pharmacy.ip.refund` | Ask for a cash refund at the IP pharmacy counter of paid medicine returned from the ward | Pharmacist, HospitalAdmin |
| `pharmacy.ip.refund.approve` | Approve a cash refund at the IP pharmacy counter that a pharmacist asked for | HospitalAdmin |
| `billing.refunds.approve` (Billing's) | Approve a pharmacy cancellation, and a return paying money out or writing stock off, someone else asked for, as every other refund | Accountant, HospitalAdmin |
| `pharmacy.ip.indent` | Raise ward indents for admitted patients | Pharmacist, HospitalAdmin, **Nurse** |
| `pharmacy.registers` | View/export the controlled-drug and Schedule H registers, and the NDPS accounts | Pharmacist, HospitalAdmin |
| `pharmacy.ndps.count` | Count the narcotics at a change of shift, and witness another's count | Pharmacist, Nurse |
| `pharmacy.adr.report` | Report suspected adverse drug reactions (PvPI) | Pharmacist, Doctor, Nurse |
| `pharmacy.adr.manage` | Pharmacovigilance: every report, the causality assessment, sending it to the AMC | Pharmacist, QualityManager, HospitalAdmin |
| `pharmacy.refills` | Authorise refills; approve/reject refill requests | Pharmacist, HospitalAdmin |
| `pharmacy.gst.configure` | Set the pharmacy's own GST registration (`/gst-registration`) | HospitalAdmin |
| `pharmacy.camps` | Record medical camps, issue medicines to them free of cost (no bill) and take back what comes back unused (`/camps`) | Pharmacist, HospitalAdmin |
| `camps.records.enter` | Record the people seen at medical camps, without opening those already saved (`/api/v1/camp-records`) | HospitalAdmin |
| `camps.records.manage` | See, search, correct and upload from Excel the people recorded at medical camps | HospitalAdmin |

**Counter staff** below means any of `pharmacy.queue.read`, `pharmacy.dispense`, `pharmacy.sales`, `pharmacy.ip.issue`.
Detail views that show a patient (`/queue/{id}`, `/sales/{id}`, `/ward-indents/{id}`, `/ip-issues/{id}`) go through
`PatientAccessGuard` and are audited. Searches match protected patient fields through `IFieldProtector`.

## Endpoints (`/api/v1/pharmacy`, tag Pharmacy)

### Queue and dispensing (PH-01, ERX-03)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/queue?page&status&inpatient&includeClosed` | any of `pharmacy.queue.read`, `pharmacy.dispense`, `pharmacy.ip.issue` | → paged `QueueListItem` (oldest first; waiting minutes, controlled flag, refill flag, `hasUnacknowledgedOverride`) |
| GET | `/queue/{id}?storeId` | same | → `QueueEntryDetail` (lines with availability, MRP and nearest expiry in `storeId`; prescriber and registration number; refill status; `safetyOverrideReason`, and on each line its `safetyOverride` and who acknowledged it, when, and their note) |
| POST | `/queue/{id}/lines/{lineId}/acknowledge-override` | `pharmacy.dispense` | `AcknowledgeOverrideRequest` (note?, up to 500) → 204. 422 `pharmacy.no_override`, `pharmacy.override_acknowledged`, `queue.closed`; 403 `pharmacy.override_own_prescription` for the account that signed the prescription |
| POST | `/queue/{id}/safety-check` | `pharmacy.dispense` | `DispensingSafetyCheckRequest` (lines[queueLineId, itemId]: the product chosen for each line; paperAt?: the time on the paper when the dispensing is entered from a paper sale, which the 24 hours are measured to, as the dispensing measures them; not in the future) → 200 `DispensingSafetyCheckResponse` (checked: whether the dispensing gets the allergy and interaction check, isBlocked, alerts[key, kind, severity, isBlocking, message, detail, acknowledgedAtSigning]). Nothing is saved: the screen shows what the dispensing will find before it is made, and the dispensing checks again. Through `PatientAccessGuard` |
| POST | `/queue/{id}/dispense` | `pharmacy.dispense` | `DispenseRequest` (storeId, lines[queueLineId, itemId, quantity, batchId?, substitutionReason, prescriberConsent, formOverrideReason?, laterBatchReason?, shortExpiryReason?, courseDays?], counsellingNotes, discountPercent, payments[mode Cash/Card/Upi/Credit, amount, reference, terminalSaleId?], confirmControlledDrugs, paper? {number, at}, safetyOverrideReason?) → 201 `PharmacySaleCreated` (id, invoiceNumber, netAmount, paidAmount, dueAmount, status, safetyAlerts: what the allergy and interaction check found, warnings and any blocking finding gone ahead over). 422 `pharmacy.substitution_form_mismatch` (data: queueLineId, prescribed, dispensed), `pharmacy.short_dated` for stock expiring within 90 days (below), `stock.expiry_order` for a batch named out of expiry order (data: each such batch, below), and `pharmacy.safety_block` for a refill or a prescription dispensed late (data: the findings); 400 on a reason under 10 characters |
| POST | `/queue/{id}/dispensed-on-paper` | `pharmacy.dispense` | `DispensedOnPaperRequest` (at: the time on the paper, not in the future; invoiceNumber? of the paper sale entered from paper, for the same patient; note? where the paper sale is kept; one of the two) → 204. Closes an OP prescription that was handed over on paper during a downtime, as dispensed, so it leaves the queue and cannot be dispensed again (`queue.closed`). 400 on `invoiceNumber` or `at`; 422 `queue.closed`, `pharmacy.inpatient_prescription`, `backentry.late`. Audited (`pharmacy.dispensed_on_paper`, Warning). `QueueEntryDetail` carries `dispensedOnPaperAt` and `paperSaleNumber` |
| POST | `/queue/{id}/close` | `pharmacy.dispense` or `pharmacy.ip.issue` | `CloseQueueEntryRequest` (reason, up to 300; remainder?: `Declined`, `BoughtOutside` or `NotInStock`, why what was left was not dispensed) → 204. Partly dispensed lines count as dispensed, untouched lines are cancelled. An out-patient prescription of a visit says why (400 on `remainder` without it) where the facility enforces the out-patient steps (*The out-patient journey's pharmacy steps*) |
| POST | `/queue/{id}/refills` | `pharmacy.refills` | `AuthorizeRefillsRequest` (refills 1–12, validUntil > today, note, overrideReason?) → 204; 422 `refill.prescriber_registration_lapsed` (*Refill rules*) |

Dispensing rules. OP entries only; IP prescriptions are issued to the ward. The store must be a pharmacy store.
* **A prescriber's safety override** (MAKER-CHECKER.md slice 5, the clinical report's item 25). A line the doctor
  signed over a blocking safety alert (an allergy or class allergy, a contraindicated interaction, a dose above the
  maximum, a high-alert pattern) arrives with the alerts it was signed over, in words, and the prescription with the
  doctor's reason (`PrescriptionSigned`). The queue marks the entry ("Safety override"), the dispensing screen shows the
  alert and the reason, and the line is neither dispensed nor issued to a ward (422 `pharmacy.override_unacknowledged`)
  until a pharmacist (`pharmacy.dispense`) acknowledges it from their own sign-in, with what they did if they wish ("spoke
  to the doctor"). The account that signed the prescription never acknowledges it (403). The acknowledgement is audited
  at Warning (`pharmacy.safety_override_acknowledged`) with the patient, the alert, the doctor's reason, the note and the
  pharmacist. A refill is acknowledged again by whoever dispenses it. An indent raised for an e-prescription supplies its
  lines (*In-patient pharmacy*), so such a line goes out on the indent only once it is acknowledged too. An indent for no
  prescription carries no override: the ward's own order did, and the MAR witnesses its doses.
* **Partial supply**: each line dispenses up to its remaining quantity (`queue.over_dispense`). The entry stays
  *PartiallyDispensed* until every line is done.
* **FEFO** or a scanned batch, from stock that is not short-dated, or lasts the course (next).
* **Short-dated stock at the counter** (PH-01, PH-02; `ShortDatedSales`). On a dispensing and a counter sale, a batch that
  expires within 90 days (day 90 included; one without an expiry date never does) is refused: 422 `pharmacy.short_dated`,
  its words naming each batch, `data.items` the medicines. FEFO passes over it, and a later batch needs no `laterBatchReason`
  for having passed it over. The pharmacist sells one with `shortExpiryReason` on the line (at least 10 characters) only
  when both hold:
  * the store has nothing longer-dated of the medicine that can be sold (blocked, recalled, held and reserved stock does
    not count). While any is left, the short-dated batch is refused with a reason too, and a sale for more than the
    longer-dated stock says how much there is;
  * the batch lasts the course: the prescription line's own days, in full. A counter sale, and a prescription line without
    days, sends `courseDays` (1 to 365), the days the pharmacist enters.

  What is sold so is audited against the sale (`pharmacy.short_dated_sold`, Warning, with the batches, the days and the
  reason). A sale **entered from paper** after a downtime has already been handed over, so it is not refused for what the
  store holds now: the 90 days count from the day on the paper, a short-dated batch needs only the reason, and a
  dispensing keeps a shelf life of min(course days, 30). An issue to the **ward** and to a **camp** is not held to the 90
  days: the ward's rule is its own (*short-dated stock*, below). The screens plan the same way (`shortDated.ts`) and ask
  for the reason and the days beside the bill (`ShortDatedReview`).
* **Batches in expiry order** (PH-01 to PH-03, SRS revision 2.4). On a dispensing, a counter sale and an issue to the
  ward, a batch the screen names (scanned, picked, or the screen's own first-expiry-first-out plan, which names every
  batch it takes) is refused while another usable batch of the medicine in the store expires earlier and still has stock
  once the whole hand-over is taken, judged by the line's shelf-life rule: an earlier batch that does not last the
  course, or the days an issue to the ward must last, does not count. The order of the lines does not matter, so a plan
  that takes what the earlier batch has left and the rest from a later one goes. The refusal is 422
  `stock.expiry_order`, with every such batch in `data` (`itemId`, `itemName`, `batchId`, `batchNumber`, `expiryDate`,
  and the earliest batch before it: `earlierBatchId`, `earlierBatchNumber`, `earlierExpiryDate`, `earlierAvailable`).
  The pharmacist picks in expiry order, or gives the reason for the batch named (`laterBatchReason` on the line, at
  least 10 characters: the strip in the patient's hand, say), and it goes, audited against the batch given
  (`stock.later_batch_issued`, Warning, with both batches, the document and the reason). A sale entered from paper after
  a downtime is checked too: its reason says why that batch went. The screens show the refusal under the lines with
  **Pick in expiry order** and the reason (`expiryOrder.ts`, `LaterBatchReview`). Before this, the server took any batch
  a screen named; the check is `StockService`'s (`StockIssueRequest.KeepExpiryOrder`, *Stock rules* in
  `docs/modules/supplychain.md`), and store-to-store issues and transfers keep FEFO without it.
* **Batch and expiry on every sale line.** The counter sale, OP dispensing and ward issue screens show each line's batches
  as "batch · month year · quantity", taken earliest expiry first (ties: earliest received) and split over batches
  when one runs short. A batch that can still go out but expires within 90 days (`NEAR_EXPIRY_DAYS`, the near-expiry
  report's default) shows in amber with the days it has left in a badge of its own beside it, which wraps under it in a
  narrow column (`nearExpiryNote` in `fefo.ts`), and the batch list says the same. Expired and held batches are never offered. The invoice prints "Batch · Exp" under each line, and a
  medicine issued to the ward goes on the IP bill as "name (batch B, exp Mar 2027)", its credit line on a return the
  same (`InpatientPharmacyService.MedicineBillText`; a name too long for a 300-character bill line keeps only the batch).
* **Substitution** (`SubstitutionPolicy`). Dispensing the prescribed item, or any brand of a generically prescribed
  drug in the same strength, dosage form and release, is not a substitution. Anything else must be the same generic and
  strength, and needs a reason and the prescriber's consent. It is flagged on the invoice line with the prescribed drug
  name. Error codes: `pharmacy.substitution_not_equivalent`, `pharmacy.substitution_consent`.
* **Dosage form and release of a substitute** (`MedicinePresentation`). A substitute, and a brand chosen for a generic
  prescription, must also be of the dosage form (tablet, capsule, oral liquid, injection, orodispersible tablet, cream…)
  and the release prescribed. The item master records no release, so the release markers are read from the dosage form
  and every text a medicine goes by (the line's name, generic name and strength, as in "500 mg SR", and the prescribed
  item's and the item handed over's names, brand, generic name and strength): the generic markers and those of Indian brand
  names, SR, ER, XR, XL, CR, MR, PR, DR, EC, LA, OD, CD, TR, Retard, Continus, Chrono and Depot, and the words Sustained,
  Extended, Controlled, Modified, Prolonged and Delayed (each the same marker as its letters; enteric-coated and
  gastro-resistant are EC), case-insensitive and standing alone (not inside a word). No marker is not read as immediate
  release, only as none written ("tablet (no release marker)"): two medicines of one form match only when their markers are
  the same, so one with a marker the other lacks, or with another marker, is no match ("Encorate Chrono 500" is not a plain
  valproate tablet, nor "MST Continus" plain morphine, nor SR XL), and two with none match. A form nothing names is unknown,
  and an unknown form is no match. Oral liquids (drops, syrups, suspensions) differ in concentration, so one whose strength
  is missing on either side is no match either ("oral liquid (no release marker), strength not given"). Such a line is
  refused (422 `pharmacy.substitution_form_mismatch`, with the line and both presentations in words, "tablet (Chrono)" and
  "tablet (no release marker)") unless the pharmacist gives the clinical reason for giving it (`formOverrideReason`, at
  least 10 characters); it is then a substitution, with the reason and the prescriber's consent as above, and is audited at
  Critical (`pharmacy.form_override`: the line, both items and presentations, the reason, the substitution reason and the
  consent). The same holds for a prescription line issued to a ward (`IpIssueLineInput.formOverrideReason`). The dispensing
  screen asks, on the line the server named, for the clinical reason, the reason for the substitution and the prescriber's
  consent, a brand of the generic prescribed included, and sends them.
* **The allergy and interaction check at dispensing** (`DispensingSafety`, the allergy and interaction check of an
  e-prescription through `IDispensingSafetyCheck`, kept by Clinical). A refill is checked again when it is dispensed (see
  *Refills*); an e-prescription is checked again when it is dispensed more than 24 hours after it was signed (the time of
  the hand-over: now, or the time on a paper sale), the findings its prescriber overrode at signing for a line counting as
  acknowledged (reported with `acknowledgedAtSigning`, not blocking) and anything new blocking. An in-patient prescription,
  and an e-prescription dispensed within the day, are not checked again (its prescriber's check at signing stands). The
  medicines handed over are checked against the patient's active allergies, their current medicines (signed prescriptions
  but the one dispensed, the ward's, and what the pharmacy dispensed to them in the last 30 days: OP dispensings, refills
  and counter sales, not cancelled, not wholly returned, but those of the same prescription, and of the prescription a Clinical refill prescription repeats: the refill replaces it, as at signing) and each other. Only medicines (`ItemType.Drug`) are checked: a consumable handed over, or bought lately, is neither checked nor a duplicate. A blocking
  finding (an allergy to the drug or its class, a major interaction) refuses the dispensing (422 `pharmacy.safety_block`,
  every finding in `data`, blocking ones first) unless the pharmacist gives the clinical reason for going ahead
  (`safetyOverrideReason`, at least 10 characters), audited at Critical (`pharmacy.safety_override` against the sale, with
  the reason, what was overridden and the warnings shown). Warnings (a moderate interaction, duplicate therapy, a possible
  cross-sensitivity, a finding acknowledged at signing) do not stop it and need no reason: the screen shows them before the
  dispensing (`/queue/{id}/safety-check`) and after it (`PharmacySaleCreated.safetyAlerts`), and the sale's audit entry
  records that they were shown (`pharmacy.safety_warnings_shown`, Warning, with each of them).
* **Controlled drugs** (H1/X/NDPS) need `confirmControlledDrugs` (`pharmacy.controlled_confirmation_required`) and
  write register lines with patient, prescriber and registration number.
* **Price ceilings** (DPCO 2013): a batch of a scheduled medicine whose MRP is above the item's NPPA ceiling price
  (supplychain.md, *Price ceilings*) is not dispensed, sold at the counter or issued to a ward (422
  `pharmacy.price_above_ceiling`, naming the batch, its MRP and the ceiling): choose another batch, or the store returns
  it. An implant is charged at the lower of MRP and ceiling instead, as before.
* **Pricing**: MRP is GST-inclusive. The discount is capped by the facility setting `pharmacy.discount.max_percent`
  (default 10, `pharmacy.discount_limit`). Each line shows taxable value and CGST = SGST (half the rate each), and
  the bill is rounded to the rupee (round-off shown).
* **Free treatment by law** (BNSS 2023, s.397): the medicines of a visit the MLC register marks (the victim of a sexual
  offence or an acid attack; `QueueEntryDetail.freeTreatmentReason`) are given, not sold. The sale prices every line at
  nothing (its whole MRP off, recorded as `freeTreatmentReason`, not as a staff discount, so the limit does not apply)
  and takes no payment: a payment offered is refused (422 `pharmacy.free_treatment`). A refill of such a prescription
  is free too. The invoice prints "Free treatment by law (…)" where a discount would be.
* **B2B invoices**: a counter sale may name a `buyer` registered for GST (GSTIN with a valid check character, legal
  name, and the state the goods are dispatched to, if any). The hospital's own GSTIN must be set
  (`gst.facility_gstin`). Goods handed over at the counter are supplied in the hospital's state (IGST Act s.10(1)(a):
  the movement ends with delivery there); goods dispatched to another state carry **IGST** instead of CGST and SGST.
  The MRP, and so the amount payable, does not change. The invoice prints the buyer, their GSTIN and the place of
  supply, and the day book posts the IGST. The buyer's address with its PIN code is kept for the GST e-invoice: when
  the hospital e-invoices, the sale is listed in Billing's e-invoice register, and once its IRN is recorded the invoice
  prints the IRN and the signed QR code and can no longer be cancelled here (422 `einvoice.active`) until the IRN is
  cancelled on the portal. Until then (or once the IRN is cancelled) the invoice prints, where the IRN goes, that it is
  not a valid tax invoice for the buyer (GST rule 48(5); `missingIrn` on the sale's detail, billing.md *GST
  e-invoicing*). A **return** of such a sale is a GST credit note (CGST Act s.34(1)(b), goods returned):
  it is listed in the register too, as a `CRN` naming the sale's invoice, each medicine at the quantity returned with
  the GST carved out of its refund at the sale line's rate (`PharmacyReturnEInvoiceSource`), the same split the day
  book posts. A return made after 30 November following the financial year of the sale (s.34(2)) takes back the value
  and not the GST, in the day book too, and is not reported.
  When the facility is connected to the e-invoice portal (`integrations.irp`, billing.md *The portal connection*), the
  register asks the portal for the sale's IRN itself, on its own as the sale (or the return) is saved: the sale queues
  it through `IEInvoiceQueue` (billing.md *Automatic IRNs*); a B2B invoice above `gst.ewaybill.threshold` (₹50,000 by
  default) then gets its **e-way bill** from the IRN, with the vehicle number or the transporter's GSTIN and the
  distance (one day's validity per 200 km), and the number and validity are kept with the IRN.
* **GST returns.** Counter sales and their returns are in Billing's GSTR-1 and GSTR-3B (`PharmacyGstReturnSource`): a
  sale to a registered buyer is B2B; to a patient, B2CS, or B2CL when dispatched to another state above ₹1,00,000; a
  medicine at 0% is nil-rated; returns are credit notes at the GST carved out of their refund (CDNR, CDNUR, or netted
  into B2CS), and each medicine is in the HSN summary at its HSN code and quantity (`NOS`). Sales and returns are their
  own series in the documents issued.
* **Payments** may be split across modes and must add up to the bill (`payment.mismatch`). Credit (a due) is
  allowed only for registered patients (`payment.credit_not_allowed`). A card or UPI payment may be taken on the
  hospital's terminal (see *Card and UPI on the terminal* below); the rest of a split bill can be cash.

**Medicine labels.** After dispensing (automatically when the pharmacist's preference is on, or from the dispensed
entry) the staff app prints one label per medicine, without a dialog, on the workstation's label printer: patient,
medicine and quantity, directions, batch and expiry, hospital and date. On a ZPL or TSPL printer the server writes the
label (`dispensing`); otherwise the label page prints. See [integrations.md](integrations.md#barcode-labels-int-bar).

**Pharmacy tags and scanning (INT-BAR).** Tags with the medicine, batch, expiry, MRP per unit and a barcode of the item
code and batch (`PCM500#AB1234`) are printed from a posted goods receipt or a batch on the stock screen. Scanning a tag
at the counter adds the medicine with that batch; in the dispensing queue, "Scan to check a medicine" checks the strip
or tag in hand against the prescription and picks the tag's batch for its line. A batch that is not in the store,
blocked, expired or used up is warned about, not picked. Scanners that type like a keyboard and scanners on a COM port
(through HC360 Desktop) both work. See [integrations.md](integrations.md#barcode-labels-int-bar).

### Counter sales, payments, returns, stock — `/sales`, `/stock` (PH-02, PH-04)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/stock?storeId&search&inStockOnly&take` | Counter staff | → `PharmacyStockRow[]` (schedule, controlled, Rx-only, cold chain, available, MRP, nearest expiry): the first `take` matching items by name (30 unless given, at most 100); with `inStockOnly`, the first `take` the store can sell. A pharmacy tag's barcode as `search` (`PCM500#AB1234`) finds the item by its exact code and adds `scanned` (the batch it names, or why it cannot be handed out); a lot kept in a stock row per supplier (the same batch number, expiry and MRP) offers what all its rows have, and a bill line selling one row of a lot takes a tag of another row of it as the same batch |
| GET | `/stock/batches?storeId&itemId&includeEmpty` | Counter staff | → `BatchStock[]` (FEFO order) |
| GET | `/sales?page&from&to&status&type&storeId&withDues` | `pharmacy.sales` or `pharmacy.returns` | → paged `PharmacySaleListItem` |
| GET | `/sales/{id}` · `/sales/{id}/returns` | same | → `PharmacySaleDetail` (GST invoice: HSN, batch, expiry, CGST/SGST, round-off, payments, each refund with the payment it paid back; `pending`: a cancellation or return waiting for approval; `ownSale`: the reader sold it or took its payment) · `SaleReturnDto[]`. A registered patient's invoice, and its returns, open as the patient's record does (403 `patient.restricted`), each read recorded as access to it |
| POST | `/sales/safety-check` | `pharmacy.sales` | `CounterSaleSafetyCheckRequest` (patientId?, itemIds) → 200 `DispensingSafetyCheckResponse` (checked, isBlocked, alerts): the allergy and interaction check the sale will get (below), before it is made; nothing is saved. A patient goes through `PatientAccessGuard` |
| POST | `/sales/counter` | `pharmacy.sales` | `CounterSaleRequest` (storeId, patientId? or customerName/customerPhone, prescription? {prescriberName, prescriberRegistrationNumber, prescriptionDate, reference}, lines[itemId, quantity, batchId?, laterBatchReason?, shortExpiryReason?, courseDays?], discountPercent, payments, confirmControlledDrugs, buyer? {gstin, legalName, deliveryState?, address?}, paper? {number, at}, safetyOverrideReason?) → 201 `PharmacySaleCreated` (with `safetyAlerts`). 422 `pharmacy.safety_block` (data: the findings) when the allergy and interaction check stops it (below), `pharmacy.short_dated` for stock expiring within 90 days (*Short-dated stock at the counter*), and `stock.expiry_order` for a batch named out of expiry order (*Batches in expiry order*). The outside prescription is kept as presented, its date with it (`PharmacySaleDetail.prescriptionDate`, printed on the invoice beside its reference), so the sale is matched to the paper it was made against; a date after today is refused (400 `prescription.prescriptionDate`). Cash is held to the Income-tax Act's limit with the billing counters' (422 `payments.cash_limit`, see `docs/modules/billing.md`): an invoice is one transaction, and a patient's cash counts with what they paid at billing that day |
| POST | `/sales/{id}/payments` | `pharmacy.sales` | `CollectPaymentRequest` (mode, amount, reference, terminalSaleId?) → 204 (`payment.exceeds_due`, `payments.cash_limit`) |
| POST | `/terminal-sales` | `pharmacy.dispense` or `pharmacy.sales` | `{amount, terminalId, mode Card/Upi, patientId?}` → `CounterTerminalSale` (id, counter, provider, terminalId, transactionId, amount, mode, status, approvalCode, cardLast4, rrn, message, usedFor, createdAt, completedAt). Pushes the amount to the terminal |
| GET | `/terminal-sales/{id}` | same | → `CounterTerminalSale` (polls the terminal; the screen asks every 2 seconds) |
| POST | `/terminal-sales/{id}/cancel` | same | → `CounterTerminalSale`; a sale the customer paid first stays approved |
| GET | `/terminal-sales/unused` | same | → `CounterTerminalSale[]`: approved, no invoice records it yet and the accountants have not closed it, within 2 days, newest first |
| POST | `/sales/{id}/returns` | `pharmacy.returns` | `SaleReturnRequest` (lines[saleItemId, quantity, restock], reason; each sale line once) → 201 `SaleReturnCreated` (returnNumber, refundAmount, adjustedAgainstDue, cashRefund) when restocked and set wholly against the balance due; otherwise 202 `ApprovalRequestDto` (kind `pharmacy.sale_return`). 403 `pharmacy.return_own_sale` for whoever sold it or took its payment |
| POST | `/sales/{id}/cancel` | `pharmacy.returns` | `PharmacyReasonRequest` → 202 `ApprovalRequestDto` (kind `pharmacy.sale_cancel`). Same local day only and no returns (`sale.cancel_window`, `sale.has_returns`), no IRN (`einvoice.active`); 403 `pharmacy.cancel_own_sale` for whoever sold it or took its payment. Approved, every payment is paid back the way it was paid, the stock goes back to the original batches and the queue entry reopens |

**Sales written on paper during a downtime** (docs/modules/downtime.md, *Pharmacy sales on paper*). Both ways of selling
(`/queue/{id}/dispense` and `/sales/counter`) take an optional `paper {number, at}`. The number is a downtime pharmacy sale
number issued ahead to the counter (`DowntimeNumberKind.PharmacySale`, reserved from the `pharmacy.invoice` series by the
Patients module's `DowntimeNumberService`, which the pharmacy registers the series with) and `at` the time on the paper.
`DowntimeNumberService.ClaimAsync` refuses a number that is not an unused pharmacy sale number of this facility (400 on
`paper.number`; 409 `downtime.number_entered` when used), a time before the block was issued, in another year of the
series, out of order within the block, or in the future (400 on `paper.at`), and one past the *Pharmacy sale from paper*
back-entry window (`downtime.backEntryHours.pharmacySale`, 72 hours, at most 14 days) with no late back-entry approval
(422 `backentry.late`). The invoice then takes the number as its invoice number and the time as `soldAt`, its payments,
the day book is dated at the time on the paper, and `enteredFromPaperAt` records when it was entered (`PharmacySaleDetail.enteredFromPaperAt`; the entry is audited as `patients.entered_from_paper`
against the sale). Stock moves when the sale is entered, from the batches handed over: the stock ledger shows the entry
time, not the paper's. The controlled-drug register is dated the same way, when the stock moved: a bound register is
in order, and each line's running balance is the stock after its own movement, so a line dated at the paper's time would
sit among movements made since and carry a balance that does not follow from them. The line's `remarks` say "Entered from
the paper sale of 10 Nov 2026 22:30 IST, invoice …", with the paper's time and the invoice. A counter sale made on paper whose prescription reference is the number of an open OP queue entry
of the same patient closes that entry as dispensed on paper (the entry's `paperSaleNumber` names the invoice), so the
prescription does not come back in the queue. A paper of an earlier day also raises `DayBookEntryBackdated`, so that day's
Tally day book is sent again if it went already. Nothing is changed when any check fails.

OTC blocking (`SchedulePolicy`, Drugs & Cosmetics Rules): Schedule H, H1, X and NDPS medicines are never sold
without a prescription (`pharmacy.prescription_required`, with the offending items in `data.items`). H1/X also
need the buyer's identity for the register (`pharmacy.buyer_required`).

**The allergy and interaction check of a counter sale** (`DispensingSafety`, through `IDispensingSafetyCheck`, kept by
Clinical). Every counter sale gets the check an e-prescription gets at signing: to a registered patient, against their
active allergies and current medicines (signed prescriptions, the ward's, and what the pharmacy dispensed to them in the
last 30 days, such as warfarin kept up on refills after its prescription ran out) and the other lines of the sale; to a
walk-in customer, of whom nothing is on record, line against line only. A B2B invoice to a buyer registered for GST, with
no patient, is checked line against line as a walk-in customer's is, and needs the reason for a blocking interaction
between two of its lines. A blocking finding (an allergy to the drug or its class, a major interaction) refuses the sale
(422 `pharmacy.safety_block`, every finding in `data`, blocking ones first) unless the pharmacist gives the clinical reason
for selling anyway (`safetyOverrideReason`, at least 10 characters; 400 when shorter), audited at Critical
(`pharmacy.safety_override` against the sale, with the reason, what was overridden and the warnings shown). Warnings do not
stop it and need no reason: the counter sale screen shows what the check finds as the bill is made
(`/sales/safety-check`), asking for the reason when a finding blocks, and again after the sale
(`PharmacySaleCreated.safetyAlerts`); the sale's audit entry records that they were shown
(`pharmacy.safety_warnings_shown`, Warning). Another customer or another medicine is checked afresh.

Returns refund against any due first, then pay out, the way the sale was paid. Only unexpired stock is restocked; expired
or damaged returns are refunded and written off (see below).

A card or UPI payment or collection needs its reference: the RRN or approval code from the charge slip, or the UPI
reference (UTR), unless it was taken on the terminal. A refund carries the reference of the payment it pays back, under
which the acquirer reports it. Billing's card and UPI settlement matches the acquirer's transactions with the invoice,
and a refund with the refund, by it, and lists a payment no settlement carries (through the Platform contract
`ICounterSalesSource`; see *Card and UPI reconciliation* in [billing.md](billing.md)).

**The day in Tally.** The pharmacy gives Billing its day for the Tally day book two ways, by the same rules: summed
(`ICounterSalesSource.GetDayAsync`) and invoice by invoice (`ICounterInvoiceSource`, `PharmacyDayBook.Invoices`). Invoice
by invoice, each invoice comes with its GST by rate, round-off, the money taken with it (each payment with its RRN or
UTR) and its buyer's GSTIN and place of supply when it is a B2B sale; each return with the GST carved out of its refund
at each line's rate (the value alone once the sale's GST can no longer be reduced) and the money paid back for it in the
modes it went back in (the sale's refunds made with the return); and each invoice's balances paid on the day. A
same-day cancellation leaves the invoice out. Billing posts one voucher per invoice, return and balance paid by default
(T17), or the day's summary when the facility keeps it ([billing.md, The Tally day book](billing.md#the-tally-day-book)).

**Card and UPI on the terminal.** The pharmacy takes card and UPI payments on the hospital's Pine Labs terminal through
the Platform contract `ICounterTerminal`, which Billing implements (see
[integrations.md](integrations.md#cardupi-pos-int-pos)). The counter starts the sale on `/terminal-sales`, follows it
until the customer has paid, and sends its id as `terminalSaleId` on the card or UPI payment of the dispense
(`DispenseRequest`), the counter sale (`CounterSaleRequest`) or the balance collection (`CollectPaymentRequest`). No
reference is typed. A `terminalSaleId` on a cash or credit payment is refused, and each terminal sale can be named once
in a request.
* The payment keeps the terminal's RRN as its `reference` (else the approval code), and the `approvalCode`, `cardLast4`
  and `terminalSaleId` the terminal reported (columns of `sale_payments`). `PharmacyPaymentDto` has the three, and the
  invoice shows them in its payments.
* The terminal sale is recorded in the same database transaction as the invoice, once. Another invoice naming it is
  refused (409 `pos.sale_used`). The amount and mode must be the sale's, and the sale must be the pharmacy's and
  approved: 422 `pos.sale_unknown`, `pos.sale_pending` (the customer has not paid yet), `pos.sale_not_paid` (declined,
  cancelled or timed out), `pos.sale_amount`, `pos.sale_mode`, `pos.sale_closed` (the accountants closed it, refunded
  on the terminal, say).
* A sale approved on the terminal that no invoice records within the facility's `billing.pos.recheck` time (15 minutes
  by default) is raised in Billing › Gateway reconciliation as an unrecorded payment, and the accountants are alerted
  once. Recording it on an invoice later clears it; once an accountant resolves it instead (the money refunded on the
  terminal), it is no longer offered to the counter or recorded.
* Billing's settlement match finds the payment by its RRN, or by its approval code (`CounterCardPayment.ApprovalCode`),
  so nothing typed is needed; the transaction is never matched with a Billing receipt.

**Screens.** In the payment panel of the dispensing screen and the counter sale, a card or UPI row offers **Take on
terminal**, as does the invoice's **Collect payment**. It opens a dialog with the row's amount:
1. Choose card or UPI, and the terminal id (on the terminal's label; the computer remembers it, for the pharmacy).
2. **Send to terminal**. The screen follows the terminal; **Cancel on the terminal** is offered while it waits.
3. Once approved, the row shows "Paid on the terminal · Card ending 1111 · RRN …" and cannot be edited.

The dialog also lists **Already paid on the terminal** (approved, not on an invoice), each with **Use this payment**,
for a payment taken before the screen was closed.

### Refunds and write-offs wait for a second person (maker-checker)

Money out of the pharmacy, and stock written off, are made only when a second person approves them
(`platform.approval_requests`, the Approvals inbox; see SECURITY.md, Maker-checker, and MAKER-CHECKER.md, slice 2):
* **Who.** A pharmacist (`pharmacy.returns`) asks for a cancellation or a return; someone else who approves every other
  refund (`billing.refunds.approve`: accountants and hospital administrators by default, so at night whoever of them is on
  duty) approves (`pharmacy.sale_cancel`, `pharmacy.sale_return`). Whoever sold the invoice, or took a payment on it,
  neither asks (403 `pharmacy.cancel_own_sale`, `pharmacy.return_own_sale`) nor approves (the same codes, the request
  waiting for someone else), whatever their permissions; the one who asked never approves (`approval.self`).
* **What waits.** A cancellation, always. A return that pays money out, or that writes stock off (a line not restocked,
  or expired), even when nothing is paid back. A return restocked and set wholly against the balance due is made at
  once (201). Nothing moves while a request waits: no refund, no stock back, no register entry. The invoice shows it
  waiting (`pending`), and the staff app's cancel and return dialogs say "Asked for approval".
* **What the approver reads.** The invoice and who sold it, the patient or customer, the items and quantities, the
  amount, how the money goes back ("₹400.00 in cash, ₹600.00 back to the card (RRN or approval code …)"), what comes off
  the balance due, whether the stock goes back or is written off, and the reason.
* **The refund of a rounded invoice** (`SalePricing.ReturnRoundOff`). The invoice is rounded to the rupee and its lines
  are not, so the lines of about half of all invoices come to a few paise more than the invoice (₹37.02 against ₹37.00),
  and of the rest to less. Each line comes back at its own share, so the credit note reverses exactly the GST the line
  was charged; the difference is the return's own round-off (`sale_returns.round_off`). A return that brings back
  everything still out gives back what is left of the invoice (paid and not paid back yet, and still due); no return
  gives back more than that. The credit note e-invoice sends the round-off as `RndOffAmt`, the day book carries it as
  the returns' round-off, and the return shows it; a return that gives nothing back (the last paisa of an invoice
  rounded down) is no credit note, in the e-invoice register or the GST return. Before, a full return of an invoice rounded down asked for the lines' total, which no
  payment could pay back, and failed at the approval (review finding PH-1). The per-invoice Tally credit note of
  each return (`CounterReturn.RoundOff`) reverses it on the round-off ledger, as each invoice's voucher posts it, so
  nothing of it is left against the customer's account.
* **Who may act on an invoice.** Taking its balance, asking for its cancellation or a return of it goes through the
  patient guard as opening it does: a restricted patient's invoice only by whoever may open the record, since the
  request names the patient and lists the medicines.
* **Back the way it came** (`SaleRefunds`). Each refund is a payment of the sale naming the payment it pays back
  (`refund_of_payment_id`), in that payment's mode and with its reference: cash from the till only for money that came in
  as cash, a card payment back to the card, UPI by UPI. A cancellation pays every payment back whole. A return pays back
  what is left after the balance due, shared among the payments in proportion to what each has left, to the paisa (each
  share rounded down, the paise left over to the largest remainders); payments taken together count cash, then card, then
  UPI. Refunds made before refunds named a payment are taken off the last payments first. The day book counts a return's
  money in each mode it went back in.
* **Applied only as asked.** Approved, the change is made in the approval's transaction, only over the invoice as it was
  asked (its version): a payment, a return or a cancellation made since, a line that expired, or a refund that would no
  longer split the same way fails the request (`approval.stale`) and changes nothing. A cancellation is approved only on
  the invoice's own day (the day book keeps a same-day cancellation out of the books, and a previous day's invoice is
  corrected by a return, a credit note): after midnight, or once the invoice has an IRN, it fails and the pharmacist
  takes a return instead. The stock ledger and the register name the approver as who recorded it, with "asked for by …,
  approved by …", and the change is audited (`pharmacy.sale_cancelled`, `pharmacy.sale_returned`) with both names.
* **A write-off is recorded.** A line not restocked comes back into its batch (`Return`) and goes out again as a
  write-off (`Adjustment`, or `ExpiryWriteOff` for an expired one), under the return's reference with "not restocked: …":
  the ledger shows what came back and what was destroyed, and a Schedule H1/X or NDPS drug has both lines in the
  controlled-drug register (the NDPS annual return counts it as returned by the patient and written off).
* **Ward returns.** A ward return restocked is made at once. One with a line not restocked waits for a second pharmacist
  (`pharmacy.ward_return`, approved by another holder of `pharmacy.ip.issue`, who must be able to open the patient's
  record); nothing is credited to the stay or written off until then. Approved, it is written off as above: a controlled
  drug is entered in the register as returned from the ward and written off, recorded by the approving pharmacist, so the
  second pharmacist is the witness of what is destroyed. The issue shows the return waiting (`pending`), and the request
  names any controlled or high-alert drug among the lines. A high-alert drug that is not on a register is written off in
  the stock ledger only.
* **Cash refund of paid medicine returned from the ward.** When the medicine was billed and the patient paid, the return's
  credit sits on no bill: the patient is owed it in cash. A holder of `pharmacy.ip.refund` asks for it from the return's
  row (`pharmacy.ip_return_refund`, reason required); a holder of `pharmacy.ip.refund.approve` approves it, by default
  only the hospital administrator (Nana Hospitals, 22 Dec 2026), never the one who asked, and must be able to open the
  patient's record. The pharmacist then hands over the cash with the receipt. The approval makes a self-pay bill of the return's credit lines in Billing, finalized
  with its own number, and a refund on it approved by the asker and paid in cash, in the approver's name, at counter `Pharmacy`, so
  it shows in the day-end report by counter and goes to Tally as a cash refund. The cash paid is capped at the cash the
  stay paid in (else 422 `billing.return_refund_cash`, settled at the billing desk). The amount is what the patient paid
  for the returned units, not their price: less their share of the sale line's and the sale bill's discount, rounded to the
  rupee as the bill of returns rounds it. The approval shows that amount, and nothing is paid if the bill comes to another
  (`approval.stale`); the receipt prints the difference from the lines' price. Stock and registers moved with the
  return already; the refund only moves money. Each return says where it stands (`refund.state`): `Refundable`,
  `OffTheBill` (taken off before billing, nothing paid), `ToThePayer` (an insurer or company settled the bill and gets
  the credit), `AtTheBillingDesk` (the stay still owes, or the credit is on a bill), `Refunded` (with the refund and bill
  numbers, and the 80 mm receipt the pharmacist prints: the patient's receipt, and below a line to cut along the
  hospital's copy, which the patient signs). A stay whose account is closed after its final bill can still take returns
  while the patient is in: the late credits make a supplementary bill at the billing desk instead.
* **No returns after the discharge** (Nana Hospitals, 22 Dec 2026). Once the patient is discharged, a ward return is refused
  (422 `pharmacy.return_after_discharge`), asked again under the stay's lock. So that nothing is left open, a planned
  discharge waits for the stay's returns (`MedicineReturnDischargeHolds`): 422 `discharge.medicine_return_open` while a
  ward return waits for approval, and `discharge.medicine_refund_open` while a paid return (`Refundable`) is not handed
  back or billed yet. Neither can be overridden, and neither holds a death or a patient who left against advice or
  absconded. A ward return still waiting when they left is refused when it is approved
  (`pharmacy.return_after_discharge`): the request ends as failed, and nothing is credited, written off or entered in the
  register.

### In-patient pharmacy — `/ward-indents`, `/ip-issues` (PH-03)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/ward-indents?page&status&admissionId&includeClosed` · `/ward-indents/{id}?storeId` | `pharmacy.ip.issue` or `pharmacy.ip.indent` | → paged `WardIndentListItem` (STAT first, then oldest) · `WardIndentDetail` (lines with availability) |
| POST | `/ward-indents` | `pharmacy.ip.indent` | `RaiseWardIndentRequest` (patientId, admissionId, visitId, wardName, bedLabel, urgency Routine/Stat, prescriptionId? (the in-patient e-prescription it supplies), remarks, lines[itemId, quantity, remarks]) → 201 `PharmacyDocumentCreated`; 400 on `admissionId` (an admission of another patient, of another facility, or none: *The patient's own stay*); 422 `admission.closed` / `admission.cancelled` for a stay that has ended or was cancelled; 400 on `prescriptionId` (not one of the patient's in-patient prescriptions of the admission) |
| POST | `/ward-indents/{id}/cancel` | `pharmacy.ip.issue` or `pharmacy.ip.indent` | `PharmacyReasonRequest` → 204 (what was already issued stays issued) |
| GET | `/ip-issues?page&admissionId&patientId` · `/ip-issues/{id}` | same | → paged `IpIssueListItem` · `IpIssueDetail` (lines with charge ids, returns with their `refund` standing, `pending`: a ward return or a cash refund waiting for a second pharmacist) |
| POST | `/ip-issues` | `pharmacy.ip.issue` | `IpIssueRequest` (storeId, wardIndentId? or queueEntryId?, patientId, admissionId, visitId, lines[itemId, quantity, batchId?, wardIndentLineId?, queueLineId?, substitutionReason, prescriberConsent, formOverrideReason?, laterBatchReason?], confirmControlledDrugs) → 201 `IpIssueCreated` (id, number, totalAmount); 400 on `admissionId` and 422 `admission.closed` / `admission.cancelled` as for an indent, whatever the issue is against (a direct issue's patient and admission, an indent's, a prescription's); an indent's line of a drug its prescription carries is issued for that prescription line (below). A substitute for a prescription line follows the dispensing rules, its dosage form and release included (422 `pharmacy.substitution_form_mismatch`; `pharmacy.form_override` audited at Critical against the issue). A batch named out of expiry order is refused as at the counter (422 `stock.expiry_order`, *Batches in expiry order*). A medicine no doctor ordered that the allergy and interaction check blocks is refused (422 `medication.order_required`, *A medicine no doctor ordered*) |
| POST | `/ip-issues/{id}/returns` | `pharmacy.ip.issue` | `WardReturnRequest` (lines[ipIssueLineId, quantity, restock], reason; each line once) → 201 `WardReturnCreated` (id, number, creditAmount) when every line is restocked; otherwise 202 `ApprovalRequestDto` (kind `pharmacy.ward_return`) for a second pharmacist |
| POST | `/ip-issues/{id}/returns/{returnId}/refund` | `pharmacy.ip.refund` | `{ reason }` → 202 `ApprovalRequestDto` (kind `pharmacy.ip_return_refund`) for the hospital administrator; 422 when the return is not `Refundable` (its standing's reason) or a request already waits |

**The patient's own stay.** The ward names the patient and the admission an indent or a direct issue is for, and what
the pharmacy issues is charged to that stay. So the stay must be the patient's own, in the facility the pharmacy serves,
and still going on (admitted, or with the discharge begun, when take-home medicines go): `InpatientStays.Refusal`, read
from Inpatient's `IAdmissionDirectory` (Platform contract: the stay's patient, facility, status and own visit; the
pharmacy does not reference Inpatient). An admission of another patient, of another facility, or one nobody has is
refused with a field error on `admissionId` (another patient's admission number is not named back), and a stay that has
ended or was cancelled with 422 `admission.closed` / `admission.cancelled`, before anything is stored, moved or charged.
An issue asks it of the stay it goes on however that was named: the direct issue's, the indent's (raised before this
check, or for a stay that ended since), the in-patient prescription's (whose admission Clinical took from the client). It
is asked again in the indent's or the issue's own transaction under the stay's lock (`EncounterLocks`), which the
discharge and the cancellation take as well: a discharge saved at the same moment is either read by the indent or the
issue, which is refused, or finds the indent pending and cancels it with the stay's others. A return from the ward follows
the issue it reverses, after the discharge too, as before. **The visit** an indent or a direct issue names is the stay's
own (`InpatientStays.VisitFor`): a `visitId` that is neither empty nor the stay's visit is refused with a field error on
`visitId` before anything is stored; empty, the stay's visit is stored and charged (an indent or a prescription that
carries a visit keeps it), so another patient's visit never carries this patient's medicine charges.

**An indent for an e-prescription.** The ward raises an indent for an e-prescribed medicine with its prescription
(`prescriptionId`): the staff app's indent form sets it when an active e-prescription line of the patient's chart names
the drug (for staff who can read the chart), one prescription per indent, and says which medicines are on another one,
to indent on their own. A medicine on the indent that the prescription's IP queue entry has a line for, with a quantity
left to supply, is issued for that line. The line is held as the queue holds it: not before a pharmacist acknowledges a
prescriber's override (422 `pharmacy.override_unacknowledged`), and a restricted antibiotic only as stewardship allows:
for a prescription line, and for the patient and the antibiotic, whatever the issue is against (an indent with no order, a direct issue, a ward order stopped after the team rejected it): only with an approved request for it still in force (within the days approved, not stopped at its review), or a pending one inside its first 24 hours, from a prescription line or a ward order of the admission the issue goes to; an approval of an earlier stay covers nothing after a readmission (422 `ams.approval_required`). The checks and the issue are one transaction, and the checks read the requests they rely on FOR SHARE, so a rejection, a review that stops a course, or a withdrawal (a stopped order, a cancelled prescription, the end of the stay) recorded as the vial is issued is either read by the issue, which is refused, or recorded after it. The OP dispense of a prescription line is held by the same rule: an approval whose days are over, or stopped at its review, no longer lets the line go out.
The issue line carries the prescription line, so the MAR charts the prescription's own line and makes no second one.
What is issued, up to what is left on the line, is counted on the queue entry, which then does not offer, issue or
charge it again; more than is left (a replacement ampoule) is the indent's own. A statutory register entry names the
prescription and its doctor. A medicine the prescription does not carry is issued on the indent alone, and the MAR
charts it on the chart's line of that drug, if any (`docs/modules/inpatient.md`, *What the pharmacy issues*).

**A medicine no doctor ordered** (review medication-safety-4; SRS revision 2.5). A medicine on an issue that no
prescription line carries (on an indent with no prescription line behind it, or a direct issue) and that is not on the
patient's ward chart (an active ward order, or a medicine issued before, matched by drug item or by generic name;
`IWardMedicines`) gets the allergy and interaction check a prescription gets when it is handed over: against the
patient's active allergies, their current medicines and what the pharmacy dispensed to them lately
(`IDispensingSafetyCheck`). A blocking finding refuses the issue with 422 `medication.order_required`, every finding in
`data`, blocking ones first; no reason of the pharmacist's lets it go, as nobody prescribed the medicine
(`UnorderedMedicine`). The doctor writes the order over the alert, where the clinical reason is asked for and audited,
and the medicine is issued against it. A warning does not stop the issue and is audited with it. A medicine on the
chart was checked when it went on it. The check runs when the medicine is issued, not when the indent is raised; the
issue screen shows the alerts, says to ask the doctor for the order, and offers no way over them.

**What the ward charts after the issue** (SRS revision 2.7). The ward keeps the chart's own limits whatever the pharmacy issued:
an extra dose of an order the round schedules is kept to its doses a day and the spacing of its round times, a new order "as
directed" carries its least time between doses or its most doses in 24 hours, and a medicine typed in with no order adds the
same medicine given in the 24 hours before to its maximum daily dose (inpatient.md). The "As directed" chart line the IP pharmacy
makes for a medicine it issues with no prescription has no limits and is not judged.

**A batch that lasts** (review finding PH-3). FEFO, or a batch named, with a minimum shelf life sized to what the issue
supplies: an issue against an indent, daily or STAT, and a direct issue supply the doses due now and last to the end of
tomorrow; an issue against the in-patient prescription lasts the days its quantity covers of the line's course (the
whole course when it supplies the whole course), up to a week (`InpatientPharmacyService.WardShelfLifeDays`). FEFO passes
over a batch that does not last, and one named that does not is refused while what lasts covers the quantity (422
`stock.batch_short_expiry`, naming the date). When nothing in the store lasts that long, the issue is not refused: it
names the batches in date today and the date the supply must last to (422 `ip_issue.short_expiry`), and goes out with the
pharmacist's reason (`shortExpiryReason`): what lasts first, the rest from those batches, earliest expiry first, and
only the doses due before they expire: on an issue against the prescription in the queue, which supplies days of its
course, more than the course's doses through the expiry is refused (422 `ip_issue.short_expiry_exceeds`, saying how much
may go now; `ShortDatedAllowance`). An indent, daily or STAT, and a direct issue are not capped, since a first or loading
dose can be more than a day's average: the refusal and the reason dialog ask for the doses due now only. The
reason is audited (`pharmacy.ip_issue_short_dated`), kept on each short-dated line (`ip_issue_lines.short_expiry_reason`)
and printed on the ward slip with the expiry. `WardIndentDetail` gives each line's `minimumShelfLifeDays`, and the IP
queue's lines their course, so the issue screens suggest what the server takes. The MAR's own expiry check at charting is
the in-patient module's.

**Where the medicines go** (review finding PH-4). The ward and bed an indent carries are the ones the ward gave when it
raised it, and the patient may have moved since. So the indent screen reads the stay's ward and bed at issue time, from
the admission (`GET /api/v1/inpatient/admissions/{id}`, for staff who may read admissions, as the IP pharmacist may): the
issued dialog says where to send the medicines, warns when the patient has moved, and the ward slip names the stay's bed.
When the stay cannot be read, the dialog says the indent's ward and bed and that the current bed could not be checked,
and the slip labels them "as raised"; the list of indents labels them "when raised". Each read is the admission's detail,
recorded as a view of it. The pharmacy does not reference Inpatient, and `IAdmissionDirectory` gives no ward or bed, so the server keeps
the indent's words as given.

**Charges** go through `IChargePoster`, which is implemented by Billing and idempotent on SourceModule + SourceReference:
* Each issue line is posted at its price (`UnitPriceOverride` = the line's `unitPrice`) with
  `SourceModule = "pharmacy.ip"` and `SourceReference = <issue line id>`. Service `PHARM-MED` (drugs), `PHARM-IMPL`
  (implants) or `PHARM-CONS` (consumables and surgicals). The price is the batch MRP, or for a price-controlled implant
  its NPPA ceiling price (item master) when that is lower, as for a pack printed before the ceiling was cut; the line
  keeps both (`unitMrp`, `unitPrice`), and a return is credited at `unitPrice`.
* A device line (an implant, a consumable or a surgical item) also sends its `device`: brand, manufacturer, specification,
  batch, MRP and ceiling, printed beneath it on the bill (NPPA); its name carries no batch. A medicine's name keeps
  "(batch …)". A return's credit line carries the device as it was issued: its ceiling is the price charged when that
  was below the pack's MRP, not a ceiling revised since.
* A ward return of a whole, untouched line cancels that charge (`CancelAsync("pharmacy.ip", lineId)`). Otherwise
  (a partial return, or Billing refuses because the line is already billed) it posts a **negative-quantity** credit
  line with `SourceModule = "pharmacy.ip.return"` and `SourceReference = <return line id>`.
* Missing or inactive service items fail with `pharmacy.service_items_missing`.

### Registers — `/registers` (PH-06 statutory)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/registers/controlled?page&storeId&itemId&schedule&from&to` | `pharmacy.registers` | → paged `ControlledRegisterRow` (Schedule H1/X and NDPS; per item and store in posting order: movement, quantity in/out, running balance, batch/expiry, patient name/UHID/address, prescriber and registration number, prescription and document number, recorded by, remarks); each page read is audited (`pharmacy.register.viewed`), and a restricted patient the reader may not open is named by the initials without the address |
| GET | `/registers/controlled/export?…` | `pharmacy.registers` | → CSV (UTF-8 BOM, IST times, formula-injection-safe cells), every name and address in full (the register the inspector is given); the export is audited |
| GET | `/registers/schedule-h?page&storeId&from&to` | `pharmacy.registers` | → paged `ScheduleHRegisterRow` (Schedule H supplies from sales and IP issues, with patient and address, prescriber with registration number and address, prescription number and date, drug, batch, expiry and quantity, as Rule 65 of the Drugs and Cosmetics Rules 1945 asks; H1 lines are in the controlled register); each page read audited, a restricted patient by the initials and without the address as above. The Analytics report `schedule-h-register` reads the same query (`ScheduleHRegisterQuery`), see [pharmacy-reports.md](pharmacy-reports.md) |
| GET | `/registers/schedule-h/export?…` | `pharmacy.registers` | → CSV with the same columns, audited |

The controlled-drug register holds exactly one line per stock-ledger movement (unique `ledger_entry_id`). Pharmacy
documents write their own lines with the patient and prescriber. A line is dated as its stock moved: at its stock-ledger
row's time, which the stock service stamps under the item's lock (as the lines of other modules' movements are dated), so
the register runs in the order its balances were taken. A time taken before the lock would put two sales of one drug made
at the same moment in the other order, and a correct narcotic count would differ from the register's last balance (review
finding PH-2). A sale entered from paper after a downtime is written when it is entered, and its `remarks` carry the
paper's time and the invoice (the invoice, the GST return and the day book keep the paper's date). `remarks` are shown on the register page, in its CSV, and
on the NDPS accounts (Form 3H, Form 3E and the Form 3H CSV). Everything else arrives through
`ControlledStockMoved` (see Events): GRN, transfers, adjustments, write-offs, OT consumption.

### Recall trace — `/recalls/trace`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/recalls/trace?itemId&batchNumber` | `pharmacy.registers` | → `RecallTrace`: every hand-over of the batch (matched by item and batch number, any case) to a patient, oldest first: OP dispensing against an e-prescription, counter sales (to a registered patient, or a walk-in by the name and phone given at the counter) and issues to the ward for an admitted patient, each with the document, the store, the patient's UHID, name and phone, what was given, what came back and what the patient kept; cancelled sales are left out. Also the stores still holding the batch, and whether each holds it on recall. Audited `pharmacy.recall_trace` (PHI access, Warning) with who ran it, the batch and how many patients |

The staff app's **Recall trace** page (Pharmacy) runs it only when asked, never as one types, and prints the call-back
list on the letterhead with a column to note each patient contacted. It does not reach implants recorded against an
operation or stock consumed in a ward sub-store, which are not issued to a named patient by batch through the
pharmacy; the stock ledger follows those. A batch is held on recall from Stock (`inventory`), and released only with a
second person's approval (see the Supply chain module).

### NDPS accounts — `/ndps` (NDPS Rules 52-O to 52-T, as amended in 2015)
The NDPS drugs (`NdpsDrugs`) are accounted for from the controlled-drug register, which already holds every movement with
its running balance. Nothing is entered twice: the forms are views of the register. A drug is on the accounts by the drug
master's classification, never by its generic name alone, which is optional: every item marked controlled (NDPS) or on
Schedule X (`Item.IsNarcoticOrPsychotropic`), whatever its generic name says or whether it has one; every item a line of
the register recorded as controlled or Schedule X when it was written, so a drug reclassified since keeps its account; and
the essential narcotic drugs known by their generic name (`EssentialNarcoticDrugs`: morphine, fentanyl, methadone,
oxycodone, codeine and hydrocodone), such as a codeine syrup kept on Schedule H1. Every dispense, return, transfer and
adjustment of such a drug is in the register (it needs a register: controlled, H1 or X), so all of them are on the
accounts, the counts included. The item master refuses an NDPS drug without its generic name, and a controlled one without
Schedule H, H1 or X (supplychain.md).

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/ndps/stores` | `pharmacy.ndps.count` or `pharmacy.registers` | → the stores that have held an NDPS drug |
| GET | `/ndps/daily?storeId&date` · `/ndps/daily/export` | `pharmacy.registers` | → `NdpsDailyAccount` (Form 3H): per drug the opening stock, received, dispensed with each patient's name and UHID, other movements, closing stock, and `balanced` (the closing stock agrees with the register's balance) / CSV. Both audited. On screen a restricted patient the reader may not open is named by the initials, as in the registers; the CSV, Form 3H as the inspector is given it, names every patient in full (left to the hospital, SECURITY.md) |
| GET | `/ndps/patients/{patientId}` | `pharmacy.registers` | → `NdpsPatientRecord` (Form 3E): the NDPS drugs dispensed to the patient, with the prescriber; restricted records refused (VIP guard), the read audited |
| GET | `/ndps/annual?year` · `/ndps/annual/export` | `pharmacy.registers` | → `NdpsAnnualReturn`: January to December, all stores together (transfers between them cancel out): opening, received, consumed (less patients' returns), written off, closing, `balanced`, and next year's estimate (Form 3J: consumption plus 10%, in whole units) / CSV |
| GET | `/ndps/counts?storeId` | `pharmacy.ndps.count` or `pharmacy.registers` | → the last 50 counts with their lines |
| GET | `/ndps/counts/sheet?storeId` | `pharmacy.ndps.count` | → the drugs to count: names only, so the count is blind to the balance |
| POST | `/ndps/counts` | `pharmacy.ndps.count` | `RecordNarcoticCountRequest{storeId, lines[{itemId, counted}], explanation}`: the server takes the register balance at that moment; every drug with stock must be counted |
| POST | `/ndps/counts/{id}/witness` | `pharmacy.ndps.count` | `WitnessNarcoticCountRequest{explanation, version}`: a second user, never the counter (422 `ndps.witness_self`); a difference must be explained (400 `explanation`) and alerts every holder of `pharmacy.registers` after the save |

Not built: the application for recognition (Form 3F) and the certificate (Form 3G), which are paper between the
hospital and the State Drugs Controller (left out of Release 1 again: the recognition is held on paper and its number
is not yet recorded anywhere in HC360). The annual return's form number and due date are taken from secondary sources
(Form 3I, before 31 March); check them against the Gazette before relying on them.

### Adverse drug reactions — `/adr` (Pharmacovigilance Programme of India)
A suspected reaction is reported on the PvPI suspected ADR reporting form by whoever saw it: the reaction and its dates,
seriousness (death, life-threatening, hospitalisation, disability, congenital anomaly, intervention, other) and outcome,
the suspected and concomitant drugs with batch, dose and dates, dechallenge and rechallenge, tests and history. The
patient is named by initials, as the form asks. A reporter sees and corrects their own drafts; pharmacovigilance
(`pharmacy.adr.manage`) sees every report, assesses causality (WHO-UMC) and records it as sent to the ADR monitoring
centre, after which it cannot change. A serious reaction is due within 15 days of the hospital learning of it
(`dueBy`, `overdue`). Reads and prints go through the patient guard and are audited.

A new report raises an incident (type AdverseDrugReaction) in the Quality register in the same save, unless an incident
number was given on the form: death is graded death; life-threatening, disability or a congenital anomaly severe (so a
root-cause analysis is due); any other seriousness moderate; a non-serious reaction mild. The incident's number is kept
on the report.

| Method | Path | Permission | Request → Response |
|---|---|---|---|
| GET | `/adr?status` | `pharmacy.adr.report` or `.manage` | → `AdrReportListItem[]` (one's own, or all for pharmacovigilance) |
| GET | `/adr/{id}` · `/adr/{id}/document` | reporter or `pharmacy.adr.manage` | → `AdrReportDto` / the printable PvPI form |
| GET | `/adr/patients/{patientId}/medicines` | `pharmacy.adr.report` or `.manage` | → what the pharmacy gave the patient in the last 90 days (sales and ward issues), to fill in the drugs |
| POST · PUT | `/adr` · `/adr/{id}` | `pharmacy.adr.report` (PUT: reporter or `.manage`) | `SaveAdrReportRequest` (PUT with `version`); 422 `adr.submitted` once sent |
| POST | `/adr/{id}/submit` | `pharmacy.adr.manage` | `SubmitAdrReportRequest{causality, submittedOn, reference, version}` |

Not built: sending to VigiFlow (the report is entered there, or mailed to the AMC, from the printed form).

### Refills — `/refills` and the patient portal (PH-05, PP-05)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/api/v1/pharmacy/refills?page&status` | `pharmacy.refills` | → paged `RefillRequestDto` |
| POST | `/api/v1/pharmacy/refills` | `pharmacy.refills` | `CreateRefillRequest` (queueEntryId, preferredPickupDate, notes) → 201 `RefillRequestCreated` |
| POST | `/api/v1/pharmacy/refills/{id}/safety-check` | `pharmacy.refills` | → 200 `DispensingSafetyCheckResponse` (checked, isBlocked, alerts): the allergy and interaction check the approval will get, before it is made; nothing is saved. Through `PatientAccessGuard` |
| POST | `/api/v1/pharmacy/refills/{id}/approve` | `pharmacy.refills` | `ApproveRefillRequest` (overrideReason?, safetyOverrideReason?; the body may be left out) → 200 `RefillApproved` (queueEntryId, safetyAlerts): a new queue entry `<Rx number>/R<n>` with the full prescription; the patient gets `pharmacy.refill_ready`. 422 `refill.prescriber_registration_lapsed` (*Refill rules*) until `overrideReason` is given; 422 `pharmacy.safety_block` (data: the findings) when the allergy and interaction check stops it, until `safetyOverrideReason` is given; 400 on a reason under 10 characters; 403 `patient.restricted` (through `PatientAccessGuard`, before anything is checked, so the findings are not shown) to someone who may not open a restricted patient's record |
| POST | `/api/v1/pharmacy/refills/{id}/reject` | `pharmacy.refills` | `PharmacyReasonRequest` → 204 |
| GET | `/api/v1/portal/refills` | `portal.access` | → `PortalRefillView` (refillable prescriptions and requests of the patients linked to the portal user) |
| POST | `/api/v1/portal/refills` | `portal.access` | `CreateRefillRequest` → 201 (only for linked patients, via `PortalPatientScope`) |

Refill rules. Authorised on the original OP prescription only, at most 12 refills, with an expiry date.
* Never for prescriptions containing H1/X/NDPS medicines (`refill.controlled`).
* A refill needs the prescription dispensed first (`refill.not_dispensed`) and authorisations left
  (`refill.none_left`, `refill.expired`).
* A request is decided only once (`refill.decided`).
* **The allergy and interaction check** (`DispensingSafety`, through `IDispensingSafetyCheck`, kept by Clinical). Before it
  is queued, the refill's prescription is checked as it would be signed today: against the patient's active allergies and
  current medicines (signed prescriptions but the one it repeats, the ward's, and what the pharmacy dispensed to them in
  the last 30 days but for that prescription) and its own lines. An allergy recorded, or a medicine started, since the
  prescription was signed is found. A blocking finding refuses the approval (422 `pharmacy.safety_block`, every finding in
  `data`; nothing is used or queued) unless the pharmacist gives the clinical reason for queuing it anyway
  (`safetyOverrideReason`, at least 10 characters), audited at Critical (`pharmacy.safety_override` against the request,
  with the reason, what was overridden and the warnings shown). Warnings need no reason: the approval goes ahead, carries
  them (`RefillApproved.safetyAlerts`), and records that they were shown (`pharmacy.safety_warnings_shown`, Warning). The
  refill requests screen shows what the check finds when the approval dialog opens (`/refills/{id}/safety-check`), asks for
  the reason when a finding blocks, and says after the approval that the warnings are shown again when it is dispensed. It
  is checked again when it is dispensed (*Dispensing rules*); what its prescriber overrode at signing is not acknowledged
  for a refill, which is checked as it would be signed today.
* Cancelling the prescription revokes the remaining refills and lapses pending requests.
* **A lapsed prescriber registration.** A refill is dispensed in the name of the doctor who wrote the prescription, so
  recording the refill authorisation (`POST /queue/{id}/refills`) and approving a refill request (`/refills/{id}/approve`,
  the portal's requests too) both ask HR, through `IRegistrationStanding`, whether that doctor's medical council
  registration has lapsed today in India (at least one recorded and none valid; none recorded is not a lapse). If it has,
  the call is refused with 422 `refill.prescriber_registration_lapsed`, naming the registration and when it expired and
  saying a registered doctor must repeat the prescription. It goes ahead only with `overrideReason`, a clinical reason of
  at least 10 characters once trimmed (400 otherwise): audited at Critical as
  `pharmacy.refill_authorised_lapsed_registration` or `pharmacy.refill_approved_lapsed_registration`, with the reason and
  the registration. The same rule as Clinical's refill of an e-prescription (`docs/modules/clinical.md`, *The prescriber's
  registration*); no second person is asked for.
  * Recording refills is held to the registration only when it **grants more**: more refills than are authorised now, or a
    later end date (or none was authorised before), and some refill left to use. Lowering the refills, shortening them or
    ending them (what a pharmacist does on hearing of a lapse) goes through with no reason (`PharmacyQueueEntry.GrantsMoreRefills`).
  * Both screens take the override: on the 422 the refill requests screen (approve) and the queue entry's *Authorise refills*
    dialog open the reason dialog (the server's message, a reason of at least 10 characters once trimmed) and send the same
    request again with `overrideReason`.
  * A refill entry approved over a lapsed registration is marked for the pharmacist who dispenses it: the entry's
    `safetyOverrideReason` and every line's `safetyOverride` carry "Prescriber's registration lapsed (...); refill approved over
    it: <reason>", the place a blocking safety alert is carried, so each line is acknowledged by a pharmacist before it is
    dispensed (`POST /queue/{id}/lines/{lineId}/acknowledge-override`).

### Medical camps — `/camps` (medicines given free of cost)
A medical camp the hospital holds away from its premises (a village camp, a school screening, an eye camp), where
medicines are given free. The pharmacy records the camp, issues medicines to it from a pharmacy store and takes back what
comes home unused. **Nothing is billed, sold, charged or invoiced**: the stock leaves at cost as an issue
(`StockMovementType.Issue`, reference module `pharmacy.camp_issue`, the issue's number) and what comes back goes into the
batch it left (`Return`, `pharmacy.camp_return`). The batch expiring first goes first, with the pharmacy's expiry order
(PH-01): a later batch named goes only with `laterBatchReason`, audited. A medicine kept in a statutory register
(Schedule H1 or X, or a controlled drug) is not issued to a camp (422 `camp.register_item`): it is dispensed at the
counter against a named patient and prescriber.

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/api/v1/pharmacy/camps?page&search&status&from&to` | `pharmacy.camps` | → paged `MedicalCampListItem` (camp day, name, place, state, people seen, people recorded by name, issues, value given at cost and at MRP), newest camp day first; `search` matches the number, the name or the place |
| GET | `/api/v1/pharmacy/camps/{id}` | `pharmacy.camps` | → `MedicalCampDetail`: the camp, its totals (at cost, at MRP, GST on cost), each medicine's issued, came back and given, and each issue with its batches |
| POST | `/api/v1/pharmacy/camps` | `pharmacy.camps` | `SaveMedicalCampRequest` (name, campDate, place, organiser?, doctorName?, storeId: a pharmacy store, peopleSeen?, notes?) → 201 `PharmacyDocumentCreated` |
| PUT | `/api/v1/pharmacy/camps/{id}` | `pharmacy.camps` | `SaveMedicalCampRequest` with `version` (required) → 204; 422 `camp.closed` once closed or cancelled |
| POST | `/api/v1/pharmacy/camps/{id}/issues` | `pharmacy.camps` | `CampIssueRequest` (storeId? (the camp's when left out), remarks?, lines: itemId, quantity, batchId?, laterBatchReason?) → 201 `CampIssueCreated` (id, number, costValue, shortfalls: what the store lacked, the rest went); 422 `camp.closed`, `camp.register_item`, `stock.insufficient` (nothing in stock), `stock.expiry_order` |
| POST | `/api/v1/pharmacy/camps/{id}/issues/{issueId}/returns` | `pharmacy.camps` | `CampReturnRequest` (lines: campIssueLineId, quantity; reason) → 204, into the batches the lines left; 422 `camp_return.exceeds_issued`, `camp.closed` |
| POST | `/api/v1/pharmacy/camps/{id}/close` | `pharmacy.camps` | `CloseMedicalCampRequest` (peopleSeen?, version) → 204: what is still out counts as given; nothing more is issued or taken back, and nobody more is recorded. 400 on `peopleSeen` when it is fewer than the people recorded; left out, it is theirs. Audited `pharmacy.camp_closed` |
| POST | `/api/v1/pharmacy/camps/{id}/cancel` | `pharmacy.camps` | `CancelMedicalCampRequest` (reason, version) → 204, only when nothing is left issued to it (422 `camp.has_issues`: take it back first) and nobody is recorded at it (422 `camp.has_visitors`: it took place). Audited `pharmacy.camp_cancelled` |

Every issue and return touches the camp (`last_moved_at`), so a close or cancel made at the same moment conflicts (409)
instead of passing it by. Each issue line keeps the batch's cost (before GST), its MRP and the item's GST rate of the
day, and the issue keeps the pharmacy's own GSTIN when it was in force that day (`seller_gstin`; null under the
hospital's). **GST and Tally.** A camp issue is not a supply for consideration, so no invoice is made and nothing goes to
the GST returns or to Tally, as with a stock write-off. The camp reports show the GST paid on what was given away
("GST on cost" = given × cost × the GST rate): the input tax the accountant may have to reverse for goods given free
(CGST Act s.17(5)(h)). Whether to reverse it, or instead to treat a camp as the pharmacy's supply to the hospital at cost
+ 10% (as an issue to a department is, see *The pharmacy's own GSTIN*), is the accountant's decision; nothing is posted
until it is made.

The reports **Camp medicines given free** (`camp-medicines-issued`: per camp, medicine and batch) and **Medical camp
summary** (`camp-summary`: per camp) are in Analytics (*Pharmacy: stock*), by the camp's day, with the usual export and
print. They open for whoever runs the camps (`pharmacy.camps`), MIS and accounts, not for the front office, which reads the
pharmacy's other reports. The *Stock transaction* report, which the front office does read, says only that medicines went to
a medical camp or came back from one, without the camp's name or place.

### Camp records — `/api/v1/camp-records` (the people seen at a camp)
Everyone seen at a medical camp, with name, age, phone numbers and vital signs (`CampVisitor`, table
`pharmacy.camp_visitors`). A menu module of its own, *Camp records* under Patient services, apart from the camp's medicines.
It follows the pharmacy feature's switch, as the camps do.

* **A light record, not a registered patient.** A camp sees many people quickly and few of them come to the hospital, so a
  visitor takes no UHID and appears in no patient list, chart, bill or merge (blood donors are kept apart the same way).
  The name, age and phone number (E.164) are kept as registration keeps them, so one who comes is registered from them. No
  link to a registration is made yet.
* **What is asked.** Name, age in years (months too for a child under three) and phone number, or that the person has
  none. An alternate number is optional and must be another number. The vital signs are the chart's: temperature (°F or °C),
  pulse, respiratory rate, blood pressure, SpO₂, height and weight (BMI is worked out) and blood glucose with when it was
  taken. Their limits are `RecordVitalsRequestValidator`'s, run on the same request, and the flags `VitalSignsAssessor`'s,
  for the age on the camp's day. Each is optional, and the screens count who has none. Pain score, GCS and the early warning
  scores belong to a bed or an emergency and are not asked.
* **Aadhaar.** Optional: nobody is refused for not giving it. As for a registered patient, the number is
  kept encrypted with its last four digits and a keyed blind index (`AadhaarCustody`; SECURITY.md, "Aadhaar numbers"). The
  screens show the last four digits; `aadhaar.open` beside `camps.records.manage` opens the number, with a reason. All of it
  is left out of the audit trail, and no error, log line or report repeats the number. A correction that leaves it out keeps
  what is on record; `removeAadhaar` takes it off. `aadhaarConsent` is the tick *The person agreed*, kept with who
  ticked it and when; the wording is the hospital's.
* **Who.** The hospital administrator alone records people and sees them, by default. The two permissions stay apart, so a
  hospital can give a role of its own the entering without the seeing. `camps.records.enter`
  is answered with a number and the vital-sign flags, never with a saved person, and shows the open camps with their number,
  day, name and place, to choose one. `camps.records.manage` lists, searches, opens and corrects the people, and sees every
  camp with its doctor and how many are recorded. With the entering alone, whoever recorded a person can correct that one
  while the camp is open, from what they typed (`CampVisitorService.CorrectAsync`); anyone else's is refused with 403
  `camp_visitor.not_yours`. Vital signs taken after that are added by an administrator. `pharmacy.camps` shows only how many
  were recorded. The version before gave every staff role the entering. The next start takes those defaults back
  (`IdentitySeeder`); a role an administrator gave it to by hand keeps it until an administrator takes it away.
* **From Excel.** `GET …/format` makes the empty workbook for one camp (`CampVisitorFile`): the sheet to fill, with lists for
  Yes and No, and a sheet that says what goes in each column and names the camp. `POST …/uploads` reads the filled one, first
  with `dryRun` to say what is in it. Columns are found by their headings, in any order. Each row keeps the entry screen's
  rules (`SaveCampVisitorRequestValidator`). One row to correct saves nobody, and each problem names its row and column. The
  same person twice in the file is a problem; one already at the camp is left as they are and listed with their number, so a
  file that grew can be uploaded whole. An Aadhaar number needs Yes under *Agreed to give Aadhaar*. A file made for another
  camp, an old .xls, a file with a password and anything else are refused with what to do. At most 2,000 people and 5 MB. The
  file is not kept; the upload is audited as `camps.records.uploaded`, with counts and no names.
* **A call afterwards.** `mayContact` says that the person agreed to be called. Only those can be added to the CRM
  ([engagement.md](engagement.md#leads-apiv1crmleads-crmleadsmanage)), and only by someone who holds both `camps.records.manage`
  and `crm.leads.manage`.
* **Tracing a person.** One list over every camp. A search matches either phone number in full, the name, the full Aadhaar
  number, and within one camp the No. The screen keeps what is typed out of the page's address.
* **How long.** 5 years from the camp's day (`records.camps` in the retention schedule, at least 3; see
  [privacy.md](privacy.md)). Each record shows the day it is kept until. Past it, records are counted on the Retention screen
  and listed with `pastPeriod`, for the hospital to decide: nothing is deleted automatically.
* **On record.** Every change is in the data audit, and every read of the list or a person is `camps.records.viewed` (PHI
  access, with the ids shown and never what was searched for). The list masks the phone numbers. Nothing is deleted: one
  entered by mistake is marked entered in error with a reason, keeps its number and is not counted.
* **People seen.** `peopleSeen` is the count staff wrote, or the people recorded when they are more (`MedicalCamp.CountSeen`),
  on the camp screen and in the *Medical camp summary*. A camp kept with only a count keeps it. Closing takes no count
  below the people recorded; a higher one is allowed, for people seen but not recorded.
* **Several at once.** A new person is numbered under the camp's row lock, which closing and cancelling take too, so two
  staff never get the same number and nobody is added behind a close.

*Either* is `camps.records.enter` or `camps.records.manage`.

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/api/v1/camp-records/camps?page` | either | → paged `CampForVisitors` (number, name, day, place, doctor, state, people recorded, without vital signs), newest camp day first; cancelled camps left out. With `camps.records.enter` alone: the open camps, with doctor and counts null |
| GET | `/api/v1/camp-records/camps/{campId}` | either | → `CampForVisitors` |
| POST | `/api/v1/camp-records/camps/{campId}/visitors` | `camps.records.enter` | `SaveCampVisitorRequest` → 201 `CampVisitorSaved` (id, serialNumber, flags, version); 409 `camp_visitor.repeated` for the same name on one of the same phone numbers, or the same Aadhaar number, at the camp, until `confirmedNotRepeated`; 422 `camp.closed` |
| GET | `/api/v1/camp-records/camps/{campId}/format` | `camps.records.manage` | → the empty Excel file for the camp (.xlsx) |
| POST | `/api/v1/camp-records/camps/{campId}/uploads` | `camps.records.manage` | multipart `file`, `dryRun` → `CampFileResult` (checked, people, added, mayContact, alreadyRecorded, problems, critical); `checked` is true when nothing was saved; 400 with why the file is not this camp's format; 422 `camp.closed` |
| GET | `/api/v1/camp-records/visitors?page&search&camp&withoutVitals&pastPeriod` | `camps.records.manage` | → paged `CampVisitorListItem` with the camp, the flags and `keepUntil`, latest camp first |
| GET | `/api/v1/camp-records/visitors/{id}` | `camps.records.manage` | → `CampVisitorDetail`, with the phone numbers in full |
| PUT | `/api/v1/camp-records/visitors/{id}` | either | `SaveCampVisitorRequest` with `version` (required) → `CampVisitorSaved`; with `camps.records.enter` alone only one's own and only while the camp is open (403 `camp_visitor.not_yours`); an administrator's is allowed after the camp is closed, since it changes no count; 422 `camp_visitor.voided` |
| POST | `/api/v1/camp-records/visitors/{id}/aadhaar/open` | `camps.records.manage` and `aadhaar.open` | `OpenAadhaarRequest` (reason, 10 to 300 characters) → `OpenedAadhaar` (number); audited `aadhaar.opened`; 422 `aadhaar.not_kept` when only the last four digits are on record |
| POST | `/api/v1/camp-records/visitors/{id}/entered-in-error` | `camps.records.manage` | `CampVisitorErrorRequest` (reason, version) → 204; 422 `camp.closed`, `camp_visitor.voided` |

The medicines given at a camp are not tied to a person: the pharmacy issues a kit to the camp and takes back what is
left, so what each person was given is not known to it.

### Dashboard
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/api/v1/pharmacy/dashboard?storeId` | any of `pharmacy.queue.read`, `pharmacy.sales`, `pharmacy.ip.issue` | → `PharmacyDashboard` (pending OP/IP entries, partly dispensed, pending ward indents and refills, today's sales/amount/refunds by payment mode, near-expiry (90 days) batches and MRP value, average OP wait) |

### Restricted patients in the pharmacy's lists
The lists follow the restricted-record rules (SECURITY.md, Restricted records; review finding IP-1), as patient search and
the OPD queue do (`PharmacyPrivacy`, over `PatientAccessGuard.HiddenNamesAsync`). The prescription queue, the ward indents,
the issues to the wards, the staff refill requests, the invoices, the statutory registers and the day's narcotic account
(Form 3H) on screen name a restricted (VIP) patient by the initials,
"R. K. S. (restricted)", to a reader who may not open the record (the pharmacist, by default), and in full to one who may
(`patients.restricted.read`, or break-the-glass running for that patient); the UHID and the prescription, indent, issue,
request and invoice numbers stay, so the patient is still served. Opening any of them goes through the patient guard. A
record in a sensitive category keeps its name, as on the bed board: these lists carry nothing of the chart. A cancellation
or return asked on an invoice, and a ward return asked on an issue, name a restricted patient by the initials in the
approval request's summary and details, whoever asked, since whoever decides it reads them later
(`PatientAccessGuard.RestrictedPatientsAsync`).

## The out-patient journey's pharmacy steps (SRS 2.3.D)

Pharmacy reports two steps of an out-patient visit's journey to Patients (`PharmacyJourneySource`, the Platform contract
`IOutpatientJourneySource`; the journey, its setting `patients.outpatientJourney.mandatory` and its gates are in
[patients.md](patients.md#the-out-patient-journeys-steps-are-mandatory-srs-23d-opw-)). Counter sales (OTC) are outside
the journey: a Schedule H, H1 or X medicine is still not sold over the counter without a prescription (`SchedulePolicy`,
422 `pharmacy.prescription_required`), visit or not.

**Pharmacy (OPW-05).** The visit's prescriptions in the queue (out-patient, not refills) are its pharmacy step. It is not
applicable with none, pending while one is pending or partly dispensed (`opd.pharmacy_pending`, naming each prescription
and how many medicines are left), and Done once each is dispensed or closed: "Prescription NHRX… dispensed", "…
dispensed, the rest not in stock", "… not dispensed: bought outside". Closing a visit's prescription says why the rest was
not dispensed (`queue_entries.remainder`: declined, bought outside, not in stock), where the facility enforces the steps.
The dispensing or close (or the dispensing on paper) that leaves none of the visit's prescriptions waiting raises
`VisitPharmacyResolved` with every entry of the visit. It runs in the transaction that saves the entry and takes the
visit's advisory lock (`EncounterLocks`) before it reads the visit's other prescriptions, holding it to the commit: two
pharmacists closing the visit's last two prescriptions at the same moment are put one after the other, and the second,
reading the first's closed, raises it once. The journey endpoint, which reads the entries, stays the authority.

**Pharmacy bill (OPW-06).** A dispensing names the visit on its sale (`sales.visit_id`; a refill's sale names none). The
step is pending while the medicines wait (`opd.pharmacy_bill_pending`), not applicable when nothing was dispensed, pending
while an invoice of the visit leaves the patient something to pay ("Invoice NHPH…: Rs.26.00 due: collect it at the
pharmacy counter"), and Done once none does: paid in full, or the balance left on credit to the payer the visit is on (an
insurer, a corporate or a government scheme verified at check-in). A self-paying patient's credit is a balance still
owed, collected with `POST /sales/{id}/payments`. Sales from before sales named their visit are found by their queue entry
(or their paper sale number). The dispensing that settles an invoice, or the collection that pays it off, raises
`VisitBillSettled` (`bill: Pharmacy`, `Paid` or `OnPayerCredit`).

## Events

| Event | Direction | Behaviour |
|---|---|---|
| `PrescriptionSigned` (Platform.Contracts, from Clinical) | handled, same transaction | Creates the queue entry in the prescriber's transaction, with the doctor's override reason, the account that signed, and each line's overridden alerts. Idempotent: at most one non-refill entry per prescription (unique filtered index) |
| `PrescriptionCancelled` | handled | Cancels open entries, revokes refills, lapses pending refill requests |
| `PatientDischarged` (Inpatient) | handled | Cancels pending ward indents and closes open IP queue entries |
| `PatientsMerged` (Patients) | handled | Moves queue entries, sales, returns, ward indents/issues/returns, refill requests and register links to the surviving patient (printed names/UHIDs on register lines are kept) |
| `ControlledStockMoved` (SupplyChain) | handled | Writes the register line for movements whose reference module does not start with `pharmacy.` (pharmacy writes its own) |
| `DayBookEntryBackdated` (Platform.Contracts) | raised | When a sale is entered from paper for an earlier day (India time), in the sale's transaction. Billing queues that day's Tally day book again if it went already (docs/modules/billing.md). Nothing is raised for a paper of today |
| `MedicationDispensed` (Platform.Contracts) | raised | On OP dispensing and counter sales to a registered patient (walk-in customers have none), and on every IP issue. Feeds medication history and the nursing MAR (handled by Inpatient) |
| `VisitPharmacyResolved` (Platform.Contracts) | raised | By the dispensing or close of a visit's out-patient prescription that leaves none of the visit's prescriptions waiting, in its transaction: `visitId`, `patientId`, `facilityId`, `queueEntryIds`, `byUserId`, `at` (SRS OPW-05) |
| `VisitBillSettled` (Platform.Contracts) | raised | By the dispensing that settles a visit's invoice, or the collection that pays off its balance: `bill: Pharmacy`, the invoice's id, number and net amount, `Paid` or `OnPayerCredit` (SRS OPW-06) |

Contracts used: `IDispensingSafetyCheck` (Platform.Contracts, implemented by Clinical's `DispensingMedicationSafety`): the
allergy and interaction check of an e-prescription for a refill, an e-prescription dispensed more than a day after it was
signed and a counter sale. The pharmacy passes it what it dispensed to the patient in the last 30 days (`MedicineDispensed`,
with the invoice), since Clinical does not read the pharmacy's sales, and, for a prescription dispensed late, asks for the
findings its prescriber overrode at signing to count as acknowledged; `IAntimicrobialStewardship` (Clinical)
before a restricted antibiotic goes out.

Stock ledger references written by this module: `pharmacy.dispense`, `pharmacy.sale`, `pharmacy.return`,
`pharmacy.cancel`, `pharmacy.ip_issue`, `pharmacy.ward_return`. A return not restocked writes a `Return` and a
write-off (`Adjustment` or `ExpiryWriteOff`) under its return's reference.

## Real time

Topic `Topics.Pharmacy(facilityId)` carries ids and status only; clients refetch with their own permissions:
* `pharmacy.queue.changed` `{entryId, status}`
* `pharmacy.ward_indent.changed` `{indentId, status}`
* `pharmacy.refill.changed` `{requestId, status}`

Changes made inside another module's transaction (the event handlers above) go through the outbox (type
`pharmacy.queue.changed`, expires after 10 minutes), so screens never refetch uncommitted data.

## Background job and notifications

`RefillReminderJob` runs only when `PlatformOptions.RunsJobs` is set. It ticks every 30 minutes and runs once a day
after 09:00 IST. Patients whose last dispensed supply of a refillable prescription runs out within 3 days get one
reminder per supply. The supply end is the local dispense date plus the longest course. The reminder goes only
while SMS/WhatsApp consent is active.

| Template key | Channels | Placeholders | Sent when |
|---|---|---|---|
| `pharmacy.refill_reminder` | SMS, WhatsApp | `name`, `medicines`, `reference`, `date`, `hospital` | Supply runs out soon |
| `pharmacy.refill_ready` | SMS, WhatsApp | `name`, `reference`, `date`, `hospital` | Refill request approved |

## Number series (per facility, yearly reset)

| Series key | Format |
|---|---|
| `pharmacy.invoice` | `{FAC}PH{YY}{SEQ:6}` (OP dispensing and counter sales, and the downtime pharmacy sale numbers reserved ahead in blocks; a GST series, at most 16 characters) |
| `pharmacy.tax_invoice` | `{FAC}PT{YY}{SEQ:6}` (from the day the pharmacy sells under its own GSTIN, in place of `pharmacy.invoice` and `pharmacy.ip_issue`: OP dispensing, counter sales, downtime pharmacy sale numbers and issues to wards, in one series; a GST series, at most 16 characters) |
| `pharmacy.return` | `{FAC}SR{YY}{SEQ:6}` (a credit note; a GST series, at most 16 characters) |
| `pharmacy.ward_indent` · `pharmacy.ip_issue` · `pharmacy.ward_return` | `{FAC}WI{YY}{SEQ:6}` · `{FAC}IPI{YY}{SEQ:6}` · `{FAC}WR{YY}{SEQ:6}` |
| `pharmacy.refill` | `{FAC}RF{YY}{SEQ:6}` |
| `pharmacy.camp` · `pharmacy.camp_issue` | `{FAC}MC{YY}{SEQ:4}` (a medical camp) · `{FAC}CI{YY}{SEQ:6}` (medicines sent to it) |

## Settings

`pharmacy.discount.max_percent`: per facility (decimal, default 10). Neither a dispense nor a counter sale can
exceed it.

`downtime.backEntryHours.pharmacySale`: how far back the time on a pharmacy paper sale may be when it is entered, in
hours (default 72, 1 to 336; lengthening it waits for a second administrator). See docs/modules/downtime.md.

## The pharmacy's own GSTIN

`pharmacy.gst.registration` (per facility; `GET`/`PUT /api/v1/pharmacy/gst-registration`, saved only there; the staff
screen is Pharmacy › GST registration, `/pharmacy/gst-registration`): the GSTIN,
legal name, trade name and the date the pharmacy starts supplying under its own registration. Nothing changes until all
of it is set. The GSTIN must be valid, in the hospital's state and not the hospital's own; the start date cannot be in
the past, and once it has come neither it nor the GSTIN can change (the names can).

From that date (the hospital's calendar day of the document):

* OP dispensing and counter sales are stamped with the pharmacy's GSTIN and names (`sales.seller_gstin`), print its
  name and GSTIN at the head, and go in its own GSTR-1 and GSTR-3B (`?registration=Pharmacy` on the billing GST
  returns). Purchases received into a pharmacy store count as the pharmacy's purchases.
* An issue to a ward (`ip_issues.seller_gstin`) is the pharmacy's tax invoice, its GST carved out
  of the MRP; a ward return is its credit note (value only once the s.34 time limit has passed).
* Its invoices, at the counter and to the wards, take a new series of their own, `pharmacy.tax_invoice`, which starts at 1
  (GSTR-1 table 13: "Pharmacy tax invoices"). Its credit notes stay in `pharmacy.return` and `pharmacy.ward_return`. A block
  of downtime sale numbers issued earlier still carries the old series: return it and issue a new one on the first day. A
  paper sale entered under one of its numbers is accepted, and listed apart in table 13.
* The IP bill still collects the medicines. Its lines carry `supplier_gstin`: the hospital charges no GST of its own on
  them, leaves them out of its GST returns, and in Tally credits them to `Pharmacy Account` (owed to the pharmacy, the
  package-covered part debited to `Medicines Used in Packages`) instead of income.
* In Tally the pharmacy's documents go invoice by invoice on their own voucher types and output GST ledgers, issues to
  wards against `Hospital In-patient Account`, and to the pharmacy's own company when `pharmacyGst.company` is set in
  the ledger map (`billing.tally.ledgers`). Names are defaults, all set there.
* E-invoices under the pharmacy's GSTIN are refused until its own e-invoice portal user is set up.
* A hospital debit note cannot raise a line the bill collects for the pharmacy (`billing.debit_on_pharmacy_line`), and any
  such line stays out of the hospital's GST returns.
* Goods out of a pharmacy store to a department or a non-pharmacy store (an indent issue, or a transfer received) are the
  pharmacy's tax invoice to the hospital (`indent_issues.seller_gstin`, `stock_transfers.seller_gstin`), valued at 110% of
  cost with GST on top (CGST Rules, rule 30): in the pharmacy's GSTR-1 as B2B to the hospital's GSTIN, in the hospital's
  inward supplies, and in Tally as a sale in the pharmacy's books (against `Hospital In-patient Account`) and a purchase in
  the hospital's (against `Pharmacy Account`). A transfer back into a pharmacy store is the pharmacy's credit note.
* A supplier payable adjustment raised with `forPharmacy` (`POST /api/v1/purchase/payable-adjustments`) is for what the
  pharmacy owes the supplier: it goes to the pharmacy's Tally company. Pharmacy-store purchases and purchase returns go
  there on their own.

Documents made before the date keep the hospital's GSTIN.

## Seed data (`PharmacySeeder`, order 160, idempotent)

* Service items `PHARM-MED`, `PHARM-CONS`, `PHARM-IMPL` (department PHARM, base price 0, price editable: charged at
  batch MRP).
* The four notification templates above.
* With `SeedDemoData`: two demo queue entries (`DEMO-RX-0001`, `DEMO-RX-0002`).

## Tables (schema `pharmacy`)

`queue_entries` (unique `prescription_id` where `refill_of_entry_id IS NULL`; `safety_override_reason`,
`signed_by_user_id`; `dispensed_on_paper_at` and `paper_sale_number` for a prescription dispensed on paper during a downtime; `remainder`, why what was left was not dispensed; indexed `visit_id`), `queue_lines` (`safety_override` and who acknowledged it, when, with their note), `sales` (unique
`invoice_number`; `entered_from_paper_at` for a sale written on paper during a downtime; `visit_id`, the out-patient visit whose prescription it dispenses), `sale_items`, `sale_payments` (a refund's `refund_of_payment_id`; `approval_code`, `card_last4` and
`terminal_sale_id` of a payment taken on the terminal), `sale_returns` (unique `return_number`), `sale_return_items`,
`ward_indents`, `ward_indent_lines`, `ip_issues`, `ip_issue_lines`, `ward_returns`, `ward_return_lines`,
`controlled_drug_register` (unique `ledger_entry_id`), `refill_requests`, `narcotic_counts`, `narcotic_count_lines`,
`adr_reports` (unique `number`; drugs as jsonb), `medical_camps` (unique `number`), `camp_issues` (unique `number`),
`camp_issue_lines` (in the audit trail with their issue), `camp_visitors` (unique `camp_id` + `serial_number`). Queue entries and sales use `xmin` optimistic concurrency. Foreign keys
go to the Patients `Patient` table and to the SupplyChain store, item and stock-batch tables.

## Open items for maintainers

* **GST series in use.** The invoice and return defaults were `{FAC}PH{YY}{SEQ:7}` and `{FAC}PHR{YY}{SEQ:6}`, 17 characters at a
  6-letter facility code; a series already in use keeps its stored format until an administrator changes it.

* **ServiceCategory**: the IP pharmacy service items are seeded as `ServiceCategory.Consumable`. A
  `ServiceCategory.Pharmacy` value in Billing would give cleaner bill grouping.
* **Refill count at signing**: `PrescriptionSigned`/`PrescriptionLine` carry no refill authorisation today, so refills
  are authorised by the pharmacist on the queue entry. If Clinical adds a refill count to the event, the handler
  can set it when the entry is queued.
* Clinical's `DrugItemId` on prescription lines should reference `supplychain.items` (the drug master used here).
