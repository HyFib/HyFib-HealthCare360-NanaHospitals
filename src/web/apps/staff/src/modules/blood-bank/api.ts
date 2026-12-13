import type { Address, BloodGroup, Gender, PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { ChargeStatus } from '@/modules/ot/shared/types';

// ---------------------------------------------------------------- enums (JSON strings)

export const COMPONENT_TYPES = ['WholeBlood', 'PRBC', 'FFP', 'PlateletConcentrate', 'Cryoprecipitate'] as const;
export type BloodComponentType = (typeof COMPONENT_TYPES)[number];

export const UNIT_STATUSES = ['Quarantine', 'Available', 'Reserved', 'Issued', 'Discarded', 'Expired'] as const;
export type BloodUnitStatus = (typeof UNIT_STATUSES)[number];

export const TTI_RESULTS = ['Pending', 'NonReactive', 'Reactive'] as const;
export type TtiResult = (typeof TTI_RESULTS)[number];

export const DONATION_TYPES = ['Voluntary', 'Replacement'] as const;
export type DonationType = (typeof DONATION_TYPES)[number];

export const BAG_TYPES = ['Single', 'Double', 'Triple', 'Quadruple'] as const;
export type BloodBagType = (typeof BAG_TYPES)[number];

export const DONATION_STATUSES = ['Collected', 'Separated', 'Discarded'] as const;
export type DonationStatus = (typeof DONATION_STATUSES)[number];

export type DonorEligibilityOutcome = 'Eligible' | 'TemporarilyDeferred' | 'PermanentlyDeferred';

export const URGENCIES = ['Routine', 'Urgent', 'Emergency'] as const;
export type BloodRequestUrgency = (typeof URGENCIES)[number];

/** Closed: part of it issued, and the rest no longer to come. */
export const REQUEST_STATUSES = [
  'Pending',
  'InProcess',
  'Ready',
  'PartiallyIssued',
  'Issued',
  'Closed',
  'Cancelled',
] as const;
export type BloodRequestStatus = (typeof REQUEST_STATUSES)[number];

export const CROSSMATCH_METHODS = ['ImmediateSpin', 'AntiHumanGlobulin', 'GelCard', 'Electronic'] as const;
export type CrossmatchMethod = (typeof CROSSMATCH_METHODS)[number];

export const CROSSMATCH_RESULTS = ['Compatible', 'Incompatible'] as const;
export type CrossmatchResult = (typeof CROSSMATCH_RESULTS)[number];

export const REACTION_SYMPTOMS = [
  'Fever',
  'ChillsRigors',
  'Urticaria',
  'Itching',
  'Flushing',
  'Dyspnoea',
  'Wheeze',
  'Hypotension',
  'Hypertension',
  'Tachycardia',
  'ChestPain',
  'BackPain',
  'Haemoglobinuria',
  'Oliguria',
  'NauseaVomiting',
  'Other',
] as const;
export type ReactionSymptom = (typeof REACTION_SYMPTOMS)[number];

export const REACTION_TYPES = [
  'Unclassified',
  'FebrileNonHaemolytic',
  'AllergicMinor',
  'Anaphylactic',
  'AcuteHaemolytic',
  'DelayedHaemolytic',
  'TransfusionAssociatedCirculatoryOverload',
  'TransfusionRelatedAcuteLungInjury',
  'BacterialContamination',
  'Hypotensive',
  'Other',
] as const;
export type ReactionType = (typeof REACTION_TYPES)[number];

export const REACTION_SEVERITIES = ['Mild', 'Moderate', 'Severe', 'LifeThreatening', 'Death'] as const;
export type ReactionSeverity = (typeof REACTION_SEVERITIES)[number];

/** How sure the blood bank is that the transfusion caused the reaction, weakest to strongest (ISBT, HvPI). */
export const REACTION_IMPUTABILITIES = [
  'NotAssessed',
  'Excluded',
  'Unlikely',
  'Possible',
  'Probable',
  'Definite',
] as const;
export type ReactionImputability = (typeof REACTION_IMPUTABILITIES)[number];

export const REACTION_STATUSES = ['Reported', 'UnderInvestigation', 'Closed'] as const;
export type ReactionStatus = (typeof REACTION_STATUSES)[number];

/** Every ABO/Rh(D) group except Unknown, in the order used on screens and labels. */
export const KNOWN_GROUPS = [
  'APositive',
  'ANegative',
  'BPositive',
  'BNegative',
  'ABPositive',
  'ABNegative',
  'OPositive',
  'ONegative',
  'BombayPositive',
  'BombayNegative',
] as const satisfies readonly BloodGroup[];
export type KnownBloodGroup = (typeof KNOWN_GROUPS)[number];

// ---------------------------------------------------------------- DTOs (mirror Features/BloodBank/*Contracts.cs)

/** Grouping-independent TTI panel; the server also sends computed flags, which the screens recompute. */
export interface TtiPanel {
  hiv: TtiResult;
  hbsAg: TtiResult;
  hcv: TtiResult;
  syphilis: TtiResult;
  malaria: TtiResult;
}

export interface BloodUnitDto {
  id: string;
  unitNumber: string;
  donationId: string;
  componentType: BloodComponentType;
  bloodGroup: BloodGroup;
  volumeMl: number;
  collectedAt: string;
  expiresAt: string;
  status: BloodUnitStatus;
  tti: TtiPanel;
  storageLocation: string | null;
  reservedForRequestId: string | null;
  issuedAt: string | null;
  discardReason: string | null;
  isExpired: boolean;
  /** In quarantine with results that clear it, until a second officer verifies them. */
  awaitingVerification: boolean;
  /**
   * On hold after a transfusion reaction to another unit of the same donation: not reserved, cross-matched, issued or
   * started until a blood bank officer lifts the hold, or the reaction is closed as not related.
   */
  isOnHold: boolean;
  /** Why it is held, e.g. "Reaction (Severe) reported to unit … of the same donation". */
  holdReason: string | null;
  holdReactionId: string | null;
}

export interface InventoryCell {
  component: BloodComponentType;
  bloodGroup: BloodGroup;
  available: number;
  reserved: number;
  quarantine: number;
  expiringSoon: number;
}

export interface ExpiringUnit {
  id: string;
  unitNumber: string;
  component: BloodComponentType;
  bloodGroup: BloodGroup;
  expiresAt: string;
  status: BloodUnitStatus;
}

export interface BloodInventoryDashboard {
  asOf: string;
  stock: InventoryCell[];
  expiringSoon: ExpiringUnit[];
  openRequests: number;
  emergencyRequests: number;
  unitsInQuarantine: number;
}

export interface SaveDonorRequest {
  firstName: string;
  lastName: string | null;
  gender: Gender;
  dateOfBirth: string;
  bloodGroup: BloodGroup | null;
  phone: string;
  email: string | null;
  address: Address | null;
  occupation: string | null;
  consentToNotify: boolean;
  notes: string | null;
  isActive: boolean;
  version: number | null;
}

export interface DonorListItem {
  id: string;
  donorNumber: string;
  fullName: string;
  gender: Gender;
  age: string;
  bloodGroup: BloodGroup;
  bloodGroupConfirmed: boolean;
  phoneMasked: string;
  donationCount: number;
  lastDonationAt: string | null;
  isPermanentlyDeferred: boolean;
  deferredUntil: string | null;
  nextEligibleOn: string | null;
}

export interface ScreeningAnswer {
  key: string;
  yes: boolean;
}

export interface DonorScreeningDto {
  id: string;
  screenedAt: string;
  screenedByName: string | null;
  haemoglobinGdl: number;
  weightKg: number;
  systolic: number;
  diastolic: number;
  pulse: number;
  temperatureC: number;
  answers: ScreeningAnswer[];
  outcome: DonorEligibilityOutcome;
  reasons: string[];
  deferredUntil: string | null;
  maxBagVolumeMl: number | null;
  donationId: string | null;
}

export interface DonationListItem {
  id: string;
  bagNumber: string;
  donorId: string;
  donorNumber: string;
  donorName: string;
  bagType: BloodBagType;
  volumeMl: number;
  type: DonationType;
  collectedAt: string;
  status: DonationStatus;
  bloodGroup: BloodGroup;
  ttiComplete: boolean;
  ttiReactive: boolean;
  /** Results clear the donation and wait for a second officer before the units leave quarantine. */
  awaitingVerification: boolean;
  /** Released on one officer's word (no second officer at the facility), for the medical officer's review. */
  verifiedByEnterer: boolean;
}

export interface DonorDetail {
  id: string;
  donorNumber: string;
  firstName: string;
  lastName: string | null;
  fullName: string;
  gender: Gender;
  dateOfBirth: string;
  age: string;
  bloodGroup: BloodGroup;
  bloodGroupConfirmed: boolean;
  phone: string;
  email: string | null;
  address: Address;
  occupation: string | null;
  consentToNotify: boolean;
  donationCount: number;
  lastDonationAt: string | null;
  nextEligibleOn: string | null;
  deferredUntil: string | null;
  isPermanentlyDeferred: boolean;
  deferralReason: string | null;
  notes: string | null;
  isActive: boolean;
  screenings: DonorScreeningDto[];
  donations: DonationListItem[];
  version: number;
}

export interface DonorQuestionDto {
  key: string;
  text: string;
  onlyFor: Gender | null;
  deferralDays: number | null;
  permanentDeferral: boolean;
}

export interface ScreenDonorRequest {
  haemoglobinGdl: number;
  weightKg: number;
  systolic: number;
  diastolic: number;
  pulse: number;
  temperatureC: number;
  answers: ScreeningAnswer[];
}

export interface CollectDonationRequest {
  screeningId: string;
  bagNumber: string | null;
  bagType: BloodBagType;
  volumeMl: number;
  type: DonationType;
  replacementForPatientId: string | null;
  collectedAt: string | null;
  donorReaction: string | null;
  notes: string | null;
}

export interface ComponentPlan {
  type: BloodComponentType;
  volumeMl: number | null;
  storageLocation: string | null;
}

export interface RecordLabResultsRequest extends TtiPanel {
  bloodGroup: BloodGroup;
  /** The donation as it was shown: results another technician saved meanwhile are not written over (REL-04). */
  version: number;
}

export interface DonationDetail {
  id: string;
  bagNumber: string;
  donorId: string;
  donorNumber: string;
  donorName: string;
  bagType: BloodBagType;
  volumeMl: number;
  type: DonationType;
  replacementForPatientId: string | null;
  collectedAt: string;
  collectedByName: string | null;
  status: DonationStatus;
  bloodGroup: BloodGroup;
  tti: TtiPanel;
  labResultsAt: string | null;
  /** Who entered the results: they correct them before verification, and another officer verifies them. */
  labResultsByUserId: string | null;
  labResultsByName: string | null;
  awaitingVerification: boolean;
  verifiedAt: string | null;
  verifiedByName: string | null;
  verifiedByEnterer: boolean;
  /** The facility asks for a second officer (bloodbank.separateVerifier). */
  separateVerifier: boolean;
  separatedAt: string | null;
  donorReaction: string | null;
  notes: string | null;
  components: BloodUnitDto[];
  version: number;
}

export interface CreateBloodRequestRequest {
  patientId: string;
  admissionId: string | null;
  visitId: string | null;
  componentType: BloodComponentType;
  units: number;
  urgency: BloodRequestUrgency;
  indication: string;
  requiredBy: string | null;
  haemoglobinGdl: number | null;
  plateletCount: number | null;
}

export interface BloodRequestListItem {
  id: string;
  requestNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  componentType: BloodComponentType;
  unitsRequested: number;
  unitsReserved: number;
  unitsIssued: number;
  urgency: BloodRequestUrgency;
  status: BloodRequestStatus;
  patientBloodGroup: BloodGroup;
  createdAt: string;
  requiredBy: string | null;
  /** The patient's first grouping waits for a second, separately drawn sample (the two-sample rule). */
  awaitingSecondSample: boolean;
}

export interface CrossMatchDto {
  id: string;
  componentId: string;
  unitNumber: string;
  method: CrossmatchMethod;
  result: CrossmatchResult;
  performedAt: string;
  performedByUserId: string | null;
  performedByName: string | null;
  remarks: string | null;
  /** Still stands now, as the server reckons it: compatible, and within 72 hours of when the sample was drawn. */
  isValid: boolean;
  chargeStatus: ChargeStatus;
  /** When the patient's sample it was tested on was drawn, where recorded: its 72 hours run from then, not from the bench test. */
  sampleDrawnAt: string | null;
  /** The last moment it stands: 72 hours from when the sample was drawn. */
  validUntil: string;
}

export interface BloodIssueDto {
  id: string;
  requestId: string;
  componentId: string;
  unitNumber: string;
  componentType: BloodComponentType;
  unitBloodGroup: BloodGroup;
  isEmergencyRelease: boolean;
  issuedAt: string;
  issuedByName: string | null;
  issuedToName: string;
  returnedAt: string | null;
  restocked: boolean | null;
  returnNotes: string | null;
  chargeStatus: ChargeStatus;
  chargeError: string | null;
  /** Issued on checks the issuer alone made (no second officer at the facility), for the medical officer's review. */
  issuedOnOwnChecks: boolean;
}

export interface BloodRequestDetail {
  id: string;
  requestNumber: string;
  patientId: string;
  uhid: string;
  patientName: string;
  admissionId: string | null;
  visitId: string | null;
  orderItemId: string | null;
  componentType: BloodComponentType;
  unitsRequested: number;
  unitsReserved: number;
  unitsIssued: number;
  urgency: BloodRequestUrgency;
  indication: string;
  requiredBy: string | null;
  requestedByName: string | null;
  haemoglobinGdl: number | null;
  plateletCount: number | null;
  patientBloodGroup: BloodGroup;
  groupedAt: string | null;
  groupedByUserId: string | null;
  groupedByName: string | null;
  /** The group of the patient's earlier requests, when this request's sample grouped otherwise. */
  earlierGroup: BloodGroup | null;
  /** The first sample's group, kept when another officer's new sample replaced or confirmed it. */
  firstSampleGroup: BloodGroup | null;
  regroupedAt: string | null;
  /**
   * Nothing group-specific is cross-matched or issued on the grouping until another officer groups a new sample: it
   * disagreed with earlier requests, it waits for a second sample and no doctor has overridden that, or a sample disagreed
   * with the one it rests on (`disagreeingSampleGroup`).
   */
  groupingHeld: boolean;
  /** When the sample the grouping uses was drawn and who drew it (as the tube says), and when the blood bank received it. */
  sampleDrawnAt: string | null;
  sampleDrawnBy: string | null;
  sampleReceivedAt: string | null;
  /** The first sample's draw, kept once a new sample's grouping replaced or confirmed it. */
  firstSampleDrawnAt: string | null;
  firstSampleDrawnBy: string | null;
  /**
   * The sample a fresh one replaced as the request's sample (a cross-match stands 72 hours from the draw, so a request kept
   * open longer takes a fresh sample): when it was drawn, by whom, when it was received, and when it was replaced.
   */
  previousSampleDrawnAt: string | null;
  previousSampleDrawnBy: string | null;
  previousSampleReceivedAt: string | null;
  sampleReplacedAt: string | null;
  /**
   * The draw a cross-match recorded now counts its 72 hours from: the request's sample, or the earlier of two draws where a
   * second sample only confirmed the first. A compatible result is refused once it is more than 72 hours ago.
   */
  crossMatchDrawnAt: string | null;
  /** The patient had no group on record when the first sample was grouped (the two-sample rule, bloodbank.twoSampleRule). */
  secondSampleRequired: boolean;
  /** The second, separately drawn sample is not grouped yet. */
  awaitingSecondSample: boolean;
  /**
   * The group of a sample that disagreed with the one the request rests on while it waited for its second sample (possible
   * wrong blood in tube): a later sample of its own, or one grouped on another request of the patient
   * (`disagreeingSampleRequestNumber`). With when it was grouped (when recorded), when it was drawn and who drew it. Held,
   * whatever a doctor authorised on one sample, until a sample drawn separately agrees with the first.
   */
  disagreeingSampleGroup: BloodGroup | null;
  disagreeingSampleAt: string | null;
  disagreeingSampleDrawnAt: string | null;
  disagreeingSampleDrawnBy: string | null;
  /** The patient's other request the disagreeing sample was grouped on; null for a sample of this request's own. */
  disagreeingSampleRequestNumber: string | null;
  /** The doctor who authorised group-specific blood on one sample from their own sign-in, when, and why. */
  singleSampleOverrideBy: string | null;
  singleSampleOverrideByUserId: string | null;
  singleSampleOverrideAt: string | null;
  singleSampleOverrideReason: string | null;
  /** The doctor who authorised uncross-matched release from their own sign-in. */
  emergencyReleaseAuthorisedBy: string | null;
  emergencyReleaseByUserId: string | null;
  emergencyReleaseAt: string | null;
  emergencyReleaseReason: string | null;
  /** The facility asks for a second officer (bloodbank.separateVerifier). */
  separateVerifier: boolean;
  status: BloodRequestStatus;
  cancelReason: string | null;
  crossMatches: CrossMatchDto[];
  issues: BloodIssueDto[];
  version: number;
}

export interface CompatibleUnitDto {
  id: string;
  unitNumber: string;
  bloodGroup: BloodGroup;
  volumeMl: number;
  expiresAt: string;
  reservedForThisRequest: boolean;
}

/** When a patient sample was drawn (ISO instant) and who drew it, as the tube and the request form say. */
export interface SampleDraw {
  drawnAt: string;
  drawnBy: string;
}

export interface ReportReactionRequest {
  onsetAt: string;
  symptoms: ReactionSymptom[];
  vitals: string | null;
  transfusionStopped: boolean;
  volumeTransfusedMl: number | null;
  actionsTaken: string | null;
  severity: ReactionSeverity;
}

export interface CloseReactionRequest {
  type: ReactionType;
  severity: ReactionSeverity;
  findings: string;
  reportedToHaemovigilance: boolean;
  imputability: ReactionImputability;
}

/** The blood bank's classification while it investigates; lowering severity or imputability needs a reason and waits. */
export interface ClassifyReactionRequest {
  type: ReactionType;
  severity: ReactionSeverity;
  imputability: ReactionImputability;
  reason: string | null;
  version: number;
}

export interface TransfusionReactionDto {
  id: string;
  issueId: string;
  requestId: string;
  patientId: string;
  uhid: string;
  patientName: string;
  unitNumber: string;
  reportedAt: string;
  reportedByName: string | null;
  onsetAt: string;
  symptoms: ReactionSymptom[];
  vitals: string | null;
  transfusionStopped: boolean;
  volumeTransfusedMl: number | null;
  actionsTaken: string | null;
  severity: ReactionSeverity;
  type: ReactionType;
  status: ReactionStatus;
  investigationFindings: string | null;
  reportedToHaemovigilance: boolean;
  closedAt: string | null;
  closedByName: string | null;
  imputability: ReactionImputability;
  /** Who lowered the classification, who asked, and why. */
  loweredByName: string | null;
  lowerRequestedByName: string | null;
  lowerReason: string | null;
  /** A lowering asked for and waiting for the blood bank medical officer. */
  lowerPendingApprovalId: string | null;
  version: number;
}

// ---------------------------------------------------------------- queries

export interface UnitFilters {
  status?: BloodUnitStatus;
  component?: BloodComponentType;
  bloodGroup?: BloodGroup;
  search?: string;
  page?: number;
}

export interface DonorFilters {
  bloodGroup?: BloodGroup;
  eligibleOnly?: boolean;
  search?: string;
  page?: number;
}

export interface DonationFilters {
  status?: DonationStatus;
  pendingResults?: boolean;
  /** Results that clear the donation, waiting for a second officer. */
  awaitingVerification?: boolean;
  /** Released on one officer's word, for the medical officer's review. */
  oneOfficer?: boolean;
  search?: string;
  page?: number;
}

export interface RequestFilters {
  status?: BloodRequestStatus;
  closed?: boolean;
  /** With a unit issued on one officer's checks, for the medical officer's review (open or closed). */
  oneOfficer?: boolean;
  search?: string;
  page?: number;
}

export const bloodKeys = {
  all: ['blood-bank'] as const,
  inventory: ['blood-bank', 'inventory'] as const,
  unitLists: ['blood-bank', 'units'] as const,
  units: (filters: UnitFilters) => ['blood-bank', 'units', filters] as const,
  unitByNumber: (number: string) => ['blood-bank', 'unit-by-number', number] as const,
  questions: ['blood-bank', 'donor-questions'] as const,
  donors: (filters: DonorFilters) => ['blood-bank', 'donors', filters] as const,
  donor: (id: string) => ['blood-bank', 'donor', id] as const,
  donations: (filters: DonationFilters) => ['blood-bank', 'donations', filters] as const,
  donation: (id: string) => ['blood-bank', 'donation', id] as const,
  requestLists: ['blood-bank', 'requests'] as const,
  requests: (filters: RequestFilters) => ['blood-bank', 'requests', filters] as const,
  request: (id: string) => ['blood-bank', 'request', id] as const,
  compatible: (requestId: string) => ['blood-bank', 'request', requestId, 'compatible-units'] as const,
  reactions: (status: ReactionStatus | undefined, page: number) =>
    ['blood-bank', 'reactions', status ?? 'all', page] as const,
};

export const bloodQueries = {
  inventory: () =>
    queryOptions({
      queryKey: bloodKeys.inventory,
      queryFn: ({ signal }) => api.get<BloodInventoryDashboard>('/api/v1/blood-bank/inventory', { signal }),
      refetchInterval: 60_000,
    }),
  units: (filters: UnitFilters) =>
    queryOptions({
      queryKey: bloodKeys.units(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<BloodUnitDto>>('/api/v1/blood-bank/units', { query: { ...filters, pageSize: 25 }, signal }),
      placeholderData: keepPreviousData,
    }),
  unitByNumber: (number: string) =>
    queryOptions({
      queryKey: bloodKeys.unitByNumber(number),
      queryFn: ({ signal }) =>
        api.get<BloodUnitDto>(`/api/v1/blood-bank/units/by-number/${encodeURIComponent(number)}`, { signal }),
      enabled: number.length > 0,
      retry: false,
      staleTime: 0,
    }),
  donorQuestions: () =>
    queryOptions({
      queryKey: bloodKeys.questions,
      queryFn: ({ signal }) => api.get<DonorQuestionDto[]>('/api/v1/blood-bank/donor-questions', { signal }),
      staleTime: 60 * 60_000,
    }),
  donors: (filters: DonorFilters) =>
    queryOptions({
      queryKey: bloodKeys.donors(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<DonorListItem>>('/api/v1/blood-bank/donors', {
          query: { ...filters, pageSize: 25 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  donor: (id: string) =>
    queryOptions({
      queryKey: bloodKeys.donor(id),
      queryFn: ({ signal }) => api.get<DonorDetail>(`/api/v1/blood-bank/donors/${id}`, { signal }),
    }),
  donations: (filters: DonationFilters) =>
    queryOptions({
      queryKey: bloodKeys.donations(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<DonationListItem>>('/api/v1/blood-bank/donations', {
          query: { ...filters, pageSize: 25 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  donation: (id: string) =>
    queryOptions({
      queryKey: bloodKeys.donation(id),
      queryFn: ({ signal }) => api.get<DonationDetail>(`/api/v1/blood-bank/donations/${id}`, { signal }),
    }),
  requests: (filters: RequestFilters) =>
    queryOptions({
      queryKey: bloodKeys.requests(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<BloodRequestListItem>>('/api/v1/blood-bank/requests', {
          query: {
            status: filters.status,
            openOnly: filters.closed ? false : undefined,
            oneOfficer: filters.oneOfficer,
            search: filters.search,
            page: filters.page,
            pageSize: 25,
          },
          signal,
        }),
      placeholderData: keepPreviousData,
      refetchInterval: 60_000,
    }),
  request: (id: string) =>
    queryOptions({
      queryKey: bloodKeys.request(id),
      queryFn: ({ signal }) => api.get<BloodRequestDetail>(`/api/v1/blood-bank/requests/${id}`, { signal }),
    }),
  compatibleUnits: (requestId: string) =>
    queryOptions({
      queryKey: bloodKeys.compatible(requestId),
      queryFn: ({ signal }) =>
        api.get<CompatibleUnitDto[]>(`/api/v1/blood-bank/requests/${requestId}/compatible-units`, { signal }),
    }),
  reactions: (status: ReactionStatus | undefined, page: number) =>
    queryOptions({
      queryKey: bloodKeys.reactions(status, page),
      queryFn: ({ signal }) =>
        api.get<PagedResult<TransfusionReactionDto>>('/api/v1/blood-bank/reactions', {
          query: { status, page, pageSize: 25 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
};

export const bloodApi = {
  saveDonor: async (id: string | null, request: SaveDonorRequest): Promise<string> => {
    if (id) {
      await api.put<void>(`/api/v1/blood-bank/donors/${id}`, request);
      return id;
    }
    const created = await api.post<{ id: string }>('/api/v1/blood-bank/donors', request);
    return created.id;
  },
  deferDonor: (id: string, until: string | null, permanent: boolean, reason: string) =>
    api.post<void>(`/api/v1/blood-bank/donors/${id}/defer`, { until, permanent, reason }),
  screenDonor: (id: string, request: ScreenDonorRequest) =>
    api.post<DonorScreeningDto>(`/api/v1/blood-bank/donors/${id}/screenings`, request),
  collect: (donorId: string, request: CollectDonationRequest) =>
    api.post<{ id: string }>(`/api/v1/blood-bank/donors/${donorId}/donations`, request),
  separate: (donationId: string, components: ComponentPlan[]) =>
    api.post<BloodUnitDto[]>(`/api/v1/blood-bank/donations/${donationId}/components`, { components }),
  recordLabResults: (donationId: string, request: RecordLabResultsRequest) =>
    api.put<void>(`/api/v1/blood-bank/donations/${donationId}/lab-results`, request),
  /** A second officer verifies the results as shown (version), and the units leave quarantine. */
  verifyLabResults: (donationId: string, version: number) =>
    api.post<void>(`/api/v1/blood-bank/donations/${donationId}/lab-results/verify`, { version }),
  discardUnit: (unitId: string, reason: string) =>
    api.post<void>(`/api/v1/blood-bank/units/${unitId}/discard`, { reason }),
  /** A blood bank officer lifts a unit's hold after a reaction to another unit of its donation, with the reason (10+ characters). */
  releaseHold: (unitId: string, reason: string) =>
    api.post<void>(`/api/v1/blood-bank/units/${unitId}/release-hold`, { reason }),
  createRequest: (request: CreateBloodRequestRequest) =>
    api.post<{ id: string; requestNumber: string }>('/api/v1/blood-bank/requests', request),
  cancelRequest: (id: string, reason: string) => api.post<void>(`/api/v1/blood-bank/requests/${id}/cancel`, { reason }),
  /** The blood bank closes a request with part of it issued: no more is, and the units reserved go back to stock. */
  closeRequest: (id: string, reason: string) => api.post<void>(`/api/v1/blood-bank/requests/${id}/close`, { reason }),
  /** The sample's group, when it was drawn (ISO instant) and who drew it; `newSample` for a new or second sample. */
  groupPatient: (id: string, bloodGroup: BloodGroup, draw: SampleDraw, newSample = false) =>
    api.post<void>(`/api/v1/blood-bank/requests/${id}/grouping`, {
      bloodGroup,
      sampleDrawnAt: draw.drawnAt,
      sampleDrawnBy: draw.drawnBy,
      newSample,
    }),
  /** The treating doctor authorises uncross-matched release from their own sign-in. */
  emergencyRelease: (id: string, reason: string) =>
    api.post<void>(`/api/v1/blood-bank/requests/${id}/emergency-release`, { reason }),
  /**
   * The treating doctor authorises group-specific blood on one sample, before a second confirms it, with the reason: the
   * emergency override, for emergency requests only.
   */
  singleSampleOverride: (id: string, reason: string) =>
    api.post<void>(`/api/v1/blood-bank/requests/${id}/single-sample-override`, { reason }),
  crossMatch: (
    id: string,
    componentId: string,
    method: CrossmatchMethod,
    result: CrossmatchResult,
    remarks: string | null,
  ) =>
    api.post<CrossMatchDto>(`/api/v1/blood-bank/requests/${id}/crossmatches`, { componentId, method, result, remarks }),
  issue: (id: string, componentId: string, issuedToName: string) =>
    api.post<BloodIssueDto>(`/api/v1/blood-bank/requests/${id}/issues`, { componentId, issuedToName }),
  returnIssue: (issueId: string, temperatureMaintained: boolean, notes: string | null) =>
    api.post<BloodIssueDto>(`/api/v1/blood-bank/issues/${issueId}/return`, { temperatureMaintained, notes }),
  reportReaction: (issueId: string, request: ReportReactionRequest) =>
    api.post<{ id: string }>(`/api/v1/blood-bank/issues/${issueId}/reactions`, request),
  investigateReaction: (id: string) => api.post<void>(`/api/v1/blood-bank/reactions/${id}/investigate`),
  closeReaction: (id: string, request: CloseReactionRequest) =>
    api.post<void>(`/api/v1/blood-bank/reactions/${id}/close`, request),
  /** Made at once (nothing), or, when it lowers the reaction, asked for (the request) and waits for the medical officer. */
  classifyReaction: (id: string, request: ClassifyReactionRequest) =>
    api.put<ApprovalRequestDto | undefined>(`/api/v1/blood-bank/reactions/${id}/classification`, request),
};
