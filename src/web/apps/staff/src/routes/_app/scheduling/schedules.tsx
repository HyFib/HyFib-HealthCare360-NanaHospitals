import {
  Badge,
  Button,
  Caption1,
  Field,
  makeStyles,
  mergeClasses,
  Select,
  Switch,
  Text,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, CalendarCancelRegular, EditRegular, PeopleRegular, VideoRegular } from '@fluentui/react-icons';
import {
  DataTable,
  EmptyState,
  ErrorState,
  FilterBar,
  LoadingState,
  Page,
  PageHeader,
  Section,
  StatusBadge,
} from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useMemo, useState } from 'react';
import { toOptions, useDepartments, usePractitioners } from '@/lib/lookups';
import { usePermission } from '@/lib/permissions';
import { AffectedAppointmentsDialog } from '@/modules/scheduling/AffectedAppointmentsDialog';
import {
  schedulingQueries,
  WEEKDAYS,
  type AffectedAppointment,
  type ScheduleDto,
  type ScheduleExceptionDto,
  type ScheduleExceptionType,
  type ScheduleSaved,
  type StrandedSession,
} from '@/modules/scheduling/api';
import { addDays, formatClock, formatDayMedium } from '@/modules/scheduling/dates';
import { ExceptionDrawer } from '@/modules/scheduling/ExceptionDrawer';
import { exceptionTypeText, weekdayShort } from '@/modules/scheduling/labels';
import { ScheduleDrawer } from '@/modules/scheduling/ScheduleDrawer';
import { sortSessions, strandedSessionCounts, strandedSessionText } from '@/modules/scheduling/scheduleRules';
import { useToday } from '@/modules/scheduling/useNow';

interface SchedulesSearch {
  departmentId?: string;
  practitionerId?: string;
  inactive?: boolean;
}

export const Route = createFileRoute('/_app/scheduling/schedules')({
  validateSearch: (s: Record<string, unknown>): SchedulesSearch => ({
    departmentId: typeof s.departmentId === 'string' && s.departmentId ? s.departmentId : undefined,
    practitionerId: typeof s.practitionerId === 'string' && s.practitionerId ? s.practitionerId : undefined,
    inactive: s.inactive === true || s.inactive === 'true' ? true : undefined,
  }),
  component: SchedulesPage,
});

const useStyles = makeStyles({
  doctors: { display: 'flex', flexDirection: 'column', gap: '16px' },
  week: {
    display: 'grid',
    gridTemplateColumns: 'repeat(7, minmax(0, 1fr))',
    gap: '6px',
    // Seven days side by side only where each day gets room for a session's times and its "Video too" badge: at a
    // 1024x768 window they were squeezed to 95 px and wrapped over each other (Monikasri, 19 Dec 2026).
    '@media (max-width: 1279px)': { gridTemplateColumns: 'repeat(auto-fill, minmax(140px, 1fr))' },
  },
  day: { display: 'flex', flexDirection: 'column', gap: '4px', minWidth: 0 },
  dayName: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    fontWeight: tokens.fontWeightSemibold,
  },
  session: {
    position: 'relative',
    display: 'flex',
    alignItems: 'flex-start',
    gap: '2px',
    // 10 px below, not 6: the bookings button (24 px) fits in the last line's height (14 px) and this padding, clear of
    // the line above.
    padding: '6px 8px 10px',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderLeft: `3px solid ${tokens.colorBrandStroke1}`,
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase200,
    minWidth: 0,
  },
  sessionHover: { ':hover': { backgroundColor: tokens.colorNeutralBackground2Hover } },
  // The session's details: the button that opens it for editing, or plain text for staff who may not change it.
  sessionBody: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    flexGrow: 1,
    minWidth: 0,
    padding: 0,
    margin: 0,
    border: 'none',
    backgroundColor: 'transparent',
    color: 'inherit',
    textAlign: 'start',
    fontFamily: 'inherit',
    fontSize: tokens.fontSizeBase200,
  },
  sessionButton: {
    cursor: 'pointer',
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
  // The bookings button sits over the card's bottom corner, not in the text's column: beside the text it took 28 px of a
  // card that is 99 px wide, and the time and the room wrapped (visual regression test of 4 December 2026, regression 3).
  sessionAction: { position: 'absolute', insetInlineEnd: '4px', insetBlockEnd: 0 },
  // The card's last line, whichever it is, ends with a blank as wide as the part of the button inside the text's column.
  // The blank goes to a line of its own only when the last line has no room left, so the button never covers text: on a
  // card without badges the room ran 6 px under it at 1366 and 1536 px.
  clearCorner: { '& > :last-child::after': { content: '""', display: 'inline-block', width: '22px' } },
  inactive: { opacity: 0.55, borderLeft: `3px solid ${tokens.colorNeutralStroke1}` },
  empty: { color: tokens.colorNeutralForeground4, fontSize: tokens.fontSizeBase200 },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** Doctors' weekly OPD sessions and their leave, blocked time and extra sessions (PMS-01). */
function SchedulesPage() {
  const styles = useStyles();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const canManage = usePermission('scheduling.schedules.manage');
  // The bookings a change strands are the front office's to move or cancel, until every one is.
  const canManageBookings = usePermission('scheduling.appointments.manage');
  // A leave's or a session's bookings: the front office moves them, and those who change the schedules see them too.
  const canSeeSessionBookings = canManage || canManageBookings;
  const today = useToday();
  const departments = useDepartments('Clinical');
  const doctors = usePractitioners(search.departmentId ?? null);
  const [editing, setEditing] = useState<{
    schedule: ScheduleDto | null;
    defaults?: { practitionerId?: string; departmentId?: string };
  } | null>(null);
  const [editingException, setEditingException] = useState<{
    exception: ScheduleExceptionDto | null;
    defaults?: { practitionerId?: string };
  } | null>(null);
  // The bookings a change strands, and the leave, block, session or doctor's extra sessions whose list the front office then
  // works through (a leave's patients are told on the save, a session change's ten minutes after it; any not reached can be
  // told in one action).
  const [affected, setAffected] = useState<{
    list: AffectedAppointment[];
    exceptionId: string | null;
    scheduleId?: string | null;
    extraSessionsOf?: string | null;
    toTell?: number;
    tellAt?: string | null;
  } | null>(null);

  const schedules = useQuery(
    schedulingQueries.schedules({
      departmentId: search.departmentId,
      practitionerId: search.practitionerId,
      activeOnly: search.inactive ? false : undefined,
    }),
  );
  const exceptions = useQuery(
    schedulingQueries.exceptions({
      practitionerId: search.practitionerId ?? null,
      from: today,
      to: addDays(today, 90),
    }),
  );
  // Sessions changed or deleted whose bookings no session covers now: a deleted session's list is reached only from here.
  const strandedSessions = useQuery({ ...schedulingQueries.strandedSessions(), enabled: canSeeSessionBookings });

  const byDoctor = useMemo(() => {
    const groups = new Map<string, { name: string; departments: Set<string>; sessions: ScheduleDto[] }>();
    for (const s of schedules.data ?? []) {
      const group = groups.get(s.practitionerId) ?? {
        name: s.practitionerName,
        departments: new Set<string>(),
        sessions: [],
      };
      if (s.departmentName) {
        group.departments.add(s.departmentName);
      }
      group.sessions.push(s);
      groups.set(s.practitionerId, group);
    }
    return [...groups.entries()]
      .map(([id, g]) => ({ id, ...g, sessions: sortSessions(g.sessions) }))
      .sort((a, b) => a.name.localeCompare(b.name));
  }, [schedules.data]);

  // A department filter narrows exceptions to its doctors (exceptions are stored per doctor, not per department).
  const doctorIds = useMemo(
    () => (search.departmentId ? new Set((doctors.data ?? []).map((d) => d.id)) : null),
    [search.departmentId, doctors.data],
  );
  const visibleExceptions = (exceptions.data ?? []).filter((e) => !doctorIds || doctorIds.has(e.practitionerId));
  const visibleStrandedSessions = (strandedSessions.data ?? []).filter(
    (s) =>
      (!search.practitionerId || s.practitionerId === search.practitionerId) &&
      (!doctorIds || doctorIds.has(s.practitionerId)),
  );
  const openSessionBookings = (scheduleId: string) => setAffected({ list: [], exceptionId: null, scheduleId });
  // A row of the sessions with bookings to move: a weekly session's list, or the doctor's extra sessions'.
  const openStrandedBookings = (s: StrandedSession) =>
    s.scheduleId
      ? openSessionBookings(s.scheduleId)
      : setAffected({ list: [], exceptionId: null, extraSessionsOf: s.practitionerId });

  const set = (patch: Partial<SchedulesSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch }), replace: true });
  // A leave or block saved opens its list, its patients told at once; any other change shows what it strands as the save
  // returned it (bookings of several sessions, perhaps), and when their patients are to be told.
  const saved = (result: ScheduleSaved | null, savedLeave = false) => {
    if (result && result.affectedAppointments.length > 0) {
      setAffected({
        list: result.affectedAppointments,
        exceptionId: savedLeave ? result.id : null,
        toTell: result.patientsToTell,
        tellAt: result.tellAt,
      });
    }
  };

  return (
    <Page>
      <PageHeader
        title="Doctor schedules"
        subtitle="Weekly OPD sessions, leave, blocked time and extra sessions. Slots for booking come from here."
        breadcrumbs={[
          { label: 'Appointments', onClick: () => void navigate({ to: '/scheduling' }) },
          { label: 'Doctor schedules' },
        ]}
        actions={
          canManage && (
            <>
              <Button
                icon={<CalendarCancelRegular />}
                onClick={() =>
                  setEditingException({ exception: null, defaults: { practitionerId: search.practitionerId } })
                }
              >
                Add leave or block
              </Button>
              <Button
                appearance="primary"
                icon={<AddRegular />}
                onClick={() =>
                  setEditing({
                    schedule: null,
                    defaults: { practitionerId: search.practitionerId, departmentId: search.departmentId },
                  })
                }
              >
                Add session
              </Button>
            </>
          )
        }
      />

      <Section>
        <FilterBar>
          <Field label="Department">
            <Select
              value={search.departmentId ?? ''}
              onChange={(_, d) => set({ departmentId: d.value || undefined, practitionerId: undefined })}
            >
              <option value="">All departments</option>
              {toOptions(departments.data).map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </Select>
          </Field>
          <Field label="Doctor">
            <Select
              value={search.practitionerId ?? ''}
              onChange={(_, d) => set({ practitionerId: d.value || undefined })}
            >
              <option value="">All doctors</option>
              {toOptions(doctors.data).map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </Select>
          </Field>
          <Switch
            checked={Boolean(search.inactive)}
            onChange={(_, d) => set({ inactive: d.checked || undefined })}
            label="Show inactive sessions"
          />
        </FilterBar>
      </Section>

      <Section
        title="Weekly sessions"
        description="Click a session to change it. Changes never move booked patients; they are listed for the desk."
      >
        {schedules.isLoading ? (
          <LoadingState />
        ) : schedules.error ? (
          <ErrorState error={schedules.error} onRetry={() => void schedules.refetch()} />
        ) : byDoctor.length === 0 ? (
          <EmptyState
            title="No sessions set up"
            description={
              canManage
                ? "Add each doctor's OPD sessions so patients can be booked."
                : "Ask an administrator to set up the doctors' OPD sessions."
            }
            action={
              canManage ? (
                <Button
                  appearance="primary"
                  icon={<AddRegular />}
                  onClick={() =>
                    setEditing({
                      schedule: null,
                      defaults: { departmentId: search.departmentId, practitionerId: search.practitionerId },
                    })
                  }
                >
                  Add session
                </Button>
              ) : undefined
            }
          />
        ) : (
          <div className={styles.doctors}>
            {byDoctor.map((doctor) => (
              <div key={doctor.id}>
                <div style={{ display: 'flex', alignItems: 'baseline', gap: 8, flexWrap: 'wrap', marginBottom: 6 }}>
                  <Text weight="semibold">{doctor.name}</Text>
                  <Caption1 className={styles.muted}>{[...doctor.departments].join(', ')}</Caption1>
                  {canManage && (
                    <Button
                      size="small"
                      appearance="transparent"
                      icon={<AddRegular />}
                      onClick={() =>
                        setEditing({
                          schedule: null,
                          defaults: { practitionerId: doctor.id, departmentId: doctor.sessions[0]?.departmentId },
                        })
                      }
                    >
                      Add session
                    </Button>
                  )}
                </div>
                <div className={styles.week}>
                  {WEEKDAYS.map((day) => {
                    const sessions = doctor.sessions.filter((s) => s.weekday === day);
                    return (
                      <div key={day} className={styles.day}>
                        <span className={styles.dayName}>{weekdayShort[day]}</span>
                        {sessions.length === 0 ? (
                          <span className={styles.empty}>—</span>
                        ) : (
                          sessions.map((s) => {
                            // The badge line is drawn only when it has something to show: an empty one would be the
                            // card's last line, and the room above it would run under the bookings button.
                            const hasBadges =
                              s.mode !== 'InPerson' || !s.isActive || !!s.effectiveTo || s.effectiveFrom > today;
                            const content = (
                              <>
                                <Text weight="semibold" size={200}>
                                  {formatClock(s.startTime)} – {formatClock(s.endTime)}
                                </Text>
                                <span>
                                  {s.slotsPerSession} × {s.slotMinutes} min
                                  {s.capacityPerSlot > 1 ? ` · ${s.capacityPerSlot}/slot` : ''}
                                  {s.room ? ` · ${s.room}` : ''}
                                </span>
                                {hasBadges && (
                                  <span>
                                    {s.mode !== 'InPerson' && (
                                      <Badge size="small" appearance="tint" color="brand" icon={<VideoRegular />}>
                                        {s.mode === 'Both' ? 'Video too' : 'Video only'}
                                      </Badge>
                                    )}
                                    {!s.isActive && (
                                      <Badge size="small" appearance="tint">
                                        Inactive
                                      </Badge>
                                    )}
                                    {s.effectiveTo && (
                                      <Caption1 className={styles.muted}>
                                        {' '}
                                        until {formatDayMedium(s.effectiveTo)}
                                      </Caption1>
                                    )}
                                    {s.effectiveFrom > today && (
                                      <Caption1 className={styles.muted}>
                                        {' '}
                                        from {formatDayMedium(s.effectiveFrom)}
                                      </Caption1>
                                    )}
                                  </span>
                                )}
                              </>
                            );
                            const label = `${s.practitionerName}, ${s.weekday} ${formatClock(s.startTime)} to ${formatClock(s.endTime)}`;
                            return (
                              <div
                                key={s.id}
                                className={mergeClasses(
                                  styles.session,
                                  canManage && styles.sessionHover,
                                  !s.isActive && styles.inactive,
                                )}
                              >
                                {canManage ? (
                                  <button
                                    type="button"
                                    className={mergeClasses(
                                      styles.sessionBody,
                                      styles.sessionButton,
                                      canSeeSessionBookings && styles.clearCorner,
                                    )}
                                    onClick={() => setEditing({ schedule: s })}
                                    aria-label={`${label}. Edit.`}
                                  >
                                    {content}
                                  </button>
                                ) : (
                                  <div
                                    className={mergeClasses(
                                      styles.sessionBody,
                                      canSeeSessionBookings && styles.clearCorner,
                                    )}
                                  >
                                    {content}
                                  </div>
                                )}
                                {canSeeSessionBookings && (
                                  <Button
                                    size="small"
                                    appearance="subtle"
                                    className={styles.sessionAction}
                                    icon={<PeopleRegular />}
                                    title="Bookings the session takes away"
                                    aria-label={`Bookings the session ${label} takes away`}
                                    onClick={() => openSessionBookings(s.id)}
                                  />
                                )}
                              </div>
                            );
                          })
                        )}
                      </div>
                    );
                  })}
                </div>
              </div>
            ))}
          </div>
        )}
      </Section>

      {canSeeSessionBookings && visibleStrandedSessions.length > 0 && (
        <Section
          title="Sessions changed or deleted with bookings to move"
          description="No session of the doctor covers these bookings any more: a weekly session changed or deleted, or an extra session withdrawn or cut. Their patients are told ten minutes after the change; move or cancel each booking from its list."
          flush
        >
          <DataTable
            ariaLabel="Sessions changed or deleted with bookings to move"
            rows={visibleStrandedSessions}
            getRowId={(s) => s.scheduleId ?? `extra-${s.practitionerId}`}
            onRowClick={openStrandedBookings}
            columns={[
              { key: 'doctor', header: 'Doctor', render: (s) => s.practitionerName },
              {
                key: 'session',
                header: 'Session',
                width: 180,
                render: (s) => strandedSessionText(s),
              },
              {
                key: 'what',
                header: 'What happened',
                width: 140,
                render: (s) => <StrandedSessionBadge session={s} />,
              },
              {
                key: 'bookings',
                header: 'Bookings',
                render: (s) => strandedSessionCounts(s),
              },
            ]}
            rowActions={(s) => (
              <Button
                size="small"
                appearance="subtle"
                icon={<PeopleRegular />}
                aria-label={
                  s.scheduleId
                    ? `Bookings the ${s.deleted ? 'deleted' : 'changed'} session of ${s.practitionerName}, ${s.weekday} ${formatClock(s.startTime)} to ${formatClock(s.endTime)}, takes away`
                    : `Bookings the extra sessions of ${s.practitionerName}, withdrawn or cut, took away`
                }
                onClick={() => openStrandedBookings(s)}
              />
            )}
            emptyTitle="No session change leaves bookings to move"
            size="small"
          />
        </Section>
      )}

      <Section title="Leave, blocked time and extra sessions" description="Next 90 days" flush>
        <DataTable
          ariaLabel="Leave, blocked time and extra sessions"
          rows={visibleExceptions}
          loading={exceptions.isLoading}
          error={exceptions.error}
          onRetry={() => void exceptions.refetch()}
          getRowId={(e) => e.id}
          onRowClick={canManage ? (e) => setEditingException({ exception: e }) : undefined}
          columns={[
            { key: 'doctor', header: 'Doctor', render: (e) => e.practitionerName },
            {
              key: 'type',
              header: 'What',
              width: 140,
              render: (e) => (
                <StatusBadge
                  status={e.type}
                  tone={exceptionTypeText[e.type].tone}
                  label={exceptionTypeText[e.type].label}
                />
              ),
            },
            {
              key: 'dates',
              header: 'Dates',
              render: (e) =>
                e.fromDate === e.toDate
                  ? formatDayMedium(e.fromDate)
                  : `${formatDayMedium(e.fromDate)} – ${formatDayMedium(e.toDate)}`,
            },
            {
              key: 'time',
              header: 'Time',
              width: 160,
              render: (e) => (e.isAllDay ? 'Whole day' : `${formatClock(e.startTime)} – ${formatClock(e.endTime)}`),
            },
            { key: 'reason', header: 'Reason', priority: 'low', render: (e) => e.reason },
            {
              key: 'where',
              header: 'Applies at',
              priority: 'low',
              width: 130,
              render: (e) => (e.facilityId ? 'This branch' : 'All branches'),
            },
          ]}
          rowActions={
            canManage || canManageBookings
              ? (e) => (
                  <>
                    {canSeeSessionBookings && e.type !== 'ExtraSession' && (
                      <Button
                        size="small"
                        appearance="subtle"
                        icon={<PeopleRegular />}
                        aria-label={`Bookings the ${exceptionTypeText[e.type].label.toLowerCase()} of ${e.practitionerName} takes away`}
                        onClick={() => setAffected({ list: [], exceptionId: e.id })}
                      />
                    )}
                    {canManage && (
                      <Button
                        size="small"
                        appearance="subtle"
                        icon={<EditRegular />}
                        aria-label={`Edit ${exceptionTypeText[e.type].label.toLowerCase()} of ${e.practitionerName}`}
                        onClick={() => setEditingException({ exception: e })}
                      />
                    )}
                  </>
                )
              : undefined
          }
          emptyTitle="No leave or blocked time planned"
          emptyDescription={canManage ? 'Add leave before it starts so that no one is booked in it.' : undefined}
          size="small"
        />
      </Section>

      <ScheduleDrawer
        open={editing !== null}
        schedule={editing?.schedule ?? null}
        defaults={editing?.defaults}
        today={today}
        onClose={() => setEditing(null)}
        onSaved={saved}
      />
      <ExceptionDrawer
        open={editingException !== null}
        exception={editingException?.exception ?? null}
        defaults={editingException?.defaults}
        today={today}
        onClose={() => setEditingException(null)}
        onSaved={(result, type, removed) => saved(result, isLeave(type) && !removed)}
      />
      <AffectedAppointmentsDialog
        affected={affected?.list ?? null}
        exceptionId={affected?.exceptionId ?? null}
        scheduleId={affected?.scheduleId ?? null}
        extraSessionsOf={affected?.extraSessionsOf ?? null}
        toTell={affected?.toTell ?? 0}
        tellAt={affected?.tellAt ?? null}
        onClose={() => setAffected(null)}
      />
    </Page>
  );
}

/** A leave or a block takes bookings away, and has a list of its own; an extra session's withdrawal or cut does not. */
function isLeave(type: ScheduleExceptionType): boolean {
  return type !== 'ExtraSession';
}

/** Deleted, changed (shortened, moved, ended or turned off), or an extra session withdrawn or cut: in words, never by colour alone. */
function StrandedSessionBadge({ session }: { session: StrandedSession }) {
  if (!session.scheduleId) {
    return <StatusBadge status="Withdrawn" tone="warning" label="Withdrawn or cut" />;
  }
  return session.deleted ? (
    <StatusBadge status="Deleted" tone="danger" label="Deleted" />
  ) : (
    <StatusBadge status="Changed" tone="warning" label={session.isActive ? 'Changed' : 'Turned off'} />
  );
}
