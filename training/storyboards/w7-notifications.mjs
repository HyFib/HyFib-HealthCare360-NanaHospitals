// Wave 7 (insights): notification templates and the delivery log, as the system administrator ("admin") at 11:10 am.
// Template editor: a side panel (dialog named by the template's key). It has no preview of the filled message in this
// edition, so the video teaches the placeholders and says nothing of a preview. The change made is the wording of the
// SMS template appointment.confirmed (no DLT id is set on the training server); the placeholders are kept.
// The delivery log (NotificationEndpoints.cs) returns no message text: only key, channel, masked recipient, status,
// reason and times. The training server sends nothing outside: SMS and WhatsApp read "not configured".

const nav = { role: 'navigation', name: 'Main navigation' };
const editor = { role: 'dialog', name: 'appointment.confirmed' };

export default {
  id: 'w7-notifications',
  title: 'System administrator: notification templates and the delivery log',
  role: 'SuperAdmin',
  roleLabel: 'System administrator',
  user: 'admin',
  wave: 7,
  audience: 'For the system administrators of Nana Hospitals.',
  intro:
    'HC360 sends messages to patients and staff: appointment confirmations, report-ready alerts and bills. This video shows the templates that hold their words, and the delivery log that records each message. This training server sends nothing outside the hospital.',
  objectives: [
    'Read a notification template and change its words safely.',
    'Find a message sent to a patient in the delivery log.',
    'Read a message’s status, and know what Failed means.',
  ],
  modules: ['admin', 'integrations'],
  covers: ['/admin/notification-templates', '/admin/notification-logs'],
  scenes: [
    {
      title: 'Templates',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Administration' },
          say: 'Open Administration from the menu.',
        },
        {
          nav: 'Notification templates',
          say: 'Then choose Notification templates.',
          after: 'Each row is one message HC360 sends, with its channel, its language, who uses it, and whether it is in use.',
          wait: { role: 'heading', name: 'Notification templates' },
        },
        {
          fill: [{ label: 'Search' }, 'appointment.confirmed'],
          say: 'A template is the words of one message. Search for the message key of an appointment confirmation.',
          wait: { role: 'row', name: /appointment\.confirmed Appointment booked SMS/ },
          result: { role: 'row', name: /appointment\.confirmed Appointment booked SMS/ },
        },
        {
          click: { role: 'row', name: /appointment\.confirmed Appointment booked SMS/ },
          say: 'The same message has an SMS and a WhatsApp template. Open the SMS one.',
          after: 'The message key, the channel and the language are fixed once a template exists.',
          wait: { within: editor, role: 'textbox', name: 'Message' },
          zoom: 1.2,
        },
        {
          show: { within: editor, role: 'textbox', name: 'Message' },
          say: 'The words hold placeholders in double braces, such as the patient’s name and the doctor. HC360 fills them in for each patient.',
          zoom: 1.3,
        },
        {
          show: { within: editor, role: 'textbox', name: 'DLT template id' },
          say: 'An SMS template also has a DLT template id. The message must match the text approved under that id.',
          zoom: 1.3,
        },
        {
          show: { within: editor, role: 'switch', name: 'In use' },
          say: 'In use turns the template on or off. A patient gets the version in their own language, and English when there is none.',
          zoom: 1.3,
        },
        {
          fill: [
            { within: editor, role: 'textbox', name: 'Message' },
            'Dear {{name}}, your appointment with {{doctor}} is confirmed for {{date}} at {{time}}. Please come 10 minutes early. Ref {{reference}}. - {{hospital}}',
          ],
          say: 'Change the words, and keep every placeholder. Here, one sentence is added about coming early.',
          zoom: 1.3,
        },
        {
          click: { within: editor, role: 'button', name: 'Save' },
          say: 'Click Save. On a live server, an SMS must still match its approved DLT text.',
          after: 'The panel closes. Messages sent from now on use the new words.',
          wait: { role: 'row', name: /appointment\.confirmed Appointment booked SMS/ },
        },
        {
          click: { role: 'row', name: /appointment\.confirmed Appointment booked SMS/ },
          say: 'Open the template again to check.',
          after: 'The saved words include the new sentence.',
          wait: { text: /Please come 10 minutes early/ },
          zoom: 1.2,
        },
        {
          click: { within: editor, role: 'button', name: 'Cancel' },
          say: 'Click Cancel to close it.',
          wait: { role: 'tab', name: 'Delivery log' },
        },
      ],
    },
    {
      title: 'The delivery log',
      steps: [
        {
          click: { role: 'tab', name: 'Delivery log' },
          say: 'Now open the Delivery log tab.',
          after: 'Every message sent to patients and staff is listed, newest first. Mobile numbers are masked.',
          wait: { role: 'table', name: 'Notification delivery log' },
        },
        {
          fill: [{ label: 'Message key' }, 'lab.report_ready'],
          say: 'A patient says a report message never came. Type the message key of a ready lab report.',
          wait: { role: 'row', name: /lab\.report_ready SMS/ },
          result: { role: 'row', name: /lab\.report_ready SMS/ },
        },
        {
          select: [{ label: 'Channel' }, 'SMS'],
          native: true,
          say: 'Choose the channel SMS.',
          wait: { role: 'row', name: /lab\.report_ready SMS \+91/ },
        },
        {
          show: { role: 'row', name: /lab\.report_ready SMS \+91/ },
          say: 'Each row shows when, which message, the channel, the masked number, and the status. The log never shows the message text.',
          zoom: 1.1,
        },
        {
          show: { role: 'row', name: /lab\.report_ready SMS \+91.*Failed/ },
          say: 'Failed means the message was not sent: the provider refused it, or could not be reached. The reason is written under it.',
          zoom: 1.1,
        },
        {
          click: { role: 'button', name: 'clear' },
          say: 'Clear the message key.',
          wait: { role: 'row', name: /appointment\.reminder/ },
        },
        {
          select: [{ label: 'Channel' }, 'All channels'],
          native: true,
          say: 'Show all channels again.',
          wait: { role: 'row', name: /appointment\.reminder WhatsApp/ },
        },
        {
          select: [{ label: 'Status' }, 'Suppressed'],
          native: true,
          say: 'Now choose the status Suppressed.',
          wait: { role: 'row', name: /Suppressed Not sent: this number has not opted in/ },
          result: { role: 'row', name: /Suppressed Not sent: this number has not opted in/ },
        },
        {
          show: { role: 'row', name: /Suppressed Not sent: this number has not opted in/ },
          say: 'Suppressed is a deliberate stop. Here, the number never opted in to WhatsApp reminders. Skipped means no attempt was made.',
          zoom: 1.1,
        },
        {
          select: [{ label: 'Status' }, 'Failed'],
          native: true,
          say: 'Choose Failed to see every message that did not go.',
          wait: { role: 'row', name: /Failed SMS is not configured/ },
        },
        {
          show: { role: 'row', name: /Failed SMS is not configured/ },
          say: 'On this training server, SMS is not configured, so these messages fail. The reason points to Administration, Integrations.',
          zoom: 1.1,
        },
      ],
    },
  ],
  recap: [
    'A template holds one message’s words, with placeholders. Keep every placeholder, and keep SMS text as approved under its DLT id.',
    'The delivery log lists every message, with a masked number, a status and a reason. It never shows the message text.',
    'Failed means the message was not sent. Read the reason, and check Integrations.',
  ],
  check: [
    {
      q: 'You edit an SMS template’s words. What must you keep?',
      a: 'Keep every placeholder in double braces. On a live server, the text must also match what was approved under the DLT template id.',
    },
    {
      q: 'A patient did not get a message. Where do you look, and what does Failed mean?',
      a: 'Open the Delivery log and search the message key. Failed means the message was not sent: the provider refused it, or could not be reached.',
    },
  ],
};
