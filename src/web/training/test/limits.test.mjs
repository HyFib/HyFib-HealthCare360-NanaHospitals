// Sign-in limits, the password change under a lock, temporary passwords' expiry and requests that race (the code review
// of 2026-12-02, T-1 to T-4), run on the Worker itself with an in-memory SQLite in place of D1 (harness.mjs).
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { before, describe, test } from 'node:test';
import { hashPassword } from '../lib/crypto.mjs';
import worker, { addressKey, LIMITS, maskAddress, TEMPORARY_PASSWORD_MS } from '../worker.mjs';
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

async function send(method, path, { body, cookie, device, ip = '203.0.113.1' } = {}) {
  const headers = { 'CF-Connecting-IP': ip };
  const cookies = [cookie && `hc360t=${cookie}`, device && `hc360d=${device}`].filter(Boolean);
  if (cookies.length) headers.Cookie = cookies.join('; ');
  const init = { method, headers };
  if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    init.body = JSON.stringify(body);
  }
  const response = await worker.fetch(new Request(`https://hc360.test/training/api${path}`, init), env);
  const set = response.headers.getSetCookie().join('\n');
  return {
    status: response.status,
    data: await response.json(),
    cookie: /hc360t=([^;]*)/.exec(set)?.[1],
    device: /hc360d=([^;]*)/.exec(set)?.[1],
  };
}
const signIn = (username, password, ip, device) => send('POST', '/login', { body: { username, password }, ip, device });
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

  test('wrong passwords from many addresses lock the account everywhere, but not on a browser it signed in on', async () => {
    addUser('spread.lab');
    const { device } = await signIn('spread.lab', PASSWORD, '203.0.113.61');
    assert.ok(device, 'a known-device cookie at sign-in');
    for (let i = 0; i < LIMITS.account; i++) await signIn('spread.lab', 'wrong guess', `192.0.2.${i + 1}`);
    assert.equal((await signIn('spread.lab', PASSWORD, '203.0.113.60')).status, 401, 'a new browser');
    assert.equal((await signIn('spread.lab', PASSWORD, '203.0.113.60', device)).status, 200, 'the known one');
    assert.equal(
      (await signIn('pair.lab', PASSWORD, '203.0.113.60', device)).status,
      200,
      'a cookie of another account is not',
    );
  });

  test('wrong passwords from one address to many user names slow it down, and the right password still signs in', async () => {
    addUser('sprayed.lab');
    for (let i = 0; i < LIMITS.address; i++) await signIn(`nobody${i}.lab`, 'Password@2026', '198.51.100.99');
    assert.equal(failures('username = ?', 'nobody0.lab'), 1, 'user names that no account has are counted too');
    // Within the throttle after the last checked wrong password: wait, unchecked.
    const early = await signIn('sprayed.lab', PASSWORD, '198.51.100.99');
    assert.equal(early.status, 429);
    assert.equal(early.data.error, 'too_many_attempts');
    sqlite.prepare('UPDATE sign_in_failures SET at = at - ? WHERE ip = ?').run(LIMITS.throttleMs, '198.51.100.99');
    assert.equal(
      (await signIn('sprayed.lab', PASSWORD, '198.51.100.99')).status,
      200,
      'then the right password signs in',
    );
    assert.equal((await signIn('sprayed.lab', PASSWORD, '203.0.113.70')).status, 200, 'and other addresses never wait');
  });

  test('wrong passwords from many addresses never keep out the right password from another', async () => {
    addUser('quiet.lab');
    const insert = sqlite.prepare('INSERT INTO sign_in_failures (at, username, ip) VALUES (?, ?, ?)');
    for (let a = 0; a < 20; a++)
      for (let i = 0; i < LIMITS.address; i++) insert.run(Date.now() - 1000, `x${a}.${i}`, `10.9.0.${a}`);
    assert.equal((await signIn('quiet.lab', PASSWORD, '203.0.113.80')).status, 200);
  });

  test('an IPv6 address counts by its /64, which one computer may have all of', async () => {
    assert.equal(addressKey('2001:db8:1:2::a'), '2001:db8:1:2::/64');
    assert.equal(addressKey('2001:0db8:0001:0002:ffff:1:2:3'), '2001:db8:1:2::/64');
    assert.equal(addressKey('::ffff:198.51.100.4'), '198.51.100.4');
    assert.equal(addressKey('198.51.100.4'), '198.51.100.4');
    assert.equal(addressKey(null), 'unknown');
    addUser('v6.lab');
    for (let i = 0; i < LIMITS.pair; i++) await signIn('v6.lab', 'wrong guess', `2001:db8:1:2::${i + 1}`);
    assert.equal((await signIn('v6.lab', PASSWORD, '2001:db8:1:2:abcd::9')).status, 401, 'another address of the /64');
    assert.equal((await signIn('v6.lab', PASSWORD, '2001:db8:1:3::1')).status, 200, 'another /64');
  });

  test('wrong passwords sent at once: no more are checked than the limit', async () => {
    addUser('burst.lab');
    const tries = await Promise.all(
      Array.from({ length: 20 }, () => signIn('burst.lab', 'wrong guess', '198.51.100.120')),
    );
    assert.ok(tries.every((t) => t.status === 401));
    assert.equal(failures('username = ?', 'burst.lab'), LIMITS.pair, 'the others were refused unchecked');
    assert.equal((await signIn('burst.lab', PASSWORD, '198.51.100.120')).status, 401, 'and the address is locked out');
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

describe('browsers known to an account', () => {
  const known = (username) =>
    sqlite.prepare('SELECT COUNT(*) AS n FROM known_devices WHERE username = ?').get(username).n;

  test('a password change keeps only its own browser; a reset and a deactivation forget them all', async () => {
    addUser('devices.lab');
    addUser('devices.hr', { manage: 1 });
    const here = await signIn('devices.lab', PASSWORD, '203.0.113.140');
    await signIn('devices.lab', PASSWORD, '203.0.113.141');
    assert.equal(known('devices.lab'), 2);
    const changed = await send('POST', '/change-password', {
      body: { currentPassword: PASSWORD, newPassword: 'Harbour lamp 63 violet' },
      cookie: here.cookie,
      device: here.device,
      ip: '203.0.113.140',
    });
    assert.equal(changed.status, 200, JSON.stringify(changed.data));
    assert.equal(known('devices.lab'), 1, 'only the browser the change was made in');
    const again = await signIn('devices.lab', 'Harbour lamp 63 violet', '203.0.113.140', here.device);
    assert.equal(again.status, 200);

    const hr = (await signIn('devices.hr', PASSWORD, '203.0.113.142')).cookie;
    const reset = await send('POST', '/staff/reset-password', { body: { username: 'devices.lab' }, cookie: hr });
    assert.equal(reset.status, 200);
    assert.equal(known('devices.lab'), 0, 'a reset forgets every browser');
    await signIn('devices.lab', reset.data.temporaryPassword, '203.0.113.140');
    assert.equal(known('devices.lab'), 1);
    assert.equal(
      (await send('POST', '/staff/deactivate', { body: { username: 'devices.lab' }, cookie: hr })).status,
      200,
    );
    assert.equal(known('devices.lab'), 0, 'and so does a deactivation');
  });

  test('the address logged is masked', () => {
    assert.equal(maskAddress('198.51.100.27'), '198.51.100.x');
    assert.equal(maskAddress('2001:db8:1:2:aaaa:bbbb:cccc:dddd'), '2001:db8:1:2::/64');
    assert.equal(maskAddress(null), '(none)');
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
    assert.equal(accepted, 1, `${accepted} posts of 60 seconds accepted: the first, and not the second`);
    const { s } = sqlite.prepare('SELECT COALESCE(SUM(to_s - from_s), 0) AS s FROM views WHERE user_id = ?').get(id);
    assert.ok(s <= 65, `${s} seconds kept`);
    const watched = sqlite.prepare('SELECT watched_seconds AS w FROM progress WHERE user_id = ?').get(id)?.w ?? 0;
    assert.equal(watched, s);
  });
});
