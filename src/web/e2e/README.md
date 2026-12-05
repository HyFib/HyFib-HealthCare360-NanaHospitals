# End-to-end journeys against the real stack

Functional tests of HC360 as a hospital uses it. A journey drives the real staff app and patient portal in Chromium
against a real HC360 server, with PostgreSQL and Redis, each member of staff signed in with their own role. It then
checks what each step did in the database, the audit trail, the queued messages and the printed documents, not only on
the screen.

The other suites stop short of that. The integration tests' journeys (`OutpatientJourneyTests`, `PatientPipelineTests`,
`InpatientJourneyTests`) call the API without the apps. The browser suite (`pnpm test:a11y`) answers the apps with
canned data, with no server behind them.

**Never on a hospital's server.** Each instance seeds demonstration data, and the journeys write patients, bills and
admissions.

## What runs

Each instance is one server, run from a published build, with a PostgreSQL cluster of its own and a Redis of its own
(`lib/stack.mjs`). The server and its database take their time from the instance's clock file (libfaketime), so a
journey can move its hospital's clock, past midnight or two days on, without moving another journey's clock. Both run in
the hospital's time zone, Asia/Kolkata, as a hospital's server does: `deploy/windows/Install-PostgreSQL.ps1` sets the
database's.

| Slot _n_ | Staff app    | Portal       | PostgreSQL  | Redis       |
| -------- | ------------ | ------------ | ----------- | ----------- |
| port     | 7400 + 10_n_ | 7401 + 10_n_ | 55400 + _n_ | 63400 + _n_ |

The server starts on an empty database. It migrates and seeds as it starts (about 35 s), with the demo accounts, one per
role: `frontoffice`, `doctor`, `nurse`, `lab`, `pharmacist`, `billing`, `hospitaladmin` and `admin`, all with the
instance's password. `lib/setup.mjs` makes the `pathologist`, `radiologist` and `radiographer` accounts as a hospital
would: the administrator asks, the hospital administrator approves, and the new member of staff sets a password.

### How it differs from a hospital's server

Each difference is a place where the journeys cannot speak for the hospital:

- **Linux, not Windows.** Code that behaves differently on Windows (paths, the service host, DPAPI) is not exercised.
- **.NET.** The build targets .NET 10. A machine with only a newer runtime runs it on that (`DOTNET_ROLL_FORWARD=Major`).
- **PostgreSQL.** Whatever the machine has: 16 on 4 December 2026. The product targets 17, and the integration tests
  use 18. `fsync` is off: nothing here has to survive a power cut.
- **PDFs.** The server prints PDFs with Edge on Windows (ADR-009) and hands it DevTools pipes that only Windows builds
  read. Here Chromium makes them, through `chromium-for-pdfs.sh`: the wrapper moves the pipes to the descriptors Linux
  builds read. As root, Chromium runs without its sandbox, which it will not run with as root.
- **No SMS, e-mail or WhatsApp gateway.** Messages stay queued in `platform.outbox_messages`, with their delivery
  failing. The tests read sign-in codes and judge messages there.
- **Settings for a test machine.** The settings are those of `ASPNETCORE_ENVIRONMENT=Development`, which makes the demo
  accounts. MFA is off, administration works outside HC360 Desktop, the sign-in and request limits are raised, and the
  national time-server check, mDNS, the WiFi monitor and backups are off. Everything else is the product's default.
- **Trust.** The browser trusts the instance by the key in its server certificate, as a workstation with the hospital
  CA does, so the app's service worker registers. Node trusts the hospital CA itself.
- **The clock.** `FAKETIME_FORCE_MONOTONIC_FIX=0`. With libfaketime's fix on, .NET's timer and finalizer threads spin
  and use a core each.

## Setting up

You need PostgreSQL's server binaries (`/usr/lib/postgresql/<n>/bin`, or set `E2E_PG_BIN`), `redis-server`, libfaketime
(`apt-get install faketime`), `pdftotext` and `pdftoppm` (poppler-utils), Python 3 with OpenCV for the QR codes the
OPD journey reads (`apt-get install python3-opencv`, or set `E2E_PYLIB` to a folder that holds `cv2`), Chromium, and
the .NET SDK. From the repository's root:

```bash
export E2E_ROOT=/var/tmp/hc360-e2e     # the instances; the postgres user must be able to reach it
export E2E_SERVER=$E2E_ROOT/server     # the published server
export CHROMIUM_PATH=/opt/pw-browsers/chromium   # only if Playwright's own browser is missing

(cd src/web && pnpm install && pnpm -r --filter './apps/**' build)   # writes both apps into the server's wwwroot
dotnet publish src/server/HyFib.HealthCare360.Server -c Release -o $E2E_SERVER -p:UseAppHost=false
```

`E2E_ROOT` has no default. A folder under `/tmp/claude-*` or another private folder will not do: PostgreSQL runs as its
own user. Each server runs a script from the folder (the PDF browser's wrapper), so the harness makes it if it is
missing (not its parent) and refuses one that is not yours, that others can write to, or that is in a folder others
could change: one not root's or yours, or one others can write to without the sticky bit (`/var/tmp` has it).

## Running

From `src/web`:

```bash
node e2e/run.mjs <journey> <slot>               # each file of journeys/<journey>, on a fresh instance, twice
node e2e/run.mjs safety 5 --files roles.e2e.mjs,restricted-lab.e2e.mjs   # some files, comma-separated, twice
node e2e/run.mjs smoke 0 --runs 1 --files smoke.e2e.mjs --keep   # one file, once; the instance stays up
node e2e/run.mjs smoke 0 --runs 1 --start 2 --files smoke.e2e.mjs  # that file's second run, added to the first
```

`run.mjs` starts each file on an instance fresh from an empty database, then runs the whole journey again. A scenario
that passes only once, or only after another, shows up. It writes the following to `$E2E_ROOT/results/<journey>/`:

- `run-<n>/<file>/results.json` and `report/`: Playwright's results and its HTML report, with each test's evidence
  attached.
- `run-<n>/<file>/artifacts/`: the screens of failed tests.
- `run-<n>/<file>/server-errors.txt`: what the server logged as an error while the file ran. An error the screen did not
  show is still an error.
- `run-<n>/<file>/outcome.json`: that file's outcome in that run.
- `summary.json`: each file's outcome in each run so far, from every invocation.

At most two servers start at once on a machine (`E2E_STARTUPS`). Starting is the one heavy step.

To work on a file against a running instance:

```bash
node e2e/stack.mjs up opd 1
E2E_INSTANCE=opd npx playwright test -c e2e/playwright.config.mjs journeys/opd/walkin.e2e.mjs
node e2e/stack.mjs fresh opd                    # empty again, the clock back at now
node e2e/stack.mjs down opd
```

## The journeys

| Journey     | Files                                                                             | What it covers                                                                                                                                                                                                                                                                                                                                                                                                                                                       |
| ----------- | --------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `opd`       | `journey`, `walkin`, `returning`, `booking-checkin`                               | The release-1 out-patient journey: registration, appointment, check-in, the nurse's vital signs, consultation and e-prescription, the OP bill, a lab test from order to verified report, dispensing with its invoice, the visit closing by itself once no step is left (OPW-02, OPW-03, OPW-07), and the patient's record. Also walk-ins, a returning patient, the duplicate warning, and "Check in now" after a desk booking (PMS-01, PMS-03, FO-01, FO-02, FO-04). |
| `portal`    | `signin`, `signin-expiry`, `signin-limits`, `booking`, `documents`                | Sign-in by mobile code, the code's expiry and its limits (PP-01, SEC-06). Booking with online payment, rescheduling and cancelling (PP-03). Released reports and prescriptions with their PDFs, and another patient's records refused (PP-02).                                                                                                                                                                                                                       |
| `casualty`  | `journey`, `dispositions`, `merge`                                                | An unknown patient from arrival through triage, the medico-legal case, ER orders and charges to a bed. Discharge, LAMA and a death in casualty. Merging the unknown record into the registered patient.                                                                                                                                                                                                                                                              |
| `inpatient` | `ip-journey`, `bed-days`, `insurance`, `mar`                                      | The release-1 in-patient journey: admission, bed, advance, transfer, charges, bed days, discharge summary and discharge bill. Bed days around midnight (IPB-03, WB-05). The insurance journey from payer admission to claim (INS-01..07). The medication administration record and ward indents (PH-03).                                                                                                                                                             |
| `safety`    | `prescribing`, `restricted`, `restricted-lab`, `roles`, `idempotency`, `midnight` | Checks before a prescription is signed (ERX-02, ERX-06). Restricted records and break-the-glass (EHR-07). What each role is refused. Double clicks and retries (DED-08). The hospital day at midnight.                                                                                                                                                                                                                                                               |
| `smoke`     | `smoke`, `portal-and-clock`                                                       | The harness itself.                                                                                                                                                                                                                                                                                                                                                                                                                                                  |

Some tests pin a defect that the functional test or the code review of 4 December 2026 found. Each failed until its
defect was fixed, whatever form the fix took, and now keeps it fixed. `docs/reviews/FUNCTIONAL-E2E-2026-12-04.md` lists
them, and `docs/reviews/FIXES-2026-12-05.md` says how each was fixed.

## Writing a journey

A journey is a folder of `journeys/<journey>/*.e2e.mjs` files (JavaScript modules, so they run without a build), each
importing `test` and `expect` from `lib/fixtures.mjs`:

| Fixture or helper                 | What it gives                                                                                                                                                        |
| --------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `staff(role, {local})`            | A page signed in through the staff app's sign-in screen, in a browser context of its own. `local` sets what a workstation keeps in local storage (a desk, a counter) |
| `patient(phone)`                  | A page signed in to the portal with the code the server queued for that phone                                                                                        |
| `db`                              | The database: `rows`, `one` and `value` for a query, `audit({since, action, patientId})` and `outbox({since, type})`                                                 |
| `api(role)`                       | The API as that member of staff, for arranging only                                                                                                                  |
| `clock`                           | The hospital's clock: `now()`, `moveTo(instant)` and `advance(ms)`                                                                                                   |
| `capturePrint(page, fn)`          | What `fn` made the app print (token slip, UHID card, report, bill), as HTML and text                                                                                 |
| `capturePdf(page, fn)`            | The PDF `fn` made the app fetch or download, with its text                                                                                                           |
| `evidence(name, data)`            | Attaches data to the test's report                                                                                                                                   |
| `istAt`, `istDate`, `uniquePhone` | Hospital times and dates, and a fictional mobile number no other test uses                                                                                           |
| `inDaytime(clock)`                | The hospital's day for a test that books for today: from 18:00 it moves the clock to 10:00 the next morning                                                          |

### Arranging and judging

- **The step under test goes through the screens**, as the role that does it at a hospital. A step done through the
  API proves nothing about the app.
- **What a test needs beforehand may be arranged through the API** (`api(role)`, `lib/setup.mjs`), so long as it is not
  what the test is about. Never arrange through SQL.
- **Judge each step by what it left behind,** not only by what the screen says: the rows in the database, the audit
  event (who, what, which patient), the message queued for the patient, the printed text. The fixtures also attach each
  5xx answer and each uncaught page error (`http-and-page-errors.json`).
- **A test that cannot fail proves nothing.** When in doubt, break the condition on purpose once and watch it fail.

### Rules of the instance

- Each file starts on a fresh instance with the clock at now. Its scenarios share the database, so each makes its own
  patients: register one, or use `uniquePhone()`. Never rely on another test's patient.
- `clock.moveTo` never goes back. Put the scenarios that move the clock last in their file, or in a file of their own.
  A move of more than ten minutes ends staff sessions as it would at a hospital, so sign in again with `staff(role)`.
- A test that books for today needs room left in the hospital's day, which late in the evening it has not. Start it
  with `inDaytime(clock)`, before anyone signs in, and every other test in its file too, so that each finds the clock in
  the day. A helper that works out a time reads the hospital's clock (`clock.now()`, or the `Date` of the server's
  answer), never the machine's.
- A staff account may hold three sessions at once, and a fourth sign-in ends the oldest. Each `staff()` and `api()` call
  is one session.
- The seed starts the day with patients at each stage (registered, waiting, admitted). Read what you need from the
  database instead of assuming it.
- Mobile numbers are fictional, in the 90000 series the load tests use.
- The portal gives one address five sign-in codes in 15 minutes. `lib/stack.mjs` leaves that limit as it is, because
  SEC-06 is tested, and every test signs in from the same address. Keep a file to five codes.
