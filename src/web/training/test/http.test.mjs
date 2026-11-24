// Byte ranges for the videos, cookies and CSV cells (lib/http.mjs).
import assert from 'node:assert/strict';
import { describe, test } from 'node:test';
import { csvCell, parseRange, readCookie, resolveRange } from '../lib/http.mjs';

describe('byte ranges', () => {
  const size = 1000;
  const span = (header) => {
    const range = parseRange(header);
    return range && resolveRange(range, size);
  };

  test('from-to, from, and the last n bytes', () => {
    assert.deepEqual(span('bytes=0-99'), { start: 0, end: 99 });
    assert.deepEqual(span('bytes=900-'), { start: 900, end: 999 });
    assert.deepEqual(span('bytes=-100'), { start: 900, end: 999 });
    assert.deepEqual(span('bytes=990-5000'), { start: 990, end: 999 });
    assert.deepEqual(span('bytes=-5000'), { start: 0, end: 999 });
  });

  test('beyond the end is unsatisfiable (416)', () => {
    assert.equal(resolveRange(parseRange('bytes=1000-'), size), null);
    assert.equal(resolveRange(parseRange('bytes=-0'), size), null);
  });

  test('what this server does not take is ignored: the whole file is sent', () => {
    for (const header of [null, '', 'bytes=-', 'bytes=5-1', 'bytes=0-1,5-6', 'items=0-1', 'bytes=a-b']) {
      assert.equal(parseRange(header), null, String(header));
    }
  });
});

test('cookies', () => {
  assert.equal(readCookie('a=1; hc360t=abc-DEF_1; b=2', 'hc360t'), 'abc-DEF_1');
  assert.equal(readCookie('xhc360t=1', 'hc360t'), null);
  assert.equal(readCookie(null, 'hc360t'), null);
});

test('CSV cells are quoted when they must be, and never start a formula', () => {
  assert.equal(csvCell('plain'), 'plain');
  assert.equal(csvCell('a, b'), '"a, b"');
  assert.equal(csvCell('say "hi"'), '"say ""hi"""');
  assert.equal(csvCell('=HYPERLINK("x")'), '"\'=HYPERLINK(""x"")"');
  assert.equal(csvCell('+91 90000'), "'+91 90000");
  assert.equal(csvCell(null), '');
  assert.equal(csvCell(80), '80');
});
