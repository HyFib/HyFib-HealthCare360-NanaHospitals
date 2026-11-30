// Wave 2 (front office and OP billing): who may enter the wards, and what the waiting hall sees. A visitor pass
// issued and closed, with the attendant rule, and the queue board. Recorded as the front office executive (Anitha
// Krishnan) at 11:10 am. Registering is w2-front-office; the overview, enquiries and ABHA are w2-front-desk-enquiries.

const nav = { role: 'navigation', name: 'Main navigation' };
const issue = { role: 'dialog', name: 'Issue visitor pass' };

export default {
  id: 'w2-front-desk-visitors',
  title: 'Front office: visitor passes and the queue board',
  role: 'FrontOffice',
  roleLabel: 'Front office',
  user: 'frontoffice',
  wave: 2,
  audience: 'For front office executives at the registration desk and the ward entrance of Nana Hospitals.',
  intro:
    'The front desk controls who goes into the wards, and shows the waiting hall whose turn it is. This video shows visitor passes and the queue board.',
  objectives: [
    'Issue a visitor or attendant pass, and close it.',
    'Open the queue board for the waiting hall, and say what it shows and what it hides.',
  ],
  modules: ['front-office'],
  covers: ['/front-office/visitors', '/display/queue'],
  setup: async ({ api }) => {
    // Made earlier this morning at the desk: an attendant pass for Fatima Begum, who is in bed GWF-01.
    const desk = await api('frontoffice');
    const found = await desk.get('/api/v1/patients?search=Fatima%20Begum&pageSize=5');
    const fatima = (found.items ?? found).find((p) => p.fullName === 'Fatima Begum');
    await desk.post('/api/v1/front-office/visitor-passes', {
      patientId: fatima.id,
      visitorName: 'Rukhsana Begum',
      phone: null,
      relation: 'Daughter',
      idProofType: null,
      idProofNumber: null,
      purpose: 'Stays with the patient',
      location: 'GWF-01',
      isAttendant: true,
      validHours: 24,
    });
    await desk.post('/api/v1/auth/logout');
  },
  scenes: [
    {
      title: 'Issue and close a visitor pass',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Front office' },
          say: 'Open Front office from the menu.',
        },
        {
          nav: 'Visitor passes',
          say: 'Visitors go into the wards only with a pass. Open Visitor passes.',
          after: 'Rukhsana Begum has an attendant pass for Fatima Begum, in bed GWF-01.',
          wait: { role: 'row', name: /Rukhsana Begum/ },
          result: { role: 'row', name: /Rukhsana Begum/ },
        },
        {
          show: { role: 'switch', name: 'Active passes only' },
          say: 'The list shows active passes only. Turn this switch off to see closed and expired passes.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Issue pass' },
          say: 'Fatima’s son comes to visit. Click Issue pass.',
          wait: issue,
        },
        {
          fill: [{ within: issue, label: 'Patient being visited' }, 'Fatima'],
          say: 'Type the patient’s name.',
          wait: { role: 'option', name: /Fatima Begum/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Fatima Begum/ },
          say: 'Choose Fatima Begum.',
          zoom: 1.3,
        },
        {
          fill: [{ within: issue, label: 'Visitor name' }, 'Salim Ahmed'],
          say: 'Type the visitor’s name.',
          zoom: 1.3,
        },
        {
          fill: [{ within: issue, label: 'Ward / bed' }, 'GWF-01'],
          say: 'Type the ward and bed.',
          zoom: 1.3,
        },
        {
          select: [{ within: issue, label: 'ID proof' }, 'Voter ID'],
          native: true,
          say: 'Ask for an ID proof, and choose its kind.',
          zoom: 1.3,
        },
        {
          fill: [{ within: issue, label: 'ID number' }, 'ABC1234567'],
          say: 'Type its number. HC360 keeps only the last 4 characters.',
          zoom: 1.3,
        },
        {
          show: { within: issue, role: 'switch', name: 'Attendant (stays with the in-patient)' },
          say: 'Turn on Attendant only for someone who stays with the in-patient. A patient may have one active attendant pass, so HC360 refuses a second.',
          zoom: 1.3,
        },
        {
          show: { within: issue, role: 'combobox', name: 'Valid for' },
          say: 'A visitor’s pass is valid for 4 hours. An attendant’s pass is valid for 1 day.',
          zoom: 1.3,
        },
        {
          click: { within: issue, role: 'button', name: 'Issue and print' },
          say: 'Click Issue and print. The pass is printed from the browser’s print window.',
          after: 'The pass is issued with its pass number, and listed as Active.',
          wait: { role: 'row', name: /Salim Ahmed/ },
          result: { role: 'row', name: /Salim Ahmed/ },
        },
        {
          click: { within: { role: 'row', name: /Salim Ahmed/ }, role: 'button', name: 'Check out' },
          say: 'When Salim Ahmed leaves, click Check out on his row.',
        },
        {
          click: { role: 'switch', name: 'Active passes only' },
          say: 'Turn off Active passes only to see closed passes.',
          after: 'Salim Ahmed’s pass is listed as Checked out.',
          wait: { role: 'row', name: /Salim Ahmed.*Checked out/ },
          result: { role: 'row', name: /Salim Ahmed.*Checked out/ },
        },
        {
          show: { within: { role: 'row', name: /Rukhsana Begum/ }, role: 'button', name: 'Revoke pass' },
          say: 'Revoke pass cancels a pass that is still active. HC360 asks you to confirm first.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'The queue board for the waiting hall',
      steps: [
        {
          nav: 'Queue display board',
          say: 'The waiting hall has a screen that shows the tokens. Open Queue display board.',
          after: 'The setup asks which departments this screen shows.',
          wait: { role: 'heading', name: 'Queue display setup', level: 1 },
        },
        {
          click: { role: 'checkbox', name: 'General Medicine' },
          say: 'Choose General Medicine. You can choose more than one department.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Start display' },
          say: 'Click Start display. The choice is kept in the link, so the hall’s computer can bookmark it.',
          after: 'The board shows GM-009, now being served in OPD-01, and the tokens that are next.',
          wait: { text: 'GM-009' },
          result: { role: 'region', name: 'General Medicine' },
        },
        {
          show: { text: 'Vimala R.' },
          say: 'The board shows a first name and the initial of the last name only. A restricted patient shows as initials. It shows no UHID.',
          zoom: 1.4,
        },
        {
          show: { text: /waiting/ },
          say: 'It also shows the next tokens and how many are waiting. When the desk calls a token, the board chimes and announces it.',
          zoom: 1.4,
        },
        {
          show: { role: 'button', name: 'Turn voice off' },
          say: 'The speaker button turns the voice off. Full screen fills the hall’s screen. The computer must stay signed in.',
          zoom: 1.4,
        },
      ],
    },
  ],
  recap: [
    'Record every enquiry with the answer given, and set its status: Open, In progress or Resolved.',
    'A pass lets a visitor into the ward. A patient may have only one active attendant pass. Check a visitor out when they leave.',
    'The queue board shows tokens, rooms and masked names for the hall. It never shows a UHID.',
  ],
  check: [
  ],
  recap: [
    'A pass lets a visitor into the ward. HC360 keeps only the last 4 characters of the ID number.',
    'A patient may have only one active attendant pass. Check a visitor out when they leave.',
    'The queue board shows tokens, rooms and masked names for the hall. It never shows a UHID.',
  ],
  check: [
    {
      q: 'A patient already has an active attendant pass. A relative asks to stay as a second attendant. What do you do?',
      a: 'Check out the first attendant’s pass before you issue another. HC360 refuses a second active attendant pass.',
    },
    {
      q: 'What does the queue board show for a patient who is being served?',
      a: 'The token, the room, and the first name with the initial of the last name. It shows no UHID.',
    },
  ],
};
