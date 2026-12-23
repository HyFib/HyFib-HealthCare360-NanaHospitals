import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { BILLING_ANSWERS, DRAFT, DRAFT_ID } from '@/test/accessibility/fixtures/billing';
import { DAY_END } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';

// A bill's services and the day-end report, whole with the shell, against a fake server. At a 1280 px window the
// bill's services were 230 px wider than their box beside the payment panel, Discount covered and Net out of view, and
// the day-end tables a little too wide, their last columns cut (PC check of 21 Dec 2026). jsdom does no layout, so the
// columns and where each moved fact now is are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

/** The draft, its blood count taken twice at a discount, with GST and part covered by a package. */
const BILL = {
  ...DRAFT,
  lines: [
    DRAFT.lines[0]!,
    {
      ...DRAFT.lines[1]!,
      quantity: 2,
      unitPrice: 175,
      grossAmount: 350,
      packageCoveredAmount: 50,
      lineDiscountAmount: 35,
      taxRate: 18,
      cgstAmount: 22.95,
      sgstAmount: 22.95,
      netAmount: 310.9,
    },
  ],
};

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({
    ...BILLING_ANSWERS,
    [`GET /api/v1/billing/bills/${DRAFT_ID}`]: BILL,
    'GET /api/v1/billing/reports/day-end': DAY_END,
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent)
    .filter(Boolean);

describe('billing tables at a 1280 px window', SCREEN_TESTS, () => {
  it("a bill's services: quantity and rate under the amount, package and GST under the net", async () => {
    openScreen(`/billing/bills/${DRAFT_ID}`);
    const table = await screen.findByRole('table', { name: 'Services on this bill' }, SLOW);
    expect(await within(table).findByText('Complete blood count', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Service', 'Amount', 'Discount', 'Net']);

    const [consultation, bloodCount] = within(table).getAllByRole('row').slice(1);
    expect(within(bloodCount!).getByText('2 × ₹175.00')).toBeInTheDocument();
    expect(within(bloodCount!).getByText('Package ₹50.00')).toBeInTheDocument();
    expect(within(bloodCount!).getByText('GST 18% · ₹45.90')).toBeInTheDocument();
    expect(within(bloodCount!).getByText(/35\.00/)).toBeInTheDocument();
    expect(within(consultation!).getByText('GST exempt')).toBeInTheDocument();
  });

  it('day-end: what was refunded is under what was collected, by mode and by cashier', async () => {
    openScreen('/billing/day-end');
    const byMode = await screen.findByRole('table', { name: 'Collections by payment mode' }, SLOW);
    expect(await within(byMode).findByText('₹500.00 refunded', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(byMode)).toEqual(['Mode', 'Collected', 'Net']);

    const byCashier = screen.getByRole('table', { name: 'Collections by cashier' });
    expect(headingsOf(byCashier)).toEqual([
      'Cashier',
      'Collected',
      'Expected cash',
      'Declared',
      'Short / excess',
      'Shift',
    ]);
    expect(within(byCashier).getByText('₹500.00 refunded')).toBeInTheDocument();
  });
});
