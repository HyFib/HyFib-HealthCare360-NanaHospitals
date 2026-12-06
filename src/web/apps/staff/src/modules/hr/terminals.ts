import { formatDateOnly, formatNumber } from '@hc360/core';
import type { BiometricDeviceDto, NotEnrolledEmployeeDto, TerminalPullResult, TerminalUserDto } from '@/modules/hr/api';

/**
 * Plain words for attendance terminals (INT-BIO): whether a terminal is working, how far its clock has drifted, what
 * a read brought in, how full its memory is and where each person enrolled on it stands. Terminals either send their
 * punches (push) or are read by HC360 (pull).
 */

type Tone = 'success' | 'warning' | 'danger' | 'informative';

/** A terminal clock this far out is pointed out (BiometricPullService.ClockWarningSeconds). */
export const CLOCK_WARNING_SECONDS = 120;

export const DEFAULT_PULL_PORT = 4370;
export const DEFAULT_PULL_MINUTES = 10;
export const MAX_PULL_MINUTES = 1440;

/** The status shown for a terminal: working, not heard from, or not read, with the reason. */
export function terminalStatus(device: BiometricDeviceDto): { label: string; tone: Tone; detail: string | null } {
  if (!device.isActive) {
    return { label: 'Switched off here', tone: 'informative', detail: null };
  }
  if (device.connection === 'Pull') {
    if (device.lastPullError) {
      return {
        label: device.isOnline ? 'Last read failed' : 'Not read',
        tone: device.isOnline ? 'warning' : 'danger',
        detail: device.lastPullError,
      };
    }
    if (!device.lastPullAt) {
      return { label: 'Not read yet', tone: 'informative', detail: null };
    }
    return device.isOnline
      ? { label: 'Read', tone: 'success', detail: null }
      : { label: 'Not read lately', tone: 'danger', detail: null };
  }
  if (device.isOnline) {
    return { label: 'Online', tone: 'success', detail: null };
  }
  return device.lastPushAt || device.lastHandshakeAt
    ? { label: 'Not heard from', tone: 'danger', detail: null }
    : { label: 'Never connected', tone: 'danger', detail: null };
}

/** How the terminal's punches reach HC360, in a few words. */
export function connectionText(device: BiometricDeviceDto): string {
  if (device.connection === 'Push') {
    return 'Sends its punches';
  }
  const where = device.pullAddress
    ? `${device.pullAddress}${device.pullPort === DEFAULT_PULL_PORT ? '' : `:${device.pullPort}`}`
    : 'no address';
  return `Read every ${everyText(device.pullEveryMinutes)} at ${where}`;
}

/** "10 minutes", "1 hour", "1 day". */
export function everyText(minutes: number): string {
  if (minutes % 1440 === 0) {
    return plural(minutes / 1440, 'day');
  }
  if (minutes % 60 === 0) {
    return plural(minutes / 60, 'hour');
  }
  return plural(minutes, 'minute');
}

/** "Clock 7 min fast" when a terminal’s clock is out by more than two minutes; null otherwise. */
export function clockDrift(offsetSeconds: number | null | undefined): string | null {
  if (offsetSeconds === null || offsetSeconds === undefined || Math.abs(offsetSeconds) < CLOCK_WARNING_SECONDS) {
    return null;
  }
  const minutes = Math.round(Math.abs(offsetSeconds) / 60);
  const amount = minutes >= 120 ? plural(Math.round(minutes / 60), 'hour') : `${minutes} min`;
  return `Clock ${amount} ${offsetSeconds > 0 ? 'fast' : 'slow'}`;
}

/** A read in a sentence, and what to do about anything left out. */
export function readSummary(result: TerminalPullResult): { title: string; detail: string | null } {
  if (!result.success || !result.punches) {
    return { title: 'The terminal could not be read', detail: result.error };
  }
  const { accepted, duplicates, unknownPins, rejected } = result.punches;
  const title = accepted === 0 ? 'No new punches' : `${plural(accepted, 'new punch', 'new punches')} read`;
  const notes: string[] = [];
  if (duplicates > 0) {
    notes.push(`${plural(duplicates, 'punch was', 'punches were')} already here.`);
  }
  if (unknownPins > 0) {
    notes.push(
      `${plural(unknownPins, 'punch is', 'punches are')} from employee numbers not yet given to anyone; they are linked when HR gives the number to an employee.`,
    );
  }
  if (rejected > 0) {
    notes.push(
      `${plural(rejected, 'punch was', 'punches were')} left out: stamped in the future or more than 90 days ago. Check the terminal’s clock.`,
    );
  }
  const drift = clockDrift(result.clockOffsetSeconds);
  if (drift) {
    notes.push(`${drift}: set the terminal’s clock.`);
  }
  return { title, detail: notes.length > 0 ? notes.join(' ') : null };
}

/** Punches or people filling this much of a terminal's room are pointed out (BiometricDevice.MemoryWarningPercent). */
export const MEMORY_WARNING_PERCENT = 90;

/** How much of a terminal's room is used, in whole percent (rounded down, at most 100); null when it is not known. */
export function percentUsed(used: number | null, capacity: number | null): number | null {
  if (used === null || capacity === null || capacity <= 0) {
    return null;
  }
  return Math.min(100, Math.floor((100 * Math.max(used, 0)) / capacity));
}

/** "Memory for punches 92% full" for punches and for people filling nine tenths of the terminal's room. */
export function memoryWarnings(device: BiometricDeviceDto): string[] {
  const warnings: string[] = [];
  const records = percentUsed(device.recordCount, device.recordCapacity);
  if (records !== null && records >= MEMORY_WARNING_PERCENT) {
    warnings.push(`Memory for punches ${records}% full`);
  }
  const users = percentUsed(device.userCount, device.userCapacity);
  if (users !== null && users >= MEMORY_WARNING_PERCENT) {
    warnings.push(`Memory for people ${users}% full`);
  }
  return warnings;
}

/** "41,250 of 1,00,000 (41%)"; just the count when the terminal does not say its room; null when it has not said. */
export function usageText(used: number | null, capacity: number | null): string | null {
  if (used === null) {
    return null;
  }
  const percent = percentUsed(used, capacity);
  return percent === null ? formatNumber(used) : `${formatNumber(used)} of ${formatNumber(capacity)} (${percent}%)`;
}

/** The model and firmware a terminal reports, e.g. "SpeedFace-V5L · firmware Ver 6.60"; null when it has not said. */
export function aboutText(device: BiometricDeviceDto): string | null {
  const parts = [device.reportedModel, device.firmware ? `firmware ${device.firmware}` : null].filter(Boolean);
  return parts.length > 0 ? parts.join(' · ') : null;
}

/** Ways to narrow the people on a terminal. */
export type RollFilter = 'unlinked' | 'left' | 'disabled' | 'admin';

export const ROLL_FILTERS: { value: RollFilter; label: string }[] = [
  { value: 'unlinked', label: 'Not linked to an employee' },
  { value: 'left', label: 'Have left' },
  { value: 'disabled', label: 'Switched off on the terminal' },
  { value: 'admin', label: 'Administrators of the terminal' },
];

const inFilter: Record<RollFilter, (user: TerminalUserDto) => boolean> = {
  unlinked: (u) => !u.employeeId,
  left: (u) => Boolean(u.employeeId) && u.employeeStatus === 'Separated',
  disabled: (u) => u.isDisabled,
  admin: (u) => u.isAdministrator,
};

/**
 * Where a person on a terminal stands: a number no employee has (their punches wait), someone who has left and can
 * still punch, switched off on the terminal, or linked to an employee working here.
 */
export function terminalUserStatus(user: TerminalUserDto): { label: string; tone: Tone; detail: string | null } {
  if (!user.employeeId) {
    return {
      label: 'Not linked',
      tone: 'warning',
      detail:
        user.unmatchedPunches > 0
          ? `No employee has this number; ${plural(user.unmatchedPunches, 'punch waits', 'punches wait')} for one.`
          : 'No employee has this number.',
    };
  }
  if (user.employeeStatus === 'Separated') {
    return {
      label: 'Left',
      tone: 'danger',
      detail: `${user.leavingDate ? `Left on ${formatDateOnly(user.leavingDate)}` : 'Has left'}: remove them from the terminal.`,
    };
  }
  if (user.isDisabled) {
    return { label: 'Switched off', tone: 'informative', detail: 'Their punches are refused on the terminal.' };
  }
  return { label: 'Linked', tone: 'success', detail: null };
}

/** How many people on a terminal are in each group, and how many are linked to an employee working here. */
export function rollCounts(users: TerminalUserDto[]): Record<RollFilter | 'linked', number> {
  const counts = { linked: 0, unlinked: 0, left: 0, disabled: 0, admin: 0 };
  for (const user of users) {
    for (const filter of ROLL_FILTERS) {
      if (inFilter[filter.value](user)) {
        counts[filter.value] += 1;
      }
    }
    if (user.employeeId && user.employeeStatus !== 'Separated') {
      counts.linked += 1;
    }
  }
  return counts;
}

/** The people in a group (all when none), found by number, the name on the terminal, or the employee's name or code. */
export function filterRoll(
  users: TerminalUserDto[],
  filter: RollFilter | undefined,
  search: string,
): TerminalUserDto[] {
  const term = search.trim().toLowerCase();
  return users.filter(
    (u) =>
      (!filter || inFilter[filter](u)) &&
      (!term || [u.pin, u.name, u.employeeName, u.employeeCode].some((text) => text?.toLowerCase().includes(term))),
  );
}

/** What to do so someone can punch on the terminal. */
export function enrolHint(employee: NotEnrolledEmployeeDto): string {
  return employee.pin
    ? `Enrol them on the terminal as ${employee.pin}.`
    : 'Give them a terminal number on their record, then enrol them on the terminal with it.';
}

function plural(count: number, one: string, many = `${one}s`): string {
  return `${count} ${count === 1 ? one : many}`;
}
