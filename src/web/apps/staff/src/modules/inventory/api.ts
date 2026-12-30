import type { DownloadedFile, PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type {
  AbcClass,
  AbcVedCategory,
  AdjustmentReason,
  AdjustmentStatus,
  DrugSchedule,
  FsnClass,
  IndentPriority,
  IndentStatus,
  ItemType,
  StockCountStatus,
  StockMovementType,
  StoreType,
  TelemedicineList,
  TransferStatus,
  VedClass,
} from './labels';

// ---------------------------------------------------------------------------------------------- shared

/** `{ id, number }` returned when a stock document is created. */
export interface DocumentCreated {
  id: string;
  number: string;
}

export interface ReasonRequest {
  reason: string;
}

// ---------------------------------------------------------------------------------------------- catalogue

export interface ItemCategoryDto {
  id: string;
  code: string;
  name: string;
  defaultType: ItemType;
  description: string | null;
  isActive: boolean;
  version: number;
}

export interface SaveItemCategoryRequest {
  code: string;
  name: string;
  defaultType: ItemType;
  description: string | null;
  isActive: boolean;
  version: number | null;
}

export interface ItemListItem {
  id: string;
  code: string;
  name: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  type: ItemType;
  categoryName: string | null;
  schedule: DrugSchedule;
  isControlled: boolean;
  isColdChain: boolean;
  baseUnit: string;
  purchaseUnit: string;
  gstRate: number;
  reorderLevel: number;
  isActive: boolean;
  isHighAlert: boolean;
  /** The Telemedicine Practice Guidelines' list; null when the committee has put the medicine on none yet. */
  telemedicineList: TelemedicineList | null;
}

/**
 * A drug's classification: its schedule, whether it is controlled (NDPS), whether it is a high-alert medicine, and its
 * Telemedicine Practice Guidelines list.
 */
export interface DrugSafetyClass {
  schedule: DrugSchedule;
  isControlled: boolean;
  isHighAlert: boolean;
  telemedicineList: TelemedicineList | null;
}

/** A drug made less strictly handled, waiting for a second person (a pharmacist) to approve it. */
export interface PendingDrugClass {
  approvalId: string;
  asked: DrugSafetyClass;
  requestedBy: string;
  requestedAt: string;
}

/** A ceiling price raised or removed, or a GST rate changed, waiting for someone who approves prices. */
export interface PendingItemPricing {
  approvalId: string;
  asked: { ceilingPrice: number | null; ceilingNotification: string | null; gstRate: number };
  requestedBy: string;
  requestedAt: string;
}

export interface ItemDetail {
  id: string;
  code: string;
  name: string;
  genericName: string | null;
  brandName: string | null;
  type: ItemType;
  categoryId: string | null;
  strength: string | null;
  dosageForm: string | null;
  packSize: string | null;
  baseUnit: string;
  purchaseUnit: string;
  purchaseUnitFactor: number;
  hsnCode: string | null;
  /** The GST unit quantity code set on the item; null when the issue unit decides it. */
  uqc?: string | null;
  /** The code the tax reports use for the item. */
  effectiveUqc?: string;
  gstRate: number;
  schedule: DrugSchedule;
  isControlled: boolean;
  isColdChain: boolean;
  vedClass: VedClass;
  reorderLevel: number;
  reorderQuantity: number;
  minimumStock: number;
  maximumStock: number;
  /** The manufacturer, or for an imported device the importer: a device's bill names it (NPPA). */
  manufacturer: string | null;
  barcode: string | null;
  isActive: boolean;
  requiresPrescription: boolean;
  requiresRegister: boolean;
  version: number;
  /** For an implant or another device, what it is as its bill says (for a stent, BMS or DES first; material, size). */
  specification: string | null;
  /**
   * The NPPA ceiling price of a base unit with GST: for a scheduled medicine (DPCO 2013) no pack is received or sold above
   * it; a price-controlled implant (coronary stent, knee implant) is charged no more than it.
   */
  ceilingPrice: number | null;
  /** The NPPA notification that fixed the ceiling (S.O. number and date). */
  ceilingNotification: string | null;
  /** A higher or no ceiling, or another GST rate, waiting for someone who approves prices; the item keeps its own till then. */
  pendingPricing: PendingItemPricing | null;
  /** A high-alert medicine (insulin, heparin, concentrated potassium chloride…): its doses on the ward are witnessed. */
  isHighAlert: boolean;
  /** A less strict classification asked for and waiting for a pharmacist's approval; the item keeps its own till then. */
  pendingClass: PendingDrugClass | null;
  /**
   * The Telemedicine Practice Guidelines 2020 list the pharmacy and therapeutics committee put the medicine on; null when on
   * none yet, which keeps it out of a first teleconsultation.
   */
  telemedicineList: TelemedicineList | null;
}

export type SaveItemRequest = Omit<
  ItemDetail,
  'id' | 'requiresPrescription' | 'requiresRegister' | 'version' | 'pendingClass' | 'pendingPricing'
> & {
  version: number | null;
  /** Why a drug is to be handled less strictly; the pharmacist who approves it reads this. */
  classChangeReason?: string | null;
  /** Why a ceiling is raised or removed, or the GST rate changed; whoever approves prices reads this. */
  priceChangeReason?: string | null;
};

/** What saving an item did: its id, and the request a less strict classification waits on. */
export interface ItemSaved {
  id: string;
  approval: ApprovalRequestDto | null;
}

/** Picker row: the item plus its sellable stock in the chosen store. */
export interface ItemLookup {
  id: string;
  code: string;
  name: string;
  genericName: string | null;
  strength: string | null;
  type: ItemType;
  schedule: DrugSchedule;
  isControlled: boolean;
  isColdChain: boolean;
  baseUnit: string;
  purchaseUnit: string;
  purchaseUnitFactor: number;
  gstRate: number;
  available: number | null;
  mrp: number | null;
  nearestExpiry: string | null;
  isHighAlert: boolean;
}

export interface StoreDto {
  id: string;
  code: string;
  name: string;
  type: StoreType;
  departmentId: string | null;
  departmentName: string | null;
  inChargeUserId: string | null;
  inChargeName: string | null;
  location: string | null;
  isActive: boolean;
  version: number;
}

export interface SaveStoreRequest {
  code: string;
  name: string;
  type: StoreType;
  departmentId: string | null;
  inChargeUserId: string | null;
  location: string | null;
  isActive: boolean;
  version: number | null;
}

// ---------------------------------------------------------------------------------------------- stock

export interface StockSummaryRow {
  itemId: string;
  itemCode: string;
  itemName: string;
  type: ItemType;
  baseUnit: string;
  onHand: number;
  reserved: number;
  available: number;
  expiredQuantity: number;
  nearestExpiry: string | null;
  valueAtCost: number;
  reorderLevel: number;
  /** Usable stock plus what is due on the store's open purchase orders is at or under the reorder level. */
  belowReorder: boolean;
  /** On hand in blocked batches (a recall, a quality hold): not available. */
  blockedQuantity: number;
  /** Ordered and not yet received on the store's open purchase orders, in the base unit. */
  onOrder: number;
}

/** One batch of an item in a store (FEFO order from the server). */
export interface BatchStock {
  batchId: string;
  storeId: string;
  itemId: string;
  batchNumber: string;
  expiryDate: string | null;
  mrp: number;
  unitCost: number;
  gstRate: number;
  onHand: number;
  reserved: number;
  available: number;
  isExpired: boolean;
  isBlocked: boolean;
  blockReason: string | null;
  /** Held on a manufacturer's or regulator's recall: released only with a second person's approval. */
  isRecalled?: boolean;
  daysToExpiry: number | null;
  /**
   * Held after a cold-chain temperature excursion (why): decided on the Cold chain screen, never released here. Its own
   * hold, if it has one (`blockReason` names both), stays until it is released too.
   */
  coldChainHold?: string | null;
  /** Who the row's stock was bought from: the same lot from two suppliers is two rows, told apart by it. */
  vendorId?: string | null;
  supplier?: string | null;
}

export interface LedgerRow {
  id: string;
  occurredAt: string;
  movementType: StockMovementType;
  itemId: string;
  itemName: string;
  batchId: string;
  batchNumber: string;
  expiryDate: string | null;
  quantityIn: number;
  quantityOut: number;
  balanceAfter: number;
  batchBalanceAfter: number;
  unitCost: number;
  referenceModule: string;
  referenceId: string | null;
  referenceNumber: string | null;
  remarks: string | null;
  userName: string | null;
  counterpartStoreId: string | null;
}

/** Over every movement the ledger's filters match. Quantities add up only for one item; values, at cost, always do. */
export interface LedgerTotals {
  movements: number;
  items: number;
  quantityIn: number;
  quantityOut: number;
  valueIn: number;
  valueOut: number;
}

export interface ReservationRow {
  id: string;
  itemId: string;
  itemName: string;
  batchId: string;
  batchNumber: string;
  quantity: number;
  outstanding: number;
  referenceModule: string;
  referenceId: string;
  referenceNumber: string | null;
  createdAt: string;
}

// ---------------------------------------------------------------------------------------------- reports

export interface ExpiringBatch {
  batchId: string;
  storeId: string;
  storeName: string;
  itemId: string;
  itemCode: string;
  itemName: string;
  batchNumber: string;
  expiryDate: string;
  daysToExpiry: number;
  quantity: number;
  valueAtCost: number;
  valueAtMrp: number;
}

export interface ExpiryReport {
  asOf: string;
  withinDays: number;
  batchCount: number;
  valueAtCost: number;
  valueAtMrp: number;
  batches: ExpiringBatch[];
}

export interface ReorderRow {
  itemId: string;
  itemCode: string;
  itemName: string;
  type: ItemType;
  vedClass: VedClass;
  baseUnit: string;
  purchaseUnit: string;
  purchaseUnitFactor: number;
  available: number;
  onOrder: number;
  reorderLevel: number;
  reorderQuantity: number;
  maximumStock: number;
  suggestedQuantity: number;
  suggestedPurchaseUnits: number;
  lastUnitCost: number | null;
}

export interface ValuationRow {
  storeId: string;
  storeName: string;
  itemId: string;
  itemCode: string;
  itemName: string;
  type: ItemType;
  quantity: number;
  valueAtCost: number;
  valueAtMrp: number;
}

export interface ValuationReport {
  asOf: string;
  totalAtCost: number;
  totalAtMrp: number;
  byType: { type: ItemType; valueAtCost: number; valueAtMrp: number }[];
  rows: ValuationRow[];
}

export interface AnalysisRow {
  itemId: string;
  itemCode: string;
  itemName: string;
  type: ItemType;
  consumedQuantity: number;
  consumedValue: number;
  issueCount: number;
  sharePercent: number;
  cumulativePercent: number;
  abc: AbcClass;
  ved: VedClass;
  fsn: FsnClass;
  abcVedCategory: AbcVedCategory;
}

export interface ClassSummary {
  class: string;
  items: number;
  value: number;
  valuePercent: number;
}

export interface InventoryAnalysis {
  from: string;
  to: string;
  storeId: string | null;
  totalValue: number;
  abc: ClassSummary[];
  fsn: ClassSummary[];
  abcVed: ClassSummary[];
  items: AnalysisRow[];
}

export interface InventorySummary {
  stockValueAtCost: number;
  stockValueAtMrp: number;
  nearExpiryBatches: number;
  /** At cost. */
  nearExpiryValue: number;
  nearExpiryValueAtMrp: number;
  expiredBatches: number;
  expiredValue: number;
  itemsBelowReorder: number;
  pendingIndents: number;
  pendingAdjustments: number;
  openPurchaseOrders: number;
  transfersInTransit: number;
}

// ---------------------------------------------------------------------------------------------- indents

export interface IndentListItem {
  id: string;
  number: string;
  fromStoreId: string;
  fromStoreName: string;
  toStoreId: string | null;
  toStoreName: string | null;
  departmentId: string | null;
  departmentName: string | null;
  priority: IndentPriority;
  status: IndentStatus;
  requestedAt: string;
  requestedBy: string | null;
  lineCount: number;
}

export interface IndentLineDto {
  id: string;
  itemId: string;
  itemName: string;
  requestedQuantity: number;
  approvedQuantity: number | null;
  issuedQuantity: number;
  pendingQuantity: number;
  reserved: number;
  availableInStore: number;
  remarks: string | null;
}

export interface IndentDetail {
  id: string;
  number: string;
  fromStoreId: string;
  fromStoreName: string;
  toStoreId: string | null;
  toStoreName: string | null;
  departmentId: string | null;
  departmentName: string | null;
  priority: IndentPriority;
  status: IndentStatus;
  requestedAt: string;
  requestedBy: string | null;
  remarks: string | null;
  decidedAt: string | null;
  decisionNote: string | null;
  lines: IndentLineDto[];
  version: number;
}

export interface IndentIssueDto {
  id: string;
  number: string;
  indentId: string;
  issuedAt: string;
  issuedBy: string | null;
  receivedByName: string | null;
  remarks: string | null;
  totalValue: number;
  lines: {
    itemId: string;
    itemName: string;
    batchNumber: string;
    expiryDate: string | null;
    quantity: number;
    unitCost: number;
    value: number;
  }[];
}

export interface CreateIndentRequest {
  fromStoreId: string;
  toStoreId: string | null;
  departmentId: string | null;
  priority: IndentPriority;
  remarks: string | null;
  lines: { itemId: string; quantity: number; remarks: string | null }[];
}

export interface IssueIndentRequest {
  lines: { lineId: string; quantity: number; batchId: string | null }[];
  receivedByName: string | null;
  remarks: string | null;
}

// ---------------------------------------------------------------------------------------------- transfers

/** What moved between two stores and how much. The server sends no amounts with a transfer. */
export interface TransferListItem {
  id: string;
  number: string;
  fromStoreId: string;
  fromStoreName: string;
  toStoreId: string;
  toStoreName: string;
  status: TransferStatus;
  dispatchedAt: string;
  receivedAt: string | null;
  lineCount: number;
}

export interface TransferDetail {
  id: string;
  number: string;
  fromStoreId: string;
  fromStoreName: string;
  toStoreId: string;
  toStoreName: string;
  status: TransferStatus;
  dispatchedAt: string;
  receivedAt: string | null;
  cancelledAt: string | null;
  cancelReason: string | null;
  remarks: string | null;
  lines: {
    id: string;
    itemId: string;
    itemName: string;
    batchNumber: string;
    expiryDate: string | null;
    quantity: number;
    sourceBatchId: string;
    destinationBatchId: string | null;
    /** What the receiving store counted in, when it was short of what was sent. */
    receivedQuantity?: number | null;
  }[];
  version: number;
}

/** Only the lines counted short need be sent; none receives every line as sent. */
export interface ReceiveTransferBody {
  lines: { lineId: string; receivedQuantity: number }[] | null;
  note: string | null;
}

export interface DispatchTransferRequest {
  fromStoreId: string;
  toStoreId: string;
  remarks: string | null;
  lines: { itemId: string; quantity: number; batchId: string | null }[];
}

// ---------------------------------------------------------------------------------------------- adjustments and counts

export interface AdjustmentListItem {
  id: string;
  number: string;
  storeId: string;
  storeName: string;
  reason: AdjustmentReason;
  status: AdjustmentStatus;
  netValue: number;
  requestedAt: string;
  requestedBy: string | null;
  lineCount: number;
}

export interface AdjustmentLineDto {
  id: string;
  itemId: string;
  itemName: string;
  batchId: string;
  batchNumber: string;
  expiryDate: string | null;
  systemQuantity: number;
  quantityChange: number;
  unitCost: number;
  value: number;
}

export interface AdjustmentDetail {
  id: string;
  number: string;
  storeId: string;
  storeName: string;
  reason: AdjustmentReason;
  status: AdjustmentStatus;
  remarks: string | null;
  netValue: number;
  requestedAt: string;
  requestedBy: string | null;
  decidedAt: string | null;
  decidedBy: string | null;
  rejectReason: string | null;
  physicalCountId: string | null;
  lines: AdjustmentLineDto[];
  version: number;
  /** For a count's variances, who entered its counts: makers of the variances, as the requester is, who may not approve them. */
  countedBy?: string[] | null;
}

export interface CreateAdjustmentRequest {
  storeId: string;
  reason: AdjustmentReason;
  remarks: string | null;
  lines: { batchId: string; quantityChange: number }[];
}

export interface CountListItem {
  id: string;
  number: string;
  storeId: string;
  storeName: string;
  status: StockCountStatus;
  startedAt: string;
  submittedAt: string | null;
  lineCount: number;
  countedLines: number;
  adjustmentId: string | null;
}

export interface CountLineDto {
  id: string;
  itemId: string;
  itemName: string;
  batchId: string;
  batchNumber: string;
  expiryDate: string | null;
  systemQuantity: number;
  countedQuantity: number | null;
  varianceQuantity: number | null;
  unitCost: number;
  remarks: string | null;
  /** Who the batch row was bought from: the same lot from two suppliers is two lines, alike but for it. */
  supplier?: string | null;
}

export interface CountDetail {
  id: string;
  number: string;
  storeId: string;
  storeName: string;
  status: StockCountStatus;
  startedAt: string;
  submittedAt: string | null;
  itemTypeFilter: ItemType | null;
  categoryFilterId: string | null;
  remarks: string | null;
  adjustmentId: string | null;
  lines: CountLineDto[];
  version: number;
}

export interface StartCountRequest {
  storeId: string;
  itemType: ItemType | null;
  categoryId: string | null;
  remarks: string | null;
}

// ---------------------------------------------------------------------------------------------- queries

const BASE = '/api/v1/inventory';
export const PAGE_SIZE = 25;

export interface ItemFilters {
  search?: string;
  type?: ItemType;
  categoryId?: string;
  schedule?: DrugSchedule;
  controlledOnly?: boolean;
  includeInactive?: boolean;
  page?: number;
}

export interface LedgerFilters {
  storeId?: string;
  itemId?: string;
  from?: string;
  to?: string;
  movement?: StockMovementType;
  search?: string;
  page?: number;
  desc?: boolean;
}

/** Every movement the filters match, as a CSV file for Excel; a year at most. */
export const exportLedger = (filters: Omit<LedgerFilters, 'page' | 'desc'>): Promise<DownloadedFile> =>
  api.download(`${BASE}/stock/ledger/export`, { query: { ...filters }, timeoutMs: 120_000 });

export const inventoryKeys = {
  all: ['inventory'] as const,
  stores: ['inventory', 'stores'] as const,
  items: ['inventory', 'items'] as const,
  stock: ['inventory', 'stock'] as const,
  batches: ['inventory', 'batches'] as const,
  reports: ['inventory', 'reports'] as const,
  indents: ['inventory', 'indents'] as const,
  transfers: ['inventory', 'transfers'] as const,
  adjustments: ['inventory', 'adjustments'] as const,
  counts: ['inventory', 'counts'] as const,
};

export const inventoryQueries = {
  categories: (activeOnly = false) =>
    queryOptions({
      queryKey: ['inventory', 'items', 'categories', activeOnly],
      queryFn: ({ signal }) => api.get<ItemCategoryDto[]>(`${BASE}/categories`, { query: { activeOnly }, signal }),
      staleTime: 5 * 60_000,
    }),
  items: (filters: ItemFilters) =>
    queryOptions({
      queryKey: ['inventory', 'items', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<ItemListItem>>(`${BASE}/items`, { query: { ...filters, pageSize: PAGE_SIZE }, signal }),
      placeholderData: keepPreviousData,
    }),
  item: (id: string) =>
    queryOptions({
      queryKey: ['inventory', 'items', 'detail', id],
      queryFn: ({ signal }) => api.get<ItemDetail>(`${BASE}/items/${id}`, { signal }),
      staleTime: 10 * 60_000,
    }),
  lookup: (search: string, storeId?: string | null, type?: ItemType, take = 20) =>
    queryOptions({
      queryKey: ['inventory', 'items', 'lookup', search, storeId ?? null, type ?? null, take],
      queryFn: ({ signal }) =>
        api.get<ItemLookup[]>(`${BASE}/items/lookup`, { query: { search, storeId, type, take }, signal }),
      staleTime: 15_000,
    }),
  stores: (type?: StoreType, includeInactive = false) =>
    queryOptions({
      queryKey: ['inventory', 'stores', type ?? 'all', includeInactive],
      queryFn: ({ signal }) => api.get<StoreDto[]>(`${BASE}/stores`, { query: { type, includeInactive }, signal }),
      staleTime: 5 * 60_000,
    }),
  stock: (storeId: string, filters: { search?: string; type?: ItemType; belowReorder?: boolean; page?: number }) =>
    queryOptions({
      queryKey: ['inventory', 'stock', storeId, filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<StockSummaryRow>>(`${BASE}/stock`, {
          query: { storeId, ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  batches: (storeId: string, itemId: string, includeEmpty = false) =>
    queryOptions({
      queryKey: ['inventory', 'batches', storeId, itemId, includeEmpty],
      queryFn: ({ signal }) =>
        api.get<BatchStock[]>(`${BASE}/stock/batches`, { query: { storeId, itemId, includeEmpty }, signal }),
      staleTime: 10_000,
    }),
  reservations: (storeId: string, itemId?: string) =>
    queryOptions({
      queryKey: ['inventory', 'batches', 'reservations', storeId, itemId ?? null],
      queryFn: ({ signal }) =>
        api.get<ReservationRow[]>(`${BASE}/stock/reservations`, { query: { storeId, itemId }, signal }),
    }),
  ledger: (filters: LedgerFilters) =>
    queryOptions({
      queryKey: ['inventory', 'stock', 'ledger', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<LedgerRow>>(`${BASE}/stock/ledger`, { query: { ...filters, pageSize: 50 }, signal }),
      placeholderData: keepPreviousData,
    }),
  ledgerTotals: (filters: Omit<LedgerFilters, 'page' | 'desc'>) =>
    queryOptions({
      queryKey: ['inventory', 'stock', 'ledger', 'totals', filters],
      queryFn: ({ signal }) => api.get<LedgerTotals>(`${BASE}/stock/ledger/totals`, { query: { ...filters }, signal }),
      placeholderData: keepPreviousData,
    }),
  summary: (storeId?: string | null) =>
    queryOptions({
      queryKey: ['inventory', 'reports', 'summary', storeId ?? null],
      queryFn: ({ signal }) => api.get<InventorySummary>(`${BASE}/reports/summary`, { query: { storeId }, signal }),
      refetchInterval: 120_000,
    }),
  nearExpiry: (storeId?: string | null, days = 90) =>
    queryOptions({
      queryKey: ['inventory', 'reports', 'near-expiry', storeId ?? null, days],
      queryFn: ({ signal }) =>
        api.get<ExpiryReport>(`${BASE}/reports/near-expiry`, { query: { storeId, days }, signal }),
    }),
  expired: (storeId?: string | null) =>
    queryOptions({
      queryKey: ['inventory', 'reports', 'expired', storeId ?? null],
      queryFn: ({ signal }) => api.get<ExpiryReport>(`${BASE}/reports/expired`, { query: { storeId }, signal }),
    }),
  reorder: (storeId?: string | null) =>
    queryOptions({
      queryKey: ['inventory', 'reports', 'reorder', storeId ?? null],
      queryFn: ({ signal }) => api.get<ReorderRow[]>(`${BASE}/reports/reorder`, { query: { storeId }, signal }),
    }),
  valuation: (storeId?: string | null) =>
    queryOptions({
      queryKey: ['inventory', 'reports', 'valuation', storeId ?? null],
      queryFn: ({ signal }) => api.get<ValuationReport>(`${BASE}/reports/valuation`, { query: { storeId }, signal }),
    }),
  analysis: (from?: string, to?: string, storeId?: string | null) =>
    queryOptions({
      queryKey: ['inventory', 'reports', 'analysis', from ?? null, to ?? null, storeId ?? null],
      queryFn: ({ signal }) =>
        api.get<InventoryAnalysis>(`${BASE}/reports/analysis`, { query: { from, to, storeId }, signal }),
      staleTime: 5 * 60_000,
    }),
  indents: (filters: {
    status?: IndentStatus;
    fromStoreId?: string;
    toStoreId?: string;
    openOnly?: boolean;
    search?: string;
    page?: number;
  }) =>
    queryOptions({
      queryKey: ['inventory', 'indents', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<IndentListItem>>(`${BASE}/indents`, { query: { ...filters, pageSize: PAGE_SIZE }, signal }),
      placeholderData: keepPreviousData,
      refetchInterval: 60_000,
    }),
  indent: (id: string) =>
    queryOptions({
      queryKey: ['inventory', 'indents', 'detail', id],
      queryFn: ({ signal }) => api.get<IndentDetail>(`${BASE}/indents/${id}`, { signal }),
    }),
  indentIssues: (id: string) =>
    queryOptions({
      queryKey: ['inventory', 'indents', 'issues', id],
      queryFn: ({ signal }) => api.get<IndentIssueDto[]>(`${BASE}/indents/${id}/issues`, { signal }),
    }),
  transfers: (filters: { status?: TransferStatus; storeId?: string; search?: string; page?: number }) =>
    queryOptions({
      queryKey: ['inventory', 'transfers', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<TransferListItem>>(`${BASE}/transfers`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  transfer: (id: string) =>
    queryOptions({
      queryKey: ['inventory', 'transfers', 'detail', id],
      queryFn: ({ signal }) => api.get<TransferDetail>(`${BASE}/transfers/${id}`, { signal }),
    }),
  adjustments: (filters: {
    status?: AdjustmentStatus;
    storeId?: string;
    reason?: AdjustmentReason;
    search?: string;
    page?: number;
  }) =>
    queryOptions({
      queryKey: ['inventory', 'adjustments', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<AdjustmentListItem>>(`${BASE}/adjustments`, {
          query: { ...filters, pageSize: PAGE_SIZE },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  adjustment: (id: string) =>
    queryOptions({
      queryKey: ['inventory', 'adjustments', 'detail', id],
      queryFn: ({ signal }) => api.get<AdjustmentDetail>(`${BASE}/adjustments/${id}`, { signal }),
    }),
  counts: (filters: { storeId?: string; status?: StockCountStatus; page?: number }) =>
    queryOptions({
      queryKey: ['inventory', 'counts', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<CountListItem>>(`${BASE}/counts`, { query: { ...filters, pageSize: PAGE_SIZE }, signal }),
      placeholderData: keepPreviousData,
    }),
  count: (id: string) =>
    queryOptions({
      queryKey: ['inventory', 'counts', 'detail', id],
      queryFn: ({ signal }) => api.get<CountDetail>(`${BASE}/counts/${id}`, { signal }),
    }),
};

/** The signed-in facility (letterhead and GSTIN for invoices, and the GST state for purchase previews). */
export interface FacilityInfo {
  id: string;
  code: string;
  name: string;
  legalName: string | null;
  address: {
    line1?: string | null;
    line2?: string | null;
    city?: string | null;
    district?: string | null;
    state?: string | null;
    pinCode?: string | null;
  };
  phone: string | null;
  email: string | null;
  gstin: string | null;
  registrationNumber: string | null;
}

export function facilityQuery(facilityId: string | null | undefined) {
  return queryOptions({
    queryKey: ['masters', 'facility', facilityId ?? null],
    queryFn: ({ signal }) => api.get<FacilityInfo>(`/api/v1/masters/facilities/${facilityId}`, { signal }),
    enabled: Boolean(facilityId),
    staleTime: 30 * 60_000,
    retry: false,
  });
}

// ---------------------------------------------------------------------------------------------- commands

export const inventoryApi = {
  /** Creates (id null) or updates a category; returns the id. */
  saveCategory: async (id: string | null, body: SaveItemCategoryRequest): Promise<string> =>
    id
      ? (await api.put<void>(`${BASE}/categories/${id}`, body), id)
      : (await api.post<{ id: string }>(`${BASE}/categories`, body)).id,
  /**
   * Creates (id null) or updates an item. On an existing drug, a less strict classification waits for a second person:
   * the rest is saved, and the request it waits on comes back (202).
   */
  saveItem: async (id: string | null, body: SaveItemRequest): Promise<ItemSaved> =>
    id
      ? { id, approval: (await api.put<ApprovalRequestDto | undefined>(`${BASE}/items/${id}`, body)) ?? null }
      : { id: (await api.post<{ id: string }>(`${BASE}/items`, body)).id, approval: null },
  itemByCode: (code: string) => api.get<ItemDetail>(`${BASE}/items/by-code/${encodeURIComponent(code)}`),
  saveStore: async (id: string | null, body: SaveStoreRequest): Promise<string> =>
    id
      ? (await api.put<void>(`${BASE}/stores/${id}`, body), id)
      : (await api.post<{ id: string }>(`${BASE}/stores`, body)).id,
  /** `wholeLot` holds every row of the lot in the store (the same number and expiry), whichever supplier it came from. */
  blockBatch: (batchId: string, reason: string, recall = false, wholeLot = false) =>
    api.post<void>(`${BASE}/stock/batches/${batchId}/block`, { reason, recall, wholeLot }),
  /** A quality hold is released at once (null); a recall waits for a second person, and the request comes back. */
  unblockBatch: async (batchId: string, reason: string | null = null) =>
    (await api.post<ApprovalRequestDto | undefined>(`${BASE}/stock/batches/${batchId}/unblock`, { reason })) ?? null,

  createIndent: (body: CreateIndentRequest) => api.post<DocumentCreated>(`${BASE}/indents`, body),
  approveIndent: (id: string, lines: { lineId: string; approvedQuantity: number }[] | null) =>
    api.post<void>(`${BASE}/indents/${id}/approve`, { lines }),
  issueIndent: (id: string, body: IssueIndentRequest) => api.post<DocumentCreated>(`${BASE}/indents/${id}/issue`, body),
  rejectIndent: (id: string, reason: string) => api.post<void>(`${BASE}/indents/${id}/reject`, { reason }),
  closeIndent: (id: string, reason: string) => api.post<void>(`${BASE}/indents/${id}/close`, { reason }),
  cancelIndent: (id: string, reason: string) => api.post<void>(`${BASE}/indents/${id}/cancel`, { reason }),

  dispatchTransfer: (body: DispatchTransferRequest) => api.post<DocumentCreated>(`${BASE}/transfers`, body),
  /**
   * Received at once when every line is counted in full (null); a line counted short sends the shortfall to a second
   * person, and the request waiting for them comes back.
   */
  receiveTransfer: async (id: string, body: ReceiveTransferBody = { lines: null, note: null }) =>
    (await api.post<ApprovalRequestDto | undefined>(`${BASE}/transfers/${id}/receive`, body)) ?? null,
  cancelTransfer: (id: string, reason: string) => api.post<void>(`${BASE}/transfers/${id}/cancel`, { reason }),

  createAdjustment: (body: CreateAdjustmentRequest) => api.post<DocumentCreated>(`${BASE}/adjustments`, body),
  expiredWriteOff: (storeId: string) =>
    api.post<DocumentCreated>(`${BASE}/adjustments/expired-write-off`, undefined, { query: { storeId } }),
  approveAdjustment: (id: string) => api.post<void>(`${BASE}/adjustments/${id}/approve`),
  rejectAdjustment: (id: string, reason: string) => api.post<void>(`${BASE}/adjustments/${id}/reject`, { reason }),

  startCount: (body: StartCountRequest) => api.post<DocumentCreated>(`${BASE}/counts`, body),
  /** `version`: the count sheet as it was shown; counts saved on it meanwhile are not written over (REL-04). */
  recordCounts: (
    id: string,
    version: number,
    lines: { lineId: string; countedQuantity: number; remarks: string | null }[],
  ) => api.put<void>(`${BASE}/counts/${id}/lines`, { lines, version }),
  /** `version`: the count sheet as it was shown, or as this user's own save left it; refused once it changed since. */
  submitCount: (id: string, version: number) =>
    api.post<{ adjustmentId: string | null }>(`${BASE}/counts/${id}/submit`, { version }),
  cancelCount: (id: string) => api.post<void>(`${BASE}/counts/${id}/cancel`),
};
