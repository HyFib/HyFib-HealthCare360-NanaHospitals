import type * as Core from '@hc360/core';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { BatchStock } from '@/modules/inventory/api';
import { BATCHES, ENTRY, ENTRY_ID, PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import { ANSWERS as COUNTER_ANSWERS } from '@/test/roleAccess/pharmacy';
import type { CounterSaleRequest, DispenseRequest, PharmacySaleCreated } from './api';

// The counter does not sell a batch that expires within 90 days (PH-01, PH-02): it takes the longer-dated stock. Where the
// store has none, the sale waits for the pharmacist's reason, and for a batch that lasts the course; both are sent.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  localStorage.clear();
});

const REASON = 'Nothing longer-dated until the next delivery';
const SALE: PharmacySaleCreated = {
  id: '0192a000-0000-7000-8000-00000000f181',
  invoiceNumber: 'NHPS260000521',
  netAmount: 2,
  paidAmount: 2,
  dueAmount: 0,
  status: 'Paid',
};

const PARACETAMOL = ENTRY.lines[0]!.drugItemId!;
const [SHORT, LONG] = BATCHES[PARACETAMOL]! as [BatchStock, BatchStock];

/** The pharmacy's answers with only these batches of paracetamol in the store. */
const answers = (paracetamol: BatchStock[]) => ({
  ...PHARMACY_ANSWERS,
  ...COUNTER_ANSWERS,
  'GET /api/v1/pharmacy/stock/batches': (request: FakeRequest) => {
    const item = request.url.searchParams.get('itemId') ?? '';
    return item === PARACETAMOL ? paracetamol : (BATCHES[item] ?? []);
  },
  'GET /api/v1/print/letterhead': { name: 'Test Hospital' },
});

async function openSale() {
  localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
  const user = userEvent.setup();
  openScreen('/pharmacy/sale');
  await user.type(await screen.findByRole('combobox', { name: /^Find medicine/ }, SLOW), 'Paracetamol');
  await user.click(await screen.findByRole('option', { name: /Paracetamol 500 mg tablet/ }, SLOW));
  return { user, complete: await screen.findByRole('button', { name: /^Complete sale/ }, SLOW) };
}

describe('short-dated stock at the counter', SCREEN_TESTS, () => {
  it('is passed over for longer-dated stock, and no reason is asked for', async () => {
    stubBrowserApis();
    const server = fakeServer({ ...answers([SHORT, LONG]), 'POST /api/v1/pharmacy/sales/counter': SALE });
    const { user, complete } = await openSale();
    await waitFor(() => expect(complete).toBeEnabled(), SLOW);
    expect(screen.queryByRole('textbox', { name: /short-dated/ })).not.toBeInTheDocument();

    // The batch list says why the short-dated one can't be picked.
    await user.click(screen.getByRole('button', { name: 'Choose the batch' }));
    expect(await screen.findByRole('menuitem', { name: new RegExp(SHORT.batchNumber) }, SLOW)).toHaveTextContent(
      'Expires within 90 days: not sold while there is longer-dated stock',
    );
    await user.keyboard('{Escape}');

    await user.click(complete);
    await waitFor(
      () => expect(server.requests.some((r) => r.path === '/api/v1/pharmacy/sales/counter')).toBe(true),
      SLOW,
    );
    const sent = server.requests.find((r) => r.path === '/api/v1/pharmacy/sales/counter')!.body as CounterSaleRequest;
    expect(sent.lines.map((l) => l.batchId)).toEqual([LONG.batchId]);
    expect(sent.lines[0]).not.toHaveProperty('shortExpiryReason');
  });

  it('is sold to a walk-in customer only with the days it lasts and a reason, which are sent', async () => {
    stubBrowserApis();
    const server = fakeServer({ ...answers([SHORT]), 'POST /api/v1/pharmacy/sales/counter': SALE });
    const { user, complete } = await openSale();

    const reason = await screen.findByRole('textbox', { name: /^Reason for selling Paracetamol.* short-dated/ }, SLOW);
    const days = screen.getByRole('spinbutton', { name: /^Days Paracetamol.* will be taken/ });
    expect(complete).toBeDisabled();
    await user.type(reason, REASON);
    expect(complete).toBeDisabled();

    // More days than the batch has left: refused, though the reason is given.
    await user.type(days, String(SHORT.daysToExpiry! + 1));
    expect((await screen.findAllByText(/no batch lasts the 83-day course/)).length).toBeGreaterThan(0);
    expect(complete).toBeDisabled();

    await user.clear(days);
    await user.type(days, '5');
    await waitFor(() => expect(complete).toBeEnabled(), SLOW);
    await user.click(complete);
    await waitFor(
      () => expect(server.requests.some((r) => r.path === '/api/v1/pharmacy/sales/counter')).toBe(true),
      SLOW,
    );
    const sent = server.requests.find((r) => r.path === '/api/v1/pharmacy/sales/counter')!.body as CounterSaleRequest;
    expect(sent.lines).toHaveLength(1);
    expect(sent.lines[0]).toMatchObject({ batchId: SHORT.batchId, shortExpiryReason: REASON, courseDays: 5 });
  });

  it('is dispensed on a prescription only with a reason, for the prescription’s own course', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...answers([SHORT]),
      'GET /api/v1/emr/patients/*': { allergyStatus: 'NoKnownAllergies', allergies: [], alerts: [] },
      'GET /api/v1/patients/*': (request: FakeRequest) =>
        request.path.endsWith('/visits') ? paged([]) : request.path.endsWith('/payer') ? { current: null } : undefined,
      [`POST /api/v1/pharmacy/queue/${ENTRY_ID}/dispense`]: SALE,
    });
    localStorage.setItem('hc360:pharmacy-counter', JSON.stringify({ autoPrintReceipt: false, autoPrintLabels: false }));
    const user = userEvent.setup();
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    await user.click(
      await screen.findByRole(
        'checkbox',
        { name: "I have checked the prescription, the patient's identity and the quantity" },
        SLOW,
      ),
    );
    const reason = await screen.findByRole('textbox', { name: /^Reason for selling Paracetamol.* short-dated/ }, SLOW);
    const dispense = screen.getByRole('button', { name: /^Dispense and bill/ });
    expect(screen.getByText(/only if it lasts the 5-day course/)).toBeInTheDocument();
    expect(screen.queryByRole('spinbutton', { name: /will be taken/ })).not.toBeInTheDocument();
    expect(dispense).toBeDisabled();
    await user.type(reason, REASON);
    await waitFor(() => expect(dispense).toBeEnabled(), SLOW);
    await user.click(dispense);

    expect(await screen.findByRole('dialog', { name: 'Dispensed' }, SLOW)).toBeInTheDocument();
    const sent = server.requests.find((r) => r.path.endsWith('/dispense'))!.body as DispenseRequest;
    const lines = sent.lines.map((l) => [l.itemId === PARACETAMOL, l.shortExpiryReason ?? null]);
    expect(lines.filter(([paracetamol]) => paracetamol)).toEqual([[true, REASON]]);
    expect(lines.filter(([paracetamol]) => !paracetamol).every(([, r]) => r === null)).toBe(true);
  });
});
