import { useSession, type AuthUser } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ASHA_VISIT, visitJourney } from '@/test/accessibility/fixtures/frontOffice';
import { fakeServer, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { OutpatientStepStatus } from './OutpatientStepStatus';
import type { VisitJourneyDto } from './outpatientSteps';

// The current step of a visit on a desk's own screen (SRS 2.3.D, OPW-09): the step awaited or "all steps done", what is
// still outstanding, and whether the facility enforces the steps. The server is a fake.

const PATIENT_ID = '0192a000-0000-7000-8000-00000000c101';
const VISIT_ID = ASHA_VISIT.id;
const JOURNEY_PATH = `GET /api/v1/visits/${VISIT_ID}/journey`;
const JOURNEY = visitJourney(PATIENT_ID);

const WAIT = { timeout: 10_000 };

const NURSE: AuthUser = { ...STAFF_USER, roles: ['Nurse'], permissions: ['visits.read'] };
const NO_VISITS: AuthUser = { ...STAFF_USER, roles: ['Cashier'], permissions: ['billing.bills.read'] };

let server: ReturnType<typeof fakeServer>;

function show(journey: VisitJourneyDto, user: AuthUser = NURSE, visitId: string | null = VISIT_ID) {
  server = fakeServer({ [JOURNEY_PATH]: journey });
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user,
    locked: false,
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <Hc360ThemeProvider>
        <OutpatientStepStatus visitId={visitId} />
      </Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

const journeyReads = () => server.requests.filter((r) => r.method === 'GET' && r.path.endsWith('/journey'));

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the current step of a visit', () => {
  it('names the step the visit is at, the facility enforcing the steps', async () => {
    show(JOURNEY);

    expect(await screen.findByText('Next: Consultation', {}, WAIT)).toBeInTheDocument();
    expect(screen.getByText('Steps enforced')).toBeInTheDocument();
  });

  it('shows the messages of what is outstanding', async () => {
    show(JOURNEY);

    const outstanding = await screen.findByRole('list', { name: 'Still outstanding' }, WAIT);
    expect(outstanding).toHaveTextContent(
      'The consultation has no outcome: the doctor signs a prescription for this visit, or records that no medicines were prescribed.',
    );
  });

  it('says so when every step is done, and lists nothing outstanding', async () => {
    show({ ...JOURNEY, currentStep: null, outstanding: [] });

    expect(await screen.findByText('All steps done', {}, WAIT)).toBeInTheDocument();
    expect(screen.queryByText(/^Next:/)).not.toBeInTheDocument();
    expect(screen.queryByRole('list', { name: 'Still outstanding' })).not.toBeInTheDocument();
  });

  it('marks steps that are only shown, where the facility does not enforce them', async () => {
    show({ ...JOURNEY, mandatory: false });

    expect(await screen.findByText('Steps advisory', {}, WAIT)).toBeInTheDocument();
    expect(screen.queryByText('Steps enforced')).not.toBeInTheDocument();
  });

  it('shows nothing for a visit the steps do not cover', async () => {
    show({ ...JOURNEY, covered: false, currentStep: null, outstanding: [] });

    await vi.waitFor(() => expect(journeyReads()).toHaveLength(1), WAIT);
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(screen.queryByRole('group', { name: 'Out-patient visit steps' })).not.toBeInTheDocument();
    expect(screen.queryByText('All steps done')).not.toBeInTheDocument();
  });

  it('asks for nothing from staff who may not read visits', async () => {
    show(JOURNEY, NO_VISITS);

    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(journeyReads()).toEqual([]);
    expect(screen.queryByText(/^Next:/)).not.toBeInTheDocument();
  });

  it('asks for nothing when the screen has no visit', async () => {
    show(JOURNEY, NURSE, null);

    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(journeyReads()).toEqual([]);
  });
});
