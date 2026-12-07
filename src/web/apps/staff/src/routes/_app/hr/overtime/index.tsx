import { Button, Field, Input, Select, Tab, TabList } from '@fluentui/react-components';
import { AddRegular, ClockAlarmRegular } from '@fluentui/react-icons';
import { FilterBar, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { useDepartments, toOptions } from '@/lib/lookups';
import { usePermission } from '@/lib/permissions';
import { hrQueries } from '@/modules/hr/api';
import { EmployeePicker, type PickedEmployee } from '@/modules/hr/EmployeePicker';
import {
  HR_PERMISSIONS as P,
  OVERTIME_STATUSES,
  OVERTIME_VIEWERS,
  overtimeStatusLabel,
  type OvertimeStatus,
} from '@/modules/hr/labels';
import { OVERTIME_NAV } from '@/modules/hr/nav';
import { OvertimeOnBehalfDialog } from '@/modules/hr/OvertimeOnBehalfDialog';
import { OvertimeTable } from '@/modules/hr/OvertimeTable';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { FilterPad } from '@/modules/hr/shared/layout';
import { SubNav } from '@/modules/hr/shared/SubNav';

type Tab = 'operations' | 'hr' | 'all';

interface OvertimeSearch {
  tab?: Tab;
  page?: number;
  status?: OvertimeStatus;
  from?: string;
  to?: string;
  employeeId?: string;
  employee?: string;
  departmentId?: string;
}

const text = (v: unknown) => (typeof v === 'string' && v ? v : undefined);

export const Route = createFileRoute('/_app/hr/overtime/')({
  validateSearch: (s: Record<string, unknown>): OvertimeSearch => ({
    tab: s.tab === 'operations' || s.tab === 'hr' || s.tab === 'all' ? s.tab : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? s.page : undefined,
    status: OVERTIME_STATUSES.includes(s.status as OvertimeStatus) ? (s.status as OvertimeStatus) : undefined,
    from: text(s.from),
    to: text(s.to),
    employeeId: text(s.employeeId),
    employee: text(s.employee),
    departmentId: text(s.departmentId),
  }),
  component: () => (
    <RequirePermission permission={OVERTIME_VIEWERS} what="overtime approvals">
      <OvertimePage />
    </RequirePermission>
  ),
});

function OvertimePage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const canOperations = usePermission(P.overtimeOperations);
  const canHr = usePermission(P.overtimeApprove);
  const canAll = usePermission(P.attendanceManage);
  const [raising, setRaising] = useState(false);
  const available: Tab[] = [
    ...(canOperations ? (['operations'] as const) : []),
    ...(canHr ? (['hr'] as const) : []),
    ...(canAll ? (['all'] as const) : []),
  ];
  const tab = search.tab && available.includes(search.tab) ? search.tab : (available[0] ?? 'all');

  return (
    <Page>
      <PageHeader
        title="Overtime"
        subtitle="Overtime is approved twice, first by Operations and then by HR, by two different people. Payroll pays the smaller of what is approved and what the attendance reader shows."
        icon={<ClockAlarmRegular />}
        actions={
          canAll && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setRaising(true)}>
              Raise on behalf
            </Button>
          )
        }
      />
      <SubNav items={OVERTIME_NAV} ariaLabel="Overtime screens" />
      <TabList
        aria-label="Overtime lists"
        selectedValue={tab}
        onTabSelect={(_, d) => void navigate({ search: { tab: d.value as Tab } })}
      >
        {canOperations && <Tab value="operations">Operations approval</Tab>}
        {canHr && <Tab value="hr">HR approval</Tab>}
        {canAll && <Tab value="all">All requests</Tab>}
      </TabList>
      {tab === 'operations' && <OperationsQueue />}
      {tab === 'hr' && <HrQueue />}
      {tab === 'all' && <AllRequests />}
      <OvertimeOnBehalfDialog open={raising} onClose={() => setRaising(false)} />
    </Page>
  );
}

function OperationsQueue() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const page = search.page ?? 1;
  const queue = useQuery(hrQueries.overtimeOperations(page));
  return (
    <Section flush>
      <OvertimeTable
        ariaLabel="Overtime waiting for Operations"
        rows={queue.data?.items}
        loading={queue.isLoading}
        error={queue.error}
        onRetry={() => void queue.refetch()}
        stage="Operations"
        emptyTitle="Nothing waiting for Operations"
        emptyDescription="Requests appear here as staff apply for overtime, the oldest day first."
        page={page}
        totalCount={queue.data?.totalCount}
        onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
      />
    </Section>
  );
}

function HrQueue() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const page = search.page ?? 1;
  const queue = useQuery(hrQueries.overtimeHr(page));
  return (
    <Section flush>
      <OvertimeTable
        ariaLabel="Overtime waiting for HR"
        rows={queue.data?.items}
        loading={queue.isLoading}
        error={queue.error}
        onRetry={() => void queue.refetch()}
        stage="Hr"
        emptyTitle="Nothing waiting for HR"
        emptyDescription="Requests Operations has approved wait here for the second approval, the oldest day first."
        page={page}
        totalCount={queue.data?.totalCount}
        onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
      />
    </Section>
  );
}

function AllRequests() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const departments = useDepartments();
  const page = search.page ?? 1;
  const set = (change: Partial<OvertimeSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...change, page: undefined }) });
  const picked: PickedEmployee | null = search.employeeId
    ? { id: search.employeeId, code: '', name: search.employee ?? 'Chosen employee' }
    : null;
  const list = useQuery(
    hrQueries.overtimeAll({
      status: search.status,
      from: search.from,
      to: search.to,
      employeeId: search.employeeId,
      departmentId: search.departmentId,
      page,
    }),
  );
  return (
    <Section flush>
      <FilterPad>
        <FilterBar>
          <Field label="Status">
            <Select
              value={search.status ?? ''}
              onChange={(_, d) => set({ status: (d.value || undefined) as OvertimeStatus | undefined })}
            >
              <option value="">All</option>
              {OVERTIME_STATUSES.map((s) => (
                <option key={s} value={s}>
                  {overtimeStatusLabel[s]}
                </option>
              ))}
            </Select>
          </Field>
          <Field label="From">
            <Input
              type="date"
              value={search.from ?? ''}
              max={search.to}
              onChange={(_, d) => set({ from: d.value || undefined })}
            />
          </Field>
          <Field label="To">
            <Input
              type="date"
              value={search.to ?? ''}
              min={search.from}
              onChange={(_, d) => set({ to: d.value || undefined })}
            />
          </Field>
          <Field label="Department">
            <Select value={search.departmentId ?? ''} onChange={(_, d) => set({ departmentId: d.value || undefined })}>
              <option value="">All</option>
              {toOptions(departments.data).map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </Select>
          </Field>
          <EmployeePicker
            label="Employee"
            value={picked}
            includeSeparated
            hint="Leave empty for everyone."
            onChange={(e) => set({ employeeId: e?.id, employee: e?.name })}
          />
        </FilterBar>
      </FilterPad>
      <OvertimeTable
        ariaLabel="All overtime requests"
        rows={list.data?.items}
        loading={list.isLoading}
        error={list.error}
        onRetry={() => void list.refetch()}
        stage={null}
        showStatus
        emptyTitle="No overtime requests"
        emptyDescription="Nothing matches these filters."
        page={page}
        totalCount={list.data?.totalCount}
        onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
      />
    </Section>
  );
}
