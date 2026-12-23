import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/setup';

// Doctors and clinical staff, whole with the shell, against a fake server. At a 1280 px window the Status column covered
// the booking badges (PC check of 21 Dec 2026): the code now sits under the name. jsdom does no layout, so the columns
// and where each fact is are checked.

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

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent)
    .filter(Boolean);

describe('doctors and clinical staff columns', SCREEN_TESTS, () => {
  it('puts the code under the name, before the qualification', async () => {
    openScreen('/setup/practitioners');
    const table = await screen.findByRole('table', { name: 'Doctors and clinical staff' }, SLOW);
    expect(await within(table).findByText('D001', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual([
      'Name, code',
      'Role',
      'Department',
      'Fee (new / follow-up)',
      'Booking',
      'Status',
    ]);
    const row = within(table).getByText('D001').closest('tr')!;
    expect(within(row).getByText('Dr. Meera Iyer')).toBeInTheDocument();
    expect(within(row).getByText(/· MBBS, MD/)).toBeInTheDocument();
  });
});
