import type { DownloadedFile, PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { billingKeys } from './api';

/** The IP advance list: every advance taken in a period, with its patient, stay, doctor and ward. */

/** One advance (mirrors `IpAdvanceListItem`); `ward` is the ward the patient is in, or was in last. */
export interface IpAdvanceListItem {
  id: string;
  receiptNumber: string;
  receivedAt: string;
  receivedByName: string | null;
  counter: string | null;
  patientId: string;
  uhid: string | null;
  patientName: string | null;
  age: string | null;
  gender: string | null;
  ipAccountId: string;
  admissionNumber: string;
  doctor: string | null;
  ward: string | null;
  modes: string;
  amount: number;
  /** What a reversal took back as money not received (a cheque returned). */
  reversedAmount: number;
}

/** A page of the list; the totals are of every advance that matches, not only the page's. */
export interface IpAdvanceList extends Pick<
  PagedResult<IpAdvanceListItem>,
  'items' | 'page' | 'pageSize' | 'totalCount'
> {
  totalAmount: number;
  totalReversed: number;
}

export interface IpAdvanceFilters {
  from: string;
  to: string;
  search?: string;
  page?: number;
  pageSize?: number;
}

/** The most rows the server gives in one page. */
const LARGEST_PAGE = 200;

const PATH = '/api/v1/billing/ip-advances';

/** Under the receipts' key, so an advance taken at any counter refreshes the list. */
export const ipAdvances = (filters: IpAdvanceFilters) =>
  queryOptions({
    queryKey: [...billingKeys.receipts(), 'ip-advances', filters],
    queryFn: ({ signal }) => api.get<IpAdvanceList>(PATH, { query: { ...filters }, signal }),
    placeholderData: keepPreviousData,
  });

/** Every advance that matches, oldest first, for the printed list. */
export async function allIpAdvances(filters: Omit<IpAdvanceFilters, 'page' | 'pageSize'>): Promise<IpAdvanceList> {
  const first = await api.get<IpAdvanceList>(PATH, { query: { ...filters, page: 1, pageSize: LARGEST_PAGE } });
  const items = [...first.items];
  for (let page = 2; items.length < first.totalCount; page += 1) {
    const next = await api.get<IpAdvanceList>(PATH, { query: { ...filters, page, pageSize: LARGEST_PAGE } });
    if (next.items.length === 0) {
      break;
    }
    items.push(...next.items);
  }
  return { ...first, items: items.reverse() };
}

export const exportIpAdvances = (filters: Omit<IpAdvanceFilters, 'page' | 'pageSize'>): Promise<DownloadedFile> =>
  api.download(`${PATH}/export`, { query: { ...filters } });

// ------------------------------------------------------------------ periods

export const ADVANCE_PERIODS = ['today', 'yesterday', 'week', 'month', 'dates'] as const;
export type AdvancePeriod = (typeof ADVANCE_PERIODS)[number];

export const ADVANCE_PERIOD_LABEL: Record<AdvancePeriod, string> = {
  today: 'Today',
  yesterday: 'Yesterday',
  week: 'This week',
  month: 'This month',
  dates: 'Choose dates',
};

const shifted = (day: string, days: number) => {
  const at = new Date(`${day}T00:00:00Z`);
  at.setUTCDate(at.getUTCDate() + days);
  return at.toISOString().slice(0, 10);
};

/** The first and last day of a period, `today` being the hospital's day (yyyy-mm-dd). A week starts on Monday. */
export function advanceDates(
  period: AdvancePeriod,
  today: string,
  chosen: { from?: string; to?: string } = {},
): { from: string; to: string } {
  switch (period) {
    case 'today':
      return { from: today, to: today };
    case 'yesterday':
      return { from: shifted(today, -1), to: shifted(today, -1) };
    case 'week':
      return { from: shifted(today, -((new Date(`${today}T00:00:00Z`).getUTCDay() + 6) % 7)), to: today };
    case 'month':
      return { from: `${today.slice(0, 8)}01`, to: today };
    case 'dates': {
      const from = chosen.from ?? chosen.to ?? today;
      return { from, to: chosen.to ?? (from > today ? from : today) };
    }
  }
}
