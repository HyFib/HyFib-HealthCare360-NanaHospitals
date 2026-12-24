import {
  Badge,
  Button,
  Caption1,
  makeStyles,
  Menu,
  MenuDivider,
  MenuGroupHeader,
  MenuItem,
  MenuList,
  MenuPopover,
  MenuTrigger,
  Spinner,
  tokens,
  Tooltip,
} from '@fluentui/react-components';
import { CheckmarkRegular, ChevronDownRegular } from '@fluentui/react-icons';
import { formatInr } from '@hc360/core';
import type { BatchStock } from '@/modules/inventory/api';

/**
 * A batch row as the stock may describe it: one lot can be kept in a row per supplier, and the stock names the supplier of
 * each row where it knows it. Optional: older servers do not send it.
 */
type BatchRow = BatchStock & { supplier?: string | null };

/** " · from Medisupply Traders", or nothing when the supplier is not known. */
function supplierText(batch: BatchRow | undefined): string {
  const supplier = batch?.supplier?.trim();
  return supplier ? ` · from ${supplier}` : '';
}
import { batchProblem, batchProblemText, nearExpiryNote, type BatchAllocation } from '@/modules/inventory/fefo';
import { expiryLabel, formatExpiry, formatQty } from '@/modules/inventory/format';

const useStyles = makeStyles({
  row: { display: 'flex', alignItems: 'center', gap: '4px', flexWrap: 'wrap' },
  chip: { fontFamily: tokens.fontFamilyMonospace },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * The batches a line will be taken from: suggested first-expiry-first-out, or one batch the pharmacist picked
 * (the pack in hand). Batches that cannot be used are listed with the reason.
 */
export function BatchPick({
  batches,
  allocations,
  pickedBatchId,
  onPick,
  minimumShelfLifeDays = 0,
  shortExpiryText,
  unit,
  disabled,
  showMrp = true,
}: {
  batches: readonly BatchStock[] | undefined;
  allocations: readonly BatchAllocation[];
  pickedBatchId: string | null;
  onPick: (batchId: string | null) => void;
  minimumShelfLifeDays?: number;
  /** Says why a batch that expires too soon can't be picked, where that is not the course's end. */
  shortExpiryText?: (batch: BatchStock) => string;
  unit?: string | null;
  disabled?: boolean;
  showMrp?: boolean;
}) {
  const styles = useStyles();
  if (!batches) {
    return <Spinner size="extra-tiny" label="Checking batches…" labelPosition="after" />;
  }
  return (
    <div className={styles.row}>
      {allocations.length === 0 && <Caption1 className={styles.muted}>No batch</Caption1>}
      {allocations.map((a) => {
        const batch = batches.find((b) => b.batchId === a.batchId);
        // A short-dated pack shows in amber with the days it has left, so the counter can tell the patient.
        const nearExpiry = batch ? nearExpiryNote(batch) : null;
        return (
          <Tooltip
            key={a.batchId}
            relationship="description"
            content={`Batch ${a.batchNumber} · ${batch ? expiryLabel(batch.daysToExpiry) : formatExpiry(a.expiryDate)}${batch && showMrp ? ` · MRP ${formatInr(batch.mrp)}` : ''}${supplierText(batch)}`}
          >
            <span className={styles.row}>
              <Badge appearance="outline" color={nearExpiry ? 'warning' : 'informative'} className={styles.chip}>
                {a.batchNumber} · {formatExpiry(a.expiryDate)} · {formatQty(a.quantity, unit)}
              </Badge>
              {/* Its own badge, so it wraps under the batch in a narrow column rather than running over the next one. */}
              {nearExpiry && (
                <Badge appearance="tint" color="warning" size="small">
                  {nearExpiry}
                </Badge>
              )}
            </span>
          </Tooltip>
        );
      })}
      <Menu>
        <MenuTrigger disableButtonEnhancement>
          <Button
            size="small"
            appearance="subtle"
            icon={<ChevronDownRegular />}
            iconPosition="after"
            disabled={disabled}
            aria-label="Choose the batch"
          >
            {pickedBatchId ? 'Picked' : 'FEFO'}
          </Button>
        </MenuTrigger>
        <MenuPopover>
          <MenuList>
            <MenuItem
              icon={pickedBatchId ? undefined : <CheckmarkRegular />}
              onClick={() => onPick(null)}
              secondaryContent="Suggested"
            >
              Earliest expiry first
            </MenuItem>
            <MenuDivider />
            <MenuGroupHeader>Or take one batch (the pack in hand)</MenuGroupHeader>
            {batches.length === 0 && <MenuItem disabled>No batches in this store</MenuItem>}
            {batches.map((b) => {
              const problem = batchProblem(b, minimumShelfLifeDays);
              return (
                <MenuItem
                  key={b.batchId}
                  icon={b.batchId === pickedBatchId ? <CheckmarkRegular /> : undefined}
                  disabled={problem !== null}
                  onClick={() => onPick(b.batchId)}
                  secondaryContent={
                    problem
                      ? problem === 'short-expiry' && shortExpiryText
                        ? shortExpiryText(b)
                        : batchProblemText(problem, b, minimumShelfLifeDays)
                      : `${formatQty(b.available, unit)} free${nearExpiryNote(b) ? ` · ${nearExpiryNote(b)}` : ''}`
                  }
                >
                  {b.batchNumber} · exp {formatExpiry(b.expiryDate)}
                  {showMrp ? ` · MRP ${formatInr(b.mrp)}` : ''}
                  {supplierText(b)}
                </MenuItem>
              );
            })}
          </MenuList>
        </MenuPopover>
      </Menu>
    </div>
  );
}
