// User names, the new-password rules and each person's modules (lib/accounts.mjs).
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { describe, test } from 'node:test';
import { departmentKey, makeUsernames, nameKey, passwordProblem, videosForRoles } from '../lib/accounts.mjs';

const content = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));

describe('user names', () => {
  test('the letters of the name, a full stop, and the department, in lower case', () => {
    assert.deepEqual(
      makeUsernames([
        { name: 'Kavya', department: 'OP' },
        { name: 'Arulmozhi', department: 'ER' },
        { name: 'Ponnivalli', department: 'RECEPTION' },
      ]),
      ['kavya.op', 'arulmozhi.er', 'ponnivalli.reception'],
    );
  });

  test('two people called Kavya in different departments: kavya.op and kavya.ot', () => {
    assert.deepEqual(
      makeUsernames([
        { name: 'Kavya', department: 'OP' },
        { name: 'Kavya', department: 'OT' },
      ]),
      ['kavya.op', 'kavya.ot'],
    );
  });

  test('a digit when the name is still taken: kavya2.op, kavya3.op', () => {
    assert.deepEqual(
      makeUsernames([
        { name: 'Kavya', department: 'OP' },
        { name: 'KAVYA', department: 'op' },
        { name: 'Kavya.', department: 'OP' },
      ]),
      ['kavya.op', 'kavya2.op', 'kavya3.op'],
    );
    assert.deepEqual(makeUsernames([{ name: 'Training', department: 'ADMIN' }], ['training.admin']), [
      'training2.admin',
    ]);
  });

  test('initials are left out wherever they stand, and the given names are joined', () => {
    assert.equal(nameKey('K. Arulmozhi'), 'arulmozhi');
    assert.equal(nameKey('ARULMOZHI.K'), 'arulmozhi');
    assert.equal(nameKey('Arul Mozhi K'), 'arulmozhi');
    assert.equal(nameKey('S.Ponni Valli'), 'ponnivalli');
    assert.equal(nameKey('M. K. S. Kavya'), 'kavya');
    assert.equal(nameKey("D'Souza Mary"), 'dsouzamary');
    assert.equal(nameKey('Muthulakshmi Ramasubramanian'), 'muthulakshmi', 'joined only while 20 letters or fewer');
    assert.equal(nameKey('Élise'), 'elise');
    assert.equal(nameKey('K S'), 'ks', 'a name of initials only keeps them');
    assert.equal(departmentKey('RECEPTION'), 'reception');
    assert.equal(departmentKey('Lab'), 'lab');
  });

  test('a name with no letters a to z is refused', () => {
    assert.throws(() => makeUsernames([{ name: 'ரஞ்சனி', department: 'OP' }]), /no letters a to z/);
  });
});

describe('a new password', () => {
  test('has at least 10 characters', () => {
    assert.match(passwordProblem('short1234', 'ABCD-EFGH-JKLM', 'kavya.op'), /at least 10/);
    assert.equal(passwordProblem('long enough 1', 'ABCD-EFGH-JKLM', 'kavya.op'), null);
    assert.equal(
      passwordProblem('நான்கு சொற்கள் உள்ள', 'ABCD-EFGH-JKLM', 'kavya.op'),
      null,
      'Tamil letters count once each',
    );
  });

  test('is not the temporary password it replaces', () => {
    assert.match(passwordProblem('ABCD-EFGH-JKLM', 'ABCD-EFGH-JKLM', 'kavya.op'), /not be the same/);
  });

  test('does not contain the user name or the name in it, in any case', () => {
    assert.match(passwordProblem('my kavya.op pass', 'x', 'kavya.op'), /user name/);
    assert.match(passwordProblem('KAVYA-2026-ok', 'x', 'kavya.op'), /user name/);
    assert.equal(passwordProblem('my op password 1', 'x', 'kavya.op'), null);
  });
});

describe('each person’s videos', () => {
  const roleModules = content('roles.json');
  const modules = new Map(content('modules.json').map((m) => [m.id, m]));
  const departments = content('departments.json');
  const forDepartment = (d) => videosForRoles(departments[d], roleModules, modules).required;

  test('the shared videos first, 02-find-patient only with a patient list, then the role’s own', () => {
    assert.deepEqual(forDepartment('OP'), ['00-getting-started', '01-everyday-tools', '02-find-patient', 'w5-nurse']);
    assert.deepEqual(forDepartment('LAB'), [
      '00-getting-started',
      '01-everyday-tools',
      '02-find-patient',
      'w4-lab-technician',
    ]);
    assert.deepEqual(forDepartment('HR'), ['00-getting-started', '01-everyday-tools', 'w6-hr-manager']);
    assert.deepEqual(forDepartment('ACCOUNTS'), [
      '00-getting-started',
      '01-everyday-tools',
      '02-find-patient',
      'w2-accountant',
    ]);
  });

  test('a department with two roles has both role videos once, in wave order, the shared ones once', () => {
    assert.deepEqual(forDepartment('OT'), [
      '00-getting-started',
      '01-everyday-tools',
      '02-find-patient',
      'w5-ot-coordinator',
      'w5-nurse',
    ]);
  });

  test('no roles, no modules (the training administrator)', () => {
    assert.deepEqual(videosForRoles([], roleModules, modules), { required: [], optional: [] });
    assert.deepEqual(videosForRoles(['NoSuchRole'], roleModules, modules), { required: [], optional: [] });
  });

  test('every department gets optional videos that are known, never required, and in order', () => {
    for (const [department, roles] of Object.entries(departments)) {
      const { required, optional } = videosForRoles(roles, roleModules, modules);
      assert.ok(
        optional.every((id) => modules.has(id) && !required.includes(id)),
        department,
      );
      assert.equal(new Set(optional).size, optional.length, department);
    }
  });
});

describe('required and optional videos of several roles', () => {
  const modules = new Map(
    [
      ['s1', '*', 0],
      ['a1', 'A', 1],
      ['a2', 'A', 3],
      ['b1', 'B', 2],
      ['b2', 'B', 4],
      ['c1', 'C', 1],
    ].map(([id, role, wave]) => [id, { id, role, wave }]),
  );
  const roleVideos = {
    A: { required: ['s1', 'a1', 'a2'], optional: ['b1', 'c1', 'gone'] },
    B: { required: ['s1', 'b1', 'b2'], optional: ['a2', 'c1'] },
    C: { required: ['s1', 'c1'], optional: [] },
  };

  test('the required lists are joined, shared first and then by wave, the order of the roles breaking ties', () => {
    assert.deepEqual(videosForRoles(['A', 'B'], roleVideos, modules).required, ['s1', 'a1', 'b1', 'a2', 'b2']);
    assert.deepEqual(videosForRoles(['B', 'C'], roleVideos, modules).required, ['s1', 'c1', 'b1', 'b2']);
    // a1 and c1 are both wave 1: the person's first role goes first.
    assert.deepEqual(videosForRoles(['A', 'C'], roleVideos, modules).required, ['s1', 'a1', 'c1', 'a2']);
    assert.deepEqual(videosForRoles(['C', 'A'], roleVideos, modules).required, ['s1', 'c1', 'a1', 'a2']);
  });

  test('an optional video that one of the roles requires is required, and is not optional', () => {
    // b1 is optional for A and required for B; a2 is optional for B and required for A.
    assert.deepEqual(videosForRoles(['A', 'B'], roleVideos, modules), {
      required: ['s1', 'a1', 'b1', 'a2', 'b2'],
      optional: ['c1'],
    });
    assert.deepEqual(videosForRoles(['A', 'C'], roleVideos, modules), {
      required: ['s1', 'a1', 'c1', 'a2'],
      optional: ['b1'],
    });
  });

  test('a role alone: its optional videos, sorted, without repeats and without unknown ids', () => {
    assert.deepEqual(videosForRoles(['A'], roleVideos, modules).optional, ['c1', 'b1']);
    assert.deepEqual(videosForRoles(['A', 'A'], roleVideos, modules).optional, ['c1', 'b1']);
  });
});
