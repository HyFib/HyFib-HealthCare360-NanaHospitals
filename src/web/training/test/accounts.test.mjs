// User names, the new-password rules and each person's modules (lib/accounts.mjs).
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { describe, test } from 'node:test';
import { departmentKey, makeUsernames, modulesForRoles, nameKey, passwordProblem } from '../lib/accounts.mjs';

const content = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));

describe('user names', () => {
  test('the letters of the name, a full stop, and the department, in lower case', () => {
    assert.deepEqual(
      makeUsernames([
        { name: 'Ranjani', department: 'OP' },
        { name: 'Tamilselvan', department: 'ER' },
        { name: 'Jeyabharathi', department: 'RECEPTION' },
      ]),
      ['ranjani.op', 'tamilselvan.er', 'jeyabharathi.reception'],
    );
  });

  test('two people called Ranjani in different departments: ranjani.op and ranjani.ot', () => {
    assert.deepEqual(
      makeUsernames([
        { name: 'Ranjani', department: 'OP' },
        { name: 'Ranjani', department: 'OT' },
      ]),
      ['ranjani.op', 'ranjani.ot'],
    );
  });

  test('a digit when the name is still taken: ranjani2.op, ranjani3.op', () => {
    assert.deepEqual(
      makeUsernames([
        { name: 'Ranjani', department: 'OP' },
        { name: 'RANJANI', department: 'op' },
        { name: 'Ranjani.', department: 'OP' },
      ]),
      ['ranjani.op', 'ranjani2.op', 'ranjani3.op'],
    );
    assert.deepEqual(makeUsernames([{ name: 'Training', department: 'ADMIN' }], ['training.admin']), [
      'training2.admin',
    ]);
  });

  test('initials are left out wherever they stand, and the given names are joined', () => {
    assert.equal(nameKey('K. Tamilselvan'), 'tamilselvan');
    assert.equal(nameKey('TAMILSELVAN.K'), 'tamilselvan');
    assert.equal(nameKey('Tamil Selvan K'), 'tamilselvan');
    assert.equal(nameKey('S.Jeya Bharathi'), 'jeyabharathi');
    assert.equal(nameKey('M. K. S. Ranjani'), 'ranjani');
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
    assert.match(passwordProblem('short1234', 'ABCD-EFGH-JKLM', 'ranjani.op'), /at least 10/);
    assert.equal(passwordProblem('long enough 1', 'ABCD-EFGH-JKLM', 'ranjani.op'), null);
    assert.equal(
      passwordProblem('நான்கு சொற்கள் உள்ள', 'ABCD-EFGH-JKLM', 'ranjani.op'),
      null,
      'Tamil letters count once each',
    );
  });

  test('is not the temporary password it replaces', () => {
    assert.match(passwordProblem('ABCD-EFGH-JKLM', 'ABCD-EFGH-JKLM', 'ranjani.op'), /not be the same/);
  });

  test('does not contain the user name or the name in it, in any case', () => {
    assert.match(passwordProblem('my ranjani.op pass', 'x', 'ranjani.op'), /user name/);
    assert.match(passwordProblem('RANJANI-2026-ok', 'x', 'ranjani.op'), /user name/);
    assert.equal(passwordProblem('my op password 1', 'x', 'ranjani.op'), null);
  });
});

describe('each person’s modules', () => {
  const roleModules = content('roles.json');
  const modules = new Map(content('modules.json').map((m) => [m.id, m]));
  const departments = content('departments.json');
  const forDepartment = (d) => modulesForRoles(departments[d], roleModules, modules);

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
    assert.deepEqual(modulesForRoles([], roleModules, modules), []);
    assert.deepEqual(modulesForRoles(['NoSuchRole'], roleModules, modules), []);
  });
});
