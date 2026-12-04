import { evidence, expect, test } from '../../lib/fixtures.mjs';
import { labTestReceived } from './helpers.mjs';

// diagnostics-03: a lab user who may not open a restricted record must not be able to change its results either.
// Refused is 403, as the product refuses the sheet today, or a 404 that does not even say the record exists.
const REFUSED = [403, 404];

test('diagnostics-03: a lab user refused the restricted record cannot enter a result on it', async ({
  api,
  staff,
  db,
}) => {
  const made = await labTestReceived({ api, db }, { restrictAfter: true });
  await evidence('lab-order.json', made);
  expect(db.value(`select is_vip from patients.patients where id = :'p'`, { p: made.patient.id })).toBe(true);

  const lab = await api('lab');
  await test.step('the lab user is refused the result sheet', async () => {
    const sheet = await lab.fetch('GET', `/api/v1/lab/orders/${made.orderId}`);
    expect(REFUSED).toContain(sheet.status());
    const page = await staff('lab');
    await page.goto(`/lab/orders/${made.orderId}`);
    await expect(page.getByText(/restricted|not allowed|do not have permission/i).first()).toBeVisible();
  });

  const before = db.one(`select status, value_text from diagnostics.lab_results where id = :'r'`, { r: made.resultId });
  await test.step('entering a result on the same record is refused too', async () => {
    const entered = await lab.fetch('POST', '/api/v1/lab/results', {
      entries: [{ resultId: made.resultId, value: '99', remarks: null, organism: null }],
    });
    await evidence('enter-status.json', { status: entered.status(), body: await entered.text() });
    expect(REFUSED, `entering answered ${entered.status()}`).toContain(entered.status());
    const after = db.one(`select status, value_text from diagnostics.lab_results where id = :'r'`, {
      r: made.resultId,
    });
    expect(after).toEqual(before);
  });
});
