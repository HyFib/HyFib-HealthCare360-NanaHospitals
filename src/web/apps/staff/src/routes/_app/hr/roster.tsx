import {
  Button,
  Caption1,
  Checkbox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  makeStyles,
  mergeClasses,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Spinner,
  Text,
  Textarea,
  ToggleButton,
  tokens,
  Tooltip,
  useArrowNavigationGroup,
} from '@fluentui/react-components';
import {
  ArrowUndoRegular,
  CalendarLtrRegular,
  CheckmarkCircleRegular,
  ChevronLeftRegular,
  ChevronRightRegular,
  CopyArrowRightRegular,
  EraserRegular,
  LockClosedRegular,
  SaveRegular,
  ShieldCheckmarkRegular,
  StethoscopeRegular,
  WarningRegular,
  WeatherMoonRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, isApiError, todayIso } from '@hc360/core';
import { EmptyState, ErrorState, LoadingState, Page, PageHeader, Section, useLeaveGuard, useNotify } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useMemo, useState, type MouseEvent } from 'react';
import { toOptions, useDepartments } from '@/lib/lookups';
import { usePermission } from '@/lib/permissions';
import { hrApi, hrKeys, hrQueries, type RosterConflictDto, type ShiftDto } from '@/modules/hr/api';
import { HR_PERMISSIONS as P, ROSTER_VIEWERS, STAFF_CATEGORIES, type StaffCategory } from '@/modules/hr/labels';
import { ROSTER_NAV } from '@/modules/hr/nav';
import {
  cellKey,
  cellSeverity,
  cellsFromEntries,
  conflictNote,
  conflictsByCell,
  conflictsTitle,
  coverage,
  gapsByDay,
  MIN_ROSTER_OVERRIDE_REASON,
  mergeCells,
  monthOf,
  noteCell,
  paint,
  periodFor,
  removedEntries,
  ROSTER_PERIOD_LOCKED,
  ROSTER_REASON_REQUIRED,
  ROSTER_REGISTRATION_LAPSED,
  rosterChanges,
  type Brush,
  type CellItem,
  type Cells,
  type SeenCells,
} from '@/modules/hr/roster';
import { RosterPeriodsPanel } from '@/modules/hr/RosterPeriods';
import {
  addDays,
  addMonths,
  datesBetween,
  dayHeader,
  daysInMonth,
  formatTimeOfDay,
  isIsoDate,
  monthLabel,
  startOfWeek,
} from '@/modules/hr/shared/dates';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { ReasonDialog } from '@/modules/hr/shared/ReasonDialog';
import { SubNav } from '@/modules/hr/shared/SubNav';
import { Muted, Toolbar } from '@/modules/hr/shared/layout';

interface RosterSearch {
  month?: string;
  departmentId?: string;
  category?: StaffCategory;
  q?: string;
  page?: number;
}

const isCategory = (value: unknown): value is StaffCategory =>
  typeof value === 'string' && (STAFF_CATEGORIES as readonly string[]).includes(value);

export const Route = createFileRoute('/_app/hr/roster')({
  validateSearch: (s: Record<string, unknown>): RosterSearch => ({
    month: isIsoDate(s.month) ? monthOf(s.month) : undefined,
    departmentId: typeof s.departmentId === 'string' && s.departmentId ? s.departmentId : undefined,
    category: isCategory(s.category) ? s.category : undefined,
    q: typeof s.q === 'string' && s.q.trim() ? s.q : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? Math.floor(s.page) : undefined,
  }),
  component: () => (
    <RequirePermission permission={ROSTER_VIEWERS} what="the duty roster">
      <RosterPage />
    </RequirePermission>
  ),
});

/** Staff on one page of the board: the server pages them, so a hospital of any size is planned (ROS-08). */
const PAGE_SIZE = 50;

/**
 * Which days of the month the board shows. A month of day columns (48 px each after a 216 px staff column, some
 * 1,700 px) cannot fit: at a 1280 px window the board's box is about 970 px, and the days from the 16th on were out of
 * view (PC check of 21 Dec 2026, 1280 px window). So the board shows half a month at a time, 1 to 15 or 16 to the end,
 * which fits beside a narrower staff column; the whole month is still there to choose, and scrolls sideways with the
 * staff column kept in view. The month is planned and saved as one: unsaved changes stay while the halves are switched.
 */
type RosterDays = 'first' | 'second' | 'month';

/** The half of the month that holds today, or the first half of any other month. */
function defaultRosterDays(month: string, today: string): RosterDays {
  return today.slice(0, 7) === month.slice(0, 7) && Number(today.slice(8, 10)) > 15 ? 'second' : 'first';
}

/** The days of the month the board shows for `days`. */
function rosterDaysShown(dates: readonly string[], days: RosterDays): string[] {
  if (days === 'month') {
    return [...dates];
  }
  const firstHalf = days === 'first';
  return dates.filter((date) => (Number(date.slice(8, 10)) <= 15 ? firstHalf : !firstHalf));
}

/** The staff column's width and each day's narrowest, in pixels: 168 + 16 × 48 = 936, inside the 970 px box at 1280. */
const STAFF_COLUMN_WIDTH = 168;
const DAY_COLUMN_WIDTH = 48;

const useStyles = makeStyles({
  wrap: { overflowX: 'auto', maxHeight: 'calc(100vh - 360px)', minHeight: '240px' },
  // Fixed layout: the staff column keeps its width and the days shown share the rest, each at least DAY_COLUMN_WIDTH
  // (the table's minimum width, set where it is drawn); below that the board scrolls sideways.
  table: { borderCollapse: 'separate', borderSpacing: 0, width: '100%', tableLayout: 'fixed' },
  th: {
    position: 'sticky',
    top: 0,
    zIndex: 2,
    backgroundColor: tokens.colorNeutralBackground1,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    padding: '4px 2px',
    textAlign: 'center',
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase200,
    minWidth: '44px',
  },
  today: { color: tokens.colorBrandForeground1 },
  weekend: { backgroundColor: tokens.colorNeutralBackground2 },
  nameCell: {
    position: 'sticky',
    left: 0,
    zIndex: 1,
    backgroundColor: tokens.colorNeutralBackground1,
    borderBottom: `1px solid ${tokens.colorNeutralStroke3}`,
    padding: '4px 8px',
    // A long name wraps onto a second line rather than being cut to "…" in the narrower staff column.
    overflowWrap: 'anywhere',
  },
  td: { borderBottom: `1px solid ${tokens.colorNeutralStroke3}`, padding: '2px' },
  cell: {
    width: '100%',
    minHeight: '36px',
    display: 'flex',
    flexWrap: 'wrap',
    gap: '2px',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '2px',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid transparent`,
    backgroundColor: 'transparent',
    cursor: 'pointer',
    color: tokens.colorNeutralForeground3,
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground1Hover,
      border: `1px solid ${tokens.colorNeutralStroke1}`,
    },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}` },
    ':disabled': { cursor: 'default' },
  },
  locked: { backgroundColor: tokens.colorNeutralBackground3 },
  dirty: { border: `1px dashed ${tokens.colorBrandStroke1}`, backgroundColor: tokens.colorBrandBackground2 },
  error: { border: `2px solid ${tokens.colorPaletteRedBorder2}` },
  warning: { border: `2px solid ${tokens.colorPaletteMarigoldBorder2}` },
  chip: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '3px',
    padding: '1px 4px',
    borderRadius: tokens.borderRadiusMedium,
    fontSize: tokens.fontSizeBase100,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    backgroundColor: tokens.colorNeutralBackground3,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    whiteSpace: 'nowrap',
  },
  off: { fontStyle: 'italic', color: tokens.colorNeutralForeground3 },
  swatch: { width: '8px', height: '8px', borderRadius: '50%' },
  palette: { display: 'flex', gap: '6px', flexWrap: 'wrap', alignItems: 'center' },
  coverage: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground3,
    padding: '4px 2px',
    textAlign: 'center',
    verticalAlign: 'top',
  },
  gap: { color: tokens.colorPaletteRedForeground1, fontWeight: tokens.fontWeightSemibold },
  muted: { color: tokens.colorNeutralForeground3 },
  conflicts: { margin: '4px 0 0', paddingLeft: '18px', maxHeight: '160px', overflowY: 'auto' },
  pager: { display: 'flex', alignItems: 'center', gap: '8px', padding: '8px 0' },
  days: { display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap', padding: '8px 0' },
});

function RosterPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const departments = useDepartments();
  const thisMonth = monthOf(todayIso());
  const month = search.month ?? thisMonth;
  const [query, setQuery] = useState(search.q ?? '');

  const go = (next: Partial<RosterSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, page: undefined, ...next }) });

  return (
    <Page>
      <PageHeader
        title="Duty roster"
        subtitle="Plan a month for every department, staff and doctors alike. Choose a shift below, then click the days to assign it; Shift+click adds a second duty the same day."
        icon={<CalendarLtrRegular />}
      />
      <SubNav items={ROSTER_NAV} ariaLabel="Roster" />
      <Toolbar spaced={false}>
        <Field label="Month">
          <span style={{ display: 'inline-flex', gap: 4, alignItems: 'center' }}>
            <Button
              icon={<ChevronLeftRegular />}
              aria-label="Previous month"
              onClick={() => go({ month: addMonths(month, -1) })}
            />
            <Input
              type="month"
              value={month.slice(0, 7)}
              onChange={(_, d) => /^\d{4}-\d{2}$/.test(d.value) && go({ month: `${d.value}-01` })}
              aria-label="Month"
            />
            <Button
              icon={<ChevronRightRegular />}
              aria-label="Next month"
              onClick={() => go({ month: addMonths(month, 1) })}
            />
            <Button appearance="subtle" disabled={month === thisMonth} onClick={() => go({ month: undefined })}>
              This month
            </Button>
          </span>
        </Field>
        <Field label="Department">
          <Select value={search.departmentId ?? ''} onChange={(_, d) => go({ departmentId: d.value || undefined })}>
            <option value="">All departments</option>
            {toOptions(departments.data).map((o) => (
              <option key={o.value} value={o.value}>
                {o.label}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Staff category">
          <Select
            value={search.category ?? ''}
            onChange={(_, d) => go({ category: isCategory(d.value) ? d.value : undefined })}
          >
            <option value="">All staff</option>
            {STAFF_CATEGORIES.map((c) => (
              <option key={c} value={c}>
                {c}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Name or code">
          <Input
            value={query}
            onChange={(_, d) => setQuery(d.value)}
            onKeyDown={(e) => e.key === 'Enter' && go({ q: query.trim() || undefined })}
            onBlur={() => (query.trim() || undefined) !== search.q && go({ q: query.trim() || undefined })}
            placeholder="Search staff"
          />
        </Field>
      </Toolbar>
      <RosterBoard
        key={`${month}:${search.departmentId ?? ''}:${search.category ?? ''}:${search.q ?? ''}:${search.page ?? 1}`}
        month={month}
        departmentId={search.departmentId ?? null}
        departmentName={departments.data?.find((d) => d.id === search.departmentId)?.name ?? null}
        category={search.category}
        search={search.q}
        page={search.page ?? 1}
        onPage={(page) => void navigate({ search: (prev) => ({ ...prev, page: page > 1 ? page : undefined }) })}
      />
    </Page>
  );
}

interface RowPerson {
  id: string;
  name: string;
  code: string;
  designation: string | null;
  departmentId: string | null;
  departmentName: string | null;
  isDoctor: boolean;
}

function RosterBoard({
  month,
  departmentId,
  departmentName,
  category,
  search,
  page,
  onPage,
}: {
  month: string;
  departmentId: string | null;
  departmentName: string | null;
  category: StaffCategory | undefined;
  search: string | undefined;
  page: number;
  onPage: (page: number) => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const canEdit = usePermission(P.rosterManage);
  const year = Number(month.slice(0, 4));
  const monthNumber = Number(month.slice(5, 7));
  const monthEnd = addDays(month, daysInMonth(year, monthNumber) - 1);
  const dates = useMemo(() => datesBetween(month, monthEnd), [month, monthEnd]);
  const today = todayIso();
  const [days, setDays] = useState<RosterDays>(() => defaultRosterDays(month, today));
  const shownDates = useMemo(() => rosterDaysShown(dates, days), [dates, days]);
  const lastDay = daysInMonth(year, monthNumber);
  const shifts = useQuery(hrQueries.shifts());
  const board = useQuery(
    hrQueries.rosterBoard(
      {
        from: month,
        to: monthEnd,
        ...(departmentId ? { departmentId } : {}),
        ...(category ? { category } : {}),
        ...(search ? { search } : {}),
        page,
      },
      PAGE_SIZE,
    ),
  );
  const periods = useQuery(hrQueries.rosterPeriods(month, monthEnd, departmentId));
  const gaps = useQuery(hrQueries.rosterCoverage(month, monthEnd, departmentId));
  const [draft, setDraft] = useState<Cells>({});
  // Each changed cell's saved entries as the planner first saw them: the roster read again does not move them (REL-04).
  const [seen, setSeen] = useState<SeenCells>({});
  const [brush, setBrush] = useState<Brush | null>(null);
  const [conflicts, setConflicts] = useState<RosterConflictDto[]>([]);
  const [warnings, setWarnings] = useState<RosterConflictDto[] | null>(null);
  // A council registration has lapsed for someone the save puts on duty: it saves only with the planner's reason.
  const [lapsed, setLapsed] = useState<RosterConflictDto[] | null>(null);
  // A change to a published roster is a revision: it saves only with the planner's reason, kept for the retries after.
  const [askReason, setAskReason] = useState(false);
  const [changeReason, setChangeReason] = useState<string | null>(null);
  const [busy, setBusy] = useState<'check' | 'save' | null>(null);
  const [copyOpen, setCopyOpen] = useState(false);
  const navigation = useArrowNavigationGroup({ axis: 'grid' });

  const rows = useMemo(() => board.data?.items ?? [], [board.data]);
  const entries = useMemo(() => rows.flatMap((r) => r.entries), [rows]);
  const saved = useMemo(() => cellsFromEntries(entries), [entries]);
  const cells = useMemo(() => mergeCells(saved, draft), [saved, draft]);
  const diff = useMemo(() => rosterChanges(seen, draft), [seen, draft]);
  const changedKeys = useMemo(() => new Set(diff.changedKeys), [diff]);
  const dirty = diff.changedKeys.length > 0;
  const byCell = useMemo(() => conflictsByCell(conflicts), [conflicts]);
  const gapDays = useMemo(() => gapsByDay(gaps.data ?? []), [gaps.data]);
  const activeShifts = useMemo(() => (shifts.data ?? []).filter((s) => s.isActive), [shifts.data]);
  const shiftById = useMemo(() => new Map((shifts.data ?? []).map((s) => [s.id, s])), [shifts.data]);
  const periodList = useMemo(() => periods.data ?? [], [periods.data]);
  const currentBrush: Brush | null = brush ?? (activeShifts[0] ? { kind: 'shift', shiftId: activeShifts[0].id } : null);
  const totalPages = board.data ? Math.max(1, Math.ceil(board.data.totalCount / PAGE_SIZE)) : 1;

  // Any navigation with unsaved changes asks first (SRS UX-08): another month, page or filter shows other entries.
  useLeaveGuard({
    dirty,
    leaves: () => true,
    leaveQuestion: {
      title: 'Leave without saving?',
      body: `You have ${diff.changedKeys.length} roster change(s) that are not saved.`,
      confirmLabel: 'Discard changes',
      destructive: true,
    },
  });

  const people: RowPerson[] = useMemo(
    () =>
      rows.map((r) => ({
        id: r.employeeId,
        name: r.employeeName,
        code: r.employeeCode,
        designation: r.designationName,
        departmentId: r.departmentId,
        departmentName: r.departmentName,
        isDoctor: r.isDoctor,
      })),
    [rows],
  );

  const counts = useMemo(() => coverage(cells, dates), [cells, dates]);

  const lockedCell = (person: RowPerson, date: string) =>
    periodFor(periodList, person.departmentId, date)?.status === 'Locked';

  const onCell = (event: MouseEvent, key: string) => {
    if (!canEdit || !currentBrush) {
      return;
    }
    const next = paint(cells[key] ?? [], currentBrush, event.shiftKey);
    setSeen((prev) => noteCell(prev, entries, key));
    setDraft((prev) => ({ ...prev, [key]: next }));
  };

  const reset = () => {
    setDraft({});
    setSeen({});
    setConflicts([]);
    setWarnings(null);
    setLapsed(null);
    setAskReason(false);
    setChangeReason(null);
  };

  const check = async () => {
    if (diff.assignments.length === 0) {
      notify.info('Nothing to check', 'Only newly assigned or changed days are checked; cleared days need no check.');
      return;
    }
    setBusy('check');
    try {
      const result = await hrApi.checkRoster({
        assignments: diff.assignments,
        replaceExisting: true,
        acknowledgeWarnings: false,
      });
      setConflicts(result.conflicts);
      if (result.conflicts.length === 0) {
        notify.success('No conflicts', 'The changes can be saved.');
      }
    } catch (error) {
      notify.error(error, 'Could not check the roster');
    } finally {
      setBusy(null);
    }
  };

  const save = async (acknowledgeWarnings: boolean, overrideReason?: string, reason: string | null = changeReason) => {
    setBusy('save');
    try {
      const result = await hrApi.saveRoster({
        assignments: diff.assignments,
        replaceExisting: true,
        acknowledgeWarnings,
        replacing: diff.replacing,
        overrideReason: overrideReason ?? null,
        changeReason: reason,
        remove: removedEntries(seen, diff.deleteIds),
      });
      const removed = diff.deleteIds.length;
      reset();
      notify.success(
        'Roster saved',
        `${result.saved} duty assignment(s) saved${removed ? `, ${removed} removed` : ''}.`,
      );
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
    } catch (error) {
      if (isApiError(error) && error.code === 'concurrency') {
        // Someone else changed a cell this planner changed: the roster is shown as it is now, to plan on again.
        reset();
        notify.warning('The roster changed meanwhile', 'It has been reloaded. Check it and make your changes again.');
      } else if (isApiError(error) && error.code === ROSTER_REASON_REQUIRED) {
        setWarnings(null);
        setLapsed(null);
        setAskReason(true);
      } else if (isApiError(error) && error.code === ROSTER_REGISTRATION_LAPSED && Array.isArray(error.data)) {
        setWarnings(null);
        setLapsed(error.data as RosterConflictDto[]);
      } else if (isApiError(error) && error.code === 'roster.warnings' && Array.isArray(error.data)) {
        setLapsed(null);
        setWarnings(error.data as RosterConflictDto[]);
      } else if (isApiError(error) && error.code === 'roster.conflicts' && Array.isArray(error.data)) {
        setLapsed(null);
        setConflicts(error.data as RosterConflictDto[]);
        notify.warning('Fix the highlighted days', 'Some assignments clash. Nothing was saved.');
      } else if (isApiError(error) && error.code === ROSTER_PERIOD_LOCKED) {
        notify.error(error, 'The roster is locked');
      } else {
        notify.error(error, 'Could not save the roster');
      }
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
    } finally {
      setBusy(null);
    }
  };

  if (board.isLoading || shifts.isLoading) {
    return <LoadingState label="Loading the roster…" />;
  }
  if (board.error || shifts.error) {
    return <ErrorState error={board.error ?? shifts.error} onRetry={() => void board.refetch()} />;
  }

  return (
    <>
      <Section title={`Roster periods, ${monthLabel(year, monthNumber)}`}>
        <RosterPeriodsPanel
          periods={periodList}
          loading={periods.isLoading}
          error={periods.error}
          onRetry={() => void periods.refetch()}
          canEdit={canEdit}
          monthFrom={month}
          monthTo={monthEnd}
          departmentId={departmentId}
          departmentName={departmentName}
          rows={rows}
        />
      </Section>

      {canEdit && (
        <Section>
          <Toolbar spaced={false}>
            <div className={styles.palette} role="toolbar" aria-label="Choose what to assign">
              {activeShifts.map((shift) => (
                <ToggleButton
                  key={shift.id}
                  size="small"
                  checked={currentBrush?.kind === 'shift' && currentBrush.shiftId === shift.id}
                  onClick={() => setBrush({ kind: 'shift', shiftId: shift.id })}
                  title={`${shift.name}: ${formatTimeOfDay(shift.startTime)} to ${formatTimeOfDay(shift.endTime)}${shift.allowsOpd ? '' : ' (no OPD)'}`}
                >
                  <span
                    className={styles.swatch}
                    style={{ backgroundColor: shift.color ?? tokens.colorBrandBackground, marginRight: 6 }}
                    aria-hidden
                  />
                  {shift.code}
                  {shift.isNightShift && <WeatherMoonRegular aria-label="night" style={{ marginLeft: 2 }} />}
                </ToggleButton>
              ))}
              <ToggleButton
                size="small"
                checked={currentBrush?.kind === 'weekOff'}
                onClick={() => setBrush({ kind: 'weekOff' })}
              >
                Week off
              </ToggleButton>
              <ToggleButton
                size="small"
                icon={<EraserRegular />}
                checked={currentBrush?.kind === 'clear'}
                onClick={() => setBrush({ kind: 'clear' })}
              >
                Clear
              </ToggleButton>
            </div>
            <span style={{ flex: 1 }} />
            <Button icon={<CopyArrowRightRegular />} onClick={() => setCopyOpen(true)} disabled={dirty}>
              Copy a week
            </Button>
            <Button
              icon={busy === 'check' ? <Spinner size="tiny" aria-hidden /> : <ShieldCheckmarkRegular />}
              disabled={!dirty || busy !== null}
              onClick={() => void check()}
            >
              Check conflicts
            </Button>
            <Button icon={<ArrowUndoRegular />} disabled={!dirty || busy !== null} onClick={reset}>
              Undo changes
            </Button>
            <Button
              appearance="primary"
              icon={busy === 'save' ? <Spinner size="tiny" aria-hidden /> : <SaveRegular />}
              disabled={!dirty || busy !== null}
              onClick={() => void save(false)}
            >
              Save roster{dirty ? ` (${diff.changedKeys.length})` : ''}
            </Button>
          </Toolbar>
          {activeShifts.length === 0 && <Muted block>No shifts are set up yet. Add them under Shifts first.</Muted>}
        </Section>
      )}

      {conflicts.length > 0 && (
        <MessageBar intent={cellSeverity(conflicts) === 'error' ? 'error' : 'warning'} layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{conflictsTitle(conflicts)}</MessageBarTitle>
            <ul className={styles.conflicts}>
              {conflicts.map((c) => (
                <li key={`${c.employeeId}-${c.date}-${c.kind}`}>
                  <strong>{c.employeeName ?? 'Employee'}</strong>, {formatDateOnly(c.date)}: {c.message}
                  {conflictNote(c)}
                </li>
              ))}
            </ul>
          </MessageBarBody>
        </MessageBar>
      )}

      <Section flush>
        {people.length > 0 && (
          <div className={styles.days} role="group" aria-label="Days shown">
            <Caption1>Days shown</Caption1>
            {(
              [
                ['first', '1 to 15'],
                ['second', `16 to ${lastDay}`],
                ['month', 'Whole month'],
              ] as const
            ).map(([value, label]) => (
              <ToggleButton key={value} size="small" checked={days === value} onClick={() => setDays(value)}>
                {label}
              </ToggleButton>
            ))}
          </div>
        )}
        {people.length === 0 ? (
          <EmptyState
            title="Nobody to roster here"
            description="No staff on the rolls this month match the filters. Assign employees to departments on their records."
          />
        ) : (
          <div className={styles.wrap}>
            <table
              className={styles.table}
              style={{ minWidth: STAFF_COLUMN_WIDTH + shownDates.length * DAY_COLUMN_WIDTH }}
              {...navigation}
              aria-label={`Duty roster, ${monthLabel(year, monthNumber)}`}
            >
              <colgroup>
                <col style={{ width: STAFF_COLUMN_WIDTH }} />
                {shownDates.map((date) => (
                  <col key={date} />
                ))}
              </colgroup>
              <thead>
                <tr>
                  <th className={mergeClasses(styles.th, styles.nameCell)} style={{ zIndex: 3, textAlign: 'start' }}>
                    Staff ({board.data?.totalCount ?? people.length})
                  </th>
                  {shownDates.map((date) => {
                    const head = dayHeader(date);
                    return (
                      <th
                        key={date}
                        className={mergeClasses(
                          styles.th,
                          date === today && styles.today,
                          (head.weekday === 'Sat' || head.weekday === 'Sun') && styles.weekend,
                        )}
                        scope="col"
                      >
                        {head.weekday.slice(0, 2)}
                        <br />
                        {head.day}
                      </th>
                    );
                  })}
                </tr>
              </thead>
              <tbody>
                {people.map((person) => (
                  <tr key={person.id}>
                    <th className={styles.nameCell} scope="row" style={{ textAlign: 'start', fontWeight: 'normal' }}>
                      <Text weight="semibold" block>
                        {person.name}
                        {person.isDoctor && (
                          <StethoscopeRegular
                            aria-label="doctor: a published roster decides their OPD slots"
                            style={{ marginLeft: 4 }}
                          />
                        )}
                      </Text>
                      <Caption1 className={styles.muted}>
                        {person.code}
                        {person.designation ? ` · ${person.designation}` : ''}
                        {!departmentId && person.departmentName ? ` · ${person.departmentName}` : ''}
                      </Caption1>
                    </th>
                    {shownDates.map((date) => {
                      const key = cellKey(person.id, date);
                      const items = cells[key] ?? [];
                      const changed = changedKeys.has(key);
                      const locked = lockedCell(person, date);
                      const cellConflicts = byCell[key] ?? [];
                      const severity = cellSeverity(cellConflicts);
                      const label = describe(items, shiftById);
                      const button = (
                        <button
                          type="button"
                          className={mergeClasses(
                            styles.cell,
                            locked && styles.locked,
                            changed && styles.dirty,
                            severity === 'error' && styles.error,
                            severity === 'warning' && styles.warning,
                          )}
                          onClick={(event) => onCell(event, key)}
                          disabled={!canEdit || locked}
                          aria-label={`${person.name}, ${formatDateOnly(date)}: ${label || 'nothing planned'}${changed ? ' (changed, not saved)' : ''}${locked ? ' (locked)' : ''}`}
                        >
                          {items.length === 0 ? (
                            <span aria-hidden>—</span>
                          ) : (
                            items.map((item, index) => (
                              <CellChip
                                key={index}
                                item={item}
                                shift={item.shiftId ? shiftById.get(item.shiftId) : undefined}
                              />
                            ))
                          )}
                        </button>
                      );
                      return (
                        <td key={date} className={styles.td}>
                          {cellConflicts.length > 0 ? (
                            <Tooltip
                              content={cellConflicts.map((c) => c.message).join(' · ')}
                              relationship="description"
                            >
                              {button}
                            </Tooltip>
                          ) : (
                            button
                          )}
                        </td>
                      );
                    })}
                  </tr>
                ))}
                <tr>
                  <th className={styles.nameCell} scope="row" style={{ textAlign: 'start' }}>
                    <Caption1>On duty (this page)</Caption1>
                  </th>
                  {shownDates.map((date) => (
                    <td key={date} className={styles.coverage}>
                      {Object.entries(counts[date] ?? {})
                        .filter(([bucket]) => bucket !== 'off')
                        .map(([bucket, n]) => `${shiftById.get(bucket)?.code ?? '?'} ${n}`)
                        .join(' ') || '—'}
                    </td>
                  ))}
                </tr>
                <tr>
                  <th className={styles.nameCell} scope="row" style={{ textAlign: 'start' }}>
                    <Caption1>Below coverage minimum</Caption1>
                  </th>
                  {shownDates.map((date) => {
                    const short = gapDays[date] ?? [];
                    return (
                      <td key={date} className={styles.coverage}>
                        {short.length === 0 ? (
                          '—'
                        ) : (
                          <Tooltip
                            relationship="description"
                            content={short
                              .map(
                                (g) =>
                                  `${g.departmentName ?? ''} ${g.shiftCode}: ${g.rostered} of ${g.required} ${g.category.toLowerCase()}`,
                              )
                              .join(' · ')}
                          >
                            <span className={styles.gap} tabIndex={0}>
                              <WarningRegular aria-hidden /> {short.length}
                            </span>
                          </Tooltip>
                        )}
                      </td>
                    );
                  })}
                </tr>
              </tbody>
            </table>
          </div>
        )}
        <div className={styles.pager}>
          <Button
            size="small"
            icon={<ChevronLeftRegular />}
            disabled={page <= 1}
            onClick={() => onPage(page - 1)}
            aria-label="Previous page of staff"
          />
          <Caption1>
            Page {page} of {totalPages} · {board.data?.totalCount ?? 0} staff
          </Caption1>
          <Button
            size="small"
            icon={<ChevronRightRegular />}
            disabled={page >= totalPages}
            onClick={() => onPage(page + 1)}
            aria-label="Next page of staff"
          />
          {periodList.some((p) => p.status === 'Locked') && (
            <Caption1 className={styles.muted}>
              <LockClosedRegular aria-hidden /> Shaded days are in a locked roster and do not change.
            </Caption1>
          )}
        </div>
      </Section>

      <Dialog open={warnings !== null} onOpenChange={(_, d) => !d.open && setWarnings(null)}>
        <DialogSurface>
          <DialogBody>
            <DialogTitle>Save with these warnings?</DialogTitle>
            <DialogContent>
              <ul className={styles.conflicts}>
                {(warnings ?? []).map((c) => (
                  <li key={`${c.employeeId}-${c.date}-${c.kind}`}>
                    <strong>{c.employeeName ?? 'Employee'}</strong>, {formatDateOnly(c.date)}: {c.message}
                  </li>
                ))}
              </ul>
            </DialogContent>
            <DialogActions>
              <Button onClick={() => setWarnings(null)} disabled={busy !== null}>
                Go back
              </Button>
              <Button appearance="primary" disabled={busy !== null} onClick={() => void save(true)}>
                Save anyway
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      <ReasonDialog
        open={askReason}
        title="Why does the published roster change?"
        description="Staff already see this roster: the change is recorded on its history with your reason, and the staff whose duties change are told."
        label="Reason for the change"
        minLength={MIN_ROSTER_OVERRIDE_REASON}
        maxLength={1000}
        confirmLabel="Save roster"
        busy={busy === 'save'}
        onConfirm={(reason) => {
          setChangeReason(reason);
          setAskReason(false);
          void save(true, undefined, reason);
        }}
        onCancel={() => setAskReason(false)}
      />

      <LapsedRegistrationDialog
        open={lapsed !== null}
        conflicts={lapsed ?? []}
        confirmLabel="Save roster"
        busy={busy === 'save'}
        onConfirm={(reason) => void save(true, reason)}
        onCancel={() => setLapsed(null)}
      />

      <CopyWeekDialog
        open={copyOpen}
        onClose={() => setCopyOpen(false)}
        departmentId={departmentId}
        targetWeek={startOfWeek(month) < month ? addDays(startOfWeek(month), 7) : month}
      />
    </>
  );
}

/**
 * Asks the planner's reason for putting someone on duty on a day their medical or nursing council registration has
 * lapsed (at least 10 characters; recorded in the audit trail). The warnings of the same save are listed with it, and
 * saving with the reason confirms them too.
 */
function LapsedRegistrationDialog({
  open,
  conflicts,
  confirmLabel,
  busy,
  onConfirm,
  onCancel,
}: {
  open: boolean;
  conflicts: RosterConflictDto[];
  confirmLabel: string;
  busy: boolean;
  onConfirm: (reason: string) => void;
  onCancel: () => void;
}) {
  const styles = useStyles();
  const warnings = conflicts.some((c) => c.severity === 'Warning');
  return (
    <ReasonDialog
      open={open}
      title="Council registration lapsed"
      description={
        'HR has no renewal on record for a medical or nursing council registration that has lapsed for someone you are ' +
        'putting on duty. Ask HR to record the renewal, or give your reason for rostering them anyway: it is recorded ' +
        'and reviewed.' +
        (warnings ? ' Saving with a reason also confirms the warnings listed.' : '')
      }
      label="Reason for rostering them anyway"
      minLength={MIN_ROSTER_OVERRIDE_REASON}
      maxLength={1000}
      confirmLabel={confirmLabel}
      busy={busy}
      onConfirm={onConfirm}
      onCancel={onCancel}
    >
      <ul className={styles.conflicts}>
        {conflicts.map((c) => (
          <li key={`${c.employeeId}-${c.date}-${c.kind}`}>
            <strong>{c.employeeName ?? 'Employee'}</strong>, {formatDateOnly(c.date)}: {c.message}
            {conflictNote(c)}
          </li>
        ))}
      </ul>
    </ReasonDialog>
  );
}

function describe(items: CellItem[], shifts: Map<string, ShiftDto>): string {
  return items
    .map((item) => (item.isWeekOff ? 'week off' : (shifts.get(item.shiftId ?? '')?.name ?? 'shift')))
    .join(' and ');
}

function CellChip({ item, shift }: { item: CellItem; shift?: ShiftDto }) {
  const styles = useStyles();
  if (item.isWeekOff) {
    return <span className={mergeClasses(styles.chip, styles.off)}>Off</span>;
  }
  return (
    <span className={styles.chip}>
      <span
        className={styles.swatch}
        style={{ backgroundColor: shift?.color ?? tokens.colorBrandBackground }}
        aria-hidden
      />
      {shift?.code ?? '?'}
      {shift?.isNightShift && <WeatherMoonRegular aria-hidden />}
    </span>
  );
}

function CopyWeekDialog({
  open,
  onClose,
  departmentId,
  targetWeek,
}: {
  open: boolean;
  onClose: () => void;
  departmentId: string | null;
  targetWeek: string;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [target, setTarget] = useState(targetWeek);
  const [source, setSource] = useState(addDays(targetWeek, -7));
  // A week in a published roster changes only with the planner's reason (a revision of it).
  const [reason, setReason] = useState('');
  const [warnings, setWarnings] = useState<RosterConflictDto[] | null>(null);
  const [acknowledge, setAcknowledge] = useState(false);
  // A council registration has lapsed for someone the copy puts on duty: it copies only with the planner's reason.
  const [lapsed, setLapsed] = useState<RosterConflictDto[] | null>(null);
  const [busy, setBusy] = useState(false);

  const copy = async (overrideReason?: string) => {
    setBusy(true);
    try {
      const result = await hrApi.copyRosterWeek({
        sourceWeekStart: startOfWeek(source),
        targetWeekStart: startOfWeek(target),
        departmentId,
        // The reason's dialog lists the warnings with the lapsed registrations: copying with it confirms them too.
        acknowledgeWarnings: overrideReason !== undefined || acknowledge,
        overrideReason: overrideReason ?? null,
        changeReason: reason.trim() || null,
      });
      notify.success(
        'Week copied',
        `${result.saved} duty assignment(s) copied into the week of ${formatDateOnly(startOfWeek(target))}.`,
      );
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
      setWarnings(null);
      setAcknowledge(false);
      setLapsed(null);
      onClose();
    } catch (error) {
      if (isApiError(error) && error.code === ROSTER_REGISTRATION_LAPSED && Array.isArray(error.data)) {
        setLapsed(error.data as RosterConflictDto[]);
      } else if (
        isApiError(error) &&
        (error.code === 'roster.warnings' || error.code === 'roster.conflicts') &&
        Array.isArray(error.data)
      ) {
        setLapsed(null);
        setWarnings(error.data as RosterConflictDto[]);
      } else {
        notify.error(error, 'Could not copy the week');
      }
    } finally {
      setBusy(false);
    }
  };

  const blockingErrors = (warnings ?? []).filter((w) => w.severity === 'Error');

  return (
    <>
      <Dialog open={open && lapsed === null} onOpenChange={(_, d) => !d.open && !busy && onClose()}>
        <DialogSurface style={{ maxWidth: 600 }}>
          <DialogBody>
            <DialogTitle>Copy a week</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <Field label="Copy from the week starting">
                <Input type="date" value={source} onChange={(_, d) => setSource(d.value)} />
              </Field>
              <Field
                label="Into the week starting"
                hint="Days already planned in this week are replaced for the staff in the copied week."
              >
                <Input type="date" value={target} onChange={(_, d) => setTarget(d.value)} />
              </Field>
              <Field
                label="Reason"
                hint={`Needed when the week is in a published roster (at least ${MIN_ROSTER_OVERRIDE_REASON} characters).`}
              >
                <Textarea value={reason} maxLength={1000} onChange={(_, d) => setReason(d.value)} />
              </Field>
              {warnings && warnings.length > 0 && (
                <MessageBar intent={blockingErrors.length ? 'error' : 'warning'} layout="multiline">
                  <MessageBarBody>
                    <MessageBarTitle>
                      {blockingErrors.length ? 'The copy clashes with existing duties' : 'Please review'}
                    </MessageBarTitle>
                    <ul style={{ margin: '4px 0 0', paddingLeft: 18, maxHeight: 140, overflowY: 'auto' }}>
                      {warnings.map((w) => (
                        <li key={`${w.employeeId}-${w.date}-${w.kind}`}>
                          {w.employeeName ?? 'Employee'}, {formatDateOnly(w.date)}: {w.message}
                        </li>
                      ))}
                    </ul>
                    {blockingErrors.length === 0 && (
                      <Checkbox
                        checked={acknowledge}
                        onChange={(_, d) => setAcknowledge(Boolean(d.checked))}
                        label="Copy anyway"
                      />
                    )}
                  </MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              <Button onClick={onClose} disabled={busy}>
                Cancel
              </Button>
              <Button
                appearance="primary"
                icon={busy ? <Spinner size="tiny" aria-hidden /> : <CheckmarkCircleRegular />}
                disabled={
                  busy ||
                  !isIsoDate(source) ||
                  !isIsoDate(target) ||
                  blockingErrors.length > 0 ||
                  (Boolean(warnings?.length) && !acknowledge)
                }
                onClick={() => void copy()}
              >
                Copy week
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
      <LapsedRegistrationDialog
        open={open && lapsed !== null}
        conflicts={lapsed ?? []}
        confirmLabel="Copy week"
        busy={busy}
        onConfirm={(reason) => void copy(reason)}
        onCancel={() => setLapsed(null)}
      />
    </>
  );
}
