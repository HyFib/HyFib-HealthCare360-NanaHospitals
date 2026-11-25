// Small pieces of HTTP the Worker needs: cookies, byte ranges, CSV cells.

/** A cookie's value from a Cookie header, or null. */
export function readCookie(header, name) {
  for (const part of String(header ?? '').split(';')) {
    const [key, ...value] = part.trim().split('=');
    if (key === name) return value.join('=');
  }
  return null;
}

/**
 * A single byte range from a Range header ("bytes=a-b", "bytes=a-", "bytes=-n"), or null to send the whole file: no
 * header, or one this server does not take (several ranges, another unit, a malformed one), which HTTP says to ignore.
 */
export function parseRange(header) {
  const m = /^bytes=(\d*)-(\d*)$/.exec(String(header ?? '').trim());
  if (!m || (m[1] === '' && m[2] === '')) return null;
  if (m[1] === '') return { suffix: Number(m[2]) };
  const start = Number(m[1]);
  const end = m[2] === '' ? null : Number(m[2]);
  if (end != null && end < start) return null;
  return { start, end };
}

/** The bytes a range asks for in a file of `size` bytes, { start, end } inclusive, or null when none (416). */
export function resolveRange(range, size) {
  if ('suffix' in range) {
    if (range.suffix === 0 || size === 0) return null;
    return { start: Math.max(0, size - range.suffix), end: size - 1 };
  }
  if (range.start >= size) return null;
  return { start: range.start, end: Math.min(range.end ?? size - 1, size - 1) };
}

/** A CSV cell: quoted when it must be, and never taken by a spreadsheet for a formula. */
export function csvCell(value) {
  let s = value == null ? '' : String(value);
  if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`;
  return /[",\r\n]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}
