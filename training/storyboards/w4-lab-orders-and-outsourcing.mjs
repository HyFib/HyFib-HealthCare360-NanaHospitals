// Wave 4 (diagnostics): the laboratory's other screens, recorded as the lab technician (Suresh Babu) at 11:10 am.
// Lab orders (follow an order, reject a tube with its reason), Outsourced tests (send a test to a reference laboratory
// and receive its report), Unmatched analyser results (assign or discard) and Lab turnaround (how fast, how many
// tubes are rejected). The lab technician's own video (w4-lab-technician) teaches collecting, receiving and entering.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w4-lab-orders-and-outsourcing',
  title: 'Laboratory: orders, unmatched analyser results, outsourced tests and turnaround',
  role: 'LabTechnician',
  roleLabel: 'Lab technician',
  user: 'lab',
  wave: 4,
  audience: 'For laboratory technicians of the Nana Hospitals laboratory.',
  intro:
    'Besides the daily bench work, the lab keeps four other screens. Lab orders follows each order and its tubes. Outsourced tests tracks what goes to a reference laboratory. Unmatched analyser results keeps what an analyser sent that HC360 could not place. Lab turnaround shows how fast the lab works.',
  objectives: [
    'Follow a lab order, and reject a tube with its reason.',
    'Send a test to a reference laboratory and record its report when it arrives.',
    'Assign an unmatched analyser result to its test, or discard it with a reason.',
    'Read the turnaround figures and the rate of rejected samples.',
  ],
  modules: ['lab'],
  covers: ['/lab/orders', '/lab/unmatched', '/lab/outsourcing', '/lab/tat'],
  setup: async ({ api }) => {
    // Ravi Kumar pays at the billing counter, and his two tubes are drawn (as the lab technician's own video does), so
    // that a tube can be rejected and the dengue test sent to a reference laboratory.
    const frontOffice = await api('frontoffice');
    const visits = await frontOffice.get('/api/v1/visits?search=Ravi%20Kumar&pageSize=5');
    const visit = visits.items.find((v) => v.patientName === 'Ravi Kumar');
    const billing = await api('billing');
    const shift = await billing.response('GET', '/api/v1/billing/shifts/current');
    if (shift.status === 204) await billing.post('/api/v1/billing/shifts/open', { counter: 'OP counter 1', openingFloat: 2000 });
    const draft = await billing.post('/api/v1/billing/bills', { visitId: visit.id, patientId: null, chargeIds: null });
    const bill = await billing.post(`/api/v1/billing/bills/${draft.id}/finalize`, { version: draft.version });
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
    const lab = await api('lab');
    const orders = await lab.get('/api/v1/lab/orders?pageSize=20');
    const order = orders.items.find((o) => o.accessionNumber === 'NHLB260000002');
    await lab.post(`/api/v1/lab/orders/${order.id}/collect`, { sampleIds: null, collectedAt: null, collectionSite: 'OP sample collection' });

  },
  scenes: [
    {
      title: 'Follow a lab order',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Laboratory' },
          say: 'Open Laboratory from the menu.',
        },
        {
          nav: 'Lab orders',
          say: 'Open Lab orders. It lists today’s orders, from doctors and walk-ins.',
          after: 'Each row shows the order number, the patient, the tests, and how many are released.',
          wait: { role: 'table', name: 'Lab orders' },
        },
        {
          fill: [{ role: 'searchbox', name: 'Search' }, 'Ravi Kumar'],
          say: 'To find an order, search by the patient’s name or UHID. The filters narrow it by status or priority.',
          after: 'Only Ravi Kumar’s order is listed. It is In progress, with 0 of 2 tests released.',
          wait: { role: 'row', name: /Ravi Kumar.*In progress/ },
          result: { role: 'row', name: /Ravi Kumar.*In progress/ },
        },
        {
          click: { role: 'row', name: /Ravi Kumar/ },
          say: 'Open his order.',
          after: 'The order lists its tests, with status and bill, and below them each tube with its journey.',
          wait: { role: 'table', name: 'Samples of this order' },
        },
      ],
    },
    {
      title: 'Reject a tube',
      steps: [
        {
          click: { within: { role: 'row', name: /EDTA/ }, role: 'button', name: /^Actions for tube/ },
          say: 'Mr. Kumar’s blood count tube arrives with a problem. Open the actions of the EDTA tube.',
          wait: { role: 'menuitem', name: 'Reject sample' },
        },
        {
          click: { role: 'menuitem', name: 'Reject sample' },
          say: 'Click Reject sample.',
          wait: { role: 'alertdialog', name: /^Reject sample/ },
        },
        {
          click: { role: 'radio', name: 'Clotted' },
          say: 'HC360 needs a reason for every rejected tube. Here, the blood is clotted.',
          zoom: 1.3,
        },
        {
          show: { role: 'switch', name: /Request a new sample/ },
          say: 'Keep this switch on. The tests move to a new tube on the collection list.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Reject and request a new sample' },
          say: 'Click Reject and request a new sample.',
          after: 'The window says Sample rejected, and shows the number of the new tube.',
          wait: { role: 'alertdialog', name: 'Sample rejected' },
          result: { role: 'alertdialog', name: 'Sample rejected' },
        },
        {
          click: { role: 'button', name: 'Done' },
          say: 'Click Done. The patient is called back for a new draw.',
        },
      ],
    },
    {
      title: 'Send a test to a reference laboratory',
      steps: [
        {
          click: { within: { role: 'row', name: /Dengue NS1 antigen/ }, role: 'button', name: /^Actions for Dengue/ },
          say: 'Some tests are done by an outside laboratory. Open the actions of the dengue test.',
          wait: { role: 'menuitem', name: 'Send to a reference lab' },
        },
        {
          click: { role: 'menuitem', name: 'Send to a reference lab' },
          say: 'Click Send to a reference lab.',
          wait: { role: 'dialog', name: /^Send to a reference laboratory/ },
        },
        {
          select: [{ label: 'Reference laboratory' }, 'Metro Reference Laboratory (demo)'],
          native: true,
          say: 'Choose the laboratory.',
          after: 'HC360 shows the laboratory’s agreed turnaround.',
          wait: { text: /Agreed turnaround/ },
          zoom: 1.3,
        },
        {
          fill: [{ label: /Courier docket/ }, 'DKT-4471'],
          say: 'Type the courier’s docket number. It helps to trace a delayed tube.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Mark as sent' },
          say: 'Click Mark as sent. Send the tube itself with the courier.',
          after: 'The order now shows the laboratory in the Outsourced column.',
          wait: { role: 'row', name: /Dengue NS1 antigen.*Metro Reference Laboratory/ },
          result: { role: 'row', name: /Dengue NS1 antigen.*Metro Reference Laboratory/ },
        },
      ],
    },
    {
      title: 'Track it and receive the report',
      steps: [
        {
          nav: 'Outsourced tests',
          say: 'Open Outsourced tests.',
          after: 'Ravi Kumar’s dengue test shows the laboratory, when it was sent with the docket, and the date its report is due.',
          wait: { role: 'row', name: /Dengue NS1 antigen.*DKT-4471/ },
          result: { role: 'row', name: /Dengue NS1 antigen.*DKT-4471/ },
        },
        {
          show: { role: 'table', name: 'Outsourced tests' },
          say: 'The due date comes from the agreed turnaround. When it passes, HC360 marks the row Overdue. Call the laboratory for the report.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: /^Actions for Dengue/ },
          say: 'When the report arrives, open the actions of the row.',
          wait: { role: 'menuitem', name: 'Receive report' },
        },
        {
          click: { role: 'menuitem', name: 'Receive report' },
          say: 'Click Receive report.',
          wait: { role: 'dialog', name: /^Receive external report/ },
        },
        {
          fill: [{ label: /report number/ }, 'MRL-88213'],
          say: 'Type the reference laboratory’s report number.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Record receipt' },
          say: 'Click Record receipt.',
          after: 'The row leaves the list. Enter the results from the report in result entry, and verify them.',
          wait: { text: 'Nothing waiting for a reference laboratory' },
          result: { text: 'Nothing waiting for a reference laboratory' },
        },
        {
          click: { role: 'switch', name: 'Include received reports' },
          say: 'Switch on Include received reports to see it again.',
          after: 'The row now says the report was received on 19 Nov 2026.',
          wait: { role: 'row', name: /Dengue NS1 antigen.*Received/ },
          result: { role: 'row', name: /Dengue NS1 antigen.*Received/ },
        },
      ],
    },
    {
      title: 'Unmatched analyser results',
      steps: [
        {
          nav: 'Unmatched analyser results',
          say: 'Open Unmatched analyser results. An analyser sometimes sends a result that HC360 cannot place on a tube.',
          after: 'No analyser results are waiting now.',
          wait: { text: 'No analyser results waiting' },
          result: { text: 'No analyser results waiting' },
        },
        {
          show: { role: 'status' },
          say: 'HC360 never loses such a result. It keeps it here for a person to decide.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Unmatched analyser results' },
          say: 'Each row shows the result, the tube number the analyser sent, and why HC360 kept it aside.',
          zoom: 1.2,
        },
        {
          say: 'Assign a result to the right test, found by its tube’s barcode. It goes through result entry, and a pathologist verifies it. Or discard it with a reason, such as a control run.',
          show: { role: 'combobox', name: 'Results' },
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Lab turnaround',
      steps: [
        {
          nav: 'Lab turnaround',
          say: 'Open Lab turnaround. It shows how fast the laboratory releases results today.',
          after: 'The figures show the median time from order to release, and the share of tests released within target.',
          wait: { text: /Samples rejected/ },
          result: { text: /Samples rejected/ },
        },
        {
          show: { role: 'heading', name: 'Rejected samples' },
          say: 'Rejected samples are counted too, by reason. Ravi Kumar’s clotted tube is the one rejected today.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'Open the order to see its tubes. Reject a tube with its reason, and ask for a new sample.',
    'Send an outside test with its docket, and record the report when it arrives.',
    'Results HC360 cannot place wait in Unmatched analyser results. None is lost.',
  ],
  check: [
    {
      q: 'You reject a tube. Why do you leave Request a new sample switched on?',
      a: 'HC360 then puts the same tests on a new tube on the collection list, so the test is not forgotten.',
    },
    {
      q: 'A reference laboratory’s report is overdue. What do you do?',
      a: 'Call the reference laboratory for the report. HC360 marks the row Overdue.',
    },
  ],
};
