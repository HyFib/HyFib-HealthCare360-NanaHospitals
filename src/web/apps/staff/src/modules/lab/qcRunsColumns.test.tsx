import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/lab';
import { RECORD_ID } from '@/test/roleAccessIds';

// A QC lot's runs, whole with the shell, against a fake server. In the lot's panel at a 1280 px window the review button
// covered the Westgard rules, with the review out of view (PC check of 21 Dec 2026): the review now sits under the
// Westgard outcome. jsdom does no layout, so the columns and where each fact is are checked.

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

describe('QC runs columns', SCREEN_TESTS, () => {
  it('puts the review under the Westgard outcome', async () => {
    openScreen(`/lab/qc?lotId=${RECORD_ID}`);
    const table = await screen.findByRole('table', { name: 'QC runs of this lot' }, SLOW);
    expect(await within(table).findByText('Corrective action due', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['Run', 'Value', 'Westgard, review']);
    expect(within(table).getByText('13.4')).toBeInTheDocument();
  });
});
