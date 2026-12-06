// Photographs a demo build's screens, role by role, from an inventory (inventory.mjs), the same way in every build:
// the recorded moment on a held clock, the theme's named fonts hidden as on the CI runner (FONTCONFIG_FILE=
// a11y/fonts.conf; README, "Fonts"), motion off, each screen opened in the order listed and left still before its picture. A picture is kept once two taken in a row are the
// same; a screen that never holds still is marked unstable. Each screen's layout checks (lib.mjs probe) and what the
// replay could not answer are kept beside its picture.
//
//   node visual/shoot.mjs <dist-dir> <inventory.json> <out-dir> <set> [role,role,…]
//
// <set> is `screens` (every screen of the inventory at the SRS minimum, 1366×768), `fold` (the same screens' further
// pages: the main scroll region moved down a window at a time, up to FOLD_PAGES more) or `places` (each role's guided
// places in each variant below). VISUAL_PARALLEL (3) roles at a time. VISUAL_CSS adds a stylesheet to every page
// (the planted change that proves the comparison sees a difference).

import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { launch, openRole, pool, probe, readMeta, serve, settle, shotName } from './lib.mjs';

const [DIST, INVENTORY, OUT, SET] = process.argv.slice(2, 6).map((p, i) => (i < 3 && p ? resolve(p) : p));
if (!DIST || !INVENTORY || !OUT || !['screens', 'places', 'fold'].includes(SET)) {
  throw new Error('Usage: node visual/shoot.mjs <dist-dir> <inventory.json> <out-dir> screens|places|fold [role,…]');
}
const PARALLEL = Number(process.env.VISUAL_PARALLEL ?? 3);
const EXTRA_CSS = process.env.VISUAL_CSS ? readFileSync(process.env.VISUAL_CSS, 'utf8') : null;

/** The SRS minimum workstation for every screen; the guided places also as recommended, dark, high contrast and on a tablet (the portal's on a phone). */
const MINIMUM = { name: 'min', viewport: { width: 1366, height: 768 } };
const PLACE_VARIANTS = {
  staff: [
    MINIMUM,
    { name: 'wide', viewport: { width: 1920, height: 1080 } },
    { name: 'dark', viewport: { width: 1366, height: 768 }, colorScheme: 'dark' },
    { name: 'hc', viewport: { width: 1366, height: 768 }, forcedColors: 'active' },
    { name: 'tablet', viewport: { width: 768, height: 1024 }, hasTouch: true },
  ],
  portal: [
    MINIMUM,
    { name: 'dark', viewport: { width: 1366, height: 768 }, colorScheme: 'dark' },
    { name: 'hc', viewport: { width: 1366, height: 768 }, forcedColors: 'active' },
    { name: 'phone', viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true },
  ],
};

const inventory = JSON.parse(readFileSync(INVENTORY, 'utf8'));
const meta = readMeta(DIST);
const roles = (process.argv[6] ?? Object.keys(inventory).join(',')).split(',').filter((r) => inventory[r]?.screens);
const { base, close } = await serve(DIST);
const browser = await launch();
mkdirSync(OUT, { recursive: true });
const records = [];

const FOLD_PAGES = 3;

/** A picture once two taken in a row agree (as Playwright's toHaveScreenshot waits for a still page). */
async function stillPicture(page) {
  let previous = await page.screenshot({ animations: 'disabled', caret: 'hide' });
  for (let attempt = 0; attempt < 4; attempt++) {
    await page.waitForTimeout(250);
    const next = await page.screenshot({ animations: 'disabled', caret: 'hide' });
    if (next.equals(previous)) return { picture: next, stable: true };
    previous = next;
  }
  return { picture: previous, stable: false };
}

/**
 * Moves the screen's own scroll region down to its `n`th further window; false past its end. That is #main where it
 * scrolls (the staff app's), else the region with most to scroll outside the menu (whose drawer is often the longest).
 */
function scrollToPage(page, n) {
  return page.evaluate((n) => {
    const scrolls = (el) => el && el.clientHeight >= 200 && el.scrollHeight - el.clientHeight >= 40;
    const main = globalThis.document.querySelector('#main');
    const candidates = [globalThis.document.scrollingElement, ...globalThis.document.querySelectorAll('body *')].filter(
      (el) => {
        if (!scrolls(el)) return false;
        if (el === globalThis.document.scrollingElement) return true;
        if (el.closest('nav, [role="navigation"], .fui-NavDrawer, [role="dialog"]')) return false;
        const y = globalThis.getComputedStyle(el).overflowY;
        return y === 'auto' || y === 'scroll';
      },
    );
    const el = scrolls(main)
      ? main
      : candidates.sort((a, b) => b.scrollHeight - b.clientHeight - (a.scrollHeight - a.clientHeight))[0];
    if (!el) return false;
    const step = Math.round(el.clientHeight * 0.9);
    if (n * step - step >= el.scrollHeight - el.clientHeight) return false;
    el.scrollTop = n * step;
    return new Promise((r) => globalThis.requestAnimationFrame(() => globalThis.requestAnimationFrame(() => r(true))));
  }, n);
}

async function shootPaths(role, variant, paths) {
  const session = await openRole(browser, base, meta, role, variant);
  const { page, go, misses, errors } = session;
  if (EXTRA_CSS) await page.addStyleTag({ content: EXTRA_CSS });
  for (const path of paths) {
    const file = shotName(role, variant.name, path);
    const record = { role, variant: variant.name, path, file };
    try {
      const missesBefore = await misses();
      const errorsBefore = errors.length;
      await go(path);
      await settle(page);
      if (SET === 'fold') {
        // The further pages of the screen, each its own record (path#page2 …); the first is the `screens` set's.
        // No layout checks here: the `screens` set takes them once per screen and they cover all of it, below the
        // fold included. On a scrolled page they would only add the header drawn over content that scrolled under
        // it, which is how the page is meant to scroll.
        for (let n = 1; n <= FOLD_PAGES; n++) {
          if (!(await scrollToPage(page, n))) break;
          const at = `${path}#page${n + 1}`;
          const { picture, stable } = await stillPicture(page);
          const pageFile = shotName(role, variant.name, at);
          mkdirSync(join(OUT, pageFile, '..'), { recursive: true });
          writeFileSync(join(OUT, pageFile), picture);
          records.push({ role, variant: variant.name, path: at, file: pageFile, stable, landed: session.here() });
        }
        continue;
      }
      const { picture, stable } = await stillPicture(page);
      mkdirSync(join(OUT, file, '..'), { recursive: true });
      writeFileSync(join(OUT, file), picture);
      record.stable = stable;
      record.landed = session.here();
      record.missed = (await misses()) - missesBefore;
      if (record.missed > 0) {
        record.missedRequests = (await page.evaluate(() => globalThis.HC360_DEMO_REPLAY.misses))
          .slice(missesBefore)
          .map((m) => m.request);
      }
      record.errors = errors.slice(errorsBefore);
      record.probe = await probe(page);
    } catch (error) {
      record.failed = String(error.message ?? error).split('\n')[0];
    }
    records.push(record);
  }
  await session.context.close();
}

const jobs = [];
for (const role of roles) {
  const entry = inventory[role];
  if (SET === 'screens') {
    jobs.push({ role, variant: MINIMUM, paths: [...new Set([...entry.places, ...entry.screens])] });
  } else if (SET === 'fold') {
    jobs.push({
      role,
      variant: { ...MINIMUM, name: 'fold' },
      paths: [...new Set([...entry.places, ...entry.screens])],
    });
  } else {
    for (const variant of PLACE_VARIANTS[entry.app]) jobs.push({ role, variant, paths: entry.places });
  }
}
const started = Date.now();
await pool(jobs, PARALLEL, async (job) => {
  try {
    await shootPaths(job.role, job.variant, job.paths);
  } catch (error) {
    records.push({
      role: job.role,
      variant: job.variant.name,
      failed: `sign-in: ${String(error.message ?? error).split('\n')[0]}`,
    });
  }
  console.log(
    `${job.role} ${job.variant.name}: ${job.paths.length} screens (${Math.round((Date.now() - started) / 1000)} s)`,
  );
});
await browser.close();
close();
writeFileSync(join(OUT, `${SET}.json`), JSON.stringify(records, null, 1));
const unstable = records.filter((r) => r.stable === false).length;
const failed = records.filter((r) => r.failed).length;
console.log(`${records.length} pictures in ${OUT}; ${unstable} never held still; ${failed} failed.`);
