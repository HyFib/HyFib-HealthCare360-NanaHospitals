// Wave 6 (back office): the registers the law asks the hospital to keep and report, as the medical records officer
// (Gowri Shankar) keeps them: the death register, notifiable diseases (IDSP and Ni-kshay), and the termination of
// pregnancy (MTP) cases and register. The morning has no death and no termination, so setup makes the least data:
// two fictional patients, one death certified by the doctor and one tuberculosis case added by hand on screen.

const nav = { role: 'navigation', name: 'Main navigation' };

const patientBody = (title, firstName, lastName, gender, dateOfBirth, phone) => ({
  title,
  firstName,
  middleName: null,
  lastName,
  gender,
  dateOfBirth,
  ageYears: null,
  ageMonths: null,
  phone,
  alternatePhone: null,
  email: null,
  address: { line1: null, city: 'Theni', state: 'Tamil Nadu', pinCode: '625531', country: 'India' },
  bloodGroup: null,
  maritalStatus: null,
  guardianName: null,
  guardianRelation: null,
  emergencyContactName: null,
  emergencyContactPhone: null,
  emergencyContactRelation: null,
  occupation: null,
  religion: null,
  nationality: 'Indian',
  preferredLanguage: null,
  category: null,
  abhaNumber: null,
  abhaAddress: null,
  aadhaarNumber: null,
  photoFileId: null,
  isVip: false,
  notes: null,
  confirmedNotDuplicate: true,
  privacyNoticeGiven: true,
});

export default {
  id: 'w6-mrd-statutory-registers',
  title: 'Medical records: deaths, notifiable diseases and the MTP register',
  role: 'MrdOfficer',
  roleLabel: 'Medical records officer',
  user: 'mrd',
  wave: 6,
  audience: 'For the medical records officer of Nana Hospitals.',
  intro:
    'The law asks the hospital to keep some registers and to report from them. This video shows three: deaths, notifiable diseases, and terminations of pregnancy, whose register has the strictest privacy rules.',
  objectives: [
    'Read the death register, and know when a death can be reported to the Registrar.',
    'Report a notifiable disease: record the week’s IDSP form and a tuberculosis case on Ni-kshay.',
    'Open the MTP screens, and keep to the privacy rules that go with them.',
  ],
  modules: ['mrd', 'mtp'],
  covers: ['/mrd/deaths', '/mrd/idsp', '/mtp', '/mtp/register'],
  setup: async ({ api }) => {
    // Fictional patients, registered at the front office. The doctor certifies the death of the first; the second is
    // the patient of the tuberculosis case that the officer adds by hand on screen.
    const frontoffice = await api('frontoffice');
    const woman = await frontoffice.post(
      '/api/v1/patients',
      patientBody('Mrs.', 'Ponnuthai', 'Murugesan', 'Female', '1951-06-08', '9840011122'),
    );
    await frontoffice.post(
      '/api/v1/patients',
      patientBody('Mr.', 'Selvam', 'Rajendran', 'Male', '1983-02-14', '9840033344'),
    );
    const doctor = await api('doctor');
    await doctor.post('/api/v1/mrd/deaths', {
      patientId: woman.id,
      admissionId: null,
      diedAt: '2026-11-19T09:30:00+05:30',
      ageYears: 75,
      causes: [
        { condition: 'Septic shock', interval: '2 days' },
        { condition: 'Urinary tract infection', interval: '6 days' },
      ],
      otherConditions: 'Type 2 diabetes',
      manner: 'Natural',
      medicoLegal: false,
      pregnancy: 'NotApplicable',
      certifierRegistrationNumber: 'TNMC-12345',
      version: null,
    });
  },
  scenes: [
    {
      title: 'The death register',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Medical records' },
          say: 'Open Medical records from the menu.',
        },
        {
          nav: 'Deaths',
          say: 'Open Deaths.',
          after: 'The register lists the month’s deaths. This month there is one, and it is not medico-legal.',
          wait: { role: 'row', name: /Ponnuthai Murugesan/ },
        },
        {
          show: { role: 'table', name: 'Death register' },
          say: 'A death appears here once a doctor certifies its cause. Report each death to the Registrar within 21 days: the Report by column shows the last day.',
        },
        {
          click: { role: 'cell', name: /Ponnuthai Murugesan/ },
          say: 'Open the death’s record.',
          wait: { role: 'heading', name: /^Death certificate/ },
        },
        {
          show: { role: 'table', name: 'Cause of death, Part I' },
          say: 'This is the certificate of the cause of death. Part I lists the immediate cause first and the underlying cause last.',
        },
        {
          show: { text: 'Not yet confirmed by a second doctor' },
          say: 'Confirmed by says: not yet confirmed by a second doctor. The certifier cannot confirm it. You report the death only after that.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Notifiable diseases',
      steps: [
        {
          nav: 'Notifiable diseases',
          say: 'Next: Notifiable diseases, reported under IDSP. Each week is due the Monday after. The P form holds diagnoses, and the L form holds lab-confirmed cases.',
          after: 'The screen lists the weeks. The weeks before this one are Overdue, because no report is recorded.',
          wait: { role: 'group', name: /^Reports overdue/ },
        },
        {
          click: { role: 'button', name: 'Add a case' },
          say: 'Tuberculosis is notified to Ni-kshay, one case at a time. Add a case from outside by hand. Click Add a case.',
          wait: { role: 'dialog', name: 'Add a notifiable case' },
        },
        {
          fill: [{ label: 'Patient' }, 'Selvam'],
          say: 'Find the patient, Selvam Rajendran, diagnosed elsewhere.',
          wait: { role: 'option', name: /Selvam Rajendran/ },
        },
        {
          click: { role: 'option', name: /Selvam Rajendran/ },
          say: 'Choose Selvam Rajendran.',
        },
        {
          select: [{ label: 'Disease' }, 'Tuberculosis'],
          native: true,
          say: 'Choose the disease.',
          after: 'The screen says that tuberculosis is notified on Ni-kshay, not on the IHIP forms.',
          wait: { text: /is notified on Ni-kshay, not on the IHIP forms/ },
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Add case' },
          say: 'Click Add case.',
          after: 'Selvam Rajendran waits under Tuberculosis, with the days he has waited.',
          wait: { role: 'row', name: /Selvam Rajendran/ },
        },
        {
          click: { role: 'button', name: 'Record Ni-kshay ID' },
          say: 'Notify the case on the Ni-kshay portal, then click Record Ni-kshay ID.',
          wait: { role: 'dialog', name: /Ni-kshay/ },
        },
        {
          fill: [{ label: 'Ni-kshay ID' }, 'NK2611190001'],
          say: 'Type the ID that Ni-kshay gave.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog' }, role: 'button', name: /^Record/ },
          say: 'Save it.',
          after: 'The case leaves the waiting list and appears under Notified on Ni-kshay.',
          wait: { role: 'table', name: 'Tuberculosis cases notified on Ni-kshay' },
        },
        {
          click: { role: 'button', name: '2026-W47' },
          say: 'Now open this week, 2026-W47.',
          after: 'A diagnosis of pneumonia, J18.9, put Karthik Subramanian on the P form. The week is not over, so Record report is switched off.',
          wait: { role: 'row', name: /Karthik Subramanian/ },
          result: { role: 'row', name: /Karthik Subramanian/ },
        },
        {
          click: { role: 'button', name: 'All weeks' },
          say: 'Go back to All weeks.',
          wait: { role: 'table', name: 'IDSP weeks' },
        },
        {
          click: { role: 'button', name: '2026-W46' },
          say: 'Open 2026-W46, which ended on 15 Nov 2026.',
          after: 'Both forms have no cases and are overdue.',
          wait: { text: /Week 2026-W46/ },
        },
        {
          click: { role: 'button', name: 'Record report' },
          say: 'A missing report counts as a silent hospital, so a nil report is sent too. Click Record report.',
          wait: { role: 'dialog', name: /Record the report/ },
        },
        {
          click: { within: { role: 'dialog' }, role: 'button', name: 'Record report' },
          say: 'Upload the form to IHIP, then record here the day you sent it. Click Record report.',
          after: 'The P form shows the nil report, sent on 19 Nov 2026.',
          wait: { text: /no cases \(nil report\)/ },
        },
      ],
    },
    {
      title: 'Terminations of pregnancy',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Termination of pregnancy' },
          say: 'Finally: open Termination of pregnancy from the menu.',
        },
        {
          nav: 'MTP cases',
          say: 'Open MTP cases.',
          wait: { role: 'heading', name: 'Terminations of pregnancy' },
        },
        {
          show: { role: 'group', name: /^Confidential/ },
          say: 'The MTP Act keeps the woman’s name secret from all but a person authorised by law. Every case opened, printed or exported is in the audit log with your name.',
          zoom: 1.2,
        },
        {
          show: { role: 'combobox', name: 'Status' },
          say: 'Filter by status: certified, terminated or cancelled. This morning there is no case.',
          zoom: 1.3,
          wait: { text: 'No MTP cases' },
        },
        {
          nav: 'MTP register',
          say: 'Open the MTP register.',
          wait: { role: 'heading', name: 'MTP admission register' },
        },
        {
          show: { role: 'table', name: 'MTP admission register' },
          say: 'The admission register, Form III, lists each termination done in the month. Choose the month above it.',
        },
        {
          show: { role: 'heading', name: /^Monthly report/ },
          say: 'Below it is the monthly report, Form II, for the district’s Chief Medical Officer. It counts terminations, with no names.',
        },
        {
          show: { role: 'button', name: 'Download CSV' },
          say: 'Download CSV is off while the register is empty. With rows, it asks you to confirm, because the file names the women.',
          zoom: 1.4,
        },
      ],
    },
  ],
  recap: [
    'A death is reported to the Registrar within 21 days, and only after a second doctor confirms the certificate.',
    'Record each IDSP week as sent, a nil report too. Notify each tuberculosis case on Ni-kshay and record its ID.',
    'MTP cases are confidential. Every case you open, print or export is in the audit log with your name.',
  ],
  check: [
    {
      q: 'Why can you not report a death to the Registrar at once?',
      a: 'A second doctor must first confirm the certificate of the cause of death.',
    },
    {
      q: 'A week has no notifiable cases. What do you do?',
      a: 'Record a nil report once the week is over, because a missing report counts as a silent hospital.',
    },
  ],
};
