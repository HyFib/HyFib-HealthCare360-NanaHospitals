import { evidence, expect, test } from '../../lib/fixtures.mjs';
import { openConsultation, registerPatient } from './helpers.mjs';

// Role refusals: a role that does not hold a permission has no menu item, is refused on the direct address by the screen,
// and gets 403 from the API. Home pages make no refused call of their own.

const refusal = /don't have access|do not have permission/i;

/** The staff app's menu. Its items are buttons (Fluent's NavItem without an address), not links. */
const menu = (page) => page.getByRole('navigation', { name: 'Main navigation' });
const menuItem = (page, name) => menu(page).getByRole('button', { name, exact: true });

/**
 * Where the menu leads under `module`, for the signed-in role, from the home page. A module the role may open nothing of
 * is not there. One it may open one screen of is a single item, which goes to that screen. One with more opens to show
 * the screens by name.
 */
async function menuUnder(page, module) {
  await page.goto('/');
  await expect(menuItem(page, 'Home')).toBeVisible();
  const item = menuItem(page, module);
  if ((await item.count()) === 0) return { shown: false };
  const expanded = await item.getAttribute('aria-expanded');
  if (expanded === null) {
    await item.click();
    await page.waitForURL((url) => url.pathname !== '/');
    return { shown: true, goesTo: new URL(page.url()).pathname };
  }
  if (expanded === 'false') await item.click();
  await expect(item).toHaveAttribute('aria-expanded', 'true');
  const names = await menu(page).getByRole('button').allInnerTexts();
  return { shown: true, screens: names.map((name) => name.trim()) };
}

const offers = (seen, screen, url) => seen.goesTo === url || (seen.screens ?? []).includes(screen);

const screens = [
  {
    role: 'frontoffice',
    url: '/pharmacy/queue',
    module: 'Pharmacy',
    screen: 'Dispensing record',
    holder: 'pharmacist',
  },
  { role: 'lab', url: '/pharmacy/queue', module: 'Pharmacy', screen: 'Dispensing record', holder: 'pharmacist' },
  { role: 'billing', url: '/lab', module: 'Laboratory', screen: 'Lab overview', holder: 'lab' },
  { role: 'nurse', url: '/billing', module: 'Billing', screen: 'Cashier desk', holder: 'billing' },
  // The pharmacist keeps the pharmacy's GST e-invoices, under Billing; the cashier's shifts are not theirs.
  { role: 'pharmacist', url: '/billing/shifts', module: 'Billing', screen: 'Cash shifts', holder: 'billing' },
  { role: 'frontoffice', url: '/emr', module: "Doctor's desk", screen: 'My worklist', holder: 'doctor' },
];

// "Not offered" proves something only if the same check finds the screen for a role that holds it.
for (const { module, screen, url, holder } of new Map(screens.map((s) => [s.url, s])).values()) {
  test(`role menu: ${holder} is offered "${screen}" under "${module}"`, async ({ staff }) => {
    const page = await staff(holder);
    const seen = await menuUnder(page, module);
    await evidence('menu.json', seen);
    expect(offers(seen, screen, url)).toBe(true);
  });
}

for (const { role, url, module, screen } of screens) {
  test(`role refusal: ${role} is not offered "${screen}" and is refused at ${url}`, async ({ staff }) => {
    const page = await staff(role);
    const seen = await menuUnder(page, module);
    await evidence('menu.json', seen);
    expect(offers(seen, screen, url), `the menu offers ${screen}`).toBe(false);
    await page.goto(url);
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

// Every role that meets patients finds them in the top bar's search box. A pharmacy login that found "no patients"
// while the front office found them was a role without "Search and view patient demographics" (patients.read).
const patientFacing = ['frontoffice', 'doctor', 'nurse', 'lab', 'pharmacist', 'billing'];
test('role search: each patient-facing role finds a registered patient in the main search box', async ({
  api,
  staff,
}) => {
  const patient = await registerPatient(await api('frontoffice'));
  const found = [];
  for (const role of patientFacing) {
    const page = await staff(role);
    await page.getByRole('button', { name: /Search patients or screens/ }).click();
    const palette = page.getByRole('dialog', { name: 'Search' });
    await palette.getByRole('combobox').fill(patient.lastName);
    const option = palette.getByRole('option', { name: new RegExp(patient.uhid) });
    await expect(option, `${role} finds ${patient.uhid}`).toBeVisible();
    found.push(role);
    await page.keyboard.press('Escape');
  }
  await evidence('patient-search.json', { uhid: patient.uhid, found });
});

// Two kinds of refused call on a home page are the product's design, not a widget asking for what its role lacks:
// - the offline copy (lib/offline/offlineCopy.ts) asks for the downtime pack and three worklists whatever the role, and
//   skips any it is refused ("each taken only when the user may open it (a 403 or 404 is skipped)");
// - "My HR" asks for the user's employee record, and the demo accounts are linked to none (403 hr.self.not_linked),
//   which the widget expects.
// A widget that called one of the offline copy's addresses without the permission would be excused here too.
const OFFLINE_COPY = new Set([
  '/api/v1/downtime/pack/latest',
  '/api/v1/emr/worklist',
  '/api/v1/lab/worklist',
  '/api/v1/radiology/reporting-worklist',
]);

function excuse(status, path, code) {
  if (status === 403 && OFFLINE_COPY.has(path)) return 'offline copy';
  if (status === 403 && path === '/api/v1/hr/me/profile' && code === 'hr.self.not_linked') return 'not linked to HR';
  return null;
}

const roles = ['frontoffice', 'doctor', 'nurse', 'lab', 'pharmacist', 'billing', 'hospitaladmin'];
for (const role of roles) {
  test(`role home: the ${role} home page makes no refused call of its own`, async ({ staff }) => {
    const page = await staff(role);
    // The page signed in on is answered before listening: the reload would leave its answers unreadable.
    await page.waitForLoadState('networkidle');
    const answers = [];
    page.on('response', (r) => {
      const path = new URL(r.url()).pathname;
      if (r.status() < 400 || !path.startsWith('/api/')) return;
      answers.push(
        r.text().then(
          (text) => {
            let code = null;
            try {
              code = JSON.parse(text).code ?? null;
            } catch {
              // Not a problem document: no code.
            }
            return { status: r.status(), path, code, excused: excuse(r.status(), path, code) };
          },
          () => ({ status: r.status(), path, code: null, unreadable: true, excused: null }),
        ),
      );
    });
    await page.goto('/');
    await expect(menuItem(page, 'Home')).toBeVisible();
    await page.waitForLoadState('networkidle');
    const refused = await Promise.all(answers);
    await evidence('refused-calls.json', refused);
    expect(refused.filter((r) => !r.excused)).toEqual([]);
  });
}
