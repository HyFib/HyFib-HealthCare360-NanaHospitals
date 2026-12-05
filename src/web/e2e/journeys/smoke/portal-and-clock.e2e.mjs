import { expect, istAt, test } from '../../lib/fixtures.mjs';

// The harness's own checks (README.md): a patient signs in to the portal with the code the server queued for their
// phone, and the hospital's clock moves the server, its database and the browser together.

test('a patient signs in to the portal with the code the server sent to their phone', async ({ patient, db }) => {
  const { phone, uhid } = db.one(`select phone, uhid from patients.patients where full_name = 'Lakshmi Narayanan'`);
  const page = await patient(phone);
  await expect(page).toHaveURL(/\/portal\//);
  await expect(page.getByRole('navigation', { name: 'Main', exact: true })).toBeVisible();
  // A number not yet confirmed on the record shows the record only once the patient proves it is theirs.
  await expect(page.getByRole('heading', { name: 'Confirm your details' })).toBeVisible();
  await page.getByRole('radio', { name: 'UHID' }).check();
  await page.getByRole('textbox').first().fill(uhid);
  await page.getByRole('button', { name: 'Confirm' }).click();
  await expect(page.getByText('Lakshmi').first()).toBeVisible();
});

test('the hospital clock moves the server, its database and the browser together', async ({ staff, clock, db }) => {
  const target = istAt(await clock.now(), 1, '10:00');
  await clock.moveTo(target);
  expect(Math.abs(new Date(db.value('select now()')).getTime() - target.getTime())).toBeLessThan(10_000);

  const page = await staff('frontoffice');
  const day = new Intl.DateTimeFormat('en-GB', {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: 'Asia/Kolkata',
  }).format(target);
  await expect(page.getByText(day).first()).toBeVisible();
  expect(Math.abs((await page.evaluate(() => Date.now())) - target.getTime())).toBeLessThan(60_000);
});
