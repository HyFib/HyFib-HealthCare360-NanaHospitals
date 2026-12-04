import { capturePrint, evidence, expect, test } from '../../lib/fixtures.mjs';
import {
  arriveInCasualty,
  emergencyDepartmentId,
  ensureAccount,
  istLocalX as istLocal,
  MRD_OFFICER,
  openCase,
  patientInCasualty,
  randomName,
  registerPatientApi,
  triageThroughApi,
  textOf,
  theDoctor,
  triageThroughScreen,
  vacantBed,
} from './helpers.mjs';

// TRACEABILITY "Emergency department: triage, ER board and MLC" and "Casualty stay on the patient pipeline"; SRS 4.4
// FO-01..06 (the MLC flag, registration, visits), EMR-01..07 (orders), OPB-02 (pending orders of a visit), WB-03 (bed
// allocation), IPB-01. The SRS has no ER-numbered requirement: each step cites the TRACEABILITY row it comes from.

test('Casualty journey: unknown patient, triage, MLC, ER orders and charges, admission to a bed', async ({
  staff,
  api,
  db,
  clock,
  instance,
}) => {
  test.setTimeout(10 * 60_000);
  const started = await clock.now();
  const first = `Unknown${randomName(4)}`;
  const last = `Male${randomName(5)}`;
  const state = {};

  await test.step('a. the front office registers an unidentified, unconscious man and checks him in to casualty (ER-REGISTER, FO-01/03)', async () => {
    const page = await staff('frontoffice');
    await page.goto('/patients/register');
    await page.getByLabel('First name').fill(first);
    await page.getByLabel('Last name / surname').fill(last);
    await page.getByRole('radio', { name: 'Male', exact: true }).check();
    await page.getByRole('radio', { name: 'Age only' }).check();
    await page.getByRole('spinbutton', { name: 'Years' }).fill('44');
    await page.getByRole('button', { name: 'Register and issue UHID' }).click();
    await page.getByRole('button', { name: 'Check in now' }).click();
    const dialog = page.getByRole('dialog', { name: /^Check in/ });
    await dialog.getByLabel('Department').selectOption({ label: 'Emergency' });
    await dialog.getByLabel('Visit type').selectOption({ label: 'Emergency' });
    await dialog.getByRole('radio', { name: 'Emergency', exact: true }).check();
    await dialog.getByLabel('Reason for visit').fill('Found unconscious on the roadside, brought by passers-by');
    await dialog.getByRole('button', { name: 'Check in and issue token' }).click();
    const done = page.getByRole('dialog', { name: 'Checked in' });
    await expect(done).toBeVisible();

    const patient = db.one(`select * from patients.patients where first_name = :'f'`, { f: first });
    state.patient = patient;
    await evidence('patient.json', patient);
    expect(patient.uhid).toBeTruthy();
    expect(patient.gender).toBe('Male');
    expect(patient.is_date_of_birth_estimated, 'only an age was known').toBe(true);
    expect(patient.phone, 'no mobile number was known').toBeNull();
    expect(new Date(patient.registered_at).getTime()).toBeGreaterThanOrEqual(started.getTime() - 5_000);
    await expect(done.getByText(patient.uhid).first()).toBeVisible();

    const visit = db.one(`select * from patients.visits where patient_id = :'p'`, { p: patient.id });
    state.visit = visit;
    await evidence('visit.json', visit);
    expect(visit.type).toBe('Emergency');
    expect(visit.department_id).toBe(emergencyDepartmentId(db));
    expect(visit.chief_complaint).toContain('unconscious');
    const token = db.one(`select * from patients.queue_tokens where visit_id = :'v'`, { v: visit.id });
    expect(token.priority).toBe('Emergency');

    // The case is on the ER board at once, untriaged, with the arrival time.
    const erCase = db.one(`select * from clinical.emergency_cases where patient_id = :'p'`, { p: patient.id });
    state.erCase = erCase;
    await evidence('emergency-case.json', erCase);
    expect(erCase.visit_id).toBe(visit.id);
    expect(erCase.level).toBeNull();
    expect(erCase.disposition).toBeNull();
    const arrived = new Date(erCase.arrived_at).getTime();
    expect(arrived).toBeGreaterThanOrEqual(started.getTime() - 5_000);
    expect(arrived).toBeLessThanOrEqual((await clock.now()).getTime() + 2_000);

    const audit = db.audit({ since: started, patientId: patient.id });
    await evidence('audit-registration.json', audit);
    expect(audit.some((e) => e.user_name === 'frontoffice' && e.action === 'Patient.create')).toBe(true);
    expect(audit.some((e) => e.user_name === 'frontoffice' && e.action === 'Visit.create')).toBe(true);
    expect(audit.some((e) => e.user_name === 'frontoffice' && e.action === 'EmergencyCase.create')).toBe(true);

    // The nurse sees him on the board, not yet triaged.
    const nurse = await staff('nurse');
    await nurse.goto('/emergency');
    const row = nurse.getByRole('row').filter({ hasText: patient.uhid });
    await expect(row).toContainText('Not triaged');
    state.nurse = nurse;
  });

  await test.step('b. the nurse triages him (ESI, vitals); the board orders by acuity and shows level, colour and waiting time (ER-TRIAGE)', async () => {
    const nurse = state.nurse;
    // A walk-in with a sprained ankle, triaged earlier through the API (arranging only), is to sit below him.
    const frontOffice = await api('frontoffice');
    const minor = await registerPatientApi(frontOffice, { ageYears: 25 });
    await arriveInCasualty(frontOffice, db, minor.id, 'Twisted ankle');
    const minorCase = db.one(`select id from clinical.emergency_cases where patient_id = :'p'`, { p: minor.id });
    const nurseApi = await api('nurse');
    await triageThroughApi(nurseApi, minorCase.id, {
      chiefComplaint: 'Twisted ankle',
      expectedResources: 1,
      pulse: 80,
      respiratoryRate: 16,
      spO2: 99,
      systolicBp: 120,
      diastolicBp: 78,
      temperatureCelsius: 36.8,
      gcs: 15,
      painScore: 3,
    });
    state.minor = minor;

    const dialog = await openCase(nurse, state.patient.uhid);
    await triageThroughScreen(dialog, {
      complaint: 'Unconscious after a road accident, head injury',
      resources: 'Many',
      vitals: { pulse: 124, rr: 10, spo2: 91, sbp: 96, dbp: 60, temp: 36.4, gcs: 6, pain: 0 },
    });
    await expect(nurse.getByText('Triaged', { exact: true })).toBeVisible();

    const triage = db.one(`select * from clinical.esi_triages where case_id = :'c'`, { c: state.erCase.id });
    await evidence('triage.json', triage);
    expect(triage.assessed_by_name).toMatch(/Priya|nurse/i);
    expect(triage.gcs).toBe(6);
    expect(triage.pulse).toBe(124);
    expect(triage.sp_o2).toBe(91);
    expect(triage.systolic_bp).toBe(96);
    expect(triage.computed_level, 'a GCS of 8 or less is unresponsive: ESI 1 (docs/modules/clinical.md, Triage)').toBe(
      1,
    );
    expect(triage.level).toBe(1);
    const triaged = db.one(`select level, triaged_at from clinical.emergency_cases where id = :'c'`, {
      c: state.erCase.id,
    });
    expect(triaged.level).toBe(1);
    expect(triaged.triaged_at).toBeTruthy();
    // The triage vitals are on the patient's chart.
    const vitals = db.one(`select * from clinical.vital_signs where patient_id = :'p'`, { p: state.patient.id });
    expect([vitals.pulse, vitals.gcs, vitals.sp_o2]).toEqual([124, 6, 91]);
    const audit = db.audit({ since: started, patientId: state.patient.id });
    expect(audit.some((e) => e.user_name === 'nurse' && e.action === 'EmergencyCase.update')).toBe(true);
    expect(audit.some((e) => e.user_name === 'nurse' && e.action === 'VitalSigns.create')).toBe(true);

    // The board: both patients, the more urgent first, each with its ESI level, tone and the time in the department.
    await nurse.keyboard.press('Escape');
    await nurse.goto('/emergency');
    const rows = nurse.getByRole('row');
    const urgent = rows.filter({ hasText: state.patient.uhid });
    const minorRow = rows.filter({ hasText: minor.uhid });
    await expect(urgent).toContainText('ESI 1');
    await expect(urgent).toContainText('Resuscitation');
    await expect(minorRow).toContainText('ESI 4');
    await expect(urgent).toContainText(/\d+ min/);
    const order = await rows.allInnerTexts();
    const iUrgent = order.findIndex((t) => t.includes(state.patient.uhid));
    const iMinor = order.findIndex((t) => t.includes(minor.uhid));
    await evidence('board-order.json', order);
    expect(iUrgent, 'ESI 1 is listed above ESI 4').toBeLessThan(iMinor);
    const tone = (locator) =>
      locator
        .locator('[class*="fui-Badge"]')
        .first()
        .evaluate((el) => globalThis.getComputedStyle(el).backgroundColor);
    const [colourUrgent, colourMinor] = [await tone(urgent), await tone(minorRow)];
    await evidence('board-colours.json', { esi1: colourUrgent, esi4: colourMinor });
    expect(colourUrgent, 'the colour tells the levels apart').not.toBe(colourMinor);
    const board = await nurseApi.get('/api/v1/emergency/board');
    const boardRow = board.rows.find((r) => r.caseId === state.erCase.id);
    expect(boardRow.level).toBe(1);
    expect(boardRow.minutesInDepartment).toBeGreaterThanOrEqual(0);
    expect(boardRow.doorToTriageMinutes).not.toBeNull();
    expect(board.rows.findIndex((r) => r.caseId === state.erCase.id)).toBeLessThan(
      board.rows.findIndex((r) => r.caseId === minorCase.id),
    );
  });

  await test.step('c. the doctor marks the case medico-legal: register number, police intimation, wound certificate and prints (ER-MLC)', async () => {
    const doctor = await staff('doctor');
    state.doctor = doctor;
    const dialog = await openCase(doctor, state.patient.uhid, 'Medico-legal');
    await dialog.getByLabel('Brought by').selectOption({ value: 'Public' });
    await dialog.getByLabel('Where it happened').fill('NH 48 near the toll plaza');
    await dialog.getByLabel('Police station').fill('Sadar Police Station');
    await dialog.getByLabel('Your council registration no.').fill('KMC 45678');
    await dialog
      .getByLabel('Injuries as examined')
      .fill('Lacerated wound 5 x 1 cm over the right parietal scalp, simple; abrasions of both knees');
    await dialog.getByRole('button', { name: 'Enter in the MLC register' }).click();
    await expect(dialog.getByText(/^MLC \S+ · identified/)).toBeVisible();

    const mlc = db.one(`select * from clinical.mlc_records where patient_id = :'p'`, { p: state.patient.id });
    state.mlc = mlc;
    await evidence('mlc-record.json', mlc);
    expect(mlc.number).toBeTruthy();
    expect(mlc.visit_id).toBe(state.visit.id);
    expect(mlc.brought_by).toBe('Public');
    expect(mlc.cause).toBe('RoadTrafficAccident');
    expect(mlc.police_station).toBe('Sadar Police Station');
    expect(mlc.injuries).toContain('parietal');
    expect(mlc.doctor_registration_number).toBe('KMC 45678');
    expect(mlc.intimated_at, 'the police are not yet told').toBeNull();
    const visit = db.one(`select is_mlc, mlc_number from patients.visits where id = :'v'`, { v: state.visit.id });
    expect(visit).toEqual({ is_mlc: true, mlc_number: mlc.number });

    // The police intimation: when, how, who received it, the GD entry.
    await dialog.getByLabel('Informed by').selectOption({ value: 'Phone' });
    await dialog.getByLabel('Received by (officer and number)').fill('SI R. Nair, No. 4512');
    await dialog.getByLabel('GD/DD entry no.').fill('GD 118/2026');
    await dialog.getByRole('button', { name: 'Police informed now' }).click();
    await expect(dialog.getByText(/police informed .* received by SI R\. Nair/)).toBeVisible();
    const told = db.one(`select * from clinical.mlc_records where id = :'id'`, { id: mlc.id });
    await evidence('mlc-intimation.json', told);
    expect(told.intimation_mode).toBe('Phone');
    expect(told.received_by).toBe('SI R. Nair, No. 4512');
    expect(told.police_entry_number).toBe('GD 118/2026');
    expect(new Date(told.intimated_at).getTime()).toBeGreaterThanOrEqual(started.getTime());

    // The intimation the server makes for the police station carries the MLC number and the patient (the screen's own
    // Print button is judged in its own test below).
    const document = await (await api('doctor')).get(`/api/v1/emergency/cases/${state.erCase.id}/mlc/document`);
    const text = textOf(document.html);
    await evidence('mlc-intimation.txt', text);
    expect(text).toContain(mlc.number);
    expect(text).toContain(state.patient.uhid);
    expect(text).toContain(first);
    expect(text).toContain('Sadar Police Station');
    expect(text).toContain('KMC 45678');
    expect(text).toContain('GD 118/2026');

    // The wound certificate: filled, saved, signed by the examining doctor, and printed.
    await dialog.getByLabel('Examined').fill(istLocal(new Date((await clock.now()).getTime() - 120_000)));
    await dialog
      .getByLabel('Marks of identification')
      .fill('Mole over the left cheek; healed scar on the right forearm');
    await dialog
      .getByLabel('Alleged history')
      .fill('Found unconscious on the road after a collision, history from bystanders.');
    await dialog.getByLabel('Site').fill('Right parietal scalp');
    await dialog.getByLabel('Size (cm)').fill('5 x 1');
    await dialog.getByLabel(/^Description/).fill('Linear laceration with clotted blood, margins irregular');
    await dialog.getByLabel('Age of injury').fill('Within six hours');
    await dialog.getByRole('button', { name: 'Save the certificate' }).click();
    await expect(dialog.getByRole('button', { name: 'Sign as the examining doctor' })).toBeVisible();
    await dialog.getByRole('button', { name: 'Sign as the examining doctor' }).click();
    await expect(dialog.getByText(/^Signed by .* It no longer changes/)).toBeVisible();
    const wound = db.one(`select * from clinical.wound_certificates where patient_id = :'p'`, { p: state.patient.id });
    await evidence('wound-certificate.json', wound);
    expect(wound.mlc_record_id).toBe(mlc.id);
    expect(wound.signed_at).toBeTruthy();
    expect(wound.doctor_registration).toBeTruthy();
    const certificate = await capturePrint(doctor, () =>
      dialog.getByRole('button', { name: 'Print the wound certificate' }).click(),
    );
    await evidence('wound-certificate.txt', certificate.text);
    expect(certificate.text).toContain(mlc.number);
    expect(certificate.text).toContain(first);
    expect(certificate.text).toContain('Right parietal scalp');
    expect(certificate.text).not.toMatch(/Draft: not signed/i);

    // Who may see it: the nurse and the front office are refused the register and the printed intimation, medical records read it.
    const nurseApi = await api('nurse');
    const frontOffice = await api('frontoffice');
    for (const who of [nurseApi, frontOffice]) {
      const register = await who.fetch('GET', '/api/v1/emergency/mlc');
      expect(register.status(), `${who.user.userName} reads the MLC register`).toBe(403);
      const document = await who.fetch('GET', `/api/v1/emergency/cases/${state.erCase.id}/mlc/document`);
      expect(document.status(), `${who.user.userName} reads the intimation`).toBe(403);
    }
    await ensureAccount(api, MRD_OFFICER, instance.password);
    const records = await staff('mrd');
    await records.goto('/emergency/mlc');
    const entry = records.getByRole('row').filter({ hasText: mlc.number });
    await expect(entry).toBeVisible();
    await expect(entry).toContainText('Sadar Police Station');
    await evidence('mlc-register-screen.txt', await records.locator('main').innerText());

    // The audit trail: who entered, who told the police, who printed what.
    const audit = db.audit({ since: started, patientId: state.patient.id });
    await evidence(
      'audit-mlc.json',
      audit.filter((e) => /Mlc|Wound|mlc|wound|accessed/i.test(e.action)),
    );
    expect(audit.some((e) => e.user_name === 'doctor' && /MlcRecord\.create/.test(e.action))).toBe(true);
    expect(audit.some((e) => e.user_name === 'doctor' && /MlcRecord\.update/.test(e.action))).toBe(true);
    expect(audit.some((e) => e.user_name === 'doctor' && /WoundCertificate\.(create|update)/.test(e.action))).toBe(
      true,
    );
  });

  await test.step('d. the doctor sees him, orders investigations and a procedure in casualty, and each posts its charge on the casualty visit (EMR-01..07, OPB-02)', async () => {
    const doctor = state.doctor;
    const dialog = await openCase(doctor, state.patient.uhid, 'Doctor');
    await dialog.getByRole('button', { name: 'I am seeing this patient' }).click();
    await expect(dialog.getByText(/seen by .* at/)).toBeVisible();
    const seen = db.one(`select doctor_seen_at, doctor_name from clinical.emergency_cases where id = :'c'`, {
      c: state.erCase.id,
    });
    expect(seen.doctor_seen_at).toBeTruthy();
    expect(seen.doctor_name).toBeTruthy();
    expect(
      db.value(`select status from patients.visits where id = :'v'`, { v: state.visit.id }),
      'seeing him starts the visit',
    ).toBe('InProgress');
    await doctor.keyboard.press('Escape');

    // The doctor opens the emergency visit's note from the worklist and orders.
    await doctor.goto('/emr');
    await doctor.getByLabel('Department').selectOption({ label: 'Emergency' });
    const row = doctor.getByRole('row').filter({ hasText: state.patient.uhid });
    await expect(row).toBeVisible();
    await row.getByRole('button', { name: /^(Start|Continue)/ }).click();
    await doctor.waitForURL(/\/emr\/encounters\//);
    const encounter = db.one(`select * from clinical.encounters where patient_id = :'p'`, { p: state.patient.id });
    state.encounter = encounter;
    await evidence('encounter.json', encounter);
    expect(encounter.type).toBe('Emergency');
    expect(encounter.visit_id).toBe(state.visit.id);

    state.note = {
      history: 'Found unconscious after a collision on the highway; no history from the patient.',
      examination: 'GCS 6, right parietal scalp laceration, pupils equal and sluggish, BP 96/60.',
      assessment: 'Head injury with depressed consciousness.',
      plan: 'CT brain, CBC, suture the scalp wound, admit for neuro observation.',
    };
    await doctor.getByLabel('History of present illness').fill(state.note.history);
    await doctor.getByLabel('Examination', { exact: true }).fill(state.note.examination);
    await doctor.getByLabel('Assessment', { exact: true }).fill(state.note.assessment);
    await doctor.getByLabel('Plan', { exact: true }).fill(state.note.plan);

    const orders = [
      { search: 'Complete blood count', option: /Complete blood count \(CBC\)/, code: 'LAB-CBC' },
      { search: 'CT brain', option: /CT brain \(plain\)/, code: 'RAD-CT-HEAD' },
      { search: 'Suturing', option: /Suturing — minor/, code: 'PROC-SUTURE' },
    ];
    for (const order of orders) {
      const box = doctor.getByRole('combobox', { name: 'Add test or procedure' });
      await box.click();
      await box.pressSequentially(order.search, { delay: 20 });
      await doctor.getByRole('listbox').getByRole('option', { name: order.option }).click();
    }
    await doctor.getByLabel('Clinical notes for the departments').fill('Head injury, unconscious: urgent');
    await doctor.getByRole('button', { name: /^Place order/ }).click();
    await expect(doctor.getByRole('region', { name: /^Order / }).first()).toBeVisible();

    await doctor.getByRole('button', { name: /^Save$/ }).click();
    await expect
      .poll(() => db.value(`select plan from clinical.encounters where id = :'id'`, { id: encounter.id }), {
        timeout: 30_000,
      })
      .toBe(state.note.plan);
    const items = db.rows(
      `select i.*, o.visit_id from clinical.clinical_order_items i join clinical.clinical_orders o on o.id = i.order_id where o.patient_id = :'p'`,
      { p: state.patient.id },
    );
    await evidence('order-items.json', items);
    expect(items).toHaveLength(3);
    expect(new Set(items.map((i) => i.visit_id))).toEqual(new Set([state.visit.id]));

    // Each service posts its charge on the casualty visit at the tariff.
    const charges = db.rows(
      `select service_code, quantity, unit_price, net_amount, status, visit_id, admission_id, bill_id, source_module
       from billing.charges where visit_id = :'v' and not is_deleted order by service_code`,
      { v: state.visit.id },
    );
    await evidence('er-charges.json', charges);
    for (const { code } of orders) {
      const charge = charges.find((c) => c.service_code === code);
      expect(charge, `${code} is charged on the casualty visit`).toBeTruthy();
      const tariff = Number(db.value(`select base_price from org.service_items where code = :'c'`, { c: code }));
      expect(Number(charge.net_amount)).toBe(tariff);
      expect(charge.status).toBe('Unbilled');
    }
    state.charges = charges;
    const audit = db.audit({ since: started, patientId: state.patient.id });
    expect(audit.some((e) => e.user_name === 'doctor' && /Order/.test(e.action))).toBe(true);
  });

  await test.step('e. he is admitted from casualty to a bed; the case closes, the stay is linked to the visit, the ER note, orders and charges stay with the patient (WB-03, IPB-01, OPB-02)', async () => {
    const doctor = state.doctor;
    const dialog = await openCase(doctor, state.patient.uhid, 'Doctor');
    await dialog.getByLabel('Disposition').selectOption({ value: 'Admitted' });
    await dialog.getByLabel('Notes').fill('Admit to the general ward for neuro observation after the head injury.');
    await dialog.getByRole('button', { name: 'Record disposition' }).click();
    await expect(doctor.getByText('Disposition recorded', { exact: true })).toBeVisible();
    const closed = db.one(`select * from clinical.emergency_cases where id = :'c'`, { c: state.erCase.id });
    await evidence('er-case-admitted.json', closed);
    expect(closed.disposition).toBe('Admitted');
    expect(closed.disposed_by_name).toBeTruthy();
    expect(closed.disposed_at).toBeTruthy();
    expect(closed.referred_to).toBeNull();
    expect(
      db.value(`select status from patients.visits where id = :'v'`, { v: state.visit.id }),
      'the emergency visit closes',
    ).toBe('Completed');
    const nurseApi = await api('nurse');
    const board = await nurseApi.get('/api/v1/emergency/board');
    expect(
      board.rows.some((r) => r.caseId === state.erCase.id),
      'he is off the ER board',
    ).toBe(false);
    const auditEr = db.audit({ since: started, patientId: state.patient.id });
    expect(
      auditEr.some(
        (e) =>
          e.user_name === 'doctor' &&
          e.action === 'EmergencyCase.update' &&
          e.occurred_at >= closed.disposed_at.slice(0, 16),
      ),
    ).toBe(true);
    await doctor.keyboard.press('Escape');

    // The admission desk admits him from the bed board, from the casualty visit.
    const bed = vacantBed(db, 'GWM');
    const consultant = await theDoctor(api, db);
    const desk = await staff('frontoffice');
    await desk.goto('/inpatient/beds');
    await desk.getByRole('button', { name: new RegExp(`^Bed ${bed.label}, vacant`, 'i') }).click();
    await desk.getByRole('button', { name: 'Admit a patient here' }).click();
    await expect(desk.getByRole('heading', { name: 'Admit patient' })).toBeVisible();
    const box = desk.getByPlaceholder('UHID, mobile number or name');
    await box.click();
    await box.pressSequentially(state.patient.uhid, { delay: 30 });
    await desk.getByRole('option', { name: new RegExp(state.patient.uhid) }).click();
    await desk.getByLabel('Came from').selectOption({ label: 'From casualty / ER' });
    await expect(desk.getByLabel('From visit')).toContainText(state.visit.visit_number);
    await desk.getByLabel('Consultant in charge').selectOption({ label: consultant.name });
    await desk.getByLabel('Provisional diagnosis').fill('Head injury with depressed consciousness');
    await desk
      .getByRole('complementary', { name: 'Admission summary' })
      .getByRole('button', { name: 'Admit patient' })
      .click();
    await expect(desk.getByRole('dialog', { name: 'Patient admitted' })).toBeVisible();

    const admission = db.one(`select * from inpatient.admissions where patient_id = :'p' and status = 'Admitted'`, {
      p: state.patient.id,
    });
    state.admission = admission;
    await evidence('admission.json', admission);
    expect(admission.source).toBe('Emergency');
    expect(admission.source_visit_id, 'the stay is linked to the casualty visit').toBe(state.visit.id);
    expect(admission.bed_id).toBe(bed.id);
    expect(admission.ward_id).toBe(bed.ward_id);
    expect(admission.consultant_practitioner_id).toBe(consultant.id);
    expect(db.value(`select status from inpatient.beds where id = :'b'`, { b: bed.id })).toBe('Occupied');
    expect(db.value(`select count(*) from billing.ip_accounts where admission_id = :'a'`, { a: admission.id })).toBe(1);

    // The bed board shows him in the bed.
    const nurse = await staff('nurse');
    await nurse.goto('/inpatient/beds');
    await expect(
      nurse.getByRole('button', { name: new RegExp(`^Bed ${bed.label}, occupied, ${first}`, 'i') }),
    ).toBeVisible();

    // The pipeline follows the casualty stay into the admission, naming the stay's number.
    const journeys = await (await api('frontoffice')).get(`/api/v1/patients/${state.patient.id}/journey`);
    await evidence('journey.json', journeys);
    expect(JSON.stringify(journeys.emergency)).toContain('Admitted');
    expect(JSON.stringify(journeys.inpatient)).toContain(admission.admission_number);

    // What was done in casualty stays with the patient: the note and the orders are on his chart.
    const chart = await staff('doctor');
    await chart.goto(`/emr/patients/${state.patient.id}`);
    for (const name of ['CT brain (plain)', 'Suturing — minor', 'Complete blood count (CBC)'])
      await expect(chart.locator('main')).toContainText(name, { timeout: 30_000 });
    await expect(chart.locator('main')).toContainText('Emergency · Emergency');
    expect(
      db.value(`select assessment from clinical.encounters where patient_id = :'p' and type = 'Emergency'`, {
        p: state.patient.id,
      }),
      'the ER note is on the chart',
    ).toBe(state.note.assessment);
    await evidence('chart.txt', await chart.locator('main').innerText());
    const orderCount = db.value(
      `select count(*) from clinical.clinical_order_items i join clinical.clinical_orders o on o.id = i.order_id where o.patient_id = :'p'`,
      { p: state.patient.id },
    );
    expect(orderCount).toBe(3);
    expect(
      db.value(`select count(*) from clinical.encounters where patient_id = :'p' and type = 'Emergency'`, {
        p: state.patient.id,
      }),
    ).toBe(1);

    // The ER charges reach a bill: the billing counter pulls them (OPB-02) and bills the casualty visit.
    const counter = await staff('billing');
    await counter.goto('/billing/op');
    const picker = counter.getByRole('combobox', { name: 'Patient' });
    await picker.click();
    await picker.pressSequentially(state.patient.uhid);
    await counter.getByRole('listbox').getByRole('option').first().click();
    const unbilled = counter.getByRole('group', { name: 'Unbilled services' });
    await expect(unbilled).toContainText('Complete blood count (CBC)');
    await expect(unbilled).toContainText('CT brain (plain)');
    await expect(unbilled).toContainText('Suturing');
    await counter.getByRole('button', { name: 'Start bill' }).click();
    await expect(counter.getByRole('table', { name: 'Services on this bill' })).toBeVisible();
    const bill = db.one(`select * from billing.bills where patient_id = :'p'`, { p: state.patient.id });
    await evidence('er-bill.json', bill);
    const lines = db.rows(
      `select service_code, net_amount from billing.bill_lines where bill_id = :'b' order by service_code`,
      { b: bill.id },
    );
    await evidence('er-bill-lines.json', lines);
    for (const code of ['LAB-CBC', 'PROC-SUTURE', 'RAD-CT-HEAD']) {
      const line = lines.find((l) => l.service_code === code);
      expect(line, `${code} is on the bill`).toBeTruthy();
      expect(Number(line.net_amount)).toBe(Number(state.charges.find((c) => c.service_code === code).net_amount));
    }
    expect(bill.visit_id).toBe(state.visit.id);
  });
});

/** A patient in casualty with an MLC entry made by the doctor (arranged through the API). */
async function patientWithMlc(api, db) {
  const patient = await patientInCasualty(api, db, {
    first: `Mlc${randomName(5)}`,
    ageYears: 33,
    complaint: 'Assault',
  });
  const erCase = db.one(`select id from clinical.emergency_cases where patient_id = :'p'`, { p: patient.id });
  const doctor = await api('doctor');
  const detail = await doctor.get(`/api/v1/emergency/cases/${erCase.id}`);
  await doctor.put(`/api/v1/emergency/cases/${erCase.id}/mlc`, {
    broughtBy: 'Police',
    broughtByName: 'HC 2231, Town Police',
    cause: 'Assault',
    incidentAt: null,
    incidentPlace: 'Market road',
    injuries: 'Contusion 4 x 3 cm over the left shoulder, simple',
    consciousOnArrival: null,
    smellOfAlcohol: null,
    policeStation: 'Town Police Station',
    doctorRegistrationNumber: 'KMC 45678',
    version: null,
    childVictim: null,
  });
  const mlc = db.one(`select number from clinical.mlc_records where patient_id = :'p'`, { p: patient.id });
  return { ...patient, caseId: erCase.id, mlcNumber: mlc.number, version: detail.version };
}

test('ER-MLC: the MLC intimation prints from the case dialog with the MLC number and the patient', async ({
  staff,
  api,
  db,
}) => {
  const patient = await patientWithMlc(api, db);
  const doctor = await staff('doctor');
  const dialog = await openCase(doctor, patient.uhid, 'Medico-legal');
  const requests = [];
  doctor.on(
    'response',
    (r) => r.url().includes('/mlc/document') && requests.push([r.status(), new URL(r.url()).pathname]),
  );
  const printed = await capturePrint(
    doctor,
    () => dialog.getByRole('button', { name: 'Print the intimation' }).click(),
    {
      timeout: 15_000,
    },
  ).finally(() => evidence('document-requests.json', requests));
  await evidence('mlc-intimation.txt', printed.text);
  expect(printed.text).toContain(patient.mlcNumber);
  expect(printed.text).toContain(patient.uhid);
  expect(printed.text).toContain(patient.first);
  expect(printed.text).toContain('Town Police Station');
});

test('ER-MLC: the MLC register prints an entry from its row', async ({ staff, api, db }) => {
  const patient = await patientWithMlc(api, db);
  const doctor = await staff('doctor');
  await doctor.goto('/emergency/mlc');
  await expect(doctor.getByRole('row').filter({ hasText: patient.mlcNumber })).toBeVisible();
  const requests = [];
  doctor.on(
    'response',
    (r) => r.url().includes('/mlc/document') && requests.push([r.status(), new URL(r.url()).pathname]),
  );
  const printed = await capturePrint(
    doctor,
    () => doctor.getByRole('button', { name: `Print MLC ${patient.mlcNumber}` }).click(),
    {
      timeout: 15_000,
    },
  ).finally(() => evidence('document-requests.json', requests));
  await evidence('mlc-register-print.txt', printed.text);
  expect(printed.text).toContain(patient.mlcNumber);
  expect(printed.text).toContain(patient.uhid);
});
