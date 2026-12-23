"""The clock canary: runs HC360's test suites as if it were a later date and reports the tests that will fail then because
of the date, while there is still time to fix them (docs/testing/CLOCK-CANARY.md).

  python3 .github/scripts/clock_canary.py instants [--today YYYY-MM-DD] [--only LABEL,...]
      The instants a run checks, from today in India, as JSON for a workflow's matrix.
  python3 .github/scripts/clock_canary.py projects
      The .NET test projects that build on Linux, one per line.
  python3 .github/scripts/clock_canary.py run --at "YYYY-MM-DD HH:MM:SS" --label LABEL --out DIR [--parts N]
      Runs each suite from that instant (UTC), with PostgreSQL on the same clock, then each test that failed alone again, at
      the instant and at a 2-minute offset (libfaketime on, the date unchanged). With --parts, the long suites run in parts,
      each from the instant again. Writes DIR/report.json and DIR/report.md.
  python3 .github/scripts/clock_canary.py summary DIR... [--fail-on-findings]
      One report of every run's date-dependent tests, in Markdown on stdout.

A test fails because of the date when it fails at the instant, fails there again alone, and passes alone at the 2-minute
offset. One that fails at the offset too fails because of the tool or the machine, and one that passes alone at the instant
is flaky: neither is reported as a date failure. A few tests cannot be judged under libfaketime at all (KNOWN).
"""

from __future__ import annotations

import argparse
import calendar
import dataclasses
import datetime as dt
import json
import os
import re
import secrets
import shlex
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent / "clock-canary"
IST = dt.timezone(dt.timedelta(hours=5, minutes=30), "IST")
LIBFAKETIME = Path("/usr/lib/x86_64-linux-gnu/faketime/libfaketimeMT.so.1")

# libfaketime on, the date unchanged: a test that fails here fails because of the tool or the machine, not the date.
CONTROL_SECONDS = 120

WEB_SUITES = ("apps/executive", "apps/portal", "apps/staff", "packages/core", "packages/ui")
INTEGRATION_ASSEMBLY = "HyFib.HealthCare360.IntegrationTests"

# The suites --parts splits: 41 and 32 minutes on the workflow's runner in December 2026, where no other takes two.
LONG_SUITES = (f"dotnet:{INTEGRATION_ASSEMBLY}", "web:apps/staff")

# Integration tests that need an OPD slot today and, in the last quarter of an hour before midnight in India, wait for the next
# day to have one. What runs after one in the same part would run after midnight, so the parts leave them out.
WAIT_FOR_MIDNIGHT = tuple(f"{INTEGRATION_ASSEMBLY}.{test}" for test in (
    "AppointmentReminderRaceTests.A_reminder_sent_between_the_desk_loading_a_booking_and_saving_it_leaves_the_desk_s_save_and_check_in_working",
    "OutpatientJourneyTests.A_new_patient_is_registered_seen_tested_treated_and_billed",
    "OutpatientJourneyTests.A_patient_who_booked_and_paid_on_the_portal_is_followed_through_every_hand_off_to_the_visit_closing",
))

# Tests that libfaketime cannot judge, by the start of their name, with the reason. They are run, and listed apart.
KEY_FILE_TIME = (
    "dates a key by its file's write time; file times stay real (NO_FAKE_STAT=1) while the clock moves, so a key written a "
    "second ago looks as old as the offset"
)
KNOWN = {
    "HyFib.HealthCare360.IntegrationTests.KeyRotationTests.": KEY_FILE_TIME,
    "HyFib.HealthCare360.Platform.Tests.KeyRotationTests.": KEY_FILE_TIME,
}

DATE, TOOL, FLAKY, KNOWN_KIND = "date", "tool", "flaky", "known"


@dataclasses.dataclass(frozen=True)
class Instant:
    """An instant a run checks. The long suites run there in this many parts, each from the instant again."""

    label: str
    title: str
    utc: dt.datetime
    parts: int = 1

    def as_json(self) -> dict:
        return {"label": self.label, "title": self.title, "at": self.utc.strftime("%Y-%m-%d %H:%M:%S"), "parts": self.parts}


@dataclasses.dataclass(frozen=True)
class Failure:
    """A test that failed: suite is "dotnet:<assembly>" or "web:<path under src/web>"; id is what reruns it alone."""

    suite: str
    id: str
    name: str
    message: str


# ---- instants -------------------------------------------------------------------------------------------------------------


def instants(today: dt.date) -> list[Instant]:
    """The instants a run checks: 45 days on; the next 1 January and 1 April (the year and the financial year turn); the next
    29 February; next Sunday at 21:00, when no OPD session runs; and tomorrow at 23:45, when the day is about to turn. Each at
    10:30 in India but the last two.

    A test that dates a thing 45 minutes ahead and expects it today fails from 23:15, and is a date failure only if it fails
    again alone, from the instant: the later the instant, the more it finds. From 23:55 the integration tests wait for midnight
    to pass (AwayFromMidnightInIndiaAttribute), so 23:45 leaves them 10 minutes, and the long suites run in parts."""

    def at(day: dt.date, hour: int, minute: int) -> dt.datetime:
        return dt.datetime(day.year, day.month, day.day, hour, minute, tzinfo=IST).astimezone(dt.timezone.utc)

    april = dt.date(today.year, 4, 1)
    if today >= april:
        april = dt.date(today.year + 1, 4, 1)
    leap = today.year
    while not (calendar.isleap(leap) and dt.date(leap, 2, 29) > today):
        leap += 1
    sunday = today + dt.timedelta(days=(6 - today.weekday()) % 7 or 7)
    january = dt.date(today.year + 1, 1, 1)
    in45 = today + dt.timedelta(days=45)
    tomorrow = today + dt.timedelta(days=1)
    return [
        Instant("in-45-days", f"{in45:%a %d %b %Y}, 10:30 IST (45 days on)", at(in45, 10, 30)),
        Instant("1-january", f"{january:%a %d %b %Y}, 10:30 IST (the year turns)", at(january, 10, 30)),
        Instant("1-april", f"{april:%a %d %b %Y}, 10:30 IST (the financial year)", at(april, 10, 30)),
        Instant("29-february", f"{dt.date(leap, 2, 29):%a %d %b %Y}, 10:30 IST", at(dt.date(leap, 2, 29), 10, 30)),
        Instant("sunday-evening", f"{sunday:%a %d %b %Y}, 21:00 IST (no OPD session)", at(sunday, 21, 0)),
        Instant("late-evening", f"{tomorrow:%a %d %b %Y}, 23:45 IST (just before midnight)", at(tomorrow, 23, 45), parts=16),
    ]


def offset_spec(target: dt.datetime, now: dt.datetime) -> str:
    """libfaketime's FAKETIME for a clock that reads target now and runs on: an offset in seconds, the same for every process."""
    return f"{round((target - now).total_seconds()):+d}"


def utc_now() -> dt.datetime:
    return dt.datetime.now(dt.timezone.utc)


def today_in_india(now: dt.datetime | None = None) -> dt.date:
    return (now or utc_now()).astimezone(IST).date()


# ---- results --------------------------------------------------------------------------------------------------------------

ANSI = re.compile(r"\x1b\[[0-9;]*m")


def short(message: str, lines: int = 8, width: int = 300) -> str:
    """The first lines of a failure, without colour codes, stack frames in node_modules or Node itself, or the page
    testing-library prints after a failed query (from "Ignored nodes:" to the stack)."""
    kept, page = [], False
    for line in ANSI.sub("", message).splitlines():
        text = line.strip()
        if text.startswith("Ignored nodes:"):
            page = True
        elif page and text.startswith("at "):
            page = False
        if page or not text or "node_modules" in line or "node:internal" in line:
            continue
        kept.append(line[:width])
    return "\n".join(kept[:lines])


def parse_xunit(path: Path, assembly: str) -> tuple[int, list[Failure]]:
    """An xUnit v3 result file (-result-xml): the number of tests and the failed ones. The file is the run's own, written by
    the test runner a moment before; expat resolves no external entity."""
    root = ET.parse(path).getroot()
    total, failures = 0, []
    for test in root.iter("test"):
        total += 1
        if test.get("result") != "Fail":
            continue
        test_id = f"{test.get('type')}.{test.get('method')}"
        failure = test.find("failure")
        message = "" if failure is None else (failure.findtext("message") or "")
        failures.append(Failure(f"dotnet:{assembly}", test_id, test.get("name") or test_id, short(message)))
    return total, failures


def parse_vitest(path: Path, suite: str) -> tuple[int, list[Failure]]:
    """A vitest JSON report: the number of tests and the failed ones, each by file (relative to the suite) and full name."""
    report = json.loads(path.read_text(encoding="utf-8"))
    base = REPO / "src" / "web" / suite
    total, failures = 0, []
    for file in report.get("testResults", []):
        relative = Path(os.path.relpath(file["name"], base)).as_posix() if os.path.isabs(file["name"]) else file["name"]
        for test in file.get("assertionResults", []):
            total += 1
            if test.get("status") == "failed":
                failures.append(Failure(f"web:{suite}", f"{relative}::{test['fullName']}", f"{relative}: {test['fullName']}",
                                        short("\n".join(test.get("failureMessages") or []))))
    return total, failures


def known_reason(failure: Failure) -> str | None:
    return next((reason for prefix, reason in KNOWN.items() if failure.id.startswith(prefix)), None)


def classify(alone_at_instant: bool | None, alone_at_control: bool | None) -> str:
    """Why a test that failed at the instant failed, from two reruns of it alone (True: passed; False: failed; None: could
    not run). Only a test that fails again at the instant and passes at the control offset failed because of the date."""
    if alone_at_instant is True:
        return FLAKY
    if alone_at_instant is None or alone_at_control is not True:
        return TOOL
    return DATE


# ---- running --------------------------------------------------------------------------------------------------------------


class Clock:
    """The environment of processes whose clock reads an instant: libfaketime, after the wait shim, at an offset."""

    def __init__(self, shim: Path, spec: str | None):
        self.shim, self.spec = shim, spec

    def env(self, base: dict[str, str] | None = None) -> dict[str, str]:
        env = dict(os.environ if base is None else base)
        env["PATH"] = f"{HERE}{os.pathsep}{env.get('PATH', '')}"  # redis-server on the real clock
        if self.spec is not None:
            env.update(LD_PRELOAD=f"{self.shim} {LIBFAKETIME}", FAKETIME=self.spec, FAKETIME_DONT_FAKE_MONOTONIC="1", NO_FAKE_STAT="1")
        return env

    def now(self) -> dt.datetime:
        """What the clock reads now, as those processes see it."""
        return utc_now() + dt.timedelta(seconds=int(self.spec or 0))


class Postgres:
    """A PostgreSQL cluster of the run's own, restarted on each clock the tests use: the database's now() is theirs."""

    def __init__(self, root: Path, port: int):
        self.root, self.port = root, port
        self.password = secrets.token_hex(16)
        self.bin = self._bin()
        # initdb refuses to run as root: in a container run as root, PostgreSQL runs as its own user.
        self.as_user = ["runuser", "-u", "postgres", "--"] if os.geteuid() == 0 else []

    @staticmethod
    def _bin() -> Path:
        found = sorted(Path("/usr/lib/postgresql").glob("*/bin/initdb"), key=lambda p: int(p.parent.parent.name))
        if not found:
            raise SystemExit("PostgreSQL is not installed (/usr/lib/postgresql/*/bin/initdb).")
        return found[-1].parent

    @property
    def connection_string(self) -> str:
        return f"Host=localhost;Port={self.port};Username=postgres;Password={self.password};Database=postgres"

    def start(self, clock: Clock) -> None:
        self.stop()
        data = self.root / "data"
        fresh = not data.exists()
        if fresh:
            self.root.mkdir(parents=True, exist_ok=True)
            if self.as_user:
                shutil.chown(self.root, "postgres")
            subprocess.run([*self.as_user, str(self.bin / "initdb"), "-D", str(data), "-U", "postgres", "--auth=trust", "-E", "UTF8",
                            "--locale=C.UTF-8"], check=True, stdout=subprocess.DEVNULL)
            # Over TCP, as the tests connect, PostgreSQL asks for the password, as a hospital's does (DatabasePasswordTests
            # changes it and puts it back). Over the cluster's own socket it does not: the password is set there each time
            # it starts, and is never written to a file.
            (data / "pg_hba.conf").write_text(
                "local all all trust\nhost all all 127.0.0.1/32 scram-sha-256\nhost all all ::1/128 scram-sha-256\n", encoding="utf-8")
        options = (f"-p {self.port} -k {self.root} -c listen_addresses=localhost -c max_connections=300 -c fsync=off "
                   "-c synchronous_commit=off -c full_page_writes=off")
        subprocess.run([*self.as_user, str(self.bin / "pg_ctl"), "-D", str(data), "-o", options, "-l", str(self.root / "server.log"), "-w",
                        "start"], check=True, env=clock.env(), stdout=subprocess.DEVNULL)
        # Each run has a password of its own, so a cluster kept from an earlier run (--pg-dir) is given this run's.
        subprocess.run([*self.as_user, str(self.bin / "psql"), "-h", str(self.root), "-p", str(self.port), "-U", "postgres", "-d", "postgres",
                        "-v", "ON_ERROR_STOP=1", "-q"], input=f"ALTER ROLE postgres PASSWORD '{self.password}';\n", text=True,
                       check=True, stdout=subprocess.DEVNULL)

    def stop(self) -> None:
        data = self.root / "data"
        if (data / "postmaster.pid").exists():
            subprocess.run([*self.as_user, str(self.bin / "pg_ctl"), "-D", str(data), "-m", "fast", "-w", "stop"], stdout=subprocess.DEVNULL,
                           stderr=subprocess.DEVNULL, check=False)


def test_projects() -> list[Path]:
    """The .NET test projects that build on Linux: every project under tests/ is one (tests/Directory.Build.props), on
    net10.0 from Directory.Build.props unless it names a Windows target framework of its own."""
    found = []
    for project in sorted((REPO / "tests").rglob("*.csproj")):
        frameworks = re.findall(r"<TargetFrameworks?>([^<]+)</TargetFrameworks?>", project.read_text(encoding="utf-8"))
        if all("windows" not in framework for framework in frameworks):
            found.append(project)
    return found


def assembly_executable(project: Path) -> Path:
    return project.parent / "bin" / "Release" / "net10.0" / project.stem


def dotnet_parts(project: Path, parts: int) -> list[list[str]]:
    """The test classes of each part that a test project runs in, when it is a long suite. Another runs whole: one part, with
    no class named."""
    if parts == 1 or f"dotnet:{project.stem}" not in LONG_SUITES or not assembly_executable(project).exists():
        return [[]]
    # -noColor: on Linux the runner would end its output, JSON too, with the code that resets the terminal's colours.
    listing = subprocess.run([str(assembly_executable(project)), "-noColor", "-list", "classes/json"], check=True, stdout=subprocess.PIPE).stdout
    classes = sorted(json.loads(listing))
    return [classes[n::parts] for n in range(min(parts, len(classes)))]


def class_filter(classes: list[str]) -> list[str]:
    """The xUnit arguments that run a part: its test classes, without the tests that wait for midnight."""
    left_out = [argument for test in WAIT_FOR_MIDNIGHT for argument in ("-method-", test)]
    return [argument for name in classes for argument in ("-class", name)] + left_out if classes else []


def vitest_parts(suite: str, parts: int) -> list[list[str]]:
    """The vitest arguments that run a web suite in parts, when it is a long one: a share of its test files each."""
    if parts == 1 or f"web:{suite}" not in LONG_SUITES:
        return [[]]
    return [[f"--shard={n}/{parts}"] for n in range(1, parts + 1)]


def run_dotnet(project: Path, clock: Clock, database: Postgres, out: Path, filters: list[str], log: Path) -> tuple[bool, Path]:
    """Runs a test assembly (xUnit v3, in process) at the clock; returns whether it ran and its result file."""
    executable = assembly_executable(project)
    if not executable.exists():
        log.write_text(f"{executable} was not built.\n", encoding="utf-8")
        return False, out
    env = clock.env()
    env["HC360_TEST_DATABASE"] = database.connection_string
    timeout = 110 * 60 if project.stem == INTEGRATION_ASSEMBLY else 30 * 60
    with log.open("w", encoding="utf-8") as stream:
        try:
            subprocess.run([str(executable), *filters, "-result-xml", str(out)], cwd=executable.parent, env=env, stdout=stream,
                           stderr=subprocess.STDOUT, timeout=timeout, check=False)
        except subprocess.TimeoutExpired:
            stream.write(f"\nStopped after {timeout // 60} minutes.\n")
    return out.exists(), out


def run_vitest(suite: str, clock: Clock, out: Path, files: list[str], log: Path) -> tuple[bool, Path]:
    """Runs a web suite's vitest tests (or only files, or a --shard of them) at the clock; returns whether it ran and its JSON
    report."""
    with log.open("w", encoding="utf-8") as stream:
        try:
            subprocess.run(["npx", "vitest", "run", *files, "--reporter=json", f"--outputFile={out}"], cwd=REPO / "src" / "web" / suite,
                           env=clock.env(), stdout=stream, stderr=subprocess.STDOUT, timeout=60 * 60, check=False)
        except subprocess.TimeoutExpired:
            stream.write("\nStopped after 60 minutes.\n")
    return out.exists(), out


def passed_alone(failure: Failure, clock: Clock, database: Postgres, work: Path) -> bool | None:
    """Runs one failed test alone at the clock: True when it passes, False when it fails, None when it could not run."""
    work.mkdir(parents=True, exist_ok=True)
    stem = re.sub(r"[^A-Za-z0-9]+", "-", failure.id)[-120:]
    kind, _, suite = failure.suite.partition(":")
    if kind == "dotnet":
        project = next(p for p in test_projects() if p.stem == suite)
        ran, out = run_dotnet(project, clock, database, work / f"{stem}.xml", ["-method", failure.id], work / f"{stem}.log")
        if not ran:
            return None
        total, failures = parse_xunit(out, suite)
        return None if total == 0 else not failures
    file, _, full_name = failure.id.partition("::")
    ran, out = run_vitest(suite, clock, work / f"{stem}.json", [file], work / f"{stem}.log")
    if not ran:
        return None
    report = json.loads(out.read_text(encoding="utf-8"))
    statuses = [t.get("status") for f in report.get("testResults", []) for t in f.get("assertionResults", []) if t.get("fullName") == full_name]
    return None if not statuses else all(status == "passed" for status in statuses)


def run(args: argparse.Namespace) -> int:
    target = dt.datetime.strptime(args.at, "%Y-%m-%d %H:%M:%S").replace(tzinfo=dt.timezone.utc)
    out = Path(args.out).resolve()
    (out / "logs").mkdir(parents=True, exist_ok=True)
    database = Postgres(Path(args.pg_dir).resolve(), args.pg_port)
    # The shim sits with the database, which PostgreSQL's own user can read when the canary runs as root.
    database.root.mkdir(parents=True, exist_ok=True)
    if database.as_user:
        shutil.chown(database.root, "postgres")
    shim = database.root / "waitshim.so"
    subprocess.run(["gcc", "-O2", "-shared", "-fPIC", "-Wall", "-Wextra", "-o", str(shim), str(HERE / "waitshim.c"), "-ldl"], check=True)
    suites = args.suites.split(",")
    projects = [p for p in test_projects() if not args.projects or p.stem in args.projects.split(",")]
    web = [w for w in WEB_SUITES if args.web is None or w in args.web.split(",")]
    xunit_filter = shlex.split(args.xunit_filter or "")

    def at(instant: dt.datetime) -> Clock:
        return Clock(shim, offset_spec(instant, utc_now()))

    totals: dict[str, int] = {}
    failures: list[Failure] = []
    not_run: list[str] = []
    past_midnight: list[str] = []
    started = time.monotonic()

    def note(clock: Clock, text: str) -> None:
        """A line of the job's log (the report is all that goes to stdout), with the time on the clock in India."""
        print(f"[{clock.now().astimezone(IST):%H:%M:%S}] {text}", file=sys.stderr, flush=True)

    def next_day(clock: Clock) -> bool:
        """Whether the clock has passed midnight in India: the last tests did not run at the instant's hour."""
        return today_in_india(clock.now()) != today_in_india(target)

    def keep(suite: str, part: str, clock: Clock, results: tuple[int, list[Failure]] | None) -> None:
        """Adds up what came of a suite, or of a part of one, which has just ended; results is None if it did not run."""
        if results is None:
            note(clock, f"{suite}{part} did not run")
            not_run.append(suite + part)
            return
        note(clock, f"{suite}{part}: {results[0]:,} tests, {len(results[1])} failed")
        totals[suite] = totals.get(suite, 0) + results[0]
        failures.extend(results[1])
        if next_day(clock):
            past_midnight.append(suite + part)

    def run_project(project: Path, classes: list[str], part: str) -> None:
        """Runs a test project from the instant, or a part of it: a part that runs past midnight runs again, in two halves."""
        name = project.stem + part
        clock = at(target)
        database.start(clock)
        ran, result = run_dotnet(project, clock, database, out / f"{name}.xml", xunit_filter or class_filter(classes), out / "logs" / f"{name}.log")
        if ran and len(classes) > 1 and next_day(clock):
            note(clock, f"dotnet:{name} ran past midnight: again, in two halves")
            for n in (1, 2):
                run_project(project, classes[n - 1::2], f"{part}-{n}-of-2")
            return
        keep(f"dotnet:{project.stem}", part, clock, parse_xunit(result, project.stem) if ran else None)

    # Each suite, and each part of a long one, starts at the instant: the clock is set back to it.
    if "dotnet" in suites:
        for project in projects:
            parts = [[]] if xunit_filter else dotnet_parts(project, args.parts)
            for n, classes in enumerate(parts, start=1):
                run_project(project, classes, f"-{n}-of-{len(parts)}" if len(parts) > 1 else "")
    if "web" in suites:
        for suite in web:
            parts = [args.vitest_files] if args.vitest_files else vitest_parts(suite, args.parts)
            for n, arguments in enumerate(parts, start=1):
                part = f"-{n}-of-{len(parts)}" if len(parts) > 1 else ""
                name = "web-" + suite.replace("/", "-") + part
                clock = at(target)
                ran, result = run_vitest(suite, clock, out / f"{name}.json", arguments, out / "logs" / f"{name}.log")
                keep(f"web:{suite}", part, clock, parse_vitest(result, suite) if ran else None)

    # Each failure alone, from the instant again and at the control offset; known ones are not rerun.
    judged: list[dict] = []
    rerun = list({f.id: f for f in failures if known_reason(f) is None}.values())  # a theory's cases share one id
    alone: dict[str, dict[str, bool | None]] = {f.id: {} for f in rerun}
    for name in ("instant", "control"):
        for failure in rerun:
            clock = at(target) if name == "instant" else Clock(shim, f"+{CONTROL_SECONDS}")
            if failure.suite.startswith("dotnet:"):
                database.start(clock)
            alone[failure.id][name] = passed_alone(failure, clock, database, out / "reruns" / name)
    database.stop()
    for failure in failures:
        reason = known_reason(failure)
        kind = KNOWN_KIND if reason else classify(alone[failure.id].get("instant"), alone[failure.id].get("control"))
        judged.append({**dataclasses.asdict(failure), "kind": kind, "reason": reason, **({"alone": alone[failure.id]} if not reason else {})})

    report = {"label": args.label, "title": args.title or args.label, "at": args.at, "totals": totals, "not_run": not_run,
              "past_midnight": past_midnight, "failures": judged, "minutes": round((time.monotonic() - started) / 60)}
    (out / "report.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    (out / "report.md").write_text(render([report]), encoding="utf-8")
    print(render([report]))
    return 0


# ---- reports --------------------------------------------------------------------------------------------------------------


def render(reports: list[dict]) -> str:
    """The runs' findings in Markdown: date failures first, in full; the rest counted, with names."""
    lines = ["# Clock canary", ""]
    dated = [(r, f) for r in reports for f in r["failures"] if f["kind"] == DATE]
    lines.append("Tests that fail at a later instant because of the date: they fail there again alone, and pass alone at a "
                 f"{CONTROL_SECONDS}-second offset (docs/testing/CLOCK-CANARY.md).")
    lines.append("")
    lines += ["| Instant (UTC) | Clock | Tests | Date failures | Other failures | Suites not run |", "|---|---|---|---|---|---|"]
    for r in reports:
        others = sum(1 for f in r["failures"] if f["kind"] != DATE)
        lines.append(f"| {r['at']} | {r['title']} | {sum(r['totals'].values()):,} | {sum(1 for f in r['failures'] if f['kind'] == DATE)} "
                     f"| {others} | {len(r['not_run'])} |")
    lines.append("")
    if dated:
        lines += ["## Date failures", ""]
        for r, f in dated:
            lines += [f"### {f['name']}", "", f"{r['title']} ({f['suite']})", "", "```", f["message"] or "(no message)", "```", ""]
    else:
        lines += ["No test fails because of the date at these instants.", ""]
    for kind, heading in ((TOOL, "Failed at the control offset too (the tool or the machine)"), (FLAKY, "Passed when run again alone (flaky)"),
                          (KNOWN_KIND, "Cannot be judged under libfaketime")):
        found = [(r, f) for r in reports for f in r["failures"] if f["kind"] == kind]
        if found:
            lines += [f"## {heading}", ""]
            lines += [f"- {f['name']} ({r['label']}{'; ' + f['reason'] if f.get('reason') else ''})" for r, f in found]
            lines.append("")
    not_run = [(r, s) for r in reports for s in r["not_run"]]
    if not_run:
        lines += ["## Suites that did not run", ""] + [f"- {s} ({r['label']}): see the run's logs" for r, s in not_run] + [""]
    past_midnight = [(r, s) for r in reports for s in r["past_midnight"]]
    if past_midnight:
        lines += ["## Suites that ran past midnight in India", "", "Their last tests did not run at the instant's hour. Either they need "
                  "more parts (instants() in clock_canary.py), or one of their tests waits for midnight (WAIT_FOR_MIDNIGHT there).", ""]
        lines += [f"- {s} ({r['label']})" for r, s in past_midnight] + [""]
    return "\n".join(lines)


def missing_report(label: str, title: str, at: str) -> dict:
    return {"label": label, "title": title, "at": at, "totals": {}, "not_run": ["every suite (no report)"], "past_midnight": [],
            "failures": []}


def summary(args: argparse.Namespace) -> int:
    reports = []
    for directory in args.dirs:
        path = Path(directory) / "report.json"
        if path.exists():
            reports.append(json.loads(path.read_text(encoding="utf-8")))
        else:
            reports.append(missing_report(Path(directory).name, Path(directory).name, "?"))
    # The runs a workflow started, by instant and suite: one whose job ended without a report did not run.
    if args.expect:
        found = {r["label"] for r in reports}
        for instant in json.loads(args.expect):
            for suite in args.expect_suites.split(","):
                if f"{instant['label']}-{suite}" not in found:
                    reports.append(missing_report(f"{instant['label']}-{suite}", f"{instant['title']} ({suite})", instant["at"]))
    reports.sort(key=lambda r: (r["at"], r["label"]))
    print(render(reports))
    findings = any(f["kind"] == DATE for r in reports for f in r["failures"]) or any(r["not_run"] or r["past_midnight"] for r in reports)
    return 1 if args.fail_on_findings and findings else 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    commands = parser.add_subparsers(dest="command", required=True)
    listed = commands.add_parser("instants")
    listed.add_argument("--today", help="YYYY-MM-DD (default: today in India)")
    listed.add_argument("--only", help="labels to keep, comma-separated")
    commands.add_parser("projects")
    running = commands.add_parser("run")
    running.add_argument("--at", required=True, help='the instant, UTC: "YYYY-MM-DD HH:MM:SS"')
    running.add_argument("--label", required=True)
    running.add_argument("--title")
    running.add_argument("--out", required=True)
    running.add_argument("--suites", default="dotnet,web", help="dotnet, web or both (comma-separated)")
    running.add_argument("--parts", type=int, default=1, help="run the long suites in this many parts, each from the instant again")
    running.add_argument("--projects", help="only these .NET test projects (names, comma-separated)")
    running.add_argument("--xunit-filter", help='xUnit arguments for every assembly, such as "-class Namespace.Class"')
    running.add_argument("--web", help="only these web suites (paths under src/web, comma-separated)")
    running.add_argument("--vitest-files", nargs="*", help="only these test files of the web suites")
    running.add_argument("--pg-dir", default=os.path.join(os.environ.get("RUNNER_TEMP", "/tmp"), "clock-canary-pg"))
    running.add_argument("--pg-port", type=int, default=55432)
    summarised = commands.add_parser("summary")
    summarised.add_argument("dirs", nargs="*")
    summarised.add_argument("--fail-on-findings", action="store_true")
    summarised.add_argument("--expect", help="the instants the runs were for, as the instants command lists them (JSON)")
    summarised.add_argument("--expect-suites", default="dotnet,web", help="the suites run at each instant, comma-separated")
    args = parser.parse_args(argv)

    if args.command == "instants":
        today = dt.date.fromisoformat(args.today) if args.today else today_in_india()
        chosen = instants(today)
        if args.only:
            keep = set(args.only.split(","))
            chosen = [i for i in chosen if i.label in keep]
        print(json.dumps([i.as_json() for i in chosen]))
        return 0
    if args.command == "projects":
        print("\n".join(str(p.relative_to(REPO)) for p in test_projects()))
        return 0
    if args.command == "run":
        if not LIBFAKETIME.exists():
            raise SystemExit(f"libfaketime is not installed ({LIBFAKETIME}): apt-get install faketime.")
        if shutil.which("gcc") is None:
            raise SystemExit("gcc is needed to build the wait shim.")
        return run(args)
    return summary(args)


if __name__ == "__main__":
    sys.exit(main())
