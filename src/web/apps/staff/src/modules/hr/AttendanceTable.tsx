import { Badge, Button, Caption1, Text, Tooltip } from '@fluentui/react-components';
import { EditRegular, LockClosedRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatTime } from '@hc360/core';
import { DataTable, StatusBadge, type Column } from '@hc360/ui';
import type { ReactNode } from 'react';
import type { AttendanceDayDto } from './api';
import {
  attendanceFlagTone,
  attendanceTone,
  canRegularise,
  formatShortfall,
  parseAttendanceFlags,
  SHORTFALL_NOT_KNOWN_HINT,
} from './attendance';
import { attendanceFlagLabel, attendanceStatusLabel } from './labels';
import { dayHeader, formatMinutes } from './shared/dates';

export function FlagBadges({ flags }: { flags: string }) {
  const parsed = parseAttendanceFlags(flags);
  if (parsed.length === 0) {
    return null;
  }
  return (
    <span style={{ display: 'inline-flex', gap: 4, flexWrap: 'wrap' }}>
      {parsed.map((flag) => (
        <Badge key={flag} size="small" appearance="tint" color={attendanceFlagTone(flag)}>
          {attendanceFlagLabel[flag]}
        </Badge>
      ))}
    </span>
  );
}

/**
 * Computed attendance days: in/out, worked time, late/early/overtime, status and flags. `showEmployee` for the daily
 * sheet; `onCorrect` adds a "Correct" action on days a regularisation can fix.
 */
export function AttendanceTable({
  rows,
  loading,
  error,
  onRetry,
  showEmployee,
  showDate = true,
  onCorrect,
  onRowClick,
  footer,
  page,
  pageSize,
  totalCount,
  onPageChange,
  emptyTitle = 'No attendance computed',
  emptyDescription = 'Attendance is computed every night for the previous two days. Use "Compute" for today or older days.',
}: {
  rows: AttendanceDayDto[] | undefined;
  loading: boolean;
  error: unknown;
  onRetry: () => void;
  showEmployee?: boolean;
  showDate?: boolean;
  onCorrect?: (day: AttendanceDayDto) => void;
  onRowClick?: (day: AttendanceDayDto) => void;
  footer?: ReactNode;
  page?: number;
  pageSize?: number;
  totalCount?: number;
  onPageChange?: (page: number) => void;
  emptyTitle?: string;
  emptyDescription?: string;
}) {
  const columns: Column<AttendanceDayDto>[] = [];
  if (showDate) {
    columns.push({
      key: 'date',
      header: 'Date',
      width: 130,
      render: (d) => {
        const head = dayHeader(d.date);
        return (
          <span>
            {formatDateOnly(d.date)} <Caption1>{head.weekday}</Caption1>
          </span>
        );
      },
    });
  }
  if (showEmployee) {
    columns.push({
      key: 'employee',
      header: 'Employee',
      render: (d) => (
        <span>
          <Text weight="semibold">{d.employeeName}</Text> <Caption1>{d.employeeCode}</Caption1>
        </span>
      ),
    });
  }
  // Twelve columns needed some 1,270 px, and at a 1280 px window (a box of about 970 px) the pinned Status and "Correct"
  // covered "OT-In to OT-Out", with Short and Notes out of view (PC check of 21 Dec 2026, 1280 px window). The out time
  // now sits under the in time, the short hours under the time worked, and the OT-In to OT-Out time under the overtime:
  // nine columns, about 880 px.
  columns.push(
    { key: 'shift', header: 'Shift', width: 70, render: (d) => d.shiftCode ?? '—' },
    {
      key: 'inOut',
      header: 'In / out',
      width: 80,
      render: (d) => (
        <span>
          {formatTime(d.firstIn)}
          <Caption1 block>{formatTime(d.lastOut)}</Caption1>
        </span>
      ),
    },
    {
      key: 'worked',
      header: 'Worked',
      // "Short 2 h 15 min" under the time worked.
      width: 110,
      render: (d) => (
        <span>
          {formatMinutes(d.workedMinutes)}
          {d.shortfallMinutes === null ? (
            <span style={{ display: 'block' }}>
              <Caption1>Short </Caption1>
              <Tooltip content={SHORTFALL_NOT_KNOWN_HINT} relationship="description">
                <Badge appearance="outline" color="warning" size="small" tabIndex={0}>
                  {formatShortfall(null)}
                </Badge>
              </Tooltip>
            </span>
          ) : d.shortfallMinutes > 0 ? (
            <Caption1 block>Short {formatShortfall(d.shortfallMinutes)}</Caption1>
          ) : null}
        </span>
      ),
    },
    {
      key: 'late',
      header: 'Late / early',
      priority: 'low',
      render: (d) =>
        [
          d.lateMinutes ? `${formatMinutes(d.lateMinutes)} late` : '',
          d.earlyExitMinutes ? `${formatMinutes(d.earlyExitMinutes)} early` : '',
        ]
          .filter(Boolean)
          .join(' · ') || '—',
    },
    {
      key: 'ot',
      header: 'Overtime',
      priority: 'low',
      render: (d) => (
        <span>
          {formatMinutes(d.overtimeMinutes)}
          {d.overtimeWindowMinutes > 0 && (
            <Caption1 block>OT-In to OT-Out {formatMinutes(d.overtimeWindowMinutes)}</Caption1>
          )}
        </span>
      ),
    },
    {
      key: 'status',
      header: 'Status',
      render: (d) => (
        <span style={{ display: 'inline-flex', gap: 4, alignItems: 'center' }}>
          <StatusBadge status={d.status} tone={attendanceTone(d.status)} label={attendanceStatusLabel[d.status]} />
          {d.isLocked && (
            <Tooltip content="Locked: payroll for this month is closed" relationship="label">
              <LockClosedRegular />
            </Tooltip>
          )}
        </span>
      ),
    },
    { key: 'flags', header: 'Notes', priority: 'low', render: (d) => <FlagBadges flags={d.flags} /> },
  );

  return (
    <>
      <DataTable
        ariaLabel="Attendance"
        rows={rows}
        loading={loading}
        error={error}
        onRetry={onRetry}
        getRowId={(d) => d.id}
        onRowClick={onRowClick}
        columns={columns}
        rowActions={
          onCorrect
            ? (d) =>
                canRegularise(d) ? (
                  <Tooltip content="Request a correction for this day" relationship="label">
                    <Button size="small" appearance="subtle" icon={<EditRegular />} onClick={() => onCorrect(d)}>
                      Correct
                    </Button>
                  </Tooltip>
                ) : null
            : undefined
        }
        emptyTitle={emptyTitle}
        emptyDescription={emptyDescription}
        page={page}
        pageSize={pageSize}
        totalCount={totalCount}
        onPageChange={onPageChange}
        size="small"
      />
      {footer}
    </>
  );
}
