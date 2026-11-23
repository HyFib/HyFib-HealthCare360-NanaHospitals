import type { PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { SterilizationMethod } from './rules';

export type CssdPriority = 'Routine' | 'Urgent';
export type CssdRequestStatus = 'Open' | 'PartiallyIssued' | 'Issued' | 'Cancelled';
export type LoadStatus = 'Loaded' | 'Running' | 'Completed' | 'Released' | 'Failed';
export type IndicatorResult = 'Pending' | 'Pass' | 'Fail';
export type PackStatus = 'InProcess' | 'Available' | 'Issued' | 'Returned' | 'Recalled' | 'Reprocess';
export type SetIssueStatus = 'Issued' | 'Used' | 'Returned' | 'Recalled';
export type WashCycleStatus = 'Running' | 'Passed' | 'Failed';
/** Why a load went out before the biological evidence the rules ask for, on a clinical reason. */
export type EarlyReleaseKind = 'BeforeBiologicalIndicator' | 'BiologicalIndicatorOverdue';

export const EARLY_RELEASE_LABEL: Record<EarlyReleaseKind, string> = {
  BeforeBiologicalIndicator: 'before its biological indicator result',
  BiologicalIndicatorOverdue: "with the sterilizer's BI test overdue",
};

export const LOAD_STATUSES: readonly LoadStatus[] = ['Loaded', 'Running', 'Completed', 'Released', 'Failed'];
export const LOAD_STATUS_LABEL: Record<LoadStatus, string> = {
  Loaded: 'Loaded (not started)',
  Running: 'Running',
  Completed: 'Cycle complete',
  Released: 'Released',
  Failed: 'Failed',
};
/** Badge colour of a load status (the badge also shows the status word). */
export function loadStatusTone(status: LoadStatus): 'success' | 'danger' | 'warning' | 'brand' {
  return status === 'Released'
    ? 'success'
    : status === 'Failed'
      ? 'danger'
      : status === 'Completed'
        ? 'warning'
        : 'brand';
}

export const WASH_STATUSES: readonly WashCycleStatus[] = ['Running', 'Passed', 'Failed'];
export const WASH_STATUS_LABEL: Record<WashCycleStatus, string> = {
  Running: 'In the washer',
  Passed: 'Passed',
  Failed: 'Failed',
};
/** Badge colour of a wash cycle status (the badge also shows the status word). */
export function washStatusTone(status: WashCycleStatus): 'success' | 'danger' | 'brand' {
  return status === 'Passed' ? 'success' : status === 'Failed' ? 'danger' : 'brand';
}

export const REQUEST_STATUS_LABEL: Record<CssdRequestStatus, string> = {
  Open: 'Open',
  PartiallyIssued: 'Partly issued',
  Issued: 'Issued',
  Cancelled: 'Cancelled',
};
export const PACK_STATUS_LABEL: Record<PackStatus, string> = {
  InProcess: 'In sterilizer',
  Available: 'On shelf',
  Issued: 'Issued',
  Returned: 'Returned soiled',
  Recalled: 'Recalled',
  Reprocess: 'Reprocess',
};
export const ISSUE_STATUS_LABEL: Record<SetIssueStatus, string> = {
  Issued: 'Issued',
  Used: 'Used on patient',
  Returned: 'Returned',
  Recalled: 'Recalled',
};

export interface InstrumentSetItem {
  name: string;
  quantity: number;
}

export interface InstrumentSetDto {
  id: string;
  code: string;
  name: string;
  category: string | null;
  ownerDepartmentId: string | null;
  method: SterilizationMethod;
  shelfLifeDays: number;
  isActive: boolean;
  notes: string | null;
  items: InstrumentSetItem[];
  instrumentCount: number;
  packsAvailable: number;
  version: number;
  /** The set holds implants: every load with a pack of it is an implant load, released only once its BI passes. */
  isImplantSet: boolean;
}

export interface SaveInstrumentSetRequest {
  code: string;
  name: string;
  category: string | null;
  ownerDepartmentId: string | null;
  method: SterilizationMethod;
  shelfLifeDays: number;
  isActive: boolean;
  notes: string | null;
  items: InstrumentSetItem[];
  version: number | null;
  /** Left out, the set keeps its flag. */
  isImplantSet?: boolean;
  /** Needed to unmark an implant set: a clinical reason of at least 10 characters (audited at Critical). */
  implantUnmarkReason?: string | null;
}

export interface CssdRequestLineDto {
  instrumentSetId: string;
  setName: string | null;
  quantity: number;
  issuedQuantity: number;
}

export interface CssdRequestDto {
  id: string;
  requestNumber: string;
  departmentId: string;
  departmentName: string | null;
  requestedByName: string | null;
  requestedAt: string;
  requiredBy: string | null;
  priority: CssdPriority;
  status: CssdRequestStatus;
  notes: string | null;
  cancelReason: string | null;
  lines: CssdRequestLineDto[];
}

export interface CreateCssdRequestRequest {
  departmentId: string;
  requiredBy: string | null;
  priority: CssdPriority;
  notes: string | null;
  lines: { instrumentSetId: string; quantity: number }[];
}

export interface SoiledReceiptLineDto {
  instrumentSetId: string;
  setName: string | null;
  setIssueId: string | null;
  expectedCount: number;
  receivedCount: number;
  missingCount: number;
  extraCount: number;
  damagedCount: number;
  discrepancies: string | null;
}

export interface SoiledReceiptDto {
  id: string;
  departmentId: string;
  departmentName: string | null;
  receivedAt: string;
  receivedByName: string | null;
  handedOverByName: string | null;
  hasDiscrepancy: boolean;
  notes: string | null;
  lines: SoiledReceiptLineDto[];
}

export interface ReceiveSoiledRequest {
  departmentId: string;
  handedOverByName: string | null;
  notes: string | null;
  lines: {
    instrumentSetId: string;
    setIssueId: string | null;
    counts: { itemName: string; received: number; damaged: number }[];
  }[];
}

export interface SterilePackDto {
  id: string;
  packNumber: string;
  loadId: string;
  cycleNumber: string | null;
  instrumentSetId: string;
  setName: string | null;
  status: PackStatus;
  sterileUntil: string | null;
  isExpired: boolean;
  issuedToDepartmentId: string | null;
  /** The wash cycle the pack's tray went through, when the load named it. */
  washCycleId: string | null;
  washCycleNumber: string | null;
  /** Its load went out early, on a clinical reason: record the patient it is used on. */
  releasedEarly: boolean;
}

export interface SetIssueDto {
  id: string;
  packId: string;
  packNumber: string | null;
  loadId: string;
  cycleNumber: string | null;
  instrumentSetId: string;
  setName: string | null;
  departmentId: string;
  departmentName: string | null;
  issuedAt: string;
  issuedToName: string | null;
  sterileUntil: string | null;
  status: SetIssueStatus;
  patientId: string | null;
  usedAt: string | null;
  recallFlaggedAt: string | null;
  recallReason: string | null;
  recallAcknowledgedAt: string | null;
  recallAction: string | null;
}

export interface IssuePacksRequest {
  departmentId: string;
  cssdRequestId: string | null;
  issuedToName: string | null;
  packIds: string[];
}

export interface CssdSummary {
  from: string;
  to: string;
  loads: number;
  loadsReleased: number;
  loadsFailed: number;
  failureRatePercent: number;
  biologicalPending: number;
  byMethod: { method: SterilizationMethod; loads: number; failed: number }[];
  packsIssued: number;
  openRequests: number;
  receiptsWithDiscrepancy: number;
  openRecalls: number;
  packsExpiringSoon: number;
  availableBySet: { instrumentSetId: string; code: string; name: string; available: number; expiringSoon: number }[];
}

export interface LoadListItem {
  id: string;
  cycleNumber: string;
  sterilizerName: string;
  method: SterilizationMethod;
  status: LoadStatus;
  loadedAt: string;
  completedAt: string | null;
  chemicalIndicator: IndicatorResult;
  biologicalIndicator: IndicatorResult;
  releasedAt: string | null;
  failureReason: string | null;
  containsImplants: boolean;
  packs: number;
  /** A BI went into the load; null for a load made before HC360 recorded it. */
  carriesBiologicalIndicator: boolean | null;
  earlyRelease: EarlyReleaseKind | null;
  recalledByLoadId: string | null;
}

/** Why a completed load cannot be released on the rules now, and whether it may go out early on a clinical reason. */
export interface ReleaseHold {
  /** cssd.implant_quarantine, cssd.bi_overdue or cssd.load_in_lookback. */
  code: string;
  message: string;
  canReleaseEarly: boolean;
  /** Early release also needs a Class 5 integrator recorded as passed (an implant load). */
  earlyReleaseNeedsIntegrator: boolean;
}

/**
 * A sterilizer as its loads show it: its last BI test, whether one is due, and whether it takes only empty BI test cycles:
 * out of use after a failed BI (`failedLoadId`), or with no passed BI test cycle on record yet (`failedLoadId` null).
 */
export interface SterilizerStatusDto {
  name: string;
  key: string;
  method: SterilizationMethod;
  lastLoadedAt: string;
  lastBiTest: { loadId: string; cycleNumber: string; startedAt: string; result: IndicatorResult } | null;
  biTestDue: boolean;
  outOfUse: {
    failedLoadId: string | null;
    failedCycleNumber: string | null;
    failedAt: string | null;
    passes: number;
    passesNeeded: number;
    message: string;
  } | null;
  biIntervalDays: number;
  requalificationPasses: number;
  /** Hours within which a BI is read; one unread past them no longer counts as the sterilizer's BI test. */
  biMaxIncubationHours: number;
}

/** The key the server tells a sterilizer by: its letters and digits in capitals ("Autoclave-1" is "AUTOCLAVE1"). */
export function sterilizerKey(name: string): string {
  const trimmed = name.trim();
  const key = trimmed.replace(/[^A-Za-z0-9]+/g, '').toUpperCase();
  return key.length > 0 ? key : trimmed;
}

export interface LoadDto {
  id: string;
  cycleNumber: string;
  sterilizerName: string;
  method: SterilizationMethod;
  program: string | null;
  containsImplants: boolean;
  status: LoadStatus;
  loadedAt: string;
  startedAt: string | null;
  completedAt: string | null;
  temperatureC: number | null;
  pressureKpa: number | null;
  exposureMinutes: number | null;
  chemicalIndicator: IndicatorResult;
  biologicalIndicator: IndicatorResult;
  biologicalIndicatorLot: string | null;
  biologicalReadAt: string | null;
  operatorName: string | null;
  releasedAt: string | null;
  releasedByName: string | null;
  failureReason: string | null;
  notes: string | null;
  packs: SterilePackDto[];
  version: number;
  /** A BI (in a process challenge device) went into the load: a BI test cycle. Null for a load made before HC360 recorded it. */
  carriesBiologicalIndicator: boolean | null;
  class5Integrator: IndicatorResult | null;
  earlyRelease: EarlyReleaseKind | null;
  earlyReleaseReason: string | null;
  /** The load whose failed BI recalled this one in its look-back. */
  recalledByLoadId: string | null;
  recalledByCycleNumber: string | null;
  /** Why the completed load is held, if it is. */
  hold: ReleaseHold | null;
  sterilizer: SterilizerStatusDto | null;
  /** The loads its failed BI failed or recalled in its look-back (a failed empty BI test cycle's too). */
  loadsRecalledInLookBack: number;
}

export interface CreateLoadRequest {
  sterilizerName: string;
  method: SterilizationMethod;
  program: string | null;
  containsImplants: boolean;
  operatorName: string | null;
  notes: string | null;
  /** `washCycleId`: the passed wash cycle the trays came from. Empty for a BI test cycle. */
  packs: { instrumentSetId: string; quantity: number; washCycleId: string | null }[];
  /** A BI goes into the load; an implant load and a BI test cycle (no packs) must carry one. */
  carriesBiologicalIndicator: boolean;
}

export interface WashCycleListItem {
  id: string;
  cycleNumber: string;
  washerName: string;
  program: string | null;
  status: WashCycleStatus;
  startedAt: string;
  completedAt: string | null;
  a0: number | null;
  trays: number;
  failureReason: string | null;
}

export interface WashTrayDto {
  instrumentSetId: string;
  setName: string | null;
  quantity: number;
}

/** A pack made from the cycle's trays, and the sterilizer load it went into. */
export interface WashPackDto {
  packId: string;
  packNumber: string;
  loadId: string;
  loadCycleNumber: string | null;
  setName: string | null;
  status: PackStatus;
}

export interface WashCycleDto {
  id: string;
  cycleNumber: string;
  washerName: string;
  program: string | null;
  status: WashCycleStatus;
  startedAt: string;
  completedAt: string | null;
  disinfectionTemperatureC: number | null;
  holdMinutes: number | null;
  a0: number | null;
  requiredA0: number;
  inspectedClean: boolean | null;
  failureReason: string | null;
  operatorName: string | null;
  notes: string | null;
  trays: WashTrayDto[];
  packs: WashPackDto[];
  version: number;
}

export interface StartWashCycleRequest {
  washerName: string;
  program: string | null;
  operatorName: string | null;
  notes: string | null;
  trays: { instrumentSetId: string; quantity: number }[];
}

export interface WashFilters {
  status?: WashCycleStatus;
  setId?: string;
  from?: string;
  to?: string;
  search?: string;
  page?: number;
  pageSize?: number;
}

export interface RecallItem {
  issueId: string;
  packNumber: string | null;
  setName: string | null;
  departmentId: string;
  departmentName: string | null;
  issuedAt: string;
  status: SetIssueStatus;
  patientId: string | null;
  patientUhid: string | null;
  patientName: string | null;
  recallFlaggedAt: string | null;
  recallAcknowledgedAt: string | null;
  recallAction: string | null;
  loadId: string;
  cycleNumber: string | null;
  releasedEarly: boolean;
}

/** A load the recall of a failed BI takes in: the failed load, and those its look-back recalled. */
export interface RecallLoadDto {
  loadId: string;
  cycleNumber: string;
  startedAt: string | null;
  status: LoadStatus;
  releasedAt: string | null;
  earlyRelease: EarlyReleaseKind | null;
  packsRecalled: number;
  failedItsBi: boolean;
}

export interface RecallReport {
  loadId: string;
  cycleNumber: string;
  recallRequired: boolean;
  packsOnShelfRecalled: number;
  issuesFlagged: number;
  issuesAcknowledged: number;
  patientsExposed: number;
  issues: RecallItem[];
  sterilizerName: string | null;
  recalledByLoadId: string | null;
  recalledByCycleNumber: string | null;
  loads: RecallLoadDto[] | null;
}

export interface LoadFilters {
  status?: LoadStatus;
  method?: SterilizationMethod;
  biologicalPending?: boolean;
  from?: string;
  to?: string;
  search?: string;
  page?: number;
}

export interface IssueFilters {
  departmentId?: string;
  loadId?: string;
  openRecalls?: boolean;
  page?: number;
  pageSize?: number;
}

export const cssdKeys = {
  all: ['cssd'] as const,
  sets: (includeInactive: boolean) => ['cssd', 'sets', includeInactive] as const,
  requests: (filters: { status?: CssdRequestStatus; departmentId?: string; openOnly?: boolean }) =>
    ['cssd', 'requests', filters] as const,
  receipts: (filters: { from?: string; to?: string; discrepanciesOnly?: boolean }) =>
    ['cssd', 'receipts', filters] as const,
  packs: (filters: { setId?: string; status?: PackStatus; expiringWithinDays?: number }) =>
    ['cssd', 'packs', filters] as const,
  issues: (filters: IssueFilters) => ['cssd', 'issues', filters] as const,
  summary: (from: string, to: string) => ['cssd', 'summary', from, to] as const,
  loads: (filters: LoadFilters) => ['cssd', 'loads', filters] as const,
  load: (id: string) => ['cssd', 'load', id] as const,
  recall: (id: string) => ['cssd', 'load', id, 'recall'] as const,
  washes: (filters: WashFilters) => ['cssd', 'washes', filters] as const,
  wash: (id: string) => ['cssd', 'wash', id] as const,
  sterilizers: ['cssd', 'sterilizers'] as const,
};

export const cssdQueries = {
  sets: (includeInactive = false) =>
    queryOptions({
      queryKey: cssdKeys.sets(includeInactive),
      queryFn: ({ signal }) =>
        api.get<InstrumentSetDto[]>('/api/v1/cssd/sets', {
          query: { includeInactive: includeInactive || undefined },
          signal,
        }),
      staleTime: 60_000,
    }),
  requests: (filters: { status?: CssdRequestStatus; departmentId?: string; openOnly?: boolean }) =>
    queryOptions({
      queryKey: cssdKeys.requests(filters),
      queryFn: ({ signal }) => api.get<CssdRequestDto[]>('/api/v1/cssd/requests', { query: { ...filters }, signal }),
      refetchInterval: 60_000,
    }),
  receipts: (filters: { from?: string; to?: string; discrepanciesOnly?: boolean }) =>
    queryOptions({
      queryKey: cssdKeys.receipts(filters),
      queryFn: ({ signal }) => api.get<SoiledReceiptDto[]>('/api/v1/cssd/receipts', { query: { ...filters }, signal }),
    }),
  packs: (filters: { setId?: string; status?: PackStatus; expiringWithinDays?: number }) =>
    queryOptions({
      queryKey: cssdKeys.packs(filters),
      queryFn: ({ signal }) => api.get<SterilePackDto[]>('/api/v1/cssd/packs', { query: { ...filters }, signal }),
    }),
  issues: (filters: IssueFilters) =>
    queryOptions({
      queryKey: cssdKeys.issues(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<SetIssueDto>>('/api/v1/cssd/issues', { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  summary: (from: string, to: string) =>
    queryOptions({
      queryKey: cssdKeys.summary(from, to),
      queryFn: ({ signal }) => api.get<CssdSummary>('/api/v1/cssd/reports/summary', { query: { from, to }, signal }),
      refetchInterval: 120_000,
    }),
  loads: (filters: LoadFilters) =>
    queryOptions({
      queryKey: cssdKeys.loads(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<LoadListItem>>('/api/v1/cssd/loads', { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  load: (id: string) =>
    queryOptions({
      queryKey: cssdKeys.load(id),
      queryFn: ({ signal }) => api.get<LoadDto>(`/api/v1/cssd/loads/${id}`, { signal }),
    }),
  recall: (id: string) =>
    queryOptions({
      queryKey: cssdKeys.recall(id),
      queryFn: ({ signal }) => api.get<RecallReport>(`/api/v1/cssd/loads/${id}/recall`, { signal }),
    }),
  washes: (filters: WashFilters) =>
    queryOptions({
      queryKey: cssdKeys.washes(filters),
      queryFn: ({ signal }) =>
        api.get<PagedResult<WashCycleListItem>>('/api/v1/cssd/wash-cycles', {
          query: { pageSize: 25, ...filters },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  wash: (id: string) =>
    queryOptions({
      queryKey: cssdKeys.wash(id),
      queryFn: ({ signal }) => api.get<WashCycleDto>(`/api/v1/cssd/wash-cycles/${id}`, { signal }),
    }),
  /** Each sterilizer's biological monitoring: its last BI test, a BI test due, out of use after a failed BI. */
  sterilizers: () =>
    queryOptions({
      queryKey: cssdKeys.sterilizers,
      queryFn: ({ signal }) => api.get<SterilizerStatusDto[]>('/api/v1/cssd/sterilizers', { signal }),
      refetchInterval: 60_000,
    }),
};

export const cssdApi = {
  createSet: (body: SaveInstrumentSetRequest) => api.post<InstrumentSetDto>('/api/v1/cssd/sets', body),
  updateSet: (id: string, body: SaveInstrumentSetRequest) => api.put<void>(`/api/v1/cssd/sets/${id}`, body),
  createRequest: (body: CreateCssdRequestRequest) => api.post<CssdRequestDto>('/api/v1/cssd/requests', body),
  cancelRequest: (id: string, reason: string) => api.post<void>(`/api/v1/cssd/requests/${id}/cancel`, { reason }),
  receiveSoiled: (body: ReceiveSoiledRequest) => api.post<SoiledReceiptDto>('/api/v1/cssd/receipts', body),
  issue: (body: IssuePacksRequest) => api.post<SetIssueDto[]>('/api/v1/cssd/issues', body),
  recordUse: (issueId: string, body: { patientId: string; usedAt: string | null }) =>
    api.post<void>(`/api/v1/cssd/issues/${issueId}/use`, body),
  acknowledgeRecall: (issueId: string, action: string) =>
    api.post<void>(`/api/v1/cssd/issues/${issueId}/acknowledge-recall`, { action }),
  createLoad: (body: CreateLoadRequest) => api.post<LoadDto>('/api/v1/cssd/loads', body),
  startLoad: (id: string) => api.post<LoadDto>(`/api/v1/cssd/loads/${id}/start`),
  completeLoad: (
    id: string,
    body: {
      temperatureC: number;
      pressureKpa: number | null;
      exposureMinutes: number;
      chemicalIndicator: 'Pass' | 'Fail';
      /** The Class 5 integrator of the load's process challenge device; null when it had none. */
      class5Integrator: 'Pass' | 'Fail' | null;
    },
  ) => api.post<LoadDto>(`/api/v1/cssd/loads/${id}/complete`, body),
  releaseLoad: (id: string) => api.post<LoadDto>(`/api/v1/cssd/loads/${id}/release`),
  /** Releases a held load early, on a clinical reason of at least 10 characters (audited as critical). */
  releaseLoadEarly: (id: string, reason: string) =>
    api.post<LoadDto>(`/api/v1/cssd/loads/${id}/release-early`, { reason }),
  recordBiological: (id: string, body: { result: 'Pass' | 'Fail'; lot: string | null }) =>
    api.post<LoadDto>(`/api/v1/cssd/loads/${id}/biological-indicator`, body),
  abortLoad: (id: string, reason: string) => api.post<LoadDto>(`/api/v1/cssd/loads/${id}/abort`, { reason }),
  startWash: (body: StartWashCycleRequest) => api.post<WashCycleDto>('/api/v1/cssd/wash-cycles', body),
  completeWash: (id: string, body: { temperatureC: number; holdMinutes: number; inspectedClean: boolean }) =>
    api.post<WashCycleDto>(`/api/v1/cssd/wash-cycles/${id}/complete`, body),
  abortWash: (id: string, reason: string) => api.post<WashCycleDto>(`/api/v1/cssd/wash-cycles/${id}/abort`, { reason }),
};
