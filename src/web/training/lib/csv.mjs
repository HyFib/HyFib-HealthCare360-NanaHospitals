// Reading CSV text: HR's staff list (scripts/roster.mjs) and the lists pasted into the staff accounts page (lib/staff.mjs).
// Pure, so that the Worker, the scripts and the tests all use it.

/**
 * The rows of a CSV file (RFC 4180: quoted fields may hold the separator, quotes as "" and line breaks), each with the
 * line of the text it starts on (counted from 1). Rows with nothing in them are left out.
 *
 * @param {string} text
 * @param {string} [separator]  "," for a CSV file, or a tab for cells pasted from a spreadsheet
 * @returns {{ line: number, cells: string[] }[]}
 */
export function parseCsvRows(text, separator = ',') {
  const rows = [];
  let cells = [];
  let field = '';
  let quoted = false;
  let line = 1;
  let start = null;
  const input = String(text ?? '').replace(/^\uFEFF/, '');
  for (let i = 0; i < input.length; i++) {
    const c = input[i];
    if (start === null) start = line;
    if (quoted) {
      if (c === '"' && input[i + 1] === '"') {
        field += '"';
        i++;
      } else if (c === '"') quoted = false;
      else {
        if (c === '\n' || (c === '\r' && input[i + 1] !== '\n')) line++;
        field += c;
      }
    } else if (c === '"') quoted = true;
    else if (c === separator) {
      cells.push(field);
      field = '';
    } else if (c === '\n' || c === '\r') {
      if (c === '\r' && input[i + 1] === '\n') i++;
      cells.push(field);
      rows.push({ line: start, cells });
      cells = [];
      field = '';
      start = null;
      line++;
    } else field += c;
  }
  if (field !== '' || cells.length) {
    cells.push(field);
    rows.push({ line: start ?? line, cells });
  }
  return rows.filter((r) => r.cells.some((v) => v.trim() !== ''));
}

/** The rows of a CSV file, as lists of cells. */
export const parseCsv = (text) => parseCsvRows(text).map((r) => r.cells);
