// The quiz rules (src/web/training/README.md): which questions an attempt asks, its score, and what a learner who
// failed must watch again before the next attempt. Everything here runs on the server; the answers never reach the
// browser before an attempt is submitted.

import { mergeRanges, watchedPercent } from './progress.mjs';

/** Questions in an attempt, drawn from the module's bank of 8. */
export const QUIZ_SIZE = 5;
/** A pass: 80% or more, which is 4 of 5. */
export const PASS_PERCENT = 80;
/** The quiz opens once this much of the video has been watched. */
export const UNLOCK_PERCENT = 90;
/** After a failed attempt, each part to watch again is this long (or up to the next step, if that comes sooner)… */
export const REWATCH_SECONDS = 30;
/** …and must start within this many seconds of the step's start. */
export const START_TOLERANCE = 5;
/** Gaps up to this long between ranges count as watching on (the player posts every 15 s, and on pause). */
const CONTINUITY_GAP = 1;
/** And the end of a part may be missed by this much: the player reports its time four times a second. */
const END_TOLERANCE = 0.5;

/** An integer from 0 to n - 1, from the Web Crypto random source, without bias. */
export function secureRandom(n) {
  const limit = Math.floor(0x100000000 / n) * n;
  const buffer = new Uint32Array(1);
  do crypto.getRandomValues(buffer);
  while (buffer[0] >= limit);
  return buffer[0] % n;
}

function shuffle(items, random) {
  const a = [...items];
  for (let i = a.length - 1; i > 0; i--) {
    const j = random(i + 1);
    [a[i], a[j]] = [a[j], a[i]];
  }
  return a;
}

const stepNumber = (q) => Number(String(q.step).slice(1)) || 0;

/**
 * The questions of a new attempt: QUIZ_SIZE of the bank, at least one for each objective, and as few as possible of
 * those the previous attempt asked. Returned in the order the video teaches them.
 *
 * @param {{id:string, objective:number, step:string}[]} bank
 * @param {number} objectives  how many objectives the module has (1-based in the bank)
 * @param {string[]} previous  the question ids of the learner's previous attempt
 * @param {(n:number) => number} random  an integer from 0 to n - 1
 * @returns {string[]} question ids
 */
export function drawQuestions(bank, objectives, previous = [], random = secureRandom) {
  if (bank.length < QUIZ_SIZE) throw new RangeError(`a bank needs at least ${QUIZ_SIZE} questions`);
  const asked = new Set(previous);
  // Random order, then those not asked last time first (the sort is stable, so each group stays shuffled).
  const pool = shuffle(bank, random).sort((a, b) => Number(asked.has(a.id)) - Number(asked.has(b.id)));
  const chosen = [];
  // One for each objective, preferring a fresh question; then the rest, fresh ones first.
  for (const objective of shuffle(
    Array.from({ length: objectives }, (_, i) => i + 1),
    random,
  )) {
    const q = pool.find((x) => x.objective === objective && !chosen.includes(x));
    if (q && chosen.length < QUIZ_SIZE) chosen.push(q);
  }
  for (const q of pool) {
    if (chosen.length >= QUIZ_SIZE) break;
    if (!chosen.includes(q)) chosen.push(q);
  }
  return chosen.sort((a, b) => stepNumber(a) - stepNumber(b) || a.id.localeCompare(b.id)).map((q) => q.id);
}

/**
 * The score of a submitted attempt.
 *
 * @param {{id:string, answer:number}[]} questions  the attempt's questions, in the order they were asked
 * @param {number[]} answers  the option chosen for each (0 to 3)
 */
export function scoreAttempt(questions, answers) {
  const wrong = [];
  let correct = 0;
  questions.forEach((q, i) => {
    if (answers[i] === q.answer) correct++;
    else wrong.push(q);
  });
  const score = questions.length ? Math.round((correct / questions.length) * 100) : 0;
  return { correct, total: questions.length, score, passed: score >= PASS_PERCENT, wrong };
}

/** Whether the quiz is open on what has been watched. */
export const quizUnlocked = (watchedSeconds, duration) => watchedPercent(watchedSeconds, duration) >= UNLOCK_PERCENT;

/**
 * The parts of the video to watch again after a failed attempt: one for each step its wrong answers point to, in the
 * order of the video. `next` is where the following step starts (or the end of the video).
 *
 * @param {{seconds:number, steps:Record<string, number>}} module
 * @param {string[]} steps  the steps of the wrongly answered questions
 * @returns {{step:string, at:number, next:number}[]}
 */
export function rewatchParts(module, steps) {
  const starts = Object.values(module.steps).sort((a, b) => a - b);
  return [...new Set(steps)]
    .filter((step) => step in module.steps)
    .map((step) => {
      const at = module.steps[step];
      return { step, at, next: starts.find((t) => t > at) ?? module.seconds };
    })
    .sort((a, b) => a.at - b.at);
}

/**
 * Whether a part has been watched again: a stretch of watching that starts within START_TOLERANCE seconds of the
 * step's start and lasts REWATCH_SECONDS, or reaches the next step if that comes sooner. Starting earlier is fine.
 *
 * @param {{at:number, next:number}} part
 * @param {number[][]} ranges  what the learner watched after the failed attempt, [[from, to], …]
 * @param {number} duration  the video's length
 */
export function partWatched(part, ranges, duration) {
  return mergeRanges(ranges, CONTINUITY_GAP).some(([from, to]) => {
    const start = Math.max(from, part.at - START_TOLERANCE);
    if (start > part.at + START_TOLERANCE) return false;
    const end = Math.min(start + REWATCH_SECONDS, part.next, duration);
    return end > start && to >= end - END_TOLERANCE;
  });
}

/** The parts still to watch: those not watched again in `ranges` (watched after the failed attempt). */
export const partsRemaining = (parts, ranges, duration) => parts.filter((p) => !partWatched(p, ranges, duration));

/** "2:35" for 155.4 seconds. */
export function clock(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
}
