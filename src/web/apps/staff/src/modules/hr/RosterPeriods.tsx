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
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Spinner,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import {
  AddRegular,
  ArrowRepeatAllRegular,
  HistoryRegular,
  LockClosedRegular,
  SendRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, isApiError } from '@hc360/core';
import { EmptyState, ErrorState, LoadingState, StatusBadge, useNotify } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { hrApi, hrKeys, hrQueries, type RosterBoardRowDto, type RosterConflictDto, type RosterPeriodDto } from './api';
import { ROSTER_PERIOD_STATUS_LABEL, ROSTER_REVISION_LABEL } from './labels';
import { MIN_ROSTER_OVERRIDE_REASON } from './roster';
import { Muted } from './shared/layout';

const useStyles = makeStyles({
  periods: { display: 'flex', flexDirection: 'column', gap: '6px' },
  period: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: '8px',
    padding: '6px 10px',
    borderRadius: tokens.borderRadiusMedium,
    border: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  grow: { flex: 1, minWidth: '200px' },
  list: { margin: '4px 0 0', paddingLeft: '18px', maxHeight: '180px', overflowY: 'auto' },
  revision: { borderTop: `1px solid ${tokens.colorNeutralStroke3}`, padding: '8px 0' },
  stack: { display: 'flex', flexDirection: 'column', gap: '12px' },
  member: { display: 'flex', alignItems: 'center', gap: '8px' },
});

const departmentLabel = (period: RosterPeriodDto) => period.departmentName ?? 'Whole facility';

/**
 * The roster periods of the month on the board (ROS-01): each with its state and what can be done with it — a draft is
 * reviewed and published (every Block fixed, warnings and coverage gaps acknowledged with a reason) or filled from a
 * rotation; a published period is locked once attendance and payroll rely on it; every period shows its history.
 */
export function RosterPeriodsPanel({
  periods,
  loading,
  error,
  onRetry,
  canEdit,
  monthFrom,
  monthTo,
  departmentId,
  departmentName,
  rows,
}: {
  periods: RosterPeriodDto[];
  loading: boolean;
  error: unknown;
  onRetry: () => void;
  canEdit: boolean;
  monthFrom: string;
  monthTo: string;
  departmentId: string | null;
  departmentName: string | null;
  rows: RosterBoardRowDto[];
}) {
  const styles = useStyles();
  const [creating, setCreating] = useState(false);
  const [publishing, setPublishing] = useState<RosterPeriodDto | null>(null);
  const [locking, setLocking] = useState<RosterPeriodDto | null>(null);
  const [history, setHistory] = useState<RosterPeriodDto | null>(null);
  const [rotating, setRotating] = useState<RosterPeriodDto | null>(null);

  if (loading) {
    return <LoadingState label="Loading the roster periods…" />;
  }
  if (error) {
    return <ErrorState error={error} onRetry={onRetry} />;
  }

  return (
    <div className={styles.periods}>
      {periods.length === 0 ? (
        <Muted block>
          No roster period covers these days yet: staff see what is planned here as soon as it is saved, and it decides
          no doctor&apos;s OPD slots. Create a period to plan a draft and publish it when it is ready.
        </Muted>
      ) : (
        periods.map((period) => (
          <div key={period.id} className={styles.period}>
            <span className={styles.grow}>
              <Text weight="semibold">{period.name}</Text>{' '}
              <Caption1>
                {departmentLabel(period)} · {formatDateOnly(period.fromDate)} to {formatDateOnly(period.toDate)} ·{' '}
                {period.entries} cell(s)
                {period.revisionCount > 0 ? ` · ${period.revisionCount} revision(s)` : ''}
              </Caption1>
            </span>
            <StatusBadge
              status={period.status}
              label={ROSTER_PERIOD_STATUS_LABEL[period.status]}
              tone={period.status === 'Locked' ? 'informative' : undefined}
            />
            {canEdit && period.status === 'Draft' && (
              <>
                <Button size="small" icon={<ArrowRepeatAllRegular />} onClick={() => setRotating(period)}>
                  Apply rotation
                </Button>
                <Button size="small" appearance="primary" icon={<SendRegular />} onClick={() => setPublishing(period)}>
                  Review and publish
                </Button>
              </>
            )}
            {canEdit && period.status === 'Published' && (
              <Button size="small" icon={<LockClosedRegular />} onClick={() => setLocking(period)}>
                Lock
              </Button>
            )}
            <Button size="small" appearance="subtle" icon={<HistoryRegular />} onClick={() => setHistory(period)}>
              History
            </Button>
          </div>
        ))
      )}
      {canEdit && (
        <div>
          <Button size="small" icon={<AddRegular />} onClick={() => setCreating(true)}>
            New roster period
          </Button>
        </div>
      )}

      {creating && (
        <CreatePeriodDialog
          defaultFrom={monthFrom}
          defaultTo={monthTo}
          departmentId={departmentId}
          departmentName={departmentName}
          onClose={() => setCreating(false)}
        />
      )}
      {publishing && <PublishDialog period={publishing} onClose={() => setPublishing(null)} />}
      {locking && <LockDialog period={locking} onClose={() => setLocking(null)} />}
      {history && <HistoryDialog period={history} onClose={() => setHistory(null)} />}
      {rotating && (
        <RotationDialog
          period={rotating}
          rows={rows.filter((r) => rotating.departmentId === null || r.departmentId === rotating.departmentId)}
          onClose={() => setRotating(null)}
        />
      )}
    </div>
  );
}

function useRefreshRoster() {
  const queryClient = useQueryClient();
  return () => void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
}

function CreatePeriodDialog({
  defaultFrom,
  defaultTo,
  departmentId,
  departmentName,
  onClose,
}: {
  defaultFrom: string;
  defaultTo: string;
  departmentId: string | null;
  departmentName: string | null;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const refresh = useRefreshRoster();
  const [from, setFrom] = useState(defaultFrom);
  const [to, setTo] = useState(defaultTo);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);

  const create = async () => {
    setBusy(true);
    try {
      await hrApi.createRosterPeriod({ departmentId, fromDate: from, toDate: to, name: name.trim() || null });
      notify.success('Roster period created', 'Plan it as a draft, then review and publish it.');
      refresh();
      onClose();
    } catch (error) {
      notify.error(error, 'Could not create the roster period');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 520 }}>
        <DialogBody>
          <DialogTitle>New roster period</DialogTitle>
          <DialogContent>
            <div className={styles.stack}>
              <Text>
                For {departmentName ?? 'the whole facility'}
                {departmentId ? '' : ' (choose a department above to plan one department)'}.
              </Text>
              <Field label="From" required>
                <Input type="date" value={from} onChange={(_, d) => setFrom(d.value)} />
              </Field>
              <Field label="To" required>
                <Input type="date" value={to} onChange={(_, d) => setTo(d.value)} />
              </Field>
              <Field label="Name" hint="Left empty, it is named after the department and month.">
                <Input value={name} maxLength={120} onChange={(_, d) => setName(d.value)} />
              </Field>
            </div>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || !from || !to || to < from}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => void create()}
            >
              Create period
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function ConflictList({ conflicts }: { conflicts: RosterConflictDto[] }) {
  const styles = useStyles();
  return (
    <ul className={styles.list}>
      {conflicts.map((c) => (
        <li key={`${c.employeeId}-${c.date}-${c.kind}`}>
          <strong>{c.employeeName ?? 'Employee'}</strong>, {formatDateOnly(c.date)}: {c.message}
        </li>
      ))}
    </ul>
  );
}

/**
 * Publishing (ROS-03, ROS-04): the server's review of the period first. A Block (a clash, or a rule HR made binding) must be
 * fixed on the board; warnings and coverage gaps go ahead with the planner's reason, recorded on revision 1.
 */
function PublishDialog({ period, onClose }: { period: RosterPeriodDto; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const refresh = useRefreshRoster();
  const review = useQuery(hrQueries.rosterReview(period.id));
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const blocks = (review.data?.conflicts ?? []).filter((c) => c.severity !== 'Warning');
  const warnings = (review.data?.conflicts ?? []).filter((c) => c.severity === 'Warning');
  const gaps = review.data?.gaps ?? [];
  const needsReason = review.data?.needsReason ?? false;
  const reasonOk = !needsReason || reason.trim().length >= MIN_ROSTER_OVERRIDE_REASON;

  const publish = async () => {
    setBusy(true);
    try {
      await hrApi.publishRosterPeriod(period.id, period.version, needsReason ? reason.trim() : null);
      notify.success('Roster published', `${period.name} is now visible to staff.`);
      refresh();
      onClose();
    } catch (error) {
      if (isApiError(error) && error.code === 'concurrency') {
        notify.warning('The period changed meanwhile', 'It has been reloaded: review it again.');
        refresh();
        onClose();
      } else {
        notify.error(error, 'Could not publish the roster');
        void review.refetch();
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 680 }}>
        <DialogBody>
          <DialogTitle>Publish {period.name}</DialogTitle>
          <DialogContent>
            {review.isLoading ? (
              <LoadingState label="Checking the roster…" />
            ) : review.error ? (
              <ErrorState error={review.error} onRetry={() => void review.refetch()} />
            ) : (
              <div className={styles.stack}>
                {blocks.length > 0 && (
                  <MessageBar intent="error" layout="multiline">
                    <MessageBarBody>
                      <MessageBarTitle>{blocks.length} problem(s) must be fixed before publishing</MessageBarTitle>
                      <ConflictList conflicts={blocks} />
                    </MessageBarBody>
                  </MessageBar>
                )}
                {warnings.length > 0 && (
                  <MessageBar intent="warning" layout="multiline">
                    <MessageBarBody>
                      <MessageBarTitle>{warnings.length} warning(s)</MessageBarTitle>
                      <ConflictList conflicts={warnings} />
                    </MessageBarBody>
                  </MessageBar>
                )}
                {gaps.length > 0 && (
                  <MessageBar intent="warning" layout="multiline">
                    <MessageBarBody>
                      <MessageBarTitle>{gaps.length} shift(s) below the coverage minimum</MessageBarTitle>
                      <ul className={styles.list}>
                        {gaps.map((g) => (
                          <li key={`${g.date}-${g.departmentId}-${g.shiftId}-${g.category}`}>
                            {formatDateOnly(g.date)}, {g.departmentName ?? 'Department'} {g.shiftCode}: {g.rostered} of{' '}
                            {g.required} {g.category.toLowerCase()} staff
                          </li>
                        ))}
                      </ul>
                    </MessageBarBody>
                  </MessageBar>
                )}
                {blocks.length === 0 && warnings.length === 0 && gaps.length === 0 && (
                  <Text>No clashes, rule warnings or coverage gaps. Staff see the roster once it is published.</Text>
                )}
                {needsReason && blocks.length === 0 && (
                  <Field
                    label="Reason for publishing with these warnings and gaps"
                    hint={`At least ${MIN_ROSTER_OVERRIDE_REASON} characters; recorded on the roster's history.`}
                    required
                  >
                    <Textarea value={reason} maxLength={1000} onChange={(_, d) => setReason(d.value)} />
                  </Field>
                )}
              </div>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || !review.data || !review.data.canPublish || !reasonOk}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : <SendRegular />}
              onClick={() => void publish()}
            >
              Publish
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function LockDialog({ period, onClose }: { period: RosterPeriodDto; onClose: () => void }) {
  const notify = useNotify();
  const refresh = useRefreshRoster();
  const [busy, setBusy] = useState(false);

  const lock = async () => {
    setBusy(true);
    try {
      await hrApi.lockRosterPeriod(period.id, period.version);
      notify.success('Roster locked', `${period.name} can no longer change.`);
      refresh();
      onClose();
    } catch (error) {
      notify.error(error, 'Could not lock the roster');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 480 }}>
        <DialogBody>
          <DialogTitle>Lock {period.name}?</DialogTitle>
          <DialogContent>
            Attendance and payroll rely on a locked roster, so nothing in it can change after, not even by a swap.
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : <LockClosedRegular />}
              onClick={() => void lock()}
            >
              Lock roster
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/** Who changed the published roster, when, why, and each cell before and after (ROS-01). */
function HistoryDialog({ period, onClose }: { period: RosterPeriodDto; onClose: () => void }) {
  const styles = useStyles();
  const revisions = useQuery(hrQueries.rosterRevisions(period.id));
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 720 }}>
        <DialogBody>
          <DialogTitle>History of {period.name}</DialogTitle>
          <DialogContent>
            {revisions.isLoading ? (
              <LoadingState label="Loading the history…" />
            ) : revisions.error ? (
              <ErrorState error={revisions.error} onRetry={() => void revisions.refetch()} />
            ) : (revisions.data ?? []).length === 0 ? (
              <EmptyState title="No history yet" description="The history starts when the roster is published." />
            ) : (
              (revisions.data ?? []).map((r) => (
                <div key={r.id} className={styles.revision}>
                  <Text weight="semibold">
                    {r.number}. {ROSTER_REVISION_LABEL[r.kind]}
                  </Text>{' '}
                  <Caption1>
                    by {r.changedByName}, {formatDateTime(r.changedAt)}
                  </Caption1>
                  <div>{r.reason}</div>
                  {r.acknowledged && <Caption1 block>Went ahead with: {r.acknowledged}</Caption1>}
                  {r.changes.length > 0 && (
                    <ul className={styles.list}>
                      {r.changes.map((c, index) => (
                        <li key={index}>
                          {c.employeeName}, {formatDateOnly(c.date)}: {c.before ?? 'nothing'} → {c.after ?? 'nothing'}
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              ))
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose}>Close</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/**
 * Fills a draft period from a rotation pattern (ROS-05): each chosen person starts at a step of the pattern on the first
 * day, and the steps repeat to the last. Days already planned are kept unless the planner chooses to overwrite them.
 */
function RotationDialog({
  period,
  rows,
  onClose,
}: {
  period: RosterPeriodDto;
  rows: RosterBoardRowDto[];
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const refresh = useRefreshRoster();
  const patterns = useQuery(hrQueries.rotations());
  const [patternId, setPatternId] = useState('');
  const [members, setMembers] = useState<Record<string, number>>({});
  const [from, setFrom] = useState(period.fromDate);
  const [to, setTo] = useState(period.toDate);
  const [overwrite, setOverwrite] = useState(false);
  const [busy, setBusy] = useState(false);
  const pattern = (patterns.data ?? []).find((p) => p.id === patternId);
  const chosen = Object.entries(members);

  const apply = async () => {
    if (!pattern) {
      return;
    }
    setBusy(true);
    try {
      const result = await hrApi.applyRotation(period.id, {
        patternId: pattern.id,
        members: chosen.map(([employeeId, startStep]) => ({ employeeId, startStep })),
        from,
        to,
        overwrite,
      });
      notify.success('Rotation applied', `${result.saved} cell(s) planned in ${period.name}.`);
      refresh();
      onClose();
    } catch (error) {
      notify.error(error, 'Could not apply the rotation');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 640 }}>
        <DialogBody>
          <DialogTitle>Apply a rotation to {period.name}</DialogTitle>
          <DialogContent>
            {patterns.isLoading ? (
              <LoadingState label="Loading the rotations…" />
            ) : patterns.error ? (
              <ErrorState error={patterns.error} onRetry={() => void patterns.refetch()} />
            ) : (patterns.data ?? []).length === 0 ? (
              <EmptyState
                title="No rotation patterns"
                description="Add one under Rules, coverage and rotations first."
              />
            ) : (
              <div className={styles.stack}>
                <Field label="Rotation" required>
                  <Select value={patternId} onChange={(_, d) => setPatternId(d.value)}>
                    <option value="">Choose a rotation</option>
                    {(patterns.data ?? []).map((p) => (
                      <option key={p.id} value={p.id}>
                        {p.name}: {p.steps.join(' ')}
                      </option>
                    ))}
                  </Select>
                </Field>
                <Field label="From">
                  <Input type="date" value={from} onChange={(_, d) => setFrom(d.value)} />
                </Field>
                <Field label="To">
                  <Input type="date" value={to} onChange={(_, d) => setTo(d.value)} />
                </Field>
                <Field label="Staff (from the board's page)">
                  {rows.length === 0 ? (
                    <Muted>Nobody of this period&apos;s department is on the board&apos;s page.</Muted>
                  ) : (
                    rows.map((row) => (
                      <div key={row.employeeId} className={styles.member}>
                        <Checkbox
                          checked={row.employeeId in members}
                          onChange={(_, d) =>
                            setMembers((prev) => {
                              const next = { ...prev };
                              if (d.checked) {
                                next[row.employeeId] = 0;
                              } else {
                                delete next[row.employeeId];
                              }
                              return next;
                            })
                          }
                          label={`${row.employeeName} (${row.employeeCode})`}
                        />
                        {row.employeeId in members && pattern && (
                          <Select
                            aria-label={`Starting step for ${row.employeeName}`}
                            size="small"
                            value={String(members[row.employeeId] ?? 0)}
                            onChange={(_, d) => setMembers((prev) => ({ ...prev, [row.employeeId]: Number(d.value) }))}
                          >
                            {pattern.steps.map((step, index) => (
                              <option key={index} value={index}>
                                Starts at step {index + 1} ({step})
                              </option>
                            ))}
                          </Select>
                        )}
                      </div>
                    ))
                  )}
                </Field>
                <Checkbox
                  checked={overwrite}
                  onChange={(_, d) => setOverwrite(Boolean(d.checked))}
                  label="Replace days already planned"
                />
              </div>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || !pattern || chosen.length === 0 || !from || !to || to < from}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : <ArrowRepeatAllRegular />}
              onClick={() => void apply()}
            >
              Apply rotation
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
