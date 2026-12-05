import { expect, test } from '../../lib/fixtures.mjs';
import { doctorOf, registerPatientApi } from './helpers.mjs';

// A patient who walks in without an appointment is checked in at the desk; the doctor sees them in token order.

test('PMS-03, FO-04, EMR-01: walk-ins without an appointment get a visit and a token, and the doctor queue follows the tokens', async ({
  staff,
  api,
  db,
}) => {
  test.setTimeout(10 * 60_000);
  const doctor = await doctorOf(db);
  const frontoffice = await api('frontoffice');
  const patients = [];
  for (let i = 0; i < 3; i++)
    patients.push(await registerPatientApi(frontoffice, { gender: i === 1 ? 'Male' : 'Female', ageYears: 30 + i }));

  const desk = await staff('frontoffice');
  const tokens = [];
  for (const [i, patient] of patients.entries()) {
    await test.step(`walk-in ${i + 1} is checked in from the patient page`, async () => {
      await desk.goto(`/patients/${patient.id}`);
      await desk.getByRole('button', { name: 'Check in', exact: true }).click();
      const dialog = desk.getByRole('dialog', { name: /^Check in / });
      await dialog.getByLabel('Department').selectOption({ label: doctor.department });
      await dialog.getByLabel('Doctor').selectOption({ label: doctor.display_name });
      await dialog.getByLabel('Reason for visit').fill(`Walk-in complaint ${i + 1}`);
      await dialog.getByRole('button', { name: 'Check in and issue token' }).click();
      const done = desk.getByRole('dialog', { name: 'Checked in' });
      await expect(done).toBeVisible();

      const visit = db.one(`select * from patients.visits where patient_id = :'id'`, { id: patient.id });
      expect(visit.type).toBe('OutPatient');
      expect(visit.status).toBe('Open');
      expect(visit.appointment_id, 'a walk-in has no appointment').toBeNull();
      expect(visit.practitioner_id).toBe(doctor.id);
      expect(visit.department_id).toBe(doctor.department_id);
      expect(visit.chief_complaint).toBe(`Walk-in complaint ${i + 1}`);
      const token = db.one(`select * from patients.queue_tokens where visit_id = :'id'`, { id: visit.id });
      expect(token.status).toBe('Waiting');
      expect(token.practitioner_id).toBe(doctor.id);
      await expect(done).toContainText(token.label);
      await expect(done).toContainText(visit.visit_number);
      tokens.push({ ...token, uhid: patient.uhid });
      expect(
        db.audit({ entityId: visit.id }).some((e) => e.user_name === 'frontoffice' && e.action === 'Visit.create'),
      ).toBe(true);
    });
  }

  await test.step('the tokens run in the order the patients came', async () => {
    const numbers = tokens.map((t) => Number(t.label.match(/(\d+)$/)[1]));
    expect(numbers[1]).toBeGreaterThan(numbers[0]);
    expect(numbers[2]).toBeGreaterThan(numbers[1]);
  });

  await test.step("the doctor's queue lists them in token order", async () => {
    const room = await staff('doctor');
    await room.goto('/emr');
    const mine = room.getByRole('row').filter({ hasText: new RegExp(tokens.map((t) => t.uhid).join('|')) });
    await expect(mine).toHaveCount(3);
    const order = (await mine.allInnerTexts()).map((text) => tokens.findIndex((t) => text.includes(t.uhid)));
    expect(order, 'the queue shows the first patient to arrive first').toEqual([0, 1, 2]);
    for (const [i, row] of (await mine.all()).entries()) await expect(row).toContainText(tokens[i].label);
  });
});
