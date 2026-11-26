// Wave 7 (insights): the system administrator's settings screens. Settings (find one, make one change that does not
// wait, and see which kind waits for a second administrator), Integrations, the AI assistant, and Simulator records.
// Recorded as the system administrator ("admin") at 11:10 am. The training server is connected to no outside service:
// every integration reads "Not set up", AI is off, and no key or secret is entered anywhere in this video.
// The change made is "ui.idleLockMinutes" (screen lock after inactivity, 10 minutes when not set): a larger number or 0
// (never) loosens it and waits for a second administrator (SettingGuard.cs); a smaller number does not wait.

const nav = { role: 'navigation', name: 'Main navigation' };
const dialog = { role: 'dialog', name: 'Add setting' };

export default {
  id: 'w7-system-settings',
  title: 'System administrator: settings, integrations, the AI assistant and simulator records',
  role: 'SuperAdmin',
  roleLabel: 'System administrator',
  user: 'admin',
  wave: 7,
  audience: 'For the system administrators of Nana Hospitals.',
  intro:
    'This video shows the screens that configure HC360: Settings, Integrations, the AI assistant and Simulator records. Some changes here wait for a second administrator. You sign in with your authenticator code, which another video teaches. This training server is connected to no outside service.',
  objectives: [
    'Find a setting, change one that does not wait, and know which changes wait for a second administrator.',
    'Read the state of the integrations and the AI assistant, and know that keys are entered only by the people the hospital names.',
    'Sweep the database for simulator records.',
  ],
  modules: ['admin', 'integrations', 'ai'],
  covers: ['/admin/settings', '/admin/integrations', '/admin/ai', '/admin/simulator-records'],
  scenes: [
    {
      title: 'Settings',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Administration' },
          say: 'Open Administration from the menu.',
        },
        {
          nav: 'Settings',
          say: 'Then choose Settings.',
          after: 'Hospital-wide configuration is listed here, one setting on each row. A change takes effect within five minutes.',
          wait: { role: 'heading', name: 'Settings' },
        },
        {
          fill: [{ label: 'Search' }, 'retention'],
          say: 'To find a setting, type part of its name or description in Search.',
          wait: { role: 'row', name: /privacy\.retention\.last_run/ },
          result: { role: 'row', name: /privacy\.retention\.last_run/ },
        },
        {
          click: { role: 'button', name: 'clear' },
          say: 'Clear the search.',
          wait: { role: 'row', name: /database\.training/ },
        },
        {
          click: { role: 'button', name: 'Add setting' },
          say: 'Now make one change. Screens lock after 10 minutes without use. Click Add setting.',
          wait: dialog,
        },
        {
          fill: [{ within: dialog, label: 'Setting name' }, 'ui.idleLockMinutes'],
          say: 'Type the setting name, ui.idleLockMinutes. It is the minutes before a screen locks.',
          zoom: 1.3,
        },
        {
          fill: [{ within: dialog, label: 'Value' }, '0'],
          say: 'First try 0. That means the screen never locks.',
          zoom: 1.3,
        },
        {
          click: { within: dialog, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after:
            'HC360 says the change waits for a second administrator, and asks for a reason. A change that loosens a control waits. So does a change that moves money, patients’ data or alerts elsewhere.',
          wait: { text: 'Waits for a second administrator' },
          zoom: 1.2,
        },
        {
          fill: [{ within: dialog, label: 'Value' }, '8'],
          say: 'Change the value to 8 minutes. A shorter lock is safer.',
          wait: { within: dialog, role: 'button', name: 'Save' },
          zoom: 1.3,
        },
        {
          click: { within: dialog, role: 'button', name: 'Save' },
          say: 'Click Save again.',
          after: 'The setting is saved at once, with no second administrator. It is now listed with its value.',
          wait: { role: 'row', name: /ui\.idleLockMinutes.*just now/ },
          result: { role: 'row', name: /ui\.idleLockMinutes.*just now/ },
        },
      ],
    },
    {
      title: 'Integrations',
      steps: [
        {
          nav: 'Integrations',
          say: 'Open Integrations.',
          after: 'Each connection to an outside service is a row, with its status, when it last worked, and its last problem. Here, every one reads Not set up.',
          wait: { role: 'table', name: 'Integrations' },
        },
        {
          show: { role: 'row', name: /^SMS/ },
          say: 'SMS, WhatsApp, e-mail, payments, Tally and PACS are listed. This training server is connected to none of them.',
          zoom: 1.1,
        },
        {
          click: { role: 'button', name: 'Actions for SMS' },
          say: 'Open the actions of the SMS row.',
          wait: { role: 'menuitem', name: 'Send a test' },
        },
        {
          click: { role: 'menuitem', name: 'Settings' },
          say: 'Choose Settings.',
          after: 'The provider, the sender, and the other fields are here, with a Send a test button to check the connection.',
          wait: { role: 'heading', name: 'SMS settings' },
        },
        {
          show: { role: 'region', name: 'Credentials' },
          say: 'Credentials are kept encrypted and never shown again. Keys are entered only by the people the hospital names. Do not enter one on this training server.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'The AI assistant',
      steps: [
        {
          nav: 'AI assistant',
          say: 'Open the AI assistant.',
          after: 'AI is Off, and the screen says why. Everyday voice and typed commands work without it.',
          wait: { role: 'heading', name: 'AI assistant' },
        },
        {
          click: { role: 'tab', name: 'Settings' },
          say: 'Open the Settings tab.',
          wait: { role: 'switch', name: 'Allow AI help' },
        },
        {
          show: { role: 'switch', name: 'AI processing agreement recorded' },
          say: 'Turning on the processing agreement waits for a second administrator. A cloud service gets text only under that agreement.',
          zoom: 1.3,
        },
        {
          show: { role: 'region', name: 'Anthropic API key' },
          say: 'The AI keys are write-only, like all credentials. This server holds none.',
          zoom: 1.3,
        },
        {
          click: { role: 'tab', name: 'Usage' },
          say: 'The Usage tab lists every AI call: who, when, what for, and how long.',
          after: 'No AI use is recorded. What was said or written is never stored.',
          wait: { role: 'table', name: 'AI usage' },
        },
      ],
    },
    {
      title: 'Simulator records',
      steps: [
        {
          nav: 'Simulator records',
          say: 'Open Simulator records.',
          after: 'A simulator pretends to send a message or take a payment. The records it makes look real. They must be cleared before the database goes live.',
          wait: { role: 'heading', name: 'Simulator records' },
        },
        {
          click: { role: 'button', name: 'Sweep now' },
          say: 'Click Sweep now. HC360 looks for every kind of record a simulator makes.',
          after: 'This database holds none. If it did, each kind would be listed to correct, and an IT officer signs the sweep off.',
          wait: { role: 'group', name: 'No records made by simulators' },
        },
      ],
    },
  ],
  recap: [
    'Find a setting with Search. A change that loosens a control, or moves money, patients’ data or alerts, waits for a second administrator.',
    'Integrations shows each connection and its status. Keys are entered only by the people the hospital names, and never shown again.',
    'The AI assistant is off until turned on. Sweep for simulator records before the database goes live.',
  ],
  check: [
    {
      q: 'You set the screen lock to 0 minutes. Is it saved at once?',
      a: 'No. A screen that never locks loosens a control, so the change waits for a second administrator, with a reason.',
    },
    {
      q: 'Who enters the key of an integration or of the AI service?',
      a: 'Only the people the hospital names. A key is stored encrypted and never shown again.',
    },
  ],
};
