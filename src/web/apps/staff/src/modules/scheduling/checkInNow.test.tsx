import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AVAILABILITY, CALENDAR_ANSWERS, DOCTORS, OPD, PATIENTS } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis, type FakeRequest } from '@/test/appScreen';
import type { AppointmentDetail, CheckInResult } from './api';

// N1 (functional review of 4 December 2026): after a desk booking, "Check in now" closed the success dialog by leaving
// the booking screen for the appointments list, and the check-in dialog it opened belongs to the booking screen, so it
// went too (in a browser, after about 50 ms) and the patient stayed booked. Here the check-in's answer is held while the
// dialog waits for it: the booking screen and the dialog must still be there, and once the answer comes, show the token.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const ASHA = PATIENTS[0]!;
const ANIL = DOCTORS[1]!;
const DOCTOR = AVAILABILITY[1]!;
const APPOINTMENT_ID = '0192a000-0000-7000-8000-000000000a51';
const CHECKED_IN: CheckInResult = {
  appointmentId: APPOINTMENT_ID,
  visitId: '0192a000-0000-7000-8000-000000000b51',
  visitNumber: 'OP2600231',
  tokenLabel: 'GM-014',
  linkedExistingVisit: false,
};

let letGo: () => void;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  // jsdom does no layout; the slot strip keeps the chosen day in view.
  Element.prototype.scrollIntoView = () => undefined;
});

afterEach(() => {
  letGo?.();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

/** The appointment the server books from the request: today, Booked, so the desk may check it in. */
function booked(request: FakeRequest): AppointmentDetail {
  const body = request.body as { startsAt: string; practitionerId: string; visitType: 'New'; channel: 'WalkIn' };
  return {
    id: APPOINTMENT_ID,
    number: 'AP2600140',
    facilityId: DOCTOR.slots[0]!.facilityId,
    patientId: ASHA.id,
    uhid: ASHA.uhid,
    patientName: ASHA.fullName,
    gender: ASHA.gender,
    age: ASHA.age,
    phone: null,
    practitionerId: body.practitionerId,
    practitionerName: DOCTOR.practitionerName,
    departmentId: OPD.id,
    departmentName: OPD.name,
    scheduleId: null,
    startsAt: body.startsAt,
    endsAt: body.startsAt,
    seatNumber: 1,
    status: 'Booked',
    channel: body.channel,
    visitType: body.visitType,
    isTelehealth: false,
    room: 'Room 5',
    reason: null,
    notes: null,
    bookedAt: new Date().toISOString(),
    confirmedAt: null,
    feeAmount: 500,
    paymentStatus: 'PayAtHospital',
    paymentProvider: null,
    gatewayOrderId: null,
    gatewayPaymentId: null,
    amountPaid: null,
    paidAt: null,
    visitId: null,
    checkedInAt: null,
    completedAt: null,
    noShowAt: null,
    cancelReasonCode: null,
    cancelReason: null,
    cancelledBy: null,
    cancelledAt: null,
    rescheduledFromId: null,
    rescheduledToId: null,
    waitlistEntryId: null,
    reminder24hSentAt: null,
    reminder2hSentAt: null,
    history: [],
    version: 1,
  };
}

/** Books Asha with Dr. Anil Rao at his first free time today, from the booking screen. */
async function bookAsha(user: UserEvent) {
  const picker = await screen.findByRole('combobox', { name: /^Patient/ }, SLOW);
  await user.type(picker, 'Asha');
  await user.click(await screen.findByRole('option', { name: /Asha/ }, SLOW));
  await user.selectOptions(await screen.findByRole('combobox', { name: 'Department' }, SLOW), OPD.id);
  await user.click(await screen.findByRole('radio', { name: new RegExp(ANIL.name) }, SLOW));
  const free = await waitFor(() => {
    const chips = screen
      .getAllByRole('button', { pressed: false })
      .filter((chip) => !chip.hasAttribute('disabled') && /^\d{1,2}:\d{2}/.test(chip.getAttribute('aria-label') ?? ''));
    expect(chips.length).toBeGreaterThan(0);
    return chips[0]!;
  }, SLOW);
  await user.click(free);
  const book = screen
    .getAllByRole('button', { name: 'Book appointment' })
    .find((b) => b.getAttribute('type') === 'submit')!;
  await waitFor(() => expect(book).toBeEnabled());
  await user.click(book);
  return screen.findByRole('dialog', { name: 'Appointment booked' }, SLOW);
}

describe('"Check in now" after a desk booking', SCREEN_TESTS, () => {
  it('checks the patient in on the booking screen, whatever the server takes to answer', async () => {
    const held = new Promise<CheckInResult>((resolve) => (letGo = () => resolve(CHECKED_IN)));
    const server = fakeServer({
      ...CALENDAR_ANSWERS,
      'POST /api/v1/scheduling/appointments': booked,
      [`POST /api/v1/scheduling/appointments/${APPOINTMENT_ID}/check-in`]: () => held,
    });
    const user = userEvent.setup();
    const { router } = openScreen('/scheduling/book');

    const success = await bookAsha(user);
    await user.click(within(success).getByRole('button', { name: 'Check in now' }));

    const checkIn = await screen.findByRole('dialog', { name: new RegExp(`^Check in ${ASHA.fullName}`) }, SLOW);
    await user.click(within(checkIn).getByRole('button', { name: 'Check in' }));
    await waitFor(
      () =>
        expect(server.requests.filter((r) => r.path.endsWith(`/${APPOINTMENT_ID}/check-in`))).toEqual([
          expect.objectContaining({ method: 'POST', body: expect.objectContaining({ issueToken: true }) }),
        ]),
      SLOW,
    );

    // While the server has not answered: still the booking screen, nowhere else to go, and the dialog waiting on it.
    await waitFor(() => expect(router.state.status).toBe('idle'), SLOW);
    expect(router.history.location.pathname).toBe('/scheduling/book');
    expect(router.state.location.pathname).toBe('/scheduling/book');
    expect(checkIn).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'Appointment booked' })).not.toBeInTheDocument();

    letGo();
    const done = await screen.findByRole('dialog', { name: 'Checked in' }, SLOW);
    expect(within(done).getByText(CHECKED_IN.tokenLabel!)).toBeInTheDocument();
    expect(router.history.location.pathname).toBe('/scheduling/book');
  });

  it('still goes to the appointments list, with the booking open, on "Done"', async () => {
    letGo = () => undefined;
    fakeServer({ ...CALENDAR_ANSWERS, 'POST /api/v1/scheduling/appointments': booked });
    const user = userEvent.setup();
    const { router } = openScreen('/scheduling/book');

    const success = await bookAsha(user);
    await user.click(within(success).getByRole('button', { name: 'Done' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/scheduling'), SLOW);
    expect(router.state.location.search).toMatchObject({ open: APPOINTMENT_ID });
  });
});
