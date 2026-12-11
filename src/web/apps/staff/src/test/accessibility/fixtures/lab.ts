import type { LabTestDetail, ResultSheet, ResultSheetLine } from '@/modules/lab/api';
import { paged, type FakeAnswers, type FakeRequest } from '../../fakeApi';

// The lab's result sheet with canned data: a sample whose results run high and low, so every kind of flag chip shows.

const now = Date.now();
const minutesAgo = (minutes: number) => new Date(now - minutes * 60_000).toISOString();

export const SAMPLE_ID = '0192a000-0000-7000-8000-000000000b01';
const ORDER_ID = '0192a000-0000-7000-8000-000000000b11';
const ITEM_ID = '0192a000-0000-7000-8000-000000000b31';
const PATIENT_ID = '0192a000-0000-7000-8000-000000000001';

const line = (
  n: number,
  overrides: Partial<ResultSheetLine> & Pick<ResultSheetLine, 'testCode' | 'testName'>,
): ResultSheetLine => ({
  resultId: `0192a000-0000-7000-8000-000000000b2${n}`,
  labTestId: `0192a000-0000-7000-8000-000000000b4${n}`,
  displayOrder: n,
  labOrderItemId: ITEM_ID,
  orderedTest: 'Complete blood count',
  groupName: null,
  resultType: 'Numeric',
  status: 'Entered',
  value: null,
  unit: null,
  decimals: 0,
  options: [],
  flag: null,
  isCritical: false,
  referenceText: null,
  previousValue: null,
  previousResultAt: null,
  deltaPercent: null,
  deltaExceeded: false,
  autoValidated: false,
  instrumentCode: 'XN-550',
  instrumentUnit: null,
  instrumentFlags: null,
  instrumentStatus: 'F',
  instrumentComment: null,
  heldReasons: [],
  method: null,
  remarks: null,
  organism: null,
  colonyCount: null,
  susceptibilities: [],
  enteredAt: minutesAgo(20),
  verifiedAt: null,
  hasCriticalCall: false,
  version: 1,
  ...overrides,
});

/** One of each flag a result can carry: low, normal, high, critically low and critically high. */
const LINES: ResultSheetLine[] = [
  line(1, {
    testCode: 'HB',
    testName: 'Haemoglobin',
    value: '9.1',
    unit: 'g/dL',
    decimals: 1,
    flag: 'Low',
    referenceText: '12.0 - 15.0',
  }),
  line(2, {
    testCode: 'TLC',
    testName: 'Total leucocyte count',
    value: '7.8',
    unit: '10³/µL',
    decimals: 1,
    flag: 'Normal',
    referenceText: '4.0 - 11.0',
  }),
  line(3, {
    testCode: 'NEUT',
    testName: 'Neutrophils',
    value: '78',
    unit: '%',
    flag: 'High',
    referenceText: '40 - 75',
  }),
  line(4, {
    testCode: 'PLT',
    testName: 'Platelet count',
    value: '18',
    unit: '10³/µL',
    flag: 'CriticalLow',
    isCritical: true,
    referenceText: '150 - 410',
  }),
  line(5, {
    testCode: 'WBC',
    testName: 'White cell count, manual',
    value: '41',
    unit: '10³/µL',
    flag: 'CriticalHigh',
    isCritical: true,
    referenceText: '4.0 - 11.0',
  }),
];

export const RESULT_SHEET: ResultSheet = {
  sampleId: SAMPLE_ID,
  barcode: '260004512',
  sampleStatus: 'InProcess',
  labOrderId: ORDER_ID,
  accessionNumber: 'NHPLB260000412',
  patientId: PATIENT_ID,
  uhid: 'NH26000123',
  patientName: 'Asha Devi',
  ageSex: '39Y / F',
  clinicalNotes: null,
  lines: LINES,
};

/** Each analyte's master, which the sheet loads for its reference intervals. */
const LAB_TESTS: LabTestDetail[] = LINES.map((l) => ({
  id: l.labTestId,
  code: l.testCode,
  name: l.testName,
  shortName: null,
  section: 'Hematology',
  specimenType: 'WholeBlood',
  container: 'Edta',
  method: null,
  tatHours: 4,
  loinc: null,
  loincName: null,
  serviceItemId: null,
  isOrderable: false,
  isPanel: false,
  resultType: l.resultType,
  unit: l.unit,
  decimals: l.decimals,
  options: [],
  instrumentChannelCodes: [l.testCode],
  qcGroup: null,
  deltaThresholdPercent: 50,
  allowAutoValidation: false,
  preparation: null,
  drawSeparately: false,
  interpretation: null,
  defaultReferralLabId: null,
  displayOrder: l.displayOrder,
  isProvisional: false,
  isActive: true,
  components: [],
  ranges: [],
  version: 1,
}));

export const RESULT_SHEET_ANSWERS: FakeAnswers = {
  [`GET /api/v1/lab/samples/${SAMPLE_ID}/results`]: RESULT_SHEET,
  'GET /api/v1/lab/tests/*': (request: FakeRequest) =>
    LAB_TESTS.find((test) => test.id === request.path.split('/').at(-1)),
  'GET /api/v1/lab/worklist': paged([]),
  'GET /api/v1/lab/qc/status': [],
  'GET /api/v1/lab/unmatched-results': paged([]),
  [`GET /api/v1/patients/${PATIENT_ID}/payer`]: { current: null },
  [`GET /api/v1/emr/patients/${PATIENT_ID}/flags`]: { allergyStatus: 'NoKnownAllergies', allergies: [], alerts: [] },
};
