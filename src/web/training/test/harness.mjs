// The Worker (worker.mjs) as the tests run it: an in-memory SQLite (node:sqlite) standing in for D1, with the real
// migrations and each call taking a turn of the event loop (so that requests sent at once interleave, as on D1), a
// few bytes standing in for R2, and the pages of ui/ as their own address. worker.test.mjs and
// limits.test.mjs each make their own.
import { readdirSync, readFileSync } from 'node:fs';
import { DatabaseSync } from 'node:sqlite';

/** A turn of the event loop, which a call to D1 (a round trip over the network) gives other requests. */
const roundTrip = () => new Promise((resolve) => setImmediate(resolve));

class Statement {
  constructor(db, sql, params = []) {
    Object.assign(this, { db, sql, params });
  }
  bind(...params) {
    return new Statement(this.db, this.sql, params);
  }
  prepared() {
    return this.db.prepare(this.sql);
  }
  async first() {
    await roundTrip();
    return this.prepared().get(...this.params) ?? null;
  }
  async all() {
    await roundTrip();
    return { results: this.prepared().all(...this.params), meta: {} };
  }
  async run() {
    await roundTrip();
    const { changes } = this.prepared().run(...this.params);
    return { results: [], meta: { changes: Number(changes) } };
  }
}

/** The part of D1's interface the Worker uses; a batch is one transaction. */
export function d1(sqlite) {
  return {
    prepare: (sql) => new Statement(sqlite, sql),
    async batch(statements) {
      await roundTrip();
      const out = [];
      sqlite.exec('BEGIN');
      try {
        for (const s of statements) {
          const stmt = s.prepared();
          if (stmt.columns().length) out.push({ results: stmt.all(...s.params), meta: {} });
          else out.push({ results: [], meta: { changes: Number(stmt.run(...s.params).changes) } });
        }
        sqlite.exec('COMMIT');
      } catch (error) {
        sqlite.exec('ROLLBACK');
        throw error;
      }
      return out;
    },
  };
}

const VIDEO_BYTES = new TextEncoder().encode('not really a video, but bytes');

/** A new database with every migration, and the Worker's bindings over it: { sqlite, env }. */
export function makeEnv() {
  const sqlite = new DatabaseSync(':memory:');
  const migrations = new URL('../migrations/', import.meta.url);
  for (const file of readdirSync(migrations).sort()) sqlite.exec(readFileSync(new URL(file, migrations), 'utf8'));
  const env = {
    DB: d1(sqlite),
    VIDEOS: {
      async head() {
        return { size: VIDEO_BYTES.length, httpEtag: '"v"' };
      },
      async get() {
        return { body: new Response(VIDEO_BYTES).body, size: VIDEO_BYTES.length, httpEtag: '"v"' };
      },
    },
    ASSETS: {
      // The pages of ui/, as the static assets serve them: their address is their body.
      fetch: async (target) =>
        new Response(`page ${new URL(target instanceof Request ? target.url : target).pathname}`),
    },
  };
  return { sqlite, env };
}
