import { Button, Caption1, Field, Select, Text } from '@fluentui/react-components';
import { ArrowSwapRegular, CheckmarkRegular, DismissRegular } from '@fluentui/react-icons';
import { formatDateTime } from '@hc360/core';
import { DataTable, Page, PageHeader, Section, StatusBadge, useNotify } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { approvalsApi } from '@/modules/approvals/api';
import { hrKeys, hrQueries, type RosterSwapDto } from '@/modules/hr/api';
import {
  HR_PERMISSIONS as P,
  ROSTER_SWAP_STATUS_LABEL,
  ROSTER_SWAP_STATUSES,
  type RosterSwapStatus,
} from '@/modules/hr/labels';
import { ROSTER_NAV } from '@/modules/hr/nav';
import { swapText } from '@/modules/hr/roster';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { ReasonDialog } from '@/modules/hr/shared/ReasonDialog';
import { SubNav } from '@/modules/hr/shared/SubNav';
import { Toolbar } from '@/modules/hr/shared/layout';

interface SwapSearch {
  status?: RosterSwapStatus | 'all';
}

export const Route = createFileRoute('/_app/hr/roster-swaps')({
  validateSearch: (s: Record<string, unknown>): SwapSearch => ({
    status:
      s.status === 'all' || ROSTER_SWAP_STATUSES.includes(s.status as RosterSwapStatus)
        ? (s.status as RosterSwapStatus | 'all')
        : undefined,
  }),
  component: () => (
    <RequirePermission permission={P.rosterManage} what="roster swap requests">
      <SwapInbox />
    </RequirePermission>
  ),
});

/**
 * HR's inbox of swaps and changes staff asked for (ROS-06): a swap reaches HR once the colleague agrees. Approving one
 * changes the published roster as a revision (the rules are checked again then) and tells both people; rejecting it
 * leaves the roster as it is.
 */
function SwapInbox() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const notify = useNotify();
  const queryClient = useQueryClient();
  const status = search.status ?? 'AwaitingApproval';
  const swaps = useQuery(hrQueries.rosterSwaps(status === 'all' ? undefined : status));
  const [busy, setBusy] = useState<string | null>(null);
  const [rejecting, setRejecting] = useState<RosterSwapDto | null>(null);

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
    void queryClient.invalidateQueries({ queryKey: ['approvals'] });
  };

  const approve = async (swap: RosterSwapDto) => {
    if (!swap.approvalId || swap.approvalVersion === null) {
      return;
    }
    setBusy(swap.id);
    try {
      const result = await approvalsApi.approve(swap.approvalId, null, swap.approvalVersion);
      if (result.status === 'Approved') {
        notify.success('Swap approved', 'The roster has changed and both people have been told.');
      } else {
        notify.warning('Not approved', result.outcome ?? 'The roster could not take the swap.');
      }
      refresh();
    } catch (error) {
      notify.error(error, 'Could not approve the swap');
      refresh();
    } finally {
      setBusy(null);
    }
  };

  const reject = async (swap: RosterSwapDto, reason: string) => {
    if (!swap.approvalId || swap.approvalVersion === null) {
      return;
    }
    setBusy(swap.id);
    try {
      await approvalsApi.reject(swap.approvalId, reason, swap.approvalVersion);
      notify.success('Swap rejected', 'The roster stays as it is.');
      setRejecting(null);
      refresh();
    } catch (error) {
      notify.error(error, 'Could not reject the swap');
    } finally {
      setBusy(null);
    }
  };

  return (
    <Page>
      <PageHeader
        title="Roster swap requests"
        subtitle="Swaps colleagues have agreed between them, and changes staff asked for, waiting for HR."
        icon={<ArrowSwapRegular />}
      />
      <SubNav items={ROSTER_NAV} ariaLabel="Roster" />
      <Toolbar spaced={false}>
        <Field label="Status">
          <Select
            value={status}
            onChange={(_, d) =>
              void navigate({
                search: { status: d.value === 'AwaitingApproval' ? undefined : (d.value as SwapSearch['status']) },
              })
            }
          >
            {ROSTER_SWAP_STATUSES.map((s) => (
              <option key={s} value={s}>
                {ROSTER_SWAP_STATUS_LABEL[s]}
              </option>
            ))}
            <option value="all">All</option>
          </Select>
        </Field>
      </Toolbar>
      <Section flush>
        <DataTable
          ariaLabel="Roster swap requests"
          rows={swaps.data}
          loading={swaps.isLoading}
          error={swaps.error}
          onRetry={() => void swaps.refetch()}
          getRowId={(s) => s.id}
          emptyTitle="No requests"
          emptyDescription="Nothing in this state."
          columns={[
            {
              key: 'kind',
              header: 'Request',
              render: (s) => (
                <>
                  <Text weight="semibold" block>
                    {s.kind === 'Swap'
                      ? `Swap: ${s.requesterName} and ${s.colleagueName ?? ''}`
                      : `Change: ${s.requesterName}`}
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
          rowActions={(s) =>
            s.status === 'AwaitingApproval' && s.approvalId ? (
              <span style={{ display: 'inline-flex', gap: 4 }}>
                <Button
                  size="small"
                  appearance="primary"
                  icon={<CheckmarkRegular />}
                  disabled={busy !== null}
                  onClick={() => void approve(s)}
                >
                  Approve
                </Button>
                <Button size="small" icon={<DismissRegular />} disabled={busy !== null} onClick={() => setRejecting(s)}>
                  Reject
                </Button>
              </span>
            ) : null
          }
        />
      </Section>
      <ReasonDialog
        open={rejecting !== null}
        title="Reject this request?"
        description="Both people are told, and the roster stays as it is."
        label="Reason"
        minLength={5}
        maxLength={500}
        confirmLabel="Reject"
        destructive
        busy={busy !== null}
        onConfirm={(reason) => rejecting && void reject(rejecting, reason)}
        onCancel={() => setRejecting(null)}
      />
    </Page>
  );
}
