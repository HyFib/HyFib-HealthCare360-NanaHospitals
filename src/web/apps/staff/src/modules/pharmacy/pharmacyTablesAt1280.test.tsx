import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ENTRY_ID, PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import type * as EChartModule from '@/lib/EChart';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';

// The pharmacy's "Expiring soonest" and a prescription's lines at the counter, whole with the shell, against a fake
// server. At a 1280 px window "Store" was past the first's edge, and beside the bill the lines needed some 900 px where
// they have under 600, the batch, amount and substitution button out of view (PC check of 21 Dec 2026). jsdom does no
// layout, so the columns, where the moved facts are and the widths kept are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
// The dashboard's chart draws on a canvas, which jsdom has not.
vi.mock('@/lib/EChart', async (importOriginal) => ({
  ...(await importOriginal<typeof EChartModule>()),
  EChart: () => null,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer(PHARMACY_ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent);

describe('pharmacy tables at a 1280 px window', SCREEN_TESTS, () => {
  it('expiring soonest: the batch is under the medicine', async () => {
    openScreen('/pharmacy');
    const table = await screen.findByRole('table', { name: 'Expiring soonest' }, SLOW);
    expect(await within(table).findByText('Pantoprazole 40 mg tablet', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Medicine', 'Expiry', 'Qty', 'At MRP', 'Store']);
    const row = within(table).getAllByRole('row')[1]!;
    expect(within(row).getByText('PTZ2309')).toBeInTheDocument();
  });

  it('prescription lines: what is left is under the medicine and the amount under the quantity given now', async () => {
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);
    const table = await screen.findByRole('table', { name: 'Prescription lines' }, SLOW);
    expect(await within(table).findByText('Paracetamol 500 mg tablet', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Prescribed', 'Give nowamount', 'Batch', '']);
    // The medicine and the batch share what is left, each keeping 180 px; the quantity and the button have theirs.
    expect(table.style.getPropertyValue('--line-table-min')).toBe(`${180 + 180 + 80 + 44 + 4 * 16}px`);

    const row = within(table).getAllByRole('row')[1]!;
    expect(within(row).getByText(/left to give$/)).toBeInTheDocument();
    expect(
      within(row).getByRole('spinbutton', { name: 'Quantity of Paracetamol 500 mg tablet to give now' }),
    ).toBeInTheDocument();
    expect(within(row).getByText(/^₹\d/)).toBeInTheDocument();
    expect(
      within(row).getByRole('button', { name: 'Give a generic equivalent (brand substitution)' }),
    ).toBeInTheDocument();
  });
});
