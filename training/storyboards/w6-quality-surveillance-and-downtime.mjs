// Wave 6 (back office): the quality manager's infection surveillance, device adverse events and downtime log (second of
// two parts; the first is w6-quality-dashboard-and-capa). Recorded as the quality manager (Dr. Meera Krishnan) at
// 11:10 am. setup() makes what the ward and the laboratory did earlier: a urinary catheter in Fatima Begum (NH26000010)
// and the suspected infection that the team raised, and a power failure two days ago whose paper records wait for entry.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-quality-surveillance-and-downtime',
  title: 'Quality: infection surveillance, device adverse events and the downtime log',
  role: 'QualityManager',
  roleLabel: 'Quality manager',
  user: 'quality',
  wave: 6,
  audience: 'For the quality manager of Nana Hospitals, who has watched the dashboard and corrective actions video.',
  intro:
    'Three more screens keep the hospital safe. Infection surveillance decides which infections are hospital-acquired. The device register reports device failures to the national programme. The downtime log records every time HC360 was not available.',
  objectives: [
    'Review a suspected hospital-acquired infection against its checklist and confirm it.',
    'Report a device adverse event and record it as sent.',
    'Record a downtime drill and sign off the back-entry of a downtime.',
  ],
  modules: ['quality'],
  covers: ['/quality/hai', '/quality/mvpi', '/quality/downtime'],
  setup: async ({ api }) => {
    const nurse = await api('nurse');
    const quality = await api('quality');
    // The ward put a urinary catheter in Fatima Begum before her admission to the ward, in casualty.
    const admitted = await nurse.get('/api/v1/inpatient/admissions?search=NH26000010&activeOnly=true&pageSize=5');
    const stay = admitted.items.find((a) => a.uhid === 'NH26000010');
    if (!stay) throw new Error('Setup: Fatima Begum’s admission is missing.');
    const catheter = await nurse.post('/api/v1/quality/hai/devices', {
      admissionId: stay.id,
      admissionNumber: null,
      device: 'UrinaryCatheter',
      detail: 'Foley 14 Fr',
      insertedAt: '2026-11-17T22:00:00+05:30',
      notes: null,
    });
    await quality.post('/api/v1/quality/hai/cases', {
      type: 'Cauti',
      patientId: catheter.patientId ?? stay.patientId,
      deviceEpisodeId: catheter.id,
      eventOn: '2026-11-19',
      organism: 'Escherichia coli',
      notes: 'Fever this morning and a urine culture sent from the ward.',
    });
    // A power failure two days ago, ended, with paper records kept while HC360 was down.
    await quality.post('/api/v1/quality/downtime', {
      kind: 'Unplanned',
      cause: 'PowerFailure',
      affected: 'All of HC360',
      description: 'The mains power failed and the generator took 40 minutes to start.',
      startedAt: '2026-11-17T02:10:00+05:30',
      endedAt: '2026-11-17T02:50:00+05:30',
      actionsTaken: 'The wards and the laboratory kept paper records until the power came back.',
    });
  },
  scenes: [
    {
      title: 'Review a suspected infection',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Quality and safety' },
          say: 'Open Quality and safety from the menu.',
        },
        {
          nav: 'Infection surveillance (HAI)',
          say: 'Open Infection surveillance.',
          after: 'The cases to review are listed, and below them the infection rates by month.',
          wait: { role: 'row', name: /Fatima|NH26000010/ },
        },
        {
          show: { role: 'row', name: /NH26000010/ },
          say: 'A positive culture on a patient with a device raises a case. This one is Fatima Begum’s, still Suspected.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /NH26000010/ },
          say: 'Open the case.',
          wait: { role: 'button', name: 'Confirm' },
        },
        {
          show: { text: /Urinary catheter in from/ },
          say: 'The case shows the patient, the culture and the catheter, with its device day.',
          zoom: 1.2,
        },
        {
          click: { role: 'checkbox', name: /^Urine culture/ },
          say: 'Tick what the record shows. First, the urine culture.',
        },
        {
          click: { role: 'checkbox', name: /^Fever/ },
          say: 'Then tick Fever. The definition needs a culture and a sign.',
        },
        {
          click: { role: 'button', name: 'Save checklist' },
          say: 'Click Save checklist.',
          after: 'The checklist now meets the surveillance definition.',
          wait: { text: /the checklist meets the surveillance definition/ },
        },
        {
          click: { role: 'button', name: 'Confirm' },
          say: 'Now click Confirm. HC360 refuses a case that does not meet the definition.',
          wait: { text: 'No cases' },
        },
        {
          select: [{ label: 'Show' }, 'Confirmed'],
          native: true,
          say: 'Choose Confirmed to see the case again.',
          wait: { role: 'row', name: /NH26000010.*Confirmed/ },
        },
        {
          show: { role: 'table', name: 'HAI rates by month' },
          say: 'The rates are per 1,000 device days. Nurses record each line and catheter, and HC360 counts the days.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Report a device adverse event',
      steps: [
        {
          nav: 'Device adverse events (MvPI)',
          say: 'Open Device adverse events.',
          after: 'MvPI is the national programme that collects adverse events with medical devices.',
          wait: { role: 'heading', name: 'Device adverse events (MvPI)' },
        },
        {
          click: { role: 'button', name: 'Report a device adverse event' },
          say: 'A syringe pump failed its check before use. Click Report a device adverse event.',
          wait: { role: 'dialog', name: /^Report a device adverse event/ },
        },
        {
          click: { role: 'checkbox', name: 'No patient involved' },
          say: 'No patient was connected to it. Tick No patient involved.',
        },
        {
          fill: [{ label: 'Where it happened' }, 'Female general ward'],
          say: 'Write where it happened.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'What happened' }, 'The syringe pump display went blank and it did not start at the check before use.'],
          say: 'Write what happened.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Brand or trade name' }, 'Syringe pump SP-200'],
          say: 'Name the device.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Manufacturer' }, 'Medisafe Devices'],
          say: 'Then its manufacturer.',
          zoom: 1.3,
        },
        {
          fill: [{ label: /^Serial no\./ }, 'SP200-04417'],
          say: 'And a serial number.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Kept at' }, 'Biomedical store, quarantine shelf'],
          say: 'MvPI may ask to examine the device. Say where it is kept.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Designation' }, 'Quality manager'],
          say: 'Write your designation.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save draft' },
          say: 'Click Save draft. MvPI needs these facts before the report is sent.',
          after: 'The report is a draft with its own number. It is ready to send.',
          wait: { role: 'button', name: 'Record as sent' },
        },
        {
          click: { role: 'button', name: 'Record as sent' },
          say: 'Print the form and send it to MvPI. Then click Record as sent.',
          wait: { role: 'dialog', name: /^Record .* as sent to MvPI/ },
        },
        {
          fill: [{ label: /^MvPI or monitoring centre reference/ }, 'MVPI-DEMO-0412'],
          say: 'Write the reference that MvPI gives. It can be added later.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog' }, role: 'button', name: 'Record as sent' },
          say: 'Click Record as sent.',
          after: 'The report is Sent to MvPI. A sent report cannot change. What is learned later goes on a follow-up report.',
          wait: { role: 'button', name: 'Add a follow-up' },
        },
      ],
    },
    {
      title: 'The downtime log',
      steps: [
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the report.',
        },
        {
          nav: 'Downtime',
          say: 'Open Downtime.',
          after: 'Every time HC360 was not available is recorded here, with each drill of the downtime procedure.',
          wait: { role: 'row', name: /power failure/i },
        },
        {
          show: { role: 'row', name: /power failure/i },
          say: 'This power failure ended on 17 November. Its status is Back-entry pending: the paper records kept meanwhile are not yet signed off.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /power failure/i },
          say: 'Open it.',
          wait: { role: 'dialog', name: /^Sign off the back-entry/ },
        },
        {
          fill: [{ label: 'Paper records entered' }, '14'],
          say: 'Sign off only when every paper record has been entered in HC360 and checked against the paper. Enter how many there were.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog' }, role: 'button', name: 'Sign off' },
          say: 'Click Sign off.',
          after: 'The downtime is Closed, with 14 paper records entered.',
          wait: { text: '14 paper records entered' },
        },
        {
          click: { role: 'button', name: 'Record downtime' },
          say: 'The procedure must be rehearsed. Click Record downtime, for a drill.',
          wait: { role: 'dialog', name: 'Record downtime' },
        },
        {
          select: [{ label: 'Kind' }, 'Drill'],
          native: true,
          say: 'Choose the kind Drill.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'What could not be used' }, 'Casualty and out-patient registration'],
          say: 'Say what was not used.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Started' }, '2026-11-18T10:00'],
          say: 'Enter when it started.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Ended' }, '2026-11-18T10:45'],
          say: 'And when it ended.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog' }, role: 'button', name: /^Record/ },
          say: 'Click Record.',
          after: 'The drill is in the log, and the figures above count it.',
          wait: { role: 'row', name: /Drill,/ },
        },
      ],
    },
  ],
  recap: [
    'Review a suspected infection against its checklist. HC360 confirms it only when the checklist meets the definition.',
    'Report a device adverse event on the MvPI form, and record it as sent with the reference. A sent report cannot change.',
    'Record every downtime and every drill. Sign off its back-entry only when every paper record is entered and checked.',
  ],
  check: [
    {
      q: 'When can a suspected infection be confirmed?',
      a: 'When its checklist meets the surveillance definition. HC360 refuses to confirm a case that does not.',
    },
    {
      q: 'When is the back-entry of a downtime signed off?',
      a: 'When every paper record kept during the downtime has been entered in HC360 and checked against the paper.',
    },
  ],
};
