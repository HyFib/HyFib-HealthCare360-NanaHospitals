import { capturePdf, capturePrint, evidence, expect, test, uniquePhone } from '../../lib/fixtures.mjs';
import { ensureStaff } from '../../lib/setup.mjs';

// The harness's own check (README.md): a member of staff signs in through the real sign-in screen and changes a
// record, and the database and the audit trail agree with what the screen said.

test('the front office registers a patient, and the database and audit trail agree', async ({ staff, db, clock }) => {
  const started = await clock.now();
  const phone = uniquePhone();
  const page = await staff('frontoffice');

  await page.goto('/patients/register');
  await page.getByLabel('First name').fill('Kavya');
  await page.getByLabel('Last name / surname').fill('Smoketest');
  await page.getByRole('radio', { name: 'Female' }).check();
  await page.getByRole('radio', { name: 'Age only' }).check();
  await page.getByRole('spinbutton', { name: 'Years' }).fill('34');
  await page.getByLabel('Mobile number').fill(phone);
  await page.getByRole('button', { name: 'Register and issue UHID' }).click();

  // The screen gives the patient's UHID once the server has registered them, once.
  await expect
    .poll(() => db.value(`select count(*) from patients.patients where phone = :'phone'`, { phone: `+91${phone}` }))
    .toBe(1);
  const patient = db.one(
    `select id, uhid, full_name, phone, created_at from patients.patients where phone = :'phone'`,
    { phone: `+91${phone}` },
  );
  await expect(page.getByText(patient.uhid).first()).toBeVisible();
  expect(patient.full_name).toContain('Kavya');

  // The UHID card the desk prints carries the number the database holds.
  const card = await capturePrint(page, () => page.getByRole('button', { name: 'Print UHID card' }).click());
  await evidence('uhid-card.html', card.html);
  expect(card.text).toContain(patient.uhid);
  expect(card.text).toContain('Kavya');

  const audit = db.audit({ since: started, patientId: patient.id });
  await evidence('patient.json', patient);
  await evidence('audit.json', audit);
  expect(audit.some((e) => e.user_name === 'frontoffice' && /create|register/i.test(e.action))).toBe(true);
});

test('a specialist the seed has no account for is made, approved and signs in', async ({ api, staff, instance }) => {
  await ensureStaff(api, ['pathologist'], instance.password);
  const page = await staff('pathologist');
  await expect(page.getByRole('navigation', { name: 'Main navigation' })).toBeVisible();
});

test("the server makes a bill's PDF and the app downloads it", async ({ api, staff, db }) => {
  // Arranged: a draft bill for the first visit the seed made.
  const visitId = db.value('select id from patients.visits order by created_at limit 1');
  const billing = await api('billing');
  const draft = await billing.post('/api/v1/billing/bills', { visitId, patientId: null, chargeIds: null });

  const page = await staff('billing');
  await page.goto(`/billing/bills/${draft.id}`);
  const uhid = db.value(
    `select p.uhid from patients.patients p join patients.visits v on v.patient_id = p.id where v.id = :'id'`,
    { id: visitId },
  );
  const pdf = await capturePdf(page, () => page.getByRole('button', { name: /as a PDF/ }).click());
  await evidence('bill.txt', pdf.text);
  expect(pdf.buffer.subarray(0, 5).toString()).toBe('%PDF-');
  expect(pdf.text).toContain(uhid);

  // The printed estimate is the same document the PDF is.
  const printed = await capturePrint(page, () => page.getByRole('button', { name: 'Print estimate' }).click());
  expect(printed.text).toContain(uhid);
});
