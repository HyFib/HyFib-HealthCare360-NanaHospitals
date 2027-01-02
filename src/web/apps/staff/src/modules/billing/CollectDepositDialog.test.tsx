import { useSession } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { ReceiptDto } from './api';
import { CollectDepositDialog } from './CollectDepositDialog';

// Nana Hospitals reception, Dec 2026: the advance saved only on Ctrl+Enter. Enter after typing the amount saves it too.

const ACCOUNT = {
  id: '0192a000-0000-7000-8000-000000000801',
  admissionNumber: 'IP26000012',
  patientName: 'Gnana Selvi',
  uhid: 'NH26000091',
  depositBalance: 0,
  version: 1,
};

const RECEIPT = {
  id: '0192a000-0000-7000-8000-000000000802',
  receiptNumber: 'RC26000045',
  purpose: 'Deposit',
  patientId: '0192a000-0000-7000-8000-000000000803',
  uhid: 'NH26000091',
  patientName: 'Gnana Selvi',
  billId: null,
  billNumber: null,
  ipAccountId: ACCOUNT.id,
  amount: 5000,
  source: 'Counter',
  counter: null,
  receivedByName: 'Dr. Meera Iyer',
  receivedAt: '2026-12-18T05:30:00Z',
  notes: null,
  payments: [],
} as unknown as ReceiptDto;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: STAFF_USER,
    locked: false,
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('collecting an IP advance', () => {
  it('saves when Enter is pressed in the amount box, with the surgery estimate for the receipt', async () => {
    const server = fakeServer({
      'GET /api/v1/billing/shifts/current': { id: 'shift-1', status: 'Open', counter: 'Reception', totals: [] },
      [`POST /api/v1/billing/ip-accounts/${ACCOUNT.id}/deposits`]: RECEIPT,
      'GET /api/v1/print/*': {},
    });
    const user = userEvent.setup();
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <Hc360ThemeProvider>
          <CollectDepositDialog account={ACCOUNT} open onClose={() => undefined} />
        </Hc360ThemeProvider>
      </QueryClientProvider>,
    );
    // Reception took advances for surgeries with it empty and missed the cost on the receipt (28 Dec 2026).
    expect(await screen.findByText(/left empty, the receipt shows no surgery cost/)).toBeInTheDocument();
    await user.type(await screen.findByRole('textbox', { name: /^Estimated surgery cost/ }), '400000');
    expect(screen.queryByText(/left empty, the receipt shows no surgery cost/)).not.toBeInTheDocument();
    const amount = await screen.findByRole('textbox', { name: /^Amount/ });
    await user.type(amount, '5000{Enter}');

    expect(await screen.findByText('Advance received')).toBeInTheDocument();
    const posted = server.requests.filter((r) => r.method === 'POST' && r.path.endsWith('/deposits'));
    expect(posted).toHaveLength(1);
    expect(posted[0]?.body).toMatchObject({ payments: [{ mode: 'Cash', amount: 5000 }], surgeryEstimate: 400_000 });
  });
});
