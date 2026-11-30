const nav = { role: 'navigation', name: 'Main navigation' };

// Wave 1 (the stores go live with the pharmacy at Nana Hospitals): keeping the book stock equal to the shelf. A stock
// count of one category, the adjustment that its difference becomes, the write-off of expired stock and an adjustment
// for damaged stock, and the inventory reports. Recorded as the store keeper (Selvaraj Pandian) at 11:10 am. It follows
// w1-stores-stock-and-ledger, which leaves "writing off expired stock" to this video: the Central Store holds two
// expired batches that the morning has not written off (diclofenac injection K26332X and pantoprazole I26296X).
// A store keeper may raise a count or an adjustment but may not approve one. The hospital administrator, who holds the
// approval, does that through the API at the step that says so.

/** The hospital administrator approves every adjustment that waits: the second person, as the screens require. */
async function administratorApproves(api) {
  const admin = await api('hospitaladmin');
  const waiting = await admin.get('/api/v1/inventory/adjustments?status=PendingApproval&pageSize=50');
  for (const adjustment of waiting.items ?? waiting) {
    await admin.post(`/api/v1/inventory/adjustments/${adjustment.id}/approve`);
  }
  // That sign-in is over: an account may have three sessions at once, and the filmed browser is one of them.
  await admin.post('/api/v1/auth/logout');
}

export default {
  id: 'w1-stores-counts-and-reports',
  title: 'Stores: stock counts, adjustments and the inventory reports',
  role: 'StoreKeeper',
  roleLabel: 'Store keeper',
  user: 'storekeeper',
  wave: 1,
  audience: 'For the store keepers of the central store and the sub-stores at Nana Hospitals.',
  intro:
    'This video follows the video on stock and the ledger. It shows how to keep the stock on the screen equal to the stock on the shelf. Differences and write-offs are where stock is lost, so a second person always approves them.',
  objectives: [
    'Count a store’s stock, and send the differences for approval.',
    'Write off expired stock, and correct damaged stock with an adjustment.',
    'Read the inventory reports, and decide what each one is for.',
  ],
  modules: ['inventory'],
  covers: ['/inventory/counts', '/inventory/adjustments', '/inventory/reports'],
  scenes: [
    {
      title: 'Count the stock of a store',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Stores and inventory' },
          say: 'Open Stores and inventory from the menu.',
        },
        {
          nav: 'Stock counts',
          say: 'Open the Stock counts screen.',
          after: 'No count has been made yet. A count checks the shelves against the books.',
          wait: { text: 'No stock counts yet' },
        },
        {
          click: { role: 'button', name: 'Start a count' },
          say: 'The sutures are counted today. Click Start a count.',
          after: 'A store can have only one count open at a time.',
          wait: { role: 'dialog', name: 'Start a stock count' },
        },
        {
          select: [{ label: 'Category' }, 'Sutures'],
          native: true,
          say: 'The store is the Central Store. In Category, choose Sutures. A count of one category is a cycle count.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Start count' },
          say: 'Click Start count. Count when the store is quiet, so that the book quantity stays the same.',
          after:
            'HC360 lists every batch of sutures with stock. Book qty is the quantity in the books at this moment.',
          wait: { role: 'heading', name: /^Stock count NHPSC/ },
          expect: [
            { role: 'row', name: /Absorbable Suture Polyglactin.*S26590 Apr 2028 240/ },
            { role: 'row', name: /Silk Suture 3-0.*T26627 Sep 2028 240/ },
          ],
        },
        {
          fill: [
            { label: 'Counted quantity of Absorbable Suture Polyglactin 2-0, 70 cm, Round Body batch S26590' },
            '238',
          ],
          say: 'Count what is on the shelf, not what the screen says. For the first batch, type 238.',
          after: 'The difference is minus 2. HC360 shows its value at cost.',
          wait: { text: /433\.33/ },
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Remarks for Absorbable Suture Polyglactin 2-0, 70 cm, Round Body' }, 'Two foils found torn'],
          say: 'In Remarks, write what you found.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Counted quantity of Silk Suture 3-0, 76 cm, Reverse Cutting batch T26627' }, '240'],
          say: 'The second batch matches the books. Type 240.',
          after: 'Counted 2 of 2 batches. One batch has a difference.',
          wait: { text: /Counted 2 of 2 batches/ },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Submit count' },
          say: 'Click Submit count.',
          after:
            'HC360 compares your counts with the books now. A difference becomes one adjustment, and another person must approve it.',
          wait: { role: 'alertdialog', name: /^Submit this count/ },
        },
        {
          click: { within: { role: 'alertdialog', name: /^Submit this count/ }, role: 'button', name: 'Submit' },
          say: 'Batches that you did not count are left out. Both are counted, so click Submit.',
          after: 'The count opens its adjustment, on the Adjustments screen.',
          wait: { text: 'Waiting for an approver (hospital administrator).' },
        },
      ],
    },
    {
      title: 'Adjust stock: a count’s difference, expired stock and damage',
      steps: [
        {
          show: { role: 'table', name: 'Adjustment lines' },
          say: 'The reason is Physical count difference. The batch shows its book quantity and the change, minus 2.',
          after:
            'Stock has not changed. You raised this count, and you do not approve: it waits for the hospital administrator.',
          wait: { text: 'Waiting for an approver (hospital administrator).' },
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the adjustment.',
          after: 'The Adjustments screen lists what waits for approval. Filter it by store, status and reason.',
          wait: { role: 'row', name: /Physical count difference.*Waiting for approval/ },
          result: { role: 'table', name: 'Adjustments' },
        },
        {
          click: { role: 'button', name: 'Write off expired stock' },
          say: 'Two batches in the Central Store expired 12 days ago. Click Write off expired stock.',
          after: 'Every expired batch of the store goes on one write-off. Stock changes only when another person approves it.',
          wait: { role: 'alertdialog', name: /^Write off all expired stock/ },
        },
        {
          click: { within: { role: 'alertdialog', name: /^Write off all expired stock/ }, role: 'button', name: 'Raise write-off' },
          say: 'The store is the Central Store. Click Raise write-off.',
          after: 'The write-off holds both expired batches, an injection and a box of tablets. It also waits for approval.',
          wait: { role: 'row', name: /Diclofenac 75 mg\/3 ml Injection K26332X/ },
          expect: [{ role: 'row', name: /Pantoprazole 40 mg Tablet I26296X/ }],
          result: { role: 'table', name: 'Adjustment lines' },
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the write-off.',
          wait: { role: 'row', name: /Expired stock.*Waiting for approval/ },
        },
        {
          click: { role: 'button', name: 'New adjustment' },
          say: 'Four ampoules of that injection broke when a box was opened. Click New adjustment.',
          after:
            'Reason is Damaged. Lost, Theft, Data correction and Other need an explanation in Remarks. Damaged stock can only be reduced.',
          wait: { role: 'dialog', name: 'New stock adjustment' },
        },
        {
          fill: [{ label: 'Add item' }, 'Diclofenac 75'],
          press: 'Enter',
          say: 'In Add item, type the item’s name and press Enter.',
          wait: { label: 'Batch of Diclofenac 75 mg/3 ml Injection' },
          zoom: 1.3,
        },
        {
          select: [{ label: 'Batch of Diclofenac 75 mg/3 ml Injection' }, 'K26332 ·'],
          native: true,
          say: 'Choose the batch that is damaged. The list marks an expired batch, so choose K26332 and not the expired K26332X.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Quantity of Diclofenac 75 mg/3 ml Injection' }, '4'],
          say: 'Remove is chosen. Type the quantity, 4.',
          after: 'The net effect at cost is shown, and stock changes only after approval by another person.',
          wait: { text: /Stock changes only after approval by another person/ },
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Send for approval' },
          say: 'Click Send for approval.',
          after: 'The adjustment is raised. It also waits for the hospital administrator.',
          wait: { text: 'Waiting for an approver (hospital administrator).' },
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Close the adjustment. Three corrections now wait for a second person.',
          wait: { role: 'row', name: /Damaged.*Waiting for approval/ },
        },
        {
          before: async ({ api }) => administratorApproves(api),
          select: [{ label: 'Status' }, 'Approved'],
          native: true,
          say: 'The hospital administrator opens each one and approves it. Then choose the status Approved.',
          after:
            'All three are Approved. Stock has changed now.',
          wait: { role: 'row', name: /Expired stock.*Approved/ },
          expect: [{ role: 'row', name: /Damaged.*Approved/ }, { role: 'row', name: /Physical count difference.*Approved/ }],
          result: { role: 'table', name: 'Adjustments' },
        },
      ],
    },
    {
      title: 'Read the inventory reports',
      steps: [
        {
          nav: 'Inventory reports',
          say: 'Open Inventory reports.',
          after:
            'Near expiry lists batches that expire within 90 days. Three batches in the OP Pharmacy expire in 42 days.',
          wait: { role: 'table', name: 'Batches expiring soon' },
          expect: [{ role: 'row', name: /IV Cannula 22G I26220N OP Pharmacy/ }],
        },
        {
          click: { role: 'tab', name: 'Expired' },
          say: 'Near expiry is for acting early: sell the stock, move it to a ward, or return it to the vendor. Now open Expired.',
          after: 'The two expired batches of the Central Store are written off, so they are gone from this report.',
          wait: { text: 'No expired stock' },
        },
        {
          click: { role: 'tab', name: 'Valuation' },
          say: 'Open Valuation.',
          after: 'It shows the value of stock at cost and at MRP, by item. Use it to check the value of the stock you hold.',
          wait: { text: /Stock at cost/ },
        },
        {
          click: { role: 'tab', name: 'ABC / VED / FSN' },
          say: 'Open ABC / VED / FSN. It ranks items by the value issued in the last 12 months.',
          after:
            'Only paracetamol 650 mg was issued, so the other 78 items show Not moving. Not moving items tie up money and risk expiry.',
          wait: { text: /Consumption value/ },
          expect: [{ role: 'row', name: /Paracetamol 650 mg Tablet.*Fast moving/ }],
        },
      ],
    },
  ],
  recap: [
    'Count what is on the shelf. A difference becomes an adjustment that another person approves.',
    'Writing off expired or damaged stock also needs a second person. Stock changes only when they approve.',
    'Near expiry and Expired tell you what to act on. ABC / VED / FSN shows what to control.',
  ],
  check: [
    {
      q: 'You counted 238 foils of a suture, and the books say 240. When does the stock change?',
      a: 'When another person approves the adjustment that the count raised.',
    },
    {
      q: 'A batch of stock expired last week. Which screen helps you write it off?',
      a: 'Adjustments: Write off expired stock. The Expired report lists what is waiting.',
    },
  ],
};
