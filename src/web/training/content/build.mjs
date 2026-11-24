// Writes what the training portal knows about the videos (src/web/training/README.md), from the storyboards, the
// rendered videos and the quiz banks:
//
//   modules.json  each video: id, title, roleLabel, role, wave, objectives, its length, its chapters, and where each
//                 step starts (sNNN: seconds), in the order a learner takes them
//   quiz.json     every quiz bank, answers included: the Worker bundles it and never serves it
//   roles.json    each HC360 role's modules, as training/pipeline/curriculum.mjs chooses them: the shared videos for
//                 everyone, 02-find-patient for the roles with a patient list, then the role's own, in wave order
//
// and checks departments.json, kept by hand (the hospital confirms which HC360 roles each department has), against
// roles.json. None of these holds anything about a person.
//
//   node src/web/training/content/build.mjs
//
// Needs every video made (training/out/<id>/compose.json, from training/pipeline/make.sh) and every bank
// (training/quizzes/<id>.json, checked by training/pipeline/quiz-check.mjs).

import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, '../../../..');
const TRAINING = join(ROOT, 'training');

const problems = [];
const round = (n) => Math.round(n * 1000) / 1000;

const boards = [];
for (const file of readdirSync(join(TRAINING, 'storyboards'))
  .filter((f) => f.endsWith('.mjs'))
  .sort()) {
  boards.push((await import(pathToFileURL(join(TRAINING, 'storyboards', file)).href)).default);
}
// Shared videos first, then by go-live wave: the order of every learner's list.
const order = (a, b) =>
  (a.role === '*' ? 0 : 1) - (b.role === '*' ? 0 : 1) || a.wave - b.wave || a.id.localeCompare(b.id);
boards.sort(order);

const modules = [];
const quiz = {};
for (const s of boards) {
  const composeFile = join(TRAINING, 'out', s.id, 'compose.json');
  if (!existsSync(composeFile)) {
    problems.push(`${s.id}: no ${composeFile}; make the video first (training/pipeline/make.sh ${s.id})`);
    continue;
  }
  const compose = JSON.parse(readFileSync(composeFile, 'utf8'));
  // Where each step starts: the earlier of what is said before it (.say) and after it (.after). A step with neither
  // has no time of its own.
  const steps = {};
  for (const [segment, start] of compose.placements) {
    const m = /^(s\d{3})\.(say|after)$/.exec(segment);
    if (m) steps[m[1]] = Math.min(steps[m[1]] ?? Infinity, round(start));
  }
  const sorted = Object.fromEntries(Object.entries(steps).sort(([a], [b]) => a.localeCompare(b)));
  modules.push({
    id: s.id,
    title: s.title,
    roleLabel: s.roleLabel,
    role: s.role,
    wave: s.wave,
    objectives: s.objectives,
    seconds: round(compose.seconds),
    chapters: compose.chapters.map(([start, title]) => ({ title, start: round(start) })),
    steps: sorted,
  });

  const bankFile = join(TRAINING, 'quizzes', `${s.id}.json`);
  if (!existsSync(bankFile)) {
    problems.push(`${s.id}: no quiz bank (training/quizzes/${s.id}.json)`);
    continue;
  }
  const bank = JSON.parse(readFileSync(bankFile, 'utf8'));
  const questions = bank.questions ?? [];
  if (bank.module !== s.id) problems.push(`${s.id}: its bank says module "${bank.module}"`);
  if (questions.length !== 8) problems.push(`${s.id}: ${questions.length} questions, not 8`);
  for (let o = 1; o <= s.objectives.length; o++) {
    if (!questions.some((q) => q.objective === o)) problems.push(`${s.id}: objective ${o} has no question`);
  }
  for (const q of questions) {
    if (!(q.step in sorted)) problems.push(`${q.id}: step ${q.step} has no time in the video`);
    if (!Array.isArray(q.options) || q.options.length !== 4) problems.push(`${q.id}: needs 4 options`);
    if (!Number.isInteger(q.answer) || q.answer < 0 || q.answer > 3) problems.push(`${q.id}: answer is not 0 to 3`);
    if (!Number.isInteger(q.objective) || q.objective < 1 || q.objective > s.objectives.length) {
      problems.push(`${q.id}: objective ${q.objective} is not 1 to ${s.objectives.length}`);
    }
  }
  quiz[s.id] = questions.map(({ id, objective, step, stem, options, answer, why }) => ({
    id,
    objective,
    step,
    stem,
    options,
    answer,
    why,
  }));
}

// Each role's path, by training/pipeline/curriculum.mjs's rule.
const { roles: menus } = JSON.parse(readFileSync(join(TRAINING, 'curriculum/role-menus.json'), 'utf8'));
const hasPatientLists = (r) =>
  r.menu.some((m) => m.links.some((l) => l.to === '/patients' || l.to === '/front-office/visits'));
const made = new Set(modules.map((m) => m.id));
const roles = {};
for (const r of menus) {
  const path = [
    ...boards.filter((s) => s.role === '*' && (s.id !== '02-find-patient' || hasPatientLists(r))),
    ...boards.filter((s) => s.role === r.role),
  ]
    .sort(order)
    .map((s) => s.id)
    .filter((id) => made.has(id));
  roles[r.role] = path;
}

const departments = JSON.parse(readFileSync(join(HERE, 'departments.json'), 'utf8'));
for (const [department, list] of Object.entries(departments)) {
  if (department !== department.toUpperCase()) problems.push(`departments.json: write "${department}" in capitals`);
  if (!Array.isArray(list) || !list.length) problems.push(`departments.json: ${department} has no roles`);
  for (const role of list ?? []) {
    if (!(role in roles)) problems.push(`departments.json: ${department}: "${role}" is not an HC360 role`);
    else if (!roles[role].some((id) => boards.find((s) => s.id === id)?.role === role)) {
      problems.push(`departments.json: ${department}: ${role} has no video of its own`);
    }
  }
}

if (problems.length) {
  console.error(`Nothing written:\n  ${problems.join('\n  ')}`);
  process.exit(1);
}

// The repository's Prettier settings (CI checks every JSON file under src/web), when src/web is installed.
let prettier = null;
try {
  prettier = await import('prettier');
} catch {
  console.warn('Prettier is not installed (pnpm install in src/web): the JSON is written unformatted.');
}
const write = async (name, data) => {
  const file = join(HERE, name);
  let text = `${JSON.stringify(data, null, 2)}\n`;
  if (prettier) {
    const options = (await prettier.resolveConfig(file)) ?? {};
    text = await prettier.format(text, { ...options, filepath: file });
  }
  writeFileSync(file, text);
};
await write('modules.json', modules);
await write('quiz.json', quiz);
await write('roles.json', roles);

const questions = Object.values(quiz).reduce((n, q) => n + q.length, 0);
console.log(
  `${modules.length} modules, ${questions} questions, ${Object.keys(roles).length} roles, ${Object.keys(departments).length} departments -> ${HERE}`,
);
