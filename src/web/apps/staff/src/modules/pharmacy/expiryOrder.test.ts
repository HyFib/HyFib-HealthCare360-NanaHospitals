import { describe, expect, it } from 'vitest';
import {
  expiryOrderFromProblem,
  expiryOrderKey,
  expiryOrderText,
  laterBatchReasonFor,
  laterBatchReasonProblem,
  refusalsInPlay,
  rememberRefusals,
  type ExpiryOrderRefusal,
} from './expiryOrder';

const later: ExpiryOrderRefusal = {
  itemId: 'item-1',
  itemName: 'Paracetamol 500 mg Tablet',
  batchId: 'batch-later',
  batchNumber: 'B34',
  expiryDate: '2028-12-31',
  earlierBatchId: 'batch-earlier',
  earlierBatchNumber: 'A12',
  earlierExpiryDate: '2027-06-30',
  earlierAvailable: 5,
};

describe('the expiry order the server keeps', () => {
  it('reads the batches an issue was refused for, and nothing from another refusal', () => {
    expect(expiryOrderFromProblem('stock.expiry_order', [later, { unrelated: true }])).toEqual([later]);
    expect(
      expiryOrderFromProblem('stock.expiry_order', [{ ...later, expiryDate: null, earlierAvailable: '5' }]),
    ).toEqual([{ ...later, expiryDate: null, earlierAvailable: 0 }]);
    expect(expiryOrderFromProblem('stock.expiry_order', undefined)).toEqual([]);
    expect(expiryOrderFromProblem('stock.batch_short_expiry', [later])).toBeNull();
    expect(expiryOrderFromProblem(undefined, [later])).toBeNull();
  });

  it('keeps a refusal while a line still names the batch, once however many lines name it', () => {
    const known = rememberRefusals({}, [later]);
    const named = { itemId: 'item-1', batchId: 'batch-later' };
    expect(refusalsInPlay(known, [named, named])).toEqual([later]);
    // Picked in expiry order: the lines name the earlier batch, and the refusal no longer stands.
    expect(refusalsInPlay(known, [{ itemId: 'item-1', batchId: 'batch-earlier' }])).toEqual([]);
    // The same batch number of another item is another batch.
    expect(refusalsInPlay(known, [{ itemId: 'item-2', batchId: 'batch-later' }])).toEqual([]);
  });

  it('replaces what it knew of a batch with the latest refusal of it', () => {
    const fewer = { ...later, earlierAvailable: 2 };
    const known = rememberRefusals(rememberRefusals({}, [later]), [fewer]);
    expect(known[expiryOrderKey('item-1', 'batch-later')]).toEqual(fewer);
  });

  it('asks for a reason of at least ten characters for a refused batch, and sends it only for that batch', () => {
    expect(laterBatchReasonProblem(later, '')).toBe(
      'Paracetamol 500 mg Tablet: give the reason for batch B34 (at least 10 characters), or pick in expiry order.',
    );
    expect(laterBatchReasonProblem(later, '  box open ')).not.toBeNull();
    expect(laterBatchReasonProblem(later, 'The strip in the patient’s hand')).toBeNull();

    const known = rememberRefusals({}, [later]);
    const reasons = { [expiryOrderKey('item-1', 'batch-later')]: '  The strip in the patient’s hand ' };
    expect(laterBatchReasonFor(known, reasons, 'item-1', 'batch-later')).toBe('The strip in the patient’s hand');
    expect(laterBatchReasonFor(known, reasons, 'item-1', 'batch-earlier')).toBeNull();
    expect(laterBatchReasonFor(known, reasons, 'item-1', null)).toBeNull();
    expect(laterBatchReasonFor({}, reasons, 'item-1', 'batch-later')).toBeNull();
  });

  it('says which batch expires first and what it has left', () => {
    expect(expiryOrderText(later)).toBe(
      'Batch A12 (expires 30 Jun 2027) has 5 left and expires before batch B34 (expires 31 Dec 2028).',
    );
    expect(expiryOrderText({ ...later, expiryDate: null })).toBe(
      'Batch A12 (expires 30 Jun 2027) has 5 left and expires before batch B34 (no expiry date).',
    );
  });
});
