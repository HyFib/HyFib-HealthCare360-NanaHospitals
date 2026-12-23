import type { PagedResult, PayerType } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { BillDetail, DeviceDetails } from './api';
import type { ChargeStatus, IpAccountStatus, ProvisionalBillPurpose, ServiceCategory } from './labels';

/** In-patient accounts: /api/v1/billing/ip-accounts (IPB-01..08). */

export interface IpAccountListItem {
  id: string;
  admissionId: string;
  admissionNumber: string;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  payerType: PayerType;
  payerName: string | null;
  status: IpAccountStatus;
  admittedAt: string;
  dischargedAt: string | null;
  estimatedAmount: number;
  depositBalance: number;
  hasPackage: boolean;
  /** The surgery's approximate cost, printed on the stay's advance receipts. */
  surgeryEstimate?: number | null;
  version: number;
}

export interface IpAccountDetail {
  id: string;
  admissionId: string;
  admissionNumber: string;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  visitId: string;
  payerType: PayerType;
  payerId: string | null;
  payerName: string | null;
  tariffPlanId: string | null;
  tariffPlanName: string | null;
  policyId: string | null;
  attendingPractitionerId: string | null;
  attendingPractitionerName: string | null;
  bedServiceItemId: string | null;
  bedServiceCode: string | null;
  admittedAt: string;
  dischargeInitiatedAt: string | null;
  dischargedAt: string | null;
  status: IpAccountStatus;
  estimatedAmount: number;
  /** The surgery's approximate cost, printed on the stay's advance receipts. */
  surgeryEstimate?: number | null;
  depositReceived: number;
  depositAdjusted: number;
  depositRefunded: number;
  depositBalance: number;
  packageId: string | null;
  packageName: string | null;
  dischargeWithDuesApproved: boolean;
  dischargeApprovalReason: string | null;
  notes: string | null;
  version: number;
  /** Why the stay is free of cost by law (BNSS 2023 s.397, with the MLC entry): no advance is taken and its bills come to nothing. */
  freeTreatmentReason?: string | null;
  /** The plan the stay's payer prices its patients on: a stay on another plan was approved by a second person. */
  payerPlanId?: string | null;
  /** The payer and plan waiting for a second person, if any. */
  pendingPlan?: PendingStayPlan | null;
  /** The dues management's standing approval to discharge with dues was given for: it covers no more. */
  dischargeApprovedDues?: number | null;
  /** The package asked for the stay and waiting for a second person, if any. */
  pendingPackage?: PendingStayPackage | null;
}

/** A package asked for a stay, waiting for someone who may approve discounts. */
export interface PendingStayPackage {
  approvalId: string;
  packageId: string;
  packageCode: string | null;
  packageName: string | null;
  packagePrice: number | null;
  requestedBy: string;
  requestedAt: string;
}

/** Who pays for a stay, under which policy, and the plan that prices its services. */
export interface StayPayerTerms {
  payerType: PayerType;
  payerId: string | null;
  policyId: string | null;
  tariffPlanId: string | null;
}

export interface PendingStayPlan {
  approvalId: string;
  asked: StayPayerTerms;
  tariffPlanName: string | null;
  repriceUnbilledCharges: boolean;
  requestedBy: string;
  requestedAt: string;
}

export interface UpdateIpAccountRequest {
  estimatedAmount: number;
  payerType: PayerType;
  payerId: string | null;
  tariffPlanId: string | null;
  policyId: string | null;
  repriceUnbilledCharges: boolean;
  notes: string | null;
  version: number;
  /** For the approver, when a plan other than the payer's is asked for. */
  reason?: string | null;
}

export interface RunningBillCategory {
  category: ServiceCategory;
  items: number;
  gross: number;
  discount: number;
  tax: number;
  net: number;
}

export interface RunningBillDay {
  date: string;
  items: number;
  net: number;
}

export interface RunningBillLine {
  chargeId: string;
  serviceDate: string;
  serviceCode: string;
  description: string;
  category: ServiceCategory;
  quantity: number;
  unitPrice: number;
  netAmount: number;
  status: ChargeStatus;
  billId: string | null;
  practitionerName: string | null;
  isReturn: boolean;
  /** An implant's or another device's bill details (NPPA); null for a service. */
  device?: DeviceDetails | null;
  /** Cancelling it at the desk waits for someone else who approves discounts (an OT, procedure, implant or bed day, or a large charge). */
  cancelNeedsApproval?: boolean;
  /** When its cancellation was asked for, while that waits for approval. */
  cancellationAskedAt?: string | null;
  /** The head it is listed under on the stay's bills and on the family's provisional bill. */
  head: BillHead;
}

/** The heads of a stay's bills and of the family's provisional bill: intensive care, theatre, doctor visits and diet are all general. */
export type BillHead = 'General' | 'Laboratory' | 'Pharmacy' | 'Rooms' | 'Imaging';

/** A credit bill of the pharmacy's counter with a balance still due: the pharmacy's own invoice, never billed again here. */
export interface CounterCreditBill {
  invoiceNumber: string;
  soldAt: string;
  net: number;
  paid: number;
  due: number;
}

export interface PackageLineStatus {
  chargeId: string;
  serviceCode: string;
  description: string;
  gross: number;
  covered: number;
  excess: number;
}

export interface PackageStatus {
  packageId: string;
  code: string;
  name: string;
  packagePrice: number;
  actuals: number;
  covered: number;
  excess: number;
  variance: number;
  lines: PackageLineStatus[];
}

export interface InsuranceEstimate {
  payerId: string | null;
  payerName: string | null;
  coverageLimit: number | null;
  coPayPercent: number;
  payerShare: number;
  patientShare: number;
  /** The approval applies under another policy of the patient with the payer than the stay's (a renewal, a second policy). */
  note?: string | null;
}

export interface RunningBill {
  ipAccountId: string;
  admissionNumber: string;
  status: IpAccountStatus;
  byCategory: RunningBillCategory[];
  byDate: RunningBillDay[];
  lines: RunningBillLine[];
  grossTotal: number;
  discountTotal: number;
  taxTotal: number;
  netTotal: number;
  unbilledNet: number;
  billedNet: number;
  estimatedPatientPayable: number;
  paidOnBills: number;
  depositBalance: number;
  estimatedBalance: number;
  estimatedAmount: number;
  package: PackageStatus | null;
  insurance: InsuranceEstimate | null;
  returnsNet: number;
  /** Why the stay is free of cost by law: the estimate the patient pays is nothing. */
  freeTreatmentReason?: string | null;
  /** The pharmacy counter's credit bills of the stay still owed: in none of the amounts above, which are the hospital's. */
  pharmacyCredits?: CounterCreditBill[] | null;
}

export interface SettlementResult {
  /** None for a stay whose interim bills took every service (or with no services): it has no final bill. */
  finalBillId: string | null;
  advanceAdjusted: number;
  remainingDue: number;
  refundId: string | null;
  refundRequested: number;
}

export interface ClearanceDto {
  cleared: boolean;
  outstanding: number;
  reason: string | null;
  unbilledCount: number;
  unbilledAmount: number;
  hasFinalBill: boolean;
  patientDue: number;
  depositBalance: number;
  /**
   * Management's approval to discharge with dues stands and covers what the stay owes now. One given for less than the stay
   * has come to owe since does not, and may be given again.
   */
  dischargeWithDuesApproved: boolean;
  /** Every service is on a finalized interim bill: a final bill would hold nothing, so none is needed. */
  billedOnInterimBills: boolean;
  /** Returns after a final bill a payer or a package shared: credited on it (`finalBillId`), not billed; they hold nothing up. */
  returnsToCreditCount?: number;
  returnsToCreditAmount?: number;
  finalBillId?: string | null;
  /** The dues the standing approval to discharge with dues was given for, if one stands. */
  dischargeApprovedDues?: number | null;
}

/** A provisional bill recorded as sent (G11): its number `{IP number}/PB/{n}`, purpose, time, A to E and its PDF. */
export interface ProvisionalBillSummary {
  id: string;
  number: string;
  sequence: number;
  purpose: ProvisionalBillPurpose;
  asAt: string;
  netCharges: number;
  nonPayable: number;
  presented: number;
  approvedSoFar: number;
  furtherRequested: number;
  fileId: string;
  fileName: string;
  recordedBy: string | null;
}

/** A head of the cashless request form with its lines' amounts: net, of which not payable, and presented. */
export interface ProvisionalHead {
  head: string;
  name: string;
  roomPricing: string;
  charges: number;
  discount: number;
  tax: number;
  net: number;
  nonPayable: number;
  presented: number;
}

/**
 * The stay's provisional bill as it would be now (G11), the parts the screen shows: the final bill's lines and totals as
 * the final bill would have them at this time, under the cashless form's heads, with A (the charges), B (not payable by
 * the payer), C = A − B (presented), D (approved so far) and E = C − D (further approval asked). Reading it saves nothing.
 */
export interface ProvisionalBillPreview {
  sequence: number;
  purpose: ProvisionalBillPurpose;
  asAt: string;
  stay: { admissionNumber: string };
  cover: {
    payer: string | null;
    tpa: string | null;
    coPayPercent: number;
    preAuth: { id: string; number: string; approvedSoFar: number } | null;
  };
  lines: { nonPayableReason: string | null }[];
  heads: ProvisionalHead[];
  totals: {
    netAmount: number;
    netCharges: number;
    nonPayable: number;
    presented: number;
    approvedSoFar: number;
    furtherRequested: number;
  };
  patientShare: {
    nonPayable: number;
    coPayPercent: number;
    coPay: number;
    estimated: number;
    depositHeld: number;
    balance: number;
  };
  earlier: ProvisionalBillSummary[];
}

/** The provisional bill as it would be now, a server document: `<path>/document` prints it and `<path>/pdf` downloads it. */
export const provisionalBillPath = (accountId: string) => `/api/v1/billing/ip-accounts/${accountId}/provisional-bill`;

/** A provisional bill as it was sent: `<path>/pdf` is its PDF, kept when it was recorded. */
export const sentProvisionalBillPath = (accountId: string, billId: string) =>
  `/api/v1/billing/ip-accounts/${accountId}/provisional-bills/${billId}`;

export interface IpAccountFilters {
  status?: IpAccountStatus;
  search?: string;
  page?: number;
}

export const ipKeys = {
  all: ['billing', 'ip'] as const,
  account: (id: string) => ['billing', 'ip', 'account', id] as const,
};

export const ipQueries = {
  accounts: (filters: IpAccountFilters) =>
    queryOptions({
      queryKey: [...ipKeys.all, 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<IpAccountListItem>>('/api/v1/billing/ip-accounts', {
          query: { pageSize: 25, ...filters },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  account: (id: string) =>
    queryOptions({
      queryKey: ipKeys.account(id),
      queryFn: ({ signal }) => api.get<IpAccountDetail>(`/api/v1/billing/ip-accounts/${id}`, { signal }),
    }),
  runningBill: (id: string) =>
    queryOptions({
      queryKey: [...ipKeys.account(id), 'running-bill'],
      queryFn: ({ signal }) => api.get<RunningBill>(`/api/v1/billing/ip-accounts/${id}/running-bill`, { signal }),
    }),
  packageStatus: (id: string) =>
    queryOptions({
      queryKey: [...ipKeys.account(id), 'package'],
      // No package assigned comes back as an empty body.
      queryFn: async ({ signal }) =>
        (await api.get<PackageStatus | null | undefined>(`/api/v1/billing/ip-accounts/${id}/package-status`, {
          signal,
        })) ?? null,
    }),
  clearance: (id: string) =>
    queryOptions({
      queryKey: [...ipKeys.account(id), 'clearance'],
      queryFn: ({ signal }) => api.get<ClearanceDto>(`/api/v1/billing/ip-accounts/${id}/clearance`, { signal }),
    }),
  provisionalBill: (id: string, purpose: ProvisionalBillPurpose) =>
    queryOptions({
      queryKey: [...ipKeys.account(id), 'provisional-bill', purpose],
      queryFn: ({ signal }) => api.get<ProvisionalBillPreview>(provisionalBillPath(id), { query: { purpose }, signal }),
    }),
  provisionalBills: (id: string) =>
    queryOptions({
      queryKey: [...ipKeys.account(id), 'provisional-bills'],
      queryFn: ({ signal }) =>
        api.get<ProvisionalBillSummary[]>(`/api/v1/billing/ip-accounts/${id}/provisional-bills`, { signal }),
    }),
};

export const ipApi = {
  /** The surgery's approximate cost, for the stay's advance receipts; null or 0 removes it. */
  estimateSurgery: (id: string, amount: number | null, version: number) =>
    api.put<void>(`/api/v1/billing/ip-accounts/${id}/surgery-estimate`, { amount, version }),
  /** Nothing when saved; the request when a plan other than the payer's waits for a second person. */
  update: (id: string, request: UpdateIpAccountRequest) =>
    api.put<ApprovalRequestDto | undefined>(`/api/v1/billing/ip-accounts/${id}`, request),
  /**
   * Takes the stay's package off at once (`null`, nothing comes back); a package chosen is a concession and waits for someone
   * who may approve discounts (`billing.ip_package`), the stay unchanged until then: the request comes back (202).
   */
  assignPackage: (id: string, packageId: string | null, version: number, reason?: string) =>
    api.put<ApprovalRequestDto | undefined>(`/api/v1/billing/ip-accounts/${id}/package`, {
      packageId,
      version,
      ...(reason ? { reason } : {}),
    }),
  createInterimBill: (id: string, upTo: string | null) =>
    api.post<BillDetail>(`/api/v1/billing/ip-accounts/${id}/interim-bills`, { upTo }),
  prepareFinalBill: (id: string) => api.post<BillDetail>(`/api/v1/billing/ip-accounts/${id}/final-bill`),
  settle: (id: string, idempotencyKey?: string) =>
    api.post<SettlementResult>(`/api/v1/billing/ip-accounts/${id}/settle`, undefined, { idempotencyKey }),
  /** Made on the account as it was read (`version`): refused (409) if the account changed since, e.g. a discharge revoked. */
  approveDischargeWithDues: (id: string, reason: string, version: number) =>
    api.post<void>(`/api/v1/billing/ip-accounts/${id}/discharge-approval`, { reason, version }),
  /**
   * Records the provisional bill as sent now: numbered next in the stay, its PDF kept and added to the pre-auth's
   * documents. Nothing is recorded when the PDF cannot be made (503 `pdf.unavailable`); two desks recording at once get a
   * conflict (409) instead of one number twice.
   */
  recordProvisionalBill: (id: string, purpose: ProvisionalBillPurpose) =>
    api.post<ProvisionalBillSummary>(`/api/v1/billing/ip-accounts/${id}/provisional-bills`, { purpose }),
};
