// Wave 5 (in-patient care goes live): admitting a patient and following her through the ward. The census, the admission
// of Lakshmi Narayanan (seen in the clinic this morning), finding the admission in the Admissions list, asking for a
// transfer to another ward, recording her high-risk procedure consent on her record, and the Transfer requests screen.
// Recorded as the staff nurse Deepa Raman at 11:10 am. The front office holds the same permissions (admit, transfer,
// record consents), so the narration says whose job each step is. Nothing is made in setup.

const nav = { role: 'navigation', name: 'Main navigation' };
const admitted = { role: 'dialog', name: 'Patient admitted' };
const transferDialog = { role: 'dialog', name: /^Transfer Lakshmi Narayanan/ };
const consentDialog = { role: 'dialog', name: 'Record consent' };

export default {
  id: 'w5-admissions',
  title: 'In-patient: admit a patient, the census and transfers',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  desk: true,
  wave: 5,
  alsoFor: ['FrontOffice'],
  audience: 'For the nurses and the front office executives who admit patients to the wards of Nana Hospitals.',
  intro:
    'Admitting a patient gives her a bed, a consultant and an admission number. This video follows one patient, Lakshmi Narayanan, from the census to her bed, and then to a transfer request. The nurse and the front office do the same steps.',
  objectives: [
    'Read the census, and admit a patient to a vacant bed.',
    'Find an admission in the Admissions list, and ask for a transfer to another ward.',
    'Record a patient’s consent on her record.',
  ],
  modules: ['inpatient', 'patients'],
  covers: ['/inpatient', '/inpatient/admit', '/inpatient/admissions', '/inpatient/transfers'],
  scenes: [
    {
      title: 'The census',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'In-patients' },
          say: 'Open In-patients from the menu.',
        },
        {
          nav: 'Census',
          say: 'Then choose Census.',
          after: 'The census counts the whole hospital for the last 7 days.',
          wait: { role: 'heading', name: 'In-patient census' },
        },
        {
          show: { role: 'table', name: 'Census by ward' },
          say: 'Occupied now counts the beds in use. By ward shows each ward’s beds, admissions, discharges, and transfers in and out.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Admit a patient',
      steps: [
        {
          click: { role: 'button', name: 'Admit patient' },
          say: 'Click Admit patient. The front office and the ward nurses both admit patients here.',
          wait: { role: 'heading', name: 'Admit patient' },
        },
        {
          fill: [{ label: 'Patient' }, 'Lakshmi'],
          say: 'Find the patient by UHID, mobile number or name. Type Lakshmi.',
          wait: { role: 'option', name: /Lakshmi Narayanan/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Lakshmi Narayanan/ },
          say: 'Choose Lakshmi Narayanan. Check the UHID, because two patients can share a name.',
          after: 'The summary shows her name and UHID. From visit links this stay to her visit.',
          wait: { label: 'From visit' },
          result: { role: 'complementary', name: 'Admission summary' },
        },
        {
          select: [{ label: 'Consultant in charge' }, 'Dr. Arjun Mehta'],
          native: true,
          say: 'Choose the consultant in charge. HC360 will not admit without one.',
          zoom: 1.3,
        },
        {
          click: { role: 'radio', name: /^Bed GWF-02/ },
          say: 'Choose a vacant bed. Ward rules are checked for you, so beds she may not use are marked.',
          after: 'The summary shows bed GWF-02 in the General Ward, Female.',
          wait: { text: /GWF-02 · General Ward/ },
          result: { role: 'complementary', name: 'Admission summary' },
        },
        {
          show: { label: 'Payment by' },
          say: 'Payment by says who pays: Self here. For insurance, a corporate payer or a government scheme, the screen asks for the policy number.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Deposit note' }, '₹20,000 advance, receipt 1234'],
          say: 'Note the advance in Deposit note. The money is collected at the IP billing counter.',
          zoom: 1.3,
        },
        {
          click: { role: 'checkbox', name: 'Print the slip and wristband after admitting' },
          say: 'This box prints the slip and the wristband in the browser’s print window. We clear it for now.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'complementary', name: 'Admission summary' }, role: 'button', name: 'Admit patient' },
          say: 'Click Admit patient.',
          after: 'HC360 gives her an admission number and shows her bed.',
          wait: { within: admitted, role: 'button', name: 'Open admission' },
          result: admitted,
        },
      ],
    },
    {
      title: 'Find an admission',
      steps: [
        {
          press: 'Escape',
          say: 'Close this window.',
        },
        {
          nav: 'Admissions',
          say: 'Open Admissions. It lists the patients in hospital now, newest first.',
          wait: { role: 'row', name: /Lakshmi Narayanan/ },
        },
        {
          show: { role: 'table', name: 'Admissions' },
          say: 'Each row has the IP number, the patient, the ward and bed, the consultant, the payment and the status.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Search admissions' }, 'Lakshmi'],
          say: 'To find one admission, type the UHID, IP number, name or mobile number.',
          wait: { text: /Showing 1–1 of 1/ },
          zoom: 1.3,
        },
        {
          click: { role: 'row', name: /Lakshmi Narayanan/ },
          say: 'Click her row to open the admission. It shows her details, her bed history and the charges so far.',
          wait: { role: 'button', name: 'Transfer' },
        },
      ],
    },
    {
      title: 'Transfer to another ward',
      steps: [
        {
          click: { role: 'button', name: 'Transfer' },
          say: 'The family asks for a semi-private room. Click Transfer. A bed in the same ward moves her at once.',
          wait: transferDialog,
        },
        {
          click: { within: transferDialog, role: 'radio', name: /^Bed SPW-02/ },
          say: 'Choose bed SPW-02 in the Semi-Private Ward. That is another ward.',
          after: 'The window says the Semi-Private Ward is asked to accept, and the bed is held.',
          wait: { within: transferDialog, text: /is held until it decides/ },
          result: { within: transferDialog, text: /is held until it decides/ },
        },
        {
          click: { within: transferDialog, role: 'button', name: 'Patient asked for a room change' },
          say: 'Choose the reason. HC360 will not transfer without one.',
          wait: { within: transferDialog, label: 'Reason for transfer' },
        },
        {
          fill: [
            { within: transferDialog, label: 'Clinical summary for the receiving ward' },
            'Fever for five days, stable, no drains or lines. Family asked for a semi-private room.',
          ],
          say: 'Write a clinical summary for the receiving ward. It is required.',
          zoom: 1.3,
        },
        {
          click: { within: transferDialog, role: 'button', name: /^Ask Semi-Private Ward to accept/ },
          say: 'Click the button that asks the Semi-Private Ward to accept.',
          wait: { role: 'button', name: 'Transfer' },
        },
      ],
    },
    {
      title: 'Record a consent',
      steps: [
        {
          click: { role: 'button', name: 'More actions' },
          say: 'The surgeon plans a procedure for Lakshmi. Her consent is recorded on her patient record. Open More actions.',
        },
        {
          click: { role: 'menuitem', name: 'Patient profile' },
          say: 'Choose Patient profile.',
          wait: { role: 'tab', name: 'Consents' },
        },
        {
          click: { role: 'tab', name: 'Consents' },
          say: 'Open the Consents tab.',
          wait: { role: 'button', name: 'Record consent' },
        },
        {
          click: { role: 'button', name: 'Record consent' },
          say: 'Click Record consent. The nurse and the front office both hold this permission. The theatre counts a consent only if it was given after the surgery was booked.',
          wait: consentDialog,
        },
        {
          select: [{ within: consentDialog, label: 'Consent' }, 'High-risk procedure'],
          native: true,
          say: 'Choose High-risk procedure. The patient or a relative has signed the form.',
          zoom: 1.3,
        },
        {
          fill: [{ within: consentDialog, label: 'Notes' }, 'Laparoscopic cholecystectomy, explained in Tamil'],
          say: 'Name the procedure in the notes.',
          zoom: 1.3,
        },
        {
          click: { within: consentDialog, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The consent is listed as Given, with your name and the time.',
          wait: { role: 'row', name: /High-risk procedure.*Given/ },
        },
      ],
    },
    {
      title: 'Follow the transfer request',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'In-patients' },
          say: 'Finally, open In-patients again.',
        },
        {
          nav: 'Transfer requests',
          say: 'Choose Transfer requests. She stays in her first bed until the receiving ward accepts. Its nurse in charge, or a doctor, accepts. Never the person who asked.',
          after: 'The request for Lakshmi Narayanan waits, with its reason and her summary.',
          wait: { text: /Reason: Patient asked for a room change/ },
        },
      ],
    },
  ],
  recap: [
    'Check the name and UHID, choose the consultant and a vacant bed, then admit. The advance is collected at the IP billing counter.',
    'Find an admission with Search in the Admissions list. A bed in another ward needs the receiving ward to accept.',
    'Record each consent on the patient’s record, after the surgery is booked.',
  ],
  check: [
    {
      q: 'What does HC360 need before it admits a patient?',
      a: 'The patient, a consultant in charge and a vacant bed. Ward rules are checked when you choose the bed.',
    },
    {
      q: 'Who accepts a transfer to another ward?',
      a: 'The receiving ward’s nurse in charge, or a doctor. Never the person who asked for the transfer.',
    },
  ],
};
