// Checks that every screen of every module is taught. Each link of the roles' menus (training/curriculum/
// role-menus.json, written from the code by role-menus.mjs) must be one of:
//   taught    a storyboard lists it in `covers` (an entry ending in /* covers what is under it)
//   planned   training/curriculum/plan.json promises a video for it, or adds it to a role's video
//   waived    plan.json says why no video teaches it
//
//   node training/pipeline/coverage.mjs            exits 1 when a link is none of these, or the plan is wrong
//   node training/pipeline/coverage.mjs --strict   also exits 1 while anything is still only planned
//
// The plan is checked too: a planned video is recorded as one role, so that role's menu must show every screen the
// video is to teach; no screen is promised twice; a video that now has its storyboard is no longer "planned".

import { readdirSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "../..");
const CURRICULUM = join(ROOT, "training/curriculum");
const strict = process.argv.includes("--strict");

const { modules, roles } = JSON.parse(
  readFileSync(join(CURRICULUM, "role-menus.json"), "utf8"),
);
const plan = JSON.parse(readFileSync(join(CURRICULUM, "plan.json"), "utf8"));
const boards = [];
for (const file of readdirSync(join(ROOT, "training/storyboards")).filter((f) =>
  f.endsWith(".mjs"),
)) {
  boards.push(
    (await import(pathToFileURL(join(ROOT, "training/storyboards", file)).href))
      .default,
  );
}

const problems = [];
const links = new Map(
  modules.flatMap((m) => m.links.map((l) => [l.to, { ...l, module: m.id }])),
);
const sees = new Map(
  roles.map((r) => [
    r.role,
    new Set(r.menu.flatMap((m) => m.links.map((l) => l.to))),
  ]),
);
const matches = (cover, to) =>
  cover === to || (cover.endsWith("/*") && to.startsWith(cover.slice(0, -1)));
const taughtBy = (to) =>
  boards
    .filter((b) => (b.covers ?? []).some((c) => matches(c, to)))
    .map((b) => b.id);

// What the plan promises for each link, with the plan's own mistakes.
const promised = new Map();
const promise = (to, by, role) => {
  if (!links.has(to))
    return problems.push(`${by}: ${to} is not a link of any menu`);
  if (promised.has(to))
    problems.push(`${to} is promised twice: ${promised.get(to)} and ${by}`);
  const taught = taughtBy(to);
  if (taught.length)
    problems.push(`${by}: ${to} is already taught by ${taught.join(", ")}`);
  if (role && !sees.get(role)?.has(to))
    problems.push(
      `${by}: ${role} has no ${to} in the menu, and cannot record it`,
    );
  promised.set(to, by);
};
const ids = new Set();
for (const p of plan.planned ?? []) {
  if (ids.has(p.id)) problems.push(`${p.id} is planned twice`);
  ids.add(p.id);
  if (boards.some((b) => b.id === p.id))
    problems.push(`${p.id} has a storyboard now: take it out of plan.json`);
  if (!sees.has(p.role)) problems.push(`${p.id}: "${p.role}" is not a role`);
  if (!Number.isInteger(p.wave) || p.wave < 0 || p.wave > 7)
    problems.push(`${p.id}: wave ${p.wave} is not 0 to 7`);
  if (typeof p.title !== "string" || p.title.length < 10)
    problems.push(`${p.id}: give it a title`);
  for (const role of p.alsoFor ?? []) {
    if (!sees.has(role))
      problems.push(`${p.id}: alsoFor "${role}" is not a role`);
    else if (p.covers.length && !p.covers.some((to) => sees.get(role).has(to)))
      problems.push(`${p.id}: ${role} sees none of its screens`);
  }
  for (const to of p.covers) promise(to, p.id, p.role);
}
for (const e of plan.extend ?? []) {
  const board = boards.find((b) => b.id === e.id);
  if (!board) problems.push(`extend: ${e.id} is not a storyboard`);
  for (const to of e.add) promise(to, `${e.id} (extended)`, board?.role);
}
const waived = new Map();
for (const w of plan.waived ?? []) {
  if (!links.has(w.to))
    problems.push(`waived: ${w.to} is not a link of any menu`);
  if (typeof w.why !== "string" || w.why.trim().length < 15)
    problems.push(`waived: ${w.to} needs its reason`);
  if (taughtBy(w.to).length || promised.has(w.to))
    problems.push(`waived: ${w.to} is also taught or planned`);
  waived.set(w.to, w.why);
}

// Every link, by module.
const total = { links: 0, taught: 0, planned: 0, waived: 0 };
for (const m of modules) {
  const n = { links: m.links.length, taught: 0, planned: 0, waived: 0 };
  for (const l of m.links) {
    if (taughtBy(l.to).length) n.taught++;
    else if (promised.has(l.to)) n.planned++;
    else if (waived.has(l.to)) n.waived++;
    else
      problems.push(
        `${m.id}: ${l.to} ("${l.label}") has no video, no plan and no reason`,
      );
  }
  for (const key of Object.keys(total)) total[key] += n[key];
  const rest = [
    n.planned && `${n.planned} planned`,
    n.waived && `${n.waived} waived`,
  ]
    .filter(Boolean)
    .join(", ");
  console.log(
    `${m.id.padEnd(16)} ${String(n.taught).padStart(3)} of ${String(n.links).padStart(3)} taught${rest ? `, ${rest}` : ""}`,
  );
}
console.log(
  `\n${total.links} screens in ${modules.length} modules: ${total.taught} taught by ${boards.length} videos, ` +
    `${total.planned} planned in ${(plan.planned ?? []).length} new videos and ${(plan.extend ?? []).length} longer ones, ` +
    `${total.waived} waived.`,
);
if (strict && (total.planned || (plan.planned ?? []).length)) {
  problems.push(
    `${(plan.planned ?? []).length} videos are still only planned (--strict)`,
  );
}
if (problems.length) {
  console.error(
    `\n${problems.length} problem${problems.length === 1 ? "" : "s"}:`,
  );
  for (const p of problems) console.error(`  ${p}`);
  process.exit(1);
}
