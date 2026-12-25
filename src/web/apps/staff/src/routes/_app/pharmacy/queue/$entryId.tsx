import {
  Badge,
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
  Menu,
  MenuItem,
  MenuList,
  MenuPopover,
  MenuTrigger,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Spinner,
  Switch,
  Text,
  Textarea,
  tokens,
  Tooltip,
  useRestoreFocusTarget,
} from '@fluentui/react-components';
import {
  ArrowRepeatAllRegular,
  ArrowSwapRegular,
  CheckmarkCircleRegular,
  DismissCircleRegular,
  MoreHorizontalRegular,
  PrintRegular,
  ShieldKeyholeRegular,
  TagRegular,
  WarningRegular,
} from '@fluentui/react-icons';
import {
  formatDateOnly,
  formatDateTime,
  formatInr,
  formatRelative,
  isApiError,
  todayIso,
  useHotkey,
  useRealtimeEvent,
  useSession,
} from '@hc360/core';
import {
  EmptyState,
  ErrorState,
  LoadingState,
  Page,
  Section,
  StatusBadge,
  useLeaveGuard,
  useNotify,
  useUnsavedChanges,
  useValuesChanged,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute, useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { useLetterhead } from '@/lib/letterhead';
import { usePermission } from '@/lib/permissions';
import { AuthorizeRefillsDialog } from '@/modules/pharmacy/AuthorizeRefillsDialog';
import { CloseEntryDialog } from '@/modules/pharmacy/CloseEntryDialog';
import { PatientBannerWithFlags } from '@/modules/emr/PatientBannerWithFlags';
import { OutpatientStepStatus } from '@/modules/front-office/OutpatientStepStatus';
import { outpatientStepKeys } from '@/modules/front-office/outpatientSteps';
import { sumNumbers } from '@/modules/inventory/decimal';
import type { BatchStock } from '@/modules/inventory/api';
import { dispensingShelfLifeDays, usableQuantity } from '@/modules/inventory/fefo';
import { addDays, formatQty, parseNumber } from '@/modules/inventory/format';
import { workflowTone, type DrugSchedule } from '@/modules/inventory/labels';
import { LineTable } from '@/modules/inventory/LineTable';
import { WorkingStorePicker, StoreProblem } from '@/modules/inventory/StorePicker';
import { ItemFlags } from '@/modules/inventory/StockBits';
import { useWorkingStore } from '@/modules/inventory/stores';
import {
  dispensingSafetyQueries,
  pharmacyApi,
  pharmacyKeys,
  pharmacyQueries,
  type DispenseLineRequest,
  type IpIssueLineInput,
  type PharmacySaleCreated,
  type PharmacyStockRow,
  type QueueEntryDetail,
  type QueueLineDto,
} from '@/modules/pharmacy/api';
import { BatchPick } from '@/modules/pharmacy/BatchPick';
import { BillSummary } from '@/modules/pharmacy/BillSummary';
import { DispensedOnPaperDialog } from '@/modules/pharmacy/DispensedOnPaperDialog';
import { NOT_A_PAPER_SALE, paperSaleOf, paperSaleProblemsOf, type PaperSaleEntry } from '@/modules/pharmacy/paperSale';
import { PaperSaleFields } from '@/modules/pharmacy/PaperSaleFields';
import {
  DEFAULT_MAX_DISCOUNT_PERCENT,
  useCounterPrefs,
  useItemMaster,
  usePharmacyBatches,
} from '@/modules/pharmacy/counter';
import {
  controlledItems,
  evaluateSubstitution,
  itemsFromErrorData,
  planWardIssue,
  shortDatedText,
  substitutionProblems,
  substitutionWithForm,
  suggestedQuantity,
  wardUsableQuantity,
  wardShelfLifeDays,
  type BatchIssuePlan,
  type ShortDatedBatch,
  type WardIssuePlan,
  type SubstitutionKind,
} from '@/modules/pharmacy/dispense';
import { MedicineSearch } from '@/modules/pharmacy/MedicineSearch';
import {
  counterExpiryText,
  counterUsableQuantity,
  courseDaysOf,
  daysSincePaper,
  planCounterIssue,
  SHORT_DATED,
  shortDatedProblem,
  shortDatedRequest,
  type CounterIssuePlan,
  type ShortDatedEntry,
} from '@/modules/pharmacy/shortDated';
import { ShortDatedReview } from '@/modules/pharmacy/ShortDatedReview';
import { PaymentPanel } from '@/modules/pharmacy/PaymentPanel';
import { ScanCheck } from '@/modules/pharmacy/ScanCheck';
import { scannedBatchProblem } from '@/modules/pharmacy/tags';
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
  FORM_MISMATCH,
  formMismatchFromProblem,
  overrideReasonProblem,
  reasonToSend,
  type FormMismatch,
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
  type ExpiryOrderRefusal,
  type ExpiryOrderRefusals,
} from '@/modules/pharmacy/expiryOrder';
import { SafetyOverrides } from '@/modules/pharmacy/SafetyOverrides';
import { unacknowledgedOverrides } from '@/modules/pharmacy/overrideAcknowledgement';
import { ipIssueAmount, priceSaleLine, saleTotals, type SaleLinePrice } from '@/modules/pharmacy/pricing';
import { directionsText, printIpIssueSlip, printLabels, printReceipt, type DrugLabel } from '@/modules/pharmacy/print';
import { ShortDatedDialog } from '@/modules/pharmacy/ShortDatedDialog';

export const Route = createFileRoute('/_app/pharmacy/queue/$entryId')({
  validateSearch: (s: Record<string, unknown>): { ip?: boolean } => ({
    ip: s.ip === true || s.ip === 'true' ? true : undefined,
  }),
  component: EntryPage,
});

const useStyles = makeStyles({
  scan: { padding: '12px 16px 8px', maxWidth: '460px' },
  layout: {
    display: 'grid',
    gridTemplateColumns: 'minmax(0, 1fr) 380px',
    gap: '16px',
    alignItems: 'start',
    '@media (max-width: 1180px)': { gridTemplateColumns: 'minmax(0, 1fr)' },
  },
  main: { display: 'flex', flexDirection: 'column', gap: '16px', minWidth: 0 },
  aside: { display: 'flex', flexDirection: 'column', gap: '16px', position: 'sticky', top: '76px' },
  facts: {
    display: 'flex',
    gap: '6px 18px',
    flexWrap: 'wrap',
    alignItems: 'center',
    color: tokens.colorNeutralForeground2,
  },
  // As wide as its column: the column keeps 220 px and the table scrolls sideways below that. A minimum here instead
  // let the medicine run over the stock and the quantity beside it (15 Dec 2026).
  drug: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  problem: { color: tokens.colorPaletteRedForeground1 },
  qty: { width: '72px' },
  amount: { fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap' },
  controlled: { borderLeft: `4px solid ${tokens.colorPaletteRedBorder2}` },
  footer: { display: 'flex', flexDirection: 'column', gap: '8px' },
  done: { display: 'flex', flexDirection: 'column', alignItems: 'center', gap: '6px', textAlign: 'center' },
  big: {
    fontSize: tokens.fontSizeHero800,
    lineHeight: tokens.lineHeightHero800,
    fontWeight: tokens.fontWeightBold,
    color: tokens.colorBrandForeground1,
  },
  row: { display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' },
  formOverride: { display: 'flex', flexDirection: 'column', gap: '6px', marginTop: '8px' },
});

/** Opens one prescription for dispensing (OP) or issue to the ward (IP). */
function EntryPage() {
  const { entryId } = Route.useParams();
  const search = Route.useSearch();
  const opStore = useWorkingStore('pharmacy-op', { type: 'Pharmacy' });
  const ipStore = useWorkingStore('pharmacy-ip', { type: 'Pharmacy' });
  const [inpatientKnown, setInpatientKnown] = useState<boolean | null>(null);
  const inpatient = inpatientKnown ?? search.ip === true;
  const working = inpatient ? ipStore : opStore;
  const entry = useQuery({
    ...pharmacyQueries.entry(entryId, working.storeId),
    enabled: !working.loading,
    // Keep showing this prescription while the store changes, but never another patient's prescription.
    placeholderData: (previous) => (previous?.id === entryId ? previous : undefined),
  });

  // The queue link says OP or IP; a deep link finds out from the entry itself (then the store scope follows).
  if (entry.data && entry.data.id === entryId && entry.data.isInpatient !== inpatient) {
    setInpatientKnown(entry.data.isInpatient);
  }

  if (entry.isLoading || (!entry.data && working.loading)) {
    return <LoadingState label="Opening the prescription…" />;
  }
  if (entry.error && !entry.data) {
    return (
      <Page maxWidth={900}>
        <ErrorState error={entry.error} onRetry={() => void entry.refetch()} />
      </Page>
    );
  }
  if (!entry.data) {
    return null;
  }
  return (
    <EntryScreen
      key={`${entryId}:${working.storeId ?? 'none'}`}
      entry={entry.data}
      working={working}
      refreshing={entry.isFetching}
    />
  );
}

interface SubstituteChoice {
  itemId: string;
  name: string;
  genericName: string | null;
  strength: string | null;
  schedule: DrugSchedule | null;
  isControlled: boolean;
  baseUnit: string | null;
}

interface LineChoice {
  quantity?: string;
  batchId?: string | null;
  substitute?: SubstituteChoice | null;
  reason?: string;
  consent?: boolean;
  /** The clinical reason for giving a substitute of another dosage form or release, once the server asked for one. */
  formReason?: string;
}

/** What giving another dosage form or release is, in words, for the reason the pharmacist gives. */
const GIVING_ANOTHER_FORM = 'giving another dosage form or release';

/** What dispensing over the allergy and interaction check is, in words: a refill, or a prescription dispensed late. */
const dispensingAnyway = (refill: boolean) => (refill ? 'dispensing the refill anyway' : 'dispensing it anyway');

interface LinePlan {
  line: QueueLineDto;
  choice: LineChoice;
  item: SubstituteChoice | null;
  kind: SubstitutionKind;
  /**
   * The server refused this line's product for its dosage form or release: the clinical reason is asked for, and the line
   * is a substitution (its reason and the prescriber's consent too), even for a brand of the generic prescribed.
   */
  formMismatch: FormMismatch | null;
  minDays: number;
  quantity: number;
  quantityText: string;
  usable: number | null;
  batches: BatchStock[] | undefined;
  /** The item's schedule and NDPS flag, from the drug master once it is read. */
  schedule: DrugSchedule | null;
  isControlled: boolean;
  plan: (BatchIssuePlan & Partial<Pick<WardIssuePlan, 'shortDated'>>) | null;
  /** The plan of a line dispensed at the OP counter, with the short-dated batches that need a reason; null for the ward. */
  counter: CounterIssuePlan | null;
  problems: string[];
  priced: SaleLinePrice[];
  amount: number;
}

type Done =
  | { kind: 'sale'; sale: PharmacySaleCreated; labels: DrugLabel[] }
  | { kind: 'issue'; id: string; number: string; total: number; labels: DrugLabel[] };

/**
 * The prescribed item as far as the line knows it. Its schedule and NDPS flag are the drug master's, as the queue
 * carries them, so a pharmacist who cannot read the catalogue still sees them; the line's `isControlledDrug` covers
 * Schedule H1 and X as well as NDPS, so it does not make ceftriaxone (H1) a narcotic.
 */
function prescribedItem(line: QueueLineDto): SubstituteChoice | null {
  return line.drugItemId
    ? {
        itemId: line.drugItemId,
        name: line.drugName,
        genericName: line.genericName,
        strength: line.strength,
        schedule: line.schedule,
        isControlled: line.isNdps,
        baseUnit: null,
      }
    : null;
}

function EntryScreen({
  entry,
  working,
  refreshing,
}: {
  entry: QueueEntryDetail;
  working: ReturnType<typeof useWorkingStore>;
  refreshing: boolean;
}) {
  const styles = useStyles();
  // Closing a dialog opened from the menu returns focus to the menu button.
  const restoreFocusTarget = useRestoreFocusTarget();
  const notify = useNotify();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const letterhead = useLetterhead();
  const [prefs, setPrefs] = useCounterPrefs();
  const facilityId = useSession((s) => s.user?.facilityId);
  const canDispense = usePermission(entry.isInpatient ? P.ipIssue : P.dispense);
  const canClose = usePermission([P.dispense, P.ipIssue]);
  // A line signed over a blocking safety alert is acknowledged by a pharmacist (pharmacy.dispense) before it goes out.
  const canAcknowledge = usePermission(P.dispense);
  const canRefill = usePermission(P.refills);
  const storeId = working.storeId;

  const [choices, setChoices] = useState<Record<string, LineChoice>>({});
  const [discount, setDiscount] = useState('');
  const [notes, setNotes] = useState('');
  const [confirmControlled, setConfirmControlled] = useState(false);
  const [payments, setPayments] = useState<PaymentDraft[]>(defaultPayments);
  const [substituting, setSubstituting] = useState<QueueLineDto | null>(null);
  const [dialog, setDialog] = useState<'close' | 'on-paper' | 'authorize' | 'request-refill' | null>(null);
  // A sale written on paper while HC360 was down: the number and the time on it.
  const [paperSale, setPaperSale] = useState<PaperSaleEntry>(NOT_A_PAPER_SALE);
  const [done, setDone] = useState<Done | null>(null);
  // An issue to the ward from batches that do not last the days it supplies goes out only with a reason (review finding PH-3).
  const [askingShortReason, setAskingShortReason] = useState(false);
  const [changedElsewhere, setChangedElsewhere] = useState(false);
  // What the allergy and interaction check refused the dispensing with (for the products chosen then), and the pharmacist's
  // reason for going ahead over what it found.
  const [safetyRefusal, setSafetyRefusal] = useState<KeyedAlerts | null>(null);
  const [safetyReason, setSafetyReason] = useState('');
  // Products the server refused for their dosage form or release, by line (and the product, which another choice clears).
  const [formMismatches, setFormMismatches] = useState<Record<string, FormMismatch & { itemId: string }>>({});
  // Batches the server refused because one of the medicine that expires earlier has stock, and the reasons given for them.
  const [laterBatches, setLaterBatches] = useState<ExpiryOrderRefusals>({});
  const [laterReasons, setLaterReasons] = useState<Record<string, string>>({});
  // The reason (and the days, where the prescription has none) for a line with only short-dated stock, by line.
  const [shortEntries, setShortEntries] = useState<Record<string, ShortDatedEntry>>({});

  const open = entry.status === 'Pending' || entry.status === 'PartiallyDispensed';
  const openLines = entry.lines.filter((l) => l.status === 'Pending' || l.status === 'PartiallyDispensed');
  const effective = (line: QueueLineDto) => {
    const choice = choices[line.id];
    return choice?.substitute !== undefined && choice.substitute !== null ? choice.substitute : prescribedItem(line);
  };
  const itemIds = Array.from(
    new Set(
      openLines
        .map(effective)
        .filter((i): i is SubstituteChoice => i !== null)
        .map((i) => i.itemId),
    ),
  );
  const stock = usePharmacyBatches(open ? storeId : null, itemIds);
  const master = useItemMaster(itemIds);
  // The victim of a sexual offence or an acid attack is treated free of cost (BNSS 2023 s.397): the medicines are given.
  const free = !entry.isInpatient && Boolean(entry.freeTreatmentReason);
  const discountPercent = entry.isInpatient ? 0 : free ? 100 : (parseNumber(discount) ?? 0);

  const paperDaysAgo = daysSincePaper(paperSaleOf(paperSale).paper?.at, todayIso());
  const plans: LinePlan[] = openLines.map((line) => {
    const choice = choices[line.id] ?? {};
    const item = effective(line);
    // As the server asks: to the ward, the days the quantity issued covers of the course, up to a week; in a sale entered from
    // paper, the course up to 30 days. A dispensing made now takes stock that is not short-dated (planCounterIssue).
    const daysFor = (issued: number) =>
      entry.isInpatient
        ? wardShelfLifeDays(line.durationDays, line.requestedQuantity, issued)
        : dispensingShelfLifeDays(line.durationDays);
    const batches = item ? stock.batches.get(item.itemId) : undefined;
    const courseDays = line.durationDays > 0 ? line.durationDays : courseDaysOf(shortEntries[line.id]);
    const usable = batches
      ? entry.isInpatient
        ? wardUsableQuantity(batches, daysFor(line.remainingQuantity), line.remainingQuantity)
        : paperSale.onPaper
          ? usableQuantity(batches, daysFor(line.remainingQuantity))
          : counterUsableQuantity(batches, courseDays)
      : null;
    const suggested = usable === null ? line.remainingQuantity : suggestedQuantity(line.remainingQuantity, usable);
    const quantityText = choice.quantity ?? String(suggested);
    const quantity = parseNumber(quantityText) ?? 0;
    const minDays = daysFor(quantity);
    const refused = formMismatches[line.id];
    const formMismatch = refused && item && refused.itemId === item.itemId ? refused : null;
    const kind: SubstitutionKind = item
      ? substitutionWithForm(
          evaluateSubstitution(line.drugItemId, line.genericName, line.strength, item),
          formMismatch !== null,
        )
      : 'none';
    const formProblem = formMismatch ? overrideReasonProblem(choice.formReason ?? '', GIVING_ANOTHER_FORM) : null;
    const detail = item ? master.items.get(item.itemId) : undefined;
    const unit = item ? (detail?.baseUnit ?? item.baseUnit) : null;
    const wanted = { quantity, remaining: line.remainingQuantity, batchId: choice.batchId ?? null };
    const counter =
      item && quantity > 0 && !entry.isInpatient
        ? planCounterIssue(
            {
              ...wanted,
              courseDays,
              paper: paperSale.onPaper ? { daysAgo: paperDaysAgo, shelfLifeDays: minDays } : null,
            },
            batches,
            unit,
          )
        : null;
    const ward =
      item && quantity > 0 && entry.isInpatient
        ? planWardIssue({ ...wanted, minimumShelfLifeDays: minDays }, batches, unit)
        : null;
    // Only the ward's short-dated batches are the plan's: the counter's ask for their reason beside the bill.
    const plan: LinePlan['plan'] = counter
      ? { allocation: counter.allocation, problems: counter.problems, pending: counter.pending }
      : ward;
    const problems =
      quantity > 0
        ? [
            ...(item ? [] : ['Choose the product to give: this line has no item from the drug master.']),
            ...(plan?.problems ?? []),
            ...substitutionProblems(kind, choice.reason ?? '', choice.consent ?? false),
            ...(formProblem ? [formProblem] : []),
          ]
        : [];
    const gstRate = detail?.gstRate ?? null;
    const priced =
      plan && !entry.isInpatient
        ? plan.allocation.allocations.map((a) =>
            priceSaleLine(
              batches?.find((b) => b.batchId === a.batchId)?.mrp ?? 0,
              a.quantity,
              gstRate,
              discountPercent,
            ),
          )
        : [];
    const amount = entry.isInpatient
      ? sumNumbers(
          (plan?.allocation.allocations ?? []).map((a) =>
            ipIssueAmount(a.quantity, batches?.find((b) => b.batchId === a.batchId)?.mrp ?? 0),
          ),
        )
      : sumNumbers(priced.map((p) => p.net));
    return {
      line,
      choice,
      item,
      kind,
      formMismatch,
      minDays,
      quantity,
      quantityText,
      usable,
      batches,
      schedule: detail?.schedule ?? item?.schedule ?? null,
      isControlled: detail?.isControlled ?? item?.isControlled ?? false,
      plan,
      counter,
      problems,
      priced,
      amount,
    };
  });

  const active = plans.filter((p) => p.quantity > 0);
  const pending = active.some((p) => p.plan?.pending);
  const overridesWaiting = unacknowledgedOverrides(active.map((p) => p.line)).length > 0;
  const problems = active.flatMap((p) => p.problems.map((problem) => `${p.item?.name ?? p.line.drugName}: ${problem}`));
  // A batch refused for expiry order stands while a line names it: pick in expiry order, or give the reason for it.
  const laterRefusals = refusalsInPlay(
    laterBatches,
    active.flatMap((p) =>
      p.item ? (p.plan?.allocation.allocations ?? []).map((a) => ({ itemId: p.item!.itemId, batchId: a.batchId })) : [],
    ),
  );
  const laterProblems = laterRefusals.flatMap(
    (r) => laterBatchReasonProblem(r, laterReasons[expiryOrderKey(r.itemId, r.batchId)]) ?? [],
  );
  const shortDated: { itemName: string; batch: ShortDatedBatch }[] = active.flatMap((p) =>
    (p.plan?.shortDated ?? []).map((batch) => ({ itemName: p.item?.name ?? p.line.drugName, batch })),
  );
  // At the counter, a line with only short-dated stock goes with the pharmacist's reason, or not at all.
  const counterShort = active.filter((p) => (p.counter?.shortDated.length ?? 0) > 0);
  const counterShortWaiting = counterShort.some(
    (p) =>
      shortDatedProblem(
        p.item?.name ?? p.line.drugName,
        shortEntries[p.line.id],
        !paperSale.onPaper && !(p.line.durationDays > 0),
      ) !== null,
  );
  const totals = saleTotals(active.flatMap((p) => p.priced));
  const ipTotal = sumNumbers(active.map((p) => p.amount));
  const controlled = controlledItems(
    active.map((p) => ({
      name: p.item?.name ?? p.line.drugName,
      schedule: p.schedule,
      isControlled: p.isControlled,
      lineIsControlled: p.line.isControlledDrug,
    })),
  );
  const resolved = resolvePayments(totals.net, payments);
  const paymentCheck = checkPayments(totals.net, resolved, true);
  const discountInvalid = discountPercent < 0 || discountPercent > 100;
  // The allergy and interaction check of the products chosen, before the dispensing: the server answers whether it checks
  // this dispensing (a refill, a prescription dispensed more than a day after it was signed) and what it finds. What stops
  // it asks for the reason; warnings are shown, and need none.
  const safetyLines =
    open && canDispense && !entry.isInpatient
      ? active.filter((p) => p.item).map((p) => ({ queueLineId: p.line.id, itemId: p.item!.itemId }))
      : [];
  // A sale entered from paper is checked to the time on the paper, as the server's dispensing does, not to now.
  const paperAt = paperSale.onPaper ? paperSaleOf(paperSale).paper?.at : undefined;
  const safetyKey = JSON.stringify([safetyLines, paperAt ?? null]);
  const safetyCheck = useQuery({
    ...dispensingSafetyQueries.dispensing(entry.id, safetyLines, paperAt),
    enabled: safetyLines.length > 0,
  });
  const safetyShown = safetyLines.length > 0 ? alertsToShow(safetyRefusal, safetyKey, safetyCheck.data) : [];
  const safetyBlocked = safetyShown.some((a) => a.isBlocking);
  const dispensingAnywayWords = dispensingAnyway(entry.refillOfEntryId !== null);
  const safetyProblem = safetyBlocked ? overrideReasonProblem(safetyReason, dispensingAnywayWords) : null;
  const ready =
    open &&
    canDispense &&
    Boolean(storeId) &&
    active.length > 0 &&
    !pending &&
    !overridesWaiting &&
    problems.length === 0 &&
    laterProblems.length === 0 &&
    !counterShortWaiting &&
    (controlled.length === 0 || confirmControlled) &&
    !(safetyLines.length > 0 && safetyCheck.isLoading) &&
    safetyProblem === null &&
    (entry.isInpatient || free || (paymentCheck.ok && !discountInvalid)) &&
    (entry.isInpatient || paperSaleOf(paperSale).problem === null);

  const setChoice = (lineId: string, patch: Partial<LineChoice>) =>
    setChoices((prev) => ({ ...prev, [lineId]: { ...prev[lineId], ...patch } }));

  // The lines naming a batch refused for expiry order take their batches in that order (first expiry first out) instead.
  const pickInExpiryOrder = (refusal: ExpiryOrderRefusal) => {
    for (const p of plans) {
      if (
        p.item?.itemId === refusal.itemId &&
        (p.plan?.allocation.allocations ?? []).some((a) => a.batchId === refusal.batchId)
      ) {
        setChoice(p.line.id, { batchId: null });
      }
    }
  };

  // A scanned strip or pharmacy tag (INT-BAR): is it on this prescription, and which batch is in hand?
  const checkScanned = (row: PharmacyStockRow) => {
    const lines = plans.filter((p) => p.item?.itemId === row.itemId && p.quantity > 0);
    if (lines.length === 0) {
      notify.warning(
        `${row.name} is not being given on this prescription`,
        'Check the medicine in hand against the prescription.',
      );
      return;
    }
    if (!row.scanned) {
      notify.success(`${row.name} is on this prescription`);
      return;
    }
    const problem = scannedBatchProblem(row.scanned);
    if (problem) {
      notify.warning(`${row.name}: ${problem}`, 'Pick another batch, or put this one aside.');
      return;
    }
    for (const p of lines) {
      setChoice(p.line.id, { batchId: row.scanned.batchId });
    }
    notify.success(`${row.name}: batch ${row.scanned.batchNumber} picked`);
  };

  const buildLabels = (): DrugLabel[] =>
    active
      .filter((p) => p.plan)
      .map((p) => {
        const allocations = p.plan?.allocation.allocations ?? [];
        const expiries = allocations
          .map((a) => a.expiryDate)
          .filter((d): d is string => Boolean(d))
          .sort();
        return {
          patientName: entry.patient.fullName,
          drugName: p.item?.name ?? p.line.drugName,
          quantity: p.quantity,
          unit: p.item ? (master.items.get(p.item.itemId)?.baseUnit ?? null) : null,
          directions: directionsText(p.line),
          batchNumber: allocations.map((a) => a.batchNumber).join(', '),
          expiryDate: expiries[0] ?? null,
          dispensedOn: todayIso(),
        };
      });

  const refreshAll = () => {
    void queryClient.invalidateQueries({ queryKey: pharmacyKeys.queue });
    void queryClient.invalidateQueries({ queryKey: pharmacyKeys.stock });
    void queryClient.invalidateQueries({ queryKey: pharmacyKeys.dashboard });
    void queryClient.invalidateQueries({ queryKey: pharmacyKeys.sales });
    void queryClient.invalidateQueries({ queryKey: pharmacyKeys.ward });
    // Dispensing is the visit's pharmacy step.
    if (entry.visitId) {
      void queryClient.invalidateQueries({ queryKey: outpatientStepKeys.visit(entry.visitId) });
    }
  };

  const submit = useMutation({
    mutationFn: async ({
      labels,
      shortExpiryReason = null,
    }: {
      labels: DrugLabel[];
      shortExpiryReason?: string | null;
    }): Promise<Done> => {
      if (!storeId) {
        throw new Error('No store');
      }
      if (entry.isInpatient) {
        const lines: IpIssueLineInput[] = active.flatMap((p) =>
          (p.plan?.allocation.allocations ?? []).map((a) => ({
            itemId: p.item!.itemId,
            quantity: a.quantity,
            batchId: a.batchId,
            wardIndentLineId: null,
            queueLineId: p.line.id,
            substitutionReason: p.kind === 'substitution' ? (p.choice.reason ?? '').trim() : null,
            prescriberConsent: p.kind === 'substitution' && Boolean(p.choice.consent),
            ...(p.formMismatch ? { formOverrideReason: reasonToSend(true, p.choice.formReason ?? '') } : {}),
            laterBatchReason: laterBatchReasonFor(laterBatches, laterReasons, p.item!.itemId, a.batchId),
          })),
        );
        const issued = await pharmacyApi.issueToWard({
          storeId,
          wardIndentId: null,
          queueEntryId: entry.id,
          patientId: null,
          admissionId: null,
          visitId: null,
          lines,
          confirmControlledDrugs: controlled.length > 0 && confirmControlled,
          shortExpiryReason,
        });
        return { kind: 'issue', id: issued.id, number: issued.number, total: issued.totalAmount, labels };
      }
      const lines: DispenseLineRequest[] = active.flatMap((p) =>
        (p.plan?.allocation.allocations ?? []).map((a) => ({
          queueLineId: p.line.id,
          itemId: p.item!.itemId,
          quantity: a.quantity,
          batchId: a.batchId,
          substitutionReason: p.kind === 'substitution' ? (p.choice.reason ?? '').trim() : null,
          prescriberConsent: p.kind === 'substitution' && Boolean(p.choice.consent),
          ...(p.formMismatch ? { formOverrideReason: reasonToSend(true, p.choice.formReason ?? '') } : {}),
          laterBatchReason: laterBatchReasonFor(laterBatches, laterReasons, p.item!.itemId, a.batchId),
          ...shortDatedRequest(p.counter, shortEntries[p.line.id]),
        })),
      );
      const sale = await pharmacyApi.dispense(entry.id, {
        storeId,
        lines,
        counsellingNotes: notes.trim() || null,
        discountPercent: free ? 0 : discountPercent,
        payments: free ? [] : paymentsRequest(resolved),
        confirmControlledDrugs: controlled.length > 0 && confirmControlled,
        paper: paperSaleOf(paperSale).paper,
        ...(safetyBlocked ? { safetyOverrideReason: reasonToSend(true, safetyReason) } : {}),
      });
      return { kind: 'sale', sale, labels };
    },
    onSuccess: (result) => {
      setAskingShortReason(false);
      setDone(result);
      refreshAll();
      if (result.kind === 'sale' && prefs.autoPrintReceipt) {
        void queryClient
          .fetchQuery(pharmacyQueries.sale(result.sale.id))
          .then((detail) => printReceipt(detail, letterhead))
          .catch((error: unknown) => notify.error(error, 'The receipt did not print'));
      }
      if (prefs.autoPrintLabels) {
        void printLabels(result.labels, letterhead.name).catch((error: unknown) =>
          notify.error(error, 'The labels did not print'),
        );
      }
    },
    onError: (error) => {
      // The allergy and interaction check stopped it: what it found is shown, with the reason to give.
      const alerts = isApiError(error) ? dispensingAlertsFromProblem(error.code, error.data) : null;
      if (alerts) {
        setSafetyRefusal({ key: safetyKey, alerts });
      }
      // A product refused for its dosage form or release: its line asks for the clinical reason.
      const mismatch = isApiError(error) ? formMismatchFromProblem(error.code, error.data) : null;
      const refusedLine = mismatch ? plans.find((p) => p.line.id === mismatch.queueLineId) : undefined;
      if (mismatch && refusedLine?.item) {
        setFormMismatches((known) => ({
          ...known,
          [refusedLine.line.id]: { ...mismatch, itemId: refusedLine.item!.itemId },
        }));
      }
      // A batch named while one that expires earlier has stock: the way out is asked for under the lines.
      const outOfOrder = isApiError(error) ? expiryOrderFromProblem(error.code, error.data) : null;
      if (outOfOrder) {
        setLaterBatches((known) => rememberRefusals(known, outOfOrder));
      }
      if (
        isApiError(error) &&
        (error.code?.startsWith('stock.') ||
          error.code === 'ip_issue.short_expiry' ||
          error.code === SHORT_DATED ||
          error.code === 'payment.mismatch' ||
          error.isConflict)
      ) {
        stock.refetch();
        void queryClient.invalidateQueries({ queryKey: ['pharmacy', 'queue', 'detail', entry.id] });
      }
    },
  });

  useRealtimeEvent<{ entryId: string; status: string }>(
    facilityId ? `pharmacy:${facilityId}` : null,
    'pharmacy.queue.changed',
    (payload) => {
      if (payload.entryId === entry.id && !submit.isPending && !done) {
        setChangedElsewhere(true);
        void queryClient.invalidateQueries({ queryKey: ['pharmacy', 'queue', 'detail', entry.id] });
      }
    },
  );

  const dispense = () => {
    if (ready && !submit.isPending) {
      if (entry.isInpatient && shortDated.length > 0) {
        setAskingShortReason(true);
      } else {
        submit.mutate({ labels: buildLabels() });
      }
    }
  };
  useHotkey('f9', dispense, { allowInInputs: true, enabled: ready });

  const printDoneReceipt = () => {
    if (done?.kind === 'sale') {
      void queryClient
        .fetchQuery(pharmacyQueries.sale(done.sale.id))
        .then((detail) => printReceipt(detail, letterhead))
        .catch((error: unknown) => notify.error(error, 'The receipt did not print'));
    } else if (done?.kind === 'issue') {
      void queryClient
        .fetchQuery(pharmacyQueries.ipIssue(done.id))
        .then((detail) => printIpIssueSlip(detail, letterhead))
        .catch((error: unknown) => notify.error(error, 'The slip did not print'));
    }
  };

  const goNext = async () => {
    try {
      const list = await queryClient.fetchQuery(pharmacyQueries.queue({ inpatient: entry.isInpatient }));
      const next = list.items.find(
        (e) => e.id !== entry.id && (e.status === 'Pending' || e.status === 'PartiallyDispensed'),
      );
      if (next) {
        void navigate({
          to: '/pharmacy/queue/$entryId',
          params: { entryId: next.id },
          search: { ip: next.isInpatient || undefined },
        });
      } else {
        notify.info('No one else is waiting');
        void navigate({ to: '/pharmacy/queue', search: { ip: entry.isInpatient || undefined } });
      }
    } catch (error) {
      notify.error(error, 'Could not open the next prescription');
    }
  };

  const refillsLeft = Math.max(entry.refillsAuthorized - entry.refillsUsed, 0);
  const hasControlledLines = entry.lines.some((l) => l.isControlledDrug);
  const canAuthorize =
    canRefill &&
    !entry.isInpatient &&
    entry.refillOfEntryId === null &&
    !hasControlledLines &&
    entry.status !== 'Cancelled';
  const canRequestRefill =
    canRefill &&
    !entry.isInpatient &&
    entry.status === 'Dispensed' &&
    refillsLeft > 0 &&
    (!entry.refillValidUntil || entry.refillValidUntil >= todayIso());
  const errorItems = isApiError(submit.error) ? itemsFromErrorData(submit.error.data) : [];
  const paperSaleProblems =
    paperSaleProblemsOf(submit.error) ??
    (paperSale.onPaper ? (paperSaleOf(paperSale).problem ?? undefined) : undefined);

  // Leaving the screen or closing the window with unsaved changes asks first (SRS UX-08).
  useLeaveGuard({
    dirty: useValuesChanged({ choices, discount, notes, payments, safetyReason }) && done === null,
    busy: submit.isPending,
  });

  return (
    <Page>
      <PatientBannerWithFlags
        patientId={entry.patient.id}
        patient={{
          id: entry.patient.id,
          uhid: entry.patient.uhid,
          fullName: entry.patient.fullName,
          gender: entry.patient.gender,
          age: entry.patient.age,
          phone: entry.patient.phone,
          bloodGroup: entry.patient.bloodGroup,
          category: entry.patient.category,
          isVip: entry.patient.isVip,
          isDeceased: entry.patient.isDeceased,
        }}
        actions={
          <Menu>
            <MenuTrigger disableButtonEnhancement>
              <Button icon={<MoreHorizontalRegular />} aria-label="More actions" {...restoreFocusTarget} />
            </MenuTrigger>
            <MenuPopover>
              <MenuList>
                <MenuItem
                  onClick={() => void navigate({ to: '/patients/$patientId', params: { patientId: entry.patient.id } })}
                >
                  Open patient profile
                </MenuItem>
                {canAuthorize && (
                  <MenuItem icon={<ArrowRepeatAllRegular />} onClick={() => setDialog('authorize')}>
                    Authorise refills
                  </MenuItem>
                )}
                {canRequestRefill && (
                  <MenuItem icon={<ArrowRepeatAllRegular />} onClick={() => setDialog('request-refill')}>
                    Request a refill
                  </MenuItem>
                )}
                {open && canClose && (
                  <MenuItem icon={<DismissCircleRegular />} onClick={() => setDialog('close')}>
                    Close prescription
                  </MenuItem>
                )}
                {open && canDispense && !entry.isInpatient && (
                  <MenuItem icon={<CheckmarkCircleRegular />} onClick={() => setDialog('on-paper')}>
                    Dispensed on paper (downtime)
                  </MenuItem>
                )}
              </MenuList>
            </MenuPopover>
          </Menu>
        }
      />

      <div className={styles.facts}>
        <Text weight="semibold">Prescription {entry.prescriptionNumber}</Text>
        <StatusBadge
          status={entry.status}
          tone={workflowTone(entry.status)}
          label={entry.status === 'Pending' ? 'Waiting' : undefined}
        />
        {entry.isInpatient && <Badge color="brand">In-patient: issue to the ward</Badge>}
        {entry.refillOfEntryId && (
          <Badge appearance="tint" icon={<ArrowRepeatAllRegular />}>
            Refill
          </Badge>
        )}
        <Caption1>
          {entry.prescriberName ?? 'Prescriber not recorded'}
          {entry.prescriberRegistrationNumber ? ` · Reg. ${entry.prescriberRegistrationNumber}` : ''}
        </Caption1>
        <Caption1>
          Signed {formatDateTime(entry.signedAt)} · waiting since {formatRelative(entry.receivedAt)}
        </Caption1>
        {entry.refillsAuthorized > 0 && (
          <Caption1>
            Refills: {refillsLeft} of {entry.refillsAuthorized} left
            {entry.refillValidUntil ? ` until ${formatDateOnly(entry.refillValidUntil)}` : ''}
          </Caption1>
        )}
        {refreshing && <Spinner size="extra-tiny" aria-label="Refreshing" />}
      </div>
      <OutpatientStepStatus visitId={entry.visitId} />

      {changedElsewhere && (
        <MessageBar intent="warning">
          <MessageBarBody>
            <MessageBarTitle>Updated at another counter</MessageBarTitle>
            This prescription changed while it was open. The quantities below now show what is still left.
          </MessageBarBody>
          <Button appearance="transparent" onClick={() => setChangedElsewhere(false)}>
            OK
          </Button>
        </MessageBar>
      )}

      {!open && (
        <MessageBar intent={entry.status === 'Dispensed' ? 'success' : 'info'} layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{entry.status === 'Dispensed' ? 'Fully dispensed' : 'Closed'}</MessageBarTitle>
            {entry.closeReason ??
              (entry.status === 'Dispensed'
                ? 'Every line of this prescription has been supplied.'
                : 'Nothing more can be supplied on this prescription.')}
          </MessageBarBody>
        </MessageBar>
      )}

      {open && <StoreProblem working={working} kind="pharmacy store" />}
      <SafetyOverrides entry={entry} canAcknowledge={open && canAcknowledge} />

      <div className={styles.layout}>
        <div className={styles.main}>
          <Section
            title="Medicines"
            description={
              open
                ? entry.isInpatient
                  ? 'Batches are suggested earliest expiry first. Issued medicines are charged to the IP account at MRP.'
                  : 'Batches are suggested earliest expiry first and must last the course (up to 30 days). Set a quantity to 0 to skip a line.'
                : undefined
            }
            actions={
              open && working.stores.length > 1 ? (
                <WorkingStorePicker working={working} label="Dispensing from" />
              ) : undefined
            }
            flush
          >
            {open && canDispense && (
              <div className={styles.scan}>
                <ScanCheck storeId={storeId} onScanned={checkScanned} />
              </div>
            )}
            <LineTable<LinePlan | QueueLineDto>
              ariaLabel="Prescription lines"
              rows={open ? plans : entry.lines}
              getRowId={(row) => ('line' in row ? row.line.id : row.id)}
              isFlagged={(row) => 'line' in row && row.problems.length > 0}
              columns={
                open
                  ? [
                      // Beside the bill, the lines have under 600 px at a 1280 px window, and six columns needed some
                      // 900: the batch, the amount and the substitution button were out of view (PC check of 21 Dec
                      // 2026). What is left to give is now under the medicine prescribed, and the amount under the
                      // quantity given now.
                      {
                        key: 'drug',
                        header: 'Prescribed',
                        minWidth: 180,
                        render: (row) => {
                          const p = row as LinePlan;
                          return (
                            <div className={styles.drug}>
                              <DrugCell plan={p} />
                              <Caption1>
                                <Text size={200} weight="semibold">
                                  {formatQty(p.line.remainingQuantity)}
                                </Text>{' '}
                                left to give
                                {p.line.dispensedQuantity > 0 ? ` of ${formatQty(p.line.requestedQuantity)}` : ''}
                              </Caption1>
                              {p.usable !== null && (
                                <Caption1 className={p.usable === 0 ? styles.problem : styles.muted}>
                                  {p.usable > 0
                                    ? `${formatQty(p.usable)} in stock`
                                    : !entry.isInpatient && p.batches && usableQuantity(p.batches) > 0
                                      ? 'What is in stock expires before the course ends'
                                      : 'Out of stock'}
                                </Caption1>
                              )}
                            </div>
                          );
                        },
                      },
                      {
                        key: 'give',
                        header: (
                          <span>
                            Give now
                            <Caption1 block className={styles.muted}>
                              {entry.isInpatient ? 'charge' : 'amount'}
                            </Caption1>
                          </span>
                        ),
                        width: 80,
                        render: (row) => {
                          const p = row as LinePlan;
                          return (
                            <span>
                              <Input
                                className={styles.qty}
                                type="number"
                                min={0}
                                aria-label={`Quantity of ${p.item?.name ?? p.line.drugName} to give now`}
                                value={p.quantityText}
                                disabled={!canDispense}
                                onChange={(_, d) => setChoice(p.line.id, { quantity: d.value })}
                              />
                              <Caption1 block className={styles.amount}>
                                {p.quantity > 0 ? formatInr(p.amount) : '—'}
                              </Caption1>
                            </span>
                          );
                        },
                      },
                      {
                        key: 'batch',
                        header: 'Batch',
                        // As wide as the medicine (a line table's flexible columns share equally), and as a batch's
                        // number, expiry and quantity on one badge.
                        minWidth: 180,
                        render: (row) => {
                          const p = row as LinePlan;
                          if (p.quantity <= 0) {
                            return <Caption1 className={styles.muted}>Skipped</Caption1>;
                          }
                          return (
                            <BatchPick
                              batches={p.batches}
                              allocations={p.plan?.allocation.allocations ?? []}
                              pickedBatchId={p.choice.batchId ?? null}
                              onPick={(batchId) => setChoice(p.line.id, { batchId })}
                              minimumShelfLifeDays={p.counter?.minimumShelfLifeDays ?? p.minDays}
                              shortExpiryText={p.counter ? (b) => counterExpiryText(p.counter!, b) : undefined}
                              disabled={!canDispense || !p.item}
                            />
                          );
                        },
                      },
                      {
                        key: 'actions',
                        header: '',
                        width: 44,
                        render: (row) => {
                          const p = row as LinePlan;
                          return (
                            <Tooltip content="Give a generic equivalent (brand substitution)" relationship="label">
                              <Button
                                appearance="subtle"
                                icon={<ArrowSwapRegular />}
                                disabled={!canDispense || !storeId}
                                onClick={() => setSubstituting(p.line)}
                              />
                            </Tooltip>
                          );
                        },
                      },
                    ]
                  : [
                      // Only the medicine shares what is left: the others each kept its 220 px as well (a line table's
                      // flexible columns share equally), some 940 px in all where the lines have under 600.
                      {
                        key: 'drug',
                        header: 'Medicine',
                        minWidth: 180,
                        render: (row) => <DrugSummary line={row as QueueLineDto} />,
                      },
                      {
                        key: 'req',
                        header: 'Prescribed',
                        align: 'end',
                        width: 90,
                        render: (row) => formatQty((row as QueueLineDto).requestedQuantity),
                      },
                      {
                        key: 'given',
                        header: 'Given',
                        align: 'end',
                        width: 70,
                        render: (row) => formatQty((row as QueueLineDto).dispensedQuantity),
                      },
                      {
                        key: 'status',
                        header: 'Status',
                        width: 140,
                        render: (row) => (
                          <StatusBadge
                            status={(row as QueueLineDto).status}
                            tone={workflowTone((row as QueueLineDto).status)}
                          />
                        ),
                      },
                    ]
              }
              empty={<EmptyState title="No medicines on this prescription" />}
            />
            {open && (
              <div style={{ padding: '8px 16px 12px' }}>
                {plans
                  .filter((p) => p.quantity > 0 && p.problems.length > 0)
                  .map((p) => (
                    <Caption1 key={p.line.id} block className={styles.problem}>
                      <WarningRegular /> {p.item?.name ?? p.line.drugName}: {p.problems.join(' ')}
                    </Caption1>
                  ))}
                {plans
                  .filter((p) => p.quantity > 0 && (p.plan?.shortDated?.length ?? 0) > 0)
                  .map((p) => (
                    <Caption1 key={`short-${p.line.id}`} block className={styles.problem}>
                      <WarningRegular /> {p.item?.name ?? p.line.drugName}: nothing in stock lasts the {p.minDays}{' '}
                      {p.minDays === 1 ? 'day' : 'days'} this issue supplies: {shortDatedText(p.plan!.shortDated!)}. It
                      goes out with your reason.
                    </Caption1>
                  ))}
                {plans
                  .filter((p) => p.quantity > 0 && p.formMismatch)
                  .map((p) => {
                    const giving = `${p.item?.name ?? 'this product'} for ${p.line.drugName}`;
                    return (
                      <div key={`form-${p.line.id}`} className={styles.formOverride}>
                        <Field
                          label={`Clinical reason for giving ${giving}`}
                          required
                          hint={`Prescribed ${p.formMismatch!.prescribed}; giving ${p.formMismatch!.dispensed}. It is recorded and reviewed.`}
                        >
                          <Input
                            value={p.choice.formReason ?? ''}
                            maxLength={1000}
                            disabled={!canDispense}
                            onChange={(_, d) => setChoice(p.line.id, { formReason: d.value })}
                          />
                        </Field>
                        <Field
                          label={`Reason for the substitution of ${giving}`}
                          required
                          hint="Another form or release than the one prescribed is a substitution, with the prescriber's consent."
                        >
                          <Input
                            value={p.choice.reason ?? ''}
                            maxLength={300}
                            disabled={!canDispense}
                            placeholder="e.g. The form prescribed is out of stock"
                            onChange={(_, d) => setChoice(p.line.id, { reason: d.value })}
                          />
                        </Field>
                        <Checkbox
                          checked={p.choice.consent ?? false}
                          disabled={!canDispense}
                          onChange={(_, d) => setChoice(p.line.id, { consent: d.checked === true })}
                          label={`The prescriber agreed to giving ${giving}`}
                        />
                      </div>
                    );
                  })}
              </div>
            )}
          </Section>

          {open && !entry.isInpatient && canDispense && (
            <Section title="Paper sale">
              <PaperSaleFields value={paperSale} onChange={setPaperSale} problems={paperSaleProblems} />
            </Section>
          )}

          {open && !entry.isInpatient && (
            <Section title="Counselling">
              <Field
                label="Advice given to the patient"
                hint="Printed on the invoice, e.g. take after food, avoid alcohol, complete the course"
              >
                <Textarea
                  value={notes}
                  onChange={(_, d) => setNotes(d.value)}
                  maxLength={2000}
                  rows={2}
                  disabled={!canDispense}
                />
              </Field>
            </Section>
          )}
        </div>

        {open && (
          <aside className={styles.aside}>
            {controlled.length > 0 && (
              <Section className={styles.controlled}>
                <MessageBar intent="warning" layout="multiline" icon={<ShieldKeyholeRegular />}>
                  <MessageBarBody>
                    <MessageBarTitle>Controlled medicines</MessageBarTitle>
                    {controlled.join(', ')}: Schedule H1/X or narcotic. They are written to the controlled-drug register
                    with the patient, prescriber and registration number.
                  </MessageBarBody>
                </MessageBar>
                <Checkbox
                  checked={confirmControlled}
                  onChange={(_, d) => setConfirmControlled(d.checked === true)}
                  label="I have checked the prescription, the patient's identity and the quantity"
                  disabled={!canDispense}
                />
              </Section>
            )}

            {entry.isInpatient ? (
              <Section title="Issue to the ward">
                <div className={styles.row}>
                  <Text>Charged to the IP account at MRP</Text>
                  <Text weight="bold" size={500}>
                    {formatInr(ipTotal)}
                  </Text>
                </div>
              </Section>
            ) : free ? (
              <Section title="Bill">
                <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
                  <MessageBar intent="info" layout="multiline">
                    <MessageBarBody>
                      <MessageBarTitle>Free treatment by law</MessageBarTitle>
                      These medicines are given free of cost ({entry.freeTreatmentReason}). Take no payment.
                    </MessageBarBody>
                  </MessageBar>
                  <BillSummary totals={totals} discountPercent={discountPercent} freeTreatment />
                </div>
              </Section>
            ) : (
              <Section title="Bill">
                <div style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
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
                      disabled={!canDispense}
                    />
                  </Field>
                  <BillSummary totals={totals} discountPercent={discountPercent} />
                  <PaymentPanel
                    bill={totals.net}
                    drafts={payments}
                    onChange={setPayments}
                    resolved={resolved}
                    check={paymentCheck}
                    creditAllowed
                    disabled={!canDispense}
                    patientId={entry.patient.id}
                  />
                </div>
              </Section>
            )}

            <Section>
              <div className={styles.footer}>
                <DispensingSafetyReview
                  alerts={safetyShown}
                  reason={safetyReason}
                  onReasonChange={setSafetyReason}
                  what={dispensingAnywayWords}
                  disabled={!canDispense || submit.isPending}
                />
                <LaterBatchReview
                  refusals={laterRefusals}
                  reasons={laterReasons}
                  onReasonChange={(key, reason) => setLaterReasons((known) => ({ ...known, [key]: reason }))}
                  onPickInOrder={pickInExpiryOrder}
                  disabled={!canDispense || submit.isPending}
                />
                <ShortDatedReview
                  lines={counterShort.map((p) => ({
                    key: p.line.id,
                    itemName: p.item?.name ?? p.line.drugName,
                    batches: p.counter?.shortDated ?? [],
                    courseDays: p.line.durationDays > 0 ? p.line.durationDays : null,
                  }))}
                  entries={shortEntries}
                  onChange={(key, entered) => setShortEntries((known) => ({ ...known, [key]: entered }))}
                  fromPaper={paperSale.onPaper}
                  disabled={!canDispense || submit.isPending}
                />
                {safetyLines.length > 0 && safetyCheck.isError && (
                  <Caption1>
                    The allergy and interaction check could not be run now. It runs again when you dispense.
                  </Caption1>
                )}
                {submit.error &&
                  !(
                    isApiError(submit.error) &&
                    [DISPENSING_SAFETY_BLOCK, FORM_MISMATCH, EXPIRY_ORDER].includes(submit.error.code ?? '')
                  ) && (
                    <MessageBar intent="error" layout="multiline">
                      <MessageBarBody>
                        <MessageBarTitle>{isApiError(submit.error) ? submit.error.title : 'Not saved'}</MessageBarTitle>
                        {isApiError(submit.error) && submit.error.code === 'payment.mismatch'
                          ? `${submit.error.userMessage} Stock or prices changed since the bill was made. The bill has been refreshed: check it and the payment, then try again.`
                          : isApiError(submit.error)
                            ? submit.error.userMessage
                            : 'Nothing was saved. Try again.'}
                        {errorItems.length > 0 && <div>Items: {errorItems.join(', ')}</div>}
                      </MessageBarBody>
                    </MessageBar>
                  )}
                {!canDispense && (
                  <Caption1>
                    Your account can view this prescription but cannot{' '}
                    {entry.isInpatient ? 'issue to the ward' : 'dispense'}.
                  </Caption1>
                )}
                {canDispense && problems.length > 0 && active.length > 0 && (
                  <Caption1 className={styles.problem}>Fix the highlighted lines to continue.</Caption1>
                )}
                <Button
                  appearance="primary"
                  size="large"
                  icon={submit.isPending ? <Spinner size="tiny" aria-hidden /> : <CheckmarkCircleRegular />}
                  disabled={!ready || submit.isPending}
                  onClick={dispense}
                  aria-keyshortcuts="F9"
                >
                  {entry.isInpatient ? `Issue to ward (F9)` : `Dispense and bill ${formatInr(totals.net)} (F9)`}
                </Button>
                <div className={styles.row}>
                  <Switch
                    checked={prefs.autoPrintReceipt}
                    onChange={(_, d) => setPrefs({ autoPrintReceipt: d.checked })}
                    label="Print receipt"
                  />
                  <Switch
                    checked={prefs.autoPrintLabels}
                    onChange={(_, d) => setPrefs({ autoPrintLabels: d.checked })}
                    label="Print labels"
                  />
                </div>
              </div>
            </Section>
          </aside>
        )}
      </div>

      {substituting && storeId && (
        <SubstituteDialog
          line={substituting}
          storeId={storeId}
          current={choices[substituting.id]}
          formMismatch={formMismatches[substituting.id] ?? null}
          onClose={() => setSubstituting(null)}
          onChoose={(choice) => {
            setChoice(substituting.id, { ...choice, batchId: null, quantity: undefined });
            setSubstituting(null);
          }}
        />
      )}

      {dialog === 'close' && <CloseEntryDialog entry={entry} onClose={() => setDialog(null)} />}
      {dialog === 'on-paper' && <DispensedOnPaperDialog entry={entry} onClose={() => setDialog(null)} />}
      {dialog === 'authorize' && <AuthorizeRefillsDialog entry={entry} onClose={() => setDialog(null)} />}
      {dialog === 'request-refill' && <RequestRefillDialog entry={entry} onClose={() => setDialog(null)} />}

      <Dialog
        open={done !== null}
        onOpenChange={(_, d) =>
          !d.open && void navigate({ to: '/pharmacy/queue', search: { ip: entry.isInpatient || undefined } })
        }
      >
        <DialogSurface style={{ maxWidth: 520 }}>
          <DialogBody>
            <DialogTitle>{done?.kind === 'issue' ? 'Issued to the ward' : 'Dispensed'}</DialogTitle>
            <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div className={styles.done} role="status">
                <CheckmarkCircleRegular fontSize={40} color={tokens.colorPaletteGreenForeground1} />
                <Text>{entry.patient.fullName}</Text>
                {done?.kind === 'sale' && (
                  <>
                    <Caption1>Invoice {done.sale.invoiceNumber}</Caption1>
                    <span className={styles.big}>{formatInr(done.sale.netAmount)}</span>
                    <Caption1>
                      Paid {formatInr(done.sale.paidAmount)}
                      {done.sale.dueAmount > 0 ? ` · ${formatInr(done.sale.dueAmount)} due` : ''}
                    </Caption1>
                  </>
                )}
                {done?.kind === 'issue' && (
                  <>
                    <Caption1>Issue {done.number}</Caption1>
                    <span className={styles.big}>{formatInr(done.total)}</span>
                    <Caption1>charged to the IP account</Caption1>
                  </>
                )}
              </div>
              {done?.kind === 'sale' && <DispensingSafetyFindings alerts={done.sale.safetyAlerts} />}
            </DialogContent>
            <DialogActions fluid>
              <Button icon={<PrintRegular />} onClick={printDoneReceipt}>
                {done?.kind === 'issue' ? 'Print slip' : 'Print receipt'}
              </Button>
              <Button
                icon={<TagRegular />}
                onClick={() =>
                  done &&
                  void printLabels(done.labels, letterhead.name).catch((error: unknown) =>
                    notify.error(error, 'The labels did not print'),
                  )
                }
              >
                Print labels
              </Button>
              <Button appearance="primary" onClick={() => void goNext()} autoFocus>
                Next prescription
              </Button>
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>
      {askingShortReason && (
        <ShortDatedDialog
          lines={shortDated}
          busy={submit.isPending}
          error={submit.error}
          onSubmit={(reason) => submit.mutate({ labels: buildLabels(), shortExpiryReason: reason })}
          onClose={() => setAskingShortReason(false)}
        />
      )}
    </Page>
  );
}

function DrugSummary({ line }: { line: QueueLineDto }) {
  const styles = useStyles();
  return (
    <div className={styles.drug}>
      <span>
        <Text weight="semibold">{line.drugName}</Text>{' '}
        {line.isControlledDrug && (
          <Badge size="small" color="danger" icon={<ShieldKeyholeRegular />}>
            Controlled
          </Badge>
        )}
      </span>
      <Caption1 className={styles.muted}>
        {[line.genericName, line.strength, line.dosageForm].filter(Boolean).join(' · ')}
      </Caption1>
      <Caption1>{directionsText(line)}</Caption1>
    </div>
  );
}

function DrugCell({ plan }: { plan: LinePlan }) {
  const styles = useStyles();
  const { line, item, kind } = plan;
  return (
    <div className={styles.drug}>
      <DrugSummary line={line} />
      {item && item.itemId !== line.drugItemId && (
        <Caption1 className={kind === 'substitution' ? styles.problem : styles.muted}>
          Giving {item.name}
          {kind === 'substitution' ? ' (substitution)' : ' (same generic)'}
        </Caption1>
      )}
      {item && <ItemFlags schedule={plan.schedule} isControlled={plan.isControlled} />}
    </div>
  );
}

/**
 * Brand substitution (SubstitutionPolicy): any brand of a generically prescribed drug is fine; replacing a
 * prescribed brand needs the same generic and strength, a reason and the prescriber's consent.
 */
function SubstituteDialog({
  line,
  storeId,
  current,
  formMismatch,
  onClose,
  onChoose,
}: {
  line: QueueLineDto;
  storeId: string;
  current: LineChoice | undefined;
  /** The product the server refused for this line's dosage form or release, if it did. */
  formMismatch: (FormMismatch & { itemId: string }) | null;
  onClose: () => void;
  onChoose: (choice: Pick<LineChoice, 'substitute' | 'reason' | 'consent'>) => void;
}) {
  const [picked, setPicked] = useState<SubstituteChoice | null>(current?.substitute ?? null);
  const [reason, setReason] = useState(current?.reason ?? '');
  const [consent, setConsent] = useState(current?.consent ?? false);
  // A brand the server refused for its form or release is a substitution like any other, as on the line's panel.
  const kind = picked
    ? substitutionWithForm(
        evaluateSubstitution(line.drugItemId, line.genericName, line.strength, picked),
        formMismatch !== null && formMismatch.itemId === picked.itemId,
      )
    : 'none';
  const problems = picked ? substitutionProblems(kind, reason, consent) : ['Choose the product to give.'];

  const toChoice = (row: PharmacyStockRow): SubstituteChoice => ({
    itemId: row.itemId,
    name: row.name,
    genericName: row.genericName,
    strength: row.strength,
    schedule: row.schedule,
    isControlled: row.isControlled,
    baseUnit: row.baseUnit,
  });

  const guard = useUnsavedChanges({ dirty: useValuesChanged({ picked, reason, consent }), onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 720, width: '95vw' }}>
        <DialogBody>
          <DialogTitle>Give another product for {line.drugName}</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12, minHeight: 320 }}>
            <Caption1>
              Prescribed: {[line.drugName, line.genericName, line.strength].filter(Boolean).join(' · ')}. Only a product
              with the same generic name and strength can be given.
            </Caption1>
            <MedicineSearch
              storeId={storeId}
              label="Search by generic name"
              initialText={line.genericName ?? line.drugName}
              autoFocus
              onPick={(row) => {
                setPicked(toChoice(row));
              }}
              renderExtra={(row) => {
                const k = evaluateSubstitution(line.drugItemId, line.genericName, line.strength, toChoice(row));
                return k === 'not-equivalent' ? (
                  <Badge size="small" appearance="tint" color="danger">
                    Different medicine
                  </Badge>
                ) : (
                  <Badge size="small" appearance="tint" color="success">
                    Equivalent
                  </Badge>
                );
              }}
            />
            {picked && (
              <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                <Text>
                  Giving <b>{picked.name}</b> {[picked.genericName, picked.strength].filter(Boolean).join(' · ')}
                </Text>
                {kind === 'not-equivalent' && (
                  <MessageBar intent="error">
                    <MessageBarBody>
                      This is a different generic or strength and cannot be given for this prescription.
                    </MessageBarBody>
                  </MessageBar>
                )}
                {kind === 'none' && <Caption1>Same generic as prescribed: no consent needed.</Caption1>}
                {kind === 'substitution' && (
                  <>
                    <Field label="Reason for the substitution" required>
                      <Input
                        value={reason}
                        maxLength={300}
                        onChange={(_, d) => setReason(d.value)}
                        placeholder="e.g. Prescribed brand out of stock"
                      />
                    </Field>
                    <Checkbox
                      checked={consent}
                      onChange={(_, d) => setConsent(d.checked === true)}
                      label="The prescriber agreed to this substitution"
                    />
                  </>
                )}
              </div>
            )}
          </DialogContent>
          <DialogActions>
            {current?.substitute && (
              <Button
                onClick={() => onChoose({ substitute: null, reason: '', consent: false })}
                disabled={!line.drugItemId}
              >
                Give the prescribed item
              </Button>
            )}
            <Button onClick={guard.requestClose}>Cancel</Button>
            <Button
              appearance="primary"
              disabled={!picked || problems.length > 0}
              onClick={() => picked && onChoose({ substitute: picked, reason: reason.trim(), consent })}
            >
              Use this product
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}

function RequestRefillDialog({ entry, onClose }: { entry: QueueEntryDetail; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const today = todayIso();
  const [pickup, setPickup] = useState(today);
  const [notes, setNotes] = useState('');
  const request = useMutation({
    mutationFn: () =>
      pharmacyApi.requestRefill({
        queueEntryId: entry.id,
        preferredPickupDate: pickup || null,
        notes: notes.trim() || null,
      }),
    onSuccess: (result) => {
      notify.success(
        `Refill request ${result.number} raised`,
        'Approve it under Refill requests to put it in the queue.',
      );
      void queryClient.invalidateQueries({ queryKey: pharmacyKeys.refills });
      onClose();
    },
  });
  const guard = useUnsavedChanges({ dirty: useValuesChanged({ pickup, notes }), busy: request.isPending, onClose });

  return (
    <Dialog open onOpenChange={guard.onOpenChange}>
      <DialogSurface style={{ maxWidth: 480 }}>
        <DialogBody>
          <DialogTitle>Request a refill</DialogTitle>
          <DialogContent style={{ display: 'flex', flexDirection: 'column', gap: 12 }}>
            <Field label="Preferred pickup date" hint="Within the next 30 days">
              <Input
                type="date"
                min={today}
                max={addDays(today, 30)}
                value={pickup}
                onChange={(_, d) => setPickup(d.value)}
              />
            </Field>
            <Field label="Notes">
              <Input value={notes} maxLength={500} onChange={(_, d) => setNotes(d.value)} />
            </Field>
            {request.error && (
              <MessageBar intent="error">
                <MessageBarBody>{isApiError(request.error) ? request.error.userMessage : 'Not saved.'}</MessageBarBody>
              </MessageBar>
            )}
          </DialogContent>
          <DialogActions>
            <Button onClick={guard.requestClose} disabled={request.isPending}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={request.isPending}
              // Keeps focus while sending: a disabled button drops it.
              disabledFocusable={request.isPending}
              onClick={() => request.mutate()}
            >
              Raise request
            </Button>
          </DialogActions>
        </DialogBody>
        {guard.dialogs}
      </DialogSurface>
    </Dialog>
  );
}
