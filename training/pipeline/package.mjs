// Makes the training video package: every video with its subtitles, in folders by go-live wave, with an index page
// that opens in any browser without a network (who watches what, what each video teaches, its checks), a README and
// the checks as a table. Refuses when a video is missing or failed a check: make it again first (make.sh, retell.sh).
//
//   node training/pipeline/package.mjs <out-dir> [--part-mb 380]
//
// Writes <out-dir>/HC360-Training-Videos/ and its zip. A zip larger than --part-mb (default 380 MB, under the
// 400 MB a file sent in Claude can be) is made in parts of whole waves, as even in size as the waves allow; each part
// holds the index, the README and the checks, and the parts unzipped into one place make the one folder.
//
// The videos are linked into the package from training/out/<id>/, not copied; zip stores the files themselves.

import { execFileSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, symlinkSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { allVideos, pathFor, roleCoverage } from './paths.mjs';

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const OUT = join(ROOT, 'training/out');
const dest = resolve(process.argv[2] ?? '.');
const NAME = 'HC360-Training-Videos';
const pkg = join(dest, NAME);

const WAVES = {
  0: ['0 Before go-live', 'Before go-live: every member of staff'],
  1: ['1 Pharmacy and stores', 'Wave 1: pharmacy and stores'],
  2: ['2 Front office and OP billing', 'Wave 2: front office and OP billing'],
  3: ['3 Doctors', 'Wave 3: doctors'],
  4: ['4 Diagnostics', 'Wave 4: diagnostics'],
  5: ['5 In-patient', 'Wave 5: in-patient'],
  6: ['6 Back office', 'Wave 6: back office'],
  7: ['7 Patients and insights', 'Wave 7: patients and insights'],
};

const boards = [];
for (const file of readdirSync(join(ROOT, 'training/storyboards')).filter((f) => f.endsWith('.mjs')).sort()) {
  boards.push((await import(pathToFileURL(join(ROOT, 'training/storyboards', file)).href)).default);
}

// Every video must be made, with its subtitles, and pass every check.
const problems = [];
const videos = boards.map((s) => {
  const dir = join(OUT, s.id);
  const files = ['mp4', 'srt', 'vtt'].map((ext) => join(dir, `${s.id}.${ext}`));
  const qaFile = join(dir, 'qa.json');
  if (!files.every(existsSync) || !existsSync(qaFile)) {
    problems.push(`${s.id}: not made here (training/out/${s.id}/)`);
    return null;
  }
  const qa = JSON.parse(readFileSync(qaFile, 'utf8'));
  if (!qa.passed) problems.push(`${s.id}: fails ${Object.entries(qa.gates).filter(([, v]) => !v).map(([k]) => k).join(', ')}`);
  const wave = s.wave ?? 0;
  return { s, files, qa, wave, folder: WAVES[wave][0] };
});
if (problems.length) {
  console.error('Not packaged:');
  for (const p of problems) console.error(`  ${p}`);
  process.exit(1);
}
videos.sort((a, b) => a.wave - b.wave || a.s.id.localeCompare(b.s.id));

// Who watches what (paths.mjs, as curriculum.mjs: the videos a role is given, and the other videos offered to it), and
// how much of each role's menu the videos teach. Only made videos are in the package, so only those are passed.
const { roles } = JSON.parse(readFileSync(join(ROOT, 'training/curriculum/role-menus.json'), 'utf8'));
const madeVideos = allVideos(boards, {});
const byId = Object.fromEntries(videos.map((v) => [v.s.id, v]));

// The package folder: the videos linked in, by wave.
rmSync(pkg, { recursive: true, force: true });
for (const v of videos) {
  mkdirSync(join(pkg, v.folder), { recursive: true });
  for (const f of v.files) symlinkSync(f, join(pkg, v.folder, f.split('/').pop()));
}

// The parts: the wave folders in order, cut where the largest part is smallest, in as few parts as fit the limit.
const partFlag = process.argv.indexOf('--part-mb');
const partLimit = (partFlag > 0 ? Number(process.argv[partFlag + 1]) : 380) * 1024 * 1024;
const folders = [...new Set(videos.map((v) => v.folder))];
const folderBytes = folders.map((f) => videos.filter((v) => v.folder === f).reduce((n, v) => n + v.files.reduce((m, x) => m + statSync(x).size, 0), 0));
const cutsOf = (k, from) => (k === 0 ? [[]] : Array.from({ length: folders.length - from - k + 1 }, (_, i) => from + i).flatMap((c) => cutsOf(k - 1, c + 1).map((rest) => [c, ...rest])));
let parts = null;
for (let n = Math.max(1, Math.ceil(folderBytes.reduce((a, b) => a + b, 0) / partLimit)); !parts && n <= folders.length; n++) {
  for (const cuts of cutsOf(n - 1, 1)) {
    const bounds = [0, ...cuts, folders.length];
    const groups = bounds.slice(0, -1).map((b, i) => ({ folders: folders.slice(b, bounds[i + 1]), bytes: folderBytes.slice(b, bounds[i + 1]).reduce((a, c) => a + c, 0) }));
    const largest = Math.max(...groups.map((g) => g.bytes));
    if (largest <= partLimit && (!parts || largest < Math.max(...parts.map((g) => g.bytes)))) parts = groups;
  }
}
if (!parts) {
  console.error(`One wave alone is larger than ${partLimit / 1048576} MB: raise --part-mb.`);
  process.exit(1);
}
const zipName = (i) => (parts.length === 1 ? `${NAME}.zip` : `${NAME}-part-${i + 1}-of-${parts.length}.zip`);
const partsNote =
  parts.length === 1
    ? ''
    : `This package comes in ${parts.length} zip files: ${parts.map((p, i) => `${zipName(i)} (${p.folders.join(', ')})`).join('; ')}. Unzip all of them into the same place: together they make one ${NAME} folder.`;

const esc = (t) => String(t).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const len = (sec) => {
  const s = Math.round(sec);
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`;
};
const href = (v, ext) => encodeURI(`${v.folder}/${v.s.id}.${ext}`);
const total = videos.reduce((n, v) => n + v.qa.format.seconds, 0);
const commit = execFileSync('git', ['-C', ROOT, 'rev-parse', '--short', 'HEAD']).toString().trim();
const made = new Date().toLocaleDateString('en-IN', { day: 'numeric', month: 'long', year: 'numeric' });

const roleRows = [...roles]
  .filter((r) => r.role !== 'Service')
  .map((r) => {
    const { required: path, offered } = pathFor(r, madeVideos);
    const wave = Math.min(...path.filter((s) => s.role !== '*').map((s) => s.wave ?? 9), 9);
    const cover = roleCoverage(r, madeVideos);
    const links = cover.links;
    const left = links.filter((l) => l.by === 'none').map((l) => ({ ...l, area: l.moduleTitle }));
    return { r, path, offered, wave, links, left, cover };
  })
  .sort((a, b) => a.wave - b.wave || a.r.role.localeCompare(b.r.role));

const roleName = (r) => (r.role === 'SuperAdmin' ? 'System administrator' : boards.find((s) => s.role === r.role)?.roleLabel ?? r.role);

// A link's words: the title up to its colon ("The pharmacist's day"), or the whole title when several videos begin
// alike ("Pharmacy: ..." is several videos).
const beginning = (s) => s.title.split(':')[0];
const alike = (s) => videos.filter((v) => beginning(v.s) === beginning(s)).length > 1;
const linkWords = (s) => (alike(s) ? s.title : beginning(s));

// The same paths by department: the departments of the hospital's staff list, each with its HC360 roles (kept by hand
// for the training portal, which gives a person the videos of their department's roles).
const departments = JSON.parse(readFileSync(join(ROOT, 'src/web/training/content/departments.json'), 'utf8'));
const departmentRows = Object.entries(departments).map(([department, names]) => {
  const paths = names.map((name) => pathFor(roles.find((r) => r.role === name), madeVideos));
  const required = [...new Set(paths.flatMap((path) => path.required))];
  const offered = [...new Set(paths.flatMap((path) => path.offered))].filter((s) => !required.includes(s));
  const seconds = required.reduce((n, s) => n + byId[s.id].qa.format.seconds, 0);
  return { department, names, required, offered, seconds };
});

const html = `<!doctype html>
<html lang="en-IN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>HC360 training videos</title>
<style>
:root { --ink:#1b2430; --muted:#5b6675; --line:#dde3ea; --bg:#f7f9fb; --card:#fff; --teal:#0b6e75; --amber:#b86e00; --good:#1d7a3a; }
@media (prefers-color-scheme: dark) { :root { --ink:#e8edf2; --muted:#a3adb9; --line:#2c3642; --bg:#12171d; --card:#1a2129; --teal:#5cc6cc; --amber:#f0b44c; --good:#6fd08c; } }
* { box-sizing: border-box; }
body { margin:0; background:var(--bg); color:var(--ink); font:16px/1.55 system-ui, "Segoe UI", Roboto, sans-serif; }
main { max-width: 1060px; margin: 0 auto; padding: 28px 16px 64px; }
h1 { font-size: 1.9rem; margin: 0 0 6px; } h2 { margin: 40px 0 12px; font-size: 1.35rem; } h3 { margin: 0 0 4px; font-size: 1.05rem; }
p { margin: 0 0 12px; } .muted { color: var(--muted); } a { color: var(--teal); }
.steps { counter-reset: s; padding: 0; list-style: none; display: grid; gap: 8px; }
.steps li { background: var(--card); border: 1px solid var(--line); border-radius: 10px; padding: 10px 14px 10px 48px; position: relative; }
.steps li::before { counter-increment: s; content: counter(s); position: absolute; left: 14px; top: 10px; width: 24px; height: 24px; border-radius: 50%; background: var(--teal); color: #fff; font-weight: 700; text-align: center; font-size: .85rem; line-height: 24px; }
.wrap { overflow-x: auto; border: 1px solid var(--line); border-radius: 10px; background: var(--card); }
table { border-collapse: collapse; width: 100%; font-size: .93rem; }
th, td { text-align: left; padding: 8px 10px; border-bottom: 1px solid var(--line); vertical-align: top; }
th { font-size: .8rem; text-transform: uppercase; letter-spacing: .04em; color: var(--muted); }
tr:last-child td { border-bottom: 0; } td.num { text-align: right; white-space: nowrap; font-variant-numeric: tabular-nums; }
.cards { display: grid; gap: 12px; grid-template-columns: repeat(auto-fill, minmax(300px, 1fr)); }
.card { background: var(--card); border: 1px solid var(--line); border-radius: 12px; padding: 14px 16px; display: flex; flex-direction: column; gap: 6px; }
.card ul { margin: 2px 0 6px; padding-left: 18px; color: var(--muted); font-size: .92rem; }
.meta { font-size: .85rem; color: var(--muted); } .links { display: flex; gap: 14px; font-size: .92rem; margin-top: auto; }
.links a.play { font-weight: 700; } .ok { color: var(--good); font-weight: 600; } .nw { white-space: nowrap; }
details { margin-top: 4px; } summary { cursor: pointer; color: var(--muted); font-size: .88rem; }
.note { border-left: 4px solid var(--amber); background: var(--card); padding: 10px 14px; border-radius: 0 10px 10px 0; }
</style>
</head>
<body><main>
<h1>HealthCare360 training videos</h1>
<p class="muted">Nana Hospitals · ${videos.length} videos · ${Math.floor(total / 3600)} h ${Math.round((total % 3600) / 60)} min · subtitles burned in, and as SRT and WebVTT files · recorded on HC360 ${esc(commit)} · package made ${esc(made)}</p>

<h2>How to use these videos</h2>
<ol class="steps">
<li>Find your role, or your department, in the tables below. They list your videos in the order to watch them.</li>
<li>Watch them shortly before your department goes live (its wave). Pause and try each step yourself.</li>
<li>Practise on the training server with your own account, until you can finish your department's day script without help: that is the check before go-live.</li>
</ol>
${partsNote ? `<p class="note">${esc(partsNote)}</p>\n` : ''}<p class="note">The patients and data in the videos are fictional (a demonstration morning at Nana Hospitals, Theni). The narrator is a synthetic Indian-English voice. Every video was recorded by doing the work in HC360 itself, signed in as the role.</p>

<h2>Who watches what</h2>
<div class="wrap"><table>
<thead><tr><th>Role</th><th class="nw">Go-live</th><th>Videos, in order</th><th class="num">Menu links taught</th></tr></thead>
<tbody>
${roleRows
  .map(
    ({ r, path, offered, wave, links, left, cover }) => `<tr><td><strong>${esc(roleName(r))}</strong><br><span class="meta">${esc(r.responsibility)}</span></td>
<td class="nw">${esc(WAVES[wave]?.[1].split(':')[0] ?? '')}</td>
<td>${path.map((s) => `<a href="${href(byId[s.id], 'mp4')}">${esc(linkWords(s))}</a>`).join(' → ')}${
      offered.length
        ? `<br><span class="meta">Also for this role: ${offered.map((s) => `<a href="${href(byId[s.id], 'mp4')}">${esc(linkWords(s))}</a>`).join(', ')}</span>`
        : ''
    }${
      left.length && r.role !== 'Patient'
        ? `<details><summary>${left.length} screens in this role's menu are not in its videos</summary><span class="meta">${left.map((l) => esc(`${l.area} › ${l.label}`)).join('; ')}</span></details>`
        : ''
    }</td>
<td class="num">${r.role === 'Patient' ? 'portal' : `${cover.required} of ${links.length}${cover.offered ? ` (${cover.required + cover.offered} with the other videos)` : ''}`}</td></tr>`,
  )
  .join('\n')}
</tbody></table></div>
<p class="meta">A role's menu holds more screens than one video can teach. The screens not in a role's videos are listed under each role: trainers show them on the training server, or the department decides they are not used yet.</p>

<h2>By department</h2>
<div class="wrap"><table>
<thead><tr><th>Department</th><th>HC360 role</th><th>Videos to watch, in order</th><th class="num">Time</th></tr></thead>
<tbody>
${departmentRows
  .map(
    ({ department, names, required, offered, seconds }) => `<tr><td><strong>${esc(department)}</strong></td>
<td>${names.map((name) => esc(roleName(roles.find((r) => r.role === name)))).join(', ')}</td>
<td>${required.map((s) => `<a href="${href(byId[s.id], 'mp4')}">${esc(linkWords(s))}</a>`).join(' → ')}${
      offered.length ? `<br><span class="meta">${offered.length} more are offered to this department: see its role in the table above.</span>` : ''
    }</td>
<td class="num">${len(seconds)}</td></tr>`,
  )
  .join('\n')}
</tbody></table></div>
<p class="meta">The departments are those of the hospital's staff list. HR confirms the role each person works in. A person who works in two roles watches both roles' videos.</p>

${Object.entries(WAVES)
  .filter(([w]) => videos.some((v) => v.wave === Number(w)))
  .map(
    ([w, [, title]]) => `<h2>${esc(title)}</h2>
<div class="cards">
${videos
  .filter((v) => v.wave === Number(w))
  .map(
    (v) => `<div class="card">
<h3>${esc(v.s.title)}</h3>
<div class="meta">${esc(v.s.roleLabel)} · ${len(v.qa.format.seconds)}</div>
<ul>${v.s.objectives.map((o) => `<li>${esc(o)}</li>`).join('')}</ul>
<div class="links"><a class="play" href="${href(v, 'mp4')}">Play</a><a href="${href(v, 'srt')}">Subtitles (SRT)</a><a href="${href(v, 'vtt')}">WebVTT</a></div>
</div>`,
  )
  .join('\n')}
</div>`,
  )
  .join('\n')}

<h2>How each video was checked</h2>
<p>Each video was made by a script that does the work in HC360 as the role: if a step fails, there is no video. Then it is checked automatically, and all ${videos.length} pass all six checks:</p>
<ul>
<li><strong>Run:</strong> every step worked, with no server errors, and what the narrator describes was on the screen.</li>
<li><strong>Speech:</strong> an independent speech recogniser (Whisper) transcribed the video; the share of words it heard differently from the script (WER) must be 5% or less.</li>
<li><strong>Pace:</strong> 120 to 150 words a minute, unhurried for listeners whose first language is not English.</li>
<li><strong>Captions:</strong> at most two lines of 42 characters, each on screen 0.8 to 7 seconds, at 17 characters a second or fewer.</li>
<li><strong>Loudness:</strong> −16 LUFS (within 1), peaks below −1 dBTP, so every video plays at the same volume.</li>
<li><strong>Format:</strong> 1920×1080 at 30 frames a second, H.264 with AAC sound and chapters, which plays on any computer or phone.</li>
</ul>
<div class="wrap"><table>
<thead><tr><th>Video</th><th class="num">Length</th><th class="num">WER</th><th class="num">Words/min</th><th class="num">Max chars/s</th><th class="num">Loudness</th><th>Checks</th></tr></thead>
<tbody>
${videos
  .map(
    (v) => `<tr><td>${esc(v.s.title)}</td><td class="num">${len(v.qa.format.seconds)}</td><td class="num">${v.qa.speech.wer}%</td><td class="num">${v.qa.pace.wordsPerMinute}</td><td class="num">${v.qa.captions.maxCharsPerSecond}</td><td class="num">${v.qa.loudness.integratedLufs} LUFS</td><td class="ok">all 6 pass</td></tr>`,
  )
  .join('\n')}
</tbody></table></div>
<p class="meta">People still decide what a script cannot: each department head confirms their role's video matches how the department works, the medical director and nursing superintendent sign off the doctor and nurse videos, and pilot users finish the day script on the training server.</p>
</main></body></html>
`;
writeFileSync(join(pkg, 'index.html'), html);

const readme = `HealthCare360 training videos - Nana Hospitals
${videos.length} videos, ${Math.floor(total / 3600)} h ${Math.round((total % 3600) / 60)} min. Recorded on HC360 ${commit}; package made ${made}.
${partsNote ? `\n${partsNote}\n` : ''}
Open index.html in any web browser (no internet needed): it shows which videos each role and each department
watches, in order, what each video teaches, and links to play them.

Each video is an MP4 file (1920x1080, H.264 and AAC) with the subtitles burned in. The same subtitles are also
given as .srt and .vtt files, for players and learning systems that show them separately.

Watch the "0 Before go-live" videos first, then your role's video, shortly before your department goes live.
Then practise on the training server with your own account, until you can finish your department's day script
without help.

The patients and data in the videos are fictional. The narrator is a synthetic Indian-English voice.

Folders:
${Object.values(WAVES)
  .filter(([folder]) => videos.some((v) => v.folder === folder))
  .map(([folder]) => `  ${folder}/\n${videos.filter((v) => v.folder === folder).map((v) => `      ${v.s.id}.mp4   ${v.s.title} (${len(v.qa.format.seconds)})`).join('\n')}`)
  .join('\n')}

QA-checks.csv lists each video's automatic checks (all pass).
`;
writeFileSync(join(pkg, 'README.txt'), readme.replace(/\n/g, '\r\n'));

const csv = [
  'video,title,role,wave,seconds,wer_percent,words_per_minute,max_chars_per_second,loudness_lufs,checks',
  ...videos.map((v) =>
    [v.s.id, `"${v.s.title.replace(/"/g, '""')}"`, `"${v.s.roleLabel}"`, v.wave, v.qa.format.seconds, v.qa.speech.wer, v.qa.pace.wordsPerMinute,
      v.qa.captions.maxCharsPerSecond, v.qa.loudness.integratedLufs, 'all 6 pass'].join(','),
  ),
].join('\r\n');
writeFileSync(join(pkg, 'QA-checks.csv'), `${csv}\r\n`);

// The zip, or its parts: videos stored as they are (already compressed), the rest compressed.
for (const f of readdirSync(dest)) if (f.startsWith(NAME) && f.endsWith('.zip')) rmSync(join(dest, f));
for (const [i, part] of parts.entries()) {
  const zipFile = join(dest, zipName(i));
  const entries = ['index.html', 'README.txt', 'QA-checks.csv', ...part.folders].map((f) => `${NAME}/${f}`);
  execFileSync('zip', ['-r', '-q', '-n', '.mp4', zipFile, ...entries], { cwd: dest, stdio: 'inherit' });
  console.log(`${zipFile}  (${part.folders.join(', ')})`);
}
console.log(`${videos.length} videos, ${len(total)} in all, in ${parts.length} zip file${parts.length === 1 ? '' : 's'}`);
