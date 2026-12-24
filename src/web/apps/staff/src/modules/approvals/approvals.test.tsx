import type * as Core from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { expectNoAxeViolations } from '@hc360/ui/testing';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { FakeRequest } from '@/test/fakeApi';

// Maker-checker in the staff app: the accountant approves a credit note the billing desk asked for, sending the version
// of the request they saw; the purchase officer checks a goods receipt against its invoice and opens the receipt; the
// person who asked may only withdraw it; and a refusal (the bill changed after it was asked for) stays in the dialog.
// The server is a fake; the toasts are outside the test.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const REQUEST_ID = '0192a000-0000-7000-8000-00000000a901';

const CREDIT_NOTE: ApprovalRequestDto = {
  id: REQUEST_ID,
  kind: 'billing.credit_note',
  title: 'Credit note',
  summary: 'Credit note of ₹1,200.00 on bill NHOPB2600012',
  details: [
    { label: 'Bill', value: 'NHOPB2600012' },
    { label: 'Balance due', value: '₹0.00' },
  ],
  reason: 'Physiotherapy charged at the private room rate',
  status: 'Pending',
  isExpired: false,
  subjectType: 'Bill',
  subjectId: '0192a000-0000-7000-8000-00000000b111',
  patientId: '0192a000-0000-7000-8000-000000000001',
  requestedBy: '0192a000-0000-7000-8000-000000000ca5',
  requestedByName: 'Priya Kulkarni',
  requestedAt: new Date(Date.now() - 3 * 3_600_000).toISOString(),
  expiresAt: new Date(Date.now() + 6 * 86_400_000).toISOString(),
  decidedBy: null,
  decidedByName: null,
  decidedAt: null,
  decisionNote: null,
  outcome: null,
  canDecide: true,
  canWithdraw: false,
  version: 7,
};

const GRN_ID = '0192a000-0000-7000-8000-00000000c201';

/** A goods receipt the store keeper sent: the checker compares the invoice as printed with what the lines come to. */
const GOODS_RECEIPT: ApprovalRequestDto = {
  ...CREDIT_NOTE,
  kind: 'purchase.grn',
  title: 'Goods receipt into stock',
  summary: 'GRN GRN2600098: Shree Ganesh Pharma Distributors, invoice SGP/26-27/1873, ₹525.00',
  details: [
    { label: 'Total worked out from the lines', value: '₹525.00' },
    { label: 'Invoice total as printed', value: '₹525.40' },
    { label: 'Difference', value: '-₹0.40' },
  ],
  reason:
    "Goods go into stock only when someone other than whoever entered them has checked them against the supplier's invoice.",
  subjectType: 'GoodsReceiptNote',
  subjectId: GRN_ID,
  patientId: null,
  requestedByName: 'Suresh Iyer',
};

/** Rates above a purchase order, asked to be accepted for one supplier's invoice: the approver can open the order. */
const RATE_VARIANCE: ApprovalRequestDto = {
  ...GOODS_RECEIPT,
  kind: 'purchase.grn_rate_variance',
  title: 'Goods receipt priced above the purchase order',
  summary: 'Invoice SGP/26-27/1873 from Shree Ganesh Pharma Distributors priced above purchase order PO2600142',
  details: [
    { label: 'Purchase order', value: 'PO2600142' },
    { label: 'Above the order in all', value: '₹150.00' },
  ],
  reason: 'The supplier raised the price of this batch.',
  subjectType: 'GoodsReceiptInvoice',
  subjectId: '0192a000-0000-7000-8000-00000000d0d0',
};

/** A guarded setting another administrator asked to change: the setting, what it controls, the value now and asked. */
const SETTING_CHANGE: ApprovalRequestDto = {
  ...CREDIT_NOTE,
  kind: 'settings.change',
  title: 'Change to a setting',
  summary: 'Second pathologist for lab corrections: on → off (Nana Hospitals, Pune)',
  details: [
    { label: 'Setting', value: 'Second pathologist for lab corrections (lab.separateVerifier)' },
    {
      label: 'What it controls',
      value:
        'Whether a second pathologist verifies what one entered, and releases the correction of a report already released. Off, one pathologist does both alone.',
    },
    { label: 'Applies to', value: 'Nana Hospitals, Pune' },
    { label: 'In force now', value: 'on' },
    { label: 'Asked for', value: 'off' },
  ],
  reason: 'Dr Rao is on leave this month; Dr Menon reports alone.',
  subjectType: 'SystemSetting',
  subjectId: '0192a000-0000-7000-8000-00000000d301',
  patientId: null,
  requestedByName: 'Hospital Admin',
};

/**
 * A temporary password for a nurse with no mobile number or e-mail address: the approving administrator is shown it once,
 * to give her in person.
 */
/**
 * A temporary password for an account with no mobile number or e-mail address: the administrator who asked gave the
 * holder's own, which the approver checks; approved, the password goes there.
 */
const PASSWORD_RESET: ApprovalRequestDto = {
  ...CREDIT_NOTE,
  kind: 'identity.password_reset',
  title: 'Temporary password for an account without contact details',
  summary: 'Temporary password for Kavitha Raman (kavitha.r), sent to the mobile number given for them',
  details: [
    { label: 'User', value: 'Kavitha Raman (kavitha.r)' },
    { label: 'Mobile number and e-mail address now', value: 'None' },
    { label: 'Send it to', value: 'mobile +919840012345' },
  ],
  reason: 'No reason given.',
  subjectType: 'User',
  subjectId: '0192a000-0000-7000-8000-00000000e401',
  patientId: null,
  requestedByName: 'Hospital Admin',
};

/** A drug interaction made less severe: the committee reads it now and as asked, and what it switches off. */
const INTERACTION_LOOSENED: ApprovalRequestDto = {
  ...CREDIT_NOTE,
  kind: 'clinical.drug_interaction',
  title: 'Drug interaction loosened',
  summary: 'aspirin + warfarin: Major, blocks signing → Moderate, a warning',
  details: [
    { label: 'Interaction', value: 'aspirin + warfarin' },
    { label: 'Now', value: 'aspirin + warfarin: Major, blocks signing' },
    { label: 'Asked for', value: 'aspirin + warfarin: Moderate, a warning' },
    {
      label: 'What it changes',
      value:
        'Prescribing aspirin with warfarin no longer blocks signing: the doctor acknowledges a warning instead, for every prescriber in the hospital.',
    },
  ],
  reason: 'Regraded moderate in the March review',
  subjectType: 'DrugInteraction',
  subjectId: '0192a000-0000-7000-8000-00000000f101',
  patientId: null,
  requestedByName: 'Dr. Meera Iyer',
};

/**
 * A medico-legal emergency death the doctor asks to close without its certificate (the emergency override, wave 3): the
 * second doctor decides from what the request says, the closing, the time of death declared and the certificate as it
 * stands, the police told and the clinical reason.
 */
const ER_DEATH: ApprovalRequestDto = {
  ...CREDIT_NOTE,
  kind: 'clinical.er_death_without_certificate',
  title: 'Emergency death closed without its certificate',
  summary: 'Emergency case of 21 Nov 2026, 9:30 am: close as died without its certificate (emergency override)',
  details: [
    { label: 'Patient', value: 'NH26000201 · Senthil Kumar' },
    { label: 'Arrived', value: '21 Nov 2026, 9:30 am' },
    { label: 'Status', value: 'in the emergency department → died' },
    { label: 'Medico-legal', value: 'Yes, MLC no. NHMLC2600012' },
    { label: 'Time of death (declared)', value: '21 Nov 2026, 9:40 am' },
    {
      label: 'Death certificate',
      value:
        'NHD2600042, waiting for a second doctor’s confirmation, time of death 21 Nov 2026, 9:40 am: closed without its confirmation through the emergency override',
    },
    {
      label: 'Clinical reason (emergency override)',
      value: 'Inquest waived by the police; family taking the body home tonight',
    },
    { label: 'Police told', value: 'Adyar, 21 Nov 2026, 9:55 am, informed by Dr. Iyer, by phone, ref. GD 52/2026' },
    { label: 'Notes', value: 'Road accident; no signs of life on arrival' },
  ],
  reason: 'Inquest waived by the police; family taking the body home tonight',
  subjectType: 'EmergencyCase',
  subjectId: '0192a000-0000-7000-8000-00000000f201',
  requestedByName: 'Dr. Meera Iyer',
};

/** A second doctor who confirms death certificates: approves an emergency death closed without its certificate. */
const SECOND_DOCTOR = { ...STAFF_USER, roles: ['Doctor'], permissions: ['mrd.deaths.confirm'] };

/** The pharmacy and therapeutics committee: approves the drug-safety tables loosened. */
const COMMITTEE = { ...STAFF_USER, roles: ['Pharmacist'], permissions: ['clinical.drug_safety.approve'] };

/** Approves access, and changes to accounts, another administrator asked for. */
const GRANTS_ADMIN = { ...STAFF_USER, roles: ['HospitalAdmin'], permissions: ['admin.grants.approve'] };

/** Changes system settings: approves a change to a guarded setting that another administrator asked for. */
const SETTINGS_ADMIN = { ...STAFF_USER, roles: ['HospitalAdmin'], permissions: ['admin.settings.manage'] };

/** Approves refunds, credit notes and write-offs that someone else asked for. */
const ACCOUNTANT = { ...STAFF_USER, roles: ['Accountant'], permissions: ['billing.refunds.approve'] };

/** Checks goods receipts against the supplier's invoice and posts them into stock: that permission alone opens approvals. */
const PURCHASE_OFFICER = { ...STAFF_USER, roles: ['PurchaseOfficer'], permissions: ['purchase.grn.approve'] };

/** Approves purchase orders, and so the rates above one that a store asks to have accepted. */
const PURCHASE_APPROVER = {
  ...STAFF_USER,
  roles: ['PurchaseOfficer'],
  permissions: ['purchase.approve', 'purchase.manage'],
};

/** Asks for credit notes; may not approve them. */
const CASHIER = { ...STAFF_USER, roles: ['Cashier'], permissions: ['billing.refunds.request'] };

let server: ReturnType<typeof fakeServer>;

/** Serves `request` until a decision is posted, and `afterwards` (the request as the decision left it) from then on. */
function serve(request: ApprovalRequestDto, answer: (r: FakeRequest) => unknown, afterwards = request) {
  let decided = false;
  const decide = (r: FakeRequest) => {
    decided = true;
    return answer(r);
  };
  server = fakeServer({
    'GET /api/v1/approvals': () => paged([decided ? afterwards : request]),
    [`GET /api/v1/approvals/${REQUEST_ID}`]: () => (decided ? afterwards : request),
    [`POST /api/v1/approvals/${REQUEST_ID}/approve`]: decide,
    [`POST /api/v1/approvals/${REQUEST_ID}/withdraw`]: decide,
  });
}

const posts = () => server.requests.filter((r) => r.method === 'POST');

/** A refusal as the server sends it (422, application/problem+json): a general title, and why in the detail. */
const refusal = (code: string, detail: string) =>
  new Response(JSON.stringify({ status: 422, title: 'Cannot complete this action', detail, code }), {
    status: 422,
    headers: { 'content-type': 'application/problem+json' },
  });

const STALE =
  'Bill NHOPB2600012 changed after this was asked for (a payment, a refund or another credit). Ask again, against the bill as it is now.';

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the approvals inbox', SCREEN_TESTS, () => {
  it('approves a credit note another person asked for, on the version the approver saw', async () => {
    serve(CREDIT_NOTE, () => ({ ...CREDIT_NOTE, status: 'Approved', outcome: 'NHPCN26000004', canDecide: false }));
    openScreen('/approvals', ACCOUNTANT);
    const user = userEvent.setup();

    const table = await screen.findByRole('table', { name: 'Requests waiting for my decision' }, SLOW);
    const row = await within(table).findByRole('row', { name: /Credit note of ₹1,200.00 on bill NHOPB2600012/ });
    expect(within(row).getByText('Priya Kulkarni')).toBeInTheDocument();
    await user.click(within(row).getByRole('button', { name: 'Approve' }));

    const dialog = await screen.findByRole('alertdialog', { name: 'Approve: credit note' });
    expect(within(dialog).getByText(/as it was when Priya Kulkarni asked for it/)).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /^Note/ }), 'Rate corrected in the tariff');
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Credit note approved', 'NHPCN26000004'));
    expect(posts().map((r) => [r.path, r.body])).toEqual([
      [`/api/v1/approvals/${REQUEST_ID}/approve`, { note: 'Rate corrected in the tariff', version: 7 }],
    ]);
  });

  it('shows the purchase officer the invoice as printed beside the lines, and opens the goods receipt itself', async () => {
    serve(GOODS_RECEIPT, () => ({ ...GOODS_RECEIPT, status: 'Approved', canDecide: false }));
    const { router } = openScreen(`/approvals/${REQUEST_ID}`, PURCHASE_OFFICER);
    const user = userEvent.setup();

    expect(await screen.findByText('₹525.40', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('Invoice total as printed')).toBeInTheDocument();
    expect(screen.getByText('-₹0.40')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Open the goods receipt' }));

    await waitFor(() => expect(router.state.location.pathname).toBe(`/purchase/grns/${GRN_ID}`));
    expect(posts()).toHaveLength(0);
  });

  it('opens the purchase order a rate above it was asked for, from the request', async () => {
    serve(RATE_VARIANCE, () => ({ ...RATE_VARIANCE, status: 'Approved', canDecide: false }));
    const { router } = openScreen(`/approvals/${REQUEST_ID}`, PURCHASE_APPROVER);
    const user = userEvent.setup();

    expect(await screen.findByText('₹150.00', {}, SLOW)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Find the purchase order' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/purchase/orders'));
    expect(router.state.location.search).toMatchObject({ search: 'PO2600142' });
    expect(posts()).toHaveLength(0);
  });

  it('shows another administrator a setting asked to change, in words, and opens the settings', async () => {
    serve(SETTING_CHANGE, () => ({ ...SETTING_CHANGE, status: 'Approved', canDecide: false }));
    const { router } = openScreen(`/approvals/${REQUEST_ID}`, SETTINGS_ADMIN);
    const user = userEvent.setup();

    expect(
      await screen.findByText('Second pathologist for lab corrections (lab.separateVerifier)', {}, SLOW),
    ).toBeInTheDocument();
    expect(screen.getByText('In force now')).toBeInTheDocument();
    expect(screen.getByText('Asked for')).toBeInTheDocument();
    expect(screen.getByText(/Dr Rao is on leave this month/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Approve/ })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: 'Open the settings' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/admin/settings'));
    expect(posts()).toHaveLength(0);
  });

  it('shows the second doctor an emergency death asked to close without its certificate: the closing, the time, the police and the reason', async () => {
    serve(ER_DEATH, () => ({ ...ER_DEATH, status: 'Approved', canDecide: false }));
    openScreen(`/approvals/${REQUEST_ID}`, SECOND_DOCTOR);

    expect(
      await screen.findByRole(
        'heading',
        { name: /close as died without its certificate \(emergency override\)/ },
        SLOW,
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('in the emergency department → died')).toBeInTheDocument();
    expect(screen.getByText('Time of death (declared)')).toBeInTheDocument();
    expect(screen.getByText('21 Nov 2026, 9:40 am')).toBeInTheDocument();
    expect(screen.getByText(/NHD2600042, waiting for a second doctor.s confirmation/)).toBeInTheDocument();
    expect(
      screen.getByText(/Adyar, 21 Nov 2026, 9:55 am, informed by Dr. Iyer, by phone, ref. GD 52\/2026/),
    ).toBeInTheDocument();
    expect(screen.getByText('Clinical reason (emergency override)')).toBeInTheDocument();
    expect(screen.getAllByText('Inquest waived by the police; family taking the body home tonight')).toHaveLength(2);
    expect(screen.getByRole('button', { name: /Approve/ })).toBeEnabled();
    expect(posts()).toHaveLength(0);
  });

  it('shows the committee an interaction loosened, before and after in words, and opens the drug safety tables', async () => {
    serve(INTERACTION_LOOSENED, () => ({ ...INTERACTION_LOOSENED, status: 'Approved', canDecide: false }));
    const { router } = openScreen(`/approvals/${REQUEST_ID}`, COMMITTEE);
    const user = userEvent.setup();

    expect(await screen.findByText('aspirin + warfarin: Major, blocks signing', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('aspirin + warfarin: Moderate, a warning')).toBeInTheDocument();
    expect(screen.getByText(/no longer blocks signing: the doctor acknowledges a warning instead/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Approve/ })).toBeEnabled();
    await expectNoAxeViolations();
    await user.click(screen.getByRole('button', { name: 'Open the drug safety tables' }));

    await waitFor(() => expect(router.state.location.pathname).toBe('/emr/drug-safety'));
    expect(posts()).toHaveLength(0);
  });

  it('offers the person who asked only to withdraw it', async () => {
    const mine = { ...CREDIT_NOTE, canDecide: false, canWithdraw: true };
    serve(mine, () => ({ ...mine, status: 'Withdrawn', canWithdraw: false }));
    openScreen('/approvals?view=Mine', CASHIER);
    const user = userEvent.setup();

    const table = await screen.findByRole('table', { name: 'Requests I asked for' }, SLOW);
    const row = await within(table).findByRole('row', { name: /Credit note of ₹1,200.00/ });
    expect(within(row).queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    await user.click(within(row).getByRole('button', { name: 'Withdraw' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Withdraw: credit note' });
    await user.click(within(dialog).getByRole('button', { name: 'Withdraw' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Request withdrawn', CREDIT_NOTE.summary));
    expect(posts().map((r) => [r.path, r.body])).toEqual([
      [`/api/v1/approvals/${REQUEST_ID}/withdraw`, { version: 7 }],
    ]);
  });

  it('says who gave the access, and why the request closed, when an administrator gave it while it waited', async () => {
    const outcome = 'Given by Hospital Admin while it waited, so it needs no approval';
    const given: ApprovalRequestDto = {
      ...CREDIT_NOTE,
      status: 'Withdrawn',
      canDecide: false,
      decidedByName: 'Hospital Admin',
      decidedAt: '2026-12-24T07:00:00Z',
      outcome,
    };
    serve(given, () => given);
    openScreen(`/approvals/${REQUEST_ID}`, CASHIER);

    expect(await screen.findByText(outcome, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('Closed by')).toBeInTheDocument();
  });

  it('says why an approval was not made, and shows the request as it was left: the bill changed after it was asked for', async () => {
    // The server refuses the approval and keeps the request as failed, with why (ApprovalService.ApproveAsync).
    const failed: ApprovalRequestDto = {
      ...CREDIT_NOTE,
      status: 'Failed',
      outcome: STALE,
      decidedBy: ACCOUNTANT.id,
      decidedByName: 'Ravi Deshmukh',
      decidedAt: new Date().toISOString(),
      canDecide: false,
      version: 8,
    };
    serve(CREDIT_NOTE, () => refusal('approval.stale', STALE), failed);
    openScreen(`/approvals/${REQUEST_ID}`, ACCOUNTANT);
    const user = userEvent.setup();

    expect(await screen.findByText('Physiotherapy charged at the private room rate', {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText('NHOPB2600012')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Approve' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Approve: credit note' });
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));

    expect(await within(dialog).findByText(STALE)).toBeInTheDocument();
    expect(within(dialog).getByText('Cannot complete this action')).toBeInTheDocument();
    // Not sent again from here, with the version the request had: the dialog only closes.
    expect(within(dialog).queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Close' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(await screen.findByText('Approved, but not made')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Approve' })).not.toBeInTheDocument();
    expect(posts()).toHaveLength(1);
    expect(notify.success).not.toHaveBeenCalled();
  });

  it('approves a temporary password and tells the approver only where it went, never the password', async () => {
    const outcome =
      "temporary password sent to kavitha.r's mobile +91******2345 (given with the request, now the account's); nobody was shown it";
    const approved = { ...PASSWORD_RESET, status: 'Approved' as const, outcome, canDecide: false };
    serve(PASSWORD_RESET, () => approved, approved);
    openScreen(`/approvals/${REQUEST_ID}`, GRANTS_ADMIN);
    const user = userEvent.setup();

    // The approver sees where it is to go, in full, to check it is the holder's own.
    expect(await screen.findByText('mobile +919840012345', {}, SLOW)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Approve' }));
    const dialog = await screen.findByRole('alertdialog', {
      name: 'Approve: temporary password for an account without contact details',
    });
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(notify.success).toHaveBeenCalledWith(
      'Temporary password for an account without contact details approved',
      outcome,
    );
    expect(screen.queryByText('Shown only now')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Copy' })).not.toBeInTheDocument();
    expect(posts()).toHaveLength(1);
  });
});

/**
 * An administrator in a browser, with administration on an enrolled desktop only (SRS SEC-08): approves credit notes
 * here, and access, accounts, settings and devices only in HC360 Desktop.
 */
const BROWSER_ADMIN = {
  ...STAFF_USER,
  roles: ['HospitalAdmin'],
  permissions: ['billing.refunds.approve'],
  administrationNeedsDesktop: true,
};

describe('the approvals inbox in a browser', SCREEN_TESTS, () => {
  it('says how many requests wait for the administrator in HC360 Desktop, which this browser does not list', async () => {
    server = fakeServer({
      'GET /api/v1/approvals': () => paged([]),
      'GET /api/v1/approvals/on-desktop': () => ({ waiting: 2 }),
    });
    openScreen('/approvals', BROWSER_ADMIN);

    expect(await screen.findByText('2 requests wait for your decision in HC360 Desktop', {}, SLOW)).toBeInTheDocument();
    expect(
      screen.getByText(/decided only on an enrolled HC360 Desktop, so this browser does not list them/),
    ).toBeInTheDocument();
    expect(screen.getByText('Nothing is waiting for your decision')).toBeInTheDocument();
  });

  it('says nothing more when nothing waits in HC360 Desktop either', async () => {
    server = fakeServer({
      'GET /api/v1/approvals': () => paged([]),
      'GET /api/v1/approvals/on-desktop': () => ({ waiting: 0 }),
    });
    openScreen('/approvals', BROWSER_ADMIN);

    expect(await screen.findByText('Nothing is waiting for your decision', {}, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(server.requests.some((r) => r.path === '/api/v1/approvals/on-desktop')).toBe(true));
    expect(screen.queryByText(/wait for your decision in HC360 Desktop/)).not.toBeInTheDocument();
  });

  it('does not ask where administration is allowed, as on an enrolled desktop', async () => {
    serve(CREDIT_NOTE, () => CREDIT_NOTE);
    openScreen('/approvals', ACCOUNTANT);

    await screen.findByRole('row', { name: /Credit note of ₹1,200.00 on bill NHOPB2600012/ }, SLOW);
    expect(server.requests.some((r) => r.path === '/api/v1/approvals/on-desktop')).toBe(false);
  });
});

/** What a purchase list answers when only its count is asked for (page size 1): `total` documents in that status. */
const counted = (total: number) => ({ items: [], page: 1, pageSize: 1, totalCount: total, totalPages: total });

/**
 * Purchase orders and requisitions are approved on the order or the requisition itself, never in this list: whoever may
 * approve them, the one who raised an order included, is told how many wait and where.
 */
describe('the approvals inbox for a purchase approver', SCREEN_TESTS, () => {
  it('says how many purchase orders and requisitions wait, and opens the orders awaiting approval', async () => {
    server = fakeServer({
      'GET /api/v1/approvals': () => paged([]),
      'GET /api/v1/purchase/orders': () => counted(2),
      'GET /api/v1/purchase/requisitions': () => counted(1),
    });
    const { router } = openScreen('/approvals', PURCHASE_APPROVER);
    const user = userEvent.setup();

    expect(
      await screen.findByText('2 purchase orders and 1 requisition wait for a purchase approver', {}, SLOW),
    ).toBeInTheDocument();
    expect(screen.getByText(/approved on the order or the requisition itself, not in this list/)).toBeInTheDocument();
    expect(screen.getByText('Nothing is waiting for your decision')).toBeInTheDocument();
    const asked = server.requests.find((r) => r.path === '/api/v1/purchase/orders');
    expect(asked?.url.searchParams.get('status')).toBe('Submitted');

    await user.click(screen.getByRole('button', { name: 'Open purchase orders' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/purchase/orders'));
    expect(router.state.location.search).toMatchObject({ status: 'Submitted' });
  });

  it('says nothing more when no purchase order or requisition waits', async () => {
    server = fakeServer({
      'GET /api/v1/approvals': () => paged([]),
      'GET /api/v1/purchase/orders': () => counted(0),
      'GET /api/v1/purchase/requisitions': () => counted(0),
    });
    openScreen('/approvals', PURCHASE_APPROVER);

    expect(await screen.findByText('Nothing is waiting for your decision', {}, SLOW)).toBeInTheDocument();
    await waitFor(() => expect(server.requests.some((r) => r.path === '/api/v1/purchase/orders')).toBe(true));
    expect(screen.queryByText(/wait for a purchase approver/)).not.toBeInTheDocument();
  });

  it('does not count purchases for someone who may not approve them', async () => {
    serve(CREDIT_NOTE, () => CREDIT_NOTE);
    openScreen('/approvals', ACCOUNTANT);

    await screen.findByRole('row', { name: /Credit note of ₹1,200.00 on bill NHOPB2600012/ }, SLOW);
    expect(server.requests.some((r) => r.path.startsWith('/api/v1/purchase/'))).toBe(false);
  });
});
