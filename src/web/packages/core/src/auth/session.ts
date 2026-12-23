import { create } from 'zustand';
import { ApiError, CORRELATION_HEADER, LANGUAGE_HEADER, toApiError } from '../api/errors';
import type { ClientType } from '../api/client';
import { forgetRememberedKeys } from '../api/rememberedKeys';
import { clearDrafts, closeDrafts, openDrafts } from './drafts';

export interface FacilityOption {
  id: string;
  code: string;
  name: string;
}

/** Mirrors the server's AuthUser (GET /api/v1/auth/me). */
export interface AuthUser {
  id: string;
  userName: string;
  displayName: string;
  type: 'staff' | 'patient' | 'service';
  facilityId: string | null;
  facilityName: string | null;
  practitionerId: string | null;
  patientId: string | null;
  roles: string[];
  permissions: string[];
  facilities: FacilityOption[];
  mfaEnabled: boolean;
  hasPin: boolean;
  mustChangePassword: boolean;
  /**
   * What the session may do: change its password or set up two-step verification first, or nothing but unlock while
   * its screen is locked (the server keeps the lock; the user keeps their permissions for the screens behind it).
   */
  restriction: 'password' | 'mfa-setup' | 'locked' | null;
  /** The password must be changed because a sign-in found it published from data breaches (SRS SEC-01). */
  passwordBreached?: boolean;
  /**
   * The hospital lets staff unlock the lock screen with the device's Windows Hello, fingerprint or face (the
   * `ui.biometricUnlock` setting). The PIN and the password work either way.
   */
  biometricUnlock?: boolean;
  /**
   * The user holds Administration permissions that this session cannot use: administration works only in HC360 Desktop
   * on a computer IT has enrolled (SRS SEC-08). `permissions` already leaves them out; the app says where they are.
   */
  administrationNeedsDesktop?: boolean;
}

export interface AuthResult {
  accessToken?: string | null;
  expiresAt?: string | null;
  user?: AuthUser | null;
  mfaRequired?: boolean;
  challengeId?: string | null;
  restriction?: string | null;
  /**
   * The key the user's drafts are kept encrypted with on this computer (SRS DED-10): the same in each of their sessions,
   * and not given while the session is locked or must first change its password or set up two-step verification.
   */
  draftKey?: string | null;
  /**
   * The session's idle limit, in minutes: unused that long, the server ends it. A sign-out the server could not be told
   * of is kept as long (`SIGN_OUT_PENDING`).
   */
  idleMinutes?: number | null;
}

export type SessionStatus = 'unknown' | 'authenticated' | 'anonymous';

interface SessionState {
  status: SessionStatus;
  accessToken: string | null;
  expiresAt: number | null;
  user: AuthUser | null;
  /** Screen locked after inactivity (session still valid; requires PIN/password to continue). */
  locked: boolean;
  /** The idle limit, in minutes, of the session this page holds or last held, as the server gave it with the session. */
  idleMinutes: number | null;
  setAuth(result: AuthResult): void;
  setUser(user: AuthUser): void;
  setLocked(locked: boolean): void;
  clear(): void;
}

type SessionKeyListener = (userId: string, key: string) => void;
const sessionKeyListeners = new Set<SessionKeyListener>();

/**
 * Tells `listener` the key the server gives the signed-in user (AuthResult.draftKey) each time it comes:
 * at sign-in, refresh and unlock. The staff app derives the key of its offline copy from it. Answers the unsubscribe.
 */
export function onSessionKey(listener: SessionKeyListener): () => void {
  sessionKeyListeners.add(listener);
  return () => sessionKeyListeners.delete(listener);
}

/** In-memory session. The refresh token lives only in an HttpOnly cookie, never in JavaScript. */
export const useSession = create<SessionState>((set, get) => ({
  status: 'unknown',
  accessToken: null,
  expiresAt: null,
  user: null,
  locked: false,
  idleMinutes: null,
  // A result never unlocks the screen by itself: only unlocking does (setLocked). The server locks a session left
  // unused even when the app did not, and says so with the "locked" restriction.
  setAuth: (result) => {
    set((state) => ({
      status: result.accessToken ? 'authenticated' : state.status,
      accessToken: result.accessToken ?? state.accessToken,
      expiresAt: result.expiresAt ? Date.parse(result.expiresAt) : state.expiresAt,
      user: result.user ?? state.user,
      locked: state.locked || result.user?.restriction === 'locked',
      idleMinutes: result.idleMinutes ?? state.idleMinutes,
    }));
    const userId = get().user?.id;
    if (result.draftKey && userId) {
      void openDrafts(userId, result.draftKey);
      for (const listener of sessionKeyListeners) {
        listener(userId, result.draftKey);
      }
    }
  },
  setUser: (user) => set({ user }),
  // Unlocking is use of the session: kept for a page that opens next, so its own user's reload is not taken for nobody.
  setLocked: (locked) => {
    set({ locked });
    if (!locked && get().status === 'authenticated') {
      keepUse(Date.now());
    }
  },
  // The session is over: the server ended it (it expired, perhaps during an outage while the user was typing, or was
  // ended elsewhere), or it was signed out (`auth.logout`, which first removes the user's drafts, and forgets the keys of
  // writes whose outcome was not known, when they signed out themselves). The user's drafts are closed; those kept on
  // this computer stay, encrypted under the user's key, for them to find once they sign in again (SRS DED-10), and so do
  // the keys of the writes in them, so that saving one again does not save it twice. The drafts go once they are
  // `DRAFT_KEPT_DAYS` old without their user signing in here (`openDrafts`). The use kept for a page that opens next is
  // forgotten too: nobody uses this session any more.
  clear: () => {
    closeDrafts();
    forgetUse();
    set({ status: 'anonymous', accessToken: null, expiresAt: null, user: null, locked: false });
  },
}));

/** True when the user holds the permission (the Super Administrator's "*" grants everything). */
export function hasPermission(
  user: AuthUser | null | undefined,
  permission: string | readonly string[] | undefined,
): boolean {
  if (!permission || permission.length === 0) {
    return true;
  }
  if (!user) {
    return false;
  }
  if (user.permissions.includes('*')) {
    return true;
  }
  return typeof permission === 'string'
    ? user.permissions.includes(permission)
    : permission.some((p) => user.permissions.includes(p));
}

let clientType: ClientType = 'web';
let transport: typeof fetch | undefined;
let refreshing: Promise<string | null> | null = null;
let refreshTimer: ReturnType<typeof setTimeout> | undefined;
let lastActivity = Date.now();

/** When this page took up the session it holds (signed in, or restored it); null while it holds none. */
let heldFrom: number | null = null;
useSession.subscribe((state, previous) => {
  if (state.status !== 'authenticated') {
    heldFrom = null;
  } else if (previous.status !== 'authenticated') {
    heldFrom = Date.now();
  }
  if (state.user && state.user.id !== previous.user?.id) {
    keepWindowUser(state.user.id);
  }
});

/**
 * The user whose session this window last held, kept for its reloads (in sessionStorage, which each window has its own
 * of): the screen a session ended on is someone's, and the sign-in page takes the next user back to it only if it is
 * theirs (review W-3).
 */
const WINDOW_USER = 'hc360:window-user';

/** The same, for this page: what it knows without storage. */
let windowUser: string | null = null;

function keepWindowUser(userId: string): void {
  windowUser = userId;
  try {
    sessionStorage.setItem(WINDOW_USER, userId);
  } catch {
    // No storage: this page still knows, though a reload of the window will not.
  }
}

/** The user whose session this window last held (`WINDOW_USER`), if it is known. */
export function lastUserHere(): string | null {
  try {
    return windowUser ?? sessionStorage.getItem(WINDOW_USER);
  } catch {
    return windowUser;
  }
}

/** Sign-outs in this window, or told by another: an answer that left before one is not taken up after it. */
let signOuts = 0;

/** `fetch`: sends the sign-in's requests in place of the browser's own, as `ApiClientConfig.fetch` does the app's. */
export function configureAuth(options: { clientType: ClientType; fetch?: typeof fetch }): void {
  clientType = options.clientType;
  transport = options.fetch;
}

// The app's windows on this computer (browser tabs, HC360 Desktop's second windows) share one session, so use of any of
// them is use of all: each tells the others, at most every few seconds, so none locks the screen under someone working
// in another.
const ACTIVITY_SHARE_MS = 5_000;
const activityChannel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('hc360:activity');
// Outside a browser (tests run in Node), the channel must not keep the process alive.
(activityChannel as { unref?: () => void } | null)?.unref?.();
let lastShared = 0;
activityChannel?.addEventListener('message', () => {
  lastActivity = Date.now();
});

/**
 * The last use of the session on this computer, kept for a page that opens next (a reload, a new window): opening a
 * page is no sign of the session's user at the screen, so the page tells the server of this use, or of none, never of
 * its own opening (review W-1). Kept only while a session is in use and unlocked, and forgotten when it ends.
 */
const KEPT_USE = 'hc360:last-use';

/** What a page that has seen no use of its session says when it refreshes (`X-HC360-Idle`; AuthService.NoUseReported). */
const NO_USE = 'none';

function keptUse(): number | null {
  try {
    const at = Number(localStorage.getItem(KEPT_USE));
    return Number.isFinite(at) && at > 0 && at <= Date.now() ? at : null;
  } catch {
    return null;
  }
}

function keepUse(at: number): void {
  try {
    localStorage.setItem(KEPT_USE, String(at));
  } catch {
    // No storage (private mode, or blocked): a page that opens next says it has seen no use.
  }
}

function forgetUse(): void {
  try {
    localStorage.removeItem(KEPT_USE);
  } catch {
    // No storage: nothing kept.
  }
}

const activityListeners = new Set<() => void>();

/**
 * Calls `listener` at each use of the app in this window, before the use is noted: it can still read when the last one was
 * (`lastActivityAt`), for `useIdle`. Answers the unsubscribe.
 */
export function beforeActivity(listener: () => void): () => void {
  activityListeners.add(listener);
  return () => activityListeners.delete(listener);
}

/**
 * Notes that someone is using the app now. Key presses, clicks, touches and scrolling count by themselves; an app calls
 * this for use the browser does not see, such as a video consultation in progress. It counts for the app's other
 * windows too, and for a page that opens next while the session is in use and unlocked.
 */
export function markActivity(): void {
  const now = Date.now();
  for (const listener of activityListeners) {
    listener();
  }
  lastActivity = now;
  if (now - lastShared >= ACTIVITY_SHARE_MS) {
    lastShared = now;
    activityChannel?.postMessage(null);
    const { status, locked } = useSession.getState();
    if (status === 'authenticated' && !locked) {
      keepUse(now);
    }
  }
}

/**
 * What a refresh tells the server of use (`X-HC360-Idle`): whole seconds since the session was last used, here since this
 * page took it up or in another of the app's windows, or else as kept for a page that opens; `none` when there was none.
 * Use of the page before it held the session (the sign-in page, or moving the mouse while a reloaded page restores it)
 * is not use of the session.
 */
function useReport(): string {
  const at = heldFrom !== null && lastActivity >= heldFrom ? lastActivity : keptUse();
  return at === null ? NO_USE : String(Math.max(0, Math.floor((Date.now() - at) / 1000)));
}

// The signs of use the idle lock (useIdle) and the server both count from, so they agree on when it was last used.
if (typeof window !== 'undefined') {
  for (const name of ['mousemove', 'mousedown', 'keydown', 'touchstart', 'wheel'] as const) {
    window.addEventListener(name, markActivity, { passive: true, capture: true });
  }
}

/**
 * When someone last used the app, in this window or another of its windows (milliseconds since the epoch). The use kept
 * on this computer counts too: a window the browser froze in the background has not heard yet of use in another.
 */
export function lastActivityAt(): number {
  return Math.max(lastActivity, keptUse() ?? 0);
}

/**
 * Resolves once the screen is unlocked (true), or the session is over (false): for a request the server refused because
 * the screen is locked, to be sent again when it can be answered. Rejects when `signal` aborts first.
 */
export function whenUnlocked(signal?: AbortSignal): Promise<boolean> {
  return new Promise((resolve, reject) => {
    const settle = (state: { status: SessionStatus; locked: boolean }): boolean => {
      if (state.status === 'anonymous') {
        resolve(false);
        return true;
      }
      if (!state.locked && state.status === 'authenticated') {
        resolve(true);
        return true;
      }
      return false;
    };
    if (signal?.aborted) {
      reject(signal.reason);
      return;
    }
    if (settle(useSession.getState())) {
      return;
    }
    const stop = () => {
      unsubscribe();
      signal?.removeEventListener('abort', onAbort);
    };
    const onAbort = () => {
      stop();
      reject(signal?.reason);
    };
    const unsubscribe = useSession.subscribe((state) => {
      if (settle(state)) {
        stop();
      }
    });
    signal?.addEventListener('abort', onAbort, { once: true });
  });
}

async function authFetch(
  path: string,
  body?: unknown,
  headers?: Record<string, string>,
  signal?: AbortSignal,
): Promise<AuthResult> {
  const response = await (transport ?? fetch)(`/api/v1/auth/${path}`, {
    method: 'POST',
    credentials: 'same-origin',
    headers: {
      'Content-Type': 'application/json',
      Accept: 'application/json',
      'X-HC360-Client': clientType,
      [CORRELATION_HEADER]: crypto.randomUUID(),
      ...headers,
    },
    body: body === undefined ? undefined : JSON.stringify(body),
    signal,
  });
  if (!response.ok) {
    throw await toApiError(response);
  }
  return response.status === 204 ? {} : ((await response.json()) as AuthResult);
}

/*
 * A sign-out the server has not heard of yet (review W-1). Signed out while the server could not be reached (an outage,
 * the WiFi down), the session ends here at once, but its refresh cookie, which script cannot remove, stays in the browser,
 * and the session stays open on the server: the next reload on this computer would take it up again, unlocked. So the
 * sign-out is kept on this computer until the server has it: before this app takes up any session again (a refresh, a
 * page opening, another window's), the server is told first, and while it cannot be told no session is taken up. Signing
 * in replaces the cookie, after which there is nothing left to tell. It is kept with when it was made, and only as long
 * as the session could still be taken up: its idle limit.
 */
const SIGN_OUT_PENDING = 'hc360:sign-out-pending';

/** How long signing out waits for the server before it ends the session here and tells the server later. */
const SIGN_OUT_WAIT_MS = 8_000;

/**
 * How long a sign-out the server has not had is kept: the session's idle limit, as the server gave it with the session
 * (`AuthResult.idleMinutes`: `Security:SessionIdleMinutes` for staff, `PortalSessionIdleMinutes` for the portal, as the
 * hospital set them). Nobody has used the session since it was signed out, so by then the server ends it at its next
 * refresh; before then, the page that opens reports no use, and a staff session comes back locked. Where no limit was
 * given (a session taken up from an older server), a day: longer than a session lasts.
 */
const SIGN_OUT_PENDING_FALLBACK_MS = 24 * 3600_000;

/** A sign-out the server has not had: when it was made, and how long it is kept. */
interface PendingSignOut {
  at: number;
  keep: number;
}

/** Where the browser keeps nothing (private mode, storage blocked or full): this page still knows. */
let signOutPendingHere: PendingSignOut | null = null;

function stillPending(pending: PendingSignOut | null, now: number): boolean {
  return pending !== null && now - pending.at < pending.keep;
}

function storedSignOut(): PendingSignOut | null {
  const kept = localStorage.getItem(SIGN_OUT_PENDING);
  if (kept === null) {
    return null;
  }
  try {
    const parsed = JSON.parse(kept) as Partial<PendingSignOut> | number;
    // An older page kept the time alone.
    return typeof parsed === 'number'
      ? { at: parsed, keep: SIGN_OUT_PENDING_FALLBACK_MS }
      : { at: Number(parsed.at), keep: Number(parsed.keep) || SIGN_OUT_PENDING_FALLBACK_MS };
  } catch {
    return { at: Number.NaN, keep: 0 };
  }
}

function signOutPending(): boolean {
  const now = Date.now();
  if (signOutPendingHere !== null) {
    if (stillPending(signOutPendingHere, now)) {
      return true;
    }
    signOutPendingHere = null;
  }
  try {
    if (stillPending(storedSignOut(), now)) {
      return true;
    }
    // None, or older than the session could still be taken up, or not one this app kept.
    localStorage.removeItem(SIGN_OUT_PENDING);
    return false;
  } catch {
    return false;
  }
}

function keepSignOutPending(pending: boolean): void {
  signOutPendingHere = null;
  const { idleMinutes } = useSession.getState();
  const signOut: PendingSignOut = {
    at: Date.now(),
    keep: idleMinutes ? idleMinutes * 60_000 : SIGN_OUT_PENDING_FALLBACK_MS,
  };
  try {
    if (pending) {
      localStorage.setItem(SIGN_OUT_PENDING, JSON.stringify(signOut));
    } else {
      localStorage.removeItem(SIGN_OUT_PENDING);
    }
  } catch {
    signOutPendingHere = pending ? signOut : null;
  }
}

/** Tells the server of the sign-out it has not had yet. True once it has it: the session is over there too. */
async function tellSignOut(): Promise<boolean> {
  try {
    await authFetch('logout', undefined, undefined, AbortSignal.timeout(SIGN_OUT_WAIT_MS));
    keepSignOutPending(false);
    return true;
  } catch {
    // Unreachable still, or the server could not save it: kept for the next time.
    return false;
  }
}

/** Before a sign-in: the session signed out before it ends on the server first, where the server can be reached. */
async function tellPendingSignOut(): Promise<void> {
  if (signOutPending()) {
    await tellSignOut();
  }
}

/*
 * Signing out in one of the app's windows ends the session in the others (review W-2): they share it (one refresh
 * cookie), and one left on the previous user's screens would take up the next user's session through the cookie, so
 * that what was typed there for one person would be saved as another.
 */
interface SignedOutMessage {
  signedOut: true;
  /** Signed out of a locked screen for someone else: the drafts, and the keys of writes in them, stay. */
  keepDrafts: boolean;
}

/**
 * The session was moved to another facility in one of the app's windows (`auth.switchedFacility`): the others take up its
 * new tokens at once (review W-7), rather than go on with the previous facility's until their next refresh.
 */
interface FacilitySwitchedMessage {
  facilitySwitched: true;
}

type SessionMessage = SignedOutMessage | FacilitySwitchedMessage;

const sessionChannel = typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel('hc360:session');
(sessionChannel as { unref?: () => void } | null)?.unref?.();
sessionChannel?.addEventListener('message', (event: MessageEvent<SessionMessage | null>) => {
  const message = event.data;
  if (message && 'facilitySwitched' in message) {
    if (useSession.getState().status === 'authenticated') {
      void auth.refresh();
    }
    return;
  }
  if (message?.signedOut !== true) {
    return;
  }
  signOuts++;
  clearTimeout(refreshTimer);
  if (!message.keepDrafts) {
    forgetRememberedKeys();
  }
  if (useSession.getState().status !== 'anonymous') {
    useSession.getState().clear();
  }
});

/** What the portal adds to an OTP request: the language the patient chose and the proof of work. */
export interface OtpOptions {
  language?: string;
  headers?: Record<string, string>;
}

function otpHeaders({ language, headers }: OtpOptions): Record<string, string> | undefined {
  const all = { ...(language ? { [LANGUAGE_HEADER]: language } : {}), ...headers };
  return Object.keys(all).length > 0 ? all : undefined;
}

function accept(result: AuthResult): AuthResult {
  if (result.accessToken) {
    useSession.getState().setAuth(result);
    scheduleRefresh();
  }
  return result;
}

/**
 * A sign-in's session: it holds the cookie now, so a sign-out kept for an earlier one has nothing left to tell. Signing in
 * is use of the session, kept for a page that opens next (`useReport`).
 */
function signedIn(result: AuthResult): AuthResult {
  if (result.accessToken) {
    keepSignOutPending(false);
    keepUse(Date.now());
  }
  return accept(result);
}

export const auth = {
  async login(
    userName: string,
    password: string,
    device?: { deviceId?: string; deviceSecret?: string; facilityId?: string },
  ) {
    await tellPendingSignOut();
    return signedIn(await authFetch('login', { userName, password, ...device }));
  },

  async verifyMfa(challengeId: string, code: string) {
    await tellPendingSignOut();
    return signedIn(await authFetch('mfa', { challengeId, code }));
  },

  /**
   * `language`: the one the patient chose in the portal, so that a refusal (too many codes…) comes in it.
   * `headers`: the portal's proof of work (`X-HC360-Proof`), which the server asks for here.
   */
  async requestOtp(phone: string, options: OtpOptions = {}) {
    return authFetch('otp/request', { phone }, otpHeaders(options)) as Promise<
      AuthResult & { challengeId: string; expiresAt: string; maskedPhone: string }
    >;
  },

  async verifyOtp(challengeId: string, code: string, options: OtpOptions = {}) {
    await tellPendingSignOut();
    return signedIn(await authFetch('otp/verify', { challengeId, code }, otpHeaders(options)));
  },

  /** Adopts tokens returned by other auth endpoints (change password, MFA enable). */
  apply(result: AuthResult): AuthResult {
    return accept(result);
  },

  /**
   * Adopts the tokens of a facility switch, and has the app's other windows take up the session's new tokens at once: they
   * share the session, which is now in the new facility, and a window left on the previous one's tokens would go on
   * getting its live updates and could not follow the new one's (review W-7).
   */
  switchedFacility(result: AuthResult): AuthResult {
    accept(result);
    sessionChannel?.postMessage({ facilitySwitched: true } satisfies FacilitySwitchedMessage);
    return result;
  },

  /**
   * Single-flight refresh, taking turns with the app's other windows (`oneWindowAtATime`); network failures keep the
   * session (WiFi blips must not sign people out). It tells the server how long nobody has used the app (`useReport`),
   * since refreshing alone, in the background, is no sign of anyone at the screen: the server locks the screen and ends
   * the session by that.
   *
   * No session is taken up while a sign-out on this computer has not reached the server: it is sent first, and the
   * session ends here whether or not it can be (review W-1). Nor is one that belongs to someone else: the app's windows
   * share the refresh cookie, so after another user signed in elsewhere on this computer it renews their session, and
   * this window's screens, the previous user's, must not carry on in it (review W-2).
   */
  refresh(): Promise<string | null> {
    refreshing ??= oneWindowAtATime(async () => {
      try {
        if (signOutPending()) {
          await tellSignOut();
          endHere();
          return null;
        }
        const before = signOuts;
        const result = await authFetch('refresh', undefined, { 'X-HC360-Idle': useReport() });
        if (before !== signOuts || signOutPending()) {
          // Signed out (here, or in another window) while the answer was on its way: it is not taken up.
          endHere();
          return null;
        }
        const held = useSession.getState().user;
        if (held && result.user && result.user.id !== held.id) {
          endHere();
          return null;
        }
        accept(result);
        return result.accessToken ?? null;
      } catch (error) {
        if (error instanceof ApiError && (error.status === 401 || error.status === 403)) {
          useSession.getState().clear();
          return null;
        }
        return useSession.getState().accessToken;
      } finally {
        refreshing = null;
      }
    });
    return refreshing;
  },

  /**
   * Restores the session from the refresh cookie on app start. Without it the sign-in page shows. Whether the server
   * said the session is over (it expired while the app was closed, or during an outage) or could not answer (a server
   * error, the WiFi down), nobody signed out, so the drafts stay for their user to find once signed in again (SRS
   * DED-10). The page has just opened, so it tells the server only of use it knows of (`useReport`): a session left
   * unused for the idle lock time comes back locked, whoever reloaded the page.
   */
  async restore(): Promise<boolean> {
    const token = await auth.refresh();
    if (!token) {
      useSession.setState({ status: 'anonymous', accessToken: null, expiresAt: null, user: null, locked: false });
    }
    return token !== null;
  },

  /**
   * The server says the session is over, in answer to something other than a refresh (an unlock, say): it ends here as
   * it did there, without signing out, so the drafts stay for the same user's next sign-in.
   */
  ended(): void {
    clearTimeout(refreshTimer);
    useSession.getState().clear();
  },

  /**
   * Ends the session, on the server too. Signed out by its own user, their drafts go with it (they were asked first), so
   * nothing they typed stays for the next user, and so do the keys of writes whose outcome was not known. `keepDrafts` is
   * for a session ended by someone else, as from a locked screen ("Not Asha? Sign out"), or by a user who never had their
   * drafts open in it: nobody chose to discard them, so they stay, sealed under the user's key, for the user's next
   * sign-in, with those keys.
   *
   * The session ends here at once, and in the app's other windows (review W-2); the server is told next, and where it
   * cannot be reached the sign-out is kept until it has it (review W-1).
   */
  async logout(options: { keepDrafts?: boolean } = {}) {
    const userId = useSession.getState().user?.id;
    const keepDrafts = options.keepDrafts === true;
    signOuts++;
    clearTimeout(refreshTimer);
    keepSignOutPending(true);
    if (!keepDrafts) {
      clearDrafts(userId);
      forgetRememberedKeys();
    }
    // The screens go at once, here and in the app's other windows, without waiting for the server.
    sessionChannel?.postMessage({ signedOut: true, keepDrafts } satisfies SignedOutMessage);
    useSession.getState().clear();
    await tellSignOut();
  },
};

/** The session ends in this window (not on the server): its screens go, and nothing renews it. */
function endHere(): void {
  clearTimeout(refreshTimer);
  useSession.getState().clear();
}

/**
 * The app's windows on this computer share one refresh cookie, which the server replaces at every refresh. One presented
 * again once replaced is a stolen copy to the server, which ends the session (after a short grace for an answer lost on
 * the WiFi, which it answers once more and retires the replacement). Windows refreshing at the same moment (all of them
 * after an unlock in one, timers that fall together) would present the same cookie, and the browser would keep whichever
 * answer came last: possibly a retired one, which signs everyone out at the next refresh. So the windows take turns,
 * under a Web Lock that only this site's windows share, and each presents the cookie the one before it was given.
 * Where the browser has no Web Locks, a window refreshes on its own, as before.
 */
const REFRESH_LOCK = 'hc360:auth-refresh';

function oneWindowAtATime<T>(work: () => Promise<T>): Promise<T> {
  const locks = typeof navigator === 'undefined' ? undefined : navigator.locks;
  return locks ? locks.request(REFRESH_LOCK, work) : work();
}

/** Refresh a minute before the access token expires so requests never stall on a 401 round-trip. */
function scheduleRefresh(): void {
  clearTimeout(refreshTimer);
  const expiresAt = useSession.getState().expiresAt;
  if (!expiresAt) {
    return;
  }
  const dueIn = Math.max(expiresAt - Date.now() - 60_000, 5_000);
  refreshTimer = setTimeout(() => void auth.refresh(), dueIn);
}
