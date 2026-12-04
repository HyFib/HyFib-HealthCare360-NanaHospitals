import { evidence, expect, test } from '../../lib/fixtures.mjs';
import { openConsultation } from './helpers.mjs';

// Role refusals: a role that does not hold a permission has no menu item, is refused on the direct address by the screen,
// and gets 403 from the API. Home pages must load without refused widget calls.

const refusal = /don't have access|do not have permission/i;

const screens = [
  { role: 'frontoffice', url: '/pharmacy/queue', menu: 'Pharmacy' },
  { role: 'lab', url: '/pharmacy/queue', menu: 'Pharmacy' },
  { role: 'billing', url: '/lab', menu: 'Laboratory' },
  { role: 'nurse', url: '/billing', menu: 'Billing' },
  { role: 'pharmacist', url: '/billing/shifts', menu: 'Billing' },
  { role: 'frontoffice', url: '/emr', menu: 'Consultation' },
];

for (const { role, url, menu } of screens) {
  test(`role refusal: ${role} has no "${menu}" menu item and is refused at ${url}`, async ({ staff }) => {
    const page = await staff(role);
    await page.goto(url);
    await expect(page.getByRole('navigation').first()).toBeVisible();
    await expect(page.getByRole('navigation').getByRole('link', { name: menu, exact: true })).toHaveCount(0);
    await expect(page.getByText(refusal).first()).toBeVisible();
  });
}

test('role refusal: the API answers 403 to roles that do not hold the permission', async ({ api }) => {
  const frontoffice = await api('frontoffice');
  const doctor = await api('doctor');
  const { patient, encounter } = await openConsultation({ frontoffice, doctor });
  const fake = '00000000-0000-0000-0000-000000000001';
  const cases = [
    ['frontoffice', 'GET', `/api/v1/emr/encounters/${encounter.id}`],
    ['frontoffice', 'GET', `/api/v1/emr/patients/${patient.id}/summary`],
    ['frontoffice', 'POST', `/api/v1/clinical/prescriptions/${fake}/sign`, {}],
    ['nurse', 'POST', `/api/v1/clinical/prescriptions/${fake}/sign`, {}],
    ['billing', 'GET', `/api/v1/emr/encounters/${encounter.id}`],
    ['pharmacist', 'GET', `/api/v1/emr/encounters/${encounter.id}`],
    ['pharmacist', 'POST', '/api/v1/billing/receipts', {}],
    ['lab', 'POST', `/api/v1/lab/reports/${fake}/release`, {}],
    ['lab', 'POST', '/api/v1/lab/results/verify', {}],
    ['lab', 'GET', '/api/v1/pharmacy/queue'],
    ['billing', 'GET', '/api/v1/pharmacy/queue'],
    ['nurse', 'GET', '/api/v1/billing/shifts/current'],
    ['doctor', 'GET', '/api/v1/billing/shifts/current'],
    ['frontoffice', 'GET', '/api/v1/admin/users'],
    ['doctor', 'GET', '/api/v1/admin/users'],
  ];
  const seen = [];
  for (const [role, method, path, body] of cases) {
    const res = await (await api(role)).fetch(method, path, body);
    seen.push({ role, method, path, status: res.status() });
  }
  await evidence('api-refusals.json', seen);
  expect(seen.filter((s) => s.status !== 403)).toEqual([]);
});

const roles = ['frontoffice', 'doctor', 'nurse', 'lab', 'pharmacist', 'billing', 'hospitaladmin'];
for (const role of roles) {
  test(`role home: the ${role} home page loads without refused widget calls`, async ({ staff }) => {
    const page = await staff(role);
    const refused = [];
    page.on('response', (r) => {
      if (r.status() >= 400 && r.url().includes('/api/')) refused.push(`${r.status()} ${new URL(r.url()).pathname}`);
    });
    await page.goto('/');
    await page.waitForLoadState('networkidle');
    await evidence('refused-widget-calls.json', refused);
    expect(refused).toEqual([]);
  });
}
