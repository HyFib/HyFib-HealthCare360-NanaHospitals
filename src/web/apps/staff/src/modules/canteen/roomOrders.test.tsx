import type * as Core from '@hc360/core';
import { formatDate } from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import { ANSWERS } from '@/test/roleAccess/canteen';
import type { RoomOrderDto, RoomOrderStatus, RoomQrListDto } from './roomOrders';

// The canteen's board of food ordered from the beds' QR codes, and the administrator's page of the beds' codes
// (CAN-05), whole with the shell against a fake server: an order moves on a step at a time, handing it over says what
// went on the patient's bill, a cancellation says why and how, and a bed's code is made, renewed or retired.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ORDERS = ANSWERS['GET /api/v1/canteen/room-orders'] as RoomOrderDto[];
const CODES = ANSWERS['GET /api/v1/canteen/room-qr'] as RoomQrListDto;
const NEW_ORDER = ORDERS.find((o) => o.status === 'Placed')!;
const ON_THE_WAY = ORDERS.find((o) => o.status === 'OnTheWay')!;

const STEPPED: Record<string, RoomOrderStatus> = { accept: 'Accepted', dispatch: 'OnTheWay', deliver: 'Delivered' };

/** The order as the server returns it after a step: moved on, a version later, and charged once delivered. */
const stepped = (request: FakeRequest): RoomOrderDto | undefined => {
  const [orderId, step] = request.path.split('/').slice(-2);
  const order = ORDERS.find((o) => o.id === orderId);
  if (!order || !step) {
    return undefined;
  }
  const status = step === 'cancel' ? 'Cancelled' : STEPPED[step];
  return status
    ? {
        ...order,
        status,
        version: order.version + 1,
        chargedAmount: status === 'Delivered' ? order.amount : null,
      }
    : undefined;
};

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const posts = (server: ReturnType<typeof fakeServer>) =>
  server.requests.filter((r) => r.method === 'POST').map((r) => ({ path: r.path, body: r.body }));

describe('room orders board', SCREEN_TESTS, () => {
  it('shows what to check before serving, moves an order on, and says what delivering put on the bill', async () => {
    const user = userEvent.setup();
    const server = fakeServer({ ...ANSWERS, 'POST /api/v1/canteen/room-orders/*': stepped });
    openScreen('/canteen/room-orders');

    const table = await screen.findByRole('table', { name: 'Room orders to deliver' }, SLOW);
    const placed = (await within(table).findByText(NEW_ORDER.orderNumber, {}, SLOW)).closest('tr')!;
    expect(within(placed).getByText('New')).toBeInTheDocument();
    // Whom to serve and what to check first are in columns a narrow window keeps, the patient's with the bed.
    expect(within(placed).getByText('Check diet')).toBeInTheDocument();
    expect(within(placed).getByText('Ask the ward before serving: Diabetic diet')).toBeInTheDocument();
    expect(placed).toHaveTextContent('General Ward · Room 12 · Bed GW-12-1');
    expect(within(placed).getByText('Bed GW-12-1').closest('td')).toHaveTextContent(NEW_ORDER.patientName);
    expect(screen.getByRole('tab', { name: 'To deliver (2)' })).toBeInTheDocument();

    const going = within(table).getByText(ON_THE_WAY.orderNumber).closest('tr')!;
    expect(going).toHaveTextContent('General Ward · Room 14 · Bed GW-14-2');
    expect(going).toHaveTextContent('Ordered from General Ward · Room 9 · Bed GW-9-1: the patient has moved');
    expect(within(going).getByText('Isolation')).toBeInTheDocument();
    expect(within(going).getByText('Follow the ward’s precautions')).toBeInTheDocument();
    expect(within(going).queryByText('Check diet')).not.toBeInTheDocument();
    expect(within(going).getByText('Attendant’s food')).toBeInTheDocument();
    expect(within(going).getByText('Note: Less sugar in the tea')).toBeInTheDocument();

    await user.click(within(placed).getByRole('button', { name: 'Accept' }));
    await user.click(within(going).getByRole('button', { name: 'Delivered' }));

    // The toast, and its copy for screen readers.
    const delivered = await screen.findAllByText(`Order ${ON_THE_WAY.orderNumber} delivered`, {}, SLOW);
    expect(delivered.length).toBeGreaterThan(0);
    expect(screen.getAllByText(/^₹40\.00 added to the bill of Ravi Kumar\.$/).length).toBeGreaterThan(0);
    expect(posts(server)).toEqual([
      { path: `/api/v1/canteen/room-orders/${NEW_ORDER.id}/accept`, body: { version: 1 } },
      { path: `/api/v1/canteen/room-orders/${ON_THE_WAY.id}/deliver`, body: { version: 1 } },
    ]);
  });

  it('cancels an order turned down at the bed with the reason, and a new one as the canteen’s', async () => {
    const user = userEvent.setup();
    const server = fakeServer({ ...ANSWERS, 'POST /api/v1/canteen/room-orders/*': stepped });
    openScreen('/canteen/room-orders');

    const table = await screen.findByRole('table', { name: 'Room orders to deliver' }, SLOW);
    await within(table).findByText(ON_THE_WAY.orderNumber, {}, SLOW);

    // An order on its way is taken as turned down at the bed unless the canteen says otherwise.
    await user.click(within(table).getByRole('button', { name: `Cancel order ${ON_THE_WAY.orderNumber}` }));
    let dialog = await screen.findByRole('alertdialog', { name: `Cancel order ${ON_THE_WAY.orderNumber}?` });
    expect(within(dialog).getByRole('switch', { name: 'It was taken to the bed and turned down there' })).toBeChecked();
    await user.type(within(dialog).getByRole('textbox', { name: /Why is it cancelled/ }), 'Attendant had gone home');
    await user.click(within(dialog).getByRole('button', { name: 'Cancel order' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    // A new order has not gone out: there is nothing to turn down, so it is the canteen's.
    // The page is hidden from assistive technology until the closed dialog lets go of it.
    await user.click(await within(table).findByRole('button', { name: `Cancel order ${NEW_ORDER.orderNumber}` }));
    dialog = await screen.findByRole('alertdialog', { name: `Cancel order ${NEW_ORDER.orderNumber}?` });
    expect(within(dialog).queryByRole('switch')).not.toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Why is it cancelled/ }), 'Out of idli');
    await user.click(within(dialog).getByRole('button', { name: 'Cancel order' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    expect(posts(server)).toEqual([
      {
        path: `/api/v1/canteen/room-orders/${ON_THE_WAY.id}/cancel`,
        body: { reason: 'Attendant had gone home', notAccepted: true, version: 1 },
      },
      {
        path: `/api/v1/canteen/room-orders/${NEW_ORDER.id}/cancel`,
        body: { reason: 'Out of idli', notAccepted: false, version: 1 },
      },
    ]);
  });
});

describe('bed QR codes', SCREEN_TESTS, () => {
  it('makes codes for the beds without one, and renews a code only once the administrator confirms', async () => {
    const user = userEvent.setup();
    const [inUse, , withoutCode] = CODES.beds;
    const server = fakeServer({
      ...ANSWERS,
      'POST /api/v1/canteen/room-qr/generate': CODES,
      [`POST /api/v1/canteen/room-qr/${inUse!.code!.id}/rotate`]: { ...inUse!.code!, version: 2 },
    });
    openScreen('/canteen/room-qr');

    const table = await screen.findByRole('table', { name: 'Beds and their food ordering QR codes' }, SLOW);
    const first = (await within(table).findByText('GW-12-1', {}, SLOW)).closest('tr')!;
    expect(within(first).getByText('General Ward · Room 12')).toBeInTheDocument();
    expect(within(first).getByText('In use')).toBeInTheDocument();
    expect(within(first).getByText(`Since ${formatDate(inUse!.code!.issuedAt)}`)).toBeInTheDocument();
    expect(within(within(table).getByText('GW-12-2').closest('tr')!).getByText('Retired')).toBeInTheDocument();
    const isolation = within(table).getByText('GW-14-2').closest('tr')!;
    expect(within(isolation).getByText('No code')).toBeInTheDocument();
    expect(within(isolation).getByText('Isolation')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Print 1 card' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Make codes for 1 bed' }));
    await waitFor(() =>
      expect(posts(server)).toEqual([
        { path: '/api/v1/canteen/room-qr/generate', body: { bedIds: [withoutCode!.bedId] } },
      ]),
    );

    await user.click(within(first).getByRole('button', { name: 'New code' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Give bed GW-12-1 a new code?' });
    expect(within(dialog).getByText(/The card now at the bed stops working at once/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Make a new code' }));
    await waitFor(() => expect(posts(server)).toHaveLength(2));
    expect(posts(server)[1]).toEqual({
      path: `/api/v1/canteen/room-qr/${inUse!.code!.id}/rotate`,
      body: { version: 1 },
    });
  });

  it('warns that nothing can be printed until the portal address is set', async () => {
    fakeServer({ ...ANSWERS, 'GET /api/v1/canteen/room-qr': { ...CODES, portalReady: false } });
    openScreen('/canteen/room-qr');
    expect(await screen.findByText(/need the hospital's public portal address/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('portal.baseUrl')).toBeInTheDocument();
  });
});
