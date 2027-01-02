# Pharmacy and front-office reports

Nana Hospitals asked on 5 December 2026 that "all reports should be available in the system to be downloaded by
pharmacist and front office and admin". Fifty-one reports were named: 20 purchase, sales, margin and tax reports (part 1)
and 14 MIS, 4 indent and 13 stock reports (part 2); all of them are built and are on this page. Requirements: RPT-01 to
RPT-60 in [SRS.md](../requirements/SRS.md) (2.3.F), traced in [TRACEABILITY.md](../requirements/TRACEABILITY.md).

The reports are ordinary reports of the Analytics module ([analytics.md](analytics.md)): the same run screen, the same
period and facility choices, the same Excel, CSV and PDF downloads, the same totals row. This page says which report
answers which request, what each takes and shows, and where its figures come from.

## Who may open them

| Permission | Holders | Opens |
|---|---|---|
| `analytics.pharmacy.read` | Pharmacist, FrontOffice, HospitalAdmin | Every report below that does not list patients: the 20 of part 1 and the 31 of part 2 |
| `analytics.mis.read` | MisAnalyst, HospitalAdmin, Accountant | The MIS, indent and stock reports of part 2 |
| `analytics.pharmacy.patients.read` | Pharmacist, FrontOffice, HospitalAdmin | The three patient-level reports: Pharmacy sales report, Schedule H register and patient-wise sales |
| `analytics.finance.read` | Accountant (and others who already had it) | The purchase, sales, margin and tax reports, not the patient-level ones; of part 2 the money reports: the MIS reports (not the audit report) and the stock reports, but not the indent and transfer reports |

The patient-level reports follow the framework's rule for reports that list patients: a restricted or VIP patient is
named by initials and the address is withheld, opening or downloading one is audited for the report
(`analytics.report.viewed`) and for each patient it lists (`patient.accessed`), and it cannot be scheduled by e-mail.
Everyone else (doctor, nurse, cashier and the rest) is refused; `PharmacyTradeReportsTests` proves it for the three
roles that may and for the roles that may not.

The staff app lists them under Reports for those roles, by category: Purchase, Sales, Margin, Tax, Mis, Indent and Stock.
No permission was added for part 2: the same permissions open them, and none of the 31 lists a patient, so none needs the
patient-level permission or the access audit.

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
| Purchase report | `purchase-register` | Period, Facility, Store, Supplier | GRN no., received on, supplier invoice no. and date, supplier and GSTIN, store, gross, discount, taxable, CGST, SGST, IGST (with the GST charged on transportation), transportation, round off, invoice total | Posted goods receipts by the day received |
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
| PHARMACY SALES REPORT (asked for on 30 December 2026, in the form the hospital keeps on paper) | `pharmacy-sales-report` (patient-level) | Period, Facility, Store | S.No., bill no., bill date, doctor, patient, drug, quantity, batch, expiry, manufacturer, schedule (G, H, H1, X); the downloads carry a line for the pharmacist's signature | Invoice lines after returns, newest bill first; cancelled bills, lines returned in full and ward issues left out |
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

## Part 2: the 31 MIS, indent and stock reports

Part 2 takes RPT-30 to RPT-60 and the categories Mis, Indent and Stock. They use the same permissions, the same inputs
and the same report framework (run screen, Excel, CSV and PDF downloads, totals row) as part 1. Quantities are in the
item's base unit (tablets, ml, vials), money is rounded to the paisa and a totals row sums what is printed. Cancelled
sales invoices are left out of every sales figure, and the purchase figures read posted goods receipts and debit notes only.

Three words need a meaning in HC360:

- **Branch is a store.** HC360 has no transfers between hospitals: a hospital's branches are its stores (the central
  store, a pharmacy, a ward sub-store). The "branch" reports (inter-branch transfer summary, branch requisition status,
  branch dispatch status) therefore read the indents between stores and the stock transfers between stores. An indent's
  `From` store is the one that issues, its `To` store the sub-store that asked.
- **Location is a store's free text.** Each store has a Location written as text ("Ground floor, Block A"). There is no
  rack, shelf or bin on a batch, so the location-wise report goes no further than the store; stores with no location
  typed are listed together as "Location not recorded".
- **Distributor is a supplier.** The distributor-wise reports group by the supplier of the goods receipt a batch came in
  on, or, for low and excess stock, by the supplier an item was last bought from (the latest posted goods receipt that
  carried it, all time).

### MIS (RPT-30 to RPT-43)

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Sales report by product consolidated (RPT-30) | `sales-by-product-consolidated` | Period, Facility, Store, Item, Manufacturer | Item, manufacturer, quantity sold, returned, net quantity, taxable value, GST, net value | The lines of Sales report Product wise detailed, added up by product (all batches together) |
| Top N report by product (RPT-31) | `top-products-by-quantity` | Period, Facility, Store, Manufacturer, Number of products (N, 20) | Rank, item, manufacturer, net quantity, net value, share of all sales % | Net quantity sold less returned by product, most first; ties broken by value |
| Top N report by amount (RPT-32) | `top-products-by-amount` | The same | The same | Net value by product, biggest first; ties broken by quantity |
| Batch Wise Product Sold vs Current Stock (RPT-33) | `batch-sold-vs-stock` | Period, Facility, Store, Item, Manufacturer | Item, manufacturer, batch, expiry, quantity sold, returned, net, on hand now, days of stock at this rate | Invoice lines by batch against the batches on hand now |
| Product Sold vs Current Stock (RPT-34) | `product-sold-vs-stock` | The same | The same without batch and expiry | The same by product |
| Supplier Wise Medicine Purchase Report (RPT-35) | `supplier-wise-purchase` | Period, Facility, Store, Supplier, Item, Manufacturer | Supplier, item, manufacturer, quantity, free quantity, average rate, taxable value, GST, value incl. GST, invoices | Goods receipt lines of posted receipts by supplier and item; the totals are the Consolidated Purchase List's |
| Medicine Wise Supplier Purchase Report (RPT-36) | `medicine-wise-supplier-purchase` | The same | Item, manufacturer, supplier, invoices, quantity, free quantity, lowest, highest and average rate, above the cheapest %, taxable value, value, last bought | The same lines by item and then supplier, to compare what each supplier charged |
| Purchase Analysis report (RPT-37) | `purchase-analysis` | Period (this financial year), Facility, Store, Supplier, Show by (supplier and month, month) | Supplier or month, invoices, taxable value, GST, purchases, returns, net purchases, change on the month before % | Supplier invoices less debit notes by supplier and month |
| Product Inward Analysis report (RPT-38) | `product-inward-analysis` | Period, Facility, Store, Item, Manufacturer | Item, manufacturer, purchases (incl. free), transfers in, returns to stock, positive adjustments, opening stock, total in, value at cost | The stock ledger's receipts, transfers in, returns to stock, adjustments up and opening stock |
| Sales and Sales return HSN report (RPT-39) | `sales-return-hsn` | Period, Facility, Store | HSN code, unit (UQC), GST rate %, sales quantity, taxable and GST, returns quantity, taxable and GST, net quantity, net taxable, net GST, net value | Invoice lines and sale returns by HSN code, unit and rate |
| Sales HSN Wise Tax Report with UQC (RPT-40) | `sales-hsn-tax` | Period, Facility, Store | The HSN view of the Sales Tax report: HSN code, unit (UQC), rate, quantity, taxable value, CGST, SGST, IGST, tax, value | The Sales Tax register by HSN code (one query, so the two cannot differ) |
| Manufacturer Wise Report (RPT-41) | `manufacturer-wise` | Period, Facility, Store, Manufacturer | Manufacturer, products, purchases (taxable and incl. GST), sales (taxable), net sales value, stock at cost, stock at MRP | Purchases, sales and the stock on hand by the manufacturer on the item master (free text, matched as typed) |
| Free-Qty-Details-Report (RPT-42) | `free-quantity-details` | Period, Facility, Store, Supplier, Item, Manufacturer | Supplier, supplier invoice no. and date, GRN no., received on, item, quantity paid for, free quantity, free in base units, value at purchase rate | Receipt lines that carried free quantity |
| Audit-Report (RPT-43) | `pharmacy-audit-report` | Period (last 7 days), Facility, Store | When, event, document, store, done by, reason or note, amount | Who did what to the pharmacy's, purchase's and stores' documents (below) |

The audit report is built from the documents' own records and never reads the audit trail. Its events are: sales invoices
cancelled, sales returns, stock adjustments and write-offs (raised and approved or refused), goods receipts posted and
cancelled, debit notes posted and cancelled, supplier payments recorded and cancelled, and item price changes (the
maker-checker requests for an item's GST rate or ceiling price: asked, then approved or refused). An invoice is listed by
its number and value only: no patient, no UHID, no patient column of any document. So it holds no patient data, and it
shows no more than the audit log shows to those who hold `admin.audit.read`. Who cancelled a document is the member of
staff who last changed it, which for a cancelled document is the one who approved the cancellation.

### Indent (RPT-44 to RPT-47)

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Indent report (RPT-44) | `indent-report` | Period, Facility, Store | Indent no., raised on, issuing store, requesting store, priority, status, lines, quantity asked, approved, issued and pending, open for (days) | Indents raised in the period; the store is the one asking or the one issuing |
| Inter-Branch Transfer Summary Report (RPT-45) | `inter-branch-transfer-summary` | Period, Facility, Store | From store, to store, transfers, cancelled, quantity sent, received, short on receipt, in transit | Stock transfers dispatched in the period by sending and receiving store; no amounts, as no transfer shows any |
| Branch Requisition Status Report (RPT-46) | `branch-requisition-status` | Period, Facility, Store, Show by (store, indent) | Store, indents, waiting, partly issued, issued, rejected, cancelled, short-closed, oldest open (days); or each indent with its state, age and quantities | Indents by the store that asked, by the state they are in now |
| Branch Dispatch Status Report (RPT-47) | `branch-dispatch-status` | Period, Facility, Store | Dispatched by, kind, document, to store, dispatched, lines, quantity, status, received, in transit for (days) | Indent issues and stock transfers dispatched from each store, and whether each was received; no amounts |

An indent raised and partly issued shows in the Indent report with its pending quantity and in the requisition status as
partly issued; a transfer still on the road is in transit in the dispatch status and the transfer summary, and one counted
in is received.

### Stock (RPT-48 to RPT-60)

| Hospital's name | Report id | Inputs | Columns | Data |
|---|---|---|---|---|
| Closing Stock (RPT-48) | `closing-stock` | As at (the last day of the period), Facility, Store, Item | Store, item, batch, expiry, quantity, purchase rate, MRP, value at cost, value at MRP | Today: the batches on hand. An earlier day: the stock ledger replayed to the end of that day (every movement of each batch added up), valued at the batch's rate and MRP now |
| Stock update History (RPT-49) | `stock-update-history` | Period, Facility, Store, Item | When, store, item, batch, change, reason, quantity change, value at cost, document, raised by, posted by, remarks | Stock adjustments (with their reasons), count variances, expiry write-offs and opening stock from the ledger and the adjustments behind it |
| Stock Valuation report (RPT-50) | `stock-valuation` | Facility, Store, Item, Show by (item, store, item category) | Item, store or category, batches, quantity, value at cost, value at MRP, margin locked in, margin % | Stock on hand now: quantity x purchase rate, and x MRP; margin = MRP less its GST, less cost |
| Location wise stock report (RPT-51) | `location-wise-stock` | Facility, Store | Location, store, store type, items, batches, value at cost, value at MRP | Stock on hand by the store's free-text location |
| Warehouse wise stock report (RPT-52) | `warehouse-wise-stock` | Facility, Store | Store, store type, location, items, batches, value at cost, value at MRP, share of stock % | Stock on hand by store |
| Stock Transaction (RPT-53) | `stock-transaction` | Period, Facility, Store, Item | When, store, item, batch, movement, document, other store, in, out, balance, unit cost, value, by, remarks | The stock ledger of the period, one row per movement; with an item chosen the quantity totals are its in and out |
| Product Analysis (RPT-54) | `product-analysis` | Period, Facility, Store, Item | Item, manufacturer, opening, purchases, transfers in, returned to stock, adjusted up, opening stock loaded, sold, issued and consumed, transfers out, returned to suppliers, adjusted down, expiry written off, closing, sales (excl. GST), cost of sales, margin | Opening + everything that came in - everything that went out = closing, from the ledger; sales, cost and margin as in the Sales margin report |
| Overall Medicine Inventory Surplus (RPT-55) | `inventory-surplus` | Facility, Store | Store, item, on hand, maximum level, excess, value of excess, value on hand | Items holding more than their maximum level, per store |
| Overall Medicine Inventory Deficit (RPT-56) | `inventory-deficit` | Facility, Store | Store, item, on hand, minimum level, reorder level, shortfall, on order, to order, to order in purchase units | Items under their minimum or at or below their reorder level, per store; to order is the reorder list's quantity |
| Expiry Report- Distributorwise (RPT-57) | `expiry-distributor-wise` | Facility, Store, Supplier, Expiring within (days, 90) | Supplier, store, item, batch, expiry, days left, quantity, value at cost, value at MRP, status | The batches of Near-expiry and expired stock, each under the supplier of its goods receipt |
| Non moving Medicines (RPT-58) | `non-moving-medicines` | Facility, Store, No movement for (days, 90) | Store, item, quantity, value at cost, oldest batch received, last issued, days without movement | The same list as Dead and non-moving stock, under the hospital's name for it |
| Low Stock Supplier Wise (RPT-59) | `low-stock-supplier-wise` | Facility, Store, Supplier | Supplier, store, item, last bought, on hand, reorder level, shortfall, to order, to order in purchase units | The deficit list, by the supplier each item was last bought from |
| Excess Stock Supplier Wise (RPT-60) | `excess-stock-supplier-wise` | Facility, Store, Supplier | Supplier, store, item, last bought, on hand, maximum level, excess, value of excess | The surplus list, by the supplier each item was last bought from |

The stock levels the surplus, deficit, low and excess reports read are the store's own where it has set them for an item
(the store's levels), else the item master's reorder level, minimum and maximum, as the reorder list does
(`ReorderCalculator`). An item is looked at in a store that holds, or has held, stock of it, or has levels of its own for
it: a store that never carried an item is not short of it. A past day's closing stock is valued at the rate and MRP the
batch holds now, since HC360 keeps no history of a batch's rate.

### Reports that already existed

Two of the hospital's names are reports HC360 already had, offered under the hospital's name too: Expiry Report-
Distributorwise reads the same batches as Near-expiry and expired stock (`near-expiry-stock`), grouped by supplier, and Non
moving Medicines is Dead and non-moving stock (`dead-stock`) under another title and category, so that the stock reports
and the existing ones cannot disagree.

### Not built

Nothing in the list is left out. Two requests are met in part, because HC360 does not hold the data: the Location wise
stock report stops at the store (no rack or shelf exists on a batch), and Stock update History lists changes to stock but
not changes to a batch's purchase rate or MRP (HC360 keeps no history of them; changes to an item's GST rate or ceiling
price are in the Audit report as approved requests).

## How it is proved

`PharmacyTradeReportsTests` (integration, against transactions it enters in a store, supplier and item of its own):
purchases less returns are the supplier ledger's purchase movement and a payment settles its invoices; sales less returns
are what was collected and what is still due; the GST by invoice, rate and HSN adds up to the same totals as the
invoice lines, and the GST report agrees; margin is net sales less cost and does not move when the batch rate changes;
the Schedule H register carries the Rule 65 record, its CSV and the patient-wise report name the patient, and the access
is audited for the patient; the pharmacist, front office and administrator open all twenty reports and no one else does (part 1).
`PharmacyStockReportsTests` does the same for part 2, against stores, items and suppliers of its own: the closing stock
today is the batches on hand and for a day gone by is the ledger replayed (the receipts are backdated to prove it); the
valuation is quantity x rate and x MRP; a product's opening plus what came in less what went out is its closing, over a
period and over a single day, and agrees with the stock transactions; the inward analysis is received (free included) plus
transfers in plus returns; sold against stock agrees with the sales report and the batches, and the top N lists with the
sales report; the HSN reports net to the Sales Tax register by HSN; supplier-wise and medicine-wise purchases and the free
quantity agree with the Consolidated Purchase List and the receipts; a short-dated batch is listed under its supplier;
surplus, deficit, low and excess follow the levels set, and an item with stock and no movement is non-moving; an indent
raised and partly issued shows in the indent and requisition reports, and a transfer on the road and one received show in
the dispatch and transfer summary; the audit report shows a cancelled invoice with who and why and no patient name; and
the pharmacist, front office and administrator open all 31, the MIS analyst too, and a doctor, a nurse and a cashier none.
`ReportCatalogTests` and `ReportQueryTranslationTests` check each report's definition, filters and SQL without a database.
