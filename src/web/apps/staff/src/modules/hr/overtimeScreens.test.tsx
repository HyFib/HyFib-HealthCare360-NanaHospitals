import type * as Core from '@hc360/core';
import { useSession, type AuthUser } from '@hc360/core';
import type * as Ui from '@hc360/ui';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, json, openScreen, paged, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import type { OvertimeReconciliationDto, OvertimeRequestDto } from './api';
import { OvertimeApplyForm } from './OvertimeApplyForm';
import { OvertimePolicyDialog } from './OvertimePolicyDialog';

// The overtime screens in jsdom against a fake server: the application (hours across midnight, the place when away, what is
// sent), the two queues with the reader's evidence beside what was asked, the decisions and what each sends, the month's
// reconciliation and the terms dialog. The toasts are outside the test.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000b${suffix}`;

const request = (overrides: Partial<OvertimeRequestDto> & Pick<OvertimeRequestDto, 'id'>): OvertimeRequestDto => ({
  employeeId: id('e1'),
  employeeCode: 'NH0412',
  employeeName: 'Lalitha Menon',
  departmentName: 'Nursing',
  workDate: '2026-12-04',
  startTime: '20:00:00',
  endTime: '01:00:00',
  minutes: 300,
  category: 'Camp',
  location: 'OffPremises',
  place: 'Village health camp',
  reason: 'The eye camp ran late with a second batch.',
  status: 'PendingOperations',
  requestedByName: 'Lalitha Menon',
  requestedAt: '2026-12-05T04:00:00Z',
  raisedOnBehalf: false,
  operationsApproverName: null,
  operationsDecidedAt: null,
  operationsNote: null,
  hrApproverName: null,
  hrDecidedAt: null,
  hrNote: null,
  rejectedAtStage: null,
  rejectionReason: null,
  cancelledAt: null,
  evidence: {
    computed: true,
    workedMinutes: 780,
    overtimeMinutes: 180,
    overtimeWindowMinutes: 180,
    flags: 'Overtime, OvertimeWindow',
  },
  paidIn: null,
  version: 1,
  ...overrides,
});

const SHORT = request({ id: id('01') });
const UNCLOSED = request({
  id: id('02'),
  employeeName: 'Arun Nair',
  employeeCode: 'NH0777',
  evidence: { computed: true, workedMinutes: 700, overtimeMinutes: 0, flags: 'Overtime, OvertimeUnclosed' },
});
const NOT_COMPUTED = request({
  id: id('03'),
  employeeName: 'Divya Rao',
  employeeCode: 'NH0555',
  evidence: { computed: false, workedMinutes: 0, overtimeMinutes: 0, flags: 'None' },
});
const INFERRED = request({
  id: id('05'),
  employeeName: 'Kiran Shah',
  employeeCode: 'NH0901',
  evidence: {
    computed: true,
    workedMinutes: 600,
    overtimeMinutes: 120,
    overtimeWindowMinutes: 120,
    flags: 'Overtime, OvertimeWindow, OvertimeStartInferred',
  },
});
const AFTER_NIGHT = request({
  id: id('06'),
  employeeName: 'Rekha Joseph',
  employeeCode: 'NH0640',
  workDate: '2026-12-05',
  startTime: '06:30:00',
  endTime: '08:30:00',
  minutes: 120,
  evidence: {
    computed: true,
    workedMinutes: 600,
    overtimeMinutes: 120,
    overtimeWindowMinutes: 120,
    flags: 'Overtime, OvertimeWindow',
    date: '2026-12-04',
  },
});
const FOR_HR = request({
  id: id('04'),
  status: 'PendingHr',
  operationsApproverName: 'Suresh Pillai',
  operationsDecidedAt: '2026-12-05T08:00:00Z',
  operationsNote: 'Needed for the camp.',
});

const OPERATIONS: AuthUser = { ...STAFF_USER, roles: ['Operations'], permissions: ['hr.overtime.operations'] };
const HR: AuthUser = { ...STAFF_USER, roles: ['Hr'], permissions: ['hr.overtime.approve', 'hr.attendance.manage'] };

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function show(node: ReactNode) {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user: STAFF_USER,
    locked: false,
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>{node}</Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

describe('applying for overtime', SCREEN_TESTS, () => {
  it('shows the hours across midnight before sending and reminds staff to press OT-In and OT-Out', async () => {
    fakeServer({});
    const user = userEvent.setup();
    show(<OvertimeApplyForm submit={async () => undefined} />);

    expect(await screen.findByText(/on the attendance reader when the overtime starts/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/press OT-In as you leave and OT-Out when you are back/)).toBeInTheDocument();
    expect(screen.getByText('Enter the start and end times to see the hours.')).toBeInTheDocument();
    await user.type(screen.getByLabelText(/Start time/), '21:00');
    await user.type(screen.getByLabelText(/End time/), '01:00');
    expect(await screen.findByText('4 h of overtime')).toBeInTheDocument();
    expect(screen.getByText(/ends the next morning/)).toBeInTheDocument();
  });

  it('asks for the place only when away, and sends what was typed', async () => {
    const sent: unknown[] = [];
    fakeServer({});
    const user = userEvent.setup();
    show(
      <OvertimeApplyForm
        submit={async (r) => {
          sent.push(r);
        }}
      />,
    );

    await screen.findByLabelText(/Start time/, {}, SLOW);
    expect(screen.getByLabelText(/^Place/)).toBeDisabled();
    await user.type(screen.getByLabelText(/Start time/), '20:00');
    await user.type(screen.getByLabelText(/End time/), '23:30');
    await user.selectOptions(screen.getByRole('combobox', { name: /What the overtime is for/ }), 'Camp');
    await user.type(screen.getByLabelText(/^Reason/), 'Eye camp in the village.');
    await user.click(screen.getByRole('radio', { name: 'Away from the hospital' }));
    await user.click(screen.getByRole('button', { name: 'Send for approval' }));

    expect(await screen.findByText('Say where the overtime is.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);

    await user.type(screen.getByLabelText(/^Place/), 'Village health camp');
    await user.click(screen.getByRole('button', { name: 'Send for approval' }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({
      startTime: '20:00:00',
      endTime: '23:30:00',
      category: 'Camp',
      location: 'OffPremises',
      place: 'Village health camp',
      reason: 'Eye camp in the village.',
    });
  });

  it('refuses a reason under 10 characters without sending', async () => {
    const sent: unknown[] = [];
    fakeServer({});
    const user = userEvent.setup();
    show(<OvertimeApplyForm submit={async (r) => void sent.push(r)} />);

    await screen.findByLabelText(/Start time/, {}, SLOW);
    await user.type(screen.getByLabelText(/Start time/), '20:00');
    await user.type(screen.getByLabelText(/End time/), '22:00');
    await user.selectOptions(screen.getByRole('combobox', { name: /What the overtime is for/ }), 'Emergency');
    await user.type(screen.getByLabelText(/^Reason/), 'Too short');
    await user.click(screen.getByRole('button', { name: 'Send for approval' }));
    expect(await screen.findByText('Give the reason in at least 10 characters.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);
  });
});

describe('the Operations queue', SCREEN_TESTS, () => {
  it('shows the evidence next to what was asked, with the mismatch, the unclosed OT-In and a day not computed yet', async () => {
    fakeServer({ 'GET /api/v1/hr/overtime/operations': paged([SHORT, UNCLOSED, NOT_COMPUTED, INFERRED, AFTER_NIGHT]) });
    openScreen('/hr/overtime', OPERATIONS);

    const table = await screen.findByRole('table', { name: 'Overtime waiting for Operations' }, SLOW);
    await within(table).findByText('Arun Nair', {}, SLOW);
    const rows = within(table).getAllByRole('row');
    const short = rows.find((r) => within(r).queryByText('Lalitha Menon'))!;
    expect(within(short).getByText('5 h asked')).toBeInTheDocument();
    expect(within(short).getByText('Reader overtime 3 h')).toBeInTheDocument();
    expect(
      within(short).getByText(/Asked for 5 h, the reader shows 3 h: at most 3 h is paid, in whole blocks/),
    ).toBeInTheDocument();
    expect(within(short).getByText('OT-In/OT-Out recorded')).toBeInTheDocument();
    expect(within(short).getByText('OT-In to OT-Out 3 h')).toBeInTheDocument();
    expect(within(short).getByText(/Village health camp/)).toBeInTheDocument();

    const unclosed = rows.find((r) => within(r).queryByText('Arun Nair'))!;
    expect(
      within(unclosed).getByText('OT-In with no OT-Out: not counted until the return time is corrected'),
    ).toBeInTheDocument();
    expect(
      within(unclosed).getByText(/the reader shows none: nothing is paid unless the day's attendance is corrected/),
    ).toBeInTheDocument();

    const inferred = rows.find((r) => within(r).queryByText('Kiran Shah'))!;
    expect(
      within(inferred).getByText(/OT start not marked \(taken from the punch before the OT-Out\)\. Check the start/),
    ).toBeInTheDocument();

    const pending = rows.find((r) => within(r).queryByText('Divya Rao'))!;
    expect(within(pending).getByText('Not computed yet')).toBeInTheDocument();

    // Overtime the morning after a night shift is read from the night's attendance, and the approver is told which day that is.
    const afterNight = rows.find((r) => within(r).queryByText('Rekha Joseph'))!;
    expect(
      within(afterNight).getByText("From the attendance of 04 Dec 2026, the night shift's day"),
    ).toBeInTheDocument();
    expect(within(afterNight).getByText('Reader overtime 2 h')).toBeInTheDocument();
    expect(within(short).queryByText(/From the attendance of/)).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'HR approval' })).not.toBeInTheDocument();
  });

  it('approves with the note typed, and shows the server message when it refuses', async () => {
    const server = fakeServer({
      'GET /api/v1/hr/overtime/operations': paged([SHORT]),
      [`POST /api/v1/hr/overtime/${SHORT.id}/operations/approve`]: () =>
        json(
          {
            code: 'overtime.self',
            title: 'Not allowed',
            status: 422,
            detail: 'You asked for this overtime, so someone else approves it.',
          },
          422,
        ),
    });
    const user = userEvent.setup();
    openScreen('/hr/overtime', OPERATIONS);

    await user.click(await screen.findByRole('button', { name: /^Approve Lalitha Menon/ }, SLOW));
    const dialog = await screen.findByRole('dialog');
    // The reader's evidence is in front of the approver in the dialog too.
    expect(within(dialog).getByText('Reader overtime 3 h')).toBeInTheDocument();
    await user.type(within(dialog).getByRole('textbox', { name: 'Note (optional)' }), 'Camp was authorised.');
    await user.click(within(dialog).getByRole('button', { name: 'Approve' }));

    await waitFor(() => expect(notify.error).toHaveBeenCalled());
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({ note: 'Camp was authorised.' });
  });

  it('rejects only with a reason of at least 10 characters, and sends it as the reason', async () => {
    const server = fakeServer({
      'GET /api/v1/hr/overtime/operations': paged([SHORT]),
      [`POST /api/v1/hr/overtime/${SHORT.id}/operations/reject`]: () => new Response(null, { status: 204 }),
    });
    const user = userEvent.setup();
    openScreen('/hr/overtime', OPERATIONS);

    await user.click(await screen.findByRole('button', { name: /^Reject Lalitha Menon/ }, SLOW));
    const dialog = await screen.findByRole('dialog');
    const confirm = within(dialog).getByRole('button', { name: 'Reject' });
    await user.type(within(dialog).getByRole('textbox', { name: /Reason for rejecting/ }), 'Too short');
    expect(confirm).toBeDisabled();
    await user.type(within(dialog).getByRole('textbox', { name: /Reason for rejecting/ }), ' and not needed');
    await user.click(confirm);

    await waitFor(() =>
      expect(notify.success).toHaveBeenCalledWith('Rejected', expect.stringContaining('Lalitha Menon')),
    );
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({ reason: 'Too short and not needed' });
  });
});

describe('the HR queue', SCREEN_TESTS, () => {
  it('shows the Operations decision beside the evidence and approves at the HR stage', async () => {
    const server = fakeServer({
      'GET /api/v1/hr/overtime/hr': paged([FOR_HR]),
      'GET /api/v1/hr/overtime': paged([FOR_HR]),
      [`POST /api/v1/hr/overtime/${FOR_HR.id}/hr/approve`]: () => new Response(null, { status: 204 }),
    });
    const user = userEvent.setup();
    openScreen('/hr/overtime?tab=hr', HR);

    const table = await screen.findByRole('table', { name: 'Overtime waiting for HR' }, SLOW);
    expect(await within(table).findByText(/Operations approved/, {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText(/by Suresh Pillai/)).toBeInTheDocument();
    expect(within(table).getByText('Needed for the camp.')).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'All requests' })).toBeInTheDocument();

    await user.click(within(table).getByRole('button', { name: /^Approve Lalitha Menon/ }));
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Approve' }));
    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Approved', expect.any(String)));
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({ note: null });
  });

  it('lists every request with the status, and filters by status', async () => {
    const server = fakeServer({ 'GET /api/v1/hr/overtime': paged([FOR_HR, SHORT]) });
    const user = userEvent.setup();
    openScreen('/hr/overtime?tab=all', HR);

    const table = await screen.findByRole('table', { name: 'All overtime requests' }, SLOW);
    expect(await within(table).findByText('Waiting for HR', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('Waiting for Operations')).toBeInTheDocument();
    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Approved');
    await waitFor(() =>
      expect(server.requests.some((r) => r.url.searchParams.get('status') === 'Approved')).toBe(true),
    );
  });
});

describe('the reconciliation', SCREEN_TESTS, () => {
  it('shows the totals, the day by day figures and the exception badges', async () => {
    const totals = {
      days: 2,
      evidencedMinutes: 270,
      approvedMinutes: 330,
      pendingMinutes: 60,
      payableMinutes: 240,
      exceptionDays: 2,
    };
    const data: OvertimeReconciliationDto = {
      year: 2026,
      month: 12,
      totals,
      employees: [
        {
          employeeId: id('e1'),
          employeeCode: 'NH0412',
          employeeName: 'Lalitha Menon',
          totals,
          days: [
            {
              date: '2026-12-02',
              computed: true,
              evidencedMinutes: 180,
              approvedMinutes: 300,
              pendingMinutes: 0,
              payableMinutes: 180,
              exceptions: ['ShortOfApproved'],
              flags: 'Overtime',
            },
            {
              date: '2026-12-03',
              computed: true,
              evidencedMinutes: 90,
              approvedMinutes: 30,
              pendingMinutes: 60,
              payableMinutes: 60,
              exceptions: ['Unapproved', 'Pending', 'Unclosed'],
              flags: 'Overtime, OvertimeUnclosed, OvertimeStartInferred',
            },
          ],
        },
      ],
    };
    fakeServer({ 'GET /api/v1/hr/overtime/reconciliation': data });
    openScreen('/hr/overtime/reconciliation', HR);

    const table = await screen.findByRole('table', { name: 'Overtime by employee' }, SLOW);
    expect(await within(table).findByText('Lalitha Menon', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('Short of approved')).toBeInTheDocument();
    expect(within(table).getByText('Unapproved')).toBeInTheDocument();
    expect(within(table).getByText('OT-In not closed')).toBeInTheDocument();
    expect(within(table).getByText('Correct the return time.')).toBeInTheDocument();
    expect(within(table).getByText('Start not marked.')).toBeInTheDocument();
    expect(within(table).getByText('OT-In not closed')).toBeInTheDocument();
    expect(within(table).getByText('Correct the return time.')).toBeInTheDocument();
    expect(within(table).getByText('Start not marked.')).toBeInTheDocument();
    expect(within(table).getAllByText('Pending')).toHaveLength(2); // the column and the badge
    expect(screen.getByText('To be paid')).toBeInTheDocument();
    // The month's payable total (4 h) is on the card and again on the employee's row.
    expect(screen.getAllByText('4 h')).toHaveLength(2);
    expect(screen.getByRole('button', { name: 'Download CSV' })).toBeInTheDocument();
  });
});

describe('the overtime terms', SCREEN_TESTS, () => {
  const IN_FORCE = {
    standardMonthlyHours: 208,
    rateMultiplier: 2,
    blockMinutes: 30,
    applyWithinDays: 7,
    standardDayMinutes: 480,
  };

  it('adds a version from the first of a month and warns below twice the hourly wage', async () => {
    const server = fakeServer({ 'POST /api/v1/hr/payroll/overtime-policies': () => json({ id: id('p1') }, 201) });
    const user = userEvent.setup();
    show(<OvertimePolicyDialog inForce={IN_FORCE} versions={[]} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(within(dialog).getByRole('button', { name: 'Save terms' })).toBeDisabled();
    await user.type(within(dialog).getByLabelText('Applies from'), '2027-04');
    const rate = within(dialog).getByRole('spinbutton', { name: 'Rate multiple of the hourly wage' });
    await user.clear(rate);
    await user.type(rate, '1.5');
    expect(await within(dialog).findByText(/Code on Wages, 2019/)).toBeInTheDocument();
    await user.clear(rate);
    await user.type(rate, '2.5');
    expect(within(dialog).queryByText(/Code on Wages, 2019/)).not.toBeInTheDocument();
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Pay in blocks of (minutes)' }), '15');
    await user.click(within(dialog).getByRole('button', { name: 'Save terms' }));

    await waitFor(() => expect(notify.success).toHaveBeenCalledWith('Overtime terms saved', expect.any(String)));
    expect(server.requests.find((r) => r.method === 'POST')?.body).toEqual({
      effectiveFrom: '2027-04-01',
      standardMonthlyHours: 208,
      rateMultiplier: 2.5,
      blockMinutes: 15,
      applyWithinDays: 7,
      notes: null,
    });
  });

  it('keeps Save terms disabled and says why for hours out of range or a month already used', async () => {
    fakeServer({});
    const user = userEvent.setup();
    const used = [
      {
        id: 'a',
        effectiveFrom: '2027-04-01',
        standardMonthlyHours: 208,
        rateMultiplier: 2,
        blockMinutes: 30,
        applyWithinDays: 7,
        notes: null,
        createdAt: '2026-12-01T00:00:00Z',
        version: 1,
      },
    ];
    show(<OvertimePolicyDialog inForce={IN_FORCE} versions={used} onClose={() => undefined} />);

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.type(within(dialog).getByLabelText('Applies from'), '2027-04');
    expect(await within(dialog).findByText(/already overtime terms from that month/)).toBeInTheDocument();
    const hours = within(dialog).getByRole('spinbutton', { name: 'Standard hours of a month' });
    await user.clear(hours);
    await user.type(hours, '50');
    expect(await within(dialog).findByText(/between 100 and 300/)).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Save terms' })).toBeDisabled();
  });
});
