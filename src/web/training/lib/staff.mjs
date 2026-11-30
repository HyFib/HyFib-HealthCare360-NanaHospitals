// Staff accounts made in the portal (src/web/training/README.md, "Staff accounts (HR)"): checking a person's name,
// department and roles, reading a pasted list or a CSV file, and who may change whose account. Pure, so that the Worker
// and the tests share it.

import { nameKey } from './accounts.mjs';
import { parseCsvRows } from './csv.mjs';

export const MAX_PEOPLE = 100;
export const MAX_ROLES = 4;
const MIN_NAME = 2;
const MAX_NAME = 80;

/** The role that is not for staff: it has the patient portal's video only. */
const PATIENT = 'Patient';

/** A name written as a person writes it: control characters and runs of space become one space, and it is trimmed. */
const tidy = (value) =>
  Array.from(typeof value === 'string' ? value : '', (c) => (c.charCodeAt(0) < 32 || c.charCodeAt(0) === 127 ? ' ' : c))
    .join('')
    .replace(/\s+/g, ' ')
    .trim();

/**
 * A person's name as it will be kept: trimmed, runs of spaces made one. 2 to 80 characters, with letters a to z in it
 * (the user name is made from those).
 *
 * @returns {{ name: string } | { problem: string }}
 */
export function cleanName(name) {
  const clean = tidy(name);
  const length = [...clean].length;
  if (!clean) return { problem: 'Write the person’s name.' };
  if (length < MIN_NAME) return { problem: `The name needs at least ${MIN_NAME} letters.` };
  if (length > MAX_NAME) return { problem: `The name must be at most ${MAX_NAME} characters.` };
  if (!nameKey(clean)) {
    return { problem: 'Write the name in English letters (a to z) as well: the user name is made from them.' };
  }
  return { name: clean };
}

/** A department as written in departments.json: capitals, trimmed, one space between words. */
export const departmentName = (department) => tidy(department).toUpperCase();

/** A role as compared: without case, spaces or punctuation ("Lab technician" and "LabTechnician" are the same). */
const roleKey = (role) =>
  String(role)
    .toLowerCase()
    .replace(/[^a-z0-9]/g, '');

/**
 * The department and the roles of a new or changed account. The department must be one of `departments`
 * (content/departments.json). No roles (missing, empty or only separators) gives the department's own; otherwise a
 * list of role ids or labels, as an array or as text split on `;`, `+` or `/`: each a known role, not Patient, 1 to 4,
 * no repeats.
 *
 * @param {unknown} department
 * @param {unknown} rolesInput
 * @param {Record<string, string[]>} departments  content/departments.json
 * @param {Record<string, string>} roleLabels  each role id's label ("LabTechnician": "Lab technician")
 * @returns {{ department: string, roles: string[] } | { problem: string }}
 */
export function resolveRoles(department, rolesInput, departments, roleLabels) {
  const chosen = departmentName(department);
  const allowed = Object.keys(departments);
  if (!chosen) return { problem: `Choose a department: ${allowed.join(', ')}.` };
  if (!Object.hasOwn(departments, chosen)) {
    return { problem: `"${chosen}" is not a department of the portal. The departments are: ${allowed.join(', ')}.` };
  }
  let items;
  if (rolesInput == null) items = [];
  else if (Array.isArray(rolesInput)) items = rolesInput;
  else if (typeof rolesInput === 'string') items = rolesInput.split(/[;+/]/);
  else return { problem: 'Write the roles as a list.' };
  if (items.some((item) => typeof item !== 'string')) return { problem: 'Write each role as text.' };
  items = items.map(tidy).filter(Boolean);
  if (!items.length) return { department: chosen, roles: [...departments[chosen]] };

  const known = Object.keys(roleLabels).filter((id) => id !== PATIENT);
  const byKey = new Map();
  for (const id of known) {
    byKey.set(roleKey(id), id);
    byKey.set(roleKey(roleLabels[id]), id);
  }
  const roles = [];
  for (const item of items) {
    const id = byKey.get(roleKey(item));
    if (!id) {
      const patient = roleKey(item) === roleKey(PATIENT) || roleKey(item) === roleKey(roleLabels[PATIENT] ?? PATIENT);
      return {
        problem: patient
          ? 'Patient is not a staff role.'
          : `"${item}" is not a role. The roles are: ${known.map((r) => roleLabels[r]).join(', ')}.`,
      };
    }
    if (roles.includes(id)) return { problem: `The role "${roleLabels[id]}" is written twice.` };
    roles.push(id);
  }
  if (roles.length > MAX_ROLES) return { problem: `Give at most ${MAX_ROLES} roles to one person.` };
  return { department: chosen, roles };
}

/** The columns a list may name, with the other ways HR may write them. */
const COLUMNS = {
  name: ['name', 'staffname', 'fullname'],
  department: ['department', 'dept'],
  roles: ['roles', 'role'],
};
const columnOf = (cell) => {
  const key = String(cell)
    .toLowerCase()
    .replace(/[^a-z]/g, '');
  return Object.keys(COLUMNS).find((c) => COLUMNS[c].includes(key));
};

/**
 * The people of pasted text or a CSV file: separated by commas or tabs, with quoted cells allowed. A first row naming
 * the columns (name, department, roles: any order, any case; other columns are ignored) is used; with no such row the
 * columns are name, department and roles in that order. Blank lines are skipped.
 *
 * @param {string} text
 * @returns {{ people: { line: number, name: string, department: string, roles: string }[], problems: { line: number, message: string }[] }}
 */
export function parsePeople(text) {
  const input = String(text ?? '');
  const rows = parseCsvRows(input, input.includes('\t') ? '\t' : ',');
  const problems = [];
  let index = { name: 0, department: 1, roles: 2 };
  const head = rows[0]?.cells.map(columnOf) ?? [];
  if (head.includes('name') && head.includes('department')) {
    index = { name: head.indexOf('name'), department: head.indexOf('department'), roles: head.indexOf('roles') };
    rows.shift();
  } else if (head.includes('name') || head.includes('department')) {
    problems.push({ line: rows[0].line, message: 'The first line needs the columns name and department.' });
    rows.shift();
  }
  const people = rows.map(({ line, cells }) => ({
    line,
    name: tidy(cells[index.name]),
    department: tidy(cells[index.department]),
    roles: index.roles < 0 ? '' : tidy(cells[index.roles]),
  }));
  if (people.length > MAX_PEOPLE) {
    problems.push({ line: people[MAX_PEOPLE].line, message: `Add at most ${MAX_PEOPLE} people at a time.` });
  }
  return { people, problems };
}

/**
 * Whether `actor` may change `target`'s account (name, department, roles, password, deactivating). Nobody changes an
 * administrator's account here, the administrator's own included (an administrator changes their own password with
 * Change password). The administrator may change every other account. Someone with only the staff accounts right may
 * change only an account that has no right at all. Nobody may deactivate their own account, which the Worker checks
 * first.
 *
 * @param {{ isAdmin: boolean, canReport: boolean, canManage: boolean }} actor
 * @param {{ isAdmin: boolean, canReport: boolean, canManage: boolean }} target
 */
export function mayManage(actor, target) {
  if (target.isAdmin) return false;
  if (actor.isAdmin) return true;
  if (!actor.canManage) return false;
  return !target.canReport && !target.canManage;
}
