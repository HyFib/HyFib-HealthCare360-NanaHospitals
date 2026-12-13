"""Tests of journey_shards.py: the end-to-end journeys split into CI's parts, and the check that every journey ran once.

Run with: python3 -m unittest discover -s .github/scripts -p "test_*.py"
"""

import contextlib
import io
import json
import shutil
import tempfile
import unittest
from pathlib import Path

import journey_shards as js

NS = js.NAMESPACE


def names(*short):
    return [NS + s for s in short]


def run(*args):
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        code = js.main(list(args))
    return code, out.getvalue()


def junit(cases):
    rows = "".join(f'<testcase classname="{c}" name="{n}" time="{t}"/>' for c, n, t in cases)
    return f'<?xml version="1.0" encoding="utf-8"?><testsuites><testsuite name="x">{rows}</testsuite></testsuites>'


class ListingTests(unittest.TestCase):
    def test_json_listing_of_any_shape_gives_the_namespace_classes_sorted_once(self):
        text = json.dumps({"assemblies": [{"name": "HyFib.HealthCare360.IntegrationTests", "classes": [
            NS + "Zeta", NS + "Alpha", NS + "Alpha", "Other.Namespace.Thing", {"type": NS + "Billing.Invoices"}]}]})
        self.assertEqual(js.classes_from_listing(text), names("Alpha", "Billing.Invoices", "Zeta"))

    def test_text_listing_one_class_per_line(self):
        text = f"﻿  {NS}Beta\r\n{NS}Alpha\nsome banner line\n\n"
        self.assertEqual(js.classes_from_listing(text), names("Alpha", "Beta"))

    def test_the_assembly_name_alone_is_not_a_class(self):
        self.assertEqual(js.classes_from_listing(json.dumps(["HyFib.HealthCare360.IntegrationTests"])), [])


class SplitTests(unittest.TestCase):
    def test_without_timings_classes_go_round_in_name_order(self):
        parts = js.split(names("A", "B", "C", "D", "E"), 2)
        self.assertEqual(parts, [names("A", "C", "E"), names("B", "D")])

    def test_every_class_in_exactly_one_part(self):
        classes = [f"{NS}C{i:03}" for i in range(137)]
        timings = {c: (i * 7) % 50 + 1 for i, c in enumerate(classes[:100])}
        for given in (None, timings):
            parts = js.split(classes, 6, given)
            flat = [c for p in parts for c in p]
            self.assertEqual(sorted(flat), classes)
            self.assertEqual(len(flat), len(set(flat)))

    def test_timings_balance_the_parts(self):
        timings = {NS + "Slow": 600, NS + "Mid1": 300, NS + "Mid2": 300, NS + "Fast": 10}
        parts = js.split(list(timings), 2, timings)
        totals = sorted(sum(timings[c] for c in p) for p in parts)
        self.assertEqual(totals, [600, 610])

    def test_a_class_with_no_time_counts_as_the_median(self):
        timings = {NS + "A": 100, NS + "B": 100, NS + "C": 100}
        parts = js.split(names("A", "B", "C", "New"), 2, timings)
        self.assertEqual(sorted(len(p) for p in parts), [2, 2])

    def test_same_input_same_split(self):
        classes = [f"{NS}C{i}" for i in range(40)]
        self.assertEqual(js.split(classes, 6), js.split(list(reversed(classes)), 6))


class PlanAndCheckTests(unittest.TestCase):
    def setUp(self):
        self.work = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.work)
        self.classes = names("Admissions", "Billing.Invoices", "Discharge", "Pharmacy", "Wards")
        (self.work / "listing.json").write_text(json.dumps(self.classes))

    def plan_all(self, parts=2):
        mine = {}
        for part in range(1, parts + 1):
            folder = self.work / "results" / f"journeys-part-{part}"
            folder.mkdir(parents=True)
            code, out = run("plan", "--listing", str(self.work / "listing.json"), "--part", str(part), "--parts", str(parts),
                            "--out", str(self.work / f"classes-{part}.txt"),
                            "--manifest", str(folder / f"journeys-part-{part}.json"))
            self.assertEqual(code, 0, out)
            mine[part] = (self.work / f"classes-{part}.txt").read_text().split()
        return mine

    def report(self, part, cases):
        path = self.work / "results" / f"journeys-part-{part}" / f"journeys-part-{part}.junit.xml"
        path.write_text(junit(cases))

    def report_all(self, mine):
        for part, classes in mine.items():
            self.report(part, [(c, f"{c}.Works", 2.5) for c in classes])

    def test_plan_writes_this_parts_classes(self):
        mine = self.plan_all()
        self.assertEqual(sorted(mine[1] + mine[2]), self.classes)

    def test_check_passes_when_every_class_ran_once_and_writes_timings_and_summary(self):
        self.report_all(self.plan_all())
        summary = self.work / "summary.md"
        code, out = run("check", "--dir", str(self.work / "results"), "--summary", str(summary),
                        "--timings-out", str(self.work / "timings.json"))
        self.assertEqual(code, 0, out)
        self.assertIn("5 test classes, 5 tests, in 2 parts.", summary.read_text())
        self.assertEqual(json.loads((self.work / "timings.json").read_text())[NS + "Wards"], 2.5)

    def test_check_finds_a_class_in_the_name_when_classname_is_the_assembly(self):
        mine = self.plan_all()
        for part, classes in mine.items():
            self.report(part, [("HyFib.HealthCare360.IntegrationTests", f"{c}.Works", 1) for c in classes])
        code, out = run("check", "--dir", str(self.work / "results"))
        self.assertEqual(code, 0, out)

    def test_check_fails_when_a_class_ran_no_test(self):
        mine = self.plan_all()
        self.report_all(mine)
        skipped = mine[1][0]
        self.report(1, [(c, f"{c}.Works", 1) for c in mine[1][1:]])
        code, out = run("check", "--dir", str(self.work / "results"))
        self.assertEqual(code, 1, out)
        self.assertIn(skipped, out)

    def test_check_fails_when_a_part_is_missing(self):
        mine = self.plan_all(parts=3)
        self.report_all(mine)
        shutil.rmtree(self.work / "results" / "journeys-part-3")
        code, out = run("check", "--dir", str(self.work / "results"))
        self.assertEqual(code, 1, out)
        self.assertIn("parts 1 to 3", out)

    def test_check_fails_when_parts_listed_different_classes(self):
        self.report_all(self.plan_all())
        path = self.work / "results" / "journeys-part-2" / "journeys-part-2.json"
        manifest = json.loads(path.read_text())
        manifest["all"].append(NS + "Extra")
        manifest["all_sha256"] = js.digest(manifest["all"])
        path.write_text(json.dumps(manifest))
        code, out = run("check", "--dir", str(self.work / "results"))
        self.assertEqual(code, 1, out)
        self.assertIn("different test classes", out)

    def test_check_refuses_a_report_with_a_doctype(self):
        mine = self.plan_all()
        self.report_all(mine)
        path = self.work / "results" / "journeys-part-1" / "journeys-part-1.junit.xml"
        path.write_text('<?xml version="1.0"?><!DOCTYPE x [<!ENTITY a "b">]>' + junit([]).split("?>", 1)[1])
        code, out = run("check", "--dir", str(self.work / "results"))
        self.assertEqual(code, 1, out)
        self.assertIn("DOCTYPE", out)

    def test_plan_fails_on_an_empty_listing(self):
        (self.work / "listing.json").write_text("[]")
        code, out = run("plan", "--listing", str(self.work / "listing.json"), "--part", "1", "--parts", "2",
                        "--out", str(self.work / "c.txt"), "--manifest", str(self.work / "m.json"))
        self.assertEqual(code, 1, out)

    def test_plan_fails_when_a_part_would_be_empty(self):
        (self.work / "listing.json").write_text(json.dumps(names("Only")))
        code, out = run("plan", "--listing", str(self.work / "listing.json"), "--part", "2", "--parts", "2",
                        "--out", str(self.work / "c.txt"), "--manifest", str(self.work / "m.json"))
        self.assertEqual(code, 1, out)


if __name__ == "__main__":
    unittest.main()
