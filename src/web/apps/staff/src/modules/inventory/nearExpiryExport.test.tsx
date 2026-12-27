import type * as Core from '@hc360/core';
import { saveFile, type AuthUser } from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as EChartModule from '@/lib/EChart';
import { OP_PHARMACY, PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inventory';

// The lists of stock nearing its expiry export as the near-expiry report, run for what the list shows: its store (or all
// pharmacies), its days, and nothing that has already expired.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
  saveFile: vi.fn(),
}));
// The charts draw on a canvas, which jsdom has not.
vi.mock('@/lib/EChart', async (importOriginal) => ({
  ...(await importOriginal<typeof EChartModule>()),
  EChart: () => null,
}));

const EXPORT = '/api/v1/analytics/reports/near-expiry-stock/export';

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  vi.mocked(saveFile).mockClear();
  server = fakeServer({ ...ANSWERS, ...PHARMACY_ANSWERS, [`GET ${EXPORT}`]: {} });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** Picks a format in the export menu and gives the inputs the server was asked for. */
async function exportAs(button: HTMLElement, format: RegExp) {
  const user = userEvent.setup();
  await waitFor(() => expect(button).toBeEnabled(), SLOW);
  await user.click(button);
  await user.click(await screen.findByRole('menuitem', { name: format }, SLOW));
  await waitFor(() => expect(saveFile).toHaveBeenCalled(), SLOW);
  return Object.fromEntries(server.requests.find((r) => r.path === EXPORT)!.url.searchParams);
}

const reader = (...permissions: string[]): AuthUser => ({ ...STAFF_USER, roles: ['Pharmacist'], permissions });

describe('the export of stock nearing its expiry', SCREEN_TESTS, () => {
  it('from the Pharmacy overview: every pharmacy, 90 days, as Excel', async () => {
    openScreen('/pharmacy');
    const heading = await screen.findByRole('heading', { name: 'Expiring soonest' }, SLOW);
    const section = heading.closest('section')!;
    const asked = await exportAs(within(section).getByRole('button', { name: 'Export' }), /Excel workbook/);
    expect(asked).toMatchObject({ format: 'xlsx', days: '90', show: 'notYetExpired', storeType: 'pharmacy' });
    expect(asked).not.toHaveProperty('storeId');
  });

  it('from Inventory reports: the store and the days chosen, as PDF', async () => {
    openScreen(`/inventory/reports?storeId=${OP_PHARMACY.id}&days=30`);
    const asked = await exportAs(await screen.findByRole('button', { name: 'Export' }, SLOW), /PDF/);
    expect(asked).toMatchObject({ format: 'pdf', days: '30', show: 'notYetExpired', storeId: OP_PHARMACY.id });
    expect(asked).not.toHaveProperty('storeType');
  });

  it('is not offered to someone who may not download the stock reports', async () => {
    openScreen('/pharmacy', reader('pharmacy.queue.read'));
    const table = await screen.findByRole('table', { name: 'Expiring soonest' }, SLOW);
    expect(await within(table).findByText('Pantoprazole 40 mg tablet', {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Export' })).not.toBeInTheDocument();
  });

  it('is offered to a pharmacist who may', async () => {
    openScreen('/pharmacy', reader('pharmacy.queue.read', 'analytics.pharmacy.read'));
    expect(await screen.findByRole('button', { name: 'Export' }, SLOW)).toBeInTheDocument();
  });
});
