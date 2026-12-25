import type { Gender, PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { EInvoiceStamp, MissingIrn } from '@/modules/billing/einvoiceApi';
import type { BatchStock, ExpiringBatch } from '@/modules/inventory/api';
import type { DrugSchedule, StockMovementType } from '@/modules/inventory/labels';
import type { PatientSummary } from '@/modules/patients/api';
import type { DispensingAlert, DispensingSafetyCheck } from './dispensingSafety';
import type { PaperSale } from './paperSale';
import type { CounterTerminalSale, StartTerminalSaleRequest, TerminalSaleApi } from '@/lib/terminal/types';

// ---------------------------------------------------------------------------------------------- enums

export const QUEUE_STATUSES = ['Pending', 'PartiallyDispensed', 'Dispensed', 'Cancelled'] as const;
export type QueueEntryStatus = (typeof QUEUE_STATUSES)[number];
export type QueueLineStatus = QueueEntryStatus;

/** Why what was left of an out-patient prescription was not dispensed, as the pharmacist closed it (SRS OPW-05). */
export const PHARMACY_REMAINDERS = ['Declined', 'BoughtOutside', 'NotInStock'] as const;
export type PharmacyRemainder = (typeof PHARMACY_REMAINDERS)[number];

export const REMAINDER_LABEL: Record<PharmacyRemainder, string> = {
  Declined: 'The patient declined it',
  BoughtOutside: 'The patient bought it outside',
  NotInStock: 'It is not in stock',
};

/**
 * Whether closing the entry says why the rest was not dispensed: an out-patient prescription of a visit (not a refill) is
 * the visit's pharmacy step (SRS OPW-05), which the server holds until it is dispensed or closed saying why.
 */
export function isVisitPrescription(
  entry: Pick<QueueEntryDetail, 'visitId' | 'isInpatient' | 'refillOfEntryId'>,
): boolean {
  return Boolean(entry.visitId) && !entry.isInpatient && !entry.refillOfEntryId;
}

export const PAYMENT_MODES = ['Cash', 'Card', 'Upi', 'Credit'] as const;
export type PaymentMode = (typeof PAYMENT_MODES)[number];
export const paymentModeLabel: Record<PaymentMode, string> = {
  Cash: 'Cash',
  Card: 'Card',
  Upi: 'UPI',
  Credit: 'Credit (pay later)',
};

export const SALE_STATUSES = ['Paid', 'PartiallyPaid', 'Credit', 'Cancelled'] as const;
export type SaleStatus = (typeof SALE_STATUSES)[number];
export type SaleType = 'Prescription' | 'Counter';

export const WARD_INDENT_STATUSES = ['Pending', 'PartiallyIssued', 'Issued', 'Cancelled'] as const;
export type WardIndentStatus = (typeof WARD_INDENT_STATUSES)[number];
export type IndentUrgency = 'Routine' | 'Stat';
export type ChargeReversal = 'Cancelled' | 'Credited';

export const REFILL_STATUSES = ['Requested', 'Approved', 'Rejected', 'Cancelled'] as const;
export type RefillStatus = (typeof REFILL_STATUSES)[number];
export type RefillChannel = 'Portal' | 'Staff';

// ---------------------------------------------------------------------------------------------- queue

export interface QueueListItem {
  id: string;
  prescriptionNumber: string;
  patientId: string;
  patientName: string;
  uhid: string;
  gender: Gender;
  age: string | null;
  prescriberName: string | null;
  isInpatient: boolean;
  status: QueueEntryStatus;
  lineCount: number;
  openLines: number;
  hasControlledDrugs: boolean;
  isRefill: boolean;
  signedAt: string;
  receivedAt: string;
  waitingMinutes: number;
  /** A line was signed over a blocking safety alert and no pharmacist has acknowledged it yet. */
  hasUnacknowledgedOverride?: boolean;
}

export interface QueueLineDto {
  id: string;
  prescriptionLineId: string;
  drugItemId: string | null;
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  route: string | null;
  dose: string;
  frequency: string;
  durationDays: number;
  instructions: string | null;
  isControlledDrug: boolean;
  requestedQuantity: number;
  dispensedQuantity: number;
  remainingQuantity: number;
  status: QueueLineStatus;
  /** Sellable quantity of the prescribed item in the chosen store. */
  available: number | null;
  mrp: number | null;
  nearestExpiry: string | null;
  /**
   * The prescribed item's schedule in the drug master, and `isNdps` its NDPS flag, whatever catalogue permissions the user
   * holds. `isControlledDrug` is the line's own mark: true for Schedule H1 and X as well as NDPS.
   */
  schedule: DrugSchedule | null;
  isNdps: boolean;
  /** The blocking safety alerts the prescriber signed this line over; it is not dispensed until acknowledged. */
  safetyOverride?: string | null;
  overrideAcknowledgedBy?: string | null;
  overrideAcknowledgedAt?: string | null;
  overrideAcknowledgementNote?: string | null;
}

export interface QueueEntryDetail {
  id: string;
  prescriptionId: string;
  prescriptionNumber: string;
  patient: PatientSummary;
  visitId: string | null;
  admissionId: string | null;
  practitionerId: string;
  prescriberName: string | null;
  prescriberRegistrationNumber: string | null;
  isInpatient: boolean;
  status: QueueEntryStatus;
  signedAt: string;
  receivedAt: string;
  closeReason: string | null;
  refillsAuthorized: number;
  refillsUsed: number;
  refillValidUntil: string | null;
  refillOfEntryId: string | null;
  lines: QueueLineDto[];
  version: number;
  /** Why the visit's medicines are free of cost by law (BNSS 2023 s.397, with the MLC entry): they are given, not sold. */
  freeTreatmentReason?: string | null;
  /** The prescriber's reason for signing over a blocking safety alert. */
  safetyOverrideReason?: string | null;
  /** The time on the paper, when the prescription was dispensed on paper during a downtime and closed for it. */
  dispensedOnPaperAt?: string | null;
  /** The invoice the paper sale was entered under, when it has been entered. */
  paperSaleNumber?: string | null;
  /** Why what was left was not dispensed, as the pharmacist closed it; null for one dispensed in full or closed without saying. */
  remainder?: PharmacyRemainder | null;
}

export interface SalePayment {
  mode: PaymentMode;
  amount: number;
  reference: string | null;
  /** A card/UPI payment taken on the terminal: the server takes RRN, approval code and card digits from it. */
  terminalSaleId?: string | null;
}

export interface DispenseLineRequest {
  queueLineId: string;
  itemId: string;
  quantity: number;
  batchId: string | null;
  substitutionReason: string | null;
  prescriberConsent: boolean;
  /**
   * The clinical reason (at least 10 characters) for giving a substitute of another dosage form or release than the one
   * prescribed; sent only once the server refused it (`pharmacy.substitution_form_mismatch`). Audited at Critical.
   */
  formOverrideReason?: string | null;
  /**
   * The reason (at least 10 characters) for giving the batch named while one that expires earlier has stock; sent only once
   * the server refused it (`stock.expiry_order`, modules/pharmacy/expiryOrder.ts). Audited.
   */
  laterBatchReason?: string | null;
  /**
   * The reason (at least 10 characters) for selling a batch that expires within 90 days, taken only while the store has
   * nothing longer-dated and it lasts the course (`pharmacy.short_dated`, modules/pharmacy/shortDated.ts). Audited.
   */
  shortExpiryReason?: string;
  /** With `shortExpiryReason`, the days the medicine will be taken, where the prescription does not say. */
  courseDays?: number;
}

export interface DispenseRequest {
  storeId: string;
  lines: DispenseLineRequest[];
  counsellingNotes: string | null;
  discountPercent: number;
  payments: SalePayment[];
  confirmControlledDrugs: boolean;
  /** The number and time written on the paper sale, entered after a downtime; omitted for a dispensing made now. */
  paper?: PaperSale | null;
  /**
   * A refill, or an e-prescription dispensed more than a day after it was signed: the clinical reason (at least 10
   * characters) for dispensing it over what the allergy and interaction check found; sent only when the check blocks it
   * (`pharmacy.safety_block`). Audited at Critical.
   */
  safetyOverrideReason?: string | null;
}

export interface PharmacySaleCreated {
  id: string;
  invoiceNumber: string;
  netAmount: number;
  paidAmount: number;
  dueAmount: number;
  status: SaleStatus;
  /**
   * What the allergy and interaction check found, shown after the sale as before it: warnings, which needed no reason, and
   * any blocking finding gone ahead over with the pharmacist's reason. Empty when it found nothing or did not check.
   */
  safetyAlerts?: DispensingAlert[];
}

/** A line about to be dispensed with the product chosen for it, as the allergy and interaction check reads it. */
export interface DispensingSafetyCheckLine {
  queueLineId: string;
  itemId: string;
}

// ---------------------------------------------------------------------------------------------- counter and invoices

/** Counter picker row: what the store can sell now, at which MRP, and whether a prescription is needed. */
export interface PharmacyStockRow {
  itemId: string;
  code: string;
  name: string;
  genericName: string | null;
  strength: string | null;
  schedule: DrugSchedule;
  isControlled: boolean;
  requiresPrescription: boolean;
  isColdChain: boolean;
  baseUnit: string;
  available: number;
  mrp: number | null;
  nearestExpiry: string | null;
  /** The item's own barcode, to tell an exact scan from a match on the name. */
  barcode?: string | null;
  /** When the search was a scanned pharmacy tag: the batch it names, in this store. */
  scanned?: ScannedBatch | null;
}

/**
 * The batch a scanned pharmacy tag names (INT-BAR): `batchId` is the store's batch to hand out, or null with `problem`
 * saying why it cannot be (not in this store, none left, expired or blocked).
 */
export interface ScannedBatch {
  batchNumber: string;
  batchId: string | null;
  expiryDate: string | null;
  mrp: number | null;
  available: number;
  problem: string | null;
}

export interface ExternalPrescription {
  prescriberName: string;
  prescriberRegistrationNumber: string | null;
  prescriptionDate: string | null;
  reference: string | null;
}

export interface CounterSaleRequest {
  storeId: string;
  patientId: string | null;
  customerName: string | null;
  customerPhone: string | null;
  prescription: ExternalPrescription | null;
  /** `laterBatchReason`, `shortExpiryReason` and `courseDays`: as on a dispensing line. */
  lines: {
    itemId: string;
    quantity: number;
    batchId: string | null;
    laterBatchReason?: string | null;
    shortExpiryReason?: string;
    courseDays?: number;
  }[];
  discountPercent: number;
  payments: SalePayment[];
  confirmControlledDrugs: boolean;
  /** A buyer registered for GST (B2B invoice); omitted for an ordinary sale. */
  buyer?: B2bBuyer | null;
  /** The number and time written on the paper sale, entered after a downtime; omitted for a sale made now. */
  paper?: PaperSale | null;
  /**
   * The clinical reason (at least 10 characters) for selling over what the allergy and interaction check found; sent only
   * once the server refused the sale (`pharmacy.safety_block`). Audited at Critical.
   */
  safetyOverrideReason?: string | null;
}

/**
 * A buyer registered for GST (a clinic, a nursing home). `deliveryState`: the GST state code the goods are dispatched
 * to; null when handed over at the counter, which keeps the supply within the state.
 */
export interface B2bBuyer {
  gstin: string;
  legalName: string;
  deliveryState: string | null;
  /** Address with its PIN code, which the e-invoice needs. */
  address?: string | null;
}

export interface PharmacySaleListItem {
  id: string;
  invoiceNumber: string;
  type: SaleType;
  soldAt: string;
  storeId: string;
  patientId: string | null;
  customerName: string | null;
  prescriptionNumber: string | null;
  netAmount: number;
  paidAmount: number;
  dueAmount: number;
  returnedAmount: number;
  status: SaleStatus;
}

export interface PharmacySaleItemDto {
  id: string;
  itemId: string;
  itemName: string;
  genericName: string | null;
  hsnCode: string | null;
  schedule: DrugSchedule;
  batchNumber: string;
  expiryDate: string | null;
  quantity: number;
  unitMrp: number;
  gstRate: number;
  grossAmount: number;
  discountAmount: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
  netAmount: number;
  returnedQuantity: number;
  isSubstitution: boolean;
  prescribedDrugName: string | null;
  substitutionReason: string | null;
}

export interface PharmacyPaymentDto {
  id: string;
  mode: PaymentMode;
  amount: number;
  reference: string | null;
  /** Taken on the card terminal: what the terminal reported. */
  terminalSaleId?: string | null;
  approvalCode?: string | null;
  cardLast4?: string | null;
  receivedAt: string;
  isRefund: boolean;
  /** A refund: the payment it paid back, in that payment's mode (none on refunds made before refunds named it). */
  refundOfPaymentId?: string | null;
}

export interface PharmacySaleDetail {
  id: string;
  invoiceNumber: string;
  type: SaleType;
  storeId: string;
  storeName: string;
  patientId: string | null;
  patientUhid: string | null;
  customerName: string | null;
  customerPhone: string | null;
  prescriptionNumber: string | null;
  prescriberName: string | null;
  prescriberRegistrationNumber: string | null;
  soldAt: string;
  soldBy: string | null;
  counsellingNotes: string | null;
  discountPercent: number;
  grossAmount: number;
  discountAmount: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  /** IGST instead of CGST and SGST: medicines dispatched to a buyer in another state. */
  igstAmount: number;
  buyerGstin: string | null;
  buyerLegalName: string | null;
  /** GST state code of the place of supply; null for an ordinary (B2C) sale. */
  placeOfSupply: string | null;
  roundOff: number;
  netAmount: number;
  paidAmount: number;
  dueAmount: number;
  returnedAmount: number;
  refundedAmount: number;
  status: SaleStatus;
  cancelReason: string | null;
  items: PharmacySaleItemDto[];
  payments: PharmacyPaymentDto[];
  version: number;
  /** The B2B buyer's address with its PIN code, which the e-invoice needs. */
  buyerAddress?: string | null;
  /** The IRN the e-invoice portal gave this B2B invoice. */
  eInvoice?: EInvoiceStamp | null;
  /** Set when the invoice is due an IRN and has none: its print says it is not a valid tax invoice for the buyer. */
  missingIrn?: MissingIrn | null;
  /** Why the medicines were given free of cost by law (BNSS 2023 s.397, with the MLC entry); no payment was taken. */
  freeTreatmentReason?: string | null;
  /** The date written on the outside prescription sold against at the counter. */
  prescriptionDate?: string | null;
  /** A cancellation or a return of the invoice waiting for someone who approves refunds: nothing has moved yet. */
  pending?: PendingApproval[] | null;
  /** The signed-in user sold the invoice or took its payment: someone else asks to cancel it or takes its returns. */
  ownSale?: boolean;
  /** When a sale written on paper during a downtime was entered; `soldAt` is then the time on the paper. */
  enteredFromPaperAt?: string | null;
  /**
   * The pharmacy's own GST registration the invoice was issued under; its print shows this GSTIN and legal name in place
   * of the hospital's. Absent for an invoice issued under the hospital's GSTIN.
   */
  seller?: PharmacySeller | null;
}

/** The pharmacy's own GST registration a document was issued under. */
export interface PharmacySeller {
  gstin: string;
  legalName: string;
  tradeName?: string | null;
}

/**
 * A return of some of an invoice's lines. It names no refund mode: the refund first comes off any balance due, and the
 * rest goes back the way the sale was paid (cash as cash, a card payment to the card, UPI by UPI).
 */
export interface SaleReturnRequest {
  lines: { saleItemId: string; quantity: number; restock: boolean }[];
  reason: string;
}

/**
 * A cancellation, a return, a ward return or its cash refund waiting for a second person, as every reader of the invoice or issue sees it.
 * `askedByYou`: the reader's own request, which they may open and withdraw.
 */
export interface PendingApproval {
  approvalId: string;
  kind: 'pharmacy.sale_cancel' | 'pharmacy.sale_return' | 'pharmacy.ward_return' | 'pharmacy.ip_return_refund';
  summary: string;
  requestedBy: string;
  requestedAt: string;
  askedByYou: boolean;
}

/** The request a return or a cancellation made (202), rather than the return itself (201). */
export function isApprovalRequest(result: unknown): result is ApprovalRequestDto {
  return result !== null && typeof result === 'object' && 'kind' in result && 'summary' in result && 'id' in result;
}

export interface SaleReturnCreated {
  id: string;
  returnNumber: string;
  refundAmount: number;
  adjustedAgainstDue: number;
  cashRefund: number;
}

export interface SaleReturnDto {
  id: string;
  returnNumber: string;
  returnedAt: string;
  reason: string;
  refundAmount: number;
  adjustedAgainstDue: number;
  cashRefund: number;
  refundMode: PaymentMode;
  items: {
    saleItemId: string;
    itemName: string;
    batchNumber: string;
    quantity: number;
    refundAmount: number;
    restocked: boolean;
  }[];
  /** The return's rounding: the refund less its lines' own shares (the invoice's rounding to the rupee, at its last return). */
  roundOff?: number;
}

export interface SaleFilters {
  from?: string;
  to?: string;
  status?: SaleStatus;
  type?: SaleType;
  storeId?: string;
  withDues?: boolean;
  search?: string;
  page?: number;
}

// ---------------------------------------------------------------------------------------------- in-patient pharmacy

export interface WardIndentListItem {
  id: string;
  number: string;
  patientId: string;
  patientName: string;
  uhid: string;
  admissionId: string;
  wardName: string | null;
  bedLabel: string | null;
  urgency: IndentUrgency;
  status: WardIndentStatus;
  raisedAt: string;
  raisedBy: string | null;
  lineCount: number;
}

export interface WardIndentLineDto {
  id: string;
  itemId: string;
  itemName: string;
  requestedQuantity: number;
  issuedQuantity: number;
  remainingQuantity: number;
  remarks: string | null;
  available: number | null;
  /**
   * How many days a batch issued for the line must last: an indent supplies the doses due now, so to the end of tomorrow
   * (InpatientPharmacyService.WardMinShelfLifeDays). The server always sends it; read it with `indentLineShelfLifeDays`.
   */
  minimumShelfLifeDays?: number;
}

export interface WardIndentDetail {
  id: string;
  number: string;
  patient: PatientSummary;
  admissionId: string;
  visitId: string | null;
  wardName: string | null;
  bedLabel: string | null;
  urgency: IndentUrgency;
  status: WardIndentStatus;
  raisedAt: string;
  raisedBy: string | null;
  prescriptionId: string | null;
  remarks: string | null;
  cancelReason: string | null;
  lines: WardIndentLineDto[];
  version: number;
}

export interface RaiseWardIndentRequest {
  patientId: string;
  admissionId: string;
  visitId: string | null;
  wardName: string | null;
  bedLabel: string | null;
  urgency: IndentUrgency;
  prescriptionId: string | null;
  remarks: string | null;
  lines: { itemId: string; quantity: number; remarks: string | null }[];
}

export interface IpIssueLineInput {
  itemId: string;
  quantity: number;
  batchId: string | null;
  wardIndentLineId: string | null;
  queueLineId: string | null;
  substitutionReason: string | null;
  prescriberConsent: boolean;
  /** As on a dispensing line: the clinical reason for issuing another dosage form or release than the one prescribed. */
  formOverrideReason?: string | null;
  /** As on a dispensing line: the reason for issuing the batch named while one that expires earlier has stock. */
  laterBatchReason?: string | null;
}

export interface IpIssueRequest {
  storeId: string;
  wardIndentId: string | null;
  queueEntryId: string | null;
  patientId: string | null;
  admissionId: string | null;
  visitId: string | null;
  lines: IpIssueLineInput[];
  confirmControlledDrugs: boolean;
  /**
   * Why a line goes out from a batch that does not last the days the issue supplies, allowed only when nothing in the store
   * lasts that long (review finding PH-3); without it the server refuses with `ip_issue.short_expiry`.
   */
  shortExpiryReason?: string | null;
}

export interface IpIssueCreated {
  id: string;
  number: string;
  totalAmount: number;
}

export interface IpIssueListItem {
  id: string;
  number: string;
  patientId: string;
  patientName: string;
  uhid: string;
  admissionId: string;
  wardIndentId: string | null;
  issuedAt: string;
  totalAmount: number;
  lineCount: number;
  issuedBy: string | null;
}

export interface IpIssueLineDto {
  id: string;
  itemId: string;
  itemName: string;
  batchNumber: string;
  expiryDate: string | null;
  quantity: number;
  unitMrp: number;
  amount: number;
  returnedQuantity: number;
  chargeId: string | null;
  /** What a unit was charged: its MRP, or a price-controlled implant's NPPA ceiling when that is lower. */
  unitPrice: number;
  /** Why the line went out short-dated (it expires before the days the issue supplies); null or absent when it lasts. */
  shortExpiryReason?: string | null;
  /** On the pharmacy's own invoice (an issue under its GSTIN): the HSN code, and the GST carved out of the amount. */
  hsnCode?: string | null;
  gstRate?: number;
  taxableAmount?: number;
  cgstAmount?: number;
  sgstAmount?: number;
}

export interface WardReturnDto {
  id: string;
  number: string;
  returnedAt: string;
  reason: string;
  creditAmount: number;
  lines: {
    ipIssueLineId: string;
    itemName: string;
    batchNumber: string;
    quantity: number;
    creditAmount: number;
    restocked: boolean;
    chargeReversal: ChargeReversal;
  }[];
  /** Whether the return's paid credit can be handed back in cash at the IP pharmacy counter; absent from older servers. */
  refund?: WardReturnRefundDto | null;
}

/**
 * Where a ward return's credit stands for a cash refund at the IP pharmacy counter. `Refundable`: the medicine was on a
 * paid self-pay bill and the credit sits on no bill yet, so a pharmacist can ask for it and a second one approves and
 * pays. `OffTheBill`: it came off the stay's charges before billing, so there is nothing to hand back. `ToThePayer`: the
 * bill was settled by an insurer or company, which gets the credit. `AtTheBillingDesk`: the stay still owes money, or the
 * credit is on a bill already, so the billing desk settles it. `Refunded`: handed back, with its refund and bill numbers.
 */
export type ReturnRefundState = 'Refundable' | 'OffTheBill' | 'ToThePayer' | 'AtTheBillingDesk' | 'Refunded';

export interface WardReturnRefundDto {
  state: ReturnRefundState;
  amount: number;
  reason: string | null;
  refundNumber: string | null;
  billNumber: string | null;
  refundedAt: string | null;
}

export interface IpIssueDetail {
  id: string;
  number: string;
  storeId: string;
  patient: PatientSummary;
  admissionId: string;
  wardIndentId: string | null;
  queueEntryId: string | null;
  issuedAt: string;
  issuedBy: string | null;
  totalAmount: number;
  lines: IpIssueLineDto[];
  returns: WardReturnDto[];
  /** A ward return with a line not restocked waiting for a second pharmacist: nothing is credited or written off yet. */
  pending?: PendingApproval[] | null;
  /**
   * The pharmacy's own GST registration the issue was made under: it is then the pharmacy's tax invoice to the patient,
   * collected on the IP bill. Absent for an issue under the hospital's GSTIN.
   */
  seller?: PharmacySeller | null;
}

export interface WardReturnRequest {
  lines: { ipIssueLineId: string; quantity: number; restock: boolean }[];
  reason: string;
}

export interface WardReturnCreated {
  id: string;
  number: string;
  creditAmount: number;
}

/** Active admissions (Inpatient module) used to raise a ward indent. */
export interface AdmissionOption {
  id: string;
  admissionNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  gender: Gender;
  age: string | null;
  status: string;
  wardName: string | null;
  bedLabel: string | null;
  consultantName: string | null;
}

// ---------------------------------------------------------------------------------------------- registers

export interface ControlledRegisterRow {
  id: string;
  occurredAt: string;
  storeId: string;
  storeName: string;
  itemId: string;
  itemName: string;
  schedule: DrugSchedule;
  isControlled: boolean;
  batchNumber: string;
  expiryDate: string | null;
  movementType: StockMovementType;
  quantityIn: number;
  quantityOut: number;
  balanceAfter: number;
  patientName: string | null;
  patientUhid: string | null;
  patientAddress: string | null;
  prescriberName: string | null;
  prescriberRegistrationNumber: string | null;
  prescriptionNumber: string | null;
  referenceNumber: string | null;
  recordedBy: string | null;
  /** A line written from a paper entry says so here, with the paper's time and its invoice. */
  remarks: string | null;
}

export interface ScheduleHRegisterRow {
  issuedAt: string;
  documentNumber: string;
  source: string;
  patientName: string | null;
  prescriberName: string | null;
  prescriptionNumber: string | null;
  itemName: string;
  batchNumber: string;
  quantity: number;
}

export interface RegisterFilters {
  storeId?: string;
  itemId?: string;
  schedule?: DrugSchedule;
  from?: string;
  to?: string;
  page?: number;
}

// ---------------------------------------------------------------------------------------------- refills and dashboard

export interface RefillRequestDto {
  id: string;
  number: string;
  queueEntryId: string;
  prescriptionNumber: string;
  patientId: string;
  patientName: string;
  uhid: string;
  channel: RefillChannel;
  status: RefillStatus;
  requestedAt: string;
  preferredPickupDate: string | null;
  notes: string | null;
  rejectReason: string | null;
  refillEntryId: string | null;
}

export interface PharmacyDashboard {
  pendingOutpatient: number;
  pendingInpatient: number;
  partiallyDispensed: number;
  pendingWardIndents: number;
  pendingRefills: number;
  salesToday: number;
  salesAmountToday: number;
  refundsToday: number;
  byMode: { mode: PaymentMode; amount: number; count: number }[];
  nearExpiryBatches: number;
  nearExpiryValueAtMrp: number;
  nearExpiry: ExpiringBatch[];
  averageWaitMinutes: number | null;
}

// ---------------------------------------------------------------------------------------------- queries

const BASE = '/api/v1/pharmacy';
export const PAGE_SIZE = 25;

export interface QueueFilters {
  status?: QueueEntryStatus;
  inpatient?: boolean;
  includeClosed?: boolean;
  search?: string;
  page?: number;
}

export const pharmacyKeys = {
  all: ['pharmacy'] as const,
  queue: ['pharmacy', 'queue'] as const,
  sales: ['pharmacy', 'sales'] as const,
  stock: ['pharmacy', 'stock'] as const,
  ward: ['pharmacy', 'ward'] as const,
  refills: ['pharmacy', 'refills'] as const,
  dashboard: ['pharmacy', 'dashboard'] as const,
};

/**
 * What the allergy and interaction check finds before a hand-over (nothing is saved; the hand-over is checked again): a
 * dispensing of the products chosen, a counter sale to the customer, a refill before it is approved.
 */
export const dispensingSafetyQueries = {
  /** `paperAt`: the time on the paper when the dispensing is entered from a paper sale (the day since signing is measured to it). */
  dispensing: (entryId: string, lines: DispensingSafetyCheckLine[], paperAt?: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'queue', 'safety', entryId, lines, paperAt ?? null],
      queryFn: ({ signal }) =>
        api.post<DispensingSafetyCheck>(`${BASE}/queue/${entryId}/safety-check`, { lines, paperAt }, { signal }),
      retry: false,
      staleTime: 15_000,
    }),
  counterSale: (patientId: string | null, itemIds: string[]) =>
    queryOptions({
      queryKey: ['pharmacy', 'sales', 'safety', patientId, itemIds],
      queryFn: ({ signal }) =>
        api.post<DispensingSafetyCheck>(`${BASE}/sales/safety-check`, { patientId, itemIds }, { signal }),
      retry: false,
      staleTime: 15_000,
    }),
  refill: (requestId: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'refills', 'safety', requestId],
      queryFn: ({ signal }) =>
        api.post<DispensingSafetyCheck>(`${BASE}/refills/${requestId}/safety-check`, undefined, { signal }),
      retry: false,
      staleTime: 0,
    }),
};

export const pharmacyQueries = {
  dashboard: (storeId?: string | null) =>
    queryOptions({
      queryKey: ['pharmacy', 'dashboard', storeId ?? null],
      queryFn: ({ signal }) => api.get<PharmacyDashboard>(`${BASE}/dashboard`, { query: { storeId }, signal }),
      refetchInterval: 60_000,
    }),
  queue: (filters: QueueFilters) =>
    queryOptions({
      queryKey: ['pharmacy', 'queue', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<QueueListItem>>(`${BASE}/queue`, { query: { ...filters, pageSize: 50 }, signal }),
      placeholderData: keepPreviousData,
      refetchInterval: 30_000,
    }),
  entry: (id: string, storeId?: string | null) =>
    queryOptions({
      queryKey: ['pharmacy', 'queue', 'detail', id, storeId ?? null],
      queryFn: ({ signal }) => api.get<QueueEntryDetail>(`${BASE}/queue/${id}`, { query: { storeId }, signal }),
    }),
  stock: (storeId: string, search: string, inStockOnly = false, take = 30) =>
    queryOptions({
      queryKey: ['pharmacy', 'stock', storeId, search, inStockOnly, take],
      queryFn: ({ signal }) =>
        api.get<PharmacyStockRow[]>(`${BASE}/stock`, { query: { storeId, search, inStockOnly, take }, signal }),
      staleTime: 10_000,
    }),
  batches: (storeId: string, itemId: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'stock', 'batches', storeId, itemId],
      queryFn: ({ signal }) => api.get<BatchStock[]>(`${BASE}/stock/batches`, { query: { storeId, itemId }, signal }),
      staleTime: 10_000,
    }),
  sales: (filters: SaleFilters) =>
    queryOptions({
      queryKey: ['pharmacy', 'sales', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<PharmacySaleListItem>>(`${BASE}/sales`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  sale: (id: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'sales', 'detail', id],
      queryFn: ({ signal }) => api.get<PharmacySaleDetail>(`${BASE}/sales/${id}`, { signal }),
    }),
  saleReturns: (id: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'sales', 'returns', id],
      queryFn: ({ signal }) => api.get<SaleReturnDto[]>(`${BASE}/sales/${id}/returns`, { signal }),
    }),
  wardIndents: (filters: {
    status?: WardIndentStatus;
    admissionId?: string;
    includeClosed?: boolean;
    search?: string;
    page?: number;
  }) =>
    queryOptions({
      queryKey: ['pharmacy', 'ward', 'indents', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<WardIndentListItem>>(`${BASE}/ward-indents`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
      refetchInterval: 30_000,
    }),
  wardIndent: (id: string, storeId?: string | null) =>
    queryOptions({
      queryKey: ['pharmacy', 'ward', 'indent', id, storeId ?? null],
      queryFn: ({ signal }) => api.get<WardIndentDetail>(`${BASE}/ward-indents/${id}`, { query: { storeId }, signal }),
    }),
  ipIssues: (filters: { admissionId?: string; patientId?: string; search?: string; page?: number }) =>
    queryOptions({
      queryKey: ['pharmacy', 'ward', 'issues', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<IpIssueListItem>>(`${BASE}/ip-issues`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  ipIssue: (id: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'ward', 'issue', id],
      queryFn: ({ signal }) => api.get<IpIssueDetail>(`${BASE}/ip-issues/${id}`, { signal }),
    }),
  controlledRegister: (filters: RegisterFilters) =>
    queryOptions({
      queryKey: ['pharmacy', 'registers', 'controlled', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<ControlledRegisterRow>>(`${BASE}/registers/controlled`, {
          query: { ...filters, pageSize: 50 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  scheduleHRegister: (filters: RegisterFilters) =>
    queryOptions({
      queryKey: ['pharmacy', 'registers', 'schedule-h', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<ScheduleHRegisterRow>>(`${BASE}/registers/schedule-h`, {
          query: { storeId: filters.storeId, from: filters.from, to: filters.to, page: filters.page, pageSize: 50 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  refills: (status: RefillStatus | undefined, page: number) =>
    queryOptions({
      queryKey: ['pharmacy', 'refills', status ?? 'all', page],
      queryFn: ({ signal }) =>
        api.get<PagedResult<RefillRequestDto>>(`${BASE}/refills`, {
          query: { status, page, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  admissions: (search: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'admissions', search],
      queryFn: ({ signal }) =>
        api.get<PagedResult<AdmissionOption>>('/api/v1/inpatient/admissions', {
          query: { search, activeOnly: true, pageSize: 10 },
          signal,
        }),
      staleTime: 30_000,
    }),
};

// ---------------------------------------------------------------------------------------------- commands

/** The card/UPI terminal of the pharmacy counter (see `TerminalSaleDialog`). */
export const pharmacyTerminalApi: TerminalSaleApi = {
  queryKey: ['pharmacy', 'terminal-sales'],
  start: (request: StartTerminalSaleRequest, options) =>
    api.post<CounterTerminalSale>(`${BASE}/terminal-sales`, request, options),
  get: (id, signal) => api.get<CounterTerminalSale>(`${BASE}/terminal-sales/${id}`, { signal }),
  cancel: (id, note) =>
    api.post<CounterTerminalSale>(`${BASE}/terminal-sales/${id}/cancel`, note ? { note } : undefined),
  unused: (signal) => api.get<CounterTerminalSale[]>(`${BASE}/terminal-sales/unused`, { signal }),
};

export const pharmacyApi = {
  dispense: (entryId: string, body: DispenseRequest) =>
    api.post<PharmacySaleCreated>(`${BASE}/queue/${entryId}/dispense`, body),
  /**
   * Closes the entry: what is still outstanding will not be dispensed. An out-patient prescription of a visit says why
   * (`remainder`) where the facility enforces the out-patient steps: 400 on `remainder` otherwise.
   */
  closeEntry: (entryId: string, reason: string, remainder: PharmacyRemainder | null = null) =>
    api.post<void>(`${BASE}/queue/${entryId}/close`, remainder ? { reason, remainder } : { reason }),
  /** The prescription was dispensed on paper during a downtime: it leaves the queue as dispensed. */
  dispensedOnPaper: (entryId: string, body: { at: string; invoiceNumber: string | null; note: string | null }) =>
    api.post<void>(`${BASE}/queue/${entryId}/dispensed-on-paper`, body),
  acknowledgeOverride: (entryId: string, lineId: string, note: string | null) =>
    api.post<void>(`${BASE}/queue/${entryId}/lines/${lineId}/acknowledge-override`, { note }),
  /** 422 `refill.prescriber_registration_lapsed` over a doctor whose registration has lapsed: send again with `overrideReason` (the clinical reason, at least 10 characters). */
  authorizeRefills: (
    entryId: string,
    body: { refills: number; validUntil: string; note: string; overrideReason?: string },
  ) => api.post<void>(`${BASE}/queue/${entryId}/refills`, body),
  counterSale: (body: CounterSaleRequest) => api.post<PharmacySaleCreated>(`${BASE}/sales/counter`, body),
  collectPayment: (saleId: string, body: SalePayment) => api.post<void>(`${BASE}/sales/${saleId}/payments`, body),
  /**
   * A return: made at once (201, the return) when it is restocked and set against the balance due; asked for (202, the
   * approval request) when it pays money out or writes stock off. 403 `pharmacy.return_own_sale` for whoever sold it.
   */
  returnSale: (saleId: string, body: SaleReturnRequest) =>
    api.post<SaleReturnCreated | ApprovalRequestDto>(`${BASE}/sales/${saleId}/returns`, body),
  /** Asks for a same-day cancellation (202): someone who approves refunds decides. 403 `pharmacy.cancel_own_sale` for whoever sold it. */
  cancelSale: (saleId: string, reason: string) =>
    api.post<ApprovalRequestDto>(`${BASE}/sales/${saleId}/cancel`, { reason }),
  raiseWardIndent: (body: RaiseWardIndentRequest) =>
    api.post<{ id: string; number: string }>(`${BASE}/ward-indents`, body),
  cancelWardIndent: (id: string, reason: string) => api.post<void>(`${BASE}/ward-indents/${id}/cancel`, { reason }),
  /**
   * Issues to an admitted patient. A medicine with no prescription line behind it that is not on the patient's ward chart gets
   * the allergy and interaction check: what stops it is refused with no way over it (422 `medication.order_required`, the
   * findings in `data`), as no doctor ordered it; once the doctor has written the order, it is issued as any medicine on the
   * chart.
   */
  issueToWard: (body: IpIssueRequest) => api.post<IpIssueCreated>(`${BASE}/ip-issues`, body),
  /** A ward return: made at once (201) when restocked; asked for (202) when a line is not restocked, for a second pharmacist. */
  wardReturn: (issueId: string, body: WardReturnRequest) =>
    api.post<WardReturnCreated | ApprovalRequestDto>(`${BASE}/ip-issues/${issueId}/returns`, body),
  /**
   * Asks for a cash refund of a ward return's paid credit at the IP pharmacy counter (202): a second pharmacist approves
   * it in Approvals, and the approval pays it out of the pharmacy till against a bill of the returns.
   */
  ipReturnRefund: (issueId: string, returnId: string, reason: string) =>
    api.post<ApprovalRequestDto>(`${BASE}/ip-issues/${issueId}/returns/${returnId}/refund`, { reason }),
  requestRefill: (body: { queueEntryId: string; preferredPickupDate: string | null; notes: string | null }) =>
    api.post<{ id: string; number: string }>(`${BASE}/refills`, body),
  /**
   * Approves a refill request. It is checked for allergies and interactions first (422 `pharmacy.safety_block` with what was
   * found): `safetyOverrideReason` is the clinical reason for queuing it anyway. As `authorizeRefills`, it is refused in the
   * name of a doctor whose registration has lapsed (422 `refill.prescriber_registration_lapsed`) until `overrideReason` is
   * given. Both reasons are audited at Critical.
   */
  approveRefill: (id: string, reasons?: { overrideReason?: string | null; safetyOverrideReason?: string | null }) =>
    api.post<{ queueEntryId: string; safetyAlerts?: DispensingAlert[] }>(
      `${BASE}/refills/${id}/approve`,
      reasons?.overrideReason || reasons?.safetyOverrideReason
        ? {
            ...(reasons.overrideReason ? { overrideReason: reasons.overrideReason } : {}),
            ...(reasons.safetyOverrideReason ? { safetyOverrideReason: reasons.safetyOverrideReason } : {}),
          }
        : undefined,
    ),
  rejectRefill: (id: string, reason: string) => api.post<void>(`${BASE}/refills/${id}/reject`, { reason }),
  exportRegister: (kind: 'controlled' | 'schedule-h', filters: RegisterFilters) =>
    api.blob(`${BASE}/registers/${kind}/export`, {
      query:
        kind === 'controlled'
          ? {
              storeId: filters.storeId,
              itemId: filters.itemId,
              schedule: filters.schedule,
              from: filters.from,
              to: filters.to,
            }
          : { storeId: filters.storeId, from: filters.from, to: filters.to },
      timeoutMs: 120_000,
    }),
};
