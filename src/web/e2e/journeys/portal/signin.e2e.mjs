import { evidence, expect, test, uniquePhone } from '../../lib/fixtures.mjs';
import {
  askForCode,
  confirmWithUhid,
  giveCode,
  openPortal,
  registerPatientApi,
  settled,
  wrongCodeFor,
} from './helpers.mjs';

// PP-01 and SEC-06 (ASVS L2): sign-in by mobile one-time code. Each scenario asks for one code, and the portal's
// address allows five requests in 15 minutes, so a file holds no more than five.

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

test('PP-01: a registered patient signs in with the code sent to their mobile, and the code works once', async ({
  api,
  browser,
  instance,
  db,
  clock,
}) => {
  const started = await clock.now();
  const person = await registerPatientApi(await api('frontoffice'));
  const page = await openPortal(browser, instance, kept);
  let asked;

  await test.step('the patient types their mobile number and the server queues a six-digit code for it', async () => {
    asked = await askForCode(page, db, person.phone);
    await evidence('challenge.json', { ...asked, code: '(kept in the outbox)' });
    expect(asked.status).toBe(200);
    expect(asked.code).toMatch(/^\d{6}$/);
    const messages = db.outbox({ since: started }).filter((m) => m.payload.to === `+91${person.phone}`);
    expect(messages).toHaveLength(1);
    expect(messages[0].type).toBe('notify.sms');
    expect(messages[0].payload.templateKey).toBe('auth.otp');
    expect(messages[0].payload.values.minutes).toBe('5');
    // The code is kept hashed, never as typed; the challenge lives five minutes.
    expect(asked.challenge.kind).toBe('Otp');
    expect(asked.challenge.consumed_at).toBeNull();
    expect(JSON.stringify(asked.challenge)).not.toContain(asked.code);
    const life = new Date(asked.challenge.expires_at) - new Date(asked.challenge.created_at);
    expect(life).toBe(5 * 60_000);
    await expect(page.getByRole('heading', { name: 'Enter the code' })).toBeVisible();
    await expect(page.getByText(/We sent a 6-digit code by SMS to \+91\*+\d{4}/)).toBeVisible();
    expect(asked.body.maskedPhone).not.toContain(person.phone);
  });

  await test.step('the right code signs the patient in, and the code is used up', async () => {
    const answer = await giveCode(page, asked.code);
    expect(answer.status).toBe(200);
    await expect(page).toHaveURL(/\/portal\/home/);
    const challenge = db.one(`select * from identity.auth_challenges where id = :'id'`, { id: asked.challenge.id });
    expect(challenge.consumed_at).not.toBeNull();
    const user = db.one(`select * from identity.users where phone = :'phone'`, { phone: `+91${person.phone}` });
    expect(user.type).toBe('Patient');
    // A number nobody has verified shows the record only once the patient proves it is theirs: the UHID.
    expect(user.patient_id, 'no record is shown before the confirmation').toBeNull();
    await confirmWithUhid(page, person.uhid);
    expect(
      db.value(`select patient_id from identity.users where phone = :'phone'`, { phone: `+91${person.phone}` }),
      'the confirmed record is the account',
    ).toBe(person.id);
    expect(sessionsOf(db, person.phone)).toBe(1);
    const events = db.audit({ since: started }).filter((e) => e.user_name === user.user_name);
    await evidence('audit.json', events);
    expect(events.length, 'the sign-in is on the audit trail').toBeGreaterThan(0);
  });

  await test.step('the same code, given again for the same challenge, is refused and signs no one in', async () => {
    const again = await openPortal(browser, instance, kept);
    // The server answers the request with the challenge already used, as a page left open on it would hold.
    await again.route('**/api/v1/auth/otp/request', (route) =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          challengeId: asked.challenge.id,
          expiresAt: new Date(Date.now() + 240_000).toISOString(),
          maskedPhone: asked.body.maskedPhone,
        }),
      }),
    );
    await again.goto('/portal/sign-in');
    const number = again.locator('input[autocomplete="tel-national"]');
    await number.fill(person.phone);
    await number.press('Enter');
    await expect(again.getByRole('heading', { name: 'Enter the code' })).toBeVisible();
    const answer = await giveCode(again, asked.code);
    await evidence('replay.json', answer);
    expect([400, 401, 403, 410, 422]).toContain(answer.status);
    await expect(again.getByText('This code has expired or was used too many times.')).toBeVisible();
    await expect(again).toHaveURL(/sign-in/);
    expect(sessionsOf(db, person.phone), 'no second session').toBe(1);
  });
});

test('PP-01: a wrong code is refused, and after five wrong tries even the right code is refused', async ({
  api,
  browser,
  instance,
  db,
}) => {
  const person = await registerPatientApi(await api('frontoffice'));
  const page = await openPortal(browser, instance, kept);
  const asked = await askForCode(page, db, person.phone);
  expect(asked.code).toMatch(/^\d{6}$/);
  const wrong = wrongCodeFor(asked.code);

  await test.step('a wrong code is refused with the portal saying so, and nobody is signed in', async () => {
    const answer = await giveCode(page, wrong);
    expect(answer.status).toBeGreaterThanOrEqual(400);
    expect(answer.status).toBeLessThan(500);
    await expect(page.getByText('That code is not right.')).toBeVisible();
    await expect(page).toHaveURL(/sign-in/);
    const challenge = db.one(`select attempts, consumed_at from identity.auth_challenges where id = :'id'`, {
      id: asked.challenge.id,
    });
    expect(challenge.attempts).toBe(1);
    expect(challenge.consumed_at).toBeNull();
    expect(sessionsOf(db, person.phone)).toBe(0);
  });

  await test.step('four more wrong codes use up the five tries', async () => {
    for (let n = 2; n <= 5; n++) {
      const answer = await giveCode(page, wrong);
      expect(answer.status, `try ${n}`).toBeGreaterThanOrEqual(400);
      expect(
        db.value(`select attempts from identity.auth_challenges where id = :'id'`, { id: asked.challenge.id }),
      ).toBe(n);
    }
  });

  await test.step('then the right code is refused too: the code is dead', async () => {
    const answer = await giveCode(page, asked.code);
    await evidence('after-five.json', answer);
    expect(answer.status).toBeGreaterThanOrEqual(400);
    expect(answer.status).toBeLessThan(500);
    await expect(page).toHaveURL(/sign-in/);
    const challenge = db.one(`select attempts, consumed_at from identity.auth_challenges where id = :'id'`, {
      id: asked.challenge.id,
    });
    expect(challenge.consumed_at, 'the right code was not accepted').toBeNull();
    expect(challenge.attempts, 'tries beyond the fifth are not judged').toBe(5);
    expect(sessionsOf(db, person.phone)).toBe(0);
    await expect(page.getByText('This code has expired or was used too many times.')).toBeVisible();
  });
});

test('PP-01, SEC-06: an unknown mobile is answered as a known one is, creates no patient record, and sees no records', async ({
  api,
  browser,
  instance,
  db,
  clock,
}) => {
  const started = await clock.now();
  const phone = uniquePhone();
  const page = await openPortal(browser, instance, kept);
  let patientsBefore;
  expect(db.value(`select count(*) from patients.patients where phone = :'phone'`, { phone: `+91${phone}` })).toBe(0);
  const asked = await askForCode(page, db, phone);
  await test.step('the answer for a number the hospital does not know is the answer for one it does', async () => {
    const person = await registerPatientApi(await api('frontoffice'));
    const other = await openPortal(browser, instance, kept);
    const knownAsked = await askForCode(other, db, person.phone);
    expect(asked.status, 'no refusal that tells the number is unknown').toBe(200);
    expect(knownAsked.status).toBe(200);
    expect(Object.keys(asked.body).sort()).toEqual(Object.keys(knownAsked.body).sort());
    expect(asked.body.maskedPhone.replace(/\d/g, 'd')).toBe(knownAsked.body.maskedPhone.replace(/\d/g, 'd'));
    // The code lasts five minutes from when the server made it, for a number it does not know as for one it does. It is
    // timed from the challenge the server recorded: timed from before the page loaded, a slow browser ate the margin.
    const lifetime = (a) => new Date(a.body.expiresAt).getTime() - new Date(a.challenge.created_at).getTime();
    expect(Math.abs(lifetime(asked) - 5 * 60_000), 'the code lasts five minutes').toBeLessThan(1_000);
    expect(Math.abs(lifetime(knownAsked) - 5 * 60_000)).toBeLessThan(1_000);
    expect(new Date(asked.challenge.created_at).getTime()).toBeGreaterThanOrEqual(new Date(started).getTime());
    await expect(page.getByRole('heading', { name: 'Enter the code' })).toBeVisible();
    await expect(other.getByRole('heading', { name: 'Enter the code' })).toBeVisible();
    await expect(page.getByText('not registered')).toHaveCount(0);
    patientsBefore = Number(db.value(`select count(*) from patients.patients`));
  });

  await test.step('the code sent is for that number, and no patient record exists for it', async () => {
    const sms = db.outbox({ since: started }).filter((m) => m.payload.to === `+91${phone}`);
    await evidence(
      'outbox.json',
      sms.map((m) => ({ type: m.type, template: m.payload.templateKey })),
    );
    expect(sms.every((m) => m.payload.templateKey === 'auth.otp')).toBe(true);
    expect(db.value(`select count(*) from patients.patients where phone = :'phone'`, { phone: `+91${phone}` })).toBe(0);
    expect(Number(db.value(`select count(*) from patients.patients`))).toBe(patientsBefore);
  });

  await test.step('signing in with the code shows no patient and no record of anyone', async () => {
    const answer = await giveCode(page, asked.code);
    expect(answer.status).toBe(200);
    await page.waitForURL((url) => !url.pathname.endsWith('/sign-in'));
    const text = await page.locator('body').innerText();
    await evidence('after-sign-in.txt', text);
    const user = db.one(`select * from identity.users where phone = :'phone'`, { phone: `+91${phone}` });
    expect(user.patient_id, 'the account is attached to no patient').toBeNull();
    for (const name of db.rows(`select split_part(full_name, ' ', 1) as n from patients.patients limit 40`))
      expect(text).not.toContain(name.n);
    expect(Number(db.value(`select count(*) from patients.patients`)), 'signing in registers nobody').toBe(
      patientsBefore,
    );
    // No records: reports, prescriptions and appointments are empty for them.
    for (const path of ['reports', 'prescriptions', 'appointments?tab=past']) {
      await page.goto(`/portal/${path}`);
      await settled(page);
      await expect(
        page.locator('main a[href*="/portal/reports/"], main a[href*="/portal/prescriptions/"]'),
      ).toHaveCount(0);
    }
  });
});
