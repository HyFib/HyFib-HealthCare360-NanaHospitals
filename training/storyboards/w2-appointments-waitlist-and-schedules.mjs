// Wave 2 (front office), part two of appointments: the waitlist and the doctors' schedules. Recorded as the front
// office executive (Anitha Krishnan) at 11:10 am on 19 November 2026, after w2-appointments-booking.

const nav = { role: 'navigation', name: 'Main navigation' };
const bookFromList = { role: 'dialog', name: /^Book for Priya Menon/ };
const addWaitlist = { role: 'dialog', name: /^Add to waitlist/ };
const leaveDrawer = { role: 'dialog', name: /^Leave, blocked time or extra session/ };
const booked = { role: 'dialog', name: 'Appointment booked' };

export default {
  id: 'w2-appointments-waitlist-and-schedules',
  title: 'Appointments: the waitlist and doctors’ schedules',
  role: 'FrontOffice',
  roleLabel: 'Front office',
  user: 'frontoffice',
  wave: 2,
  alsoFor: ['CrmExecutive'],
  audience: 'For front office executives and CRM executives who keep the waitlist and the doctors’ schedules at Nana Hospitals.',
  intro:
    'When a doctor’s days are full, the patient waits for a slot to open. This video shows the waitlist, and the doctors’ schedules that make the slots.',
  objectives: [
    'Put a patient on the waitlist, and book the slot that is offered when one opens.',
    'Read a doctor’s weekly schedule, and add a leave so that nobody is booked in it.',
  ],
  modules: ['scheduling'],
  covers: ['/scheduling/waitlist', '/scheduling/schedules'],
  setup: async ({ api }) => {
    // Earlier this morning: Priya Menon asked to be put on Dr. Arjun Mehta's waitlist for the next fortnight. Ravi Kumar,
    // booked at 12:15 pm, then phoned to cancel, so that slot was offered to her.
    const desk = await api('frontoffice');
    const schedules = await desk.get('/api/v1/scheduling/schedules');
    const mehta = (schedules.items ?? schedules).find((s) => /Arjun Mehta/.test(s.practitionerName)).practitionerId;
    const patient = async (name) => {
      const found = await desk.get(`/api/v1/patients?search=${encodeURIComponent(name)}&pageSize=5`);
      return (found.items ?? found).find((p) => p.fullName === name).id;
    };
    const ravi = await desk.post('/api/v1/scheduling/appointments', {
      patientId: await patient('Ravi Kumar'),
      practitionerId: mehta,
      startsAt: '2026-11-19T12:15:00+05:30',
      channel: 'Phone',
      visitType: 'New',
      isTelehealth: false,
      reason: 'Fever for two days',
      notes: null,
      overbook: false,
      notifyPatient: false,
      waitlistEntryId: null,
    });
    await desk.post('/api/v1/scheduling/waitlist', {
      patientId: await patient('Priya Menon'),
      practitionerId: mehta,
      preferredFrom: '2026-11-19',
      preferredTo: '2026-12-02',
      preferredSession: 'Any',
      isTelehealth: false,
      channel: 'Phone',
      notes: null,
    });
    await desk.post(`/api/v1/scheduling/appointments/${ravi.id}/cancel`, {
      reasonCode: 'PatientRequest',
      reason: 'Patient phoned: cannot come today',
      notifyPatient: false,
    });
  },
  scenes: [
    {
      title: 'The waitlist',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Appointments' },
          say: 'Open Appointments from the menu.',
        },
        {
          nav: 'Waitlist',
          say: 'Then choose Waitlist.',
          after:
            'Priya Menon waits for Dr. Arjun Mehta. A booking of his was cancelled, so its slot is offered to her: the status says Slot offered.',
          wait: { role: 'row', name: /Priya Menon.*Slot offered/ },
        },
        {
          click: { role: 'button', name: 'Add to waitlist' },
          say: 'When a patient wants a doctor and no slot suits, add the patient here. Click Add to waitlist.',
          wait: addWaitlist,
        },
        {
          fill: [{ within: addWaitlist, label: 'Patient' }, 'Senthil'],
          say: 'Find the patient. Senthil Kumar wants Dr. Arjun Mehta.',
          wait: { role: 'option', name: /Senthil Kumar/ },
        },
        {
          click: { role: 'option', name: /Senthil Kumar/ },
          say: 'Choose him.',
        },
        {
          select: [{ within: addWaitlist, label: 'Doctor' }, 'Dr. Arjun Mehta'],
          native: true,
          say: 'Choose the doctor. The dates and the preferred time are set, and you can change them.',
          zoom: 1.2,
        },
        {
          click: { within: addWaitlist, role: 'button', name: 'Add to waitlist' },
          say: 'Click Add to waitlist. HC360 offers him the first matching slot that opens. It never books for him.',
          after: 'Senthil Kumar is on the list, with the status Waiting.',
          wait: { role: 'row', name: /Senthil Kumar.*Waiting/ },
        },
        {
          click: { role: 'row', name: /Priya Menon/ },
          say: 'Priya Menon agrees to the slot. Open her row to book it.',
          wait: bookFromList,
        },
        {
          click: { within: bookFromList, role: 'button', name: /^Book .*12:15 pm/ },
          say: 'The offered time is already chosen. Click the Book button.',
          after: 'The appointment is booked at 12:15 pm.',
          wait: booked,
        },
        {
          click: { within: booked, role: 'button', name: 'Done' },
          say: 'Then click Done.',
        },
      ],
    },
    {
      title: 'Doctors’ schedules',
      steps: [
        {
          nav: 'Doctor schedules',
          say: 'Slots come from the doctors’ schedules. Open Doctor schedules.',
          after: 'Each doctor’s week shows the sessions: the hours, the number of slots and the room.',
          wait: { role: 'button', name: /^Dr\. Arjun Mehta, Monday 9:00 am to 1:00 pm/ },
        },
        {
          show: { role: 'button', name: /^Dr\. Arjun Mehta, Thursday 9:00 am to 1:00 pm/ },
          say: 'This session is Thursday, 9:00 am to 1:00 pm: sixteen slots of 15 minutes, in room OPD-01. A change never moves a booked patient.',
        },
        {
          click: { role: 'button', name: 'Add leave or block' },
          say: 'Dr. Meera Pillai is away today. Click Add leave or block.',
          wait: leaveDrawer,
        },
        {
          select: [{ within: leaveDrawer, label: 'Doctor' }, 'Dr. Meera Pillai'],
          native: true,
          say: 'Choose the doctor. The dates are today, and the leave is for the whole day.',
        },
        {
          fill: [{ within: leaveDrawer, label: 'Reason' }, 'Conference in Chennai'],
          say: 'Write the reason.',
          zoom: 1.2,
        },
        {
          click: { within: leaveDrawer, role: 'button', name: 'Add' },
          say: 'Click Add. No one can be booked in a leave. If patients are already booked, HC360 lists them so that the desk can move them.',
          after: 'The leave is in the list, for Dr. Meera Pillai.',
          wait: { role: 'row', name: /Meera Pillai.*Leave.*Conference in Chennai/ },
        },
      ],
    },
  ],
  recap: [
    'Add a patient to the waitlist when no slot suits. HC360 offers a freed slot, and the desk books it.',
    'Slots come from the doctors’ weekly sessions.',
    'Add a leave, and no one can be booked in it. Move the patients already booked.',
  ],
  check: [
    {
      q: 'The waitlist shows Slot offered for a patient. Does HC360 book the slot?',
      a: 'No. The desk books it when the patient agrees.',
    },
    {
      q: 'A doctor is away tomorrow. What do you add on the Doctor schedules screen?',
      a: 'A leave for the doctor. No one can then be booked in it, and patients already booked are listed to be moved.',
    },
  ],
};
