import {
  capturePdf,
  capturePrint,
  evidence,
  expect,
  inDaytime,
  istDate,
  test,
  uniquePhone,
} from '../../lib/fixtures.mjs';
import { ensureStaff } from '../../lib/setup.mjs';
import { clockLabel, doctorOf, ensurePortalAddress, freeSlotToday, randomName } from './helpers.mjs';
import { decodePdfQr, decodeQrImage, qrSources } from './qr.mjs';

// The release-1 out-patient journey (SRS section 9): register, appointment, consult, lab, pharmacy, bill. Each step is
// done by the member of staff who does it at a hospital, through the staff app, and judged by what it left in the
// database, the audit trail, the queued messages and the printed documents.
//
// One product rule sets the order of the lab and the bill: an out-patient test is drawn only once it is paid (the lab
// setting lab.requirePaymentBeforeCollection, on by default), so the OP bill is settled before the lab collects.
// The pharmacy sells the medicines on its own GST invoice, paid at its counter, and not on the OP bill.

const money = (value) => Math.round(Number(value) * 100) / 100;
const spaces = (text) => text.replace(/\s+/g, ' ');

/** The patient's mobile number as the server holds it. */
const e164 = (phone) => `+91${phone}`;

test('OPD journey: register, appointment, check-in, consultation, bill, lab, pharmacy and the record', async ({
  staff,
  api,
  db,
  clock,
  instance,
}) => {
  test.setTimeout(14 * 60_000);
  const since = await inDaytime(clock);
  const sinceMinus = new Date(since.getTime() - 5_000);
  const phone = uniquePhone();
  const first = randomName(7);
  const last = randomName(9);
  const fullName = `${first} ${last}`;
  const complaint = 'Fever and body ache for three days';

  // Arranged before the journey, as the hospital's administrators have done: the pathologist's account, the hospital's
  // public address (the QR codes need it) and a free slot with the doctor today.
  await ensureStaff(api, ['pathologist'], instance.password);
  await ensurePortalAddress(api, instance.portal);
  const doctor = await doctorOf(db);
  const doctorUser = db.one(`select id from identity.users where user_name = 'doctor'`);
  await freeSlotToday(api, doctor);

  let patient;
  let appointment;
  let visit;
  let token;
  let encounter;
  let prescription;
  let bill;
  let report;
  let tubeBarcode;
  let sale;

  // ---------------------------------------------------------------------------------------------------------------
  const desk = await staff('frontoffice');

  await test.step('a. front office registers a new patient (PMS, FO-01)', async () => {
    await desk.goto('/patients/register');
    await desk.getByLabel('First name').fill(first);
    await desk.getByLabel('Last name / surname').fill(last);
    await desk.getByRole('radio', { name: 'Female' }).check();
    await desk.getByRole('radio', { name: 'Age only' }).check();
    await desk.getByRole('spinbutton', { name: 'Years' }).fill('34');
    await desk.getByLabel('Mobile number').fill(phone);
    await desk.getByRole('button', { name: 'Register and issue UHID' }).click();

    const dialog = desk.getByRole('dialog', { name: 'Patient registered' });
    await expect(dialog).toBeVisible();
    patient = db.one(`select * from patients.patients where phone = :'phone'`, { phone: e164(phone) });
    expect(patient, 'the patient row').toBeTruthy();
    // The UHID on the screen is the one the database holds.
    await expect(dialog.getByText(patient.uhid)).toBeVisible();
    expect(patient.uhid).toMatch(/^[A-Z]{2}\d{8}$/);
    expect(patient.full_name).toBe(fullName);
    expect(patient.first_name).toBe(first);
    expect(patient.last_name).toBe(last);
    expect(patient.gender).toBe('Female');
    expect(patient.phone, 'the mobile is kept as +91 and ten digits').toBe(e164(phone));
    expect(patient.is_date_of_birth_estimated, 'age only: the date of birth is an estimate').toBe(true);
    const age = Number(istDate(since).slice(0, 4)) - Number(String(patient.date_of_birth).slice(0, 4));
    expect(age, 'the date of birth estimated from 34 years').toBeGreaterThanOrEqual(33);
    expect(age).toBeLessThanOrEqual(34);
    expect(patient.is_active).toBe(true);
    expect(new Date(patient.registered_at).getTime()).toBeGreaterThanOrEqual(sinceMinus.getTime());

    // The UHID card the desk prints.
    const card = await capturePrint(desk, () => dialog.getByRole('button', { name: 'Print UHID card' }).click());
    await evidence('uhid-card.txt', card.text);
    expect(card.text).toContain(patient.uhid);
    expect(card.text).toContain(fullName);
    expect(card.text).toContain('34Y / F');
    expect(card.text).toContain(phone);

    // The audit trail: who registered whom.
    const audit = db.audit({ since: sinceMinus });
    await evidence(
      'audit-registration.json',
      audit.filter((e) => e.entity_id === patient.id),
    );
    expect(
      audit.some((e) => e.user_name === 'frontoffice' && e.action === 'Patient.create' && e.entity_id === patient.id),
      'an audit event of the front office creating the patient',
    ).toBe(true);
    await dialog.getByRole('button', { name: 'Register another' }).click();
  });

  await test.step('b. front office books an appointment for today with the doctor (PMS-02, OA)', async () => {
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
    // The first slot with room in it (a full one is overbooked, which is another matter).
    const chip = desk
      .locator('section[aria-label$="slots"] button[aria-pressed]:not([disabled]):not([aria-label*="Full"])')
      .first();
    const slotLabel = (await chip.getAttribute('aria-label')).toLowerCase();
    await chip.click();
    await desk.getByLabel('Reason for visit (optional)').fill(complaint);
    await desk
      .getByRole('complementary', { name: 'Booking summary' })
      .getByRole('button', { name: 'Book appointment' })
      .click();
    const booked = desk.getByRole('dialog', { name: 'Appointment booked' });
    await expect(booked).toBeVisible();

    appointment = db.one(`select * from scheduling.appointments where patient_id = :'id'`, { id: patient.id });
    expect(appointment, 'the appointment row').toBeTruthy();
    expect(appointment.practitioner_id).toBe(doctor.id);
    expect(appointment.department_id).toBe(doctor.department_id);
    expect(appointment.status).toBe('Booked');
    expect(appointment.is_telehealth).toBe(false);
    expect(appointment.reason).toBe(complaint);
    expect(clockLabel(appointment.starts_at), 'the slot picked on the screen').toBe(slotLabel);
    expect(new Date(appointment.ends_at).getTime() - new Date(appointment.starts_at).getTime()).toBeGreaterThan(0);
    expect(istDate(appointment.starts_at), 'a booking for today').toBe(istDate(await clock.now()));
    const fee = db.value(`select consultation_fee_new from org.practitioners where id = :'id'`, { id: doctor.id });
    expect(money(appointment.fee_amount), "the fee quoted is the doctor's fee for a new visit").toBe(money(fee));
    await expect(booked).toContainText(appointment.number);
    await expect(booked).toContainText(doctor.display_name);

    // The confirmation the patient is sent, queued (no gateway on a test machine) to the patient's mobile.
    await expect
      .poll(
        () =>
          db
            .outbox({ since: sinceMinus })
            .filter((m) => m.payload.templateKey === 'appointment.confirmed' && m.payload.to === e164(phone)).length,
      )
      .toBeGreaterThanOrEqual(1);
    const confirmations = db
      .outbox({ since: sinceMinus })
      .filter((m) => m.payload.templateKey === 'appointment.confirmed' && m.payload.to === e164(phone));
    await evidence('appointment-confirmations.json', confirmations);
    expect(confirmations.map((m) => m.type).sort(), 'by SMS and by WhatsApp').toEqual([
      'notify.sms',
      'notify.whatsapp',
    ]);
    for (const message of confirmations) {
      expect(message.payload.values.reference).toBe(appointment.number);
      expect(message.payload.values.doctor).toBe(doctor.display_name);
      expect(spaces(message.payload.values.time).toLowerCase()).toBe(
        spaces(clockLabel(appointment.starts_at)).replace(/^(\d):/, '0$1:'),
      );
      expect(message.payload.values.name).toBe(fullName);
    }
    const audit = db.audit({ since: sinceMinus, entityId: appointment.id });
    expect(audit.some((e) => e.user_name === 'frontoffice' && e.action === 'Appointment.create')).toBe(true);
    await booked.getByRole('button', { name: 'Done' }).click();
  });

  await test.step('c. front office checks the patient in from the appointment (PMS-03, FO-04)', async () => {
    await desk.goto(`/scheduling?open=${appointment.id}`);
    const drawer = desk.getByRole('dialog', { name: `Appointment ${appointment.number}` });
    await expect(drawer).toBeVisible();
    await drawer.getByRole('button', { name: 'Check in' }).click();
    const checkIn = desk.getByRole('dialog', { name: /^Check in / });
    await expect(checkIn).toBeVisible();
    await checkIn.getByRole('button', { name: 'Check in' }).click();
    const done = desk.getByRole('dialog', { name: 'Checked in' });
    await expect(done).toBeVisible();

    visit = db.one(`select * from patients.visits where patient_id = :'id'`, { id: patient.id });
    expect(visit, 'the visit row').toBeTruthy();
    expect(visit.type).toBe('OutPatient');
    expect(visit.status, 'a checked-in patient waits in an open visit').toBe('Open');
    expect(visit.appointment_id).toBe(appointment.id);
    expect(visit.practitioner_id).toBe(doctor.id);
    expect(visit.department_id).toBe(doctor.department_id);
    expect(visit.payer_type).toBe('Self');
    expect(visit.is_follow_up).toBe(false);
    expect(visit.chief_complaint).toBe(complaint);
    expect(istDate(visit.visited_at)).toBe(istDate(await clock.now()));
    token = db.one(`select * from patients.queue_tokens where visit_id = :'id'`, { id: visit.id });
    expect(token, 'the queue token').toBeTruthy();
    expect(token.status).toBe('Waiting');
    expect(token.patient_id).toBe(patient.id);
    expect(token.practitioner_id).toBe(doctor.id);
    expect(token.label).toMatch(/^[A-Z]+-\d+$/);
    await expect(done).toContainText(token.label);
    await expect(done).toContainText(visit.visit_number);
    const checkedIn = db.one(`select status, visit_id, checked_in_at from scheduling.appointments where id = :'id'`, {
      id: appointment.id,
    });
    expect(checkedIn.status).toBe('CheckedIn');
    expect(checkedIn.visit_id).toBe(visit.id);
    expect(checkedIn.checked_in_at).toBeTruthy();

    // The token slip.
    const slip = await capturePrint(desk, () => done.getByRole('button', { name: 'Print token slip' }).click());
    await evidence('token-slip.txt', slip.text);
    expect(slip.text).toContain(token.label);
    expect(slip.text).toContain(fullName);
    expect(slip.text).toContain(patient.uhid);
    expect(slip.text).toContain(visit.visit_number);
    expect(slip.text).toContain(doctor.display_name);
    expect(slip.text).toContain(doctor.department);

    // The token number reaches the patient too.
    await expect
      .poll(
        () =>
          db
            .outbox({ since: sinceMinus })
            .filter((m) => m.payload.templateKey === 'visit.token' && m.payload.to === e164(phone)).length,
      )
      .toBeGreaterThanOrEqual(1);
    const tokenMessages = db
      .outbox({ since: sinceMinus })
      .filter((m) => m.payload.templateKey === 'visit.token' && m.payload.to === e164(phone));
    expect(tokenMessages.every((m) => m.payload.values.token === token.label)).toBe(true);
    const audit = db.audit({ since: sinceMinus, entityId: visit.id });
    expect(audit.some((e) => e.user_name === 'frontoffice' && e.action === 'Visit.create')).toBe(true);
    await done.getByRole('button', { name: 'Done' }).click();
  });

  // ---------------------------------------------------------------------------------------------------------------
  await test.step("c2. the nurse records the vital signs, which the doctor's start needs (OPW-02, OPW-03)", async () => {
    // Taken from the patient's chart, outside an encounter: the server gives the set to the patient's one open
    // out-patient visit of the day, so the visit's vitals step is done and the doctor may start.
    const nurse = await staff('nurse');
    await nurse.goto(`/emr/patients/${patient.id}`);
    await nurse
      .getByRole('region', { name: new RegExp(`^Patient ${fullName}`) })
      .getByRole('button', { name: 'Record vitals' })
      .click();
    const form = nurse.getByRole('dialog', { name: 'Record vitals' });
    await expect(form).toBeVisible();
    await form.getByLabel('Temperature (°F)', { exact: true }).fill('100.4');
    await form.getByLabel('Pulse (per min)', { exact: true }).fill('96');
    await form.getByLabel('Systolic', { exact: true }).fill('118');
    await form.getByLabel('Diastolic', { exact: true }).fill('76');
    await form.getByLabel('SpO₂ (%)', { exact: true }).fill('98');
    await form.getByRole('button', { name: 'Record vitals' }).click();
    await expect(form).toBeHidden();

    const vitals = db.one(`select * from clinical.vital_signs where patient_id = :'id'`, { id: patient.id });
    expect(vitals, 'the vital signs row').toBeTruthy();
    expect(vitals.visit_id, 'taken for the visit (OPW-02)').toBe(visit.id);
    expect(vitals.pulse).toBe(96);
    expect(vitals.systolic_bp).toBe(118);
    const audit = db.audit({ since: sinceMinus, patientId: patient.id });
    expect(audit.some((e) => e.user_name === 'nurse' && e.action === 'VitalSigns.create')).toBe(true);
  });

  // ---------------------------------------------------------------------------------------------------------------
  const room = await staff('doctor');

  await test.step('d. the doctor opens the patient from the queue, consults, orders a CRP and signs the prescription (EMR, ERX-01..04)', async () => {
    await room.goto('/emr');
    const row = room.getByRole('row').filter({ hasText: patient.uhid });
    await expect(row).toContainText(token.label);
    await expect(row).toContainText('Waiting');
    await row.getByRole('button', { name: 'Call to the room' }).click();
    await expect(row).toContainText('Called');
    expect(db.value(`select status from patients.queue_tokens where id = :'id'`, { id: token.id })).toBe('Called');
    await row.getByRole('button', { name: 'Start' }).click();
    await room.waitForURL(/\/emr\/encounters\//);

    // The encounter opened from the visit: the visit, token and appointment are now with the doctor.
    await expect(room.getByRole('textbox', { name: 'Chief complaint' })).toHaveValue(complaint);
    encounter = db.one(`select * from clinical.encounters where patient_id = :'id'`, { id: patient.id });
    expect(encounter.status).toBe('InProgress');
    expect(encounter.type).toBe('OutPatient');
    expect(encounter.visit_id).toBe(visit.id);
    expect(encounter.practitioner_id).toBe(doctor.id);
    expect(db.value(`select status from patients.visits where id = :'id'`, { id: visit.id })).toBe('InProgress');
    expect(db.value(`select status from patients.queue_tokens where id = :'id'`, { id: token.id })).toBe('InService');
    expect(db.value(`select status from scheduling.appointments where id = :'id'`, { id: appointment.id })).toBe(
      'InConsultation',
    );

    // The note.
    const history = 'Intermittent fever up to 101 F for three days with body ache. No cough, rash or bleeding.';
    const examination = 'Temperature 100.4 F, pulse 96/min. Throat mildly congested, chest clear.';
    const assessment = 'Acute febrile illness, probably viral.';
    const plan = 'CRP today. Paracetamol for the fever, oral fluids. Review with the report.';
    await room.getByLabel('History of present illness').fill(history);
    await room.getByLabel('Examination', { exact: true }).fill(examination);
    await room.getByLabel('Assessment', { exact: true }).fill(assessment);
    await room.getByLabel('Plan', { exact: true }).fill(plan);

    // The diagnosis, ICD-10 coded.
    const diagnosis = room.getByRole('combobox', { name: 'Add diagnosis' });
    await diagnosis.click();
    await diagnosis.pressSequentially('R50.9');
    await room
      .getByRole('listbox')
      .getByRole('option', { name: /R50\.9 Fever, unspecified/ })
      .click();
    await expect(room.getByRole('list', { name: 'Diagnoses of this encounter' })).toContainText('R50.9');

    // The lab test, placed as an order.
    const test = room.getByRole('combobox', { name: 'Add test or procedure' });
    await test.click();
    await test.pressSequentially('CRP');
    await room
      .getByRole('listbox')
      .getByRole('option', { name: /C-reactive protein \(CRP\)/ })
      .click();
    await room.getByRole('button', { name: /^Place order/ }).click();
    await expect(room.getByRole('region', { name: /^Order THOR/ })).toBeVisible();

    // The prescription: an ordinary medicine, three times a day for three days.
    const medicine = room.getByRole('combobox', { name: 'Medicine 1', exact: true });
    await medicine.click();
    await medicine.pressSequentially('Paracetamol');
    await room.getByRole('option', { name: /Paracetamol 500 mg Tablet/ }).click();
    await room.getByRole('textbox', { name: /dose$/ }).fill('1 tablet');
    await room.getByRole('combobox', { name: /frequency$/ }).selectOption({ label: 'TDS – three times a day' });
    await room.getByRole('combobox', { name: /days$/ }).fill('3');
    await room.getByLabel('Advice for the patient').fill('Drink plenty of fluids and rest.');
    // The safety check runs on a saved draft; a check made on a draft that changed while it was saved is asked again.
    for (let attempt = 0; attempt < 3; attempt++) {
      await room.getByRole('button', { name: /^Check (safety|again)$/ }).click();
      if (
        await room
          .getByRole('group', { name: 'Safety check passed' })
          .isVisible({ timeout: 8_000 })
          .catch(() => false)
      )
        break;
    }
    await expect(room.getByRole('group', { name: 'Safety check passed' })).toBeVisible();
    await room.getByRole('button', { name: 'Sign prescription' }).click();
    const rxRow = room.getByRole('row').filter({ hasText: /^THRX/ });
    await expect(rxRow).toContainText('Signed');

    // What the doctor's step left behind.
    prescription = db.one(`select * from clinical.prescriptions where patient_id = :'id'`, { id: patient.id });
    expect(prescription.status).toBe('Signed');
    expect(prescription.practitioner_id).toBe(doctor.id);
    expect(prescription.signed_by_user_id).toBe(doctorUser.id);
    expect(prescription.encounter_id).toBe(encounter.id);
    expect(prescription.is_inpatient).toBe(false);
    expect(prescription.advice).toBe('Drink plenty of fluids and rest.');
    const items = db.rows(`select * from clinical.prescription_items where prescription_id = :'id'`, {
      id: prescription.id,
    });
    expect(items).toHaveLength(1);
    expect(items[0].drug_name).toBe('Paracetamol 500 mg Tablet');
    expect(items[0].dose).toBe('1 tablet');
    expect(items[0].frequency).toBe('TDS');
    expect(items[0].duration_days).toBe(3);
    expect(Number(items[0].quantity), 'one tablet three times a day for three days').toBe(9);
    const dx = db.one(`select * from clinical.diagnoses where encounter_id = :'id'`, { id: encounter.id });
    expect(dx.icd_code).toBe('R50.9');
    expect(dx.is_primary).toBe(true);
    expect(dx.type).toBe('Provisional');
    const order = db.one(`select * from clinical.clinical_orders where encounter_id = :'id'`, { id: encounter.id });
    expect(order.status).toBe('Active');
    expect(order.visit_id).toBe(visit.id);
    const orderItems = db.rows(
      `select i.status, s.code from clinical.clinical_order_items i join org.service_items s on s.id = i.service_item_id
       where i.order_id = :'id'`,
      { id: order.id },
    );
    expect(orderItems).toEqual([{ status: 'Ordered', code: 'LAB-CRP' }]);
    // The signed prescription is in the pharmacy's queue.
    const queued = db.one(`select * from pharmacy.queue_entries where prescription_id = :'id'`, {
      id: prescription.id,
    });
    expect(queued.status).toBe('Pending');
    expect(queued.patient_id).toBe(patient.id);

    // The printed prescription (ERX-04).
    await room.getByRole('button', { name: new RegExp(`^Actions for ${prescription.prescription_number}`) }).click();
    const printed = await capturePrint(room, () => room.getByRole('menuitem', { name: 'Print (A5)' }).click());
    await evidence('prescription.txt', printed.text);
    await evidence('prescription.html', printed.html.replace(/base64,[A-Za-z0-9+/=]{200,}/g, 'base64,…'));
    for (const text of [
      fullName,
      patient.uhid,
      '34Y / F',
      doctor.display_name,
      'REG-DR001',
      'PARACETAMOL 500 mg',
      '1 tablet',
      'Three times a day',
      '3 days',
      'R50.9',
      'Drink plenty of fluids and rest.',
      prescription.prescription_number,
    ]) {
      expect(printed.text, `the printed prescription carries "${text}"`).toContain(text);
    }
    // ... and a QR code that identifies this prescription.
    const sources = qrSources(printed.html);
    expect(sources, 'the printed prescription has a QR code image').toHaveLength(1);
    const [encoded] = await decodeQrImage(room, sources[0]);
    await evidence('prescription-qr.txt', String(encoded));
    expect(encoded).toBe(`${instance.portal}/portal/verify/prescription/${prescription.verification_token}`);
    const checker = await room.context().newPage();
    await checker.goto(encoded);
    await expect(checker.getByText('Genuine document')).toBeVisible();
    await expect(checker.locator('body')).toContainText(prescription.prescription_number);
    await expect(checker.locator('body')).toContainText(doctor.display_name);
    await expect(checker.locator('body')).not.toContainText(fullName);
    await checker.close();

    // The note is signed, and the consultation is finished with the token.
    await room.getByRole('button', { name: 'Sign encounter' }).click();
    await room.getByRole('alertdialog').getByRole('button', { name: 'Sign encounter' }).click();
    await expect
      .poll(() => db.value(`select status from clinical.encounters where id = :'id'`, { id: encounter.id }))
      .toBe('Signed');
    encounter = db.one(`select * from clinical.encounters where id = :'id'`, { id: encounter.id });
    expect(encounter.chief_complaint).toBe(complaint);
    expect(encounter.history_of_present_illness).toBe(history);
    expect(encounter.examination).toBe(examination);
    expect(encounter.assessment).toBe(assessment);
    expect(encounter.plan).toBe(plan);
    expect(encounter.signed_by_user_id).toBe(doctorUser.id);
    expect(encounter.signed_at).toBeTruthy();
    await room.goto('/emr');
    await room.getByRole('row').filter({ hasText: patient.uhid }).getByRole('button', { name: 'Finish' }).click();
    await expect
      .poll(() => db.value(`select status from patients.queue_tokens where id = :'id'`, { id: token.id }))
      .toBe('Completed');

    const audit = db.audit({ since: sinceMinus }).filter((e) => e.user_name === 'doctor');
    await evidence(
      'audit-doctor.json',
      audit.filter((e) => [encounter.id, prescription.id, order.id].includes(e.entity_id)),
    );
    for (const [action, entityId] of [
      ['Encounter.create', encounter.id],
      ['Encounter.update', encounter.id],
      ['Prescription.create', prescription.id],
      ['Prescription.update', prescription.id],
      ['ClinicalOrder.create', order.id],
    ]) {
      expect(
        audit.some((e) => e.action === action && e.entity_id === entityId),
        `the doctor's audit event ${action}`,
      ).toBe(true);
    }
  });

  // ---------------------------------------------------------------------------------------------------------------
  const counter = await staff('billing');

  await test.step("g. billing makes the visit's OP bill and collects it in cash (OPB-01, OPB-04)", async () => {
    await counter.goto('/billing/op');
    const picker = counter.getByRole('combobox', { name: 'Patient' });
    await picker.click();
    await picker.pressSequentially(patient.uhid);
    await counter.getByRole('listbox').getByRole('option').first().click();
    // The visit's services as the modules posted them: the registration and the consultation when the patient checked
    // in, the test when it was ordered.
    const unbilled = counter.getByRole('group', { name: 'Unbilled services' });
    await expect(unbilled).toContainText('Registration fee (new patient)');
    await expect(unbilled).toContainText('Consultation — new visit');
    await expect(unbilled).toContainText('C-reactive protein (CRP), quantitative');
    await counter.getByRole('button', { name: 'Start bill' }).click();
    await expect(counter.getByRole('table', { name: 'Services on this bill' })).toBeVisible();

    // Money is collected in an open cash shift.
    if (await counter.getByRole('button', { name: 'Open shift' }).isVisible()) {
      await counter.getByRole('button', { name: 'Open shift' }).click();
      await counter.getByRole('textbox', { name: 'Counter' }).fill('OP counter 1');
      await counter.getByRole('dialog').getByRole('button', { name: 'Open shift' }).click();
      await expect(counter.getByRole('button', { name: 'Close shift' })).toBeVisible();
    }
    await counter.getByRole('button', { name: 'Finalise and collect' }).click();
    await counter.getByRole('alertdialog').getByRole('button', { name: 'Finalise' }).click();
    const collect = counter.getByRole('dialog', { name: 'Collect payment' });
    await expect(collect).toBeVisible();

    // The bill the product made.
    bill = db.one(`select * from billing.bills where patient_id = :'id'`, { id: patient.id });
    expect(bill.type).toBe('OutPatient');
    expect(bill.visit_id).toBe(visit.id);
    expect(bill.status).toBe('Finalized');
    expect(bill.bill_number).toBeTruthy();
    const lines = db.rows(`select * from billing.bill_lines where bill_id = :'id' order by sort_order`, {
      id: bill.id,
    });
    await evidence('bill-lines.json', lines);
    expect(lines.map((l) => l.service_code).sort()).toEqual(['CONS-NEW', 'LAB-CRP', 'REG-NEW']);
    const fee = money(
      db.value(`select consultation_fee_new from org.practitioners where id = :'id'`, { id: doctor.id }),
    );
    const priceOf = (code) =>
      money(
        db.value(
          `select coalesce((select p.price from billing.tariff_prices p where p.service_item_id = s.id
             and p.tariff_plan_id = :'plan' and not p.is_deleted order by p.effective_from desc limit 1), s.base_price)
           from org.service_items s where s.code = :'code'`,
          { code, plan: bill.tariff_plan_id },
        ),
      );
    const line = (code) => lines.find((l) => l.service_code === code);
    expect(money(line('CONS-NEW').unit_price), "the consultation is charged at the doctor's fee").toBe(fee);
    expect(line('CONS-NEW').practitioner_id).toBe(doctor.id);
    expect(money(line('REG-NEW').unit_price), 'the registration is charged at the tariff').toBe(priceOf('REG-NEW'));
    expect(money(line('LAB-CRP').unit_price), 'the test is charged at the tariff').toBe(priceOf('LAB-CRP'));
    for (const l of lines) {
      expect(Number(l.quantity)).toBe(1);
      expect(money(l.net_amount), `${l.service_code}: net is rate less discount plus tax`).toBe(
        money(
          Number(l.gross_amount) -
            Number(l.line_discount_amount) -
            Number(l.bill_discount_share) +
            Number(l.tax_amount),
        ),
      );
    }
    const gross = lines.reduce((sum, l) => sum + Number(l.gross_amount), 0);
    const tax = lines.reduce((sum, l) => sum + Number(l.tax_amount), 0);
    expect(money(bill.gross_amount)).toBe(money(gross));
    expect(money(bill.tax_amount), 'healthcare services are exempt from GST').toBe(money(tax));
    expect(money(bill.net_amount), 'total = lines - discounts + tax').toBe(
      money(gross - Number(bill.discount_amount) + Number(bill.tax_amount) + Number(bill.round_off_amount)),
    );
    expect(money(bill.net_amount)).toBe(money(fee + priceOf('REG-NEW') + priceOf('LAB-CRP')));
    expect(money(bill.patient_amount), 'a self-paying patient pays all of it').toBe(money(bill.net_amount));
    expect(money(bill.due_amount)).toBe(money(bill.net_amount));
    await expect(collect).toContainText(bill.bill_number);

    // Cash, the whole amount.
    const receiptPrint = await capturePrint(counter, () =>
      collect.getByRole('button', { name: new RegExp(`^Collect ₹`) }).click(),
    );
    await expect(counter.getByRole('dialog', { name: 'Payment recorded' })).toBeVisible();
    bill = db.one(`select * from billing.bills where id = :'id'`, { id: bill.id });
    expect(bill.status).toBe('Paid');
    expect(money(bill.paid_amount)).toBe(money(bill.net_amount));
    expect(money(bill.due_amount)).toBe(0);
    const receipt = db.one(`select * from billing.receipts where bill_id = :'id'`, { id: bill.id });
    expect(receipt.purpose).toBe('BillPayment');
    expect(money(receipt.amount)).toBe(money(bill.net_amount));
    expect(receipt.patient_id).toBe(patient.id);
    expect(receipt.counter).toBe(
      db.value(`select counter from billing.cashier_shifts where id = :'id'`, { id: receipt.shift_id }),
    );
    const payments = db.rows(`select mode, amount from billing.receipt_payments where receipt_id = :'id'`, {
      id: receipt.id,
    });
    expect(payments.map((p) => [p.mode, money(p.amount)])).toEqual([['Cash', money(bill.net_amount)]]);
    expect(
      db.value(`select count(*) from billing.charges where visit_id = :'id' and status <> 'Billed'`, { id: visit.id }),
      'every charge of the visit is on the bill',
    ).toBe(0);

    // The receipt, as printed when the money was taken.
    await evidence('receipt.txt', receiptPrint.text);
    expect(receiptPrint.text).toContain(receipt.receipt_number);
    expect(receiptPrint.text).toContain(bill.bill_number);
    expect(receiptPrint.text).toContain(fullName);
    expect(receiptPrint.text).toContain(patient.uhid);
    expect(spaces(receiptPrint.text)).toMatch(
      new RegExp(`₹\\s?${Number(bill.net_amount).toLocaleString('en-IN')}\\.00`),
    );
    expect(receiptPrint.text).toContain('Cash');

    // The bill, as a PDF.
    await counter
      .getByRole('dialog', { name: 'Payment recorded' })
      .getByRole('button', { name: /Done|Close/ })
      .click()
      .catch(() => counter.keyboard.press('Escape'));
    const pdf = await capturePdf(counter, () =>
      counter.getByRole('button', { name: 'Download the A4 bill as a PDF' }).click(),
    );
    await evidence('bill.txt', pdf.text);
    expect(pdf.buffer.subarray(0, 5).toString()).toBe('%PDF-');
    for (const text of [
      bill.bill_number,
      fullName,
      patient.uhid,
      'Registration fee',
      'Consultation',
      'C-reactive protein',
    ]) {
      expect(pdf.text, `the bill PDF carries "${text}"`).toContain(text);
    }
    for (const l of lines) {
      expect(pdf.text, `the bill PDF carries the amount of ${l.service_code}`).toContain(
        Number(l.net_amount).toLocaleString('en-IN', { minimumFractionDigits: 2 }),
      );
    }
    expect(pdf.text).toContain(Number(bill.net_amount).toLocaleString('en-IN', { minimumFractionDigits: 2 }));

    const audit = db.audit({ since: sinceMinus }).filter((e) => e.user_name === 'billing');
    await evidence(
      'audit-billing.json',
      audit.filter((e) => [bill.id, receipt.id].includes(e.entity_id)),
    );
    for (const [action, entityId] of [
      ['Bill.create', bill.id],
      ['Bill.update', bill.id],
      ['Receipt.create', receipt.id],
    ]) {
      expect(
        audit.some((e) => e.action === action && e.entity_id === entityId),
        `the billing audit event ${action}`,
      ).toBe(true);
    }
    const receiptMessages = db
      .outbox({ since: sinceMinus })
      .filter((m) => m.payload.templateKey === 'bill.receipt' && m.payload.to === e164(phone));
    expect(receiptMessages.length, 'the receipt is queued for the patient').toBeGreaterThanOrEqual(1);
  });

  // ---------------------------------------------------------------------------------------------------------------
  const lab = await staff('lab');

  await test.step('e. lab collects the sample, receives it and enters the result; the pathologist verifies and releases it (LIS-02, LIS-07)', async () => {
    await lab.goto('/lab/collection');
    const find = lab.getByRole('textbox', { name: 'Find patient or order' });
    await find.fill(patient.uhid);
    await find.press('Enter');
    const collectDialog = lab.getByRole('dialog', { name: /^Collect samples/ });
    await expect(collectDialog).toBeVisible();
    await collectDialog.getByRole('button', { name: 'Collect and print labels' }).click();
    await expect(lab.getByRole('dialog', { name: 'Samples collected' })).toBeVisible();

    const labOrder = db.one(`select * from diagnostics.lab_orders where patient_id = :'id'`, { id: patient.id });
    expect(labOrder.visit_id).toBe(visit.id);
    expect(labOrder.patient_class).toBe('OutPatient');
    expect(labOrder.source_order_number).toBe(order_number(db, encounter.id));
    const sample = db.one(`select * from diagnostics.lab_samples where lab_order_id = :'id'`, { id: labOrder.id });
    expect(sample.collected_at, 'the sample is collected').toBeTruthy();
    expect(sample.collected_by).toBe(db.one(`select id from identity.users where user_name = 'lab'`).id);
    expect(sample.status).toBe('Collected');
    tubeBarcode = sample.barcode;
    await lab
      .getByRole('dialog', { name: 'Samples collected' })
      .getByRole('button', { name: /Done|Close/ })
      .click();

    // Received in the lab by scanning the tube.
    await lab.goto('/lab/receive');
    const scan = lab.getByRole('textbox', { name: 'Scan to receive' });
    await scan.fill(tubeBarcode);
    await scan.press('Enter');
    await expect(lab.getByRole('log', { name: 'Scanned samples' })).toContainText(tubeBarcode);
    await expect
      .poll(() => db.value(`select status from diagnostics.lab_samples where id = :'id'`, { id: sample.id }))
      .toBe('Received');
    const received = db.one(`select * from diagnostics.lab_samples where id = :'id'`, { id: sample.id });
    expect(received.status).toBe('Received');
    expect(received.received_at).toBeTruthy();
    expect(received.received_by).toBe(db.one(`select id from identity.users where user_name = 'lab'`).id);

    // The result is entered on the sheet.
    await lab.goto(`/lab/worklist?sampleId=${sample.id}`);
    await lab.getByRole('textbox', { name: /result in mg\/L$/ }).fill('3.2');
    await lab.getByRole('button', { name: 'Save results' }).click();
    await expect
      .poll(() => db.value(`select status from diagnostics.lab_results where sample_id = :'id'`, { id: sample.id }))
      .toBe('Entered');
    const entered = db.one(`select * from diagnostics.lab_results where sample_id = :'id'`, { id: sample.id });
    expect(entered.test_code).toBe('LAB-CRP');
    expect(Number(entered.numeric_value)).toBe(3.2);
    expect(entered.unit).toBe('mg/L');
    expect(entered.entered_by).toBe(db.one(`select id from identity.users where user_name = 'lab'`).id);
    expect(entered.verified_by).toBeNull();

    // The pathologist verifies and releases it.
    const pathologist = await staff('pathologist');
    await pathologist.goto(`/lab/worklist?sampleId=${sample.id}`);
    await pathologist.getByRole('checkbox', { name: /for verification$/ }).check();
    await pathologist.getByRole('button', { name: /^Verify and release/ }).click();
    await expect
      .poll(() =>
        db.value(`select status from diagnostics.lab_reports where lab_order_id = :'id'`, { id: labOrder.id }),
      )
      .toBe('Released');
    const pathologistId = db.one(`select id from identity.users where user_name = 'pathologist'`).id;
    const verified = db.one(`select * from diagnostics.lab_results where sample_id = :'id'`, { id: sample.id });
    expect(verified.status).toBe('Verified');
    expect(verified.verified_by, 'verified by the pathologist, not by the technician who entered it').toBe(
      pathologistId,
    );
    expect(verified.verified_by).not.toBe(verified.entered_by);
    report = db.one(`select * from diagnostics.lab_reports where lab_order_id = :'id'`, { id: labOrder.id });
    expect(report.released_by).toBe(pathologistId);
    expect(report.is_partial).toBe(false);
    expect(report.verification_code).toBeTruthy();
    expect(db.value(`select status from diagnostics.lab_orders where id = :'id'`, { id: labOrder.id })).toBe(
      'Completed',
    );
    const item = db.one(`select status, released_by from diagnostics.lab_order_items where lab_order_id = :'id'`, {
      id: labOrder.id,
    });
    expect(item.status).toBe('Released');
    expect(item.released_by).toBe(pathologistId);
    expect(
      db.value(`select status from clinical.clinical_orders where encounter_id = :'id'`, { id: encounter.id }),
    ).toBe('Completed');

    // The report as a PDF (LIS-07).
    await pathologist.goto(`/lab/reports/${report.id}`);
    const pdf = await capturePdf(pathologist, () => pathologist.getByRole('button', { name: 'Download PDF' }).click());
    await evidence('lab-report.txt', pdf.text);
    expect(pdf.buffer.subarray(0, 5).toString()).toBe('%PDF-');
    for (const text of [
      fullName,
      patient.uhid,
      report.report_number,
      'C-reactive protein',
      '3.2',
      'mg/L',
      'Up to 5.0',
      'Dr. Shalini Rao',
      report.verification_code,
    ]) {
      expect(pdf.text, `the lab report PDF carries "${text}"`).toContain(text);
    }
    const decoded = decodePdfQr(pdf.buffer);
    await evidence('lab-report-qr.txt', decoded.join('\n'));
    expect(decoded, 'the report carries a QR code that opens its verification page').toContain(
      `${instance.portal}/portal/verify/lab/${report.verification_code}`,
    );
    const printed = await capturePrint(pathologist, () => pathologist.getByRole('button', { name: 'Print' }).click());
    expect(printed.text).toContain('3.2');
    expect(printed.text).toContain(patient.uhid);

    const checker = await pathologist.context().newPage();
    await checker.goto(`${instance.portal}/portal/verify/lab/${report.verification_code}`);
    await expect(checker.getByText('Genuine document')).toBeVisible();
    await checker.close();

    const audit = db.audit({ since: sinceMinus });
    await evidence(
      'audit-lab.json',
      audit.filter((e) => ['lab', 'pathologist'].includes(e.user_name) && e.entity_type?.startsWith('Lab')),
    );
    expect(
      audit.some((e) => e.user_name === 'lab' && e.action === 'LabSample.update' && e.entity_id === sample.id),
    ).toBe(true);
    expect(audit.some((e) => e.user_name === 'lab' && e.action === 'LabResult.create')).toBe(true);
    expect(
      audit.some((e) => e.user_name === 'pathologist' && e.action === 'LabReport.update' && e.entity_id === report.id),
    ).toBe(true);
    expect(audit.some((e) => e.user_name === 'pathologist' && e.action === 'LabResult.update')).toBe(true);
  });

  // ---------------------------------------------------------------------------------------------------------------
  const pharmacy = await staff('pharmacist');

  await test.step('f. the pharmacist dispenses the prescription (PH-01, PH-02)', async () => {
    const store = db.one(`select id from supplychain.stores where code = 'OPPH'`);
    const drug = db.one(`select drug_item_id from clinical.prescription_items where prescription_id = :'id'`, {
      id: prescription.id,
    }).drug_item_id;
    const stock = () =>
      db.rows(
        `select id, batch_number, expiry_date, quantity_on_hand, quantity_reserved, mrp from supplychain.stock_batches
         where item_id = :'drug' and store_id = :'store' and not is_deleted order by expiry_date`,
        { drug, store: store.id },
      );
    const before = stock();
    const courseEnds = istDate(new Date((await clock.now()).getTime() + 3 * 86_400_000));
    // FEFO: the batch that expires first is drawn first, and the next one takes what it cannot give.
    const expected = new Map();
    let toGive = 9;
    for (const b of before.filter((x) => x.expiry_date >= courseEnds)) {
      const take = Math.min(toGive, Number(b.quantity_on_hand) - Number(b.quantity_reserved));
      if (take > 0) expected.set(b.id, take);
      toGive -= Math.max(take, 0);
    }
    expect(toGive, 'the stock covers the prescription').toBe(0);
    const fefo = before.find((b) => expected.has(b.id));

    await pharmacy.goto('/pharmacy/queue');
    await pharmacy.getByRole('searchbox', { name: 'Search the queue' }).fill(prescription.prescription_number);
    // The search reaches the address 300 ms after the typing, and a row clicked before then is lost: the search's own
    // navigation replaces the click's (docs/reviews/FIXES-2026-12-05.md, "Findings outside the twelve"). A person sees
    // the list settle before choosing a row; the journey waits for the search to apply.
    await expect(pharmacy).toHaveURL(/[?&]q=/);
    await pharmacy.getByRole('row').filter({ hasText: patient.uhid }).click();
    await expect(pharmacy.getByRole('table', { name: 'Prescription lines' })).toContainText(
      'Paracetamol 500 mg Tablet',
    );
    await pharmacy
      .getByRole('textbox', { name: 'Advice given to the patient' })
      .fill('One tablet three times a day after food, for three days.');
    const invoice = await capturePrint(pharmacy, () =>
      pharmacy.getByRole('button', { name: /^Dispense and bill/ }).click(),
    );
    await expect(pharmacy.getByRole('dialog', { name: 'Dispensed' })).toBeVisible();

    sale = db.one(`select * from pharmacy.sales where prescription_id = :'id'`, { id: prescription.id });
    expect(sale.status).toBe('Paid');
    expect(sale.patient_id).toBe(patient.id);
    expect(sale.store_id).toBe(store.id);
    expect(sale.prescription_number).toBe(prescription.prescription_number);
    expect(sale.prescriber_name).toBe(doctor.display_name);
    expect(sale.sold_by_user_id).toBe(db.one(`select id from identity.users where user_name = 'pharmacist'`).id);
    expect(sale.counselling_notes).toBe('One tablet three times a day after food, for three days.');
    const sold = db.rows(`select * from pharmacy.sale_items where pharmacy_sale_id = :'id'`, { id: sale.id });
    expect(
      new Map(sold.map((i) => [i.batch_id, Number(i.quantity)])),
      'FEFO: the batches that expire first are drawn first',
    ).toEqual(expected);
    expect(sold.reduce((n, i) => n + Number(i.quantity), 0)).toBe(9);
    expect(money(sold.reduce((n, i) => n + Number(i.net_amount), 0))).toBe(money(9 * Number(fefo.mrp)));
    for (const i of sold) {
      expect(money(Number(i.taxable_amount) + Number(i.cgst_amount) + Number(i.sgst_amount))).toBe(money(i.net_amount));
    }
    expect(money(sale.net_amount)).toBe(money(sold[0].net_amount));
    expect(money(sale.paid_amount)).toBe(money(sale.net_amount));
    expect(money(sale.due_amount)).toBe(0);
    expect(money(sale.net_amount)).toBe(money(sold.reduce((n, i) => n + Number(i.net_amount), 0)));

    // The stock of the batch is down by what was sold, and no other batch moved.
    const after = stock();
    for (const b of before) {
      const now = after.find((a) => a.id === b.id);
      expect(Number(now.quantity_on_hand), `batch ${b.batch_number}`).toBe(
        Number(b.quantity_on_hand) - (expected.get(b.id) ?? 0),
      );
    }
    const ledger = db.rows(
      `select batch_id, movement_type, quantity, reference_number from supplychain.stock_ledger
       where reference_id = :'id'`,
      { id: sale.id },
    );
    await evidence('stock-ledger.json', ledger);
    expect(new Map(ledger.map((l) => [l.batch_id, Math.abs(Number(l.quantity))]))).toEqual(expected);
    expect(
      db.value(`select status from pharmacy.queue_entries where prescription_id = :'id'`, { id: prescription.id }),
    ).toBe('Dispensed');

    // The invoice, as printed.
    await evidence('pharmacy-invoice.txt', invoice.text);
    for (const text of [
      sale.invoice_number,
      fullName,
      patient.uhid,
      'Paracetamol 500 mg Tablet',
      fefo.batch_number,
      'GST',
      doctor.display_name,
    ]) {
      expect(invoice.text, `the pharmacy invoice carries "${text}"`).toContain(text);
    }
    expect(invoice.text).toContain(`₹${Number(sale.net_amount).toLocaleString('en-IN', { minimumFractionDigits: 2 })}`);

    // The OP bill is not touched: the medicines are on the pharmacy's invoice, paid at its counter.
    const opBill = db.one(`select status, net_amount from billing.bills where id = :'id'`, { id: bill.id });
    expect(opBill.status).toBe('Paid');
    const audit = db.audit({ since: sinceMinus }).filter((e) => e.user_name === 'pharmacist');
    await evidence('audit-pharmacy.json', audit);
    expect(audit.length, 'the pharmacist leaves audit events').toBeGreaterThan(0);
  });

  // ---------------------------------------------------------------------------------------------------------------
  await test.step("h. the visit's state at the end, and the patient's record in the staff app", async () => {
    // No step of the visit is left (OPW-07, OPW-09). The doctor's finish left the visit open while the bill and the
    // pharmacy were; it completes by itself once nothing is outstanding, when the server's job next runs (every two
    // minutes).
    const steps = await (await api('frontoffice')).get(`/api/v1/visits/${visit.id}/journey`);
    await evidence('visit-steps.json', steps);
    expect(steps.outstanding, 'no step of the visit is outstanding').toEqual([]);
    await expect
      .poll(() => db.value(`select status from patients.visits where id = :'id'`, { id: visit.id }), {
        message: 'the visit completes by itself once no step is outstanding (OPW-07)',
        timeout: 150_000,
        intervals: [5_000],
      })
      .toBe('Completed');
    const finalVisit = db.one(`select status, completed_at from patients.visits where id = :'id'`, { id: visit.id });
    expect(finalVisit.completed_at).toBeTruthy();
    expect(db.value(`select status from patients.queue_tokens where id = :'id'`, { id: token.id })).toBe('Completed');
    expect(db.value(`select status from scheduling.appointments where id = :'id'`, { id: appointment.id })).toBe(
      'Completed',
    );

    // The patient's page: the visit's journey, every hand-off done.
    const record = await staff('doctor');
    await record.goto(`/patients/${patient.id}`);
    const journey = record.getByRole('region', { name: `Out-patient visit ${visit.visit_number}` });
    await expect(journey).toBeVisible();
    await expect(journey).toContainText('Completed');
    const stages = (await journey.getByRole('listitem').allInnerTexts()).map((t) => spaces(t));
    await evidence('journey-stages.json', stages);
    for (const stage of [
      'Checked in',
      'Called',
      'In consultation',
      'Consultation signed',
      'Investigations done',
      'Medicines dispensed',
      'Billed',
      'Paid',
      'Visit closed',
    ]) {
      const entry = stages.find((s) => s.startsWith(stage));
      expect(entry, `the journey has the stage "${stage}"`).toBeTruthy();
      expect(entry, `the stage "${stage}" is done`).toContain('Done');
    }

    // The chart: the prescription, the order and the released report are on the timeline.
    await record.goto(`/emr/patients/${patient.id}`);
    const timeline = record.getByRole('region', { name: /Dec 2026$/ });
    await expect(timeline.getByRole('button', { name: new RegExp(prescription.prescription_number) })).toBeVisible();
    await expect(timeline.getByRole('button', { name: /OP consultation/ })).toBeVisible();
    await expect(timeline.getByRole('button', { name: /C-reactive protein/ }).first()).toBeVisible();
    await expect(record.getByRole('list').filter({ hasText: 'R50.9 Fever, unspecified' }).first()).toBeVisible();
    await expect(record.getByRole('list').filter({ hasText: 'Paracetamol 500 mg Tablet' }).first()).toBeVisible();
    const reports = db.value(
      `select count(*) from diagnostics.lab_reports where patient_id = :'id' and status = 'Released'`,
      {
        id: patient.id,
      },
    );
    expect(reports).toBe(1);
  });
});

// The clinical order number the doctor's order was given, which the lab order carries as its source.
function order_number(db, encounterId) {
  return db.value(`select order_number from clinical.clinical_orders where encounter_id = :'id'`, { id: encounterId });
}
