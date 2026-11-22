import { formatDateTime, useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, STAFF_USER, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import { AffectedAppointmentsDialog } from './AffectedAppointmentsDialog';
import type { AffectedAppointment, StrandedPatient, StrandedPatients } from './api';

// A doctor's leave, or a change to the doctor's sessions, strands bookings: saving it tells the patients, by SMS and
// WhatsApp, with a link to choose another time (a leave's at once, a session change's ten minutes later, unless a session
// covers the booking again by then), and the dialog lists every booking it strands, page by page, its time passed or not,
// with who was told, when, and each booking's own messages, or when they are to be, until each is moved or cancelled.
// Those a message did not reach can be told from here. Nothing is rebooked for them. The server is a fake.

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const EXCEPTION_ID = '0192a000-0000-7000-8000-00000000e101';
const SCHEDULE_ID = '0192a000-0000-7000-8000-00000000e102';
const DOCTOR_ID = '0192a000-0000-7000-8000-00000000e103';
const TOLD_AT = '2026-11-08T05:12:00Z';
const ASHA: AffectedAppointment = {
  id: '0192a000-0000-7000-8000-00000000e201',
  number: 'APT-2026-000311',
  patientId: '0192a000-0000-7000-8000-000000000001',
  patientName: 'Asha Devi',
  phoneMasked: '98XXXXXX10',
  startsAt: '2026-11-17T04:30:00Z',
  status: 'Booked',
};

const row = (appointment: AffectedAppointment, toldAt: string | null): StrandedPatient => ({
  appointmentId: appointment.id,
  number: appointment.number,
  patientId: appointment.patientId,
  patientName: appointment.patientName,
  phoneMasked: appointment.phoneMasked,
  startsAt: appointment.startsAt,
  status: 'Booked',
  toldAt,
  tellAt: null,
  notices: toldAt
    ? [
        { channel: 'Sms', status: 'Queued', error: null },
        { channel: 'WhatsApp', status: 'Suppressed', error: 'The number replied STOP' },
      ]
    : [],
  notToldReason: null,
  timePassed: false,
});

const stranded = (patch: Partial<StrandedPatients>, toldAt: string | null): StrandedPatients => ({
  exceptionId: EXCEPTION_ID,
  scheduleId: null,
  practitionerId: null,
  smsReady: true,
  smsNote: null,
  patients: [row(ASHA, toldAt)],
  page: 1,
  pageSize: 25,
  totalCount: 1,
  waitingToBeTold: toldAt ? 0 : 1,
  ...patch,
});

let server: ReturnType<typeof fakeServer>;

function showDialog(
  list: StrandedPatients | ((request: FakeRequest) => StrandedPatients),
  {
    exceptionId = EXCEPTION_ID,
    scheduleId = null,
    extraSessionsOf = null,
    affected = [ASHA],
    toTell = 0,
    tellAt = null,
    user = STAFF_USER,
  }: {
    exceptionId?: string | null;
    scheduleId?: string | null;
    extraSessionsOf?: string | null;
    affected?: AffectedAppointment[];
    toTell?: number;
    tellAt?: string | null;
    user?: AuthUser;
  } = {},
) {
  server = fakeServer({
    [`GET /api/v1/scheduling/exceptions/${EXCEPTION_ID}/stranded`]: list,
    [`POST /api/v1/scheduling/exceptions/${EXCEPTION_ID}/notify-patients`]: stranded({}, TOLD_AT),
    [`GET /api/v1/scheduling/schedules/${SCHEDULE_ID}/stranded`]: list,
    [`POST /api/v1/scheduling/schedules/${SCHEDULE_ID}/notify-patients`]: stranded(
      { exceptionId: null, scheduleId: SCHEDULE_ID },
      TOLD_AT,
    ),
    [`GET /api/v1/scheduling/practitioners/${DOCTOR_ID}/extra-sessions/stranded`]: list,
    [`POST /api/v1/scheduling/practitioners/${DOCTOR_ID}/extra-sessions/notify-patients`]: stranded(
      { exceptionId: null, practitionerId: DOCTOR_ID },
      TOLD_AT,
    ),
  });
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user,
    locked: false,
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <Hc360ThemeProvider>
        <AffectedAppointmentsDialog
          affected={affected}
          exceptionId={exceptionId}
          scheduleId={scheduleId}
          extraSessionsOf={extraSessionsOf}
          toTell={toTell}
          tellAt={tellAt}
          onClose={vi.fn()}
        />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the bookings a leave strands', () => {
  it('lists who was told when the leave was saved, on which day and channel, and what went wrong', async () => {
    showDialog(stranded({}, TOLD_AT));
    const dialog = await screen.findByRole('dialog');

    // The date as well as the time: a patient told last week is not the same as one told this morning.
    expect(await within(dialog).findByText(`Told ${formatDateTime(TOLD_AT)} · SMS, WhatsApp`)).toBeInTheDocument();
    expect(within(dialog).getByText('WhatsApp: suppressed (The number replied STOP)')).toBeInTheDocument();
    expect(within(dialog).getByText('1 appointment needs a new time')).toBeInTheDocument();
    // Everyone was told: there is nobody left to tell.
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
  });

  it('shows every booking, page by page, however many the leave strands', async () => {
    const user = userEvent.setup();
    const later: AffectedAppointment = {
      ...ASHA,
      id: '0192a000-0000-7000-8000-00000000e202',
      number: 'APT-2026-000312',
      patientName: 'Kumar Raj',
      startsAt: '2026-11-18T04:30:00Z',
    };
    showDialog((request) =>
      request.url.searchParams.get('page') === '2'
        ? stranded({ page: 2, totalCount: 26, patients: [row(later, '2026-11-08T05:12:00Z')] }, '2026-11-08T05:12:00Z')
        : stranded({ totalCount: 26 }, '2026-11-08T05:12:00Z'),
    );
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('26 appointments need a new time')).toBeInTheDocument();
    expect(within(dialog).getByText('Asha Devi')).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Next page' }));

    expect(await within(dialog).findByText('Kumar Raj')).toBeInTheDocument();
    const pages = server.requests
      .filter((r) => r.path.endsWith('/stranded'))
      .map((r) => r.url.searchParams.get('page'));
    expect(pages).toEqual(['1', '2']);
  });

  it('tells, in one action, the patients a message did not reach when the leave was saved', async () => {
    const user = userEvent.setup();
    // The list read again after telling says what the server now knows.
    showDialog(() =>
      server.requests.some((r) => r.method === 'POST') ? stranded({}, '2026-11-08T05:12:00Z') : stranded({}, null),
    );
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('Not told yet')).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Tell 1 patient by SMS/WhatsApp' }));

    expect(await within(dialog).findByText(/^Told .* · SMS, WhatsApp$/)).toBeInTheDocument();
    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Patients told', expect.any(String)));
    expect(server.requests.filter((r) => r.method === 'POST')).toHaveLength(1);
  });

  it('says when the SMS cannot go for want of a DLT template id', async () => {
    showDialog(stranded({ smsReady: false, smsNote: 'The SMS template has no DLT template id.' }, null));

    expect(await screen.findByText('The SMS template has no DLT template id.')).toBeInTheDocument();
    await expectNoAxeViolations(document.body);
  });

  it('opens from the leave with no list of its own, to come back to the bookings', async () => {
    showDialog(stranded({}, '2026-11-08T05:12:00Z'), { affected: [] });

    expect(await screen.findByText('Asha Devi')).toBeInTheDocument();
  });

  it('keeps a booking whose time has passed, for a new appointment, without asking to tell its patient', async () => {
    const passed: StrandedPatient = { ...row(ASHA, null), timePassed: true };
    showDialog(stranded({ patients: [passed], waitingToBeTold: 0 }, null));
    const dialog = await screen.findByRole('dialog');

    expect(await within(dialog).findByText('Time passed: book a new appointment')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Reschedule' })).toBeInTheDocument();
    expect(within(dialog).queryByText('Not told yet')).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
  });

  it('says the messages are on their way while the outbox queues them', async () => {
    const claimed = new Date(Date.now() - 60_000).toISOString();
    showDialog(stranded({ patients: [{ ...row(ASHA, null), tellAt: claimed }], waitingToBeTold: 0 }, null));
    const dialog = await screen.findByRole('dialog');

    expect(await within(dialog).findByText('Being told · messages on their way')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
  });

  it('says when a patient is to be told after the wait that follows a session change', async () => {
    const later = new Date(Date.now() + 9 * 60_000).toISOString();
    showDialog(
      stranded(
        {
          exceptionId: null,
          scheduleId: SCHEDULE_ID,
          patients: [{ ...row(ASHA, null), tellAt: later }],
          waitingToBeTold: 0,
        },
        null,
      ),
      { exceptionId: null, scheduleId: SCHEDULE_ID },
    );
    const dialog = await screen.findByRole('dialog');

    expect(await within(dialog).findByText(`To be told ${formatDateTime(later)}`)).toBeInTheDocument();
    expect(within(dialog).queryByText('Not told yet')).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
  });

  it('lists and tells the patients a changed or deleted session left without a session, as a leave does', async () => {
    const user = userEvent.setup();
    showDialog(
      () =>
        server.requests.some((r) => r.method === 'POST')
          ? stranded({ exceptionId: null, scheduleId: SCHEDULE_ID }, TOLD_AT)
          : stranded({ exceptionId: null, scheduleId: SCHEDULE_ID }, null),
      { exceptionId: null, scheduleId: SCHEDULE_ID },
    );
    const dialog = await screen.findByRole('dialog');
    expect(
      await within(dialog).findByText(/No session of the doctor covers these bookings any more/),
    ).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Tell 1 patient by SMS/WhatsApp' }));

    expect(await within(dialog).findByText(`Told ${formatDateTime(TOLD_AT)} · SMS, WhatsApp`)).toBeInTheDocument();
    expect(server.requests.map((r) => `${r.method} ${r.path}`)).toContain(
      `POST /api/v1/scheduling/schedules/${SCHEDULE_ID}/notify-patients`,
    );
    expect(server.requests.some((r) => r.path.includes('/exceptions/'))).toBe(false);
  });

  it('lists the bookings an edited session strands as the save returned them, with no list to read', async () => {
    showDialog(stranded({}, null), { exceptionId: null });

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Asha Devi')).toBeInTheDocument();
    expect(within(dialog).queryByText('Told')).not.toBeInTheDocument();
    expect(within(dialog).queryByText(/will be told at/)).not.toBeInTheDocument();
    expect(server.requests.filter((r) => r.path.endsWith('/stranded'))).toHaveLength(0);
  });

  it('says how many patients a session change will tell, and when, so a replacement session can be added first', async () => {
    const tellAt = new Date(Date.now() + 10 * 60_000).toISOString();
    const kumar: AffectedAppointment = {
      ...ASHA,
      id: '0192a000-0000-7000-8000-00000000e203',
      patientName: 'Kumar Raj',
    };
    showDialog(stranded({}, null), { exceptionId: null, affected: [ASHA, kumar], toTell: 2, tellAt });

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('2 appointments need a new time')).toBeInTheDocument();
    expect(within(dialog).getByText(`2 patients will be told at ${formatDateTime(tellAt)}`)).toBeInTheDocument();
    expect(within(dialog).getByText(/If the session's hours only moved, add the new session now/)).toBeInTheDocument();
    expect(within(dialog).getAllByRole('button', { name: 'Reschedule' })).toHaveLength(2);
    await expectNoAxeViolations(document.body);
  });

  it("lists and tells the bookings a doctor's extra sessions gave, once withdrawn or cut", async () => {
    const user = userEvent.setup();
    showDialog(
      () =>
        server.requests.some((r) => r.method === 'POST')
          ? stranded({ exceptionId: null, practitionerId: DOCTOR_ID }, TOLD_AT)
          : stranded({ exceptionId: null, practitionerId: DOCTOR_ID }, null),
      { exceptionId: null, extraSessionsOf: DOCTOR_ID, affected: [] },
    );
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText(/the doctor's extra sessions gave/)).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Tell 1 patient by SMS/WhatsApp' }));

    expect(await within(dialog).findByText(`Told ${formatDateTime(TOLD_AT)} · SMS, WhatsApp`)).toBeInTheDocument();
    expect(server.requests.map((r) => `${r.method} ${r.path}`)).toContain(
      `POST /api/v1/scheduling/practitioners/${DOCTOR_ID}/extra-sessions/notify-patients`,
    );
  });

  it("lets those who change the sessions read a session's list, and leaves moving and telling to the front office", async () => {
    showDialog(stranded({ exceptionId: null, scheduleId: SCHEDULE_ID }, null), {
      exceptionId: null,
      scheduleId: SCHEDULE_ID,
      affected: [],
      user: { ...STAFF_USER, permissions: ['scheduling.schedules.manage'] },
    });
    const dialog = await screen.findByRole('dialog');

    expect(await within(dialog).findByText('Not told yet')).toBeInTheDocument();
    expect(within(dialog).getByText('Ask the front office to move these appointments.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Reschedule' })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
    expect(server.requests.map((r) => `${r.method} ${r.path}`)).toEqual([
      `GET /api/v1/scheduling/schedules/${SCHEDULE_ID}/stranded`,
    ]);
  });

  it("lets those who change the schedules read a leave's list too, and leaves moving and telling to the front office", async () => {
    showDialog(stranded({}, null), {
      affected: [],
      user: { ...STAFF_USER, permissions: ['scheduling.schedules.manage'] },
    });
    const dialog = await screen.findByRole('dialog');

    expect(await within(dialog).findByText('Not told yet')).toBeInTheDocument();
    expect(within(dialog).getByText('Ask the front office to move these appointments.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Reschedule' })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Tell / })).not.toBeInTheDocument();
    expect(server.requests.map((r) => `${r.method} ${r.path}`)).toEqual([
      `GET /api/v1/scheduling/exceptions/${EXCEPTION_ID}/stranded`,
    ]);
  });

  it('has no accessibility problems', async () => {
    const { baseElement } = showDialog(stranded({}, null));
    await screen.findByText('Not told yet');
    await expectNoAxeViolations(baseElement);
  });
});
