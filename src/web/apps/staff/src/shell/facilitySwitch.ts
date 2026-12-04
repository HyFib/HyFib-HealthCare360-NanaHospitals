import { create } from 'zustand';

/*
 * A facility switch made in another of the app's windows (review W-7). This window takes up the session's new tokens and
 * its live-update connection opens again with them, but its screen stays as it is, with what was typed in it: the user is
 * told the session now works in the new facility, and goes on to the home screen when they are ready, asked first about
 * anything not saved.
 */

/** The window switching facility itself says so first: it starts afresh at the home screen, and is told nothing. */
let switchingHere = false;

export function switchingFacilityHere(): void {
  switchingHere = true;
}

/** The switch here failed before the session took it up: a later one from another window is told as usual. */
export function notSwitchingFacilityHere(): void {
  switchingHere = false;
}

/** The facility the session moved to in another window, while this window's screen was opened in the previous one. */
export const useFacilityMoved = create<{ movedTo: string | null }>(() => ({ movedTo: null }));

/** The session's facility changed: tells this window's user, unless this window switched it. */
export function facilityChanged(facilityName: string | null): void {
  if (switchingHere) {
    switchingHere = false;
    return;
  }
  useFacilityMoved.setState({ movedTo: facilityName ?? 'another facility' });
}

export function forgetFacilityMoved(): void {
  useFacilityMoved.setState({ movedTo: null });
}
