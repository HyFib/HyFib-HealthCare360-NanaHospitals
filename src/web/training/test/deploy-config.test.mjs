// scripts/deploy-config.mjs: the configuration the Demo site workflow deploys the portal with.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import proxy from '../proxy.mjs';
import { parseJsonc, portalConfig, proxyConfig } from '../scripts/deploy-config.mjs';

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

test('the demo with /training sent to a tunnel: the proxy run first, no D1 or R2, the address as a variable', () => {
  const base = parseJsonc(readFileSync(BASE, 'utf8'));
  const config = proxyConfig(
    base,
    BASE,
    join(ROOT, '.github/demo-site/wrangler.portal.json'),
    'https://training-origin.hyfib.com',
  );
  assert.deepEqual(config.routes, base.routes);
  assert.equal(config.main, '../../src/web/training/proxy.mjs');
  assert.deepEqual(config.assets.run_worker_first, ['/training', '/training/*']);
  assert.equal(config.d1_databases, undefined);
  assert.equal(config.r2_buckets, undefined);
  assert.deepEqual(config.vars, { TRAINING_ORIGIN: 'https://training-origin.hyfib.com' });
  for (const bad of ['http://training-origin.hyfib.com', 'https://x.hyfib.com/training', 'not a url', 'https://x/?a=1'])
    assert.throws(() => proxyConfig(base, BASE, '/tmp/x.json', bad), /not an https:\/\/ address/, bad);
  for (const elsewhere of ['https://training.example.org', 'https://hyfib.com.example.org', 'https://evilhyfib.com'])
    assert.throws(() => proxyConfig(base, BASE, '/tmp/x.json', elsewhere), /not in the hyfib\.com zone/, elsewhere);
});

test('the proxy: /training to the tunnel as it came, the rest to the static files, an offline page when it is down', async () => {
  const sent = [];
  const realFetch = globalThis.fetch;
  const env = {
    TRAINING_ORIGIN: 'https://training-origin.hyfib.com',
    ASSETS: { fetch: async (r) => new Response(`asset ${new URL(r.url).pathname}`) },
  };
  try {
    globalThis.fetch = async (request, init) => {
      sent.push({
        url: request.url,
        method: request.method,
        origin: request.headers.get('Origin'),
        redirect: init.redirect,
      });
      return new Response('portal', { status: 200, headers: { 'Set-Cookie': 'hc360t=x; Path=/training' } });
    };
    const res = await proxy.fetch(
      new Request('https://hc360.hyfib.com/training/api/login?x=1', {
        method: 'POST',
        headers: { Origin: 'https://hc360.hyfib.com' },
        body: '{}',
      }),
      env,
    );
    assert.equal(await res.text(), 'portal');
    assert.equal(res.headers.get('Set-Cookie'), 'hc360t=x; Path=/training');
    assert.deepEqual(sent, [
      {
        url: 'https://training-origin.hyfib.com/training/api/login?x=1',
        method: 'POST',
        origin: 'https://hc360.hyfib.com',
        redirect: 'manual',
      },
    ]);
    assert.equal(
      await (await proxy.fetch(new Request('https://hc360.hyfib.com/index.html'), env)).text(),
      'asset /index.html',
    );
    assert.equal(
      await (await proxy.fetch(new Request('https://hc360.hyfib.com/trainingx'), env)).text(),
      'asset /trainingx',
    );

    globalThis.fetch = async () => new Response('error 1033', { status: 530 });
    const offline = await proxy.fetch(new Request('https://hc360.hyfib.com/training'), env);
    assert.equal(offline.status, 503);
    assert.match(await offline.text(), /offline/);
    globalThis.fetch = async () => {
      throw new TypeError('network');
    };
    assert.equal((await proxy.fetch(new Request('https://hc360.hyfib.com/training/'), env)).status, 503);
  } finally {
    globalThis.fetch = realFetch;
  }
});
