import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { formatKpi, formatKpiFull, type ChangeTone, type KpiValue } from '@hc360/core';
import { useEffect, useRef, useState } from 'react';
import { toneColour } from '@/lib/tone';
import { axisTicks, describeTrend, formatDay } from '@/lib/trend';

const HEIGHT = 200;
/** Room inside the drawing for the dots at its edges. */
const PAD = { top: 10, right: 4, bottom: 4, left: 4 };
const FALLBACK_WIDTH = 640;

const useStyles = makeStyles({
  legend: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    marginBottom: '6px',
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
  },
  chart: { display: 'grid', gridTemplateColumns: '64px minmax(0, 1fr)' },
  axis: { position: 'relative', color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  days: { gridColumn: '2', height: '20px' },
  figure: { position: 'absolute', right: '8px', transform: 'translateY(-50%)', whiteSpace: 'nowrap' },
  day: { position: 'absolute', top: '4px', whiteSpace: 'nowrap' },
  svg: { display: 'block' },
  // High contrast repaints the page's text and surfaces but not the colours of a drawing: without the device's own
  // colours, a line made for a dark theme is white on a light one's white.
  line: { '@media (forced-colors: active)': { stroke: 'CanvasText' } },
  grid: { '@media (forced-colors: active)': { stroke: 'GrayText' } },
  area: { '@media (forced-colors: active)': { fill: 'CanvasText' } },
  details: { marginTop: '8px' },
  summary: { cursor: 'pointer', color: tokens.colorBrandForeground1, fontSize: tokens.fontSizeBase200 },
  table: {
    marginTop: '8px',
    borderCollapse: 'collapse',
    fontSize: tokens.fontSizeBase200,
    '& th, & td': {
      padding: '4px 12px 4px 0',
      textAlign: 'start',
      borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    },
    '& td:last-child': { textAlign: 'end', fontVariantNumeric: 'tabular-nums' },
  },
});

/** The width the drawing has, followed as the page resizes (a phone turned, a window narrowed). */
function useWidth() {
  const ref = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(FALLBACK_WIDTH);
  useEffect(() => {
    const element = ref.current;
    if (!element || typeof ResizeObserver === 'undefined') {
      return;
    }
    const observer = new ResizeObserver(([entry]) => {
      if (entry && entry.contentRect.width > 0) {
        setWidth(Math.floor(entry.contentRect.width));
      }
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  return [ref, width] as const;
}

/**
 * A KPI day by day over the chosen period, with the facility's daily target as a dashed line when one is set. Drawn as
 * plain SVG at the width it is given, with its labels as text beside it, so they stay readable on a phone and nothing is
 * written over the line; every figure is also in a table under it.
 */
export function TrendChart({ kpi, tone }: { kpi: KpiValue; tone: ChangeTone }) {
  const styles = useStyles();
  const [frame, width] = useWidth();
  const points = (kpi.trend ?? []).filter((p) => Number.isFinite(p.value));
  if (points.length < 2) {
    return null;
  }

  const target = kpi.target?.dailyTarget ?? null;
  const reference = target !== null && Number.isFinite(target) ? target : null;
  const values = points.map((p) => p.value);
  const scale = reference !== null ? [...values, reference] : values;
  // From zero (or below it, for a score), so a small change does not look like a large one.
  const ticks = axisTicks(Math.min(...scale), Math.max(...scale), kpi.unit);
  const min = Math.min(...ticks);
  const max = Math.max(...ticks);
  const plotWidth = width - PAD.left - PAD.right;
  const plotHeight = HEIGHT - PAD.top - PAD.bottom;
  const x = (index: number) => round(PAD.left + (index / (points.length - 1)) * plotWidth);
  const y = (value: number) => round(PAD.top + (1 - (value - min) / (max - min)) * plotHeight);
  const last = points.length - 1;
  const line = points.map((p, i) => `${i === 0 ? 'M' : 'L'}${x(i)},${y(p.value)}`).join(' ');
  const area = `${line} L${x(last)},${y(min)} L${x(0)},${y(min)} Z`;
  const stroke = toneColour(tone);
  const days = [0, Math.floor(last / 2), last].filter((i, n, all) => all.indexOf(i) === n);

  return (
    <div>
      {reference !== null && (
        <div className={styles.legend} aria-hidden>
          <svg width={24} height={8} focusable="false">
            <line
              className={styles.line}
              x1={0}
              x2={24}
              y1={4}
              y2={4}
              stroke={tokens.colorNeutralForeground2}
              strokeWidth={1.2}
              strokeDasharray="5 4"
            />
          </svg>
          Daily target {formatKpi(reference, kpi.unit)}
        </div>
      )}
      <div className={styles.chart}>
        <div className={styles.axis} aria-hidden>
          {ticks.map((tick) => (
            <span key={tick} className={styles.figure} style={{ top: y(tick) }}>
              {formatKpi(tick, kpi.unit)}
            </span>
          ))}
        </div>
        <div ref={frame}>
          <svg
            className={styles.svg}
            width={width}
            height={HEIGHT}
            viewBox={`0 0 ${width} ${HEIGHT}`}
            role="img"
            aria-label={describeTrend(kpi, points, reference)}
          >
            {ticks.map((tick) => (
              <line
                key={tick}
                className={styles.grid}
                x1={PAD.left}
                x2={width - PAD.right}
                y1={y(tick)}
                y2={y(tick)}
                stroke={tokens.colorNeutralStroke2}
                strokeWidth={1}
              />
            ))}
            <path className={styles.area} d={area} fill={stroke} opacity={0.1} />
            <path
              className={styles.line}
              d={line}
              fill="none"
              stroke={stroke}
              strokeWidth={2}
              strokeLinejoin="round"
              strokeLinecap="round"
            />
            {points.length <= 62 &&
              points.map((p, i) => (
                <circle key={p.date} className={styles.area} cx={x(i)} cy={y(p.value)} r={2.5} fill={stroke} />
              ))}
            {reference !== null && (
              <line
                className={styles.line}
                x1={PAD.left}
                x2={width - PAD.right}
                y1={y(reference)}
                y2={y(reference)}
                stroke={tokens.colorNeutralForeground2}
                strokeWidth={1.2}
                strokeDasharray="5 4"
              />
            )}
          </svg>
        </div>
        <div className={mergeClasses(styles.axis, styles.days)} aria-hidden>
          {days.map((i) => (
            <span
              key={i}
              className={styles.day}
              style={{ left: x(i), transform: `translateX(${i === 0 ? '0' : i === last ? '-100%' : '-50%'})` }}
            >
              {formatDay(points[i]?.date ?? '')}
            </span>
          ))}
        </div>
      </div>
      <details className={styles.details}>
        <summary className={styles.summary}>Show the figures for each day</summary>
        <table className={styles.table}>
          <caption className="visually-hidden">{kpi.label} by day</caption>
          <thead>
            <tr>
              <th scope="col">Day</th>
              <th scope="col">{kpi.label}</th>
            </tr>
          </thead>
          <tbody>
            {points.map((p) => (
              <tr key={p.date}>
                <td>{formatDay(p.date)}</td>
                <td>{formatKpiFull(p.value, kpi.unit)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </details>
    </div>
  );
}

function round(value: number): number {
  return Math.round(value * 10) / 10;
}
