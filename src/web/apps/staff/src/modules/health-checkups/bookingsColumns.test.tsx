import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/health-checkups';

// Today's check-ups, whole with the shell, against a fake server. At a 1280 px window the row buttons covered the
// booking number (PC check of 21 Dec 2026): it now sits under the package, and the time checked in under the stations.
// jsdom does no layout, so the columns and where each fact is are checked.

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

describe("today's check-ups columns", SCREEN_TESTS, () => {
  it('puts the booking number under the package and the time checked in under the stations', async () => {
    openScreen('/health-checkups');
    const table = await screen.findByRole('table', { name: 'Health check-up bookings' }, SLOW);
    expect(await within(table).findByText('HC26-00321', {}, SLOW)).toBeInTheDocument();
    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Patient', 'Package, booking', 'Stations', 'Next station', 'Status']);
    const booked = within(table).getByText('HC26-00321').closest('tr')!;
    expect(within(booked).getByText('Executive health check')).toBeInTheDocument();
    expect(within(booked).queryByText(/^Checked in /)).not.toBeInTheDocument();
    const completed = within(table).getByText('HC26-00309').closest('tr')!;
    expect(within(completed).getByText(/^Checked in /)).toBeInTheDocument();
  });
});
