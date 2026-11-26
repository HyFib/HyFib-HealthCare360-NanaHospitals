// Wave 5 (in-patient care goes live): the ward's side of laboratory and imaging tests, part two. Reading a lab report, a
// critical result and the call that went with it, and the imaging worklist as the ward uses it. Recorded as the staff
// nurse Deepa Raman at 11:10 am. Part one (w5-ward-samples-and-orders) collects samples and follows orders.
// Setup makes what the morning does not hold: Fatima Begum's haemoglobin (5.0 g/dL) is critical, and the pathologist has
// verified her blood count, documenting the call to the ward; the radiologist has reported and released her chest
// X-ray; and Dr. Arjun Mehta has ordered an abdominal ultrasound for her, scheduled by the radiographer for 11:45 am.

const nav = { role: 'navigation', name: 'Main navigation' };
const fatimaReport = { role: 'row', name: /Fatima Begum/ };

export default {
  id: 'w5-ward-reports-and-imaging',
  title: 'Wards: read lab reports and critical calls, and use the imaging worklist',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  wave: 5,
  audience: 'For the staff nurses of the wards of Nana Hospitals.',
  intro:
    'The ward waits for results. This video shows where the nurse reads a lab report, how a critical result and its call are recorded, and how the imaging worklist tells you when to send a patient. It follows Fatima Begum, in bed GWF-01.',
  objectives: [
    'Find a lab report and read its results, flags and reference intervals.',
    'Read a critical result and the call that was documented for it.',
    'Read the imaging worklist: when to send a patient, and what a study’s status means.',
  ],
  modules: ['lab', 'radiology'],
  covers: ['/lab/reports', '/lab/critical-calls', '/radiology'],
  setup: async ({ api }) => {
    const lab = await api('lab');
    // The haemoglobin of Fatima Begum's blood count (tube 1000000005) is entered again as a critical value (5.0 g/dL).
    const tube = await lab.get('/api/v1/lab/samples/by-barcode/1000000005');
    const sheet = await lab.get(`/api/v1/lab/samples/${tube.id}/results`);
    const haemoglobin = sheet.lines.find((l) => l.testName === 'Haemoglobin');
    await lab.post('/api/v1/lab/results', {
      entries: [{ resultId: haemoglobin.resultId, value: '5.0', remarks: null, organism: null, colonyCount: null, susceptibilities: null }],
    });
    // The pathologist verifies and releases the blood count, documenting the call to the ward with its read back.
    const entered = await lab.get(`/api/v1/lab/samples/${tube.id}/results`);
    const results = entered.lines.filter((l) => l.resultId && l.version != null && !l.isCalculated).map((l) => ({ resultId: l.resultId, version: l.version }));
    const pathologist = await api('pathologist');
    const verify = (qcOverrideReason) =>
      pathologist.post('/api/v1/lab/results/verify', {
        results,
        qcOverrideReason,
        criticalCall: {
          informedPersonName: 'Deepa Raman',
          informedPersonRole: 'Staff nurse',
          informedPractitionerId: null,
          method: 'Phone',
          informedAt: '2026-11-19T11:05:00+05:30',
          readBackConfirmed: true,
          notes: null,
        },
        release: true,
      });
    try {
      await verify(null);
    } catch (error) {
      if (!/qc/i.test(`${error.code} ${error.message}`)) throw error;
      await verify("Morning QC on the analyser was within limits; today's run not yet uploaded");
    }
    // The radiologist reports and releases Fatima's portable chest X-ray, and Dr. Mehta orders an abdominal ultrasound.
    const frontOffice = await api('frontoffice');
    const found = await frontOffice.get('/api/v1/patients?search=Fatima%20Begum&pageSize=5');
    const patient = (found.items ?? found).find((p) => p.fullName.includes('Fatima'));
    const radiologist = await api('radiologist');
    const studies = await radiologist.get(`/api/v1/radiology/studies?patientId=${patient.id}`);
    const xray = (studies.items ?? studies).find((s) => s.studyName.includes('chest'));
    let report = await radiologist.put(`/api/v1/radiology/studies/${xray.id}/report`, {
      templateId: null,
      technique: 'Chest radiograph, AP view, portable.',
      clinicalHistory: 'Pneumonia, day 2 of IV antibiotics.',
      comparison: 'None available.',
      findings: 'Patchy air-space opacity in the right lower zone with air bronchograms. No pleural effusion. Heart size normal.',
      impression: 'Right lower zone consolidation, in keeping with pneumonia.',
      isCriticalFinding: false,
      criticalFindingNote: null,
      version: null,
    });
    report = await radiologist.post(`/api/v1/radiology/studies/${xray.id}/report/submit`, { version: report.version });
    await radiologist.post(`/api/v1/radiology/studies/${xray.id}/report/verify`, { criticalCall: null, version: report.version, release: true });
    const doctor = await api('doctor');
    const admissions = await doctor.get('/api/v1/inpatient/admissions?pageSize=10');
    const admission = (admissions.items ?? admissions).find((a) => a.patientId === patient.id);
    const services = await doctor.get('/api/v1/masters/lookups/services?category=Radiology&search=RAD-USG-ABD');
    const ultrasound = services.find((s) => s.code === 'RAD-USG-ABD');
    await doctor.post('/api/v1/clinical/orders', {
      patientId: patient.id,
      encounterId: null,
      visitId: null,
      admissionId: admission.id,
      priority: 'Routine',
      clinicalNotes: 'Pneumonia, day 2: ultrasound of the abdomen',
      items: [{ serviceItemId: ultrasound.id, notes: null }],
      orderSetId: null,
      confirmDuplicates: true,
    });
    const radiographer = await api('radiographer');
    const after = await radiographer.get(`/api/v1/radiology/studies?patientId=${patient.id}`);
    const ordered = (after.items ?? after).find((s) => s.status === 'Ordered');
    await radiographer.post(`/api/v1/radiology/studies/${ordered.id}/schedule`, {
      scheduledAt: '2026-11-19T11:45:00+05:30',
      room: 'Ultrasound 1',
      stationAeTitle: null,
    });
  },
  scenes: [
    {
      title: 'Read a lab report',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Laboratory' },
          say: 'Open Laboratory from the menu.',
        },
        {
          nav: 'Lab reports',
          say: 'Open Lab reports. Each order has a report.',
          wait: { role: 'table', name: 'Lab reports' },
        },
        {
          fill: [{ role: 'searchbox', name: 'Search' }, 'Fatima Begum'],
          say: 'Search by report number, UHID or name.',
          after: 'Fatima Begum’s report is Released (partial): her blood count is released, and her CRP is not yet.',
          wait: { role: 'row', name: /Fatima Begum.*Released \(partial\)/ },
          result: fatimaReport,
        },
        {
          click: fatimaReport,
          say: 'Open the report.',
          wait: { role: 'heading', name: /^Lab report/ },
        },
        {
          show: { role: 'row', name: /^Haemoglobin 5\.0/ },
          say: 'Each result has a flag, a unit and a reference interval. Her haemoglobin is 5.0 g/dL, against 12.0 to 15.0. The red flag LL marks a critical low.',
          zoom: 1.4,
        },
        {
          show: { role: 'row', name: /^Total leucocyte count/ },
          say: 'The flag H marks a value above the interval, as her white cell count. A result with no flag is inside its interval.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'A critical result and its call',
      steps: [
        {
          nav: 'Critical call register',
          say: 'Open the Critical call register.',
          after: 'Her critical haemoglobin is listed, with who was told, how and when.',
          wait: { role: 'row', name: /Fatima Begum/ },
          result: fatimaReport,
        },
        {
          show: fatimaReport,
          say: 'The lab phoned the ward at 11:05 am. The register names Deepa Raman, Staff nurse, by Phone, and Read back: Yes. Dr. Shalini Rao made the call.',
          zoom: 1.3,
        },
        {
          show: { role: 'table', name: 'Critical call register' },
          say: 'The lab cannot verify a critical result until it documents this call, with the read back. When the lab calls you, read the value back.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'The imaging worklist',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Radiology' },
          say: 'Open Radiology from the menu.',
        },
        {
          nav: 'Imaging worklist',
          say: 'Open the Imaging worklist.',
          after: 'Today’s studies are listed, with the time, the patient, the study, its room and its status.',
          wait: { role: 'table', name: 'Imaging studies' },
        },
        {
          show: { role: 'row', name: /Ultrasound whole abdomen.*Scheduled/ },
          say: 'Dr. Mehta ordered an ultrasound of the abdomen for Fatima Begum. It is Scheduled for 11:45 am, in Ultrasound 1. Send her then.',
          zoom: 1.3,
        },
        {
          click: { role: 'row', name: /Ultrasound whole abdomen/ },
          say: 'Open the study.',
          wait: { role: 'heading', name: 'Ultrasound whole abdomen' },
        },
        {
          show: { text: /Preparation/ },
          say: 'The study shows her preparation: fast for 6 hours, and drink water before the scan. Prepare her before you send her.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Imaging worklist' },
          say: 'Go back to the worklist.',
          wait: { role: 'table', name: 'Imaging studies' },
        },
        {
          show: { role: 'combobox', name: 'Status' },
          say: 'A study moves through these statuses, in this order: Ordered, Scheduled, Patient arrived, Scanning, Awaiting report, Awaiting sign-off, Signed, not released, and Released.',
          zoom: 1.3,
        },
        {
          click: { role: 'row', name: /Fatima Begum.*Portable X-ray/ },
          say: 'Her portable chest X-ray is Released. Open it to read the report.',
          wait: { role: 'heading', name: 'Impression' },
        },
        {
          show: { role: 'heading', name: 'Impression' },
          say: 'The Impression is the radiologist’s conclusion. It is the part to act on, with the doctor’s plan.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'Open the report from Lab reports. Check the flag and the reference interval of every result.',
    'A critical result is not verified until its call is documented, with the read back.',
    'The imaging worklist tells you when to send the patient, and where the study has reached.',
  ],
  check: [
    {
      q: 'Where do you find who was told about a critical result?',
      a: 'In the Critical call register: it shows who was informed, how, when, and whether the value was read back.',
    },
    {
      q: 'What does the time on an imaging study tell the ward?',
      a: 'When the study is scheduled, so you know when to send the patient to its room.',
    },
  ],
};
