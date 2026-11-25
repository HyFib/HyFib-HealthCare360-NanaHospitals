// The quiz rules (lib/quiz.mjs): the draw, the score and the 80% pass, and what a failed learner must watch again.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { describe, test } from 'node:test';
import {
  clock,
  drawQuestions,
  partsRemaining,
  partWatched,
  quizUnlocked,
  rewatchParts,
  scoreAttempt,
  secureRandom,
} from '../lib/quiz.mjs';

const content = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));
const QUIZ = content('quiz.json');
const MODULES = new Map(content('modules.json').map((m) => [m.id, m]));

/** A repeatable random source (a linear congruential generator) for draws that must be the same on every run. */
function seeded(seed) {
  let state = seed >>> 0;
  return (n) => {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state % n;
  };
}

const objectivesOf = (bank, ids) => new Set(ids.map((id) => bank.find((q) => q.id === id).objective));

describe('drawing the questions of an attempt', () => {
  test('5 different questions from the bank, at least one for each objective, in every module', () => {
    for (const [id, bank] of Object.entries(QUIZ)) {
      const objectives = MODULES.get(id).objectives.length;
      for (let seed = 1; seed <= 200; seed++) {
        const ids = drawQuestions(bank, objectives, [], seeded(seed));
        assert.equal(ids.length, 5, id);
        assert.equal(new Set(ids).size, 5, `${id}: a question twice`);
        assert.ok(
          ids.every((q) => bank.some((b) => b.id === q)),
          `${id}: a question not in its bank`,
        );
        assert.equal(objectivesOf(bank, ids).size, objectives, `${id} (seed ${seed}): an objective without a question`);
      }
    }
  });

  test('avoids the previous attempt: every question it did not ask is asked, and the objectives are still covered', () => {
    for (const [id, bank] of Object.entries(QUIZ)) {
      const objectives = MODULES.get(id).objectives.length;
      for (let seed = 1; seed <= 100; seed++) {
        const first = drawQuestions(bank, objectives, [], seeded(seed));
        const second = drawQuestions(bank, objectives, first, seeded(seed + 1000));
        const fresh = bank.map((q) => q.id).filter((q) => !first.includes(q));
        // With 8 questions and 5 asked, 3 are fresh; with 3 or 4 objectives, the cover never needs more than 2 repeats.
        assert.deepEqual(
          fresh.filter((q) => !second.includes(q)),
          [],
          `${id} (seed ${seed}): a fresh question was left out`,
        );
        assert.equal(objectivesOf(bank, second).size, objectives, `${id}: an objective without a question`);
      }
    }
  });

  test('prefers fresh questions even when the cover needs a repeated one', () => {
    // Objective 3 has only questions the previous attempt asked: one of them comes back, and the rest are fresh.
    const bank = [
      { id: 'a', objective: 1, step: 's001' },
      { id: 'b', objective: 1, step: 's002' },
      { id: 'c', objective: 2, step: 's003' },
      { id: 'd', objective: 2, step: 's004' },
      { id: 'e', objective: 3, step: 's005' },
      { id: 'f', objective: 3, step: 's006' },
      { id: 'g', objective: 1, step: 's007' },
      { id: 'h', objective: 2, step: 's008' },
    ];
    for (let seed = 1; seed <= 50; seed++) {
      const ids = drawQuestions(bank, 3, ['e', 'f', 'a', 'c', 'h'], seeded(seed));
      assert.ok(ids.includes('b') && ids.includes('d') && ids.includes('g'), ids.join());
      assert.equal(ids.filter((q) => q === 'e' || q === 'f').length >= 1, true);
      assert.equal(objectivesOf(bank, ids).size, 3);
    }
  });

  test('returns the questions in the order the video teaches them', () => {
    const bank = QUIZ['w5-nurse'];
    const ids = drawQuestions(bank, 3, [], seeded(7));
    const steps = ids.map((id) => Number(bank.find((q) => q.id === id).step.slice(1)));
    assert.deepEqual(
      steps,
      [...steps].sort((a, b) => a - b),
    );
  });

  test('the default random source covers its range without going outside it', () => {
    const seen = new Set();
    for (let i = 0; i < 500; i++) {
      const n = secureRandom(8);
      assert.ok(Number.isInteger(n) && n >= 0 && n < 8);
      seen.add(n);
    }
    assert.equal(seen.size, 8);
    const ids = drawQuestions(QUIZ['00-getting-started'], 4);
    assert.equal(objectivesOf(QUIZ['00-getting-started'], ids).size, 4);
  });
});

describe('scoring', () => {
  const questions = QUIZ['w5-nurse'].slice(0, 5);
  const right = questions.map((q) => q.answer);
  const wrongAt = (...indexes) => right.map((a, i) => (indexes.includes(i) ? (a + 1) % 4 : a));

  test('5 of 5 is 100% and a pass', () => {
    assert.deepEqual(
      (({ correct, score, passed, wrong }) => ({ correct, score, passed, wrong }))(scoreAttempt(questions, right)),
      { correct: 5, score: 100, passed: true, wrong: [] },
    );
  });

  test('4 of 5 is 80%: a pass, with the one wrong question returned', () => {
    const r = scoreAttempt(questions, wrongAt(2));
    assert.equal(r.score, 80);
    assert.equal(r.passed, true);
    assert.deepEqual(
      r.wrong.map((q) => q.id),
      [questions[2].id],
    );
  });

  test('3 of 5 is 60%: a fail, with both wrong questions', () => {
    const r = scoreAttempt(questions, wrongAt(0, 4));
    assert.equal(r.score, 60);
    assert.equal(r.passed, false);
    assert.deepEqual(
      r.wrong.map((q) => q.id),
      [questions[0].id, questions[4].id],
    );
  });

  test('no answer right is 0%', () => {
    const r = scoreAttempt(questions, wrongAt(0, 1, 2, 3, 4));
    assert.equal(r.score, 0);
    assert.equal(r.passed, false);
  });
});

describe('the quiz opens at 90% watched', () => {
  test('89.9% is not enough; 90% is', () => {
    assert.equal(quizUnlocked(256.9, 285.5), false);
    assert.equal(quizUnlocked(256.95, 285.5), true);
    assert.equal(quizUnlocked(0, 285.5), false);
    assert.equal(quizUnlocked(285.5, 285.5), true);
  });
});

describe('watching again after a failed attempt', () => {
  const mod = { seconds: 300, steps: { s001: 10, s002: 25, s003: 100, s004: 150, s005: 290 } };

  test('one part for each step a wrong answer points to, in video order, each ending at the next step', () => {
    assert.deepEqual(rewatchParts(mod, ['s004', 's001', 's004']), [
      { step: 's001', at: 10, next: 25 },
      { step: 's004', at: 150, next: 290 },
    ]);
    assert.deepEqual(rewatchParts(mod, ['s005']), [{ step: 's005', at: 290, next: 300 }]);
  });

  test('30 seconds from the step unlock it; less does not', () => {
    const [part] = rewatchParts(mod, ['s003']);
    assert.equal(partWatched(part, [[100, 130]], 300), true);
    assert.equal(partWatched(part, [[100, 125]], 300), false);
    assert.equal(partWatched(part, [], 300), false);
  });

  test('the stretch may start up to 5 seconds before or after the step, or earlier and run through it', () => {
    const [part] = rewatchParts(mod, ['s003']);
    assert.equal(partWatched(part, [[95, 125]], 300), true);
    assert.equal(partWatched(part, [[105, 135]], 300), true);
    assert.equal(partWatched(part, [[60, 140]], 300), true);
    assert.equal(partWatched(part, [[106, 140]], 300), false, 'started 6 s late');
    assert.equal(partWatched(part, [[130, 200]], 300), false, 'started after the part');
  });

  test('the next step ends a part sooner than 30 seconds', () => {
    const [part] = rewatchParts(mod, ['s001']); // s002 starts 15 s later
    assert.equal(partWatched(part, [[10, 25]], 300), true);
    assert.equal(partWatched(part, [[10, 20]], 300), false);
    const [last] = rewatchParts(mod, ['s005']); // 10 s before the end of the video
    assert.equal(partWatched(last, [[290, 300]], 300), true);
  });

  test('a stretch reported in several posts counts as one', () => {
    const [part] = rewatchParts(mod, ['s003']);
    assert.equal(
      partWatched(
        part,
        [
          [100, 112.4],
          [112.4, 121],
          [121.3, 130],
        ],
        300,
      ),
      true,
    );
    assert.equal(
      partWatched(
        part,
        [
          [100, 110],
          [115, 130],
        ],
        300,
      ),
      false,
      'a 5-second gap is a gap',
    );
  });

  test('the retake stays locked until every part is watched, and says which parts remain', () => {
    const parts = rewatchParts(mod, ['s001', 's003', 's004']);
    assert.deepEqual(
      partsRemaining(parts, [], 300).map((p) => p.step),
      ['s001', 's003', 's004'],
    );
    const afterOne = [[100, 131]];
    assert.deepEqual(
      partsRemaining(parts, afterOne, 300).map((p) => p.step),
      ['s001', 's004'],
    );
    const afterAll = [...afterOne, [8, 26], [150, 181]];
    assert.deepEqual(partsRemaining(parts, afterAll, 300), []);
  });

  test('times read as minutes and seconds', () => {
    assert.equal(clock(155.4), '2:35');
    assert.equal(clock(250), '4:10');
    assert.equal(clock(0), '0:00');
    assert.equal(clock(59.99), '0:59');
  });
});
