/**
 * The name a guest gives before joining with the SMS link (TEL-03). The link works for whoever it reaches, so the doctor
 * sees each person waiting by the name they give, never filled in with the patient's, and admits or declines them. The
 * hub keeps it by the same rule (VirtualCare `TelehealthGuestName`), so a name this page accepts is never refused there.
 * It is kept for this tab only, so joining again after a drop or a reload does not ask again.
 */

export const GUEST_NAME_MIN = 2;
export const GUEST_NAME_MAX = 60;

/** Control characters, and invisible formatting ones other than the joiners Indian scripts use. */
const NOT_ALLOWED = /\p{Cc}|(?![‌‍])\p{Cf}/u;

/** The name as the hub keeps it (spaces at the ends gone, runs of spaces made one), or null when it is not one. */
export function cleanGuestName(typed: string): string | null {
  const clean = typed.split(/\s+/u).filter(Boolean).join(' ');
  return clean.length >= GUEST_NAME_MIN && clean.length <= GUEST_NAME_MAX && !NOT_ALLOWED.test(clean) ? clean : null;
}

const nameKey = (sessionId: string) => `hc360:portal:tele-name:${sessionId}`;

export function readGuestName(sessionId: string): string | null {
  try {
    const kept = sessionStorage.getItem(nameKey(sessionId));
    return kept === null ? null : cleanGuestName(kept);
  } catch {
    return null;
  }
}

export function keepGuestName(sessionId: string, name: string): void {
  try {
    sessionStorage.setItem(nameKey(sessionId), name);
  } catch {
    // Without storage the page asks again after a reload.
  }
}
