import { auth, createApiClient, useSession, type ClientType, type KpiSet, type LookupItem } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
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
};

export const executiveQueries = {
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
