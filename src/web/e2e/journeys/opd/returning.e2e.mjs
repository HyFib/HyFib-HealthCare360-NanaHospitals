import { expect, test } from '../../lib/fixtures.mjs';
import { registerPatientApi } from './helpers.mjs';

// A patient who has been here before is found, not registered a second time.

test('FO-01, FO-02, PMS-01: a returning patient is found by UHID and by mobile', async ({ staff, api }) => {
  const frontoffice = await api('frontoffice');
  const patient = await registerPatientApi(frontoffice);
  const desk = await staff('frontoffice');
  for (const [how, term] of [
    ['UHID', patient.uhid],
    ['mobile number', patient.phone],
  ]) {
    await test.step(`search by ${how}`, async () => {
      await desk.goto('/patients');
      await desk.getByRole('searchbox', { name: 'Search patients' }).fill(term);
      // The search reaches the address 300 ms after the typing, and a row clicked before then is lost: the search's
      // own navigation replaces the click's (docs/reviews/FIXES-2026-12-05.md, "Findings outside the twelve"). A
      // person sees the list settle before choosing a row; the test waits for the search to apply.
      await expect(desk).toHaveURL(/[?&]q=/);
      const row = desk.getByRole('table', { name: 'Patients' }).getByRole('row').filter({ hasText: patient.uhid });
      await expect(row).toHaveCount(1);
      await expect(row).toContainText(patient.fullName);
      await row.click();
      await desk.waitForURL(new RegExp(`/patients/${patient.id}`));
      await expect(desk.getByText(patient.fullName).first()).toBeVisible();
      await expect(desk.getByText(patient.uhid).first()).toBeVisible();
    });
  }
});

test('FO-02: registering the same person again gives the duplicate warning and no second record unless it is a different person', async ({
  staff,
  api,
  db,
}) => {
  const frontoffice = await api('frontoffice');
  const patient = await registerPatientApi(frontoffice, { gender: 'Female', ageYears: 41 });
  const countOf = () =>
    Number(db.value(`select count(*) from patients.patients where phone = :'p'`, { p: `+91${patient.phone}` }));
  expect(countOf()).toBe(1);

  const desk = await staff('frontoffice');
  await desk.goto('/patients/register');
  await desk.getByLabel('First name').fill(patient.first);
  await desk.getByLabel('Last name / surname').fill(patient.last);
  await desk.getByRole('radio', { name: 'Female' }).check();
  await desk.getByRole('radio', { name: 'Age only' }).check();
  await desk.getByRole('spinbutton', { name: 'Years' }).fill('41');
  await desk.getByLabel('Mobile number').fill(patient.phone);
  await desk.getByRole('button', { name: 'Register and issue UHID' }).click();

  const warning = desk.getByRole('dialog', { name: 'This patient may already be registered' });
  await expect(warning, 'the duplicate warning').toBeVisible();
  await expect(warning).toContainText(patient.uhid);
  expect(countOf(), 'nothing is registered while the warning is up').toBe(1);
  await expect(warning.getByRole('button', { name: "It's a different person, register" })).toBeDisabled();
  await warning.getByRole('button', { name: 'Go back' }).click();
  expect(countOf(), 'going back registers no one').toBe(1);

  // A genuinely different person (a relative on the same mobile) is registered once the reason is given.
  await desk.getByRole('button', { name: 'Register and issue UHID' }).click();
  await expect(warning).toBeVisible();
  await warning.getByLabel('Why is this a different person?').fill('Her twin sister, the same mobile number');
  await warning.getByRole('button', { name: "It's a different person, register" }).click();
  await expect(desk.getByRole('dialog', { name: 'Patient registered' })).toBeVisible();
  expect(countOf(), 'the second person is registered').toBe(2);
  const rows = db.rows(`select uhid from patients.patients where phone = :'p' order by created_at`, {
    p: `+91${patient.phone}`,
  });
  expect(new Set(rows.map((r) => r.uhid)).size, 'each has a UHID of its own').toBe(2);
});
