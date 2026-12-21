import type * as Core from '@hc360/core';
import { useSession } from '@hc360/core';
import { Hc360ThemeProvider } from '@hc360/ui';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fakeServer, openScreen, SCREEN_TESTS, SLOW, STAFF_USER, stubBrowserApis } from '@/test/appScreen';
import { ANSWERS as HR_ANSWERS } from '@/test/roleAccess/hr';
import { RECORD_ID } from '@/test/roleAccessIds';
import { AttendanceTable } from './AttendanceTable';
import type { AttendanceDayDto, AttendanceSummaryRow } from './api';

// The HR tables that were wider than their box at a 1280 px window (about 970 px; PC check of 21 Dec 2026): the
// attendance sheet and My attendance, the month summary, corrections, leave and My team, a payroll run's payslips and
// the duty roster. Each fact now sits under the column it belongs with, and the roster shows half a month at a time.
// jsdom does no layout, so the columns, where each fact is, and the roster's days shown are checked.

vi.mock('@hc360/core', async (importOriginal) => ({
  ...(await importOriginal<typeof Core>()),
  RealtimeProvider: ({ children }: { children: ReactNode }) => children,
}));

beforeEach(() => {
  stubBrowserApis();
  localStorage.clear();
  fakeServer(HR_ANSWERS);
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const headingsOf = (table: HTMLElement) =>
  within(table)
    .getAllByRole('columnheader')
    .map((cell) => cell.textContent)
    .filter(Boolean);

const rowOf = (table: HTMLElement, text: string) => within(table).getByText(text).closest('tr') as HTMLElement;

const DAY: AttendanceDayDto = {
  id: '0192a000-0000-7000-8000-00000000d001',
  employeeId: RECORD_ID,
  employeeCode: 'NH0412',
  employeeName: 'Lalitha Menon',
  date: '2026-12-18',
  shiftCode: 'M',
  status: 'Present',
  firstIn: '2026-12-18T08:14:00+05:30',
  lastOut: '2026-12-18T14:06:00+05:30',
  workedMinutes: 352,
  lateMinutes: 4,
  earlyExitMinutes: 0,
  overtimeMinutes: 30,
  overtimeWindowMinutes: 45,
  shortfallMinutes: 8,
  presentDays: 1,
  paidLeaveDays: 0,
  unpaidLeaveDays: 0,
  absentDays: 0,
  offDays: 0,
  flags: 'Late',
  punchCount: 2,
  isLocked: false,
};

describe('attendance sheet columns', () => {
  it('puts the out time under the in time, the short hours under the time worked and OT-In to OT-Out under overtime', async () => {
    useSession.setState({
      status: 'authenticated',
      accessToken: 'test-token',
      expiresAt: Date.now() + 3600_000,
      user: STAFF_USER,
      locked: false,
    });
    render(
      <QueryClientProvider client={new QueryClient()}>
        <Hc360ThemeProvider>
          <AttendanceTable loading={false} error={null} onRetry={() => undefined} rows={[DAY]} />
        </Hc360ThemeProvider>
      </QueryClientProvider>,
    );
    const table = await screen.findByRole('table', { name: 'Attendance' }, SLOW);
    expect(headingsOf(table)).toEqual([
      'Date',
      'Shift',
      'In / out',
      'Worked',
      'Late / early',
      'Overtime',
      'Notes',
      'Status',
    ]);
    const row = rowOf(table, '5 h 52 min');
    expect(within(row).getByText('8:14 am')).toBeInTheDocument();
    expect(within(row).getByText('2:06 pm')).toBeInTheDocument();
    expect(within(row).getByText('Short 8 min')).toBeInTheDocument();
    expect(within(row).getByText('30 min')).toBeInTheDocument();
    expect(within(row).getByText('OT-In to OT-Out 45 min')).toBeInTheDocument();
  });
});

const SUMMARY: AttendanceSummaryRow = {
  employeeId: RECORD_ID,
  employeeCode: 'NH0412',
  employeeName: 'Lalitha Menon',
  departmentName: 'Nursing',
  recordedDays: 22,
  presentDays: 20,
  paidLeaveDays: 1,
  unpaidLeaveDays: 0.5,
  absentDays: 0,
  offDays: 1,
  lateDays: 2,
  lateMinutes: 19,
  overtimeMinutes: 90,
  overtimeWindowMinutes: 120,
  shortfallMinutes: 225,
  shortfallUnknownDays: 0,
  missingPunchDays: 1,
  nightShifts: 6,
  shifts: [
    { code: 'MOR', days: 12 },
    { code: 'NGT', days: 6 },
  ],
};

describe('HR table columns at a 1280 px window', SCREEN_TESTS, () => {
  it('keeps the month summary to nine columns, with each fact under the one it belongs with', async () => {
    fakeServer({ ...HR_ANSWERS, 'GET /api/v1/hr/attendance/summary': [SUMMARY] });
    openScreen('/hr/attendance/summary');
    const table = await screen.findByRole('table', { name: 'Attendance summary' }, SLOW);
    await within(table).findByText('Lalitha Menon', {}, SLOW);
    expect(headingsOf(table)).toEqual([
      'Employee',
      'Present',
      'Leave',
      'Absent',
      'Late',
      'Overtime',
      'Short hours',
      'Shifts worked',
      'Missed punches',
    ]);
    const row = rowOf(table, 'Lalitha Menon');
    expect(within(row).getByText('of 22 days')).toBeInTheDocument();
    expect(within(row).getByText('Paid 1')).toBeInTheDocument();
    expect(within(row).getByText('Unpaid 0.5')).toBeInTheDocument();
    expect(within(row).getByText('Off 1')).toBeInTheDocument();
    expect(within(row).getByText('1 h 30 min')).toBeInTheDocument();
    expect(within(row).getByText('OT-In to OT-Out 2 h')).toBeInTheDocument();
    expect(within(row).getByText('3 h 45 min')).toBeInTheDocument();
    expect(within(row).getByText('MOR 12 · NGT 6')).toBeInTheDocument();
    expect(within(row).getByText('Night duties 6')).toBeInTheDocument();
    expect(within(row).getByText('1 day(s)')).toBeInTheDocument();
  });

  it('puts the times asked for under the kind of correction', async () => {
    openScreen('/hr/attendance/regularisations');
    const table = await screen.findByRole('table', { name: 'Attendance corrections' }, SLOW);
    await within(table).findByText('Kavita Pawar', {}, SLOW);
    expect(headingsOf(table)).toEqual(['Employee', 'Day', 'Correction', 'Reason', 'Asked', 'Status']);
    const row = rowOf(table, 'Kavita Pawar');
    expect(within(row).getByText('Missed punch')).toBeInTheDocument();
    expect(within(row).getByText(/^out /)).toBeInTheDocument();
  });

  it('puts the number of days under the leave type on Leave', async () => {
    openScreen('/hr/leave');
    const table = await screen.findByRole('table', { name: 'Leave requests' }, SLOW);
    await within(table).findByText('Lalitha Menon', {}, SLOW);
    expect(headingsOf(table)).toEqual(['Employee', 'Leave', 'Dates', 'Reason', 'Applied', 'Status']);
    const row = rowOf(table, 'Lalitha Menon');
    expect(within(row).getByText('CL')).toBeInTheDocument();
    expect(within(row).getByText('2 days')).toBeInTheDocument();
  });

  it('puts the number of days under the leave type on My team', async () => {
    openScreen('/hr/me/team');
    const table = await screen.findByRole('table', { name: 'Team leave requests' }, SLOW);
    await within(table).findByText('Lalitha Menon', {}, SLOW);
    expect(headingsOf(table)).toEqual(['Employee', 'Leave', 'Dates', 'Reason', 'Applied', 'Status']);
    expect(within(rowOf(table, 'Lalitha Menon')).getByText('2 days')).toBeInTheDocument();
  });

  it('shows a held payslip as "Held" with the shortfall under it, not as one long badge', async () => {
    openScreen(`/hr/payroll/runs/${RECORD_ID}`);
    const table = await screen.findByRole('table', { name: 'Payslips' }, SLOW);
    await within(table).findByText('Kavita Pawar', {}, SLOW);
    const row = rowOf(table, 'Kavita Pawar');
    expect(within(row).getByText('Held')).toBeInTheDocument();
    expect(within(row).getByText(/^₹\s?1,700\.00 below minimum wage$/)).toBeInTheDocument();
    expect(within(row).getByText('Has errors')).toBeInTheDocument();
    expect(within(table).queryByText(/^Held:/)).toBeNull();
  });

  it('shows the roster half a month at a time, keeping unsaved changes when the half is switched', async () => {
    const user = userEvent.setup();
    openScreen('/hr/roster?month=2025-03-01');
    const table = await screen.findByRole('table', { name: 'Duty roster, March 2025' }, SLOW);
    const days = () => headingsOf(table).slice(1);
    // Another month than this one opens on its first half.
    expect(days()).toHaveLength(15);
    expect(days()[0]).toBe('Sa1');
    expect(days()[14]).toBe('Sa15');
    expect(screen.getByRole('button', { name: '1 to 15', pressed: true })).toBeInTheDocument();

    await user.click(within(table).getByRole('button', { name: /^Lalitha Menon, 03 Mar 2025: nothing planned$/ }));
    expect(
      within(table).getByRole('button', { name: /^Lalitha Menon, 03 Mar 2025: .*\(changed, not saved\)$/ }),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '16 to 31' }));
    expect(days()).toHaveLength(16);
    expect(days()[0]).toBe('Su16');
    expect(days()[15]).toBe('Mo31');
    expect(within(table).queryByRole('button', { name: /03 Mar 2025/ })).toBeNull();

    await user.click(screen.getByRole('button', { name: 'Whole month' }));
    expect(days()).toHaveLength(31);
    expect(
      within(table).getByRole('button', { name: /^Lalitha Menon, 03 Mar 2025: .*\(changed, not saved\)$/ }),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Save roster \(1\)$/ })).toBeEnabled();
  });
});
