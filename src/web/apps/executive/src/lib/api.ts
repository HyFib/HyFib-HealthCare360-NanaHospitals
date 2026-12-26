import {
  auth,
  createApiClient,
  useSession,
  type ClientType,
  type KpiSet,
  type KpiValue,
  type LookupItem,
  type LookupKind,
  type PeriodPreset,
  type ReportCatalogueItem,
  type ReportInputs,
  type ReportResult,
} from '@hc360/core';
import type { UseReportLookup } from '@hc360/ui';
import { keepPreviousData, queryOptions, useQuery } from '@tanstack/react-query';
import { gatewayFetch } from './gateway';

export const clientType: ClientType = 'executive';

/**
 * The dashboard's API client, on the address the page came from: the executive dashboard's own, which answers nothing but
 * the dashboard and its sign-in. The access token lives in memory only (`useSession`); the refresh token is an HttpOnly
 * cookie of this address alone, which the page can never read and the staff app never sees.
 */
export const api = createApiClient({
  clientType,
  getAccessToken: () => useSession.getState().accessToken,
  refreshAccessToken: () => auth.refresh(),
  onSessionExpired: () => useSession.getState().clear(),
  fetch: gatewayFetch,
});

/** GET /api/v1/executive/access: what the hospital gave the account here. The server refuses the rest all the same. */
export interface ExecutiveAccess {
  /** The headline figures and the reports. */
  reports: boolean;
  /** The monthly report of out-patients, in-patients and discharges. */
  monthly: boolean;
}

/** GET /api/v1/executive/reports (ExecutiveCatalogueDto): the reports to choose from, none of which names a patient. */
export interface ExecutiveCatalogue {
  reports: ReportCatalogueItem[];
  periods: PeriodPreset[];
  canConsolidate: boolean;
}

/** One part of the monthly report: a report of the catalogue, run for the month. */
export interface MonthlySection {
  key: string;
  title: string;
  report: ReportResult;
}

/** GET /api/v1/executive/monthly (MonthlyReportDto). */
export interface MonthlyReport {
  /** The first day of the month, and its last, or today while it is running. */
  month: string;
  to: string;
  running: boolean;
  previousFrom: string;
  previousTo: string;
  facilityName: string;
  departmentName: string | null;
  figures: KpiValue[];
  sections: MonthlySection[];
  generatedAt: string;
  dataSource: string;
}

/** A page of a report, and the column it is sorted by when not the report's own. */
export interface ReportPage {
  page: number;
  pageSize: number;
  sort?: string;
  desc?: boolean;
}

/** GET /api/v1/executive/facilities (ExecutiveFacilitiesDto). */
export interface ExecutiveFacilities {
  facilities: LookupItem[];
  /** The figures of every facility together may be shown (`facilityId=all`). */
  allFacilities: boolean;
  /** The facility of the session, whose figures show unless another is chosen. */
  currentFacilityId: string | null;
}

/** Asks for every facility together (the server's ReportKeys.AllFacilities). */
export const ALL_FACILITIES = 'all';

/** The choices of the facility list: the facilities the person may see, then all of them together when allowed. */
export function facilityChoices(data: ExecutiveFacilities | undefined): { value: string; label: string }[] {
  if (!data) {
    return [];
  }
  const choices = data.facilities.map((f) => ({ value: f.id, label: f.name }));
  return data.allFacilities && data.facilities.length > 1
    ? [...choices, { value: ALL_FACILITIES, label: 'All facilities' }]
    : choices;
}

/** The figures are read again every five minutes while the dashboard is in view, as the staff app's dashboard reads them. */
export const REFRESH_EVERY_MS = 5 * 60_000;

const BASE = '/api/v1/executive';

export const executiveKeys = {
  all: ['executive'] as const,
  facilities: ['executive', 'facilities'] as const,
  kpis: ['executive', 'kpis'] as const,
  monthly: ['executive', 'monthly'] as const,
  runs: ['executive', 'run'] as const,
};

export const executiveQueries = {
  access: () =>
    queryOptions({
      queryKey: ['executive', 'access'],
      queryFn: ({ signal }) => api.get<ExecutiveAccess>(`${BASE}/access`, { signal }),
      staleTime: Infinity,
    }),
  catalogue: () =>
    queryOptions({
      queryKey: ['executive', 'reports'],
      queryFn: ({ signal }) => api.get<ExecutiveCatalogue>(`${BASE}/reports`, { signal }),
      staleTime: 10 * 60_000,
    }),
  run: (reportId: string, inputs: ReportInputs, page: ReportPage) =>
    queryOptions({
      queryKey: [...executiveKeys.runs, reportId, inputs, page],
      queryFn: ({ signal }) =>
        api.get<ReportResult>(`${BASE}/reports/${encodeURIComponent(reportId)}/run`, {
          query: { ...inputs, ...page },
          signal,
          timeoutMs: 120_000,
        }),
      placeholderData: keepPreviousData,
    }),
  /** `month`: any day of it ("yyyy-MM-dd"). */
  monthly: (month: string, facilityId: string | undefined, departmentId: string | undefined) =>
    queryOptions({
      queryKey: [...executiveKeys.monthly, month, facilityId ?? null, departmentId ?? null],
      queryFn: ({ signal }) =>
        api.get<MonthlyReport>(`${BASE}/monthly`, {
          query: { month, facilityId, departmentId },
          signal,
          timeoutMs: 120_000,
        }),
      placeholderData: keepPreviousData,
    }),
  lookup: (kind: LookupKind, facilityId?: string, search?: string) =>
    queryOptions({
      queryKey: ['executive', 'lookup', kind, facilityId ?? '', search ?? ''],
      queryFn: ({ signal }) =>
        api.get<LookupItem[]>(`${BASE}/lookups/${kind}`, {
          query: { facilityId, search: search || undefined },
          signal,
        }),
      staleTime: 10 * 60_000,
      placeholderData: keepPreviousData,
    }),
  facilities: () =>
    queryOptions({
      queryKey: executiveKeys.facilities,
      queryFn: ({ signal }) => api.get<ExecutiveFacilities>(`${BASE}/facilities`, { signal }),
      staleTime: 10 * 60_000,
    }),
  /** `facilityId`: a facility's id, `ALL_FACILITIES`, or undefined for the session's facility. */
  kpis: (from: string, to: string, facilityId: string | undefined) =>
    queryOptions({
      queryKey: [...executiveKeys.kpis, from, to, facilityId ?? null],
      // A long period over the reporting copy can take a while the first time; the server keeps the answer for a while.
      queryFn: ({ signal }) =>
        api.get<KpiSet>(`${BASE}/kpis`, { query: { from, to, facilityId }, signal, timeoutMs: 120_000 }),
      refetchInterval: REFRESH_EVERY_MS,
      // The figures of the previous choice stay while the next ones load, so the cards do not flash empty.
      placeholderData: keepPreviousData,
    }),
};

/** The choices of a filter, from this address (see `UseReportLookup`). */
export const useLookup: UseReportLookup = (kind, { facilityId, search, enabled }) =>
  useQuery({ ...executiveQueries.lookup(kind, facilityId, search), enabled });
