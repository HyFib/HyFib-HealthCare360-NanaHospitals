import { formatDateOnly } from '@hc360/core';
import { dec } from '@/modules/inventory/decimal';
import { batchProblem, NEAR_EXPIRY_DAYS, usableQuantity, type FefoBatch } from '@/modules/inventory/fefo';
import { daysBetween, formatQty, istDateOf } from '@/modules/inventory/format';
import { planBatchIssue, type BatchIssueInput, type BatchIssuePlan } from './dispense';

/**
 * Short-dated stock at the counter (PH-01, PH-02; pure, unit-tested; the server's ShortDatedSales decides). A batch that
 * expires within 90 days is never sold, on a prescription or to a walk-in customer, also when the store has nothing
 * longer-dated of the medicine. A sale entered from paper has already been handed over, so it needs only the reason, which
 * the server audits. Issues to the wards and to camps keep rules of their own.
 */

/** The refusal of short-dated stock at the counter. */
export const SHORT_DATED = 'pharmacy.short_dated';

/** The days a batch has left, at least, not to be short-dated: day 90 itself still is. */
export const LONGER_DATED_DAYS = NEAR_EXPIRY_DAYS + 1;

/** The shortest reason the server takes (as for the other reasons a pharmacist gives). */
export const MIN_SHORT_DATED_REASON = 10;

export interface CounterIssueInput extends Omit<BatchIssueInput, 'minimumShelfLifeDays'> {
  /** A sale entered from a paper one: the days gone since, and the shelf life it is held to. Null for a sale made now. */
  paper: { daysAgo: number; shelfLifeDays: number } | null;
}

export interface CounterIssuePlan extends BatchIssuePlan {
  /** The short-dated batches a sale entered from paper took, which need the reason; empty for a sale made now. */
  shortDated: FefoBatch[];
  /** The days a batch must last to be offered in the line's batch list. */
  minimumShelfLifeDays: number;
}

/** The days since the day on the paper (India time), 0 for one of today or not filled in yet. */
export function daysSincePaper(at: string | undefined, today: string): number {
  return at ? Math.max(daysBetween(istDateOf(at), today), 0) : 0;
}

/** Why a batch can't be picked, where the reason is its expiry; the picker's own words do for anything else. */
export function counterExpiryText(plan: CounterIssuePlan, batch: FefoBatch): string {
  return plan.minimumShelfLifeDays === LONGER_DATED_DAYS
    ? `Expires within ${NEAR_EXPIRY_DAYS} days: not sold at the counter`
    : `Expires in ${batch.daysToExpiry} days, before the ${plan.minimumShelfLifeDays}-day course ends`;
}

/** What the counter can sell of an item now: the longer-dated stock. */
export function counterUsableQuantity(batches: readonly FefoBatch[]): number {
  return usableQuantity(batches, LONGER_DATED_DAYS);
}

/** Picks the batches for one line sold at the counter, as the server does, and lists what blocks it. */
export function planCounterIssue(
  input: CounterIssueInput,
  batches: readonly FefoBatch[] | undefined,
  unit?: string | null,
): CounterIssuePlan {
  const { paper, ...line } = input;
  const plan = (minimumShelfLifeDays: number, shortDated: FefoBatch[] = []): CounterIssuePlan => ({
    ...planBatchIssue({ ...line, minimumShelfLifeDays }, batches, unit),
    shortDated,
    minimumShelfLifeDays,
  });
  if (!batches || !(input.quantity > 0)) {
    return plan(0);
  }

  if (paper) {
    // The medicine has been handed over: a batch short-dated on the day of the paper needs the reason, and no more.
    const longerDated = Math.max(LONGER_DATED_DAYS - paper.daysAgo, 0);
    if (!input.batchId && dec(usableQuantity(batches, longerDated)) >= dec(input.quantity)) {
      // Any batch in date may still be picked: the one written on the paper.
      return { ...plan(Math.max(longerDated, paper.shelfLifeDays)), minimumShelfLifeDays: paper.shelfLifeDays };
    }
    const asWritten = plan(paper.shelfLifeDays);
    const taken = new Set(asWritten.allocation.allocations.map((a) => a.batchId));
    return {
      ...asWritten,
      shortDated: batches.filter((b) => taken.has(b.batchId) && batchProblem(b, longerDated) === 'short-expiry'),
    };
  }

  const longer = counterUsableQuantity(batches);
  const shortDated = batches.filter((b) => batchProblem(b, LONGER_DATED_DAYS) === 'short-expiry');
  if (shortDated.length === 0) {
    // Nothing is short-dated, so a shortage is only that: planned without the shelf life, it says so in plain words.
    return { ...plan(0), minimumShelfLifeDays: LONGER_DATED_DAYS };
  }
  const planned = plan(LONGER_DATED_DAYS);
  const named = shortDated.find((b) => b.batchId === input.batchId);
  if (named) {
    return {
      ...planned,
      problems: [
        `Batch ${named.batchNumber} expires on ${formatDateOnly(named.expiryDate!)}, within ${NEAR_EXPIRY_DAYS} days. ${
          longer > 0 ? 'Pick a longer-dated batch: there is stock.' : 'The counter does not sell it.'
        }`,
      ],
    };
  }
  if (input.batchId || planned.allocation.shortfall === 0) {
    return planned;
  }
  return {
    ...planned,
    problems: [
      longer > 0
        ? `Only ${formatQty(longer, unit)} in stock expires after ${NEAR_EXPIRY_DAYS} days. Lower the quantity: the counter does not sell short-dated stock.`
        : `Everything in stock expires within ${NEAR_EXPIRY_DAYS} days. The counter does not sell it.`,
    ],
  };
}

/** What is still missing before a paper sale of short-dated stock is entered; null when the server will take it. */
export function shortDatedProblem(itemName: string, reason: string | undefined): string | null {
  return (reason ?? '').trim().length >= MIN_SHORT_DATED_REASON
    ? null
    : `${itemName}: give the reason it was sold short-dated (at least ${MIN_SHORT_DATED_REASON} characters).`;
}

/** What to send with a line: the reason for one a paper sale took short-dated, nothing for any other. */
export function shortDatedRequest(
  plan: Pick<CounterIssuePlan, 'shortDated'> | null,
  reason: string | undefined,
): { shortExpiryReason?: string } {
  const given = reason?.trim();
  return plan && plan.shortDated.length > 0 && given ? { shortExpiryReason: given } : {};
}
