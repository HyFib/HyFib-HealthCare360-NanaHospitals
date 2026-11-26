// Wave 2 (front office), part one of appointments: the day's list, booking a patient into a free slot, finding the
// booking on the calendar, moving it and cancelling another. Recorded as the front office executive (Anitha Krishnan)
// at 11:10 am on 19 November 2026. The front office's first video (w2-front-office) has been watched: registering a
// patient and the queue are not repeated. The waitlist and the doctors' schedules are in the next video.

const nav = { role: 'navigation', name: 'Main navigation' };
const summary = { role: 'complementary', name: 'Booking summary' };
const drawer = { role: 'dialog', name: /^Appointment / };
const reschedule = { role: 'dialog', name: /^Reschedule appointment/ };
// The Cancel window is an alert dialog.
const cancelDialog = { role: 'alertdialog', name: /^Cancel this appointment/ };
const booked = { role: 'dialog', name: 'Appointment booked' };
const moved = { role: 'dialog', name: 'Appointment moved' };
// The side panel is left hidden from screen readers after a window over it closes (a known defect): its Close button
// is found by css where a window has closed before.
const closePanel = { css: 'button[aria-label="Close"]' };

export default {
  id: 'w2-appointments-booking',
  title: 'Appointments: book, find, move and cancel',
  role: 'FrontOffice',
  roleLabel: 'Front office',
  user: 'frontoffice',
  wave: 2,
  alsoFor: ['CrmExecutive'],
  audience: 'For front office executives and CRM executives who book and change appointments at Nana Hospitals.',
  intro:
    'Patients phone, send a message or come to the desk for an appointment. This video shows how to read the day’s list, book a slot, and move or cancel a booking.',
  objectives: [
    'Read the day’s appointments and book a patient in a free slot.',
    'Find a booking on the calendar and move it to another time.',
    'Cancel a booking, with the reason HC360 asks for.',
  ],
  modules: ['scheduling'],
  covers: ['/scheduling', '/scheduling/book', '/scheduling/calendar'],
  setup: async ({ api }) => {
    // Made earlier this morning by the front desk: Ravi Kumar was booked by phone with Dr. Arjun Mehta at 12:15 pm.
    const desk = await api('frontoffice');
    const schedules = await desk.get('/api/v1/scheduling/schedules');
    const mehta = (schedules.items ?? schedules).find((s) => /Arjun Mehta/.test(s.practitionerName)).practitionerId;
    const found = await desk.get(`/api/v1/patients?search=${encodeURIComponent('Ravi Kumar')}&pageSize=5`);
    const ravi = (found.items ?? found).find((p) => p.fullName === 'Ravi Kumar').id;
    await desk.post('/api/v1/scheduling/appointments', {
      patientId: ravi,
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
  },
  scenes: [
    {
      title: 'The day’s appointments',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Appointments' },
          say: 'Open Appointments from the menu.',
        },
        {
          nav: "Today's appointments",
          say: "Then choose Today's appointments.",
          after: 'The list shows each appointment of the day: the time, patient, doctor, fee and status.',
          wait: { role: 'table', name: /^Appointments on / },
        },
        {
          show: { role: 'group', name: 'Filter by status' },
          say: 'These buttons filter the list by status. A row marked Rescheduled is the old time of a booking that was moved.',
        },
      ],
    },
    {
      title: 'Book an appointment',
      steps: [
        {
          nav: 'Book appointment',
          say: 'A patient phones for an appointment. Choose Book appointment.',
          wait: { role: 'heading', name: 'Book appointment', level: 1 },
        },
        {
          fill: [{ label: 'Patient' }, 'Ananya'],
          say: 'Type her name. The UHID or the mobile number also work.',
          wait: { role: 'option', name: /Ananya Reddy/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Ananya Reddy/ },
          say: 'Check her UHID and age, then choose her.',
          after: 'The summary shows her name and UHID.',
          wait: { within: summary, text: /Ananya Reddy \(NH26000008\)/ },
        },
        {
          select: [{ label: 'Department' }, 'General Medicine'],
          native: true,
          say: 'Choose the department.',
          after: 'Dr. Arjun Mehta is the doctor of General Medicine, so HC360 chooses him.',
          wait: { within: summary, text: /Dr\. Arjun Mehta/ },
        },
        {
          click: { role: 'button', name: /^12:30 pm/ },
          say: 'Choose a free time. Each button is one slot. Slots that are full are marked.',
          after: 'The summary shows the day and the time.',
          wait: { within: summary, text: /12:30 pm/ },
        },
        {
          click: { within: summary, role: 'button', name: 'Book appointment' },
          say: 'Click Book appointment, or press Control Enter.',
          after: 'The window shows the time, the room and the appointment number. Print the slip for the patient.',
          wait: booked,
        },
        {
          click: { within: booked, role: 'button', name: 'Done' },
          say: 'Then click Done.',
          after: 'HC360 opens the new appointment, with its status and the fee.',
          wait: { role: 'dialog', name: /^Appointment [A-Z]/ },
        },
      ],
    },
    {
      title: 'Find a booking, move it, cancel another',
      steps: [
        {
          click: { within: drawer, role: 'button', name: 'Close' },
          say: 'Close the appointment.',
        },
        {
          nav: 'Calendar',
          say: 'Open Calendar to see the doctor’s whole day.',
          wait: { role: 'heading', name: 'Appointment calendar' },
        },
        {
          select: [{ label: 'Department' }, 'General Medicine'],
          native: true,
          say: 'Choose the department.',
          after: 'The calendar shows the doctor’s slots, with each booking in its slot.',
          wait: { role: 'button', name: /^Joseph Mathew, 11:30 am/ },
        },
        {
          click: { role: 'button', name: /^Joseph Mathew, 11:30 am/ },
          say: 'Joseph Mathew phones. He cannot come at his booked time. Click his booking.',
          wait: { role: 'button', name: 'Reschedule' },
        },
        {
          click: { role: 'button', name: 'Reschedule' },
          say: 'Click Reschedule.',
          wait: reschedule,
        },
        {
          click: { within: reschedule, role: 'button', name: /^12:00 pm/ },
          say: 'Choose the new slot.',
          after: 'The button now says Move to Thursday, 19 November 12:00 pm.',
          wait: { within: reschedule, role: 'button', name: /^Move to .*12:00 pm/ },
        },
        {
          click: { within: reschedule, role: 'button', name: /^Move to / },
          say: 'Click Move. HC360 keeps the old time as Rescheduled, and sends the new time to the patient.',
          after: 'The window shows the new time and a new appointment number.',
          wait: moved,
        },
        {
          click: { within: moved, role: 'button', name: 'Done' },
          say: 'Click Done.',
          after: 'The old booking stays on record, marked Rescheduled, with a link to the new one.',
          wait: { text: 'This booking was moved to a new time.', exact: false },
        },
        {
          click: closePanel,
          say: 'Close the appointment.',
          after: 'Joseph Mathew now stands at 12:00 pm.',
          wait: { role: 'button', name: /^Joseph Mathew, 12:00 pm/ },
        },
        {
          click: { role: 'button', name: /^Ravi Kumar, 12:15 pm/ },
          say: 'Now Ravi Kumar phones to cancel. Click his booking.',
          wait: { role: 'button', name: 'Cancel', exact: true },
        },
        {
          click: { role: 'button', name: 'Cancel', exact: true },
          say: 'Click Cancel.',
          after: 'HC360 asks for the reason. Patient’s request is chosen: change it if the hospital or the doctor cancels.',
          wait: cancelDialog,
          result: { within: cancelDialog, label: 'Reason' },
        },
        {
          click: { within: cancelDialog, role: 'button', name: 'Cancel appointment' },
          say: 'Click Cancel appointment.',
          after: 'The appointment is marked Cancelled. HC360 offers the freed slot to patients on the waitlist.',
          wait: { text: 'Cancelled', exact: true },
        },
      ],
    },
  ],
  recap: [
    'Find the patient by name, UHID or mobile number, and check the UHID before you book.',
    'Reschedule moves a booking and keeps the old time on record.',
    'Cancel asks for a reason, and the freed slot is offered to the waitlist.',
  ],
  check: [
    {
      q: 'A patient phones to change the time of a booking. What do you do?',
      a: 'Find the booking, click Reschedule and choose the new slot. HC360 keeps the old time as Rescheduled.',
    },
    {
      q: 'You cancel a booking. What does HC360 ask you for?',
      a: 'A reason for the cancellation. The freed slot is then offered to patients on the waitlist.',
    },
  ],
};
