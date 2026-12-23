import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import { ASHA, BILLING_ANSWERS, DRAFT, DRAFT_ID } from '@/test/accessibility/fixtures/billing';
import { paged } from '@/test/fakeApi';
import type { BillDetail, VisitBillDto } from './api';
import { grownVisitBill } from './billsOfVisit';

// The OP billing counter, whole, with canned data: a visit whose consultation and tests are on separate bills.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const TESTS_ID = '0192a000-0000-7000-8000-000000000b13';
const beside = (overrides: Partial<VisitBillDto>): VisitBillDto => ({
  id: TESTS_ID,
  billNumber: null,
  opKind: 'Investigation',
  status: 'Draft',
  services: 1,
  patientAmount: 350,
  dueAmount: 350,
  ...overrides,
});

const CONSULTATION: BillDetail = { ...DRAFT, opKind: 'Consultation', visitBills: [beside({})] };
const TESTS: BillDetail = {
  ...DRAFT,
  id: TESTS_ID,
  opKind: 'Investigation',
  visitBills: [beside({ id: DRAFT_ID, opKind: 'Consultation', services: 1, patientAmount: 500 })],
};

const list = (bill: BillDetail) => ({ ...bill, visitId: DRAFT.visitId });

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('OP billing: the consultation and the investigations on separate bills', SCREEN_TESTS, () => {
  it('offers both drafts of the visit, and leads from one bill to the other', async () => {
    fakeServer({
      ...BILLING_ANSWERS,
      'GET /api/v1/billing/bills': paged([list(CONSULTATION), list(TESTS)]),
      [`GET /api/v1/billing/bills/${DRAFT_ID}`]: CONSULTATION,
      [`GET /api/v1/billing/bills/${TESTS_ID}`]: TESTS,
    });
    const user = userEvent.setup();
    openScreen(`/billing/op?patientId=${ASHA.id}`);

    expect(await screen.findByText('2 draft bills open', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue the investigation bill' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Continue the consultation bill' }));

    expect(await screen.findByText('Draft consultation bill', {}, SLOW)).toBeInTheDocument();
    const bar = (await screen.findByText('This visit also has an investigation bill')).closest('[role="group"]');
    expect(bar).toHaveTextContent('Draft · 1 service · ₹350.00');
    await user.click(within(bar as HTMLElement).getByRole('button', { name: 'Open the investigation bill' }));

    expect(await screen.findByText('Draft investigation bill', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open the consultation bill' })).toBeInTheDocument();
  });

  it('says where a service charged meanwhile went when it is not on this bill', async () => {
    const server = fakeServer({
      ...BILLING_ANSWERS,
      [`GET /api/v1/billing/bills/${DRAFT_ID}`]: CONSULTATION,
      [`POST /api/v1/billing/bills/${DRAFT_ID}/refresh`]: {
        ...CONSULTATION,
        version: CONSULTATION.version + 1,
        visitBills: [beside({ services: 2, patientAmount: 1050 })],
      },
    });
    const user = userEvent.setup();
    openScreen(`/billing/op?patientId=${ASHA.id}&billId=${DRAFT_ID}`);

    await user.click(await screen.findByRole('button', { name: 'Pick up new services' }, SLOW));

    await waitFor(() => expect(server.requests.some((r) => r.path.endsWith('/refresh'))).toBe(true));
    expect(await screen.findByText('1 new service added', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText("1 of them on the visit's investigation bill.")).toBeInTheDocument();
  });
});

describe('grownVisitBill', () => {
  it('finds the other draft that got services, new or not, and no bill that only stayed', () => {
    const before = { ...CONSULTATION, visitBills: [] };
    expect(grownVisitBill(before, CONSULTATION)).toEqual({ bill: beside({}), added: 1 });
    expect(grownVisitBill(CONSULTATION, { ...CONSULTATION, visitBills: [beside({ services: 3 })] })?.added).toBe(2);
    expect(grownVisitBill(CONSULTATION, CONSULTATION)).toBeNull();
    expect(grownVisitBill(before, { ...CONSULTATION, visitBills: [beside({ status: 'Paid' })] })).toBeNull();
  });
});
