// Accounts: how a user name is made from a person's name and department (scripts/roster.mjs), and what a new password
// must be (the Worker's password change).

export const MIN_PASSWORD = 10;
export const MAX_PASSWORD = 200;
/** The training administrator's account, made with every roster (scripts/roster.mjs). */
export const ADMIN_USERNAME = 'training.admin';
const MAX_NAME_LETTERS = 20;

/**
 * The name part of a user name: the letters of the first word(s) of the name, lower case, joined. Initials (one
 * letter, with or without a full stop) are left out, wherever they stand: "K. Arul Mozhi" and "ARULMOZHI.K" both
 * give "arulmozhi". An apostrophe joins ("D'Souza" gives "dsouza"). Words are joined while the result stays within
 * 20 letters (always at least the first).
 */
export function nameKey(name) {
  const words = String(name ?? '')
    .normalize('NFKD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/['\u2019`]/g, '')
    .toLowerCase()
    .split(/[^a-z]+/)
    .filter(Boolean);
  const named = words.filter((w) => w.length > 1);
  let key = '';
  for (const word of named.length ? named : words) {
    if (key && key.length + word.length > MAX_NAME_LETTERS) break;
    key += word;
  }
  return key;
}

/** The department part of a user name: its letters and digits, lower case ("RECEPTION" gives "reception"). */
export const departmentKey = (department) =>
  String(department ?? '')
    .toLowerCase()
    .replace(/[^a-z0-9]/g, '');

/**
 * A user name for each person, in order: "<name key>.<department key>", with a digit after the name key (2, 3, …) when
 * the name is already taken (by an earlier person or by one of `taken`).
 *
 * @param {{name:string, department:string}[]} people
 * @param {Iterable<string>} taken  user names already in use
 * @returns {string[]}
 */
export function makeUsernames(people, taken = []) {
  const used = new Set(taken);
  return people.map(({ name, department }) => {
    const key = nameKey(name);
    const dept = departmentKey(department);
    if (!key) throw new Error(`"${name}" has no letters a to z to make a user name from`);
    if (!dept) throw new Error(`"${name}" has no department`);
    let username = `${key}.${dept}`;
    for (let n = 2; used.has(username); n++) username = `${key}${n}.${dept}`;
    used.add(username);
    return username;
  });
}

/**
 * A person's videos from their HC360 roles, as two lists of module ids. Required: each role's required videos
 * (content/roles.json), without repeats. Optional: each role's optional videos, without repeats and without any video
 * that is required (a video that one of the person's roles requires is required). Each list has the shared videos
 * first and then goes by go-live wave (the order of the roles breaks ties).
 *
 * @param {string[]} roles
 * @param {Record<string, {required: string[], optional: string[]}>} roleVideos  content/roles.json
 * @param {Map<string, {role:string, wave:number}>} modules  content/modules.json by id
 * @returns {{required: string[], optional: string[]}} module ids
 */
export function videosForRoles(roles, roleVideos, modules) {
  const union = (kind) => {
    const ids = [];
    for (const role of roles) {
      for (const id of roleVideos[role]?.[kind] ?? []) if (modules.has(id) && !ids.includes(id)) ids.push(id);
    }
    return ids;
  };
  const rank = (id) => (modules.get(id).role === '*' ? 0 : 100) + modules.get(id).wave;
  const required = union('required').sort((a, b) => rank(a) - rank(b));
  const optional = union('optional')
    .filter((id) => !required.includes(id))
    .sort((a, b) => rank(a) - rank(b));
  return { required, optional };
}

/**
 * Why a new password will not do, or null. At least 10 characters; not the password it replaces (the temporary one,
 * at the first sign-in); and without the user name, or the name before its full stop ("kavya" of "kavya.op").
 */
export function passwordProblem(next, current, username) {
  const length = [...next].length;
  if (length < MIN_PASSWORD) return `Use at least ${MIN_PASSWORD} characters.`;
  if (length > MAX_PASSWORD) return `Use at most ${MAX_PASSWORD} characters.`;
  if (next === current) return 'Choose a new password. It must not be the same as the old one.';
  const lower = next.toLowerCase();
  const name = String(username).toLowerCase();
  const first = name.split('.')[0];
  if (lower.includes(name) || (first.length >= 3 && lower.includes(first))) {
    return 'Do not use your user name or your name in the password.';
  }
  return null;
}
