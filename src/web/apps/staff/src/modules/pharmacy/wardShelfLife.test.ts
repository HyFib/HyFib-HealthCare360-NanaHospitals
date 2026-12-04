import { describe, expect, it } from 'vitest';
import {
  indentLineShelfLifeDays,
  planBatchIssue,
  planWardIssue,
  wardShelfLifeDays,
  wardUsableQuantity,
} from './dispense';

// Issues to the ward (review finding PH-3): a batch lasts what the issue supplies, as the server asks
// (InpatientPharmacyService.WardShelfLifeDays). An indent, daily or STAT, lasts to the end of tomorrow; against the
// in-patient prescription, the days its quantity covers of the course, up to a week. When nothing in the store lasts that
// long, what is in date today makes up the rest, after what lasts, and goes out only with the pharmacist's reason.

const batch = (batchId: string, daysToExpiry: number, available = 10) => ({
  batchId,
  batchNumber: batchId,
  expiryDate: null,
  daysToExpiry,
  isExpired: false,
  isBlocked: false,
  blockReason: null,
  available,
  mrp: 20,
});

describe('how long a batch issued to the ward must last', () => {
  it('lasts the days the issue covers of the course, up to a week, and at least to the end of tomorrow', () => {
    expect(wardShelfLifeDays(3, 9, 9)).toBe(3);
    expect(wardShelfLifeDays(14, 28, 28)).toBe(7);
    expect(wardShelfLifeDays(7, 21, 3)).toBe(1);
    expect(wardShelfLifeDays(7, 21, 10)).toBe(4);
    expect(wardShelfLifeDays(5, 10, 40)).toBe(5);
    expect(wardShelfLifeDays(7, 0.3, 0.1)).toBe(3);
    expect(wardShelfLifeDays(0, 10, 10)).toBe(1);
    expect(wardShelfLifeDays(null, null, 4)).toBe(1);
  });

  it('reads an indent line as the server sends it, and a line without it as the doses due now', () => {
    expect(indentLineShelfLifeDays({ minimumShelfLifeDays: 1 })).toBe(1);
    expect(indentLineShelfLifeDays({})).toBe(1);
  });

  it('passes over a batch that expires before the doses are given, as the server does', () => {
    const plan = planBatchIssue({ quantity: 2, remaining: 2, batchId: null, minimumShelfLifeDays: 1 }, [
      batch('ENDS-TODAY', 0),
      batch('LASTS', 30),
    ]);

    expect(plan.problems).toEqual([]);
    expect(plan.allocation.allocations.map((a) => a.batchId)).toEqual(['LASTS']);
  });
});

describe('an issue to the ward when nothing lasts that long', () => {
  it('takes a STAT dose from a batch in date today, listed short-dated, instead of refusing it', () => {
    const plan = planWardIssue({ quantity: 2, remaining: 2, batchId: null, minimumShelfLifeDays: 1 }, [
      batch('ENDS-TODAY', 0),
    ]);

    expect(plan.problems).toEqual([]);
    expect(plan.allocation.allocations.map((a) => [a.batchId, a.quantity])).toEqual([['ENDS-TODAY', 2]]);
    expect(plan.shortDated).toEqual([{ batchNumber: 'ENDS-TODAY', expiryDate: null, quantity: 2 }]);
  });

  it('takes what lasts first and makes up the rest from what is in date today', () => {
    const plan = planWardIssue({ quantity: 10, remaining: 10, batchId: null, minimumShelfLifeDays: 4 }, [
      batch('TWO-DAYS', 2, 8),
      batch('MONTH', 30, 4),
    ]);

    expect(plan.allocation.allocations.map((a) => [a.batchId, a.quantity])).toEqual([
      ['MONTH', 4],
      ['TWO-DAYS', 6],
    ]);
    expect(plan.shortDated.map((s) => s.batchNumber)).toEqual(['TWO-DAYS']);
  });

  it('keeps refusing a short-dated batch named while what lasts covers the quantity, and a plain shortage', () => {
    const named = planWardIssue({ quantity: 2, remaining: 2, batchId: 'ENDS-TODAY', minimumShelfLifeDays: 1 }, [
      batch('ENDS-TODAY', 0),
      batch('LASTS', 30),
    ]);
    expect(named.problems).not.toEqual([]);
    expect(named.shortDated).toEqual([]);

    const short = planWardIssue({ quantity: 20, remaining: 20, batchId: null, minimumShelfLifeDays: 1 }, [
      batch('ENDS-TODAY', 0),
    ]);
    expect(short.problems).not.toEqual([]);
    expect(short.shortDated).toEqual([]);
  });

  it('suggests what is in date today when what lasts does not cover the quantity', () => {
    expect(wardUsableQuantity([batch('ENDS-TODAY', 0, 50)], 1, 9)).toBe(50);
    expect(wardUsableQuantity([batch('ENDS-TODAY', 0, 50), batch('LASTS', 30, 20)], 1, 9)).toBe(20);
  });

  it('needs nothing extra when everything lasts', () => {
    const plan = planWardIssue({ quantity: 2, remaining: 2, batchId: null, minimumShelfLifeDays: 1 }, [
      batch('LASTS', 30),
    ]);
    expect(plan.shortDated).toEqual([]);
  });
});
