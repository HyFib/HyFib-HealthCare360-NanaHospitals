// Wave 4 (diagnostics): the laboratory's quality screens. Internal quality control (a failed haemoglobin control run and
// what it does to patients' results), external quality assessment (a survey round evaluated and accepted) and the test
// setup (a critical limit of potassium). Recorded as the pathologist (Dr. Shalini Rao) at 11:10 am, for the lab
// technician too: both record QC runs and EQAS results; only a pathologist overrides a QC lock, accepts an EQAS round
// and changes the test master (lab.results.verify, lab.masters.manage in docs/modules/diagnostics.md).

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w4-lab-quality-and-setup',
  title: 'Laboratory: quality control, external assessment and test setup',
  role: 'Pathologist',
  roleLabel: 'Pathologist',
  user: 'pathologist',
  wave: 4,
  alsoFor: ['LabTechnician'],
  audience: 'For the pathologists and laboratory technicians of the Nana Hospitals laboratory.',
  intro:
    'A laboratory report is only as good as the analyser behind it. HC360 keeps the daily quality control, the external assessment and the test setup, so that a failed control stops results before they reach a patient.',
  objectives: [
    'Record a quality control run, read its result, and know what a rejected run does to patients’ results.',
    'Evaluate and accept an external quality assessment round.',
    'Find a test’s reference ranges and critical limits in Lab setup, and know who may change them.',
  ],
  modules: ['lab'],
  covers: ['/lab/qc', '/lab/eqas', '/lab/setup'],
  // The provider's survey rounds of this year, as the lab keeps them (nothing is in the register this morning):
  // Potassium: reported yesterday, waiting for the provider's evaluation. Glucose: due next week, no result yet.
  // Creatinine: evaluated, unacceptable, no corrective action yet.
  setup: async ({ api }) => {
    const lab = await api('pathologist');
    const test = async (name) => {
      const found = await lab.get(`/api/v1/lab/tests?search=${encodeURIComponent(name)}&pageSize=20`);
      return found.items.find((t) => t.name === name);
    };
    const scheme = await lab.post('/api/v1/lab/eqas/schemes', {
      name: 'Clinical chemistry EQAS',
      provider: 'CMC Vellore',
      participantCode: 'NH-014',
      roundsPerYear: 6,
      isActive: true,
      version: null,
    });
    const round = async (testName, roundCode, dueDate, sampleReceivedOn) => {
      const labTest = await test(testName);
      const made = await lab.post('/api/v1/lab/eqas/rounds', {
        schemeId: scheme.id,
        labTestId: labTest.id,
        roundCode,
        dueDate,
        sampleReceivedOn,
      });
      return made.id ?? made;
    };
    const current = async (id) => {
      const rounds = await lab.get('/api/v1/lab/eqas/rounds?pageSize=50');
      return rounds.items.find((r) => r.id === id);
    };
    const potassium = await round('Potassium', '2026/11 sample 2', '2026-11-25', '2026-11-17');
    await lab.put(`/api/v1/lab/eqas/rounds/${potassium}/result`, {
      value: 4.3,
      reportedOn: '2026-11-18',
      version: (await current(potassium)).version,
    });
    await round('Glucose, fasting (FBS)', '2026/11 sample 3', '2026-11-25', '2026-11-17');
    const creatinine = await round('Creatinine', '2026/10 sample 1', '2026-11-10', '2026-10-28');
    await lab.put(`/api/v1/lab/eqas/rounds/${creatinine}/result`, {
      value: 1.9,
      reportedOn: '2026-11-05',
      version: (await current(creatinine)).version,
    });
    await lab.put(`/api/v1/lab/eqas/rounds/${creatinine}/evaluation`, {
      assignedValue: 1.5,
      assignedSd: 0.1,
      peerGroup: null,
      evaluatedOn: '2026-11-12',
      version: (await current(creatinine)).version,
    });
  },
  scenes: [
    {
      title: 'Daily quality control',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Laboratory' },
          say: 'Open Laboratory from the menu.',
        },
        {
          nav: 'Quality control',
          say: 'Open Quality control. A control is a sample with a known value. Each control lot has a target and a standard deviation.',
          after: 'Nine control lots are in use, and all nine were accepted today.',
          wait: { role: 'row', name: /Haemoglobin Level 1.*Accepted/ },
          result: { role: 'table', name: "Today's QC by control lot" },
        },
        {
          click: { role: 'button', name: 'Actions for Haemoglobin level 1' },
          say: 'Run the control on the analyser, then record it here. Open the actions of Haemoglobin level 1.',
          wait: { role: 'menuitem', name: 'Record QC run' },
        },
        {
          click: { role: 'menuitem', name: 'Record QC run' },
          say: 'Choose Record QC run. The technician and the pathologist can both record a run.',
          wait: { role: 'dialog', name: /^Record QC run/ },
        },
        {
          fill: [{ role: 'textbox', name: 'Control value' }, '6.5'],
          say: 'The target is 6 g/dL. Type the value the analyser gave. Here, 6.5.',
          after: 'The screen says: Beyond 3 SD, the run will be rejected.',
          wait: { text: /Beyond 3 SD: the run will be rejected/ },
          result: { text: /Beyond 3 SD: the run will be rejected/ },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Record run' },
          say: 'Click Record run. HC360 checks the Westgard rules.',
          after: 'Run rejected. Verification of Haemoglobin is locked until QC passes or a pathologist overrides it.',
          wait: { text: 'Run rejected', exact: true },
          result: { role: 'dialog', name: 'QC run recorded' },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Record corrective action' },
          say: 'A rejected run needs a corrective action. Click Record corrective action.',
          wait: { role: 'dialog', name: /^Review QC run/ },
        },
        {
          fill: [{ role: 'textbox', name: /^Corrective action/ }, 'Analyser recalibrated; control to be repeated.'],
          say: 'Write what you did, such as a recalibration, a new reagent pack or a repeat of the control.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save review' },
          say: 'Click Save review.',
          after: 'Verification locked. Today’s QC was rejected for Haemoglobin.',
          wait: { text: 'Verification locked', exact: true },
          result: { text: 'Verification locked', exact: true },
        },
        {
          show: { role: 'row', name: /Haemoglobin Level 1.*Rejected/ },
          say: 'While the lock stands, no Haemoglobin result can be verified. Correct the problem and run the control again. A pathologist may override the lock, with a reason that is audited.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'External quality assessment',
      steps: [
        {
          nav: 'External quality assessment',
          say: 'Next, open External quality assessment. Here the laboratory is compared with other laboratories. A provider sends a sample, and you report your result.',
          after: 'Three rounds are listed: potassium, fasting glucose and creatinine.',
          wait: { role: 'row', name: /Potassium.*2026\/11 sample 2/ },
        },
        {
          show: { role: 'row', name: /Creatinine.*2026\/10 sample 1/ },
          say: 'The provider returns the assigned value. HC360 works out the z-score. Up to 2 is acceptable, up to 3 a warning, above 3 unacceptable.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /Glucose, fasting \(FBS\)/ },
          say: 'Glucose has no result yet. A technician or a pathologist records the result before the due date. Overdue rounds are counted at the top.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Record evaluation', within: { role: 'row', name: /Potassium/ } },
          say: 'Potassium was reported yesterday. The provider’s evaluation has come. Click Record evaluation.',
          wait: { role: 'dialog', name: /^Provider.s evaluation/ },
        },
        {
          fill: [{ role: 'textbox', name: /^Assigned value/ }, '4.1'],
          say: 'Type the assigned value from the provider’s report.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: /^Standard deviation/ }, '0.2'],
          say: 'Type the standard deviation for assessment.',
          after: 'HC360 shows z = 1.00: Acceptable.',
          wait: { text: /z = 1\.00: Acceptable/ },
          result: { text: /z = 1\.00: Acceptable/ },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          wait: { role: 'row', name: /Potassium.*1\.00 Acceptable/ },
          after: 'The round is evaluated. Its next step is Accept.',
        },
        {
          click: { role: 'button', name: 'Accept', within: { role: 'row', name: /Potassium/ } },
          say: 'Only a pathologist accepts a round. Click Accept.',
          wait: { role: 'dialog', name: /^Accept the evaluation/ },
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'An acceptable round needs no note. Click Save.',
          after: 'The potassium round is accepted today.',
          wait: { text: /^Accepted \d+ Nov 2026$/ },
        },
        {
          show: { role: 'row', name: /Creatinine.*Needed/ },
          say: 'An unacceptable round, like creatinine, is accepted only after its corrective action is linked from the Quality module’s CAPA register.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Test setup',
      steps: [
        {
          nav: 'Lab setup',
          say: 'Finally, open Lab setup. Each test has its record here. Only pathologists and hospital administrators may change it.',
          after: 'The Tests tab lists every test with its bench, tube and target turnaround.',
          wait: { role: 'table', name: 'Lab tests' },
        },
        {
          fill: [{ role: 'searchbox', name: 'Search' }, 'Potassium'],
          say: 'Search for a test by name. Type Potassium.',
          wait: { role: 'row', name: /^Potassium K/ },
        },
        {
          click: { role: 'row', name: /^Potassium K/ },
          say: 'Open the test.',
          wait: { role: 'dialog', name: 'Potassium (K)' },
        },
        {
          click: { role: 'tab', name: /^Reference ranges/ },
          say: 'The test record holds its tube, unit and result type. Open Reference ranges.',
          wait: { role: 'region', name: 'Reference range 2' },
        },
        {
          show: { role: 'region', name: 'Reference range 2' },
          say: 'From 1 month of age, potassium is normal from 3.5 to 5.1. Below 2.5 or above 6.5 is critical.',
          zoom: 1.2,
        },
        {
          fill: [{ within: { role: 'region', name: 'Reference range 2' }, role: 'textbox', name: 'Critical above' }, '7'],
          say: 'The lab calls the doctor for every critical value. Here, raise the upper critical limit to 7.',
        },
        {
          click: { role: 'button', name: 'Save ranges' },
          say: 'Click Save ranges. A higher limit means fewer calls to the doctors, so change a critical limit only with good reason. Where the hospital asks for a second pathologist, the change waits for approval.',
          after: 'HC360 saves the ranges. New results use them straight away; results already entered keep their flags.',
          // The toast is announced twice (the first copy is hidden): the saved state shows as the button going quiet again.
          wait: { css: 'button[disabled]:has-text("Save ranges")' },
          result: { css: 'button[disabled]:has-text("Save ranges")' },
        },
      ],
    },
  ],
  recap: [
    'Record each control run. A rejected run locks verification of that test until QC passes or a pathologist overrides it.',
    'Evaluate an external assessment round, and let a pathologist accept it.',
    'Reference ranges and critical limits are in Lab setup, and a pathologist changes them.',
  ],
  check: [
    {
      q: 'A control run is rejected. What happens to the patients’ results of that test?',
      a: 'They cannot be verified until QC passes again or a pathologist overrides the lock with a reason.',
    },
    {
      q: 'Who accepts an external quality assessment round?',
      a: 'A pathologist. An unacceptable round needs its corrective action linked first.',
    },
  ],
};
