import {
  Button,
  Caption1,
  Checkbox,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  Select,
  Spinner,
  Text,
  Textarea,
  tokens,
  Tooltip,
} from '@fluentui/react-components';
import {
  AddRegular,
  BoxArrowLeftRegular,
  DeleteRegular,
  DocumentArrowLeftRegular,
  SaveRegular,
} from '@fluentui/react-icons';
import { formatDateOnly, formatInr, formatRelative, isApiError, todayIso, useDraft } from '@hc360/core';
import {
  ConfirmDialog,
  EmptyState,
  ErrorState,
  LEAVE_KEEPING_DRAFT,
  LoadingState,
  Page,
  PageHeader,
  Section,
  useLeaveGuard,
  useNotify,
  useValuesChanged,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { usePermission } from '@/lib/permissions';
import type { ItemLookup } from '@/modules/inventory/api';
import { dec, toNumber } from '@/modules/inventory/decimal';
import { formatPercent, formatQty, parseNumber } from '@/modules/inventory/format';
import { GST_RATES } from '@/modules/inventory/gst';
import { ItemPicker } from '@/modules/inventory/ItemPicker';
import type { ItemType } from '@/modules/inventory/labels';
import { LineTable } from '@/modules/inventory/LineTable';
import { RECEIPT_MAKERS } from '@/modules/inventory/permissions';
import { StorePicker } from '@/modules/inventory/StorePicker';
import { useWorkingStore } from '@/modules/inventory/stores';
import { useItemMaster } from '@/modules/pharmacy/counter';
import {
  orderStatusLabel,
  purchaseApi,
  purchaseKeys,
  purchaseQueries,
  type CreateGoodsReceiptRequest,
  type PurchaseOrderDetail,
  type PurchaseOrderLineDto,
  type RateAboveOrder,
  type VendorListItem,
} from '@/modules/purchase/api';
import {
  explainGstSplit,
  grnLineProblem,
  grnUnitEconomics,
  isShortExpiry,
  previewLine,
  previewTotals,
  tracksExpiry,
} from '@/modules/purchase/gstPreview';
import { GstSplitNote, PurchaseTotals } from '@/modules/purchase/GstSplitNote';
import { useFacilityGstin } from '@/modules/purchase/hooks';
import { OpenOrdersNotice } from '@/modules/purchase/OpenOrdersNotice';
import {
  addedToOrder,
  anotherBatch,
  batchesPerOrderLine,
  enteredPerOrderLine,
  orderLinesNotOnEntry,
  overOrderLine,
} from '@/modules/purchase/orderConversion';
import { RateVariancePanel } from '@/modules/purchase/RateVariancePanel';
import { rateAboveOrderOf } from '@/modules/purchase/rateVariance';
import { VendorPicker } from '@/modules/purchase/VendorPicker';

export const Route = createFileRoute('/_app/purchase/grns/new')({
  validateSearch: (s: Record<string, unknown>): { orderId?: string } => ({
    orderId: typeof s.orderId === 'string' && s.orderId ? s.orderId : undefined,
  }),
  component: ReceiveGoodsPage,
});

const useStyles = makeStyles({
  layout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) 360px',
    gap: '16px',
    alignItems: 'start',
    '@media (max-width: 1280px)': { gridTemplateColumns: 'minmax(0, 1fr)' },
  },
  main: { display: 'flex', flexDirection: 'column', gap: '16px', minWidth: 0 },
  aside: { display: 'flex', flexDirection: 'column', gap: '16px', position: 'sticky', top: '16px' },
  grid: { display: 'grid', gridTemplateColumns: 'repeat(auto-fill, minmax(210px, 1fr))', gap: '12px' },
  muted: { color: tokens.colorNeutralForeground3 },
  problem: { color: tokens.colorPaletteRedForeground1 },
  warn: { color: tokens.colorPaletteMarigoldForeground1 },
  small: { width: '84px' },
  medium: { width: '130px' },
  transport: { display: 'flex', flexDirection: 'column', gap: '4px', alignItems: 'flex-end' },
  money: { fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap' },
});

/** Receive goods: against a purchase order (lines prefilled) or straight from a vendor invoice. */
function ReceiveGoodsPage() {
  const { orderId } = Route.useSearch();
  const canReceive = usePermission(RECEIPT_MAKERS);
  const order = useQuery({ ...purchaseQueries.order(orderId ?? ''), enabled: Boolean(orderId) });
  if (!canReceive) {
    return (
      <Page maxWidth={800}>
        <EmptyState
          title="You cannot receive goods"
          description="Ask the store in charge or an administrator for access."
        />
      </Page>
    );
  }
  if (orderId && order.isLoading) {
    return <LoadingState label="Loading the purchase order…" />;
  }
  if (orderId && order.error) {
    return (
      <Page maxWidth={900}>
        <ErrorState error={order.error} onRetry={() => void order.refetch()} />
      </Page>
    );
  }
  return <ReceiveForm key={orderId ?? 'direct'} order={orderId ? (order.data ?? null) : null} />;
}

interface GrnLine {
  key: string;
  itemId: string;
  itemName: string;
  itemType: ItemType | null;
  purchaseUnit: string | null;
  factor: number | null;
  /** Units in one strip or pack as typed; empty for the item master's. Absent from a receipt kept before the field existed. */
  pack?: string;
  poLineId: string | null;
  pending: number | null;
  batchNumber: string;
  manufactureDate: string;
  expiryDate: string;
  quantity: string;
  freeQuantity: string;
  rate: string;
  mrp: string;
  discountPercent: string;
  /** '' = the item master's rate. */
  gstRate: string;
  acceptShortExpiry: boolean;
}

interface GrnDraft {
  /** Absent from an unfinished receipt kept before the field existed. */
  transport?: string;
  /** The rate of GST on it; '' = without GST. */
  transportGst?: string;
  invoiceNumber: string;
  invoiceDate: string;
  receivedOn: string;
  remarks: string;
  lines: GrnLine[];
}

interface PickedVendor {
  id: string;
  name: string;
  code?: string;
  gstin: string | null;
  licenceExpired: boolean;
  hasLicence: boolean;
}

function linesFromOrder(order: PurchaseOrderDetail): GrnLine[] {
  return order.lines.filter((l) => l.pendingQuantity > 0).map(lineFromOrder);
}

/** A row of the entry for an order line: its pending quantity, the free goods still to come and the order's prices. */
function lineFromOrder(l: PurchaseOrderLineDto): GrnLine {
  return {
    key: l.id,
    itemId: l.itemId,
    itemName: l.itemName,
    itemType: null,
    purchaseUnit: l.purchaseUnit,
    factor: null,
    poLineId: l.id,
    pending: l.pendingQuantity,
    batchNumber: '',
    manufactureDate: '',
    expiryDate: '',
    quantity: String(l.pendingQuantity),
    freeQuantity: freeStillToCome(l) ? String(freeStillToCome(l)) : '',
    rate: String(l.rate),
    mrp: '',
    discountPercent: l.discountPercent ? String(l.discountPercent) : '',
    gstRate: String(l.gstRate),
    acceptShortExpiry: false,
  };
}

/** The free (scheme) quantity the order line still promises: what it offered less what has already come. */
function freeStillToCome(line: PurchaseOrderLineDto): number {
  return Math.max(line.freeQuantity - line.receivedFreeQuantity, 0);
}

function ReceiveForm({ order }: { order: PurchaseOrderDetail | null }) {
  const styles = useStyles();
  const notify = useNotify();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const working = useWorkingStore('purchase');
  const facilityGstin = useFacilityGstin();
  const today = todayIso();
  const [vendor, setVendor] = useState<PickedVendor | null>(
    order
      ? {
          id: order.vendorId,
          name: order.vendorName,
          gstin: order.vendorGstin,
          licenceExpired: false,
          hasLicence: true,
        }
      : null,
  );
  const [storeId, setStoreId] = useState<string | null>(order?.storeId ?? null);
  const [invoiceNumber, setInvoiceNumber] = useState('');
  const [invoiceDate, setInvoiceDate] = useState('');
  const [receivedOn, setReceivedOn] = useState(today);
  const [invoiceTotal, setInvoiceTotal] = useState('');
  const [transport, setTransport] = useState('');
  const [transportGst, setTransportGst] = useState('');
  const [remarks, setRemarks] = useState('');
  const [lines, setLines] = useState<GrnLine[]>(() => (order ? linesFromOrder(order) : []));
  const [confirmPost, setConfirmPost] = useState(false);
  // What the server said was above the order's cost, and whether the receipt was to be sent for approval when it did.
  const [variance, setVariance] = useState<RateAboveOrder | null>(null);
  const [sendAfterVariance, setSendAfterVariance] = useState(false);
  // The receipt as it was when the server checked it: the panel's table is only what was asked about while this is still the form.
  const [varianceKey, setVarianceKey] = useState('');
  const effectiveStore = storeId ?? working.storeId;
  const master = useItemMaster(lines.map((l) => l.itemId));
  const openOrders = useQuery({
    ...purchaseQueries.orders({ vendorId: vendor?.id, storeId: effectiveStore ?? undefined }),
    enabled: Boolean(vendor && effectiveStore) && !order,
  });
  const receivableOrders = (openOrders.data?.items ?? []).filter(
    (o) => o.status === 'Approved' || o.status === 'Sent' || o.status === 'PartiallyReceived',
  );
  const lineItemIds = [...new Set(lines.map((l) => l.itemId))].sort();
  // A direct purchase is not compared with an order; when the vendor has orders open for the same items, say so.
  const sameItemOrders = useQuery({
    ...purchaseQueries.openOrders(vendor?.id ?? '', effectiveStore ?? '', lineItemIds),
    enabled: Boolean(vendor && effectiveStore) && !order && lineItemIds.length > 0,
  });
  const split = explainGstSplit(vendor?.gstin, facilityGstin ?? null);

  const draftValue: GrnDraft = { transport, transportGst, invoiceNumber, invoiceDate, receivedOn, remarks, lines };
  const draft = useDraft<GrnDraft>(`grn-new:${order?.id ?? 'direct'}`, draftValue, {
    enabled: lines.some((l) => l.batchNumber || l.mrp) || invoiceNumber !== '',
  });
  const [savedDraft, setSavedDraft] = useState(() => draft.restore());

  const typeOf = (line: GrnLine): ItemType => line.itemType ?? master.items.get(line.itemId)?.type ?? 'General';
  const masterPack = (line: GrnLine) => line.factor ?? master.items.get(line.itemId)?.purchaseUnitFactor ?? 1;
  // What the bill says one strip or pack holds; against an order, always the pack the order was made in.
  const typedPack = (line: GrnLine) => (line.poLineId === null ? parseNumber(line.pack ?? '') : null);
  const factorOf = (line: GrnLine) => typedPack(line) ?? masterPack(line);
  const gstOf = (line: GrnLine) => parseNumber(line.gstRate) ?? master.items.get(line.itemId)?.gstRate ?? 0;

  // One order line can come in several batches: together its rows take no more than it has pending.
  const enteredOnOrder = enteredPerOrderLine(lines);
  const batchCount = batchesPerOrderLine(lines);
  const notOnEntry = order ? orderLinesNotOnEntry(order.lines, lines) : [];
  const planned = lines.map((line) => {
    const quantity = parseNumber(line.quantity) ?? 0;
    const free = parseNumber(line.freeQuantity) ?? 0;
    const rate = parseNumber(line.rate) ?? 0;
    const mrp = parseNumber(line.mrp) ?? 0;
    const discount = parseNumber(line.discountPercent) ?? 0;
    const type = typeOf(line);
    const priced = previewLine({ quantity, rate, discountPercent: discount, gstRate: gstOf(line) }, split.interState);
    const problem =
      grnLineProblem(
        {
          itemName: line.itemName,
          itemType: type,
          unitsPerPurchaseUnit: factorOf(line),
          batchNumber: line.batchNumber,
          manufactureDate: line.manufactureDate || null,
          expiryDate: line.expiryDate || null,
          quantity,
          freeQuantity: free,
          rate,
          mrp,
          discountPercent: discount,
          gstRate: gstOf(line),
          acceptShortExpiry: line.acceptShortExpiry,
        },
        receivedOn || today,
      ) ?? overOrderLine(line, enteredOnOrder, line.poLineId ? (batchCount.get(line.poLineId) ?? 1) : 1);
    const economics = grnUnitEconomics(quantity, free, factorOf(line), priced.tax.taxable, mrp);
    return {
      line,
      quantity,
      free,
      rate,
      mrp,
      discount,
      type,
      priced,
      problem,
      economics,
      shortExpiry: isShortExpiry(line.expiryDate || null, receivedOn || today),
    };
  });
  const transportAmount = parseNumber(transport) ?? 0;
  const transportGstRate = transportAmount > 0 ? (parseNumber(transportGst) ?? 0) : 0;
  const totals = previewTotals(
    planned.map((p) => ({ quantity: p.quantity, rate: p.rate, discountPercent: p.discount, gstRate: gstOf(p.line) })),
    split.interState,
    transportAmount,
    transportGstRate,
  );
  const printedTotal = parseNumber(invoiceTotal);
  const difference = printedTotal === null ? null : toNumber(dec(totals.net) - dec(printedTotal));
  const hasDrugs = planned.some((p) => p.type === 'Drug');
  const licenceProblem = vendor && hasDrugs && (vendor.licenceExpired || !vendor.hasLicence);
  const blockers = [
    ...(vendor ? [] : ['Choose the vendor.']),
    ...(effectiveStore ? [] : ['Choose the store.']),
    ...(invoiceNumber.trim() ? [] : ["Enter the vendor's invoice number."]),
    ...(receivedOn && receivedOn <= today ? [] : ['The receipt date cannot be in the future.']),
    ...(transportAmount >= 0 ? [] : ['The transportation cannot be below zero.']),
    ...(lines.length === 0 ? ['Add the items received.'] : []),
    ...planned.filter((p) => p.problem).map((p) => `${p.line.itemName}: ${p.problem}`),
  ];

  const update = (key: string, patch: Partial<GrnLine>) =>
    setLines(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));
  const addUnordered = (item: ItemLookup) =>
    setLines([
      ...lines,
      {
        key: `${item.id}-${lines.length}-${Date.now().toString(36)}`,
        itemId: item.id,
        itemName: item.name,
        itemType: item.type,
        purchaseUnit: item.purchaseUnit,
        factor: item.purchaseUnitFactor,
        poLineId: null,
        pending: null,
        batchNumber: '',
        manufactureDate: '',
        expiryDate: '',
        quantity: '',
        freeQuantity: '',
        rate: '',
        mrp: '',
        discountPercent: '',
        gstRate: '',
        acceptShortExpiry: false,
      },
    ]);

  // Another batch of an order line, entered on its own row under the line's last row.
  const addBatch = (key: string) => {
    const index = lines.findIndex((l) => l.key === key);
    const source = lines[index];
    if (!source) {
      return;
    }
    const lastOfLine = lines.reduce((last, l, i) => (l.poLineId === source.poLineId ? i : last), index);
    const row = anotherBatch(source, lines, `${source.key}~${lines.length}-${Date.now().toString(36)}`);
    setLines([...lines.slice(0, lastOfLine + 1), row, ...lines.slice(lastOfLine + 1)]);
  };
  const addBack = (orderLineId: string) => {
    const line = order?.lines.find((l) => l.id === orderLineId);
    if (line) {
      setLines([...lines, lineFromOrder(line)]);
    }
  };

  // An item picked from the bill: on an entry against an order, one the order has goes in against its line.
  const addItem = (item: ItemLookup) => {
    const added = order ? addedToOrder(item.id, order.lines, lines) : null;
    if (added?.kind === 'orderLine') {
      setLines([...lines, lineFromOrder(added.line)]);
    } else if (added?.kind === 'anotherBatch') {
      addBatch(added.rowKey);
    } else if (added?.kind === 'received') {
      notify.warning(
        `${item.name} is already received in full on ${order!.number}`,
        'More than was ordered cannot be entered against the order. Ask the supplier, or cancel the draft that took it.',
      );
    } else {
      addUnordered(item);
    }
  };

  const receiptRequest = (sendForApproval: boolean): CreateGoodsReceiptRequest => ({
    vendorId: vendor!.id,
    storeId: effectiveStore!,
    purchaseOrderId: order?.id ?? null,
    vendorInvoiceNumber: invoiceNumber.trim(),
    vendorInvoiceDate: invoiceDate || null,
    receivedOn: receivedOn || null,
    remarks: remarks.trim() || null,
    sendForApproval,
    vendorInvoiceAmount: printedTotal,
    transportAmount,
    transportGstRate,
    lines: planned.map((p) => ({
      itemId: p.line.itemId,
      purchaseOrderLineId: p.line.poLineId,
      batchNumber: p.line.batchNumber.trim() || null,
      manufactureDate: p.line.manufactureDate || null,
      expiryDate: p.line.expiryDate || null,
      quantity: p.quantity,
      freeQuantity: p.free,
      rate: p.rate,
      mrp: p.mrp,
      discountPercent: p.discount,
      gstRate: parseNumber(p.line.gstRate),
      acceptShortExpiry: p.line.acceptShortExpiry,
      unitsPerPack: typedPack(p.line),
    })),
  });

  const create = useMutation({
    // The variables are the request itself, so an error is judged against what was sent, not against a later edit.
    mutationFn: (request: CreateGoodsReceiptRequest) => {
      setVariance(null);
      return purchaseApi.createGrn(request);
    },
    onSuccess: (result) => {
      setConfirmPost(false);
      draft.clear();
      void queryClient.invalidateQueries({ queryKey: purchaseKeys.all });
      void queryClient.invalidateQueries({ queryKey: ['inventory'] });
      notify.success(
        result.approvalId ? `GRN ${result.number} sent for approval` : `GRN ${result.number} saved as draft`,
        result.approvalId
          ? `${formatInr(result.netAmount)} of goods go into stock when someone else approves it.`
          : 'Send it for approval once the goods are checked; nothing goes into stock until then.',
      );
      void navigate({ to: '/purchase/grns/$grnId', params: { grnId: result.id }, replace: true });
    },
    onError: (error, sent) => {
      setConfirmPost(false);
      // A receipt that costs more than its order: the lines above it, and a way to ask for them to be accepted.
      const above = rateAboveOrderOf(error);
      setVariance(above);
      setSendAfterVariance(sent.sendForApproval);
      setVarianceKey(JSON.stringify({ ...sent, sendForApproval: false }));
    },
  });
  const serverError = variance ? null : create.error;

  // Leaving the screen or closing the window with unsaved changes asks first (SRS UX-08).
  useLeaveGuard({
    dirty: useValuesChanged({
      vendor,
      storeId,
      invoiceNumber,
      invoiceDate,
      receivedOn,
      invoiceTotal,
      transport,
      transportGst,
      remarks,
      lines,
    }),
    busy: create.isPending,
    leaveQuestion: LEAVE_KEEPING_DRAFT,
  });

  return (
    <Page>
      <PageHeader
        title={order ? `Convert ${order.number} to a purchase entry` : 'Receive goods'}
        subtitle={
          order
            ? `Purchase order ${order.number} (${orderStatusLabel[order.status]}): enter the supplier's invoice, with batch, expiry and MRP for each line. Enter every item on the bill, those not on the order too. A line that came in two batches takes a row each.`
            : 'Enter the vendor invoice line by line: batch, expiry, MRP and free goods'
        }
        breadcrumbs={
          order
            ? [
                { label: 'Purchase orders', onClick: () => void navigate({ to: '/purchase/orders' }) },
                {
                  label: order.number,
                  onClick: () => void navigate({ to: '/purchase/orders/$orderId', params: { orderId: order.id } }),
                },
                { label: 'Purchase entry' },
              ]
            : [
                { label: 'Goods receipts', onClick: () => void navigate({ to: '/purchase/grns' }) },
                { label: 'Receive' },
              ]
        }
      />
      {savedDraft && (
        <MessageBar intent="info" icon={<DocumentArrowLeftRegular />}>
          <MessageBarBody>
            An unfinished receipt from {formatRelative(new Date(savedDraft.savedAt).toISOString())} was found on this
            computer.
          </MessageBarBody>
          <MessageBarActions>
            <Button
              onClick={() => {
                setInvoiceNumber(savedDraft.value.invoiceNumber);
                setInvoiceDate(savedDraft.value.invoiceDate);
                setReceivedOn(savedDraft.value.receivedOn);
                setTransport(savedDraft.value.transport ?? '');
                setTransportGst(savedDraft.value.transportGst ?? '');
                setRemarks(savedDraft.value.remarks);
                setLines(savedDraft.value.lines);
                setSavedDraft(null);
              }}
            >
              Restore it
            </Button>
            <Button
              appearance="subtle"
              onClick={() => {
                draft.clear();
                setSavedDraft(null);
              }}
            >
              Discard
            </Button>
          </MessageBarActions>
        </MessageBar>
      )}
      <div className={styles.layout}>
        <div className={styles.main}>
          <Section title="Vendor invoice">
            <div className={styles.grid}>
              {order ? (
                <Field label="Vendor">
                  <Text weight="semibold">{order.vendorName}</Text>
                </Field>
              ) : (
                <VendorPicker
                  value={vendor}
                  required
                  autoFocus
                  onPick={(v: VendorListItem) =>
                    setVendor({
                      id: v.id,
                      name: v.name,
                      code: v.code,
                      gstin: v.gstin,
                      licenceExpired: v.drugLicenseExpired,
                      hasLicence: Boolean(v.drugLicenseNumber),
                    })
                  }
                />
              )}
              {order ? (
                <Field label="Store">
                  <Text weight="semibold">{order.storeName}</Text>
                </Field>
              ) : (
                <StorePicker
                  stores={working.stores}
                  value={effectiveStore}
                  onChange={setStoreId}
                  label="Receive into"
                  required
                  loading={working.loading}
                />
              )}
              <Field
                label="Invoice number"
                required
                validationMessage={
                  isApiError(serverError) && serverError.code === 'grn.duplicate_invoice'
                    ? serverError.userMessage
                    : undefined
                }
              >
                <Input value={invoiceNumber} maxLength={40} onChange={(_, d) => setInvoiceNumber(d.value)} />
              </Field>
              <Field label="Invoice date">
                <Input type="date" max={today} value={invoiceDate} onChange={(_, d) => setInvoiceDate(d.value)} />
              </Field>
              <Field label="Received on" required>
                <Input type="date" max={today} value={receivedOn} onChange={(_, d) => setReceivedOn(d.value)} />
              </Field>
              <Field label="Invoice total (as printed)" hint="To check the entry against the paper invoice">
                <Input
                  type="number"
                  contentBefore="₹"
                  value={invoiceTotal}
                  onChange={(_, d) => setInvoiceTotal(d.value)}
                />
              </Field>
            </div>
            {!order && vendor && receivableOrders.length > 0 && (
              <div style={{ marginTop: 12 }}>
                <Field label="Against a purchase order" hint="Choosing an order fills in its pending items">
                  <Select
                    value=""
                    onChange={(_, d) =>
                      d.value &&
                      void navigate({ to: '/purchase/grns/new', search: { orderId: d.value }, replace: true })
                    }
                  >
                    <option value="">Direct purchase (no order)</option>
                    {receivableOrders.map((o) => (
                      <option key={o.id} value={o.id}>
                        {o.number} · {formatDateOnly(o.orderDate)} · {formatInr(o.netAmount)} ·{' '}
                        {orderStatusLabel[o.status]}
                      </option>
                    ))}
                  </Select>
                </Field>
              </div>
            )}
            {!order && <OpenOrdersNotice orders={sameItemOrders.data ?? []} />}
            {licenceProblem && (
              <MessageBar intent="error" style={{ marginTop: 12 }}>
                <MessageBarBody>
                  <MessageBarTitle>Medicines cannot be received from this vendor</MessageBarTitle>
                  {vendor.licenceExpired ? 'Their drug licence has expired.' : 'No drug licence is on record.'} Update
                  the vendor first, or remove the medicines from this receipt.
                </MessageBarBody>
              </MessageBar>
            )}
          </Section>

          {variance && (
            <RateVariancePanel
              variance={variance}
              request={() => receiptRequest(sendAfterVariance)}
              changed={JSON.stringify(receiptRequest(false)) !== varianceKey}
              onEnter={() => create.mutate(receiptRequest(sendAfterVariance))}
              entering={create.isPending}
            />
          )}

          <Section
            title="Items received"
            description="Quantity, free goods, rate and MRP as on the bill: for one strip, box or bottle. Strip or pack of: how many tablets one holds on this bill (10, 15, 20). Left empty, it is as the item master says."
            flush
          >
            <div style={{ padding: '0 16px 12px' }}>
              <ItemPicker
                storeId={effectiveStore}
                onPick={addItem}
                label={order ? 'Add an item on the bill that is not on the order' : 'Add item'}
                showStock={false}
              />
            </div>
            {order && notOnEntry.length > 0 && (
              <div style={{ padding: '0 16px 12px' }}>
                <Field
                  label="Add back an item of the order"
                  hint="Removed by mistake? It comes back with its pending quantity."
                >
                  <Select value="" onChange={(_, d) => d.value && addBack(d.value)}>
                    <option value="">Choose an item…</option>
                    {notOnEntry.map((l) => (
                      <option key={l.id} value={l.id}>
                        {`${l.itemName} (${formatQty(l.pendingQuantity, l.purchaseUnit)} pending)`}
                      </option>
                    ))}
                  </Select>
                </Field>
              </div>
            )}
            <LineTable
              ariaLabel="Items received"
              rows={planned}
              getRowId={(p) => p.line.key}
              isFlagged={(p) =>
                p.problem !== null && (p.line.batchNumber !== '' || p.line.mrp !== '' || p.line.expiryDate !== '')
              }
              empty={
                <EmptyState
                  title="No items yet"
                  description={
                    order
                      ? 'Everything on this order has been received. Search above to add an item that is not on it.'
                      : 'Search above to add each line of the invoice.'
                  }
                />
              }
              columns={[
                {
                  key: 'item',
                  header: 'Item',
                  render: (p) => (
                    <span>
                      <Text weight="semibold">{p.line.itemName}</Text>
                      <Caption1 block className={styles.muted}>
                        {p.line.pending !== null ? `${formatQty(p.line.pending)} pending on the order` : ''}
                      </Caption1>
                      {order && p.line.poLineId === null && (
                        <Caption1 block className={styles.warn}>
                          Not on the order
                        </Caption1>
                      )}
                      {p.problem && (p.line.batchNumber !== '' || p.line.mrp !== '' || p.line.expiryDate !== '') && (
                        <Caption1 block className={styles.problem}>
                          {p.problem}
                        </Caption1>
                      )}
                      {p.line.poLineId !== null && (
                        <Button
                          appearance="transparent"
                          size="small"
                          icon={<AddRegular />}
                          aria-label={`Another batch of ${p.line.itemName}`}
                          onClick={() => addBatch(p.line.key)}
                        >
                          Another batch
                        </Button>
                      )}
                    </span>
                  ),
                },
                {
                  key: 'batch',
                  header: 'Batch and dates',
                  render: (p) => (
                    <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                      <Input
                        className={styles.medium}
                        placeholder={tracksExpiry(p.type) ? 'Batch number' : 'Batch (optional)'}
                        aria-label={`Batch of ${p.line.itemName}`}
                        value={p.line.batchNumber}
                        maxLength={40}
                        onChange={(_, d) => update(p.line.key, { batchNumber: d.value.toUpperCase() })}
                      />
                      <Tooltip content="Expiry date" relationship="label">
                        <Input
                          className={styles.medium}
                          type="date"
                          aria-label={`Expiry of ${p.line.itemName}`}
                          value={p.line.expiryDate}
                          onChange={(_, d) => update(p.line.key, { expiryDate: d.value })}
                        />
                      </Tooltip>
                      <Tooltip content="Manufacturing date (optional)" relationship="label">
                        <Input
                          className={styles.medium}
                          type="date"
                          max={today}
                          aria-label={`Manufacturing date of ${p.line.itemName}`}
                          value={p.line.manufactureDate}
                          onChange={(_, d) => update(p.line.key, { manufactureDate: d.value })}
                        />
                      </Tooltip>
                      {p.shortExpiry && (
                        <Checkbox
                          checked={p.line.acceptShortExpiry}
                          onChange={(_, d) => update(p.line.key, { acceptShortExpiry: d.checked === true })}
                          label={<Caption1 className={styles.warn}>Accept short expiry</Caption1>}
                        />
                      )}
                    </div>
                  ),
                },
                {
                  key: 'pack',
                  header: 'Strip or pack of',
                  render: (p) => {
                    const unit = master.items.get(p.line.itemId)?.baseUnit;
                    const usual = masterPack(p.line);
                    // Ordered in the item's own packs, so received in them.
                    if (p.line.poLineId !== null) {
                      return <Text>{formatQty(usual, unit)}</Text>;
                    }
                    return (
                      <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                        <Input
                          className={styles.small}
                          type="number"
                          min={1}
                          placeholder={String(usual)}
                          aria-label={`Units in one strip or pack of ${p.line.itemName}`}
                          value={p.line.pack ?? ''}
                          onChange={(_, d) => update(p.line.key, { pack: d.value })}
                        />
                        <Caption1 className={factorOf(p.line) === usual ? styles.muted : styles.warn}>
                          {factorOf(p.line) === usual
                            ? (unit ?? '')
                            : `${unit ?? ''} (item master ${formatQty(usual)})`.trim()}
                        </Caption1>
                      </div>
                    );
                  },
                },
                {
                  key: 'qty',
                  header: 'Qty + free',
                  render: (p) => (
                    <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                      <Input
                        className={styles.small}
                        type="number"
                        min={0}
                        aria-label={`Quantity of ${p.line.itemName}`}
                        value={p.line.quantity}
                        onChange={(_, d) => update(p.line.key, { quantity: d.value })}
                      />
                      <Input
                        className={styles.small}
                        type="number"
                        min={0}
                        placeholder="Free"
                        aria-label={`Free quantity of ${p.line.itemName}`}
                        value={p.line.freeQuantity}
                        onChange={(_, d) => update(p.line.key, { freeQuantity: d.value })}
                      />
                      <Caption1 className={styles.muted}>
                        {p.line.purchaseUnit ?? master.items.get(p.line.itemId)?.purchaseUnit ?? ''}
                      </Caption1>
                    </div>
                  ),
                },
                {
                  key: 'price',
                  header: 'Rate, MRP, disc.',
                  render: (p) => (
                    <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                      <Input
                        className={styles.medium}
                        type="number"
                        min={0}
                        contentBefore="₹"
                        placeholder="Rate"
                        aria-label={`Rate of ${p.line.itemName}`}
                        value={p.line.rate}
                        onChange={(_, d) => update(p.line.key, { rate: d.value })}
                      />
                      <Input
                        className={styles.medium}
                        type="number"
                        min={0}
                        contentBefore="MRP"
                        aria-label={`MRP of ${p.line.itemName}`}
                        value={p.line.mrp}
                        onChange={(_, d) => update(p.line.key, { mrp: d.value })}
                      />
                      <Input
                        className={styles.medium}
                        type="number"
                        min={0}
                        max={100}
                        contentAfter="%"
                        placeholder="Discount"
                        aria-label={`Discount on ${p.line.itemName}`}
                        value={p.line.discountPercent}
                        onChange={(_, d) => update(p.line.key, { discountPercent: d.value })}
                      />
                    </div>
                  ),
                },
                {
                  key: 'gst',
                  header: 'GST',
                  render: (p) => {
                    const itemRate = master.items.get(p.line.itemId)?.gstRate;
                    return (
                      <Select
                        aria-label={`GST rate of ${p.line.itemName}`}
                        value={p.line.gstRate}
                        onChange={(_, d) => update(p.line.key, { gstRate: d.value })}
                      >
                        <option value="">
                          {itemRate === undefined ? 'Item rate' : `Item (${formatPercent(itemRate)})`}
                        </option>
                        {GST_RATES.map((r) => (
                          <option key={r} value={String(r)}>
                            {formatPercent(r)}
                          </option>
                        ))}
                      </Select>
                    );
                  },
                },
                {
                  key: 'amount',
                  header: 'Amount',
                  align: 'end',
                  render: (p) => (
                    <span className={styles.money}>
                      <Text weight="semibold">{formatInr(p.priced.net)}</Text>
                      <Caption1 block className={styles.muted}>
                        Taxable {formatInr(p.priced.tax.taxable)}
                      </Caption1>
                      <Caption1 block className={styles.muted}>
                        {split.interState
                          ? `IGST ${formatInr(p.priced.tax.igst)}`
                          : `CGST ${formatInr(p.priced.tax.cgst)} · SGST ${formatInr(p.priced.tax.sgst)}`}
                      </Caption1>
                      {p.economics.baseQuantity > 0 && (
                        <Caption1 block className={styles.muted}>
                          {formatQty(p.economics.baseQuantity, master.items.get(p.line.itemId)?.baseUnit)} into stock at{' '}
                          {formatInr(p.economics.unitCost)} each
                        </Caption1>
                      )}
                      {p.economics.unitMrp > 0 && (
                        <Caption1 block className={styles.muted}>
                          MRP {formatInr(p.economics.unitMrp)} each
                        </Caption1>
                      )}
                    </span>
                  ),
                },
                {
                  key: 'remove',
                  header: '',
                  width: 44,
                  render: (p) => (
                    <Button
                      appearance="subtle"
                      icon={<DeleteRegular />}
                      aria-label={`Remove ${p.line.itemName}`}
                      onClick={() => setLines(lines.filter((l) => l.key !== p.line.key))}
                    />
                  ),
                },
              ]}
            />
          </Section>

          <Section title="Remarks">
            <Textarea
              value={remarks}
              rows={2}
              maxLength={1000}
              onChange={(_, d) => setRemarks(d.value)}
              style={{ width: '100%' }}
              aria-label="Remarks"
            />
          </Section>
        </div>

        <aside className={styles.aside}>
          {vendor && <GstSplitNote split={split} />}
          <Section title="Invoice value">
            <PurchaseTotals
              totals={totals}
              interState={split.interState}
              preview
              transportField={
                <div className={styles.transport}>
                  <Input
                    type="number"
                    size="small"
                    min={0}
                    contentBefore="₹"
                    className={styles.medium}
                    aria-label="Transportation charged on the invoice"
                    placeholder="0.00"
                    value={transport}
                    onChange={(_, d) => setTransport(d.value)}
                  />
                  <Select
                    size="small"
                    aria-label="GST charged on the transportation"
                    value={transportGst}
                    onChange={(_, d) => setTransportGst(d.value)}
                  >
                    <option value="">Without GST</option>
                    {GST_RATES.filter((r) => r > 0).map((r) => (
                      <option key={r} value={String(r)}>
                        With GST {formatPercent(r)}
                      </option>
                    ))}
                  </Select>
                </div>
              }
            />
            {difference !== null && Math.abs(difference) >= 1 && (
              <MessageBar intent="warning" style={{ marginTop: 8 }}>
                <MessageBarBody>
                  Differs from the printed total by {formatInr(Math.abs(difference))}. Check the rates, discounts, free
                  goods and GST.
                </MessageBarBody>
              </MessageBar>
            )}
            {difference !== null && Math.abs(difference) < 1 && (
              <Caption1 block style={{ marginTop: 8, color: tokens.colorPaletteGreenForeground1 }}>
                Matches the printed invoice total.
              </Caption1>
            )}
          </Section>
          <Section>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
              {serverError && !(isApiError(serverError) && serverError.code === 'grn.duplicate_invoice') && (
                <MessageBar intent="error" layout="multiline">
                  <MessageBarBody>
                    <MessageBarTitle>Not saved</MessageBarTitle>
                    {isApiError(serverError) ? serverError.userMessage : 'Try again.'}
                  </MessageBarBody>
                </MessageBar>
              )}
              {blockers.length > 0 && lines.length > 0 && <Caption1 className={styles.problem}>{blockers[0]}</Caption1>}
              <Button
                appearance="primary"
                size="large"
                icon={create.isPending ? <Spinner size="tiny" aria-hidden /> : <BoxArrowLeftRegular />}
                disabled={blockers.length > 0 || Boolean(licenceProblem) || create.isPending}
                onClick={() => setConfirmPost(true)}
              >
                Send for approval
              </Button>
              <Button
                icon={<SaveRegular />}
                disabled={blockers.length > 0 || create.isPending}
                onClick={() => create.mutate(receiptRequest(false))}
              >
                Save as draft
              </Button>
              <Caption1 className={styles.muted}>
                Nothing goes into stock until someone other than you checks the receipt against the invoice and approves
                it.
              </Caption1>
            </div>
          </Section>
        </aside>
      </div>
      <ConfirmDialog
        open={confirmPost}
        title="Send this receipt for approval?"
        confirmLabel="Send for approval"
        busy={create.isPending}
        onConfirm={() => create.mutate(receiptRequest(true))}
        onCancel={() => setConfirmPost(false)}
      >
        {lines.length} line{lines.length === 1 ? '' : 's'} worth {formatInr(totals.net)} go into{' '}
        {order?.storeName ?? working.stores.find((s) => s.id === effectiveStore)?.name ?? 'the store'}, with their
        batch, expiry and MRP, when someone other than you checks the receipt against the supplier&apos;s invoice and
        approves it. The receipt cannot be edited once sent; a mistake is corrected by cancelling it and entering it
        again.
      </ConfirmDialog>
    </Page>
  );
}
