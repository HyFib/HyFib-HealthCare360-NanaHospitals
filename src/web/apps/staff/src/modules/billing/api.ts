import type { PagedResult, PayerType } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { DiscountAuthority } from './billTotals';
import type { EInvoiceStamp, MissingIrn } from './einvoiceApi';
import type {
  BillStatus,
  BillType,
  ChargeStatus,
  CreditNoteKind,
  DiscountApprovalStatus,
  GatewayOrderKind,
  GatewayOrderStatus,
  OpBillKind,
  PaymentChannel,
  PaymentMode,
  PosTransactionStatus,
  PriceSource,
  ReceiptPurpose,
  ReceiptSource,
  RefundPurpose,
  RefundStatus,
  ReversalReason,
  ServiceCategory,
  ShiftStatus,
} from './labels';
import type { BillHead } from './ipApi';
import type { PaymentLineInput } from './paymentRules';

/*
 * Billing API (src/server/Modules/HyFib.HealthCare360.Modules.Billing/Features). Types mirror the C# records in
 * camelCase; enums are strings, money is a number in rupees, DateOnly is "yyyy-MM-dd".
 */

// ------------------------------------------------------------------ bills

export interface BillListItem {
  id: string;
  billNumber: string | null;
  type: BillType;
  isFinalBill: boolean;
  status: BillStatus;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  visitId: string | null;
  admissionId: string | null;
  payerType: PayerType;
  payerId: string | null;
  payerName: string | null;
  netAmount: number;
  patientAmount: number;
  payerAmount: number;
  paidAmount: number;
  dueAmount: number;
  createdAt: string;
  finalizedAt: string | null;
  opKind?: OpBillKind;
}

/** Another OP bill of the same visit; without a visit, the patient's other open draft. */
export interface VisitBillDto {
  id: string;
  billNumber: string | null;
  opKind: OpBillKind;
  status: BillStatus;
  services: number;
  patientAmount: number;
  dueAmount: number;
}

export interface BillLineDto {
  id: string;
  chargeId: string;
  serviceItemId: string;
  serviceCode: string;
  description: string;
  category: ServiceCategory;
  sacCode: string | null;
  quantity: number;
  unitPrice: number;
  grossAmount: number;
  packageCoveredAmount: number;
  tariffDiscountAmount: number;
  lineDiscountAmount: number;
  billDiscountShare: number;
  taxRate: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  /** IGST instead of CGST and SGST when the bill's place of supply is another state. */
  igstAmount: number;
  netAmount: number;
  isDiscountAllowed: boolean;
  isPayerPayable: boolean;
  practitionerId: string | null;
  practitionerName: string | null;
  departmentId: string | null;
  serviceDate: string;
  isReturn: boolean;
  /** An implant's or another device's bill details (NPPA); null for a service. */
  device?: DeviceDetails | null;
  /** The head a bill of a stay lists the service under; none on an OP bill. */
  head?: BillHead | null;
}

/**
 * A medical device on a bill, as NPPA asks a hospital to bill a coronary stent or a knee implant: its brand, its
 * manufacturer or importer, its specification, the batch and serial number of the pack used, the MRP on that pack and,
 * for a price-controlled implant, the NPPA ceiling price a unit is never charged above.
 */
export interface DeviceDetails {
  brand: string | null;
  manufacturer: string | null;
  specification: string | null;
  batch: string | null;
  serial: string | null;
  mrp: number | null;
  ceilingPrice: number | null;
}

export interface ReceiptSummary {
  id: string;
  receiptNumber: string;
  purpose: ReceiptPurpose;
  amount: number;
  modes: string;
  receivedAt: string;
  /** What reversals took back as money not received. */
  reversedAmount?: number;
}

export interface RefundSummary {
  id: string;
  refundNumber: string;
  amount: number;
  status: RefundStatus;
  mode: PaymentMode | null;
  requestedAt: string;
  paidAt: string | null;
}

/** Mirrors `DebitNoteParty`: who a debit note charges. */
export type DebitNoteParty = 'Patient' | 'Payer';

export interface DebitNoteLineDto {
  billLineId: string;
  description: string;
  sacCode: string | null;
  gstRate: number;
  amount: number;
  taxableAmount: number;
  cgst: number;
  sgst: number;
  igst: number;
}

/** A debit note (supplementary invoice) on a bill: the value and GST it added to each service. */
export interface DebitNoteDto {
  id: string;
  number: string;
  party: DebitNoteParty;
  amount: number;
  taxableAmount: number;
  gstAmount: number;
  reason: string;
  issuedAt: string;
  issuedByName: string | null;
  requestedByName: string | null;
  lines: DebitNoteLineDto[];
  eInvoice?: EInvoiceStamp | null;
}

/** A return waiting to be credited on the bill that charged it: its value as charged, GST included. */
export interface ReturnToCreditDto {
  chargeId: string;
  description: string;
  quantity: number;
  amount: number;
  serviceDate: string;
}

export interface CreditNoteDto {
  id: string;
  number: string;
  kind: CreditNoteKind;
  amount: number;
  reason: string;
  issuedAt: string;
  issuedByName: string | null;
  /** Who asked for it; `issuedByName` approved and issued it. Empty on notes issued before the approval step. */
  requestedByName: string | null;
  /** The credited value less the GST it takes back; the amount itself when it takes back none. */
  taxableAmount: number;
  /** The GST it takes back from the services it corrects (CGST Act s.34); 0 on a write-off. */
  gstAmount: number;
  /** Issued after the bill's GST could be reduced (s.34(2)): it lowers the amount, not the GST. */
  gstTimeBarred: boolean;
  /** The services it corrects; empty on a write-off and on notes issued before services were named. */
  lines: CreditNoteLineDto[] | null;
  /** The IRN the e-invoice portal gave it (a `CRN`), when it has one. */
  eInvoice: EInvoiceStamp | null;
}

export interface CreditNoteLineDto {
  billLineId: string;
  description: string;
  sacCode: string | null;
  gstRate: number;
  /** What it takes off the service, GST included. */
  amount: number;
  taxableAmount: number;
  cgst: number;
  sgst: number;
  igst: number;
}

/** What a credit note takes off one service of the bill, GST included. */
export interface CreditNoteLineRequest {
  billLineId: string;
  amount: number;
}

export interface DiscountApprovalDto {
  id: string;
  billId: string;
  billNumber: string | null;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  requestedAmount: number;
  discountBase: number;
  billDiscountPercent: number | null;
  billDiscountAmount: number | null;
  reason: string;
  status: DiscountApprovalStatus;
  requestedByName: string | null;
  requestedAt: string;
  decidedBy: string | null;
  decidedAt: string | null;
  remarks: string | null;
}

/**
 * The package a bill is priced at (MB-02): an OP bill's own, or the IP account's on a final bill. `price` is the package
 * line as billed, `actuals` the other services at their full amount, of which the package `covered` part and
 * `beyondPackage` is billed as usual.
 */
export interface BillPackageSummary {
  packageId: string;
  code: string;
  name: string;
  price: number;
  actuals: number;
  covered: number;
  beyondPackage: number;
}

export interface BillDetail {
  id: string;
  billNumber: string | null;
  type: BillType;
  isFinalBill: boolean;
  status: BillStatus;
  facilityId: string;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  visitId: string | null;
  admissionId: string | null;
  ipAccountId: string | null;
  payerType: PayerType;
  payerId: string | null;
  payerName: string | null;
  tariffPlanId: string | null;
  tariffPlanName: string | null;
  policyId: string | null;
  preAuthorizationId: string | null;
  coPayPercent: number;
  payerCoverageLimit: number | null;
  billDiscountPercent: number | null;
  billDiscountValue: number | null;
  discountReason: string | null;
  approvedDiscountAmount: number;
  grossAmount: number;
  packageCoveredAmount: number;
  tariffDiscountAmount: number;
  lineDiscountAmount: number;
  billDiscountAmount: number;
  discountAmount: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
  /** GST state code of the place of supply: the payer's registered state, else the facility's. */
  placeOfSupply: string | null;
  /** The place of supply is another state, so GST is IGST (even while the bill's tax is zero). */
  isInterState: boolean;
  taxAmount: number;
  roundOffAmount: number;
  netAmount: number;
  payerAmount: number;
  patientAmount: number;
  coPayAmount: number;
  nonPayableAmount: number;
  paidAmount: number;
  refundedAmount: number;
  creditAmount: number;
  dueAmount: number;
  refundableAmount: number;
  payerSettledAmount: number;
  payerDisallowedAmount: number;
  isTaxInvoice: boolean;
  createdAt: string;
  finalizedAt: string | null;
  cancelledAt: string | null;
  cancelReason: string | null;
  notes: string | null;
  lines: BillLineDto[];
  receipts: ReceiptSummary[];
  refunds: RefundSummary[];
  creditNotes: CreditNoteDto[];
  pendingDiscount: DiscountApprovalDto | null;
  package: BillPackageSummary | null;
  version: number;
  /** The IRN the e-invoice portal gave this B2B tax invoice, printed with its signed QR code. */
  eInvoice?: EInvoiceStamp | null;
  /** Set when the bill is due an IRN and has none: its prints say it is not a valid tax invoice for the buyer. */
  missingIrn?: MissingIrn | null;
  /** The OPD number the bill prints beside the UHID; none on a bill of a stay. */
  visitNumber?: string | null;
  /** The IPD number a bill of a stay prints beside the UHID. */
  admissionNumber?: string | null;
  /** On an OP bill, which of the visit's services it holds. */
  opKind?: OpBillKind;
  /** The visit's other OP bills that stand, the oldest first. */
  visitBills?: VisitBillDto[] | null;
  /**
   * Returns that came back after the bill was finalized and wait to be credited on it: a payer or a package shared the
   * bill, so they go on no other bill, where the patient would be refunded what the payer or the package paid.
   */
  returnsToCredit?: ReturnToCreditDto[] | null;
  /**
   * Why the bill is free of cost by law: the law and the MLC entry (the victim of a sexual offence or an acid attack,
   * BNSS 2023 s.397), never the offence. Every line comes to nothing and nothing is collected.
   */
  freeTreatmentReason?: string | null;
  /** What the services would have cost, had the treatment not been free. */
  freeTreatmentAmount?: number;
  debitNotes?: DebitNoteDto[] | null;
  /** What debit notes added to the patient's share and to the payer's, GST included. */
  debitAmount?: number;
  payerDebitAmount?: number;
  /** A paper bill entered after its month's GSTR-1 was filed: it is not in that return; amend it in the next one. */
  gstFilingWarning?: string | null;
}

export interface CreateBillRequest {
  visitId: string | null;
  patientId: string | null;
  chargeIds: string[] | null;
}

export interface AddBillLineRequest {
  serviceItemId: string;
  quantity: number;
  unitPrice: number | null;
  description: string | null;
  practitionerId: string | null;
  departmentId: string | null;
  version: number;
}

export interface LineDiscountInput {
  lineId: string;
  percent: number | null;
  amount: number | null;
}

export interface ApplyDiscountRequest {
  billDiscountPercent: number | null;
  billDiscountAmount: number | null;
  lineDiscounts: LineDiscountInput[] | null;
  reason: string;
  version: number;
}

export interface DiscountOutcome {
  applied: boolean;
  approvalId: string | null;
  requestedDiscount: number;
  allowedWithoutApproval: number;
}

export interface DiscountLimitDto {
  id: string;
  userId: string;
  userName: string | null;
  maxPercent: number;
  maxAmount: number | null;
  notes: string | null;
  version: number;
}

/**
 * A user's discount limit raised (or removed, so a higher default applies) that waits for another approver
 * (billing.discount_limit): never the one who asked, nor the user whose limit it is. `askedByYou`: the reader's own.
 */
export interface PendingDiscountLimitDto {
  approvalId: string;
  userId: string;
  userName: string | null;
  before: string;
  asked: string;
  requestedBy: string;
  requestedAt: string;
  askedByYou: boolean;
}

export interface SaveDiscountLimitRequest {
  userId: string;
  maxPercent: number;
  maxAmount: number | null;
  notes: string | null;
  /** The limit as it was shown; none for a user without one. A limit changed or set meanwhile is not overwritten (REL-04). */
  version?: number;
}

export interface BillFilters {
  from?: string;
  to?: string;
  type?: BillType;
  status?: BillStatus;
  patientId?: string;
  visitId?: string;
  admissionId?: string;
  payerId?: string;
  withDueOnly?: boolean;
  search?: string;
  sort?: 'createdAt' | 'finalizedAt' | 'billNumber' | 'netAmount' | 'dueAmount';
  desc?: boolean;
  page?: number;
  pageSize?: number;
}

// ------------------------------------------------------------------ charges

export interface ChargeDto {
  id: string;
  patientId: string;
  visitId: string | null;
  admissionId: string | null;
  serviceItemId: string;
  serviceCode: string;
  description: string;
  category: ServiceCategory;
  quantity: number;
  unitPrice: number;
  grossAmount: number;
  discountAmount: number;
  taxAmount: number;
  netAmount: number;
  priceSource: PriceSource;
  sourceModule: string;
  sourceReference: string;
  practitionerId: string | null;
  practitionerName: string | null;
  departmentId: string | null;
  serviceDate: string;
  status: ChargeStatus;
  billId: string | null;
  cancelReason: string | null;
  /**
   * Cancelling it at the desk waits for someone else who approves discounts: an OT, procedure, implant or bed-day charge,
   * or one above the hospital's amount (`billing.chargeCancel.approvalAbove`).
   */
  cancelNeedsApproval?: boolean;
  /** When its cancellation was asked for, while that waits for approval. */
  cancellationAskedAt?: string | null;
}

/**
 * A service charged by hand at the billing desk (source `billing.manual`), e.g. a procedure that was not ordered
 * electronically. `unitPrice` only for a service whose price is editable (else 422 on `unitPrice`); none takes the
 * tariff price. `serviceDate` defaults to now and cannot be in the future.
 */
export interface PostChargeRequest {
  patientId: string;
  visitId: string | null;
  admissionId: string | null;
  serviceItemId: string;
  quantity: number;
  unitPrice: number | null;
  description: string | null;
  practitionerId: string | null;
  departmentId: string | null;
  serviceDate: string | null;
}

// ------------------------------------------------------------------ receipts, dues, advances, refunds

export interface ReceiptPaymentDto {
  /** The payment line, to name in a reversal. */
  id?: string;
  mode: PaymentMode;
  amount: number;
  reference: string | null;
  cardLast4: string | null;
  cardNetwork: string | null;
  chequeNumber: string | null;
  chequeBank: string | null;
  chequeDate: string | null;
  /** What reversals took back from it as money not received. */
  reversed?: number;
}

/**
 * Money a receipt recorded that did not arrive. `causedById`: an advance adjustment undone because the advance's money
 * did not arrive, by that reversal.
 */
export interface ReceiptReversalDto {
  id: string;
  number: string;
  amount: number;
  reason: ReversalReason;
  note: string;
  requestedByName: string | null;
  approvedByName: string | null;
  reversedAt: string;
  causedById: string | null;
}

/** A refund recorded as paid out that did not reach the patient. */
export interface RefundReversalDto {
  id: string;
  number: string;
  amount: number;
  reason: ReversalReason;
  note: string;
  requestedByName: string | null;
  approvedByName: string | null;
  reversedAt: string;
}

export interface ReceiptDto {
  id: string;
  receiptNumber: string;
  purpose: ReceiptPurpose;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  billId: string | null;
  billNumber: string | null;
  ipAccountId: string | null;
  amount: number;
  source: ReceiptSource;
  counter: string | null;
  receivedByName: string | null;
  receivedAt: string;
  notes: string | null;
  payments: ReceiptPaymentDto[];
  reversals?: ReceiptReversalDto[] | null;
  reversedAmount?: number;
  /** The IPD number of the stay the money was taken for. */
  admissionNumber?: string | null;
  /** An IP advance: the surgery's approximate cost, as told when it was taken. */
  surgeryEstimate?: number | null;
  /** An IP advance: what the family had paid in advances for the stay, this one included. */
  advancesPaid?: number | null;
}

export interface ReceiptListItem {
  id: string;
  receiptNumber: string;
  purpose: ReceiptPurpose;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  billId: string | null;
  amount: number;
  modes: string;
  counter: string | null;
  receivedByName: string | null;
  receivedAt: string;
  reversedAmount?: number;
}

export interface ReceiptFilters {
  from?: string;
  to?: string;
  patientId?: string;
  billId?: string;
  ipAccountId?: string;
  purpose?: ReceiptPurpose;
  counter?: string;
  search?: string;
  page?: number;
  pageSize?: number;
}

export interface CollectPaymentRequest {
  billId: string;
  payments: PaymentLineInput[];
  notes: string | null;
}

export interface CollectDepositRequest {
  payments: PaymentLineInput[];
  notes: string | null;
  /** The surgery's approximate cost, kept on the stay; null leaves the stay's as it is, 0 removes it. */
  surgeryEstimate?: number | null;
}

export interface PatientAdvanceDto {
  id: string;
  patientId: string;
  receiptNumber: string;
  appointmentId: string | null;
  appointmentNumber: string | null;
  provider: string | null;
  amount: number;
  adjustedAmount: number;
  refundedAmount: number;
  balance: number;
  refundPending: number;
  receivedAt: string;
}

export interface PatientDues {
  patientId: string;
  totalDue: number;
  advanceBalance: number;
  bills: BillListItem[];
  advances: PatientAdvanceDto[];
}

export interface RefundDto {
  id: string;
  refundNumber: string;
  purpose: RefundPurpose;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  billId: string | null;
  ipAccountId: string | null;
  amount: number;
  reason: string;
  status: RefundStatus;
  requestedByName: string | null;
  requestedAt: string;
  decidedBy: string | null;
  decidedAt: string | null;
  decisionRemarks: string | null;
  mode: PaymentMode | null;
  reference: string | null;
  paidAt: string | null;
  advanceId: string | null;
  /** A refund through the payment gateway: whether the bank has returned the money yet. */
  gatewayStatus?: GatewayRefundStatus | null;
  /** The bank's reference for it (ARN, RRN or UTR), which the patient's bank can trace. */
  gatewayReference?: string | null;
  gatewayError?: string | null;
  /** Recorded as not paid out: the money is back where it came from, and a new refund pays the patient. */
  notPaidOut?: RefundReversalDto | null;
}

export type GatewayRefundStatus = 'Pending' | 'Processed' | 'Failed';

/** Where an online refund stands, in words for staff (and to read out to the patient). */
export function gatewayRefundText(
  status: GatewayRefundStatus,
  reference?: string | null,
  error?: string | null,
): string {
  switch (status) {
    case 'Processed':
      return reference
        ? `Returned to the patient's account (bank reference ${reference})`
        : "Returned to the patient's account";
    case 'Failed':
      return `Failed at the gateway: ${error ?? 'the money was not returned'}. Accounts can send it again from Gateway reconciliation.`;
    default:
      return 'With the bank; it usually takes 5 to 7 working days';
  }
}

export interface RequestRefundRequest {
  billId: string | null;
  ipAccountId: string | null;
  advanceId: string | null;
  amount: number;
  reason: string;
}

export interface RefundFilters {
  status?: RefundStatus;
  patientId?: string;
  billId?: string;
  page?: number;
  pageSize?: number;
}

// ------------------------------------------------------------------ cash counter

export interface ShiftModeTotalDto {
  mode: PaymentMode;
  collected: number;
  refunded: number;
  net: number;
}

export interface ShiftDto {
  id: string;
  userId: string;
  userName: string;
  counter: string;
  status: ShiftStatus;
  openedAt: string;
  closedAt: string | null;
  openingFloat: number;
  expectedCash: number;
  declaredCash: number | null;
  variance: number | null;
  totals: ShiftModeTotalDto[];
  receiptCount: number;
  notes: string | null;
  version: number;
  /** Closed short beyond the hospital's tolerance, the shortage not yet accepted by a supervisor (never the cashier). */
  shortageAwaiting?: boolean;
  /** The supervisor who accepted the shortage, and when. */
  shortageAcceptedBy?: string | null;
  shortageAcceptedAt?: string | null;
  /** The request waiting for a supervisor to accept the shortage, if one waits. */
  shortageApprovalId?: string | null;
  /** On an open shift: how much the drawer may be short and still close on the cashier's word (₹). */
  shortageTolerance?: number | null;
}

export interface DayEndCashierRow {
  shiftId: string;
  userId: string;
  userName: string;
  counter: string;
  status: ShiftStatus;
  openedAt: string;
  closedAt: string | null;
  collected: number;
  refunded: number;
  expectedCash: number;
  declaredCash: number | null;
  variance: number | null;
  /** Closed short, the shortage awaiting a supervisor. */
  shortageAwaiting?: boolean;
  /** The supervisor who accepted the shortage. */
  shortageAcceptedBy?: string | null;
}

export interface DayEndReport {
  date: string;
  counter: string | null;
  shifts: DayEndCashierRow[];
  byMode: ShiftModeTotalDto[];
  totalCollected: number;
  totalRefunded: number;
  netCollection: number;
  depositsCollected: number;
  billsFinalized: number;
  billedAmount: number;
  discountGiven: number;
  billsCancelled: number;
  cancelledAmount: number;
  openShifts: number;
  /** Receipts reversed on the day as money not received, by the mode they were recorded in (the whole day's report only). */
  notReceived?: DayEndReversalTotal[] | null;
  /** Refunds recorded on the day as not paid out, by the mode they were paid in. */
  notPaidOut?: DayEndReversalTotal[] | null;
  /** The net collection with the day's reversals. */
  netAfterReversals?: number;
  /** Shifts closed short whose shortage no supervisor has accepted yet. */
  shortagesAwaiting?: number;
}

export interface DayEndReversalTotal {
  mode: PaymentMode;
  amount: number;
  count: number;
}

export interface ShiftFilters {
  date?: string;
  status?: ShiftStatus;
  counter?: string;
  page?: number;
}

// ------------------------------------------------------------------ POS terminals and payment links

export interface PosSaleDto {
  id: string;
  provider: string;
  terminalId: string;
  transactionId: string;
  amount: number;
  mode: PaymentMode;
  status: PosTransactionStatus;
  approvalCode: string | null;
  cardLast4: string | null;
  rrn: string | null;
  message: string | null;
  receiptId: string | null;
  createdAt: string;
  completedAt: string | null;
  /** For an unconfirmed sale: when a new sale may go to the terminal. */
  retryAfter?: string | null;
}

export interface StartPosSaleRequest {
  billId: string | null;
  ipAccountId: string | null;
  amount: number;
  terminalId: string;
  mode: 'Card' | 'Upi';
}

export interface CreatePaymentLinkRequest {
  billId: string | null;
  ipAccountId: string | null;
  amount: number | null;
  sendSms: boolean;
  sendWhatsApp: boolean;
}

export interface GatewayOrderDto {
  id: string;
  provider: string;
  kind: GatewayOrderKind;
  orderId: string;
  amount: number;
  currency: string;
  status: GatewayOrderStatus;
  linkUrl: string | null;
  checkoutKey: string | null;
  billId: string | null;
  ipAccountId: string | null;
  receiptId: string | null;
  channel: PaymentChannel;
  createdAt: string;
  /** When the gateway took the payment (the receipt's time). */
  paidAt: string | null;
  /** Why it failed, expired or was cancelled, or why its paid receipt could not be recorded yet. */
  lastError?: string | null;
  /** The gateway's payment id once someone paid. */
  paymentId?: string | null;
}

export interface PaymentLinkFilters {
  billId?: string;
  ipAccountId?: string;
  status?: GatewayOrderStatus;
  page?: number;
}

// ------------------------------------------------------------------ masters used by billing screens

/** ServiceItemDto from /api/v1/masters/lookups/services (catalogue look-up for all staff). */
export interface ServiceItemDto {
  id: string;
  code: string;
  name: string;
  shortName: string | null;
  category: ServiceCategory;
  departmentId: string | null;
  basePrice: number;
  taxRate: number;
  sacCode: string | null;
  isDiscountAllowed: boolean;
  isPriceEditable: boolean;
  description: string | null;
  isActive: boolean;
  version: number;
}

export interface PriceQuoteDto {
  serviceItemId: string;
  serviceCode: string;
  serviceName: string;
  category: ServiceCategory;
  unitPrice: number;
  source: PriceSource;
  tariffPlanId: string | null;
  tariffPlanName: string | null;
  multiplier: number;
  taxRate: number;
  isPriceEditable: boolean;
  isDiscountAllowed: boolean;
}

// ------------------------------------------------------------------ query keys and queries

export const billingKeys = {
  all: ['billing'] as const,
  bills: () => ['billing', 'bills'] as const,
  bill: (id: string) => ['billing', 'bills', 'detail', id] as const,
  charges: () => ['billing', 'charges'] as const,
  dues: (patientId: string) => ['billing', 'dues', patientId] as const,
  receipts: () => ['billing', 'receipts'] as const,
  refunds: () => ['billing', 'refunds'] as const,
  discounts: () => ['billing', 'discounts'] as const,
  shifts: () => ['billing', 'shifts'] as const,
  links: () => ['billing', 'payment-links'] as const,
};

export const billingQueries = {
  bills: (filters: BillFilters) =>
    queryOptions({
      queryKey: [...billingKeys.bills(), 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<BillListItem>>('/api/v1/billing/bills', { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  bill: (id: string) =>
    queryOptions({
      queryKey: billingKeys.bill(id),
      queryFn: ({ signal }) => api.get<BillDetail>(`/api/v1/billing/bills/${id}`, { signal }),
    }),
  unbilledCharges: (patientId: string) =>
    queryOptions({
      queryKey: [...billingKeys.charges(), 'unbilled', patientId],
      queryFn: ({ signal }) =>
        api.get<PagedResult<ChargeDto>>('/api/v1/billing/charges', {
          query: { patientId, unbilledOnly: true, pageSize: 200 },
          signal,
        }),
    }),
  charge: (id: string) =>
    queryOptions({
      queryKey: [...billingKeys.charges(), 'detail', id],
      queryFn: ({ signal }) => api.get<ChargeDto>(`/api/v1/billing/charges/${id}`, { signal }),
    }),
  dues: (patientId: string) =>
    queryOptions({
      queryKey: billingKeys.dues(patientId),
      queryFn: ({ signal }) => api.get<PatientDues>(`/api/v1/billing/patients/${patientId}/dues`, { signal }),
    }),
  advances: (patientId: string, openOnly: boolean) =>
    queryOptions({
      queryKey: [...billingKeys.dues(patientId), 'advances', openOnly],
      queryFn: ({ signal }) =>
        api.get<PatientAdvanceDto[]>(`/api/v1/billing/patients/${patientId}/advances`, { query: { openOnly }, signal }),
    }),
  receipts: (filters: ReceiptFilters) =>
    queryOptions({
      queryKey: [...billingKeys.receipts(), 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<ReceiptListItem>>('/api/v1/billing/receipts', {
          query: { pageSize: 25, ...filters },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  receipt: (id: string) =>
    queryOptions({
      queryKey: [...billingKeys.receipts(), 'detail', id],
      queryFn: ({ signal }) => api.get<ReceiptDto>(`/api/v1/billing/receipts/${id}`, { signal }),
      staleTime: 5 * 60_000,
    }),
  refunds: (filters: RefundFilters) =>
    queryOptions({
      queryKey: [...billingKeys.refunds(), 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<RefundDto>>('/api/v1/billing/refunds', { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  refund: (id: string) =>
    queryOptions({
      queryKey: [...billingKeys.refunds(), 'detail', id],
      queryFn: ({ signal }) => api.get<RefundDto>(`/api/v1/billing/refunds/${id}`, { signal }),
    }),
  discountApprovals: (status: DiscountApprovalStatus, page: number, pageSize = 25) =>
    queryOptions({
      queryKey: [...billingKeys.discounts(), 'approvals', status, page, pageSize],
      queryFn: ({ signal }) =>
        api.get<PagedResult<DiscountApprovalDto>>('/api/v1/billing/discount-approvals', {
          query: { status, page, pageSize },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  discountLimits: () =>
    queryOptions({
      queryKey: [...billingKeys.discounts(), 'limits'],
      queryFn: ({ signal }) => api.get<DiscountLimitDto[]>('/api/v1/billing/discount-limits', { signal }),
    }),
  pendingDiscountLimits: () =>
    queryOptions({
      queryKey: [...billingKeys.discounts(), 'limits', 'pending'],
      queryFn: ({ signal }) =>
        api.get<PendingDiscountLimitDto[]>('/api/v1/billing/discount-limits/pending', { signal }),
    }),
  myDiscountAuthority: () =>
    queryOptions({
      queryKey: [...billingKeys.discounts(), 'me'],
      queryFn: ({ signal }) => api.get<DiscountAuthority>('/api/v1/billing/discount-limits/me', { signal }),
      staleTime: 5 * 60_000,
    }),
  currentShift: () =>
    queryOptions({
      queryKey: [...billingKeys.shifts(), 'current'],
      // 204 (no open shift) arrives as undefined; React Query needs null.
      queryFn: async ({ signal }) =>
        (await api.get<ShiftDto | undefined>('/api/v1/billing/shifts/current', { signal })) ?? null,
      refetchInterval: 60_000,
    }),
  shifts: (filters: ShiftFilters) =>
    queryOptions({
      queryKey: [...billingKeys.shifts(), 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<ShiftDto>>('/api/v1/billing/shifts', { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  shift: (id: string) =>
    queryOptions({
      queryKey: [...billingKeys.shifts(), 'detail', id],
      queryFn: ({ signal }) => api.get<ShiftDto>(`/api/v1/billing/shifts/${id}`, { signal }),
    }),
  dayEnd: (date: string, counter?: string) =>
    queryOptions({
      queryKey: [...billingKeys.shifts(), 'day-end', date, counter ?? ''],
      queryFn: ({ signal }) =>
        api.get<DayEndReport>('/api/v1/billing/reports/day-end', { query: { date, counter }, signal }),
    }),
  paymentLinks: (filters: PaymentLinkFilters) =>
    queryOptions({
      queryKey: [...billingKeys.links(), 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<GatewayOrderDto>>('/api/v1/billing/payment-links', {
          query: { pageSize: 25, ...filters },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  posSale: (id: string) =>
    queryOptions({
      queryKey: ['billing', 'pos', id],
      queryFn: ({ signal }) => api.get<PosSaleDto>(`/api/v1/billing/pos/sales/${id}`, { signal }),
    }),
};

// ------------------------------------------------------------------ writes

/** Reuse `idempotencyKey` when the cashier retries the very same money operation (e.g. after a WiFi timeout). */
export interface WriteOptions {
  idempotencyKey?: string;
}

export const billingApi = {
  /** Manual charge (billing.charges.manage); it waits unbilled for the visit's or admission's bill. */
  postCharge: (request: PostChargeRequest) => api.post<ChargeDto>('/api/v1/billing/charges', request),
  /**
   * Cancels an unbilled charge (billing.charges.manage); one reserved by a draft bill is taken off that draft first.
   * 422 `billing.charge_billed` once it is on a finalized bill (cancel the bill or issue a credit note instead). The
   * order, dispense or admission the charge came from is not changed.
   */
  cancelCharge: (id: string, reason: string) =>
    api.post<ApprovalRequestDto | undefined>(`/api/v1/billing/charges/${id}/cancel`, { reason }),
  createBill: (request: CreateBillRequest) => api.post<BillDetail>('/api/v1/billing/bills', request),
  addLine: (billId: string, request: AddBillLineRequest) =>
    api.post<BillDetail>(`/api/v1/billing/bills/${billId}/lines`, request),
  removeLine: (billId: string, lineId: string, version: number) =>
    api.delete<BillDetail>(`/api/v1/billing/bills/${billId}/lines/${lineId}`, { query: { version } }),
  /**
   * Bills an OP draft at a package, or no longer (`null`). Taken off at once: the bill comes back. A package chosen is a
   * concession and waits for someone who may approve discounts (`billing.bill_package`): the request comes back (202), and
   * the draft is unchanged until it is approved.
   */
  setPackage: (billId: string, packageId: string | null, version: number, reason?: string) =>
    api.put<BillDetail | ApprovalRequestDto>(`/api/v1/billing/bills/${billId}/package`, {
      packageId,
      version,
      ...(reason ? { reason } : {}),
    }),
  refresh: (billId: string, version: number) =>
    api.post<BillDetail>(`/api/v1/billing/bills/${billId}/refresh`, { version }),
  applyDiscount: (billId: string, request: ApplyDiscountRequest) =>
    api.post<DiscountOutcome>(`/api/v1/billing/bills/${billId}/discount`, request),
  finalize: (billId: string, version: number) =>
    api.post<BillDetail>(`/api/v1/billing/bills/${billId}/finalize`, { version }),
  cancel: (billId: string, reason: string, version: number) =>
    api.post<BillDetail>(`/api/v1/billing/bills/${billId}/cancel`, { reason, version }),
  discard: (billId: string, version: number) =>
    api.delete<void>(`/api/v1/billing/bills/${billId}`, { query: { version } }),
  /**
   * Queues the A4 bill's PDF to the patient's mobile number on WhatsApp (INT-WA). 422 `billing.no_mobile`,
   * `billing.whatsapp_opted_out` (the number replied STOP) or `billing.bill_not_shareable` (a draft or cancelled bill).
   */
  sendOnWhatsApp: (billId: string) => api.post<void>(`/api/v1/billing/bills/${billId}/send-whatsapp`),
  /**
   * Asks for a credit note or write-off (202): an approver, someone other than the person asking, issues it from the
   * approvals inbox, on the bill as it is now. A credit note on a bill with GST names the services it corrects
   * (`lines`, their sum the amount): 400 `lines` without them; 422 `billing.credit_exceeds_line` past a service's value.
   */
  /**
   * Asks for the returns waiting on the bill to be credited on it (202): an approver, someone else, issues the credit
   * notes, split as the bill split the sale (the patient's share to the patient, the payer's to the payer).
   */
  requestReturnCredit: (billId: string, reason: string) =>
    api.post<ApprovalRequestDto>(`/api/v1/billing/bills/${billId}/return-credit`, { reason }),
  /** Asks for a debit note: 202 with the approval request; an approver, someone else, issues it. */
  requestDebitNote: (
    billId: string,
    party: DebitNoteParty,
    reason: string,
    lines: { billLineId: string; taxableAmount: number }[],
  ) => api.post<ApprovalRequestDto>(`/api/v1/billing/bills/${billId}/debit-notes`, { party, reason, lines }),
  requestCreditNote: (
    billId: string,
    kind: CreditNoteKind,
    amount: number,
    reason: string,
    lines: CreditNoteLineRequest[] | null = null,
  ) =>
    api.post<ApprovalRequestDto>(`/api/v1/billing/bills/${billId}/credit-notes`, {
      kind,
      amount,
      reason,
      ...(lines && lines.length > 0 ? { lines } : {}),
    }),
  adjustAdvance: (
    billId: string,
    advanceId: string,
    amount: number | null,
    version: number,
    options: WriteOptions = {},
  ) => api.post<ReceiptDto>(`/api/v1/billing/bills/${billId}/adjust-advance`, { advanceId, amount, version }, options),
  collectPayment: (request: CollectPaymentRequest, options: WriteOptions = {}) =>
    api.post<ReceiptDto>('/api/v1/billing/receipts', request, options),
  collectDeposit: (ipAccountId: string, request: CollectDepositRequest, options: WriteOptions = {}) =>
    api.post<ReceiptDto>(`/api/v1/billing/ip-accounts/${ipAccountId}/deposits`, request, options),
  requestRefund: (request: RequestRefundRequest) => api.post<{ id: string }>('/api/v1/billing/refunds', request),
  approveRefund: (id: string, remarks: string | null) =>
    api.post<void>(`/api/v1/billing/refunds/${id}/approve`, { remarks }),
  rejectRefund: (id: string, reason: string) => api.post<void>(`/api/v1/billing/refunds/${id}/reject`, { reason }),
  payRefund: (id: string, mode: PaymentMode, reference: string | null, options: WriteOptions = {}) =>
    api.post<void>(`/api/v1/billing/refunds/${id}/pay`, { mode, reference }, options),
  /**
   * Asks for payment lines of a receipt to be reversed as money not received (202): an approver, someone other than
   * the person asking, makes it from the approvals inbox. The bill owes again, or the advance holds less; bills an
   * advance paid owe again too.
   */
  requestReceiptReversal: (receiptId: string, paymentIds: string[], reason: ReversalReason, note: string) =>
    api.post<ApprovalRequestDto>(`/api/v1/billing/receipts/${receiptId}/reversal`, { paymentIds, reason, note }),
  /** Asks for a paid refund to be recorded as not paid out (202), approved by someone else; a new refund then pays the patient. */
  requestRefundNotPaid: (refundId: string, reason: ReversalReason, note: string) =>
    api.post<ApprovalRequestDto>(`/api/v1/billing/refunds/${refundId}/not-paid`, { reason, note }),
  approveDiscount: (id: string, remarks: string | null) =>
    api.post<void>(`/api/v1/billing/discount-approvals/${id}/approve`, { remarks }),
  rejectDiscount: (id: string, remarks: string | null) =>
    api.post<void>(`/api/v1/billing/discount-approvals/${id}/reject`, { remarks }),
  /** Lowered: saved at once (204). Raised (a higher percentage, a cap raised or taken away): asked for (202, the request). */
  saveDiscountLimit: (request: SaveDiscountLimitRequest) =>
    api.put<ApprovalRequestDto | undefined>('/api/v1/billing/discount-limits', request),
  /** Removed at once, unless the hospital default lets the user give more: then asked for (202). */
  deleteDiscountLimit: (id: string) =>
    api.delete<ApprovalRequestDto | undefined>(`/api/v1/billing/discount-limits/${id}`),
  openShift: (counter: string, openingFloat: number) =>
    api.post<ShiftDto>('/api/v1/billing/shifts/open', { counter, openingFloat }),
  /**
   * Closes the shift (200). Short beyond the hospital's tolerance, it closes with the shortage asked of a supervisor (202,
   * the shift with `shortageApprovalId`); the reason (`notes`) is then required.
   */
  closeShift: (id: string, declaredCash: number, notes: string | null, version: number) =>
    api.post<ShiftDto>(`/api/v1/billing/shifts/${id}/close`, { declaredCash, notes, version }),
  /** Asks again for a supervisor to accept a shift's shortage (after a rejection, withdrawal or expiry). */
  askShortage: (id: string, reason: string) =>
    api.post<ApprovalRequestDto>(`/api/v1/billing/shifts/${id}/shortage`, { reason }),
  startPosSale: (request: StartPosSaleRequest, options: WriteOptions = {}) =>
    api.post<PosSaleDto>('/api/v1/billing/pos/sales', request, options),
  cancelPosSale: (id: string, note?: string) =>
    api.post<PosSaleDto>(`/api/v1/billing/pos/sales/${id}/cancel`, note ? { note } : undefined),
  /** A sale HC360 cannot follow, recorded from the terminal's slip as the sale's own receipt (never a second one). */
  recordPosSaleFromSlip: (id: string, slip: { slipReference: string; approvalCode: string | null }) =>
    api.post<PosSaleDto>(`/api/v1/billing/pos/sales/${id}/record-from-slip`, { ...slip, cardLast4: null }),
  createPaymentLink: (request: CreatePaymentLinkRequest, options: WriteOptions = {}) =>
    api.post<GatewayOrderDto>('/api/v1/billing/payment-links', request, options),
  refreshPaymentLink: (id: string) => api.post<GatewayOrderDto>(`/api/v1/billing/payment-links/${id}/refresh`),
};

/**
 * The A4 bill (tax invoice or bill of supply with GST details; an estimate while it is a draft) as the server prints it
 * and makes its PDF (see `@/lib/documents`).
 */
export const billDocument = (billId: string) => `/api/v1/billing/bills/${billId}`;

/**
 * The A4 bill's type in the print templates (TPL-07), as the server picks it: OP bills, IP final bills, or IP interim
 * and running bills. Each has its own templates, and falls back to the bills' when it has none.
 */
export const billDocumentType = (bill: Pick<BillDetail, 'type' | 'isFinalBill'>) =>
  bill.type === 'InPatient' ? (bill.isFinalBill ? 'bill.ip' : 'bill.interim') : 'bill.op';

/** The printed credit note (or write-off note) of a bill: `…/document` to print, `…/pdf` to download. */
export const creditNoteDocument = (billId: string, creditNoteId: string) =>
  `/api/v1/billing/bills/${billId}/credit-notes/${creditNoteId}`;

/** Catalogue search for the "add service" box (active services, at most 50). */
export function searchServices(search: string, category?: ServiceCategory): Promise<ServiceItemDto[]> {
  return api.get<ServiceItemDto[]>('/api/v1/masters/lookups/services', { query: { search, category } });
}

/** The price a service would be charged at for a visit, an admission or a tariff plan. */
export function quotePrice(params: {
  serviceItemId: string;
  visitId?: string | null;
  admissionId?: string | null;
  tariffPlanId?: string | null;
  date?: string;
}) {
  return api.get<PriceQuoteDto>('/api/v1/billing/tariffs/quote', { query: { ...params } });
}

/** The draft-exists conflict carries the existing draft's id (`data.billId`). */
export function existingDraftId(error: unknown): string | null {
  if (
    typeof error === 'object' &&
    error !== null &&
    'code' in error &&
    (error as { code?: string }).code === 'billing.draft_exists'
  ) {
    const data = (error as { data?: unknown }).data;
    if (
      typeof data === 'object' &&
      data !== null &&
      'billId' in data &&
      typeof (data as { billId: unknown }).billId === 'string'
    ) {
      return (data as { billId: string }).billId;
    }
  }
  return null;
}
