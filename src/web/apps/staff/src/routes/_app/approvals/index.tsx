import {
  Button,
  Caption1,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Tab,
  TabList,
  Text,
  tokens,
} from '@fluentui/react-components';
import { CheckmarkRegular, DismissRegular, PeopleCheckmarkRegular } from '@fluentui/react-icons';
import { formatDateTime, useSession } from '@hc360/core';
import { DataTable, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { ApprovalDecisionDialog, ApprovalStatusBadge, type Decision } from '@/modules/approvals/ApprovalDecision';
import { approvalQueries, type ApprovalRequestDto } from '@/modules/approvals/api';
import { pageParam } from '@/modules/billing/searchParams';
import { SUPPLY_PERMISSIONS as S } from '@/modules/inventory/permissions';
import { purchaseQueries } from '@/modules/purchase/api';

type Tabbed = 'ToDecide' | 'Mine';

interface ApprovalsSearch {
  view?: Tabbed;
  page?: number;
}

export const Route = createFileRoute('/_app/approvals/')({
  validateSearch: (s: Record<string, unknown>): ApprovalsSearch => ({
    view: s.view === 'Mine' ? 'Mine' : undefined,
    page: pageParam(s.page),
  }),
  component: ApprovalsPage,
});

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  notice: { marginBottom: tokens.spacingVerticalM },
});

/**
 * Maker-checker: the changes that need a second person. "To decide" lists what others asked for that the user may
 * approve, oldest first; nobody sees their own requests there. "Asked by me" follows the user's own requests.
 * In a browser, an administrator's changes to access, accounts, settings and devices are decided only on an enrolled
 * HC360 Desktop (SRS SEC-08); the list leaves them out, so the page says how many wait there.
 * Purchase orders and requisitions are approved on the order or the requisition itself, never in this list, so a
 * purchase approver is told how many wait and where.
 */
function ApprovalsPage() {
  const styles = useStyles();
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const view = search.view ?? 'ToDecide';
  const page = search.page ?? 1;
  const requests = useQuery(approvalQueries.list({ view, page }));
  const administrationElsewhere = useSession((s) => s.user?.administrationNeedsDesktop === true);
  const onDesktop = useQuery({
    ...approvalQueries.onDesktop(),
    enabled: administrationElsewhere && view === 'ToDecide',
  });
  const waitingOnDesktop = administrationElsewhere && view === 'ToDecide' ? (onDesktop.data?.waiting ?? 0) : 0;
  const purchaseApprover = usePermission(S.purchaseApprove) && view === 'ToDecide';
  const ordersWaiting = useQuery({ ...purchaseQueries.count('orders', 'Submitted'), enabled: purchaseApprover });
  const requisitionsWaiting = useQuery({
    ...purchaseQueries.count('requisitions', 'Submitted'),
    enabled: purchaseApprover,
  });
  const purchaseWaiting = purchaseApprover
    ? { orders: ordersWaiting.data ?? 0, requisitions: requisitionsWaiting.data ?? 0 }
    : { orders: 0, requisitions: 0 };
  const [deciding, setDeciding] = useState<{ request: ApprovalRequestDto; decision: Decision } | null>(null);

  return (
    <Page>
      <PageHeader
        title="Approvals"
        subtitle="Changes one person asks for and another approves; nobody approves their own"
        icon={<PeopleCheckmarkRegular />}
      />
      {waitingOnDesktop > 0 && (
        <MessageBar intent="info" layout="multiline" className={styles.notice}>
          <MessageBarBody>
            <MessageBarTitle>
              {waitingOnDesktop === 1
                ? '1 request waits for your decision in HC360 Desktop'
                : `${waitingOnDesktop} requests wait for your decision in HC360 Desktop`}
            </MessageBarTitle>
            Changes to access, accounts, settings and devices are decided only on an enrolled HC360 Desktop, so this
            browser does not list them. Open Approvals in HC360 Desktop to decide them.
          </MessageBarBody>
        </MessageBar>
      )}
      {(purchaseWaiting.orders > 0 || purchaseWaiting.requisitions > 0) && (
        <MessageBar intent="info" layout="multiline" className={styles.notice}>
          <MessageBarBody>
            <MessageBarTitle>{purchaseWaitingTitle(purchaseWaiting)}</MessageBarTitle>
            Purchase orders and requisitions are approved on the order or the requisition itself, not in this list, by a
            purchase approver who did not raise, change or submit it.
          </MessageBarBody>
          <MessageBarActions>
            {purchaseWaiting.orders > 0 && (
              <Button onClick={() => void navigate({ to: '/purchase/orders', search: { status: 'Submitted' } })}>
                Open purchase orders
              </Button>
            )}
            {purchaseWaiting.requisitions > 0 && (
              <Button onClick={() => void navigate({ to: '/purchase/requisitions', search: { status: 'Submitted' } })}>
                Open requisitions
              </Button>
            )}
          </MessageBarActions>
        </MessageBar>
      )}
      <Section flush>
        <div style={{ padding: '0 8px' }}>
          <TabList
            selectedValue={view}
            onTabSelect={(_, d) => void navigate({ search: { view: d.value === 'Mine' ? 'Mine' : undefined } })}
          >
            <Tab value="ToDecide">To decide</Tab>
            <Tab value="Mine">Asked by me</Tab>
          </TabList>
        </div>
        <DataTable
          ariaLabel={view === 'Mine' ? 'Requests I asked for' : 'Requests waiting for my decision'}
          rows={requests.data?.items}
          loading={requests.isLoading}
          error={requests.error}
          onRetry={() => void requests.refetch()}
          getRowId={(r) => r.id}
          onRowClick={(r) => void navigate({ to: '/approvals/$approvalId', params: { approvalId: r.id } })}
          columns={[
            {
              key: 'what',
              header: 'Change',
              render: (r) => (
                <span>
                  <Text weight="semibold">{r.summary}</Text>
                  <Caption1 block className={styles.muted}>
                    {r.title}
                  </Caption1>
                </span>
              ),
            },
            { key: 'reason', header: 'Reason', render: (r) => r.reason },
            {
              key: 'asked',
              header: 'Asked',
              priority: 'low',
              render: (r) => (
                <span>
                  {r.requestedByName}
                  <Caption1 block className={styles.muted}>
                    {formatDateTime(r.requestedAt)}
                  </Caption1>
                </span>
              ),
            },
            {
              key: 'status',
              header: 'Status',
              render: (r) => (
                <span>
                  <ApprovalStatusBadge request={r} />
                  {r.decidedByName && (
                    <Caption1 block className={styles.muted}>
                      {r.decidedByName}
                      {r.decidedAt ? ` · ${formatDateTime(r.decidedAt)}` : ''}
                    </Caption1>
                  )}
                </span>
              ),
            },
          ]}
          rowActions={(r) =>
            r.canDecide ? (
              <>
                <Button
                  size="small"
                  appearance="primary"
                  icon={<CheckmarkRegular />}
                  onClick={() => setDeciding({ request: r, decision: 'approve' })}
                >
                  Approve
                </Button>{' '}
                <Button
                  size="small"
                  icon={<DismissRegular />}
                  onClick={() => setDeciding({ request: r, decision: 'reject' })}
                >
                  Reject
                </Button>
              </>
            ) : r.canWithdraw ? (
              <Button size="small" onClick={() => setDeciding({ request: r, decision: 'withdraw' })}>
                Withdraw
              </Button>
            ) : null
          }
          emptyTitle={view === 'Mine' ? 'You have not asked for any change' : 'Nothing is waiting for your decision'}
          emptyDescription={
            view === 'Mine'
              ? 'Credit notes, write-offs and record merges you ask for appear here until someone decides them.'
              : 'Changes others ask for that you may approve appear here, oldest first.'
          }
          page={page}
          pageSize={25}
          totalCount={requests.data?.totalCount}
          onPageChange={(next) => void navigate({ search: (prev) => ({ ...prev, page: next > 1 ? next : undefined }) })}
          size="small"
        />
      </Section>
      {deciding && (
        <ApprovalDecisionDialog
          request={deciding.request}
          decision={deciding.decision}
          onClose={() => setDeciding(null)}
        />
      )}
    </Page>
  );
}

/** "2 purchase orders and 1 requisition wait for a purchase approver". */
function purchaseWaitingTitle({ orders, requisitions }: { orders: number; requisitions: number }) {
  const parts = [
    orders > 0 ? (orders === 1 ? '1 purchase order' : `${orders} purchase orders`) : null,
    requisitions > 0 ? (requisitions === 1 ? '1 requisition' : `${requisitions} requisitions`) : null,
  ].filter((part) => part !== null);
  const verb = orders + requisitions === 1 ? 'waits' : 'wait';
  return `${parts.join(' and ')} ${verb} for a purchase approver`;
}
