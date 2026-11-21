/**
 * A guest's re-join credential (TEL-03). The SMS link works for whoever it reaches, so the hub gives each browser that
 * joins with it a credential of its own, and a join presenting it goes straight back into a running call only once the
 * doctor has admitted that browser. Anyone else who opens the link, and this browser without it, waits for the doctor.
 * It is kept in this tab's session storage only, never in the address, so it does not outlive the tab, and it does not
 * travel with a forwarded, copied or bookmarked link.
 */

const rejoinKey = (sessionId: string) => `hc360:portal:tele-rejoin:${sessionId}`;

export function readRejoinCredential(sessionId: string): string | null {
  try {
    return sessionStorage.getItem(rejoinKey(sessionId));
  } catch {
    return null;
  }
}

export function keepRejoinCredential(sessionId: string, credential: string): void {
  try {
    sessionStorage.setItem(rejoinKey(sessionId), credential);
  } catch {
    // Without storage the doctor admits this browser again after a drop.
  }
}

export function forgetRejoinCredential(sessionId: string): void {
  try {
    sessionStorage.removeItem(rejoinKey(sessionId));
  } catch {
    // Nothing was kept.
  }
}
