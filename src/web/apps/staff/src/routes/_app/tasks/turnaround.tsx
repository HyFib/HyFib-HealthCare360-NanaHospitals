import { Field, Input, makeStyles } from '@fluentui/react-components';
import { DataTrendingRegular } from '@fluentui/react-icons';
import { todayIso } from '@hc360/core';
import { DataTable, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { formatMinutes, taskQueries, type TatRow } from '@/modules/tasks/api';

export const Route = createFileRoute('/_app/tasks/turnaround')({ component: TurnaroundPage });

const useStyles = makeStyles({
  filters: { display: 'flex', gap: '12px', flexWrap: 'wrap', padding: '0 16px 12px' },
});

/**
 * How long each kind of task took from opening to closing over a date range: the average, the median and the 90th
 * percentile (nine in ten took no longer), the average wait before work began, and how many were late.
 */
function TurnaroundPage() {
  const styles = useStyles();
  const [from, setFrom] = useState(todayIso(-6));
  const [to, setTo] = useState(todayIso());
  const valid = from !== '' && to !== '' && from <= to;
  const tat = useQuery({ ...taskQueries.tat(from, to), enabled: valid });

  return (
    <Page>
      <PageHeader
        title="Task turnaround"
        subtitle="How long tasks took, by kind, for completed tasks in the range"
        icon={<DataTrendingRegular />}
      />
      <Section flush>
        <div className={styles.filters}>
          <Field label="From">
            <Input type="date" value={from} max={to} onChange={(_, d) => setFrom(d.value)} />
          </Field>
          <Field label="To" validationMessage={valid ? undefined : 'The end must not be before the start.'}>
            <Input type="date" value={to} min={from} max={todayIso()} onChange={(_, d) => setTo(d.value)} />
          </Field>
        </div>
        <DataTable
          ariaLabel="Turnaround by kind of task"
          rows={valid ? tat.data?.types : []}
          loading={valid && tat.isLoading}
          error={tat.error}
          onRetry={() => void tat.refetch()}
          getRowId={(r: TatRow) => r.typeCode}
          columns={[
            { key: 'type', header: 'Task', render: (r: TatRow) => r.title },
            { key: 'count', header: 'Completed', align: 'end', render: (r: TatRow) => r.count },
            { key: 'avg', header: 'Average', align: 'end', render: (r: TatRow) => formatMinutes(r.averageMinutes) },
            { key: 'median', header: 'Median', align: 'end', render: (r: TatRow) => formatMinutes(r.medianMinutes) },
            { key: 'p90', header: '90th percentile', align: 'end', render: (r: TatRow) => formatMinutes(r.p90Minutes) },
            {
              key: 'wait',
              header: 'Average wait',
              align: 'end',
              priority: 'low',
              render: (r: TatRow) => formatMinutes(r.averageWaitMinutes),
            },
            { key: 'late', header: 'Late', align: 'end', render: (r: TatRow) => r.late },
          ]}
          emptyTitle="No completed tasks in this range"
          emptyDescription="Tasks appear here once they are done."
          size="small"
        />
      </Section>
    </Page>
  );
}
