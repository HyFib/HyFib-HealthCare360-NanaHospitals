// The sweep's findings (fit-report/*.json, written by fit.spec.ts) as one Markdown table: each window, how many screens
// fit it, and each screen that does not fit some window with its first problems. `node apps/staff/fit/summary.mjs
// [report folder] [output file]`; in CI the output is the job's summary.
import { appendFileSync, existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import process from 'node:process';

const folder = process.argv[2] ?? 'fit-report';
const output = process.argv[3] ?? process.env.GITHUB_STEP_SUMMARY;
const screens = existsSync(folder)
  ? readdirSync(folder)
      .filter((file) => file.endsWith('.json'))
      .sort()
      .map((file) => JSON.parse(readFileSync(join(folder, file), 'utf8')))
  : [];

const lines = [`### Screens that fit each window (${screens.length} screens checked)`, ''];
if (screens.length > 0) {
  const windows = screens[0].results.map((result) => result.window);
  lines.push('| Window | Size | Screens that fit | Screens that do not |', '| --- | --- | --- | --- |');
  for (const [index, window] of windows.entries()) {
    const size = `${screens[0].results[index].width}x${screens[0].results[index].height}`;
    const failing = screens.filter((screen) => screen.results[index].problems.length > 0).length;
    lines.push(`| ${window} | ${size} | ${screens.length - failing} | ${failing} |`);
  }
  const states = Object.entries(Object.groupBy(screens, (screen) => screen.state)).map(
    ([state, list]) => `${state} ${list.length}`,
  );
  lines.push('', `Screens by what they showed: ${states.join(', ')}.`, '');
  const unchecked = screens.filter((screen) => screen.state !== 'with-data');
  if (unchecked.length > 0) {
    lines.push(
      `Screens without their data: ${unchecked.map((screen) => `${screen.path} (${screen.state})`).join(', ')}.`,
      '',
    );
  }
  const failing = screens.filter((screen) => screen.results.some((result) => result.problems.length > 0));
  if (failing.length > 0) {
    lines.push('| Screen | Windows that do not fit | First problems |', '| --- | --- | --- |');
    for (const screen of failing) {
      const bad = screen.results.filter((result) => result.problems.length > 0);
      const first = [...new Set(bad.flatMap((result) => result.problems))].slice(0, 3);
      const cell = (text) => text.replaceAll('|', '\\|').replaceAll('\n', ' ');
      lines.push(
        `| ${cell(screen.path)} | ${bad.map((result) => result.width).join(', ')} | ${first.map(cell).join('<br>')} |`,
      );
    }
  }
}
const text = lines.join('\n') + '\n';
// Also in the job's log, where it can be read without the run's summary page.
if (output) appendFileSync(output, text);
process.stdout.write(text);
