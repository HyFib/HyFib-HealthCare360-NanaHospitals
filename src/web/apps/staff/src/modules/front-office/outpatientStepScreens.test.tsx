import { useSession } from '@hc360/core';
import type * as Core from '@hc360/core';
import type * as Print from '@/lib/print';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { BILLING_ANSWERS, DRAFT_ID } from '@/test/accessibility/fixtures/billing';
import { CLINICAL_ANSWERS, ENCOUNTER_ID } from '@/test/accessibility/fixtures/clinical';
import { OPD, visitJourney } from '@/test/accessibility/fixtures/frontOffice';
import { ENTRY, ENTRY_ID, PHARMACY_ANSWERS } from '@/test/accessibility/fixtures/pharmacy';
import type { VisitDetail } from '@/modules/patients/api';
import { CheckInDialog } from './CheckInDialog';

// Each desk's own screen for one visit shows the visit's current step (SRS 2.3.D, OPW-09): the front desk once a patient
// is checked in, the nurse where the vitals are entered, the doctor in the consultation, the pharmacy on the prescription
// being dispensed and billing on the bill. The server is a fake; the screens are the real ones.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
vi.mock('@/lib/print', async (importOriginal) => ({
  ...(await importOriginal<typeof Print>()),
  printTokenSlip: vi.fn(() => Promise.resolve()),
}));

const GROUP = { name: 'Out-patient visit steps' };
const NEXT = 'Next: Consultation';

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the current step on each desk', SCREEN_TESTS, () => {
  it('front desk: shown with the token once the patient is checked in', async () => {
    const patient = { id: '0192a000-0000-7000-8000-000000000001', uhid: 'NH26000123', fullName: 'Asha Devi' };
    const visitId = '0192a000-0000-7000-8000-000000000c01';
    const visit = {
      id: visitId,
      visitNumber: 'NHOV260000211',
      patientId: patient.id,
      type: 'OutPatient',
      status: 'Open',
      departmentId: OPD.id,
      practitionerId: null,
      token: { label: 'GM-014', issuedAt: '2026-10-23T04:00:00Z' },
    } as unknown as VisitDetail;
    server = fakeServer({
      'GET /api/v1/masters/lookups/departments': [OPD],
      'GET /api/v1/masters/lookups/practitioners': [],
      'POST /api/v1/visits': visit,
      [`GET /api/v1/visits/${visitId}/journey`]: visitJourney(patient.id, visitId),
    });
    useSession.setState({
      status: 'authenticated',
      accessToken: 'test-token',
      expiresAt: Date.now() + 3600_000,
      user: STAFF_USER,
      locked: false,
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <Hc360ThemeProvider>
          <CheckInDialog patient={patient} open onClose={vi.fn()} />
        </Hc360ThemeProvider>
      </QueryClientProvider>,
    );

    const user = userEvent.setup();
    const department = screen.getByRole('combobox', { name: /^Department/ });
    await waitFor(() => expect(department).toHaveTextContent(OPD.name));
    await user.selectOptions(department, OPD.id);
    await user.click(screen.getByRole('button', { name: 'Check in and issue token' }));

    expect(await screen.findByText('GM-014', {}, SLOW)).toBeInTheDocument();
    const status = await screen.findByRole('group', GROUP, SLOW);
    expect(within(status).getByText(NEXT)).toBeInTheDocument();
  });

  it('nurse: shown beside the vitals entry of the visit', async () => {
    server = fakeServer(CLINICAL_ANSWERS);
    openScreen(`/emr/encounters/${ENCOUNTER_ID}`);

    const vitals = await waitFor(() => {
      const section = document.getElementById('enc-vitals');
      expect(section).not.toBeNull();
      return section!;
    }, SLOW);
    expect(await within(vitals).findByText(NEXT, {}, SLOW)).toBeInTheDocument();
  });

  it('doctor: shown at the head of the consultation', async () => {
    server = fakeServer(CLINICAL_ANSWERS);
    openScreen(`/emr/encounters/${ENCOUNTER_ID}`);

    await waitFor(() => expect(screen.getAllByRole('group', GROUP)).toHaveLength(2), SLOW);
    const statuses = screen.getAllByRole('group', GROUP);
    const vitals = document.getElementById('enc-vitals')!;
    const inHeader = statuses.filter((s) => !vitals.contains(s));
    expect(inHeader).toHaveLength(1);
    expect(within(inHeader[0]!).getByText(NEXT)).toBeInTheDocument();
    // One visit, one request, whichever places show it.
    expect(server.requests.filter((r) => r.path.endsWith('/journey'))).toHaveLength(1);
  });

  it('pharmacy: shown on the prescription of a visit', async () => {
    server = fakeServer(PHARMACY_ANSWERS);
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    expect(await screen.findByText('Prescription RX2600311', {}, SLOW)).toBeInTheDocument();
    const status = await screen.findByRole('group', GROUP, SLOW);
    expect(within(status).getByText(NEXT)).toBeInTheDocument();
  });

  it('pharmacy: nothing is asked for a prescription with no visit', async () => {
    server = fakeServer({
      ...PHARMACY_ANSWERS,
      [`GET /api/v1/pharmacy/queue/${ENTRY_ID}`]: { ...ENTRY, visitId: null },
    });
    openScreen(`/pharmacy/queue/${ENTRY_ID}`);

    expect(await screen.findByText('Prescription RX2600311', {}, SLOW)).toBeInTheDocument();
    expect(screen.queryByRole('group', GROUP)).not.toBeInTheDocument();
    expect(server.requests.filter((r) => r.path.endsWith('/journey'))).toEqual([]);
  });

  it('billing: shown on the bill of a visit', async () => {
    server = fakeServer(BILLING_ANSWERS);
    openScreen(`/billing/bills/${DRAFT_ID}`);

    const status = await screen.findByRole('group', GROUP, SLOW);
    expect(within(status).getByText(NEXT)).toBeInTheDocument();
  });
});
