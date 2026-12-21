import { Button, Caption1, Field, Input, SearchBox, Select, Text } from '@fluentui/react-components';
import { CalendarAddRegular } from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, useSearchText } from '@hc360/core';
import { DataTable, FilterBar, Page, PageHeader, Section } from '@hc360/ui';
import { useQuery } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { usePermission } from '@/lib/permissions';
import { otKeys, otQueries, SURGERY_STATUSES, type BookingFilters, type SurgeryStatus } from '@/modules/ot/api';
import { surgeryStatusLabel } from '@/modules/ot/labels';
import { PriorityBadge, SideBadge, SurgeryStatusBadge, WhoProgress } from '@/modules/ot/OtBadges';
import { isDateOnly } from '@/modules/ot/shared/datetime';
import { ChargeBadge, NoAccess } from '@/modules/ot/shared/feedback';
import { useFacilityId, useLiveInvalidation } from '@/modules/ot/shared/hooks';

const SORTS = ['scheduledStart', 'bookingNumber', 'status', 'priority', 'createdAt'] as const;

export const Route = createFileRoute('/_app/ot/bookings/')({
  validateSearch: (s: Record<string, unknown>): BookingFilters => ({
    from: isDateOnly(s.from) ? s.from : undefined,
    to: isDateOnly(s.to) ? s.to : undefined,
    status: SURGERY_STATUSES.includes(s.status as SurgeryStatus) ? (s.status as SurgeryStatus) : undefined,
    theatreId: typeof s.theatreId === 'string' && s.theatreId ? s.theatreId : undefined,
    search: typeof s.search === 'string' && s.search ? s.search : undefined,
    sort: SORTS.includes(s.sort as (typeof SORTS)[number]) ? (s.sort as string) : undefined,
    desc: s.desc === true ? true : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? s.page : undefined,
  }),
  component: SurgeriesPage,
});

function SurgeriesPage() {
  const filters = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const facilityId = useFacilityId();
  const canRead = usePermission('ot.read');
  const canBook = usePermission('ot.bookings.manage');
  const [term, setTerm] = useSearchText(filters.search, (text) =>
    navigate({ search: (prev) => ({ ...prev, search: text, page: undefined }), replace: true }),
  );
  const theatres = useQuery({ ...otQueries.theatres(true), enabled: canRead });
  const bookings = useQuery({ ...otQueries.bookings(filters), enabled: canRead });

  useLiveInvalidation(facilityId ? `ot:${facilityId}` : null, 'ot.booking.changed', [otKeys.bookingLists]);

  if (!canRead) {
    return (
      <Page>
        <NoAccess what="surgery records" />
      </Page>
    );
  }

  const set = (patch: Partial<BookingFilters>) =>
    void navigate({ search: (prev) => ({ ...prev, ...patch, page: undefined }) });

  return (
    <Page>
      <PageHeader
        title="Surgeries"
        subtitle="Every booking with its WHO checklist progress. Search by patient name, UHID, mobile or booking number."
        breadcrumbs={[{ label: 'OT calendar', onClick: () => void navigate({ to: '/ot' }) }, { label: 'Surgeries' }]}
        actions={
          canBook && (
            <Button
              appearance="primary"
              icon={<CalendarAddRegular />}
              onClick={() => void navigate({ to: '/ot/book' })}
            >
              Book surgery
            </Button>
          )
        }
      />
      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Search" style={{ flex: '1 1 260px' }}>
              <SearchBox
                value={term}
                onChange={(_, d) => setTerm(d.value)}
                placeholder="Name, UHID, mobile or booking number"
              />
            </Field>
            <Field label="From">
              <Input type="date" value={filters.from ?? ''} onChange={(_, d) => set({ from: d.value || undefined })} />
            </Field>
            <Field label="To">
              <Input
                type="date"
                value={filters.to ?? ''}
                min={filters.from}
                onChange={(_, d) => set({ to: d.value || undefined })}
              />
            </Field>
            <Field label="Status">
              <Select
                value={filters.status ?? ''}
                onChange={(_, d) => set({ status: (d.value || undefined) as SurgeryStatus | undefined })}
              >
                <option value="">All</option>
                {SURGERY_STATUSES.map((s) => (
                  <option key={s} value={s}>
                    {surgeryStatusLabel[s]}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Theatre">
              <Select value={filters.theatreId ?? ''} onChange={(_, d) => set({ theatreId: d.value || undefined })}>
                <option value="">All</option>
                {(theatres.data ?? []).map((t) => (
                  <option key={t.id} value={t.id}>
                    {t.code}
                  </option>
                ))}
              </Select>
            </Field>
          </FilterBar>
        </div>
        <DataTable
          ariaLabel="Surgeries"
          rows={bookings.data?.items}
          loading={bookings.isLoading}
          error={bookings.error}
          onRetry={() => void bookings.refetch()}
          getRowId={(b) => b.id}
          onRowClick={(b) => void navigate({ to: '/ot/bookings/$id', params: { id: b.id } })}
          sort={filters.sort ? { key: filters.sort, desc: Boolean(filters.desc) } : undefined}
          onSortChange={(sort) => set({ sort: sort.key, desc: sort.desc || undefined })}
          columns={[
            // Ten columns needed some 1,350 px, and at a 1280 px window the Status column covered Priority, with the WHO
            // checklist, booking and billing out of view (PC check of 21 Dec 2026, 1280 px window). The theatre now sits
            // under the time, the side and surgeon under the procedure, and billing under the status.
            {
              key: 'scheduledStart',
              header: 'When, theatre',
              sortable: true,
              width: 170,
              render: (b) => (
                <span>
                  {b.scheduledStart
                    ? formatDateTime(b.scheduledStart)
                    : b.preferredDate
                      ? `Prefers ${formatDateOnly(b.preferredDate)}`
                      : 'No slot yet'}
                  {b.theatreCode && <Caption1 block>{b.theatreCode}</Caption1>}
                </span>
              ),
            },
            {
              key: 'patient',
              header: 'Patient',
              wrap: true,
              render: (b) => (
                <span>
                  <Text weight="semibold">{b.patientName}</Text>{' '}
                  <Text size={200}>
                    ({b.age ?? '—'} / {b.gender.charAt(0)})
                  </Text>
                </span>
              ),
            },
            // The side badge starts its own line, so that the column is not made as wide as the name and the badge on
            // one line; the surgeon's name is read whole (cut at 1280x720, 19 Dec 2026).
            {
              key: 'procedure',
              header: 'Procedure, surgeon',
              wrap: true,
              render: (b) => (
                <span>
                  {b.procedureName}
                  <Caption1 block>
                    <SideBadge laterality={b.laterality} size="small" /> {b.surgeonName ?? '—'}
                  </Caption1>
                </span>
              ),
            },
            {
              key: 'priority',
              header: 'Priority',
              sortable: true,
              width: 110,
              render: (b) => <PriorityBadge priority={b.priority} showElective />,
            },
            {
              key: 'who',
              header: 'WHO checklist',
              priority: 'low',
              render: (b) => (
                <WhoProgress
                  signInDone={b.signInDone}
                  timeOutDone={b.timeOutDone}
                  signOutDone={b.signOutDone}
                  compact
                />
              ),
            },
            {
              key: 'status',
              header: 'Status',
              sortable: true,
              render: (b) => (
                <span>
                  <SurgeryStatusBadge status={b.status} inRecovery={b.inRecovery} />
                  <Caption1 block style={{ marginTop: 2 }}>
                    <ChargeBadge status={b.chargeStatus} />
                  </Caption1>
                </span>
              ),
            },
            {
              key: 'bookingNumber',
              header: 'Booking',
              sortable: true,
              priority: 'low',
              fitContent: true,
              render: (b) => <Text font="monospace">{b.bookingNumber}</Text>,
            },
          ]}
          emptyTitle={filters.search ? 'No surgery matches your search' : 'No surgeries match these filters'}
          emptyDescription="Clear the dates or status to see more."
          page={filters.page ?? 1}
          pageSize={25}
          totalCount={bookings.data?.totalCount}
          onPageChange={(page) => void navigate({ search: (prev) => ({ ...prev, page: page > 1 ? page : undefined }) })}
          size="small"
        />
      </Section>
    </Page>
  );
}
