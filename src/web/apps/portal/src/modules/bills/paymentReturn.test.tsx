import { FluentProvider } from '@fluentui/react-components';
import { useSession } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { createFakeFetch, type FakeAnswers } from '@hc360/ui/testing/fake-api';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, RouterProvider } from '@tanstack/react-router';
import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useProfileStore } from '@/lib/profileStore';
import { portalTypeScale } from '@/lib/theme';
import type { PortalAppointment, PortalBillDetail, PortalStartedPayment } from '@/lib/types';
import { createPortalRouter } from '@/router';
import { APPOINTMENTS, BILLS, PORTAL_ANSWERS, USER } from '@/test/fixtures';

// The gateway's own (hosted) payment page sends every patient back to /payment-return. Nothing about the payment is kept
// in the browser (CodeQL's js/clear-text-storage-of-sensitive-data on the tab's old marker, docs/reviews/
// FIXES-2026-12-06.md): the page asks the server which payment was started last, opens that bill or appointment, and
// its page confirms the payment with the gateway (SRS PP-03).

const SLOW = { timeout: 8000 };
const LATEST = 'GET /api/v1/portal/payments/latest';
const BILL_ID = '0b6a3c8e-5d1f-4e2a-9c7b-1f2e3d4c5b6a';
const ORDER_ROW_ID = '7c1d2e3f-4a5b-4c6d-8e9f-0a1b2c3d4e5f';
const APPOINTMENT_ID = '3e2d1c0b-9a8f-4e7d-8c6b-5a4f3e2d1c0b';
const VERIFY_BILL = `POST /api/v1/portal/bills/${BILL_ID}/payments/${ORDER_ROW_ID}/verify`;
const VERIFY_APPOINTMENT = `POST /api/v1/portal/appointments/${APPOINTMENT_ID}/payment/verify`;

const BILL: PortalBillDetail = {
  ...BILLS[0]!,
  id: BILL_ID,
  grossAmount: 1250,
  discountAmount: 0,
  taxAmount: 0,
  roundOffAmount: 0,
  payerAmount: 0,
  lines: [],
  receipts: [],
  refunds: [],
};

/** An appointment the patient started paying for online and has not paid yet. */
const APPOINTMENT: PortalAppointment = { ...APPOINTMENTS[1]!, id: APPOINTMENT_ID };

const startedBill: PortalStartedPayment = {
  kind: 'Bill',
  billId: BILL_ID,
  orderRowId: ORDER_ROW_ID,
  appointmentId: null,
  startedAt: new Date().toISOString(),
};

const startedAppointment: PortalStartedPayment = {
  kind: 'Appointment',
  billId: null,
  orderRowId: null,
  appointmentId: APPOINTMENT_ID,
  startedAt: new Date().toISOString(),
};

let server: ReturnType<typeof createFakeFetch>;

function serve(answers: FakeAnswers) {
  server = createFakeFetch({
    ...PORTAL_ANSWERS,
    [`GET /api/v1/portal/bills/${BILL_ID}`]: BILL,
    [`GET /api/v1/portal/appointments/${APPOINTMENT_ID}`]: APPOINTMENT,
    ...answers,
  });
  vi.stubGlobal('fetch', vi.fn(server.fetch));
}

beforeEach(() => {
  useProfileStore.getState().select(null);
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
  vi.stubGlobal(
    'matchMedia',
    (query: string): MediaQueryList =>
      ({
        matches: false,
        media: query,
        onchange: null,
        addEventListener: () => undefined,
        removeEventListener: () => undefined,
        addListener: () => undefined,
        removeListener: () => undefined,
        dispatchEvent: () => false,
      }) as MediaQueryList,
  );
  vi.spyOn(window, 'scrollTo').mockImplementation(() => undefined);
  sessionStorage.clear();
  localStorage.clear();
});

afterEach(() => {
  useSession.getState().clear();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  sessionStorage.clear();
  localStorage.clear();
});

/** Opens the portal at `path`, signed in as the patient unless `signedIn` is false; resolves with its router. */
function openPortal(path: string, { signedIn = true } = {}) {
  if (signedIn) {
    useSession.getState().setAuth({ accessToken: 'test-token', expiresAt: '2099-01-01T00:00:00Z', user: USER });
  }
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createPortalRouter(queryClient, createMemoryHistory({ initialEntries: [`/portal${path}`] }));
  render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>
        <FluentProvider theme={portalTypeScale} style={{ backgroundColor: 'transparent' }}>
          <RouterProvider router={router} />
        </FluentProvider>
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
  return router;
}

const asked = (key: string) => server.requests.filter((request) => `${request.method} ${request.path}` === key).length;

describe('coming back from the gateway’s own payment page', () => {
  it('opens the bill the patient started paying last, confirms its order, then stops asking for it', async () => {
    serve({ [LATEST]: startedBill, [VERIFY_BILL]: { status: 'Paid', receiptId: 'rc9', dueAmount: 0 } });
    const router = openPortal('/payment-return');

    expect(await screen.findByText('Payment received. Your receipt is below.', {}, SLOW)).toBeInTheDocument();
    expect(router.state.location.pathname).toBe(`/bills/${BILL_ID}`);
    expect(asked(VERIFY_BILL)).toBe(1);
    // Its outcome is known: a reload shows the bill as it is, without confirming the payment again.
    await waitFor(() => expect(router.state.location.search).toEqual({}), SLOW);
    expect(screen.getByText('Payment received. Your receipt is below.')).toBeInTheDocument();
    // The return page took its place: Back does not lead to it again.
    expect(router.history.length).toBe(1);
  });

  it('keeps asking for a bill’s payment the gateway has not reported yet, so a reload checks it again', async () => {
    serve({ [LATEST]: startedBill, [VERIFY_BILL]: { status: 'Created', receiptId: null, dueAmount: 750 } });
    const router = openPortal('/payment-return');

    expect(await screen.findByRole('button', { name: 'Check payment status' }, SLOW)).toBeInTheDocument();
    expect(router.state.location.search).toEqual({ payment: ORDER_ROW_ID });
  });

  it('opens the appointment the patient started paying last, and confirms its payment', async () => {
    serve({ [LATEST]: startedAppointment, [VERIFY_APPOINTMENT]: { ...APPOINTMENT, paymentStatus: 'PaidOnline' } });
    const router = openPortal('/payment-return');

    await waitFor(() => expect(asked(VERIFY_APPOINTMENT)).toBe(1), SLOW);
    expect(router.state.location.pathname).toBe(`/appointments/${APPOINTMENT_ID}`);
    expect(await screen.findByText('Payment received. Thank you.', {}, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.search).toEqual({}), SLOW);
  });

  it('thanks the patient when nothing was started here within the hour', async () => {
    serve({ [LATEST]: null });
    const router = openPortal('/payment-return');

    expect(await screen.findByRole('heading', { name: 'Thank you' }, SLOW)).toBeInTheDocument();
    expect(asked(LATEST)).toBe(1);
    expect(router.state.location.pathname).toBe('/payment-return');
  });

  it('thanks someone who is not signed in here, without asking the server', async () => {
    // No refresh cookie: the session cannot be restored.
    serve({ [LATEST]: startedBill, 'POST /api/v1/auth/refresh': () => new Response(null, { status: 401 }) });
    openPortal('/payment-return', { signedIn: false });

    expect(await screen.findByRole('heading', { name: 'Thank you' }, SLOW)).toBeInTheDocument();
    expect(asked(LATEST)).toBe(0);
  });
});

describe('a bill or an appointment opened any other way', () => {
  it('confirms no payment on the bill', async () => {
    serve({ [LATEST]: startedBill, [VERIFY_BILL]: { status: 'Paid', receiptId: 'rc9', dueAmount: 0 } });
    openPortal(`/bills/${BILL_ID}`);

    expect(await screen.findByRole('button', { name: /^Pay .*750.* online$/ }, SLOW)).toBeInTheDocument();
    expect(asked(LATEST)).toBe(0);
    expect(asked(VERIFY_BILL)).toBe(0);
  });

  it('confirms no payment on the appointment', async () => {
    serve({ [LATEST]: startedAppointment, [VERIFY_APPOINTMENT]: { ...APPOINTMENT, paymentStatus: 'PaidOnline' } });
    openPortal(`/appointments/${APPOINTMENT_ID}`);

    expect(await screen.findAllByText(APPOINTMENT.number, {}, SLOW)).not.toHaveLength(0);
    expect(asked(LATEST)).toBe(0);
    expect(asked(VERIFY_APPOINTMENT)).toBe(0);
  });
});
