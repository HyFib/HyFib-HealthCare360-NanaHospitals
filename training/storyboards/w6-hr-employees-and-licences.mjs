// Wave 6 (back office), the HR manager's staff records, part one: the employee record and the licences. Finding an
// employee, the privacy rule for pay details, adding an employee, recording a nurse's council registration, and
// watching the licences that are near their expiry. Recorded as the HR manager (Kalaiselvi Murthy) at 11:10 am.
// Setup: two licences near expiry (Deepa Raman's nursing council registration and Lalitha Venkatesh's BLS
// certificate), as HR would have entered them at go-live. No licence is on the training morning.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-hr-employees-and-licences',
  title: 'HR: employee records and professional licences',
  role: 'HrManager',
  roleLabel: 'HR manager',
  user: 'hrmanager',
  wave: 6,
  audience: 'For the HR manager and HR executives of Nana Hospitals.',
  intro:
    'The employee record is the base of everything else in HR: leave, the roster, attendance and pay all read it. Licences matter as much. A nurse or doctor with an expired council registration is a risk to patients and to the hospital.',
  objectives: [
    'Find an employee and read the record, knowing which details are masked.',
    'Add a new employee and record a council registration with its expiry date.',
    'Find the licences that are near expiry and update one after renewal.',
  ],
  modules: ['hr'],
  covers: ['/hr/employees', '/hr/credentials'],
  setup: async ({ api }) => {
    const hr = await api('hrmanager');
    const list = await hr.get('/api/v1/hr/employees?pageSize=100');
    const people = list.items ?? list;
    const byName = (name) => people.find((p) => p.fullName === name);
    const deepa = byName('Deepa Raman');
    const lalitha = byName('Lalitha Venkatesh');
    await hr.post(`/api/v1/hr/employees/${deepa.id}/credentials`, {
      type: 'NursingCouncil',
      name: 'Tamil Nadu Nurses and Midwives Council',
      number: 'TNNMC-31204',
      issuingAuthority: 'Tamil Nadu Nurses and Midwives Council',
      issuedOn: '2021-12-10',
      expiresOn: '2026-12-09',
      fileId: null,
      notes: null,
    });
    await hr.post(`/api/v1/hr/employees/${lalitha.id}/credentials`, {
      type: 'BLS',
      name: 'Basic life support',
      number: 'BLS-55871',
      issuingAuthority: null,
      issuedOn: '2024-11-24',
      expiresOn: '2026-11-24',
      fileId: null,
      notes: null,
    });
  },
  scenes: [
    {
      title: 'Find an employee and read the record',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Human resources' },
          say: 'Open Human resources from the menu.',
        },
        {
          nav: 'Employees',
          say: 'Open the Employees screen.',
          after: 'Every employee on the rolls is listed, with the code, the department, the employment type and the status.',
          wait: { role: 'heading', name: 'Employees' },
        },
        {
          show: { role: 'table', name: 'Employees' },
          say: 'The Mobile column shows only part of each number. Staff phone numbers are masked in the list.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'searchbox', name: 'Search' }, 'Deepa'],
          say: 'To find someone, type a name or an employee code in Search. Here, Deepa.',
          wait: { role: 'row', name: /Deepa Raman/ },
        },
        {
          click: { role: 'row', name: /Deepa Raman/ },
          say: 'Click the row to open the record.',
          after: 'The record has tabs: Details, Pay and statutory, Credentials, Leave and more.',
          wait: { role: 'heading', name: 'Deepa Raman' },
        },
        {
          click: { role: 'tab', name: 'Pay and statutory' },
          say: 'Open the Pay and statutory tab.',
          after: 'The screen says that the account, the IFSC and the PAN are stored encrypted and only ever shown masked.',
          wait: { text: /stored encrypted and only ever shown masked/ },
        },
        {
          show: { role: 'button', name: 'Change payment details' },
          say: 'A change of bank details is asked for, not made at once. Someone else who approves payroll decides it, never the employee.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'Add an employee and record a licence',
      steps: [
        {
          click: { role: 'button', name: 'All employees' },
          say: 'To go back to the list, click All employees.',
          wait: { role: 'button', name: 'Add employee' },
        },
        {
          click: { role: 'button', name: 'Add employee' },
          say: 'To take on a new member of staff, click Add employee.',
          after: 'The employee code is issued on saving.',
          wait: { role: 'heading', name: 'Add employee' },
        },
        {
          fill: [{ role: 'textbox', name: 'First name' }, 'Meenakshi'],
          say: 'Type the first name and the surname. Here, Meenakshi Sundaram.',
        },
        {
          fill: [{ role: 'textbox', name: 'Last name / surname' }, 'Sundaram'],
        },
        {
          select: [{ label: 'Department' }, 'General Medicine'],
          native: true,
          say: 'Choose the department and the designation. Here, General Medicine and Staff Nurse.',
        },
        {
          select: [{ label: 'Designation' }, 'Staff Nurse'],
          native: true,
          say: 'The joining date starts as today, and the status as On probation.',
        },
        {
          fill: [{ role: 'textbox', name: 'PAN' }, 'ABCDE1234F'],
          say: 'Enter the PAN. HC360 stores it encrypted and never shows it in full after saving.',
        },
        {
          // The page also has a disabled breadcrumb of the same name: target the form's save button.
          click: { css: 'form button[type=submit]' },
          say: 'Click Add employee.',
          after: 'The record of Meenakshi Sundaram opens, with the employee code that HC360 issued.',
          wait: { role: 'heading', name: 'Meenakshi Sundaram' },
        },
        {
          click: { role: 'tab', name: 'Pay and statutory' },
          say: 'Open the Pay and statutory tab.',
          after: 'The PAN shows only its last four characters. The full number is not shown again.',
          wait: { text: 'XXXXXX234F' },
        },
        {
          click: { role: 'tab', name: 'Credentials' },
          say: 'Licences are recorded on the employee’s record. Open the Credentials tab.',
          wait: { role: 'button', name: 'Add credential' },
        },
        {
          click: { role: 'button', name: 'Add credential' },
          say: 'Click Add credential.',
          wait: { role: 'dialog', name: /Add credential/ },
        },
        {
          fill: [{ role: 'textbox', name: 'Name' }, 'Tamil Nadu Nurses and Midwives Council'],
          say: 'A nurse’s licence is the Nursing council registration. Type the council’s name and the registration number.',
        },
        {
          fill: [{ role: 'textbox', name: 'Registration / certificate number' }, 'TNNMC-48213'],
        },
        {
          fill: [{ role: 'textbox', name: 'Valid until' }, '2027-12-09'],
          say: 'Enter the Valid until date.',
          after: 'The screen says that reminders go out 30 and 7 days before, and on the day.',
          wait: { text: /Reminders go out 30 and 7 days before, and on the day/ },
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The registration is listed on the record.',
          wait: { role: 'row', name: /TNNMC-48213/ },
        },
      ],
    },
    {
      title: 'Watch the licences near expiry',
      steps: [
        {
          nav: 'Credentials and licences',
          say: 'Open Credentials and licences.',
          after: 'The screen lists the credentials that expire within 60 days or have expired, soonest first.',
          wait: { role: 'row', name: /Deepa Raman/ },
        },
        {
          show: { role: 'table', name: 'Credentials' },
          say: 'Lalitha Venkatesh’s life-support certificate expires first. Deepa Raman’s council registration follows. The Status column counts the days left. HC360 reminds at 30 days and 7 days before expiry, and on the day.',
          zoom: 1.3,
        },
        {
          select: [{ label: 'Expiring' }, 'All credentials'],
          native: true,
          say: 'To see every licence, choose All credentials in the Expiring list.',
          after: 'The registration just entered for Meenakshi Sundaram is listed too.',
          wait: { role: 'row', name: /Meenakshi Sundaram/ },
        },
        {
          click: { within: { role: 'row', name: /Deepa Raman/ }, role: 'button', name: /Edit, for example after renewal/ },
          say: 'Deepa Raman has renewed her registration. Click Edit on her row.',
          wait: { role: 'dialog', name: /Edit credential/ },
        },
        {
          fill: [{ role: 'textbox', name: 'Valid until' }, '2031-12-09'],
          say: 'Enter the new Valid until date. The reminders start again from the new date.',
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'Her registration now shows the new date.',
          wait: { role: 'row', name: /Deepa Raman.*Dec 2031/ },
        },
        {
          show: { role: 'table', name: 'Credentials' },
          say: 'Keep this list current. When a council registration has expired, the roster asks for a reason before it saves duty for that nurse or doctor.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'Find an employee by name or code. Phone numbers, bank accounts and the PAN are shown masked.',
    'A change of bank details is asked for. Someone else who approves payroll decides it, never the employee.',
    'Record each council registration with its expiry date. HC360 reminds you 30 and 7 days before, and on the day.',
  ],
  check: [
    {
      q: 'Who decides a change of an employee’s bank details?',
      a: 'Someone else who approves payroll. It is never the employee, and the salary is paid as now until then.',
    },
    {
      q: 'A nurse renews her council registration. What do you do?',
      a: 'Open her credential from the Credentials and licences screen, enter the new Valid until date and save.',
    },
  ],
};
