import type { PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';

/** Where a maker-checker request stands. */
export type ApprovalStatus = 'Pending' | 'Approved' | 'Rejected' | 'Withdrawn' | 'Failed';

/** The inbox's lists: waiting for my decision, asked for by me, or about one record. */
export type ApprovalView = 'ToDecide' | 'Mine' | 'Subject';

export interface ApprovalDetail {
  label: string;
  value: string;
}

/**
 * A change one person asked for and another must approve before it is made (credit notes, write-offs, patient merges,
 * lab report corrections).
 * The server decides what each user sees and may do: `canDecide` is false for the person who asked.
 */
export interface ApprovalRequestDto {
  id: string;
  kind: string;
  title: string;
  summary: string;
  details: ApprovalDetail[];
  reason: string;
  status: ApprovalStatus;
  isExpired: boolean;
  subjectType: string;
  subjectId: string;
  patientId: string | null;
  requestedBy: string;
  requestedByName: string;
  requestedAt: string;
  expiresAt: string;
  decidedBy: string | null;
  decidedByName: string | null;
  decidedAt: string | null;
  decisionNote: string | null;
  /**
   * What the approval made (a credit note's number), or why the change could not be made. Never a secret: an approved
   * temporary password goes to the account's holder, and this says only where.
   */
  outcome: string | null;
  canDecide: boolean;
  canWithdraw: boolean;
  version: number;
}

export interface ApprovalFilters {
  view: ApprovalView;
  status?: ApprovalStatus;
  subjectType?: string;
  subjectId?: string;
  page?: number;
}

/**
 * What waits for this user's decision on an enrolled HC360 Desktop: changes to access, accounts, settings and devices
 * (SRS SEC-08). The list leaves them out in a browser, so the inbox says how many there are and where to decide them.
 */
export interface ApprovalsOnDesktopDto {
  waiting: number;
}

export const approvalKeys = {
  all: ['approvals'] as const,
  onDesktop: ['approvals', 'on-desktop'] as const,
  list: (filters: ApprovalFilters) => ['approvals', 'list', filters] as const,
  detail: (id: string) => ['approvals', 'detail', id] as const,
};

export const approvalQueries = {
  list: (filters: ApprovalFilters) =>
    queryOptions({
      queryKey: approvalKeys.list(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<ApprovalRequestDto>>('/api/v1/approvals', { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  onDesktop: () =>
    queryOptions({
      queryKey: approvalKeys.onDesktop,
      queryFn: ({ signal }) => api.get<ApprovalsOnDesktopDto>('/api/v1/approvals/on-desktop', { signal }),
    }),
  detail: (id: string) =>
    queryOptions({
      queryKey: approvalKeys.detail(id),
      queryFn: ({ signal }) => api.get<ApprovalRequestDto>(`/api/v1/approvals/${id}`, { signal }),
    }),
};

export const approvalsApi = {
  /** Makes the change: 422 `approval.stale` when the record changed since it was asked for, `approval.self` (403) for the maker. */
  approve: (id: string, note: string | null, version: number) =>
    api.post<ApprovalRequestDto>(`/api/v1/approvals/${id}/approve`, { note, version }),
  reject: (id: string, reason: string, version: number) =>
    api.post<ApprovalRequestDto>(`/api/v1/approvals/${id}/reject`, { reason, version }),
  withdraw: (id: string, version: number) =>
    api.post<ApprovalRequestDto>(`/api/v1/approvals/${id}/withdraw`, { version }),
};

export const APPROVAL_STATUS_LABEL: Record<ApprovalStatus, string> = {
  Pending: 'Waiting for approval',
  Approved: 'Approved',
  Rejected: 'Rejected',
  Withdrawn: 'Withdrawn',
  Failed: 'Approved, not made',
};

/**
 * Who may ask for or decide a change of each kind: the inbox is for them. Kept with the server's kinds
 * (IApprovalAction): credit notes and write-offs, money not received and refunds not paid out, patient merges, lab
 * report corrections, death certificates a second doctor confirms, goods receipts posted into stock or priced above their
 * purchase order, the pharmacy's
 * cancellations, returns, ward returns not restocked and cash refunds of paid ward returns, the masters, access and plans approved only here, and changes
 * to accounts and administration desktops, the drug-safety tables loosened, the billing desk's discount limits raised,
 * charges cancelled, cash shortages and doctors' consultation fees, and the patient's record: its identity, a VIP
 * restriction lifted, the deceased status, a sensitive category, DNR, an allergy and a stay's MLC flag; discharge and
 * death: an absconded stay closed, a death closed pending post-mortem, a confirmed death certificate voided, an emergency
 * case closed as absconded or as died without its confirmed certificate; a visit the
 * doctor has started, cancelled at the desk; an implant or consumable line corrected after the operation started; and
 * HR: a salary's bank account or payment mode, a salary structure, a payroll earning or override, an imported file with
 * earnings, a deduction taken off, and a leave credit;
 * a sentinel event closed or re-graded out of sentinel, a personal data breach closed or patients taken off its notification
 * list, and a bulk campaign scheduled.
 * Every kind's approving permission is in it
 * (approvalsMenu.test.ts).
 */
export const APPROVAL_PERMISSIONS = [
  'billing.refunds.request',
  'billing.refunds.approve',
  'patients.merge',
  'lab.results.verify',
  // A doctor who certifies a death withdraws a confirmation they asked for; a second doctor confirms it.
  'mrd.deaths.certify',
  'mrd.deaths.confirm',
  // The store sends a goods receipt for approval (and may withdraw it); someone else checks it and posts it into stock.
  'purchase.grn.receive',
  'purchase.entry',
  'purchase.grn.approve',
  // Approved only here: prices, tariffs, packages, fee-sharing and payer plans; access given to a user or a role, and a
  // temporary password to hand over, a two-step verification reset, another user's contact details, a practitioner
  // link, a linked doctor's registration and another administration desktop (admin.grants.approve); a drug handled less
  // strictly; the plan a stay is billed on. Every approving permission the server has is in this list
  // (approvalsMenu.test.ts checks it against serverAccess.json), so whoever may approve a change can find it.
  'masters.prices.approve',
  'admin.grants.approve',
  'inventory.drug_class.approve',
  'billing.discounts.approve',
  // How long the audit trail is kept, and a purge of the months it no longer keeps: one super administrator asks,
  // another approves.
  'admin.system.manage',
  // A setting that loosens a control, or changes where money, patients' data or alerts go: one administrator asks,
  // another who may change settings approves.
  'admin.settings.manage',
  // A pharmacist asks for a cancellation or a return paying money out (someone who approves refunds decides, above), and
  // withdraws it; a ward return not restocked is asked for by one pharmacist who issues to the wards and approved by another,
  // and a cash refund at the IP pharmacy counter of medicine the patient paid for and the ward sent back is asked for by a
  // pharmacist and approved by the hospital administrator.
  'pharmacy.returns',
  'pharmacy.ip.issue',
  'pharmacy.ip.refund',
  'pharmacy.ip.refund.approve',
  // A drug interaction switched off or made less severe, or a maximum dose raised or switched off: whoever keeps the
  // drug-safety tables asks (and may withdraw it), the pharmacy and therapeutics committee approves.
  'clinical.templates.manage',
  'clinical.drug_safety.approve',
  // The billing desk asks for a charge's cancellation (someone who approves discounts decides, above), and a cashier's
  // shift closed short asks a supervisor (someone who approves refunds, above) to accept the shortage: each may withdraw it.
  'billing.charges.manage',
  'billing.shifts',
  // The patient's record (slice 7): the desk asks for an identity change, a VIP restriction lifted or the deceased status
  // (someone who approves identity changes, or who opens restricted records, decides); a doctor asks for a sensitive
  // category to be taken out or DNR taken off (another doctor decides); a clinician asks for an allergy to leave the
  // checks or be lowered (a prescriber decides); the admission desk asks for a stay's MLC flag to be cleared (the MLC
  // register decides). Each may withdraw it.
  'patients.register',
  'patients.identity.approve',
  // A SMART on FHIR client one administrator registered (another approves it); an analyser device one person in the lab
  // added (someone else who sets up connections approves it). Each may withdraw it.
  'fhir.clients.manage',
  'integrations.lab.connections',
  'patients.restricted.read',
  'patients.sensitive.manage',
  'clinical.alerts.manage',
  'clinical.encounters.sign',
  'clinical.allergies.manage',
  'clinical.prescriptions.sign',
  'inpatient.admissions.admit',
  'mrd.mlc.register',
  // Downtime: a back-entry past its window (the in-charge asks once with the tally; whoever approves late back-entry
  // decides).
  'patients.back_entry.approve',
  // Discharge and death (slice 8): the ward asks for an absconded patient's stay to be closed (the nurse in charge
  // decides) or a medico-legal death's before its certificate (a doctor who confirms certificates decides); the certifier
  // asks to void a confirmed death certificate (another doctor who confirms certificates decides). Each may withdraw it.
  'inpatient.admissions.discharge',
  'nursing.in_charge',
  // The emergency department (wave 3): the doctor asks for a case to be closed as absconded (another doctor of the
  // department decides) or as died without its confirmed certificate (a doctor who confirms certificates decides, above).
  // Each may withdraw it.
  'clinical.er.disposition',
  // A visit the doctor has started, cancelled at the desk (slice 15): the desk asks (and may withdraw it), a front-office
  // supervisor or the treating doctor decides.
  'visits.manage',
  'visits.cancel.approve',
  // The theatre (slice 10): the OT team asks for an implant or consumable line to be corrected after the operation has
  // started; the OT in-charge decides. Each may withdraw it.
  'ot.materials.record',
  'ot.materials.approve',
  // Slice 14: the quality team asks to close a sentinel or never event, or re-grade one out of sentinel (the quality
  // manager decides, never the incident's reporter); the breach team asks to close a breach or take patients off its
  // notification list (the Data Protection Officer decides); someone who sends campaigns asks to schedule one (someone
  // other than its author decides). Each may withdraw it.
  'quality.incidents.manage',
  'quality.incidents.approve',
  'privacy.breaches.manage',
  'privacy.breaches.approve',
  'crm.campaigns.send',
  'crm.campaigns.approve',
  // Insurance money (slice 12): the insurance desk asks for a write-off of what the insurer deducted or rejected
  // (someone who approves insurance write-offs decides), and records an amount the insurer approved on a
  // pre-authorisation (another insurance desk user checks it). Each may withdraw it.
  'insurance.claims.manage',
  'insurance.claims.writeoff.approve',
  'insurance.preauth.manage',
  // Support services and slice 15: a canteen sale cancelled, an ambulance charge waived, a transfusion reaction lowered,
  // a dialysis patient's infection status taken off positive (each decided by whoever approves that kind).
  'canteen.cancellations.approve',
  'ambulance.waivers.approve',
  'bloodbank.reactions.approve',
  'dialysis.infection_status.approve',
  // The stores (slice 13): a recalled batch released (someone else who may release recalls decides), a transfer counted
  // short at the receiving store (someone who approves stock adjustments, and did not send it, decides), and a supplier
  // payable adjustment (someone else who approves purchases decides). A purchase return's debit note is approved like a
  // goods receipt, above. Whoever asked may withdraw it.
  'inventory.recall.release',
  'inventory.adjustments.approve',
  'purchase.manage',
  'purchase.approve',
  // A data protection impact assessment (DPDP Act s.10): whoever keeps the Significant Data Fiduciary records sends it
  // (and may withdraw it); someone else who approves them, the Data Protection Officer, decides.
  'privacy.sdf.manage',
  'privacy.sdf.approve',
  // Pay and leave (slice 11): HR asks for a salary's bank account or payment mode to change, a salary structure, an
  // earning or override, a file of inputs with earnings or a deduction taken off (someone else who approves payroll
  // decides), or a leave credit (someone else who approves leave decides). Each may withdraw it.
  'hr.employees.manage',
  'hr.payroll.process',
  'hr.payroll.approve',
  'hr.leave.approve',
  // The roster (ROS-06): a swap two colleagues agreed, or a change one asked for, is approved by whoever plans the
  // roster; the staff member asks and withdraws from self-service.
  'hr.roster.manage',
] as const;
