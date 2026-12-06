# The search-race probe of 6 December 2026

[FIXES-2026-12-06.md](FIXES-2026-12-06.md), "The probe", ran this file once on a server built from this round's code,
and once on the same server with main's 72 list pages. Two earlier versions, which clicked three times each way, the
first without the slow network, ran once on each too, and the report adds the three runs up. It is kept here, and not
under `src/web/e2e`, because it is a probe and not a journey: it takes about five minutes, and it slows the browser's
CPU and network on purpose.

To run it, save the code below as `src/web/e2e/journeys/opd/zz-search-race-probe.e2e.mjs`, with the server published
and the apps built into it as `src/web/e2e/README.md` ("Setting up") says, then:

```sh
cd src/web
export E2E_ROOT=/var/tmp/hc360-e2e E2E_SERVER=<the published server>   # as the README says
node e2e/run.mjs opd 3 --runs 1 --files zz-search-race-probe.e2e.mjs
```

It prints one `PROBE` line for each list and each click, and fails if any click lost its record. Delete the file
afterwards.

```js
import { expect, test } from '../../lib/fixtures.mjs';
import { billAndPayApi, bookAndCheckInApi, doctorConsultApi, registerPatientApi } from './helpers.mjs';

// A probe, kept in docs/reviews/FIXES-2026-12-06-probe.md and not as a journey: does a row clicked before a list's
// search applies (0.3 s after the typing stops) stay on the row's page? Three lists (Find patient, the pharmacy queue,
// the bills), four ways: clicked at once on a CPU slowed six times, ten times; and three times each, at once at full
// speed; at once on the slowed CPU and a slow network, where each request is held 0.4 s and nothing comes from the
// browser's cache; and (the control) once the search is in the address, on the slowed CPU.
//
// On main's pages the row was lost in some clicks and not in others, most often the first click of a list, and not at
// full speed: hence ten clicks on the slowed CPU, to compare how often.
//
// The row must be on screen before the search applies, as when a person sees it while typing: the list's first page, or
// else the list opened on the patient's UHID, with another search typed that finds the same row (a phone number, a
// prescription number, a bill number).

const SETTLE_MS = 15_000; // the record's page may take this long to open on a slowed CPU
const LATE_MS = 4_000; // and a write still pending then would land within this
const HELD_MS = 400; // the slow network: each request held a little longer than the pause

/** Holds each request of the page HELD_MS, as a slow link would. Routing a page also turns off its HTTP cache. */
async function holdBack(route) {
  await new Promise((resolve) => setTimeout(resolve, HELD_MS));
  await route.continue();
}

/**
 * The search in the address, read as the router reads it: a value that would read back as a number or another JSON value
 * is written in quotes (a phone number as q=%229000072343%22), so that it reads back as the text typed.
 */
function searchIn(url) {
  const raw = url.searchParams.get('q');
  if (raw === null) return null;
  try {
    return String(JSON.parse(raw));
  } catch {
    return raw;
  }
}

test('probe: a search result clicked before the search applies, on three lists', async ({ staff, api, db }) => {
  test.setTimeout(30 * 60_000);
  const frontoffice = await api('frontoffice');
  const patient = await registerPatientApi(frontoffice);
  const { checkIn } = await bookAndCheckInApi(api, db, patient);
  const consult = await doctorConsultApi(api, patient, checkIn);
  const bill = await billAndPayApi(api, checkIn.visitId);
  const number = consult.prescription.prescriptionNumber;
  const pharmacist = await api('pharmacist');
  const queue = await pharmacist.get(`/api/v1/pharmacy/queue?search=${encodeURIComponent(number)}`);
  const entry = (queue.items ?? queue).find((e) => e.prescriptionNumber === number);
  expect(entry, `the queue has prescription ${number}`).toBeDefined();
  expect(bill.billNumber, 'the bill has a number').toBeTruthy();

  const lists = [
    {
      name: 'Find patient',
      role: 'frontoffice',
      path: '/patients',
      table: 'Patients',
      box: 'Search patients',
      text: patient.phone,
      opened: `/patients/${patient.id}`,
    },
    {
      name: 'Pharmacy queue',
      role: 'pharmacist',
      path: '/pharmacy/queue',
      table: 'Out-patient prescriptions',
      box: 'Search the queue',
      text: number,
      opened: `/pharmacy/queue/${entry.id}`,
    },
    {
      name: 'Bills',
      role: 'billing',
      path: '/billing/bills',
      table: 'Bills',
      box: 'Search',
      text: bill.billNumber,
      opened: `/billing/bills/${bill.id}`,
    },
  ];

  const lines = [];
  const note = (line) => {
    lines.push(line);
    console.log(`PROBE ${line}`);
  };
  for (const list of lists) {
    const page = await staff(list.role);
    const cdp = await page.context().newCDPSession(page);
    let navs = [];
    page.on('framenavigated', (f) => {
      if (f === page.mainFrame()) {
        const u = new URL(f.url());
        navs.push(`${u.pathname}${u.search}`);
      }
    });
    const row = page.getByRole('table', { name: list.table }).getByRole('row').filter({ hasText: patient.uhid });

    // Where the row shows before any search: the list's first page, or the list opened on the patient's UHID.
    await page.goto(list.path);
    let start = list.path;
    try {
      await expect(row).toHaveCount(1, { timeout: 15_000 });
    } catch {
      start = `${list.path}?q=${encodeURIComponent(patient.uhid)}`;
    }
    note(`${list.name} | the row shows on ${start}`);

    for (const [label, rate, waitForSearch, slowNetwork, times] of [
      ['at once, CPU slowed 6x', 6, false, false, 10],
      ['at once, full speed', 1, false, false, 3],
      ['at once, CPU slowed 6x, slow network', 6, false, true, 3],
      ['after the search applies, CPU slowed 6x', 6, true, false, 3],
    ]) {
      for (let i = 1; i <= times; i++) {
        await cdp.send('Emulation.setCPUThrottlingRate', { rate: 1 });
        if (slowNetwork) await page.route('**/*', holdBack);
        await page.goto(start);
        await expect(row).toHaveCount(1, { timeout: 30_000 });
        await cdp.send('Emulation.setCPUThrottlingRate', { rate });
        navs = [];
        await page.getByRole('searchbox', { name: list.box }).fill(list.text);
        if (waitForSearch) await page.waitForURL((u) => searchIn(u) === list.text, { timeout: 30_000 });
        await row.click();
        await page.waitForURL((u) => u.pathname === list.opened, { timeout: SETTLE_MS }).catch(() => {});
        await page.waitForTimeout(LATE_MS);
        const url = new URL(page.url());
        const ok = url.pathname === list.opened;
        note(
          `${list.name} | ${label} #${i}: ${ok ? 'STAYED' : 'LOST'} at ${url.pathname}${url.search}; ` +
            `navigations: ${navs.join(' -> ') || 'none'}`,
        );
        if (slowNetwork) await page.unroute('**/*', holdBack);
      }
    }
    await cdp.send('Emulation.setCPUThrottlingRate', { rate: 1 });
  }
  expect(
    lines.filter((l) => l.includes(': LOST at ')),
    'rows clicked whose page was lost',
  ).toEqual([]);
});
```
