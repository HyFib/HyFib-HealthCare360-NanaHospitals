// End-to-end test of the training portal (README.md, "Tests"): the Worker under `wrangler dev`, with a local D1 and a
// local R2 in a temporary folder (wrangler.local.jsonc), the migrations, accounts made by scripts/roster.mjs from a
// small roster, and two real videos from training/out uploaded by scripts/upload-videos.sh. Chromium (Playwright)
// signs in, changes the password, takes the quiz and reads the report; the API does the rest. Headless Chromium may not
// play H.264, so the test posts what was "watched" to the API itself, no faster than the portal allows (double speed):
// the run takes about four minutes.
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
const CSP = "default-src 'self'; media-src 'self'; frame-ancestors 'none'";

/** The learner's own video (LAB is LabTechnician), and one no department of the roster has. */
const LAB = 'w4-lab-technician';
const OTHER = 'w4-radiographer';
const video = (id) => join(ROOT, 'training/out', id, `${id}.mp4`);
const ROSTER =
  'sno,name,department,date,list\n1,Ranjani,OP,2026-11-20,A\n2,Ranjani,OT,2026-11-20,A\n3,K. Tamilselvan,HR,2026-11-20,A\n4,Meena,LAB,2026-11-20,A\n';
const NEW_PASSWORD = {
  'meena.lab': 'Blue river tea 2026',
  'tamilselvan.hr': 'Green hills 4 report',
  'training.admin': 'Admin desk 77 lamp',
};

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

// What the learner watched, posted as the player does, as fast as the portal accepts: at most twice the wall-clock
// time since the previous post (or since signing in), which the test measures on its own clock, after each answer, so
// that it never claims more than the server allows.
let lastMark = 0;
async function watch(client, from, to, { pace = 1.95 } = {}) {
  let at = from;
  while (at < to - 1e-6) {
    await sleep(4000);
    const length = Math.min(to - at, ((Date.now() - lastMark) / 1000) * pace);
    const { status: code, data } = await client.post('/training/api/progress', {
      module: LAB,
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
    for (const id of [LAB, OTHER]) assert.ok(existsSync(video(id)), `${video(id)} is missing: make the video first`);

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

    // The local D1 (the migrations, then users.sql) and the local R2 (two real videos).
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
    for (const id of [LAB, OTHER]) symlinkSync(video(id), join(work, 'videos', `${id}.mp4`));
    const uploaded = run('bash', [
      join(PORTAL, 'scripts/upload-videos.sh'),
      join(work, 'videos'),
      '--local',
      '--persist-to',
      state,
      '--config',
      CONFIG,
    ]);
    assert.match(uploaded, /2 of 35 videos uploaded/);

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
  assert.deepEqual(await cards.evaluateAll((li) => li.map((x) => x.dataset.module)), [
    '00-getting-started',
    '01-everyday-tools',
    '02-find-patient',
    LAB,
  ]);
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
    ['00-getting-started', '01-everyday-tools', '02-find-patient', LAB],
  );
  assert.deepEqual(me.data.overall, { assigned: 4, passed: 0, averageBest: null });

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
  const wrong = await new Client().post('/training/api/login', { username: 'ranjani.ot', password: 'not-it-at-all' });
  const message = wrong.data.message;
  assert.equal(wrong.status, 401);
  for (let i = 0; i < 4; i++) {
    assert.equal(
      (await new Client().post('/training/api/login', { username: 'ranjani.ot', password: 'not-it-at-all' })).status,
      401,
    );
  }
  const locked = await new Client().post('/training/api/login', {
    username: 'ranjani.ot',
    password: credentials['ranjani.ot'].temporary_password,
  });
  assert.equal(locked.status, 401, 'the right password, while locked');
  assert.equal(locked.data.message, message);
  const nobody = await new Client().post('/training/api/login', { username: 'nobody.op', password: 'not-it-at-all' });
  assert.equal(nobody.data.message, message);
});

test('the administrator resets a password (shown once, sessions revoked) and deactivates an account', async () => {
  const admin = await signedIn('training.admin');
  const { client: ranjani } = await signIn('ranjani.op');
  assert.equal((await ranjani.get('/training/api/me')).status, 403, 'password_change_required');

  const reset = await admin.post('/training/api/admin/reset-password', { username: 'ranjani.op' });
  assert.equal(reset.status, 200);
  assert.match(reset.data.temporaryPassword, /^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/);
  assert.equal((await ranjani.get('/training/api/me')).status, 401, 'the old session is revoked');
  assert.equal(
    (
      await new Client().post('/training/api/login', {
        username: 'ranjani.op',
        password: credentials['ranjani.op'].temporary_password,
      })
    ).status,
    401,
  );
  const again = await signIn('ranjani.op', reset.data.temporaryPassword);
  assert.equal(again.mustChange, true);

  assert.equal((await admin.post('/training/api/admin/deactivate', { username: 'ranjani.op' })).status, 200);
  assert.equal((await again.client.get('/training/api/me')).status, 401);
  assert.equal(
    (await new Client().post('/training/api/login', { username: 'ranjani.op', password: reset.data.temporaryPassword }))
      .status,
    401,
  );
  assert.equal((await admin.post('/training/api/admin/activate', { username: 'ranjani.op' })).status, 200);
  await signIn('ranjani.op', reset.data.temporaryPassword);
  assert.equal((await admin.post('/training/api/admin/deactivate', { username: 'training.admin' })).status, 409);
  assert.equal((await learner.post('/training/api/admin/reset-password', { username: 'ranjani.op' })).status, 403);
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
  const hr = await signedIn('tamilselvan.hr');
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
  assert.equal(meena.assigned, 4);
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
    ['meena.lab', 'ranjani.op', 'ranjani.ot', 'tamilselvan.hr'],
    'the administrator, with no modules, is not a learner',
  );
  const department = (d) => data.departments.find((x) => x.department === d);
  assert.deepEqual(department('LAB'), {
    department: 'LAB',
    people: 1,
    completed: 0,
    inProgress: 1,
    notStarted: 0,
    modulesAssigned: 4,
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
  assert.equal(rows.length, 4);
  const row = Object.fromEntries(header.map((h, i) => [h, rows.find((r) => r.includes(LAB))[i]]));
  assert.equal(row['User name'], 'meena.lab');
  assert.equal(row['Best score %'], '100');
  assert.equal(row['First attempt score %'], '60');
  assert.equal(row.Attempts, '2');
  assert.equal(row.Passed, 'Yes');
  assert.match(row['Passed on (IST)'], /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$/);
  const all = parseCsv(await (await hr.request('GET', '/training/api/report.csv')).text());
  assert.equal(all.length - 1, 4 + 5 + 3 + 4, 'LAB 4, OT 5, HR 3 and OP 4 modules');

  // The report page, with the department filter.
  const page = await browser.newPage();
  await signInPage(page, 'tamilselvan.hr', NEW_PASSWORD['tamilselvan.hr'], 'K. Tamilselvan');
  await page.getByRole('link', { name: 'Report' }).click();
  await page.waitForURL(`${base}/training/report`);
  await page.locator('#departments tbody tr').first().waitFor();
  assert.equal(await page.locator('#people details').count(), 4);
  await page.getByLabel('Department').selectOption('LAB');
  assert.equal(await page.locator('#people details').count(), 1);
  const person = page.locator('details[data-user="meena.lab"]');
  await person.getByText('In progress').waitFor();
  await person.locator('summary').click();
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
