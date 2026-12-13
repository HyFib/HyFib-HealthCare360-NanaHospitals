import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { FluidDirection, FluidRoute } from './fluidBalance';
import type { AmbulatoryAid, GaitType, PainScaleKind, RiskLevel } from './riskScales';
import type { NursingShift } from './time';
import type { CarePlanProblemDto } from './wardCareApi';
import type { WardOrderSafety } from './wardOrderSafety';

// ------------------------------------------------------------------ nursing notes and handovers

export const NOTE_CATEGORIES = ['General', 'Observation', 'Procedure', 'Incident', 'Education'] as const;
export type NursingNoteCategory = (typeof NOTE_CATEGORIES)[number];
export const NOTE_CATEGORY_LABEL: Record<NursingNoteCategory, string> = {
  General: 'General',
  Observation: 'Observation',
  Procedure: 'Procedure',
  Incident: 'Incident',
  Education: 'Patient education',
};

export interface NursingNoteDto {
  id: string;
  dutyDate: string;
  shift: NursingShift;
  category: NursingNoteCategory;
  note: string;
  noteFor: string;
  recordedAt: string;
  recordedByName: string | null;
  isLateEntry: boolean;
}

export interface HandoverDto {
  id: string;
  admissionId: string;
  patientId: string;
  wardId: string | null;
  dutyDate: string;
  fromShift: NursingShift;
  situation: string;
  background: string | null;
  assessment: string | null;
  recommendation: string | null;
  pendingTasks: string | null;
  handedOverAt: string;
  handedOverByName: string | null;
  acknowledgedAt: string | null;
  acknowledgedByName: string | null;
}

export interface WardHandoverItem {
  handover: HandoverDto;
  uhid: string;
  patientName: string;
  bedLabel: string | null;
  /** The stay's active care-plan problems, with their last evaluation. */
  carePlan?: CarePlanProblemDto[] | null;
  /**
   * The user may not open the patient's chart: the handover comes without its SBAR and pending tasks (and a restricted
   * patient's name reads "Restricted patient"). The patient's own handover tab shows it to whoever may open the chart.
   */
  withheld?: boolean;
}

export interface AddHandoverRequest {
  situation: string;
  background: string | null;
  assessment: string | null;
  recommendation: string | null;
  pendingTasks: string | null;
}

// ------------------------------------------------------------------ intake / output

export interface IntakeOutputDto {
  id: string;
  recordedAt: string;
  shift: NursingShift;
  direction: FluidDirection;
  route: FluidRoute;
  volumeMl: number;
  description: string | null;
  notes: string | null;
  recordedByName: string | null;
}

export interface FluidBalanceSummaryDto {
  from: string;
  to: string;
  total: { intakeMl: number; outputMl: number; balanceMl: number };
  byShift: { shift: NursingShift; intakeMl: number; outputMl: number; balanceMl: number }[];
  byRoute: { route: FluidRoute; direction: FluidDirection; volumeMl: number }[];
}

export interface IntakeOutputChart {
  dutyDate: string;
  balance: FluidBalanceSummaryDto;
  entries: IntakeOutputDto[];
}

export interface AddIntakeOutputRequest {
  direction: FluidDirection;
  route: FluidRoute;
  volumeMl: number;
  recordedAt: string | null;
  description: string | null;
  notes: string | null;
}

// ------------------------------------------------------------------ risk assessments

export type AssessmentType = 'MorseFall' | 'Braden' | 'Pain';
export const ASSESSMENT_LABEL: Record<AssessmentType, string> = {
  MorseFall: 'Fall risk (Morse)',
  Braden: 'Pressure injury (Braden)',
  Pain: 'Pain',
};

export interface AssessmentDto {
  id: string;
  type: AssessmentType;
  score: number;
  risk: RiskLevel;
  interpretation: string;
  responses: Record<string, unknown> | null;
  assessedAt: string;
  assessedByName: string | null;
  notes: string | null;
}

export interface MorseAssessmentRequest {
  historyOfFalling: boolean;
  secondaryDiagnosis: boolean;
  ambulatoryAid: AmbulatoryAid;
  intravenousAccess: boolean;
  gait: GaitType;
  overestimatesAbility: boolean;
  notes: string | null;
}

export interface BradenAssessmentRequest {
  sensoryPerception: number;
  moisture: number;
  activity: number;
  mobility: number;
  nutrition: number;
  frictionShear: number;
  notes: string | null;
}

export interface PainAssessmentRequest {
  score: number;
  scale: PainScaleKind;
  location: string | null;
  character: string | null;
  notes: string | null;
}

// ------------------------------------------------------------------ medication chart and MAR

export type MedicationOrderSource = 'Prescription' | 'Pharmacy' | 'Manual';
export type MedicationOrderStatus = 'Active' | 'Stopped' | 'Completed';
/** Signed by the doctor who wrote it, or a verbal or telephone order someone else wrote in the doctor's name. */
export type MedicationOrderMode = 'Written' | 'Verbal' | 'Telephone';
/**
 * Why a dose is not given now (the server's refusal code): a high-alert verbal order not yet countersigned, a stop waiting,
 * the medicine stopped, or a restricted antibiotic that antimicrobial stewardship holds (past its first 24 hours without
 * approval, or rejected).
 */
export type DoseHold =
  | 'medication.awaiting_countersignature'
  | 'medication.stop_pending'
  | 'medication.not_active'
  | 'ams.approval_required';
export type MarStatus = 'Due' | 'Given' | 'Held' | 'Refused' | 'Missed' | 'Cancelled';
export type MarOutcome = 'Given' | 'Held' | 'Refused' | 'Missed';

export const MAR_STATUS_LABEL: Record<MarStatus, string> = {
  Due: 'Due',
  Given: 'Given',
  Held: 'Held',
  Refused: 'Refused',
  Missed: 'Missed',
  Cancelled: 'Cancelled',
};

export const ORDER_SOURCE_LABEL: Record<MedicationOrderSource, string> = {
  Prescription: 'E-prescription',
  Pharmacy: 'Issued by pharmacy',
  Manual: 'Transcribed on ward',
};

export const ORDER_MODE_LABEL: Record<MedicationOrderMode, string> = {
  Written: 'Written by the doctor',
  Verbal: 'Verbal order',
  Telephone: 'Telephone order',
};

export const DOSE_HOLD_LABEL: Record<DoseHold, string> = {
  'medication.awaiting_countersignature': 'Held: awaiting countersignature',
  'medication.stop_pending': 'Held: stop pending',
  'medication.not_active': 'Not to be given: medicine stopped',
  'ams.approval_required': 'Held: antimicrobial stewardship approval needed',
};

/** Frequencies the server schedules (OD, BD, TDS, QID, HS, 1-0-1, Q6H…) plus as-needed ones that never auto-schedule. */
export const COMMON_FREQUENCIES: { value: string; label: string }[] = [
  { value: 'OD', label: 'OD — once a day' },
  { value: 'BD', label: 'BD — twice a day' },
  { value: 'TDS', label: 'TDS — three times a day' },
  { value: 'QID', label: 'QID — four times a day' },
  { value: 'HS', label: 'HS — at bedtime' },
  { value: '1-0-1', label: '1-0-1 — morning and night' },
  { value: '1-1-1', label: '1-1-1 — morning, noon, night' },
  { value: 'Q4H', label: 'Q4H — every 4 hours' },
  { value: 'Q6H', label: 'Q6H — every 6 hours' },
  { value: 'Q8H', label: 'Q8H — every 8 hours' },
  { value: 'STAT', label: 'STAT — one dose now' },
  { value: 'SOS', label: 'SOS — only when needed' },
  { value: 'As directed', label: 'As directed — within the limits you give' },
];

export const COMMON_ROUTES = [
  'Oral',
  'IV',
  'IM',
  'SC',
  'Sublingual',
  'Topical',
  'Inhalation',
  'Nebulisation',
  'Rectal',
  'Nasogastric',
];

/**
 * The stewardship request that covers a chart line of a restricted antibiotic: a ward order's own (the same request a
 * prescription line of it raises, in the stewardship queue as a ward order), a prescription line's, or, for a line the
 * pharmacy made, the patient's request for the same antibiotic. `group` is the WHO AWaRe group. `Withdrawn`: the order it
 * was raised for stopped (or its prescription was cancelled, or the stay ended) before the team decided.
 */
export interface WardAntimicrobialRequest {
  approvalId: string;
  antimicrobial: string;
  group: 'Access' | 'Watch' | 'Reserve';
  status: 'Pending' | 'Approved' | 'Rejected' | 'Withdrawn';
  /** The first doses go until then; after it, a pending request holds the pharmacy's issue and the charting. */
  approvalDueBy: string;
  approvalOverdue: boolean;
  reviewDue: boolean;
  justified: boolean;
  decisionNotes: string | null;
  /** Why no dose of the line is charted now, in the server's words; null while doses go ahead. */
  doseRefusal?: string | null;
}

export interface MedicationOrderDto {
  id: string;
  prescriptionId: string | null;
  drugItemId: string | null;
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dose: string;
  route: string | null;
  frequency: string;
  durationDays: number | null;
  startAt: string;
  endAt: string | null;
  instructions: string | null;
  isControlledDrug: boolean;
  /** A high-alert medicine (from the drug master): its doses are witnessed, as a controlled drug's are. */
  isHighAlert: boolean;
  isAsNeeded: boolean;
  source: MedicationOrderSource;
  status: MedicationOrderStatus;
  lastDispensedAt: string | null;
  stoppedAt: string | null;
  stopReason: string | null;
  /** Medication round times, "HH:mm:ss" (IST). */
  roundTimes: string[];
  mode: MedicationOrderMode;
  /** A verbal order of a high-alert or controlled medicine given before the doctor countersigns it (witnessed). */
  isEmergency: boolean;
  /** The doctor in whose name the order is given, who countersigns it when someone else wrote it. */
  orderedByPractitionerId: string | null;
  orderedByName: string | null;
  enteredByName: string | null;
  /** A verbal or telephone order the doctor has not yet countersigned. */
  awaitingCountersignature: boolean;
  countersignDueAt: string | null;
  countersignOverdue: boolean;
  countersignedAt: string | null;
  countersignedByName: string | null;
  /** A nurse asked to stop it: its doses are held until the doctor confirms or declines the stop. */
  stopPending: boolean;
  stopRequestedAt: string | null;
  stopRequestedByName: string | null;
  stopRequestReason: string | null;
  stopCountersignOverdue: boolean;
  /** No dose is given now (a high-alert verbal order not yet countersigned, or a stop waiting). */
  dosesHeld: boolean;
  /** The signed-in user is the doctor who countersigns what waits (the order, or a nurse's stop of it). */
  canCountersign: boolean;
  version: number;
  /** Set when the medicine is a restricted antibiotic with a request: waiting for (or given) the stewardship team's decision. */
  stewardship?: WardAntimicrobialRequest | null;
  /** Given only when required: the least hours between doses and the most doses in 24 hours (review MAR-1). */
  minIntervalHours?: number | null;
  maxDosesPer24Hours?: number | null;
  /** Those limits in words ("at least 6 hours apart, at most 4 doses in 24 hours"); null when the order has none. */
  limits?: string | null;
}

export interface AddMedicationOrderRequest {
  drugItemId: string | null;
  drugName: string;
  genericName: string | null;
  strength: string | null;
  dose: string;
  route: string | null;
  frequency: string;
  durationDays: number | null;
  startAt: string | null;
  instructions: string | null;
  isControlledDrug: boolean;
  orderedByPractitionerId: string | null;
  /** A high-alert medicine typed by name; one picked from the drug master takes the master's flag whatever this says. */
  isHighAlert?: boolean;
  /** Required when writing another doctor's order: how the doctor gave it. */
  mode?: MedicationOrderMode | null;
  /** The order was read back to the doctor, who confirmed it. Required with a verbal or telephone order. */
  readBack?: boolean;
  /** A verbal order of a high-alert or controlled medicine to be given before the doctor countersigns it. */
  emergency?: boolean;
  /**
   * The clinical reason for writing the order over a blocking safety alert (at least 10 characters), audited at Critical;
   * without it such an order is refused (`medication.safety_block`, with the alerts).
   */
  overrideReason?: string | null;
  /**
   * Given only when required (SOS, PRN): the least hours between doses (required) and the most doses in 24 hours; no
   * dose is charted as given beyond them. An order "as directed" gives at least one of the two, and is kept to them in the
   * same way. Sent for no other medicine.
   */
  minIntervalHours?: number | null;
  maxDosesPer24Hours?: number | null;
}

const WHEN_REQUIRED = new Set(['SOS', 'PRN', 'ASNEEDED', 'ASREQUIRED']);

/** A frequency of a medicine given only when required (SOS, PRN, as needed), as the server reads it: not "as directed". */
export function isWhenRequired(frequency: string): boolean {
  return WHEN_REQUIRED.has(frequency.replace(/[\s._-]/g, '').toUpperCase());
}

/**
 * A frequency of "as directed", as the server reads it: no schedule of its own, so a new order gives the least hours between
 * doses or the most doses in 24 hours, and the chart keeps to them (SRS revision 2.7).
 */
export function isAsDirected(frequency: string): boolean {
  return frequency.replace(/[\s._-]/g, '').toUpperCase() === 'ASDIRECTED';
}

/** A medicine of the drug master for the ward's order form (`GET /api/v1/nursing/drugs`). */
export interface WardDrugDto {
  id: string;
  code: string;
  name: string;
  genericName: string | null;
  strength: string | null;
  dosageForm: string | null;
  /** Schedule H1 or X, or NDPS: its doses are witnessed. */
  isControlled: boolean;
  isHighAlert: boolean;
}

/** A verbal or telephone order, or a nurse's stop, waiting for the doctor's countersignature, with its patient and bed. */
export interface AwaitingCountersignatureItem {
  order: MedicationOrderDto;
  admissionId: string;
  patientId: string;
  uhid: string;
  patientName: string;
  wardId: string | null;
  wardName: string | null;
  bedLabel: string | null;
  /** The user may not open the patient's chart: the order comes without its medicine (and a restricted patient's name). */
  withheld?: boolean;
}

export interface AwaitingCountersignatureFilters {
  wardId?: string | null;
  /** The signed-in doctor's own: those they countersign. */
  mine?: boolean;
  overdueOnly?: boolean;
}

export interface MarEntryDto {
  id: string;
  medicationOrderId: string | null;
  drugName: string;
  dose: string;
  route: string | null;
  scheduledAt: string;
  status: MarStatus;
  isOverdue: boolean;
  isAdHoc: boolean;
  administeredAt: string | null;
  recordedByName: string | null;
  reason: string | null;
  batchNumber: string | null;
  witnessName: string | null;
  notes: string | null;
  version: number;
  /** A dose given is witnessed: a controlled drug, a high-alert medicine, or a dose with no order behind it. */
  needsWitness: boolean;
  /** Why the dose is held, while it is; null when it may be given. */
  heldBecause: DoseHold | null;
}

export interface AddAdHocDoseRequest {
  medicationOrderId: string | null;
  drugName: string | null;
  dose: string;
  route: string | null;
  scheduledAt: string | null;
  givenNow: boolean;
  reason: string | null;
  batchNumber: string | null;
  /** A second nurse's confirmation at this screen (WitnessPanel), for a controlled drug given. */
  witnessConfirmationId: string | null;
  notes: string | null;
}

export interface RecordAdministrationRequest {
  outcome: MarOutcome;
  administeredAt: string | null;
  reason: string | null;
  batchNumber: string | null;
  /** A second nurse's confirmation at this screen (WitnessPanel), for a controlled drug given. */
  witnessConfirmationId: string | null;
  notes: string | null;
  version: number;
}

export interface WardMarItem {
  entryId: string;
  admissionId: string;
  patientId: string;
  uhid: string;
  patientName: string;
  bedLabel: string | null;
  drugName: string;
  dose: string;
  route: string | null;
  scheduledAt: string;
  isOverdue: boolean;
  minutesLate: number;
  version: number;
  /** The order is a controlled drug or a high-alert medicine: a dose given is witnessed by a second nurse. */
  needsWitness: boolean;
  /** Why the dose is held, while it is; null when it may be given. */
  heldBecause?: DoseHold | null;
  /** The dose's own notes: an extra dose's reason, what to confirm before giving it. */
  notes?: string | null;
  /** Its order's instructions ("after food", "confirm the dose with the doctor"). */
  instructions?: string | null;
  /**
   * The user may not open the patient's chart: the dose comes without its medicine, dose, route, notes and instructions
   * (and a restricted patient's name reads "Restricted patient"). It is seen and recorded on the patient's own MAR.
   */
  withheld?: boolean;
}

// ------------------------------------------------------------------ queries

export const nursingKeys = {
  all: ['nursing'] as const,
  admission: (admissionId: string) => ['nursing', 'admission', admissionId] as const,
  notes: (admissionId: string, dutyDate: string | null) =>
    ['nursing', 'admission', admissionId, 'notes', dutyDate ?? 'all'] as const,
  handovers: (admissionId: string) => ['nursing', 'admission', admissionId, 'handovers'] as const,
  intakeOutput: (admissionId: string, dutyDate: string) =>
    ['nursing', 'admission', admissionId, 'io', dutyDate] as const,
  assessments: (admissionId: string) => ['nursing', 'admission', admissionId, 'assessments'] as const,
  orders: (admissionId: string, activeOnly: boolean) =>
    ['nursing', 'admission', admissionId, 'orders', activeOnly] as const,
  mar: (admissionId: string, date: string) => ['nursing', 'admission', admissionId, 'mar', date] as const,
  ward: (wardId: string) => ['nursing', 'ward', wardId] as const,
  wardHandovers: (wardId: string, dutyDate: string, shift: NursingShift | null) =>
    ['nursing', 'ward', wardId, 'handovers', dutyDate, shift ?? 'all'] as const,
  wardMarDue: (wardId: string, withinMinutes: number) => ['nursing', 'ward', wardId, 'mar-due', withinMinutes] as const,
  awaiting: (filters: AwaitingCountersignatureFilters) => ['nursing', 'awaiting-countersignature', filters] as const,
  drugs: (search: string) => ['nursing', 'drugs', search] as const,
};

export const nursingQueries = {
  notes: (admissionId: string, dutyDate: string | null) =>
    queryOptions({
      queryKey: nursingKeys.notes(admissionId, dutyDate),
      queryFn: ({ signal }) =>
        api.get<NursingNoteDto[]>(`/api/v1/nursing/admissions/${admissionId}/notes`, { query: { dutyDate }, signal }),
    }),
  handovers: (admissionId: string) =>
    queryOptions({
      queryKey: nursingKeys.handovers(admissionId),
      queryFn: ({ signal }) =>
        api.get<HandoverDto[]>(`/api/v1/nursing/admissions/${admissionId}/handovers`, { signal }),
    }),
  intakeOutput: (admissionId: string, dutyDate: string) =>
    queryOptions({
      queryKey: nursingKeys.intakeOutput(admissionId, dutyDate),
      queryFn: ({ signal }) =>
        api.get<IntakeOutputChart>(`/api/v1/nursing/admissions/${admissionId}/intake-output`, {
          query: { dutyDate },
          signal,
        }),
    }),
  assessments: (admissionId: string) =>
    queryOptions({
      queryKey: nursingKeys.assessments(admissionId),
      queryFn: ({ signal }) =>
        api.get<AssessmentDto[]>(`/api/v1/nursing/admissions/${admissionId}/assessments`, { signal }),
    }),
  orders: (admissionId: string, activeOnly: boolean) =>
    queryOptions({
      queryKey: nursingKeys.orders(admissionId, activeOnly),
      queryFn: ({ signal }) =>
        api.get<MedicationOrderDto[]>(`/api/v1/nursing/admissions/${admissionId}/medication-orders`, {
          query: { activeOnly: activeOnly || undefined },
          signal,
        }),
    }),
  mar: (admissionId: string, date: string) =>
    queryOptions({
      queryKey: nursingKeys.mar(admissionId, date),
      queryFn: ({ signal }) =>
        api.get<MarEntryDto[]>(`/api/v1/nursing/admissions/${admissionId}/mar`, { query: { date }, signal }),
      refetchInterval: 60_000,
    }),
  wardHandovers: (wardId: string, dutyDate: string, shift: NursingShift | null) =>
    queryOptions({
      queryKey: nursingKeys.wardHandovers(wardId, dutyDate, shift),
      queryFn: ({ signal }) =>
        api.get<WardHandoverItem[]>(`/api/v1/nursing/wards/${wardId}/handovers`, {
          query: { dutyDate, shift },
          signal,
        }),
    }),
  wardMarDue: (wardId: string, withinMinutes = 60) =>
    queryOptions({
      queryKey: nursingKeys.wardMarDue(wardId, withinMinutes),
      queryFn: ({ signal }) =>
        api.get<WardMarItem[]>(`/api/v1/nursing/wards/${wardId}/mar/due`, { query: { withinMinutes }, signal }),
      refetchInterval: 60_000,
    }),
  /** What waits for a doctor's countersignature: for a ward, for the signed-in doctor, or only what is past its time. */
  awaiting: (filters: AwaitingCountersignatureFilters) =>
    queryOptions({
      queryKey: nursingKeys.awaiting(filters),
      queryFn: ({ signal }) =>
        api.get<AwaitingCountersignatureItem[]>('/api/v1/nursing/medication-orders/awaiting-countersignature', {
          query: {
            wardId: filters.wardId ?? undefined,
            mine: filters.mine || undefined,
            overdueOnly: filters.overdueOnly || undefined,
          },
          signal,
        }),
      refetchInterval: 60_000,
    }),
};

/** Drugs of the master for the ward's order form, by name, generic, brand or code. */
export function searchWardDrugs(search: string, signal?: AbortSignal): Promise<WardDrugDto[]> {
  return api.get<WardDrugDto[]>('/api/v1/nursing/drugs', { query: { search }, signal });
}

// ------------------------------------------------------------------ commands

export const nursingApi = {
  addNote: (admissionId: string, body: { category: NursingNoteCategory; note: string; noteFor: string | null }) =>
    api.post<NursingNoteDto>(`/api/v1/nursing/admissions/${admissionId}/notes`, body),
  addHandover: (admissionId: string, body: AddHandoverRequest) =>
    api.post<HandoverDto>(`/api/v1/nursing/admissions/${admissionId}/handovers`, body),
  acknowledgeHandover: (handoverId: string) =>
    api.post<HandoverDto>(`/api/v1/nursing/handovers/${handoverId}/acknowledge`),
  addIntakeOutput: (admissionId: string, body: AddIntakeOutputRequest) =>
    api.post<IntakeOutputDto>(`/api/v1/nursing/admissions/${admissionId}/intake-output`, body),
  voidIntakeOutput: (entryId: string, reason: string) =>
    api.post<void>(`/api/v1/nursing/intake-output/${entryId}/void`, { reason }),
  addMorse: (admissionId: string, body: MorseAssessmentRequest) =>
    api.post<AssessmentDto>(`/api/v1/nursing/admissions/${admissionId}/assessments/morse`, body),
  addBraden: (admissionId: string, body: BradenAssessmentRequest) =>
    api.post<AssessmentDto>(`/api/v1/nursing/admissions/${admissionId}/assessments/braden`, body),
  addPain: (admissionId: string, body: PainAssessmentRequest) =>
    api.post<AssessmentDto>(`/api/v1/nursing/admissions/${admissionId}/assessments/pain`, body),
  addOrder: (admissionId: string, body: AddMedicationOrderRequest) =>
    api.post<MedicationOrderDto>(`/api/v1/nursing/admissions/${admissionId}/medication-orders`, body),
  /** The prescribing safety check of the order as the form has it, before it is written. */
  checkOrder: (admissionId: string, body: AddMedicationOrderRequest) =>
    api.post<WardOrderSafety>(`/api/v1/nursing/admissions/${admissionId}/medication-orders/check`, body),
  /** A prescriber's stop is made at once; anyone else's waits for the doctor (`stopPending` on the answer). */
  stopOrder: (orderId: string, reason: string) =>
    api.post<MedicationOrderDto>(`/api/v1/nursing/medication-orders/${orderId}/stop`, { reason }),
  /** The doctor named countersigns a verbal or telephone order (`medication.countersign_not_prescriber`, 403, for anyone else). */
  countersign: (orderId: string, version: number) =>
    api.post<MedicationOrderDto>(`/api/v1/nursing/medication-orders/${orderId}/countersign`, { version }),
  confirmStop: (orderId: string, version: number) =>
    api.post<MedicationOrderDto>(`/api/v1/nursing/medication-orders/${orderId}/stop/countersign`, { version }),
  declineStop: (orderId: string, reason: string, version: number) =>
    api.post<MedicationOrderDto>(`/api/v1/nursing/medication-orders/${orderId}/stop/decline`, { reason, version }),
  extendSchedule: (orderId: string) =>
    api.post<{ medicationOrderId: string; dosesAdded: number }>(
      `/api/v1/nursing/medication-orders/${orderId}/schedule`,
    ),
  /**
   * An extra dose. One typed in with no order gets the prescribing safety check a ward order gets: what stops it (an allergy,
   * a major interaction) is refused with no way over it (422 `medication.order_required`, the findings in `data`), as nobody
   * ordered it; the doctor writes the order over the alert, and the dose is charted against that order.
   */
  addAdHocDose: (admissionId: string, body: AddAdHocDoseRequest) =>
    api.post<MarEntryDto>(`/api/v1/nursing/admissions/${admissionId}/mar`, body),
  recordDose: (entryId: string, body: RecordAdministrationRequest) =>
    api.post<MarEntryDto>(`/api/v1/nursing/mar/${entryId}/record`, body),
};
