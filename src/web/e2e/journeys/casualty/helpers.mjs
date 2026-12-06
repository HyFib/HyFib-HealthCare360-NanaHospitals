// Helpers of the casualty journey: names, what a scenario arranges through the API, and the screens every file uses.
// The step under test always goes through the screens; only what a scenario needs beforehand is arranged here.

import { randomBytes, randomInt } from 'node:crypto';
import { expect, uniquePhone } from '../../lib/fixtures.mjs';

const LETTERS = 'abcdefghijklmnopqrstuvwxyz';

/** Random letters, capitalised: a name no other patient has, so the duplicate check stays quiet. */
export function randomName(length) {
  let name = '';
  for (let i = 0; i < length; i++) name += LETTERS[randomInt(LETTERS.length)];
  return name[0].toUpperCase() + name.slice(1);
}

/** The emergency department's id (the seed's EMER). */
export const emergencyDepartmentId = (db) => db.value(`select id from org.departments where code = 'EMER'`);

/** Registers a patient through the API (arranging only). */
export async function registerPatientApi(frontOffice, { gender = 'Male', ageYears = 40, first, last, phone } = {}) {
  const firstName = first ?? randomName(7);
  const lastName = last ?? randomName(9);
  const mobile = phone === null ? null : (phone ?? uniquePhone());
  const created = await frontOffice.post('/api/v1/patients', {
    title: null,
    firstName,
    middleName: null,
    lastName,
    gender,
    dateOfBirth: null,
    ageYears,
    ageMonths: null,
    phone: mobile,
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
  return {
    id: created.id,
    uhid: created.uhid,
    first: firstName,
    last: lastName,
    fullName: `${firstName} ${lastName}`,
    phone: mobile,
  };
}

/** An emergency visit (the casualty check-in) of the patient, through the API: arranging only. */
export async function arriveInCasualty(frontOffice, db, patientId, complaint = 'Road traffic accident') {
  return frontOffice.post('/api/v1/visits', {
    patientId,
    type: 'Emergency',
    departmentId: emergencyDepartmentId(db),
    practitionerId: null,
    appointmentId: null,
    payerType: 'Self',
    payerId: null,
    referralSource: 'Self',
    referredBy: null,
    chiefComplaint: complaint,
    isMlc: false,
    mlcNumber: null,
    notes: null,
    priority: 'Emergency',
    issueToken: true,
    notifyPatient: false,
  });
}

/** A registered patient who has arrived in casualty, through the API. */
export async function patientInCasualty(api, db, options = {}) {
  const frontOffice = await api('frontoffice');
  const patient = await registerPatientApi(frontOffice, options);
  const visit = await arriveInCasualty(frontOffice, db, patient.id, options.complaint);
  return { ...patient, visit };
}

export const caseOf = (db, patientId) =>
  db.one(`select * from clinical.emergency_cases where patient_id = :'p' order by created_at desc limit 1`, {
    p: patientId,
  });

/** Opens the ER board and the dialog of the patient's case. */
export async function openCase(page, patientName, tab) {
  await page.goto('/emergency');
  const row = page.getByRole('row').filter({ hasText: patientName });
  await expect(row).toBeVisible();
  await row.click();
  const dialog = page.getByRole('dialog').filter({ hasText: patientName });
  await expect(dialog).toBeVisible();
  if (tab) await dialog.getByRole('tab', { name: tab }).click();
  return dialog;
}

/** The nurse's triage through the case dialog's Triage tab. */
export async function triageThroughScreen(dialog, { complaint, resources = 'Many', vitals = {}, level, reason }) {
  await dialog.getByRole('tab', { name: 'Triage' }).click();
  await dialog.getByLabel('Chief complaint').fill(complaint);
  await dialog.getByRole('radio', { name: resources, exact: true }).check();
  const labels = {
    pulse: 'Pulse /min',
    rr: 'Breathing /min',
    spo2: 'SpO2 %',
    temp: 'Temp °C',
    sbp: 'BP systolic',
    dbp: 'BP diastolic',
    gcs: 'GCS (3–15)',
    pain: 'Pain (0–10)',
  };
  for (const [key, value] of Object.entries(vitals))
    await dialog.getByLabel(labels[key], { exact: true }).fill(String(value));
  if (level) await dialog.getByLabel('Level').selectOption({ value: String(level) });
  if (reason) await dialog.getByLabel('Why this level').fill(reason);
  await dialog.getByRole('button', { name: 'Save triage' }).click();
}

/** An account the seed does not have (a second doctor, medical records), made as a hospital makes one. */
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

export const MRD_OFFICER = { userName: 'mrd', displayName: 'Medical Records Officer', roleName: 'MrdOfficer' };
export const SECOND_DOCTOR = { userName: 'doctor2', displayName: 'Dr. Second Doctor', roleName: 'Doctor' };

/** The nurse's triage through the API (arranging a second patient on the board only). */
export async function triageThroughApi(nurse, caseId, input) {
  const detail = await nurse.get(`/api/v1/emergency/cases/${caseId}`);
  return nurse.post(`/api/v1/emergency/cases/${caseId}/triage`, {
    chiefComplaint: 'Complaint',
    arrivalMode: 'WalkIn',
    needsLifeSavingIntervention: false,
    highRiskSituation: false,
    confusedLethargicOrDisoriented: false,
    severeDistress: false,
    expectedResources: 1,
    pulse: null,
    respiratoryRate: null,
    spO2: null,
    systolicBp: null,
    diastolicBp: null,
    temperatureCelsius: null,
    gcs: null,
    painScore: null,
    level: null,
    overrideReason: null,
    ...input,
    version: detail.version,
  });
}

/** "yyyy-mm-ddThh:mm" in the hospital's time (IST), as a datetime-local box takes it, for an instant. */
export function istLocalX(instant) {
  const shifted = new Date(new Date(instant).getTime() + 330 * 60_000);
  return shifted.toISOString().slice(0, 16);
}

/** The text of a printable document's HTML, as the paper would read. &amp; goes last: "&amp;quot;" reads "&quot;". */
export function textOf(html) {
  return html
    .replace(/<style[\s\S]*?<\/style>/g, ' ')
    .replace(/<[^>]+>/g, ' ')
    .replace(/&#39;|&apos;/g, "'")
    .replace(/&quot;/g, '"')
    .replace(/&amp;/g, '&')
    .replace(/[ \t]+/g, ' ')
    .replace(/\s*\n\s*/g, '\n')
    .trim();
}

/** A vacant bed of the ward (by its code), lowest display order first. */
export function vacantBed(db, wardCode, skip = 0) {
  return db.one(
    `select b.id, b.label, w.id as ward_id, w.name as ward_name from inpatient.beds b join inpatient.wards w on w.id = b.ward_id
     where w.code = :'wardCode' and b.status = 'Vacant' and b.is_active and not b.is_deleted order by b.display_order, b.label offset ${Number(skip)} limit 1`,
    { wardCode },
  );
}

/** The practitioner of the `doctor` account. */
export async function theDoctor(api, db) {
  const doctor = await api('doctor');
  const id = doctor.user.practitionerId;
  const name = db.value(`select display_name from org.practitioners where id = :'id'`, { id });
  return { api: doctor, id, name };
}
