// End-to-end test of the training portal (README.md, "Tests"): the Worker under `wrangler dev`, with a local D1 and a
// local R2 in a temporary folder (wrangler.local.jsonc), the migrations, accounts made by scripts/roster.mjs from a
// small roster, and three real videos from training/out uploaded by scripts/upload-videos.sh. Chromium (Playwright)
// signs in, changes the password, takes the quiz and reads the report; the API does the rest. Headless Chromium may not
// play H.264, so the test posts what was "watched" to the API itself, no faster than the portal allows (double speed):
// the run takes about six minutes.
//
//   npm ci --prefix .github/demo-site --ignore-scripts --no-audit --no-fund     (Wrangler, once)
//   node --test src/web/training/e2e/portal.e2e.mjs

import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, before, test } from 'node:test';
import { setTimeout as sleep } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { videosForRoles } from '../lib/accounts.mjs';
import { parseCsv } from '../scripts/roster.mjs';

const require = createRequire(import.meta.url);
const { chromium } = require('playwright');

const PORTAL = fileURLToPath(new URL('..', import.meta.url));
const ROOT = join(PORTAL, '../../..');
const WRANGLER = process.env.WRANGLER ?? join(ROOT, '.github/demo-site/node_modules/.bin/wrangler');
const CONFIG = join(PORTAL, 'wrangler.local.jsonc');
const SITE = join(ROOT, 'src/web/demo/site');
const QUIZ = JSON.parse(readFileSync(join(PORTAL, 'content/quiz.json'), 'utf8'));
const MODULES = new Map(JSON.parse(readFileSync(join(PORTAL, 'content/modules.json'), 'utf8')).map((m) => [m.id, m]));
const ROLES = JSON.parse(readFileSync(join(PORTAL, 'content/roles.json'), 'utf8'));
const DEPARTMENTS = JSON.parse(readFileSync(join(PORTAL, 'content/departments.json'), 'utf8'));
/** A department's videos, from the content by the portal's own rule: `{ required, optional }` as lists of ids. */
const videosOf = (department) => videosForRoles(DEPARTMENTS[department], ROLES, MODULES);
const CSP = "default-src 'self'; media-src 'self'; frame-ancestors 'none'";

/**
 * The learner's own video (LAB is LabTechnician), the one she is offered as optional, and one that is neither: no
 * department of the roster has it.
 */
const LAB = 'w4-lab-technician';
const OPTIONAL = 'w4-pathologist';
const OTHER = 'w4-radiographer';
const video = (id) => join(ROOT, 'training/out', id, `${id}.mp4`);
const ROSTER =
  'sno,name,department,date,list\n1,Kavya,OP,2026-11-20,A\n2,Kavya,OT,2026-11-20,A\n3,K. Arulmozhi,HR,2026-11-20,A\n4,Meena,LAB,2026-11-20,A\n';
const NEW_PASSWORD = {
  'meena.lab': 'Blue river tea 2026',
  'arulmozhi.hr': 'Green hills 4 report',
  'training.admin': 'Admin desk 77 lamp',
  'ponnivalli.dietary': 'Sunrise tea cup 88',
};
/** Every temporary password the test sees made, to check that none is kept in the account events. */
const secrets = [];
const passwordOf = new Map();

const work = mkdtempSync(join(tmpdir(), 'hc360-training-e2e-'));
const state = join(work, 'state');
const madeDist = !existsSync(join(PORTAL, 'dist'));
const madeWrangler = !existsSync(join(PORTAL, '.wrangler'));
const env = { ...process.env, WRANGLER_SEND_METRICS: 'false', CI: 'true' };
let dev;
let devLog = '';
let base;
let browser;
let credentials;

const run = (command, args) =>
  execFileSync(command, args, { encoding: 'utf8', env, stdio: ['ignore', 'pipe', 'pipe'] });
const wrangler = (...args) => run(WRANGLER, [...args, '--config', CONFIG]);

function freePort() {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

/** One person's API session: a cookie jar of one cookie. */
class Client {
  cookie = null;
  async request(method, path, { body, headers = {}, raw } = {}) {
    const h = { ...headers };
    if (this.cookie) h.Cookie = this.cookie;
    if (body !== undefined && !h['Content-Type']) h['Content-Type'] = 'application/json';
    const response = await fetch(base + path, {
      method,
      headers: h,
      body: body === undefined ? undefined : raw ? body : JSON.stringify(body),
      redirect: 'manual',
    });
    for (const c of response.headers.getSetCookie()) {
      const [pair] = c.split(';');
      const [name, value] = pair.split('=');
      if (name === 'hc360t') this.cookie = value ? `hc360t=${value}` : null;
    }
    return response;
  }
  async json(method, path, options) {
    const response = await this.request(method, path, options);
    return { status: response.status, data: await response.json().catch(() => null), headers: response.headers };
  }
  get = (path) => this.json('GET', path);
  post = (path, body) => this.json('POST', path, { body });
}

async function signIn(username, password = credentials[username].temporary_password) {
  const client = new Client();
  const { status, data } = await client.post('/training/api/login', { username, password });
  assert.equal(status, 200, `${username} signs in`);
  return { client, mustChange: data.mustChange };
}

/** Signed in with a password of the person's own (changing the temporary one through the API). */
async function signedIn(username) {
  const first = await signIn(username);
  if (first.mustChange) {
    const changed = await first.client.post('/training/api/change-password', {
      currentPassword: credentials[username].temporary_password,
      newPassword: NEW_PASSWORD[username],
    });
    assert.equal(changed.status, 200, JSON.stringify(changed.data));
  }
  return first.client;
}

const status = async (client, id = LAB) => (await client.get('/training/api/me')).data.modules.find((m) => m.id === id);
const meOf = async (client) => (await client.get('/training/api/me')).data;

// What the learner watched, posted as the player does, as fast as the portal accepts: at most twice the wall-clock
// time since the previous post (or since signing in), which the test measures on its own clock, after each answer, so
// that it never claims more than the server allows.
let lastMark = 0;
async function watch(client, from, to, { pace = 1.95, module = LAB } = {}) {
  let at = from;
  while (at < to - 1e-6) {
    await sleep(4000);
    const length = Math.min(to - at, ((Date.now() - lastMark) / 1000) * pace);
    const { status: code, data } = await client.post('/training/api/progress', {
      module,
      ranges: [[at, at + length]],
    });
    assert.equal(code, 200, JSON.stringify(data));
    lastMark = Date.now();
    at += length;
  }
}

/** Waits until a post of `seconds` is within the portal's rule, then posts the range. */
async function watchPart(client, from, to) {
  const wait = ((to - from) / 1.9) * 1000 - (Date.now() - lastMark);
  if (wait > 0) await sleep(wait + 250);
  const { status: code, data } = await client.post('/training/api/progress', { module: LAB, ranges: [[from, to]] });
  assert.equal(code, 200, JSON.stringify(data));
  lastMark = Date.now();
  return data.status;
}

/** Signs in on the sign-in page (at /training itself) and waits for the person's home page. */
async function signInPage(page, username, password, name) {
  await page.goto(`${base}/training`);
  await page.getByLabel('User name').fill(username);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.getByRole('heading', { name: `Hello, ${name}` }).waitFor();
}

before(
  async () => {
    assert.ok(
      existsSync(WRANGLER),
      'Wrangler is not installed: npm ci --prefix .github/demo-site --ignore-scripts --no-audit --no-fund',
    );
    assert.ok(ROLES.LabTechnician.optional.includes(OPTIONAL), `${OPTIONAL} is optional for the lab technician`);
    assert.ok(!ROLES.LabTechnician.required.includes(OTHER) && !ROLES.LabTechnician.optional.includes(OTHER));
    for (const id of [LAB, OPTIONAL, OTHER])
      assert.ok(existsSync(video(id)), `${video(id)} is missing: make the video first`);

    // dist/: the demo and the portal's pages, as the Demo site workflow puts them together.
    rmSync(join(PORTAL, 'dist'), { recursive: true, force: true });
    cpSync(SITE, join(PORTAL, 'dist'), { recursive: true });
    cpSync(join(ROOT, '.github/demo-site/_headers'), join(PORTAL, 'dist/_headers'));
    cpSync(join(PORTAL, 'ui'), join(PORTAL, 'dist/training/static'), { recursive: true });

    // The accounts, from a roster, as HR makes them.
    writeFileSync(join(work, 'roster.csv'), ROSTER);
    run(process.execPath, [join(PORTAL, 'scripts/roster.mjs'), join(work, 'roster.csv'), join(work, 'accounts')]);
    const [header, ...rows] = parseCsv(readFileSync(join(work, 'accounts/credentials.csv'), 'utf8'));
    credentials = Object.fromEntries(rows.map((r) => [r[2], Object.fromEntries(header.map((h, i) => [h, r[i]]))]));

    // The local D1 (the migrations, then users.sql) and the local R2 (three real videos).
    wrangler('d1', 'migrations', 'apply', 'hc360-training', '--local', '--persist-to', state);
    wrangler(
      'd1',
      'execute',
      'hc360-training',
      '--local',
      '--persist-to',
      state,
      '--file',
      join(work, 'accounts/users.sql'),
    );
    mkdirSync(join(work, 'videos'));
    for (const id of [LAB, OPTIONAL, OTHER]) symlinkSync(video(id), join(work, 'videos', `${id}.mp4`));
    const uploaded = run('bash', [
      join(PORTAL, 'scripts/upload-videos.sh'),
      join(work, 'videos'),
      '--local',
      '--persist-to',
      state,
      '--config',
      CONFIG,
    ]);
    assert.match(uploaded, new RegExp(`3 of ${MODULES.size} videos uploaded`));

    const port = await freePort();
    const inspector = await freePort();
    base = `http://127.0.0.1:${port}`;
    dev = spawn(
      WRANGLER,
      [
        'dev',
        '--config',
        CONFIG,
        '--persist-to',
        state,
        '--port',
        String(port),
        '--inspector-port',
        String(inspector),
        '--ip',
        '127.0.0.1',
        '--show-interactive-dev-session=false',
      ],
      { cwd: PORTAL, env, detached: true, stdio: ['ignore', 'pipe', 'pipe'] },
    );
    dev.stdout.on('data', (d) => (devLog += d));
    dev.stderr.on('data', (d) => (devLog += d));
    for (const deadline = Date.now() + 90_000; ;) {
      try {
        if ((await fetch(`${base}/training`)).status === 200) break;
      } catch {
        // not listening yet
      }
      if (Date.now() > deadline) throw new Error(`wrangler dev did not start:\n${devLog}`);
      await sleep(500);
    }
    browser = await chromium.launch();
  },
  { timeout: 300_000 },
);

after(async () => {
  await browser?.close();
  if (dev?.pid) {
    try {
      process.kill(-dev.pid, 'SIGTERM');
    } catch {
      // already gone
    }
  }
  await sleep(500);
  rmSync(work, { recursive: true, force: true });
  if (madeDist) rmSync(join(PORTAL, 'dist'), { recursive: true, force: true });
  if (madeWrangler) rmSync(join(PORTAL, '.wrangler'), { recursive: true, force: true });
});

let learner; // meena.lab's API session
let watching; // the progress to 90%, posted while other tests run

test('the demo is still served by the static assets, unchanged', async () => {
  const page = await fetch(`${base}/`);
  assert.equal(page.status, 200);
  assert.deepEqual(Buffer.from(await page.arrayBuffer()), readFileSync(join(SITE, 'index.html')));
  assert.equal(
    page.headers.get('x-frame-options'),
    'SAMEORIGIN',
    'the demo’s own headers (_headers), not the portal’s',
  );
  const asset = run('bash', ['-c', `cd "${SITE}" && find assets -type f | sort | head -n 1`]).trim();
  const file = await fetch(`${base}/${asset}`);
  assert.equal(file.status, 200);
  assert.deepEqual(Buffer.from(await file.arrayBuffer()), readFileSync(join(SITE, asset)));
  assert.equal((await fetch(`${base}/no-such-page`)).status, 404);
});

test('every portal response has the security headers; static files may be cached, nothing else', async () => {
  for (const path of ['/training', '/training/api/me', '/training/static/app.css', '/training/no-such-page']) {
    const r = await fetch(base + path);
    assert.equal(r.headers.get('content-security-policy'), CSP, path);
    assert.equal(r.headers.get('x-content-type-options'), 'nosniff', path);
    assert.equal(r.headers.get('referrer-policy'), 'no-referrer', path);
    if (path.startsWith('/training/static/')) assert.notEqual(r.headers.get('cache-control'), 'no-store', path);
    else assert.equal(r.headers.get('cache-control'), 'no-store', path);
  }
  assert.equal((await fetch(`${base}/training`)).status, 200);
  assert.equal((await fetch(`${base}/training/api/me`)).status, 401);
  assert.equal((await fetch(`${base}/training/no-such-page`)).status, 404);
  const notJson = await new Client().request('POST', '/training/api/login', {
    body: 'username=meena.lab',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    raw: true,
  });
  assert.equal(notJson.status, 415);
  const crossSite = await new Client().json('POST', '/training/api/login', {
    body: { username: 'meena.lab', password: 'x' },
    headers: { Origin: 'https://example.com' },
  });
  assert.equal(crossSite.status, 403);
});

test('sign in with the temporary password, forced password change, assigned modules (Chromium)', async () => {
  const page = await browser.newPage();
  await page.goto(`${base}/training`);
  await page.getByRole('heading', { name: 'Sign in' }).waitFor();
  await page.getByLabel('User name').fill('meena.lab');
  await page.getByLabel('Password', { exact: true }).fill('wrong-password-1');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.getByText('Sign-in failed. Check your user name and password').waitFor();

  await page.getByLabel('Password', { exact: true }).fill(credentials['meena.lab'].temporary_password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL(`${base}/training/change-password`);
  await page.getByRole('heading', { name: 'Choose your own password' }).waitFor();

  // Any other page sends a person with a temporary password back here; the API refuses them.
  await page.goto(`${base}/training`);
  await page.waitForURL(`${base}/training/change-password`);
  const refused = await page.evaluate(async () => (await fetch('/training/api/me')).status);
  assert.equal(refused, 403);

  await page.getByLabel('Password you signed in with').fill(credentials['meena.lab'].temporary_password);
  await page.getByLabel('New password', { exact: true }).fill('meena likes tea 1');
  await page.getByLabel('New password again').fill('meena likes tea 1');
  await page.getByRole('button', { name: 'Save my new password' }).click();
  await page.getByText('Do not use your user name or your name in the password.').waitFor();

  await page.getByLabel('New password', { exact: true }).fill(NEW_PASSWORD['meena.lab']);
  await page.getByLabel('New password again').fill(NEW_PASSWORD['meena.lab']);
  await page.getByRole('button', { name: 'Save my new password' }).click();
  await page.waitForURL(`${base}/training`);
  await page.getByRole('heading', { name: 'Hello, Meena' }).waitFor();
  const cards = page.locator('#modules li.card');
  await cards.first().waitFor();
  assert.deepEqual(await cards.evaluateAll((li) => li.map((x) => x.dataset.module)), [...videosOf('LAB').required]);
  assert.equal(await cards.last().getByRole('link', { name: 'Watch' }).count(), 1);
  await page.close();
});

test('the API: assigned modules; the video in byte ranges, only to whom it is assigned', async () => {
  // With the password she chose in the browser.
  learner = (await signIn('meena.lab', NEW_PASSWORD['meena.lab'])).client;
  lastMark = Date.now();
  const me = await learner.get('/training/api/me');
  assert.equal(me.status, 200);
  assert.deepEqual(
    me.data.modules.map((m) => m.id),
    videosOf('LAB').required,
  );
  assert.deepEqual(me.data.overall, { assigned: videosOf('LAB').required.length, passed: 0, averageBest: null });

  const bytes = readFileSync(video(LAB));
  const part = await learner.request('GET', `/training/videos/${LAB}.mp4`, { headers: { Range: 'bytes=1000-4999' } });
  assert.equal(part.status, 206);
  assert.equal(part.headers.get('content-range'), `bytes 1000-4999/${bytes.length}`);
  assert.equal(part.headers.get('accept-ranges'), 'bytes');
  assert.equal(part.headers.get('content-type'), 'video/mp4');
  assert.deepEqual(Buffer.from(await part.arrayBuffer()), bytes.subarray(1000, 5000));
  const tail = await learner.request('GET', `/training/videos/${LAB}.mp4`, { headers: { Range: 'bytes=-100' } });
  assert.equal(tail.status, 206);
  assert.deepEqual(Buffer.from(await tail.arrayBuffer()), bytes.subarray(bytes.length - 100));
  const beyond = await learner.request('GET', `/training/videos/${LAB}.mp4`, {
    headers: { Range: `bytes=${bytes.length}-` },
  });
  assert.equal(beyond.status, 416);

  assert.equal(
    (await new Client().request('GET', `/training/videos/${LAB}.mp4`, { headers: { Range: 'bytes=0-99' } })).status,
    401,
  );
  assert.equal(
    (await learner.request('GET', `/training/videos/${OTHER}.mp4`, { headers: { Range: 'bytes=0-99' } })).status,
    403,
  );
  assert.equal((await learner.get(`/training/api/module/${OTHER}`)).status, 403);
});

test('progress: an implausible jump is refused, and the quiz stays shut below 90%', async () => {
  const jump = await learner.post('/training/api/progress', { module: LAB, ranges: [[0, 250]] });
  assert.equal(jump.status, 422);
  assert.equal(jump.data.error, 'implausible_progress');
  const early = await learner.get(`/training/api/quiz/${LAB}/start`);
  assert.equal(early.status, 403);
  assert.equal(early.data.error, 'watch_more');
  const bad = await learner.post('/training/api/progress', { module: LAB, ranges: [['a', 'b']] });
  assert.equal(bad.status, 400);
  assert.equal((await learner.post('/training/api/progress', { module: OTHER, ranges: [[0, 1]] })).status, 403);

  // To 90.5% of the video (and the clamp: what goes past the end is not counted twice), while the next tests run.
  const target = MODULES.get(LAB).seconds * 0.905;
  watching = watch(learner, 0, target).then(
    () => ({ ok: true }),
    (error) => ({ ok: false, error }),
  );
});

test('five wrong passwords in a row lock the account for 15 minutes, with one message for every failure', async () => {
  const wrong = await new Client().post('/training/api/login', { username: 'kavya.ot', password: 'not-it-at-all' });
  const message = wrong.data.message;
  assert.equal(wrong.status, 401);
  for (let i = 0; i < 4; i++) {
    assert.equal(
      (await new Client().post('/training/api/login', { username: 'kavya.ot', password: 'not-it-at-all' })).status,
      401,
    );
  }
  const locked = await new Client().post('/training/api/login', {
    username: 'kavya.ot',
    password: credentials['kavya.ot'].temporary_password,
  });
  assert.equal(locked.status, 401, 'the right password, while locked');
  assert.equal(locked.data.message, message);
  const nobody = await new Client().post('/training/api/login', { username: 'nobody.op', password: 'not-it-at-all' });
  assert.equal(nobody.data.message, message);
});

test('the administrator resets a password (shown once, sessions revoked) and deactivates an account', async () => {
  const admin = await signedIn('training.admin');
  const { client: kavya } = await signIn('kavya.op');
  assert.equal((await kavya.get('/training/api/me')).status, 403, 'password_change_required');

  const reset = await admin.post('/training/api/staff/reset-password', { username: 'kavya.op' });
  secrets.push(reset.data.temporaryPassword);
  assert.equal(reset.status, 200);
  assert.match(reset.data.temporaryPassword, /^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/);
  assert.equal((await kavya.get('/training/api/me')).status, 401, 'the old session is revoked');
  assert.equal(
    (
      await new Client().post('/training/api/login', {
        username: 'kavya.op',
        password: credentials['kavya.op'].temporary_password,
      })
    ).status,
    401,
  );
  const again = await signIn('kavya.op', reset.data.temporaryPassword);
  assert.equal(again.mustChange, true);

  assert.equal((await admin.post('/training/api/staff/deactivate', { username: 'kavya.op' })).status, 200);
  assert.equal((await again.client.get('/training/api/me')).status, 401);
  assert.equal(
    (await new Client().post('/training/api/login', { username: 'kavya.op', password: reset.data.temporaryPassword }))
      .status,
    401,
  );
  assert.equal((await admin.post('/training/api/staff/activate', { username: 'kavya.op' })).status, 200);
  await signIn('kavya.op', reset.data.temporaryPassword);
  assert.equal((await admin.post('/training/api/staff/deactivate', { username: 'training.admin' })).status, 409);
  assert.equal((await learner.post('/training/api/staff/reset-password', { username: 'kavya.op' })).status, 403);
});

test('a learner may not read the report', async () => {
  assert.equal((await learner.get('/training/api/report')).status, 403);
  assert.equal((await learner.request('GET', '/training/api/report.csv')).status, 403);
  const page = await learner.request('GET', '/training/report');
  assert.equal(page.status, 403);
  assert.match(await page.text(), /This page is not for your account/);
});

test('progress reaches 90%: the union of what was watched opens the quiz', { timeout: 300_000 }, async () => {
  const result = await watching;
  if (!result.ok) throw result.error;
  const s = await status(learner);
  assert.ok(s.watchedPercent >= 90 && s.watchedPercent <= 91, String(s.watchedPercent));
  assert.equal(s.quiz, 'ready');
  // Watching a part again adds nothing to the union.
  const before = s.watchedSeconds;
  const after = await watchPart(learner, 10, 20);
  assert.equal(after.watchedSeconds, before);
});

let firstAttempt;
let rewatch;

test('a failed attempt (answered wrongly on purpose) gives the explanations and where to watch again (Chromium)', async () => {
  const context = await browser.newContext();
  // The test posts what is watched itself: the page's own player must not.
  await context.route('**/training/videos/**', (route) => route.abort());
  const page = await context.newPage();
  await signInPage(page, 'meena.lab', NEW_PASSWORD['meena.lab'], 'Meena');
  await page.goto(`${base}/training/module/${LAB}#quiz`);
  const start = page.getByRole('button', { name: 'Start the quiz' });
  await start.waitFor();
  await page.waitForFunction(() => !document.getElementById('start').disabled);

  const started = page.waitForResponse((r) => r.url().endsWith(`/training/api/quiz/${LAB}/start`));
  await start.click();
  const drawn = await (await started).json();
  // Stems and options only: no answer and no explanation reaches the browser before the attempt is sent.
  assert.deepEqual(Object.keys(drawn.questions[0]).sort(), ['id', 'options', 'stem']);
  assert.doesNotMatch(JSON.stringify(drawn), /"answer"|"why"/);

  const fieldsets = page.locator('#quiz-form fieldset');
  await fieldsets.first().waitFor();
  assert.equal(await fieldsets.count(), 5);
  const asked = [];
  for (let i = 0; i < 5; i++) {
    const q = QUIZ[LAB].find((x) => x.id === drawn.questions[i].id);
    assert.equal(await fieldsets.nth(i).locator('legend').textContent(), `${i + 1}. ${q.stem}`);
    asked.push(q);
  }
  // Two wrong, at two different steps; three right: 60%.
  const wrongIds = [asked[0].id, asked.find((q) => q.step !== asked[0].step).id];
  const answers = asked.map((q) => (wrongIds.includes(q.id) ? (q.answer + 1) % 4 : q.answer));
  for (let i = 0; i < 5; i++) await fieldsets.nth(i).locator('input[type="radio"]').nth(answers[i]).check();
  await page.getByRole('button', { name: 'Send my answers' }).click();
  const result = page.locator('#result');
  await result.waitFor();
  assert.equal(await result.locator('.score').textContent(), '60%');
  await result.getByText('You did not pass this time.').waitFor();

  const mod = MODULES.get(LAB);
  const clock = (t) => `${Math.floor(t / 60)}:${String(Math.floor(t % 60)).padStart(2, '0')}`;
  const reviewed = await result.locator('li[data-question]').evaluateAll((li) => li.map((x) => x.dataset.question));
  assert.deepEqual(reviewed.sort(), [...wrongIds].sort());
  for (const id of wrongIds) {
    const q = QUIZ[LAB].find((x) => x.id === id);
    const item = result.locator(`li[data-question="${id}"]`);
    await item.getByText(`Why: ${q.why}`).waitFor();
    await item.getByRole('button', { name: `Watch again from ${clock(mod.steps[q.step])}` }).waitFor();
  }
  // The button takes the video to the step.
  const firstWrong = QUIZ[LAB].find((x) => x.id === wrongIds[0]);
  await result.locator(`li[data-question="${wrongIds[0]}"] button`).click();
  const position = await page.evaluate(() => document.getElementById('video').currentTime);
  assert.ok(Math.abs(position - mod.steps[firstWrong.step]) < 1, `the video is at ${position}`);

  // The retake is shut until the parts are watched again, and the page says which.
  const steps = [...new Set(wrongIds.map((id) => QUIZ[LAB].find((x) => x.id === id).step))].sort(
    (a, b) => mod.steps[a] - mod.steps[b],
  );
  await page.locator('#rewatch').waitFor();
  assert.equal(await page.locator('#rewatch-list button').count(), steps.length);
  assert.equal(await page.getByRole('button', { name: 'Try the quiz again' }).isDisabled(), true);
  firstAttempt = { asked, answers, wrongIds, steps };
  await context.close();
});

test(
  'the retake stays locked until each part is watched again: 30 s from within 5 s of the step',
  { timeout: 180_000 },
  async () => {
    const mod = MODULES.get(LAB);
    const s = await status(learner);
    assert.equal(s.quiz, 'rewatch');
    assert.equal(s.attempts, 1);
    assert.equal(s.lastScore, 60);
    assert.deepEqual(
      s.rewatch.map((p) => p.step),
      firstAttempt.steps,
    );
    for (const p of s.rewatch) {
      assert.equal(p.at, mod.steps[p.step]);
      assert.ok(p.until > p.at && p.until <= p.at + 30);
    }
    rewatch = s.rewatch;
    const locked = await learner.get(`/training/api/quiz/${LAB}/start`);
    assert.equal(locked.status, 403);
    assert.equal(locked.data.error, 'rewatch_required');
    assert.deepEqual(
      locked.data.rewatch.map((p) => p.label),
      rewatch.map((p) => p.label),
    );

    // A stretch that starts 10 s late does not count.
    const [first, ...others] = rewatch;
    const late = await watchPart(learner, first.at + 10, first.until);
    assert.equal(late.quiz, 'rewatch');
    assert.equal(late.rewatch.length, rewatch.length);

    // The first part, watched properly: one part fewer remains.
    const afterFirst = await watchPart(learner, first.at, first.until);
    assert.deepEqual(
      afterFirst.rewatch.map((p) => p.step),
      others.map((p) => p.step),
    );
    for (const p of others) await watchPart(learner, p.at, p.until);
    const open = await status(learner);
    assert.equal(open.quiz, 'ready');
    assert.deepEqual(open.rewatch, []);
  },
);

let secondAttempt;

test('a passing retake, with the questions the first attempt did not ask (Chromium)', async () => {
  const context = await browser.newContext();
  await context.route('**/training/videos/**', (route) => route.abort());
  const page = await context.newPage();
  await signInPage(page, 'meena.lab', NEW_PASSWORD['meena.lab'], 'Meena');
  await page.goto(`${base}/training/module/${LAB}`);
  const retry = page.getByRole('button', { name: 'Try the quiz again' });
  await retry.waitFor();
  await page.waitForFunction(() => !document.getElementById('start').disabled);
  const started = page.waitForResponse((r) => r.url().endsWith(`/training/api/quiz/${LAB}/start`));
  await retry.click();
  const drawn = await (await started).json();
  const ids = drawn.questions.map((q) => q.id);
  const fresh = QUIZ[LAB].map((q) => q.id).filter((id) => !firstAttempt.asked.some((q) => q.id === id));
  assert.deepEqual(
    fresh.filter((id) => !ids.includes(id)),
    [],
    'every question the first attempt did not ask is asked now',
  );
  const asked = ids.map((id) => QUIZ[LAB].find((q) => q.id === id));
  const objectives = new Set(asked.map((q) => q.objective));
  assert.equal(objectives.size, MODULES.get(LAB).objectives.length);

  const fieldsets = page.locator('#quiz-form fieldset');
  await fieldsets.first().waitFor();
  const answers = asked.map((q) => q.answer);
  for (let i = 0; i < 5; i++) await fieldsets.nth(i).locator('input[type="radio"]').nth(answers[i]).check();
  await page.getByRole('button', { name: 'Send my answers' }).click();
  const result = page.locator('#result');
  await result.waitFor();
  assert.equal(await result.locator('.score').textContent(), '100%');
  await result.getByText('Well done. You passed this quiz.').waitFor();
  secondAttempt = { asked, answers };

  await page.goto(`${base}/training`);
  const card = page.locator(`li.card[data-module="${LAB}"]`);
  await card.getByText('Passed 100%').waitFor();
  await context.close();

  const s = await status(learner);
  assert.equal(s.complete, true);
  assert.equal(s.bestScore, 100);
  assert.equal(s.firstScore, 60);
  assert.equal(s.attempts, 2);
});

test('the report shows exactly that, per person, per department and per question (API, CSV and Chromium)', async () => {
  const hr = await signedIn('arulmozhi.hr');
  // A report reader may watch any video.
  assert.equal(
    (await hr.request('GET', `/training/videos/${OTHER}.mp4`, { headers: { Range: 'bytes=0-99' } })).status,
    206,
  );

  const { status: code, data } = await hr.get('/training/api/report');
  assert.equal(code, 200);
  const meena = data.people.find((p) => p.username === 'meena.lab');
  assert.equal(meena.department, 'LAB');
  assert.deepEqual(meena.roles, ['LabTechnician']);
  assert.equal(meena.assigned, videosOf('LAB').required.length);
  assert.equal(meena.passed, 1);
  assert.equal(meena.averageBest, 100);
  assert.equal(meena.status, 'In progress');
  assert.ok(meena.lastActivity > Date.now() - 15 * 60 * 1000);
  const lab = meena.modules.find((m) => m.id === LAB);
  assert.equal(lab.attempts, 2);
  assert.equal(lab.bestScore, 100);
  assert.equal(lab.firstScore, 60);
  assert.equal(lab.passed, true);
  assert.equal(lab.complete, true);
  assert.ok(lab.passedAt > 0);
  assert.ok(lab.watchedPercent >= 90);
  for (const m of meena.modules.filter((x) => x.id !== LAB))
    assert.deepEqual([m.attempts, m.bestScore, m.watchedPercent], [0, null, 0]);

  assert.deepEqual(
    data.people.map((p) => p.username).sort(),
    ['arulmozhi.hr', 'kavya.op', 'kavya.ot', 'meena.lab'],
    'the administrator, with no modules, is not a learner',
  );
  const department = (d) => data.departments.find((x) => x.department === d);
  assert.deepEqual(department('LAB'), {
    department: 'LAB',
    people: 1,
    completed: 0,
    inProgress: 1,
    notStarted: 0,
    modulesAssigned: videosOf('LAB').required.length,
    modulesPassed: 1,
    averageBest: 100,
  });
  assert.equal(department('OP').notStarted, 1);

  // Each question: how often it was asked, and how often answered right, over both attempts.
  const expected = new Map();
  for (const attempt of [firstAttempt, secondAttempt]) {
    attempt.asked.forEach((q, i) => {
      const n = expected.get(q.id) ?? { answered: 0, correct: 0 };
      n.answered++;
      if (attempt.answers[i] === q.answer) n.correct++;
      expected.set(q.id, n);
    });
  }
  const labModule = data.modules.find((m) => m.id === LAB);
  assert.equal(labModule.assigned, 1);
  assert.equal(labModule.completed, 1);
  assert.equal(labModule.attempts, 2);
  assert.equal(labModule.firstAttemptPassRate, 0);
  assert.equal(labModule.questions.length, 8);
  for (const q of labModule.questions) {
    const n = expected.get(q.id) ?? { answered: 0, correct: 0 };
    assert.equal(q.answered, n.answered, q.id);
    assert.equal(q.correct, n.correct, q.id);
    assert.equal(q.shareCorrect, n.answered ? Math.round((n.correct / n.answered) * 100) : null, q.id);
  }
  for (const id of firstAttempt.wrongIds)
    assert.ok(labModule.questions.find((q) => q.id === id).correct < expected.get(id).answered);

  // The CSV: one row for each person and module.
  const csv = await hr.request('GET', '/training/api/report.csv?department=LAB');
  assert.equal(csv.status, 200);
  assert.match(csv.headers.get('content-type'), /^text\/csv/);
  assert.match(
    csv.headers.get('content-disposition'),
    /attachment; filename="hc360-training-report-lab-\d{4}-\d{2}-\d{2}\.csv"/,
  );
  const [header, ...rows] = parseCsv((await csv.text()).replace(/^\uFEFF/, ''));
  assert.equal(rows.length, videosOf('LAB').required.length);
  const row = Object.fromEntries(header.map((h, i) => [h, rows.find((r) => r.includes(LAB))[i]]));
  assert.equal(row['User name'], 'meena.lab');
  assert.equal(row['Best score %'], '100');
  assert.equal(row['First attempt score %'], '60');
  assert.equal(row.Attempts, '2');
  assert.equal(row.Passed, 'Yes');
  assert.match(row['Passed on (IST)'], /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$/);
  const all = parseCsv(await (await hr.request('GET', '/training/api/report.csv')).text());
  assert.equal(
    all.length - 1,
    ['LAB', 'OT', 'HR', 'OP'].reduce((n, d) => n + videosOf(d).required.length, 0),
    'the required videos of the LAB, OT, HR and OP people',
  );

  // The report page, with the department filter.
  const page = await browser.newPage();
  await signInPage(page, 'arulmozhi.hr', NEW_PASSWORD['arulmozhi.hr'], 'K. Arulmozhi');
  await page.getByRole('link', { name: 'Report' }).click();
  await page.waitForURL(`${base}/training/report`);
  await page.locator('#departments tbody tr').first().waitFor();
  assert.equal(await page.locator('#people details').count(), 4);
  await page.getByLabel('Department').selectOption('LAB');
  assert.equal(await page.locator('#people details').count(), 1);
  const person = page.locator('details[data-user="meena.lab"]');
  await person.getByText('In progress').waitFor();
  await person.locator('summary .badge').first().click();
  const row2 = person.locator(`tr[data-module="${LAB}"]`);
  assert.deepEqual((await row2.locator('td').allTextContents()).slice(1, 5), [
    `${lab.watchedPercent}%`,
    '2',
    '100%',
    '60%',
  ]);
  assert.equal(
    await page.getByRole('link', { name: 'Download CSV' }).getAttribute('href'),
    '/training/api/report.csv?department=LAB',
  );
  await page.close();
});

// -------------------------------------------------------------------- optional videos and the curriculum

/** What the report says about a person that must not move when an optional video is watched, passed or failed. */
const reportLine = (people, username) => {
  const { optionalModules, optionalAssigned, optionalPassed, lastActivity, ...line } = people.find(
    (p) => p.username === username,
  );
  return { line, optionalAssigned, optionalPassed, optionalModules, lastActivity };
};

test(
  'an optional video: watched, passed and failed by the learner, and it changes no one’s completion',
  { timeout: 400_000 },
  async () => {
    const hr = await again('arulmozhi.hr');
    const { required: requiredIds, optional: optionalIds } = videosOf('LAB');

    // Her lists: the required videos in `modules` as before, the optional ones (with this one) in `optional`.
    const before = await meOf(learner);
    assert.deepEqual(
      before.modules.map((m) => m.id),
      requiredIds,
    );
    assert.deepEqual(
      before.optional.map((m) => m.id),
      optionalIds,
    );
    assert.ok(!before.modules.some((m) => m.id === OPTIONAL));
    assert.deepEqual(before.overall, { assigned: requiredIds.length, passed: 1, averageBest: 100 });
    const reportBefore = reportLine((await hr.get('/training/api/report')).data.people, 'meena.lab');
    assert.equal(reportBefore.optionalAssigned, optionalIds.length);
    assert.equal(reportBefore.optionalPassed, 0);

    // She may open it and have its bytes; she still has no right to the video that is neither.
    const info = await learner.get(`/training/api/module/${OPTIONAL}`);
    assert.equal(info.status, 200);
    assert.equal(info.data.assigned, true);
    assert.equal(info.data.optional, true);
    assert.equal((await learner.get(`/training/api/module/${LAB}`)).data.optional, false);
    const bytes = readFileSync(video(OPTIONAL));
    const part = await learner.request('GET', `/training/videos/${OPTIONAL}.mp4`, {
      headers: { Range: 'bytes=0-999' },
    });
    assert.equal(part.status, 206);
    assert.deepEqual(Buffer.from(await part.arrayBuffer()), bytes.subarray(0, 1000));
    assert.equal(
      (await learner.request('GET', `/training/videos/${OTHER}.mp4`, { headers: { Range: 'bytes=0-99' } })).status,
      403,
    );
    assert.equal((await learner.get(`/training/api/module/${OTHER}`)).status, 403);
    assert.equal((await learner.post('/training/api/progress', { module: OTHER, ranges: [[0, 1]] })).status, 403);
    assert.equal((await learner.get(`/training/api/quiz/${OTHER}/start`)).status, 403);
    assert.equal(
      (await learner.post(`/training/api/quiz/${OTHER}/submit`, { attemptId: 1, answers: [0, 0, 0, 0, 0] })).status,
      403,
    );

    // Progress is accepted for it, with the same rules: the quiz stays shut below 90%.
    const first = await learner.post('/training/api/progress', { module: OPTIONAL, ranges: [[0, 3]] });
    assert.equal(first.status, 200, JSON.stringify(first.data));
    assert.equal(first.data.status.id, OPTIONAL);
    assert.equal((await learner.get(`/training/api/quiz/${OPTIONAL}/start`)).data.error, 'watch_more');
    lastMark = Date.now();
    await watch(learner, 3, MODULES.get(OPTIONAL).seconds * 0.905, { module: OPTIONAL });
    const ready = (await meOf(learner)).optional.find((m) => m.id === OPTIONAL);
    assert.equal(ready.quiz, 'ready');

    const answered = async (right) => {
      const started = await learner.get(`/training/api/quiz/${OPTIONAL}/start`);
      assert.equal(started.status, 200, JSON.stringify(started.data));
      assert.equal(started.data.questions.length, 5);
      const answers = started.data.questions.map((q) => {
        const { answer } = QUIZ[OPTIONAL].find((x) => x.id === q.id);
        return right ? answer : (answer + 1) % 4;
      });
      return (
        await learner.post(`/training/api/quiz/${OPTIONAL}/submit`, { attemptId: started.data.attemptId, answers })
      ).data;
    };
    const unchanged = async () => {
      const me = await meOf(learner);
      assert.deepEqual(me.overall, before.overall, 'overall counts the required videos only');
      assert.deepEqual(me.modules, before.modules, 'the required videos are as they were');
      const { line, optionalAssigned } = reportLine((await hr.get('/training/api/report')).data.people, 'meena.lab');
      assert.deepEqual(line, reportBefore.line, 'her line in the report is as it was');
      assert.equal(optionalAssigned, optionalIds.length);
      const department = (await hr.get('/training/api/report')).data.departments.find((d) => d.department === 'LAB');
      assert.deepEqual(
        [department.modulesPassed, department.modulesAssigned, department.completed],
        [1, requiredIds.length, 0],
      );
      return me;
    };

    // Passed: 100%, and nothing else moves; the optional count and the person's page show it.
    const passed = await answered(true);
    assert.equal(passed.passed, true);
    assert.equal(passed.score, 100);
    let me = await unchanged();
    assert.equal(me.optional.find((m) => m.id === OPTIONAL).complete, true);
    assert.equal(reportLine((await hr.get('/training/api/report')).data.people, 'meena.lab').optionalPassed, 1);

    // Failed (a practice attempt after the pass, every answer wrong): the best score stays, and nothing else moves.
    const failed = await answered(false);
    assert.equal(failed.passed, false);
    assert.equal(failed.score, 0);
    me = await unchanged();
    const optional = me.optional.find((m) => m.id === OPTIONAL);
    assert.deepEqual(
      [optional.attempts, optional.bestScore, optional.firstScore, optional.lastScore],
      [2, 100, 100, 0],
    );
    assert.equal(reportLine((await hr.get('/training/api/report')).data.people, 'meena.lab').optionalPassed, 1);

    // The report: the optional count in the API and the CSV (the new columns at the end), and the person's page.
    const csv = await hr.request('GET', '/training/api/report.csv?department=LAB');
    const [header, ...rows] = parseCsv((await csv.text()).replace(/^\uFEFF/, ''));
    assert.deepEqual(header.slice(-2), ['Optional videos', 'Optional videos passed']);
    assert.equal(rows.length, requiredIds.length, 'one row for each required video, none for the optional ones');
    assert.ok(rows.every((r) => !r.includes(OPTIONAL)));
    for (const r of rows) assert.deepEqual(r.slice(-2), [String(optionalIds.length), '1']);
    const person = (await hr.get('/training/api/report/person/meena.lab')).data;
    assert.deepEqual(
      person.modules.map((m) => m.id),
      requiredIds,
    );
    assert.deepEqual(
      person.optional.map((m) => m.id),
      optionalIds,
    );
    assert.deepEqual([person.person.passed, person.person.assigned], [1, requiredIds.length]);
    assert.deepEqual([person.person.optionalPassed, person.person.optionalAssigned], [1, optionalIds.length]);
    const detail = person.optional.find((m) => m.id === OPTIONAL);
    assert.deepEqual([detail.attempts, detail.bestScore, detail.firstScore, detail.complete], [2, 100, 100, true]);
    assert.equal(detail.history.length, 2);
    assert.equal(detail.history[1].questions.filter((q) => !q.correct).length, 5, 'the questions answered wrongly');
    assert.doesNotMatch(JSON.stringify(person), /"answer"|"why"|"options"/);

    // Every attempt counts in the video's statistics, and "have" counts the people it is required of.
    const { modules, people } = (await hr.get('/training/api/report')).data;
    const stats = modules.find((m) => m.id === OPTIONAL);
    assert.equal(stats.attempts, 2);
    assert.equal(stats.assigned, 0, 'it is required of nobody on this roster');
    const offered = people.filter((p) => p.active && p.optionalModules.some((m) => m.id === OPTIONAL));
    assert.ok(offered.some((p) => p.username === 'meena.lab'));
    assert.equal(stats.optionalFor, offered.length);
    assert.equal(
      stats.questions.reduce((n, q) => n + q.answered, 0),
      10,
    );
  },
);

test('the pages: optional videos on her home page, the curriculum page for HR and the forbidden page for a learner (Chromium)', async () => {
  const context = await browser.newContext();
  await context.route('**/training/videos/**', (route) => route.abort());
  const page = await context.newPage();
  await signInPage(page, 'meena.lab', NEW_PASSWORD['meena.lab'], 'Meena');
  const required = page.locator('#modules li.card');
  await required.first().waitFor();
  assert.deepEqual(await required.evaluateAll((li) => li.map((x) => x.dataset.module)), videosOf('LAB').required);
  assert.match(
    await page.locator('#summary').textContent(),
    new RegExp(`1 of ${videosOf('LAB').required.length}\\s*modules passed`),
  );
  await page.getByRole('heading', { name: 'Optional videos' }).waitFor();
  await page.getByText('These show other screens on your menu. They are not needed to finish your training.').waitFor();
  const box = page.locator('#optional-details');
  assert.equal(await box.evaluate((d) => d.open), false, 'closed until she opens it');
  const optionalCount = videosOf('LAB').optional.length;
  assert.equal(
    (await box.locator('summary').textContent()).trim(),
    optionalCount === 1 ? '1 optional video' : `${optionalCount} optional videos`,
  );
  const cards = page.locator('#optional-modules li.card');
  assert.equal(await cards.first().isVisible(), false);
  await box.locator('summary').click();
  assert.equal(await box.evaluate((d) => d.open), true);
  assert.deepEqual(await cards.evaluateAll((li) => li.map((x) => x.dataset.module)), videosOf('LAB').optional);
  await cards.first().waitFor({ state: 'visible' });
  await page.locator(`li.card[data-module="${OPTIONAL}"]`).getByText('Passed 100%').waitFor();
  // The module page says so, and "Well done" does not wait for it.
  await page.goto(`${base}/training/module/${OPTIONAL}`);
  await page.waitForFunction(() => /Optional/.test(document.getElementById('meta').textContent));
  assert.equal(await page.getByRole('link', { name: 'Curriculum' }).count(), 0, 'no right, no link');
  await page.goto(`${base}/training/curriculum`);
  await page.getByRole('heading', { name: 'This page is not for your account' }).waitFor();
  await context.close();

  // A learner gets the forbidden page and nothing from the API.
  const forbidden = await learner.request('GET', '/training/curriculum');
  assert.equal(forbidden.status, 403);
  assert.match(await forbidden.text(), /This page is not for your account/);
  assert.equal((await learner.get('/training/api/curriculum')).status, 403);
  assert.equal((await new Client().get('/training/api/curriculum')).status, 401);

  // HR: the Curriculum link, a department, and the lab technician's required and optional videos.
  const hrContext = await browser.newContext();
  const hrPage = await hrContext.newPage();
  await signInPage(hrPage, 'arulmozhi.hr', NEW_PASSWORD['arulmozhi.hr'], 'K. Arulmozhi');
  await hrPage.getByRole('link', { name: 'Curriculum' }).click();
  await hrPage.waitForURL(`${base}/training/curriculum`);
  await hrPage.getByRole('heading', { name: 'Curriculum', level: 1 }).waitFor();
  await hrPage.locator('.role-block').first().waitFor();
  const staffRoles = Object.keys(ROLES).filter((r) => r !== 'Patient');
  assert.equal(await hrPage.locator('.role-block').count(), staffRoles.length, 'All roles');
  await hrPage.getByLabel('Department').selectOption('LAB');
  const blocks = hrPage.locator('.role-block');
  assert.equal(await blocks.count(), 1);
  await blocks.first().getByRole('heading', { name: 'Lab technician', level: 2 }).waitFor();
  const listed = (group) =>
    blocks
      .first()
      .locator(`[data-group="${group}"] li[data-module]`)
      .evaluateAll((li) => li.map((x) => x.dataset.module));
  assert.deepEqual(await listed('required'), ROLES.LabTechnician.required);
  assert.deepEqual(await listed('optional'), ROLES.LabTechnician.optional);
  assert.ok((await listed('optional')).includes(OPTIONAL));
  const first = await blocks.first().locator('[data-group="required"] li').first().textContent();
  assert.match(first, new RegExp(`${MODULES.get('00-getting-started').title}.*\\d+ minutes?`));
  await blocks
    .first()
    .getByText(/\d+ videos? · \d+ minutes? in all/)
    .first()
    .waitFor();
  assert.equal(await hrPage.getByRole('button', { name: 'Print this page' }).isVisible(), true);
  // A department with two roles shows both.
  await hrPage.getByLabel('Department').selectOption('OT');
  assert.deepEqual(
    await blocks.evaluateAll((b) => b.map((x) => x.dataset.role)),
    JSON.parse(readFileSync(join(PORTAL, 'content/departments.json'), 'utf8')).OT,
  );
  assert.equal(
    new URL(hrPage.url()).pathname,
    '/training/curriculum',
    'the chosen department is kept in the address after #',
  );
  await hrContext.close();
});

// ------------------------------------------------------------------------------------------------ staff accounts (HR)

/** Signed in again, with the password the person chose earlier in the run. */
const again = async (username) => (await signIn(username, NEW_PASSWORD[username])).client;
const PASSWORD_SHAPE = /^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/;
const staffApi = (path) => `/training/api/staff${path}`;
const staffPeople = async (client) => (await client.get(staffApi(''))).data.people;
const dated = /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$/;

/** HR in Chromium, on the staff accounts page. */
async function hrStaffPage() {
  const context = await browser.newContext({ acceptDownloads: true });
  const page = await context.newPage();
  await signInPage(page, 'arulmozhi.hr', NEW_PASSWORD['arulmozhi.hr'], 'K. Arulmozhi');
  await page.getByRole('link', { name: 'Staff accounts' }).click();
  await page.waitForURL(`${base}/training/staff`);
  await page.locator('#people tbody tr[data-user]').first().waitFor();
  return { context, page };
}

test('HR adds one person in Chromium, and the person signs in, changes the password and sees their videos', async () => {
  const { context, page } = await hrStaffPage();
  await page.getByLabel('Name', { exact: true }).first().fill('Ponni  Valli');
  await page.locator('#one-department').selectOption('DIETARY');
  // The department's roles are ticked by themselves; the person's videos follow from them.
  assert.deepEqual(await page.locator('#one-roles-box input:checked').evaluateAll((l) => l.map((x) => x.value)), [
    'Dietitian',
  ]);
  await page.getByRole('button', { name: 'Create the account' }).click();
  const result = page.locator('#one-result');
  await result.getByText('User name:').waitFor();
  const password = await result.locator('.secret').textContent();
  secrets.push(password);
  passwordOf.set('ponnivalli.dietary', password);
  assert.match(password, PASSWORD_SHAPE);
  assert.match(await result.textContent(), /ponnivalli\.dietary/);
  assert.match(await result.textContent(), /shown only now/);
  assert.equal(await result.getByRole('button', { name: 'Print slip' }).count(), 1);
  assert.equal(await result.getByRole('button', { name: 'Copy' }).count(), 1);
  // The new account is in the list, never signed in, and the slip holds what the person needs.
  const row = page.locator('tr[data-user="ponnivalli.dietary"]');
  await row.locator('.badge', { hasText: 'Never signed in' }).waitFor();
  await row.getByText('Ponni Valli').waitFor();
  await page.evaluate(() => (window.print = () => {}));
  await result.getByRole('button', { name: 'Print slip' }).click();
  const slip = await page.locator('#slips .slip').textContent();
  assert.match(slip, new RegExp(`${base}/training`));
  assert.match(slip, /Ponni Valli/);
  assert.match(slip, /ponnivalli\.dietary/);
  assert.ok(slip.includes(password));
  assert.match(slip, /You will choose your own password at the first sign-in/);
  await context.close();

  const person = await browser.newPage();
  await person.goto(`${base}/training`);
  await person.getByLabel('User name').fill('ponnivalli.dietary');
  await person.getByLabel('Password', { exact: true }).fill(password);
  await person.getByRole('button', { name: 'Sign in' }).click();
  await person.waitForURL(`${base}/training/change-password`);
  await person.getByLabel('Password you signed in with').fill(password);
  await person.getByLabel('New password', { exact: true }).fill(NEW_PASSWORD['ponnivalli.dietary']);
  await person.getByLabel('New password again').fill(NEW_PASSWORD['ponnivalli.dietary']);
  await person.getByRole('button', { name: 'Save my new password' }).click();
  await person.waitForURL(`${base}/training`);
  await person.getByRole('heading', { name: 'Hello, Ponni Valli' }).waitFor();
  const cards = person.locator('#modules li.card');
  await cards.first().waitFor();
  assert.deepEqual(await cards.evaluateAll((li) => li.map((x) => x.dataset.module)), [...videosOf('DIETARY').required]);
  assert.equal(await person.getByRole('link', { name: 'Staff accounts' }).count(), 0, 'no right, no link');
  await person.close();
});

test('the list check refuses an unknown department and makes nothing; the corrected list makes the accounts', async () => {
  const hr = await again('arulmozhi.hr');
  const before = (await staffPeople(hr)).length;
  const { context, page } = await hrStaffPage();
  await page.locator('#many-text').fill('name\tdepartment\nArun\tPHARMACY\nMuthu\tLaundry\nMeena\tLAB\n');
  await page.getByRole('button', { name: 'Check the list' }).click();
  const rows = page.locator('#many-table tbody tr');
  await rows.first().waitFor();
  assert.equal(await rows.count(), 3);
  assert.match(await rows.nth(1).textContent(), /"LAUNDRY" is not a department of the portal.*OP, IP, ICU/);
  assert.equal(await page.locator('#many-create').isDisabled(), true);
  assert.equal((await staffPeople(hr)).length, before, 'checking writes nothing');
  // The same through the API: refused as a whole, nothing made.
  const refused = await hr.post(staffApi('/create'), {
    people: [
      { name: 'Arun', department: 'PHARMACY' },
      { name: 'Muthu', department: 'Laundry' },
    ],
  });
  assert.equal(refused.status, 400);
  assert.equal(refused.data.error, 'check_failed');
  assert.match(refused.data.rows[1].problem, /LAUNDRY/);
  assert.equal(refused.data.rows[0].problem, null);
  assert.equal((await staffPeople(hr)).length, before, 'no account of a refused list');

  // Corrected: the repeated name (meena.lab) waits for "create anyway".
  await page.locator('#many-text').fill('name\tdepartment\nArun\tPHARMACY\nMeena\tLAB\n');
  await page.getByRole('button', { name: 'Check the list' }).click();
  await rows.first().waitFor();
  assert.deepEqual(await rows.evaluateAll((tr) => tr.map((x) => x.children[4].textContent)), [
    'arun.pharmacy',
    'meena2.lab',
  ]);
  const counts = (role) => `${ROLES[role].required.length} required · ${ROLES[role].optional.length} optional`;
  assert.deepEqual(await rows.evaluateAll((tr) => tr.map((x) => x.children[5].textContent)), [
    counts('Pharmacist'),
    counts('LabTechnician'),
  ]);
  assert.equal(await page.locator('#many-create').isDisabled(), true, 'a repeated person needs a tick');
  const create = page.getByRole('button', { name: 'Create 2 accounts' });
  await create.waitFor();
  await rows
    .nth(1)
    .getByLabel(/create anyway/)
    .check();
  assert.equal(await create.isDisabled(), false);
  const apiDuplicate = await hr.post(staffApi('/create'), { people: [{ name: 'Meena', department: 'LAB' }] });
  assert.equal(apiDuplicate.status, 400);
  assert.equal(apiDuplicate.data.rows[0].duplicateOf, 'meena.lab');
  await create.click();
  const made = page.locator('#many-made tbody tr');
  await made.first().waitFor();
  assert.deepEqual(await made.evaluateAll((tr) => tr.map((x) => x.dataset.user)), ['arun.pharmacy', 'meena2.lab']);
  const passwords = await made.evaluateAll((tr) => tr.map((x) => x.children[3].textContent));
  for (const p of passwords) assert.match(p, PASSWORD_SHAPE);
  secrets.push(...passwords);
  passwordOf.set('arun.pharmacy', passwords[0]);

  // The passwords as a file, made in the browser: a byte-order mark, and the five columns.
  const [download] = await Promise.all([
    page.waitForEvent('download'),
    page.getByRole('button', { name: 'Download the passwords (CSV)' }).click(),
  ]);
  assert.match(download.suggestedFilename(), /^hc360-new-accounts-\d{4}-\d{2}-\d{2}\.csv$/);
  const file = readFileSync(await download.path(), 'utf8');
  assert.ok(file.startsWith('\uFEFFName,Department,Sign in at,User name,Temporary password\r\n'));
  const [, ...lines] = parseCsv(file);
  assert.deepEqual(
    lines.map((l) => [l[0], l[1], l[2], l[3], l[4]]),
    [
      ['Arun', 'PHARMACY', `${base}/training`, 'arun.pharmacy', passwords[0]],
      ['Meena', 'LAB', `${base}/training`, 'meena2.lab', passwords[1]],
    ],
  );
  assert.equal(await page.getByRole('button', { name: 'Print slips' }).count(), 1);
  await context.close();

  assert.equal((await staffPeople(hr)).length, before + 2);
  const meena2 = await signIn('meena2.lab', passwords[1]);
  assert.equal(meena2.mustChange, true);
  const search = (await staffPeople(hr)).find((p) => p.username === 'meena2.lab');
  assert.equal(search.name, 'Meena');
  assert.equal(search.mustChange, true);
  assert.ok(search.lastSignIn > 0);
});

test('HR may not change the administrator or an account with a right, nor give rights; a learner may do none of it', async () => {
  const hr = await again('arulmozhi.hr');
  const admin = await again('training.admin');
  assert.equal(
    (await admin.post(staffApi('/rights'), { username: 'meena2.lab', canReport: false, canManage: true })).status,
    200,
  );
  const forbidden = {
    error: 'forbidden',
    message: 'Only the training administrator can change this account.',
  };
  for (const username of ['training.admin', 'meena2.lab', 'arulmozhi.hr']) {
    for (const [path, extra] of [
      ['/reset-password', {}],
      ['/deactivate', {}],
      ['/activate', {}],
      ['/update', { name: 'Someone Else' }],
    ]) {
      const answer = await hr.post(staffApi(path), { username, ...extra });
      if (path === '/deactivate' && username === 'arulmozhi.hr') {
        assert.equal(answer.status, 409, 'nobody deactivates their own account');
        continue;
      }
      assert.equal(answer.status, 403, `${path} on ${username}`);
      assert.deepEqual(answer.data, forbidden, `${path} on ${username}`);
    }
  }
  assert.equal(
    (await hr.post(staffApi('/rights'), { username: 'kavya.op', canReport: true, canManage: false })).status,
    403,
  );
  assert.equal((await hr.post(staffApi('/reset-password'), { username: 'nobody.op' })).status, 404);
  const unchanged = await staffPeople(hr);
  assert.equal(unchanged.find((p) => p.username === 'training.admin').active, true);
  assert.equal(unchanged.find((p) => p.username === 'meena2.lab').canManage, true);
  assert.equal(unchanged.find((p) => p.username === 'meena2.lab').manageable, false);
  assert.equal(unchanged.find((p) => p.username === 'kavya.op').manageable, true);
  assert.equal(JSON.stringify(unchanged).includes('hash'), false, 'never a hash');
  assert.equal(
    (await admin.post(staffApi('/rights'), { username: 'meena2.lab', canReport: false, canManage: false })).status,
    200,
  );

  // A learner: no /staff route, and the forbidden page.
  const calls = [
    ['GET', ''],
    ['GET', '/events'],
    ['POST', '/check'],
    ['POST', '/create'],
    ['POST', '/update'],
    ['POST', '/reset-password'],
    ['POST', '/deactivate'],
    ['POST', '/activate'],
    ['POST', '/rights'],
  ];
  for (const [method, path] of calls) {
    const body =
      method === 'POST'
        ? { username: 'kavya.op', text: 'Kavya, OP', people: [], canReport: true, canManage: true }
        : undefined;
    const answer = await learner.json(method, staffApi(path), { body });
    assert.equal(answer.status, 403, `${method} ${path}`);
    assert.equal(
      (await new Client().json(method, staffApi(path), { body })).status,
      401,
      `${method} ${path} signed out`,
    );
  }
  const page = await learner.request('GET', '/training/staff');
  assert.equal(page.status, 403);
  assert.match(await page.text(), /This page is not for your account/);
  assert.equal((await hr.request('GET', '/training/staff')).status, 200);
});

test('the administrator gives a person the report right and takes it away, and cannot change their own', async () => {
  const admin = await again('training.admin');
  const ponni = await new Client();
  assert.equal(
    (
      await ponni.post('/training/api/login', {
        username: 'ponnivalli.dietary',
        password: NEW_PASSWORD['ponnivalli.dietary'],
      })
    ).status,
    200,
  );
  assert.equal((await ponni.get('/training/api/report')).status, 403);

  const given = await admin.post(staffApi('/rights'), {
    username: 'ponnivalli.dietary',
    canReport: true,
    canManage: false,
  });
  assert.deepEqual(given.data, { username: 'ponnivalli.dietary', canReport: true, canManage: false });
  assert.equal((await ponni.get('/training/api/report')).status, 200, 'at once, without signing in again');
  assert.equal((await ponni.get(staffApi(''))).status, 403, 'only the one right');

  // In Chromium the administrator's page has the two tick boxes, and unticking takes the right away.
  const context = await browser.newContext();
  const page = await context.newPage();
  await signInPage(page, 'training.admin', NEW_PASSWORD['training.admin'], 'Training administrator');
  await page.getByRole('link', { name: 'Staff accounts' }).click();
  const row = page.locator('tr[data-user="ponnivalli.dietary"]');
  await row.waitFor();
  assert.equal(await row.getByLabel(/^Report:/).isChecked(), true);
  assert.equal(await row.getByLabel(/^Staff accounts:/).isChecked(), false);
  assert.equal(
    await page.locator('tr[data-user="training.admin"] input[type="checkbox"]').count(),
    0,
    'not on their own',
  );
  await row.getByLabel(/^Report:/).uncheck();
  await context.close();
  for (const deadline = Date.now() + 10_000; (await ponni.get('/training/api/report')).status !== 403;) {
    assert.ok(Date.now() < deadline, 'the right is taken away');
    await sleep(200);
  }

  const own = await admin.post(staffApi('/rights'), { username: 'training.admin', canReport: false, canManage: false });
  assert.equal(own.status, 409);
  assert.equal(own.data.error, 'own_account');
  assert.equal(
    (await admin.post(staffApi('/rights'), { username: 'ponnivalli.dietary', canReport: 'yes', canManage: false }))
      .status,
    400,
  );
  assert.equal(
    (await admin.post(staffApi('/rights'), { username: 'nobody.op', canReport: true, canManage: false })).status,
    404,
  );
  assert.equal((await admin.post(staffApi('/deactivate'), { username: 'training.admin' })).status, 409);
});

test('HR changes a name, a department and roles, and the events say what', async () => {
  const hr = await again('arulmozhi.hr');
  const update = await hr.post(staffApi('/update'), {
    username: 'arun.pharmacy',
    name: 'Arun  K. Kumar',
    department: 'STORES',
    roles: 'Store keeper',
  });
  assert.equal(update.status, 200, JSON.stringify(update.data));
  assert.deepEqual(update.data, {
    username: 'arun.pharmacy',
    name: 'Arun K. Kumar',
    department: 'STORES',
    roles: ['StoreKeeper'],
    videos: ROLES.StoreKeeper.required.length,
    optionalVideos: ROLES.StoreKeeper.optional.length,
    changed: true,
  });
  assert.equal((await hr.post(staffApi('/update'), { username: 'arun.pharmacy', department: 'Laundry' })).status, 400);
  assert.equal((await hr.post(staffApi('/update'), { username: 'arun.pharmacy', roles: 'Patient' })).status, 400);
  assert.equal((await hr.post(staffApi('/update'), { username: 'arun.pharmacy' })).status, 400);
  const person = (await staffPeople(hr)).find((p) => p.username === 'arun.pharmacy');
  assert.equal(person.username, 'arun.pharmacy', 'the user name never changes');
  assert.deepEqual([person.name, person.department, person.roles], ['Arun K. Kumar', 'STORES', ['StoreKeeper']]);
});

test('the activity list says who did what, newest first, and holds no password', async () => {
  const hr = await again('arulmozhi.hr');
  const { status: code, data } = await hr.get(staffApi('/events?limit=100'));
  assert.equal(code, 200);
  const ids = data.events.map((e) => e.id);
  assert.deepEqual(
    ids,
    [...ids].sort((a, b) => b - a),
    'newest first',
  );
  assert.ok(data.events.every((e, i) => i === 0 || e.at <= data.events[i - 1].at));
  const find = (action, target) => data.events.find((e) => e.action === action && e.target === target);
  assert.equal(find('created', 'ponnivalli.dietary').actor, 'arulmozhi.hr');
  assert.match(find('created', 'ponnivalli.dietary').detail, /Department DIETARY; roles Dietitian/);
  assert.equal(find('created', 'meena2.lab').actor, 'arulmozhi.hr');
  assert.equal(find('password_reset', 'kavya.op').actor, 'training.admin');
  assert.equal(find('deactivated', 'kavya.op').actor, 'training.admin');
  assert.equal(find('activated', 'kavya.op').actor, 'training.admin');
  assert.match(find('rights_changed', 'ponnivalli.dietary').detail, /report: no to yes|report: yes to no/);
  assert.match(
    find('updated', 'arun.pharmacy').detail,
    /name: Arun to Arun K\. Kumar; department: PHARMACY to STORES; roles: Pharmacist to Store keeper/,
  );
  assert.deepEqual(data.events[0], {
    ...data.events[0],
    actor: 'arulmozhi.hr',
    action: 'updated',
    target: 'arun.pharmacy',
  });

  assert.ok(secrets.length >= 4);
  const everything = JSON.stringify(data) + JSON.stringify((await hr.get(staffApi('/events?limit=100'))).data);
  for (const secret of secrets)
    assert.equal(everything.includes(secret), false, 'a temporary password is in the events');
  assert.doesNotMatch(everything, /pbkdf2/i);

  // Paged: the first two, then what comes before them.
  const first = await hr.get(staffApi('/events?limit=2'));
  assert.deepEqual(
    first.data.events.map((e) => e.id),
    ids.slice(0, 2),
  );
  assert.equal(first.data.more, true);
  const next = await hr.get(staffApi(`/events?limit=2&before=${first.data.events[1].id}`));
  assert.deepEqual(
    next.data.events.map((e) => e.id),
    ids.slice(2, 4),
  );
  assert.equal((await hr.get(staffApi('/events?limit=101'))).status, 400);
  assert.equal(data.more, false);

  // In Chromium, the same list on the page, with "Show more" while there is more.
  const { context, page } = await hrStaffPage();
  await page.locator('#events tbody tr[data-event]').first().waitFor();
  const shown = await page
    .locator('#events tbody tr[data-event]')
    .evaluateAll((tr) => tr.map((x) => Number(x.dataset.event)));
  assert.deepEqual(shown, ids.slice(0, shown.length));
  assert.equal(await page.getByRole('button', { name: 'Show more' }).isVisible(), ids.length > 50);
  assert.doesNotMatch(
    await page.locator('#events').textContent(),
    /[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}/,
  );
  await context.close();
});

test('a person page shows each attempt in order with the questions answered wrongly, and no answers', async () => {
  const hr = await again('arulmozhi.hr');
  const raw = await hr.request('GET', '/training/api/report/person/meena.lab');
  assert.equal(raw.status, 200);
  const text = await raw.text();
  assert.doesNotMatch(text, /"options"|"answer"|"why"/);
  const { person, modules } = JSON.parse(text);
  assert.equal(person.username, 'meena.lab');
  assert.equal(person.neverSignedIn, false);
  assert.equal(person.assigned, videosOf('LAB').required.length);
  assert.equal(person.passed, 1);
  const lab = modules.find((m) => m.id === LAB);
  assert.equal(lab.history.length, 2);
  assert.ok(lab.history[0].startedAt <= lab.history[1].startedAt);
  assert.deepEqual([lab.history[0].score, lab.history[0].passed], [60, false]);
  assert.deepEqual([lab.history[1].score, lab.history[1].passed], [100, true]);
  assert.deepEqual(
    lab.history[0].questions
      .filter((q) => !q.correct)
      .map((q) => q.id)
      .sort(),
    [...firstAttempt.wrongIds].sort(),
  );
  assert.equal(
    lab.history[1].questions.every((q) => q.correct),
    true,
  );
  assert.deepEqual(Object.keys(lab.history[0].questions[0]).sort(), ['correct', 'id', 'objective', 'stem', 'step']);
  assert.equal(lab.firstScore, 60);
  assert.ok(lab.lastWatchedAt > 0);
  assert.equal((await hr.get('/training/api/report/person/nobody.op')).status, 404);
  assert.equal((await learner.get('/training/api/report/person/meena.lab')).status, 403);
  const forbiddenPage = await learner.request('GET', '/training/report/person/meena.lab');
  assert.equal(forbiddenPage.status, 403);

  const context = await browser.newContext();
  const page = await context.newPage();
  await signInPage(page, 'arulmozhi.hr', NEW_PASSWORD['arulmozhi.hr'], 'K. Arulmozhi');
  await page.getByRole('link', { name: 'Report' }).click();
  await page.locator('#people details').first().waitFor();
  await page.locator('#people a.who', { hasText: 'Meena' }).first().click();
  await page.waitForURL(`${base}/training/report/person/meena.lab`);
  const block = page.locator(`.module-block[data-module="${LAB}"]`);
  await block.waitFor();
  const attempts = block.locator('li.attempt');
  assert.equal(await attempts.count(), 2);
  assert.match(await attempts.nth(0).textContent(), /Attempt 1.*60% not passed/);
  assert.match(await attempts.nth(1).textContent(), /Attempt 2.*100% passed/);
  for (const id of firstAttempt.wrongIds) {
    const q = QUIZ[LAB].find((x) => x.id === id);
    const item = attempts.nth(0).locator(`li[data-question="${id}"]`);
    assert.ok((await item.textContent()).includes(q.stem));
    assert.match(await item.textContent(), new RegExp(`objective ${q.objective}`));
  }
  assert.equal(await attempts.nth(1).locator('li[data-question]').count(), 0);
  assert.equal(await page.getByRole('link', { name: '← Back to the report' }).count(), 1);
  assert.equal(await page.getByRole('button', { name: 'Print this page' }).count(), 1);
  assert.equal(await page.getByRole('heading', { name: 'Meena', exact: true }).count(), 1);
  await context.close();
});

test('a new account is "Never signed in" in the report until its first sign-in; the CSV ends with the new columns', async () => {
  const hr = await again('arulmozhi.hr');
  const before = (await hr.get('/training/api/report')).data.people.find((p) => p.username === 'arun.pharmacy');
  assert.equal(before.neverSignedIn, true);
  assert.equal(before.lastSignIn, null);
  assert.ok(before.createdAt > 0);
  assert.equal(before.status, 'Not started');

  const context = await browser.newContext();
  const page = await context.newPage();
  await signInPage(page, 'arulmozhi.hr', NEW_PASSWORD['arulmozhi.hr'], 'K. Arulmozhi');
  await page.getByRole('link', { name: 'Report' }).click();
  await page.locator('#people details').first().waitFor();
  await page.getByLabel('Status').selectOption('never');
  const names = () => page.locator('#people details').evaluateAll((d) => d.map((x) => x.dataset.user).sort());
  assert.deepEqual(await names(), ['arun.pharmacy', 'kavya.ot']);
  await page.locator('details[data-user="arun.pharmacy"]').getByText('Never signed in').waitFor();
  await page.getByLabel('Search by name or user name').fill('arun');
  assert.deepEqual(await names(), ['arun.pharmacy']);
  await context.close();

  const header = async () => {
    const csv = await hr.request('GET', '/training/api/report.csv?department=STORES');
    const [head, ...rows] = parseCsv((await csv.text()).replace(/^\uFEFF/, ''));
    return { head, row: Object.fromEntries(head.map((h, i) => [h, rows[0][i]])) };
  };
  const first = await header();
  assert.deepEqual(first.head.slice(-4), [
    'Last sign-in (IST)',
    'Account created (IST)',
    'Optional videos',
    'Optional videos passed',
  ]);
  assert.equal(first.head.length, 19);
  assert.deepEqual(first.head.slice(0, 3), ['Department', 'Name', 'User name']);
  assert.equal(first.row['Last sign-in (IST)'], '');
  assert.match(first.row['Account created (IST)'], dated);

  // The first sign-in (with the temporary password made through the list, which the CSV of passwords held).
  const { client: arun } = await signIn('arun.pharmacy', passwordOf.get('arun.pharmacy'));
  assert.equal((await arun.get('/training/api/me')).status, 403, 'it must still change the password');
  const after = (await hr.get('/training/api/report')).data.people.find((p) => p.username === 'arun.pharmacy');
  assert.equal(after.neverSignedIn, false);
  assert.ok(after.lastSignIn > 0);
  assert.match((await header()).row['Last sign-in (IST)'], dated);
});

test('HR adds 100 people in one request, a body of more than 16 KB, and all 100 accounts and events are made', async () => {
  const hr = await again('arulmozhi.hr');
  const before = (await staffPeople(hr)).length;
  const letters = (i) => String.fromCharCode(97 + Math.floor(i / 26)) + String.fromCharCode(97 + (i % 26));
  const people = Array.from({ length: 100 }, (_, i) => {
    const suffix = letters(i);
    const name = `Staff Member ${suffix[0].toUpperCase()}${suffix[1]} ${'Longname '.repeat(7)}`.trim();
    assert.ok(name.length <= 80 && name.length >= 70, name);
    return {
      name,
      department: 'OP',
      // Four people in five have four roles (long ones, to make the body large); the others the department's own.
      roles:
        i % 5 === 0
          ? undefined
          : ['CardiologyTechnician', 'DialysisTechnician', 'BiomedicalEngineer', 'BloodBankOfficer'],
    };
  });
  const size = JSON.stringify({ people }).length;
  assert.ok(size > 16 * 1024 && size < 64 * 1024, `the body is ${size} bytes`);
  const { status: code, data } = await hr.post(staffApi('/create'), { people });
  assert.equal(code, 200, JSON.stringify(data).slice(0, 300));
  assert.equal(data.created.length, 100);
  const usernames = data.created.map((c) => c.username);
  assert.equal(new Set(usernames).size, 100, 'one user name for each');
  assert.equal(new Set(data.created.map((c) => c.temporaryPassword)).size, 100, 'one password for each');
  for (const c of data.created) assert.match(c.temporaryPassword, PASSWORD_SHAPE);
  assert.deepEqual(data.created[0].roles, ['Nurse']);
  assert.equal(data.created[1].roles.length, 4);
  assert.equal((await staffPeople(hr)).length, before + 100);

  const signedInAs = await signIn(usernames[57], data.created[57].temporaryPassword);
  assert.equal(signedInAs.mustChange, true);

  const events = await hr.get(staffApi('/events?limit=100'));
  assert.equal(events.data.events.length, 100);
  assert.equal(
    events.data.events.every((e) => e.action === 'created' && e.actor === 'arulmozhi.hr'),
    true,
  );
  assert.deepEqual(events.data.events.map((e) => e.target).sort(), [...usernames].sort());
  assert.equal(events.data.more, true);
});
