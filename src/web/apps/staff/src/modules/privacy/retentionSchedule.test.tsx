import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/privacy';

// The retention schedule, whole with the shell, against a fake server. With "After that" as a column of its own the
// table needed some 1,200 px, and at a 1280 px window Change, kept in view at the right edge, covered "Why" and "Last
// clean-up" (PC check of round 5, 20 Dec 2026). What happens after the period is now under it. jsdom does no layout, so
// the columns and the narrowest the table may get are checked.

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

describe('retention schedule columns', SCREEN_TESTS, () => {
  it('shows what happens after the period under it, and fits the 950 px or so it has at a 1280 px window', async () => {
    openScreen('/privacy/retention');
    const table = await screen.findByRole('table', { name: 'Retention schedule' }, SLOW);

    const headings = within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent);
    expect(headings).toEqual(['What', 'Kept for, then', 'Why', 'Last clean-up', 'Change']);

    const messages = within(table).getByText('Message log').closest('tr')!;
    expect(within(messages).getByText('Deleted automatically')).toBeInTheDocument();

    // 200 + 140 + 110 px of widths, Why's 96 and five cells' padding (5 × 16), with What taking 30%.
    expect(table.style.getPropertyValue('--hc360-plain-min-width')).toBe('895px');
  });
});
