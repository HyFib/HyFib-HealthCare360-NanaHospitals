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
import { AttendanceTable } from './AttendanceTable';
import type {
  AttendanceDayDto,
  AttendanceSummaryRow,
  OvertimeRequestDto,
  PayslipDto,
  PayslipListItem,
  SalaryComponentDto,
  SalaryStructureDto,
} from './api';
import { formatShortfall, shortfallTotalText, summaryCsvRows } from './attendance';
import { paymentText } from './overtime';
import { formatLopDays, lopDaysText, overtimeShortNote } from './payroll';
import { payslipHtml } from './print';
import { PayslipView } from './PayslipView';
import { SalaryStructureDialog } from './SalaryStructureDialog';

// Pay basis, overtime pay and short hours on the HR screens against a fake server: the salary dialog sends the basis, the
// payslip shows the overtime it pays and the short hours only when it has them (a monthly payslip with none is as before), a
// day whose short hours are not known is never read as none, and the loss-of-pay days read the same everywhere.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));
const notify = vi.hoisted(() => ({ success: vi.fn(), info: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('@hc360/ui', async (importOriginal) => ({ ...(await importOriginal<typeof Ui>()), useNotify: () => notify }));

const id = (suffix: string) => `0192a000-0000-7000-8000-00000000c${suffix}`;

const PAYROLL: AuthUser = {
  ...STAFF_USER,
  displayName: 'Kavitha Iyer',
  roles: ['HrManager'],
  permissions: ['hr.employees.read', 'hr.payroll.read', 'hr.payroll.process', 'hr.attendance.manage', 'hr.self'],
};

beforeEach(() => {
  vi.clearAllMocks();
  stubBrowserApis();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function show(node: ReactNode, user: AuthUser = PAYROLL) {
  useSession.setState({
    status: 'authenticated',
    accessToken: 'test-token',
    expiresAt: Date.now() + 3600_000,
    user,
    locked: false,
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <Hc360ThemeProvider>{node}</Hc360ThemeProvider>
    </QueryClientProvider>,
  );
}

const BASIC: SalaryComponentDto = {
  id: id('01'),
  code: 'BASIC',
  name: 'Basic pay',
  kind: 'Earning',
  calculationType: 'Fixed',
  defaultValue: 0,
  isTaxable: true,
  wageTreatment: 'Wages',
  isStatutory: false,
  sortOrder: 1,
  isActive: true,
  version: 1,
};

const STRUCTURE: SalaryStructureDto = {
  id: id('02'),
  employeeId: id('03'),
  effectiveFrom: '2026-04-01',
  effectiveTo: null,
  annualCtc: null,
  monthlyTds: 0,
  pfApplicable: true,
  pfOnActualBasic: false,
  esiApplicable: false,
  professionalTaxState: null,
  notes: null,
  monthlyGross: 20_000,
  payBasis: 'Hourly',
  lines: [
    {
      salaryComponentId: BASIC.id,
      code: 'BASIC',
      name: 'Basic pay',
      kind: 'Earning',
      calculationType: 'Fixed',
      value: 20_000,
      monthlyAmount: 20_000,
    },
  ],
};

describe('the pay basis in the salary dialog', SCREEN_TESTS, () => {
  const answers = () => ({
    'GET /api/v1/hr/payroll/components': [BASIC],
    'GET /api/v1/hr/payroll/professional-tax': [],
    [`POST /api/v1/hr/employees/${id('03')}/salary-structures`]: json({ id: id('04'), status: 'Pending' }, 202),
  });

  it('offers Monthly first, explains both bases and sends the one chosen', async () => {
    const server = fakeServer(answers());
    const user = userEvent.setup();
    show(
      <SalaryStructureDialog
        open
        onClose={() => undefined}
        employeeId={id('03')}
        employeeName="Meena Raghavan"
        current={null}
      />,
    );

    const dialog = await screen.findByRole('dialog', {}, SLOW);
    const basis = await within(dialog).findByRole('combobox', { name: /Pay basis/ }, SLOW);
    expect(basis).toHaveValue('Monthly');
    expect(within(dialog).getByText(/less a day's pay for each day absent or on unpaid leave/)).toBeInTheDocument();
    expect(within(dialog).getByText(/every hour short of the schedule/)).toBeInTheDocument();
    expect(within(dialog).getByText(/Overtime is paid on either basis/)).toBeInTheDocument();

    await user.selectOptions(basis, 'Hourly');
    await user.type(within(dialog).getByRole('spinbutton', { name: /Basic pay rupees per month/ }), '20000');
    await user.click(within(dialog).getByRole('button', { name: 'Ask for approval' }));

    await waitFor(() => expect(server.requests.some((r) => r.method === 'POST')).toBe(true));
    expect(server.requests.find((r) => r.method === 'POST')?.body).toMatchObject({ payBasis: 'Hourly' });
  });

  it('sends Monthly when the basis is left alone, and shows the basis of the structure being revised', async () => {
    const server = fakeServer(answers());
    const user = userEvent.setup();
    const first = show(
      <SalaryStructureDialog
        open
        onClose={() => undefined}
        employeeId={id('03')}
        employeeName="Meena Raghavan"
        current={null}
      />,
    );
    let dialog = await screen.findByRole('dialog', {}, SLOW);
    await user.type(
      await within(dialog).findByRole('spinbutton', { name: /Basic pay rupees per month/ }, SLOW),
      '20000',
    );
    await user.click(within(dialog).getByRole('button', { name: 'Ask for approval' }));
    await waitFor(() => expect(server.requests.some((r) => r.method === 'POST')).toBe(true));
    expect(server.requests.find((r) => r.method === 'POST')?.body).toMatchObject({ payBasis: 'Monthly' });
    first.unmount();

    show(
      <SalaryStructureDialog
        open
        onClose={() => undefined}
        employeeId={id('03')}
        employeeName="Meena Raghavan"
        current={STRUCTURE}
      />,
    );
    dialog = await screen.findByRole('dialog', {}, SLOW);
    expect(await within(dialog).findByRole('combobox', { name: /Pay basis/ }, SLOW)).toHaveValue('Hourly');
  });
});

const payslip = (overrides: Partial<PayslipDto> = {}): PayslipDto => ({
  id: id('10'),
  payrollRunId: id('11'),
  runStatus: 'Processed',
  year: 2026,
  month: 11,
  facilityName: 'Nana Hospitals',
  employeeId: id('03'),
  employeeCode: 'NHEMP00042',
  employeeName: 'Meena Raghavan',
  designationName: 'Staff nurse',
  departmentName: 'Nursing',
  panMasked: 'XXXXX1234X',
  uan: null,
  daysInMonth: 30,
  payableDays: 29,
  lopDays: 1,
  missingAttendanceDays: 0,
  earnings: [{ code: 'BASIC', name: 'Basic pay', fullAmount: 20_000, amount: 19_333.33, isStatutory: false }],
  deductions: [{ code: 'PF', name: 'Provident fund', fullAmount: 1_800, amount: 1_800, isStatutory: true }],
  grossEarnings: 19_333.33,
  totalDeductions: 1_800,
  netPay: 17_533.33,
  pfWage: 15_000,
  employerPf: 1_800,
  esiWage: 0,
  employerEsi: 0,
  paymentMode: 'BankTransfer',
  bankAccountMasked: 'XXXXXXXX1234',
  warnings: [],
  hasErrors: false,
  minimumWageShortfall: 0,
  minimumWageHeld: false,
  minimumWageUnchecked: false,
  payBasis: 'Monthly',
  shortfallMinutes: 0,
  overtimeMinutes: 0,
  overtimeAmount: 0,
  overtimeItems: [],
  ...overrides,
});

const HOURLY_WITH_OVERTIME = payslip({
  payBasis: 'Hourly',
  payableDays: 29.4591,
  lopDays: 0.5409,
  shortfallMinutes: 225,
  earnings: [
    { code: 'BASIC', name: 'Basic pay', fullAmount: 20_000, amount: 19_500, isStatutory: false },
    { code: 'OVERTIME', name: 'Overtime (2 h 30 min)', fullAmount: 1_600, amount: 1_600, isStatutory: false },
  ],
  overtimeMinutes: 150,
  overtimeAmount: 1_600,
  overtimeItems: [
    {
      requestId: id('21'),
      workDate: '2026-11-04',
      approvedMinutes: 240,
      evidencedMinutes: 120,
      paidMinutes: 120,
      hourlyWage: 400,
      multiplier: 2,
      amount: 1_600,
    },
    {
      requestId: id('22'),
      workDate: '2026-11-09',
      approvedMinutes: 30,
      evidencedMinutes: 30,
      paidMinutes: 30,
      hourlyWage: 400,
      multiplier: 2,
      amount: 400,
    },
  ],
});

describe('the payslip', () => {
  it('shows the overtime it pays, request by request, with why one was paid less than approved', () => {
    show(<PayslipView payslip={HOURLY_WITH_OVERTIME} />);
    const table = screen.getByRole('table', { name: 'Overtime' });
    expect(within(table).getByText('04 Nov 2026')).toBeInTheDocument();
    expect(within(table).getByText('09 Nov 2026')).toBeInTheDocument();
    // Approved 4 h, the reader shows 2 h, paid 2 h at ×2 of ₹400.
    expect(within(table).getAllByText('4 h')).toHaveLength(1);
    expect(within(table).getAllByText('2 h').length).toBeGreaterThanOrEqual(2);
    expect(within(table).getAllByText('×2')).toHaveLength(2);
    expect(within(table).getAllByText(/₹\s?400\.00/).length).toBeGreaterThanOrEqual(2);
    expect(within(table).getByText('Paid less than approved: the reader shows 2 h.')).toBeInTheDocument();
    expect(within(table).getAllByText(/Paid less than approved/)).toHaveLength(1);
    expect(within(table).getByText('Total overtime')).toBeInTheDocument();
    expect(within(table).getByText('2 h 30 min')).toBeInTheDocument();
    expect(within(table).getAllByText(/₹\s?1,600\.00/)).toHaveLength(2); // the request and the total
  });

  it('names an hourly basis, the short hours and the fractional loss-of-pay days', () => {
    show(<PayslipView payslip={HOURLY_WITH_OVERTIME} />);
    expect(screen.getByText('Pay basis')).toBeInTheDocument();
    expect(screen.getByText('Hourly')).toBeInTheDocument();
    expect(screen.getByText('Short hours')).toBeInTheDocument();
    expect(screen.getByText('3 h 45 min')).toBeInTheDocument();
    expect(screen.getByText('29.4591')).toBeInTheDocument();
    expect(screen.getByText('0.5409 days')).toBeInTheDocument();
  });

  it('says nothing was short on an hourly payslip with no short hours', () => {
    show(<PayslipView payslip={payslip({ payBasis: 'Hourly', shortfallMinutes: 0 })} />);
    expect(screen.getByText('Short hours')).toBeInTheDocument();
    expect(screen.getByText('None')).toBeInTheDocument();
  });

  it('renders a monthly payslip without overtime exactly as before: no pay basis, short hours or overtime section', () => {
    const { container } = show(<PayslipView payslip={payslip()} />);
    expect(screen.queryByText('Pay basis')).not.toBeInTheDocument();
    expect(screen.queryByText('Short hours')).not.toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Overtime' })).not.toBeInTheDocument();
    expect(screen.getAllByRole('table').map((t) => t.getAttribute('aria-label'))).toEqual(['Earnings', 'Deductions']);
    // Everything the screen said before the change, in order, and nothing else.
    expect(container.textContent).toBe(
      [
        'Employee',
        'Meena Raghavan (NHEMP00042)',
        'Designation',
        'Staff nurse',
        'Department',
        'Nursing',
        'PAN',
        'XXXXX1234X',
        'UAN',
        '—',
        'Paid by',
        'Bank transfer · XXXXXXXX1234',
        'Days in month',
        '30',
        'Paid days',
        '29',
        'Loss of pay',
        '1 day',
        'Earnings',
        'Amount',
        'Basic pay',
        ' (of ₹20,000.00)',
        '₹19,333.33',
        'Total',
        '₹19,333.33',
        'Deductions',
        'Amount',
        'Provident fund',
        '₹1,800.00',
        'Total',
        '₹1,800.00',
        'Net pay',
        'Rupees Seventeen Thousand Five Hundred Thirty-Three and Thirty-Three Paise Only',
        '₹17,533.33',
        'Employer contributions (not deducted): PF ₹1,800.00 on a PF wage of ₹15,000.00 · ESI ₹0.00 on an ESI wage of ₹0.00.',
      ]
        .join('')
        .replace(/\s+/g, ' '),
    );
  });

  it('prints the overtime and the short hours only when the payslip has them', () => {
    const html = payslipHtml(HOURLY_WITH_OVERTIME, '2026-11-30T10:00:00Z');
    expect(html).toContain('Total overtime');
    expect(html).toContain('04 Nov 2026');
    expect(html).toContain('Paid less than approved: the reader shows 2 h.');
    expect(html).toContain('<th>Short hours</th><td>3 h 45 min</td>');
    expect(html).toContain('29.4591 / 0.5409');
    const monthly = payslipHtml(payslip(), '2026-11-30T10:00:00Z');
    expect(monthly).not.toContain('Overtime');
    expect(monthly).not.toContain('Short hours');
    expect(monthly).not.toContain('Pay basis');
    expect(monthly).toContain('<td>29 / 1</td>');
  });
});

describe('loss-of-pay days', () => {
  it('shows up to four decimals, no trailing zeros, in the en-IN format', () => {
    expect(formatLopDays(0.5409)).toBe('0.5409');
    expect(formatLopDays(29.4591)).toBe('29.4591');
    expect(formatLopDays(2.5)).toBe('2.5');
    expect(formatLopDays(30)).toBe('30');
    expect(formatLopDays(0)).toBe('0');
    expect(formatLopDays(1.123456)).toBe('1.1235');
    expect(formatLopDays(1234.5)).toBe('1,234.5');
    expect(formatLopDays(-0.00001)).toBe('0');
    expect(lopDaysText(1)).toBe('1 day');
    expect(lopDaysText(0.5409)).toBe('0.5409 days');
    expect(lopDaysText(0)).toBe('0 days');
  });

  it('says why a request was paid less than approved, or nothing when it was paid in full', () => {
    expect(overtimeShortNote({ approvedMinutes: 240, evidencedMinutes: 120, paidMinutes: 120 })).toBe(
      'Paid less than approved: the reader shows 2 h.',
    );
    expect(overtimeShortNote({ approvedMinutes: 60, evidencedMinutes: 0, paidMinutes: 0 })).toBe(
      'Paid less than approved: the reader shows none.',
    );
    expect(overtimeShortNote({ approvedMinutes: 100, evidencedMinutes: 100, paidMinutes: 90 })).toMatch(/whole blocks/);
    expect(overtimeShortNote({ approvedMinutes: 60, evidencedMinutes: 90, paidMinutes: 60 })).toBeNull();
  });
});

const day = (overrides: Partial<AttendanceDayDto>): AttendanceDayDto => ({
  id: id('30'),
  employeeId: id('03'),
  employeeCode: 'NHEMP00042',
  employeeName: 'Meena Raghavan',
  date: '2026-11-04',
  status: 'Present',
  shiftCode: 'M',
  firstIn: null,
  lastOut: null,
  workedMinutes: 480,
  lateMinutes: 0,
  earlyExitMinutes: 0,
  overtimeMinutes: 0,
  overtimeWindowMinutes: 0,
  shortfallMinutes: 0,
  presentDays: 1,
  paidLeaveDays: 0,
  unpaidLeaveDays: 0,
  absentDays: 0,
  offDays: 0,
  flags: 'None',
  punchCount: 2,
  isLocked: false,
  ...overrides,
});

describe('short hours on the attendance sheet', () => {
  it('writes none as a dash and a day worked out before short hours were recorded as "Not known"', async () => {
    const user = userEvent.setup();
    show(
      <AttendanceTable
        showEmployee
        loading={false}
        error={null}
        onRetry={() => undefined}
        rows={[
          day({ id: id('31'), employeeName: 'Meena Raghavan', shortfallMinutes: 0, overtimeWindowMinutes: 45 }),
          day({ id: id('32'), employeeName: 'Arun Nair', employeeCode: 'NHEMP00043', shortfallMinutes: 135 }),
          day({ id: id('33'), employeeName: 'Divya Rao', employeeCode: 'NHEMP00044', shortfallMinutes: null }),
        ]}
      />,
    );
    const table = await screen.findByRole('table', { name: 'Attendance' }, SLOW);
    // The short hours sit under the time worked and the OT-In to OT-Out time under the overtime (1280 px window).
    expect(within(table).getByRole('columnheader', { name: 'Worked' })).toBeInTheDocument();
    expect(within(table).getByRole('columnheader', { name: 'Overtime' })).toBeInTheDocument();
    const rowOf = (name: string) => within(table).getByText(name).closest('tr') as HTMLElement;
    expect(within(rowOf('Meena Raghavan')).queryByText('Not known')).not.toBeInTheDocument();
    expect(within(rowOf('Meena Raghavan')).queryByText(/^Short/)).not.toBeInTheDocument();
    expect(within(rowOf('Meena Raghavan')).getByText('OT-In to OT-Out 45 min')).toBeInTheDocument();
    expect(within(rowOf('Arun Nair')).getByText('Short 2 h 15 min')).toBeInTheDocument();
    const unknown = within(rowOf('Divya Rao')).getByText('Not known');
    expect(within(rowOf('Arun Nair')).queryByText('Not known')).not.toBeInTheDocument();
    await user.hover(unknown);
    expect(await screen.findByText(/worked out before short hours were recorded/, {}, SLOW)).toBeInTheDocument();
    expect(screen.getByText(/Compute the day again to fill it in/)).toBeInTheDocument();
  });

  it('formats a day and a month so an unknown is never a zero', () => {
    expect(formatShortfall(null)).toBe('Not known');
    expect(formatShortfall(undefined)).toBe('Not known');
    expect(formatShortfall(0)).toBe('—');
    expect(formatShortfall(225)).toBe('3 h 45 min');
    expect(shortfallTotalText(225, 0)).toBe('3 h 45 min');
    expect(shortfallTotalText(225, 2)).toBe('3 h 45 min (2 days not known)');
    expect(shortfallTotalText(0, 1)).toBe('— (1 day not known)');
    expect(shortfallTotalText(0, 0)).toBe('—');
  });

  const row = (overrides: Partial<AttendanceSummaryRow>): AttendanceSummaryRow => ({
    employeeId: id('03'),
    employeeCode: 'NHEMP00042',
    employeeName: 'Meena Raghavan',
    departmentName: 'Nursing',
    recordedDays: 26,
    presentDays: 24,
    paidLeaveDays: 0,
    unpaidLeaveDays: 0,
    absentDays: 0,
    offDays: 4,
    lateDays: 0,
    lateMinutes: 0,
    overtimeMinutes: 90,
    overtimeWindowMinutes: 120,
    shortfallMinutes: 225,
    shortfallUnknownDays: 2,
    missingPunchDays: 0,
    nightShifts: 0,
    shifts: [],
    ...overrides,
  });

  it('puts the marked overtime, the short minutes and the days not known in the CSV, in minutes', () => {
    const csv = summaryCsvRows([row({})]);
    const header = csv[0] ?? [];
    const line = csv[1] ?? [];
    const at = (name: string) => line[header.indexOf(name)];
    expect(at('Overtime minutes')).toBe(90);
    expect(at('OT-In to OT-Out minutes')).toBe(120);
    expect(at('Short minutes (days where known)')).toBe(225);
    expect(at('Days short hours not known')).toBe(2);
  });

  it('shows the month sheet with the short hours followed by the days not known', async () => {
    fakeServer({
      'GET /api/v1/hr/attendance/summary': [
        row({}),
        row({
          employeeId: id('05'),
          employeeCode: 'NHEMP00043',
          employeeName: 'Arun Nair',
          shortfallMinutes: 0,
          shortfallUnknownDays: 0,
        }),
      ],
    });
    openScreen('/hr/attendance/summary', PAYROLL);
    const table = await screen.findByRole('table', { name: 'Attendance summary' }, SLOW);
    expect(await within(table).findByText('3 h 45 min (2 days not known)', {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByRole('columnheader', { name: 'Short hours' })).toBeInTheDocument();
    // The OT-In to OT-Out time sits under the overtime (1280 px window).
    expect(within(table).getByRole('columnheader', { name: 'Overtime' })).toBeInTheDocument();
    expect(within(table).getAllByText('OT-In to OT-Out 2 h')).toHaveLength(2);
  });
});

const overtimeRequest = (overrides: Partial<OvertimeRequestDto>): Pick<OvertimeRequestDto, 'status' | 'paidIn'> => ({
  status: 'Approved',
  paidIn: null,
  ...overrides,
});

describe('where overtime was paid', SCREEN_TESTS, () => {
  it('names the payroll that paid an approved request, or says it has not been paid yet', () => {
    expect(paymentText(overtimeRequest({ paidIn: { payrollRunId: id('11'), year: 2026, month: 11 } }))).toBe(
      'Paid in November 2026',
    );
    expect(paymentText(overtimeRequest({ paidIn: { payrollRunId: null, year: 2026, month: 11 } }))).toBe(
      'Paid in the full and final settlement',
    );
    expect(paymentText(overtimeRequest({}))).toBe('Not paid yet');
    expect(paymentText(overtimeRequest({ status: 'PendingHr' }))).toBeNull();
    expect(paymentText(overtimeRequest({ status: 'Rejected' }))).toBeNull();
  });

  it('shows it on the employee’s own list of requests', async () => {
    const base = {
      employeeId: id('03'),
      employeeCode: 'NHEMP00042',
      employeeName: 'Meena Raghavan',
      departmentName: 'Nursing',
      startTime: '20:00:00',
      endTime: '22:00:00',
      minutes: 120,
      category: 'Camp',
      location: 'OnPremises',
      place: null,
      reason: 'The eye camp ran late with a second batch.',
      requestedByName: 'Meena Raghavan',
      requestedAt: '2026-11-05T04:00:00Z',
      raisedOnBehalf: false,
      operationsApproverName: 'Suresh Pillai',
      operationsDecidedAt: '2026-11-05T08:00:00Z',
      operationsNote: null,
      hrApproverName: 'Kavitha Iyer',
      hrDecidedAt: '2026-11-06T08:00:00Z',
      hrNote: null,
      rejectedAtStage: null,
      rejectionReason: null,
      cancelledAt: null,
      evidence: {
        computed: true,
        workedMinutes: 600,
        overtimeMinutes: 120,
        overtimeWindowMinutes: 120,
        flags: 'Overtime',
      },
      version: 1,
    };
    fakeServer({
      'GET /api/v1/hr/me/profile': {
        employeeId: id('03'),
        employeeCode: 'NHEMP00042',
        fullName: 'Meena Raghavan',
        designationName: 'Staff nurse',
        departmentName: 'Nursing',
        employmentType: 'Permanent',
        status: 'Active',
        joiningDate: '2024-04-01',
        phone: null,
        email: null,
        reportingManagerName: null,
        biometricPin: null,
        paymentMode: 'BankTransfer',
        bankName: null,
        bankAccountMasked: null,
        bankIfscMasked: null,
        panMasked: null,
        uan: null,
        pfNumber: null,
        esiNumber: null,
        reportees: 0,
      },
      'GET /api/v1/hr/me/overtime': paged([
        {
          ...base,
          id: id('41'),
          workDate: '2026-11-04',
          status: 'Approved',
          paidIn: { payrollRunId: id('11'), year: 2026, month: 11 },
        },
        { ...base, id: id('42'), workDate: '2026-12-02', status: 'Approved', paidIn: null },
        { ...base, id: id('43'), workDate: '2026-12-03', status: 'PendingHr', paidIn: null },
      ]),
    });
    openScreen('/hr/me/overtime', PAYROLL);
    expect(await screen.findByText('Paid in November 2026', {}, SLOW)).toBeInTheDocument();
    expect(screen.getAllByText('Not paid yet')).toHaveLength(1);
  });
});

describe('the payroll run page and the structure list', SCREEN_TESTS, () => {
  const item = (overrides: Partial<PayslipListItem>): PayslipListItem => ({
    id: id('51'),
    employeeId: id('03'),
    employeeCode: 'NHEMP00042',
    employeeName: 'Meena Raghavan',
    departmentName: 'Nursing',
    payableDays: 29.4591,
    lopDays: 0.5409,
    grossEarnings: 21_000,
    totalDeductions: 1_800,
    netPay: 19_200,
    hasErrors: false,
    minimumWageHeld: false,
    minimumWageShortfall: 0,
    minimumWageUnchecked: false,
    overtimeMinutes: 150,
    overtimeAmount: 1_600,
    ...overrides,
  });

  it('shows the overtime each payslip pays, the loss-of-pay days to four decimals and a way to the reconciliation', async () => {
    const run = {
      id: id('11'),
      year: 2026,
      month: 11,
      status: 'Processed',
      employeeCount: 2,
      totalGross: 41_000,
      totalDeductions: 3_600,
      totalNet: 37_400,
      processedAt: '2026-12-01T05:00:00Z',
      approvedAt: null,
      paidOn: null,
      paymentReference: null,
      lockedAt: null,
      notes: null,
      payslipsWithErrors: 0,
      version: 1,
    };
    fakeServer({
      [`GET /api/v1/hr/payroll/runs/${id('11')}`]: run,
      [`GET /api/v1/hr/payroll/runs/${id('11')}/payslips`]: paged([
        item({}),
        item({
          id: id('52'),
          employeeId: id('05'),
          employeeCode: 'NHEMP00043',
          employeeName: 'Arun Nair',
          overtimeMinutes: 0,
          overtimeAmount: 0,
          lopDays: 2.5,
          payableDays: 28,
        }),
      ]),
    });
    openScreen(`/hr/payroll/runs/${id('11')}`, PAYROLL);
    const table = await screen.findByRole('table', { name: 'Payslips' }, SLOW);
    expect(within(table).getByRole('columnheader', { name: 'Overtime' })).toBeInTheDocument();
    expect(await within(table).findByText(/₹\s?1,600\.00/, {}, SLOW)).toBeInTheDocument();
    expect(within(table).getByText('0.5409')).toBeInTheDocument();
    expect(within(table).getByText('29.4591')).toBeInTheDocument();
    expect(within(table).getByText('2.5')).toBeInTheDocument();
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'Overtime reconciliation' }));
    expect(await screen.findByRole('heading', { name: 'Overtime reconciliation' }, SLOW)).toBeInTheDocument();
    // It opens on the run's month.
    expect(screen.getByRole('combobox', { name: 'Month' })).toHaveValue('11');
    expect(screen.getByRole('combobox', { name: 'Year' })).toHaveValue('2026');
  });

  it('shows the pay basis of the current salary and of the earlier ones', async () => {
    fakeServer({
      [`GET /api/v1/hr/employees/${id('03')}/salary-structures`]: [
        STRUCTURE,
        { ...STRUCTURE, id: id('06'), effectiveTo: '2026-03-31', effectiveFrom: '2025-04-01', payBasis: 'Monthly' },
      ].map((s, index) => (index === 0 ? s : s)),
      [`GET /api/v1/hr/employees/${id('03')}/pending-pay-changes`]: [],
      'GET /api/v1/hr/payroll/pending-changes': [],
    });
    const { EmployeeSalary } = await import('./EmployeeSalary');
    show(<EmployeeSalary employeeId={id('03')} employeeName="Meena Raghavan" separated={false} />);
    expect((await screen.findAllByText('Pay basis', {}, SLOW)).length).toBe(2); // the detail and the history column
    expect(screen.getByText('Hourly')).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Pay basis' })).toBeInTheDocument();
    expect(screen.getByText('Monthly')).toBeInTheDocument();
  });
});
