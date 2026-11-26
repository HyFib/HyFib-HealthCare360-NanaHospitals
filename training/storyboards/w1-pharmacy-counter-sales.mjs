// Wave 1 (pharmacy and stores go live first at Nana Hospitals): the pharmacy counter, after the pharmacist's own video
// (w1-pharmacist: dispensing an e-prescription, issuing to the ward, the registers). A walk-in sale with no
// e-prescription and what may not be sold that way, an invoice found and a return asked for against it, and a patient's
// refill request answered. Recorded as the pharmacist at 11:10 am. The morning holds no invoice that another person
// sold and no refill request, so the video makes them: the hospital administrator sold two packs of oral rehydration
// salts at the counter, and Rajendran Pillai, whose metformin the pharmacist dispensed with three refills authorised,
// asks on the patient portal for his next supply.

import { createHash } from 'node:crypto';

const nav = { role: 'navigation', name: 'Main navigation' };
const PORTAL = process.env.HC360_PORTAL ?? 'https://localhost:7361';

/** The patient portal's own sign-in, as a patient's phone does it, so that the request really comes from the patient. */
async function portalAs(phone, { sentCodes }) {
  const headers = { 'Content-Type': 'application/json', Accept: 'application/json', 'X-HC360-Client': 'portal' };
  const send = async (method, path, body, extra = {}) => {
    const response = await fetch(`${PORTAL}${path}`, {
      method,
      headers: { ...headers, ...extra },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await response.text();
    const json = text ? JSON.parse(text) : undefined;
    if (!response.ok) throw new Error(`${method} ${path} answered ${response.status}: ${text}`);
    return json;
  };
  // The server asks for a small proof of work on the sign-in, as the portal's page does in the background.
  const proof = async () => {
    const c = await send('POST', '/api/v1/public/challenge', { action: 'otp', subject: phone });
    if (!c.required) return {};
    for (let n = 0; ; n++) {
      const digest = createHash('sha256').update(`${c.challenge}${n}`).digest();
      let zeros = 0;
      for (const byte of digest) {
        if (byte === 0) {
          zeros += 8;
          continue;
        }
        zeros += Math.clz32(byte) - 24;
        break;
      }
      if (zeros >= c.bits) return { 'X-HC360-Proof': `${c.challenge}:${n}` };
    }
  };
  const earlier = new Set(sentCodes('auth.otp', phone).map(([id]) => id));
  const challenge = await send('POST', '/api/v1/auth/otp/request', { phone: phone.slice(3) }, await proof());
  const code = sentCodes('auth.otp', phone).find(([id]) => !earlier.has(id))?.[1];
  if (!code) throw new Error('The server queued no sign-in code.');
  const session = await send('POST', '/api/v1/auth/otp/verify', { challengeId: challenge.challengeId, code }, await proof());
  const auth = { Authorization: `Bearer ${session.accessToken}` };
  return { post: (path, body) => send('POST', path, body, auth) };
}

export default {
  id: 'w1-pharmacy-counter-sales',
  title: 'Pharmacy: counter sales, returns and refill requests',
  role: 'Pharmacist',
  roleLabel: 'Pharmacist',
  user: 'pharmacist',
  wave: 1,
  audience: 'For pharmacists of the OP and IP pharmacy at Nana Hospitals.',
  intro:
    'You already dispense e-prescriptions from the queue. This video shows the rest of the counter: sales to walk-in customers, returns, and refill requests.',
  objectives: [
    'Sell at the counter, and know which medicines need a prescription.',
    'Find an invoice and ask for a return against it.',
    'Check and approve a patient’s refill request.',
  ],
  modules: ['pharmacy'],
  covers: ['/pharmacy/sale', '/pharmacy/sales', '/pharmacy/refills'],
  setup: async ({ api, sentCodes }) => {
    // Earlier this morning the hospital administrator sold two packs of oral rehydration salts at the counter. Nobody
    // takes a return on an invoice they sold themselves, so the invoice the pharmacist takes back is another person's.
    const admin = await api('hospitaladmin');
    const pharmacist = await api('pharmacist');
    const store = (await pharmacist.get('/api/v1/inventory/stores?type=Pharmacy')).find((s) => s.code === 'OPPH');
    const [salts] = await pharmacist.get(`/api/v1/pharmacy/stock?storeId=${store.id}&search=Oral%20Rehydration&take=5`);
    await admin.post('/api/v1/pharmacy/sales/counter', {
      storeId: store.id,
      patientId: null,
      customerName: 'Sumathi Perumal',
      customerPhone: null,
      prescription: null,
      lines: [{ itemId: salts.itemId, quantity: 2, batchId: null }],
      discountPercent: 0,
      payments: [{ mode: 'Cash', amount: Math.round(salts.mrp * 2), reference: null }],
      confirmControlledDrugs: false,
    });

    // Rajendran Pillai's metformin, as the pharmacist's own video dispenses it (60 tablets, paid by UPI), with the three
    // monthly refills his doctor advised.
    const queue = await pharmacist.get('/api/v1/pharmacy/queue?search=Rajendran');
    const waiting = (queue.items ?? queue).find((q) => q.patientName === 'Rajendran Pillai' && !q.isRefill);
    const entry = await pharmacist.get(`/api/v1/pharmacy/queue/${waiting.id}?storeId=${store.id}`);
    let total = 0;
    const lines = [];
    for (const line of entry.lines) {
      const batches = await pharmacist.get(`/api/v1/pharmacy/stock/batches?storeId=${store.id}&itemId=${line.drugItemId}`);
      const first = batches
        .filter((b) => !b.isExpired && !b.isBlocked && b.available >= line.requestedQuantity)
        .sort((a, b) => a.expiryDate.localeCompare(b.expiryDate))[0];
      total += line.requestedQuantity * first.mrp;
      lines.push({
        queueLineId: line.id,
        itemId: line.drugItemId,
        quantity: line.requestedQuantity,
        batchId: null,
        substitutionReason: null,
        prescriberConsent: false,
      });
    }
    await pharmacist.post(`/api/v1/pharmacy/queue/${waiting.id}/dispense`, {
      storeId: store.id,
      lines,
      counsellingNotes: 'Take one tablet with breakfast and one with dinner, every day.',
      discountPercent: 0,
      payments: [{ mode: 'Upi', amount: Math.round(total), reference: '432612345678' }],
      confirmControlledDrugs: false,
    });
    await pharmacist.post(`/api/v1/pharmacy/queue/${waiting.id}/refills`, {
      refills: 3,
      validUntil: '2027-02-19',
      note: 'Dr. Arjun Mehta advised three monthly refills.',
    });
    // That sign-in is over: an account may have three sessions at once, and the filmed browser is one of them.
    await pharmacist.post('/api/v1/auth/logout');

    // From home, he asks for his next supply on the patient portal: signed in with his mobile number and the code sent
    // to it, his record confirmed with the UHID on his card ("Confirm your details").
    const patient = await portalAs('+919000001021', { sentCodes });
    await patient.post('/api/v1/portal/records-to-confirm', { dateOfBirth: null, uhid: 'NH26000012' });
    await patient.post('/api/v1/portal/refills', {
      queueEntryId: waiting.id,
      preferredPickupDate: '2026-11-21',
      notes: 'Travelling',
    });
  },
  scenes: [
    {
      title: 'Sell to a walk-in customer',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Pharmacy' },
          say: 'Open Pharmacy from the menu.',
        },
        {
          nav: 'Counter sale',
          say: 'Open the Counter sale screen. It is for a customer who has no e-prescription.',
          wait: { role: 'heading', name: 'Counter sale' },
        },
        {
          fill: [{ label: 'Find medicine' }, 'Paracetamol 500'],
          say: 'A customer asks for paracetamol tablets. Type the name in Find medicine, or scan the strip.',
          wait: { role: 'option', name: /Paracetamol 500 mg Tablet/ },
        },
        {
          click: { role: 'option', name: /Paracetamol 500 mg Tablet/ },
          say: 'Choose Paracetamol 500 mg Tablet.',
          after: 'It is in the cart, with the batch that expires first.',
          wait: { role: 'row', name: /^Paracetamol 500 mg Tablet/ },
        },
        {
          fill: [{ label: 'Quantity of Paracetamol 500 mg Tablet' }, '10'],
          say: 'He wants 10 tablets. Type 10 in Quantity.',
          after: 'The amount is ₹20.00. For a walk-in customer, the name is optional.',
          wait: { role: 'cell', name: '₹20.00' },
        },
        {
          click: { role: 'button', name: /^Complete sale/ },
          say: 'He pays ₹20.00 in cash. Click Complete sale, or press F9.',
          after: 'HC360 shows the invoice number and the amount paid, and prints the receipt.',
          wait: { role: 'dialog', name: 'Sale complete' },
          expect: [
            { within: { role: 'dialog', name: 'Sale complete' }, text: /^Invoice NHPH\d+$/ },
            { within: { role: 'dialog', name: 'Sale complete' }, text: 'Paid ₹20.00' },
          ],
        },
        {
          click: { role: 'button', name: 'New sale' },
          say: 'Click New sale for the next customer.',
          wait: { text: 'The cart is empty' },
        },
      ],
    },
    {
      title: 'What needs a prescription',
      steps: [
        {
          fill: [{ label: 'Find medicine' }, 'Azithromycin'],
          say: 'The next customer asks for azithromycin, an antibiotic. He has no prescription.',
          after: 'The list marks it H: a Schedule H medicine.',
          wait: { role: 'option', name: /Azithromycin 500 mg Tablet/ },
        },
        {
          click: { role: 'option', name: /Azithromycin 500 mg Tablet/ },
          say: 'Choose Azithromycin 500 mg Tablet.',
          after: 'The Prescription section now asks for the prescriber.',
          wait: { text: /^Required for Azithromycin 500 mg Tablet/ },
        },
        {
          show: { text: /^A prescription is required for Azithromycin/ },
          say: 'Complete sale stays locked until you enter the prescriber from the customer’s prescription. Schedule H1 and X medicines also need the buyer’s name, for the drug register.',
          expect: { css: 'button:disabled:has-text("Complete sale")' },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Clear' },
          say: 'He has no prescription, so you do not sell. Click Clear.',
          wait: { text: 'The cart is empty' },
        },
      ],
    },
    {
      title: 'Find an invoice and take a return',
      steps: [
        {
          nav: 'Invoices and returns',
          say: 'Open the Invoices and returns screen.',
          after: 'Today’s invoices are listed, with the amount, any balance due, any amount returned, and the status.',
          wait: { role: 'table', name: 'Pharmacy invoices' },
        },
        {
          click: { role: 'cell', name: 'Walk-in' },
          say: 'Open the walk-in invoice that you sold a moment ago.',
          after: 'You sold it, so Return items and Cancel invoice are locked. Another pharmacist takes a return on your sale.',
          wait: { role: 'dialog', name: /^Invoice NHPH/ },
          expect: [{ css: 'button:disabled:has-text("Return items")' }, { css: 'button:disabled:has-text("Cancel invoice")' }],
          result: { role: 'button', name: 'Return items' },
        },
        {
          click: { within: { role: 'dialog', name: /^Invoice NHPH/ }, role: 'button', name: 'Close' },
          say: 'Close the invoice.',
        },
        {
          fill: [{ label: 'Search' }, 'Sumathi'],
          say: 'Sumathi Perumal bought two packs of oral rehydration salts this morning, and brings one back. Type her name in Search, or the invoice number on her receipt.',
          after: 'Only her invoice is listed. For an earlier day, change the From and To dates.',
          wait: { role: 'cell', name: /^Sumathi Perumal/ },
          expect: { text: 'Showing 1–1 of 1' },
        },
        {
          click: { role: 'cell', name: /^Sumathi Perumal/ },
          say: 'Open the invoice.',
          after: 'Rekha Nair sold it, so you may take the return.',
          wait: { role: 'dialog', name: /^Invoice NHPH/ },
          expect: [{ text: 'Rekha Nair' }, { css: 'button:not(:disabled):has-text("Return items")' }],
          result: { text: 'Rekha Nair' },
        },
        {
          click: { role: 'button', name: 'Return items' },
          say: 'Click Return items.',
          after: 'HC360 names the batch that was sold, and allows up to 2: the quantity sold.',
          wait: { role: 'dialog', name: /^Return items from/ },
          expect: { text: /^Batch \S+ · up to 2$/ },
          result: { text: /^Batch \S+ · up to 2$/ },
        },
        {
          fill: [{ label: /^Quantity of Oral Rehydration Salts/ }, '1'],
          say: 'Check that her pack is of this batch. Then type 1 as the quantity she returns.',
          after: 'The refund is ₹21.00. Restock stays ticked: an unopened pack in date goes back on the shelf.',
          wait: { text: 'Waits for approval' },
          expect: [
            { within: { role: 'dialog', name: /^Return items from/ }, text: '₹21.00' },
            { within: { role: 'dialog', name: /^Return items from/ }, css: 'input[type=checkbox]:checked' },
          ],
          result: { role: 'checkbox', name: 'Restock' },
        },
        {
          fill: [{ label: 'Reason' }, 'Bought two packs, used one. Pack unopened.'],
          say: 'Type the reason for the return.',
          after: 'Cash is paid back, so this return waits for approval.',
          wait: { text: 'Waits for approval' },
        },
        {
          click: { role: 'button', name: 'Ask for approval' },
          say: 'Click Ask for approval.',
          after: 'The invoice now says Asked for approval. Someone who approves refunds, such as an accountant, decides on the Approvals screen. Pay the customer only after that.',
          wait: { text: /Nothing changes until someone who approves refunds approves/ },
        },
        {
          // After the return dialog closes, the application leaves the invoice hidden from screen readers (aria-hidden)
          // and Escape no longer closes it, so its Close button is found by its markup here, not by its role.
          click: { css: 'button[aria-label="Close"]' },
          say: 'Close the invoice.',
        },
      ],
    },
    {
      title: 'Answer a refill request',
      steps: [
        {
          nav: 'Refill requests',
          say: 'Open the Refill requests screen.',
          after: 'Rajendran Pillai asked on the patient portal for his next supply. He wants it on 21 Nov 2026, and his note says Travelling.',
          wait: { role: 'row', name: /Rajendran Pillai/ },
          expect: [{ text: 'Patient portal' }, { text: '21 Nov 2026' }, { text: 'Travelling' }],
        },
        {
          click: { within: { role: 'row', name: /Rajendran Pillai/ }, role: 'button', name: /^NHRX/ },
          say: 'Before you approve, look at the prescription. Click its number.',
          after: 'It is his metformin, fully dispensed this morning. 3 of 3 refills are left, until 19 Feb 2027.',
          wait: { role: 'heading', name: 'Medicines' },
          expect: [
            { role: 'row', name: /^Metformin 500 mg Tablet/ },
            { text: 'Fully dispensed' },
            { text: 'Refills: 3 of 3 left until 19 Feb 2027' },
          ],
          result: { text: 'Refills: 3 of 3 left until 19 Feb 2027' },
        },
        {
          nav: 'Refill requests',
          say: 'Go back to Refill requests.',
          wait: { role: 'row', name: /Rajendran Pillai/ },
        },
        {
          click: { within: { role: 'row', name: /Rajendran Pillai/ }, role: 'button', name: 'Approve' },
          say: 'To refuse, click Reject and give a reason: he reads it on the portal. Here, click Approve.',
          after: 'HC360 checks the refill for allergies and interactions, and here it finds nothing. A finding that stops the refill needs your clinical reason.',
          wait: { role: 'alertdialog', name: /^Approve the refill for Rajendran Pillai/ },
        },
        {
          click: { role: 'button', name: 'Approve and queue' },
          say: 'Click Approve and queue.',
          after: 'The prescription is in the dispensing queue again, marked Refill. Only 15 tablets are in stock, so get more before he comes.',
          wait: { role: 'heading', name: 'Medicines' },
          expect: [{ text: 'Refill' }, { text: /15 in stock/ }],
          result: { text: 'Refill' },
        },
      ],
    },
  ],
  recap: [
    'Sell Schedule H, H1 and X medicines only against a prescription.',
    'Take a return against its invoice. On your own sale, another pharmacist takes it. A refund waits for approval.',
    'Before you approve a refill, look at the prescription and at the allergy and interaction check.',
  ],
  check: [
    {
      q: 'A customer asks for a Schedule H medicine and has no prescription. What do you do?',
      a: 'You do not sell it. Complete sale stays locked until you enter the prescriber from a prescription.',
    },
    {
      q: 'A customer returns one strip from an invoice that you sold this morning. Who takes the return?',
      a: 'Another pharmacist. Return items is locked on your own sale.',
    },
  ],
};
