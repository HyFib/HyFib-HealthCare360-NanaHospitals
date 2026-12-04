// scripts/roster.mjs: reading the hospital's list, the accounts it makes, and where it may write them.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { after, describe, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { verifyPassword } from '../lib/crypto.mjs';
import { videosForRoles } from '../lib/accounts.mjs';
import {
  credentialsCsv,
  insideRepository,
  makeAccounts,
  parseCsv,
  readRoster,
  REPOSITORY,
  usersSql,
} from '../scripts/roster.mjs';

const content = (name) => JSON.parse(readFileSync(new URL(`../content/${name}`, import.meta.url), 'utf8'));
const options = {
  departments: content('departments.json'),
  roleModules: content('roles.json'),
  modules: new Map(content('modules.json').map((m) => [m.id, m])),
  now: 1_800_000_000_000,
};
/** How many videos these roles are required to watch (lib/accounts.mjs decides; tested in accounts.test.mjs). */
const required = (roles) => videosForRoles(roles, options.roleModules, options.modules).required.length;
const ROSTER = fileURLToPath(new URL('../scripts/roster.mjs', import.meta.url));
const work = mkdtempSync(join(tmpdir(), 'hc360-roster-'));
after(() => rmSync(work, { recursive: true, force: true }));

describe('reading the roster', () => {
  test('CSV with quotes, commas and line breaks inside them, a byte-order mark, CRLF and blank lines', () => {
    assert.deepEqual(parseCsv('\uFEFFa,b\r\n"x, y","say ""hi"""\r\n\r\n"two\nlines",z\n'), [
      ['a', 'b'],
      ['x, y', 'say "hi"'],
      ['two\nlines', 'z'],
    ]);
  });

  test('takes name and department, accepts list, sno and date, and keeps employee_id and mobile', () => {
    const people = readRoster(
      'S.No,Name,Department,Date,List,Employee ID,Mobile\n1,Kavya,op,2026-11-20,A,E101,90000 01234\n2, K.  Arulmozhi ,Er ,,A,,\n',
    );
    assert.deepEqual(people, [
      { row: 2, name: 'Kavya', department: 'OP', employee_id: 'E101', mobile: '90000 01234' },
      { row: 3, name: 'K. Arulmozhi', department: 'ER', employee_id: '', mobile: '' },
    ]);
  });

  test('refuses a list without the columns, or a row without a name or department', () => {
    assert.throws(() => readRoster('sno,fullname_x\n1,Kavya\n'), /no "name" column.*no "department" column/);
    assert.throws(() => readRoster('name,department\nKavya,\n,OP\n'), /row 2: no department\nrow 3: no name/);
  });
});

describe('the accounts', () => {
  test('roles from the department, HR may read the report and manage accounts, the administrator all three', async () => {
    const people = readRoster('name,department\nKavya,OP\nKavya,OT\nK. Arulmozhi,HR\nMeena,LAB\n');
    const accounts = await makeAccounts(people, options);
    assert.deepEqual(
      accounts.map((a) => [a.username, a.roles.join('+'), a.is_admin, a.can_report, a.can_manage, a.modules.length]),
      [
        ['kavya.op', 'Nurse', 0, 0, 0, required(['Nurse'])],
        ['kavya.ot', 'OtCoordinator+Nurse', 0, 0, 0, required(['OtCoordinator', 'Nurse'])],
        ['arulmozhi.hr', 'HrManager', 0, 1, 1, required(['HrManager'])],
        ['meena.lab', 'LabTechnician', 0, 0, 0, required(['LabTechnician'])],
        ['training.admin', '', 1, 1, 1, 0],
      ],
    );
    for (const a of accounts) {
      assert.match(a.password, /^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/);
      assert.equal(
        await verifyPassword(a.password, a.password_hash),
        true,
        `${a.username}: the Worker accepts the hash`,
      );
    }
    assert.equal(new Set(accounts.map((a) => a.password)).size, accounts.length);
  });

  test('a department not in departments.json stops it, naming the department and its rows', async () => {
    const people = readRoster('name,department\nKavya,OP\nMuthu,LAUNDRY\nKavi,laundry\nArun,GARDEN\n');
    await assert.rejects(makeAccounts(people, options), /LAUNDRY \(rows 3, 4\); GARDEN \(rows 5\)/);
  });

  test('--no-admin leaves the administrator out (for staff added later)', async () => {
    const accounts = await makeAccounts(readRoster('name,department\nKavya,OP\n'), { ...options, admin: false });
    assert.deepEqual(
      accounts.map((a) => a.username),
      ['kavya.op'],
    );
  });

  test('users.sql: one INSERT each, quotes doubled, must_change set; credentials.csv: what HR hands out', async () => {
    const accounts = await makeAccounts(readRoster("name,department\nMary D'Souza,OP\n"), options);
    const sql = usersSql(accounts, 'roster.csv');
    assert.match(
      sql,
      /VALUES \('marydsouza\.op', 'Mary D''Souza', 'OP', '\["Nurse"\]', 0, 0, 0, 'pbkdf2\$100000\$[^']+', 1, 1800604800000, 0, NULL, 1, 1800000000000\);/,
    );
    assert.equal(sql.match(/^INSERT INTO users /gm).length, 2);
    const csv = credentialsCsv(accounts, options.modules);
    const [header, first] = csv.split('\r\n');
    assert.equal(header, 'name,department,username,temporary_password,roles,modules,report_access');
    assert.ok(
      first.startsWith(`Mary D'Souza,OP,marydsouza.op,${accounts[0].password},Nurse,"Getting started with HC360; `),
    );
    assert.match(
      sql,
      /VALUES \('training\.admin', 'Training administrator', 'ADMIN', '\[\]', 1, 1, 1, '[^']+', 1, NULL, /,
    );
  });

  test('a temporary password works for 7 days, but the administrator’s and HR’s do not expire', async () => {
    const accounts = await makeAccounts(readRoster('name,department\nKavya,OP\nK. Arulmozhi,HR\n'), options);
    assert.deepEqual(
      accounts.map((a) => [a.username, a.password_expires_at]),
      [
        ['kavya.op', 1800000000000 + 7 * 24 * 3600 * 1000],
        ['arulmozhi.hr', null],
        ['training.admin', null],
      ],
    );
  });

  test('credentials.csv says what each account may do besides learn', async () => {
    const people = readRoster('name,department\nKavya,OP\nK. Arulmozhi,HR\n');
    const accounts = await makeAccounts(people, options);
    const rows = credentialsCsv(accounts, options.modules).trim().split('\r\n').slice(1);
    assert.deepEqual(
      rows.map((r) => r.split(',').pop()),
      ['', 'Report + staff accounts', 'Admin + report + staff accounts'],
    );
  });
});

describe('where it writes', () => {
  test('never inside the repository', () => {
    assert.equal(insideRepository(REPOSITORY), true);
    assert.equal(insideRepository(join(REPOSITORY, 'src/web/training/out')), true);
    assert.equal(insideRepository(join(REPOSITORY, 'no/such/folder/yet')), true);
    assert.equal(insideRepository(work), false);
  });

  test('run as a script: refuses a folder in the repository, writes both files outside it, never overwrites', () => {
    const roster = join(work, 'roster.csv');
    writeFileSync(roster, 'sno,name,department,date,list\n1,Kavya,OP,,\n2,Kavya,OT,,\n');
    const inside = spawnSync(process.execPath, [ROSTER, roster, join(REPOSITORY, 'src/web/training/accounts')], {
      encoding: 'utf8',
    });
    assert.equal(inside.status, 2);
    assert.match(inside.stderr, /inside the repository/);

    const out = join(work, 'out');
    execFileSync(process.execPath, [ROSTER, roster, out], { encoding: 'utf8' });
    const credentials = readFileSync(join(out, 'credentials.csv'), 'utf8');
    assert.match(credentials, /^Kavya,OP,kavya\.op,/m);
    assert.match(credentials, /^Kavya,OT,kavya\.ot,/m);
    assert.match(credentials, /^Training administrator,ADMIN,training\.admin,/m);
    assert.equal(readFileSync(join(out, 'users.sql'), 'utf8').match(/^INSERT INTO users /gm).length, 3);

    const again = spawnSync(process.execPath, [ROSTER, roster, out], { encoding: 'utf8' });
    assert.equal(again.status, 2);
    assert.match(again.stderr, /already exists/);

    const unknown = join(work, 'unknown.csv');
    writeFileSync(unknown, 'name,department\nMuthu,LAUNDRY\n');
    const refused = spawnSync(process.execPath, [ROSTER, unknown, join(work, 'out2')], { encoding: 'utf8' });
    assert.equal(refused.status, 1);
    assert.match(refused.stderr, /LAUNDRY/);
  });
});
