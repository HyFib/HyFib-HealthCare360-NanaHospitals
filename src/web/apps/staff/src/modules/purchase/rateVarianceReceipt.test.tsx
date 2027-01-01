import type * as Core from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { ItemLookup } from '@/modules/inventory/api';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/purchase';
import { RECORD_ID } from '@/test/roleAccessIds';
import type { PurchaseOrderDetail, RateVarianceLine } from './api';

// A receipt against a purchase order whose cost is above the order's, on the screen against a fake server: the server
// refuses it naming the lines, the screen shows the order's and the invoice's rate and discount and what is above it,
// asks a second person to accept them with a reason, and enters the receipt once they have. The toasts are outside the test.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const ORDER = {
  ...(ANSWERS[`GET /api/v1/purchase/orders/${RECORD_ID}`] as PurchaseOrderDetail),
  status: 'Approved',
} as PurchaseOrderDetail;
const FIRST = ORDER.lines[0]!;
const APPROVAL_ID = '0192a000-0000-7000-8000-00000000a0a1';
const GRN_ID = '0192a000-0000-7000-8000-00000000a0b1';

const LINE: RateVarianceLine = {
  orderLineId: FIRST.id,
  itemName: FIRST.itemName,
  orderRate: 12,
  orderDiscountPercent: 0,
  orderQuantity: 50,
  orderFreeQuantity: 5,
  orderNetCost: 10.9091,
  rate: 15,
  discountPercent: 0,
  quantity: 50,
  freeQuantity: 5,
  netCost: 13.6364,
  excessAmount: 150,
  why: 'priced above the order',
};

const approval = (status: ApprovalRequestDto['status']): ApprovalRequestDto => ({
  id: APPROVAL_ID,
  kind: 'purchase.grn_rate_variance',
  title: 'Goods receipt priced above the purchase order',
  summary: 'Invoice INV-77 priced above purchase order PO2600142',
  details: [],
  reason: 'The supplier raised the price of this batch.',
  status,
  isExpired: false,
  subjectType: 'GoodsReceiptInvoice',
  subjectId: APPROVAL_ID,
  patientId: null,
  requestedBy: '0192a000-0000-7000-8000-0000000000a1',
  requestedByName: 'Dr. Meera Iyer',
  requestedAt: '2026-11-08T05:00:00Z',
  expiresAt: '2026-11-15T05:00:00Z',
  decidedBy: status === 'Pending' ? null : '0192a000-0000-7000-8000-0000000000a2',
  decidedByName: status === 'Pending' ? null : 'Hari Admin',
  decidedAt: status === 'Pending' ? null : '2026-11-08T06:00:00Z',
  decisionNote: null,
  outcome: null,
  canDecide: false,
  canWithdraw: status === 'Pending',
  version: 1,
});

const aboveOrder = () =>
  new Response(
    JSON.stringify({
      title: 'Above the order',
      status: 422,
      code: 'grn.rate_above_order',
      detail: 'Purchase order PO2600142: costs more a unit.',
      data: { purchaseOrder: 'PO2600142', lines: [LINE] },
    }),
    { status: 422, headers: { 'content-type': 'application/problem+json' } },
  );

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a receipt priced above its purchase order', SCREEN_TESTS, () => {
  it('shows the lines above the order, asks a second person with a reason, and enters the receipt once they accept', async () => {
    stubBrowserApis();
    let decision: ApprovalRequestDto['status'] = 'Pending';
    let accepted = false;
    const server = fakeServer({
      ...ANSWERS,
      [`GET /api/v1/purchase/orders/${ORDER.id}`]: ORDER,
      'POST /api/v1/purchase/grns': () =>
        accepted
          ? json({ id: GRN_ID, number: 'GRN2600031', status: 'Draft', netAmount: 900, approvalId: null }, 201)
          : aboveOrder(),
      'POST /api/v1/purchase/grns/rate-variance-approval': (request: FakeRequest) =>
        (request.body as { rateVarianceReason?: string }).rateVarianceReason ? approval('Pending') : null,
      [`GET /api/v1/approvals/${APPROVAL_ID}`]: () => approval(decision),
    });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);
    const user = userEvent.setup();

    await user.type(await screen.findByRole('textbox', { name: /Invoice number/ }, SLOW), 'INV-77');
    const rate = screen.getAllByRole('spinbutton', { name: `Rate of ${FIRST.itemName}` })[0]!;
    await user.clear(rate);
    await user.type(rate, '15');
    // The transportation printed on the invoice, entered among its totals.
    await user.type(screen.getByRole('spinbutton', { name: 'Transportation charged on the invoice' }), '120.5');
    const transportGst = screen.getByRole('combobox', { name: 'GST charged on the transportation' });
    expect(transportGst).toHaveDisplayValue('Without GST');
    await user.selectOptions(transportGst, 'With GST 18%');
    expect(screen.getByText(/18% GST on it/)).toBeInTheDocument();
    expect(screen.getByText('₹21.69')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save as draft' }));

    // The server names the lines: the order's rate and discount, the receipt's, and what is above it.
    const table = await screen.findByRole('table', { name: 'Lines above the purchase order' }, SLOW);
    expect(screen.getByRole('heading', { name: /Priced above purchase order PO2600142/ })).toBeInTheDocument();
    expect(within(table).getByText(FIRST.itemName)).toBeInTheDocument();
    expect(within(table).getByText('₹12.00')).toBeInTheDocument();
    expect(within(table).getByText('₹15.00')).toBeInTheDocument();
    expect(within(table).getByText('₹150.00')).toBeInTheDocument();
    expect(within(table).getByText(/₹13\.6364 a unit/)).toBeInTheDocument();
    expect(screen.queryByText('Not saved')).not.toBeInTheDocument();
    await expectNoAxeViolations();

    // A reason of at least 10 characters is needed to ask: nothing is sent without one.
    await user.click(screen.getByRole('button', { name: 'Ask for approval of these rates' }));
    expect(await screen.findByText(/at least 10 characters/)).toBeInTheDocument();
    expect(server.requests.some((r) => r.path.endsWith('/rate-variance-approval'))).toBe(false);
    await user.type(
      screen.getByRole('textbox', { name: /Why did the supplier invoice above the order/ }),
      'The supplier raised the price of this batch.',
    );
    await user.click(screen.getByRole('button', { name: 'Ask for approval of these rates' }));

    // The same receipt is asked about, with the reason; then it waits for a decision.
    expect(await screen.findByText('Waiting for approval', {}, SLOW)).toBeInTheDocument();
    const asked = server.requests.find((r) => r.path.endsWith('/rate-variance-approval'))!.body as Record<
      string,
      unknown
    >;
    expect(asked).toMatchObject({
      purchaseOrderId: ORDER.id,
      vendorInvoiceNumber: 'INV-77',
      sendForApproval: false,
      transportAmount: 120.5,
      transportGstRate: 18,
      rateVarianceReason: 'The supplier raised the price of this batch.',
    });
    expect((asked.lines as { purchaseOrderLineId: string; rate: number }[])[0]).toMatchObject({
      purchaseOrderLineId: FIRST.id,
      rate: 15,
    });
    expect(screen.queryByRole('button', { name: 'Enter the receipt' })).not.toBeInTheDocument();

    // Once someone else has accepted the rates, the receipt is entered as it stands.
    decision = 'Approved';
    accepted = true;
    await user.click(screen.getByRole('button', { name: 'Check for a decision' }));
    expect(await screen.findByText(/Accepted by Hari Admin/, {}, SLOW)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Enter the receipt' }));
    await waitFor(
      () => expect(notify.success).toHaveBeenCalledWith('GRN GRN2600031 saved as draft', expect.any(String)),
      SLOW,
    );
    const entered = server.requests.filter((r) => r.method === 'POST' && r.path === '/api/v1/purchase/grns');
    expect(entered).toHaveLength(2);
    expect(entered[1]!.body).toEqual(entered[0]!.body);
  });

  it('asks again when the second person did not accept the rates', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...ANSWERS,
      [`GET /api/v1/purchase/orders/${ORDER.id}`]: ORDER,
      'POST /api/v1/purchase/grns': aboveOrder,
      'POST /api/v1/purchase/grns/rate-variance-approval': approval('Pending'),
      [`GET /api/v1/approvals/${APPROVAL_ID}`]: () => ({
        ...approval('Rejected'),
        decisionNote: 'Hold the price at the order.',
      }),
    });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);
    const user = userEvent.setup();

    await user.type(await screen.findByRole('textbox', { name: /Invoice number/ }, SLOW), 'INV-78');
    await user.click(screen.getByRole('button', { name: 'Save as draft' }));
    await screen.findByRole('table', { name: 'Lines above the purchase order' }, SLOW);
    await user.type(
      screen.getByRole('textbox', { name: /Why did the supplier invoice above the order/ }),
      'Freight added to the rate.',
    );
    await user.click(screen.getByRole('button', { name: 'Ask for approval of these rates' }));

    expect(await screen.findByText('Hold the price at the order.', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ask for approval of these rates' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Enter the receipt' })).not.toBeInTheDocument();
    expect(server.requests.filter((r) => r.path.endsWith('/rate-variance-approval'))).toHaveLength(1);
  });

  it('holds asking while the receipt differs from the lines shown, and offers to withdraw a request that waits', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...ANSWERS,
      [`GET /api/v1/purchase/orders/${ORDER.id}`]: ORDER,
      'POST /api/v1/purchase/grns': aboveOrder,
      'POST /api/v1/purchase/grns/rate-variance-approval': approval('Pending'),
      [`GET /api/v1/approvals/${APPROVAL_ID}`]: () => approval('Pending'),
      [`POST /api/v1/approvals/${APPROVAL_ID}/withdraw`]: () => approval('Withdrawn'),
    });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);
    const user = userEvent.setup();

    await user.type(await screen.findByRole('textbox', { name: /Invoice number/ }, SLOW), 'INV-79');
    await user.click(screen.getByRole('button', { name: 'Save as draft' }));
    await screen.findByRole('table', { name: 'Lines above the purchase order' }, SLOW);
    expect(screen.queryByText(/The receipt has changed since these lines were checked/)).not.toBeInTheDocument();

    // A change to a rate after the lines were checked: what is shown is not what would be asked for, so asking waits.
    const rate = screen.getAllByRole('spinbutton', { name: `Rate of ${FIRST.itemName}` })[0]!;
    await user.clear(rate);
    await user.type(rate, '16');
    expect(await screen.findByText(/The receipt has changed since these lines were checked/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ask for approval of these rates' })).toBeDisabled();
    expect(server.requests.some((r) => r.path.endsWith('/rate-variance-approval'))).toBe(false);

    // Saved again, the server checks the receipt as it is now and the panel is current: it can ask, and then withdraw.
    await user.click(screen.getByRole('button', { name: 'Save as draft' }));
    await waitFor(() =>
      expect(screen.queryByText(/The receipt has changed since these lines were checked/)).not.toBeInTheDocument(),
    );
    await user.type(
      screen.getByRole('textbox', { name: /Why did the supplier invoice above the order/ }),
      'The supplier raised the price of this batch.',
    );
    await user.click(screen.getByRole('button', { name: 'Ask for approval of these rates' }));
    expect(await screen.findByText('Waiting for approval', {}, SLOW)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Withdraw the request' }));
    expect(await screen.findByText('Withdrawn', {}, SLOW)).toBeInTheDocument();
    expect(server.requests.find((r) => r.path === `/api/v1/approvals/${APPROVAL_ID}/withdraw`)!.body).toEqual({
      version: 1,
    });
    expect(screen.getByRole('button', { name: 'Ask for approval of these rates' })).toBeEnabled();
  });

  it('takes an item on the bill that is not on the order into the same entry', async () => {
    stubBrowserApis();
    const extra = {
      ...(ANSWERS['GET /api/v1/inventory/items/lookup'] as ItemLookup[] | undefined)?.[0],
      id: '0192a000-0000-7000-8000-00000000e001',
      code: 'DOM10',
      name: 'Domperidone 10 mg tablet',
      type: 'General',
      baseUnit: 'TAB',
      purchaseUnit: 'STRIP',
      purchaseUnitFactor: 10,
      gstRate: 5,
    } as ItemLookup;
    const server = fakeServer({
      ...ANSWERS,
      [`GET /api/v1/purchase/orders/${ORDER.id}`]: ORDER,
      'GET /api/v1/inventory/items/lookup': [extra],
      'POST /api/v1/purchase/grns': () =>
        json({ id: GRN_ID, number: 'GRN2600032', status: 'Draft', netAmount: 900, approvalId: null }, 201),
    });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);
    const user = userEvent.setup();

    await user.type(await screen.findByRole('textbox', { name: /Invoice number/ }, SLOW), 'INV-81');
    await user.type(screen.getByRole('combobox', { name: /that is not on the order/ }), 'Domp');
    await user.click(await screen.findByRole('option', { name: /Domperidone 10 mg tablet/ }, SLOW));
    expect(await screen.findByText('Not on the order')).toBeInTheDocument();
    // The bill's strips hold 15, not the item master's 10: 7 of them are 105 tablets. An ordered line has no such field.
    await user.type(screen.getByRole('spinbutton', { name: `Units in one strip or pack of ${extra.name}` }), '15');
    expect(screen.queryByRole('spinbutton', { name: `Units in one strip or pack of ${FIRST.itemName}` })).toBeNull();
    await user.type(screen.getByRole('spinbutton', { name: `Quantity of ${extra.name}` }), '7');
    expect(screen.getByText(/^105 into stock at/)).toBeInTheDocument();
    await user.type(screen.getByRole('spinbutton', { name: `Rate of ${extra.name}` }), '33');
    await user.click(screen.getByRole('button', { name: 'Save as draft' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalled(), SLOW);
    const sent = server.requests.find((r) => r.method === 'POST' && r.path === '/api/v1/purchase/grns')!.body as {
      lines: {
        itemId: string;
        purchaseOrderLineId: string | null;
        quantity: number;
        rate: number;
        unitsPerPack: number | null;
      }[];
    };
    expect(sent.lines[0]).toMatchObject({ purchaseOrderLineId: FIRST.id, unitsPerPack: null });
    expect(sent.lines.at(-1)).toMatchObject({
      itemId: extra.id,
      purchaseOrderLineId: null,
      quantity: 7,
      rate: 33,
      unitsPerPack: 15,
    });
  });

  it('offers only the free goods the order still promises on a later receipt of a scheme line', async () => {
    stubBrowserApis();
    // 50 + 5 free ordered; 3 of the 5 free have already come.
    const part = { ...ORDER, lines: ORDER.lines.map((l, i) => (i === 0 ? { ...l, receivedFreeQuantity: 3 } : l)) };
    fakeServer({ ...ANSWERS, [`GET /api/v1/purchase/orders/${ORDER.id}`]: part });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);

    const free = (await screen.findAllByRole('spinbutton', { name: `Free quantity of ${FIRST.itemName}` }, SLOW))[0]!;
    expect(free).toHaveValue(2);
  });

  it('offers no free goods once all of them have come', async () => {
    stubBrowserApis();
    const done = { ...ORDER, lines: ORDER.lines.map((l, i) => (i === 0 ? { ...l, receivedFreeQuantity: 5 } : l)) };
    fakeServer({ ...ANSWERS, [`GET /api/v1/purchase/orders/${ORDER.id}`]: done });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);

    const free = (await screen.findAllByRole('spinbutton', { name: `Free quantity of ${FIRST.itemName}` }, SLOW))[0]!;
    expect(free).toHaveValue(null);
  });

  it('judges the lines shown against the request that was sent, not an edit made while it was in flight', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...ANSWERS,
      [`GET /api/v1/purchase/orders/${ORDER.id}`]: ORDER,
      'POST /api/v1/purchase/grns': aboveOrder,
      'POST /api/v1/purchase/grns/rate-variance-approval': approval('Pending'),
    });
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => {
      release = resolve;
    });
    const answer = server.fetch.getMockImplementation()!;
    server.fetch.mockImplementation(async (input, init) => {
      if (init?.method === 'POST' && String(input).endsWith('/purchase/grns')) {
        await gate;
      }
      return answer(input, init);
    });
    openScreen(`/purchase/grns/new?orderId=${ORDER.id}`);
    const user = userEvent.setup();

    await user.type(await screen.findByRole('textbox', { name: /Invoice number/ }, SLOW), 'INV-80');
    await user.click(screen.getByRole('button', { name: 'Save as draft' }));

    // The rate is edited while the save is in flight; the server then refuses what was sent.
    const rate = screen.getAllByRole('spinbutton', { name: `Rate of ${FIRST.itemName}` })[0]!;
    await user.clear(rate);
    await user.type(rate, '16');
    release();

    await screen.findByRole('table', { name: 'Lines above the purchase order' }, SLOW);
    expect(await screen.findByText(/The receipt has changed since these lines were checked/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ask for approval of these rates' })).toBeDisabled();
  });
});
