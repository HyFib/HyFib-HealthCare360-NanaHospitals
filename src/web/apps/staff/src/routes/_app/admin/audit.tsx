import {
  Badge,
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  SearchBox,
  Select,
  Text,
  tokens,
} from '@fluentui/react-components';
import { ArrowDownloadRegular, ShieldCheckmarkRegular } from '@fluentui/react-icons';
import { formatDateTime, humanize, saveFile, useDebouncedValue } from '@hc360/core';
import { DataTable, FilterBar, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState } from 'react';
import { api } from '@/lib/api';
import {
  adminQueries,
  type AuditEventDto,
  type AuditFilters,
  type AuditSeverity,
  type AuditVerification,
} from '@/modules/admin/api';

export const Route = createFileRoute('/_app/admin/audit')({
  component: AuditPage,
});

const CATEGORIES = ['Security', 'PatientAccess', 'DataChange', 'Admin', 'Clinical', 'Billing', 'Integration', 'System'];

function severityBadge(severity: AuditSeverity) {
  return (
    <Badge
      appearance="tint"
      color={severity === 'Critical' ? 'danger' : severity === 'Warning' ? 'warning' : 'informative'}
    >
      {severity}
    </Badge>
  );
}

/** Tamper-evident audit trail (SRS SEC-09, NABH): who did what, when, from where; chain verification on demand. */
function AuditPage() {
  const notify = useNotify();
  const [filters, setFilters] = useState<AuditFilters>({});
  const [term, setTerm] = useState('');
  const search = useDebouncedValue(term.trim(), 300);
  const [page, setPage] = useState(1);
  const [detail, setDetail] = useState<AuditEventDto | null>(null);
  const [exporting, setExporting] = useState(false);
  const query = { ...filters, search: search || undefined, page };
  const events = useQuery(adminQueries.audit(query));

  const verify = useMutation({
    mutationFn: () => api.get<AuditVerification>('/api/v1/admin/audit/verify', { timeoutMs: 120_000 }),
    onError: (error) => notify.error(error, 'Verification could not run'),
  });

  const set = (patch: Partial<AuditFilters>) => {
    setFilters((f) => ({ ...f, ...patch }));
    setPage(1);
  };

  return (
    <Page>
      <PageHeader
        title="Audit log"
        subtitle="Every sign-in, record access and change. Entries cannot be edited or deleted."
        actions={
          <>
            <Button icon={<ArrowDownloadRegular />} onClick={() => setExporting(true)}>
              Export for auditors
            </Button>
            <Button icon={<ShieldCheckmarkRegular />} onClick={() => verify.mutate()} disabled={verify.isPending}>
              {verify.isPending ? 'Verifying…' : 'Verify integrity'}
            </Button>
          </>
        }
      />
      <AuditExportDialog open={exporting} onClose={() => setExporting(false)} />

      {verify.data && (
        <MessageBar intent={verify.data.valid ? 'success' : 'error'} layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>
              {verify.data.valid ? 'The audit log is intact' : 'The audit log has been altered'}
            </MessageBarTitle>
            {verify.data.message ??
              `${verify.data.checkedCount.toLocaleString('en-IN')} sealed entries checked${verify.data.unsealedCount ? `, ${verify.data.unsealedCount} awaiting sealing` : ''}.`}
            {verify.data.firstInvalidChainIndex !== null &&
              ` First broken link at entry #${verify.data.firstInvalidChainIndex}.`}
            {verify.data.lastAnchor && (
              <Caption1 block>
                Last anchored outside the database at entry #{verify.data.lastAnchor.chainIndex} on{' '}
                {formatDateTime(verify.data.lastAnchor.anchoredAt)}, hash {verify.data.lastAnchor.hash.slice(0, 16)}…
              </Caption1>
            )}
          </MessageBarBody>
        </MessageBar>
      )}

      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Search" style={{ flex: '1 1 220px' }}>
              <SearchBox value={term} onChange={(_, d) => setTerm(d.value)} placeholder="User, action or summary" />
            </Field>
            <Field label="From">
              <Input
                type="date"
                value={filters.from?.slice(0, 10) ?? ''}
                onChange={(_, d) => set({ from: d.value ? `${d.value}T00:00:00+05:30` : undefined })}
              />
            </Field>
            <Field label="To">
              <Input
                type="date"
                value={filters.to?.slice(0, 10) ?? ''}
                onChange={(_, d) => set({ to: d.value ? `${d.value}T23:59:59+05:30` : undefined })}
              />
            </Field>
            <Field label="Category">
              <Select value={filters.category ?? ''} onChange={(_, d) => set({ category: d.value || undefined })}>
                <option value="">All</option>
                {CATEGORIES.map((c) => (
                  <option key={c} value={c}>
                    {humanize(c)}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Severity">
              <Select
                value={filters.minSeverity ?? ''}
                onChange={(_, d) => set({ minSeverity: (d.value || undefined) as AuditSeverity | undefined })}
              >
                <option value="">All</option>
                <option value="Warning">Warning and above</option>
                <option value="Critical">Critical only</option>
              </Select>
            </Field>
          </FilterBar>
        </div>
        <DataTable
          ariaLabel="Audit events"
          rows={events.data?.items}
          loading={events.isLoading}
          error={events.error}
          onRetry={() => void events.refetch()}
          getRowId={(e) => String(e.id)}
          onRowClick={setDetail}
          columns={[
            { key: 'when', header: 'When', width: 170, render: (e) => formatDateTime(e.occurredAt) },
            { key: 'user', header: 'User', wrap: true, render: (e) => e.userName ?? 'System' },
            { key: 'action', header: 'Action', render: (e) => <Text font="monospace">{e.action}</Text> },
            { key: 'summary', header: 'Summary', wrap: true, priority: 'low', render: (e) => e.summary ?? '—' },
            { key: 'ip', header: 'From', priority: 'low', render: (e) => e.ipAddress ?? '—' },
            { key: 'severity', header: 'Severity', width: 100, render: (e) => severityBadge(e.severity) },
          ]}
          emptyTitle="No audit entries match"
          page={page}
          pageSize={50}
          totalCount={events.data?.totalCount}
          onPageChange={setPage}
          size="small"
        />
      </Section>

      <Dialog open={detail !== null} onOpenChange={(_, d) => !d.open && setDetail(null)}>
        <DialogSurface style={{ maxWidth: 720 }}>
          <DialogBody>
            <DialogTitle>{detail?.action}</DialogTitle>
            <DialogContent style={{ display: 'grid', gridTemplateColumns: 'auto 1fr', gap: '6px 16px' }}>
              {detail && (
                <>
                  <Caption1>When</Caption1>
                  <Text>{formatDateTime(detail.occurredAt)}</Text>
                  <Caption1>User</Caption1>
                  <Text>{detail.userName ?? 'System'}</Text>
                  <Caption1>Category</Caption1>
                  <Text>{humanize(detail.category)}</Text>
                  <Caption1>Severity</Caption1>
                  <span>{severityBadge(detail.severity)}</span>
                  <Caption1>Record</Caption1>
                  <Text>{detail.entityType ? `${detail.entityType} ${detail.entityId ?? ''}` : '—'}</Text>
                  <Caption1>Patient</Caption1>
                  <Text>{detail.patientId ?? '—'}</Text>
                  <Caption1>Network address</Caption1>
                  <Text>{detail.ipAddress ?? '—'}</Text>
                  <Caption1>Summary</Caption1>
                  <Text>{detail.summary ?? '—'}</Text>
                  <Caption1>Sealed</Caption1>
                  <Text>
                    {detail.sealed ? 'Yes, part of the tamper-evident chain' : 'Not yet (sealed within a minute)'}
                  </Text>
                  {detail.details && (
                    <pre
                      style={{
                        gridColumn: '1 / -1',
                        whiteSpace: 'pre-wrap',
                        wordBreak: 'break-word',
                        background: tokens.colorNeutralBackground3,
                        padding: 12,
                        borderRadius: 6,
                        margin: 0,
                        maxHeight: 320,
                        overflow: 'auto',
                      }}
                    >
                      {prettyJson(detail.details)}
                    </pre>
                  )}
                </>
              )}
            </DialogContent>
            <DialogActions>
              <Button onClick={() => setDetail(null)}>Close</Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </Page>
  );
}

function prettyJson(value: string): string {
  try {
    return JSON.stringify(JSON.parse(value), null, 2);
  } catch {
    return value;
  }
}

/** The day before, in India: the default start of an export. */
function istDay(offsetDays: number): string {
  return new Date(Date.now() + 5.5 * 3600_000 + offsetDays * 86_400_000).toISOString().slice(0, 10);
}

/**
 * The sealed audit trail of a period for an auditor (a JSON file): every record, its hash and seal, and the anchors kept
 * outside the database. The auditor checks it on any machine with "HyFib.HealthCare360.Server.exe audit verify-export".
 * It holds patients' data, so the export is itself recorded.
 */
function AuditExportDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const notify = useNotify();
  const [from, setFrom] = useState(() => istDay(-30));
  const [to, setTo] = useState(() => istDay(0));
  const exportFile = useMutation({
    mutationFn: async () => {
      const file = await api.download('/api/v1/admin/audit/export', {
        query: { from: `${from}T00:00:00+05:30`, to: `${to}T23:59:59.999+05:30` },
        timeoutMs: 300_000,
      });
      saveFile(file.blob, file.fileName ?? 'hc360-audit.json');
    },
    onSuccess: () => {
      notify.success('Audit export saved', 'Give the file to the auditor with the anchor file, kept apart.');
      onClose();
    },
    onError: (error) => notify.error(error, 'Could not export the audit log'),
  });
  return (
    <Dialog open={open} onOpenChange={(_, d) => !d.open && !exportFile.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 520 }}>
        <DialogBody>
          <DialogTitle>Export for auditors</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Text>
              The sealed audit records of the period, with their hashes, seals and the anchors kept outside the
              database. An auditor checks the file on any machine with{' '}
              <code>HyFib.HealthCare360.Server.exe audit verify-export</code>. It holds patients&rsquo; data: the export
              is recorded in the audit log.
            </Text>
            <div style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
              <Field label="From" required>
                <Input type="date" value={from} max={to} onChange={(_, d) => setFrom(d.value)} />
              </Field>
              <Field label="To" required>
                <Input type="date" value={to} min={from} onChange={(_, d) => setTo(d.value)} />
              </Field>
            </div>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={exportFile.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              icon={<ArrowDownloadRegular />}
              disabled={exportFile.isPending || !from || !to || to < from}
              onClick={() => exportFile.mutate()}
            >
              {exportFile.isPending ? 'Exporting…' : 'Export'}
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
