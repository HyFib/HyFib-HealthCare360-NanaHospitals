import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import ts from 'typescript';
import { describe, expect, it } from 'vitest';

// A list page that debounced its search box and then wrote the text into the address from an effect did so even after
// the user had clicked a row: the list stays on screen while the record's page loads, and the late write took the user
// back to the list (docs/reviews/FIXES-2026-12-06.md). useSearchText (@hc360/core) owns that write now, on every list
// page of both apps. This test reads the apps' source as TypeScript and fails on a `navigate(...)` that writes a value
// from useDebouncedValue, the old way. A debounced value may still feed a query or a filter: that waits for nothing.

const APPS = join(__dirname, '..', '..', '..');
const ROOTS = ['staff/src', 'portal/src'];

function sources(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      return sources(path);
    }
    return /\.tsx?$/.test(entry.name) && !/\.test\.tsx?$/.test(entry.name) && !entry.name.endsWith('.gen.ts')
      ? [path]
      : [];
  });
}

/** Each `navigate(...)` in the file that writes a value from useDebouncedValue, by line. */
export function delayedAddressWrites(fileName: string, text: string): string[] {
  const file = ts.createSourceFile(fileName, text, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const debounced = new Set<string>();
  const collect = (node: ts.Node) => {
    if (
      ts.isVariableDeclaration(node) &&
      ts.isIdentifier(node.name) &&
      node.initializer &&
      ts.isCallExpression(node.initializer) &&
      node.initializer.expression.getText(file) === 'useDebouncedValue'
    ) {
      debounced.add(node.name.text);
    }
    ts.forEachChild(node, collect);
  };
  collect(file);

  // A read of the variable, not a key or a member that has its name (`search: { name }`, `prev.search`); `{ search }`
  // reads it.
  const reads = (node: ts.Identifier) =>
    !('name' in node.parent && node.parent.name === node) || ts.isShorthandPropertyAssignment(node.parent);
  const mentions = (node: ts.Node): boolean =>
    (ts.isIdentifier(node) && debounced.has(node.text) && reads(node)) || (ts.forEachChild(node, mentions) ?? false);
  const found: string[] = [];
  const check = (node: ts.Node) => {
    if (
      ts.isCallExpression(node) &&
      /(^|\.)navigate$/.test(node.expression.getText(file)) &&
      node.arguments.some(mentions)
    ) {
      const { line } = file.getLineAndCharacterOfPosition(node.getStart(file));
      found.push(`${fileName}:${line + 1}`);
    }
    ts.forEachChild(node, check);
  };
  check(file);
  return found;
}

describe("the list pages' search boxes", () => {
  it('find the old way on a page written like that', () => {
    const oldWay = `
      function Page() {
        const [term, setTerm] = useState(search.q ?? '');
        const debounced = useDebouncedValue(term.trim(), 300);
        const rows = useQuery(rowsQuery(debounced));
        useEffect(() => {
          if ((debounced || undefined) !== search.q) {
            void navigate({ search: (prev) => ({ ...prev, q: debounced || undefined, page: undefined }), replace: true });
          }
        }, [debounced, search.q, navigate]);
      }`;
    // Line 1 of the snippet is the empty one after the backtick.
    expect(delayedAddressWrites('old.tsx', oldWay)).toEqual(['old.tsx:8']);
  });

  it('do not take a key or a member that has the debounced value’s name for the value', () => {
    // The enquiries page keeps its search in the page, debounced for its query, and opens registration with a `search`.
    const enquiries = `
      function Page() {
        const [term, setTerm] = useState('');
        const search = useDebouncedValue(term.trim(), 300);
        const rows = useQuery(enquiriesQuery({ search, page }));
        const register = (name, phone) => void navigate({ to: '/patients/register', search: { name, phone } });
        const next = () => void navigate({ search: (prev) => ({ ...prev, page: prev.search?.page }) });
      }`;
    expect(delayedAddressWrites('enquiries.tsx', enquiries)).toEqual([]);
  });

  it('leave the address to useSearchText on every page of both apps', () => {
    const files = ROOTS.flatMap((root) => sources(join(APPS, root)));
    expect(files.length).toBeGreaterThan(500);
    const writes = files.flatMap((path) => delayedAddressWrites(relative(APPS, path), readFileSync(path, 'utf8')));
    expect(writes, 'Pages that write a debounced value into the address; use useSearchText (@hc360/core)').toEqual([]);
  });
});
