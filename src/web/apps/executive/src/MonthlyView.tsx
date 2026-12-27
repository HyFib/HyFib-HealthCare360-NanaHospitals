import { Caption1, makeStyles, tokens } from '@fluentui/react-components';
import { describeRange, formatRelative, isFeatureDisabled, todayIso } from '@hc360/core';
import { ErrorState, LoadingState, ReportLookupField, ReportTable, Section, SummaryFigures } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ALL_FACILITIES, executiveKeys, executiveQueries, useLookup } from '@/lib/api';
import { recentMonths } from '@/lib/periods';
import { KpiBoard } from './KpiBoard';
import { FacilityFilter, FilterSelect, ViewBar } from './ViewBar';

const useStyles = makeStyles({
  part: { display: 'flex', flexDirection: 'column', gap: '12px', minWidth: 0 },
  note: { color: tokens.colorNeutralForeground3 },
});

/**
 * The monthly report: out-patients, in-patients and discharges of a calendar month against the month before, for a
 * facility and a department. Someone given this alone sees nothing else of the dashboard.
 */
export function MonthlyView() {
  const styles = useStyles();
  const queryClient = useQueryClient();
  const months = recentMonths(todayIso());
  const [month, setMonth] = useState<string | undefined>(undefined);
  const [facilityId, setFacilityId] = useState<string | undefined>(undefined);
  const [departmentId, setDepartmentId] = useState<string | undefined>(undefined);

  const shown = month ?? months[0]?.value ?? todayIso();
  const report = useQuery(executiveQueries.monthly(shown, facilityId, departmentId));
  const data = isFeatureDisabled(report.error) ? undefined : report.data;

  return (
    <>
      <ViewBar
        covers={
          data
            ? `${[data.facilityName, data.departmentName].filter(Boolean).join(' · ')} · ${describeRange(data.month, data.to)}, compared with ${describeRange(data.previousFrom, data.previousTo)}`
            : (months.find((m) => m.value === shown)?.label ?? shown)
        }
        refreshing={report.isFetching}
        onRefresh={() => void queryClient.invalidateQueries({ queryKey: executiveKeys.monthly })}
        fresh={
          !data
            ? ''
            : report.isRefetchError
              ? `The report could not be read again: this was made ${formatRelative(data.generatedAt)}.`
              : `Figures from the ${data.dataSource.toLowerCase()} · updated ${formatRelative(data.generatedAt)}${data.running ? ' · the month is not over' : ''}`
        }
      >
        <FilterSelect label="Month" value={shown} choices={months} onChange={setMonth} />
        <FacilityFilter
          value={facilityId}
          onChange={(value) => {
            setFacilityId(value);
            // A department belongs to a facility.
            setDepartmentId(undefined);
          }}
        />
        <ReportLookupField
          useLookup={useLookup}
          kind="departments"
          label="Department"
          allLabel="All departments"
          facilityId={facilityId === ALL_FACILITIES ? undefined : facilityId}
          value={departmentId ?? null}
          onChange={(value) => setDepartmentId(value ?? undefined)}
        />
      </ViewBar>

      {report.error && !data ? (
        <ErrorState error={report.error} onRetry={() => void report.refetch()} title="Could not load the report" />
      ) : (
        <>
          <KpiBoard
            kpis={data?.figures}
            expected={4}
            busy={report.isFetching}
            legend={
              data?.running
                ? 'Arrows compare with the same days of the month before. Choose a figure to see its days.'
                : 'Arrows compare with the month before. Choose a figure to see its days.'
            }
            noDays="This figure is not counted by day."
          />
          {data ? (
            data.sections.map((section) => (
              <Section key={section.key} title={section.title}>
                <div className={styles.part}>
                  <SummaryFigures figures={section.report.summary} compact />
                  <ReportTable result={section.report} />
                  {section.report.notes.map((note) => (
                    <Caption1 key={note} className={styles.note}>
                      {note}
                    </Caption1>
                  ))}
                </div>
              </Section>
            ))
          ) : (
            <LoadingState label="Putting the report together…" />
          )}
        </>
      )}
    </>
  );
}
