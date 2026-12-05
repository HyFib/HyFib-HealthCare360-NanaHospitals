import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import type { VisitStatus, VisitType } from '@/modules/patients/api';

// The steps of an out-patient visit, in the order the hospital takes them (SRS 2.3.D, docs/modules/patients.md): the
// server enforces them where the facility makes them mandatory, refusing a step taken out of order with the steps still
// outstanding; this screen shows where the visit stands and offers the exceptions and the override to whoever may.

export type OutpatientStep = 'CheckIn' | 'Vitals' | 'Consultation' | 'Pharmacy' | 'ConsultationBill' | 'PharmacyBill';
export type OutpatientStepStatus = 'Pending' | 'Done' | 'Overridden' | 'NotApplicable';

/** A pending step let go: what was pending, the reason, who let it go and when. */
export interface VisitJourneyOverrideDto {
  holdCode: string;
  pending: string;
  reason: string;
  byUserId: string;
  byName: string | null;
  at: string;
}

export interface VisitJourneyStepDto {
  step: OutpatientStep;
  status: OutpatientStepStatus;
  /** What was done, or what is awaited. */
  summary: string;
  /** For a pending step, the code of the refusal it causes ("opd.vitals_pending"). */
  holdCode: string | null;
  byUserId: string | null;
  byName: string | null;
  at: string | null;
  override: VisitJourneyOverrideDto | null;
}

/** A step still outstanding, as a refusal lists it in `data.outstanding`. */
export interface VisitJourneyHoldDto {
  step: OutpatientStep;
  code: string;
  message: string;
}

/** GET /api/v1/visits/{id}/journey */
export interface VisitJourneyDto {
  visitId: string;
  visitNumber: string;
  patientId: string;
  type: VisitType;
  status: VisitStatus;
  /** An out-patient visit or a teleconsultation: the visits with these steps. */
  covered: boolean;
  /** The facility enforces the steps; otherwise they are only shown. */
  mandatory: boolean;
  /** The first step still pending; null when none is. */
  currentStep: OutpatientStep | null;
  steps: VisitJourneyStepDto[];
  /** What the visit's completion still needs. */
  outstanding: VisitJourneyHoldDto[];
}

export const OUTPATIENT_STEP_LABEL: Record<OutpatientStep, string> = {
  CheckIn: 'Check-in',
  Vitals: 'Vital signs',
  Consultation: 'Consultation',
  Pharmacy: 'Pharmacy',
  ConsultationBill: 'Consultation bill',
  PharmacyBill: 'Pharmacy bill',
};

export const OUTPATIENT_STEP_STATUS_LABEL: Record<OutpatientStepStatus, string> = {
  Pending: 'Pending',
  Done: 'Done',
  Overridden: 'Overridden',
  NotApplicable: 'Not needed',
};

/** The shortest reasons the server takes: why the vitals were not taken, and why a step is let go. */
export const VITALS_NOT_TAKEN_REASON_MIN = 5;
export const OVERRIDE_REASON_MIN = 10;

export const outpatientStepKeys = {
  visit: (visitId: string) => ['visits', 'journey', visitId] as const,
};

export const outpatientStepQueries = {
  forVisit: (visitId: string) =>
    queryOptions({
      queryKey: outpatientStepKeys.visit(visitId),
      queryFn: ({ signal }) => api.get<VisitJourneyDto>(`/api/v1/visits/${visitId}/journey`, { signal }),
      refetchInterval: 60_000,
    }),
};

export const outpatientStepApi = {
  /** A nurse or doctor records why the visit's vital signs were not taken (`clinical.vitals.record`). */
  vitalsNotTaken: (visitId: string, reason: string) =>
    api.post<unknown>(`/api/v1/emr/visits/${visitId}/vitals-not-taken`, { reason }),
  /** The doctor records that the consultation ended with no medicines prescribed (`clinical.prescriptions.sign`). */
  noMedicines: (visitId: string, note: string | null) =>
    api.post<unknown>(`/api/v1/emr/visits/${visitId}/no-medicines`, { note }),
  /** The hospital administrator lets a pending step go, with a reason (`visits.journey.override`). */
  override: (visitId: string, step: OutpatientStep, reason: string) =>
    api.post<VisitJourneyDto>(`/api/v1/visits/${visitId}/journey/overrides`, { step, reason }),
};
