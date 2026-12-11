import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { FakeRequest } from '@/test/fakeApi';
import type { WardRound, WardRoundPatient } from '@/modules/inpatient/api';
import type { EmrWorklist } from './api';

// The ward round of the doctor's worklist (EMR-01) is read a page at a time. The page says how many in-patients the round
// has in all and lets the doctor load the rest, so patients past the first page are never left off without a word.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const DEPARTMENT = '0192a000-0000-7000-8000-00000000e001';
const CURSOR = '639000000000000000_0192a0000000700080000000000000e1';

const patient = (n: number, name: string): WardRoundPatient =>
  ({
    admissionId: `0192a000-0000-7000-8000-0000000b00${n}`,
    admissionNumber: `IP-${n}`,
    patientId: `0192a000-0000-7000-8000-0000000c00${n}`,
    uhid: `NHP-00${n}`,
    patientName: name,
    gender: 'Female',
    age: '40 y',
    wardId: 'w1',
    wardName: 'Female general ward',
    bedLabel: `GF-0${n}`,
    isCriticalCare: false,
    status: 'Admitted',
    admittedAt: '2026-11-18T04:30:00Z',
    dayOfStay: 2,
    expectedDischargeDate: null,
    provisionalDiagnosis: null,
    isMlc: false,
    isRestricted: false,
    consultantId: STAFF_USER.practitionerId,
    consultantName: 'Dr. Meera Iyer',
    isPrimaryConsultant: true,
    hasActiveAllergies: false,
    hasCriticalAlerts: false,
    lastVisitAt: null,
    seenToday: false,
    lastNoteAt: null,
    resultsToReview: 0,
    hasCriticalResults: false,
    vitalsAt: null,
    vitalsSeverity: null,
    vitalsFlags: [],
  }) as WardRoundPatient;

const round = (patients: WardRoundPatient[], nextCursor: string | null): WardRound => ({
  date: '2026-11-19',
  practitionerId: STAFF_USER.practitionerId,
  departmentId: null,
  patients,
  total: 3,
  nextCursor,
});

const worklist: EmrWorklist = {
  date: '2026-11-19',
  practitionerId: STAFF_USER.practitionerId,
  departmentId: DEPARTMENT,
  queue: [],
  appointments: [],
  openEncounters: [],
  unsignedNotes: [],
  draftPrescriptions: [],
  resultsToReview: [],
  chartDeficiencies: [],
};

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
  server = fakeServer({
    'GET /api/v1/emr/worklist': worklist,
    'GET /api/v1/masters/lookups/departments': [{ id: DEPARTMENT, code: 'GM', name: 'General Medicine' }],
    'GET /api/v1/masters/lookups/practitioners': [
      { id: STAFF_USER.practitionerId, code: 'D001', name: 'Dr. Meera Iyer' },
    ],
    'GET /api/v1/inpatient/rounds': (request: FakeRequest) =>
      request.url.searchParams.get('cursor') === CURSOR
        ? round([patient(3, 'Third Tara')], null)
        : round([patient(1, 'First Fatima'), patient(2, 'Second Sita')], CURSOR),
  });
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the ward round of the worklist, a page at a time (EMR-01)', SCREEN_TESTS, () => {
  it('says how many in-patients the round has, and loads the rest when asked', async () => {
    openScreen('/emr?view=rounds');

    const table = await screen.findByRole('table', { name: 'Ward round' }, SLOW);
    expect(await within(table).findByText('First Fatima', {}, SLOW)).toBeInTheDocument();
    expect(within(table).queryByText('Third Tara')).not.toBeInTheDocument();
    expect((await screen.findAllByText('Ward round (3)', {}, SLOW)).length).toBeGreaterThan(0);
    expect(screen.getByText(/Showing 2 of 3 in-patients/)).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Show more patients' }));

    expect(await within(table).findByText('Third Tara', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('First Fatima')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Show more patients' })).not.toBeInTheDocument();
    const asked = server.requests
      .filter((r) => r.path === '/api/v1/inpatient/rounds')
      .map((r) => r.url.searchParams.get('cursor'));
    expect(asked).toContain(CURSOR);
  });
});
