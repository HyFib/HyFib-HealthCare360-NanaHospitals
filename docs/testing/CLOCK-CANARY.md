# The clock canary

A test that reads today's date can pass for months and then fail on a day nothing changed: a batch expiry written into a
test passes, a financial year's tax rates run out, a test needs a free OPD slot today and finds none on a Sunday, or gives
a dose 45 minutes from now and, late in the evening, finds it on tomorrow's chart. CI runs on today's date and cannot see
these coming. The clock canary (`.github/workflows/clock-canary.yml`) runs the test suites as if it were a later date and
reports the tests that will fail then because of the date, while there is time to fix them.

It runs every Monday, and on demand from the Actions tab (Clock canary, Run workflow, with the instants to check). It
gates nothing: a date failure opens an issue, "Clock canary: tests that will fail on a later date", or brings it up to
date. A run of every instant with none closes it; a manual run of some instants reports in its summary only.

## The instants

From today in India, each run checks:

| Instant | Why |
|---|---|
| 45 days on, 10:30 IST | Whatever goes off within six weeks |
| The next 1 January, 10:30 IST | The year turns: number series, a year's limits, dates in tests |
| The next 1 April, 10:30 IST | The financial year turns: tax rates, statutory returns |
| The next 29 February, 10:30 IST | A date that is not there most years |
| Next Sunday, 21:00 IST | No OPD session runs: a test that needs a free slot today |
| Tomorrow, 23:45 IST | The day is about to turn: a test that needs something a little ahead of now to be today |

Each instant runs twice, as two jobs: the .NET test projects that build on Linux, with PostgreSQL, and the web apps'
vitest suites (staff, portal, executive dashboard, core, ui). Every suite starts at the instant: the clock is set back to it before each.

### Late in the evening

A test that dates a thing 45 minutes ahead of now and expects it today passes all day and fails from 23:15, as two did in
CI on 10 December 2026. The instant for these is 23:45:

- **No earlier**, because a failed test runs again alone from the instant, and has to fail there again: 23:45 finds a test
  that dates a thing 15 minutes ahead or more, where 23:15 would find only those that date one 45 minutes ahead or more.
- **No later**, because from 23:55 until 00:02 the integration tests wait for midnight to pass
  (`AwayFromMidnightInIndiaAttribute`). That leaves them ten minutes.

The integration tests take 40 minutes and the staff app's tests 30, so here each runs in 16 parts, one after the other,
and each part starts at 23:45 again: a part is a share of the test classes, or of the staff app's test files.

The last tests of a part that is still running at midnight in India did not run at the hour they should have. A part of
the integration tests then runs again in two halves, and a half in two again, until each ends in time. Anything else still
running at midnight (one test class by itself, a part of the staff app's tests, any other suite) is listed in the report
and counts as a finding: it needs more parts (`instants()` in `clock_canary.py`), or one of its tests waits for midnight.
The job's log has a line for every suite and part as it ends, with the time on its clock.

It does not find a test that:

- fails only after 23:45, because it dates a thing less than 15 minutes ahead: it passes when run again alone, so it is at
  best listed as flaky;
- fails only while the integration tests wait, from 23:55 to 00:02, or only after midnight;
- needs an OPD slot today and waits for the next day once none can be had, from 23:44 on. There are three, and the parts
  leave them out (`WAIT_FOR_MIDNIGHT` in `clock_canary.py`): whatever ran after one would run after midnight.

## How it moves the clock

libfaketime (`LD_PRELOAD`, `FAKETIME=+<seconds>`, `FAKETIME_DONT_FAKE_MONOTONIC=1`) moves the wall clock of the test
processes, and of a PostgreSQL the canary starts for the run, by the same offset: the database's `now()` and the server's
agree, as they do in a hospital. Three things are needed besides, each found the hard way:

- **The wait shim** (`.github/scripts/clock-canary/waitshim.c`, loaded before libfaketime). libfaketime runs the blocking
  waits it wraps with faking switched off, and a signal handler that reads the clock during one reads the real time.
  PostgreSQL's `lock_timeout` and `statement_timeout` then never fire at any offset, and a test that waits for one hangs
  for ever. The shim sends the waits with a relative timeout straight to the kernel. It also sends a wait on a condition
  variable until a time on the monotonic clock straight to glibc: with that clock left real, libfaketime times every such
  wait out at once, at any offset, and .NET's runtime makes all its timed waits on it (a `Monitor.Wait`, a blocking socket
  read with a timeout). Without that, Npgsql gave up the connection of a statement it had just cancelled, and the tests of
  a Redis outage timed out.
- **Redis on the real clock** (`.github/scripts/clock-canary/redis-server`, first on the tests' `PATH`). Under libfaketime
  Redis never starts listening: its allocator calls `clock_gettime` while libfaketime is itself starting. Redis keeps time
  for rate-limit windows and connections only, nothing dated by the calendar.
- **Real file times** (`NO_FAKE_STAT=1`). With libfaketime's file-time faking, the backup store's tests fail at any offset.

## How a failure is judged

A test that fails at an instant runs again alone, twice: at the instant, and at a 2-minute offset (libfaketime on, the
date unchanged). Then:

- it fails again at the instant and passes at the offset: **it fails because of the date**, and is reported in full;
- it fails at the offset too: the tool or the machine (listed, not reported as a date failure);
- it passes alone at the instant: flaky (listed).

The offset keeps the hour as well as the date, so start a run by hand in the daytime in India: late in the evening, a test
that fails only then fails at the offset too.

One kind of test cannot be judged under libfaketime at all, and is listed apart: `KeyRotationTests`, the server's and the
platform's. A key is dated by its file's write time, and with file times real while the clock has moved, a key written a
second ago looks as old as the offset, past the 1-minute and 1-day thresholds key rotation waits for.

## Running it yourself

On Linux (Ubuntu: `sudo apt-get install faketime postgresql redis-server`), after building the test projects in Release
and installing the web packages:

```bash
python3 .github/scripts/clock_canary.py instants
```

```bash
python3 .github/scripts/clock_canary.py run --at "2027-04-01 05:00:00" --label 1-april --out /tmp/canary/1-april \
  --projects HyFib.HealthCare360.IntegrationTests --xunit-filter "-class HyFib.HealthCare360.IntegrationTests.DoctorFeeTdsTests" \
  --web apps/staff --vitest-files src/modules/emr/ImmunizationForm.test.tsx
```

`--at` is UTC. `--suites`, `--projects`, `--xunit-filter`, `--web` and `--vitest-files` narrow a run to what you are
looking at; without them it runs everything, which takes about as long as CI. `--parts 16` runs the long suites in parts,
as the workflow does at 23:45. The report is in `report.md`, each suite's output in `logs/`, and each rerun's in
`reruns/`. Run as root (a container), PostgreSQL runs as its own user, so give `--pg-dir` a folder that user can reach,
such as `/var/lib/postgresql/clock-canary`.

## When it finds one

Fix the test so that it does not depend on the day it runs, as the tests did in December 2026 (pull request #425):

- A date the code compares with today comes from today: `todayIso(365)` in the web apps, `server.Today` or
  `DateTimeOffset.UtcNow` plus an offset in the .NET tests, never a fixed date "safely" in the future.
- A test that needs something today (a free slot, a session) makes it, as `FreeSlotTodayAsync` does.
- A test that dates a thing a little ahead of now looks for it on the day it falls, which late in the evening is tomorrow
  (`IndiaClock.LocalDate`).
- A test that backdates something backdates everything that goes with it, such as a number series' period.

When the product is what fails, as doctor-fee payouts will from 1 April 2027 unless the tax rates of FY 2027-28 are in
the code by then (`TaxRateYearsTests`, pull request #425, asks for them from 1 February), the fix is in the product, and
the test stays as it is.
