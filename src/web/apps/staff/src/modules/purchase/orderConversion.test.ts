import { describe, expect, it } from 'vitest';
import type { PurchaseOrderLineDto } from './api';
import {
  addedToOrder,
  anotherBatch,
  batchesPerOrderLine,
  enteredPerOrderLine,
  orderLinesNotOnEntry,
  overOrderLine,
} from './orderConversion';

const row = (key: string, poLineId: string | null, pending: number | null, quantity: string) => ({
  key,
  poLineId,
  pending,
  quantity,
  batchNumber: 'B1',
  manufactureDate: '2026-10-01',
  expiryDate: '2028-09-30',
  mrp: '30',
  freeQuantity: '1',
  acceptShortExpiry: true,
  rate: '20',
});

describe('converting a purchase order into a purchase entry', () => {
  it('adds up the batches of one order line and flags them together when they take more than is pending', () => {
    const rows = [
      row('a', 'L1', 10, '6'),
      row('b', 'L1', 10, '4.5'),
      row('c', 'L2', 5, '5'),
      row('d', null, null, '3'),
    ];
    const entered = enteredPerOrderLine(rows);
    expect(entered.get('L1')).toBe(10.5);
    expect(entered.get('L2')).toBe(5);
    const batches = batchesPerOrderLine(rows);
    expect(overOrderLine(rows[0]!, entered, batches.get('L1')!)).toBe(
      'Only 10 is pending on the order; its 2 batches add up to 10.5.',
    );
    expect(overOrderLine(rows[2]!, entered, 1)).toBeNull();
    expect(overOrderLine(rows[3]!, entered, 1)).toBeNull();
  });

  it('flags a single row over the pending quantity without speaking of batches', () => {
    const rows = [row('a', 'L1', 10, '12')];
    expect(overOrderLine(rows[0]!, enteredPerOrderLine(rows), 1)).toBe('Only 10 is pending on the order.');
  });

  it('opens another batch with the balance still pending and its batch, dates, MRP and free goods empty', () => {
    const rows = [row('a', 'L1', 10, '6')];
    const next = anotherBatch(rows[0]!, rows, 'a~1');
    expect(next).toEqual({
      ...rows[0],
      key: 'a~1',
      quantity: '4',
      batchNumber: '',
      manufactureDate: '',
      expiryDate: '',
      mrp: '',
      freeQuantity: '',
      acceptShortExpiry: false,
    });
    // The rate stays the order's.
    expect(next.rate).toBe('20');
    // With nothing left, the quantity is left to enter.
    expect(anotherBatch(rows[0]!, [row('a', 'L1', 10, '10')], 'a~2').quantity).toBe('');
  });

  it("lists the order's pending lines that the entry has no row for, to add back", () => {
    const line = (id: string, pendingQuantity: number) => ({ id, pendingQuantity }) as PurchaseOrderLineDto;
    const lines = [line('L1', 10), line('L2', 5), line('L3', 0)];
    expect(orderLinesNotOnEntry(lines, [row('a', 'L1', 10, '6')]).map((l) => l.id)).toEqual(['L2']);
  });

  it('adds an item the order does not have on its own, and one it has against its order line', () => {
    const line = (id: string, itemId: string, pendingQuantity: number) =>
      ({ id, itemId, pendingQuantity }) as PurchaseOrderLineDto;
    const lines = [line('L1', 'para', 10), line('L2', 'panto', 5), line('L3', 'trama', 0)];
    const rows = [row('a', 'L1', 10, '6'), row('b', null, null, '3')];

    expect(addedToOrder('domperidone', lines, rows)).toEqual({ kind: 'notOnOrder' });
    expect(addedToOrder('panto', lines, rows)).toEqual({ kind: 'orderLine', line: lines[1] });
    expect(addedToOrder('para', lines, rows)).toEqual({ kind: 'anotherBatch', rowKey: 'a' });
    // Nothing of it is left to come: the server would refuse it against the order, and beside it.
    expect(addedToOrder('trama', lines, rows)).toEqual({ kind: 'received' });
  });
});
