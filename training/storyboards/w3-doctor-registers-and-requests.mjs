// Wave 3, the doctor's desk, second video (second of two parts): the controlled drug register, the verbal orders that
// wait for the doctor's countersignature, and a blood request. Recorded as Dr. Arjun Mehta (General Medicine) at 11:10 am,
// with Fatima Begum on ward GWF, her ceftriaxone in the register (src/web/demo/story.mjs). The viewer has watched
// w3-doctor already.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w3-doctor-registers-and-requests',
  title: 'Doctor: the controlled drug register, countersigning and blood requests',
  role: 'Doctor',
  roleLabel: 'Doctor',
  user: 'doctor',
  desk: true,
  wave: 3,
  audience: 'For the consultants and residents of Nana Hospitals who have watched the doctor’s consultation video.',
  intro:
    'Three more screens depend on you. The controlled drug register lists the Schedule H1 and X medicines that you prescribed. Nurses’ verbal orders wait for your countersignature. And you ask the blood bank for blood.',
  objectives: [
    'Read the controlled drug register to find a Schedule H1 or X prescription.',
    'Countersign a verbal order that a nurse wrote in your name.',
    'Send a blood request to the blood bank.',
  ],
  modules: ['emr', 'inpatient', 'blood-bank'],
  covers: ['/emr/controlled-drugs', '/nursing/countersignatures', '/blood-bank/requests/new'],
  setup: async ({ api }) => {
    // This morning, on the ward, Dr. Mehta gave Deepa Raman a verbal order for Fatima Begum, and Deepa wrote it down.
    const nurse = await api('nurse');
    const doctor = await api('doctor');
    const me = await doctor.get('/api/v1/auth/me');
    const admitted = await nurse.get('/api/v1/inpatient/admissions?search=NH26000010&activeOnly=true&pageSize=5');
    const stay = admitted.items.find((a) => a.uhid === 'NH26000010');
    const drugs = await nurse.get('/api/v1/nursing/drugs?search=rehydration');
    const ors = drugs.find((d) => d.code === 'DRG-ORS');
    if (!stay || !ors || !me.practitionerId) throw new Error('Setup: the patient, the medicine or the doctor is missing.');
    await nurse.post(`/api/v1/nursing/admissions/${stay.id}/medication-orders`, {
      drugItemId: ors.id,
      drugName: ors.name,
      genericName: ors.genericName ?? null,
      strength: ors.strength ?? null,
      dose: '1 sachet',
      route: 'Oral',
      frequency: 'TDS',
      durationDays: 2,
      startAt: null,
      instructions: 'In one glass of water',
      isControlledDrug: false,
      orderedByPractitionerId: me.practitionerId,
      isHighAlert: false,
      mode: 'Verbal',
      readBack: true,
      emergency: false,
      overrideReason: null,
    });
  },
  scenes: [
    {
      title: 'Read the controlled drug register',
      steps: [
        {
          click: { within: nav, role: 'button', name: "Doctor's desk" },
          say: 'Open Doctor’s desk from the menu.',
        },
        {
          nav: 'Controlled drug register',
          say: 'HC360 keeps the controlled drug register itself. Choose Controlled drug register.',
          after: 'It lists the Schedule H1 and X medicines prescribed in the last thirty days.',
          wait: { role: 'table', name: 'Controlled drug register' },
        },
        {
          show: { role: 'row', name: /NHRX260000001/ },
          say: 'Fatima Begum’s ceftriaxone is here, Schedule H1, with the doctor. When you sign such a prescription, you confirm it, and HC360 adds this line.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Countersign a verbal order',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'In-patients' },
          say: 'Open In-patients from the menu.',
        },
        {
          nav: 'Orders to countersign',
          say: 'Choose Orders to countersign.',
          after: 'Deepa Raman wrote a verbal order in your name for Fatima Begum. It waits for you.',
          wait: { role: 'row', name: /Fatima Begum.*Oral Rehydration/ },
          result: { role: 'table', name: 'Orders to countersign' },
        },
        {
          show: { role: 'row', name: /Fatima Begum/ },
          say: 'A nurse writes a verbal order only after reading it back to you. Only the doctor named countersigns it, from their own sign-in, before the time shown.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: /^Actions for/ },
          say: 'Open the actions for the order.',
          wait: { role: 'menuitem', name: 'Countersign' },
        },
        {
          click: { role: 'menuitem', name: 'Countersign' },
          say: 'Choose Countersign.',
          wait: { role: 'dialog', name: 'Countersign this order?' },
        },
        {
          click: { within: { role: 'dialog', name: 'Countersign this order?' }, role: 'button', name: 'Countersign' },
          say: 'Read what you sign, then click Countersign. It becomes your signed order.',
          after: 'Nothing waits now.',
          wait: { text: 'Nothing to countersign' },
        },
      ],
    },
    {
      title: 'Request blood',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Blood bank' },
          say: 'Open Blood bank from the menu.',
        },
        {
          nav: 'Request blood',
          say: 'Choose Request blood. The blood bank keeps the stock and does the grouping.',
          wait: { role: 'heading', name: 'Request blood' },
        },
        {
          fill: [{ role: 'combobox', name: 'Patient' }, 'Fatima'],
          say: 'Find the patient. Type Fatima.',
          wait: { role: 'option', name: /Fatima Begum/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Fatima Begum/ },
          say: 'Choose Fatima Begum, and check her UHID.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Indication' }, 'Symptomatic anaemia, Hb 6.2 g/dL'],
          say: 'The component and the units are set. State the indication. It is kept for transfusion audits.',
          zoom: 1.3,
        },
        {
          show: { role: 'radiogroup', name: 'Urgency' },
          say: 'Urgency is Routine, Urgent or Emergency. Emergency alerts the blood bank at once. This request is Routine.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Send request' },
          say: 'Click Send request.',
          after: 'The request has a number, and it is Waiting for sample. The patient’s sample goes to the blood bank for grouping and cross-match.',
          wait: { text: 'Waiting for sample' },
        },
      ],
    },
  ],
  recap: [
    'The controlled drug register lists Schedule H1 and X medicines, by the date signed. HC360 adds a line when you confirm one at signing.',
    'A nurse’s verbal order waits for the doctor named. Only that doctor countersigns it, from their own sign-in.',
    'A blood request needs the patient, the component, the urgency and the indication. The patient’s sample must still go to the blood bank.',
  ],
  check: [
    {
      q: 'Who countersigns a nurse’s verbal order?',
      a: 'Only the doctor named in the order, from their own sign-in.',
    },
    {
      q: 'What does an Emergency blood request do?',
      a: 'It alerts the blood bank at once. The patient’s sample must still be sent.',
    },
  ],
};
