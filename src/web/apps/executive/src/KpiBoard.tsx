import { Caption1, makeStyles, Text, tokens } from '@fluentui/react-components';
import { kpiChange, type KpiValue } from '@hc360/core';
import { Section } from '@hc360/ui';
import { useEffect, useRef, useState } from 'react';
import { KpiCard, KpiCardSkeleton } from './KpiCard';
import { TrendChart } from './TrendChart';

const useStyles = makeStyles({
  kpis: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 230px), 1fr))',
    gap: '12px',
  },
  legend: { color: tokens.colorNeutralForeground3 },
  definition: { color: tokens.colorNeutralForeground2 },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * Figures as cards, and what the chosen one means with its days below them. Nothing is chosen at first: the first figure
 * with days shows.
 */
export function KpiBoard({
  kpis,
  expected,
  busy,
  legend,
  noDays,
}: {
  /** Undefined while they load: `expected` empty cards show. */
  kpis: KpiValue[] | undefined;
  expected: number;
  busy: boolean;
  legend: string;
  /** Said of a figure that has no days to draw. */
  noDays: string;
}) {
  const styles = useStyles();
  // A new object at each choice, so that choosing the same figure again shows its trend again.
  const [chosen, setChosen] = useState<{ key: string } | null>(null);
  const trend = useRef<HTMLDivElement>(null);
  const selected =
    kpis?.find((k) => k.key === chosen?.key) ?? kpis?.find((k) => (k.trend?.length ?? 0) > 1) ?? kpis?.[0];

  // On a phone the trend is a long way below the card that was chosen: it is brought into view. Where it already is, as
  // on most computers, nothing moves (styles.css says whether it glides or jumps).
  useEffect(() => {
    if (chosen) {
      trend.current?.scrollIntoView({ block: 'nearest' });
    }
  }, [chosen]);

  return (
    <>
      <div className={styles.kpis} aria-busy={busy}>
        {kpis
          ? kpis.map((kpi) => (
              <KpiCard
                key={kpi.key}
                kpi={kpi}
                selected={kpi.key === selected?.key}
                onSelect={() => setChosen({ key: kpi.key })}
              />
            ))
          : Array.from({ length: expected }, (_, i) => <KpiCardSkeleton key={i} />)}
      </div>
      <Caption1 className={styles.legend}>{legend}</Caption1>

      {selected && (
        <div ref={trend}>
          <Section
            title={selected.label}
            description={<span className={styles.definition}>{selected.definition}</span>}
          >
            {(selected.trend?.length ?? 0) > 1 ? (
              <TrendChart kpi={selected} tone={kpiChange(selected)?.tone ?? 'neutral'} />
            ) : (
              <Text className={styles.muted}>{noDays}</Text>
            )}
          </Section>
        </div>
      )}
    </>
  );
}
