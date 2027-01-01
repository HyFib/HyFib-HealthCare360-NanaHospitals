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
  DrawerBody,
  DrawerHeader,
  DrawerHeaderTitle,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  OverlayDrawer,
  Select,
  Spinner,
  Text,
  Textarea,
  useRestoreFocusTarget,
} from '@fluentui/react-components';
import { AddRegular, DismissRegular } from '@fluentui/react-icons';
import { formatDateTime, formatTime, isApiError, todayIso } from '@hc360/core';
import { DataTable, Page, PageHeader, Section, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useEffect, useRef, useState } from 'react';
import { usePermission } from '@/lib/permissions';
import { inventoryQueries } from '@/modules/inventory/api';
import {
  COLD_UNIT_KINDS,
  celsius,
  coldChainApi,
  coldChainKeys,
  coldChainQueries,
  coldUnitKindLabel,
  isoToLocal,
  localToIso,
  MANUAL_BACKDATE_HOURS,
  MAX_RACK_LENGTH,
  MIN_EVIDENCE_LENGTH,
  MIN_OUT_OF_USE_REASON_LENGTH,
  rangeWords,
  type ColdChainCheckStatus,
  type ColdChainExcursionDto,
  type ColdChainHeldBatchDto,
  type ColdChainLoggerKey,
  type ColdStoragePlaceDto,
  type ColdStorageUnitDto,
  type ColdUnitKind,
} from '@/modules/inventory/coldChain';
import { formatQty } from '@/modules/inventory/format';
import { SUPPLY_PERMISSIONS as S } from '@/modules/inventory/permissions';
import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { StorePicker } from '@/modules/inventory/StorePicker';

export const Route = createFileRoute('/_app/inventory/cold-chain')({
  component: ColdChainPage,
});

const checkTone: Record<ColdChainCheckStatus, 'success' | 'warning' | 'danger' | 'informative'> = {
  Taken: 'success',
  Due: 'warning',
  Missed: 'danger',
  Upcoming: 'informative',
};

/**
 * The cold-chain temperature log: each refrigerator and freezer with its last reading and today's two checks (06:00–11:00
 * and 16:00–21:00), readings entered by hand, the daily register, and excursions with what was done about the stock.
 */
function ColdChainPage() {
  const canRecord = usePermission(S.coldChainRecord);
  const canManage = usePermission(S.coldChainManage);
  const [storeId, setStoreId] = useState<string>('');
  const stores = useQuery(inventoryQueries.stores());
  const units = useQuery(coldChainQueries.units(storeId || undefined));
  const excursions = useQuery(coldChainQueries.excursions(storeId || undefined, true));
  const places = useQuery(coldChainQueries.places(storeId || undefined));
  const [placing, setPlacing] = useState<ColdStoragePlaceDto | null>(null);
  const [recording, setRecording] = useState<ColdStorageUnitDto | null>(null);
  const [register, setRegister] = useState<ColdStorageUnitDto | null>(null);
  const [editing, setEditing] = useState<ColdStorageUnitDto | 'new' | null>(null);
  const [acting, setActing] = useState<ColdChainExcursionDto | null>(null);
  // The open dialog follows the list as it refreshes, so each decision shows at once and the dialog stays open for the
  // next. Once the excursion leaves the list (its last batch decided and its action recorded), the dialog keeps the copy
  // it last had, not the one it was opened with.
  const listed = acting ? excursions.data?.find((e) => e.id === acting.id) : undefined;
  if (listed && listed !== acting) {
    setActing(listed);
  }
  const unitName = (id: string) => units.data?.find((u) => u.id === id)?.name ?? '';

  return (
    <Page maxWidth={1200}>
      <PageHeader
        title="Cold chain"
        subtitle="Refrigerator and freezer temperatures: read twice a day, every excursion alerted to the store's in-charge"
        actions={
          canManage && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>
              Add unit
            </Button>
          )
        }
      />
      <Section flush>
        <StorePicker
          stores={stores.data ?? []}
          value={storeId}
          onChange={(id) => setStoreId(id ?? '')}
          allowAll
          loading={stores.isLoading}
        />
        <DataTable<ColdStorageUnitDto>
          ariaLabel="Refrigerators and freezers"
          rows={units.data}
          loading={units.isLoading}
          error={units.error}
          onRetry={() => void units.refetch()}
          getRowId={(u) => u.id}
          size="small"
          columns={[
            {
              key: 'unit',
              header: 'Unit',
              render: (u) => (
                <span>
                  <Text weight="semibold">{u.name}</Text>{' '}
                  {!u.isActive && (
                    <Badge size="small" appearance="tint" color="informative">
                      Out of use
                    </Badge>
                  )}
                  <Caption1 block>{`${u.storeName} · ${rangeWords(u.minCelsius, u.maxCelsius)}`}</Caption1>
                </span>
              ),
            },
            {
              key: 'last',
              header: 'Last reading',
              render: (u) =>
                u.lastCelsius === null ? (
                  '—'
                ) : (
                  <span>
                    <Text weight="semibold">{celsius(u.lastCelsius)}</Text>{' '}
                    {u.lastOutOfRange && (
                      <Badge size="small" color="danger">
                        Out of range
                      </Badge>
                    )}
                    <Caption1 block>{formatDateTime(u.lastReadingAt)}</Caption1>
                  </span>
                ),
            },
            {
              key: 'checks',
              header: "Today's checks",
              render: (u) => (
                <span>
                  <Badge size="small" appearance="tint" color={checkTone[u.morningCheck]}>
                    {`Morning: ${u.morningCheck}`}
                  </Badge>{' '}
                  <Badge size="small" appearance="tint" color={checkTone[u.eveningCheck]}>
                    {`Evening: ${u.eveningCheck}`}
                  </Badge>
                </span>
              ),
            },
            {
              key: 'logger',
              header: 'Data logger',
              priority: 'low',
              render: (u) =>
                u.hasLogger
                  ? u.lastLoggerReadingAt
                    ? `Last heard ${formatDateTime(u.lastLoggerReadingAt)}`
                    : 'Not heard yet'
                  : '—',
            },
          ]}
          rowActions={(u) => (
            <span>
              {canRecord && (
                <Button size="small" appearance="primary" onClick={() => setRecording(u)}>
                  Record
                </Button>
              )}{' '}
              <Button size="small" appearance="subtle" onClick={() => setRegister(u)}>
                Register
              </Button>
              {canManage && (
                <Button size="small" appearance="subtle" onClick={() => setEditing(u)}>
                  Edit
                </Button>
              )}
            </span>
          )}
        />
      </Section>
      <Section title="Excursions to act on" flush>
        <DataTable<ColdChainExcursionDto>
          ariaLabel="Excursions"
          rows={excursions.data}
          loading={excursions.isLoading}
          error={excursions.error}
          onRetry={() => void excursions.refetch()}
          getRowId={(e) => e.id}
          size="small"
          columns={[
            { key: 'unit', header: 'Unit', render: (e) => unitName(e.unitId) },
            {
              key: 'when',
              header: 'When',
              render: (e) =>
                `${formatDateTime(e.startedAt)}${e.endedAt ? ` – ${formatTime(e.endedAt)}${e.outOfUseReason ? ' (unit taken out of use)' : ''}` : ' (still out of range)'}`,
            },
            {
              key: 'extreme',
              header: 'Reading',
              render: (e) => `${e.extreme}, allowed ${rangeWords(e.minCelsius, e.maxCelsius)}`,
            },
            { key: 'items', header: 'Items stored there', priority: 'low', render: (e) => e.itemsAtRisk ?? '—' },
            { key: 'action', header: 'Action taken', render: (e) => e.actionTaken ?? 'Not recorded' },
            {
              key: 'held',
              header: 'Batches on hold',
              render: (e) =>
                e.batchesBlocked === 0
                  ? 'None'
                  : e.batchesWaiting === 0
                    ? `${e.batchesBlocked} decided`
                    : `${e.batchesWaiting} of ${e.batchesBlocked} waiting for a decision`,
            },
          ]}
          rowActions={
            canRecord || canManage
              ? (e) => (
                  <Button size="small" appearance="subtle" onClick={() => setActing(e)}>
                    {canRecord ? 'Record action' : 'Decide batches'}
                  </Button>
                )
              : undefined
          }
        />
      </Section>
      <Section
        title="Where each medicine is kept"
        description="The cold-chain medicines in stock, with their refrigerator and rack"
        flush
      >
        <DataTable<ColdStoragePlaceDto>
          ariaLabel="Where each medicine is kept"
          rows={places.data}
          loading={places.isLoading}
          error={places.error}
          onRetry={() => void places.refetch()}
          getRowId={(p) => `${p.storeId}-${p.itemId}`}
          size="small"
          emptyTitle="No cold-chain medicines in stock"
          emptyDescription="Medicines marked as cold chain in the item master are listed here once a store with a refrigerator has them."
          columns={[
            {
              key: 'item',
              header: 'Medicine',
              wrap: true,
              render: (p) => (
                <span>
                  <Text weight="semibold">{p.itemName}</Text>
                  <Caption1 block>{p.storeName}</Caption1>
                </span>
              ),
            },
            {
              key: 'unit',
              header: 'Refrigerator',
              wrap: true,
              render: (p) =>
                p.unitName === null ? (
                  'Not set'
                ) : (
                  <span>
                    {p.unitName}{' '}
                    {!p.unitInUse && (
                      <Badge size="small" appearance="tint" color="warning">
                        Out of use
                      </Badge>
                    )}
                  </span>
                ),
            },
            { key: 'rack', header: 'Rack', wrap: true, render: (p) => p.rack ?? '—' },
            { key: 'stock', header: 'In stock', align: 'end', render: (p) => formatQty(p.onHand, p.baseUnit) },
          ]}
          rowActions={
            canManage
              ? (p) => (
                  <Button
                    size="small"
                    appearance="subtle"
                    aria-label={`Set the rack of ${p.itemName}`}
                    onClick={() => setPlacing(p)}
                  >
                    {p.rack === null ? 'Set rack' : 'Change'}
                  </Button>
                )
              : undefined
          }
        />
      </Section>
      {placing && (
        <PlaceDialog
          place={placing}
          units={(units.data ?? []).filter((u) => u.storeId === placing.storeId && u.isActive)}
          onClose={() => setPlacing(null)}
        />
      )}
      {recording && <RecordDialog unit={recording} onClose={() => setRecording(null)} />}
      {register && <RegisterDrawer unit={register} onClose={() => setRegister(null)} />}
      {editing && (
        <UnitDialog
          unit={editing === 'new' ? null : editing}
          stores={(stores.data ?? []).map((s) => ({ id: s.id, name: s.name }))}
          onClose={() => setEditing(null)}
        />
      )}
      {acting && <ActionDialog excursion={acting} onClose={() => setActing(null)} />}
    </Page>
  );
}

/** In which of the store's refrigerators, and on which rack, a medicine is kept. */
function PlaceDialog({
  place,
  units,
  onClose,
}: {
  place: ColdStoragePlaceDto;
  units: ColdStorageUnitDto[];
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const kept = units.some((u) => u.id === place.unitId) ? place.unitId : null;
  const [unitId, setUnitId] = useState(kept ?? (units.length === 1 ? units[0]!.id : ''));
  const [rack, setRack] = useState(place.rack ?? '');
  const save = useMutation({
    mutationFn: () => coldChainApi.savePlace(place, { unitId, rack: rack.trim() }),
    onSuccess: () => {
      notify.success(`${place.itemName}: ${units.find((u) => u.id === unitId)?.name ?? ''}, ${rack.trim()}`);
      void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
      onClose();
    },
  });
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{`Where ${place.itemName} is kept`}</DialogTitle>
          <DialogContent>
            <Field
              label="Refrigerator"
              required
              hint={units.length === 0 ? `${place.storeName} has no refrigerator in use.` : place.storeName}
            >
              <Select value={unitId} onChange={(_, d) => setUnitId(d.value)}>
                <option value="">Choose…</option>
                {units.map((u) => (
                  <option key={u.id} value={u.id}>
                    {u.name}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Rack" required hint="As it is labelled, such as Rack 2. On two racks, name both.">
              <Input value={rack} maxLength={MAX_RACK_LENGTH} onChange={(_, d) => setRack(d.value)} />
            </Field>
            {save.error && (
              <MessageBar intent="error">
                <MessageBarBody>{isApiError(save.error) ? save.error.userMessage : 'Not saved.'}</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            <Button
              appearance="primary"
              disabled={unitId === '' || rack.trim() === '' || save.isPending}
              onClick={() => save.mutate()}
            >
              Save
            </Button>
            <Button onClick={onClose}>Cancel</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/**
 * A reading entered by hand: now, or up to 12 hours back (a night reading entered at handover). On a unit out of use too: a
 * reading taken before it went out of use is checked against what it held then, and one taken since is kept, marked so.
 */
function RecordDialog({ unit, onClose }: { unit: ColdStorageUnitDto; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [value, setValue] = useState('');
  const [takenAt, setTakenAt] = useState('');
  const [note, setNote] = useState('');
  // The times a reading may have been taken, as the dialog opened (the server checks them again).
  const [bounds] = useState(() => ({
    min: isoToLocal(new Date(Date.now() - MANUAL_BACKDATE_HOURS * 3_600_000)),
    max: isoToLocal(new Date(Date.now() + 5 * 60_000)),
  }));
  const reading = Number(value.replace('−', '-'));
  const at = takenAt === '' ? null : localToIso(takenAt);
  const valid =
    value.trim() !== '' &&
    Number.isFinite(reading) &&
    reading >= -100 &&
    reading <= 100 &&
    (takenAt === '' || at !== null);
  const record = useMutation({
    mutationFn: () => coldChainApi.record(unit.id, { celsius: reading, takenAt: at, note: note.trim() || null }),
    onSuccess: (saved) => {
      if (saved.whileOutOfUse) {
        notify.info(
          `${celsius(saved.celsius)} recorded as read while out of use`,
          saved.outOfRange
            ? `Out of range, allowed ${saved.allowedRange}. It holds nothing; the store's in-charge has been alerted in case anything is still in ${unit.name}.`
            : 'It holds nothing, and is not one of the twice-daily checks.',
        );
      } else if (saved.outOfRange) {
        notify.info(
          `${celsius(saved.celsius)} is out of range`,
          `Allowed ${saved.allowedRange}. The store's in-charge has been alerted; record what is done about the stock.`,
        );
      } else {
        notify.success(`${celsius(saved.celsius)} recorded`);
      }
      void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
      onClose();
    },
  });
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{`Temperature of ${unit.name}`}</DialogTitle>
          <DialogContent>
            {!unit.isActive && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>
                    {unit.outOfUseFrom ? `Out of use since ${formatDateTime(unit.outOfUseFrom)}` : 'Out of use'}
                  </MessageBarTitle>
                  A reading taken before it went out of use is checked against what it held then: out of range, it holds
                  the stock that was in the store. One taken since is kept as read while out of use and holds nothing;
                  out of range, the store&apos;s in-charge is alerted.
                </MessageBarBody>
              </MessageBar>
            )}
            <Field label="Reading (°C)" required hint={`Allowed ${rangeWords(unit.minCelsius, unit.maxCelsius)}`}>
              <Input type="number" step={0.1} value={value} onChange={(_, d) => setValue(d.value)} />
            </Field>
            <Field
              label="Taken at (optional)"
              hint={`Empty for now. Up to ${MANUAL_BACKDATE_HOURS} hours back, such as a night reading entered at handover.`}
            >
              <Input
                type="datetime-local"
                value={takenAt}
                min={bounds.min}
                max={bounds.max}
                onChange={(_, d) => setTakenAt(d.value)}
              />
            </Field>
            <Field label="Note (optional)">
              <Textarea value={note} maxLength={300} onChange={(_, d) => setNote(d.value)} />
            </Field>
            {record.error && (
              <MessageBar intent="error">
                <MessageBarBody>{isApiError(record.error) ? record.error.userMessage : 'Not saved.'}</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            <Button appearance="primary" disabled={!valid || record.isPending} onClick={() => record.mutate()}>
              Record
            </Button>
            <Button onClick={onClose}>Cancel</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function RegisterDrawer({ unit, onClose }: { unit: ColdStorageUnitDto; onClose: () => void }) {
  const [date, setDate] = useState(todayIso());
  const register = useQuery(coldChainQueries.register(unit.id, date));
  const r = register.data;
  return (
    <OverlayDrawer open position="end" size="medium" onOpenChange={(_, d) => !d.open && onClose()}>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={<Button appearance="subtle" aria-label="Close" icon={<DismissRegular />} onClick={onClose} />}
        >
          {`Cold-chain register: ${unit.name}`}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        <Field label="Date">
          <Input type="date" value={date} max={todayIso()} onChange={(_, d) => d.value && setDate(d.value)} />
        </Field>
        {!r ? (
          <Spinner label="Loading…" />
        ) : (
          <>
            <Text block>
              {`${r.storeName} · allowed ${rangeWords(r.minCelsius, r.maxCelsius)} · low ${r.lowestCelsius === null ? '—' : celsius(r.lowestCelsius)}, high ${r.highestCelsius === null ? '—' : celsius(r.highestCelsius)}`}
            </Text>
            {r.checks.map((c) => (
              <Text block key={c.slot}>
                {`${c.slot} check: ${c.status}${c.takenAt ? `, ${celsius(c.celsius ?? 0)} at ${formatTime(c.takenAt)} by ${c.recordedBy ?? '—'}` : ''}`}
              </Text>
            ))}
            {r.excursions.map((e) => (
              <MessageBar key={e.id} intent="error" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>{`Excursion ${e.extreme}`}</MessageBarTitle>
                  {`${formatDateTime(e.startedAt)}${e.endedAt ? ` to ${formatTime(e.endedAt)}` : ', still out of range'}. Action: ${e.actionTaken ?? 'not recorded'}.`}
                </MessageBarBody>
              </MessageBar>
            ))}
            <DataTable
              ariaLabel="Readings"
              rows={r.readings}
              getRowId={(x) => x.id}
              size="small"
              columns={[
                { key: 'time', header: 'Time', render: (x) => formatTime(x.takenAt) },
                {
                  key: 'temp',
                  header: 'Reading',
                  render: (x) => (
                    <span>
                      {celsius(x.celsius)}{' '}
                      {x.outOfRange && (
                        <Badge size="small" color="danger">
                          Out of range
                        </Badge>
                      )}{' '}
                      {x.whileOutOfUse && (
                        <Badge size="small" appearance="tint" color="informative">
                          Read while out of use
                        </Badge>
                      )}
                    </span>
                  ),
                },
                {
                  key: 'source',
                  header: 'From',
                  render: (x) => (x.source === 'Logger' ? 'Data logger' : (x.recordedBy ?? 'By hand')),
                },
                { key: 'note', header: 'Note', priority: 'low', render: (x) => x.note ?? '' },
              ]}
            />
          </>
        )}
      </DrawerBody>
    </OverlayDrawer>
  );
}

function UnitDialog({
  unit,
  stores,
  onClose,
}: {
  unit: ColdStorageUnitDto | null;
  stores: { id: string; name: string }[];
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  // Going back from the out-of-use question returns focus to the button that asked it, inside this dialog.
  const restoreFocusTarget = useRestoreFocusTarget();
  const [storeId, setStoreId] = useState(unit?.storeId ?? stores[0]?.id ?? '');
  const [code, setCode] = useState(unit?.code ?? '');
  const [name, setName] = useState(unit?.name ?? '');
  const [kind, setKind] = useState<ColdUnitKind>(unit?.kind ?? 'Refrigerator');
  const [min, setMin] = useState(unit ? String(unit.minCelsius) : '');
  const [max, setMax] = useState(unit ? String(unit.maxCelsius) : '');
  const [key, setKey] = useState<ColdChainLoggerKey | null>(null);
  const [takingOut, setTakingOut] = useState(false);
  const excursionOpen = Boolean(unit?.openExcursionId);
  const save = useMutation({
    mutationFn: async () => {
      await coldChainApi.saveUnit(unit?.id ?? null, {
        storeId,
        code: code.trim(),
        name: name.trim(),
        kind,
        minCelsius: min.trim() === '' ? null : Number(min),
        maxCelsius: max.trim() === '' ? null : Number(max),
        // Saved, a unit stays in use or out of use as it is: only the buttons below change that.
        isActive: unit?.isActive ?? true,
        version: unit?.version ?? null,
      });
    },
    onSuccess: () => {
      notify.success(unit ? 'Unit saved' : 'Unit added');
      void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
      onClose();
    },
  });
  // The unit taken out of use or put back in use, as it is now: each reading moves its version on, so the copy the list had
  // when Edit was clicked is soon stale for a unit whose logger reports every few minutes. It is read afresh when the reason
  // is confirmed, and once more if a reading was saved in between (409), the typed reason kept. The reason goes on its
  // excursion, if one is open (it ends).
  const inUse = useMutation({
    mutationFn: async ({ isActive, reason }: { isActive: boolean; reason: string | null }) => {
      const send = async () => {
        const now = (await coldChainApi.currentUnit(unit!)) ?? unit!;
        await coldChainApi.saveUnit(unit!.id, {
          storeId: now.storeId,
          code: now.code,
          name: now.name,
          kind: now.kind,
          minCelsius: now.minCelsius,
          maxCelsius: now.maxCelsius,
          isActive,
          version: now.version,
          outOfUseReason: reason,
        });
      };
      try {
        await send();
      } catch (error) {
        if (!isApiError(error) || error.code !== 'concurrency') {
          throw error;
        }
        await send();
      }
    },
    onSuccess: (_, { isActive }) => {
      notify.success(isActive ? `${unit!.name} is back in use` : `${unit!.name} is out of use`);
      void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
      onClose();
    },
  });
  const issue = useMutation({
    mutationFn: () => coldChainApi.issueLoggerKey(unit!.id),
    onSuccess: (issued) => {
      setKey(issued);
      void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
    },
  });
  const error = save.error ?? issue.error ?? (takingOut ? null : inUse.error);
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{unit ? `Edit ${unit.name}` : 'Add a refrigerator or freezer'}</DialogTitle>
          <DialogContent>
            <Field label="Store" required>
              <Select value={storeId} onChange={(_, d) => setStoreId(d.value)}>
                {stores.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Code" required>
              <Input value={code} maxLength={24} onChange={(_, d) => setCode(d.value)} />
            </Field>
            <Field label="Name" required>
              <Input value={name} maxLength={100} onChange={(_, d) => setName(d.value)} />
            </Field>
            <Field label="Kind">
              <Select value={kind} onChange={(_, d) => setKind(d.value as ColdUnitKind)}>
                {COLD_UNIT_KINDS.map((k) => (
                  <option key={k} value={k}>
                    {coldUnitKindLabel[k]}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Lowest allowed (°C)" hint="Empty for the kind's default">
              <Input type="number" step={0.1} value={min} onChange={(_, d) => setMin(d.value)} />
            </Field>
            <Field label="Highest allowed (°C)" hint="Empty for the kind's default">
              <Input type="number" step={0.1} value={max} onChange={(_, d) => setMax(d.value)} />
            </Field>
            {unit && (
              <Field label="Data logger" hint="A new key stops the old one. It is shown once: enter it in the logger.">
                <Button onClick={() => issue.mutate()} disabled={issue.isPending}>
                  {unit.hasLogger ? 'Issue a new logger key' : 'Issue a logger key'}
                </Button>
              </Field>
            )}
            {key && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>Logger key (shown once)</MessageBarTitle>
                  <Text font="monospace" block>
                    {key.key}
                  </Text>
                  {`POST readings to ${key.path} with the key in the ${key.header} header.`}
                </MessageBarBody>
              </MessageBar>
            )}
            {unit && (
              <div>
                <Text block weight="semibold">
                  {unit.isActive ? 'In use' : 'Out of use'}
                </Text>
                <Caption1 block>
                  {unit.isActive
                    ? excursionOpen
                      ? 'Out of range now. Once its stock is moved to a working unit, taking it out of use ends its excursion, so the batches it held can be decided.'
                      : 'Move its stock to a working unit before taking it out of use. Out of use, its checks are not alerted and what it reads holds nothing.'
                    : `${unit.outOfUseFrom ? `Since ${formatDateTime(unit.outOfUseFrom)}. ` : ''}What it reads is kept, marked so, and holds nothing. Back in use, it starts afresh: its next reading out of range opens a new excursion.`}
                </Caption1>
                {unit.isActive ? (
                  <Button {...restoreFocusTarget} onClick={() => setTakingOut(true)}>
                    Take out of use
                  </Button>
                ) : (
                  <Button disabled={inUse.isPending} onClick={() => inUse.mutate({ isActive: true, reason: null })}>
                    Put back in use
                  </Button>
                )}
              </div>
            )}
            {takingOut && unit && (
              <ReasonDialog
                title={`Take ${unit.name} out of use?`}
                confirmLabel="Take out of use"
                destructive
                minLength={MIN_OUT_OF_USE_REASON_LENGTH}
                maxLength={500}
                label="Why, and where its stock went"
                placeholder="e.g. Compressor failed; stock moved to the IP pharmacy fridge at 14:20"
                busy={inUse.isPending}
                error={inUse.error}
                onSubmit={(reason) => inUse.mutate({ isActive: false, reason })}
                onClose={() => {
                  inUse.reset();
                  setTakingOut(false);
                }}
              >
                {excursionOpen
                  ? `Move its stock to a working unit first. ${unit.name} is out of range now. Its excursion ends at this moment: the batches it held can then be decided (usable, with evidence and a second person's approval, or discard), and stock received into the store is no longer held for it. Until it is put back in use, what it reads holds nothing.`
                  : `Move its stock to a working unit first. Until ${unit.name} is put back in use, its checks are not alerted and what it reads holds nothing: a reading out of range is alerted, but no stock left in it is held.`}
              </ReasonDialog>
            )}
            {error && (
              <MessageBar intent="error">
                <MessageBarBody>{isApiError(error) ? error.userMessage : 'Not saved.'}</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            <Button
              appearance="primary"
              disabled={!storeId || !code.trim() || !name.trim() || save.isPending}
              onClick={() => save.mutate()}
            >
              Save
            </Button>
            <Button onClick={onClose}>Close</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function ActionDialog({ excursion, onClose }: { excursion: ColdChainExcursionDto; onClose: () => void }) {
  const queryClient = useQueryClient();
  const canManage = usePermission(S.coldChainManage);
  const [action, setAction] = useState(excursion.actionTaken ?? '');
  const save = useMutation({
    mutationFn: () => coldChainApi.recordAction(excursion.id, action.trim()),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
      onClose();
    },
  });
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && onClose()}>
      <DialogSurface>
        <DialogBody>
          <DialogTitle>{`Excursion ${excursion.extreme}`}</DialogTitle>
          <DialogContent>
            <Text block>{`Items stored there: ${excursion.itemsAtRisk ?? '—'}`}</Text>
            {excursion.outOfUseReason && (
              <MessageBar intent="info" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>Ended: the unit was taken out of use</MessageBarTitle>
                  {`${excursion.endedAt ? `${formatDateTime(excursion.endedAt)}, ` : ''}by ${excursion.outOfUseBy ?? 'someone'}: ${excursion.outOfUseReason}`}
                </MessageBarBody>
              </MessageBar>
            )}
            {excursion.stockMovedOut && (
              <MessageBar intent="warning" layout="multiline">
                <MessageBarBody>
                  <MessageBarTitle>Already left the store, not held</MessageBarTitle>
                  {`${excursion.stockMovedOut}. The excursion holds only what is still in the store: block this where it went.`}
                </MessageBarBody>
              </MessageBar>
            )}
            {excursion.batches.length > 0 && <HeldBatches excursion={excursion} canDecide={canManage} />}
            <Field label="What was done about the stock" required>
              <Textarea
                value={action}
                maxLength={1000}
                onChange={(_, d) => setAction(d.value)}
                placeholder="e.g. Moved to the IP pharmacy fridge at 14:20; insulin quarantined pending the manufacturer's advice"
              />
            </Field>
            {save.error && (
              <MessageBar intent="error">
                <MessageBarBody>{isApiError(save.error) ? save.error.userMessage : 'Not saved.'}</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            <Button
              appearance="primary"
              disabled={action.trim().length < 3 || save.isPending}
              onClick={() => save.mutate()}
            >
              Save
            </Button>
            <Button onClick={onClose}>Cancel</Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

/**
 * The batches the excursion blocked from issue. Each stays blocked until it is decided: usable (with the evidence, e.g. the
 * manufacturer's stability data, once the unit is back in range, and a second person approves in the approvals inbox) or
 * discarded (a write-off). A batch decided usable goes back into use only when nothing else holds it.
 */
function HeldBatches({ excursion, canDecide }: { excursion: ColdChainExcursionDto; canDecide: boolean }) {
  const ended = excursion.endedAt !== null;
  return (
    <Section title={`Batches blocked from issue (${excursion.batchesWaiting} waiting for a decision)`}>
      {!ended && canDecide && excursion.batchesWaiting > 0 && (
        <Caption1 block>
          The unit is still out of range: a release can be asked for once it is back in range, or, if it has failed,
          once its stock is moved and the unit is taken out of use (Edit the unit). A batch can be discarded now.
        </Caption1>
      )}
      {excursion.batches.map((b) => (
        <HeldBatch key={b.batchId} excursionId={excursion.id} ended={ended} batch={b} canDecide={canDecide} />
      ))}
    </Section>
  );
}

function HeldBatch({
  excursionId,
  ended,
  batch,
  canDecide,
}: {
  excursionId: string;
  ended: boolean;
  batch: ColdChainHeldBatchDto;
  canDecide: boolean;
}) {
  const queryClient = useQueryClient();
  const notify = useNotify();
  // Going back from the discard question returns focus to the button that asked it, inside the excursion's dialog.
  const restoreFocusTarget = useRestoreFocusTarget();
  const group = useRef<HTMLDivElement>(null);
  const [evidence, setEvidence] = useState('');
  const [discarding, setDiscarding] = useState(false);
  // What this screen just decided, until the refreshed list says so itself. A discard holds until the refreshed batch says it
  // is decided, and from then the batch speaks for itself: a decision the server reopens later (stock received into the batch
  // while the excursion is open) shows the buttons again. (The excursion may leave the list once its batches are decided; the
  // dialog then keeps the copy it last had, and the discard holds.) A release asked holds only while the batch shown is the
  // one it was asked from: a refreshed batch says itself whether a request waits, and one rejected or failed shows none, so
  // the buttons come back.
  const [discarded, setDiscarded] = useState(false);
  const [askedFrom, setAskedFrom] = useState<ColdChainHeldBatchDto | null>(null);
  if (discarded && batch.status !== 'Pending') {
    setDiscarded(false);
  }
  // Decided, the batch's buttons are gone: focus moves to the batch, in the dialog, rather than to the page behind it.
  useEffect(() => {
    if (discarded || askedFrom) {
      group.current?.focus();
    }
  }, [discarded, askedFrom]);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: coldChainKeys.all });
  const usable = useMutation({
    mutationFn: () => coldChainApi.batchUsable(excursionId, batch.batchId, evidence.trim()),
    onSuccess: () => {
      notify.success('Release asked', 'A second person must approve it before the batch can be used.');
      setAskedFrom(batch);
      refresh();
    },
  });
  const discard = useMutation({
    mutationFn: (note: string) => coldChainApi.batchDiscard(excursionId, batch.batchId, note || null),
    onSuccess: (r) => {
      notify.success(
        r.adjustmentNumber ? `Discarded. Write-off ${r.adjustmentNumber} waits for approval.` : 'Discarded.',
      );
      setDiscarding(false);
      setDiscarded(true);
      refresh();
    },
  });
  const status = batch.status === 'Pending' && discarded ? 'Discarded' : batch.status;
  const asked = batch.releaseAskedAt !== null || askedFrom === batch;
  const label = `${batch.itemName}, batch ${batch.batchNumber} (${batch.quantity})`;
  return (
    <div role="group" aria-label={label} ref={group} tabIndex={-1}>
      <Text block weight="semibold">
        {label}
      </Text>
      {status === 'Released' && (
        <Text block>
          {`Decided usable by ${batch.decidedBy ?? 'a second person'}: ${batch.evidence ?? ''}`}
          {batch.batchBlocked && ` (still held: ${batch.heldFor ?? 'for another reason'})`}
        </Text>
      )}
      {status === 'Discarded' && (
        <Text block>{`Discarded${batch.decidedBy ? ` by ${batch.decidedBy}` : ''}: not used again`}</Text>
      )}
      {status === 'Pending' && asked && (
        <Text block>
          {batch.releaseAskedAt
            ? `Release asked ${formatDateTime(batch.releaseAskedAt)}; waiting for a second person to approve.`
            : 'Release asked; waiting for a second person to approve.'}
        </Text>
      )}
      {status === 'Pending' && !asked && canDecide && (
        <>
          {ended && (
            <Field label={`Evidence the batch is usable (at least ${MIN_EVIDENCE_LENGTH} characters)`}>
              <Input
                value={evidence}
                maxLength={500}
                onChange={(_, d) => setEvidence(d.value)}
                placeholder="e.g. Manufacturer's stability data: 28 days below 30 °C"
              />
            </Field>
          )}
          <Button
            size="small"
            appearance="primary"
            disabled={!ended || evidence.trim().length < MIN_EVIDENCE_LENGTH || usable.isPending}
            onClick={() => usable.mutate()}
          >
            Usable: ask for approval
          </Button>
          <Button size="small" {...restoreFocusTarget} onClick={() => setDiscarding(true)}>
            Discard
          </Button>
        </>
      )}
      {usable.error && (
        <MessageBar intent="error">
          <MessageBarBody>{isApiError(usable.error) ? usable.error.userMessage : 'Not saved.'}</MessageBarBody>
        </MessageBar>
      )}
      {discarding && (
        <ReasonDialog
          title={`Discard batch ${batch.batchNumber}?`}
          confirmLabel="Discard"
          destructive
          optional
          label="Note"
          placeholder="e.g. Above 25 °C for six hours"
          busy={discard.isPending}
          error={discard.error}
          onSubmit={(note) => discard.mutate(note)}
          onClose={() => {
            discard.reset();
            setDiscarding(false);
          }}
        >
          {`${batch.itemName} batch ${batch.batchNumber} will not be used again: it stays blocked, and what is free on it goes to a write-off that someone who approves adjustments approves. This cannot be undone.`}
        </ReasonDialog>
      )}
    </div>
  );
}
