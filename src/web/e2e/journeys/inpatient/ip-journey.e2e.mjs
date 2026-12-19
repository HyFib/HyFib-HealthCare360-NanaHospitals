import { capturePdf, capturePrint, evidence, expect, istAt, istDate, test } from '../../lib/fixtures.mjs';
import {
  bedDaysOwed,
  chargesOf,
  drugByCode,
  ensureShift,
  inr,
  money,
  registerPatient,
  serviceId,
  tariffPrice,
  signInpatientPrescription,
  theDoctor,
  vacantBed,
} from './helpers.mjs';

// SRS section 9: "admit -> bed -> charges -> discharge bill -> insurance claim". IPB-01..08 (IP billing), WB-01..06
// (ward and bed), PH-03 (IP pharmacy), EMR-01..07 (the doctor's desk).

const ADVANCE = 10000;

test('IP journey: admit, bed, advance, transfer, charges, bed days, discharge summary, discharge bill, bed freed', async ({
  api,
  staff,
  db,
  clock,
}) => {
  test.setTimeout(14 * 60_000);
  const started = await clock.now();
  const patient = await registerPatient(api);
  const doctor = await theDoctor(api, db);
  const billingApi = await api('billing');
  await ensureShift(billingApi);
  const first = vacantBed(db, 'GWM');
  const state = {};

  await test.step('a. the front office admits the patient to a vacant bed (WB-03): IP number, record, slip, wristband', async () => {
    // Reception admits without the bed board, which the IP coordinator watches (Nana, Dec 2026): Admit patient, with
    // the bed chosen, as a link from elsewhere opens it.
    const page = await staff('frontoffice');
    await page.goto(`/inpatient/admit?bedId=${first.id}`);
    await expect(page.getByRole('heading', { name: 'Admit patient' })).toBeVisible();
    const box = page.getByPlaceholder('UHID, mobile number or name');
    await box.click();
    await box.pressSequentially(patient.uhid, { delay: 30 });
    await page.getByRole('option', { name: new RegExp(patient.uhid) }).click();
    await page.getByLabel('Consultant in charge').selectOption({ label: doctor.name });
    await page.getByLabel('Provisional diagnosis').fill('Cellulitis of the left leg with fever');
    const band = await capturePrint(page, () =>
      page
        .getByRole('complementary', { name: 'Admission summary' })
        .getByRole('button', { name: 'Admit patient' })
        .click(),
    );
    await expect(page.getByRole('dialog', { name: 'Patient admitted' })).toBeVisible();

    const admission = await expect
      .poll(() =>
        db.one(`select * from inpatient.admissions where patient_id = :'p' and status = 'Admitted'`, { p: patient.id }),
      )
      .toBeTruthy()
      .then(() =>
        db.one(`select * from inpatient.admissions where patient_id = :'p' and status = 'Admitted'`, { p: patient.id }),
      );
    state.admission = admission;
    await evidence('admission-row.json', admission);
    expect(admission.admission_number).toMatch(/^[A-Z]+IP\d{8,}$/);
    expect(admission.consultant_practitioner_id).toBe(doctor.id);
    expect(admission.bed_id).toBe(first.id);
    expect(admission.ward_id).toBe(first.ward_id);
    expect(admission.provisional_diagnosis).toBe('Cellulitis of the left leg with fever');
    expect(admission.visit_id).toBeTruthy();
    expect(new Date(admission.admitted_at).getTime()).toBeGreaterThanOrEqual(started.getTime() - 5_000);
    await expect(page.getByText(admission.admission_number).first()).toBeVisible();

    // The bed is occupied by this admission, and its history opens with it.
    const bed = db.one(`select status, current_admission_id from inpatient.beds where id = :'id'`, { id: first.id });
    expect(bed).toEqual({ status: 'Occupied', current_admission_id: admission.id });
    const assignments = db.rows(
      `select bed_id, reason, from_at, to_at from inpatient.bed_assignments where admission_id = :'a' order by from_at`,
      { a: admission.id },
    );
    expect(assignments.map((r) => [r.bed_id, r.reason, r.to_at])).toEqual([[first.id, 'Admission', null]]);

    // The admission opened the in-patient account (IPB-01).
    const account = db.one(`select * from billing.ip_accounts where admission_id = :'a'`, { a: admission.id });
    state.account = account;
    expect(account.status).toBe('Open');
    expect(account.patient_id).toBe(patient.id);
    expect(Number(account.deposit_received)).toBe(0);

    // The wristband the app printed, and the admission slip from the confirmation.
    await evidence('wristband.txt', band.text);
    expect(band.text).toContain(patient.uhid);
    expect(band.text).toContain(admission.admission_number);
    expect(band.text).toContain(first.label);
    const slip = await capturePrint(page, () => page.getByRole('button', { name: 'Print slip' }).click());
    await evidence('admission-slip.txt', slip.text);
    for (const fact of [
      admission.admission_number,
      admission.admission_number.replace(/^.*IP/, ''),
      patient.fullName,
      patient.uhid,
      first.label,
      first.ward_name,
      doctor.name,
      'Cellulitis of the left leg with fever',
    ]) {
      expect(slip.text, `the admission slip carries ${fact}`).toContain(fact);
    }

    // Audit: who admitted whom.
    const audit = db.audit({ since: started, patientId: patient.id });
    await evidence('audit-admission.json', audit);
    expect(audit.some((e) => e.user_name === 'frontoffice' && e.action === 'Admission.create')).toBe(true);

    // The admission SMS (ward, bed and doctor) is queued for the patient's mobile number.
    const sms = db
      .outbox({ since: started, type: 'notify.sms' })
      .filter((m) => m.payload.templateKey === 'admission.admitted' && m.payload.to === `+91${patient.phone}`);
    expect(sms).toHaveLength(1);
  });

  await test.step('a2. the billing counter collects the advance and receipts it (IPB-01)', async () => {
    const page = await staff('billing');
    await page.goto(`/billing/ip/${state.account.id}`);
    await page.getByRole('button', { name: 'Collect advance' }).click();
    const dialog = page.getByRole('dialog', { name: 'Collect IP advance' });
    await dialog.getByLabel('Amount').fill(String(ADVANCE));
    await evidence('advance-dialog.png', await page.screenshot());
    const receiptPrint = await capturePrint(page, () => dialog.getByRole('button', { name: /^Collect/ }).click());
    await expect(page.getByRole('heading', { name: 'Advance received' })).toBeVisible();
    await page.getByRole('button', { name: 'Done' }).click();

    const receipt = db.one(`select * from billing.receipts where ip_account_id = :'a' and purpose = 'Deposit'`, {
      a: state.account.id,
    });
    state.receipt = receipt;
    await evidence('advance-receipt-row.json', receipt);
    expect(receipt).toBeTruthy();
    expect(Number(receipt.amount)).toBe(ADVANCE);
    expect(receipt.admission_id).toBe(state.admission.id);
    expect(receipt.patient_id).toBe(patient.id);
    expect(receipt.received_by_name).toMatch(/billing/i);
    const payments = db.rows(`select mode, amount from billing.receipt_payments where receipt_id = :'r'`, {
      r: receipt.id,
    });
    expect(payments.map((p) => [p.mode, Number(p.amount)])).toEqual([['Cash', ADVANCE]]);
    const account = db.one(
      `select deposit_received, deposit_adjusted, deposit_refunded from billing.ip_accounts where id = :'a'`,
      {
        a: state.account.id,
      },
    );
    expect(Number(account.deposit_received)).toBe(ADVANCE);
    // The receipt the counter printed says the same as the payment row.
    await evidence('advance-receipt.txt', receiptPrint.text);
    expect(receiptPrint.text).toContain(receipt.receipt_number);
    expect(receiptPrint.text).toContain(inr(ADVANCE));
    expect(receiptPrint.text).toContain(patient.uhid);

    const audit = db.audit({ since: started, patientId: patient.id });
    expect(audit.some((e) => e.user_name === 'billing' && /Receipt|Advance|Deposit/i.test(e.action))).toBe(true);
  });
  await test.step('b. the bed board shows the bed occupied and the ward census counts the patient; a transfer frees the first bed for housekeeping and the bed history records both (WB-02..05)', async () => {
    const nurse = await staff('nurse');
    await nurse.goto('/inpatient/beds');
    const occupiedBeds = db.value(`select count(*) from inpatient.beds where status = 'Occupied' and is_active`);
    const tile = nurse.getByRole('button', {
      name: new RegExp(`^Bed ${first.label}, occupied, ${patient.fullName}`, 'i'),
    });
    await expect(tile).toBeVisible();
    // The ward's census line and the board's total count the patient.
    const ward = db.one(
      `select count(*) filter (where status = 'Occupied') occupied, count(*) filter (where status <> 'Blocked' and status <> 'Maintenance') operational
       from inpatient.beds where ward_id = :'w' and is_active`,
      { w: first.ward_id },
    );
    await expect(nurse.getByText(`${ward.occupied}/${ward.operational} occupied`).first()).toBeVisible();
    await expect(nurse.getByText(new RegExp(`${occupiedBeds} occupied,`)).first()).toBeVisible();
    await evidence('bed-board-census.json', { occupiedBeds, ward });
    expect(Number(ward.occupied)).toBeGreaterThanOrEqual(1);

    // Transfer to a bed of the semi-private ward: the sending nurse asks, the receiving ward's in charge accepts.
    const second = vacantBed(db, 'SPW');
    await nurse.goto(`/inpatient/admissions/${state.admission.id}`);
    await nurse.getByRole('button', { name: 'Transfer', exact: true }).click();
    const dialog = nurse.getByRole('dialog', { name: /^Transfer / });
    await dialog.getByRole('radio', { name: new RegExp(`^Bed ${second.label}`) }).click();
    await dialog.getByLabel('Reason for transfer').fill("Moved to a semi-private room at the family's request");
    await dialog
      .getByLabel('Clinical summary for the receiving ward')
      .fill('Stable; afebrile; dressing and antibiotics as charted.');
    await dialog.getByRole('button', { name: new RegExp(`^Ask ${second.ward_name} to accept`) }).click();
    await expect(dialog).toBeHidden();
    const request = db.one(`select * from inpatient.transfer_requests where admission_id = :'a'`, {
      a: state.admission.id,
    });
    expect(request.status).toBe('Pending');
    expect(request.from_bed_id).toBe(first.id);
    expect(request.to_bed_id).toBe(second.id);
    expect(request.requested_by_name).toMatch(/nurse/i);

    const receiving = await staff('hospitaladmin');
    await receiving.goto('/inpatient/transfers');
    const card = receiving
      .locator('div')
      .filter({ hasText: patient.fullName })
      .filter({ has: receiving.getByRole('button', { name: 'Accept and move' }) })
      .last();
    await card.getByRole('button', { name: 'Accept and move' }).click();
    const accept = receiving.getByRole('dialog');
    if (await accept.isVisible().catch(() => false))
      await accept
        .getByRole('button', { name: /Accept|Confirm|Move/ })
        .last()
        .click();
    await expect
      .poll(() => db.value(`select status from inpatient.transfer_requests where id = :'id'`, { id: request.id }))
      .toBe('Completed');

    // The beds: the first goes for cleaning, the second is occupied by this patient.
    const beds = db.rows(`select id, status, current_admission_id from inpatient.beds where id in (:'a', :'b')`, {
      a: first.id,
      b: second.id,
    });
    const byId = Object.fromEntries(beds.map((b) => [b.id, b]));
    expect(byId[first.id]).toMatchObject({ status: 'Cleaning', current_admission_id: null });
    expect(byId[second.id]).toMatchObject({ status: 'Occupied', current_admission_id: state.admission.id });
    const task = db.one(
      `select trigger, status from inpatient.housekeeping_tasks where bed_id = :'b' and admission_id = :'a'`,
      {
        b: first.id,
        a: state.admission.id,
      },
    );
    expect(task).toEqual({ trigger: 'Transfer', status: 'Pending' });
    const history = db.rows(
      `select bed_id, reason, from_at, to_at, bed_service_item_id from inpatient.bed_assignments where admission_id = :'a' order by from_at`,
      {
        a: state.admission.id,
      },
    );
    await evidence('bed-history.json', history);
    expect(history.map((h) => [h.bed_id, h.reason, h.to_at === null])).toEqual([
      [first.id, 'Admission', false],
      [second.id, 'Transfer', true],
    ]);
    expect(history[0].to_at).toBe(history[1].from_at);
    const stay = db.one(`select ward_id, bed_id from inpatient.admissions where id = :'a'`, { a: state.admission.id });
    expect(stay).toEqual({ ward_id: second.ward_id, bed_id: second.id });
    state.second = second;

    // On screen: the history tab lists both beds, and the board shows the first as cleaning, the second occupied.
    await nurse.goto(`/inpatient/admissions/${state.admission.id}`);
    await nurse.getByRole('tab', { name: 'Bed history' }).click();
    await expect(nurse.getByText(first.label).first()).toBeVisible();
    await expect(nurse.getByText(second.label).first()).toBeVisible();
    await nurse.goto('/inpatient/beds');
    await expect(nurse.getByRole('button', { name: new RegExp(`^Bed ${first.label}, cleaning`, 'i') })).toBeVisible();
    await expect(
      nurse.getByRole('button', { name: new RegExp(`^Bed ${second.label}, occupied, ${patient.fullName}`, 'i') }),
    ).toBeVisible();
  });

  await test.step('c1. the doctor records a ward-round visit: a VISIT-DR charge at the tariff reaches the IP bill (IPB-03, EMR-01)', async () => {
    const page = await staff('doctor');
    await page.goto(`/inpatient/admissions/${state.admission.id}`);
    await page.getByRole('tab', { name: 'Consultant visits' }).click();
    await page.getByRole('button', { name: 'Record consultant visit' }).click();
    const dialog = page.getByRole('dialog', { name: 'Record consultant visit' });
    await dialog
      .getByLabel('Visit notes')
      .fill('Swelling and redness settling, afebrile for 24 hours. Dressing today.');
    await dialog.getByRole('button', { name: 'Record visit' }).click();
    await expect(dialog).toBeHidden();

    const visit = db.one(`select * from inpatient.consultant_visits where admission_id = :'a'`, {
      a: state.admission.id,
    });
    expect(visit.practitioner_id).toBe(doctor.id);
    expect(visit.charge_id).toBeTruthy();
    expect(visit.charge_error).toBeNull();
    const charge = chargesOf(db, state.admission.id).find((c) => c.service_code === 'VISIT-DR');
    await evidence('visit-charge.json', charge);
    expect(charge).toBeTruthy();
    expect(Number(charge.quantity)).toBe(1);
    expect(Number(charge.unit_price)).toBe(tariffPrice(db, 'VISIT-DR'));
    expect(Number(charge.net_amount)).toBe(tariffPrice(db, 'VISIT-DR'));
    expect(charge.practitioner_id).toBe(doctor.id);
    expect(charge.status).toBe('Unbilled');
    expect(new Date(charge.service_date).getTime()).toBeGreaterThanOrEqual(started.getTime() - 5_000);
    expect(charge.id).toBe(visit.charge_id);
  });

  await test.step('c2. a lab test and a nursing procedure the doctor orders reach the IP bill at their tariff (IPB-03, EMR-04)', async () => {
    // Arranged through the API: the doctor's order (the screen under test here is the IP bill).
    const lab = await serviceId(doctor.api, 'LAB-CBC');
    const dressing = await serviceId(doctor.api, 'PROC-DRESS');
    await doctor.api.post('/api/v1/clinical/orders', {
      patientId: patient.id,
      encounterId: null,
      visitId: state.admission.visit_id,
      admissionId: state.admission.id,
      priority: 'Routine',
      clinicalNotes: 'Cellulitis: CBC today and a dressing of the left leg',
      items: [
        { serviceItemId: lab, notes: null },
        { serviceItemId: dressing, notes: null },
      ],
      orderSetId: null,
      confirmDuplicates: true,
    });
    const charges = chargesOf(db, state.admission.id);
    await evidence('charges-after-orders.json', charges);
    for (const code of ['LAB-CBC', 'PROC-DRESS']) {
      const line = charges.filter((c) => c.service_code === code);
      expect(line, `one ${code} charge`).toHaveLength(1);
      expect(Number(line[0].quantity)).toBe(1);
      expect(Number(line[0].unit_price)).toBe(tariffPrice(db, code));
      expect(Number(line[0].net_amount)).toBe(tariffPrice(db, code));
      expect(line[0].status).toBe('Unbilled');
    }
  });

  await test.step('c3. IP pharmacy (PH-03): the doctor prescribes, the nurse raises a ward indent, the pharmacist issues; the medicine is charged to the IP account', async () => {
    const paracetamol = await drugByCode(doctor.api, 'Paracetamol 650', 'DRG-PCM650');
    const prescription = await signInpatientPrescription(
      doctor.api,
      { patientId: patient.id, admissionId: state.admission.id },
      [{ drug: paracetamol, dose: '1 tablet', frequency: 'TDS', days: 3, quantity: 9 }],
    );
    state.prescription = prescription;
    const store = db.one(`select id from supplychain.stores where code = 'IPPH'`);
    const stockBefore = Number(
      db.value(
        `select coalesce(sum(quantity_on_hand), 0) from supplychain.stock_batches where store_id = :'s' and item_id = :'i' and not is_deleted`,
        { s: store.id, i: paracetamol.id },
      ),
    );

    // The nurse raises the indent at her screen.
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
    await item.pressSequentially('Paracetamol 650', { delay: 30 });
    await nurse
      .getByRole('option', { name: /Paracetamol 650 mg Tablet/ })
      .first()
      .click();
    await raise.getByLabel(`Quantity of ${paracetamol.name}`).fill('9');
    await raise.getByRole('button', { name: /^Send indent/ }).click();
    await expect(raise).toBeHidden();

    const indent = db.one(`select * from pharmacy.ward_indents where admission_id = :'a'`, { a: state.admission.id });
    await evidence('ward-indent.json', indent);
    expect(indent).toBeTruthy();
    const indentLines = db.rows(
      `select item_id, requested_quantity from pharmacy.ward_indent_lines where ward_indent_id = :'i'`,
      { i: indent.id },
    );
    expect(indentLines.map((l) => [l.item_id, Number(l.requested_quantity)])).toEqual([[paracetamol.id, 9]]);

    // The pharmacist issues it from the IP pharmacy.
    const pharmacist = await staff('pharmacist');
    await pharmacist.goto(`/pharmacy/ward-indents/${indent.id}`);
    await pharmacist.getByRole('button', { name: /^Issue .* to the ward/ }).click();
    await expect(pharmacist.getByRole('dialog', { name: 'Issued to the ward' })).toBeVisible();

    const issue = db.one(`select * from pharmacy.ip_issues where admission_id = :'a'`, { a: state.admission.id });
    expect(issue.ward_indent_id).toBe(indent.id);
    const issued = db.rows(`select * from pharmacy.ip_issue_lines where ip_issue_id = :'i'`, { i: issue.id });
    await evidence('ip-issue-lines.json', issued);
    expect(issued).toHaveLength(1);
    expect(Number(issued[0].quantity)).toBe(9);
    const stockAfter = Number(
      db.value(
        `select coalesce(sum(quantity_on_hand), 0) from supplychain.stock_batches where store_id = :'s' and item_id = :'i' and not is_deleted`,
        { s: store.id, i: paracetamol.id },
      ),
    );
    expect(stockAfter).toBe(stockBefore - 9);

    // The IP account is charged: quantity 9 at the batch's MRP, the line total the issue's total.
    const charge = chargesOf(db, state.admission.id).find((c) => c.source_module?.startsWith('pharmacy'));
    await evidence('pharmacy-charge.json', charge);
    expect(charge, 'a pharmacy charge on the IP account').toBeTruthy();
    expect(Number(charge.quantity)).toBe(9);
    expect(Number(charge.unit_price)).toBe(Number(issued[0].unit_price));
    expect(money(charge.net_amount)).toBe(money(issue.total_amount));
    expect(money(Number(charge.unit_price) * 9)).toBeCloseTo(money(charge.gross_amount), 2);
  });

  await test.step('d. the clock passes midnight twice: one bed day and one nursing day per midnight at the tariff, never twice (IPB-03, WB-05)', async () => {
    const admittedAt = new Date(state.admission.admitted_at);
    // Just after the first midnight the patient has been in a bed at the census point once.
    await clock.moveTo(istAt(admittedAt, 1, '00:20'));
    const afterOne = bedDaysOwed(admittedAt, await clock.now());
    expect(afterOne).toHaveLength(1);
    // And a day later, 09:30: two midnights.
    await clock.moveTo(istAt(admittedAt, 2, '09:30'));
    const afterTwo = bedDaysOwed(admittedAt, await clock.now());
    expect(afterTwo).toHaveLength(2);
    const ledger = db.rows(
      `select charge_date, kind from inpatient.bed_day_charges where admission_id = :'a' and cancelled_at is null order by kind, charge_date`,
      { a: state.admission.id },
    );
    await evidence('bed-day-ledger-after-midnights.json', { afterOne, afterTwo, ledger });
    // Whatever the hourly job has posted so far, no day is charged twice.
    const keys = ledger.map((l) => `${l.kind}:${String(l.charge_date).slice(0, 10)}`);
    expect(new Set(keys).size).toBe(keys.length);
  });

  await test.step('e1. the doctor writes and signs the discharge summary: diagnosis, discharge medicines, follow-up; its PDF carries them (EMR-01)', async () => {
    const page = await staff('doctor');
    await page.goto(`/emr/patients/${patient.id}/discharge/${state.admission.id}`);
    await expect(page.getByRole('heading', { name: 'Discharge summary' })).toBeVisible();
    const summaryText = {
      diagnoses: 'Cellulitis of the left leg',
      presentingComplaints: 'Painful swelling and redness of the left leg with fever for 3 days',
      courseInHospital:
        'Treated with IV antibiotics and limb elevation. Fever settled; dressing done before discharge.',
      conditionAtDischarge: 'Stable, afebrile, walking without help',
      medications: 'Tablet Amoxicillin-Clavulanate 625 mg twice a day for 5 days',
      advice: 'Keep the leg elevated; daily dressing at the nearest clinic',
      followUpInstructions: 'Review in the OPD after a week',
    };
    const labels = {
      diagnoses: 'Final diagnosis',
      presentingComplaints: 'Presenting complaints',
      courseInHospital: 'Course in hospital',
      conditionAtDischarge: 'Condition at discharge',
      medications: 'Medicines on discharge',
      advice: 'Advice',
      followUpInstructions: 'Follow-up instructions',
    };
    for (const [key, text] of Object.entries(summaryText))
      await page.getByLabel(labels[key], { exact: true }).fill(text);
    const followUp = istDate(new Date(started.getTime() + 7 * 86_400_000));
    await page.getByLabel('Follow-up date').fill(followUp);
    await page.getByRole('button', { name: /^Save draft/ }).click();
    await expect
      .poll(() =>
        db.value(`select status from clinical.discharge_summaries where admission_id = :'a'`, {
          a: state.admission.id,
        }),
      )
      .toBe('Draft');
    await page.getByRole('button', { name: 'Sign', exact: true }).click();
    await page.getByRole('button', { name: 'Sign', exact: true }).last().click();
    await expect
      .poll(() =>
        db.value(`select status from clinical.discharge_summaries where admission_id = :'a'`, {
          a: state.admission.id,
        }),
      )
      .toBe('Signed');

    const row = db.one(`select * from clinical.discharge_summaries where admission_id = :'a'`, {
      a: state.admission.id,
    });
    await evidence('discharge-summary-row.json', row);
    expect(row.diagnoses).toBe(summaryText.diagnoses);
    expect(row.medications).toBe(summaryText.medications);
    expect(row.follow_up_instructions).toBe(summaryText.followUpInstructions);
    expect(String(row.follow_up_date).slice(0, 10)).toBe(followUp);
    expect(row.signed_by_practitioner_id).toBe(doctor.id);
    expect(row.signed_at).toBeTruthy();

    const pdf = await capturePdf(page, () => page.getByRole('button', { name: 'Download PDF' }).click());
    await evidence('discharge-summary.txt', pdf.text);
    const flat = pdf.text.replace(/\s+/g, ' ');
    for (const fact of [
      patient.fullName,
      patient.uhid,
      summaryText.diagnoses,
      'Amoxicillin-Clavulanate 625 mg',
      summaryText.followUpInstructions,
      doctor.name,
    ]) {
      expect(flat, `the discharge summary PDF carries "${fact}"`).toContain(fact);
    }
    const audit = db.audit({ since: started, patientId: patient.id });
    expect(audit.some((e) => e.user_name === 'doctor' && /DischargeSummary/i.test(e.action))).toBe(true);
  });

  await test.step('e2. the ward starts the discharge: every bed and nursing day due is charged once, at the tariff of the bed the patient slept in (IPB-03)', async () => {
    const nurse = await staff('nurse');
    await nurse.goto(`/inpatient/admissions/${state.admission.id}`);
    await nurse.getByRole('button', { name: 'Start discharge' }).click();
    const dialog = nurse.getByRole('dialog', { name: /^Start discharge of/ });
    await dialog.getByLabel('Discharge notes for billing and nursing').fill('Discharge advised on the ward round');
    await dialog.getByRole('button', { name: 'Start discharge' }).click();
    await expect(dialog).toBeHidden();
    const now = await clock.now();
    state.initiatedAt = now;
    const stay = db.one(`select status, discharge_initiated_at from inpatient.admissions where id = :'a'`, {
      a: state.admission.id,
    });
    expect(stay.status).toBe('DischargeInitiated');

    const nights = bedDaysOwed(state.admission.admitted_at, now);
    const ledger = db.rows(
      `select charge_date, kind from inpatient.bed_day_charges where admission_id = :'a' and cancelled_at is null order by kind, charge_date`,
      { a: state.admission.id },
    );
    await evidence('bed-day-ledger.json', { nights, ledger });
    expect(ledger.filter((l) => l.kind === 'Bed').map((l) => String(l.charge_date).slice(0, 10))).toEqual(nights);
    expect(ledger.filter((l) => l.kind === 'Nursing').map((l) => String(l.charge_date).slice(0, 10))).toEqual(nights);

    const charges = chargesOf(db, state.admission.id);
    const bedLines = charges.filter((c) => /^BED-/.test(c.service_code));
    const nursingLines = charges.filter((c) => c.service_code === 'NURS-DAY');
    await evidence('day-charges.json', { bedLines, nursingLines });
    expect(bedLines.map((c) => c.service_code)).toEqual(nights.map(() => 'BED-SEMI'));
    expect(bedLines.map((c) => istDate(c.service_date))).toEqual(nights);
    for (const line of bedLines) {
      expect(Number(line.quantity)).toBe(1);
      expect(Number(line.unit_price)).toBe(tariffPrice(db, 'BED-SEMI'));
      expect(Number(line.net_amount)).toBe(tariffPrice(db, 'BED-SEMI'));
    }
    expect(nursingLines.map((c) => istDate(c.service_date))).toEqual(nights);
    for (const line of nursingLines) expect(Number(line.net_amount)).toBe(tariffPrice(db, 'NURS-DAY'));
    // Bed lines = days x tariff.
    expect(bedLines.reduce((sum, c) => sum + Number(c.net_amount), 0)).toBe(
      nights.length * tariffPrice(db, 'BED-SEMI'),
    );
  });

  await test.step('e3. billing prepares the final bill: lines are the charges, total = sum of lines - discounts + tax, the PDF agrees with the database (IPB-05..07)', async () => {
    const page = await staff('billing');
    await page.goto(`/billing/ip/${state.account.id}?tab=discharge`);
    await page.getByRole('button', { name: 'Prepare final bill' }).click();
    await page.waitForURL(/\/billing\/bills\//);
    const billId = page.url().split('/billing/bills/')[1].split('?')[0];
    const draft = db.one(`select * from billing.bills where id = :'id'`, { id: billId });
    await evidence('final-bill-draft.json', draft);
    expect(draft.is_final_bill).toBe(true);
    expect(draft.type).toBe('InPatient');
    expect(draft.admission_id).toBe(state.admission.id);
    expect(draft.status).toBe('Draft');

    // Each line is a charge of the stay, and every charge of the stay is a line (IPB-03).
    const lines = db.rows(
      `select charge_id, service_code, description, quantity, unit_price, gross_amount, net_amount, tax_amount, line_discount_amount, service_date from billing.bill_lines where bill_id = :'id' order by sort_order`,
      { id: billId },
    );
    const charges = chargesOf(db, state.admission.id);
    await evidence('final-bill-lines.json', lines);
    expect(lines.map((l) => l.charge_id).sort()).toEqual(charges.map((c) => c.id).sort());
    for (const line of lines) {
      const charge = charges.find((c) => c.id === line.charge_id);
      expect(Number(line.net_amount), `${line.description}`).toBe(Number(charge.net_amount));
      expect(Number(line.quantity)).toBe(Number(charge.quantity));
    }
    const sum = (field) => lines.reduce((total, l) => total + Number(l[field]), 0);
    expect(Number(draft.gross_amount)).toBeCloseTo(sum('gross_amount'), 2);
    // Total = sum of lines - discounts + tax (the patient's share rounds to the rupee).
    const expectedNet = sum('gross_amount') - Number(draft.discount_amount) + Number(draft.tax_amount);
    expect(Number(draft.net_amount)).toBeCloseTo(expectedNet + Number(draft.round_off_amount), 2);
    expect(Math.abs(Number(draft.round_off_amount))).toBeLessThan(1);
    // The same services by their tariff: visit, CBC, dressing, medicine, bed days, nursing days.
    const nights = bedDaysOwed(state.admission.admitted_at, state.initiatedAt);
    const expectedGross =
      tariffPrice(db, 'VISIT-DR') +
      tariffPrice(db, 'LAB-CBC') +
      tariffPrice(db, 'PROC-DRESS') +
      20.25 +
      nights.length * (tariffPrice(db, 'BED-SEMI') + tariffPrice(db, 'NURS-DAY'));
    expect(sum('gross_amount')).toBeCloseTo(expectedGross, 2);
    state.billId = billId;
    state.draft = draft;
  });

  await test.step('e4. the bill is finalised, its PDF says what the database says, and the account settles against the advance with the balance refunded (IPB-06, IPB-08)', async () => {
    const page = await staff('billing');
    await page.goto(`/billing/bills/${state.billId}`);
    await page.getByRole('button', { name: /^Finalise bill/ }).click();
    await page.getByRole('button', { name: 'Finalise', exact: true }).click();
    await expect
      .poll(() => db.value(`select status from billing.bills where id = :'id'`, { id: state.billId }))
      .toBe('Finalized');
    const bill = db.one(`select * from billing.bills where id = :'id'`, { id: state.billId });
    state.bill = bill;
    await evidence('final-bill.json', bill);
    // The counter offers to collect the patient's share; the advance pays it instead.
    await page.getByRole('button', { name: 'Not now' }).click();
    expect(bill.bill_number).toBeTruthy();
    expect(Number(bill.net_amount)).toBeCloseTo(Number(state.draft.net_amount), 2);
    expect(Number(bill.patient_amount)).toBe(Math.round(Number(bill.net_amount)));

    // The bill's PDF agrees with the database: number, patient, every line and the total.
    const lines = db.rows(
      `select description, quantity, net_amount from billing.bill_lines where bill_id = :'id' order by sort_order`,
      { id: state.billId },
    );
    const pdf = await capturePdf(page, () => page.getByRole('button', { name: /PDF/ }).first().click());
    await evidence('final-bill.txt', pdf.text);
    const flat = pdf.text.replace(/\s+/g, ' ');
    expect(flat).toContain(bill.bill_number);
    expect(flat).toContain(patient.uhid);
    for (const line of lines) expect(flat, `the PDF lists ${line.description}`).toContain(line.description);
    expect(flat).toContain(inr(bill.net_amount).replace(/\.00$/, ''));
    for (const line of lines)
      expect(flat, `the PDF shows ${line.description} at ${line.net_amount}`).toMatch(
        new RegExp(Number(line.net_amount).toLocaleString('en-IN', { minimumFractionDigits: 2 }).replace('.', '\\.')),
      );

    // Settle the account with the advance held: the advance pays the bill, the unused balance becomes a refund.
    await page.goto(`/billing/ip/${state.account.id}?tab=discharge`);
    await page.getByRole('button', { name: 'Settle with the advance' }).click();
    await page.getByRole('button', { name: 'Settle', exact: true }).click();
    await expect(page.getByText('Account settled')).toBeVisible();
    const account = db.one(
      `select deposit_received, deposit_adjusted, deposit_refunded, status from billing.ip_accounts where id = :'a'`,
      { a: state.account.id },
    );
    const paid = db.one(`select status, paid_amount, due_amount from billing.bills where id = :'id'`, {
      id: state.billId,
    });
    await evidence('after-settlement.json', { account, paid });
    expect(Number(account.deposit_adjusted)).toBe(Number(bill.patient_amount));
    expect(paid.status).toBe('Paid');
    expect(Number(paid.due_amount)).toBe(0);
    const refund = db.one(`select * from billing.refunds where ip_account_id = :'a'`, { a: state.account.id });
    expect(refund, 'the unused advance becomes a refund request').toBeTruthy();
    expect(Number(refund.amount)).toBe(ADVANCE - Number(bill.patient_amount));
    state.refund = refund;
  });

  await test.step('e5. the unused advance is refunded (approved by one person, paid by another); billing clearance lets the ward complete the discharge; the bed goes to housekeeping and is free once cleaned (IPB-07, IPB-08, WB-04)', async () => {
    // Before the refund and the clearance: the ward cannot complete the discharge while the account is not cleared.
    const refund = state.refund;
    const approver = await staff('hospitaladmin');
    await approver.goto(`/billing/refunds/${refund.id}`);
    await approver.getByRole('button', { name: 'Approve', exact: true }).click();
    await approver.getByRole('button', { name: 'Approve refund' }).click();
    await expect
      .poll(() => db.value(`select status from billing.refunds where id = :'id'`, { id: refund.id }))
      .toBe('Approved');

    const payer = await staff('billing');
    await payer.goto(`/billing/refunds/${refund.id}`);
    await payer.getByRole('button', { name: 'Pay out' }).click();
    const pay = payer.getByRole('alertdialog', { name: /^Pay refund/ });
    // The advance came in as cash, so cash is the way back.
    await expect(pay.getByRole('combobox', { name: /How is the money returned/ }).locator('option:checked')).toHaveText(
      /Cash from the counter/,
    );
    await pay.getByRole('button', { name: /^Mark as paid/ }).click();
    await expect
      .poll(() => db.value(`select status from billing.refunds where id = :'id'`, { id: refund.id }))
      .toBe('Paid');
    const paidRefund = db.one(`select * from billing.refunds where id = :'id'`, { id: refund.id });
    await evidence('refund.json', paidRefund);
    expect(Number(paidRefund.amount)).toBe(ADVANCE - Number(state.bill.patient_amount));
    expect(paidRefund.mode).toBe('Cash');
    expect(paidRefund.paid_by).toBeTruthy();
    expect(paidRefund.decided_by).toBeTruthy();
    const account = db.one(
      `select status, deposit_received, deposit_adjusted, deposit_refunded from billing.ip_accounts where id = :'a'`,
      { a: state.account.id },
    );
    // Advance received = adjusted against the bill + refunded: nothing is left held.
    expect(Number(account.deposit_received)).toBeCloseTo(
      Number(account.deposit_adjusted) + Number(account.deposit_refunded),
      2,
    );

    // The ward: billing has cleared the stay; the nurse completes the discharge.
    const nurse = await staff('nurse');
    await nurse.goto(`/inpatient/admissions/${state.admission.id}`);
    await nurse.getByRole('button', { name: 'Complete discharge' }).first().click();
    const dialog = nurse.getByRole('dialog', { name: /^Complete discharge of/ });
    await expect(dialog.getByText('Billing cleared')).toBeVisible();
    await dialog.getByLabel('Discharge notes').fill('Discharged home in a stable condition');
    await dialog.getByRole('button', { name: 'Complete discharge' }).click();
    await expect(dialog).toBeHidden();
    const left = await clock.now();
    const stay = db.one(
      `select status, discharge_type, discharged_at, discharged_by from inpatient.admissions where id = :'a'`,
      { a: state.admission.id },
    );
    await evidence('discharged-admission.json', stay);
    expect(stay.status).toBe('Discharged');
    expect(stay.discharge_type).toBe('Normal');
    expect(Math.abs(new Date(stay.discharged_at).getTime() - left.getTime())).toBeLessThan(60_000);
    const bed = db.one(`select status, current_admission_id from inpatient.beds where id = :'id'`, {
      id: state.second.id,
    });
    expect(bed).toEqual({ status: 'Cleaning', current_admission_id: null });
    const assignments = db.rows(
      `select to_at from inpatient.bed_assignments where admission_id = :'a' order by from_at`,
      { a: state.admission.id },
    );
    expect(new Date(assignments.at(-1).to_at).getTime()).toBe(new Date(stay.discharged_at).getTime());
    expect(db.value(`select status from billing.ip_accounts where id = :'a'`, { a: state.account.id })).toBe('Closed');
    const task = db.one(
      `select trigger, status from inpatient.housekeeping_tasks where bed_id = :'b' and admission_id = :'a' and trigger = 'Discharge'`,
      { b: state.second.id, a: state.admission.id },
    );
    expect(task).toEqual({ trigger: 'Discharge', status: 'Pending' });
    const audit = db.audit({ since: started, patientId: patient.id });
    expect(audit.some((e) => e.user_name === 'nurse' && /discharg/i.test(e.action + e.summary))).toBe(true);

    // Housekeeping cleans the bed: it is vacant again on the board.
    await nurse.goto('/inpatient/housekeeping');
    const row = nurse.getByRole('row').filter({ hasText: state.second.label });
    await row.getByRole('button', { name: 'Mark clean' }).click();
    await nurse.getByRole('alertdialog').getByRole('button', { name: 'Mark clean' }).click();
    await expect
      .poll(() => db.value(`select status from inpatient.beds where id = :'id'`, { id: state.second.id }))
      .toBe('Vacant');
    await nurse.goto('/inpatient/beds');
    await expect(
      nurse.getByRole('button', { name: new RegExp(`^Bed ${state.second.label}, vacant`, 'i') }),
    ).toBeVisible();
  });

  // STEPS-END
});
