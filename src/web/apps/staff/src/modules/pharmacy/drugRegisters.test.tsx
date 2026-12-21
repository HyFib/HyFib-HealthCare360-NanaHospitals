import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as INVENTORY } from '@/test/roleAccess/inventory';
import { ANSWERS } from '@/test/roleAccess/pharmacy';

// The drug registers, whole with the shell, against a fake server. At a 1280 px window the controlled-drug register
// needed more than it had, and "Recorded by" was out of view past its edge (PC check of round 5, 20 Dec 2026). The
// movement and who recorded it are now under the date and time, and on the Schedule H tab the prescription number is
// under the prescriber and the batch under the drug. jsdom does no layout, so the columns and where each fact is are
// checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer({ ...PHARMACY_ANSWERS, ...INVENTORY, ...ANSWERS });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const headings = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent);

describe('drug register columns', SCREEN_TESTS, () => {
  it('shows the movement and who recorded it under the date on the controlled-drug register', async () => {
    openScreen('/pharmacy/registers');
    const table = await screen.findByRole('table', { name: 'Controlled-drug register' }, SLOW);
    expect(await within(table).findByText('PS2600812', {}, SLOW)).toBeInTheDocument();

    expect(headings(table)).toEqual([
      'Date and time',
      'Drug',
      'In',
      'Out',
      'Balance',
      'Patient',
      'Prescriber',
      'Document',
    ]);
    const sale = within(table).getByText('PS2600812').closest('tr')!;
    expect(within(sale).getByText('Counter sale · by Suresh Patil')).toBeInTheDocument();
  });

  it('shows the prescription under the prescriber and the batch under the drug on the Schedule H register', async () => {
    openScreen('/pharmacy/registers?tab=schedule-h');
    const table = await screen.findByRole('table', { name: 'Schedule H register' }, SLOW);
    expect(await within(table).findByText('PS2600873', {}, SLOW)).toBeInTheDocument();

    expect(headings(table)).toEqual(['Date and time', 'Document', 'Patient', 'Prescriber', 'Drug', 'Qty']);
    expect(within(table).getByText('Rx RX2600311')).toBeInTheDocument();
    expect(within(table).getByText('Batch PTZ2502')).toBeInTheDocument();
  });
});
