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
import {
  courseDaysOf,
  MAX_COURSE_DAYS,
  MIN_SHORT_DATED_REASON,
  NO_SHORT_DATED_ENTRY,
  type ShortDatedEntry,
} from './shortDated';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
});

/** A line that can only be sold from short-dated stock. */
export interface ShortDatedLine {
  key: string;
  itemName: string;
  batches: readonly FefoBatch[];
  /** The prescription's course; null asks the pharmacist for the days. */
  courseDays: number | null;
}

/**
 * The medicines of which the store has only stock that expires within 90 days (PH-01, PH-02): refused as they are, and sold
 * with the pharmacist's reason when the batch lasts the course. The days are asked for where no prescription says them.
 * Nothing when no line is short-dated.
 */
export function ShortDatedReview({
  lines,
  entries,
  onChange,
  fromPaper,
  disabled,
}: {
  lines: readonly ShortDatedLine[];
  entries: Readonly<Record<string, ShortDatedEntry>>;
  onChange: (key: string, entry: ShortDatedEntry) => void;
  /** Entered from a paper sale: the medicine has gone, so only the reason is asked for. */
  fromPaper: boolean;
  disabled?: boolean;
}) {
  const styles = useStyles();
  if (lines.length === 0) {
    return null;
  }
  return (
    <div className={styles.root} aria-live="polite">
      {lines.map((line) => {
        const entry = entries[line.key] ?? NO_SHORT_DATED_ENTRY;
        const reasonShort = entry.reason.trim() !== '' && entry.reason.trim().length < MIN_SHORT_DATED_REASON;
        const daysWrong = entry.days.trim() !== '' && courseDaysOf(entry) === null;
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
                {fromPaper
                  ? `On the day of the paper sale, ${batches}. Give the reason it was sold.`
                  : `Nothing longer-dated is in stock: ${batches}. It can be sold only with a reason, and only if it lasts ${
                      line.courseDays === null ? 'the days it will be taken' : `the ${line.courseDays}-day course`
                    }.`}
              </MessageBarBody>
            </MessageBar>
            {!fromPaper && line.courseDays === null && (
              <Field
                label={`Days ${line.itemName} will be taken`}
                required
                validationState={daysWrong ? 'error' : 'none'}
                validationMessage={daysWrong ? `Enter 1 to ${MAX_COURSE_DAYS} days` : undefined}
              >
                <Input
                  type="number"
                  min={1}
                  max={MAX_COURSE_DAYS}
                  value={entry.days}
                  disabled={disabled}
                  onChange={(_, d) => onChange(line.key, { ...entry, days: d.value })}
                />
              </Field>
            )}
            <Field
              label={`Reason for selling ${line.itemName} short-dated`}
              required
              hint={`At least ${MIN_SHORT_DATED_REASON} characters. It is recorded and reviewed.`}
              validationState={reasonShort ? 'error' : 'none'}
              validationMessage={reasonShort ? `At least ${MIN_SHORT_DATED_REASON} characters` : undefined}
            >
              <Input
                value={entry.reason}
                maxLength={300}
                disabled={disabled}
                onChange={(_, d) => onChange(line.key, { ...entry, reason: d.value })}
              />
            </Field>
          </div>
        );
      })}
    </div>
  );
}
