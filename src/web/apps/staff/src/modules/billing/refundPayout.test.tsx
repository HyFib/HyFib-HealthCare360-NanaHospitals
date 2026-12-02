import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type * as BillingApi from './api';
import { billingApi, type ReceiptListItem, type RefundDto } from './api';
import type * as Hooks from './hooks';
import { PayRefundDialog } from './RefundDialogs';
import { refundPayoutChoices, refundReceiptFilters } from './refundPayout';

// The server, the printer and the toasts are outside the test; how the dialog offers the ways back is what is tested.
const listReceipts = vi.hoisted(() => vi.fn());
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof BillingApi>();
  return {
    ...actual,
    billingQueries: {
      ...actual.billingQueries,
      receipts: (filters: unknown) => ({
        queryKey: ['billing', 'receipts', filters],
        queryFn: () => listReceipts(filters),
      }),
    },
    billingApi: { ...actual.billingApi, payRefund: vi.fn() },
  };
});
vi.mock('./hooks', async (importOriginal) => ({
  ...(await importOriginal<typeof Hooks>()),
  useBillingPrint: () => ({ printRefund: vi.fn() }),
  useRefreshBilling: () => vi.fn(),
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const receipt = (modes: string, amount: number, reversedAmount = 0): ReceiptListItem => ({
  id: crypto.randomUUID(),
  receiptNumber: 'NHRC260001342',
  purpose: 'BillPayment',
  patientId: 'pt-1',
  uhid: 'NH26000123',
  patientName: 'Asha Devi',
  billId: 'bill-1',
  amount,
  modes,
  counter: 'OP counter 1',
  receivedByName: 'Priya Kulkarni',
  receivedAt: '2026-11-01T09:30:00Z',
  reversedAmount,
});

const refund = (
  purpose: RefundDto['purpose'],
  ids: Partial<Pick<RefundDto, 'billId' | 'ipAccountId' | 'advanceId'>>,
): RefundDto => ({
  id: 'rf-1',
  refundNumber: 'NHRF260000042',
  purpose,
  patientId: 'pt-1',
  uhid: 'NH26000123',
  patientName: 'Asha Devi',
  billId: ids.billId ?? null,
  ipAccountId: ids.ipAccountId ?? null,
  amount: 800,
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
  advanceId: ids.advanceId ?? null,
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
  it('offers the ways the money came in, most of it first, then the patient’s bank, and never cash for a card', () => {
    const choices = refundPayoutChoices(refund('Bill', { billId: 'bill-1' }), [
      receipt('Card', 800),
      receipt('Upi', 200),
    ]);

    expect(choices.modes).toEqual(['Card', 'Upi', 'NetBanking', 'Cheque']);
    expect(choices.preferred).toBe('Card');
    expect(choices.cameIn).toBe('Card + UPI');
  });

  it('leaves out money that never arrived and, on a stay, the stay’s advance adjusted on its bills', () => {
    const choices = refundPayoutChoices(refund('Deposit', { ipAccountId: 'ip-1' }), [
      receipt('Cash', 5_000),
      receipt('Cheque', 10_000, 10_000),
      receipt('Advance', 4_000),
    ]);

    expect(choices.modes).toEqual(['Cash', 'NetBanking', 'Cheque']);
  });

  it('returns a patient advance online, and an out-patient bill paid from one the same way', () => {
    expect(refundPayoutChoices(refund('Advance', { advanceId: 'adv-1' }), []).preferred).toBe('PaymentGateway');
    expect(refundPayoutChoices(refund('Bill', { billId: 'bill-1' }), [receipt('Advance', 600)]).modes).toEqual([
      'PaymentGateway',
      'NetBanking',
      'Cheque',
    ]);
    expect(refundReceiptFilters(refund('Advance', { advanceId: 'adv-1' }))).toBeNull();
  });

  it('offers a bank transfer first when nothing came in a way that can be reversed', () => {
    const choices = refundPayoutChoices(refund('Bill', { billId: 'bill-1' }), [receipt('Cheque', 800)]);

    expect(choices.preferred).toBe('NetBanking');
  });
});

describe('PayRefundDialog', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(billingApi.payRefund).mockResolvedValue(undefined as never);
  });

  it('offers the card a bill was paid by, never cash, and pays the refund back to it', async () => {
    const user = userEvent.setup();
    listReceipts.mockResolvedValue({ items: [receipt('Card', 800)], page: 1, pageSize: 100, totalCount: 1 });
    renderIn(<PayRefundDialog refund={refund('Bill', { billId: 'bill-1' })} onClose={vi.fn()} />);

    const way = await screen.findByRole('combobox', { name: /How is the money returned/ });
    expect(way).toHaveValue('Card');
    expect(
      within(way)
        .getAllByRole('option')
        .map((o) => o.textContent),
    ).toEqual(['Card reversal', 'Bank transfer (NEFT/IMPS)', 'Cheque']);
    expect(screen.getByText(/It was paid by Card: it goes back the same way/)).toBeInTheDocument();
    expect(listReceipts).toHaveBeenCalledWith({ billId: 'bill-1', pageSize: 100 });

    await user.type(screen.getByRole('textbox', { name: /Reversal, transfer or cheque reference/ }), 'RRN612345678');
    await user.click(screen.getByRole('button', { name: /Mark as paid/ }));

    expect(billingApi.payRefund).toHaveBeenCalledWith('rf-1', 'Card', 'RRN612345678', expect.anything());
  });

  it('pays a patient advance back online without asking how it was paid', async () => {
    renderIn(<PayRefundDialog refund={refund('Advance', { advanceId: 'adv-1' })} onClose={vi.fn()} />);

    expect(await screen.findByRole('combobox', { name: /How is the money returned/ })).toHaveValue('PaymentGateway');
    expect(listReceipts).not.toHaveBeenCalled();
  });
});
