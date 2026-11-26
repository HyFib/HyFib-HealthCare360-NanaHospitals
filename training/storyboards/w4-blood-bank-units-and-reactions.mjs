// Wave 4: the blood bank officer's units register and transfusion reactions. Made in setup by other staff, as the blood
// bank's morning would have: a second officer (account bloodbank2, made as the w5 video makes it) registered two donors,
// collected a bag from each and entered the results; the officer verified them. The first bag was separated into red
// cells, plasma and platelets; the second into red cells. Dr. Arjun Mehta asked for red cells for Fatima Begum, the
// officer grouped, cross-matched and issued a unit, and Deepa Raman (the ward nurse) reported a reaction to it. Recorded
// as the blood bank officer at 11:10 am. Donors, patient details and results are invented for training.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w4-blood-bank-units-and-reactions',
  title: 'Blood bank: each unit’s life, and transfusion reactions',
  role: 'BloodBankOfficer',
  roleLabel: 'Blood bank officer',
  user: 'bloodbank',
  wave: 4,
  audience: 'For the officers of the Nana Hospitals blood bank.',
  intro:
    'Every bag of blood has a number and a history. HC360 follows each unit from collection to issue or discard, and holds a donation’s other units back when a ward reports a reaction.',
  objectives: [
    'Find a blood unit by its number, read its status and expiry, and discard it with a reason.',
    'Explain why a unit is on hold after a reaction, and when its hold may be released.',
    'Investigate a reported transfusion reaction, and classify and close it.',
  ],
  modules: ['blood-bank'],
  covers: ['/blood-bank/units', '/blood-bank/reactions'],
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
    const donation = async (firstName, lastName, dateOfBirth, phone, components) => {
      const donor = await second.post('/api/v1/blood-bank/donors', { firstName, lastName, gender: 'Male', dateOfBirth, bloodGroup: 'OPositive', phone, email: null, address, occupation: null, consentToNotify: true, notes: null });
      const screening = await second.post(`/api/v1/blood-bank/donors/${donor.id}/screenings`, { haemoglobinGdl: 14.2, weightKg: 70, systolic: 120, diastolic: 80, pulse: 72, temperatureC: 36.8, answers: questions.filter((q) => !q.onlyFor || q.onlyFor === 'Male').map((q) => ({ key: q.key, yes: false })) });
      const made = await second.post(`/api/v1/blood-bank/donors/${donor.id}/donations`, { screeningId: screening.id, bagNumber: null, bagType: 'Triple', volumeMl: 450, type: 'Voluntary', replacementForPatientId: null, collectedAt: null, donorReaction: null, notes: null });
      await second.post(`/api/v1/blood-bank/donations/${made.id}/components`, { components });
      const detail = await second.get(`/api/v1/blood-bank/donations/${made.id}`);
      await second.put(`/api/v1/blood-bank/donations/${made.id}/lab-results`, { bloodGroup: 'OPositive', hiv: 'NonReactive', hbsAg: 'NonReactive', hcv: 'NonReactive', syphilis: 'NonReactive', malaria: 'NonReactive', version: detail.version });
      const entered = await second.get(`/api/v1/blood-bank/donations/${made.id}`);
      await first.post(`/api/v1/blood-bank/donations/${made.id}/lab-results/verify`, { version: entered.version });
    };
    await donation('Murugan', 'Selvam', '1990-03-12', '9876501234', [
      { type: 'PRBC', volumeMl: null, storageLocation: 'Blood bank refrigerator 1' },
      { type: 'FFP', volumeMl: null, storageLocation: 'Blood bank freezer 1' },
      { type: 'PlateletConcentrate', volumeMl: null, storageLocation: 'Platelet agitator 1' },
    ]);
    await donation('Karthik', 'Raja', '1988-07-02', '9876505678', [
      { type: 'PRBC', volumeMl: null, storageLocation: 'Blood bank refrigerator 1' },
    ]);
    // Dr. Arjun Mehta asks for red cells for Fatima Begum; the officer groups, cross-matches and issues one unit.
    const doctor = await api('doctor');
    const fo = await api('frontoffice');
    const found = await fo.get('/api/v1/patients?search=Fatima%20Begum&pageSize=5');
    const patient = (found.items ?? found).find((p) => p.fullName.includes('Fatima'));
    const admissions = await doctor.get('/api/v1/inpatient/admissions?pageSize=10');
    const admission = (admissions.items ?? admissions).find((a) => a.patientId === patient.id);
    const request = await doctor.post('/api/v1/blood-bank/requests', { patientId: patient.id, admissionId: admission.id, visitId: null, componentType: 'PRBC', units: 1, urgency: 'Urgent', indication: 'Anaemia with pneumonia', requiredBy: null, haemoglobinGdl: 7.4, plateletCount: null });
    await first.post(`/api/v1/blood-bank/requests/${request.id}/grouping`, { bloodGroup: 'OPositive', sampleDrawnAt: '2026-11-19T09:15:00+05:30', sampleDrawnBy: 'Deepa Raman, ward nurse', newSample: false });
    await second.post(`/api/v1/blood-bank/requests/${request.id}/grouping`, { bloodGroup: 'OPositive', sampleDrawnAt: '2026-11-19T10:20:00+05:30', sampleDrawnBy: 'Deepa Raman, ward nurse', newSample: true });
    const units = await first.get(`/api/v1/blood-bank/requests/${request.id}/compatible-units`);
    const unit = (units.items ?? units)[0];
    await first.post(`/api/v1/blood-bank/requests/${request.id}/crossmatches`, { componentId: unit.id, method: 'ImmediateSpin', result: 'Compatible', remarks: null });
    const issue = await first.post(`/api/v1/blood-bank/requests/${request.id}/issues`, { componentId: unit.id, issuedToName: 'Deepa Raman, ward nurse' });
    // The ward reports a reaction soon after the unit reaches it.
    const nurse = await api('nurse');
    await nurse.post(`/api/v1/blood-bank/issues/${issue.id}/reactions`, { onsetAt: new Date(Date.parse(issue.issuedAt) + 60_000).toISOString(), symptoms: ['Fever', 'ChillsRigors'], vitals: 'T 38.9 °C, P 108, BP 110/70', transfusionStopped: true, volumeTransfusedMl: 80, actionsTaken: 'Transfusion stopped, saline line kept open, doctor informed, bag and samples sent to the blood bank', severity: 'Moderate' });
  },
  scenes: [
    { title: 'Find a unit and read its status', steps: [
      { click: { within: nav, role: 'button', name: 'Blood bank' }, say: 'Open Blood bank from the menu.' },
      { nav: 'Blood units', say: 'Open Blood units.', after: 'Four units are listed, the one that expires first at the top.', wait: { role: 'row', name: /NHBB26000002-R/ }, result: { role: 'table', name: 'Blood units' } },
      { show: { role: 'table', name: 'Blood units' }, say: 'Every row is one unit: its number, component, group, expiry, status and screening.', zoom: 1.2 },
      { show: { role: 'combobox', name: 'Status' }, say: 'The status filter lists the life of a unit: Quarantine, Available, Reserved, Issued, Discarded and Expired.', zoom: 1.4 },
      { show: { role: 'row', name: /NHBB26000001-R.*Issued/ }, say: 'The red cells of the first donation are Issued. They went to a patient and cannot be given again.', zoom: 1.3 },
      { fill: [{ label: 'Unit number' }, 'NHBB26000001-F'], say: 'To find a bag, scan or type its number from the label. Here, the plasma of the same donation.', after: 'Only that unit is listed.', wait: { text: 'Showing 1–1 of 1' }, result: { role: 'row', name: /NHBB26000001-F/ } },
      { show: { role: 'row', name: /NHBB26000001-F/ }, say: 'This plasma unit is Available, but it is on hold. The screen gives the reason: a reaction was reported to another unit of the same donation.', zoom: 1.3 },
      { click: { role: 'button', name: 'Release the hold on NHBB26000001-F' }, say: 'The hold has a button to release it. Click it.', wait: { text: 'Clinical reason', exact: false } },
      { show: { role: 'heading', name: /Release the hold on unit/ }, say: 'Release a hold only when the investigation shows the donation is not implicated. You write the clinical reason.', zoom: 1.2 },
      { press: 'Escape', say: 'Close this window without releasing.' },
    ] },
    { title: 'Discard a unit with the reason', steps: [
      { fill: [{ label: 'Unit number' }, 'NHBB26000002-R'], say: 'Now another bag. The technician finds a leak in the red cells of the second donation. Type its number.', wait: { text: 'Showing 1–1 of 1' }, result: { role: 'row', name: /NHBB26000002-R/ } },
      { click: { role: 'button', name: 'Discard NHBB26000002-R' }, say: 'On its row, click the Discard button.', wait: { role: 'heading', name: /Discard unit/ } },
      { click: { role: 'button', name: 'Bag leak or damage' }, say: 'A discarded unit can never be issued, and the reason stays on its record. Choose the reason: Bag leak or damage.', zoom: 1.2 },
      { click: { role: 'button', name: 'Discard', exact: true }, say: 'Click Discard.', after: 'The unit is now Discarded.', wait: { role: 'row', name: /NHBB26000002-R.*Discarded/ }, result: { role: 'row', name: /NHBB26000002-R.*Discarded/ } },
    ] },
    { title: 'Investigate a transfusion reaction', steps: [
      { nav: 'Transfusion reactions', say: 'Open Transfusion reactions.', after: 'One reaction is Reported: Fatima Begum, Moderate, with Fever and Chills or rigors.', wait: { role: 'row', name: /Fatima Begum.*Reported/ }, result: { role: 'row', name: /Fatima Begum/ } },
      { show: { role: 'row', name: /Fatima Begum/ }, say: 'The ward reported this from the issued red cells. Reporting stops the transfusion, holds the donation’s other units, and alerts the blood bank.', zoom: 1.3 },
      { click: { role: 'button', name: 'Start investigation' }, say: 'Click Start investigation.', after: 'The reaction is now Under investigation.', wait: { role: 'row', name: /Fatima Begum.*Under investigation/ }, result: { role: 'row', name: /Fatima Begum/ } },
      { click: { role: 'button', name: 'Classify' }, say: 'Classify the reaction while you investigate. Click Classify.', wait: { text: 'Classify the reaction', exact: false } },
      { select: [{ label: 'Classification (HvPI)' }, 'Febrile non-haemolytic reaction'], native: true, say: 'Choose the classification from the Haemovigilance Programme of India. Here, Febrile non-haemolytic reaction.', zoom: 1.3 },
      { select: [{ label: 'Imputability' }, 'Probable'], native: true, say: 'Choose the imputability: how sure you are that the transfusion caused it. Here, Probable.', zoom: 1.3 },
      { click: { role: 'button', name: 'Record classification' }, say: 'Click Record classification. A first assessment is recorded at once.', after: 'The Classification column now names the reaction.', wait: { role: 'row', name: /Fatima Begum.*Febrile non-haemolytic reaction · Probable/ }, result: { role: 'row', name: /Fatima Begum/ } },
      { click: { role: 'button', name: 'Classify' }, say: 'Open Classify again.', wait: { text: 'Classify the reaction', exact: false } },
      { select: [{ label: 'Imputability' }, 'Unlikely'], native: true, say: 'Choose a weaker imputability, Unlikely.', after: 'The screen warns: this waits for the blood bank medical officer.', wait: { text: 'Waits for the blood bank medical officer' }, result: { text: 'Waits for the blood bank medical officer' }, zoom: 1.2 },
      { show: { text: 'Waits for the blood bank medical officer' }, say: 'Lowering can take a reaction out of haemovigilance reporting. So the medical officer approves it, never the officer who asked.', zoom: 1.2 },
      { press: 'Escape', say: 'Close this window.', wait: { text: 'Discard your changes?' } },
      { click: { role: 'button', name: 'Discard changes' }, say: 'Click Discard changes. Nothing is lowered.', after: 'The reaction is still Under investigation, with its classification as it was.', wait: { role: 'row', name: /Fatima Begum.*Under investigation/ } },
    ] },
    { title: 'Close the investigation', steps: [
      { click: { role: 'button', name: 'Close', exact: true }, say: 'When the findings are complete, click Close.', wait: { text: 'Close the investigation', exact: false } },
      { fill: [{ label: 'Investigation findings' }, 'Clerical check correct. Repeat grouping and DAT negative. Culture sterile. Fever and chills only.'], say: 'Record the findings: the clerical check, repeat grouping, tests and your conclusion.', zoom: 1.2 },
      { click: { role: 'button', name: 'Close investigation' }, say: 'Click Close investigation. Closing needs the classification and the imputability.', after: 'The reaction is Closed.', wait: { role: 'row', name: /Fatima Begum.*Closed/ }, result: { role: 'row', name: /Fatima Begum/ } },
    ] },
    { title: 'What became of the held units', steps: [
      { nav: 'Blood units', say: 'Open Blood units again.', after: 'The plasma and the platelets of that donation are now Discarded.', wait: { role: 'row', name: /NHBB26000001-F.*Discarded/ }, result: { role: 'table', name: 'Blood units' } },
      { show: { role: 'table', name: 'Blood units' }, say: 'You closed the reaction as Probable, so the donation is implicated, and its other units are discarded. Closing it as not related would have released them.', zoom: 1.2 },
    ] },
  ],
  recap: [
    'Find a unit by its number. Its status tells where it is: Quarantine, Available, Reserved, Issued, Discarded or Expired.',
    'A discard needs a reason, and a discarded unit can never be issued. A hold after a reaction is released only when the donation is not implicated.',
    'Investigate each reported reaction, classify it and assess the imputability. Lowering either waits for the blood bank medical officer.',
  ],
  check: [
    {
      q: 'A ward reports a reaction to one unit. What happens to the other units of the same donation?',
      a: 'They are put on hold. They cannot be cross-matched or issued until the hold is released, and closing the reaction as implicating the donation discards them.',
    },
    {
      q: 'You want to lower a reaction’s imputability from Probable to Unlikely. Who must approve it?',
      a: 'The blood bank medical officer, never the officer who asked. The classification in force stands until then.',
    },
  ],
};
