import { describeRange, formatRelative, isApiError, isFeatureDisabled, todayIso } from '@hc360/core';
import { EmptyState, ErrorState, Section } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { executiveKeys, executiveQueries } from '@/lib/api';
import { DEFAULT_PERIOD, isPeriodKey, periodRange, PERIODS, type PeriodKey } from '@/lib/periods';
import { KpiBoard } from './KpiBoard';
import { FacilityFilter, FilterSelect, ViewBar } from './ViewBar';

/**
 * The headline figures (BI-01) of a facility, or of all of them, for a period against the period of the same length
 * before it, each with its target, the daily trend of the one chosen, read again every five minutes.
 */
export function FiguresView() {
  const queryClient = useQueryClient();
  const [period, setPeriod] = useState<PeriodKey>(DEFAULT_PERIOD);
  const [facilityId, setFacilityId] = useState<string | undefined>(undefined);

  const range = periodRange(period, todayIso());
  const kpis = useQuery(executiveQueries.kpis(range.from, range.to, facilityId));
  // MIS switched off at the hospital while the page was open: the figures read before go too.
  const data = isFeatureDisabled(kpis.error) ? undefined : kpis.data;
  // The server refuses the figures to an account given none of the reports they come from (MIS, clinical or finance).
  const noFigures =
    (isApiError(kpis.error) && kpis.error.status === 403) || (data !== undefined && data.kpis.length === 0);

  return (
    <>
      <ViewBar
        covers={
          data
            ? `${data.facilityName} · ${describeRange(data.from, data.to)}, compared with ${describeRange(data.previousFrom, data.previousTo)}`
            : describeRange(range.from, range.to)
        }
        refreshing={kpis.isFetching}
        onRefresh={() => void queryClient.invalidateQueries({ queryKey: executiveKeys.kpis })}
        fresh={
          !data
            ? ''
            : kpis.isRefetchError
              ? `The figures could not be read again: these were updated ${formatRelative(data.generatedAt)}. Trying again every 5 minutes.`
              : `Figures from the ${data.dataSource.toLowerCase()} · updated ${formatRelative(data.generatedAt)} · read again every 5 minutes`
        }
      >
        <FacilityFilter value={facilityId} onChange={setFacilityId} />
        <FilterSelect
          label="Period"
          value={period}
          choices={PERIODS}
          onChange={(value) => {
            if (isPeriodKey(value)) {
              setPeriod(value);
            }
          }}
        />
      </ViewBar>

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
        <KpiBoard
          key={facilityId}
          kpis={data?.kpis}
          expected={8}
          busy={kpis.isFetching}
          legend="Arrows compare with the previous period of the same length. Green means better, red means worse; percentages and scores change in points. Choose a figure to see its daily trend."
          noDays="Choose a period of two days or more to see the daily trend."
        />
      )}
    </>
  );
}
