import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { ApiError, formatInr } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type * as Documents from '@/lib/documents';
import type * as IpApi from './ipApi';
import { ipApi, type IpAccountDetail, type ProvisionalBillPreview, type ProvisionalBillSummary } from './ipApi';
import { ProvisionalBillPanel } from './ProvisionalBillPanel';

// The server, the printer and the toasts are outside the test; what is tested is what the desk sees and asks for.
const readPreview = vi.hoisted(() => vi.fn());
const readSent = vi.hoisted(() => vi.fn());
vi.mock('./ipApi', async (importOriginal) => {
  const actual = await importOriginal<typeof IpApi>();
  return {
    ...actual,
    ipQueries: {
      ...actual.ipQueries,
      provisionalBill: (id: string, purpose: string) => ({
        queryKey: ['billing', 'ip', 'account', id, 'provisional-bill', purpose],
        queryFn: () => readPreview(id, purpose),
      }),
      provisionalBills: (id: string) => ({
        queryKey: ['billing', 'ip', 'account', id, 'provisional-bills'],
        queryFn: () => readSent(id),
      }),
    },
    ipApi: { ...actual.ipApi, recordProvisionalBill: vi.fn() },
  };
});
const print = vi.hoisted(() => ({ mutate: vi.fn(), isPending: false }));
const downloadPdf = vi.hoisted(() => ({ mutate: vi.fn(), isPending: false }));
vi.mock('@/lib/documents', async (importOriginal) => ({
  ...(await importOriginal<typeof Documents>()),
  useServerDocuments: () => ({ print, downloadPdf }),
}));
// One template and one copy: the print offers no choice.
vi.mock('@/lib/api', () => ({
  api: {
    get: vi.fn(async () => ({
      documentType: 'bill.provisional',
      name: 'IP provisional bills',
      variants: [{ id: 'v1', name: 'Standard', documentType: 'bill', isDefault: true, forThisFacility: false }],
      copies: [],
      registered: false,
    })),
  },
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
const allowed = vi.hoisted(() => ({ permissions: ['billing.ip.manage'] as string[] }));
vi.mock('@/lib/permissions', () => ({
  usePermission: (asked: string | string[]) =>
    (Array.isArray(asked) ? asked : [asked]).some((p) => allowed.permissions.includes(p)),
}));

const PATH = '/api/v1/billing/ip-accounts/account-1/provisional-bill';

function account(patch: Partial<IpAccountDetail> = {}): IpAccountDetail {
  return {
    id: 'account-1',
    admissionNumber: 'NH-IP-1',
    status: 'DischargeInitiated',
    payerType: 'Insurance',
    ...patch,
  } as IpAccountDetail;
}

/** A stay of ₹21,950 so far, ₹900 of it the insurer's non-payable kit, ₹12,000 approved on pre-auth PA-123. */
function preview(patch: Partial<ProvisionalBillPreview> = {}): ProvisionalBillPreview {
  return {
    sequence: 2,
    purpose: 'FinalAuthorisation',
    asAt: '2026-12-10T09:30:00+05:30',
    stay: { admissionNumber: 'NH-IP-1' },
    cover: {
      payer: 'Star Health',
      tpa: 'MediAssist',
      coPayPercent: 10,
      preAuth: { id: 'pa-1', number: 'PA-123', approvedSoFar: 12_000 },
    },
    lines: [{ nonPayableReason: null }, { nonPayableReason: 'IRDAI list I: admission kit' }],
    heads: [
      head('TheatreAndProcedure', 'Theatre and procedure', 21_050, 0),
      head('Consumables', 'Consumables', 900, 900),
      head('Medicines', 'Medicines', 0, 0),
    ],
    totals: {
      netAmount: 21_950,
      netCharges: 21_950,
      nonPayable: 900,
      presented: 21_050,
      approvedSoFar: 12_000,
      furtherRequested: 9_050,
    },
    patientShare: { nonPayable: 900, coPayPercent: 10, coPay: 2_105, estimated: 3_005, depositHeld: 0, balance: 3_005 },
    earlier: [],
    ...patch,
  };
}

function head(id: string, name: string, net: number, nonPayable: number) {
  return {
    head: id,
    name,
    roomPricing: '',
    charges: net,
    discount: 0,
    tax: 0,
    net,
    nonPayable,
    presented: net - nonPayable,
  };
}

function sentBill(patch: Partial<ProvisionalBillSummary> = {}): ProvisionalBillSummary {
  return {
    id: 'pb-1',
    number: 'NH-IP-1/PB/1',
    sequence: 1,
    purpose: 'Enhancement',
    asAt: '2026-12-08T11:00:00+05:30',
    netCharges: 15_000,
    nonPayable: 900,
    presented: 14_100,
    approvedSoFar: 12_000,
    furtherRequested: 2_100,
    fileId: 'file-1',
    fileName: 'provisional-bill-NH-IP-1-PB-1.pdf',
    recordedBy: null,
    ...patch,
  };
}

function renderPanel(detail: IpAccountDetail = account()) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <FluentProvider theme={webLightTheme}>
      <QueryClientProvider client={client}>
        <ProvisionalBillPanel account={detail} />
      </QueryClientProvider>
    </FluentProvider>,
  );
}

describe('ProvisionalBillPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    allowed.permissions = ['billing.ip.manage'];
    readPreview.mockResolvedValue(preview());
    readSent.mockResolvedValue([]);
  });

  it('shows what would be sent now: A to E, the number it would take and the heads that carry charges', async () => {
    renderPanel();

    expect(await screen.findByText(/^NH-IP-1\/PB\/2 as at /)).toBeInTheDocument();
    expect(screen.getByText('Charges so far (A)')).toBeInTheDocument();
    expect(screen.getAllByText(formatInr(21_950)).length).toBeGreaterThan(0);
    expect(screen.getByText("1 item, each with the payer's reason on the print")).toBeInTheDocument();
    expect(screen.getByText('Presented to the insurer (C = A − B)')).toBeInTheDocument();
    expect(screen.getByText('Pre-auth PA-123')).toBeInTheDocument();
    expect(screen.getByText(formatInr(9_050))).toBeInTheDocument();
    expect(screen.getByText(formatInr(3_005))).toBeInTheDocument();

    // The heads with charges; a head with none is left out.
    const heads = screen.getByRole('table', { name: 'Charges by head of the cashless form' });
    expect(within(heads).getByText('Theatre and procedure')).toBeInTheDocument();
    expect(within(heads).getByText('Consumables')).toBeInTheDocument();
    expect(within(heads).queryByText('Medicines')).not.toBeInTheDocument();
  });

  it('works it out for the purpose chosen, the final authorisation once discharge has begun, and prints that preview', async () => {
    renderPanel();
    await screen.findByText(/^NH-IP-1\/PB\/2 as at /);
    expect(readPreview).toHaveBeenLastCalledWith('account-1', 'FinalAuthorisation');

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Sent for' }), 'Enhancement');
    await vi.waitFor(() => expect(readPreview).toHaveBeenLastCalledWith('account-1', 'Enhancement'));
    await screen.findByText(/^NH-IP-1\/PB\/2 as at /);
    await userEvent.click(screen.getByRole('button', { name: 'Print preview' }));
    await userEvent.click(screen.getByRole('button', { name: 'Download PDF' }));

    const request = { path: PATH, choice: { template: undefined, copy: undefined }, query: { purpose: 'Enhancement' } };
    expect(print.mutate).toHaveBeenCalledWith(request);
    expect(downloadPdf.mutate).toHaveBeenCalledWith(request);
  });

  it('starts with an enhancement while the patient is in hospital', async () => {
    renderPanel(account({ status: 'Open' }));

    await screen.findByText(/^NH-IP-1\/PB\/2 as at /);
    expect(readPreview).toHaveBeenLastCalledWith('account-1', 'Enhancement');
  });

  it('records it as sent once confirmed, and says the number it took', async () => {
    vi.mocked(ipApi.recordProvisionalBill).mockResolvedValue(
      sentBill({ id: 'pb-2', number: 'NH-IP-1/PB/2', sequence: 2 }),
    );
    renderPanel();
    await screen.findByText(/^NH-IP-1\/PB\/2 as at /);

    await userEvent.click(screen.getByRole('button', { name: 'Record as sent' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Record NH-IP-1/PB/2 as sent?' });
    expect(within(dialog).getByText(/to Star Health through MediAssist/)).toBeInTheDocument();
    expect(within(dialog).getByText(/with pre-auth PA-123/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Record as sent' }));

    expect(ipApi.recordProvisionalBill).toHaveBeenCalledWith('account-1', 'FinalAuthorisation');
    await vi.waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Provisional bill NH-IP-1/PB/2 recorded', expect.any(String)),
    );
  });

  it('says nothing was recorded when the PDF cannot be made', async () => {
    vi.mocked(ipApi.recordProvisionalBill).mockRejectedValue(
      new ApiError({
        status: 503,
        title: 'The PDF could not be made',
        detail: 'PDF generation is busy. The provisional bill was not recorded: try again in a moment.',
        code: 'pdf.unavailable',
      }),
    );
    renderPanel();
    await screen.findByText(/^NH-IP-1\/PB\/2 as at /);

    await userEvent.click(screen.getByRole('button', { name: 'Record as sent' }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Record as sent' }),
    );

    await vi.waitFor(() =>
      expect(notify.warning).toHaveBeenCalledWith(
        'The PDF could not be made',
        expect.stringContaining('The provisional bill was not recorded'),
      ),
    );
    expect(notify.success).not.toHaveBeenCalled();
  });

  it('says why there is no provisional bill now, and offers none to print or record', async () => {
    readPreview.mockRejectedValue(
      new ApiError({
        status: 422,
        title: 'Business rule',
        detail: 'The final bill of this stay is out: send it to the insurer instead.',
        code: 'billing.provisional_bill_after_final_bill',
      }),
    );
    renderPanel();

    expect(await screen.findByText('No provisional bill now')).toBeInTheDocument();
    expect(screen.getByText('The final bill of this stay is out: send it to the insurer instead.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Record as sent' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Print preview' })).toBeDisabled();
  });

  it('lists those sent, and downloads each as it was sent', async () => {
    readSent.mockResolvedValue([sentBill()]);
    renderPanel();

    const sent = await screen.findByRole('table', { name: 'Provisional bills sent to the insurer' });
    expect(await within(sent).findByText('NH-IP-1/PB/1')).toBeInTheDocument();
    expect(within(sent).getByText('Enhancement')).toBeInTheDocument();
    await userEvent.click(within(sent).getByRole('button', { name: 'Download NH-IP-1/PB/1 as sent' }));

    expect(downloadPdf.mutate).toHaveBeenCalledWith('/api/v1/billing/ip-accounts/account-1/provisional-bills/pb-1');
  });

  it('lets only those who may send it record it', async () => {
    allowed.permissions = ['billing.charges.read'];
    renderPanel();
    await screen.findByText(/^NH-IP-1\/PB\/2 as at /);

    expect(screen.queryByRole('button', { name: 'Record as sent' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Print preview' })).toBeEnabled();
  });
});
