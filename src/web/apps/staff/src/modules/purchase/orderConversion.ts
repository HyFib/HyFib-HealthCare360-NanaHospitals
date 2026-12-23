import { dec, toNumber } from '@/modules/inventory/decimal';
import { formatQty, parseNumber } from '@/modules/inventory/format';
import type { PurchaseOrderLineDto } from './api';

/**
 * Converting a purchase order into a purchase entry (a goods receipt against the order). The supplier's invoice can bring
 * one order line in more than one batch, so the entry may hold several rows for one order line; together they may not take
 * more than the line still has pending, which the server checks again.
 */
export interface OrderRow {
  key: string;
  /** The order line the row receives against; null on a receipt with no order. */
  poLineId: string | null;
  /** What the order line had pending when the entry was opened. */
  pending: number | null;
  /** The invoiced (paid) quantity as typed. */
  quantity: string;
}

/** The quantity entered across all of the entry's rows of each order line. */
export function enteredPerOrderLine(rows: readonly OrderRow[]): Map<string, number> {
  const entered = new Map<string, number>();
  for (const row of rows) {
    if (row.poLineId !== null) {
      entered.set(row.poLineId, toNumber(dec(entered.get(row.poLineId) ?? 0) + dec(parseNumber(row.quantity) ?? 0)));
    }
  }
  return entered;
}

/** Why a row takes more than its order line has pending, counting the line's other batches; null when it does not. */
export function overOrderLine(row: OrderRow, entered: ReadonlyMap<string, number>, batches: number): string | null {
  if (row.poLineId === null || row.pending === null) {
    return null;
  }
  const total = entered.get(row.poLineId) ?? 0;
  if (total <= row.pending) {
    return null;
  }
  return batches > 1
    ? `Only ${formatQty(row.pending)} is pending on the order; its ${batches} batches add up to ${formatQty(total)}.`
    : `Only ${formatQty(row.pending)} is pending on the order.`;
}

/** How many of the entry's rows receive against each order line. */
export function batchesPerOrderLine(rows: readonly OrderRow[]): Map<string, number> {
  const count = new Map<string, number>();
  for (const row of rows) {
    if (row.poLineId !== null) {
      count.set(row.poLineId, (count.get(row.poLineId) ?? 0) + 1);
    }
  }
  return count;
}

/**
 * A new row for another batch of the same order line: the item, the order's rate, discount and GST stay, the batch,
 * dates, MRP and free goods are left to enter, and the quantity is what the line still has pending after its other rows.
 */
export function anotherBatch<T extends OrderRow & BatchFields>(row: T, rows: readonly OrderRow[], key: string): T {
  const entered = enteredPerOrderLine(rows).get(row.poLineId ?? '') ?? 0;
  const left = row.pending === null ? 0 : Math.max(toNumber(dec(row.pending) - dec(entered)), 0);
  return {
    ...row,
    key,
    batchNumber: '',
    manufactureDate: '',
    expiryDate: '',
    mrp: '',
    freeQuantity: '',
    quantity: left > 0 ? String(left) : '',
    acceptShortExpiry: false,
  };
}

/**
 * What adding an item to an entry against an order does. The supplier's bill is entered once, with every item on it: an
 * item the order does not have goes in as a row of its own; one it has goes in against its order line (as another batch
 * when the line is already on the entry), so its quantity and rate are checked; one already received in full is refused.
 */
export type AddedItem =
  | { kind: 'notOnOrder' }
  | { kind: 'orderLine'; line: PurchaseOrderLineDto }
  | { kind: 'anotherBatch'; rowKey: string }
  | { kind: 'received' };

export function addedToOrder(
  itemId: string,
  lines: readonly PurchaseOrderLineDto[],
  rows: readonly OrderRow[],
): AddedItem {
  const ordered = lines.filter((l) => l.itemId === itemId);
  if (ordered.length === 0) {
    return { kind: 'notOnOrder' };
  }
  const missing = orderLinesNotOnEntry(ordered, rows)[0];
  if (missing) {
    return { kind: 'orderLine', line: missing };
  }
  const row = rows.find((r) => r.poLineId !== null && ordered.some((l) => l.id === r.poLineId));
  return row ? { kind: 'anotherBatch', rowKey: row.key } : { kind: 'received' };
}

interface BatchFields {
  batchNumber: string;
  manufactureDate: string;
  expiryDate: string;
  mrp: string;
  freeQuantity: string;
  acceptShortExpiry: boolean;
}

/** The order's lines still pending that the entry has no row for (removed by mistake), to add back. */
export function orderLinesNotOnEntry(
  lines: readonly PurchaseOrderLineDto[],
  rows: readonly OrderRow[],
): PurchaseOrderLineDto[] {
  const onEntry = new Set(rows.map((r) => r.poLineId).filter((id): id is string => id !== null));
  return lines.filter((l) => l.pendingQuantity > 0 && !onEntry.has(l.id));
}
