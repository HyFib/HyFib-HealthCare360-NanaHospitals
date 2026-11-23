import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  tokens,
} from '@fluentui/react-components';
import { CalendarArrowRightRegular, DismissCircleRegular, SendRegular } from '@fluentui/react-icons';
import { formatDateTime } from '@hc360/core';
import { ErrorState, LoadingState, Pagination, StatusBadge, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import {
  schedulingApi,
  schedulingKeys,
  schedulingQueries,
  STRANDED_PAGE_SIZE,
  type AffectedAppointment,
  type AppointmentDetail,
  type AppointmentStatus,
  type StrandedPatient,
  type StrandedSource,
} from './api';
import { isOpen } from './appointmentRules';
import { CancelAppointmentDialog } from './CancelAppointmentDialog';
import { appointmentStatusText } from './labels';
import { RescheduleDialog } from './RescheduleDialog';
import { useNow } from './useNow';

const useStyles = makeStyles({
  list: { maxHeight: '50vh', overflowY: 'auto' },
  muted: { color: tokens.colorNeutralForeground3 },
  actions: { display: 'flex', gap: '4px', justifyContent: 'flex-end' },
});

/**
 * Appointments a schedule change leaves without a doctor (inside new leave/blocked time, or that no session of the doctor
 * covers any more). The desk moves or cancels each one here; nothing is changed automatically. For a leave or block
 * (<paramref name="exceptionId"/>), the weekly session bookings were taken from (<paramref name="scheduleId"/>) or a
 * doctor's extra sessions (<paramref name="extraSessionsOf"/>), staff who manage bookings or schedules see every booking it
 * strands, page by page, its time passed or not, until each is moved or cancelled: who was told by SMS and WhatsApp, with a
 * link to choose another time, when, and each booking's own messages, or when they are to be; those who manage bookings
 * move them and tell any a message did not reach, and the others read the list and ask the front office. With no list
 * (after a change to the sessions), it shows the bookings as the save returned them, and when their patients are to be
 * told (<paramref name="toTell"/>, <paramref name="tellAt"/>). The dialog opens for a list with no bookings of its own,
 * from its row, to come back to it.
 */
export function AffectedAppointmentsDialog({
  affected,
  exceptionId = null,
  scheduleId = null,
  extraSessionsOf = null,
  toTell = 0,
  tellAt = null,
  onClose,
}: {
  affected: AffectedAppointment[] | null;
  exceptionId?: string | null;
  scheduleId?: string | null;
  extraSessionsOf?: string | null;
  toTell?: number;
  tellAt?: string | null;
  onClose: () => void;
}) {
  const canManage = usePermission('scheduling.appointments.manage');
  const canManageSchedules = usePermission('scheduling.schedules.manage');
  const source: StrandedSource | null =
    exceptionId !== null
      ? { kind: 'exception', id: exceptionId }
      : scheduleId !== null
        ? { kind: 'schedule', id: scheduleId }
        : extraSessionsOf !== null
          ? { kind: 'extra', id: extraSessionsOf }
          : null;
  // Every list is open to those who move the bookings, and to those who change the schedules, to read.
  const stranded = source !== null && (canManage || canManageSchedules);
  const open = affected !== null && (affected.length > 0 || stranded);
  return (
    <Dialog open={open} onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface style={{ maxWidth: 820, width: '100%' }}>
        {open &&
          (stranded && source ? (
            <StrandedContent
              key={`${source.kind}:${source.id}`}
              source={source}
              canMove={canManage}
              onClose={onClose}
            />
          ) : (
            <AffectedContent
              key={affected.map((a) => a.id).join(',')}
              affected={affected}
              toTell={toTell}
              tellAt={tellAt}
              onClose={onClose}
            />
          ))}
      </DialogSurface>
    </Dialog>
  );
}

/** What the desk does with one booking: move or cancel it, after reading it again (it may have been handled since). */
function useHandling(onDone: () => void) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [statuses, setStatuses] = useState<Record<string, AppointmentStatus>>({});
  const [loadingId, setLoadingId] = useState<string | null>(null);
  const [dialog, setDialog] = useState<{ kind: 'reschedule' | 'cancel'; appointment: AppointmentDetail } | null>(null);

  const start = async (kind: 'reschedule' | 'cancel', id: string) => {
    setLoadingId(id);
    try {
      const detail = await queryClient.fetchQuery({ ...schedulingQueries.appointment(id), staleTime: 0 });
      setStatuses((s) => ({ ...s, [id]: detail.status }));
      if (isOpen(detail.status)) {
        setDialog({ kind, appointment: detail });
      } else {
        notify.info(
          'Already handled',
          `This appointment is now ${appointmentStatusText[detail.status].label.toLowerCase()}.`,
        );
      }
    } catch (error) {
      notify.error(error, 'Could not open the appointment');
    } finally {
      setLoadingId(null);
    }
  };

  const finish = async () => {
    const id = dialog?.appointment.id;
    setDialog(null);
    if (id) {
      try {
        const detail = await queryClient.fetchQuery({ ...schedulingQueries.appointment(id), staleTime: 0 });
        setStatuses((s) => ({ ...s, [id]: detail.status }));
      } catch {
        // The row keeps its previous status; the desk can refresh the appointment list.
      }
      onDone();
    }
  };

  const dialogs = (
    <>
      <RescheduleDialog
        appointment={dialog?.kind === 'reschedule' ? dialog.appointment : null}
        onClose={() => void finish()}
      />
      <CancelAppointmentDialog
        appointment={dialog?.kind === 'cancel' ? dialog.appointment : null}
        onClose={() => void finish()}
      />
    </>
  );
  return { statuses, loadingId, start, dialogs };
}

function RowActions({
  id,
  status,
  loadingId,
  start,
}: {
  id: string;
  status: AppointmentStatus;
  loadingId: string | null;
  start: (kind: 'reschedule' | 'cancel', id: string) => Promise<void>;
}) {
  const styles = useStyles();
  if (!isOpen(status)) {
    return null;
  }
  return (
    <div className={styles.actions}>
      {loadingId === id ? (
        <Spinner size="tiny" aria-label="Loading…" />
      ) : (
        <>
          <Button size="small" icon={<CalendarArrowRightRegular />} onClick={() => void start('reschedule', id)}>
            Reschedule
          </Button>
          <Button
            size="small"
            appearance="subtle"
            icon={<DismissCircleRegular />}
            onClick={() => void start('cancel', id)}
          >
            Cancel
          </Button>
        </>
      )}
    </div>
  );
}

/**
 * The bookings a change to the doctor's sessions strands, as the save returned them, and when their patients are to be
 * told: ten minutes after the change, so a replacement session added meanwhile keeps them from being told.
 */
function AffectedContent({
  affected,
  toTell,
  tellAt,
  onClose,
}: {
  affected: AffectedAppointment[];
  toTell: number;
  tellAt: string | null;
  onClose: () => void;
}) {
  const styles = useStyles();
  const canManage = usePermission('scheduling.appointments.manage');
  const { statuses, loadingId, start, dialogs } = useHandling(() => undefined);
  const pending = affected.filter((a) => isOpen(statuses[a.id] ?? a.status)).length;

  return (
    <>
      <DialogBody>
        <DialogTitle>
          {affected.length === 1 ? '1 appointment needs a new time' : `${affected.length} appointments need a new time`}
          <Caption1 block className={styles.muted}>
            These bookings fall outside the doctor's sessions after this change. Move or cancel each one here, or later
            from its list on the schedules screen; the patient gets an SMS/WhatsApp when it is moved or cancelled.
          </Caption1>
        </DialogTitle>
        <DialogContent>
          <div className={styles.list}>
            <Table size="small" aria-label="Appointments affected by the change">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>When</TableHeaderCell>
                  <TableHeaderCell>Patient</TableHeaderCell>
                  <TableHeaderCell>Status</TableHeaderCell>
                  {canManage && <TableHeaderCell aria-label="Actions" />}
                </TableRow>
              </TableHeader>
              <TableBody>
                {affected.map((a) => {
                  const status = statuses[a.id] ?? a.status;
                  const text = appointmentStatusText[status];
                  return (
                    <TableRow key={a.id}>
                      <TableCell>
                        <Text>{formatDateTime(a.startsAt)}</Text>
                        <Caption1 block className={styles.muted}>
                          {a.number}
                        </Caption1>
                      </TableCell>
                      <TableCell>
                        <Text>{a.patientName}</Text>
                        {a.phoneMasked && (
                          <Caption1 block className={styles.muted}>
                            {a.phoneMasked}
                          </Caption1>
                        )}
                      </TableCell>
                      <TableCell>
                        <StatusBadge status={status} tone={text.tone} label={text.label} />
                      </TableCell>
                      {canManage && (
                        <TableCell>
                          <RowActions id={a.id} status={status} loadingId={loadingId} start={start} />
                        </TableCell>
                      )}
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </div>
          {toTell > 0 && tellAt && (
            <MessageBar intent="info" layout="multiline" style={{ marginTop: 8 }}>
              <MessageBarBody>
                <MessageBarTitle>
                  {toTell === 1
                    ? `1 patient will be told at ${formatDateTime(tellAt)}`
                    : `${toTell} patients will be told at ${formatDateTime(tellAt)}`}
                </MessageBarTitle>
                By SMS/WhatsApp, that the doctor is not available, with a link to choose another time, unless a session
                covers their booking again before then. If the session's hours only moved, add the new session now.
              </MessageBarBody>
            </MessageBar>
          )}
          {!canManage && (
            <MessageBar intent="warning" style={{ marginTop: 8 }}>
              <MessageBarBody>Ask the front office to move these appointments.</MessageBarBody>
            </MessageBar>
          )}
        </DialogContent>
        <DialogActions>
          <Caption1 className={styles.muted}>{pending === 0 ? 'All handled.' : `${pending} still to handle`}</Caption1>
          <Button appearance="primary" onClick={onClose}>
            {pending === 0 ? 'Done' : 'Handle later'}
          </Button>
        </DialogActions>
      </DialogBody>
      {dialogs}
    </>
  );
}

/**
 * Every booking a leave or block strands, or that changes to the doctor's sessions left without one (taken from a weekly
 * session, or given by the doctor's extra sessions), from the server, page by page, with who was told about theirs. Staff
 * who manage bookings (<paramref name="canMove"/>) move, cancel and tell from here; others read it.
 */
function StrandedContent({
  source,
  canMove,
  onClose,
}: {
  source: StrandedSource;
  canMove: boolean;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const stranded = useQuery(schedulingQueries.stranded(source, page));
  // A booking moved or cancelled leaves the list: every page is read again, and so is the list of sessions with bookings
  // to move on the schedules screen.
  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: schedulingKeys.stranded(source) });
    void queryClient.invalidateQueries({ queryKey: schedulingKeys.strandedSessions });
  };
  const { statuses, loadingId, start, dialogs } = useHandling(refresh);
  const tell = useMutation({
    mutationFn: () => schedulingApi.notifyStranded(source, page),
    onSuccess: (result) => {
      queryClient.setQueryData(schedulingQueries.stranded(source, page).queryKey, result);
      refresh();
      notify.success(
        'Patients told',
        'The patients not told before were told the doctor is not available, with a link to choose another time.',
      );
    },
    onError: (error) => notify.error(error, 'Could not tell the patients'),
  });

  const data = stranded.data;
  const total = data?.totalCount ?? 0;
  return (
    <>
      <DialogBody>
        <DialogTitle>
          {data === undefined
            ? 'Appointments the doctor is away for'
            : total === 1
              ? '1 appointment needs a new time'
              : `${total} appointments need a new time`}
          <Caption1 block className={styles.muted}>
            {source.kind === 'exception'
              ? 'The doctor is away for these bookings. Their patients are told by SMS/WhatsApp when the leave is saved, with a link to choose another time, and get no reminders while it lasts.'
              : source.kind === 'schedule'
                ? 'No session of the doctor covers these bookings any more. Their patients are told by SMS/WhatsApp ten minutes after the change, unless a session covers their booking again by then, with a link to choose another time, and get no reminders.'
                : "No session of the doctor covers these bookings, which the doctor's extra sessions gave, any more: the extra session was withdrawn or cut. Their patients are told by SMS/WhatsApp ten minutes after the change, unless a session covers their booking again by then, with a link to choose another time, and get no reminders."}{' '}
            Move or cancel each one here, those whose time has passed too: a booking leaves this list once it is moved
            or cancelled, or the doctor is there for it again.
          </Caption1>
        </DialogTitle>
        <DialogContent>
          {stranded.isLoading ? (
            <LoadingState />
          ) : stranded.error ? (
            <ErrorState error={stranded.error} onRetry={() => void stranded.refetch()} />
          ) : data && data.patients.length === 0 ? (
            <Text>No booking needs a new time any more.</Text>
          ) : (
            data && (
              <>
                <div className={styles.list}>
                  <Table size="small" aria-label="Appointments the doctor is away for">
                    <TableHeader>
                      <TableRow>
                        <TableHeaderCell>When</TableHeaderCell>
                        <TableHeaderCell>Patient</TableHeaderCell>
                        <TableHeaderCell>Status</TableHeaderCell>
                        <TableHeaderCell>Told</TableHeaderCell>
                        {canMove && <TableHeaderCell aria-label="Actions" />}
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {data.patients.map((p) => {
                        const status = statuses[p.appointmentId] ?? p.status;
                        const text = appointmentStatusText[status];
                        return (
                          <TableRow key={p.appointmentId}>
                            <TableCell>
                              <Text>{formatDateTime(p.startsAt)}</Text>
                              <Caption1 block className={styles.muted}>
                                {p.number}
                              </Caption1>
                            </TableCell>
                            <TableCell>
                              <Text>{p.patientName}</Text>
                              {p.phoneMasked && (
                                <Caption1 block className={styles.muted}>
                                  {p.phoneMasked}
                                </Caption1>
                              )}
                            </TableCell>
                            <TableCell>
                              <StatusBadge status={status} tone={text.tone} label={text.label} />
                            </TableCell>
                            <TableCell>
                              <ToldCell row={p} />
                            </TableCell>
                            {canMove && (
                              <TableCell>
                                <RowActions id={p.appointmentId} status={status} loadingId={loadingId} start={start} />
                              </TableCell>
                            )}
                          </TableRow>
                        );
                      })}
                    </TableBody>
                  </Table>
                </div>
                {total > STRANDED_PAGE_SIZE && (
                  <Pagination page={page} pageSize={STRANDED_PAGE_SIZE} totalCount={total} onPageChange={setPage} />
                )}
              </>
            )
          )}
          {data && !data.smsReady && data.smsNote && (
            <MessageBar intent="warning" layout="multiline" style={{ marginTop: 8 }}>
              <MessageBarBody>
                <MessageBarTitle>WhatsApp only</MessageBarTitle>
                {data.smsNote}
              </MessageBarBody>
            </MessageBar>
          )}
          {!canMove && total > 0 && (
            <MessageBar intent="warning" style={{ marginTop: 8 }}>
              <MessageBarBody>Ask the front office to move these appointments.</MessageBarBody>
            </MessageBar>
          )}
        </DialogContent>
        <DialogActions>
          <Caption1 className={styles.muted}>{total === 0 ? 'All handled.' : `${total} still to handle`}</Caption1>
          {canMove && data && data.waitingToBeTold > 0 && (
            <Button icon={<SendRegular />} disabled={tell.isPending} onClick={() => tell.mutate()}>
              {data.waitingToBeTold === 1
                ? 'Tell 1 patient by SMS/WhatsApp'
                : `Tell ${data.waitingToBeTold} patients by SMS/WhatsApp`}
            </Button>
          )}
          <Button appearance="primary" onClick={onClose}>
            {total === 0 ? 'Done' : 'Handle later'}
          </Button>
        </DialogActions>
      </DialogBody>
      {dialogs}
    </>
  );
}

const CHANNEL: Record<string, string> = { Sms: 'SMS', WhatsApp: 'WhatsApp', Email: 'e-mail' };

/**
 * "Told 22 Nov 2026, 10:42 · SMS, WhatsApp" (this booking's own messages), what went wrong on a channel, when the patient
 * is to be told (a session change's wait), why they cannot be told by message, or that the booking's time has passed.
 */
function ToldCell({ row }: { row: StrandedPatient }) {
  const styles = useStyles();
  const now = useNow();
  const passed = row.timePassed ? (
    <Caption1 block className={styles.muted}>
      Time passed: book a new appointment
    </Caption1>
  ) : null;
  if (row.notToldReason) {
    return <Caption1>{row.notToldReason}</Caption1>;
  }
  if (!row.toldAt && row.tellAt) {
    return new Date(row.tellAt).getTime() > now ? (
      <Text>To be told {formatDateTime(row.tellAt)}</Text>
    ) : (
      <Caption1 className={styles.muted}>Being told · messages on their way</Caption1>
    );
  }
  if (!row.toldAt) {
    return passed ?? <Caption1 className={styles.muted}>Not told yet</Caption1>;
  }
  const problems = row.notices.filter(
    (n) => n.status === 'Failed' || n.status === 'Skipped' || n.status === 'Suppressed',
  );
  return (
    <>
      <Text>
        Told {formatDateTime(row.toldAt)} ·{' '}
        {row.notices.length > 0
          ? row.notices.map((n) => CHANNEL[n.channel] ?? n.channel).join(', ')
          : 'messages on their way'}
      </Text>
      {problems.map((n) => (
        <Caption1 key={n.channel} block className={styles.muted}>
          {CHANNEL[n.channel] ?? n.channel}: {n.status.toLowerCase()}
          {n.error ? ` (${n.error})` : ''}
        </Caption1>
      ))}
      {passed}
    </>
  );
}
