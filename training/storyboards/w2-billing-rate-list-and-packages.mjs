// Wave 2 (front office and OP billing): where a bill's prices come from, recorded as the billing executive at 11:10 am.
// The billing executive's own video (w2-billing) has collected Lakshmi Narayanan's bill and taken Fatima Begum's advance;
// this video follows Fatima Begum, a self-paying in-patient, back to the price lists behind her bill: the tariff plans,
// the rate list, the PM-JAY procedures and the package.
//
// Setup: the morning has no PM-JAY (HBP) master. Before the filmed steps the billing executive imports a small training
// master (fictional rates) as a file, and the accountant, a second person, approves it, both through the API. The master
// is what the billing executive then finds on the PM-JAY procedures screen and maps a package to.

const nav = { role: 'navigation', name: 'Main navigation' };
const area = { within: nav, role: 'button', name: 'Billing' };
const packageDrawer = { role: 'dialog', name: 'Normal delivery package' };

// A fictional master, in the columns NHA's file has. The rates are not the scheme's.
const MASTER = [
  'Procedure Code,Procedure Name,Specialty Name,Package Name,Procedure Price,Length of Stay,Reserved for Public,Stratification Remarks',
  'MG001A,Acute febrile illness,General Medicine,Acute febrile illness,1800,3,No,',
  'MG004A,Pneumonia,General Medicine,Pneumonia,2500,4,No,',
  'OB001A,Normal vaginal delivery,Obstetrics and Gynaecology,Normal delivery,9000,2,No,',
  'SG010A,Appendicectomy,General Surgery,Appendicectomy,14000,3,Yes,',
  'BM001A,Thermal burns,Burns Management,Thermal burns,16000,7,No,Burns up to 20% of body surface',
].join('\n');

export default {
  id: 'w2-billing-rate-list-and-packages',
  title: 'Billing: the rate list, PM-JAY procedures and packages',
  role: 'Billing',
  roleLabel: 'Billing executive',
  user: 'billing',
  desk: true,
  wave: 2,
  audience: 'For billing executives of Nana Hospitals, who need to know where a bill’s prices come from.',
  intro:
    'The tariff plans hold the prices. This video shows three more places: the Rate list that the hospital displays, the PM-JAY procedures that the scheme pays, and the packages that hold a fixed price.',
  objectives: [
    'Find a service’s price for a self-paying patient on the Rate list.',
    'Find a PM-JAY procedure and its scheme rate.',
    'Read what a package holds, and map it to a PM-JAY procedure.',
  ],
  modules: ['billing'],
  covers: ['/billing/rate-list', '/billing/hbp', '/billing/packages'],
  setup: async ({ api }) => {
    // The PM-JAY master a hospital would have imported at go-live: the billing executive imports the file, and the
    // accountant, a second person, approves it.
    const billing = await api('billing');
    const form = new FormData();
    form.append('file', new Blob([MASTER], { type: 'text/csv' }), 'hbp-master-sample.csv');
    form.append('version', 'HBP 2022 sample');
    form.append('reason', 'Training master for the billing desk.');
    const response = await fetch(`${process.env.HC360_SERVER ?? 'https://localhost:7360'}/api/v1/billing/hbp/imports`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${billing.token}`, 'X-HC360-Client': 'web', 'Idempotency-Key': crypto.randomUUID() },
      body: form,
    });
    if (!response.ok) throw new Error(`HBP import answered ${response.status}: ${await response.text()}`);
    const asked = await response.json();
    await billing.post('/api/v1/auth/logout');
    const accountant = await api('accountant');
    const request = await accountant.get(`/api/v1/approvals/${asked.approval.id}`);
    await accountant.post(`/api/v1/approvals/${asked.approval.id}/approve`, { note: null, version: request.version });
    await accountant.post('/api/v1/auth/logout');
  },
  scenes: [
    {
      title: 'The rate list',
      steps: [
        {
          click: area,
          say: 'Open Billing from the menu.',
        },
        {
          nav: 'Rate list',
          say: 'To read what a self-paying patient is charged, open the Rate list.',
          wait: { role: 'heading', name: 'Rate list' },
        },
        {
          show: { role: 'table', name: 'Consultation fees' },
          say: 'It lists each doctor’s fee. Dr. Arjun Mehta charges ₹600 in person, and a follow-up is free within 7 days.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Rooms' },
          say: 'A bed in the general ward costs ₹1,500 a day, as on Fatima Begum’s running bill. The list also shows nursing and the doctor’s visit.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Laboratory' },
          say: 'Every other service is listed by category, with its GST and what the patient pays.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Medicines / consumables' },
          say: 'The pharmacy’s items show By what is used. They have no fixed price on this list.',
          zoom: 1.2,
        },
        {
          show: { role: 'button', name: 'Print for display' },
          say: 'Print for display opens the browser’s print window. The law makes a hospital display its rates. Print the list again when prices change.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'PM-JAY procedures',
      steps: [
        {
          nav: 'PM-JAY procedures',
          say: 'Now open PM-JAY procedures. This is the scheme’s Health Benefit Package master, the procedures and the rates the scheme pays.',
          wait: { role: 'cell', name: 'OB001A' },
        },
        {
          show: { role: 'table', name: 'HBP procedures' },
          say: 'Each row has the procedure’s code, the scheme rate and the stay. Appendicectomy is reserved for public hospitals.',
          zoom: 1.2,
        },
        {
          fill: [{ role: 'searchbox', name: 'Search procedures' }, 'delivery'],
          say: 'To find a procedure, type its code or a word of its name. Type delivery.',
          wait: { role: 'row', name: /OB001A/ },
        },
        {
          show: { role: 'table', name: 'Imports of the HBP master' },
          say: 'Imports shows which master is in force, and who asked and who decided. The master is the National Health Authority’s.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Import master' },
          say: 'You import a new master with Import master.',
          wait: { role: 'dialog', name: 'Import the HBP master' },
        },
        {
          show: { role: 'dialog', name: 'Import the HBP master' },
          say: 'You choose the file, name its version and give a reason. The master changes only when another person who approves prices approves the import.',
          zoom: 1.2,
        },
        {
          press: 'Escape',
          say: 'Close the window without an import.',
          wait: { role: 'heading', name: 'Procedures' },
        },
      ],
    },
    {
      title: 'Packages',
      steps: [
        {
          nav: 'Packages',
          say: 'Finally, open Packages. A package is a fixed price for a treatment.',
          wait: { role: 'cell', name: /^Normal delivery package/ },
        },
        {
          show: { role: 'table', name: 'Packages' },
          say: 'The Normal delivery package costs ₹35,000, for admissions, with a stay of 2 days. It has 5 inclusions, for any tariff.',
          zoom: 1.2,
        },
        {
          click: { role: 'cell', name: /^Normal delivery package/ },
          say: 'Open the package, to see what it holds.',
          wait: packageDrawer,
        },
        {
          show: { within: packageDrawer, text: 'What the package includes' },
          say: 'The package includes services and whole categories, with limits. It absorbs them up to their limits. The rest is billed as excess.',
          zoom: 1.2,
        },
        {
          show: { within: packageDrawer, label: /^Reason for a change to the price or cover/ },
          say: 'A change to the price or the cover waits for someone who may approve prices. A cheaper package waits too, and it reaches every stay already on it.',
          zoom: 1.3,
        },
        {
          fill: [{ within: packageDrawer, label: 'PM-JAY HBP procedure' }, 'OB001A'],
          say: 'A package that the scheme covers names its procedure. Type OB001A, normal vaginal delivery.',
          zoom: 1.3,
        },
        {
          click: { within: packageDrawer, role: 'button', name: 'Save package' },
          say: 'Click Save package. The procedure is saved at once.',
          wait: { role: 'button', name: 'New package' },
        },
        {
          click: { role: 'cell', name: /^Normal delivery package/ },
          say: 'Open the package again, to check.',
          after: 'The drawer shows the procedure’s name, so the package is mapped.',
          wait: { within: packageDrawer, text: /Normal vaginal delivery/ },
          result: { within: packageDrawer, text: /Normal vaginal delivery/ },
        },
        {
          press: 'Escape',
          say: 'Close the package.',
          wait: { role: 'button', name: 'New package' },
        },
      ],
    },
  ],
  recap: [
    'The Rate list shows what a self-paying patient is charged today. Print it again when prices change.',
    'PM-JAY procedures hold the scheme’s codes and rates. A new master needs a second person’s approval.',
    'A package holds a fixed price and what it covers. A change to its price or cover needs approval.',
  ],
  check: [
    {
      q: 'A patient pays for herself. Where do you read what she is charged for a service?',
      a: 'On the Rate list. It shows what a self-paying patient is charged today, with GST.',
    },
    {
      q: 'You change the price of a package. When does the new price apply?',
      a: 'Only when someone else who may approve prices approves it. A change reaches every stay already on the package.',
    },
  ],
};
