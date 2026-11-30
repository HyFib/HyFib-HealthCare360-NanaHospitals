// Wave 2 (front office and OP billing): where a bill's prices come from, recorded as the billing executive at 11:10 am.
// The billing executive's own video (w2-billing) has collected Lakshmi Narayanan's bill and taken Fatima Begum's advance;
// this video follows Fatima Begum, a self-paying in-patient, back to the price lists behind her bill: the tariff plans,
// the rate list, the PM-JAY procedures and the package.
//
// Setup: the morning has no PM-JAY (HBP) master. Before the filmed steps the billing executive imports a small training
// master (fictional rates) as a file, and the accountant, a second person, approves it, both through the API. The master
// is what the billing executive then finds on the PM-JAY procedures screen and maps a package to.

const nav = { role: 'navigation', name: 'Main navigation' };
const area = { within: nav, role: 'button', name: 'Billing' };
const priceDialog = { role: 'dialog', name: 'Add a price' };
const planDrawer = { role: 'dialog', name: 'CGHS rates' };

export default {
  id: 'w2-billing-tariffs',
  title: 'Billing: tariff plans, and which plan a patient is charged on',
  role: 'Billing',
  roleLabel: 'Billing executive',
  user: 'billing',
  desk: true,
  wave: 2,
  audience: 'For billing executives of Nana Hospitals, who need to know where a bill’s prices come from.',
  intro:
    'You have collected bills and taken advances. This video shows where the prices on a bill come from: the tariff plans. Prices are money, so a change always needs a second person.',
  objectives: [
    'Read a tariff plan and its prices.',
    'Ask for a new price, and say who must approve it.',
    'Find which tariff plan a patient is charged on.',
  ],
  modules: ['billing'],
  covers: ['/billing/tariffs'],
  scenes: [
    {
      title: 'Tariff plans',
      steps: [
        {
          click: area,
          say: 'Open Billing from the menu.',
        },
        {
          nav: 'Tariffs',
          say: 'Then choose Tariffs. A tariff plan is a price list for one kind of patient.',
          after: 'The plans are listed on the left.',
          wait: { role: 'navigation', name: 'Tariff plans' },
        },
        {
          show: { role: 'navigation', name: 'Tariff plans' },
          say: 'General is the default plan, for patients who pay for themselves. Government schemes have plans of their own, CGHS and ECHS.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: /^CGHS rates/ },
          say: 'Open CGHS rates.',
          wait: { role: 'cell', name: /^Consultation — new visit/ },
        },
        {
          show: { role: 'table', name: 'Tariff prices' },
          say: 'Standard is the catalogue price. Plan price is what this plan charges. A new consultation is ₹500 as standard, and ₹350 on this plan.',
          zoom: 1.2,
        },
        {
          show: { text: 'A service without a price here is charged at its standard (base) price' },
          say: 'A service that is not listed is charged at its standard price. From and Until say when a price applies.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Edit plan' },
          say: 'Click Edit plan, to see who the plan is for.',
          wait: planDrawer,
        },
        {
          show: { within: planDrawer, label: 'For' },
          say: 'The plan is for a kind of patient, here a government scheme, and for one payer, the CGHS.',
          zoom: 1.3,
        },
        {
          show: { within: planDrawer, text: /wait for someone who may approve prices/ },
          say: 'Changes to the type, the concession and the room multipliers wait for someone who may approve prices.',
          zoom: 1.3,
        },
        {
          press: 'Escape',
          say: 'Close the plan without a change.',
          wait: { role: 'button', name: 'Add price' },
        },
        {
          click: { role: 'button', name: 'Add price' },
          say: 'You may ask for a price. Click Add price.',
          wait: priceDialog,
        },
        {
          fill: [{ within: priceDialog, label: 'Service' }, 'Lipid'],
          say: 'Type the service, the lipid profile.',
          wait: { role: 'option', name: /Lipid profile/ },
        },
        {
          click: { role: 'option', name: /Lipid profile/ },
          say: 'Choose it from the list.',
        },
        {
          fill: [{ within: priceDialog, label: 'Plan price' }, '450'],
          say: 'Type the plan price, ₹450.',
          zoom: 1.3,
        },
        {
          fill: [{ within: priceDialog, label: 'Reason, for the approver' }, 'Revised CGHS rate for the lipid profile'],
          say: 'Write the reason, for the approver.',
          zoom: 1.3,
        },
        {
          click: { within: priceDialog, role: 'button', name: 'Ask for approval' },
          say: 'Click Ask for approval.',
          after:
            'HC360 says Waiting for approval. The price is asked for, not made. Someone else who may approve prices decides it in Approvals, and until then the price in use is charged.',
          wait: { text: 'Waiting for approval' },
        },
      ],
    },
    {
      title: 'Which plan a patient is on',
      steps: [
        {
          nav: 'In-patient accounts',
          say: 'Which plan does a patient pay on? Open In-patient accounts, and then the account of Fatima Begum.',
          wait: { role: 'cell', name: /^Fatima Begum/ },
        },
        {
          click: { role: 'cell', name: /^Fatima Begum/ },
          say: 'Open her account.',
          wait: { role: 'heading', name: /^Fatima Begum · NHIP26000001/ },
        },
        {
          click: { role: 'tab', name: 'Payer and insurance' },
          say: 'Open the tab Payer and insurance.',
          wait: { role: 'heading', name: 'Pre-authorisations' },
        },
        {
          show: { text: /Paid by/ },
          say: 'Fatima Begum pays for herself, so she is charged on the General tariff. An insurer, a corporate or a scheme patient is charged on that payer’s plan.',
          zoom: 1.3,
        },
      ],
    },
  ],
  recap: [
    'A tariff plan is a price list for one kind of patient. A service without a plan price is charged at its standard price.',
    'You may ask for a price, but it waits. Someone else who may approve prices decides it.',
    'A patient’s plan shows on the account, under Payer and insurance.',
  ],
  check: [
    {
      q: 'You ask for a new plan price for the CGHS plan. When does the new price apply?',
      a: 'Only when someone else who may approve prices approves it. Until then the price in use is charged.',
    },
    {
      q: 'Where do you find which tariff plan an in-patient is charged on?',
      a: 'On her account, in the tab Payer and insurance. Fatima Begum pays for herself, so she is on General.',
    },
  ],
};
