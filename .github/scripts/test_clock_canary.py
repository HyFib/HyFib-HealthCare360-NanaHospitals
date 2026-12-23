"""Tests of clock_canary.py: the instants it checks, how it runs the suites there, its database, how it reads results, and how
it judges a failure.

Run with: python3 -m unittest discover -s .github/scripts -p "test_*.py"
"""

import contextlib
import datetime as dt
import io
import json
import re
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import clock_canary as cc

XUNIT = """<?xml version="1.0" encoding="utf-8"?>
<assemblies>
  <assembly name="HyFib.HealthCare360.IntegrationTests.dll" total="4" failed="2">
    <collection>
      <test name="Ns.DoctorFeeTdsTests.Fees_are_taxed" type="Ns.DoctorFeeTdsTests" method="Fees_are_taxed" result="Fail">
        <failure><message>HttpRequestException : 422 TDS rates on professional fees for 2027-28 are not set up.</message>
          <stack-trace>at Ns.DoctorFeeTdsTests.Fees_are_taxed()</stack-trace></failure>
      </test>
      <test name="Ns.Other.Passes" type="Ns.Other" method="Passes" result="Pass" />
      <test name="Ns.Other.Skipped" type="Ns.Other" method="Skipped" result="Skip" />
      <test name="Ns.Theory.Case(day: 1)" type="Ns.Theory" method="Case" result="Fail"><failure><message>no</message></failure></test>
    </collection>
  </assembly>
</assemblies>
"""


def vitest_report(suite: str) -> dict:
    base = cc.REPO / "src" / "web" / suite
    return {
        "numTotalTests": 3,
        "testResults": [
            {
                "name": str(base / "src" / "modules" / "emr" / "ImmunizationForm.test.tsx"),
                "assertionResults": [
                    {"fullName": "recording an immunisation by its card code names the vaccine", "status": "failed",
                     "failureMessages": ["\x1b[31mAssertionError: expected false to be true\x1b[39m\n    at node_modules/vitest/x.js:1:1\n    at ImmunizationForm.test.tsx:96:5"]},
                    {"fullName": "recording an immunisation by its card code keeps a typed name", "status": "passed", "failureMessages": []},
                ],
            },
            {"name": str(base / "src" / "lib" / "dates.test.ts"), "assertionResults": [{"fullName": "formats", "status": "passed"}]},
        ],
    }


class Instants(unittest.TestCase):
    def test_from_1_december_2026(self):
        found = {i.label: i.as_json()["at"] for i in cc.instants(dt.date(2026, 12, 1))}
        self.assertEqual(found, {
            "in-45-days": "2027-01-15 05:00:00",
            "1-january": "2027-01-01 05:00:00",
            "1-april": "2027-04-01 05:00:00",
            "29-february": "2028-02-29 05:00:00",
            "sunday-evening": "2026-12-06 15:30:00",
            "late-evening": "2026-12-02 18:15:00",
        })

    def test_on_the_day_itself_the_next_one_comes_a_year_or_a_week_later(self):
        found = {i.label: i.utc.date() for i in cc.instants(dt.date(2028, 2, 29))}
        self.assertEqual(found["29-february"], dt.date(2032, 2, 29))
        self.assertEqual(found["1-april"], dt.date(2028, 4, 1))
        sunday = {i.label: i.utc.date() for i in cc.instants(dt.date(2026, 12, 6))}["sunday-evening"]
        self.assertEqual(sunday, dt.date(2026, 12, 13))
        april = {i.label: i.utc.date() for i in cc.instants(dt.date(2027, 4, 1))}["1-april"]
        self.assertEqual(april, dt.date(2028, 4, 1))

    def test_the_late_evening_is_one_that_a_test_fails_in_again_and_that_the_integration_tests_run_in(self):
        late = next(i for i in cc.instants(dt.date(2026, 12, 1)) if i.label == "late-evening")
        hour = late.utc.astimezone(cc.IST).time()
        self.assertGreaterEqual(hour, dt.time(23, 15), "45 minutes ahead is tomorrow")
        self.assertLess(hour, dt.time(23, 55), "from then on they wait for midnight to pass")
        self.assertGreater(late.as_json()["parts"], 1, "they take longer than is left")

    def test_the_workflow_names_them_all_and_a_pull_request_runs_some_of_them(self):
        workflow = (cc.REPO / ".github" / "workflows" / "clock-canary.yml").read_text(encoding="utf-8")
        labels = [i.label for i in cc.instants(dt.date(2026, 12, 1))]
        self.assertEqual(re.search(r"by label \((.+?)\)", workflow).group(1).split(", "), labels)
        for label in re.search(r"'pull_request' && '(.+?)'", workflow).group(1).split(","):
            self.assertIn(label, labels)

    def test_the_command_lists_them_as_json_and_keeps_only_those_asked_for(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(cc.main(["instants", "--today", "2026-12-01", "--only", "1-april,sunday-evening"]), 0)
        self.assertEqual([i["label"] for i in json.loads(out.getvalue())], ["1-april", "sunday-evening"])

    def test_the_offset_is_whole_seconds_with_its_sign(self):
        now = dt.datetime(2026, 12, 1, 12, 0, 0, tzinfo=dt.timezone.utc)
        self.assertEqual(cc.offset_spec(now + dt.timedelta(days=1, seconds=0.4), now), "+86400")
        self.assertEqual(cc.offset_spec(now - dt.timedelta(minutes=2), now), "-120")

    def test_today_is_india_s(self):
        self.assertEqual(cc.today_in_india(dt.datetime(2026, 12, 31, 19, 0, tzinfo=dt.timezone.utc)), dt.date(2027, 1, 1))


class Running(unittest.TestCase):
    """Runs at 23:45 in India of fake suites, each of which takes some minutes of a fake clock: a part of the .NET ones, as many
    for each of its test classes. The .NET ones have two tests that fail from 23:15."""

    INSTANT = dt.datetime(2026, 12, 12, 18, 15, tzinfo=dt.timezone.utc)

    def canary(self, *options: str, minutes: int) -> tuple[dict, list[tuple[str, list[str], dt.datetime]]]:
        """The run's report, and what it started: the name of each result file, the arguments, and what the clock read."""
        started = []
        real = dt.datetime(2026, 12, 11, 4, 0, tzinfo=dt.timezone.utc)

        def start(out, arguments, clock):
            nonlocal real
            started.append((out.stem, arguments, clock.now()))
            real += dt.timedelta(minutes=minutes * max(arguments.count("-class"), 1))

        def dotnet(project, clock, database, out, arguments, log):
            self.assertEqual(database.start.call_args, mock.call(clock), "the database is on the tests' clock")
            late = clock.now().astimezone(cc.IST).time() >= dt.time(23, 15)
            out.write_text(XUNIT if late else XUNIT.replace('result="Fail"', 'result="Pass"'), encoding="utf-8")
            start(out, arguments, clock)
            return True, out

        def vitest(suite, clock, out, arguments, log):
            passed = vitest_report(suite)["testResults"][1]
            out.write_text(json.dumps({"testResults": [passed]}), encoding="utf-8")
            start(out, arguments, clock)
            return True, out

        def process(command, **_):
            return mock.Mock(stdout=b'["N.C", "N.A", "N.B"]\n' + (b"" if "-noColor" in command else b"\x1b[0m"))  # the classes, as on Linux

        projects = [Path("tests") / f"{name}.csproj" for name in (cc.INTEGRATION_ASSEMBLY, "Other.Tests")]
        self.log = io.StringIO()
        with tempfile.TemporaryDirectory() as folder, contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(self.log), \
                mock.patch.multiple(cc, utc_now=lambda: real, run_dotnet=dotnet, run_vitest=vitest, test_projects=lambda: projects,
                                    Postgres=lambda root, port: mock.Mock(root=root, as_user=[]), LIBFAKETIME=Path(__file__),
                                    assembly_executable=lambda project: Path(__file__)), \
                mock.patch.object(cc.shutil, "which", return_value="/usr/bin/gcc"), \
                mock.patch.object(cc.subprocess, "run", side_effect=process):
            cc.main(["run", "--at", f"{self.INSTANT:%Y-%m-%d %H:%M:%S}", "--label", "late-evening", "--out", folder,
                     "--pg-dir", str(Path(folder) / "pg"), *options])
            return json.loads((Path(folder) / "report.json").read_text(encoding="utf-8")), started

    def test_the_long_suites_run_in_parts_and_every_one_starts_at_the_instant(self):
        report, started = self.canary("--parts", "2", minutes=7)
        suites = started[:9]
        left_out = [argument for test in cc.WAIT_FOR_MIDNIGHT for argument in ("-method-", test)]
        self.assertEqual([(name, arguments) for name, arguments, _ in suites], [
            ("HyFib.HealthCare360.IntegrationTests-1-of-2", ["-class", "N.A", "-class", "N.C", *left_out]),
            ("HyFib.HealthCare360.IntegrationTests-2-of-2", ["-class", "N.B", *left_out]),
            ("Other.Tests", []),
            ("web-apps-executive", []),
            ("web-apps-portal", []),
            ("web-apps-staff-1-of-2", ["--shard=1/2"]),
            ("web-apps-staff-2-of-2", ["--shard=2/2"]),
            ("web-packages-core", []),
            ("web-packages-ui", []),
        ])
        self.assertEqual({clock for _, _, clock in suites}, {self.INSTANT})
        self.assertEqual(report["totals"], {"dotnet:HyFib.HealthCare360.IntegrationTests": 8, "dotnet:Other.Tests": 4,
                                            "web:apps/executive": 1, "web:apps/portal": 1, "web:apps/staff": 2, "web:packages/core": 1,
                                            "web:packages/ui": 1})
        self.assertEqual((report["not_run"], report["past_midnight"]), ([], []))

    def test_a_part_of_the_integration_tests_that_runs_past_midnight_runs_again_in_two_halves_and_counts_once(self):
        suite = cc.INTEGRATION_ASSEMBLY
        report, started = self.canary("--suites", "dotnet", "--projects", suite, "--parts", "2", minutes=8)
        self.assertEqual([(name, [a for a in arguments if a.startswith("N.")]) for name, arguments, _ in started[:4]], [
            (f"{suite}-1-of-2", ["N.A", "N.C"]),  # 16 minutes
            (f"{suite}-1-of-2-1-of-2", ["N.A"]),
            (f"{suite}-1-of-2-2-of-2", ["N.C"]),
            (f"{suite}-2-of-2", ["N.B"]),
        ])
        self.assertEqual({clock for _, _, clock in started[:4]}, {self.INSTANT})
        self.assertEqual((report["totals"], len(report["failures"])), ({f"dotnet:{suite}": 12}, 6))
        self.assertEqual(report["past_midnight"], [])
        self.assertIn(f"[00:01:00] dotnet:{suite}-1-of-2 ran past midnight", self.log.getvalue())
        self.assertIn(f"[23:53:00] dotnet:{suite}-1-of-2-1-of-2: 4 tests, 2 failed", self.log.getvalue())

    def test_a_class_still_running_at_midnight_by_itself_is_listed(self):
        suite = f"dotnet:{cc.INTEGRATION_ASSEMBLY}"
        report, _ = self.canary("--suites", "dotnet", "--projects", cc.INTEGRATION_ASSEMBLY, "--parts", "2", minutes=15)
        self.assertEqual(report["past_midnight"], [f"{suite}-1-of-2-1-of-2", f"{suite}-1-of-2-2-of-2", f"{suite}-2-of-2"])

    def test_the_tests_that_wait_for_midnight_are_still_called_that(self):
        for test in cc.WAIT_FOR_MIDNIGHT:
            class_name, method = test.split(".")[-2:]
            source = cc.REPO / "tests" / cc.INTEGRATION_ASSEMBLY / f"{class_name}.cs"
            self.assertIn(f"public async Task {method}()", source.read_text(encoding="utf-8"), "a part that ran it would go on past midnight")

    def test_a_test_that_fails_late_in_the_evening_fails_again_alone_at_the_instant_however_long_the_others_took(self):
        report, started = self.canary("--suites", "dotnet", minutes=8)
        alone = [(arguments[1], clock.astimezone(cc.IST).time()) for _, arguments, clock in started if arguments[:1] == ["-method"]]
        self.assertEqual(alone[:2], [("Ns.DoctorFeeTdsTests.Fees_are_taxed", dt.time(23, 45)), ("Ns.Theory.Case", dt.time(23, 45))])
        self.assertTrue(all(hour < dt.time(23, 15) for _, hour in alone[2:]), "at the 2-minute offset")
        self.assertEqual({f["kind"] for f in report["failures"]}, {cc.DATE})

    def test_a_suite_still_running_at_midnight_in_india_is_listed(self):
        report, _ = self.canary("--suites", "dotnet", "--projects", "Other.Tests", minutes=14)
        self.assertEqual(report["past_midnight"], [])
        report, _ = self.canary("--suites", "dotnet", "--projects", "Other.Tests", minutes=15)
        self.assertEqual(report["past_midnight"], ["dotnet:Other.Tests"])


class Results(unittest.TestCase):
    def test_an_xunit_file_gives_its_count_and_its_failures_by_type_and_method(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "r.xml"
            path.write_text(XUNIT, encoding="utf-8")
            total, failures = cc.parse_xunit(path, "HyFib.HealthCare360.IntegrationTests")
        self.assertEqual(total, 4)
        self.assertEqual([f.id for f in failures], ["Ns.DoctorFeeTdsTests.Fees_are_taxed", "Ns.Theory.Case"])
        self.assertEqual(failures[0].suite, "dotnet:HyFib.HealthCare360.IntegrationTests")
        self.assertIn("2027-28 are not set up", failures[0].message)

    def test_a_vitest_report_gives_each_failure_by_its_file_in_the_suite_and_its_full_name(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "r.json"
            path.write_text(json.dumps(vitest_report("apps/staff")), encoding="utf-8")
            total, failures = cc.parse_vitest(path, "apps/staff")
        self.assertEqual(total, 3)
        self.assertEqual(len(failures), 1)
        self.assertEqual(failures[0].id, "src/modules/emr/ImmunizationForm.test.tsx::recording an immunisation by its card code names the vaccine")
        self.assertEqual(failures[0].suite, "web:apps/staff")
        self.assertEqual(failures[0].message, "AssertionError: expected false to be true\n    at ImmunizationForm.test.tsx:96:5")


class Messages(unittest.TestCase):
    def test_a_failure_keeps_its_assertion_and_the_test_s_frames_not_the_page_or_node_modules(self):
        message = ("\x1b[31mAssertionError: expected false to be true // Object.is equality\x1b[39m\n\nIgnored nodes: comments, script, style\n"
                   "<html\n  class=\"r6pzz3z\"\n>\n  <body />\n</html>\n    at node_modules/vitest/dist/x.js:1:1\n"
                   "    at src/modules/emr/ImmunizationForm.test.tsx:96:43")
        self.assertEqual(cc.short(message), "AssertionError: expected false to be true // Object.is equality\n"
                                            "    at src/modules/emr/ImmunizationForm.test.tsx:96:43")


class Judging(unittest.TestCase):
    def test_only_a_test_that_fails_again_alone_and_passes_at_the_control_offset_fails_because_of_the_date(self):
        self.assertEqual(cc.classify(False, True), cc.DATE)
        self.assertEqual(cc.classify(False, False), cc.TOOL)
        self.assertEqual(cc.classify(True, True), cc.FLAKY)
        self.assertEqual(cc.classify(True, False), cc.FLAKY)
        self.assertEqual(cc.classify(None, True), cc.TOOL)
        self.assertEqual(cc.classify(False, None), cc.TOOL)

    def test_the_tests_libfaketime_cannot_judge_are_known_by_class(self):
        failure = cc.Failure("dotnet:HyFib.HealthCare360.IntegrationTests", "HyFib.HealthCare360.IntegrationTests.KeyRotationTests.Any", "x", "")
        self.assertIn("file's write time", cc.known_reason(failure))
        platform = cc.Failure("dotnet:HyFib.HealthCare360.Platform.Tests", "HyFib.HealthCare360.Platform.Tests.KeyRotationTests.Any", "x", "")
        self.assertIn("file's write time", cc.known_reason(platform))
        self.assertIsNone(cc.known_reason(cc.Failure("dotnet:A", "HyFib.HealthCare360.IntegrationTests.DoctorFeeTdsTests.X", "x", "")))

    def test_the_test_projects_are_those_under_tests_that_build_on_linux(self):
        names = [p.stem for p in cc.test_projects()]
        self.assertIn("HyFib.HealthCare360.IntegrationTests", names)
        self.assertIn("HyFib.HealthCare360.Modules.HR.Tests", names)
        self.assertNotIn("HyFib.HealthCare360.Desktop.Tests", names)


class Database(unittest.TestCase):
    def test_a_database_kept_from_an_earlier_run_is_given_this_run_s_password(self):
        with tempfile.TemporaryDirectory() as root:
            (Path(root) / "data").mkdir()
            calls = []
            with mock.patch.object(cc.Postgres, "_bin", return_value=Path("/pg/bin")), \
                    mock.patch.object(cc.subprocess, "run", side_effect=lambda args, **kw: calls.append((args, kw.get("input")))):
                database = cc.Postgres(Path(root), 55432)
                database.start(cc.Clock(Path("waitshim.so"), "+120"))
            self.assertEqual([Path(args[len(database.as_user)]).name for args, _ in calls], ["pg_ctl", "psql"], "kept as it is, and started")
            self.assertEqual(calls[1][1], f"ALTER ROLE postgres PASSWORD '{database.password}';\n")


class Reports(unittest.TestCase):
    REPORT = {
        "label": "1-april", "title": "Thu 01 Apr 2027, 10:30 IST", "at": "2027-04-01 05:00:00",
        "totals": {"dotnet:A": 10, "web:apps/staff": 5}, "not_run": [], "past_midnight": [],
        "failures": [
            {"suite": "dotnet:A", "id": "N.T.M", "name": "N.T.M", "message": "422 not set up", "kind": cc.DATE, "reason": None},
            {"suite": "dotnet:A", "id": "N.K.M", "name": "N.K.M", "message": "", "kind": cc.KNOWN_KIND, "reason": "file times"},
            {"suite": "dotnet:A", "id": "N.P.M", "name": "N.P.M", "message": "", "kind": cc.TOOL, "reason": None},
        ],
    }

    def write(self, folder: str, report: dict) -> str:
        directory = Path(folder) / report["label"]
        directory.mkdir()
        (directory / "report.json").write_text(json.dumps(report), encoding="utf-8")
        return str(directory)

    def test_a_date_failure_is_shown_in_full_and_the_others_by_name(self):
        text = cc.render([self.REPORT])
        self.assertIn("### N.T.M", text)
        self.assertIn("422 not set up", text)
        self.assertIn("| 2027-04-01 05:00:00 | Thu 01 Apr 2027, 10:30 IST | 15 | 1 | 2 | 0 |", text)
        self.assertIn("- N.K.M (1-april; file times)", text)
        self.assertIn("- N.P.M (1-april)", text)

    def test_the_summary_fails_on_a_date_failure_only_when_asked(self):
        with tempfile.TemporaryDirectory() as folder:
            directory = self.write(folder, self.REPORT)
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(cc.main(["summary", directory]), 0)
                self.assertEqual(cc.main(["summary", directory, "--fail-on-findings"]), 1)

    def test_a_run_without_a_report_or_with_a_suite_not_run_fails_the_summary(self):
        clean = dict(self.REPORT, failures=[], label="clean")
        with tempfile.TemporaryDirectory() as folder:
            directory = self.write(folder, clean)
            missing = str(Path(folder) / "missing")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(cc.main(["summary", directory, "--fail-on-findings"]), 0)
                self.assertEqual(cc.main(["summary", directory, missing, "--fail-on-findings"]), 1)
            self.assertIn("No test fails because of the date", out.getvalue())
            self.assertIn("every suite (no report)", out.getvalue())

    def test_a_suite_that_ran_past_midnight_in_india_fails_the_summary(self):
        late = dict(self.REPORT, failures=[], label="late-evening-dotnet", past_midnight=["dotnet:A-3-of-8"])
        with tempfile.TemporaryDirectory() as folder:
            directory = self.write(folder, late)
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(cc.main(["summary", directory, "--fail-on-findings"]), 1)
            self.assertIn("- dotnet:A-3-of-8 (late-evening-dotnet)", out.getvalue())

    def test_a_run_the_workflow_started_whose_job_left_no_report_fails_the_summary(self):
        expect = json.dumps([{"label": "1-april", "title": "Thu 01 Apr 2027", "at": "2027-04-01 05:00:00"}])
        clean = dict(self.REPORT, failures=[], label="1-april-dotnet")
        with tempfile.TemporaryDirectory() as folder:
            directory = self.write(folder, clean)
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(cc.main(["summary", directory, "--expect", expect, "--expect-suites", "dotnet", "--fail-on-findings"]), 0)
                self.assertEqual(cc.main(["summary", directory, "--expect", expect, "--fail-on-findings"]), 1)
                self.assertEqual(cc.main(["summary", "--expect", expect, "--fail-on-findings"]), 1)
            self.assertIn("- every suite (no report) (1-april-web)", out.getvalue())


if __name__ == "__main__":
    unittest.main()
