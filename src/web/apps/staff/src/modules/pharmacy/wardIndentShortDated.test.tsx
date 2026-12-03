import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { BatchStock } from '@/modules/inventory/api';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import { ANSWERS as WARD_ANSWERS } from '@/test/roleAccess/pharmacy';
import { RECORD_ID } from '@/test/roleAccessIds';

// A STAT ward indent when the IP pharmacy holds only stock that expires today (review finding PH-3). Nothing lasts to the
// end of tomorrow, so the issue is not refused: the screen takes the batches in date today, says so, and sends the issue
// with the pharmacist's reason, which the server audits and prints on the ward slip.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const today = new Date().toISOString().slice(0, 10);

/** One batch of each item, expiring today. */
const endingToday = (request: FakeRequest): BatchStock[] => {
  const itemId = request.url.searchParams.get('itemId') ?? '';
  return [
    {
      batchId: `${itemId.slice(0, -4)}b0b0`,
      storeId: request.url.searchParams.get('storeId') ?? '',
      itemId,
      batchNumber: 'ENDS-TODAY',
      expiryDate: today,
      mrp: 2,
      unitCost: 1,
      gstRate: 12,
      onHand: 50,
      reserved: 0,
      available: 50,
      isExpired: false,
      isBlocked: false,
      blockReason: null,
      daysToExpiry: 0,
    },
  ];
};

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a STAT indent with only stock that expires today', SCREEN_TESTS, () => {
  it('issues it with the pharmacist’s reason instead of refusing it', async () => {
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...WARD_ANSWERS,
      'GET /api/v1/pharmacy/stock/batches': endingToday,
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
      'POST /api/v1/pharmacy/ip-issues': json(
        { id: '0192a000-0000-7000-8000-00000000f9a2', number: 'IPI2601000', totalAmount: 24 },
        201,
      ),
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/ward-indents/${RECORD_ID}`);

    const issue = await screen.findByRole('button', { name: /to the ward \(F9\)/ }, SLOW);
    expect(
      (await screen.findAllByText(/Nothing in stock lasts to the end of tomorrow/, {}, SLOW)).length,
    ).toBeGreaterThan(0);
    expect(issue).toBeEnabled();

    await user.click(issue);
    const ask = await screen.findByRole('alertdialog', { name: 'Issue short-dated stock?' }, SLOW);
    await user.type(within(ask).getByRole('textbox'), 'STAT dose due now; delivery tomorrow');
    await user.click(within(ask).getByRole('button', { name: 'Issue with this reason' }));

    const dialog = await screen.findByRole('dialog', { name: 'Issued to the ward' }, SLOW);
    expect(within(dialog).getByText('Sent short-dated')).toBeInTheDocument();
    const posted = server.requests.find((r) => r.method === 'POST' && r.path === '/api/v1/pharmacy/ip-issues');
    const body = posted?.body as { shortExpiryReason: string; lines: { batchId: string }[] };
    expect(body.shortExpiryReason).toBe('STAT dose due now; delivery tomorrow');
    expect(body.lines.length).toBeGreaterThan(0);
    expect(body.lines.every((l) => l.batchId.endsWith('b0b0'))).toBe(true);
  });
});
