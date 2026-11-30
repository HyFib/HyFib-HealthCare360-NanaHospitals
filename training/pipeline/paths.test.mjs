// Tests of paths.mjs on small made-up data, and one on the real curriculum.

import assert from 'node:assert/strict';
import { dirname, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { allVideos, loadCurriculum, matches, pathFor, roleCoverage } from './paths.mjs';

const link = (to) => ({ label: `Label ${to}`, to });
const role = (name, ...tos) => ({
  role: name,
  menu: [{ module: 'm', title: 'M', links: tos.map(link) }],
});
const video = (id, r, covers, extra = {}) => ({
  id,
  role: r,
  wave: 1,
  alsoFor: [],
  covers,
  extended: [],
  made: true,
  title: id,
  ...extra,
});
const ids = (list) => list.map((v) => v.id);

test('matches: exact links and /* covers', () => {
  assert.ok(matches('/a', '/a'));
  assert.ok(!matches('/a', '/a/b'));
  assert.ok(matches('/a/*', '/a/b'));
  assert.ok(!matches('/a/*', '/ab'));
});

test('shared videos are required, 02-find-patient only with a patient list', () => {
  const videos = [video('00-start', '*', []), video('02-find-patient', '*', [])];
  assert.deepEqual(ids(pathFor(role('A', '/x'), videos).required), ['00-start']);
  assert.deepEqual(ids(pathFor(role('B', '/patients'), videos).required), ['00-start', '02-find-patient']);
  assert.deepEqual(ids(pathFor(role('C', '/front-office/visits'), videos).required), ['00-start', '02-find-patient']);
});

test('own role and alsoFor are required, other roles are not', () => {
  const videos = [video('own', 'A', ['/x']), video('also', 'B', [], { alsoFor: ['A'] }), video('other', 'C', [])];
  const { required, offered } = pathFor(role('A', '/x'), videos);
  assert.deepEqual(ids(required), ['also', 'own']);
  assert.deepEqual(ids(offered), []);
});

test('a video of another role that teaches a screen of the menu is offered', () => {
  const videos = [
    video('far', 'B', ['/x']),
    video('wide', 'C', ['/y/*']),
    video('none', 'D', ['/z']),
    video('s', '*', ['/x']),
  ];
  const { required, offered } = pathFor(role('A', '/x', '/y/1'), videos);
  assert.deepEqual(ids(required), ['s']);
  assert.deepEqual(ids(offered), ['far', 'wide']);
});

test('Patient gets only Patient videos and is offered none', () => {
  const videos = [video('p', 'Patient', ['/portal']), video('s', '*', ['/portal']), video('o', 'A', ['/portal'])];
  const { required, offered } = pathFor(role('Patient', '/portal'), videos);
  assert.deepEqual(ids(required), ['p']);
  assert.deepEqual(offered, []);
});

test('order: shared by id, then wave, then id; offered by wave then id', () => {
  const videos = [
    video('b-own', 'A', [], { wave: 2 }),
    video('a-own', 'A', [], { wave: 2 }),
    video('z-own', 'A', [], { wave: 1 }),
    video('01-s', '*', [], { wave: 0 }),
    video('00-s', '*', [], { wave: 0 }),
    video('o2', 'B', ['/x'], { wave: 3 }),
    video('o1b', 'B', ['/x'], { wave: 1 }),
    video('o1a', 'C', ['/x'], { wave: 1 }),
  ];
  const { required, offered } = pathFor(role('A', '/x'), videos);
  assert.deepEqual(ids(required), ['00-s', '01-s', 'z-own', 'a-own', 'b-own']);
  assert.deepEqual(ids(offered), ['o1a', 'o1b', 'o2']);
});

test('extend adds the links to a made video and lists them as extended', () => {
  const boards = [{ id: 'w', role: 'A', wave: 1, covers: ['/x'], title: 'W' }];
  const plan = {
    planned: [
      {
        id: 'p',
        wave: 2,
        role: 'B',
        alsoFor: ['A'],
        title: 'P',
        covers: ['/y'],
      },
    ],
    extend: [{ id: 'w', add: ['/z'] }],
  };
  const [w, p] = allVideos(boards, plan);
  assert.deepEqual(w.covers, ['/x', '/z']);
  assert.deepEqual(w.extended, ['/z']);
  assert.equal(w.made, true);
  assert.deepEqual(w.alsoFor, []);
  assert.equal(p.made, false);
  assert.deepEqual(p.alsoFor, ['A']);
  assert.deepEqual(p.extended, []);
});

test('roleCoverage gives required, offered, waived and none, in menu order', () => {
  const videos = [video('own', 'A', ['/req']), video('far', 'B', ['/off'], { made: false })];
  const r = roleCoverage(role('A', '/req', '/off', '/waive', '/none'), videos, new Set(['/waive']));
  assert.deepEqual(
    r.links.map((l) => [l.to, l.by, l.video, l.made]),
    [
      ['/req', 'required', 'own', true],
      ['/off', 'offered', 'far', false],
      ['/waive', 'waived', null, false],
      ['/none', 'none', null, false],
    ],
  );
  assert.deepEqual([r.required, r.offered, r.waived, r.none], [1, 1, 1, 1]);
  assert.equal(r.links[0].moduleTitle, 'M');
});

test('in the real curriculum every link of every role but Patient is taught, planned or waived', async () => {
  const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
  const { roles, boards, plan } = await loadCurriculum(root);
  const videos = allVideos(boards, plan);
  const waived = new Set((plan.waived ?? []).map((w) => w.to));
  for (const r of roles.filter((x) => x.role !== 'Patient')) {
    const none = roleCoverage(r, videos, waived).links.filter((l) => l.by === 'none');
    assert.deepEqual(
      none.map((l) => l.to),
      [],
      `${r.role} has screens in none of its videos`,
    );
  }
});
