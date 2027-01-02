# SupplyChain module (`supplychain`) — inventory, purchase and assets

Item master, stores and vendors; batch-wise stock with an exact running-balance ledger; purchase (requisition →
order → goods receipt); indents, inter-store transfers, adjustments and physical counts; inventory reports
(near-expiry, expired, reorder, valuation, ABC/VED/FSN); and biomedical asset management (register, AMC/CMC
contracts, preventive maintenance, breakdown tickets, calibration, depreciation, condemnation and disposal).
SRS **INV-01..08**, **AST-01..06**.

Project: `src/server/Modules/HyFib.HealthCare360.Modules.SupplyChain`. Schema `supplychain`.
Tests: `tests/Modules/HyFib.HealthCare360.Modules.SupplyChain.Tests` (144 unit and EF-model tests, no database needed),
and the end-to-end `PharmacyStockReportTests` in `tests/HyFib.HealthCare360.IntegrationTests` (PH-04: a pharmacy
store's stock, reorder, near-expiry and expired reports on goods received with chosen batches and expiry dates).

India conventions: amounts in INR. Purchase GST is exclusive and split CGST + SGST within a state, or IGST when
the vendor's GSTIN state differs from the facility's. MRP is GST-inclusive. HSN codes are 6-digit headings. Dates
are local (IST) calendar dates through `HospitalClock` / `TimeProvider`.

## Permissions

| Permission | Purpose | Default roles |
|---|---|---|
| `inventory.items.manage` | Item master, categories, stores; block/unblock batches | StoreKeeper, HospitalAdmin, PurchaseOfficer |
| `inventory.stock.read` | Stock, batches, stock ledger, inventory reports | StoreKeeper, HospitalAdmin, PurchaseOfficer, Pharmacist |
| `inventory.indents.raise` | Raise (and cancel own) indents | StoreKeeper, HospitalAdmin, Nurse, Pharmacist |
| `inventory.indents.approve` | Approve (reserve) and reject indents someone else raised | StoreKeeper, HospitalAdmin |
| `inventory.indents.issue` | Issue approved indents and close part-issued ones; cancel | StoreKeeper, HospitalAdmin |
| `inventory.transfers` | Dispatch, receive and cancel transfers | StoreKeeper, HospitalAdmin, Pharmacist |
| `inventory.adjustments.approve` | Approve/reject adjustments and write-offs (never your own, nor a count's variances you entered counts for), and a transfer received short (neither the receiver nor the dispatcher) | HospitalAdmin |
| `inventory.recall.release` | Approve a batch held on a recall, or a batch held after a cold-chain excursion, released for use (not one's own request) | Pharmacist, HospitalAdmin |
| `inventory.counts` | Physical stock counts; raise adjustments | StoreKeeper, HospitalAdmin |
| `purchase.manage` | Vendors, requisitions, purchase orders | StoreKeeper, HospitalAdmin, PurchaseOfficer |
| `purchase.approve` | Approve/reject requisitions and orders; post a supplier payable adjustment someone else raised | HospitalAdmin |
| `purchase.grn.receive` | Goods receipt against vendor invoices; send a receipt for approval | StoreKeeper, HospitalAdmin |
| `purchase.entry` | Make purchase entries for the pharmacy: convert a purchase order, or enter a supplier's bill directly, and send it for approval; read the orders, items, stores and vendors that needs. Not returns to suppliers, requisitions or raising orders | Pharmacist |
| `purchase.payments.manage` | Record and cancel payments to suppliers against purchase invoices; set a supplier's opening balance (RPT-06) | Accountant, PurchaseOfficer, HospitalAdmin |
| `purchase.grn.approve` | Check a goods receipt against the supplier's invoice and post it into stock (never one's own); post a purchase return (debit note) someone else raised | HospitalAdmin, PurchaseOfficer |
| `inventory.cold_chain.record` | Record refrigerator and freezer temperatures (the twice-daily register) and the action taken on an excursion | StoreKeeper, HospitalAdmin, Pharmacist, Nurse |
| `inventory.cold_chain.manage` | Set up refrigerators and freezers, their allowed range and their data loggers' keys; decide the batches an excursion held: ask for one to be released as usable (a second person approves) or discard it | StoreKeeper, HospitalAdmin, Pharmacist |
| `masters.prices.approve` (Platform's) | Approve an item's NPPA ceiling price raised or removed, or its GST rate changed, asked for by someone else | Accountant, HospitalAdmin |
| `assets.read` | Asset register; report equipment breakdowns | BiomedicalEngineer, HospitalAdmin, StoreKeeper, PurchaseOfficer, Nurse |
| `assets.manage` | Register assets and contracts; decide condemnation; dispose | BiomedicalEngineer, HospitalAdmin |
| `assets.maintenance` | PM plans/visits, tickets, calibration; daily reminder | BiomedicalEngineer, HospitalAdmin |

Reader sets used below:
* **Catalog readers**: any of `inventory.items.manage`, `inventory.stock.read`, `inventory.indents.raise`,
  `inventory.indents.approve`, `inventory.indents.issue`, `inventory.transfers`, `inventory.counts`, `purchase.manage`, `purchase.grn.receive`, `purchase.entry`.
* **Batch readers**: any of `inventory.stock.read`, `inventory.indents.issue`, `inventory.transfers`,
  `inventory.counts`, `purchase.grn.receive`, `inventory.adjustments.approve`.
* **Vendor readers**: any of `purchase.manage`, `purchase.approve`, `purchase.grn.receive`, `purchase.grn.approve`,
  `assets.manage`, `assets.maintenance`, `purchase.payments.manage`, `purchase.entry`.
* **Receipt makers**: any of `purchase.grn.receive`, `purchase.entry`.
* **Asset readers**: any of `assets.read`, `assets.manage`, `assets.maintenance`.
* **Cold-chain readers**: any of `inventory.cold_chain.record`, `inventory.cold_chain.manage`, `inventory.stock.read`.

## Endpoints

`page` is the platform paging query (`PageQuery`). Masters take a `version` for optimistic concurrency on update.
Failures return problem details that carry the error `code`: 400 validation, 404, 409 conflict (a stale
`version`, `stock.concurrent_update`), 422 business rule.

### Item master, categories and stores — `/api/v1/inventory` (tag Inventory)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/categories?activeOnly` | Catalog readers | → `ItemCategoryDto[]` |
| POST · PUT | `/categories` · `/categories/{id}` | `inventory.items.manage` | `SaveItemCategoryRequest` (code, name, defaultType, description, isActive, version) → 201 `{id}` · 204 |
| GET | `/items?page&type&categoryId&schedule&controlledOnly&includeInactive` | Catalog readers | → paged `ItemListItem` (trigram name search; sort code/name/genericName/type/gstRate) |
| GET | `/items/lookup?search&storeId&type&take` | Catalog readers | → `ItemLookup[]` (≤ 50, with available stock, MRP and nearest expiry in `storeId`) |
| GET | `/items/by-code/{code}` · `/items/{id}` | Catalog readers | → `ItemDetail` |
| POST · PUT | `/items` · `/items/{id}` | `inventory.items.manage` | `SaveItemRequest` (code, name, genericName, brandName, type, categoryId, strength, dosageForm, packSize, baseUnit, purchaseUnit, purchaseUnitFactor, hsnCode, gstRate ∈ {0, 0.25, 3, 5, 12, 18, 28, 40}, schedule None/Otc/G/H/H1/X, isControlled, isHighAlert, isColdChain, vedClass, reorder/min/max levels, manufacturer (or importer), barcode, isActive, version, specification, ceilingPrice, ceilingNotification, classChangeReason, priceChangeReason) → 201 `{id}` · 204 · 202 `ApprovalRequestDto` (a looser class or pricing waits, below). `specification` says what a device is, as its bill prints it (for a stent, bare-metal or drug-eluting first, then material and size). `ceilingPrice` is the NPPA ceiling price of a base unit, GST included, on a scheduled medicine (DPCO 2013) or a price-controlled implant (a coronary stent, a knee implant); nothing else carries one, and it is more than 0 (`ceilingPrice`, 400). `ceilingNotification` is the NPPA notification that fixed it (S.O. number and date). An implant is charged no more than its ceiling, whatever an older pack's MRP: the OT and the IP pharmacy price within it, and Billing refuses more. A medicine is not received or sold above it (*Price ceilings*, below). NPPA revises it, so the store updates it. A narcotic or psychotropic (`isControlled`, or Schedule X: `Item.IsNarcoticOrPsychotropic`) is not saved without its `genericName`, which the NDPS register and accounts name it by (400 `genericName`), and a controlled one not without a prescription schedule, H, H1 or X, which the register files it under (400 `schedule`); the item form says so before it saves |
| GET | `/stores?type&includeInactive` | Catalog readers or `inventory.adjustments.approve` | → `StoreDto[]` (central, pharmacy, ward, OT, lab, canteen, CSSD) |
| GET | `/stores/{id}` | Catalog readers | → `StoreDto` |
| POST · PUT | `/stores` · `/stores/{id}` | `inventory.items.manage` | `SaveStoreRequest` (code, name, type, departmentId, inChargeUserId, location, isActive, version) → 201 `{id}` · 204 |

### Stock — `/api/v1/inventory/stock`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?storeId&page&type&belowReorder` | `inventory.stock.read` | → paged `StockSummaryRow` (on hand, reserved, available, expired, nearest expiry, value at cost, below-reorder flag, blocked quantity, on order). Available is usable stock: not reserved, not expired, not in a blocked batch. The flag is the reorder report's rule (`ReorderCalculator.IsDue`): active, with a level, and usable stock plus what is still due on the store's approved, sent or part-received purchase orders at or under the level. Filtered with `belowReorder=true`, an item with no stock left in the store is listed too, as the report lists it |
| GET | `/batches?storeId&itemId&includeEmpty` | Batch readers | → `BatchStock[]` in FEFO order. `blockReason` names every hold on a batch (its own, and a cold-chain excursion's); `coldChainHold` is the cold-chain one alone; `vendorId` and `supplier` tell apart the rows of a lot bought from two suppliers |
| GET | `/ledger?page&storeId&itemId&from&to&movement` | `inventory.stock.read` | → paged `LedgerRow` (stock card with the running balance; IST dates) |
| GET | `/ledger/totals?storeId&itemId&from&to&movement&search` | `inventory.stock.read` | → `LedgerTotals` over every movement the same filters match: movements, items, quantity in and out (base units, so they add up only for one item), value in and out at cost |
| GET | `/ledger/export?storeId&itemId&from&to&movement&search` | `inventory.stock.read` | → CSV (`StockLedgerFile`), oldest first with a totals line; 366 days at most. Audited `stock_ledger.exported` |
| GET | `/reservations?storeId&itemId` | Batch readers | → `ReservationRow[]` |
| POST | `/batches/{id}/block` | `inventory.items.manage` or `inventory.adjustments.approve` | `BlockBatchRequest` (reason, recall, wholeLot) → 204. A quality hold, or with `recall` a manufacturer's or regulator's recall: never allocated while held. Applies at once. A recall, and a hold with `wholeLot`, holds every row of the lot in the store (the item's batch number, whatever the row's supplier, expiry or MRP, the empty rows too), each audited; the batch drawer offers the whole lot for a hold and always takes it for a recall. The lot is matched by its number alone, as the recall trace finds it: a recall notice names the number, and the same item's number on a row with another expiry or MRP is the same lot entered otherwise. Stock of a held lot that comes in later (a goods receipt or transfer from any supplier, or a return) is held with it, with its reason, a recall staying a recall, and audited (`StockService.ReceiveAsync`, `SplitLotTests`); a cold-chain hold is not carried over. It is the batch's own hold, kept apart from a cold-chain excursion's (`StockBatch.ColdChainHoldReason`): placed on a batch held after an excursion, it never erases or replaces that hold |
| POST | `/batches/{id}/unblock` | `inventory.items.manage` or `inventory.adjustments.approve` | `UnblockBatchRequest` (reason) → 204 for a quality hold, released at once; **202** `ApprovalRequestDto` for a recall (`inventory.recall_release`): the batch stays held until someone else who holds `inventory.recall.release` approves, with the batch, the store, what is on hand and the recall in words. The approval is refused as stale if the hold changed meanwhile, and audited `stock_batch.recall_released` with both names; when a cold-chain discard with stock left still holds the batch, the recall is released and the outcome and the audit say "recall released, still held: …". Refused (422 `stock.cold_chain_hold`) while any cold-chain excursion's hold on the batch waits for its decision, whatever its own hold is; a recall's release is then neither asked for nor approved (the approval fails with the same code). A batch decided discard after an excursion is refused while the discarded stock is on it (422 `stock.cold_chain_discarded`); once it is written off (the discard spent, below), the batch is released with the rest, and so is fresh stock of the same lot received into it later. `/block` and `/unblock` (and the recall's approval) change the batch under its (store, item) lock, as stock movements and a cold-chain quarantine do |

### Reports — `/api/v1/inventory/reports`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/summary?storeId` | `inventory.stock.read` | → `InventorySummary` (store dashboard; near-expiry stock at cost and at MRP) |
| GET | `/near-expiry?storeId&days` | `inventory.stock.read` | → `ExpiryReport`: batches holding stock that expire from today to the `days`-th day (default 90, 1–730), soonest first, with days to expiry and value at cost and at MRP |
| GET | `/expired?storeId` | `inventory.stock.read` | → `ExpiryReport`: batches holding stock whose expiry day has passed (a batch is usable on its expiry day) |
| GET | `/reorder?storeId` | `inventory.stock.read` or `purchase.manage` | → `ReorderRow[]`: every active item with a reorder level (the store's own, `StoreItemLevel`, where the store set one, else the item's) whose usable stock (unreserved, in batches neither blocked nor expired) plus what is still to come on approved, sent or part-received orders is at or under that level. The suggestion tops up to the maximum stock (with no maximum, to the reorder level plus the reorder quantity), never less than the reorder quantity, net of what is on order, in purchase units rounded up; vital items first, then essential, then desirable, each by name (`ReorderCalculator`, unit-tested) |
| GET | `/valuation?storeId` | `inventory.stock.read` | → `ValuationReport` (at cost and at MRP, by store and item type) |
| GET | `/analysis?from&to&storeId` | `inventory.stock.read` or `purchase.manage` | → `InventoryAnalysis`: ABC (70/90 cumulative value), FSN (issue frequency), VED and the ABC-VED matrix (I: AV, AE, AD, BV, CV; II: BE, CE, BD; III: CD). Default is the last 12 months, max 3 years |

### Indents — `/api/v1/inventory/indents` (INV-05)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?page&status&fromStoreId&toStoreId&departmentId&openOnly` | any of `inventory.indents.raise`, `inventory.indents.approve`, `inventory.indents.issue`, `inventory.stock.read` | → paged `IndentListItem` (urgent first, then oldest) |
| GET | `/{id}` · `/{id}/issues` | same | → `IndentDetail` · `IndentIssueDto[]` |
| POST | `/` | `inventory.indents.raise` | `CreateIndentRequest` (fromStoreId, toStoreId (sub-store) or departmentId, priority Routine/Urgent, remarks, lines[itemId, quantity, remarks]) → 201 `DocumentCreated` |
| POST | `/{id}/approve` | `inventory.indents.approve` | `ApproveIndentRequest` (lines[lineId, approvedQuantity]) → 204; reserves stock FEFO. Never by whoever raised the indent (403 `indent.approve_own`) |
| POST | `/{id}/issue` | `inventory.indents.issue` | `IssueIndentRequest` (lines[lineId, quantity, batchId?], receivedByName, remarks) → 200 `DocumentCreated` (issue slip). Only once approved (422 `indent.not_approved`); an indent part-issued before approval was asked for is still issued. Never by whoever raised the indent (403 `indent.issue_own`) |
| POST | `/{id}/reject` · `/{id}/close` | reject: `inventory.indents.approve`; close: `inventory.indents.issue` | `InventoryReasonRequest` → 204 (releases reservations) |
| POST | `/{id}/cancel` | `inventory.indents.raise` or `inventory.indents.issue` | `InventoryReasonRequest` → 204 |

### Transfers — `/api/v1/inventory/transfers` (INV-06, PH-04)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?page&status&storeId` · `/{id}` | `inventory.transfers` or `inventory.stock.read` | → paged `TransferListItem` · `TransferDetail`: what moved and how much, with no amounts (value, cost, MRP). The values stay on the transfer for the ledger, the valuation and the GST books |
| POST | `/` | `inventory.transfers` | `DispatchTransferRequest` (fromStoreId, toStoreId, remarks, lines[itemId, quantity, batchId?]) → 201 `DocumentCreated`; stock leaves the source (in transit) |
| POST | `/{id}/receive` | `inventory.transfers` | `ReceiveTransferRequest` (lines[lineId, receivedQuantity] counted short, note) → 204 when every line is counted in full: the same batch, expiry, MRP, supplier, goods receipt and receipt date booked in at the destination (as a one-step transfer does), so a purchase return from the receiving store goes to the supplier who sold it. Never by whoever dispatched it (403 `transfer.receive_own`); never more than was sent (422 `transfer.over_received`). A line counted short → **202** `ApprovalRequestDto` (`inventory.transfer_shortfall`): nothing moves until someone who holds `inventory.adjustments.approve`, neither the receiver (`approval.self`) nor the dispatcher (403 `transfer.shortfall_own`, the request stays waiting), approves. Approved, over the transfer as counted (`approval.stale`), it books in what was sent and writes the shortfall off the receiving store's batch as an `Adjustment` ("short on receipt"), records the counted quantity on the line, and audits `inventory.transfer_shortfall_accepted` with both names |
| POST | `/{id}/cancel` | `inventory.transfers` | `InventoryReasonRequest` → 204; returns stock to the exact source batches |

### A store's own reorder levels — `/api/v1/inventory/stores/{storeId}/levels` (INV-08)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/` | `inventory.items.manage` or `inventory.stock.read` | → `StoreItemLevelDto[]`: the store's levels beside the item master's they override |
| PUT | `/{itemId}` | `inventory.items.manage` | `SaveStoreItemLevelRequest` (reorderLevel, reorderQuantity, minimumStock, maximumStock, version; no version on the first save) → 201 or 204. Audited `stock_level.saved` with the levels before and after in words |
| DELETE | `/{itemId}` | `inventory.items.manage` | → 204; the store goes back to the item's levels. Audited `stock_level.removed` |

The reorder report and the stock screen's below-reorder flag use the store's own levels where it set them; a level of
zero means the store does not reorder the item. No second person approves a change, by design: a reorder level only
decides when the store is told to buy, so a level set too low risks running short (which the store's own stock screen
and reorder report show), and never lets stock, money or a medicine out. The audit trail carries every change with
before and after.

### Adjustments and physical counts — `/api/v1/inventory/adjustments`, `/api/v1/inventory/counts` (INV-07)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/adjustments?page&status&storeId&reason` · `/adjustments/{id}` | any of `inventory.counts`, `inventory.adjustments.approve`, `inventory.stock.read` | → paged `AdjustmentListItem` · `AdjustmentDetail` |
| POST | `/adjustments` | `inventory.counts` or `inventory.adjustments.approve` | `CreateAdjustmentRequest` (storeId, reason, remarks, lines[batchId, quantityChange ±]) → 201 `DocumentCreated` |
| POST | `/adjustments/expired-write-off?storeId` | same | → 201 `DocumentCreated` (every expired batch in the store) |
| POST | `/adjustments/{id}/approve` · `/reject` | `inventory.adjustments.approve` | — · `InventoryReasonRequest` → 204. Self-approval is refused (403 `adjustment.self_approval`): never by whoever raised it, nor, for a count's variances, by anyone who entered counts on the sheet (`PhysicalStockCount.CountedByUserIds`; `AdjustmentDetail.countedBy` names them) |
| GET | `/counts?page&storeId&status` · `/counts/{id}` | as adjustments | → paged `CountListItem` · `CountDetail` (each line's `supplier`: the same lot bought from two suppliers is two lines, alike but for it; the printed sheet shows it too) |
| POST | `/counts` | `inventory.counts` | `StartCountRequest` (storeId, itemType?, categoryId?, remarks) → 201 `DocumentCreated` (freezes the book quantities) |
| PUT | `/counts/{id}/lines` | `inventory.counts` | `RecordCountsRequest` (lines) → 204; whoever enters counts is kept as one of the sheet's counters, through a recount too |
| POST | `/counts/{id}/submit` · `/cancel` | `inventory.counts` | → 200 `{adjustmentId}` (variance adjustment awaiting approval; null when nothing differs) · 204 |

### Vendors, requisitions and purchase orders — `/api/v1/purchase` (INV-03, tag Purchase)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/vendors?page&includeInactive` · `/vendors/{id}` | Vendor readers | → paged `VendorListItem` · `VendorDetail` (PAN is `[SensitiveData]`: never written to logs or audit diffs) |
| POST · PUT | `/vendors` · `/vendors/{id}` | `purchase.manage` | `SaveVendorRequest` (code, name, gstin, pan (must match GSTIN), drugLicenseNumber, drugLicenseValidUntil, contact, address, paymentTermsDays, rating, notes, isActive, version) → 201 `{id}` · 204 |
| GET | `/requisitions?page&status&storeId` · `/requisitions/{id}` | any of `purchase.manage`, `purchase.approve`, `purchase.grn.receive` | → paged `RequisitionListItem` · `RequisitionDetail` |
| POST | `/requisitions` | `purchase.manage` | `CreateRequisitionRequest` (storeId, requiredBy, remarks, lines[itemId, quantity, remarks]) → 201 `DocumentCreated` |
| POST | `/requisitions/from-reorder?storeId` | `purchase.manage` | → 201 `DocumentCreated` (from the reorder report: its first 300 items, most critical first, each for the suggested purchase units and at least one) |
| POST | `/requisitions/{id}/approve` · `/reject` | `purchase.approve` | — · `InventoryReasonRequest` → 204 |
| POST | `/requisitions/{id}/cancel` | `purchase.manage` | `InventoryReasonRequest` → 204 |
| GET | `/orders?page&status&vendorId&storeId&from&to&receivable` · `/orders/{id}` | as requisitions, or `purchase.entry` | → paged `PurchaseOrderListItem` (`receivable=true`: only orders ready to convert into a purchase entry, approved, sent or partly received) · `PurchaseOrderDetail` (CGST/SGST or IGST per line; `yourPart`: `raised`, `changed` or `submitted` when the reader is one of the order's makers, who may not approve it) |
| POST · PUT | `/orders` · `/orders/{id}` | `purchase.manage` | `SavePurchaseOrderRequest` (vendorId, storeId, requisitionId?, expectedDeliveryDate, paymentTermsDays, remarks, lines[itemId, quantity, freeQuantity, rate, discountPercent, gstRate], version) → 201 `DocumentCreated` · 204; whoever changes a draft is kept as one of its makers (`PurchaseOrder.EditedByUserIds`) |
| POST | `/orders/{id}/submit` · `/send` · `/close` | `purchase.manage` | → 204 (`close` takes `InventoryReasonRequest`); whoever submits is kept as a maker (`SubmittedByUserIds`), an earlier submitter too when the order was sent back and someone else resubmits it |
| POST | `/orders/{id}/approve` · `/return` | `purchase.approve` | — · `InventoryReasonRequest` → 204. Maker-checker: never by whoever raised the order, changed its draft or submitted it (422 `po.approve_own`, naming which). The hospital administrator holds both `purchase.manage` and `purchase.approve`, so an order the administrator rewrote or submitted is approved by someone else, though a store keeper raised it |
| POST | `/orders/{id}/cancel` | `purchase.manage` or `purchase.approve` | `InventoryReasonRequest` → 204 |

### Goods receipt — `/api/v1/purchase/grns`
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?page&status&vendorId&storeId&from&to&purchaseOrderId` · `/{id}` | Receipt makers, or any of `purchase.grn.approve`, `purchase.manage`, `purchase.approve` | → paged `GoodsReceiptListItem` (`purchaseOrderId`: the purchase entries converted from one order) · `GoodsReceiptDetail` (each line with the item's code and base unit, for pharmacy tags; `vendorInvoiceAmount`, the invoice's total as printed; `transportAmount`, the transportation charged on it, with `transportGstRate` and `transportGstAmount`; `approvalWaitingSince` while a request to post it waits) |
| POST | `/` | Receipt makers | `CreateGoodsReceiptRequest` (vendorId, storeId, purchaseOrderId?, vendorInvoiceNumber, vendorInvoiceDate, receivedOn, remarks, lines[itemId, purchaseOrderLineId?, batchNumber, manufactureDate, expiryDate, quantity, freeQuantity, rate, mrp, discountPercent, gstRate, acceptShortExpiry, unitsPerPack?], sendForApproval, vendorInvoiceAmount?, transportAmount?, transportGstRate?) → 201 `GoodsReceiptCreated` (id, number, status `Draft`, netAmount, approvalId when sent for approval) |
| GET | `/open-orders?vendorId&storeId&itemIds` | Receipt makers | → `OpenOrderLine[]` (orderId, orderNumber, itemId, itemName, pendingQuantity, netCost): the vendor's receivable orders into the store with lines still pending for any of the items |
| POST | `/rate-variance-approval` | Receipt makers | `CreateGoodsReceiptRequest` (with `rateVarianceReason`, at least 10 characters) → `ApprovalRequestDto` (`purchase.grn_rate_variance`): asks a second person to accept the quantities and rates of a receipt against a purchase order that cost more than the order's (below) |
| POST | `/{id}/approval` | Receipt makers | — → `ApprovalRequestDto`: asks for a second person to post a draft into stock (below) |
| POST | `/{id}/cancel` | Receipt makers | `InventoryReasonRequest` → 204 (a draft only; one sent for approval then posts nothing, `approval.stale`) |

GRN checks: duplicate vendor invoice (unique vendor + invoice number unless cancelled); the vendor's drug licence
must be valid on the receipt date for drug items; an expired batch is refused; a batch expiring within 90 days
needs `acceptShortExpiry`; a drug's or an implant's batch needs the MRP printed on its pack (`grn.mrp_required`: an
implant's MRP is the most its bill may charge, NPPA); rate ≤ MRP; purchase units are converted to base units, free goods
lower the unit cost, and re-receipt of the same batch number/expiry/MRP from the same supplier averages the cost. The same lot from
another supplier is a batch of its own (one row per store, item, lot, expiry, MRP and supplier), which keeps that supplier
and goods receipt for purchase returns. On the shelf it is one lot: an issue pinned to one row (a scanned strip, a picked
batch) takes what that row lacks from the lot's other usable rows, and their reservations for the same document, unless the
picked row itself is held or expired, when the issue is refused (`StockBatch.IsSameLot`, `SplitLotTests`).

**One entry per supplier invoice, with every item on it.** A receipt against a purchase order also takes the items the
invoice bills that are not on the order: their lines name no order line, are compared with no order's rate, change
nothing on the order, and are listed to the second person who posts the receipt ("On the invoice but not on the
purchase order"), with the supplier's other receivable orders for them, if any.

**A receipt against a purchase order is checked against it.** When `purchaseOrderId` is given, a line for an item the
order has must name the order's line for it (`purchaseOrderLineId`; otherwise `grn.order_line_mismatch`, 422, so an
ordered item never escapes the quantity and rate checks by leaving its line out). What each unit received costs is compared with what the order line says it costs: the **net unit
cost**, the rate less the line's discount percent, spread over the quantity and the free (scheme) quantity (`rate × (1 −
discount %) × quantity ÷ (quantity + free quantity)`), so a higher rate hidden by a smaller discount is caught, and a
higher rate with a larger discount is not. The rate and discount are compared on every receipt; the free quantity is
judged on the order line's cumulative receipts (posted, entered on other drafts that are neither cancelled nor posted, and
on earlier lines of the same receipt, plus this one) when a receipt completes the line's billed quantity, so a part-delivery with its free goods still to come is not refused (60 + 10 free, then 40, against 100 + 10
free passes; a pro-rata 55 + 5 free passes), and a free quantity smaller than the order promised, by the last receipt,
is caught, whatever the last lot's rate (a cheaper last lot never hides a free-goods shortfall). The receipt is judged again
when it is posted, against the order line as it is then: free goods short of or beyond the order, or a cost above it, are refused
there (`grn.rate_above_order`, or `approval.stale` when the approval it was entered with no longer covers it) unless a second
person accepted exactly that. Free quantity is credited only up to what the order line still promises (its free quantity less what was
received free): free goods beyond that are a variance needing the same approval, shown in the same panel, never taken into
stock silently (100 + 10 free at ₹110 against 100 at ₹100 needs it). A cost above the order's,
beyond the facility's tolerance (`supplychain.grn.rate_tolerance_percent`, a percent, default `0`, clamped to 0 to 100;
raising it waits for a second administrator, like the other limits that let money out), is refused
(`grn.rate_above_order`, 422, naming the lines) unless a second person has accepted it. The store asks with
`POST /grns/rate-variance-approval` (the same body, and why the supplier invoiced above the order, at least 10
characters; `grn.no_rate_variance` when no line is above the order, `grn.duplicate_invoice` when the invoice is already
in). The approver sees each line's order and invoice rate, discount, quantities and net unit cost, and what the receipt
costs above the order in all. It is decided by someone who holds `purchase.approve` (the permission that approves
purchase orders) and is neither the one who asked nor one of the order's makers, who raised it, changed its draft (its
rates among them) or submitted it (`approval.self`, `grn.rate_variance_raiser`, 403, naming which: the request stays waiting); `approval.stale` if the order's rates or quantities changed or
it can no longer receive. The approval is bound to that receipt: the vendor, invoice number and order, and every line's
quantities, free quantities, rates and discounts as asked, the quantities already received or entered against the order line
and the net unit cost and amount above the order that were judged, so a different quantity or rate, or another invoice, is
refused again. It is found by the receipt, not by recency, and used up by it: the receipt entered on it records the
approval (`goods_receipts.rate_variance_approval_id`, unique), and a draft cancelled afterwards leaves it used, so the
next draft needs a new one. The receipt entered on an approval is audited (`grn.rate_variance_accepted`, Warning: a second
person approved it) with the approval's id, the approver's and the asker's names, the reason and the lines, and the
request to post it into stock shows who accepted the price. Quantities beyond what is pending on the order line are still
refused when the receipt is posted (`po.over_receipt`), as before. A receipt without a purchase order is not compared with
anything and is not blocked, but when the vendor has receivable orders into the store for the same items the form names
them (`GET /grns/open-orders?vendorId&storeId&itemIds`: order number, item, pending quantity, net unit cost) and the request
to post it into stock lists them, so the second person sees that an order exists.

### A goods receipt goes into stock when someone else approves it

The store enters the receipt as a draft: nothing is in stock. It is sent for approval as it is saved
(`sendForApproval`) or later (`/{id}/approval`), as `purchase.grn` in the approvals inbox (`/api/v1/approvals`), and
someone who holds `purchase.grn.approve` approves it, which posts it into stock (batches, ledger, the purchase order's
received quantities) as that person. The request shows what they check it against: the supplier, the invoice number
and date, the store and order, the number of lines, the total worked out from the lines beside the invoice's total as
printed (`vendorInvoiceAmount`, as the store entered it) and the difference, and the goods accepted though expiring
within 90 days.

**Transportation.** What the supplier charges for transport on the invoice is entered below the GST
(`TransportAmount`, before any GST on it) and added before the round-off: `NetAmount` = taxable value + GST +
transportation, rounded to the rupee. Some suppliers charge GST on it and some do not, so the entry has a choice beside
it, **Without GST** (the default) or the rate charged (`TransportGstRate`). That GST is in the receipt's CGST and SGST, or
IGST, as on the supplier's invoice; `TaxableAmount` stays the goods' value. It is input GST like that on the goods: in
GSTR-3B's input credit, in the purchase tax and GST reports (by HSN, on a row "Transportation", since the receipt keeps no
code for it) and on the input GST ledgers of its rate in Tally. Transportation without GST is in none of those. When the
accountant takes no credit on it, the whole charge is entered without GST. Either way it is owed to the supplier, so it is
in the total the approver checks, the supplier's ledger and the purchase report, and it is not in the cost of the stock.

**Strips of another size.** The bill gives quantity, rate and MRP a strip, and the same medicine comes in strips of 10, 15
or 20. `unitsPerPack` is how many base units one holds on this bill, kept on the line (`UnitsPerPurchaseUnit`); left out,
it is the item's `PurchaseUnitFactor`. Stock, unit cost, unit MRP and the pack's NPPA ceiling follow it, and the request to
post names every line whose pack differs from the item master's. A line against a purchase order keeps the item's pack
(422 `grn.pack_differs_from_order`), because the order's quantities and rates are in it.

Two people are kept apart:
- whoever **asked** never approves (`approval.self`, as for every approval);
- whoever **entered** the receipt never posts it either (`grn.post_own`, 403), even when someone else sent it for
  approval; the request then waits for a third person.

The receipt is posted as it was sent: one cancelled since posts nothing (`approval.stale`). A posted receipt is
corrected with a stock adjustment, a draft by cancelling it.

Pharmacy tags (INT-BAR): a posted receipt prints a tag per line (Print tags), with the medicine, batch, expiry, MRP per
base unit and a barcode of the item code and batch (`PCM500#AB1234`); so does a batch on the stock screen (Tags). An
inventory search for a tag's barcode finds the item by its exact code. See
[integrations.md](integrations.md#barcode-labels-int-bar).

### Purchase returns and supplier payables — `/api/v1/purchase/debit-notes`, `/api/v1/purchase/payable-adjustments`

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/debit-notes?page&status&vendorId` · `/debit-notes/{id}` | Vendor readers | → paged `DebitNoteDto` · `DebitNoteDto` (with when its approval has been waiting since) |
| POST | `/debit-notes` | `purchase.grn.receive` or `purchase.manage` | `RaiseDebitNoteRequest` (vendorId, storeId, goodsReceiptId?, vendorReference, reason, lines[batchId, quantity]) → **202** `ApprovalRequestDto` (`purchase.debit_note`). Each batch must be in the store, bought from that supplier (`debit_note.other_supplier`) and have the quantity free; a batch held on a recall can be returned. Valued at the batch's purchase rate, with input GST split CGST/SGST or IGST as the supplier is within or outside the state |
| POST | `/debit-notes/{id}/approval` · `/debit-notes/{id}/cancel` | `purchase.grn.receive` or `purchase.manage` | → 202 (ask again after a rejection) · `InventoryReasonRequest` → 204 (refused while a request waits) |
| GET | `/payable-adjustments?page&status&vendorId` | Vendor readers | → paged `PayableAdjustmentDto` |
| POST | `/payable-adjustments` | `purchase.manage` | `RaisePayableAdjustmentRequest` (vendorId, direction Reduce/Increase, amount, reason, vendorReference) → **202** `ApprovalRequestDto` (`purchase.payable_adjustment`) |
| POST | `/payable-adjustments/{id}/approval` · `/payable-adjustments/{id}/cancel` | `purchase.manage` | as for debit notes |

A debit note is posted only when someone who holds `purchase.grn.approve`, and did not raise it, approves it (over the
note as raised, `approval.stale`): the stock then leaves each batch as `PurchaseReturn` (audited
`purchase.debit_note_posted` with both names), and the note reaches Billing's Tally day book on the day it was posted as
a **Debit Note** voucher: the supplier's ledger debited with the whole note, against the supplier's invoice of the goods
receipt the note names (On Account when it names none), Purchase Returns credited at cost and the input CGST/SGST/IGST
taken back by rate. A payable adjustment is posted only when someone who holds `purchase.approve`, and did not raise it,
approves it; it reaches the day book as a **Journal** between the supplier's ledger (On Account) and Purchase Rate
Differences, whichever way it goes. Supply chain hands both to Billing through the Platform contract
`IVendorAccountsSource`, with each note's GST by rate and its goods receipt's invoice number; the ledger names are in
`billing.tally.ledgers` (`purchaseReturns`, `inputCgst`, `inputSgst`, `inputIgst`, `vendorAdjustments`,
`ledgerPerVendor`, `sundryCreditors`). In the NDPS annual return a purchase return counts as written off, with every
movement other than a receipt, dispensing or a patient's return.

**Goods receipts in Tally** (N11: pharmacy purchases party ledger wise). Supply chain gives Billing a day's goods receipts
through the Platform contract `IPurchaseAccountsSource` (`PurchaseAccountsDayBookSource`): those posted into stock and
received on the day, the state GSTR-3B takes their input credit in (`GoodsReceiptGstSource`), each with the supplier's
invoice number and date, GSTIN and state (the GSTIN's, else the address's), whether its store is a pharmacy
(`StoreType.Pharmacy`), and its taxable value and input GST by rate with the transportation (and the GST on it) and the round-off, which add up to the receipt's
`NetAmount`. Billing posts each as a Purchase voucher from the supplier's ledger, against a new bill of the supplier's
invoice, for the stores `billing.tally.ledgers` `purchasesFrom` names (the pharmacy stores by default); see
[billing.md, The Tally day book](billing.md#the-tally-day-book). A receipt posted after the day it was received joins
that day's day book: posting it raises the Platform event `GoodsReceiptPosted`, and Billing queues that day for Tally
again when it went already.

### Supplier payments and opening balances — `/api/v1/purchase/payments`, `/api/v1/purchase/opening-balances` (RPT-06)

| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/payments?page&vendorId&from&to&status` · `/opening-balances?vendorId` | `purchase.payments.manage`, `purchase.manage` or `purchase.approve` | → payments with what each settled and any advance · each supplier's opening balance |
| POST | `/payments` | `purchase.payments.manage` | `RecordVendorPaymentRequest` (vendorId, paidOn, mode, reference, amount, remarks, allocations[goodsReceiptId, amount]) → the payment; the part not allocated is an advance. Refused when an allocation exceeds what the invoice still owes |
| POST | `/payments/{id}/cancel` | `purchase.payments.manage` | `{reason}` → the payment cancelled; its allocations are released |
| GET | `/vendors/{vendorId}/open-invoices` | as above | → posted invoices with amount, paid and outstanding |
| PUT | `/opening-balances/{vendorId}` | `purchase.payments.manage` | `SaveOpeningBalanceRequest` (asOf, amount, note, version) → what the supplier was owed when the books began in HC360 |

`purchase.payments.manage` is held by Accountant, PurchaseOfficer and HospitalAdmin. The supplier ledger report
([pharmacy-reports.md](pharmacy-reports.md)) is the opening balance plus purchase invoices, debit notes, payable
adjustments and payments (`SupplierLedger.Build`). An item's GST unit quantity code is `Item.Uqc` (a nullable field the
item form sets; the base unit gives it until then: tablet `TBS`, millilitre `MLT`, otherwise `NOS`).

### Assets — `/api/v1/assets` (AST-01/02/06, tag Assets)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/?page&category&status&criticality&departmentId&includeRetired` | Asset readers | → paged `AssetListItem` (next PM due) |
| GET | `/dashboard` | Asset readers | → `AssetDashboard` (by status, open/critical tickets, PM due/overdue, calibration, warranty and contract expiries, month downtime) |
| GET | `/by-tag/{tag}` · `/{id}` | Asset readers | → `AssetDetail` (barcode scan lookup) |
| POST · PUT | `/` · `/{id}` | `assets.manage` | `SaveAssetRequest` (name, category, make, model, serialNumber, department, location, custodian, purchase details, installation, warrantyExpiry, criticality, depreciationMethod SL/WDV, usefulLifeYears, salvageValue, depreciationRatePercent, requiresCalibration, barcode, notes, version) → 201 `DocumentCreated` (tag `{FAC}AS{SEQ:6}`) · 204 |
| POST | `/{id}/operational` | `assets.manage` or `assets.maintenance` | `SetAssetOperationalRequest` (inUse) → 204 |
| GET | `/{id}/contracts` | Asset readers | → `AssetContractDto[]` |
| POST · PUT | `/{id}/contracts` · `/{id}/contracts/{contractId}` | `assets.manage` | `SaveAssetContractRequest` (type AMC/CMC (warranty is on the asset), vendorId, contractNumber, startDate, endDate, cost, coverageNotes, version) → 201 · 204 |
| GET | `/{id}/depreciation?asOf` | Asset readers | → `AssetDepreciation` (yearly schedule, rate, book value pro-rated to `asOf`) |
| POST | `/{id}/condemnation` | `assets.maintenance` or `assets.manage` | `RequestCondemnationRequest` (reason) → 201 (book value recorded at request) |
| GET | `/condemnations?status` | Asset readers | → `CondemnationDto[]` |
| POST | `/condemnations/{id}/approve` · `/reject` | `assets.manage` | `DecideCondemnationRequest` (remarks) → 204; decided by a second person |
| POST | `/{id}/dispose` | `assets.manage` | `DisposeAssetRequest` (disposedOn, disposalValue, method) → 204 (condemned assets only) |

**Asset tag (AST-01).** From the asset page the staff app prints the tag, without a dialog, on the workstation's
label printer: hospital, asset name and the tag as Code 128 for the biomedical team's scanner. On a ZPL or TSPL
printer the server writes the tag (`asset-tags`); otherwise the tag page prints. See [integrations.md](integrations.md#barcode-labels-int-bar).

### Maintenance and calibration — `/api/v1/assets` (AST-03/04/05)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/maintenance/due?days` | Asset readers | → `MaintenanceDueItem[]` (PM, calibration, warranty and contract items due or overdue) |
| GET | `/pm-plans?assetId&dueOnly` | Asset readers | → `PmPlanDto[]` |
| POST · PUT | `/{assetId}/pm-plans` · `/{assetId}/pm-plans/{planId}` | `assets.maintenance` | `SavePmPlanRequest` (title, frequencyDays, nextDueDate, checklist, assignedTo, vendorId, isActive, version) → 201 · 204 |
| POST | `/pm-plans/{planId}/visits` | `assets.maintenance` | `RecordPmVisitRequest` (visitDate, performedBy, vendorId, outcome, findings, cost, serviceReportFileId) → 201; advances the next due date |
| GET | `/{assetId}/pm-visits` | Asset readers | → `PmVisitDto[]` |
| GET | `/tickets?page&status&priority&assetId&openOnly` · `/tickets/{id}` | Asset readers | → paged `TicketListItem` · `TicketDetail` |
| POST | `/tickets` | Asset readers (ward staff report breakdowns) | `ReportBreakdownRequest` (assetId, issue, priority?, assetDown) → 201 `DocumentCreated`; priority defaults from asset criticality; `assetDown` puts the asset under maintenance and alerts biomedical engineering |
| POST | `/tickets/{id}/assign` · `/start` · `/resolve` · `/close` · `/reopen` | `assets.maintenance` | `AssignTicketRequest` · — · `ResolveTicketRequest` (resolution, rootCause, cost, downtimeMinutes) · — · — → 204. Resolving the asset's last open ticket returns it to use, unless its latest calibration failed: a repair is not a calibration |
| GET · POST | `/{assetId}/calibrations` | Asset readers · `assets.maintenance` | → `CalibrationDto[]` · `RecordCalibrationRequest` (calibratedOn, agency, certificateNumber, certificateFileId, nextDueDate, outcome, remarks) → 201; only the latest certificate counts (`Asset.RecordCalibration`, unit-tested): it sets the asset's next calibration date, and a failed one puts the asset under maintenance and holds it there: only a later passing (or adjusted) certificate returns it to use, and then only when no breakdown ticket on it is open. An older certificate entered later changes nothing |

### Cold chain — `/api/v1/inventory/cold-chain` (PH-04, INV-04)
| Method | Path | Permission | Request → response |
|---|---|---|---|
| GET | `/units?storeId` | Cold-chain readers | → `ColdStorageUnitDto[]` (store, range, last reading and whether it was out of range, open excursion, logger and when it was last heard, today's morning and evening checks: Upcoming, Due, Taken or Missed; `outOfUseFrom` for a unit out of use) |
| POST · PUT | `/units` · `/units/{id}` | `inventory.cold_chain.manage` | `SaveColdStorageUnitRequest` (storeId, code, name, kind Refrigerator/Freezer/ColdRoom, minCelsius?, maxCelsius?, isActive, version, outOfUseReason?) → 201 id · 204. No range takes the kind's (2–8 °C; a freezer −25 to −15 °C). A range changed is audited (Warning) with what it was. `isActive` false takes the unit out of use, always with `outOfUseReason` (why, and where its stock went: at least 10 characters besides surrounding spaces, up to 500; 400 `outOfUseReason` otherwise, whether or not it is out of range; a unit saved again while already out of use needs none). While an excursion is open on it, that excursion ends at that moment, the reason kept on the excursion with who gave it, audited `inventory.cold_chain_unit_out_of_use` at Critical (*A unit that fails*, below); with none open, going out of use is audited the same way at Warning, with the reason. Its time out of use is kept to the second, as readings are (`out_of_use_from`, `out_of_use_until`). Saved under the unit's lock, as its readings are |
| POST | `/units/{id}/logger-key` · `/units/{id}/logger-key/revoke` | `inventory.cold_chain.manage` | → `ColdChainLoggerKey` (key, shown once; path and header to send readings with) · 204. A new key stops the old one; only its SHA-256 is kept |
| POST | `/units/{id}/readings` | `inventory.cold_chain.record` | `RecordTemperatureRequest` (celsius to one decimal, takenAt? within the last 12 hours, such as a night reading entered at handover; 400 `takenAt` otherwise, or ahead of now) → 201 `TemperatureReadingRecorded` (outOfRange, allowedRange, excursionId, `whileOutOfUse`). On a unit out of use too: one taken before it went out of use is a reading sent late, one taken since is kept as read while out of use (*Readings while a unit is out of use*, below) |
| GET | `/units/{id}/register?date` | Cold-chain readers | → `ColdChainDailyRegister`: the day's readings (by hand with who, or from the logger; `whileOutOfUse` on those read while the unit was out of use), low and high (of the readings while it was in use), the morning and evening checks taken or missed, and the excursions that day with their action |
| GET | `/excursions?storeId&openOnly` | Cold-chain readers | → `ColdChainExcursionDto[]` (from the first reading out of range to the first back in it: extreme, readings out of range, the cold-chain stock in the store when it began, action taken and by whom; `stockMovedOut`, for an excursion found in readings sent late, the cold-chain stock that had already left the store since it began; `outOfUseReason` and `outOfUseBy` when it ended because its unit was taken out of use; `batchesBlocked`, `batchesWaiting` and `batches`: each batch it held with its decision, evidence, who decided, the write-off and, for a release waiting for a second person, when it was asked, and the batch now: `batchBlocked`, `heldFor` (its own hold, another excursion's, a discard) and `onHand`). `openOnly` lists those still out of range, with no action recorded, or with a held batch still waiting for its decision (no cap on `batches`) |
| GET | `/places?storeId` | Cold-chain readers | → `ColdStoragePlaceDto[]`: the cold-chain medicines each store with a refrigerator has in stock, and those given a place before, with quantity, refrigerator (and whether it is in use) and rack; no refrigerator and rack while none is set, or once the refrigerator moved to another store. This route and the next answer 503 `feature.disabled` while Stores and purchase is switched off |
| PUT | `/places/{storeId}/{itemId}` | `inventory.cold_chain.manage` | `SaveColdStoragePlaceRequest` (unitId, a refrigerator of the store in use; rack, up to 40 characters; version, none on the first save) → 201 or 204. A cold-chain item only (422 `cold_chain.not_cold_chain`). It says where to look: an excursion still holds every cold-chain batch in the store |
| POST | `/excursions/{id}/action` | `inventory.cold_chain.record` | `ExcursionActionRequest` (what was done about the stock) → 204, audited |
| POST | `/excursions/{id}/batches/{batchId}/usable` | `inventory.cold_chain.manage` | `ColdChainUsableRequest` (evidence the batch is usable, at least 10 characters besides surrounding spaces and up to 500: the manufacturer's stability data, for example) → 202 `ApprovalRequestDto` (kind `inventory.cold_chain_release`). Only once the excursion has ended, at a reading back in range or with its unit taken out of use (422 `cold_chain.excursion_open` while the unit is out of range). Nothing is released until a second person approves (below) |
| POST | `/excursions/{id}/batches/{batchId}/discard` | `inventory.cold_chain.manage` | `ColdChainDiscardRequest` (note?) → 200 `ColdChainDiscarded` (the write-off's id and number; none when nothing is free to write off). At any time. The batch stays blocked and a stock adjustment (reason Damage) for what is free on it waits for someone who approves adjustments; the decision and the write-off are saved together or not at all (409 `cold_chain.hold_changed` when someone else decided the batch meanwhile, nothing raised) |
| POST | `/logger/readings` | anonymous, the unit's `X-Device-Key` (rate-limited as patient monitors are) | `LoggerUploadRequest` (readings[takenAt, celsius], up to 500) → 200 `LoggerUploadResult` (accepted, duplicates, rejected with why). A reading already received is skipped (unique unit + time for logger readings); an unknown or wrong key is the same 401. The key alone is checked: a unit out of use keeps it, so its logger's readings from before it went out of use come in as readings sent late, and those taken since are kept as read while out of use (below) |

**Rules.** A reading is judged at one decimal against the unit's range as it was then (kept on the reading). One out of
range with no excursion open opens one and alerts, once, the store's in-charge (`Store.InChargeUserId`; with none,
everyone in the facility holding `inventory.cold_chain.manage`) in the app, critical, with the reading, the range and
the cold-chain items (`Item.IsColdChain`) with stock in the store, by batch and quantity. Later readings out of range
widen the same excursion; the first back in range ends it, or the unit taken out of use (*A unit that fails*, below). A
reading older than the unit's last one, or than its last going out of use (a logger's readings buffered through an outage
and sent late, a night reading entered at handover), is kept in the register and does not move the unit's state; but out
of range outside the excursion open now (`ColdStorageUnit.IsMissedExcursion`), it is an excursion nobody knew of: within
an excursion already recorded it widens that one; otherwise an excursion is recorded over its span
(`ColdChainExcursion.Missed`), from that reading to the first reading back in range after it (later in the same upload, or
stored), the start of the next excursion or the unit's going out of use, whichever is first, already ended. It holds the
cold-chain batches that were in the store then (received before it ended: `stock_batches.created_at`) as a live excursion
holds its stock, its hold saying so ("… to {dd-MMM-yyyy HH:mm} IST, found in readings sent late"), and alerts the
in-charge, critical, as "Temperature out of range (found late)", naming the extreme the upload shows within the span (its
later readings there are folded in next, with no alert of their own). Freezing is an excursion like warming.

A unit's readings, a manual one or a logger's upload, and its being taken out of use are recorded one at a time, under an
advisory lock of the unit's own (`ColdChainService.UnitLockKey`, apart from the stock movements' keys), the unit read
afresh once it is held: each sees the unit and its excursions as the one before left them, so two readings sent late
into the same excursion (a night reading entered at handover as the logger reconnects) cannot leave it with the milder
one's extreme, and a resent upload finds the readings it repeats.

A reading sent late within an excursion already recorded is compared with it before it is folded in. Worse than recorded
(`ColdChainExcursion.IsWorsenedBy`: warmer than its highest reading on the warm side of the range, or colder than its
lowest on the cold side), when a batch the excursion held was decided usable or a release of one waits for a second
person, the decision was made on less than happened: every batch decided usable that still has stock is held again
(`ColdChainBatchHold.Reopen`: back to waiting, the decision cleared, audited `stock_batch.cold_chain_reheld` at Critical
with who decided and on what evidence), a release waiting is refused when approved (below), and the in-charge is alerted,
critical, "Temperature out of range (found late)", with the new extreme, the batches held again, those decided usable and
already used up, and the stock that has left the store (below); audited `inventory.cold_chain_excursion` (`foundLate`,
`worsened`). One upload holds an excursion again, and alerts it, once: its later readings within the excursion are named
in that alert's extreme, and a batch used up or a release still waiting does not set off another alert with each worse
reading. A reading within what was recorded is only folded in.

**A unit that fails.** A failed refrigerator waiting for repair reads out of range until it is mended, so its excursion
would stay open, and with it every cold-chain batch in the store held with no release possible (a release needs the
excursion ended) and every cold-chain receipt into the store held under it. Once its stock is moved to a working unit,
whoever manages cold chain takes the unit out of use (the unit dialog's *Take out of use*: `PUT /units/{id}` with
`isActive` false), saying why and where the stock went, at least 10 characters: its excursion ends at that moment
(`ColdStorageUnit.TakeOutOfUse`; on the excursion `ended_at`, `out_of_use_reason`, `out_of_use_by_user_id`,
`out_of_use_by_name`), audited `inventory.cold_chain_unit_out_of_use` at Critical with the excursion's span, its extreme,
the batches still waiting and the reason. Its batches are then decided as for any excursion ended (usable, with evidence
and a second person's approval, the approval saying how it ended ("Ended: the unit was taken out of use by …"); or
discard), and stock received into the store is no longer held for it: the receipt hold looks only at excursions open on
units in use. Out of use, the unit still takes readings (*Readings while a unit is out of use*, below). Put back in use
(*Put back in use*), it starts clean: no excursion carries on, its next reading out of range opens a new one, a reading
from before it went out of use is a reading sent late (folded into the excursion that covers it, or an excursion missed),
and a check whose window it was out of use for most of, or at the end of, is not alerted (*The twice-daily check*,
below). A unit taken out of use with no excursion open needs the reason too, where its stock went (the unit dialog says to
move the stock to a working unit first, whether or not the unit is out of range): audited the same way, at Warning, with
the reason.

**Readings while a unit is out of use.** A unit out of use still takes readings, by hand and from its logger (which keeps
its key: the key alone is checked), each judged by when it was taken (`cold_storage_units.out_of_use_from` to
`out_of_use_until`, kept to the second):
- *Before it went out of use* (a night reading entered at handover, within 12 hours, with the record dialog's *Taken
  at*; a logger's readings kept through an outage, within 7 days): a reading sent late, under the rules above. Within the excursion that ended when the unit was
  taken out of use, and worse than recorded, it holds again each batch released from it, a release waiting is refused,
  and the in-charge is alerted "found late"; outside any excursion recorded, it is an excursion missed, from that reading
  to the first back in range, the next excursion or the unit's going out of use, holding the cold-chain batches that were
  in the store then. So a release that taking a failed unit out of use made possible is still checked against what its
  logger, or the night nurse, shows later.
- *While it was out of use* (also once it is back in use and its logger sends what it kept): kept in the register, marked
  (`temperature_readings.while_out_of_use`; "Read while out of use" in the app), and holding nothing: no excursion, no
  hold, no twice-daily check, not the day's low or high, and the unit's last reading stays as it was (the stock was moved,
  its reason said where). One out of range is alerted to the in-charge all the same, critical, as "Temperature out of
  range while out of use": anything still in the unit is exposed (a unit taken out of use by mistake, or to quiet its
  alerts, with stock in it), to be moved and put on hold by hand. The alert, audited `inventory.cold_chain_out_of_use_reading`
  (Warning), goes once for each run of such readings out of range (the first of the unit's time out of use, or the first
  after one back in range), and at most once an upload, so a unit unplugged to defrost, its logger reporting every few
  minutes, alerts once.

**Stock that has left the store.** The excursion holds only what is still in the store. When one is found in readings
sent late (missed, or worse than recorded after a release), the alert and the excursion (`stockMovedOut`) list the
cold-chain stock that left the store between its start and then, from the stock ledger: issued, sold, dispensed, used or
transferred, by item, batch, quantity and where it went (the store it was transferred to; the documents for the rest), up
to 40 lines. The system does not hold that stock where it went: whoever decides blocks it there (a quality hold on the
batch in the other store; for what was dispensed, sold or issued to patients, Pharmacy's recall trace finds them).

**Quarantine.** When an excursion starts, from a manual reading or a logger's upload alike (`ColdChainService.RecordAsync`
is the one place either goes through), and when one is found in readings sent late (above), every batch of a cold-chain
item with stock in the unit's store is held, whatever already holds it: a batch on a quality hold or a recall, or held by
an earlier excursion still waiting for its decision, is held by this one too. A batch carries one hold per excursion
(`cold_chain_batch_holds`, unique excursion + batch) apart from its own hold (`StockBatch.BlockReason`, `IsRecalled`): the
cold-chain hold sets `StockBatch.ColdChainHoldReason` ("Cold-chain excursion at {unit} from {dd-MMM-yyyy HH:mm} IST",
hospital time) and never overwrites the batch's own hold, and `IsBlocked` stays set while either is, so FEFO, transfers,
indents, sales and dispensing skip it (`stock.batch_blocked`, naming every hold). Stock of a cold-chain item received into
the store (goods receipt, transfer in, opening stock, a return), or added to one of its batches by an approved adjustment
(a count finding more: what was found was in the store, perhaps in the failing unit, during the excursion), while an
excursion is open on one of its units in use is held under that excursion too (`StockService`, audited
`stock_batch.cold_chain_blocked` as received or added by an adjustment; an adjustment never lifts a spent discard's hold
as a receipt does, the stock it found having been there all along); received into a batch the excursion held and decided
since (discarded, and written off until empty), the hold is reopened for a new decision about the stock now on it (audited
`stock_batch.cold_chain_reheld`, Warning), never kept under the earlier decision. An empty batch whose holds are all
decided and spent is not lifted on the way (`stock_batch.cold_chain_lifted` is written only when no excursion is open in
the store): the stock coming in is held under the open excursion. Received into a batch whose discarded stock is still on
it (its write-off waiting, or reserved stock), it stays blocked with that stock under the discard (audited
`stock_batch.cold_chain_blocked`), not reopened: a decision of usable would release the discarded stock with it. What was
received then waits with the discarded stock until it is written off too: the discard's write-off is for what was free on
the batch when it was decided, so the rest goes in an ordinary adjustment of its own, approved as any, and once the batch
is empty the discard is spent and the batch released (`/unblock` refuses it with `stock.cold_chain_discarded` until then).
It is never released with the discarded stock, even where stability data would allow it: the batch row cannot tell the
two apart, so this fails safe. The hold runs in the reading's transaction under the (store, item) advisory locks stock
movements take, for the cold-chain items with stock in the store, each taken once in the transaction (an upload that starts
several excursions locks each item once), so an issue or a receipt of one either waits for it or has committed and is seen
by it, rather than making the reading's save fail on a batch changed meanwhile. Once its locks are taken the items are read
again, and any new one locked and held in turn, until none is new: a goods receipt with an item the store had none of,
posted while the quarantine waited for another of its items, has committed by then and its stock is held (its own look for
an open excursion came before the excursion was saved). The alert's list of items stays capped at 40 rows; the holding is
not. Each batch held is audited (`stock_batch.cold_chain_blocked`, Warning).

**Locks and deadlocks.** Stock issues (sales, dispensing, ward issues, transfers dispatched: `StockService.IssueAsync`),
goods receipts, transfers received, adjustments approved, `/block`, `/unblock`, a recall's release and a cold-chain
decision (a discard, a release approved) each take all their (store, item) locks in one ordered pass (the last five, one
key), so they never deadlock with one another, nor with a quarantine's first pass. What still can: the flows that lock one
line at a time (an indent approved, a transfer cancelled, a purchase return, an OT entry reversed, pharmacy returns), and a
reading that takes its locks in several passes (the quarantine's look again finding a new item, an excursion held again
after another excursion's quarantine, several excursions in one upload), each with a flow that holds one of its later keys
and waits for an earlier one. PostgreSQL detects the deadlock and aborts one of the two transactions, saving nothing of
it; the other goes through. A logger sends an aborted upload again; a reading by hand is entered again. A unit's own lock
(above) is taken first, and no stock movement waits for one. The excursion still ends at the first reading back in range,
but its holds stay until each is decided, and the excursion stays in `openOnly` (and in the app's list) until then.

**Deciding a batch.** A batch goes back into use only when every excursion's hold on it is decided and none keeps it
(`ColdChainBatchHold.KeepsBlocked`: one still waiting, or a discard not spent with stock left), and it has no hold of its
own left.
*Usable*: once the excursion has ended (a reading back in range, or its unit taken out of use), whoever manages cold chain
asks, with the evidence (at least 10 characters), and a pharmacist or administrator holding `inventory.recall.release` who
did not ask approves (maker-checker, `ColdChainReleaseApprovals`, as a recalled batch's release is: `approval.self` for the
asker). The approval shows the excursion (unit, from and to, how long, the extreme, the range, readings out of range;
"Ended" with who took its unit out of use and why, when it ended so), whatever else holds the batch ("Also held": its
quality hold or recall, another excursion's hold waiting for its own decision, a discard), every other
excursion the batch was held for with its span, extreme and decision ("Earlier excursions", or "None"; "Later
excursions" for any that began after this one) and the batch's time out of range in all, this excursion included and a
time two share counted once ("Time out of range in all": stability data limits the total, not each excursion). The
request carries the excursion as it was asked on (its lowest and highest reading, and readings out of range). Approved,
under the batch's (store, item) lock, the decision is recorded, audited as `stock_batch.cold_chain_released` at Critical
severity with both names and the evidence; the batch is unblocked only if nothing else holds it (`batchReleased`), else it
stays held under what remains. A request for a batch decided meanwhile, or for an excursion a reading sent late has changed
since it was asked (any of the three), is stale (`approval.stale`): asked again, the approver sees it as it is now.
*Discard*: at any time, applies at once (it only makes the control stricter); the batch stays blocked while it has stock,
a write-off for what is free on it is raised as an adjustment for approval (as the expired-stock write-off is), in the same
transaction as the decision, and the decision is audited (`stock_batch.cold_chain_discarded`). A discard is spent
(`cold_chain_batch_holds.spent_at`) once its stock is gone: an adjustment empties the batch (its write-off approved, a
return to the supplier), the batch is empty already when it is discarded (written off by an ordinary adjustment before the
decision: nothing is raised, and the discard is spent at once), or the empty batch's hold is lifted as stock comes into it
(audited `stock_batch.cold_chain_lifted`, Warning). A spent discard keeps nothing blocked: stock of the same lot received into the batch later, a quality hold put on
it and released, and a later excursion's hold decided usable are not held by it. A batch decided is not decided again (422
`cold_chain.hold_decided`); a batch the excursion did not hold, or a hold of another facility, is 404, and
`cold_chain.wrong_batch` / `cold_chain.self_release` refuse a release through another batch's hold or by the asker. The
stock screen's batch drawer shows such a batch as "Cold-chain hold" and offers no release; `/stock/batches/{id}/unblock`
refuses it (above).

**The twice-daily check.** A manual reading between 06:00 and 11:00, and one between 16:00 and 21:00, hospital time, is
the morning and the evening check. A logger does not stand in for it: the thermometer is read and entered by hand twice a
day whether or not a logger is fitted, which is also how a failed logger is noticed. `ColdChainJob` (job-running nodes
only, every 10 minutes) alerts each check missed since it last looked, once (the unit keeps the last check it looked at,
`missed_alerted_through`; at most two days back; a unit set up during a window is not held to that check, nor one out of
use for most of the window or at its end, `ColdStorageUnit.IsExcusedFromCheck`: back in use, a unit is not alerted for
the checks it missed while out of use, but the first check after it comes back counts as any, as does one it was out of
use for a few minutes in; a reading taken while it was out of use is no check), and a logger not heard from for two
hours, once until it is heard again; both go to the in-charge as warnings.

**Excursions open at the upgrade.** The quarantine runs when an excursion starts, or is found in readings sent late, and
the upgrade that brings it holds the rest: migration `20261121140000_AddColdChainBatchHolds` gives each excursion still
open on a unit in use (the one its unit's next reading would extend) that holds nothing yet a pending hold on every
cold-chain batch with stock in the unit's store, in the excursion's own words, and blocks the batch, in the same
transaction as the schema change, so nothing is issued from that stock before a decision. An excursion that had already
ended before the upgrade holds nothing (DEPLOYMENT.md, *Upgrades*).

## Price ceilings (DPCO 2013)

A scheduled formulation's ceiling price is kept per base unit, with GST, on the item (`ceilingPrice`), as NPPA notifies
it per tablet, capsule or ml. A pack's ceiling is that times the units in the pack, to the paisa (`PriceCeiling`), so a
pack printed at its ceiling is never refused for the rounding of its MRP per unit.

* **Receipt.** A goods receipt line of a medicine whose printed MRP is above its pack's ceiling is refused when it is
  entered (422 `grn.mrp_above_ceiling`, naming the batch, the MRP and the ceiling) and again when it is posted, against
  the ceiling then: a receipt entered before a cut is not posted above the new ceiling. The line keeps the ceiling it was
  entered under.
* **Sale.** A batch whose MRP per unit is above the ceiling is not sold at the counter or dispensed, and not issued to a
  ward (422 `pharmacy.price_above_ceiling`, with the item and batch; see pharmacy.md). The pharmacist picks another
  batch, or the store returns it to the supplier.
* **Implants** keep their own rule: charged at the lower of MRP and ceiling, an older pack still used.

## An item's ceiling price or GST rate loosened waits for someone who approves prices

On an item already in the master, a ceiling **raised** or **removed**, or the **GST rate** changed either way, waits
for a second person (`inventory.item_price`, MAKER-CHECKER.md slice 13). Someone else who holds `masters.prices.approve`
(accountants and hospital administrators by default, as for every other price master) approves it in Approvals; the one
who asked never does (`approval.self`). The rest of the item is saved at once, `PUT /items/{id}` answers 202 with the
request, and the item keeps its ceiling, notification and rate until then (`pendingPricing` on `GET /items/{id}`). The
request says before and after in words ("Ceiling ₹2.50 a TAB (₹25.00 a STRIP of 10) with GST, S.O. …; GST 5%") and what
the change lets through (packs priced higher received and sold; every sale and purchase taxed at the new rate). Approved,
it is made only over the item's pricing as it was asked (`approval.stale` otherwise), audited at Warning with both names
(`inventory.item_price_changed`). A ceiling **set** or **lowered** applies at once: NPPA's cut is in force from its
notification. While a change waits, a save asking other loosened pricing is refused (409 `inventory.item_price_waiting`).
A save that loosens both the class and the pricing asks for both; the answer carries the classification's request, and
the pricing's waits beside it in Approvals. A new item's pricing applies at once.

## Stock rules (INV-04)

* `StockService` is the only code that changes stock quantities; documents never write batches directly.
* **FEFO** (`FefoAllocator`, pure and unit-tested): earliest expiry first and non-expiring stock last; ties go to
  the earliest receipt, then batch number. Expired, blocked and empty batches are never allocated, but the expiry
  day itself is usable. An optional minimum shelf life skips batches that expire before a course ends. A
  scanned batch is used first.
* **Expiry order of a batch named** (`StockIssueRequest.KeepExpiryOrder`, PH-01): the pharmacy's dispensing, counter
  sales and issues to the ward ask for it. Once the whole issue is taken, a batch a line names is refused while another
  usable batch of the item in the store, lasting the line's shelf life, expires earlier and still has stock (422
  `stock.expiry_order`, every such batch with the earliest batch before it). A line with a `LaterBatchReason` goes, and
  the reason is audited against the batch given (`stock.later_batch_issued`). Indents and transfers between stores do
  not ask for it.
* **Invariants**: `0 ≤ quantity_reserved ≤ quantity_on_hand` on every batch, enforced in the domain and by the check
  constraint `ck_stock_batches_quantities`. A batch is identified by (store, item, batch number, expiry, MRP, supplier).
* **Concurrency**: movements of one item in one store are serialised with a transaction-scoped
  `pg_advisory_xact_lock`. Keys are taken in sorted order, so two transfers never deadlock. This keeps the ledger's
  running balance (`balance_after`, `batch_balance_after`) exact, and the statutory registers built on it. Batch
  rows also carry the `xmin` version: `SaveAsync` maps a lost race to `stock.concurrent_update` (409), and a
  check violation to `stock.negative` (409). Both are safe to retry.
  Proven by `ConcurrentStockIssueTests`: indents issued against their reservations (to sub-stores and to departments, the latter as `Issue` movements) and transfers out, fired together from
  one batch for more than is on hand, never take the batch below zero, what succeeded is exactly what left it, and the
  ledger's balances follow one another.
* **Error codes**: `stock.insufficient` (with `{itemName, available, requested}`), `stock.batch_expired`,
  `stock.batch_short_expiry`, `stock.expiry_order` (with the batches), `stock.batch_blocked`, `stock.batch_not_found`,
  `stock.wrong_batch`, `stock.invalid_quantity`, `stock.no_lines`, `stock.same_store`, `stock.no_store`,
  `stock.store_ambiguous`, `store.inactive`. Goods receipt: `grn.order_line_mismatch`, `grn.rate_above_order`,
  `grn.no_rate_variance`, `grn.rate_variance_raiser`, `grn.no_order`.
* The ledger (`stock_ledger`) is append-only and is itself the audit trail: who, when, movement type, document
  (`reference_module`, id, number), batch, cost and MRP.

## Services for other modules

### `StockService` (scoped; `HyFib.HealthCare360.Modules.SupplyChain.Services`)

Every movement is **staged in the caller's unit of work**. Call it inside `db.Database.BeginTransactionAsync()`,
because the advisory locks need a transaction; without one it throws `InvalidOperationException`. Then call
`stock.SaveAsync(ct)` and commit, so your document and the stock change commit together. Pharmacy uses it this way.

| Method | Use |
|---|---|
| `GetBatchesAsync(storeId, itemId, includeEmpty)` | Batches in FEFO order (`BatchStock`: available, reserved, expired/blocked flags, days to expiry) |
| `GetAvailableAsync(storeId, itemIds)` | Quantity FEFO could issue now, per item |
| `PlanAsync(storeId, itemId, qty, options)` | FEFO preview, no locks and no changes |
| `IssueAsync(StockIssueRequest)` | Outward movement (Issue, Sale, Dispense, Consumption, TransferOut): scanned batch or FEFO, optional partial, shelf-life rule, optional expiry order of a batch named (`KeepExpiryOrder`, with each line's `LaterBatchReason`), consumes the document's own reservations first → `StockIssueResult` (movements per batch with MRP, cost, GST rate, ledger id, `RequiresRegister`; shortfalls) |
| `ReceiveAsync(StockReceipt, movement, reference, counterpartStoreId)` | Inward (Grn, TransferIn, Opening, Return): tops up the matching batch (same lot, expiry, MRP and supplier) or creates it. A cold-chain item received into a store while an excursion is open on one of its units is held under that excursion; an empty batch whose cold-chain holds are all decided and none keeps it (a discard written off) is no longer held for the stock coming in |
| `ReturnToBatchAsync(batchId, qty, Return/TransferIn, reference, counterpart)` | Put stock back into the batch it came from (held under an open excursion as above) |
| `AdjustBatchAsync(batchId, delta, Adjustment/ExpiryWriteOff, reference)` | Approved correction |
| `TransferAsync(from, to, lines, reference, consumeReservations)` | One-step store-to-store move (same batch/expiry/MRP, supplier, goods receipt and receipt date) |
| `ReserveAsync(...)` / `ReleaseReservationsAsync(module, referenceId, lineId?)` | Set stock aside for a document / release it |
| `ResolveStoreAsync(facilityId, StoreType)` | The facility's single active store of a type (for example the OT store) |
| `ConsumeAsync(StockConsumption)` | Stock used on a patient or in a procedure (see below) |
| `ReverseConsumptionAsync(StockReference)` | Undo a consumption, idempotently |
| `SaveAsync(ct)` · `LockAsync(keys, ct)` | Save with stock-error mapping · take item/store locks explicitly |

`StockReference(Module, Id, Number, Remarks)` is stamped on every ledger row. Use your module's prefix, for example
`"specialtycare.ot"` or `"pharmacy.dispense"`.

### Consuming stock from another module (OT implants and consumables, CSSD, procedure rooms)

`ConsumeAsync(new StockConsumption(storeId, itemId, quantity, reference, batchNumber?, expiryDate?))` books a
`Consumption` movement. With a lot/batch number (as written on the pack), only that lot is used; rows that share
the number (a re-priced MRP, or two expiries) are used FEFO, and `expiryDate` narrows it to one. Without a lot
number, FEFO picks the batch. It never issues part of the quantity: it fails with `stock.batch_not_found`,
`stock.batch_expired`, `stock.batch_blocked` or `stock.insufficient` and stages nothing. `reference.Id` is required:
use the id of your consuming record. Register items (Schedule H1/X, NDPS), such as midazolam or morphine used in
OT, also reach the Pharmacy controlled-drug register through `ControlledStockMoved`. Consumption feeds ABC/FSN
analysis.

`ReverseConsumptionAsync(reference)` returns whatever is still consumed under (module, id) to the original batches,
for example when a wrongly entered OT material is removed. A second call finds nothing outstanding and returns no
movements.

SpecialtyCare uses both for operation theatre materials (`OtClinicalService`, which references SupplyChain). Recording a
material that names a supply item consumes it from the facility's OT store, in the same transaction as its charge;
consignment and patient-supplied items name none and take no stock. Removing the entry reverses the consumption and
withdraws the charge.

### Read helpers (`InventoryQueries`, static)

`Search(term)` (item code, name, generic, brand, barcode), `ItemSummariesAsync(db, ids)` (`ItemSummary`: name,
generic, strength, form, HSN, GST, schedule, controlled/cold-chain, `RequiresRegister`),
`AvailabilityAsync(db, storeId, ids, today)` (`StockAvailability`: on hand, available, nearest expiry, current MRP),
and `ExpiringAsync(db, storeIds, today, days, includeExpired)` (`ExpiringBatch` with value at cost and MRP).

## Events

| Event | Direction | When / use |
|---|---|---|
| `ControlledStockMoved` (domain event, same transaction) | raised | Every ledger row of a register item (Schedule H1/X or `IsControlled`), with ledger id, batch, signed quantity, balance after and reference. Handled by Pharmacy, which writes the controlled-drug register line for movements made outside pharmacy screens (GRN, transfers, adjustments, write-offs, OT consumption) |
| `GoodsReceiptPosted` (Platform contract, same transaction) | raised | A goods receipt posted into stock, with its number and the day its goods were received. Handled by Billing, which sends that day to Tally again when it went already (the purchase is dated by that day) |

The module handles no events from other modules, and publishes no real-time events. Cold-chain alerts go through the
outbox (`supplychain.cold-chain-alert`), so they are sent only once the reading is saved.

## Background job and notifications

`AssetReminderJob` runs only when `PlatformOptions.RunsJobs` is set. It ticks every 30 minutes and runs once a day
after 07:00 IST. It sends holders of `assets.maintenance` in each facility one in-app summary: PM and
calibrations due within 7 days or overdue, and warranties or AMC/CMC contracts lapsing within 30 days (link
`/assets/maintenance`; severity *warning* when anything is overdue). The last run date is kept in the setting
`supplychain.assets.reminders.last_run`, so a restart never sends the same day twice. A breakdown reported with
`assetDown` notifies the same holders immediately. There are no SMS/WhatsApp templates.

`ColdChainJob` (above, *Cold chain*) alerts missed temperature checks and silent loggers every 10 minutes.

## Number series (per facility)

| Series key | Format | Reset |
|---|---|---|
| `supplychain.pr` | `{FAC}PR{YY}{SEQ:6}` | yearly |
| `supplychain.po` | `{FAC}PO{YY}{SEQ:6}` | yearly |
| `supplychain.grn` | `{FAC}GRN{YY}{SEQ:6}` | yearly |
| `supplychain.debit_note` / `supplychain.payable_adjustment` | `{FAC}DN{YY}{SEQ:6}` / `{FAC}VPA{YY}{SEQ:6}` | yearly |
| `supplychain.vendor_payment` | `{FAC}VP{YY}{SEQ:6}` | yearly |
| `supplychain.indent` / `supplychain.issue` | `{FAC}IND{YY}{SEQ:6}` / `{FAC}ISS{YY}{SEQ:6}` | yearly |
| `supplychain.transfer` | `{FAC}STN{YY}{SEQ:6}` | yearly |
| `supplychain.adjustment` / `supplychain.count` | `{FAC}ADJ{YY}{SEQ:6}` / `{FAC}PSC{YY}{SEQ:5}` | yearly |
| `supplychain.asset` | `{FAC}AS{SEQ:6}` (asset tag) | never |
| `supplychain.ticket` | `{FAC}MT{YY}{SEQ:6}` | yearly |

Numbers are taken inside the insert transaction, so they stay gap-free.

## A drug handled less strictly waits for a pharmacist

A drug's class is its schedule, whether it is a controlled (NDPS) drug, and whether it is a high-alert medicine
(`DrugSafetyClass`). An NDPS drug is known by this class, never by its generic name alone: marked controlled or on
Schedule X, every movement of it is in the controlled-drug register and the NDPS accounts cover it, so it is saved only
with its generic name (and a controlled one only on Schedule H, H1 or X, above). On an item already in the master, saving
it **less strict** in any of these ways waits for a second person (`inventory.drug_class`, maker-checker):

* no longer controlled;
* no longer high-alert;
* a lower schedule (X above H1 above H above the rest);
* off the cold chain (any item, a reagent too): its stock would no longer be held when its refrigerator goes out of range,
  so one person could otherwise free stock a temperature excursion may have spoiled. Put on the cold chain, it applies at
  once.

The rest of the item is saved at once, and `PUT /items/{id}` answers 202 with the request (`classChangeReason` is the
reason the approver reads). Until it is approved, the drug keeps its class: its register entries, the witness at the
bedside and the prescription it needs all stay. Someone else who holds `inventory.drug_class.approve` (pharmacists and
hospital administrators by default) approves it in Approvals. The request shows what the change switches off.

While a change waits:

* a save asking for another, still less strict class is refused (409 `inventory.drug_class_waiting`);
* a save asking for the same one, or keeping the current one, saves the rest;
* a stricter class applies at once. The waiting request is then refused when approved (`approval.stale`), because the
  class it would replace has changed.

A request nobody decides before it runs out no longer holds anything: the drug keeps its class, and saving the change
again asks anew.

Made stricter, and on a new item, the class applies at once. `GET /items/{id}` shows the waiting change
(`pendingClass`). The ward's medicine orders copy the class when they are made (inpatient.md), so a change reaches
orders made after it.

## Seed data (`SupplyChainSeeder`, order 150, idempotent by code)

* Every installation: 13 item categories and about 79 items (6-digit HSN, GST mostly 5%, Drugs & Cosmetics
  schedules; tramadol and alprazolam H1 controlled, morphine X controlled, midazolam H1, insulin cold chain; insulins,
  heparin, morphine and midazolam high-alert in a new installation), plus
  stores `CS` Central Store, `OPPH` OP Pharmacy, `IPPH` IP Pharmacy, `ICUS` ICU Store and `OTS` OT Store.
* With `SeedDemoData`: 5 vendors, opening stock through `StockService` (including near-expiry and expired
  batches), and 10 assets with PM plans, contracts, calibrations and one open breakdown ticket.

## Tables (schema `supplychain`)

`item_categories`, `items` (trigram index on name), `stores` (unique facility + code), `vendors`, `stock_batches`
(check constraint above; unique store + item + batch + expiry + MRP + supplier with nulls not distinct, `ux_stock_batches_batch_supplier`; `is_recalled`), `stock_ledger`,
`stock_reservations`, `purchase_requisitions`/`_lines`, `purchase_orders`/`_lines` (`submitted_by_user_ids` and `edited_by_user_ids`, the order's makers besides its creator; an order waiting for approval at the upgrade that added them keeps whoever saved it last, its submitter), `goods_receipts`/`_lines` (unique
vendor + vendor invoice number, filter `status <> 'Cancelled'`), `indents`, `indent_lines`, `indent_issues`,
`indent_issue_lines`, `stock_transfers`/`_lines` (lines carry `received_quantity` when counted short), `store_item_levels`
(unique store + item), `vendor_debit_notes`/`vendor_debit_note_lines`, `vendor_payable_adjustments`, `vendor_payments`/`vendor_payment_allocations`, `vendor_opening_balances`, `stock_adjustments`/`_lines`, `stock_counts`/`_lines` (`counted_by_user_ids`, who entered counts), `assets`
(unique tag), `asset_contracts`, `pm_plans`, `pm_visits`, `maintenance_tickets`, `calibration_records`,
`condemnation_requests`, `cold_storage_units` (unique facility + code), `temperature_readings` (unique unit + time for
logger readings; `while_out_of_use`: taken while the unit was out of use), `cold_chain_excursions` (`stock_moved_out`: what had left the store when it was found in readings sent late; `out_of_use_reason`, `out_of_use_by_user_id`, `out_of_use_by_name`: set when it ended because its unit was taken out of use), `cold_chain_batch_holds` (unique excursion + batch; `spent_at`: when a discard's stock was gone); `cold_storage_units.out_of_use_from` and `out_of_use_until` (when the unit was last taken out of use and put back in use, to the second: readings taken between are kept marked `while_out_of_use` and hold nothing); `stock_batches.cold_chain_hold_reason` (the batch's cold-chain hold, apart from its own `block_reason`). Items carry `ceiling_notification`; goods receipt lines the `ceiling_price`
they were entered under. Precision: quantities (18,3), rates (18,4), percentages (6,2). Enums are stored as text,
so queries that rank by an enum (indent priority, store type) rank explicitly or sort in memory.

## Open items for maintainers

* Please verify the seeded GST rates and HSN headings with the hospital's tax consultant before go-live.
