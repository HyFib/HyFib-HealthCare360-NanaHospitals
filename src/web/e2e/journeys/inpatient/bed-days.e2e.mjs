import { evidence, expect, istAt, istDate, test } from '../../lib/fixtures.mjs';
import { bedDaysOwed, chargesOf, registerPatient, tariffPrice, theDoctor, vacantBed } from './helpers.mjs';

// The bed-day rule (docs/modules/inpatient.md, "Charges": MidnightCensus, the default): a day is charged when the
// patient is in a bed at midnight, and a stay that crosses no midnight is one day. IPB-03 (charges reach the IP bill),
// WB-05 (bed days by the tariff of the bed occupied).

async function admitAt(api, db, patient, doctor, bed) {
  const ward = await api('frontoffice');
  const created = await ward.post('/api/v1/inpatient/admissions', {
    patientId: patient.id,
    bedId: bed.id,
    type: 'Elective',
    source: 'Direct',
    sourceVisitId: null,
    departmentId: null,
    admittingPractitionerId: null,
    consultantPractitionerId: doctor.id,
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
  return created;
}

async function startDischarge(staff, admissionId) {
  const nurse = await staff('nurse');
  await nurse.goto(`/inpatient/admissions/${admissionId}`);
  await nurse.getByRole('button', { name: 'Start discharge' }).click();
  const dialog = nurse.getByRole('dialog', { name: /^Start discharge of/ });
  await dialog.getByLabel('Discharge notes for billing and nursing').fill('Discharge advised');
  await dialog.getByRole('button', { name: 'Start discharge' }).click();
  await expect(dialog).toBeHidden();
}

function dayLines(db, admissionId) {
  const charges = chargesOf(db, admissionId);
  return {
    bed: charges.filter((c) => /^BED-/.test(c.service_code)),
    nursing: charges.filter((c) => c.service_code === 'NURS-DAY'),
    ledger: db.rows(
      `select charge_date, kind from inpatient.bed_day_charges where admission_id = :'a' and cancelled_at is null order by kind, charge_date`,
      { a: admissionId },
    ),
  };
}

test('bed days (IPB-03, WB-05): admitted at 23:50 and discharged at 00:10, one midnight crossed, one bed day at the tariff', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const now = await clock.now();
  const late = istAt(now, now.getTime() >= istAt(now, 0, '23:50').getTime() ? 1 : 0, '23:50');
  const night = istDate(late);
  await clock.moveTo(late);
  const doctor = await theDoctor(api, db);
  const patient = await registerPatient(api);
  const bed = vacantBed(db, 'GWM');
  const admission = await admitAt(api, db, patient, doctor, bed);
  const stored = db.one(`select admitted_at from inpatient.admissions where id = :'a'`, { a: admission.id });
  expect(istDate(stored.admitted_at)).toBe(night);

  await clock.moveTo(istAt(late, 1, '00:10'));
  await startDischarge(staff, admission.id);
  const { bed: bedLines, nursing, ledger } = dayLines(db, admission.id);
  await evidence('bed-days-2350-0010.json', { night, bedLines, nursing, ledger });
  // The patient was in the bed at the midnight that ended `night`: that day is charged, once.
  expect(bedDaysOwed(stored.admitted_at, await clock.now())).toEqual([night]);
  expect(bedLines).toHaveLength(1);
  expect(istDate(bedLines[0].service_date)).toBe(night);
  expect(bedLines[0].service_code).toBe('BED-GEN');
  expect(Number(bedLines[0].net_amount)).toBe(tariffPrice(db, 'BED-GEN'));
  expect(nursing).toHaveLength(1);
  expect(Number(nursing[0].net_amount)).toBe(tariffPrice(db, 'NURS-DAY'));
});

test('bed days (IPB-03, WB-05): admitted at 00:20 and discharged at 00:40 the same day, no midnight crossed, one bed day', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const now = await clock.now();
  const start = istAt(now, now.getTime() >= istAt(now, 0, '00:20').getTime() ? 1 : 0, '00:20');
  await clock.moveTo(start);
  const doctor = await theDoctor(api, db);
  const patient = await registerPatient(api);
  const bed = vacantBed(db, 'GWM');
  const admission = await admitAt(api, db, patient, doctor, bed);
  const stored = db.one(`select admitted_at from inpatient.admissions where id = :'a'`, { a: admission.id });

  await clock.moveTo(istAt(start, 0, '00:40'));
  await startDischarge(staff, admission.id);
  const { bed: bedLines, nursing, ledger } = dayLines(db, admission.id);
  await evidence('bed-days-0020-0040.json', { bedLines, nursing, ledger });
  expect(bedLines).toHaveLength(1);
  expect(istDate(bedLines[0].service_date)).toBe(istDate(stored.admitted_at));
  expect(Number(bedLines[0].net_amount)).toBe(tariffPrice(db, 'BED-GEN'));
  expect(nursing).toHaveLength(1);
});
