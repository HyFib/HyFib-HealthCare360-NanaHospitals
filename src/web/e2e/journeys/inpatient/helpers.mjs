// Arranging and judging helpers of the inpatient journey (what a test needs beforehand goes through the API, as
// lib/setup.mjs does; the step under test goes through the screens).

import { randomBytes, randomInt } from 'node:crypto';
import { uniquePhone } from '../../lib/fixtures.mjs';

/** A newly registered patient (the front office's API), with a name and number no other test uses. */
const letters = (n) => Array.from({ length: n }, () => 'abcdefghijklmnopqrstuvwxyz'[randomInt(26)]).join('');
const capital = (word) => word[0].toUpperCase() + word.slice(1);

export async function registerPatient(api, { gender = 'Male', ageYears = 52 } = {}) {
  const frontOffice = await api('frontoffice');
  const phone = uniquePhone();
  const first = capital(letters(6));
  const last = capital(letters(9));
  const created = await frontOffice.post('/api/v1/patients', {
    title: gender === 'Male' ? 'Mr.' : 'Ms.',
    firstName: first,
    middleName: null,
    lastName: last,
    gender,
    dateOfBirth: null,
    ageYears,
    ageMonths: null,
    phone,
    alternatePhone: null,
    email: null,
    address: null,
    bloodGroup: null,
    maritalStatus: null,
    guardianName: null,
    guardianRelation: null,
    emergencyContactName: null,
    emergencyContactPhone: null,
    emergencyContactRelation: null,
    occupation: null,
    religion: null,
    nationality: null,
    preferredLanguage: null,
    category: null,
    abhaNumber: null,
    abhaAddress: null,
    aadhaarNumber: null,
    photoFileId: null,
    isVip: false,
    notes: null,
    confirmedNotDuplicate: false,
    privacyNoticeGiven: true,
  });
  return { ...created, phone, fullName: `${first} ${last}`, frontOffice };
}

/** The doctor account's practitioner (the consultant in charge) and its name. */
export async function theDoctor(api, db) {
  const doctor = await api('doctor');
  const id = doctor.user.practitionerId;
  const name = db.value(`select display_name from org.practitioners where id = :'id'`, { id });
  return { api: doctor, id, name };
}

/** A vacant bed of the ward (by its code) that no other test has used: lowest display order first. */
export function vacantBed(db, wardCode, skip = 0) {
  return db.one(
    `select b.id, b.label, w.id as ward_id, w.name as ward_name from inpatient.beds b join inpatient.wards w on w.id = b.ward_id
     where w.code = :'wardCode' and b.status = 'Vacant' and b.is_active and not b.is_deleted order by b.display_order, b.label offset ${Number(skip)} limit 1`,
    { wardCode },
  );
}

/** An open cash shift for the billing counter (the counter's cash drawer is arranged, not under test here). */
export async function ensureShift(billing) {
  const current = await billing.fetch('GET', '/api/v1/billing/shifts/current');
  if (current.status() === 204) {
    await billing.post('/api/v1/billing/shifts/open', { counter: 'IP counter', openingFloat: 1000 });
  }
}

export const inr = (n) => Number(n).toLocaleString('en-IN', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
export const money = (n) => Math.round(Number(n) * 100) / 100;

/** What the tariff (the catalogue's price list) says one unit of the service costs. */
export function tariffPrice(db, code) {
  return Number(db.value(`select base_price from org.service_items where code = :'code'`, { code }));
}

/** The charges posted for the admission, oldest first. */
export function chargesOf(db, admissionId) {
  return db.rows(
    `select id, service_code, description, quantity, unit_price, gross_amount, net_amount, tax_amount, status, service_date,
            source_module, source_reference, bill_id, practitioner_id
     from billing.charges where admission_id = :'a' and not is_deleted order by created_at, id`,
    { a: admissionId },
  );
}

/** The service item (by code) as the doctor's order screens know it. */
export async function serviceId(api, code) {
  const found = (await api.get(`/api/v1/masters/lookups/services?search=${code}`)).find((s) => s.code === code);
  if (!found) throw new Error(`No service ${code} in the catalogue.`);
  return found.id;
}

/** A drug of the prescribing catalogue, by code. */
export async function drugByCode(api, search, code) {
  const found = (await api.get(`/api/v1/emr/drugs?search=${encodeURIComponent(search)}`)).find((d) => d.code === code);
  if (!found) throw new Error(`No drug ${code}.`);
  return found;
}

/**
 * The doctor signs an in-patient prescription for the stay (arranged through the API). `lines` are
 * {drug, dose, frequency, days, quantity?, route?}. Returns the signed prescription.
 */
export async function signInpatientPrescription(doctor, { patientId, admissionId }, lines) {
  const prescription = await doctor.post('/api/v1/clinical/prescriptions', {
    patientId,
    encounterId: null,
    visitId: null,
    admissionId,
    isInpatient: true,
    practitionerId: null,
    notes: null,
    advice: null,
    refillsAllowed: 0,
    items: lines.map((l) => ({
      drugItemId: l.drug.id,
      drugName: l.drug.name,
      genericName: l.drug.genericName ?? null,
      strength: l.drug.strength ?? null,
      dosageForm: l.drug.dosageForm ?? null,
      route: l.route ?? 'Oral',
      dose: l.dose,
      frequency: l.frequency,
      customFrequency: null,
      dosesPerDay: null,
      durationDays: l.days,
      quantity: l.quantity ?? null,
      instructions: null,
      isControlledDrug: false,
      controlledSchedule: null,
    })),
  });
  const check = await doctor.post(`/api/v1/clinical/prescriptions/${prescription.id}/check`);
  const signed = await doctor.post(`/api/v1/clinical/prescriptions/${prescription.id}/sign`, {
    overrideReason: check.isBlocked ? 'Benefit outweighs the risk; discussed with the patient' : null,
    acknowledgeWarnings: true,
    confirmControlledDrugs: false,
    version: prescription.version,
  });
  return signed.prescription ?? signed;
}

/**
 * The bed days a stay owes under the hospital's default rule, midnight census (docs/modules/inpatient.md, "a day is
 * charged when the patient is in a bed at midnight; a stay that crosses no midnight is one day"): the IST dates whose
 * following midnight falls after `admittedAt` and not after `until`; the admission's own date when there is none.
 */
export function bedDaysOwed(admittedAt, until) {
  const OFFSET = 330 * 60_000;
  const dayOf = (instant) => new Date(new Date(instant).getTime() + OFFSET).toISOString().slice(0, 10);
  const days = [];
  const first = new Date(`${dayOf(admittedAt)}T00:00:00Z`);
  for (let d = first; ; d = new Date(d.getTime() + 86_400_000)) {
    const midnight = d.getTime() + 86_400_000 - OFFSET; // the instant the day ends, in IST
    if (midnight > new Date(until).getTime()) break;
    days.push(d.toISOString().slice(0, 10));
  }
  return days.length ? days : [dayOf(admittedAt)];
}

/**
 * An account the demonstration seed does not have (such as the insurance desk, or a second nurse), made as a hospital
 * makes one: the system administrator asks, the hospital administrator approves, and the new member of staff signs in
 * with the temporary password and sets the instance's password (lib/setup.mjs does the same for its specialists).
 */
export async function ensureAccount(api, { userName, displayName, roleName }, password) {
  const admin = await api('admin');
  const users = await admin.get('/api/v1/admin/users?pageSize=200');
  if ((users.items ?? users).some((u) => u.userName === userName)) return;
  const roles = await admin.get('/api/v1/admin/roles');
  const role = roles.find((r) => r.name === roleName);
  if (!role) throw new Error(`No role ${roleName} on this server.`);
  const facilityId = admin.user.facilityId ?? admin.user.defaultFacilityId;
  const temporary = `E2e-first-${randomBytes(6).toString('hex')}`;
  const created = await admin.post('/api/v1/admin/users', {
    userName,
    displayName,
    email: null,
    phone: null,
    roleIds: [role.id],
    facilityIds: [facilityId],
    defaultFacilityId: facilityId,
    practitionerId: null,
    temporaryPassword: temporary,
  });
  const checker = await api('hospitaladmin');
  for (const approvalId of [created.approvalId, created.practitionerLinkApprovalId].filter(Boolean)) {
    const request = await checker.get(`/api/v1/approvals/${approvalId}`);
    await checker.post(`/api/v1/approvals/${approvalId}/approve`, { note: null, version: request.version });
  }
  const first = await api(userName, temporary);
  await first.post('/api/v1/auth/change-password', { currentPassword: temporary, newPassword: password });
}

export const INSURANCE_DESK = { userName: 'insurance', displayName: 'Insurance Desk', roleName: 'InsuranceDesk' };
export const SECOND_NURSE = { userName: 'nurse2', displayName: 'Second Nurse', roleName: 'Nurse' };

/** A direct admission of the patient to the bed (arranged through the API), self-paying, under the consultant. */
export async function admitDirect(
  api,
  { patientId, bedId, consultantId, admittedAt = null, diagnosis = 'Observation' },
) {
  const frontOffice = await api('frontoffice');
  return frontOffice.post('/api/v1/inpatient/admissions', {
    patientId,
    bedId,
    type: 'Elective',
    source: 'Direct',
    sourceVisitId: null,
    departmentId: null,
    admittingPractitionerId: consultantId,
    consultantPractitionerId: consultantId,
    provisionalDiagnosis: diagnosis,
    referredBy: null,
    payerType: 'Self',
    payerId: null,
    policyNumber: null,
    isMlc: false,
    mlcNumber: null,
    expectedDischargeDate: null,
    attendantName: null,
    attendantRelation: null,
    attendantPhone: null,
    admittedAt,
    notes: null,
    notifyPatient: false,
  });
}
