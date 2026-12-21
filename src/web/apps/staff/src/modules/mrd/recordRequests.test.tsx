import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/mrd';

// Record requests, whole with the shell, against a fake server. Eight columns and the buttons needed some 1,280 px, and at
// a 1280 px window Status and the buttons covered "Copy by" with "Return by" out of view (PC check of 21 Dec 2026). When
// it was asked is under the request, why under who asked, and the return date under the copy's. jsdom does no layout,
// so the columns and where each fact is are checked.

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

describe('record requests columns', SCREEN_TESTS, () => {
  it('keeps the purpose, the time asked and the return date under the columns they belong with', async () => {
    openScreen('/mrd/requests');
    const table = await screen.findByRole('table', { name: 'Record requests' }, SLOW);
    expect(await within(table).findByText('RRQ-26-00041', {}, SLOW)).toBeInTheDocument();

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Request', 'Patient', 'Requested by', 'Copy by', 'Status']);

    const asked = within(table).getByText('RRQ-26-00041').closest('tr')!;
    expect(within(asked).getByText('Dr. Anil Rao · General medicine')).toBeInTheDocument();
    expect(within(asked).getByText('Patient care')).toBeInTheDocument();
    expect(within(asked).getByText(/^\d{2} [A-Z][a-z]{2} \d{4}, /)).toBeInTheDocument();

    const lent = within(table).getByText('RRQ-26-00038').closest('tr')!;
    expect(within(lent).getByText('Insurance claim')).toBeInTheDocument();
    expect(within(lent).getByText(/^Return by \d/)).toBeInTheDocument();
  });
});
