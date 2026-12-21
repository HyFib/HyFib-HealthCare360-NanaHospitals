import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { OP_PHARMACY } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inventory';
import { RECORD_ID } from '@/test/roleAccessIds';
import type { StockSummaryRow } from './api';

// A store's stock and a stock count's sheet, whole with the shell, against a fake server. At a 1280 px window "Value
// at cost" was under the stock list's edge, and the count sheet needed some 1,440 px, its difference and remarks out of
// view (PC check of 21 Dec 2026). jsdom does no layout, so the columns, where the moved facts are and the widths kept
// are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ROW: StockSummaryRow = {
  itemId: '0192a000-0000-7000-8000-00000000c001',
  itemCode: 'PCM500',
  itemName: 'Paracetamol 500 mg tablet',
  type: 'Drug',
  baseUnit: 'Tablet',
  onHand: 240,
  reserved: 0,
  available: 240,
  expiredQuantity: 0,
  nearestExpiry: '2027-03-31',
  valueAtCost: 298,
  reorderLevel: 100,
  belowReorder: false,
  blockedQuantity: 0,
  onOrder: 0,
};

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({
    ...ANSWERS,
    'GET /api/v1/inventory/stores': [OP_PHARMACY],
    'GET /api/v1/inventory/stock': paged([ROW]),
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('stores tables at a 1280 px window', SCREEN_TESTS, () => {
  it("stock: the item's code is under its name with its type, not in a column of its own", async () => {
    openScreen(`/inventory/stock?storeId=${OP_PHARMACY.id}`);
    const table = await screen.findByRole('table', { name: 'Stock' }, SLOW);
    expect(await within(table).findByText('Paracetamol 500 mg tablet', {}, SLOW)).toBeInTheDocument();
    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent);
    expect(headings[0]).toBe('Item');
    expect(headings).not.toContain('Code');
    expect(headings).toContain('Value at cost');
    const row = within(table).getAllByRole('row')[1]!;
    expect(within(row).getByText('PCM500')).toBeInTheDocument();
    expect(within(row).getByText(/· Medicine$/)).toBeInTheDocument();
  });

  it('count sheet: only the item shares what is left, so the sheet needs some 930 px, not 1,440', async () => {
    openScreen(`/inventory/counts/${RECORD_ID}`);
    const table = await screen.findByRole('table', { name: 'Count sheet' }, SLOW);
    expect(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => cell.textContent),
    ).toEqual(['Item', 'Batch', 'Expiry', 'Book qty', 'Counted', 'Difference', 'Remarks']);
    // 160 for the item, 120 + 90 + 90 + 110 + 100 + 150 for the others, and 16 px of padding in each of 7 cells.
    expect(table.style.getPropertyValue('--line-table-min')).toBe('932px');
    // On a tablet, without the remarks.
    expect(table.style.getPropertyValue('--line-table-min-narrow')).toBe('766px');
  });
});
