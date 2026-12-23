import { formatDateOnly, formatInr } from './format';

/**
 * The executive KPIs (BI-01) as the server sends them (GET /api/v1/analytics/kpis, and /api/v1/executive/kpis on the
 * executive dashboard's own address), and how both dashboards show them: the staff app's Executive dashboard and the
 * executive dashboard reached from outside the hospital, so a figure reads the same in each. Pure and unit-tested. Money
 * uses Indian grouping and lakh/crore abbreviations; dates are IST calendar dates ("14 Sept 2026").
 */

export type KpiUnit = 'count' | 'percent' | 'days' | 'minutes' | 'inr' | 'score';

export interface KpiPoint {
  date: string;
  value: number;
}

export interface KpiValue {
  key: string;
  label: string;
  unit: KpiUnit;
  value: number | null;
  previous: number | null;
  changePercent: number | null;
  higherIsBetter: boolean;
  reportId: string | null;
  definition: string;
  trend: KpiPoint[] | null;
  /** The facility's target for this period, when one is set (none for a consolidated view). */
  target?: KpiTargetView | null;
}

export type KpiStatus = 'Green' | 'Amber' | 'Red';

/**
 * A KPI's target as it applies to the period shown: counts and money are prorated from their monthly target
 * (`prorated`), and `dailyTarget` is drawn under the daily trend.
 */
export interface KpiTargetView {
  target: number;
  amber: number;
  red: number;
  prorated: boolean;
  status: KpiStatus | null;
  ownerRole: string;
  dailyTarget: number | null;
}

export interface KpiSet {
  from: string;
  to: string;
  previousFrom: string;
  previousTo: string;
  facilityName: string;
  kpis: KpiValue[];
  generatedAt: string;
  dataSource: string;
}

const integer = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 0 });
const upToTwo = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 2 });
const oneDecimal = new Intl.NumberFormat('en-IN', { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const upToOne = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 1 });

/** "01 Sept 2026 – 15 Sept 2026", or one date when the range is a single day. */
export function describeRange(from: string | null | undefined, to: string | null | undefined): string {
  if (!from || !to) {
    return '—';
  }
  return from === to ? formatDateOnly(from) : `${formatDateOnly(from)} – ${formatDateOnly(to)}`;
}

/** Minutes as "42 min", "2 h 05 min" or "3 d 4 h" (turnaround times). */
export function formatMinutes(minutes: number): string {
  const sign = minutes < 0 ? '−' : '';
  const value = Math.abs(minutes);
  if (value < 120) {
    return `${sign}${upToOne.format(value)} min`;
  }
  const total = Math.round(value);
  if (total < 48 * 60) {
    const hours = Math.floor(total / 60);
    return `${sign}${hours} h ${String(total % 60).padStart(2, '0')} min`;
  }
  const days = Math.floor(total / 1440);
  return `${sign}${days} d ${Math.round((total % 1440) / 60)} h`;
}

/** ₹12.35 L / ₹1.2 Cr / ₹8.5 K: rupees abbreviated the Indian way (tiles, axes). */
export function formatInrCompact(value: number | null | undefined, digits = 2): string {
  if (value === null || value === undefined || Number.isNaN(value)) {
    return '—';
  }
  const abs = Math.abs(value);
  const sign = value < 0 ? '−' : '';
  const fmt = new Intl.NumberFormat('en-IN', { maximumFractionDigits: digits });
  if (abs >= 1e7) {
    return `${sign}₹${fmt.format(abs / 1e7)} Cr`;
  }
  if (abs >= 1e5) {
    return `${sign}₹${fmt.format(abs / 1e5)} L`;
  }
  if (abs >= 1e3) {
    return `${sign}₹${new Intl.NumberFormat('en-IN', { maximumFractionDigits: 1 }).format(abs / 1e3)} K`;
  }
  return `${sign}₹${integer.format(abs)}`;
}

/** The KPI value in its unit (₹ values abbreviated; the tile shows the full amount on hover). */
export function formatKpi(value: number | null | undefined, unit: KpiUnit): string {
  if (value === null || value === undefined || Number.isNaN(value)) {
    return '—';
  }
  switch (unit) {
    case 'count':
      return integer.format(value);
    case 'percent':
      return `${oneDecimal.format(value)}%`;
    case 'days':
      return `${oneDecimal.format(value)} ${value === 1 ? 'day' : 'days'}`;
    case 'minutes':
      return formatMinutes(value);
    case 'inr':
      return formatInrCompact(value);
    case 'score':
      return `${value > 0 ? '+' : value < 0 ? '−' : ''}${upToOne.format(Math.abs(value))}`;
    default:
      return upToTwo.format(value);
  }
}

/** The full KPI value (₹ with paise) for tooltips and screen readers. */
export function formatKpiFull(value: number | null | undefined, unit: KpiUnit): string {
  return unit === 'inr' ? formatInr(value ?? null) : formatKpi(value, unit);
}

export type ChangeTone = 'good' | 'bad' | 'neutral';

export interface KpiChange {
  /** "+12.4%" or "+3.2 pts" (percentages and scores change in points, not percent of percent). */
  text: string;
  direction: 'up' | 'down' | 'flat';
  tone: ChangeTone;
  /** "Up 12.4% on the previous period, which is better" (for screen readers and tooltips). */
  description: string;
}

/** How a KPI moved against the previous period of the same length, and whether that is good. */
export function kpiChange(
  kpi: Pick<KpiValue, 'value' | 'previous' | 'changePercent' | 'higherIsBetter' | 'unit'>,
): KpiChange | null {
  if (kpi.value === null || kpi.previous === null) {
    return null;
  }
  const inPoints = kpi.unit === 'percent' || kpi.unit === 'score';
  const delta = inPoints ? kpi.value - kpi.previous : kpi.changePercent;
  if (delta === null || !Number.isFinite(delta)) {
    return null;
  }
  const rounded = Math.round(delta * 10) / 10;
  const direction = rounded > 0 ? 'up' : rounded < 0 ? 'down' : 'flat';
  const tone: ChangeTone =
    direction === 'flat' ? 'neutral' : (direction === 'up') === kpi.higherIsBetter ? 'good' : 'bad';
  const magnitude = `${upToOne.format(Math.abs(rounded))}${inPoints ? ' pts' : '%'}`;
  const text = direction === 'flat' ? `0${inPoints ? ' pts' : '%'}` : `${direction === 'up' ? '+' : '−'}${magnitude}`;
  const verdict = tone === 'good' ? ', which is better' : tone === 'bad' ? ', which is worse' : '';
  const description =
    direction === 'flat'
      ? 'No change on the previous period'
      : `${direction === 'up' ? 'Up' : 'Down'} ${magnitude} on the previous period${verdict}`;
  return { text, direction, tone, description };
}

export type TargetTone = 'good' | 'warning' | 'bad' | 'neutral';

export interface KpiTargetSummary {
  tone: TargetTone;
  /** "On target", "Needs attention", "Target missed" or "No figure yet": words, never colour alone. */
  label: string;
  /** "Target 2,762 for the period". */
  text: string;
  /** The whole comparison for screen readers and tooltips. */
  description: string;
}

const TARGET_STATUS: Record<KpiStatus, { tone: TargetTone; label: string }> = {
  Green: { tone: 'good', label: 'On target' },
  Amber: { tone: 'warning', label: 'Needs attention' },
  Red: { tone: 'bad', label: 'Target missed' },
};

/** Where a KPI stands against the facility's target for the period shown, or null when no target is set. */
export function kpiTargetSummary(
  kpi: Pick<KpiValue, 'value' | 'unit' | 'higherIsBetter' | 'target'>,
): KpiTargetSummary | null {
  const target = kpi.target;
  if (!target) {
    return null;
  }
  const status = target.status ? TARGET_STATUS[target.status] : { tone: 'neutral' as const, label: 'No figure yet' };
  const basis = target.prorated ? ' for the period' : '';
  const side = kpi.higherIsBetter ? 'or below' : 'or above';
  return {
    tone: status.tone,
    label: status.label,
    text: `Target ${formatKpi(target.target, kpi.unit)}${basis}`,
    description:
      `${status.label}: ${formatKpiFull(kpi.value, kpi.unit)} against a target of ${formatKpiFull(target.target, kpi.unit)}` +
      `${target.prorated ? ' (the monthly target prorated to the period)' : ''}. ` +
      `Amber at ${formatKpiFull(target.amber, kpi.unit)} ${side}, red at ${formatKpiFull(target.red, kpi.unit)} ${side}.`,
  };
}

/** SVG paths for a tiny trend line and its shaded area inside a `width`×`height` box. */
export function sparklinePaths(
  values: readonly number[],
  width: number,
  height: number,
  padding = 2,
  reference?: number | null,
): { line: string; area: string; referenceY: number | null } | null {
  const finite = values.filter((v) => Number.isFinite(v));
  if (finite.length < 2) {
    return null;
  }
  // A reference (the daily target) widens the scale so its line is always inside the box.
  const hasReference = reference !== null && reference !== undefined && Number.isFinite(reference);
  const scale = hasReference ? [...finite, reference] : finite;
  const min = Math.min(...scale);
  const max = Math.max(...scale);
  const span = max - min || 1;
  const stepX = (width - padding * 2) / (finite.length - 1);
  const yOf = (value: number) =>
    max === min ? height / 2 : padding + (1 - (value - min) / span) * (height - padding * 2);
  const points = finite.map((value, index) => {
    const x = padding + index * stepX;
    // A flat series sits in the middle rather than on the floor.
    return `${round(x)},${round(yOf(value))}`;
  });
  const line = `M${points.join(' L')}`;
  const area = `${line} L${round(padding + (finite.length - 1) * stepX)},${height} L${padding},${height} Z`;
  return { line, area, referenceY: hasReference ? round(yOf(reference)) : null };
}

function round(value: number): number {
  return Math.round(value * 10) / 10;
}
