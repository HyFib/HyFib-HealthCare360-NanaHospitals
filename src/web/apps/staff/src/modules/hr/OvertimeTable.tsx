import { Button, Caption1, Spinner, Text } from '@fluentui/react-components';
import { CheckmarkRegular, DismissRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime } from '@hc360/core';
import { DataTable, StatusBadge, useNotify } from '@hc360/ui';
import { useQueryClient } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { hrApi, hrKeys, type OvertimeRequestDto } from './api';
import {
  overtimeCategoryLabel,
  overtimeLocationLabel,
  overtimeStageLabel,
  overtimeStatusLabel,
  type OvertimeStage,
  type OvertimeStatus,
} from './labels';
import { MIN_REASON, overtimeStatusTone, overtimeTimes, paymentText } from './overtime';
import { OvertimeEvidence } from './OvertimeEvidence';
import { formatMinutes } from './shared/dates';
import { ReasonDialog } from './shared/ReasonDialog';

export function OvertimeStatusBadge({ status }: { status: OvertimeStatus }) {
  return <StatusBadge status={status} tone={overtimeStatusTone(status)} label={overtimeStatusLabel[status]} />;
}

/** Where an approved request was paid ("Paid in November 2026") or that it has not been yet. */
export function OvertimePaymentBadge({ request }: { request: OvertimeRequestDto }) {
  const text = paymentText(request);
  if (!text) {
    return null;
  }
  return (
    <StatusBadge
      status={request.paidIn ? 'Paid' : 'NotPaid'}
      tone={request.paidIn ? 'success' : 'warning'}
      label={text}
    />
  );
}

/** The two stages of a request: who decided each, when and with what note. */
export function OvertimeStages({ request }: { request: OvertimeRequestDto }) {
  const rejectedAt = request.rejectedAtStage;
  const line = (stage: OvertimeStage, name: string | null, at: string | null, note: string | null) => {
    if (name) {
      const rejected = rejectedAt === stage && request.status === 'Rejected';
      return (
        <div key={stage}>
          <Text weight="semibold">
            {overtimeStageLabel[stage]} {rejected ? 'rejected' : 'approved'}
          </Text>{' '}
          <Caption1>
            by {name}, {formatDateTime(at)}
          </Caption1>
          {(rejected ? request.rejectionReason : note) && (
            <Caption1 block>{rejected ? request.rejectionReason : note}</Caption1>
          )}
        </div>
      );
    }
    if (rejectedAt === stage && request.status === 'Rejected') {
      return (
        <div key={stage}>
          <Text weight="semibold">{overtimeStageLabel[stage]} rejected</Text>
          {request.rejectionReason && <Caption1 block>{request.rejectionReason}</Caption1>}
        </div>
      );
    }
    return null;
  };
  const opsWaiting = request.status === 'PendingOperations';
  const hrWaiting = request.status === 'PendingHr';
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
      {line('Operations', request.operationsApproverName, request.operationsDecidedAt, request.operationsNote)}
      {opsWaiting && <Caption1>Operations: waiting</Caption1>}
      {line('Hr', request.hrApproverName, request.hrDecidedAt, request.hrNote)}
      {hrWaiting && <Caption1>HR: waiting</Caption1>}
    </div>
  );
}

/**
 * Approve (with an optional note) and Reject (with the reason, at least 10 characters) for one stage. The reader's evidence is
 * shown in the dialog too, so the decision is made with it in front of the approver. The server decides who may approve what
 * (the person who asked, the employee and, for HR, the Operations approver are refused) and its message is shown as it is.
 */
export function OvertimeDecisionButtons({ request, stage }: { request: OvertimeRequestDto; stage: OvertimeStage }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [dialog, setDialog] = useState<'approve' | 'reject' | null>(null);
  const [busy, setBusy] = useState(false);
  const subject = `${request.employeeName}'s overtime on ${formatDateOnly(request.workDate)}`;

  const run = async (approve: boolean, text: string) => {
    setBusy(true);
    try {
      await hrApi.decideOvertime(stage, request.id, approve, text || null);
      notify.success(approve ? 'Approved' : 'Rejected', subject);
      setDialog(null);
      void queryClient.invalidateQueries({ queryKey: hrKeys.overtime });
      void queryClient.invalidateQueries({ queryKey: hrKeys.me });
    } catch (error) {
      notify.error(error, approve ? 'Could not approve' : 'Could not reject');
    } finally {
      setBusy(false);
    }
  };

  const evidence: ReactNode = (
    <div>
      <Text block>
        Asked for {formatMinutes(request.minutes)}, {overtimeTimes(request)}
      </Text>
      <OvertimeEvidence request={request} />
    </div>
  );

  return (
    <span style={{ display: 'inline-flex', gap: 4 }}>
      <Button
        size="small"
        appearance="primary"
        icon={busy && dialog === 'approve' ? <Spinner size="extra-tiny" aria-hidden /> : <CheckmarkRegular />}
        aria-label={`Approve ${subject}`}
        onClick={() => setDialog('approve')}
      >
        Approve
      </Button>
      <Button
        size="small"
        icon={<DismissRegular />}
        aria-label={`Reject ${subject}`}
        onClick={() => setDialog('reject')}
      >
        Reject
      </Button>
      <ReasonDialog
        open={dialog === 'approve'}
        title={`Approve for ${overtimeStageLabel[stage]}?`}
        description={subject}
        label="Note (optional)"
        required={false}
        confirmLabel="Approve"
        busy={busy}
        onConfirm={(text) => void run(true, text)}
        onCancel={() => setDialog(null)}
      >
        {evidence}
      </ReasonDialog>
      <ReasonDialog
        open={dialog === 'reject'}
        title="Reject this overtime?"
        description={`The reason is kept with the request and shown to the employee (${subject}).`}
        label="Reason for rejecting"
        minLength={MIN_REASON}
        confirmLabel="Reject"
        destructive
        busy={busy}
        onConfirm={(text) => void run(false, text)}
        onCancel={() => setDialog(null)}
      >
        {evidence}
      </ReasonDialog>
    </span>
  );
}

/** The queue and list table of overtime requests, with the evidence next to what was asked. */
export function OvertimeTable({
  ariaLabel,
  rows,
  loading,
  error,
  onRetry,
  stage,
  showStatus,
  emptyTitle,
  emptyDescription,
  page,
  pageSize = 25,
  totalCount,
  onPageChange,
}: {
  ariaLabel: string;
  rows: OvertimeRequestDto[] | undefined;
  loading?: boolean;
  error?: unknown;
  onRetry?: () => void;
  /** The stage this list decides; null for a list that only shows. */
  stage: OvertimeStage | null;
  showStatus?: boolean;
  emptyTitle: string;
  emptyDescription?: string;
  page?: number;
  pageSize?: number;
  totalCount?: number;
  onPageChange?: (page: number) => void;
}) {
  return (
    <DataTable
      ariaLabel={ariaLabel}
      rows={rows}
      loading={loading}
      error={error}
      onRetry={onRetry}
      getRowId={(r) => r.id}
      columns={[
        {
          key: 'employee',
          header: 'Employee',
          render: (r) => (
            <span>
              <Text weight="semibold">{r.employeeName}</Text> <Caption1>{r.employeeCode}</Caption1>
              {r.departmentName && <Caption1 block>{r.departmentName}</Caption1>}
              {r.raisedOnBehalf && <Caption1 block>Raised by {r.requestedByName} on their behalf</Caption1>}
            </span>
          ),
        },
        {
          key: 'asked',
          header: 'Asked for',
          render: (r) => (
            <span>
              <Text weight="semibold">{formatDateOnly(r.workDate)}</Text>
              <Caption1 block>{overtimeTimes(r)}</Caption1>
              <Caption1 block>{formatMinutes(r.minutes)} asked</Caption1>
            </span>
          ),
        },
        {
          key: 'what',
          header: 'What for',
          render: (r) => (
            <span>
              <Text>{overtimeCategoryLabel[r.category]}</Text>
              <Caption1 block>
                {overtimeLocationLabel[r.location]}
                {r.place ? `: ${r.place}` : ''}
              </Caption1>
              <Caption1 block>{r.reason}</Caption1>
            </span>
          ),
        },
        { key: 'evidence', header: 'What the reader shows', render: (r) => <OvertimeEvidence request={r} /> },
        {
          key: 'stages',
          header: 'Decisions',
          render: (r) => (
            <span>
              {showStatus && <OvertimeStatusBadge status={r.status} />}
              <OvertimeStages request={r} />
              <OvertimePaymentBadge request={r} />
            </span>
          ),
        },
      ]}
      rowActions={stage ? (r) => <OvertimeDecisionButtons request={r} stage={stage} /> : undefined}
      emptyTitle={emptyTitle}
      emptyDescription={emptyDescription}
      page={page}
      pageSize={pageSize}
      totalCount={totalCount}
      onPageChange={onPageChange}
    />
  );
}
