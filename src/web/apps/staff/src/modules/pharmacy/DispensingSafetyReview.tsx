import {
  Caption1,
  Field,
  MessageBar,
  MessageBarBody,
  MessageBarTitle,
  Text,
  Textarea,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { MIN_OVERRIDE_REASON, overrideReasonProblem, splitAlerts, type DispensingAlert } from './dispensingSafety';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  list: {
    margin: 0,
    paddingInlineStart: tokens.spacingHorizontalL,
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
    textAlign: 'start',
  },
});

/** The findings, one to a line, with what the check adds about each. */
function AlertList({ alerts }: { alerts: readonly DispensingAlert[] }) {
  const styles = useStyles();
  return (
    <ul className={styles.list}>
      {alerts.map((alert) => (
        <li key={alert.key}>
          <Text>{alert.message}</Text>
          {alert.acknowledgedAtSigning && <Caption1 block>Overridden by the prescriber when signing.</Caption1>}
          {alert.detail && <Caption1 block>{alert.detail}</Caption1>}
        </li>
      ))}
    </ul>
  );
}

/**
 * What the allergy and interaction check found for a refill, a dispensing or a counter sale, before it is made. What stops
 * it asks for the pharmacist's clinical reason for going ahead (at least ten characters), which the server keeps in the
 * audit trail at Critical. Warnings ask for nothing: they are shown here, the pharmacist tells the patient, and the server
 * records that they were shown.
 */
export function DispensingSafetyReview({
  alerts,
  reason,
  onReasonChange,
  what,
  disabled,
}: {
  alerts: readonly DispensingAlert[];
  reason: string;
  onReasonChange: (reason: string) => void;
  /** What going ahead is, in words: "queuing the refill anyway". */
  what: string;
  disabled?: boolean;
}) {
  const styles = useStyles();
  const { blocking, warnings } = splitAlerts(alerts);
  const problem = reason.trim() ? overrideReasonProblem(reason, what) : null;
  if (alerts.length === 0) {
    return null;
  }
  return (
    <div className={styles.root} aria-live="polite">
      {blocking.length > 0 && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>The allergy and interaction check stops this</MessageBarTitle>
            <AlertList alerts={blocking} />
          </MessageBarBody>
        </MessageBar>
      )}
      {warnings.length > 0 && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>
              {warnings.length === 1 ? 'A warning' : `${warnings.length} warnings`} from the allergy and interaction
              check
            </MessageBarTitle>
            <AlertList alerts={warnings} />
            <Caption1 block>No reason is needed: tell the patient. That they were shown is recorded.</Caption1>
          </MessageBarBody>
        </MessageBar>
      )}
      {blocking.length > 0 && (
        <Field
          label={`Clinical reason for ${what}`}
          required
          hint={`At least ${MIN_OVERRIDE_REASON} characters. It is recorded and reviewed.`}
          validationState={problem ? 'error' : 'none'}
          validationMessage={problem ?? undefined}
        >
          <Textarea
            value={reason}
            onChange={(_, d) => onReasonChange(d.value)}
            maxLength={1000}
            rows={2}
            disabled={disabled}
          />
        </Field>
      )}
    </div>
  );
}

/**
 * What the allergy and interaction check found for a medicine that would reach an in-patient with no doctor's order: a dose
 * typed in on the medication chart, or a medicine on an indent or issue with no prescription that is not on the ward chart
 * (`medication.order_required`). What stops it cannot be gone over here, with a reason or without: the doctor writes the
 * order over the alert, with the clinical reason, and it is given or issued against that order (review finding
 * medication-safety-4). Warnings ask for nothing.
 */
export function UnorderedMedicineReview({
  alerts,
  then,
}: {
  alerts: readonly DispensingAlert[];
  /** What to do once the doctor has written the order, in words: "then chart the dose against it". */
  then: string;
}) {
  const styles = useStyles();
  const { blocking, warnings } = splitAlerts(alerts);
  if (alerts.length === 0) {
    return null;
  }
  return (
    <div className={styles.root} aria-live="polite">
      {blocking.length > 0 && (
        <MessageBar intent="error" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>The allergy and interaction check stops this</MessageBarTitle>
            <AlertList alerts={blocking} />
            <Text block>
              No doctor has ordered it for the patient, so it cannot go over this. Ask the doctor to write the order,
              with the clinical reason for going ahead, {then}.
            </Text>
          </MessageBarBody>
        </MessageBar>
      )}
      {warnings.length > 0 && (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>
              {warnings.length === 1 ? 'A warning' : `${warnings.length} warnings`} from the allergy and interaction
              check
            </MessageBarTitle>
            <AlertList alerts={warnings} />
          </MessageBarBody>
        </MessageBar>
      )}
    </div>
  );
}

/**
 * What the check found, after the hand-over: the findings gone ahead over with the pharmacist's reason, and the warnings,
 * for the pharmacist to counsel the patient on. Nothing when it found nothing.
 */
export function DispensingSafetyFindings({ alerts }: { alerts: readonly DispensingAlert[] | undefined }) {
  const { blocking, warnings } = splitAlerts(alerts ?? []);
  if (blocking.length === 0 && warnings.length === 0) {
    return null;
  }
  return (
    <MessageBar intent="warning" layout="multiline">
      <MessageBarBody>
        <MessageBarTitle>Tell the patient what the allergy and interaction check found</MessageBarTitle>
        {blocking.length > 0 && (
          <>
            <Text weight="semibold">Given over these, with your reason</Text>
            <AlertList alerts={blocking} />
          </>
        )}
        {warnings.length > 0 && (
          <>
            <Text weight="semibold">Warnings</Text>
            <AlertList alerts={warnings} />
          </>
        )}
      </MessageBarBody>
    </MessageBar>
  );
}
