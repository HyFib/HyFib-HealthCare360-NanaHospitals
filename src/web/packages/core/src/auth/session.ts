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
}

export type SessionStatus = 'unknown' | 'authenticated' | 'anonymous';

interface SessionState {
  status: SessionStatus;
  accessToken: string | null;
  expiresAt: number | null;
  user: AuthUser | null;
  /** Screen locked after inactivity (session still valid; requires PIN/password to continue). */
  locked: boolean;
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
  // A result never unlocks the screen by itself: only unlocking does (setLocked). The server locks a session left
  // unused even when the app did not, and says so with the "locked" restriction.
  setAuth: (result) => {
    set((state) => ({
      status: result.accessToken ? 'authenticated' : state.status,
      accessToken: result.accessToken ?? state.accessToken,
      expiresAt: result.expiresAt ? Date.parse(result.expiresAt) : state.expiresAt,
      user: result.user ?? state.user,
      locked: state.locked || result.user?.restriction === 'locked',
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
  setLocked: (locked) => set({ locked }),
  // The session is over: the server ended it (it expired, perhaps during an outage while the user was typing, or was
  // ended elsewhere), or it was signed out (`auth.logout`, which first removes the user's drafts when they signed out
  // themselves). The keys of writes whose outcome was not known are forgotten, and the user's drafts are closed; those
  // kept on this computer stay, encrypted under the user's key, for them to find once they sign in again (SRS DED-10).
  // They go once they are `DRAFT_KEPT_DAYS` old without their user signing in here (`openDrafts`).
  clear: () => {
    closeDrafts();
    forgetRememberedKeys();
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
let refreshing: Promise<string | null> | null = null;
let refreshTimer: ReturnType<typeof setTimeout> | undefined;
let lastActivity = Date.now();

export function configureAuth(options: { clientType: ClientType }): void {
  clientType = options.clientType;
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
 * Notes that someone is using the app now. Key presses, clicks, touches and scrolling count by themselves; an app calls
 * this for use the browser does not see, such as a video consultation in progress. It counts for the app's other
 * windows too.
 */
export function markActivity(): void {
  const now = Date.now();
  lastActivity = now;
  if (activityChannel && now - lastShared >= ACTIVITY_SHARE_MS) {
    lastShared = now;
    activityChannel.postMessage(null);
  }
}

// The signs of use the idle lock (useIdle) and the server both count from, so they agree on when it was last used.
if (typeof window !== 'undefined') {
  for (const name of ['mousemove', 'mousedown', 'keydown', 'touchstart', 'wheel'] as const) {
    window.addEventListener(name, markActivity, { passive: true, capture: true });
  }
}

/** When someone last used the app, in this window or another of its windows (milliseconds since the epoch). */
export function lastActivityAt(): number {
  return lastActivity;
}

/** Whole seconds since someone last used the app. */
export function idleSeconds(): number {
  return Math.max(0, Math.floor((Date.now() - lastActivity) / 1000));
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

async function authFetch(path: string, body?: unknown, headers?: Record<string, string>): Promise<AuthResult> {
  const response = await fetch(`/api/v1/auth/${path}`, {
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
  });
  if (!response.ok) {
    throw await toApiError(response);
  }
  return response.status === 204 ? {} : ((await response.json()) as AuthResult);
}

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

export const auth = {
  async login(
    userName: string,
    password: string,
    device?: { deviceId?: string; deviceSecret?: string; facilityId?: string },
  ) {
    return accept(await authFetch('login', { userName, password, ...device }));
  },

  async verifyMfa(challengeId: string, code: string) {
    return accept(await authFetch('mfa', { challengeId, code }));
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
    return accept(await authFetch('otp/verify', { challengeId, code }, otpHeaders(options)));
  },

  /** Adopts tokens returned by other auth endpoints (change password, MFA enable, facility switch). */
  apply(result: AuthResult): AuthResult {
    return accept(result);
  },

  /**
   * Single-flight refresh, taking turns with the app's other windows (`oneWindowAtATime`); network failures keep the
   * session (WiFi blips must not sign people out). It tells the server how long nobody has used the app, since refreshing
   * alone, in the background, is no sign of anyone at the screen: the server locks the screen and ends the session by
   * that.
   */
  refresh(): Promise<string | null> {
    refreshing ??= oneWindowAtATime(async () => {
      try {
        const result = await authFetch('refresh', undefined, { 'X-HC360-Idle': String(idleSeconds()) });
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
   * DED-10).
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
   * nothing they typed stays for the next user. `keepDrafts` is for a session ended by someone else, as from a locked
   * screen ("Not Asha? Sign out"), or by a user who never had their drafts open in it: nobody chose to discard them, so
   * they stay, sealed under the user's key, for the user's next sign-in.
   */
  async logout(options: { keepDrafts?: boolean } = {}) {
    const userId = useSession.getState().user?.id;
    try {
      await authFetch('logout');
    } catch {
      // Sign out locally even if the server is unreachable.
    }
    clearTimeout(refreshTimer);
    if (!options.keepDrafts) {
      clearDrafts(userId);
    }
    useSession.getState().clear();
  },
};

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
