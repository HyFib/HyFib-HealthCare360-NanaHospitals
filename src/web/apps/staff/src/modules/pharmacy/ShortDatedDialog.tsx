import { ReasonDialog } from '@/modules/inventory/ReasonDialog';
import { shortDatedText, type ShortDatedBatch } from './dispense';

/**
 * Asks why an issue to the ward goes out with batches that do not last the days it supplies (review finding PH-3): nothing
 * in the store lasts that long. The server takes them only with this reason, audits it and prints the expiry on the slip.
 */
export function ShortDatedDialog({
  lines,
  busy,
  error,
  onSubmit,
  onClose,
}: {
  lines: readonly { itemName: string; batch: ShortDatedBatch }[];
  busy: boolean;
  error: unknown;
  onSubmit: (reason: string) => void;
  onClose: () => void;
}) {
  return (
    <ReasonDialog
      title="Issue short-dated stock?"
      confirmLabel="Issue with this reason"
      busy={busy}
      error={error}
      maxLength={300}
      placeholder="e.g. STAT dose due now; no other stock until tomorrow's delivery"
      onSubmit={onSubmit}
      onClose={onClose}
    >
      Nothing in the store lasts as long as this issue supplies.{' '}
      {lines.map((l) => `${l.itemName}: ${shortDatedText([l.batch])} expires sooner`).join('; ')}. It goes to the ward
      with its expiry printed on the slip, and your reason is recorded. Send only the doses due before it expires: if
      this is more, go back and lower the quantity.
    </ReasonDialog>
  );
}
