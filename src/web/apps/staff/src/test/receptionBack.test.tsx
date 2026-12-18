import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { DietTypeDto } from '@/modules/dietary/api';
import type { DisplayDepartment } from '@/modules/front-office/api';
import { FRONT_OFFICE_ANSWERS } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';

// Nana Hospitals reception checklist, Dec 2026. The desktop app runs full screen with the browser's Back keys off, so
// staff need a way back on every screen: the top bar's Back, Done after registering a patient, and Back on the waiting
// area display. A user who can read diets but not change them can open one to see it.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a way back on reception screens', SCREEN_TESTS, () => {
  it('goes back to the screen the desk came from', async () => {
    fakeServer(FRONT_OFFICE_ANSWERS);
    const user = userEvent.setup();
    const { router } = openScreen('/patients');
    await screen.findByRole('heading', { name: 'Patients', level: 1 }, SLOW);
    await router.navigate({ to: '/scheduling' });
    await waitFor(() => expect(router.state.location.pathname).toBe('/scheduling'));

    await user.click(screen.getByRole('button', { name: 'Back' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/patients'));
  });

  it('goes to the home page when the screen was opened first', async () => {
    fakeServer(FRONT_OFFICE_ANSWERS);
    const user = userEvent.setup();
    const { router } = openScreen('/patients');
    await user.click(await screen.findByRole('button', { name: 'Back' }, SLOW));

    await waitFor(() => expect(router.state.location.pathname).toBe('/'));
  });

  it('leaves the registration screen with Done once the patient is registered', async () => {
    fakeServer({
      ...FRONT_OFFICE_ANSWERS,
      'POST /api/v1/patients/duplicates': [],
      'POST /api/v1/patients': { id: '0192a000-0000-7000-8000-000000000009', uhid: 'NH26000301' },
    });
    const user = userEvent.setup();
    const { router } = openScreen('/patients');
    await screen.findByRole('heading', { name: 'Patients', level: 1 }, SLOW);
    await router.navigate({ to: '/patients/register' });
    await user.type(await screen.findByRole('textbox', { name: /^First name/ }, SLOW), 'Gnana');
    await user.type(screen.getByRole('textbox', { name: /^Last name/ }), 'Selvi');
    await user.click(screen.getByRole('radio', { name: 'Female' }));
    await user.click(screen.getByRole('radio', { name: 'Age only' }));
    await user.type(await screen.findByLabelText(/^Years/), '60');
    await user.type(screen.getByRole('textbox', { name: /^Mobile number/ }), '9876543210');
    await user.keyboard('{Control>}s{/Control}');

    const dialog = await screen.findByRole('dialog', { name: 'Patient registered' }, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Done' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/patients'));
    expect(screen.queryByRole('dialog', { name: 'Patient registered' })).not.toBeInTheDocument();
  });

  it('goes back from the waiting area display', async () => {
    const board: DisplayDepartment[] = [
      { departmentId: 'd1', departmentName: 'General Medicine', nowServing: [], upNext: [], waiting: 0 },
    ];
    fakeServer({ ...FRONT_OFFICE_ANSWERS, 'GET /api/v1/queue/display': board });
    const user = userEvent.setup();
    const { router } = openScreen('/scheduling');
    await screen.findByRole('button', { name: 'Back' }, SLOW);
    await router.navigate({ to: '/display/queue', search: { departments: 'abc-123' } });
    await screen.findByRole('region', { name: 'General Medicine' }, SLOW);

    await user.click(screen.getByRole('button', { name: 'Back' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/scheduling'));
  });
});

describe('diet types for those who cannot change them', SCREEN_TESTS, () => {
  it('opens a diet to read when the row is clicked', async () => {
    const soft: DietTypeDto = {
      id: '0192a000-0000-7000-8000-000000000701',
      code: 'SOFT',
      name: 'Soft diet',
      description: 'Easy to chew',
      category: 'ModifiedConsistency',
      chargeServiceItemId: null,
      chargeServiceCode: null,
      defaultMealSlots: 'Breakfast, Lunch',
      defaultMeals: ['Breakfast', 'Lunch'],
      displayOrder: 1,
      isActive: true,
      version: 1,
    };
    fakeServer({ ...FRONT_OFFICE_ANSWERS, 'GET /api/v1/dietary/diet-types': [soft] });
    const user = userEvent.setup();
    openScreen('/dietary/diet-types', {
      ...STAFF_USER,
      roles: ['Billing'],
      permissions: ['dietary.orders.read'],
    });
    await user.click(await screen.findByText('Soft diet', undefined, SLOW));

    const drawer = await screen.findByRole('dialog', { name: 'Soft diet' });
    expect(within(drawer).getByText('Easy to chew')).toBeInTheDocument();
    expect(within(drawer).getByText('Not charged')).toBeInTheDocument();
    expect(within(drawer).queryByRole('button', { name: /Save/ })).not.toBeInTheDocument();
    await user.click(within(drawer).getAllByRole('button', { name: 'Close' })[0]!);
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Soft diet' })).not.toBeInTheDocument());
  });
});
