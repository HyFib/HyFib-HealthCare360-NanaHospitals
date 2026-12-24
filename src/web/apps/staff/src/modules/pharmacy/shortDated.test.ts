import { describe, expect, it } from 'vitest';
import type { FefoBatch } from '@/modules/inventory/fefo';
import {
  counterExpiryText,
  counterUsableQuantity,
  courseDaysOf,
  daysSincePaper,
  planCounterIssue,
  shortDatedProblem,
  shortDatedRequest,
  type CounterIssueInput,
} from './shortDated';

// The counter does not sell a batch that expires within 90 days, but with a reason when the store has nothing longer-dated
// and the batch lasts the course. The server's ShortDatedSales decides; the screens plan as it does.

const batch = (batchId: string, daysToExpiry: number | null, available = 10): FefoBatch => ({
  batchId,
  batchNumber: batchId.toUpperCase(),
  expiryDate: daysToExpiry === null ? null : new Date(Date.UTC(2026, 11, 24 + daysToExpiry)).toISOString().slice(0, 10),
  available,
  isExpired: daysToExpiry !== null && daysToExpiry < 0,
  isBlocked: false,
  daysToExpiry,
});

const plan = (batches: FefoBatch[], input: Partial<CounterIssueInput> = {}) =>
  planCounterIssue({ quantity: 1, remaining: null, batchId: null, courseDays: null, paper: null, ...input }, batches);
const taken = (p: ReturnType<typeof plan>) => p.allocation.allocations.map((a) => [a.batchId, a.quantity]);

const REASON = 'Nothing longer-dated until the next delivery';

describe('a counter sale with longer-dated stock', () => {
  it('passes over a batch that expires within 90 days, day 90 included, and asks for nothing', () => {
    const p = plan([batch('day90', 90), batch('day91', 91)], { quantity: 5 });
    expect(taken(p)).toEqual([['day91', 5]]);
    expect(p.problems).toEqual([]);
    expect(p.shortDated).toEqual([]);
    expect(counterExpiryText(p, batch('day90', 90))).toMatch(/^Expires within 90 days/);
  });

  it('refuses the short-dated batch picked, and more than the longer-dated stock', () => {
    const stock = [batch('short', 40), batch('long', 200, 4)];
    expect(plan(stock, { batchId: 'short', courseDays: 5 }).problems[0]).toMatch(
      /^Batch SHORT expires on .*, within 90 days\. Pick a longer-dated batch/,
    );
    const more = plan(stock, { quantity: 6, courseDays: 5 });
    expect(more.problems[0]).toMatch(/^Only 4 in stock expires after 90 days/);
    expect(more.shortDated).toEqual([]);
    expect(counterUsableQuantity(stock, 5)).toBe(4);
  });

  it('takes stock without an expiry date, and says a plain shortage plainly', () => {
    expect(taken(plan([batch('short', 40), batch('none', null)]))).toEqual([['none', 1]]);
    expect(plan([batch('long', 200, 4)], { quantity: 6 }).problems).toEqual([
      'Only 4 in stock. Lower the quantity to supply part now.',
    ]);
    expect(plan([]).problems).toEqual(['Out of stock.']);
  });
});

describe('a counter sale with only short-dated stock', () => {
  const stock = [batch('day20', 20), batch('day60', 60)];

  it('lists the batches that need the reason, and takes the first that lasts the course', () => {
    expect(plan(stock).shortDated.map((b) => b.batchId)).toEqual(['day20', 'day60']);
    expect(taken(plan(stock, { courseDays: 20 }))).toEqual([['day20', 1]]);
    expect(taken(plan(stock, { courseDays: 21 }))).toEqual([['day60', 1]]);
    expect(counterUsableQuantity(stock, 21)).toBe(10);
  });

  it('refuses what does not last the course, still asking for the reason and the days', () => {
    const p = plan(stock, { courseDays: 61 });
    expect(p.problems).toEqual(['Out of stock (no batch lasts the 61-day course).']);
    expect(p.shortDated).toHaveLength(2);
    expect(plan(stock, { batchId: 'day20', courseDays: 45 }).problems[0]).toMatch(/before the 45-day course ends/);
  });

  it('is ready only with a reason of 10 characters, and the days where they are not known', () => {
    expect(shortDatedProblem('Cetirizine', undefined, false)).toMatch(/give the reason/);
    expect(shortDatedProblem('Cetirizine', { reason: 'Too short', days: '' }, false)).toMatch(/give the reason/);
    expect(shortDatedProblem('Cetirizine', { reason: REASON, days: '' }, true)).toMatch(/how many days/);
    expect(shortDatedProblem('Cetirizine', { reason: REASON, days: '5' }, true)).toBeNull();
    expect([' 5 ', '0', '2.5', '366', ''].map((days) => courseDaysOf({ reason: '', days }))).toEqual([
      5,
      null,
      null,
      null,
      null,
    ]);
  });

  it('sends the reason and the days only with a line sold short-dated', () => {
    const entry = { reason: ` ${REASON} `, days: '5' };
    expect(shortDatedRequest(plan(stock), entry)).toEqual({ shortExpiryReason: REASON, courseDays: 5 });
    expect(shortDatedRequest(plan(stock), { reason: REASON, days: '' })).toEqual({ shortExpiryReason: REASON });
    expect(shortDatedRequest(plan([batch('long', 200)]), entry)).toEqual({});
    expect(shortDatedRequest(null, entry)).toEqual({});
  });
});

describe('a sale entered from paper', () => {
  const paper = { daysAgo: 0, shelfLifeDays: 0 };

  it('takes the batch on the paper whatever else is in stock, with the reason', () => {
    const p = plan([batch('short', 40), batch('long', 200)], { batchId: 'short', paper });
    expect(taken(p)).toEqual([['short', 1]]);
    expect(p.problems).toEqual([]);
    expect(p.shortDated.map((b) => b.batchId)).toEqual(['short']);
  });

  it('offers every batch in date, and suggests the longer-dated', () => {
    const p = plan([batch('short', 40), batch('long', 200)], { paper });
    expect(taken(p)).toEqual([['long', 1]]);
    expect(p.shortDated).toEqual([]);
    expect(p.minimumShelfLifeDays).toBe(0);
  });

  it('counts the 90 days from the day on the paper', () => {
    const was = (daysAgo: number) => plan([batch('b', 88)], { batchId: 'b', paper: { ...paper, daysAgo } }).shortDated;
    expect(was(3)).toEqual([]);
    expect(was(2)).toHaveLength(1);
    expect(daysSincePaper('2026-12-20T20:00:00Z', '2026-12-24')).toBe(3); // 21 December in India
    expect(daysSincePaper(undefined, '2026-12-24')).toBe(0);
  });
});
