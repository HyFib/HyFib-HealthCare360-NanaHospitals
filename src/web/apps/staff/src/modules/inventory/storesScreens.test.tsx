import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inventory';

// What the pharmacy asked for on the Stores and inventory screens (Nana Hospitals, 30 December 2026).

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => stubBrowserApis());
afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the store overview', SCREEN_TESTS, () => {
  it('shows what expires in 90 days at MRP beside its batches', async () => {
    fakeServer(ANSWERS);
    openScreen('/inventory');
    expect(await screen.findByText('1 batches, ₹84 at MRP', {}, SLOW)).toBeInTheDocument();
  });
});

describe('the stock ledger', SCREEN_TESTS, () => {
  const TOTALS = 'GET /api/v1/inventory/stock/ledger/totals';

  it('totals the values of every movement, and the quantities only for one item', async () => {
    fakeServer(ANSWERS);
    openScreen('/inventory/ledger');
    const total = await screen.findByRole('group', { name: 'Total' }, SLOW);
    expect(within(total).getByText('Total of 3 movements of 2 items')).toBeInTheDocument();
    expect(within(total).getByText('Value in ₹240.00')).toBeInTheDocument();
    expect(within(total).queryByText(/^In /)).toBeNull();
  });

  it("shows one item's quantity in and out", async () => {
    fakeServer({
      ...ANSWERS,
      [TOTALS]: { movements: 2, items: 1, quantityIn: 200, quantityOut: 10, valueIn: 240, valueOut: 12 },
    });
    openScreen('/inventory/ledger');
    const total = await screen.findByRole('group', { name: 'Total' }, SLOW);
    expect(within(total).getByText('In 200')).toBeInTheDocument();
    expect(within(total).getByText('Out 10')).toBeInTheDocument();
  });

  it('downloads the movements the filters match', async () => {
    const server = fakeServer({ ...ANSWERS, 'GET /api/v1/inventory/stock/ledger/export': { status: 'asked' } });
    URL.createObjectURL = vi.fn(() => 'blob:ledger');
    URL.revokeObjectURL = vi.fn();
    openScreen('/inventory/ledger?movement=Sale&from=2026-12-01&to=2026-12-30');
    const button = await screen.findByRole('button', { name: 'Download for Excel' }, SLOW);
    await waitFor(() => expect(button).toBeEnabled(), SLOW);
    await userEvent.setup().click(button);
    await waitFor(() => {
      const asked = server.requests.find((r) => r.url.pathname.endsWith('/ledger/export'));
      expect(asked?.url.searchParams.get('movement')).toBe('Sale');
      expect(asked?.url.searchParams.get('from')).toBe('2026-12-01');
      expect(asked?.url.searchParams.get('to')).toBe('2026-12-30');
    });
  });
});
