// Helpers of the opd journey: random names, and what a scenario arranges through the API before its steps.

import { randomInt, randomUUID } from 'node:crypto';
import { istDate, uniquePhone } from '../../lib/fixtures.mjs';

const LETTERS = 'abcdefghijklmnopqrstuvwxyz';

/** A name no other patient has: random letters, so the duplicate check stays quiet. */
export function randomName(length) {
  let name = '';
  for (let i = 0; i < length; i++) name += LETTERS[randomInt(LETTERS.length)];
  return name[0].toUpperCase() + name.slice(1);
}

/** The IST clock time of an instant, as the staff app writes it ("9:15 am"). */
export function clockLabel(instant) {
  const parts = new Intl.DateTimeFormat('en-IN', {
    timeZone: 'Asia/Kolkata',
    hour: 'numeric',
    minute: '2-digit',
    hour12: true,
  }).format(new Date(instant));
  return parts.toLowerCase();
}

/** The practitioner the `doctor` account is, with the department. */
export async function doctorOf(db) {
  return db.one(
    `select p.id, p.display_name, p.department_id, d.name as department
     from identity.users u join org.practitioners p on p.id = u.practitioner_id
     join org.departments d on d.id = p.department_id where u.user_name = 'doctor'`,
  );
}

/** Registers a patient through the API (arranging only), with a name of its own and a fictional mobile. */
export async function registerPatientApi(frontoffice, { gender = 'Female', ageYears = 34 } = {}) {
  const first = randomName(7);
  const last = randomName(9);
  const phone = uniquePhone();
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

/**
 * The hospital's public portal address (portal.baseUrl): without it a printed prescription and a lab report carry
 * their verification code as text and no QR code. A hospital's administrators set it as every change of where patients'
 * links go is made: one asks, a second approves (arranged through the API).
 */
export async function ensurePortalAddress(api, address) {
  const admin = await api('hospitaladmin');
  const settings = await admin.get('/api/v1/admin/settings?prefix=portal.baseUrl');
  if (settings.some((s) => s.key === 'portal.baseUrl' && s.value === address)) return;
  const asked = await admin.fetch('PUT', '/api/v1/admin/settings/portal.baseUrl', {
    value: address,
    facilityId: null,
    secret: false,
    description: null,
    version: null,
    reason: 'The hospital public address, for the QR codes on prescriptions and reports',
  });
  if (asked.status() === 204) return;
  if (asked.status() !== 202) throw new Error(`portal.baseUrl: ${asked.status()} ${await asked.text()}`);
  const approval = await asked.json();
  const checker = await api('admin');
  const request = await checker.get(`/api/v1/approvals/${approval.id}`);
  await checker.post(`/api/v1/approvals/${approval.id}/approve`, { note: null, version: request.version });
}

/** The doctor sees the patient through the API (arranging only): notes, a diagnosis, a CRP, a signed prescription. */
export async function doctorConsultApi(api, patient, checkIn, { finish = true } = {}) {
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
    refillsAllowed: 0,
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
