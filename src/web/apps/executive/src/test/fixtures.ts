import type { AuthUser, KpiSet, KpiValue } from '@hc360/core';
import type { ExecutiveFacilities } from '@/lib/api';

// The dashboard with canned data, for the tests in jsdom (app.test.tsx) and in a real browser (a11y/*.spec.ts). No test
// framework in here.

export const USER: AuthUser = {
  id: '0199b0c4-0000-7000-8000-000000000001',
  userName: 'md',
  displayName: 'Dr Asha Rao',
  type: 'staff',
  facilityId: 'f-main',
  facilityName: 'Nana Hospitals, Main',
  practitionerId: null,
  patientId: null,
  roles: ['Management'],
  permissions: ['analytics.executive.remote', 'analytics.mis.read'],
  facilities: [{ id: 'f-main', code: 'MAIN', name: 'Nana Hospitals, Main' }],
  mfaEnabled: true,
  hasPin: false,
  mustChangePassword: false,
  restriction: null,
};

/** The answer of a finished sign-in, and of a refresh. */
export const signedIn = () => ({
  accessToken: 'access-token',
  expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
  user: USER,
  idleMinutes: 15,
});

const OP_VISITS: KpiValue = {
  key: 'opVisits',
  label: 'OP visits',
  unit: 'count',
  value: 2480,
  previous: 2210,
  changePercent: 12.2,
  higherIsBetter: true,
  reportId: 'op-visits',
  definition: 'Out-patient visits registered in the period.',
  trend: [
    { date: '2026-12-01', value: 810 },
    { date: '2026-12-02', value: 790 },
    { date: '2026-12-03', value: 880 },
  ],
  target: {
    target: 2600,
    amber: 2400,
    red: 2200,
    prorated: true,
    status: 'Amber',
    ownerRole: 'Operations',
    dailyTarget: 850,
  },
};

const REVENUE: KpiValue = {
  key: 'revenue',
  label: 'Revenue',
  unit: 'inr',
  value: 12_345_678,
  previous: 13_000_000,
  changePercent: -5,
  higherIsBetter: true,
  reportId: null,
  definition: 'Billed revenue, net of discounts.',
  trend: null,
  target: null,
};

export const KPIS: KpiSet = {
  from: '2026-12-01',
  to: '2026-12-03',
  previousFrom: '2026-11-28',
  previousTo: '2026-11-30',
  facilityName: 'Nana Hospitals, Main',
  generatedAt: new Date().toISOString(),
  dataSource: 'Reporting copy',
  kpis: [OP_VISITS, REVENUE],
};

/** Every way a card can look: each target status, better, worse, unchanged and with nothing to compare with. */
export const EVERY_CARD: KpiSet = {
  ...KPIS,
  kpis: [
    OP_VISITS,
    {
      ...OP_VISITS,
      key: 'admissions',
      label: 'Admissions',
      value: 214,
      previous: 190,
      changePercent: 12.6,
      definition: 'Patients admitted in the period.',
      target: { ...OP_VISITS.target!, target: 200, amber: 180, red: 160, status: 'Green', dailyTarget: 66 },
    },
    {
      ...OP_VISITS,
      key: 'labTat',
      label: 'Lab turnaround',
      unit: 'minutes',
      value: 96,
      previous: 71,
      changePercent: 35.2,
      higherIsBetter: false,
      definition: 'Median time from collection to the verified result.',
      target: { ...OP_VISITS.target!, target: 60, amber: 75, red: 90, status: 'Red', dailyTarget: 60 },
    },
    { ...REVENUE },
    {
      ...OP_VISITS,
      key: 'nps',
      label: 'Patient score',
      unit: 'score',
      value: 41,
      previous: 41,
      changePercent: 0,
      target: null,
    },
    { ...REVENUE, key: 'collections', label: 'Collections', previous: null, changePercent: null },
  ],
};

export const FACILITIES: ExecutiveFacilities = {
  facilities: [
    { id: 'f-main', code: 'MAIN', name: 'Nana Hospitals, Main' },
    { id: 'f-east', code: 'EAST', name: 'Nana Hospitals, East' },
  ],
  allFacilities: true,
  currentFacilityId: 'f-main',
};
