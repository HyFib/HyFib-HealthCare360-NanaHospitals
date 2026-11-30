// lib/staff.mjs and lib/csv.mjs: a name, a department and roles, a pasted list, and who may change whose account.
import assert from 'node:assert/strict';
import { describe, test } from 'node:test';
import { parseCsvRows } from '../lib/csv.mjs';
import { cleanName, mayManage, MAX_PEOPLE, parsePeople, resolveRoles } from '../lib/staff.mjs';

const departments = {
  OP: ['Nurse'],
  OT: ['OtCoordinator', 'Nurse'],
  LAB: ['LabTechnician'],
  'BLOOD BANK': ['BloodBankOfficer'],
};
const roleLabels = {
  Nurse: 'Nurse',
  OtCoordinator: 'OT coordinator',
  LabTechnician: 'Lab technician',
  BloodBankOfficer: 'Blood bank officer',
  Pharmacist: 'Pharmacist',
  Dietitian: 'Dietitian',
  Accountant: 'Accountant',
  Patient: 'Patient',
};

describe('a name', () => {
  test('is trimmed and its runs of spaces become one', () => {
    assert.deepEqual(cleanName('  K.   Arulmozhi '), { name: 'K. Arulmozhi' });
    assert.deepEqual(cleanName('Ponni\tValli\n'), { name: 'Ponni Valli' });
    assert.deepEqual(cleanName('Meena'), { name: 'Meena' });
  });

  test('is 2 to 80 characters', () => {
    assert.match(cleanName('').problem, /Write the person/);
    assert.match(cleanName('   ').problem, /Write the person/);
    assert.match(cleanName(undefined).problem, /Write the person/);
    assert.match(cleanName(42).problem, /Write the person/);
    assert.match(cleanName('K').problem, /at least 2/);
    assert.deepEqual(cleanName('Ko'), { name: 'Ko' });
    assert.deepEqual(cleanName('A'.repeat(80)), { name: 'A'.repeat(80) });
    assert.match(cleanName('A'.repeat(81)).problem, /at most 80/);
  });

  test('needs letters a to z to make a user name from', () => {
    assert.match(cleanName('ரஞ்சனி').problem, /English letters/);
    assert.match(cleanName('12 34').problem, /English letters/);
    assert.deepEqual(cleanName('Élise'), { name: 'Élise' });
  });
});

describe('a department and its roles', () => {
  const resolve = (department, roles) => resolveRoles(department, roles, departments, roleLabels);

  test('the department is compared in capitals, trimmed and with one space between words', () => {
    assert.deepEqual(resolve(' op ', undefined), { department: 'OP', roles: ['Nurse'] });
    assert.deepEqual(resolve('blood   bank', ''), { department: 'BLOOD BANK', roles: ['BloodBankOfficer'] });
  });

  test('an unknown department is named, and the allowed ones are listed', () => {
    const { problem } = resolve('Laundry', undefined);
    assert.match(problem, /"LAUNDRY"/);
    assert.match(problem, /OP, OT, LAB, BLOOD BANK/);
    assert.match(resolve('', undefined).problem, /Choose a department: OP, OT/);
    assert.match(resolve(undefined, undefined).problem, /Choose a department/);
    assert.match(resolve('constructor', undefined).problem, /not a department/);
  });

  test('no roles, an empty list or only separators give the default roles of the department', () => {
    for (const roles of [undefined, null, '', '  ', [], ' ; ', ['', ' ']]) {
      assert.deepEqual(
        resolve('OT', roles),
        { department: 'OT', roles: ['OtCoordinator', 'Nurse'] },
        JSON.stringify(roles),
      );
    }
  });

  test('the default roles are a copy', () => {
    const { roles } = resolve('OP', undefined);
    roles.push('Pharmacist');
    assert.deepEqual(departments.OP, ['Nurse']);
  });

  test('roles by id or by label, without case or spaces, in an array or in text split on ; + /', () => {
    assert.deepEqual(resolve('OP', ['LabTechnician']).roles, ['LabTechnician']);
    assert.deepEqual(resolve('OP', ['lab technician', ' NURSE ']).roles, ['LabTechnician', 'Nurse']);
    assert.deepEqual(resolve('OP', 'Lab technician; Nurse').roles, ['LabTechnician', 'Nurse']);
    assert.deepEqual(resolve('OP', 'ot coordinator + nurse').roles, ['OtCoordinator', 'Nurse']);
    assert.deepEqual(resolve('OP', 'pharmacist/dietitian').roles, ['Pharmacist', 'Dietitian']);
    assert.deepEqual(resolve('OP', 'OTCoordinator').roles, ['OtCoordinator']);
    assert.deepEqual(
      resolve('LAB', 'Nurse'),
      { department: 'LAB', roles: ['Nurse'] },
      'any known role for any department',
    );
  });

  test('an unknown role is named, with the roles there are (without Patient)', () => {
    const { problem } = resolve('OP', 'Nurse; Wizard');
    assert.match(problem, /"Wizard" is not a role/);
    assert.match(problem, /Lab technician/);
    assert.doesNotMatch(problem, /Patient/);
    assert.match(resolve('OP', [3]).problem, /as text/);
    assert.match(resolve('OP', { a: 1 }).problem, /as a list/);
  });

  test('Patient is not a staff role, by id or by label', () => {
    assert.equal(resolve('OP', 'Patient').problem, 'Patient is not a staff role.');
    assert.equal(resolve('OP', ['Nurse', 'patient']).problem, 'Patient is not a staff role.');
    assert.equal(
      resolveRoles('OP', 'Patient', departments, { Nurse: 'Nurse' }).problem,
      'Patient is not a staff role.',
    );
  });

  test('at most 4 roles, and no repeats', () => {
    assert.equal(resolve('OP', 'Nurse; Pharmacist; Dietitian; Accountant').roles.length, 4);
    assert.match(resolve('OP', 'Nurse; Pharmacist; Dietitian; Accountant; Lab technician').problem, /at most 4/);
    assert.match(resolve('OP', 'Nurse; nurse').problem, /"Nurse" is written twice/);
    assert.match(resolve('OP', ['LabTechnician', 'Lab technician']).problem, /twice/);
  });
});

describe('a pasted list or a CSV file', () => {
  test('without a header: name, department and roles, in that order', () => {
    const { people, problems } = parsePeople('Kavya,OP\nArulmozhi,OT,Nurse\n');
    assert.deepEqual(problems, []);
    assert.deepEqual(people, [
      { line: 1, name: 'Kavya', department: 'OP', roles: '' },
      { line: 2, name: 'Arulmozhi', department: 'OT', roles: 'Nurse' },
    ]);
  });

  test('tab separated, as pasted from a spreadsheet, with commas inside a cell', () => {
    const { people } = parsePeople('Meena, S\tLAB\tLab technician; Nurse\nPonni Valli\tOP\t\n');
    assert.deepEqual(people, [
      { line: 1, name: 'Meena, S', department: 'LAB', roles: 'Lab technician; Nurse' },
      { line: 2, name: 'Ponni Valli', department: 'OP', roles: '' },
    ]);
  });

  test('a header names the columns in any order and any case; other columns are ignored', () => {
    const { people, problems } = parsePeople('S.No,DEPARTMENT,Employee ID,Name\n1,op,E101,Kavya\n2,Lab,,Meena\n');
    assert.deepEqual(problems, []);
    assert.deepEqual(people, [
      { line: 2, name: 'Kavya', department: 'op', roles: '' },
      { line: 3, name: 'Meena', department: 'Lab', roles: '' },
    ]);
    const roles = parsePeople('name,roles,department\nKavya,"Nurse; Lab technician",OP\n').people;
    assert.deepEqual(roles, [{ line: 2, name: 'Kavya', department: 'OP', roles: 'Nurse; Lab technician' }]);
  });

  test('quoted cells, a byte-order mark, CRLF, and blank lines skipped (the line numbers stay true)', () => {
    const { people } = parsePeople('\uFEFFname,department\r\n\r\n"Kavya, K.",OP\r\n\r\n"Meena",LAB\r\n');
    assert.deepEqual(
      people.map((p) => [p.line, p.name, p.department]),
      [
        [3, 'Kavya, K.', 'OP'],
        [5, 'Meena', 'LAB'],
      ],
    );
    assert.deepEqual(
      parseCsvRows('a,"x\ny"\nb,c\n').map((r) => r.line),
      [1, 3],
    );
  });

  test('a header without both name and department is a problem', () => {
    const { people, problems } = parsePeople('name,roles\nKavya,Nurse\n');
    assert.equal(problems.length, 1);
    assert.equal(problems[0].line, 1);
    assert.match(problems[0].message, /name and department/);
    assert.equal(people.length, 1);
  });

  test('nothing, or only blank lines, is no people', () => {
    assert.deepEqual(parsePeople(''), { people: [], problems: [] });
    assert.deepEqual(parsePeople(' \n\t\n'), { people: [], problems: [] });
    assert.deepEqual(parsePeople(undefined), { people: [], problems: [] });
  });

  test('more than 100 people is a problem, at the first one over', () => {
    const rows = (n) => Array.from({ length: n }, (_, i) => `Person${i},OP`).join('\n');
    assert.deepEqual(parsePeople(rows(MAX_PEOPLE)).problems, []);
    const { people, problems } = parsePeople(rows(MAX_PEOPLE + 1));
    assert.equal(people.length, 101);
    assert.deepEqual(problems, [{ line: 101, message: 'Add at most 100 people at a time.' }]);
  });
});

describe('who may change whose account', () => {
  const who = {
    admin: { isAdmin: true, canReport: true, canManage: true },
    hr: { isAdmin: false, canReport: true, canManage: true },
    manager: { isAdmin: false, canReport: false, canManage: true },
    reporter: { isAdmin: false, canReport: true, canManage: false },
    learner: { isAdmin: false, canReport: false, canManage: false },
  };
  // Rows: the actor; columns: the target.
  const table = {
    admin: { admin: false, hr: true, manager: true, reporter: true, learner: true },
    hr: { admin: false, hr: false, manager: false, reporter: false, learner: true },
    manager: { admin: false, hr: false, manager: false, reporter: false, learner: true },
    reporter: { admin: false, hr: false, manager: false, reporter: false, learner: false },
    learner: { admin: false, hr: false, manager: false, reporter: false, learner: false },
  };

  for (const [actor, row] of Object.entries(table)) {
    for (const [target, allowed] of Object.entries(row)) {
      test(`${actor} ${allowed ? 'may' : 'may not'} change a ${target}`, () => {
        assert.equal(mayManage(who[actor], who[target]), allowed);
      });
    }
  }

  test('the administrator may not change themself (Change password is for that)', () => {
    assert.equal(mayManage(who.admin, { ...who.admin }), false);
  });

  test('a manager may change another learner and not themself, who has the right', () => {
    assert.equal(mayManage(who.hr, who.learner), true);
    assert.equal(mayManage(who.hr, who.hr), false);
  });
});
