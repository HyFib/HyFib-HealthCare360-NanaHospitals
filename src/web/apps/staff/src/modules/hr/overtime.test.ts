import { parseAttendanceFlags } from './attendance';
import { attendanceFlagLabel, overtimeExceptionLabel } from './labels';
import { describe, expect, it } from 'vitest';
import type { OvertimePolicyDto, OvertimeReconciliationDto } from './api';
import {
  belowStatutoryRate,
  endsNextDay,
  evidenceVerdict,
  overtimeRequestOf,
  overtimeSpanMinutes,
  payableMinutes,
  policyInForce,
  reconciliationRows,
  validateOvertime,
  validatePolicyForm,
  type OvertimeFormValues,
  type PolicyFormValues,
} from './overtime';

const TODAY = '2026-12-06';
const OK: OvertimeFormValues = {
  workDate: '2026-12-05',
  startTime: '20:00',
  endTime: '23:30',
  category: 'Emergency',
  location: 'OnPremises',
  place: '',
  reason: 'Two emergency admissions at night.',
};

describe('the hours of an application', () => {
  it('counts an end earlier than the start as the next morning', () => {
    expect(overtimeSpanMinutes('20:00', '23:30')).toBe(210);
    expect(overtimeSpanMinutes('21:00', '01:00')).toBe(240);
    expect(overtimeSpanMinutes('22:00', '06:00')).toBe(480);
    expect(endsNextDay('21:00', '01:00')).toBe(true);
    expect(endsNextDay('20:00', '23:30')).toBe(false);
  });

  it('is nothing for the same time twice or a time not typed yet', () => {
    expect(overtimeSpanMinutes('20:00', '20:00')).toBeNull();
    expect(overtimeSpanMinutes('', '20:00')).toBeNull();
    expect(endsNextDay('20:00', '20:00')).toBe(false);
  });
});

describe('validating an application', () => {
  it('accepts a complete application and sends the times with seconds and no place on the premises', () => {
    expect(validateOvertime(OK, TODAY)).toEqual({});
    expect(overtimeRequestOf({ ...OK, place: 'ignored' })).toEqual({
      workDate: '2026-12-05',
      startTime: '20:00:00',
      endTime: '23:30:00',
      category: 'Emergency',
      location: 'OnPremises',
      place: null,
      reason: 'Two emergency admissions at night.',
    });
  });

  it('asks for the place when away from the hospital', () => {
    const away = { ...OK, location: 'OffPremises' as const };
    expect(validateOvertime(away, TODAY).place).toBe('Say where the overtime is.');
    expect(validateOvertime({ ...away, place: 'Village camp' }, TODAY)).toEqual({});
    expect(overtimeRequestOf({ ...away, place: ' Village camp ' }).place).toBe('Village camp');
  });

  it('refuses a short reason, no category, the same start and end, under 30 minutes, more than 16 hours and days out of range', () => {
    expect(validateOvertime({ ...OK, reason: 'too short' }, TODAY).reason).toMatch(/at least 10/);
    expect(validateOvertime({ ...OK, category: '' }, TODAY).category).toMatch(/Choose/);
    expect(validateOvertime({ ...OK, endTime: '20:00' }, TODAY).endTime).toMatch(/different time/);
    expect(validateOvertime({ ...OK, endTime: '20:20' }, TODAY).endTime).toMatch(/at least 30 minutes/);
    expect(validateOvertime({ ...OK, endTime: '20:30' }, TODAY)).toEqual({});
    expect(validateOvertime({ ...OK, startTime: '06:00', endTime: '05:00' }, TODAY).endTime).toMatch(
      /at most 16 hours/,
    );
    expect(validateOvertime({ ...OK, workDate: '2027-02-01' }, TODAY).workDate).toMatch(/31 days ahead/);
    expect(validateOvertime({ ...OK, workDate: '2026-10-01' }, TODAY).workDate).toMatch(/within 31 days/);
    expect(validateOvertime({ ...OK, startTime: '' }, TODAY).startTime).toMatch(/Enter the time/);
  });
});

describe('the attendance flags of overtime', () => {
  it('reads the three overtime flags and labels the inferred start', () => {
    expect(parseAttendanceFlags('Overtime, OvertimeWindow, OvertimeUnclosed, OvertimeStartInferred')).toEqual([
      'Overtime',
      'OvertimeWindow',
      'OvertimeUnclosed',
      'OvertimeStartInferred',
    ]);
    expect(parseAttendanceFlags(256 + 512 + 1024)).toEqual([
      'OvertimeWindow',
      'OvertimeUnclosed',
      'OvertimeStartInferred',
    ]);
    expect(attendanceFlagLabel.OvertimeStartInferred).toBe(
      'OT start not marked (taken from the punch before the OT-Out)',
    );
    expect(overtimeExceptionLabel.Unclosed).toBe('OT-In not closed');
  });
});

describe('the reader against what was asked', () => {
  const request = (overtimeMinutes: number, computed = true) => ({
    minutes: 180,
    evidence: { computed, workedMinutes: 600, overtimeMinutes, flags: 'Overtime' },
  });

  it('says not computed, none, short or enough, and what would be paid', () => {
    expect(evidenceVerdict(request(0, false))).toBe('not-computed');
    expect(evidenceVerdict(request(0))).toBe('none');
    expect(evidenceVerdict(request(90))).toBe('short');
    expect(evidenceVerdict(request(180))).toBe('enough');
    expect(evidenceVerdict(request(240))).toBe('enough');
    expect(payableMinutes(request(90))).toBe(90);
    expect(payableMinutes(request(240))).toBe(180);
    expect(payableMinutes(request(0, false))).toBe(0);
  });
});

describe('the overtime terms', () => {
  const VERSIONS: OvertimePolicyDto[] = [
    {
      id: 'a',
      effectiveFrom: '2026-04-01',
      standardMonthlyHours: 208,
      rateMultiplier: 2,
      blockMinutes: 30,
      applyWithinDays: 7,
      notes: null,
      createdAt: '2026-03-01T00:00:00Z',
      version: 1,
    },
  ];
  const FORM: PolicyFormValues = {
    effectiveMonth: '2027-01',
    standardMonthlyHours: '208',
    rateMultiplier: '2',
    blockMinutes: '30',
    applyWithinDays: '7',
    notes: '',
  };

  it('picks the version in force for a date', () => {
    expect(policyInForce(VERSIONS, '2026-03-31')).toBeNull();
    expect(policyInForce(VERSIONS, '2026-12-06')?.id).toBe('a');
  });

  it('refuses a month already used, hours, rate, block and days out of range', () => {
    expect(validatePolicyForm(FORM, VERSIONS)).toEqual([]);
    expect(validatePolicyForm({ ...FORM, effectiveMonth: '2026-04' }, VERSIONS)[0]).toMatch(/already overtime terms/);
    expect(validatePolicyForm({ ...FORM, effectiveMonth: '' }, VERSIONS)[0]).toMatch(/Choose the month/);
    expect(validatePolicyForm({ ...FORM, standardMonthlyHours: '90' }, VERSIONS)[0]).toMatch(/100 and 300/);
    expect(validatePolicyForm({ ...FORM, rateMultiplier: '5' }, VERSIONS)[0]).toMatch(/between 1 and 4/);
    expect(validatePolicyForm({ ...FORM, blockMinutes: '20' }, VERSIONS)[0]).toMatch(/blocks of/);
    expect(validatePolicyForm({ ...FORM, applyWithinDays: '40' }, VERSIONS)[0]).toMatch(/0 to 31/);
  });

  it('warns below twice the hourly wage', () => {
    expect(belowStatutoryRate('1.5')).toBe(true);
    expect(belowStatutoryRate('2')).toBe(false);
    expect(belowStatutoryRate('')).toBe(false);
  });
});

describe('the reconciliation file', () => {
  it('has a row for each employee-day, with the exceptions named', () => {
    const totals = {
      days: 1,
      evidencedMinutes: 180,
      approvedMinutes: 300,
      pendingMinutes: 0,
      payableMinutes: 180,
      exceptionDays: 1,
    };
    const data: OvertimeReconciliationDto = {
      year: 2026,
      month: 12,
      totals,
      employees: [
        {
          employeeId: 'e',
          employeeCode: 'NH-1',
          employeeName: 'Lalitha Menon',
          totals,
          days: [
            {
              date: '2026-12-05',
              computed: true,
              evidencedMinutes: 180,
              approvedMinutes: 300,
              pendingMinutes: 0,
              payableMinutes: 180,
              exceptions: ['ShortOfApproved', 'Pending'],
              flags: 'Overtime',
            },
          ],
        },
      ],
    };
    expect(reconciliationRows(data, (k) => k.toUpperCase())).toEqual([
      ['Code', 'Employee', 'Date', 'Evidenced (min)', 'Approved (min)', 'Pending (min)', 'Payable (min)', 'Exceptions'],
      ['NH-1', 'Lalitha Menon', '2026-12-05', 180, 300, 0, 180, 'SHORTOFAPPROVED; PENDING'],
    ]);
  });
});
