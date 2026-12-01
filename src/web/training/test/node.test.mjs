// The portal under Node.js (node/): D1, R2 and the static files as the Worker uses them, made from a SQLite file and
// folders; and the server answering as the Worker does on Cloudflare.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, describe, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { FolderAssets, FolderR2, SqliteD1 } from '../node/bindings.mjs';

const work = mkdtempSync(join(tmpdir(), 'hc360-node-'));
after(() => rmSync(work, { recursive: true, force: true }));
const text = (stream) => new Response(stream).text();

describe('D1 over SQLite', () => {
  const db = new SqliteD1(join(work, 'd1.sqlite'));
  after(() => db.close());

  test('the migrations once, recorded as Wrangler records them', async () => {
    const dir = join(work, 'migrations');
    mkdirSync(dir);
    writeFileSync(join(dir, '0001_a.sql'), 'CREATE TABLE t (id INTEGER PRIMARY KEY, name TEXT UNIQUE, flag INTEGER);');
    assert.deepEqual(await db.migrate(dir), ['0001_a.sql']);
    assert.deepEqual(await db.migrate(dir), []);
    assert.equal((await db.prepare('SELECT count(*) AS n FROM d1_migrations').first()).n, 1);
  });

  test('bind, first, all and run as D1 answers them; booleans and undefined as D1 stores them', async () => {
    const insert = await db.prepare('INSERT INTO t (name, flag) VALUES (?, ?)').bind('a', true).run();
    assert.equal(insert.meta.changes, 1);
    await db.prepare('INSERT INTO t (name, flag) VALUES (?, ?)').bind('b', undefined).run();
    assert.deepEqual(await db.prepare('SELECT name, flag FROM t WHERE name = ?').bind('a').first(), {
      name: 'a',
      flag: 1,
    });
    assert.equal(await db.prepare('SELECT flag FROM t WHERE name = ?').bind('b').first('flag'), null);
    assert.equal(await db.prepare('SELECT * FROM t WHERE name = ?').bind('none').first(), null);
    assert.deepEqual((await db.prepare('SELECT name FROM t ORDER BY name').all()).results, [
      { name: 'a' },
      { name: 'b' },
    ]);
    const returning = await db.prepare('UPDATE t SET flag = 2 WHERE name = ? RETURNING id').bind('a').run();
    assert.equal(returning.results.length, 1);
  });

  test('a batch is all or nothing', async () => {
    const results = await db.batch([
      db.prepare('INSERT INTO t (name) VALUES (?)').bind('c'),
      db.prepare('SELECT count(*) AS n FROM t'),
    ]);
    assert.equal(results[0].meta.changes, 1);
    assert.equal(results[1].results[0].n, 3);
    await assert.rejects(
      db.batch([
        db.prepare('INSERT INTO t (name) VALUES (?)').bind('d'),
        db.prepare('INSERT INTO t (name) VALUES (?)').bind('a'),
      ]),
      /UNIQUE/,
    );
    assert.equal(await db.prepare('SELECT count(*) AS n FROM t WHERE name = ?').bind('d').first('n'), 0);
  });

  test('a SQL file applies all or nothing (the roster), so a failed one can be put right and applied again', async () => {
    const count = async () => (await db.prepare('SELECT count(*) AS n FROM t').first()).n;
    const before = await count();
    const failing = "INSERT INTO t (name) VALUES ('e');\nINSERT INTO t (name) VALUES ('a');\n";
    await assert.rejects(db.applyFile(failing), /UNIQUE/);
    assert.equal(await count(), before, 'nothing of the failed file stays');
    await db.applyFile("INSERT INTO t (name) VALUES ('e');\nINSERT INTO t (name) VALUES ('f');\n");
    assert.equal(await count(), before + 2);
  });
});

describe('R2 and the static files over folders', () => {
  const videos = join(work, 'videos');
  mkdirSync(join(videos, 'b-video'), { recursive: true });
  mkdirSync(join(videos, '3 Doctors'), { recursive: true });
  writeFileSync(join(videos, '3 Doctors', 'c-video.mp4'), 'xyz');
  writeFileSync(join(videos, 'a-video.mp4'), '0123456789');
  writeFileSync(join(videos, 'b-video', 'b-video.mp4'), 'abcdef');
  const r2 = new FolderR2(videos);

  test('head and get, whole and by range, flat, in a folder of its own or in a wave’s folder', async () => {
    assert.equal((await r2.head('videos/a-video.mp4')).size, 10);
    assert.equal(await text((await r2.get('videos/a-video.mp4', { range: { offset: 2, length: 3 } })).body), '234');
    assert.equal(await text((await r2.get('videos/b-video.mp4')).body), 'abcdef');
    assert.equal(await text((await r2.get('videos/c-video.mp4')).body), 'xyz', 'as the video package holds it');
    assert.equal(await r2.head('videos/missing.mp4'), null);
  });

  test('a key never reaches outside the folder', async () => {
    for (const key of [
      'videos/../a-video.mp4',
      '../videos/a-video.mp4',
      'videos/a-video.mp4/../../x.mp4',
      'other/a-video.mp4',
    ])
      assert.equal(await r2.head(key), null, key);
  });

  test('pages without .html, .html redirected, nothing outside the folder', async () => {
    const ui = join(work, 'ui');
    mkdirSync(ui);
    writeFileSync(join(ui, 'home.html'), '<p>home</p>');
    writeFileSync(join(ui, 'app.css'), 'p{}');
    const assets = new FolderAssets(ui);
    const base = 'https://hc360.hyfib.com/training/static/';
    assert.equal(await (await assets.fetch(`${base}home`)).text(), '<p>home</p>');
    assert.equal((await assets.fetch(`${base}app.css`)).headers.get('Content-Type'), 'text/css; charset=utf-8');
    const redirect = await assets.fetch(new URL(`${base}home.html`));
    assert.deepEqual([redirect.status, redirect.headers.get('Location')], [307, '/training/static/home']);
    assert.equal((await assets.fetch(`${base}..%2F..%2Fsecret`)).status, 404);
    assert.equal((await assets.fetch('https://hc360.hyfib.com/elsewhere')).status, 404);
  });
});

describe('the server', () => {
  test('--migrate brings a new database up to date and stops', async () => {
    const data = join(work, 'migrate');
    const server = spawn(
      process.execPath,
      [fileURLToPath(new URL('../node/server.mjs', import.meta.url)), '--migrate'],
      {
        env: { ...process.env, HC360_TRAINING_DATA: data },
        stdio: ['ignore', 'pipe', 'pipe'],
      },
    );
    let out = '';
    server.stdout.on('data', (d) => (out += d));
    const code = await new Promise((resolve) => server.on('exit', resolve));
    assert.equal(code, 0);
    assert.match(out, /up to date/);
    const db = new SqliteD1(join(data, 'training.sqlite'));
    try {
      assert.ok((await db.prepare('SELECT count(*) AS n FROM d1_migrations').first('n')) >= 2);
      assert.equal(await db.prepare('SELECT count(*) AS n FROM users').first('n'), 0);
    } finally {
      db.close();
    }
  });

  test('serves /training as the Worker does, on the public address, and nothing else', async () => {
    const port = 8700 + Math.floor(Math.random() * 90);
    const server = spawn(process.execPath, [fileURLToPath(new URL('../node/server.mjs', import.meta.url))], {
      env: { ...process.env, HC360_TRAINING_DATA: join(work, 'data'), HC360_TRAINING_PORT: String(port) },
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    try {
      await new Promise((resolve, reject) => {
        server.stdout.on('data', (d) => d.includes('Training portal') && resolve());
        server.on('exit', (code) => reject(new Error(`server exited ${code}`)));
      });
      const base = `http://127.0.0.1:${port}`;
      assert.equal((await fetch(`${base}/training`)).status, 200);
      assert.equal((await fetch(`${base}/training/api/me`)).status, 401);
      assert.equal((await fetch(`${base}/`)).status, 404);
      const crossSite = await fetch(`${base}/training/api/login`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Origin: 'https://elsewhere.example' },
        body: '{}',
      });
      assert.equal(crossSite.status, 403, 'a form from another site');
      assert.equal(
        (await crossSite.json()).message,
        'Open the portal at https://hc360.hyfib.com/training to sign in.',
        'which says where to sign in, the public address',
      );
      const sameSite = await fetch(`${base}/training/api/login`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', Origin: 'https://hc360.hyfib.com' },
        body: JSON.stringify({ username: 'nobody', password: 'wrong password' }),
      });
      assert.equal(sameSite.status, 401, 'the public address is the one the Worker checks');
    } finally {
      server.kill();
    }
  });
});
