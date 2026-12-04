import type * as Core from '@hc360/core';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, paged, SCREEN_TESTS, SLOW, stubBrowserApis } from '@/test/appScreen';
import type { ApprovalRequestDto } from '@/modules/approvals/api';
import type { IpAccountDetail, PendingStayPackage } from './ipApi';
import type { PackageListItem, TariffPlanListItem } from './mastersApi';

// A stay moved to another kind of payer, and a stay billed at a package, are concessions one IP desk user no longer gives
// alone (maker-checker), on the screens against a fake server: the payer dialog says another kind of payer waits and asks
// for a reason, and the package panel asks for the package and shows the request waiting, the stay unchanged meanwhile.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

const accountId = '0192a000-0000-7000-8000-00000000e101';
const generalPlan = '0192a000-0000-7000-8000-00000000e201';
const herniaPackage = '0192a000-0000-7000-8000-00000000e301';

const PLANS: TariffPlanListItem[] = [
  {
    id: generalPlan,
    code: 'GEN',
    name: 'General',
    type: 'General',
    payerId: null,
    payerName: null,
    facilityId: null,
    defaultDiscountPercent: 0,
    isDefault: true,
    isActive: true,
    priceCount: 0,
  },
];

const PACKAGES: PackageListItem[] = [
  {
    id: herniaPackage,
    code: 'PKG-HERNIA',
    name: 'Hernia repair',
    price: 22000,
    lengthOfStayDays: 2,
    tariffPlanId: null,
    usedFor: 'InPatient',
    isActive: true,
    inclusionCount: 1,
    hbpCode: null,
  },
];

const ACCOUNT: IpAccountDetail = {
  id: accountId,
  admissionId: '0192a000-0000-7000-8000-00000000e401',
  admissionNumber: 'IP-2026-000733',
  patientId: '0192a000-0000-7000-8000-00000000e501',
  uhid: 'NH-000733',
  patientName: 'Ramesh Pillai',
  visitId: '0192a000-0000-7000-8000-00000000e601',
  payerType: 'Self',
  payerId: null,
  payerName: null,
  tariffPlanId: generalPlan,
  tariffPlanName: 'General',
  policyId: null,
  attendingPractitionerId: null,
  attendingPractitionerName: null,
  bedServiceItemId: null,
  bedServiceCode: null,
  admittedAt: '2026-11-20T05:00:00Z',
  dischargeInitiatedAt: null,
  dischargedAt: null,
  status: 'Open',
  estimatedAmount: 40000,
  depositReceived: 0,
  depositAdjusted: 0,
  depositRefunded: 0,
  depositBalance: 0,
  packageId: null,
  packageName: null,
  dischargeWithDuesApproved: false,
  dischargeApprovalReason: null,
  notes: null,
  version: 11,
  payerPlanId: generalPlan,
};

const PATIENT = {
  id: ACCOUNT.patientId,
  uhid: 'NH-000733',
  fullName: 'Ramesh Pillai',
  gender: 'Male',
  age: '61 Y',
  phone: '+91******4410',
  bloodGroup: null,
  category: 'General',
  isVip: false,
  isDeceased: false,
  mergedIntoPatientId: null,
};

const PACKAGE_ASKED: ApprovalRequestDto = {
  id: '0192a000-0000-7000-8000-00000000e901',
  kind: 'billing.ip_package',
  title: 'Stay billed at a package',
  summary: 'Admission IP-2026-000733 billed at package PKG-HERNIA Hernia repair (₹22,000.00)',
  details: [],
  reason: 'No reason given.',
  status: 'Pending',
  isExpired: false,
  subjectType: 'IpAccount',
  subjectId: accountId,
  patientId: ACCOUNT.patientId,
  requestedBy: '0192a000-0000-7000-8000-0000000000a1',
  requestedByName: 'Dr. Meera Iyer',
  requestedAt: '2026-11-21T06:00:00Z',
  expiresAt: '2026-11-28T06:00:00Z',
  decidedBy: null,
  decidedByName: null,
  decidedAt: null,
  decisionNote: null,
  outcome: null,
  canDecide: false,
  canWithdraw: true,
  version: 1,
};

const PACKAGE_WAITING: PendingStayPackage = {
  approvalId: PACKAGE_ASKED.id,
  packageId: herniaPackage,
  packageCode: 'PKG-HERNIA',
  packageName: 'Hernia repair',
  packagePrice: 22000,
  requestedBy: 'Dr. Meera Iyer',
  requestedAt: '2026-11-21T06:00:00Z',
};

/** What the in-patient account screen asks for besides the account. */
function screenAnswers(answers: Record<string, unknown>) {
  return {
    [`GET /api/v1/billing/ip-accounts/${accountId}`]: ACCOUNT,
    'GET /api/v1/billing/tariffs': PLANS,
    'GET /api/v1/insurance/preauths': paged([]),
    'GET /api/v1/print/letterhead': { name: 'Nana Hospitals, Pune' },
    'GET /api/v1/billing/shifts/current': null,
    [`GET /api/v1/patients/${ACCOUNT.patientId}`]: PATIENT,
    [`GET /api/v1/patients/${ACCOUNT.patientId}/payer`]: { current: null },
    [`GET /api/v1/emr/patients/${ACCOUNT.patientId}/flags`]: {
      allergyStatus: 'NotRecorded',
      allergies: [],
      alerts: [],
    },
    [`GET /api/v1/billing/patients/${ACCOUNT.patientId}/dues`]: {
      patientId: ACCOUNT.patientId,
      totalDue: 0,
      advanceBalance: 0,
      bills: [],
      advances: [],
    },
    ...answers,
  };
}

let server: ReturnType<typeof fakeServer>;

beforeEach(() => {
  stubBrowserApis();
});

afterEach(() => {
  expect(server.unanswered).toEqual([]);
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe("a stay's payer kind and package, waiting for approval", SCREEN_TESTS, () => {
  it('says that another kind of payer waits, and asks for it with a reason', async () => {
    server = fakeServer(
      screenAnswers({
        [`PUT /api/v1/billing/ip-accounts/${accountId}`]: {
          id: '0192a000-0000-7000-8000-00000000e902',
          kind: 'billing.ip_plan',
          summary: 'Admission IP-2026-000733 billed to staff instead of self-pay, on General',
        },
      }),
    );
    const user = userEvent.setup();
    openScreen(`/billing/ip/${accountId}?tab=payer`);

    // The file's first test loads the whole in-patient account screen cold, which takes this machine past SLOW.
    await user.click(await screen.findByRole('button', { name: 'Change payer or estimate' }, { timeout: 120_000 }));
    const dialog = await screen.findByRole('dialog', { name: 'Payer and estimate' });
    expect(within(dialog).queryByRole('textbox', { name: /Reason for another payer/ })).not.toBeInTheDocument();

    // Staff keeps the default plan: before, that made it at once; now the kind of payer alone makes it wait.
    await user.selectOptions(within(dialog).getByRole('combobox', { name: /Paid by/ }), 'Staff');
    expect(within(dialog).getByRole('combobox', { name: /Tariff/ })).toHaveValue('');
    expect(
      within(dialog).getByText('Another kind of payer waits for someone who may approve discounts.'),
    ).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: /Reason for another payer/ }), "Staff nurse's father.");
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));

    expect((await screen.findAllByText('Asked for approval', {}, SLOW)).length).toBeGreaterThan(0);
    const puts = server.requests.filter((request) => request.method === 'PUT');
    expect(puts).toHaveLength(1);
    expect(puts[0]?.body).toMatchObject({
      payerType: 'Staff',
      tariffPlanId: null,
      reason: "Staff nurse's father.",
      version: 11,
    });
  });

  it('asks for a package rather than billing the stay at it, and shows the request waiting', async () => {
    let asked = false;
    server = fakeServer(
      screenAnswers({
        // Once asked, the account names the package waiting, as it names a plan waiting.
        [`GET /api/v1/billing/ip-accounts/${accountId}`]: () =>
          asked ? { ...ACCOUNT, pendingPackage: PACKAGE_WAITING } : ACCOUNT,
        [`GET /api/v1/billing/ip-accounts/${accountId}/package-status`]: null,
        'GET /api/v1/billing/packages': PACKAGES,
        [`PUT /api/v1/billing/ip-accounts/${accountId}/package`]: () => {
          asked = true;
          return PACKAGE_ASKED;
        },
      }),
    );
    const user = userEvent.setup();
    openScreen(`/billing/ip/${accountId}?tab=package`);

    await user.selectOptions(await screen.findByRole('combobox', { name: 'Choose a package' }, SLOW), herniaPackage);
    const dialog = await screen.findByRole('alertdialog', { name: 'Bill the stay at Hernia repair?' });
    expect(dialog).toHaveTextContent('someone who may approve discounts decides it');
    await user.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Fixed-price hernia repair agreed.');
    await user.click(within(dialog).getByRole('button', { name: 'Ask for approval' }));

    expect((await screen.findAllByText('Asked for approval', {}, SLOW)).length).toBeGreaterThan(0);
    const put = server.requests.find((request) => request.method === 'PUT');
    expect(put?.body).toEqual({ packageId: herniaPackage, version: 11, reason: 'Fixed-price hernia repair agreed.' });

    // The request waits, named with the package and its price, and who asked; the stay still has no package.
    await waitFor(
      () =>
        expect(
          screen.getByText(/Billed at PKG-HERNIA Hernia repair \(₹22,000\.00\) \(now no package\)/),
        ).toBeInTheDocument(),
      SLOW,
    );
    expect(screen.getByText(/asked for by Dr\. Meera Iyer/)).toBeInTheDocument();
    expect(screen.getByText('No package')).toBeInTheDocument();
  });
});
