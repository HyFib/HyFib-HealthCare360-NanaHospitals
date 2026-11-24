import { describe, expect, it } from 'vitest';
import type { MinimumWageDto, StatutoryRateSetDto } from './api';
import {
  firstOfMonth,
  fractionToPercent,
  minimumWageWaitsNote,
  monthOf,
  percentToFraction,
  rateFormOf,
  rateRequestOf,
  rateSetInForce,
  savedMinimumWage,
  validateMinimumWageForm,
  validateRateForm,
  withEffectiveMonth,
} from './statutoryRates';

const DEFAULTS: StatutoryRateSetDto = {
  effectiveFrom: '2019-07-01',
  pfWageCeiling: 15000,
  pfEmployeeRate: 0.12,
  pfEmployerRate: 0.12,
  esiWageCeiling: 21000,
  esiDisabilityWageCeiling: 25000,
  esiEmployeeRate: 0.0075,
  esiEmployerRate: 0.0325,
  epsWageCeiling: 15000,
  edliWageCeiling: 15000,
  epsRate: 0.0833,
  notes: null,
  version: null,
};

const WAGE = (stateCode: string, effectiveFrom: string, monthlyWage: number): MinimumWageDto => ({
  stateCode,
  category: 'Support',
  effectiveFrom,
  monthlyWage,
  notes: null,
  version: 1,
});

describe('rate sets', () => {
  it('turns months into the first-of-month date and back', () => {
    expect(firstOfMonth('2027-04')).toBe('2027-04-01');
    expect(monthOf('2027-04-01')).toBe('2027-04');
  });

  it('shows rates as percentages and keeps them as fractions without floating-point noise', () => {
    expect(fractionToPercent(0.0075)).toBe('0.75');
    expect(fractionToPercent(0.12)).toBe('12');
    expect(fractionToPercent(0.0833)).toBe('8.33');
    expect(percentToFraction('0.75')).toBe(0.0075);
    expect(percentToFraction(' 12 ')).toBe(0.12);
    expect(percentToFraction('')).toBeNull();
    expect(percentToFraction('120')).toBeNull();
    expect(percentToFraction('abc')).toBeNull();
  });

  it('starts a new change from the defaults and accepts them with a month', () => {
    const blank = rateFormOf(null, DEFAULTS);
    expect(blank).toMatchObject({
      effectiveMonth: '',
      pfEmployeePercent: '12',
      esiEmployerPercent: '3.25',
      epsPercent: '8.33',
    });
    expect(validateRateForm(blank)).toEqual([
      'Choose the month the change takes effect from: it applies from the first of that month.',
    ]);
    const filled = { ...blank, effectiveMonth: '2027-04' };
    expect(validateRateForm(filled)).toEqual([]);
    expect(rateRequestOf(filled, null)).toEqual({
      pfWageCeiling: 15000,
      pfEmployeeRate: 0.12,
      pfEmployerRate: 0.12,
      esiWageCeiling: 21000,
      esiDisabilityWageCeiling: 25000,
      esiEmployeeRate: 0.0075,
      esiEmployerRate: 0.0325,
      epsWageCeiling: 15000,
      edliWageCeiling: 15000,
      epsRate: 0.0833,
      notes: null,
      version: null,
    });
  });

  it('refuses a ceiling of zero, a rate over 100 and a disability ceiling below the ordinary one', () => {
    const form = { ...rateFormOf(null, DEFAULTS), effectiveMonth: '2027-04' };
    expect(validateRateForm({ ...form, pfWageCeiling: '0' })).toEqual([
      'Enter the PF wage ceiling in rupees, above zero.',
    ]);
    expect(validateRateForm({ ...form, esiEmployeePercent: '101' })).toEqual([
      'Enter the ESI rate (employee) as a percentage between 0 and 100.',
    ]);
    expect(validateRateForm({ ...form, esiDisabilityWageCeiling: '20000' })).toEqual([
      'The ESI ceiling for a person with a disability cannot be below the ordinary ceiling.',
    ]);
  });

  it('edits a saved change with its version', () => {
    const saved = { ...DEFAULTS, effectiveFrom: '2027-04-01', pfWageCeiling: 25000, notes: 'Notified', version: 3 };
    const form = rateFormOf(saved, DEFAULTS);
    expect(form).toMatchObject({ effectiveMonth: '2027-04', pfWageCeiling: '25000', notes: 'Notified' });
    expect(rateRequestOf(form, saved.version)).toMatchObject({ pfWageCeiling: 25000, notes: 'Notified', version: 3 });
  });
});

describe('a new change starts from the set in force', () => {
  const CHANGES: StatutoryRateSetDto[] = [
    { ...DEFAULTS, effectiveFrom: '2027-04-01', esiWageCeiling: 25000, esiDisabilityWageCeiling: 30000, version: 2 },
    { ...DEFAULTS, effectiveFrom: '2026-10-01', pfWageCeiling: 21000, epsWageCeiling: 21000, version: 1 },
  ];

  it('takes the latest saved change before a month is chosen, then the one in force for the month', () => {
    expect(rateSetInForce(CHANGES, DEFAULTS, '').effectiveFrom).toBe('2027-04-01');
    expect(rateSetInForce(CHANGES, DEFAULTS, '2027-01').effectiveFrom).toBe('2026-10-01');
    expect(rateSetInForce(CHANGES, DEFAULTS, '2027-04').effectiveFrom).toBe('2027-04-01');
    expect(rateSetInForce(CHANGES, DEFAULTS, '2026-09')).toBe(DEFAULTS);
    expect(rateSetInForce([], DEFAULTS, '')).toBe(DEFAULTS);
  });

  it('keeps the rates not being changed, not the 2019 defaults', () => {
    // A change from January 2027 to the ESI rate only: the PF ceiling of October 2026 is kept in what is saved.
    const opened = rateFormOf(null, rateSetInForce(CHANGES, DEFAULTS, ''));
    const january = { ...withEffectiveMonth(opened, '2027-01', CHANGES, DEFAULTS), esiEmployeePercent: '0.8' };
    expect(rateRequestOf(january, null)).toMatchObject({
      pfWageCeiling: 21000,
      epsWageCeiling: 21000,
      esiWageCeiling: 21000,
      esiEmployeeRate: 0.008,
    });
  });

  it('follows the month while the rates are untouched, and keeps rates already typed', () => {
    const opened = rateFormOf(null, rateSetInForce(CHANGES, DEFAULTS, ''));
    expect(opened.esiWageCeiling).toBe('25000');
    const typed = { ...opened, pfEmployeePercent: '10' };
    const moved = withEffectiveMonth(typed, '2027-01', CHANGES, DEFAULTS);
    expect(moved).toMatchObject({ effectiveMonth: '2027-01', pfEmployeePercent: '10', esiWageCeiling: '25000' });
    const followed = withEffectiveMonth(
      withEffectiveMonth(opened, '2027-01', CHANGES, DEFAULTS),
      '2027-05',
      CHANGES,
      DEFAULTS,
    );
    expect(followed).toMatchObject({ effectiveMonth: '2027-05', esiWageCeiling: '25000', pfWageCeiling: '15000' });
  });
});

describe('minimum wages', () => {
  const form = { stateCode: 'TN', category: 'Support', effectiveMonth: '2027-04', monthlyWage: '12000', notes: '' };

  it('needs a state, a category, a month and an amount (0 allowed)', () => {
    expect(validateMinimumWageForm(form)).toEqual([]);
    expect(validateMinimumWageForm({ ...form, monthlyWage: '0' })).toEqual([]);
    expect(
      validateMinimumWageForm({ ...form, stateCode: '', category: '', effectiveMonth: '', monthlyWage: '-1' }),
    ).toHaveLength(4);
  });

  it('finds the saved row of a state, category and month, so the save carries its version', () => {
    const rows = [WAGE('TN', '2027-04-01', 11000), WAGE('KA', '2027-04-01', 15000)];
    expect(savedMinimumWage(rows, 'KA', 'Support', '2027-04')?.monthlyWage).toBe(15000);
    expect(savedMinimumWage(rows, 'KL', 'Support', '2027-04')).toBeUndefined();
  });

  it('says a lowered minimum, or one for a month under way, waits for a second approver; a raise for the future does not', () => {
    const rows = [WAGE('TN', '2026-04-01', 11000), WAGE('KA', '2026-04-01', 15000)];
    expect(minimumWageWaitsNote(rows, form, '2026-11')).toBeNull();
    expect(minimumWageWaitsNote(rows, { ...form, monthlyWage: '10000' }, '2026-11')).toMatch(/lowers the minimum wage/);
    expect(minimumWageWaitsNote(rows, { ...form, effectiveMonth: '2026-11' }, '2026-11')).toMatch(
      /payroll may not be approved/,
    );
    // Another state's minimum is not the one in force here.
    expect(minimumWageWaitsNote(rows, { ...form, stateCode: 'KL', monthlyWage: '9000' }, '2026-11')).toBeNull();
  });
});
