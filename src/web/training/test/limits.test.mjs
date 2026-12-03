// Sign-in limits, the password change under a lock, temporary passwords' expiry and requests that race (the code review
// of 2026-12-02, T-1 to T-4), run on the Worker itself with an in-memory SQLite in place of D1 (harness.mjs).
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { before, describe, test } from 'node:test';
import { hashPassword } from '../lib/crypto.mjs';
import worker, { LIMITS, TEMPORARY_PASSWORD_MS } from '../worker.mjs';
import { makeEnv } from './harness.mjs';

const ROLES = JSON.parse(readFileSync(new URL('../content/roles.json', import.meta.url), 'utf8'));
const MODULES = new Map(
  JSON.parse(readFileSync(new URL('../content/modules.json', import.meta.url), 'utf8')).map((m) => [m.id, m]),
);
const OWN = ROLES.LabTechnician.required.find((id) => MODULES.get(id).role === 'LabTechnician');
const PASSWORD = 'Copper kettle 42 morning';
const HOUR = 3_600_000;

const { sqlite, env } = makeEnv();
let hash;

function addUser(username, { must = 0, expires = null, report = 0, manage = 0 } = {}) {
  sqlite
    .prepare(
      `INSERT INTO users (username, name, department, roles, can_report, can_manage, password_hash, must_change, password_expires_at, active, created_at)
       VALUES (?, ?, 'LAB', '["LabTechnician"]', ?, ?, ?, ?, ?, 1, ?)`,
    )
    .run(username, username.toUpperCase(), report, manage, hash, must, expires, Date.now() - 5 * HOUR);
}

async function send(method, path, { body, cookie, ip = '203.0.113.1' } = {}) {
  const headers = { 'CF-Connecting-IP': ip };
  if (cookie) headers.Cookie = `hc360t=${cookie}`;
  const init = { method, headers };
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(body);
  }
  const response = await worker.fetch(new Request(`https://hc360.test/training/api${path}`, init), env);
  const cookieSet = /hc360t=([^;]*)/.exec(response.headers.get('Set-Cookie') ?? '')?.[1];
  return { status: response.status, data: await response.json(), cookie: cookieSet };
}
const signIn = (username, password, ip) => send('POST', '/login', { body: { username, password }, ip });
const failures = (where = '1 = 1', ...params) =>
  sqlite.prepare(`SELECT COUNT(*) AS n FROM sign_in_failures WHERE ${where}`).get(...params).n;

before(async () => {
  hash = await hashPassword(PASSWORD);
});

describe('sign-in limits beyond the one account (T-1)', () => {
  test('5 wrong passwords lock the account for that address only: the person signs in from another', async () => {
    addUser('pair.lab');
    for (let i = 0; i < LIMITS.pair; i++)
      assert.equal((await signIn('pair.lab', 'wrong guess', '198.51.100.7')).status, 401);
    const locked = await signIn('pair.lab', PASSWORD, '198.51.100.7');
    assert.equal(locked.status, 401, 'the right password, from the address that guessed');
    assert.equal(locked.data.error, 'sign_in_failed');
    assert.equal(failures('username = ?', 'pair.lab'), LIMITS.pair, 'tries while locked are not counted again');
    const elsewhere = await signIn('pair.lab', PASSWORD, '203.0.113.50');
    assert.equal(elsewhere.status, 200, 'the person, from the hospital');
  });

  test('wrong passwords from many addresses lock the account everywhere', async () => {
    addUser('spread.lab');
    for (let i = 0; i < LIMITS.account; i++) await signIn('spread.lab', 'wrong guess', `192.0.2.${i + 1}`);
    assert.equal((await signIn('spread.lab', PASSWORD, '203.0.113.60')).status, 401);
  });

  test('one address guessing at many user names is made to wait, the right password too', async () => {
    addUser('sprayed.lab');
    for (let i = 0; i < LIMITS.address; i++) await signIn(`nobody${i}.lab`, 'Password@2026', '198.51.100.99');
    const refused = await signIn('sprayed.lab', PASSWORD, '198.51.100.99');
    assert.equal(refused.status, 429);
    assert.equal(refused.data.error, 'too_many_attempts');
    assert.equal(failures('username = ?', 'nobody0.lab'), 1, 'user names that no account has are counted too');
    assert.equal((await signIn('sprayed.lab', PASSWORD, '203.0.113.70')).status, 200, 'other addresses are not');
  });

  test('wrong passwords from everywhere together make every sign-in wait', async () => {
    addUser('quiet.lab');
    const insert = sqlite.prepare('INSERT INTO sign_in_failures (at, username, ip) VALUES (?, ?, ?)');
    for (let i = 0; i < LIMITS.everyone; i++) insert.run(Date.now() - 1000, `x${i}`, `10.0.${i >> 8}.${i & 255}`);
    assert.equal((await signIn('quiet.lab', PASSWORD, '203.0.113.80')).status, 429);
    sqlite
      .prepare('UPDATE sign_in_failures SET at = ? WHERE username LIKE ?')
      .run(Date.now() - LIMITS.windowMs - 1, 'x%');
    assert.equal((await signIn('quiet.lab', PASSWORD, '203.0.113.80')).status, 200, '15 minutes later');
  });

  test('a new password that people often choose is refused', async () => {
    addUser('weak.lab');
    const { cookie } = await signIn('weak.lab', PASSWORD, '203.0.113.90');
    for (const weak of ['Password@2026', 'P@ssw0rd123', '1234567890', 'Nana#Hospital1', 'Training2026!']) {
      const r = await send('POST', '/change-password', {
        body: { currentPassword: PASSWORD, newPassword: weak },
        cookie,
        ip: '203.0.113.90',
      });
      assert.equal(r.status, 400, weak);
      assert.equal(r.data.error, 'weak_password', weak);
    }
  });
});

describe('the password change under a lock (T-2)', () => {
  test('a held session cannot try passwords while the account is locked', async () => {
    addUser('held.lab');
    const { cookie } = await signIn('held.lab', PASSWORD, '203.0.113.100');
    const change = (currentPassword, ip = '203.0.113.100') =>
      send('POST', '/change-password', { body: { currentPassword, newPassword: 'Tea garden 9 lantern' }, cookie, ip });
    for (let i = 0; i < LIMITS.pair; i++) assert.equal((await change('not it')).status, 400);
    const locked = await change(PASSWORD);
    assert.equal(locked.status, 403, 'the right password is not even checked');
    assert.equal(locked.data.error, 'locked');
    assert.equal(failures('username = ?', 'held.lab'), LIMITS.pair);
    // A lock the account has (from wrong passwords everywhere) holds at every address.
    sqlite.prepare('UPDATE users SET locked_until = ? WHERE username = ?').run(Date.now() + HOUR, 'held.lab');
    assert.equal((await change(PASSWORD, '203.0.113.101')).status, 403);
  });
});

describe('temporary passwords expire (T-4)', () => {
  test('HR’s new account and reset give a password that signs in for 72 hours', async () => {
    addUser('hr.manager', { manage: 1 });
    const hr = (await signIn('hr.manager', PASSWORD, '203.0.113.110')).cookie;
    const made = await send('POST', '/staff/create', {
      body: { people: [{ name: 'Revathi', department: 'LAB' }] },
      cookie: hr,
      ip: '203.0.113.110',
    });
    assert.equal(made.status, 200, JSON.stringify(made.data));
    const { username, temporaryPassword } = made.data.created[0];
    const row = () => sqlite.prepare('SELECT password_expires_at AS e FROM users WHERE username = ?').get(username);
    assert.ok(Math.abs(row().e - (Date.now() + TEMPORARY_PASSWORD_MS)) < 60_000);

    sqlite.prepare('UPDATE users SET password_expires_at = ? WHERE username = ?').run(Date.now() - 1, username);
    const expired = await signIn(username, temporaryPassword, '203.0.113.111');
    assert.equal(expired.status, 401);
    assert.equal(expired.data.error, 'password_expired');
    assert.equal(expired.cookie, undefined, 'no session');

    const reset = await send('POST', '/staff/reset-password', { body: { username }, cookie: hr, ip: '203.0.113.110' });
    assert.equal(reset.status, 200);
    assert.ok(row().e > Date.now());
    const fresh = await signIn(username, reset.data.temporaryPassword, '203.0.113.111');
    assert.equal(fresh.status, 200);
    const chosen = await send('POST', '/change-password', {
      body: { currentPassword: reset.data.temporaryPassword, newPassword: 'Mango shade 31 bicycle' },
      cookie: fresh.cookie,
      ip: '203.0.113.111',
    });
    assert.equal(chosen.status, 200, JSON.stringify(chosen.data));
    assert.equal(row().e, null, 'a password the person chose does not expire');
  });
});

describe('requests that race (T-3)', () => {
  test('two quiz starts at once make one attempt', async () => {
    addUser('twice.lab');
    const id = sqlite.prepare('SELECT id FROM users WHERE username = ?').get('twice.lab').id;
    const seconds = MODULES.get(OWN).seconds;
    sqlite
      .prepare('INSERT INTO progress (user_id, module, watched_seconds, duration, updated_at) VALUES (?, ?, ?, ?, ?)')
      .run(id, OWN, seconds, seconds, Date.now());
    const { cookie } = await signIn('twice.lab', PASSWORD, '203.0.113.120');
    const [a, b] = await Promise.all([1, 2].map(() => send('GET', `/quiz/${OWN}/start`, { cookie })));
    assert.equal(a.status, 200);
    assert.equal(b.status, 200);
    assert.equal(a.data.attemptId, b.data.attemptId, 'the same attempt, with the same questions');
    assert.deepEqual(a.data.questions, b.data.questions);
    const open = sqlite
      .prepare('SELECT COUNT(*) AS n FROM attempts WHERE user_id = ? AND module = ? AND submitted_at IS NULL')
      .get(id, OWN).n;
    assert.equal(open, 1);
  });

  test('two progress posts at once cannot together claim more than the rule allows', async () => {
    addUser('fast.lab');
    const { cookie } = await signIn('fast.lab', PASSWORD, '203.0.113.130');
    const id = sqlite.prepare('SELECT id FROM users WHERE username = ?').get('fast.lab').id;
    // Signed in 30 seconds ago: the rule allows 2 x 30 + 5 = 65 seconds of video, and each post claims 60.
    sqlite.prepare('UPDATE sessions SET created_at = ? WHERE user_id = ?').run(Date.now() - 30_000, id);
    const posts = await Promise.all(
      [
        [0, 60],
        [60, 120],
      ].map((range) => send('POST', '/progress', { body: { module: OWN, ranges: [range] }, cookie })),
    );
    const accepted = posts.filter((p) => p.status === 200).length;
    assert.ok(accepted <= 1, `${accepted} posts of 60 seconds accepted`);
    const { s } = sqlite.prepare('SELECT COALESCE(SUM(to_s - from_s), 0) AS s FROM views WHERE user_id = ?').get(id);
    assert.ok(s <= 65, `${s} seconds kept`);
    const watched = sqlite.prepare('SELECT watched_seconds AS w FROM progress WHERE user_id = ?').get(id)?.w ?? 0;
    assert.equal(watched, s);
  });
});
