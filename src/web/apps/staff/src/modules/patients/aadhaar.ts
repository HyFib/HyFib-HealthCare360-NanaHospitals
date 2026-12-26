import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { patientKeys } from './api';

export { AADHAAR_CONSENT_NEEDED, AADHAAR_INVALID } from './validation';

/**
 * Aadhaar numbers at the desks (server `AadhaarCustody`): HC360 keeps the number a person gives encrypted, staff see its last
 * four digits, and those with `aadhaar.open` open it in full with a reason that is recorded.
 */

/** Adding a number to a patient who has none on record (registration, OP check-in, admission, the lab counter). */
export const AADHAAR_RECORD = 'patients.aadhaar.record';

/** Opening a number in full: a patient's, an attendant's, or a person's at a medical camp. */
export const AADHAAR_OPEN = 'aadhaar.open';

/**
 * What the desk ticks with every number. The hospital's own consent wording replaces it here, for every screen, once its legal
 * adviser has approved it.
 */
export const AADHAAR_CONSENT_LABEL =
  'They were told why the hospital asks for the number and that they need not give it, and agreed.';

/** The number as it shows: XXXX XXXX 1234. */
export const maskedAadhaar = (last4: string): string => `XXXX XXXX ${last4}`;

/** `last4` null: none on record. `inFull` false with a `last4`: linked before HC360 kept the number, so only those digits. */
export interface PatientAadhaar {
  last4: string | null;
  inFull: boolean;
}

export const patientAadhaarQuery = (patientId: string) =>
  queryOptions({
    // Under the patients' key, so whatever refreshes the patient refreshes it too.
    queryKey: [...patientKeys.all, 'aadhaar', patientId] as const,
    queryFn: ({ signal }) => api.get<PatientAadhaar>(`/api/v1/patients/${patientId}/aadhaar`, { signal }),
  });

export const aadhaarApi = {
  /**
   * Adds the number to a record that has none, or completes one of which only the last four digits were kept. 409
   * `patient.aadhaar_in_use` names the patient who has it; 422 `patient.aadhaar_other` when the record has another number.
   */
  record: (patientId: string, aadhaarNumber: string, consent: boolean) =>
    api.post<PatientAadhaar>(`/api/v1/patients/${patientId}/aadhaar`, { aadhaarNumber, consent }),
  /** The number in full, in groups of four; `path` is the record's (`openPath`). The reason goes into the audit trail. */
  open: (path: string, reason: string) => api.post<{ number: string }>(path, { reason }),
};

/** Where each record's number is opened. */
export const openPath = {
  patient: (id: string) => `/api/v1/patients/${id}/aadhaar/open`,
  admissionAttendant: (id: string) => `/api/v1/inpatient/admissions/${id}/attendant-aadhaar/open`,
  visitorPass: (id: string) => `/api/v1/front-office/visitor-passes/${id}/aadhaar/open`,
  campVisitor: (id: string) => `/api/v1/camp-records/visitors/${id}/aadhaar/open`,
};
