import { capturePdf, evidence, expect, istAt, istDate, test } from '../../lib/fixtures.mjs';
import {
  INSURANCE_DESK,
  chargesOf,
  ensureAccount,
  ensureShift,
  inr,
  registerPatient,
  serviceId,
  tariffPrice,
  theDoctor,
  vacantBed,
} from './helpers.mjs';

// SRS section 9 and the insurance requirements INS-01..07: a payer (TPA) admission, a pre-authorisation with an estimate,
// the approved amount, an enhancement when the bill exceeds it, the final bill split into the payer's and the patient's
// shares (co-pay, non-payables) and a claim raised after discharge with its documents.
// What the split owes (docs/modules/billing.md, BillTotalsCalculator): the non-payable lines are the patient's, the
// co-pay is a percentage of what is payable, and the payer pays the rest up to the amount the pre-authorisation
// approved; the patient pays everything else, rounded to the rupee.

const CO_PAY = 10;
const PRE_AUTH_ASKED = 6000;
const PRE_AUTH_APPROVED = 4000;
const ENHANCEMENT_ASKED = 1000;
const MINIMAL_PDF = Buffer.from(
  '%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n',
);

/** The split the rules give for a bill: what the payer pays, what the patient pays. */
function expectedSplit({ net, nonPayable, limit }) {
  const payable = net - nonPayable;
  const coPay = Math.round(payable * CO_PAY) / 100;
  const payer = Math.min(payable - coPay, limit);
  return { payable, coPay, payer, patient: Math.round(net - payer) };
}

async function decide(api, db, subjectId) {
  const admin = await api('hospitaladmin');
  const request = db.one(
    `select id from platform.approval_requests where subject_id = :'s' and status = 'Pending' order by requested_at desc limit 1`,
    { s: subjectId },
  );
  const detail = await admin.get(`/api/v1/approvals/${request.id}`);
  await admin.post(`/api/v1/approvals/${request.id}/approve`, { note: null, version: detail.version });
}

test('INS journey: payer admission, pre-auth, enhancement, final bill split, claim with documents (INS-01..07)', async ({
  api,
  staff,
  db,
  clock,
  instance,
}) => {
  test.setTimeout(14 * 60_000);
  await ensureAccount(api, INSURANCE_DESK, instance.password);
  const now = await clock.now();
  const doctor = await theDoctor(api, db);
  const patient = await registerPatient(api);
  const desk = await api('insurance');
  const payers = await desk.get('/api/v1/insurance/payers');
  const insurer = payers.find((p) => p.code === 'STAR');
  const tpa = payers.find((p) => p.code === 'MEDIASSIST');
  const policyNumber = `SH/${Math.floor(1e9 + Math.random() * 9e9)}`;
  const state = {};

  await test.step('arranged: the policy is recorded by the desk and verified by someone else; the patient is admitted cashless as a late entry two days back; the dressing is non-payable for this insurer', async () => {
    const policy = await desk.post('/api/v1/insurance/policies', {
      patientId: patient.id,
      payerId: insurer.id,
      tpaId: tpa.id,
      policyNumber,
      memberId: `MA${Math.floor(1e7 + Math.random() * 9e7)}`,
      policyHolderName: null,
      relationToHolder: 'Self',
      validFrom: istDate(istAt(now, -180, '10:00')),
      validTo: istDate(istAt(now, 180, '10:00')),
      sumInsured: 500000,
      coPayPercent: CO_PAY,
      isActive: true,
      cardFileId: null,
      notes: null,
      version: null,
    });
    const admin = await api('hospitaladmin');
    await admin.post(`/api/v1/insurance/policies/${policy.id}/verify`, {
      notes: 'Eligibility confirmed on the TPA portal',
    });
    state.policy = policy;

    const bed = vacantBed(db, 'GWM');
    const frontOffice = await api('frontoffice');
    state.admission = await frontOffice.post('/api/v1/inpatient/admissions', {
      patientId: patient.id,
      bedId: bed.id,
      type: 'Elective',
      source: 'Direct',
      sourceVisitId: null,
      departmentId: null,
      admittingPractitionerId: doctor.id,
      consultantPractitionerId: doctor.id,
      provisionalDiagnosis: 'Cellulitis of the left leg with fever',
      referredBy: null,
      payerType: 'Insurance',
      payerId: insurer.id,
      policyNumber,
      isMlc: false,
      mlcNumber: null,
      expectedDischargeDate: null,
      attendantName: null,
      attendantRelation: null,
      attendantPhone: null,
      admittedAt: istAt(now, -2, '10:00').toISOString(),
      notes: 'Late entry of the admission',
      notifyPatient: false,
    });

    const dressing = await serviceId(doctor.api, 'PROC-DRESS');
    const existing = await desk.get(`/api/v1/insurance/non-payable-items?payerId=${insurer.id}`);
    if (!existing.some((n) => n.serviceItemId === dressing)) {
      const asked = await desk.post('/api/v1/insurance/non-payable-items', {
        payerId: insurer.id,
        serviceItemId: dressing,
        category: null,
        notes: 'Dressing material is not payable',
        reason: 'IRDAI non-payable list: dressing material',
      });
      const detail = await admin.get(`/api/v1/approvals/${asked.id}`);
      await admin.post(`/api/v1/approvals/${asked.id}/approve`, { note: null, version: detail.version });
    }
    await doctor.api.post(`/api/v1/inpatient/admissions/${state.admission.id}/consultant-visits`, {
      practitionerId: null,
      visitedAt: null,
      notes: 'Ward round',
    });
    await doctor.api.post('/api/v1/clinical/orders', {
      patientId: patient.id,
      encounterId: null,
      visitId: state.admission.visitId,
      admissionId: state.admission.id,
      priority: 'Routine',
      clinicalNotes: 'Dressing of the left leg',
      items: [{ serviceItemId: dressing, notes: null }],
      orderSetId: null,
      confirmDuplicates: true,
    });
  });

  await test.step('INS-03 the admission is a payer admission: payer type, insurer and policy number are on the record and the running bill estimates the payer share', async () => {
    const admission = db.one(
      `select payer_type, payer_id, policy_number_masked from inpatient.admissions where id = :'a'`,
      { a: state.admission.id },
    );
    expect(admission.payer_type).toBe('Insurance');
    expect(admission.payer_id).toBe(insurer.id);
    expect(admission.policy_number_masked).toBeTruthy();
    state.accountId = db.value(`select id from billing.ip_accounts where admission_id = :'a'`, {
      a: state.admission.id,
    });
    const account = db.one(`select payer_type, payer_id, policy_id from billing.ip_accounts where id = :'a'`, {
      a: state.accountId,
    });
    expect(account.payer_type).toBe('Insurance');
    expect(account.payer_id).toBe(insurer.id);
    expect(account.policy_id).toBe(state.policy.id);
  });

  await test.step('INS-04 the desk raises the cashless pre-authorisation with its estimate and the insurer approves a part of it (checked by a second person)', async () => {
    const created = await desk.post('/api/v1/insurance/preauths', {
      policyId: state.policy.id,
      admissionId: state.admission.id,
      visitId: null,
      requestedAmount: PRE_AUTH_ASKED,
      diagnosisCodes: 'L03.1 Cellulitis of other parts of limb',
      procedures: null,
      clinicalSummary: 'Cellulitis of the left leg with fever; IV antibiotics, limb elevation and daily dressings.',
      expectedStayDays: 3,
      documentFileIds: null,
      version: null,
    });
    await desk.post(`/api/v1/insurance/preauths/${created.id}/submit`);
    const submitted = await desk.get(`/api/v1/insurance/preauths/${created.id}`);
    await desk.post(`/api/v1/insurance/preauths/${created.id}/approve`, {
      approvedAmount: PRE_AUTH_APPROVED,
      reference: `MA-PA-${Math.floor(1e5 + Math.random() * 9e5)}`,
      version: submitted.version,
    });
    // Nothing is approved until a second person checks the amount.
    expect(db.value(`select status from billing.pre_authorizations where id = :'p'`, { p: created.id })).not.toMatch(
      /Approved/,
    );
    await decide(api, db, created.id);
    const row = db.one(`select * from billing.pre_authorizations where id = :'p'`, { p: created.id });
    await evidence('preauth.json', row);
    expect(row.status).toBe('PartiallyApproved');
    expect(Number(row.requested_amount)).toBe(PRE_AUTH_ASKED);
    expect(Number(row.approved_amount)).toBe(PRE_AUTH_APPROVED);
    expect(row.number).toMatch(/^TH.*PA/);
    state.preAuth = row;

    // The nurse starts the discharge: the bed days are charged and the final bill is drafted.
    const nurse = await api('nurse');
    await nurse.post(`/api/v1/inpatient/admissions/${state.admission.id}/discharge/initiate`, {
      expectedDischargeDate: istDate(now),
      notes: 'Discharge advised on the ward round',
    });
  });

  await test.step('INS-05 the bill exceeds the approved amount, so the desk asks for an enhancement on the pre-authorisation screen; the insurer approves it and a second person checks it', async () => {
    const charges = chargesOf(db, state.admission.id).filter((c) => c.status !== 'Cancelled');
    state.net = charges.reduce((sum, c) => sum + Number(c.net_amount), 0);
    expect(state.net).toBeGreaterThan(PRE_AUTH_APPROVED);
    const page = await staff('insurance');
    await page.goto(`/insurance/preauths/${state.preAuth.id}`);
    await page.getByRole('button', { name: 'Ask for more (enhancement)' }).click();
    const ask = page.getByRole('dialog', { name: 'Ask the insurer for more' });
    await ask.getByLabel('Additional amount').fill(String(ENHANCEMENT_ASKED));
    await ask.getByLabel('Reason').fill('The stay and its charges have gone beyond the approval');
    await ask.getByRole('button', { name: 'Ask for enhancement' }).click();
    await expect(ask).toBeHidden();
    const asked = db.one(`select * from billing.pre_auth_enhancements where pre_authorization_id = :'p'`, {
      p: state.preAuth.id,
    });
    expect(Number(asked.requested_amount)).toBe(ENHANCEMENT_ASKED);
    expect(asked.status).toBe('Pending');

    await page.getByRole('button', { name: 'Record reply' }).click();
    const reply = page.getByRole('dialog', { name: /Insurer.s reply to the enhancement/ });
    await reply.getByLabel('Approved amount').fill(String(ENHANCEMENT_ASKED));
    await reply.getByLabel('Reference').fill('MA-ENH-1');
    await reply.getByRole('button', { name: 'Record reply' }).click();
    await expect(reply).toBeHidden();
    await decide(api, db, state.preAuth.id);
    const enhanced = db.one(
      `select status, approved_amount from billing.pre_auth_enhancements where pre_authorization_id = :'p'`,
      { p: state.preAuth.id },
    );
    await evidence('enhancement.json', enhanced);
    expect(enhanced.status).toBe('Approved');
    expect(Number(enhanced.approved_amount)).toBe(ENHANCEMENT_ASKED);
  });

  await test.step('INS-06 billing prepares and finalises the final bill: payer share and patient share, co-pay and non-payables, the PDF says what the database says', async () => {
    const page = await staff('billing');
    await page.goto(`/billing/ip/${state.accountId}?tab=discharge`);
    await page.getByRole('button', { name: 'Prepare final bill' }).click();
    await page.waitForURL(/\/billing\/bills\//);
    const billId = page.url().split('/billing/bills/')[1].split('?')[0];
    const draft = db.one(`select * from billing.bills where id = :'id'`, { id: billId });
    await evidence('final-bill-draft.json', draft);
    const lines = db.rows(
      `select service_code, net_amount, is_payer_payable from billing.bill_lines where bill_id = :'b' order by service_code`,
      { b: billId },
    );
    const net = lines.reduce((sum, l) => sum + Number(l.net_amount), 0);
    const nonPayable = lines
      .filter((l) => l.is_payer_payable === false)
      .reduce((sum, l) => sum + Number(l.net_amount), 0);
    expect(nonPayable).toBe(tariffPrice(db, 'PROC-DRESS'));
    const limit = PRE_AUTH_APPROVED + ENHANCEMENT_ASKED;
    const want = expectedSplit({ net, nonPayable, limit });
    expect(draft.payer_id).toBe(insurer.id);
    expect(draft.policy_id).toBe(state.policy.id);
    expect(draft.pre_authorization_id).toBe(state.preAuth.id);
    expect(Number(draft.payer_coverage_limit)).toBe(limit);
    expect(Number(draft.co_pay_percent)).toBe(CO_PAY);
    expect(Number(draft.non_payable_amount)).toBe(nonPayable);
    expect(Number(draft.co_pay_amount)).toBe(want.coPay);
    expect(Number(draft.payer_amount)).toBe(want.payer);
    expect(Number(draft.patient_amount)).toBe(want.patient);
    expect(Number(draft.net_amount)).toBeCloseTo(Number(draft.payer_amount) + Number(draft.patient_amount), 0);

    await page.getByRole('button', { name: /^Finalise bill/ }).click();
    await page.getByRole('button', { name: 'Finalise', exact: true }).click();
    await expect
      .poll(() => db.value(`select status from billing.bills where id = :'id'`, { id: billId }))
      .toBe('Finalized');
    await page.getByRole('button', { name: 'Not now' }).click();
    const bill = db.one(`select * from billing.bills where id = :'id'`, { id: billId });
    state.bill = bill;
    state.want = want;
    const pdf = await capturePdf(page, () =>
      page
        .getByRole('button', { name: /Download PDF|PDF/ })
        .first()
        .click(),
    );
    await evidence('final-bill-pdf.txt', pdf.text);
    expect(pdf.text).toContain(bill.bill_number);
    expect(pdf.text).toContain(patient.uhid);
    expect(pdf.text).toContain(inr(bill.payer_amount));
    expect(pdf.text).toContain(inr(bill.patient_amount));
    expect(Number(bill.due_amount)).toBe(want.patient);
  });

  await test.step('INS-07 the patient pays his share, the stay is discharged, and the desk claims the payer share with its documents', async () => {
    // The doctor signs the discharge summary (the ward may not send the patient home without it).
    const writer = await staff('doctor');
    await writer.goto(`/emr/patients/${patient.id}/discharge/${state.admission.id}`);
    const labels = {
      'Final diagnosis': 'Cellulitis of the left leg',
      'Presenting complaints': 'Painful swelling and redness of the left leg with fever',
      'Course in hospital': 'Treated with IV antibiotics and limb elevation; dressing done',
      'Condition at discharge': 'Stable, afebrile',
      'Medicines on discharge': 'Tablet Amoxicillin-Clavulanate 625 mg twice a day for 5 days',
      Advice: 'Keep the leg elevated',
      'Follow-up instructions': 'Review in the OPD after a week',
    };
    for (const [label, text] of Object.entries(labels)) await writer.getByLabel(label, { exact: true }).fill(text);
    await writer.getByRole('button', { name: /^Save draft/ }).click();
    await expect
      .poll(() =>
        db.value(`select status from clinical.discharge_summaries where admission_id = :'a'`, {
          a: state.admission.id,
        }),
      )
      .toBe('Draft');
    await writer.getByRole('button', { name: 'Sign', exact: true }).click();
    await writer.getByRole('button', { name: 'Sign', exact: true }).last().click();
    await expect
      .poll(() =>
        db.value(`select status from clinical.discharge_summaries where admission_id = :'a'`, {
          a: state.admission.id,
        }),
      )
      .toBe('Signed');

    const billing = await api('billing');
    await ensureShift(billing);
    await billing.post('/api/v1/billing/receipts', {
      billId: state.bill.id,
      payments: [
        {
          mode: 'Cash',
          amount: state.want.patient,
          reference: null,
          cardLast4: null,
          bank: null,
          chequeNumber: null,
          chequeDate: null,
          notes: null,
        },
      ],
      notes: 'Patient share at discharge',
    });
    const nurse = await api('nurse');
    await nurse.post(`/api/v1/inpatient/admissions/${state.admission.id}/discharge/complete`, {
      dischargeType: 'Normal',
      dischargedAt: null,
      notes: 'Discharged home in a stable condition',
    });
    expect(db.value(`select status from inpatient.admissions where id = :'a'`, { a: state.admission.id })).toBe(
      'Discharged',
    );

    const page = await staff('insurance');
    await page.goto('/insurance/claims');
    await page.getByRole('button', { name: 'New claim', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'New claim' });
    await dialog.getByLabel('Patient').click();
    await dialog.getByLabel('Patient').pressSequentially(patient.uhid, { delay: 30 });
    await page.getByRole('option', { name: new RegExp(patient.uhid) }).click();
    await dialog.getByRole('radio', { name: /pays/ }).click();
    await dialog
      .locator('input[type=file]')
      .setInputFiles({ name: 'discharge-summary.pdf', mimeType: 'application/pdf', buffer: MINIMAL_PDF });
    await expect(dialog.getByRole('button', { name: 'Document 1', exact: true })).toBeVisible();
    await dialog.getByRole('button', { name: 'Submit claim' }).click();
    await expect(page.getByRole('heading', { name: /^Claim TH/ })).toBeVisible();
    const claim = db.one(`select * from billing.insurance_claims where bill_id = :'b'`, { b: state.bill.id });
    await evidence('claim.json', claim);
    expect(claim.status).toBe('Submitted');
    expect(claim.payer_id).toBe(insurer.id);
    expect(claim.tpa_id).toBe(tpa.id);
    expect(claim.policy_id).toBe(state.policy.id);
    expect(claim.pre_authorization_id).toBe(state.preAuth.id);
    expect(claim.patient_id).toBe(patient.id);
    // The claim is for the payer's share, never the patient's.
    expect(Number(claim.claimed_amount)).toBe(Number(state.bill.payer_amount));
    expect(claim.claim_number).toMatch(/^TH.*CL/);
    expect(String(claim.document_file_ids)).not.toBe('{}');
    expect(claim.diagnosis_codes).toContain('L03.1');
    expect(
      Number(
        db.value(`select count(*) from billing.insurance_claims where bill_id = :'b' and not is_deleted`, {
          b: state.bill.id,
        }),
      ),
    ).toBe(1);

    // The insurer approves and settles by bank transfer: the claim is settled for what was claimed, with its UTR.
    const claimApi = await api('insurance');
    await claimApi.post(`/api/v1/insurance/claims/${claim.id}/approve`, {
      approvedAmount: Number(claim.claimed_amount),
    });
    const approved = await claimApi.get(`/api/v1/insurance/claims/${claim.id}`);
    await claimApi.post(`/api/v1/insurance/claims/${claim.id}/settle`, {
      amount: Number(claim.claimed_amount),
      deductions: null,
      utrNumber: 'UTR202612040001',
      reference: 'Medi Assist settlement',
      settledOn: istDate(await clock.now()),
      version: approved.version,
    });
    const settled = db.one(
      `select status, approved_amount, settled_amount, deduction_amount, utr_number from billing.insurance_claims where id = :'c'`,
      { c: claim.id },
    );
    await evidence('claim-settled.json', settled);
    expect(settled.status).toBe('Settled');
    expect(Number(settled.settled_amount)).toBe(Number(claim.claimed_amount));
    expect(Number(settled.deduction_amount)).toBe(0);
    expect(settled.utr_number).toBe('UTR202612040001');
  });
});
