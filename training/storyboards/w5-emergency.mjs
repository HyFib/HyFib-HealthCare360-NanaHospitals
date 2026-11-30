// Wave 5: the emergency department's board and its cases, for the nurse (who triages) and the doctor (who sees the
// patient, enters a medico-legal case and closes the visit). Recorded as the staff nurse Deepa Raman at 11:10 am.
// Setup, through the API: the front desk registers two arrivals; the nurse triages one (Karthik Rajan, brought by
// police), and the doctor sees him and enters his medico-legal case. The other (Meenakshi Sundaram) waits for triage.

const nav = { role: 'navigation', name: 'Main navigation' };
const caseDialog = { role: 'dialog', name: /Meenakshi Sundaram/ };

export default {
  id: 'w5-emergency',
  title: 'Emergency: register, triage, treat and close an ER visit',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  wave: 5,
  alsoFor: ['Doctor'],
  audience: 'For the nurses and doctors of the emergency department at Nana Hospitals.',
  intro:
    'Every emergency visit opens a case on the ER board, so no arrival is missed. The nurse triages the patient. The doctor sees the patient, enters a medico-legal case when the law requires it, and closes the visit.',
  objectives: [
    'Read the ER board: who is waiting for triage, and in what order patients are listed.',
    'Triage an arrival on the Emergency Severity Index (ESI), and save the level.',
    'Say whose job it is to see the patient, to enter a medico-legal case, and to close the visit.',
  ],
  modules: ['emergency'],
  covers: ['/emergency'],
  setup: async ({ api }) => {
    const frontoffice = await api('frontoffice');
    const departments = await frontoffice.get('/api/v1/masters/lookups/departments');
    const emergency = departments.find((d) => d.code === 'EMER');
    const arrive = async (first, last, gender, dob, phone, complaint) => {
      const patient = await frontoffice.post('/api/v1/patients', {
        title: gender === 'Male' ? 'Mr.' : 'Mrs.',
        firstName: first,
        middleName: null,
        lastName: last,
        gender,
        dateOfBirth: dob,
        ageYears: null,
        ageMonths: null,
        phone,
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
      await frontoffice.post('/api/v1/visits', {
        patientId: patient.id,
        type: 'Emergency',
        departmentId: emergency.id,
        practitionerId: null,
        appointmentId: null,
        payerType: 'Self',
        payerId: null,
        referralSource: 'Self',
        referredBy: null,
        chiefComplaint: complaint,
        isMlc: false,
        mlcNumber: null,
        notes: null,
        priority: 'Emergency',
        issueToken: false,
        notifyPatient: false,
      });
      return patient;
    };
    const meenakshi = await arrive('Meenakshi', 'Sundaram', 'Female', '1971-03-14', '9000099101', 'Chest pain');
    const karthik = await arrive('Karthik', 'Rajan', 'Male', '1996-08-02', '9000099102', 'Assault: head injury');
    void meenakshi;

    const nurse = await api('nurse');
    const doctor = await api('doctor');
    const board = await nurse.get('/api/v1/emergency/board');
    const row = board.rows.find((r) => r.patientId === karthik.id);
    const triaged = await nurse.post(`/api/v1/emergency/cases/${row.caseId}/triage`, {
      chiefComplaint: 'Assault: head injury, scalp laceration, vomited once',
      arrivalMode: 'Police',
      needsLifeSavingIntervention: false,
      highRiskSituation: true,
      confusedLethargicOrDisoriented: false,
      severeDistress: false,
      expectedResources: 2,
      pulse: 96,
      respiratoryRate: 18,
      spO2: 97,
      systolicBp: 126,
      diastolicBp: 80,
      temperatureCelsius: 36.9,
      gcs: 15,
      painScore: 5,
      level: null,
      overrideReason: null,
      version: row.version,
    });
    await doctor.post(`/api/v1/emergency/cases/${row.caseId}/seen`, { version: triaged.version });
    const seen = await doctor.get(`/api/v1/emergency/cases/${row.caseId}`);
    await doctor.put(`/api/v1/emergency/cases/${row.caseId}/mlc`, {
      broughtBy: 'Police',
      broughtByName: 'Constable Ravi, Theni Town police',
      cause: 'Assault',
      incidentAt: null,
      incidentPlace: 'Bus stand, Theni',
      injuries: 'Scalp laceration 4 cm on the left side; swelling over the left cheek.',
      consciousOnArrival: true,
      smellOfAlcohol: null,
      policeStation: 'Theni Town',
      doctorRegistrationNumber: null,
      version: null,
      childVictim: null,
    });
    void seen;
  },
  scenes: [
    {
      title: 'The ER board',
      steps: [
        {
          nav: 'Emergency',
          say: 'Open the ER board from the menu.',
          after: 'The heading counts the patients in the department, and how many wait for triage.',
          wait: { role: 'table', name: 'Patients in the emergency department' },
          result: { role: 'heading', name: 'ER board' },
        },
        {
          show: { role: 'table', name: 'Patients in the emergency department' },
          say: 'The board lists every open emergency case. Patients who are not yet triaged come first. Then the rest, by ESI level and arrival.',
          zoom: 1.1,
        },
        {
          show: { role: 'columnheader', name: 'Doctor' },
          say: 'The In ER column shows the minutes in the department. The Doctor column shows who saw the patient, or that the patient is waiting.',
          zoom: 1.3,
        },
        {
          show: { role: 'row', name: /Karthik Rajan/ },
          say: 'The MLC column marks a medico-legal case. Karthik Rajan, brought by police, is one. A red mark means the police are not yet told, after an hour.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Triage the new arrival',
      steps: [
        {
          show: { role: 'row', name: /Meenakshi Sundaram/ },
          say: 'The front desk registers an emergency patient with an Emergency visit. The visit opens a case here at once. Meenakshi Sundaram has chest pain and is not triaged.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /Meenakshi Sundaram/ },
          say: 'Click her row to open the case.',
          wait: caseDialog,
        },
        {
          fill: [{ label: 'Chief complaint' }, 'Chest pain for one hour'],
          say: 'Triage follows the Emergency Severity Index. First, type the chief complaint.',
          zoom: 1.2,
        },
        {
          click: { role: 'checkbox', name: 'B · Severe pain or distress' },
          say: 'Tick the decision points that apply. She is in severe pain.',
          zoom: 1.3,
        },
        {
          click: { role: 'radio', name: 'Many' },
          say: 'Choose the resources you expect: none, one or many. She needs many.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Pulse /min' }, '112'],
          say: 'Type the vital signs you measured. Her pulse is 112.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'SpO2 %' }, '94'],
          say: 'Her SpO2 is 94.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Pain (0–10)' }, '8'],
          say: 'And her pain score is 8.',
          zoom: 1.3,
          after: 'HC360 shows the ESI level it works out, with its reasons, as you type.',
          wait: { text: /^ESI \d · .*: / },
        },
        {
          click: { role: 'button', name: 'Save triage' },
          say: 'Click Save triage. To use a different level, choose it in the Level box and give the reason. Both are kept.',
          after: 'Meenakshi Sundaram is now ESI 2, Emergent. The triage is recorded with your name and the time.',
          wait: { text: /Deepa Raman: ESI \d/ },
        },
      ],
    },
    {
      title: 'The doctor and the medico-legal case',
      steps: [
        {
          click: { role: 'tab', name: 'Doctor' },
          say: 'The Doctor tab is for the doctor. A doctor marks the first look here. That starts the visit.',
          after: 'You see who has seen the patient. Only a doctor records where the patient goes.',
          wait: { text: 'Not yet seen by a doctor.' },
        },
        {
          show: { text: 'Not yet seen by a doctor.' },
          say: 'The doctor chooses one: discharged, admitted, referred to another hospital, left against medical advice, absconded, or died. A patient must be triaged first.',
          zoom: 1.3,
        },
        {
          press: 'Escape',
          say: 'Close this case.',
        },
        {
          click: { role: 'row', name: /Karthik Rajan/ },
          say: 'Now open Karthik Rajan.',
          wait: { role: 'dialog', name: /Karthik Rajan/ },
        },
        {
          click: { role: 'tab', name: 'Medico-legal' },
          say: 'The Medico-legal tab holds the case.',
          after: 'The doctor entered it in the MLC register, with a number. The police are not yet informed.',
          wait: { text: /police not yet informed/ },
        },
        {
          show: { text: /police not yet informed/ },
          say: 'The doctor enters who brought the patient, the alleged cause, the injuries and the police station. Then the police are informed, and who took the call is recorded.',
          zoom: 1.3,
        },
        {
          press: 'Escape',
          say: 'Close this case. The doctor closes a visit from the Doctor tab, and the patient leaves the board.',
        },
      ],
    },
  ],
  recap: [
    'Every emergency visit opens a case on the ER board. Patients who are not triaged are listed first.',
    'The nurse triages on the ESI: the decision points, the resources and the vital signs. A different level needs a reason.',
    'The doctor sees the patient, enters a medico-legal case, and closes the visit. The nurse sees all of it on the case.',
  ],
  check: [
    {
      q: 'Who records where an emergency patient goes: discharge, admission or referral?',
      a: 'The doctor, from the Doctor tab of the case. The patient must be triaged first.',
    },
    {
      q: 'What do you do when you want a triage level other than the one HC360 works out?',
      a: 'Choose the level in the Level box and give the reason. HC360 keeps both levels.',
    },
  ],
};
