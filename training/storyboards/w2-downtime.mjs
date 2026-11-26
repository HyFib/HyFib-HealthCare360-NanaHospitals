// Wave 2: when HC360 cannot be reached. Recorded as the medical records officer (Gowri Shankar), who prepares the
// downtime numbers and reconciles the paper afterwards. Watched by the six roles that work on paper during a downtime
// (registration, billing, cashier, nurse, doctor, and the records officer herself).
//
// Setup: a block of ten downtime UHIDs ("Casualty desk, kit 1") of which one was entered from its paper form by the
// registration desk and one voided; and a block of twenty OP bill numbers ("OPD billing counter 1") still unused.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w2-downtime',
  title: 'When HC360 cannot be reached: downtime numbers and catching up',
  role: 'MrdOfficer',
  roleLabel: 'Medical records officer',
  user: 'mrd',
  wave: 2,
  alsoFor: ['FrontOffice', 'Billing', 'Cashier', 'Nurse', 'Doctor'],
  audience:
    'For the medical records officer, and for registration, billing, cashier, nursing and doctors’ desks at Nana Hospitals.',
  intro:
    'One day the hospital cannot reach HC360. Work goes on, on paper. Nothing may be lost, and nothing entered twice. The medical records officer prepares the numbers and checks the paper afterwards. Every desk uses them.',
  objectives: [
    'Issue downtime UHIDs and visit, bill and receipt numbers, and say which desk keeps them.',
    'Write on paper during a downtime, under the numbers issued to your desk, with the date and time.',
    'Enter the paper when HC360 is back, and check that every number is entered, voided or returned.',
  ],
  modules: ['patients', 'downtime'],
  covers: ['/patients/downtime', '/patients/continuity'],
  setup: async ({ api }) => {
    const mrd = await api('mrd');
    const kit = await mrd.post('/api/v1/patients/downtime-blocks', { label: 'Casualty desk, kit 1', count: 10 });
    const uhids = kit.numbers.map((n) => n.uhid);
    // The paper time must fall after the block was issued and not be in the future: one second after issue.
    await new Promise((resolve) => setTimeout(resolve, 3000));
    const at = new Date(new Date(kit.block.issuedAt).getTime() + 1000).toISOString();
    const frontOffice = await api('frontoffice');
    await frontOffice.post('/api/v1/patients', {
      title: 'Mrs',
      firstName: 'Kalaivani',
      middleName: null,
      lastName: 'Subbiah',
      gender: 'Female',
      dateOfBirth: '1984-03-12',
      ageYears: null,
      ageMonths: null,
      phone: '9000099001',
      alternatePhone: null,
      email: null,
      address: { line1: null, city: 'Theni', state: 'Tamil Nadu', pinCode: null, country: 'India' },
      bloodGroup: null,
      maritalStatus: null,
      guardianName: null,
      guardianRelation: null,
      emergencyContactName: null,
      emergencyContactPhone: null,
      emergencyContactRelation: null,
      occupation: null,
      religion: null,
      nationality: 'Indian',
      preferredLanguage: null,
      category: null,
      abhaNumber: null,
      abhaAddress: null,
      aadhaarNumber: null,
      photoFileId: null,
      isVip: false,
      notes: null,
      confirmedNotDuplicate: true,
      privacyNoticeGiven: true,
      paper: { uhid: uhids[0], registeredAt: at },
    });
    const detail = await mrd.get(`/api/v1/patients/downtime-blocks/${kit.block.id}`);
    const spoilt = detail.numbers.find((n) => n.uhid === uhids[1]);
    await mrd.post(`/api/v1/patients/downtime-blocks/${kit.block.id}/void`, {
      uhid: uhids[1],
      reason: 'Label spoilt',
      version: spoilt.version,
    });
    await mrd.post('/api/v1/downtime/number-blocks', { kind: 'OpBill', counter: 'OPD billing counter 1', count: 20 });
  },
  scenes: [
    {
      title: 'Before a downtime: UHIDs for the kit',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Patients' },
          say: 'First, the records officer prepares. Open Patients from the menu.',
        },
        {
          nav: 'Downtime UHIDs',
          say: 'Open the Downtime UHIDs screen. The records officer and the hospital administrator see it. The desks do not.',
          after: 'Each kit is a block of UHIDs kept with a desk’s paper forms.',
          wait: { role: 'table', name: 'Downtime UHID blocks' },
        },
        {
          show: { role: 'row', name: /Casualty desk, kit 1/ },
          say: 'The Casualty desk holds kit 1. It shows its UHIDs, and how many are entered.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Issue UHIDs' },
          say: 'To prepare a new kit, click Issue UHIDs.',
          wait: { role: 'dialog', name: 'Issue downtime UHIDs' },
        },
        {
          fill: [{ label: 'Kit' }, 'Main reception, kit 2'],
          say: 'Name the kit by where it is kept.',
          zoom: 1.3,
        },
        {
          show: { label: 'Number of UHIDs' },
          say: 'Choose how many UHIDs it needs: about a day’s registrations at that desk, at most 200.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Issue' },
          say: 'Click Issue. HC360 takes the UHIDs from the series now, so it never gives them to anyone else.',
          after: 'The new kit opens, with every UHID Not entered.',
          wait: { role: 'table', name: 'UHIDs of the block' },
        },
        {
          show: { role: 'button', name: 'Print sheet' },
          say: 'Print sheet gives each UHID with its barcode. Keep the sheet with the blank forms at the desk.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the kit.',
        },
        {
          show: { role: 'list', name: 'Paper forms' },
          say: 'The same screen prints the blank paper forms. Registration, doctors, wards, billing and each area have their own.',
        },
      ],
    },
    {
      title: 'Numbers for visits, bills and receipts',
      steps: [
        {
          nav: 'Downtime continuity',
          say: 'Open Downtime continuity. Six roles see this screen, and what each sees differs.',
          after: 'The records officer sees every section.',
          wait: { role: 'heading', name: 'Downtime continuity', level: 1 },
        },
        {
          show: { role: 'button', name: 'Print pack now' },
          say: 'Print pack now prints what the wards need on paper, such as the census and medication sheets. Nurses and doctors see it too.',
          zoom: 1.4,
        },
        {
          click: { role: 'button', name: 'Issue numbers' },
          say: 'Billing and cashier counters also need numbers. Click Issue numbers.',
          wait: { role: 'dialog', name: 'Issue downtime numbers' },
        },
        {
          click: { role: 'combobox', name: 'Numbers for' },
          say: 'Choose what the numbers are for.',
          after: 'Visit, OP bill, IP bill, receipt or pharmacy sale numbers.',
          wait: { role: 'option', name: 'Receipt numbers' },
        },
        {
          click: { role: 'option', name: 'Receipt numbers' },
          say: 'Choose Receipt numbers.',
        },
        {
          fill: [{ label: 'Counter' }, 'Cashier counter 2'],
          say: 'Name the counter that keeps them.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Issue' },
          say: 'Click Issue. Each counter uses its numbers in order, one for each paper, with the date and time written on it.',
          after: 'The block opens, with every number Not entered.',
          wait: { role: 'table', name: 'Numbers of the block' },
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the block.',
        },
      ],
    },
    {
      title: 'After a downtime: enter, check and return',
      steps: [
        {
          show: { role: 'table', name: 'Back-entry windows' },
          say: 'When HC360 is back, each desk enters its paper. Use the number and the time on the paper. This table shows how old the paper may be.',
          zoom: 1.1,
        },
        {
          click: { role: 'button', name: 'Ask for a late back-entry' },
          say: 'Paper older than its window needs a second person’s approval. Click Ask for a late back-entry.',
          wait: { role: 'dialog', name: 'Ask for a late back-entry' },
        },
        {
          show: { role: 'dialog', name: 'Ask for a late back-entry' },
          say: 'Give the record type, the span of dates on the papers, how many, and why. Ask once for the whole batch. Someone else approves it.',
        },
        {
          press: 'Escape',
          say: 'Close this window.',
        },
        {
          click: { role: 'row', name: /OPD billing counter 1/ },
          say: 'The records officer checks each block. Open the OP bill numbers of OPD billing counter 1.',
          wait: { role: 'button', name: 'Return block' },
        },
        {
          show: { role: 'table', name: 'Numbers of the block' },
          say: 'Every number is Entered, Voided or Not entered. HC360 refuses a number that is already entered, voided, or not issued for that kind.',
        },
        {
          click: { role: 'button', name: 'Return block' },
          say: 'When the counter no longer needs the block, click Return block.',
          wait: { role: 'dialog', name: 'Return the block' },
        },
        {
          click: { role: 'button', name: 'Return' },
          say: 'Every number not entered is voided as returned unused. Enter any paper still to come first.',
          after: 'The block shows Returned.',
          wait: { text: /Returned .* by Gowri Shankar/ },
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the block.',
        },
      ],
    },
    {
      title: 'Check the kit',
      steps: [
        {
          nav: 'Downtime UHIDs',
          say: 'Back on Downtime UHIDs, open the Casualty desk kit.',
          wait: { role: 'table', name: 'Downtime UHID blocks' },
        },
        {
          click: { role: 'row', name: /Casualty desk, kit 1/ },
          say: 'Open kit 1.',
          wait: { role: 'table', name: 'UHIDs of the block' },
        },
        {
          show: { role: 'table', name: 'UHIDs of the block' },
          say: 'An Entered UHID shows the patient and who entered it. A Voided one shows its reason. Void the UHIDs never used, so nothing is left Not entered.',
        },
      ],
    },
  ],
  recap: [
    'The records officer issues UHIDs and numbers before a downtime. Each desk uses its own, in order, with the date and time.',
    'When HC360 is back, enter each paper with its number and the time on it. Old paper needs a second person’s approval.',
    'Check that every number is Entered, Voided or Returned.',
  ],
  check: [
    {
      q: 'A counter has finished with its block of numbers. What does the records officer do?',
      a: 'Click Return block. Every number not entered is voided as returned unused.',
    },
    {
      q: 'A paper is older than its back-entry window. What must happen first?',
      a: 'Ask for a late back-entry. A second person approves it.',
    },
  ],
};
