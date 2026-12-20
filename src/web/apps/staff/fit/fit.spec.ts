import type { AuthUser } from '@hc360/core';
import { fitProblems, prepareTheme, serveFakeApi, type FitProblem } from '@hc360/ui/testing/browser';
import { expect, test, type Page } from '@playwright/test';
import { mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { DEVICES_ANSWERS, SYSTEM_HEALTH_ANSWERS } from '../src/test/accessibility/fixtures/admin';
import { BILLING_ANSWERS } from '../src/test/accessibility/fixtures/billing';
import { CLINICAL_ANSWERS } from '../src/test/accessibility/fixtures/clinical';
import {
  CALENDAR_ANSWERS,
  FRONT_DESK_HOME_ANSWERS,
  FRONT_OFFICE_ANSWERS,
} from '../src/test/accessibility/fixtures/frontOffice';
import { PHARMACY_ANSWERS } from '../src/test/accessibility/fixtures/pharmacy';
import { SHELL_SCREEN_ANSWERS } from '../src/test/accessibility/fixtures/shell';
import { createFakeFetch, STAFF_USER, type FakeAnswers } from '../src/test/fakeApi';
import { RECORD_ID } from '../src/test/roleAccessIds';
import { WINDOWS } from './windows';

// Every screen of the staff app fits every window it is drawn in (windows.ts): the page does not scroll sideways, no
// text is drawn over other text or a field, none is cut off, and no heading, label, button, tab or badge is shortened
// to "…" (fitProblems, packages/ui/src/testing/browser.ts). Overlapping and cut-off columns at a 1024 px window were
// reported on the MLC register, purchase orders and their status badges (Monikasri, 14 December 2026); this checks all
// of them, not the screens someone happened to open.
//
// The screens are every route of the app (routeTree.gen.ts), a record screen opened with RECORD_ID, with the data the
// role-access check feeds them (src/test/roleAccess.ts): lists and records of each module. A screen the data does not
// feed shows its empty or "not found" state, which must fit too. Each screen is opened once and drawn at every window
// size in turn. What each found is written to fit-report/ for the summary (summary.mjs) whether or not it passes.

const here = dirname(fileURLToPath(import.meta.url));

/** The screens: each full path of the route tree, a parameter given the record id ($name is an integration's name). */
function screenPaths(): string[] {
  const tree = readFileSync(join(here, '../src/routeTree.gen.ts'), 'utf8');
  const union = tree.slice(tree.indexOf('  fullPaths:'), tree.indexOf('  fileRoutesByTo:'));
  const paths = [...union.matchAll(/\| '([^']+)'/g)].map((match) => match[1]!);
  const leaves = paths.filter(
    (path) => !paths.some((other) => other !== path && other.startsWith(`${path}/`)) || !path.includes('$'),
  );
  return [
    ...new Set(
      leaves.map((path) =>
        path
          .replace(/\/$/, '')
          .split('/')
          .map((segment) => (segment === '$name' ? 'whatsapp' : segment.startsWith('$') ? RECORD_ID : segment))
          .join('/'),
      ),
    ),
  ].map((path) => path || '/');
}

/** The role-access check's data for each module (src/test/roleAccess/*.ts), as it merges them. */
const moduleAnswers: FakeAnswers = Object.assign(
  {},
  ...(await Promise.all(
    readdirSync(join(here, '../src/test/roleAccess'))
      .filter((file) => file.endsWith('.ts'))
      .sort()
      .map(async (file) => {
        // The repository's own files, listed from its folder: nothing from outside chooses what is imported.
        // eslint-disable-next-line no-unsanitized/method
        const module = (await import(pathToFileURL(join(here, '../src/test/roleAccess', file)).href)) as {
          ANSWERS?: FakeAnswers;
        };
        return module.ANSWERS ?? {};
      }),
  )),
);

const ANSWERS: FakeAnswers = {
  ...SHELL_SCREEN_ANSWERS,
  ...SYSTEM_HEALTH_ANSWERS,
  ...DEVICES_ANSWERS,
  ...FRONT_OFFICE_ANSWERS,
  ...FRONT_DESK_HOME_ANSWERS,
  ...CALENDAR_ANSWERS,
  ...BILLING_ANSWERS,
  ...CLINICAL_ANSWERS,
  ...PHARMACY_ANSWERS,
  ...moduleAnswers,
};

/** Shown signed out. */
const SIGNED_OUT = new Set(['/login']);

/**
 * What a screen does not fit on purpose, by path and a part of the problem ("Bookings the session"), with the reason.
 * Each entry must still be needed: one that matches nothing fails the screen too.
 */
const ALLOWED: Record<string, Record<string, string>> = {
  '/scheduling/schedules': {
    'Bookings the session':
      "The bookings button sits over the bottom corner of its session's card, and the card's last line keeps clear of it.",
  },
};

const REPORT = join(here, '../../../fit-report');

async function open(page: Page, path: string, user: AuthUser | null) {
  const server = createFakeFetch({
    ...ANSWERS,
    ...(user
      ? {
          'POST /api/v1/auth/refresh': {
            accessToken: 'fit-token',
            expiresAt: new Date(Date.now() + 8 * 3600_000).toISOString(),
            user,
          },
        }
      : {}),
    'GET /health/live': 'Healthy',
  });
  await prepareTheme(page, 'light', 'stored');
  await serveFakeApi(page, server.fetch);
  await page.goto(path);
  return server;
}

/** Waits for the screen's data and its fonts, and for its skeletons to go (at most a few seconds: some never load). */
async function settle(page: Page) {
  await page.waitForLoadState('networkidle');
  await page.evaluate(() => document.fonts.ready.then(() => undefined));
  await page
    .waitForFunction(() => document.querySelectorAll('.fui-Skeleton').length === 0, undefined, { timeout: 5_000 })
    .catch(() => undefined);
}

/** After a resize: the layout's own observers (a table's actions column) and a frame for them to draw. */
async function redraw(page: Page) {
  await page.evaluate(
    () =>
      new Promise<void>((resolve) => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(resolve, 50)))),
  );
}

const describeProblem = (problem: FitProblem) =>
  `${problem.kind}: ${problem.where}${problem.other ? ` ${problem.kind === 'overlap' ? 'over' : 'in'} ${problem.other}` : ''} (${problem.pixels} px)`;

const paths = screenPaths();

test.describe.configure({ mode: 'parallel' });

for (const [index, path] of paths.entries()) {
  test(`${path} fits every window`, async ({ page }, testInfo) => {
    const errors: string[] = [];
    page.on('pageerror', (error) => errors.push(error.message));
    await page.setViewportSize({ width: WINDOWS[0]!.width, height: WINDOWS[0]!.height });
    const server = await open(page, path, SIGNED_OUT.has(path) ? null : STAFF_USER);
    await settle(page);

    const heading = (
      await page
        .locator('h1, h2')
        .first()
        .textContent({ timeout: 1_000 })
        .catch(() => null)
    )?.trim();
    const state = (await page.getByText('This page could not be shown').count())
      ? 'error'
      : (await page.getByText('Page not found').count())
        ? 'not-found'
        : // A list or record that could not load shows its error message in place of the screen: what is measured then
          // is the message, not the screen (Health check-ups, 19 Dec 2026). Listed in the summary with the screens
          // without their data.
          (await page
              .locator('.fui-MessageBar')
              .filter({ hasText: /Could not load|Something went wrong/ })
              .count())
          ? 'load-error'
          : server.unanswered.length > 0
            ? 'partial-data'
            : 'with-data';

    const allowed = ALLOWED[path] ?? {};
    const used = new Set<string>();
    const results: { window: string; width: number; height: number; problems: string[]; shortenedCells: number }[] = [];
    for (const window of WINDOWS) {
      await page.setViewportSize({ width: window.width, height: window.height });
      await redraw(page);
      const report = await fitProblems(page, '#root');
      // Status and row buttons must be in view on the screens the hospital uses (1280 px wide and more); narrower, a
      // table may scroll them out of view.
      const problems = report.problems
        .filter((problem) => problem.kind !== 'off-edge' || window.width >= 1280)
        .map(describeProblem)
        .filter((problem) => {
          const reason = Object.keys(allowed).find((part) => problem.includes(part));
          if (reason) used.add(reason);
          return !reason;
        });
      results.push({
        window: window.name,
        width: window.width,
        height: window.height,
        problems,
        shortenedCells: report.shortenedCells,
      });
    }

    mkdirSync(REPORT, { recursive: true });
    writeFileSync(
      join(REPORT, `${String(index).padStart(4, '0')}.json`),
      JSON.stringify({ path, heading, state, unanswered: server.unanswered, errors, results }, null, 1),
    );
    await testInfo.attach('fit', { body: JSON.stringify(results, null, 1), contentType: 'application/json' });

    expect(state, `${path} showed its error page instead of the screen`).not.toBe('error');
    const failing = results.filter((result) => result.problems.length > 0);
    expect(
      failing.map(
        (result) => `${result.window} (${result.width}x${result.height}):\n  ${result.problems.join('\n  ')}`,
      ),
      `${path} at the windows where it does not fit`,
    ).toEqual([]);
    expect(
      Object.keys(allowed).filter((part) => !used.has(part)),
      'allowed problems no longer found',
    ).toEqual([]);
  });
}
