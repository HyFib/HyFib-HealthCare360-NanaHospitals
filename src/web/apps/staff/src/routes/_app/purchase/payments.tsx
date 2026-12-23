import { Badge, Button, Caption1, Text } from '@fluentui/react-components';
import { AddRegular, ArrowDownloadRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatInr } from '@hc360/core';
import { DataTable, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, Link } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { SUPPLY_PERMISSIONS as S } from '@/modules/inventory/permissions';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { PaymentDialog } from '@/modules/purchase/PaymentDialog';
import {
  paymentModeLabel,
  vendorPaymentApi,
  vendorPaymentKeys,
  vendorPaymentQueries,
  type VendorPayment,
} from '@/modules/purchase/payments';

export const Route = createFileRoute('/_app/purchase/payments')({
  component: SupplierPaymentsPage,
});

/** Payments made to suppliers and the invoices each settles; the supplier ledger report shows the running balance. */
function SupplierPaymentsPage() {
  const canManage = usePermission(S.paymentsManage);
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [recording, setRecording] = useState(false);
  const [cancelling, setCancelling] = useState<VendorPayment | null>(null);
  const payments = useQuery(vendorPaymentQueries.list({ page }));
  const cancel = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) => vendorPaymentApi.cancel(id, reason),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: vendorPaymentKeys.all });
      notify.success('Payment cancelled');
      setCancelling(null);
    },
  });

  return (
    <Page>
      <PageHeader
        title="Supplier payments"
        subtitle="What the hospital paid each supplier, and the purchase invoices it settled"
        actions={
          <>
            <Link to="/analytics/reports/$reportId" params={{ reportId: 'supplier-ledger' }}>
              <Button icon={<ArrowDownloadRegular />}>Supplier ledger</Button>
            </Link>
            {canManage && (
              <Button appearance="primary" icon={<AddRegular />} onClick={() => setRecording(true)}>
                Record payment
              </Button>
            )}
          </>
        }
      />
      <Section flush>
        <DataTable<VendorPayment>
          ariaLabel="Supplier payments"
          rows={payments.data?.items}
          loading={payments.isLoading}
          error={payments.error}
          onRetry={() => void payments.refetch()}
          getRowId={(p) => p.id}
          size="small"
          page={page}
          pageSize={25}
          totalCount={payments.data?.totalCount}
          onPageChange={setPage}
          emptyTitle="No payment recorded yet"
          columns={[
            // The number as wide as it is, never cut, and the date and status no wider than they need, with the advance
            // shorter under the amount: at a 1280 px window the pinned Status covered the amount (PC check of 21 Dec 2026).
            {
              key: 'number',
              header: 'Payment',
              fitContent: true,
              render: (p) => <Text font="monospace">{p.number}</Text>,
            },
            { key: 'date', header: 'Paid on', width: 90, render: (p) => formatDateOnly(p.paidOn) },
            { key: 'vendor', header: 'Supplier', render: (p) => <Text weight="semibold">{p.vendorName}</Text> },
            {
              key: 'mode',
              header: 'Mode',
              priority: 'low',
              render: (p) => (
                <span>
                  {paymentModeLabel[p.mode]}
                  {p.reference && <Caption1 block>{p.reference}</Caption1>}
                </span>
              ),
            },
            {
              key: 'invoices',
              header: 'Invoices settled',
              priority: 'low',
              render: (p) =>
                p.allocations.length > 0 ? p.allocations.map((a) => a.vendorInvoiceNumber).join(', ') : 'Advance only',
            },
            {
              key: 'amount',
              header: 'Amount',
              align: 'end',
              render: (p) => (
                <span>
                  {formatInr(p.amount)}
                  {p.advance > 0 && <Caption1 block>{formatInr(p.advance)} advance</Caption1>}
                </span>
              ),
            },
            {
              key: 'status',
              header: 'Status',
              width: 90,
              render: (p) =>
                p.status === 'Cancelled' ? (
                  <Badge color="danger" title={p.cancelReason ?? undefined}>
                    Cancelled
                  </Badge>
                ) : (
                  <Badge color="success">Paid</Badge>
                ),
            },
          ]}
          rowActions={(p) =>
            canManage && p.status === 'Posted' ? (
              <Button size="small" appearance="subtle" onClick={() => setCancelling(p)}>
                Cancel
              </Button>
            ) : null
          }
        />
      </Section>
      {recording && <PaymentDialog onClose={() => setRecording(false)} />}
      {cancelling && (
        <ReasonDialog
          title={`Cancel payment ${cancelling.number}`}
          confirmLabel="Cancel payment"
          destructive
          busy={cancel.isPending}
          error={cancel.error}
          onSubmit={(reason) => cancel.mutate({ id: cancelling.id, reason })}
          onClose={() => setCancelling(null)}
        >
          The payment of {formatInr(cancelling.amount)} to {cancelling.vendorName} is taken off the supplier&apos;s
          account and the invoices it settled are open again.
        </ReasonDialog>
      )}
    </Page>
  );
}
