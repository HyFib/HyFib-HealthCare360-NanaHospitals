import { formatDateOnly, type PagedResult } from '@hc360/core';
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { AADHAAR_CONSENT_NEEDED, isValidAadhaar } from '@/modules/patients/validation';
import {
  emptyVitals,
  vitalChips,
  type GlucoseTiming,
  type TemperatureUnit,
  type VitalChip,
  type VitalFlag,
  type VitalsValues,
} from '@/modules/emr/vitals';
import { campKeys, campStatusLabel, type MedicalCampStatus } from '@/modules/pharmacy/camps';

// The people seen at a medical camp: name, age, phone numbers and vital signs (docs/modules/pharmacy.md, "Camp records").
// Health details of people who are not registered patients. The administration enters them, one by one or from an Excel
// file, finds and corrects them. A role the hospital gives the entering alone is told only the number each was saved under.

export interface CampForVisitors {
  id: string;
  number: string;
  name: string;
  campDate: string;
  place: string;
  /** Null, like the counts, for whoever only enters people. */
  doctorName: string | null;
  status: MedicalCampStatus;
  peopleRecorded: number | null;
  withoutVitals: number | null;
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

/** The camp a person was seen at, and how long the hospital keeps their record. */
interface SeenAt {
  campId: string;
  campNumber: string;
  campName: string;
  campDate: string;
  keepUntil: string;
}

export interface CampVisitorListItem extends CampVitals, SeenAt {
  id: string;
  serialNumber: number;
  name: string;
  ageYears: number;
  ageMonths: number | null;
  /** Masked, like the alternate number; opening the person shows both in full. */
  phone: string | null;
  alternatePhone: string | null;
  /** All that is shown of the Aadhaar number; null when none was given. */
  aadhaarLast4: string | null;
  /** The full number is on record, for those who may open it. */
  aadhaarInFull?: boolean;
  hasVitals: boolean;
  temperatureCelsius: number | null;
  bmi: number | null;
  flags: VitalFlag[];
  mayContact: boolean;
  recordedAt: string;
  recordedBy: string | null;
}

export interface CampVisitorDetail extends CampVitals, SeenAt {
  id: string;
  campStatus: MedicalCampStatus;
  serialNumber: number;
  name: string;
  ageYears: number;
  ageMonths: number | null;
  phone: string | null;
  alternatePhone: string | null;
  aadhaarLast4: string | null;
  temperature: number | null;
  temperatureUnit: TemperatureUnit;
  bmi: number | null;
  flags: VitalFlag[];
  mayContact: boolean;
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
  alternatePhone: string | null;
  /** Left out of a correction, what is on record stays. */
  aadhaarNumber: string | null;
  removeAadhaar: boolean;
  /** Ticked that the person agreed to give the Aadhaar number; a number without it is refused. */
  aadhaarConsent: boolean;
  mayContact: boolean;
  temperature: number | null;
  temperatureUnit: TemperatureUnit;
  confirmedNotRepeated: boolean;
  version?: number;
}

export interface CampVisitorSaved {
  id: string;
  serialNumber: number;
  flags: VitalFlag[];
  /** To correct a slip in what was just saved. */
  version: number;
}

/** What a filled Excel file holds for a camp, and what was or would be saved. */
export interface CampFileResult {
  /** Nothing was saved: the file was only read, or a row needs correcting. */
  checked: boolean;
  people: number;
  added: number;
  /** Of those added, the ones who agreed to be called. */
  mayContact: number;
  alreadyRecorded: { row: number; name: string; serialNumber: number }[];
  problems: { row: number; column: string; message: string }[];
  critical: { row: number; name: string; serialNumber: number | null; messages: string[] }[];
}

/** What adding a camp's people to the CRM did. */
export interface CampLeadsAdded {
  added: number;
  alreadyInCrm: number;
  notAgreed: number;
  withoutPhone: number;
}

export interface CampVisitorFilters {
  search?: string;
  /** Only the people of this camp. */
  camp?: string;
  withoutVitals?: boolean;
  /** Only the people of camps held longer ago than camp records are kept. */
  pastPeriod?: boolean;
  page?: number;
}

const BASE = '/api/v1/camp-records';

/** Every camp to choose from, newest first: the open ones, and for the administration the closed ones too. */
async function allCamps(signal: AbortSignal): Promise<CampForVisitors[]> {
  const camps: CampForVisitors[] = [];
  for (let page = 1; ; page++) {
    const next = await api.get<PagedResult<CampForVisitors>>(`${BASE}/camps`, {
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
      queryFn: ({ signal }) => api.get<CampForVisitors>(`${BASE}/camps/${campId}`, { signal }),
    }),
  list: (filters: CampVisitorFilters) =>
    queryOptions({
      queryKey: [...campKeys.all, 'visitors', 'list', filters],
      queryFn: ({ signal }) =>
        api.get<PagedResult<CampVisitorListItem>>(`${BASE}/visitors`, {
          query: { ...filters, pageSize: 25 },
          signal,
        }),
      placeholderData: keepPreviousData,
    }),
  detail: (id: string) =>
    queryOptions({
      queryKey: [...campKeys.all, 'visitors', 'detail', id],
      queryFn: ({ signal }) => api.get<CampVisitorDetail>(`${BASE}/visitors/${id}`, { signal }),
      // Edited from what the server holds now, with its version.
      staleTime: 0,
      gcTime: 0,
    }),
};

export const campVisitorApi = {
  record: (campId: string, body: SaveCampVisitorRequest) =>
    api.post<CampVisitorSaved>(`${BASE}/camps/${campId}/visitors`, body),
  correct: (id: string, body: SaveCampVisitorRequest) => api.put<CampVisitorSaved>(`${BASE}/visitors/${id}`, body),
  /** The empty Excel file to fill in for the camp. */
  format: (campId: string) => api.download(`${BASE}/camps/${campId}/format`),
  /** `dryRun` reads the file and says what would be saved. */
  upload: (campId: string, file: File, dryRun: boolean) => {
    const form = new FormData();
    form.append('file', file, file.name);
    form.append('dryRun', String(dryRun));
    return api.post<CampFileResult>(`${BASE}/camps/${campId}/uploads`, form, { timeoutMs: 120_000 });
  },
  /** The camp's people who agreed to be called become leads, once each. */
  addToCrm: (campId: string) => api.post<CampLeadsAdded>(`/api/v1/crm/leads/from-camp/${campId}`),
  enteredInError: (id: string, reason: string, version: number) =>
    api.post<void>(`${BASE}/visitors/${id}/entered-in-error`, { reason, version }),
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
  alternatePhone: string;
  aadhaar: string;
  /** The person agreed to give the number typed. */
  aadhaarConsent: boolean;
  /** Take the Aadhaar number on record off it. */
  removeAadhaar: boolean;
  /** The person agreed that the hospital may call them. */
  mayContact: boolean;
}

export const emptyPerson: PersonValues = {
  name: '',
  ageYears: '',
  ageMonths: '',
  phone: '',
  noPhone: false,
  alternatePhone: '',
  aadhaar: '',
  aadhaarConsent: false,
  removeAadhaar: false,
  mayContact: false,
};

/** The form for one person. */
export interface VisitorValues {
  person: PersonValues;
  vitals: VitalsValues;
}

export const emptyVisitor: VisitorValues = { person: emptyPerson, vitals: emptyVitals };

/** Months are asked for a child under three, whose usual pulse and breathing change month by month. */
export const asksMonths = (ageYears: string) => ageYears.trim() !== '' && Number(ageYears) < 3;

const digitsOf = (text: string) => text.replace(/\D/g, '');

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
  if (!person.noPhone && digitsOf(person.phone).length < 8) {
    problems.phone = 'Enter the phone number, or tick No phone.';
  }
  if (person.alternatePhone.trim()) {
    if (digitsOf(person.alternatePhone).length < 8) {
      problems.alternatePhone = 'Enter the whole number, or leave it blank.';
    } else if (!person.noPhone && digitsOf(person.alternatePhone).slice(-10) === digitsOf(person.phone).slice(-10)) {
      problems.alternatePhone = 'Enter a different number from the phone number, or leave it blank.';
    }
  }
  if (person.aadhaar.trim() && !person.removeAadhaar) {
    if (!isValidAadhaar(person.aadhaar)) {
      problems.aadhaar = 'Enter a valid 12-digit Aadhaar number, or leave it blank.';
    }
    if (!person.aadhaarConsent) problems.aadhaarConsent = AADHAAR_CONSENT_NEEDED;
  }
  return problems;
}

export function toRequest(
  person: PersonValues,
  vitals: VitalsValues,
  options: { confirmedNotRepeated?: boolean; version?: number } = {},
): SaveCampVisitorRequest {
  const aadhaarNumber = person.removeAadhaar ? null : person.aadhaar.trim() || null;
  return {
    name: person.name.trim(),
    ageYears: Number(person.ageYears),
    ageMonths: asksMonths(person.ageYears) && person.ageMonths.trim() ? Number(person.ageMonths) : null,
    phone: person.noPhone ? null : person.phone.trim(),
    noPhone: person.noPhone,
    alternatePhone: person.alternatePhone.trim() || null,
    aadhaarNumber,
    removeAadhaar: person.removeAadhaar,
    // The tick is about the number typed, so it goes with one only.
    aadhaarConsent: aadhaarNumber !== null && person.aadhaarConsent,
    mayContact: person.mayContact,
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
      alternatePhone: visitor.alternatePhone ?? '',
      aadhaar: '',
      aadhaarConsent: false,
      removeAadhaar: false,
      mayContact: visitor.mayContact,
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

/** "1 person" or "42 people". */
export const people = (count: number) => (count === 1 ? '1 person' : `${count.toLocaleString('en-IN')} people`);

/** Why a chosen file is not worth sending; null when it is. */
export function checkCampFile(file: { name: string; size: number }): string | null {
  if (!file.name.toLowerCase().endsWith('.xlsx')) {
    return 'Choose the filled Excel format, a file that ends in .xlsx.';
  }
  if (file.size === 0) return 'The file is empty.';
  return file.size > 5 * 1024 * 1024
    ? "The file is larger than 5 MB, more than a camp's list is. Use the format downloaded here, without pictures."
    : null;
}

/** What adding to the CRM did, with why the others were left out. */
export function leadsAddedText({ added, alreadyInCrm, notAgreed, withoutPhone }: CampLeadsAdded): string {
  const left = [
    alreadyInCrm > 0 && `${alreadyInCrm} already there`,
    notAgreed > 0 && `${notAgreed} did not agree to a call`,
    withoutPhone > 0 && `${withoutPhone} without a phone number`,
  ].filter(Boolean);
  const did = added === 0 ? 'Nobody new was added to the CRM' : `Added ${people(added)} to the CRM as leads`;
  return `${did}${left.length > 0 ? ` (${left.join(', ')})` : ''}.`;
}

/** A camp as a choice in a list: its day, its name, and its state unless it is open. */
export const campChoice = (camp: CampForVisitors) =>
  `${formatDateOnly(camp.campDate)}, ${camp.name}${camp.status === 'Open' ? '' : ` (${campStatusLabel[camp.status].toLowerCase()})`}`;
