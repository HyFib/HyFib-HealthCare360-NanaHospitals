// Runs a journey's files (journeys/<journey>/*.e2e.mjs), each on a fresh instance from an empty database, and the
// whole journey again: a scenario that passes only once, or only after another, shows as such (README.md).
//
//   node e2e/run.mjs <journey> <slot> [--runs 2] [--start 1] [--files a.e2e.mjs,b.e2e.mjs] [--keep]
//
// Results go to E2E_RESULTS (E2E_ROOT/results) /<journey>/run-<n>/<file>/: Playwright's results.json and HTML report,
// the screens of failed tests, server-errors.txt, the errors the server logged while the file ran (an error the screen
// did not show is still an error), and outcome.json. summary.json beside them has each file's outcome in each run,
// from every invocation: `--files a.e2e.mjs --runs 1 --start 2` adds a second run of one file to the first.

import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { basename, dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';
import { ROOT, down, fresh, readInstance, up } from './lib/stack.mjs';

const HERE = dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2);
const [journey, slotText] = args;
const option = (name, fallback) => {
  const i = args.indexOf(`--${name}`);
  return i >= 0 ? args[i + 1] : fallback;
};
const USAGE = 'Usage: node e2e/run.mjs <journey> <slot> [--runs 2] [--start 1] [--files a.e2e.mjs,b.e2e.mjs] [--keep]';
// Anything else is refused: a second file given after a space, not a comma, would otherwise be dropped unseen, and the
// summary would go on showing that file's earlier outcome.
const unknown = [];
for (let i = 2; i < args.length; i++) {
  if (['--runs', '--start', '--files'].includes(args[i])) i += 1;
  else if (args[i] !== '--keep') unknown.push(args[i]);
}
if (!journey || !/^\d+$/.test(slotText ?? '') || unknown.length) {
  console.error(unknown.length ? `Not understood: ${unknown.join(' ')}\n${USAGE}` : USAGE);
  process.exit(2);
}
const slot = Number(slotText);
const runs = Number(option('runs', '2'));
const start = Number(option('start', '1'));
const dir = join(HERE, 'journeys', journey);
const files = (
  option('files', null)?.split(',') ??
  readdirSync(dir)
    .filter((f) => f.endsWith('.e2e.mjs'))
    .sort()
).map((f) => join(dir, f));
const missing = files.filter((f) => !existsSync(f));
if (missing.length) {
  console.error(`No such file in journeys/${journey}: ${missing.map((f) => basename(f)).join(', ')}`);
  process.exit(2);
}
const RESULTS = join(process.env.E2E_RESULTS ?? join(ROOT, 'results'), journey);
const MAX_STARTUPS = Number(process.env.E2E_STARTUPS ?? 2);

/** Starting a server is the one heavy step (migrations, the seed, the first compile): only a few at once per machine. */
async function startupSlot() {
  const locks = join(ROOT, 'locks');
  mkdirSync(locks, { recursive: true });
  for (;;) {
    for (let i = 0; i < MAX_STARTUPS; i++) {
      const lock = join(locks, `startup-${i}`);
      try {
        mkdirSync(lock);
        writeFileSync(join(lock, 'pid'), String(process.pid));
        return () => rmSync(lock, { recursive: true, force: true });
      } catch {
        const pid = Number(existsSync(join(lock, 'pid')) ? readFileSync(join(lock, 'pid'), 'utf8') : 0);
        const stale = pid > 0 && !isAlive(pid);
        const old = existsSync(lock) && Date.now() - statSync(lock).mtimeMs > 10 * 60_000;
        if (stale || old) rmSync(lock, { recursive: true, force: true });
      }
    }
    await new Promise((done) => setTimeout(done, 2000));
  }
}

function isAlive(pid) {
  try {
    process.kill(pid, 0);
    return true;
  } catch {
    return false;
  }
}

async function freshInstance(first) {
  const release = await startupSlot();
  try {
    return first ? await up(journey, slot) : await fresh(journey);
  } finally {
    release();
  }
}

function playwright(file, out) {
  return new Promise((resolve) => {
    const child = spawn(
      'npx',
      ['playwright', 'test', '-c', join(HERE, 'playwright.config.mjs'), relative(join(HERE, '..'), file)],
      {
        cwd: join(HERE, '..'),
        env: { ...process.env, E2E_INSTANCE: journey, E2E_OUT: out },
        stdio: 'inherit',
      },
    );
    child.on('exit', (code) => resolve(code ?? 1));
  });
}

/** The ERR and FTL lines (and their stack traces) the server logged since `offset` bytes into its console log. */
function serverErrors(log, offset) {
  if (!existsSync(log)) return [];
  const text = readFileSync(log).subarray(offset).toString('utf8');
  const errors = [];
  let current = null;
  for (const line of text.split('\n')) {
    if (/^\[\d\d:\d\d:\d\d (ERR|FTL)\]/.test(line)) {
      current = [line];
      errors.push(current);
    } else if (/^\[\d\d:\d\d:\d\d [A-Z]{3}\]/.test(line)) {
      current = null;
    } else if (current && current.length < 25) {
      current.push(line);
    }
  }
  return errors.map((e) => e.join('\n'));
}

function outcome(out) {
  const file = join(out, 'results.json');
  if (!existsSync(file)) return { passed: 0, failed: 0, skipped: 0, tests: [], error: 'no results.json' };
  const report = JSON.parse(readFileSync(file, 'utf8'));
  const tests = [];
  const walk = (suite, titles) => {
    for (const spec of suite.specs ?? []) {
      for (const t of spec.tests ?? []) {
        const result = t.results?.at(-1);
        tests.push({
          title: [...titles, spec.title].filter(Boolean).join(' › '),
          status: result?.status ?? 'unknown',
          seconds: Math.round((result?.duration ?? 0) / 100) / 10,
          error: result?.error?.message?.split('\n').slice(0, 6).join('\n'),
        });
      }
    }
    for (const child of suite.suites ?? []) walk(child, [...titles, child.title]);
  };
  for (const suite of report.suites ?? []) walk(suite, []);
  return {
    passed: tests.filter((t) => t.status === 'passed').length,
    failed: tests.filter((t) => t.status === 'failed' || t.status === 'timedOut').length,
    skipped: tests.filter((t) => t.status === 'skipped').length,
    tests,
  };
}

/** Every file's outcome in every run so far, from each run's outcome.json files (this invocation's and earlier ones). */
function readSummary() {
  const runDirs = existsSync(RESULTS)
    ? readdirSync(RESULTS)
        .filter((d) => /^run-\d+$/.test(d))
        .sort((a, b) => Number(a.slice(4)) - Number(b.slice(4)))
    : [];
  return {
    journey,
    slot,
    runs: runDirs.map((d) => ({
      run: Number(d.slice(4)),
      files: readdirSync(join(RESULTS, d))
        .filter((f) => existsSync(join(RESULTS, d, f, 'outcome.json')))
        .sort()
        .map((f) => JSON.parse(readFileSync(join(RESULTS, d, f, 'outcome.json'), 'utf8'))),
    })),
  };
}

let first = !existsSync(join(ROOT, journey, 'instance.json'));
let failedNow = false;
for (let run = start; run < start + runs; run++) {
  for (const file of files) {
    const name = basename(file, '.e2e.mjs');
    const out = join(RESULTS, `run-${run}`, name);
    rmSync(out, { recursive: true, force: true });
    mkdirSync(out, { recursive: true });
    const { seconds } = await freshInstance(first);
    first = false;
    const instance = readInstance(journey);
    const log = join(instance.dir, 'logs', 'server.out');
    const offset = existsSync(log) ? statSync(log).size : 0;
    console.log(`\n=== ${journey} run ${run}: ${name} (fresh instance in ${seconds} s)`);
    const code = await playwright(file, out);
    const errors = serverErrors(log, offset);
    writeFileSync(join(out, 'server-errors.txt'), errors.join('\n\n'));
    const result = { file: name, exit: code, serverErrors: errors.length, ...outcome(out) };
    writeFileSync(join(out, 'outcome.json'), JSON.stringify(result, null, 2));
    failedNow ||= result.failed > 0 || result.exit !== 0;
    writeFileSync(join(RESULTS, 'summary.json'), JSON.stringify(readSummary(), null, 2));
  }
}
const summary = readSummary();
if (!args.includes('--keep')) await down(journey);

console.log(`\n${journey}: every run so far, results in ${RESULTS}`);
for (const record of summary.runs) {
  for (const f of record.files) {
    console.log(
      `  run ${record.run}  ${f.file.padEnd(32)} ${f.passed} passed, ${f.failed} failed, ${f.skipped} skipped, ` +
        `${f.serverErrors} server errors`,
    );
  }
}
const names = [
  ...new Set(summary.runs.flatMap((r) => r.files.flatMap((f) => f.tests.map((t) => `${f.file}: ${t.title}`)))),
];
const flaky = names.filter((n) => {
  const statuses = summary.runs.map((r) => {
    const [file, title] = n.split(': ');
    return r.files.find((f) => f.file === file)?.tests.find((t) => t.title === title)?.status;
  });
  return new Set(statuses).size > 1;
});
if (flaky.length) console.log(`  Different between runs:\n    ${flaky.join('\n    ')}`);
// The exit code is this invocation's: 1 if a file it ran failed.
process.exit(failedNow ? 1 : 0);
