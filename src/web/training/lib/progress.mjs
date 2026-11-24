// What a learner has watched of a video: the ranges the player posts, their union, and whether a post is plausible.

/** The most seconds of video a learner can watch in a second of wall-clock time: the player's double speed. */
export const MAX_RATE = 2;
/** Seconds allowed on top, for the time a post spends on the way and the player's own timing. */
export const SLACK_SECONDS = 5;
/** How far back plausibility looks: every stretch of time ending now, starting at a post in the last ten minutes. */
export const WINDOW_MS = 10 * 60 * 1000;
/** At most this many ranges in one post. */
export const MAX_RANGES = 200;

/** Sorted, with overlapping ranges (and those closer than `gap` seconds) joined. */
export function mergeRanges(ranges, gap = 0) {
  const sorted = ranges.map(([a, b]) => [a, b]).sort((x, y) => x[0] - y[0] || x[1] - y[1]);
  const out = [];
  for (const [a, b] of sorted) {
    const last = out[out.length - 1];
    if (last && a <= last[1] + gap) last[1] = Math.max(last[1], b);
    else out.push([a, b]);
  }
  return out;
}

/** The seconds covered by a list of ranges, each counted once. */
export const unionSeconds = (ranges) => mergeRanges(ranges).reduce((s, [a, b]) => s + (b - a), 0);

/**
 * A posted list of ranges, [[from, to], …] in seconds, clamped to [0, duration] and merged. Empty ranges (and those
 * the wrong way round) are dropped. Throws a TypeError when the list is not a list of number pairs.
 */
export function cleanRanges(ranges, duration) {
  if (!Array.isArray(ranges) || ranges.length > MAX_RANGES) throw new TypeError('ranges must be a list of [from, to]');
  const clamp = (n) => Math.min(Math.max(n, 0), duration);
  const out = [];
  for (const r of ranges) {
    if (!Array.isArray(r) || r.length !== 2 || !r.every((n) => typeof n === 'number' && Number.isFinite(n))) {
      throw new TypeError('each range must be [from, to] in seconds');
    }
    const from = clamp(r[0]);
    const to = clamp(r[1]);
    if (to > from) out.push([from, to]);
  }
  return mergeRanges(out);
}

/**
 * Whether a learner can have watched what a post claims. The rule: no more seconds of video in a post than twice the
 * wall-clock seconds since the previous post, plus 5. It is applied to every stretch of time that ends now and starts
 * at one of the learner's earlier posts in the last ten minutes (the previous post's stretch is the rule itself), and
 * at the start of the session, so that many small posts in quick succession cannot add up to more than one large one.
 *
 * @param {object} p
 * @param {number} p.now           this post's time (ms)
 * @param {number} p.claim         the seconds of video this post adds (its ranges' union)
 * @param {{at:number, seconds:number}[]} p.posts  the learner's earlier posts (any module), each with its seconds
 * @param {number} [p.sessionStart] when the learner signed in (ms)
 * @returns {{ok: boolean, allowed: number, claimed: number, since: number}} the first stretch that fails, else the
 *   previous post's
 */
export function plausible({
  now,
  claim,
  posts,
  sessionStart,
  rate = MAX_RATE,
  slack = SLACK_SECONDS,
  windowMs = WINDOW_MS,
}) {
  const windowStart = now - windowMs;
  const recent = posts.filter((p) => p.at > windowStart && p.at <= now).sort((a, b) => b.at - a.at);
  const starts = recent.map((p) => p.at);
  starts.push(Math.max(windowStart, Number.isFinite(sessionStart) ? sessionStart : windowStart));
  let first = null;
  for (const start of starts) {
    const claimed = claim + recent.filter((p) => p.at > start).reduce((s, p) => s + p.seconds, 0);
    const allowed = (rate * Math.max(0, now - start)) / 1000 + slack;
    const result = { ok: claimed <= allowed + 1e-9, allowed, claimed, since: start };
    if (!result.ok) return result;
    first ??= result;
  }
  return first;
}

/** Watched, as a whole percentage of the video (rounded down, so that 89.9% never shows as 90%). */
export const watchedPercent = (seconds, duration) =>
  duration > 0 ? Math.min(100, Math.floor((seconds / duration) * 100 + 1e-9)) : 0;
