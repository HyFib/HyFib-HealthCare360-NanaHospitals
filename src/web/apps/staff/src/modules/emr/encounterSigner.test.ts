import { describe, expect, it } from 'vitest';
import type { EncounterDetail } from './api';
import { emptyEncounterForm, encounterFormSchema } from './encounterForm';
import { encounterSummaryHtml } from './printTemplates';

const signed: EncounterDetail = {
  id: 'e1',
  patientId: 'pt1',
  visitId: null,
  admissionId: null,
  practitionerId: 'p1',
  practitionerName: 'Dr. Asha Rao',
  departmentId: null,
  departmentName: 'General Medicine',
  type: 'OutPatient',
  status: 'Amended',
  startedAt: '2026-09-26T05:00:00Z',
  chiefComplaint: 'Palpitations',
  historyOfPresentIllness: null,
  examination: null,
  assessment: 'Sinus tachycardia',
  plan: 'Review with the ECG',
  followUpDate: '2026-10-03',
  followUpAdvice: null,
  referralDepartmentId: null,
  referralPractitionerId: null,
  referralExternal: null,
  referralReason: null,
  templateId: null,
  signedAt: '2026-09-26T07:00:00Z',
  signedByPractitionerId: 'p2',
  signedByName: 'Dr. Vikram Shah',
  amendmentReason: 'ECG report added to the plan',
  amendedAt: '2026-10-20T07:00:00Z',
  amendedByName: 'Dr. Meera Nair',
  amendments: [],
  version: 4,
};

function print(encounter: EncounterDetail): string {
  return encounterSummaryHtml({
    letterhead: { name: 'Nana Hospitals', address: '12 MG Road, Pune' },
    patient: { fullName: 'Ravi Kumar', uhid: 'NH0001', age: '45Y', gender: 'Male' },
    encounter,
    diagnoses: [],
    vitals: null,
    orders: [],
    prescriptions: [],
    allergies: [],
  });
}

describe('the consultation summary names who signed and who amended the note', () => {
  it('puts the signing doctor, who may be covering for the author, on the signature line', () => {
    const html = print(signed);
    expect(html).toContain('<div class="line">Dr. Vikram Shah</div>');
    expect(html).not.toContain('<div class="line">Dr. Asha Rao</div>');
    expect(html).toContain('by Dr. Meera Nair');
  });

  it('falls back to the author when the server does not say who signed the note', () => {
    const html = print({ ...signed, status: 'Signed', signedByName: null, amendedAt: null, amendedByName: null });
    expect(html).toContain('<div class="line">Dr. Asha Rao</div>');
    expect(html).not.toContain('amended');
  });
});

describe('the follow-up date of a note being corrected', () => {
  const today = '2026-10-20';

  it('passes as it was saved, however long ago its day was', () => {
    const schema = encounterFormSchema(today, '2026-10-03');
    expect(schema.safeParse({ ...emptyEncounterForm, followUpDate: '2026-10-03' }).success).toBe(true);
  });

  it('is between today and two years ahead once it is moved', () => {
    const schema = encounterFormSchema(today, '2026-10-03');
    const moved = schema.safeParse({ ...emptyEncounterForm, followUpDate: '2026-10-10' });
    expect(moved.error?.issues[0]?.path).toEqual(['followUpDate']);
    expect(schema.safeParse({ ...emptyEncounterForm, followUpDate: '2026-10-27' }).success).toBe(true);
    expect(schema.safeParse({ ...emptyEncounterForm, followUpDate: null }).success).toBe(true);
  });
});
