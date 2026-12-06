import {
  Badge,
  Body1,
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  DrawerBody,
  DrawerHeader,
  DrawerHeaderTitle,
  Field,
  makeStyles,
  OverlayDrawer,
  Spinner,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { DismissRegular } from '@fluentui/react-icons';
import { formatDateTime } from '@hc360/core';
import { ErrorState, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { PriorityBadge, StatusBadge } from './badges';
import { ACTION_LABEL, formatMinutes, taskKeys, taskQueries, tasksApi, type TaskDetail } from './api';

const useStyles = makeStyles({
  body: { display: 'flex', flexDirection: 'column', gap: '16px' },
  facts: { display: 'grid', gridTemplateColumns: 'max-content 1fr', gap: '4px 16px' },
  muted: { color: tokens.colorNeutralForeground3 },
  actions: { display: 'flex', gap: '8px', flexWrap: 'wrap' },
  list: { display: 'flex', flexDirection: 'column', gap: '8px', margin: 0, padding: 0, listStyle: 'none' },
  line: { borderLeft: `2px solid ${tokens.colorNeutralStroke2}`, paddingLeft: '10px' },
});

type Asking = 'block' | 'complete' | 'cancel' | 'reopen';

const ASKING: Record<Asking, { title: string; label: string; required: boolean; confirm: string }> = {
  block: { title: 'Block task', label: 'Why is it blocked?', required: true, confirm: 'Block' },
  complete: { title: 'Complete task', label: 'Note (optional)', required: false, confirm: 'Complete' },
  cancel: { title: 'Cancel task', label: 'Why is it cancelled?', required: true, confirm: 'Cancel task' },
  reopen: { title: 'Reopen task', label: 'Why is it reopened?', required: true, confirm: 'Reopen' },
};

/**
 * One task: what it is, who has it, how long it waited, every change to it and the comments on it. The server says what
 * the user may do (canWork, canCancel, canReopen, canManage), so the buttons shown are the ones that will be accepted.
 */
export function TaskDrawer({ taskId, onClose }: { taskId: string; onClose: () => void }) {
  const styles = useStyles();
  const detail = useQuery(taskQueries.detail(taskId));
  return (
    <OverlayDrawer open position="end" size="medium" onOpenChange={(_, d) => !d.open && onClose()}>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={<Button appearance="subtle" aria-label="Close" icon={<DismissRegular />} onClick={onClose} />}
        >
          {detail.data?.task.title ?? 'Task'}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        {detail.isLoading && <Spinner label="Loading..." />}
        {detail.error && <ErrorState error={detail.error} onRetry={() => void detail.refetch()} />}
        {detail.data && (
          <div className={styles.body}>
            <TaskFacts detail={detail.data} />
            <TaskActions detail={detail.data} />
            <Comments detail={detail.data} />
            <History detail={detail.data} />
          </div>
        )}
      </DrawerBody>
    </OverlayDrawer>
  );
}

function TaskFacts({ detail }: { detail: TaskDetail }) {
  const styles = useStyles();
  const t = detail.task;
  return (
    <div>
      <div className={styles.actions}>
        <StatusBadge status={t.status} />
        <PriorityBadge priority={t.priority} />
        {t.isOverdue && (
          <Badge color="danger" appearance="tint">
            Overdue
          </Badge>
        )}
        {t.escalationLevel > 0 && (
          <Badge color="warning" appearance="tint">
            Escalated (level {t.escalationLevel})
          </Badge>
        )}
      </div>
      {detail.description && <Body1 block>{detail.description}</Body1>}
      <dl className={styles.facts}>
        <Text weight="semibold">Assigned to</Text>
        <Text>{t.assigneeName ?? (t.assigneeRole ? `${t.assigneeRole} queue` : 'Nobody')}</Text>
        {t.patientName && (
          <>
            <Text weight="semibold">Patient</Text>
            <Text>{[t.uhid, t.patientName].filter(Boolean).join(' · ')}</Text>
          </>
        )}
        <Text weight="semibold">Opened</Text>
        <Text>{formatDateTime(t.openedAt)}</Text>
        <Text weight="semibold">Due</Text>
        <Text>{t.dueAt ? formatDateTime(t.dueAt) : 'No due time'}</Text>
        <Text weight="semibold">Waited</Text>
        <Text>{formatMinutes(detail.waitMinutes)}</Text>
        {detail.turnaroundMinutes !== null && (
          <>
            <Text weight="semibold">Turnaround</Text>
            <Text>{formatMinutes(detail.turnaroundMinutes)}</Text>
          </>
        )}
        {detail.blockedReason && (
          <>
            <Text weight="semibold">Blocked because</Text>
            <Text>{detail.blockedReason}</Text>
          </>
        )}
        {detail.cancelReason && (
          <>
            <Text weight="semibold">Cancelled because</Text>
            <Text>{detail.cancelReason}</Text>
          </>
        )}
      </dl>
    </div>
  );
}

function TaskActions({ detail }: { detail: TaskDetail }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState<Asking | null>(null);
  const id = detail.task.id;
  const status = detail.task.status;
  const open = status === 'Open' || status === 'InProgress' || status === 'Blocked';

  const refresh = () => void queryClient.invalidateQueries({ queryKey: taskKeys.all });
  const act = useMutation({
    mutationFn: (run: () => Promise<unknown>) => run(),
    onSuccess: refresh,
    onError: (error) => notify.error(error, 'Could not change the task'),
  });

  if (!detail.canWork && !detail.canManage && !detail.canCancel && !detail.canReopen) {
    return null;
  }
  return (
    <>
      <div className={styles.actions}>
        {detail.canWork && open && status !== 'InProgress' && (
          <Button appearance="primary" disabled={act.isPending} onClick={() => act.mutate(() => tasksApi.start(id))}>
            {status === 'Blocked' ? 'Resume' : 'Start'}
          </Button>
        )}
        {detail.canWork && open && status === 'Open' && !detail.task.assigneeUserId && (
          <Button disabled={act.isPending} onClick={() => act.mutate(() => tasksApi.claim(id))}>
            Take it
          </Button>
        )}
        {detail.canWork && (status === 'InProgress' || status === 'Open') && (
          <Button onClick={() => setAsking('block')}>Block</Button>
        )}
        {detail.canWork && (status === 'InProgress' || status === 'Open') && (
          <Button onClick={() => setAsking('complete')}>Complete</Button>
        )}
        {detail.canCancel && open && <Button onClick={() => setAsking('cancel')}>Cancel task</Button>}
        {detail.canReopen && !open && <Button onClick={() => setAsking('reopen')}>Reopen</Button>}
      </div>
      {asking && (
        <ReasonDialog
          kind={asking}
          onClose={() => setAsking(null)}
          onConfirm={async (text) => {
            const run =
              asking === 'block'
                ? () => tasksApi.block(id, text)
                : asking === 'complete'
                  ? () => tasksApi.complete(id, text || null)
                  : asking === 'cancel'
                    ? () => tasksApi.cancel(id, text)
                    : () => tasksApi.reopen(id, text);
            await act.mutateAsync(run);
            setAsking(null);
          }}
        />
      )}
    </>
  );
}

function ReasonDialog({
  kind,
  onClose,
  onConfirm,
}: {
  kind: Asking;
  onClose: () => void;
  onConfirm: (text: string) => Promise<void>;
}) {
  const spec = ASKING[kind];
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const valid = !spec.required || text.trim().length > 0;
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{spec.title}</DialogTitle>
          <DialogContent>
            <Field label={spec.label} required={spec.required}>
              <Textarea value={text} onChange={(_, d) => setText(d.value)} maxLength={500} rows={3} />
            </Field>
          </DialogContent>
          <DialogActions>
            <Button appearance="secondary" onClick={onClose} disabled={busy}>
              Back
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || busy}
              onClick={() => {
                setBusy(true);
                onConfirm(text.trim())
                  .catch(() => undefined)
                  .finally(() => setBusy(false));
              }}
            >
              {spec.confirm}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function Comments({ detail }: { detail: TaskDetail }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [text, setText] = useState('');
  const add = useMutation({
    mutationFn: () => tasksApi.comment(detail.task.id, text.trim()),
    onSuccess: () => {
      setText('');
      void queryClient.invalidateQueries({ queryKey: taskKeys.detail(detail.task.id) });
    },
    onError: (error) => notify.error(error, 'Could not add the comment'),
  });
  return (
    <section aria-label="Comments">
      <Text weight="semibold" block>
        Comments
      </Text>
      <ul className={styles.list}>
        {detail.comments.map((c) => (
          <li key={c.id} className={styles.line}>
            <Body1 block>{c.text}</Body1>
            <Caption1 className={styles.muted}>
              {c.byName ?? 'System'} · {formatDateTime(c.at)}
            </Caption1>
          </li>
        ))}
      </ul>
      <Field label="Add a comment">
        <Textarea value={text} onChange={(_, d) => setText(d.value)} maxLength={1000} rows={2} />
      </Field>
      <Button disabled={!text.trim() || add.isPending} onClick={() => add.mutate()}>
        Add comment
      </Button>
    </section>
  );
}

function History({ detail }: { detail: TaskDetail }) {
  const styles = useStyles();
  return (
    <section aria-label="History">
      <Text weight="semibold" block>
        History
      </Text>
      <ul className={styles.list}>
        {detail.history.map((h, i) => (
          <li key={`${h.at}-${i}`} className={styles.line}>
            <Body1 block>
              {ACTION_LABEL[h.action]}
              {h.detail ? ` - ${h.detail}` : ''}
            </Body1>
            <Caption1 className={styles.muted}>
              {h.byName ?? 'System'} · {formatDateTime(h.at)}
            </Caption1>
          </li>
        ))}
      </ul>
    </section>
  );
}
