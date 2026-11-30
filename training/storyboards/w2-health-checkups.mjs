// Wave 2 (front office): the health check-up desk. What a package holds and costs, booking a check-up for a person on a
// day, following the day's check-ups on the overview, and a company's batch. Recorded as the front office executive
// (Anitha Krishnan) at 11:10 am on 19 November 2026.

const nav = { role: 'navigation', name: 'Main navigation' };
const checkIn = { role: 'dialog', name: 'Check in for the health check-up' };
const drawer = { role: 'dialog', name: 'New corporate batch' };

export default {
  id: 'w2-health-checkups',
  title: 'Health check-ups: packages, bookings and corporate batches',
  role: 'FrontOffice',
  roleLabel: 'Front office',
  user: 'frontoffice',
  wave: 2,
  audience: 'For front office executives who book and receive health check-ups at Nana Hospitals.',
  intro:
    'A health check-up is a package of tests and consultations, sold at one price. This video shows what a package holds, how to book a check-up for a patient, how to follow the day, and how to book a company’s employees together.',
  objectives: [
    'Read a health package: what it holds and what it costs.',
    'Book a check-up for a patient on a day, and check the patient in.',
    'Follow the day’s check-ups on the overview.',
    'Book a company’s employees as one corporate batch.',
  ],
  modules: ['health-checkups'],
  covers: ['/health-checkups', '/health-checkups/book', '/health-checkups/packages', '/health-checkups/corporate'],
  setup: async ({ api }) => {
    // A company that sends its employees: a corporate payer, put in use by a second person (the hospital administrator).
    const insurance = await api('insurance');
    const payer = await insurance.post('/api/v1/insurance/payers', {
      code: 'CVTEX',
      name: 'Cumbum Valley Textiles Ltd',
      category: 'Corporate',
      contactPerson: 'S. Ramesh',
      phone: '9000003001',
      email: null,
      address: null,
      gstin: null,
      tariffPlanId: null,
      creditDays: 30,
      defaultCoPayPercent: 0,
      portalUrl: null,
      isActive: true,
      notes: null,
      version: null,
      reason: 'Company tie-up for staff health check-ups.',
    });
    await insurance.post('/api/v1/auth/logout');
    const admin = await api('hospitaladmin');
    const approvalId = payer.pendingTerms.approvalId;
    const request = await admin.get(`/api/v1/approvals/${approvalId}`);
    await admin.post(`/api/v1/approvals/${approvalId}/approve`, { note: null, version: request.version });
    await admin.post('/api/v1/auth/logout');

    // Two check-ups already on today's list: Joseph Mathew is booked and has not arrived; Meenakshi Sundaram arrived
    // and has finished her first two stations.
    const desk = await api('frontoffice');
    const packages = await desk.get('/api/v1/health-checkups/packages');
    const pkg = (code) => packages.find((p) => p.code === code);
    const patient = async (name) => {
      const found = await desk.get(`/api/v1/patients?search=${encodeURIComponent(name)}&pageSize=5`);
      return (found.items ?? found)[0];
    };
    const book = (p, code) =>
      desk.post('/api/v1/health-checkups/bookings', {
        patientId: p.id,
        packageId: pkg(code).id,
        scheduledDate: '2026-11-19',
        visitId: null,
        notes: null,
      });
    await book(await patient('Joseph Mathew'), 'HC-SENIOR');
    const booked = await book(await patient('Meenakshi Sundaram'), 'HC-WOMEN');
    let current = await desk.post(`/api/v1/health-checkups/bookings/${booked.id}/check-in`, { visitId: null });
    for (const stop of current.itinerary.toSorted((a, b) => a.sequence - b.sequence).slice(0, 2)) {
      current = await desk.post(`/api/v1/health-checkups/bookings/${booked.id}/itinerary/${stop.id}/complete`, { notes: null });
    }
    await desk.post('/api/v1/auth/logout');
  },
  scenes: [
    {
      title: 'The packages',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Health check-ups' },
          say: 'A health check-up is a package of tests and consultations. Open Health check-ups from the menu.',
        },
        {
          nav: 'Packages',
          say: 'Then open Packages.',
          after: 'The patient pays the package price once. The tests are not charged separately.',
          wait: { role: 'heading', name: 'Health packages' },
        },
        {
          show: { role: 'table', name: 'Health packages' },
          say: 'Each row is a package: who it is for, how many items it includes, and its price. The Executive Health Checkup, HC-EXEC, costs ₹4,999.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /Executive Health Checkup/ },
          say: 'Open the Executive Health Checkup to see what it holds.',
          wait: { role: 'heading', name: 'Executive Health Checkup' },
        },
        {
          show: { role: 'table', name: 'Package lines' },
          say: 'Each line is a test or a consultation, and becomes a station on the check-up day. The price in use is ₹4,999. A new price waits for a second person, who may approve prices.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Book a check-up',
      steps: [
        {
          nav: 'Book check-up',
          say: 'Rajendran Pillai wants an executive check-up tomorrow. Open Book check-up.',
          wait: { role: 'heading', name: 'Book health check-up' },
        },
        {
          fill: [{ label: 'Patient' }, 'Rajendran'],
          say: 'Search for the patient by UHID, mobile number or name. The patient must be registered first.',
          wait: { role: 'option', name: /Rajendran Pillai/ },
        },
        {
          click: { role: 'option', name: /Rajendran Pillai/ },
          say: 'Choose Rajendran Pillai.',
        },
        {
          click: { role: 'radio', name: /^Executive Health Checkup/ },
          say: 'Choose the package.',
          after: 'The summary shows the patient, the package and its price.',
          wait: { text: '₹4,999.00' },
          result: { role: 'heading', name: 'Summary' },
        },
        {
          show: { role: 'switch', name: /The patient is here now/ },
          say: 'If the patient is here now, this switch checks him in after booking, and adds the package fee to the bill. Rajendran comes tomorrow, so leave it off.',
          zoom: 1.4,
        },
        {
          fill: [{ label: 'Check-up date' }, '2026-11-20'],
          say: 'Type the check-up date. It can be today, or up to six months ahead.',
          zoom: 1.4,
        },
        {
          click: { within: { role: 'main' }, role: 'button', name: 'Book check-up' },
          say: 'Click Book check-up.',
          after: 'The booking has a number, and four stations. Each station names its department.',
          wait: { text: 'Check the patient in to start' },
          result: { role: 'list', name: 'Check-up stations' },
        },
      ],
    },
    {
      title: 'Follow the day',
      steps: [
        {
          nav: "Today's check-ups",
          say: 'Now open Today’s check-ups. This is the overview of the day.',
          wait: { role: 'row', name: /Joseph Mathew/ },
        },
        {
          show: { role: 'table', name: 'Health check-up bookings' },
          say: 'Each row is a booking. Stations shows how many are done. Next station shows where the patient goes next. Meenakshi Sundaram is In progress.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'row', name: /Joseph Mathew/ }, role: 'button', name: 'Check in' },
          say: 'Joseph Mathew arrives. Click Check in on his row. Check-in adds the package fee to his bill. The tests are covered by the package.',
          wait: checkIn,
        },
        {
          click: { within: checkIn, role: 'button', name: 'Check in' },
          say: 'Click Check in.',
          after: 'Joseph Mathew is Checked in. The first station is next.',
          wait: { text: /^Next:/ },
        },
      ],
    },
    {
      title: 'A corporate batch',
      steps: [
        {
          nav: 'Corporate batches',
          say: 'A company sends its employees together. Open Corporate batches.',
          wait: { role: 'heading', name: 'Corporate batches' },
        },
        {
          click: { role: 'button', name: 'New batch' },
          say: 'Each employee checks in on their own, and the company is billed for each check-up. Click New batch.',
          wait: drawer,
        },
        {
          select: [{ within: drawer, label: 'Company' }, 'Cumbum Valley Textiles Ltd'],
          native: true,
          say: 'Choose the company. It must already be a corporate payer, added under Insurance, Payers.',
          zoom: 1.3,
        },
        {
          select: [{ within: drawer, label: 'Package' }, "Women's Wellness Checkup · ₹3,999"],
          native: true,
          say: 'Choose one package for the whole batch. Here, the Women’s Wellness Checkup.',
          zoom: 1.3,
        },
        {
          fill: [{ within: drawer, label: /^Add employee/ }, 'Ananya'],
          say: 'Add each employee. They must be registered patients.',
          wait: { role: 'option', name: /Ananya Reddy/ },
        },
        {
          click: { role: 'option', name: /Ananya Reddy/ },
          say: 'Choose Ananya Reddy.',
          wait: { role: 'list', name: 'Employees in this batch' },
        },
        {
          fill: [{ within: drawer, label: /^Add employee/ }, 'Karthik'],
          say: 'The company’s list also has Karthik Subramanian, a man.',
          wait: { role: 'option', name: /Karthik Subramanian/ },
        },
        {
          click: { role: 'option', name: /Karthik Subramanian/ },
          say: 'Add him too.',
        },
        {
          click: { within: drawer, role: 'button', name: /^Book 2 employees/ },
          say: 'The batch shows its value, billed to the company as each employee checks in. Click Book 2 employees.',
          after: 'One employee is booked. Karthik Subramanian is reported, with the reason, and not booked.',
          wait: { role: 'dialog', name: /^Batch .* booked/ },
        },
        {
          click: { role: 'button', name: 'Open batch' },
          say: 'Open the batch.',
          wait: { role: 'table', name: 'Employees in this batch' },
        },
      ],
    },
  ],
  recap: [
    'A package is one price for its tests and consultations. A new price waits for a second person.',
    'Book the patient, the package and the day. Check the patient in when they arrive: that adds the package fee to the bill.',
    'A corporate batch books one package for many employees. Each checks in on their own, and the company is billed.',
  ],
  check: [
    {
      q: 'A patient arrives for a booked check-up. What does Check in do on the bill?',
      a: 'It adds the package fee to the patient’s bill. The tests are covered by the package and are not charged separately.',
    },
    {
      q: 'A company’s list includes an employee the package does not suit. What happens?',
      a: 'The employee is reported with the reason and not booked. The others in the batch are booked.',
    },
  ],
};
