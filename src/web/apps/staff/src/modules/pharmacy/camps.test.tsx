import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { StoreDto } from '@/modules/inventory/api';
import { PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as PHARMACY_RECORDS, CAMP, CAMPS } from '@/test/roleAccess/pharmacy';
import { RECORD_ID } from '@/test/roleAccessIds';
import { campReportSearch, campStores, stillOut, type CampIssueRequest } from './camps';

// Medicines given free of cost at a medical camp: the camps list, a camp opened with what it gave, the medicines that went
// out, what came back, and taking back what came home unused, sent as the server expects. No bill is made at any step.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  localStorage.clear();
});

describe('camp helpers', () => {
  it('counts what is still at the camp and never below nothing', () => {
    expect(stillOut({ quantity: 300, returnedQuantity: 40 })).toBe(260);
    expect(stillOut({ quantity: 10, returnedQuantity: 12 })).toBe(0);
  });

  it('takes the medicines from the OP pharmacy, not the IP pharmacy', () => {
    const store = (code: string) => ({ id: code, code, name: code, isActive: true }) as StoreDto;
    const op = store('OPPH');
    const ip = store('IPPH');
    expect(campStores([ip, op])).toEqual([op]);
    // A camp already planned from the IP pharmacy keeps it, and a hospital with no other pharmacy has it to choose.
    expect(campStores([ip, op], 'IPPH')).toEqual([ip, op]);
    expect(campStores([ip])).toEqual([ip]);
  });

  it('opens a camp report on the camp day', () => {
    expect(campReportSearch('2026-12-20')).toEqual({ period: 'custom', from: '2026-12-20', to: '2026-12-20' });
  });
});

describe('the medical camps screen', SCREEN_TESTS, () => {
  it('lists the camps and opens one with what it gave, at cost', async () => {
    stubBrowserApis();
    fakeServer({ ...PHARMACY_ANSWERS, ...PHARMACY_RECORDS });
    openScreen('/pharmacy/camps');

    const table = await screen.findByRole('table', { name: 'Medical camps' }, SLOW);
    expect(await within(table).findByText(CAMPS[0]!.name, {}, SLOW)).toBeInTheDocument();
    for (const camp of CAMPS) {
      expect(within(table).getByText(camp.name)).toBeInTheDocument();
    }

    await userEvent.setup().click(within(table).getByText(CAMPS[0]!.name));
    const drawer = await screen.findByRole('dialog', { name: `${CAMP.name} (${CAMP.number})` }, SLOW);
    expect(await within(drawer).findByRole('table', { name: 'Medicines given at the camp' }, SLOW)).toBeInTheDocument();
    expect(within(drawer).getByText(/Issue NHCI26000031/)).toBeInTheDocument();
    expect(within(drawer).getByRole('button', { name: 'Issue medicines' })).toBeInTheDocument();
    expect(within(drawer).getByRole('button', { name: 'Take back unused' })).toBeInTheDocument();
  });

  it('takes back what came home unused, line by line, with the reason', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`POST /api/v1/pharmacy/camps/${RECORD_ID}/issues/${CAMP.issues[0]!.id}/returns`]: null,
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/camps?id=${RECORD_ID}`);

    const drawer = await screen.findByRole('dialog', { name: `${CAMP.name} (${CAMP.number})` }, SLOW);
    await user.click(await within(drawer).findByRole('button', { name: 'Take back unused' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: /Take back unused from issue/ }, SLOW);
    const line = CAMP.issues[0]!.lines[0]!;
    const takeBack = within(dialog).getByRole('button', { name: 'Take back' });

    await user.type(within(dialog).getByRole('spinbutton', { name: `Quantity of ${line.itemName} back` }), '300');
    expect(await within(dialog).findByText('Max 260')).toBeInTheDocument();
    await user.clear(within(dialog).getByRole('spinbutton', { name: `Quantity of ${line.itemName} back` }));
    await user.type(within(dialog).getByRole('spinbutton', { name: `Quantity of ${line.itemName} back` }), '20');
    expect(takeBack).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Left over at the end of the camp');
    await user.click(takeBack);

    await waitFor(() =>
      expect(server.requests.find((r) => r.method === 'POST' && r.url.pathname.endsWith('/returns'))?.body).toEqual({
        lines: [{ campIssueLineId: line.id, quantity: 20 }],
        reason: 'Left over at the end of the camp',
      }),
    );
    expect(server.requests.some((r) => r.url.pathname.includes('/sales'))).toBe(false);
  });

  it('sends what goes to the camp free of cost, from the camp store', async () => {
    stubBrowserApis();
    const server = fakeServer({
      ...PHARMACY_ANSWERS,
      ...PHARMACY_RECORDS,
      [`POST /api/v1/pharmacy/camps/${RECORD_ID}/issues`]: {
        id: 'issue',
        number: 'NHCI26000032',
        costValue: 16,
        shortfalls: [],
      },
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/camps?id=${RECORD_ID}`);

    const drawer = await screen.findByRole('dialog', { name: `${CAMP.name} (${CAMP.number})` }, SLOW);
    await user.click(await within(drawer).findByRole('button', { name: 'Issue medicines' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: `Issue medicines to ${CAMP.name}` }, SLOW);
    const issue = within(dialog).getByRole('button', { name: 'Issue free of cost' });
    expect(issue).toBeDisabled();

    await user.type(within(dialog).getByRole('combobox', { name: 'Add a medicine' }), 'Paracetamol');
    await user.click(await screen.findByRole('option', { name: /Paracetamol/ }, SLOW));
    const quantity = await within(dialog).findByRole('spinbutton', { name: /^Quantity of Paracetamol/ }, SLOW);
    await user.type(quantity, '20');
    await user.click(issue);

    await waitFor(() => {
      const sent = server.requests.find((r) => r.method === 'POST' && r.url.pathname.endsWith('/issues'))?.body as
        CampIssueRequest | undefined;
      expect(sent?.storeId).toBe(CAMP.storeId);
      expect(sent?.lines).toHaveLength(1);
      expect(sent?.lines[0]?.quantity).toBe(20);
    });
  });
});
