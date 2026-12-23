import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, RouterProvider } from '@tanstack/react-router';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest';
import { useLanguageStore } from '@/i18n';
import { useFeatureRefusals } from '@/lib/featureSwitches';
import { clearPreparedProofs } from '@/lib/proofOfWork';
import { createPortalRouter } from '@/router';
import type { PublicMenuItem, PublicRoomMenu, PublicRoomOrder } from './api';
import {
  cartLines,
  cartTotal,
  changeQuantity,
  forgetOrder,
  lineAmount,
  menuSections,
  REMEMBER_MAX,
  REMEMBER_MS,
  rememberedOrders,
  rememberOrder,
} from './model';

/**
 * Food ordered to the bed with the QR card at the bed (CAN-05), end to end in jsdom (router, layout, queries, i18n)
 * against a fake server: the page shows the bed and its menu without signing in, puts the order together, sends it with
 * a proof of work, follows it, and explains a bed with nobody in it, a card no longer in use and a canteen turned off.
 */

const TOKEN = 'Bed_0123456789abcdefgh';
const GONE = 'Old_0123456789abcdefgh';
const IDLI = '0199b0c4-0000-7000-8000-000000000001';
const DOSA = '0199b0c4-0000-7000-8000-000000000002';
const TEA = '0199b0c4-0000-7000-8000-000000000003';
const ORDER_ID = '0199b0c4-0000-7000-8000-0000000000a1';
const OLD_ORDER_ID = '0199b0c4-0000-7000-8000-0000000000a2';
const SLOW = { timeout: 8000 };

const PROOF_CHALLENGE = '1.roomorder.1.1.00.sig';
const SOLVED_PROOF = /^1\.roomorder\.1\.1\.00\.sig:\d+$/;

const item = (overrides: Partial<PublicMenuItem> & Pick<PublicMenuItem, 'id' | 'name'>): PublicMenuItem => ({
  category: 'Breakfast',
  price: 30,
  gstRate: 5,
  priceIncludesGst: true,
  isVeg: true,
  description: null,
  soldOut: false,
  ...overrides,
});

const MENU: PublicRoomMenu = {
  hospital: 'Nana Hospitals',
  ward: 'General Ward',
  room: '12',
  bed: '1',
  closed: null,
  dailyLimit: 2000,
  maxLines: 20,
  maxQuantity: 20,
  items: [
    item({ id: TEA, name: 'Masala tea', category: 'Beverages', price: 10, priceIncludesGst: false }),
    item({ id: IDLI, name: 'Idli (2)', description: 'With sambar and chutney' }),
    item({ id: DOSA, name: 'Masala dosa', price: 60, soldOut: true }),
  ],
};

const order = (overrides: Partial<PublicRoomOrder> = {}): PublicRoomOrder => ({
  id: ORDER_ID,
  orderNumber: 'NHRO26000050',
  status: 'Placed',
  for: 'Patient',
  placedAt: '2026-12-22T08:15:00+05:30',
  deliveredAt: null,
  cancelledAs: null,
  notes: null,
  amount: 70.5,
  chargedAmount: null,
  canCancel: true,
  lines: [
    { name: 'Idli (2)', quantity: 2, amount: 60 },
    { name: 'Masala tea', quantity: 1, amount: 10.5 },
  ],
  ...overrides,
});

const calls: { method: string; path: string; proof: string | null; language: string | null; body: unknown }[] = [];

/** What the server answers for the bed: its menu, or a refusal. */
let menuAnswer: () => Response;
/** The order as the server has it now (GET), and what placing an order answers. */
let current: PublicRoomOrder;
let placeAnswer: () => Response;
let cancelAnswer: () => Response;

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });
}

const notFound = () => json({ title: 'Not found', status: 404, detail: 'Not found.' }, 404);

const fakeServer = vi.fn(async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
  const url = new URL(
    typeof input === 'string' ? input : input instanceof URL ? input.href : input.url,
    'https://portal.test',
  );
  const method = (init?.method ?? 'GET').toUpperCase();
  const headers = new Headers(init?.headers);
  const path = url.pathname;
  calls.push({
    method,
    path,
    proof: headers.get('X-HC360-Proof'),
    language: headers.get('X-HC360-Language'),
    body: typeof init?.body === 'string' ? JSON.parse(init.body) : null,
  });
  if (path === '/api/v1/public/challenge') {
    return json({ required: true, challenge: PROOF_CHALLENGE, bits: 1, expiresAt: null });
  }
  if (path === '/api/v1/system/info') {
    return json({ facilityName: 'Nana Hospitals', features: { patientPortal: true, telehealth: true } });
  }
  const base = `/api/v1/public/room-orders/${TOKEN}`;
  if (path === base && method === 'GET') {
    return menuAnswer();
  }
  if (path === `${base}/orders` && method === 'POST') {
    return placeAnswer();
  }
  if (path === `${base}/orders/${current.id}` && method === 'GET') {
    return json(current);
  }
  if (path === `${base}/orders/${current.id}/cancel` && method === 'POST') {
    return cancelAnswer();
  }
  if (path.startsWith('/api/v1/auth/')) {
    return json({ title: 'Sign in', status: 401 }, 401);
  }
  return notFound();
});

function openAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const history = createMemoryHistory({ initialEntries: [path] });
  const router = createPortalRouter(queryClient, history);
  render(
    <QueryClientProvider client={queryClient}>
      <FluentProvider theme={webLightTheme}>
        <RouterProvider router={router} />
      </FluentProvider>
    </QueryClientProvider>,
  );
  return history;
}

const sent = (method: string, path: string) => calls.filter((call) => call.method === method && call.path === path);

beforeAll(() => {
  window.matchMedia ??= ((query: string) => ({
    matches: false,
    media: query,
    onchange: null,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
    addListener: () => undefined,
    removeListener: () => undefined,
    dispatchEvent: () => false,
  })) as typeof window.matchMedia;
  window.scrollTo = (() => undefined) as typeof window.scrollTo;
});

beforeEach(() => {
  calls.length = 0;
  menuAnswer = () => json(MENU);
  current = order();
  placeAnswer = () => json(current);
  cancelAnswer = () => {
    current = { ...current, status: 'Cancelled', cancelledAs: 'Orderer', canCancel: false };
    return json(current);
  };
  localStorage.clear();
  useFeatureRefusals.getState().clear();
  clearPreparedProofs();
  vi.stubGlobal('fetch', fakeServer);
});

afterEach(() => {
  useLanguageStore.getState().setLanguage('en');
});

afterAll(() => {
  // Kept stubbed between the tests: a proof still being solved when a test ends must not reach the real fetch.
  vi.unstubAllGlobals();
});

describe('room order model', () => {
  it('works out a line as the canteen bill does, the GST of an exclusive price rounded to the paisa', () => {
    expect(lineAmount({ price: 30, gstRate: 5, priceIncludesGst: true }, 2)).toBe(60);
    expect(lineAmount({ price: 10, gstRate: 5, priceIncludesGst: false }, 1)).toBe(10.5);
    // 3 × 33.33 = 99.99, and 18% of it is 17.9982, which is 18.00.
    expect(lineAmount({ price: 33.33, gstRate: 18, priceIncludesGst: false }, 3)).toBe(117.99);
    expect(lineAmount({ price: 10, gstRate: 2.5, priceIncludesGst: false }, 1)).toBe(10.25);
    // Half a paisa goes up, as the server's Money.Round does (MidpointRounding.AwayFromZero).
    expect(lineAmount({ price: 0.5, gstRate: 5, priceIncludesGst: false }, 1)).toBe(0.53);
    expect(lineAmount({ price: 12, gstRate: 0, priceIncludesGst: false }, 4)).toBe(48);
  });

  it('totals the order in the menu order, leaving out what has sold out', () => {
    const cart = { [DOSA]: 1, [TEA]: 1, [IDLI]: 2 };
    expect(cartLines(MENU, cart).map((line) => [line.item.name, line.quantity])).toEqual([
      ['Masala tea', 1],
      ['Idli (2)', 2],
    ]);
    expect(cartTotal(MENU, cart)).toBe(70.5);
    expect(cartTotal(MENU, {})).toBe(0);
  });

  it('keeps a quantity between none and the most the server takes of one item', () => {
    expect(changeQuantity({}, IDLI, 1, 3)).toEqual({ [IDLI]: 1 });
    expect(changeQuantity({ [IDLI]: 3 }, IDLI, 1, 3)).toEqual({ [IDLI]: 3 });
    expect(changeQuantity({ [IDLI]: 1, [TEA]: 2 }, IDLI, -1, 3)).toEqual({ [TEA]: 2 });
    expect(changeQuantity({}, IDLI, -1, 3)).toEqual({});
  });

  it('puts the menu in the order of the day, leaving out empty sections', () => {
    expect(menuSections(MENU.items).map((section) => [section.category, section.items.length])).toEqual([
      ['Breakfast', 2],
      ['Beverages', 1],
    ]);
  });

  it('remembers the orders this phone placed for a day, newest first, and forgets one on request', () => {
    const now = Date.parse('2026-12-22T09:00:00+05:30');
    rememberOrder(TOKEN, 'a', now - REMEMBER_MS - 1);
    rememberOrder(TOKEN, 'b', now - 3600_000);
    rememberOrder(TOKEN, 'c', now);
    expect(rememberedOrders(TOKEN, now)).toEqual(['c', 'b']);
    // Another bed's orders are kept apart.
    expect(rememberedOrders(GONE, now)).toEqual([]);
    forgetOrder(TOKEN, 'c');
    expect(rememberedOrders(TOKEN, now)).toEqual(['b']);
    for (let index = 0; index < REMEMBER_MAX + 2; index++) {
      rememberOrder(TOKEN, `n${index}`, now + index);
    }
    expect(rememberedOrders(TOKEN, now + 20)).toHaveLength(REMEMBER_MAX);
    expect(rememberedOrders(TOKEN, now + 20)[0]).toBe(`n${REMEMBER_MAX + 1}`);
    // Only ids are kept on the phone.
    expect(localStorage.getItem(`hc360:portal:room-orders:${TOKEN}`)).not.toMatch(/Idli|Kamala/);
  });

  it('reads storage that is not a list of orders as none', () => {
    localStorage.setItem(`hc360:portal:room-orders:${TOKEN}`, '{"id":1}');
    expect(rememberedOrders(TOKEN)).toEqual([]);
    localStorage.setItem(`hc360:portal:room-orders:${TOKEN}`, 'not json');
    expect(rememberedOrders(TOKEN)).toEqual([]);
  });
});

describe('room order page', () => {
  it('shows the bed and its menu without sign-in, and sends the order with a proof of work', async () => {
    const history = openAt(`/portal/room-order/${TOKEN}`);

    expect(await screen.findByRole('heading', { name: 'Order food to the bed', level: 1 }, SLOW)).toBeInTheDocument();
    expect((await screen.findByText('Bed 1')).parentElement).toHaveTextContent('General Ward · Room 12 · Bed 1');
    expect(screen.getByText('From the canteen of Nana Hospitals')).toBeInTheDocument();
    // The card is scanned again at the bed: its code stays in the address.
    expect(history.location.pathname).toBe(`/portal/room-order/${TOKEN}`);
    expect(screen.getByRole('heading', { name: 'Breakfast' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Tea, coffee and drinks' })).toBeInTheDocument();
    expect(screen.getByText('Sold out')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add Masala dosa' })).not.toBeInTheDocument();
    expect(screen.getByText('+ 5% GST')).toBeInTheDocument();
    expect(
      screen.getByText("Nothing to pay now: what is delivered is added to the patient's hospital bill."),
    ).toBeInTheDocument();
    expect(screen.getByText('Food ordered from this bed can come to at most ₹2,000 a day.')).toBeInTheDocument();

    // Nothing chosen yet.
    await userEvent.click(screen.getByRole('button', { name: 'Place order' }));
    expect(screen.getByText('Add at least one item.')).toBeInTheDocument();

    const add = screen.getByRole('button', { name: 'Add Idli (2)' });
    await userEvent.click(add);
    // The same button is now "one more", and keeps the focus.
    expect(add).toHaveAccessibleName('One more Idli (2)');
    expect(add).toHaveFocus();
    await userEvent.click(add);
    await userEvent.click(screen.getByRole('button', { name: 'Add Masala tea' }));
    const summary = screen.getByText('Your order').parentElement!;
    expect(within(summary).getByText('2 × Idli (2)')).toBeInTheDocument();
    expect(within(summary).getByText('₹70.50')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Place order' }));
    expect(screen.getByText('Choose who the food is for.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('radio', { name: 'The patient' }));
    expect(
      screen.getByText('The canteen checks food for the patient against the diet the doctor has set.'),
    ).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: /Anything the kitchen should know/ }), '  Less spicy  ');
    await userEvent.click(screen.getByRole('button', { name: 'Place order' }));

    expect(await screen.findByText('Order NHRO26000050 placed', {}, SLOW)).toBeInTheDocument();
    const [placed] = sent('POST', `/api/v1/public/room-orders/${TOKEN}/orders`);
    expect(placed?.body).toEqual({
      for: 'Patient',
      lines: [
        { menuItemId: TEA, quantity: 1 },
        { menuItemId: IDLI, quantity: 2 },
      ],
      notes: 'Less spicy',
    });
    // With the solved anti-automation challenge for room orders (SRS SEC-06).
    expect(placed?.proof).toMatch(SOLVED_PROOF);
    expect(sent('POST', '/api/v1/public/challenge')[0]?.body).toEqual({ action: 'roomorder', subject: null });

    // The order is followed on the page, and the phone remembers it.
    const mine = await screen.findByRole('region', { name: 'Your orders' });
    expect(within(mine).getByText('NHRO26000050')).toBeInTheDocument();
    expect(within(mine).getByText('Sent to the canteen')).toBeInTheDocument();
    expect(rememberedOrders(TOKEN)).toEqual([ORDER_ID]);
    // The form is empty again, ready for another order.
    expect(screen.getByRole('button', { name: 'Add Idli (2)' })).toBeInTheDocument();
  });

  it('cancels an order the kitchen has not taken yet, and charges nothing for it', async () => {
    rememberOrder(TOKEN, ORDER_ID);
    openAt(`/portal/room-order/${TOKEN}`);

    const mine = await screen.findByRole('region', { name: 'Your orders' }, SLOW);
    await userEvent.click(await within(mine).findByRole('button', { name: 'Cancel order' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel order NHRO26000050?' });
    expect(within(dialog).getByText('The canteen will not make it, and nothing is charged.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel order' }));

    expect(await within(mine).findByText('Cancelled')).toBeInTheDocument();
    expect(within(mine).getByText('You cancelled it. Nothing was charged for it.')).toBeInTheDocument();
    expect(sent('POST', `/api/v1/public/room-orders/${TOKEN}/orders/${ORDER_ID}/cancel`)).toHaveLength(1);
    expect(within(mine).queryByRole('button', { name: 'Cancel order' })).not.toBeInTheDocument();
    // The button that asked is gone: a keyboard or screen reader goes on from the order and its new state.
    expect(within(mine).getByText('NHRO26000050').parentElement).toHaveFocus();
  });

  it('goes back to the button when the order is kept', async () => {
    rememberOrder(TOKEN, ORDER_ID);
    openAt(`/portal/room-order/${TOKEN}`);

    const mine = await screen.findByRole('region', { name: 'Your orders' }, SLOW);
    await userEvent.click(await within(mine).findByRole('button', { name: 'Cancel order' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel order NHRO26000050?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Keep the order' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(within(mine).getByRole('button', { name: 'Cancel order' })).toHaveFocus();
    expect(sent('POST', `/api/v1/public/room-orders/${TOKEN}/orders/${ORDER_ID}/cancel`)).toHaveLength(0);
  });

  it('says so when the kitchen took the order on as it was being cancelled, and shows where it is now', async () => {
    const takenOn = "The kitchen has already taken this order on, so it can't be cancelled here.";
    cancelAnswer = () => {
      current = { ...current, status: 'Accepted', canCancel: false };
      return json({ title: 'Not allowed', status: 422, code: 'roomorder.taken_on', detail: takenOn }, 422);
    };
    rememberOrder(TOKEN, ORDER_ID);
    openAt(`/portal/room-order/${TOKEN}`);

    const mine = await screen.findByRole('region', { name: 'Your orders' }, SLOW);
    await userEvent.click(await within(mine).findByRole('button', { name: 'Cancel order' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel order NHRO26000050?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel order' }));

    expect(await within(mine).findByText(takenOn)).toBeInTheDocument();
    expect(await within(mine).findByText('Being made')).toBeInTheDocument();
    expect(within(mine).queryByRole('button', { name: 'Cancel order' })).not.toBeInTheDocument();
    expect(within(mine).getByText('NHRO26000050').parentElement).toHaveFocus();
  });

  it('follows an order on a phone that keeps nothing (private browsing, full storage) until the page is closed', async () => {
    const blocked = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('The quota has been exceeded.', 'QuotaExceededError');
    });
    onTestFinished(() => blocked.mockRestore());
    openAt(`/portal/room-order/${TOKEN}`);

    await userEvent.click(await screen.findByRole('button', { name: 'Add Idli (2)' }, SLOW));
    await userEvent.click(screen.getByRole('radio', { name: 'The patient' }));
    await userEvent.click(screen.getByRole('button', { name: 'Place order' }));

    const mine = await screen.findByRole('region', { name: 'Your orders' }, SLOW);
    expect(within(mine).getByText('NHRO26000050')).toBeInTheDocument();
    expect(within(mine).getByRole('button', { name: 'Cancel order' })).toBeInTheDocument();
    expect(rememberedOrders(TOKEN)).toEqual([]);
  });

  it('says the canteen will bring an order only while it is still coming', async () => {
    openAt(`/portal/room-order/${TOKEN}`);
    await userEvent.click(await screen.findByRole('button', { name: 'Add Idli (2)' }, SLOW));
    await userEvent.click(screen.getByRole('radio', { name: 'The patient' }));
    await userEvent.click(screen.getByRole('button', { name: 'Place order' }));
    expect(await screen.findByText('Order NHRO26000050 placed', {}, SLOW)).toBeInTheDocument();

    const mine = screen.getByRole('region', { name: 'Your orders' });
    await userEvent.click(within(mine).getByRole('button', { name: 'Cancel order' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel order NHRO26000050?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel order' }));

    expect(await within(mine).findByText('Cancelled')).toBeInTheDocument();
    expect(screen.queryByText('Order NHRO26000050 placed')).not.toBeInTheDocument();
  });

  it('shows what a delivered order added to the bill, without a way to cancel it', async () => {
    current = order({
      status: 'Delivered',
      canCancel: false,
      chargedAmount: 70.5,
      deliveredAt: '2026-12-22T08:40:00+05:30',
    });
    rememberOrder(TOKEN, ORDER_ID);
    openAt(`/portal/room-order/${TOKEN}`);

    const mine = await screen.findByRole('region', { name: 'Your orders' }, SLOW);
    expect(await within(mine).findByText('Delivered')).toBeInTheDocument();
    expect(within(mine).getByText('Added to the bill: ₹70.50')).toBeInTheDocument();
    expect(within(mine).queryByRole('button', { name: 'Cancel order' })).not.toBeInTheDocument();
  });

  it('forgets an order the server no longer answers for (the stay ended, or the bed has a new card)', async () => {
    rememberOrder(TOKEN, OLD_ORDER_ID);
    openAt(`/portal/room-order/${TOKEN}`);

    expect(await screen.findByRole('heading', { name: 'Breakfast' }, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(rememberedOrders(TOKEN)).toEqual([]));
    expect(screen.queryByRole('region', { name: 'Your orders' })).not.toBeInTheDocument();
  });

  it('says so when nobody is admitted in the bed, and asks for no proof', async () => {
    menuAnswer = () => json({ ...MENU, closed: 'noPatient', items: [] });
    openAt(`/portal/room-order/${TOKEN}`);

    expect(await screen.findByText('Food cannot be ordered from this bed now', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText("Nobody is admitted in this bed. Please ask at the nurses' station.")).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Place order' })).not.toBeInTheDocument();
    expect(sent('POST', '/api/v1/public/challenge')).toHaveLength(0);

    // Admitted meanwhile: "Try again" asks for the menu again.
    menuAnswer = () => json(MENU);
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('button', { name: 'Add Idli (2)' })).toBeInTheDocument();
  });

  it('says the code does not work for a card no longer in use', async () => {
    openAt(`/portal/room-order/${GONE}`);
    expect(await screen.findByText('This code does not work', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText("Please ask at the nurses' station for this bed's current card.")).toBeInTheDocument();
  });

  it('does not ask the server about an address that is not a card at all', async () => {
    openAt('/portal/room-order/not-a-card');
    expect(await screen.findByText('This code does not work', {}, SLOW)).toBeInTheDocument();
    expect(calls.some((call) => call.path.startsWith('/api/v1/public/room-orders/'))).toBe(false);
  });

  it('explains a canteen turned off, and leaves the rest of the portal on', async () => {
    menuAnswer = () =>
      json(
        {
          title: 'Canteen is turned off',
          status: 503,
          detail: 'This service is not available at the moment.',
          code: 'feature.disabled',
          data: { feature: 'canteen' },
        },
        503,
      );
    openAt(`/portal/room-order/${TOKEN}`);

    expect(await screen.findByText('Food cannot be ordered to the bed right now', {}, SLOW)).toBeInTheDocument();
    expect(useFeatureRefusals.getState().refused).toEqual({});
    // Answered once: a switched-off feature is the server's decision, not a dropped connection to retry.
    expect(sent('GET', `/api/v1/public/room-orders/${TOKEN}`)).toHaveLength(1);
  });

  it("shows the server's refusal in the language the person reads, and the menu as it is now", async () => {
    useLanguageStore.getState().setLanguage('hi');
    placeAnswer = () =>
      json(
        {
          title: 'Sold out',
          status: 422,
          detail: 'इडली (2) खत्म हो गई है। कृपया कुछ और चुनें।',
          code: 'roomorder.sold_out',
        },
        422,
      );
    openAt(`/portal/room-order/${TOKEN}`);

    expect(await screen.findByRole('heading', { name: 'बिस्तर पर खाना मँगाएँ', level: 1 }, SLOW)).toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: 'Idli (2) जोड़ें' }));
    await userEvent.click(screen.getByRole('radio', { name: /मेरे लिए/ }));
    await userEvent.click(screen.getByRole('button', { name: 'ऑर्डर करें' }));

    expect(await screen.findByText('इडली (2) खत्म हो गई है। कृपया कुछ और चुनें।', {}, SLOW)).toBeInTheDocument();
    const [placed] = sent('POST', `/api/v1/public/room-orders/${TOKEN}/orders`);
    expect(placed?.language).toBe('hi');
    expect(placed?.body).toMatchObject({ for: 'Attendant' });
    // The menu is asked for again, so what ran out shows as sold out.
    await waitFor(() => expect(sent('GET', `/api/v1/public/room-orders/${TOKEN}`).length).toBeGreaterThan(1));
    expect(rememberedOrders(TOKEN)).toEqual([]);
  });
});
