// scripts/deploy-config.mjs: the configuration the Demo site workflow deploys the portal with.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { parseJsonc, portalConfig } from '../scripts/deploy-config.mjs';

const ROOT = fileURLToPath(new URL('../../../..', import.meta.url));
const BASE = join(ROOT, '.github/demo-site/wrangler.jsonc');

test('reads JSON with comments and trailing commas, leaving strings alone', () => {
  assert.deepEqual(parseJsonc('{\n // a comment\n "a": "x // not a comment", /* block */ "b": [1, 2,],\n}'), {
    a: 'x // not a comment',
    b: [1, 2],
  });
});

test('the demo’s Worker, domain and assets, with the portal run first for /training and its D1 and R2', () => {
  const base = parseJsonc(readFileSync(BASE, 'utf8'));
  const config = portalConfig(
    base,
    BASE,
    join(ROOT, '.github/demo-site/wrangler.portal.json'),
    '01234567-89ab-cdef-0123-456789abcdef',
  );
  assert.equal(config.name, base.name);
  assert.deepEqual(config.routes, base.routes);
  assert.equal(config.workers_dev, false);
  assert.equal(config.main, '../../src/web/training/worker.mjs');
  assert.deepEqual(config.assets, {
    directory: './dist',
    binding: 'ASSETS',
    run_worker_first: ['/training', '/training/*'],
  });
  assert.deepEqual(config.d1_databases, [
    {
      binding: 'DB',
      database_name: 'hc360-training',
      database_id: '01234567-89ab-cdef-0123-456789abcdef',
      migrations_dir: '../../src/web/training/migrations',
    },
  ]);
  assert.deepEqual(config.r2_buckets, [{ binding: 'VIDEOS', bucket_name: 'hc360-training-videos' }]);
  assert.equal(base.main, undefined, 'the committed configuration stays static only');
});

test('refuses anything but a D1 database id', () => {
  const base = parseJsonc(readFileSync(BASE, 'utf8'));
  for (const id of ['', 'abc', '01234567-89ab-cdef-0123-456789abcdef; rm -rf /', '"x"']) {
    assert.throws(() => portalConfig(base, BASE, '/tmp/x.json', id), /not a D1 database id/);
  }
});
