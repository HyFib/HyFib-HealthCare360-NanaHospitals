import { Badge, Button, Caption1, Field, Select, Text, Tooltip } from '@fluentui/react-components';
import { ArrowDownloadRegular, ScalesRegular } from '@fluentui/react-icons';
import { formatDateOnly } from '@hc360/core';
import { DataTable, KpiCard, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { parseAttendanceFlags } from '@/modules/hr/attendance';
import { hrQueries, type OvertimeReconciliationDayDto, type OvertimeReconciliationEmployeeDto } from '@/modules/hr/api';
import {
  HR_PERMISSIONS as P,
  overtimeExceptionHint,
  overtimeExceptionLabel,
  type OvertimeExceptionKind,
} from '@/modules/hr/labels';
import { OVERTIME_NAV } from '@/modules/hr/nav';
import { reconciliationRows } from '@/modules/hr/overtime';
import { currentMonth, formatMinutes, MONTH_NAMES, monthLabel, yearOptions } from '@/modules/hr/shared/dates';
import { saveCsv } from '@/modules/hr/shared/files';
import { KpiGrid, Stack, Toolbar } from '@/modules/hr/shared/layout';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { SubNav } from '@/modules/hr/shared/SubNav';

export const Route = createFileRoute('/_app/hr/overtime/reconciliation')({
  /** The month to open on (the payroll run page links here with its own). */
  validateSearch: (s: Record<string, unknown>): { year?: number; month?: number } => ({
    year: typeof s.year === 'number' && s.year >= 2000 && s.year <= 2100 ? s.year : undefined,
    month: typeof s.month === 'number' && s.month >= 1 && s.month <= 12 ? s.month : undefined,
  }),
  component: () => (
    <RequirePermission permission={P.attendanceManage} what="the overtime reconciliation">
      <ReconciliationPage />
    </RequirePermission>
  ),
});

function ExceptionBadges({ kinds }: { kinds: readonly OvertimeExceptionKind[] }) {
  if (kinds.length === 0) {
    return <Caption1>None</Caption1>;
  }
  return (
    <span style={{ display: 'inline-flex', gap: 4, flexWrap: 'wrap' }}>
      {kinds.map((kind) => (
        <Tooltip key={kind} content={overtimeExceptionHint[kind]} relationship="description">
          <Badge appearance="tint" color={kind === 'Pending' ? 'informative' : 'warning'} size="small">
            {overtimeExceptionLabel[kind]}
          </Badge>
        </Tooltip>
      ))}
    </span>
  );
}

function ReconciliationPage() {
  const now = currentMonth();
  const search = Route.useSearch();
  const [year, setYear] = useState(search.year ?? now.year);
  const [month, setMonth] = useState(search.month ?? now.month);
  const data = useQuery(hrQueries.overtimeReconciliation(year, month));
  const totals = data.data?.totals;

  return (
    <Page>
      <PageHeader
        title="Overtime reconciliation"
        subtitle="What the attendance reader shows against what was approved, day by day. Payroll pays the smaller of the two, in whole blocks."
        icon={<ScalesRegular />}
        actions={
          data.data && (
            <Button
              icon={<ArrowDownloadRegular />}
              onClick={() =>
                saveCsv(
                  reconciliationRows(
                    data.data,
                    (kind) => overtimeExceptionLabel[kind as OvertimeExceptionKind] ?? kind,
                  ),
                  `overtime-reconciliation-${year}-${String(month).padStart(2, '0')}.csv`,
                )
              }
            >
              Download CSV
            </Button>
          )
        }
      />
      <SubNav items={OVERTIME_NAV} ariaLabel="Overtime screens" />
      <Stack gap={16}>
        <Toolbar spaced={false}>
          <Field label="Month">
            <Select value={String(month)} onChange={(_, d) => setMonth(Number(d.value))}>
              {MONTH_NAMES.map((name, index) => (
                <option key={name} value={index + 1}>
                  {name}
                </option>
              ))}
            </Select>
          </Field>
          <Field label="Year">
            <Select value={String(year)} onChange={(_, d) => setYear(Number(d.value))}>
              {yearOptions(3, 0).map((y) => (
                <option key={y} value={y}>
                  {y}
                </option>
              ))}
            </Select>
          </Field>
        </Toolbar>
        {totals && (
          <KpiGrid>
            <KpiCard
              label="Shown by the reader"
              value={formatMinutes(totals.evidencedMinutes)}
              hint={monthLabel(year, month)}
            />
            <KpiCard label="Approved" value={formatMinutes(totals.approvedMinutes)} />
            <KpiCard label="Waiting for approval" value={formatMinutes(totals.pendingMinutes)} />
            <KpiCard label="To be paid" value={formatMinutes(totals.payableMinutes)} />
            <KpiCard
              label="Days to look at"
              value={totals.exceptionDays}
              hint={totals.exceptionDays > 0 ? 'Marked below' : 'None'}
            />
          </KpiGrid>
        )}
        <Section title={monthLabel(year, month)} flush>
          <DataTable<OvertimeReconciliationEmployeeDto>
            ariaLabel="Overtime by employee"
            rows={data.data?.employees}
            loading={data.isLoading}
            error={data.error}
            onRetry={() => void data.refetch()}
            getRowId={(e) => e.employeeId}
            columns={[
              {
                key: 'employee',
                header: 'Employee',
                render: (e) => (
                  <span>
                    <Text weight="semibold">{e.employeeName}</Text> <Caption1>{e.employeeCode}</Caption1>
                  </span>
                ),
              },
              { key: 'ev', header: 'Reader', align: 'end', render: (e) => formatMinutes(e.totals.evidencedMinutes) },
              { key: 'ap', header: 'Approved', align: 'end', render: (e) => formatMinutes(e.totals.approvedMinutes) },
              { key: 'pe', header: 'Pending', align: 'end', render: (e) => formatMinutes(e.totals.pendingMinutes) },
              {
                key: 'pa',
                header: 'Payable',
                align: 'end',
                render: (e) => <Text weight="semibold">{formatMinutes(e.totals.payableMinutes)}</Text>,
              },
              { key: 'days', header: 'Days to look at', align: 'end', render: (e) => e.totals.exceptionDays },
              { key: 'detail', header: 'Days', render: (e) => <DayList days={e.days} /> },
            ]}
            emptyTitle="No overtime this month"
            emptyDescription="Nobody has overtime on the reader or approved for this month."
          />
        </Section>
      </Stack>
    </Page>
  );
}

function dayHints(flags: string): string[] {
  const set = parseAttendanceFlags(flags);
  return [
    ...(set.includes('OvertimeUnclosed') ? ['Correct the return time.'] : []),
    ...(set.includes('OvertimeStartInferred') ? ['Start not marked.'] : []),
  ];
}

function DayList({ days }: { days: readonly OvertimeReconciliationDayDto[] }) {
  return (
    <ul style={{ margin: 0, paddingLeft: 16, display: 'flex', flexDirection: 'column', gap: 4 }}>
      {days.map((d) => (
        <li key={d.date}>
          <Text weight="semibold">{formatDateOnly(d.date)}</Text>{' '}
          <Caption1>
            {d.computed
              ? `reader ${formatMinutes(d.evidencedMinutes)}, approved ${formatMinutes(d.approvedMinutes)}, pending ${formatMinutes(d.pendingMinutes)}, payable ${formatMinutes(d.payableMinutes)}`
              : 'not computed yet'}
          </Caption1>{' '}
          <ExceptionBadges kinds={d.exceptions} />
          {dayHints(d.flags).map((hint) => (
            <Caption1 key={hint} block>
              {hint}
            </Caption1>
          ))}
        </li>
      ))}
    </ul>
  );
}
