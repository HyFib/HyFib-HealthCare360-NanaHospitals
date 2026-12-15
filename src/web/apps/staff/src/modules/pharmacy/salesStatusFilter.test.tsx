import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { PharmacySaleListItem } from './api';

// Pharmacy & stores > Invoices and returns: the pharmacy team asked not to filter by Part paid. The Status filter offers
// All, Paid, On credit and Cancelled; a part-paid invoice still shows in the list with its badge, and an old link that
// filters by Part paid opens on All rather than on an option that is no longer there.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const partPaid: PharmacySaleListItem = {
  id: '0192a000-0000-7000-8000-00000000c501',
  invoiceNumber: 'NHPPH260000518',
  type: 'Counter',
  soldAt: new Date().toISOString(),
  storeId: '0192a000-0000-7000-8000-00000000c010',
  patientId: '0192a000-0000-7000-8000-00000000c601',
  customerName: 'Lakshmi Narayanan',
  prescriptionNumber: null,
  netAmount: 1000,
  paidAmount: 600,
  dueAmount: 400,
  returnedAmount: 0,
  status: 'PartiallyPaid',
};

const answers = {
  'GET /api/v1/pharmacy/sales': paged([partPaid]),
  'GET /api/v1/inventory/stores': [],
};

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const listRequests = () =>
  server.requests.filter((request) => request.method === 'GET' && request.path === '/api/v1/pharmacy/sales');

describe('the Status filter on pharmacy invoices and returns', SCREEN_TESTS, () => {
  it('offers no Part paid, and still shows a part-paid invoice with its badge', async () => {
    server = fakeServer(answers);
    openScreen('/pharmacy/sales');

    const status = await screen.findByRole('combobox', { name: 'Status' }, SLOW);
    expect(within(status).getAllByRole('option').map((option) => option.textContent)).toEqual([
      'All',
      'Paid',
      'On credit',
      'Cancelled',
    ]);
    const table = await screen.findByRole('table', { name: 'Pharmacy invoices' }, SLOW);
    expect(await within(table).findByText('NHPPH260000518', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('Part paid')).toBeInTheDocument();
  });

  it('opens an old link that filters by Part paid on All', async () => {
    server = fakeServer(answers);
    openScreen('/pharmacy/sales?status=PartiallyPaid');

    const status = await screen.findByRole('combobox', { name: 'Status' }, SLOW);
    expect(status).toHaveValue('');
    expect(await screen.findByText('NHPPH260000518', {}, SLOW)).toBeInTheDocument();
    expect(listRequests().length).toBeGreaterThan(0);
    for (const request of listRequests()) {
      expect(request.url.searchParams.get('status')).toBeNull();
    }
  });
});
