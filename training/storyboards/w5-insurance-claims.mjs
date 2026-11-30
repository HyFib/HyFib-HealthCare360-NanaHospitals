// Wave 5 (in-patient services): the insurance desk's claims, the payers master and the receivables ageing. Recorded as
// Karthikeyan Murugan at 11:10 am. The morning has no insured bill, so setup makes one the way the desk's day made it:
// Fatima Begum's policy is recorded and verified, her stay is put on it, the insurer's pre-authorisation is approved by a
// second person, and billing finalises her final bill. The video then raises the claim, follows it, and reads the payers
// and the ageing.

const nav = { role: 'navigation', name: 'Main navigation' };
const claimDialog = { role: 'dialog', name: 'New claim' };
// Fluent's alert dialog has the role alertdialog and no accessible name here: target it by its role.
const settleDialog = { css: '[role="alertdialog"]' };

export default {
  id: 'w5-insurance-claims',
  title: 'Insurance: claims, payers and receivables ageing',
  role: 'InsuranceDesk',
  roleLabel: 'Insurance desk',
  user: 'insurance',
  wave: 5,
  alsoFor: ['Accountant'],
  audience:
    'For the insurance desk, and for the accountant who approves write-offs and watches what the insurers owe the hospital.',
  intro:
    'After discharge, the insurer pays its share of the bill. You raise the claim, answer the insurer’s questions and record what it pays and what it deducts.',
  objectives: [
    'Raise a claim on an insured bill, and follow it through the insurer’s question, approval and payment.',
    'Record a short payment with its reason, and know who approves the write-off.',
    'Read the payers and the receivables ageing, and know that a new payer waits for a second person.',
  ],
  modules: ['insurance', 'billing'],
  covers: ['/insurance/claims', '/insurance/payers', '/insurance/ageing'],
  setup: async ({ api }) => {
    // Fatima Begum (in-patient, self-pay so far): her policy, her stay on that policy, the insurer's approval of the
    // pre-authorisation, and her final bill finalised with an insurer share.
    const desk = await api('insurance');
    const payers = await desk.get('/api/v1/insurance/payers');
    const icici = payers.find((p) => p.code === 'ICICILOM');
    const accounts = await desk.get('/api/v1/billing/ip-accounts?search=Fatima&pageSize=5');
    const stay = accounts.items.find((a) => a.patientName === 'Fatima Begum');
    const policy = await desk.post('/api/v1/insurance/policies', {
      patientId: stay.patientId,
      payerId: icici.id,
      tpaId: null,
      policyNumber: 'ICL-4410-2291',
      memberId: 'M-100234',
      policyHolderName: 'Fatima Begum',
      relationToHolder: 'Self',
      validFrom: '2026-01-01',
      validTo: '2027-11-18',
      sumInsured: 300000,
      coPayPercent: 10,
      isActive: true,
      cardFileId: null,
      notes: null,
      version: null,
    });
    const admin = await api('hospitaladmin');
    await admin.post(`/api/v1/insurance/policies/${policy.id}/verify`, { notes: 'Eligibility confirmed with the insurer' });
    const account = await desk.get(`/api/v1/billing/ip-accounts/${stay.id}`);
    await desk.put(`/api/v1/billing/ip-accounts/${stay.id}`, {
      estimatedAmount: 60000,
      payerType: 'Insurance',
      payerId: icici.id,
      tariffPlanId: null,
      policyId: policy.id,
      repriceUnbilledCharges: false,
      notes: null,
      version: account.version,
    });
    const preAuth = await desk.post('/api/v1/insurance/preauths', {
      policyId: policy.id,
      admissionId: stay.admissionId,
      visitId: null,
      requestedAmount: 60000,
      diagnosisCodes: 'J18.9 Pneumonia, unspecified organism',
      procedures: null,
      clinicalSummary: 'Fever and cough. Right upper zone consolidation on the chest X-ray. Admitted for IV antibiotics.',
      expectedStayDays: 5,
      documentFileIds: null,
      version: null,
    });
    await desk.post(`/api/v1/insurance/preauths/${preAuth.id}/submit`);
    const submitted = await desk.get(`/api/v1/insurance/preauths/${preAuth.id}`);
    const asked = await desk.post(`/api/v1/insurance/preauths/${preAuth.id}/approve`, {
      approvedAmount: 60000,
      reference: 'ICL-PA-884210',
      version: submitted.version,
    });
    const request = await admin.get(`/api/v1/approvals/${asked.id}`);
    await admin.post(`/api/v1/approvals/${asked.id}/approve`, { note: null, version: request.version });
    await admin.post('/api/v1/auth/logout');
    await desk.post('/api/v1/auth/logout');

    const billing = await api('billing');
    let bill = await billing.post(`/api/v1/billing/ip-accounts/${stay.id}/final-bill`);
    bill = await billing.post(`/api/v1/billing/bills/${bill.id}/finalize`, { version: bill.version });
    await billing.post('/api/v1/auth/logout');
  },
  scenes: [
    {
      title: 'Raise the claim',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Insurance' },
          say: 'Open Insurance from the menu.',
        },
        {
          nav: 'Claims',
          say: 'Then choose Claims. A claim asks an insurer to pay its share of a finalised bill.',
          after: 'No claim is raised yet. The tabs sort claims by where each one stands with the insurer.',
          wait: { role: 'heading', name: 'Claims', level: 1 },
        },
        {
          click: { role: 'button', name: 'New claim', exact: true },
          say: 'Fatima Begum’s bill is final. Click New claim.',
          wait: claimDialog,
        },
        {
          fill: [{ within: claimDialog, label: 'Patient' }, 'NH26000010'],
          say: 'Find the patient by UHID.',
          wait: { role: 'option', name: /^Fatima Begum/ },
        },
        {
          click: { role: 'option', name: /^Fatima Begum/ },
          say: 'Choose her. Only finalised bills with an insurer share are listed.',
          wait: { within: claimDialog, role: 'radio', name: /ICICI Lombard General Insurance pays/ },
        },
        {
          click: { within: claimDialog, role: 'radio', name: /ICICI Lombard General Insurance pays/ },
          say: 'Choose the bill. The insurer pays ₹3,645 of it.',
          zoom: 1.3,
        },
        {
          click: { within: claimDialog, role: 'button', name: 'Submit claim' },
          say: 'Leave the amount empty to claim the whole share. Click Submit claim.',
          after: 'The claim has its number and the status Submitted. Claimed is what you ask for. Outstanding is what the insurer still owes.',
          wait: { role: 'heading', name: /^Claim NH/, level: 1 },
        },
      ],
    },
    {
      title: 'Follow the claim: the insurer’s question, approval and payment',
      steps: [
        {
          click: { role: 'button', name: 'Insurer asked a question' },
          say: 'The insurer asks for the chest X-ray report. Click Insurer asked a question.',
          wait: { text: 'What did the insurer ask?' },
        },
        {
          fill: [{ label: 'Question' }, 'Please send the chest X-ray report.'],
          say: 'Type what the insurer asked.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Record question' },
          say: 'Click Record question.',
          after: 'The question is kept on the claim. When you have replied, click Answer the question to record it.',
          wait: { role: 'button', name: 'Answer the question' },
          result: { role: 'heading', name: 'Exchange with the insurer' },
        },
        {
          click: { role: 'button', name: 'Approved', exact: true },
          say: 'You send the report, and the insurer approves the claim for less than you asked. Click Approved.',
          wait: { text: 'Insurer approved the claim' },
        },
        {
          fill: [{ label: 'Approved amount' }, '3300'],
          say: 'Type the amount the insurer approved, ₹3,300. It can not be more than the claim.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Record approval' },
          say: 'Click Record approval.',
          after: 'The status is Approved, awaiting payment. The money has not arrived yet.',
          wait: { text: 'Approved, awaiting payment' },
        },
      ],
    },
    {
      title: 'Record the payment and the short payment',
      steps: [
        {
          click: { role: 'button', name: 'Record payment' },
          say: 'The insurer pays by bank transfer. Click Record payment.',
          wait: { text: /^Record settlement/ },
        },
        {
          fill: [{ within: settleDialog, label: 'Amount received' }, '3300'],
          say: 'Type the amount that reached the bank, ₹3,300.',
          zoom: 1.3,
        },
        {
          fill: [{ within: settleDialog, label: 'Bank UTR' }, '412309876543'],
          say: 'Type the UTR of the transfer. HC360 needs it whenever money is received.',
          zoom: 1.3,
        },
        {
          click: { within: settleDialog, role: 'button', name: 'Add a deduction' },
          say: 'The insurer approved less than the claim. Click Add a deduction to record the difference.',
          wait: { within: settleDialog, label: 'Reason' },
        },
        {
          fill: [{ within: settleDialog, label: 'Reason' }, 'Room rent above the policy limit'],
          after_do: async ({ page }) => { await page.getByRole('alertdialog').getByLabel('Amount', { exact: true }).fill('345'); },
          say: 'Write the insurer’s reason, and the deducted amount, ₹345. Received plus deducted can not be more than what is outstanding.',
          after: 'Nothing is left outstanding. The screen says the deduction waits for approval.',
          wait: { text: 'The deductions wait for approval' },
          zoom: 1.2,
        },
        {
          click: { within: settleDialog, role: 'button', name: 'Record settlement' },
          say: 'The accountant or the hospital administrator approves the write-off. The desk can not. Click Record settlement.',
          after: 'The ₹3,300 is recorded with its UTR. The claim is Partly settled, and the ₹345 waits for approval.',
          wait: { text: 'Partly settled' },
        },
      ],
    },
    {
      title: 'The payers',
      steps: [
        {
          nav: 'Payers',
          say: 'Next, open Payers. This is the list of every insurer, TPA, corporate and government scheme.',
          after: 'Each payer shows its kind, its tariff, and the credit days it has to pay.',
          wait: { role: 'heading', name: 'Payers', level: 1 },
        },
        {
          click: { role: 'row', name: /ICICI Lombard General Insurance/ },
          say: 'Click a payer to open its record. It holds the contact, the GSTIN, the tariff, the credit period and the default co-pay.',
          wait: { role: 'button', name: 'Save' },
          zoom: 1.1,
        },
        {
          click: { role: 'button', name: 'Cancel' },
          say: 'Close it without a change.',
          wait: { role: 'button', name: 'Add payer' },
        },
        {
          click: { role: 'button', name: 'Add payer' },
          say: 'To add an insurer, click Add payer.',
          wait: { label: 'Code' },
        },
        {
          fill: [{ label: 'Name' }, 'United India Insurance Co.'],
          before: async ({ page }) => { await page.getByLabel('Code').fill('UNITED'); },
          say: 'Type a short code and the name of the payer.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Add payer', exact: true },
          say: 'Click Add payer. HC360 adds it out of use: a second person who may approve prices must agree to its terms.',
        },
        {
          click: { role: 'switch', name: 'Show inactive' },
          say: 'Switch on Show inactive to find it.',
          after: 'United India Insurance Co. is listed as Inactive. Patients can be billed to it only after the approval.',
          wait: { role: 'row', name: /United India Insurance Co\..*Inactive/ },
        },
      ],
    },
    {
      title: 'Receivables ageing',
      steps: [
        {
          nav: 'Receivables ageing',
          say: 'Finally, open Receivables ageing. It shows what the insurers owe, by how long it has been owed.',
          after: 'The total outstanding is the ₹345 of Fatima Begum’s claim.',
          wait: { role: 'heading', name: 'Receivables ageing', level: 1 },
        },
        {
          show: { text: 'Over 90 days' },
          say: 'Ageing counts from the bill date. The buckets are 0 to 30, 31 to 60, 61 to 90 and over 90 days. Over 90 days is in red.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /ICICI Lombard General Insurance/ },
          say: 'Each payer has a row, with its credit days. Click it to see the claims behind the figures.',
          after: 'The claims list shows only this payer’s claims.',
          wait: { role: 'row', name: /Partly settled/ },
        },
      ],
    },
  ],
  recap: [
    'Raise a claim from a finalised bill with an insurer share. Record the insurer’s question, its approval and each payment with its UTR.',
    'Record a deduction with its reason. The accountant or the hospital administrator approves the write-off, never the desk.',
    'A new payer waits for a second person. The ageing shows what each payer owes, in buckets from 0 to 30 to over 90 days.',
  ],
  check: [
    {
      q: 'The insurer pays less than it approved. How do you record the difference?',
      a: 'Add a deduction with its reason in the settlement. The accountant or the hospital administrator approves the write-off.',
    },
    {
      q: 'You add a new payer. Can patients be billed to it at once?',
      a: 'No. It is added out of use, and someone who may approve prices must agree to its terms.',
    },
  ],
};
