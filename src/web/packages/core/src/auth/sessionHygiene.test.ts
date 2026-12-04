// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from 'vitest';
import { rememberedKey, rememberKey } from '../api/rememberedKeys';
import type * as Session from './session';
import { auth, useSession, type AuthUser } from './session';

/**
 * Sessions on shared ward computers (review T5). A sign-out the server could not be told of is kept until it is, while the
 * session could still be taken up (W-1), and a page that has just opened tells the server of no use of its own, but of
 * the last use kept on the computer: signing in and unlocking count (W-1). Signing out in one window ends the session in
 * the others, and no window takes up another user's session through the cookie they share (W-2); a facility switch in one
 * has the others take up the new tokens at once (W-7). The keys of writes whose outcome is not known go only when their
 * user signs out (W-5). A window remembers whose session it held, for the sign-in page after a reload (W-3).
 */

const asha: AuthUser = {
  id: 'u-asha',
  userName: 'asha',
  displayName: 'Asha Rao',
  type: 'staff',
  facilityId: null,
  facilityName: null,
  practitionerId: null,
  patientId: null,
  roles: ['Nurse'],
  permissions: ['patients.read'],
  facilities: [],
  mfaEnabled: false,
  hasPin: true,
  mustChangePassword: false,
  restriction: null,
};

const ravi: AuthUser = { ...asha, id: 'u-ravi', userName: 'ravi', displayName: 'Ravi Kumar' };

const PENDING = 'hc360:sign-out-pending';
const KEPT_USE = 'hc360:last-use';

function answer(status: number, body?: unknown): Response {
  return new Response(body === undefined ? null : JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

const offline = () => Promise.reject(new TypeError('Failed to fetch'));
const signedOut = () => new Response(null, { status: 204 });

type Answers = Partial<Record<'refresh' | 'logout' | 'login', () => Response | Promise<Response>>>;

/** The server as the app's pages see it: each auth call answered by its path, as the test sets the answers. */
function server(answers: Answers) {
  const calls: { path: string; idle: string | null }[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init: RequestInit) => {
      const path = url.replace('/api/v1/auth/', '') as keyof Answers;
      calls.push({ path, idle: new Headers(init.headers).get('X-HC360-Idle') });
      const reply = answers[path];
      if (!reply) {
        throw new Error(`No answer for ${path}`);
      }
      return reply();
    }),
  );
  return { calls, answers, paths: () => calls.map((call) => call.path) };
}

type Page = typeof Session;

const pages: Page[] = [];

/** A page of the app: its own copy of the session code, as each window and each reload has. */
async function openPage(): Promise<Page> {
  vi.resetModules();
  const page = await import('./session');
  pages.push(page);
  return page;
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
  // The pages of a test share this test's window, which a browser's would not: none of them is left holding a session
  // that the next test's use of the window would count for.
  for (const page of [...pages.splice(0), { useSession }]) {
    page.useSession.setState({ status: 'unknown', accessToken: null, expiresAt: null, user: null, locked: false });
  }
  localStorage.clear();
  sessionStorage.clear();
});

describe('signing out while the server cannot be reached (W-1)', () => {
  it('ends the session here at once, and takes up no session again until the server has the sign-out', async () => {
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    const api = server({ logout: offline, refresh: () => answer(200, { accessToken: 't2', user: asha }) });

    await page.auth.logout();

    expect(page.useSession.getState().status).toBe('anonymous');
    expect(localStorage.getItem(PENDING)).not.toBeNull();

    // The next person reloads the page while the server is still away: the session is not taken up from its cookie.
    expect(await (await openPage()).auth.restore()).toBe(false);
    expect(api.paths()).toEqual(['logout', 'logout']);

    // The server is back: it is told first, the session is over there too, and still nothing is taken up.
    api.answers.logout = signedOut;
    expect(await (await openPage()).auth.restore()).toBe(false);
    expect(api.paths()).toEqual(['logout', 'logout', 'logout']);
    expect(localStorage.getItem(PENDING)).toBeNull();

    // Told once: the page after that asks for its session as usual.
    api.answers.refresh = () => answer(401, { code: 'auth.session_ended' });
    expect(await (await openPage()).auth.restore()).toBe(false);
    expect(api.paths().at(-1)).toBe('refresh');
  });

  it('keeps the sign-out of a locked screen for someone else too ("Not Asha? Sign out")', async () => {
    const page = await openPage();
    page.useSession
      .getState()
      .setAuth({ accessToken: 't1', expiresAt: null, user: { ...asha, restriction: 'locked' } });
    const api = server({ logout: offline, refresh: () => answer(200, { accessToken: 't2', user: asha }) });

    await page.auth.logout({ keepDrafts: true });

    expect(await (await openPage()).auth.restore()).toBe(false);
    expect(api.paths()).not.toContain('refresh');
  });

  it('takes up nothing in a window still open on the session: it ends there instead', async () => {
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    localStorage.setItem(PENDING, String(Date.now()));
    const api = server({ logout: offline, refresh: () => answer(200, { accessToken: 't2', user: asha }) });

    expect(await page.auth.refresh()).toBeNull();

    expect(page.useSession.getState().status).toBe('anonymous');
    expect(api.paths()).toEqual(['logout']);
  });

  it("is kept for the session's idle limit, as the server gave it, and dropped after it", async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-02T09:00:00Z'));
    const page = await openPage();
    // A hospital that keeps unused sessions for eight hours.
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    page.auth.apply({ accessToken: 't1', expiresAt: null, user: asha, idleMinutes: 480 });
    const api = server({ logout: offline, refresh: () => answer(401, { code: 'auth.session_ended' }) });
    await page.auth.logout();

    // Seven hours on the session could still be taken up: the server is told first.
    vi.setSystemTime(new Date('2026-12-02T16:00:00Z'));
    expect(await (await openPage()).auth.restore()).toBe(false);
    expect(api.paths()).toEqual(['logout', 'logout']);

    // Past its idle limit the server has ended it anyway: the page asks for its session as usual.
    vi.setSystemTime(new Date('2026-12-02T17:01:00Z'));
    expect(await (await openPage()).auth.restore()).toBe(false);
    expect(api.paths()).toEqual(['logout', 'logout', 'refresh']);
    expect(localStorage.getItem(PENDING)).toBeNull();
  });

  it('tells the server of the sign-out it missed before signing in again', async () => {
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    const api = server({ logout: offline });
    await page.auth.logout();

    api.answers.logout = signedOut;
    api.answers.login = () => answer(200, { accessToken: 't3', expiresAt: null, user: ravi });
    await page.auth.login('ravi', 'Evening rounds at nine');

    expect(api.paths()).toEqual(['logout', 'logout', 'login']);
    expect(localStorage.getItem(PENDING)).toBeNull();
    expect(page.useSession.getState().user?.id).toBe('u-ravi');
  });
});

describe('a page that has just opened (W-1)', () => {
  it('tells the server of no use when it knows of none, not of its own opening', async () => {
    const api = server({ refresh: () => answer(200, { accessToken: 't2', expiresAt: null, user: asha }) });
    const page = await openPage();

    // Whoever reloaded it moves the mouse while it restores the session: that is no use of the session.
    window.dispatchEvent(new Event('mousemove'));
    await page.auth.restore();

    expect(api.calls[0]).toEqual({ path: 'refresh', idle: 'none' });
  });

  it('tells the server of the last use of the session kept on this computer, by the page before it or another', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-02T09:00:00Z'));
    const before = await openPage();
    before.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    before.markActivity();

    vi.setSystemTime(new Date('2026-12-02T09:01:30Z'));
    const api = server({ refresh: () => answer(200, { accessToken: 't2', expiresAt: null, user: asha }) });
    await (await openPage()).auth.restore();

    expect(api.calls[0]?.idle).toBe('90');
  });

  it('counts signing in as use of the session, for the page that opens next', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-02T09:00:00Z'));
    server({ login: () => answer(200, { accessToken: 't1', expiresAt: null, user: asha }) });
    await (await openPage()).auth.login('asha', 'Morning rounds at seven');

    // Nobody touches the screen after signing in; its user reloads the page a few minutes later.
    vi.setSystemTime(new Date('2026-12-02T09:04:00Z'));
    const api = server({ refresh: () => answer(200, { accessToken: 't2', expiresAt: null, user: asha }) });
    await (await openPage()).auth.restore();

    expect(api.calls[0]).toEqual({ path: 'refresh', idle: '240' });
  });

  it('counts unlocking as use of the session, for the page that opens next', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-02T09:00:00Z'));
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    page.useSession.getState().setLocked(true);

    vi.setSystemTime(new Date('2026-12-02T09:30:00Z'));
    page.useSession.getState().setLocked(false);

    expect(localStorage.getItem(KEPT_USE)).toBe(String(Date.parse('2026-12-02T09:30:00Z')));
  });

  it('keeps no use of a locked screen, and forgets the use once the session ends', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-12-02T09:00:00Z'));
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    page.useSession.getState().setLocked(true);

    page.markActivity();
    expect(localStorage.getItem(KEPT_USE)).toBeNull();

    page.useSession.getState().setLocked(false);
    vi.setSystemTime(new Date('2026-12-02T09:00:06Z'));
    page.markActivity();
    expect(localStorage.getItem(KEPT_USE)).toBe(String(Date.parse('2026-12-02T09:00:06Z')));

    page.useSession.getState().clear();
    expect(localStorage.getItem(KEPT_USE)).toBeNull();
  });
});

describe("the app's other windows (W-2)", () => {
  it('end the session too when it is signed out in one of them', async () => {
    server({ logout: signedOut });
    const first = await openPage();
    const second = await openPage();
    first.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    second.useSession.getState().setAuth({ accessToken: 't1b', expiresAt: null, user: asha });

    await first.auth.logout();

    await vi.waitFor(() => expect(second.useSession.getState().status).toBe('anonymous'));
    expect(second.useSession.getState().accessToken).toBeNull();
  });

  it('take up no session from a refresh answered after the sign-out, and keep the sign-out for the server', async () => {
    let answerRefresh: (response: Response) => void = () => undefined;
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string) =>
        url.endsWith('/refresh')
          ? new Promise<Response>((resolve) => (answerRefresh = resolve))
          : Promise.reject(new TypeError('Failed to fetch')),
      ),
    );
    const first = await openPage();
    const second = await openPage();
    first.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    second.useSession.getState().setAuth({ accessToken: 't1b', expiresAt: null, user: asha });

    // The second window's refresh is on its way when the user signs out in the first, while the server is away.
    const refreshed = second.auth.refresh();
    await first.auth.logout();
    answerRefresh(answer(200, { accessToken: 't2', expiresAt: null, user: asha }));

    expect(await refreshed).toBeNull();
    expect(second.useSession.getState().status).toBe('anonymous');
    expect(localStorage.getItem(PENDING)).not.toBeNull();
  });

  it('do not take up the session of someone who signed in elsewhere, through the cookie they share', async () => {
    server({ refresh: () => answer(200, { accessToken: 't-ravi', expiresAt: null, user: ravi }) });
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });

    // Asha's screens stay in this window while Ravi signs in in another: what she typed must not save as Ravi.
    expect(await page.auth.refresh()).toBeNull();

    expect(page.useSession.getState().status).toBe('anonymous');
    expect(page.useSession.getState().accessToken).toBeNull();
  });
});

describe("a facility switch in one of the app's windows (W-7)", () => {
  it('has the others take up the new tokens at once', async () => {
    const mumbai = { ...asha, facilityId: 'f-mumbai', facilityName: 'Mumbai' };
    server({ refresh: () => answer(200, { accessToken: 't-mumbai', expiresAt: null, user: mumbai }) });
    const first = await openPage();
    const second = await openPage();
    first.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    second.useSession.getState().setAuth({ accessToken: 't1b', expiresAt: null, user: asha });

    first.auth.switchedFacility({ accessToken: 't-switched', expiresAt: null, user: mumbai });

    await vi.waitFor(() => expect(second.useSession.getState().accessToken).toBe('t-mumbai'));
    expect(second.useSession.getState().user?.facilityId).toBe('f-mumbai');
    expect(first.useSession.getState().accessToken).toBe('t-switched');
  });
});

describe('the user whose session a window held (W-3)', () => {
  it('is remembered for its reloads', async () => {
    const page = await openPage();
    page.useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });
    page.useSession.getState().clear();

    expect(page.lastUserHere()).toBe('u-asha');
    expect((await openPage()).lastUserHere()).toBe('u-asha');
  });
});

describe('the keys of writes whose outcome is not known (W-5)', () => {
  it('stay when the server ends the session, for the write made again from its draft once signed in again', () => {
    rememberKey('receipt-1', 'key-1');
    useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });

    // It expired during an outage, or the server ended it: nobody signed out.
    auth.ended();

    expect(rememberedKey('receipt-1')).toBe('key-1');
  });

  it('stay when someone else signs the user out of a locked screen, as the drafts do', async () => {
    server({ logout: signedOut });
    rememberKey('receipt-1', 'key-1');
    useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });

    await auth.logout({ keepDrafts: true });

    expect(rememberedKey('receipt-1')).toBe('key-1');
  });

  it('go when their user signs out', async () => {
    server({ logout: signedOut });
    rememberKey('receipt-1', 'key-1');
    useSession.getState().setAuth({ accessToken: 't1', expiresAt: null, user: asha });

    await auth.logout();

    expect(rememberedKey('receipt-1')).toBeUndefined();
  });
});
