import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as INVENTORY } from '@/test/roleAccess/inventory';
import { ANSWERS as PURCHASE } from '@/test/roleAccess/purchase';
import { RECORD_ID } from '@/test/roleAccessIds';

// Supplier payments, a goods receipt's items and a new order's lines, whole with the shell, against a fake server. At
// a 1280 px window each was wider than its box, and its last columns were covered or out of view (PC check of 21 Dec
// 2026). jsdom does no layout, so the columns, where each moved fact now is, and the widths kept are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({ ...INVENTORY, ...PURCHASE });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent);

describe('purchase tables at a 1280 px window', SCREEN_TESTS, () => {
  it('supplier payments: the advance is under the amount, and the number and date are no wider than they need', async () => {
    openScreen('/purchase/payments');
    const table = await screen.findByRole('table', { name: 'Supplier payments' }, SLOW);
    expect(await within(table).findByText('VP26000014', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table).filter(Boolean)).toEqual([
      'Payment',
      'Paid on',
      'Supplier',
      'Mode',
      'Invoices settled',
      'Amount',
      'Status',
    ]);
    const row = within(table).getAllByRole('row')[1]!;
    expect(within(row).getByText('₹18,000.00')).toBeInTheDocument();
    expect(within(row).getByText('₹2,180.00 advance')).toBeInTheDocument();
    const widths = Object.fromEntries(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => [cell.textContent, cell.style.width]),
    );
    expect(widths['Paid on']).toBe('90px');
    expect(widths.Status).toBe('90px');
  });

  it('a goods receipt: the expiry is under the batch and the tax split under the GST rate', async () => {
    openScreen(`/purchase/grns/${RECORD_ID}`);
    const table = await screen.findByRole('table', { name: 'Received items' }, SLOW);
    expect(await within(table).findByText('Paracetamol 500 mg tablet', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Item', 'Qty', 'Rate', 'GST', 'Amount', 'Into stock']);
    const row = within(table).getAllByRole('row')[1]!;
    expect(within(row).getByText('PCM2609B')).toBeInTheDocument();
    expect(within(row).getByText(/· expires [A-Z][a-z]{2} \d{4}$/)).toBeInTheDocument();
    expect(within(row).getByText('MRP ₹22.00')).toBeInTheDocument();
    expect(within(row).getByText('12%')).toBeInTheDocument();
    expect(within(row).getByText('CGST ₹144.00')).toBeInTheDocument();
    expect(within(row).getByText('SGST ₹144.00')).toBeInTheDocument();
  });

  it("a new order: only the item shares what is left, so the lines need some 940 px, under the page's width", async () => {
    openScreen('/purchase/orders/new');
    const table = await screen.findByRole('table', { name: 'Order lines' }, SLOW);
    expect(headingsOf(table)).toEqual(['Item', 'Qty', 'Free', 'Rate', 'Disc. %', 'GST', 'Amount', '']);
    expect(table.style.getPropertyValue('--line-table-min')).toBe('942px');
  });
});
