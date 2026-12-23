import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/canteen';

// The canteen menu, whole with the shell, against a fake server. At a 1280 px window the row buttons covered "On menu"
// (PC check of 21 Dec 2026): the HSN/SAC code is now under the GST rate it goes with. jsdom does no layout, so the
// columns and where the code now is are checked.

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

describe('canteen menu at a 1280 px window', SCREEN_TESTS, () => {
  it('shows the HSN/SAC code under the GST rate, the default one when an item has none', async () => {
    openScreen('/canteen/menu');
    const table = await screen.findByRole('table', { name: 'Menu items' }, SLOW);
    const water = (await within(table).findByText('Packaged drinking water 1 L', {}, SLOW)).closest('tr')!;
    expect(
      within(table)
        .getAllByRole('columnheader')
        .map((cell) => cell.textContent)
        .filter(Boolean),
    ).toEqual(['Item', 'Category', 'Price', 'GST, HSN/SAC', 'Stock', 'On menu']);
    expect(within(water).getByText('220190')).toBeInTheDocument();
    const chai = within(table).getByText('Masala chai').closest('tr')!;
    expect(within(chai).getByText('996333 (default)')).toBeInTheDocument();
  });
});
