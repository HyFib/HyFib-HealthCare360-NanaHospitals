// Checks that every screen of every module is taught. Each link of the roles' menus (training/curriculum/
// role-menus.json, written from the code by role-menus.mjs) must be one of:
//   taught    a storyboard lists it in `covers` (an entry ending in /* covers what is under it)
//   planned   training/curriculum/plan.json promises a video for it, or adds it to a role's video
//   waived    plan.json says why no video teaches it
//
//   node training/pipeline/coverage.mjs            exits 1 when a link is none of these, or the plan is wrong
//   node training/pipeline/coverage.mjs --strict   also exits 1 while anything is still only planned, or a role's
//                                                  screen is taught only by a video that is not made yet
//   node training/pipeline/coverage.mjs --role Nurse   lists that role's screens and the video that teaches each
//
// A screen must also be taught to each role that sees it, by the videos that role is given (paths.mjs): required
// (the shared ones, its own, those naming it in `alsoFor`) or offered (any other video that teaches a screen of its
// menu). A screen taught only in a video the role is not given does not count for that role.
//
// The plan is checked too: a planned video is recorded as one role, so that role's menu must show every screen the
// video is to teach; no screen is promised twice to the same role (two videos recorded as different roles may each
// show their side of it); a video that now has its storyboard is no longer "planned".

import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { allVideos, loadCurriculum, matches, pathFor, roleCoverage } from './paths.mjs';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const strict = process.argv.includes('--strict');
const roleFlag = process.argv.indexOf('--role');

const { modules, roles, boards, plan } = await loadCurriculum(ROOT);

if (roleFlag > 0) {
  const name = process.argv[roleFlag + 1];
  const role = roles.find((r) => r.role === name);
  if (!role) {
    console.error(`"${name}" is not a role: ${roles.map((r) => r.role).join(', ')}`);
    process.exit(1);
  }
  for (const l of roleCoverage(role, allVideos(boards, plan), new Set((plan.waived ?? []).map((w) => w.to))).links) {
    const video = l.video ? `${l.video}${l.made ? '' : ' (not made yet)'}` : '-';
    console.log(`${l.by.padEnd(9)} ${video.padEnd(40)} ${l.to}  ${l.label}`);
  }
  process.exit(0);
}

const problems = [];
const links = new Map(modules.flatMap((m) => m.links.map((l) => [l.to, { ...l, module: m.id }])));
const sees = new Map(roles.map((r) => [r.role, new Set(r.menu.flatMap((m) => m.links.map((l) => l.to)))]));
const taughtBy = (to) => boards.filter((b) => (b.covers ?? []).some((c) => matches(c, to))).map((b) => b.id);

const roleObject = (name) => roles.find((r) => r.role === name);
const videos = allVideos(boards, plan);
const waivedSet = new Set((plan.waived ?? []).map((w) => w.to));
// The videos as recorded: made ones, without the links the plan will add when they are recorded again.
const recorded = videos
  .filter((v) => v.made)
  .map((v) => ({ ...v, covers: v.covers.filter((c) => !v.extended.includes(c)) }));

// What the plan promises for each link, with the plan's own mistakes.
const promised = new Map();
const promise = (to, by, role) => {
  if (!links.has(to)) return problems.push(`${by}: ${to} is not a link of any menu`);
  const twice = (promised.get(to) ?? []).find((p) => p.role === role);
  if (twice) problems.push(`${to} is promised twice to ${role}: ${twice.by} and ${by}`);
  // A second video may teach a screen again for a role whose own videos do not: only what the video's own role
  // is already given, in a video made, makes the promise needless.
  const given = roleObject(role) && pathFor(roleObject(role), recorded).required;
  const taught = (given ?? []).filter((v) => v.covers.some((c) => matches(c, to)));
  if (taught.length)
    problems.push(`${by}: ${to} is already taught to ${role} by ${taught.map((v) => v.id).join(', ')}`);
  if (role && !sees.get(role)?.has(to)) problems.push(`${by}: ${role} has no ${to} in the menu, and cannot record it`);
  promised.set(to, [...(promised.get(to) ?? []), { by, role }]);
};
const ids = new Set();
for (const p of plan.planned ?? []) {
  if (ids.has(p.id)) problems.push(`${p.id} is planned twice`);
  ids.add(p.id);
  if (boards.some((b) => b.id === p.id)) problems.push(`${p.id} has a storyboard now: take it out of plan.json`);
  // A video for everyone (role '*') teaches no screen of one role's menu: it has no `covers` to check.
  if (p.role === '*' ? p.covers.length : !sees.has(p.role)) {
    problems.push(
      p.role === '*' ? `${p.id}: a video for everyone has no covers` : `${p.id}: "${p.role}" is not a role`,
    );
  }
  if (!Number.isInteger(p.wave) || p.wave < 0 || p.wave > 7) problems.push(`${p.id}: wave ${p.wave} is not 0 to 7`);
  if (typeof p.title !== 'string' || p.title.length < 10) problems.push(`${p.id}: give it a title`);
  for (const role of p.alsoFor ?? []) {
    if (!sees.has(role)) problems.push(`${p.id}: alsoFor "${role}" is not a role`);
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
  if (!links.has(w.to)) problems.push(`waived: ${w.to} is not a link of any menu`);
  if (typeof w.why !== 'string' || w.why.trim().length < 15) problems.push(`waived: ${w.to} needs its reason`);
  if (taughtBy(w.to).length || promised.has(w.to)) problems.push(`waived: ${w.to} is also taught or planned`);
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
    else problems.push(`${m.id}: ${l.to} ("${l.label}") has no video, no plan and no reason`);
  }
  for (const key of Object.keys(total)) total[key] += n[key];
  const rest = [n.planned && `${n.planned} planned`, n.waived && `${n.waived} waived`].filter(Boolean).join(', ');
  console.log(
    `${m.id.padEnd(16)} ${String(n.taught).padStart(3)} of ${String(n.links).padStart(3)} taught${rest ? `, ${rest}` : ''}`,
  );
}
console.log(
  `\n${total.links} screens in ${modules.length} modules: ${total.taught} taught by ${boards.length} videos, ` +
    `${total.planned} planned in ${(plan.planned ?? []).length} new videos and ${(plan.extend ?? []).length} longer ones, ` +
    `${total.waived} waived.`,
);

// Each role against the videos it is given: required, or offered.
const roleCover = roles
  .filter((r) => r.role !== 'Patient')
  .sort((a, b) => a.role.localeCompare(b.role))
  .map((r) => ({ r, cover: roleCoverage(r, videos, waivedSet) }));
console.log('');
for (const { r, cover } of roleCover) {
  const notMade = cover.links.filter((l) => (l.by === 'required' || l.by === 'offered') && !l.made).length;
  console.log(
    `${r.role.padEnd(Math.max(...roleCover.map((x) => x.r.role.length)))} ${String(cover.links.length).padStart(3)} screens: ${cover.required} required, ` +
      `${cover.offered} offered${cover.waived ? `, ${cover.waived} waived` : ''}` +
      `${notMade ? ` (${notMade} not made yet)` : ''}`,
  );
  for (const l of cover.links.filter((x) => x.by === 'none')) {
    problems.push(`${r.role}: ${l.to} ("${l.label}") is in the menu and in none of the role's videos`);
  }
}
const onlyPlanned = roleCover.reduce(
  (n, { cover }) => n + cover.links.filter((l) => (l.by === 'required' || l.by === 'offered') && !l.made).length,
  0,
);
if (strict && onlyPlanned) {
  problems.push(`${onlyPlanned} (role, screen) pairs are taught only by videos not made yet (--strict)`);
}
if (strict && (total.planned || (plan.planned ?? []).length)) {
  problems.push(`${(plan.planned ?? []).length} videos are still only planned (--strict)`);
}
if (problems.length) {
  console.error(`\n${problems.length} problem${problems.length === 1 ? '' : 's'}:`);
  for (const p of problems) console.error(`  ${p}`);
  process.exit(1);
}
