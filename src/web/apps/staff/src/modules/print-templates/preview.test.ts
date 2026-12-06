import { describe, expect, it } from 'vitest';
import { DEFAULT_TEMPLATE_OPTIONS, type DocumentTypeDto } from './api';
import { toForm } from './form';
import { previewOf, previewRequest, previewTitle } from './preview';

// TPL-08: the preview is the server's rendering of the values being edited, on sample data.

const opBills: DocumentTypeDto = {
  key: 'bill.op',
  name: 'OP bills',
  area: 'Billing',
  covers: 'Outpatient tax invoices and bills of supply, on A4.',
  kind: 'bill',
  papers: ['A4', 'Letter'],
  allowsPreprinted: true,
  sections: [{ key: 'payments', name: 'Payments received', statutory: false }],
  statutoryCopies: 'Services',
  registered: true,
  printedByStaffApp: false,
  variants: [],
  printsWith: null,
};

const labReports: DocumentTypeDto = { ...opBills, key: 'report.lab', name: 'Laboratory reports', registered: false };

describe('previewRequest', () => {
  it('sends the values being edited, not yet saved, as the template', () => {
    const values = { ...toForm(DEFAULT_TEMPLATE_OPTIONS, opBills), footerText: 'Regd. office: Pune', copies: 2 };

    expect(previewRequest(values, opBills)).toEqual({
      documentType: 'bill.op',
      template: expect.objectContaining({ footerText: 'Regd. office: Pune', copies: 2 }),
      reprint: false,
      copy: null,
    });
  });

  it('shows a reprint only of a financial document', () => {
    const values = toForm(DEFAULT_TEMPLATE_OPTIONS, opBills);

    expect(previewRequest(values, opBills, { reprint: true }).reprint).toBe(true);
    expect(previewRequest(values, labReports, { reprint: true }).reprint).toBe(false);
  });

  it('shows the copy asked for', () => {
    expect(previewOf(DEFAULT_TEMPLATE_OPTIONS, opBills, { copy: 'supplier' })).toMatchObject({
      template: DEFAULT_TEMPLATE_OPTIONS,
      copy: 'supplier',
    });
  });
});

describe('previewTitle', () => {
  it('names the preview, a reprint or a saved version', () => {
    expect(previewTitle(opBills)).toBe('OP bills: preview');
    expect(previewTitle(opBills, { reprint: true })).toBe('OP bills: a reprint');
    expect(previewTitle(opBills, { variant: 'Standard', version: 3 })).toBe('Standard, version 3');
  });
});
