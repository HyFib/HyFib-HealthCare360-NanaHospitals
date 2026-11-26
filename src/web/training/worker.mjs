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
import { MAX_PASSWORD, modulesForRoles, passwordProblem } from './lib/accounts.mjs';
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
const MAX_FAILED = 5;
const LOCK_MS = 15 * 60 * 1000;
const MAX_BODY = 16 * 1024;
const CSP = "default-src 'self'; media-src 'self'; frame-ancestors 'none'";
const SIGN_IN_FAILED =
  'Sign-in failed. Check your user name and password, and try again. After 5 wrong passwords in a row, the account is locked for 15 minutes.';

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
  ['POST', /^\/admin\/reset-password$/, resetPassword, { admin: true }],
  ['POST', /^\/admin\/deactivate$/, (cx, auth, body) => setActive(cx, auth, body, false), { admin: true }],
  ['POST', /^\/admin\/activate$/, (cx, auth, body) => setActive(cx, auth, body, true), { admin: true }],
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
    return json({ error: 'cross_site' }, 403);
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
            u.is_admin, u.can_report, u.can_manage, u.must_change, u.password_hash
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
  cx.auth = { user: toUser(row), tokenHash, signedInAt: row.signed_in_at, passwordHash: row.password_hash };
  return cx.auth;
}

const cleanUsername = (value) => (typeof value === 'string' ? value.trim().toLowerCase() : '');

/** A wrong password: counted, and at the fifth in a row the account locks for 15 minutes (and the count restarts). */
async function countFailure(db, userId, now) {
  await db
    .prepare(
      `UPDATE users SET
         locked_until = CASE WHEN failed_count + 1 >= ?1 THEN ?2 ELSE locked_until END,
         failed_count = CASE WHEN failed_count + 1 >= ?1 THEN 0 ELSE failed_count + 1 END
       WHERE id = ?3`,
    )
    .bind(MAX_FAILED, now + LOCK_MS, userId)
    .run();
}

async function login(cx, _auth, body) {
  const db = cx.env.DB;
  const username = cleanUsername(body.username);
  const password = typeof body.password === 'string' ? body.password : '';
  const failed = () => json({ error: 'sign_in_failed', message: SIGN_IN_FAILED }, 401);
  const user =
    username && username.length <= 64
      ? await db
          .prepare('SELECT id, password_hash, must_change, locked_until, active FROM users WHERE username = ?')
          .bind(username)
          .first()
      : null;
  const usable = user && user.active && !(user.locked_until > cx.now) && password && password.length <= MAX_PASSWORD;
  // The same work whatever is wrong, so that the time taken does not tell an account that exists from one that does not.
  const matches = await verifyPassword(password.slice(0, MAX_PASSWORD), usable ? user.password_hash : DUMMY_HASH);
  if (!usable) return failed();
  if (!matches) {
    await countFailure(db, user.id, cx.now);
    return failed();
  }
  const token = randomToken(32);
  await db.batch([
    db
      .prepare('UPDATE users SET failed_count = 0, locked_until = NULL, last_login_at = ? WHERE id = ?')
      .bind(cx.now, user.id),
    db.prepare('DELETE FROM sessions WHERE expires_at <= ?').bind(cx.now),
    db
      .prepare('INSERT INTO sessions (token_hash, user_id, expires_at, created_at) VALUES (?, ?, ?, ?)')
      .bind(await sha256Hex(token), user.id, cx.now + SESSION_MS, cx.now),
  ]);
  cx.cookies.push(sessionCookie(token));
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
  if (!(await verifyPassword(current.slice(0, MAX_PASSWORD), auth.passwordHash))) {
    await countFailure(db, auth.user.id, cx.now);
    return json(
      { error: 'wrong_password', message: 'The current password is not right. Type the password you signed in with.' },
      400,
    );
  }
  await db.batch([
    db
      .prepare(
        'UPDATE users SET password_hash = ?, must_change = 0, failed_count = 0, locked_until = NULL WHERE id = ?',
      )
      .bind(await hashPassword(next), auth.user.id),
    // Signed out everywhere else.
    db.prepare('DELETE FROM sessions WHERE user_id = ? AND token_hash != ?').bind(auth.user.id, auth.tokenHash),
  ]);
  return json({ ok: true });
}

// -------------------------------------------------------------------------------------------- modules and progress

/** A person's modules, from their roles (content/roles.json): the shared ones first, then by go-live wave. */
const assignedTo = (user) => modulesForRoles(user.roles, ROLE_MODULES, MODULES);

const mayWatch = (user, id) => user.canReport || assignedTo(user).includes(id);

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
          .prepare('SELECT from_s, to_s FROM views WHERE user_id = ? AND module = ? AND at > ?')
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
  const modules = await statusesFor(cx, auth.user, assignedTo(auth.user));
  return json({ user: publicUser(auth.user), modules, overall: overall(modules), rules: RULES });
}

async function moduleInfo(cx, auth, _body, id) {
  const mod = MODULES.get(id);
  if (!mod) return json({ error: 'unknown_module' }, 404);
  const assigned = assignedTo(auth.user).includes(id);
  if (!assigned && !auth.user.canReport) {
    return json({ error: 'not_assigned', message: 'This module is not on your list.' }, 403);
  }
  const [status = null] = assigned ? await statusesFor(cx, auth.user, [id]) : [];
  const { title, roleLabel, wave, objectives, seconds, chapters } = mod;
  return json({
    user: publicUser(auth.user),
    module: { id, title, roleLabel, wave, objectives, seconds, chapters },
    assigned,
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
  if (!assignedTo(auth.user).includes(mod.id)) return json({ error: 'not_assigned' }, 403);
  let ranges;
  try {
    ranges = cleanRanges(body.ranges, mod.seconds);
  } catch (error) {
    return json({ error: 'bad_ranges', message: error.message }, 400);
  }
  const claim = unionSeconds(ranges);
  if (claim > 0) {
    const { results: posts } = await db
      .prepare(
        'SELECT at, SUM(to_s - from_s) AS seconds FROM views WHERE user_id = ? AND at > ? GROUP BY at ORDER BY at DESC LIMIT 2000',
      )
      .bind(auth.user.id, cx.now - WINDOW_MS)
      .all();
    const check = plausible({ now: cx.now, claim, posts, sessionStart: auth.signedInAt });
    if (!check.ok) {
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
    const results = await db.batch([
      ...ranges.map(([from, to]) =>
        db
          .prepare('INSERT INTO views (user_id, module, from_s, to_s, at) VALUES (?, ?, ?, ?, ?)')
          .bind(auth.user.id, mod.id, from, to, cx.now),
      ),
      db.prepare('SELECT from_s, to_s FROM views WHERE user_id = ? AND module = ?').bind(auth.user.id, mod.id),
    ]);
    const all = results.at(-1).results.map((r) => [r.from_s, r.to_s]);
    await db
      .prepare(
        `INSERT INTO progress (user_id, module, watched_seconds, duration, updated_at) VALUES (?, ?, ?, ?, ?)
         ON CONFLICT (user_id, module) DO UPDATE SET watched_seconds = excluded.watched_seconds,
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
  if (!assignedTo(auth.user).includes(id))
    return json({ error: 'not_assigned', message: 'This module is not on your list.' }, 403);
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
    const row = await db
      .prepare('INSERT INTO attempts (user_id, module, question_ids, started_at) VALUES (?, ?, ?, ?) RETURNING id')
      .bind(auth.user.id, id, JSON.stringify(ids), cx.now)
      .first();
    attemptId = row.id;
  }
  return json({ attemptId, module: id, questions: ids.map((q) => publicQuestion(QUESTIONS.get(q))), rules: RULES });
}

async function submitQuiz(cx, auth, body, id) {
  const db = cx.env.DB;
  const mod = MODULES.get(id);
  if (!mod) return json({ error: 'unknown_module' }, 404);
  if (!assignedTo(auth.user).includes(id)) return json({ error: 'not_assigned' }, 403);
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

/** Everyone's progress: per person (with each module), per department, and per module (with each question). */
async function buildReport(cx) {
  const db = cx.env.DB;
  const [users, progress, attempts, views] = await db.batch([
    db.prepare(
      'SELECT id, username, name, department, roles, is_admin, can_report, can_manage, active FROM users ORDER BY department, name, username',
    ),
    db.prepare('SELECT user_id, module, watched_seconds FROM progress'),
    db.prepare(
      'SELECT user_id, module, question_ids, answers, score, passed, started_at, submitted_at FROM attempts ORDER BY started_at, id',
    ),
    db.prepare('SELECT user_id, MAX(at) AS last FROM views GROUP BY user_id'),
  ]);
  const watched = new Map(progress.results.map((r) => [`${r.user_id} ${r.module}`, r.watched_seconds]));
  const attemptsOf = new Map();
  const lastActivity = new Map(views.results.map((r) => [r.user_id, r.last]));
  for (const a of attempts.results) {
    const key = `${a.user_id} ${a.module}`;
    if (!attemptsOf.has(key)) attemptsOf.set(key, []);
    attemptsOf.get(key).push(a);
    lastActivity.set(a.user_id, Math.max(lastActivity.get(a.user_id) ?? 0, a.submitted_at ?? a.started_at));
  }

  const people = [];
  for (const row of users.results) {
    const user = toUser(row);
    const ids = assignedTo(user);
    if (!ids.length) continue; // an account with no modules (the training administrator) is not a learner
    const modules = ids.map((id) => {
      const s = moduleStatus(
        MODULES.get(id),
        watched.get(`${user.id} ${id}`) ?? 0,
        attemptsOf.get(`${user.id} ${id}`) ?? [],
        [],
      );
      return {
        id,
        title: s.title,
        watchedPercent: s.watchedPercent,
        attempts: s.attempts,
        bestScore: s.bestScore,
        firstScore: s.firstScore,
        passed: s.passed,
        passedAt: s.passedAt,
        complete: s.complete,
      };
    });
    const passed = modules.filter((m) => m.complete).length;
    const started = modules.some((m) => m.watchedPercent > 0 || m.attempts > 0) || lastActivity.has(user.id);
    people.push({
      username: user.username,
      name: user.name,
      department: user.department,
      roles: user.roles,
      active: !!row.active,
      assigned: modules.length,
      passed,
      averageBest: average(modules.filter((m) => m.bestScore != null).map((m) => m.bestScore)),
      lastActivity: lastActivity.get(user.id) ?? null,
      status: passed === modules.length ? STATUS.completed : started ? STATUS.inProgress : STATUS.notStarted,
      modules,
    });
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
  const answered = new Map();
  for (const a of attempts.results) {
    if (a.submitted_at == null) continue;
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
    const tried = rows.filter((m) => m.attempts > 0);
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
      started: rows.filter((m) => m.watchedPercent > 0 || m.attempts > 0).length,
      completed: rows.filter((m) => m.complete).length,
      attempts: rows.reduce((n, m) => n + m.attempts, 0),
      averageBest: average(tried.map((m) => m.bestScore)),
      firstAttemptPassRate: tried.length
        ? Math.round((tried.filter((m) => m.firstScore >= PASS_PERCENT).length / tried.length) * 100)
        : null,
      questions,
    });
  }
  return { generatedAt: cx.now, rules: RULES, people, departments, modules };
}

async function report(cx, auth) {
  return json({ user: publicUser(auth.user), ...(await buildReport(cx)) });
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

// ------------------------------------------------------------------------------------------------------ the admin

async function findUser(db, body) {
  const username = cleanUsername(body.username);
  return username ? db.prepare('SELECT id, username, name FROM users WHERE username = ?').bind(username).first() : null;
}

async function resetPassword(cx, _auth, body) {
  const db = cx.env.DB;
  const user = await findUser(db, body);
  if (!user) return json({ error: 'unknown_user', message: 'There is no account with that user name.' }, 404);
  const temporary = temporaryPassword(crypto.getRandomValues(new Uint8Array(12)));
  await db.batch([
    db
      .prepare(
        'UPDATE users SET password_hash = ?, must_change = 1, failed_count = 0, locked_until = NULL WHERE id = ?',
      )
      .bind(await hashPassword(temporary), user.id),
    db.prepare('DELETE FROM sessions WHERE user_id = ?').bind(user.id),
  ]);
  // Shown once, to the administrator who asked; it is not kept anywhere but as a hash.
  return json({ username: user.username, name: user.name, temporaryPassword: temporary });
}

async function setActive(cx, auth, body, active) {
  const db = cx.env.DB;
  const user = await findUser(db, body);
  if (!user) return json({ error: 'unknown_user', message: 'There is no account with that user name.' }, 404);
  if (!active && user.id === auth.user.id) {
    return json({ error: 'own_account', message: 'You cannot deactivate your own account.' }, 409);
  }
  await db.batch([
    db
      .prepare('UPDATE users SET active = ?, failed_count = 0, locked_until = NULL WHERE id = ?')
      .bind(active ? 1 : 0, user.id),
    ...(active ? [] : [db.prepare('DELETE FROM sessions WHERE user_id = ?').bind(user.id)]),
  ]);
  return json({ username: user.username, active });
}
