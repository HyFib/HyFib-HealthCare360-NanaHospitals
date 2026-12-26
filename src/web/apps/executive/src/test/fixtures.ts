import type { AuthUser, KpiSet, KpiValue, LookupItem, ReportCatalogueItem, ReportResult } from '@hc360/core';
import type { ExecutiveAccess, ExecutiveCatalogue, ExecutiveFacilities, MonthlyReport } from '@/lib/api';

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
  permissions: ['analytics.executive.remote', 'analytics.executive.reports', 'analytics.mis.read'],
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

/** Given the reports, and the monthly report with them. */
export const EVERYTHING: ExecutiveAccess = { reports: true, monthly: true };
/** Given the monthly report alone. */
export const MONTHLY_ONLY: ExecutiveAccess = { reports: false, monthly: true };

export const DEPARTMENTS: LookupItem[] = [
  { id: 'd-med', code: 'MED', name: 'General Medicine' },
  { id: 'd-ort', code: 'ORT', name: 'Orthopaedics' },
];

const parameter = (key: string, label: string, kind: ReportCatalogueItem['parameters'][number]['kind']) => ({
  key,
  label,
  kind,
  required: false,
  defaultValue: null,
  choices: null,
  min: null,
  max: null,
  hint: null,
});

const PERIOD = { ...parameter('period', 'Period', 'Period'), required: true, defaultValue: 'thisMonth' };

const OP_CENSUS: ReportCatalogueItem = {
  id: 'op-census',
  title: 'OP census',
  category: 'OutPatient',
  categoryLabel: 'Out-patient',
  description: 'Out-patient visits by department.',
  definition: 'Visits registered in the period, cancelled ones left out.',
  parameters: [
    PERIOD,
    parameter('facilityId', 'Facility', 'Facility'),
    parameter('departmentId', 'Department', 'Department'),
  ],
  columns: [
    { key: 'department', label: 'Department', type: 'Text', isPatientIdentifier: false },
    { key: 'visits', label: 'Visits', type: 'Integer', isPatientIdentifier: false },
    { key: 'newPercent', label: 'New patients', type: 'Percent', isPatientIdentifier: false },
  ],
  chart: { type: 'Bar', categoryKey: 'department', seriesKeys: ['visits'], timeSeries: false, topN: 15 },
  containsPatientIdentifiers: false,
  canSchedule: false,
  maxDays: 366,
};

const DAILY_REVENUE: ReportCatalogueItem = {
  ...OP_CENSUS,
  id: 'daily-revenue',
  title: 'Daily revenue',
  category: 'Revenue',
  categoryLabel: 'Revenue and collections',
  description: 'Billed revenue by day.',
  parameters: [PERIOD, parameter('facilityId', 'Facility', 'Facility')],
};

export const CATALOGUE: ExecutiveCatalogue = {
  reports: [OP_CENSUS, DAILY_REVENUE],
  periods: [
    { value: 'thisMonth', label: 'This month' },
    { value: 'lastMonth', label: 'Last month' },
    { value: 'custom', label: 'Custom dates' },
  ],
  canConsolidate: true,
};

export const OP_CENSUS_RESULT: ReportResult = {
  reportId: 'op-census',
  title: 'OP census',
  category: 'OutPatient',
  from: '2026-12-01',
  to: '2026-12-03',
  facilityName: 'Nana Hospitals, Main',
  filters: [{ label: 'Period', value: '01 Dec 2026 – 03 Dec 2026' }],
  parameters: { period: 'thisMonth' },
  columns: OP_CENSUS.columns,
  rows: [
    ['General Medicine', 1480, 42.5],
    ['Orthopaedics', 1000, 31],
  ],
  rowKeys: ['d-med', 'd-ort'],
  totals: ['Total', 2480, 37.9],
  summary: [
    { key: 'visits', label: 'OP visits', value: 2480, type: 'Integer' },
    { key: 'perDay', label: 'Visits per day', value: 826.7, type: 'Decimal' },
  ],
  chart: {
    type: 'Bar',
    categoryKey: 'department',
    categoryLabel: 'Department',
    categoryType: 'Text',
    categories: ['General Medicine', 'Orthopaedics'],
    series: [
      { key: 'visits', label: 'Visits', type: 'Integer', values: [1480, 1000] },
      { key: 'newPercent', label: 'New patients', type: 'Percent', values: [42.5, 31] },
    ],
    timeSeries: false,
    keys: ['d-med', 'd-ort'],
  },
  drillDown: { reportId: 'daily-revenue', parameterKey: 'departmentId', label: 'Open its days', parameters: null },
  notes: ['Visits of every kind are counted.'],
  page: 1,
  pageSize: 50,
  totalRows: 2,
  truncated: false,
  sort: null,
  desc: false,
  generatedAt: new Date().toISOString(),
  dataSource: 'Reporting copy',
  containsPatientIdentifiers: false,
  pdfNotice: null,
};

export const DAILY_REVENUE_RESULT: ReportResult = {
  ...OP_CENSUS_RESULT,
  reportId: 'daily-revenue',
  title: 'Daily revenue',
  category: 'Revenue',
  columns: [
    { key: 'day', label: 'Day', type: 'Date', isPatientIdentifier: false },
    { key: 'net', label: 'Net revenue', type: 'Money', isPatientIdentifier: false },
  ],
  rows: [
    ['2026-12-01', 410_000],
    ['2026-12-02', 385_500],
    ['2026-12-03', 442_250],
  ],
  rowKeys: null,
  totals: ['Total', 1_237_750],
  summary: [{ key: 'net', label: 'Net revenue', value: 1_237_750, type: 'Money' }],
  chart: {
    type: 'Line',
    categoryKey: 'day',
    categoryLabel: 'Day',
    categoryType: 'Date',
    categories: ['2026-12-01', '2026-12-02', '2026-12-03'],
    series: [{ key: 'net', label: 'Net revenue', type: 'Money', values: [410_000, 385_500, 442_250] }],
    timeSeries: true,
    keys: null,
  },
  drillDown: null,
  notes: [],
  totalRows: 3,
};

export const MONTHLY: MonthlyReport = {
  month: '2026-12-01',
  to: '2026-12-03',
  running: true,
  previousFrom: '2026-11-01',
  previousTo: '2026-11-03',
  facilityName: 'Nana Hospitals, Main',
  departmentName: null,
  figures: [
    { ...OP_VISITS, reportId: null, target: null },
    {
      ...OP_VISITS,
      key: 'discharges',
      label: 'Discharges',
      value: 61,
      previous: 70,
      changePercent: -12.9,
      reportId: null,
      definition: 'In-patient stays that ended in the period.',
      trend: [
        { date: '2026-12-01', value: 20 },
        { date: '2026-12-02', value: 22 },
        { date: '2026-12-03', value: 19 },
      ],
      target: null,
    },
    {
      ...OP_VISITS,
      key: 'alos',
      label: 'Average length of stay',
      unit: 'days',
      value: 3.4,
      previous: 3.6,
      changePercent: -5.6,
      higherIsBetter: false,
      reportId: null,
      definition: 'Mean days of the stays that ended in the period.',
      trend: null,
      target: null,
    },
  ],
  sections: [
    { key: 'opd', title: 'Out-patients (OPD)', report: { ...OP_CENSUS_RESULT, drillDown: null, rowKeys: null } },
    {
      key: 'ipd',
      title: 'In-patients (IPD)',
      report: {
        ...OP_CENSUS_RESULT,
        reportId: 'ip-admissions-discharges',
        title: 'Admissions and discharges',
        columns: [
          { key: 'day', label: 'Day', type: 'Date', isPatientIdentifier: false },
          { key: 'admissions', label: 'Admissions', type: 'Integer', isPatientIdentifier: false },
          { key: 'discharges', label: 'Discharges', type: 'Integer', isPatientIdentifier: false },
        ],
        rows: [
          ['2026-12-01', 24, 20],
          ['2026-12-02', 21, 22],
          ['2026-12-03', 26, 19],
        ],
        rowKeys: null,
        totals: ['Total', 71, 61],
        summary: [{ key: 'admissions', label: 'Admissions', value: 71, type: 'Integer' }],
        chart: null,
        drillDown: null,
        notes: [],
        totalRows: 3,
      },
    },
  ],
  generatedAt: new Date().toISOString(),
  dataSource: 'Reporting copy',
};

/** What the server answers someone given everything, once signed in. */
export const ANSWERS = {
  'GET /api/v1/executive/access': EVERYTHING,
  'GET /api/v1/executive/facilities': FACILITIES,
  'GET /api/v1/executive/kpis': KPIS,
  'GET /api/v1/executive/reports': CATALOGUE,
  'GET /api/v1/executive/reports/op-census/run': OP_CENSUS_RESULT,
  'GET /api/v1/executive/reports/daily-revenue/run': DAILY_REVENUE_RESULT,
  'GET /api/v1/executive/monthly': MONTHLY,
  'GET /api/v1/executive/lookups/facilities': FACILITIES.facilities,
  'GET /api/v1/executive/lookups/departments': DEPARTMENTS,
};
