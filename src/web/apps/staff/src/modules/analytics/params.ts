import { addDays, daysInRange } from '@hc360/core';
import type { ExportFormat, ReportChartType, ReportInputs, ReportParameter, ScheduleFrequency, Weekday } from './api';
import { CHART_TYPES, CUSTOM_PERIOD, FORMAT_EXTENSIONS, LAST_DAY_OF_MONTH, PAGE_SIZES, PERIOD_PRESETS } from './labels';

// Shared with the executive dashboard reached from outside the hospital (apps/executive).
export {
  addDays,
  daysInRange,
  drillInputs,
  isIsoDate,
  resolvePeriod,
  setInput,
  startOfWeek,
  withDefaults,
} from '@hc360/core';

/**
 * Report inputs in the URL, their defaults, drill-down targets, period arithmetic (IST calendar, mirroring the server's
 * ReportPeriods) and schedule wording. Pure and unit-tested.
 */

/** Parameter keys are camelCase words ("departmentId"); anything else in the URL is ignored. */
const INPUT_KEY = /^[a-z][A-Za-z0-9]{0,39}$/;
export const MAX_INPUT_LENGTH = 64;
export const MAX_INPUTS = 30;

/** URL keys of the report screen that are not report inputs. */
export const REPORT_CONTROL_KEYS: ReadonlySet<string> = new Set(['page', 'size', 'sort', 'desc', 'view']);

/** The report screen's search params: the report inputs (flat) plus paging, sorting and the chart view. */
export interface ReportSearch {
  [key: string]: string | number | boolean | undefined;
  page?: number;
  size?: number;
  sort?: string;
  desc?: boolean;
  view?: ReportChartType;
}

/** Report inputs from untrusted search params: camelCase keys, short scalar values, at most 30. */
export function sanitizeInputs(
  raw: Record<string, unknown> | null | undefined,
  exclude: ReadonlySet<string> = REPORT_CONTROL_KEYS,
): ReportInputs {
  const inputs: ReportInputs = {};
  let count = 0;
  for (const [key, value] of Object.entries(raw ?? {})) {
    if (count >= MAX_INPUTS || exclude.has(key) || !INPUT_KEY.test(key)) {
      continue;
    }
    const text =
      typeof value === 'string'
        ? value.trim()
        : typeof value === 'number' && Number.isFinite(value)
          ? String(value)
          : typeof value === 'boolean'
            ? String(value)
            : '';
    if (text === '' || text.length > MAX_INPUT_LENGTH) {
      continue;
    }
    inputs[key] = text;
    count++;
  }
  return inputs;
}

/** Whole numbers go into the URL as numbers so they read `?days=90`, not `?days="90"`. */
export function toSearchInputs(inputs: ReportInputs): Record<string, string | number> {
  const search: Record<string, string | number> = {};
  for (const [key, value] of Object.entries(inputs)) {
    search[key] = /^-?\d{1,9}$/.test(value) ? Number(value) : value;
  }
  return search;
}

export function parseReportSearch(raw: Record<string, unknown>): ReportSearch {
  const search: ReportSearch = { ...toSearchInputs(sanitizeInputs(raw)) };
  if (typeof raw.page === 'number' && Number.isInteger(raw.page) && raw.page > 1 && raw.page <= 10_000) {
    search.page = raw.page;
  }
  if (typeof raw.size === 'number' && PAGE_SIZES.includes(raw.size)) {
    search.size = raw.size;
  }
  if (typeof raw.sort === 'string' && INPUT_KEY.test(raw.sort)) {
    search.sort = raw.sort;
  }
  if (typeof raw.desc === 'boolean') {
    search.desc = raw.desc;
  }
  if (typeof raw.view === 'string' && CHART_TYPES.includes(raw.view as ReportChartType)) {
    search.view = raw.view as ReportChartType;
  }
  return search;
}

/** The inputs part of the report screen's search params. */
export function inputsOf(search: ReportSearch): ReportInputs {
  return sanitizeInputs(search);
}

/** Inputs a scheduled e-mail may keep: never a facility (schedules run for their own) or fixed dates. */
export function scheduleInputs(inputs: ReportInputs): ReportInputs {
  const next: ReportInputs = { ...inputs };
  delete next.facilityId;
  if (next.period === CUSTOM_PERIOD) {
    delete next.period;
  }
  delete next.from;
  delete next.to;
  return next;
}

/** A dashboard-wide period ("show every widget for last month") applied to a widget's saved inputs. */
export function applyPeriodOverride(
  parameters: readonly ReportParameter[] | undefined,
  inputs: ReportInputs,
  override: string | undefined,
): ReportInputs {
  if (!override || !parameters?.some((p) => p.kind === 'Period')) {
    return inputs;
  }
  const next: ReportInputs = { ...inputs, period: override };
  delete next.from;
  delete next.to;
  return next;
}

// ------------------------------------------------------------------------------------------------ periods (IST calendar dates)

/** The period of the same length that ends the day before `from` (the KPI comparison period). */
export function previousRange(from: string, to: string): { from: string; to: string } {
  const length = Math.max(1, daysInRange(from, to));
  const previousTo = addDays(from, -1);
  return { from: addDays(previousTo, -(length - 1)), to: previousTo };
}

export function periodLabel(
  value: string | null | undefined,
  presets: readonly { value: string; label: string }[] = PERIOD_PRESETS,
): string {
  return presets.find((p) => p.value === value)?.label ?? 'Custom dates';
}

export function isRelativePeriod(value: string | null | undefined): boolean {
  return Boolean(value) && value !== CUSTOM_PERIOD && PERIOD_PRESETS.some((p) => p.value === value);
}

/** The complete period that just ended: what a daily, weekly or monthly e-mail covers by default. */
export function defaultPeriodFor(frequency: ScheduleFrequency): string {
  return frequency === 'Hourly'
    ? 'today'
    : frequency === 'Daily'
      ? 'yesterday'
      : frequency === 'Weekly'
        ? 'lastWeek'
        : 'lastMonth';
}

// ------------------------------------------------------------------------------------------------ schedules

export function ordinal(n: number): string {
  const tens = n % 100;
  if (tens >= 11 && tens <= 13) {
    return `${n}th`;
  }
  switch (n % 10) {
    case 1:
      return `${n}st`;
    case 2:
      return `${n}nd`;
    case 3:
      return `${n}rd`;
    default:
      return `${n}th`;
  }
}

/** "Every Monday at 07:00 IST" — the same wording as the server's schedule summary. */
export function describeSchedule(
  frequency: ScheduleFrequency,
  time: string,
  dayOfWeek: Weekday | null,
  dayOfMonth: number | null,
): string {
  if (frequency === 'Hourly') {
    const minute = Number(time.slice(3, 5));
    return Number.isNaN(minute) || minute === 0 ? 'Every hour on the hour' : `Every hour at ${minute} minutes past`;
  }
  const at = `at ${time} IST`;
  if (frequency === 'Daily') {
    return `Every day ${at}`;
  }
  if (frequency === 'Weekly') {
    return `Every ${dayOfWeek ?? 'Monday'} ${at}`;
  }
  const day = dayOfMonth ?? 1;
  return day >= LAST_DAY_OF_MONTH
    ? `On the last day of every month ${at}`
    : `On the ${ordinal(day)} of every month ${at}`;
}

const EMAIL = /^[^\s@,;<>"']+@[^\s@,;<>"']+\.[^\s@,;<>"']+$/;

export function isEmail(value: string): boolean {
  return value.length <= 254 && EMAIL.test(value);
}

/** Splits pasted text ("a@x.in, b@x.in; c@x.in") into lower-case addresses, keeping the invalid ones for feedback. */
export function parseEmails(text: string): { valid: string[]; invalid: string[] } {
  const valid: string[] = [];
  const invalid: string[] = [];
  for (const piece of text.split(/[\s,;]+/)) {
    const email = piece.trim().replace(/^<|>$/g, '').toLowerCase();
    if (!email) {
      continue;
    }
    if (!isEmail(email)) {
      invalid.push(piece.trim());
    } else if (!valid.includes(email)) {
      valid.push(email);
    }
  }
  return { valid, invalid };
}

// ------------------------------------------------------------------------------------------------ dashboards

/** Moves an item one place earlier or later (dashboard widget order). */
export function moveItem<T>(items: readonly T[], index: number, delta: -1 | 1): T[] {
  const target = index + delta;
  if (index < 0 || index >= items.length || target < 0 || target >= items.length) {
    return [...items];
  }
  const next = [...items];
  const [item] = next.splice(index, 1);
  next.splice(target, 0, item as T);
  return next;
}

/** A new widget id ("w7") unique among the existing ones. */
export function nextWidgetId(existing: readonly string[]): string {
  let highest = 0;
  for (const id of existing) {
    const match = /^w(\d+)$/.exec(id);
    if (match) {
      highest = Math.max(highest, Number(match[1]));
    }
  }
  let candidate = highest + 1;
  while (existing.includes(`w${candidate}`)) {
    candidate++;
  }
  return `w${candidate}`;
}

/** "revenue-by-department_20260901-20260915.xlsx" — the same name the server gives the file. */
export function exportFileName(
  reportId: string,
  from: string | null,
  to: string | null,
  today: string,
  format: ExportFormat,
): string {
  const compact = (iso: string) => iso.replaceAll('-', '');
  const stamp = from && to ? (from === to ? compact(from) : `${compact(from)}-${compact(to)}`) : compact(today);
  return `${reportId}_${stamp}.${FORMAT_EXTENSIONS[format]}`;
}
