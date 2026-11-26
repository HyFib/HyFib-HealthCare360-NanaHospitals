// Wave 2: how a visiting or consulting doctor is paid. The accountant has already watched w2-accountant (credit notes,
// discounts, the Tally day book). Here: the sharing rules that say what share of a bill line is the doctor's, the fee
// lines (accruals) that the morning's bills made for Dr. Arjun Mehta, a payout for November with a deduction, and the
// statement the doctor is given. Recorded as the accountant (Venkatesh Balan) at 11:10 am on 19 November 2026.
// Setup, as the accountant would have done earlier: bill NHOB26000004 is cancelled, so Dr. Mehta's fee on it has a
// reversal (the accrual of a cancelled bill is reversed).

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w2-accounts-doctor-fees',
  title: 'Accounts: doctors’ fee rules, accruals, payouts and statements',
  role: 'Accountant',
  roleLabel: 'Accountant',
  user: 'accountant',
  wave: 2,
  audience: 'For the accountants and the accounts staff of Nana Hospitals.',
  intro:
    'Doctors who visit or consult are paid a share of what their patients are billed. HC360 works out each share from a rule, keeps every fee line, and makes the payout and the statement for the doctor.',
  objectives: [
    'Read the sharing rules, and ask for a new rule that a second person must approve.',
    'Follow a doctor’s fees from the bill to the accrual, including a cancelled bill’s reversal.',
    'Prepare a doctor’s payout with a deduction, and give the doctor a statement.',
  ],
  modules: ['doctor-fees'],
  covers: [
    '/doctor-fees',
    '/doctor-fees/rules',
    '/doctor-fees/accruals',
    '/doctor-fees/payouts',
    '/doctor-fees/statements',
  ],
  setup: async ({ api }) => {
    const accountant = await api('accountant');
    const bills = await accountant.get('/api/v1/billing/bills?pageSize=50');
    const listed = bills.items.find((b) => b.billNumber === 'NHOB26000004');
    const bill = await accountant.get(`/api/v1/billing/bills/${listed.id}`);
    await accountant.post(`/api/v1/billing/bills/${bill.id}/cancel`, {
      reason: 'Billed to the wrong visit',
      version: bill.version,
    });
  },
  scenes: [
    {
      title: 'Doctor fees',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Doctor fees' },
          say: 'Open Doctor fees from the menu.',
        },
        {
          click: { within: nav, role: 'button', name: 'Doctor fees', last: true },
          say: 'Open the Doctor fees screen.',
          after: 'The screen counts payouts awaiting approval, approved and waiting to be paid, and paid. Nothing is prepared yet.',
          wait: { role: 'button', name: /^Awaiting approval/ },
        },
      ],
    },
    {
      title: 'Sharing rules',
      steps: [
        {
          nav: 'Sharing rules',
          say: 'First, the rules. Open Sharing rules.',
          after: 'Each rule says what share of a bill line a doctor earns.',
          wait: { role: 'table', name: 'Sharing rules' },
        },
        {
          show: { role: 'row', name: /All doctors \(default\) Consultation/ },
          say: 'A hospital default applies to every doctor. Here, a consultation shares 80%.',
          zoom: 1.3,
        },
        {
          show: { role: 'row', name: /Dr. Vikram Rao/ },
          say: 'A rule for one doctor is more specific, and decides before the default. Dr. Vikram Rao earns ₹250.00 per unit on scheme consultations.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Add rule' },
          say: 'Dr. Arjun Mehta is to earn more on consultations. Click Add rule.',
          wait: { role: 'dialog', name: 'Add a sharing rule' },
        },
        {
          fill: [{ label: 'Doctor' }, 'Arjun'],
          say: 'Type the doctor’s name.',
          wait: { role: 'option', name: /Arjun Mehta/ },
        },
        {
          click: { role: 'option', name: /Arjun Mehta/ },
          say: 'Choose Dr. Arjun Mehta.',
        },
        {
          click: { role: 'radio', name: 'A category' },
          say: 'The rule is for a category of services.',
          wait: { label: 'Category' },
        },
        {
          select: [{ label: 'Category' }, 'Consultation'],
          native: true,
          say: 'Choose Consultation.',
        },
        {
          fill: [{ label: 'Percent' }, '85'],
          say: 'Type the share, 85%.',
        },
        {
          fill: [{ label: /^Reason for a change/ }, 'Dr. Mehta now takes the whole morning clinic.'],
          say: 'Write the reason. The person who approves reads it.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Add rule' },
          say: 'Click Add rule.',
          after: 'The rule is listed, out of use, and marked Waiting for approval. Until it is approved, the default still shares 80%.',
          wait: { role: 'row', name: /Dr. Arjun Mehta.*Waiting for approval/ },
        },
        {
          show: { role: 'row', name: /Dr. Arjun Mehta.*Waiting for approval/ },
          say: 'A rule decides what the hospital pays out. Someone who may approve prices decides it in Approvals. You cannot approve your own request.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'Fee accruals',
      steps: [
        {
          nav: 'Fee accruals',
          say: 'Next, the fees that bills have earned. Open Fee accruals.',
          after: 'Each line is a doctor’s share of one finalised bill line, with the billed value, the rate and the share.',
          wait: { role: 'table', name: 'Fee accruals' },
        },
        {
          show: { role: 'row', name: /NHOB26000002/ },
          say: 'Bill NHOB26000002 has a consultation of ₹600.00. At 80%, Dr. Arjun Mehta earns ₹480.00. The status is Unpaid.',
          zoom: 1.3,
        },
        {
          show: { role: 'row', name: /Reversal/ },
          say: 'Bill NHOB26000004 was cancelled. HC360 adds a Reversal line with a negative share, ₹480.00 less.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'Prepare a payout',
      steps: [
        {
          nav: 'Doctor payouts',
          say: 'Now the payout. Open Doctor payouts.',
          wait: { role: 'button', name: 'Prepare payout' },
        },
        {
          click: { role: 'button', name: 'Prepare payout' },
          say: 'Click Prepare payout.',
          wait: { role: 'dialog', name: 'Prepare a doctor payout' },
        },
        {
          fill: [{ label: 'Doctor' }, 'Arjun'],
          say: 'Type the doctor’s name.',
          wait: { role: 'option', name: /Arjun Mehta/ },
        },
        {
          click: { role: 'option', name: /Arjun Mehta/ },
          say: 'Choose Dr. Arjun Mehta.',
        },
        {
          fill: [{ label: 'From' }, '2026-11-01'],
          say: 'Choose the first day of the month.',
        },
        {
          fill: [{ label: 'To' }, '2026-11-19'],
          say: 'Choose the last day. All the doctor’s unpaid fees in the period go into the payout.',
        },
        {
          click: { role: 'button', name: 'Add a deduction' },
          say: 'Click Add a deduction.',
          wait: { label: 'Description' },
        },
        {
          fill: [{ label: 'Description' }, 'Advance paid on 5 Nov'],
          say: 'Describe it.',
        },
        {
          fill: [{ label: 'Amount' }, '300'],
          say: 'Type the amount, ₹300.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Prepare payout', last: true },
          say: 'Leave TDS empty, and HC360 uses the hospital’s setting. Click Prepare payout.',
          after: 'The payout shows fees of ₹1,520.00 on three lines, the deduction, TDS 0%, and a net to pay of ₹1,220.00. It now awaits approval.',
          wait: { role: 'dialog', name: /^Payout / },
        },
        {
          show: { role: 'button', name: 'Approve' },
          say: 'The person who prepared a payout cannot approve it. Another authorised person approves it. Then you record the payment.',
          zoom: 1.4,
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close this window.',
          after: 'The payout is listed as awaiting approval.',
          wait: { role: 'row', name: /Arjun Mehta.*Awaiting approval/ },
        },
      ],
    },
    {
      title: 'The doctor’s statement',
      steps: [
        {
          nav: 'Fee statements',
          say: 'Finally, the statement for the doctor. Open Fee statements.',
          wait: { text: 'Choose a doctor' },
        },
        {
          fill: [{ label: 'Doctor' }, 'Arjun'],
          say: 'Type the doctor’s name.',
          wait: { role: 'option', name: /Arjun Mehta/ },
        },
        {
          click: { role: 'option', name: /Arjun Mehta/ },
          say: 'Choose Dr. Arjun Mehta.',
          after: 'The statement shows what the doctor earned, what was reversed, what is in a payout, what is paid and what is unpaid.',
          wait: { role: 'table', name: 'Payouts in this period' },
        },
        {
          show: { role: 'table', name: 'Payouts in this period' },
          say: 'The payout is listed with its status. Earned is ₹2,000.00, reversed ₹480.00, and ₹1,520.00 is in a payout. Print statement prints it for the doctor.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'The most specific sharing rule decides a doctor’s share. A change of its terms waits for a second person to approve it.',
    'A finalised bill earns the doctor a fee line. A cancelled bill adds a reversal.',
    'A payout is prepared by you and approved by someone else. Give the doctor the statement.',
  ],
  check: [
    {
      q: 'Who can approve a new sharing rule?',
      a: 'Someone else who may approve prices. You cannot approve your own request.',
    },
    {
      q: 'What happens to a doctor’s fee when its bill is cancelled?',
      a: 'HC360 adds a reversal line with a negative share.',
    },
  ],
};
