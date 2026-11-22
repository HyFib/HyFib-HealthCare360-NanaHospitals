import type * as Core from '@hc360/core';
import { ApiError, useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import type * as Router from '@tanstack/react-router';
import { Hc360ThemeProvider } from '@hc360/ui';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { FakeRequest } from '@/test/fakeApi';
import { fakeServer, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { dischargeHoldsOf, type AdmissionDetail, type DischargeHold } from './api';
import { CompleteDischargeDialog } from './DischargeDialogs';

// The holds a planned discharge waits on, on the discharge dialog against a fake server: the refusal's holds are shown in
// the dialog; when a doctor may go over every one of them (an early-warning escalation nobody answered, tests drawn and
// not resulted), a doctor gives the clinical reason and discharges anyway; a nurse is told to ask the doctor; an
// absolute hold (the theatre) asks for no reason. The toasts are outside the test.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));
vi.mock('@tanstack/react-router', async (importOriginal) => ({
  ...(await importOriginal<typeof Router>()),
  useNavigate: () => vi.fn(),
}));

const ADMISSION_ID = '0192a000-0000-7000-8000-00000000f901';
const STAY = {
  id: ADMISSION_ID,
  admissionNumber: 'IP26000456',
  patientId: '0192a000-0000-7000-8000-00000000f902',
  patientName: 'Murugan Selvam',
  status: 'DischargeInitiated',
  isMlc: false,
  mlcNumber: null,
  expectedDischargeDate: null,
  pendingDischarge: null,
  version: 4,
} as unknown as AdmissionDetail;

const DOCTOR: AuthUser = {
  ...STAFF_USER,
  displayName: 'Dr. Anil Rao',
  roles: ['Doctor'],
  permissions: ['inpatient.admissions.read', 'inpatient.admissions.discharge', 'clinical.encounters.sign'],
};
const NURSE: AuthUser = {
  ...STAFF_USER,
  displayName: 'Sister Anita',
  practitionerId: null,
  roles: ['Nurse'],
  permissions: ['inpatient.admissions.read', 'inpatient.admissions.discharge', 'nursing.chart'],
};

const RESULTS: DischargeHold = {
  code: 'discharge.results_pending',
  message:
    'Tests drawn with no result released: C-reactive protein (plain tube 260000123, drawn 22 Nov 2026, 10:42 am). Wait for the results, or a doctor discharges the patient anyway, saying how the pending results will be followed up and by whom.',
  plannedDischargeOnly: true,
  overridable: true,
  key: 'discharge.results_pending:5d41402abc4b2a76',
};
const ESCALATION: DischargeHold = {
  code: 'discharge.early_warning_open',
  message:
    'An early-warning escalation has no response recorded: NEWS2 7 (emergency), raised 22 Nov 2026, 9:15 am. A clinician reviews the patient and records the response before the discharge, or a doctor discharges the patient anyway with the clinical reason.',
  plannedDischargeOnly: true,
  overridable: true,
  key: 'discharge.early_warning_open:7d793037a0760186',
};
/** The escalation hold again, naming a second escalation raised after the doctor looked: the same kind, a new key. */
const ESCALATIONS: DischargeHold = {
  ...ESCALATION,
  message:
    'Early-warning escalations have no response recorded: NEWS2 7 (emergency), raised 22 Nov 2026, 9:15 am; NEWS2 5 (urgent), raised 22 Nov 2026, 11:05 am. A clinician reviews the patient and records the response before the discharge, or a doctor discharges the patient anyway with the clinical reason.',
  key: 'discharge.early_warning_open:e4da3b7fbbce2345',
};
const THEATRE: DischargeHold = {
  code: 'discharge.in_theatre',
  message:
    'The patient is in pre-op for surgery NHOT26000012 (Lap appendicectomy): complete, postpone or cancel it before the discharge.',
  plannedDischargeOnly: false,
  overridable: false,
  key: 'discharge.in_theatre',
};
const REASON = "CRP to be phoned to his son by Dr. Rao's clinic nurse tomorrow; OPD review on Friday.";

/** The server's refusal of a discharge the holds hold, with the holds in the problem's data. */
const held = (holds: DischargeHold[]) =>
  new Response(
    JSON.stringify({
      status: 422,
      title: 'Cannot complete this action',
      code: (holds.find((h) => !h.overridable) ?? holds[0]!).code,
      detail: holds.map((h) => h.message).join(' '),
      data: { holds },
    }),
    { status: 422, headers: { 'content-type': 'application/problem+json' } },
  );

const DISCHARGED = {
  admissionId: ADMISSION_ID,
  status: 'Discharged',
  dischargeInitiatedAt: '2026-11-22T03:00:00Z',
  dischargedAt: '2026-11-22T10:30:00Z',
  chargesPosted: 0,
};

const answers = (complete: (request: FakeRequest) => unknown) => ({
  [`GET /api/v1/inpatient/admissions/${ADMISSION_ID}/discharge/clearance`]: {
    admissionId: ADMISSION_ID,
    cleared: true,
    outstanding: 0,
    reason: null,
  },
  [`POST /api/v1/inpatient/admissions/${ADMISSION_ID}/discharge/complete`]: complete,
});

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function show(user: AuthUser) {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user,
    locked: false,
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>
        <CompleteDischargeDialog admission={STAY} open onClose={() => undefined} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

const completions = (server: { requests: FakeRequest[] }) =>
  server.requests.filter((r) => r.method === 'POST' && r.path.endsWith('/discharge/complete'));

describe('the holds a planned discharge waits on', SCREEN_TESTS, () => {
  it('shows the holds, and a doctor discharges anyway with the clinical reason', async () => {
    const server = fakeServer(
      answers((request) =>
        (request.body as { holdOverrideReason?: string | null }).holdOverrideReason
          ? DISCHARGED
          : held([ESCALATION, RESULTS]),
      ),
    );
    const user = userEvent.setup();
    show(DOCTOR);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Complete discharge' }));

    expect(await within(dialog).findByText('The discharge is held')).toBeInTheDocument();
    expect(within(dialog).getByText(ESCALATION.message)).toBeInTheDocument();
    expect(within(dialog).getByText(RESULTS.message)).toBeInTheDocument();
    const reason = within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ });

    // Not without the reason: nothing more is sent.
    await user.click(within(dialog).getByRole('button', { name: 'Discharge anyway' }));
    expect(await within(dialog).findByText(/Give the clinical reason for discharging anyway/)).toBeInTheDocument();
    expect(completions(server)).toHaveLength(1);

    await user.type(reason, REASON);
    await expectNoAxeViolations();
    await user.click(within(dialog).getByRole('button', { name: 'Discharge anyway' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Discharge completed', expect.any(String)));
    expect(completions(server)[0]?.body).toMatchObject({ dischargeType: 'Normal', holdOverrideReason: null });
    expect(completions(server)[1]?.body).toMatchObject({
      dischargeType: 'Normal',
      holdOverrideReason: REASON,
      acknowledgedHolds: [ESCALATION.key, RESULTS.key],
    });
  });

  it('asks again for a reason when a hold opened since the doctor last looked', async () => {
    let attempt = 0;
    const server = fakeServer(
      answers(() => {
        attempt += 1;
        if (attempt === 1) {
          return held([RESULTS]);
        }
        return attempt === 2 ? held([ESCALATION, RESULTS]) : DISCHARGED;
      }),
    );
    const user = userEvent.setup();
    show(DOCTOR);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Complete discharge' }));
    expect(await within(dialog).findByText(RESULTS.message)).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ }), REASON);
    await user.click(within(dialog).getByRole('button', { name: 'Discharge anyway' }));

    // The escalation opened meanwhile: the server refused again and the screen shows it, with the reason cleared.
    expect(await within(dialog).findByText(ESCALATION.message)).toBeInTheDocument();
    expect(completions(server)[1]?.body).toMatchObject({ acknowledgedHolds: [RESULTS.key] });
    expect(within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ })).toHaveValue('');

    await user.type(within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ }), REASON);
    await user.click(within(dialog).getByRole('button', { name: 'Discharge anyway' }));
    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Discharge completed', expect.any(String)));
    expect(completions(server)[2]?.body).toMatchObject({ acknowledgedHolds: [ESCALATION.key, RESULTS.key] });
  });

  it('asks again for a reason when another escalation of a kind already shown opened since', async () => {
    let attempt = 0;
    const server = fakeServer(
      answers(() => {
        attempt += 1;
        if (attempt === 1) {
          return held([ESCALATION]);
        }
        return attempt === 2 ? held([ESCALATIONS]) : DISCHARGED;
      }),
    );
    const user = userEvent.setup();
    show(DOCTOR);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Complete discharge' }));
    expect(await within(dialog).findByText(ESCALATION.message)).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ }), REASON);
    await user.click(within(dialog).getByRole('button', { name: 'Discharge anyway' }));

    // A second escalation was raised meanwhile: the same kind of hold, naming more. The reason written for the first is
    // cleared, and the next one is sent for the hold as it now stands.
    expect(await within(dialog).findByText(ESCALATIONS.message)).toBeInTheDocument();
    expect(completions(server)[1]?.body).toMatchObject({ acknowledgedHolds: [ESCALATION.key] });
    expect(within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ })).toHaveValue('');

    await user.type(within(dialog).getByRole('textbox', { name: /^Clinical reason to discharge anyway/ }), REASON);
    await user.click(within(dialog).getByRole('button', { name: 'Discharge anyway' }));
    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Discharge completed', expect.any(String)));
    expect(completions(server)[2]?.body).toMatchObject({ acknowledgedHolds: [ESCALATIONS.key] });
  });

  it('tells a nurse that a doctor may discharge over the holds, and asks her for no reason', async () => {
    const server = fakeServer(answers(() => held([ESCALATION])));
    const user = userEvent.setup();
    show(NURSE);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Complete discharge' }));

    expect(await within(dialog).findByText(ESCALATION.message)).toBeInTheDocument();
    expect(within(dialog).getByText(/A doctor may discharge the patient anyway/)).toBeInTheDocument();
    expect(
      within(dialog).queryByRole('textbox', { name: /^Clinical reason to discharge anyway/ }),
    ).not.toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Complete discharge' })).toBeInTheDocument();
    await expectNoAxeViolations();
    expect(completions(server)[0]?.body).toMatchObject({ holdOverrideReason: null });
  });

  it('asks for no reason while an absolute hold stands beside one a doctor may go over', async () => {
    fakeServer(answers(() => held([RESULTS, THEATRE])));
    const user = userEvent.setup();
    show(DOCTOR);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.click(within(dialog).getByRole('button', { name: 'Complete discharge' }));

    expect(await within(dialog).findByText(/The patient is in pre-op for surgery NHOT26000012/)).toBeInTheDocument();
    expect(within(dialog).getByText('Finish this first.')).toBeInTheDocument();
    expect(within(dialog).getByText('The patient leaves once these are done.')).toBeInTheDocument();
    expect(
      within(dialog).queryByRole('textbox', { name: /^Clinical reason to discharge anyway/ }),
    ).not.toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Complete discharge' })).toBeInTheDocument();
  });

  it('reads the holds only from a refused discharge', () => {
    expect(dischargeHoldsOf(new ApiError({ status: 422, code: RESULTS.code, data: { holds: [RESULTS] } }))).toEqual([
      RESULTS,
    ]);
    expect(
      dischargeHoldsOf(new ApiError({ status: 422, code: 'discharge.billing_pending', data: { outstanding: 1200 } })),
    ).toBeNull();
    expect(dischargeHoldsOf(new ApiError({ status: 400, errors: { holdOverrideReason: ['Too short'] } }))).toBeNull();
    expect(dischargeHoldsOf(new Error('Network down'))).toBeNull();
    expect(dischargeHoldsOf(null)).toBeNull();
  });
});
