import { capturePdf, evidence, expect, inDaytime, istDate, test } from '../../lib/fixtures.mjs';
import { ensureStaff } from '../../lib/setup.mjs';
import {
  arrangeSeenPatient,
  billAndPayApi,
  bookableDoctor,
  bookAndPayOnPortal,
  completeVisitApi,
  confirmWithUhid,
  doctorConsultApi,
  doctorOf,
  ensureTrainingGateway,
  freeSlotToday,
  registerPatientApi,
  releaseLabReportApi,
  settled,
} from './helpers.mjs';

// PP-02: the patient sees the released lab report and the signed prescription of a visit and downloads their PDFs, and
// reaches nothing of another patient's. And the journey of a portal booking through the front desk to the visit's
// documents (PMS-03, PP-02, PP-03).

test.beforeAll(async ({ api, instance }) => {
  await ensureStaff(api, ['pathologist'], instance.password);
});

test('PP-02: the patient sees a released lab report and a signed prescription, and downloads their PDFs', async ({
  api,
  patient,
  db,
  clock,
}) => {
  await inDaytime(clock);
  const { person, ids, values, consult } = await arrangeSeenPatient(api, db);
  const page = await patient(person.phone);
  await confirmWithUhid(page, person.uhid);

  await test.step('the report list shows the released lab report, and the report page shows the result', async () => {
    await page.goto('/portal/reports');
    await expect(page.getByText(`Report no. ${ids.reportNumber}`)).toBeVisible();
    await page.getByRole('link', { name: new RegExp(values[0].test.slice(0, 12).replace(/[()]/g, '.')) }).click();
    await expect(page).toHaveURL(new RegExp(`/portal/reports/lab/${ids.reportId}$`));
    await expect(page.getByText(ids.reportNumber).first()).toBeVisible();
    await expect(page.getByText(`${Number(values[0].value).toFixed(1)} mg/L`).first()).toBeVisible();
    await expect(page.getByText('Dr. Shalini Rao').first()).toBeVisible();
  });

  await test.step('the report PDF has the name, UHID, test and value, and the database agrees', async () => {
    const pdf = await capturePdf(page, () => page.getByRole('button', { name: 'Download PDF' }).click());
    await evidence('lab-report.txt', pdf.text);
    expect(pdf.buffer.subarray(0, 5).toString()).toBe('%PDF-');
    expect(pdf.text).toContain(person.fullName);
    expect(pdf.text).toContain(person.uhid);
    expect(pdf.text).toContain(ids.reportNumber);
    expect(pdf.text).toContain(consult.crp.name.slice(0, 15));
    expect(pdf.text).toContain(`${Number(values[0].value).toFixed(1)}`);
    const row = db.one(`select status, patient_id, verification_code from diagnostics.lab_reports where id = :'id'`, {
      id: ids.reportId,
    });
    expect(row.patient_id).toBe(person.id);
    expect(pdf.text).toContain(row.verification_code);
  });

  await test.step('the prescription list and page show the signed prescription', async () => {
    await page.goto('/portal/prescriptions');
    await expect(page.getByText(`Prescription no. ${ids.prescriptionNumber}`)).toBeVisible();
    await page.getByRole('link', { name: /Paracetamol/ }).click();
    await expect(page).toHaveURL(new RegExp(`/portal/prescriptions/${ids.prescriptionId}$`));
    await expect(page.getByText('Dr. Arjun Mehta, MBBS, MD (General Medicine)')).toBeVisible();
    await expect(page.getByText('After food')).toBeVisible();
    await expect(page.getByText('Valid', { exact: true })).toBeVisible();
  });

  await test.step('the prescription PDF has the name, UHID, medicine and dose', async () => {
    const pdf = await capturePdf(page, () => page.getByRole('button', { name: 'Download PDF' }).click());
    await evidence('prescription.txt', pdf.text);
    expect(pdf.buffer.subarray(0, 5).toString()).toBe('%PDF-');
    expect(pdf.text).toContain(person.fullName);
    expect(pdf.text).toContain(person.uhid);
    expect(pdf.text).toContain(ids.prescriptionNumber);
    expect(pdf.text.toLowerCase()).toContain('paracetamol');
    expect(pdf.text).toContain('1 tablet');
    expect(pdf.text).toContain('After food');
  });

  await test.step('the bill of the visit and the past appointment are there too', async () => {
    await page.goto('/portal/bills');
    const billNumber = db.value(`select bill_number from billing.bills where id = :'id'`, { id: ids.billId });
    await expect(page.getByText(billNumber).first()).toBeVisible();
    await page.goto('/portal/appointments?tab=past');
    await expect(page.getByText('Completed')).toBeVisible();
    await expect(page.getByText('Dr. Arjun Mehta')).toBeVisible();
  });

  await test.step('the hospital recorded that the patient opened the report and the prescription', async () => {
    const viewed = db.audit({ patientId: person.id, action: 'patient.accessed' });
    await evidence('viewed.json', viewed);
    const portalUser = `p91${person.phone}`;
    expect(
      viewed.some((e) => e.user_name === portalUser && e.summary.includes(ids.reportNumber)),
      'the report view',
    ).toBe(true);
    expect(
      viewed.some((e) => e.user_name === portalUser && e.summary.includes(ids.prescriptionNumber)),
      'the prescription view',
    ).toBe(true);
  });
});
test("PP-02: a patient cannot reach another patient's documents or appointments by changing an ID", async ({
  api,
  patient,
  db,
  clock,
}) => {
  await inDaytime(clock);
  const mine = await arrangeSeenPatient(api, db);
  const theirs = await arrangeSeenPatient(api, db);
  const page = await patient(mine.person.phone);
  await confirmWithUhid(page, mine.person.uhid);

  // The bearer token the portal's own calls carry: the portal's page is the only holder.
  const request = page.waitForRequest((r) => r.url().includes('/api/v1/portal/') && !!r.headers().authorization);
  await page.goto('/portal/appointments');
  const headers = { authorization: (await request).headers().authorization, 'x-hc360-client': 'web' };

  const secrets = [
    theirs.person.fullName,
    theirs.person.first,
    theirs.person.last,
    theirs.person.uhid,
    theirs.person.phone,
  ];
  const attempts = [
    ['report', `/api/v1/portal/reports/lab/${theirs.ids.reportId}`],
    ['report PDF', `/api/v1/portal/reports/lab/${theirs.ids.reportId}/pdf`],
    ['prescription', `/api/v1/portal/prescriptions/${theirs.ids.prescriptionId}`],
    ['prescription PDF', `/api/v1/portal/prescriptions/${theirs.ids.prescriptionId}/pdf`],
    ['bill', `/api/v1/portal/bills/${theirs.ids.billId}`],
    ['bill PDF', `/api/v1/portal/bills/${theirs.ids.billId}/pdf`],
    ['appointment', `/api/v1/portal/appointments/${theirs.ids.appointmentId}`],
    ['receipt', `/api/v1/portal/receipts/${theirs.ids.receiptId}`],
    ['receipt PDF', `/api/v1/portal/receipts/${theirs.ids.receiptId}/pdf`],
    ['receipts', `/api/v1/portal/receipts?patientId=${theirs.person.id}`],
    ["appointment's receipts", `/api/v1/portal/receipts?appointmentId=${theirs.ids.appointmentId}`],
  ];
  const own = [
    ['report', `/api/v1/portal/reports/lab/${mine.ids.reportId}`],
    ['prescription', `/api/v1/portal/prescriptions/${mine.ids.prescriptionId}`],
    ['appointment', `/api/v1/portal/appointments/${mine.ids.appointmentId}`],
    ['receipt', `/api/v1/portal/receipts/${mine.ids.receiptId}`],
    ["appointment's receipts", `/api/v1/portal/receipts?appointmentId=${mine.ids.appointmentId}`],
  ];

  await test.step('control: the patient reads their own documents with the same calls', async () => {
    for (const [what, path] of own) {
      const response = await page.request.get(path, { headers });
      expect(response.status(), `own ${what}`).toBe(200);
    }
  });

  await test.step("the API refuses another patient's documents with 403 or 404 and nothing of theirs in the answer", async () => {
    const results = [];
    for (const [what, path] of attempts) {
      const response = await page.request.get(path, { headers });
      const body = (await response.body()).toString('latin1');
      results.push({ what, status: response.status(), body: body.slice(0, 200) });
      expect([403, 404], `${what}: ${response.status()}`).toContain(response.status());
      for (const secret of secrets) expect(body, `${what} must not carry ${secret}`).not.toContain(secret);
    }
    await evidence('refusals.json', results);
  });

  await test.step("the portal's pages for another patient's documents show nothing of theirs", async () => {
    for (const path of [
      `/portal/reports/lab/${theirs.ids.reportId}`,
      `/portal/prescriptions/${theirs.ids.prescriptionId}`,
      `/portal/bills/${theirs.ids.billId}`,
      `/portal/appointments/${theirs.ids.appointmentId}`,
    ]) {
      await page.goto(path);
      await settled(page);
      const text = await page.locator('main').innerText();
      for (const secret of secrets) expect(text, `${path} must not show ${secret}`).not.toContain(secret);
      await expect(page.getByRole('button', { name: 'Download PDF' })).toHaveCount(0);
    }
  });

  await test.step("the lists hold none of the other patient's records", async () => {
    for (const path of ['reports', 'prescriptions', 'bills', 'appointments?tab=past']) {
      await page.goto(`/portal/${path}`);
      await settled(page);
      const text = await page.locator('main').innerText();
      for (const secret of [theirs.ids.reportNumber, theirs.ids.prescriptionNumber, theirs.person.fullName])
        expect(text, `${path} must not list ${secret}`).not.toContain(secret);
    }
  });
});

test("PP-03, PMS-03, PP-02: a patient books for today on the portal, the front office checks them in, and the visit's documents reach them", async ({
  api,
  patient,
  staff,
  db,
  clock,
}) => {
  // Online booking closes 30 minutes before a time, so the patient books a slot at least 45 minutes ahead, today.
  const started = await inDaytime(clock);
  const frontoffice = await api('frontoffice');
  const person = await registerPatientApi(frontoffice);
  await ensureTrainingGateway(api);
  const doctor = await bookableDoctor(db);
  const slot = await freeSlotToday(api, await doctorOf(db), 45);
  expect(slot, 'a free slot today, at least 45 minutes ahead').toBeTruthy();
  const today = istDate(await clock.now());
  expect(istDate(slot.startsAt)).toBe(today);
  let page;
  let booked;

  await test.step("the patient books today's slot on the portal and pays online", async () => {
    page = await patient(person.phone);
    await confirmWithUhid(page, person.uhid);
    booked = await bookAndPayOnPortal(page, db, person, doctor, slot);
    expect(['Booked', 'Confirmed']).toContain(booked.status);
  });

  await test.step('the front office finds the booking, paid, and checks the patient in from it', async () => {
    const desk = await staff('frontoffice');
    await desk.goto(`/scheduling?date=${today}&q=${person.uhid}`);
    const row = desk.getByRole('row', { name: new RegExp(person.first) });
    await expect(row).toContainText('Paid online');
    await row.getByRole('button', { name: 'Check in', exact: true }).click();
    const dialog = desk.getByRole('dialog', { name: /^Check in / });
    await dialog.getByRole('button', { name: 'Check in', exact: true }).click();
    const done = desk.getByRole('dialog', { name: 'Checked in' });
    await expect(done).toBeVisible();
    await expect(done.getByText('Token number')).toBeVisible();
  });

  let visit;
  await test.step('the check-in made a visit and a token, and the booking says so', async () => {
    const appointment = db.one(`select * from scheduling.appointments where id = :'id'`, { id: booked.id });
    expect(appointment.status).toBe('CheckedIn');
    expect(appointment.visit_id).toBeTruthy();
    visit = db.one(`select * from patients.visits where id = :'id'`, { id: appointment.visit_id });
    await evidence('visit.json', visit);
    expect(visit.patient_id).toBe(person.id);
    expect(visit.appointment_id).toBe(booked.id);
    expect(visit.practitioner_id).toBe(doctor.id);
    expect(visit.visit_date ? String(visit.visit_date).slice(0, 10) : istDate(visit.visited_at)).toBe(today);
    const token = db.one(`select * from patients.queue_tokens where visit_id = :'id'`, { id: visit.id });
    await evidence('token.json', token);
    expect(token.label).toBeTruthy();
    expect(token.status).toBe('Waiting');
    const events = db.audit({ since: started, patientId: person.id });
    await evidence('audit.json', events);
    expect(events.some((e) => e.user_name === 'frontoffice' && e.action === 'Visit.create')).toBe(true);
    expect(events.some((e) => e.user_name === 'frontoffice' && e.action === 'Appointment.update')).toBe(true);
  });

  await test.step('the portal shows the booking as checked in', async () => {
    await page.goto('/portal/appointments');
    await expect(page.getByText('Checked in')).toBeVisible();
    await expect(page.getByText('Dr. Arjun Mehta')).toBeVisible();
  });

  await test.step('the doctor sees the patient, the bill is paid, the lab reports and the visit is over', async () => {
    const checkIn = { visitId: visit.id };
    await doctorConsultApi(api, person, checkIn);
    await billAndPayApi(api, visit.id);
    await releaseLabReportApi(api, person);
    await completeVisitApi(api, db, visit.id);
  });

  await test.step("the visit's report, prescription and completed appointment reach the patient", async () => {
    await page.goto('/portal/reports');
    await expect(page.getByText(/Report no\. /)).toBeVisible();
    await page.goto('/portal/prescriptions');
    await expect(page.getByText(/Prescription no\. /)).toBeVisible();
    await page.goto('/portal/appointments?tab=past');
    await expect(page.getByText('Completed')).toBeVisible();
    const finished = db.one(`select status, completed_at from scheduling.appointments where id = :'id'`, {
      id: booked.id,
    });
    expect(finished.status).toBe('Completed');
  });
});
