import type * as Core from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { OP_PHARMACY } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/inventory';
import type { BatchStock, StockSummaryRow } from './api';
import {
  isoToLocal,
  localToIso,
  type ColdChainDailyRegister,
  type ColdChainExcursionDto,
  type ColdChainHoldStatus,
  type ColdStorageUnitDto,
} from './coldChain';

// Stores › Cold chain: each refrigerator with its last reading and today's two checks; a reading entered by hand; an
// excursion listed until what was done about the stock is recorded and each batch it held is decided: usable (asked for once
// the unit is back in range, a second person approves) or discarded (after a confirmation), the dialog open for the next. A
// unit is taken out of use only with why and where its stock went, once it is moved (a failed unit's excursion then ends),
// as it is now (its version read afresh), and put back in use; out of use, it still takes a reading, from before or since.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const FRIDGE: ColdStorageUnitDto = {
  id: '0192a000-0000-7000-8000-00000000cc01',
  storeId: '0192a000-0000-7000-8000-00000000cc10',
  storeName: 'OP Pharmacy',
  code: 'F1',
  name: 'Vaccine fridge',
  kind: 'Refrigerator',
  minCelsius: 2,
  maxCelsius: 8,
  isActive: true,
  hasLogger: true,
  loggerKeyIssuedAt: '2026-11-01T04:00:00Z',
  lastReadingAt: '2026-11-08T05:00:00Z',
  lastCelsius: 11.2,
  lastOutOfRange: true,
  openExcursionId: '0192a000-0000-7000-8000-00000000cc21',
  lastLoggerReadingAt: '2026-11-08T05:00:00Z',
  morningCheck: 'Taken',
  eveningCheck: 'Upcoming',
  version: 3,
  outOfUseFrom: null,
};

const EXCURSION: ColdChainExcursionDto = {
  id: FRIDGE.openExcursionId!,
  unitId: FRIDGE.id,
  startedAt: '2026-11-08T05:00:00Z',
  endedAt: null,
  lowestCelsius: 11.2,
  highestCelsius: 11.2,
  readingsOutOfRange: 1,
  minCelsius: 2,
  maxCelsius: 8,
  extreme: 'up to 11.2 °C',
  itemsAtRisk: 'Insulin glargine 100 IU/ml pen (batch G12, 10 PEN)',
  stockMovedOut: null,
  actionTaken: null,
  actionBy: null,
  actionAt: null,
  outOfUseReason: null,
  outOfUseBy: null,
  batchesBlocked: 1,
  batchesWaiting: 1,
  batches: [
    {
      batchId: '0192a000-0000-7000-8000-00000000cc41',
      itemName: 'Insulin glargine 100 IU/ml pen',
      batchNumber: 'G12',
      quantity: 10,
      status: 'Pending',
      batchReleased: false,
      evidence: null,
      decidedBy: null,
      decidedAt: null,
      adjustmentId: null,
      releaseAskedAt: null,
      batchBlocked: true,
      heldFor: 'Cold-chain excursion at Vaccine fridge from 08-Nov-2026 10:30 IST',
      onHand: 10,
    },
  ],
};

/** The same excursion over: the unit back in range an hour later. */
const ENDED: ColdChainExcursionDto = { ...EXCURSION, endedAt: '2026-11-08T06:00:00Z' };

/** A second batch the excursion held. */
const G13 = { ...ENDED.batches[0]!, batchId: '0192a000-0000-7000-8000-00000000cc42', batchNumber: 'G13' };

const DISCARD_ROUTE = (batchId: string) =>
  `POST /api/v1/inventory/cold-chain/excursions/${ENDED.id}/batches/${batchId}/discard`;

/** Discards a batch in the excursion's dialog, by the keyboard as a keyboard user would, with no note. */
async function discardBatch(user: ReturnType<typeof userEvent.setup>, dialog: HTMLElement, batchNumber: string) {
  const group = within(dialog).getByRole('group', { name: new RegExp(`batch ${batchNumber}`) });
  within(group).getByRole('button', { name: 'Discard' }).focus();
  await user.keyboard('{Enter}');
  const confirm = await screen.findByRole('alertdialog', {}, SLOW);
  await user.type(within(confirm).getByRole('textbox', { name: /Note/ }), '{Enter}');
  await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument(), SLOW);
}

function open() {
  stubBrowserApis();
  const server = fakeServer({
    ...ANSWERS,
    'GET /api/v1/inventory/stores': [],
    'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
    'GET /api/v1/inventory/cold-chain/excursions': [EXCURSION],
    [`POST /api/v1/inventory/cold-chain/units/${FRIDGE.id}/readings`]: {
      id: '0192a000-0000-7000-8000-00000000cc31',
      celsius: 6,
      outOfRange: false,
      allowedRange: '2 °C to 8 °C',
      excursionId: null,
    },
  });
  openScreen('/inventory/cold-chain');
  return server;
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('where each cold-chain medicine is kept', SCREEN_TESTS, () => {
  it('lists the medicines in stock with their refrigerator and rack, and gives one a rack', async () => {
    const place = {
      storeId: FRIDGE.storeId,
      storeName: 'OP Pharmacy',
      itemId: '0192a000-0000-7000-8000-00000000cc51',
      itemCode: 'TTVAC',
      itemName: 'Tetanus toxoid vaccine',
      baseUnit: 'VIAL',
      onHand: 4,
      unitId: null,
      unitName: null,
      unitInUse: false,
      rack: null,
      version: null,
    };
    stubBrowserApis();
    const save = `/api/v1/inventory/cold-chain/places/${place.storeId}/${place.itemId}`;
    let kept: object = place;
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      // A unit out of use, and one of another store, are not offered.
      'GET /api/v1/inventory/cold-chain/units': [
        FRIDGE,
        { ...FRIDGE, id: 'old', name: 'Old fridge', isActive: false },
        { ...FRIDGE, id: 'icu', name: 'ICU fridge', storeId: 'icu-store' },
      ],
      'GET /api/v1/inventory/cold-chain/excursions': [],
      'GET /api/v1/inventory/cold-chain/places': () => [kept],
      [`PUT ${save}`]: () => {
        kept = { ...place, unitId: FRIDGE.id, unitName: FRIDGE.name, unitInUse: true, rack: 'Rack 2', version: 1 };
        return null;
      },
    });
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();

    const table = await screen.findByRole('table', { name: 'Where each medicine is kept' }, SLOW);
    expect(await within(table).findByText('Tetanus toxoid vaccine', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('Not set')).toBeInTheDocument();
    expect(within(table).getByText('4 VIAL')).toBeInTheDocument();

    await user.click(within(table).getByRole('button', { name: 'Set the rack of Tetanus toxoid vaccine' }));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    // The store's one refrigerator in use is chosen already.
    const units = within(dialog).getByRole('combobox', { name: /Refrigerator/ });
    expect(units).toHaveValue(FRIDGE.id);
    expect(within(units).getAllByRole('option')).toHaveLength(2);
    expect(within(dialog).getByRole('button', { name: 'Save' })).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /Rack/ }), ' Rack 2 ');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect(await within(table).findByText('Rack 2', {}, SLOW)).toBeInTheDocument();
    expect(server.requests.find((r) => r.method === 'PUT' && r.path === save)!.body).toEqual({
      unitId: FRIDGE.id,
      rack: 'Rack 2',
      version: null,
    });
  });
});

describe('the cold-chain log', SCREEN_TESTS, () => {
  it('shows each unit, the excursion to act on and the stock at risk', async () => {
    open();
    expect((await screen.findAllByText('Vaccine fridge', {}, SLOW)).length).toBeGreaterThan(0);
    expect(screen.getAllByText('Out of range').length).toBeGreaterThan(0);
    expect(screen.getByText('Morning: Taken')).toBeInTheDocument();
    expect(await screen.findByText(EXCURSION.itemsAtRisk!, {}, SLOW)).toBeInTheDocument();
    await expectNoAxeViolations();
  });

  it('shows the batches an excursion blocked and asks for a release with the evidence, the dialog staying open', async () => {
    const batch = ENDED.batches[0]!;
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      'GET /api/v1/inventory/cold-chain/excursions': [ENDED],
      [`POST /api/v1/inventory/cold-chain/excursions/${ENDED.id}/batches/${batch.batchId}/usable`]: {
        id: 'approval-1',
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    expect(await screen.findByText('1 of 1 waiting for a decision', {}, SLOW)).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Record action' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    const ask = within(dialog).getByRole('button', { name: /Usable: ask for approval/ });
    expect(ask).toBeDisabled();
    await user.type(
      within(dialog).getByRole('textbox', { name: /Evidence the batch is usable/ }),
      'Stability data: 28 days below 30 C',
    );
    await user.click(ask);
    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'POST' && r.path.endsWith('/usable'))?.body).toEqual({
          evidence: 'Stability data: 28 days below 30 C',
        }),
      SLOW,
    );
    expect(await within(dialog).findByText(/Release asked; waiting for a second person/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('asks for no release while the unit is out of range, and discards a batch only once it is confirmed', async () => {
    const batch = EXCURSION.batches[0]!;
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      'GET /api/v1/inventory/cold-chain/excursions': [EXCURSION],
      [`POST /api/v1/inventory/cold-chain/excursions/${EXCURSION.id}/batches/${batch.batchId}/discard`]: {
        adjustmentId: '0192a000-0000-7000-8000-00000000cc51',
        adjustmentNumber: 'ADJ-0042',
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Record action' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(
      within(dialog).getByText(/still out of range: a release can be asked for once it is back in range/),
    ).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: /Usable: ask for approval/ })).toBeDisabled();
    expect(within(dialog).queryByRole('textbox', { name: /Evidence the batch is usable/ })).not.toBeInTheDocument();

    // One click does not discard: it asks first, with an optional note, and can be gone back from. (With the keyboard: in
    // jsdom, Tabster gives the excursion's dialog back its focus, and so its place for screen readers, only for keyboard users.)
    const discardButton = within(dialog).getByRole('button', { name: 'Discard' });
    discardButton.focus();
    await user.keyboard('{Enter}');
    let confirm = await screen.findByRole('alertdialog', {}, SLOW);
    expect(within(confirm).getByText(/This cannot be undone/)).toBeInTheDocument();
    within(confirm).getByRole('button', { name: 'Go back' }).focus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument(), SLOW);
    expect(server.requests.some((r) => r.path.endsWith('/discard'))).toBe(false);

    await waitFor(() => expect(within(dialog).getByRole('button', { name: 'Discard' })).toHaveFocus(), SLOW);
    await user.keyboard('{Enter}');
    confirm = await screen.findByRole('alertdialog', {}, SLOW);
    // Enter in the note confirms.
    await user.type(within(confirm).getByRole('textbox', { name: /Note/ }), 'Above 25 °C for six hours{Enter}');
    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'POST' && r.path.endsWith('/discard'))?.body).toEqual({
          note: 'Above 25 °C for six hours',
        }),
      SLOW,
    );
    expect(await within(dialog).findByText(/Discarded: not used again/, {}, SLOW)).toBeInTheDocument();
    // The confirmation gone, the excursion's dialog is still open, and reachable, for the next batch.
    await waitFor(() => expect(screen.getByRole('dialog')).toBe(dialog), SLOW);
  });

  it('keeps the excursion as last refreshed once its last batch is decided and it leaves the list', async () => {
    const opened: ColdChainExcursionDto = {
      ...ENDED,
      actionTaken: 'Moved to the IP pharmacy fridge',
      stockMovedOut: 'Insulin glargine 100 IU/ml pen batch G11: 2 PEN transferred to Ward 3 store (TRF-0042)',
      batchesBlocked: 2,
      batchesWaiting: 2,
      batches: [ENDED.batches[0]!, G13],
    };
    const done = { g12: false, g13: false };
    fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      // Both batches decided and the action recorded, the excursion is no longer one to act on.
      'GET /api/v1/inventory/cold-chain/excursions': () =>
        done.g13
          ? []
          : done.g12
            ? [
                {
                  ...opened,
                  batchesWaiting: 1,
                  batches: [{ ...opened.batches[0]!, status: 'Discarded', decidedBy: 'Ravi (store keeper)' }, G13],
                },
              ]
            : [opened],
      [DISCARD_ROUTE(ENDED.batches[0]!.batchId)]: () => {
        done.g12 = true;
        return { adjustmentId: null, adjustmentNumber: null };
      },
      [DISCARD_ROUTE(G13.batchId)]: () => {
        done.g13 = true;
        return { adjustmentId: null, adjustmentNumber: null };
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Record action' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    // What had left the store before the excursion was known is shown, to be blocked where it went.
    expect(within(dialog).getByText(/batch G11: 2 PEN transferred to Ward 3 store/)).toBeInTheDocument();

    await discardBatch(user, dialog, 'G12');
    expect(await within(dialog).findByText(/Discarded by Ravi \(store keeper\)/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('1 of 2 waiting for a decision')).toBeInTheDocument();
    await discardBatch(user, dialog, 'G13');
    await waitFor(() => expect(screen.queryByText('1 of 2 waiting for a decision')).not.toBeInTheDocument(), SLOW);

    // Gone from the list, the dialog still shows what the list last said (G12 decided by Ravi), not what it was opened with.
    expect(screen.getByRole('dialog')).toBe(dialog);
    expect(within(dialog).getByText(/Discarded by Ravi \(store keeper\)/)).toBeInTheDocument();
    expect(within(dialog).getByText('Batches blocked from issue (1 waiting for a decision)')).toBeInTheDocument();
  });

  it('offers the decision again when a release asked is no longer waiting, rejected or failed', async () => {
    const g12 = ENDED.batches[0]!;
    const state = { asked: false, rejected: false, g13: false };
    fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      'GET /api/v1/inventory/cold-chain/excursions': () => [
        {
          ...ENDED,
          batchesBlocked: 2,
          batchesWaiting: state.g13 ? 1 : 2,
          batches: [
            { ...g12, releaseAskedAt: state.asked && !state.rejected ? '2026-11-08T07:00:00Z' : null },
            state.g13 ? { ...G13, status: 'Discarded' } : G13,
          ],
        },
      ],
      [`POST /api/v1/inventory/cold-chain/excursions/${ENDED.id}/batches/${g12.batchId}/usable`]: () => {
        state.asked = true;
        return { id: 'approval-1' };
      },
      [DISCARD_ROUTE(G13.batchId)]: () => {
        state.g13 = true;
        return { adjustmentId: null, adjustmentNumber: null };
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Record action' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    const held = within(dialog).getByRole('group', { name: /batch G12/ });
    await user.type(
      within(held).getByRole('textbox', { name: /Evidence the batch is usable/ }),
      'Stability data: 28 days below 30 C',
    );
    await user.click(within(held).getByRole('button', { name: /Usable: ask for approval/ }));
    expect(
      await within(held).findByText(/Release asked .+; waiting for a second person/, {}, SLOW),
    ).toBeInTheDocument();

    // The second person rejects it; the next refresh (the other batch decided) shows no request waiting.
    state.rejected = true;
    await discardBatch(user, dialog, 'G13');
    expect(await within(held).findByRole('button', { name: /Usable: ask for approval/ }, SLOW)).toBeInTheDocument();
    expect(within(held).queryByText(/Release asked/)).not.toBeInTheDocument();
  });

  it('says a batch decided usable is still held only when it is', async () => {
    const released = {
      ...ENDED.batches[0]!,
      status: 'Released' as const,
      evidence: 'Stability data: 28 days below 30 C',
      decidedBy: 'Dr Meena (pharmacist)',
      decidedAt: '2026-11-08T07:00:00Z',
    };
    const decided: ColdChainExcursionDto = {
      ...ENDED,
      batchesBlocked: 2,
      batchesWaiting: 0,
      batches: [
        {
          ...released,
          batchNumber: 'G12',
          batchReleased: false,
          batchBlocked: true,
          heldFor: 'Quality hold: label check',
        },
        {
          ...released,
          batchId: '0192a000-0000-7000-8000-00000000cc42',
          batchNumber: 'G13',
          batchReleased: true,
          batchBlocked: false,
          heldFor: null,
        },
      ],
    };
    fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      'GET /api/v1/inventory/cold-chain/excursions': [decided],
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    expect(await screen.findByText('2 decided', {}, SLOW)).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Record action' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    const held = within(dialog).getByRole('group', { name: /batch G12/ });
    const free = within(dialog).getByRole('group', { name: /batch G13/ });
    expect(within(held).getByText(/\(still held: Quality hold: label check\)/)).toBeInTheDocument();
    expect(within(free).queryByText(/still held/)).not.toBeInTheDocument();
    expect(within(free).getByText(/Decided usable by Dr Meena/)).toBeInTheDocument();
  });

  it('shows a batch held after an excursion in the stock drawer, to be decided on the cold-chain screen, not released there', async () => {
    const itemId = '0192a000-0000-7000-8000-00000000cc61';
    const row: StockSummaryRow = {
      itemId,
      itemCode: 'INS-GLA',
      itemName: 'Insulin glargine 100 IU/ml pen',
      type: 'Drug',
      baseUnit: 'PEN',
      onHand: 10,
      reserved: 0,
      available: 0,
      expiredQuantity: 0,
      nearestExpiry: '2027-11-30',
      valueAtCost: 4000,
      reorderLevel: 0,
      belowReorder: false,
      blockedQuantity: 10,
      onOrder: 0,
    };
    const reason = 'Cold-chain excursion at Vaccine fridge from 08-Nov-2026 10:30 IST';
    const held: BatchStock = {
      batchId: EXCURSION.batches[0]!.batchId,
      storeId: OP_PHARMACY.id,
      itemId,
      batchNumber: 'G12',
      expiryDate: '2027-11-30',
      mrp: 600,
      unitCost: 400,
      gstRate: 5,
      onHand: 10,
      reserved: 0,
      available: 10,
      isExpired: false,
      isBlocked: true,
      blockReason: reason,
      isRecalled: false,
      daysToExpiry: 365,
      coldChainHold: reason,
    };
    fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [OP_PHARMACY],
      'GET /api/v1/inventory/stock': paged([row]),
      'GET /api/v1/inventory/stock/batches': [held],
      'GET /api/v1/inventory/stock/reservations': [],
    });
    stubBrowserApis();
    openScreen(`/inventory/stock?storeId=${OP_PHARMACY.id}`);
    const user = userEvent.setup();
    await user.click(await screen.findByText(row.itemName, {}, SLOW));
    const batches = await screen.findByRole('table', { name: `Batches of ${row.itemName}` }, SLOW);
    expect(await within(batches).findByText('Cold-chain hold', {}, SLOW)).toBeInTheDocument();
    expect(within(batches).getByText('Decide on the Cold chain screen')).toBeInTheDocument();
    expect(within(batches).queryByRole('button', { name: 'Release' })).not.toBeInTheDocument();
  });

  it('offers the decision again when the server reopens a batch it showed discarded', async () => {
    const g12 = ENDED.batches[0]!;
    const state: { g12: ColdChainHoldStatus; g13: boolean } = { g12: 'Pending', g13: false };
    fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      'GET /api/v1/inventory/cold-chain/excursions': () => [
        {
          ...ENDED,
          batchesBlocked: 2,
          batchesWaiting: (state.g12 === 'Pending' ? 1 : 0) + (state.g13 ? 0 : 1),
          batches: [
            { ...g12, status: state.g12, decidedBy: state.g12 === 'Discarded' ? 'Ravi (store keeper)' : null },
            state.g13 ? { ...G13, status: 'Discarded' } : G13,
          ],
        },
      ],
      [DISCARD_ROUTE(g12.batchId)]: () => {
        state.g12 = 'Discarded';
        return { adjustmentId: null, adjustmentNumber: null };
      },
      [DISCARD_ROUTE(G13.batchId)]: () => {
        state.g13 = true;
        return { adjustmentId: null, adjustmentNumber: null };
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Record action' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    const held = within(dialog).getByRole('group', { name: /batch G12/ });
    await discardBatch(user, dialog, 'G12');
    expect(await within(held).findByText(/Discarded by Ravi \(store keeper\)/, {}, SLOW)).toBeInTheDocument();

    // The same lot comes in while the unit is still out of range, and the server reopens the decision about it: the next
    // refresh (the other batch decided) shows it waiting again, with its buttons, not as discarded.
    state.g12 = 'Pending';
    await discardBatch(user, dialog, 'G13');
    expect(await within(held).findByRole('button', { name: 'Discard' }, SLOW)).toBeInTheDocument();
    expect(within(held).queryByText(/Discarded/)).not.toBeInTheDocument();
  });

  it('takes a unit out of range out of use only with why and where its stock went, its excursion then ending', async () => {
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [FRIDGE],
      'GET /api/v1/inventory/cold-chain/excursions': [EXCURSION],
      [`PUT /api/v1/inventory/cold-chain/units/${FRIDGE.id}`]: null,
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Edit' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(within(dialog).getByText(/Out of range now/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Take out of use' }));
    const confirm = await screen.findByRole('alertdialog', {}, SLOW);
    expect(within(confirm).getByText(/Its excursion ends at this moment/)).toBeInTheDocument();
    const why = within(confirm).getByRole('textbox', { name: /Why, and where its stock went/ });
    const take = within(confirm).getByRole('button', { name: 'Take out of use' });
    expect(within(confirm).getByText(/^Move its stock to a working unit first/)).toBeInTheDocument();
    await user.type(why, 'Broken');
    expect(take).toBeDisabled();
    await user.type(why, '; insulin moved to the IP fridge');
    await user.click(take);
    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'PUT')?.body).toEqual({
          storeId: FRIDGE.storeId,
          code: 'F1',
          name: 'Vaccine fridge',
          kind: 'Refrigerator',
          minCelsius: 2,
          maxCelsius: 8,
          isActive: false,
          version: 3,
          outOfUseReason: 'Broken; insulin moved to the IP fridge',
        }),
      SLOW,
    );
  });

  it('takes a unit in range out of use only with why and where its stock went, once its stock is moved', async () => {
    const inRange: ColdStorageUnitDto = { ...FRIDGE, openExcursionId: null, lastCelsius: 5, lastOutOfRange: false };
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [inRange],
      'GET /api/v1/inventory/cold-chain/excursions': [],
      [`PUT /api/v1/inventory/cold-chain/units/${FRIDGE.id}`]: null,
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Edit' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(
      within(dialog).getByText(/Move its stock to a working unit before taking it out of use/),
    ).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Take out of use' }));
    const confirm = await screen.findByRole('alertdialog', {}, SLOW);
    expect(within(confirm).getByText(/^Move its stock to a working unit first/)).toBeInTheDocument();
    const take = within(confirm).getByRole('button', { name: 'Take out of use' });
    expect(take).toBeDisabled();
    const why = within(confirm).getByRole('textbox', { name: /Why, and where its stock went/ });
    await user.type(why, 'Defrost');
    expect(take).toBeDisabled();
    await user.type(why, '; stock moved to the IP fridge');
    await user.click(take);
    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'PUT')?.body).toMatchObject({
          isActive: false,
          outOfUseReason: 'Defrost; stock moved to the IP fridge',
        }),
      SLOW,
    );
  });

  it('takes a unit out of use as it is now, and once more on a conflict, keeping the reason typed', async () => {
    // The fridge's logger reports every few minutes: each reading moves the unit's version on.
    const unit = { version: 3 };
    let puts = 0;
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': () => [{ ...FRIDGE, version: unit.version }],
      'GET /api/v1/inventory/cold-chain/excursions': [EXCURSION],
      [`PUT /api/v1/inventory/cold-chain/units/${FRIDGE.id}`]: () => {
        puts += 1;
        if (puts === 1) {
          // A reading saved between the read and the save.
          unit.version = 5;
          return new Response(JSON.stringify({ title: 'Changed meanwhile', status: 409, code: 'concurrency' }), {
            status: 409,
            headers: { 'content-type': 'application/problem+json' },
          });
        }
        return null;
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Edit' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Take out of use' }));
    const confirm = await screen.findByRole('alertdialog', {}, SLOW);
    // A reading comes in while the reason is typed.
    unit.version = 4;
    await user.type(
      within(confirm).getByRole('textbox', { name: /Why, and where its stock went/ }),
      'Compressor failed; insulin moved to the IP fridge{Enter}',
    );
    // (The unit's dialog is out of the accessibility tree while the question is open over it: the question's closing,
    // which comes only once the save has gone through, is what shows the change is made.)
    const sent = () => server.requests.filter((r) => r.method === 'PUT').map((r) => r.body as Record<string, unknown>);
    await waitFor(() => expect(sent()).toHaveLength(2), SLOW);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument(), SLOW);
    expect(sent().map((b) => [b.version, b.outOfUseReason])).toEqual([
      [4, 'Compressor failed; insulin moved to the IP fridge'],
      [5, 'Compressor failed; insulin moved to the IP fridge'],
    ]);
  });

  it('records a reading on a unit out of use, taken before it went out of use or since', async () => {
    const off: ColdStorageUnitDto = {
      ...FRIDGE,
      isActive: false,
      openExcursionId: null,
      lastOutOfRange: false,
      outOfUseFrom: new Date(Date.now() - 30 * 60_000).toISOString(),
    };
    const register: ColdChainDailyRegister = {
      unitId: FRIDGE.id,
      code: FRIDGE.code,
      name: FRIDGE.name,
      storeName: FRIDGE.storeName,
      kind: 'Refrigerator',
      date: '2026-11-08',
      minCelsius: 2,
      maxCelsius: 8,
      lowestCelsius: null,
      highestCelsius: null,
      checks: [
        { slot: 'Morning', status: 'Missed', takenAt: null, celsius: null, recordedBy: null },
        { slot: 'Evening', status: 'Upcoming', takenAt: null, celsius: null, recordedBy: null },
      ],
      readings: [
        {
          id: '0192a000-0000-7000-8000-00000000cc71',
          takenAt: '2026-11-08T05:00:00Z',
          celsius: 26,
          source: 'Logger',
          outOfRange: true,
          minCelsius: 2,
          maxCelsius: 8,
          recordedBy: 'Data logger',
          note: null,
          whileOutOfUse: true,
        },
      ],
      excursions: [],
    };
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [off],
      'GET /api/v1/inventory/cold-chain/excursions': [],
      [`GET /api/v1/inventory/cold-chain/units/${FRIDGE.id}/register`]: register,
      [`POST /api/v1/inventory/cold-chain/units/${FRIDGE.id}/readings`]: {
        id: '0192a000-0000-7000-8000-00000000cc32',
        celsius: 25,
        outOfRange: true,
        allowedRange: '2 °C to 8 °C',
        excursionId: '0192a000-0000-7000-8000-00000000cc22',
        whileOutOfUse: false,
      },
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    expect(await screen.findByText('Out of use', {}, SLOW)).toBeInTheDocument();

    // The night nurse enters, at handover, what she read before the fridge was taken out of use.
    await user.click(screen.getByRole('button', { name: 'Record' }));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(within(dialog).getByText(/^Out of use since/)).toBeInTheDocument();
    expect(
      within(dialog).getByText(/One taken since is kept as read while out of use and holds nothing/),
    ).toBeInTheDocument();
    const night = isoToLocal(new Date(Date.now() - 3 * 3_600_000));
    await user.type(within(dialog).getByRole('spinbutton', { name: /Reading/ }), '25');
    await user.type(within(dialog).getByLabelText(/Taken at/), night);
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));
    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'POST' && r.path.endsWith('/readings'))?.body).toEqual({
          celsius: 25,
          takenAt: localToIso(night),
          note: null,
        }),
      SLOW,
    );
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument(), SLOW);

    // The register marks what was read while it was out of use.
    await user.click(await screen.findByRole('button', { name: 'Register' }, SLOW));
    expect(await screen.findByText('Read while out of use', {}, SLOW)).toBeInTheDocument();
  });

  it('shows a unit out of use, keeps it so when it is saved, and puts it back in use', async () => {
    const off: ColdStorageUnitDto = { ...FRIDGE, isActive: false, openExcursionId: null, lastOutOfRange: false };
    const server = fakeServer({
      ...ANSWERS,
      'GET /api/v1/inventory/stores': [],
      'GET /api/v1/inventory/cold-chain/units': [off],
      'GET /api/v1/inventory/cold-chain/excursions': [],
      [`PUT /api/v1/inventory/cold-chain/units/${FRIDGE.id}`]: null,
    });
    stubBrowserApis();
    openScreen('/inventory/cold-chain');
    const user = userEvent.setup();
    expect(await screen.findByText('Out of use', {}, SLOW)).toBeInTheDocument();
    const puts = () => server.requests.filter((r) => r.method === 'PUT').map((r) => r.body as Record<string, unknown>);

    await user.click(screen.getByRole('button', { name: 'Edit' }));
    await user.click(within(await screen.findByRole('dialog', {}, SLOW)).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(puts()[0]).toMatchObject({ isActive: false }), SLOW);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument(), SLOW);

    // The page is back in the accessibility tree once the closed dialog has handed it back.
    await user.click(await screen.findByRole('button', { name: 'Edit' }, SLOW));
    await user.click(
      within(await screen.findByRole('dialog', {}, SLOW)).getByRole('button', { name: 'Put back in use' }),
    );
    await waitFor(() => expect(puts()[1]).toMatchObject({ isActive: true, outOfUseReason: null, version: 3 }), SLOW);
  });

  it('records a reading entered by hand', async () => {
    const server = open();
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'Record' }, SLOW));
    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.type(within(dialog).getByRole('spinbutton', { name: /Reading/ }), '6');
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));
    await waitFor(
      () =>
        expect(server.requests.find((r) => r.method === 'POST' && r.path.endsWith('/readings'))?.body).toEqual({
          celsius: 6,
          takenAt: null,
          note: null,
        }),
      SLOW,
    );
  });
});
