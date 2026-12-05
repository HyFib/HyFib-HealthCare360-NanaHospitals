/**
 * What the pharmacy does with the server's dispensing checks (pure, unit-tested; the server decides).
 *
 * A refill (when it is queued and again when it is dispensed), an e-prescription dispensed more than a day after it was
 * signed and a counter sale get the allergy and interaction check of an e-prescription. What it finds is shown before the
 * hand-over (the check endpoints) and after it (the response). A blocking finding refuses it (`pharmacy.safety_block`, every
 * finding in `data`) until the pharmacist gives the clinical reason for going ahead, which the server audits at Critical;
 * warnings need no reason, and the server records that they were shown.
 *
 * A substitute of another dosage form or release than the one prescribed (or one whose form cannot be read) is refused
 * (`pharmacy.substitution_form_mismatch`, the line and both forms in `data`) until the pharmacist gives the clinical reason
 * for giving it, audited at Critical too.
 *
 * A medicine that would reach an in-patient with no doctor's order behind it (a dose the ward types in on the medication
 * chart; a medicine on an indent or issue with no prescription that is not on the ward chart) gets the same check, and what
 * stops it is refused with no way over it (`medication.order_required`, every finding in `data`): the doctor writes the
 * order over the alert, with the clinical reason, and it is given or issued against that order (review finding
 * medication-safety-4; SRS revision 2.5).
 */

/** The refusal of a hand-over the allergy and interaction check stops. */
export const DISPENSING_SAFETY_BLOCK = 'pharmacy.safety_block';

/** The refusal of a medicine no doctor ordered for the in-patient, over what stops it: no reason lets it go. */
export const ORDER_REQUIRED = 'medication.order_required';

/** The refusal of a substitute of another dosage form or release than the one prescribed. */
export const FORM_MISMATCH = 'pharmacy.substitution_form_mismatch';

/** The shortest clinical reason the server takes for going ahead (the product owner's override rule). */
export const MIN_OVERRIDE_REASON = 10;

/** One finding of the check, as the server sends it: blocking findings stop the hand-over, warnings do not. */
export interface DispensingAlert {
  key: string;
  kind: string;
  severity: string;
  isBlocking: boolean;
  message: string;
  detail: string | null;
  /** A finding the prescriber overrode for that line when signing a prescription dispensed later: shown, not blocking. */
  acknowledgedAtSigning?: boolean;
}

/** What the check finds before a hand-over: whether it is checked at all, whether a finding blocks it, and every finding. */
export interface DispensingSafetyCheck {
  checked: boolean;
  isBlocked: boolean;
  alerts: DispensingAlert[];
}

/** The findings for one customer and set of medicines (or chosen products): a refusal for another set is not shown. */
export interface KeyedAlerts {
  key: string;
  alerts: DispensingAlert[];
}

/** The findings as the screens show them: what stops the hand-over, which asks for a reason, and the warnings, which do not. */
export function splitAlerts(alerts: readonly DispensingAlert[]): {
  blocking: DispensingAlert[];
  warnings: DispensingAlert[];
} {
  return { blocking: alerts.filter((a) => a.isBlocking), warnings: alerts.filter((a) => !a.isBlocking) };
}

/**
 * The findings to show for the hand-over as it stands (`key`): those it was refused with, when it was refused for the same
 * medicines, else those the check found before it; none while neither is known.
 */
export function alertsToShow(
  refused: KeyedAlerts | null,
  key: string,
  checked: DispensingSafetyCheck | undefined,
): DispensingAlert[] {
  if (refused && refused.key === key) {
    return refused.alerts;
  }
  return checked?.alerts ?? [];
}

/** A line refused for its dosage form or release: which line, and the form and release prescribed and given, in words. */
export interface FormMismatch {
  queueLineId: string | null;
  prescribed: string;
  dispensed: string;
}

function isAlert(value: unknown): value is DispensingAlert {
  return (
    typeof value === 'object' &&
    value !== null &&
    'key' in value &&
    'kind' in value &&
    'message' in value &&
    'isBlocking' in value
  );
}

/** The findings a refusal carries, blocking ones first. */
function blockingFirst(data: unknown): DispensingAlert[] {
  const alerts = Array.isArray(data) ? data.filter(isAlert) : [];
  return [...alerts.filter((a) => a.isBlocking), ...alerts.filter((a) => !a.isBlocking)];
}

/** The findings a refused hand-over carries, blocking ones first; null when it was refused for something else. */
export function dispensingAlertsFromProblem(code: string | undefined, data: unknown): DispensingAlert[] | null {
  return code === DISPENSING_SAFETY_BLOCK ? blockingFirst(data) : null;
}

/** The findings a medicine no doctor ordered was refused with, blocking ones first; null when it was refused for something else. */
export function orderRequiredAlertsFromProblem(code: string | undefined, data: unknown): DispensingAlert[] | null {
  return code === ORDER_REQUIRED ? blockingFirst(data) : null;
}

/** The line a refused substitute names, with both forms; null when the refusal was for something else. */
export function formMismatchFromProblem(code: string | undefined, data: unknown): FormMismatch | null {
  if (code !== FORM_MISMATCH || typeof data !== 'object' || data === null) {
    return null;
  }
  const { queueLineId, prescribed, dispensed } = data as Partial<Record<keyof FormMismatch, unknown>>;
  return {
    queueLineId: typeof queueLineId === 'string' ? queueLineId : null,
    prescribed: typeof prescribed === 'string' ? prescribed : 'the form prescribed',
    dispensed: typeof dispensed === 'string' ? dispensed : 'the form chosen',
  };
}

/** What is wrong with a clinical reason for going ahead, or null when the server will take it. */
export function overrideReasonProblem(reason: string, what: string): string | null {
  return reason.trim().length >= MIN_OVERRIDE_REASON
    ? null
    : `Give the clinical reason for ${what} (at least ${MIN_OVERRIDE_REASON} characters).`;
}

/** The reason to send: trimmed, and only when the check asked for one. */
export function reasonToSend(asked: boolean, reason: string): string | null {
  return asked && reason.trim() ? reason.trim() : null;
}
