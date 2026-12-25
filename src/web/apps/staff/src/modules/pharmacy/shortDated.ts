import { formatDateOnly } from '@hc360/core';
import { dec } from '@/modules/inventory/decimal';
import { batchProblem, NEAR_EXPIRY_DAYS, usableQuantity, type FefoBatch } from '@/modules/inventory/fefo';
import { daysBetween, formatQty, istDateOf } from '@/modules/inventory/format';
import { planBatchIssue, type BatchIssueInput, type BatchIssuePlan } from './dispense';

/**
 * Short-dated stock at the counter (PH-01, PH-02; pure, unit-tested; the server's ShortDatedSales decides). A batch that
 * expires within 90 days is not sold, on a prescription or to a walk-in customer. The one way round it is for a medicine of
 * which the store has nothing longer-dated: the pharmacist sells a batch that lasts the course, with a reason, which the
 * server audits. Issues to the wards and to camps keep rules of their own.
 */

/** The refusal of short-dated stock at the counter. */
export const SHORT_DATED = 'pharmacy.short_dated';

/** The days a batch has left, at least, not to be short-dated: day 90 itself still is. */
export const LONGER_DATED_DAYS = NEAR_EXPIRY_DAYS + 1;

/** The shortest reason the server takes (as for the other reasons a pharmacist gives), and the longest course. */
export const MIN_SHORT_DATED_REASON = 10;
export const MAX_COURSE_DAYS = 365;

export interface CounterIssueInput extends Omit<BatchIssueInput, 'minimumShelfLifeDays'> {
  /** The days the medicine will be taken; null when neither the prescription nor the pharmacist has said. */
  courseDays: number | null;
  /** A sale entered from a paper one: the days gone since, and the shelf life it is held to. Null for a sale made now. */
  paper: { daysAgo: number; shelfLifeDays: number } | null;
}

export interface CounterIssuePlan extends BatchIssuePlan {
  /** The short-dated batches the line can only be sold from with a reason; empty when it needs none. */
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
    ? `Expires within ${NEAR_EXPIRY_DAYS} days: not sold while there is longer-dated stock`
    : `Expires in ${batch.daysToExpiry} days, before the ${plan.minimumShelfLifeDays}-day course ends`;
}

/** What the counter can sell of an item now: the longer-dated stock, or with none, the short-dated that lasts the course. */
export function counterUsableQuantity(batches: readonly FefoBatch[], courseDays: number | null): number {
  const longer = usableQuantity(batches, LONGER_DATED_DAYS);
  return longer > 0 ? longer : usableQuantity(batches, courseDays ?? 0);
}

/** Picks the batches for one line sold at the counter, as the server does, and lists what blocks it. */
export function planCounterIssue(
  input: CounterIssueInput,
  batches: readonly FefoBatch[] | undefined,
  unit?: string | null,
): CounterIssuePlan {
  const { courseDays, paper, ...line } = input;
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

  const longer = usableQuantity(batches, LONGER_DATED_DAYS);
  const shortDated = batches.filter((b) => batchProblem(b, LONGER_DATED_DAYS) === 'short-expiry');
  if (longer === 0 && shortDated.length > 0) {
    return plan(courseDays ?? 0, shortDated);
  }

  const planned = plan(LONGER_DATED_DAYS);
  if (shortDated.length === 0) {
    // Nothing is short-dated, so a shortage is only that: planned without the shelf life, it says so in plain words.
    return { ...plan(0), minimumShelfLifeDays: LONGER_DATED_DAYS };
  }
  const named = shortDated.find((b) => b.batchId === input.batchId);
  if (named) {
    return {
      ...planned,
      problems: [
        `Batch ${named.batchNumber} expires on ${formatDateOnly(named.expiryDate!)}, within ${NEAR_EXPIRY_DAYS} days. Pick a longer-dated batch: there is stock.`,
      ],
    };
  }
  return !input.batchId && planned.allocation.shortfall > 0
    ? {
        ...planned,
        problems: [
          `Only ${formatQty(longer, unit)} in stock expires after ${NEAR_EXPIRY_DAYS} days. Lower the quantity: short-dated stock can be sold only when nothing longer-dated is left.`,
        ],
      }
    : planned;
}

/** What the pharmacist gives for a line sold short-dated: the reason, and the days where they are not known. */
export interface ShortDatedEntry {
  reason: string;
  days: string;
}

export const NO_SHORT_DATED_ENTRY: ShortDatedEntry = { reason: '', days: '' };

/** The days typed, or null when they are not a whole number the server takes. */
export function courseDaysOf(entry: ShortDatedEntry | undefined): number | null {
  const days = Number((entry?.days ?? '').trim() || NaN);
  return Number.isInteger(days) && days >= 1 && days <= MAX_COURSE_DAYS ? days : null;
}

/** What is still missing before a line is sold short-dated; null when the server will take it. */
export function shortDatedProblem(
  itemName: string,
  entry: ShortDatedEntry | undefined,
  daysNeeded: boolean,
): string | null {
  if (daysNeeded && courseDaysOf(entry) === null) {
    return `${itemName}: enter for how many days it will be taken (1 to ${MAX_COURSE_DAYS}).`;
  }
  return (entry?.reason ?? '').trim().length >= MIN_SHORT_DATED_REASON
    ? null
    : `${itemName}: give the reason for selling it short-dated (at least ${MIN_SHORT_DATED_REASON} characters).`;
}

/** What to send with a line: the reason and the days entered for one sold short-dated, nothing for any other. */
export function shortDatedRequest(
  plan: Pick<CounterIssuePlan, 'shortDated'> | null,
  entry: ShortDatedEntry | undefined,
): { shortExpiryReason?: string; courseDays?: number } {
  const reason = entry?.reason.trim();
  if (!plan || plan.shortDated.length === 0 || !reason) {
    return {};
  }
  const courseDays = courseDaysOf(entry);
  return { shortExpiryReason: reason, ...(courseDays === null ? {} : { courseDays }) };
}
