import { Button, Caption1, Field, Input, SearchBox, Select, Switch, Text, tokens } from '@fluentui/react-components';
import { ArrowUndoRegular, CartRegular } from '@fluentui/react-icons';
import { formatDate, formatDateOnly, formatInr, formatTime, humanize, todayIso, useSearchText } from '@hc360/core';
import { DataTable, FilterBar, Page, PageHeader, Section, StatusBadge } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { StorePicker } from '@/modules/inventory/StorePicker';
import { useWorkingStore } from '@/modules/inventory/stores';
import {
  pharmacyQueries,
  SALE_STATUSES,
  type PharmacySaleListItem,
  type SaleFilters,
  type SaleStatus,
  type SaleType,
} from '@/modules/pharmacy/api';
import { PHARMACY_PERMISSIONS as P } from '@/modules/pharmacy/permissions';
import { SaleDrawer } from '@/modules/pharmacy/SaleDrawer';

const DATE = /^\d{4}-\d{2}-\d{2}$/;

/**
 * The statuses the Status filter offers. The pharmacy team asked (Dec 2026) not to filter by Part paid. Part-paid
 * invoices still exist (part on credit, or a balance partly collected): they show under All, with their badge, and
 * under "Only with balance due" with the credit ones. An old link that filters by Part paid opens on All.
 */
const FILTER_STATUSES: readonly SaleStatus[] = SALE_STATUSES.filter((s) => s !== 'PartiallyPaid');

/** How far back the list looks for the invoice when a return is being taken, until the dates are changed. */
const RETURN_DAYS = 30;

interface SalesSearch extends SaleFilters {
  id?: string;
  /** Taking a return: the last month's invoices, each with its Return items button. */
  forReturn?: boolean;
}

export const Route = createFileRoute('/_app/pharmacy/sales')({
  validateSearch: (s: Record<string, unknown>): SalesSearch => ({
    from: typeof s.from === 'string' && DATE.test(s.from) ? s.from : undefined,
    to: typeof s.to === 'string' && DATE.test(s.to) ? s.to : undefined,
    status: FILTER_STATUSES.includes(s.status as SaleStatus) ? (s.status as SaleStatus) : undefined,
    type: s.type === 'Prescription' || s.type === 'Counter' ? (s.type as SaleType) : undefined,
    storeId: typeof s.storeId === 'string' && s.storeId ? s.storeId : undefined,
    withDues: s.withDues === true || s.withDues === 'true' ? true : undefined,
    search: typeof s.search === 'string' && s.search ? s.search : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? s.page : undefined,
    id: typeof s.id === 'string' && s.id ? s.id : undefined,
    forReturn: s.forReturn === true || s.forReturn === 'true' ? true : undefined,
  }),
  component: SalesPage,
});

const STATUS_LABEL: Record<SaleStatus, string> = {
  Paid: 'Paid',
  PartiallyPaid: 'Part paid',
  Credit: 'On credit',
  Cancelled: 'Cancelled',
};

/** Pharmacy invoices: reprint, returns, same-day cancellation and collection of dues. */
function SalesPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const canSell = usePermission(P.sales);
  const canReturn = usePermission(P.returns);
  const working = useWorkingStore('pharmacy-op', { type: 'Pharmacy' });
  const [term, setTerm] = useSearchText(search.search, (text) =>
    navigate({ search: (prev) => ({ ...prev, search: text, page: undefined }), replace: true }),
  );
  const today = todayIso();

  const { id, forReturn, ...filters } = search;
  const returning = forReturn === true && canReturn;
  // A customer rarely brings medicines back the day they were sold, so a return looks through the last month.
  const from = search.from ?? (returning ? todayIso(-RETURN_DAYS) : today);
  const to = search.to ?? (returning ? today : from);
  const sales = useQuery(pharmacyQueries.sales(returning ? { ...filters, from, to } : filters));
  const set = (patch: Partial<SalesSearch>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch, page: undefined }) });
  /** The invoice whose Return items button was pressed: its return form opens with it. */
  const [returnOf, setReturnOf] = useState<string | null>(null);

  return (
    <Page>
      <PageHeader
        title={returning ? 'Take a return' : 'Invoices and returns'}
        subtitle={
          returning
            ? 'Find the invoice by its number, the customer or the UHID, then press Return items and enter what came back.'
            : from === today && to === today
              ? "Today's pharmacy invoices. Open one to reprint, take back items or collect a balance."
              : `From ${formatDateOnly(from)} to ${formatDateOnly(to)}`
        }
        actions={
          <>
            {returning ? (
              <Button onClick={() => void navigate({ search: {} })}>All invoices</Button>
            ) : (
              canReturn && (
                <Button
                  icon={<ArrowUndoRegular />}
                  onClick={() => void navigate({ search: { search: search.search, forReturn: true } })}
                >
                  Take a return
                </Button>
              )
            )}
            {canSell && (
              <Button
                appearance="primary"
                icon={<CartRegular />}
                onClick={() => void navigate({ to: '/pharmacy/sale' })}
              >
                New counter sale
              </Button>
            )}
          </>
        }
      />
      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Search" style={{ flex: '1 1 240px' }}>
              <SearchBox
                value={term}
                onChange={(_, d) => setTerm(d.value)}
                placeholder="Invoice number, customer name or UHID"
              />
            </Field>
            <Field label="From">
              <Input type="date" value={from} max={today} onChange={(_, d) => set({ from: d.value || undefined })} />
            </Field>
            <Field label="To">
              <Input
                type="date"
                value={to}
                min={from}
                max={today}
                onChange={(_, d) => set({ to: d.value || undefined })}
              />
            </Field>
            {working.stores.length > 1 && (
              <StorePicker
                stores={working.stores}
                value={search.storeId ?? null}
                onChange={(storeId) => set({ storeId: storeId ?? undefined })}
                allowAll
                allLabel="All pharmacies"
                label="Pharmacy"
              />
            )}
            <Field label="Type">
              <Select
                value={search.type ?? ''}
                onChange={(_, d) => set({ type: (d.value || undefined) as SaleType | undefined })}
              >
                <option value="">All</option>
                <option value="Prescription">Prescriptions</option>
                <option value="Counter">Counter sales</option>
              </Select>
            </Field>
            <Field label="Status">
              <Select
                value={search.status ?? ''}
                onChange={(_, d) => set({ status: (d.value || undefined) as SaleStatus | undefined })}
              >
                <option value="">All</option>
                {FILTER_STATUSES.map((s) => (
                  <option key={s} value={s}>
                    {STATUS_LABEL[s]}
                  </option>
                ))}
              </Select>
            </Field>
            <Switch
              checked={search.withDues === true}
              onChange={(_, d) => set({ withDues: d.checked || undefined })}
              label="Only with balance due"
            />
          </FilterBar>
        </div>
        <DataTable<PharmacySaleListItem>
          ariaLabel="Pharmacy invoices"
          rows={sales.data?.items}
          loading={sales.isLoading}
          error={sales.error}
          onRetry={() => void sales.refetch()}
          getRowId={(s) => s.id}
          onRowClick={(s) => void navigate({ search: (prev) => ({ ...prev, id: s.id }) })}
          size="small"
          columns={[
            {
              key: 'time',
              header: 'Time',
              width: 110,
              render: (s) => (
                <span>
                  {formatTime(s.soldAt)}
                  {from !== to && <Caption1 block>{formatDate(s.soldAt)}</Caption1>}
                </span>
              ),
            },
            { key: 'invoice', header: 'Invoice', render: (s) => <Text font="monospace">{s.invoiceNumber}</Text> },
            {
              key: 'customer',
              header: 'Customer',
              render: (s) => (
                <span>
                  {s.customerName ?? 'Walk-in'}
                  {s.prescriptionNumber && (
                    <Caption1 block style={{ color: tokens.colorNeutralForeground3 }}>
                      Rx {s.prescriptionNumber}
                    </Caption1>
                  )}
                </span>
              ),
            },
            {
              key: 'type',
              header: 'Type',
              priority: 'low',
              render: (s) => (s.type === 'Prescription' ? 'Prescription' : 'Counter'),
            },
            { key: 'net', header: 'Amount', align: 'end', render: (s) => formatInr(s.netAmount) },
            {
              key: 'due',
              header: 'Due',
              align: 'end',
              render: (s) =>
                s.dueAmount > 0 ? (
                  <Text style={{ color: tokens.colorPaletteRedForeground1 }}>{formatInr(s.dueAmount)}</Text>
                ) : (
                  '—'
                ),
            },
            {
              key: 'returned',
              header: 'Returned',
              align: 'end',
              priority: 'low',
              render: (s) => (s.returnedAmount > 0 ? formatInr(s.returnedAmount) : '—'),
            },
            {
              key: 'status',
              header: 'Status',
              render: (s) => <StatusBadge status={s.status} label={STATUS_LABEL[s.status] ?? humanize(s.status)} />,
            },
          ]}
          rowActions={
            returning
              ? (s) =>
                  s.status !== 'Cancelled' && (
                    <Button
                      size="small"
                      icon={<ArrowUndoRegular />}
                      onClick={() => {
                        setReturnOf(s.id);
                        void navigate({ search: (prev) => ({ ...prev, id: s.id }) });
                      }}
                    >
                      Return items
                    </Button>
                  )
              : undefined
          }
          emptyTitle="No invoices match"
          emptyDescription={
            returning
              ? 'Type the whole invoice number to find it whatever its date, or change the dates.'
              : 'Change the dates or the filters. Invoices appear here as soon as a sale or a prescription is billed.'
          }
          emptyAction={
            canSell ? (
              <Button
                appearance="primary"
                icon={<CartRegular />}
                onClick={() => void navigate({ to: '/pharmacy/sale' })}
              >
                New counter sale
              </Button>
            ) : undefined
          }
          page={search.page ?? 1}
          pageSize={25}
          totalCount={sales.data?.totalCount}
          onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
        />
      </Section>
      {id && (
        <SaleDrawer
          saleId={id}
          startReturn={returnOf === id}
          onClose={() => {
            setReturnOf(null);
            void navigate({ search: (prev) => ({ ...prev, id: undefined }) });
          }}
        />
      )}
    </Page>
  );
}
