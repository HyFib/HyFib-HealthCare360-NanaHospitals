import { ApiError } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import type { RateVarianceLine } from './api';
import { formatNetCost, rateAboveOrderOf, rateWithDiscount, varianceReasonProblem } from './rateVariance';

const LINE: RateVarianceLine = {
  orderLineId: '0192a000-0000-7000-8000-00000000a001',
  itemName: 'Paracetamol 500 mg tablet',
  orderRate: 50,
  orderDiscountPercent: 10,
  orderQuantity: 100,
  orderFreeQuantity: 0,
  orderNetCost: 45,
  rate: 55,
  discountPercent: 0,
  quantity: 10,
  freeQuantity: 0,
  netCost: 55,
  excessAmount: 100,
  why: 'priced above the order',
};

const refusal = (code: string, data: unknown) => new ApiError({ status: 422, title: 'Refused', code, data });

describe('a receipt that costs more than its purchase order', () => {
  it('is read from the server refusal with its lines', () => {
    expect(rateAboveOrderOf(refusal('grn.rate_above_order', { purchaseOrder: 'PO2600142', lines: [LINE] }))).toEqual({
      purchaseOrder: 'PO2600142',
      lines: [LINE],
    });
  });

  it('is not read from another refusal, another kind of error, or a refusal that names no lines', () => {
    expect(rateAboveOrderOf(refusal('grn.order_line_mismatch', { purchaseOrder: 'PO1', lines: [LINE] }))).toBeNull();
    expect(rateAboveOrderOf(new Error('grn.rate_above_order'))).toBeNull();
    expect(rateAboveOrderOf(refusal('grn.rate_above_order', undefined))).toBeNull();
    expect(rateAboveOrderOf(refusal('grn.rate_above_order', { purchaseOrder: 'PO1', lines: [] }))).toBeNull();
    expect(
      rateAboveOrderOf(refusal('grn.rate_above_order', { purchaseOrder: 'PO1', lines: [{ itemName: 'x' }] })),
    ).toBeNull();
  });

  it('asks for a reason of at least ten characters', () => {
    expect(varianceReasonProblem('too dear')).toMatch(/at least 10 characters/);
    expect(varianceReasonProblem('   short   ')).not.toBeNull();
    expect(varianceReasonProblem('Price raised by the supplier')).toBeNull();
  });

  it('shows a rate with its discount', () => {
    const money = (value: number) => `₹${value}`;
    expect(rateWithDiscount(50, 10, money)).toBe('₹50 less 10 %');
    expect(rateWithDiscount(55, 0, money)).toBe('₹55');
  });

  it('is not read from lines that do not say why', () => {
    const { why: _why, ...without } = LINE;
    expect(
      rateAboveOrderOf(refusal('grn.rate_above_order', { purchaseOrder: 'PO2600142', lines: [without] })),
    ).toBeNull();
  });

  it('shows a unit cost to four places without trailing zeros', () => {
    expect(formatNetCost(49.5)).toBe('₹49.5');
    expect(formatNetCost(90.909091)).toBe('₹90.9091');
  });
});
