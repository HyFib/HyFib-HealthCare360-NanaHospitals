// Passwords and tokens (lib/crypto.mjs), and that a hash made by scripts/roster.mjs (node:crypto) is one the Worker
// (Web Crypto) accepts, and the other way round.
import assert from 'node:assert/strict';
import { pbkdf2Sync } from 'node:crypto';
import { describe, test } from 'node:test';
import {
  DUMMY_HASH,
  hashPassword,
  PBKDF2_ITERATIONS,
  randomToken,
  sha256Hex,
  TEMP_ALPHABET,
  temporaryPassword,
  timingSafeEqual,
  verifyPassword,
} from '../lib/crypto.mjs';
import { hashWithNode } from '../scripts/roster.mjs';

describe('password hashes', () => {
  test('the stored form: pbkdf2$100000$<16-byte salt>$<32-byte hash>, in base64', async () => {
    const stored = await hashPassword('Blue river 2026 tea');
    const [scheme, iterations, salt, hash] = stored.split('$');
    assert.equal(scheme, 'pbkdf2');
    assert.equal(Number(iterations), 100000);
    assert.equal(PBKDF2_ITERATIONS, 100000);
    assert.equal(Buffer.from(salt, 'base64').length, 16);
    assert.equal(Buffer.from(hash, 'base64').length, 32);
    assert.notEqual(stored, await hashPassword('Blue river 2026 tea'), 'a fresh salt each time');
  });

  test('roster.mjs (node:crypto) and the Worker (Web Crypto) make the same hash, and accept each other’s', async () => {
    const salt = Buffer.from('000102030405060708090a0b0c0d0e0f', 'hex');
    const temporary = 'ABCD-EFGH-JKLM';
    const fromNode = await hashWithNode(temporary, salt);
    const fromWorker = await hashPassword(temporary, new Uint8Array(salt));
    assert.equal(fromNode, fromWorker);
    assert.equal(
      fromNode.split('$')[3],
      pbkdf2Sync(temporary, salt, 100000, 32, 'sha256').toString('base64'),
      'PBKDF2-SHA256 as specified',
    );
    assert.equal(await verifyPassword(temporary, await hashWithNode(temporary)), true);
    assert.equal(await verifyPassword('ABCD-EFGH-JKLN', await hashWithNode(temporary)), false);
  });

  test('a wrong password, an empty one and a malformed hash never match', async () => {
    const stored = await hashPassword('correct horse');
    assert.equal(await verifyPassword('correct horse', stored), true);
    assert.equal(await verifyPassword('Correct horse', stored), false);
    assert.equal(await verifyPassword('', stored), false);
    for (const bad of [
      null,
      '',
      'plain',
      'pbkdf2$100000$x$y',
      'pbkdf2$200000$AAAAAAAAAAAAAAAAAAAAAA==$AAAA',
      'sha1$1$a$b',
    ]) {
      assert.equal(await verifyPassword('anything', bad), false, String(bad));
    }
    assert.equal(await verifyPassword('anything', DUMMY_HASH), false);
  });

  test('the same characters typed two ways (Unicode NFC and NFD) are one password', async () => {
    const composed = 'caf\u00e9 au lait 12';
    const decomposed = 'cafe\u0301 au lait 12';
    assert.equal(await verifyPassword(decomposed, await hashPassword(composed)), true);
    assert.equal(await verifyPassword(composed, await hashWithNode(decomposed)), true);
  });

  test('comparison in constant time still compares', () => {
    assert.equal(timingSafeEqual(new Uint8Array([1, 2, 3]), new Uint8Array([1, 2, 3])), true);
    assert.equal(timingSafeEqual(new Uint8Array([1, 2, 3]), new Uint8Array([1, 2, 4])), false);
    assert.equal(timingSafeEqual(new Uint8Array([1, 2, 3]), new Uint8Array([1, 2])), false);
  });
});

describe('temporary passwords', () => {
  test('12 characters as XXXX-XXXX-XXXX, from an alphabet without 0, O, 1, l or I', () => {
    assert.equal(TEMP_ALPHABET.length, 32);
    assert.doesNotMatch(TEMP_ALPHABET, /[0O1lI]/);
    for (let i = 0; i < 200; i++) {
      const p = temporaryPassword(crypto.getRandomValues(new Uint8Array(12)));
      assert.match(p, /^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$/);
    }
  });

  test('each byte chooses a character by its low five bits', () => {
    assert.equal(temporaryPassword(new Uint8Array(12)), 'AAAA-AAAA-AAAA');
    assert.equal(temporaryPassword(new Uint8Array(12).fill(31)), '9999-9999-9999');
    assert.equal(temporaryPassword(new Uint8Array(12).fill(32 + 8)), 'JJJJ-JJJJ-JJJJ');
    assert.throws(() => temporaryPassword(new Uint8Array(11)), RangeError);
  });
});

describe('session tokens', () => {
  test('32 random bytes in base64url, stored only as their SHA-256', async () => {
    const token = randomToken();
    assert.match(token, /^[A-Za-z0-9_-]{43}$/);
    assert.notEqual(token, randomToken());
    assert.equal(await sha256Hex('abc'), 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad');
  });
});
