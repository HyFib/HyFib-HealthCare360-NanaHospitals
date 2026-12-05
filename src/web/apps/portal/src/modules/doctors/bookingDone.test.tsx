import { FluentProvider } from '@fluentui/react-components';
import { useSession } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { createFakeFetch } from '@hc360/ui/testing/fake-api';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, RouterProvider } from '@tanstack/react-router';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useProfileStore } from '@/lib/profileStore';
import { portalTypeScale } from '@/lib/theme';
import type { PublicSlotDay } from '@/lib/types';
import { createPortalRouter } from '@/router';
import { APPOINTMENTS, DOCTOR_ID, PORTAL_ANSWERS, SLOT_DAYS, USER } from '@/test/fixtures';

// N5 (functional review of 4 December 2026): booking takes the last seat of its time, so the doctor's times, read again
// after the booking, no longer offer it. Once they did, the booking sheet showed nothing: neither "Appointment booked" nor
// "Payment received", and a patient who sees nothing may book and pay again. Here the times read again are held until the
// sheet says the appointment is booked, then let go with the seat taken: the sheet must still say so.

const SLOW = { timeout: 8000 };
const LAST_SEAT = SLOT_DAYS[0]!.slots.find((slot) => slot.seatsLeft === 1)!;
const SLOTS_PATH = `/api/v1/public/doctors/${DOCTOR_ID}/slots`;

let server: ReturnType<typeof createFakeFetch>;
let letGo: () => void;

beforeEach(() => {
  const taken: PublicSlotDay[] = SLOT_DAYS.map((day) => ({
    ...day,
    slots: day.slots.map((slot) => (slot.startsAt === LAST_SEAT.startsAt ? { ...slot, seatsLeft: 0 } : slot)),
  }));
  const held = new Promise<PublicSlotDay[]>((resolve) => (letGo = () => resolve(taken)));
  let read = 0;
  server = createFakeFetch({
    ...PORTAL_ANSWERS,
    // The first reading offers the last seat; any reading after the booking waits for the test, then shows it taken.
    [`GET ${SLOTS_PATH}`]: () => (read++ === 0 ? SLOT_DAYS : held),
    'POST /api/v1/portal/appointments': { appointment: APPOINTMENTS[0], payment: null, message: null },
  });
  useProfileStore.getState().select(null);
  vi.stubGlobal('fetch', vi.fn(server.fetch));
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
});

afterEach(() => {
  letGo();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  sessionStorage.clear();
});

function openDoctorAtLastSeat() {
  useSession.getState().setAuth({ accessToken: 'test-token', expiresAt: '2099-01-01T00:00:00Z', user: USER });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const path = `/portal/doctors/${DOCTOR_ID}?slot=${encodeURIComponent(LAST_SEAT.startsAt)}`;
  render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>
        <FluentProvider theme={portalTypeScale} style={{ backgroundColor: 'transparent' }}>
          <RouterProvider router={createPortalRouter(queryClient, createMemoryHistory({ initialEntries: [path] }))} />
        </FluentProvider>
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

/** The sheet says the appointment is booked: its title, and that the details went by SMS. */
const saysBooked = () =>
  screen.queryAllByRole('heading', { name: 'Appointment booked' }).length > 0 &&
  screen.queryByText(/We have sent the details by SMS/) !== null;

const slotReadings = () => server.requests.filter((r) => r.method === 'GET' && r.path === SLOTS_PATH).length;

describe('booking the last seat of a time', () => {
  it('still says the appointment is booked once the doctor’s times no longer offer it', async () => {
    const user = userEvent.setup();
    openDoctorAtLastSeat();
    await user.click(await screen.findByRole('button', { name: 'Continue' }, SLOW));
    const sheet = await screen.findByRole('dialog', {}, SLOW);

    await user.click(within(sheet).getByRole('button', { name: 'Book appointment' }));
    await waitFor(() => expect(saysBooked()).toBe(true), SLOW);
    await waitFor(() => expect(slotReadings()).toBeGreaterThanOrEqual(2), SLOW);

    // The times come back with the seat taken: the page no longer has it selected.
    letGo();
    await waitFor(
      () => expect(screen.queryByLabelText(/^Selected: /, { selector: '[aria-label]' })).not.toBeInTheDocument(),
      SLOW,
    );

    expect(saysBooked()).toBe(true);
  });
});
