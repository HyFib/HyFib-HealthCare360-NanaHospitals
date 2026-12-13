import type * as Core from '@hc360/core';
import { useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { OtCalendar, SafetyPhaseDto, SurgeryDetail, TheatreDto } from './api';
import { ScheduleDialog } from './BookingDialogs';
import { SurgeryStepper } from './SurgeryStepper';

// What the theatre is told on the day of surgery, against a fake server: completing the surgery says whether the OT
// charges reached the bill, as the server completes it whatever billing answers and keeps the outcome on the booking;
// moving a case whose WHO checks are under way says the checklist is done again for the new slot, as a postponement does.
// The toasts are outside the test.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const BOOKING_ID = '0192a000-0000-7000-8000-0000000a2001';
const THEATRE_ID = '0192a000-0000-7000-8000-0000000a2t01';
const SURGEON = '0192a000-0000-7000-8000-0000000a2d01';
const T = '2026-12-10T04:00:00Z';

const item = (key: string, done: boolean) => ({
  key,
  text: key,
  allowsNotApplicable: false,
  state: done ? ('Done' as const) : ('Pending' as const),
  remarks: null,
  recordedBy: done ? 'Sr. Anita Joseph' : null,
  recordedAt: done ? T : null,
});

const phase = (name: SafetyPhaseDto['phase'], items: boolean[]): SafetyPhaseDto => {
  const complete = items.every(Boolean);
  return {
    phase: name,
    isComplete: complete,
    completedAt: complete ? T : null,
    items: items.map((done, i) => item(`${name}-${i}`, done)),
  };
};

const BOOKING: SurgeryDetail = {
  id: BOOKING_ID,
  bookingNumber: 'NHOT2600077',
  patient: null,
  patientId: '0192a000-0000-7000-8000-0000000a2p01',
  admissionId: '0192a000-0000-7000-8000-0000000a2a01',
  visitId: null,
  orderItemId: null,
  procedureServiceItemId: null,
  procedureCode: null,
  procedureName: 'Laparoscopic appendicectomy',
  laterality: 'NotApplicable',
  diagnosis: 'Acute appendicitis',
  surgeonId: SURGEON,
  surgeonName: 'Dr. Arjun Rao',
  assistantIds: [],
  anaesthetistId: '0192a000-0000-7000-8000-0000000a2d02',
  anaesthetistName: 'Dr. Kavita Shah',
  anaesthesiaType: 'GA',
  priority: 'Elective',
  preferredDate: null,
  theatreId: THEATRE_ID,
  theatreName: 'OT 1',
  scheduledStart: '2026-12-11T03:30:00Z',
  scheduledEnd: '2026-12-11T05:00:00Z',
  status: 'Scheduled',
  receivedInPreOpAt: null,
  inRoomAt: null,
  startedAt: null,
  completedAt: null,
  preOpComplete: true,
  preOpChecklist: [],
  safetyChecklist: [phase('SignIn', [false, false]), phase('TimeOut', [false]), phase('SignOut', [false])],
  notes: null,
  cancelReason: null,
  postponeReason: null,
  postponeCount: 0,
  chargeStatus: 'NotDue',
  chargeError: null,
  version: 4,
  nurseId: null,
  nurseName: null,
  counts: [],
  countTallies: [],
  countDiscrepancies: [],
  checklistVoids: [],
};

/** In theatre: Sign-in, Time-out and Sign-out done, the incision made; the surgeon completes it. */
const SIGNED_OUT: SurgeryDetail = {
  ...BOOKING,
  status: 'InProgress',
  receivedInPreOpAt: T,
  inRoomAt: T,
  startedAt: '2026-12-10T04:20:00Z',
  safetyChecklist: [phase('SignIn', [true, true]), phase('TimeOut', [true]), phase('SignOut', [true])],
};

const THEATRES: TheatreDto[] = [
  {
    id: THEATRE_ID,
    code: 'OT1',
    name: 'OT 1',
    type: 'Major',
    equipment: [],
    location: null,
    displayOrder: 1,
    isActive: true,
    version: 1,
  },
];
const CALENDAR: OtCalendar = { from: '2026-12-11', to: '2026-12-11', theatres: [], awaitingSlot: [] };

const SURGEON_USER: AuthUser = {
  ...STAFF_USER,
  roles: ['Doctor'],
  practitionerId: SURGEON,
  permissions: ['ot.read', 'ot.bookings.manage', 'ot.checklists.record', 'ot.surgery.perform'],
};
/** Completes surgery, but leaves billing retries to the OT desk (`ot.bookings.manage`). */
const SURGEON_ONLY: AuthUser = { ...SURGEON_USER, permissions: ['ot.read', 'ot.surgery.perform'] };

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function show(node: ReactNode, signedIn: AuthUser) {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: signedIn,
    locked: false,
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>{node}</Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

/** Completes the surgery from the stepper's last step, with the booking as the server reads it afterwards. */
async function complete(after: SurgeryDetail | null, signedIn: AuthUser = SURGEON_USER) {
  const server = fakeServer({
    [`POST /api/v1/ot/bookings/${BOOKING_ID}/complete`]: null,
    ...(after ? { [`GET /api/v1/ot/bookings/${BOOKING_ID}`]: after } : {}),
  });
  const user = userEvent.setup();
  show(
    <SurgeryStepper
      booking={SIGNED_OUT}
      selected="complete"
      onSelect={vi.fn()}
      onAdvance={vi.fn()}
      onSchedule={vi.fn()}
    />,
    signedIn,
  );
  await user.click(await screen.findByRole('button', { name: 'Complete surgery (patient out)' }, SLOW));
  const confirm = await screen.findByRole('alertdialog', { name: 'Complete this surgery?' });
  await user.click(within(confirm).getByRole('button', { name: 'Complete surgery' }));
  return server;
}

const completed = (patch: Partial<SurgeryDetail>): SurgeryDetail => ({
  ...SIGNED_OUT,
  status: 'Completed',
  completedAt: '2026-12-10T05:10:00Z',
  ...patch,
});

describe('completing the surgery', SCREEN_TESTS, () => {
  it('says the OT charges were posted only when the booking says they were', async () => {
    const server = await complete(completed({ chargeStatus: 'Posted' }));

    await waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Surgery completed', 'OT charges were posted to the bill.'),
    );
    expect(notify.warning).not.toHaveBeenCalled();
    // The booking is read again after the completion: the completion itself answers nothing about billing.
    const sent = server.requests.map((r) => `${r.method} ${r.path}`);
    expect(sent.indexOf(`GET /api/v1/ot/bookings/${BOOKING_ID}`)).toBeGreaterThan(
      sent.indexOf(`POST /api/v1/ot/bookings/${BOOKING_ID}/complete`),
    );
  });

  it('says the surgery is completed but not billed when billing failed, and where it is retried', async () => {
    await complete(completed({ chargeStatus: 'Failed', chargeError: 'The IP bill of this stay is finalised' }));

    await waitFor(() =>
      expect(notify.warning).toHaveBeenCalledWith(
        'Surgery completed, but the OT charges were not posted',
        'The IP bill of this stay is finalised. The surgery is recorded. Use Retry billing on this record when billing is available again; nothing is billed twice.',
      ),
    );
    expect(notify.success).not.toHaveBeenCalled();
  });

  it('sends a surgeon who may not retry billing to the OT desk', async () => {
    await complete(completed({ chargeStatus: 'Failed', chargeError: null }), SURGEON_ONLY);

    await waitFor(() =>
      expect(notify.warning).toHaveBeenCalledWith(
        'Surgery completed, but the OT charges were not posted',
        'The surgery is recorded. The OT desk retries billing from this record when billing is available again; nothing is billed twice.',
      ),
    );
  });

  it('claims nothing about billing when the booking cannot be read again', async () => {
    await complete(null);

    await waitFor(() =>
      expect(notify.info).toHaveBeenCalledWith(
        'Surgery completed',
        'Check Details and billing to see whether the OT charges were posted.',
      ),
    );
    expect(notify.success).not.toHaveBeenCalled();
    expect(notify.error).not.toHaveBeenCalled();
  });
});

describe('moving a scheduled case to another slot', SCREEN_TESTS, () => {
  const open = (booking: SurgeryDetail) => {
    fakeServer({ 'GET /api/v1/ot/theatres': THEATRES, 'GET /api/v1/ot/calendar': CALENDAR });
    show(<ScheduleDialog booking={booking} onClose={vi.fn()} />, SURGEON_USER);
    return screen.findByRole('dialog', { name: /^Move to another slot/ }, SLOW);
  };

  it('says the WHO checklist recorded for the slot is done again, and the pre-operative checklist kept', async () => {
    const dialog = await open({
      ...BOOKING,
      inRoomAt: T,
      safetyChecklist: [phase('SignIn', [true, true]), phase('TimeOut', [true, false]), phase('SignOut', [false])],
    });

    expect(within(dialog).getByText('The WHO checklist will be done again')).toBeInTheDocument();
    expect(
      within(dialog).getByText(
        /^Checks of the WHO Sign-in and WHO Time-out are recorded for this slot\. Moving the operation to another theatre or start resets the WHO checklist and the time into theatre, because its checks are valid only for the slot they are done for\. The pre-operative checklist is kept\.$/,
      ),
    ).toBeInTheDocument();
  });

  it('names a Sign-in only begun, without a time into theatre', async () => {
    const dialog = await open({
      ...BOOKING,
      safetyChecklist: [phase('SignIn', [true, false]), phase('TimeOut', [false]), phase('SignOut', [false])],
    });

    expect(
      within(dialog).getByText(
        /^Checks of the WHO Sign-in are recorded for this slot\. .* resets the WHO checklist, because/,
      ),
    ).toBeInTheDocument();
  });

  it('warns of nothing when no WHO check is recorded yet', async () => {
    const dialog = await open(BOOKING);

    expect(within(dialog).getByRole('button', { name: 'Move surgery' })).toBeInTheDocument();
    expect(within(dialog).queryByText('The WHO checklist will be done again')).not.toBeInTheDocument();
  });
});
