// Wave 5 (in-patient services): the OT coordinator's other two screens. The theatres register (what a theatre's record
// holds, and taking a theatre out of use so that it takes no new bookings) and the implant trace (every patient who
// received an implant from a recalled lot, or one device by serial number). Recorded as Jayanthi Kannan at 11:10 am.
// The morning has no implants yet, so the setup records three: two patients from one lot and one from another.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w5-ot-theatres-and-implants',
  title: 'Operation theatre: theatres and implant trace',
  role: 'OtCoordinator',
  roleLabel: 'OT coordinator',
  user: 'theatre',
  wave: 5,
  audience: 'For the operation theatre coordinators and OT in-charges of Nana Hospitals.',
  intro:
    'This video shows two more screens of the operation theatre. The Theatres screen holds each theatre’s record. The Implant trace finds every patient who received an implant, when a manufacturer recalls a lot.',
  objectives: [
    'Read a theatre’s record and take a theatre out of use, and back into use.',
    'Find every patient who received an implant from a recalled lot.',
    'Find one device by its serial number, and open the surgery it was used in.',
  ],
  modules: ['ot'],
  covers: ['/ot/theatres', '/ot/implants'],
  setup: async ({ api }) => {
    // Made earlier by the theatre team: three minor orthopaedic cases in OT-2 this afternoon, each with a bone screw
    // recorded from the pack label. Two patients had screws from lot BS-2611-B; one had a screw from lot BS-2610-A.
    const ot = await api('theatre');
    const theatres = await ot.get('/api/v1/ot/theatres');
    const ot2 = (theatres.items ?? theatres).find((t) => t.code === 'OT-2').id;
    const surgeons = await ot.get(`/api/v1/masters/lookups/practitioners?search=${encodeURIComponent('Meera')}`);
    const surgeon = (surgeons.items ?? surgeons).find((p) => /Meera Pillai/.test(p.name)).id;
    const cases = [
      { patient: 'Ravi Kumar', at: '13:00', end: '13:45', lot: 'BS-2611-B', serial: 'SN-710031' },
      { patient: 'Vimala Raghavan', at: '14:00', end: '14:45', lot: 'BS-2611-B', serial: 'SN-710032' },
      { patient: 'Fatima Begum', at: '15:00', end: '15:45', lot: 'BS-2610-A', serial: 'SN-698407' },
    ];
    for (const c of cases) {
      const found = await ot.get(`/api/v1/patients?search=${encodeURIComponent(c.patient)}&pageSize=5`);
      const patientId = (found.items ?? found).find((p) => p.fullName === c.patient).id;
      const created = await ot.post('/api/v1/ot/bookings', {
        patientId,
        admissionId: null,
        visitId: null,
        procedureServiceItemId: null,
        procedureCode: null,
        procedureName: 'Fixation of fracture with bone screw',
        laterality: 'NotApplicable',
        diagnosis: 'Fracture of the forearm',
        surgeonId: surgeon,
        assistantIds: [],
        anaesthetistId: null,
        anaesthesiaType: 'Local',
        priority: 'Elective',
        preferredDate: '2026-11-19',
        theatreId: ot2,
        scheduledStart: `2026-11-19T${c.at}:00+05:30`,
        scheduledEnd: `2026-11-19T${c.end}:00+05:30`,
        notes: null,
      });
      await ot.post(`/api/v1/ot/bookings/${created.id}/receive`);
      await ot.post(`/api/v1/ot/bookings/${created.id}/materials`, {
        kind: 'Implant',
        supplyItemId: null,
        itemName: 'Cortical bone screw 4.5 mm',
        manufacturer: 'Kovai Ortho Devices',
        lotNumber: c.lot,
        serialNumber: c.serial,
        expiryDate: '2028-06-30',
        quantity: 1,
        unitPrice: 1200,
        brand: 'KO Screw',
        specification: '4.5 mm, stainless steel',
        mrp: 1500,
        ceilingPrice: null,
      });
    }
  },
  scenes: [
    {
      title: 'The theatres',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Operation theatre' },
          say: 'Open Operation theatre from the menu.',
        },
        {
          nav: 'Theatres',
          say: 'Then choose Theatres.',
          after: 'The list shows each theatre with its code, name, type, equipment and status.',
          wait: { role: 'heading', name: 'Operation theatres', level: 1 },
        },
        {
          show: { role: 'table', name: 'Operation theatres' },
          say: 'These are the rooms that take bookings. The type and the major equipment help you choose a theatre. The Order column sets the order on the OT board.',
          zoom: 1.1,
        },
        {
          click: { role: 'row', name: /^OT-3/ },
          say: 'Click a theatre to open its record. Open OT-3.',
          after: 'The record holds the code, name, type, location, major equipment and the order on the board.',
          wait: { role: 'button', name: 'Save' },
        },
        {
          show: { role: 'switch', name: /^Takes new bookings/ },
          say: 'One switch matters most: Takes new bookings. A theatre that is out of use keeps its history, but cannot be booked.',
          zoom: 1.3,
        },
        {
          click: { role: 'switch', name: /^Takes new bookings/ },
          say: 'OT-3 is taken out of use for cleaning. Switch Takes new bookings off.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'OT-3 now shows Inactive in the Status column.',
          wait: { role: 'row', name: /^OT-3.*Inactive/ },
        },
        {
          nav: 'OT calendar',
          say: 'Open the OT calendar to see what that does.',
          after: 'The calendar lists the theatres that take bookings. OT-3 is no longer one of them.',
          wait: { role: 'group', name: /^OT-2/ },
          zoom: 1.2,
        },
        {
          nav: 'Theatres',
          say: 'When the theatre is ready again, go back to Theatres.',
          wait: { role: 'row', name: /^OT-3.*Inactive/ },
        },
        {
          click: { role: 'row', name: /^OT-3/ },
          say: 'Open OT-3.',
          wait: { role: 'button', name: 'Save' },
        },
        {
          click: { role: 'switch', name: /^Takes new bookings/ },
          say: 'Switch Takes new bookings on again.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'OT-3 shows Active again, and takes bookings.',
          wait: { role: 'row', name: /^OT-3.*Active/ },
        },
      ],
    },
    {
      title: 'Trace an implant lot',
      steps: [
        {
          nav: 'Implant trace',
          say: 'Now a manufacturer sends a recall notice for a lot of bone screws. Open Implant trace.',
          after: 'Every search here is recorded in the audit log with your name, because the results identify patients.',
          wait: { role: 'heading', name: 'Implant trace', level: 1 },
        },
        {
          show: { role: 'textbox', name: 'Lot / batch number' },
          say: 'Each implant is recorded against the patient and the surgery, with the lot or the serial number from its pack label. That record is what you search.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Lot / batch number' }, 'BS-2611-B'],
          say: 'Type the lot number from the recall notice, exactly as it is written.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Trace' },
          say: 'Click Trace.',
          after: 'Two patients received a screw from this lot: Ravi Kumar and Vimala Raghavan.',
          wait: { role: 'row', name: /Vimala Raghavan/ },
          expect: { role: 'row', name: /Ravi Kumar/ },
        },
        {
          show: { role: 'table', name: 'Patients who received the implant' },
          say: 'Each row gives the patient and the UHID, the mobile number with its middle digits hidden, the implant, its lot, the surgery number and the date.',
          zoom: 1.1,
        },
        {
          fill: [{ label: 'Lot / batch number' }, 'BS-2611'],
          say: 'HC360 matches the number exactly. Type only a part of the lot number.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Trace' },
          say: 'Click Trace.',
          after: 'No patient is found. A part of a number finds nothing, so check the number on the notice.',
          wait: { text: 'No patient received this implant' },
        },
      ],
    },
    {
      title: 'Trace one device',
      steps: [
        {
          fill: [{ label: 'Lot / batch number' }, ''],
          say: 'To find one device, search by its serial number. First clear the lot.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Serial number' }, 'SN-698407'],
          say: 'Then type the serial number.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Trace' },
          say: 'Click Trace.',
          after: 'One patient received this device: Fatima Begum, with a screw from lot BS-2610-A.',
          wait: { role: 'row', name: /Fatima Begum/ },
        },
        {
          click: { role: 'row', name: /Fatima Begum/ },
          say: 'Click the row to open the surgery.',
          after: 'The surgery opens, with its booking number.',
          wait: { role: 'heading', name: 'Fixation of fracture with bone screw', level: 1 },
        },
        {
          click: { role: 'tab', name: 'Implants and consumables' },
          say: 'Open the tab Implants and consumables.',
          wait: { role: 'table', name: 'Implants and consumables' },
        },
        {
          show: { role: 'table', name: 'Implants and consumables' },
          say: 'The implants of the surgery are listed here, with the lot from the pack label, the expiry and the price. This is where an implant is recorded.',
          zoom: 1.2,
        },
      ],
    },
  ],
  recap: [
    'The Theatres screen holds each theatre’s code, type, location and major equipment. Switch Takes new bookings off to take a theatre out of use. Its history stays.',
    'Each implant is recorded with its lot or serial number against the patient and the surgery.',
    'In the Implant trace, enter the lot or serial number exactly as on the recall notice. Every search is audited, and each row opens its surgery.',
  ],
  check: [
    {
      q: 'What does switching off Takes new bookings do to a theatre?',
      a: 'The theatre keeps its history, but it cannot be booked.',
    },
    {
      q: 'Why does a search in the Implant trace need care?',
      a: 'The results identify patients, so every search is recorded in the audit log with your name. The number must match exactly.',
    },
  ],
};
