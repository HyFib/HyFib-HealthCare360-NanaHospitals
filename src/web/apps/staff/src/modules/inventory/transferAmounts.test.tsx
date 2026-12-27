import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { OP_PHARMACY, PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inventory';
import { RECORD_ID } from '@/test/roleAccessIds';
import type { ItemLookup, TransferDetail } from './api';
import { buildTransferNoteHtml } from './print';

// A stock transfer shows what moved and how much, never an amount: not in the list, the details, the Send stock form
// (the item search and the batches) or the printed note.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const AMOUNT = /₹|MRP|\bcost\b|\bvalue\b/i;

const ITEM: ItemLookup = {
  id: '0192a000-0000-7000-8000-000000000e41',
  code: 'PCM500',
  name: 'Paracetamol 500 mg tablet',
  genericName: 'Paracetamol',
  strength: '500 mg',
  type: 'Drug',
  schedule: 'Otc',
  isControlled: false,
  isColdChain: false,
  baseUnit: 'TAB',
  purchaseUnit: 'TAB',
  purchaseUnitFactor: 1,
  gstRate: 5,
  available: 240,
  mrp: 2.1,
  nearestExpiry: '2027-03-31',
  isHighAlert: false,
};

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent);

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({ ...PHARMACY_ANSWERS, ...ANSWERS, 'GET /api/v1/inventory/items/lookup': [ITEM] });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a stock transfer shows no amounts', SCREEN_TESTS, () => {
  it('in the list', async () => {
    openScreen('/inventory/transfers');
    const table = await screen.findByRole('table', { name: 'Transfers' }, SLOW);
    expect(await within(table).findByText('TR2600046', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Transfer', 'From → to', 'Sent', 'Received', 'Lines', 'Status']);
    expect(table).not.toHaveTextContent(AMOUNT);
  });

  it('in the details', async () => {
    openScreen(`/inventory/transfers?id=${RECORD_ID}`);
    const table = await screen.findByRole('table', { name: 'Transfer lines' }, SLOW);
    expect(headingsOf(table)).toEqual(['Item', 'Batch', 'Expiry', 'Qty', 'Received']);
    expect(screen.getByRole('dialog', { name: /TR2600046/ })).not.toHaveTextContent(AMOUNT);
  });

  it('on the Send stock form: the item search and the batches', async () => {
    openScreen('/inventory/transfers?send=true');
    const user = userEvent.setup();
    const dialog = await screen.findByRole('dialog', { name: 'Send stock to another store' }, SLOW);
    await user.selectOptions(await within(dialog).findByRole('combobox', { name: /^From/ }, SLOW), OP_PHARMACY.id);
    await user.type(within(dialog).getByRole('combobox', { name: 'Add item' }), 'Parac');
    const option = await within(dialog).findByRole('option', { name: /Paracetamol 500 mg tablet/ }, SLOW);
    expect(option).toHaveTextContent('exp ');
    expect(option).not.toHaveTextContent(AMOUNT);
    await user.click(option);
    await user.click(await within(dialog).findByRole('button', { name: 'Choose the batch' }, SLOW));
    const batch = await screen.findByRole('menuitem', { name: /PCM2411A/ }, SLOW);
    expect(batch.closest('[role="menu"]')).not.toHaveTextContent(AMOUNT);
  });

  it('on the printed note', () => {
    const transfer: TransferDetail = {
      id: 't1',
      number: 'TR2600046',
      fromStoreId: 's1',
      fromStoreName: 'Store A',
      toStoreId: 's2',
      toStoreName: 'Store B',
      status: 'InTransit',
      dispatchedAt: '2026-12-01T05:00:00Z',
      receivedAt: null,
      cancelledAt: null,
      cancelReason: null,
      remarks: 'Handle with care',
      lines: [
        {
          id: 'l1',
          itemId: 'i1',
          itemName: 'Tramadol 50 mg capsule',
          batchNumber: 'TRM2406',
          expiryDate: '2027-08-31',
          quantity: 10,
          sourceBatchId: 'b1',
          destinationBatchId: null,
        },
      ],
      version: 1,
    };
    const note = new DOMParser().parseFromString(
      buildTransferNoteHtml(transfer, { name: 'Test hospital' }),
      'text/html',
    );
    expect([...note.querySelectorAll('.lines th')].map((cell) => cell.textContent)).toEqual([
      '#',
      'Item',
      'Batch',
      'Expiry',
      'Qty',
    ]);
    expect(note.querySelectorAll('.lines td')).toHaveLength(5);
    expect(note.body.textContent).toContain('Handle with care');
    expect(note.body.textContent).not.toMatch(AMOUNT);
  });
});
