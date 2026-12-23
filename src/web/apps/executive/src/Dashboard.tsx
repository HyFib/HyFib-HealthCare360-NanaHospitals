import { Button, Caption1, Field, makeStyles, Select, Text, tokens, Tooltip } from '@fluentui/react-components';
import { ArrowClockwiseRegular, DataTrendingRegular, SignOutRegular } from '@fluentui/react-icons';
import {
  describeRange,
  formatRelative,
  isApiError,
  isFeatureDisabled,
  kpiChange,
  todayIso,
  type AuthUser,
} from '@hc360/core';
import { EmptyState, ErrorState, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { executiveKeys, executiveQueries, facilityChoices } from '@/lib/api';
import { DEFAULT_PERIOD, isPeriodKey, periodRange, PERIODS, type PeriodKey } from '@/lib/periods';
import { KpiCard, KpiCardSkeleton } from './KpiCard';
import { TrendChart } from './TrendChart';

const useStyles = makeStyles({
  filters: { display: 'flex', flexWrap: 'wrap', gap: '12px', alignItems: 'end' },
  filter: { minWidth: '200px', flex: '1 1 200px', maxWidth: '320px' },
  fresh: { color: tokens.colorNeutralForeground3 },
  kpis: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(min(100%, 230px), 1fr))',
    gap: '12px',
  },
  legend: { color: tokens.colorNeutralForeground3 },
  definition: { color: tokens.colorNeutralForeground2 },
  muted: { color: tokens.colorNeutralForeground3 },
  account: { display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap' },
});

/**
 * The executive dashboard (BI-01) from outside the hospital: the headline figures of a facility, or of all of them, for
 * a period against the period of the same length before it, each with its target, the daily trend of the one chosen,
 * read again every five minutes. Nothing here changes anything.
 */
export function Dashboard({ user, onSignOut }: { user: AuthUser; onSignOut: () => Promise<void> }) {
  const styles = useStyles();
  const queryClient = useQueryClient();
  const [period, setPeriod] = useState<PeriodKey>(DEFAULT_PERIOD);
  const [facilityId, setFacilityId] = useState<string | undefined>(undefined);
  // A new object at each choice, so that choosing the same figure again shows its trend again.
  const [chosen, setChosen] = useState<{ key: string } | null>(null);
  const trend = useRef<HTMLDivElement>(null);
  const [signingOut, setSigningOut] = useState(false);

  const range = periodRange(period, todayIso());
  const facilities = useQuery(executiveQueries.facilities());
  const kpis = useQuery(executiveQueries.kpis(range.from, range.to, facilityId));
  // MIS switched off at the hospital while the page was open: the figures read before go too.
  const data = isFeatureDisabled(kpis.error) ? undefined : kpis.data;
  const choices = facilityChoices(facilities.data);
  const shownFacility = facilityId ?? facilities.data?.currentFacilityId ?? user.facilityId ?? '';
  const selected =
    data?.kpis.find((k) => k.key === chosen?.key) ??
    data?.kpis.find((k) => (k.trend?.length ?? 0) > 1) ??
    data?.kpis[0];
  // The server refuses the figures to an account given none of the reports they come from (MIS, clinical or finance).
  const noFigures =
    (isApiError(kpis.error) && kpis.error.status === 403) || (data !== undefined && data.kpis.length === 0);

  // On a phone the trend is a long way below the card that was chosen: it is brought into view. Where it already is, as
  // on most computers, nothing moves (styles.css says whether it glides or jumps).
  useEffect(() => {
    if (chosen) {
      trend.current?.scrollIntoView({ block: 'nearest' });
    }
  }, [chosen]);

  const signOut = async () => {
    setSigningOut(true);
    try {
      await onSignOut();
    } finally {
      setSigningOut(false);
    }
  };

  return (
    <Page>
      <PageHeader
        title="Executive dashboard"
        icon={<DataTrendingRegular />}
        subtitle={
          data
            ? `${data.facilityName} · ${describeRange(data.from, data.to)}, compared with ${describeRange(data.previousFrom, data.previousTo)}`
            : describeRange(range.from, range.to)
        }
        actions={
          <span className={styles.account}>
            <Tooltip content="Read the figures again" relationship="label">
              <Button
                icon={<ArrowClockwiseRegular />}
                disabled={kpis.isFetching}
                onClick={() => void queryClient.invalidateQueries({ queryKey: executiveKeys.kpis })}
              />
            </Tooltip>
            <Text className={styles.muted}>{user.displayName}</Text>
            <Button icon={<SignOutRegular />} disabled={signingOut} onClick={() => void signOut()}>
              Sign out
            </Button>
          </span>
        }
      />

      <div className={styles.filters}>
        {choices.length > 1 && (
          <Field label="Facility" className={styles.filter}>
            <Select
              value={shownFacility}
              onChange={(_, d) => {
                setFacilityId(d.value);
                setChosen(null);
              }}
            >
              {choices.map((c) => (
                <option key={c.value} value={c.value}>
                  {c.label}
                </option>
              ))}
            </Select>
          </Field>
        )}
        <Field label="Period" className={styles.filter}>
          <Select
            value={period}
            onChange={(_, d) => {
              if (isPeriodKey(d.value)) {
                setPeriod(d.value);
              }
            }}
          >
            {PERIODS.map((p) => (
              <option key={p.value} value={p.value}>
                {p.label}
              </option>
            ))}
          </Select>
        </Field>
      </div>
      <Caption1 className={styles.fresh} aria-live="polite">
        {!data
          ? ' '
          : kpis.isRefetchError
            ? `The figures could not be read again: these were updated ${formatRelative(data.generatedAt)}. Trying again every 5 minutes.`
            : `Figures from the ${data.dataSource.toLowerCase()} · updated ${formatRelative(data.generatedAt)} · read again every 5 minutes`}
      </Caption1>

      {noFigures ? (
        <Section>
          <EmptyState
            title="No headline figures for your account"
            description="The figures come from the hospital's MIS, clinical and finance reports, and your account is given none of them. Ask the hospital's administrator."
          />
        </Section>
      ) : kpis.error && !data ? (
        <ErrorState error={kpis.error} onRetry={() => void kpis.refetch()} title="Could not load the figures" />
      ) : (
        <>
          <div className={styles.kpis} aria-busy={kpis.isFetching}>
            {data
              ? data.kpis.map((kpi) => (
                  <KpiCard
                    key={kpi.key}
                    kpi={kpi}
                    selected={kpi.key === selected?.key}
                    onSelect={() => setChosen({ key: kpi.key })}
                  />
                ))
              : Array.from({ length: 8 }, (_, i) => <KpiCardSkeleton key={i} />)}
          </div>
          <Caption1 className={styles.legend}>
            Arrows compare with the previous period of the same length. Green means better, red means worse; percentages
            and scores change in points. Choose a figure to see its daily trend.
          </Caption1>

          {selected && (
            <div ref={trend}>
              <Section
                title={selected.label}
                description={<span className={styles.definition}>{selected.definition}</span>}
              >
                {(selected.trend?.length ?? 0) > 1 ? (
                  <TrendChart kpi={selected} tone={kpiChange(selected)?.tone ?? 'neutral'} />
                ) : (
                  <Text className={styles.muted}>Choose a period of two days or more to see the daily trend.</Text>
                )}
              </Section>
            </div>
          )}
        </>
      )}
    </Page>
  );
}
