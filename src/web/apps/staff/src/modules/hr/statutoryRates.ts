/** Pure rules of the payroll set-up screens for PF/ESI rate sets and minimum wages (the server re-checks every one). */
import type { MinimumWageDto, SaveStatutoryRatesRequest, StatutoryRateSetDto } from './api';

/** "2026-04" (a month input) as the first day of that month, the date a change takes effect from. */
export function firstOfMonth(month: string): string {
  return `${month}-01`;
}

/** "2026-04-01" as "2026-04", for a month input. */
export function monthOf(date: string): string {
  return date.slice(0, 7);
}

/** A fraction (0.0075) as the percentage typed on screen ("0.75"), without floating-point noise. */
export function fractionToPercent(fraction: number): string {
  return String(Number((fraction * 100).toFixed(4)));
}

/** A percentage typed on screen ("0.75") as the fraction the server keeps (0.0075); null when it is not a percentage. */
export function percentToFraction(text: string): number | null {
  const value = Number(text.trim());
  if (text.trim() === '' || !Number.isFinite(value) || value < 0 || value > 100) {
    return null;
  }
  return Number((value / 100).toFixed(6));
}

/** The values of the rate-set form, as typed: rates as percentages. */
export interface RateFormValues {
  effectiveMonth: string;
  pfWageCeiling: string;
  pfEmployeePercent: string;
  pfEmployerPercent: string;
  esiWageCeiling: string;
  esiDisabilityWageCeiling: string;
  esiEmployeePercent: string;
  esiEmployerPercent: string;
  epsWageCeiling: string;
  edliWageCeiling: string;
  epsPercent: string;
  notes: string;
}

export function rateFormOf(set: StatutoryRateSetDto | null, fallback: StatutoryRateSetDto): RateFormValues {
  const s = set ?? fallback;
  return {
    effectiveMonth: set ? monthOf(set.effectiveFrom) : '',
    pfWageCeiling: String(s.pfWageCeiling),
    pfEmployeePercent: fractionToPercent(s.pfEmployeeRate),
    pfEmployerPercent: fractionToPercent(s.pfEmployerRate),
    esiWageCeiling: String(s.esiWageCeiling),
    esiDisabilityWageCeiling: String(s.esiDisabilityWageCeiling),
    esiEmployeePercent: fractionToPercent(s.esiEmployeeRate),
    esiEmployerPercent: fractionToPercent(s.esiEmployerRate),
    epsWageCeiling: String(s.epsWageCeiling),
    edliWageCeiling: String(s.edliWageCeiling),
    epsPercent: fractionToPercent(s.epsRate),
    notes: set?.notes ?? '',
  };
}

/**
 * The set a new change starts from: the saved change in force for the month it is to apply from (the latest from on or
 * before its first day), or, before a month is chosen, the latest saved change; the defaults when no saved change applies.
 * Saving writes the whole set, so starting from the set then in force keeps every rate and ceiling not being changed.
 */
export function rateSetInForce(
  changes: readonly StatutoryRateSetDto[],
  defaults: StatutoryRateSetDto,
  month: string,
): StatutoryRateSetDto {
  const until = month === '' ? null : firstOfMonth(month);
  return (
    [...changes]
      .filter((c) => until === null || c.effectiveFrom <= until)
      .sort((a, b) => a.effectiveFrom.localeCompare(b.effectiveFrom))
      .at(-1) ?? defaults
  );
}

const RATE_FIELDS = [
  'pfWageCeiling',
  'pfEmployeePercent',
  'pfEmployerPercent',
  'esiWageCeiling',
  'esiDisabilityWageCeiling',
  'esiEmployeePercent',
  'esiEmployerPercent',
  'epsWageCeiling',
  'edliWageCeiling',
  'epsPercent',
] as const satisfies readonly (keyof RateFormValues)[];

/**
 * A new change's form after its month is chosen: the rates follow the set in force for that month while they are still the
 * ones the form started from; rates already typed are kept.
 */
export function withEffectiveMonth(
  values: RateFormValues,
  month: string,
  changes: readonly StatutoryRateSetDto[],
  defaults: StatutoryRateSetDto,
): RateFormValues {
  const started = rateFormOf(null, rateSetInForce(changes, defaults, values.effectiveMonth));
  const untouched = RATE_FIELDS.every((f) => values[f] === started[f]);
  if (!untouched) {
    return { ...values, effectiveMonth: month };
  }
  const next = rateFormOf(null, rateSetInForce(changes, defaults, month));
  return { ...values, ...Object.fromEntries(RATE_FIELDS.map((f) => [f, next[f]])), effectiveMonth: month };
}

/** Why the form cannot be saved, in words (empty when it can). */
export function validateRateForm(v: RateFormValues): string[] {
  const problems: string[] = [];
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(v.effectiveMonth)) {
    problems.push('Choose the month the change takes effect from: it applies from the first of that month.');
  }
  const ceilings: [string, string][] = [
    ['PF wage ceiling', v.pfWageCeiling],
    ['ESI wage ceiling', v.esiWageCeiling],
    ['ESI wage ceiling for a person with a disability', v.esiDisabilityWageCeiling],
    ['EPS wage ceiling', v.epsWageCeiling],
    ['EDLI wage ceiling', v.edliWageCeiling],
  ];
  for (const [name, text] of ceilings) {
    const amount = Number(text);
    if (text.trim() === '' || !Number.isFinite(amount) || amount <= 0 || amount > 1_000_000) {
      problems.push(`Enter the ${name} in rupees, above zero.`);
    }
  }
  const rates: [string, string][] = [
    ['PF rate (employee)', v.pfEmployeePercent],
    ['PF rate (employer)', v.pfEmployerPercent],
    ['ESI rate (employee)', v.esiEmployeePercent],
    ['ESI rate (employer)', v.esiEmployerPercent],
    ['EPS rate', v.epsPercent],
  ];
  for (const [name, text] of rates) {
    if (percentToFraction(text) === null) {
      problems.push(`Enter the ${name} as a percentage between 0 and 100.`);
    }
  }
  if (Number(v.esiDisabilityWageCeiling) < Number(v.esiWageCeiling)) {
    problems.push('The ESI ceiling for a person with a disability cannot be below the ordinary ceiling.');
  }
  return problems;
}

export function rateRequestOf(v: RateFormValues, version: number | null): SaveStatutoryRatesRequest {
  return {
    pfWageCeiling: Number(v.pfWageCeiling),
    pfEmployeeRate: percentToFraction(v.pfEmployeePercent) ?? 0,
    pfEmployerRate: percentToFraction(v.pfEmployerPercent) ?? 0,
    esiWageCeiling: Number(v.esiWageCeiling),
    esiDisabilityWageCeiling: Number(v.esiDisabilityWageCeiling),
    esiEmployeeRate: percentToFraction(v.esiEmployeePercent) ?? 0,
    esiEmployerRate: percentToFraction(v.esiEmployerPercent) ?? 0,
    epsWageCeiling: Number(v.epsWageCeiling),
    edliWageCeiling: Number(v.edliWageCeiling),
    epsRate: percentToFraction(v.epsPercent) ?? 0,
    notes: v.notes.trim() || null,
    version,
  };
}

/** The values of the minimum-wage form, as typed. */
export interface MinimumWageFormValues {
  stateCode: string;
  category: string;
  effectiveMonth: string;
  monthlyWage: string;
  notes: string;
}

export function validateMinimumWageForm(v: MinimumWageFormValues): string[] {
  const problems: string[] = [];
  if (!/^[A-Z]{2,4}$/.test(v.stateCode)) {
    problems.push('Choose the state, by its code (TN, KA).');
  }
  if (!v.category) {
    problems.push('Choose the staff category.');
  }
  if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(v.effectiveMonth)) {
    problems.push('Choose the month the minimum wage applies from: it applies from the first of that month.');
  }
  const wage = Number(v.monthlyWage);
  if (v.monthlyWage.trim() === '' || !Number.isFinite(wage) || wage < 0 || wage > 1_000_000) {
    problems.push('Enter the minimum monthly wage in rupees (0 for none from then on).');
  }
  return problems;
}

/** The saved row for a state, category and month, so a second save carries its version. */
export function savedMinimumWage(
  rows: readonly MinimumWageDto[],
  stateCode: string,
  category: string,
  effectiveMonth: string,
): MinimumWageDto | undefined {
  return rows.find(
    (r) => r.stateCode === stateCode && r.category === category && monthOf(r.effectiveFrom) === effectiveMonth,
  );
}

/** What a lowered or cleared minimum, or one for a month already under way, will do: it waits for a second approver. */
export function minimumWageWaitsNote(
  rows: readonly MinimumWageDto[],
  v: MinimumWageFormValues,
  currentMonth: string,
): string | null {
  const before = rows
    .filter(
      (r) => r.stateCode === v.stateCode && r.category === v.category && monthOf(r.effectiveFrom) <= v.effectiveMonth,
    )
    .sort((a, b) => b.effectiveFrom.localeCompare(a.effectiveFrom))[0];
  const inForce = before?.monthlyWage ?? 0;
  if (Number(v.monthlyWage) < inForce) {
    return 'This lowers the minimum wage: it is asked for, and someone else who approves payroll decides it.';
  }
  if (v.effectiveMonth <= currentMonth) {
    return 'This reaches a month whose payroll may not be approved yet: it is asked for, and someone else who approves payroll decides it.';
  }
  return null;
}
