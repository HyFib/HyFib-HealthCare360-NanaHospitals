// Wave 6 (back office): the CRM executive's other two screens. The referring doctors register, where the "Referred by"
// text of each visit is counted for a registered doctor, and the Patient 360 view of one patient. Recorded as the CRM
// executive (Sathish Kumar) at 11:10 am. The register is empty in the morning, so setup records three visits at the
// front office with a "Referred by" text: two for one doctor under two spellings, one for a name nobody registered.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-crm-referrals-and-patient-360',
  title: 'CRM: referring doctors and the patient 360 view',
  role: 'CrmExecutive',
  roleLabel: 'CRM executive',
  user: 'crm',
  wave: 6,
  audience: 'For the CRM executive of Nana Hospitals, who keeps the referring doctors register and reads a patient’s 360 view.',
  intro:
    'Doctors outside the hospital send us patients. HC360 counts those referrals for each doctor you register. The Patient 360 view then shows one patient’s whole relationship with the hospital.',
  objectives: [
    'Register a referring doctor and match the names the front desk types.',
    'Read a doctor’s referral counts.',
    'Open a patient’s 360 view and read what it shows.',
  ],
  modules: ['crm'],
  covers: ['/crm/referrals', '/crm/patients'],
  setup: async ({ api }) => {
    const frontOffice = await api('frontoffice');
    const departments = await frontOffice.get('/api/v1/masters/lookups/departments');
    // The three patients already have an open visit today in General Medicine, so the new visits go to another department.
    const other = departments.find((d) => d.code !== 'GM');
    const visitFor = async (name, referredBy) => {
      const found = await frontOffice.get(`/api/v1/visits?search=${encodeURIComponent(name)}&pageSize=5`);
      const patientId = found.items.find((v) => v.patientName === name).patientId;
      await frontOffice.post('/api/v1/visits', {
        patientId,
        type: 'OutPatient',
        departmentId: other.id,
        practitionerId: null,
        appointmentId: null,
        payerType: 'Self',
        payerId: null,
        referralSource: 'Doctor',
        referredBy,
        chiefComplaint: 'Review',
        isMlc: false,
        mlcNumber: null,
        notes: null,
        priority: 'Normal',
        issueToken: false,
        notifyPatient: false,
      });
    };
    await visitFor('Meenakshi Sundaram', 'Dr. R. Kumar, Anna Nagar');
    await visitFor('Farah Sheikh', 'Dr RK');
    await visitFor('Rajendran Pillai', 'Dr. S. Meena, Cumbum');
  },
  scenes: [
    {
      title: 'The referring doctors register',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Patient relations' },
          say: 'Open Patient relations from the menu.',
        },
        {
          nav: 'Referring doctors',
          say: 'Open Referring doctors.',
          after: 'The register is empty. Nobody is registered yet.',
          wait: { role: 'heading', name: 'Referring doctors' },
        },
        {
          click: { role: 'tab', name: 'Names not matched' },
          say: 'At each visit, the front desk types who referred the patient. Open Names not matched.',
          after: 'These are the Referred by names that match no registered doctor, with the number of visits for each.',
          wait: { role: 'row', name: /Dr\. S\. Meena, Cumbum/ },
        },
        {
          click: { role: 'tab', name: 'Doctors' },
          say: 'Go back to Doctors.',
          wait: { role: 'button', name: 'Add doctor' },
        },
        {
          click: { role: 'button', name: 'Add doctor' },
          say: 'Dr. R. Kumar has sent us patients. Click Add doctor.',
          wait: { role: 'textbox', name: /^Name/ },
        },
        {
          fill: [{ label: /^Name/ }, 'Dr. R. Kumar'],
          say: 'Type the doctor’s name.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Clinic or hospital' }, 'Kumar Clinic'],
          say: 'Type the clinic.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'City / area' }, 'Anna Nagar'],
          say: 'Type the area.',
          zoom: 1.3,
        },
        {
          fill: [{ label: /^Other spellings/ }, 'Dr RK'],
          say: 'The front desk also types Dr RK. Write that spelling.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Add', exact: true },
          say: 'Click Add. A one-word spelling must match the whole text.',
          wait: { role: 'button', name: 'Remove Dr RK' },
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The doctor is in the register. The Referrals column counts the visits that match the name or a spelling.',
          wait: { role: 'row', name: /Dr\. R\. Kumar.*2/ },
        },
      ],
    },
    {
      title: 'Read a doctor’s referrals',
      steps: [
        {
          click: { role: 'row', name: /Dr\. R\. Kumar/ },
          say: 'Open the doctor.',
          after: 'The page counts the referrals month by month, by department and by kind of visit.',
          wait: { role: 'heading', name: /^Dr\. R\. Kumar/ },
        },
        {
          show: { text: 'Referrals in the period' },
          say: 'These are counts only. The page never lists the patients who were referred.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Referring doctors' },
          say: 'Go back to the register.',
          wait: { role: 'tab', name: 'Names not matched' },
        },
        {
          click: { role: 'tab', name: 'Names not matched' },
          say: 'Open Names not matched again.',
          after: 'Dr. R. Kumar’s two spellings are gone from the list. Only Dr. S. Meena, Cumbum is left.',
          wait: { role: 'row', name: /Dr\. S\. Meena, Cumbum/ },
        },
        {
          click: { role: 'button', name: /Actions for Dr\. S\. Meena/ },
          say: 'Open the actions for this name.',
          after: 'You can add the name as a new doctor, or link it as another spelling of a doctor you have.',
          wait: { role: 'menuitem', name: /Add as a new doctor/ },
        },
        { press: 'Escape', say: 'Close the menu.' },
      ],
    },
    {
      title: 'The Patient 360 view',
      steps: [
        {
          nav: 'Patient 360',
          say: 'Open Patient 360.',
          after: 'The screen says that opening a patient’s 360 view is recorded in the audit log, and that restricted records open only with emergency access.',
          wait: { role: 'heading', name: 'Patient 360' },
        },
        {
          fill: [{ label: 'Find the patient' }, 'Meenakshi'],
          say: 'Type at least 3 characters of the UHID, mobile number or name.',
          wait: { role: 'option', name: /Meenakshi Sundaram/ },
        },
        {
          click: { role: 'option', name: /Meenakshi Sundaram/ },
          say: 'Choose Meenakshi Sundaram.',
          after: 'The patient’s page opens.',
          wait: { role: 'heading', name: /^Meenakshi Sundaram/ },
        },
        {
          show: { role: 'heading', name: 'Visits' },
          say: 'Visits shows the first and last visit, the kinds of visit and the departments seen most. Last referred by shows Dr. R. Kumar, Anna Nagar.',
          zoom: 1.3,
        },
        {
          show: { role: 'heading', name: 'Spend' },
          say: 'Spend shows what was billed and paid. Feedback and Recent complaints show what the patient told us.',
          zoom: 1.3,
        },
        {
          show: { role: 'heading', name: 'Communication' },
          say: 'Communication shows that this patient has not agreed to marketing messages. A campaign reaches only patients who agreed. For a patient who agreed, a button here records a request to stop.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'Register each referring doctor with the other spellings the front desk types, so every referral counts.',
    'Names not matched lists the Referred by names that match no doctor. The doctor page shows counts, never patients.',
    'Patient 360 shows visits, spend, feedback, complaints, follow-up calls and consent. Each opening is audited.',
  ],
  check: [
    {
      q: 'Why add other spellings to a referring doctor?',
      a: 'Referrals are counted by matching the Referred by text of each visit to the name or a spelling.',
    },
    {
      q: 'What happens each time you open a Patient 360 view?',
      a: 'HC360 records it in the audit log.',
    },
  ],
};
