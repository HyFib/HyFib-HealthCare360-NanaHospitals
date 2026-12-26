import {
  BROWSER_THEMES,
  expectAccessibleScreen,
  prepareTheme,
  serveFakeApi,
  type BrowserTheme,
  type ScreenCheckOptions,
} from '@hc360/ui/testing/browser';
import { createFakeFetch, problem, type FakeAnswers } from '@hc360/ui/testing/fake-api';
import { expect, test, type Page } from '@playwright/test';
import { ANSWERS, EVERY_CARD, MONTHLY_ONLY, signedIn } from '../src/test/fixtures';

// The executive dashboard, built and in Chromium, with canned data (SRS UX-10): axe-core with every WCAG 2.2 A/AA rule,
// colour contrast and 24 px targets included, and a walk with Tab that wants focus visible at every stop. On a phone,
// where most of its readers open it, in the light and dark themes and with the device's high contrast (forced colours),
// and on a computer. docs/architecture/FRONTEND-GUIDE.md, "Accessibility".

const PHONE = { width: 390, height: 844 };
const COMPUTER = { width: 1280, height: 800 };

interface Screen {
  name: string;
  signedIn: boolean;
  /** What the server answers on this screen in place of the usual (`open`). */
  answers?: FakeAnswers;
  /** Waits for the page's content, doing what a person does to get there. */
  open: (page: Page) => Promise<void>;
}

const askForCode = async (page: Page) => {
  await page.getByLabel('User name').fill('md');
  await page.getByLabel('Password').fill('correct horse');
  await page.getByRole('button', { name: 'Continue' }).click();
  await expect(page.getByRole('heading', { name: 'Enter your code' })).toBeVisible();
};

const FIGURES: Screen = {
  name: 'the dashboard, every kind of card, with the figures of each day open',
  signedIn: true,
  open: async (page) => {
    await expect(page.getByRole('button', { name: /^OP visits\s*2,480/ })).toBeVisible();
    await expect(page.getByRole('combobox', { name: 'Facility' })).toBeVisible();
    await page.getByText('Show the figures for each day').click();
    await expect(page.getByRole('table')).toBeVisible();
  },
};

const openReport = async (page: Page, name: string) => {
  await page.getByRole('tab', { name: 'Reports' }).click();
  await page.getByRole('button', { name: new RegExp(`^${name}`) }).click();
  await expect(page.getByRole('heading', { name })).toBeFocused();
  await expect(page.getByRole('table', { name })).toBeVisible();
};

const SCREENS: Screen[] = [
  {
    name: 'sign-in',
    signedIn: false,
    open: async (page) => {
      await expect(page.getByLabel('User name')).toBeVisible();
    },
  },
  { name: 'the code', signedIn: false, open: askForCode },
  {
    name: 'a code that is refused',
    signedIn: false,
    open: async (page) => {
      await askForCode(page);
      await page.getByLabel('Code').fill('000000');
      await page.getByRole('button', { name: 'Sign in' }).click();
      await expect(page.getByRole('alert')).toBeVisible();
    },
  },
  {
    name: 'turned away by the sign-in in front of the address',
    signedIn: false,
    // Cloudflare Access, once its sign-in has run out: nothing of HC360's in the answer (src/lib/gateway.ts).
    answers: { 'POST /api/v1/auth/refresh': new Response('Unauthorized', { status: 401 }) },
    open: async (page) => {
      await expect(page.getByRole('alert')).toBeVisible();
      await expect(page.getByRole('button', { name: 'Open again' })).toBeFocused();
    },
  },
  FIGURES,
  {
    name: 'the list of reports',
    signedIn: true,
    open: async (page) => {
      await page.getByRole('tab', { name: 'Reports' }).click();
      await expect(page.getByRole('button', { name: /^OP census/ })).toBeVisible();
    },
  },
  {
    name: 'a report with bars, filters and rows to open',
    signedIn: true,
    open: (page) => openReport(page, 'OP census'),
  },
  {
    name: 'a report by day, for dates chosen',
    signedIn: true,
    open: async (page) => {
      await openReport(page, 'Daily revenue');
      await page.getByRole('combobox', { name: 'Period' }).selectOption('Custom dates');
      await expect(page.getByLabel('From')).toBeVisible();
    },
  },
  {
    name: 'the monthly report, given alone',
    signedIn: true,
    answers: { 'GET /api/v1/executive/access': MONTHLY_ONLY },
    open: async (page) => {
      await expect(page.getByRole('heading', { name: 'In-patients (IPD)' })).toBeVisible();
      await expect(page.getByRole('tab')).toHaveCount(0);
    },
  },
];

/** Opens the built dashboard in `theme`, its API answered from the fixtures. */
async function open(page: Page, theme: BrowserTheme, screen: Screen) {
  const answers: FakeAnswers = {
    'POST /api/v1/auth/refresh': screen.signedIn ? signedIn() : problem(401, 'Sign in again'),
    'POST /api/v1/auth/login': { mfaRequired: true, challengeId: 'challenge-1' },
    'POST /api/v1/auth/mfa': problem(400, 'The code is incorrect.'),
    ...ANSWERS,
    'GET /api/v1/executive/kpis': EVERY_CARD,
    ...screen.answers,
  };
  const server = createFakeFetch(answers);
  await prepareTheme(page, theme, 'device');
  await serveFakeApi(page, server.fetch);
  await page.goto('/executive/');
  await screen.open(page);
  // Off what was pressed last: the line Fluent draws under a tab the pointer is on is one axe cannot judge the text over.
  await page.mouse.move(0, 0);
  await page.waitForLoadState('networkidle');
  return { ...server, answers };
}

/**
 * With the device's high contrast on, the browser paints the reader's own system colours over the page's, and axe reads
 * the page's colours rather than those painted, so its contrast figures mean nothing there. Target sizes and focus are
 * checked as in the other themes.
 */
const checksFor = (theme: BrowserTheme): ScreenCheckOptions => ({
  focus: { from: 'top' },
  ...(theme === 'high-contrast'
    ? {
        skip: {
          'color-contrast':
            "forced colours: the browser paints the device's system colours, which axe does not read (see pages.spec.ts)",
        },
      }
    : {}),
});

/** Nothing is wider than the window: a phone would scroll the page sideways. */
async function expectNoSidewaysScroll(page: Page) {
  const { scroll, window: width } = await page.evaluate(() => ({
    scroll: document.documentElement.scrollWidth,
    window: document.documentElement.clientWidth,
  }));
  expect(scroll, 'the width of the page, against the window').toBeLessThanOrEqual(width);
}

/**
 * The charts can be seen, in high contrast too: no line or shape has the colour of what is behind it. Icons take the
 * colour of the text around them (`currentColor`), which the browser repaints with it, so they are left out.
 */
async function expectDrawingsShow(page: Page) {
  const hidden = await page.evaluate(() => {
    const surfaceBehind = (shape: Element) => {
      for (let node = shape.parentElement; node; node = node.parentElement) {
        const { backgroundColor } = getComputedStyle(node);
        if (backgroundColor.startsWith('rgb(')) {
          return backgroundColor;
        }
      }
      return 'rgb(255, 255, 255)';
    };
    return [...document.querySelectorAll('main svg :is(path, line, circle):not([fill="currentColor"])')]
      .filter((shape) => {
        const { stroke, fill } = getComputedStyle(shape);
        const paints = [stroke, fill].filter((paint) => paint !== 'none');
        return paints.every((paint) => paint === surfaceBehind(shape));
      })
      .map((shape) => shape.outerHTML.slice(0, 120));
  });
  expect(hidden, 'drawings that cannot be seen').toEqual([]);
}

for (const theme of BROWSER_THEMES) {
  test.describe(`phone, ${theme === 'high-contrast' ? 'high contrast (forced colours)' : `${theme} theme`}`, () => {
    test.use({ viewport: PHONE, isMobile: true, hasTouch: true });

    for (const screen of SCREENS) {
      test(screen.name, async ({ page }, testInfo) => {
        const server = await open(page, theme, screen);
        await expectNoSidewaysScroll(page);
        await expectDrawingsShow(page);
        await expectAccessibleScreen(page, testInfo, checksFor(theme));
        expect(server.unanswered, 'requests without a canned answer').toEqual([]);
      });
    }
  });
}

test('on a phone, choosing a figure brings its daily trend into view', async ({ page }) => {
  await page.setViewportSize(PHONE);
  await open(page, 'light', FIGURES);
  await page.evaluate(() => window.scrollTo(0, 0));
  const chart = page.getByRole('img', { name: /by day/ });
  await expect(chart).not.toBeInViewport();
  await page.getByRole('button', { name: /^Lab turnaround/ }).click();
  await expect(page.getByRole('img', { name: /^Lab turnaround by day/ })).toBeInViewport({ ratio: 1 });
});

test('once the sign-in in front of the address has run out, the page can be opened again', async ({ page }) => {
  await page.setViewportSize(PHONE);
  const server = await open(page, 'light', FIGURES);
  // Sent on to a sign-in page on another site, as Cloudflare Access does with a request it does not know for a page's own.
  server.answers['GET /api/v1/executive/kpis'] = new Response(null, {
    status: 302,
    headers: { location: 'https://hospital.access.test/cdn-cgi/access/login' },
  });
  await page.getByRole('button', { name: 'Read the figures again' }).click();
  await expect(page.getByRole('alert')).toContainText('Your sign-in to this address has run out.');
  await expect(page.getByRole('button', { name: /^OP visits/ })).toHaveCount(0);

  server.answers['GET /api/v1/executive/kpis'] = EVERY_CARD;
  await page.getByRole('button', { name: 'Open again' }).click();
  await expect(page.getByRole('button', { name: /^OP visits\s*2,480/ })).toBeVisible();
});

test.describe('computer, light theme', () => {
  test.use({ viewport: COMPUTER });

  for (const screen of SCREENS) {
    test(screen.name, async ({ page }, testInfo) => {
      const server = await open(page, 'light', screen);
      await expectNoSidewaysScroll(page);
      await expectAccessibleScreen(page, testInfo, checksFor('light'));
      expect(server.unanswered, 'requests without a canned answer').toEqual([]);
    });
  }
});
