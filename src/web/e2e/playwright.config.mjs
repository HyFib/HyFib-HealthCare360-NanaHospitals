import { defineConfig } from '@playwright/test';
import { X509Certificate, createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { connect } from 'node:tls';
import { readInstance } from './lib/stack.mjs';

// The end-to-end journeys against a real HC360 stack (README.md): `node e2e/run.mjs <journey> <slot>` runs each of a
// journey's files on a fresh instance, twice. E2E_INSTANCE names the instance (lib/stack.mjs); E2E_OUT is where a run's
// report goes.

const instance = readInstance(process.env.E2E_INSTANCE ?? 'smoke');
const OUT = process.env.E2E_OUT ?? join(instance.dir, 'results');

// The browser trusts the instance as a hospital's workstation trusts its server: by the key the server's certificate
// holds, which the hospital's CA signed. Nothing else is let through, and the app's service worker registers as it
// does there. Node (the tests' own API calls) trusts the hospital's CA itself.
const CA = join(instance.dir, 'data', 'certs', 'hc360-hospital-ca.crt');
process.env.NODE_EXTRA_CA_CERTS = CA;
const certificate = await new Promise((resolve, reject) => {
  const socket = connect(
    { host: 'localhost', port: instance.ports.staff, ca: readFileSync(CA), servername: 'localhost' },
    () => {
      const peer = socket.getPeerCertificate();
      socket.end();
      resolve(new X509Certificate(peer.raw));
    },
  );
  socket.on('error', reject);
});
const spki = createHash('sha256')
  .update(certificate.publicKey.export({ type: 'spki', format: 'der' }))
  .digest('base64');

export default defineConfig({
  testDir: './journeys',
  testMatch: '**/*.e2e.mjs',
  // One hospital per run: its scenarios share its database and its clock, one at a time.
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: true,
  timeout: 15 * 60_000,
  expect: { timeout: 20_000 },
  outputDir: join(OUT, 'artifacts'),
  reporter: [
    ['list'],
    ['json', { outputFile: join(OUT, 'results.json') }],
    ['html', { open: 'never', outputFolder: join(OUT, 'report') }],
  ],
  use: {
    baseURL: instance.staff,
    locale: 'en-IN',
    timezoneId: instance.zone,
    viewport: { width: 1366, height: 768 },
    actionTimeout: 30_000,
    navigationTimeout: 60_000,
    trace: 'off',
    screenshot: 'only-on-failure',
    launchOptions: {
      executablePath: process.env.CHROMIUM_PATH || undefined,
      args: [`--ignore-certificate-errors-spki-list=${spki}`],
    },
  },
});
