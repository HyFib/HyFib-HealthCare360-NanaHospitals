// Makes the training portal's accounts from the hospital's staff list (src/web/training/README.md).
//
//   node src/web/training/scripts/roster.mjs <roster.csv> <out-dir> [--no-admin]
//
// roster.csv has a header row. It needs the columns name and department; list, sno and date may be there too and are
// not used; employee_id and mobile, when there, are copied into credentials.csv to help HR hand out the passwords.
//
// For each person: a user name (lib/accounts.mjs: "kavya.op", "arulmozhi.er"), a temporary password of 12
// characters (XXXX-XXXX-XXXX, from crypto.randomBytes) and the HC360 roles of their department
// (content/departments.json; a department not there stops the script and is named). HR staff may read the report and
// look after staff accounts. Also the training administrator, training.admin, who may do both and give those rights to
// others, and has no modules (--no-admin leaves it out: for a list of new staff added later).
//
// Writes into <out-dir>, which must be outside the repository (the files name people and hold passwords):
//   users.sql        the accounts, for: wrangler d1 execute hc360-training --remote --file <out-dir>/users.sql
//   credentials.csv  name, department, user name, temporary password, roles, modules and report access of each person,
//                    for HR

import { pbkdf2, randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, realpathSync, writeFileSync } from 'node:fs';
import { basename, dirname, isAbsolute, join, relative, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { ADMIN_USERNAME, makeUsernames, modulesForRoles } from '../lib/accounts.mjs';
import { normalizePassword, PBKDF2_ITERATIONS, SALT_BYTES, temporaryPassword } from '../lib/crypto.mjs';

const HERE = dirname(fileURLToPath(import.meta.url));
export const REPOSITORY = resolve(HERE, '../../../..');
const CONTENT = resolve(HERE, '../content');

/** A password hash as the Worker stores and checks it (lib/crypto.mjs), made with node:crypto. */
export async function hashWithNode(password, salt = randomBytes(SALT_BYTES)) {
  const hash = await promisify(pbkdf2)(normalizePassword(password), salt, PBKDF2_ITERATIONS, 32, 'sha256');
  return `pbkdf2$${PBKDF2_ITERATIONS}$${salt.toString('base64')}$${hash.toString('base64')}`;
}

/** The rows of a CSV file (RFC 4180: quoted fields may hold commas, quotes as "" and line breaks). */
export function parseCsv(text) {
  const rows = [];
  let row = [];
  let field = '';
  let quoted = false;
  const input = text.replace(/^\uFEFF/, '');
  for (let i = 0; i < input.length; i++) {
    const c = input[i];
    if (quoted) {
      if (c === '"' && input[i + 1] === '"') {
        field += '"';
        i++;
      } else if (c === '"') quoted = false;
      else field += c;
    } else if (c === '"') quoted = true;
    else if (c === ',') {
      row.push(field);
      field = '';
    } else if (c === '\n' || c === '\r') {
      if (c === '\r' && input[i + 1] === '\n') i++;
      row.push(field);
      rows.push(row);
      row = [];
      field = '';
    } else field += c;
  }
  if (field !== '' || row.length) {
    row.push(field);
    rows.push(row);
  }
  return rows.filter((r) => r.some((v) => v.trim() !== ''));
}

const COLUMNS = {
  name: ['name', 'staffname', 'fullname'],
  department: ['department', 'dept'],
  employee_id: ['employeeid', 'empid', 'employeeno', 'empno'],
  mobile: ['mobile', 'mobileno', 'mobilenumber', 'phone'],
  ignored: ['list', 'sno', 'slno', 'serialno', 'date'],
};

/**
 * The people of a roster: [{ row, name, department, employee_id, mobile }], with the department in capitals. Throws
 * with every problem found (missing columns or values).
 */
export function readRoster(text) {
  const [header, ...rows] = parseCsv(text);
  if (!header) throw new Error('the roster is empty');
  const keys = header.map((h) => h.toLowerCase().replace(/[^a-z0-9]/g, ''));
  const at = (column) => keys.findIndex((k) => COLUMNS[column].includes(k));
  const index = Object.fromEntries(['name', 'department', 'employee_id', 'mobile'].map((c) => [c, at(c)]));
  const problems = [];
  if (index.name < 0) problems.push('the header has no "name" column');
  if (index.department < 0) problems.push('the header has no "department" column');
  if (problems.length) throw new Error(problems.join('; '));
  const known = new Set(Object.values(COLUMNS).flat());
  const unknown = header.filter((_, i) => !known.has(keys[i]));
  if (unknown.length) console.warn(`Columns not used: ${unknown.join(', ')}`);
  // Control characters become spaces, runs of space one space.
  const clean = (v) =>
    Array.from(v ?? '', (c) => (c.charCodeAt(0) < 32 || c.charCodeAt(0) === 127 ? ' ' : c))
      .join('')
      .replace(/\s+/g, ' ')
      .trim();
  const people = rows.map((r, i) => ({
    row: i + 2,
    name: clean(r[index.name]),
    department: clean(r[index.department]).toUpperCase(),
    employee_id: index.employee_id >= 0 ? clean(r[index.employee_id]) : '',
    mobile: index.mobile >= 0 ? clean(r[index.mobile]) : '',
  }));
  for (const p of people) {
    if (!p.name) problems.push(`row ${p.row}: no name`);
    if (!p.department) problems.push(`row ${p.row}: no department`);
  }
  if (problems.length) throw new Error(problems.join('\n'));
  return people;
}

/** Whether a path is the repository or inside it (following symbolic links, for the part of the path that exists). */
export function insideRepository(path, repository = REPOSITORY) {
  let existing = resolve(path);
  const rest = [];
  while (!existsSync(existing)) {
    rest.unshift(basename(existing));
    existing = dirname(existing);
  }
  const real = join(realpathSync(existing), ...rest);
  const rel = relative(realpathSync(repository), real);
  return rel === '' || (!rel.startsWith('..') && !isAbsolute(rel));
}

const sql = (value) =>
  value == null ? 'NULL' : typeof value === 'number' ? String(value) : `'${String(value).replace(/'/g, "''")}'`;

function csvCell(value) {
  let s = value == null ? '' : String(value);
  if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`;
  return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}

/**
 * The accounts for a roster: each person, then the administrator (unless `admin` is false). Throws, naming them, when
 * a department is not in departments.
 */
export async function makeAccounts(people, { departments, roleModules, modules, admin = true, now = Date.now() }) {
  const unknown = [...new Set(people.filter((p) => !departments[p.department]).map((p) => p.department))];
  if (unknown.length) {
    const rows = (d) => people.filter((p) => p.department === d).map((p) => p.row);
    throw new Error(
      `departments not in content/departments.json: ${unknown.map((d) => `${d} (rows ${rows(d).join(', ')})`).join('; ')}. ` +
        `Known: ${Object.keys(departments).join(', ')}`,
    );
  }
  const usernames = makeUsernames(people, admin ? [ADMIN_USERNAME] : []);
  const accounts = people.map((p, i) => ({
    ...p,
    username: usernames[i],
    roles: departments[p.department],
    is_admin: 0,
    can_report: p.department === 'HR' ? 1 : 0,
    can_manage: p.department === 'HR' ? 1 : 0,
  }));
  if (admin) {
    accounts.push({
      name: 'Training administrator',
      department: 'ADMIN',
      username: ADMIN_USERNAME,
      roles: [],
      is_admin: 1,
      can_report: 1,
      can_manage: 1,
    });
  }
  for (const a of accounts) {
    a.password = temporaryPassword(randomBytes(12));
    a.modules = modulesForRoles(a.roles, roleModules, modules);
    a.created_at = now;
  }
  await Promise.all(
    accounts.map(async (a) => {
      a.password_hash = await hashWithNode(a.password);
    }),
  );
  return accounts;
}

export function usersSql(accounts, source) {
  const lines = [
    `-- HC360 training accounts: ${accounts.length}, made by src/web/training/scripts/roster.mjs from ${source}.`,
    '-- Load into D1 with: wrangler d1 execute hc360-training --remote --file users.sql',
    '-- Each password is temporary (must_change = 1): the person chooses their own at their first sign-in.',
  ];
  for (const a of accounts) {
    const values = [
      a.username,
      a.name,
      a.department,
      JSON.stringify(a.roles),
      a.is_admin,
      a.can_report,
      a.can_manage,
      a.password_hash,
      1,
      0,
      null,
      1,
      a.created_at,
    ];
    lines.push(
      `INSERT INTO users (username, name, department, roles, is_admin, can_report, can_manage, password_hash, must_change, failed_count, locked_until, active, created_at) VALUES (${values.map(sql).join(', ')});`,
    );
  }
  return `${lines.join('\n')}\n`;
}

/** What an account may do besides learn, in words for HR: "Report + staff accounts", or nothing. */
export function reportAccess(account) {
  if (account.is_admin) return 'Admin + report + staff accounts';
  if (account.can_report && account.can_manage) return 'Report + staff accounts';
  if (account.can_report) return 'Report';
  return account.can_manage ? 'Staff accounts' : '';
}

export function credentialsCsv(accounts, modules, { extra = [] } = {}) {
  const header = [
    'name',
    'department',
    'username',
    'temporary_password',
    'roles',
    'modules',
    'report_access',
    ...extra,
  ];
  const rows = accounts.map((a) => [
    a.name,
    a.department,
    a.username,
    a.password,
    a.roles.join(' + '),
    a.modules.map((id) => modules.get(id).title).join('; '),
    reportAccess(a),
    ...extra.map((column) => a[column] ?? ''),
  ]);
  return `${[header, ...rows].map((r) => r.map(csvCell).join(',')).join('\r\n')}\r\n`;
}

async function main(argv) {
  const args = argv.filter((a) => !a.startsWith('--'));
  const admin = !argv.includes('--no-admin');
  if (args.length !== 2) {
    console.error('Usage: node src/web/training/scripts/roster.mjs <roster.csv> <out-dir> [--no-admin]');
    return 2;
  }
  const [rosterFile, outDir] = args;
  if (insideRepository(outDir)) {
    console.error(`${resolve(outDir)} is inside the repository. Choose a folder outside it: the files hold passwords.`);
    return 2;
  }
  const usersFile = join(outDir, 'users.sql');
  const credentialsFile = join(outDir, 'credentials.csv');
  for (const file of [usersFile, credentialsFile]) {
    if (existsSync(file)) {
      console.error(`${file} already exists. Use an empty folder, so that no password list is overwritten.`);
      return 2;
    }
  }
  const departments = JSON.parse(readFileSync(join(CONTENT, 'departments.json'), 'utf8'));
  const roleModules = JSON.parse(readFileSync(join(CONTENT, 'roles.json'), 'utf8'));
  const modules = new Map(JSON.parse(readFileSync(join(CONTENT, 'modules.json'), 'utf8')).map((m) => [m.id, m]));
  let people;
  let accounts;
  try {
    people = readRoster(readFileSync(rosterFile, 'utf8'));
    accounts = await makeAccounts(people, { departments, roleModules, modules, admin });
  } catch (error) {
    console.error(`Nothing written: ${error.message}`);
    return 1;
  }
  const ids = people.map((p) => p.employee_id).filter(Boolean);
  const repeated = [...new Set(ids.filter((id, i) => ids.indexOf(id) !== i))];
  if (repeated.length) console.warn(`The same employee_id on more than one row: ${repeated.join(', ')}`);
  const extra = ['employee_id', 'mobile'].filter((c) => people.some((p) => p[c]));

  mkdirSync(outDir, { recursive: true, mode: 0o700 });
  writeFileSync(usersFile, usersSql(accounts, basename(rosterFile)), { mode: 0o600, flag: 'wx' });
  writeFileSync(credentialsFile, credentialsCsv(accounts, modules, { extra }), { mode: 0o600, flag: 'wx' });

  const byDepartment = {};
  for (const p of people) byDepartment[p.department] = (byDepartment[p.department] ?? 0) + 1;
  console.log(
    `${people.length} people (${Object.entries(byDepartment)
      .map(([d, n]) => `${d} ${n}`)
      .join(', ')})${admin ? ` and ${ADMIN_USERNAME}` : ''}:`,
  );
  console.log(`  ${usersFile}\n  ${credentialsFile}`);
  console.log(`Load the accounts: wrangler d1 execute hc360-training --remote --file ${usersFile}`);
  console.log(
    'Then give each person their user name and temporary password (credentials.csv), and keep the file safe.',
  );
  return 0;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  process.exitCode = await main(process.argv.slice(2));
}
