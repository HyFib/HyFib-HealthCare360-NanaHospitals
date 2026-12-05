import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Select,
  Spinner,
  Text,
  Textarea,
} from '@fluentui/react-components';
import {
  ArrowSwapRegular,
  CalendarEditRegular,
  CalendarLtrRegular,
  CheckmarkRegular,
  ChevronLeftRegular,
  ChevronRightRegular,
  DismissRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, todayIso } from '@hc360/core';
import { DataTable, Section, StatusBadge, useNotify } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useMemo, useState } from 'react';
import { hrApi, hrKeys, hrQueries, type MyProfileDto, type RosterEntryDto, type RosterSwapDto } from '@/modules/hr/api';
import { ROSTER_SWAP_STATUS_LABEL } from '@/modules/hr/labels';
import { MIN_ROSTER_OVERRIDE_REASON, monthOf, swapText } from '@/modules/hr/roster';
import { SelfServicePage } from '@/modules/hr/SelfServicePage';
import { ShiftChip } from '@/modules/hr/ShiftChip';
import { addDays, addMonths, daysInMonth, formatTimeOfDay, monthLabel } from '@/modules/hr/shared/dates';
import { Muted, Stack, Toolbar } from '@/modules/hr/shared/layout';

export const Route = createFileRoute('/_app/hr/me/roster')({
  component: MyRosterPage,
});

function MyRosterPage() {
  return (
    <SelfServicePage
      title="My roster"
      subtitle="Your published duties; ask a colleague to swap, or HR for a change"
      icon={<CalendarLtrRegular />}
    >
      {(profile) => <MyRoster profile={profile} />}
    </SelfServicePage>
  );
}

/** One day of mine: what I am on, from the published roster. */
interface MyDay {
  date: string;
  entries: RosterEntryDto[];
}

/**
 * The staff member's own roster (ROS-06, ROS-08): only published rosters show (a draft is HR's). A duty still to come can
 * be offered to a colleague in the department in exchange for one of theirs (they agree, then HR approves), or HR can be
 * asked for a change; the requests and their state are listed, with the ones colleagues sent to answer.
 */
function MyRoster({ profile }: { profile: MyProfileDto }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const today = todayIso();
  const [month, setMonth] = useState(monthOf(today));
  const year = Number(month.slice(0, 4));
  const monthNumber = Number(month.slice(5, 7));
  const monthEnd = addDays(month, daysInMonth(year, monthNumber) - 1);
  const roster = useQuery(hrQueries.myRoster(month, monthEnd));
  const swaps = useQuery(hrQueries.mySwaps());
  const [asking, setAsking] = useState<{ entry: RosterEntryDto; kind: 'Swap' | 'Change' } | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const days: MyDay[] = useMemo(() => {
    const byDate = new Map<string, RosterEntryDto[]>();
    for (const entry of roster.data ?? []) {
      byDate.set(entry.date, [...(byDate.get(entry.date) ?? []), entry]);
    }
    return [...byDate.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([date, entries]) => ({ date, entries }));
  }, [roster.data]);

  const answer = async (swap: RosterSwapDto, what: 'accept' | 'decline' | 'cancel') => {
    setBusy(swap.id);
    try {
      await hrApi.myAnswerSwap(swap.id, what, swap.version);
      notify.success(
        what === 'accept' ? 'Swap agreed' : what === 'decline' ? 'Swap declined' : 'Request cancelled',
        what === 'accept' ? 'HR approves it next; you are both told.' : undefined,
      );
      void queryClient.invalidateQueries({ queryKey: hrKeys.me });
    } catch (error) {
      notify.error(error, 'Could not answer the request');
      void queryClient.invalidateQueries({ queryKey: hrKeys.me });
    } finally {
      setBusy(null);
    }
  };

  return (
    <Stack>
      <Section
        title={`Duties in ${monthLabel(year, monthNumber)}`}
        actions={
          <Toolbar spaced={false}>
            <Button
              icon={<ChevronLeftRegular />}
              aria-label="Previous month"
              onClick={() => setMonth(addMonths(month, -1))}
            />
            <Button
              icon={<ChevronRightRegular />}
              aria-label="Next month"
              onClick={() => setMonth(addMonths(month, 1))}
            />
          </Toolbar>
        }
        flush
      >
        <DataTable
          ariaLabel="My duties"
          rows={days}
          loading={roster.isLoading}
          error={roster.error}
          onRetry={() => void roster.refetch()}
          getRowId={(d) => d.date}
          emptyTitle="Nothing published"
          emptyDescription="No published roster has you on duty this month yet."
          columns={[
            { key: 'date', header: 'Day', render: (d) => formatDateOnly(d.date) },
            {
              key: 'duty',
              header: 'Duty',
              render: (d) => (
                <span style={{ display: 'inline-flex', gap: 6, flexWrap: 'wrap' }}>
                  {d.entries.map((r) => (
                    <ShiftChip
                      key={r.id}
                      shift={{
                        code: r.shiftCode,
                        name: r.shiftName,
                        color: r.color,
                        startTime: r.startTime,
                        endTime: r.endTime,
                      }}
                      isWeekOff={r.isWeekOff}
                    />
                  ))}
                </span>
              ),
            },
            {
              key: 'time',
              header: 'Time',
              render: (d) =>
                d.entries
                  .filter((r) => !r.isWeekOff && r.startTime)
                  .map((r) => `${formatTimeOfDay(r.startTime)} to ${formatTimeOfDay(r.endTime)}`)
                  .join(', ') || '—',
            },
          ]}
          rowActions={(d) => {
            const entry = d.entries[0];
            return entry && d.date >= today && d.entries.length === 1 ? (
              <span style={{ display: 'inline-flex', gap: 4 }}>
                <Button size="small" icon={<ArrowSwapRegular />} onClick={() => setAsking({ entry, kind: 'Swap' })}>
                  Ask to swap
                </Button>
                <Button
                  size="small"
                  icon={<CalendarEditRegular />}
                  onClick={() => setAsking({ entry, kind: 'Change' })}
                >
                  Ask for a change
                </Button>
              </span>
            ) : null;
          }}
        />
      </Section>

      <Section title="Swap and change requests" flush>
        <DataTable
          ariaLabel="My swap and change requests"
          rows={swaps.data}
          loading={swaps.isLoading}
          error={swaps.error}
          onRetry={() => void swaps.refetch()}
          getRowId={(s) => s.id}
          emptyTitle="No requests"
          emptyDescription="Requests you send, and those colleagues send you, are listed here."
          columns={[
            {
              key: 'what',
              header: 'Request',
              render: (s) => (
                <>
                  <Text weight="semibold" block>
                    {s.kind === 'Swap'
                      ? s.requesterId === profile.employeeId
                        ? `Swap with ${s.colleagueName ?? 'a colleague'}`
                        : `${s.requesterName} asks you to swap`
                      : 'Change'}
                  </Text>
                  <Caption1>{swapText(s)}</Caption1>
                </>
              ),
            },
            { key: 'reason', header: 'Reason', render: (s) => s.reason },
            { key: 'asked', header: 'Asked', render: (s) => formatDateTime(s.requestedAt), priority: 'low' },
            {
              key: 'status',
              header: 'Status',
              render: (s) => <StatusBadge status={s.status} label={ROSTER_SWAP_STATUS_LABEL[s.status]} />,
            },
          ]}
          rowActions={(s) => {
            if (s.status !== 'AwaitingColleague') {
              return null;
            }
            return s.colleagueId === profile.employeeId ? (
              <span style={{ display: 'inline-flex', gap: 4 }}>
                <Button
                  size="small"
                  appearance="primary"
                  icon={<CheckmarkRegular />}
                  disabled={busy !== null}
                  onClick={() => void answer(s, 'accept')}
                >
                  Agree
                </Button>
                <Button
                  size="small"
                  icon={<DismissRegular />}
                  disabled={busy !== null}
                  onClick={() => void answer(s, 'decline')}
                >
                  Decline
                </Button>
              </span>
            ) : (
              <Button
                size="small"
                icon={<DismissRegular />}
                disabled={busy !== null}
                onClick={() => void answer(s, 'cancel')}
              >
                Cancel request
              </Button>
            );
          }}
        />
      </Section>

      {asking && (
        <AskDialog
          entry={asking.entry}
          kind={asking.kind}
          myRoster={roster.data ?? []}
          onClose={() => setAsking(null)}
        />
      )}
    </Stack>
  );
}

/**
 * Asks to swap a duty with a colleague's (from the published duties of colleagues in the department, a month either side),
 * or HR for a change of it to another shift of one's roster, or a week off.
 */
function AskDialog({
  entry,
  kind,
  myRoster,
  onClose,
}: {
  entry: RosterEntryDto;
  kind: 'Swap' | 'Change';
  myRoster: RosterEntryDto[];
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const colleagues = useQuery({
    ...hrQueries.myColleagues(entry.date, addDays(entry.date, 14)),
    enabled: kind === 'Swap',
  });
  const shifts = useMemo(() => {
    const seen = new Map<string, string>();
    for (const r of myRoster) {
      if (r.shiftId && r.shiftId !== entry.shiftId) {
        seen.set(r.shiftId, `${r.shiftCode ?? ''} ${r.shiftName ?? ''}`.trim());
      }
    }
    return [...seen.entries()];
  }, [myRoster, entry.shiftId]);
  const [choice, setChoice] = useState('');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const reasonOk = reason.trim().length >= MIN_ROSTER_OVERRIDE_REASON;
  const describe = entry.isWeekOff ? 'week off' : `${entry.shiftCode ?? ''} ${entry.shiftName ?? ''}`.trim();

  const send = async () => {
    setBusy(true);
    try {
      await hrApi.myAskSwap({
        kind,
        entryId: entry.id,
        colleagueEntryId: kind === 'Swap' ? choice : null,
        shiftId: kind === 'Change' && choice !== 'off' ? choice : null,
        weekOff: kind === 'Change' && choice === 'off',
        reason: reason.trim(),
      });
      notify.success(
        kind === 'Swap' ? 'Swap asked for' : 'Change asked for',
        kind === 'Swap' ? 'Your colleague is told; HR approves once they agree.' : 'HR decides; you are told.',
      );
      void queryClient.invalidateQueries({ queryKey: hrKeys.me });
      onClose();
    } catch (error) {
      notify.error(error, 'Could not send the request');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <DialogBody>
          <DialogTitle>
            {kind === 'Swap' ? 'Ask to swap' : 'Ask for a change'}: {formatDateOnly(entry.date)}, {describe}
          </DialogTitle>
          <DialogContent>
            <Stack>
              {kind === 'Swap' ? (
                colleagues.isLoading ? (
                  <Spinner size="tiny" label="Loading your colleagues' duties…" />
                ) : (colleagues.data ?? []).length === 0 ? (
                  <Muted block>No colleague in your department has a published duty in the next two weeks.</Muted>
                ) : (
                  <Field label="Swap with" required>
                    <Select value={choice} onChange={(_, d) => setChoice(d.value)}>
                      <option value="">Choose a colleague&apos;s duty</option>
                      {(colleagues.data ?? []).map((c) => (
                        <option key={c.entryId} value={c.entryId}>
                          {c.employeeName}: {formatDateOnly(c.date)}, {c.duty}
                        </option>
                      ))}
                    </Select>
                  </Field>
                )
              ) : (
                <Field label="Change to" required>
                  <Select value={choice} onChange={(_, d) => setChoice(d.value)}>
                    <option value="">Choose</option>
                    {!entry.isWeekOff && <option value="off">A week off</option>}
                    {shifts.map(([id, label]) => (
                      <option key={id} value={id}>
                        {label}
                      </option>
                    ))}
                  </Select>
                </Field>
              )}
              <Field
                label="Reason"
                hint={`At least ${MIN_ROSTER_OVERRIDE_REASON} characters; your colleague and HR see it.`}
                required
              >
                <Textarea value={reason} maxLength={500} onChange={(_, d) => setReason(d.value)} />
              </Field>
            </Stack>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || !choice || !reasonOk}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => void send()}
            >
              Send request
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
