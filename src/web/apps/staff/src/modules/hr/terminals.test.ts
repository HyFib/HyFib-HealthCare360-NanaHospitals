import { formatDateOnly } from '@hc360/core';
import { describe, expect, it } from 'vitest';
import type { BiometricDeviceDto, TerminalPullResult, TerminalUserDto } from './api';
import {
  aboutText,
  clockDrift,
  connectionText,
  enrolHint,
  everyText,
  filterRoll,
  memoryWarnings,
  percentUsed,
  readSummary,
  rollCounts,
  terminalStatus,
  terminalUserStatus,
  usageText,
} from './terminals';

const device = (overrides: Partial<BiometricDeviceDto> = {}): BiometricDeviceDto => ({
  id: 'd1',
  serialNumber: 'CQZ7232460163',
  name: 'Main gate',
  location: null,
  departmentId: null,
  model: null,
  allowedIpAddress: null,
  hasApiKey: false,
  isActive: true,
  lastPushAt: null,
  lastHandshakeAt: null,
  lastIpAddress: null,
  isOnline: false,
  version: 1,
  connection: 'Pull',
  pullAddress: '192.168.1.201',
  pullPort: 4370,
  pullEveryMinutes: 10,
  lastPullAt: null,
  lastPullError: null,
  clockOffsetSeconds: null,
  offlineSince: null,
  firmware: null,
  reportedModel: null,
  userCount: null,
  userCapacity: null,
  fingerprintCount: null,
  fingerprintCapacity: null,
  faceCount: null,
  faceCapacity: null,
  recordCount: null,
  recordCapacity: null,
  infoReadAt: null,
  ...overrides,
});

const person = (overrides: Partial<TerminalUserDto> & Pick<TerminalUserDto, 'pin'>): TerminalUserDto => ({
  name: null,
  isAdministrator: false,
  isDisabled: false,
  employeeId: null,
  employeeCode: null,
  employeeName: null,
  employeeStatus: null,
  leavingDate: null,
  unmatchedPunches: 0,
  ...overrides,
});

const linked = (pin: string, name: string, overrides: Partial<TerminalUserDto> = {}) =>
  person({
    pin,
    employeeId: `e-${pin}`,
    employeeCode: `E-${pin}`,
    employeeName: name,
    employeeStatus: 'Active',
    ...overrides,
  });

const result = (overrides: Partial<TerminalPullResult> = {}): TerminalPullResult => ({
  success: true,
  error: null,
  read: 12,
  earlier: 0,
  punches: { accepted: 3, duplicates: 9, unknownPins: 0, rejected: 0 },
  clockOffsetSeconds: 4,
  ...overrides,
});

describe('attendance terminals', () => {
  it('says whether a terminal HC360 reads is working, and why not', () => {
    expect(terminalStatus(device())).toMatchObject({ label: 'Not read yet', tone: 'informative' });
    expect(terminalStatus(device({ lastPullAt: '2026-10-08T04:00:00Z', isOnline: true }))).toMatchObject({
      label: 'Read',
      tone: 'success',
    });
    expect(
      terminalStatus(device({ lastPullAt: '2026-10-08T04:00:00Z', lastPullError: 'No answer.', isOnline: true })),
    ).toEqual({ label: 'Last read failed', tone: 'warning', detail: 'No answer.' });
    expect(terminalStatus(device({ lastPullAt: '2026-10-08T04:00:00Z', lastPullError: 'No answer.' }))).toMatchObject({
      label: 'Not read',
      tone: 'danger',
    });
    expect(terminalStatus(device({ lastPullAt: '2026-10-08T04:00:00Z' }))).toMatchObject({ label: 'Not read lately' });
    expect(terminalStatus(device({ isActive: false })).label).toBe('Switched off here');
  });

  it('says whether a terminal that sends its punches is heard from', () => {
    const push = device({ connection: 'Push', pullAddress: null });
    expect(terminalStatus({ ...push, isOnline: true }).label).toBe('Online');
    expect(terminalStatus({ ...push, lastHandshakeAt: '2026-10-08T04:00:00Z' }).label).toBe('Not heard from');
    expect(terminalStatus(push).label).toBe('Never connected');
  });

  it('describes how punches reach HC360', () => {
    expect(connectionText(device())).toBe('Read every 10 minutes at 192.168.1.201');
    expect(connectionText(device({ pullPort: 5005, pullEveryMinutes: 60 }))).toBe(
      'Read every 1 hour at 192.168.1.201:5005',
    );
    expect(connectionText(device({ connection: 'Push' }))).toBe('Sends its punches');
    expect(everyText(1)).toBe('1 minute');
    expect(everyText(1440)).toBe('1 day');
    expect(everyText(90)).toBe('90 minutes');
  });

  it('points out a clock more than two minutes out', () => {
    expect(clockDrift(null)).toBeNull();
    expect(clockDrift(119)).toBeNull();
    expect(clockDrift(420)).toBe('Clock 7 min fast');
    expect(clockDrift(-180)).toBe('Clock 3 min slow');
    expect(clockDrift(3 * 3600)).toBe('Clock 3 hours fast');
  });

  it('sums up a read and says what to do about what was left out', () => {
    expect(readSummary(result())).toEqual({ title: '3 new punches read', detail: '9 punches were already here.' });
    expect(readSummary(result({ punches: { accepted: 1, duplicates: 0, unknownPins: 1, rejected: 0 } }))).toEqual({
      title: '1 new punch read',
      detail:
        '1 punch is from employee numbers not yet given to anyone; they are linked when HR gives the number to an employee.',
    });
    const late = readSummary(
      result({ punches: { accepted: 0, duplicates: 0, unknownPins: 0, rejected: 2 }, clockOffsetSeconds: 900 }),
    );
    expect(late.title).toBe('No new punches');
    expect(late.detail).toContain('2 punches were left out');
    expect(late.detail).toContain('Clock 15 min fast: set the terminal’s clock.');
    expect(readSummary(result({ success: false, error: 'No answer.', punches: null }))).toEqual({
      title: 'The terminal could not be read',
      detail: 'No answer.',
    });
  });

  it('says how full a terminal is, and warns at nine tenths of its room for punches or people', () => {
    expect(percentUsed(899, 1000)).toBe(89);
    expect(percentUsed(1200, 1000)).toBe(100);
    expect(percentUsed(5, null)).toBeNull();
    expect(percentUsed(null, 1000)).toBeNull();
    expect(percentUsed(5, 0)).toBeNull();

    expect(memoryWarnings(device({ recordCount: 89_999, recordCapacity: 100_000 }))).toEqual([]);
    expect(memoryWarnings(device({ recordCount: 92_000, recordCapacity: 100_000 }))).toEqual([
      'Memory for punches 92% full',
    ]);
    expect(
      memoryWarnings(device({ recordCount: 95_000, recordCapacity: 100_000, userCount: 2_900, userCapacity: 3_000 })),
    ).toEqual(['Memory for punches 95% full', 'Memory for people 96% full']);
    expect(memoryWarnings(device({ recordCount: 95_000 }))).toEqual([]);

    expect(usageText(41_250, 100_000)).toBe('41,250 of 1,00,000 (41%)');
    expect(usageText(120, null)).toBe('120');
    expect(usageText(null, 3_000)).toBeNull();
  });

  it('names the model and firmware the terminal reports', () => {
    expect(aboutText(device())).toBeNull();
    expect(aboutText(device({ reportedModel: 'SpeedFace-V5L', firmware: 'Ver 6.60 Apr 28 2017' }))).toBe(
      'SpeedFace-V5L · firmware Ver 6.60 Apr 28 2017',
    );
    expect(aboutText(device({ firmware: 'HC360 training terminal' }))).toBe('firmware HC360 training terminal');
  });

  it('says where each person on a terminal stands, and what to do about it', () => {
    expect(terminalUserStatus(linked('9', 'Anitha Rajan'))).toEqual({ label: 'Linked', tone: 'success', detail: null });
    expect(terminalUserStatus(person({ pin: '101', unmatchedPunches: 3 }))).toEqual({
      label: 'Not linked',
      tone: 'warning',
      detail: 'No employee has this number; 3 punches wait for one.',
    });
    expect(terminalUserStatus(person({ pin: '102' })).detail).toBe('No employee has this number.');
    expect(terminalUserStatus(person({ pin: '103', unmatchedPunches: 1 })).detail).toBe(
      'No employee has this number; 1 punch waits for one.',
    );
    const left = linked('10', 'Bala Murugan', {
      employeeStatus: 'Separated',
      leavingDate: '2026-11-30',
      isDisabled: true,
    });
    expect(terminalUserStatus(left)).toEqual({
      label: 'Left',
      tone: 'danger',
      detail: `Left on ${formatDateOnly('2026-11-30')}: remove them from the terminal.`,
    });
    expect(terminalUserStatus(linked('11', 'Chitra Devi', { isDisabled: true }))).toMatchObject({
      label: 'Switched off',
      tone: 'informative',
    });
  });

  it('counts and narrows the people on a terminal, and finds them by number, name or employee', () => {
    const roll = [
      linked('9', 'Anitha Rajan', { name: 'ANITHA', isAdministrator: true }),
      linked('10', 'Bala Murugan', { employeeStatus: 'Separated', leavingDate: '2026-11-30' }),
      linked('11', 'Chitra Devi', { isDisabled: true }),
      person({ pin: '101', name: 'TEMP DRIVER', unmatchedPunches: 3 }),
    ];
    expect(rollCounts(roll)).toEqual({ linked: 2, unlinked: 1, left: 1, disabled: 1, admin: 1 });
    expect(rollCounts([])).toEqual({ linked: 0, unlinked: 0, left: 0, disabled: 0, admin: 0 });

    const pins = (users: TerminalUserDto[]) => users.map((u) => u.pin);
    expect(pins(filterRoll(roll, undefined, ''))).toEqual(['9', '10', '11', '101']);
    expect(pins(filterRoll(roll, 'unlinked', ''))).toEqual(['101']);
    expect(pins(filterRoll(roll, 'left', ''))).toEqual(['10']);
    expect(pins(filterRoll(roll, 'admin', ''))).toEqual(['9']);
    expect(pins(filterRoll(roll, undefined, 'driver'))).toEqual(['101']);
    expect(pins(filterRoll(roll, undefined, ' chitra '))).toEqual(['11']);
    expect(pins(filterRoll(roll, undefined, 'e-10'))).toEqual(['10']);
    expect(pins(filterRoll(roll, undefined, '10'))).toEqual(['10', '101']);
    expect(pins(filterRoll(roll, 'left', 'anitha'))).toEqual([]);
  });

  it('says how to let someone not enrolled punch on the terminal', () => {
    expect(enrolHint({ employeeId: 'e1', employeeCode: 'E-1', employeeName: 'Dinesh Babu', pin: '1042' })).toBe(
      'Enrol them on the terminal as 1042.',
    );
    expect(enrolHint({ employeeId: 'e2', employeeCode: 'E-2', employeeName: 'Ezhil Arasi', pin: null })).toBe(
      'Give them a terminal number on their record, then enrol them on the terminal with it.',
    );
  });
});
