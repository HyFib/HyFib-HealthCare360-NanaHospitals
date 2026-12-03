import type * as Core from '@hc360/core';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, json, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { PharmacySaleDetail, PharmacySaleListItem } from './api';
import { returnRoundOff } from './pricing';

// A return of an invoice rounded to the rupee (review finding PH-1). The line came to ₹37.02 and the invoice to ₹37.00,
// paid in cash: the return dialog asks for what the patient paid, ₹37.00, as the server plans it: the line at its own
// ₹37.02, so its credit note reverses the GST it was charged, and the invoice's round-off of −₹0.02 with it.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const SALE_ID = '0192a000-0000-7000-8000-00000000e001';
const SALE = `/api/v1/pharmacy/sales/${SALE_ID}`;
const LINE_ID = '0192a000-0000-7000-8000-00000000e101';
const SOLD_AT = new Date().toISOString();

const sale: PharmacySaleDetail = {
  id: SALE_ID,
  invoiceNumber: 'NHPPH260000777',
  type: 'Counter',
  storeId: '0192a000-0000-7000-8000-00000000e010',
  storeName: 'OP Pharmacy',
  patientId: null,
  patientUhid: null,
  customerName: 'Walk-in customer',
  customerPhone: null,
  prescriptionNumber: null,
  prescriberName: null,
  prescriberRegistrationNumber: null,
  soldAt: SOLD_AT,
  soldBy: 'Suresh Patil',
  counsellingNotes: null,
  discountPercent: 0,
  grossAmount: 37.02,
  discountAmount: 0,
  taxableAmount: 33.05,
  cgstAmount: 1.98,
  sgstAmount: 1.99,
  igstAmount: 0,
  buyerGstin: null,
  buyerLegalName: null,
  placeOfSupply: null,
  roundOff: -0.02,
  netAmount: 37,
  paidAmount: 37,
  dueAmount: 0,
  returnedAmount: 0,
  refundedAmount: 0,
  status: 'Paid',
  cancelReason: null,
  items: [
    {
      id: LINE_ID,
      itemId: '0192a000-0000-7000-8000-00000000e201',
      itemName: 'Cefixime 200 mg Tablet',
      genericName: 'Cefixime',
      hsnCode: '300420',
      schedule: 'H',
      batchNumber: 'CFX2509',
      expiryDate: '2028-03-31',
      quantity: 1,
      unitMrp: 37.02,
      gstRate: 12,
      grossAmount: 37.02,
      discountAmount: 0,
      taxableAmount: 33.05,
      cgstAmount: 1.98,
      sgstAmount: 1.99,
      igstAmount: 0,
      netAmount: 37.02,
      returnedQuantity: 0,
      isSubstitution: false,
      prescribedDrugName: null,
      substitutionReason: null,
    },
  ],
  payments: [
    {
      id: '0192a000-0000-7000-8000-00000000e301',
      mode: 'Cash',
      amount: 37,
      reference: null,
      receivedAt: SOLD_AT,
      isRefund: false,
    },
  ],
  version: 2,
  pending: [],
  ownSale: false,
};

const listed: PharmacySaleListItem = {
  id: SALE_ID,
  invoiceNumber: 'NHPPH260000777',
  type: 'Counter',
  soldAt: SOLD_AT,
  storeId: '0192a000-0000-7000-8000-00000000e010',
  patientId: null,
  customerName: 'Walk-in customer',
  prescriptionNumber: null,
  netAmount: 37,
  paidAmount: 37,
  dueAmount: 0,
  returnedAmount: 0,
  status: 'Paid',
};

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('a return of an invoice rounded to the rupee', SCREEN_TESTS, () => {
  it('asks for what the patient paid, not the line before the round-off', async () => {
    server = fakeServer({
      'GET /api/v1/pharmacy/sales': paged([listed]),
      [`GET ${SALE}`]: sale,
      [`GET ${SALE}/returns`]: [],
      'GET /api/v1/print/letterhead': { name: 'Nana Hospitals' },
      'GET /api/v1/inventory/stores': [],
      [`POST ${SALE}/returns`]: json(
        {
          id: '0192a000-0000-7000-8000-00000000e901',
          kind: 'pharmacy.sale_return',
          summary: 'Return',
          status: 'Pending',
        },
        202,
      ),
    });
    const user = userEvent.setup();
    openScreen(`/pharmacy/sales?id=${SALE_ID}`);

    await user.click(await screen.findByRole('button', { name: 'Return items' }, SLOW));
    const dialog = await screen.findByRole('dialog', { name: 'Return items from NHPPH260000777' }, SLOW);
    await user.type(
      within(dialog).getByRole('spinbutton', { name: 'Quantity of Cefixime 200 mg Tablet returned' }),
      '1',
    );

    // The line at its own share, so its credit note reverses the GST it was charged; the round-off brings it to what was paid.
    expect(within(dialog).getByText('₹37.02')).toBeInTheDocument();
    expect(within(dialog).getByText(/Refund ₹37\.00 \(round-off −₹0\.02\)/)).toBeInTheDocument();
    expect(within(dialog).getByText(/How it goes back: ₹37\.00 in cash\./)).toBeInTheDocument();
  });
});

describe('the round-off of a return (SalePricing.ReturnRoundOff)', () => {
  it('gives back what is left of the invoice when everything comes back, rounded up or down', () => {
    expect(returnRoundOff(37.02, 37, true)).toBe(-0.02);
    expect(returnRoundOff(99.5, 100, true)).toBe(0.5);
  });

  it('keeps the lines own shares within what is left, and never gives back more than is left', () => {
    expect(returnRoundOff(12.5, 37, false)).toBe(0);
    expect(returnRoundOff(37.01, 37, false)).toBe(-0.01);
    expect(returnRoundOff(5, -1, true)).toBe(-5);
  });
});
