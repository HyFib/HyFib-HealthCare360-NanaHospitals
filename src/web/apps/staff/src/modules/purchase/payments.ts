import type { PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';

const BASE = '/api/v1/purchase';

export const VENDOR_PAYMENT_MODES = ['Cash', 'Cheque', 'BankTransfer', 'Upi', 'Other'] as const;
export type VendorPaymentMode = (typeof VENDOR_PAYMENT_MODES)[number];
export const paymentModeLabel: Record<VendorPaymentMode, string> = {
  Cash: 'Cash',
  Cheque: 'Cheque',
  BankTransfer: 'Bank transfer (NEFT / RTGS / IMPS)',
  Upi: 'UPI',
  Other: 'Other',
};

export interface VendorPaymentAllocation {
  goodsReceiptId: string;
  vendorInvoiceNumber: string;
  amount: number;
}

export interface VendorPayment {
  id: string;
  number: string;
  vendorId: string;
  vendorName: string;
  paidOn: string;
  mode: VendorPaymentMode;
  reference: string | null;
  amount: number;
  /** What is paid beyond the invoices named: an advance on the supplier's account. */
  advance: number;
  remarks: string | null;
  status: 'Posted' | 'Cancelled';
  cancelReason: string | null;
  allocations: VendorPaymentAllocation[];
  version: number;
}

export interface OpenInvoice {
  goodsReceiptId: string;
  grnNumber: string;
  vendorInvoiceNumber: string;
  invoiceDate: string;
  receivedOn: string;
  amount: number;
  paid: number;
  outstanding: number;
}

export interface OpeningBalance {
  id: string;
  vendorId: string;
  vendorName: string;
  asOf: string;
  amount: number;
  note: string | null;
  version: number;
}

export interface RecordVendorPaymentRequest {
  vendorId: string;
  paidOn: string;
  mode: VendorPaymentMode;
  reference: string | null;
  amount: number;
  remarks: string | null;
  allocations: { goodsReceiptId: string; amount: number }[];
}

export interface SaveOpeningBalanceRequest {
  asOf: string;
  amount: number;
  note: string | null;
  version: number | null;
}

export const vendorPaymentKeys = { all: ['purchase', 'payments'] as const };

export const vendorPaymentQueries = {
  list: (filters: { vendorId?: string; status?: 'Posted' | 'Cancelled'; page?: number }) =>
    queryOptions({
      queryKey: [...vendorPaymentKeys.all, 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<VendorPayment>>(`${BASE}/payments`, { query: { pageSize: 25, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  openInvoices: (vendorId: string) =>
    queryOptions({
      queryKey: [...vendorPaymentKeys.all, 'open-invoices', vendorId],
      queryFn: ({ signal }) => api.get<OpenInvoice[]>(`${BASE}/vendors/${vendorId}/open-invoices`, { signal }),
    }),
  openingBalances: () =>
    queryOptions({
      queryKey: [...vendorPaymentKeys.all, 'opening-balances'],
      queryFn: ({ signal }) => api.get<OpeningBalance[]>(`${BASE}/opening-balances`, { signal }),
    }),
};

export const vendorPaymentApi = {
  record: (body: RecordVendorPaymentRequest) => api.post<VendorPayment>(`${BASE}/payments`, body),
  cancel: (id: string, reason: string) => api.post<void>(`${BASE}/payments/${id}/cancel`, { reason }),
  saveOpeningBalance: (vendorId: string, body: SaveOpeningBalanceRequest) =>
    api.put<OpeningBalance>(`${BASE}/opening-balances/${vendorId}`, body),
};

/** Rupees to the paisa: the amounts a payment names are compared as whole paise so 0.1 + 0.2 never overshoots. */
export function toPaise(value: number): number {
  return Math.round(value * 100);
}

/** Splits a payment over invoices oldest first (the order the open invoices come in), leaving the rest as an advance. */
export function autoAllocate(invoices: readonly OpenInvoice[], amount: number): Record<string, number> {
  let left = toPaise(amount);
  const result: Record<string, number> = {};
  for (const invoice of invoices) {
    if (left <= 0) {
      break;
    }
    const part = Math.min(left, toPaise(invoice.outstanding));
    if (part > 0) {
      result[invoice.goodsReceiptId] = part / 100;
      left -= part;
    }
  }
  return result;
}
