// Wave 5 (in-patient care goes live): the ward's side of laboratory tests, part one. Collecting a sample at the bedside
// and following a lab order. Recorded as the staff nurse Deepa Raman at 11:10 am. Dr. Arjun Mehta has just ordered
// electrolytes for Fatima Begum (setup), so a new tube waits for the ward on the collection list. Her morning blood
// count and CRP are in the lab, waiting for the pathologist. Part two (w5-ward-reports-and-imaging) reads reports,
// critical calls and the imaging worklist. The lab's own side is w4-lab-technician and w4-lab-orders-and-outsourcing.

const nav = { role: 'navigation', name: 'Main navigation' };
const fatima = { role: 'region', name: /^Fatima Begum/ };
const dialog = { role: 'dialog', name: /^Collect samples/ };

export default {
  id: 'w5-ward-samples-and-orders',
  title: 'Wards: collect samples and follow the lab orders',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  wave: 5,
  audience: 'For the staff nurses of the wards of Nana Hospitals.',
  intro:
    'On the ward, the nurse often draws the blood. The lab then receives the tube and does the test. This video follows one patient: Fatima Begum, in bed GWF-01. Dr. Arjun Mehta has ordered a new blood test for her.',
  objectives: [
    'Find a patient’s tubes on the collection list, and check who she is before you draw.',
    'Collect a tube at the bedside, and label it.',
    'Follow a lab order, test by test and tube by tube, to its result.',
  ],
  modules: ['lab'],
  covers: ['/lab/collection', '/lab/orders'],
  setup: async ({ api }) => {
    // Dr. Arjun Mehta orders electrolytes for Fatima Begum, an in-patient: a new tube waits on the collection list.
    const doctor = await api('doctor');
    const frontOffice = await api('frontoffice');
    const found = await frontOffice.get('/api/v1/patients?search=Fatima%20Begum&pageSize=5');
    const patient = (found.items ?? found).find((p) => p.fullName.includes('Fatima'));
    const admissions = await doctor.get('/api/v1/inpatient/admissions?pageSize=10');
    const admission = (admissions.items ?? admissions).find((a) => a.patientId === patient.id);
    const services = await doctor.get('/api/v1/masters/lookups/services?category=Laboratory&search=LAB-ELECTROLYTES');
    const electrolytes = services.find((s) => s.code === 'LAB-ELECTROLYTES');
    await doctor.post('/api/v1/clinical/orders', {
      patientId: patient.id,
      encounterId: null,
      visitId: null,
      admissionId: admission.id,
      priority: 'Routine',
      clinicalNotes: 'Pneumonia, day 2: electrolytes before the next dose of IV antibiotics',
      items: [{ serviceItemId: electrolytes.id, notes: null }],
      orderSetId: null,
      confirmDuplicates: true,
    });
  },
  scenes: [
    {
      title: 'Tubes waiting for the ward',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Laboratory' },
          say: 'Open Laboratory from the menu.',
        },
        {
          nav: 'Sample collection',
          say: 'Open Sample collection.',
          after: 'Each patient with tubes still to draw has a card, with the tubes and their tests. Fatima Begum’s card says IP: she is an in-patient.',
          wait: { role: 'region', name: /^Fatima Begum/ },
          result: { role: 'region', name: /^Fatima Begum/ },
        },
        {
          show: { role: 'region', name: /^Ravi Kumar/ },
          say: 'Ravi Kumar is an out-patient. HC360 refuses to collect an out-patient’s tubes until the bill is paid. An in-patient’s tubes are never held for payment.',
          zoom: 1.2,
        },
        {
          select: [{ label: 'Patient type' }, 'IP'],
          native: true,
          say: 'To see your own patients, choose IP in Patient type.',
          after: 'Only the in-patient is listed: one tube waits.',
          wait: { text: /^1 tube waiting/ },
          result: fatima,
        },
      ],
    },
    {
      title: 'Draw the blood at the bedside',
      steps: [
        {
          fill: [{ label: 'Find patient or order' }, 'NH26000010'],
          say: 'At the bedside, scan the UHID on her wristband. Here, type it.',
        },
        {
          press: 'Enter',
          say: 'Press Enter. With one match, the collection window opens at once.',
          wait: dialog,
        },
        {
          show: dialog,
          say: 'Ask her to say her name, and read the UHID on her wristband against this window. Two patients can have the same name.',
          zoom: 1.3,
        },
        {
          show: { role: 'group', name: 'Allergies and alerts' },
          say: 'Her allergies and alerts show here before you draw. Her allergies are not recorded: ask her.',
          zoom: 1.3,
        },
        {
          show: { role: 'group', name: 'Tubes to collect' },
          say: 'Read the preparation note: avoid a long tourniquet, and keep the tube capped. The window lists the tube to draw, with its tube number and its test. Draw only the tubes listed.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: 'Collection site' }, 'Ward GWF, bedside'],
          say: 'Type where you drew it.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Collect and print labels' },
          say: 'Draw the blood, then click Collect and print labels.',
          after: 'One tube is collected for Fatima Begum. HC360 sends its label to the label printer.',
          wait: { role: 'dialog', name: 'Samples collected' },
          result: { role: 'dialog', name: 'Samples collected' },
        },
        {
          click: { role: 'button', name: 'Done' },
          say: 'Stick the label on the tube, then click Done. A label has her name, her UHID and the tube number.',
          after: 'Her card leaves the list. The tube now waits for the lab.',
          wait: { text: 'Nobody matches' },
        },
      ],
    },
    {
      title: 'Follow the order',
      steps: [
        {
          nav: 'Lab orders',
          say: 'Open Lab orders. It lists today’s orders, newest first.',
          wait: { role: 'table', name: 'Lab orders' },
        },
        {
          fill: [{ role: 'searchbox', name: 'Search' }, 'Fatima Begum'],
          say: 'Search by the patient’s name or UHID.',
          after: 'Fatima Begum has two orders today: the new electrolytes, and the morning’s blood count and CRP.',
          wait: { role: 'row', name: /NHLB260000006/ },
          result: { role: 'row', name: /Fatima Begum/ },
        },
        {
          click: { role: 'row', name: /NHLB260000006/ },
          say: 'Open the new order.',
          wait: { role: 'table', name: 'Samples of this order' },
        },
        {
          show: { role: 'table', name: 'Samples of this order' },
          say: 'Each tube shows its journey. Your tube is Collected, with your name and the place. It is Received when the lab scans it.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Lab orders' },
          say: 'Go back to the list.',
          wait: { role: 'table', name: 'Lab orders' },
        },
        {
          click: { role: 'row', name: /NHLB260000001/ },
          say: 'Now open the morning’s order, the blood count and CRP.',
          wait: { role: 'table', name: 'Tests on this order' },
        },
        {
          show: { role: 'table', name: 'Tests on this order' },
          say: 'Each test has its own status. Both say Awaiting verification: the lab has entered the results, and a pathologist checks them next.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Samples of this order' },
          say: 'Both tubes are In process: the lab has received them and is working on them. When a result is released, you read it on its report.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'Check the name, the UHID and the allergies against her wristband before you draw.',
    'Draw only the tubes listed, stick the label on each tube, and say where you drew it.',
    'Open the order to follow each test and each tube until the result is released.',
  ],
  check: [
    {
      q: 'Why do you read the UHID on the wristband against the collection window?',
      a: 'Two patients can have the same name. The UHID shows that the tubes are for the patient in front of you.',
    },
    {
      q: 'An out-patient’s tubes cannot be collected. Why?',
      a: 'HC360 holds an out-patient’s tubes until the bill is paid. An in-patient’s tubes are never held for payment.',
    },
  ],
};
