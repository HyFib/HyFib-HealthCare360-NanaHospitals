import {
  Badge,
  Button,
  Caption1,
  Combobox,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Option,
  Radio,
  RadioGroup,
  Spinner,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, ArrowClockwiseRegular, BoxRegular, DeleteRegular, EditRegular } from '@fluentui/react-icons';
import { zodResolver } from '@hookform/resolvers/zod';
import {
  formatDateOnly,
  formatDateTime,
  formatInr,
  formatNumber,
  isApiError,
  todayIso,
  useDebouncedValue,
} from '@hc360/core';
import {
  ChoiceField,
  ConfirmDialog,
  DataTable,
  DateField,
  FormGrid,
  FullRow,
  NumberField,
  Section,
  TextField,
  useNotify,
  useUnsavedChanges,
} from '@hc360/ui';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { Controller, useForm, useWatch, type UseFormReturn } from 'react-hook-form';
import { z } from 'zod';
import { usePermission } from '@/lib/permissions';
import { useShownItems } from '@/lib/useShownItems';
import {
  MATERIAL_KINDS,
  otApi,
  otKeys,
  otQueries,
  type OtStoreBatch,
  type OtStoreItem,
  type SurgeryDetail,
  type SurgeryMaterialDto,
} from './api';
import { materialKindLabel } from './labels';
import {
  batchForLot,
  batchLabel,
  issuableQuantity,
  materialsGate,
  materialsLocked,
  otStoreProblem,
  packPrice,
  priceForBatch,
} from './logic';
import { applyFormErrors, errorMessage } from './shared/errors';
import { ActionError, ChargeBadge } from './shared/feedback';

const useStyles = makeStyles({
  mono: { fontFamily: tokens.fontFamilyMonospace },
  muted: { color: tokens.colorNeutralForeground3 },
  warn: { color: tokens.colorPaletteDarkOrangeForeground1 },
  total: { display: 'flex', justifyContent: 'flex-end', gap: '12px', padding: '8px 16px' },
  body: { display: 'flex', flexDirection: 'column', gap: '12px' },
});

const materialSchema = z
  .object({
    kind: z.enum(MATERIAL_KINDS),
    source: z.enum(['store', 'outside']),
    supplyItemId: z.string().nullable(),
    itemName: z.string().trim().min(1, 'Enter the item name.').max(200),
    manufacturer: z.string().trim().max(200),
    brand: z.string().trim().max(120),
    specification: z.string().trim().max(200),
    mrp: z.number().nullable(),
    ceilingPrice: z.number().nullable(),
    lotNumber: z.string().trim().max(64),
    serialNumber: z.string().trim().max(64),
    expiryDate: z.string().nullable(),
    quantity: z.number().nullable(),
    unitPrice: z.number().nullable(),
  })
  .superRefine((v, ctx) => {
    if (v.source === 'store' && !v.supplyItemId) {
      ctx.addIssue({
        code: 'custom',
        path: ['supplyItemId'],
        message: 'Choose the item from the OT store, or record it as consignment / patient-supplied.',
      });
    }
    if (v.kind === 'Implant' && !v.lotNumber && !v.serialNumber) {
      ctx.addIssue({
        code: 'custom',
        path: ['lotNumber'],
        message: 'Enter the lot or serial number of the implant (needed for device recalls).',
      });
    }
    if (v.expiryDate && v.expiryDate < todayIso()) {
      ctx.addIssue({
        code: 'custom',
        path: ['expiryDate'],
        message: 'This item is past its expiry date and must not be used.',
      });
    }
    if (v.quantity === null || v.quantity <= 0 || v.quantity > 1000) {
      ctx.addIssue({ code: 'custom', path: ['quantity'], message: 'Enter a quantity from 1 to 1000.' });
    }
    if (v.unitPrice === null || v.unitPrice < 0 || v.unitPrice > 10_000_000) {
      ctx.addIssue({
        code: 'custom',
        path: ['unitPrice'],
        message: 'Enter the price per unit in rupees (0 if not charged).',
      });
    }
    // A consignment implant is not in the item master: its pack says what its bill must (NPPA), and its MRP caps its price.
    if (v.source === 'outside' && v.kind === 'Implant') {
      if (!v.brand) {
        ctx.addIssue({
          code: 'custom',
          path: ['brand'],
          message: "Enter the implant's brand, as on its pack: the bill names it.",
        });
      }
      if (!v.manufacturer) {
        ctx.addIssue({
          code: 'custom',
          path: ['manufacturer'],
          message: "Enter the implant's manufacturer or importer, as on its pack: the bill names it.",
        });
      }
      if (v.mrp === null || v.mrp <= 0) {
        ctx.addIssue({ code: 'custom', path: ['mrp'], message: "Enter the MRP printed on the implant's pack." });
      }
    }
    if (v.source === 'outside' && v.mrp !== null && v.mrp > 0 && v.unitPrice !== null && v.unitPrice > v.mrp) {
      ctx.addIssue({
        code: 'custom',
        path: ['unitPrice'],
        message: 'No more than the MRP printed on the pack may be charged.',
      });
    }
    // A price-controlled consignment implant (a coronary stent, a knee implant) is held to its NPPA ceiling as well.
    if (v.source === 'outside' && v.kind === 'Implant' && v.ceilingPrice !== null) {
      if (v.ceilingPrice <= 0) {
        ctx.addIssue({
          code: 'custom',
          path: ['ceilingPrice'],
          message: 'Enter a ceiling price above zero, or leave it empty.',
        });
      } else if (v.unitPrice !== null && v.unitPrice > v.ceilingPrice) {
        ctx.addIssue({
          code: 'custom',
          path: ['unitPrice'],
          message: 'No more than its NPPA ceiling price may be charged.',
        });
      }
    }
  });

type MaterialValues = z.infer<typeof materialSchema>;

/** Problems raised by the OT store while issuing or returning stock ("stock.insufficient", "stock.no_store"…). */
function isStockError(error: unknown): boolean {
  return (
    isApiError(error) && Boolean(error.code && (error.code.startsWith('stock.') || error.code.startsWith('store.')))
  );
}

/** Stock refusals in plain words, with what to do next. */
function StockError({ error }: { error: unknown }) {
  if (!isApiError(error)) {
    return null;
  }
  const next =
    error.code === 'stock.no_store'
      ? 'Ask the stores team to set up an OT store, or record the item as consignment / patient-supplied.'
      : error.code === 'stock.store_ambiguous'
        ? 'Ask the stores team to keep a single active OT store.'
        : error.code === 'stock.insufficient'
          ? 'Check the quantity, or ask the store to receive or transfer stock to the OT store first.'
          : error.code === 'stock.batch_expired'
            ? 'Use a batch that is in date.'
            : error.code === 'stock.batch_not_found'
              ? 'Choose one of the listed batches, or check the lot number on the pack.'
              : 'Retry, or check the item with the stores team.';
  return (
    <MessageBar intent="error" layout="multiline" politeness="assertive">
      <MessageBarBody>
        <MessageBarTitle>The OT store could not issue this item</MessageBarTitle>
        {error.userMessage} {next}
      </MessageBarBody>
    </MessageBar>
  );
}

/**
 * Implants and consumables used (OT-06). Items taken from the OT store are issued from its stock; consignment and
 * patient-supplied items are only recorded. Every line is billed at the actual price when it is recorded, and
 * implants keep manufacturer, lot and serial so every patient who received a recalled device can be traced.
 */
export function MaterialsPanel({ booking }: { booking: SurgeryDetail }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const materials = useQuery(otQueries.materials(booking.id));
  const canRecord = usePermission('ot.materials.record');
  const canRetry = usePermission('ot.bookings.manage');
  const gate = materialsGate(booking);
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<SurgeryMaterialDto | null>(null);
  const [correcting, setCorrecting] = useState<SurgeryMaterialDto | null>(null);
  // Once the operation has started a line is corrected, not removed: a second person approves (maker-checker slice 10).
  const locked = materialsLocked(booking);

  const remove = useMutation({
    mutationFn: (material: SurgeryMaterialDto) => otApi.removeMaterial(booking.id, material.id),
    onSuccess: (_, material) => {
      setRemoving(null);
      notify.success(
        'Item removed',
        material.supplyItemId
          ? 'Its charge was withdrawn and the item returned to OT store stock.'
          : 'Its charge was withdrawn.',
      );
      void queryClient.invalidateQueries({ queryKey: otKeys.materials(booking.id) });
    },
  });

  const retry = useMutation({
    mutationFn: () => otApi.retryCharges(booking.id),
    onSuccess: (outcome) => {
      if (outcome.status === 'Failed') {
        notify.warning('Billing is still not available', outcome.error ?? undefined);
      } else {
        notify.success('Charges posted to the bill');
      }
      void queryClient.invalidateQueries({ queryKey: otKeys.booking(booking.id) });
      void queryClient.invalidateQueries({ queryKey: otKeys.materials(booking.id) });
    },
    onError: (error) => notify.error(error, 'Could not retry billing'),
  });

  const rows = materials.data ?? [];
  const total = rows.filter((row) => !row.supersededAt).reduce((sum, row) => sum + row.amount, 0);
  const failed = rows.filter((row) => row.chargeStatus === 'Failed');

  return (
    <Section
      title="Implants and consumables"
      description="Items from the OT store are issued from its stock. Everything is billed at the actual price as soon as it is recorded."
      actions={
        canRecord && (
          <Button appearance="primary" icon={<AddRegular />} disabled={!gate.allowed} onClick={() => setAdding(true)}>
            Record item
          </Button>
        )
      }
      flush
    >
      {canRecord && !gate.allowed && (
        <div style={{ padding: '0 16px 8px' }}>
          <MessageBar intent="info">
            <MessageBarBody>{gate.reason}</MessageBarBody>
          </MessageBar>
        </div>
      )}
      {failed.length > 0 && (
        <div style={{ padding: '0 16px 8px' }}>
          <MessageBar intent="warning" layout="multiline">
            <MessageBarBody>
              <MessageBarTitle>
                {failed.length} item{failed.length === 1 ? '' : 's'} could not be billed
              </MessageBarTitle>
              {failed[0]?.chargeError ?? 'Billing was not available.'} The items are recorded; retry when billing is
              available.
            </MessageBarBody>
            {canRetry && (
              <MessageBarActions>
                <Button
                  icon={retry.isPending ? <Spinner size="tiny" aria-hidden /> : <ArrowClockwiseRegular />}
                  disabled={retry.isPending}
                  onClick={() => retry.mutate()}
                >
                  Retry billing
                </Button>
              </MessageBarActions>
            )}
          </MessageBar>
        </div>
      )}
      <DataTable
        ariaLabel="Implants and consumables"
        rows={materials.data}
        loading={materials.isLoading}
        error={materials.error}
        onRetry={() => void materials.refetch()}
        getRowId={(m) => m.id}
        size="small"
        columns={[
          {
            key: 'kind',
            header: 'Type',
            width: 110,
            render: (m) => (
              <Badge appearance="tint" color={m.kind === 'Implant' ? 'brand' : 'informative'}>
                {materialKindLabel[m.kind]}
              </Badge>
            ),
          },
          {
            key: 'item',
            header: 'Item',
            render: (m) => (
              <span>
                <Text weight="semibold">{m.itemName}</Text>
                <Caption1 block className={styles.muted}>
                  {[
                    m.brand,
                    m.manufacturer,
                    m.specification,
                    m.supplyItemId ? 'From OT store' : 'Consignment / patient-supplied',
                  ]
                    .filter(Boolean)
                    .join(' · ')}
                </Caption1>
                <MaterialCorrectionState material={m} />
              </span>
            ),
          },
          {
            key: 'trace',
            header: 'Lot / serial',
            render: (m) =>
              m.lotNumber || m.serialNumber ? (
                <span className={styles.mono}>
                  {m.lotNumber ? `Lot ${m.lotNumber}` : ''}
                  {m.lotNumber && m.serialNumber ? ' · ' : ''}
                  {m.serialNumber ? `S/N ${m.serialNumber}` : ''}
                </span>
              ) : (
                '—'
              ),
          },
          { key: 'expiry', header: 'Expiry', priority: 'low', render: (m) => formatDateOnly(m.expiryDate) },
          { key: 'qty', header: 'Qty', align: 'end', width: 60, render: (m) => m.quantity },
          { key: 'amount', header: 'Amount', align: 'end', render: (m) => formatInr(m.amount) },
          {
            key: 'by',
            header: 'Recorded',
            priority: 'low',
            render: (m) => `${m.recordedByName ?? '—'} · ${formatDateTime(m.recordedAt)}`,
          },
          { key: 'bill', header: 'Billing', render: (m) => <ChargeBadge status={m.chargeStatus} /> },
        ]}
        rowActions={
          canRecord
            ? (m) =>
                locked ? (
                  !m.supersededAt && !m.pendingCorrection ? (
                    <Button size="small" appearance="subtle" icon={<EditRegular />} onClick={() => setCorrecting(m)}>
                      Correct
                    </Button>
                  ) : null
                ) : gate.allowed ? (
                  <Button
                    size="small"
                    appearance="subtle"
                    icon={<DeleteRegular />}
                    aria-label={`Remove ${m.itemName}`}
                    onClick={() => setRemoving(m)}
                  />
                ) : null
            : undefined
        }
        emptyTitle="Nothing recorded yet"
        emptyDescription={
          canRecord
            ? 'Record implants with their lot or serial number from the pack label, and consumables as they are opened.'
            : undefined
        }
      />
      {rows.length > 0 && (
        <div className={styles.total}>
          <Text>Total</Text>
          <Text weight="semibold">{formatInr(total)}</Text>
        </div>
      )}

      {adding && <AddMaterialDialog booking={booking} onClose={() => setAdding(false)} />}
      {correcting && (
        <CorrectMaterialDialog booking={booking} material={correcting} onClose={() => setCorrecting(null)} />
      )}

      <ConfirmDialog
        open={removing !== null}
        title={`Remove ${removing?.itemName ?? 'this item'}?`}
        confirmLabel="Remove and withdraw charge"
        destructive
        busy={remove.isPending}
        onConfirm={() => removing && remove.mutate(removing)}
        onCancel={() => {
          setRemoving(null);
          remove.reset();
        }}
      >
        <Text block>
          Use this only for an item recorded by mistake. The charge of {formatInr(removing?.amount)} is withdrawn from
          the patient&apos;s bill
          {removing?.supplyItemId ? ' and the item goes back into OT store stock' : ''}.
        </Text>
        {isStockError(remove.error) ? <StockError error={remove.error} /> : <ActionError error={remove.error} />}
      </ConfirmDialog>
    </Section>
  );
}

/** A line corrected, a correction waiting for the OT in-charge, or a line that replaced another. */
function MaterialCorrectionState({ material: m }: { material: SurgeryMaterialDto }) {
  if (m.supersededAt) {
    return (
      <Badge appearance="tint" color="warning">
        {m.supersededByMaterialId ? 'Corrected: replaced by the line below' : 'Corrected: not used'} ·{' '}
        {m.correctionReason}
        {m.correctionApprovedByName ? ` (approved by ${m.correctionApprovedByName})` : ''}
      </Badge>
    );
  }
  if (m.pendingCorrection) {
    return (
      <Badge appearance="tint" color="informative">
        Correction waiting for the OT in-charge: {m.pendingCorrection.summary}
      </Badge>
    );
  }
  return m.correctsMaterialId ? (
    <Badge appearance="tint" color="success">
      Corrected line
    </Badge>
  ) : null;
}

/**
 * Corrects a line once the operation has started: the batch, serial, expiry or quantity as it should have been, with the
 * reason. Nothing changes until the OT in-charge approves; the original line is then kept, its charge withdrawn and its
 * stock returned, and a corrected line takes its place (none when the quantity is 0: not used).
 */
function CorrectMaterialDialog({
  booking,
  material,
  onClose,
}: {
  booking: SurgeryDetail;
  material: SurgeryMaterialDto;
  onClose: () => void;
}) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [lot, setLot] = useState(material.lotNumber ?? '');
  const [serial, setSerial] = useState(material.serialNumber ?? '');
  const [expiry, setExpiry] = useState(material.expiryDate ?? '');
  const [quantity, setQuantity] = useState(String(material.quantity));
  const [reason, setReason] = useState('');
  const qty = Number(quantity);
  const changed =
    lot.trim().toUpperCase() !== (material.lotNumber ?? '') ||
    serial.trim().toUpperCase() !== (material.serialNumber ?? '') ||
    (expiry || null) !== material.expiryDate ||
    qty !== material.quantity;
  const ready = changed && reason.trim().length > 0 && quantity.trim() !== '' && qty >= 0 && qty <= 1000;

  const ask = useMutation({
    mutationFn: () =>
      otApi.correctMaterial(booking.id, material.id, {
        lotNumber: lot.trim() || null,
        serialNumber: serial.trim() || null,
        expiryDate: expiry || null,
        quantity: qty,
        reason: reason.trim(),
      }),
    onSuccess: () => {
      notify.success('Correction asked for', 'The OT in-charge approves it; the line stays as it is until then.');
      void queryClient.invalidateQueries({ queryKey: otKeys.materials(booking.id) });
      onClose();
    },
  });

  return (
    <Dialog open onOpenChange={(_, data) => !data.open && !ask.isPending && onClose()}>
      <DialogSurface style={{ maxWidth: 560 }}>
        <DialogBody>
          <DialogTitle>Correct {material.itemName}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Text>
              The operation has started, so this line is not removed. Say what it should have been and why: the OT
              in-charge approves it, never you. The original line is kept; its charge and stock follow the correction. A
              quantity of 0 says the item was not used.
            </Text>
            <Field label="Lot or batch">
              <Input value={lot} maxLength={64} onChange={(_, d) => setLot(d.value)} />
            </Field>
            <Field label="Serial number">
              <Input value={serial} maxLength={64} onChange={(_, d) => setSerial(d.value)} />
            </Field>
            <Field label="Expiry date">
              <Input type="date" value={expiry} onChange={(_, d) => setExpiry(d.value)} />
            </Field>
            <Field label="Quantity" required>
              <Input type="number" min={0} max={1000} value={quantity} onChange={(_, d) => setQuantity(d.value)} />
            </Field>
            <Field label="Reason for the correction" required>
              <Textarea value={reason} maxLength={500} onChange={(_, d) => setReason(d.value)} />
            </Field>
            {!changed && <Caption1>Change the batch, serial number, expiry or quantity.</Caption1>}
            <ActionError error={ask.error} />
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={ask.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={!ready || ask.isPending}
              icon={ask.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={() => ask.mutate()}
            >
              Ask for approval
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

function AddMaterialDialog({ booking, onClose }: { booking: SurgeryDetail; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();

  const form = useForm<MaterialValues>({
    resolver: zodResolver(materialSchema),
    defaultValues: {
      kind: 'Implant',
      source: 'store',
      supplyItemId: null,
      itemName: '',
      manufacturer: '',
      brand: '',
      specification: '',
      mrp: null,
      ceilingPrice: null,
      lotNumber: '',
      serialNumber: '',
      expiryDate: null,
      quantity: 1,
      unitPrice: null,
    },
  });
  const [kind, source, quantity, unitPrice, lotNumber, expiryDate] = useWatch({
    control: form.control,
    name: ['kind', 'source', 'quantity', 'unitPrice', 'lotNumber', 'expiryDate'],
  });
  const [picked, setPicked] = useState<OtStoreItem | null>(null);
  // The MRP last filled in as the price: choosing another batch updates it, unless the user typed a price of their own.
  const [filledPrice, setFilledPrice] = useState<number | null>(null);
  // The first page of the OT store tells whether the facility has one usable OT store (422 otherwise); the picker reuses it.
  const store = useQuery({ ...otQueries.storeItems(''), enabled: source === 'store' });
  const storeProblem = otStoreProblem(store.error);

  // A unit is charged at most the batch's MRP, or a price-controlled implant's NPPA ceiling when that is lower.
  const chooseBatch = (batch: OtStoreBatch, item: OtStoreItem | null = picked) => {
    form.setValue('lotNumber', batch.batchNumber, { shouldValidate: true });
    form.setValue('expiryDate', batch.expiryDate, { shouldValidate: true });
    const limit = packPrice(batch.mrp, item?.ceilingPrice);
    const price = priceForBatch(form.getValues('unitPrice'), filledPrice, limit);
    form.setValue('unitPrice', price);
    if (price === limit) {
      setFilledPrice(price);
    }
  };

  /** Lot and expiry filled from an OT store batch do not describe another item, nor a consignment or patient-supplied one. */
  const clearStoreBatch = () => {
    if (batchForLot(picked, form.getValues('lotNumber'))) {
      form.setValue('lotNumber', '');
      form.setValue('expiryDate', null);
    }
  };

  const pickItem = (item: OtStoreItem | null) => {
    clearStoreBatch();
    setPicked(item);
    if (!item) {
      return;
    }
    form.setValue('itemName', item.name, { shouldValidate: true });
    if (item.manufacturer) {
      form.setValue('manufacturer', item.manufacturer);
    }
    const first = item.batches[0];
    if (first) {
      chooseBatch(first, item);
    } else if (item.mrp !== null && form.getValues('unitPrice') === null) {
      const limit = packPrice(item.mrp, item.ceilingPrice);
      form.setValue('unitPrice', limit);
      setFilledPrice(limit);
    }
  };

  const add = useMutation({
    mutationFn: (values: MaterialValues) =>
      otApi.addMaterial(booking.id, {
        kind: values.kind,
        supplyItemId: values.source === 'store' ? values.supplyItemId : null,
        itemName: values.itemName,
        manufacturer: values.manufacturer || null,
        lotNumber: values.lotNumber ? values.lotNumber.toUpperCase() : null,
        serialNumber: values.serialNumber ? values.serialNumber.toUpperCase() : null,
        expiryDate: values.expiryDate,
        quantity: values.quantity ?? 1,
        unitPrice: values.unitPrice ?? 0,
        // An OT store item's brand, specification and MRP come from the item master and the stock issued.
        ...(values.source === 'outside'
          ? {
              brand: values.brand || null,
              specification: values.specification || null,
              mrp: values.mrp,
              ceilingPrice: values.kind === 'Implant' ? values.ceilingPrice : null,
            }
          : {}),
      }),
    onSuccess: (saved) => {
      notify.success(
        `${saved.itemName} recorded`,
        saved.chargeStatus === 'Failed'
          ? 'Billing failed; it can be retried.'
          : `${formatInr(saved.amount)} added to the bill${saved.supplyItemId ? ' and issued from the OT store' : ''}.`,
      );
      void queryClient.invalidateQueries({ queryKey: otKeys.materials(booking.id) });
      onClose();
    },
    onError: (error) => {
      applyFormErrors(error, form.setError);
    },
  });

  const amount = (quantity ?? 0) * (unitPrice ?? 0);
  const storePick = source === 'store' ? picked : null;
  const chosenBatch = batchForLot(storePick, lotNumber, expiryDate);
  const issuable = storePick ? issuableQuantity(storePick, lotNumber, expiryDate) : null;
  const short = issuable !== null && (quantity ?? 0) > issuable;

  const guard = useUnsavedChanges({ dirty: form.formState.isDirty || picked !== null, busy: add.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 720 }}>
        <form onSubmit={form.handleSubmit((values) => add.mutate(values))} noValidate>
          <DialogBody>
            <DialogTitle>Record implant or consumable</DialogTitle>
            <DialogContent className={styles.body}>
              <FormGrid columns={2}>
                <FullRow>
                  <ChoiceField
                    control={form.control}
                    name="kind"
                    label="Type"
                    options={MATERIAL_KINDS.map((value) => ({ value, label: materialKindLabel[value] }))}
                  />
                </FullRow>
                <FullRow>
                  <Controller
                    control={form.control}
                    name="source"
                    render={({ field }) => (
                      <Field label="Where it came from">
                        <RadioGroup
                          layout="horizontal"
                          value={field.value}
                          onChange={(_, d) => {
                            field.onChange(d.value);
                            if (d.value === 'outside') {
                              clearStoreBatch();
                              form.setValue('supplyItemId', null);
                              setPicked(null);
                            }
                          }}
                        >
                          <Radio value="store" label="OT store (issued from stock)" />
                          <Radio value="outside" label="Consignment or patient-supplied" />
                        </RadioGroup>
                      </Field>
                    )}
                  />
                </FullRow>
                {source === 'store' && (
                  <FullRow>
                    {store.isPending ? (
                      <Spinner size="tiny" label="Opening the OT store…" labelPosition="after" />
                    ) : storeProblem ? (
                      <MessageBar intent="warning" layout="multiline">
                        <MessageBarBody>
                          <MessageBarTitle>
                            {storeProblem === 'ambiguous'
                              ? 'More than one OT store is active'
                              : 'No OT store is set up'}
                          </MessageBarTitle>
                          {storeProblem === 'ambiguous'
                            ? 'The server cannot tell which store to issue from. Ask the stores team to keep one active OT store. Until then, record the item as consignment / patient-supplied.'
                            : 'Ask the stores team to set one up under Inventory → Stores. Until then, record the item as consignment / patient-supplied.'}
                        </MessageBarBody>
                      </MessageBar>
                    ) : (
                      <StoreItemPicker form={form} picked={picked} onPicked={pickItem} />
                    )}
                  </FullRow>
                )}
                {storePick && storePick.batches.length > 0 && (
                  <FullRow>
                    <Field
                      label="Batch"
                      hint="The batch that expires first is chosen. Pick the lot printed on the pack you are using."
                    >
                      <RadioGroup
                        value={chosenBatch?.batchId ?? ''}
                        onChange={(_, d) => {
                          const batch = storePick.batches.find((b) => b.batchId === d.value);
                          if (batch) {
                            chooseBatch(batch);
                          }
                        }}
                      >
                        {storePick.batches.map((batch) => (
                          <Radio
                            key={batch.batchId}
                            value={batch.batchId}
                            label={batchLabel(batch, storePick.baseUnit)}
                          />
                        ))}
                      </RadioGroup>
                    </Field>
                  </FullRow>
                )}
                <FullRow>
                  <TextField
                    control={form.control}
                    name="itemName"
                    label="Item"
                    required
                    autoFocus={source === 'outside'}
                    maxLength={200}
                    placeholder="e.g. Cemented knee prosthesis, size 4"
                    hint={source === 'store' ? 'Filled from the store item; add the size if needed.' : undefined}
                  />
                </FullRow>
                {source === 'outside' && (
                  <>
                    <TextField
                      control={form.control}
                      name="brand"
                      label="Brand"
                      required={kind === 'Implant'}
                      maxLength={120}
                      hint="As on the pack: the bill names it."
                    />
                    <NumberField
                      control={form.control}
                      name="mrp"
                      label="MRP on the pack (₹ a unit)"
                      required={kind === 'Implant'}
                      min={0}
                      step={0.01}
                      hint="No more may be charged."
                    />
                    <FullRow>
                      <TextField
                        control={form.control}
                        name="specification"
                        label="Specification"
                        maxLength={200}
                        hint="For a stent: bare-metal or drug-eluting first, then material and size."
                      />
                    </FullRow>
                    {kind === 'Implant' && (
                      <NumberField
                        control={form.control}
                        name="ceilingPrice"
                        label="NPPA ceiling price (₹ a unit, with GST)"
                        min={0}
                        step={0.01}
                        hint="For a coronary stent or a knee implant, from the hospital's NPPA price list: no more may be charged."
                      />
                    )}
                  </>
                )}
                {storePick && (storePick.brand || storePick.specification) && (
                  <FullRow>
                    <Caption1 className={styles.muted}>
                      {[storePick.brand ? `Brand ${storePick.brand}` : null, storePick.specification]
                        .filter(Boolean)
                        .join(' · ')}
                      , from the item master: the bill prints it.
                    </Caption1>
                  </FullRow>
                )}
                <TextField
                  control={form.control}
                  name="manufacturer"
                  label="Manufacturer or importer"
                  required={source === 'outside' && kind === 'Implant'}
                  disabled={source === 'store'}
                  maxLength={200}
                  hint={source === 'store' ? 'From the item master.' : undefined}
                />
                <DateField control={form.control} name="expiryDate" label="Expiry date" min={todayIso()} />
                <TextField
                  control={form.control}
                  name="lotNumber"
                  label="Lot / batch number"
                  maxLength={64}
                  hint={
                    storePick
                      ? 'Filled from the chosen batch: the OT store issues this lot.'
                      : kind === 'Implant'
                        ? 'Scan or type from the pack label. Lot or serial is required for implants.'
                        : 'From the pack label, if known.'
                  }
                />
                <TextField control={form.control} name="serialNumber" label="Serial number" maxLength={64} />
                <div>
                  <NumberField control={form.control} name="quantity" label="Quantity" required min={1} max={1000} />
                  {short && (
                    <Caption1 className={styles.warn}>
                      Only {formatNumber(issuable)} {storePick?.baseUnit}{' '}
                      {chosenBatch ? `of lot ${chosenBatch.batchNumber} ` : ''}in the OT store. The store will refuse a
                      larger issue.
                    </Caption1>
                  )}
                </div>
                <NumberField
                  control={form.control}
                  name="unitPrice"
                  label="Price per unit (₹)"
                  required
                  min={0}
                  step={0.01}
                  hint={
                    chosenBatch && storePick?.ceilingPrice && storePick.ceilingPrice < chosenBatch.mrp
                      ? `At most ${formatInr(storePick.ceilingPrice)}: its NPPA ceiling price, below the pack's MRP.`
                      : undefined
                  }
                />
              </FormGrid>
              <Text>
                Amount billed: <Text weight="semibold">{formatInr(amount)}</Text>
              </Text>
              {isStockError(add.error) ? <StockError error={add.error} /> : <ActionError error={add.error} />}
            </DialogContent>
            <DialogActions>
              <Button onClick={guard.requestClose} disabled={add.isPending}>
                Cancel
              </Button>
              <Button
                type="submit"
                appearance="primary"
                disabled={add.isPending || (source === 'store' && (store.isPending || storeProblem !== null))}
                icon={add.isPending ? <Spinner size="tiny" aria-hidden /> : undefined}
              >
                {source === 'store' ? 'Issue, record and bill' : 'Record and bill'}
              </Button>
            </DialogActions>
          </DialogBody>
        </form>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

/** Searches the OT store: only items it can issue now, with the quantity available and the nearest expiry. */
function StoreItemPicker({
  form,
  picked,
  onPicked,
}: {
  form: UseFormReturn<MaterialValues>;
  picked: OtStoreItem | null;
  onPicked: (item: OtStoreItem | null) => void;
}) {
  const styles = useStyles();
  const [term, setTerm] = useState('');
  const search = useDebouncedValue(term.trim(), 300);
  // The list keeps its options while the next search runs, so an option is never taken away under the pointer.
  const items = useQuery({ ...otQueries.storeItems(search), placeholderData: keepPreviousData });
  // The item comes from the options shown, not from the results as they are by the time one is chosen.
  const shown = useShownItems(items.data ?? [], (i) => i.itemId);

  return (
    <Controller
      control={form.control}
      name="supplyItemId"
      render={({ field, fieldState }) => {
        const problem =
          fieldState.error?.message ??
          (items.error ? errorMessage(items.error, 'The OT store could not be searched. Try again.') : undefined);
        return (
          <Field
            label="Item from the OT store"
            required
            validationMessage={problem}
            validationState={problem ? 'error' : 'none'}
            hint="Scan the item code or type its name. Only items the OT store can issue now are listed."
          >
            <Combobox
              placeholder="Scan or type to search the OT store"
              value={term || picked?.name || ''}
              selectedOptions={field.value ? [field.value] : []}
              onChange={(event) => {
                setTerm(event.target.value);
                if (!event.target.value) {
                  field.onChange(null);
                  onPicked(null);
                }
              }}
              onOptionSelect={(_, data) => {
                const item = shown(data.optionValue) ?? null;
                field.onChange(item?.itemId ?? null);
                onPicked(item);
                setTerm('');
              }}
              expandIcon={items.isFetching ? <Spinner size="extra-tiny" aria-hidden /> : <BoxRegular />}
              clearable
              autoFocus
            >
              {(items.data ?? []).map((item) => (
                <Option key={item.itemId} value={item.itemId} text={item.name} disabled={item.available <= 0}>
                  <span>
                    {item.name} <span className={styles.muted}>· {item.code}</span>
                    <Caption1 block className={item.available <= 0 ? styles.warn : styles.muted}>
                      {item.available <= 0
                        ? 'Out of stock in the OT store'
                        : `${formatNumber(item.available)} ${item.baseUnit} in stock`}
                      {item.nearestExpiry ? ` · earliest expiry ${formatDateOnly(item.nearestExpiry)}` : ''}
                      {item.manufacturer ? ` · ${item.manufacturer}` : ''}
                    </Caption1>
                  </span>
                </Option>
              ))}
            </Combobox>
          </Field>
        );
      }}
    />
  );
}
