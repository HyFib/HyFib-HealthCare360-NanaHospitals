import { formatDateOnly } from '@hc360/core';
import { formatQty } from '@/modules/inventory/format';

/**
 * What the pharmacy does with the server's expiry order (PH-01; pure, unit-tested; the server decides).
 *
 * On a counter sale, an OP dispensing and an issue to the ward, a batch the screen names is refused while a usable batch of
 * the medicine in the store expires earlier and has stock the issue leaves behind, judged by the line's shelf-life rule
 * (`stock.expiry_order`, every such batch in `data`, with the earliest batch before it). The screen then offers to pick in
 * expiry order, or asks for the pharmacist's reason for the batch named (the box in hand, say), which the server audits.
 */

/** The refusal of a batch named while one that expires earlier has stock. */
export const EXPIRY_ORDER = 'stock.expiry_order';

/** The shortest reason the server takes for a later batch (as for the other reasons a pharmacist gives). */
export const MIN_LATER_BATCH_REASON = 10;

/** A batch the server refused, as it sends it: the line's item and batch, and the earlier batch with what it has left. */
export interface ExpiryOrderRefusal {
  itemId: string;
  itemName: string;
  batchId: string;
  batchNumber: string;
  expiryDate: string | null;
  earlierBatchId: string;
  earlierBatchNumber: string;
  earlierExpiryDate: string | null;
  earlierAvailable: number;
}

/** The refusals the screen has been given so far, by item and batch named. */
export type ExpiryOrderRefusals = Readonly<Record<string, ExpiryOrderRefusal>>;

/** A batch of an item, as a line names it. */
export interface NamedBatch {
  itemId: string;
  batchId: string;
}

/** The key of a batch of an item, for the refusals and the reasons given for them. */
export function expiryOrderKey(itemId: string, batchId: string): string {
  return `${itemId}|${batchId}`;
}

function isRefusal(value: unknown): value is ExpiryOrderRefusal {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const v = value as Partial<Record<keyof ExpiryOrderRefusal, unknown>>;
  return (
    typeof v.itemId === 'string' &&
    typeof v.batchId === 'string' &&
    typeof v.batchNumber === 'string' &&
    typeof v.earlierBatchId === 'string' &&
    typeof v.earlierBatchNumber === 'string'
  );
}

/** The batches a refused issue names, each with the earlier batch; null when it was refused for something else. */
export function expiryOrderFromProblem(code: string | undefined, data: unknown): ExpiryOrderRefusal[] | null {
  if (code !== EXPIRY_ORDER) {
    return null;
  }
  return Array.isArray(data)
    ? data.filter(isRefusal).map((r) => ({
        ...r,
        itemName: typeof r.itemName === 'string' ? r.itemName : 'This medicine',
        expiryDate: typeof r.expiryDate === 'string' ? r.expiryDate : null,
        earlierExpiryDate: typeof r.earlierExpiryDate === 'string' ? r.earlierExpiryDate : null,
        earlierAvailable: typeof r.earlierAvailable === 'number' ? r.earlierAvailable : 0,
      }))
    : [];
}

/** The refusals known so far with these added: the latest word on a batch replaces the one before. */
export function rememberRefusals(
  known: ExpiryOrderRefusals,
  refusals: readonly ExpiryOrderRefusal[],
): ExpiryOrderRefusals {
  return { ...known, ...Object.fromEntries(refusals.map((r) => [expiryOrderKey(r.itemId, r.batchId), r])) };
}

/**
 * The refusals that still stand for what the screen names now: one for a batch no line names any more (the pharmacist
 * picked in expiry order, or removed the line) is gone. One to a batch, in the order the lines name them.
 */
export function refusalsInPlay(known: ExpiryOrderRefusals, named: Iterable<NamedBatch>): ExpiryOrderRefusal[] {
  const seen = new Set<string>();
  const inPlay: ExpiryOrderRefusal[] = [];
  for (const { itemId, batchId } of named) {
    const key = expiryOrderKey(itemId, batchId);
    const refusal = known[key];
    if (refusal && !seen.has(key)) {
      seen.add(key);
      inPlay.push(refusal);
    }
  }
  return inPlay;
}

/** What is wrong with the reason given for a refused batch, or null when the server will take it. */
export function laterBatchReasonProblem(refusal: ExpiryOrderRefusal, reason: string | undefined): string | null {
  return (reason ?? '').trim().length >= MIN_LATER_BATCH_REASON
    ? null
    : `${refusal.itemName}: give the reason for batch ${refusal.batchNumber} (at least ${MIN_LATER_BATCH_REASON} characters), or pick in expiry order.`;
}

/** The reason to send with a line naming the batch: trimmed, and only for a batch the server refused. */
export function laterBatchReasonFor(
  known: ExpiryOrderRefusals,
  reasons: Readonly<Record<string, string>>,
  itemId: string,
  batchId: string | null,
): string | null {
  if (!batchId) {
    return null;
  }
  const key = expiryOrderKey(itemId, batchId);
  const reason = reasons[key]?.trim();
  return known[key] && reason ? reason : null;
}

function expiry(date: string | null): string {
  return date ? `expires ${formatDateOnly(date)}` : 'no expiry date';
}

/** "Batch A12 (expires 30 Jun 2027) has 5 left and expires before batch B34 (expires 31 Dec 2028)." */
export function expiryOrderText(refusal: ExpiryOrderRefusal): string {
  return (
    `Batch ${refusal.earlierBatchNumber} (${expiry(refusal.earlierExpiryDate)}) has ${formatQty(refusal.earlierAvailable)} left ` +
    `and expires before batch ${refusal.batchNumber} (${expiry(refusal.expiryDate)}).`
  );
}
