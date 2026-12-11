import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type { PagedResult } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import type * as Router from '@tanstack/react-router';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import type * as EmrApi from './api';
import { emrApi, type FavouriteDto, type LabReportView } from './api';
import type * as OrdersApi from './ordersApi';
import { ordersApi, type OrderDto, type OrderItemDto } from './ordersApi';
import { OrderComposer, OrdersList } from './OrdersPanel';

// The server, the toasts, the leave guard (a router's), the router and the signed-in user are outside the test.
const CBC: FavouriteDto = {
  id: 'fav1',
  kind: 'Order',
  label: 'Complete blood count',
  serviceItemId: 'svc1',
  drugItemId: null,
  genericName: null,
  strength: null,
  dosageForm: null,
  route: null,
  dose: null,
  frequency: null,
  customFrequency: null,
  durationDays: null,
  instructions: null,
  isControlledDrug: false,
  displayOrder: 1,
};
const LAB_REPORT = '0192c0de-0000-7000-8000-00000000a002';
const line = (patch: Partial<OrderItemDto>): OrderItemDto => ({
  id: 'i1',
  serviceItemId: 'svc1',
  serviceCode: 'LAB-CBC',
  serviceName: 'Complete blood count',
  category: 'Laboratory',
  quantity: 1,
  status: 'Completed',
  notes: null,
  statusChangedAt: '2026-10-02T05:30:00Z',
  completedAt: '2026-10-02T05:30:00Z',
  resultReference: LAB_REPORT,
  cancelReason: null,
  ...patch,
});
const ORDERS: PagedResult<OrderDto> = {
  items: [
    {
      id: 'o1',
      orderNumber: 'NHOR260000101',
      patientId: 'p1',
      encounterId: null,
      visitId: null,
      admissionId: null,
      orderingPractitionerId: null,
      orderingPractitionerName: 'Dr. Meera Iyer',
      priority: 'Routine',
      status: 'Active',
      source: 'Direct',
      orderedAt: '2026-10-02T04:00:00Z',
      clinicalNotes: null,
      items: [
        line({}),
        line({
          id: 'i2',
          serviceItemId: 'svc2',
          serviceCode: 'LAB-LIPID',
          serviceName: 'Lipid profile',
          status: 'Ordered',
          completedAt: null,
          resultReference: null,
        }),
      ],
    },
  ],
  page: 1,
  pageSize: 20,
  totalCount: 1,
  totalPages: 1,
};
// The orders the chart shows: ORDERS unless a test shows others.
let shownOrders = ORDERS;
const LAB: LabReportView = {
  reportId: LAB_REPORT,
  reportNumber: 'NHLB260000077',
  status: 'Released',
  isPartial: true,
  releasedAt: '2026-10-02T05:30:00Z',
  sections: [
    {
      section: 'Haematology',
      tests: [
        {
          orderItemId: 'i1',
          name: 'Complete blood count',
          interpretation: null,
          results: [
            {
              resultId: 'r1',
              name: 'Haemoglobin',
              groupName: null,
              value: '13.2',
              unit: 'g/dL',
              flag: 'Normal',
              referenceText: '12.0 - 15.0',
              remarks: null,
            },
          ],
        },
      ],
    },
  ],
};
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof EmrApi>();
  return {
    ...actual,
    emrApi: { ...actual.emrApi, removeFavourite: vi.fn(() => Promise.resolve()) },
    emrQueries: {
      ...actual.emrQueries,
      favourites: () => ({ queryKey: ['favourites'], queryFn: () => Promise.resolve([CBC]) }),
      labReport: (id: string) => ({ queryKey: ['lab-report', id], queryFn: () => Promise.resolve(LAB) }),
    },
  };
});
vi.mock('./ordersApi', async (importOriginal) => {
  const actual = await importOriginal<typeof OrdersApi>();
  return {
    ...actual,
    ordersApi: { ...actual.ordersApi, cancelItem: vi.fn(() => Promise.resolve(shownOrders.items[0])) },
    orderQueries: {
      ...actual.orderQueries,
      orderSets: () => ({ queryKey: ['sets'], queryFn: () => [] }),
      list: () => ({ queryKey: ['orders'], queryFn: () => Promise.resolve(shownOrders) }),
    },
  };
});
const navigate = vi.hoisted(() => vi.fn());
vi.mock('@tanstack/react-router', async (importOriginal) => ({
  ...(await importOriginal<typeof Router>()),
  useNavigate: () => navigate,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({
  ...(await importOriginal<typeof Ui>()),
  useNotify: () => notify,
  useLeaveGuard: () => undefined,
}));
// Every permission, unless a test withholds some.
const withheld = vi.hoisted(() => new Set<string>());
vi.mock('@/lib/permissions', () => ({
  usePermission: (permission: string | readonly string[]) =>
    (typeof permission === 'string' ? [permission] : permission).some((p) => !withheld.has(p)),
}));

// Fluent's dialogs measure themselves; jsdom has no ResizeObserver.
beforeAll(() => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
});

beforeEach(() => {
  shownOrders = ORDERS;
  withheld.clear();
  navigate.mockClear();
});

/** The chart shows one order, NHOR260000103, with these lines. */
function showOrder(...lines: OrderItemDto[]) {
  shownOrders = {
    ...ORDERS,
    items: ORDERS.items.map((o) => ({ ...o, id: 'o3', orderNumber: 'NHOR260000103', items: lines })),
  };
}

const REFERRAL = '0192c0de-0000-7000-8000-0000000b0001';
const BLOOD_REQUEST = '0192c0de-0000-7000-8000-0000000c0001';
const physio = (patch: Partial<OrderItemDto>) =>
  line({
    id: 'p1',
    serviceItemId: 'svc7',
    serviceCode: 'PHY-SESSION',
    serviceName: 'Physiotherapy session (general)',
    category: 'Physiotherapy',
    quantity: 6,
    ...patch,
  });
const blood = (patch: Partial<OrderItemDto>) =>
  line({
    id: 'b1',
    serviceItemId: 'svc8',
    serviceCode: 'BB-PRBC',
    serviceName: 'Packed red blood cells (per unit, processing charge)',
    category: 'BloodBank',
    quantity: 2,
    ...patch,
  });
const inProgress = { status: 'InProgress', completedAt: null, resultReference: null } as const;

function wrap(children: ReactNode) {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FluentProvider theme={webLightTheme}>{children}</FluentProvider>
    </QueryClientProvider>,
  );
}

describe('OrderComposer', () => {
  it('asks before removing a favourite', async () => {
    wrap(<OrderComposer patientId="p1" encounterId="e1" />);

    await userEvent.click(await screen.findByRole('button', { name: 'Remove Complete blood count from favourites' }));
    const confirm = await screen.findByRole('alertdialog', { name: 'Remove Complete blood count from favourites?' });
    expect(emrApi.removeFavourite).not.toHaveBeenCalled();

    await userEvent.click(within(confirm).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(emrApi.removeFavourite).toHaveBeenCalledWith('fav1'));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  });
});

describe('OrdersList', () => {
  it('opens the report of a line whose result is released', async () => {
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    expect(await screen.findByText('Lipid profile')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'View report of Lipid profile' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'View report of Complete blood count' }));

    const dialog = await screen.findByRole('dialog', { name: 'Complete blood count' });
    expect(await within(dialog).findByText('Haemoglobin')).toBeInTheDocument();
    expect(within(dialog).getByText('13.2 g/dL')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Download PDF' })).toBeInTheDocument();
  });
});

describe('a dialysis line in progress', () => {
  it('can be stopped by the doctor, who is told the sessions given stay billed and those booked are cancelled', async () => {
    const dialysis = line({
      id: 'd1',
      serviceItemId: 'svc9',
      serviceCode: 'DIA-SESSION',
      serviceName: 'Haemodialysis session',
      category: 'Dialysis',
      quantity: 3,
      status: 'InProgress',
      completedAt: null,
      resultReference: null,
    });
    shownOrders = {
      ...ORDERS,
      items: ORDERS.items.map((o) => ({ ...o, id: 'o2', orderNumber: 'NHOR260000102', items: [dialysis] })),
    };
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Actions for Haemodialysis session' }));
    // The dialysis unit completes the line as it gives the sessions ordered: the doctor does not mark it done.
    expect(screen.queryByRole('menuitem', { name: 'Mark as done' })).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Cancel this line' }));

    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel Haemodialysis session?' });
    expect(
      within(dialog).getByText(
        'The sessions already given stay on the record and the bill. The dialysis unit’s sessions still booked for it are cancelled.',
      ),
    ).toBeInTheDocument();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Shifted to CAPD');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel order' }));
    await waitFor(() => expect(ordersApi.cancelItem).toHaveBeenCalledWith('d1', 'Shifted to CAPD'));
  });
});

describe('a blood line in progress', () => {
  it('can be stopped by the doctor, who is told the units issued stay billed and no more are issued', async () => {
    showOrder(blood(inProgress));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    await userEvent.click(
      await screen.findByRole('button', { name: 'Actions for Packed red blood cells (per unit, processing charge)' }),
    );
    // The blood bank completes the line as it issues the units, or closes the request: the doctor does not mark it done.
    expect(screen.queryByRole('menuitem', { name: 'Mark as done' })).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Cancel this line' }));

    const dialog = await screen.findByRole('alertdialog', {
      name: 'Cancel Packed red blood cells (per unit, processing charge)?',
    });
    expect(
      within(dialog).getByText(
        'The units already issued stay on the record and the bill. The blood bank issues no more, and the units reserved for it go back to stock.',
      ),
    ).toBeInTheDocument();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Bleeding stopped');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel order' }));
    await waitFor(() => expect(ordersApi.cancelItem).toHaveBeenCalledWith('b1', 'Bleeding stopped'));
  });

  it('is cancelled with the rest of its order', async () => {
    showOrder(line({ id: 'l1', status: 'Ordered', completedAt: null, resultReference: null }), blood(inProgress));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Cancel pending' }));

    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel the open lines of NHOR260000103?' });
    expect(
      within(dialog).getByText(
        'Lines already in progress are cancelled too. The performing departments and billing are told immediately.',
      ),
    ).toBeInTheDocument();
  });
});

describe('a line its department ended', () => {
  it('shows as cancelled, with the department’s reason', async () => {
    showOrder(
      physio({
        status: 'Cancelled',
        completedAt: null,
        resultReference: null,
        cancelReason: 'Physiotherapy referral cancelled: Patient declined treatment',
      }),
    );
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    expect(
      await screen.findByText('· Physiotherapy referral cancelled: Patient declined treatment'),
    ).toBeInTheDocument();
    expect(screen.getByText('Cancelled')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Actions for/ })).not.toBeInTheDocument();
  });
});

describe('a physiotherapy line in progress', () => {
  it('offers the doctor nothing to do: the physiotherapist completes it', async () => {
    showOrder(physio(inProgress));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    expect(await screen.findByText('Physiotherapy session (general)')).toBeInTheDocument();
    // Neither an empty menu nor a way to cancel: the physiotherapist goes on once begun.
    expect(screen.queryByRole('button', { name: /^Actions for/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^View (referral|blood request)/ })).not.toBeInTheDocument();
  });

  it('is not stopped by cancelling its order, which the doctor is told', async () => {
    showOrder(line({ id: 'l1', status: 'Ordered', completedAt: null, resultReference: null }), physio(inProgress));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Cancel pending' }));

    const dialog = await screen.findByRole('alertdialog', { name: 'Cancel the open lines of NHOR260000103?' });
    expect(
      within(dialog).getByText(
        'Lines already in progress are cancelled too. A physiotherapy course with a session given is not stopped by this: tell the physiotherapist. The performing departments and billing are told immediately.',
      ),
    ).toBeInTheDocument();
  });
});

describe('a physiotherapy or blood line', () => {
  it('not yet begun can still be cancelled', async () => {
    showOrder(physio({ status: 'Ordered', completedAt: null, resultReference: null }));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    await userEvent.click(await screen.findByRole('button', { name: 'Actions for Physiotherapy session (general)' }));
    expect(screen.queryByRole('menuitem', { name: 'Mark as done' })).not.toBeInTheDocument();
    expect(await screen.findByRole('menuitem', { name: 'Cancel this line' })).toBeInTheDocument();
  });

  it('completed opens the referral, or the blood request, it was done under', async () => {
    showOrder(physio({ resultReference: REFERRAL }), blood({ resultReference: BLOOD_REQUEST.toUpperCase() }));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    await userEvent.click(
      await screen.findByRole('button', { name: 'View referral of Physiotherapy session (general)' }),
    );
    expect(navigate).toHaveBeenLastCalledWith({ to: '/physio/referrals/$id', params: { id: REFERRAL } });
    await userEvent.click(
      screen.getByRole('button', {
        name: 'View blood request of Packed red blood cells (per unit, processing charge)',
      }),
    );
    expect(navigate).toHaveBeenLastCalledWith({ to: '/blood-bank/requests/$id', params: { id: BLOOD_REQUEST } });
    expect(screen.queryByRole('button', { name: /^View report/ })).not.toBeInTheDocument();
  });

  it('completed opens nothing for staff who may not read the department’s records', async () => {
    withheld.add('physio.read');
    withheld.add('bloodbank.read');
    showOrder(physio({ resultReference: REFERRAL }), blood({ resultReference: BLOOD_REQUEST }));
    wrap(<OrdersList patientId="p1" encounterId={null} />);

    expect(await screen.findByText('Physiotherapy session (general)')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^View (referral|blood request)/ })).not.toBeInTheDocument();
  });
});
