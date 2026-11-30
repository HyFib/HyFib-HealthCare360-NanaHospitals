// Wave 2 (front office and OP billing): the billing desk, part two of two, recorded as the billing executive (Prakash Iyer)
// at 11:10 am, with the cash shift at OP counter 1 already open. Money that moves: an advance on the Collect IP advance
// screen, a refund asked for from a bill, a payment link. Reading bills and receipts is w2-billing-bills-and-receipts.
// The billing executive's own video (w2-billing) takes an advance from the in-patient account; this one uses the Collect
// IP advance screen. Neither collects Lakshmi Narayanan's bill (w2-billing, w2-cashier).
//
// Setup: a refund can only be asked for money the bill holds beyond what it now costs. Rajendran Pillai's lipid profile
// (₹600, paid in cash with his bill of ₹1,930) was not done, so the billing executive asked for a credit note and the
// accountant approved it, both through the API before the filmed steps.

const nav = { role: 'navigation', name: 'Main navigation' };
const area = { within: nav, role: 'button', name: 'Billing' };
const advance = { role: 'dialog', name: 'Collect IP advance' };
const link = { role: 'dialog', name: 'Send a payment link' };
const refund = { role: 'dialog', name: 'Request a refund' };

export default {
  id: 'w2-billing-advances-and-refunds',
  title: 'Billing: advances, refunds and payment links',
  role: 'Billing',
  roleLabel: 'Billing executive',
  user: 'billing',
  desk: true,
  wave: 2,
  alsoFor: ['Cashier'],
  audience: 'For billing executives and cashiers at the billing desk of Nana Hospitals.',
  intro:
    'This video shows the billing desk’s money jobs: taking an advance for an admitted patient, asking for a refund, and sending a payment link. Money rules apply on every screen.',
  objectives: [
    'Take an advance for an admitted patient.',
    'Ask for a refund, knowing that another person must approve it.',
    'Send a payment link from a bill, and read the status of the links.',
  ],
  modules: ['billing'],
  covers: ['/billing/deposits', '/billing/refunds', '/billing/payment-links'],
  setup: async ({ api }) => {
    // Rajendran Pillai's bill NHOB26000003 (₹1,930, paid in cash): the lipid profile (₹600) was not done. The billing
    // executive asks for a credit note of ₹600; the accountant, a second person, approves it. The bill then holds ₹600
    // more than it costs, which the billing desk may ask to refund.
    const billing = await api('billing');
    const found = await billing.get('/api/v1/billing/bills?search=NHOB26000003');
    const row = (found.items ?? found).find((b) => b.billNumber === 'NHOB26000003');
    const detail = await billing.get(`/api/v1/billing/bills/${row.id}`);
    const lipid = detail.lines.find((l) => JSON.stringify(l).includes('LAB-LIPID'));
    const asked = await billing.post(`/api/v1/billing/bills/${row.id}/credit-notes`, {
      kind: 'CreditNote',
      amount: 600,
      reason: 'Lipid profile not done: the patient left before the sample.',
      lines: [{ billLineId: lipid.id, amount: 600 }],
    });
    await billing.post('/api/v1/auth/logout');
    const accountant = await api('accountant');
    const request = await accountant.get(`/api/v1/approvals/${asked.id}`);
    await accountant.post(`/api/v1/approvals/${asked.id}/approve`, { note: null, version: request.version });
    await accountant.post('/api/v1/auth/logout');
  },
  scenes: [
    {
      title: 'Take an advance',
      steps: [
        {
          click: area,
          say: 'Open Billing from the menu.',
        },
        {
          nav: 'Collect IP advance',
          say: 'Fatima Begum is in the female general ward. Her family brings an advance. Open Collect IP advance.',
          wait: { role: 'heading', name: 'Collect IP advance' },
        },
        {
          show: { role: 'table', name: 'Admitted patients' },
          say: 'The table lists admitted patients, with the advance held on each account. Fatima Begum holds ₹0.00.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Collect' },
          say: 'Click Collect on her row.',
          wait: advance,
        },
        {
          show: { within: advance, role: 'group', name: 'Add a payment mode' },
          say: 'An advance can be paid in cash, by card or UPI, by bank transfer, by cheque or from a wallet. Cash is chosen first.',
          zoom: 1.4,
        },
        {
          fill: [{ within: advance, label: 'Amount' }, '3000'],
          say: 'Her family pays ₹3,000 in cash. Type the amount. HC360 refuses cash of ₹2,00,000 or more from one patient in a day.',
          zoom: 1.4,
        },
        {
          click: { within: advance, role: 'button', name: 'Collect ₹3,000.00' },
          say: 'Click Collect.',
          after: 'The advance is received, with its receipt number.',
          wait: { role: 'heading', name: 'Advance received' },
          result: { text: '₹3,000.00 advance received' },
        },
        {
          click: { role: 'button', name: 'Done' },
          say: 'Click Done. The advance is held on her account, and is set against her final bill.',
          after: 'Fatima Begum now holds ₹3,000.00, and the advance is listed under Advances collected today, in cash.',
          wait: { role: 'cell', name: 'NHRC260000005' },
          result: { role: 'table', name: 'Advances collected today' },
        },
      ],
    },
    {
      title: 'Ask for a refund',
      steps: [
        {
          nav: 'Bills',
          say: 'Now a refund. Rajendran Pillai’s lipid profile was not done, and ₹600 was credited on his bill. Open Bills.',
          wait: { role: 'table', name: 'Bills' },
        },
        {
          fill: [{ label: 'Search' }, 'Rajendran'],
          say: 'Find his bill again.',
          wait: { role: 'cell', name: 'NHOB26000003' },
        },
        {
          click: { role: 'cell', name: 'NHOB26000003' },
          say: 'Open it.',
          wait: { role: 'heading', name: 'Bill NHOB26000003' },
        },
        {
          click: { role: 'button', name: 'More bill actions' },
          say: 'Click More bill actions.',
          wait: { role: 'menuitem', name: /Request refund of/ },
        },
        {
          click: { role: 'menuitem', name: 'Request refund of ₹600.00' },
          say: 'Choose Request refund. The bill holds ₹600 more than it now costs.',
          wait: refund,
        },
        {
          fill: [{ within: refund, label: 'Reason' }, 'Lipid profile not done, credit note issued.'],
          say: 'Type the reason. The approver reads it.',
          zoom: 1.4,
        },
        {
          click: { within: refund, role: 'button', name: 'Request refund' },
          say: 'Click Request refund. Nothing leaves the drawer yet.',
        },
        {
          nav: 'Refunds',
          say: 'Open Refunds.',
          wait: { role: 'heading', name: 'Refunds' },
        },
        {
          click: { role: 'tab', name: 'Awaiting approval' },
          say: 'Open Awaiting approval.',
          after: 'The refund of ₹600.00 for Rajendran Pillai waits here, requested by Prakash Iyer.',
          wait: { role: 'row', name: /Rajendran Pillai.*Prakash Iyer/ },
        },
        {
          show: { role: 'table', name: 'Refunds' },
          say: 'Every refund is requested by one person and approved by another. You asked, so you cannot approve it. Accounts must.',
          zoom: 1.2,
        },
        {
          show: { role: 'tab', name: 'To pay out' },
          say: 'After approval, the refund moves to To pay out. You pay it out at the counter. Cash comes from your open shift.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'Send a payment link',
      steps: [
        {
          nav: 'Bills',
          say: 'Last, payment links. A link starts from a bill with a balance. Open Bills.',
          wait: { role: 'table', name: 'Bills' },
        },
        {
          click: { role: 'cell', name: 'NHOB26000001' },
          say: 'Open Lakshmi Narayanan’s bill. She owes ₹2,400, and is not at the counter.',
          wait: { role: 'heading', name: 'Bill NHOB26000001' },
        },
        {
          click: { role: 'button', name: 'More bill actions' },
          say: 'Click More bill actions.',
          wait: { role: 'menuitem', name: 'Send payment link' },
        },
        {
          click: { role: 'menuitem', name: 'Send payment link' },
          say: 'Choose Send payment link.',
          wait: link,
        },
        {
          fill: [{ within: link, label: 'Amount' }, '2400'],
          say: 'Type the amount. It cannot be more than the balance, ₹2,400.',
          zoom: 1.4,
        },
        {
          show: { within: link, role: 'button', name: 'Create link' },
          say: 'Create link asks the payment gateway for a link, and sends it by SMS. The training server has no payment gateway, so this video stops here.',
          zoom: 1.4,
        },
        {
          click: { within: link, role: 'button', name: 'Cancel' },
          say: 'Click Cancel.',
          wait: { role: 'button', name: 'More bill actions' },
        },
        {
          nav: 'Payment links',
          say: 'Open Payment links. Every link you send is listed here.',
          wait: { role: 'heading', name: 'Payment links' },
        },
        {
          show: { role: 'combobox', name: 'Status' },
          say: 'A link is Waiting for payment until the patient pays. Then it is Paid, and HC360 records the receipt by itself. A link can also be Failed, Expired or Cancelled.',
          zoom: 1.4,
        },
        {
          show: { role: 'table', name: 'Payment links' },
          say: 'The list shows the amount, the bill it started from, and when it was paid. No link has been sent yet today.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'An advance is collected on the Collect IP advance screen, and held on the admitted patient’s account until the final bill.',
    'A refund is asked for from the bill. Someone else approves it, never the person who asked. Then you pay it out.',
    'A payment link is sent from a bill with a balance. The receipt is recorded when the patient pays.',
  ],
  check: [
    {
      q: 'You asked for a refund. Who approves it?',
      a: 'Someone else in accounts. The person who asked never approves the refund.',
    },
    {
      q: 'Fatima Begum’s family brings ₹3,000 for her stay. What happens to the advance?',
      a: 'It is held on her account, and is set against her final bill.',
    },
  ],
};
