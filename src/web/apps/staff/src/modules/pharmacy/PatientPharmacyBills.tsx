import { Text } from '@fluentui/react-components';
import { formatDateTime, formatInr } from '@hc360/core';
import { DataTable, Section, StatusBadge } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { pharmacyQueries, type IpIssueListItem, type PharmacySaleListItem } from './api';
import { IP_READERS, SALE_READERS } from './permissions';

/**
 * A patient's pharmacy bills on their record, at a pharmacy login: the pharmacy's invoices of every date, and what was
 * issued to them in the wards. The reception's bills are not the pharmacy's, and are not here.
 */
export function PatientPharmacyBills({ patientId }: { patientId: string }) {
  const canReadSales = usePermission(SALE_READERS);
  const canReadIssues = usePermission(IP_READERS);
  if (!canReadSales && !canReadIssues) {
    return null;
  }
  return (
    <Section title="Pharmacy bills" description="The pharmacy's own invoices and ward issues for this patient." flush>
      {canReadSales && <Invoices patientId={patientId} />}
      {canReadIssues && <WardIssues patientId={patientId} />}
    </Section>
  );
}

function Invoices({ patientId }: { patientId: string }) {
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const sales = useQuery(pharmacyQueries.sales({ patientId, page }));
  return (
    <DataTable<PharmacySaleListItem>
      ariaLabel="Pharmacy invoices of the patient"
      rows={sales.data?.items}
      loading={sales.isLoading}
      error={sales.error}
      onRetry={() => void sales.refetch()}
      getRowId={(s) => s.id}
      onRowClick={(s) => void navigate({ to: '/pharmacy/sales', search: { id: s.id } })}
      size="small"
      columns={[
        { key: 'when', header: 'Billed', width: 170, render: (s) => formatDateTime(s.soldAt) },
        { key: 'invoice', header: 'Invoice', render: (s) => <Text font="monospace">{s.invoiceNumber}</Text> },
        { key: 'rx', header: 'Prescription', priority: 'low', render: (s) => s.prescriptionNumber ?? '—' },
        { key: 'net', header: 'Billed amount', align: 'end', render: (s) => formatInr(s.netAmount) },
        { key: 'paid', header: 'Paid', align: 'end', render: (s) => formatInr(s.paidAmount) },
        { key: 'due', header: 'Due', align: 'end', render: (s) => (s.dueAmount > 0 ? formatInr(s.dueAmount) : '—') },
        { key: 'status', header: 'Status', render: (s) => <StatusBadge status={s.status} /> },
      ]}
      emptyTitle="No pharmacy invoices"
      emptyDescription="Medicines sold to this patient at the pharmacy counter appear here."
      page={page}
      pageSize={25}
      totalCount={sales.data?.totalCount}
      onPageChange={setPage}
    />
  );
}

/** Shown only when the patient was issued medicines in a ward: most of the pharmacy's patients never were. */
function WardIssues({ patientId }: { patientId: string }) {
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const issues = useQuery(pharmacyQueries.ipIssues({ patientId, page }));
  if (!issues.error && !issues.data?.totalCount) {
    return null;
  }
  return (
    <DataTable<IpIssueListItem>
      ariaLabel="Medicines issued to the patient in the wards"
      rows={issues.data?.items}
      loading={issues.isLoading}
      error={issues.error}
      onRetry={() => void issues.refetch()}
      getRowId={(i) => i.id}
      onRowClick={(i) => void navigate({ to: '/pharmacy/ip-issues', search: { id: i.id } })}
      size="small"
      columns={[
        { key: 'when', header: 'Issued to the ward', width: 170, render: (i) => formatDateTime(i.issuedAt) },
        { key: 'issue', header: 'Issue no.', render: (i) => <Text font="monospace">{i.number}</Text> },
        { key: 'lines', header: 'Medicines', align: 'end', render: (i) => i.lineCount },
        { key: 'amount', header: 'Charged to the IP account', align: 'end', render: (i) => formatInr(i.totalAmount) },
      ]}
      page={page}
      pageSize={25}
      totalCount={issues.data?.totalCount}
      onPageChange={setPage}
    />
  );
}
