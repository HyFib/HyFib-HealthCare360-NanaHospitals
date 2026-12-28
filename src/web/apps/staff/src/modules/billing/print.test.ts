import { DEFAULT_PRINT_TEMPLATE, formatInr, type Letterhead, type PrintTemplate } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import type { BillDetail, BillLineDto, ReceiptDto, RefundDto } from './api';
import type { BillHead, RunningBill, RunningBillLine } from './ipApi';
import {
  billInWords,
  billPayMode,
  billTitle,
  buildCounterBillHtml,
  buildProvisionalBillHtml,
  buildReceiptHtml,
  buildRefundVoucherHtml,
} from './print';

const facility: Letterhead = {
  name: 'Nana Hospitals',
  legalName: 'Nana Hospitals Pvt Ltd',
  address: '12 MG Road, Pune, Maharashtra, 411001',
  gstin: '27AAACN1234F1Z5',
  pan: 'AAACN1234F',
  phone: '+912012345678',
};

const stationery: PrintTemplate = {
  ...DEFAULT_PRINT_TEMPLATE,
  letterhead: 'Preprinted',
  topSpaceMm: 40,
  closingNote: 'Subject to Pune jurisdiction.',
};

function billLine(overrides: Partial<BillLineDto> = {}): BillLineDto {
  return {
    id: 'l1',
    chargeId: 'c1',
    serviceItemId: 's1',
    serviceCode: 'CONS-NEW',
    description: 'Consultation',
    category: 'Consultation',
    sacCode: '999312',
    quantity: 1,
    unitPrice: 500,
    grossAmount: 500,
    packageCoveredAmount: 0,
    tariffDiscountAmount: 0,
    lineDiscountAmount: 0,
    billDiscountShare: 0,
    taxRate: 0,
    taxableAmount: 500,
    cgstAmount: 0,
    sgstAmount: 0,
    igstAmount: 0,
    netAmount: 500,
    isDiscountAllowed: true,
    isPayerPayable: true,
    practitionerId: null,
    practitionerName: 'Dr. Asha Rao',
    departmentId: null,
    serviceDate: '2026-09-25T06:30:00Z',
    isReturn: false,
    ...overrides,
  };
}

function bill(overrides: Partial<BillDetail> = {}): BillDetail {
  return {
    id: 'b1',
    billNumber: 'NHOB260000001',
    type: 'OutPatient',
    isFinalBill: false,
    status: 'Paid',
    facilityId: 'f1',
    patientId: 'p1',
    uhid: 'NH26000123',
    patientName: 'Ravi Kumar',
    visitId: 'v1',
    admissionId: null,
    ipAccountId: null,
    payerType: 'Self',
    payerId: null,
    payerName: null,
    tariffPlanId: null,
    tariffPlanName: 'General',
    policyId: null,
    preAuthorizationId: null,
    coPayPercent: 0,
    payerCoverageLimit: null,
    billDiscountPercent: null,
    billDiscountValue: null,
    discountReason: null,
    approvedDiscountAmount: 0,
    grossAmount: 500,
    packageCoveredAmount: 0,
    tariffDiscountAmount: 0,
    lineDiscountAmount: 0,
    billDiscountAmount: 0,
    discountAmount: 0,
    taxableAmount: 500,
    cgstAmount: 0,
    sgstAmount: 0,
    igstAmount: 0,
    placeOfSupply: null,
    isInterState: false,
    taxAmount: 0,
    roundOffAmount: 0,
    netAmount: 500,
    payerAmount: 0,
    patientAmount: 500,
    coPayAmount: 0,
    nonPayableAmount: 0,
    paidAmount: 500,
    refundedAmount: 0,
    creditAmount: 0,
    dueAmount: 0,
    refundableAmount: 0,
    payerSettledAmount: 0,
    payerDisallowedAmount: 0,
    isTaxInvoice: false,
    createdAt: '2026-09-25T06:30:00Z',
    finalizedAt: '2026-09-25T06:35:00Z',
    cancelledAt: null,
    cancelReason: null,
    notes: null,
    lines: [billLine()],
    receipts: [
      {
        id: 'r1',
        receiptNumber: 'NHRC260000001',
        purpose: 'BillPayment',
        amount: 500,
        modes: 'Cash + Upi',
        receivedAt: '2026-09-25T06:36:00Z',
      },
    ],
    refunds: [],
    creditNotes: [],
    pendingDiscount: null,
    package: null,
    version: 3,
    ...overrides,
  };
}

describe('bill prints', () => {
  it('calls an exempt bill a bill of supply and a taxed one a tax invoice', () => {
    expect(billTitle(bill())).toBe('Bill of supply');
    expect(billTitle(bill({ isTaxInvoice: true }))).toBe('Tax invoice');
    expect(billTitle(bill({ type: 'InPatient', isFinalBill: true }))).toBe('Bill of supply · IP final bill');
    expect(billTitle(bill({ status: 'Draft' }))).toBe('Estimate (draft bill)');
  });

  it('says which of the two bills of a visit it is, on the bill and on the reception copy', () => {
    const line = bill().lines[0]!;
    const tests = bill({
      opKind: 'Investigation',
      lines: [{ ...line, category: 'Laboratory', description: 'Complete blood count' }],
    });
    expect(billTitle(bill({ opKind: 'Consultation' }))).toBe('Bill of supply · Consultation bill');
    expect(billTitle(tests)).toBe('Bill of supply · Investigation bill');
    // A dressing alone goes on the consultation's bill, but nothing on it is a consultation.
    expect(billTitle(bill({ opKind: 'Consultation', lines: [{ ...line, category: 'Procedure' }] }))).toBe(
      'Bill of supply · OP bill',
    );
    expect(buildCounterBillHtml(tests, facility)).toContain('Reception copy · Investigation bill');
  });

  it('prints the hospital GSTIN, SAC codes, payments and the amount in words on the 80 mm bill', () => {
    const html = buildCounterBillHtml(bill(), facility);
    expect(html).toContain('GSTIN 27AAACN1234F1Z5');
    expect(html).toContain('SAC 999312');
    expect(html).toContain('Rupees Five Hundred Only');
    expect(html).toContain('Cash + UPI');
    expect(html).toContain('size: 80mm auto');
  });

  it('ends the 80 mm bill with the reception copy, which nobody signs', () => {
    const held = buildCounterBillHtml(
      bill({ status: 'PartiallyPaid', paidAmount: 200, dueAmount: 300, visitNumber: 'NHV260000903' }),
      facility,
    );
    const [patients, receptions, ...more] = held.split('<div class="reception">');
    expect(more).toEqual([]);
    expect(patients).toContain('Get well soon');
    expect(receptions).toContain('Reception copy');
    for (const [label, value] of [
      ['Bill no.', 'NHOB260000001'],
      ['Patient', 'Ravi Kumar (UHID NH26000123)'],
      ['OPD no.', 'NHV260000903'],
      ['Pay mode', 'Hold'],
      ['Net amount', formatInr(500)],
      ['Paid', formatInr(200)],
      ['Balance due', formatInr(300)],
    ]) {
      expect(receptions).toContain(`<tr><td>${label}</td><td class="right">${value}</td></tr>`);
    }
    expect(held).not.toMatch(/signature of patient/i);

    for (const status of ['Draft', 'Cancelled'] as const) {
      expect(buildCounterBillHtml(bill({ status }), facility)).not.toContain('Reception copy');
    }
  });

  it('says in words what the totals end on', () => {
    const held = bill({ status: 'PartiallyPaid', netAmount: 800, patientAmount: 800, paidAmount: 500, dueAmount: 300 });
    const html = buildCounterBillHtml(held, facility);
    expect(html).toContain('<div class="words">Balance due: Rupees Three Hundred Only</div>');
    expect(html).not.toContain('Rupees Eight Hundred Only');
    expect(billInWords(bill())).toBe('Paid by patient: Rupees Five Hundred Only');
    expect(billInWords(bill({ status: 'Finalized', paidAmount: 0, dueAmount: 500 }))).toBe(
      'Payable by patient: Rupees Five Hundred Only',
    );
    expect(billInWords(bill({ status: 'Draft', paidAmount: 0, dueAmount: 0 }))).toBe(
      'Payable by patient: Rupees Five Hundred Only',
    );
  });

  it("calls a self-paying patient's OP bill full paid, or on hold while any of it is due", () => {
    expect(billPayMode(bill())).toBe('Full paid');
    expect(billPayMode(bill({ status: 'PartiallyPaid', paidAmount: 200, dueAmount: 300 }))).toBe('Hold');
    expect(billPayMode(bill({ status: 'Finalized', paidAmount: 0, dueAmount: 500 }))).toBe('Hold');
    expect(billPayMode(bill({ type: 'InPatient' }))).toBeNull();
    expect(billPayMode(bill({ payerType: 'Insurance', payerName: 'Star Health' }))).toBeNull();
    for (const status of ['Draft', 'Cancelled', 'Refunded'] as const) {
      expect(billPayMode(bill({ status }))).toBeNull();
    }
    expect(buildCounterBillHtml(bill(), facility)).toContain('<td>Pay mode</td><td class="right">Full paid</td>');
  });

  it('shows the GST rate of taxed services and the CGST and SGST totals', () => {
    const taxed = billLine({
      taxRate: 18,
      taxableAmount: 1000,
      cgstAmount: 90,
      sgstAmount: 90,
      igstAmount: 0,
      netAmount: 1180,
      grossAmount: 1000,
      unitPrice: 1000,
    });
    const html = buildCounterBillHtml(
      bill({ isTaxInvoice: true, lines: [taxed], cgstAmount: 90, sgstAmount: 90, taxAmount: 180 }),
      facility,
    );
    expect(html).toContain('GST 18%');
    expect(html).toContain('<td>CGST</td>');
    expect(html).toContain('Tax invoice');
  });

  it('bills a payer registered in another state IGST, with the place of supply', () => {
    const taxed = billLine({
      taxRate: 18,
      taxableAmount: 1000,
      cgstAmount: 0,
      sgstAmount: 0,
      igstAmount: 180,
      netAmount: 1180,
    });
    const html = buildCounterBillHtml(
      bill({
        isTaxInvoice: true,
        lines: [taxed],
        cgstAmount: 0,
        sgstAmount: 0,
        igstAmount: 180,
        taxAmount: 180,
        placeOfSupply: '32',
        isInterState: true,
      }),
      facility,
    );
    expect(html).toContain('<td>IGST</td>');
    expect(html).not.toContain('<td>CGST</td>');
    expect(html).toContain('<td>Place of supply</td><td class="right">Kerala (32)</td>');
  });

  it('prints a bill free of cost by law with the law and the MLC entry, and nothing to pay', () => {
    const html = buildCounterBillHtml(
      bill({
        status: 'Paid',
        lines: [billLine({ netAmount: 0, taxableAmount: 0 })],
        netAmount: 0,
        patientAmount: 0,
        paidAmount: 0,
        dueAmount: 0,
        freeTreatmentReason: 'BNSS 2023 s.397, MLC no. NHMLC2600012',
        freeTreatmentAmount: 500,
      }),
      facility,
    );
    expect(html).toContain(
      `<td>Less: free treatment by law (BNSS 2023 s.397, MLC no. NHMLC2600012)</td><td class="num">${formatInr(-500)}</td>`,
    );
    expect(html).not.toMatch(/sexual|acid|rape/i);
  });

  it("prints an implant's brand, maker, batch, specification, MRP and NPPA ceiling beneath it", () => {
    const html = buildCounterBillHtml(
      bill({
        lines: [
          billLine({
            serviceCode: 'OT-IMPLANT',
            description: 'Implant: Knee system',
            unitPrice: 57456,
            netAmount: 57456,
            device: {
              brand: 'Attune',
              manufacturer: 'DePuy Synthes',
              specification: 'Primary total knee, cobalt-chromium',
              batch: 'K1',
              serial: 'SN-1',
              mrp: 60000,
              ceilingPrice: 57456,
            },
          }),
        ],
      }),
      facility,
    );
    expect(html).toContain(
      `<td colspan="2" class="small">Brand Attune · made or imported by DePuy Synthes · Batch K1 · S/N SN-1 · Primary total knee, cobalt-chromium · MRP ${formatInr(60000)} · NPPA ceiling price ${formatInr(57456)}</td>`,
    );
  });

  it("lists a stay's services under the provisional bill's heads, each with its total, and an OP bill's as they come", () => {
    const service = (head: BillHead, description: string, amount: number) => ({
      ...bill({}).lines[0]!,
      id: description,
      description,
      grossAmount: amount,
      netAmount: amount,
      head,
    });
    const html = buildCounterBillHtml(
      bill({
        type: 'InPatient',
        isFinalBill: true,
        lines: [
          service('Rooms', 'General ward bed', 3000),
          service('Pharmacy', 'Paracetamol 650', 31.5),
          service('General', 'Consultant visit', 600),
          service('Rooms', 'Nursing care', 800),
        ],
      }),
      facility,
    );
    expect([...html.matchAll(/class="head">([^<]+)</g)].map((m) => m[1])).toEqual(['General', 'Pharmacy', 'Rooms']);
    for (const [label, amount] of [
      ['General total', 600],
      ['Issued to the ward', 31.5],
      ['Rooms total', 3800],
    ] as const) {
      expect(html).toContain(`<tr class="head-total"><td>${label}</td><td class="num">${formatInr(amount)}</td></tr>`);
    }
    expect(buildCounterBillHtml(bill({}), facility)).not.toContain('class="head"');
  });

  it('marks returns and cancelled bills', () => {
    const html = buildCounterBillHtml(
      bill({
        status: 'Cancelled',
        cancelReason: 'Wrong patient',
        cancelledAt: '2026-09-25T07:00:00Z',
        lines: [billLine({ isReturn: true, grossAmount: -100, netAmount: -100 })],
      }),
      facility,
    );
    expect(html).toContain('(return)');
    expect(html).toContain('CANCELLED');
  });

  it('escapes everything that comes from records', () => {
    const html = buildCounterBillHtml(bill({ patientName: '<script>alert(1)</script>' }), facility);
    expect(html).not.toContain('<script>alert');
    expect(html).toContain('&lt;script&gt;');
  });

  it('says in place of the IRN that a bill due one is not a valid tax invoice for the buyer, until the IRN prints', () => {
    const taxed = { isTaxInvoice: true, payerName: 'Malabar Traders Ltd' };
    const pending = buildCounterBillHtml(bill({ ...taxed, missingIrn: 'Pending' }), facility);
    expect(pending).toContain(
      '<div class="einvoice-due">E-invoice pending: this is not yet a valid tax invoice for the buyer (GST rule 48(5)).</div>',
    );
    expect(pending).not.toContain('Signed QR code of the e-invoice');

    const cancelled = buildCounterBillHtml(bill({ ...taxed, missingIrn: 'IrnCancelled' }), facility);
    expect(cancelled).toContain(
      '<div class="einvoice-due">IRN cancelled: this is not a valid tax invoice for the buyer (GST rule 48(5)).</div>',
    );

    const registered = buildCounterBillHtml(
      bill({
        ...taxed,
        missingIrn: 'Pending',
        eInvoice: {
          irn: 'b'.repeat(64),
          ackNo: '112610087654321',
          ackDate: '2026-09-25T07:00:00Z',
          signedQrCode: 'eyJ.e30.c2ln',
          qrCodeSvg: 'data:image/svg+xml;base64,PHN2Zy8+',
        },
      }),
      facility,
    );
    expect(registered).toContain(`IRN ${'b'.repeat(64)}`);
    expect(registered).not.toContain('class="einvoice-due"');
    expect(buildCounterBillHtml(bill(taxed), facility)).not.toContain('class="einvoice-due"');
  });
});

describe("the family's provisional bill", () => {
  const line = (head: BillHead, description: string, netAmount: number, more: Partial<RunningBillLine> = {}) =>
    ({
      chargeId: description,
      serviceDate: '2026-09-23T06:30:00Z',
      serviceCode: description,
      description,
      category: 'Miscellaneous',
      quantity: 1,
      unitPrice: netAmount,
      netAmount,
      status: 'Unbilled',
      billId: null,
      practitionerName: null,
      isReturn: false,
      head,
      ...more,
    }) satisfies RunningBillLine;
  const stay = {
    admissionNumber: 'NHIP26000052',
    lines: [
      line('General', 'ICU bed', 6000),
      line('General', 'Nursing care', 400),
      line('General', 'Nursing care', 400, { serviceDate: '2026-09-25T06:30:00Z' }),
      line('Laboratory', 'Complete blood count', 350),
      line('Pharmacy', 'Paracetamol 650', 40.1),
      line('Rooms', 'General ward bed', 1500),
      line('Imaging', 'Chest X-ray', 500),
    ],
    netTotal: 9190.1,
    discountTotal: 0,
    depositBalance: 5000,
    estimatedBalance: 4190.1,
    estimatedPatientPayable: 9190.1,
    pharmacyCredits: [{ invoiceNumber: 'NHPH260000077', soldAt: '2026-09-24T06:30:00Z', net: 300, paid: 60, due: 240 }],
  } as unknown as RunningBill;
  const account = {
    patientName: 'Ravi Kumar',
    uhid: 'NH26000123',
    admittedAt: '2026-09-23T04:30:00Z',
    attendingPractitionerName: 'Dr. R. Arun',
  };
  const print = (changes: Partial<RunningBill> = {}) =>
    buildProvisionalBillHtml({ ...stay, ...changes }, account, facility, '2026-09-25T08:00:00Z');

  it("totals each of the hospital's heads in the abstract, with the pharmacy's two kinds apart", () => {
    const html = print();
    expect(
      [...html.matchAll(/<tr class="head"><td colspan="5">([^<]+)<|<h3>([^<]+)</g)].map((m) => m[1] ?? m[2]),
    ).toEqual(['General', 'Lab', 'Pharmacy', 'Rooms', 'X-ray and scan', 'Abstract']);
    const abstract = html.slice(html.indexOf('<h3>Abstract</h3>'));
    for (const [label, amount] of [
      ['General', 6800],
      ['Lab', 350],
      ['Pharmacy: issued to the ward', 40.1],
      ['Pharmacy: counter credit bills', 240],
      ['Rooms', 1500],
      ['X-ray and scan', 500],
      ['Total', 9430.1],
    ] as const) {
      expect(abstract).toContain(`<td>${label}</td><td class="num">${formatInr(amount)}</td>`);
    }
    expect(html).toContain('NHPH260000077');
    // The two days' nursing is one row, with its days and quantity.
    expect(html.split('<td>Nursing care</td>')).toHaveLength(2);
    expect(html).toContain(`<td>Nursing care</td><td class="num">2</td>`);
  });

  it('says nothing of the advance or the balance, nor of a discount there is none of', () => {
    expect(print()).not.toMatch(/advance|balance|discount/i);
    expect(print({ pharmacyCredits: [] })).not.toContain('Pharmacy counter credit bill');
  });

  it("shows the payer's share, and what the family is to pay with its counter bills", () => {
    const html = print({
      insurance: { payerName: 'Star Health', payerShare: 9000 } as RunningBill['insurance'],
      estimatedPatientPayable: 190.1,
    });
    expect(html).toContain(`<td>Estimated share of Star Health</td><td class="num">${formatInr(9000)}</td>`);
    expect(html).toContain(formatInr(430.1));
  });
});

describe('receipt prints', () => {
  const receipt: ReceiptDto = {
    id: 'r1',
    receiptNumber: 'NHRC260000001',
    purpose: 'BillPayment',
    patientId: 'p1',
    uhid: 'NH26000123',
    patientName: 'Ravi Kumar',
    billId: 'b1',
    billNumber: 'NHOB260000001',
    ipAccountId: null,
    amount: 1250.5,
    source: 'Counter',
    counter: 'OPD Counter 1',
    receivedByName: 'Meena',
    receivedAt: '2026-09-25T06:36:00Z',
    notes: null,
    payments: [
      {
        mode: 'Card',
        amount: 1000,
        reference: null,
        cardLast4: '4242',
        cardNetwork: 'Visa',
        chequeNumber: null,
        chequeBank: null,
        chequeDate: null,
      },
      {
        mode: 'Cash',
        amount: 250.5,
        reference: null,
        cardLast4: null,
        cardNetwork: null,
        chequeNumber: null,
        chequeBank: null,
        chequeDate: null,
      },
    ],
  };

  it('ends an advance receipt with the reception copy, and leaves a bill payment to its bill', () => {
    const advance: ReceiptDto = {
      ...receipt,
      purpose: 'Deposit',
      billId: null,
      billNumber: null,
      admissionNumber: 'NHIP26000052',
    };
    for (const format of ['Receipt80', 'A4'] as const) {
      const strip = buildReceiptHtml(advance, facility, format).split('<div class="reception">')[1];
      expect(strip).toContain('NHRC260000001');
      expect(strip).toContain('Ravi Kumar (UHID NH26000123)');
      expect(strip).toContain('<td>IPD no.</td><td class="right">NHIP26000052</td>');
      expect(strip).toContain(`<td>Total received</td><td class="right">${formatInr(1250.5)}</td>`);
      expect(strip).toContain('<td>Received by</td><td class="right">Meena</td>');
      expect(buildReceiptHtml(receipt, facility, format)).not.toContain('Reception copy');

      // What the family has paid so far, and the surgery's approximate cost in the hospital's words once it is estimated.
      const paid = { ...advance, advancesPaid: 60_000 };
      expect(buildReceiptHtml(paid, facility, format)).toContain('Advance paid so far');
      expect(buildReceiptHtml(paid, facility, format)).not.toContain('approx');
      const estimated = buildReceiptHtml({ ...paid, surgeryEstimate: 400_000 }, facility, format);
      expect(estimated).toMatch(/Estimated surgery cost \(approx\.\).+4,00,000\.00/);
      expect(estimated).toMatch(/Balance \(approx\.\).+3,40,000\.00/);
      expect(estimated).toContain('may increase or decrease');
      expect(buildReceiptHtml(receipt, facility, format)).not.toContain('Advance paid so far');
    }
  });

  it('prints each mode with its evidence and the total in words', () => {
    const html = buildReceiptHtml(receipt, facility, 'Receipt80');
    expect(html).toContain('Visa ending 4242');
    expect(html).toContain('Rupees One Thousand Two Hundred Fifty and Fifty Paise Only');
    expect(html).toContain('NHOB260000001');
    expect(html).toContain('size: 80mm auto');
  });

  it('shows money a reversal took back, and what the receipt holds after it, in both formats', () => {
    const reversed: ReceiptDto = {
      ...receipt,
      reversedAmount: 1000,
      reversals: [
        {
          id: 'rv-1',
          number: 'NHRR260000004',
          amount: 1000,
          reason: 'NotSettled',
          note: 'The acquirer reports the sale was never settled.',
          requestedByName: 'Meena',
          approvedByName: 'Ravi',
          reversedAt: '2026-09-26T05:00:00Z',
          causedById: null,
        },
      ],
    };

    for (const format of ['Receipt80', 'A4'] as const) {
      const html = buildReceiptHtml(reversed, facility, format);
      expect(html).toContain('Not received: NHRR260000004');
      expect(html).toContain('Received, after reversals');
      expect(html).toContain('₹250.50');
    }
    expect(buildReceiptHtml(receipt, facility, 'A4')).not.toContain('Not received');
  });

  it('on pre-printed stationery keeps the tax ids and the title, and leaves room for the letterhead', () => {
    const html = buildReceiptHtml(receipt, { ...facility, templates: { receipt: stationery } }, 'A4');

    expect(html).toContain('@page { size: A4; margin: 52mm 12mm 12mm; }');
    expect(html).toContain('GSTIN 27AAACN1234F1Z5 · PAN AAACN1234F');
    expect(html).toContain('<div class="h-title">Payment receipt</div>');
    expect(html).not.toContain('Nana Hospitals Pvt Ltd');
    expect(html).not.toContain('12 MG Road');
    expect(html).toContain('<div class="closing-note">Subject to Pune jurisdiction.</div>');
  });

  it('prints the letterhead on the 80 mm roll, which is never pre-printed, and the bills template only for bills', () => {
    const html = buildCounterBillHtml(bill(), { ...facility, templates: { bill: stationery } });

    expect(html).toContain('<header class="lh compact">');
    expect(html).toContain('Nana Hospitals Pvt Ltd');
    expect(html).toContain('margin: 2mm 4mm;');
    expect(html).toContain('<div class="closing-note">Subject to Pune jurisdiction.</div>');
    expect(buildReceiptHtml(receipt, { ...facility, templates: { bill: stationery } }, 'A4')).not.toContain(
      'closing-note">',
    );
  });

  it('titles IP advances as advance receipts', () => {
    expect(buildReceiptHtml({ ...receipt, purpose: 'Deposit', billNumber: null }, facility, 'A4')).toContain(
      'Advance receipt (in-patient)',
    );
  });

  it("leaves out the amount in words, the notes and the signature lines when the receipt's template does (TPL-02)", () => {
    const noted: ReceiptDto = { ...receipt, notes: 'Paid by the employer.' };
    const words = 'Rupees One Thousand Two Hundred Fifty and Fifty Paise Only';
    const plain: PrintTemplate = {
      ...DEFAULT_PRINT_TEMPLATE,
      hiddenSections: ['amount-in-words', 'notes', 'signature-lines'],
    };
    const own = { ...facility, types: { 'receipt.payment': plain } };

    for (const format of ['Receipt80', 'A4'] as const) {
      const usual = buildReceiptHtml(noted, facility, format);
      expect(usual).toContain(words);
      expect(usual).toContain('Paid by the employer.');

      const html = buildReceiptHtml(noted, own, format);
      expect(html).not.toContain(words);
      expect(html).not.toContain('Paid by the employer.');
      expect(html).toContain('Total received');
      expect(html).toContain('GSTIN 27AAACN1234F1Z5');
    }
    expect(buildReceiptHtml(noted, facility, 'A4')).toContain('Authorised signatory');
    expect(buildReceiptHtml(noted, own, 'A4')).not.toContain('Authorised signatory');
  });
});

describe('refund voucher prints', () => {
  const refund: RefundDto = {
    id: 'rf-1',
    refundNumber: 'NHRF260000042',
    purpose: 'Bill',
    patientId: 'pt-1',
    uhid: 'NH26000123',
    patientName: 'Asha Devi',
    billId: 'bill-1',
    ipAccountId: null,
    amount: 500,
    reason: 'Bill cancelled: test not done',
    status: 'Paid',
    requestedByName: 'Priya Kulkarni',
    requestedAt: '2026-11-01T10:00:00Z',
    decidedBy: 'u-2',
    decidedAt: '2026-11-01T11:00:00Z',
    decisionRemarks: null,
    mode: 'Cash',
    reference: null,
    paidAt: '2026-11-01T11:30:00Z',
    advanceId: null,
  };

  it("prints with the refund vouchers' own template, which may leave out the amount in words but never the signatures (TPL-02)", () => {
    const own: PrintTemplate = {
      ...DEFAULT_PRINT_TEMPLATE,
      closingNote: 'Refunds are paid to the patient or the attendant named on the bill.',
      hiddenSections: ['amount-in-words', 'signature-lines'],
    };
    const usual = buildRefundVoucherHtml(refund, facility);
    const html = buildRefundVoucherHtml(refund, {
      ...facility,
      templates: { receipt: stationery },
      types: { 'receipt.refund': own },
    });

    expect(usual).toContain('Rupees Five Hundred Only');
    expect(html).not.toContain('Rupees Five Hundred Only');
    expect(html).toContain(
      '<div class="closing-note">Refunds are paid to the patient or the attendant named on the bill.</div>',
    );
    expect(html).not.toContain('Subject to Pune jurisdiction.');
    expect(html).toContain('Received by (patient / attendant)');
    expect(html).toContain('NHRF260000042');
  });
});
