// What a learner has watched (lib/progress.mjs): the posted ranges, their union, and the plausibility rule.
import assert from 'node:assert/strict';
import { describe, test } from 'node:test';
import { cleanRanges, mergeRanges, plausible, unionSeconds, watchedPercent } from '../lib/progress.mjs';

describe('posted ranges', () => {
  test('are clamped to the video, merged and sorted', () => {
    assert.deepEqual(
      cleanRanges(
        [
          [-5, 10],
          [250, 400],
          [5, 20],
        ],
        285.5,
      ),
      [
        [0, 20],
        [250, 285.5],
      ],
    );
  });

  test('drop empty ranges and those the wrong way round', () => {
    assert.deepEqual(
      cleanRanges(
        [
          [10, 10],
          [30, 20],
          [400, 500],
        ],
        285.5,
      ),
      [],
    );
  });

  test('refuse anything but a list of number pairs', () => {
    for (const bad of [
      'x',
      null,
      [[1]],
      [[1, 2, 3]],
      [['1', 2]],
      [[0, Infinity]],
      [[NaN, 1]],
      Array(201).fill([0, 1]),
    ]) {
      assert.throws(() => cleanRanges(bad, 100), TypeError, JSON.stringify(bad));
    }
  });
});

describe('the union of what was watched', () => {
  test('counts each second once', () => {
    assert.equal(
      unionSeconds([
        [0, 10],
        [5, 15],
        [20, 30],
        [25, 26],
      ]),
      25,
    );
    assert.equal(unionSeconds([]), 0);
  });

  test('joins ranges closer than a gap only when asked', () => {
    assert.deepEqual(
      mergeRanges([
        [0, 10],
        [10.5, 20],
      ]),
      [
        [0, 10],
        [10.5, 20],
      ],
    );
    assert.deepEqual(
      mergeRanges(
        [
          [0, 10],
          [10.5, 20],
        ],
        1,
      ),
      [[0, 20]],
    );
  });

  test('as a percentage, rounded down', () => {
    assert.equal(watchedPercent(256.95, 285.5), 90);
    assert.equal(watchedPercent(256.9, 285.5), 89);
    assert.equal(watchedPercent(285.5, 285.5), 100);
    assert.equal(watchedPercent(10, 0), 0);
  });
});

describe('plausibility: no more than twice the wall-clock time since the previous post, plus 5 seconds', () => {
  const t0 = 1_800_000_000_000;
  const s = 1000;

  test('the first post of a session counts from the sign-in', () => {
    assert.equal(plausible({ now: t0 + 20 * s, claim: 45, posts: [], sessionStart: t0 }).ok, true);
    assert.equal(plausible({ now: t0 + 20 * s, claim: 45.1, posts: [], sessionStart: t0 }).ok, false);
  });

  test('a post every 15 seconds at normal or double speed passes; a jump does not', () => {
    const posts = [{ at: t0 + 15 * s, seconds: 15 }];
    assert.equal(plausible({ now: t0 + 30 * s, claim: 15, posts, sessionStart: t0 }).ok, true);
    assert.equal(plausible({ now: t0 + 30 * s, claim: 35, posts, sessionStart: t0 }).ok, true);
    const jump = plausible({ now: t0 + 30 * s, claim: 200, posts, sessionStart: t0 });
    assert.equal(jump.ok, false);
    assert.equal(jump.allowed, 35);
    assert.equal(jump.since, t0 + 15 * s);
  });

  test('many small posts cannot add up to more than one large post could', () => {
    // Ten posts of 6 s each, a tenth of a second apart, each within 2 × 0.1 + 5: together 60 s in one second.
    const posts = [];
    let now = t0 + 10 * s;
    let refused = 0;
    for (let i = 0; i < 10; i++) {
      now += 100;
      const r = plausible({ now, claim: 6, posts, sessionStart: t0 });
      if (r.ok) posts.push({ at: now, seconds: 6 });
      else refused++;
    }
    assert.ok(refused > 0);
    const total = posts.reduce((n, p) => n + p.seconds, 0);
    assert.ok(total <= 2 * 11 + 5, `${total} seconds accepted in 11 seconds`);
  });

  test('counts posts for every module of the learner', () => {
    const posts = [
      { at: t0 + 10 * s, seconds: 20 },
      { at: t0 + 20 * s, seconds: 20 },
    ];
    // 20 s after sign-in... 40 s already claimed in 20 s: another 10 s right away is too much.
    assert.equal(plausible({ now: t0 + 21 * s, claim: 10, posts, sessionStart: t0 }).ok, false);
    assert.equal(plausible({ now: t0 + 21 * s, claim: 6, posts, sessionStart: t0 }).ok, true);
  });

  test('counts the posts of the last ten minutes, and no older ones', () => {
    const posts = [{ at: t0 + 60 * s, seconds: 120 }];
    // 590 s after sign-in: 2 x 590 + 5 = 1185 s in all, of which the earlier post claimed 120.
    assert.equal(plausible({ now: t0 + 590 * s, claim: 1065, posts, sessionStart: t0 }).ok, true);
    assert.equal(plausible({ now: t0 + 590 * s, claim: 1066, posts, sessionStart: t0 }).ok, false);
    // Ten minutes after it, that post no longer counts: 2 x 600 + 5.
    assert.equal(plausible({ now: t0 + 660 * s, claim: 1205, posts, sessionStart: t0 }).ok, true);
    assert.equal(plausible({ now: t0 + 660 * s, claim: 1206, posts, sessionStart: t0 }).ok, false);
  });
});
