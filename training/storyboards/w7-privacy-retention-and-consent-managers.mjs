// Wave 7: privacy administration, first part. How long each kind of data is kept (Retention), and the consent
// managers the hospital accepts consent from. The second part (w7-privacy-sdf-and-settings) teaches the Significant
// data fiduciary screen and the Privacy settings. Recorded as the hospital administrator at 11:10 am.
// The audit trail row is read, not changed: only super administrators set it, and the audit trail section of the
// screen is not shown to the hospital administrator.

const nav = { role: 'navigation', name: 'Main navigation' };
const drawer = { role: 'dialog', name: 'How long to keep: messages being sent' };
const register = { role: 'form', name: 'Register a consent manager' };

export default {
  id: 'w7-privacy-retention-and-consent-managers',
  title: 'Privacy administration: retention and consent managers',
  role: 'HospitalAdmin',
  roleLabel: 'Hospital administrator',
  user: 'hospitaladmin',
  wave: 7,
  audience: 'For the hospital administrators of Nana Hospitals.',
  intro:
    'India’s data protection law, the DPDP Act, asks the hospital to keep each kind of data only as long as it needs to. This video shows how long HC360 keeps each kind, and how the hospital accepts consent from a registered consent manager.',
  objectives: [
    'Read the retention schedule and explain why medical records are kept longer than messages.',
    'Lengthen a retention period, and preview a clean-up before it runs.',
    'Register a consent manager and keep its signing secret safe.',
  ],
  modules: ['privacy'],
  covers: ['/privacy/retention', '/privacy/consent-managers'],
  scenes: [
    {
      title: 'The retention schedule',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Privacy' },
          say: 'The privacy controls are under Privacy. Open it.',
        },
        {
          nav: 'Retention',
          say: 'Choose Retention.',
          after: 'The schedule lists each kind of data, how long it is kept, and what happens after.',
          wait: { role: 'table', name: 'Retention schedule' },
        },
        {
          show: { role: 'row', name: /^Messages being sent/ },
          say: 'Messages being sent are kept 30 days, then deleted automatically. They are needed only to deliver the message.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /^Message log/ },
          say: 'The logs are kept 366 days. The DPDP Rules 2025 ask for logs of processing to be kept for at least one year.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /^Out-patient medical records/ },
          say: 'Medical records are kept longer: 3 years for out-patient charts and 5 years for in-patient charts. Medical records staff review them. HC360 never deletes them by itself.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /^Medico-legal records/ },
          say: 'Medico-legal charts are kept permanently. The Change button is off, because this cannot be changed.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /^Audit trail/ },
          say: 'The audit trail can be changed only by super administrators, with two people agreeing. Database backups follow the server’s backup settings. Ask IT to change them.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Change a period, and the clean-up',
      steps: [
        {
          click: { role: 'button', name: 'Change the period for messages being sent' },
          say: 'A period can be made longer, never shorter than the law or hospital policy allows. Click Change for Messages being sent.',
          wait: { role: 'dialog', name: 'How long to keep: messages being sent' },
        },
        {
          show: { within: drawer, role: 'group' },
          say: 'A shorter period means the next clean-up deletes more. Deleted records cannot be brought back.',
          zoom: 1.2,
        },
        {
          fill: [{ within: drawer, role: 'spinbutton', name: 'Kept for (days)' }, '45'],
          say: 'The allowed range is 7 to 365 days. Type 45.',
          zoom: 1.2,
        },
        {
          click: { within: drawer, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The schedule now says 45 days for Messages being sent.',
          wait: { role: 'cell', name: /^45 days/ },
        },
        {
          click: { role: 'button', name: 'Preview clean-up' },
          say: 'Before a clean-up runs, you can see what it would remove. Click Preview clean-up.',
          wait: { role: 'dialog', name: 'What a clean-up would remove now' },
        },
        {
          show: { role: 'dialog', name: 'What a clean-up would remove now' },
          say: 'Today nothing is past its period. Pending messages, medical records, bills and the audit trail are never removed here.',
          zoom: 1.2,
        },
        {
          press: 'Escape',
          say: 'Close the preview. Running the clean-up is a separate button, and HC360 asks you again before it starts.',
        },
        {
          show: { role: 'heading', name: 'Waiting for review' },
          say: 'Waiting for review lists charts past their period. Medical records staff decide about them, and the screen is empty today.',
        },
        {
          show: { role: 'table', name: 'Recent clean-ups' },
          say: 'Recent clean-ups lists each run, nightly or started here, with how many records it removed.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Consent managers',
      steps: [
        {
          nav: 'Consent managers',
          say: 'Next, open Consent managers.',
          after: 'No consent manager is registered yet.',
          wait: { text: 'No consent managers yet' },
        },
        {
          show: { role: 'heading', name: 'Registered' },
          say: 'A consent manager is a platform registered with the Data Protection Board. Patients give and withdraw consent through it. Here you register the ones the hospital accepts.',
        },
        {
          fill: [{ within: register, role: 'textbox', name: 'Name' }, 'Demo Consent Manager'],
          say: 'Type the consent manager’s name.',
          zoom: 1.3,
        },
        {
          fill: [{ within: register, role: 'textbox', name: 'Registration number with the Board' }, 'DPB-CM-0042'],
          say: 'Type its registration number with the Board.',
          zoom: 1.3,
        },
        {
          fill: [{ within: register, role: 'textbox', name: 'Code' }, 'cm-demo'],
          say: 'Type a short code. It becomes part of the address the consent manager calls.',
          zoom: 1.3,
        },
        {
          fill: [{ within: register, role: 'textbox', name: 'Address for withdrawals' }, 'https://consent.example.org/hc360'],
          say: 'Type the address where withdrawals made at the hospital are sent.',
          zoom: 1.3,
        },
        {
          click: { within: register, role: 'button', name: 'Register and make the secret' },
          say: 'Click Register and make the secret.',
          after: 'A warning shows the signing secret for cm-demo, shown once.',
          wait: { text: /Signing secret for cm-demo, shown once/ },
        },
        {
          show: { text: /Signing secret for cm-demo, shown once/ },
          say: 'HC360 shows the signing secret only once. Give it to the consent manager over a channel you both trust. Do not write it in a message.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /Demo Consent Manager/ },
          say: 'The consent manager is listed as Accepted, with the number of its consents in force.',
          zoom: 1.2,
        },
        {
          show: { role: 'button', name: 'Stop accepting' },
          say: 'Stop accepting ends new consents from it. Its consents stay as they are, and patients can still withdraw them.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'Logs are kept 366 days. Medical records are kept longer, and medical records staff review them. HC360 never deletes them by itself.',
    'A retention period can be made longer, never shorter than the law allows. Preview a clean-up before it runs.',
    'A consent manager is registered once. Its signing secret is shown once, so give it over a trusted channel.',
  ],
  check: [
    {
      q: 'Who decides what happens to medical charts that are past their retention period?',
      a: 'The medical records team reviews them. HC360 never deletes medical records by itself.',
    },
    {
      q: 'Why must you pass on the signing secret of a new consent manager at once?',
      a: 'HC360 shows the secret only once. The consent manager needs it to sign every event it sends.',
    },
  ],
};
