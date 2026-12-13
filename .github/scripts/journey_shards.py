#!/usr/bin/env python3
"""Splits the end-to-end journeys (tests/HyFib.HealthCare360.IntegrationTests) across CI's parallel parts, and checks
afterwards that every journey ran, each in exactly one part.

The journeys share one server and one database per test process, so they run one at a time: some 2,350 of them took
58 minutes in one process on 12 December 2026. CI (ci.yml, job "journeys") runs them in several parts instead, each on
a runner of its own with its own PostgreSQL, server and database, and each part runs whole test classes.

  plan   reads the test classes the journeys' executable lists (-list classes/json, or the text listing), and writes the
         classes of one part, one per line, and a manifest of the part (its classes and the whole list).
  check  reads every part's manifest and JUnit report: every part must report the same list, the parts' classes must
         cover it with no class in two parts, and each part's report must hold a test of each of its classes. It writes
         each class's time, for --timings next time, and a summary of the parts.
  times  reads such a file of times (from main's last passing run, as CI fetches it) and writes it back cleaned: only
         journeys' classes, and only times that are numbers of seconds; an unreadable file becomes no times ({}).

The parts are balanced by each class's time in --timings (a JSON object, class name to seconds; written by check) when
one is given: the slowest classes first, each to the part with the least time so far, a class with no time counted at
the median. Without it, the classes go to the parts in turn, in name order. Either way every part computes the same
split from the same list and the same times, so no part needs to hear from another.

  python3 .github/scripts/journey_shards.py plan --listing classes.json --part 2 --parts 6 --out classes.txt --manifest part-2.json
  python3 .github/scripts/journey_shards.py check --dir results/ [--summary $GITHUB_STEP_SUMMARY] [--timings-out timings.json]
  python3 .github/scripts/journey_shards.py times --input journey-timings.json --out timings.json

Exit codes: 0 done; 1 the check failed, or the listing named no class; 2 a file could not be read.
Python 3.9 or later, standard library only. Tests: python3 -m unittest discover -s .github/scripts -p "test_*.py"
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import re
import statistics
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

NAMESPACE = "HyFib.HealthCare360.IntegrationTests."
CLASS_NAME = re.compile(r"^[A-Za-z_][\w.+`]*$")


def classes_from_listing(text: str) -> list[str]:
    """The test classes in what the xUnit executable printed for -list classes (JSON or text), sorted, each once.

    The JSON's shape is not relied on: every string in it that names a class of the journeys' namespace counts."""
    found: set[str] = set()
    stripped = text.strip().lstrip("﻿")
    data = None
    if stripped[:1] in "[{":
        try:
            data = json.loads(stripped)
        except json.JSONDecodeError:
            data = None
    if data is not None:
        stack = [data]
        while stack:
            item = stack.pop()
            if isinstance(item, str):
                if item.startswith(NAMESPACE) and CLASS_NAME.match(item):
                    found.add(item)
            elif isinstance(item, dict):
                stack.extend(item.keys())
                stack.extend(item.values())
            elif isinstance(item, list):
                stack.extend(item)
    else:
        for line in stripped.splitlines():
            name = line.strip()
            if name.startswith(NAMESPACE) and CLASS_NAME.match(name):
                found.add(name)
    return sorted(found)


def clean_timings(data: object) -> dict[str, float]:
    """The times in a file of times that can be trusted to balance the parts: journeys' class names to finite seconds of
    zero or more. Anything else in it (another shape, other names, text, NaN) is left out."""
    if not isinstance(data, dict):
        return {}
    clean: dict[str, float] = {}
    for name, seconds in data.items():
        if not (isinstance(name, str) and name.startswith(NAMESPACE) and CLASS_NAME.match(name)):
            continue
        if isinstance(seconds, bool) or not isinstance(seconds, (int, float)):
            continue
        try:
            value = float(seconds)
        except OverflowError:
            continue
        if math.isfinite(value) and value >= 0:
            clean[name] = value
    return dict(sorted(clean.items()))


def split(classes: list[str], parts: int, timings: dict[str, float] | None = None) -> list[list[str]]:
    """The classes of each part (index 0 is part 1), each class in exactly one part."""
    if parts < 1:
        raise ValueError("parts must be at least 1")
    ordered = sorted(set(classes))
    result: list[list[str]] = [[] for _ in range(parts)]
    listed = set(ordered)
    known = {name: seconds for name, seconds in clean_timings(timings or {}).items() if name in listed}
    if not known:
        for index, name in enumerate(ordered):
            result[index % parts].append(name)
        return result
    fallback = statistics.median(known.values())
    weight = {name: known.get(name, fallback) for name in ordered}
    totals = [0.0] * parts
    for name in sorted(ordered, key=lambda n: (-weight[n], n)):
        target = min(range(parts), key=lambda p: (totals[p], p))
        result[target].append(name)
        totals[target] += weight[name]
    return [sorted(part) for part in result]


def digest(classes: list[str]) -> str:
    return hashlib.sha256("\n".join(classes).encode("utf-8")).hexdigest()


def junit_cases(path: Path) -> list[tuple[str, str, float]]:
    """(class, test name, seconds) of each test case in a JUnit report.

    A report with a DOCTYPE is refused: xUnit writes none, and refusing it keeps entity expansion out of the parse."""
    data = path.read_bytes()
    if b"<!doctype" in data.lower():
        raise ET.ParseError(f"{path.name} declares a DOCTYPE, which a JUnit report from xUnit never does")
    cases = []
    for case in ET.fromstring(data).iter("testcase"):
        name = case.get("name") or ""
        classname = case.get("classname") or ""
        try:
            seconds = float(case.get("time") or 0)
        except ValueError:
            seconds = 0.0
        cases.append((classname, name, seconds))
    return cases


def class_of(classname: str, name: str, known: set[str]) -> str | None:
    """The journeys' class a JUnit test case belongs to: its classname, or else the longest known class its name starts
    with (a report may put the class in the name alone)."""
    if classname in known:
        return classname
    candidates = [c for c in known if name.startswith(c + ".") or classname.startswith(c + ".")]
    return max(candidates, key=len) if candidates else None


def plan(args: argparse.Namespace) -> int:
    try:
        text = Path(args.listing).read_text(encoding="utf-8-sig")
        timings = json.loads(Path(args.timings).read_text(encoding="utf-8-sig")) if args.timings and Path(args.timings).exists() else None
    except (OSError, json.JSONDecodeError) as error:
        print(f"Could not read the listing or the timings: {error}")
        return 2
    classes = classes_from_listing(text)
    if not classes:
        print(f"The listing in {args.listing} names no test class of {NAMESPACE.rstrip('.')}: nothing would run.")
        return 1
    if not 1 <= args.part <= args.parts:
        print(f"Part {args.part} is not one of 1 to {args.parts}.")
        return 1
    parts = split(classes, args.parts, timings)
    mine = parts[args.part - 1]
    if not mine:
        print(f"Part {args.part} of {args.parts} has no class: there are fewer classes ({len(classes)}) than parts.")
        return 1
    known = {name: s for name, s in clean_timings(timings or {}).items() if name in set(classes)}
    Path(args.out).write_text("\n".join(mine) + "\n", encoding="utf-8")
    manifest = {"part": args.part, "parts": args.parts, "classes": mine, "all": classes, "all_sha256": digest(classes)}
    Path(args.manifest).write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
    print(f"Part {args.part} of {args.parts}: {len(mine)} of {len(classes)} test classes.")
    if known:
        fallback = statistics.median(known.values())
        expected = [sum(known.get(name, fallback) for name in part) / 60 for part in parts]
        print(f"Balanced by the times of {len(known)} of the classes: this part about {expected[args.part - 1]:.1f} min, "
              f"the longest part about {max(expected):.1f} min, the parts {sum(expected):.1f} min in all.")
    else:
        print("No times of the classes were given, so the classes went to the parts in turn, in name order.")
    return 0


def times(args: argparse.Namespace) -> int:
    """Always succeeds: a missing or broken file of times only means the parts are not balanced by time this run."""
    try:
        data = json.loads(Path(args.input).read_text(encoding="utf-8-sig"))
    except (OSError, ValueError) as error:
        print(f"No usable times of the classes ({error}), so none are passed on.")
        data = {}
    clean = clean_timings(data)
    Path(args.out).write_text(json.dumps(clean, separators=(",", ":")) + "\n", encoding="utf-8")
    print(f"Times of {len(clean)} test classes, {sum(clean.values()) / 60:.1f} min in all.")
    return 0


def check(args: argparse.Namespace) -> int:
    folder = Path(args.dir)
    manifests = sorted(folder.rglob("journeys-part-*.json"))
    problems: list[str] = []
    if not manifests:
        print(f"No part's manifest (journeys-part-*.json) in {folder}.")
        return 1
    try:
        parts = [json.loads(path.read_text(encoding="utf-8")) for path in manifests]
    except (OSError, json.JSONDecodeError) as error:
        print(f"Could not read a manifest: {error}")
        return 2

    expected = parts[0]["parts"]
    numbers = sorted(p["part"] for p in parts)
    if numbers != list(range(1, expected + 1)):
        problems.append(f"Expected the manifests of parts 1 to {expected}, found parts {numbers}.")
    if len({p["all_sha256"] for p in parts}) != 1 or len({p["parts"] for p in parts}) != 1:
        problems.append("The parts listed different test classes, or split them into different numbers of parts.")
    every = set(parts[0]["all"])
    seen: dict[str, int] = {}
    for p in parts:
        for name in p["classes"]:
            if name in seen:
                problems.append(f"{name} ran in part {seen[name]} and in part {p['part']}.")
            seen[name] = p["part"]
    missing = sorted(every - set(seen))
    if missing:
        problems.append(f"{len(missing)} test classes ran in no part: {', '.join(missing[:20])}")
    extra = sorted(set(seen) - every)
    if extra:
        problems.append(f"{len(extra)} classes ran that the listing does not name: {', '.join(extra[:20])}")

    timings: dict[str, float] = {}
    rows = []
    for p in sorted(parts, key=lambda x: x["part"]):
        reports = sorted(folder.rglob(f"journeys-part-{p['part']}.junit.xml"))
        if len(reports) != 1:
            problems.append(f"Part {p['part']}: expected one JUnit report, found {len(reports)}.")
            continue
        try:
            cases = junit_cases(reports[0])
        except (OSError, ET.ParseError) as error:
            problems.append(f"Part {p['part']}: the JUnit report could not be read: {error}")
            continue
        assigned = set(p["classes"])
        ran: dict[str, float] = {}
        unknown = 0
        for classname, name, seconds in cases:
            owner = class_of(classname, name, assigned)
            if owner is None:
                unknown += 1
                continue
            ran[owner] = ran.get(owner, 0.0) + seconds
        if not cases:
            problems.append(f"Part {p['part']}: its JUnit report holds no test.")
        absent = sorted(assigned - set(ran))
        if absent:
            problems.append(f"Part {p['part']}: no test of {len(absent)} of its classes in its report: {', '.join(absent[:20])}")
        if unknown:
            problems.append(f"Part {p['part']}: {unknown} tests in its report belong to none of its classes.")
        timings.update(ran)
        slowest = sorted(ran.items(), key=lambda kv: -kv[1])[:3]
        rows.append((p["part"], len(assigned), len(cases), sum(ran.values()), slowest))

    lines = ["### End-to-end journeys, by part", "", "| Part | Classes | Tests | Test time | Slowest classes |", "|---|---|---|---|---|"]
    for part, classes, tests, seconds, slowest in rows:
        names = ", ".join(f"{name.removeprefix(NAMESPACE)} ({s / 60:.1f} min)" for name, s in slowest)
        lines.append(f"| {part} | {classes} | {tests} | {seconds / 60:.1f} min | {names} |")
    lines.append("")
    lines.append(f"{len(every)} test classes, {sum(r[2] for r in rows)} tests, in {len(parts)} parts.")
    report = "\n".join(lines)
    print(report)
    if args.summary:
        with open(args.summary, "a", encoding="utf-8") as summary:
            summary.write(report + "\n")
    if args.timings_out:
        Path(args.timings_out).write_text(json.dumps(dict(sorted(timings.items())), indent=1) + "\n", encoding="utf-8")

    for problem in problems:
        print(f"::error title=End-to-end journeys::{problem}")
    return 1 if problems else 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    p = commands.add_parser("plan")
    p.add_argument("--listing", required=True)
    p.add_argument("--part", type=int, required=True)
    p.add_argument("--parts", type=int, required=True)
    p.add_argument("--timings")
    p.add_argument("--out", required=True)
    p.add_argument("--manifest", required=True)
    c = commands.add_parser("check")
    c.add_argument("--dir", required=True)
    c.add_argument("--summary")
    c.add_argument("--timings-out")
    t = commands.add_parser("times")
    t.add_argument("--input", required=True)
    t.add_argument("--out", required=True)
    args = parser.parse_args(argv)
    return {"plan": plan, "check": check, "times": times}[args.command](args)


if __name__ == "__main__":
    sys.exit(main())
