#!/usr/bin/env node
// The staff training portal under Node.js on a computer of the hospital's or HyFib's own, for when it is not deployed to
// Cloudflare Workers with D1 and R2 (node/README.md). The same Worker (../worker.mjs) answers every request; the
// database is a SQLite file, the videos a folder, and a Cloudflare Tunnel brings https://hc360.hyfib.com/training to it.
//
//   node src/web/training/node/server.mjs                      serve (migrations first)
//   node src/web/training/node/server.mjs --migrate            bring the database up to date (its migrations), then stop
//   node src/web/training/node/server.mjs --apply users.sql    run a SQL file on the database, all or nothing (the roster's accounts)
//   node src/web/training/node/server.mjs --backup <file>      copy the database, consistent, while the portal runs
//
// Settings, from the environment:
//   HC360_TRAINING_DATA     folder for the database file, training.sqlite (default ~/hc360-training)
//   HC360_TRAINING_VIDEOS   folder holding <id>.mp4 for each module (default <data>/videos)
//   HC360_TRAINING_ORIGIN   the address staff use (default https://hc360.hyfib.com): the Worker checks a form's Origin
//                           against it and builds its links from it
//   HC360_TRAINING_PORT     port on 127.0.0.1 (default 8790); only the tunnel reaches it

import { mkdirSync, readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { homedir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { Readable } from 'node:stream';
import { fileURLToPath } from 'node:url';
import worker from '../worker.mjs';
import { FolderAssets, FolderR2, SqliteD1 } from './bindings.mjs';

const PORTAL = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const DATA = resolve(process.env.HC360_TRAINING_DATA || join(homedir(), 'hc360-training'));
const VIDEOS = resolve(process.env.HC360_TRAINING_VIDEOS || join(DATA, 'videos'));
const ORIGIN = new URL(process.env.HC360_TRAINING_ORIGIN || 'https://hc360.hyfib.com').origin;
const PORT = Number(process.env.HC360_TRAINING_PORT || 8790);
/** A request body larger than this is refused: the biggest the portal takes is 100 people pasted at once. */
const MAX_BODY = 2 * 1024 * 1024;

mkdirSync(DATA, { recursive: true });
const db = new SqliteD1(join(DATA, 'training.sqlite'));
const applied = await db.migrate(join(PORTAL, 'migrations'));
if (applied.length) console.log(`Database: applied ${applied.join(', ')}`);

if (process.argv.includes('--migrate')) {
  console.log(`${join(DATA, 'training.sqlite')} is up to date.`);
  db.close();
  process.exit(0);
}

const apply = process.argv.indexOf('--apply');
if (apply !== -1) {
  const file = process.argv[apply + 1];
  if (!file) throw new Error('--apply needs a SQL file');
  await db.applyFile(readFileSync(file, 'utf8'));
  console.log(`Applied ${file} to ${join(DATA, 'training.sqlite')}`);
  db.close();
  process.exit(0);
}

const backup = process.argv.indexOf('--backup');
if (backup !== -1) {
  const file = process.argv[backup + 1];
  if (!file) throw new Error('--backup needs a file to write');
  db.db.prepare('VACUUM INTO ?').run(resolve(file));
  console.log(`Backed up ${join(DATA, 'training.sqlite')} to ${resolve(file)}`);
  db.close();
  process.exit(0);
}

const env = { DB: db, VIDEOS: new FolderR2(VIDEOS), ASSETS: new FolderAssets(join(PORTAL, 'ui')) };

/** The Fetch request the Worker expects, for a Node request: on the public address, whatever the tunnel's host. */
async function toRequest(req) {
  const headers = new Headers();
  for (const [name, v] of Object.entries(req.headers)) {
    if (name === 'host' || v === undefined) continue;
    for (const one of Array.isArray(v) ? v : [v]) headers.append(name, one);
  }
  const init = { method: req.method, headers };
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    const chunks = [];
    let size = 0;
    for await (const chunk of req) {
      size += chunk.length;
      if (size > MAX_BODY) throw Object.assign(new Error('too large'), { status: 413 });
      chunks.push(chunk);
    }
    init.body = Buffer.concat(chunks);
  }
  return new Request(new URL(req.url, ORIGIN), init);
}

const server = createServer(async (req, res) => {
  let response;
  try {
    const url = new URL(req.url, ORIGIN);
    response =
      url.pathname === '/training' || url.pathname.startsWith('/training/')
        ? await worker.fetch(await toRequest(req), env)
        : new Response('Not found', { status: 404 });
  } catch (error) {
    if (error.status !== 413) console.error(error);
    response = new Response(error.status === 413 ? 'Too large' : 'Something went wrong', {
      status: error.status ?? 500,
    });
  }
  const headers = {};
  response.headers.forEach((v, k) => {
    if (k !== 'set-cookie') headers[k] = v;
  });
  const cookies = response.headers.getSetCookie();
  if (cookies.length) headers['set-cookie'] = cookies;
  res.writeHead(response.status, headers);
  if (!response.body || req.method === 'HEAD') return res.end();
  Readable.fromWeb(response.body)
    .on('error', () => res.destroy())
    .pipe(res);
});

server.listen(PORT, '127.0.0.1', () => {
  console.log(`Training portal for ${ORIGIN}/training on http://127.0.0.1:${PORT} (data ${DATA}, videos ${VIDEOS})`);
});

for (const signal of ['SIGINT', 'SIGTERM']) {
  process.on(signal, () => {
    server.close(() => {
      db.close();
      process.exit(0);
    });
  });
}
