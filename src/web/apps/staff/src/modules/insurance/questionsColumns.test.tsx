import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/insurance';

// The insurance desk's questions from insurers, whole with the shell, against a fake server. In its narrow card at a
// 1280 px window the Status column covered the time submitted (PC check of 21 Dec 2026): the insurer now sits under the
// patient, and the time under the amount. jsdom does no layout, so the columns and where each fact is are checked.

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

describe('questions from insurers columns', SCREEN_TESTS, () => {
  it('puts the insurer under the patient and the time submitted under the amount', async () => {
    openScreen('/insurance');
    const table = await screen.findByRole('table', { name: 'Pre-authorisations with a query' }, SLOW);
    expect(await within(table).findByText('Medi Assist TPA', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Patient, insurer', 'Requested', 'Status']);
    expect(within(table).getByText('Ravi Shankar')).toBeInTheDocument();
    expect(within(table).getByText(/^Submitted /)).toBeInTheDocument();
  });
});
