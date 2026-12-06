import { describe, expect, it } from 'vitest';
import { DEFAULT_TEMPLATE_OPTIONS, templateSummary, type DocumentTemplateOptions, type DocumentTypeDto } from './api';
import {
  hasControlCharacters,
  offersScope,
  templateFormSchema,
  toCreateRequest,
  toForm,
  toSaveRequest,
  toTemplate,
} from './form';

// TPL-02: every option is a bounded, typed value, and what the law asks a document to carry always prints.

const opBills: DocumentTypeDto = {
  key: 'bill.op',
  name: 'OP bills',
  area: 'Billing',
  covers: 'Outpatient tax invoices and bills of supply, on A4.',
  kind: 'bill',
  papers: ['A4', 'Letter'],
  allowsPreprinted: true,
  sections: [
    { key: 'tax-ids', name: 'GSTIN and PAN of the hospital', statutory: true },
    { key: 'payments', name: 'Payments received', statutory: false },
    { key: 'notes', name: 'Notes on the bill', statutory: false },
  ],
  statutoryCopies: 'Services',
  registered: true,
  printedByStaffApp: false,
  variants: [],
  printsWith: null,
};

const receipts: DocumentTypeDto = {
  ...opBills,
  key: 'receipt.payment',
  name: 'Payment and advance receipts',
  kind: 'receipt',
  papers: ['Receipt80', 'A4', 'A5'],
  statutoryCopies: 'None',
};

const labReports: DocumentTypeDto = {
  ...opBills,
  key: 'report.lab',
  name: 'Laboratory reports',
  kind: 'report',
  sections: [],
  statutoryCopies: 'None',
  registered: false,
};

const full: DocumentTemplateOptions = {
  letterhead: 'Preprinted',
  topSpaceMm: 40,
  bottomSpaceMm: 12,
  showLogo: false,
  closingNote: 'Subject to Pune jurisdiction.\nThank you.',
  paper: 'Letter',
  landscape: true,
  marginTopMm: 12,
  marginSideMm: 10,
  marginBottomMm: 15,
  headerLines: ['24-hour emergency: 020 2345 6789'],
  footerText: 'Regd. office: 12 MG Road, Pune',
  baseFontSizePt: 11,
  hiddenSections: ['payments'],
  signatories: [{ label: 'Authorised signatory', name: 'A. Rao', designation: 'Billing manager' }],
  copyLabels: null,
  copies: 2,
  reprintWatermark: 'COPY',
};

describe('toForm and toTemplate', () => {
  it('give back the template the form was filled from', () => {
    expect(toTemplate(toForm(full, opBills), opBills)).toEqual(full);
  });

  it('start a new variant from the built-in defaults', () => {
    expect(toTemplate(toForm(DEFAULT_TEMPLATE_OPTIONS, labReports), labReports)).toEqual({
      ...DEFAULT_TEMPLATE_OPTIONS,
      hiddenSections: [],
    });
  });

  it('never leave out a section the law asks for, whatever is stored', () => {
    const values = { ...toForm(full, opBills), hiddenSections: ['tax-ids', 'payments', 'no-such-section'] };

    expect(toTemplate(values, opBills).hiddenSections).toEqual(['payments']);
    expect(toForm({ ...full, hiddenSections: ['tax-ids', 'notes'] }, opBills).hiddenSections).toEqual(['notes']);
  });

  it('keep blank space only on pre-printed stationery, and pre-printed paper only where it can be used', () => {
    const printed = toTemplate({ ...toForm(full, opBills), letterhead: 'Printed' }, opBills);
    expect(printed).toMatchObject({ letterhead: 'Printed', topSpaceMm: 0, bottomSpaceMm: 0 });

    const roll = { ...opBills, allowsPreprinted: false };
    expect(toForm(full, roll).letterhead).toBe('Printed');
    expect(toTemplate({ ...toForm(full, opBills), letterhead: 'Preprinted' }, roll).letterhead).toBe('Printed');
    expect(toTemplate({ ...toForm(full, opBills), letterhead: 'None' }, roll).letterhead).toBe('None');
  });

  it('drop labels for copies the law names, and keep one label per copy otherwise', () => {
    const labelled = { ...toForm(full, receipts), copies: 2, copyLabels: ['Patient copy', 'Office copy', 'Spare'] };

    expect(toTemplate(labelled, receipts).copyLabels).toEqual(['Patient copy', 'Office copy']);
    expect(toTemplate(labelled, opBills).copyLabels).toBeNull();
    expect(toTemplate({ ...labelled, copyLabels: ['', '', ''] }, receipts).copyLabels).toBeNull();
  });

  it('keep the reprint mark only on financial documents', () => {
    expect(toTemplate(toForm(full, opBills), opBills).reprintWatermark).toBe('COPY');
    expect(toTemplate(toForm(full, labReports), labReports).reprintWatermark).toBeNull();
  });

  it('print an 80 mm roll upright, chosen or as the usual paper, and drop a paper the document cannot use', () => {
    const values = toForm({ ...full, paper: null }, receipts);

    expect(toTemplate({ ...values, orientation: 'landscape' }, receipts).landscape).toBeNull();
    expect(toTemplate({ ...values, paper: 'A4', orientation: 'landscape' }, receipts).landscape).toBe(true);
    expect(toTemplate({ ...values, paper: 'Letter' }, receipts).paper).toBeNull();
  });

  it('trim texts, and leave out empty header lines and signatories', () => {
    const values = {
      ...toForm(full, labReports),
      headerLines: ['  Line one  ', '', '   '],
      footerText: '   ',
      closingNote: '  ',
      signatories: [],
    };

    expect(toTemplate(values, labReports)).toMatchObject({
      headerLines: ['Line one'],
      footerText: null,
      closingNote: null,
      signatories: null,
    });
  });
});

describe('templateFormSchema', () => {
  const valid = { ...toForm(full, opBills), name: 'Standard' };

  it('accepts a template within the rules', () => {
    expect(templateFormSchema.safeParse(valid).success).toBe(true);
  });

  it.each([
    ['name', { name: '  ' }, 'Name the template.'],
    ['marginTopMm', { marginTopMm: 4 }, 'Enter between 5 and 40 mm, or leave it blank.'],
    ['marginSideMm', { marginSideMm: 41 }, 'Enter between 5 and 40 mm, or leave it blank.'],
    ['baseFontSizePt', { baseFontSizePt: 15 }, 'Enter between 8 and 14 points, or leave it blank.'],
    ['topSpaceMm', { topSpaceMm: 81 }, 'Enter between 0 and 80 mm.'],
    ['footerText', { footerText: 'x'.repeat(201) }, 'Keep the footer to 200 characters.'],
    ['footerText', { footerText: 'Line\nbreak' }, 'The footer can hold text only.'],
    ['closingNote', { closingNote: 'Tab\there' }, 'The closing note can hold text and line breaks only.'],
    ['copies', { copies: 4 }, 'Print between 1 and 3 copies.'],
    ['reprintWatermark', { reprintWatermark: 'ORIGINAL' }, 'A reprint must not say it is the original.'],
    ['orientation', { paper: 'Receipt80', orientation: 'landscape' }, 'An 80 mm roll prints upright.'],
  ] as const)('refuses %s out of bounds', (field, change, message) => {
    const result = templateFormSchema.safeParse({ ...valid, ...change });

    expect(result.success).toBe(false);
    expect(result.error?.issues.find((issue) => issue.path[0] === field)?.message).toBe(message);
  });

  it('wants a label on each signatory', () => {
    const result = templateFormSchema.safeParse({
      ...valid,
      signatories: [{ label: ' ', name: 'A. Rao', designation: '' }],
    });

    expect(result.error?.issues[0]?.path).toEqual(['signatories', 0, 'label']);
  });

  it('allows line breaks in the closing note only', () => {
    expect(hasControlCharacters('One\nTwo', true)).toBe(false);
    expect(hasControlCharacters('One\nTwo')).toBe(true);
    expect(hasControlCharacters('Bell\u0007', true)).toBe(true);
  });
});

describe('requests', () => {
  it('add a variant for every facility or this one', () => {
    const values = { ...toForm(full, opBills), name: ' Baner A4 ', scope: 'facility' as const, makeDefault: true };

    expect(toCreateRequest(values, opBills)).toMatchObject({
      name: 'Baner A4',
      forThisFacility: true,
      makeDefault: true,
      note: null,
    });
  });

  it('save a new version with the row version it was opened at, and a new name only when it changed', () => {
    const values = { ...toForm(full, opBills), name: 'Standard', note: ' Footer added ' };

    expect(toSaveRequest(values, opBills, { name: 'Standard', version: 7 })).toMatchObject({
      name: null,
      note: 'Footer added',
      version: 7,
    });
    expect(toSaveRequest({ ...values, name: 'Standard A4' }, opBills, { name: 'Standard', version: 7 }).name).toBe(
      'Standard A4',
    );
  });

  it('offer every facility or this one only with a facility among several', () => {
    expect(offersScope({ facilityId: 'f1', facilityCount: 2 })).toBe(true);
    expect(offersScope({ facilityId: 'f1', facilityCount: 1 })).toBe(false);
    expect(offersScope({ facilityId: null, facilityCount: 3 })).toBe(false);
  });
});

describe('templateSummary', () => {
  it('says how a template prints in a few words', () => {
    expect(templateSummary(full, opBills)).toBe(
      'Pre-printed stationery (40 mm at the top) · US Letter · landscape · 2 copies · 1 section left out · closing note',
    );
    expect(templateSummary({ ...DEFAULT_TEMPLATE_OPTIONS, letterhead: 'None' }, labReports)).toBe('No letterhead · A4');
  });
});
