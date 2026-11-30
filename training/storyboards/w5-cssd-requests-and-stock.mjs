// Wave 5 (in-patient services), CSSD part 1 of 2: the overview, the department requests for sterile sets, the sterile
// stock and the packs issued. Recorded as the CSSD technician (Saravanan Thangavel) at 11:10 am. The shelf is empty in
// the morning's snapshot, so the setup makes what the technician would have done earlier: a sterilizer tested with an
// empty BI cycle, one released steam load of packs, two packs already issued (one used on Fatima Begum), and two
// requests from the theatre and the labour ward. The video issues the theatre's urgent request. Part 2 (recalls and
// instrument sets) is w5-cssd-recalls-and-sets.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w5-cssd-requests-and-stock',
  title: 'CSSD: answer department requests, watch the sterile stock and follow the issued packs',
  role: 'CssdTechnician',
  roleLabel: 'CSSD technician',
  user: 'cssd',
  wave: 5,
  alsoFor: ['OtCoordinator'],
  audience: 'For the technicians of the Central Sterile Supply Department, and the OT coordinators who ask them for sets.',
  intro:
    'Departments ask the CSSD for sterile instrument sets. HC360 holds the request, the packs on the shelf and the department that has each pack. This is part one. Part two teaches recalls and instrument sets.',
  objectives: [
    'Read the CSSD overview and a department request for sterile sets.',
    'Issue the packs that answer a request, with the packs that expire first.',
    'Read the sterile stock and the issued packs, and say who records the patient for each pack.',
  ],
  modules: ['cssd'],
  covers: ['/cssd', '/cssd/requests', '/cssd/packs', '/cssd/issues'],
  setup: async ({ api }) => {
    const cssd = await api('cssd');
    const L = '/api/v1/cssd';
    const sets = await cssd.get(`${L}/sets`);
    const byCode = (code) => (sets.items ?? sets).find((x) => x.code === code);
    // A set that stays sterile for two days only, so that the shelf shows a pack close to its date.
    await cssd.post(`${L}/sets`, {
      code: 'TRACH-SET',
      name: 'Tracheostomy dressing set',
      category: 'Ward',
      ownerDepartmentId: null,
      method: 'Steam',
      shelfLifeDays: 2,
      isActive: true,
      notes: null,
      items: [
        { name: 'Plain dissecting forceps', quantity: 1 },
        { name: 'Scissors', quantity: 1 },
        { name: 'Gallipot', quantity: 1 },
      ],
      version: null,
    });
    const trach = ((await cssd.get(`${L}/sets`)).items ?? (await cssd.get(`${L}/sets`))).find((x) => x.code === 'TRACH-SET');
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
      if (bi) await cssd.post(`${L}/loads/${load.id}/biological-indicator`, { result: 'Pass', lot: null });
      return load;
    };
    const base = { sterilizerName: 'Autoclave 1', method: 'Steam', program: '134 °C wrapped', containsImplants: false, operatorName: 'Saravanan Thangavel', notes: null };
    // A sterilizer that HC360 has not met takes an empty test cycle first; its biological indicator is read as passed.
    await runCycle({ ...base, program: '134 °C empty test', packs: [], carriesBiologicalIndicator: true }, true);
    const load = await runCycle({
      ...base,
      packs: [
        { instrumentSetId: byCode('MAJOR-TRAY').id, quantity: 3 },
        { instrumentSetId: byCode('MINOR-TRAY').id, quantity: 4 },
        { instrumentSetId: byCode('DELIVERY-SET').id, quantity: 3 },
        { instrumentSetId: byCode('DRESSING-SET').id, quantity: 3 },
        { instrumentSetId: trach.id, quantity: 2 },
      ],
    });
    await cssd.post(`${L}/loads/${load.id}/release`);

    // Two packs went out earlier this morning: a minor tray to the theatre, a dressing set to General Medicine (used
    // on Fatima Begum).
    const shelf = await cssd.get(`${L}/packs`);
    const pack = (setId) => shelf.find((p) => p.instrumentSetId === setId);
    const toTheatre = await cssd.post(`${L}/issues`, {
      departmentId: dept('Operation Theatre'),
      cssdRequestId: null,
      issuedToName: 'OT nurse Latha',
      packIds: [pack(byCode('MINOR-TRAY').id).id],
    });
    const toWard = await cssd.post(`${L}/issues`, {
      departmentId: dept('General Medicine'),
      cssdRequestId: null,
      issuedToName: 'Nurse Deepa Raman',
      packIds: [pack(byCode('DRESSING-SET').id).id],
    });
    const desk = await api('frontoffice');
    const found = await desk.get(`/api/v1/patients?search=${encodeURIComponent('Fatima Begum')}&pageSize=5`);
    const fatima = (found.items ?? found).find((p) => p.fullName === 'Fatima Begum');
    await cssd.post(`${L}/issues/${(toWard.items ?? toWard)[0].id}/use`, { patientId: fatima.id, usedAt: null });
    void toTheatre;

    // The requests made by the theatre (urgent) and by the labour ward.
    const theatre = await api('theatre');
    await theatre.post(`${L}/requests`, {
      departmentId: dept('Operation Theatre'),
      requiredBy: '2026-11-19T12:30:00+05:30',
      priority: 'Urgent',
      notes: 'Afternoon list, OT-2',
      lines: [
        { instrumentSetId: byCode('MAJOR-TRAY').id, quantity: 1 },
        { instrumentSetId: byCode('MINOR-TRAY').id, quantity: 2 },
      ],
    });
    await theatre.post(`${L}/requests`, {
      departmentId: dept('Obstetrics & Gynaecology'),
      requiredBy: '2026-11-20T08:00:00+05:30',
      priority: 'Routine',
      notes: null,
      lines: [{ instrumentSetId: byCode('DELIVERY-SET').id, quantity: 2 }],
    });
  },
  scenes: [
    {
      title: 'The CSSD overview',
      steps: [
        {
          // The sign-in lands on a screen that loads before the setup's data exists: load it again, so that the
          // overview counts what the setup made.
          before: async ({ page }) => {
            await page.reload();
            await page.waitForLoadState('networkidle');
          },
          click: { within: nav, role: 'button', name: 'CSSD' },
          say: 'Open CSSD from the menu.',
        },
        {
          nav: 'Overview',
          say: 'Choose Overview.',
          after: 'The overview counts the department’s work for the last thirty days.',
          wait: { role: 'heading', name: 'CSSD', level: 1 },
        },
        {
          show: { role: 'button', name: /^Open requests/ },
          say: 'Open requests are the sets that departments asked for and CSSD has not issued.',
          zoom: 1.2,
        },
        {
          show: { role: 'button', name: /^Expiring in 2 days/ },
          say: 'Expiring in 2 days counts packs that are close to their date. Issue these first.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'Sterile stock by set' },
          say: 'This table counts the packs on the shelf for each set. A set with none on the shelf is shown in red.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Answer a request',
      steps: [
        {
          nav: 'Requests',
          say: 'Open Requests.',
          after: 'Open requests are listed with the urgent ones first, then the oldest.',
          wait: { role: 'heading', name: 'CSSD requests' },
        },
        {
          show: { role: 'row', name: /Operation Theatre/ },
          say: 'The Operation Theatre has an urgent request for a major tray and two minor trays.',
          zoom: 1.2,
        },
        {
          show: { role: 'button', name: 'Request sets' },
          say: 'The OT coordinator or the ward in-charge asks for sets with Request sets. An urgent request alerts the CSSD.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'row', name: /Operation Theatre/ }, role: 'button', name: 'Issue' },
          say: 'The CSSD answers the request. Click Issue on the urgent request.',
          after: 'The Issue screen opens with the department and the request already chosen.',
          wait: { role: 'heading', name: /^Request / },
        },
        {
          click: { role: 'button', name: /^Add 1 soonest-expiring/ },
          say: 'Add the packs for the first line. HC360 takes the pack that expires first.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: /^Add 2 soonest-expiring/ },
          say: 'Then the packs for the second line.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Received by' }, 'OT nurse Latha'],
          say: 'Write the name of the person who collects the packs.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: /^Issue 3 packs/ },
          say: 'Click Issue.',
          after: 'The three packs are issued to the Operation Theatre.',
          wait: { role: 'dialog', name: 'Packs issued' },
        },
        {
          press: 'Escape',
          say: 'Close the window.',
        },
        {
          nav: 'Requests',
          say: 'Open Requests again.',
          wait: { role: 'heading', name: 'CSSD requests' },
        },
        {
          click: { role: 'switch', name: 'Include closed' },
          say: 'Closed requests are hidden. Switch on Include closed to see them.',
          after: 'The theatre’s request is now Issued. Each pack counts towards its line until the line is filled.',
          wait: { role: 'row', name: /Operation Theatre.*Issued/ },
        },
      ],
    },
    {
      title: 'The sterile stock',
      steps: [
        {
          nav: 'Sterile stock',
          say: 'Open Sterile stock.',
          after: 'The shelf lists each pack that is on the shelf, with the pack that expires first at the top.',
          wait: { role: 'heading', name: 'Sterile stock' },
        },
        {
          show: { role: 'table', name: 'Sterile packs' },
          say: 'Each pack has its own number, its set, the cycle that made it and a Use by date. The date is the release date plus the days the set stays sterile.',
          zoom: 1.2,
        },
        {
          select: [{ label: 'Set' }, 'Tracheostomy dressing set'],
          native: true,
          say: 'Choose a set to see only its packs. This set stays sterile for two days only.',
          after: 'A pack close to its date shows how many days are left.',
          wait: { text: /days left/, exact: false },
          zoom: 1.2,
        },
        {
          show: { role: 'combobox', name: 'Status' },
          say: 'Status shows packs that are in a sterilizer, issued, returned soiled, recalled or to be reprocessed. A pack past its date shows Expired: reprocess and cannot be issued.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'The issued packs',
      steps: [
        {
          nav: 'Issued packs',
          say: 'Open Issued packs.',
          after: 'Every pack that left the CSSD is listed, with the department, the day and who collected it.',
          wait: { role: 'row', name: /Nurse Deepa Raman/ },
        },
        {
          show: { role: 'row', name: /Nurse Deepa Raman/ },
          say: 'This dressing set went to General Medicine, and the screen shows it as Used.',
          zoom: 1.2,
        },
        {
          show: { role: 'button', name: 'Used on patient' },
          say: 'The department that opens a pack records the patient it was used on. That is the ward’s or the theatre’s job, and it lets a recall reach every patient.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'The overview counts open requests, packs close to their date and the sterile stock of each set.',
    'Answer a request from Requests: choose Issue, add the packs that expire first and write who collects them.',
    'Issued packs shows where each pack is. The department records the patient it was used on.',
  ],
  check: [
    {
      q: 'Which packs does HC360 add first when you answer a request?',
      a: 'The packs that expire first.',
    },
    {
      q: 'Why does the department record the patient each pack was used on?',
      a: 'If the load is recalled, the recall can reach every patient.',
    },
  ],
};
