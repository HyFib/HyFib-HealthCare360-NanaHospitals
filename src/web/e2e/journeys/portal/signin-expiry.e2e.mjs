import { evidence, expect, test } from '../../lib/fixtures.mjs';
import { askForCode, giveCode, openPortal, registerPatientApi } from './helpers.mjs';

// PP-01: a sign-in code lives five minutes. The hospital's clock moves in this file, so each scenario asks for a code at
// the time it needs.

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

const sessionsOf = (db, phone) =>
  Number(
    db.value(
      `select count(*) from identity.user_sessions s join identity.users u on u.id = s.user_id where u.phone = :'phone'`,
      { phone: `+91${phone}` },
    ),
  );

test('PP-01: a code given four minutes after it was sent still signs the patient in', async ({
  api,
  browser,
  instance,
  db,
  clock,
}) => {
  const person = await registerPatientApi(await api('frontoffice'));
  const page = await openPortal(browser, instance, kept);
  const asked = await askForCode(page, db, person.phone);
  await clock.advance(4 * 60_000);
  expect(new Date(await clock.now()) < new Date(asked.challenge.expires_at)).toBe(true);
  const answer = await giveCode(page, asked.code);
  expect(answer.status).toBe(200);
  await page.waitForURL((url) => !url.pathname.endsWith('/sign-in'));
  expect(sessionsOf(db, person.phone)).toBe(1);
});

test('PP-01: a code given after its five minutes is refused, and nobody is signed in (the clock moves, so this goes last)', async ({
  api,
  browser,
  instance,
  db,
  clock,
}) => {
  const person = await registerPatientApi(await api('frontoffice'));
  const page = await openPortal(browser, instance, kept);
  const asked = await askForCode(page, db, person.phone);
  expect(asked.code).toMatch(/^\d{6}$/);
  await clock.moveTo(new Date(new Date(asked.challenge.expires_at).getTime() + 60_000));
  const answer = await giveCode(page, asked.code);
  await evidence('expired.json', answer);
  expect(answer.status).toBeGreaterThanOrEqual(400);
  expect(answer.status).toBeLessThan(500);
  expect(answer.body).toContain('challenge_expired');
  await expect(page.getByText('This code has expired or was used too many times.')).toBeVisible();
  await expect(page).toHaveURL(/sign-in/);
  const challenge = db.one(`select consumed_at from identity.auth_challenges where id = :'id'`, {
    id: asked.challenge.id,
  });
  expect(challenge.consumed_at, 'the right code was not accepted').toBeNull();
  expect(sessionsOf(db, person.phone)).toBe(0);
});
