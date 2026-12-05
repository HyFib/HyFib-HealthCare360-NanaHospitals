import type { PagedResult } from '@hc360/core';
import { infiniteQueryOptions, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type {
  PortalBillDetail,
  PortalBillListItem,
  PortalPaymentOrder,
  PortalPaymentStatus,
  PortalReceipt,
  PortalRefund,
} from '@/lib/types';

const PAGE_SIZE = 50;
const id = (value: string) => encodeURIComponent(value);

/** The hospital's official PDF of a bill. */
export function billPdfPath(billId: string): string {
  return `/api/v1/portal/bills/${id(billId)}/pdf`;
}

/** The hospital's PDF of a receipt (PP-02): the facility's payment receipt template, in the language chosen in the portal. */
export function receiptPdfPath(receiptId: string): string {
  return `/api/v1/portal/receipts/${id(receiptId)}/pdf`;
}

/** How long the portal waits for the receipt of a payment the gateway has just confirmed (the server writes it next). */
const RECEIPT_WAIT_MS = 3000;
const RECEIPT_WAIT_TRIES = 10;

/** Under the bills' key, so a bill paid online refreshes them too. */
export const receiptQueries = {
  /** The patient's online payments, newest first: an appointment's prepayment (which no bill shows) and bills paid online. */
  online: (patientId: string) =>
    queryOptions({
      queryKey: ['portal', patientId, 'bills', 'receipts', 'online'],
      queryFn: ({ signal }) => api.get<PortalReceipt[]>('/api/v1/portal/receipts', { query: { patientId }, signal }),
    }),

  /**
   * The receipt of an appointment's prepayment; it follows a rescheduled booking. Just after the gateway confirms a
   * payment the server may not have written the receipt yet, so an empty answer is asked again for half a minute.
   */
  appointment: (patientId: string, appointmentId: string) =>
    queryOptions({
      queryKey: ['portal', patientId, 'bills', 'receipts', 'appointment', appointmentId],
      queryFn: ({ signal }) =>
        api.get<PortalReceipt[]>('/api/v1/portal/receipts', { query: { appointmentId }, signal }),
      refetchInterval: (query) =>
        query.state.data?.length === 0 && query.state.dataUpdateCount < RECEIPT_WAIT_TRIES ? RECEIPT_WAIT_MS : false,
    }),
};

export const billQueries = {
  all: (patientId: string) => ['portal', patientId, 'bills'] as const,

  list: (patientId: string) =>
    infiniteQueryOptions({
      queryKey: ['portal', patientId, 'bills', 'list'],
      queryFn: ({ pageParam, signal }) =>
        api.get<PagedResult<PortalBillListItem>>('/api/v1/portal/bills', {
          query: { patientId, page: pageParam, pageSize: PAGE_SIZE },
          signal,
        }),
      initialPageParam: 1,
      getNextPageParam: (last) => (last.page * last.pageSize < last.totalCount ? last.page + 1 : undefined),
    }),

  /** The patient's refunds, newest first: where each stands and the reference to trace it by. */
  refunds: (patientId: string) =>
    queryOptions({
      queryKey: ['portal', patientId, 'bills', 'refunds'],
      queryFn: ({ signal }) => api.get<PortalRefund[]>('/api/v1/portal/refunds', { query: { patientId }, signal }),
    }),

  detail: (patientId: string, billId: string) =>
    queryOptions({
      queryKey: ['portal', patientId, 'bills', 'detail', billId],
      queryFn: ({ signal }) => api.get<PortalBillDetail>(`/api/v1/portal/bills/${id(billId)}`, { signal }),
    }),
};

export const billApi = {
  /** Creates a gateway checkout order for the bill's balance. */
  pay: (billId: string) => api.post<PortalPaymentOrder>(`/api/v1/portal/bills/${id(billId)}/pay`),
  /** Asks the server to confirm the payment with the gateway (server to server) and record it. */
  verify: (billId: string, orderRowId: string) =>
    api.post<PortalPaymentStatus>(`/api/v1/portal/bills/${id(billId)}/payments/${id(orderRowId)}/verify`),
};
