import type { PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import {
  emptyVitals,
  vitalChips,
  type GlucoseTiming,
  type TemperatureUnit,
  type VitalChip,
  type VitalFlag,
  type VitalsValues,
} from '@/modules/emr/vitals';
import { campKeys, type MedicalCampStatus } from './camps';

// The people seen at a medical camp: name, age, phone number and vital signs (docs/modules/pharmacy.md, "Camp visitors").
// Health details of people who are not registered patients, under a permission of their own.

export interface CampForVisitors {
  id: string;
  number: string;
  name: string;
  campDate: string;
  place: string;
  doctorName: string | null;
  status: MedicalCampStatus;
  peopleRecorded: number;
  withoutVitals: number;
}

interface CampVitals {
  pulse: number | null;
  respiratoryRate: number | null;
  systolicBp: number | null;
  diastolicBp: number | null;
  spO2: number | null;
  heightCm: number | null;
  weightKg: number | null;
  bloodGlucose: number | null;
  glucoseTiming: GlucoseTiming;
}

export interface CampVisitorListItem extends CampVitals {
  id: string;
  serialNumber: number;
  name: string;
  ageYears: number;
  ageMonths: number | null;
  /** Masked; opening the person shows it in full. */
  phone: string | null;
  hasVitals: boolean;
  temperatureCelsius: number | null;
  bmi: number | null;
  flags: VitalFlag[];
  recordedAt: string;
  recordedBy: string | null;
}

export interface CampVisitorDetail extends CampVitals {
  id: string;
  serialNumber: number;
  name: string;
  ageYears: number;
  ageMonths: number | null;
  phone: string | null;
  temperature: number | null;
  temperatureUnit: TemperatureUnit;
  bmi: number | null;
  flags: VitalFlag[];
  isEnteredInError: boolean;
  enteredInErrorReason: string | null;
  version: number;
}

export interface SaveCampVisitorRequest extends CampVitals {
  name: string;
  ageYears: number | null;
  ageMonths: number | null;
  phone: string | null;
  noPhone: boolean;
  temperature: number | null;
  temperatureUnit: TemperatureUnit;
  confirmedNotRepeated: boolean;
  version?: number;
}

export interface CampVisitorSaved {
  id: string;
  serialNumber: number;
  flags: VitalFlag[];
}

export interface CampVisitorFilters {
  search?: string;
  withoutVitals?: boolean;
  page?: number;
}

const BASE = '/api/v1/pharmacy/camps';

/** Every camp to choose from, newest first: those who record visitors have no other screen to find an old one on. */
async function allCamps(signal: AbortSignal): Promise<CampForVisitors[]> {
  const camps: CampForVisitors[] = [];
  for (let page = 1; ; page++) {
    const next = await api.get<PagedResult<CampForVisitors>>(`${BASE}/for-visitors`, {
      query: { page, pageSize: 200 },
      signal,
    });
    camps.push(...next.items);
    if (next.items.length === 0 || camps.length >= next.totalCount) return camps;
  }
}

export const campVisitorQueries = {
  camps: () =>
    queryOptions({
      queryKey: [...campKeys.all, 'for-visitors'],
      queryFn: ({ signal }) => allCamps(signal),
    }),
  camp: (campId: string) =>
    queryOptions({
      queryKey: [...campKeys.all, 'for-visitors', campId],
      queryFn: ({ signal }) => api.get<CampForVisitors>(`${BASE}/${campId}/for-visitors`, { signal }),
    }),
  list: (campId: string, filters: CampVisitorFilters) =>
    queryOptions({
      queryKey: [...campKeys.all, 'visitors', campId, 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<CampVisitorListItem>>(`${BASE}/${campId}/visitors`, {
          query: { ...filters, pageSize: 25 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  detail: (campId: string, id: string) =>
    queryOptions({
      queryKey: [...campKeys.all, 'visitors', campId, 'detail', id],
      queryFn: ({ signal }) => api.get<CampVisitorDetail>(`${BASE}/${campId}/visitors/${id}`, { signal }),
      // Edited from what the server holds now, with its version.
      staleTime: 0,
      gcTime: 0,
    }),
};

export const campVisitorApi = {
  record: (campId: string, body: SaveCampVisitorRequest) =>
    api.post<CampVisitorSaved>(`${BASE}/${campId}/visitors`, body),
  correct: (campId: string, id: string, body: SaveCampVisitorRequest) =>
    api.put<CampVisitorSaved>(`${BASE}/${campId}/visitors/${id}`, body),
  enteredInError: (campId: string, id: string, reason: string, version: number) =>
    api.post<void>(`${BASE}/${campId}/visitors/${id}/entered-in-error`, { reason, version }),
};

/** The camp to open the screen on: the latest one held that is still open, else the next one, else the latest of all. */
export function campToShow(camps: readonly CampForVisitors[], today: string): CampForVisitors | undefined {
  const open = camps.filter((c) => c.status === 'Open').toSorted((a, b) => b.campDate.localeCompare(a.campDate));
  return open.find((c) => c.campDate <= today) ?? open.at(-1) ?? camps[0];
}

/** Who the person is, as typed. */
export interface PersonValues {
  name: string;
  ageYears: string;
  ageMonths: string;
  phone: string;
  noPhone: boolean;
}

export const emptyPerson: PersonValues = { name: '', ageYears: '', ageMonths: '', phone: '', noPhone: false };

/** The form for one person. */
export interface VisitorValues {
  person: PersonValues;
  vitals: VitalsValues;
}

export const emptyVisitor: VisitorValues = { person: emptyPerson, vitals: emptyVitals };

/** Months are asked for a child under three, whose usual pulse and breathing change month by month. */
export const asksMonths = (ageYears: string) => ageYears.trim() !== '' && Number(ageYears) < 3;

const wholeBetween = (text: string, min: number, max: number) => {
  const value = Number(text);
  return text.trim() !== '' && Number.isInteger(value) && value >= min && value <= max;
};

/** What stops the person from being saved, by field; empty when all is there. */
export function personProblems(person: PersonValues): Partial<Record<keyof PersonValues, string>> {
  const problems: Partial<Record<keyof PersonValues, string>> = {};
  if (!person.name.trim()) {
    problems.name = "Enter the person's name.";
  }
  if (!wholeBetween(person.ageYears, 0, 130)) {
    problems.ageYears = 'Enter the age in years, 0 for a baby.';
  }
  if (asksMonths(person.ageYears) && person.ageMonths.trim() && !wholeBetween(person.ageMonths, 0, 11)) {
    problems.ageMonths = '0 to 11.';
  }
  if (!person.noPhone && person.phone.replace(/\D/g, '').length < 8) {
    problems.phone = 'Enter the phone number, or tick No phone.';
  }
  return problems;
}

export function toRequest(
  person: PersonValues,
  vitals: VitalsValues,
  options: { confirmedNotRepeated?: boolean; version?: number } = {},
): SaveCampVisitorRequest {
  return {
    name: person.name.trim(),
    ageYears: Number(person.ageYears),
    ageMonths: asksMonths(person.ageYears) && person.ageMonths.trim() ? Number(person.ageMonths) : null,
    phone: person.noPhone ? null : person.phone.trim(),
    noPhone: person.noPhone,
    temperature: vitals.temperature,
    temperatureUnit: vitals.temperatureUnit,
    pulse: vitals.pulse,
    respiratoryRate: vitals.respiratoryRate,
    systolicBp: vitals.systolicBp,
    diastolicBp: vitals.diastolicBp,
    spO2: vitals.spO2,
    heightCm: vitals.heightCm,
    weightKg: vitals.weightKg,
    bloodGlucose: vitals.bloodGlucose,
    glucoseTiming: vitals.glucoseTiming,
    confirmedNotRepeated: options.confirmedNotRepeated ?? false,
    ...(options.version === undefined ? {} : { version: options.version }),
  };
}

/** The saved person as the form edits them. */
export function toValues(visitor: CampVisitorDetail): VisitorValues {
  return {
    person: {
      name: visitor.name,
      ageYears: String(visitor.ageYears),
      ageMonths: visitor.ageMonths?.toString() ?? '',
      phone: visitor.phone ?? '',
      noPhone: visitor.phone === null,
    },
    vitals: {
      ...emptyVitals,
      temperature: visitor.temperature,
      temperatureUnit: visitor.temperatureUnit,
      pulse: visitor.pulse,
      respiratoryRate: visitor.respiratoryRate,
      systolicBp: visitor.systolicBp,
      diastolicBp: visitor.diastolicBp,
      spO2: visitor.spO2,
      heightCm: visitor.heightCm,
      weightKg: visitor.weightKg,
      bloodGlucose: visitor.bloodGlucose,
      glucoseTiming: visitor.glucoseTiming,
    },
  };
}

/** "64 y", "7 m" or "2 y 4 m". */
export function formatCampAge(visitor: Pick<CampVisitorListItem, 'ageYears' | 'ageMonths'>): string {
  const months = visitor.ageMonths ? `${visitor.ageMonths} m` : '';
  return visitor.ageYears === 0 && months ? months : `${visitor.ageYears} y${months ? ` ${months}` : ''}`;
}

/** The vital signs taken, as the chart shows them; a height alone has no BMI to show it with. */
export function campVitalChips(visitor: CampVisitorListItem): VitalChip[] {
  const chips = vitalChips({ ...visitor, painScore: null, gcs: null });
  return visitor.heightCm !== null && visitor.weightKg === null
    ? [...chips, { parameter: 'bmi', label: 'Height', value: `${visitor.heightCm} cm` }]
    : chips;
}
