/**
 * The periods the dashboard offers, as dates of the hospital's calendar (IST, "yyyy-MM-dd"). They resolve as the staff
 * app's Executive dashboard resolves the same names (its analytics params), so a period shows the same figures in both;
 * the financial year runs from April. The server compares each period with the one of the same length before it.
 */

export type PeriodKey =
  'today' | 'yesterday' | 'last7Days' | 'thisMonth' | 'lastMonth' | 'thisQuarter' | 'thisFinancialYear';

export const PERIODS: readonly { value: PeriodKey; label: string }[] = [
  { value: 'today', label: 'Today' },
  { value: 'yesterday', label: 'Yesterday' },
  { value: 'last7Days', label: 'Last 7 days' },
  { value: 'thisMonth', label: 'This month' },
  { value: 'lastMonth', label: 'Last month' },
  { value: 'thisQuarter', label: 'This quarter' },
  { value: 'thisFinancialYear', label: 'This financial year' },
];

export const DEFAULT_PERIOD: PeriodKey = 'thisMonth';

export function isPeriodKey(value: unknown): value is PeriodKey {
  return PERIODS.some((p) => p.value === value);
}

export function periodLabel(period: PeriodKey): string {
  return PERIODS.find((p) => p.value === period)?.label ?? period;
}

/** The first and last day of `period` as of `today` ("yyyy-MM-dd"); the period to date for this month, quarter and year. */
export function periodRange(period: PeriodKey, today: string): { from: string; to: string } {
  const [y, m] = parts(today);
  switch (period) {
    case 'today':
      return { from: today, to: today };
    case 'yesterday':
      return { from: addDays(today, -1), to: addDays(today, -1) };
    case 'last7Days':
      return { from: addDays(today, -6), to: today };
    case 'thisMonth':
      return { from: firstOfMonth(y, m), to: today };
    case 'lastMonth':
      return { from: firstOfMonth(y, m - 1), to: addDays(firstOfMonth(y, m), -1) };
    case 'thisQuarter':
      return { from: firstOfMonth(y, Math.floor((m - 1) / 3) * 3 + 1), to: today };
    case 'thisFinancialYear':
      return { from: firstOfMonth(m >= 4 ? y : y - 1, 4), to: today };
  }
}

const monthFmt = new Intl.DateTimeFormat('en-IN', { month: 'long', year: 'numeric', timeZone: 'UTC' });

/** The months of the monthly report, the running one first: their first day and their name ("December 2026"). */
export function recentMonths(today: string, count = 24): { value: string; label: string }[] {
  const [y, m] = parts(today);
  return Array.from({ length: count }, (_, i) => {
    const value = firstOfMonth(y, m - i);
    const name = monthFmt.format(Date.parse(`${value}T00:00:00Z`));
    return { value, label: i === 0 ? `${name} (so far)` : name };
  });
}

function parts(iso: string): [number, number, number] {
  const [y = 1970, m = 1, d = 1] = iso.split('-').map(Number);
  return [y, m, d];
}

/** A calendar day as epoch milliseconds (UTC, so no time zone moves it); months outside 1..12 roll over the year. */
function utc(y: number, m: number, d: number): number {
  return Date.UTC(y, m - 1, d);
}

function toIso(epoch: number): string {
  return new Date(epoch).toISOString().slice(0, 10);
}

function addDays(iso: string, days: number): string {
  const [y, m, d] = parts(iso);
  return toIso(utc(y, m, d) + days * 86_400_000);
}

function firstOfMonth(y: number, m: number): string {
  return toIso(utc(y, m, 1));
}
