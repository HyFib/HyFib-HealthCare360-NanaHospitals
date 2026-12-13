#!/usr/bin/env python3
"""Lists the failed tests of a run's JUnit reports, with their messages, as the last lines of a CI job's log.

A failed journey's report is followed by everything the server under test logged meanwhile, tens of thousands of lines
that bury the test's name and message, so ci.yml prints them again, alone, when a .NET test step fails.

  python .github/scripts/list_failed_tests.py <folder> [<folder> ...]

Reads every *.junit.xml under the folders. Always exits 0: the job has already failed. Python 3.9 or later, standard
library only.
"""

from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def failures(report: Path) -> list[tuple[str, str, str]]:
    """(test, message, details) of each failed test in a JUnit report. A report with a DOCTYPE, which xUnit never
    writes, is skipped rather than expanded."""
    data = report.read_bytes()
    if b"<!doctype" in data.lower():
        return [(report.name, "The report declares a DOCTYPE and was not read.", "")]
    found = []
    for case in ET.fromstring(data).iter("testcase"):
        problem = case.find("failure")
        if problem is None:
            problem = case.find("error")
        if problem is not None:
            found.append((case.get("name") or "", problem.get("message") or "", problem.text or ""))
    return found


def main(argv: list[str]) -> int:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    reports = sorted(p for folder in argv for p in Path(folder).rglob("*.junit.xml"))
    failed = 0
    for report in reports:
        try:
            found = failures(report)
        except (OSError, ET.ParseError) as error:
            print(f"Could not read {report.name}: {error}")
            continue
        for name, message, details in found:
            failed += 1
            print(f"FAILED {name}")
            print(f"  {message}")
            for line in details.splitlines()[:25]:
                print(f"    {line}")
    if not failed:
        print(f"No failed test in the {len(reports)} test report(s): the run failed before its tests ended, or outside them.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
