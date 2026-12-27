import { normalizePhone } from '@hc360/core';
import type { RecordHospitalVisitRequest, VisitorKind, VisitorPassDto } from './api';

// People who come to meet the management, and people who come for repair work: kept in the visitor register beside the
// passes of patients' visitors.

export const VISITOR_KINDS: { value: VisitorKind; label: string }[] = [
  { value: 'Patient', label: "Patients' visitors" },
  { value: 'Management', label: 'Management visitors' },
  { value: 'Repair', label: 'Repair work' },
];

/** What a pass is for, as the register and the printed pass name it. */
export function passKindLabel(pass: Pick<VisitorPassDto, 'kind' | 'isAttendant'>): string {
  switch (pass.kind) {
    case 'Management':
      return 'Management visitor';
    case 'Repair':
      return 'Repair work';
    default:
      return pass.isAttendant ? 'Attendant' : 'Visitor';
  }
}

/** A repair stays open until what was done is recorded, even after its pass ran out. */
export const canRecordRepair = (pass: Pick<VisitorPassDto, 'kind' | 'status'>) =>
  pass.kind === 'Repair' && (pass.status === 'Active' || pass.status === 'Expired');

export interface HospitalVisitForm {
  kind: RecordHospitalVisitRequest['kind'];
  visitorName: string;
  organisation: string;
  phone: string;
  personToMeet: string;
  purpose: string;
  location: string;
  idProofType: string;
  idProofNumber: string;
  validHours: number;
}

/** A meeting takes part of a day, and repair work a working day, until the desk says otherwise. */
export const usualHours = (kind: HospitalVisitForm['kind']) => (kind === 'Repair' ? 8 : 4);

export const emptyVisit: HospitalVisitForm = {
  kind: 'Management',
  visitorName: '',
  organisation: '',
  phone: '',
  personToMeet: '',
  purpose: '',
  location: '',
  idProofType: '',
  idProofNumber: '',
  validHours: 4,
};

export const phoneProblem = (phone: string) =>
  phone.trim() !== '' && normalizePhone(phone) === null ? 'Enter a valid phone number.' : undefined;

/** Whether the server would take the visit: whom and why for the management, what and where for a repair. */
export function visitIsComplete(form: HospitalVisitForm): boolean {
  const needed = [form.visitorName, form.purpose, form.kind === 'Repair' ? form.location : form.personToMeet];
  return needed.every((text) => text.trim() !== '') && phoneProblem(form.phone) === undefined;
}

const orNull = (text: string) => text.trim() || null;

export function toVisitRequest(form: HospitalVisitForm): RecordHospitalVisitRequest {
  return {
    kind: form.kind,
    visitorName: form.visitorName.trim(),
    organisation: orNull(form.organisation),
    phone: orNull(form.phone),
    personToMeet: orNull(form.personToMeet),
    purpose: orNull(form.purpose),
    location: orNull(form.location),
    idProofType: orNull(form.idProofType),
    idProofNumber: form.idProofType ? orNull(form.idProofNumber) : null,
    validHours: form.validHours,
  };
}
