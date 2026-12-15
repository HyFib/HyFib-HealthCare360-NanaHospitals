import { defineConfig, devices } from '@playwright/test';

// Every staff screen at every window size it is drawn in (apps/staff/fit/fit.spec.ts): `pnpm test:fit`. The staff app
// is built and served as for the accessibility checks (playwright.config.ts), with canned data and no HC360 Server.
// Run with the CI runner's fonts, as wide as Segoe UI's (FONTCONFIG_FILE="$PWD/a11y/fonts.conf"); in CI the screens
// are split into parts (--shard) on runners of their own.

const STAFF = 'http://127.0.0.1:5382';

export default defineConfig({
  testDir: 'apps/staff/fit',
  testMatch: '*.spec.ts',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  workers: process.env.CI ? 2 : 3,
  timeout: 120_000,
  expect: { timeout: 20_000 },
  reporter: process.env.CI
    ? [['list'], ['html', { open: 'never', outputFolder: 'playwright-report' }]]
    : [['list'], ['html', { open: 'on-failure', outputFolder: 'playwright-report' }]],
  use: {
    ...devices['Desktop Chrome'],
    baseURL: STAFF,
    locale: 'en-IN',
    timezoneId: 'Asia/Kolkata',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  webServer: {
    command:
      'pnpm --filter @hc360/staff exec vite build --outDir dist --emptyOutDir --logLevel warn && ' +
      'pnpm --filter @hc360/staff exec vite preview --outDir dist --host 127.0.0.1 --port 5382 --strictPort',
    url: `${STAFF}/`,
    reuseExistingServer: !process.env.CI,
    timeout: 300_000,
  },
});
