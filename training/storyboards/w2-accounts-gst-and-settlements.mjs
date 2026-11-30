// Wave 2 (front office and OP billing go live): the accountant's tax and bank screens. Which bills need a GST
// e-invoice and what to do with one the portal would refuse; the GST return of a month and what to check before
// filing; the gateway's settlements; and the card machine's settlements, with a report to import. Recorded as the
// accountant (Venkatesh Balan) at 11:10 am on 19 November 2026, after the accountant's own video (w2-accountant).
//
// The training server has no GST portal, payment gateway or bank, so the video shows what each screen says without
// one. Setup, as others would have done it earlier: the hospital's GSTIN and address in Hospital setup, e-invoicing
// from 1 November 2026 (setting gst.einvoice.from), and two B2B invoices of the pharmacy (20 packs of oral
// rehydration salts, ₹420.00 each): one to a buyer with a full address, one to a buyer whose address has no PIN code,
// which the portal would refuse. The card report is a file the acquirer would send: it carries Karthik
// Subramanian's card payment (POS-55104, ₹1,100.00), Meenakshi Sundaram's UPI payment (UPI-428193, ₹1,550.00) and
// one payment of ₹850.00 that HC360 has no receipt for.

const nav = { role: 'navigation', name: 'Main navigation' };

const HOSPITAL_GSTIN = '33AABCN1234F1Z3';

// The acquirer's settlement report, as a bank sends it (CSV): charges and the GST on them taken off, paid next to
// a UTR. HC360 finds the columns by their headings.
const REPORT = [
  'Txn Date,RRN,Auth Code,Txn Amount,MDR Amount,GST,Net Amount,TID,Card Number,Transaction Type,Payment Mode,Settlement Date,UTR No',
  '19-11-2026,POS-55104,A55104,1100.00,16.50,2.97,1080.53,TID10442,XXXXXXXXXXXX1043,Sale,Card,19-11-2026,HDFCN26323900118',
  '19-11-2026,UPI-428193,,1550.00,0.00,0.00,1550.00,TID10442,,Sale,UPI,19-11-2026,HDFCN26323900118',
  '19-11-2026,627910123456,B88231,850.00,12.75,2.30,834.95,TID10442,XXXXXXXXXXXX6620,Sale,Card,19-11-2026,HDFCN26323900118',
].join('\n');

export default {
  id: 'w2-accounts-gst-and-settlements',
  title: 'Accounts: GST e-invoices and returns, gateway and card settlements',
  role: 'Accountant',
  roleLabel: 'Accountant',
  user: 'accountant',
  wave: 2,
  audience: 'For the accountants and the accounts staff of Nana Hospitals.',
  intro:
    'This video is about the tax and the bank. HC360 lists the invoices that need an IRN, builds the month’s GST returns, and checks the settlements of the payment gateway and the card machine against your receipts.',
  objectives: [
    'Tell which B2B invoices need an IRN, and read why the portal would refuse one.',
    'Check the month’s GST return before it is filed, and record the filing.',
    'Import the acquirer’s card and UPI settlement report, and review what does not match.',
  ],
  modules: ['billing'],
  covers: ['/billing/einvoices', '/billing/gst-returns', '/billing/reconciliation', '/billing/card-settlements'],
  setup: async ({ api }) => {
    // The hospital's GSTIN and address, and the date e-invoicing applies from, as an administrator set them.
    const admin = await api('admin');
    const facilities = await admin.get('/api/v1/masters/facilities');
    for (const f of facilities.items ?? facilities) {
      await admin.put(`/api/v1/masters/facilities/${f.id}`, {
        code: f.code,
        name: f.name,
        legalName: f.legalName,
        address: { ...f.address, line1: f.address?.line1 ?? 'Periyakulam Road', city: 'Theni', state: 'Tamil Nadu', pinCode: '625531' },
        phone: f.phone,
        email: f.email,
        website: f.website,
        gstin: HOSPITAL_GSTIN,
        pan: f.pan,
        registrationNumber: f.registrationNumber,
        nabhNumber: f.nabhNumber,
        hfrId: f.hfrId,
        letterheadNote: f.letterheadNote,
        logoFileId: f.logoFileId,
        isActive: f.isActive,
        version: f.version,
      });
      await admin.put('/api/v1/admin/settings/gst.einvoice.from', { value: '2026-11-01', facilityId: f.id, secret: false, description: null });
    }
    // Two B2B counter sales of the pharmacy.
    const pharmacist = await api('pharmacist');
    const store = (await pharmacist.get('/api/v1/inventory/stores?type=Pharmacy')).find((s) => s.code === 'OPPH');
    const [salts] = await pharmacist.get(`/api/v1/pharmacy/stock?storeId=${store.id}&search=Oral%20Rehydration&take=5`);
    const sell = (buyer) =>
      pharmacist.post('/api/v1/pharmacy/sales/counter', {
        storeId: store.id,
        patientId: null,
        customerName: buyer.legalName,
        customerPhone: null,
        prescription: null,
        lines: [{ itemId: salts.itemId, quantity: 20, batchId: null }],
        discountPercent: 0,
        payments: [{ mode: 'Cash', amount: Math.round(salts.mrp * 20), reference: null }],
        confirmControlledDrugs: false,
        buyer: { gstin: buyer.gstin, legalName: buyer.legalName, deliveryState: '33', address: buyer.address },
      });
    await sell({ gstin: '33AAACT5678K1ZZ', legalName: 'Cumbum Valley Tea Estates Pvt Ltd', address: '14 Gandhi Road, Cumbum, Theni 625516' });
    await sell({ gstin: '33AADCK4321M1ZN', legalName: 'Kamatchi Medical Stores', address: 'Bodinayakanur' });
  },
  scenes: [
    {
      title: 'GST e-invoices',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Billing' },
          say: 'Open Billing from the menu.',
        },
        {
          nav: 'GST e-invoices',
          say: 'Open GST e-invoices. Only B2B invoices with GST are listed. Bills with no GST, and sales to patients, are not.',
          after: 'Two invoices of the pharmacy need an IRN. Both are sold to a buyer with a GSTIN.',
          wait: { role: 'row', name: /NHPH26000002/ },
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /NHPH26000002/ },
          say: 'Open the first invoice.',
          after: 'HC360 shows the buyer, the GSTIN, the place of supply and the value.',
          wait: { role: 'dialog', name: /^E-invoice NHPH26000002/ },
        },
        {
          show: { role: 'button', name: 'Download e-invoice JSON' },
          say: 'Download the JSON file and upload it to the portal. Then record the acknowledgement number and the signed QR code that it gives back. Record IRN stays off until both are entered. The training server has no link to the portal, so we stop here.',
          zoom: 1.2,
        },
        {
          press: 'Escape',
          say: 'Close the invoice.',
        },
        {
          click: { role: 'row', name: /NHPH26000003/ },
          say: 'Open the second invoice.',
          after: 'HC360 says that the portal would refuse this invoice.',
          wait: { text: 'The portal would refuse this invoice', exact: false },
        },
        {
          show: { text: 'The portal would refuse this invoice', exact: false },
          say: 'HC360 makes the portal’s checks first, and lists what fails. Here, the buyer’s address needs its PIN code. The JSON file cannot be downloaded while something fails.',
          zoom: 1.3,
        },
        {
          press: 'Escape',
          say: 'Close the invoice.',
        },
      ],
    },
    {
      title: 'GST returns',
      steps: [
        {
          nav: 'GST returns',
          say: 'Open GST returns.',
          wait: { role: 'heading', name: 'GST returns' },
        },
        {
          fill: [{ label: 'Month' }, '2026-11'],
          say: 'Choose November 2026.',
          after: 'HC360 builds the returns of the hospital’s GSTIN for November 2026.',
          wait: { text: /return period 112026/ },
          zoom: 1.2,
        },
        {
          show: { text: 'Put these right before filing', exact: false },
          say: 'Read this list first. Each line is a bill that HC360 placed by an assumption. Put these right before you file.',
          zoom: 1.2,
        },
        {
          show: { role: 'heading', name: 'GSTR-3B' },
          say: 'GSTR-3B gives the taxable, exempt and credit figures. Check the input tax credit against GSTR-2B before you claim it.',
          zoom: 1.2,
        },
        {
          show: { role: 'table', name: 'B2B invoices (table 4A)' },
          say: 'GSTR-1 lists the B2B invoices by buyer and by rate. Download GSTR-1 JSON gives the file for the GSTN offline tool or the portal.',
          zoom: 1.2,
        },
        {
          show: { role: 'heading', name: 'Filing' },
          say: 'After you file on the portal, record the ARN and the date here. A month is recorded once, and corrected only with a reason.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Gateway reconciliation',
      steps: [
        {
          nav: 'Gateway reconciliation',
          say: 'Open Gateway reconciliation.',
          after: 'Nothing is waiting to be looked at.',
          wait: { text: 'Nothing to look at' },
        },
        {
          show: { role: 'combobox', name: 'Kind' },
          say: 'HC360 checks online payments and refunds against what the gateway paid to the bank. What does not match is listed worst first, by kind. For example, Paid, no receipt.',
          zoom: 1.2,
        },
        {
          click: { role: 'tab', name: 'Settlements' },
          say: 'Open Settlements.',
          after: 'Each day lists what reached the bank, the gateway’s charges and GST, and how many transactions do not match.',
          wait: { role: 'button', name: 'Fetch from the gateway' },
        },
        {
          click: { role: 'button', name: 'Fetch from the gateway' },
          say: 'HC360 reads the gateway’s settlements every hour. Fetch from the gateway reads a day at once.',
          after: 'The training server has no payment gateway, so HC360 says that it is not configured.',
          wait: { text: /Payment gateway is not configured/ },
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Card and UPI settlements',
      steps: [
        {
          nav: 'Card and UPI settlements',
          say: 'Open Card and UPI settlements.',
          after: 'Nothing is imported yet.',
          wait: { text: 'Nothing to look at' },
        },
        {
          click: { role: 'button', name: 'Import settlement report' },
          say: 'The acquirer sends a settlement report. Click Import settlement report.',
          wait: { role: 'dialog', name: 'Import a settlement report' },
        },
        {
          show: { role: 'button', name: 'Choose file' },
          say: 'Choose the report file, as CSV or Excel. HC360 finds its columns by their headings.',
          after_do: async ({ page }) => {
            await page.setInputFiles('input[type=file][aria-label="Settlement report"]', {
              name: 'hdfc-settlement-19-nov-2026.csv',
              mimeType: 'text/csv',
              buffer: Buffer.from(REPORT),
            });
          },
          after: 'The file is chosen.',
          wait: { text: 'hdfc-settlement-19-nov-2026.csv' },
        },
        {
          fill: [{ label: 'Acquirer' }, 'HDFC Bank'],
          say: 'Type the name of the acquirer.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog', name: 'Import a settlement report' }, role: 'button', name: 'Import' },
          say: 'Click Import. A transaction that was imported before is not added twice.',
          after: 'HC360 imported 3 transactions. 2 match its records, and 1 needs a look.',
          wait: { text: /Imported 3 transactions/, exact: false },
        },
        {
          click: { within: { role: 'dialog', name: 'Import a settlement report' }, role: 'button', name: 'Close' },
          say: 'Close the window.',
          after: 'The acquirer paid ₹850.00, but no receipt in HC360 records it.',
          wait: { role: 'row', name: /Settled, no receipt/ },
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: /^Actions for the transaction of/ },
          say: 'Find out why. If a counter took the payment, record it on its bill, then click Match again. Otherwise, open the actions.',
          wait: { role: 'menuitem', name: /Mark reviewed/ },
        },
        {
          click: { role: 'menuitem', name: /Mark reviewed/ },
          say: 'Choose Mark reviewed.',
          wait: { text: 'Mark this transaction reviewed?' },
        },
        {
          fill: [{ label: 'What you found or did' }, 'Asked the pharmacy counter; its receipt will be recorded.'],
          say: 'Write what you found or did. Your note is kept with the transaction.',
          zoom: 1.3,
        },
        {
          click: { role: 'button', name: 'Mark reviewed' },
          say: 'Click Mark reviewed.',
          after: 'Nothing is left to look at.',
          wait: { text: 'Nothing to look at' },
        },
      ],
    },
  ],
  recap: [
    'An invoice to a buyer with a GSTIN needs an IRN. Download its JSON, upload it to the portal, then record what the portal gives back.',
    'Read the list of what to put right before you file. Then record the ARN of the filed return.',
    'Import the acquirer’s report, and review every transaction that has no receipt or a different amount.',
  ],
  check: [
    {
      q: 'What does HC360 do when the portal would refuse an invoice?',
      a: 'It lists what fails on the invoice, and does not give the JSON file until nothing fails.',
    },
    {
      q: 'What do you do with a card transaction that has no receipt in HC360?',
      a: 'Find out why, record the missing receipt, then match again or mark it reviewed with your note.',
    },
  ],
};
