import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/doctor-fees';

// Doctor payouts, whole with the shell, against a fake server. At a 1280 px window the pinned Status covered "Paid"
// (PC check of 21 Dec 2026): the payout number is now as wide as it is, never cut, and the status no wider than its
// badge. jsdom does no layout, so the widths given are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer(ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('doctor payouts at a 1280 px window', SCREEN_TESTS, () => {
  it('gives the payout number no fixed width and the status 130 px, widened only for its badge', async () => {
    openScreen('/doctor-fees/payouts');
    const table = await screen.findByRole('table', { name: 'Doctor payouts' }, SLOW);
    expect(await within(table).findByText('DFP2600031', {}, SLOW)).toBeInTheDocument();
    const widths = Object.fromEntries(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => [cell.textContent, cell.style.width]),
    );
    expect(widths.Payout).toBe('');
    expect(widths.Status).toBe('130px');
    expect(Object.keys(widths)).toEqual(['Payout', 'Doctor', 'Period', 'Fees', 'TDS', 'Net', 'Paid', 'Status']);
  });
});
