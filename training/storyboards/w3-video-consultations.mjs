// Wave 3, the doctor's video consultation (teleconsultation) screen. Recorded as Dr. Arjun Mehta at 11:10 am.
// The training server has no video service and no camera: the call itself is not shown, only what the screen says.
// Setup makes one follow-up video consultation for Lakshmi Narayanan at 11:30 am (the doctor may create one: the
// permission telehealth.sessions.manage). The seed's own sessions are Priya Menon (tomorrow, Dr. Kavya Nair) and
// Sunita Devi (today, cancelled).

const nav = { role: 'navigation', name: 'Main navigation' };
const row = (name) => ({ role: 'row', name });

export default {
  id: 'w3-video-consultations',
  title: 'Video consultations: start, consult and close a tele-visit',
  role: 'Doctor',
  roleLabel: 'Doctor',
  user: 'doctor',
  wave: 3,
  audience: 'For the consultants and residents of Nana Hospitals who see patients by video.',
  intro:
    'Some patients see you by video. A video consultation is booked like any appointment, and it reaches you on one screen. Here you record the patient’s consent, start the consultation, and write the note and prescription afterwards.',
  objectives: [
    'Find your video consultations and read their status.',
    'Open a consultation, and record the patient’s consent before the call.',
    'Start the consultation, end it, and write the note and prescription against its visit.',
  ],
  modules: ['virtualcare'],
  covers: ['/telehealth'],
  setup: async ({ api }) => {
    const doctor = await api('doctor');
    const frontOffice = await api('frontoffice');
    const found = await frontOffice.get('/api/v1/patients?search=Lakshmi%20Narayanan&pageSize=5');
    const patient = (found.items ?? found).find((p) => p.fullName.includes('Lakshmi'));
    const practitionerId = doctor.me.practitionerId ?? (await doctor.get('/api/v1/auth/me')).practitionerId;
    await doctor.post('/api/v1/telehealth/sessions', {
      appointmentId: null,
      patientId: patient.id,
      practitionerId,
      scheduledStartAt: '2026-11-19T11:30:00+05:30',
      durationMinutes: 15,
      sendLink: false,
    });
  },
  scenes: [
    {
      title: 'Find your video consultations',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Virtual care' },
          say: 'Open Virtual care from the menu.',
        },
        {
          nav: 'Video consultations',
          say: 'Then choose Video consultations.',
          after: 'Today’s list shows Lakshmi Narayanan at 11:30 am, with Dr. Arjun Mehta. Her status is Scheduled.',
          wait: { role: 'row', name: /Lakshmi Narayanan/ },
          result: { role: 'row', name: /Lakshmi Narayanan/ },
        },
        {
          show: { role: 'table', name: 'Video consultations' },
          say: 'A video consultation booked as an appointment appears here by itself. Each row shows the time, the patient, the doctor and the status.',
        },
        {
          click: { role: 'tab', name: 'Next 7 days' },
          say: 'Open Next 7 days to see the coming consultations.',
          wait: { role: 'tab', name: 'Next 7 days', selected: true },
        },
        {
          click: { role: 'switch', name: 'Only my consultations' },
          say: 'The list shows only your consultations. Switch that off to see every doctor’s.',
          after: 'Priya Menon is booked tomorrow at 10:00 am with Dr. Kavya Nair. Sunita Devi’s consultation today is Cancelled.',
          wait: { role: 'row', name: /Priya Menon/ },
          result: { role: 'row', name: /Priya Menon/ },
        },
        {
          click: { role: 'tab', name: 'Today' },
          say: 'Return to Today.',
          wait: { role: 'row', name: /Sunita Devi/ },
        },
      ],
    },
    {
      title: 'Open the consultation and record consent',
      steps: [
        {
          click: { within: row(/Lakshmi Narayanan/), role: 'button', name: 'Join' },
          say: 'Lakshmi Narayanan is booked for 11:30 am. Click Join to open her consultation.',
          after: 'The screen waits for Lakshmi Narayanan to join. It says the patient joins from the link or the patient portal.',
          wait: { text: 'Waiting for Lakshmi Narayanan to join' },
          result: { role: 'region', name: 'Video consultation' },
        },
        {
          show: { role: 'region', name: /^Patient Lakshmi Narayanan/ },
          say: 'Check the patient’s name and UHID first. The chart and the patient profile open from this bar.',
          zoom: 1.3,
        },
        {
          show: { role: 'group', name: 'Camera and microphone' },
          say: 'This training workstation has no camera. The screen says so, and that you can still see and hear the patient and use chat.',
        },
        {
          show: { role: 'group', name: 'No consent to a video consultation' },
          say: 'The patient has not consented to be seen by video. Record their consent before you admit them.',
        },
        {
          click: { role: 'button', name: 'Record consent' },
          say: 'Click Record consent.',
          wait: { role: 'dialog', name: 'Consent to a video consultation' },
        },
        {
          fill: [{ label: 'What the patient was told and agreed to' }, 'Told that the consultation is by video and what it covers. Patient agreed by voice.'],
          say: 'Write what the patient was told and agreed to.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'The patient agrees' },
          say: 'Click The patient agrees.',
          after: 'The warning that the patient has not consented is gone.',
          // Proof of the result: the warning leaves the screen (the confirmation toast is too brief to wait for).
          after_do: async ({ page }) => {
            await page.getByText('No consent to a video consultation', { exact: true }).first().waitFor({ state: 'hidden', timeout: 15000 });
          },
          wait: { text: 'Waiting for Lakshmi Narayanan to join' },
        },
      ],
    },
    {
      title: 'Start, end and write the note',
      steps: [
        {
          click: { role: 'tab', name: 'Details' },
          say: 'Open the Details tab.',
          wait: { text: 'Created when the consultation starts' },
        },
        {
          click: { role: 'button', name: 'Start consultation' },
          say: 'Click Start consultation.',
          wait: { text: 'Created: write notes and the prescription against it' },
        },
        {
          show: { role: 'button', name: 'End consultation' },
          say: 'The visit is created. Click End consultation when the call is over.',
        },
        {
          click: { role: 'button', name: 'End consultation' },
          say: 'Click End consultation.',
          wait: { text: 'End the consultation?' },
        },
        {
          click: { css: 'div[role="dialog"] button[type="submit"], [role="alertdialog"] button[type="submit"], [role="dialog"] button[type="submit"]' },
          say: 'Confirm. The call closes for everyone and the link stops working.',
          wait: { text: 'Chat transcript' },
        },
        {
          click: { role: 'link', name: 'Notes and prescription' },
          // The link opens a new browser tab; the recording stays in this one.
          before: async ({ page }) => {
            await page.evaluate(() => document.querySelectorAll('a[target="_blank"]').forEach((a) => a.removeAttribute('target')));
          },
          say: 'Click Notes and prescription.',
          wait: { role: 'tab', name: /Encounters/ },
        },
        {
          click: { role: 'button', name: 'Start encounter' },
          say: 'Click Start encounter.',
          wait: { text: 'Chief complaint' },
        },
        {
          select: [{ label: 'Type' }, 'Teleconsultation'],
          native: true,
          say: 'Choose the type Teleconsultation.',
        },
        {
          click: { role: 'button', name: 'Start' },
          say: 'Click Start.',
          wait: { role: 'heading', name: 'Complaint and history' },
        },
        {
          fill: [{ label: 'Chief complaint' }, 'Follow-up call: knee pain, asks about her medicines.'],
          say: 'The note opens as a Teleconsultation. Write the chief complaint as in any consultation.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: /^Prescription/ },
          say: 'Open the Prescription section.',
          wait: { role: 'heading', name: /Prescription/ },
        },
        {
          show: { role: 'button', name: 'Check safety' },
          say: 'The safety check works as in the clinic. By video, HC360 also refuses to sign a prescription for a Schedule X or narcotic medicine, and names each medicine it refuses.',
        },
      ],
    },
  ],
  recap: [
    'A booked video consultation appears on the Video consultations screen. Open it with Join.',
    'Record the patient’s consent before you admit them. Start the consultation to create its visit.',
    'End the consultation, then write the note and prescription against the visit.',
  ],
  check: [
    {
      q: 'The screen says the patient has not consented to be seen by video. What do you do before you admit the patient?',
      a: 'Record their consent, with what they were told and agreed to.',
    },
    {
      q: 'The call is over. How do you write the note and the prescription?',
      a: 'End the consultation, then open Notes and prescription and start an encounter of the type Teleconsultation.',
    },
  ],
};
