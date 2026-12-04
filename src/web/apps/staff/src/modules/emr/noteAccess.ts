import { formatDateOnly } from '@hc360/core';
import type { EncounterDetail } from './api';

/**
 * What the signed-in user may do with an open note (maker-checker, slice 15), as the server says:
 * - `write`: its author, or a doctor covering for them (the same stay's care team, a handover, or for a resident's note
 *   the consultant the patient is under), writes and signs it;
 * - `scribe`: an account that writes for its doctor writes it, and its doctor signs it;
 * - `readOnly`: any other doctor reads it, and writes their own findings in a note of their own.
 *
 * An older server says nothing, and anyone who may write encounters writes the note, as before.
 */
export type NoteAccess = 'write' | 'scribe' | 'readOnly';

export function noteAccess(encounter: Pick<EncounterDetail, 'status' | 'mayWrite' | 'maySign'>): NoteAccess {
  if (encounter.status === 'InProgress' && encounter.mayWrite === false) {
    return 'readOnly';
  }
  return encounter.maySign === false && encounter.status === 'InProgress' ? 'scribe' : 'write';
}

/**
 * Signing the note books its follow-up: an out-patient note does; a note of a stay, or an in-patient one, never does, so
 * its follow-up date is neither checked nor warned about at signing (as the server has it).
 */
export function booksFollowUp(encounter: Pick<EncounterDetail, 'admissionId' | 'type'>): boolean {
  return encounter.admissionId === null && encounter.type !== 'InPatient';
}

/** The follow-up date (YYYY-MM-DD) has passed on `today`: signing is refused, as the note would book no follow-up. */
export function followUpPassed(followUp: string | null, today: string): boolean {
  return followUp !== null && followUp !== '' && followUp < today;
}

/**
 * The sign dialog's line about the follow-up: whether signing books one. A follow-up is booked for a date after the day of
 * signing, so one that has passed, or is today, books none.
 */
export function followUpSignLine(followUp: string | null, today: string, books = true): { ok: boolean; text: string } {
  if (!followUp) {
    return { ok: true, text: 'No follow-up date' };
  }
  const day = formatDateOnly(followUp);
  if (!books) {
    return { ok: true, text: `Follow-up on ${day}` };
  }
  if (followUpPassed(followUp, today)) {
    return { ok: false, text: `The follow-up date, ${day}, has passed: choose a new date, or take it off, to sign` };
  }
  return followUp === today
    ? { ok: false, text: `Follow-up on ${day}, today: no follow-up visit is booked for it` }
    : { ok: true, text: `Follow-up on ${day}` };
}
