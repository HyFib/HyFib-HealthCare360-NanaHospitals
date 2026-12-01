// What the portal's Worker (../worker.mjs) reads from Cloudflare, made from a computer's own disk, so that the same
// Worker runs under Node.js on a hospital's or HyFib's own machine (node/README.md):
//
//   DB      D1, as a SQLite file (node:sqlite): prepare(sql).bind(...).first() / all() / run(), and batch([...])
//   VIDEOS  R2, as a folder of <id>.mp4 files: head(key) and get(key, { range })
//   ASSETS  the static files, as a folder: fetch(request or URL)
//
// Only what the Worker uses is here; anything else throws, so a new use is noticed rather than half-working.

import { createReadStream } from 'node:fs';
import { readdir, readFile, stat } from 'node:fs/promises';
import { extname, join, normalize, sep } from 'node:path';
import { Readable } from 'node:stream';
import { DatabaseSync } from 'node:sqlite';

/** D1 accepts numbers, strings, null and blobs; node:sqlite has no booleans and no undefined. */
/** Rows as D1 gives them: plain objects (node:sqlite's have no prototype). */
const plain = (row) => (row ? { ...row } : row);
const plainAll = (rows) => rows.map(plain);

const value = (v) => (v === undefined ? null : typeof v === 'boolean' ? (v ? 1 : 0) : v);

class Statement {
  constructor(db, sql, params = []) {
    this.db = db;
    this.sql = sql;
    this.params = params;
  }

  bind(...params) {
    return new Statement(this.db, this.sql, params.map(value));
  }

  #prepared() {
    return this.db.prepare(this.sql);
  }

  async first(column) {
    const row = plain(this.#prepared().get(...this.params)) ?? null;
    if (column === undefined || row === null) return row;
    return row[column] ?? null;
  }

  async all() {
    return { results: plainAll(this.#prepared().all(...this.params)), success: true, meta: {} };
  }

  async run() {
    return this.runSync();
  }

  /** What D1 says for a run; a statement that returns rows (… RETURNING) is read in full, as D1 does. */
  runSync() {
    const s = this.#prepared();
    if (s.columns().length > 0)
      return { results: plainAll(s.all(...this.params)), success: true, meta: { changes: 0 } };
    const r = s.run(...this.params);
    return { results: [], success: true, meta: { changes: Number(r.changes), last_row_id: Number(r.lastInsertRowid) } };
  }
}

/**
 * Refuses a Node.js without node:sqlite's statement.columns() (before 22.16, and 23.0 to 23.10), on which every run()
 * would fail: said once, at the start, rather than at each request.
 */
function assertSqlite() {
  const probe = new DatabaseSync(':memory:');
  try {
    if (typeof probe.prepare('SELECT 1').columns !== 'function') {
      throw new Error(
        `Node.js ${process.versions.node} is too old for the training portal: it needs 22.16 or newer (node:sqlite's statement.columns()).`,
      );
    }
  } finally {
    probe.close();
  }
}

/** D1's API over one SQLite file. batch() runs its statements in one transaction, as D1 does. */
export class SqliteD1 {
  constructor(file) {
    assertSqlite();
    this.db = new DatabaseSync(file);
    this.db.exec('PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;');
  }

  prepare(sql) {
    return new Statement(this.db, sql);
  }

  async batch(statements) {
    this.db.exec('BEGIN');
    try {
      const results = statements.map((s) => s.runSync());
      this.db.exec('COMMIT');
      return results;
    } catch (error) {
      this.db.exec('ROLLBACK');
      throw error;
    }
  }

  async exec(sql) {
    this.db.exec(sql);
    return { count: 0, duration: 0 };
  }

  /**
   * A SQL file (the roster's users.sql) all or nothing: if a statement fails, none of the file stays, so it can be
   * put right and applied again. A file that opens its own transaction is run as it is.
   */
  async applyFile(sql) {
    if (/^\s*BEGIN\b/im.test(sql)) {
      this.db.exec(sql);
      return;
    }
    this.db.exec('BEGIN');
    try {
      this.db.exec(sql);
      this.db.exec('COMMIT');
    } catch (error) {
      this.db.exec('ROLLBACK');
      throw error;
    }
  }

  /**
   * The migrations of ../migrations not yet applied, in name order, each in its own transaction; recorded in
   * d1_migrations as Wrangler does, so a database moved to D1 later knows what it has.
   */
  async migrate(dir) {
    this.db.exec(
      'CREATE TABLE IF NOT EXISTS d1_migrations (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT UNIQUE, applied_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP)',
    );
    const done = new Set(
      this.db
        .prepare('SELECT name FROM d1_migrations')
        .all()
        .map((r) => r.name),
    );
    const applied = [];
    for (const name of (await readdir(dir)).filter((f) => f.endsWith('.sql')).sort()) {
      if (done.has(name)) continue;
      const sql = await readFile(join(dir, name), 'utf8');
      this.db.exec('BEGIN');
      try {
        this.db.exec(sql);
        this.db.prepare('INSERT INTO d1_migrations (name) VALUES (?)').run(name);
        this.db.exec('COMMIT');
      } catch (error) {
        this.db.exec('ROLLBACK');
        throw new Error(`Migration ${name} failed: ${error.message}`, { cause: error });
      }
      applied.push(name);
    }
    return applied;
  }

  close() {
    this.db.close();
  }
}

/** Inside `root`, or null: a key or path never reaches outside its folder. */
function inside(root, relative) {
  const full = normalize(join(root, relative));
  return full === root || full.startsWith(root.endsWith(sep) ? root : root + sep) ? full : null;
}

/** R2's head() and get() over a folder: the key `videos/<id>.mp4` is the file <id>.mp4 in it or up to two folders down. */
export class FolderR2 {
  constructor(root) {
    this.root = normalize(root);
    this.found = new Map();
  }

  /**
   * Where <id>.mp4 is: in the folder, or up to two folders down (training/out holds <id>/<id>.mp4; the video package
   * <wave>/<id>.mp4). Found once and remembered; looked for again when a file has gone or not been found yet.
   */
  async #locate(name) {
    const known = this.found.get(name);
    if (known && (await stat(known).catch(() => null))?.isFile()) return known;
    const walk = async (dir, depth) => {
      let entries;
      try {
        entries = await readdir(dir, { withFileTypes: true });
      } catch {
        return null;
      }
      const file = entries.find((e) => (e.isFile() || e.isSymbolicLink()) && e.name === name);
      if (file) return join(dir, file.name);
      if (depth === 0) return null;
      for (const e of entries
        .filter((d) => d.isDirectory() && !d.name.startsWith('.'))
        .sort((a, b) => (a.name < b.name ? -1 : 1))) {
        const hit = await walk(join(dir, e.name), depth - 1);
        if (hit) return hit;
      }
      return null;
    };
    const path = await walk(this.root, 2);
    if (path) this.found.set(name, path);
    return path;
  }

  async #file(key) {
    const m = /^videos\/([a-z0-9-]+\.mp4)$/.exec(key);
    if (!m) return null;
    const path = await this.#locate(m[1]);
    const s = path && (await stat(path).catch(() => null));
    if (!s?.isFile()) return null;
    return { path, size: s.size, httpEtag: `"${s.size.toString(16)}-${Math.trunc(s.mtimeMs).toString(16)}"` };
  }

  async head(key) {
    const f = await this.#file(key);
    return f && { key, size: f.size, httpEtag: f.httpEtag };
  }

  async get(key, options = {}) {
    const f = await this.#file(key);
    if (!f) return null;
    const range = options.range;
    const start = range?.offset ?? 0;
    const end = range?.length !== undefined ? start + range.length - 1 : f.size - 1;
    const body = Readable.toWeb(createReadStream(f.path, { start, end }));
    return { key, size: f.size, httpEtag: f.httpEtag, body };
  }
}

const TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.json': 'application/json',
  '.png': 'image/png',
  '.ico': 'image/x-icon',
};

/**
 * The static files, as Workers Static Assets serves them: `/training/static/<name>` is `<folder>/<name>`, and a page
 * asked for as `<name>.html` is redirected to `<name>` (the Worker follows that redirect itself).
 */
export class FolderAssets {
  constructor(root, prefix = '/training/static/') {
    this.root = normalize(root);
    this.prefix = prefix;
  }

  async fetch(input) {
    const url = new URL(typeof input === 'string' || input instanceof URL ? input : input.url);
    if (!url.pathname.startsWith(this.prefix)) return new Response('Not found', { status: 404 });
    let name = decodeURIComponent(url.pathname.slice(this.prefix.length));
    if (name.endsWith('.html')) {
      return new Response(null, { status: 307, headers: { Location: this.prefix + name.slice(0, -5) } });
    }
    let path = inside(this.root, name);
    if (path && !extname(name)) path = inside(this.root, `${name}.html`);
    if (!path) return new Response('Not found', { status: 404 });
    try {
      const body = await readFile(path);
      return new Response(body, {
        status: 200,
        headers: {
          'Content-Type': TYPES[extname(path)] ?? 'application/octet-stream',
          'Cache-Control': 'public, max-age=300',
        },
      });
    } catch {
      return new Response('Not found', { status: 404 });
    }
  }
}
