import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/front-office';

// Today's visits, whole with the shell, against a fake server. At a 1280 px window the Status column and row buttons
// covered the payer (PC check of 21 Dec 2026): the time of the visit now sits under the token. jsdom does no layout, so
// the columns and where each fact is are checked.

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

describe("today's visits columns", SCREEN_TESTS, () => {
  it('puts the time of the visit under the token', async () => {
    openScreen('/front-office/visits');
    const table = await screen.findByRole('table', { name: 'Visits' }, SLOW);
    expect(await within(table).findByText('GM-012', {}, SLOW)).toBeInTheDocument();
    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Token, time', 'Patient', 'UHID', 'Department', 'Doctor', 'Type', 'Payer', 'Status']);
    const row = within(table).getByText('GM-012').closest('tr')!;
    expect(within(row).getByText(/\d{1,2}:\d{2}/)).toBeInTheDocument();
  });
});
