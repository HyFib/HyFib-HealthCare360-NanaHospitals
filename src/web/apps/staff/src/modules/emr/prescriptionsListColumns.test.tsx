import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { CLINICAL_ANSWERS, ENCOUNTER_ID } from '@/test/accessibility/fixtures/clinical';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';

// The consultation's prescriptions, whole with the shell, against a fake server. In the encounter's panel at a 1280 px
// window the Status column covered the doctor, with the setting out of view (PC check of 21 Dec 2026): the date and the
// setting now sit under the prescription number. jsdom does no layout, so the columns and where each fact is are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer(CLINICAL_ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('prescriptions list columns', SCREEN_TESTS, () => {
  it('puts the date and the setting under the prescription number', async () => {
    openScreen(`/emr/encounters/${ENCOUNTER_ID}`);
    const table = await screen.findByRole('table', { name: 'Prescriptions' }, SLOW);
    expect(await within(table).findByText('RX2600309', {}, SLOW)).toBeInTheDocument();
    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Prescription, date', 'Medicines', 'Doctor', 'Status']);
    const row = within(table).getByText('RX2600309').closest('tr')!;
    expect(within(row).getByText(/· OP$/)).toBeInTheDocument();
    expect(within(row).getByText('Ondem 4 (ondansetron 4 mg)')).toBeInTheDocument();
    expect(within(row).getByText('Dr. Meera Iyer')).toBeInTheDocument();
  });
});
