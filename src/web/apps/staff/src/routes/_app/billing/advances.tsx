import {
  Button,
  Caption1,
  Field,
  Input,
  SearchBox,
  Select,
  Tab,
  TabList,
  Text,
  tokens,
} from '@fluentui/react-components';
import { ArrowDownloadRegular, PrintRegular, WalletRegular } from '@fluentui/react-icons';
import { formatDateTime, saveFile, todayIso, useSearchText, useSession } from '@hc360/core';
import { ConfirmDialog, DataTable, FilterBar, Page, PageHeader, Section, useNotify, WholeText } from '@hc360/ui';
import { useMutation, useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { useLetterhead } from '@/lib/letterhead';
import { usePermission } from '@/lib/permissions';
import { AdvanceMessages } from '@/modules/billing/AdvanceMessages';
import {
  ADVANCE_MESSAGE_LABEL,
  ADVANCE_PERIOD_LABEL,
  ADVANCE_PERIODS,
  advanceDates,
  allIpAdvances,
  exportIpAdvances,
  ipAdvances,
  type AdvancePeriod,
} from '@/modules/billing/advancesApi';
import { useBillingLive, useBillingPrint } from '@/modules/billing/hooks';
import { modeSummaryLabel } from '@/modules/billing/labels';
import { buildAdvanceListHtml, sendToPrinter } from '@/modules/billing/print';
import { dateParam, enumParam, pageParam, textParam } from '@/modules/billing/searchParams';
import { Amount, NoAccess } from '@/modules/billing/ui';

const PAGE_SIZES = [25, 50, 100] as const;

interface AdvancesSearch {
  q?: string;
  period?: AdvancePeriod;
  from?: string;
  to?: string;
  page?: number;
  size?: number;
  view?: 'whatsapp';
}

export const Route = createFileRoute('/_app/billing/advances')({
  validateSearch: (s: Record<string, unknown>): AdvancesSearch => ({
    q: textParam(s.q, 100),
    period: enumParam(s.period, ADVANCE_PERIODS),
    from: dateParam(s.from),
    to: dateParam(s.to),
    page: pageParam(s.page),
    size: PAGE_SIZES.find((size) => size === Number(s.size)),
    view: s.view === 'whatsapp' ? 'whatsapp' : undefined,
  }),
  component: AdvancesPage,
});

/**
 * The IP advance list, laid out as the reception's earlier system had it (Nana Hospitals, 17 Dec 2026): every advance of a
 * period with its patient, stay, doctor and ward, the total, and a reprint of each receipt. An advance is never edited or
 * deleted here: money that did not arrive is reversed on Receipts, with a second person's approval.
 */
function AdvancesPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const notify = useNotify();
  const letterhead = useLetterhead();
  const printedBy = useSession((s) => s.user?.displayName) ?? '';
  const canRead = usePermission(['billing.charges.read', 'billing.payments.collect', 'billing.deposits']);
  const canReprint = usePermission(['billing.charges.read', 'billing.payments.collect']);
  const canOpenAccount = usePermission(['billing.ip.manage', 'billing.charges.read']);
  const canCollect = usePermission('billing.deposits');
  // Checks the receipts someone else took, and sends them on WhatsApp.
  const canCheck = usePermission('billing.advances.send');
  const { printReceiptById } = useBillingPrint();
  const [confirming, setConfirming] = useState(false);
  const [term, setTerm] = useSearchText(search.q, (text) =>
    navigate({ search: (prev) => ({ ...prev, q: text, page: undefined }), replace: true }),
  );
  useBillingLive();

  const view = canCheck && (search.view === 'whatsapp' || !canRead) ? 'whatsapp' : 'list';
  const today = todayIso();
  const period = search.period ?? 'today';
  const dates = advanceDates(period, today, search);
  const filters = { ...dates, search: search.q };
  const page = search.page ?? 1;
  const pageSize = search.size ?? PAGE_SIZES[0];
  const list = useQuery({ ...ipAdvances({ ...filters, page, pageSize }), enabled: canRead && view === 'list' });
  const set = (patch: Partial<AdvancesSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch, page: undefined }) });

  const print = useMutation({
    mutationFn: async () =>
      sendToPrinter(
        buildAdvanceListHtml(await allIpAdvances(filters), dates, letterhead, printedBy, new Date().toISOString()),
        'A4',
      ),
    onError: (error) => notify.error(error, 'Could not print the list'),
  });
  const download = useMutation({
    mutationFn: () => exportIpAdvances(filters),
    onSuccess: (file) => {
      saveFile(file.blob, file.fileName ?? `ip-advances-${dates.from}-${dates.to}.csv`);
      notify.success('List downloaded', 'The download was recorded in the audit log.');
    },
    onError: (error) => notify.error(error, 'Could not download the list'),
    onSettled: () => setConfirming(false),
  });

  if (!canRead && !canCheck) {
    return (
      <Page>
        <PageHeader title="IP advance list" />
        <NoAccess what="IP advances" />
      </Page>
    );
  }

  const data = list.data;
  const nothing = !data || data.totalCount === 0;

  return (
    <Page>
      <PageHeader
        title="IP advance list"
        subtitle="Every advance taken for in-patients, by day, week or dates"
        icon={<WalletRegular />}
        actions={
          <>
            <Button
              icon={<PrintRegular />}
              disabled={view !== 'list' || nothing || print.isPending}
              onClick={() => print.mutate()}
            >
              Print list
            </Button>
            <Button
              icon={<ArrowDownloadRegular />}
              disabled={view !== 'list' || nothing || download.isPending}
              onClick={() => setConfirming(true)}
            >
              Download for Excel
            </Button>
            {canCollect && (
              <Button
                appearance="primary"
                icon={<WalletRegular />}
                onClick={() => void navigate({ to: '/billing/deposits' })}
              >
                Collect IP advance
              </Button>
            )}
          </>
        }
      />
      <Section flush>
        {canCheck && canRead && (
          <div style={{ padding: '0 8px' }}>
            <TabList
              selectedValue={view}
              onTabSelect={(_, d) => void navigate({ search: d.value === 'whatsapp' ? { view: 'whatsapp' } : {} })}
            >
              <Tab value="list">Advances</Tab>
              <Tab value="whatsapp">Receipts for WhatsApp</Tab>
            </TabList>
          </div>
        )}
        {view === 'whatsapp' ? (
          <AdvanceMessages />
        ) : (
          <>
            <div style={{ padding: '0 16px 12px' }}>
              <FilterBar>
                <Field label="Search" style={{ flex: '1 1 260px' }}>
                  <SearchBox
                    value={term}
                    onChange={(_, d) => setTerm(d.value)}
                    placeholder="Advance no., IP no., UHID, mobile or name"
                  />
                </Field>
                <Field label="Period">
                  <Select
                    value={period}
                    onChange={(_, d) => {
                      const next = d.value as AdvancePeriod;
                      // Choosing dates starts from the period on screen.
                      set({
                        period: next === 'today' ? undefined : next,
                        ...(next === 'dates' ? dates : { from: undefined, to: undefined }),
                      });
                    }}
                  >
                    {ADVANCE_PERIODS.map((p) => (
                      <option key={p} value={p}>
                        {ADVANCE_PERIOD_LABEL[p]}
                      </option>
                    ))}
                  </Select>
                </Field>
                {period === 'dates' && (
                  <>
                    <Field label="From">
                      <Input
                        type="date"
                        value={dates.from}
                        max={today}
                        onChange={(_, d) => set({ from: d.value || undefined })}
                      />
                    </Field>
                    <Field label="To">
                      <Input
                        type="date"
                        value={dates.to}
                        max={today}
                        onChange={(_, d) => set({ to: d.value || undefined })}
                      />
                    </Field>
                  </>
                )}
                <Field label="Rows a page">
                  <Select
                    value={String(pageSize)}
                    onChange={(_, d) => set({ size: Number(d.value) === PAGE_SIZES[0] ? undefined : Number(d.value) })}
                  >
                    {PAGE_SIZES.map((size) => (
                      <option key={size} value={size}>
                        {size}
                      </option>
                    ))}
                  </Select>
                </Field>
              </FilterBar>
              {data && data.totalCount > 0 && (
                <Text>
                  Total of {data.totalCount} advance{data.totalCount === 1 ? '' : 's'}:{' '}
                  <Amount value={data.totalAmount} strong />
                  {data.totalReversed > 0 && (
                    <>
                      {' '}
                      · <Amount value={data.totalReversed} /> of it not received
                    </>
                  )}
                </Text>
              )}
            </div>
            <DataTable
              ariaLabel="IP advances"
              rows={data?.items}
              loading={list.isLoading}
              error={list.error}
              onRetry={() => void list.refetch()}
              getRowId={(a) => a.id}
              onRowClick={
                canOpenAccount
                  ? (a) => void navigate({ to: '/billing/ip/$accountId', params: { accountId: a.ipAccountId } })
                  : undefined
              }
              columns={[
                {
                  key: 'no',
                  header: 'Advance no.',
                  fitContent: true,
                  render: (a) => (
                    <span>
                      <Text font="monospace">{a.receiptNumber}</Text>
                      {a.message && (
                        <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                          <WholeText>WhatsApp: {ADVANCE_MESSAGE_LABEL[a.message].toLowerCase()}</WholeText>
                        </Caption1>
                      )}
                    </span>
                  ),
                },
                {
                  key: 'at',
                  header: 'Date',
                  wrap: true,
                  render: (a) => (
                    <span>
                      {formatDateTime(a.receivedAt)}
                      <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                        {[a.receivedByName, a.counter].filter(Boolean).join(' · ') || '—'}
                      </Caption1>
                    </span>
                  ),
                },
                {
                  key: 'patient',
                  header: 'Patient',
                  wrap: true,
                  render: (a) => (
                    <span>
                      <Text weight="semibold">{a.patientName ?? '—'}</Text>
                      <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                        {[a.age, a.gender].filter(Boolean).join(' / ') || '—'}
                      </Caption1>
                    </span>
                  ),
                },
                {
                  key: 'ids',
                  header: 'UHID and IP no.',
                  fitContent: true,
                  render: (a) => (
                    <span>
                      <WholeText>{a.uhid ?? '—'}</WholeText>
                      <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                        <WholeText>{a.admissionNumber}</WholeText>
                      </Caption1>
                    </span>
                  ),
                },
                {
                  key: 'doctor',
                  header: 'Doctor and ward',
                  wrap: true,
                  render: (a) => (
                    <span>
                      {a.doctor ?? '—'}
                      <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                        {a.ward ?? 'No bed yet'}
                      </Caption1>
                    </span>
                  ),
                },
                { key: 'mode', header: 'Mode', priority: 'low', wrap: true, render: (a) => modeSummaryLabel(a.modes) },
                {
                  key: 'amount',
                  header: 'Amount',
                  align: 'end',
                  render: (a) =>
                    a.reversedAmount > 0 ? (
                      <span>
                        <Amount value={a.amount} strong />
                        <Caption1 block>
                          <Amount value={a.reversedAmount} /> not received
                        </Caption1>
                      </span>
                    ) : (
                      <Amount value={a.amount} strong />
                    ),
                },
              ]}
              rowActions={
                canReprint
                  ? (a) => (
                      <Button
                        size="small"
                        appearance="subtle"
                        icon={<PrintRegular />}
                        aria-label={`Reprint ${a.receiptNumber}`}
                        onClick={() => void printReceiptById(a.id)}
                      />
                    )
                  : undefined
              }
              emptyTitle="No advances for this period"
              emptyDescription="Choose another period, or search by advance number, IP number, UHID, mobile or name."
              page={page}
              pageSize={pageSize}
              totalCount={data?.totalCount}
              onPageChange={(next) =>
                void navigate({ search: (prev) => ({ ...prev, page: next > 1 ? next : undefined }) })
              }
              size="small"
            />
          </>
        )}
      </Section>
      <ConfirmDialog
        open={confirming}
        title="Download the advance list?"
        confirmLabel="Download"
        busy={download.isPending}
        onConfirm={() => download.mutate()}
        onCancel={() => setConfirming(false)}
      >
        The file contains patient names and UHIDs, and opens in Excel. The download is recorded in the audit log with
        your name. Keep it on a hospital computer.
      </ConfirmDialog>
    </Page>
  );
}
