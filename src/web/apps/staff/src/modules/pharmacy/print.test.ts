import { formatDateOnly } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import type { IpIssueDetail, PharmacySaleDetail } from './api';
import {
  buildIpIssueSlipHtml,
  buildLabelsHtml,
  buildReceiptHtml,
  directionsText,
  dispensingLabelData,
  gstSummaryByRate,
} from './print';

const sale: PharmacySaleDetail = {
  id: 's1',
  invoiceNumber: 'NHPH260000123',
  type: 'Prescription',
  storeId: 'st1',
  storeName: 'OP Pharmacy',
  patientId: 'p1',
  patientUhid: 'NH0001234',
  customerName: 'Asha <Rao>',
  customerPhone: null,
  prescriptionNumber: 'RX-9',
  prescriberName: 'Dr. Mehta',
  prescriberRegistrationNumber: 'MMC 1234',
  soldAt: '2026-09-26T05:00:00Z',
  soldBy: 'Ravi',
  counsellingNotes: 'Take after food',
  discountPercent: 5,
  grossAmount: 181.5,
  discountAmount: 9.08,
  taxableAmount: 162.15,
  cgstAmount: 5.14,
  sgstAmount: 5.13,
  igstAmount: 0,
  buyerGstin: null,
  buyerLegalName: null,
  placeOfSupply: null,
  roundOff: -0.42,
  netAmount: 172,
  paidAmount: 172,
  dueAmount: 0,
  returnedAmount: 0,
  refundedAmount: 0,
  status: 'Paid',
  cancelReason: null,
  items: [
    {
      id: 'i1',
      itemId: 'm1',
      itemName: 'Amoxicillin 500',
      genericName: 'Amoxicillin',
      hsnCode: '300410',
      schedule: 'H',
      batchNumber: 'AMX1',
      expiryDate: '2027-03-31',
      quantity: 10,
      unitMrp: 2.35,
      gstRate: 12,
      grossAmount: 23.5,
      discountAmount: 1.18,
      taxableAmount: 19.93,
      cgstAmount: 1.2,
      sgstAmount: 1.19,
      igstAmount: 0,
      netAmount: 22.32,
      returnedQuantity: 0,
      isSubstitution: true,
      prescribedDrugName: 'Mox 500',
      substitutionReason: 'Out of stock',
    },
    {
      id: 'i2',
      itemId: 'm2',
      itemName: 'Pantoprazole 40',
      genericName: 'Pantoprazole',
      hsnCode: '300490',
      schedule: 'H',
      batchNumber: 'PAN7',
      expiryDate: '2027-01-31',
      quantity: 5,
      unitMrp: 2.6,
      gstRate: 12,
      grossAmount: 13,
      discountAmount: 0.65,
      taxableAmount: 11.03,
      cgstAmount: 0.66,
      sgstAmount: 0.66,
      igstAmount: 0,
      netAmount: 12.35,
      returnedQuantity: 0,
      isSubstitution: false,
      prescribedDrugName: null,
      substitutionReason: null,
    },
  ],
  payments: [
    { id: 'pay1', mode: 'Upi', amount: 172, reference: 'UTR99', receivedAt: '2026-09-26T05:00:00Z', isRefund: false },
  ],
  version: 1,
};

describe('pharmacy prints', () => {
  it('sums GST by rate from the server lines', () => {
    expect(gstSummaryByRate(sale.items)).toEqual([{ rate: 12, taxable: 30.96, cgst: 1.86, sgst: 1.85, igst: 0 }]);
  });

  it('prints a B2B invoice to another state with the buyer, the place of supply and IGST', () => {
    const html = buildReceiptHtml(
      {
        ...sale,
        buyerGstin: '32AAACH7409R1ZA',
        buyerLegalName: 'Sree Clinic',
        placeOfSupply: '32',
        cgstAmount: 0,
        sgstAmount: 0,
        igstAmount: 3.71,
        items: sale.items.map((i) => ({ ...i, igstAmount: i.cgstAmount + i.sgstAmount, cgstAmount: 0, sgstAmount: 0 })),
      },
      { name: 'Nana Hospitals', gstin: '33AABCN1234F1Z3' },
    );
    expect(html).toContain('Sree Clinic');
    expect(html).toContain('32AAACH7409R1ZA');
    expect(html).toContain('Kerala (32)');
    expect(html).toContain('<td>IGST</td>');
    expect(html).toContain('<th>IGST</th>');
    expect(html).not.toContain('<td>CGST</td>');
  });

  it("prints a registered buyer's address, and on every invoice that no tax is payable on reverse charge (CGST rule 46)", () => {
    const address = '4 FC Road, Pune 411004';
    const b2b = buildReceiptHtml(
      {
        ...sale,
        buyerGstin: '27AAACH7409R1ZA',
        buyerLegalName: 'Sree Clinic',
        buyerAddress: address,
        placeOfSupply: '27',
      },
      { name: 'Nana Hospitals', gstin: '27AABCN1234F1Z3' },
    );
    const counter = buildReceiptHtml({ ...sale, buyerAddress: address }, { name: 'Nana Hospitals' });

    expect(b2b).toContain(`<td>Buyer address</td><td class="right">${address}</td>`);
    expect(b2b).toContain('<td>Tax payable on reverse charge</td><td class="right">No</td>');
    expect(counter).not.toContain('Buyer address');
    expect(counter).toContain('<td>Tax payable on reverse charge</td><td class="right">No</td>');
  });

  it('prints an escaped GST invoice with CGST/SGST, payments and the substitution note', () => {
    const html = buildReceiptHtml(sale, { name: 'Nana Hospitals', gstin: '27AAACH9876K1Z2' });
    expect(html).toContain('size: 80mm auto');
    expect(html).toContain('NHPH260000123');
    expect(html).toContain('Asha &lt;Rao&gt; (NH0001234)');
    expect(html).not.toContain('<Rao>');
    expect(html).toContain('GSTIN 27AAACH9876K1Z2');
    expect(html).toContain('HSN 300410');
    expect(html).toContain('Paid by UPI (UTR99)');
    expect(html).toContain('Substituted with the prescriber');
    expect(html).toContain('Mox 500');
  });

  it('prints the outside prescription with the date it was written, so the invoice matches the paper', () => {
    const dated = buildReceiptHtml({ ...sale, prescriptionDate: '2026-09-23' }, { name: 'Nana Hospitals' });
    expect(dated).toContain(`<td>Prescription</td><td class="right">RX-9 dated ${formatDateOnly('2026-09-23')}</td>`);

    const dateOnly = buildReceiptHtml(
      { ...sale, prescriptionNumber: null, prescriptionDate: '2026-09-23' },
      { name: 'Nana Hospitals' },
    );
    expect(dateOnly).toContain(`<td>Prescription</td><td class="right">dated ${formatDateOnly('2026-09-23')}</td>`);

    expect(buildReceiptHtml(sale, { name: 'Nana Hospitals' })).toContain(
      '<td>Prescription</td><td class="right">RX-9</td>',
    );
  });

  it('prints the invoice as the pharmacy and canteen bills template says', () => {
    const html = buildReceiptHtml(sale, {
      name: 'Nana Hospitals',
      logo: 'data:image/png;base64,iVBORw0KGgo=',
      templates: {
        'sales-invoice': {
          letterhead: 'Printed',
          topSpaceMm: 0,
          bottomSpaceMm: 0,
          showLogo: true,
          closingNote: 'Medicines once sold are taken back only with the bill.',
          paper: null,
        },
      },
    });

    expect(html).toContain('<img class="lh-logo" src="data:image/png;base64,iVBORw0KGgo=" alt="">');
    expect(html).toContain('<div class="closing-note">Medicines once sold are taken back only with the bill.</div>');
  });

  it("leaves out the payments when the pharmacy invoice's own template does, never the GST or the prescriber (TPL-02)", () => {
    const html = buildReceiptHtml(sale, {
      name: 'Nana Hospitals',
      gstin: '27AAACH9876K1Z2',
      types: {
        'invoice.pharmacy': {
          letterhead: 'Printed',
          topSpaceMm: 0,
          bottomSpaceMm: 0,
          showLogo: true,
          closingNote: null,
          paper: null,
          hiddenSections: ['payments', 'schedule-warnings', 'tax-breakup'],
        },
      },
    });

    expect(buildReceiptHtml(sale, { name: 'Nana Hospitals' })).toContain('Paid by UPI (UTR99)');
    expect(html).not.toContain('Paid by UPI (UTR99)');
    expect(html).toContain('<td>CGST</td>');
    expect(html).toContain('GSTIN 27AAACH9876K1Z2');
    expect(html).toContain('<td>Prescription</td>');
  });

  it('prints medicines given free of cost by law with the law and the MLC entry, not as a discount', () => {
    const html = buildReceiptHtml(
      {
        ...sale,
        discountPercent: 0,
        discountAmount: sale.grossAmount,
        taxableAmount: 0,
        cgstAmount: 0,
        sgstAmount: 0,
        netAmount: 0,
        paidAmount: 0,
        payments: [],
        freeTreatmentReason: 'BNSS 2023 s.397, MLC no. NHMLC2600012',
      },
      { name: 'Nana Hospitals' },
    );
    expect(html).toContain('Free treatment by law (BNSS 2023 s.397, MLC no. NHMLC2600012)');
    expect(html).not.toContain('Discount (');
  });

  it('says in place of the IRN that a B2B invoice due one is not a valid tax invoice for the buyer, until the IRN prints', () => {
    const b2b = { ...sale, buyerGstin: '33AAACH7409R1Z8', buyerLegalName: 'Sree Clinic' };
    const letterhead = { name: 'Nana Hospitals', gstin: '33AABCN1234F1Z3' };

    const pending = buildReceiptHtml({ ...b2b, missingIrn: 'Pending' }, letterhead);
    expect(pending).toContain(
      '<div class="einvoice-due">E-invoice pending: this is not yet a valid tax invoice for the buyer (GST rule 48(5)).</div>',
    );
    expect(pending).not.toContain('Signed QR code of the e-invoice');
    expect(buildReceiptHtml({ ...b2b, missingIrn: 'IrnCancelled' }, letterhead)).toContain(
      '<div class="einvoice-due">IRN cancelled: this is not a valid tax invoice for the buyer (GST rule 48(5)).</div>',
    );

    const registered = buildReceiptHtml(
      {
        ...b2b,
        missingIrn: 'Pending',
        eInvoice: {
          irn: 'd'.repeat(64),
          ackNo: '112610087654321',
          ackDate: '2026-09-26T05:10:00Z',
          signedQrCode: 'eyJ.e30.c2ln',
          qrCodeSvg: 'data:image/svg+xml;base64,PHN2Zy8+',
        },
      },
      letterhead,
    );
    expect(registered).toContain(`IRN ${'d'.repeat(64)}`);
    expect(registered).not.toContain('class="einvoice-due"');
    expect(buildReceiptHtml(b2b, letterhead)).not.toContain('class="einvoice-due"');
  });

  it("heads an invoice issued under the pharmacy's own GSTIN with its legal name and GSTIN, not the hospital's", () => {
    const letterhead = {
      name: 'Nana Hospitals',
      legalName: 'Nana Hospitals Pvt Ltd',
      gstin: '33AAACN1234F1Z4',
      pan: 'AAACN1234F',
    };
    const own = buildReceiptHtml(
      { ...sale, seller: { gstin: '33AABCP5678G1ZB', legalName: 'Test Pharmacy LLP', tradeName: 'Nana Pharmacy' } },
      letterhead,
    );
    expect(own).toContain('Nana Pharmacy (Test Pharmacy LLP)');
    expect(own).toContain('GSTIN 33AABCP5678G1ZB');
    expect(own).toContain('PAN AABCP5678G');
    expect(own).not.toContain('33AAACN1234F1Z4');

    // An invoice issued before the pharmacy registered keeps the hospital's.
    const before = buildReceiptHtml(sale, letterhead);
    expect(before).toContain('GSTIN 33AAACN1234F1Z4');
    expect(before).not.toContain('Test Pharmacy LLP');
  });

  it("prints a ward issue under the pharmacy's own GSTIN as its tax invoice, with its GST by rate", () => {
    const letterhead = { name: 'Nana Hospitals', gstin: '33AAACN1234F1Z4' };
    const issue = {
      id: 'i1',
      number: 'NHIPI27000001',
      storeId: 's1',
      patient: { id: 'p1', uhid: 'NHU27000001', fullName: 'Ravi Kumar' },
      admissionId: 'a1',
      wardIndentId: null,
      queueEntryId: null,
      issuedAt: '2027-01-04T06:30:00Z',
      issuedBy: 'Priya',
      totalAmount: 112,
      lines: [
        {
          id: 'l1',
          itemId: 'm1',
          itemName: 'Paracetamol 500',
          batchNumber: 'B1',
          expiryDate: null,
          quantity: 10,
          unitMrp: 11.2,
          unitPrice: 11.2,
          amount: 112,
          returnedQuantity: 0,
          chargeId: null,
          gstRate: 12,
          taxableAmount: 100,
          cgstAmount: 6,
          sgstAmount: 6,
        },
      ],
      returns: [],
    } as unknown as IpIssueDetail;

    const own = buildIpIssueSlipHtml(
      { ...issue, seller: { gstin: '33AABCP5678G1ZB', legalName: 'Test Pharmacy LLP', tradeName: null } },
      letterhead,
    );
    expect(own).toContain('Tax invoice: ward issue');
    // The patient's name and UHID each have a place of their own on the slip.
    expect(own).toContain('<td>Patient</td><td><b>Ravi Kumar</b></td><td>UHID</td><td><b>NHU27000001</b></td>');
    expect(own).toContain('GSTIN 33AABCP5678G1ZB');
    expect(own).toContain('collected on the IP bill for Test Pharmacy LLP');
    expect(own).toContain('<th>GST rate</th>');

    const before = buildIpIssueSlipHtml(issue, letterhead);
    expect(before).toContain('Ward issue slip');
    expect(before).not.toContain('GST rate');
  });

  it('marks cancelled invoices', () => {
    expect(
      buildReceiptHtml({ ...sale, status: 'Cancelled', cancelReason: 'Wrong patient' }, { name: 'Nana Hospitals' }),
    ).toContain('CANCELLED: Wrong patient');
  });

  it('prints one 50 × 25 mm label per medicine', () => {
    const html = buildLabelsHtml(
      [
        {
          patientName: 'Asha Rao',
          drugName: 'Amoxicillin 500',
          quantity: 10,
          unit: 'TAB',
          directions: '1 tab · thrice a day',
          batchNumber: 'AMX1',
          expiryDate: '2027-03-31',
          dispensedOn: '2026-09-26',
        },
        { patientName: 'Asha Rao', drugName: 'Pantoprazole 40', quantity: 5, dispensedOn: '2026-09-26' },
      ],
      'Nana Hospitals',
    );
    expect(html).toContain('size: 50mm 25mm');
    expect(html.match(/class="label"/g)).toHaveLength(2);
    expect(html).toContain('Amoxicillin 500 × 10 TAB');
    expect(html).toContain('Exp Mar 2027');
  });

  it('gives a label printer the same facts as the label page', () => {
    expect(
      dispensingLabelData(
        {
          patientName: 'Asha Rao',
          drugName: 'Amoxicillin 500',
          quantity: 10,
          unit: 'TAB',
          directions: '1 tab · thrice a day',
          batchNumber: 'AMX1, AMX2',
          expiryDate: '2027-03-31',
          dispensedOn: '2026-09-26',
        },
        'Nana Hospitals',
      ),
    ).toEqual({
      patientName: 'Asha Rao',
      medicine: 'Amoxicillin 500',
      quantity: '10 TAB',
      directions: '1 tab · thrice a day',
      batch: 'AMX1, AMX2',
      expiry: '2027-03-31',
      dispensedOn: '2026-09-26',
      hospital: 'Nana Hospitals',
    });
    expect(
      dispensingLabelData({ patientName: 'Asha Rao', drugName: 'ORS', quantity: 2, dispensedOn: '2026-09-26' }, ''),
    ).toMatchObject({ directions: null, batch: null, expiry: null, hospital: null, quantity: '2' });
  });

  it('writes directions in plain words', () => {
    expect(
      directionsText({ dose: '1 tab', frequency: 'Twice a day', durationDays: 5, instructions: ' after food ' }),
    ).toBe('1 tab · Twice a day · 5 days · after food');
    expect(directionsText({ dose: '5 ml', durationDays: 1 })).toBe('5 ml · 1 day');
  });
});
