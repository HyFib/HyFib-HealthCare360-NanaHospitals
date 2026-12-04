import { formatDateOnly } from '@hc360/core';
import { dec, toNumber } from '@/modules/inventory/decimal';
import {
  allocateFefo,
  allocateFromBatch,
  batchProblem,
  batchProblemText,
  usableQuantity,
  type AllocationResult,
  type FefoBatch,
} from '@/modules/inventory/fefo';
import { formatQty } from '@/modules/inventory/format';
import { requiresRegister, type DrugSchedule } from '@/modules/inventory/labels';

/**
 * Pure rules behind the dispensing and issue screens: which batches to pick, whether a different brand is a
 * substitution (SubstitutionPolicy), and what still blocks the hand-over. The server applies the same rules again.
 */

export interface ItemRef {
  itemId: string;
  name: string;
  genericName: string | null;
  strength: string | null;
  /** Unknown when the item master is not visible on this workstation. */
  schedule: DrugSchedule | null;
  isControlled: boolean;
}

export type SubstitutionKind = 'none' | 'substitution' | 'not-equivalent';

/** Letters and digits only, lower case: "Paracetamol 500 mg" and "paracetamol-500MG" compare equal. */
export function normalizeDrugText(value: string): string {
  return Array.from(value)
    .filter((c) => /[\p{L}\p{Nd}]/u.test(c))
    .join('')
    .toLowerCase();
}

/** SubstitutionPolicy.IsEquivalent: null when the generic is unknown on either side. */
export function isGenericEquivalent(
  prescribedGeneric: string | null | undefined,
  prescribedStrength: string | null | undefined,
  dispensedGeneric: string | null | undefined,
  dispensedStrength: string | null | undefined,
): boolean | null {
  if (!prescribedGeneric?.trim() || !dispensedGeneric?.trim()) {
    return null;
  }
  if (normalizeDrugText(prescribedGeneric) !== normalizeDrugText(dispensedGeneric)) {
    return false;
  }
  return (
    !prescribedStrength?.trim() ||
    !dispensedStrength?.trim() ||
    normalizeDrugText(prescribedStrength) === normalizeDrugText(dispensedStrength)
  );
}

/**
 * SubstitutionPolicy.Evaluate without the reason/consent part: the prescribed item, or any brand of a generically
 * prescribed drug in the same strength, is not a substitution; a different generic or strength cannot be given;
 * anything else is a substitution that needs a reason and the prescriber's consent.
 */
export function evaluateSubstitution(
  prescribedItemId: string | null,
  prescribedGeneric: string | null,
  prescribedStrength: string | null,
  dispensed: Pick<ItemRef, 'itemId' | 'genericName' | 'strength'>,
): SubstitutionKind {
  if (prescribedItemId === dispensed.itemId) {
    return 'none';
  }
  const equivalent = isGenericEquivalent(
    prescribedGeneric,
    prescribedStrength,
    dispensed.genericName,
    dispensed.strength,
  );
  if (prescribedItemId === null && equivalent === true) {
    return 'none';
  }
  return equivalent === false ? 'not-equivalent' : 'substitution';
}

/**
 * What a line amounts to once the server refused its product for its dosage form or release (SubstitutionPolicy): a brand
 * of a generically prescribed drug in another form or release, or one whose form cannot be read, is a substitution like any
 * other. Besides the clinical reason for the form, it needs the reason for the substitution and the prescriber's consent.
 */
export function substitutionWithForm(kind: SubstitutionKind, formRefused: boolean): SubstitutionKind {
  return formRefused && kind === 'none' ? 'substitution' : kind;
}

/** InpatientPharmacyService.WardMinShelfLifeDays: an issue to the ward lasts at least to the end of tomorrow. */
export const WARD_MIN_SHELF_LIFE_DAYS = 1;

/** InpatientPharmacyService.WardMaxShelfLifeDays: the most days an issue to the ward asks a batch to last. */
export const WARD_MAX_SHELF_LIFE_DAYS = 7;

/**
 * Server shelf-life rule for an issue against the in-patient prescription (InpatientPharmacyService.WardShelfLifeDays):
 * the days the quantity issued now covers of the line's course, at least to the end of tomorrow and at most a week.
 */
export function wardShelfLifeDays(
  courseDays: number | null | undefined,
  courseQuantity: number | null | undefined,
  issuedQuantity: number,
): number {
  if (!courseDays || courseDays <= 0 || !courseQuantity || courseQuantity <= 0 || !(issuedQuantity > 0)) {
    return WARD_MIN_SHELF_LIFE_DAYS;
  }
  // Exactly, as the server's decimal does: ceil(issued × days ÷ quantity).
  const numerator = dec(issuedQuantity) * BigInt(courseDays);
  const denominator = dec(courseQuantity);
  const covered = Number((numerator + denominator - 1n) / denominator);
  return Math.min(Math.max(covered, WARD_MIN_SHELF_LIFE_DAYS), Math.min(courseDays, WARD_MAX_SHELF_LIFE_DAYS));
}

/** How many days a batch issued for a ward indent's line must last: the doses due now, to the end of tomorrow. */
export function indentLineShelfLifeDays(line: { minimumShelfLifeDays?: number }): number {
  return Math.max(line.minimumShelfLifeDays ?? WARD_MIN_SHELF_LIFE_DAYS, WARD_MIN_SHELF_LIFE_DAYS);
}

/** A batch in an issue to the ward that does not last the days the issue supplies. */
export interface ShortDatedBatch {
  batchNumber: string;
  expiryDate: string | null;
  quantity: number;
}

/** "batch C12, expiring 03 Dec 2026 (10)": what goes out short-dated. */
export function shortDatedText(batches: readonly ShortDatedBatch[]): string {
  return batches
    .map(
      (b) =>
        `batch ${b.batchNumber}${b.expiryDate ? `, expiring ${formatDateOnly(b.expiryDate)}` : ''} (${formatQty(b.quantity)})`,
    )
    .join(', ');
}

/**
 * What can go to the ward now for `wanted`: what lasts `minimumShelfLifeDays`, or, when that does not cover it, what is
 * in date today, which goes out short-dated with a reason (planWardIssue).
 */
export function wardUsableQuantity(
  batches: readonly FefoBatch[],
  minimumShelfLifeDays: number,
  wanted: number,
): number {
  const lasting = usableQuantity(batches, minimumShelfLifeDays);
  return lasting >= wanted ? lasting : usableQuantity(batches, 0);
}

export interface WardIssuePlan extends BatchIssuePlan {
  /**
   * Batches that do not last the days the issue supplies, taken because nothing in the store lasts that long: the issue
   * goes out with them only with the pharmacist's reason (IpIssueRequest.shortExpiryReason). Empty when everything lasts.
   */
  shortDated: ShortDatedBatch[];
}

/**
 * An issue to the ward, as the server plans it (review finding PH-3): batches that last the days it supplies, earliest
 * expiry first. When those do not cover the quantity and batches in date today make up the rest, they do, after what
 * lasts, and are listed as short-dated, to go out with a reason; a batch named that does not last is refused while what
 * lasts covers the quantity.
 */
export function planWardIssue(
  input: BatchIssueInput,
  batches: readonly FefoBatch[] | undefined,
  unit?: string | null,
): WardIssuePlan {
  const lasting = planBatchIssue(input, batches, unit);
  if (lasting.problems.length === 0 || lasting.pending || !batches || input.minimumShelfLifeDays <= 0) {
    return { ...lasting, shortDated: [] };
  }
  const today = planBatchIssue({ ...input, minimumShelfLifeDays: 0 }, batches, unit);
  if (today.problems.length > 0 || usableQuantity(batches, input.minimumShelfLifeDays) >= input.quantity) {
    return { ...lasting, shortDated: [] };
  }
  const short = (batchId: string) => {
    const batch = batches.find((b) => b.batchId === batchId);
    return batch !== undefined && batchProblem(batch, input.minimumShelfLifeDays) === 'short-expiry';
  };
  let allocation = today.allocation;
  if (!input.batchId) {
    // What lasts first, then the rest from what is in date today, earliest expiry first.
    const first = allocateFefo(input.quantity, batches, { minimumShelfLifeDays: input.minimumShelfLifeDays });
    const left = batches.map((b) => {
      const taken = first.allocations.find((a) => a.batchId === b.batchId)?.quantity ?? 0;
      return { ...b, available: toNumber(dec(b.available) - dec(taken)) };
    });
    const rest = allocateFefo(first.shortfall, left, { minimumShelfLifeDays: 0 });
    allocation = {
      allocations: [...first.allocations, ...rest.allocations],
      requested: input.quantity,
      allocated: toNumber(dec(first.allocated) + dec(rest.allocated)),
      shortfall: rest.shortfall,
    };
  }
  return {
    allocation,
    problems: today.problems,
    pending: false,
    shortDated: allocation.allocations
      .filter((a) => short(a.batchId))
      .map((a) => ({ batchNumber: a.batchNumber, expiryDate: a.expiryDate, quantity: a.quantity })),
  };
}

export interface BatchIssueInput {
  /** Quantity to hand over now (base units). */
  quantity: number;
  /** Most that may still be issued on this line (remaining on the prescription or indent); null = no limit. */
  remaining: number | null;
  /** A batch the user picked; null = FEFO. */
  batchId: string | null;
  minimumShelfLifeDays: number;
}

export interface BatchIssuePlan {
  allocation: AllocationResult;
  /** Blocking problems in plain language (empty = ready). */
  problems: string[];
  /** Batches are still loading. */
  pending: boolean;
}

/** Picks the batches for one line and lists what blocks it. */
export function planBatchIssue(
  input: BatchIssueInput,
  batches: readonly FefoBatch[] | undefined,
  unit?: string | null,
): BatchIssuePlan {
  const problems: string[] = [];
  const empty: AllocationResult = {
    allocations: [],
    requested: input.quantity,
    allocated: 0,
    shortfall: input.quantity,
  };
  if (!(input.quantity > 0)) {
    return { allocation: empty, problems: ['Enter the quantity to hand over.'], pending: false };
  }
  if (input.remaining !== null && dec(input.quantity) > dec(input.remaining)) {
    problems.push(`Only ${formatQty(input.remaining, unit)} remain to be supplied on this line.`);
  }
  if (!batches) {
    return { allocation: empty, problems, pending: true };
  }
  let allocation: AllocationResult;
  if (input.batchId) {
    const picked = batches.find((b) => b.batchId === input.batchId);
    if (!picked) {
      return {
        allocation: empty,
        problems: [...problems, 'The chosen batch is no longer in this store. Pick another batch.'],
        pending: false,
      };
    }
    const problem = batchProblem(picked, input.minimumShelfLifeDays);
    if (problem) {
      return {
        allocation: empty,
        problems: [
          ...problems,
          `Batch ${picked.batchNumber}: ${batchProblemText(problem, picked, input.minimumShelfLifeDays)}.`,
        ],
        pending: false,
      };
    }
    allocation = allocateFromBatch(input.quantity, picked, input.minimumShelfLifeDays);
    if (allocation.shortfall > 0) {
      problems.push(
        `Batch ${picked.batchNumber} has only ${formatQty(allocation.allocated, unit)}. Lower the quantity or let the system pick batches.`,
      );
    }
  } else {
    allocation = allocateFefo(input.quantity, batches, { minimumShelfLifeDays: input.minimumShelfLifeDays });
    if (allocation.shortfall > 0) {
      problems.push(
        allocation.allocated > 0
          ? `Only ${formatQty(allocation.allocated, unit)} in stock${input.minimumShelfLifeDays > 0 ? ` that lasts the ${input.minimumShelfLifeDays}-day course` : ''}. Lower the quantity to supply part now.`
          : `Out of stock${input.minimumShelfLifeDays > 0 ? ` (no batch lasts the ${input.minimumShelfLifeDays}-day course)` : ''}.`,
      );
    }
  }
  return { allocation, problems, pending: false };
}

/** Largest quantity that can be handed over now: the smaller of what is left on the line and what is in stock. */
export function suggestedQuantity(remaining: number, usable: number): number {
  return toNumber(dec(remaining) < dec(usable) ? dec(remaining) : dec(usable));
}

/** Substitution problems (reason and consent) for a line, in plain language. */
export function substitutionProblems(kind: SubstitutionKind, reason: string, consent: boolean): string[] {
  if (kind === 'not-equivalent') {
    return ['Only a generic equivalent of the same strength can be substituted.'];
  }
  if (kind === 'substitution') {
    const problems: string[] = [];
    if (!reason.trim()) {
      problems.push('Give the reason for the substitution.');
    }
    if (!consent) {
      problems.push("Record the prescriber's consent to the substitution.");
    }
    return problems;
  }
  return [];
}

/** Names of the items that need the explicit controlled-medicine confirmation (Schedule H1/X or NDPS). */
export function controlledItems(
  items: readonly { name: string; schedule: DrugSchedule | null; isControlled: boolean; lineIsControlled?: boolean }[],
): string[] {
  const names = items
    .filter(
      (i) =>
        i.isControlled ||
        i.lineIsControlled === true ||
        (i.schedule !== null && requiresRegister(i.schedule, i.isControlled)),
    )
    .map((i) => i.name);
  return Array.from(new Set(names));
}

/** Items from a server error's `data.items` (controlled-confirmation or prescription-required refusals). */
export function itemsFromErrorData(data: unknown): string[] {
  if (data && typeof data === 'object' && 'items' in data && Array.isArray((data as { items: unknown }).items)) {
    return (data as { items: unknown[] }).items.filter((i): i is string => typeof i === 'string');
  }
  return [];
}
