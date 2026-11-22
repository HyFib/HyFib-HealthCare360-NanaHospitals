import { isApiError } from '@hc360/core';
import type { RateAboveOrder, RateVarianceLine } from './api';

/** The server's refusal of a receipt whose cost is above its purchase order's (422). */
export const RATE_ABOVE_ORDER = 'grn.rate_above_order';

/** The shortest reason the server takes for asking a second person to accept rates above the order's. */
export const MIN_VARIANCE_REASON = 10;

const NUMBER_FIELDS = [
  'orderRate',
  'orderDiscountPercent',
  'orderQuantity',
  'orderFreeQuantity',
  'orderNetCost',
  'rate',
  'discountPercent',
  'quantity',
  'freeQuantity',
  'netCost',
  'excessAmount',
] as const;

function lineOf(value: unknown): RateVarianceLine | null {
  if (typeof value !== 'object' || value === null) {
    return null;
  }
  const line = value as Record<string, unknown>;
  if (typeof line.orderLineId !== 'string' || typeof line.itemName !== 'string') {
    return null;
  }
  return NUMBER_FIELDS.every((field) => typeof line[field] === 'number') && typeof line.why === 'string'
    ? (line as unknown as RateVarianceLine)
    : null;
}

/**
 * The lines above the purchase order, when the error is the server saying that a receipt costs more than its order
 * (`grn.rate_above_order`); null for any other error, or one that does not name its lines.
 */
export function rateAboveOrderOf(error: unknown): RateAboveOrder | null {
  if (!isApiError(error) || error.code !== RATE_ABOVE_ORDER || typeof error.data !== 'object' || error.data === null) {
    return null;
  }
  const data = error.data as { purchaseOrder?: unknown; lines?: unknown };
  if (typeof data.purchaseOrder !== 'string' || !Array.isArray(data.lines)) {
    return null;
  }
  const lines = data.lines.map(lineOf);
  return lines.length > 0 && lines.every((line) => line !== null)
    ? { purchaseOrder: data.purchaseOrder, lines: lines as RateVarianceLine[] }
    : null;
}

/** Whether the reason typed is long enough to ask with. */
export function varianceReasonProblem(reason: string): string | null {
  return reason.trim().length >= MIN_VARIANCE_REASON
    ? null
    : `Say why the supplier invoiced above the order, at least ${MIN_VARIANCE_REASON} characters.`;
}

/** A rate and its discount as the screen shows them: "₹55 less 10 %", or "₹55" with no discount. */
export function rateWithDiscount(rate: number, discountPercent: number, money: (value: number) => string): string {
  return discountPercent > 0 ? `${money(rate)} less ${discountPercent} %` : money(rate);
}

/** A unit cost to four places, without trailing zeros: ₹49.5, ₹90.9091. */
export function formatNetCost(value: number): string {
  return `₹${Number(value.toFixed(4))}`;
}
