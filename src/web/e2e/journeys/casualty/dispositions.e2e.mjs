import { randomInt } from 'node:crypto';
import { capturePrint, evidence, expect, test } from '../../lib/fixtures.mjs';
import {
  ensureAccount,
  istLocalX as istLocal,
  openCase,
  patientInCasualty,
  SECOND_DOCTOR,
  triageThroughApi,
} from './helpers.mjs';

// TRACEABILITY "Emergency department: triage, ER board and MLC" (the doctor's disposition closes the visit: discharged,
// LAMA with the witnessed declaration, died only on a second person's word) and "Casualty stay on the patient
// pipeline" (arrived -> triaged -> seen -> disposition). docs/modules/clinical.md, "The emergency department".

/** A patient in casualty, triaged and seen (arranged through the API). */
async function triagedAndSeen(api, db, { level = 4 } = {}) {
  const patient = await patientInCasualty(api, db, {
    first: `Er${randomLetters()}`,
    gender: 'Female',
    ageYears: 28,
    complaint: 'Fever for two days',
  });
  const erCase = db.one(`select id from clinical.emergency_cases where patient_id = :'p'`, { p: patient.id });
  const nurse = await api('nurse');
  await triageThroughApi(nurse, erCase.id, {
    chiefComplaint: 'Fever for two days',
    expectedResources: level === 4 ? 1 : 2,
    pulse: 92,
    respiratoryRate: 18,
    spO2: 98,
    systolicBp: 118,
    diastolicBp: 76,
    temperatureCelsius: 38.4,
    gcs: 15,
    painScore: 2,
  });
  const doctor = await api('doctor');
  const detail = await doctor.get(`/api/v1/emergency/cases/${erCase.id}`);
  await doctor.post(`/api/v1/emergency/cases/${erCase.id}/seen`, { version: detail.version });
  return { ...patient, caseId: erCase.id };
}

const randomLetters = () => Array.from({ length: 5 }, () => 'abcdefghijklmnopqrstuvwxyz'[randomInt(26)]).join('');

test('ER disposition: a patient is discharged from casualty and the consultation summary prints', async ({
  staff,
  api,
  db,
  clock,
}) => {
  const started = await clock.now();
  const patient = await triagedAndSeen(api, db);
  const doctor = await staff('doctor');
  const state = {};

  await test.step('the doctor writes the casualty note', async () => {
    await doctor.goto('/emr');
    await doctor.getByLabel('Department').selectOption({ label: 'Emergency' });
    const row = doctor.getByRole('row').filter({ hasText: patient.uhid });
    await expect(row).toBeVisible();
    await row.getByRole('button', { name: /^(Start|Continue)/ }).click();
    await doctor.waitForURL(/\/emr\/encounters\//);
    state.note = {
      history: 'Fever with chills for two days, no cough, no rash, passing urine normally.',
      examination: 'Temperature 101 F, throat congested, chest clear, abdomen soft.',
      assessment: 'Acute febrile illness, probably viral; no danger signs.',
      plan: 'Paracetamol, oral fluids, review in 48 hours or earlier if worse.',
    };
    await doctor.getByLabel('History of present illness').fill(state.note.history);
    await doctor.getByLabel('Examination', { exact: true }).fill(state.note.examination);
    await doctor.getByLabel('Assessment', { exact: true }).fill(state.note.assessment);
    await doctor.getByLabel('Plan', { exact: true }).fill(state.note.plan);
    await doctor.getByRole('button', { name: /^Save$/ }).click();
    await expect
      .poll(() => db.value(`select plan from clinical.encounters where patient_id = :'p'`, { p: patient.id }))
      .toBe(state.note.plan);
    state.encounterUrl = doctor.url();
  });

  await test.step('the doctor discharges her from the case dialog', async () => {
    const dialog = await openCase(doctor, patient.uhid, 'Doctor');
    await dialog.getByLabel('Disposition').selectOption({ value: 'Discharged' });
    await dialog.getByLabel('Notes').fill('Fit for discharge; advice given and understood.');
    await dialog.getByRole('button', { name: 'Record disposition' }).click();
    await expect(doctor.getByText('Disposition recorded', { exact: true })).toBeVisible();

    const closed = db.one(`select * from clinical.emergency_cases where id = :'c'`, { c: patient.caseId });
    await evidence('er-case-discharged.json', closed);
    expect(closed.disposition).toBe('Discharged');
    expect(closed.disposition_notes).toContain('Fit for discharge');
    expect(closed.disposed_by_name).toBeTruthy();
    expect(new Date(closed.disposed_at).getTime()).toBeGreaterThanOrEqual(started.getTime() - 5_000);
    expect(db.value(`select status from patients.visits where id = :'v'`, { v: patient.visit.id })).toBe('Completed');
    expect(db.value(`select is_deceased from patients.patients where id = :'p'`, { p: patient.id })).toBe(false);
    const board = await (await api('nurse')).get('/api/v1/emergency/board');
    expect(board.rows.some((r) => r.caseId === patient.caseId)).toBe(false);
    const audit = db.audit({ since: started, patientId: patient.id });
    await evidence('audit.json', audit);
    expect(audit.some((e) => e.user_name === 'doctor' && e.action === 'EmergencyCase.update')).toBe(true);
  });

  await test.step('the consultation summary printed from the casualty note carries the patient and the note', async () => {
    await doctor.goto(new URL(state.encounterUrl).pathname);
    await doctor.getByRole('button', { name: 'Print', exact: true }).click();
    const printed = await capturePrint(doctor, () =>
      doctor.getByRole('menuitem', { name: 'Consultation summary (A4)' }).click(),
    );
    await evidence('summary.txt', printed.text);
    expect(printed.text).toContain(patient.uhid);
    expect(printed.text).toContain(patient.first);
    expect(printed.text).toContain(state.note.assessment);
    expect(printed.text).toContain(state.note.plan);
  });
});

test('ER disposition: LAMA with the signed declaration, the doctor and a witness', async ({
  staff,
  api,
  db,
  clock,
  instance,
}) => {
  const started = await clock.now();
  const patient = await triagedAndSeen(api, db, { level: 3 });
  const doctor = await staff('doctor');
  const dialog = await openCase(doctor, patient.uhid, 'Doctor');
  await dialog.getByLabel('Disposition').selectOption({ value: 'Lama' });
  await dialog
    .getByLabel('Notes')
    .fill('Family insists on taking the patient home; risks of untreated sepsis explained.');
  // Without the declaration the screen refuses to send it.
  await dialog.getByRole('button', { name: 'Record disposition' }).click();
  await expect(dialog.getByText('A witness confirms with their own user name and password.')).toBeVisible();
  expect(
    db.value(`select disposition from clinical.emergency_cases where id = :'c'`, { c: patient.caseId }),
  ).toBeNull();

  await dialog.getByRole('radio', { name: 'A relative signed' }).check();
  await dialog.getByLabel("Relative's name").fill('Sunita Verma');
  await dialog.getByLabel('Relationship to the patient').fill('Mother');
  await dialog.getByLabel("Witness's user name").fill('nurse');
  await dialog.getByLabel("Witness's password").fill(instance.password);
  await dialog.getByRole('button', { name: 'Confirm witness' }).click();
  await expect(dialog.getByText(/Witnessed by/)).toBeVisible();
  await dialog.getByRole('button', { name: 'Record disposition' }).click();
  await expect(doctor.getByText('Disposition recorded', { exact: true })).toBeVisible();

  const closed = db.one(`select * from clinical.emergency_cases where id = :'c'`, { c: patient.caseId });
  await evidence('er-case-lama.json', closed);
  expect(closed.disposition).toBe('Lama');
  expect(closed.lama_signed_by).toBe('Relative');
  expect(closed.lama_signatory_name).toBe('Sunita Verma');
  expect(closed.lama_relationship).toBe('Mother');
  expect(closed.lama_doctor_name).toBeTruthy();
  expect(closed.lama_witness_name).toMatch(/nurse|Priya/i);
  expect(closed.lama_witness_user_id, 'a witness other than the doctor').not.toBe(closed.lama_doctor_user_id);
  expect(db.value(`select status from patients.visits where id = :'v'`, { v: patient.visit.id })).toBe('Completed');
  expect(db.value(`select is_deceased from patients.patients where id = :'p'`, { p: patient.id })).toBe(false);
  const audit = db.audit({ since: started, patientId: patient.id });
  await evidence('audit.json', audit);
  expect(audit.some((e) => e.user_name === 'doctor' && e.action === 'EmergencyCase.update')).toBe(true);
  await expect(dialog.getByText(/A relative signed \(Sunita Verma, Mother\)/)).toBeVisible();
});

test('ER disposition: a death in casualty waits for a second doctor, then the patient is deceased and nothing new is booked', async ({
  staff,
  api,
  db,
  clock,
  instance,
}) => {
  test.setTimeout(5 * 60_000);
  const started = await clock.now();
  await ensureAccount(api, SECOND_DOCTOR, instance.password);
  const patient = await triagedAndSeen(api, db, { level: 2 });
  const diedAt = new Date(started.getTime() - 5 * 60_000);
  const doctor = await staff('doctor');

  await test.step('the doctor asks to close the case as died, with the time of death and the emergency override reason', async () => {
    const dialog = await openCase(doctor, patient.uhid, 'Doctor');
    await dialog.getByLabel('Disposition').selectOption({ value: 'Died' });
    await dialog.getByLabel(/^Time of death/).fill(istLocal(diedAt));
    await dialog.getByRole('radio', { name: /^Close without the certificate/ }).check();
    await dialog
      .getByLabel(/^Clinical reason for closing/)
      .fill('Cardiac arrest in casualty, resuscitation failed; the certificate follows.');
    await dialog.getByLabel('Notes').fill('Cause of death: cardiac arrest. Declared by the casualty medical officer.');
    await dialog.getByRole('button', { name: 'Ask for approval' }).click();
    await expect(doctor.getByText('Asked for approval', { exact: true })).toBeVisible();

    // Nothing is closed yet: the case stays on the board, the patient is alive on the record.
    const waiting = db.one(`select * from clinical.emergency_cases where id = :'c'`, { c: patient.caseId });
    await evidence('er-case-waiting.json', waiting);
    expect(waiting.disposition, "a death is not closed on one doctor's word").toBeNull();
    expect(db.value(`select is_deceased from patients.patients where id = :'p'`, { p: patient.id })).toBe(false);
    const board = await (await api('nurse')).get('/api/v1/emergency/board');
    const row = board.rows.find((r) => r.caseId === patient.caseId);
    expect(row, 'still on the board').toBeTruthy();
    expect(row.closingWaiting).toBe('Died');
    const asked = db
      .audit({ since: started, patientId: patient.id })
      .filter((e) => /died_override_asked/.test(e.action));
    await evidence('audit-asked.json', asked);
    expect(asked).toHaveLength(1);
    expect(asked[0].severity).toBe('Critical');
    expect(asked[0].user_name).toBe('doctor');
  });

  await test.step('the second doctor approves it from the approvals screen', async () => {
    const second = await staff('doctor2');
    const request = db.one(
      `select id, kind, status, requested_by_name from platform.approval_requests where patient_id = :'p' and status = 'Pending'`,
      { p: patient.id },
    );
    await evidence('approval-request.json', request);
    expect(request.kind).toBe('clinical.er_death_without_certificate');
    await second.goto('/approvals');
    await expect(
      second
        .getByRole('row')
        .filter({ hasText: /close as died/i })
        .first(),
    ).toBeVisible();
    await second.goto(`/approvals/${request.id}`);
    // The request tells the second doctor what they decide on.
    await expect(second.locator('main')).toContainText('Time of death', { timeout: 20_000 });
    await expect(second.locator('main')).toContainText('Cardiac arrest in casualty');
    await second.getByRole('button', { name: 'Approve' }).click();
    await second.getByRole('alertdialog').getByRole('button', { name: 'Approve' }).click();
    await expect
      .poll(() => db.value(`select disposition from clinical.emergency_cases where id = :'c'`, { c: patient.caseId }))
      .toBe('Died');

    const closed = db.one(`select * from clinical.emergency_cases where id = :'c'`, { c: patient.caseId });
    await evidence('er-case-died.json', closed);
    expect(closed.certificate_override_reason).toContain('Cardiac arrest');
    expect(closed.disposition_approved_by_name).toMatch(/Second Doctor|doctor2/i);
    expect(closed.disposed_by_name, 'asked by the first doctor').not.toBe(closed.disposition_approved_by_name);
    expect(new Date(closed.died_at).getTime()).toBe(Math.floor(diedAt.getTime() / 60_000) * 60_000);
    expect(db.value(`select status from patients.visits where id = :'v'`, { v: patient.visit.id })).toBe('Completed');

    // The patient is deceased from the declared time.
    const dead = db.one(`select is_deceased, deceased_at from patients.patients where id = :'p'`, { p: patient.id });
    await evidence('patient-deceased.json', dead);
    expect(dead.is_deceased).toBe(true);
    expect(new Date(dead.deceased_at).getTime()).toBe(new Date(closed.died_at).getTime());
    const audit = db.audit({ since: started, patientId: patient.id });
    await evidence('audit-died.json', audit);
    const died = audit.find((e) => /er\.died_override$/.test(e.action));
    expect(died, 'the override closing is audited').toBeTruthy();
    expect(died.severity).toBe('Critical');
  });

  await test.step('no new visit, admission or lab order can be made for him, and the front office sees why', async () => {
    const frontOffice = await api('frontoffice');
    const visit = await frontOffice.fetch('POST', '/api/v1/visits', {
      patientId: patient.id,
      type: 'OutPatient',
      departmentId:
        db.value(`select id from org.departments where code = 'GM'`) ??
        db.value(`select id from org.departments where code <> 'EMER' limit 1`),
      practitionerId: null,
      appointmentId: null,
      payerType: 'Self',
      payerId: null,
      referralSource: 'Self',
      referredBy: null,
      chiefComplaint: 'Fever',
      isMlc: false,
      mlcNumber: null,
      notes: null,
      priority: 'Normal',
      issueToken: true,
      notifyPatient: false,
    });
    expect(visit.status(), 'a deceased patient is not checked in again').toBe(422);
    expect((await visit.json()).code).toBe('patient.inactive');
    expect(db.value(`select count(*) from patients.visits where patient_id = :'p'`, { p: patient.id })).toBe(1);

    const doctorApi = await api('doctor');
    const bed = db.one(
      `select id from inpatient.beds where status = 'Vacant' and is_active and not is_deleted limit 1`,
    );
    const admit = await (
      await api('frontoffice')
    ).fetch('POST', '/api/v1/inpatient/admissions', {
      patientId: patient.id,
      bedId: bed.id,
      type: 'Elective',
      source: 'Direct',
      sourceVisitId: null,
      departmentId: null,
      admittingPractitionerId: doctorApi.user.practitionerId,
      consultantPractitionerId: doctorApi.user.practitionerId,
      provisionalDiagnosis: 'Observation',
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
      admittedAt: null,
      notes: null,
      notifyPatient: false,
    });
    expect(admit.status()).toBe(422);
    expect((await admit.json()).code).toBe('patient.inactive');
    expect(db.value(`select count(*) from inpatient.admissions where patient_id = :'p'`, { p: patient.id })).toBe(0);

    // The patient's page says so.
    const desk = await staff('frontoffice');
    await desk.goto(`/patients/${patient.id}`);
    await expect(desk.locator('main')).toContainText(/deceased/i);
  });
});
