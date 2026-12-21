import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/dialysis';

// Dialysis sessions, whole with the shell, against a fake server. At a 1280 px window the Status column covered the
// billing (PC check of 21 Dec 2026): the shift now sits under the date, and the UHID under the patient. jsdom does no
// layout, so the columns and where each fact is are checked.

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

describe('dialysis sessions columns', SCREEN_TESTS, () => {
  it('puts the shift under the date and the UHID under the patient', async () => {
    openScreen('/dialysis/sessions');
    const table = await screen.findByRole('table', { name: 'Dialysis sessions' }, SLOW);
    expect(await within(table).findByText('DS26-01412', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual([
      'Date, shift',
      'Patient',
      'Machine',
      'On / off',
      'Session',
      'Billing',
      'Status',
    ]);
    const row = within(table).getByText('DS26-01412').closest('tr')!;
    expect(within(row).getByText('Morning')).toBeInTheDocument();
    expect(within(row).getByText('Sunil Vasant Deshmukh')).toBeInTheDocument();
    expect(within(row).getByText('NH26000187')).toBeInTheDocument();
  });
});
