import type { ReportDrillDown, ReportInputs, ReportParameter } from '../types/reports';

/**
 * The inputs of a report: their defaults, the periods to choose from (IST calendar, mirroring the server's ReportPeriods)
 * and what a row of one report opens in another. Pure and unit-tested.
 */

/** The period keys every report shares (mirrors the server's ReportPeriods; the catalogue sends the same list). */
export const CUSTOM_PERIOD = 'custom';

export const PERIOD_PRESETS: readonly { value: string; label: string }[] = [
  { value: 'today', label: 'Today' },
  { value: 'yesterday', label: 'Yesterday' },
  { value: 'last7Days', label: 'Last 7 days' },
  { value: 'last30Days', label: 'Last 30 days' },
  { value: 'thisWeek', label: 'This week' },
  { value: 'lastWeek', label: 'Last week' },
  { value: 'thisMonth', label: 'This month' },
  { value: 'lastMonth', label: 'Last month' },
  { value: 'thisQuarter', label: 'This quarter' },
  { value: 'lastQuarter', label: 'Last quarter' },
  { value: 'thisFinancialYear', label: 'This financial year' },
  { value: 'lastFinancialYear', label: 'Last financial year' },
  { value: CUSTOM_PERIOD, label: 'Custom dates' },
];

export const DEFAULT_PERIOD = 'thisMonth';

const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;

/**
 * The inputs the report form shows: the declared parameters only, with the report's defaults filled in (the server
 * applies the same defaults, so what the form shows is what ran).
 */
export function withDefaults(parameters: readonly ReportParameter[], inputs: ReportInputs): ReportInputs {
  const result: ReportInputs = {};
  for (const parameter of parameters) {
    if (parameter.kind === 'Period') {
      const hasDates = Boolean(inputs.from || inputs.to);
      const preset = inputs.period ?? (hasDates ? CUSTOM_PERIOD : (parameter.defaultValue ?? DEFAULT_PERIOD));
      result.period = preset;
      if (preset === CUSTOM_PERIOD) {
        if (inputs.from) {
          result.from = inputs.from;
        }
        if (inputs.to) {
          result.to = inputs.to;
        }
      }
      continue;
    }
    const value =
      inputs[parameter.key] ??
      (parameter.kind === 'Choice' || parameter.kind === 'Number' ? (parameter.defaultValue ?? undefined) : undefined);
    if (value !== undefined && value !== '') {
      result[parameter.key] = value;
    }
  }
  return result;
}

/** Sets (or clears) one input. Choosing a named period drops custom dates. */
export function setInput(current: ReportInputs, key: string, value: string | null | undefined): ReportInputs {
  const next: ReportInputs = { ...current };
  if (value === null || value === undefined || value === '') {
    delete next[key];
  } else {
    next[key] = value;
  }
  if (key === 'period' && value !== CUSTOM_PERIOD) {
    delete next.from;
    delete next.to;
  }
  return next;
}

/** The report a row drills into: same period and facility, the row's key, and the drill's fixed inputs. */
export function drillInputs(current: ReportInputs, drill: ReportDrillDown, key: string): ReportInputs {
  const next: ReportInputs = {};
  for (const shared of ['period', 'from', 'to', 'facilityId']) {
    const value = current[shared];
    if (value) {
      next[shared] = value;
    }
  }
  Object.assign(next, drill.parameters ?? {});
  next[drill.parameterKey] = key;
  return next;
}

// ------------------------------------------------------------------------------------------------ periods (IST calendar dates)

function parts(iso: string): [number, number, number] {
  const [y, m, d] = iso.split('-').map(Number);
  return [y ?? 1970, m ?? 1, d ?? 1];
}

function toIso(epochMs: number): string {
  return new Date(epochMs).toISOString().slice(0, 10);
}

function utc(y: number, m: number, d: number): number {
  return Date.UTC(y, m - 1, d);
}

export function isIsoDate(value: string | null | undefined): value is string {
  return typeof value === 'string' && ISO_DATE.test(value) && !Number.isNaN(Date.parse(value));
}

export function addDays(iso: string, days: number): string {
  const [y, m, d] = parts(iso);
  return toIso(utc(y, m, d) + days * 86_400_000);
}

/** Inclusive day count of a date range ("2026-09-01".."2026-09-30" → 30). */
export function daysInRange(from: string, to: string): number {
  const [fy, fm, fd] = parts(from);
  const [ty, tm, td] = parts(to);
  return Math.round((utc(ty, tm, td) - utc(fy, fm, fd)) / 86_400_000) + 1;
}

export function startOfWeek(iso: string): string {
  const [y, m, d] = parts(iso);
  const weekday = new Date(utc(y, m, d)).getUTCDay(); // 0 = Sunday
  return addDays(iso, -((weekday + 6) % 7));
}

function firstOfMonth(y: number, m: number): string {
  return toIso(utc(y, m, 1));
}

/** Resolves a named period to dates relative to `today` (IST, "yyyy-MM-dd"); null for custom or unknown presets. */
export function resolvePeriod(preset: string, today: string): { from: string; to: string } | null {
  const [y, m] = parts(today);
  switch (preset) {
    case 'today':
      return { from: today, to: today };
    case 'yesterday':
      return { from: addDays(today, -1), to: addDays(today, -1) };
    case 'last7Days':
      return { from: addDays(today, -6), to: today };
    case 'last30Days':
      return { from: addDays(today, -29), to: today };
    case 'thisWeek':
      return { from: startOfWeek(today), to: today };
    case 'lastWeek': {
      const from = addDays(startOfWeek(today), -7);
      return { from, to: addDays(from, 6) };
    }
    case 'thisMonth':
      return { from: firstOfMonth(y, m), to: today };
    case 'lastMonth':
      return { from: firstOfMonth(y, m - 1), to: addDays(firstOfMonth(y, m), -1) };
    case 'thisQuarter':
      return { from: firstOfMonth(y, Math.floor((m - 1) / 3) * 3 + 1), to: today };
    case 'lastQuarter': {
      const quarterStart = Math.floor((m - 1) / 3) * 3 + 1;
      return { from: firstOfMonth(y, quarterStart - 3), to: addDays(firstOfMonth(y, quarterStart), -1) };
    }
    case 'thisFinancialYear':
      return { from: firstOfMonth(m >= 4 ? y : y - 1, 4), to: today };
    case 'lastFinancialYear': {
      const start = m >= 4 ? y : y - 1;
      return { from: firstOfMonth(start - 1, 4), to: addDays(firstOfMonth(start, 4), -1) };
    }
    default:
      return null;
  }
}
