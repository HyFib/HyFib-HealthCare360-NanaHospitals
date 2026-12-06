// What the visual regression's scripts share (visual/README.md): serving a demo build as verify.mjs serves it, signing
// in as one of its roles in a browser made to paint the same way every time, waiting until a screen is still, and the
// layout checks that need no earlier picture.

import { chromium } from '@playwright/test';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, normalize, resolve } from 'node:path';

const TYPES = {
  '.js': 'text/javascript',
  '.css': 'text/css',
  '.json': 'application/json',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
};
/** As demo/verify.mjs: the Artifact's document around the page, and a strict policy. */
const skeleton = (page) => `<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<style>:root{color-scheme:light;padding:env(safe-area-inset-top,0) 0 env(safe-area-inset-bottom,0)}body{margin:0;font:14px system-ui}img{max-width:100%}[hidden]{display:none!important}</style>
</head><body>${page}</body></html>`;
const POLICY = [
  "default-src 'none'",
  "script-src 'self' 'unsafe-inline'",
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data: blob:",
  "font-src 'self' data:",
  "connect-src 'self'",
  "worker-src 'self' blob:",
].join('; ');

/** Serves a built demo folder on a free local port. */
export async function serve(dist) {
  const root = resolve(dist);
  const server = createServer((request, response) => {
    const path = decodeURIComponent(new URL(request.url, 'http://demo').pathname);
    if (path === '/' || path === '/index.html') {
      response.writeHead(200, { 'content-type': 'text/html; charset=utf-8', 'content-security-policy': POLICY });
      response.end(skeleton(readFileSync(join(root, 'index.html'), 'utf8')));
      return;
    }
    const file = normalize(join(root, path));
    try {
      if (!file.startsWith(root)) throw new Error('outside');
      const body = readFileSync(file);
      response.writeHead(200, { 'content-type': TYPES[extname(file)] ?? 'application/octet-stream' });
      response.end(body);
    } catch {
      response.writeHead(404, { 'content-type': 'text/plain' });
      response.end('not here');
    }
  });
  // Some screens show the page's own address: the HR devices' push URL, and the verification QR codes of prescriptions
  // and reports. Builds are compared on one port (VISUAL_PORT, else 4790), photographed one after the other; a second
  // run at the same time must name another port, and those screens then differ between the two.
  const port = Number(process.env.VISUAL_PORT ?? 4790);
  await new Promise((ready, fail) => {
    server.once('error', (error) =>
      fail(error.code === 'EADDRINUSE' ? new Error(`Port ${port} is taken (another run?): set VISUAL_PORT`) : error),
    );
    server.listen(port, '127.0.0.1', ready);
  });
  return { base: `http://127.0.0.1:${server.address().port}`, close: () => server.close() };
}

/** The recording's meta: its clock, roles and patients. */
export function readMeta(dist) {
  return JSON.parse(
    readFileSync(join(resolve(dist), 'data/meta.js'), 'utf8')
      .replace(/^self\.HC360_DEMO = /, '')
      .replace(/;\s*$/, ''),
  );
}

export function launch() {
  return chromium.launch({ executablePath: process.env.CHROMIUM_PATH || undefined });
}

/** What the screen shows when the replay or the app could not give it its data (as demo/verify.mjs). */
export const BROKEN =
  /Not part of the demo recording|Something went wrong|The server had a problem|Cannot reach the HealthCare360 server/;

/**
 * Signs in as `role` in a context made to paint the same way each time: the recorded moment on a clock that does not
 * move, motion reduced and CSS animation off, the theme asked for through the device (colour scheme, forced colours).
 * Returns the page and the demo's own ways to move about it, as demo/verify.mjs uses them.
 */
export async function openRole(browser, base, meta, role, options = {}) {
  const {
    viewport = { width: 1366, height: 768 },
    colorScheme = 'light',
    forcedColors = 'none',
    isMobile = false,
    hasTouch = false,
  } = options;
  const person = meta.roles.find((r) => r.role === role);
  if (!person) throw new Error(`No role ${role} in the recording`);
  const context = await browser.newContext({
    viewport,
    isMobile,
    hasTouch,
    deviceScaleFactor: 1,
    colorScheme,
    forcedColors,
    reducedMotion: 'reduce',
    locale: 'en-IN',
    timezoneId: 'Asia/Kolkata',
  });
  const page = await context.newPage();
  // The recorded moment, held still: the demo's clock adds its offset to a Date that no longer moves. Timers still run.
  await page.clock.setFixedTime(Date.parse(meta.clockStart));
  await page.addInitScript(() => {
    const style = globalThis.document.createElement('style');
    style.textContent =
      '*, *::before, *::after { transition: none !important; animation: none !important; caret-color: transparent !important; }';
    globalThis.document.addEventListener('DOMContentLoaded', () => globalThis.document.head.append(style), {
      once: true,
    });
  });
  const errors = [];
  page.on('console', (message) => {
    if (message.type() === 'error') errors.push(message.text().slice(0, 300));
  });
  page.on('pageerror', (error) => errors.push(String(error.message ?? error).slice(0, 300)));
  page.on('dialog', (dialog) => void dialog.dismiss().catch(() => undefined));

  let current = '/';
  const here = () => current;
  const track = async () => {
    current = await page.evaluate(() => globalThis.HC360_DEMO_HERE());
  };
  const misses = () => page.evaluate(() => globalThis.HC360_DEMO_REPLAY.misses.length);
  async function quiet(max = 10_000) {
    const started = Date.now();
    await page.waitForTimeout(150);
    while (Date.now() - started < max) {
      const settled = await page.evaluate(
        () =>
          globalThis.HC360_DEMO_REPLAY.inflight === 0 &&
          performance.now() - globalThis.HC360_DEMO_REPLAY.lastActivity > 500,
      );
      if (settled) break;
      await page.waitForTimeout(100);
    }
    await track();
  }
  async function go(path) {
    await page.evaluate((target) => globalThis.HC360_DEMO_NAVIGATE(target), path);
    await quiet();
  }

  const portal = person.app === 'portal';
  await page.goto(base);
  await page.getByRole('button', { name: `Sign in as ${person.displayName}` }).click();
  await page
    .getByRole('navigation', portal ? { name: 'Main', exact: true } : { name: 'Main navigation' })
    .waitFor({ timeout: 60_000 })
    .catch(() => undefined); // A phone's portal keeps its menu behind a button: the home screen is enough.
  await quiet();
  // The demo's badge is not the product's: it sits over the foot of the menu, so it is taken away.
  await page.evaluate(() => {
    for (const el of globalThis.document.body.children) {
      if (el.id !== 'root' && /nothing is saved/i.test(el.textContent ?? '')) el.style.display = 'none';
    }
  });
  const user = await page.evaluate(async () => (await fetch('/api/v1/auth/me')).json());
  return { context, page, person, portal, errors, here, misses, quiet, go, user };
}

/** Closes what is open over the screen and goes back to its top, so the picture is the screen as it opens. */
export async function settle(page) {
  for (let i = 0; i < 3; i++) {
    const open = page.locator('[role="dialog"]:visible, [role="alertdialog"]:visible');
    if (!(await open.count())) break;
    await page.keyboard.press('Escape');
    await page.waitForTimeout(200);
  }
  await page.evaluate(async () => {
    for (const el of [
      globalThis.document.scrollingElement,
      ...globalThis.document.querySelectorAll('#main, [data-scroll-root]'),
    ]) {
      if (el) el.scrollTop = 0;
    }
    (globalThis.document.activeElement instanceof globalThis.HTMLElement
      ? globalThis.document.activeElement
      : null
    )?.blur();
    await globalThis.document.fonts.ready;
    await Promise.all(
      [...globalThis.document.images]
        .filter((i) => !i.complete)
        .map((i) => new Promise((r) => (i.onload = i.onerror = r))),
    );
    await new Promise((r) => globalThis.requestAnimationFrame(() => globalThis.requestAnimationFrame(r)));
  });
  await page.mouse.move(0, 0);
}

/**
 * Layout faults a picture alone does not name, found in the page as it stands: the page or its main region wider than
 * the window (a sideways scroll), text cut off by its box with no ellipsis, controls drawn over one another, and the
 * screens' own "could not load" messages. Each comes with where it is, so two builds' faults can be matched.
 */
export async function probe(page, countSelector = process.env.VISUAL_COUNT) {
  return page.evaluate(
    ([brokenSource, countSelector]) => {
      const broken = new RegExp(brokenSource);
      const vw = globalThis.document.documentElement.clientWidth;
      const vh = globalThis.document.documentElement.clientHeight;
      // Below the fold counts (a long form's lower half is checked too); off to either side does not, since a wide
      // table's own sideways scroll puts columns there on purpose.
      const visible = (el) => {
        const r = el.getBoundingClientRect();
        if (r.width < 2 || r.height < 2 || r.right < 0 || r.left > vw) return null;
        const s = globalThis.getComputedStyle(el);
        if (s.visibility === 'hidden' || s.display === 'none' || Number(s.opacity) === 0) return null;
        return r;
      };
      const describe = (el) => {
        const parts = [];
        for (let n = el; n && n !== globalThis.document.body && parts.length < 4; n = n.parentElement) {
          const role = n.getAttribute('role');
          const label = n.getAttribute('aria-label');
          parts.unshift(
            `${n.tagName.toLowerCase()}${role ? `[role=${role}]` : ''}${label ? `[aria-label="${label.slice(0, 30)}"]` : ''}`,
          );
        }
        return parts.join(' > ');
      };
      const text = (el) => (el.innerText || el.textContent || '').replace(/\s+/g, ' ').trim().slice(0, 80);

      const main = globalThis.document.querySelector('#main') ?? globalThis.document.querySelector('main');
      const sideways = {
        page: Math.max(
          0,
          globalThis.document.scrollingElement.scrollWidth - globalThis.document.scrollingElement.clientWidth,
        ),
        main: main ? Math.max(0, main.scrollWidth - main.clientWidth) : 0,
      };

      // Text cut off: a box narrower than its one line of text, clipping it without an ellipsis.
      const clipped = [];
      const ellipsized = [];
      for (const el of globalThis.document.querySelectorAll('body *')) {
        if (el.children.length > 0 || !el.textContent?.trim()) continue;
        if (el.scrollWidth <= el.clientWidth + 1 || el.clientWidth === 0) continue;
        const r = visible(el);
        if (!r) continue;
        let box = el;
        let s = globalThis.getComputedStyle(box);
        // The box that clips may be the text's own or its parent's.
        if (s.overflowX === 'visible' && el.parentElement) {
          box = el.parentElement;
          s = globalThis.getComputedStyle(box);
        }
        if (s.overflowX === 'visible') continue;
        const entry = { where: describe(el), text: text(el), over: el.scrollWidth - el.clientWidth };
        if (s.textOverflow === 'ellipsis' || globalThis.getComputedStyle(el).textOverflow === 'ellipsis')
          ellipsized.push(entry);
        else clipped.push(entry);
      }

      // Controls drawn over one another (neither inside the other), by more than a few pixels each way.
      const controls = [
        ...globalThis.document.querySelectorAll(
          'button, a[href], input, select, textarea, [role="button"], [role="tab"], [role="combobox"]',
        ),
      ]
        .map((el) => ({ el, r: visible(el) }))
        .filter((c) => c.r);
      const overlaps = [];
      for (let i = 0; i < controls.length && overlaps.length < 20; i++) {
        for (let j = i + 1; j < controls.length; j++) {
          const a = controls[i];
          const b = controls[j];
          if (a.el.contains(b.el) || b.el.contains(a.el)) continue;
          const w = Math.min(a.r.right, b.r.right) - Math.max(a.r.left, b.r.left);
          const h = Math.min(a.r.bottom, b.r.bottom) - Math.max(a.r.top, b.r.top);
          if (w > 4 && h > 4) {
            overlaps.push({ a: `${describe(a.el)} "${text(a.el)}"`, b: `${describe(b.el)} "${text(b.el)}"`, w, h });
          }
        }
      }

      // For the planted change: how many of its elements show in the window (VISUAL_COUNT).
      const vhInWindow = (el) => {
        const r = el.getBoundingClientRect();
        return r.width > 0 && r.height > 0 && r.bottom > 0 && r.right > 0 && r.top < vh && r.left < vw;
      };
      const counted = countSelector
        ? [...globalThis.document.querySelectorAll(countSelector)].filter(vhInWindow).length
        : undefined;

      return {
        counted,
        title: globalThis.document.querySelector('#main h1, main h1, h1')?.textContent?.trim().slice(0, 100) ?? null,
        broken: broken.test(globalThis.document.body.innerText),
        sideways,
        clipped: clipped.slice(0, 30),
        clippedCount: clipped.length,
        ellipsizedCount: ellipsized.length,
        overlaps,
      };
    },
    [BROKEN.source, countSelector ?? null],
  );
}

/** Runs `task` over `items` with at most `n` at a time, in order of the list. */
export async function pool(items, n, task) {
  const queue = [...items];
  await Promise.all(
    Array.from({ length: Math.min(n, queue.length) }, async () => {
      while (queue.length) await task(queue.shift());
    }),
  );
}

/** Where a screen's picture goes: the same name in every build, for the same role, variant and path. */
export const shotName = (role, variant, path) =>
  `${role}/${variant}/${
    path
      .replace(/^\/+/, '')
      .replace(/[^a-z0-9]+/gi, '-')
      .slice(0, 60) || 'home'
  }-${createHash('sha1').update(path).digest('hex').slice(0, 8)}.png`;
