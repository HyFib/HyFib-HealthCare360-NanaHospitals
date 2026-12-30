import type * as Core from '@hc360/core';
import { screen } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inventory';

// What the pharmacy asked for on the Stores and inventory screens (Nana Hospitals, 30 December 2026).

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => stubBrowserApis());
afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the store overview', SCREEN_TESTS, () => {
  it('shows what expires in 90 days at MRP beside its batches', async () => {
    fakeServer(ANSWERS);
    openScreen('/inventory');
    expect(await screen.findByText('1 batches, ₹84 at MRP', {}, SLOW)).toBeInTheDocument();
  });
});
