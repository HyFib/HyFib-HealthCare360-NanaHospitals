import { formatKpiFull, type KpiPoint, type KpiUnit, type KpiValue } from '@hc360/core';

// Calendar dates carry no time zone: shown in UTC so the day never moves.
const dayFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });

export function formatDay(iso: string): string {
  const time = Date.parse(`${iso.slice(0, 10)}T00:00:00Z`);
  return Number.isNaN(time) ? iso : dayFmt.format(time);
}

/**
 * The figures of the chart's lines across: round ones the same step apart, from zero, or one at or below the lowest
 * figure, to one at or above the highest. The step is none finer than the labels show (formatKpi): there is no half visit,
 * and a line half way to 5 is not "3".
 */
export function axisTicks(lowest: number, highest: number, unit: KpiUnit): number[] {
  const from = Math.min(0, lowest);
  const to = Math.max(0, highest);
  const finest = unit === 'count' || unit === 'inr' ? 1 : 0.1;
  const third = Math.max(finest, (to - from) / 3);
  const power = 10 ** Math.floor(Math.log10(third));
  const step = [1, 2, 5].map((n) => n * power).find((s) => s >= third) ?? 10 * power;
  const first = Math.floor(from / step);
  const last = Math.max(first + 1, Math.ceil(to / step));
  return Array.from({ length: last - first + 1 }, (_, i) => (first + i) * step);
}

/** What the chart shows, in words, for a screen reader (the table under it has every day). */
export function describeTrend(
  kpi: Pick<KpiValue, 'label' | 'unit'>,
  points: readonly KpiPoint[],
  dailyTarget: number | null = null,
): string {
  const first = points[0];
  const last = points.at(-1);
  if (!first || !last) {
    return `${kpi.label}: no daily figures`;
  }
  const highest = points.reduce((a, b) => (b.value > a.value ? b : a));
  const lowest = points.reduce((a, b) => (b.value < a.value ? b : a));
  return (
    `${kpi.label} by day, ${formatDay(first.date)} to ${formatDay(last.date)}: ` +
    `${formatKpiFull(first.value, kpi.unit)} on the first day and ${formatKpiFull(last.value, kpi.unit)} on the last, ` +
    `highest ${formatKpiFull(highest.value, kpi.unit)} on ${formatDay(highest.date)}, ` +
    `lowest ${formatKpiFull(lowest.value, kpi.unit)} on ${formatDay(lowest.date)}` +
    `${dailyTarget === null ? '' : `, against a daily target of ${formatKpiFull(dailyTarget, kpi.unit)}`}.`
  );
}
