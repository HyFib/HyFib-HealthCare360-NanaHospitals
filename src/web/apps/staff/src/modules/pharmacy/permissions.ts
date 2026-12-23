/** Server permission names of the Pharmacy module (docs/modules/pharmacy.md). The server checks them again on every call. */
export const PHARMACY_PERMISSIONS = {
  queueRead: 'pharmacy.queue.read',
  dispense: 'pharmacy.dispense',
  sales: 'pharmacy.sales',
  returns: 'pharmacy.returns',
  ipIssue: 'pharmacy.ip.issue',
  ipIndent: 'pharmacy.ip.indent',
  ipRefund: 'pharmacy.ip.refund',
  ipRefundApprove: 'pharmacy.ip.refund.approve',
  registers: 'pharmacy.registers',
  refills: 'pharmacy.refills',
  ndpsCount: 'pharmacy.ndps.count',
  adrReport: 'pharmacy.adr.report',
  adrManage: 'pharmacy.adr.manage',
  camps: 'pharmacy.camps',
  /** Health details, so held as the chart's vital signs are (doctors and nurses). */
  campVisitors: 'pharmacy.camps.visitors',
  /** The pharmacy's own GST registration (hospital administrators by default). */
  gstConfigure: 'pharmacy.gst.configure',
} as const;

/** "Counter staff" in the module doc: stock look-ups and batch lists at the pharmacy counters. */
export const COUNTER_STAFF = [
  PHARMACY_PERMISSIONS.queueRead,
  PHARMACY_PERMISSIONS.dispense,
  PHARMACY_PERMISSIONS.sales,
  PHARMACY_PERMISSIONS.ipIssue,
] as const;

/** Readers of the e-prescription queue. */
export const QUEUE_READERS = [
  PHARMACY_PERMISSIONS.queueRead,
  PHARMACY_PERMISSIONS.dispense,
  PHARMACY_PERMISSIONS.ipIssue,
] as const;

/** Readers of ward indents and IP issues. */
export const IP_READERS = [PHARMACY_PERMISSIONS.ipIssue, PHARMACY_PERMISSIONS.ipIndent] as const;

/** Readers of invoices (sales list, detail, returns). */
export const SALE_READERS = [PHARMACY_PERMISSIONS.sales, PHARMACY_PERMISSIONS.returns] as const;

/**
 * Billing's permission to approve refunds (accountants and hospital administrators by default): it approves the
 * pharmacy's cancellations and the returns that pay money out or write stock off, as it approves every other refund.
 */
export const REFUNDS_APPROVE = 'billing.refunds.approve';
