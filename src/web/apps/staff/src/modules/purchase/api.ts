import type { Address, PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { DocumentCreated } from '@/modules/inventory/api';

export const REQUISITION_STATUSES = ['Submitted', 'Approved', 'Rejected', 'Ordered', 'Cancelled'] as const;
export type RequisitionStatus = (typeof REQUISITION_STATUSES)[number];

export const ORDER_STATUSES = [
  'Draft',
  'Submitted',
  'Approved',
  'Sent',
  'PartiallyReceived',
  'Closed',
  'Cancelled',
] as const;
export type PurchaseOrderStatus = (typeof ORDER_STATUSES)[number];
export const orderStatusLabel: Record<PurchaseOrderStatus, string> = {
  Draft: 'Draft',
  Submitted: 'Awaiting approval',
  Approved: 'Approved',
  Sent: 'Sent to vendor',
  PartiallyReceived: 'Partly received',
  Closed: 'Closed',
  Cancelled: 'Cancelled',
};
/**
 * Width of a list's Status column of purchase orders: the badge of its longest label, "Awaiting approval", whole in the
 * CI runner's font (DejaVu Sans, 137 px with the badge's padding) and so in Segoe UI. A table cell cuts a badge off
 * without an ellipsis, as it did to "Awaiting app" at a 1024 px window.
 */
export const ORDER_STATUS_WIDTH = 144;

export const GRN_STATUSES = ['Draft', 'Posted', 'Cancelled'] as const;
export type GoodsReceiptStatus = (typeof GRN_STATUSES)[number];

// ---------------------------------------------------------------------------------------------- vendors

export interface VendorListItem {
  id: string;
  code: string;
  name: string;
  gstin: string | null;
  drugLicenseNumber: string | null;
  drugLicenseValidUntil: string | null;
  drugLicenseExpired: boolean;
  contactPerson: string | null;
  phone: string | null;
  city: string | null;
  paymentTermsDays: number;
  rating: number;
  isActive: boolean;
}

export interface VendorDetail {
  id: string;
  code: string;
  name: string;
  gstin: string | null;
  pan: string | null;
  drugLicenseNumber: string | null;
  drugLicenseValidUntil: string | null;
  contactPerson: string | null;
  phone: string | null;
  email: string | null;
  address: Address;
  paymentTermsDays: number;
  rating: number;
  notes: string | null;
  isActive: boolean;
  version: number;
}

export type SaveVendorRequest = Omit<VendorDetail, 'id' | 'version' | 'address'> & {
  address: Address | null;
  version: number | null;
};

// ---------------------------------------------------------------------------------------------- requisitions

export interface RequisitionListItem {
  id: string;
  number: string;
  storeId: string;
  storeName: string;
  status: RequisitionStatus;
  requiredBy: string | null;
  lineCount: number;
  createdAt: string;
  requestedBy: string | null;
}

export interface RequisitionDetail {
  id: string;
  number: string;
  storeId: string;
  storeName: string;
  status: RequisitionStatus;
  requiredBy: string | null;
  remarks: string | null;
  rejectReason: string | null;
  purchaseOrderId: string | null;
  createdAt: string;
  decidedAt: string | null;
  lines: { id: string; itemId: string; itemName: string; quantity: number; remarks: string | null }[];
  version: number;
}

export interface CreateRequisitionRequest {
  storeId: string;
  requiredBy: string | null;
  remarks: string | null;
  lines: { itemId: string; quantity: number; remarks: string | null }[];
}

// ---------------------------------------------------------------------------------------------- purchase orders

export interface PurchaseOrderListItem {
  id: string;
  number: string;
  vendorId: string;
  vendorName: string;
  storeId: string;
  storeName: string;
  orderDate: string;
  expectedDeliveryDate: string | null;
  status: PurchaseOrderStatus;
  netAmount: number;
  lineCount: number;
}

export interface PurchaseOrderLineDto {
  id: string;
  itemId: string;
  itemName: string;
  purchaseUnit: string;
  quantity: number;
  freeQuantity: number;
  rate: number;
  discountPercent: number;
  gstRate: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
  lineTotal: number;
  receivedQuantity: number;
  pendingQuantity: number;
  /** Free (scheme) quantity of the line already received. */
  receivedFreeQuantity: number;
}

export interface PurchaseOrderDetail {
  id: string;
  number: string;
  vendorId: string;
  vendorName: string;
  vendorGstin: string | null;
  storeId: string;
  storeName: string;
  requisitionId: string | null;
  orderDate: string;
  expectedDeliveryDate: string | null;
  isInterState: boolean;
  paymentTermsDays: number;
  remarks: string | null;
  status: PurchaseOrderStatus;
  reviewNote: string | null;
  approvedAt: string | null;
  sentAt: string | null;
  closedAt: string | null;
  closeReason: string | null;
  grossAmount: number;
  discountAmount: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
  roundOff: number;
  netAmount: number;
  lines: PurchaseOrderLineDto[];
  version: number;
  /**
   * What the reader did as one of the order's makers, so that someone else must approve it: raised it, changed its
   * draft or submitted it. Null when they did none of these (maker-checker).
   */
  yourPart?: 'raised' | 'changed' | 'submitted' | null;
}

export interface PurchaseOrderLineInput {
  itemId: string;
  quantity: number;
  freeQuantity: number;
  rate: number;
  discountPercent: number;
  gstRate: number | null;
}

export interface SavePurchaseOrderRequest {
  vendorId: string;
  storeId: string;
  requisitionId: string | null;
  expectedDeliveryDate: string | null;
  paymentTermsDays: number | null;
  remarks: string | null;
  lines: PurchaseOrderLineInput[];
  version: number | null;
}

// ---------------------------------------------------------------------------------------------- goods receipts

export interface GoodsReceiptListItem {
  id: string;
  number: string;
  vendorId: string;
  vendorName: string;
  storeId: string;
  storeName: string;
  vendorInvoiceNumber: string;
  vendorInvoiceDate: string | null;
  receivedOn: string;
  status: GoodsReceiptStatus;
  netAmount: number;
  purchaseOrderId: string | null;
}

export interface GoodsReceiptLineDto {
  id: string;
  itemId: string;
  itemName: string;
  purchaseOrderLineId: string | null;
  batchNumber: string;
  manufactureDate: string | null;
  expiryDate: string | null;
  quantity: number;
  freeQuantity: number;
  rate: number;
  mrp: number;
  discountPercent: number;
  gstRate: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
  lineTotal: number;
  baseQuantity: number;
  unitCost: number;
  unitMrp: number;
  stockBatchId: string | null;
  /** The item's code and the unit stock is counted in, for pharmacy tags. */
  itemCode?: string | null;
  baseUnit?: string | null;
  /** Base units in one purchase unit as received, and the purchase unit's name ("STRIP"). */
  unitsPerPack?: number;
  purchaseUnit?: string | null;
}

export interface GoodsReceiptDetail {
  id: string;
  number: string;
  vendorId: string;
  vendorName: string;
  vendorGstin: string | null;
  storeId: string;
  storeName: string;
  purchaseOrderId: string | null;
  vendorInvoiceNumber: string;
  vendorInvoiceDate: string | null;
  receivedOn: string;
  isInterState: boolean;
  status: GoodsReceiptStatus;
  remarks: string | null;
  postedAt: string | null;
  grossAmount: number;
  discountAmount: number;
  taxableAmount: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
  roundOff: number;
  netAmount: number;
  lines: GoodsReceiptLineDto[];
  version: number;
  /** The invoice's total as the supplier printed it, when entered: what the checker compares with `netAmount`. */
  vendorInvoiceAmount: number | null;
  /** Since when a request for a second person to post it into stock has been waiting, if one is. */
  approvalWaitingSince: string | null;
  /** The transportation the supplier charged on the invoice, before any GST on it, in `netAmount`. */
  transportAmount: number;
  /** The rate of GST charged on the transportation (0: none), and that GST, in the receipt's CGST and SGST or IGST. */
  transportGstRate: number;
  transportGstAmount: number;
}

export interface GoodsReceiptLineInput {
  itemId: string;
  purchaseOrderLineId: string | null;
  batchNumber: string | null;
  manufactureDate: string | null;
  expiryDate: string | null;
  quantity: number;
  freeQuantity: number;
  rate: number;
  mrp: number;
  discountPercent: number;
  gstRate: number | null;
  acceptShortExpiry: boolean;
  /** Base units in one strip or pack on this bill; null for the item master's. */
  unitsPerPack: number | null;
}

export interface CreateGoodsReceiptRequest {
  vendorId: string;
  storeId: string;
  purchaseOrderId: string | null;
  vendorInvoiceNumber: string;
  vendorInvoiceDate: string | null;
  receivedOn: string | null;
  remarks: string | null;
  lines: GoodsReceiptLineInput[];
  /** Ask, as it is saved, for someone else to check it against the invoice and post it into stock. */
  sendForApproval: boolean;
  vendorInvoiceAmount: number | null;
  /** The transportation the supplier charged on the invoice, before any GST on it. */
  transportAmount: number;
  /** The rate of GST the supplier charged on the transportation; 0 when it charged none. */
  transportGstRate: number;
  /**
   * Asking for a second person to accept rates above the purchase order's (`POST /grns/rate-variance-approval`): why the
   * supplier invoiced them, at least 10 characters.
   */
  rateVarianceReason?: string | null;
}

/**
 * One line of a receipt that costs more than its purchase order: the order's line against the line invoiced, each as rate,
 * discount, quantities and the net unit cost they come to (rate less discount, over the quantity and free quantity), and what
 * the difference comes to over the units received.
 */
export interface RateVarianceLine {
  orderLineId: string;
  itemName: string;
  orderRate: number;
  orderDiscountPercent: number;
  orderQuantity: number;
  orderFreeQuantity: number;
  orderNetCost: number;
  rate: number;
  discountPercent: number;
  quantity: number;
  freeQuantity: number;
  netCost: number;
  excessAmount: number;
  /** In words, why it needs a second person: above the order's cost, free goods short of or beyond what the order promised. */
  why: string;
}

/** A line of a receivable order of the vendor for an item a receipt with no order brings. */
export interface OpenOrderLine {
  orderId: string;
  orderNumber: string;
  itemId: string;
  itemName: string;
  pendingQuantity: number;
  /** What a unit costs on the order: rate less discount, over the quantity and free quantity. */
  netCost: number;
}

/** What the server says with `grn.rate_above_order` (422): the order and the lines that cost more than it. */
export interface RateAboveOrder {
  purchaseOrder: string;
  lines: RateVarianceLine[];
}

export interface GoodsReceiptCreated {
  id: string;
  number: string;
  status: GoodsReceiptStatus;
  netAmount: number;
  /** The request for a second person to post it, when one was asked for. */
  approvalId: string | null;
}

// ---------------------------------------------------------------------------------------------- queries

const BASE = '/api/v1/purchase';
export const PAGE_SIZE = 25;

export interface OrderFilters {
  status?: PurchaseOrderStatus;
  /** Only orders ready to convert into a purchase entry: approved, sent to the vendor or partly received. */
  receivable?: boolean;
  vendorId?: string;
  storeId?: string;
  from?: string;
  to?: string;
  search?: string;
  page?: number;
}

export const purchaseKeys = { all: ['purchase'] as const };

export const purchaseQueries = {
  /** The vendor's receivable orders into the store for the items, which a receipt with no order is not compared with. */
  openOrders: (vendorId: string, storeId: string, itemIds: string[]) =>
    queryOptions({
      queryKey: ['purchase', 'open-orders', vendorId, storeId, itemIds],
      queryFn: ({ signal }) =>
        api.get<OpenOrderLine[]>(`${BASE}/grns/open-orders`, { query: { vendorId, storeId, itemIds }, signal }),
    }),
  vendors: (filters: { search?: string; includeInactive?: boolean; page?: number; pageSize?: number }) =>
    queryOptions({
      queryKey: ['purchase', 'vendors', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<VendorListItem>>(`${BASE}/vendors`, { query: { pageSize: PAGE_SIZE, ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  vendor: (id: string) =>
    queryOptions({
      queryKey: ['purchase', 'vendor', id],
      queryFn: ({ signal }) => api.get<VendorDetail>(`${BASE}/vendors/${id}`, { signal }),
    }),
  requisitions: (filters: { status?: RequisitionStatus; storeId?: string; search?: string; page?: number }) =>
    queryOptions({
      queryKey: ['purchase', 'requisitions', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<RequisitionListItem>>(`${BASE}/requisitions`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  requisition: (id: string) =>
    queryOptions({
      queryKey: ['purchase', 'requisition', id],
      queryFn: ({ signal }) => api.get<RequisitionDetail>(`${BASE}/requisitions/${id}`, { signal }),
    }),
  orders: (filters: OrderFilters) =>
    queryOptions({
      queryKey: ['purchase', 'orders', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<PurchaseOrderListItem>>(`${BASE}/orders`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  order: (id: string) =>
    queryOptions({
      queryKey: ['purchase', 'order', id],
      queryFn: ({ signal }) => api.get<PurchaseOrderDetail>(`${BASE}/orders/${id}`, { signal }),
    }),
  grns: (filters: {
    status?: GoodsReceiptStatus;
    /** The purchase entries converted from one purchase order. */
    purchaseOrderId?: string;
    vendorId?: string;
    storeId?: string;
    from?: string;
    to?: string;
    search?: string;
    page?: number;
  }) =>
    queryOptions({
      queryKey: ['purchase', 'grns', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<GoodsReceiptListItem>>(`${BASE}/grns`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  grn: (id: string) =>
    queryOptions({
      queryKey: ['purchase', 'grn', id],
      queryFn: ({ signal }) => api.get<GoodsReceiptDetail>(`${BASE}/grns/${id}`, { signal }),
    }),
  /** Count only (page size 1) — for overview tiles. */
  count: (kind: 'requisitions' | 'orders' | 'grns', status: string) =>
    queryOptions({
      queryKey: ['purchase', 'count', kind, status],
      queryFn: ({ signal }) =>
        api.get<PagedResult<unknown>>(`${BASE}/${kind}`, { query: { status, pageSize: 1 }, signal }),
      select: (result) => result.totalCount,
      refetchInterval: 120_000,
    }),
};

export const purchaseApi = {
  saveVendor: async (id: string | null, body: SaveVendorRequest): Promise<string> =>
    id
      ? (await api.put<void>(`${BASE}/vendors/${id}`, body), id)
      : (await api.post<{ id: string }>(`${BASE}/vendors`, body)).id,
  createRequisition: (body: CreateRequisitionRequest) => api.post<DocumentCreated>(`${BASE}/requisitions`, body),
  requisitionFromReorder: (storeId: string) =>
    api.post<DocumentCreated>(`${BASE}/requisitions/from-reorder`, undefined, { query: { storeId } }),
  approveRequisition: (id: string) => api.post<void>(`${BASE}/requisitions/${id}/approve`),
  rejectRequisition: (id: string, reason: string) => api.post<void>(`${BASE}/requisitions/${id}/reject`, { reason }),
  cancelRequisition: (id: string, reason: string) => api.post<void>(`${BASE}/requisitions/${id}/cancel`, { reason }),
  createOrder: (body: SavePurchaseOrderRequest) => api.post<DocumentCreated>(`${BASE}/orders`, body),
  updateOrder: (id: string, body: SavePurchaseOrderRequest) => api.put<void>(`${BASE}/orders/${id}`, body),
  submitOrder: (id: string) => api.post<void>(`${BASE}/orders/${id}/submit`),
  approveOrder: (id: string) => api.post<void>(`${BASE}/orders/${id}/approve`),
  returnOrder: (id: string, reason: string) => api.post<void>(`${BASE}/orders/${id}/return`, { reason }),
  sendOrder: (id: string) => api.post<void>(`${BASE}/orders/${id}/send`),
  closeOrder: (id: string, reason: string) => api.post<void>(`${BASE}/orders/${id}/close`, { reason }),
  cancelOrder: (id: string, reason: string) => api.post<void>(`${BASE}/orders/${id}/cancel`, { reason }),
  createGrn: (body: CreateGoodsReceiptRequest) => api.post<GoodsReceiptCreated>(`${BASE}/grns`, body),
  /** Asks for someone other than whoever entered it to check the receipt and post it into stock (an approval). */
  askGrnApproval: (id: string) => api.post<unknown>(`${BASE}/grns/${id}/approval`),
  /**
   * Asks someone who approves purchases, and neither asked nor raised the order, to accept the quantities and rates of a receipt
   * that costs more than its purchase order (`purchase.grn_rate_variance`). The receipt is entered once they have.
   */
  askRateVarianceApproval: (body: CreateGoodsReceiptRequest) =>
    api.post<ApprovalRequestDto>(`${BASE}/grns/rate-variance-approval`, body),
  cancelGrn: (id: string, reason: string) => api.post<void>(`${BASE}/grns/${id}/cancel`, { reason }),
};
