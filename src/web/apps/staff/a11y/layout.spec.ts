import type { AuthUser } from '@hc360/core';
import { clippedBadges, prepareTheme, serveFakeApi, wrappedBadges, wrappedText } from '@hc360/ui/testing/browser';
import { expect, test, type Page } from '@playwright/test';
import { BACKUPS_ANSWERS } from '../src/test/accessibility/fixtures/admin';
import { RESULT_SHEET_ANSWERS, SAMPLE_ID } from '../src/test/accessibility/fixtures/lab';
import { IP_PHARMACY, OP_PHARMACY } from '../src/test/accessibility/fixtures/pharmacy';
import { SCHEDULES_ANSWERS } from '../src/test/accessibility/fixtures/schedules';
import { createFakeFetch, STAFF_USER, type FakeAnswers } from '../src/test/fakeApi';
import { ANSWERS as PURCHASE_ANSWERS } from '../src/test/roleAccess/purchase';

// Layout of the built staff app in Chromium, where text no longer fits after a change and wraps (visual regression
// test of 4 December 2026, docs/reviews/VISUAL-REGRESSION-2026-12-04.md): jsdom has no line boxes, and axe and the
// focus walk do not see a wrap. Run it with the CI runner's fonts, which are as wide as Segoe UI's
// (FONTCONFIG_FILE="$PWD/a11y/fonts.conf", src/web/a11y/fonts.conf).

/** Opens the built app at `path`, signed in as `user`, the API answered from `answers`. */
async function open(page: Page, path: string, answers: FakeAnswers, user: AuthUser = STAFF_USER) {
  const server = createFakeFetch({
    ...answers,
    'POST /api/v1/auth/refresh': {
      accessToken: 'layout-token',
      expiresAt: new Date(Date.now() + 8 * 3600_000).toISOString(),
      user,
    },
    'GET /health/live': 'Healthy',
  });
  await prepareTheme(page, 'light', 'stored');
  await serveFakeApi(page, server.fetch);
  await page.goto(path);
  return server;
}

/** Waits for the screen to settle, and for no request to have gone without a canned answer. */
async function settled(page: Page, server: Awaited<ReturnType<typeof open>>) {
  await page.waitForLoadState('networkidle');
  expect(server.unanswered, 'requests without a canned answer').toEqual([]);
}

test.describe('text stays on the lines it was laid out for', () => {
  test('every flag chip on the lab result sheet is one line', async ({ page }) => {
    const server = await open(page, `/lab/worklist?sampleId=${SAMPLE_ID}`, RESULT_SHEET_ANSWERS);
    const sheet = page.getByRole('table', { name: /^Results for sample/ });
    await expect(sheet).toBeVisible();
    await settled(page, server);

    // Low, high, critically low and critically high: the normal result has no chip.
    await expect(sheet.locator('.fui-Badge', { hasText: /[HL]/ })).toHaveCount(4);
    // The sheet's other badges ("From XN-550" in the Result column) are not the flags' business here.
    const flags = (await wrappedBadges(page, '#main')).filter((badge) => /^[↑↓] ?[HL]/.test(badge.text));
    expect(flags, 'flag chips that wrap').toEqual([]);
  });

  test("a session card's bookings button costs its text no line on Doctor schedules", async ({ page }) => {
    // Wide enough for the runner's font to fit the longest row of a card: at 1280 px a row wraps with or without the button.
    await page.setViewportSize({ width: 1536, height: 864 });
    const server = await open(page, '/scheduling/schedules', SCHEDULES_ANSWERS);
    const cards = page.locator('#main button[aria-label$="Edit."]');
    await expect(cards).toHaveCount(5);
    await settled(page, server);

    // Each card's time, its details (slots, room) and its badges: what is checked is that the button adds no line, as
    // it did when it shared the text's column and took 28 px of the card's 99.
    const lines = async () =>
      (await wrappedText(page, '#main button[aria-label$="Edit."] > *')).map((row) => row.lines);
    const total = (rows: number[]) => rows.reduce((sum, n) => sum + n, 0);
    const withButton = total(await lines());
    await page.addStyleTag({ content: '#main button[aria-label^="Bookings the session"] { display: none }' });
    const withoutButton = total(await lines());
    expect(withButton, 'lines of text in the cards, with the bookings button').toBe(withoutButton);
  });

  test("a session card's bookings button covers none of its text on Doctor schedules", async ({ page }) => {
    const server = await open(page, '/scheduling/schedules', SCHEDULES_ANSWERS);
    await expect(page.locator('#main button[aria-label$="Edit."]')).toHaveCount(5);
    await settled(page, server);

    // The button sits over the card's bottom corner. On a card without badges the room ran 6 px under it at 1366 and
    // 1536 px, and a long time 3 px, until the card's last line kept the corner clear.
    for (const width of [1280, 1366, 1536, 1920]) {
      await page.setViewportSize({ width, height: 864 });
      const covered = await page.evaluate(() => {
        const found: string[] = [];
        for (const action of document.querySelectorAll('#main button[aria-label^="Bookings the session"]')) {
          const button = action.getBoundingClientRect();
          const body = action.parentElement?.querySelector('button[aria-label$="Edit."]');
          if (!body) continue;
          const walker = document.createTreeWalker(body, NodeFilter.SHOW_TEXT);
          for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            if (!node.textContent?.trim()) continue;
            const range = document.createRange();
            range.selectNodeContents(node);
            for (const line of range.getClientRects()) {
              const across = Math.min(line.right, button.right) - Math.max(line.left, button.left);
              const down = Math.min(line.bottom, button.bottom) - Math.max(line.top, button.top);
              if (across > 0.5 && down > 0.5)
                found.push(`"${node.textContent.trim()}" (${body.getAttribute('aria-label')})`);
            }
          }
        }
        return found;
      });
      expect(covered, `text under a bookings button at ${width} px`).toEqual([]);
    }
  });

  test('Backups keeps its buttons beside the title', async ({ page }) => {
    // The SRS minimum screen, where the subtitle ran into the buttons.
    await page.setViewportSize({ width: 1366, height: 768 });
    const server = await open(page, '/admin/backups', BACKUPS_ANSWERS);
    const title = page.getByRole('heading', { name: 'Backups' });
    await expect(title).toBeVisible();
    await settled(page, server);

    const heading = (await title.boundingBox())!;
    for (const name of ['Recovery key', 'Back up now']) {
      const button = (await page.getByRole('button', { name }).boundingBox())!;
      // On the title's row, at the top right, not on a row of their own below the subtitle.
      expect(button.y, `"${name}" starts below the title`).toBeLessThan(heading.y + heading.height);
    }
  });
});

test.describe('text is not cut off', () => {
  // A table cell cuts off what overflows it, and a badge ends in no ellipsis: "Awaiting approval" showed as
  // "Awaiting app" on Purchase orders in a 1024 px window (Monikasri, 14 December 2026). The lists' orders and
  // requisitions are in each open state, so every long label is there.
  const lists = [
    { path: '/purchase/orders', table: 'Purchase orders', longest: 'Awaiting approval' },
    { path: '/purchase', table: 'Latest purchase orders', longest: 'Awaiting approval' },
    { path: '/purchase/requisitions', table: 'Requisitions', longest: 'Waiting for approval' },
  ];
  const answers: FakeAnswers = { ...PURCHASE_ANSWERS, 'GET /api/v1/inventory/stores': [OP_PHARMACY, IP_PHARMACY] };

  for (const list of lists) {
    test(`every status badge shows its whole label on ${list.table}`, async ({ page }) => {
      const server = await open(page, list.path, answers);
      const table = page.getByRole('table', { name: list.table });
      await expect(table.locator('.fui-Badge', { hasText: list.longest }).first()).toBeVisible();
      await settled(page, server);

      // A 1024 px window, the menu open, and the SRS minimum screen.
      for (const width of [1024, 1366]) {
        await page.setViewportSize({ width, height: 768 });
        await expect(table.locator('.fui-Badge', { hasText: list.longest }).first()).toBeVisible();
        expect(await clippedBadges(page, '#main table'), `badges cut off at ${width} px`).toEqual([]);
      }
    });
  }
});
