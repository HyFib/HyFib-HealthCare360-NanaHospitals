import { Caption1, makeStyles, mergeClasses, Skeleton, SkeletonItem, Text, tokens } from '@fluentui/react-components';
import {
  ArrowDownRegular,
  ArrowUpRegular,
  BedRegular,
  CheckmarkCircleRegular,
  ClockRegular,
  DataTrendingRegular,
  DismissCircleRegular,
  EmojiSmileSlightRegular,
  GaugeRegular,
  MoneyRegular,
  QuestionCircleRegular,
  ReceiptMoneyRegular,
  StethoscopeRegular,
  SubtractRegular,
  TimerRegular,
  WarningRegular,
  type FluentIcon,
} from '@fluentui/react-icons';
import {
  formatKpi,
  formatKpiFull,
  kpiChange,
  kpiTargetSummary,
  sparklinePaths,
  type ChangeTone,
  type KpiValue,
  type TargetTone,
} from '@hc360/core';
import { useId } from 'react';
import { toneColour } from '@/lib/tone';

const useStyles = makeStyles({
  card: {
    display: 'flex',
    flexDirection: 'column',
    gap: '6px',
    minWidth: 0,
    padding: '14px 16px 10px',
    border: `1px solid transparent`,
    borderRadius: tokens.borderRadiusXLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: tokens.shadow4,
    color: tokens.colorNeutralForeground1,
    font: 'inherit',
    textAlign: 'start',
    cursor: 'pointer',
    transitionProperty: 'box-shadow, border-color',
    transitionDuration: tokens.durationFast,
    ':hover': { boxShadow: tokens.shadow8 },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
  selected: {
    border: `1px solid ${tokens.colorBrandStroke1}`,
    boxShadow: tokens.shadow8,
    // With the device's high contrast on, every border is painted alike and shadows are not painted at all.
    '@media (forced-colors: active)': { outline: '2px solid Highlight', outlineOffset: '-2px' },
  },
  head: { display: 'flex', alignItems: 'center', gap: '8px', minWidth: 0 },
  icon: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '28px',
    height: '28px',
    flexShrink: 0,
    borderRadius: tokens.borderRadiusMedium,
    backgroundColor: tokens.colorBrandBackground2,
    color: tokens.colorBrandForeground1,
    fontSize: '18px',
  },
  label: {
    flex: 1,
    minWidth: 0,
    color: tokens.colorNeutralForeground2,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  value: {
    fontSize: tokens.fontSizeHero700,
    lineHeight: tokens.lineHeightHero700,
    fontWeight: tokens.fontWeightSemibold,
    fontVariantNumeric: 'tabular-nums',
    whiteSpace: 'nowrap',
  },
  target: { display: 'flex', flexDirection: 'column' },
  targetStatus: { display: 'inline-flex', alignItems: 'center', gap: '4px', fontWeight: tokens.fontWeightSemibold },
  // At the bottom of the card, so the changes of a row of cards line up whether or not each has a target.
  foot: { display: 'flex', flexDirection: 'column', marginTop: 'auto' },
  trend: { display: 'flex', alignItems: 'flex-end', justifyContent: 'space-between', gap: '8px', minHeight: '28px' },
  change: { display: 'inline-flex', alignItems: 'center', gap: '2px', fontWeight: tokens.fontWeightSemibold },
  muted: { color: tokens.colorNeutralForeground3 },
  good: { color: tokens.colorPaletteGreenForeground1 },
  warning: { color: tokens.colorPaletteDarkOrangeForeground1 },
  bad: { color: tokens.colorPaletteRedForeground1 },
  neutral: { color: tokens.colorNeutralForeground3 },
  spark: { flexShrink: 0, marginLeft: 'auto' },
  // High contrast repaints the page's text and surfaces but not the colours of a drawing: without the device's own
  // colours, a line made for a dark theme is white on a light one's white.
  sparkLine: { '@media (forced-colors: active)': { stroke: 'CanvasText' } },
  sparkArea: { '@media (forced-colors: active)': { fill: 'CanvasText' } },
  skeleton: {
    padding: '14px 16px',
    borderRadius: tokens.borderRadiusXLarge,
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: tokens.shadow4,
  },
});

/** Icons of the executive KPIs by key, as the staff app's dashboard shows them (unknown keys get a trend line). */
const KPI_ICONS: Partial<Record<string, FluentIcon>> = {
  opVisits: StethoscopeRegular,
  admissions: BedRegular,
  occupancy: GaugeRegular,
  alos: ClockRegular,
  revenue: MoneyRegular,
  collections: ReceiptMoneyRegular,
  labTat: TimerRegular,
  nps: EmojiSmileSlightRegular,
};

const TARGET_ICONS: Record<TargetTone, FluentIcon> = {
  good: CheckmarkCircleRegular,
  warning: WarningRegular,
  bad: DismissCircleRegular,
  neutral: QuestionCircleRegular,
};

/**
 * One KPI: the value, the change on the previous period (green when better, red when worse, always with an arrow and
 * words), where it stands against the facility's target when one is set, and a sparkline. Choosing the card shows its
 * daily trend and what the figure means below the cards, which works on a phone, where nothing can be hovered. The card
 * is named by what it shows, so that it can be chosen by voice (WCAG 2.5.3), and described in full sentences.
 */
export function KpiCard({ kpi, selected, onSelect }: { kpi: KpiValue; selected: boolean; onSelect: () => void }) {
  const styles = useStyles();
  const Icon = KPI_ICONS[kpi.key] ?? DataTrendingRegular;
  const change = kpiChange(kpi);
  const Arrow =
    change?.direction === 'up' ? ArrowUpRegular : change?.direction === 'down' ? ArrowDownRegular : SubtractRegular;
  const target = kpiTargetSummary(kpi);
  const TargetIcon = target ? TARGET_ICONS[target.tone] : null;
  const full = formatKpiFull(kpi.value, kpi.unit);
  const descriptionId = useId();

  return (
    <>
      <button
        type="button"
        className={mergeClasses(styles.card, selected && styles.selected)}
        aria-pressed={selected}
        aria-describedby={descriptionId}
        onClick={onSelect}
      >
        <span className={styles.head}>
          <span className={styles.icon} aria-hidden>
            <Icon />
          </span>
          <Text className={styles.label}>{kpi.label}</Text>
        </span>
        <span className={styles.value} title={full}>
          {formatKpi(kpi.value, kpi.unit)}
        </span>
        {target && TargetIcon && (
          <span className={styles.target}>
            <Caption1 className={mergeClasses(styles.targetStatus, styles[target.tone])}>
              <TargetIcon aria-hidden />
              {target.label}
            </Caption1>
            <Caption1 className={styles.muted}>{target.text}</Caption1>
          </span>
        )}
        <span className={styles.foot}>
          <span className={styles.trend}>
            {change ? (
              <Caption1 className={mergeClasses(styles.change, styles[change.tone])}>
                <Arrow aria-hidden />
                {change.text}
              </Caption1>
            ) : (
              // From an earlier figure of 0 there is no percentage either, but there is the figure (below).
              kpi.previous === null && <Caption1 className={styles.neutral}>No earlier figure</Caption1>
            )}
            {kpi.trend && kpi.trend.length > 1 && (
              <Sparkline
                values={kpi.trend.map((p) => p.value)}
                tone={change?.tone ?? 'neutral'}
                reference={kpi.target?.dailyTarget ?? null}
              />
            )}
          </span>
          {kpi.previous !== null && (
            <Caption1 className={styles.muted}>Previous period {formatKpi(kpi.previous, kpi.unit)}</Caption1>
          )}
        </span>
      </button>
      <span id={descriptionId} hidden>
        {[full, change?.description, target?.description, 'Choose it to see its daily trend']
          .filter(Boolean)
          .map((sentence) => sentence?.replace(/\.$/, ''))
          .join('. ')}
        .
      </span>
    </>
  );
}

export function KpiCardSkeleton() {
  const styles = useStyles();
  return (
    <div className={styles.skeleton} aria-hidden>
      <Skeleton>
        <SkeletonItem size={16} style={{ width: '60%' }} />
        <SkeletonItem size={40} style={{ width: '45%', marginTop: 10 }} />
        <SkeletonItem size={12} style={{ width: '70%', marginTop: 10 }} />
      </Skeleton>
    </div>
  );
}

const SPARK_WIDTH = 96;
const SPARK_HEIGHT = 28;

function Sparkline({ values, tone, reference }: { values: number[]; tone: ChangeTone; reference: number | null }) {
  const styles = useStyles();
  const paths = sparklinePaths(values, SPARK_WIDTH, SPARK_HEIGHT, 2, reference);
  if (!paths) {
    return null;
  }
  const stroke = toneColour(tone);
  return (
    <svg
      className={styles.spark}
      width={SPARK_WIDTH}
      height={SPARK_HEIGHT}
      viewBox={`0 0 ${SPARK_WIDTH} ${SPARK_HEIGHT}`}
      aria-hidden
      focusable="false"
    >
      <path className={styles.sparkArea} d={paths.area} fill={stroke} opacity={0.12} />
      <path
        className={styles.sparkLine}
        d={paths.line}
        fill="none"
        stroke={stroke}
        strokeWidth={1.6}
        strokeLinejoin="round"
        strokeLinecap="round"
      />
      {paths.referenceY !== null && (
        <line
          className={styles.sparkLine}
          x1={0}
          x2={SPARK_WIDTH}
          y1={paths.referenceY}
          y2={paths.referenceY}
          stroke={tokens.colorNeutralForeground3}
          strokeWidth={1}
          strokeDasharray="2 2"
        />
      )}
    </svg>
  );
}
