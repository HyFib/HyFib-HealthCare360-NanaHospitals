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
import type { MedicationOrderDto, WardAntimicrobialRequest } from '../nursingApi';
import { MedicationOrders } from './MedicationOrders';

// A ward order of a restricted antibiotic shows the stewardship request on the medicines tab: where it stands, and what it
// holds back once the first 24 hours have passed.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const ADMISSION_ID = '0192a000-0000-7000-8000-00000000f201';
const ORDERS = `/api/v1/nursing/admissions/${ADMISSION_ID}/medication-orders`;

const request = (more: Partial<WardAntimicrobialRequest> = {}): WardAntimicrobialRequest => ({
  approvalId: '0192a000-0000-7000-8000-00000000f101',
  antimicrobial: 'Meropenem',
  group: 'Watch',
  status: 'Pending',
  approvalDueBy: new Date(Date.now() + 18 * 3_600_000).toISOString(),
  approvalOverdue: false,
  reviewDue: false,
  justified: false,
  decisionNotes: null,
  ...more,
});

const meropenem = (stewardship: WardAntimicrobialRequest | null): MedicationOrderDto => ({
  id: '0192a000-0000-7000-8000-00000000f102',
  prescriptionId: null,
  drugItemId: null,
  drugName: 'Inj. Meropenem 1 g',
  genericName: 'Meropenem',
  strength: '1 g',
  dose: '1 g',
  route: 'IV',
  frequency: 'TDS',
  durationDays: 5,
  startAt: new Date().toISOString(),
  endAt: null,
  instructions: null,
  isControlledDrug: false,
  isHighAlert: false,
  isAsNeeded: false,
  source: 'Manual',
  status: 'Active',
  lastDispensedAt: null,
  stoppedAt: null,
  stopReason: null,
  roundTimes: ['06:00:00', '14:00:00', '22:00:00'],
  mode: 'Written',
  isEmergency: false,
  orderedByPractitionerId: STAFF_USER.practitionerId,
  orderedByName: 'Dr. Meera Iyer',
  enteredByName: 'Dr. Meera Iyer',
  awaitingCountersignature: false,
  countersignDueAt: null,
  countersignOverdue: false,
  countersignedAt: null,
  countersignedByName: null,
  stopPending: false,
  stopRequestedAt: null,
  stopRequestedByName: null,
  stopRequestReason: null,
  stopCountersignOverdue: false,
  dosesHeld: false,
  canCountersign: false,
  version: 1,
  stewardship,
});

/** The night nurse: keeps the MAR, prescribes nothing, so she writes the doctor's order as a verbal one. */
const NURSE: Core.AuthUser = {
  ...STAFF_USER,
  id: '0192a000-0000-7000-8000-00000000f601',
  displayName: 'Sr. Kavita Pawar',
  roles: ['Nurse'],
  practitionerId: null,
  permissions: ['nursing.mar', 'nursing.chart', 'inpatient.admissions.read'],
};

function openMedicines(user: Core.AuthUser = STAFF_USER) {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 8 * 3600_000,
    user,
    locked: false,
  });
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Hc360ThemeProvider>
        <MedicationOrders admissionId={ADMISSION_ID} />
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

describe('the stewardship request of a ward order', SCREEN_TESTS, () => {
  it('shows a pending request with its due time, and an overdue one with what it holds back', async () => {
    fakeServer({ [`GET ${ORDERS}`]: [meropenem(request())] });
    openMedicines();
    expect(await screen.findByText('Awaiting stewardship approval', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/only the first doses go until the stewardship team approves it/)).toBeInTheDocument();
    expect(screen.getByText(/Approval due by/)).toBeInTheDocument();
  });

  it('shows an overdue request as holding the pharmacy and the charting', async () => {
    fakeServer({ [`GET ${ORDERS}`]: [meropenem(request({ approvalOverdue: true }))] });
    openMedicines();
    expect(await screen.findByText('Approval overdue', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/no dose is charted until it is approved/)).toBeInTheDocument();
  });

  it('shows a rejection with the team’s reason, and nothing for an order that is not a restricted antibiotic', async () => {
    fakeServer({
      [`GET ${ORDERS}`]: [
        meropenem(request({ status: 'Rejected', decisionNotes: 'Ceftriaxone instead' })),
        meropenem(null),
      ],
    });
    openMedicines();
    expect(await screen.findByText('Not approved', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/Ceftriaxone instead/)).toBeInTheDocument();
    expect(screen.getAllByText('Inj. Meropenem 1 g', { exact: false })).toHaveLength(2);
    expect(screen.queryAllByText('Awaiting stewardship approval')).toHaveLength(0);
  });

  it("shows a prescription's chart line the stewardship hold, as a ward order's", async () => {
    fakeServer({
      [`GET ${ORDERS}`]: [
        {
          ...meropenem(request({ approvalOverdue: true, doseRefusal: 'Meropenem has waited more than 24 hours.' })),
          source: 'Prescription',
          prescriptionId: '0192a000-0000-7000-8000-00000000f103',
        },
      ],
    });
    openMedicines();
    expect(await screen.findByText('Approval overdue', {}, SLOW)).toBeInTheDocument();
    expect(
      screen.getByText(/Meropenem has waited more than 24 hours\. The pharmacy issues no more/),
    ).toBeInTheDocument();
  });
});

describe("the order form's stewardship message", SCREEN_TESTS, () => {
  it("tells a nurse the request and the doctor's countersignature both, once a verbal order of meropenem is written", async () => {
    const written = {
      ...meropenem(request()),
      mode: 'Telephone',
      awaitingCountersignature: true,
      dosesHeld: true,
      countersignDueAt: new Date(Date.now() + 3_600_000).toISOString(),
      enteredByName: 'Sr. Kavita Pawar',
    };
    fakeServer({
      [`GET ${ORDERS}`]: [],
      'GET /api/v1/nursing/drugs': [],
      'GET /api/v1/masters/lookups/practitioners': [
        { id: STAFF_USER.practitionerId, code: 'DR001', name: 'Dr. Meera Iyer' },
      ],
      [`POST ${ORDERS}/check`]: { isBlocked: false, alerts: [] },
      [`POST ${ORDERS}`]: written,
    });
    const user = userEvent.setup();
    openMedicines(NURSE);

    await user.click(await screen.findByRole('button', { name: 'Add ward order' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: 'Add ward medication order' });
    await user.type(within(dialog).getByRole('textbox', { name: /^Medicine/ }), 'Inj. Meropenem 1 g');
    await user.type(within(dialog).getByRole('textbox', { name: /^Dose/ }), '1 g');
    await user.click(within(dialog).getByRole('combobox', { name: /Ordered by/ }));
    await user.click(await screen.findByRole('option', { name: 'Dr. Meera Iyer' }));
    await user.click(within(dialog).getByRole('radio', { name: 'Telephone' }));
    await user.click(within(dialog).getByRole('checkbox', { name: /I read the order back to the doctor/ }));
    await user.click(within(dialog).getByRole('button', { name: 'Add verbal order' }));

    await vi.waitFor(() => expect(notify.success).toHaveBeenCalledTimes(1));
    const [title, message] = notify.success.mock.calls[0] as [string, string];
    expect(title).toBe('Inj. Meropenem 1 g added to the chart');
    expect(message).toContain('only the first doses go until the stewardship team approves it');
    expect(message).toContain('Approval due by');
    expect(message).toContain('No dose is given until Dr. Meera Iyer countersigns it.');
  });
});
