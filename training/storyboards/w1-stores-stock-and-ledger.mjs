const nav = { role: 'navigation', name: 'Main navigation' };

// Wave 1 (the stores go live with the pharmacy at Nana Hospitals): keeping the stock right between receipts and
// issues. The store overview, a transfer received from another store and one sent to another store, an item's batches
// in the order they are used and its stock card, and a purchase requisition for an item below its reorder level.
// Recorded as the store keeper (Selvaraj Pandian) at 11:10 am. It follows the store keeper's own video (goods
// receipts, indents, the cold chain) and stops where the purchase officer's begins (the requisition becomes an order).
// Setup, as the pharmacist (Lalitha Venkatesh) would have done it earlier: the OP Pharmacy's 100 IV cannulas that
// expire in December 2026, sent to the Central Store so that the wards use them first.

const transferIn = { role: 'dialog', name: 'Transfer NHSTN26000001' };
const transferOut = { role: 'dialog', name: 'Transfer NHSTN26000002' };

const story = {
  id: 'w1-stores-stock-and-ledger',
  title: 'Stores: stock and batches, the ledger, transfers and requisitions',
  role: 'StoreKeeper',
  roleLabel: 'Store keeper',
  user: 'storekeeper',
  wave: 1,
  alsoFor: ['Pharmacist'],
  audience:
    'For the store keepers of the central store and the sub-stores at Nana Hospitals, and for pharmacists, who keep the pharmacy’s stock on the same screens.',
  intro:
    'This video follows the store keeper’s video. It shows how to keep the stock right between receipts and issues. The pharmacy’s stores work in the same way.',
  objectives: [
    'Read the store overview, and receive or send a transfer.',
    'Find an item’s batches and read its stock card.',
    'Raise a purchase requisition.',
  ],
  modules: ['inventory', 'purchase'],
  covers: ['/inventory', '/inventory/stock', '/inventory/ledger', '/inventory/transfers', '/purchase/requisitions'],
  setup: async ({ api, page, quiet }) => {
    const pharmacist = await api('pharmacist');
    const stores = await pharmacist.get('/api/v1/inventory/stores');
    const store = (code) => (stores.items ?? stores).find((s) => s.code === code);
    const found = await pharmacist.get(
      `/api/v1/inventory/items/lookup?search=${encodeURIComponent('IV Cannula 22G')}&storeId=${store('OPPH').id}&take=5`,
    );
    const cannula = found.find((i) => i.code === 'CON-IVC22');
    const batches = await pharmacist.get(
      `/api/v1/inventory/stock/batches?storeId=${store('OPPH').id}&itemId=${cannula.id}`,
    );
    // The batch that expires on 31 December 2026: the pharmacy cannot sell 100 cannulas by then.
    const soonest = batches.find((b) => b.batchNumber === 'I26220N');
    const sent = await pharmacist.post('/api/v1/inventory/transfers', {
      fromStoreId: store('OPPH').id,
      toStoreId: store('CS').id,
      remarks: 'These expire in December 2026. Please issue them to the wards first.',
      lines: [{ itemId: cannula.id, quantity: 100, batchId: soonest.batchId }],
    });
    console.log('Transfer', JSON.stringify(sent));
    // The home page was read before the pharmacist sent the cannulas: read it again, so that its list of stock
    // near expiry agrees with the stores (stock in transit is in neither).
    await page.reload();
    await quiet();
  },
  scenes: [
    {
      title: 'Read the store overview',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Stores and inventory' },
          say: 'Open Stores and inventory from the menu.',
        },
        {
          nav: 'Store overview',
          say: 'Open the Store overview.',
          after: 'Its tiles show the stock’s value and the work that waits, for all stores.',
          wait: { role: 'button', name: /^Stock value at cost/ },
        },
        {
          select: [{ label: 'Store' }, 'Central Store'],
          native: true,
          say: 'In Store, choose your own store: Central Store.',
          after:
            'Here, 37 items are at or below their reorder level. Two expired batches are not written off. One transfer is in transit.',
          wait: { role: 'button', name: /^Transfers in transit 1/ },
          expect: [
            { role: 'button', name: /^Items to reorder 37/ },
            { role: 'button', name: /^Expired, not written off ₹339 2 batches/ },
          ],
        },
      ],
    },
    {
      title: 'Receive a transfer',
      steps: [
        {
          nav: 'Transfers',
          say: 'Open the Transfers screen.',
          after: 'The OP Pharmacy has sent stock to the Central Store. In transit, it counts in neither store.',
          wait: { role: 'row', name: /OP Pharmacy → Central Store.*In transit/ },
        },
        {
          click: { role: 'row', name: /OP Pharmacy → Central Store/ },
          say: 'Click the transfer to open it.',
          after: 'It holds 100 IV cannulas that expire in December 2026. The remark asks you to issue them to the wards first.',
          wait: { within: transferIn, role: 'row', name: /IV Cannula 22G I26220N Dec 2026 100/ },
          expect: [{ text: 'These expire in December 2026. Please issue them to the wards first.' }],
        },
        {
          click: { within: transferIn, role: 'button', name: 'Receive' },
          say: 'Count the goods against the transfer note. Then click Receive.',
          after: 'If a line is short, type what you counted. A second person then decides the shortfall.',
          wait: { role: 'dialog', name: /^Receive transfer/ },
        },
        {
          click: { within: { role: 'dialog', name: /^Receive transfer/ }, role: 'button', name: 'Receive' },
          say: 'All 100 have arrived, so click Receive.',
          after: 'The transfer is Received. The cannulas are now in your stock, with the same batch, expiry and MRP.',
          wait: { within: transferIn, role: 'row', name: /IV Cannula 22G I26220N Dec 2026 100 100/ },
        },
        {
          click: { within: transferIn, role: 'button', name: 'Close' },
          say: 'You could receive it because someone else sent it. Now close the transfer.',
          wait: { role: 'row', name: /OP Pharmacy → Central Store.*Received/ },
        },
      ],
    },
    {
      title: 'Send stock to another store',
      steps: [
        {
          click: { role: 'button', name: 'Send stock' },
          say: 'The ICU uses many cannulas, so send 50 there. Click Send stock.',
          after: 'A transfer needs no request. A ward that asks for stock raises an indent.',
          wait: { role: 'dialog', name: 'Send stock to another store' },
        },
        {
          select: [{ label: 'To' }, 'ICU Store'],
          native: true,
          say: 'From is your store. In To, choose ICU Store.',
          zoom: 1.4,
        },
        {
          fill: [{ label: 'Add item' }, 'IV Cannula 22G'],
          say: 'In Add item, type the item’s name, or scan its barcode.',
          wait: { role: 'option', name: /^IV Cannula 22G/ },
          zoom: 1.3,
        },
        {
          click: { role: 'option', name: /^IV Cannula 22G/ },
          say: 'Choose the item from the list.',
          wait: { label: 'Quantity of IV Cannula 22G' },
        },
        {
          fill: [{ label: 'Quantity of IV Cannula 22G' }, '50'],
          say: 'Type the quantity, 50.',
          after: 'HC360 has chosen the batch that expires in December 2026: first expiry, first out.',
          wait: { text: 'I26220N · Dec 2026 · 50 PCS' },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Send' },
          say: 'Check the entries, and click Send.',
          after:
            'The transfer is In transit. The cannulas have left your stock, and count in the ICU Store only when someone there receives them.',
          wait: { within: transferOut, role: 'row', name: /IV Cannula 22G I26220N Dec 2026 50/ },
        },
        {
          click: { within: transferOut, role: 'button', name: 'Close' },
          say: 'You sent this transfer, so HC360 does not let you receive it. Now close it.',
          wait: { role: 'row', name: /Central Store → ICU Store.*In transit/ },
          expect: [{ role: 'row', name: /OP Pharmacy → Central Store.*Received/ }],
        },
      ],
    },
    {
      title: 'Find an item’s batches and stock card',
      steps: [
        {
          nav: 'Stock and batches',
          say: 'Open Stock and batches.',
          after:
            'It lists one store’s stock. Reorder marks an item at or below its reorder level: amlodipine has 300 tablets, and reorders at 450.',
          wait: { role: 'row', name: /Amlodipine 5 mg Tablet Reorder.*300 TAB.*450/ },
        },
        {
          fill: [{ label: 'Search' }, 'IV Cannula 22G'],
          say: 'Usable is what you can still issue: not reserved, not expired and not on hold. Search for the IV cannulas.',
          after: 'The store has 1,050 on hand. The nearest expiry is December 2026.',
          wait: { role: 'row', name: /IV Cannula 22G.*1,050 PCS.*Dec 2026/ },
        },
        {
          click: { role: 'row', name: /IV Cannula 22G.*1,050 PCS/ },
          say: 'Click the item to see its batches.',
          after: 'They are in the order HC360 uses them: earliest expiry first. The first batch expires in 42 days.',
          wait: { role: 'row', name: /^I26220N Dec 2026 Expires in 42 days 50 PCS/ },
          expect: [{ role: 'row', name: /^I26220 Aug 2028 Expires in 21 months 1,000 PCS/ }],
        },
        {
          click: { role: 'button', name: 'Stock card' },
          say: 'Put on hold stops HC360 from using a batch, for example after a recall notice. Now click Stock card.',
          after:
            'This is the Stock ledger screen, opened for one item in one store. It shows every movement, with the balance after it.',
          wait: { role: 'row', name: /Transfer out to ICU Store.*50 1,050/ },
          expect: [
            { role: 'row', name: /Opening balance \+1,000 1,000/ },
            { role: 'row', name: /Transfer in from OP Pharmacy \+100 1,100/ },
          ],
          result: { role: 'table', name: 'Stock ledger' },
        },
        {
          fill: [{ label: 'Document or batch' }, 'I26220N'],
          say: 'Each line shows the time, the batch, the document and the person, and cannot be changed. To follow one batch, type its number in Document or batch.',
          after: 'Only the two movements of that batch remain.',
          wait: { text: 'Showing 1–2 of 2' },
          result: { role: 'table', name: 'Stock ledger' },
        },
      ],
    },
    {
      title: 'Raise a purchase requisition',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Purchase' },
          say: 'Amlodipine is below its reorder level, so ask purchase to buy it. Open Purchase from the menu.',
        },
        {
          nav: 'Requisitions',
          say: 'Open the Requisitions screen.',
          after: 'A requisition is a store’s request to buy.',
          wait: { text: 'No requisitions' },
        },
        {
          click: { role: 'button', name: 'New requisition' },
          say: 'The button From the reorder list asks for every item at or below its reorder level. For one item, click New requisition.',
          after: 'A pharmacy’s requisition is raised here too: a pharmacist’s menu has no Purchase.',
          wait: { role: 'dialog', name: 'New purchase requisition' },
        },
        {
          fill: [{ label: 'Add item' }, 'Amlodipine'],
          press: 'Enter',
          say: 'In Add item, type Amlodipine and press Enter.',
          after: 'The line shows 300 tablets in stock, and that 1 strip holds 15 tablets.',
          wait: { text: /300 TAB in stock · 1 STRIP = 15 TAB/ },
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Quantity of Amlodipine 5 mg Tablet' }, '100'],
          say: 'The quantity is in purchase units: strips, not tablets. Type 100, for 1,500 tablets.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Send for approval' },
          say: 'Click Send for approval.',
          after:
            'Its status is Submitted. A purchase approver, not you, approves it. Then the purchase officer turns it into a purchase order.',
          wait: { role: 'heading', name: /^Requisition NHPR26/ },
          expect: [{ text: 'Submitted' }],
          result: { text: 'Submitted' },
        },
      ],
    },
  ],
  recap: [
    'Stock in transit counts in neither store. The sender can never receive it.',
    'HC360 uses the batch that expires first. The stock ledger keeps every movement.',
    'Raise a requisition in purchase units. Someone else approves it.',
  ],
  check: [
    {
      q: 'You sent 50 cannulas to the ICU Store, and nobody has received them. In which store do they count?',
      a: 'In neither. They count in the ICU Store when someone there receives them.',
    },
    {
      q: 'A store has two batches of an item. Which batch does HC360 use first?',
      a: 'The batch that expires first: first expiry, first out.',
    },
  ],
};

export default story;
