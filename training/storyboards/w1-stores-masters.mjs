const nav = { role: 'navigation', name: 'Main navigation' };
const dialog = { role: 'dialog' };

// Wave 1 (the stores go live with the pharmacy at Nana Hospitals): the masters that the stores, the pharmacy and
// purchase read. The item master (an item's marks and what they change elsewhere, one change to a reorder level), item
// categories (a new category), stores (a new ward sub-store) and vendors (a change to a vendor's credit days).
// Recorded as the store keeper (Selvaraj Pandian) at 11:10 am. The store keeper holds inventory.items.manage and
// purchase.manage, so all four screens may be changed; the purchase officer keeps the same four.
// It follows the store keeper's video (receiving goods, indents, the cold chain) and the stock and ledger video.
// No setup: the seeded masters are the material.

const story = {
  id: 'w1-stores-masters',
  title: 'Stores: items, categories, stores and vendors',
  role: 'StoreKeeper',
  roleLabel: 'Store keeper',
  user: 'storekeeper',
  wave: 1,
  alsoFor: ['PurchaseOfficer'],
  audience:
    'For the store keepers of the central store and the sub-stores at Nana Hospitals, and for the purchase officer, who keeps the same masters.',
  intro:
    'Four screens hold the masters: items, categories, stores and vendors. The stores, the pharmacy and purchase all read them. A mistake here appears on every screen that uses the record.',
  objectives: [
    'Read an item’s marks and say what they change in the pharmacy, stores and purchase.',
    'Change an item’s reorder level, and know which changes wait for a second person.',
    'Add a category and a store, and change a vendor.',
  ],
  modules: ['inventory', 'purchase'],
  covers: ['/inventory/items', '/inventory/categories', '/inventory/stores', '/purchase/vendors'],
  scenes: [
    {
      title: 'The item master',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Stores and inventory' },
          say: 'Open Stores and inventory from the menu.',
        },
        {
          nav: 'Item master',
          say: 'Open the Item master. Every medicine and stock item is a record here.',
          after: 'Each row shows the item’s code, type, category, GST rate, units and the level at which to reorder.',
          wait: { role: 'table', name: 'Items' },
          expect: { role: 'columnheader', name: 'Reorder at' },
        },
        {
          click: { role: 'switch', name: 'Controlled only' },
          say: 'The marks decide how HC360 treats an item. Switch on Controlled only to list the items with a controlled mark.',
          after: 'The list holds items marked H1, X or NDPS. Alprazolam shows H1 and NDPS.',
          wait: { role: 'row', name: /DRG-ALPZ025/ },
        },
        {
          click: { role: 'row', name: /DRG-ALPZ025/ },
          say: 'Open Alprazolam to read its record.',
          wait: { role: 'dialog', name: 'Alprazolam 0.25 mg Tablet' },
        },
        {
          show: { label: 'Drug schedule' },
          say: 'Its Drug schedule is H1. The pharmacy sells it only against a prescription, and records it in the H1 register with patient and prescriber.',
          zoom: 1.3,
        },
        {
          show: { role: 'switch', name: /Narcotic or psychotropic/ },
          say: 'Narcotic or psychotropic is on. Such a medicine is always recorded in the controlled-drug register.',
          zoom: 1.3,
        },
        {
          show: { role: 'switch', name: /Cold chain/ },
          say: 'Cold chain marks an item kept between 2 and 8 °C. A reading out of range puts its batches on hold. High-alert marks a medicine whose ward doses a second nurse witnesses.',
          zoom: 1.3,
        },
        {
          show: { label: 'GST rate' },
          say: 'The GST rate applies to every purchase and sale of the item. A changed GST rate waits for someone who approves prices, such as the accountant. A drug saved with a less strict class waits for a pharmacist to approve it in Approvals.',
          zoom: 1.3,
        },
        {
          click: { within: dialog, role: 'button', name: 'Close' },
          say: 'Close the record without a change.',
          wait: { role: 'switch', name: 'Controlled only' },
        },
        {
          click: { role: 'switch', name: 'Controlled only' },
          say: 'Switch off Controlled only. Now change a reorder level.',
          wait: { role: 'row', name: /DRG-AMLO5/ },
        },
        {
          fill: [{ label: 'Search' }, 'Examination Gloves'],
          say: 'Type part of the name in Search. You can also type a generic name, a code or a barcode.',
          after: 'The list shows Examination Gloves Nitrile Medium, with reorder at 500.',
          wait: { role: 'row', name: /CON-EXGLOVE.*500/ },
        },
        {
          click: { role: 'row', name: /CON-EXGLOVE/ },
          say: 'Open the gloves.',
          wait: { role: 'dialog', name: 'Examination Gloves Nitrile Medium' },
        },
        {
          fill: [{ label: 'Reorder level' }, '600'],
          say: 'Type 600 in Reorder level. The stock screen marks the item Reorder when its usable stock is at or below this level.',
          zoom: 1.3,
        },
        {
          click: { within: dialog, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The item master now shows the gloves with reorder at 600.',
          wait: { role: 'row', name: /CON-EXGLOVE.*600/ },
        },
      ],
    },
    {
      title: 'Item categories',
      steps: [
        {
          nav: 'Item categories',
          say: 'Open Item categories.',
          after: 'Each category has a code, a name and a default type. The Status column says whether it is Active.',
          wait: { role: 'row', name: /Tablets & Capsules/ },
          expect: { role: 'columnheader', name: 'Default type' },
        },
        {
          click: { role: 'button', name: 'Add category' },
          say: 'Categories group the items, and filter the item master. Click Add category.',
          wait: { role: 'dialog', name: 'Add category' },
        },
        {
          fill: [{ label: 'Code' }, 'DRSG'],
          say: 'Type a short code.',
          zoom: 1.4,
        },
        {
          fill: [{ label: 'Name' }, 'Dressings and Bandages'],
          say: 'Type the name.',
          zoom: 1.4,
        },
        {
          select: [{ label: 'Default item type' }, 'Consumable'],
          native: true,
          say: 'Choose Consumable as the default item type. A new item in this category starts with that type.',
          zoom: 1.4,
        },
        {
          click: { within: dialog, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The new category is listed as Active.',
          wait: { role: 'row', name: /DRSG.*Dressings and Bandages.*Consumable.*Active/ },
        },
      ],
    },
    {
      title: 'Stores',
      steps: [
        {
          nav: 'Stores',
          say: 'Open Stores.',
          after: 'Every batch, movement and stock document belongs to one of these stores.',
          wait: { role: 'row', name: /CS Central Store.*Central store/ },
          expect: { role: 'row', name: /ICUS ICU Store.*Ward sub-store/ },
        },
        {
          click: { role: 'button', name: 'Add store' },
          say: 'The Stock button on a row opens that store’s stock. To add a store, click Add store.',
          wait: { role: 'dialog', name: 'Add store' },
        },
        {
          fill: [{ label: 'Code' }, 'DIAS'],
          say: 'Type a short code.',
          zoom: 1.4,
        },
        {
          fill: [{ label: 'Name' }, 'Dialysis Store'],
          say: 'Type the name. The type is Ward sub-store. Only a Pharmacy store can sell and dispense.',
          zoom: 1.4,
        },
        {
          select: [{ label: 'Department' }, 'Dialysis Unit'],
          native: true,
          say: 'In Department, choose Dialysis Unit.',
          zoom: 1.4,
        },
        {
          show: { role: 'switch', name: 'Active' },
          say: 'A store that still holds stock cannot be made inactive.',
          zoom: 1.4,
        },
        {
          click: { within: dialog, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The Dialysis Store is listed as a Ward sub-store, Active.',
          wait: { role: 'row', name: /DIAS Dialysis Store.*Ward sub-store.*Dialysis Unit.*Active/ },
        },
      ],
    },
    {
      title: 'Vendors',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Purchase' },
          say: 'Open Purchase from the menu.',
        },
        {
          nav: 'Vendors',
          say: 'Open Vendors.',
          after: 'Each vendor shows its GSTIN with the state, its drug licence, its credit days and its rating.',
          wait: { role: 'row', name: /VEN-CSUR Coromandel Surgicals/ },
          expect: { role: 'columnheader', name: 'GSTIN' },
        },
        {
          click: { role: 'row', name: /VEN-SBS Southern Biomedical/ },
          say: 'Open Southern Biomedical Services.',
          wait: { role: 'dialog', name: 'Southern Biomedical Services' },
        },
        {
          show: { label: 'GSTIN' },
          say: 'The GSTIN decides the tax. A vendor in the hospital’s state is charged CGST and SGST. A vendor in another state is charged IGST.',
          zoom: 1.3,
        },
        {
          show: { label: 'Licence number (Form 20B / 21B)' },
          say: 'This vendor has no drug licence entered. When a licence expires, the screen says that medicines cannot be received from the vendor.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Credit days' }, '45'],
          say: 'Change Credit days to 45. It is the default for new purchase orders.',
          zoom: 1.3,
        },
        {
          click: { within: dialog, role: 'button', name: 'Save' },
          say: 'Click Save.',
          after: 'The Credit column of Southern Biomedical Services now shows 45 d.',
          wait: { role: 'row', name: /VEN-SBS Southern Biomedical.*45 d/ },
        },
      ],
    },
  ],
  recap: [
    'An item’s marks decide how HC360 treats it: its schedule, controlled and cold-chain marks, its GST rate and its reorder level.',
    'A changed GST rate waits for someone who approves prices. A drug saved with a less strict class waits for a pharmacist.',
    'Add categories and stores with a code and a name. A vendor’s GSTIN decides CGST and SGST, or IGST.',
  ],
  check: [
    {
      q: 'You change the GST rate of an item. Does the new rate apply at once?',
      a: 'No. It waits until someone who approves prices, such as the accountant, approves it in Approvals.',
    },
    {
      q: 'What does the reorder level of an item do?',
      a: 'The stock screen marks the item Reorder when its usable stock is at or below the level.',
    },
  ],
};

export default story;
