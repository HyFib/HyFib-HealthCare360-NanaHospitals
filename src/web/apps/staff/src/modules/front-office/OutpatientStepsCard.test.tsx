import { useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ASHA_VISIT, patientJourneys, visitJourney } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { FakeAnswers } from '@/test/fakeApi';
import type { PatientJourneys } from './journeys';
import { OutpatientStepsCard } from './OutpatientStepsCard';
import type { VisitJourneyDto, VisitJourneyStepDto } from './outpatientSteps';

// The steps of a patient's out-patient visit on their page (SRS 2.3.D, OPW-09): each step as the server reports it, and
// for a pending step what lets it go on, to whoever may: why the vitals were not taken, "no medicines prescribed", and
// the administrator's override. The server is a fake.

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const PATIENT_ID = '0192a000-0000-7000-8000-00000000c101';
const VISIT_ID = ASHA_VISIT.id;
const JOURNEY = visitJourney(PATIENT_ID);
const JOURNEY_PATH = `GET /api/v1/visits/${VISIT_ID}/journey`;

const NURSE: AuthUser = { ...STAFF_USER, roles: ['Nurse'], permissions: ['visits.read', 'clinical.vitals.record'] };
const DOCTOR: AuthUser = {
  ...STAFF_USER,
  roles: ['Doctor'],
  permissions: ['visits.read', 'clinical.prescriptions.sign'],
};
const ADMIN: AuthUser = {
  ...STAFF_USER,
  roles: ['HospitalAdmin'],
  permissions: ['visits.read', 'visits.journey.override'],
};
const DESK: AuthUser = { ...STAFF_USER, roles: ['FrontDesk'], permissions: ['visits.read'] };

/** The journey with the vital signs still to be taken: the first step pending, and so the current one. */
function vitalsPending(): VisitJourneyDto {
  return {
    ...JOURNEY,
    currentStep: 'Vitals',
    steps: JOURNEY.steps.map((s): VisitJourneyStepDto =>
      s.step === 'Vitals'
        ? {
            ...s,
            status: 'Pending',
            summary:
              'Vital signs are not recorded for this visit: the nurse records them, or records why they were not taken.',
            holdCode: 'opd.vitals_pending',
            byUserId: null,
            byName: null,
            at: null,
          }
        : s,
    ),
  };
}

let server: ReturnType<typeof fakeServer>;

function showCard(
  answers: FakeAnswers,
  user: AuthUser = STAFF_USER,
  journeys: PatientJourneys = patientJourneys(PATIENT_ID),
) {
  server = fakeServer({ [`GET /api/v1/patients/${PATIENT_ID}/journey`]: journeys, ...answers });
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user,
    locked: false,
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <Hc360ThemeProvider>
        <OutpatientStepsCard patientId={PATIENT_ID} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

/** The card's first answer can take a while when the whole suite runs at once. */
const WAIT = { timeout: 10_000 };

const stepNamed = async (name: string) => {
  const steps = await screen.findByRole('list', { name: 'Steps of visit OP2600981' }, WAIT);
  return within(steps)
    .getAllByRole('listitem')
    .find((s) => s.querySelector('.fui-Text')?.textContent === name)!;
};

/**
 * The step shown as the current one, read from the page as it is: a closed dialog can leave the page aria-hidden for a
 * moment after it is gone, which hides the list from the queries by role.
 */
const currentStep = () => screen.queryByText('Current step')?.closest('li')?.querySelector('.fui-Text')?.textContent;

const journeyReads = () =>
  server.requests.filter((r) => r.method === 'GET' && r.path === `/api/v1/visits/${VISIT_ID}/journey`);

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the out-patient steps card', () => {
  it('shows each step of the visit in progress, the one awaited as the current step, and who did the others', async () => {
    showCard({ [JOURNEY_PATH]: JOURNEY }, DESK);

    const steps = await screen.findByRole('list', { name: 'Steps of visit OP2600981' }, WAIT);
    expect(
      within(steps)
        .getAllByRole('listitem')
        .map((s) => s.querySelector('.fui-Text')?.textContent),
    ).toEqual(['Check-in', 'Vital signs', 'Consultation', 'Pharmacy', 'Consultation bill', 'Pharmacy bill']);
    expect(screen.getByRole('heading', { name: 'Out-patient steps · OP2600981' })).toBeInTheDocument();

    const checkIn = await stepNamed('Check-in');
    expect(checkIn).toHaveTextContent('Done');
    expect(checkIn).toHaveTextContent('Registered as a walk-in');
    expect(checkIn).toHaveTextContent('Kavita Shah ·');
    expect(await stepNamed('Vital signs')).toHaveTextContent('Sr. Lata Pawar ·');
    const consultation = await stepNamed('Consultation');
    expect(consultation).toHaveTextContent('Current step');
    expect(consultation).toHaveTextContent('The consultation has no outcome');
    expect(await stepNamed('Pharmacy')).toHaveTextContent('Not needed');
    // The front desk sees where the visit stands, and is offered nothing it may not do.
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(server.unanswered).toEqual([]);
  });

  it('lets a nurse record why the vital signs were not taken, and shows the steps again', async () => {
    let recorded = false;
    showCard(
      {
        [JOURNEY_PATH]: () => (recorded ? JOURNEY : vitalsPending()),
        [`POST /api/v1/emr/visits/${VISIT_ID}/vitals-not-taken`]: () => {
          recorded = true;
          return { id: '0192a000-0000-7000-8000-00000000b001' };
        },
      },
      NURSE,
    );
    const user = userEvent.setup();

    const vitals = await stepNamed('Vital signs');
    expect(vitals).toHaveTextContent('Current step');
    // A nurse records vital signs; she neither concludes the consultation nor overrides a step.
    expect(screen.queryByRole('button', { name: 'No medicines prescribed…' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Override…' })).not.toBeInTheDocument();

    await user.click(within(vitals).getByRole('button', { name: 'Vital signs not taken…' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Vital signs not taken for visit OP2600981' }, WAIT);
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'The patient refused');
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));

    await waitFor(
      () => expect(notify.success).toHaveBeenCalledWith('Recorded why the vital signs were not taken'),
      WAIT,
    );
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({ reason: 'The patient refused' });
    // The steps are asked for again, and the consultation is now the step awaited.
    await waitFor(() => expect(journeyReads().length).toBeGreaterThan(1), WAIT);
    await waitFor(() => expect(currentStep()).toBe('Consultation'), WAIT);
  });

  it('lets the doctor record that no medicines were prescribed, with what was advised', async () => {
    showCard(
      {
        [JOURNEY_PATH]: JOURNEY,
        [`POST /api/v1/emr/visits/${VISIT_ID}/no-medicines`]: { id: '0192a000-0000-7000-8000-00000000b002' },
      },
      DOCTOR,
    );
    const user = userEvent.setup();

    const consultation = await stepNamed('Consultation');
    await user.click(within(consultation).getByRole('button', { name: 'No medicines prescribed…' }));
    const dialog = await screen.findByRole(
      'alertdialog',
      { name: 'No medicines prescribed for visit OP2600981' },
      WAIT,
    );
    await user.type(within(dialog).getByRole('textbox', { name: /What was advised instead/ }), 'Rest and fluids');
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));

    await waitFor(
      () => expect(notify.success).toHaveBeenCalledWith('Recorded that no medicines were prescribed'),
      WAIT,
    );
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({ note: 'Rest and fluids' });
  });

  it('lets the hospital administrator override a pending step with a reason, and shows the refusal when it is refused', async () => {
    let attempts = 0;
    showCard(
      {
        [JOURNEY_PATH]: JOURNEY,
        [`POST /api/v1/visits/${VISIT_ID}/journey/overrides`]: () =>
          ++attempts === 1
            ? new Response(
                JSON.stringify({
                  status: 422,
                  title: 'Cannot complete this action',
                  detail: 'The consultation is done: there is nothing to override.',
                  code: 'opd.nothing_to_override',
                }),
                { status: 422, headers: { 'content-type': 'application/problem+json' } },
              )
            : JOURNEY,
      },
      ADMIN,
    );
    const user = userEvent.setup();

    // The check-in and the steps done offer no override: only a pending step does.
    expect(await screen.findAllByRole('button', { name: 'Override…' }, WAIT)).toHaveLength(1);
    await user.click(within(await stepNamed('Consultation')).getByRole('button', { name: 'Override…' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Override consultation of visit OP2600981' }, WAIT);
    const reason = within(dialog).getByRole('textbox', { name: /Reason/ });
    await user.type(reason, 'Too short');
    expect(within(dialog).getByRole('button', { name: 'Override' })).toBeDisabled();
    await user.type(reason, ', the superintendent saw the patient herself');
    await user.click(within(dialog).getByRole('button', { name: 'Override' }));

    expect(
      await within(dialog).findByText('The consultation is done: there is nothing to override.', {}, WAIT),
    ).toBeInTheDocument();
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({
      step: 'Consultation',
      reason: 'Too short, the superintendent saw the patient herself',
    });

    await user.click(within(dialog).getByRole('button', { name: 'Override' }));
    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Consultation overridden'), WAIT);
  });

  it('shows a step let go with who let it go, why and what was pending', async () => {
    const overridden = {
      ...JOURNEY,
      currentStep: null,
      outstanding: [],
      steps: JOURNEY.steps.map((s): VisitJourneyStepDto =>
        s.step === 'Consultation'
          ? {
              ...s,
              status: 'Overridden',
              summary: 'Overridden: the superintendent saw the patient herself',
              holdCode: null,
              override: {
                holdCode: 'opd.consultation_outcome_pending',
                pending: 'The consultation has no outcome',
                reason: 'The superintendent saw the patient herself',
                byUserId: ADMIN.id,
                byName: 'Dr. Meera Iyer',
                at: '2026-12-05T06:00:00Z',
              },
            }
          : s,
      ),
    } satisfies VisitJourneyDto;
    showCard({ [JOURNEY_PATH]: overridden }, ADMIN);

    const consultation = await stepNamed('Consultation');
    expect(consultation).toHaveTextContent('Overridden');
    expect(consultation).toHaveTextContent(
      /Overridden by Dr\. Meera Iyer on .+: The superintendent saw the patient herself\. It was pending: The consultation has no outcome/,
    );
    expect(screen.queryByRole('button', { name: 'Override…' })).not.toBeInTheDocument();
  });

  it('only shows the steps where the facility does not make them mandatory, and offers nothing', async () => {
    showCard({ [JOURNEY_PATH]: { ...vitalsPending(), mandatory: false } }, STAFF_USER);

    expect(
      await screen.findByText(
        'The steps are not mandatory at this facility: they are shown, and nothing is refused.',
        {},
        WAIT,
      ),
    ).toBeInTheDocument();
    expect(await stepNamed('Vital signs')).toHaveTextContent('Current step');
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('is not shown once the visit is over, nor to staff who may not see visits', async () => {
    const journeys = patientJourneys(PATIENT_ID);
    showCard({ [JOURNEY_PATH]: JOURNEY }, DESK, {
      ...journeys,
      outpatient: { ...journeys.outpatient!, status: 'Completed' },
    });

    await waitFor(() => expect(server.requests.length).toBeGreaterThan(0), WAIT);
    expect(screen.queryByRole('heading', { name: /Out-patient steps/ })).not.toBeInTheDocument();
    expect(journeyReads()).toEqual([]);
  });

  it('asks the server for nothing for staff who may not see visits', () => {
    showCard({ [JOURNEY_PATH]: JOURNEY }, { ...STAFF_USER, roles: ['Canteen'], permissions: ['patients.read'] });

    expect(screen.queryByRole('heading', { name: /Out-patient steps/ })).not.toBeInTheDocument();
    expect(server.requests).toEqual([]);
  });
});
