// Wave 5: three support services a ward nurse uses, each seen from the ward's side: weighing a bag of bio-medical waste,
// taking an ambulance call for a patient, and receiving the body of a patient who has died into the mortuary.
// Recorded as the staff nurse Deepa Raman at 11:10 am.
//
// Made in setup (all fictional): the administrator's cold-storage slots (the nurse cannot set these up);
// a fictional patient, Kamala Devi, registered by the front office, whose death the doctor certifies (the mortuary
// receives a patient who died in the hospital only once the death is on record). No patient of the morning dies.

const support = { role: 'group', name: 'Support services' };
const bagDialog = { role: 'dialog', name: 'Weigh a bag' };
const callDialog = { role: 'dialog', name: 'Take a call' };
const receiveDialog = { role: 'dialog', name: 'Receive a body' };
const releaseDialog = { role: 'dialog', name: /^Release Kamala Devi/ };

export default {
  id: 'w5-ward-support',
  title: 'Wards: bio-medical waste, the ambulance and the mortuary',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  desk: true,
  wave: 5,
  audience: 'For the staff nurses of the wards of Nana Hospitals.',
  intro:
    'Three support services reach the ward. Waste is weighed where it is made. An ambulance is asked for on the screen. And when a patient dies, the body goes to the mortuary with a record. This video shows each from the ward’s side.',
  objectives: [
    'Weigh a bag of bio-medical waste and record its colour.',
    'Take an ambulance call for a patient, and read where the trip stands.',
    'Receive the body of a patient who has died into the mortuary, and know what the release needs.',
  ],
  modules: ['supportservices'],
  covers: ['/bmw', '/ambulance', '/mortuary'],
  setup: async ({ api }) => {
    // The administrator sets up the cold-storage slots: the nurse's screens only use them.
    const admin = await api('hospitaladmin');
    await admin.put('/api/v1/mortuary/slots', {
      slots: [
        { code: 'CS-01', chamber: 'Chamber A', isActive: true },
        { code: 'CS-02', chamber: 'Chamber A', isActive: true },
      ],
    });
    // A fictional patient, registered at the front office; the doctor certifies her death.
    const frontoffice = await api('frontoffice');
    const patient = await frontoffice.post('/api/v1/patients', {
      title: 'Mrs.',
      firstName: 'Kamala',
      middleName: null,
      lastName: 'Devi',
      gender: 'Female',
      dateOfBirth: '1946-03-12',
      ageYears: null,
      ageMonths: null,
      phone: '9840012345',
      alternatePhone: null,
      email: null,
      address: { line1: null, city: 'Theni', state: 'Tamil Nadu', pinCode: '625531', country: 'India' },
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
    });
    const doctor = await api('doctor');
    await doctor.post('/api/v1/mrd/deaths', {
      patientId: patient.id,
      admissionId: null,
      diedAt: '2026-11-19T10:20:00+05:30',
      ageYears: 80,
      causes: [{ condition: 'Cardiorespiratory arrest', interval: 'minutes' }],
      otherConditions: null,
      manner: 'Natural',
      medicoLegal: false,
      pregnancy: 'NotApplicable',
      certifierRegistrationNumber: 'TNMC-12345',
      version: null,
    });
  },
  scenes: [
    {
      title: 'Bio-medical waste',
      steps: [
        {
          click: { within: support, role: 'button', name: 'Bio-medical waste' },
          say: 'First, waste. Open Bio-medical waste, under Support services.',
          after: 'The storage area is empty. Bags appear here once they are weighed.',
          wait: { text: 'The storage area is empty' },
        },
        {
          click: { role: 'button', name: 'Weigh a bag' },
          say: 'Weigh each bag where the waste is made. Click Weigh a bag.',
          wait: bagDialog,
        },
        {
          select: [{ label: 'Colour' }, 'Yellow'],
          native: true,
          say: 'Choose the colour of the bag. The screen says what goes in each colour.',
          zoom: 1.3,
        },
        {
          select: [{ label: 'Yellow sub-category' }, '(c) Soiled waste'],
          native: true,
          say: 'A yellow bag also needs its sub-category. Choose Soiled waste.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'From' }, 'Female general ward'],
          say: 'Say where the bag comes from.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Weight (kg)' }, '1.2'],
          say: 'Enter the weight from the scale, in kilograms.',
          zoom: 1.3,
        },
        {
          click: { within: bagDialog, role: 'button', name: 'Record bag' },
          say: 'Click Record bag.',
          after: 'The bag has a bar code, and is in the storage area with its colour, weight and your name. Print its label; a wrong label is voided, with a reason, before the bag leaves.',
          wait: { role: 'cell', name: /1\.2 kg/ },
        },
        {
          click: { role: 'tab', name: 'Accidents (Form I)' },
          say: 'A needle-stick injury, a spill or mixed waste is an accident. Report it on the Accidents tab.',
          after: 'The screen says the waste officer sends Form I to the State Pollution Control Board. The handover of bags to the treatment facility is not a ward screen.',
          wait: { text: /The waste officer sends Form I/ },
        },
      ],
    },
    {
      title: 'The ambulance',
      steps: [
        {
          click: { within: support, role: 'button', name: 'Ambulance' },
          say: 'Next, the ambulance. Open Ambulance.',
          after: 'The Dispatch tab lists the open trips. There are none yet.',
          wait: { text: 'No open trips' },
        },
        {
          click: { role: 'button', name: 'Take a call' },
          say: 'To ask for an ambulance for a patient, click Take a call.',
          wait: callDialog,
        },
        {
          select: [{ label: 'Trip' }, 'Transfer to or from a hospital'],
          native: true,
          say: 'Choose the kind of trip. For anything but an emergency, the screen also asks where the trip goes.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Patient' }, 'Fatima'],
          say: 'Find the registered patient. Her trip then goes on her bill.',
          wait: { role: 'option', name: /Fatima Begum/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Fatima Begum/ },
          say: 'Choose Fatima Begum, and check the UHID NH26000010.',
          wait: { css: 'input[value*="NH26000010"]' },
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Caller' }, 'Deepa Raman'],
          say: 'Name the caller, with a phone number.',
          zoom: 1.3,
        },
        {
          fill: [{ label: "Caller's phone" }, '9840011111'],
          say: 'Enter the ward’s number.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Pickup address' }, 'Female general ward, bed GWF-01'],
          say: 'Say where the patient is.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Drop address' }, 'District Hospital, Theni'],
          say: 'And where she goes.',
          zoom: 1.3,
        },
        {
          click: { within: callDialog, role: 'button', name: 'Record the call' },
          say: 'Click Record the call.',
          after: 'The trip has a number and the status Waiting for a vehicle. The row’s Send button chooses a vehicle.',
          wait: { text: 'Waiting for a vehicle' },
        },
      ],
    },
    {
      title: 'The mortuary',
      steps: [
        {
          click: { within: support, role: 'button', name: 'Mortuary' },
          say: 'Last, the mortuary. When a patient dies, the doctor certifies the death first. Open Mortuary.',
          after: 'Cold storage shows each slot, and whether it is free.',
          wait: { role: 'button', name: 'Receive a body' },
        },
        {
          click: { role: 'button', name: 'Receive a body' },
          say: 'The body is received into a free slot. Click Receive a body.',
          wait: receiveDialog,
        },
        {
          fill: [{ label: 'Patient' }, 'Kamala'],
          say: 'Choose Died in the hospital, and find the patient. HC360 receives her only because her death is on record.',
          wait: { role: 'option', name: /Kamala Devi/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Kamala Devi/ },
          say: 'Choose Kamala Devi, and check her UHID.',
          wait: { css: 'input[value*="Kamala Devi ("]' },
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Belongings received with the body' }, 'Gold chain, one pair of spectacles'],
          say: 'List the belongings that came with her. The release shows them again.',
          zoom: 1.3,
        },
        {
          click: { within: receiveDialog, role: 'button', name: 'Receive' },
          say: 'Click Receive.',
          after: 'Kamala Devi is in slot CS-01, with the time she was received.',
          wait: { role: 'cell', name: /Kamala Devi/ },
        },
        {
          click: { role: 'button', name: 'Release' },
          say: 'The release has rules. Click Release to read them.',
          wait: releaseDialog,
        },
        {
          show: releaseDialog,
          say: 'The window shows the certificate: it is waiting for a second doctor’s confirmation. Relatives take the body only once it is settled. The bill shows Settled, and a body is never held for dues.',
        },
        {
          click: { within: releaseDialog, role: 'button', name: /^Release and print the slip/ },
          say: 'Try to release now.',
          after: 'The window refuses, and says what is missing: who takes the body, who receives it, and the tag number and UHID read from the tag.',
          wait: { text: 'Choose who takes the body.' },
        },
        {
          press: 'Escape',
          say: 'Nothing is released. Close the window.',
        },
        {
          click: { role: 'tab', name: 'Register' },
          say: 'The Register lists every body received, in storage or released.',
          wait: { role: 'table', name: 'Mortuary register' },
        },
      ],
    },
  ],
  recap: [
    'Weigh each bag of waste where it is made, record its colour, and void a wrong label before the bag leaves.',
    'Ask for an ambulance with Take a call. A registered patient’s trip goes on her bill.',
    'Receive a body only once the death is on record. A release needs the certificate and the tag read twice.',
  ],
  check: [
    {
      q: 'What does a yellow waste bag need that the other colours do not?',
      a: 'Its Schedule I sub-category, such as soiled waste.',
    },
    {
      q: 'Why does HC360 ask for the UHID on the body’s tag at a release?',
      a: 'So that the wrong body is never handed over. Both identifiers on the tag must match the record.',
    },
  ],
};
