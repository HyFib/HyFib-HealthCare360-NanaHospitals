// Camp records for the role access check: people seen at the open camp of roleAccess/pharmacy.ts. Made-up names and numbers.
import type { CampForVisitors, CampVisitorDetail, CampVisitorListItem } from '@/modules/camp-records/campVisitors';
import { paged, type FakeAnswers } from '../fakeApi';
import { RECORD_ID } from '../roleAccessIds';
import { CAMPS } from './pharmacy';

const now = Date.now();
const minutesAgo = (minutes: number) => new Date(now - minutes * 60_000).toISOString();
const dateIn = (days: number) => new Date(now + days * 86_400_000).toISOString().slice(0, 10);
const id = (suffix: string) => `0192a000-0000-7000-8000-0000000fa${suffix}`;

// The people seen at the open camp: one well, one whose blood pressure needs the doctor at once, one not yet measured.
export const CAMPS_FOR_VISITORS: CampForVisitors[] = CAMPS.filter((c) => c.status !== 'Cancelled').map((c) => ({
  id: c.id,
  number: c.number,
  name: c.name,
  campDate: c.campDate,
  place: c.place,
  doctorName: c.doctorName,
  status: c.status,
  peopleRecorded: c.peopleRecorded,
  withoutVitals: c.id === RECORD_ID ? 1 : 0,
}));

/** Everyone here is of the open camp, kept 5 years from its day. */
const SEEN_AT = {
  campId: CAMPS_FOR_VISITORS[0]!.id,
  campNumber: CAMPS_FOR_VISITORS[0]!.number,
  campName: CAMPS_FOR_VISITORS[0]!.name,
  campDate: CAMPS_FOR_VISITORS[0]!.campDate,
  keepUntil: dateIn(5 * 365),
};

const NO_VITALS = {
  hasVitals: false,
  temperatureCelsius: null,
  pulse: null,
  respiratoryRate: null,
  systolicBp: null,
  diastolicBp: null,
  spO2: null,
  heightCm: null,
  weightKg: null,
  bmi: null,
  bloodGlucose: null,
  glucoseTiming: 'Random',
  flags: [],
  mayContact: false,
} as const;

export const CAMP_VISITORS: CampVisitorListItem[] = [
  {
    ...SEEN_AT,
    ...NO_VITALS,
    flags: [],
    id: id('c33'),
    serialNumber: 3,
    name: 'Baby of Meenakshi',
    ageYears: 0,
    ageMonths: 7,
    phone: null,
    alternatePhone: null,
    aadhaarLast4: null,
    recordedAt: minutesAgo(2),
    recordedBy: 'Lakshmi Narayanan',
  },
  {
    ...SEEN_AT,
    id: RECORD_ID,
    serialNumber: 2,
    name: 'Venkatasubramanian Alagarsamy',
    ageYears: 64,
    ageMonths: null,
    phone: '+91******4417',
    alternatePhone: '+91******6620',
    aadhaarLast4: '0019',
    mayContact: true,
    hasVitals: true,
    temperatureCelsius: 37,
    pulse: 104,
    respiratoryRate: 18,
    systolicBp: 192,
    diastolicBp: 124,
    spO2: 96,
    heightCm: 168,
    weightKg: 81.5,
    bmi: 28.9,
    bloodGlucose: 286,
    glucoseTiming: 'Random',
    flags: [
      {
        parameter: 'systolicBp',
        value: 192,
        direction: 'High',
        severity: 'Critical',
        message: 'Hypertensive crisis range (≥ 180 systolic)',
      },
    ],
    recordedAt: minutesAgo(9),
    recordedBy: 'Lakshmi Narayanan',
  },
  {
    ...SEEN_AT,
    ...NO_VITALS,
    flags: [],
    id: id('c31'),
    serialNumber: 1,
    name: 'Selvi M.',
    ageYears: 38,
    ageMonths: null,
    phone: '+91******2290',
    alternatePhone: null,
    aadhaarLast4: null,
    hasVitals: true,
    pulse: 76,
    systolicBp: 118,
    diastolicBp: 76,
    recordedAt: minutesAgo(14),
    recordedBy: 'Lakshmi Narayanan',
  },
];

export const CAMP_VISITOR: CampVisitorDetail = {
  ...SEEN_AT,
  id: RECORD_ID,
  campStatus: 'Open',
  serialNumber: 2,
  name: 'Venkatasubramanian Alagarsamy',
  ageYears: 64,
  ageMonths: null,
  phone: '+919800004417',
  alternatePhone: '+919800006620',
  aadhaarLast4: '0019',
  temperature: 98.6,
  temperatureUnit: 'Fahrenheit',
  pulse: 104,
  respiratoryRate: 18,
  systolicBp: 192,
  diastolicBp: 124,
  spO2: 96,
  heightCm: 168,
  weightKg: 81.5,
  bmi: 28.9,
  bloodGlucose: 286,
  glucoseTiming: 'Random',
  flags: CAMP_VISITORS[1]!.flags,
  mayContact: true,
  isEnteredInError: false,
  enteredInErrorReason: null,
  version: 3,
};

export const ANSWERS: FakeAnswers = {
  'GET /api/v1/camp-records/camps': paged(CAMPS_FOR_VISITORS),
  [`GET /api/v1/camp-records/camps/${RECORD_ID}`]: CAMPS_FOR_VISITORS[0],
  'GET /api/v1/camp-records/visitors': paged(CAMP_VISITORS),
  [`GET /api/v1/camp-records/visitors/${RECORD_ID}`]: CAMP_VISITOR,
};
