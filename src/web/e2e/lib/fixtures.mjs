// Fixtures for the end-to-end journeys (README.md). A run is against one instance (E2E_INSTANCE, lib/stack.mjs):
//
//   staff(role)        a member of staff signed in through the staff app's own sign-in screen, in a browser context
//                      of their own (their own cookies, local storage and permissions), as a page
//   patient(phone)     a patient signed in to the portal with the code the server queued for their phone
//   db                 the instance's database, the oracle for what a screen says it saved (lib/db.mjs)
//   api(role)          the API as that member of staff, for arranging what a test needs before its steps; never for
//                      the step under test, which goes through the screens
//   clock              the hospital's clock: the server's, its database's, and every browser context's here
//   capturePrint(...)  what a step makes the app print (a token slip, a UHID card, a report, a bill), as HTML and text
//   capturePdf(...)    the PDF a step makes the app fetch or download, with its text
//
// Each context of staff() and patient() is closed after the test; when the test fails, each page's screen is attached
// first, as evidence of where it stopped.

/* eslint-disable no-empty-pattern -- Playwright reads a fixture's dependencies from its first argument's destructuring,
   which is empty for a fixture that needs none. */
import { test as base, expect } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';
import { Db } from './db.mjs';
import { readInstance } from './stack.mjs';

export { expect };

export const instance = readInstance(process.env.E2E_INSTANCE ?? 'smoke');
const INDIA_OFFSET_MS = 330 * 60_000;

/** The text of a PDF (poppler's pdftotext, the layout kept). */
export function pdfText(buffer) {
  return execFileSync('pdftotext', ['-layout', '-enc', 'UTF-8', '-', '-'], { input: buffer, encoding: 'utf8' });
}

/** The hospital's calendar date (IST) of an instant, yyyy-mm-dd. */
export const istDate = (instant) => new Date(new Date(instant).getTime() + INDIA_OFFSET_MS).toISOString().slice(0, 10);

/** The instant at `hhmm` IST, `days` days from the hospital's date of `from`. */
export function istAt(from, days, hhmm) {
  const [h, m] = hhmm.split(':').map(Number);
  const date = new Date(`${istDate(from)}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return new Date(date.getTime() + (h * 60 + m) * 60_000 - INDIA_OFFSET_MS);
}

/**
 * Moves the hospital's clock to 10:00 the next morning when it is evening there (18:00 or later), and returns the
 * hospital's time. A test that books for today needs room left in the hospital's day, which late in the evening it has
 * not: the doctor's sessions are over, and an extra session holds few slots before midnight. Call it first, before the
 * test signs anyone in, as a move of hours signs out every session.
 */
export async function inDaytime(clock) {
  const now = await clock.now();
  if (now.getTime() < istAt(now, 0, '18:00').getTime()) return now;
  await clock.moveTo(istAt(now, 1, '10:00'));
  return clock.now();
}

/** A mobile number of the fictional 90000 series no other test uses (the load tests' series; README.md, "Data"). */
export function uniquePhone() {
  const digits = (BigInt(`0x${randomUUID().replace(/-/g, '')}`) % 100000n).toString().padStart(5, '0');
  return `90000${digits}`;
}

/**
 * Every page the apps print goes into a hidden frame as HTML (printHtml, packages/core/src/print/print.ts), which
 * headless Chromium then "prints" without a dialog. Each context keeps what it printed, for capturePrint.
 */
function recordPrints() {
  const srcdoc = Object.getOwnPropertyDescriptor(globalThis.HTMLIFrameElement.prototype, 'srcdoc');
  Object.defineProperty(globalThis.HTMLIFrameElement.prototype, 'srcdoc', {
    ...srcdoc,
    set(value) {
      (globalThis.__hc360Printed ??= []).push(String(value));
      srcdoc.set.call(this, value);
    },
  });
}

const contextOptions = (baseURL) => ({
  baseURL,
  locale: 'en-IN',
  timezoneId: instance.zone,
  viewport: { width: 1366, height: 768 },
  acceptDownloads: true,
});

/** The server's time, from the Date header of its health check (to the second). */
async function serverNow(request) {
  const response = await request.get(`${instance.staff}/health/live`);
  return new Date(response.headers().date);
}

export const test = base.extend({
  instance: [async ({}, use) => use(instance), { scope: 'worker' }],

  db: [async ({}, use) => use(new Db(instance.db)), { scope: 'worker' }],

  /** Every browser context this test opened, for the clock and for evidence. */
  _contexts: async ({}, use, testInfo) => {
    const contexts = [];
    await use(contexts);
    const failed = testInfo.status !== testInfo.expectedStatus;
    // A server error the screen papered over is still a defect: every 5xx answer and uncaught page error is kept.
    const problems = contexts.flatMap(({ label, problems: seen }) => seen.map((p) => ({ who: label, ...p })));
    if (problems.length)
      await testInfo.attach('http-and-page-errors.json', {
        body: JSON.stringify(problems, null, 2),
        contentType: 'application/json',
      });
    for (const [index, { context, label }] of contexts.entries()) {
      if (failed) {
        for (const [n, page] of context.pages().entries()) {
          const body = await page.screenshot({ fullPage: false }).catch(() => null);
          if (body) await testInfo.attach(`${index + 1}-${label}-${n + 1}.png`, { body, contentType: 'image/png' });
        }
      }
      await context.close().catch(() => undefined);
    }
  },

  clock: async ({ request, _contexts }, use) => {
    const clock = {
      /** The server's time now. */
      now: () => serverNow(request),
      /**
       * Moves the hospital's clock to `target` and lets it run from there: the server and its database within about
       * two seconds (libfaketime reads the clock file at most once a second), and every open browser context here at
       * once. It never goes back on a database that has lived past `target`. A move of more than the access token's
       * ten minutes, or the session's twelve hours, signs staff out as it would at a hospital: sign in again.
       */
      async moveTo(target) {
        const to = new Date(target);
        const now = await serverNow(request);
        if (to.getTime() < now.getTime() - 60_000) {
          throw new Error(`The clock would go back from ${now.toISOString()} to ${to.toISOString()}.`);
        }
        const seconds = Math.round((to.getTime() - Date.now()) / 1000);
        writeFileSync(instance.clockFile, `${seconds >= 0 ? '+' : ''}${seconds}\n`);
        for (let i = 0; i < 40; i++) {
          await new Promise((done) => setTimeout(done, 500));
          if (Math.abs((await serverNow(request)).getTime() - to.getTime()) < 5_000) break;
          if (i === 39) throw new Error(`The server's clock did not move to ${to.toISOString()}.`);
        }
        for (const entry of _contexts) await setBrowserClock(entry, new Date(Date.now() + seconds * 1000));
      },
      /** Moves the clock on by `ms`. */
      async advance(ms) {
        await clock.moveTo(new Date((await serverNow(request)).getTime() + ms));
      },
    };
    await use(clock);
  },

  staff: async ({ browser, request, _contexts }, use) => {
    await use(async (role, { local = {}, password = instance.password } = {}) => {
      const context = await browser.newContext(contextOptions(instance.staff));
      await context.addInitScript(recordPrints);
      const entry = { context, label: role, clockInstalled: false, problems: watchProblems(context) };
      _contexts.push(entry);
      await syncNewContext(entry, request);
      // What a workstation keeps in local storage (a desk, a counter, a ward), as its user set it the first time.
      if (Object.keys(local).length) {
        await context.addInitScript((settings) => {
          for (const [key, value] of Object.entries(settings)) {
            if (globalThis.localStorage.getItem(key) === null) globalThis.localStorage.setItem(key, value);
          }
        }, local);
      }
      const page = await context.newPage();
      await page.goto('/login');
      await page.locator('input[autocomplete="username"]').fill(role);
      await page.locator('input[autocomplete="current-password"]').fill(password);
      await page.getByRole('button', { name: 'Sign in' }).click();
      await page.waitForURL((url) => !url.pathname.startsWith('/login'), { timeout: 60_000 });
      await expect(page.getByRole('navigation', { name: 'Main navigation' })).toBeVisible({ timeout: 60_000 });
      return page;
    });
  },

  patient: async ({ browser, request, _contexts, db }, use) => {
    await use(async (phone) => {
      const mobile = phone.replace(/^\+91/, '');
      const context = await browser.newContext(contextOptions(instance.portal));
      await context.addInitScript(recordPrints);
      const entry = { context, label: `patient-${mobile}`, clockInstalled: false, problems: watchProblems(context) };
      _contexts.push(entry);
      await syncNewContext(entry, request);
      const page = await context.newPage();
      const earlier = new Set(db.sentCodes('auth.otp', `+91${mobile}`).map((c) => c.id));
      await page.goto('/portal/sign-in');
      const number = page.locator('input[autocomplete="tel-national"]');
      await number.fill(mobile);
      await Promise.all([
        page.waitForResponse((r) => r.url().endsWith('/api/v1/auth/otp/request') && r.ok(), { timeout: 60_000 }),
        number.press('Enter'),
      ]);
      let code;
      for (let i = 0; i < 60 && !code; i++) {
        code = db.sentCodes('auth.otp', `+91${mobile}`).find((c) => !earlier.has(c.id))?.code;
        if (!code) await page.waitForTimeout(250);
      }
      if (!code) throw new Error(`The server queued no sign-in code for +91${mobile}.`);
      const verified = page.waitForResponse((r) => r.url().endsWith('/api/v1/auth/otp/verify'));
      const box = page.locator('input[autocomplete="one-time-code"]');
      await box.fill(code);
      const sent = await Promise.race([verified.then(() => true), page.waitForTimeout(1500).then(() => false)]);
      if (!sent) await box.press('Enter');
      await verified;
      await page.waitForURL((url) => !url.pathname.endsWith('/sign-in'), { timeout: 60_000 });
      return page;
    });
  },

  api: async ({ playwright }, use) => {
    const opened = [];
    await use(async (role, password = instance.password) => {
      const request = await playwright.request.newContext({ baseURL: instance.staff });
      opened.push(request);
      const login = await request.post('/api/v1/auth/login', {
        data: { userName: role, password },
        headers: { 'X-HC360-Client': 'web' },
      });
      if (!login.ok()) throw new Error(`${role} could not sign in to the API: ${login.status()} ${await login.text()}`);
      const { accessToken, user } = await login.json();
      const send = async (method, path, data) => {
        const response = await request.fetch(path, {
          method,
          data,
          headers: {
            Authorization: `Bearer ${accessToken}`,
            'X-HC360-Client': 'web',
            ...(method === 'GET' || path.startsWith('/api/v1/auth/') ? {} : { 'Idempotency-Key': randomUUID() }),
          },
        });
        const text = await response.text();
        const body = text && (response.headers()['content-type'] ?? '').includes('json') ? JSON.parse(text) : text;
        if (!response.ok()) throw new Error(`${method} ${path} answered ${response.status()}: ${text.slice(0, 500)}`);
        return body;
      };
      return {
        user,
        get: (path) => send('GET', path),
        post: (path, data = {}) => send('POST', path, data),
        put: (path, data) => send('PUT', path, data),
        /** The raw response, for a status the test decides on (a refusal it expects, say). */
        fetch: (method, path, data) =>
          request.fetch(path, {
            method,
            data,
            headers: {
              Authorization: `Bearer ${accessToken}`,
              'X-HC360-Client': 'web',
              ...(method === 'GET' || path.startsWith('/api/v1/auth/') ? {} : { 'Idempotency-Key': randomUUID() }),
            },
          }),
      };
    });
    for (const request of opened) await request.dispose();
  },
});

/** The 5xx answers a context's pages got from the API, and the errors their scripts threw. */
function watchProblems(context) {
  const problems = [];
  context.on('response', (response) => {
    if (response.status() >= 500 && new URL(response.url()).pathname.startsWith('/api/')) {
      problems.push({
        status: response.status(),
        request: `${response.request().method()} ${new URL(response.url()).pathname}`,
      });
    }
  });
  context.on('weberror', (error) => problems.push({ pageError: String(error.error()?.message ?? error.error()) }));
  return problems;
}

/** A new context starts on the hospital's clock when that clock has been moved away from the machine's. */
async function syncNewContext(entry, request) {
  const now = await serverNow(request);
  if (Math.abs(now.getTime() - Date.now()) > 5_000) await setBrowserClock(entry, now);
}

async function setBrowserClock(entry, time) {
  if (entry.clockInstalled) {
    await entry.context.clock.setSystemTime(time);
  } else {
    // The page's Date follows the hospital's clock and runs on from it; its timers keep real time.
    await entry.context.clock.install({ time });
    entry.clockInstalled = true;
  }
}

/**
 * What `action` makes `page` print, as {html, text}: the page the app put in its print frame, and that page's text as
 * a browser lays it out.
 */
export async function capturePrint(page, action, { timeout = 60_000 } = {}) {
  const before = await page.evaluate(() => (globalThis.__hc360Printed ?? []).length);
  await action();
  const html = await expect
    .poll(async () => page.evaluate((n) => (globalThis.__hc360Printed ?? [])[n] ?? null, before), { timeout })
    .not.toBeNull()
    .then(() => page.evaluate((n) => globalThis.__hc360Printed[n], before));
  const text = await page.evaluate((markup) => {
    const doc = new globalThis.DOMParser().parseFromString(markup, 'text/html');
    doc.querySelectorAll('script, style').forEach((el) => el.remove());
    return (doc.body?.textContent ?? '')
      .replace(/[ \t]+/g, ' ')
      .replace(/\n\s*\n+/g, '\n')
      .trim();
  }, html);
  return { html, text };
}

/**
 * The PDF that `action` makes the app fetch, download or open, as {buffer, text, url, via}. The app fetches a PDF the
 * server made (ADR-009) and shows, prints or downloads it: whichever comes first is taken.
 */
export async function capturePdf(page, action, { timeout = 60_000 } = {}) {
  const context = page.context();
  const response = context
    .waitForEvent('response', {
      predicate: (r) => (r.headers()['content-type'] ?? '').includes('application/pdf'),
      timeout,
    })
    .then(async (r) => ({ buffer: await r.body(), url: r.url(), via: 'response' }));
  const download = page
    .waitForEvent('download', { timeout })
    .then(async (d) => ({ buffer: readFileSync(await d.path()), url: d.url(), via: 'download' }));
  response.catch(() => undefined);
  download.catch(() => undefined);
  await action();
  const result = await Promise.any([response, download]);
  return { ...result, text: pdfText(result.buffer) };
}

/** Attaches `data` to the test's report as evidence (JSON unless it is a Buffer or a string). */
export async function evidence(name, data) {
  const isBuffer = Buffer.isBuffer(data);
  await test.info().attach(name, {
    body: isBuffer || typeof data === 'string' ? data : JSON.stringify(data, null, 2),
    contentType: isBuffer ? 'application/octet-stream' : typeof data === 'string' ? 'text/plain' : 'application/json',
  });
}
