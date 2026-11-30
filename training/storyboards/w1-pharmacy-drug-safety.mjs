// Wave 1 (pharmacy and stores go live first at Nana Hospitals): the pharmacist's part in medicine safety, after the
// pharmacist's own video (w1-pharmacist: dispensing an e-prescription, issuing to the ward, the registers). A recalled
// batch traced to the patients and stores that have it, a suspected adverse drug reaction reported, assessed and
// recorded as sent, the approval of a restricted antibiotic read, and a change to the drug safety tables approved as the
// second person. Recorded as the pharmacist at 11:10 am. The morning holds one hand-over of the recalled batch and
// nothing on the other three screens, so the video makes the rest: the pharmacist issues Fatima Begum's in-patient
// prescription to her ward (as the pharmacist's own video does) and dispenses Karthik Subramanian's azithromycin;
// Dr. Arjun Mehta e-prescribes meropenem for Fatima Begum and gives its justification, and asks for the warning for
// amlodipine with atorvastatin to be switched off.

const nav = { role: 'navigation', name: 'Main navigation' };
const reporting = { role: 'dialog', name: 'Report a suspected adverse drug reaction' };
const report = { role: 'dialog', name: /^ADR report/ };
const assessing = { role: 'dialog', name: /^Assess and send/ };
const antibiotic = { role: 'dialog', name: /^Meropenem 1 g Injection · Fatima Begum/ };
const confirming = { role: 'alertdialog', name: /^Approve: drug interaction loosened/ };

export default {
  id: 'w1-pharmacy-drug-safety',
  title: 'Pharmacy: recalls, adverse reactions and antibiotic approvals',
  role: 'Pharmacist',
  roleLabel: 'Pharmacist',
  user: 'pharmacist',
  wave: 1,
  audience: 'For pharmacists of the OP and IP pharmacy at Nana Hospitals.',
  intro:
    'This video shows your part in medicine safety: recalled batches, adverse drug reactions, restricted antibiotics and the drug safety tables.',
  objectives: [
    'Trace a recalled batch to the patients and stores that have it.',
    'Report a suspected adverse drug reaction, and record it as sent.',
    'Check an antibiotic approval, and decide a change to the drug safety tables.',
  ],
  modules: ['pharmacy', 'ams', 'emr'],
  covers: ['/pharmacy/recall-trace', '/pharmacy/adr', '/ams', '/emr/drug-safety'],
  setup: async ({ api }) => {
    const pharmacist = await api('pharmacist');
    const doctor = await api('doctor');
    const stores = await pharmacist.get('/api/v1/inventory/stores?type=Pharmacy');
    const store = (code) => stores.find((s) => s.code === code);

    // Fatima Begum's in-patient prescription (ceftriaxone and paracetamol) is issued to her ward, as the pharmacist's
    // own video does it: what the IP Pharmacy has of each line, from the batch that expires first.
    const forWard = (await pharmacist.get('/api/v1/pharmacy/queue?inpatient=true')).items.find((q) => q.patientName === 'Fatima Begum');
    const wardEntry = await pharmacist.get(`/api/v1/pharmacy/queue/${forWard.id}?storeId=${store('IPPH').id}`);
    await pharmacist.post('/api/v1/pharmacy/ip-issues', {
      storeId: store('IPPH').id,
      wardIndentId: null,
      queueEntryId: wardEntry.id,
      patientId: null,
      admissionId: null,
      visitId: null,
      lines: wardEntry.lines
        .map((line) => ({
          itemId: line.drugItemId,
          quantity: Math.min(line.remainingQuantity, line.available ?? 0),
          batchId: null,
          wardIndentLineId: null,
          queueLineId: line.id,
          substitutionReason: null,
          prescriberConsent: false,
        }))
        .filter((line) => line.quantity > 0),
      confirmControlledDrugs: true,
    });

    // Karthik Subramanian collected his azithromycin at the OP Pharmacy, and paid in cash.
    const waiting = (await pharmacist.get('/api/v1/pharmacy/queue?search=NH26000007')).items.find((q) => q.patientName === 'Karthik Subramanian');
    const entry = await pharmacist.get(`/api/v1/pharmacy/queue/${waiting.id}?storeId=${store('OPPH').id}`);
    await pharmacist.post(`/api/v1/pharmacy/queue/${waiting.id}/dispense`, {
      storeId: store('OPPH').id,
      lines: entry.lines.map((line) => ({
        queueLineId: line.id,
        itemId: line.drugItemId,
        quantity: line.requestedQuantity,
        batchId: null,
        substitutionReason: null,
        prescriberConsent: false,
      })),
      counsellingNotes: 'One tablet a day, one hour before food.',
      discountPercent: 0,
      payments: [{ mode: 'Cash', amount: Math.round(entry.lines.reduce((sum, line) => sum + line.requestedQuantity * line.mrp, 0)), reference: null }],
      confirmControlledDrugs: false,
    });
    // That sign-in is over: an account may have three sessions at once, and the filmed browser is one of them.
    await pharmacist.post('/api/v1/auth/logout');

    // Dr. Arjun Mehta e-prescribes meropenem for Fatima Begum (pneumonia, bed GWF-01). Meropenem is a restricted
    // antibiotic: signing the prescription opens the request for the stewardship team, and he gives its justification.
    const meropenem = (await doctor.get('/api/v1/emr/drugs?search=Meropenem')).find((d) => d.code === 'DRG-MEROP1G');
    const draft = await doctor.post('/api/v1/clinical/prescriptions', {
      patientId: wardEntry.patient.id,
      encounterId: null,
      visitId: null,
      admissionId: wardEntry.admissionId,
      isInpatient: true,
      practitionerId: null,
      notes: null,
      advice: null,
      refillsAllowed: 0,
      items: [
        {
          drugItemId: meropenem.id,
          drugName: meropenem.name,
          genericName: meropenem.genericName ?? null,
          strength: meropenem.strength ?? null,
          dosageForm: meropenem.dosageForm ?? null,
          route: 'IV',
          dose: '1 g',
          frequency: 'TDS',
          customFrequency: null,
          dosesPerDay: null,
          durationDays: 5,
          quantity: null,
          instructions: 'IV infusion over 30 minutes',
          isControlledDrug: meropenem.isControlled ?? false,
          controlledSchedule: meropenem.controlledSchedule ?? null,
        },
      ],
    });
    const check = await doctor.post(`/api/v1/clinical/prescriptions/${draft.id}/check`);
    if (check.isBlocked) throw new Error(`Setup: a safety alert blocks the meropenem prescription: ${JSON.stringify(check.alerts)}`);
    await doctor.post(`/api/v1/clinical/prescriptions/${draft.id}/sign`, {
      overrideReason: null,
      acknowledgeWarnings: true,
      confirmControlledDrugs: true,
      version: draft.version,
    });
    const asked = (await doctor.get('/api/v1/ams/approvals?queue=Pending&mine=true')).find((a) => a.uhid === 'NH26000010');
    if (!asked) throw new Error('Setup: signing the meropenem prescription opened no stewardship request.');
    await doctor.post(`/api/v1/ams/approvals/${asked.id}/justification`, {
      site: 'Respiratory',
      indication: 'Pneumonia, still fever and CRP 64 on ceftriaxone',
      empirical: true,
      cultureSent: false,
      version: asked.version,
    });

    // He also keeps the drug safety tables, and asks for the Minor interaction of amlodipine with atorvastatin to be
    // switched off. Switching an alert off waits for a second person: the request is the pharmacist's to decide.
    const pairs = await doctor.get('/api/v1/clinical/drug-interactions?search=atorvastatin');
    const pair = pairs.items.find((i) => i.drugA === 'amlodipine' && i.drugB === 'atorvastatin');
    await doctor.put(`/api/v1/clinical/drug-interactions/${pair.id}`, {
      drugA: pair.drugA,
      drugB: pair.drugB,
      severity: pair.severity,
      effect: pair.effect,
      management: pair.management,
      isActive: false,
      version: pair.version,
      reason: 'Most heart patients take both, and no dose change is needed. The warning appears on nearly every such prescription.',
    });
  },
  scenes: [
    {
      title: 'Trace a recalled batch',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Pharmacy' },
          say: 'Open Pharmacy from the menu.',
        },
        {
          nav: 'Recall trace',
          say: 'A recall notice names one batch of paracetamol tablets. Open the Recall trace screen.',
          after: 'It finds every patient who received a recalled batch.',
          wait: { role: 'heading', name: 'Recall trace' },
          expect: { text: 'Every patient a recalled batch reached: OP dispensing, counter sales and ward issues.' },
          result: { text: 'Every patient a recalled batch reached: OP dispensing, counter sales and ward issues.' },
        },
        {
          fill: [{ label: 'Item' }, 'Paracetamol 650'],
          // The medicine is chosen from the list here, as the narration says.
          after_do: async ({ page }) => {
            await page.getByRole('option', { name: /^Paracetamol 650 mg Tablet/ }).first().click();
          },
          say: 'In Item, type the medicine on the notice, and choose it.',
          wait: { text: 'DRG-PCM650 Paracetamol 650 mg Tablet' },
        },
        {
          // The batch that Meenakshi Sundaram's paracetamol was dispensed from this morning (the seeded stock's number).
          fill: [{ label: 'Batch number on the recall notice' }, 'C26074'],
          say: 'Type the batch number from the notice.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Trace' },
          say: 'Click the Trace button. HC360 records each run with your name.',
          after:
            'Two patients have this batch. Meenakshi Sundaram took 9 tablets at the OP pharmacy, and 9 went to Fatima Begum’s ward. Print call-back list prints the list.',
          wait: { role: 'heading', name: '2 patient(s): 18 still with patients' },
          expect: [
            { role: 'row', name: /OP dispense.*Meenakshi Sundaram.*9 — 9$/ },
            { role: 'row', name: /Ward issue.*Fatima Begum.*9 — 9$/ },
            { role: 'button', name: 'Print call-back list' },
          ],
          result: { role: 'table', name: 'Patients who had the batch' },
        },
        {
          show: { role: 'table', name: 'Stores holding the batch' },
          say: 'Contact each patient, and take the tablets back. Every store shows Not held: HC360 can still dispense this batch. Ask the store keeper to put it on hold.',
          expect: [
            { role: 'row', name: /^Central Store.*Not held: hold it in Stock$/ },
            { role: 'row', name: /^OP Pharmacy.*Not held: hold it in Stock$/ },
            { role: 'row', name: /^IP Pharmacy.*Not held: hold it in Stock$/ },
          ],
        },
      ],
    },
    {
      title: 'Report an adverse drug reaction',
      steps: [
        {
          nav: 'Adverse drug reactions',
          say: 'Karthik Subramanian is back at the counter. He vomited twice after his first azithromycin tablet. Open the Adverse drug reactions screen.',
          after: 'It lists every suspected reaction reported in the hospital.',
          wait: { role: 'table', name: 'Adverse drug reaction reports' },
          expect: [{ text: /^Every suspected reaction reported in the hospital\./ }, { text: 'No reports' }],
        },
        {
          click: { role: 'button', name: 'Report a reaction' },
          say: 'Report a reaction even when you are not sure of its cause. Click Report a reaction.',
          wait: reporting,
        },
        {
          fill: [{ label: 'Patient' }, 'Karthik'],
          // The patient is chosen from the list here, as the narration says.
          after_do: async ({ page }) => {
            await page.getByRole('option', { name: /^Karthik Subramanian/ }).first().click();
          },
          say: 'Find the patient, and choose him.',
          after: 'Given lately lists what the pharmacy gave him.',
          wait: { within: reporting, role: 'button', name: /^Azithromycin 500 mg Tablet \(/ },
        },
        {
          click: { within: reporting, role: 'button', name: /^Azithromycin 500 mg Tablet \(/ },
          say: 'Click the medicine in that list.',
          after: 'HC360 fills in the drug and its batch. A report needs at least one suspected drug.',
          zoom: 1.3,
          wait: { css: 'input[value="Azithromycin 500 mg Tablet"]' },
          expect: [{ within: reporting, css: 'input[maxlength="40"][value]:not([value=""])' }, { within: reporting, css: 'input[type=checkbox]:checked' }],
          result: { within: reporting, label: 'Drug' },
        },
        {
          fill: [{ within: reporting, label: 'The reaction' }, 'Vomited twice, with stomach cramps, one hour after the first tablet.'],
          say: 'Describe the reaction in plain words.',
          after: 'Under Serious because, tick a reason only for a serious reaction.',
          zoom: 1.3,
          wait: { text: 'None ticked: not serious.' },
          result: { role: 'group', name: 'Serious because' },
        },
        {
          click: { within: reporting, role: 'button', name: 'Report' },
          say: 'Now click the Report button.',
          after: 'The report is a Draft. It names the patient by initials only.',
          wait: { role: 'row', name: /Vomited twice.*Draft$/ },
          expect: { role: 'row', name: /K\. S\..*NH26000007/ },
        },
        {
          click: { role: 'cell', name: /^Vomited twice/ },
          say: 'HC360 has also raised an incident for the quality team. Open the report.',
          after: 'You can print the form, correct the draft, or assess it.',
          wait: report,
          expect: [
            { within: report, role: 'button', name: 'Print the PvPI form' },
            { within: report, role: 'button', name: 'Correct' },
            { within: report, role: 'button', name: 'Assess and send' },
          ],
        },
        {
          click: { within: report, role: 'button', name: 'Assess and send' },
          say: 'Now assess how likely it is that the drug caused the reaction. Click Assess and send.',
          after: 'His illness could also explain the vomiting, so Possible is right.',
          zoom: 1.3,
          wait: assessing,
          expect: { css: 'select:has(option[value="Possible"]:checked)' },
          result: { within: assessing, label: /^Causality/ },
        },
        {
          click: { within: assessing, role: 'button', name: 'Record as sent' },
          // The report opens again behind this window, now as sent: it is closed here, as the narration says.
          after_do: async ({ page }) => {
            await page.getByRole('dialog', { name: /^ADR report/ }).getByText(/^Sent on 19 Nov 2026 · Possible/).waitFor();
            await page.getByRole('dialog', { name: /^ADR report/ }).getByRole('button', { name: 'Close' }).click();
          },
          say: 'HC360 does not send the report: send it to the ADR monitoring centre yourself. Then click Record as sent, and close the report.',
          after: 'The report is now Sent, and cannot change. Send a serious reaction within 15 days.',
          wait: { role: 'row', name: /Vomited twice.*Sent · Possible$/ },
          expect: { text: /a serious one within 15 days\.$/ },
        },
      ],
    },
    {
      title: 'Check an antibiotic approval',
      steps: [
        {
          nav: 'Antimicrobial stewardship',
          say: 'A restricted antibiotic needs the stewardship team’s approval. Open Antimicrobial stewardship from the menu.',
          after: 'Dr. Arjun Mehta has prescribed meropenem for Fatima Begum. The request is Waiting for approval.',
          wait: { role: 'row', name: /^Waiting for approval Meropenem 1 g Injection.*Fatima Begum.*Dr\. Arjun Mehta/ },
          expect: { role: 'heading', name: 'Antibiotic approvals' },
        },
        {
          click: { role: 'cell', name: /^Fatima Begum/ },
          say: 'Click the request to open it.',
          after: 'You see the prescription and the doctor’s reason, but no Approve button. A pharmacist only reads this list: the stewardship team decides.',
          zoom: 1.3,
          wait: antibiotic,
          expect: [
            { within: antibiotic, text: /prescription NHRX\d+ by Dr\. Arjun Mehta/ },
            { within: antibiotic, text: /^Respiratory: Pneumonia, still fever and CRP 64 on ceftriaxone · empirical · culture not sent$/ },
            { css: '[role="dialog"]:not(:has(button:has-text("Approve")))' },
          ],
        },
        {
          click: { within: antibiotic, role: 'button', name: 'Close' },
          say: 'While a request waits, you may issue the first doses, for 24 hours. After that, or if it is not approved, HC360 refuses the issue. Close the request.',
          after: 'Review due lists the courses to review. Last 30 days lists every request.',
          wait: { role: 'tab', name: 'Last 30 days' },
          expect: { role: 'tab', name: 'Review due' },
          result: { role: 'tablist' },
        },
      ],
    },
    {
      title: 'The drug safety tables',
      steps: [
        {
          nav: "Doctor's desk",
          say: 'Open Doctor’s desk: it opens the Drug safety tables.',
          after: 'HC360 checks every prescription against them. A Major interaction blocks signing, unless the doctor gives a reason.',
          wait: { role: 'table', name: 'Drug interactions' },
          expect: [{ role: 'heading', name: 'Drug safety tables' }, { role: 'cell', name: 'Major (blocks)' }],
          result: { text: /^Checked on every prescription before signing\./ },
        },
        {
          fill: [{ label: 'Drug' }, 'atorvastatin'],
          say: 'To find a drug, type its generic name.',
          after: 'Under amlodipine and atorvastatin, it says Change waiting for approval.',
          wait: { role: 'row', name: /^amlodipine \+ atorvastatin Minor.*Change waiting for approval$/ },
          expect: { text: 'Showing 1–2 of 2' },
        },
        {
          click: { role: 'tab', name: 'Maximum daily doses' },
          say: 'Open the Maximum daily doses tab.',
          after: 'A dose above the limit also blocks signing.',
          wait: { role: 'table', name: 'Maximum daily doses' },
          expect: { text: /doses above the limit block signing/ },
          result: { text: /^Limits are summed per ingredient/ },
        },
        {
          nav: 'Approvals',
          say: 'You cannot change these tables. But when a doctor switches an alert off, a second person must approve, for the pharmacy and therapeutics committee. A pharmacist can be that person. Open the Approvals screen.',
          after: 'Dr. Arjun Mehta asks to switch off this warning.',
          wait: { role: 'row', name: /^amlodipine \+ atorvastatin: Minor, a warning → switched off.*Dr\. Arjun Mehta/ },
        },
        {
          click: { role: 'cell', name: /^amlodipine \+ atorvastatin: Minor, a warning → switched off/ },
          say: 'Open the request before you decide.',
          after: 'Read what it changes: the warning stops for every prescriber in the hospital. Then read the reason.',
          wait: { text: 'What it changes' },
          expect: [{ text: 'Prescribing amlodipine with atorvastatin no longer warns, for every prescriber in the hospital.' }, { text: 'Reason' }],
          result: { text: 'Prescribing amlodipine with atorvastatin no longer warns, for every prescriber in the hospital.' },
        },
        {
          click: { role: 'button', name: 'Approve' },
          say: 'To refuse, click Reject and give a reason. Decide as your pharmacy and therapeutics committee has agreed. In this example it agrees, so click Approve.',
          wait: confirming,
        },
        {
          click: { within: confirming, role: 'button', name: 'Approve' },
          say: 'HC360 asks you to confirm: click Approve again.',
          after: 'The request is Approved, and the interaction is switched off. HC360 keeps both names.',
          wait: { text: 'Decided by' },
          expect: [
            { text: 'Approved' },
            { text: /^amlodipine \+ atorvastatin: switched off \(not checked\)/ },
            { text: /^Dr\. Arjun Mehta · / },
            { text: /^Lalitha Venkatesh · / },
          ],
          result: { text: /^amlodipine \+ atorvastatin: switched off \(not checked\)/ },
        },
      ],
    },
  ],
  recap: [
    'After a recall, trace the batch, contact each patient, and have the batch put on hold.',
    'Report every suspected reaction, even when you are not sure of its cause.',
    'Before you approve a change to the drug safety tables, read what it changes.',
  ],
  check: [
    {
      q: 'The recall trace shows Not held beside a store. What do you do?',
      a: 'Ask the store keeper to put the batch on hold: HC360 can still dispense it.',
    },
    {
      q: 'A restricted antibiotic is Waiting for approval. May you issue it?',
      a: 'Yes: the first doses, for 24 hours. After that, HC360 refuses the issue until it is approved.',
    },
  ],
};
