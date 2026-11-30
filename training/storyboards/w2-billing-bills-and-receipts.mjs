// Wave 2 (front office and OP billing): the billing desk, part one of two, recorded as the billing executive (Prakash Iyer)
// at 11:10 am, with the cash shift at OP counter 1 already open. Reading only: the desk's numbers, bills, receipts. The
// money that moves (advances, refunds, payment links) is w2-billing-advances-and-refunds. The billing executive's own
// video (w2-billing) collects Lakshmi Narayanan's bill; this one only reads it. No setup: the morning is as
// src/web/demo/story.mjs made it (four receipts, Lakshmi's bill of ₹2,400 unpaid).

const nav = { role: 'navigation', name: 'Main navigation' };
const area = { within: nav, role: 'button', name: 'Billing' };

export default {
  id: 'w2-billing-bills-and-receipts',
  title: 'Billing: the cashier desk, bills and receipts',
  role: 'Billing',
  roleLabel: 'Billing executive',
  user: 'billing',
  desk: true,
  wave: 2,
  alsoFor: ['Cashier'],
  audience: 'For billing executives and cashiers at the billing desk of Nana Hospitals.',
  intro:
    'You have collected a bill and read the day-end report. This video shows how to read the billing desk: the overview, the bills and the receipts. Every number on these screens is money, so each one has a meaning.',
  objectives: [
    'Read the numbers on the cashier desk.',
    'Find a bill and read its status and its receipts.',
    'Find a receipt, and know when money can be taken back as not received.',
  ],
  modules: ['billing'],
  covers: ['/billing', '/billing/bills', '/billing/receipts'],
  scenes: [
    {
      title: 'The billing overview',
      steps: [
        {
          click: area,
          say: 'Open Billing from the menu.',
        },
        {
          nav: 'Cashier desk',
          say: 'Then choose Cashier desk. This is the overview of the billing desk.',
          wait: { role: 'heading', name: 'Cashier desk' },
        },
        {
          show: { text: /OP counter 1 since/ },
          say: 'The top line is your shift. It shows the counter, the cash expected in your drawer, and your receipts so far.',
          zoom: 1.3,
        },
        {
          show: { role: 'heading', name: "Today's collections" },
          say: 'Today’s collections are for all counters, after refunds. They are split into cash, card and UPI.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Bills with a balance due' },
          say: 'Dues lists finalised bills with a balance, the largest first. Lakshmi Narayanan still owes ₹2,400.',
          zoom: 1.3,
        },
        {
          show: { role: 'heading', name: 'Approved refunds to pay out' },
          say: 'Approved refunds wait here for you to pay them out. None is ready now.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'Find a bill, find a receipt',
      steps: [
        {
          nav: 'Bills',
          say: 'Open Bills, to find a bill.',
          wait: { role: 'table', name: 'Bills' },
        },
        {
          show: { role: 'table', name: 'Bills' },
          say: 'Each row shows the total, what is paid, what is due, and the status. Paid means nothing is due. Unpaid means nothing is paid yet.',
          zoom: 1.2,
        },
        {
          click: { role: 'switch', name: 'Only with balance due' },
          say: 'The switch Only with balance due keeps the bills that still have a balance. Turn it on.',
          wait: { role: 'cell', name: 'NHOB26000001' },
        },
        {
          click: { role: 'switch', name: 'Only with balance due' },
          say: 'Turn it off again.',
          wait: { role: 'cell', name: 'NHOB26000003' },
        },
        {
          fill: [{ label: 'Search' }, 'Rajendran'],
          say: 'To find one bill, type the bill number, UHID, mobile number or name in Search. Type Rajendran.',
          wait: { role: 'cell', name: 'NHOB26000003' },
          result: { role: 'row', name: /NHOB26000003/ },
        },
        {
          click: { role: 'cell', name: 'NHOB26000003' },
          say: 'Open his bill.',
          wait: { role: 'heading', name: 'Bill NHOB26000003' },
        },
        {
          show: { role: 'table', name: 'Receipts' },
          say: 'The bill shows its services, and below them the receipts that paid it. Rajendran Pillai paid ₹1,930 in cash.',
          zoom: 1.2,
        },
        {
          nav: 'Receipts',
          say: 'Now open Receipts. Every payment taken at the counters, terminals and online is listed here.',
          wait: { role: 'table', name: 'Receipts' },
        },
        {
          show: { role: 'table', name: 'Receipts' },
          say: 'Each receipt has a number, the patient, what it is for, the mode, who received it and the amount. Reprint opens the browser’s print window.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Receipt number' }, 'NHRC260000002'],
          say: 'To find one receipt, type its number in Receipt number. Type NHRC260000002.',
          wait: { role: 'row', name: /Rajendran Pillai/ },
          result: { role: 'row', name: /NHRC260000002/ },
        },
        {
          click: { role: 'button', name: 'clear' },
          say: 'Clear the search.',
          wait: { role: 'row', name: /NHRC260000004/ },
        },
        {
          show: { role: 'button', name: 'Money of receipt NHRC260000004 not received' },
          say: 'A card or UPI payment that the bank never settles is taken back with Money not received. One person asks. Someone else must approve.',
          zoom: 1.4,
        },
        {
          show: { role: 'row', name: /NHRC260000002/ },
          say: 'Cash has no such button. Cash is counted when the shift closes, so a missing sum shows as a shortage in the shift.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'The cashier desk shows your shift, today’s collections, the dues and the refunds to pay out.',
    'Find a bill by number, UHID, mobile number or name. Find a receipt by its number.',
    'Money not received applies to card and UPI. One person asks, and someone else approves. Cash shows as a shortage when the shift closes.',
  ],
  check: [
    {
      q: 'Where do you find the bills that still have a balance?',
      a: 'In Bills, with the switch Only with balance due. The cashier desk also lists them under Dues.',
    },
    {
      q: 'A cash receipt has no Money not received button. Why?',
      a: 'Cash is counted when the shift closes, so missing cash shows as a shortage in the shift.',
    },
  ],
};
