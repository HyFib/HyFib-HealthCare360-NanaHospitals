import { useSession } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { BILLING_ANSWERS, DRAFT } from '@/test/accessibility/fixtures/billing';
import { fakeServer, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { BillDetail } from './api';
import { BillTotalsCard } from './BillTotalsCard';
import { CollectPaymentDialog } from './CollectPaymentDialog';
import type * as Print from './print';

// Nana Hospitals reception, 28 Dec 2026: every OP bill was collected as soon as it was finalised, so each printed "Full
// paid" and nobody found how to print one on hold.

const sendToPrinter = vi.hoisted(() => vi.fn(() => Promise.resolve()));
vi.mock('./print', async (importOriginal) => ({ ...(await importOriginal<typeof Print>()), sendToPrinter }));

const UNPAID: BillDetail = {
  ...DRAFT,
  status: 'Finalized',
  billNumber: 'NHOB26000123',
  opKind: 'Consultation',
  finalizedAt: DRAFT.createdAt,
};

function show(bill: BillDetail) {
  const server = fakeServer(BILLING_ANSWERS);
  const onClose = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Hc360ThemeProvider>
        <CollectPaymentDialog bill={bill} open onClose={onClose} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
  return { server, onClose };
}

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  sendToPrinter.mockClear();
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

describe('an OP bill the patient pays later', () => {
  it('prints on hold from Collect payment, with no payment recorded', async () => {
    const user = userEvent.setup();
    const { server, onClose } = show(UNPAID);

    await user.click(await screen.findByRole('button', { name: 'Hold and print bill' }));

    expect(onClose).toHaveBeenCalled();
    await waitFor(() => expect(sendToPrinter).toHaveBeenCalledTimes(1));
    const [html, format] = sendToPrinter.mock.calls[0] as unknown as [string, string];
    expect(format).toBe('Receipt80');
    expect(html).toContain('<td>Pay mode</td><td class="right">Hold</td>');
    expect(server.requests.filter((request) => request.method === 'POST')).toHaveLength(0);
  });

  it('keeps an amount already typed: it is collected or cleared first', async () => {
    const user = userEvent.setup();
    show(UNPAID);

    const amount = await screen.findByRole('textbox', { name: /^Amount/ });
    await user.clear(amount);
    await user.type(amount, '300');

    expect(screen.getByRole('button', { name: 'Hold and print bill' })).toBeDisabled();
  });

  it('is not offered on the bill of a stay or of an insurer, which print no pay mode', async () => {
    show({ ...UNPAID, type: 'InPatient' });

    expect(await screen.findByRole('button', { name: 'Not now' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Hold and print bill' })).not.toBeInTheDocument();
  });

  it('says beside the totals what the bill prints: Hold while any of it is due, then Full paid', () => {
    const { rerender } = render(<BillTotalsCard bill={UNPAID} />, { wrapper: Hc360ThemeProvider });
    expect(screen.getByText('Pay mode on the bill').closest('div')).toHaveTextContent('Hold');

    rerender(<BillTotalsCard bill={{ ...UNPAID, status: 'Paid', paidAmount: UNPAID.netAmount, dueAmount: 0 }} />);
    expect(screen.getByText('Pay mode on the bill').closest('div')).toHaveTextContent('Full paid');
  });
});
