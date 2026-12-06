import {
  Button,
  Caption1,
  Field,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  SearchBox,
  Select,
  Spinner,
  Text,
  useRestoreFocusTarget,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, FingerprintRegular, PersonLinkRegular } from '@fluentui/react-icons';
import { formatRelative, formatTime } from '@hc360/core';
import { DataTable, FilterBar, KpiCard, Page, PageHeader, Section, StatusBadge, type Column } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, Link, useNavigate } from '@tanstack/react-router';
import { useDeferredValue, useMemo, useState } from 'react';
import { useDepartments } from '@/lib/lookups';
import { usePermission } from '@/lib/permissions';
import {
  hrQueries,
  type BiometricDeviceDto,
  type NotEnrolledEmployeeDto,
  type TerminalUserDto,
} from '@/modules/hr/api';
import { AssignPinDialog } from '@/modules/hr/AssignPinDialog';
import { employeeStatusLabel, HR_PERMISSIONS as P } from '@/modules/hr/labels';
import { Detail, DetailGrid } from '@/modules/hr/shared/DetailGrid';
import { FilterPad, KpiGrid } from '@/modules/hr/shared/layout';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import {
  aboutText,
  connectionText,
  enrolHint,
  filterRoll,
  memoryWarnings,
  ROLL_FILTERS,
  rollCounts,
  terminalStatus,
  terminalUserStatus,
  usageText,
  type RollFilter,
} from '@/modules/hr/terminals';

// One attendance terminal (INT-BIO): what it holds and how full its memory is, the people enrolled on it with the
// employee each number belongs to, and the staff who cannot punch on it.

export const Route = createFileRoute('/_app/hr/devices/$deviceId')({
  component: () => (
    <RequirePermission permission={P.attendanceManage} what="attendance terminals">
      <TerminalPage />
    </RequirePermission>
  ),
});

function TerminalPage() {
  const { deviceId } = Route.useParams();
  const navigate = useNavigate();
  const devices = useQuery(hrQueries.devices());
  const device = devices.data?.find((d) => d.id === deviceId);
  const terminals = { label: 'Attendance terminals', onClick: () => void navigate({ to: '/hr/devices' }) };

  if (!device) {
    return (
      <Page maxWidth={1300}>
        <PageHeader title="Attendance terminal" icon={<FingerprintRegular />} breadcrumbs={[terminals]} />
        {devices.isLoading ? (
          <Spinner label="Loading the terminal…" />
        ) : (
          <MessageBar intent={devices.error ? 'error' : 'warning'} layout="multiline">
            <MessageBarBody>
              {devices.error
                ? 'The terminals could not be loaded.'
                : 'This terminal is not registered here: it may have been removed, or belong to another facility.'}
            </MessageBarBody>
            {devices.error && (
              <MessageBarActions>
                <Button onClick={() => void devices.refetch()}>Try again</Button>
              </MessageBarActions>
            )}
          </MessageBar>
        )}
      </Page>
    );
  }

  return (
    <Page maxWidth={1300}>
      <PageHeader
        title={device.name}
        subtitle={`${device.location ?? 'Location not recorded'}. Who is enrolled on the terminal, who cannot punch on it, and how full its memory is.`}
        icon={<FingerprintRegular />}
        breadcrumbs={[terminals, { label: device.name }]}
      />
      <AboutTerminal device={device} />
      {device.connection === 'Pull' ? (
        <TerminalPeople device={device} />
      ) : (
        <MessageBar intent="info" layout="multiline">
          <MessageBarBody>
            This terminal sends its punches, so HealthCare360 does not connect to it and cannot list the people enrolled
            on it or what it holds. Check them on the terminal itself.
          </MessageBarBody>
        </MessageBar>
      )}
    </Page>
  );
}

/** What the terminal is and holds, as it said when last read, and a warning when its memory is nearly full. */
function AboutTerminal({ device }: { device: BiometricDeviceDto }) {
  const status = terminalStatus(device);
  const memory = memoryWarnings(device);
  const pull = device.connection === 'Pull';
  return (
    <Section
      title="The terminal"
      description={
        device.infoReadAt
          ? `As it said when last read, ${formatRelative(device.infoReadAt)}.`
          : pull
            ? 'It says what it holds each time it is read.'
            : undefined
      }
    >
      {memory.length > 0 && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{memory.join('; ')}</MessageBarTitle>
            When its memory is full the terminal stops taking punches or writes over the oldest. HealthCare360 keeps
            every punch it has read: right after a read, ask the IT team to clear the old attendance records on the
            terminal (its data management menu).
          </MessageBarBody>
        </MessageBar>
      )}
      <DetailGrid minColumnWidth={220}>
        <Detail label="Status">
          <StatusBadge status={status.label} tone={status.tone} label={status.label} />
          {status.detail && <Caption1 block>{status.detail}</Caption1>}
        </Detail>
        <Detail label="Serial number" mono>
          {device.serialNumber}
        </Detail>
        <Detail label="Model and firmware">{aboutText(device) ?? device.model}</Detail>
        <Detail label="Connection">{connectionText(device)}</Detail>
        {pull && (
          <>
            <Detail label="Punches held">{usageText(device.recordCount, device.recordCapacity)}</Detail>
            <Detail label="People enrolled">{usageText(device.userCount, device.userCapacity)}</Detail>
            <Detail label="Fingerprints">{usageText(device.fingerprintCount, device.fingerprintCapacity)}</Detail>
            {device.faceCount !== null && (
              <Detail label="Faces">{usageText(device.faceCount, device.faceCapacity)}</Detail>
            )}
          </>
        )}
      </DetailGrid>
    </Section>
  );
}

/** The people enrolled on a terminal HC360 reads, read from it when the screen opens, and the staff not on it. */
function TerminalPeople({ device }: { device: BiometricDeviceDto }) {
  const navigate = useNavigate();
  const departments = useDepartments();
  const canManage = usePermission(P.employeesManage);
  const canRead = usePermission(P.employeesRead);
  // Closing the dialog returns focus to the row's button.
  const restoreFocusTarget = useRestoreFocusTarget();
  const roll = useQuery({ ...hrQueries.terminalUsers(device.id), enabled: device.isActive });
  const [filter, setFilter] = useState<RollFilter | undefined>();
  const [search, setSearch] = useState('');
  const term = useDeferredValue(search);
  const [assigning, setAssigning] = useState<TerminalUserDto | null>(null);

  const read = roll.data?.success ? roll.data : undefined;
  const users = read?.users;
  const counts = useMemo(() => rollCounts(users ?? []), [users]);
  const shown = useMemo(() => filterRoll(users ?? [], filter, term), [users, filter, term]);
  const departmentName = device.departmentId
    ? (departments.data?.find((d) => d.id === device.departmentId)?.name ?? 'its department')
    : null;
  const toggle = (value: RollFilter) => setFilter((current) => (current === value ? undefined : value));

  if (!device.isActive) {
    return (
      <MessageBar intent="info" layout="multiline">
        <MessageBarBody>
          The terminal is switched off in HealthCare360, so it is not read. Switch it on (Edit, on the terminals screen)
          to see who is enrolled on it.
        </MessageBarBody>
      </MessageBar>
    );
  }

  const columns: Column<TerminalUserDto>[] = [
    { key: 'pin', header: 'Number', width: 110, render: (u) => <Text font="monospace">{u.pin}</Text> },
    {
      key: 'name',
      header: 'Name on the terminal',
      render: (u) => (
        <span>
          {u.name ?? '—'}
          {u.isAdministrator && <Caption1 block>Administrator of the terminal</Caption1>}
        </span>
      ),
    },
    {
      key: 'employee',
      header: 'Employee',
      render: (u) =>
        u.employeeId ? (
          <span>
            {canRead ? (
              <Link to="/hr/employees/$employeeId" params={{ employeeId: u.employeeId }}>
                {u.employeeName}
              </Link>
            ) : (
              <Text>{u.employeeName}</Text>
            )}{' '}
            <Caption1>{u.employeeCode}</Caption1>
            {u.employeeStatus && u.employeeStatus !== 'Active' && u.employeeStatus !== 'Separated' && (
              <Caption1 block>{employeeStatusLabel[u.employeeStatus]}</Caption1>
            )}
          </span>
        ) : (
          '—'
        ),
    },
    {
      key: 'status',
      header: 'Status',
      render: (u) => {
        const status = terminalUserStatus(u);
        return (
          <span>
            <StatusBadge status={status.label} tone={status.tone} label={status.label} />
            {status.detail && <Caption1 block>{status.detail}</Caption1>}
          </span>
        );
      },
    },
  ];

  return (
    <>
      <KpiGrid>
        <KpiCard label="On the terminal" value={users ? users.length : '…'} hint="People enrolled on it" />
        <KpiCard
          label="Not linked"
          value={users ? counts.unlinked : '…'}
          onClick={() => toggle('unlinked')}
          hint={filter === 'unlinked' ? 'Showing only these (click to clear)' : 'Numbers no employee has'}
        />
        <KpiCard
          label="Have left"
          value={users ? counts.left : '…'}
          onClick={() => toggle('left')}
          hint={filter === 'left' ? 'Showing only these (click to clear)' : 'Can still punch: remove them'}
        />
        <KpiCard
          label="Cannot punch here"
          value={read ? read.notEnrolled.length : '…'}
          hint="Staff not enrolled on it"
        />
      </KpiGrid>
      <Section
        flush
        title="People enrolled on the terminal"
        description={
          read
            ? `Read from the terminal at ${formatTime(read.readAt)}. Only their numbers, names and roles are read; fingerprints and faces stay on the terminal.`
            : 'Read from the terminal when this screen opens. Only their numbers, names and roles are read; fingerprints and faces stay on the terminal.'
        }
        actions={
          <Button
            icon={<ArrowClockwiseRegular />}
            disabled={roll.isFetching}
            // Keeps focus while the terminal is read again (a disabled button drops it).
            disabledFocusable={roll.isFetching}
            onClick={() => !roll.isFetching && void roll.refetch()}
          >
            Read again
          </Button>
        }
      >
        {roll.data && !roll.data.success && (
          <FilterPad>
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>The terminal could not be read</MessageBarTitle>
                {roll.data.error}
              </MessageBarBody>
            </MessageBar>
          </FilterPad>
        )}
        {roll.isFetching && (
          <FilterPad>
            <Spinner
              size="tiny"
              labelPosition="after"
              label="Reading the people enrolled on the terminal… a terminal with many people takes a few seconds."
            />
          </FilterPad>
        )}
        {users && (
          <FilterPad>
            <FilterBar>
              <Field label="Search" style={{ flex: '1 1 240px' }}>
                <SearchBox
                  value={search}
                  onChange={(_, d) => setSearch(d.value)}
                  placeholder="Number, name on the terminal, employee or code"
                />
              </Field>
              <Field label="Show">
                <Select
                  value={filter ?? ''}
                  onChange={(_, d) => setFilter((d.value || undefined) as RollFilter | undefined)}
                >
                  <option value="">Everyone ({users.length})</option>
                  {ROLL_FILTERS.map((f) => (
                    <option key={f.value} value={f.value}>
                      {f.label} ({counts[f.value]})
                    </option>
                  ))}
                </Select>
              </Field>
            </FilterBar>
          </FilterPad>
        )}
        <DataTable
          ariaLabel="People on the terminal"
          rows={roll.data ? shown : undefined}
          loading={roll.isLoading}
          error={roll.error}
          onRetry={() => void roll.refetch()}
          getRowId={(u) => u.pin}
          columns={columns}
          rowActions={(u) =>
            !u.employeeId && canManage && canRead ? (
              <Button size="small" icon={<PersonLinkRegular />} onClick={() => setAssigning(u)} {...restoreFocusTarget}>
                Assign to employee
              </Button>
            ) : null
          }
          emptyTitle={users?.length ? 'No one matches' : 'No one to show'}
          emptyDescription={
            users?.length
              ? 'Clear the search or choose Everyone to see all the people on the terminal.'
              : read
                ? 'No one is enrolled on the terminal yet.'
                : 'The people on the terminal are shown once it is read.'
          }
          size="small"
        />
      </Section>
      {read && (
        <NotEnrolled
          employees={read.notEnrolled}
          departmentName={departmentName}
          onOpen={
            canRead
              ? (e) => void navigate({ to: '/hr/employees/$employeeId', params: { employeeId: e.employeeId } })
              : undefined
          }
        />
      )}
      {assigning && (
        <AssignPinDialog
          pin={assigning.pin}
          punchCount={assigning.unmatchedPunches}
          nameOnTerminal={assigning.name}
          onClose={() => setAssigning(null)}
        />
      )}
    </>
  );
}

/** Staff whose attendance is kept but who are not enrolled on the terminal, and what to do so they can punch. */
function NotEnrolled({
  employees,
  departmentName,
  onOpen,
}: {
  employees: NotEnrolledEmployeeDto[];
  departmentName: string | null;
  onOpen?: (employee: NotEnrolledEmployeeDto) => void;
}) {
  return (
    <Section
      flush
      title="Staff who cannot punch here"
      description={
        departmentName
          ? `Staff of ${departmentName} whose attendance is kept and who are not enrolled on this terminal.`
          : 'Staff whose attendance is kept and who are not enrolled on this terminal. Those who punch on another terminal need nothing done.'
      }
    >
      <DataTable
        ariaLabel="Staff not on the terminal"
        rows={employees}
        getRowId={(e) => e.employeeId}
        onRowClick={onOpen}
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
          {
            key: 'pin',
            header: 'Terminal number',
            width: 150,
            render: (e) => (e.pin ? <Text font="monospace">{e.pin}</Text> : 'None yet'),
          },
          { key: 'todo', header: 'To do', render: (e) => enrolHint(e) },
        ]}
        emptyTitle="Everyone can punch here"
        emptyDescription="Every member of staff whose attendance is kept is enrolled on this terminal."
        size="small"
      />
    </Section>
  );
}
