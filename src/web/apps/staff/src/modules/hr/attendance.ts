import { formatTime } from '@hc360/core';
import type { StatusTone } from '@hc360/ui';
import type { AttendanceBoardRow, AttendanceDayDto, AttendanceSummaryRow, ShiftDaysDto } from './api';
import { ATTENDANCE_FLAGS, LIVE_STATUSES, type AttendanceFlag, type AttendanceStatus, type LiveStatus } from './labels';
import { formatMinutes } from './shared/dates';

const FLAG_BITS: Record<AttendanceFlag, number> = {
  Late: 1,
  EarlyExit: 2,
  MissingPunch: 4,
  Overtime: 8,
  WorkedOnOffDay: 16,
  Unrostered: 32,
  Regularised: 64,
  AutoShift: 128,
  OvertimeWindow: 256,
  OvertimeUnclosed: 512,
  OvertimeStartInferred: 1024,
};

/**
 * The server sends the [Flags] enum as "None" or "Late, MissingPunch" (JsonStringEnumConverter). Numbers are decoded
 * too, so a converter change on the server never breaks the sheet.
 */
export function parseAttendanceFlags(flags: string | number | null | undefined): AttendanceFlag[] {
  if (flags === null || flags === undefined || flags === 'None' || flags === '') {
    return [];
  }
  if (typeof flags === 'number') {
    return ATTENDANCE_FLAGS.filter((flag) => (flags & FLAG_BITS[flag]) !== 0);
  }
  const known = ATTENDANCE_FLAGS as readonly string[];
  return flags
    .split(',')
    .map((flag) => flag.trim())
    .filter((flag): flag is AttendanceFlag => known.includes(flag));
}

export function attendanceTone(status: AttendanceStatus): StatusTone {
  switch (status) {
    case 'Present':
    case 'OnDuty':
      return 'success';
    case 'Absent':
      return 'danger';
    case 'HalfDay':
      return 'warning';
    case 'Leave':
      return 'brand';
    default:
      return 'informative';
  }
}

export function attendanceFlagTone(flag: AttendanceFlag): StatusTone {
  switch (flag) {
    case 'MissingPunch':
      return 'danger';
    case 'Late':
    case 'EarlyExit':
      return 'warning';
    case 'Overtime':
    case 'WorkedOnOffDay':
      return 'brand';
    case 'Regularised':
      return 'success';
    default:
      return 'informative';
  }
}

/**
 * Why a computation left some days as they were, or null when it left none: their month's payroll is approved, so its pay is
 * settled and its attendance is not computed again.
 */
export function skippedMonthsNote(months: readonly string[] | undefined): string | null {
  if (!months || months.length === 0) {
    return null;
  }
  return `Not computed again: ${months.join(', ')}, whose payroll is approved. Settle any difference with arrears.`;
}

/** Days that need HR attention before payroll: a missed punch or an absence without leave. */
export function needsAttention(row: { missingPunchDays: number; absentDays: number }): boolean {
  return row.missingPunchDays > 0 || row.absentDays > 0;
}

/** "1", "0.5", "12.5" — day fractions without trailing zeros. */
export function formatDays(value: number | null | undefined): string {
  if (value === null || value === undefined) {
    return '—';
  }
  return Number.isInteger(value) ? String(value) : value.toFixed(1).replace(/\.0$/, '');
}

/** Why a day's short hours show "Not known" (shown as the tooltip on the cell). */
export const SHORTFALL_NOT_KNOWN_HINT =
  'This day was worked out before short hours were recorded, so they are not known (which is not the same as none). Compute the day again to fill it in.';

/** A day's minutes short of the schedule: "—" for none, the time for some, "Not known" for a day worked out before they were recorded. */
export function formatShortfall(minutes: number | null | undefined): string {
  if (minutes === null || minutes === undefined) {
    return 'Not known';
  }
  return formatMinutes(minutes);
}

/** A month's short hours over the days where they are known, then how many days are not: "3 h 45 min (2 days not known)". */
export function shortfallTotalText(minutes: number, unknownDays: number): string {
  const known = formatMinutes(minutes);
  return unknownDays > 0 ? `${known} (${unknownDays} day${unknownDays === 1 ? '' : 's'} not known)` : known;
}

/** Whether a day on the sheet can still be corrected by a regularisation request. */
export function canRegularise(day: { isLocked: boolean; status: AttendanceStatus; flags: string }): boolean {
  if (day.isLocked) {
    return false;
  }
  const flags = parseAttendanceFlags(day.flags);
  return (
    day.status === 'Absent' ||
    day.status === 'HalfDay' ||
    flags.includes('MissingPunch') ||
    flags.includes('Late') ||
    flags.includes('EarlyExit')
  );
}

/** Totals of a set of days (present, leave, absent…), as day fractions. */
export function attendanceTotals(rows: AttendanceDayDto[]): {
  present: number;
  paidLeave: number;
  unpaidLeave: number;
  absent: number;
  off: number;
  lateDays: number;
  missing: number;
} {
  const totals = { present: 0, paidLeave: 0, unpaidLeave: 0, absent: 0, off: 0, lateDays: 0, missing: 0 };
  for (const row of rows) {
    totals.present += row.presentDays;
    totals.paidLeave += row.paidLeaveDays;
    totals.unpaidLeave += row.unpaidLeaveDays;
    totals.absent += row.absentDays;
    totals.off += row.offDays;
    const flags = parseAttendanceFlags(row.flags);
    if (flags.includes('Late')) {
      totals.lateDays += 1;
    }
    if (flags.includes('MissingPunch')) {
      totals.missing += 1;
    }
  }
  return totals;
}

export function liveStatusTone(status: LiveStatus): StatusTone {
  switch (status) {
    case 'In':
    case 'OnDuty':
      return 'success';
    case 'Late':
    case 'Absent':
      return 'danger';
    case 'Expected':
      return 'warning';
    case 'OnLeave':
      return 'brand';
    default:
      return 'informative';
  }
}

/** How many of the board's employees stand at each status. */
export function boardCounts(rows: readonly AttendanceBoardRow[]): Record<LiveStatus, number> {
  const counts = Object.fromEntries(LIVE_STATUSES.map((status) => [status, 0])) as Record<LiveStatus, number>;
  for (const row of rows) {
    counts[row.status] += 1;
  }
  return counts;
}

/**
 * The board's rows a status and a search keep (name, employee code, department or shift code), those to chase first
 * (late, absent) at the top, then by name.
 */
export function filterBoard(
  rows: readonly AttendanceBoardRow[],
  status: LiveStatus | undefined,
  search: string,
): AttendanceBoardRow[] {
  const term = search.trim().toLowerCase();
  const order = (s: LiveStatus) => LIVE_STATUSES.indexOf(s);
  return rows
    .filter((row) => !status || row.status === status)
    .filter(
      (row) =>
        !term ||
        [row.employeeName, row.employeeCode, row.departmentName, row.shiftCode].some((text) =>
          text?.toLowerCase().includes(term),
        ),
    )
    .sort((a, b) => order(a.status) - order(b.status) || a.employeeName.localeCompare(b.employeeName));
}

/** What the board says of an employee beside the status: since when they are in, when they left, when they are due. */
export function boardDetail(row: AttendanceBoardRow): string {
  const offDay = row.dayKind === 'Holiday' ? 'a holiday' : 'a week off';
  const onOffDay = row.dayKind === 'Working' ? [] : [`working on ${offDay}`];
  switch (row.status) {
    case 'In':
      return [
        `In since ${formatTime(row.firstIn)}`,
        ...(row.lateMinutes > 0 ? [`${formatMinutes(row.lateMinutes)} late`] : []),
        ...(row.punchCount > 1 ? [`back at ${formatTime(row.lastPunch)}`] : []),
        ...onOffDay,
      ].join(' · ');
    case 'Left':
      return [
        `Left at ${formatTime(row.lastPunch)}`,
        ...(row.lateMinutes > 0 ? [`${formatMinutes(row.lateMinutes)} late`] : []),
        ...(row.earlyExitMinutes > 0 ? [`${formatMinutes(row.earlyExitMinutes)} early`] : []),
        ...onOffDay,
      ].join(' · ');
    case 'Late':
      return `Shift began at ${formatTime(row.shiftStart)}, ${formatMinutes(row.lateMinutes)} ago`;
    case 'Expected':
      return `Due at ${formatTime(row.shiftStart)}`;
    case 'Absent':
      return `No punch in the shift (ended ${formatTime(row.shiftEnd)})`;
    case 'OnLeave':
      return row.leaveDays < 1 ? 'Half a day of leave' : 'Approved leave';
    case 'OnDuty':
      return 'Approved duty away from the hospital';
    case 'Off':
      return row.dayKind === 'Holiday' ? 'Holiday' : 'Week off';
    case 'NoShift':
      return 'No shift planned: no roster entry, usual shift or punch';
  }
}

/** "NGT 8 · MOR 4": the days worked on each shift, most first; null when none had a shift. */
export function shiftDaysText(shifts: readonly ShiftDaysDto[]): string | null {
  return shifts.length > 0 ? shifts.map((s) => `${s.code} ${s.days}`).join(' · ') : null;
}

/**
 * The month's sheet as CSV rows: a heading row, then one row per employee, with a column for the days worked on each
 * shift any of them worked (by code) after the night duties, for the shift and night-duty allowances.
 */
export function summaryCsvRows(rows: readonly AttendanceSummaryRow[]): (string | number)[][] {
  const codes = [...new Set(rows.flatMap((r) => r.shifts.map((s) => s.code)))].sort();
  return [
    [
      'Employee code',
      'Employee',
      'Department',
      'Days recorded',
      'Present',
      'Paid leave',
      'Unpaid leave',
      'Absent',
      'Off days',
      'Late days',
      'Late minutes',
      'Overtime minutes',
      'OT-In to OT-Out minutes',
      'Short minutes (days where known)',
      'Days short hours not known',
      'Missed punches',
      'Night duties',
      ...codes.map((code) => `Days on ${code}`),
    ],
    ...rows.map((r) => [
      r.employeeCode,
      r.employeeName,
      r.departmentName ?? '',
      r.recordedDays,
      r.presentDays,
      r.paidLeaveDays,
      r.unpaidLeaveDays,
      r.absentDays,
      r.offDays,
      r.lateDays,
      r.lateMinutes,
      r.overtimeMinutes,
      r.overtimeWindowMinutes,
      r.shortfallMinutes,
      r.shortfallUnknownDays,
      r.missingPunchDays,
      r.nightShifts,
      ...codes.map((code) => r.shifts.find((s) => s.code === code)?.days ?? 0),
    ]),
  ];
}
