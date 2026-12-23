/**
 * Billing enums exactly as the server sends them (strings), with the plain words shown to staff. Pure module: no
 * React, no API client, so calculators, print templates and tests can use it.
 */

export const BILL_TYPES = ['OutPatient', 'InPatient'] as const;
export type BillType = (typeof BILL_TYPES)[number];
export const BILL_TYPE_LABEL: Record<BillType, string> = { OutPatient: 'OP', InPatient: 'IP' };

/** Which of a visit's services an OP bill holds: the consultation's, the investigations' or all of them on one bill. */
export const OP_BILL_KINDS = ['Whole', 'Consultation', 'Investigation'] as const;
export type OpBillKind = (typeof OP_BILL_KINDS)[number];
export const OP_BILL_KIND_LABEL: Record<OpBillKind, string> = {
  Whole: 'OP bill',
  Consultation: 'Consultation bill',
  Investigation: 'Investigation bill',
};

/** "OP · Investigation", "IP": a bill's type in a list. */
export function billTypeLabel(bill: { type: BillType; opKind?: OpBillKind }): string {
  const kind = bill.type === 'OutPatient' && bill.opKind && bill.opKind !== 'Whole' ? ` · ${bill.opKind}` : '';
  return `${BILL_TYPE_LABEL[bill.type]}${kind}`;
}

/** "Bill NHOB260000123", "Draft investigation bill": a bill's name at the top of its page. */
export function billHeading(bill: { billNumber: string | null; type: BillType; opKind?: OpBillKind }): string {
  if (bill.billNumber) {
    return `Bill ${bill.billNumber}`;
  }
  return bill.type === 'OutPatient' && bill.opKind && bill.opKind !== 'Whole'
    ? `Draft ${OP_BILL_KIND_LABEL[bill.opKind].toLowerCase()}`
    : 'Draft bill';
}

export const BILL_STATUSES = ['Draft', 'Finalized', 'PartiallyPaid', 'Paid', 'Cancelled', 'Refunded'] as const;
export type BillStatus = (typeof BILL_STATUSES)[number];
export const BILL_STATUS_LABEL: Record<BillStatus, string> = {
  Draft: 'Draft',
  Finalized: 'Unpaid',
  PartiallyPaid: 'Partly paid',
  Paid: 'Paid',
  Cancelled: 'Cancelled',
  Refunded: 'Cancelled, refunded',
};

export const CHARGE_STATUSES = ['Unbilled', 'Billed', 'Cancelled'] as const;
export type ChargeStatus = (typeof CHARGE_STATUSES)[number];

export const SERVICE_CATEGORIES = [
  'Registration',
  'Consultation',
  'Laboratory',
  'Radiology',
  'Cardiology',
  'Procedure',
  'Surgery',
  'BedCharge',
  'Nursing',
  'DoctorVisit',
  'Package',
  'HealthCheckup',
  'Physiotherapy',
  'Dialysis',
  'Dietary',
  'BloodBank',
  'Ambulance',
  'Consumable',
  'Miscellaneous',
] as const;
export type ServiceCategory = (typeof SERVICE_CATEGORIES)[number];
export const SERVICE_CATEGORY_LABEL: Record<ServiceCategory, string> = {
  Registration: 'Registration',
  Consultation: 'Consultation',
  Laboratory: 'Laboratory',
  Radiology: 'Radiology / imaging',
  Cardiology: 'Cardiology',
  Procedure: 'Procedure',
  Surgery: 'Surgery / OT',
  BedCharge: 'Room / bed',
  Nursing: 'Nursing',
  DoctorVisit: 'Doctor visit',
  Package: 'Package',
  HealthCheckup: 'Health check-up',
  Physiotherapy: 'Physiotherapy',
  Dialysis: 'Dialysis',
  Dietary: 'Diet / food',
  BloodBank: 'Blood bank',
  Ambulance: 'Ambulance',
  Consumable: 'Medicines / consumables',
  Miscellaneous: 'Other',
};

export const PAYMENT_MODES = [
  'Cash',
  'Card',
  'Upi',
  'NetBanking',
  'Cheque',
  'PaymentGateway',
  'Insurance',
  'Wallet',
  'Advance',
] as const;
export type PaymentMode = (typeof PAYMENT_MODES)[number];
export const PAYMENT_MODE_LABEL: Record<PaymentMode, string> = {
  Cash: 'Cash',
  Card: 'Card',
  Upi: 'UPI',
  NetBanking: 'Bank transfer',
  Cheque: 'Cheque',
  PaymentGateway: 'Online payment',
  Insurance: 'Insurance settlement',
  Wallet: 'Wallet',
  Advance: 'Advance adjusted',
};

/**
 * Modes whose money a receipt reversal can take back as never received. Cash was counted when the shift closed (a
 * shortfall is the shift's); an advance adjusted or an insurer's settlement took no money from the patient.
 */
export const REVERSIBLE_MODES: ReadonlySet<PaymentMode> = new Set<PaymentMode>([
  'Card',
  'Upi',
  'NetBanking',
  'Cheque',
  'PaymentGateway',
  'Wallet',
]);

/**
 * Why money recorded as received or paid out did not move: the reasons a cashier chooses. `Chargeback` comes only from a
 * chargeback case whose loss was accepted, so it is not offered.
 */
export const REVERSAL_REASONS = ['ChequeReturned', 'NotSettled', 'TrainingSimulator', 'Other'] as const;
export type ReversalReason = (typeof REVERSAL_REASONS)[number] | 'Chargeback';

/** Why a receipt's money did not arrive. */
export const RECEIPT_REVERSAL_REASON_LABEL: Record<ReversalReason, string> = {
  ChequeReturned: 'The bank returned the cheque unpaid',
  NotSettled: 'The card, UPI, transfer or online payment never reached the bank',
  TrainingSimulator: 'A training simulator recorded it: nothing was paid',
  Other: 'Another reason (say it below)',
  Chargeback: "The patient's bank took it back through a chargeback",
};

/** Why a refund recorded as paid out did not reach the patient. */
export const REFUND_REVERSAL_REASON_LABEL: Record<ReversalReason, string> = {
  ChequeReturned: 'The cheque was stopped or never presented',
  NotSettled: 'The transfer, card reversal or online refund failed',
  TrainingSimulator: 'A training simulator recorded it: nothing was paid back',
  Other: 'Another reason (say it below)',
  Chargeback: "The patient's bank took it back through a chargeback",
};

/** Modes a cashier may key in at the counter (advances, insurance and gateway payments are recorded by the system). */
export const COUNTER_PAYMENT_MODES = [
  'Cash',
  'Card',
  'Upi',
  'NetBanking',
  'Cheque',
  'Wallet',
] as const satisfies readonly PaymentMode[];
export type CounterPaymentMode = (typeof COUNTER_PAYMENT_MODES)[number];

/** Ways money can be returned to a patient (PayRefundRequest). */
export const REFUND_PAYOUT_MODES = [
  'Cash',
  'Card',
  'Upi',
  'NetBanking',
  'Cheque',
  'PaymentGateway',
] as const satisfies readonly PaymentMode[];
export const REFUND_PAYOUT_MODE_LABEL: Record<(typeof REFUND_PAYOUT_MODES)[number], string> = {
  Cash: 'Cash from the counter',
  Card: 'Card reversal',
  Upi: 'UPI transfer',
  NetBanking: 'Bank transfer (NEFT/IMPS)',
  Cheque: 'Cheque',
  PaymentGateway: 'Reverse the online payment',
};

/** "Cash + Upi" (receipt mode summary from the server) → "Cash + UPI". */
export function modeSummaryLabel(summary: string | null | undefined): string {
  if (!summary) {
    return '—';
  }
  return summary
    .split('+')
    .map((part) => part.trim())
    .map((mode) => (mode in PAYMENT_MODE_LABEL ? PAYMENT_MODE_LABEL[mode as PaymentMode] : mode))
    .join(' + ');
}

export const RECEIPT_PURPOSES = ['BillPayment', 'Deposit', 'PayerSettlement', 'Advance'] as const;
export type ReceiptPurpose = (typeof RECEIPT_PURPOSES)[number];
export const RECEIPT_PURPOSE_LABEL: Record<ReceiptPurpose, string> = {
  BillPayment: 'Bill payment',
  Deposit: 'IP advance',
  PayerSettlement: 'Insurer settlement',
  Advance: 'Patient advance',
};

export const RECEIPT_SOURCES = [
  'Counter',
  'PosTerminal',
  'PaymentGateway',
  'InsuranceDesk',
  'DepositAdjustment',
] as const;
export type ReceiptSource = (typeof RECEIPT_SOURCES)[number];
export const RECEIPT_SOURCE_LABEL: Record<ReceiptSource, string> = {
  Counter: 'Counter',
  PosTerminal: 'Card/UPI terminal',
  PaymentGateway: 'Online',
  InsuranceDesk: 'Insurance desk',
  DepositAdjustment: 'Advance adjustment',
};

export const REFUND_STATUSES = ['Requested', 'Approved', 'Rejected', 'Paid'] as const;
export type RefundStatus = (typeof REFUND_STATUSES)[number];
export const REFUND_STATUS_LABEL: Record<RefundStatus, string> = {
  Requested: 'Awaiting approval',
  Approved: 'Approved, to pay',
  Rejected: 'Rejected',
  Paid: 'Paid',
};

export const REFUND_PURPOSES = ['Bill', 'Deposit', 'Advance'] as const;
export type RefundPurpose = (typeof REFUND_PURPOSES)[number];
export const REFUND_PURPOSE_LABEL: Record<RefundPurpose, string> = {
  Bill: 'Bill refund',
  Deposit: 'Unused IP advance',
  Advance: 'Unused patient advance',
};

/** The kinds of note the desk asks for by hand. */
export const CREDIT_NOTE_KINDS = ['CreditNote', 'WriteOff', 'PayerShare'] as const;
/** A note's kind; a payer's credit note for returns comes of crediting the returns on the bill, not of asking by hand. */
export type CreditNoteKind = (typeof CREDIT_NOTE_KINDS)[number] | 'PayerReturn';
export const CREDIT_NOTE_KIND_LABEL: Record<CreditNoteKind, string> = {
  CreditNote: 'Credit note',
  WriteOff: 'Write-off (bad debt)',
  PayerShare: "Payer credit note (the payer's disallowed share)",
  PayerReturn: "Payer credit note (the payer's share of returns)",
};

export const DISCOUNT_APPROVAL_STATUSES = ['Pending', 'Approved', 'Rejected', 'Withdrawn'] as const;
export type DiscountApprovalStatus = (typeof DISCOUNT_APPROVAL_STATUSES)[number];
export const DISCOUNT_APPROVAL_STATUS_LABEL: Record<DiscountApprovalStatus, string> = {
  Pending: 'Awaiting decision',
  Approved: 'Approved',
  Rejected: 'Rejected',
  Withdrawn: 'Withdrawn',
};

export const SHIFT_STATUSES = ['Open', 'Closed'] as const;
export type ShiftStatus = (typeof SHIFT_STATUSES)[number];

/** Which bills a package can price (MB-02): an admission's final bill, an OP bill, or either. */
export const PACKAGE_USES = ['InPatient', 'OutPatient', 'Both'] as const;
export type PackageUse = (typeof PACKAGE_USES)[number];
export const PACKAGE_USE_LABEL: Record<PackageUse, string> = {
  InPatient: 'Admissions',
  OutPatient: 'Out-patient visits',
  Both: 'Admissions and out-patient visits',
};

export const PRICE_SOURCES = ['BasePrice', 'TariffPlan', 'Override', 'FreeFollowUp'] as const;
export type PriceSource = (typeof PRICE_SOURCES)[number];
export const PRICE_SOURCE_LABEL: Record<PriceSource, string> = {
  BasePrice: 'Standard price',
  TariffPlan: 'Tariff price',
  Override: 'Special price',
  FreeFollowUp: 'Free follow-up',
};

// Moved next to the shared terminal status display; re-exported so existing imports keep working.
export { POS_STATUSES, POS_STATUS_LABEL, type PosTransactionStatus } from '@/lib/terminal/labels';

export const GATEWAY_ORDER_STATUSES = ['Created', 'Paid', 'Failed', 'Expired', 'Cancelled'] as const;
export type GatewayOrderStatus = (typeof GATEWAY_ORDER_STATUSES)[number];
export const GATEWAY_ORDER_STATUS_LABEL: Record<GatewayOrderStatus, string> = {
  Created: 'Waiting for payment',
  Paid: 'Paid',
  Failed: 'Failed',
  Expired: 'Expired',
  Cancelled: 'Cancelled',
};
export type GatewayOrderKind = 'CheckoutOrder' | 'PaymentLink';
export type PaymentChannel = 'Staff' | 'Portal';

export const IP_ACCOUNT_STATUSES = ['Open', 'DischargeInitiated', 'Discharged', 'Closed', 'Cancelled'] as const;
export type IpAccountStatus = (typeof IP_ACCOUNT_STATUSES)[number];
export const IP_ACCOUNT_STATUS_LABEL: Record<IpAccountStatus, string> = {
  Open: 'In hospital',
  DischargeInitiated: 'Discharge in progress',
  Discharged: 'Discharged, dues open',
  Closed: 'Settled',
  Cancelled: 'Admission cancelled',
};

/** What a stay's provisional bill is sent to the insurer or TPA for (G11). */
export const PROVISIONAL_BILL_PURPOSES = ['Enhancement', 'FinalAuthorisation', 'QueryReply'] as const;
export type ProvisionalBillPurpose = (typeof PROVISIONAL_BILL_PURPOSES)[number];
export const PROVISIONAL_BILL_PURPOSE_LABEL: Record<ProvisionalBillPurpose, string> = {
  Enhancement: 'Enhancement',
  FinalAuthorisation: 'Final authorisation',
  QueryReply: 'Reply to a query',
};

export const TARIFF_TYPES = ['General', 'Corporate', 'Insurance', 'GovernmentScheme', 'Staff'] as const;
export type TariffType = (typeof TARIFF_TYPES)[number];
export const TARIFF_TYPE_LABEL: Record<TariffType, string> = {
  General: 'General (walk-in)',
  Corporate: 'Corporate',
  Insurance: 'Insurance',
  GovernmentScheme: 'Government scheme',
  Staff: 'Staff',
};

export const TALLY_EXPORT_STATUSES = ['Queued', 'Posted', 'NotConfigured', 'Failed', 'Imported'] as const;
export type TallyExportStatus = (typeof TALLY_EXPORT_STATUSES)[number];
export const TALLY_EXPORT_STATUS_LABEL: Record<TallyExportStatus, string> = {
  Queued: 'Waiting to post',
  Posted: 'Posted to Tally',
  NotConfigured: 'Waiting for file import',
  Failed: 'Failed',
  Imported: 'Imported from file',
};

export const PAYER_TYPES = ['Self', 'Insurance', 'Corporate', 'GovernmentScheme', 'Staff', 'Charity'] as const;
export type PayerTypeValue = (typeof PAYER_TYPES)[number];
export const PAYER_TYPE_LABEL: Record<PayerTypeValue, string> = {
  Self: 'Self pay',
  Insurance: 'Insurance',
  Corporate: 'Corporate',
  GovernmentScheme: 'Government scheme',
  Staff: 'Staff',
  Charity: 'Charity',
};

/** Payer types whose bills are split with a third party (BillPayerTerms.HasPayer). */
export function isThirdPartyPayer(payerType: string, payerId: string | null | undefined): boolean {
  return (
    Boolean(payerId) && (payerType === 'Insurance' || payerType === 'Corporate' || payerType === 'GovernmentScheme')
  );
}

export function labelOf<T extends string>(labels: Record<T, string>, value: T | null | undefined): string {
  return value ? (labels[value] ?? value) : '—';
}

export function optionsOf<T extends string>(
  values: readonly T[],
  labels: Record<T, string>,
): { value: T; label: string }[] {
  return values.map((value) => ({ value, label: labels[value] }));
}
