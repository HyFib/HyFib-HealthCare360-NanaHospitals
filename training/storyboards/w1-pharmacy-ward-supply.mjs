// Wave 1 (pharmacy and stores go live first at Nana Hospitals): the pharmacy's supply to the wards, after the
// pharmacist's own video (w1-pharmacist: dispensing an e-prescription, issuing an in-patient prescription from the
// queue, the drug registers). A ward indent issued with a controlled medicine on it, the list of issues to in-patients
// and a return from the ward, and the narcotics accounts with the count at a change of shift. Recorded as the pharmacist
// at 11:10 am. The morning holds no ward indent and no issue of a narcotic, so the video makes them: Dr. Arjun Mehta
// e-prescribes tramadol for Fatima Begum (pneumonia, bed GWF-01), and the ward nurse, Deepa Raman, raises an indent for
// it, for normal saline and for IV infusion sets.

const nav = { role: 'navigation', name: 'Main navigation' };
const issued = { role: 'dialog', name: 'Issued to the ward' };
const takeBack = { role: 'dialog', name: /^Take back from the ward/ };
const counting = { role: 'dialog', name: /^Count the narcotics/ };
const returns = { css: 'table[aria-label="Ward returns"]' };

export default {
  id: 'w1-pharmacy-ward-supply',
  title: 'Pharmacy: ward indents, in-patient issues and the narcotics accounts',
  role: 'Pharmacist',
  roleLabel: 'Pharmacist',
  user: 'pharmacist',
  wave: 1,
  audience: 'For pharmacists of the OP and IP pharmacy at Nana Hospitals.',
  intro:
    'You already issue in-patient e-prescriptions from the dispensing queue. Now learn ward indents, returns from the ward, and the narcotics accounts.',
  objectives: [
    'Issue a ward indent, with its controlled medicines.',
    'Take back unused medicines from the ward.',
    'Read the narcotics accounts, and count the narcotics at a change of shift.',
  ],
  modules: ['pharmacy'],
  covers: ['/pharmacy/ward-indents', '/pharmacy/ip-issues', '/pharmacy/ndps'],
  setup: async ({ api }) => {
    const doctor = await api('doctor');
    const nurse = await api('nurse');
    const admitted = await nurse.get('/api/v1/inpatient/admissions?search=NH26000010&activeOnly=true&pageSize=5');
    const stay = admitted.items.find((a) => a.uhid === 'NH26000010');

    // On the ward round, Dr. Arjun Mehta e-prescribed tramadol for Fatima Begum's chest pain: one capsule twice a day
    // for two days. Tramadol is on Schedule H1 and is a controlled (NDPS) medicine.
    const tramadol = (await doctor.get('/api/v1/emr/drugs?search=Tramadol')).find((d) => d.code === 'DRG-TRAM50');
    const draft = await doctor.post('/api/v1/clinical/prescriptions', {
      patientId: stay.patientId,
      encounterId: null,
      visitId: null,
      admissionId: stay.id,
      isInpatient: true,
      practitionerId: null,
      notes: null,
      advice: null,
      refillsAllowed: 0,
      items: [
        {
          drugItemId: tramadol.id,
          drugName: tramadol.name,
          genericName: tramadol.genericName ?? null,
          strength: tramadol.strength ?? null,
          dosageForm: tramadol.dosageForm ?? null,
          route: 'Oral',
          dose: '1 capsule',
          frequency: 'BD',
          customFrequency: null,
          dosesPerDay: null,
          durationDays: 2,
          quantity: null,
          instructions: 'For chest pain, after food',
          isControlledDrug: tramadol.isControlled ?? false,
          controlledSchedule: tramadol.controlledSchedule ?? null,
        },
      ],
    });
    const check = await doctor.post(`/api/v1/clinical/prescriptions/${draft.id}/check`);
    if (check.isBlocked) throw new Error('Setup: a safety alert blocks the tramadol prescription.');
    await doctor.post(`/api/v1/clinical/prescriptions/${draft.id}/sign`, {
      overrideReason: null,
      acknowledgeWarnings: true,
      confirmControlledDrugs: true,
      version: draft.version,
    });

    // The ward nurse raises the indent, as the ward's indent form does: a medicine that the patient's chart has from an
    // e-prescription is indented for that prescription, so the register names the prescription and its doctor.
    const orders = await nurse.get(`/api/v1/nursing/admissions/${stay.id}/medication-orders?activeOnly=true`);
    const order = orders.find((o) => o.source === 'Prescription' && o.status === 'Active' && o.drugItemId === tramadol.id);
    if (!order) throw new Error('Setup: the tramadol prescription is not on the ward’s chart.');
    const saline = await nurse.get('/api/v1/inventory/items/by-code/DRG-NS500');
    const infusionSet = await nurse.get('/api/v1/inventory/items/by-code/CON-IVSET');
    await nurse.post('/api/v1/pharmacy/ward-indents', {
      patientId: stay.patientId,
      admissionId: stay.id,
      visitId: null,
      wardName: stay.wardName,
      bedLabel: stay.bedLabel,
      urgency: 'Routine',
      prescriptionId: order.prescriptionId,
      remarks: null,
      lines: [
        { itemId: tramadol.id, quantity: 4, remarks: null },
        { itemId: saline.id, quantity: 2, remarks: 'To dilute the IV antibiotic' },
        { itemId: infusionSet.id, quantity: 2, remarks: null },
      ],
    });
  },
  scenes: [
    {
      title: 'A ward indent',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Pharmacy' },
          say: 'Open Pharmacy from the menu.',
        },
        {
          nav: 'Ward indents',
          say: 'Open Ward indents.',
          after:
            'A ward indent is the ward’s request for one admitted patient. Nurse Deepa Raman raised this one for Fatima Begum. STAT indents come first, then the oldest.',
          wait: { role: 'row', name: /Fatima Begum.*General Ward — Female.*Deepa Raman/ },
        },
        {
          click: { role: 'cell', name: /^Fatima Begum/ },
          say: 'Click the indent to open it.',
          after: 'Check the patient’s name and UHID. Below are the ward, the bed GWF-01, and who raised the indent.',
          wait: { role: 'table', name: 'Indent lines' },
          expect: [{ text: /^Ward General Ward — Female \/ GWF-01$/ }, { text: /by Deepa Raman/ }],
          result: { role: 'region', name: /^Patient Fatima Begum/ },
        },
        {
          show: { role: 'table', name: 'Indent lines' },
          say: 'The ward asks for IV infusion sets, normal saline and tramadol. Each line shows the quantity to issue, the stock, and the batch that expires first. If stock is short, type less in Issue now: the indent stays open, as Partially issued.',
        },
        {
          check: { role: 'checkbox', name: /I have checked the controlled medicines/ },
          say: 'Tramadol is marked H1 and NDPS: a controlled medicine. Count the capsules, then tick the box. The Issue button stays locked until you do.',
          zoom: 1.4,
        },
        {
          click: { role: 'button', name: /^Issue ₹204\.00 to the ward/ },
          say: 'Click Issue to the ward, or press F9.',
          after:
            '₹204.00 is charged to Fatima Begum’s IP account. Print the ward slip to send with the medicines: the ward nurse signs it as received.',
          wait: issued,
          expect: [{ within: issued, text: '₹204.00' }, { within: issued, text: 'charged to the IP account' }],
        },
        {
          click: { within: issued, role: 'button', name: 'Back to indents' },
          say: 'Click Back to indents.',
          after: 'The indent is fully issued, so it has left this list. To see it again, choose Issued in Status.',
          wait: { text: 'No ward indents waiting' },
        },
      ],
    },
    {
      title: 'An issue, and a return from the ward',
      steps: [
        {
          nav: 'IP issues and returns',
          say: 'Open IP issues and returns.',
          after:
            'Every issue to a ward is listed here, the newest first. This one is against a ward indent. Find an issue by its number, or by the patient.',
          wait: { role: 'row', name: /Fatima Begum/ },
          expect: [{ role: 'row', name: /Ward indent/ }],
        },
        {
          click: { role: 'cell', name: /^Fatima Begum/ },
          say: 'Open the issue.',
          wait: { role: 'table', name: 'Issued medicines' },
        },
        {
          click: { role: 'button', name: 'Take back from the ward' },
          say: 'The ward sends back one bottle of normal saline, sealed and unused. Click Take back from the ward.',
          after:
            'Sealed packs that have not expired go back on the shelf at once. Opened, damaged or expired packs are written off, and another pharmacist approves first.',
          wait: takeBack,
          result: { within: takeBack, text: /^Sealed, in-date packs/ },
        },
        {
          fill: [{ within: takeBack, label: /^Quantity of Sodium Chloride/ }, '1'],
          say: 'Type 1 against the normal saline. You cannot take back more than was issued.',
          after: 'The credit is ₹35.00: the price that was charged.',
          wait: { within: takeBack, text: /₹35\.00 will be credited to the in-patient account/ },
          zoom: 1.3,
        },
        {
          fill: [{ within: takeBack, label: 'Reason' }, 'One bottle not used, seal intact'],
          say: 'Leave Restock ticked, because the bottle is sealed. Type the reason.',
        },
        {
          click: { within: takeBack, role: 'button', name: 'Record return' },
          say: 'Click Record return.',
          after: 'The return is recorded: 1 returned, and ₹35.00 credited to Fatima Begum’s IP account.',
          // Once this window closes, the application leaves the issue's panel hidden from screen readers (aria-hidden)
          // with the keyboard focus on the page: the panel is found by what it shows, and closed with its own button.
          wait: { text: /^NHWR\d+$/ },
          expect: [{ text: '1 returned' }, { within: returns, text: '₹35.00' }],
          result: returns,
        },
        {
          click: { css: '[role="dialog"] button[aria-label="Close"]' },
          say: 'Close the issue.',
          after_do: async ({ page }) => {
            await page.locator('table[aria-label="Issued medicines"]').waitFor({ state: 'hidden', timeout: 15000 });
          },
        },
      ],
    },
    {
      title: 'The narcotics accounts',
      steps: [
        {
          nav: 'Narcotic accounts (NDPS)',
          say: 'Open Narcotic accounts (NDPS).',
          after: 'HC360 keeps the NDPS accounts of every narcotic and psychotropic medicine, on these four tabs.',
          wait: { role: 'heading', name: 'Narcotic accounts (NDPS)' },
          expect: [
            { role: 'tab', name: 'Daily account (3H)' },
            { role: 'tab', name: 'Annual return (3J)' },
            { role: 'tab', name: 'Patient record (3E)' },
            { role: 'tab', name: 'Shift counts' },
          ],
          result: { role: 'tablist' },
        },
        {
          select: [{ label: 'Store' }, 'IP Pharmacy'],
          native: true,
          say: 'In Daily account, choose the store: IP Pharmacy.',
          after:
            'This is Form 3H. HC360 writes it from the drug register, so nothing is entered twice. Your issue of 4 tramadol capsules is here, with the patient’s UHID. The closing stock is 16.',
          wait: { role: 'row', name: /^Tramadol 50 mg Capsule.* NH26000010 · 4 0 20 4 0 16$/ },
        },
        {
          click: { role: 'tab', name: 'Patient record (3E)' },
          say: 'Open Patient record. This is Form 3E.',
          wait: { label: 'Patient' },
        },
        {
          fill: [{ label: 'Patient' }, 'NH26000010'],
          after_do: async ({ page }) => {
            await page.getByRole('option', { name: /Fatima Begum/ }).first().click();
          },
          say: 'Find the patient by UHID, and choose her.',
          after:
            'The record lists every narcotic issued to Fatima Begum, with the batch, the prescriber and the prescription. It is kept for two years.',
          wait: { role: 'row', name: /Tramadol 50 mg Capsule/ },
          expect: [{ role: 'row', name: /Dr\. Arjun Mehta/ }, { text: /^Kept for two years/ }],
        },
        {
          click: { role: 'tab', name: 'Annual return (3J)' },
          say: 'Open Annual return.',
          after: 'The return adds up one year, for all stores together. It opens on last year.',
          wait: { label: 'Year' },
          expect: [{ role: 'columnheader', name: 'Estimate 2026' }],
          result: { text: /^January to December, all stores together/ },
        },
        {
          click: { label: 'Year' },
          press: 'ArrowUp',
          say: 'Click Year, and press the up arrow for 2026.',
          after: 'Tramadol: 4 consumed so far. The estimate for next year is the consumption plus a 10% margin.',
          wait: { role: 'row', name: 'Tramadol 50 mg Capsule 0 240 4 0 236 5' },
          expect: [{ role: 'columnheader', name: 'Estimate 2027' }],
        },
        {
          click: { role: 'tab', name: 'Shift counts' },
          say: 'Open Shift counts. At each change of shift, two people count the narcotics.',
          wait: { role: 'button', name: 'Count now' },
        },
        {
          click: { role: 'button', name: 'Count now' },
          say: 'Click Count now.',
          after: 'The count is blind. HC360 lists the medicines, but not the balance in the register.',
          wait: counting,
          expect: [{ within: counting, label: 'Tramadol 50 mg Capsule' }],
          result: { within: counting, text: /^Count what is in the cupboard/ },
        },
        {
          select: [{ within: counting, label: 'Store' }, 'IP Pharmacy'],
          native: true,
          say: 'Choose the store that you are counting: IP Pharmacy.',
          wait: { within: counting, label: 'Tramadol 50 mg Capsule' },
        },
        {
          fill: [{ within: counting, label: 'Alprazolam 0.25 mg Tablet' }, '20'],
          after_do: async ({ page }) => {
            const sheet = page.getByRole('dialog', { name: /^Count the narcotics/ });
            await sheet.getByRole('spinbutton', { name: 'Morphine 10 mg/ml Injection' }).fill('2');
            await sheet.getByRole('spinbutton', { name: 'Tramadol 50 mg Capsule' }).fill('16');
          },
          say: 'Count what is in the cupboard, and type the number for every medicine.',
          zoom: 1.3,
        },
        {
          click: { within: counting, role: 'button', name: 'Record count' },
          say: 'Click Record count.',
          after: 'HC360 now compares the count with the register. The count waits for a witness.',
          wait: { role: 'row', name: /Waiting for a witness/ },
          expect: [{ role: 'row', name: /IP Pharmacy/ }, { role: 'row', name: /Tramadol 50 mg Capsule: 16/ }],
        },
        {
          show: { role: 'button', name: 'Witness' },
          say: 'A second person, a pharmacist or a nurse, counts again and clicks Witness from their own sign-in. You cannot witness your own count. If the count differs, the witness explains the difference, and HC360 tells the pharmacist in charge.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'Before you issue a ward indent, check the patient and count the controlled medicines.',
    'Only a sealed pack that has not expired goes back on the shelf. Another pharmacist approves a write-off.',
    'The narcotics accounts come from the drug register. Two people count the narcotics at each change of shift.',
  ],
  check: [
    {
      q: 'The ward sends back a bottle of normal saline that was opened and not used. Do you leave Restock ticked?',
      a: 'No. An opened pack does not go back on the shelf. It is written off, and another pharmacist approves first.',
    },
    {
      q: 'You counted the narcotics at the end of your shift. Can you click Witness on your own count?',
      a: 'No. A second person counts again and clicks Witness, from their own sign-in.',
    },
  ],
};
