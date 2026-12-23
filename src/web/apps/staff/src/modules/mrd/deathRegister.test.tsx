import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/births-deaths';

// The month's death register, whole with the shell, against a fake server. At a 1280 px window its columns needed more
// than the register had, and the Status column, kept in view at the right edge, covered "Report by" (PC check of round
// 5, 20 Dec 2026). As on Births, the manner and the certifying doctor are under the cause, and the day reported under
// the registration number. jsdom does no layout, so the columns and where each fact is are checked.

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

describe('death register columns', SCREEN_TESTS, () => {
  it('keeps to the columns Births has, with the manner, certifier and day reported under others', async () => {
    openScreen('/mrd/deaths');
    const table = await screen.findByRole('table', { name: 'Death register' }, SLOW);
    expect(await within(table).findByText('D26-00016', {}, SLOW)).toBeInTheDocument();

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Serial no.', 'Deceased', 'Underlying cause', 'Report by', 'Registration no.', 'Status']);

    const reported = within(table).getAllByRole('row')[1]!;
    expect(within(reported).getByText('Chronic kidney disease, stage 5')).toBeInTheDocument();
    expect(within(reported).getByText('Natural')).toBeInTheDocument();
    expect(within(reported).getByText('Certified by Dr. Anil Rao')).toBeInTheDocument();
    expect(within(reported).getByText('D-2026-33-00610')).toBeInTheDocument();
    expect(within(reported).getByText(/^Reported /)).toBeInTheDocument();
  });
});
