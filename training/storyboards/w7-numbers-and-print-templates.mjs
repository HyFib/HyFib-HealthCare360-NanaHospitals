// Wave 7 (insights): the hospital administrator sets how numbers and printed documents look. Number formats (read a
// series, the fixed ones, a safe change) and print templates (preview with the letterhead, a closing note).
// Recorded as the hospital administrator at 11:10 am. Nothing is made in setup: both screens list what the server holds.
// The save of a number format or a print template is not held for a second person's approval: read in the module's
// document and code (no approval on either), and seen on screen (the result shows at once).

const nav = { role: 'navigation', name: 'Main navigation' };
const drawer = (name) => ({ role: 'dialog', name });

export default {
  id: 'w7-numbers-and-print-templates',
  title: 'Hospital setup: number formats and print templates',
  role: 'HospitalAdmin',
  roleLabel: 'Hospital administrator',
  user: 'hospitaladmin',
  wave: 7,
  audience: 'For the hospital administrators of Nana Hospitals.',
  intro:
    'HC360 gives every bill, receipt and patient a number, and prints many kinds of document. This video shows how the hospital administrator reads number formats and changes them safely, and how a print template is previewed and changed.',
  objectives: [
    'Find a number series and read its format and its next number.',
    'Change a number format safely, and know which formats are fixed.',
    'Preview a print template and change its closing note.',
  ],
  modules: ['masters', 'numbering', 'print-templates'],
  covers: ['/setup/numbering', '/setup/print-templates'],
  scenes: [
    {
      title: 'Reading a number format',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Hospital setup' },
          say: 'Number formats and print templates are under Hospital setup. Open it.',
        },
        {
          nav: 'Number formats',
          say: 'Choose Number formats.',
          after: 'Every kind of number HC360 gives is listed here, with its format and the next number it will issue.',
          wait: { role: 'heading', name: 'Number formats' },
        },
        {
          fill: [{ label: 'Search' }, 'OP bill'],
          say: 'Search for a series. Type OP bill.',
          wait: { role: 'cell', name: 'NHOB26000005' },
        },
        {
          show: { role: 'row', name: /OP bill/ },
          say: 'The format is NH, OB, the year, and a running number of six digits. The next number is NHOB26000005. Four bills are issued this year.',
          zoom: 1.4,
        },
        {
          click: { role: 'cell', name: 'OP bill' },
          say: 'Open the series to see its settings.',
          wait: { role: 'heading', name: 'OP bill' },
        },
        {
          show: { label: 'Format' },
          say: 'Numbers start again from 1 on 1 January. The year is in the number, so a new year never repeats an old number.',
          zoom: 1.2,
        },
        {
          show: { role: 'region', name: 'Checks' },
          say: 'HC360 checks the format as you type. A change applies to new numbers only. Numbers already issued never change.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Cancel' },
          say: 'Click Cancel. Nothing is changed.',
        },
      ],
    },
    {
      title: 'Fixed formats and a safe change',
      steps: [
        {
          fill: [{ label: 'Search' }, 'UHID'],
          say: 'Some formats are fixed. Search for UHID.',
          wait: { role: 'cell', name: /^UHID \(patient number\)/ },
        },
        {
          click: { role: 'cell', name: /^UHID \(patient number\)/ },
          say: 'Open the UHID series.',
          after: 'The format is fixed. Other systems recognise a UHID by its shape, so it cannot change.',
          wait: { text: 'The format is fixed' },
        },
        {
          show: { role: 'spinbutton', name: 'Next number' },
          say: 'You can still set the next number, to carry on from an older system. Never set it lower. A higher number leaves a gap, and the audit trail records it.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Cancel' },
          say: 'Click Cancel.',
        },
        {
          fill: [{ label: 'Search' }, 'Chargeback'],
          say: 'Now a safe change. No Chargeback number is issued yet. Search for Chargeback.',
          wait: { role: 'cell', name: 'NHCB2600001' },
        },
        {
          click: { role: 'cell', name: 'Chargeback' },
          say: 'Open the series.',
          wait: { role: 'heading', name: 'Chargeback' },
        },
        {
          fill: [{ label: 'Format' }, '{FAC}CB{YY}{SEQ:6}'],
          say: 'Make the running number six digits instead of five.',
          after: 'The checks pass, and the next number shows the new shape.',
          wait: { text: 'NHCB26000001' },
        },
        {
          show: { role: 'button', name: 'Save' },
          say: 'A number format saves at once. It does not wait for a second administrator, so read the checks and the next number first.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The list now shows the new format.',
          wait: { role: 'cell', name: '{FAC}CB{YY}{SEQ:6}' },
        },
      ],
    },
    {
      title: 'Print templates',
      steps: [
        {
          nav: 'Print templates',
          say: 'Now choose Print templates.',
          after: 'Each row is a kind of document, and how it prints now.',
          wait: { role: 'heading', name: 'Print templates' },
        },
        {
          click: { role: 'cell', name: /^Prescriptions/ },
          say: 'Open Prescriptions.',
          wait: { role: 'heading', name: 'Prescriptions' },
        },
        {
          show: { role: 'radiogroup', name: 'Top of the page' },
          say: 'HC360 prints the hospital’s letterhead. Or choose pre-printed stationery, and HC360 leaves the top of the page blank.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Closing note' }, 'Please bring this prescription to your next visit.'],
          say: 'Type a closing note. It prints at the end of every prescription.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Preview' },
          say: 'Click Preview to see the page with your change.',
          after: 'A sample page opens, with the hospital’s letterhead and the closing note.',
          wait: { role: 'dialog', name: 'Prescriptions: preview' },
        },
        {
          show: { css: 'iframe' },
          say: 'This is only a sample. Nothing is printed, and nothing is saved yet.',
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Click Close.',
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save. Prescriptions printed from now on follow it.',
          after: 'The Prescriptions row now says it prints with a closing note.',
          wait: { role: 'cell', name: /closing note/ },
        },
      ],
    },
  ],
  recap: [
    'A number format holds fixed text, the year, and a running number. A change applies to new numbers only.',
    'Never lower a running number or reuse one. Fixed formats such as the UHID cannot change.',
    'A print template sets the letterhead, the logo, a closing note and the paper. Preview it before you save.',
  ],
  check: [
    {
      q: 'You change the format of a series that has issued numbers. What happens to the numbers already issued?',
      a: 'They never change. The new format applies to numbers issued from now on.',
    },
    {
      q: 'You click Preview on a print template. What does HC360 do?',
      a: 'It shows a sample page with the letterhead and your closing note. Nothing is printed or saved.',
    },
  ],
};
