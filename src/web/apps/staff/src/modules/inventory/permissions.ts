/** Server permission names of the SupplyChain module (docs/modules/supplychain.md). The server checks them again on every call. */
export const SUPPLY_PERMISSIONS = {
  itemsManage: 'inventory.items.manage',
  stockRead: 'inventory.stock.read',
  indentsRaise: 'inventory.indents.raise',
  /** Decide an indent: approve or reject it. Nothing is issued before. */
  indentsApprove: 'inventory.indents.approve',
  indentsIssue: 'inventory.indents.issue',
  transfers: 'inventory.transfers',
  adjustmentsApprove: 'inventory.adjustments.approve',
  counts: 'inventory.counts',
  purchaseManage: 'purchase.manage',
  purchaseApprove: 'purchase.approve',
  grnReceive: 'purchase.grn.receive',
  /** Make purchase entries for the pharmacy: convert a purchase order or enter a supplier's bill (the Pharmacy menu). */
  purchaseEntry: 'purchase.entry',
  /** Record payments to suppliers against purchase invoices, and set suppliers' opening balances. */
  paymentsManage: 'purchase.payments.manage',
  /** Checks a goods receipt against the supplier's invoice and posts it into stock (never one's own). */
  grnApprove: 'purchase.grn.approve',
  /** Record refrigerator and freezer temperatures and the action taken on an excursion. */
  coldChainRecord: 'inventory.cold_chain.record',
  /** Set up refrigerators and freezers, their allowed range and their data loggers. */
  coldChainManage: 'inventory.cold_chain.manage',
  assetsRead: 'assets.read',
  assetsManage: 'assets.manage',
  assetsMaintenance: 'assets.maintenance',
} as const;

const S = SUPPLY_PERMISSIONS;

/** Item master, categories and store look-ups. */
export const CATALOG_READERS = [
  S.itemsManage,
  S.stockRead,
  S.indentsRaise,
  S.indentsApprove,
  S.indentsIssue,
  S.transfers,
  S.counts,
  S.purchaseManage,
  S.grnReceive,
  S.purchaseEntry,
] as const;

/** Store list (catalog readers plus adjustment approvers). */
export const STORE_READERS = [...CATALOG_READERS, S.adjustmentsApprove] as const;

/** Batch lists and reservations. */
export const BATCH_READERS = [
  S.stockRead,
  S.indentsIssue,
  S.transfers,
  S.counts,
  S.grnReceive,
  S.adjustmentsApprove,
] as const;

export const INDENT_READERS = [S.indentsRaise, S.indentsApprove, S.indentsIssue, S.stockRead] as const;
export const TRANSFER_READERS = [S.transfers, S.stockRead] as const;
export const ADJUSTMENT_READERS = [S.counts, S.adjustmentsApprove, S.stockRead] as const;
export const REPORT_READERS = [S.stockRead, S.purchaseManage] as const;

/** The Vendors menu link. Whoever holds only `purchaseEntry` picks a vendor on the entry form, and has no vendor list. */
export const VENDOR_READERS = [
  S.purchaseManage,
  S.purchaseApprove,
  S.grnReceive,
  S.grnApprove,
  S.assetsManage,
  S.assetsMaintenance,
  S.paymentsManage,
] as const;
export const PURCHASE_READERS = [S.purchaseManage, S.purchaseApprove, S.grnReceive, S.grnApprove] as const;
/** Whoever enters a supplier's bill as a goods receipt: the store, and the pharmacist for the pharmacy. */
export const RECEIPT_MAKERS = [S.grnReceive, S.purchaseEntry] as const;
/** Payments made to suppliers. */
export const PAYMENT_READERS = [S.paymentsManage, S.purchaseManage, S.purchaseApprove] as const;
export const COLD_CHAIN_READERS = [S.coldChainRecord, S.coldChainManage, S.stockRead] as const;
export const ASSET_READERS = [S.assetsRead, S.assetsManage, S.assetsMaintenance] as const;
