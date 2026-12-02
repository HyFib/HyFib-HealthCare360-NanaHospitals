import { describe, expect, it } from 'vitest';
import { indentLineShelfLifeDays, planBatchIssue, wardShelfLifeDays } from './dispense';

// Issues to the ward (review finding PH-3): a batch issued lasts the doses it goes for, as the server asks
// (InpatientPharmacyService.WardShelfLifeDays), so the issue screens suggest only what the server takes.

describe('how long a batch issued to the ward must last', () => {
  it('lasts the course up to a week, and at least to the end of tomorrow', () => {
    expect(wardShelfLifeDays(3)).toBe(3);
    expect(wardShelfLifeDays(14)).toBe(7);
    expect(wardShelfLifeDays(0)).toBe(1);
    expect(wardShelfLifeDays(null)).toBe(1);
    expect(wardShelfLifeDays(undefined)).toBe(1);
  });

  it('reads an indent line as the server worked it out, and a line without it as one with no course', () => {
    expect(indentLineShelfLifeDays({ minimumShelfLifeDays: 5 })).toBe(5);
    expect(indentLineShelfLifeDays({})).toBe(1);
  });

  it('passes over a batch that expires before the doses are given, as the server does', () => {
    const batch = (batchId: string, daysToExpiry: number) => ({
      batchId,
      batchNumber: batchId,
      expiryDate: null,
      daysToExpiry,
      isExpired: false,
      isBlocked: false,
      blockReason: null,
      available: 10,
      mrp: 20,
    });
    const batches = [batch('ENDS-TODAY', 0), batch('LASTS', 30)];

    const plan = planBatchIssue(
      { quantity: 2, remaining: 2, batchId: null, minimumShelfLifeDays: wardShelfLifeDays(null) },
      batches,
    );

    expect(plan.problems).toEqual([]);
    expect(plan.allocation.allocations.map((a) => a.batchId)).toEqual(['LASTS']);
  });
});
