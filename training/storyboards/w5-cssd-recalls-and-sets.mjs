// Wave 5 (in-patient services), CSSD part 2 of 2: recalls and instrument sets. Recorded as the CSSD technician
// (Saravanan Thangavel) at 11:10 am. The setup makes what happened earlier: Autoclave 2 was tested with an empty BI
// cycle, ran one load that carried a biological indicator (two minor trays, two dressing sets), the load was
// released, a minor tray went to the theatre and a dressing set to General Medicine (used on Fatima Begum), and then
// the load's biological indicator was read as failed, which recalled the load. Part 1 is w5-cssd-requests-and-stock.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w5-cssd-recalls-and-sets',
  title: 'CSSD: act on a recall and keep the instrument sets',
  role: 'CssdTechnician',
  roleLabel: 'CSSD technician',
  user: 'cssd',
  wave: 5,
  alsoFor: ['OtCoordinator'],
  audience: 'For the technicians of the Central Sterile Supply Department, and the OT coordinators who receive recall alerts.',
  intro:
    'When a sterilizer load fails its biological indicator after release, its packs must come back. HC360 shows every pack and every patient it touched. This is part two. Part one taught requests, stock and issued packs.',
  objectives: [
    'Read a recall: which packs, which departments and which patients.',
    'Acknowledge a recalled pack, and say what was done with it.',
    'Read an instrument set and its count sheet, and add a new set.',
  ],
  modules: ['cssd'],
  covers: ['/cssd/recalls', '/cssd/sets'],
  setup: async ({ api }) => {
    const cssd = await api('cssd');
    const L = '/api/v1/cssd';
    const sets = await cssd.get(`${L}/sets`);
    const byCode = (code) => (sets.items ?? sets).find((x) => x.code === code);
    const departments = await cssd.get('/api/v1/masters/lookups/departments');
    const dept = (name) => departments.find((d) => d.name === name).id;
    const runCycle = async (body, bi) => {
      const load = await cssd.post(`${L}/loads`, body);
      await cssd.post(`${L}/loads/${load.id}/start`);
      await cssd.post(`${L}/loads/${load.id}/complete`, {
        temperatureC: 134,
        pressureKpa: null,
        exposureMinutes: 4,
        chemicalIndicator: 'Pass',
      });
      if (bi) await cssd.post(`${L}/loads/${load.id}/biological-indicator`, { result: bi, lot: null });
      return load;
    };
    const base = { sterilizerName: 'Autoclave 2', method: 'Steam', program: '134 °C wrapped', containsImplants: false, operatorName: 'Saravanan Thangavel', notes: null };
    await runCycle({ ...base, program: '134 °C empty test', packs: [], carriesBiologicalIndicator: true }, 'Pass');
    const load = await runCycle({
      ...base,
      carriesBiologicalIndicator: true,
      packs: [
        { instrumentSetId: byCode('MINOR-TRAY').id, quantity: 2 },
        { instrumentSetId: byCode('DRESSING-SET').id, quantity: 2 },
      ],
    });
    await cssd.post(`${L}/loads/${load.id}/release`);
    const shelf = await cssd.get(`${L}/packs`);
    const pack = (code) => shelf.find((p) => p.instrumentSetId === byCode(code).id);
    const toTheatre = await cssd.post(`${L}/issues`, {
      departmentId: dept('Operation Theatre'),
      cssdRequestId: null,
      issuedToName: 'OT nurse Latha',
      packIds: [pack('MINOR-TRAY').id],
    });
    const toWard = await cssd.post(`${L}/issues`, {
      departmentId: dept('General Medicine'),
      cssdRequestId: null,
      issuedToName: 'Nurse Deepa Raman',
      packIds: [pack('DRESSING-SET').id],
    });
    const desk = await api('frontoffice');
    const found = await desk.get(`/api/v1/patients?search=${encodeURIComponent('Fatima Begum')}&pageSize=5`);
    const fatima = (found.items ?? found).find((p) => p.fullName === 'Fatima Begum');
    await cssd.post(`${L}/issues/${(toWard.items ?? toWard)[0].id}/use`, { patientId: fatima.id, usedAt: null });
    void toTheatre;
    // The biological indicator is read after incubation: it failed.
    await cssd.post(`${L}/loads/${load.id}/biological-indicator`, { result: 'Fail', lot: null });
  },
  scenes: [
    {
      title: 'Act on a recall',
      steps: [
        {
          before: async ({ page }) => {
            await page.reload();
            await page.waitForLoadState('networkidle');
          },
          click: { within: nav, role: 'button', name: 'CSSD' },
          say: 'Open CSSD from the menu.',
        },
        {
          nav: 'Recalls',
          say: 'Open Recalls.',
          after: 'A load failed its biological indicator after release. Its packs are listed here.',
          wait: { text: /recalled packs need action/, exact: false },
        },
        {
          show: { text: /recalled packs need action/, exact: false },
          say: 'The banner counts the packs that need action. It also counts the packs already used on patients. Infection control must be told about those.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Open recalls' },
          say: 'Each row is a pack that left the CSSD. It shows the pack, its department, its status and why it was recalled.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /Used on patient/ },
          say: 'This dressing set was used on a patient. That is why the department records the patient for every pack.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'row', name: /Minor surgical tray/ }, role: 'button', name: 'Load report' },
          say: 'The recall comes from a load. Click Load report to see everything that load touched.',
          after: 'The load page opens on where its packs went.',
          wait: { text: 'Patients exposed' },
        },
        {
          show: { text: 'Patients exposed' },
          say: 'The report counts the issues of the load, the recalls acknowledged and the patients exposed. These patients go to infection control.',
          zoom: 1.2,
        },
        {
          nav: 'Recalls',
          say: 'Go back to Recalls.',
          wait: { role: 'heading', name: 'Open recalls' },
        },
        {
          click: { within: { role: 'row', name: /Minor surgical tray/ }, role: 'button', name: 'Acknowledge' },
          say: 'The minor tray was not used. Click Acknowledge on its row.',
          wait: { role: 'alertdialog', name: /^Acknowledge recall of/ },
        },
        {
          fill: [{ label: 'Action taken' }, 'Pack returned to CSSD unopened; OT in charge informed'],
          say: 'Write what was done with the pack. For example, returned unopened to CSSD.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'alertdialog', name: /^Acknowledge recall of/ }, role: 'button', name: 'Acknowledge' },
          say: 'Click Acknowledge.',
          after: 'The row leaves the list. The banner now counts one pack.',
          wait: { text: /1 recalled packs need action/, exact: false },
        },
        {
          click: { within: { role: 'row', name: /Dressing set/ }, role: 'button', name: 'Acknowledge' },
          say: 'The dressing set was used on a patient. Click Acknowledge on its row.',
          wait: { role: 'alertdialog', name: /^Acknowledge recall of/ },
        },
        {
          show: { text: /infection control has been informed/, exact: false },
          say: 'For a pack used on a patient, record that infection control has been informed, and what follow-up was arranged.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Action taken' }, 'Infection control informed; ward doctor reviewing the patient'],
          say: 'Write the action taken.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'alertdialog', name: /^Acknowledge recall of/ }, role: 'button', name: 'Acknowledge' },
          say: 'Click Acknowledge.',
          after: 'No open recalls remain.',
          wait: { text: 'No open recalls' },
        },
        {
          show: { role: 'table', name: 'Recalled loads' },
          say: 'The failed load stays on record here, with the sterilizer and the reason it failed.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Keep the instrument sets',
      steps: [
        {
          nav: 'Instrument sets',
          say: 'Open Instrument sets.',
          after: 'Each set shows its method, the number of instruments, the days it stays sterile and the packs on the shelf.',
          wait: { role: 'heading', name: 'Instrument sets' },
        },
        {
          click: { role: 'row', name: /Minor surgical tray/ },
          say: 'Click a set to read its count sheet.',
          wait: { role: 'dialog', name: /^Edit Minor surgical tray/ },
        },
        {
          show: { label: 'Instrument 5' },
          say: 'The count sheet lists every instrument and how many are in the tray. It is checked when a used tray comes back. A change applies to trays packed from now on.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Cancel' },
          say: 'Nothing changes. Click Cancel.',
          wait: { role: 'button', name: 'Add set' },
        },
        {
          click: { role: 'button', name: 'Add set' },
          say: 'To add a new tray, click Add set.',
          wait: { role: 'dialog', name: 'Add instrument set' },
        },
        {
          fill: [{ label: 'Code' }, 'ENT-SET'],
          say: 'Type a short code.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Name' }, 'ENT minor set'],
          say: 'Type the name of the set.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Instrument 1' }, 'Ear speculum'],
          say: 'Write the first instrument of the count sheet.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Quantity of instrument 1' }, '4'],
          say: 'And how many of it are in the tray.',
          zoom: 1.3,
        },
        {
          show: { label: 'Sterile for (days)' },
          say: 'Sterile for is the number of days a pack stays sterile after its release date. It sets the Use by date.',
          zoom: 1.3,
        },
        {
          show: { role: 'switch', name: /^Implant set/ },
          say: 'Switch on Implant set for a tray of screws, plates or prostheses. Every load with it waits for its biological indicator.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'dialog', name: 'Add instrument set' }, role: 'button', name: 'Add set' },
          say: 'Click Add set.',
          after: 'The new set is in the list, with no packs on the shelf yet.',
          wait: { role: 'row', name: /ENT minor set/ },
        },
      ],
    },
  ],
  recap: [
    'A failed biological indicator after release recalls the packs. Read them in Recalls, with the patients they were used on.',
    'Acknowledge each recalled pack and write what was done. For a pack used on a patient, record that infection control is informed.',
    'Each instrument set has a count sheet, a method and the days it stays sterile. Mark a set of implants as an implant set.',
  ],
  check: [
    {
      q: 'What must you record when a recalled pack was used on a patient?',
      a: 'That infection control has been informed, and what follow-up was arranged.',
    },
    {
      q: 'What does HC360 do with a load that holds an implant set?',
      a: 'The load waits for its biological indicator before release.',
    },
  ],
};
