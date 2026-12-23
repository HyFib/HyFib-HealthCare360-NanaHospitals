import { formatDateOnly, formatDateTime, formatInr, formatInrCompact, formatMinutes } from '@hc360/core';
import type { CellValue, ReportValueType } from './api';

// The KPI formatting is shared with the executive dashboard reached from outside the hospital (apps/executive), so it
// lives in @hc360/core; the analytics screens keep importing it from here.
export { describeRange, formatKpi, formatKpiFull, kpiChange, kpiTargetSummary, type TargetTone } from '@hc360/core';

/**
 * Display formatting for report values, KPI tiles and chart axes (pure, unit-tested). Money uses Indian grouping and
 * lakh/crore abbreviations, dates are IST calendar dates ("14 Sep 2026"), months "Sep 2026".
 */

const integer = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 0 });
const upToTwo = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 2 });
const oneDecimal = new Intl.NumberFormat('en-IN', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const upToOne = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 1 });
// Calendar dates carry no time zone: format them in UTC so the day never shifts (same month names as the rest of the app).
const monthFmt = new Intl.DateTimeFormat('en-IN', { month: 'short', year: 'numeric', timeZone: 'UTC' });
const shortDateFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });
const ISO_DATE = /^(\d{4})-(\d{2})-(\d{2})/;

/** "2026-09-14" → epoch milliseconds of that calendar day (UTC), or null. */
function calendarDay(value: string | null | undefined): number | null {
  const match = value ? ISO_DATE.exec(value) : null;
  return match ? Date.UTC(Number(match[1]), Number(match[2]) - 1, Number(match[3])) : null;
}

const NUMERIC_TYPES: ReadonlySet<ReportValueType> = new Set([
  'Integer',
  'Decimal',
  'Money',
  'Percent',
  'Days',
  'Minutes',
]);

/** Numbers are right-aligned in tables and can be charted. */
export function isNumericType(type: ReportValueType): boolean {
  return NUMERIC_TYPES.has(type);
}

/** A cell as a number (numbers, numeric strings); null for blanks and text. */
export function toNumber(value: CellValue | undefined): number | null {
  if (typeof value === 'number') {
    return Number.isFinite(value) ? value : null;
  }
  if (typeof value === 'string' && value.trim() !== '' && !Number.isNaN(Number(value))) {
    return Number(value);
  }
  return null;
}

/** "2026-09-01" → "Sept 2026". */
export function formatMonth(value: string | null | undefined): string {
  const day = calendarDay(value);
  return day === null ? (value ?? '—') : monthFmt.format(day);
}

/** "2026-09-14" → "14 Sept" (chart axes, where the year is in the heading). */
export function formatShortDate(value: string | null | undefined): string {
  const day = calendarDay(value);
  return day === null ? (value ?? '—') : shortDateFmt.format(day);
}

// A totals row has its label ("Total", "Total for the period") in its first column, whatever that column's type: text
// that is not a date is shown as written, as formatMonth and formatShortDate show it.

/** A calendar date ("2026-09-14", or the day of "2026-09-14T00:00:00") as "14 Sept 2026". */
function formatCalendarDate(value: string): string {
  return ISO_DATE.test(value) ? formatDateOnly(value.slice(0, 10)) : value;
}

/** An instant as "09 Dec 2026, 11:10 am" in IST. */
function formatInstant(value: string): string {
  return Number.isNaN(Date.parse(value)) ? value : formatDateTime(value);
}

/**
 * A report value as shown in a table cell. Day columns already say "days" in their heading, so cells show the number;
 * headline figures (`figure`) carry the unit.
 */
export function formatValue(
  value: CellValue | undefined,
  type: ReportValueType,
  context: 'cell' | 'figure' = 'cell',
): string {
  if (value === null || value === undefined || value === '') {
    return '—';
  }
  if (typeof value === 'boolean') {
    return value ? 'Yes' : 'No';
  }
  switch (type) {
    case 'Date':
      return typeof value === 'string' ? formatCalendarDate(value) : String(value);
    case 'DateTime':
      return typeof value === 'string' ? formatInstant(value) : String(value);
    case 'Month':
      return typeof value === 'string' ? formatMonth(value) : String(value);
    case 'Text':
      return String(value);
    default:
      break;
  }

  const number = toNumber(value);
  if (number === null) {
    return String(value);
  }
  switch (type) {
    case 'Integer':
      return integer.format(number);
    case 'Decimal':
      return upToTwo.format(number);
    case 'Money':
      return formatInr(number);
    case 'Percent':
      return `${oneDecimal.format(number)}%`;
    case 'Days':
      return context === 'figure'
        ? `${oneDecimal.format(number)} ${Math.abs(number) === 1 ? 'day' : 'days'}`
        : oneDecimal.format(number);
    case 'Minutes':
      return formatMinutes(number);
    default:
      return String(value);
  }
}

/** Short axis/label text for a numeric value of a type (₹12 L, 45%, 30 min). */
export function formatAxisValue(value: number, type: ReportValueType): string {
  switch (type) {
    case 'Money':
      return formatInrCompact(value, 1);
    case 'Percent':
      return `${upToOne.format(value)}%`;
    case 'Minutes':
      return `${upToOne.format(value)} min`;
    case 'Days':
      return `${upToOne.format(value)} d`;
    default:
      return Math.abs(value) >= 1e5 ? formatInrCompact(value, 1).replace('₹', '') : upToTwo.format(value);
  }
}

/** A chart category as people read it: dates "14 Sep", months "Sep 2026", text as is. */
export function formatCategory(value: string, type: ReportValueType): string {
  switch (type) {
    case 'Date':
      return formatShortDate(value);
    case 'Month':
      return formatMonth(value);
    case 'DateTime':
      return formatInstant(value);
    default:
      return value;
  }
}

/** "1.2 MB" for delivery files. */
export function formatBytes(bytes: number | null | undefined): string {
  if (bytes === null || bytes === undefined || bytes < 0) {
    return '—';
  }
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  if (bytes < 1024 * 1024) {
    return `${upToOne.format(bytes / 1024)} KB`;
  }
  return `${upToOne.format(bytes / (1024 * 1024))} MB`;
}

/** "1,234 rows" / "1 row". */
export function formatCount(count: number, singular: string, plural = `${singular}s`): string {
  return `${integer.format(count)} ${count === 1 ? singular : plural}`;
}
