// Passwords, session tokens and temporary passwords, with the Web Crypto API that the Worker and Node 22 both have.
// scripts/roster.mjs makes the first hashes with node:crypto; test/crypto.test.mjs checks that the two agree.

/** PBKDF2-SHA256 iterations: 100,000 is the most the Workers runtime allows. */
export const PBKDF2_ITERATIONS = 100000;
export const SALT_BYTES = 16;
const HASH_BYTES = 32;

/** The temporary passwords' alphabet: capitals and digits without 0/O, 1/I (and no l): 32 characters. */
export const TEMP_ALPHABET = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';

const encoder = new TextEncoder();

export const toBase64 = (bytes) => btoa(String.fromCharCode(...bytes));
export const fromBase64 = (text) => Uint8Array.from(atob(text), (c) => c.charCodeAt(0));
const toBase64Url = (bytes) => toBase64(bytes).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

/** A password as stored and compared: Unicode NFC, so that the same characters typed two ways are one password. */
export const normalizePassword = (password) => String(password).normalize('NFC');

async function pbkdf2(password, salt, iterations) {
  const key = await crypto.subtle.importKey('raw', encoder.encode(normalizePassword(password)), 'PBKDF2', false, [
    'deriveBits',
  ]);
  const bits = await crypto.subtle.deriveBits(
    { name: 'PBKDF2', hash: 'SHA-256', salt, iterations },
    key,
    HASH_BYTES * 8,
  );
  return new Uint8Array(bits);
}

/** "pbkdf2$100000$<salt, base64>$<hash, base64>", with a fresh 16-byte salt. */
export async function hashPassword(password, salt = crypto.getRandomValues(new Uint8Array(SALT_BYTES))) {
  const hash = await pbkdf2(password, salt, PBKDF2_ITERATIONS);
  return `pbkdf2$${PBKDF2_ITERATIONS}$${toBase64(salt)}$${toBase64(hash)}`;
}

/** Compares in time that does not depend on where two byte strings first differ. */
export function timingSafeEqual(a, b) {
  let diff = a.length ^ b.length;
  const n = Math.max(a.length, b.length);
  for (let i = 0; i < n; i++) diff |= (a[i] ?? 0) ^ (b[i] ?? 0);
  return diff === 0;
}

/** A stored hash to compare against when there is no account, so that a wrong user name takes as long as a wrong password. */
export const DUMMY_HASH = `pbkdf2$${PBKDF2_ITERATIONS}$${toBase64(new Uint8Array(SALT_BYTES))}$${toBase64(new Uint8Array(HASH_BYTES))}`;

/** Whether a password matches a stored hash (only this format; anything else never matches). */
export async function verifyPassword(password, stored) {
  const parts = String(stored ?? '').split('$');
  let iterations = Number(parts[1]);
  let salt;
  let want;
  try {
    salt = fromBase64(parts[2] ?? '');
    want = fromBase64(parts[3] ?? '');
  } catch {
    salt = null;
  }
  const valid =
    parts.length === 4 &&
    parts[0] === 'pbkdf2' &&
    Number.isInteger(iterations) &&
    iterations >= 1 &&
    iterations <= PBKDF2_ITERATIONS &&
    salt?.length >= 8 &&
    want?.length === HASH_BYTES;
  if (!valid) {
    // Spend the same time as a real comparison, then refuse.
    iterations = PBKDF2_ITERATIONS;
    salt = new Uint8Array(SALT_BYTES);
    want = new Uint8Array(HASH_BYTES);
  }
  const got = await pbkdf2(password, salt, iterations);
  return timingSafeEqual(got, want) && valid;
}

/** A session token: 32 random bytes, base64url. Only its SHA-256 is stored. */
export const randomToken = (bytes = 32) => toBase64Url(crypto.getRandomValues(new Uint8Array(bytes)));

export async function sha256Hex(text) {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', encoder.encode(text)));
  return Array.from(digest, (b) => b.toString(16).padStart(2, '0')).join('');
}

/**
 * A temporary password from 12 random bytes: 12 characters of TEMP_ALPHABET, as XXXX-XXXX-XXXX. Each byte's low five
 * bits choose a character; 256 is a multiple of 32, so every character is equally likely.
 */
export function temporaryPassword(bytes) {
  if (!bytes || bytes.length < 12) throw new RangeError('temporaryPassword needs 12 random bytes');
  const chars = Array.from(bytes.slice(0, 12), (b) => TEMP_ALPHABET[b & 31]).join('');
  return `${chars.slice(0, 4)}-${chars.slice(4, 8)}-${chars.slice(8, 12)}`;
}
