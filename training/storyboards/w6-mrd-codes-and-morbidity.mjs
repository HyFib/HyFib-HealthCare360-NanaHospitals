// Wave 6 (back office): the code catalogues the medical records department keeps, and the morbidity report.
// Recorded as the medical records officer (Gowri Shankar) at 11:10 am. The officer's own video teaches the coding
// queue; this one teaches the catalogues that queue draws on, and the report made from the diagnoses.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-mrd-codes-and-morbidity',
  title: 'Medical records: the ICD and procedure catalogues, and the morbidity report',
  role: 'MrdOfficer',
  roleLabel: 'Medical records officer',
  user: 'mrd',
  wave: 6,
  audience: 'For the medical records officer and coders of Nana Hospitals.',
  intro:
    'Every diagnosis and procedure in HC360 is a code from a catalogue. The medical records department looks after those catalogues. It also reads the morbidity report, which counts the diagnoses.',
  objectives: [
    'Find a code in the ICD catalogue, and read what its record holds.',
    'Find a procedure code, and change its search words.',
    'Read the morbidity report for a period, and choose what it counts.',
  ],
  modules: ['mrd'],
  covers: ['/mrd/icd', '/mrd/procedure-codes', '/mrd/morbidity'],
  scenes: [
    {
      title: 'The ICD catalogue',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Medical records' },
          say: 'Open Medical records from the menu.',
        },
        {
          nav: 'ICD catalogue',
          say: 'Open the ICD catalogue. Doctors and coders choose their diagnoses from it.',
          wait: { role: 'heading', name: 'ICD catalogue' },
        },
        {
          show: { role: 'heading', name: 'Catalogues' },
          say: 'This panel counts the codes in use. HC360 holds a starter list of 597 ICD-10 codes, and 593 of them are codable.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Search' }, 'T2DM'],
          say: 'Search by code, by words, or by shorthand. Type T2DM.',
          after: 'The diabetes codes appear, with E11.9 among them. The doctor’s diagnosis search ranks codes the same way.',
          wait: { role: 'row', name: /^E11\.9 Non-insulin/ },
        },
        {
          fill: [{ label: 'Search' }, 'E11'],
          say: 'Now search by the code E11.',
          after: 'E11 is marked Category in the Codable column. A category is the heading over more specific codes.',
          wait: { role: 'row', name: /^E11 Non-insulin.*Category/ },
          result: { role: 'row', name: /^E11 Non-insulin.*Category/ },
        },
        {
          show: { role: 'switch', name: 'Codable only' },
          say: 'Switch on Codable only to hide categories. Code the most specific code that fits, such as E11.9.',
          zoom: 1.4,
        },
        {
          click: { role: 'cell', name: 'E11.9' },
          say: 'Click E11.9 to open its record.',
          wait: { role: 'dialog', name: 'E11.9' },
        },
        {
          show: { role: 'switch', name: /^Valid for coding and claims/ },
          say: 'The record holds the title, the search words, and whether the code is valid for coding and claims. The code itself cannot be changed.',
          zoom: 1.3,
        },
        {
          show: { role: 'switch', name: /^Active/ },
          say: 'A code that is switched off is not offered in searches. Records that already hold it keep it.',
          zoom: 1.3,
        },
        {
          show: { role: 'group' },
          say: 'This code comes from the starter list. Search words and the Active switch change freely. A new title makes it the hospital’s own code, and later imports leave it alone.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Cancel' },
          say: 'Click Cancel. Nothing is changed.',
        },
        {
          show: { text: 'Show switched-off codes' },
          say: 'To find a switched-off code, turn on Show switched-off codes. Then open it and switch it on again.',
          zoom: 1.4,
        },
        {
          show: { role: 'button', name: 'Add code' },
          say: 'You add codes and edit them here. Importing the full WHO file needs a hospital administrator, so that button is not on your screen.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'The procedure catalogue',
      steps: [
        {
          nav: 'Procedure catalogue',
          say: 'Open the Procedure catalogue.',
          wait: { role: 'heading', name: 'Procedure catalogue' },
        },
        {
          fill: [{ label: 'Search' }, 'lap chole'],
          say: 'Procedure codes are searched the same way. Type lap chole.',
          after: 'Laparoscopic cholecystectomy, 0FT44ZZ, is found. The Category column groups procedures by speciality.',
          wait: { role: 'row', name: /^0FT44ZZ Laparoscopic cholecystectomy/ },
        },
        {
          click: { role: 'cell', name: '0FT44ZZ' },
          say: 'Click 0FT44ZZ to open its record.',
          wait: { role: 'dialog', name: '0FT44ZZ' },
        },
        {
          fill: [{ label: 'Search words' }, 'lap chole keyhole'],
          say: 'Add a search word that coders use. Type keyhole after lap chole.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The record closes and 0FT44ZZ now lists keyhole among its search words. The change takes effect at once and does not wait for approval.',
          wait: { role: 'row', name: /^0FT44ZZ.*keyhole/ },
        },
        {
          fill: [{ label: 'Search' }, 'keyhole'],
          say: 'Search for keyhole.',
          after: 'The code is found by the new word.',
          wait: { role: 'row', name: /^0FT44ZZ.*keyhole/ },
        },
        {
          show: { text: 'Show switched-off codes' },
          say: 'Switched-off procedure codes work as in the ICD catalogue. They are not offered in coding or in the doctor’s notes.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'The morbidity report',
      steps: [
        {
          nav: 'Morbidity report',
          say: 'Open the Morbidity report. It counts diagnoses.',
          after: 'The period is 21 Oct 2026 to 19 Nov 2026, the last 30 days. It counts the doctors’ diagnoses.',
          wait: { text: /21 Oct 2026 to 19 Nov 2026/ },
        },
        {
          show: { role: 'img', name: /Bar chart/ },
          say: 'The chart shows the most frequent diagnoses. In this period there are 9 episodes under 10 codes.',
        },
        {
          show: { role: 'table', name: 'Morbidity report' },
          say: 'Each row is one code. It shows the episodes, the patients, male and female, and four age bands. An episode counts once in a row, and so does a patient.',
        },
        {
          select: [{ label: 'Group by' }, 'Chapter'],
          native: true,
          say: 'Group by changes the rows. Choose Chapter to count by disease chapter instead of by code.',
          wait: { role: 'heading', name: /All icd-10 chapters/i },
        },
        {
          select: [{ label: 'Based on' }, 'Verified MRD coding'],
          native: true,
          say: 'Based on chooses what is counted. Choose Verified MRD coding.',
          after: 'No episodes are listed, because no coding in this period has been verified by a second coder.',
          wait: { text: 'No episodes in this period' },
        },
        {
          show: { role: 'button', name: 'Download CSV' },
          say: 'When the table has rows, Download CSV saves it as a file that opens in Excel.',
          zoom: 1.4,
        },
      ],
    },
  ],
  recap: [
    'Search a catalogue by code, words or shorthand. Code the most specific code, not a Category.',
    'You change search words and switch codes on or off at once. Importing the full WHO file needs a hospital administrator.',
    'The morbidity report counts doctors’ diagnoses, or only coding a second coder verified, for the period you choose.',
  ],
  check: [
    {
      q: 'What does Category in the Codable column tell you?',
      a: 'The code is a heading over more specific codes. Code the most specific one.',
    },
    {
      q: 'The morbidity report is empty when based on Verified MRD coding. Why?',
      a: 'No coding in the period has been verified by a second coder yet.',
    },
  ],
};
