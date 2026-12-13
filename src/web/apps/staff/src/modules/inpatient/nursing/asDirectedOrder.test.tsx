import { useSession } from '@hc360/core';
import type * as Core from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { isAsDirected } from '../nursingApi';
import { MedicationOrders } from './MedicationOrders';

// A new ward order "as directed" has no schedule of its own, so it must carry its limits, as one given when required does
// (SRS revision 2.7): the least hours between doses, the most doses in 24 hours, or both. The form asks for them, and does
// not send the order without one.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const ADMISSION_ID = '0192a000-0000-7000-8000-00000000c201';
const ORDERS = `/api/v1/nursing/admissions/${ADMISSION_ID}/medication-orders`;
const DRUG = 'Tab. Paracetamol 500 mg';

let server: ReturnType<typeof fakeServer>;
const posts = () => server.requests.filter((r) => r.method === 'POST');

/** The medicines tab, signed in as the doctor; the form open with the medicine and dose typed in. */
async function openForm() {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 8 * 3600_000,
    user: STAFF_USER,
    locked: false,
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Hc360ThemeProvider>
        <MedicationOrders admissionId={ADMISSION_ID} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
  const user = userEvent.setup();
  await user.click(await screen.findByRole('button', { name: 'Add ward order' }, SLOW));
  const dialog = await screen.findByRole('dialog', { name: 'Add ward medication order' });
  await user.type(within(dialog).getByRole('textbox', { name: /^Medicine/ }), DRUG);
  await user.type(within(dialog).getByRole('textbox', { name: /^Dose/ }), '1 tablet');
  const frequency = within(dialog).getByRole('combobox', { name: /^How often/ });
  await user.clear(frequency);
  await user.type(frequency, 'As directed');
  return { user, dialog };
}

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
  server = fakeServer({
    [`GET ${ORDERS}`]: [],
    'GET /api/v1/nursing/drugs': [],
    [`POST ${ORDERS}/check`]: { isBlocked: false, alerts: [] },
    [`POST ${ORDERS}`]: { id: '0192a000-0000-7000-8000-00000000c401' },
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a ward order as directed', () => {
  it('is read as the server reads it, whatever the spaces and case', () => {
    expect(['As directed', 'as-directed', 'AS DIRECTED', 'asdirected'].map(isAsDirected)).toEqual([
      true,
      true,
      true,
      true,
    ]);
    expect(['SOS', 'BD', 'As needed', ''].map(isAsDirected)).toEqual([false, false, false, false]);
  });
});

describe('the form for a ward order as directed', SCREEN_TESTS, () => {
  it('asks for the limits and does not send the order without one', async () => {
    const { user, dialog } = await openForm();

    expect(within(dialog).getByRole('spinbutton', { name: /^Least hours between doses/ })).toBeInTheDocument();
    expect(within(dialog).getByRole('spinbutton', { name: /^Most doses in 24 hours/ })).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'Add to chart' }));
    expect(
      (await within(dialog).findAllByText(/Enter the least hours between doses or the most doses/, {}, SLOW)).length,
    ).toBeGreaterThan(0);
    expect(posts()).toHaveLength(0);
  });

  it('sends the order with the limit it is given', async () => {
    const { user, dialog } = await openForm();

    await user.type(within(dialog).getByRole('spinbutton', { name: /^Most doses in 24 hours/ }), '3');
    await user.click(within(dialog).getByRole('button', { name: 'Add to chart' }));

    await vi.waitFor(() => expect(posts().length).toBeGreaterThanOrEqual(2), SLOW);
    expect(posts().at(-1)).toMatchObject({
      path: ORDERS,
      body: { frequency: 'As directed', minIntervalHours: null, maxDosesPer24Hours: 3 },
    });
  });
});
