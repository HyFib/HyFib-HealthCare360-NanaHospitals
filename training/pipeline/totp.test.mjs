// totp.mjs against the test values of RFC 6238 (appendix B, SHA-1) and RFC 4648 (base 32).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { base32Decode, totp } from './totp.mjs';

const KEY = Buffer.from('12345678901234567890', 'ascii');

test('the codes of RFC 6238, appendix B', () => {
  const cases = [
    [59, '94287082'],
    [1111111109, '07081804'],
    [1111111111, '14050471'],
    [1234567890, '89005924'],
    [2000000000, '69279037'],
    [20000000000, '65353130'],
  ];
  for (const [seconds, code] of cases) {
    assert.equal(totp(KEY, seconds * 1000, { digits: 8 }), code);
    assert.equal(totp(KEY, seconds * 1000), code.slice(2), 'six digits are the last six of eight');
  }
});

test('a code lasts 30 seconds, and keeps its leading zeros', () => {
  assert.equal(totp(KEY, 30_000), totp(KEY, 59_999));
  assert.notEqual(totp(KEY, 59_999), totp(KEY, 60_000));
  assert.equal(totp(KEY, 1111111109 * 1000), '081804');
});

test('the key as a set-up screen shows it: base 32, in groups of four, in either case', () => {
  assert.deepEqual(base32Decode('MZXW6YTBOI======'), Buffer.from('foobar'));
  assert.deepEqual(base32Decode('mzxw 6ytb oi'), Buffer.from('foobar'));
  // The RFC 6238 key in base 32.
  assert.equal(totp('GEZD GNBV GY3T QOJQ GEZD GNBV GY3T QOJQ', 59_000), '287082');
  assert.throws(() => base32Decode('MZXW1'), TypeError);
});
