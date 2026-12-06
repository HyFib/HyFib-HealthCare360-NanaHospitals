// Arranging for the safety journey, through the API the screens use (README.md, "Arranging and judging"). The step a
// scenario tests is never arranged here.

import { randomUUID } from 'node:crypto';
import { expect, uniquePhone } from '../../lib/fixtures.mjs';

const LETTERS = 'abcdefghijklmnopqrstuvwxyz';

/** A name no other patient has (the duplicate check stays quiet): letters only. */
export function uniqueName(prefix = 'Sa') {
  const bytes = randomUUID().replace(/-/g, '');
  let out = '';
  for (let i = 0; i < 8; i++) out += LETTERS[parseInt(bytes.slice(i * 2, i * 2 + 2), 16) % 26];
  return prefix + out;
}

/** Registers a patient as the front office does; returns {id, uhid, phone, firstName, lastName, fullName}. */
export async function registerPatient(frontoffice, overrides = {}) {
  const firstName = overrides.firstName ?? uniqueName('Sa');
  const lastName = overrides.lastName ?? uniqueName('Te');
  const phone = overrides.phone ?? uniquePhone();
  const created = await frontoffice.post('/api/v1/patients', {
    title: null,
    firstName,
    middleName: null,
    lastName,
    gender: overrides.gender ?? 'Female',
    dateOfBirth: null,
    ageYears: overrides.ageYears ?? 34,
    ageMonths: null,
    phone,
    isVip: false,
    confirmedNotDuplicate: false,
    ...overrides.extra,
  });
  return { id: created.id, uhid: created.uhid, phone, firstName, lastName, fullName: `${firstName} ${lastName}` };
}

/** The doctor account's practitioner and department. */
export async function doctorProfile(doctor, frontoffice) {
  const me = await doctor.get('/api/v1/auth/me');
  const practitioner = await frontoffice.get(`/api/v1/masters/practitioners/${me.practitionerId}`);
  return { practitionerId: me.practitionerId, departmentId: practitioner.departmentId, name: practitioner.displayName };
}

/**
 * A walk-in out-patient visit with the doctor. It says so (`origin: 'WalkIn'`): an out-patient visit comes from an
 * appointment or is registered as a walk-in (SRS OPW-01).
 */
export async function openVisit(frontoffice, patientId, profile, complaint = 'Fever for three days') {
  return frontoffice.post('/api/v1/visits', {
    patientId,
    type: 'OutPatient',
    departmentId: profile.departmentId,
    practitionerId: profile.practitionerId,
    appointmentId: null,
    origin: 'WalkIn',
    payerType: 'Self',
    payerId: null,
    referralSource: 'Self',
    referredBy: null,
    chiefComplaint: complaint,
    isMlc: false,
    mlcNumber: null,
    notes: null,
    priority: 'Normal',
  });
}

/**
 * A set of vital signs taken for the visit (SRS OPW-02): the doctor may not start an out-patient visit's consultation
 * before its vital signs are taken, or a reason is recorded for not taking them (OPW-03). The doctor's role may record
 * them as well as the nurse's.
 */
export async function recordVisitVitals(recorder, patientId, visitId) {
  return recorder.post(`/api/v1/emr/patients/${patientId}/vitals`, {
    visitId,
    pulse: 84,
    systolicBp: 122,
    diastolicBp: 78,
    spO2: 98,
  });
}

/** A registered patient with an open visit, its vital signs taken, and an encounter in progress with the doctor. */
export async function openConsultation({ frontoffice, doctor }, patientOverrides = {}) {
  const profile = await doctorProfile(doctor, frontoffice);
  const patient = await registerPatient(frontoffice, patientOverrides);
  const visit = await openVisit(frontoffice, patient.id, profile);
  await recordVisitVitals(doctor, patient.id, visit.id);
  const encounter = await doctor.post('/api/v1/emr/encounters', {
    patientId: patient.id,
    visitId: visit.id,
    admissionId: null,
    type: null,
    departmentId: null,
    practitionerId: null,
    templateId: null,
    chiefComplaint: null,
  });
  return { patient, visit, encounter, profile };
}

export async function recordAllergy(doctor, patientId, allergen = 'Penicillin', severity = 'Anaphylaxis') {
  return doctor.post(`/api/v1/emr/patients/${patientId}/allergies`, {
    allergen,
    type: 'Drug',
    reaction: 'Anaphylaxis with throat swelling',
    severity,
    onsetDate: null,
    notes: null,
  });
}

/** What the prescription screen shows for the doctor, opened on the encounter. */
export async function openPrescription(page, encounterId) {
  await page.goto(`/emr/encounters/${encounterId}`);
  await expect(page.getByRole('button', { name: 'Check safety' })).toBeVisible({ timeout: 60_000 });
}

/**
 * Types a medicine into row `row` (1-based), picks the drug master's option `optionName`, then sets the dose, frequency
 * and days as a doctor would. `frequency` is the option's visible label or value; `custom` is a custom frequency text.
 */
export async function addMedicine(
  page,
  { row = 1, search, option, dose, frequency, custom, days = 5, minInterval, mostPer24, quantity },
) {
  if (row > 1) {
    await page.getByRole('button', { name: 'Add medicine' }).click();
  }
  const picker = page.getByRole('combobox', { name: `Medicine ${row}`, exact: true });
  await picker.click();
  await picker.fill(search);
  await page.getByRole('option', { name: option }).first().click();
  const line = page
    .getByRole('listitem')
    .filter({ has: page.getByRole('combobox', { name: `Medicine ${row}`, exact: true }) });
  const name = await picker.inputValue();
  if (dose !== undefined) await page.getByRole('textbox', { name: `${name} dose` }).fill(dose);
  if (frequency) await page.getByRole('combobox', { name: `${name} frequency` }).selectOption(frequency);
  if (custom) await page.getByRole('textbox', { name: `${name} custom frequency` }).fill(custom);
  if (minInterval !== undefined)
    await page.getByRole('spinbutton', { name: `${name} least hours between doses` }).fill(String(minInterval));
  if (mostPer24 !== undefined)
    await page.getByRole('spinbutton', { name: `${name} most doses in 24 hours` }).fill(String(mostPer24));
  if (quantity !== undefined) await page.getByRole('spinbutton', { name: `${name} quantity` }).fill(String(quantity));
  const daysBox = page.getByRole('combobox', { name: `${name} days` });
  await daysBox.fill(String(days));
  return { name, line };
}

/**
 * Presses "Check safety" and waits for its result on the screen. The first press on a prescription that has no draft
 * yet saves the draft; the screen then reloads the editor and the result can be gone, so the button is pressed once more
 * when it still says "Check safety" (the first press is judged by its own test). Returns whether the first press showed.
 */
export async function checkSafety(page) {
  const result = page.getByRole('button', { name: 'Check again' });
  await page.getByRole('button', { name: 'Check safety' }).click();
  const shown = await result
    .waitFor({ timeout: 8_000 })
    .then(() => true)
    .catch(() => false);
  if (!shown) {
    await page.getByRole('button', { name: 'Check safety' }).click();
    await result.waitFor({ timeout: 30_000 });
  }
  return shown;
}

/** Waits until the patient's prescription is signed in the database (the screen's toast comes and goes). */
export async function expectSigned(db, patientId) {
  await expect
    .poll(() => db.value(`select status from clinical.prescriptions where patient_id = :'p'`, { p: patientId }), {
      timeout: 20_000,
    })
    .toBe('Signed');
}

/**
 * A signed prescription for the encounter, written and signed by the doctor through the API (arranging only), with the
 * drug master's medicine `search` matched by `code`. Returns the signed prescription.
 */
export async function signedPrescription(
  doctor,
  { patientId, encounterId },
  {
    code = 'DRG-PCM500',
    dose = '1 tablet',
    frequency = 'TDS',
    days = 3,
    quantity = null,
    confirmControlled = false,
  } = {},
) {
  const drugs = await doctor.get(`/api/v1/emr/drugs?search=${encodeURIComponent(code)}`);
  const found =
    drugs.find((d) => d.code === code) ??
    (await doctor.get(`/api/v1/emr/drugs?search=${code.replace('DRG-', '')}`)).find((d) => d.code === code);
  if (!found) throw new Error(`No drug ${code} in the drug master.`);
  const created = await doctor.post('/api/v1/clinical/prescriptions', {
    patientId,
    encounterId,
    visitId: null,
    admissionId: null,
    isInpatient: false,
    practitionerId: null,
    notes: null,
    advice: null,
    refillsAllowed: 0,
    items: [
      {
        drugItemId: found.id,
        drugName: found.name,
        genericName: found.genericName,
        strength: found.strength,
        dosageForm: found.dosageForm,
        route: 'Oral',
        dose,
        frequency,
        customFrequency: null,
        dosesPerDay: null,
        durationDays: days,
        quantity,
        instructions: 'After food',
        isControlledDrug: found.isControlled,
        controlledSchedule: found.controlledSchedule,
        minIntervalHours: null,
      },
    ],
  });
  await doctor.post(`/api/v1/clinical/prescriptions/${created.id}/check`);
  const signed = await doctor.post(`/api/v1/clinical/prescriptions/${created.id}/sign`, {
    overrideReason: null,
    acknowledgeWarnings: false,
    confirmControlledDrugs: confirmControlled,
    version: created.version,
  });
  return signed.prescription;
}

/**
 * A lab test ordered for a patient, paid at the counter, collected and received: the sample waits for its result.
 * Everything is done through the API as the roles that do it, with the hospital administrator for a restricted patient
 * (no one else may open that record; the doctor opens it through break-the-glass, as in an emergency). Returns the ids a
 * test needs. `code` is the service code of the test.
 */
export async function labTestReceived(
  { api, db },
  { restricted = false, restrictAfter = false, code = 'LAB-FBS', patientOverrides = {} } = {},
) {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const admin = await api('hospitaladmin');
  const profile = await doctorProfile(doctor, frontoffice);
  const patient = await registerPatient(frontoffice, {
    ...patientOverrides,
    extra: { isVip: restricted, ...patientOverrides.extra },
  });
  const visit = await openVisit(frontoffice, patient.id, profile);
  if (restricted)
    await doctor.post(`/api/v1/patients/${patient.id}/break-glass`, {
      reason: 'Arranging an urgent test for this patient',
    });
  await recordVisitVitals(doctor, patient.id, visit.id);
  const encounter = await doctor.post('/api/v1/emr/encounters', {
    patientId: patient.id,
    visitId: visit.id,
    admissionId: null,
    type: null,
    departmentId: null,
    practitionerId: null,
    templateId: null,
    chiefComplaint: null,
  });
  const services = await doctor.get(`/api/v1/masters/lookups/services?category=Laboratory&search=${code}`);
  const service = services.find((s) => s.code === code);
  await doctor.post('/api/v1/clinical/orders', {
    patientId: patient.id,
    encounterId: encounter.id,
    visitId: null,
    admissionId: null,
    priority: 'Routine',
    clinicalNotes: 'Routine check',
    items: [{ serviceItemId: service.id, notes: null }],
    orderSetId: null,
    confirmDuplicates: false,
  });
  const payer = restricted ? admin : await api('billing');
  const draft = await payer.post('/api/v1/billing/bills', { visitId: visit.id, patientId: null, chargeIds: null });
  const bill = await payer.post(`/api/v1/billing/bills/${draft.id}/finalize`, { version: draft.version });
  const current = await payer.fetch('GET', '/api/v1/billing/shifts/current');
  if (current.status() === 204)
    await payer.post('/api/v1/billing/shifts/open', { counter: 'OP counter 1', openingFloat: 0 });
  await payer.post('/api/v1/billing/receipts', {
    billId: bill.id,
    payments: [{ mode: 'Cash', amount: bill.dueAmount }],
    notes: null,
  });
  const order = db.one(`select id from diagnostics.lab_orders where patient_id = :'p'`, { p: patient.id });
  const collector = restricted ? admin : await api('lab');
  const labels = await collector.post(`/api/v1/lab/orders/${order.id}/collect`, {
    sampleIds: null,
    collectedAt: null,
    collectionSite: 'OP sample collection',
  });
  await collector.post('/api/v1/lab/samples/receive', { barcodes: labels.map((l) => l.barcode) });
  const sample = labels[0];
  if (restrictAfter) await makeRestricted(frontoffice, patient.id, admin);
  const result = db.one(`select id as result_id from diagnostics.lab_results where lab_order_id = :'o'`, {
    o: order.id,
  });
  return {
    patient,
    visit,
    encounter,
    orderId: order.id,
    sampleId: sample.sampleId,
    barcode: sample.barcode,
    resultId: result?.result_id,
    profile,
  };
}

/**
 * Makes an existing patient a restricted record, as the front office does when a patient asks for it: the registration
 * is edited with the restricted switch on (arranging; PUT /api/v1/patients/{id} is what the edit screen sends).
 */
export async function makeRestricted(frontoffice, patientId, approver) {
  const p = await frontoffice.get(`/api/v1/patients/${patientId}`);
  const saved = await frontoffice.put(`/api/v1/patients/${patientId}`, {
    title: p.title,
    firstName: p.firstName,
    middleName: p.middleName,
    lastName: p.lastName,
    gender: p.gender,
    dateOfBirth: p.dateOfBirth,
    ageYears: p.dateOfBirth ? null : Number.parseInt(p.age ?? '0', 10) || null,
    ageMonths: null,
    phone: p.phone,
    alternatePhone: p.alternatePhone,
    email: p.email,
    address: p.address,
    bloodGroup: p.bloodGroup === 'Unknown' ? null : p.bloodGroup,
    maritalStatus: p.maritalStatus === 'Unknown' ? null : p.maritalStatus,
    guardianName: p.guardianName,
    guardianRelation: p.guardianRelation,
    emergencyContactName: p.emergencyContactName,
    emergencyContactPhone: p.emergencyContactPhone,
    emergencyContactRelation: p.emergencyContactRelation,
    occupation: p.occupation,
    religion: p.religion,
    nationality: p.nationality,
    preferredLanguage: p.preferredLanguage,
    category: p.category,
    abhaNumber: null,
    abhaAddress: p.abhaAddress,
    aadhaarNumber: null,
    photoFileId: p.photoFileId,
    isVip: true,
    isDeceased: p.isDeceased,
    deceasedAt: p.deceasedAt,
    notes: p.notes,
    isActive: p.isActive,
    version: p.version,
    changeReason: 'The patient asked for the record to be restricted',
  });
  // Restricting a record waits for a second person (access is given by two people): the hospital administrator approves.
  if (saved?.asked?.id) {
    const request = await approver.get(`/api/v1/approvals/${saved.asked.id}`);
    await approver.post(`/api/v1/approvals/${saved.asked.id}/approve`, { note: null, version: request.version });
  }
}
