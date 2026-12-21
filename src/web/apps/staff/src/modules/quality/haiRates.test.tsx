import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { HAI_RATES_NOTE } from '@/modules/quality/HaiSurveillance';
import { ANSWERS } from '@/test/roleAccess/quality';

// HAI rates by month, whole with the shell, against a fake server. A heading is never cut, and with what each rate is per
// in them the headings alone took some 1,100 px: at a 1280 px window "To review" was out of view (PC check of 21 Dec
// 2026). The headings now name the rate, and the note above the table says what each is per.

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

describe('HAI rates columns', SCREEN_TESTS, () => {
  it('names each rate in a short heading, and says above the table what each is per', async () => {
    openScreen('/quality/hai');
    const table = await screen.findByRole('table', { name: 'HAI rates by month' }, SLOW);
    expect(await within(table).findAllByText('8.33 (1 / 120)', {}, SLOW)).toHaveLength(1);

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent)
      .filter(Boolean);
    expect(headings).toEqual(['Month', 'CLABSI', 'CAUTI', 'VAP', 'SSI', 'Device use', 'To review']);
    expect(screen.getByText(HAI_RATES_NOTE)).toBeInTheDocument();
    expect(HAI_RATES_NOTE).toMatch(
      /per 1,000 central-line, urinary-catheter and ventilator days, SSI per 100 operations/,
    );
  });
});
