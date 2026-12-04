import { evidence, expect, test } from '../../lib/fixtures.mjs';
import {
  MRD_OFFICER,
  SECOND_DOCTOR,
  ensureAccount,
  openCase,
  patientInCasualty,
  randomName,
  registerPatientApi,
  triageThroughApi,
} from './helpers.mjs';

/**
 * An unknown patient was registered in casualty, then turns out to be an existing registered patient. Medical records
 * asks for the two records to be merged and a second person approves. Everything the casualty recorded under the
 * unknown record must follow to the surviving record (platform-integrity-1).
 */

const psql = (db, sql, p) => db.one(sql, p);

/** The unknown casualty patient with an MLC entry, a signed wound certificate and a triage, all through the API. */
async function unknownWithMedicoLegalRecord(api, db) {
  const unknown = await patientInCasualty(api, db, {
    first: `Unk${randomName(5)}`,
    ageYears: 41,
    complaint: 'Assault, unidentified',
  });
  const erCase = db.one(`select id from clinical.emergency_cases where patient_id = :'p'`, { p: unknown.id });
  const nurse = await api('nurse');
  await triageThroughApi(nurse, erCase.id, {
    chiefComplaint: 'Assault, unidentified',
    expectedResources: 2,
    pulse: 104,
    respiratoryRate: 20,
    spO2: 97,
    systolicBp: 110,
    diastolicBp: 70,
    temperatureCelsius: 36.9,
    gcs: 14,
    painScore: 6,
  });
  const doctor = await api('doctor');
  await doctor.put(`/api/v1/emergency/cases/${erCase.id}/mlc`, {
    broughtBy: 'Police',
    broughtByName: 'HC 1182, Central Police',
    cause: 'Assault',
    incidentAt: null,
    incidentPlace: 'Bus stand',
    injuries: 'Laceration 3 cm over the scalp, simple',
    consciousOnArrival: null,
    smellOfAlcohol: null,
    policeStation: 'Central Police Station',
    doctorRegistrationNumber: 'KMC 45678',
    version: null,
    childVictim: null,
  });
  await doctor.put(`/api/v1/emergency/cases/${erCase.id}/mlc/wound-certificate`, {
    examinedAt: new Date(Date.now() - 20 * 60_000).toISOString(),
    identificationMarks: 'Mole on the left cheek',
    history: 'Alleged assault with a stick',
    injuries: [
      {
        number: 1,
        kind: 'Laceration',
        site: 'Scalp, right parietal',
        size: '3 cm',
        description: 'Clean edged laceration, bleeding controlled',
        weapon: 'Blunt',
        age: 'Fresh',
        nature: 'Simple',
        clause: null,
        reservedFor: null,
      },
    ],
    remarks: null,
    version: null,
  });
  const saved = await doctor.get(`/api/v1/emergency/cases/${erCase.id}`);
  await doctor.post(`/api/v1/emergency/cases/${erCase.id}/mlc/wound-certificate/sign`, {
    version: saved.woundCertificate.version,
  });
  return { ...unknown, caseId: erCase.id };
}

/** The registered patient the unknown one turns out to be. */
async function survivorRecord(api) {
  const frontOffice = await api('frontoffice');
  return registerPatientApi(frontOffice, {
    ageYears: 41,
    first: `Known${randomName(5)}`,
    last: `Surv${randomName(6)}`,
  });
}

/** Medical records asks through the patient screen; a second person approves through the approvals screen. */
async function mergeThroughScreens({ staff, db, unknown, survivor, waitForMerge = true }) {
  const mrd = await staff('mrd');
  await mrd.goto(`/patients/${unknown.id}`);
  await mrd.getByRole('button', { name: 'More actions' }).click();
  await mrd.getByRole('menuitem', { name: /^Merge duplicate/ }).click();
  const dialog = mrd.getByRole('alertdialog', { name: 'Merge duplicate record' });
  await dialog.getByRole('combobox', { name: /Surviving record/ }).pressSequentially(survivor.uhid, { delay: 30 });
  await mrd
    .getByRole('option', { name: new RegExp(survivor.uhid) })
    .first()
    .click();
  await dialog.getByLabel(/^Reason/).fill('Identified by relatives as the registered patient; same person.');
  await dialog.getByRole('checkbox', { name: new RegExp(`Merge ${unknown.uhid} into ${survivor.uhid}`) }).check();
  await dialog.getByRole('button', { name: `Ask to merge into ${survivor.uhid}` }).click();
  await expect(mrd.getByText('Merge sent for approval', { exact: true })).toBeVisible();

  const request = psql(
    db,
    `select id, kind, status from platform.approval_requests where subject_id = :'p' and kind = 'patients.merge' order by created_at desc limit 1`,
    { p: unknown.id },
  );
  await evidence('merge-request.json', request);
  expect(request.status).toBe('Pending');
  expect(
    db.value(`select merged_into_patient_id from patients.patients where id = :'p'`, { p: unknown.id }),
    'nothing moves before the second person approves',
  ).toBeNull();

  const admin = await staff('hospitaladmin');
  await admin.goto(`/approvals/${request.id}`);
  await admin.getByRole('button', { name: 'Approve' }).click();
  const confirm = admin.getByRole('alertdialog');
  const answered = admin.waitForResponse(
    (r) => /\/approvals\/[^/]+\/approve$/.test(r.url()) && r.request().method() === 'POST',
  );
  await confirm.getByRole('button', { name: 'Approve' }).click();
  const response = await answered;
  const outcome = { status: response.status(), body: (await response.text()).slice(0, 500) };
  await evidence('merge-approve-response.json', outcome);
  if (!waitForMerge) return outcome;
  await expect
    .poll(() => db.value(`select merged_into_patient_id from patients.patients where id = :'p'`, { p: unknown.id }), {
      timeout: 30_000,
    })
    .toBe(survivor.id);
  return outcome;
}

test('platform-integrity-1: after a merge the emergency case, MLC entry and wound certificate belong to the surviving record', async ({
  staff,
  api,
  db,
  instance,
}) => {
  test.setTimeout(5 * 60_000);
  await ensureAccount(api, MRD_OFFICER, instance.password);
  const survivor = await survivorRecord(api);
  const unknown = await unknownWithMedicoLegalRecord(api, db);
  const mlcNumber = db.value(`select number from clinical.mlc_records where patient_id = :'p'`, { p: unknown.id });
  expect(mlcNumber).toBeTruthy();

  await mergeThroughScreens({ staff, db, unknown, survivor });

  const rows = {
    cases: db.rows(`select id, patient_id from clinical.emergency_cases where id = :'c'`, { c: unknown.caseId }),
    mlc: db.rows(`select number, patient_id from clinical.mlc_records where number = :'n'`, { n: mlcNumber }),
    wound: db.rows(
      `select w.patient_id from clinical.wound_certificates w join clinical.mlc_records m on m.id = w.mlc_record_id where m.number = :'n'`,
      { n: mlcNumber },
    ),
  };
  await evidence('records-after-merge.json', { survivor: survivor.id, unknown: unknown.id, ...rows });
  expect(rows.cases[0].patient_id, 'the emergency case').toBe(survivor.id);
  expect(rows.mlc[0].patient_id, 'the MLC register entry').toBe(survivor.id);
  expect(rows.wound[0].patient_id, 'the wound certificate').toBe(survivor.id);

  // The survivor's own screens show them.
  const records = await staff('mrd');
  await records.goto('/emergency/mlc');
  const row = records.getByRole('row').filter({ hasText: mlcNumber });
  await expect(row).toBeVisible();
  await expect(row).toContainText(survivor.uhid);
  const doctor = await staff('doctor');
  const dialog = await openCase(doctor, survivor.uhid, 'Medico-legal');
  await expect(dialog).toContainText(mlcNumber);
});

test('platform-integrity-1: a death in the ER on the unknown record makes the surviving patient deceased after the merge', async ({
  staff,
  api,
  db,
  instance,
}) => {
  test.setTimeout(5 * 60_000);
  await ensureAccount(api, MRD_OFFICER, instance.password);
  await ensureAccount(api, SECOND_DOCTOR, instance.password);
  const survivor = await survivorRecord(api);
  const unknown = await unknownWithMedicoLegalRecord(api, db);
  const diedAt = new Date(Date.now() - 10 * 60_000);

  const doctor = await api('doctor');
  const detail = await doctor.get(`/api/v1/emergency/cases/${unknown.caseId}`);
  await doctor.post(`/api/v1/emergency/cases/${unknown.caseId}/seen`, { version: detail.version });
  const seen = await doctor.get(`/api/v1/emergency/cases/${unknown.caseId}`);
  await doctor.post(`/api/v1/emergency/cases/${unknown.caseId}/disposition`, {
    disposition: 'Died',
    notes: 'Declared dead after resuscitation failed.',
    referredTo: null,
    version: seen.version,
    againstAdvice: null,
    diedAt: diedAt.toISOString(),
    certificatePendingPostMortem: false,
    overrideReason: 'Cardiac arrest in casualty; the certificate follows.',
    policeIntimation: {
      policeStation: 'Central Police Station',
      intimatedAt: new Date(Date.now() - 5 * 60_000).toISOString(),
      informedBy: 'Casualty medical officer, SI K. Rao',
      reference: 'GD 77/2026',
    },
  });
  const request = db.one(
    `select id from platform.approval_requests where patient_id = :'p' and status = 'Pending' and kind <> 'patients.merge'`,
    { p: unknown.id },
  );
  const second = await api('doctor2');
  const pending = await second.get(`/api/v1/approvals/${request.id}`);
  await second.post(`/api/v1/approvals/${request.id}/approve`, { note: null, version: pending.version });
  await expect
    .poll(() => db.value(`select is_deceased from patients.patients where id = :'p'`, { p: unknown.id }))
    .toBe(true);

  await mergeThroughScreens({ staff, db, unknown, survivor });

  const after = db.one(`select is_deceased, deceased_at from patients.patients where id = :'p'`, { p: survivor.id });
  await evidence('survivor-after-merge.json', after);
  expect(after.is_deceased, 'the person died in casualty; the surviving record must say so').toBe(true);
  expect(new Date(after.deceased_at).getTime()).toBe(
    new Date(db.value(`select deceased_at from patients.patients where id = :'p'`, { p: unknown.id })).getTime(),
  );
  const front = await staff('frontoffice');
  await front.goto(`/patients/${survivor.id}`);
  await expect(front.locator('main')).toContainText(/deceased/i);
});

// The realistic clash: a regular dialysis patient booked for the morning shift collapses and is brought into casualty
// unknown; the emergency session is run and completed on the casualty record, while the booking on the registered record
// still stands. When the two records are merged, the surviving record would hold two sessions in one shift.
test('platform-integrity-2: merging a casualty record whose dialysis session is complete into a patient booked for the same shift ends cleanly', async ({
  staff,
  api,
  db,
  instance,
}) => {
  test.setTimeout(5 * 60_000);
  await ensureAccount(api, MRD_OFFICER, instance.password);
  const survivor = await survivorRecord(api);
  const unknown = await patientInCasualty(api, db, {
    first: `Unk${randomName(5)}`,
    ageYears: 41,
    complaint: 'Collapse at dialysis centre',
  });
  const nurse = await api('nurse');
  const hospitalAdmin = await api('hospitaladmin');
  const date = new Date(Date.now() + 5.5 * 3600_000).toISOString().slice(0, 10);
  const code = () => `E2E${randomName(6).toUpperCase()}`;
  const morningSession = async (patient) => {
    await nurse.put(`/api/v1/dialysis/patients/${patient.id}`, {
      dryWeightKg: 62,
      vascularAccess: 'AVF',
      accessSite: 'Left forearm',
      accessCreatedOn: null,
      scheduleDays: ['Monday', 'Wednesday', 'Friday'],
      shift: 'Morning',
      sessionMinutes: 240,
      reusePolicy: 'SingleUse',
      maxDialyzerUses: 1,
      nephrologistId: null,
      primaryDiagnosis: 'Chronic kidney disease, stage 5',
      anticoagulationNotes: null,
      isActive: true,
      version: null,
    });
    const machine = await hospitalAdmin.post('/api/v1/dialysis/machines', {
      code: code(),
      model: 'Test unit',
      manufacturer: null,
      serialNumber: null,
      station: null,
      seroDedication: 'AwaitingSerology',
      status: 'Available',
      isActive: true,
      version: null,
    });
    const session = await nurse.post('/api/v1/dialysis/sessions', {
      patientId: patient.id,
      scheduledDate: date,
      shift: 'Morning',
      machineId: machine.id,
      visitId: null,
      admissionId: null,
      rescreeningReason: null,
    });
    return { session, machineId: machine.id };
  };
  // The registered patient's booking, still Scheduled.
  await morningSession(survivor);
  // The emergency session on the casualty record, run to completion.
  const { session, machineId } = await morningSession(unknown);
  await nurse.post(`/api/v1/dialysis/sessions/${session.id}/pre-assessment`, {
    weightKg: 63,
    systolic: 130,
    diastolic: 80,
    pulse: 78,
    temperatureC: 36.8,
    targetUfMl: 2000,
  });
  await nurse.post(`/api/v1/dialysis/sessions/${session.id}/start`, {
    machineId,
    dialyzerId: null,
    newDialyzer: { serialNumber: `DZ${randomName(8)}`, brand: null, model: null, surfaceAreaM2: null },
    heparinLoadingUnits: null,
    heparinHourlyUnits: null,
    rescreeningReason: null,
  });
  await nurse.post(`/api/v1/dialysis/sessions/${session.id}/complete`, {
    weightKg: 61.5,
    systolic: 124,
    diastolic: 78,
    pulse: 80,
    ufAchievedMl: 1800,
    complications: [],
    complicationNotes: null,
  });
  const slot = `scheduled_date = :'d' and shift = 'Morning'`;
  const sessions = db.rows(
    `select id, patient_id, status from specialtycare.dialysis_sessions where patient_id in (:'a', :'b') and ${slot}`,
    { a: survivor.id, b: unknown.id, d: date },
  );
  await evidence('dialysis-sessions-before.json', sessions);
  expect(sessions.map((x) => x.status).sort()).toEqual(['Completed', 'Scheduled']);

  // Either the merge goes through and the surviving record keeps one session in that shift, the one that happened; or it
  // is refused, saying why, with nothing moved. A server error is neither.
  const outcome = await mergeThroughScreens({ staff, db, unknown, survivor, waitForMerge: false });
  expect(outcome.status, `approving answered ${outcome.body}`).toBeLessThan(500);
  if (outcome.status < 400) {
    await expect
      .poll(() => db.value(`select merged_into_patient_id from patients.patients where id = :'p'`, { p: unknown.id }), {
        timeout: 30_000,
      })
      .toBe(survivor.id);
    const after = db.rows(
      `select id, status from specialtycare.dialysis_sessions where patient_id = :'a' and ${slot}
       and status in ('Scheduled', 'InProgress', 'Completed')`,
      { a: survivor.id, d: date },
    );
    await evidence('dialysis-sessions-after.json', after);
    expect(after).toEqual([{ id: session.id, status: 'Completed' }]);
  } else {
    expect(outcome.body, 'the refusal says it is the dialysis sessions').toMatch(/dialysis/i);
    expect(
      db.value(`select merged_into_patient_id from patients.patients where id = :'p'`, { p: unknown.id }),
    ).toBeNull();
  }
});
