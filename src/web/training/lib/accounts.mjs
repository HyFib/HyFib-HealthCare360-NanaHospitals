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
  if (isCommonPassword(next)) return COMMON_PASSWORD;
  return null;
}

const COMMON_PASSWORD =
  'This password is one that people often choose, so it is easy to guess. Use a few words that only you would put together.';

/**
 * The letters of the passwords tried first when guessing at many accounts: in English, and the hospital's and this
 * portal's own names. A password whose letters (digits, spaces and symbols left out) are one of these, or that has no
 * letters at all, is easy to guess whatever its length: "Password@2026", "Nana#Hospital1", "1234567890".
 */
export const COMMON_WORDS = new Set([
  'abc',
  'abcd',
  'abcde',
  'abcdef',
  'abcdefg',
  'abcdefgh',
  'abcdefghij',
  'admin',
  'administrator',
  'asdf',
  'asdfgh',
  'asdfghjkl',
  'changeme',
  'doctor',
  'hcthreesixty',
  'hc',
  'health',
  'healthcare',
  'hello',
  'hospital',
  'hyfib',
  'iloveyou',
  'india',
  'letmein',
  'login',
  'nana',
  'nanahospital',
  'nanahospitals',
  'newpassword',
  'nurse',
  'p',
  'pass',
  'passw',
  'passwd',
  'password',
  'passwordpassword',
  'pw',
  'pwd',
  'qwe',
  'qwer',
  'qwert',
  'qwerty',
  'qwertyuiop',
  'secret',
  'staff',
  'temp',
  'test',
  'train',
  'training',
  'welcome',
  'zxcvbnm',
]);

/** Whether a new password is one of those guessed first (COMMON_WORDS), or only digits and symbols. */
export function isCommonPassword(password) {
  const letters = String(password)
    .normalize('NFKC')
    .toLowerCase()
    .replace(/[\p{N}\p{P}\p{S}\s]/gu, '');
  if (!letters) return true;
  // "pa55word", "p@ssw0rd" and "passwordpassword" are guessed as soon as "password" is.
  const plain = String(password)
    .normalize('NFKC')
    .toLowerCase()
    .replace(/^[\p{N}\p{P}\p{S}\s]+|[\p{N}\p{P}\p{S}\s]+$/gu, '')
    .replace(/[@4]/g, 'a')
    .replace(/[0]/g, 'o')
    .replace(/[1!|]/g, 'i')
    .replace(/[3]/g, 'e')
    .replace(/[5$]/g, 's')
    .replace(/[\p{N}\p{P}\p{S}\s]/gu, '');
  return [letters, plain].some((word) => COMMON_WORDS.has(word) || /^(.)\1*$/u.test(word) || repeats(word));
}

/** "welcomewelcome": one of COMMON_WORDS said again and again. */
function repeats(word) {
  for (const common of COMMON_WORDS) {
    if (common.length > 1 && word.length % common.length === 0 && common.repeat(word.length / common.length) === word) {
      return true;
    }
  }
  return false;
}
