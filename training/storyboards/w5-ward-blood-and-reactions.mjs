// Wave 5 (in-patient care goes live): what the ward asks of the hospital's supply departments, part two: a blood
// request for an admitted patient, and a transfusion reaction reported at once. The blood bank's own video
// (w4-blood-bank-units-and-reactions) shows its side: units, holds, the investigation. Recorded as the staff nurse
// Deepa Raman at 11:10 am. Setup, as the blood bank's morning would have made it: a second officer (account
// bloodbank2) registered a donor, collected a bag and entered the results, and the officer verified them; the bag was
// separated into red cells, plasma and platelets. Mid-video, after the nurse sends her request, the officer groups the
// sample twice (two samples, two officers), cross-matches and issues a unit, through the API. Donor, patient group and
// results are invented for training.

const nav = { role: 'navigation', name: 'Main navigation' };
const report = { role: 'dialog', name: /^Report a transfusion reaction/ };

export default {
  id: 'w5-ward-blood-and-reactions',
  title: 'Wards: ask for blood and report a transfusion reaction',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  desk: true,
  wave: 5,
  audience: 'For the staff nurses of the wards of Nana Hospitals.',
  intro:
    'The blood bank groups, cross-matches and issues blood. The ward asks for it, and the ward sees a reaction first. This video follows one patient, Fatima Begum in bed GWF-01: a blood request, then a transfusion reaction.',
  objectives: [
    'Request blood for an admitted patient, with its urgency and indication.',
    'Find a request and the units issued on it.',
    'Report a transfusion reaction at once, and know what to do first.',
  ],
  modules: ['blood-bank'],
  covers: ['/blood-bank/requests/new', '/blood-bank/reactions'],
  setup: async ({ api }) => {
    const { firstSignIn } = await import('../../src/web/demo/lib/api.mjs');
    const admin = await api('admin');
    const roles = await admin.get('/api/v1/admin/roles');
    const facilityId = admin.me.facilityId ?? admin.me.defaultFacilityId;
    const temporary = `Trn-first-${crypto.randomUUID().slice(0, 12)}`;
    const created = await admin.post('/api/v1/admin/users', { userName: 'bloodbank2', displayName: 'Kavitha Raman', email: null, phone: null, roleIds: [roles.find((r) => r.name === 'BloodBankOfficer').id], facilityIds: [facilityId], defaultFacilityId: facilityId, practitionerId: null, temporaryPassword: temporary });
    for (const id of [created.approvalId, created.practitionerLinkApprovalId]) {
      if (!id) continue;
      const checker = await api('hospitaladmin');
      const request = await checker.get(`/api/v1/approvals/${id}`);
      await checker.post(`/api/v1/approvals/${id}/approve`, { note: null, version: request.version });
    }
    await firstSignIn('bloodbank2', temporary);
    const second = await api('bloodbank2');
    const first = await api('bloodbank');
    const questions = await second.get('/api/v1/blood-bank/donor-questions');
    const address = { line1: null, line2: null, city: 'Theni', district: null, state: 'Tamil Nadu', pinCode: null, country: 'India' };
    // A donor, a screened bag, its units separated, results entered by the second officer and verified by the first.
    const donor = await second.post('/api/v1/blood-bank/donors', { firstName: 'Murugan', lastName: 'Selvam', gender: 'Male', dateOfBirth: '1990-03-12', bloodGroup: 'OPositive', phone: '9876501234', email: null, address, occupation: null, consentToNotify: true, notes: null });
    const screening = await second.post(`/api/v1/blood-bank/donors/${donor.id}/screenings`, { haemoglobinGdl: 14.2, weightKg: 70, systolic: 120, diastolic: 80, pulse: 72, temperatureC: 36.8, answers: questions.filter((q) => !q.onlyFor || q.onlyFor === 'Male').map((q) => ({ key: q.key, yes: false })) });
    const made = await second.post(`/api/v1/blood-bank/donors/${donor.id}/donations`, { screeningId: screening.id, bagNumber: null, bagType: 'Triple', volumeMl: 450, type: 'Voluntary', replacementForPatientId: null, collectedAt: null, donorReaction: null, notes: null });
    await second.post(`/api/v1/blood-bank/donations/${made.id}/components`, { components: [
      { type: 'PRBC', volumeMl: null, storageLocation: 'Blood bank refrigerator 1' },
      { type: 'FFP', volumeMl: null, storageLocation: 'Blood bank freezer 1' },
      { type: 'PlateletConcentrate', volumeMl: null, storageLocation: 'Platelet agitator 1' },
    ] });
    const detail = await second.get(`/api/v1/blood-bank/donations/${made.id}`);
    await second.put(`/api/v1/blood-bank/donations/${made.id}/lab-results`, { bloodGroup: 'OPositive', hiv: 'NonReactive', hbsAg: 'NonReactive', hcv: 'NonReactive', syphilis: 'NonReactive', malaria: 'NonReactive', version: detail.version });
    const entered = await second.get(`/api/v1/blood-bank/donations/${made.id}`);
    await first.post(`/api/v1/blood-bank/donations/${made.id}/lab-results/verify`, { version: entered.version });
  },
  scenes: [
    {
      title: 'Ask for blood',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Blood bank' },
          say: 'Open Blood bank from the menu.',
        },
        {
          nav: 'Request blood',
          say: 'Fatima Begum’s haemoglobin is low, and her doctor wants red cells for her. Open Request blood.',
          wait: { role: 'heading', name: 'Request blood' },
        },
        {
          fill: [{ label: 'Patient' }, 'Fatima'],
          say: 'Search for the patient.',
          wait: { role: 'option', name: /Fatima Begum/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Fatima Begum/ },
          say: 'Choose Fatima Begum.',
          zoom: 1.3,
        },
        {
          show: { role: 'combobox', name: 'Component' },
          say: 'The component is packed red cells. The list also offers whole blood, plasma, platelets and cryoprecipitate. Units is one.',
          zoom: 1.4,
        },
        {
          click: { role: 'radio', name: 'Emergency' },
          say: 'Choose the urgency. Click Emergency, to read what it does.',
          after: 'The screen explains it.',
          wait: { text: 'Emergency request' },
          zoom: 1.2,
        },
        {
          show: { text: 'Emergency request' },
          say: 'The blood bank is alerted at once. Send the sample immediately anyway. A doctor can authorise release of uncross-matched blood.',
          zoom: 1.3,
        },
        {
          click: { role: 'radio', name: 'Urgent' },
          say: 'Now choose Urgent.',
          zoom: 1.4,
        },
        {
          fill: [{ label: 'Indication' }, 'Anaemia with pneumonia'],
          say: 'Write the indication. It stays with the request for transfusion audits.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Latest haemoglobin (g/dL)' }, '7.4'],
          say: 'Type her latest haemoglobin.',
          zoom: 1.4,
        },
        {
          click: { role: 'button', name: 'Send request' },
          say: 'Click Send request.',
          after: 'The request opens, with its number. The blood bank groups the sample and cross-matches. This page updates as they work.',
          wait: { role: 'heading', name: /Packed red cells/ },
        },
        {
          show: { role: 'heading', name: 'Patient’s blood group' },
          say: 'Now send her blood sample to the blood bank. It is grouped there. Every grouping records who drew the sample, and when.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Find the request and its units',
      steps: [
        {
          nav: 'Blood requests',
          // The blood bank groups the sample on two samples, cross-matches and issues a unit, through the API.
          before: async ({ page, api }) => {
            const id = new URL(page.url()).pathname.split('/').pop();
            const first = await api('bloodbank');
            const second = await api('bloodbank2');
            await first.post(`/api/v1/blood-bank/requests/${id}/grouping`, { bloodGroup: 'OPositive', sampleDrawnAt: '2026-11-19T10:55:00+05:30', sampleDrawnBy: 'Deepa Raman, ward nurse', newSample: false });
            await second.post(`/api/v1/blood-bank/requests/${id}/grouping`, { bloodGroup: 'OPositive', sampleDrawnAt: '2026-11-19T11:05:00+05:30', sampleDrawnBy: 'Deepa Raman, ward nurse', newSample: true });
            const units = await first.get(`/api/v1/blood-bank/requests/${id}/compatible-units`);
            const unit = (units.items ?? units)[0];
            await first.post(`/api/v1/blood-bank/requests/${id}/crossmatches`, { componentId: unit.id, method: 'ImmediateSpin', result: 'Compatible', remarks: null });
            await first.post(`/api/v1/blood-bank/requests/${id}/issues`, { componentId: unit.id, issuedToName: 'Deepa Raman, ward nurse' });
          },
          say: 'The blood bank groups the sample, cross-matches and issues a unit. Open Blood requests.',
          after: 'Open requests are listed, emergencies first. This one is issued, so it has left the list.',
          wait: { text: 'No open blood requests' },
          result: { role: 'heading', name: 'Blood requests' },
        },
        {
          click: { role: 'switch', name: 'Include issued and cancelled' },
          say: 'Switch on Include issued and cancelled.',
          after: 'Fatima Begum’s request is listed as Issued.',
          wait: { role: 'row', name: /Fatima Begum/ },
        },
        {
          click: { role: 'row', name: /Fatima Begum/ },
          say: 'Open her request.',
          wait: { role: 'table', name: 'Issued units' },
        },
        {
          show: { role: 'table', name: 'Issued units' },
          say: 'The issued unit is here, with its number and who it went to. Return an unused unit within 30 minutes, with the cold chain kept. Report any reaction at once.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Report a transfusion reaction',
      steps: [
        {
          click: { role: 'button', name: 'Reaction' },
          say: 'During the transfusion, Fatima shivers and her temperature rises. Click Reaction on the unit.',
          wait: report,
        },
        {
          show: { text: 'First: stop the transfusion' },
          say: 'First, stop the transfusion. Keep the line open with normal saline. Check her identity against the unit label. Inform the doctor. Send the bag with a fresh blood and urine sample to the blood bank.',
          zoom: 1.3,
        },
        {
          show: { role: 'switch', name: 'Transfusion stopped' },
          say: 'Transfusion stopped is on. Switch it off only if it is not true.',
          zoom: 1.4,
        },
        {
          fill: [{ label: 'Reaction started' }, '2026-11-19T11:14'],
          say: 'Set the time the reaction started. It cannot be before the unit was issued.',
          zoom: 1.3,
        },
        {
          click: { role: 'checkbox', name: 'Fever' },
          say: 'Tick every sign you see. Here, Fever.',
          zoom: 1.3,
        },
        {
          click: { role: 'checkbox', name: 'Chills or rigors' },
          say: 'And Chills or rigors.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Vital signs at the time' }, 'T 38.9 °C, P 108, BP 110/70'],
          say: 'Write her vital signs at the time.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Volume transfused (ml)' }, '80'],
          say: 'Type how much blood she had.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Actions taken' }, 'Transfusion stopped, saline line kept open, doctor informed, bag and samples sent to the blood bank'],
          say: 'Write what you did.',
          zoom: 1.3,
        },
        {
          click: { role: 'radio', name: 'Moderate' },
          say: 'Choose the severity. Here, Moderate.',
          zoom: 1.4,
        },
        {
          click: { within: report, role: 'button', name: 'Report reaction' },
          say: 'Click Report reaction.',
        },
        {
          nav: 'Transfusion reactions',
          say: 'Open Transfusion reactions.',
          after: 'The reaction is listed as Reported, for Fatima Begum, Moderate.',
          wait: { role: 'row', name: /Fatima Begum.*Reported/ },
        },
        {
          show: { role: 'row', name: /Fatima Begum/ },
          say: 'Reporting alerts the blood bank, which investigates and classifies it. It holds the donation’s other units, and raises an incident in the Quality register. You do not close it.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'Request blood for an admitted patient with its component, units, urgency and indication. Send her sample at once. The blood bank groups and cross-matches.',
    'Open the request to see the units issued on it. Return an unused unit within 30 minutes, with the cold chain kept.',
    'At a reaction, stop the transfusion first, keep the line open, check identity, inform the doctor, then report it. The blood bank investigates.',
  ],
  check: [
    {
      q: 'A patient shivers during a transfusion. What do you do first?',
      a: 'Stop the transfusion, keep the line open with normal saline, check her identity against the unit label, and inform the doctor. Then report the reaction.',
    },
    {
      q: 'What happens in HC360 when you report a reaction?',
      a: 'The blood bank is alerted to investigate, the donation’s other units are held, and an incident is raised in the Quality register.',
    },
  ],
};
