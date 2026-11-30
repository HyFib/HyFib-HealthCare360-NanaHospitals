// Wave 3, the doctor's desk, second video (first of two parts): the doctor's own note templates and order sets, made and
// used in a consultation. Recorded as Dr. Arjun Mehta (General Medicine) at 11:10 am, with Anand Joseph waiting (sore
// throat and fever) (src/web/demo/story.mjs). The viewer has watched w3-doctor already: this video does not repeat the
// note, the prescription or the signing.

const nav = { role: 'navigation', name: 'Main navigation' };
const row = (token) => ({ role: 'row', name: new RegExp(`^${token}`) });
const main = { role: 'main' };

export default {
  id: 'w3-doctor-templates-and-order-sets',
  title: 'Doctor: note templates and order sets',
  role: 'Doctor',
  roleLabel: 'Doctor',
  user: 'doctor',
  desk: true,
  wave: 3,
  audience: 'For the consultants and residents of Nana Hospitals who have watched the doctor’s consultation video.',
  intro:
    'You write many notes that begin the same way, and order the same tests together. HC360 keeps your own note templates, and order sets, so that you do not type them again.',
  objectives: [
    'Make your own note template, and find a template by its name.',
    'See what an order set holds, and add it to an order.',
    'Apply a template to a note without losing what you wrote.',
  ],
  modules: ['emr'],
  covers: ['/emr/templates', '/emr/order-sets'],
  scenes: [
    {
      title: 'Make a note template',
      steps: [
        {
          click: { within: nav, role: 'button', name: "Doctor's desk" },
          say: 'Open Doctor’s desk from the menu.',
        },
        {
          nav: 'Clinical note templates',
          say: 'Choose Clinical note templates. A template is a starting point for the note of a consultation.',
          after: 'Each template shows its speciality, and whether every doctor can use it.',
          wait: { role: 'heading', name: 'Clinical note templates' },
        },
        {
          fill: [{ label: 'Template' }, 'fever'],
          say: 'To find one, type part of its name or code. Type fever.',
          after: 'Only General Medicine — Acute febrile illness, GM-FEVER, is left.',
          wait: { role: 'row', name: /GM-FEVER/ },
          result: { role: 'table', name: 'Clinical note templates' },
        },
        {
          click: { role: 'button', name: 'New template' },
          say: 'You can make your own. Click New template.',
          wait: { role: 'dialog', name: 'New template' },
        },
        {
          fill: [{ label: 'Code' }, 'ST-FEVER'],
          say: 'Type a code.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Name' }, 'Sore throat with fever'],
          say: 'Type the name that you will pick it by.',
          zoom: 1.3,
        },
        {
          click: { role: 'switch', name: /^Personal/ },
          say: 'Switch on Personal, and only you see this template. Otherwise, it is shared with every doctor.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Chief complaint' }, 'Sore throat with fever'],
          say: 'Write the text that you want in the note. First, the chief complaint.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Examination' }, 'Throat congested, tonsils enlarged without pus. Chest clear.'],
          say: 'Then the examination.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Assessment' }, 'Acute pharyngitis.'],
          say: 'And the assessment.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog', name: 'New template' }, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'Sore throat with fever is in the list, marked Only me.',
          wait: { role: 'row', name: /ST-FEVER.*Only me/ },
          result: { role: 'row', name: /ST-FEVER/ },
        },
      ],
    },
    {
      title: 'Look at an order set',
      steps: [
        {
          nav: 'Order sets',
          say: 'Next, choose Order sets. An order set is a group of tests ordered together.',
          wait: { role: 'heading', name: 'Order sets' },
        },
        {
          click: { role: 'row', name: /FEVER-WORKUP/ },
          say: 'Open Fever work-up to see what it holds.',
          after: 'Five tests: the blood count, ESR, CRP, urine routine and the liver function test.',
          wait: { role: 'dialog', name: 'Fever work-up' },
          result: { role: 'list', name: 'Services: chosen' },
        },
        {
          click: { within: { role: 'dialog', name: 'Fever work-up' }, role: 'button', name: 'Cancel' },
          say: 'Close it without a change. You choose an order set when you write the note.',
        },
      ],
    },
    {
      title: 'Use them in a consultation',
      steps: [
        {
          nav: 'My worklist',
          say: 'Now open My worklist. Anand Joseph is waiting, with a sore throat and fever.',
          wait: { role: 'table', name: "Today's queue" },
        },
        {
          click: { within: row('GM-010'), role: 'button', name: 'Start' },
          say: 'Click Start in his row.',
          wait: { role: 'heading', name: 'Complaint and history' },
        },
        {
          click: { role: 'combobox', name: 'Template' },
          say: 'In the note, open the Template list. Your own templates are listed first.',
          wait: { role: 'option', name: /Sore throat with fever/ },
        },
        {
          click: { role: 'option', name: /Sore throat with fever/ },
          say: 'Choose Sore throat with fever.',
          after: 'The front desk already wrote his complaint, so HC360 asks before it changes anything.',
          wait: { role: 'dialog', name: /Apply/ },
        },
        {
          click: { role: 'button', name: 'Keep my text, fill the rest' },
          say: 'Click Keep my text, fill the rest. The template never replaces what you wrote, unless you choose Replace.',
          after: 'The examination and assessment are filled in. You can edit everything.',
          wait: { text: /Template .* applied/ },
          result: { role: 'textbox', name: 'Assessment' },
        },
        {
          click: { within: main, role: 'button', name: 'Order sets' },
          say: 'Below, in Orders, click Order sets.',
          wait: { role: 'menuitem', name: /Fever work-up/ },
        },
        {
          click: { role: 'menuitem', name: /Fever work-up/ },
          say: 'Choose Fever work-up. Its five tests are added together.',
          after: 'The five tests wait in the order. Nothing is sent until you place it.',
          wait: { role: 'button', name: /^Place order/ },
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: /^Place order/ },
          say: 'Click Place order. The tests go to the laboratory and to billing.',
          after: 'The order has a number, and its tests are pending.',
          wait: { role: 'region', name: /^Order NHOR/ },
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'Make a personal template for the notes you write often. Only you see it. Every doctor sees a shared one.',
    'Open an order set to see its tests. Choose it in the note, check the tests, then place the order.',
    'A template fills only the empty parts of a note, unless you choose Replace. You can edit everything.',
  ],
  check: [
    {
      q: 'You apply a template to a note that already has your text. What does HC360 do?',
      a: 'It asks first. You keep your text and fill the rest, or you replace it.',
    },
    {
      q: 'Does choosing an order set send the tests to the laboratory?',
      a: 'No. It adds the tests to the order. They go to the laboratory and billing when you click Place order.',
    },
  ],
};
