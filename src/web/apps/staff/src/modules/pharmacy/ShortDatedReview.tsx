import {
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  tokens,
} from '@fluentui/react-components';
import { formatDateOnly } from '@hc360/core';
import { NEAR_EXPIRY_DAYS, type FefoBatch } from '@/modules/inventory/fefo';
import { MIN_SHORT_DATED_REASON } from './shortDated';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
});

/** A line of a paper sale that took short-dated stock. */
export interface ShortDatedLine {
  key: string;
  itemName: string;
  batches: readonly FefoBatch[];
}

/**
 * The medicines a sale entered from paper had sold within 90 days of their expiry (PH-01, PH-02): they have been handed
 * over, so only the reason is asked for. A sale made now is refused such stock. Nothing when no line took any.
 */
export function ShortDatedReview({
  lines,
  reasons,
  onReasonChange,
  disabled,
}: {
  lines: readonly ShortDatedLine[];
  reasons: Readonly<Record<string, string>>;
  onReasonChange: (key: string, reason: string) => void;
  disabled?: boolean;
}) {
  const styles = useStyles();
  if (lines.length === 0) {
    return null;
  }
  return (
    <div className={styles.root} aria-live="polite">
      {lines.map((line) => {
        const reason = reasons[line.key] ?? '';
        const reasonShort = reason.trim() !== '' && reason.trim().length < MIN_SHORT_DATED_REASON;
        const batches = line.batches
          .map((b) => `batch ${b.batchNumber}${b.expiryDate ? ` expires ${formatDateOnly(b.expiryDate)}` : ''}`)
          .join(', ');
        return (
          <div key={line.key} className={styles.root}>
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>
                  {line.itemName}: expires within {NEAR_EXPIRY_DAYS} days
                </MessageBarTitle>
                {`On the day of the paper sale, ${batches}. Give the reason it was sold.`}
              </MessageBarBody>
            </MessageBar>
            <Field
              label={`Reason for selling ${line.itemName} short-dated`}
              required
              hint={`At least ${MIN_SHORT_DATED_REASON} characters. It is recorded and reviewed.`}
              validationState={reasonShort ? 'error' : 'none'}
              validationMessage={reasonShort ? `At least ${MIN_SHORT_DATED_REASON} characters` : undefined}
            >
              <Input
                value={reason}
                maxLength={300}
                disabled={disabled}
                onChange={(_, d) => onReasonChange(line.key, d.value)}
              />
            </Field>
          </div>
        );
      })}
    </div>
  );
}
