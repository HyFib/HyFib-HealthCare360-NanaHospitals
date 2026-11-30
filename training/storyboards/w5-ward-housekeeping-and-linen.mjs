// Wave 5 (in-patient care goes live): the ward's side of a clean, safe bed. A bed waiting to be cleaned after a
// discharge (Sunita Devi left Semi-Private Ward bed SPW-01 at 10:47 am), the housekeeping rounds the ward asks for and
// sees, and the ward's linen: soiled returns, and infected linen marked. Recorded as the staff nurse Deepa Raman at
// 11:10 am. Setup: the quality manager sets up one cleaning area, and the store keeper puts linen on the female ward.

const nav = { role: 'navigation', name: 'Main navigation' };
const support = { role: 'group', name: 'Support services' };
const soiled = { role: 'dialog', name: 'Soiled linen from a ward' };

export default {
  id: 'w5-ward-housekeeping-and-linen',
  title: 'Wards: bed cleaning, housekeeping rounds and linen',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  desk: true,
  wave: 5,
  audience: 'For the staff nurses of the wards of Nana Hospitals.',
  intro:
    'A bed is ready for the next patient only when it is clean. This video shows the ward’s side of that: a bed waiting to be cleaned after a discharge, a cleaning that the ward asks for, and the ward’s linen.',
  objectives: [
    'Follow a bed from a discharge to a clean, vacant bed.',
    'Ask housekeeping for a cleaning, and read its response time.',
    'Record soiled linen from the ward, and mark infected linen.',
  ],
  modules: ['inpatient', 'housekeeping', 'linen'],
  covers: ['/inpatient/housekeeping', '/housekeeping', '/linen'],
  setup: async ({ api }) => {
    const nurse = await api('nurse');
    const wards = await nurse.get('/api/v1/linen/wards');
    const female = wards.find((w) => /Female/.test(w.name));
    // The quality manager sets up one area to be cleaned on a schedule.
    const quality = await api('quality');
    await quality.post('/api/v1/housekeeping/areas', {
      code: 'GWF-ROOMS',
      name: 'Female ward patient rooms',
      wardId: female.id,
      riskZone: 'Moderate',
      frequency: 'Daily',
      timesPerDay: 2,
      weekDays: null,
      checklist: ['Floors mopped', 'Bed rails and lockers wiped', 'Bins emptied'],
      isActive: true,
      version: null,
    });
    // The store keeper receives new linen and issues part of it to the female ward, so that the ward has linen to send back.
    const keeper = await api('storekeeper');
    const items = await keeper.get('/api/v1/linen/items');
    const sheet = items.find((i) => i.code === 'BEDSHEET');
    const gown = items.find((i) => i.code === 'GOWN');
    const lines = (a, b) => [
      { linenItemId: sheet.id, quantity: a },
      { linenItemId: gown.id, quantity: b },
    ];
    const move = (body) =>
      keeper.post('/api/v1/linen/movements', {
        wardId: null,
        infected: false,
        process: null,
        temperatureC: null,
        holdMinutes: null,
        condemnReason: null,
        from: null,
        notes: null,
        ...body,
      });
    await move({ kind: 'Received', lines: lines(100, 60) });
    await move({ kind: 'Issued', wardId: female.id, lines: lines(40, 24) });
    await keeper.post('/api/v1/linen/par', { wardId: female.id, lines: lines(40, 24) });
  },
  scenes: [
    {
      title: 'A bed waiting to be cleaned',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'In-patients' },
          say: 'First, a bed after a discharge. Open In-patients from the menu.',
        },
        {
          click: { within: { role: 'group', name: 'In-patient' }, role: 'button', name: 'Housekeeping' },
          say: 'Then choose Housekeeping.',
          after: 'The screen lists the beds waiting for cleaning. Bed SPW-01 waits, after a discharge.',
          wait: { role: 'row', name: /SPW-01/ },
          result: { role: 'table', name: 'Beds to clean' },
        },
        {
          show: { role: 'table', name: 'Beds to clean' },
          say: 'A bed joins this list on its own after a discharge, a transfer or a repair. The oldest waits at the top. The target is 60 minutes. A late bed shows the word late.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'row', name: /SPW-01/ }, role: 'button', name: 'Start' },
          say: 'When housekeeping begins, click Start.',
          after: 'The status changes to the time the cleaning started.',
          wait: { text: /Cleaning since/ },
        },
        {
          click: { within: { role: 'row', name: /SPW-01/ }, role: 'button', name: 'Mark clean' },
          say: 'When the bed is clean, click Mark clean.',
          wait: { role: 'heading', name: /^Mark SPW-01 as clean/ },
        },
        {
          fill: [{ label: 'Cleaning note' }, 'Mattress wiped, linen changed'],
          say: 'Write what was done. The note is optional.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Mark clean', last: true },
          say: 'Confirm. The bed becomes vacant at once, and appears on the admission desk. Until then, the bed is not offered to a new patient.',
          after: 'The list is empty: the bed is clean and vacant.',
          wait: { text: 'No beds waiting for cleaning' },
        },
      ],
    },
    {
      title: 'Housekeeping rounds',
      steps: [
        {
          click: { within: support, role: 'button', name: 'Housekeeping' },
          say: 'Next, cleaning beyond the beds. Open Housekeeping, under Support services.',
          after: 'Three tabs: Requests, Today’s schedule and Areas. The Requests tab is empty now.',
          wait: { role: 'button', name: 'Ask for a cleaning' },
        },
        {
          click: { role: 'button', name: 'Ask for a cleaning' },
          say: 'Spilled blood on the ward? Click Ask for a cleaning.',
          wait: { role: 'dialog', name: 'Ask for a cleaning' },
        },
        {
          fill: [{ label: 'Where' }, 'Female ward, corridor by bed GWF-01'],
          say: 'Spill is already chosen. The other kinds are Terminal cleaning and Routine. Say where it is.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Send' },
          say: 'Click Send. Housekeeping is told at once.',
          after: 'The request waits in the list. Its response shows Nobody yet, against a target of 15 minutes.',
          wait: { role: 'row', name: /Spill.*Nobody yet/ },
          result: { role: 'table', name: 'Cleaning asked for' },
        },
        {
          show: { role: 'table', name: 'Cleaning asked for' },
          say: 'The target is 15 minutes for a spill, an hour for a terminal cleaning, and two hours for anything else. A late request shows Late. A supervisor who did not do the cleaning must verify it.',
          zoom: 1.2,
        },
        {
          click: { role: 'tab', name: "Today's schedule" },
          say: 'Open Today’s schedule.',
          after: 'Female ward patient rooms is cleaned twice a day. Both cleanings show Not yet, with a Record button. A supervisor who did not do the cleaning verifies it.',
          wait: { role: 'table', name: 'Scheduled cleaning' },
          result: { role: 'table', name: 'Scheduled cleaning' },
        },
      ],
    },
    {
      title: 'Linen',
      steps: [
        {
          click: { within: support, role: 'button', name: 'Linen and laundry' },
          say: 'Now the ward’s linen. Open Linen and laundry.',
          after: 'The Stock tab counts each linen item in pieces: in the store, on the wards, at the laundry and infected.',
          wait: { role: 'table', name: 'Linen stock' },
          result: { role: 'table', name: 'Linen stock' },
        },
        {
          click: { role: 'button', name: 'Soiled linen from a ward' },
          say: 'A ward may record only two things: soiled linen sent back, and linen lost. Click Soiled linen from a ward.',
          wait: soiled,
        },
        {
          select: [{ label: 'Ward' }, 'General Ward — Female'],
          native: true,
          say: 'Choose your ward.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Bed sheet' }, '6'],
          say: 'Count the pieces in the bag. Here, 6 bed sheets.',
          zoom: 1.3,
        },
        {
          click: { within: soiled, role: 'button', name: 'Record' },
          say: 'Click Record. A ward cannot send back more than it holds.',
          after: 'The stock shows 6 bed sheets at the laundry. The ward now holds 34 of its 40, and shows 6 short.',
          wait: { role: 'row', name: /^Bed sheet 60 34 6/ },
          result: { role: 'table', name: 'Linen stock' },
        },
        {
          click: { role: 'button', name: 'Soiled linen from a ward' },
          say: 'Linen from an isolation room is different. Open the same window again.',
          wait: soiled,
        },
        {
          select: [{ label: 'Ward' }, 'General Ward — Female'],
          native: true,
          say: 'Choose your ward.',
          zoom: 1.3,
        },
        {
          click: { role: 'checkbox', name: /^Infected/ },
          say: 'Tick Infected for linen from an isolation room, or soaked in blood or body fluids. It is kept apart at the laundry.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Patient gown' }, '2'],
          say: 'Count the pieces. Here, 2 patient gowns.',
          zoom: 1.3,
        },
        {
          click: { within: soiled, role: 'button', name: 'Record' },
          say: 'Click Record. The laundry washes infected linen only by thermal disinfection.',
          wait: { role: 'row', name: /^Patient gown 36 22/ },
        },
        {
          click: { role: 'tab', name: 'Movements' },
          say: 'Open the Movements tab.',
          after: 'Both returns are listed with their number, the pieces, the time and your name. The infected one is marked Infected.',
          wait: { role: 'row', name: /Infected.*Patient gown 2/ },
          result: { role: 'table', name: 'Linen movements' },
        },
      ],
    },
  ],
  recap: [
    'A bed leaves the Housekeeping list only when you click Mark clean. Then it is vacant, and the admission desk sees it.',
    'Ask housekeeping with Ask for a cleaning. A spill has a target of 15 minutes, and a supervisor verifies every cleaning.',
    'A ward records only soiled returns and losses. Tick Infected for isolation or blood-soaked linen.',
  ],
  check: [
    {
      q: 'What happens when you click Mark clean on a bed in the Housekeeping list?',
      a: 'The bed becomes vacant at once and appears on the admission desk. Until then it is not offered to a new patient.',
    },
    {
      q: 'What may a ward record on the Linen and laundry screen?',
      a: 'Only soiled linen sent back, and linen lost. It ticks Infected for isolation or blood-soaked linen, which the laundry keeps apart and washes by thermal disinfection.',
    },
  ],
};
