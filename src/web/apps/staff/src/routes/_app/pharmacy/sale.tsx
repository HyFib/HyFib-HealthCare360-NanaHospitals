import {
  Button,
  Caption1,
  Checkbox,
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
  Radio,
  RadioGroup,
  Select,
  Spinner,
  Switch,
  Text,
  tokens,
} from '@fluentui/react-components';
import {
  CartRegular,
  CheckmarkCircleRegular,
  DeleteRegular,
  DocumentArrowLeftRegular,
  PrintRegular,
  ReceiptRegular,
  ShieldKeyholeRegular,
} from '@fluentui/react-icons';
import { formatInr, formatRelative, isApiError, isIndianMobile, todayIso, useDraft, useHotkey } from '@hc360/core';
import { EmptyState, Page, PageHeader, Section, useLeaveGuard, useNotify } from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useRef, useState } from 'react';
import { useLetterhead } from '@/lib/letterhead';
import { usePermission } from '@/lib/permissions';
import { PatientFlagsStrip } from '@/modules/emr/PatientFlagsStrip';
import { sumNumbers } from '@/modules/inventory/decimal';
import { formatQty, parseNumber } from '@/modules/inventory/format';
import { GST_STATES, gstStateCode, isValidGstin } from '@/modules/inventory/gst';
import { requiresRegister } from '@/modules/inventory/labels';
import { LineTable } from '@/modules/inventory/LineTable';
import { WorkingStorePicker, StoreProblem } from '@/modules/inventory/StorePicker';
import { ItemFlags } from '@/modules/inventory/StockBits';
import { useWorkingStore } from '@/modules/inventory/stores';
import { PatientPicker, type PickedPatient } from '@/modules/patients/PatientPicker';
import {
  dispensingSafetyQueries,
  pharmacyApi,
  pharmacyKeys,
  pharmacyQueries,
  type PharmacySaleCreated,
  type PharmacyStockRow,
} from '@/modules/pharmacy/api';
import { BatchPick } from '@/modules/pharmacy/BatchPick';
import { BillSummary } from '@/modules/pharmacy/BillSummary';
import {
  DEFAULT_MAX_DISCOUNT_PERCENT,
  useCounterPrefs,
  useItemMaster,
  usePharmacyBatches,
} from '@/modules/pharmacy/counter';
import { controlledItems, itemsFromErrorData } from '@/modules/pharmacy/dispense';
import { MedicineSearch } from '@/modules/pharmacy/MedicineSearch';
import { sameLot, scannedBatchProblem } from '@/modules/pharmacy/tags';
import { NOT_A_PAPER_SALE, paperSaleOf, paperSaleProblemsOf, type PaperSaleEntry } from '@/modules/pharmacy/paperSale';
import { PaperSaleFields } from '@/modules/pharmacy/PaperSaleFields';
import { PaymentPanel } from '@/modules/pharmacy/PaymentPanel';
import {
  checkPayments,
  defaultPayments,
  paymentsRequest,
  resolvePayments,
  type PaymentDraft,
} from '@/modules/pharmacy/payments';
import { PHARMACY_PERMISSIONS as P } from '@/modules/pharmacy/permissions';
import { DispensingSafetyFindings, DispensingSafetyReview } from '@/modules/pharmacy/DispensingSafetyReview';
import {
  alertsToShow,
  DISPENSING_SAFETY_BLOCK,
  dispensingAlertsFromProblem,
  overrideReasonProblem,
  reasonToSend,
  type KeyedAlerts,
} from '@/modules/pharmacy/dispensingSafety';
import { LaterBatchReview } from '@/modules/pharmacy/LaterBatchReview';
import {
  EXPIRY_ORDER,
  expiryOrderFromProblem,
  expiryOrderKey,
  laterBatchReasonFor,
  laterBatchReasonProblem,
  refusalsInPlay,
  rememberRefusals,
  type ExpiryOrderRefusals,
} from '@/modules/pharmacy/expiryOrder';
import { priceSaleLine, saleTotals } from '@/modules/pharmacy/pricing';
import {
  counterExpiryText,
  courseDaysOf,
  daysSincePaper,
  planCounterIssue,
  SHORT_DATED,
  shortDatedProblem,
  shortDatedRequest,
  type ShortDatedEntry,
} from '@/modules/pharmacy/shortDated';
import { ShortDatedReview } from '@/modules/pharmacy/ShortDatedReview';
import { useFacilityGstin } from '@/modules/purchase/hooks';
import { printReceipt } from '@/modules/pharmacy/print';

export const Route = createFileRoute('/_app/pharmacy/sale')({
  component: CounterSalePage,
});

const useStyles = makeStyles({
  layout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) 400px',
    gap: '16px',
    alignItems: 'start',
    '@media (max-width: 1180px)': { gridTemplateColumns: 'minmax(0, 1fr)' },
  },
  main: { display: 'flex', flexDirection: 'column', gap: '16px', minWidth: 0 },
  aside: { display: 'flex', flexDirection: 'column', gap: '16px', position: 'sticky', top: '16px' },
  stack: { display: 'flex', flexDirection: 'column', gap: '10px' },
  grid2: { display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '10px' },
  muted: { color: tokens.colorNeutralForeground3 },
  problem: { color: tokens.colorPaletteRedForeground1 },
  qty: { width: '100px' },
  money: { fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap' },
  done: { display: 'flex', flexDirection: 'column', alignItems: 'center', gap: '6px', textAlign: 'center' },
  big: {
    fontSize: tokens.fontSizeHero800,
    lineHeight: tokens.lineHeightHero800,
    fontWeight: tokens.fontWeightBold,
    color: tokens.colorBrandForeground1,
  },
  row: { display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' },
  controlled: { borderLeft: `4px solid ${tokens.colorPaletteRedBorder2}` },
});

interface CartLine {
  item: PharmacyStockRow;
  quantity: string;
  batchId: string | null;
}

interface Rx {
  prescriberName: string;
  registration: string;
  date: string;
  reference: string;
}

interface CounterDraft {
  cart: CartLine[];
}

const EMPTY_RX: Rx = { prescriberName: '', registration: '', date: '', reference: '' };

/** What selling over the allergy and interaction check is, in words, for the reason the pharmacist gives. */
const SELLING_ANYWAY = 'selling it anyway';

/** Counter (OTC) sale POS (PH-02): scan or search, pick batches FEFO, take the payment and print the GST invoice. */
function CounterSalePage() {
  const styles = useStyles();
  const notify = useNotify();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const letterhead = useLetterhead();
  const facilityGstin = useFacilityGstin();
  const [prefs, setPrefs] = useCounterPrefs();
  const canSell = usePermission(P.sales);
  const canReturn = usePermission([P.sales, P.returns]);
  const working = useWorkingStore('pharmacy-op', { type: 'Pharmacy' });
  const storeId = working.storeId;
  const searchRef = useRef<HTMLInputElement>(null);

  const [cart, setCart] = useState<CartLine[]>([]);
  const [customerKind, setCustomerKind] = useState<'walk-in' | 'patient'>('walk-in');
  const [patient, setPatient] = useState<PickedPatient | null>(null);
  const [customerName, setCustomerName] = useState('');
  const [customerPhone, setCustomerPhone] = useState('');
  const [withRx, setWithRx] = useState(false);
  const [rx, setRx] = useState<Rx>(EMPTY_RX);
  const [discount, setDiscount] = useState('');
  const [confirmControlled, setConfirmControlled] = useState(false);
  const [b2b, setB2b] = useState(false);
  const [buyerGstin, setBuyerGstin] = useState('');
  const [buyerLegalName, setBuyerLegalName] = useState('');
  const [dispatchState, setDispatchState] = useState('');
  const [buyerAddress, setBuyerAddress] = useState('');
  const [payments, setPayments] = useState<PaymentDraft[]>(defaultPayments);
  // A sale written on paper while HC360 was down: the number and the time on it.
  const [paperSale, setPaperSale] = useState<PaperSaleEntry>(NOT_A_PAPER_SALE);
  const [sessionKey, setSessionKey] = useState(0);
  const [done, setDone] = useState<PharmacySaleCreated | null>(null);
  // What the allergy and interaction check refused the sale with, for this customer and these medicines, and the
  // pharmacist's reason for selling anyway. Another customer or another medicine is checked afresh.
  const [safety, setSafety] = useState<KeyedAlerts | null>(null);
  const [safetyReason, setSafetyReason] = useState('');
  // Batches the server refused because one of the medicine that expires earlier has stock, and the reasons given for them.
  const [laterBatches, setLaterBatches] = useState<ExpiryOrderRefusals>({});
  const [laterReasons, setLaterReasons] = useState<Record<string, string>>({});
  // The reason, and the days it will be taken, for a medicine of which only short-dated stock is left, by item.
  const [shortEntries, setShortEntries] = useState<Record<string, ShortDatedEntry>>({});

  const draft = useDraft<CounterDraft>('pharmacy-counter-sale', { cart }, { enabled: cart.length > 0 });
  const [savedDraft, setSavedDraft] = useState(() => draft.restore());

  const itemIds = cart.map((l) => l.item.itemId);
  const stock = usePharmacyBatches(storeId, itemIds);
  const master = useItemMaster(itemIds);
  const discountPercent = parseNumber(discount) ?? 0;
  const discountInvalid = discountPercent < 0 || discountPercent > 100;

  const paperDaysAgo = daysSincePaper(paperSaleOf(paperSale).paper?.at, todayIso());
  const lines = cart.map((line) => {
    const quantity = parseNumber(line.quantity) ?? 0;
    const batches = stock.batches.get(line.item.itemId);
    const plan = planCounterIssue(
      {
        quantity,
        remaining: null,
        batchId: line.batchId,
        courseDays: courseDaysOf(shortEntries[line.item.itemId]),
        paper: paperSale.onPaper ? { daysAgo: paperDaysAgo, shelfLifeDays: 0 } : null,
      },
      batches,
      line.item.baseUnit,
    );
    const gstRate = master.items.get(line.item.itemId)?.gstRate ?? null;
    const priced = plan.allocation.allocations.map((a) =>
      priceSaleLine(batches?.find((b) => b.batchId === a.batchId)?.mrp ?? 0, a.quantity, gstRate, discountPercent),
    );
    return { line, quantity, batches, plan, priced, amount: sumNumbers(priced.map((p) => p.net)) };
  });

  const totals = saleTotals(lines.flatMap((l) => l.priced));
  const laterRefusals = refusalsInPlay(
    laterBatches,
    lines.flatMap((l) =>
      l.plan.allocation.allocations.map((a) => ({ itemId: l.line.item.itemId, batchId: a.batchId })),
    ),
  );
  const rxItems = cart.filter((l) => l.item.requiresPrescription).map((l) => l.item.name);
  const registerItems = controlledItems(
    cart.map((l) => ({ name: l.item.name, schedule: l.item.schedule, isControlled: l.item.isControlled })),
  );
  const rxNeeded = rxItems.length > 0;
  const rxShown = rxNeeded || withRx;
  const buyerName = customerKind === 'patient' ? (patient?.fullName ?? '') : customerName.trim();
  const buyerNeeded = cart.some((l) => requiresRegister(l.item.schedule, l.item.isControlled));
  const creditAllowed = customerKind === 'patient' && patient !== null;
  const resolved = resolvePayments(totals.net, payments);
  const paymentCheck = checkPayments(totals.net, resolved, creditAllowed);
  const phoneInvalid = customerKind === 'walk-in' && customerPhone.trim() !== '' && !isIndianMobile(customerPhone);
  const b2bShown = customerKind === 'walk-in' && b2b;
  const gstinInvalid = b2bShown && buyerGstin.trim() !== '' && !isValidGstin(buyerGstin);
  const facilityState = gstStateCode(facilityGstin);
  const interState = b2bShown && dispatchState !== '' && facilityState !== null && dispatchState !== facilityState;
  // The allergy and interaction check of the customer and the medicines on the bill, before the sale: a registered patient
  // against their allergies and current medicines, a walk-in customer line against line. What stops it asks for the reason;
  // warnings are shown, and need none.
  const checkedPatientId = customerKind === 'patient' ? (patient?.id ?? null) : null;
  const checkedItemIds = Array.from(new Set(cart.map((l) => l.item.itemId))).sort();
  const checkedKey = JSON.stringify([checkedPatientId, checkedItemIds]);
  const checkable = canSell && checkedItemIds.length > 0 && !(customerKind === 'patient' && !patient);
  const safetyCheck = useQuery({
    ...dispensingSafetyQueries.counterSale(checkedPatientId, checkedItemIds),
    enabled: checkable,
  });
  const safetyShown = checkable ? alertsToShow(safety, checkedKey, safetyCheck.data) : [];
  const safetyBlocked = safetyShown.some((a) => a.isBlocking);

  const blockers: string[] = [];
  if (cart.length === 0) {
    blockers.push('Add at least one medicine.');
  }
  for (const l of lines) {
    for (const problem of l.plan.problems) {
      blockers.push(`${l.line.item.name}: ${problem}`);
    }
    const shortProblem =
      l.plan.shortDated.length > 0
        ? shortDatedProblem(l.line.item.name, shortEntries[l.line.item.itemId], !paperSale.onPaper)
        : null;
    if (shortProblem) {
      blockers.push(shortProblem);
    }
  }
  if (rxShown && !rx.prescriberName.trim()) {
    blockers.push(
      rxNeeded
        ? `A prescription is required for ${rxItems.join(', ')}: enter the prescriber's name.`
        : "Enter the prescriber's name or switch off the prescription.",
    );
  }
  if (buyerNeeded && !buyerName) {
    blockers.push(
      'Schedule H1/X medicines are recorded in the register: choose the patient or enter the buyer’s name.',
    );
  }
  if (customerKind === 'patient' && !patient) {
    blockers.push('Choose the registered patient, or switch to walk-in.');
  }
  if (registerItems.length > 0 && !confirmControlled) {
    blockers.push('Confirm the controlled medicines.');
  }
  if (phoneInvalid) {
    blockers.push('Enter a valid 10-digit mobile number, or leave it blank.');
  }
  if (discountInvalid) {
    blockers.push('The discount must be between 0 and 100%.');
  }
  if (b2bShown && (!isValidGstin(buyerGstin) || !buyerLegalName.trim())) {
    blockers.push("Enter the buyer's GSTIN and legal name for the B2B invoice.");
  }
  const safetyProblem = safetyBlocked ? overrideReasonProblem(safetyReason, SELLING_ANYWAY) : null;
  if (safetyProblem) {
    blockers.push(safetyProblem);
  }
  for (const refusal of laterRefusals) {
    const problem = laterBatchReasonProblem(refusal, laterReasons[expiryOrderKey(refusal.itemId, refusal.batchId)]);
    if (problem) {
      blockers.push(problem);
    }
  }
  const pending = lines.some((l) => l.plan.pending) || (checkable && safetyCheck.isLoading);
  const ready =
    canSell &&
    Boolean(storeId) &&
    blockers.length === 0 &&
    !pending &&
    paymentCheck.ok &&
    paperSaleOf(paperSale).problem === null;

  const addItem = (row: PharmacyStockRow) => {
    if (row.available <= 0) {
      notify.warning(`${row.name} is out of stock here`, 'Check another store or order it through an indent.');
      return;
    }
    // A scanned pharmacy tag names the batch in hand; one that cannot be sold leaves the batch to the bill (the
    // line's own, or first-expiry-first-out).
    const problem = scannedBatchProblem(row.scanned);
    if (problem) {
      notify.warning(`${row.name}: ${problem}`, 'It is sold from the batch the bill shows. Check the strip in hand.');
    }
    const scannedBatchId = row.scanned?.batchId ?? null;
    const existing = cart.find((l) => l.item.itemId === row.itemId);
    if (existing) {
      // One line sells one batch: a tag of another batch is not added to a line that already has one. Another stock row
      // of the line's own lot (the same batch number, expiry and MRP, from another supplier) is the same batch.
      const lineBatch = stock.batches.get(row.itemId)?.find((b) => b.batchId === existing.batchId);
      if (
        scannedBatchId &&
        existing.batchId &&
        existing.batchId !== scannedBatchId &&
        !sameLot(lineBatch, row.scanned)
      ) {
        notify.warning(
          `${row.name} is already on the bill with another batch`,
          `Batch ${row.scanned?.batchNumber} was not added. Sell it on its own bill, or change the line's batch first.`,
        );
        return;
      }
      const next = (parseNumber(existing.quantity) ?? 0) + 1;
      setCart(
        cart.map((l) =>
          l.item.itemId === row.itemId ? { ...l, quantity: String(next), batchId: l.batchId ?? scannedBatchId } : l,
        ),
      );
    } else {
      setCart([...cart, { item: row, quantity: '1', batchId: scannedBatchId }]);
    }
  };
  const updateLine = (itemId: string, patch: Partial<CartLine>) =>
    setCart(cart.map((l) => (l.item.itemId === itemId ? { ...l, ...patch } : l)));

  const reset = () => {
    setCart([]);
    setPatient(null);
    setCustomerKind('walk-in');
    setCustomerName('');
    setCustomerPhone('');
    setB2b(false);
    setBuyerGstin('');
    setBuyerLegalName('');
    setDispatchState('');
    setBuyerAddress('');
    setWithRx(false);
    setRx(EMPTY_RX);
    setDiscount('');
    setConfirmControlled(false);
    setPayments(defaultPayments());
    setPaperSale(NOT_A_PAPER_SALE);
    setSafety(null);
    setSafetyReason('');
    setLaterBatches({});
    setLaterReasons({});
    setShortEntries({});
    setSessionKey((k) => k + 1);
    setDone(null);
    draft.clear();
    setTimeout(() => searchRef.current?.focus(), 50);
  };

  const sell = useMutation({
    mutationFn: () =>
      pharmacyApi.counterSale({
        storeId: storeId!,
        patientId: customerKind === 'patient' ? (patient?.id ?? null) : null,
        customerName: customerKind === 'walk-in' ? customerName.trim() || null : null,
        customerPhone: customerKind === 'walk-in' ? customerPhone.trim() || null : null,
        prescription: rxShown
          ? {
              prescriberName: rx.prescriberName.trim(),
              prescriberRegistrationNumber: rx.registration.trim() || null,
              prescriptionDate: rx.date || null,
              reference: rx.reference.trim() || null,
            }
          : null,
        lines: lines.flatMap((l) =>
          l.plan.allocation.allocations.map((a) => ({
            itemId: l.line.item.itemId,
            quantity: a.quantity,
            batchId: a.batchId,
            laterBatchReason: laterBatchReasonFor(laterBatches, laterReasons, l.line.item.itemId, a.batchId),
            ...shortDatedRequest(l.plan, shortEntries[l.line.item.itemId]),
          })),
        ),
        discountPercent,
        payments: paymentsRequest(resolved),
        confirmControlledDrugs: registerItems.length > 0 && confirmControlled,
        paper: paperSaleOf(paperSale).paper,
        buyer: b2bShown
          ? {
              gstin: buyerGstin.replace(/\s/g, '').toUpperCase(),
              legalName: buyerLegalName.trim(),
              deliveryState: dispatchState || null,
              address: buyerAddress.trim() || null,
            }
          : null,
        ...(safetyBlocked ? { safetyOverrideReason: reasonToSend(true, safetyReason) } : {}),
      }),
    onSuccess: (sale) => {
      setDone(sale);
      draft.clear();
      void queryClient.invalidateQueries({ queryKey: pharmacyKeys.stock });
      void queryClient.invalidateQueries({ queryKey: pharmacyKeys.sales });
      void queryClient.invalidateQueries({ queryKey: pharmacyKeys.dashboard });
      if (prefs.autoPrintReceipt) {
        void queryClient
          .fetchQuery(pharmacyQueries.sale(sale.id))
          .then((detail) => printReceipt(detail, letterhead))
          .catch((error: unknown) => notify.error(error, 'The receipt did not print'));
      }
    },
    onError: (error) => {
      // The allergy and interaction check stopped the sale: what it found is shown, with the reason to give.
      const alerts = isApiError(error) ? dispensingAlertsFromProblem(error.code, error.data) : null;
      if (alerts) {
        setSafety({ key: checkedKey, alerts });
      }
      // A batch named while one that expires earlier has stock: the way out is asked for under the bill.
      const outOfOrder = isApiError(error) ? expiryOrderFromProblem(error.code, error.data) : null;
      if (outOfOrder) {
        setLaterBatches((known) => rememberRefusals(known, outOfOrder));
      }
      if (
        isApiError(error) &&
        (error.code?.startsWith('stock.') ||
          error.code === SHORT_DATED ||
          error.code === 'payment.mismatch' ||
          error.isConflict)
      ) {
        stock.refetch();
      }
      if (isApiError(error) && error.code === 'pharmacy.prescription_required') {
        setWithRx(true);
      }
    },
  });

  const complete = () => {
    if (ready && !sell.isPending) {
      sell.mutate();
    }
  };
  useHotkey('f9', complete, { allowInInputs: true, enabled: ready });
  useHotkey('f2', () => searchRef.current?.focus(), { allowInInputs: true });

  const printAgain = () => {
    if (done) {
      void queryClient
        .fetchQuery(pharmacyQueries.sale(done.id))
        .then((detail) => printReceipt(detail, letterhead))
        .catch((error: unknown) => notify.error(error, 'The receipt did not print'));
    }
  };

  const errorItems = isApiError(sell.error) ? itemsFromErrorData(sell.error.data) : [];
  const paperSaleProblems =
    paperSaleProblemsOf(sell.error) ?? (paperSale.onPaper ? (paperSaleOf(paperSale).problem ?? undefined) : undefined);

  // Leaving the screen or closing the window with unsaved changes asks first (SRS UX-08).
  useLeaveGuard({ dirty: cart.length > 0 && done === null, busy: sell.isPending });

  return (
    <Page>
      <PageHeader
        title="Counter sale"
        subtitle="F2 search or scan · F9 complete the sale. Schedule H, H1 and X medicines need a prescription."
        actions={
          <>
            {working.stores.length > 1 && <WorkingStorePicker working={working} label="Selling from" />}
            {canReturn && (
              <Button icon={<ReceiptRegular />} onClick={() => void navigate({ to: '/pharmacy/sales' })}>
                Returns and reprints
              </Button>
            )}
          </>
        }
      />

      <StoreProblem working={working} kind="pharmacy store" />

      {savedDraft && cart.length === 0 && savedDraft.value.cart.length > 0 && (
        <MessageBar intent="info" icon={<DocumentArrowLeftRegular />}>
          <MessageBarBody>
            An unfinished sale of {savedDraft.value.cart.length} item{savedDraft.value.cart.length === 1 ? '' : 's'}{' '}
            from {formatRelative(new Date(savedDraft.savedAt).toISOString())} was found on this computer.
          </MessageBarBody>
          <MessageBarActions>
            <Button
              onClick={() => {
                setCart(savedDraft.value.cart);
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
          <Section>
            {storeId ? (
              <MedicineSearch
                key={sessionKey}
                storeId={storeId}
                onPick={addItem}
                autoFocus
                inputRef={searchRef}
                disabled={!canSell}
                onNoMatch={(typed) => notify.warning('No medicine found', `Nothing matches "${typed}" in this store.`)}
              />
            ) : (
              <Caption1>Choose the pharmacy store to start selling.</Caption1>
            )}
          </Section>

          <Section title={`Cart${cart.length ? ` (${cart.length})` : ''}`} flush>
            <LineTable
              ariaLabel="Cart"
              rows={lines}
              getRowId={(l) => l.line.item.itemId}
              isFlagged={(l) => l.plan.problems.length > 0}
              empty={
                <EmptyState
                  icon={<CartRegular />}
                  title="The cart is empty"
                  description="Scan a barcode or search by name above. Scanning the same item again adds one more."
                />
              }
              columns={[
                {
                  key: 'item',
                  header: 'Medicine',
                  render: (l) => (
                    <span>
                      <Text weight="semibold">{l.line.item.name}</Text>{' '}
                      <ItemFlags
                        schedule={l.line.item.schedule}
                        isControlled={l.line.item.isControlled}
                        isColdChain={l.line.item.isColdChain}
                      />
                      <Caption1 block className={styles.muted}>
                        {[l.line.item.genericName, l.line.item.strength].filter(Boolean).join(' · ')}
                        {l.line.item.available > 0
                          ? ` · ${formatQty(l.line.item.available, l.line.item.baseUnit)} in stock`
                          : ''}
                      </Caption1>
                      {l.plan.problems.map((problem) => (
                        <Caption1 key={problem} block className={styles.problem}>
                          {problem}
                        </Caption1>
                      ))}
                    </span>
                  ),
                },
                {
                  key: 'qty',
                  header: 'Quantity',
                  width: 120,
                  render: (l) => (
                    <Input
                      className={styles.qty}
                      type="number"
                      min={0}
                      aria-label={`Quantity of ${l.line.item.name}`}
                      value={l.line.quantity}
                      contentAfter={<Caption1>{l.line.item.baseUnit}</Caption1>}
                      onChange={(_, d) => updateLine(l.line.item.itemId, { quantity: d.value })}
                    />
                  ),
                },
                {
                  key: 'batch',
                  header: 'Batch',
                  render: (l) => (
                    <BatchPick
                      batches={l.batches}
                      allocations={l.plan.allocation.allocations}
                      pickedBatchId={l.line.batchId}
                      minimumShelfLifeDays={l.plan.minimumShelfLifeDays}
                      shortExpiryText={(b) => counterExpiryText(l.plan, b)}
                      onPick={(batchId) => updateLine(l.line.item.itemId, { batchId })}
                      unit={l.line.item.baseUnit}
                    />
                  ),
                },
                {
                  key: 'amount',
                  header: 'Amount',
                  align: 'end',
                  width: 110,
                  render: (l) => <span className={styles.money}>{formatInr(l.amount)}</span>,
                },
                {
                  key: 'remove',
                  header: '',
                  width: 44,
                  render: (l) => (
                    <Button
                      appearance="subtle"
                      icon={<DeleteRegular />}
                      aria-label={`Remove ${l.line.item.name}`}
                      onClick={() => {
                        setCart(cart.filter((x) => x.item.itemId !== l.line.item.itemId));
                        setShortEntries(({ [l.line.item.itemId]: _, ...rest }) => rest);
                      }}
                    />
                  ),
                },
              ]}
            />
          </Section>
        </div>

        <aside className={styles.aside}>
          <Section title="Customer">
            <div className={styles.stack}>
              <RadioGroup
                layout="horizontal"
                value={customerKind}
                onChange={(_, d) => setCustomerKind(d.value as typeof customerKind)}
              >
                <Radio value="walk-in" label="Walk-in" />
                <Radio value="patient" label="Registered patient" />
              </RadioGroup>
              {customerKind === 'patient' ? (
                <>
                  <PatientPicker
                    value={patient}
                    onChange={setPatient}
                    hint="Registered patients can pay later (credit) and appear in their medication history."
                  />
                  {patient && <PatientFlagsStrip patientId={patient.id} />}
                </>
              ) : (
                <div className={styles.grid2}>
                  <Field
                    label="Name"
                    required={buyerNeeded}
                    hint={buyerNeeded ? 'Needed for the H1/X register' : undefined}
                  >
                    <Input value={customerName} maxLength={200} onChange={(_, d) => setCustomerName(d.value)} />
                  </Field>
                  <Field
                    label="Mobile"
                    validationState={phoneInvalid ? 'error' : 'none'}
                    validationMessage={phoneInvalid ? '10-digit mobile' : undefined}
                  >
                    <Input
                      type="tel"
                      value={customerPhone}
                      maxLength={14}
                      onChange={(_, d) => setCustomerPhone(d.value)}
                    />
                  </Field>
                </div>
              )}
              {customerKind === 'walk-in' && (
                <Switch
                  checked={b2b}
                  onChange={(_, d) => setB2b(d.checked)}
                  label="B2B invoice (the buyer is registered for GST)"
                />
              )}
              {b2bShown && (
                <>
                  <div className={styles.grid2}>
                    <Field
                      label="Buyer GSTIN"
                      required
                      validationState={gstinInvalid ? 'error' : 'none'}
                      validationMessage={gstinInvalid ? 'Not a valid GSTIN: check each character' : undefined}
                    >
                      <Input
                        value={buyerGstin}
                        maxLength={15}
                        onChange={(_, d) => setBuyerGstin(d.value.toUpperCase())}
                      />
                    </Field>
                    <Field label="Legal name" required>
                      <Input value={buyerLegalName} maxLength={200} onChange={(_, d) => setBuyerLegalName(d.value)} />
                    </Field>
                  </div>
                  <Field label="Buyer's address" hint="With the PIN code: the e-invoice needs it.">
                    <Input value={buyerAddress} maxLength={300} onChange={(_, d) => setBuyerAddress(d.value)} />
                  </Field>
                  <Field
                    label="Dispatched to"
                    hint={
                      interState
                        ? 'Another state: the invoice charges IGST.'
                        : 'Handed over here, or sent within the state: CGST and SGST.'
                    }
                  >
                    <Select value={dispatchState} onChange={(_, d) => setDispatchState(d.value)}>
                      <option value="">Handed over at the counter</option>
                      {Object.entries(GST_STATES).map(([code, name]) => (
                        <option key={code} value={code}>
                          {name} ({code})
                        </option>
                      ))}
                    </Select>
                  </Field>
                </>
              )}
            </div>
          </Section>

          {canSell && (
            <Section title="Paper sale">
              <PaperSaleFields value={paperSale} onChange={setPaperSale} problems={paperSaleProblems} />
            </Section>
          )}

          <Section
            title="Prescription"
            description={rxNeeded ? `Required for ${rxItems.join(', ')}` : 'Only for prescription-only medicines'}
          >
            <div className={styles.stack}>
              {!rxNeeded && (
                <Switch
                  checked={withRx}
                  onChange={(_, d) => setWithRx(d.checked)}
                  label="Sold against a prescription"
                />
              )}
              {rxShown && (
                <>
                  <Field label="Prescriber" required>
                    <Input
                      value={rx.prescriberName}
                      maxLength={200}
                      placeholder="Dr. name"
                      onChange={(_, d) => setRx({ ...rx, prescriberName: d.value })}
                    />
                  </Field>
                  <div className={styles.grid2}>
                    <Field label="Registration no.">
                      <Input
                        value={rx.registration}
                        maxLength={64}
                        onChange={(_, d) => setRx({ ...rx, registration: d.value })}
                      />
                    </Field>
                    <Field label="Prescription date">
                      <Input
                        type="date"
                        max={todayIso()}
                        value={rx.date}
                        onChange={(_, d) => setRx({ ...rx, date: d.value })}
                      />
                    </Field>
                  </div>
                  <Field label="Prescription reference">
                    <Input
                      value={rx.reference}
                      maxLength={64}
                      placeholder="Rx number on the paper, if any"
                      onChange={(_, d) => setRx({ ...rx, reference: d.value })}
                    />
                  </Field>
                </>
              )}
            </div>
          </Section>

          {registerItems.length > 0 && (
            <Section className={styles.controlled}>
              <MessageBar intent="warning" layout="multiline" icon={<ShieldKeyholeRegular />}>
                <MessageBarBody>
                  <MessageBarTitle>Controlled medicines</MessageBarTitle>
                  {registerItems.join(', ')} go into the register with the buyer and the prescriber.
                </MessageBarBody>
              </MessageBar>
              <Checkbox
                checked={confirmControlled}
                onChange={(_, d) => setConfirmControlled(d.checked === true)}
                label="I have seen the original prescription and checked the buyer"
              />
            </Section>
          )}

          <Section title="Bill">
            <div className={styles.stack}>
              <Field
                label="Discount %"
                hint={`Up to the hospital limit (usually ${DEFAULT_MAX_DISCOUNT_PERCENT}%)`}
                validationState={discountInvalid ? 'error' : 'none'}
                validationMessage={discountInvalid ? 'Enter 0 to 100' : undefined}
              >
                <Input
                  type="number"
                  min={0}
                  max={100}
                  value={discount}
                  placeholder="0"
                  onChange={(_, d) => setDiscount(d.value)}
                />
              </Field>
              <BillSummary totals={totals} discountPercent={discountPercent} interState={interState} />
              <PaymentPanel
                key={sessionKey}
                bill={totals.net}
                drafts={payments}
                onChange={setPayments}
                resolved={resolved}
                check={paymentCheck}
                creditAllowed={creditAllowed}
                disabled={!canSell}
                patientId={customerKind === 'patient' ? (patient?.id ?? null) : null}
              />
            </div>
          </Section>

          <Section>
            <div className={styles.stack}>
              <DispensingSafetyReview
                alerts={safetyShown}
                reason={safetyReason}
                onReasonChange={setSafetyReason}
                what={SELLING_ANYWAY}
                disabled={!canSell || sell.isPending}
              />
              <LaterBatchReview
                refusals={laterRefusals}
                reasons={laterReasons}
                onReasonChange={(key, reason) => setLaterReasons((known) => ({ ...known, [key]: reason }))}
                onPickInOrder={(refusal) =>
                  setCart(
                    cart.map((l) =>
                      l.item.itemId === refusal.itemId && l.batchId === refusal.batchId ? { ...l, batchId: null } : l,
                    ),
                  )
                }
                disabled={!canSell || sell.isPending}
              />
              <ShortDatedReview
                lines={lines
                  .filter((l) => l.plan.shortDated.length > 0)
                  .map((l) => ({
                    key: l.line.item.itemId,
                    itemName: l.line.item.name,
                    batches: l.plan.shortDated,
                    courseDays: null,
                  }))}
                entries={shortEntries}
                onChange={(key, entry) => setShortEntries((known) => ({ ...known, [key]: entry }))}
                fromPaper={paperSale.onPaper}
                disabled={!canSell || sell.isPending}
              />
              {checkable && safetyCheck.isError && (
                <Caption1>
                  The allergy and interaction check could not be run now. It runs again when you sell.
                </Caption1>
              )}
              {sell.error &&
                !(
                  isApiError(sell.error) && [DISPENSING_SAFETY_BLOCK, EXPIRY_ORDER].includes(sell.error.code ?? '')
                ) && (
                  <MessageBar intent="error" layout="multiline">
                    <MessageBarBody>
                      <MessageBarTitle>{isApiError(sell.error) ? sell.error.title : 'Not saved'}</MessageBarTitle>
                      {isApiError(sell.error) && sell.error.code === 'payment.mismatch'
                        ? `${sell.error.userMessage} The bill has been refreshed: check it and the payment, then try again.`
                        : isApiError(sell.error)
                          ? sell.error.userMessage
                          : 'Nothing was saved. Try again.'}
                      {errorItems.length > 0 && <div>Items: {errorItems.join(', ')}</div>}
                    </MessageBarBody>
                  </MessageBar>
                )}
              {cart.length > 0 && blockers.length > 0 && (
                <div>
                  {blockers.slice(0, 4).map((b) => (
                    <Caption1 key={b} block className={styles.problem}>
                      {b}
                    </Caption1>
                  ))}
                </div>
              )}
              <Button
                appearance="primary"
                size="large"
                icon={sell.isPending ? <Spinner size="tiny" aria-hidden /> : <CheckmarkCircleRegular />}
                disabled={!ready || sell.isPending}
                onClick={complete}
                aria-keyshortcuts="F9"
              >
                Complete sale {formatInr(totals.net)} (F9)
              </Button>
              <div className={styles.row}>
                <Switch
                  checked={prefs.autoPrintReceipt}
                  onChange={(_, d) => setPrefs({ autoPrintReceipt: d.checked })}
                  label="Print receipt automatically"
                />
                {cart.length > 0 && (
                  <Button appearance="subtle" onClick={reset}>
                    Clear
                  </Button>
                )}
              </div>
            </div>
          </Section>
        </aside>
      </div>

      <Dialog open={done !== null} onOpenChange={(_, d) => !d.open && reset()}>
        <DialogSurface style={{ maxWidth: 460 }}>
          <DialogBody>
            <DialogTitle>Sale complete</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div className={styles.done} role="status">
                <CheckmarkCircleRegular fontSize={40} color={tokens.colorPaletteGreenForeground1} />
                <Caption1>Invoice {done?.invoiceNumber}</Caption1>
                <span className={styles.big}>{formatInr(done?.netAmount)}</span>
                <Caption1>
                  Paid {formatInr(done?.paidAmount)}
                  {done && done.dueAmount > 0 ? ` · ${formatInr(done.dueAmount)} due` : ''}
                </Caption1>
              </div>
              <DispensingSafetyFindings alerts={done?.safetyAlerts} />
            </DialogContent>
            <DialogActions fluid>
              <Button icon={<PrintRegular />} onClick={printAgain}>
                Print receipt
              </Button>
              <Button appearance="primary" onClick={reset} autoFocus>
                New sale
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
    </Page>
  );
}
