import { randomUUID } from 'node:crypto';
import { evidence, expect, instance, test, uniquePhone } from '../../lib/fixtures.mjs';
import { openConsultation, signedPrescription, uniqueName } from './helpers.mjs';

// DED-08: the same action sent twice (a double click, a second tab, a retry with the same Idempotency-Key) happens once.

/**
 * The requests `page` sends that `matches`, and how many still wait for their answer. "Only one" is judged once every
 * such request has its answer: a second request still on its way could add a second row after a count taken too early.
 */
function track(page, matches) {
  const open = new Set();
  let sent = 0;
  const done = (request) => open.delete(request);
  page.on('request', (request) => {
    if (matches(request)) {
      sent += 1;
      open.add(request);
    }
  });
  page.on('requestfinished', done);
  page.on('requestfailed', done);
  return { sent: () => sent, open: () => open.size };
}

const post = (path) => (request) => request.method() === 'POST' && path.test(new URL(request.url()).pathname);

async function rawSession(playwright, role) {
  const request = await playwright.request.newContext({ baseURL: instance.staff });
  const login = await request.post('/api/v1/auth/login', {
    data: { userName: role, password: instance.password },
    headers: { 'X-HC360-Client': 'web' },
  });
  const { accessToken } = await login.json();
  return {
    request,
    send: (method, path, data, key) =>
      request.fetch(path, {
        method,
        data,
        headers: { Authorization: `Bearer ${accessToken}`, 'X-HC360-Client': 'web', 'Idempotency-Key': key },
      }),
  };
}

test('DED-08: a double click on "Register and issue UHID" registers one patient', async ({ staff, db }) => {
  const page = await staff('frontoffice');
  const phone = uniquePhone();
  await page.goto('/patients/register');
  await page.getByLabel('First name').fill(uniqueName('Dd'));
  await page.getByLabel('Last name / surname').fill(uniqueName('Cl'));
  await page.getByRole('radio', { name: 'Female' }).check();
  await page.getByRole('radio', { name: 'Age only' }).check();
  await page.getByRole('spinbutton', { name: 'Years' }).fill('33');
  await page.getByLabel('Mobile number').fill(phone);
  const registrations = track(page, post(/^\/api\/v1\/patients$/));
  await page.getByRole('button', { name: 'Register and issue UHID' }).dblclick();
  await expect
    .poll(() => db.value(`select count(*) from patients.patients where phone = :'phone'`, { phone: `+91${phone}` }))
    .toBeGreaterThan(0);
  await expect.poll(() => registrations.open(), { timeout: 30_000 }).toBe(0);
  const rows = db.rows(`select id, uhid from patients.patients where phone = :'phone'`, { phone: `+91${phone}` });
  await evidence('patients.json', { requests: registrations.sent(), rows });
  expect(rows).toHaveLength(1);
});

test('DED-08: a retry with the same Idempotency-Key registers one patient and answers the same', async ({
  playwright,
  db,
}) => {
  const { request, send } = await rawSession(playwright, 'frontoffice');
  const phone = uniquePhone();
  const body = {
    title: null,
    firstName: uniqueName('Re'),
    lastName: uniqueName('Pl'),
    gender: 'Female',
    ageYears: 40,
    phone,
    isVip: false,
    confirmedNotDuplicate: false,
  };
  const key = randomUUID();
  const first = await send('POST', '/api/v1/patients', body, key);
  const second = await send('POST', '/api/v1/patients', body, key);
  const firstBody = await first.json();
  const secondBody = await second.json();
  await evidence('replay.json', { first: [first.status(), firstBody], second: [second.status(), secondBody] });
  expect(first.status()).toBe(201);
  expect(second.status()).toBe(first.status());
  expect(secondBody.id).toBe(firstBody.id);
  expect(db.value(`select count(*) from patients.patients where phone = :'phone'`, { phone: `+91${phone}` })).toBe(1);
  await request.dispose();
});

test('DED-08: a payment sent twice with the same Idempotency-Key collects once', async ({ api, playwright, db }) => {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const billing = await api('billing');
  const { patient, visit, encounter } = await openConsultation({ frontoffice, doctor });
  const services = await doctor.get('/api/v1/masters/lookups/services?category=Laboratory&search=LAB-FBS');
  await doctor.post('/api/v1/clinical/orders', {
    patientId: patient.id,
    encounterId: encounter.id,
    visitId: null,
    admissionId: null,
    priority: 'Routine',
    clinicalNotes: 'Routine check',
    items: [{ serviceItemId: services.find((s) => s.code === 'LAB-FBS').id, notes: null }],
    orderSetId: null,
    confirmDuplicates: false,
  });
  const draft = await billing.post('/api/v1/billing/bills', { visitId: visit.id, patientId: null, chargeIds: null });
  const bill = await billing.post(`/api/v1/billing/bills/${draft.id}/finalize`, { version: draft.version });
  const current = await billing.fetch('GET', '/api/v1/billing/shifts/current');
  if (current.status() === 204)
    await billing.post('/api/v1/billing/shifts/open', { counter: 'OP counter 1', openingFloat: 0 });
  const { request, send } = await rawSession(playwright, 'billing');
  const key = randomUUID();
  const receipt = { billId: bill.id, payments: [{ mode: 'Cash', amount: bill.dueAmount }], notes: null };
  const [a, b] = await Promise.all([
    send('POST', '/api/v1/billing/receipts', receipt, key),
    send('POST', '/api/v1/billing/receipts', receipt, key),
  ]);
  await evidence('receipts.json', { a: [a.status(), await a.text()], b: [b.status(), await b.text()] });
  expect(db.value(`select count(*) from billing.receipts where bill_id = :'b'`, { b: bill.id })).toBe(1);
  await request.dispose();
});

test('DED-08: the same prescription dispensed in two tabs is dispensed once, and the second tab is refused cleanly', async ({
  api,
  staff,
  db,
}) => {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const { patient, encounter } = await openConsultation({ frontoffice, doctor });
  await signedPrescription(doctor, { patientId: patient.id, encounterId: encounter.id }, {});
  const entry = db.value(`select id from pharmacy.queue_entries where patient_id = :'p'`, { p: patient.id });
  const one = await staff('pharmacist');
  const two = await staff('pharmacist');
  for (const page of [one, two]) {
    await page.goto(`/pharmacy/queue/${entry}`);
    await expect(page.getByRole('button', { name: /Dispense and bill/ })).toBeEnabled({ timeout: 30_000 });
  }
  const dispenses = [one, two].map((page) => track(page, post(/^\/api\/v1\/pharmacy\/queue\/[^/]+\/dispense$/)));
  await Promise.all([
    one.getByRole('button', { name: /Dispense and bill/ }).click(),
    two.getByRole('button', { name: /Dispense and bill/ }).click(),
  ]);
  // Both tabs sent their dispense, and both have their answer.
  await expect.poll(() => dispenses.map((d) => d.sent()), { timeout: 30_000 }).toEqual([1, 1]);
  await expect.poll(() => dispenses.map((d) => d.open()), { timeout: 30_000 }).toEqual([0, 0]);
  expect(db.value(`select count(*) from pharmacy.sales where patient_id = :'p'`, { p: patient.id })).toBe(1);
  // The refused tab says so in words, not with a raw error.
  const texts = [await one.locator('main').innerText(), await two.locator('main').innerText()];
  await evidence('tabs.json', texts);
  expect(texts.join(' ')).not.toMatch(/internal server error|undefined|\[object/i);
});
