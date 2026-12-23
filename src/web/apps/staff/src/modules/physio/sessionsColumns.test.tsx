import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/physio';
import { RECORD_ID } from '@/test/roleAccessIds';

// A physiotherapy referral's sessions, whole with the shell, against a fake server. At a 1280 px window the row buttons
// covered the billing column (PC check of 21 Dec 2026): an attended session's billing now sits under its status. jsdom
// does no layout, so the columns and where each fact is are checked.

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

describe('physiotherapy sessions columns', SCREEN_TESTS, () => {
  it("puts an attended session's billing under its status", async () => {
    openScreen(`/physio/referrals/${RECORD_ID}`);
    const table = await screen.findByRole('table', { name: 'Physiotherapy sessions' }, SLOW);
    expect(await within(table).findByText('Flexion 85°, walking with a stick', {}, SLOW)).toBeInTheDocument();
    expect(headingsOf(table)).toEqual(['#', 'When', 'Given', 'Pain', 'Progress note', 'Therapist', 'Status']);
    const rows = within(table).getAllByRole('row');
    expect(within(rows[2]!).getByText('Billing failed')).toBeInTheDocument();
    expect(within(rows[1]!).queryByText(/Billing|billed/)).not.toBeInTheDocument();
  });
});
