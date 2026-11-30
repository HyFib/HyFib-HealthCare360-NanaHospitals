// Wave 2 (front office and OP billing): the front desk's help-desk screens. The front office overview, an enquiry taken
// and followed up, and the ABHA scan-and-share screen. Recorded as the front office executive (Anitha Krishnan) at
// 11:10 am. Registering and checking in is the video w2-front-office; visitor passes and the queue board are
// w2-front-desk-visitors.

const nav = { role: 'navigation', name: 'Main navigation' };
const enquiry = { role: 'dialog', name: 'Enquiry' };
const newEnquiry = { role: 'dialog', name: 'New enquiry' };

export default {
  id: 'w2-front-desk-enquiries',
  title: 'Front office: the overview, enquiries and ABHA scan and share',
  role: 'FrontOffice',
  roleLabel: 'Front office',
  user: 'frontoffice',
  wave: 2,
  audience: 'For front office executives at the help desk and the registration desk of Nana Hospitals.',
  intro:
    'The front desk answers questions as well as registering patients. This video shows the front office overview, how to record and follow up an enquiry, and the screen for patients who share their ABHA.',
  objectives: [
    'Read the front office overview.',
    'Record an enquiry and follow it up until it is resolved.',
    'Read the ABHA scan and share screen, and say what the desk does with a share.',
  ],
  modules: ['front-office', 'interop'],
  covers: ['/front-office', '/front-office/enquiries', '/front-office/abha-shares'],
  setup: async ({ api }) => {
    // The hospital has switched ABDM on, so the ABHA scan and share screen is in the menu (it starts off). Done by the
    // administrator, who is signed out again at once.
    const admin = await api('admin');
    await admin.put('/api/v1/admin/features/abdm', { enabled: true });
    await admin.post('/api/v1/auth/logout');

    // Made earlier this morning at the desk: a phone enquiry about an insurance card, still open.
    const desk = await api('frontoffice');
    await desk.post('/api/v1/front-office/enquiries', {
      name: 'Gopal Chandran',
      phone: '9000003001',
      type: 'Insurance',
      channel: 'Phone',
      details: 'Asks whether his employer’s health insurance card can be used for an admission.',
      status: 'Open',
      response: null,
      patientId: null,
      version: null,
    });
    await desk.post('/api/v1/auth/logout');
  },
  scenes: [
    {
      title: 'The front office overview',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Front office' },
          say: 'Open Front office from the menu.',
        },
        {
          nav: 'Overview',
          say: 'Then choose Overview.',
          after: 'The overview counts today’s registrations, visits, waiting tokens, enquiries and visitors.',
          wait: { role: 'button', name: /^Open enquiries/ },
          result: { role: 'button', name: /^Waiting now/ },
        },
        {
          show: { role: 'button', name: /^Open enquiries/ },
          say: 'Open enquiries counts the questions not yet answered. Click a tile to open its screen.',
          zoom: 1.3,
        },
        {
          show: { role: 'button', name: /^Visitors inside/ },
          say: 'Visitors inside counts the passes that are active now. The numbers change as the desk works.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'Take an enquiry and follow it up',
      steps: [
        {
          nav: 'Enquiries',
          say: 'Patients and families ask the desk many questions. Open Enquiries.',
          after: 'Gopal Chandran phoned this morning, and his question is still open.',
          wait: { role: 'row', name: /Gopal Chandran/ },
          result: { role: 'row', name: /Gopal Chandran/ },
        },
        {
          show: { role: 'tablist' },
          say: 'The tabs sort enquiries by status: Open, In progress, Resolved and Converted. Search finds a caller by name or phone.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'New enquiry' },
          say: 'A visitor asks about an appointment. Click New enquiry.',
          wait: newEnquiry,
        },
        {
          fill: [{ within: newEnquiry, label: 'Name' }, 'Meenakshi Sundaram'],
          say: 'Type the name of the person who asks.',
          zoom: 1.3,
        },
        {
          fill: [{ within: newEnquiry, label: 'Phone' }, '9000003055'],
          say: 'Then the phone number, so the desk can call back.',
          zoom: 1.3,
        },
        {
          select: [{ within: newEnquiry, label: 'About' }, 'Appointment'],
          native: true,
          say: 'Choose what the enquiry is about.',
          zoom: 1.3,
        },
        {
          fill: [{ within: newEnquiry, label: 'What did they ask?' }, 'Wants an appointment with Dr. Arjun Mehta this week.'],
          say: 'Write what she asked.',
          zoom: 1.3,
        },
        {
          fill: [{ within: newEnquiry, label: 'Answer given / action taken' }, 'Checking the free slots. Will call her back.'],
          say: 'Write the answer given, or the action taken.',
          zoom: 1.3,
        },
        {
          select: [{ within: newEnquiry, label: 'Status' }, 'In progress'],
          native: true,
          say: 'The answer is not complete yet, so choose In progress.',
          zoom: 1.3,
        },
        {
          show: { within: newEnquiry, role: 'button', name: 'Register as patient' },
          say: 'If the caller wants to be seen, Register as patient opens Register patient with the name and phone already typed.',
          zoom: 1.3,
        },
        {
          click: { within: newEnquiry, role: 'button', name: 'Save' },
          say: 'Click Save.',
        },
        {
          click: { role: 'tab', name: 'In progress' },
          say: 'Open the In progress tab.',
          after: 'Meenakshi Sundaram is listed, with the status In progress.',
          wait: { role: 'row', name: /Meenakshi Sundaram/ },
          result: { role: 'row', name: /Meenakshi Sundaram/ },
        },
        {
          click: { role: 'tab', name: 'Open' },
          say: 'Now go back to the Open tab, and follow up Gopal Chandran’s question.',
          wait: { role: 'row', name: /Gopal Chandran/ },
        },
        {
          click: { role: 'row', name: /Gopal Chandran/ },
          say: 'Click his row.',
          wait: enquiry,
        },
        {
          fill: [
            { within: enquiry, label: 'Answer given / action taken' },
            'Told him to bring the card. The insurance desk will check it at admission.',
          ],
          say: 'Write the answer you gave him.',
          zoom: 1.3,
        },
        {
          select: [{ within: enquiry, label: 'Status' }, 'Resolved'],
          native: true,
          say: 'Then choose Resolved.',
          zoom: 1.3,
        },
        {
          click: { within: enquiry, role: 'button', name: 'Save' },
          say: 'Click Save.',
        },
        {
          click: { role: 'tab', name: 'Resolved' },
          say: 'Open the Resolved tab.',
          after: 'Gopal Chandran’s enquiry is here, with his answer kept on the record.',
          wait: { role: 'row', name: /Gopal Chandran/ },
          result: { role: 'row', name: /Gopal Chandran/ },
        },
      ],
    },
    {
      title: 'ABHA scan and share',
      steps: [
        {
          // The menu reads the hospital's switches when the page loads: load it again so it shows the screen.
          before: async ({ page, quiet }) => {
            await page.reload();
            await quiet();
          },
          nav: 'ABHA scan and share',
          say: 'Patients can scan the hospital’s QR code with their ABHA app. Open ABHA scan and share.',
          after: 'No one has shared their ABHA yet today. This list updates on its own.',
          wait: { text: 'No one has shared their ABHA today' },
          result: { role: 'table', name: 'ABHA profiles shared today' },
        },
        {
          show: { role: 'table', name: 'ABHA profiles shared today' },
          say: 'Each patient who scans gets a token, and joins this list. It shows their name, age and masked phone, and the ABHA address.',
          zoom: 1.2,
        },
        {
          show: { role: 'heading', name: 'ABHA scan and share', level: 1 },
          say: 'A patient HC360 knows is matched to the record, and the Record column names it. For anyone else, Register opens the registration form filled in from the ABHA.',
          zoom: 1.2,
        },
        {
          show: { role: 'heading', name: 'ABHA scan and share', level: 1 },
          say: 'When the patient is registered, click Done. Take off queue removes a share without registering, and a new scan gets a new token.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'The overview counts today’s enquiries, visitors, visits and waiting tokens.',
    'Record every enquiry with the answer given, and set its status: Open, In progress or Resolved.',
    'On ABHA scan and share, a patient HC360 knows is matched to the record. Register anyone else, then click Done.',
  ],
  check: [
    {
      q: 'A caller’s question is answered only in part. Which status do you choose?',
      a: 'In progress. Choose Resolved when the question is fully answered.',
    },
    {
      q: 'A patient who shared their ABHA is already known to the hospital. What does the screen show?',
      a: 'The Record column names the patient’s record. Open record shows it, and Done takes the share off the list once the patient is dealt with.',
    },
  ],
};
