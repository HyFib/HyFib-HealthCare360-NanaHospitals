// Wave 3 (doctors go live): remote monitoring, for the doctor and the nurse, who both work in it. Patients monitored at
// home send readings from devices; HC360 compares each with the patient's limits and raises an alert. Recorded as
// Dr. Arjun Mehta at 11:10 am. The morning already holds two monitored patients (Joseph Mathew, Lakshmi Narayanan) with
// devices, readings and open alerts, among them a critical systolic pressure of 184 mmHg. The training server has no
// real devices: the video shows the readings the morning holds and says only what the screens show.

const nav = { role: 'navigation', name: 'Main navigation' };
const enrolDialog = { role: 'dialog', name: 'Enrol patient in remote monitoring' };
const critical = { role: 'row', name: /^Critical Joseph Mathew/ };

export default {
  id: 'w3-remote-monitoring',
  title: 'Remote monitoring: programmes, devices and alerts',
  role: 'Doctor',
  roleLabel: 'Doctor',
  user: 'doctor',
  wave: 3,
  alsoFor: ['Nurse'],
  audience:
    'For the doctors and nurses of Nana Hospitals who follow patients monitored at home, or on a ward, by devices.',
  intro:
    'Some patients measure their blood pressure, oxygen or weight at home, and a device sends each reading to HC360. HC360 compares it with the patient’s limits and raises an alert. Doctors and nurses both enrol patients and answer alerts.',
  objectives: [
    'Enrol a patient in a monitoring programme, and check the alert limits.',
    'Read a monitored patient’s readings, and see which devices have gone silent.',
    'Mark an alert as seen, resolve it with what was done, and know how soon a critical alert must be answered.',
  ],
  modules: ['virtualcare'],
  covers: ['/rpm', '/rpm/alerts', '/rpm/devices', '/rpm/programs'],
  scenes: [
    {
      title: 'The monitoring screens',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Virtual care' },
          say: 'Open Virtual care from the menu.',
        },
        {
          nav: 'Remote monitoring',
          say: 'Choose Remote monitoring. This is the first screen for doctors and nurses alike.',
          after: 'The tiles count what needs attention. One critical alert is not yet seen.',
          wait: { role: 'button', name: /^Critical alerts 1 1 not yet seen/ },
          result: { role: 'button', name: /^Critical alerts/ },
        },
        {
          show: { role: 'table', name: 'Monitored patients' },
          say: 'Below are the monitored patients: Joseph Mathew and Lakshmi Narayanan. Last reading shows how long ago each sent one.',
        },
        {
          nav: 'Monitoring programmes',
          say: 'Open Monitoring programmes.',
          wait: { role: 'table', name: 'Monitoring programmes' },
        },
        {
          show: { role: 'table', name: 'Monitoring programmes' },
          say: 'A programme sets the standard alert limits for new patients, and how many readings a day to expect. Hypertension control expects two.',
        },
        {
          nav: 'Monitoring devices',
          say: 'Open Monitoring devices.',
          wait: { role: 'table', name: 'Monitoring devices' },
        },
        {
          show: { role: 'table', name: 'Monitoring devices' },
          say: 'Each row is a device and the patient it is given to. Silent marks a device that has sent nothing for about a day.',
        },
      ],
    },
    {
      title: 'Enrol a patient',
      steps: [
        {
          nav: 'Remote monitoring',
          say: 'Now enrol a patient. Go back to Remote monitoring.',
          wait: { role: 'button', name: 'Enrol patient' },
        },
        {
          click: { role: 'button', name: 'Enrol patient' },
          say: 'Vimala Raghavan is with you, with chest discomfort on walking. Click Enrol patient.',
          wait: enrolDialog,
        },
        {
          fill: [{ within: enrolDialog, label: 'Patient' }, 'Vimala'],
          say: 'Find her by name, UHID or mobile number.',
          wait: { role: 'option', name: /Vimala Raghavan/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Vimala Raghavan/ },
          say: 'Check her UHID, then choose her.',
          zoom: 1.3,
        },
        {
          select: [{ within: enrolDialog, label: 'Programme' }, 'Cardiac care (Cardiac care)'],
          native: true,
          say: 'Choose the programme: Cardiac care.',
          zoom: 1.3,
        },
        {
          show: { within: enrolDialog, role: 'toolbar', name: 'Care team' },
          say: 'You are already in the care team. The care team receives the alerts for this patient, so add everyone who should.',
          zoom: 1.3,
        },
        {
          click: { within: enrolDialog, role: 'button', name: 'Enrol patient' },
          say: 'Click Enrol patient.',
          after: 'Vimala Raghavan is enrolled in Cardiac care. Her page shows her care team and her alert limits.',
          wait: { role: 'region', name: /^Patient Vimala Raghavan/ },
          expect: { role: 'heading', name: 'Alert limits' },
          result: { role: 'heading', name: 'Alert limits' },
        },
        {
          show: { role: 'group', name: 'Alerts page nobody by SMS' },
          say: 'The screen warns when alerts cannot page the care team. Dr. Arjun Mehta has no mobile number, so SMS pages nobody. Add a care-team member with a mobile number.',
        },
        {
          show: { role: 'heading', name: 'Alert limits' },
          say: 'Review these limits for her. A reading outside them raises an alert. A reading beyond the critical limits raises a critical alert.',
        },
      ],
    },
    {
      title: 'Read the readings',
      steps: [
        {
          nav: 'Remote monitoring',
          say: 'Now read the readings of a patient already monitored.',
          wait: { role: 'table', name: 'Monitored patients' },
        },
        {
          click: { within: { role: 'table', name: 'Monitored patients' }, role: 'row', name: /Joseph Mathew/ },
          say: 'Open Joseph Mathew, who has a critical alert.',
          after: 'His page shows his alerts, trends, adherence, devices and readings.',
          wait: { role: 'region', name: /^Patient Joseph Mathew/ },
          expect: { role: 'heading', name: 'Trends' },
          result: { role: 'region', name: /^Patient Joseph Mathew/ },
        },
        {
          select: [{ label: 'Reading' }, 'Systolic BP'],
          native: true,
          say: 'In Readings, choose Systolic BP.',
          after: 'Last evening at 7:30 pm his systolic pressure was 184 mmHg, marked Critical. The source is the device.',
          wait: { role: 'row', name: /18 Nov 2026, 7:30 pm Systolic BP 184 mmHg Critical Device/ },
          result: { role: 'row', name: /Systolic BP 184 mmHg Critical Device/ },
        },
      ],
    },
    {
      title: 'Act on an alert',
      steps: [
        {
          nav: 'Monitoring alerts',
          say: 'Now the alert itself. Open Monitoring alerts.',
          wait: { role: 'heading', name: 'Monitoring alerts' },
        },
        {
          select: [{ label: 'Severity' }, 'Critical'],
          native: true,
          say: 'Choose Critical in Severity.',
          after: 'One critical alert remains: Systolic BP 184 mmHg for Joseph Mathew.',
          wait: { text: 'Showing 1–1 of 1' },
          result: critical,
        },
        {
          show: critical,
          say: 'A critical alert goes to the care team when it is raised. If nobody marks it as seen, HC360 sends it up: by default after 15 minutes to the head of department, and after 30 minutes to the escalation contacts. This one has reached them.',
          zoom: 1.2,
        },
        {
          click: { within: critical, role: 'button', name: 'Seen' },
          say: 'When you take the alert up, click Seen.',
          wait: { role: 'dialog', name: /Mark this alert as seen/ },
        },
        {
          fill: [{ label: 'Note (optional)' }, 'Doctor reviewing. Calling the patient now.'],
          say: 'Add a note.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog', name: /Mark this alert as seen/ }, role: 'button', name: 'Mark as seen' },
          say: 'Click Mark as seen. This records your name and the time, and stops the escalation.',
          after: 'The status changes from New to Seen.',
          wait: { within: critical, text: 'Seen' },
          result: critical,
        },
        {
          click: { within: critical, role: 'button', name: 'Resolve' },
          say: 'Call the patient and act. Then click Resolve.',
          wait: { role: 'dialog', name: /Resolve this alert/ },
        },
        {
          fill: [{ label: 'What was done (optional)' }, 'Called the patient. Repeat reading after rest was normal.'],
          say: 'Write what was done. This is the record of how the alert was answered.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog', name: /Resolve this alert/ }, role: 'button', name: 'Resolve' },
          say: 'Click Resolve.',
          after: 'The critical alert leaves the list.',
          wait: { text: 'No alerts need attention' },
        },
        {
          select: [{ label: 'Status' }, 'Resolved'],
          native: true,
          say: 'Choose Resolved in Status to review answered alerts.',
          after: 'The alert is listed as Resolved.',
          wait: { role: 'row', name: /^Critical Joseph Mathew.*Resolved/ },
          result: { role: 'row', name: /^Critical Joseph Mathew/ },
        },
      ],
    },
  ],
  recap: [
    'Enrol a patient in a programme, choose the care team, and review the alert limits. The care team receives the alerts.',
    'Read a patient’s trends and readings on the patient’s page. Silent devices are listed on Monitoring devices.',
    'Click Seen when you take up an alert, and Resolve with what was done. A critical alert not seen goes up after 15 minutes by default.',
  ],
  check: [
    {
      q: 'Nobody marks a critical alert as seen. What does HC360 do?',
      a: 'It sends the alert up. By default, after 15 minutes it goes to the head of department, and after 30 minutes to the escalation contacts.',
    },
    {
      q: 'What do you write when you resolve an alert?',
      a: 'What was done, for example that you called the patient and the repeat reading was normal. It is the record of how the alert was answered.',
    },
  ],
};
