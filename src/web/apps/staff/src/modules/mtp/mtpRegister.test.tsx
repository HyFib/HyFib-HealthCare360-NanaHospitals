import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/mtp';

// The MTP admission register (Form III), whole with the shell, against a fake server. Ten columns needed some 1,320 px,
// and at a 1280 px window the doctors and the remarks were past the edge (PC check of 21 Dec 2026). Every entry is still
// shown, under the column it belongs with. jsdom does no layout, so the columns and where each fact is are checked.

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

describe('MTP register columns', SCREEN_TESTS, () => {
  it('shows every entry of Form III in six columns', async () => {
    openScreen('/mtp/register');
    const table = await screen.findByRole('table', { name: 'MTP admission register' }, SLOW);
    expect(await within(table).findByText('MTP26-00013', {}, SLOW)).toBeInTheDocument();

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Serial no.', 'Woman', 'Pregnancy', 'Terminated', 'Doctors', 'Remarks']);

    const done = within(table).getByText('MTP26-00013').closest('tr')!;
    expect(within(done).getByText('4, Lake View Road, Madurai 625002')).toBeInTheDocument();
    expect(within(done).getByText('8 weeks')).toBeInTheDocument();
    expect(within(done).getByText('Failure of a contraceptive device or method')).toBeInTheDocument();
    expect(within(done).getByText('Medical method of abortion')).toBeInTheDocument();
    expect(within(done).getByText(/^Discharged .* · Complete; discharged well$/)).toBeInTheDocument();
    expect(within(done).getByText('Opinion: Dr. Kavitha Raman (TNMC 45120)')).toBeInTheDocument();
    expect(within(done).getByText('Performed: Dr. Kavitha Raman')).toBeInTheDocument();

    const waiting = within(table).getByText('MTP26-00014').closest('tr')!;
    expect(within(waiting).getByText('Not yet done')).toBeInTheDocument();
    expect(within(waiting).getByText('Pregnancy caused by rape · Minor')).toBeInTheDocument();
    expect(within(waiting).queryByText(/^Performed:/)).toBeNull();
  });
});
