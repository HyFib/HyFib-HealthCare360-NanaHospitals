import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import {
  MIN_LATER_BATCH_REASON,
  expiryOrderKey,
  expiryOrderText,
  laterBatchReasonProblem,
  type ExpiryOrderRefusal,
} from './expiryOrder';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
});

/**
 * The batches the server refused because a batch of the same medicine that expires earlier has stock (PH-01), each with
 * the way out: pick in expiry order (the earlier batch first), or give the reason for the batch named, which the server
 * keeps in the audit trail. Nothing when no batch named now was refused.
 */
export function LaterBatchReview({
  refusals,
  reasons,
  onReasonChange,
  onPickInOrder,
  disabled,
}: {
  refusals: readonly ExpiryOrderRefusal[];
  reasons: Readonly<Record<string, string>>;
  onReasonChange: (key: string, reason: string) => void;
  /** Lets the lines naming the batch take their batches in expiry order. */
  onPickInOrder: (refusal: ExpiryOrderRefusal) => void;
  disabled?: boolean;
}) {
  const styles = useStyles();
  if (refusals.length === 0) {
    return null;
  }
  return (
    <div className={styles.root} aria-live="polite">
      {refusals.map((refusal) => {
        const key = expiryOrderKey(refusal.itemId, refusal.batchId);
        const reason = reasons[key] ?? '';
        const problem = reason.trim() ? laterBatchReasonProblem(refusal, reason) : null;
        return (
          <div key={key} className={styles.root}>
            <MessageBar intent="warning" layout="multiline">
              <MessageBarBody>
                <MessageBarTitle>
                  {refusal.itemName}: batch {refusal.earlierBatchNumber} goes first
                </MessageBarTitle>
                {expiryOrderText(refusal)} Give batch {refusal.earlierBatchNumber} first, or give the reason for batch{' '}
                {refusal.batchNumber}.
              </MessageBarBody>
              <MessageBarActions>
                <Button size="small" disabled={disabled} onClick={() => onPickInOrder(refusal)}>
                  Pick in expiry order
                </Button>
              </MessageBarActions>
            </MessageBar>
            <Field
              label={`Reason for giving batch ${refusal.batchNumber} of ${refusal.itemName}`}
              required
              hint={`At least ${MIN_LATER_BATCH_REASON} characters, for example the strip in the patient's hand. It is recorded and reviewed.`}
              validationState={problem ? 'error' : 'none'}
              validationMessage={problem ?? undefined}
            >
              <Input
                value={reason}
                maxLength={300}
                disabled={disabled}
                onChange={(_, d) => onReasonChange(key, d.value)}
              />
            </Field>
          </div>
        );
      })}
    </div>
  );
}
