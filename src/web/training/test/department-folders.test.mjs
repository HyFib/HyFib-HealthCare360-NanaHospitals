// The training videos as a folder per department (scripts/department-folders.mjs): the portal's own list and order
// for each department, as hard links to the one copy of each video.
import assert from 'node:assert/strict';
import {
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, describe, test } from 'node:test';
import { videosForRoles } from '../lib/accounts.mjs';
import { fileName, makeDepartmentFolders, MARK, PORTAL } from '../scripts/department-folders.mjs';

const work = mkdtempSync(join(tmpdir(), 'hc360-departments-'));
after(() => rmSync(work, { recursive: true, force: true }));

const modules = new Map(
  [
    { id: 'm-shared', title: 'Getting started', role: '*', wave: 0, seconds: 390 },
    { id: 'm-desk', title: 'Front desk: the queue', role: 'desk', wave: 2, seconds: 61 },
    { id: 'm-bill', title: 'Billing / refunds?', role: 'bill', wave: 2, seconds: 125 },
    { id: 'm-extra', title: 'Reports.', role: 'desk', wave: 7, seconds: 30 },
    { id: 'm-absent', title: 'Not rendered yet', role: 'bill', wave: 3, seconds: 60 },
  ].map((m) => [m.id, m]),
);
const roleModules = {
  desk: { required: ['m-desk', 'm-shared'], optional: ['m-extra'] },
  bill: { required: ['m-bill', 'm-shared', 'm-absent'], optional: [] },
};
const departments = { RECEPTION: ['desk'], 'CASH COUNTER': ['desk', 'bill'] };

const videos = join(work, 'videos');
for (const [folder, ids] of [
  ['0 Before go-live', ['m-shared']],
  ['2 Front office', ['m-desk', 'm-bill']],
  ['7 Insights', ['m-extra']],
]) {
  mkdirSync(join(videos, 'HC360-Training-Videos', folder), { recursive: true });
  for (const id of ids) {
    writeFileSync(join(videos, 'HC360-Training-Videos', folder, `${id}.mp4`), `video ${id}`);
    writeFileSync(join(videos, 'HC360-Training-Videos', folder, `${id}.srt`), `captions ${id}`);
  }
}
const make = (out, more = {}) => makeDepartmentFolders({ videos, out, departments, roleModules, modules, ...more });

describe('a folder of videos per department', () => {
  const out = join(work, 'by-department');
  const done = make(out);

  test("each department's required videos in the portal's order, its optional ones in Optional", () => {
    assert.deepEqual(readdirSync(out).sort(), [MARK, 'CASH COUNTER', 'RECEPTION']);
    assert.deepEqual(readdirSync(join(out, 'RECEPTION')).sort(), [
      '01 Getting started.mp4',
      '01 Getting started.srt',
      '02 Front desk - the queue.mp4',
      '02 Front desk - the queue.srt',
      'Optional',
      'README.txt',
    ]);
    assert.deepEqual(readdirSync(join(out, 'RECEPTION', 'Optional')).sort(), ['01 Reports.mp4', '01 Reports.srt']);
    // Two roles: the shared video once, then each role's by go-live wave, as the portal lists them.
    const mp4 = readdirSync(join(out, 'CASH COUNTER')).filter((f) => f.endsWith('.mp4'));
    assert.deepEqual(mp4, ['01 Getting started.mp4', '02 Front desk - the queue.mp4', '03 Billing refunds.mp4']);
    assert.equal(readFileSync(join(out, 'CASH COUNTER', '03 Billing refunds.mp4'), 'utf8'), 'video m-bill');
  });

  test('hard links to the one copy of each video, so the folders take no more disk space', () => {
    const source = join(videos, 'HC360-Training-Videos', '0 Before go-live', 'm-shared.mp4');
    const linked = join(out, 'RECEPTION', '01 Getting started.mp4');
    assert.equal(statSync(linked).ino, statSync(source).ino);
    assert.equal(statSync(source).nlink, 3, 'the package, and two departments');
    assert.equal(done.copied, 0);
    assert.equal(done.linked, 7, 'three for RECEPTION, four for CASH COUNTER (its optional one too)');
  });

  test("a README in each department's folder: the list, and the portal for the quizzes and progress", () => {
    const readme = readFileSync(join(out, 'CASH COUNTER', 'README.txt'), 'utf8');
    assert.match(readme, /^HC360 training videos for CASH COUNTER \(HC360 roles: desk, bill\)\r\n/);
    assert.ok(readme.includes(PORTAL));
    assert.match(readme, /03 Billing refunds \(2 min\)\r\n/);
    assert.match(readme, /04 Not rendered yet \(1 min\): not in the video package yet/);
    assert.ok(!readme.includes('\n\n') && !/[^\r]\n/.test(readme), 'Windows line ends, for Notepad');
  });

  test('a video not in the package is left out and named', () => {
    assert.deepEqual(done.missing, ['m-absent']);
    assert.ok(!readdirSync(join(out, 'CASH COUNTER')).some((f) => f.startsWith('04 ')));
  });

  test('made again on each run; never into a folder it did not make', () => {
    writeFileSync(join(out, 'RECEPTION', 'left over.mp4'), 'old');
    make(out);
    assert.ok(!existsSync(join(out, 'RECEPTION', 'left over.mp4')));
    const theirs = join(work, 'theirs');
    mkdirSync(theirs);
    writeFileSync(join(theirs, 'keep.txt'), 'mine');
    assert.throws(() => make(theirs), /did not make/);
    assert.equal(readFileSync(join(theirs, 'keep.txt'), 'utf8'), 'mine');
  });

  test('copies with --copy, for a disk that has no hard links', () => {
    const copies = join(work, 'copies');
    const result = make(copies, { copy: true });
    const copy = join(copies, 'RECEPTION', '01 Getting started.mp4');
    assert.notEqual(statSync(copy).ino, statSync(join(out, 'RECEPTION', '01 Getting started.mp4')).ino);
    assert.equal(readFileSync(copy, 'utf8'), 'video m-shared');
    assert.deepEqual([result.linked, result.copied], [0, 7]);
  });

  test('a title as a Windows file name', () => {
    assert.equal(fileName('Billing / refunds?'), 'Billing refunds');
    assert.equal(fileName('Appointments: book, find'), 'Appointments - book, find');
    assert.equal(fileName('A: "quoted" <b>|c*'), 'A - quoted b c');
    assert.equal(fileName('Ends with a dot. '), 'Ends with a dot');
    assert.equal(fileName('x'.repeat(120)).length, 100);
    assert.equal(fileName('word '.repeat(30)), 'word '.repeat(20).trim(), 'cut between words');
    assert.equal(fileName('???'), 'video');
  });
});

describe("the hospital's own departments", () => {
  const read = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));
  const realDepartments = read('departments.json');
  const realRoles = read('roles.json');
  const realModules = new Map(read('modules.json').map((m) => [m.id, m]));

  test('every department gets its folder, and every video a file name of its own that Windows takes', () => {
    const all = join(work, 'all-videos');
    mkdirSync(all);
    for (const id of realModules.keys()) writeFileSync(join(all, `${id}.mp4`), id);
    const out = join(work, 'all-departments');
    const done = makeDepartmentFolders({
      videos: all,
      out,
      departments: realDepartments,
      roleModules: realRoles,
      modules: realModules,
    });
    assert.equal(done.departments, Object.keys(realDepartments).length);
    assert.deepEqual(done.missing, []);
    for (const [department, roles] of Object.entries(realDepartments)) {
      const { required, optional } = videosForRoles(roles, realRoles, realModules);
      const folder = join(out, fileName(department));
      const here = readdirSync(folder).filter((f) => f.endsWith('.mp4'));
      const there = existsSync(join(folder, 'Optional')) ? readdirSync(join(folder, 'Optional')) : [];
      assert.equal(here.length, required.length, `${department}: required`);
      assert.equal(there.length, optional.length, `${department}: optional`);
      for (const name of [...here, ...there]) assert.doesNotMatch(name, /[\\/:*?"<>|]|[. ]\.mp4$/, name);
    }
  });
});
