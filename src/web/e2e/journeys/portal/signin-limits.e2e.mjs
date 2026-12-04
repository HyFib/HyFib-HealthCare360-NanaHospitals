import { evidence, expect, test } from '../../lib/fixtures.mjs';
import { askForCode, openPortal, registerPatientApi } from './helpers.mjs';

// SEC-06 (ASVS L2): rate limiting of one-time codes. The portal's address allows five requests in 15 minutes, so this
// file keeps to four.

const kept = [];

// eslint-disable-next-line no-empty-pattern -- Playwright reads a hook's fixtures from its first argument.
test.afterEach(async ({}, testInfo) => {
  for (const [index, context] of kept.splice(0).entries()) {
    if (testInfo.status !== testInfo.expectedStatus) {
      for (const [n, page] of context.pages().entries()) {
        const body = await page.screenshot().catch(() => null);
        if (body) await testInfo.attach(`portal-${index + 1}-${n + 1}.png`, { body, contentType: 'image/png' });
      }
    }
    await context.close().catch(() => undefined);
  }
});

test('SEC-06: a fourth code asked for one number within 15 minutes is refused', async ({
  api,
  browser,
  instance,
  db,
}) => {
  const person = await registerPatientApi(await api('frontoffice'));
  const page = await openPortal(browser, instance, kept);
  const answers = [];
  for (let n = 1; n <= 3; n++) {
    const asked = await askForCode(page, db, person.phone);
    answers.push(asked.status);
    expect(asked.status, `code ${n}`).toBe(200);
  }
  expect(db.sentCodes('auth.otp', `+91${person.phone}`)).toHaveLength(3);
  const fourth = await askForCode(page, db, person.phone);
  await evidence('fourth.json', { answers, fourth: { status: fourth.status, body: fourth.body } });
  expect([422, 429], 'refused as a rate limit').toContain(fourth.status);
  expect(JSON.stringify(fourth.body), 'named as a throttle').toContain('otp_throttled');
  expect(db.sentCodes('auth.otp', `+91${person.phone}`), 'no fourth code is sent').toHaveLength(3);
  expect(
    Number(
      db.value(`select count(*) from identity.auth_challenges where phone = :'phone'`, { phone: `+91${person.phone}` }),
    ),
  ).toBe(3);
  await expect(page.getByText('Too many codes were asked for.')).toBeVisible();
});
