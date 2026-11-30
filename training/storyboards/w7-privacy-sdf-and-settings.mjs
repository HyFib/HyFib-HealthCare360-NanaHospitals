// Wave 7: privacy administration, second part. The Significant data fiduciary screen (the Data Protection Officer,
// impact assessments, the yearly data audit) and the Privacy settings (the grievance officer, the reply period, the
// CERT-In contact). The first part is w7-privacy-retention-and-consent-managers. Recorded as the hospital
// administrator at 11:10 am. On the settings screen the first "Name", "E-mail address" and "Phone number" fields are
// the grievance officer's (the CERT-In ones come below them), and targets take the first match.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w7-privacy-sdf-and-settings',
  title: 'Privacy administration: the data protection officer and the privacy settings',
  role: 'HospitalAdmin',
  roleLabel: 'Hospital administrator',
  user: 'hospitaladmin',
  wave: 7,
  audience: 'For the hospital administrators of Nana Hospitals.',
  intro:
    'The DPDP Act gives some hospitals extra duties, and gives every patient the right to know whom to contact. This video shows the Significant data fiduciary screen and the Privacy settings.',
  objectives: [
    'Record the Data Protection Officer, and know which duties the Significant data fiduciary screen tracks.',
    'Set the grievance officer and the reply period that patients see.',
    'Say which privacy work needs a second person to approve it.',
  ],
  modules: ['privacy'],
  covers: ['/privacy/sdf', '/privacy/settings'],
  scenes: [
    {
      title: 'Significant data fiduciary',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Privacy' },
          say: 'Open Privacy from the menu.',
        },
        {
          nav: 'Significant data fiduciary',
          say: 'Choose Significant data fiduciary.',
          after: 'The page counts the impact assessments and shows when the next data audit is due.',
          wait: { text: /impact assessment\(s\)/, exact: false },
        },
        {
          show: { text: /impact assessment\(s\)/, exact: false },
          say: 'A Significant Data Fiduciary is a hospital the Central Government notifies. It has extra duties: a Data Protection Officer, impact assessments and a yearly data audit. HC360 tracks all three here.',
          zoom: 1.2,
        },
        {
          fill: [{ role: 'textbox', name: 'DPO\'s name' }, 'Mr. Ramesh Iyer'],
          say: 'The Data Protection Officer, or DPO, must be based in India. Type the DPO’s name.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: 'Designation' }, 'Data Protection Officer'],
          say: 'Type the designation.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: 'E-mail address' }, 'dpo@nanahospitals.example'],
          say: 'Type the e-mail address.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: 'Phone number' }, '9445098765'],
          say: 'Type the phone number.',
          zoom: 1.3,
        },
        {
          click: { role: 'checkbox', name: /The DPO is based in India/ },
          say: 'Tick that the DPO is based in India.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save. Tick the notification box only when the Central Government has notified the hospital.',
          after: 'HC360 saves the details. The Data Protection Officer is shown on the privacy notice.',
          // The toast is too brief to wait for: the saved form shows as the Save button going quiet again.
          wait: { css: 'button[disabled]:has-text("Save")' },
          result: { css: 'button[disabled]:has-text("Save")' },
        },
        {
          show: { role: 'heading', name: 'Data protection impact assessments' },
          say: 'Write an impact assessment for each way the hospital uses personal data, and review it within twelve months. Someone other than the sender approves it, under Approvals.',
        },
        {
          show: { role: 'form', name: 'Record a data audit' },
          say: 'Record the yearly data audit here, with the independent auditor and the findings. Significant observations are reported to the Board.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Privacy settings',
      steps: [
        {
          nav: 'Privacy settings',
          say: 'Next, open Privacy settings.',
          wait: { role: 'heading', name: 'Grievance officer' },
        },
        {
          fill: [{ role: 'textbox', name: 'Name' }, 'Mrs. Kavitha Subramanian'],
          say: 'Patients contact the grievance officer about their personal data. Type the officer’s name.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: 'E-mail address' }, 'grievance@nanahospitals.example'],
          say: 'Type the e-mail address.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'textbox', name: 'Phone number' }, '9445012399'],
          say: 'Type the phone number.',
          zoom: 1.3,
        },
        {
          show: { role: 'spinbutton', name: 'Answer requests within (days)' },
          say: 'The reply period is 30 days. The DPDP Rules 2025 allow at most 90. A change sets the reply-by date of new requests only.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The panel below now shows Mrs. Kavitha Subramanian, Grievance Officer, as the contact.',
          wait: { text: /Mrs. Kavitha Subramanian, Grievance Officer/, exact: false },
        },
        {
          show: { role: 'heading', name: 'What patients see' },
          say: 'This panel shows what patients read in the privacy notice, the patient portal and every reply.',
        },
        {
          show: { role: 'heading', name: 'CERT-In point of contact' },
          say: 'Below it, name the point of contact for CERT-In, who reports a cyber security incident within six hours. Until it is complete, System health shows a warning.',
        },
      ],
    },
  ],
  recap: [
    'The Significant data fiduciary screen tracks the Data Protection Officer, the impact assessments and the yearly data audit.',
    'The grievance officer and the reply period are what patients see. A new reply period applies to new requests only.',
    'An impact assessment is approved by someone other than the person who sent it.',
  ],
  check: [
    {
      q: 'You send an impact assessment for approval. Can you approve it yourself?',
      a: 'No. Someone other than the sender approves it, under Approvals.',
    },
    {
      q: 'You change the reply period from 30 to 20 days. Which requests does it affect?',
      a: 'Only requests received from now on. It sets their reply-by date.',
    },
  ],
};
