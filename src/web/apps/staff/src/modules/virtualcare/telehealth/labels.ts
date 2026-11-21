import { formatTime } from '@hc360/core';
import type { StatusTone } from '@hc360/ui';
import type { AdmittedPerson, TelehealthRole, TelehealthStatus } from './api';

export const sessionStatusText: Record<TelehealthStatus, { label: string; tone: StatusTone }> = {
  Scheduled: { label: 'Scheduled', tone: 'informative' },
  WaitingRoom: { label: 'Patient waiting', tone: 'warning' },
  InProgress: { label: 'In progress', tone: 'brand' },
  Completed: { label: 'Completed', tone: 'success' },
  Cancelled: { label: 'Cancelled', tone: 'danger' },
  Missed: { label: 'Missed', tone: 'danger' },
};

/**
 * Who a participant joined as. A guest is whoever opened the SMS link, under the name they gave: the patient, or anyone
 * the link reached, so the label does not call them the patient.
 */
export const roleLabel: Record<TelehealthRole, string> = {
  Clinician: 'Doctor',
  Patient: 'Patient (portal)',
  Guest: 'Guest (SMS link)',
};

/** Sessions that can still be joined, started or changed. */
export function isSessionOpen(status: TelehealthStatus): boolean {
  return status === 'Scheduled' || status === 'WaitingRoom' || status === 'InProgress';
}

/** How the doctor's screens name someone admitted to the call: when, and whether they are connected now. */
export function admittedLabel(person: AdmittedPerson): string {
  return person.inCall || !person.leftAt
    ? `admitted ${formatTime(person.admittedAt)}, in the call`
    : `admitted ${formatTime(person.admittedAt)}, not connected since ${formatTime(person.leftAt)}`;
}

/**
 * The warning beside anyone waiting while somebody is admitted to the call (TEL-03), from the server's list of who is
 * admitted, so it stays when the patient's connection drops: whoever waits joined separately (a forwarded link, another
 * device), and an admitted person who lost the connection comes back by themselves, never through the waiting room.
 */
export function alreadyAdmittedNotice(admitted: readonly AdmittedPerson[]): string | null {
  if (admitted.length === 0) {
    return null;
  }
  const who = admitted.map((person) => `${person.displayName} (${admittedLabel(person)})`).join('; ');
  const dropped = admitted.some((person) => !person.inCall);
  return (
    `Already admitted to this call: ${who}. Whoever is waiting joined separately, from another device or as another ` +
    'person: admit them only if you know who they are, and decline anyone else.' +
    (dropped
      ? ' Someone admitted who lost the connection comes back by themselves when it returns, without waiting.'
      : '')
  );
}
