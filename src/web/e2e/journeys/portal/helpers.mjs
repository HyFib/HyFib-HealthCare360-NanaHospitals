// Helpers of the portal journey: patients, the training payment gateway and the doctor's free slots, arranged through
// the API (never the step under test).

import { randomInt, randomUUID } from 'node:crypto';
import { expect, istDate, uniquePhone } from '../../lib/fixtures.mjs';

const LETTERS = 'abcdefghijklmnopqrstuvwxyz';

/** A name no other patient has: random letters, so the duplicate check stays quiet. */
/**
 * Waits until a page has finished loading what it shows: no request in flight and no spinner. A check that something
 * is NOT on a page means nothing until then.
 */
export async function settled(page) {
  await page.waitForLoadState('networkidle');
  await page
    .locator('main [role="progressbar"], main [aria-busy="true"]')
    .first()
    .waitFor({ state: 'detached', timeout: 20_000 })
    .catch(() => undefined);
  await expect(page.locator('main [role="progressbar"], main [aria-busy="true"]')).toHaveCount(0);
}

export function randomName(length) {
  let name = '';
  for (let i = 0; i < length; i++) name += LETTERS[randomInt(LETTERS.length)];
  return name[0].toUpperCase() + name.slice(1);
}

/** Registers a patient at the desk through the API, with a name of its own and a fictional mobile. */
export async function registerPatientApi(
  frontoffice,
  { gender = 'Female', ageYears = 34, phone = uniquePhone() } = {},
) {
  const first = randomName(7);
  const last = randomName(9);
  const created = await frontoffice.post('/api/v1/patients', {
    title: null,
    firstName: first,
    middleName: null,
    lastName: last,
    gender,
    dateOfBirth: null,
    ageYears,
    ageMonths: null,
    phone,
    alternatePhone: null,
    email: null,
    address: null,
    bloodGroup: null,
    maritalStatus: null,
    guardianName: null,
    guardianRelation: null,
    emergencyContactName: null,
    emergencyContactPhone: null,
    emergencyContactRelation: null,
    occupation: null,
    religion: null,
    nationality: null,
    preferredLanguage: null,
    category: null,
    abhaNumber: null,
    abhaAddress: null,
    aadhaarNumber: null,
    photoFileId: null,
    isVip: false,
    notes: null,
    confirmedNotDuplicate: false,
  });
  return { id: created.id, uhid: created.uhid, first, last, fullName: `${first} ${last}`, phone };
}

/**
 * Makes the training gateway the facility's payment gateway, as a hospital would: the system administrator asks (a
 * change to where money goes waits for a second administrator), the hospital administrator approves.
 */
export async function ensureTrainingGateway(api) {
  const admin = await api('admin');
  const settings = await admin.get('/api/v1/admin/settings?prefix=integrations.payment');
  const current = settings.find((s) => s.key === 'integrations.payment' && s.facilityId === null);
  if (current?.value?.provider === 'simulator' && current.value.enabled) return;
  const asked = await admin.fetch('PUT', '/api/v1/admin/settings/integrations.payment', {
    value: { enabled: true, provider: 'simulator', simulatorSettlementDays: 0 },
    facilityId: null,
    secret: false,
    description: null,
    version: current?.version ?? null,
    reason: 'Training gateway for the portal journeys',
  });
  if (asked.status() === 204) return;
  if (asked.status() !== 202) throw new Error(`integrations.payment: ${asked.status()} ${await asked.text()}`);
  const approval = await asked.json();
  const checker = await api('hospitaladmin');
  const request = await checker.get(`/api/v1/approvals/${approval.id}`);
  await checker.post(`/api/v1/approvals/${approval.id}/approve`, { note: null, version: request.version });
}

/** A practitioner who takes online bookings (the first the portal's own list gives), with the department. */
export async function bookableDoctor(db) {
  return db.one(
    `select p.id, p.display_name, p.department_id, d.name as department
     from identity.users u join org.practitioners p on p.id = u.practitioner_id
     join org.departments d on d.id = p.department_id where u.user_name = 'doctor'`,
  );
}

/**
 * The practitioner's free in-person slots at least `lead` hours ahead (online booking closes 30 minutes before a time)
 * within the next ten days, earliest first.
 */
export async function futureSlots(api, doctorId, { lead = 3, skip = 0 } = {}) {
  const frontoffice = await api('frontoffice');
  const from = istDate(new Date());
  const to = istDate(new Date(Date.now() + 10 * 86400_000));
  const availability = await frontoffice.get(
    `/api/v1/scheduling/slots?practitionerId=${doctorId}&mode=InPerson&includeFull=false&from=${from}&to=${to}`,
  );
  const earliest = Date.now() + lead * 3600_000;
  return availability
    .flatMap((a) => a.slots)
    .filter((s) => s.available > 0 && new Date(s.startsAt).getTime() > earliest)
    .sort((a, b) => new Date(a.startsAt) - new Date(b.startsAt))
    .slice(skip);
}

export const newKey = () => randomUUID();

/** The "Confirm your details" step the portal asks of a number nobody has verified yet: the patient gives their UHID. */
export async function confirmWithUhid(page, uhid) {
  await page.getByRole('heading', { name: 'Confirm your details' }).waitFor();
  await page.getByRole('radio', { name: 'UHID' }).check();
  await page.getByRole('textbox').first().fill(uhid);
  await page.getByRole('button', { name: 'Confirm' }).click();
  await page.getByRole('heading', { name: 'Confirm your details' }).waitFor({ state: 'detached' });
}

/** The label of a slot's day on the portal's day strip ("Thu 10 Dec"). */
export function dayLabel(slot) {
  return new Intl.DateTimeFormat('en-GB', {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    timeZone: 'Asia/Kolkata',
  })
    .format(new Date(slot.startsAt))
    .replace(',', '');
}

/** The label of a slot's time on the portal ("10:00 am"). */
export function timeLabel(slot) {
  return new Intl.DateTimeFormat('en-IN', {
    hour: 'numeric',
    minute: '2-digit',
    hour12: true,
    timeZone: 'Asia/Kolkata',
  })
    .format(new Date(slot.startsAt))
    .toLowerCase();
}

/** Free slots on the day strip's seven days after today (the portal shows seven days at a time). */
export async function stripSlots(api, doctorId) {
  const slots = await futureSlots(api, doctorId, { lead: 3 });
  const today = istDate(new Date());
  const last = istDate(new Date(Date.now() + 6 * 86400_000));
  return slots.filter((s) => s.date > today && s.date <= last);
}

/** The portal's own path for a doctor: from "Find a doctor", by speciality, to the doctor's page. */
export async function openDoctorFromList(page, doctor) {
  await page
    .getByRole('navigation', { name: 'Main', exact: true })
    .getByRole('link', { name: 'Find a doctor' })
    .click();
  await page.getByRole('combobox', { name: 'Speciality' }).selectOption({ label: `${doctor.department} (1)` });
  await page
    .getByRole('link', { name: new RegExp(doctor.display_name) })
    .first()
    .click();
  await page.getByRole('heading', { name: doctor.display_name, level: 1 }).waitFor();
}

/** Picks the day and time on the doctor's page. */
export async function pickSlot(page, slot) {
  await page.getByRole('radio', { name: new RegExp(`^${dayLabel(slot)}`) }).click();
  await page.getByRole('radio', { name: timeLabel(slot), exact: true }).click();
}

/**
 * Books the slot with the doctor on the portal and pays online, as a patient does (arranging a paid booking for a
 * scenario that is about what happens next). Returns once the appointment row says it is paid.
 */
export async function bookAndPayOnPortal(page, db, person, doctor, slot, reason = 'Fever for two days') {
  await openDoctorFromList(page, doctor);
  await pickSlot(page, slot);
  await page.getByRole('button', { name: 'Continue' }).click();
  const sheet = page.getByRole('dialog', { name: 'Confirm your appointment' });
  await sheet.getByRole('textbox', { name: 'Reason for the visit' }).fill(reason);
  await sheet.getByRole('button', { name: 'Book appointment' }).click();
  const deadline = Date.now() + 30_000;
  while (Date.now() < deadline) {
    const row = db.one(
      `select * from scheduling.appointments where patient_id = :'id' and starts_at = :'at'::timestamptz order by created_at desc`,
      { id: person.id, at: new Date(slot.startsAt).toISOString() },
    );
    if (row?.payment_status === 'PaidOnline') return row;
    await page.waitForTimeout(300);
  }
  throw new Error('The booking was not paid online within 30 seconds.');
}

// ---- the visit, arranged through the API (as the opd journey's helpers do) ----

/** The practitioner the `doctor` account is, with the department. */
export async function doctorOf(db) {
  return db.one(
    `select p.id, p.display_name, p.department_id, d.name as department
     from identity.users u join org.practitioners p on p.id = u.practitioner_id
     join org.departments d on d.id = p.department_id where u.user_name = 'doctor'`,
  );
}

/**
 * The doctor's first free in-person slot today after `lead` minutes, on the hospital's clock: the time its answer is
 * dated with, which a test may have moved. When the seed has none left (evening, a day off), the hospital administrator
 * adds an extra OPD session for the rest of the day, as the desk would ask them to. A session cannot run past 23:59, so
 * late in the evening there may be no room for one: a test that books for today first moves the clock into the day
 * (`inDaytime`).
 */
export async function freeSlotToday(api, doctor, lead = 2) {
  const frontoffice = await api('frontoffice');
  const path = `/api/v1/scheduling/slots?practitionerId=${doctor.id}&mode=InPerson&includeFull=false`;
  const find = async () => {
    const response = await frontoffice.fetch('GET', path);
    if (!response.ok())
      throw new Error(`GET ${path} answered ${response.status()}: ${(await response.text()).slice(0, 500)}`);
    const now = new Date(response.headers().date);
    const earliest = now.getTime() + lead * 60_000;
    const slot = (await response.json())
      .flatMap((a) => a.slots)
      .filter((s) => s.available > 0 && new Date(s.startsAt).getTime() > earliest)
      .sort((a, b) => new Date(a.startsAt) - new Date(b.startsAt))[0];
    return { slot, now };
  };
  const { slot, now } = await find();
  if (slot) return slot;
  const today = istDate(now);
  const ist = new Date(now.getTime() + 330 * 60_000);
  const startMinute = Math.ceil((ist.getUTCHours() * 60 + ist.getUTCMinutes() + lead + 1) / 5) * 5;
  if (startMinute + 5 > 23 * 60 + 59) {
    throw new Error(
      `No slot ${lead} minutes ahead fits in the hospital's day: it is ${ist.toISOString().slice(11, 16)} there. ` +
        'A test that books for today moves the clock into the day first (inDaytime).',
    );
  }
  const admin = await api('hospitaladmin');
  const hh = String(Math.floor(startMinute / 60)).padStart(2, '0');
  const mm = String(startMinute % 60).padStart(2, '0');
  await admin.post('/api/v1/scheduling/exceptions', {
    practitionerId: doctor.id,
    type: 'ExtraSession',
    fromDate: today,
    toDate: today,
    startTime: `${hh}:${mm}:00`,
    endTime: '23:59:00',
    reason: 'Extra OPD session',
    allFacilities: false,
    departmentId: doctor.department_id,
    slotMinutes: 5,
    capacityPerSlot: 1,
    mode: 'InPerson',
    room: null,
    version: null,
  });
  const added = (await find()).slot;
  if (!added) throw new Error(`The extra session from ${hh}:${mm} has no free slot ${lead} minutes ahead.`);
  return added;
}

/** Books today's slot for the patient and checks them in through the API (arranging a patient who is waiting). */
export async function bookAndCheckInApi(api, db, patient, reason = 'Fever and body ache for three days') {
  const doctor = await doctorOf(db);
  const slot = await freeSlotToday(api, doctor);
  const frontoffice = await api('frontoffice');
  const appointment = await frontoffice.post('/api/v1/scheduling/appointments', {
    patientId: patient.id,
    practitionerId: doctor.id,
    startsAt: slot.startsAt,
    channel: 'Phone',
    visitType: 'New',
    isTelehealth: false,
    reason,
    notes: null,
  });
  const checkIn = await frontoffice.post(`/api/v1/scheduling/appointments/${appointment.id}/check-in`, {});
  return { appointment, checkIn, doctor, key: randomUUID() };
}

/** The doctor sees the patient through the API (arranging only): notes, a diagnosis, a CRP, a signed prescription. */
export async function doctorConsultApi(api, patient, checkIn, { finish = true, refills = 0 } = {}) {
  const doctor = await api('doctor');
  const token = await api('frontoffice')
    .then((fo) => fo.get(`/api/v1/visits/${checkIn.visitId}`))
    .then((v) => v.token);
  // The nurse takes the visit's vital signs first: without them the doctor may not start (SRS OPW-02, OPW-03).
  const nurse = await api('nurse');
  await nurse.post(`/api/v1/emr/patients/${patient.id}/vitals`, {
    visitId: checkIn.visitId,
    pulse: 84,
    systolicBp: 122,
    diastolicBp: 78,
    spO2: 98,
  });
  await doctor.post(`/api/v1/queue/${token.id}/call`, { room: null });
  const encounter = await doctor.post('/api/v1/emr/encounters', {
    patientId: patient.id,
    visitId: checkIn.visitId,
    admissionId: null,
    type: null,
    departmentId: null,
    practitionerId: null,
    templateId: null,
    chiefComplaint: null,
  });
  const crp = (await doctor.get('/api/v1/masters/lookups/services?category=Laboratory&search=LAB-CRP')).find(
    (s) => s.code === 'LAB-CRP',
  );
  await doctor.post(`/api/v1/emr/encounters/${encounter.id}/diagnoses`, {
    icdCode: 'R50.9',
    title: null,
    type: 'Provisional',
    isPrimary: true,
    onsetDate: null,
    status: 'Active',
    notes: null,
  });
  const order = await doctor.post('/api/v1/clinical/orders', {
    patientId: patient.id,
    encounterId: encounter.id,
    visitId: null,
    admissionId: null,
    priority: 'Routine',
    clinicalNotes: 'Fever for three days',
    items: [{ serviceItemId: crp.id, notes: null }],
    orderSetId: null,
    confirmDuplicates: false,
  });
  const drug = (await doctor.get('/api/v1/emr/drugs?search=Paracetamol')).find((d) => d.code === 'DRG-PCM500');
  const prescription = await doctor.post('/api/v1/clinical/prescriptions', {
    patientId: patient.id,
    encounterId: encounter.id,
    visitId: null,
    admissionId: null,
    isInpatient: false,
    practitionerId: null,
    notes: null,
    advice: 'Drink plenty of fluids and rest.',
    refillsAllowed: refills,
    items: [
      {
        drugItemId: drug.id,
        drugName: drug.name,
        genericName: drug.genericName,
        strength: drug.strength,
        dosageForm: drug.dosageForm,
        route: 'Oral',
        dose: '1 tablet',
        frequency: 'TDS',
        customFrequency: null,
        dosesPerDay: null,
        durationDays: 3,
        quantity: null,
        instructions: 'After food',
        isControlledDrug: drug.isControlled,
        controlledSchedule: drug.controlledSchedule,
      },
    ],
  });
  await doctor.post(`/api/v1/clinical/prescriptions/${prescription.id}/check`);
  const signed = await doctor.post(`/api/v1/clinical/prescriptions/${prescription.id}/sign`, {
    overrideReason: null,
    acknowledgeWarnings: false,
    confirmControlledDrugs: false,
    version: prescription.version,
  });
  await doctor.post(`/api/v1/emr/encounters/${encounter.id}/sign`, { version: encounter.version });
  if (finish) await doctor.post(`/api/v1/queue/${token.id}/complete`);
  return { encounter, order, prescription: signed.prescription, crp, drug, tokenId: token.id };
}

/** The visit's OP bill is made, finalised and paid in cash through the API (arranging only). */
export async function billAndPayApi(api, visitId) {
  const billing = await api('billing');
  const draft = await billing.post('/api/v1/billing/bills', { visitId, patientId: null, chargeIds: null });
  const bill = await billing.post(`/api/v1/billing/bills/${draft.id}/finalize`, { version: draft.version });
  const shift = await billing.fetch('GET', '/api/v1/billing/shifts/current');
  if (shift.status() === 204)
    await billing.post('/api/v1/billing/shifts/open', { counter: 'OP counter 1', openingFloat: 0 });
  await billing.post('/api/v1/billing/receipts', {
    billId: bill.id,
    payments: [
      {
        mode: 'Cash',
        amount: bill.dueAmount,
        reference: null,
        cardLast4: null,
        cardNetwork: null,
        chequeNumber: null,
        chequeBank: null,
        chequeDate: null,
      },
    ],
    notes: null,
  });
  return bill;
}

/** The numeric or text value the story gives a result line: a normal one, from the interval or the first normal option. */
function valueFor(line) {
  if (line.resultType === 'Options' && line.options?.length) return line.options[0];
  if (line.resultType !== 'Numeric') return 'Within normal limits';
  const numbers = [...(line.referenceText ?? '').replace(/,/g, '').matchAll(/\d+(?:\.\d+)?/g)].map((m) => Number(m[0]));
  if (numbers.length >= 2) return ((numbers[0] + numbers[1]) / 2).toFixed(1);
  if (numbers.length) return (numbers[0] * 0.6).toFixed(1);
  return '1.0';
}

/**
 * The lab draws and receives the patient's samples, enters the results, and the pathologist verifies and releases them
 * (arranging only). Returns the released values.
 */
export async function releaseLabReportApi(api, patient) {
  const lab = await api('lab');
  const waiting = await lab.get(`/api/v1/lab/samples/pending-collection?search=${encodeURIComponent(patient.uhid)}`);
  const labels = [];
  for (const orderId of new Set((waiting.items ?? []).map((t) => t.labOrderId))) {
    labels.push(
      ...(await lab.post(`/api/v1/lab/orders/${orderId}/collect`, {
        sampleIds: null,
        collectedAt: null,
        collectionSite: 'OP sample collection',
      })),
    );
  }
  await lab.post('/api/v1/lab/samples/receive', { barcodes: labels.map((l) => l.barcode) });
  const tubes = [];
  const values = [];
  for (const label of labels) {
    const sheet = await lab.get(`/api/v1/lab/samples/${label.sampleId}/results`);
    const entries = sheet.lines.map((line) => ({
      resultId: line.resultId,
      value: valueFor(line),
      remarks: null,
      organism: null,
      colonyCount: null,
      susceptibilities: null,
    }));
    values.push(...sheet.lines.map((l, i) => ({ test: l.testName, value: entries[i].value })));
    const entered = await lab.post('/api/v1/lab/results', { entries });
    tubes.push(entered.map((e) => ({ resultId: e.resultId, version: e.version })));
  }
  const pathologist = await api('pathologist');
  for (const results of tubes) {
    const verify = (qcOverrideReason) =>
      pathologist.post('/api/v1/lab/results/verify', { results, qcOverrideReason, criticalCall: null, release: true });
    try {
      await verify(null);
    } catch (error) {
      if (!/qc/i.test(String(error.message))) throw error;
      await verify("Morning QC on the analyser was within limits; today's run not yet uploaded");
    }
  }
  return values;
}

/**
 * The out-patient visit over, through the API. A visit completes only once none of its steps is outstanding (SRS
 * OPW-05, OPW-07), and the visit's prescription waits at the pharmacy until it is dispensed or closed. So the
 * pharmacist records that the patient bought the medicines outside, and the front office completes the visit at the
 * desk, which completes its appointment in the same transaction. (The OPD journey shows a visit completing by itself
 * once its steps are done.)
 */
export async function completeVisitApi(api, db, visitId) {
  const pharmacist = await api('pharmacist');
  const open = db.rows(
    `select id from pharmacy.queue_entries where visit_id = :'id' and status in ('Pending', 'PartiallyDispensed')`,
    { id: visitId },
  );
  for (const entry of open) {
    await pharmacist.post(`/api/v1/pharmacy/queue/${entry.id}/close`, {
      reason: 'The patient bought the medicines outside',
      remainder: 'BoughtOutside',
    });
  }
  const frontoffice = await api('frontoffice');
  await frontoffice.post(`/api/v1/visits/${visitId}/complete`);
}

/**
 * A patient seen at the hospital, arranged through the API: booked today, checked in, seen by the doctor (diagnosis, a
 * CRP, a signed prescription), the OP bill paid, the lab's report released by the pathologist, and the visit over
 * (`completeVisitApi`).
 */
export async function arrangeSeenPatient(api, db, { refills = 0 } = {}) {
  const frontoffice = await api('frontoffice');
  const person = await registerPatientApi(frontoffice);
  const { appointment, checkIn } = await bookAndCheckInApi(api, db, person);
  const consult = await doctorConsultApi(api, person, checkIn, { refills });
  const bill = await billAndPayApi(api, checkIn.visitId);
  const values = await releaseLabReportApi(api, person);
  await completeVisitApi(api, db, checkIn.visitId);
  const ids = {
    appointmentId: appointment.id,
    reportId: db.value(`select id from diagnostics.lab_reports where patient_id = :'id'`, { id: person.id }),
    reportNumber: db.value(`select report_number from diagnostics.lab_reports where patient_id = :'id'`, {
      id: person.id,
    }),
    prescriptionId: consult.prescription.id,
    prescriptionNumber: db.value(`select prescription_number from clinical.prescriptions where id = :'id'`, {
      id: consult.prescription.id,
    }),
    billId: bill.id,
    // The cash receipt of the bill, paid at the counter.
    receiptId: db.value(`select id from billing.receipts where bill_id = :'id'`, { id: bill.id }),
  };
  return { person, ids, values, consult, checkIn };
}

/**
 * A browser context of the portal for a scenario that signs in by hand (the `patient` fixture signs in itself): its pages
 * are kept in `kept`, so a failed test can attach their screens.
 */
export async function openPortal(browser, instance, kept) {
  const context = await browser.newContext({
    baseURL: instance.portal,
    locale: 'en-IN',
    timezoneId: instance.zone,
    viewport: { width: 1366, height: 768 },
  });
  kept.push(context);
  const page = await context.newPage();
  const verifies = [];
  page.on('response', async (response) => {
    if (response.url().endsWith('/api/v1/auth/otp/verify'))
      verifies.push({ status: response.status(), body: await response.text().catch(() => '') });
  });
  page.verifies = verifies;
  return page;
}

/** Types the mobile number on the portal's sign-in page and asks for a code; returns the challenge the server made. */
export async function askForCode(page, db, phone) {
  await page.goto('/portal/sign-in');
  const number = page.locator('input[autocomplete="tel-national"]');
  await number.fill(phone);
  const sent = page.waitForResponse((r) => r.url().endsWith('/api/v1/auth/otp/request'), { timeout: 60_000 });
  await number.press('Enter');
  const response = await sent;
  const body = await response.json().catch(() => null);
  const challenge = db.one(
    `select * from identity.auth_challenges where phone = :'phone' and kind = 'Otp' order by created_at desc limit 1`,
    { phone: `+91${phone}` },
  );
  const code = db.sentCodes('auth.otp', `+91${phone}`).at(-1)?.code;
  return { status: response.status(), body, challenge, code };
}

/** Types a code into the code box of the portal's sign-in and waits for the server's answer to it. */
export async function giveCode(page, code) {
  const before = page.verifies.length;
  await page.locator('input[autocomplete="one-time-code"]').fill(code);
  await page
    .getByRole('button', { name: /^(Verify and sign in|Checking)/ })
    .click({ trial: false, timeout: 2_000 })
    .catch(() => undefined);
  const deadline = Date.now() + 60_000;
  while (page.verifies.length === before && Date.now() < deadline) await page.waitForTimeout(100);
  if (page.verifies.length === before) throw new Error('The portal sent no answer to the code.');
  return page.verifies.at(-1);
}

/** The code with one digit different, so it is wrong. */
export function wrongCodeFor(code) {
  return `${(Number(code[0]) + 1) % 10}${code.slice(1)}`;
}
