// The six-digit code an authenticator app shows for a key (RFC 6238 with the defaults every such app uses:
// HMAC-SHA-1, a new code every 30 seconds, 6 digits). The one storyboard that sets up an authenticator on screen
// reads the key that the set-up screen shows and types the code a phone would show. The key is read at run time and
// kept in memory only: nothing about it is written to a storyboard or to the run's output.

import { createHmac } from 'node:crypto';

const ALPHABET = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';

/** The bytes of a base-32 key as authenticator apps write it (spaces, hyphens, lower case and padding allowed). */
export function base32Decode(text) {
  const clean = String(text).toUpperCase().replace(/[\s=-]/g, '');
  let bits = 0;
  let value = 0;
  const bytes = [];
  for (const char of clean) {
    const index = ALPHABET.indexOf(char);
    if (index < 0) throw new TypeError(`"${char}" is not a base-32 character`);
    value = (value << 5) | index;
    bits += 5;
    if (bits >= 8) {
      bits -= 8;
      bytes.push((value >>> bits) & 0xff);
    }
  }
  return Buffer.from(bytes);
}

/**
 * The code for a key at a moment.
 *
 * @param {Buffer|string} key  the key's bytes, or the base-32 text the set-up screen shows
 * @param {number} at          the moment, in milliseconds (the server's clock, not this computer's, when they differ)
 */
export function totp(key, at = Date.now(), { period = 30, digits = 6 } = {}) {
  const secret = Buffer.isBuffer(key) ? key : base32Decode(key);
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(at / 1000 / period)));
  const mac = createHmac('sha1', secret).update(counter).digest();
  const offset = mac[mac.length - 1] & 0x0f;
  const number = mac.readUInt32BE(offset) & 0x7fffffff;
  return String(number % 10 ** digits).padStart(digits, '0');
}
