import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/blood-bank';

// Blood donors and blood units, whole with the shell, against a fake server. At a 1280 px window the Status column
// covered the last column of each (PC check of 21 Dec 2026): the number of donations now sits under the last donation,
// and where a unit is stored under its number. jsdom does no layout, so the columns and where each fact is are checked.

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

describe('blood bank list columns', SCREEN_TESTS, () => {
  it('puts the number of donations under the last donation', async () => {
    openScreen('/blood-bank/donors');
    const table = await screen.findByRole('table', { name: 'Blood donors' }, SLOW);
    expect(await within(table).findByText('BD26-000287', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Donor', 'Name', 'Group', 'Mobile', 'Last donated', 'Status']);
    const row = within(table).getByText('BD26-000287').closest('tr')!;
    expect(within(row).getByText('2 donations')).toBeInTheDocument();
  });

  it('puts where a unit is stored under its number', async () => {
    openScreen('/blood-bank/units');
    const table = await screen.findByRole('table', { name: 'Blood units' }, SLOW);
    expect(await within(table).findByText('NHBB26-00412-PR', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Unit, stored at', 'Component', 'Group', 'Expiry', 'Screening', 'Status']);
    const row = within(table).getByText('NHBB26-00412-PR').closest('tr')!;
    expect(within(row).getByText('Refrigerator 2, shelf B')).toBeInTheDocument();
  });
});
