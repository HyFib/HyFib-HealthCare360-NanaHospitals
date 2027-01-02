import type { PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { StoreDto } from '@/modules/inventory/api';
import { PREFERRED_STORES } from '@/modules/inventory/stores';

// Medical camps: medicines given free of cost at a camp, from a pharmacy store (docs/modules/pharmacy.md, "Medical camps").

export const CAMP_STATUSES = ['Open', 'Closed', 'Cancelled'] as const;
export type MedicalCampStatus = (typeof CAMP_STATUSES)[number];

export const campStatusLabel: Record<MedicalCampStatus, string> = {
  Open: 'Open',
  Closed: 'Closed',
  Cancelled: 'Cancelled',
};

export interface MedicalCampListItem {
  id: string;
  number: string;
  name: string;
  campDate: string;
  place: string;
  organiser: string | null;
  doctorName: string | null;
  status: MedicalCampStatus;
  /** The count staff wrote, or the people recorded by name when those are more. */
  peopleSeen: number | null;
  /** How many people are recorded by name (camp visitors, a permission of its own). */
  peopleRecorded: number;
  issues: number;
  costValue: number;
  mrpValue: number;
}

export interface CampIssueLineDto {
  id: string;
  itemId: string;
  itemName: string;
  batchNumber: string;
  expiryDate: string | null;
  quantity: number;
  returnedQuantity: number;
  outstandingQuantity: number;
  unitCost: number;
  unitMrp: number;
  gstRate: number;
  costValue: number;
  mrpValue: number;
  inputGst: number;
}

export interface CampIssueDto {
  id: string;
  number: string;
  storeId: string;
  storeName: string | null;
  issuedAt: string;
  issuedBy: string | null;
  remarks: string | null;
  sellerGstin: string | null;
  costValue: number;
  mrpValue: number;
  lines: CampIssueLineDto[];
}

export interface CampItemTotal {
  itemId: string;
  itemName: string;
  issued: number;
  returned: number;
  given: number;
  costValue: number;
  mrpValue: number;
  inputGst: number;
}

export interface MedicalCampDetail {
  id: string;
  number: string;
  name: string;
  campDate: string;
  place: string;
  organiser: string | null;
  doctorName: string | null;
  storeId: string;
  storeName: string | null;
  /** The count staff wrote, or the people recorded by name when those are more. */
  peopleSeen: number | null;
  /** The count staff wrote, as it is edited. */
  peopleCounted: number | null;
  peopleRecorded: number;
  notes: string | null;
  status: MedicalCampStatus;
  closedAt: string | null;
  closedBy: string | null;
  cancelReason: string | null;
  costValue: number;
  mrpValue: number;
  inputGst: number;
  items: CampItemTotal[];
  issues: CampIssueDto[];
  version: number;
}

export interface SaveMedicalCampRequest {
  name: string;
  campDate: string;
  place: string;
  organiser: string | null;
  doctorName: string | null;
  storeId: string;
  peopleSeen: number | null;
  notes: string | null;
  version?: number;
}

export interface CampIssueLineInput {
  itemId: string;
  quantity: number;
  batchId?: string | null;
  laterBatchReason?: string | null;
}

export interface CampIssueRequest {
  storeId: string | null;
  remarks: string | null;
  lines: CampIssueLineInput[];
}

export interface CampIssueCreated {
  id: string;
  number: string;
  costValue: number;
  shortfalls: { lineId: string | null; itemId: string; itemName: string; requested: number; issued: number }[];
}

export interface CampFilters {
  status?: MedicalCampStatus;
  search?: string;
  page?: number;
}

const BASE = '/api/v1/pharmacy/camps';

export const campKeys = {
  all: ['pharmacy', 'camps'] as const,
};

export const campQueries = {
  list: (filters: CampFilters) =>
    queryOptions({
      queryKey: ['pharmacy', 'camps', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<MedicalCampListItem>>(BASE, { query: { ...filters, pageSize: 25 }, signal }),
      placeholderData: keepPreviousData,
    }),
  detail: (id: string) =>
    queryOptions({
      queryKey: ['pharmacy', 'camps', 'detail', id],
      queryFn: ({ signal }) => api.get<MedicalCampDetail>(`${BASE}/${id}`, { signal }),
    }),
};

export const campApi = {
  plan: (body: SaveMedicalCampRequest) => api.post<{ id: string; number: string }>(BASE, body),
  update: (id: string, body: SaveMedicalCampRequest) => api.put<void>(`${BASE}/${id}`, body),
  close: (id: string, peopleSeen: number | null, version: number) =>
    api.post<void>(`${BASE}/${id}/close`, { peopleSeen, version }),
  cancel: (id: string, reason: string, version: number) => api.post<void>(`${BASE}/${id}/cancel`, { reason, version }),
  issue: (id: string, body: CampIssueRequest) => api.post<CampIssueCreated>(`${BASE}/${id}/issues`, body),
  takeBack: (id: string, issueId: string, lines: { campIssueLineId: string; quantity: number }[], reason: string) =>
    api.post<void>(`${BASE}/${id}/issues/${issueId}/returns`, { lines, reason }),
};

/**
 * The pharmacies a camp's medicines come from: not the IP pharmacy, whose stock is for the wards (Nana Hospitals, Dec
 * 2026), unless the camp was planned from it or the hospital has no other.
 */
export function campStores(stores: readonly StoreDto[], chosen?: string | null): StoreDto[] {
  const others = stores.filter(
    (s) => s.id === chosen || !PREFERRED_STORES['pharmacy-ip'].includes(s.code.toUpperCase()),
  );
  return others.length > 0 ? others : [...stores];
}

/** What a camp line has still at the camp after what came back, never below nothing. */
export function stillOut(line: Pick<CampIssueLineDto, 'quantity' | 'returnedQuantity'>): number {
  return Math.max(line.quantity - line.returnedQuantity, 0);
}

/** The report screen's search for a camp report covering one day (the camp's), or the period given. */
export function campReportSearch(from: string, to: string = from): Record<string, string> {
  return { period: 'custom', from, to };
}
