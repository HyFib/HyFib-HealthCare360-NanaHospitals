import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/ot';

// Surgeries, whole with the shell, against a fake server. Ten columns needed some 1,350 px, and at a 1280 px window the
// Status column covered Priority, with the WHO checklist, booking and billing out of view (PC check of 21 Dec 2026). The
// theatre now sits under the time, the side and surgeon under the procedure, and billing under the status. jsdom does
// no layout, so the columns and where each fact is are checked.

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

describe('Surgeries columns', SCREEN_TESTS, () => {
  it('puts the theatre under the time, the side and surgeon under the procedure, and billing under the status', async () => {
    openScreen('/ot/bookings');
    const table = await screen.findByRole('table', { name: 'Surgeries' }, SLOW);
    expect(await within(table).findByText('Total knee replacement', {}, SLOW)).toBeInTheDocument();

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual([
      'When, theatre',
      'Patient',
      'Procedure, surgeon',
      'Priority',
      'WHO checklist',
      'Booking',
      'Status',
    ]);

    const knee = within(table).getAllByRole('row')[2]!;
    expect(within(knee).getByText('OT-2')).toBeInTheDocument();
    expect(within(knee).getByLabelText('Operative side: right')).toBeInTheDocument();
    expect(within(knee).getByText('Dr. Meera Iyer')).toBeInTheDocument();
    expect(within(knee).getByText('OT26-00869')).toBeInTheDocument();
    expect(within(knee).getByText('Not billed yet')).toBeInTheDocument();
  });
});
