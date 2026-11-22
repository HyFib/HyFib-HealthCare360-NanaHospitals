import type * as Core from '@hc360/core';
import type { AuthUser } from '@hc360/core';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { DOCTORS, OPD } from '@/test/accessibility/fixtures/frontOffice';
import { FACILITY_ID, fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { ScheduleDto, ScheduleExceptionDto, StrandedPatients, StrandedSession } from './api';

// PMS-01, the doctor schedules screen: a change to the doctor's sessions strands the bookings no session covers any more,
// whichever session they were taken from. Each session opens the bookings it takes away, as a leave's row does, and the
// sessions changed or deleted with bookings still to move are listed, so a deleted session's list, gone from the week, is
// reached too, and so are the bookings a doctor's extra sessions gave, withdrawn or cut since. The front office moves the
// bookings; those who change the schedules see every list as well, a leave's included. The server is a fake.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const MONDAY: ScheduleDto = {
  id: '0192a000-0000-7000-8000-00000000c101',
  facilityId: FACILITY_ID,
  practitionerId: DOCTORS[0]!.id,
  practitionerName: 'Dr. Meera Iyer',
  departmentId: OPD.id,
  departmentName: OPD.name,
  weekday: 'Monday',
  startTime: '09:00:00',
  endTime: '11:00:00',
  slotMinutes: 15,
  capacityPerSlot: 1,
  slotsPerSession: 8,
  mode: 'InPerson',
  room: 'OPD-1',
  effectiveFrom: '2026-01-01',
  effectiveTo: null,
  isActive: true,
  notes: null,
  version: 4,
};

const DELETED: StrandedSession = {
  scheduleId: '0192a000-0000-7000-8000-00000000c102',
  practitionerId: DOCTORS[1]!.id,
  practitionerName: 'Dr. Anil Rao',
  weekday: 'Sunday',
  startTime: '14:00:00',
  endTime: '16:00:00',
  deleted: true,
  isActive: true,
  totalCount: 2,
  waitingToBeTold: 1,
};

const EXTRA: StrandedSession = {
  scheduleId: null,
  practitionerId: DOCTORS[0]!.id,
  practitionerName: 'Dr. Meera Iyer',
  weekday: null,
  startTime: null,
  endTime: null,
  deleted: false,
  isActive: false,
  totalCount: 1,
  waitingToBeTold: 0,
};

const LEAVE: ScheduleExceptionDto = {
  id: '0192a000-0000-7000-8000-00000000c103',
  practitionerId: DOCTORS[0]!.id,
  practitionerName: 'Dr. Meera Iyer',
  facilityId: null,
  type: 'Leave',
  fromDate: '2026-12-07',
  toDate: '2026-12-08',
  isAllDay: true,
  startTime: null,
  endTime: null,
  reason: 'Conference',
  departmentId: null,
  slotMinutes: null,
  capacityPerSlot: null,
  mode: null,
  room: null,
  version: 2,
};

const listOf = (scheduleId: string | null, patientName: string): StrandedPatients => ({
  exceptionId: null,
  scheduleId,
  practitionerId: null,
  smsReady: true,
  smsNote: null,
  patients: [
    {
      appointmentId: '0192a000-0000-7000-8000-00000000c201',
      number: 'APT-2026-000411',
      patientId: '0192a000-0000-7000-8000-000000000001',
      patientName,
      phoneMasked: '98XXXXXX10',
      startsAt: '2026-11-29T09:00:00Z',
      status: 'Booked',
      toldAt: null,
      tellAt: null,
      notices: [],
      notToldReason: null,
      timePassed: false,
    },
  ],
  page: 1,
  pageSize: 25,
  totalCount: 1,
  waitingToBeTold: 1,
});

const user = (permissions: string[]): AuthUser => ({
  ...STAFF_USER,
  id: '0192a000-0000-7000-8000-0000000000a3',
  userName: 'priya.nair',
  displayName: 'Priya Nair',
  practitionerId: null,
  roles: ['Custom'],
  permissions,
});

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  server = fakeServer({
    'GET /api/v1/masters/lookups/departments': [OPD],
    'GET /api/v1/masters/lookups/practitioners': DOCTORS,
    'GET /api/v1/scheduling/schedules': [MONDAY],
    'GET /api/v1/scheduling/exceptions': [LEAVE],
    'GET /api/v1/scheduling/schedules/stranded': [DELETED, EXTRA],
    [`GET /api/v1/scheduling/schedules/${MONDAY.id}/stranded`]: listOf(MONDAY.id, 'Asha Devi'),
    [`GET /api/v1/scheduling/schedules/${DELETED.scheduleId}/stranded`]: listOf(DELETED.scheduleId, 'Kumar Raj'),
    [`GET /api/v1/scheduling/practitioners/${EXTRA.practitionerId}/extra-sessions/stranded`]: {
      ...listOf(null, 'Lakshmi Bai'),
      practitionerId: EXTRA.practitionerId,
    },
    [`GET /api/v1/scheduling/exceptions/${LEAVE.id}/stranded`]: {
      ...listOf(null, 'Gopal Krishnan'),
      exceptionId: LEAVE.id,
    },
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const strandedListsRead = () =>
  server.requests
    .filter((r) => /\/[^/]+\/stranded$/.test(r.path) && !r.path.endsWith('/schedules/stranded'))
    .map((r) => r.path);

describe('the bookings a session change takes away, on the schedules screen (PMS-01)', SCREEN_TESTS, () => {
  it("opens a session's list from the session, as a leave's from its row", async () => {
    const actions = userEvent.setup();
    openScreen('/scheduling/schedules');

    await actions.click(
      await screen.findByRole('button', { name: /^Bookings the session Dr\. Meera Iyer, Monday .* takes away$/ }, SLOW),
    );

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByText('Asha Devi')).toBeInTheDocument();
    expect(within(dialog).getByText(/No session of the doctor covers these bookings any more/)).toBeInTheDocument();
    expect(strandedListsRead()).toEqual([`/api/v1/scheduling/schedules/${MONDAY.id}/stranded`]);
  });

  it("lists the sessions changed or deleted with bookings to move, and opens a deleted session's list", async () => {
    const actions = userEvent.setup();
    openScreen('/scheduling/schedules');

    const table = await screen.findByRole('table', { name: 'Sessions changed or deleted with bookings to move' }, SLOW);
    const row = within(table).getByText('Dr. Anil Rao').closest('tr') as HTMLElement;
    expect(within(row).getByText('Deleted')).toBeInTheDocument();
    expect(within(row).getByText('2 need a new time · 1 not told yet')).toBeInTheDocument();

    await actions.click(
      within(row).getByRole('button', { name: /^Bookings the deleted session of Dr\. Anil Rao, Sunday/ }),
    );

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByText('Kumar Raj')).toBeInTheDocument();
    expect(strandedListsRead()).toEqual([`/api/v1/scheduling/schedules/${DELETED.scheduleId}/stranded`]);
    await expectNoAxeViolations();
  });

  it("lists the bookings a doctor's extra sessions gave, withdrawn or cut, and opens their list", async () => {
    const actions = userEvent.setup();
    openScreen('/scheduling/schedules');

    const table = await screen.findByRole('table', { name: 'Sessions changed or deleted with bookings to move' }, SLOW);
    const row = within(table).getByText('Extra sessions').closest('tr') as HTMLElement;
    expect(within(row).getByText('Dr. Meera Iyer')).toBeInTheDocument();
    expect(within(row).getByText('Withdrawn or cut')).toBeInTheDocument();
    expect(within(row).getByText('1 needs a new time')).toBeInTheDocument();

    await actions.click(
      within(row).getByRole('button', {
        name: 'Bookings the extra sessions of Dr. Meera Iyer, withdrawn or cut, took away',
      }),
    );

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByText('Lakshmi Bai')).toBeInTheDocument();
    expect(within(dialog).getByText(/the doctor's extra sessions gave/)).toBeInTheDocument();
    expect(strandedListsRead()).toEqual([
      `/api/v1/scheduling/practitioners/${EXTRA.practitionerId}/extra-sessions/stranded`,
    ]);
    await expectNoAxeViolations();
  });

  it('gives the front office, who may not change the sessions, the list to move the bookings from', async () => {
    const actions = userEvent.setup();
    openScreen('/scheduling/schedules', user(['scheduling.appointments.read', 'scheduling.appointments.manage']));

    const open = await screen.findByRole(
      'button',
      { name: /^Bookings the session Dr\. Meera Iyer, Monday .* takes away$/ },
      SLOW,
    );
    expect(screen.queryByRole('button', { name: /^Dr\. Meera Iyer, Monday .*\. Edit\.$/ })).not.toBeInTheDocument();
    expect(
      await screen.findByRole('table', { name: 'Sessions changed or deleted with bookings to move' }),
    ).toBeInTheDocument();
    await actions.click(open);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByRole('button', { name: 'Reschedule' })).toBeInTheDocument();
  });

  it('gives those who change the sessions the list too, to read', async () => {
    const actions = userEvent.setup();
    openScreen('/scheduling/schedules', user(['scheduling.schedules.manage']));

    await actions.click(
      await screen.findByRole('button', { name: /^Bookings the session Dr\. Meera Iyer, Monday .* takes away$/ }, SLOW),
    );

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByText('Asha Devi')).toBeInTheDocument();
    expect(within(dialog).getByText('Ask the front office to move these appointments.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Reschedule' })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
  });

  it("gives those who change the sessions a leave's list too, to read, as a session's", async () => {
    const actions = userEvent.setup();
    openScreen('/scheduling/schedules', user(['scheduling.schedules.manage']));

    await actions.click(
      await screen.findByRole('button', { name: 'Bookings the leave of Dr. Meera Iyer takes away' }, SLOW),
    );

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByText('Gopal Krishnan')).toBeInTheDocument();
    expect(within(dialog).getByText('Ask the front office to move these appointments.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
    expect(strandedListsRead()).toEqual([`/api/v1/scheduling/exceptions/${LEAVE.id}/stranded`]);
  });

  it('shows neither to staff who only read the calendar', async () => {
    openScreen('/scheduling/schedules', user(['scheduling.appointments.read']));

    expect(await screen.findByRole('heading', { name: 'Weekly sessions' }, SLOW)).toBeInTheDocument();
    expect((await screen.findAllByText('8 × 15 min · OPD-1', {}, SLOW)).length).toBe(1);
    expect(screen.queryByRole('button', { name: /takes away$/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Bookings the leave/ })).not.toBeInTheDocument();
    expect(
      screen.queryByRole('table', { name: 'Sessions changed or deleted with bookings to move' }),
    ).not.toBeInTheDocument();
    expect(server.requests.some((r) => r.path.endsWith('/schedules/stranded'))).toBe(false);
  });
});
