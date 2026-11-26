// Wave 6 (back office), the HR manager's staff records, part two: the masters that the roster, the employee record
// and attendance read. A shift, a designation, and the attendance terminals screen (nothing is registered on the
// training morning, so the screen is shown as it is and no device is taught). Recorded as the HR manager
// (Kalaiselvi Murthy) at 11:10 am. No setup: the four shifts and the designations are on the training morning.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-hr-shifts-designations-terminals',
  title: 'HR: shifts, designations and attendance terminals',
  role: 'HrManager',
  roleLabel: 'HR manager',
  user: 'hrmanager',
  wave: 6,
  audience: 'For the HR manager and HR executives of Nana Hospitals.',
  intro:
    'Shifts and designations are the lists that the roster and the employee record choose from. Attendance terminals are the devices that record when staff arrive and leave. You keep the lists, and you see the terminals.',
  objectives: [
    'Add a shift with its timings, grace time and overtime.',
    'Add a designation with its staff category and grade.',
    'Read the Attendance terminals screen and know what it holds.',
  ],
  modules: ['hr'],
  covers: ['/hr/shifts', '/hr/designations', '/hr/devices'],
  scenes: [
    {
      title: 'Shifts',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Human resources' },
          say: 'Open Human resources from the menu.',
        },
        {
          nav: 'Shifts',
          say: 'Open the Shifts screen.',
          after: 'The hospital’s shifts are listed with their timing, duration, grace time and status.',
          wait: { role: 'heading', name: 'Shifts' },
        },
        {
          show: { role: 'table', name: 'Shifts' },
          say: 'The roster and attendance use these timings to judge late arrival, early exit and overtime. The night shift ends the next day.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Add shift' },
          say: 'The hospital needs a late evening shift. Click Add shift.',
          wait: { role: 'dialog', name: 'Add shift' },
        },
        {
          fill: [{ role: 'textbox', name: 'Code' }, 'LEV'],
          say: 'Type a short code and the name. Here, LEV and Late evening.',
        },
        {
          fill: [{ role: 'textbox', name: 'Name' }, 'Late evening'],
        },
        {
          fill: [{ role: 'textbox', name: 'Starts' }, '16:00'],
          say: 'Set when the shift starts and ends. Here, 16:00 to 22:00.',
        },
        {
          fill: [{ role: 'textbox', name: 'Ends' }, '22:00'],
        },
        {
          show: { role: 'spinbutton', name: 'Grace for late (minutes)' },
          say: 'Grace for late is the number of minutes after the start before an arrival counts as late. Overtime counts only after the extra minutes set below it.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The Late evening shift is listed with the other shifts. Shifts and designations need no second person’s approval.',
          wait: { role: 'row', name: /LEV.*Late evening/ },
        },
      ],
    },
    {
      title: 'Designations',
      steps: [
        {
          nav: 'Designations',
          say: 'Open the Designations screen.',
          after: 'Each designation has a code, a staff category and a grade.',
          wait: { role: 'heading', name: 'Designations' },
        },
        {
          show: { role: 'table', name: 'Designations' },
          say: 'These posts are used on the employee record, on payslips and in the NABH staffing returns.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Add designation' },
          say: 'The hospital now employs phlebotomists. Click Add designation.',
          wait: { role: 'dialog', name: 'Add designation' },
        },
        {
          fill: [{ role: 'textbox', name: 'Code' }, 'PHLEB'],
          say: 'Type a short code and the name of the post. Here, PHLEB and Phlebotomist.',
        },
        {
          fill: [{ role: 'textbox', name: 'Designation' }, 'Phlebotomist'],
        },
        {
          select: [{ label: 'Staff category' }, 'Paramedical'],
          native: true,
          say: 'Choose the staff category. Payroll reads it when it checks the minimum wage.',
        },
        {
          fill: [{ role: 'spinbutton', name: 'Grade' }, '5'],
          say: 'Enter the grade.',
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'Phlebotomist is listed. You can now choose it on an employee’s record.',
          wait: { role: 'row', name: /PHLEB.*Phlebotomist/ },
        },
      ],
    },
    {
      title: 'Attendance terminals',
      steps: [
        {
          nav: 'Attendance terminals',
          say: 'Open the Attendance terminals screen.',
          after: 'No terminal is registered on the training server, so the list is empty.',
          wait: { text: 'No terminals registered' },
        },
        {
          show: { role: 'heading', name: 'Attendance terminals' },
          say: 'Fingerprint and face terminals send their punches to HC360, or HC360 reads them. Only attendance records are taken. Fingerprints never leave the terminal.',
        },
        {
          show: { role: 'heading', name: 'Connecting a terminal' },
          say: 'This part is for the IT or biomedical team. The terminals stay on the hospital’s network, and they set them up.',
        },
        {
          click: { role: 'button', name: 'Register terminal', nth: 0 },
          say: 'Each terminal is registered with the serial number printed on it. Click Register terminal.',
          wait: { role: 'dialog', name: 'Register terminal' },
        },
        {
          show: { role: 'dialog', name: 'Register terminal' },
          say: 'The form holds the serial number, the name, where it is, and the department. The screen says to register each terminal before it is connected.',
        },
        {
          press: 'Escape',
          say: 'Close the form without saving.',
          wait: { role: 'heading', name: 'Attendance terminals' },
        },
      ],
    },
  ],
  recap: [
    'A shift has a code, timings, a grace time and an overtime rule. The roster and attendance both read it.',
    'A designation has a code, a staff category and a grade. Payroll reads the category for the minimum wage.',
    'Attendance terminals stay on the hospital’s network. The IT team sets them up. Fingerprints never leave the terminal.',
  ],
  check: [
    {
      q: 'What does grace time on a shift decide?',
      a: 'How many minutes after the start an arrival still counts as on time.',
    },
    {
      q: 'Do fingerprints reach HC360 from the attendance terminals?',
      a: 'No. Only attendance records are taken. Fingerprints never leave the terminal.',
    },
  ],
};
