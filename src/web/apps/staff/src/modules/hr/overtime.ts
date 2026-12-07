/** Pure rules of the overtime screens (the server checks every one again and says why when it refuses). */
import { diffDays, formatTimeOfDay } from './shared/dates';
import type { StatusTone } from '@hc360/ui';
import type { OvertimePolicyDto, OvertimeReconciliationDto, OvertimeRequestDto, RaiseOvertimeRequest } from './api';
import { parseAttendanceFlags } from './attendance';
import type { OvertimeCategory, OvertimeLocation, OvertimeStatus } from './labels';

export const MAX_OVERTIME_MINUTES = 960;
/** The shortest overtime applied for; the server asks for more when the hospital pays overtime in longer blocks. */
export const MIN_OVERTIME_MINUTES = 30;
export const MAX_DAYS_AHEAD = 31;
export const MAX_DAYS_BACK = 31;
export const MIN_REASON = 10;
export const MAX_REASON = 500;
export const MAX_PLACE = 200;

function minutesOfDay(time: string): number | null {
  const match = /^(\d{2}):(\d{2})/.exec(time);
  if (!match) {
    return null;
  }
  const hours = Number(match[1]);
  const minutes = Number(match[2]);
  return hours > 23 || minutes > 59 ? null : hours * 60 + minutes;
}

/**
 * The minutes between a start and an end time ("HH:mm"). An end earlier than the start is the next morning's, as the server
 * reads it; the same time twice is not overtime at all (null), and neither is a time not yet typed.
 */
export function overtimeSpanMinutes(start: string, end: string): number | null {
  const from = minutesOfDay(start);
  const to = minutesOfDay(end);
  if (from === null || to === null || from === to) {
    return null;
  }
  return to > from ? to - from : to + 1440 - from;
}

/** True when the end is the next morning's (it is earlier than the start). */
export function endsNextDay(start: string, end: string): boolean {
  const from = minutesOfDay(start);
  const to = minutesOfDay(end);
  return from !== null && to !== null && from !== to && to < from;
}

export interface OvertimeFormValues {
  workDate: string;
  startTime: string;
  endTime: string;
  category: OvertimeCategory | '';
  location: OvertimeLocation;
  place: string;
  reason: string;
}

/** What is wrong with an application, field by field (empty when it can be sent). `today` is the hospital's today. */
export function validateOvertime(
  v: OvertimeFormValues,
  today: string,
): Partial<Record<keyof OvertimeFormValues, string>> {
  const problems: Partial<Record<keyof OvertimeFormValues, string>> = {};
  if (!/^\d{4}-\d{2}-\d{2}$/.test(v.workDate)) {
    problems.workDate = 'Choose the day the overtime starts.';
  } else if (diffDays(today, v.workDate) > MAX_DAYS_AHEAD) {
    problems.workDate = `Overtime is applied for at most ${MAX_DAYS_AHEAD} days ahead.`;
  } else if (diffDays(v.workDate, today) > MAX_DAYS_BACK) {
    problems.workDate = `Overtime is applied for within ${MAX_DAYS_BACK} days of the day worked at the most.`;
  }
  if (minutesOfDay(v.startTime) === null) {
    problems.startTime = 'Enter the time the overtime starts.';
  }
  if (minutesOfDay(v.endTime) === null) {
    problems.endTime = 'Enter the time the overtime ends.';
  } else if (v.startTime === v.endTime) {
    problems.endTime = 'Overtime ends at a different time than it starts.';
  } else {
    const minutes = overtimeSpanMinutes(v.startTime, v.endTime);
    if (minutes !== null && minutes < MIN_OVERTIME_MINUTES) {
      problems.endTime = `Overtime is applied for in blocks of at least ${MIN_OVERTIME_MINUTES} minutes.`;
    } else if (minutes !== null && minutes > MAX_OVERTIME_MINUTES) {
      problems.endTime = `One request covers at most ${MAX_OVERTIME_MINUTES / 60} hours; raise another for the rest.`;
    }
  }
  if (!v.category) {
    problems.category = 'Choose what the overtime is for.';
  }
  if (v.location === 'OffPremises' && v.place.trim() === '') {
    problems.place = 'Say where the overtime is.';
  } else if (v.place.length > MAX_PLACE) {
    problems.place = `Use at most ${MAX_PLACE} characters.`;
  }
  const reason = v.reason.trim();
  if (reason.length < MIN_REASON) {
    problems.reason = `Give the reason in at least ${MIN_REASON} characters.`;
  } else if (reason.length > MAX_REASON) {
    problems.reason = `Use at most ${MAX_REASON} characters.`;
  }
  return problems;
}

/** The request the server takes: times as "HH:mm:ss", the place only for overtime away from the hospital. */
export function overtimeRequestOf(v: OvertimeFormValues): RaiseOvertimeRequest {
  return {
    workDate: v.workDate,
    startTime: `${v.startTime}:00`,
    endTime: `${v.endTime}:00`,
    category: v.category as OvertimeCategory,
    location: v.location,
    place: v.location === 'OffPremises' ? v.place.trim() : null,
    reason: v.reason.trim(),
  };
}

/**
 * How the reader's evidence stands against what was asked: not worked out yet, enough, or short (the reader shows fewer
 * minutes than were asked: at most those are paid). An unclosed OT-In is called out on its own, as it proves nothing yet.
 */
export type EvidenceVerdict = 'not-computed' | 'enough' | 'short' | 'none';

export function evidenceVerdict(request: Pick<OvertimeRequestDto, 'minutes' | 'evidence'>): EvidenceVerdict {
  const { evidence, minutes } = request;
  if (!evidence.computed) {
    return 'not-computed';
  }
  if (evidence.overtimeMinutes <= 0) {
    return 'none';
  }
  return evidence.overtimeMinutes < minutes ? 'short' : 'enough';
}

/**
 * The most that can be paid for the request: the smaller of what was asked and what the reader shows for the day. Payroll
 * pays in whole blocks and shares a day's reader overtime among that day's requests, so it may pay less.
 */
export function payableMinutes(request: Pick<OvertimeRequestDto, 'minutes' | 'evidence'>): number {
  return request.evidence.computed ? Math.min(request.minutes, request.evidence.overtimeMinutes) : 0;
}

export function hasInferredStart(request: Pick<OvertimeRequestDto, 'evidence'>): boolean {
  return parseAttendanceFlags(request.evidence.flags).includes('OvertimeStartInferred');
}

export function hasUnclosedOtIn(request: Pick<OvertimeRequestDto, 'evidence'>): boolean {
  return parseAttendanceFlags(request.evidence.flags).includes('OvertimeUnclosed');
}

/** Requests that can still be withdrawn by the employee. */
export function canCancelOvertime(request: Pick<OvertimeRequestDto, 'status'>): boolean {
  return request.status === 'PendingOperations' || request.status === 'PendingHr';
}

/** The terms in force on a date: the latest version from on or before it, else null (the defaults apply). */
export function policyInForce(versions: readonly OvertimePolicyDto[], date: string): OvertimePolicyDto | null {
  return (
    [...versions]
      .filter((v) => v.effectiveFrom <= date)
      .sort((a, b) => a.effectiveFrom.localeCompare(b.effectiveFrom))
      .at(-1) ?? null
  );
}

export const BLOCK_CHOICES = [1, 5, 10, 15, 30, 60] as const;

export interface PolicyFormValues {
  effectiveMonth: string;
  standardMonthlyHours: string;
  rateMultiplier: string;
  blockMinutes: string;
  applyWithinDays: string;
  notes: string;
}

/** Why a new version of the terms cannot be saved, in words (empty when it can). */
export function validatePolicyForm(v: PolicyFormValues, existing: readonly OvertimePolicyDto[]): string[] {
  const problems: string[] = [];
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(v.effectiveMonth)) {
    problems.push('Choose the month the terms take effect from: they apply from the first of that month.');
  } else if (existing.some((p) => p.effectiveFrom.slice(0, 7) === v.effectiveMonth)) {
    problems.push('There are already overtime terms from that month. Add a version from a later month instead.');
  }
  const hours = Number(v.standardMonthlyHours);
  if (v.standardMonthlyHours.trim() === '' || !Number.isFinite(hours) || hours < 100 || hours > 300) {
    problems.push('Enter the standard hours of a month between 100 and 300.');
  }
  const rate = Number(v.rateMultiplier);
  if (v.rateMultiplier.trim() === '' || !Number.isFinite(rate) || rate < 1 || rate > 4) {
    problems.push('Enter the rate multiple between 1 and 4.');
  }
  if (!BLOCK_CHOICES.includes(Number(v.blockMinutes) as (typeof BLOCK_CHOICES)[number])) {
    problems.push('Pay overtime in blocks of 1, 5, 10, 15, 30 or 60 minutes.');
  }
  const days = Number(v.applyWithinDays);
  if (v.applyWithinDays.trim() === '' || !Number.isInteger(days) || days < 0 || days > 31) {
    problems.push('Enter the days allowed for applying, from 0 to 31.');
  }
  if (v.notes.length > 500) {
    problems.push('Notes can have at most 500 characters.');
  }
  return problems;
}

/** Below twice the hourly wage is under the statutory minimum for covered employees (Code on Wages, 2019, s.14). */
export function belowStatutoryRate(rateMultiplier: string): boolean {
  const rate = Number(rateMultiplier);
  return rateMultiplier.trim() !== '' && Number.isFinite(rate) && rate < 2;
}

export function policyRequestOf(v: PolicyFormValues) {
  return {
    effectiveFrom: `${v.effectiveMonth}-01`,
    standardMonthlyHours: Number(v.standardMonthlyHours),
    rateMultiplier: Number(v.rateMultiplier),
    blockMinutes: Number(v.blockMinutes),
    applyWithinDays: Number(v.applyWithinDays),
    notes: v.notes.trim() || null,
  };
}

/** The CSV of a month's reconciliation: one row per employee-day. */
export function reconciliationRows(
  data: OvertimeReconciliationDto,
  labelOf: (kind: string) => string,
): (string | number)[][] {
  const header = [
    'Code',
    'Employee',
    'Date',
    'Evidenced (min)',
    'Approved (min)',
    'Pending (min)',
    'Payable (min)',
    'Exceptions',
  ];
  const rows = data.employees.flatMap((e) =>
    e.days.map((d) => [
      e.employeeCode,
      e.employeeName,
      d.date,
      d.evidencedMinutes,
      d.approvedMinutes,
      d.pendingMinutes,
      d.payableMinutes,
      d.exceptions.map(labelOf).join('; '),
    ]),
  );
  return [header, ...rows];
}

export function overtimeStatusTone(status: OvertimeStatus): StatusTone {
  switch (status) {
    case 'Approved':
      return 'success';
    case 'Rejected':
      return 'danger';
    case 'Cancelled':
      return 'subtle';
    default:
      return 'warning';
  }
}

/** "9:00 PM – 1:00 AM (next day)". */
export function overtimeTimes(request: Pick<OvertimeRequestDto, 'startTime' | 'endTime'>): string {
  const nextDay = request.endTime.slice(0, 5) <= request.startTime.slice(0, 5);
  return `${formatTimeOfDay(request.startTime)} – ${formatTimeOfDay(request.endTime)}${nextDay ? ' (next day)' : ''}`;
}

/**
 * Where an approved request was paid: "Paid in November 2026", "Paid in the full and final settlement" for an employee who left
 * before a payroll paid it, or "Not paid yet" while neither has (a request whose day proves nothing is not paid). Null for a
 * request that is not approved: nothing is to be paid.
 */
export function paymentText(request: Pick<OvertimeRequestDto, 'status' | 'paidIn'>): string | null {
  const paid = request.paidIn;
  if (paid && paid.payrollRunId === null) {
    return 'Paid in the full and final settlement';
  }
  if (paid) {
    const month = new Intl.DateTimeFormat('en-IN', { month: 'long', year: 'numeric', timeZone: 'UTC' }).format(
      Date.UTC(paid.year, paid.month - 1, 1),
    );
    return `Paid in ${month}`;
  }
  return request.status === 'Approved' ? 'Not paid yet' : null;
}
