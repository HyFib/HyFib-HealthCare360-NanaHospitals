import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type * as BillingApi from './api';
import { billingApi, type RefundDto } from './api';
import type * as Hooks from './hooks';
import { PayRefundDialog } from './RefundDialogs';
import type * as Payout from './refundPayout';
import { refundPayoutChoices, type RefundPayoutWays } from './refundPayout';

// The server, the printer and the toasts are outside the test; how the dialog offers the ways back is what is tested.
const readWays = vi.hoisted(() => vi.fn());
vi.mock('./refundPayout', async (importOriginal) => {
  const actual = await importOriginal<typeof Payout>();
  return {
    ...actual,
    refundPayoutWaysQuery: (refundId: string) => ({
      queryKey: ['billing', 'refunds', refundId, 'payout-ways'],
      queryFn: () => readWays(refundId),
    }),
  };
});
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof BillingApi>();
  return { ...actual, billingApi: { ...actual.billingApi, payRefund: vi.fn() } };
});
vi.mock('./hooks', async (importOriginal) => ({
  ...(await importOriginal<typeof Hooks>()),
  useBillingPrint: () => ({ printRefund: vi.fn() }),
  useRefreshBilling: () => vi.fn(),
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const bank = [
  { mode: 'NetBanking', left: null, covers: true },
  { mode: 'Cheque', left: null, covers: true },
] as const;

const ways = (
  amount: number,
  cameIn: RefundPayoutWays['ways'],
  preferred: RefundPayoutWays['preferred'],
  stay = false,
): RefundPayoutWays => ({
  refundId: 'rf-1',
  amount,
  stay,
  ways: [...cameIn, ...bank],
  preferred,
});

const refund = (amount: number): RefundDto => ({
  id: 'rf-1',
  refundNumber: 'NHRF260000042',
  purpose: 'Bill',
  patientId: 'pt-1',
  uhid: 'NH26000123',
  patientName: 'Asha Devi',
  billId: 'bill-1',
  ipAccountId: null,
  amount,
  reason: 'Bill cancelled: test not done',
  status: 'Approved',
  requestedByName: 'Priya Kulkarni',
  requestedAt: '2026-11-01T10:00:00Z',
  decidedBy: 'u-2',
  decidedAt: '2026-11-01T11:00:00Z',
  decisionRemarks: null,
  mode: null,
  reference: null,
  paidAt: null,
  advanceId: null,
});

function renderIn(ui: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <FluentProvider theme={webLightTheme}>
      <QueryClientProvider client={client}>{ui}</QueryClientProvider>
    </FluentProvider>,
  );
}

describe('refundPayoutChoices', () => {
  it('offers a way that cannot take the whole refund only as what it can take', () => {
    const choices = refundPayoutChoices(
      ways(
        1_000,
        [
          { mode: 'Card', left: 800, covers: false },
          { mode: 'Upi', left: 200, covers: false },
        ],
        'NetBanking',
      ),
    );

    expect(choices.options.map((o) => [o.mode, o.disabled])).toEqual([
      ['Card', true],
      ['Upi', true],
      ['NetBanking', false],
      ['Cheque', false],
    ]);
    expect(choices.options[0]?.label).toMatch(/only ₹800/);
    expect(choices.preferred).toBe('NetBanking');
    expect(choices.cameIn).toBe('Card + UPI');
  });

  it('offers first the way the server says holds all of it', () => {
    const choices = refundPayoutChoices(ways(500, [{ mode: 'Cash', left: 5_000, covers: true }], 'Cash', true));

    expect(choices.preferred).toBe('Cash');
    expect(choices.options.every((o) => !o.disabled)).toBe(true);
  });
});

describe('PayRefundDialog', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(billingApi.payRefund).mockResolvedValue(undefined as never);
  });

  it('offers the card a bill was paid by, never cash, and pays the refund back to it', async () => {
    const user = userEvent.setup();
    readWays.mockResolvedValue(ways(800, [{ mode: 'Card', left: 800, covers: true }], 'Card'));
    renderIn(<PayRefundDialog refund={refund(800)} onClose={vi.fn()} />);

    const way = await screen.findByRole('combobox', { name: /How is the money returned/ });
    expect(way).toHaveValue('Card');
    expect(
      within(way)
        .getAllByRole('option')
        .map((o) => o.textContent),
    ).toEqual(['Card reversal', 'Bank transfer (NEFT/IMPS)', 'Cheque']);
    expect(screen.getByText(/It was paid by Card: it goes back the same way/)).toBeInTheDocument();
    expect(readWays).toHaveBeenCalledWith('rf-1');

    await user.type(screen.getByRole('textbox', { name: /Reversal, transfer or cheque reference/ }), 'RRN612345678');
    await user.click(screen.getByRole('button', { name: /Mark as paid/ }));

    expect(billingApi.payRefund).toHaveBeenCalledWith('rf-1', 'Card', 'RRN612345678', expect.anything());
  });

  it('chooses a bank transfer when no single way the money came in holds the refund', async () => {
    readWays.mockResolvedValue(
      ways(
        1_000,
        [
          { mode: 'Card', left: 800, covers: false },
          { mode: 'Upi', left: 200, covers: false },
        ],
        'NetBanking',
      ),
    );
    renderIn(<PayRefundDialog refund={refund(1_000)} onClose={vi.fn()} />);

    const way = await screen.findByRole('combobox', { name: /How is the money returned/ });
    expect(way).toHaveValue('NetBanking');
    expect(within(way).getByRole('option', { name: /Card reversal/ })).toBeDisabled();
    expect(screen.getByText(/no single way holds all of it/)).toBeInTheDocument();
  });
});
