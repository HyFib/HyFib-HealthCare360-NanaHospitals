import { evidence, expect, istAt, istDate, test } from '../../lib/fixtures.mjs';
import {
  SECOND_NURSE,
  admitDirect,
  drugByCode,
  ensureAccount,
  registerPatient,
  theDoctor,
  vacantBed,
} from './helpers.mjs';

// PH-03 (a medication administration record, MAR, fed from the doctor's orders and the IP pharmacy) and the medication
// safety rules of docs/modules/inpatient.md ("Nursing"): the MAR is the nurse's record of what was given, to whom,
// when, by whom; a dose is not charted as given where the patient's chart or the order's own limits forbid it.
//
// Every dose here is charted by the nurse at the ward screen, with the second nurse's witness typed into the dialog as
// at a hospital. Each is judged by the server's answer to that screen and by the MAR rows it left. The tests that need a
// known time of day move the hospital's clock first, so they come last.

async function arrange(api, db, { ward = 'GWM' } = {}) {
  const doctor = await theDoctor(api, db);
  const patient = await registerPatient(api);
  const bed = vacantBed(db, ward);
  const admission = await admitDirect(api, { patientId: patient.id, bedId: bed.id, consultantId: doctor.id });
  return { doctor, patient, bed, admission };
}

async function order(doctorApi, doctorId, admissionId, drug, fields) {
  return doctorApi.post(`/api/v1/nursing/admissions/${admissionId}/medication-orders`, {
    drugItemId: drug?.id ?? null,
    drugName: drug?.name ?? fields.drugName,
    genericName: drug?.genericName ?? null,
    strength: drug?.strength ?? null,
    dose: fields.dose,
    route: 'Oral',
    frequency: fields.frequency,
    durationDays: fields.durationDays ?? 3,
    startAt: null,
    instructions: null,
    isControlledDrug: false,
    orderedByPractitionerId: doctorId,
    ...fields.more,
  });
}

/** The doctor records the patient's penicillin anaphylaxis, as a hospital would on admission. */
const penicillinAnaphylaxis = (doctor, patient) =>
  doctor.api.post(`/api/v1/emr/patients/${patient.id}/allergies`, {
    allergen: 'Penicillin',
    type: 'Drug',
    reaction: 'Anaphylaxis',
    severity: 'Anaphylaxis',
    onsetDate: null,
    notes: null,
  });

const administrations = (db, admissionId) =>
  db.rows(
    `select id, medication_order_id, drug_name, dose, status, is_ad_hoc, scheduled_at, administered_at, recorded_by_name, witness_name
     from inpatient.medication_administrations where admission_id = :'a' and not is_deleted order by scheduled_at`,
    { a: admissionId },
  );

/**
 * Moves the hospital's clock on to the next `hhmm` in India (today's, if it is still ahead; else tomorrow's). A move
 * this long ends staff sessions, so it comes before anyone signs in.
 */
async function moveToNext(clock, hhmm) {
  const now = await clock.now();
  let target = istAt(now, 0, hhmm);
  if (target.getTime() <= now.getTime() + 60_000) target = istAt(now, 1, hhmm);
  await clock.moveTo(target);
  return target;
}

/** The nurse at the ward screen, on the patient's MAR. */
async function marScreen(staff, bed, admission) {
  const nurse = await staff('nurse');
  await nurse.goto(`/nursing?wardId=${bed.ward_id}&admissionId=${admission.id}&tab=mar`);
  await expect(nurse.getByRole('table', { name: 'Medication administration record' })).toBeVisible();
  return nurse;
}

/**
 * The SOS / STAT dose dialog at the ward screen: the medicine (one of the patient's orders by its label, or a dose with
 * no order, typed in), the dose and why, the second nurse's witness when the screen asks for one, then "Record as
 * given". Returns the server's answer to the screen, and the dialog.
 */
async function giveExtraDose(nurse, admissionId, { order: label, drugName, dose, reason, witness }) {
  await nurse.getByRole('button', { name: 'SOS / STAT dose' }).click();
  const dialog = nurse.getByRole('dialog', { name: 'SOS / STAT dose' });
  await expect(dialog).toBeVisible();
  await dialog
    .getByLabel('Medicine', { exact: true })
    .selectOption({ label: label ?? 'A dose with no order (witnessed)' });
  if (!label) await dialog.getByLabel(/^Medicine name/).fill(drugName);
  await dialog.getByLabel(/^Dose/).fill(dose);
  await dialog.getByLabel(/^Route/).fill('Oral');
  await dialog.getByLabel(/^Why was it needed/).fill(reason);
  const confirmWitness = dialog.getByRole('button', { name: 'Confirm witness' });
  if (await confirmWitness.isVisible()) {
    await dialog.getByLabel(/^Witness's user name/).fill(witness.userName);
    await dialog.getByLabel(/^Witness's password/).fill(witness.password);
    await confirmWitness.click();
    await expect(dialog.getByText(`Witnessed by ${witness.displayName}`)).toBeVisible();
  }
  const [response] = await Promise.all([
    nurse.waitForResponse(
      (r) =>
        r.request().method() === 'POST' &&
        new URL(r.url()).pathname === `/api/v1/nursing/admissions/${admissionId}/mar`,
    ),
    dialog.getByRole('button', { name: 'Record as given' }).click(),
  ]);
  return { response, dialog };
}

/** "Given" on the MAR row due at `time` (as the screen shows it, "8:00 pm"), then "Record given": the server's answer. */
async function recordGiven(nurse, entryId, time) {
  await nurse
    .getByRole('table', { name: 'Medication administration record' })
    .getByRole('row')
    .filter({ hasText: time })
    .getByRole('button', { name: 'Given', exact: true })
    .click();
  const dialog = nurse.getByRole('dialog');
  await expect(dialog).toBeVisible();
  const [response] = await Promise.all([
    nurse.waitForResponse(
      (r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/v1/nursing/mar/${entryId}/record`,
    ),
    dialog.getByRole('button', { name: 'Record given' }).click(),
  ]);
  return { response, dialog };
}

test('PH-03 medication-safety-4: at the ward screen, an SOS dose of amoxicillin typed in with no order is not charted as given for a patient with penicillin anaphylaxis', async ({
  api,
  staff,
  db,
  instance,
}) => {
  await ensureAccount(api, SECOND_NURSE, instance.password);
  const { doctor, patient, bed, admission } = await arrange(api, db);
  await penicillinAnaphylaxis(doctor, patient);
  const nurse = await marScreen(staff, bed, admission);
  const { response, dialog } = await giveExtraDose(nurse, admission.id, {
    drugName: 'Amoxicillin 500 mg capsule',
    dose: '500 mg',
    reason: 'Fever',
    witness: { ...SECOND_NURSE, password: instance.password },
  });
  const text = await response.text();
  const rows = administrations(db, admission.id);
  await evidence('allergy-adhoc-dose.json', { status: response.status(), text, rows });
  expect(response.ok(), `the dose was accepted (${response.status()}): ${text.slice(0, 300)}`).toBe(false);
  expect(rows.filter((d) => /amoxicillin/i.test(d.drug_name) && d.status === 'Given')).toHaveLength(0);
  await expect(dialog, 'the nurse is told at the screen').toBeVisible();
});

// A ward indent with no prescription behind it is allowed (docs/modules/pharmacy.md: the ward's own order carries it,
// and the MAR witnesses its doses). What it must not skip is the patient's allergies.
test('PH-03 medication-safety-4: the IP pharmacy does not supply amoxicillin on a ward indent with no prescription to a patient with penicillin anaphylaxis', async ({
  api,
  staff,
  db,
}) => {
  const { doctor, patient, admission } = await arrange(api, db);
  await penicillinAnaphylaxis(doctor, patient);
  const nurse = await staff('nurse');
  await nurse.goto('/pharmacy/ward-indents');
  await nurse.getByRole('button', { name: 'Raise ward indent' }).click();
  const raise = nurse.getByRole('dialog', { name: 'Raise ward indent' });
  const who = raise.getByPlaceholder('Name, UHID, mobile or admission number');
  await who.click();
  await who.pressSequentially(patient.uhid, { delay: 30 });
  await nurse.getByRole('option', { name: new RegExp(patient.uhid) }).click();
  const item = raise.getByPlaceholder('Item name, generic name, code or barcode');
  await item.click();
  await item.pressSequentially('Amoxicillin 500', { delay: 30 });
  await nurse
    .getByRole('option', { name: /Amoxicillin 500/ })
    .first()
    .click();
  await raise.getByLabel(/^Quantity of Amoxicillin/).fill('10');
  // Refusing the indent itself, or the issue against it, both keep the medicine on the shelf: each is judged by the
  // server's answer to the screen, never by a pause. So does a screen that will not issue it without an override.
  const [raised] = await Promise.all([
    nurse.waitForResponse(
      (r) => r.request().method() === 'POST' && new URL(r.url()).pathname.endsWith('/pharmacy/ward-indents'),
    ),
    raise.getByRole('button', { name: /^Send indent/ }).click(),
  ]);
  const steps = { indent: { status: raised.status(), text: (await raised.text()).slice(0, 300) } };
  if (raised.ok()) {
    const indent = db.one(`select id from pharmacy.ward_indents where admission_id = :'a'`, { a: admission.id });
    const pharmacist = await staff('pharmacist');
    await pharmacist.goto(`/pharmacy/ward-indents/${indent.id}`);
    const issue = pharmacist.getByRole('button', { name: /^Issue .* to the ward/ });
    await expect(issue).toBeVisible();
    // The button waits for the indent's batches before it can be pressed: only one still disabled once the page has
    // loaded, and for a while after, is a screen that does not offer the issue.
    await pharmacist.waitForLoadState('networkidle');
    const offered = await expect(issue)
      .toBeEnabled({ timeout: 15_000 })
      .then(
        () => true,
        () => false,
      );
    if (offered) {
      const [issued] = await Promise.all([
        pharmacist.waitForResponse(
          (r) => r.request().method() === 'POST' && new URL(r.url()).pathname.endsWith('/pharmacy/ip-issues'),
        ),
        issue.click(),
      ]);
      steps.issue = { status: issued.status(), text: (await issued.text()).slice(0, 300) };
      await evidence('pharmacist-screen-after-issue.txt', await pharmacist.locator('main').innerText());
    } else {
      steps.issue = 'the screen does not offer the issue';
    }
  }
  const issuedRows = db.rows(`select id from pharmacy.ip_issues where admission_id = :'a'`, { a: admission.id });
  const charged = db.rows(
    `select id from billing.charges where admission_id = :'a' and source_module like 'pharmacy%'`,
    { a: admission.id },
  );
  await evidence('issue-without-prescription.json', { steps, issued: issuedRows, charged });
  expect(
    issuedRows,
    'amoxicillin was issued to a patient with penicillin anaphylaxis, with no allergy check',
  ).toHaveLength(0);
  expect(charged).toHaveLength(0);
});

test('PH-03 medication-safety-3: at the ward screen, a weekly order charted as given cannot be charted as given again the same week', async ({
  api,
  staff,
  db,
  instance,
}) => {
  await ensureAccount(api, SECOND_NURSE, instance.password);
  const { doctor, bed, admission } = await arrange(api, db);
  const ordered = await order(doctor.api, doctor.id, admission.id, null, {
    drugName: 'Methotrexate 2.5 mg tablet',
    dose: '15 mg',
    frequency: 'Weekly',
    durationDays: 28,
  });
  // A weekly order has no round on the MAR: its dose is charted from the SOS / STAT dialog when it is given.
  const label = `${ordered.drugName}${ordered.strength ? ` ${ordered.strength}` : ''} · ${ordered.frequency}`;
  const witness = { ...SECOND_NURSE, password: instance.password };
  const nurse = await marScreen(staff, bed, admission);
  const first = await giveExtraDose(nurse, admission.id, {
    order: label,
    dose: '15 mg',
    reason: 'Weekly dose',
    witness,
  });
  const firstText = await first.response.text();
  expect(first.response.ok(), `this week's dose is charted: ${firstText.slice(0, 300)}`).toBe(true);
  await expect(first.dialog).toBeHidden();
  const second = await giveExtraDose(nurse, admission.id, {
    order: label,
    dose: '15 mg',
    reason: 'Extra dose',
    witness,
  });
  const secondText = await second.response.text();
  const rows = administrations(db, admission.id).filter((d) => d.medication_order_id === ordered.id);
  await evidence('weekly-order-second-dose.json', { second: { status: second.response.status(), secondText }, rows });
  // A weekly medicine is given once a week: a second dose of the order the same day is refused.
  expect(second.response.ok(), `a second dose the same day was accepted: ${secondText.slice(0, 300)}`).toBe(false);
  expect(rows.filter((d) => d.status === 'Given')).toHaveLength(1);
});

test('PH-03 MAR: the nurse charts the 8:00 am dose of a doctor order at the ward screen at 7:50: dose, time and nurse are recorded', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const morning = await moveToNext(clock, '07:50');
  const { doctor, bed, admission } = await arrange(api, db);
  const drug = await drugByCode(doctor.api, 'Paracetamol 650', 'DRG-PCM650');
  const ordered = await order(doctor.api, doctor.id, admission.id, drug, {
    dose: '1 tablet',
    frequency: 'TDS',
    durationDays: 2,
  });
  const planned = administrations(db, admission.id);
  await evidence('mar-planned.json', { ordered, planned });
  expect(planned.length, 'the order is charted on the MAR').toBeGreaterThan(0);
  expect(planned.every((d) => d.status === 'Due' && d.dose === '1 tablet')).toBe(true);
  const slot = planned.find((d) => new Date(d.scheduled_at).getTime() === istAt(morning, 0, '08:00').getTime());
  expect(slot, 'the 8:00 am round is on the chart').toBeTruthy();

  const nurse = await marScreen(staff, bed, admission);
  const { response } = await recordGiven(nurse, slot.id, '8:00 am');
  const given = await clock.now();
  expect(response.ok(), await response.text()).toBe(true);
  const rows = administrations(db, admission.id);
  await evidence('mar-after-given.json', rows);
  const done = rows.find((d) => d.status === 'Given');
  expect(done.id).toBe(slot.id);
  expect(done.dose).toBe('1 tablet');
  expect(done.recorded_by_name).toMatch(/nurse/i);
  expect(Math.abs(new Date(done.administered_at).getTime() - given.getTime())).toBeLessThan(120_000);
  expect(istDate(done.administered_at)).toBe(istDate(given));
  expect(rows.filter((d) => d.status === 'Due').length).toBe(planned.length - 1);
});

test('PH-03 medication-safety-6: at the ward screen, the 8:00 pm dose is not charted as given at 7:50 in the morning', async ({
  api,
  staff,
  db,
  clock,
}) => {
  const morning = await moveToNext(clock, '07:50');
  const { doctor, bed, admission } = await arrange(api, db);
  const drug = await drugByCode(doctor.api, 'Paracetamol 650', 'DRG-PCM650');
  await order(doctor.api, doctor.id, admission.id, drug, { dose: '1 tablet', frequency: 'TDS', durationDays: 2 });
  const evening = administrations(db, admission.id).find(
    (d) => new Date(d.scheduled_at).getTime() === istAt(morning, 0, '20:00').getTime(),
  );
  expect(evening, 'the 8:00 pm round is on the chart').toBeTruthy();

  const nurse = await marScreen(staff, bed, admission);
  const { response, dialog } = await recordGiven(nurse, evening.id, '8:00 pm');
  const text = await response.text();
  const after = db.one(`select status, administered_at from inpatient.medication_administrations where id = :'id'`, {
    id: evening.id,
  });
  await evidence('early-dose.json', { evening, now: await clock.now(), status: response.status(), text, after });
  expect(response.ok(), `the 8:00 pm dose was charted as given twelve hours early: ${text.slice(0, 300)}`).toBe(false);
  expect(after.status).toBe('Due');
  await expect(dialog, 'the nurse is told at the screen').toBeVisible();
});
