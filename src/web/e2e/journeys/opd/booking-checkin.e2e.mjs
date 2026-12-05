import { evidence, expect, inDaytime, test } from '../../lib/fixtures.mjs';
import { doctorOf, freeSlotToday, registerPatientApi } from './helpers.mjs';

// PMS-03: a patient booked at the desk for today is checked in straight from the booking confirmation. The check-in is
// judged by what it leaves behind (a visit, a queue token, the appointment checked in), not by a dialog appearing: a
// dialog that shows and is then gone with the page proves nothing.

test('PMS-03: "Check in now" on the booking confirmation checks the patient in: a visit, a token and the appointment checked in', async ({
  staff,
  api,
  db,
  clock,
}) => {
  await inDaytime(clock);
  const frontoffice = await api('frontoffice');
  const doctor = await doctorOf(db);
  await freeSlotToday(api, doctor);
  const patient = await registerPatientApi(frontoffice);
  const desk = await staff('frontoffice');

  await test.step('the front office books today at the desk', async () => {
    await desk.goto('/scheduling/book');
    const picker = desk.getByRole('combobox', { name: 'Patient' });
    await picker.click();
    await picker.pressSequentially(patient.uhid);
    await desk
      .getByRole('listbox')
      .getByRole('option', { name: new RegExp(patient.uhid) })
      .click();
    await desk.getByLabel('Department').selectOption({ label: doctor.department });
    await desk.getByRole('radio', { name: new RegExp(doctor.display_name) }).click();
    await desk
      .locator('section[aria-label$="slots"] button[aria-pressed]:not([disabled]):not([aria-label*="Full"])')
      .first()
      .click();
    await desk
      .getByRole('complementary', { name: 'Booking summary' })
      .getByRole('button', { name: 'Book appointment' })
      .click();
    await expect(desk.getByRole('dialog', { name: 'Appointment booked' })).toBeVisible();
  });

  await test.step('"Check in now" opens the check-in, and the patient is checked in from it', async () => {
    await desk
      .getByRole('dialog', { name: 'Appointment booked' })
      .getByRole('button', { name: 'Check in now' })
      .click();
    const checkIn = desk.getByRole('dialog', { name: /^Check in / });
    await expect(checkIn, 'the check-in dialog for this appointment').toBeVisible();
    await checkIn.getByRole('button', { name: 'Check in', exact: true }).click();
    await expect(desk.getByRole('dialog', { name: 'Checked in' }), 'the check-in is confirmed').toBeVisible();
  });

  await test.step('the visit, its token and the checked-in appointment are in the database', async () => {
    // The patient was registered for this test: theirs is the only appointment.
    const appointment = db.one(`select id, status, visit_id from scheduling.appointments where patient_id = :'p'`, {
      p: patient.id,
    });
    const visit = db.one(`select id, status, appointment_id from patients.visits where patient_id = :'p'`, {
      p: patient.id,
    });
    const token = visit
      ? db.one(`select status, label from patients.queue_tokens where visit_id = :'v'`, { v: visit.id })
      : null;
    await evidence('check-in.json', { appointment, visit, token });
    expect(appointment.status).toBe('CheckedIn');
    expect(visit, 'a visit').toBeTruthy();
    expect(visit.appointment_id).toBe(appointment.id);
    expect(appointment.visit_id).toBe(visit.id);
    expect(token, 'a queue token').toBeTruthy();
    expect(token.status).toBe('Waiting');
  });
});
