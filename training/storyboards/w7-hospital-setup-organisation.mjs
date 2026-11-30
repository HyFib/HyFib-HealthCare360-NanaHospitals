// Wave 7 (insights), the hospital administrator's masters, first part: the hospital itself. The facility and its
// letterhead, the departments, and the specialities. Recorded as the hospital administrator (Rekha) at 11:10 am.
// The second part (w7-hospital-setup-doctors-and-wards) teaches the doctors, the wards and the beds. The facility is
// seeded with a name and a code only, so the video fills in its address and phone.

const nav = { role: 'navigation', name: 'Main navigation' };
const facility = { role: 'dialog', name: 'Nana Hospitals' };
const department = { role: 'dialog', name: 'General Medicine' };
const newSpeciality = { role: 'dialog', name: 'New speciality' };

export default {
  id: 'w7-hospital-setup-organisation',
  title: 'Hospital setup: the facility, departments and specialities',
  role: 'HospitalAdmin',
  roleLabel: 'Hospital administrator',
  user: 'hospitaladmin',
  wave: 7,
  audience: 'For the hospital administrators of Nana Hospitals.',
  intro:
    'Every screen in HC360 reads the hospital’s masters. This video shows the first three: the facility and its letterhead, the departments, and the specialities. Doctors, wards and beds are in the next video.',
  objectives: [
    'Fill in the facility’s details and check the letterhead that documents print.',
    'Change a department’s details, knowing what its code and token prefix do.',
    'Add a speciality that patients can choose.',
  ],
  modules: ['masters'],
  covers: ['/setup/facilities', '/setup/departments', '/setup/specialties'],
  scenes: [
    {
      title: 'The facility and its letterhead',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Hospital setup' },
          say: 'The hospital’s masters are under Hospital setup. Open it.',
        },
        {
          nav: 'Facilities and letterhead',
          say: 'Choose Facilities and letterhead.',
          after: 'One facility is listed: Nana Hospitals, with the code NH.',
          wait: { role: 'cell', name: 'NH' },
        },
        {
          show: { role: 'row', name: /^Nana Hospitals/ },
          say: 'A facility is the hospital or one of its branches. Its code starts every UHID and bill number. A code cannot be changed once it is saved.',
          zoom: 1.3,
        },
        {
          click: { role: 'row', name: /^Nana Hospitals/ },
          say: 'Open the facility. Its address, phone and GSTIN are still empty.',
          wait: { role: 'dialog', name: 'Nana Hospitals' },
        },
        {
          fill: [{ within: facility, label: 'Address line 1' }, '14 Periyakulam Road'],
          say: 'Type the address, as it must print on documents.',
          zoom: 1.3,
        },
        {
          fill: [{ within: facility, label: 'City' }, 'Theni'],
          say: 'Type the city.',
          zoom: 1.3,
        },
        {
          fill: [{ within: facility, label: 'State' }, 'Tamil Nadu'],
          say: 'And the state. HC360 refuses a state that is not one of India’s.',
          zoom: 1.3,
        },
        {
          fill: [{ within: facility, label: 'Phone' }, '9445012345'],
          say: 'Type the hospital’s phone number.',
          zoom: 1.3,
        },
        {
          click: { within: facility, role: 'button', name: 'Preview letterhead' },
          say: 'Click Preview letterhead to see what reports will print, before you save.',
          wait: { role: 'dialog', name: 'Letterhead preview' },
        },
        {
          show: { role: 'dialog', name: 'Letterhead preview' },
          say: 'Lab, radiology and check-up reports begin like this. Prescriptions and discharge summaries print the same details beside the doctor’s name.',
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the preview.',
        },
        {
          click: { within: facility, role: 'button', name: 'Save' },
          say: 'Click Save. Documents print the new details from now on.',
          after: 'The list now shows the city, Theni.',
          wait: { role: 'cell', name: 'Theni' },
        },
      ],
    },
    {
      title: 'Departments',
      steps: [
        {
          nav: 'Departments',
          say: 'Next, open Departments.',
          after: 'Each department has a code, a kind, a speciality and a token prefix.',
          wait: { role: 'heading', name: 'Departments' },
        },
        {
          show: { role: 'columnheader', name: 'Token' },
          say: 'The token prefix is the letters before queue numbers on the display boards, such as GM for GM-012.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Search' }, 'General'],
          say: 'Find a department by its name or code. Type General.',
          wait: { role: 'row', name: /^General Surgery/ },
        },
        {
          click: { role: 'row', name: /^General Medicine/ },
          say: 'Open General Medicine.',
          wait: { role: 'dialog', name: 'General Medicine' },
        },
        {
          show: { within: department, label: 'Code' },
          say: 'Its code is fixed. Billing, the laboratory and radiology find their departments by code, so a code is never changed.',
          zoom: 1.3,
        },
        {
          fill: [{ within: department, label: 'Location' }, 'OPD block, ground floor'],
          say: 'Type where the department is.',
          zoom: 1.3,
        },
        {
          show: { within: department, role: 'switch', name: 'In use' },
          say: 'A department is never deleted. Switch In use off, and it takes no new visits. Its history stays.',
          zoom: 1.3,
        },
        {
          click: { within: department, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The location now shows under the name of General Medicine.',
          wait: { text: 'OPD block, ground floor' },
        },
      ],
    },
    {
      title: 'Specialities',
      steps: [
        {
          nav: 'Specialities',
          say: 'Now open Specialities.',
          after: 'The specialities are shared by every facility. Patients choose one when they book online.',
          wait: { role: 'heading', name: 'Specialities' },
        },
        {
          click: { role: 'button', name: 'Add speciality' },
          say: 'The hospital starts a geriatric clinic. Click Add speciality.',
          wait: { role: 'dialog', name: 'New speciality' },
        },
        {
          fill: [{ within: newSpeciality, label: 'Name' }, 'Geriatric Medicine'],
          say: 'Type the name as patients look for it when booking.',
          zoom: 1.3,
        },
        {
          fill: [{ within: newSpeciality, label: 'Code' }, 'GERI'],
          say: 'Type a short code. It cannot be changed later.',
          zoom: 1.3,
        },
        {
          click: { within: newSpeciality, role: 'button', name: 'Add speciality' },
          say: 'Click Add speciality.',
          after: 'Geriatric Medicine is in the list, in use. Doctors and departments can now be given it.',
          wait: { role: 'row', name: /^Geriatric Medicine/ },
        },
      ],
    },
  ],
  recap: [
    'The facility’s details print on every report, prescription and bill. Preview the letterhead before you save.',
    'A code is permanent. A department or speciality is taken out of use, never deleted.',
    'Specialities are shared by every facility, and patients choose one when they book online.',
  ],
  check: [
    {
      q: 'Why can the code of a facility, a department or a speciality not be changed?',
      a: 'Other screens find records by code. The facility code also starts every UHID and bill number.',
    },
    {
      q: 'A department is closed. Do you delete it?',
      a: 'No. Switch In use off. It then takes no new visits, and its history stays.',
    },
  ],
};
