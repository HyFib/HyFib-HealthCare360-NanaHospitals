import {
  auth,
  createApiClient,
  isDesktop,
  noteSavingPaused,
  noteServerFailure,
  useConnection,
  useSession,
  whenUnlocked,
  type ClientType,
} from '@hc360/core';

export const clientType: ClientType = isDesktop ? 'desktop' : 'web';

/**
 * The staff app's single API client. The UI is served by the HC360 Server, so every call is same-origin; the
 * access token lives in memory and the refresh token in an HttpOnly cookie.
 */
export const api = createApiClient({
  clientType,
  getAccessToken: () => useSession.getState().accessToken,
  refreshAccessToken: () => auth.refresh(),
  onSessionExpired: () => useSession.getState().clear(),
  onSessionLocked: () => useSession.getState().setLocked(true),
  // What the screens behind the lock ask for waits for it, and is asked again once unlocked (SRS UX-11).
  waitForUnlock: whenUnlocked,
  onReachability: (reachable) => useConnection.getState().setReachable(reachable),
  // Answered, but with a failure that names no reason: is the server's database down? (The offline copy is offered then.)
  onServerFailure: noteServerFailure,
  // A save refused while saving is paused (strict replication's standby mode): the banner says so at once.
  onSavingPaused: noteSavingPaused,
});
