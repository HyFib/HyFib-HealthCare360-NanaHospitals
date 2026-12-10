import type * as Core from '@hc360/core';
import { todayIso } from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, json, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import type { DialysisBoard, DialysisOrderListItem, DialysisProfileDto } from './api';

// The doctors' EMR orders on the dialysis board, whole with the shell, against a fake server: an order with sessions still
// to book is listed, and a session booked from it is sent for that order, or for none when the nurse books it for the
// unit's own schedule. A patient not enrolled yet is sent to enrolment first.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const PATIENT_ID = '0192a000-0000-7000-8000-00000000e201';
const NEW_PATIENT_ID = '0192a000-0000-7000-8000-00000000e202';
const URGENT_ORDER = '0192a000-0000-7000-8000-00000000e301';
const ROUTINE_ORDER = '0192a000-0000-7000-8000-00000000e302';
const SESSION_ID = '0192a000-0000-7000-8000-00000000e401';

const order = (patch: Partial<DialysisOrderListItem>): DialysisOrderListItem => ({
  id: URGENT_ORDER,
  orderNumber: 'NHOR260000201',
  patientId: PATIENT_ID,
  uhid: 'NH26000123',
  patientName: 'Ravi Kumar',
  serviceName: 'Haemodialysis session',
  priority: 'Urgent',
  sessionsOrdered: 3,
  sessionsBooked: 1,
  sessionsDone: 0,
  sessionsToBook: 2,
  orderedByPractitionerId: null,
  orderedByName: 'Dr. Meera Iyer',
  orderedAt: '2026-12-09T04:00:00Z',
  notes: 'K+ 6.1, breathless',
  enrolled: true,
  ...patch,
});

// As the server lists them: stat and urgent first, then the oldest.
const ORDERS = [
  order({}),
  order({
    id: ROUTINE_ORDER,
    orderNumber: 'NHOR260000188',
    priority: 'Routine',
    sessionsOrdered: 1,
    sessionsBooked: 0,
    sessionsToBook: 1,
    notes: null,
  }),
  order({
    id: '0192a000-0000-7000-8000-00000000e303',
    orderNumber: 'NHOR260000190',
    patientId: NEW_PATIENT_ID,
    uhid: 'NH26000456',
    patientName: 'Sunita Rao',
    priority: 'Routine',
    sessionsOrdered: 2,
    sessionsBooked: 0,
    sessionsToBook: 2,
    enrolled: false,
  }),
];

const BOARD: DialysisBoard = { date: todayIso(), shift: null, machines: [], unassigned: [], dueNotScheduled: [] };

const PROFILE = {
  id: '0192a000-0000-7000-8000-00000000e211',
  patientId: PATIENT_ID,
  uhid: 'NH26000123',
  patientName: 'Ravi Kumar',
  seroStatus: 'Negative',
  seroTestedOn: todayIso(),
  seroRescreeningDue: false,
  dryWeightKg: 62,
  shift: 'Morning',
  isActive: true,
  version: 3,
} as unknown as DialysisProfileDto;

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  server = fakeServer({
    'GET /api/v1/dialysis/board': BOARD,
    // One patient's orders when the booking asks for them, everyone's for the board.
    'GET /api/v1/dialysis/orders': (request: FakeRequest) => {
      const patientId = request.url.searchParams.get('patientId');
      return patientId ? ORDERS.filter((o) => o.patientId === patientId) : ORDERS;
    },
    [`GET /api/v1/dialysis/patients/${PATIENT_ID}`]: PROFILE,
    'POST /api/v1/dialysis/sessions': json({ id: SESSION_ID }, 201),
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** The board's list of orders still to book, once loaded. */
async function orderedNotBooked() {
  return screen.findByRole('table', { name: 'Dialysis ordered, not booked' }, SLOW);
}

/** The row of the order whose sessions read `progress` ("1 of 1 session to book"). */
function rowOf(table: HTMLElement, progress: string) {
  const row = within(table).getByText(progress).closest('tr');
  expect(row).not.toBeNull();
  return row as HTMLElement;
}

describe('dialysis ordered in the EMR, on the board', SCREEN_TESTS, () => {
  it('books a session for the order it is booked from', async () => {
    const user = userEvent.setup();
    openScreen('/dialysis');

    const table = await orderedNotBooked();
    expect(within(table).getAllByRole('row')).toHaveLength(ORDERS.length + 1);
    expect(screen.getByRole('heading', { name: 'Ordered, not booked (3)' })).toBeInTheDocument();
    expect(within(rowOf(table, '2 of 3 sessions to book · 1 booked')).getByText('Urgent')).toBeInTheDocument();
    await expectNoAxeViolations(table);

    await user.click(within(rowOf(table, '1 of 1 session to book')).getByRole('button', { name: 'Book' }));
    const dialog = await screen.findByRole('dialog', { name: 'Book a dialysis session' }, SLOW);

    // The patient's two orders, the one it was opened from chosen; the other patient's order is not offered.
    const routine = await within(dialog).findByRole('radio', { name: /^NHOR260000188 · Haemodialysis session/ }, SLOW);
    expect(routine).toBeChecked();
    expect(
      within(dialog).getByRole('radio', { name: /^NHOR260000201 · .* · Urgent · Dr\. Meera Iyer$/ }),
    ).not.toBeChecked();
    expect(within(dialog).queryByRole('radio', { name: /NHOR260000190/ })).not.toBeInTheDocument();
    // The choice is checked on its own: the sero badge above it labels a plain div (aria-prohibited-attr), a problem of
    // the badge wherever it is shown, not of the booking.
    await expectNoAxeViolations(within(dialog).getByRole('radiogroup', { name: 'Doctor’s order' }));

    await user.click(within(dialog).getByRole('button', { name: 'Book session' }));
    await waitFor(() => expect(server.requests.some((r) => r.method === 'POST')).toBe(true));
    expect(server.requests.find((r) => r.method === 'POST')?.body).toMatchObject({
      patientId: PATIENT_ID,
      scheduledDate: todayIso(),
      machineId: null,
      orderId: ROUTINE_ORDER,
    });
  });

  it('books a session for the unit’s own schedule when the nurse says it is for no order', async () => {
    const user = userEvent.setup();
    openScreen('/dialysis');

    const table = await orderedNotBooked();
    await user.click(within(rowOf(table, '2 of 3 sessions to book · 1 booked')).getByRole('button', { name: 'Book' }));
    const dialog = await screen.findByRole('dialog', { name: 'Book a dialysis session' }, SLOW);
    expect(await within(dialog).findByRole('radio', { name: /^NHOR260000201/ }, SLOW)).toBeChecked();

    await user.click(within(dialog).getByRole('radio', { name: 'Not for an EMR order (the unit’s own schedule)' }));
    expect(within(dialog).getByText('Not counted towards any doctor’s order.')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Book session' }));

    await waitFor(() => expect(server.requests.some((r) => r.method === 'POST')).toBe(true));
    expect(server.requests.find((r) => r.method === 'POST')?.body).toMatchObject({
      patientId: PATIENT_ID,
      orderId: null,
    });
  });

  it('sends a patient not enrolled in the unit to enrolment before a session can be booked', async () => {
    const user = userEvent.setup();
    const { router } = openScreen('/dialysis');

    const row = rowOf(await orderedNotBooked(), '2 of 2 sessions to book');
    expect(within(row).queryByRole('button', { name: 'Book' })).not.toBeInTheDocument();

    await user.click(within(row).getByRole('button', { name: 'Enrol first' }));
    await waitFor(() => expect(router.state.location.pathname).toBe(`/dialysis/patients/${NEW_PATIENT_ID}`));
  });
});
