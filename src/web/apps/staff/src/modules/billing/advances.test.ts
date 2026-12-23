import type { Letterhead } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import { advanceDates, type IpAdvanceListItem } from './advancesApi';
import { buildAdvanceListHtml } from './print';

const letterhead: Letterhead = { name: 'Nana Hospitals' };

const advance = (overrides: Partial<IpAdvanceListItem> = {}): IpAdvanceListItem => ({
  id: 'r1',
  receiptNumber: 'NHRC260000001',
  receivedAt: '2026-12-22T04:45:00Z',
  receivedByName: 'Meena R',
  counter: 'Reception',
  patientId: 'p1',
  uhid: 'NH26000123',
  patientName: 'Ravi Kumar',
  age: '42 y',
  gender: 'Male',
  ipAccountId: 'a1',
  admissionNumber: 'IP26000045',
  doctor: 'Dr Anand',
  ward: 'General ward',
  modes: 'Cash',
  amount: 10_000,
  reversedAmount: 0,
  message: null,
  ...overrides,
});

describe('the days of a period', () => {
  it('counts a week from Monday, also on a Sunday, and across a month and a year', () => {
    expect(advanceDates('week', '2026-12-22')).toEqual({ from: '2026-12-21', to: '2026-12-22' });
    expect(advanceDates('week', '2026-12-27')).toEqual({ from: '2026-12-21', to: '2026-12-27' });
    expect(advanceDates('week', '2027-01-02')).toEqual({ from: '2026-12-28', to: '2027-01-02' });
    expect(advanceDates('yesterday', '2027-01-01')).toEqual({ from: '2026-12-31', to: '2026-12-31' });
    expect(advanceDates('month', '2026-12-22')).toEqual({ from: '2026-12-01', to: '2026-12-22' });
  });

  it('runs to today when only the first day is chosen', () => {
    expect(advanceDates('dates', '2026-12-22', { from: '2026-12-10' })).toEqual({
      from: '2026-12-10',
      to: '2026-12-22',
    });
    expect(advanceDates('dates', '2026-12-22')).toEqual({ from: '2026-12-22', to: '2026-12-22' });
  });
});

describe('the printed advance list', () => {
  const period = { from: '2026-12-21', to: '2026-12-22' };

  it('numbers every advance, with the patient, the stay and the doctor, and ends with the total', () => {
    const html = buildAdvanceListHtml(
      {
        items: [advance(), advance({ receiptNumber: 'NHRC260000002', amount: 5_000 })],
        totalAmount: 15_000,
        totalReversed: 0,
      },
      period,
      letterhead,
      'Meena R',
      '2026-12-22T06:00:00Z',
    );
    for (const text of [
      'NHRC260000002',
      'NH26000123',
      'IP26000045',
      'Ravi Kumar',
      '42 y / Male',
      'Dr Anand',
      'General ward',
    ]) {
      expect(html).toContain(text);
    }
    expect(html).toContain('Total (2)');
    expect(html).toContain('₹15,000.00');
    expect(html).not.toContain('not received');
  });

  it('takes money that never arrived off the total, and escapes what people typed', () => {
    const html = buildAdvanceListHtml(
      {
        items: [advance({ patientName: '<b>x</b>', reversedAmount: 4_000 })],
        totalAmount: 10_000,
        totalReversed: 4_000,
      },
      period,
      letterhead,
      'Meena R',
      '2026-12-22T06:00:00Z',
    );
    expect(html).toContain('₹4,000.00 not received');
    expect(html).toContain('₹6,000.00');
    expect(html).not.toContain('<b>x</b>');
  });
});
