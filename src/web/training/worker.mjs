// The HC360 staff training portal at https://hc360.hyfib.com/training (src/web/training/README.md).
//
// It runs as the script of the demo's Worker, hc360-demo, for /training and /training/* only (the assets setting
// "run_worker_first"); everything else is the demo, served by the static assets exactly as before. Bindings:
//   DB      D1 hc360-training (migrations/): accounts, sessions, what each person watched, quiz attempts
//   VIDEOS  R2 hc360-training-videos: videos/<module id>.mp4
//   ASSETS  the static assets: the demo, and the portal's pages and scripts under /training/static/ (ui/)
//
// The videos, chapters, steps and quiz banks are bundled in from content/ (content/build.mjs). The quiz answers stay
// here: a browser sees a question's answer and explanation only after it has submitted the attempt.

import DEPARTMENTS from './content/departments.json' with { type: 'json' };
import MODULE_LIST from './content/modules.json' with { type: 'json' };
import QUIZ from './content/quiz.json' with { type: 'json' };
import ROLE_MODULES from './content/roles.json' with { type: 'json' };
import {
  DUMMY_HASH,
  hashPassword,
  normalizePassword,
  randomToken,
  sha256Hex,
  temporaryPassword,
  verifyPassword,
} from './lib/crypto.mjs';
import { makeUsernames, MAX_PASSWORD, nameKey, passwordProblem, videosForRoles } from './lib/accounts.mjs';
import { csvCell, parseRange, readCookie, resolveRange } from './lib/http.mjs';
import { cleanRanges, plausible, unionSeconds, watchedPercent, WINDOW_MS } from './lib/progress.mjs';
import {
  clock,
  drawQuestions,
  partsRemaining,
  PASS_PERCENT,
  QUIZ_SIZE,
  quizUnlocked,
  REWATCH_SECONDS,
  rewatchParts,
  scoreAttempt,
  UNLOCK_PERCENT,
} from './lib/quiz.mjs';

import { cleanName, mayManage, MAX_PEOPLE, parsePeople, resolveRoles } from './lib/staff.mjs';

const MODULES = new Map(MODULE_LIST.map((m) => [m.id, m]));
const QUESTIONS = new Map(
  Object.values(QUIZ)
    .flat()
    .map((q) => [q.id, q]),
);

const COOKIE = 'hc360t';
const SESSION_MS = 12 * 60 * 60 * 1000;
/** A session's expiry moves on with use, written at most this often. */
const SESSION_REFRESH_MS = 5 * 60 * 1000;
/**
 * Wrong passwords (at sign-in, or at a password change) counted over the last 15 minutes (migrations/0003), by address
 * (Cloudflare's CF-Connecting-IP; an IPv6 address by its /64, which one computer may have all of):
 * - `pair` from one address to one account lock that account for that address, so that someone guessing elsewhere
 *   cannot keep the person out;
 * - `account` to one account from any addresses lock it everywhere, except on a browser that has signed in to it before
 *   (its known-device cookie), so that guessing from many addresses cannot keep the person out either;
 * - `address` from one address to any user names slow that address to one password checked each `throttleMs`: a right
 *   password still signs in, so a hospital's staff behind one address are never all kept out.
 */
export const LIMITS = Object.freeze({
  windowMs: 15 * 60 * 1000,
  pair: 5,
  account: 20,
  address: 50,
  throttleMs: 10_000,
});
/** A browser that has signed in to an account is known to it for this long (known_devices, the cookie hc360d). */
const DEVICE_MS = 180 * 24 * 60 * 60 * 1000;
const DEVICE_COOKIE = 'hc360d';
/** A temporary password from HR (a new account, or a reset) signs in for this long. */
export const TEMPORARY_PASSWORD_MS = 72 * 60 * 60 * 1000;
// 64 KB: a list of 100 people to add at once, with long names and four roles each, is more than 16 KB of JSON.
const MAX_BODY = 64 * 1024;
const CSP = "default-src 'self'; media-src 'self'; frame-ancestors 'none'";
const SIGN_IN_FAILED =
  'Sign-in failed. Check your user name and password, and try again. After 5 wrong passwords in a row, the account is locked for 15 minutes.';
const TOO_MANY = {
  error: 'too_many_attempts',
  message: 'Many wrong passwords have come from this network. Wait 10 seconds, then try again.',
};
const ACCOUNT_LOCKED = {
  error: 'locked',
  message: 'There have been too many wrong passwords for this account. Wait 15 minutes, then try again.',
};
const PASSWORD_EXPIRED = {
  error: 'password_expired',
  message: 'This temporary password has expired: it works for 3 days. Ask HR for a new one.',
};

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (url.pathname !== '/training' && !url.pathname.startsWith('/training/')) return env.ASSETS.fetch(request);
    const cx = { request, env, url, now: Date.now(), cookies: [], auth: undefined };
    const isStatic = url.pathname.startsWith('/training/static/');
    let response;
    try {
      response = isStatic ? await staticFile(cx) : await route(cx);
    } catch (error) {
      // The path and the error only: never a request's body (it may hold a password).
      console.error(`training portal: ${request.method} ${url.pathname}: ${error?.stack ?? error}`);
      response = url.pathname.startsWith('/training/api/')
        ? json({ error: 'server_error', message: 'Something went wrong. Try again in a minute.' }, 500)
        : new Response('Something went wrong. Try again in a minute.', { status: 500 });
    }
    return finish(response, cx, isStatic);
  },
};

/** Every portal response: the security headers, no caching (except the static files), and any cookie to set. */
function finish(response, cx, cacheable) {
  const out = new Response(response.body, response);
  const h = out.headers;
  h.set('Content-Security-Policy', CSP);
  h.set('X-Content-Type-Options', 'nosniff');
  h.set('Referrer-Policy', 'no-referrer');
  h.set('X-Frame-Options', 'DENY');
  h.set('Strict-Transport-Security', 'max-age=31536000');
  if (!cacheable) h.set('Cache-Control', 'no-store');
  for (const cookie of cx.cookies) h.append('Set-Cookie', cookie);
  return out;
}

const json = (data, status = 200, headers = {}) =>
  new Response(JSON.stringify(data), {
    status,
    headers: { 'Content-Type': 'application/json; charset=utf-8', ...headers },
  });
const text = (body, status, headers = {}) =>
  new Response(body, { status, headers: { 'Content-Type': 'text/plain; charset=utf-8', ...headers } });
const redirect = (location) => new Response(null, { status: 302, headers: { Location: location } });

async function staticFile(cx) {
  if (cx.request.method !== 'GET' && cx.request.method !== 'HEAD')
    return text('Method not allowed', 405, { Allow: 'GET, HEAD' });
  return cx.env.ASSETS.fetch(cx.request);
}

/** A page of ui/ (served at /training/static/<name>.html), answered at the portal's own address. */
async function staticPage(cx, name, status = 200) {
  let res = await cx.env.ASSETS.fetch(new URL(`/training/static/${name}.html`, cx.url));
  const location = res.headers.get('Location');
  if (res.status >= 300 && res.status < 400 && location) res = await cx.env.ASSETS.fetch(new URL(location, cx.url));
  if (!res.ok) throw new Error(`the page ${name}.html is not in the static assets (${res.status})`);
  return new Response(cx.request.method === 'HEAD' ? null : res.body, {
    status,
    headers: { 'Content-Type': 'text/html; charset=utf-8' },
  });
}

async function route(cx) {
  const path = cx.url.pathname.replace(/\/+$/, '');
  if (path.startsWith('/training/api/')) return api(cx, path.slice('/training/api'.length));
  const video = /^\/training\/videos\/([a-z0-9-]+)\.mp4$/.exec(path);
  if (video) return streamVideo(cx, video[1]);
  if (cx.request.method !== 'GET' && cx.request.method !== 'HEAD')
    return text('Method not allowed', 405, { Allow: 'GET, HEAD' });

  const auth = await authenticate(cx);
  const signedIn = (page) => {
    if (!auth) return redirect('/training');
    if (auth.user.mustChange) return redirect('/training/change-password');
    return page();
  };
  if (path === '/training') {
    if (!auth) return staticPage(cx, 'login');
    return signedIn(() => staticPage(cx, 'home'));
  }
  if (path === '/training/change-password') return auth ? staticPage(cx, 'change-password') : redirect('/training');
  const modulePage = /^\/training\/module\/([a-z0-9-]+)$/.exec(path);
  if (modulePage && MODULES.has(modulePage[1])) return signedIn(() => staticPage(cx, 'module'));
  if (path === '/training/report') {
    return signedIn(() => (auth.user.canReport ? staticPage(cx, 'report') : staticPage(cx, 'forbidden', 403)));
  }
  if (/^\/training\/report\/person\/[a-z0-9._-]{1,64}$/.test(path)) {
    return signedIn(() => (auth.user.canReport ? staticPage(cx, 'person') : staticPage(cx, 'forbidden', 403)));
  }
  if (path === '/training/curriculum') {
    return signedIn(() =>
      auth.user.canReport || auth.user.canManage ? staticPage(cx, 'curriculum') : staticPage(cx, 'forbidden', 403),
    );
  }
  if (path === '/training/staff') {
    return signedIn(() => (auth.user.canManage ? staticPage(cx, 'staff') : staticPage(cx, 'forbidden', 403)));
  }
  return staticPage(cx, 'not-found', 404);
}

// ---------------------------------------------------------------------------------------------------------- the API

const ROUTES = [
  ['POST', /^\/login$/, login, { open: true }],
  ['POST', /^\/logout$/, logout, { open: true }],
  ['POST', /^\/change-password$/, changePassword, { duringChange: true }],
  ['GET', /^\/me$/, me],
  ['GET', /^\/module\/([a-z0-9-]+)$/, moduleInfo],
  ['POST', /^\/progress$/, postProgress],
  ['GET', /^\/quiz\/([a-z0-9-]+)\/start$/, startQuiz],
  ['POST', /^\/quiz\/([a-z0-9-]+)\/submit$/, submitQuiz],
  ['GET', /^\/report$/, report, { reporter: true }],
  ['GET', /^\/report\.csv$/, reportCsv, { reporter: true }],
  ['GET', /^\/report\/person\/([a-z0-9._-]{1,64})$/, reportPerson, { reporter: true }],
  ['GET', /^\/staff$/, staffList, { manager: true }],
  ['POST', /^\/staff\/check$/, staffCheck, { manager: true }],
  ['POST', /^\/staff\/create$/, staffCreate, { manager: true }],
  ['POST', /^\/staff\/update$/, staffUpdate, { manager: true }],
  ['POST', /^\/staff\/reset-password$/, resetPassword, { manager: true }],
  ['POST', /^\/staff\/deactivate$/, (cx, auth, body) => setActive(cx, auth, body, false), { manager: true }],
  ['POST', /^\/staff\/activate$/, (cx, auth, body) => setActive(cx, auth, body, true), { manager: true }],
  ['POST', /^\/staff\/rights$/, staffRights, { admin: true }],
  ['GET', /^\/staff\/events$/, staffEvents, { manager: true }],
  ['GET', /^\/curriculum$/, curriculum, { viewer: true }],
];

async function api(cx, path) {
  const method = cx.request.method === 'HEAD' ? 'GET' : cx.request.method;
  const matching = ROUTES.filter(([, pattern]) => pattern.test(path));
  if (!matching.length) return json({ error: 'not_found' }, 404);
  const hit = matching.find(([m]) => m === method);
  if (!hit) return json({ error: 'method_not_allowed' }, 405, { Allow: matching.map(([m]) => m).join(', ') });
  const [, pattern, handler, rules = {}] = hit;
  let body = null;
  if (method === 'POST') {
    body = await readJson(cx);
    if (body instanceof Response) return body;
  }
  let auth = null;
  if (!rules.open) {
    auth = await authenticate(cx);
    if (!auth) return json({ error: 'not_signed_in', message: 'Sign in first.' }, 401);
    if (auth.user.mustChange && !rules.duringChange) {
      return json({ error: 'password_change_required', message: 'Choose a new password first.' }, 403);
    }
    if (
      (rules.reporter && !auth.user.canReport) ||
      (rules.manager && !auth.user.canManage) ||
      (rules.viewer && !auth.user.canReport && !auth.user.canManage) ||
      (rules.admin && !auth.user.isAdmin)
    ) {
      return json({ error: 'forbidden', message: 'You do not have access to this.' }, 403);
    }
  }
  return handler(cx, auth, body, ...pattern.exec(path).slice(1));
}

/** A POST's body: JSON only, small, from this site. Anything else is refused (a Response). */
async function readJson(cx) {
  const h = cx.request.headers;
  const origin = h.get('Origin');
  if ((origin && origin !== cx.url.origin) || h.get('Sec-Fetch-Site') === 'cross-site') {
    // A form on another address, such as the tunnel's own behind the public one: say where to sign in, as the page
    // otherwise says only that the sign-in failed, as if the password were wrong (it was not even checked).
    return json({ error: 'cross_site', message: `Open the portal at ${cx.url.origin}/training to sign in.` }, 403);
  }
  const type = (h.get('Content-Type') ?? '').split(';')[0].trim().toLowerCase();
  if (type !== 'application/json') return json({ error: 'json_required', message: 'Send JSON.' }, 415);
  if (Number(h.get('Content-Length') ?? 0) > MAX_BODY) return json({ error: 'too_large' }, 413);
  const raw = await cx.request.text();
  if (raw.length > MAX_BODY) return json({ error: 'too_large' }, 413);
  try {
    const value = JSON.parse(raw);
    if (value && typeof value === 'object' && !Array.isArray(value)) return value;
  } catch {
    // answered below
  }
  return json({ error: 'bad_json', message: 'Send a JSON object.' }, 400);
}

// ---------------------------------------------------------------------------------------------- accounts, sessions

const sessionCookie = (token) =>
  `${COOKIE}=${token}; Max-Age=${SESSION_MS / 1000}; Path=/training; HttpOnly; Secure; SameSite=Strict`;
const clearedCookie = `${COOKIE}=; Max-Age=0; Path=/training; HttpOnly; Secure; SameSite=Strict`;

const parseList = (text) => {
  try {
    const value = JSON.parse(text ?? '[]');
    return Array.isArray(value) ? value.filter((v) => typeof v === 'string') : [];
  } catch {
    return [];
  }
};

function toUser(row) {
  return {
    id: row.id,
    username: row.username,
    name: row.name,
    department: row.department,
    roles: parseList(row.roles),
    isAdmin: !!row.is_admin,
    canReport: !!row.can_report || !!row.is_admin,
    canManage: !!row.can_manage || !!row.is_admin,
    mustChange: !!row.must_change,
  };
}

const publicUser = (u) => ({
  username: u.username,
  name: u.name,
  department: u.department,
  roles: u.roles,
  isAdmin: u.isAdmin,
  canReport: u.canReport,
  canManage: u.canManage,
});

/** The signed-in person, from the session cookie, or null. Moves the session's expiry on (12 hours from now). */
async function authenticate(cx) {
  if (cx.auth !== undefined) return cx.auth;
  cx.auth = null;
  const token = readCookie(cx.request.headers.get('Cookie'), COOKIE);
  if (!token || !/^[A-Za-z0-9_-]{32,64}$/.test(token)) return null;
  const tokenHash = await sha256Hex(token);
  const row = await cx.env.DB.prepare(
    `SELECT s.expires_at AS expires_at, s.created_at AS signed_in_at, u.id, u.username, u.name, u.department, u.roles,
            u.is_admin, u.can_report, u.can_manage, u.must_change, u.password_hash, u.locked_until
       FROM sessions s JOIN users u ON u.id = s.user_id
      WHERE s.token_hash = ? AND s.expires_at > ? AND u.active = 1`,
  )
    .bind(tokenHash, cx.now)
    .first();
  if (!row) return null;
  if (row.expires_at - cx.now < SESSION_MS - SESSION_REFRESH_MS) {
    await cx.env.DB.prepare('UPDATE sessions SET expires_at = ? WHERE token_hash = ?')
      .bind(cx.now + SESSION_MS, tokenHash)
      .run();
    cx.cookies.push(sessionCookie(token));
  }
  cx.auth = {
    user: toUser(row),
    tokenHash,
    signedInAt: row.signed_in_at,
    passwordHash: row.password_hash,
    lockedUntil: row.locked_until ?? 0,
  };
  return cx.auth;
}

const cleanUsername = (value) => (typeof value === 'string' ? value.trim().toLowerCase() : '');

/**
 * The address the limits count by: an IPv4 address as it is; an IPv6 address by its first 64 bits ("2001:db8:1:2::/64"),
 * as a network gives each computer a /64 of its own; an IPv4 address written as IPv6 ("::ffff:1.2.3.4") as IPv4.
 */
export function addressKey(raw) {
  const text = String(raw ?? '')
    .trim()
    .toLowerCase();
  if (!text) return 'unknown';
  if (!text.includes(':')) return text.slice(0, 64);
  const mapped = /^::ffff:(\d+\.\d+\.\d+\.\d+)$/.exec(text);
  if (mapped) return mapped[1];
  const [head, tail = ''] = text.split('::');
  const left = head ? head.split(':') : [];
  const right = text.includes('::') ? (tail ? tail.split(':') : []) : [];
  const groups = [...left, ...Array(Math.max(0, 8 - left.length - right.length)).fill('0'), ...right];
  if (groups.length !== 8 || !groups.every((g) => /^[0-9a-f]{1,4}$/.test(g))) return text.slice(0, 64);
  return `${groups
    .slice(0, 4)
    .map((g) => g.replace(/^0+(?=.)/, ''))
    .join(':')}::/64`;
}

/** An address for the log, without the part that names one computer: 198.51.100.x, or the IPv6 address's /64. */
export function maskAddress(raw) {
  if (!raw) return '(none)';
  const key = addressKey(raw);
  return key.includes(':') ? key : key.replace(/\.\d+$/, '.x');
}

let addressLogged = false;
/**
 * Where a request came from, as Cloudflare says (the same under node/server.mjs, behind the tunnel). The first one
 * after a start is logged, to see that it is the person's address and not a proxy's (README.md, "Accounts").
 */
function clientAddress(cx) {
  const raw = cx.request.headers.get('CF-Connecting-IP');
  if (!addressLogged) {
    addressLogged = true;
    console.log(`training portal: the first sign-in since the start came from CF-Connecting-IP ${maskAddress(raw)}`);
  }
  return addressKey(raw);
}

/**
 * A password about to be checked, claimed before it is: the try is written as a failure first, and counted with every
 * earlier one (lower ids), so that tries sent at once cannot all be checked. 'check' (check the password; the row stays,
 * a wrong one, unless forgetClaim takes it back), or, the row taken back unchecked: 'locked' (this account, for this
 * address or, unless `known`, for all) or 'wait' (this address has tried too often: one try in each LIMITS.throttleMs).
 */
async function claimAttempt(db, { username, ip, now, known }) {
  const since = now - LIMITS.windowMs;
  const [, inserted] = await db.batch([
    db.prepare('DELETE FROM sign_in_failures WHERE at < ?').bind(now - 24 * 60 * 60 * 1000),
    db.prepare('INSERT INTO sign_in_failures (at, username, ip) VALUES (?, ?, ?) RETURNING id').bind(now, username, ip),
  ]);
  const id = inserted.results[0].id;
  const row = await db
    .prepare(
      `SELECT COALESCE(SUM(username = ?3 AND ip = ?2), 0) AS pair,
              COALESCE(SUM(username = ?3), 0) AS account,
              COALESCE(SUM(ip = ?2), 0) AS address,
              MAX(CASE WHEN ip = ?2 AND id < ?4 THEN at END) AS previous
         FROM sign_in_failures WHERE at > ?1 AND id <= ?4`,
    )
    .bind(since, ip, username, id)
    .first();
  let state = 'check';
  if (row.pair > LIMITS.pair || (!known && row.account > LIMITS.account)) state = 'locked';
  else if (!known && row.address > LIMITS.address && row.previous > now - LIMITS.throttleMs) state = 'wait';
  if (state !== 'check') await forgetClaim(db, id).run();
  return { state, id };
}

/** A claimed try that was not a wrong password (refused unchecked, or the right password), taken back. */
const forgetClaim = (db, id) => db.prepare('DELETE FROM sign_in_failures WHERE id = ?').bind(id);

/** The known-device cookie's token, when it is this account's and still good. */
async function knownDevice(cx, username) {
  const token = readCookie(cx.request.headers.get('Cookie'), DEVICE_COOKIE);
  if (!token || !/^[A-Za-z0-9_-]{32,64}$/.test(token)) return null;
  const row = await cx.env.DB.prepare(
    'SELECT username FROM known_devices WHERE token_hash = ? AND username = ? AND expires_at > ?',
  )
    .bind(await sha256Hex(token), username, cx.now)
    .first();
  return row ? token : null;
}

const deviceCookie = (token) =>
  `${DEVICE_COOKIE}=${token}; Max-Age=${DEVICE_MS / 1000}; Path=/training/api; HttpOnly; Secure; SameSite=Strict`;

/** Statements that forget an account's wrong passwords: from every address, or (`ip`) from one. */
const forgetFailures = (db, username, ip) =>
  ip
    ? db.prepare('DELETE FROM sign_in_failures WHERE username = ? AND ip = ?').bind(username, ip)
    : db.prepare('DELETE FROM sign_in_failures WHERE username = ?').bind(username);

async function login(cx, _auth, body) {
  const db = cx.env.DB;
  const username = cleanUsername(body.username);
  const password = typeof body.password === 'string' ? body.password : '';
  const failed = () => json({ error: 'sign_in_failed', message: SIGN_IN_FAILED }, 401);
  if (!username || username.length > 64) {
    await verifyPassword(password.slice(0, MAX_PASSWORD), DUMMY_HASH);
    return failed();
  }
  const ip = clientAddress(cx);
  const device = await knownDevice(cx, username);
  const { state, id: claim } = await claimAttempt(db, { username, ip, now: cx.now, known: !!device });
  if (state === 'wait') return json(TOO_MANY, 429, { 'Retry-After': String(LIMITS.throttleMs / 1000) });
  const user = await db
    .prepare(
      'SELECT id, password_hash, must_change, password_expires_at, locked_until, active FROM users WHERE username = ?',
    )
    .bind(username)
    .first();
  const usable =
    user &&
    user.active &&
    !(user.locked_until > cx.now) &&
    state === 'check' &&
    password &&
    password.length <= MAX_PASSWORD;
  // The same work whatever is wrong, so that the time taken does not tell an account that exists from one that does not.
  const matches = await verifyPassword(password.slice(0, MAX_PASSWORD), usable ? user.password_hash : DUMMY_HASH);
  // A wrong password stays counted (claimAttempt wrote it); a locked account's tries were taken back unchecked, so the
  // lock ends 15 minutes after the last wrong password checked.
  if (!usable || !matches) return failed();
  if (user.must_change && user.password_expires_at != null && user.password_expires_at <= cx.now) {
    await forgetClaim(db, claim).run();
    return json(PASSWORD_EXPIRED, 401);
  }
  const token = randomToken(32);
  // This browser is known to the account from now on (or for longer): the lock of wrong passwords from many addresses
  // does not keep it out.
  const deviceToken = device ?? randomToken(32);
  await db.batch([
    db.prepare('UPDATE users SET last_login_at = ? WHERE id = ?').bind(cx.now, user.id),
    forgetFailures(db, username, ip),
    db.prepare('DELETE FROM known_devices WHERE expires_at <= ?').bind(cx.now),
    db
      .prepare(
        `INSERT INTO known_devices (token_hash, username, created_at, expires_at) VALUES (?, ?, ?, ?)
         ON CONFLICT (token_hash) DO UPDATE SET expires_at = excluded.expires_at`,
      )
      .bind(await sha256Hex(deviceToken), username, cx.now, cx.now + DEVICE_MS),
    db.prepare('DELETE FROM sessions WHERE expires_at <= ?').bind(cx.now),
    db
      .prepare('INSERT INTO sessions (token_hash, user_id, expires_at, created_at) VALUES (?, ?, ?, ?)')
      .bind(await sha256Hex(token), user.id, cx.now + SESSION_MS, cx.now),
  ]);
  cx.cookies.push(sessionCookie(token), deviceCookie(deviceToken));
  return json({ ok: true, mustChange: !!user.must_change });
}

async function logout(cx) {
  const token = readCookie(cx.request.headers.get('Cookie'), COOKIE);
  if (token && /^[A-Za-z0-9_-]{32,64}$/.test(token)) {
    await cx.env.DB.prepare('DELETE FROM sessions WHERE token_hash = ?')
      .bind(await sha256Hex(token))
      .run();
  }
  cx.cookies.push(clearedCookie);
  return json({ ok: true });
}

async function changePassword(cx, auth, body) {
  const db = cx.env.DB;
  const current = normalizePassword(typeof body.currentPassword === 'string' ? body.currentPassword : '');
  const next = normalizePassword(typeof body.newPassword === 'string' ? body.newPassword : '');
  const problem = passwordProblem(next, current, auth.user.username);
  if (problem) return json({ error: 'weak_password', message: problem }, 400);
  const device = await knownDevice(cx, auth.user.username);
  // A locked account checks no password here either: a held session must not be a way round the lock. The session's
  // browser counts as known to the account (it signed in), so only this address's lock holds it.
  if (auth.lockedUntil > cx.now) return json(ACCOUNT_LOCKED, 403);
  const ip = clientAddress(cx);
  const { state, id: claim } = await claimAttempt(db, { username: auth.user.username, ip, now: cx.now, known: true });
  if (state === 'locked') return json(ACCOUNT_LOCKED, 403);
  if (!(await verifyPassword(current.slice(0, MAX_PASSWORD), auth.passwordHash))) {
    return json(
      { error: 'wrong_password', message: 'The current password is not right. Type the password you signed in with.' },
      400,
    );
  }
  await db.batch([
    db
      .prepare(
        'UPDATE users SET password_hash = ?, must_change = 0, password_expires_at = NULL, locked_until = NULL WHERE id = ?',
      )
      .bind(await hashPassword(next), auth.user.id),
    forgetClaim(db, claim),
    forgetFailures(db, auth.user.username),
    // Every other browser is no longer known to the account: only this one, if it was.
    db
      .prepare('DELETE FROM known_devices WHERE username = ? AND token_hash != ?')
      .bind(auth.user.username, device ? await sha256Hex(device) : ''),
    // Signed out everywhere else.
    db.prepare('DELETE FROM sessions WHERE user_id = ? AND token_hash != ?').bind(auth.user.id, auth.tokenHash),
  ]);
  return json({ ok: true });
}

// -------------------------------------------------------------------------------------------- modules and progress

/**
 * A person's videos, from their roles (content/roles.json): `required` and `optional`, each with the shared ones first,
 * then by go-live wave. Only the required videos count towards anyone's completion; a person may open, watch and take
 * the quiz of both kinds, and of no other.
 */
const videosOf = (roles) => videosForRoles(roles, ROLE_MODULES, MODULES);
const optionalTo = (user) => videosOf(user.roles).optional;
const isYours = (user, id) => {
  const { required, optional } = videosOf(user.roles);
  return required.includes(id) || optional.includes(id);
};

const mayWatch = (user, id) => user.canReport || isYours(user, id);

/** The questions an attempt got wrong. */
function wrongQuestions(attempt) {
  const ids = parseList(attempt.question_ids);
  const answers = JSON.parse(attempt.answers ?? '[]');
  return ids
    .map((id, i) => [QUESTIONS.get(id), answers[i]])
    .filter(([q, a]) => q && a !== q.answer)
    .map(([q]) => q);
}

const describePart = (mod, p) => ({
  step: p.step,
  at: p.at,
  until: Math.min(p.at + REWATCH_SECONDS, p.next, mod.seconds),
  label: clock(p.at),
});

/** A module's state for one person: watched, attempts, scores, and what the quiz needs next. */
function moduleStatus(mod, watchedSeconds, attempts, watchedSinceFailure) {
  const submitted = attempts.filter((a) => a.submitted_at != null).sort((a, b) => a.submitted_at - b.submitted_at);
  const last = submitted.at(-1) ?? null;
  const firstPass = submitted.find((a) => a.passed);
  const unlocked = quizUnlocked(watchedSeconds, mod.seconds);
  let quiz = unlocked ? 'ready' : 'watch';
  let rewatch = [];
  if (unlocked && last && !last.passed) {
    const parts = rewatchParts(
      mod,
      wrongQuestions(last).map((q) => q.step),
    );
    rewatch = partsRemaining(parts, watchedSinceFailure, mod.seconds).map((p) => describePart(mod, p));
    if (rewatch.length) quiz = 'rewatch';
  }
  return {
    id: mod.id,
    title: mod.title,
    roleLabel: mod.roleLabel,
    wave: mod.wave,
    seconds: mod.seconds,
    watchedSeconds: Math.round(watchedSeconds * 10) / 10,
    watchedPercent: watchedPercent(watchedSeconds, mod.seconds),
    attempts: submitted.length,
    bestScore: submitted.length ? Math.max(...submitted.map((a) => a.score)) : null,
    firstScore: submitted[0]?.score ?? null,
    lastScore: last?.score ?? null,
    passed: !!firstPass,
    passedAt: firstPass?.submitted_at ?? null,
    complete: !!firstPass && unlocked,
    quiz,
    rewatch,
    openAttempt: attempts.some((a) => a.submitted_at == null),
  };
}

/** The status of each of a person's modules (ids), read from D1 in two round trips. */
async function statusesFor(cx, user, ids) {
  if (!ids.length) return [];
  const db = cx.env.DB;
  const [progress, attempts] = await db.batch([
    db.prepare('SELECT module, watched_seconds FROM progress WHERE user_id = ?').bind(user.id),
    db
      .prepare(
        'SELECT id, module, question_ids, answers, score, passed, started_at, submitted_at FROM attempts WHERE user_id = ? ORDER BY started_at, id',
      )
      .bind(user.id),
  ]);
  const watched = new Map(progress.results.map((r) => [r.module, r.watched_seconds]));
  const byModule = new Map(ids.map((id) => [id, []]));
  for (const a of attempts.results) byModule.get(a.module)?.push(a);
  // What has been watched since each failed attempt that is the module's latest.
  const failed = ids
    .map((id) => [
      id,
      byModule
        .get(id)
        .filter((a) => a.submitted_at != null)
        .sort((a, b) => a.submitted_at - b.submitted_at)
        .at(-1),
    ])
    .filter(([, last]) => last && !last.passed);
  const since = new Map();
  if (failed.length) {
    const results = await db.batch(
      failed.map(([id, last]) =>
        db
          .prepare('SELECT from_s, to_s FROM views WHERE user_id = ? AND module = ? AND at > ? AND pending = 0')
          .bind(user.id, id, last.submitted_at),
      ),
    );
    failed.forEach(([id], i) =>
      since.set(
        id,
        results[i].results.map((r) => [r.from_s, r.to_s]),
      ),
    );
  }
  return ids.map((id) => moduleStatus(MODULES.get(id), watched.get(id) ?? 0, byModule.get(id), since.get(id) ?? []));
}

function overall(statuses) {
  const scored = statuses.filter((s) => s.bestScore != null);
  return {
    assigned: statuses.length,
    passed: statuses.filter((s) => s.complete).length,
    averageBest: scored.length ? Math.round(scored.reduce((n, s) => n + s.bestScore, 0) / scored.length) : null,
  };
}

const RULES = {
  quizSize: QUIZ_SIZE,
  passPercent: PASS_PERCENT,
  unlockPercent: UNLOCK_PERCENT,
  rewatchSeconds: REWATCH_SECONDS,
};

async function me(cx, auth) {
  const { required, optional } = videosOf(auth.user.roles);
  const statuses = await statusesFor(cx, auth.user, [...required, ...optional]);
  const modules = statuses.slice(0, required.length);
  // `overall` counts the required videos only.
  return json({
    user: publicUser(auth.user),
    modules,
    optional: statuses.slice(required.length),
    overall: overall(modules),
    rules: RULES,
  });
}

async function moduleInfo(cx, auth, _body, id) {
  const mod = MODULES.get(id);
  if (!mod) return json({ error: 'unknown_module' }, 404);
  const assigned = isYours(auth.user, id);
  if (!assigned && !auth.user.canReport) {
    return json({ error: 'not_assigned', message: 'This module is not on your list.' }, 403);
  }
  const [status = null] = assigned ? await statusesFor(cx, auth.user, [id]) : [];
  const { title, roleLabel, wave, objectives, seconds, chapters } = mod;
  return json({
    user: publicUser(auth.user),
    module: { id, title, roleLabel, wave, objectives, seconds, chapters },
    assigned,
    optional: optionalTo(auth.user).includes(id),
    status,
    rules: RULES,
  });
}

/** The video, from R2, to a signed-in person whose module it is (or who reads the report), with byte ranges. */
async function streamVideo(cx, id) {
  if (cx.request.method !== 'GET' && cx.request.method !== 'HEAD')
    return text('Method not allowed', 405, { Allow: 'GET, HEAD' });
  if (!MODULES.has(id)) return text('Not found', 404);
  const auth = await authenticate(cx);
  if (!auth) return text('Sign in first.', 401);
  if (auth.user.mustChange) return text('Choose a new password first.', 403);
  if (!mayWatch(auth.user, id)) return text('This video is not on your list.', 403);

  const key = `videos/${id}.mp4`;
  const range = parseRange(cx.request.headers.get('Range'));
  const headers = new Headers({ 'Content-Type': 'video/mp4', 'Accept-Ranges': 'bytes' });
  if (cx.request.method === 'HEAD' || range) {
    const meta = await cx.env.VIDEOS.head(key);
    if (!meta) return text('This video has not been uploaded yet.', 404);
    headers.set('ETag', meta.httpEtag);
    if (!range) {
      headers.set('Content-Length', String(meta.size));
      return new Response(null, { status: 200, headers });
    }
    const span = resolveRange(range, meta.size);
    if (!span) {
      headers.set('Content-Range', `bytes */${meta.size}`);
      return new Response(null, { status: 416, headers });
    }
    headers.set('Content-Range', `bytes ${span.start}-${span.end}/${meta.size}`);
    headers.set('Content-Length', String(span.end - span.start + 1));
    if (cx.request.method === 'HEAD') return new Response(null, { status: 206, headers });
    const object = await cx.env.VIDEOS.get(key, { range: { offset: span.start, length: span.end - span.start + 1 } });
    if (!object) return text('This video has not been uploaded yet.', 404);
    return new Response(object.body, { status: 206, headers });
  }
  const object = await cx.env.VIDEOS.get(key);
  if (!object) return text('This video has not been uploaded yet.', 404);
  headers.set('ETag', object.httpEtag);
  headers.set('Content-Length', String(object.size));
  return new Response(object.body, { status: 200, headers });
}

async function postProgress(cx, auth, body) {
  const db = cx.env.DB;
  const mod = MODULES.get(body.module);
  if (!mod) return json({ error: 'unknown_module' }, 404);
  if (!isYours(auth.user, mod.id)) return json({ error: 'not_assigned' }, 403);
  let ranges;
  try {
    ranges = cleanRanges(body.ranges, mod.seconds);
  } catch (error) {
    return json({ error: 'bad_ranges', message: error.message }, 400);
  }
  const claim = unionSeconds(ranges);
  if (claim > 0) {
    // Written first (pending), then checked against the posts accepted and those written before it (lower ids; a
    // pending one written after it checks against this one): two posts at once cannot together claim more than one
    // could (a check before writing let both through), and the first of them is not refused because of the second. A
    // post that fails the check is taken back; one that passes stops being pending, and only then counts as watched.
    const inserted = await db.batch(
      ranges.map(([from, to]) =>
        db
          .prepare(
            'INSERT INTO views (user_id, module, from_s, to_s, at, pending) VALUES (?, ?, ?, ?, ?, 1) RETURNING id',
          )
          .bind(auth.user.id, mod.id, from, to, cx.now),
      ),
    );
    const ids = inserted.map((r) => r.results[0].id);
    const mine = JSON.stringify(ids);
    const { results: posts } = await db
      .prepare(
        `SELECT at, SUM(to_s - from_s) AS seconds FROM views
          WHERE user_id = ? AND at > ? AND id NOT IN (SELECT value FROM json_each(?)) AND (pending = 0 OR id < ?)
          GROUP BY at ORDER BY at DESC LIMIT 2000`,
      )
      .bind(auth.user.id, cx.now - WINDOW_MS, mine, Math.min(...ids))
      .all();
    const check = plausible({ now: cx.now, claim, posts, sessionStart: auth.signedInAt });
    if (!check.ok) {
      await db.prepare('DELETE FROM views WHERE id IN (SELECT value FROM json_each(?))').bind(mine).run();
      return json(
        {
          error: 'implausible_progress',
          message:
            'More of the video was reported than could have been watched in the time. Watch the video at normal speed.',
          claimed: Math.round(check.claimed * 10) / 10,
          allowed: Math.round(check.allowed * 10) / 10,
        },
        422,
      );
    }
    const [, , { results: views }] = await db.batch([
      db.prepare('UPDATE views SET pending = 0 WHERE id IN (SELECT value FROM json_each(?))').bind(mine),
      // A post that stopped half-way (the Worker ended between writing and checking) is never counted.
      db.prepare('DELETE FROM views WHERE user_id = ? AND pending = 1 AND at < ?').bind(auth.user.id, cx.now - 60_000),
      db
        .prepare('SELECT from_s, to_s FROM views WHERE user_id = ? AND module = ? AND pending = 0')
        .bind(auth.user.id, mod.id),
    ]);
    const all = views.map((r) => [r.from_s, r.to_s]);
    // The union only grows: a post that read the views before another's were accepted cannot lower it.
    await db
      .prepare(
        `INSERT INTO progress (user_id, module, watched_seconds, duration, updated_at) VALUES (?, ?, ?, ?, ?)
         ON CONFLICT (user_id, module) DO UPDATE SET
           watched_seconds = MIN(MAX(progress.watched_seconds, excluded.watched_seconds), excluded.duration),
           duration = excluded.duration, updated_at = excluded.updated_at`,
      )
      .bind(auth.user.id, mod.id, Math.min(unionSeconds(all), mod.seconds), mod.seconds, cx.now)
      .run();
  }
  const [status] = await statusesFor(cx, auth.user, [mod.id]);
  return json({ status });
}

// ------------------------------------------------------------------------------------------------------- the quiz

const publicQuestion = (q) => ({ id: q.id, stem: q.stem, options: q.options });

async function startQuiz(cx, auth, _body, id) {
  const db = cx.env.DB;
  const mod = MODULES.get(id);
  if (!mod) return json({ error: 'unknown_module' }, 404);
  if (!isYours(auth.user, id)) return json({ error: 'not_assigned', message: 'This module is not on your list.' }, 403);
  const [status] = await statusesFor(cx, auth.user, [id]);
  if (status.quiz === 'watch') {
    return json(
      {
        error: 'watch_more',
        message: `Watch at least ${UNLOCK_PERCENT}% of the video first. You have watched ${status.watchedPercent}%.`,
        status,
      },
      403,
    );
  }
  if (status.quiz === 'rewatch') {
    return json(
      {
        error: 'rewatch_required',
        message: `Before you try again, watch the video again from ${status.rewatch.map((p) => p.label).join(', ')}.`,
        rewatch: status.rewatch,
        status,
      },
      403,
    );
  }
  const { results } = await db
    .prepare(
      'SELECT id, question_ids, submitted_at FROM attempts WHERE user_id = ? AND module = ? ORDER BY started_at DESC, id DESC',
    )
    .bind(auth.user.id, id)
    .all();
  // An attempt started and not yet submitted is given again, with the same questions (a reload does not draw new ones).
  const open = results[0]?.submitted_at == null ? results[0] : null;
  let attemptId = open?.id;
  let ids = open ? parseList(open.question_ids) : [];
  if (!open || ids.length !== QUIZ_SIZE || !ids.every((q) => QUESTIONS.has(q))) {
    const previous = results.find((a) => a.submitted_at != null);
    ids = drawQuestions(QUIZ[id], mod.objectives.length, previous ? parseList(previous.question_ids) : []);
    try {
      // An open attempt whose questions the quiz no longer has is dropped (it was never sent). The unique index
      // attempts_one_open (migrations/0003) lets only one start at a time make an attempt.
      const [, inserted] = await db.batch([
        db.prepare('DELETE FROM attempts WHERE id = ? AND submitted_at IS NULL').bind(open?.id ?? 0),
        db
          .prepare('INSERT INTO attempts (user_id, module, question_ids, started_at) VALUES (?, ?, ?, ?) RETURNING id')
          .bind(auth.user.id, id, JSON.stringify(ids), cx.now),
      ]);
      attemptId = inserted.results[0].id;
    } catch (error) {
      if (!isUniqueClash(error)) throw error;
      // Another start (a second tab, a double click) made it first: that attempt is given, with its questions.
      const made = await db
        .prepare('SELECT id, question_ids FROM attempts WHERE user_id = ? AND module = ? AND submitted_at IS NULL')
        .bind(auth.user.id, id)
        .first();
      if (!made) throw error;
      attemptId = made.id;
      ids = parseList(made.question_ids);
    }
  }
  return json({ attemptId, module: id, questions: ids.map((q) => publicQuestion(QUESTIONS.get(q))), rules: RULES });
}

async function submitQuiz(cx, auth, body, id) {
  const db = cx.env.DB;
  const mod = MODULES.get(id);
  if (!mod) return json({ error: 'unknown_module' }, 404);
  if (!isYours(auth.user, id)) return json({ error: 'not_assigned' }, 403);
  const attemptId = body.attemptId;
  const answers = body.answers;
  if (
    !Number.isInteger(attemptId) ||
    !Array.isArray(answers) ||
    answers.length !== QUIZ_SIZE ||
    !answers.every((a) => Number.isInteger(a) && a >= 0 && a <= 3)
  ) {
    return json({ error: 'bad_answers', message: `Answer all ${QUIZ_SIZE} questions.` }, 400);
  }
  const attempt = await db
    .prepare('SELECT id, question_ids, submitted_at FROM attempts WHERE id = ? AND user_id = ? AND module = ?')
    .bind(attemptId, auth.user.id, id)
    .first();
  if (!attempt) return json({ error: 'unknown_attempt', message: 'Start the quiz again.' }, 404);
  if (attempt.submitted_at != null)
    return json({ error: 'already_submitted', message: 'This attempt was already sent.' }, 409);
  const questions = parseList(attempt.question_ids).map((q) => QUESTIONS.get(q));
  if (questions.length !== QUIZ_SIZE || questions.some((q) => !q)) {
    return json({ error: 'unknown_attempt', message: 'Start the quiz again.' }, 409);
  }
  const result = scoreAttempt(questions, answers);
  const update = await db
    .prepare(
      'UPDATE attempts SET answers = ?, score = ?, passed = ?, submitted_at = ? WHERE id = ? AND submitted_at IS NULL',
    )
    .bind(JSON.stringify(answers), result.score, result.passed ? 1 : 0, cx.now, attemptId)
    .run();
  if (update.meta.changes !== 1)
    return json({ error: 'already_submitted', message: 'This attempt was already sent.' }, 409);
  const [status] = await statusesFor(cx, auth.user, [id]);
  return json({
    score: result.score,
    correct: result.correct,
    total: result.total,
    passed: result.passed,
    // What each wrong answer was, why the right one is right, and where the video teaches it.
    wrong: result.wrong.map((q) => ({
      id: q.id,
      stem: q.stem,
      yourAnswer: q.options[answers[questions.indexOf(q)]],
      why: q.why,
      step: q.step,
      at: mod.steps[q.step],
      label: clock(mod.steps[q.step]),
    })),
    status,
    rules: RULES,
  });
}

// ----------------------------------------------------------------------------------------------------- the report

const STATUS = { notStarted: 'Not started', inProgress: 'In progress', completed: 'Completed' };
const average = (values) => (values.length ? Math.round(values.reduce((n, v) => n + v, 0) / values.length) : null);

/** The attempts of each person and module, from rows in order (key "<user id> <module>"); also moves `lastActivity` on. */
function groupAttempts(rows, lastActivity) {
  const attemptsOf = new Map();
  for (const a of rows) {
    const key = `${a.user_id} ${a.module}`;
    if (!attemptsOf.has(key)) attemptsOf.set(key, []);
    attemptsOf.get(key).push(a);
    lastActivity.set(a.user_id, Math.max(lastActivity.get(a.user_id) ?? 0, a.submitted_at ?? a.started_at));
  }
  return attemptsOf;
}

/**
 * One person's progress from what D1 holds, for the report and for the person's own page: the status of each required
 * video and of each optional one, and the totals. The totals, the percentages and the status count the required
 * videos only: what a person does with an optional video changes none of them. `watched` and `attemptsOf` are keyed
 * "<user id> <module>", as is `viewed` (the modules with a post of progress); `lastActivity` is by user id.
 */
function personProgress(row, { watched, attemptsOf, lastActivity, viewed }) {
  const user = toUser(row);
  const { required, optional } = videosOf(user.roles);
  const statusOf = (id) =>
    moduleStatus(MODULES.get(id), watched.get(`${user.id} ${id}`) ?? 0, attemptsOf.get(`${user.id} ${id}`) ?? [], []);
  const statuses = required.map(statusOf);
  const optionalStatuses = optional.map(statusOf);
  const passed = statuses.filter((s) => s.complete).length;
  const touched = (s) => s.watchedPercent > 0 || s.attempts > 0 || viewed.has(`${user.id} ${s.id}`);
  // Whether the required training is begun (the person's status); and whether the person has done anything at all
  // (an account that has never been signed in to has not).
  const begun = statuses.some(touched);
  const started = begun || optionalStatuses.some(touched) || lastActivity.has(user.id);
  const person = {
    username: user.username,
    name: user.name,
    department: user.department,
    roles: user.roles,
    active: !!row.active,
    createdAt: row.created_at,
    lastSignIn: row.last_login_at ?? null,
    lastActivity: lastActivity.get(user.id) ?? null,
    neverSignedIn: row.last_login_at == null && !!row.must_change && !started,
    assigned: statuses.length,
    passed,
    optionalAssigned: optionalStatuses.length,
    optionalPassed: optionalStatuses.filter((s) => s.complete).length,
    averageBest: average(statuses.filter((s) => s.bestScore != null).map((s) => s.bestScore)),
    status:
      statuses.length && passed === statuses.length ? STATUS.completed : begun ? STATUS.inProgress : STATUS.notStarted,
  };
  return { statuses, optionalStatuses, person };
}

/** Everyone's progress: per person (with each module), per department, and per module (with each question). */
async function buildReport(cx) {
  const db = cx.env.DB;
  const [users, progress, attempts, views] = await db.batch([
    db.prepare(
      `SELECT id, username, name, department, roles, is_admin, can_report, can_manage, must_change, active, created_at,
              last_login_at FROM users ORDER BY department, name, username`,
    ),
    db.prepare('SELECT user_id, module, watched_seconds FROM progress'),
    db.prepare(
      'SELECT user_id, module, question_ids, answers, score, passed, started_at, submitted_at FROM attempts ORDER BY started_at, id',
    ),
    db.prepare('SELECT user_id, module, MAX(at) AS last FROM views WHERE pending = 0 GROUP BY user_id, module'),
  ]);
  const watched = new Map(progress.results.map((r) => [`${r.user_id} ${r.module}`, r.watched_seconds]));
  const viewed = new Set(views.results.map((r) => `${r.user_id} ${r.module}`));
  const lastActivity = new Map();
  for (const r of views.results) lastActivity.set(r.user_id, Math.max(lastActivity.get(r.user_id) ?? 0, r.last));
  const attemptsOf = groupAttempts(attempts.results, lastActivity);

  const brief = (s) => ({
    id: s.id,
    title: s.title,
    watchedPercent: s.watchedPercent,
    attempts: s.attempts,
    bestScore: s.bestScore,
    firstScore: s.firstScore,
    passed: s.passed,
    passedAt: s.passedAt,
    complete: s.complete,
  });
  const people = [];
  for (const row of users.results) {
    const { statuses, optionalStatuses, person } = personProgress(row, { watched, attemptsOf, lastActivity, viewed });
    if (!statuses.length) continue; // an account with no modules (the training administrator) is not a learner
    people.push({ ...person, modules: statuses.map(brief), optionalModules: optionalStatuses.map(brief) });
  }

  // Departments: the people whose accounts are active.
  const departments = [];
  for (const department of [...new Set(people.map((p) => p.department))].sort()) {
    const group = people.filter((p) => p.department === department && p.active);
    departments.push({
      department,
      people: group.length,
      completed: group.filter((p) => p.status === STATUS.completed).length,
      inProgress: group.filter((p) => p.status === STATUS.inProgress).length,
      notStarted: group.filter((p) => p.status === STATUS.notStarted).length,
      modulesAssigned: group.reduce((n, p) => n + p.assigned, 0),
      modulesPassed: group.reduce((n, p) => n + p.passed, 0),
      averageBest: average(group.flatMap((p) => p.modules.filter((m) => m.bestScore != null).map((m) => m.bestScore))),
    });
  }

  // Modules, with how each question was answered in every submitted attempt (to review the questions after a pilot).
  // The statistics of a video count every attempt, whoever made it (a person for whom the video is optional too);
  // "assigned", "started" and "completed" are of the people for whom it is required.
  const answered = new Map();
  const submittedBy = new Map(); // module -> user id -> that person's submitted attempts, in the order sent
  for (const a of attempts.results) {
    if (a.submitted_at == null) continue;
    if (!submittedBy.has(a.module)) submittedBy.set(a.module, new Map());
    const byUser = submittedBy.get(a.module);
    byUser.set(
      a.user_id,
      [...(byUser.get(a.user_id) ?? []), a].sort((x, y) => x.submitted_at - y.submitted_at),
    );
    const ids = parseList(a.question_ids);
    const given = JSON.parse(a.answers ?? '[]');
    ids.forEach((qid, i) => {
      const q = QUESTIONS.get(qid);
      if (!q) return;
      const n = answered.get(qid) ?? { answered: 0, correct: 0 };
      n.answered++;
      if (given[i] === q.answer) n.correct++;
      answered.set(qid, n);
    });
  }
  const modules = [];
  for (const mod of MODULE_LIST) {
    const learners = people.filter((p) => p.active && p.modules.some((m) => m.id === mod.id));
    const rows = learners.map((p) => p.modules.find((m) => m.id === mod.id));
    const optionalLearners = people.filter((p) => p.active && p.optionalModules.some((m) => m.id === mod.id));
    const tries = [...(submittedBy.get(mod.id)?.values() ?? [])];
    const questions = (QUIZ[mod.id] ?? []).map((q) => {
      const n = answered.get(q.id) ?? { answered: 0, correct: 0 };
      return {
        id: q.id,
        objective: q.objective,
        step: q.step,
        stem: q.stem,
        answered: n.answered,
        correct: n.correct,
        shareCorrect: n.answered ? Math.round((n.correct / n.answered) * 100) : null,
      };
    });
    if (!learners.length && !questions.some((q) => q.answered)) continue;
    modules.push({
      id: mod.id,
      title: mod.title,
      roleLabel: mod.roleLabel,
      assigned: learners.length,
      optionalFor: optionalLearners.length,
      started: rows.filter((m) => m.watchedPercent > 0 || m.attempts > 0).length,
      completed: rows.filter((m) => m.complete).length,
      attempts: tries.reduce((n, list) => n + list.length, 0),
      averageBest: average(tries.map((list) => Math.max(...list.map((a) => a.score)))),
      firstAttemptPassRate: tries.length
        ? Math.round((tries.filter((list) => list[0].score >= PASS_PERCENT).length / tries.length) * 100)
        : null,
      questions,
    });
  }
  return { generatedAt: cx.now, rules: RULES, people, departments, modules };
}

async function report(cx, auth) {
  return json({ user: publicUser(auth.user), ...(await buildReport(cx)) });
}

/**
 * One person's page for the report: their totals and, for each module, what was watched and every quiz attempt with
 * the questions answered wrongly. A reader of the report is also a learner, so an option's text, the right answer and
 * the explanation are never in it.
 */
async function reportPerson(cx, auth, _body, username) {
  const db = cx.env.DB;
  const row = await db
    .prepare(
      `SELECT id, username, name, department, roles, is_admin, can_report, can_manage, must_change, active, created_at,
              last_login_at FROM users WHERE username = ?`,
    )
    .bind(username)
    .first();
  if (!row) return json({ error: 'unknown_user', message: 'There is no account with that user name.' }, 404);
  const [progress, attempts, views] = await db.batch([
    db.prepare('SELECT user_id, module, watched_seconds FROM progress WHERE user_id = ?').bind(row.id),
    db
      .prepare(
        'SELECT id, user_id, module, question_ids, answers, score, passed, started_at, submitted_at FROM attempts WHERE user_id = ? ORDER BY started_at, id',
      )
      .bind(row.id),
    db
      .prepare('SELECT module, MAX(at) AS last FROM views WHERE user_id = ? AND pending = 0 GROUP BY module')
      .bind(row.id),
  ]);
  const watched = new Map(progress.results.map((r) => [`${r.user_id} ${r.module}`, r.watched_seconds]));
  const lastWatched = new Map(views.results.map((r) => [r.module, r.last]));
  const lastActivity = new Map();
  if (views.results.length) lastActivity.set(row.id, Math.max(...views.results.map((r) => r.last)));
  const attemptsOf = groupAttempts(attempts.results, lastActivity);
  const viewed = new Set(views.results.map((r) => `${row.id} ${r.module}`));
  const { statuses, optionalStatuses, person } = personProgress(row, { watched, attemptsOf, lastActivity, viewed });
  const detail = (s) => ({
    id: s.id,
    title: s.title,
    roleLabel: s.roleLabel,
    seconds: s.seconds,
    watchedPercent: s.watchedPercent,
    watchedSeconds: s.watchedSeconds,
    lastWatchedAt: lastWatched.get(s.id) ?? null,
    attempts: s.attempts,
    bestScore: s.bestScore,
    firstScore: s.firstScore,
    passed: s.passed,
    passedAt: s.passedAt,
    complete: s.complete,
    history: (attemptsOf.get(`${row.id} ${s.id}`) ?? []).map((a) => {
      const submitted = a.submitted_at != null;
      const given = JSON.parse(a.answers ?? '[]');
      return {
        startedAt: a.started_at,
        submittedAt: a.submitted_at,
        score: submitted ? a.score : null,
        passed: submitted ? !!a.passed : null,
        questions: submitted
          ? parseList(a.question_ids)
              .map((qid, i) => {
                const q = QUESTIONS.get(qid);
                return (
                  q && { id: q.id, objective: q.objective, step: q.step, stem: q.stem, correct: given[i] === q.answer }
                );
              })
              .filter(Boolean)
          : [],
      };
    }),
  });
  return json({
    user: publicUser(auth.user),
    person,
    modules: statuses.map(detail),
    optional: optionalStatuses.map(detail),
  });
}

const IST = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});
/** "2026-11-24 10:47", India time. */
function istTime(ms) {
  if (!ms) return '';
  const p = Object.fromEntries(IST.formatToParts(new Date(ms)).map((x) => [x.type, x.value]));
  return `${p.year}-${p.month}-${p.day} ${p.hour}:${p.minute}`;
}

async function reportCsv(cx) {
  const { people } = await buildReport(cx);
  const department = cx.url.searchParams.get('department');
  const header = [
    'Department',
    'Name',
    'User name',
    'Roles',
    'Account',
    'Status',
    'Module',
    'Module title',
    'Watched %',
    'Attempts',
    'Best score %',
    'First attempt score %',
    'Passed',
    'Passed on (IST)',
    'Last activity (IST)',
    'Last sign-in (IST)',
    'Account created (IST)',
    'Optional videos',
    'Optional videos passed',
  ];
  const lines = [header.map(csvCell).join(',')];
  for (const p of people) {
    if (department && p.department !== department) continue;
    for (const m of p.modules) {
      lines.push(
        [
          p.department,
          p.name,
          p.username,
          p.roles.join(' + '),
          p.active ? 'Active' : 'Deactivated',
          p.status,
          m.id,
          m.title,
          m.watchedPercent,
          m.attempts,
          m.bestScore,
          m.firstScore,
          m.complete ? 'Yes' : 'No',
          istTime(m.passedAt),
          istTime(p.lastActivity),
          istTime(p.lastSignIn),
          istTime(p.createdAt),
          p.optionalAssigned,
          p.optionalPassed,
        ]
          .map(csvCell)
          .join(','),
      );
    }
  }
  const day = istTime(cx.now).slice(0, 10);
  const name = `hc360-training-report-${department ? `${department.toLowerCase().replace(/[^a-z0-9]+/g, '-')}-` : ''}${day}.csv`;
  // With a byte-order mark, so that Excel reads the file as UTF-8.
  return new Response(`\uFEFF${lines.join('\r\n')}\r\n`, {
    headers: { 'Content-Type': 'text/csv; charset=utf-8', 'Content-Disposition': `attachment; filename="${name}"` },
  });
}

// ------------------------------------------------------------------------------------------------- staff accounts

/** Each role's label, from the video of that role ("LabTechnician": "Lab technician"). */
const ROLE_LABELS = Object.fromEntries(MODULE_LIST.filter((m) => m.role !== '*').map((m) => [m.role, m.roleLabel]));
const roleList = () =>
  Object.keys(ROLE_LABELS)
    .filter((id) => id !== 'Patient')
    .map((id) => ({ id, label: ROLE_LABELS[id] }));
/** How many required and how many optional videos these roles give. */
const videoCounts = (roles) => {
  const { required, optional } = videosOf(roles);
  return { videos: required.length, optionalVideos: optional.length };
};
const labels = (roles) => roles.map((r) => ROLE_LABELS[r] ?? r).join(' + ');

const STAFF_COLUMNS =
  'id, username, name, department, roles, is_admin, can_report, can_manage, must_change, active, created_at, last_login_at';
const NOT_ALLOWED = {
  error: 'forbidden',
  message: 'Only the training administrator can change this account.',
};
const NO_ACCOUNT = { error: 'unknown_user', message: 'There is no account with that user name.' };

/** One account as the staff accounts page shows it, with whether the person asking may change it. */
function staffPerson(row, me) {
  const user = toUser(row);
  return {
    username: user.username,
    name: user.name,
    department: user.department,
    roles: user.roles,
    active: !!row.active,
    isAdmin: user.isAdmin,
    canReport: user.canReport,
    canManage: user.canManage,
    mustChange: user.mustChange,
    createdAt: row.created_at,
    lastSignIn: row.last_login_at,
    ...videoCounts(user.roles),
    manageable: mayManage(me, user),
  };
}

async function staffList(cx, auth) {
  const { results } = await cx.env.DB.prepare(
    `SELECT ${STAFF_COLUMNS} FROM users ORDER BY department, name, username`,
  ).all();
  return json({
    user: publicUser(auth.user),
    departments: DEPARTMENTS,
    roles: roleList(),
    people: results.map((row) => staffPerson(row, auth.user)),
  });
}

/** The people of a request: the rows of `people`, or (when `text` is allowed) of pasted text. A Response when unusable. */
function readPeople(body, { text = false } = {}) {
  let list;
  if (text && typeof body.text === 'string') {
    const { people, problems } = parsePeople(body.text);
    if (problems.length) {
      const message = problems.map((p) => `Line ${p.line}: ${p.message}`).join(' ');
      return json({ error: 'bad_list', message }, 400);
    }
    list = people;
  } else if (Array.isArray(body.people)) {
    list = body.people.map((p, i) => ({
      line: i + 1,
      name: p?.name,
      department: p?.department,
      roles: p?.roles,
      allowDuplicate: p?.allowDuplicate === true,
    }));
  } else {
    return json({ error: 'bad_list', message: 'Send the people to add.' }, 400);
  }
  if (!list.length) return json({ error: 'bad_list', message: 'The list has no people in it.' }, 400);
  if (list.length > MAX_PEOPLE) {
    return json({ error: 'bad_list', message: `Add at most ${MAX_PEOPLE} people at a time.` }, 400);
  }
  return list;
}

/**
 * What adding these people would do, row by row, without writing anything: the cleaned name, department and roles, the
 * user name each would get, the number of videos, and a problem, or the user name of the account (or earlier row) of
 * the same name in the same department.
 */
function checkPeople(list, existing) {
  const taken = existing.map((u) => u.username);
  const sameName = new Map();
  for (const u of existing) {
    const key = `${nameKey(u.name)} ${u.department}`;
    if (!sameName.has(key)) sameName.set(key, u.username);
  }
  const asWritten = (value) => (typeof value === 'string' ? value.trim() : '');
  return list.map((p) => {
    const name = cleanName(p.name);
    const placed = resolveRoles(p.department, p.roles, DEPARTMENTS, ROLE_LABELS);
    const problem = name.problem ?? placed.problem ?? null;
    if (problem) {
      const department = asWritten(p.department);
      return {
        line: p.line,
        name: asWritten(p.name),
        department,
        roles: [],
        username: null,
        videos: 0,
        optionalVideos: 0,
        duplicateOf: null,
        problem,
      };
    }
    const [username] = makeUsernames([{ name: name.name, department: placed.department }], taken);
    taken.push(username);
    const key = `${nameKey(name.name)} ${placed.department}`;
    const duplicateOf = sameName.get(key) ?? null;
    if (!duplicateOf) sameName.set(key, username);
    return {
      line: p.line,
      name: name.name,
      department: placed.department,
      roles: placed.roles,
      username,
      ...videoCounts(placed.roles),
      duplicateOf,
      problem: null,
    };
  });
}

const existingAccounts = async (db) => (await db.prepare('SELECT username, name, department FROM users').all()).results;

async function staffCheck(cx, _auth, body) {
  const list = readPeople(body, { text: true });
  if (list instanceof Response) return list;
  return json({ rows: checkPeople(list, await existingAccounts(cx.env.DB)) });
}

const isUniqueClash = (error) =>
  /UNIQUE constraint failed/i.test(`${error?.message ?? ''} ${error?.cause?.message ?? ''}`);

const eventRow = (db, cx, auth, action, target, detail = '') =>
  db
    .prepare(
      'INSERT INTO account_events (at, actor_id, actor_username, action, target_id, target_username, detail) VALUES (?, ?, ?, ?, ?, ?, ?)',
    )
    .bind(cx.now, auth.user.id, auth.user.username, action, target.id, target.username, detail);

/** Makes every account of the list, or none: a row with a problem, or a duplicate not allowed, refuses the whole list. */
async function staffCreate(cx, auth, body) {
  const db = cx.env.DB;
  const list = readPeople(body);
  if (list instanceof Response) return list;
  const rows = checkPeople(list, await existingAccounts(db));
  if (rows.some((row, i) => row.problem || (row.duplicateOf && !list[i].allowDuplicate))) {
    return json({ error: 'check_failed', message: 'Some of the list needs a look. No account was made.', rows }, 400);
  }
  const passwords = rows.map(() => temporaryPassword(crypto.getRandomValues(new Uint8Array(12))));
  const hashes = await Promise.all(passwords.map((password) => hashPassword(password)));
  const statements = rows.flatMap((row, i) => [
    db
      .prepare(
        `INSERT INTO users (username, name, department, roles, is_admin, can_report, can_manage, password_hash, must_change, password_expires_at, active, created_at, created_by)
         VALUES (?, ?, ?, ?, 0, 0, 0, ?, 1, ?, 1, ?, ?)`,
      )
      .bind(
        row.username,
        row.name,
        row.department,
        JSON.stringify(row.roles),
        hashes[i],
        cx.now + TEMPORARY_PASSWORD_MS,
        cx.now,
        auth.user.id,
      ),
    db
      .prepare(
        `INSERT INTO account_events (at, actor_id, actor_username, action, target_id, target_username, detail)
         VALUES (?, ?, ?, 'created', (SELECT id FROM users WHERE username = ?), ?, ?)`,
      )
      .bind(
        cx.now,
        auth.user.id,
        auth.user.username,
        row.username,
        row.username,
        `Department ${row.department}; roles ${labels(row.roles)}`,
      ),
  ]);
  try {
    await db.batch(statements);
  } catch (error) {
    // Two people adding at once may have been given the same user name: nothing was made, and trying again gives new ones.
    if (isUniqueClash(error)) {
      return json({ error: 'try_again', message: 'Someone else added accounts at the same time. Try again.' }, 409);
    }
    throw error;
  }
  // Each password is shown once, to the person who asked; it is kept nowhere but as a hash.
  return json({
    created: rows.map((row, i) => ({
      name: row.name,
      department: row.department,
      roles: row.roles,
      username: row.username,
      temporaryPassword: passwords[i],
      videos: row.videos,
      optionalVideos: row.optionalVideos,
    })),
  });
}

/** The account a request names, when the person asking may change it: { row }, or a Response (404, or 403). */
async function manageable(cx, auth, body) {
  const username = cleanUsername(body.username);
  const row = username
    ? await cx.env.DB.prepare(`SELECT ${STAFF_COLUMNS} FROM users WHERE username = ?`).bind(username).first()
    : null;
  if (!row) return json(NO_ACCOUNT, 404);
  if (!mayManage(auth.user, toUser(row))) return json(NOT_ALLOWED, 403);
  return { row };
}

async function staffUpdate(cx, auth, body) {
  const db = cx.env.DB;
  const found = await manageable(cx, auth, body);
  if (found instanceof Response) return found;
  const { row } = found;
  if (body.name === undefined && body.department === undefined && body.roles === undefined) {
    return json({ error: 'nothing_to_change', message: 'Send a name, a department or roles to change.' }, 400);
  }
  const was = parseList(row.roles);
  let name = row.name;
  let department = row.department;
  let roles = was;
  if (body.name !== undefined) {
    const clean = cleanName(body.name);
    if (clean.problem) return json({ error: 'bad_name', message: clean.problem }, 400);
    name = clean.name;
  }
  if (body.department !== undefined || body.roles !== undefined) {
    const placed = resolveRoles(body.department ?? row.department, body.roles, DEPARTMENTS, ROLE_LABELS);
    if (placed.problem) return json({ error: 'bad_department', message: placed.problem }, 400);
    ({ department, roles } = placed);
  }
  const changes = [];
  if (name !== row.name) changes.push(`name: ${row.name} to ${name}`);
  if (department !== row.department) changes.push(`department: ${row.department} to ${department}`);
  if (JSON.stringify(roles) !== JSON.stringify(was))
    changes.push(`roles: ${labels(was) || 'none'} to ${labels(roles)}`);
  if (changes.length) {
    await db.batch([
      db
        .prepare('UPDATE users SET name = ?, department = ?, roles = ? WHERE id = ?')
        .bind(name, department, JSON.stringify(roles), row.id),
      eventRow(db, cx, auth, 'updated', row, changes.join('; ')),
    ]);
  }
  return json({ username: row.username, name, department, roles, ...videoCounts(roles), changed: !!changes.length });
}

async function resetPassword(cx, auth, body) {
  const db = cx.env.DB;
  const found = await manageable(cx, auth, body);
  if (found instanceof Response) return found;
  const { row } = found;
  const temporary = temporaryPassword(crypto.getRandomValues(new Uint8Array(12)));
  await db.batch([
    db
      .prepare(
        'UPDATE users SET password_hash = ?, must_change = 1, password_expires_at = ?, locked_until = NULL WHERE id = ?',
      )
      .bind(await hashPassword(temporary), cx.now + TEMPORARY_PASSWORD_MS, row.id),
    forgetFailures(db, row.username),
    db.prepare('DELETE FROM known_devices WHERE username = ?').bind(row.username),
    db.prepare('DELETE FROM sessions WHERE user_id = ?').bind(row.id),
    eventRow(db, cx, auth, 'password_reset', row),
  ]);
  // Shown once, to the person who asked; it is not kept anywhere but as a hash.
  return json({
    username: row.username,
    name: row.name,
    temporaryPassword: temporary,
    expiresAt: cx.now + TEMPORARY_PASSWORD_MS,
  });
}

async function setActive(cx, auth, body, active) {
  const db = cx.env.DB;
  if (!active && cleanUsername(body.username) === auth.user.username) {
    return json({ error: 'own_account', message: 'You cannot deactivate your own account.' }, 409);
  }
  const found = await manageable(cx, auth, body);
  if (found instanceof Response) return found;
  const { row } = found;
  await db.batch([
    db.prepare('UPDATE users SET active = ?, locked_until = NULL WHERE id = ?').bind(active ? 1 : 0, row.id),
    forgetFailures(db, row.username),
    ...(active
      ? []
      : [
          db.prepare('DELETE FROM sessions WHERE user_id = ?').bind(row.id),
          db.prepare('DELETE FROM known_devices WHERE username = ?').bind(row.username),
        ]),
    eventRow(db, cx, auth, active ? 'activated' : 'deactivated', row),
  ]);
  return json({ username: row.username, active });
}

/** The administrator gives or takes away the right to read the report and the right to look after staff accounts. */
async function staffRights(cx, auth, body) {
  const db = cx.env.DB;
  if (typeof body.canReport !== 'boolean' || typeof body.canManage !== 'boolean') {
    return json({ error: 'bad_rights', message: 'Send canReport and canManage, each true or false.' }, 400);
  }
  const username = cleanUsername(body.username);
  const row = username
    ? await db.prepare(`SELECT ${STAFF_COLUMNS} FROM users WHERE username = ?`).bind(username).first()
    : null;
  if (!row) return json(NO_ACCOUNT, 404);
  if (row.id === auth.user.id) {
    return json({ error: 'own_account', message: 'You cannot change your own rights.' }, 409);
  }
  if (row.is_admin) {
    return json({ error: 'admin_account', message: 'The administrator’s rights cannot be changed here.' }, 409);
  }
  const yesNo = (value) => (value ? 'yes' : 'no');
  const changes = [];
  if (!!row.can_report !== body.canReport) changes.push(`report: ${yesNo(row.can_report)} to ${yesNo(body.canReport)}`);
  if (!!row.can_manage !== body.canManage) {
    changes.push(`staff accounts: ${yesNo(row.can_manage)} to ${yesNo(body.canManage)}`);
  }
  if (changes.length) {
    await db.batch([
      db
        .prepare('UPDATE users SET can_report = ?, can_manage = ? WHERE id = ?')
        .bind(body.canReport ? 1 : 0, body.canManage ? 1 : 0, row.id),
      eventRow(db, cx, auth, 'rights_changed', row, changes.join('; ')),
    ]);
  }
  return json({ username: row.username, canReport: body.canReport, canManage: body.canManage });
}

/** The account events, newest first: `before` (an event's id) and `limit` (1 to 100, 50 by default) page through them. */
async function staffEvents(cx) {
  const { searchParams } = cx.url;
  const limit = searchParams.has('limit') ? Number(searchParams.get('limit')) : 50;
  const before = searchParams.has('before') ? Number(searchParams.get('before')) : null;
  const goodBefore = before === null || (Number.isInteger(before) && before > 0);
  if (!Number.isInteger(limit) || limit < 1 || limit > 100 || !goodBefore) {
    return json({ error: 'bad_query', message: 'limit is 1 to 100, and before is an event number.' }, 400);
  }
  const { results } = await cx.env.DB.prepare(
    `SELECT id, at, actor_username, action, target_username, detail FROM account_events
      WHERE (?1 IS NULL OR id < ?1) ORDER BY id DESC LIMIT ?2`,
  )
    .bind(before, limit + 1)
    .all();
  return json({
    events: results.slice(0, limit).map((e) => ({
      id: e.id,
      at: e.at,
      actor: e.actor_username,
      action: e.action,
      target: e.target_username,
      detail: e.detail,
    })),
    more: results.length > limit,
  });
}

// -------------------------------------------------------------------------------------------------- the curriculum

const videoInfo = (id) => {
  const { title, roleLabel, wave, seconds } = MODULES.get(id);
  return { id, title, roleLabel, wave, seconds };
};

/**
 * What each department and each staff role is given: the departments (content/departments.json) with their roles, and
 * every role except the patient with its label and its required and optional videos. Nothing about a person, and
 * nothing of the quizzes.
 */
async function curriculum() {
  const known = (ids) => ids.filter((id) => MODULES.has(id)).map(videoInfo);
  return json({
    departments: Object.entries(DEPARTMENTS).map(([department, roles]) => ({ department, roles })),
    roles: Object.entries(ROLE_MODULES)
      .filter(([id]) => id !== 'Patient')
      .map(([id, { required, optional }]) => ({
        id,
        label: ROLE_LABELS[id] ?? id,
        required: known(required),
        optional: known(optional),
      })),
  });
}
