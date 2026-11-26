// Writes training/curriculum/README.md from the code and the storyboards: each role's learning path (in go-live wave
// order), which videos teach each module, how much of each role's menu its videos teach (and which links they leave
// to the role to find), and each video's checks.
//
//   node training/pipeline/curriculum.mjs
//
// Inputs: training/curriculum/role-menus.json (pipeline/role-menus.mjs: each role's menu, from the code), every
// training/storyboards/*.mjs, and training/curriculum/qa.json (each video's gates, wherever it was made: make.sh writes
// training/out/<id>/qa.json; `--collect` copies those in, with the commit of the application each was recorded on;
// `--collect <id>...` copies only the videos named, and leaves the others' entries as they are).

import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { allVideos, loadCurriculum, matches, pathFor, roleCoverage } from './paths.mjs';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const CURRICULUM = join(ROOT, 'training/curriculum');
const { modules, roles, boards, plan } = await loadCurriculum(ROOT);
const videos = allVideos(boards, plan);
// The videos as recorded: made ones, without the links the plan will add when they are recorded again. Only these
// teach a role anything today.
const recorded = videos
  .filter((v) => v.made)
  .map((v) => ({ ...v, covers: v.covers.filter((c) => !v.extended.includes(c)) }));

// A JSON file, or undefined when there is none. Read at once rather than checked first: the file could change between
// the check and the read, or the write back.
const readJson = (file) => {
  try {
    return JSON.parse(readFileSync(file, 'utf8'));
  } catch (error) {
    if (error.code === 'ENOENT') return undefined;
    throw error;
  }
};

// Each video's checks: copied from training/out (videos made here) into qa.json, beside those reported from elsewhere.
const qaFile = join(CURRICULUM, 'qa.json');
const qa = readJson(qaFile) ?? {};
const collect = process.argv.indexOf('--collect');
if (collect > 0) {
  // The videos named after --collect, or every video when none is named.
  const named = process.argv.slice(collect + 1).filter((a) => !a.startsWith('--'));
  for (const id of named) {
    if (!boards.some((s) => s.id === id)) throw new Error(`--collect: ${id} is not a storyboard`);
  }
  for (const s of boards) {
    if (named.length && !named.includes(s.id)) continue;
    const r = readJson(join(ROOT, 'training/out', s.id, 'qa.json'));
    if (r) {
      qa[s.id] = {
        passed: r.passed,
        gates: r.gates,
        steps: r.run.steps,
        wer: r.speech.wer,
        wpm: r.pace.wordsPerMinute,
        maxCps: r.captions.maxCharsPerSecond,
        lufs: r.loudness.integratedLufs,
        seconds: r.format.seconds,
        megabytes: r.format.megabytes,
        // The commit of the application the video was recorded on (capture.mjs writes it).
        app: readJson(join(ROOT, 'training/out', s.id, 'capture.json'))?.app?.commit,
      };
    }
  }
  writeFileSync(qaFile, `${JSON.stringify(qa, null, 1)}\n`);
}

const covered = (link, board) => (board.covers ?? []).some((c) => matches(c, link.to));
const fmt = (sec) => {
  if (!sec) return '';
  const s = Math.round(sec); // 359.6 s is 6:00, not 5:60
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
};

const out = [];
out.push('# Curriculum: who watches what');
out.push('');
out.push('Written by `training/pipeline/curriculum.mjs` from the code (each role\'s menu: `role-menus.json`) and the');
out.push('storyboards. Do not edit by hand: change a storyboard, then run the script again.');
out.push('');
const shared = boards.filter((s) => s.role === '*');
out.push(`${boards.length} videos: ${shared.length} shared, ${boards.length - shared.length} for a role. Every member of staff watches the shared`);
out.push('videos first, then their role\'s, just before their department\'s go-live wave');
out.push('([MODULE-ROLLOUT-PLAN.md](../../docs/deployment/MODULE-ROLLOUT-PLAN.md), section 5). A role is also offered the other');
out.push('videos that teach a screen of its menu.');
out.push('');

out.push('## Learning paths, by go-live wave');
out.push('');
const waveName = { 0: 'Before go-live (everyone)', 1: 'Wave 1: pharmacy and stores', 2: 'Wave 2: front office and OP billing', 3: 'Wave 3: doctors', 4: 'Wave 4: diagnostics', 5: 'Wave 5: in-patient', 6: 'Wave 6: back office', 7: 'Wave 7: patients and insights' };
const roleWave = (r) => Math.min(...boards.filter((s) => s.role === r.role).map((s) => s.wave ?? 9), 9);
out.push('| Wave | Role | Responsibility (from the code) | Videos, in order | Also offered | Screens taught |');
out.push('|---|---|---|---|---|---:|');
const idList = (list) => list.map((v) => `\`${v.id}\``).join(', ') || '—';
for (const r of [...roles].sort((a, b) => roleWave(a) - roleWave(b) || a.role.localeCompare(b.role))) {
  const { required, offered } = pathFor(r, recorded);
  if (r.role === 'Patient') {
    out.push(`| ${waveName[roleWave(r)] ?? ''} | Patient (portal) | ${r.responsibility} | ${idList(required)} | — | portal |`);
    continue;
  }
  const cover = roleCoverage(r, recorded);
  const taught = cover.offered
    ? `${cover.required} of ${cover.links.length} (${cover.required + cover.offered} with the offered videos)`
    : `${cover.required} of ${cover.links.length}`;
  out.push(`| ${waveName[roleWave(r)] ?? 'Not yet made'} | ${r.role} | ${r.responsibility} | ${idList(required)} | ${idList(offered)} | ${taught} |`);
}
out.push('');

// The same paths by department. The departments are those of the hospital's staff list, each with the HC360 roles
// its people work in (kept by hand for the training portal, which gives a person the videos of their department's
// roles unless HR chooses others). A video that one of a department's roles requires is required.
const departments = readJson(join(ROOT, 'src/web/training/content/departments.json')) ?? {};
if (Object.keys(departments).length) {
  const minutes = (list) => {
    const seconds = list.reduce((n, v) => n + (qa[v.id]?.seconds ?? 0), 0);
    const unmade = list.filter((v) => !qa[v.id]).length;
    return seconds ? `${Math.round(seconds / 60)}${unmade ? ` (${unmade} not made yet)` : ''}` : '—';
  };
  out.push('## Learning paths, by department');
  out.push('');
  out.push('The departments of the hospital\'s staff list, with the HC360 roles of each as the training portal gives them');
  out.push('(`src/web/training/content/departments.json`, kept by hand: HR confirms it). A person is given the required videos');
  out.push('of every role of their department, in the order of the table above, and is offered the others.');
  out.push('');
  out.push('| Department | Roles | Required videos | Minutes | Also offered |');
  out.push('|---|---|---:|---:|---:|');
  for (const [department, names] of Object.entries(departments)) {
    const paths = names.map((name) => pathFor(roles.find((r) => r.role === name), recorded));
    const required = [...new Set(paths.flatMap((p) => p.required))];
    const offered = [...new Set(paths.flatMap((p) => p.offered))].filter((v) => !required.includes(v));
    out.push(`| ${department} | ${names.join(', ')} | ${required.length} | ${minutes(required)} | ${offered.length} |`);
  }
  out.push('');
}

out.push('## The videos');
out.push('');
out.push('| Video | For | Teaches | Length | Checks |');
out.push('|---|---|---|---:|---|');
for (const s of boards) {
  const q = qa[s.id];
  const checks = q ? (q.passed ? `all 6 pass (WER ${q.wer}%, ${q.wpm} wpm)` : `fails: ${Object.entries(q.gates).filter(([, v]) => !v).map(([k]) => k).join(', ')}`) : 'not made yet';
  out.push(`| \`${s.id}\` ${s.title} | ${s.roleLabel} | ${s.objectives.join(' ')} | ${fmt(q?.seconds)} | ${checks} |`);
}
out.push('');

const planned = (plan.planned ?? []).slice().sort((a, b) => a.wave - b.wave || a.id.localeCompare(b.id));
const extend = plan.extend ?? [];
if (planned.length || extend.length) {
  out.push('## Videos still to make');
  out.push('');
  if (planned.length) {
    out.push('| Wave | Video | Recorded as | Required for | Screens it will teach |');
    out.push('|---|---|---|---|---:|');
    for (const p of planned) {
      out.push(`| ${waveName[p.wave] ?? p.wave} | \`${p.id}\` ${p.title} | ${p.role} | ${[p.role, ...(p.alsoFor ?? [])].join(', ')} | ${p.covers.length} |`);
    }
    out.push('');
  }
  if (extend.length) {
    out.push(`Videos to record again with more screens: ${extend.map((e) => `\`${e.id}\` (${e.add.join(', ')})`).join('; ')}.`);
    out.push('');
  }
}

out.push('## Modules and the videos that teach them');
out.push('');
out.push('| Module | Area | Taught in | Links taught |');
out.push('|---|---|---|---:|');
for (const m of modules) {
  const teaching = boards.filter((s) => (s.modules ?? []).includes(m.id) || m.links.some((l) => covered(l, s)));
  const taught = m.links.filter((l) => boards.some((s) => covered(l, s))).length;
  out.push(`| ${m.title} | ${m.section} | ${teaching.map((s) => `\`${s.id}\``).join(', ') || '—'} | ${taught} of ${m.links.length} |`);
}
out.push('');

out.push('## What each role\'s videos leave for the role to find');
out.push('');
out.push('A role\'s menu holds more screens than a few short videos can teach. These are in the role\'s menu and in no video made');
out.push('for it or offered to it: trainers show them on the training server, or the department decides they are not used yet.');
out.push('A planned video that will teach one is named.');
out.push('');
const promising = (to) => videos.filter((v) => (v.made ? v.extended : v.covers).some((c) => matches(c, to)));
for (const r of roles.filter((x) => x.role !== 'Patient' && x.role !== 'SuperAdmin')) {
  const left = roleCoverage(r, recorded).links.filter((l) => l.by === 'none').map((l) => {
    const by = promising(l.to)[0];
    return `${l.moduleTitle} › ${l.label}${by ? ` (planned: ${by.id})` : ''}`;
  });
  if (left.length) out.push(`- **${r.role}** (${left.length}): ${left.join('; ')}`);
}
out.push('');

writeFileSync(join(CURRICULUM, 'README.md'), `${out.join('\n')}\n`);
console.log(`${boards.length} storyboards, ${Object.keys(qa).length} with checks -> training/curriculum/README.md`);
