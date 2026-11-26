// Wave 5 (in-patient care goes live): what the ward asks of the hospital's supply departments, part one: medicines for
// a patient (a ward indent to the IP pharmacy, naming her e-prescription), items for the ward from the central store
// (a stores indent), and sterile packs from the CSSD. The supplying departments' own videos show their side. Recorded
// as the staff nurse Deepa Raman at 11:10 am. Fatima Begum (bed GWF-01) has an in-patient e-prescription for ceftriaxone.
// No setup: the morning holds no indent and no CSSD request, and the video raises them.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w5-ward-medicines-stores-and-packs',
  title: 'Wards: ask for medicines, stores and sterile packs',
  role: 'Nurse',
  roleLabel: 'Nurse',
  user: 'nurse',
  desk: true,
  wave: 5,
  audience: 'For the staff nurses of the wards of Nana Hospitals.',
  intro:
    'A ward does not keep everything it needs. It asks the pharmacy, the central store and the CSSD, and HC360 carries each request to them. This video shows the ward’s side of three requests.',
  objectives: [
    'Raise a ward indent to the IP pharmacy for an admitted patient.',
    'Raise a stores indent for the ward’s own supplies.',
    'Request sterile sets from the CSSD.',
  ],
  modules: ['pharmacy', 'inventory', 'cssd'],
  covers: ['/pharmacy/ward-indents', '/inventory/indents', '/cssd/requests'],
  scenes: [
    {
      title: 'Medicines for a patient',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Pharmacy' },
          say: 'Open Pharmacy from the menu.',
        },
        {
          nav: 'Ward indents',
          say: 'From the menu, open Ward indents.',
          after: 'This list holds your requests to the IP pharmacy, and what has been issued. Nothing is waiting now.',
          wait: { text: 'No ward indents waiting' },
          result: { role: 'heading', name: 'Ward indents' },
        },
        {
          click: { role: 'button', name: 'Raise ward indent' },
          say: 'Fatima Begum needs her ceftriaxone on the ward. Click Raise ward indent.',
          wait: { role: 'dialog', name: 'Raise ward indent' },
        },
        {
          fill: [{ label: 'Admitted patient' }, 'Fatima'],
          say: 'An indent is always for one admitted patient. Search for her.',
          wait: { role: 'option', name: /Fatima Begum/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Fatima Begum/ },
          say: 'Choose Fatima Begum.',
          after: 'HC360 fills the ward and the bed from her admission.',
          wait: { role: 'button', name: 'Change patient' },
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Add medicine or consumable' }, 'Ceftriaxone'],
          say: 'Search for the medicine.',
          wait: { role: 'option', name: /Ceftriaxone/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /Ceftriaxone/ },
          say: 'Choose it.',
          after: 'The line names the e-prescription it is for.',
          wait: { text: /For the e-prescription/, exact: false },
          zoom: 1.2,
        },
        {
          show: { text: /For the e-prescription/, exact: false },
          say: 'The indent names the doctor’s prescription. The pharmacy then supplies that prescribed line, and does not issue the same medicine twice.',
          zoom: 1.3,
        },
        {
          show: { role: 'radiogroup', name: 'Urgency' },
          say: 'STAT puts an indent at the top of the pharmacist’s list. Use it only when the medicine is needed now. Leave this one Routine.',
          zoom: 1.4,
        },
        {
          fill: [{ label: /^Quantity of Ceftriaxone/ }, '1'],
          say: 'Type the quantity. Here, one vial.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Send indent' },
          say: 'Click Send indent.',
          after: 'The indent is listed for Fatima Begum, Pending. The IP pharmacist issues it, and the medicines are charged to her.',
          wait: { role: 'row', name: /Fatima Begum.*Pending/ },
        },
      ],
    },
    {
      title: 'Supplies for the ward',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Stores and inventory' },
          say: 'Gloves, cannulas and infusion sets are not medicines. The ward asks the store for them. Open Stores and inventory.',
        },
        {
          nav: 'Indents',
          say: 'Now open the Indents page.',
          after: 'Requests from wards and departments to an issuing store are listed here. None is open now.',
          wait: { text: 'No open indents' },
          result: { role: 'heading', name: 'Indents' },
        },
        {
          click: { role: 'button', name: 'Raise indent' },
          say: 'Click Raise indent.',
          wait: { role: 'dialog', name: 'Raise indent' },
        },
        {
          click: { role: 'radio', name: 'A department (consumed)' },
          say: 'The store asked is the Central Store. The ward uses these items, so choose A department.',
          zoom: 1.3,
        },
        {
          select: [{ label: 'Department' }, 'General Medicine'],
          native: true,
          say: 'Choose the department. The stock is booked as consumed by it.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Add item' }, 'cannula'],
          say: 'Search for the item.',
          wait: { role: 'option', name: /cannula/i },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /cannula/i },
          say: 'Choose it. The stock shown is what the Central Store has now.',
          wait: { role: 'spinbutton', name: /^Quantity of/ },
          zoom: 1.3,
        },
        {
          fill: [{ label: /^Quantity of/ }, '20'],
          say: 'Type the quantity.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog', name: 'Raise indent' }, role: 'button', name: 'Raise indent' },
          say: 'Click Raise indent.',
          after: 'The indent opens, with its number. Its status is Pending, until the store approves it. The store keeper approves and issues it. You cannot approve your own indent.',
          wait: { role: 'heading', name: /^Indent NHIND/ },
          result: { text: 'Pending' },
        },
      ],
    },
    {
      title: 'Sterile packs',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'CSSD' },
          say: 'A dressing or a minor procedure on the ward needs a sterile tray. Open CSSD.',
        },
        {
          nav: 'Requests',
          say: 'Open Requests.',
          after: 'Departments ask for sterile sets here, and the CSSD sees each request at once. None is open now.',
          wait: { text: 'No open requests' },
          result: { role: 'heading', name: 'CSSD requests' },
        },
        {
          click: { role: 'button', name: 'Request sets' },
          say: 'Click Request sets.',
          wait: { role: 'dialog', name: 'Request sterile sets' },
        },
        {
          select: [{ label: 'For department' }, 'General Medicine'],
          native: true,
          say: 'Choose the department that needs the packs.',
          zoom: 1.3,
        },
        {
          select: [{ label: 'Set 1' }, 'Minor surgical tray'],
          native: true,
          say: 'Choose the set. Each choice shows how many packs are on the shelf.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Quantity for set 1' }, '2'],
          say: 'Type how many. Here, two.',
          zoom: 1.3,
        },
        {
          show: { role: 'radiogroup', name: 'Priority' },
          say: 'An Urgent request alerts the CSSD at once. This one is Routine.',
          zoom: 1.4,
        },
        {
          click: { within: { role: 'dialog', name: 'Request sterile sets' }, role: 'button', name: /^Send request/ },
          say: 'Click Send request.',
          after: 'The request is listed as Open, with its number.',
          wait: { role: 'row', name: /General Medicine.*Open/ },
        },
      ],
    },
  ],
  recap: [
    'A ward indent is for one admitted patient. It names her e-prescription, so the pharmacy supplies the prescribed line. STAT is for medicines needed now.',
    'Ask the Central Store for ward supplies with a stores indent. The store keeper approves and issues it, never the person who raised it.',
    'Request sterile sets from the CSSD. An Urgent request alerts the CSSD at once.',
  ],
  check: [
    {
      q: 'Why does a ward indent name the patient’s e-prescription?',
      a: 'So that the pharmacy supplies the prescribed line itself, and does not issue the same medicine again from the prescription’s queue.',
    },
    {
      q: 'Who approves and issues a stores indent that you raised?',
      a: 'The store keeper, never the person who raised it.',
    },
  ],
};
