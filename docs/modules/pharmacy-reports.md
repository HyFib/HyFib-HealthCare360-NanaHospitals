# Pharmacy and front-office reports

Nana Hospitals asked on 5 December 2026 that "all reports should be available in the system to be downloaded by
pharmacist and front office and admin". Fifty-one reports were named: 20 purchase, sales, margin and tax reports (built,
this page), and 14 MIS, 4 indent and 13 stock reports (part 2, below). Requirements: RPT-01 to RPT-29 in
[SRS.md](../requirements/SRS.md) (2.3.F), traced in [TRACEABILITY.md](../requirements/TRACEABILITY.md).

The reports are ordinary reports of the Analytics module ([analytics.md](analytics.md)): the same run screen, the same
period and facility choices, the same Excel, CSV and PDF downloads, the same totals row. This page says which report
answers which request, what each takes and shows, and where its figures come from.

## Who may open them

| Permission | Holders | Opens |
|---|---|---|
| `analytics.pharmacy.read` | Pharmacist, FrontOffice, HospitalAdmin | Every report below that does not list patients |
| `analytics.pharmacy.patients.read` | Pharmacist, FrontOffice, HospitalAdmin | The two patient-level reports: Schedule H register and patient-wise sales |
| `analytics.finance.read` | Accountant (and others who already had it) | The purchase, sales, margin and tax reports, not the patient-level ones |

The patient-level reports follow the framework's rule for reports that list patients: a restricted or VIP patient is
named by initials and the address is withheld, opening or downloading one is audited for the report
(`analytics.report.viewed`) and for each patient it lists (`patient.accessed`), and it cannot be scheduled by e-mail.
Everyone else (doctor, nurse, cashier and the rest) is refused; `PharmacyTradeReportsTests` proves it for the three
roles that may and for the roles that may not.

The staff app lists them under Reports for those roles, by category: Purchase, Sales, Margin and Tax (Mis, Indent and
Stock are reserved for part 2).

## Inputs the pharmacy reports added

| Input | Choice | Source |
|---|---|---|
| Supplier | `vendorId` | Vendors of the facility, searched by name or code |
| Item | `itemId` | The item master, searched by name, generic name or code |
| Manufacturer | `manufacturer` | The distinct manufacturer names on the item master (free text, so matched as typed) |

Every report also takes the period (a preset or a custom range), the facility (empty: the one the user is signed in
to) and, where it reads stock or sales, the store.

## The 20 reports

All the money figures are rounded to the paisa, and a totals row sums what is printed. GST is CGST + SGST + IGST.
Cancelled sales invoices are left out of every sales report, and the purchase reports read posted goods receipts only; the
Receipt report lists receipts of every status.

### Purchase

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Purchase report | `purchase-register` | Period, Facility, Store, Supplier | GRN no., received on, supplier invoice no. and date, supplier and GSTIN, store, gross, discount, taxable, CGST, SGST, IGST, round off, invoice total | Posted goods receipts by the day received |
| Purchase return report | `purchase-return-register` | Period, Facility, Store, Supplier | Debit note no., date, supplier and GSTIN, store, against supplier invoice, reason, taxable, CGST, SGST, IGST, note total | Posted debit notes |
| Consolidated Purchase List | `consolidated-purchase-list` | Period, Facility, Store, Supplier, Item, Manufacturer | Item, manufacturer, HSN, quantity, free quantity, average rate, taxable, GST, value, invoices | Goods receipt lines grouped by item |
| Supplier Payment Report | `supplier-payments` | Period, Facility, Supplier | Payment no., paid on, supplier, mode, cheque or reference, invoices settled, amount, set against invoices, advance, status | Supplier payments and their allocations (RPT-24) |
| Supplier Ledger Report | `supplier-ledger` | Period, Facility, Supplier | Supplier, date, entry, document, reference, debit (paid or returned), credit (bought), balance owed | Opening balance, purchase invoices, debit notes, payable adjustments and payments, one running balance per supplier |
| Receipt Report | `goods-receipt-register` | Period, Facility, Store, Supplier | GRN no., received on, store, supplier, purchase order, supplier invoice no., lines, quantity received, of which free, taxable, invoice total, status | Goods receipts, every status |
| Detailed Purchase Report | `detailed-purchase` | Period, Facility, Store, Supplier, Item, Manufacturer | Invoice no. and date, GRN, supplier, item, manufacturer, HSN, batch, expiry, quantity, free quantity, rate, MRP, discount, taxable, CGST, SGST, IGST, line total | Goods receipt lines |

### Sales

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Sales report | `sales-register` | Period, Facility, Store | Invoice no., date, store, sale type, buyer GSTIN, gross, discount, taxable, CGST, SGST, IGST, round off, net, returned, collected, due | Pharmacy invoices (counter, prescription and B2B), cancelled ones left out |
| Sales return report | `sales-return-register` | Period, Facility, Store | Return no., date, against invoice, store, reason, taxable, CGST, SGST, IGST, round off, refund value, set against due, paid back, paid back by | Pharmacy sale returns |
| Sales Collection report | `sales-collection` | Period, Facility, Store, Show by (day, cashier) | Date or cashier, cash, card, UPI, received, refunded, net collected, credit given | Payments and refunds of pharmacy invoices |
| Sales report Product wise detailed | `sales-by-product` | Period, Facility, Store, Item, Manufacturer | Item, manufacturer, batch, expiry, quantity sold, returned, net quantity, discount, taxable, CGST, SGST, IGST, net value | Invoice lines grouped by item and batch |
| Schedule-H register | `schedule-h-register` (patient-level) | Period, Facility, Store | Date and time, invoice or issue no., source, UHID, patient name and address, prescriber, registration no. and address, prescription no. and date, drug, batch, expiry, quantity | Schedule H lines of the invoices and the ward issues, as the Pharmacy screen and CSV (below) |
| Sales - Sales Return Patient Wise Report | `sales-patient-wise` (patient-level) | Period, Facility, Store | UHID, patient, invoices, sales, returns, returned, net | Invoices and returns by registered patient; counter customers are one row |
| Detailed Sales Report | `detailed-sales` | Period, Facility, Store, Item, Manufacturer | Invoice no., date, store, item, manufacturer, HSN, batch, expiry, quantity, MRP, discount, taxable, CGST, SGST, IGST, net value, returned quantity and value | Invoice lines |

### Margin

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Sales Margin Day wise | `pharmacy-sales-margin` (existing report, extended) | Period, Facility, Show by (day, medicine, store), Store | Date, invoices, quantity sold, net sales, sales excl. GST, cost, gross margin, margin % | Invoices less returns; cost is the unit cost fixed on the invoice line |
| Sales Margin Product wise detailed | `sales-margin-by-product` | Period, Facility, Store, Item, Manufacturer | Item, manufacturer, batch, expiry, quantity kept, sales excl. GST, cost, gross margin, margin % | Invoice lines less returns, by item and batch |
| Purchase Margin by Invoice | `purchase-margin-by-invoice` | Period, Facility, Store, Supplier | Supplier invoice no., received on, GRN, supplier, purchase value, MRP value, expected margin, margin % | Goods receipt lines: what the goods cost against their printed MRP with the GST taken out |

Margin is net sales less what the goods cost, over the same lines: sales excl. GST = taxable value of the quantity kept;
cost = quantity kept times the unit cost saved on the invoice line when it was sold (excl. GST). A line sold before the
cost was saved uses the batch's purchase rate. Changing a batch's rate afterwards does not move the margin of what was
already sold.

### Tax

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Sales Tax report | `sales-tax` | Period, Facility, Store, Show by (invoice, GST rate, HSN code) | Document, date, kind, GSTIN, HSN, UQC, rate, quantity, taxable, CGST, SGST, IGST, tax, value | Outward supplies: invoices less credit notes of returns |
| Purchase Tax report | `purchase-tax` | Period, Facility, Store, Supplier, Show by (invoice, GST rate, HSN code) | The same columns | Inward supplies: supplier invoices less debit notes (the input tax credit) |
| GST report | `gst-report` | Period, Facility, Store, Show by (GST rate, HSN code and unit) | Rate or HSN, UQC, rate, sales taxable and GST, purchase taxable and GST, net GST | Output tax against input tax; positive is payable, negative is credit to carry forward |

The three views of a tax register (by invoice, by rate, by HSN) add up to the same taxable value and tax, and the HSN
view reports each item in its GST unit quantity code (a tablet is `TBS`, a millilitre `MLT`, anything else `NOS`) from
`Item.Uqc`, which the item's base unit fills in until someone sets it (RPT-22).

## Schedule H and Rule 65

Rule 65 of the Drugs and Cosmetics Rules 1945 asks the pharmacy to keep, for each supply of a Schedule H or H1 medicine:
the date, the patient's name and address, the prescriber's name, registration number and address, the drug, the batch
and the quantity. The register on the Pharmacy screen, its CSV download and the report share one query
(`ScheduleHRegisterQuery`), so they cannot disagree. Quantity is what was kept after returns. For a sale entered with an
outside prescription the prescriber's name, registration number, prescription number and date are the ones typed at the
counter. The prescriber's address is the facility's: the pharmacy's own doctors practise there; an outside prescriber's
address is not asked at the counter. A counter customer who is not a registered patient has no address on file.

## Supplier payments, opening balances and the ledger

Recording a payment lives with the vendors in SupplyChain ([supplychain.md](supplychain.md)): a payment has a date, a
mode, a reference and an amount, and is set against the supplier's purchase invoices (the rest stays as an advance). A
supplier's opening balance is what was owed when the books began in HC360. The ledger report reads the opening balance,
the purchase invoices, the debit notes and the payments, in date order, and keeps one running balance per supplier
(`SupplierLedger.Build`). The permission `purchase.payments.manage` (Accountant, PurchaseOfficer, HospitalAdmin) records
and cancels payments; opening balances are saved over the API (`PUT /api/v1/purchase/opening-balances/{vendorId}`), and
there is no screen for them yet.

## Part 2: MIS, indent and stock reports (not built here)

Part 2 takes RPT-30 onwards and the categories Mis, Indent and Stock, which are already in the catalogue and empty. It
uses the same permission (`analytics.pharmacy.read`), the same inputs and the same report framework.

| Group | Reports requested | Built |
|---|---|---|
| MIS | 14 | Part 2 |
| Indent | 4 | Part 2 |
| Stock | 13 | Part 2 |

The existing Pharmacy reports (near-expiry and expired stock, dead stock, purchase against consumption) are in
[analytics.md](analytics.md); part 2 maps the hospital's stock names to them where they already answer the request.

## How it is proved

`PharmacyTradeReportsTests` (integration, against transactions it enters in a store, supplier and item of its own):
purchases less returns are the supplier ledger's purchase movement and a payment settles its invoices; sales less returns
are what was collected and what is still due; the GST by invoice, rate and HSN adds up to the same totals as the
invoice lines, and the GST report agrees; margin is net sales less cost and does not move when the batch rate changes;
the Schedule H register carries the Rule 65 record, its CSV and the patient-wise report name the patient, and the access
is audited for the patient; the pharmacist, front office and administrator open all twenty reports and no one else does.
`ReportCatalogTests` and `ReportQueryTranslationTests` check each report's definition, filters and SQL without a database.
