import {
  Badge,
  Button,
  Caption1,
  Field,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  SearchBox,
  Select,
  Text,
} from '@fluentui/react-components';
import { PeopleCommunityRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, formatTime, useRealtimeEvent, useSession } from '@hc360/core';
import { DataTable, FilterBar, KpiCard, Page, PageHeader, Section, StatusBadge, type Column } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useDeferredValue, useMemo } from 'react';
import { toOptions, useDepartments } from '@/lib/lookups';
import { hrQueries, type AttendanceBoardRow, type BoardTerminalDto } from '@/modules/hr/api';
import { boardCounts, boardDetail, filterBoard, liveStatusTone } from '@/modules/hr/attendance';
import { HR_PERMISSIONS as P, LIVE_STATUSES, liveStatusLabel, type LiveStatus } from '@/modules/hr/labels';
import { ATTENDANCE_NAV } from '@/modules/hr/nav';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { SubNav } from '@/modules/hr/shared/SubNav';
import { FilterPad, KpiGrid } from '@/modules/hr/shared/layout';

interface BoardSearch {
  departmentId?: string;
  status?: LiveStatus;
  q?: string;
}

export const Route = createFileRoute('/_app/hr/attendance/today')({
  validateSearch: (s: Record<string, unknown>): BoardSearch => ({
    departmentId: typeof s.departmentId === 'string' && s.departmentId ? s.departmentId : undefined,
    status: LIVE_STATUSES.includes(s.status as LiveStatus) ? (s.status as LiveStatus) : undefined,
    q: typeof s.q === 'string' && s.q ? s.q : undefined,
  }),
  component: () => (
    <RequirePermission permission={P.attendanceManage} what="attendance">
      <AttendanceBoardPage />
    </RequirePermission>
  ),
});

/** The counts shown as cards; the rest are in the status filter. */
const CARDS: LiveStatus[] = ['In', 'Late', 'Expected', 'Absent', 'Left', 'OnLeave'];

function AttendanceBoardPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const queryClient = useQueryClient();
  const departments = useDepartments();
  const facilityId = useSession((s) => s.user?.facilityId);
  const board = useQuery(hrQueries.attendanceBoard(search.departmentId));
  const term = useDeferredValue(search.q ?? '');

  // A terminal sending punches refreshes the board at once; the minute's refetch keeps the times moving (due becomes late).
  useRealtimeEvent(
    facilityId ? `facility:${facilityId}` : null,
    'hr.attendance.punched',
    () => void queryClient.invalidateQueries({ queryKey: ['hr', 'attendance', 'board'] }),
  );

  const rows = board.data?.rows;
  const counts = useMemo(() => boardCounts(rows ?? []), [rows]);
  const shown = useMemo(() => filterBoard(rows ?? [], search.status, term), [rows, search.status, term]);
  const quiet = board.data?.terminals.filter((t) => !t.isOnline) ?? [];

  const set = (patch: Partial<BoardSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch }), replace: true });

  const columns: Column<AttendanceBoardRow>[] = [
    {
      key: 'employee',
      header: 'Employee',
      render: (r) => (
        <span>
          <Text weight="semibold">{r.employeeName}</Text> <Caption1>{r.employeeCode}</Caption1>
          {(r.designationName || r.departmentName) && (
            <>
              <br />
              <Caption1>{[r.designationName, r.departmentName].filter(Boolean).join(' · ')}</Caption1>
            </>
          )}
        </span>
      ),
    },
    {
      key: 'shift',
      header: 'Shift',
      render: (r) =>
        r.shiftCode ? (
          <span>
            <Text>{r.shiftCode}</Text>{' '}
            <Caption1>
              {formatTime(r.shiftStart)} to {formatTime(r.shiftEnd)}
              {board.data && r.date !== board.data.date ? `, from ${formatDateOnly(r.date)}` : ''}
            </Caption1>
            {r.isShiftDetected && (
              <>
                {' '}
                <Badge size="small" appearance="tint" color="informative">
                  from punches
                </Badge>
              </>
            )}
          </span>
        ) : (
          '—'
        ),
    },
    {
      key: 'status',
      header: 'Status',
      width: 150,
      render: (r) => (
        <StatusBadge status={r.status} tone={liveStatusTone(r.status)} label={liveStatusLabel[r.status]} />
      ),
    },
    { key: 'detail', header: 'Since', render: (r) => boardDetail(r) },
    {
      key: 'terminal',
      header: 'Last punch at',
      priority: 'low',
      render: (r) => (r.lastPunch ? (r.lastTerminal ?? 'Corrected time') : '—'),
    },
  ];

  return (
    <Page>
      <PageHeader
        title="Attendance today"
        subtitle={
          board.data
            ? `Where everyone stands, from the terminal punches so far: as of ${formatTime(board.data.asOf)}. Refreshed every minute and as punches come in.`
            : 'Where everyone stands, from the terminal punches so far.'
        }
        icon={<PeopleCommunityRegular />}
      />
      <SubNav items={ATTENDANCE_NAV} ariaLabel="Attendance screens" />
      {quiet.length > 0 && <QuietTerminals terminals={quiet} />}
      <KpiGrid>
        {CARDS.map((status) => (
          <KpiCard
            key={status}
            label={liveStatusLabel[status]}
            value={board.data ? counts[status] : '…'}
            onClick={() => set({ status: search.status === status ? undefined : status })}
            hint={search.status === status ? 'Showing only these (click to clear)' : 'Click to show only these'}
          />
        ))}
      </KpiGrid>
      <Section flush>
        <FilterPad>
          <FilterBar>
            <Field label="Search" style={{ flex: '1 1 240px' }}>
              <SearchBox
                value={search.q ?? ''}
                onChange={(_, d) => set({ q: d.value || undefined })}
                placeholder="Name, employee code, department or shift"
              />
            </Field>
            <Field label="Department">
              <Select
                value={search.departmentId ?? ''}
                onChange={(_, d) => set({ departmentId: d.value || undefined })}
              >
                <option value="">All</option>
                {toOptions(departments.data).map((o) => (
                  <option key={o.value} value={o.value}>
                    {o.label}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Status">
              <Select
                value={search.status ?? ''}
                onChange={(_, d) => set({ status: (d.value || undefined) as LiveStatus | undefined })}
              >
                <option value="">All ({rows?.length ?? 0})</option>
                {LIVE_STATUSES.map((s) => (
                  <option key={s} value={s}>
                    {liveStatusLabel[s]} ({counts[s]})
                  </option>
                ))}
              </Select>
            </Field>
          </FilterBar>
        </FilterPad>
        <DataTable
          ariaLabel="Attendance today"
          rows={board.data ? shown : undefined}
          loading={board.isLoading}
          error={board.error}
          onRetry={() => void board.refetch()}
          getRowId={(r) => r.employeeId}
          onRowClick={(r) =>
            void navigate({
              to: '/hr/attendance/punches',
              search: { employeeId: r.employeeId, from: r.date, to: board.data?.date ?? r.date },
            })
          }
          columns={columns}
          emptyTitle={rows?.length ? 'No one matches' : 'No one to show'}
          emptyDescription={
            rows?.length
              ? 'Clear the search or the status to see everyone.'
              : 'Employees whose attendance is kept (not exempt) and on the rolls today are shown here.'
          }
        />
      </Section>
    </Page>
  );
}

/** Terminals not heard from lately: punches made on them are not on the board until they are reached. */
function QuietTerminals({ terminals }: { terminals: BoardTerminalDto[] }) {
  const navigate = useNavigate();
  const one = terminals.length === 1;
  return (
    <MessageBar intent="warning" layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>
          {one ? 'A terminal is not heard from' : `${terminals.length} terminals are not heard from`}
        </MessageBarTitle>
        {terminals
          .map((t) => `${t.name} (${t.lastHeardAt ? `since ${formatDateTime(t.lastHeardAt)}` : 'never'})`)
          .join(', ')}
        . Punches made on {one ? 'it' : 'them'} are not on this board until {one ? 'it is' : 'they are'} reached.
      </MessageBarBody>
      <MessageBarActions>
        <Button onClick={() => void navigate({ to: '/hr/devices' })}>Check the terminals</Button>
      </MessageBarActions>
    </MessageBar>
  );
}
