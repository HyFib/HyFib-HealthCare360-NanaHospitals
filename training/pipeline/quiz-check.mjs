// Checks the quiz banks in training/quizzes/<id>.json against their storyboards, and prints a storyboard's steps for
// whoever writes its questions.
//
//   node training/pipeline/quiz-check.mjs                  every bank: exits 1 if one is wrong
//   node training/pipeline/quiz-check.mjs w5-nurse         one bank
//   node training/pipeline/quiz-check.mjs --steps w5-nurse the storyboard's objectives, steps (with ids) and checks
//
// A bank holds 8 questions about what its video teaches, with 4 options of similar length (the right one never the
// longest by far); a learner answers 5 drawn from it, at least one for each
// objective, and passes with 4 right (80%). Each question names the step that teaches it, so that a learner who gets it
// wrong is sent back to that moment of the video.
//
// { "module": "w5-nurse", "questions": [ { "id": "w5-nurse-q1", "objective": 2, "step": "s013",
//   "stem": "…?", "options": ["…", "…", "…", "…"], "answer": 1, "why": "…" } ] }

import { existsSync, readFileSync, readdirSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { stepId } from './narration.mjs';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const BANKS = join(ROOT, 'training/quizzes');
const story = async (id) => (await import(pathToFileURL(join(ROOT, 'training/storyboards', `${id}.mjs`)).href)).default;

const args = process.argv.slice(2);
if (args[0] === '--steps') {
  const s = await story(args[1]);
  console.log(`# ${s.id}: ${s.title} (${s.roleLabel})\n\nObjectives:`);
  s.objectives.forEach((o, i) => console.log(`  ${i + 1}. ${o}`));
  let n = 0;
  for (const scene of s.scenes) {
    console.log(`\n## ${scene.title}`);
    for (const step of scene.steps) {
      const id = stepId(++n);
      console.log(`${id}  ${step.say ?? ''}${step.after ? `\n      after: ${step.after}` : ''}`);
    }
  }
  console.log('\nRecap:');
  s.recap.forEach((r) => console.log(`  - ${r}`));
  console.log('\nThe video\'s own check questions:');
  (s.check ?? []).forEach((c) => console.log(`  Q: ${c.q}\n  A: ${c.a}`));
  process.exit(0);
}

const ids = args.length ? args : readdirSync(BANKS).filter((f) => f.endsWith('.json')).map((f) => f.slice(0, -5)).sort();
let bad = 0;
for (const id of ids) {
  const problems = [];
  const file = join(BANKS, `${id}.json`);
  if (!existsSync(file)) {
    console.log(`✗ ${id}: no bank (training/quizzes/${id}.json)`);
    bad++;
    continue;
  }
  let bank;
  try {
    bank = JSON.parse(readFileSync(file, 'utf8'));
  } catch (error) {
    console.log(`✗ ${id}: not JSON (${error.message})`);
    bad++;
    continue;
  }
  const s = await story(id);
  const steps = new Set(s.scenes.flatMap((sc) => sc.steps).map((_, i) => stepId(i + 1)));
  const qs = bank.questions ?? [];
  if (bank.module !== id) problems.push(`module is "${bank.module}", not "${id}"`);
  if (qs.length !== 8) problems.push(`${qs.length} questions, not 8`);
  const seen = new Set();
  qs.forEach((q, i) => {
    const at = q.id ?? `question ${i + 1}`;
    if (q.id !== `${id}-q${i + 1}`) problems.push(`${at}: id should be ${id}-q${i + 1}`);
    if (!Number.isInteger(q.objective) || q.objective < 1 || q.objective > s.objectives.length) problems.push(`${at}: objective ${q.objective} is not 1 to ${s.objectives.length}`);
    if (!steps.has(q.step)) problems.push(`${at}: step ${q.step} is not a step of the storyboard`);
    if (typeof q.stem !== 'string' || !q.stem.trim().endsWith('?')) problems.push(`${at}: the stem must be a question ending in "?"`);
    if (typeof q.stem === 'string' && q.stem.split(/\s+/).length > 40) problems.push(`${at}: the stem has more than 40 words`);
    if (!Array.isArray(q.options) || q.options.length !== 4) problems.push(`${at}: needs 4 options`);
    else {
      if (new Set(q.options.map((o) => String(o).trim().toLowerCase())).size !== 4) problems.push(`${at}: two options are the same`);
      if (q.options.some((o) => /\b(all|none) of the above\b/i.test(o))) problems.push(`${at}: no "all/none of the above"`);
    }
    if (!Number.isInteger(q.answer) || q.answer < 0 || q.answer > 3) problems.push(`${at}: answer must be 0 to 3`);
    // A right answer clearly longer than every other option gives itself away: a learner who picks the longest option
    // would pass without watching. Write the wrong options as fully as the right one (or the right one as briefly).
    if (Array.isArray(q.options) && q.options.length === 4 && Number.isInteger(q.answer) && q.options[q.answer] != null) {
      const right = String(q.options[q.answer]).length;
      const longestWrong = Math.max(...q.options.filter((_, i) => i !== q.answer).map((o) => String(o).length));
      if (right > longestWrong * 1.3 && right - longestWrong >= 8) {
        problems.push(`${at}: the right answer is the longest option by far (${right} characters, the others ${longestWrong} at most)`);
      }
    }
    if (typeof q.why !== 'string' || q.why.trim().length < 15) problems.push(`${at}: explain the answer in "why"`);
    if (/\b(not|except)\b/i.test(q.stem ?? '') && /\b(which|what)\b.*\b(not|except)\b/i.test(q.stem ?? '')) problems.push(`${at}: avoid "which is NOT/EXCEPT" stems`);
    const key = (q.stem ?? '').trim().toLowerCase();
    if (seen.has(key)) problems.push(`${at}: the same stem twice`);
    seen.add(key);
  });
  // Every objective needs questions, so that every attempt can test each one.
  for (let o = 1; o <= s.objectives.length; o++) {
    if (!qs.some((q) => q.objective === o)) problems.push(`objective ${o} has no question`);
  }
  // The right answer should not always sit in the same place.
  const places = new Set(qs.map((q) => q.answer));
  if (qs.length === 8 && places.size < 3) problems.push('the right answers use fewer than 3 of the 4 positions');
  if (problems.length) {
    bad++;
    console.log(`✗ ${id}:`);
    for (const p of problems) console.log(`    ${p}`);
  } else {
    console.log(`✓ ${id}: 8 questions, objectives ${[...new Set(qs.map((q) => q.objective))].sort().join(',')}`);
  }
}
process.exit(bad ? 1 : 0);
