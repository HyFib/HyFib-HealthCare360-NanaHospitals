import {
  Button,
  Caption1,
  Checkbox,
  Field,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Text,
  tokens,
} from '@fluentui/react-components';
import { PrintRegular, SendRegular } from '@fluentui/react-icons';
import { formatDateTime } from '@hc360/core';
import { ConfirmDialog, DataTable, FilterBar, useNotify, WholeText } from '@hc360/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import {
  ADVANCE_MESSAGE_LABEL,
  ADVANCE_MESSAGE_STATUSES,
  advanceMessages,
  holdAdvanceMessage,
  REMIND_EVERY,
  sendAdvanceMessages,
  setAdvanceMessageInterval,
  type AdvanceMessageStatus,
  type IpAdvanceMessageItem,
} from './advancesApi';
import { useBillingPrint, useRefreshBilling } from './hooks';
import { modeSummaryLabel } from './labels';
import { Amount, ReasonDialog } from './ui';

/** The most the server sends in one request. */
const PAGE_SIZE = 50;

/**
 * The receipts of IP advances waiting to go on WhatsApp (Nana Hospitals, 22 Dec 2026): someone who did not take the money
 * checks each one, then sends it or holds it back with a reason. They are told every hour how many wait.
 */
export function AdvanceMessages() {
  const notify = useNotify();
  const refresh = useRefreshBilling();
  const { printReceiptById } = useBillingPrint();
  const [status, setStatus] = useState<AdvanceMessageStatus>('Waiting');
  const [page, setPage] = useState(1);
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set());
  const [confirming, setConfirming] = useState(false);
  const [holding, setHolding] = useState<IpAdvanceMessageItem | null>(null);
  const list = useQuery(advanceMessages({ status, page, pageSize: PAGE_SIZE }));
  const rows = list.data?.items ?? [];
  const open = rows.filter((m) => status !== 'Sent' && !m.takenByMe);
  // Only what is on screen is sent: a receipt someone else sent meanwhile is off the list, and off the choice.
  const sending = open.filter((m) => chosen.has(m.advance.id));

  const show = (next: AdvanceMessageStatus) => {
    setStatus(next);
    setPage(1);
    setChosen(new Set());
  };
  const toggle = (id: string, on: boolean) =>
    setChosen((prev) => {
      const next = new Set(prev);
      if (on) {
        next.add(id);
      } else {
        next.delete(id);
      }
      return next;
    });

  const send = useMutation({
    mutationFn: () => sendAdvanceMessages(sending.map((m) => m.advance.id)),
    onSuccess: async ({ sent, notSent }) => {
      setChosen(new Set());
      if (sent > 0) {
        notify.success(`${sent} receipt${sent === 1 ? '' : 's'} sent to WhatsApp`);
      }
      if (notSent.length > 0) {
        notify.warning(`${notSent.length} not sent`, notSent.map((n) => `${n.receiptNumber}: ${n.reason}`).join(' '));
      }
      await refresh();
    },
    onError: (error) => notify.error(error, 'Could not send the receipts'),
    onSettled: () => setConfirming(false),
  });
  const hold = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) => holdAdvanceMessage(id, reason),
    onSuccess: async () => {
      setHolding(null);
      await refresh();
    },
    onError: (error) => notify.error(error, 'Could not hold the receipt'),
  });
  const interval = useMutation({
    mutationFn: setAdvanceMessageInterval,
    onError: (error) => notify.error(error, 'Could not change the time'),
    onSettled: refresh,
  });

  return (
    <>
      <div style={{ padding: '0 16px 12px' }}>
        {list.data && !list.data.inUse && (
          <MessageBar intent="warning">
            <MessageBarBody>
              <MessageBarTitle>WhatsApp receipts are switched off.</MessageBarTitle>
              New advances do not wait here until the “Payment receipt” message for WhatsApp is switched on in
              Administration › Notification templates.
            </MessageBarBody>
          </MessageBar>
        )}
        <FilterBar>
          <Field label="Show">
            <Select value={status} onChange={(_, d) => show(d.value as AdvanceMessageStatus)}>
              {ADVANCE_MESSAGE_STATUSES.map((s) => (
                <option key={s} value={s}>
                  {ADVANCE_MESSAGE_LABEL[s]}
                </option>
              ))}
            </Select>
          </Field>
          <Field label="Remind to check every">
            <Select
              value={String(list.data?.everyMinutes ?? 60)}
              disabled={!list.data || interval.isPending}
              onChange={(_, d) =>
                interval.mutate({ everyMinutes: Number(d.value), version: list.data?.intervalVersion ?? null })
              }
            >
              {REMIND_EVERY.map(({ minutes, label }) => (
                <option key={minutes} value={minutes}>
                  {label}
                </option>
              ))}
            </Select>
          </Field>
          {status !== 'Sent' && (
            <>
              <Checkbox
                label="Choose all"
                disabled={open.length === 0}
                checked={sending.length === 0 ? false : sending.length === open.length ? true : 'mixed'}
                onChange={(_, d) => setChosen(d.checked === true ? new Set(open.map((m) => m.advance.id)) : new Set())}
              />
              <Button
                appearance="primary"
                icon={<SendRegular />}
                disabled={sending.length === 0 || send.isPending}
                onClick={() => setConfirming(true)}
              >
                {sending.length === 0 ? 'Approve and send' : `Approve and send ${sending.length}`}
              </Button>
            </>
          )}
        </FilterBar>
      </div>
      <DataTable
        ariaLabel="Advance receipts for WhatsApp"
        rows={list.data?.items}
        loading={list.isLoading}
        error={list.error}
        onRetry={() => void list.refetch()}
        getRowId={(m) => m.advance.id}
        columns={[
          ...(status === 'Sent'
            ? []
            : [
                {
                  key: 'choose',
                  header: 'Send',
                  fitContent: true,
                  render: (m: IpAdvanceMessageItem) => (
                    <Checkbox
                      aria-label={`Choose ${m.advance.receiptNumber}`}
                      disabled={m.takenByMe}
                      checked={!m.takenByMe && chosen.has(m.advance.id)}
                      onChange={(_, d) => toggle(m.advance.id, d.checked === true)}
                    />
                  ),
                },
              ]),
          {
            key: 'no',
            header: 'Advance no.',
            fitContent: true,
            render: (m) => <Text font="monospace">{m.advance.receiptNumber}</Text>,
          },
          {
            key: 'at',
            header: 'Taken',
            wrap: true,
            render: (m) => (
              <span>
                {formatDateTime(m.advance.receivedAt)}
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  {m.takenByMe
                    ? 'You took it, so someone else checks it'
                    : [m.advance.receivedByName ?? 'Paid online', m.advance.counter].filter(Boolean).join(' · ')}
                </Caption1>
              </span>
            ),
          },
          {
            key: 'patient',
            header: 'Patient',
            wrap: true,
            render: (m) => (
              <span>
                <Text weight="semibold">{m.advance.patientName ?? '—'}</Text>
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  <WholeText>{m.advance.admissionNumber}</WholeText>
                </Caption1>
              </span>
            ),
          },
          { key: 'phone', header: 'Goes to', fitContent: true, render: (m) => m.phone ?? 'No mobile number' },
          {
            key: 'amount',
            header: 'Amount',
            align: 'end',
            render: (m) => (
              <span>
                <Amount value={m.advance.amount} strong />
                <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                  {m.advance.reversedAmount > 0 ? 'Not all received' : modeSummaryLabel(m.advance.modes)}
                </Caption1>
              </span>
            ),
          },
          ...(status === 'Waiting'
            ? []
            : [
                {
                  key: 'decided',
                  header: ADVANCE_MESSAGE_LABEL[status],
                  wrap: true,
                  render: (m: IpAdvanceMessageItem) => (
                    <span>
                      {status === 'Held' ? m.heldReason : (m.decidedByName ?? '—')}
                      <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                        {[status === 'Held' && m.decidedByName, m.decidedAt && formatDateTime(m.decidedAt)]
                          .filter(Boolean)
                          .join(' · ')}
                      </Caption1>
                    </span>
                  ),
                },
              ]),
        ]}
        rowActions={(m) => (
          <>
            <Button
              size="small"
              appearance="subtle"
              icon={<PrintRegular />}
              aria-label={`Print ${m.advance.receiptNumber}`}
              onClick={() => void printReceiptById(m.advance.id)}
            />
            {status === 'Waiting' && !m.takenByMe && (
              <Button size="small" aria-label={`Hold ${m.advance.receiptNumber}`} onClick={() => setHolding(m)}>
                Hold
              </Button>
            )}
          </>
        )}
        emptyTitle={status === 'Waiting' ? 'Nothing waits to be checked' : 'None'}
        emptyDescription={
          status === 'Waiting' ? 'The receipt of each new IP advance waits here before it goes on WhatsApp.' : undefined
        }
        page={page}
        pageSize={PAGE_SIZE}
        totalCount={list.data?.totalCount}
        onPageChange={setPage}
        size="small"
      />
      <ConfirmDialog
        open={confirming}
        title={`Send ${sending.length} receipt${sending.length === 1 ? '' : 's'} on WhatsApp?`}
        confirmLabel="Approve and send"
        busy={send.isPending}
        onConfirm={() => send.mutate()}
        onCancel={() => setConfirming(false)}
      >
        Each patient is told the amount received, the admission number and the receipt number. A message cannot be taken
        back.
      </ConfirmDialog>
      <ReasonDialog
        open={holding !== null}
        title={`Hold ${holding?.advance.receiptNumber ?? 'the receipt'}?`}
        description="It does not go on WhatsApp until someone sends it from Held back."
        confirmLabel="Hold"
        busy={hold.isPending}
        onConfirm={(reason) => holding && hold.mutate({ id: holding.advance.id, reason })}
        onCancel={() => setHolding(null)}
      />
    </>
  );
}
