// Wave 6 (back office): privacy. A patient asks the hospital to erase some of their data: the request is logged,
// its requester checked, what the law keeps is read, the request is answered by its reply-by date. Then a data
// breach is recorded, with the clocks for the Board, the people affected and CERT-In. Recorded as the quality
// manager (Dr. Meera Krishnan) at 11:10 am. The medical records officer also works on requests.

const nav = { role: 'navigation', name: 'Main navigation' };
const logDialog = { role: 'dialog', name: 'Log a privacy request' };

export default {
  id: 'w6-privacy-requests',
  title: 'Privacy: a patient’s request about their data, and a data breach',
  role: 'QualityManager',
  roleLabel: 'Quality manager',
  user: 'quality',
  wave: 6,
  alsoFor: ['MrdOfficer'],
  audience: 'For the quality manager, who is the hospital’s grievance officer for privacy, and for the medical records officer.',
  intro:
    'A patient can ask the hospital to show, correct or erase their data, and the hospital must answer by a date. A data breach must be recorded and reported. HC360 keeps both, with their deadlines.',
  objectives: [
    'Log a patient’s privacy request and check who is asking.',
    'Follow a request to its answer before its reply-by date, and know what the law keeps.',
    'Record a data breach and see who must be told, and by when.',
  ],
  modules: ['privacy'],
  covers: ['/privacy/requests', '/privacy/requests/new', '/privacy/breaches'],
  scenes: [
    {
      title: 'Log a request',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Privacy' },
          say: 'Open Privacy from the menu.',
        },
        {
          nav: 'Log a privacy request',
          say: 'A patient asks you to erase some of their data. Open Log a privacy request.',
          wait: { role: 'dialog', name: 'Log a privacy request' },
        },
        {
          fill: [{ within: logDialog, role: 'combobox', name: 'Who is the request about?' }, 'Rajendran'],
          say: 'Search for the patient by UHID, mobile number or name.',
          zoom: 1.2,
        },
        {
          click: { role: 'option', name: /Rajendran Pillai/ },
          say: 'Choose Rajendran Pillai.',
          zoom: 1.2,
        },
        {
          show: { within: logDialog, role: 'radiogroup', name: 'What are they asking for?' },
          say: 'There are four kinds: access, correction, erasure and grievance.',
          zoom: 1.2,
        },
        {
          click: { within: logDialog, role: 'radio', name: /^Erasure/ },
          say: 'Choose Erasure.',
          zoom: 1.2,
        },
        {
          fill: [{ within: logDialog, role: 'textbox', name: 'What they ask' }, 'Wants his reminder messages stopped and his details removed.'],
          say: 'Write what the patient asks.',
          zoom: 1.2,
        },
        {
          click: { within: logDialog, role: 'button', name: 'Log request' },
          say: 'Click Log request.',
          after: 'HC360 gives the request a number, NHDPR2600001, and a reply-by date 30 days away.',
          wait: { text: /Reply by 19 Dec/, exact: false },
        },
      ],
    },
    {
      title: 'Find it and follow it to its answer',
      steps: [
        {
          nav: 'Privacy requests',
          say: 'Open Privacy requests.',
          wait: { role: 'row', name: /NHDPR2600001/ },
        },
        {
          show: { role: 'table', name: 'Privacy requests' },
          say: 'Each row shows the type, patient, reply-by date, identity check, owner and status. The tabs filter Open, Overdue and Mine.',
        },
        {
          click: { role: 'row', name: /NHDPR2600001/ },
          say: 'Open the request. The quality manager and the medical records officer both handle requests.',
          wait: { role: 'button', name: 'Confirm identity' },
        },
        {
          click: { role: 'button', name: 'Confirm identity' },
          say: 'Nothing is given out, changed or erased until you check who is asking. Click Confirm identity.',
          wait: { role: 'dialog', name: /Confirm the requester/ },
        },
        {
          click: { role: 'radio', name: /^Photo ID seen/ },
          say: 'Choose how you checked. Here, the patient showed a photo ID.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'dialog', name: /Confirm the requester/ }, role: 'button', name: 'Confirm identity' },
          say: 'Click Confirm identity.',
          after: 'The Identity panel now says who checked, and how.',
          wait: { text: 'Photo ID seen' },
        },
        {
          click: { role: 'button', name: 'Start' },
          say: 'Click Start. You become the owner of the request.',
          after: 'The request is in progress, and its owner is Dr. Meera Krishnan.',
          wait: { text: 'Dr. Meera Krishnan' },
        },
        {
          show: { role: 'table', name: 'Records that must be kept' },
          say: 'The law keeps medical records and bills, so they cannot be erased. This table says until when.',
        },
        {
          click: { role: 'checkbox', name: /Stop optional messages/ },
          say: 'Only Stop optional messages can go for this patient. Tick it.',
        },
        {
          click: { role: 'button', name: 'Erase selected' },
          say: 'Click Erase selected. Erasing cannot be undone, so HC360 asks you to confirm.',
          wait: { role: 'alertdialog', name: /Erase the selected data/ },
        },
        {
          click: { within: { role: 'alertdialog', name: /Erase the selected data/ }, role: 'button', name: 'Erase' },
          say: 'Click Erase.',
          after: 'HC360 says what was erased, and offers the button Answer the request.',
          wait: { role: 'button', name: 'Answer the request' },
        },
        {
          click: { role: 'button', name: 'Answer the request' },
          say: 'Now answer the patient. Click Answer the request.',
          wait: { role: 'dialog', name: /^Answer NHDPR/ },
        },
        {
          show: { role: 'radiogroup', name: 'Outcome' },
          say: 'The outcome is Partly completed, because the law makes the hospital keep the rest.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'dialog', name: /^Answer NHDPR/ }, role: 'button', name: 'Send answer' },
          say: 'Click Send answer. The reply goes to the patient by SMS or e-mail.',
          after: 'The request is answered, and its answer is on the page.',
          wait: { text: 'The answer' },
        },
      ],
    },
    {
      title: 'Record a data breach',
      steps: [
        {
          nav: 'Data breaches',
          say: 'Next: a data breach. Open Data breaches.',
          after: 'No breach is open now. The register shows each breach with its Board report deadline, CERT-In deadline, status and people.',
          wait: { role: 'table', name: 'Data breaches' },
        },
        {
          click: { role: 'button', name: 'Record a breach' },
          say: 'The quality manager records breaches, as soon as the hospital learns of them. Click Record a breach.',
          wait: { role: 'heading', name: 'Record a breach' },
        },
        {
          fill: [{ label: /^Title/ }, 'Lab reports e-mailed to the wrong patients'],
          say: 'Give the breach a short title.',
          zoom: 1.2,
        },
        {
          fill: [{ label: /^What happened/ }, 'Three lab reports were sent by e-mail to the wrong patients this morning. A staff member found it at 11:00 am.'],
          say: 'Describe what happened, as far as you know now. You can add to it later.',
          zoom: 1.2,
        },
        {
          show: { label: /When the hospital became aware/ },
          say: 'This time starts the 72-hour clock for the report to the Data Protection Board.',
          zoom: 1.2,
        },
        {
          click: { role: 'checkbox', name: /Seen, taken or shared by someone who should not have it/ },
          say: 'Say what happened to the data. Here, someone saw it who should not have.',
          zoom: 1.2,
        },
        {
          show: { label: /Cyber security incident to report to CERT-In/ },
          say: 'If it is a cyber security incident of a kind CERT-In lists, choose it here. CERT-In must then be told within 6 hours. This breach is not one.',
          zoom: 1.2,
        },
        {
          click: { role: 'checkbox', name: 'Names and identity details' },
          say: 'Tick the personal data affected. Here, names and identity details.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Record breach' },
          say: 'Click Record breach.',
          after: 'The breach has a number. The page counts down the 72 hours and says that the Board has not been told yet.',
          wait: { text: /The Board has not been told yet/, exact: false },
        },
        {
          click: { role: 'button', name: 'Board told' },
          say: 'The Board must be told without delay. When it is told, click Board told.',
          wait: { role: 'dialog', name: 'Record that the Board was told' },
        },
        {
          click: { within: { role: 'dialog', name: 'Record that the Board was told' }, role: 'button', name: 'Record' },
          say: 'Click Record.',
          after: 'The page now shows when the Board was told.',
          wait: { text: /The Board was told on/, exact: false },
        },
        {
          show: { role: 'heading', name: 'Notice to the people affected' },
          say: 'Each person affected must be told too, by SMS and e-mail. You list the people on this page.',
        },
        {
          show: { role: 'button', name: 'Report sent to the Board' },
          say: 'The detailed report goes to the Board within 72 hours. Close waits for it, and the Data Protection Officer must approve.',
        },
      ],
    },
  ],
  recap: [
    'Log a privacy request, and check who is asking before any data moves.',
    'Answer by the reply-by date. The law keeps medical records and bills.',
    'Record a breach at once: the Board, each person affected, and CERT-In within 6 hours when it applies.',
  ],
  check: [
    {
      q: 'What must you do before anything is erased for a patient?',
      a: 'Check who is asking, and confirm the identity on the request.',
    },
    {
      q: 'What starts the 72-hour clock of a breach?',
      a: 'The time the hospital became aware of it.',
    },
  ],
};
