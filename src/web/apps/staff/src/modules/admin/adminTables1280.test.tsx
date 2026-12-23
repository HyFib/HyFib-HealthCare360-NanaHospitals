import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/admin';

// AI usage and Simulator records, whole with the shell, against a fake server. At a 1280 px window each table was wider
// than its box, and its last columns were out of view (PC check of 21 Dec 2026). jsdom does no layout, so the columns
// and where each fact is are checked. The past alerts on System health are checked in alertIncidents.test.tsx.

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

describe('administration tables at a 1280 px window', SCREEN_TESTS, () => {
  it('says under what an AI call was for that it was for a patient, in a column fewer', async () => {
    openScreen('/admin/ai');
    const table = await screen.findByRole('table', { name: 'AI usage' }, SLOW);
    expect(await within(table).findAllByText('Succeeded', {}, SLOW)).not.toHaveLength(0);
    expect(headingsOf(table)).toEqual(['When', 'Person', 'What for', 'Service', 'Tokens in / out', 'Took', 'Result']);

    const [forPatient, other] = within(table).getAllByRole('row').slice(1);
    expect(within(forPatient!).getByText('For a patient')).toBeInTheDocument();
    expect(within(other!).queryByText('For a patient')).toBeNull();
  });

  it('lists the newest simulator records one under another, with no column wider than it needs', async () => {
    openScreen('/admin/simulator-records');
    const table = await screen.findByRole('table', { name: 'Records made by simulators' }, SLOW);
    const row = (await within(table).findByText('Online payments the payment simulator took', {}, SLOW)).closest('tr')!;
    expect(headingsOf(table)).toEqual(['Records', 'Severity', 'Found', 'Still open', 'Made', 'Newest']);
    for (const reference of ['NHRC260000101', 'NHRC260000102', 'NHRC260000103']) {
      expect(within(row).getByText(reference)).toBeInTheDocument();
    }

    const widths = Object.fromEntries(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => [cell.textContent, cell.style.width]),
    );
    // The kind of record takes what the others leave: 600 px of widths and six cells' padding leave it some 276 px at
    // a 1280 px window.
    expect(widths).toEqual({
      Records: '',
      Severity: '90px',
      Found: '110px',
      'Still open': '100px',
      Made: '170px',
      Newest: '130px',
    });
  });
});
