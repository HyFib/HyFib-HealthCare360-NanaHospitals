import { evidence, expect, test } from '../../lib/fixtures.mjs';
import {
  addMedicine,
  checkSafety,
  expectSigned,
  openConsultation,
  openPrescription,
  recordAllergy,
  signedPrescription,
} from './helpers.mjs';

// ERX-02: allergies, duplicate therapy, drug-drug interactions and maximum doses are checked before signing; EHR-03:
// the allergy shows in the patient banner; ERX-06: Schedule H1 and X medicines need an explicit confirmation.

async function consultation(api) {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const made = await openConsultation({ frontoffice, doctor });
  return { ...made, doctor };
}

const sign = (page) => page.getByRole('button', { name: 'Sign prescription' });
const stop = (page) => page.getByRole('alert').filter({ hasText: /Stop:/ });

test('ERX-02: the first "Check safety" on a new prescription shows its result', async ({ api, staff }) => {
  const { encounter } = await consultation(api);
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Paracetamol',
    option: /Paracetamol 500 mg Tablet/,
    dose: '1 tab',
    frequency: 'TDS',
    days: 3,
  });
  await page.getByRole('button', { name: 'Check safety' }).click();
  // The doctor presses the button once and sees the result: it is not lost when the draft is saved for the check.
  await expect(page.getByText('Safety check passed')).toBeVisible({ timeout: 10_000 });
});

test('ERX-02, EHR-03: amoxicillin for a patient with a recorded penicillin allergy stops signing until the doctor gives a reason, and the override is audited', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const { patient, encounter, doctor } = await consultation(api);
  await recordAllergy(doctor, patient.id, 'Penicillin', 'Anaphylaxis');
  const started = await clock.now();
  const page = await staff('doctor');

  await test.step('the consultation shows the allergy in the patient banner (EHR-03)', async () => {
    await openPrescription(page, encounter.id);
    await expect(page.getByText('Allergies: Penicillin (anaphylaxis)')).toBeVisible();
  });

  await test.step('amoxicillin is written and checked: signing is stopped', async () => {
    await addMedicine(page, {
      search: 'Amoxicillin',
      option: /Amoxicillin 500 mg Capsule/,
      dose: '1 cap',
      frequency: 'TDS',
      days: 5,
    });
    await checkSafety(page);
    await expect(stop(page)).toBeVisible();
    await expect(stop(page)).toContainText(/penicillin/i);
    await expect(sign(page)).toBeDisabled();
  });

  await test.step('a reason too short to count does not unlock signing; a clinical reason does', async () => {
    const reason = page.getByRole('textbox', { name: /Clinical reason for overriding/ });
    await reason.fill('ok');
    await expect(sign(page)).toBeDisabled();
    await reason.fill('Tolerated amoxicillin in 2025 without reaction; benefit outweighs the risk');
    await expect(sign(page)).toBeEnabled();
    await sign(page).click();
    await expectSigned(db, patient.id);
  });

  await test.step('the database and the audit trail hold who overrode and why', async () => {
    const rx = db.one(
      `select id, status, safety_override_reason, prescription_number from clinical.prescriptions where patient_id = :'p'`,
      { p: patient.id },
    );
    await evidence('prescription.json', rx);
    expect(rx.status).toBe('Signed');
    expect(rx.safety_override_reason).toContain('Tolerated amoxicillin');
    const events = db
      .audit({ since: started, action: 'prescription.safety_override' })
      .filter((e) => e.patient_id === patient.id);
    await evidence('audit.json', events);
    expect(events).toHaveLength(1);
    expect(events[0].user_name).toBe('doctor');
    expect(events[0].summary).toContain('Tolerated amoxicillin');
  });

  await test.step('the pharmacy counter shows the allergy on the patient header too (EHR-03)', async () => {
    const entry = db.value(`select id from pharmacy.queue_entries where patient_id = :'p'`, { p: patient.id });
    expect(entry).toBeTruthy();
    const pharmacist = await staff('pharmacist');
    await pharmacist.goto(`/pharmacy/queue/${entry}`);
    await expect(pharmacist.getByText('Allergies: Penicillin (anaphylaxis)')).toBeVisible({ timeout: 30_000 });
  });
});

test('ERX-02: two paracetamol products are flagged as duplicate therapy and need the doctor to acknowledge before signing', async ({
  api,
  staff,
  db,
}) => {
  const { patient, encounter } = await consultation(api);
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Paracetamol',
    option: /Paracetamol 500 mg Tablet/,
    dose: '1 tab',
    frequency: 'BD',
    days: 3,
  });
  await addMedicine(page, {
    row: 2,
    search: 'Paracetamol',
    option: /Paracetamol 650 mg Tablet/,
    dose: '1 tab',
    frequency: 'BD',
    days: 3,
  });
  await expect(page.getByText(/The same medicine appears more than once/)).toBeVisible();
  await checkSafety(page);
  const warning = page.getByText(/warnings? to review/);
  await expect(warning).toBeVisible();
  await expect(page.getByText('Duplicate therapy').first()).toBeVisible();
  await expect(sign(page)).toBeDisabled();
  await page.getByRole('checkbox', { name: /I have reviewed these warnings/ }).check();
  await expect(sign(page)).toBeEnabled();
  await sign(page).click();
  await expectSigned(db, patient.id);
  const rx = db.one(`select status, safety_override_reason from clinical.prescriptions where patient_id = :'p'`, {
    p: patient.id,
  });
  expect(rx.status).toBe('Signed');
});

test('ERX-02: an interaction the drug master knows (aspirin with clopidogrel) is shown and has to be acknowledged', async ({
  api,
  staff,
  db,
}) => {
  const { patient, encounter } = await consultation(api);
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Aspirin',
    option: /Aspirin 75 mg Tablet/,
    dose: '1 tab',
    frequency: 'OD',
    days: 30,
  });
  await addMedicine(page, {
    row: 2,
    search: 'Clopidogrel',
    option: /Clopidogrel 75 mg Tablet/,
    dose: '1 tab',
    frequency: 'OD',
    days: 30,
  });
  await checkSafety(page);
  await expect(page.getByText('Drug interaction').first()).toBeVisible();
  await expect(sign(page)).toBeDisabled();
  await page.getByRole('checkbox', { name: /I have reviewed these warnings/ }).check();
  await sign(page).click();
  await expectSigned(db, patient.id);
  expect(db.value(`select status from clinical.prescriptions where patient_id = :'p'`, { p: patient.id })).toBe(
    'Signed',
  );
});

test('ERX-02: paracetamol 1500 mg every 6 hours (6 g a day) is above the maximum daily dose and stops signing', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const { patient, encounter } = await consultation(api);
  const started = await clock.now();
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Paracetamol',
    option: /Paracetamol 500 mg Tablet/,
    dose: '1500 mg',
    frequency: 'Custom',
    custom: '6 hourly',
    days: 3,
  });
  await checkSafety(page);
  await expect(stop(page)).toBeVisible();
  await expect(stop(page)).toContainText(/maximum/i);
  await expect(stop(page)).toContainText(/6000 mg\/day/);
  await expect(sign(page)).toBeDisabled();
  // A refused prescription is not signed, and nothing was audited as an override.
  expect(db.value(`select status from clinical.prescriptions where patient_id = :'p'`, { p: patient.id })).toBe(
    'Draft',
  );
  expect(
    db.audit({ since: started, action: 'prescription.safety_override' }).filter((e) => e.patient_id === patient.id),
  ).toHaveLength(0);
});

test('medication-safety-1: a dose written "1,500 mg" over the maximum is warned, blocked or not verified, never "checks passed"', async ({
  api,
  staff,
}) => {
  const { encounter } = await consultation(api);
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Paracetamol',
    option: /Paracetamol 500 mg Tablet/,
    dose: '1,500 mg',
    frequency: 'QID',
    days: 3,
  });
  await checkSafety(page);
  // 1,500 mg four times a day is 6 g: above 4 g. The screen must not say the check passed.
  await expect(page.getByText('Safety check passed')).toHaveCount(0);
  await expect(page.getByText(/Above the maximum daily dose|Dose could not be checked/).first()).toBeVisible();
});

// 100 mg/kg three times a day for a 20 kg child is 6 g a day: above any maximum, adult or paediatric. Read as a flat
// 100 mg it is 300 mg a day and would pass. So "checks passed" is wrong whichever way a correct check reads it: worked
// out from the weight (above the maximum) or not worked out (not verified).
test('medication-safety-1: a weight-based dose "100 mg/kg" for a child with a recorded weight is not read as a flat 100 mg and passed', async ({
  api,
  staff,
}) => {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const { encounter, patient } = await openConsultation({ frontoffice, doctor }, { ageYears: 6, gender: 'Male' });
  const nurse = await api('nurse');
  await nurse.post(`/api/v1/emr/patients/${patient.id}/vitals`, {
    encounterId: encounter.id,
    weightKg: 20,
    heightCm: 112,
  });
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Paracetamol',
    option: /Paracetamol 500 mg Tablet/,
    dose: '100 mg/kg',
    frequency: 'TDS',
    days: 3,
    quantity: 36,
  });
  await checkSafety(page);
  await expect(page.getByText('Safety check passed')).toHaveCount(0);
  await expect(page.getByText(/Above the maximum daily dose|Dose could not be checked/).first()).toBeVisible();
});

test('medication-safety-2: an SOS line limited only by a minimum interval still gets the maximum-daily-dose check', async ({
  api,
  staff,
}) => {
  const { encounter } = await consultation(api);
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  // 1000 mg at least 2 hours apart allows 12 doses, 12 g a day: above 4 g.
  await addMedicine(page, {
    search: 'Paracetamol',
    option: /Paracetamol 500 mg Tablet/,
    dose: '1000 mg',
    frequency: 'SOS',
    minInterval: 2,
    days: 3,
  });
  await checkSafety(page);
  await expect(stop(page)).toBeVisible();
  await expect(stop(page)).toContainText(/maximum/i);
});

test('ERX-06: a Schedule H1 medicine needs an explicit confirmation to sign, and signing enters it in the controlled-drug register under the doctor', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const { patient, encounter } = await consultation(api);
  const started = await clock.now();
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Alprazolam',
    option: /Alprazolam 0.25 mg Tablet/,
    dose: '1 tab',
    frequency: 'HS',
    days: 5,
  });
  await expect(page.getByText('Schedule H1').first()).toBeVisible();
  await checkSafety(page);
  await expect(page.getByText('Schedule H1/X medicines').first()).toBeVisible();
  await expect(sign(page)).toBeDisabled();
  await page.getByRole('checkbox', { name: /I confirm I am prescribing these Schedule H1\/X medicines/ }).check();
  await expect(sign(page)).toBeEnabled();
  await sign(page).click();
  await expectSigned(db, patient.id);

  const rx = db.one(`select id, status from clinical.prescriptions where patient_id = :'p'`, { p: patient.id });
  expect(rx.status).toBe('Signed');
  const entries = db.rows(`select * from clinical.controlled_drug_register where prescription_id = :'id'`, {
    id: rx.id,
  });
  await evidence('register.json', entries);
  expect(entries).toHaveLength(1);
  const events = db
    .audit({ since: started, action: 'prescription.controlled_confirmed' })
    .filter((e) => e.patient_id === patient.id);
  expect(events).toHaveLength(1);
  expect(events[0].user_name).toBe('doctor');
});

test('ERX-02, ERX-06: an interacting pair of Schedule H1 medicines (alprazolam with tramadol) is blocked until a reason is given, then both are confirmed', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const { patient, encounter } = await consultation(api);
  const started = await clock.now();
  const page = await staff('doctor');
  await openPrescription(page, encounter.id);
  await addMedicine(page, {
    search: 'Alprazolam',
    option: /Alprazolam 0.25 mg Tablet/,
    dose: '1 tab',
    frequency: 'HS',
    days: 5,
  });
  await addMedicine(page, {
    row: 2,
    search: 'Tramadol',
    option: /Tramadol 50 mg Capsule/,
    dose: '1 cap',
    frequency: 'BD',
    days: 5,
  });
  await checkSafety(page);
  await expect(stop(page)).toBeVisible();
  await expect(stop(page)).toContainText(/interaction/i);
  await page
    .getByRole('textbox', { name: /Clinical reason for overriding/ })
    .fill('Short course, monitored in clinic, benefit outweighs risk');
  await expect(sign(page)).toBeDisabled();
  await page.getByRole('checkbox', { name: /I confirm I am prescribing these Schedule H1\/X medicines/ }).check();
  await expect(sign(page)).toBeEnabled();
  await sign(page).click();
  await expectSigned(db, patient.id);
  const rx = db.one(`select id, status from clinical.prescriptions where patient_id = :'p'`, { p: patient.id });
  expect(rx.status).toBe('Signed');
  expect(
    db.value(`select count(*) from clinical.controlled_drug_register where prescription_id = :'id'`, { id: rx.id }),
  ).toBe(2);
  expect(
    db.audit({ since: started, action: 'prescription.safety_override' }).filter((e) => e.patient_id === patient.id),
  ).toHaveLength(1);
});

test('ERX-06: dispensing a Schedule H1 medicine needs the pharmacist to confirm, and the register entry names the patient and the prescriber', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const { patient, encounter, doctor } = await consultation(api);
  const rx = await signedPrescription(
    doctor,
    { patientId: patient.id, encounterId: encounter.id },
    {
      code: 'DRG-ALPZ025',
      dose: '1 tablet',
      frequency: 'HS',
      days: 5,
      confirmControlled: true,
    },
  );
  const started = await clock.now();
  const entry = db.value(`select id from pharmacy.queue_entries where patient_id = :'p'`, { p: patient.id });
  const page = await staff('pharmacist');
  await page.goto(`/pharmacy/queue/${entry}`);
  const dispense = page.getByRole('button', { name: /Dispense and bill/ });
  await expect(dispense).toBeVisible({ timeout: 30_000 });
  await expect(page.getByText('Controlled medicines').first()).toBeVisible();
  // Nothing is written to the register until the pharmacist has confirmed.
  await expect(dispense).toBeDisabled();
  await page
    .getByRole('checkbox', { name: /I have checked the prescription, the patient's identity and the quantity/ })
    .check();
  await expect(dispense).toBeEnabled();
  await dispense.click();
  await expect
    .poll(
      () =>
        db.value(`select count(*) from pharmacy.controlled_drug_register where patient_id = :'p'`, { p: patient.id }),
      { timeout: 30_000 },
    )
    .toBeGreaterThan(0);
  const rows = db.rows(`select * from pharmacy.controlled_drug_register where patient_id = :'p'`, { p: patient.id });
  await evidence('register.json', rows);
  expect(rows).toHaveLength(1);
  expect(rows[0].patient_uhid).toBe(patient.uhid);
  expect(rows[0].patient_name).toContain(patient.firstName);
  expect(rows[0].prescriber_name).toContain('Mehta');
  expect(rows[0].prescriber_registration_number).toBe('REG-DR001');
  expect(rows[0].prescription_number).toBe(rx.prescriptionNumber);
  expect(Number(rows[0].quantity_out)).toBeGreaterThan(0);
  const events = db.audit({ since: started }).filter((e) => e.patient_id === patient.id);
  await evidence(
    'audit.json',
    events.map((e) => ({ action: e.action, user: e.user_name })),
  );
  expect(events.some((e) => e.user_name === 'pharmacist')).toBe(true);
});
