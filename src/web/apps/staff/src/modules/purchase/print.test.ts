import { DEFAULT_PRINT_TEMPLATE, type Letterhead, type PrintTemplate } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import type { GoodsReceiptDetail, PurchaseOrderDetail } from './api';
import { buildGoodsReceiptHtml, buildPurchaseOrderHtml } from './print';

const amounts = {
  grossAmount: 600,
  discountAmount: 0,
  taxableAmount: 600,
  cgstAmount: 36,
  sgstAmount: 36,
  igstAmount: 0,
  roundOff: 0,
  netAmount: 672,
};

const order: PurchaseOrderDetail = {
  ...amounts,
  id: 'po-1',
  number: 'PO2600142',
  vendorId: 'v-1',
  vendorName: 'Shree Ganesh Pharma Distributors',
  vendorGstin: '27AAKFS1234L1Z5',
  storeId: 's-1',
  storeName: 'OP pharmacy',
  requisitionId: null,
  orderDate: '2026-12-01',
  expectedDeliveryDate: '2026-12-05',
  isInterState: false,
  paymentTermsDays: 30,
  remarks: null,
  status: 'Approved',
  reviewNote: null,
  approvedAt: '2026-12-01T09:00:00Z',
  sentAt: null,
  closedAt: null,
  closeReason: null,
  lines: [
    {
      id: 'pol-1',
      itemId: 'i-1',
      itemName: 'Paracetamol 500 mg tablet',
      purchaseUnit: 'Strip',
      quantity: 50,
      freeQuantity: 0,
      rate: 12,
      discountPercent: 0,
      gstRate: 12,
      taxableAmount: 600,
      cgstAmount: 36,
      sgstAmount: 36,
      igstAmount: 0,
      lineTotal: 672,
      receivedQuantity: 0,
      pendingQuantity: 50,
      receivedFreeQuantity: 0,
    },
  ],
  version: 2,
};

const receipt: GoodsReceiptDetail = {
  ...amounts,
  id: 'grn-1',
  number: 'GRN2600098',
  vendorId: 'v-1',
  vendorName: 'Shree Ganesh Pharma Distributors',
  vendorGstin: '27AAKFS1234L1Z5',
  storeId: 's-1',
  storeName: 'OP pharmacy',
  purchaseOrderId: 'po-1',
  vendorInvoiceNumber: 'SGP/26-27/1873',
  vendorInvoiceDate: '2026-12-04',
  receivedOn: '2026-12-04',
  isInterState: false,
  status: 'Posted',
  remarks: null,
  postedAt: '2026-12-04T11:00:00Z',
  lines: [
    {
      id: 'grl-1',
      itemId: 'i-1',
      itemName: 'Paracetamol 500 mg tablet',
      purchaseOrderLineId: 'pol-1',
      batchNumber: 'PCM2611',
      manufactureDate: '2026-06-01',
      expiryDate: '2028-05-31',
      quantity: 50,
      freeQuantity: 0,
      rate: 12,
      mrp: 20,
      discountPercent: 0,
      gstRate: 12,
      taxableAmount: 600,
      cgstAmount: 36,
      sgstAmount: 36,
      igstAmount: 0,
      lineTotal: 672,
      baseQuantity: 500,
      unitCost: 1.344,
      unitMrp: 2,
      stockBatchId: 'b-1',
    },
  ],
  version: 3,
  vendorInvoiceAmount: 672,
  approvalWaitingSince: null,
  transportAmount: 0,
  transportGstRate: 0,
  transportGstAmount: 0,
};

const note = (closingNote: string): PrintTemplate => ({ ...DEFAULT_PRINT_TEMPLATE, closingNote });

describe('purchase prints', () => {
  it("print the order and the goods receipt each with its own template, else the purchase documents' (TPL-07)", () => {
    const letterhead: Letterhead = {
      name: 'Nana Hospitals',
      gstin: '27AAACN1234F1Z5',
      templates: { purchase: note('Purchase documents of Nana Hospitals.') },
      types: { 'purchase.order': note('Quote this order number on every invoice.') },
    };

    const po = buildPurchaseOrderHtml(order, letterhead);
    expect(po).toContain('<div class="closing-note">Quote this order number on every invoice.</div>');
    expect(po).toContain('GSTIN 27AAACN1234F1Z5');

    const grn = buildGoodsReceiptHtml(receipt, letterhead);
    expect(grn).toContain('<div class="closing-note">Purchase documents of Nana Hospitals.</div>');
    expect(grn).not.toContain('Quote this order number');

    const own = buildGoodsReceiptHtml(receipt, {
      ...letterhead,
      types: { 'purchase.grn': note('Checked against the supplier invoice.') },
    });
    expect(own).toContain('<div class="closing-note">Checked against the supplier invoice.</div>');
  });

  it('prints the strip a goods receipt line came in beside its MRP', () => {
    const letterhead: Letterhead = { name: 'Nana Hospitals', gstin: '27AAACN1234F1Z5' };
    const line = { ...receipt.lines[0]!, unitsPerPack: 15, purchaseUnit: 'STRIP', baseUnit: 'TAB' };
    expect(buildGoodsReceiptHtml({ ...receipt, lines: [line] }, letterhead)).toContain('STRIP of 15 TAB');
  });

  it('prints the transportation of a goods receipt under its GST, and leaves the line out when there is none', () => {
    const letterhead: Letterhead = { name: 'Nana Hospitals', gstin: '27AAACN1234F1Z5' };
    expect(buildGoodsReceiptHtml(receipt, letterhead)).not.toContain('Transportation');
    const charged = buildGoodsReceiptHtml({ ...receipt, transportAmount: 150, netAmount: 822 }, letterhead);
    expect(charged).toMatch(/SGST<\/td>.*Transportation<\/td>.*Total<\/td>/s);
    expect(charged).not.toContain('GST on it');
    const taxed = buildGoodsReceiptHtml(
      { ...receipt, transportAmount: 150, transportGstRate: 18, transportGstAmount: 27, netAmount: 849 },
      letterhead,
    );
    expect(taxed).toContain('18% GST on it, in the CGST and SGST above');
  });
});
