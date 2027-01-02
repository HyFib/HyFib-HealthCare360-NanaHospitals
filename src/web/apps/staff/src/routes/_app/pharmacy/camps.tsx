import {
  Button,
  Caption1,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  DrawerBody,
  DrawerFooter,
  DrawerHeader,
  DrawerHeaderTitle,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarBody,
  OverlayDrawer,
  SearchBox,
  Select,
  Spinner,
  Subtitle2,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import {
  AddRegular,
  ArrowUndoRegular,
  CheckmarkRegular,
  DeleteRegular,
  DismissRegular,
  DocumentTableRegular,
  EditRegular,
  PeopleRegular,
  SendRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, formatDateTime, formatInr, isApiError, todayIso, useSearchText } from '@hc360/core';
import {
  DataTable,
  ErrorState,
  FilterBar,
  LoadingState,
  Page,
  PageHeader,
  Section,
  StatusBadge,
  useNotify,
  useUnsavedChanges,
  useValuesChanged,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { CAMP_RECORDS_PERMISSIONS as CAMP_RECORDS } from '@/modules/camp-records/permissions';
import { inventoryQueries } from '@/modules/inventory/api';
import { formatQty, parseNumber } from '@/modules/inventory/format';
import { Detail, DetailGrid, ExpiryText } from '@/modules/inventory/StockBits';
import { StorePicker } from '@/modules/inventory/StorePicker';
import type { PharmacyStockRow } from '@/modules/pharmacy/api';
import { pharmacyKeys } from '@/modules/pharmacy/api';
import {
  CAMP_STATUSES,
  campApi,
  campKeys,
  campQueries,
  campReportSearch,
  campStores,
  campStatusLabel,
  stillOut,
  type CampIssueDto,
  type MedicalCampDetail,
  type MedicalCampListItem,
  type MedicalCampStatus,
} from '@/modules/pharmacy/camps';
import { MedicineSearch } from '@/modules/pharmacy/MedicineSearch';
import { PHARMACY_PERMISSIONS as P } from '@/modules/pharmacy/permissions';

interface CampSearch {
  q?: string;
  status?: MedicalCampStatus;
  page?: number;
  id?: string;
}

export const Route = createFileRoute('/_app/pharmacy/camps')({
  validateSearch: (s: Record<string, unknown>): CampSearch => ({
    q: typeof s.q === 'string' && s.q ? s.q : undefined,
    status:
      typeof s.status === 'string' && (CAMP_STATUSES as readonly string[]).includes(s.status)
        ? (s.status as MedicalCampStatus)
        : undefined,
    page: typeof s.page === 'number' && s.page > 1 ? s.page : undefined,
    id: typeof s.id === 'string' && s.id ? s.id : undefined,
  }),
  component: CampsPage,
});

const useStyles = makeStyles({
  stack: { display: 'flex', flexDirection: 'column', gap: '16px' },
  muted: { color: tokens.colorNeutralForeground3 },
  form: { display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: '12px' },
  wide: { gridColumn: '1 / -1' },
  lineRow: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) 110px 32px',
    gap: '8px',
    alignItems: 'center',
    padding: '6px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  returnRow: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) 110px',
    gap: '8px',
    alignItems: 'center',
    padding: '6px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  links: { display: 'flex', flexWrap: 'wrap', gap: '16px' },
});

/** Medical camps and the medicines given free of cost at them: no bill, the stock leaves at cost. */
function CampsPage() {
  const search = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  const canRun = usePermission(P.camps);
  const [term, setTerm] = useSearchText(search.q, (text) =>
    navigate({ search: (prev) => ({ ...prev, q: text, page: undefined }), replace: true }),
  );
  const [planning, setPlanning] = useState(false);
  const { id, ...filters } = search;
  const camps = useQuery(campQueries.list({ search: filters.q, status: filters.status, page: filters.page }));

  return (
    <Page>
      <PageHeader
        title="Medical camps"
        subtitle="Medicines given free of cost at camps: issued from a pharmacy store earliest expiry first, with no bill. What comes back unused goes into the same batch."
        actions={
          canRun && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setPlanning(true)}>
              New camp
            </Button>
          )
        }
      />
      <Section flush>
        <div style={{ padding: '0 16px 12px' }}>
          <FilterBar>
            <Field label="Camp, place or number" style={{ flex: '1 1 260px' }}>
              <SearchBox value={term} onChange={(_, d) => setTerm(d.value)} placeholder="e.g. eye camp, Andipatti" />
            </Field>
            <Field label="State" style={{ flex: '0 1 180px' }}>
              <Select
                value={search.status ?? ''}
                onChange={(_, d) =>
                  void navigate({
                    search: (prev) => ({
                      ...prev,
                      status: (d.value || undefined) as MedicalCampStatus | undefined,
                      page: undefined,
                    }),
                  })
                }
              >
                <option value="">All camps</option>
                {CAMP_STATUSES.map((s) => (
                  <option key={s} value={s}>
                    {campStatusLabel[s]}
                  </option>
                ))}
              </Select>
            </Field>
          </FilterBar>
        </div>
        <DataTable<MedicalCampListItem>
          ariaLabel="Medical camps"
          rows={camps.data?.items}
          loading={camps.isLoading}
          error={camps.error}
          onRetry={() => void camps.refetch()}
          getRowId={(c) => c.id}
          onRowClick={(c) => void navigate({ search: (prev) => ({ ...prev, id: c.id }) })}
          size="small"
          columns={[
            { key: 'day', header: 'Camp day', fitContent: true, render: (c) => formatDateOnly(c.campDate) },
            {
              key: 'camp',
              header: 'Camp',
              render: (c) => (
                <span>
                  <Text weight="semibold">{c.name}</Text> <Caption1>{c.number}</Caption1>
                </span>
              ),
            },
            { key: 'place', header: 'Place', render: (c) => c.place },
            { key: 'people', header: 'People seen', align: 'end', priority: 'low', render: (c) => c.peopleSeen ?? '—' },
            { key: 'cost', header: 'Given at cost', align: 'end', render: (c) => formatInr(c.costValue) },
            { key: 'mrp', header: 'At MRP', align: 'end', priority: 'low', render: (c) => formatInr(c.mrpValue) },
            {
              key: 'status',
              header: 'Status',
              render: (c) => <StatusBadge status={c.status} label={campStatusLabel[c.status]} />,
            },
          ]}
          emptyTitle="No camps found"
          emptyDescription="Record a camp here before its medicines leave the pharmacy."
          page={search.page ?? 1}
          pageSize={25}
          totalCount={camps.data?.totalCount}
          onPageChange={(p) => void navigate({ search: (prev) => ({ ...prev, page: p > 1 ? p : undefined }) })}
        />
      </Section>
      {id && (
        <CampDrawer campId={id} onClose={() => void navigate({ search: (prev) => ({ ...prev, id: undefined }) })} />
      )}
      {planning && (
        <CampFormDialog
          onClose={() => setPlanning(false)}
          onSaved={(newId) => {
            setPlanning(false);
            void navigate({ search: (prev) => ({ ...prev, id: newId }) });
          }}
        />
      )}
    </Page>
  );
}

function CampDrawer({ campId, onClose }: { campId: string; onClose: () => void }) {
  const styles = useStyles();
  const canRun = usePermission(P.camps);
  const canSeeVisitors = usePermission(CAMP_RECORDS.manage);
  const canEnterVisitors = usePermission(CAMP_RECORDS.enter);
  const navigate = useNavigate();
  const camp = useQuery(campQueries.detail(campId));
  const [dialog, setDialog] = useState<'edit' | 'issue' | 'close' | 'cancel' | null>(null);
  const [takingBack, setTakingBack] = useState<CampIssueDto | null>(null);
  const c = camp.data;
  const open = c?.status === 'Open' && canRun;

  return (
    <OverlayDrawer open position="end" size="large" onOpenChange={(_, d) => !d.open && onClose()}>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={<Button appearance="subtle" icon={<DismissRegular />} aria-label="Close" onClick={onClose} />}
        >
          {c ? `${c.name} (${c.number})` : 'Camp'}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        {camp.isLoading && <LoadingState />}
        {camp.error && <ErrorState error={camp.error} onRetry={() => void camp.refetch()} />}
        {c && (
          <div className={styles.stack}>
            <DetailGrid>
              <Detail label="Camp day">{formatDateOnly(c.campDate)}</Detail>
              <Detail label="Place">{c.place}</Detail>
              <Detail label="Organiser">{c.organiser ?? '—'}</Detail>
              <Detail label="Doctor">{c.doctorName ?? '—'}</Detail>
              <Detail label="Medicines from">{c.storeName ?? '—'}</Detail>
              <Detail label="People seen">
                {c.peopleSeen ?? '—'}
                {c.peopleRecorded > 0 && ` (${c.peopleRecorded} recorded by name)`}
              </Detail>
              <Detail label="Given at cost">{formatInr(c.costValue)}</Detail>
              <Detail label="At MRP">{formatInr(c.mrpValue)}</Detail>
              <Detail label="GST on cost">{formatInr(c.inputGst)}</Detail>
              <Detail label="State">
                {campStatusLabel[c.status]}
                {c.closedAt && ` on ${formatDateTime(c.closedAt)}${c.closedBy ? ` by ${c.closedBy}` : ''}`}
              </Detail>
            </DetailGrid>
            {c.cancelReason && <Caption1>Cancelled: {c.cancelReason}</Caption1>}
            {c.notes && <Caption1>{c.notes}</Caption1>}
            <div className={styles.links}>
              {(canSeeVisitors || canEnterVisitors) && c.status !== 'Cancelled' && (
                <Button
                  appearance="transparent"
                  size="small"
                  icon={<PeopleRegular />}
                  onClick={() =>
                    void navigate({
                      to: canSeeVisitors ? '/camp-records' : '/camp-records/enter',
                      search: { camp: c.id },
                    })
                  }
                >
                  Camp visitors
                </Button>
              )}
              {(['camp-medicines-issued', 'camp-summary'] as const).map((reportId) => (
                <Button
                  key={reportId}
                  appearance="transparent"
                  size="small"
                  icon={<DocumentTableRegular />}
                  onClick={() =>
                    void navigate({
                      to: '/analytics/reports/$reportId',
                      params: { reportId },
                      search: campReportSearch(c.campDate),
                    })
                  }
                >
                  {reportId === 'camp-summary' ? 'Camp summary report' : 'Camp medicines report'}
                </Button>
              ))}
            </div>
            <div>
              <Subtitle2 as="h3">Medicines given</Subtitle2>
              <DataTable
                ariaLabel="Medicines given at the camp"
                rows={c.items}
                getRowId={(t) => t.itemId}
                size="small"
                columns={[
                  { key: 'item', header: 'Medicine', wrap: true, render: (t) => t.itemName },
                  { key: 'issued', header: 'Issued', align: 'end', render: (t) => formatQty(t.issued) },
                  { key: 'back', header: 'Came back', align: 'end', render: (t) => formatQty(t.returned) },
                  { key: 'given', header: 'Given', align: 'end', render: (t) => formatQty(t.given) },
                  { key: 'cost', header: 'At cost', align: 'end', render: (t) => formatInr(t.costValue) },
                  { key: 'mrp', header: 'At MRP', align: 'end', priority: 'low', render: (t) => formatInr(t.mrpValue) },
                ]}
                emptyTitle="Nothing issued yet"
                emptyDescription="Issue the camp's medicines from the pharmacy before it starts."
              />
            </div>
            {c.issues.map((issue) => (
              <div key={issue.id}>
                <Subtitle2 as="h3">
                  Issue {issue.number}, {formatDateTime(issue.issuedAt)}
                </Subtitle2>
                <Caption1 block className={styles.muted}>
                  From {issue.storeName ?? 'the pharmacy'}
                  {issue.issuedBy ? `, by ${issue.issuedBy}` : ''}
                  {issue.remarks ? `: ${issue.remarks}` : ''}
                </Caption1>
                <DataTable
                  ariaLabel={`Issue ${issue.number}`}
                  rows={issue.lines}
                  getRowId={(l) => l.id}
                  size="small"
                  columns={[
                    { key: 'item', header: 'Medicine', wrap: true, render: (l) => l.itemName },
                    {
                      key: 'batch',
                      header: 'Batch',
                      fitContent: true,
                      render: (l) => <Text font="monospace">{l.batchNumber}</Text>,
                    },
                    {
                      key: 'exp',
                      header: 'Expiry',
                      priority: 'low',
                      render: (l) => <ExpiryText date={l.expiryDate} />,
                    },
                    {
                      key: 'qty',
                      header: 'Qty',
                      align: 'end',
                      render: (l) => (
                        <span>
                          {formatQty(l.quantity)}
                          {l.returnedQuantity > 0 && (
                            <Caption1 block className={styles.muted}>
                              {formatQty(l.returnedQuantity)} back
                            </Caption1>
                          )}
                        </span>
                      ),
                    },
                    { key: 'cost', header: 'At cost', align: 'end', render: (l) => formatInr(l.costValue) },
                  ]}
                />
                {open && issue.lines.some((l) => stillOut(l) > 0) && (
                  <Button
                    size="small"
                    icon={<ArrowUndoRegular />}
                    style={{ marginTop: 8 }}
                    onClick={() => setTakingBack(issue)}
                  >
                    Take back unused
                  </Button>
                )}
              </div>
            ))}
          </div>
        )}
      </DrawerBody>
      <DrawerFooter>
        {c && open && (
          <>
            <Button appearance="primary" icon={<SendRegular />} onClick={() => setDialog('issue')}>
              Issue medicines
            </Button>
            <Button icon={<EditRegular />} onClick={() => setDialog('edit')}>
              Edit
            </Button>
            <Button icon={<CheckmarkRegular />} onClick={() => setDialog('close')}>
              Close camp
            </Button>
            <Button icon={<DeleteRegular />} onClick={() => setDialog('cancel')}>
              Cancel camp
            </Button>
          </>
        )}
      </DrawerFooter>
      {c && dialog === 'edit' && (
        <CampFormDialog camp={c} onClose={() => setDialog(null)} onSaved={() => setDialog(null)} />
      )}
      {c && dialog === 'issue' && <IssueDialog camp={c} onClose={() => setDialog(null)} />}
      {c && dialog === 'close' && <CloseDialog camp={c} onClose={() => setDialog(null)} />}
      {c && dialog === 'cancel' && <CancelDialog camp={c} onClose={() => setDialog(null)} />}
      {c && takingBack && <TakeBackDialog camp={c} issue={takingBack} onClose={() => setTakingBack(null)} />}
    </OverlayDrawer>
  );
}

function useCampSaved() {
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: campKeys.all });
    void queryClient.invalidateQueries({ queryKey: pharmacyKeys.stock });
  };
}

function ErrorBar({ error, fallback }: { error: unknown; fallback: string }) {
  if (!error) return null;
  return (
    <MessageBar intent="error">
      <MessageBarBody>{isApiError(error) ? error.userMessage : fallback}</MessageBarBody>
    </MessageBar>
  );
}

/** Records a new camp, or changes an open camp's details. */
function CampFormDialog({
  camp,
  onClose,
  onSaved,
}: {
  camp?: MedicalCampDetail;
  onClose: () => void;
  onSaved: (id: string) => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const saved = useCampSaved();
  const stores = useQuery(inventoryQueries.stores('Pharmacy'));
  const [form, setForm] = useState({
    name: camp?.name ?? '',
    campDate: camp?.campDate ?? todayIso(),
    place: camp?.place ?? '',
    organiser: camp?.organiser ?? '',
    doctorName: camp?.doctorName ?? '',
    storeId: camp?.storeId ?? '',
    peopleSeen: camp?.peopleCounted?.toString() ?? '',
    notes: camp?.notes ?? '',
  });
  const set = (patch: Partial<typeof form>) => setForm((prev) => ({ ...prev, ...patch }));
  const offered = campStores(stores.data ?? [], camp?.storeId);
  const storeId = form.storeId || offered.find((s) => s.isActive)?.id || '';
  const people = form.peopleSeen.trim() ? parseNumber(form.peopleSeen) : null;
  const valid =
    form.name.trim().length >= 3 &&
    form.place.trim().length >= 2 &&
    Boolean(form.campDate) &&
    Boolean(storeId) &&
    (people === null || (Number.isInteger(people) && people >= 0));
  const submit = useMutation({
    mutationFn: async () => {
      const body = {
        name: form.name.trim(),
        campDate: form.campDate,
        place: form.place.trim(),
        organiser: form.organiser.trim() || null,
        doctorName: form.doctorName.trim() || null,
        storeId,
        peopleSeen: people,
        notes: form.notes.trim() || null,
      };
      if (camp) {
        await campApi.update(camp.id, { ...body, version: camp.version });
        return camp.id;
      }
      return (await campApi.plan(body)).id;
    },
    onSuccess: (id) => {
      notify.success(camp ? 'Camp updated' : 'Camp recorded', camp ? undefined : 'Issue its medicines from here.');
      saved();
      onSaved(id);
    },
  });
  const guard = useUnsavedChanges({ dirty: useValuesChanged(form), busy: submit.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 680, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>{camp ? `Edit camp ${camp.number}` : 'New medical camp'}</DialogTitle>
          <DialogContent className={styles.form}>
            <Field label="Camp" required className={styles.wide}>
              <Input
                value={form.name}
                maxLength={200}
                autoFocus
                onChange={(_, d) => set({ name: d.value })}
                placeholder="e.g. Free eye camp"
              />
            </Field>
            <Field label="Camp day" required>
              <Input type="date" value={form.campDate} onChange={(_, d) => set({ campDate: d.value })} />
            </Field>
            <Field label="Place" required>
              <Input
                value={form.place}
                maxLength={200}
                onChange={(_, d) => set({ place: d.value })}
                placeholder="Village, school or hall"
              />
            </Field>
            <Field label="Organiser or sponsor">
              <Input value={form.organiser} maxLength={200} onChange={(_, d) => set({ organiser: d.value })} />
            </Field>
            <Field label="Doctor in charge">
              <Input value={form.doctorName} maxLength={120} onChange={(_, d) => set({ doctorName: d.value })} />
            </Field>
            <StorePicker
              stores={offered}
              value={storeId}
              onChange={(id) => set({ storeId: id ?? '' })}
              label="Medicines from"
              loading={stores.isLoading}
              required
            />
            <Field label="People seen" hint="Can be filled in when the camp is closed.">
              <Input type="number" min={0} value={form.peopleSeen} onChange={(_, d) => set({ peopleSeen: d.value })} />
            </Field>
            <Field label="Notes" className={styles.wide}>
              <Textarea value={form.notes} maxLength={1000} onChange={(_, d) => set({ notes: d.value })} />
            </Field>
            <div className={styles.wide}>
              <ErrorBar error={submit.error} fallback="Nothing was saved." />
            </div>
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={submit.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || submit.isPending}
              icon={submit.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => submit.mutate()}
            >
              Save
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

interface IssueLine {
  row: PharmacyStockRow;
  quantity: string;
}

/** Sends medicines to the camp: the earliest expiry goes first, nothing is billed. */
function IssueDialog({ camp, onClose }: { camp: MedicalCampDetail; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const saved = useCampSaved();
  const stores = useQuery(inventoryQueries.stores('Pharmacy'));
  const [storeId, setStoreId] = useState(camp.storeId);
  const [lines, setLines] = useState<IssueLine[]>([]);
  const [remarks, setRemarks] = useState('');
  const planned = lines.map((l) => {
    const quantity = parseNumber(l.quantity) ?? 0;
    return { ...l, value: quantity, invalid: quantity <= 0 || quantity > l.row.available };
  });
  const valid = planned.length > 0 && planned.every((l) => !l.invalid);
  const submit = useMutation({
    mutationFn: () =>
      campApi.issue(camp.id, {
        storeId,
        remarks: remarks.trim() || null,
        lines: planned.map((l) => ({ itemId: l.row.itemId, quantity: l.value })),
      }),
    onSuccess: (created) => {
      const short = created.shortfalls.map((s) => `${s.itemName}: ${formatQty(s.issued)} of ${formatQty(s.requested)}`);
      notify.success(
        `Issue ${created.number} sent to the camp`,
        short.length > 0
          ? `Not all was in stock, so less went: ${short.join('; ')}.`
          : `${formatInr(created.costValue)} at cost, free of cost to the camp.`,
      );
      saved();
      onClose();
    },
  });
  const guard = useUnsavedChanges({ dirty: useValuesChanged({ lines, remarks }), busy: submit.isPending, onClose });
  const add = (row: PharmacyStockRow) =>
    setLines((prev) => (prev.some((l) => l.row.itemId === row.itemId) ? prev : [...prev, { row, quantity: '' }]));

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 720, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>Issue medicines to {camp.name}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Caption1>
              Free of cost: no bill or invoice is made. The batch expiring first goes first, and the stock leaves at its
              cost. Schedule H1, X and narcotic medicines are not issued to camps.
            </Caption1>
            <StorePicker
              stores={campStores(stores.data ?? [], camp.storeId)}
              value={storeId}
              onChange={(id) => {
                setStoreId(id ?? camp.storeId);
                setLines([]);
              }}
              label="From store"
              loading={stores.isLoading}
            />
            <MedicineSearch storeId={storeId} onPick={add} label="Add a medicine" />
            {planned.length > 0 && (
              <div>
                <div className={styles.lineRow}>
                  <Caption1 className={styles.muted}>Medicine</Caption1>
                  <Caption1 className={styles.muted}>Quantity</Caption1>
                  <span />
                </div>
                {planned.map((l) => (
                  <div key={l.row.itemId} className={styles.lineRow}>
                    <span>
                      <Text weight="semibold">{l.row.name}</Text>
                      <Caption1 block className={styles.muted}>
                        {formatQty(l.row.available)} {l.row.baseUnit} in stock
                      </Caption1>
                    </span>
                    <Field
                      validationState={l.quantity && l.invalid ? 'error' : 'none'}
                      validationMessage={l.quantity && l.invalid ? `Up to ${formatQty(l.row.available)}` : undefined}
                    >
                      <Input
                        type="number"
                        min={0}
                        aria-label={`Quantity of ${l.row.name}`}
                        value={l.quantity}
                        onChange={(_, d) =>
                          setLines((prev) =>
                            prev.map((p) => (p.row.itemId === l.row.itemId ? { ...p, quantity: d.value } : p)),
                          )
                        }
                      />
                    </Field>
                    <Button
                      appearance="subtle"
                      icon={<DismissRegular />}
                      aria-label={`Remove ${l.row.name}`}
                      onClick={() => setLines((prev) => prev.filter((p) => p.row.itemId !== l.row.itemId))}
                    />
                  </div>
                ))}
              </div>
            )}
            <Field label="Handed to, or what it is for">
              <Input
                value={remarks}
                maxLength={300}
                onChange={(_, d) => setRemarks(d.value)}
                placeholder="e.g. Camp kit, given to the camp nurse"
              />
            </Field>
            <ErrorBar error={submit.error} fallback="Nothing was issued." />
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={submit.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || submit.isPending}
              icon={submit.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => submit.mutate()}
            >
              Issue free of cost
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

/** Takes back what came home from the camp unused, into the batches it left. */
function TakeBackDialog({
  camp,
  issue,
  onClose,
}: {
  camp: MedicalCampDetail;
  issue: CampIssueDto;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const saved = useCampSaved();
  const [quantities, setQuantities] = useState<Record<string, string>>({});
  const [reason, setReason] = useState('');
  const items = issue.lines.filter((l) => stillOut(l) > 0);
  const planned = items.map((line) => {
    const quantity = parseNumber(quantities[line.id] ?? '') ?? 0;
    const max = stillOut(line);
    return { line, quantity, max, invalid: quantity < 0 || quantity > max };
  });
  const chosen = planned.filter((p) => p.quantity > 0 && !p.invalid);
  const valid = chosen.length > 0 && !planned.some((p) => p.invalid) && reason.trim().length >= 3;
  const submit = useMutation({
    mutationFn: () =>
      campApi.takeBack(
        camp.id,
        issue.id,
        chosen.map((p) => ({ campIssueLineId: p.line.id, quantity: p.quantity })),
        reason.trim(),
      ),
    onSuccess: () => {
      notify.success('Taken back', 'The medicines are back in their batches.');
      saved();
      onClose();
    },
  });
  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ quantities, reason }),
    busy: submit.isPending,
    onClose,
  });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 640, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>Take back unused from issue {issue.number}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Caption1>
              Sealed, in-date packs that came back from the camp go back into the batch they left. A damaged pack is
              taken back and then written off with a stock adjustment.
            </Caption1>
            <div>
              <div className={styles.returnRow}>
                <Caption1 className={styles.muted}>Medicine</Caption1>
                <Caption1 className={styles.muted}>Qty back</Caption1>
              </div>
              {planned.map((p, index) => (
                <div key={p.line.id} className={styles.returnRow}>
                  <span>
                    <Text weight="semibold">{p.line.itemName}</Text>
                    <Caption1 block className={styles.muted}>
                      Batch {p.line.batchNumber} · up to {formatQty(p.max)}
                    </Caption1>
                  </span>
                  <Field
                    validationState={p.invalid ? 'error' : 'none'}
                    validationMessage={p.invalid ? `Max ${formatQty(p.max)}` : undefined}
                  >
                    <Input
                      type="number"
                      min={0}
                      aria-label={`Quantity of ${p.line.itemName} back`}
                      value={quantities[p.line.id] ?? ''}
                      autoFocus={index === 0}
                      onChange={(_, d) => setQuantities((prev) => ({ ...prev, [p.line.id]: d.value }))}
                    />
                  </Field>
                </div>
              ))}
            </div>
            <Field label="Reason" required>
              <Input
                value={reason}
                maxLength={300}
                onChange={(_, d) => setReason(d.value)}
                placeholder="e.g. Left over at the end of the camp"
              />
            </Field>
            <ErrorBar error={submit.error} fallback="Nothing was taken back." />
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={submit.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || submit.isPending}
              icon={submit.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => submit.mutate()}
            >
              Take back
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

/** Closes the camp: what is still out counts as given. */
function CloseDialog({ camp, onClose }: { camp: MedicalCampDetail; onClose: () => void }) {
  const notify = useNotify();
  const saved = useCampSaved();
  const recorded = camp.peopleRecorded;
  const [people, setPeople] = useState(
    camp.peopleCounted !== null && camp.peopleCounted >= recorded ? camp.peopleCounted.toString() : '',
  );
  const count = people.trim() ? parseNumber(people) : null;
  const tooFew = count !== null && count < recorded;
  const valid = count === null || (Number.isInteger(count) && count >= 0 && !tooFew);
  const submit = useMutation({
    mutationFn: () => campApi.close(camp.id, count, camp.version),
    onSuccess: () => {
      notify.success('Camp closed', `${formatInr(camp.costValue)} at cost given free of cost.`);
      saved();
      onClose();
    },
  });

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !submit.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 520, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>Close {camp.name}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Caption1>
              Take back what came home unused first. Once closed, what is still out counts as given at the camp (
              {formatInr(camp.costValue)} at cost, {formatInr(camp.mrpValue)} at MRP), and nothing more is issued or
              taken back.
            </Caption1>
            <Field
              label="People seen"
              hint={recorded > 0 ? `${recorded} recorded by name. Leave empty to use ${recorded}.` : undefined}
              validationState={tooFew ? 'error' : 'none'}
              validationMessage={tooFew ? `At least ${recorded}: that many are recorded by name.` : undefined}
            >
              <Input type="number" min={0} value={people} autoFocus onChange={(_, d) => setPeople(d.value)} />
            </Field>
            <ErrorBar error={submit.error} fallback="The camp was not closed." />
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={submit.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!valid || submit.isPending}
              icon={submit.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => submit.mutate()}
            >
              Close camp
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/** Cancels a camp that did not take place, once everything issued to it came back. */
function CancelDialog({ camp, onClose }: { camp: MedicalCampDetail; onClose: () => void }) {
  const notify = useNotify();
  const saved = useCampSaved();
  const [reason, setReason] = useState('');
  const stillAtCamp = camp.items.some((t) => t.given > 0);
  const tookPlace = camp.peopleRecorded > 0;
  const submit = useMutation({
    mutationFn: () => campApi.cancel(camp.id, reason.trim(), camp.version),
    onSuccess: () => {
      notify.success('Camp cancelled');
      saved();
      onClose();
    },
  });

  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !submit.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 520, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>Cancel {camp.name}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            {tookPlace ? (
              <MessageBar intent="warning">
                <MessageBarBody>
                  People are recorded at this camp, so it took place. Close it instead of cancelling it.
                </MessageBarBody>
              </MessageBar>
            ) : stillAtCamp ? (
              <MessageBar intent="warning">
                <MessageBarBody>
                  Medicines are still issued to this camp. Take them back first; a camp that took place is closed, not
                  cancelled.
                </MessageBarBody>
              </MessageBar>
            ) : (
              <Field label="Why it did not take place" required>
                <Input value={reason} maxLength={300} autoFocus onChange={(_, d) => setReason(d.value)} />
              </Field>
            )}
            <ErrorBar error={submit.error} fallback="The camp was not cancelled." />
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={submit.isPending}>
              Keep the camp
            </Button>
            <Button
              appearance="primary"
              disabled={tookPlace || stillAtCamp || reason.trim().length < 3 || submit.isPending}
              icon={submit.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => submit.mutate()}
            >
              Cancel camp
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
