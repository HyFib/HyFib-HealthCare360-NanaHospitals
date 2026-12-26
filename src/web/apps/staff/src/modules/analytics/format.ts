// The formatting of KPIs and report values is shared with the executive dashboard reached from outside the hospital
// (apps/executive), so it lives in @hc360/core; the analytics screens keep importing it from here.
export {
  describeRange,
  formatAxisValue,
  formatCategory,
  formatKpi,
  formatKpiFull,
  formatMonth,
  formatShortDate,
  formatValue,
  isNumericType,
  kpiChange,
  kpiTargetSummary,
  toNumber,
  type TargetTone,
} from '@hc360/core';

const integer = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 0 });
const upToOne = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 1 });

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
