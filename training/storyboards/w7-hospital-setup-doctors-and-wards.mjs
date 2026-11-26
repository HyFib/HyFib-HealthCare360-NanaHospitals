// Wave 7 (insights), the hospital administrator's masters, second part: the doctors and clinical staff, and the wards,
// rooms and beds. Recorded as the hospital administrator (Rekha) at 11:10 am. The first part
// (w7-hospital-setup-organisation) teaches the facility, the departments and the specialities. The real changes: a
// doctor is made available for video consultations, and two beds with oxygen points are added to the male ward and
// then seen on the bed board. Dr. Arjun Mehta's editor is only shown (closed without a change) for the rule on a
// doctor who signs in to HC360.

const nav = { role: 'navigation', name: 'Main navigation' };
const arjun = { role: 'dialog', name: 'Dr. Arjun Mehta' };
const meera = { role: 'dialog', name: 'Dr. Meera Pillai' };
const editWard = { role: 'dialog', name: 'Edit General Ward — Male' };
const bulk = { role: 'dialog', name: 'Add beds to General Ward — Male' };

export default {
  id: 'w7-hospital-setup-doctors-and-wards',
  title: 'Hospital setup: doctors, wards and beds',
  role: 'HospitalAdmin',
  roleLabel: 'Hospital administrator',
  user: 'hospitaladmin',
  wave: 7,
  audience: 'For the hospital administrators of Nana Hospitals.',
  intro:
    'Appointments, prescriptions and admissions all read two more masters: the doctors, and the wards with their beds. This video shows how to keep both right.',
  objectives: [
    'Find a doctor, change their booking options, and know which changes wait for a second person.',
    'Read a ward’s tariff, rooms and beds.',
    'Add beds to a ward and see them on the bed board.',
  ],
  modules: ['masters', 'inpatient'],
  covers: ['/setup/practitioners', '/inpatient/setup'],
  scenes: [
    {
      title: 'Doctors and clinical staff',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Hospital setup' },
          say: 'Open Hospital setup.',
        },
        {
          nav: 'Doctors and clinical staff',
          say: 'Choose Doctors and clinical staff.',
          after: 'Six doctors are listed, each with a code, a department, the fees and how patients can book.',
          wait: { role: 'row', name: /^Dr. Vikram Rao/ },
        },
        {
          show: { role: 'columnheader', name: 'Fee (new / follow-up)' },
          say: 'The fees are what the front office charges for a new visit and for a follow-up. Appointments are booked at the same fees.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Search' }, 'Mehta'],
          say: 'Find a person by name, code or registration number. Type Mehta.',
        },
        {
          click: { role: 'row', name: /^Dr. Arjun Mehta/ },
          say: 'Open Dr. Arjun Mehta. He signs in to HC360 with his own account.',
          wait: { role: 'dialog', name: 'Dr. Arjun Mehta' },
        },
        {
          show: { within: arjun, label: 'Registration number' },
          say: 'The council registration number is printed under his signature on prescriptions and discharge summaries.',
          zoom: 1.3,
        },
        {
          show: { text: /signs in as Dr. Arjun Mehta/, exact: false },
          say: 'Because he signs in, a new registration number, HPR ID or signature waits for another administrator. The rest saves at once.',
          zoom: 1.3,
        },
        {
          click: { within: arjun, role: 'button', name: 'Close' },
          say: 'Close the record without a change.',
        },
        {
          fill: [{ label: 'Search' }, 'Pillai'],
          say: 'Now find Dr. Meera Pillai.',
        },
        {
          click: { role: 'row', name: /^Dr. Meera Pillai/ },
          say: 'Open her record.',
          wait: { role: 'dialog', name: 'Dr. Meera Pillai' },
        },
        {
          show: { within: meera, label: 'Fee for a new visit (₹)' },
          say: 'A fee you change waits for someone else who approves prices. Until then, HC360 charges the fee in force.',
          zoom: 1.3,
        },
        {
          click: { within: meera, role: 'switch', name: 'Offers video consultations' },
          say: 'Dr. Pillai now sees patients by video. Switch on Offers video consultations.',
          zoom: 1.3,
        },
        {
          click: { within: meera, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'Dr. Pillai now has a Video badge beside Online. Patients can book a video consultation with her.',
          wait: { role: 'row', name: /Meera Pillai.*Video/ },
        },
      ],
    },
    {
      title: 'Wards, rooms and beds',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'In-patients' },
          say: 'Wards and beds are under In-patients. Open it.',
        },
        {
          nav: 'Wards and beds',
          say: 'Choose Wards and beds.',
          after: 'Seven wards are listed, each with its beds, bed tariff and status.',
          wait: { role: 'heading', name: 'Wards and beds' },
        },
        {
          show: { role: 'row', name: /^General Ward — Female/ },
          say: 'The Beds column shows occupied beds over all beds. General Ward — Female has one patient in twelve beds.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Edit ward' },
          say: 'The male ward is selected. Click Edit ward.',
          wait: { role: 'dialog', name: 'Edit General Ward — Male' },
        },
        {
          show: { within: editWard, label: 'Admits' },
          say: 'Admits limits the ward to male patients. Admission offers a bed here only to a patient it suits.',
          zoom: 1.3,
        },
        {
          show: { within: editWard, label: 'Bed tariff (charged per day)' },
          say: 'The bed tariff is charged for every day a patient stays in the ward. Changing it re-prices new stays only.',
          zoom: 1.3,
        },
        {
          show: { within: editWard, role: 'switch', name: 'Ward is open' },
          say: 'Close a ward only after its patients are moved out. HC360 refuses to close a ward with occupied or reserved beds.',
          zoom: 1.3,
        },
        {
          click: { within: editWard, role: 'button', name: 'Cancel' },
          say: 'Cancel without a change.',
        },
        {
          click: { role: 'row', name: /^Semi-Private Ward/ },
          say: 'Now choose the Semi-Private Ward.',
          wait: { role: 'heading', name: 'Semi-Private Ward' },
        },
        {
          show: { role: 'table', name: 'Rooms' },
          say: 'Private and semi-private wards have rooms. An open ward has none. A room can be marked as an isolation room.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /^General Ward — Male/ },
          say: 'Choose the male ward again. It has twelve beds.',
          wait: { role: 'heading', name: 'General Ward — Male' },
        },
        {
          click: { role: 'button', name: 'Add many beds' },
          say: 'The ward needs two more beds. Click Add many beds.',
          wait: { role: 'dialog', name: 'Add beds to General Ward — Male' },
        },
        {
          fill: [{ within: bulk, label: 'How many' }, '2'],
          say: 'Type how many. HC360 continues the numbers of the ward.',
          after: 'It will create two beds: GWM-13 and GWM-14.',
          wait: { text: /GWM-13, GWM-14/, exact: false },
          zoom: 1.3,
        },
        {
          click: { within: bulk, role: 'switch', name: 'Oxygen point at every bed' },
          say: 'Both beds have an oxygen point. Switch it on.',
          zoom: 1.3,
        },
        {
          click: { within: bulk, role: 'button', name: 'Add 2 beds' },
          say: 'Click Add 2 beds.',
          after: 'GWM-13 and GWM-14 are in the list, vacant, with an oxygen point.',
          wait: { role: 'row', name: /GWM-14/ },
        },
        {
          nav: 'Bed board',
          say: 'Open the Bed board.',
          after: 'The new beds are there, ready for a patient.',
          wait: { role: 'button', name: 'Bed GWM-14, vacant' },
        },
        {
          show: { role: 'button', name: 'Bed GWM-14, vacant' },
          say: 'Bed status, such as vacant or occupied, is managed on the bed board, not in setup.',
          zoom: 1.6,
        },
      ],
    },
  ],
  recap: [
    'The registration number and signature print on documents. For a doctor who signs in, a change waits for another administrator.',
    'A fee change waits for someone else who approves prices. The fee in force is charged until then.',
    'Add many beds adds a ward’s beds in one step, and they appear on the bed board.',
  ],
  check: [
    {
      q: 'You correct the registration number of a doctor who signs in to HC360. When does it take effect?',
      a: 'After another administrator approves it. The rest of the record saves at once.',
    },
    {
      q: 'Where do you mark a bed as occupied or vacant?',
      a: 'On the bed board. Wards and beds only sets up the ward, its rooms and its beds.',
    },
  ],
};
