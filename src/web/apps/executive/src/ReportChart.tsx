import { Caption1, Field, makeStyles, Select, tokens } from '@fluentui/react-components';
import {
  formatCategory,
  formatValue,
  type KpiUnit,
  type KpiValue,
  type ReportChartData,
  type ReportChartSeries,
  type ReportValueType,
} from '@hc360/core';
import { useState } from 'react';
import { TrendChart } from './TrendChart';

const useStyles = makeStyles({
  frame: { display: 'flex', flexDirection: 'column', gap: '12px', minWidth: 0 },
  measure: { maxWidth: '320px' },
  bars: { listStyleType: 'none', margin: 0, padding: 0, display: 'grid', rowGap: '10px' },
  bar: { display: 'grid', gridTemplateColumns: 'minmax(0, 1fr) auto', columnGap: '12px', rowGap: '3px' },
  name: { overflowWrap: 'anywhere' },
  value: { fontVariantNumeric: 'tabular-nums', fontWeight: tokens.fontWeightSemibold, whiteSpace: 'nowrap' },
  track: { gridColumn: '1 / -1', height: '10px' },
  // High contrast repaints every background: the bar keeps the colour of the text beside it.
  fill: {
    height: '100%',
    minWidth: '2px',
    borderRadius: '0 4px 4px 0',
    backgroundColor: tokens.colorBrandBackground,
    '@media (forced-colors: active)': { forcedColorAdjust: 'none', backgroundColor: 'CanvasText' },
  },
  muted: { color: tokens.colorNeutralForeground3 },
});

const UNITS: Partial<Record<ReportValueType, KpiUnit>> = {
  Money: 'inr',
  Percent: 'percent',
  Days: 'days',
  Minutes: 'minutes',
};

/**
 * A report's chart, one measure at a time: day by day as a line, anything else as bars with their figures written beside
 * them, which stay readable on a phone however long the names. Every figure is in the table as well.
 */
export function ReportChart({ chart }: { chart: ReportChartData }) {
  const styles = useStyles();
  const [measure, setMeasure] = useState<string | undefined>(undefined);
  const series = chart.series.find((s) => s.key === measure) ?? chart.series[0];
  if (!series || chart.categories.length < 2) {
    return null;
  }

  return (
    <div className={styles.frame}>
      {chart.series.length > 1 && (
        <Field label="Show in the chart" className={styles.measure}>
          <Select value={series.key} onChange={(_, d) => setMeasure(d.value)}>
            {chart.series.map((s) => (
              <option key={s.key} value={s.key}>
                {s.label}
              </option>
            ))}
          </Select>
        </Field>
      )}
      {chart.timeSeries && chart.categoryType === 'Date' ? (
        <TrendChart kpi={byDay(chart, series)} tone="neutral" />
      ) : (
        <Bars chart={chart} series={series} />
      )}
    </div>
  );
}

/** A measure of a report as the figure `TrendChart` draws; a day with no figure is left out. */
function byDay(chart: ReportChartData, series: ReportChartSeries): KpiValue {
  return {
    key: series.key,
    label: series.label,
    unit: UNITS[series.type] ?? 'count',
    value: null,
    previous: null,
    changePercent: null,
    higherIsBetter: true,
    reportId: null,
    definition: '',
    trend: chart.categories.flatMap((date, i) => {
      const value = series.values[i];
      return typeof value === 'number' ? [{ date, value }] : [];
    }),
  };
}

function Bars({ chart, series }: { chart: ReportChartData; series: ReportChartSeries }) {
  const styles = useStyles();
  const longest = Math.max(...series.values.map((v) => Math.abs(v ?? 0)));
  return (
    <div>
      <Caption1 block className={styles.muted}>
        {series.label} by {chart.categoryLabel.toLowerCase()}
      </Caption1>
      <ul className={styles.bars} aria-label={`${series.label} by ${chart.categoryLabel.toLowerCase()}`}>
        {chart.categories.map((category, i) => {
          const value = series.values[i] ?? null;
          return (
            <li key={`${i}:${category}`} className={styles.bar}>
              <span className={styles.name}>{formatCategory(category, chart.categoryType)}</span>
              <span className={styles.value}>{formatValue(value, series.type)}</span>
              <span className={styles.track} aria-hidden>
                {value !== null && value !== 0 && (
                  <div className={styles.fill} style={{ width: `${(Math.abs(value) / longest) * 100}%` }} />
                )}
              </span>
            </li>
          );
        })}
      </ul>
    </div>
  );
}
