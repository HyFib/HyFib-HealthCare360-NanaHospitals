import { readdirSync, readFileSync } from 'node:fs';
import { join, sep } from 'node:path';
import ts from 'typescript';
import { describe, expect, it } from 'vitest';
import { billDocument, creditNoteDocument } from '@/modules/billing/api';
import { provisionalBillPath, sentProvisionalBillPath } from '@/modules/billing/ipApi';
import { RATE_LIST_PATH } from '@/modules/billing/rateListApi';
import { cardiologyReportDocument } from '@/modules/cardiology/api';
import { erApi } from '@/modules/emergency/api';
import { dischargeSummaryDocument } from '@/modules/emr/api';
import { prescriptionDocument } from '@/modules/emr/prescriptionsApi';
import { checkupReportDocument } from '@/modules/health-checkups/api';
import { labReportDocument } from '@/modules/lab/api';
import { mortuaryApi } from '@/modules/mortuary/api';
import { copyCertificatePath } from '@/modules/mrd/api';
import { birthDocument, deathDocument } from '@/modules/mrd/vital';
import { mtpCaseDocument } from '@/modules/mtp/api';
import { adrDocument } from '@/modules/pharmacy/adr';
import { mvpiDocument } from '@/modules/quality/mvpi';
import { formFDocument, radiologyReportDocument } from '@/modules/radiology/api';
import { reads, ruleFor } from '@/test/serverRoutes';

// A screen prints a document the server makes by handing its path to printServerDocument, which asks for
// `<path>/document`, and downloads it by handing the path to downloadServerPdf, which asks for `<path>/pdf`
// (documents.ts). A path that already ends in /document asks for /document/document, which the server does not have:
// the medico-legal intimation could not be printed from either of its buttons for that reason (N7 in the functional
// end-to-end report of 4 December 2026). Every place the screens print or download such a document is found in the
// source, and each address it asks for must be a route in the server's list (serverAccess.json). The source is read
// as TypeScript, not searched as text: a screen hands over the path alone, or with the template and copy chosen
// (`{ path, choice }`, TPL-04), or a condition choosing between the two, and each path is checked.

const ID = '00000000-0000-4000-8000-000000000001';
const SECOND_ID = '00000000-0000-4000-8000-000000000002';

/** Each document path the screens print or download, by the name a screen calls it. */
const PATHS: Record<string, string> = {
  billDocument: billDocument(ID),
  creditNoteDocument: creditNoteDocument(ID, SECOND_ID),
  provisionalBillPath: provisionalBillPath(ID),
  sentProvisionalBillPath: sentProvisionalBillPath(ID, SECOND_ID),
  RATE_LIST_PATH,
  cardiologyReportDocument: cardiologyReportDocument(ID),
  'erApi.mlcDocument': erApi.mlcDocument(ID),
  'erApi.woundCertificateDocument': erApi.woundCertificateDocument(ID),
  dischargeSummaryDocument: dischargeSummaryDocument(ID),
  prescriptionDocument: prescriptionDocument(ID),
  checkupReportDocument: checkupReportDocument(ID),
  labReportDocument: labReportDocument(ID),
  'mortuaryApi.slip': mortuaryApi.slip(ID),
  copyCertificatePath: copyCertificatePath(ID),
  birthDocument: birthDocument(ID),
  deathDocument: deathDocument(ID),
  mtpCaseDocument: mtpCaseDocument(ID),
  adrDocument: adrDocument(ID),
  mvpiDocument: mvpiDocument(ID),
  formFDocument: formFDocument(ID),
  radiologyReportDocument: radiologyReportDocument(ID),
};

type Action = 'document' | 'pdf';

/**
 * The functions a screen hands a document's request to (documents.ts, DocumentRequest), with what each asks for. `print`
 * and `downloadPdf` are the actions of useServerDocuments, so they are looked for only in files that use it (other
 * hooks have a `print` of their own).
 */
const CALLS: Record<string, { actions: Action[]; needs?: string }> = {
  printServerDocument: { actions: ['document'] },
  downloadServerPdf: { actions: ['pdf'] },
  'print.mutate': { actions: ['document'], needs: 'useServerDocuments' },
  'downloadPdf.mutate': { actions: ['pdf'], needs: 'useServerDocuments' },
};

/** The two components that take a document's path as a prop and print it (and DocumentButtons downloads it too). */
const COMPONENTS: Record<string, Action[]> = {
  DocumentButtons: ['document', 'pdf'],
  PrintVitalButton: ['document'],
};

/** The components that pass on the request or path they are given; what they are given is checked where they are used. */
const PASSED_ON: Record<string, string> = {
  'lib/DocumentButtons.tsx': 'request',
  'modules/mrd/VitalDialogs.tsx': 'path',
};

/** An expression's source text without its spaces and line breaks (`erApi.mlcDocument`). */
const textOf = (node: ts.Node) => node.getText().replace(/\s+/g, '');

/**
 * The names of the paths a request or path gives: a call names its function (`labReportDocument(id)`,
 * `erApi.mlcDocument(id)`), a name itself (`RATE_LIST_PATH`), `{ path, choice }` its path, and a condition both of its
 * branches. Anything else is named by its text, which no entry of PATHS matches, so it fails rather than goes unchecked.
 */
function namesOf(node: ts.Expression): string[] {
  if (ts.isParenthesizedExpression(node) || ts.isAsExpression(node) || ts.isNonNullExpression(node)) {
    return namesOf(node.expression);
  }
  if (ts.isConditionalExpression(node)) {
    return [...namesOf(node.whenTrue), ...namesOf(node.whenFalse)];
  }
  if (ts.isObjectLiteralExpression(node)) {
    const path = node.properties.find((p) => p.name !== undefined && textOf(p.name) === 'path');
    if (path !== undefined && ts.isPropertyAssignment(path)) {
      return namesOf(path.initializer);
    }
    if (path !== undefined && ts.isShorthandPropertyAssignment(path)) {
      return ['path'];
    }
  }
  return [textOf(ts.isCallExpression(node) ? node.expression : node)];
}

// Paths relative to src/, with / on any system (as PASSED_ON names them).
const root = join(import.meta.dirname, '..');
const sources = (readdirSync(root, { recursive: true }) as string[])
  .map((file) => file.split(sep).join('/'))
  .filter((file) => /\.tsx?$/.test(file) && !/\.test\.tsx?$/.test(file) && !file.startsWith('test/'))
  // documents.ts itself, where the two functions take the request and add /document and /pdf.
  .filter((file) => file !== 'lib/documents.ts');

interface Use {
  file: string;
  name: string;
  action: Action;
}

const uses: Use[] = sources.flatMap((file) => {
  const text = readFileSync(join(root, file), 'utf8');
  const kind = file.endsWith('.tsx') ? ts.ScriptKind.TSX : ts.ScriptKind.TS;
  const source = ts.createSourceFile(file, text, ts.ScriptTarget.Latest, true, kind);
  const found: Use[] = [];
  const add = (names: string[], actions: Action[]) => {
    for (const name of names.filter((n) => PASSED_ON[file] !== n)) {
      found.push(...actions.map((action) => ({ file, name, action })));
    }
  };
  const visit = (node: ts.Node) => {
    if (ts.isCallExpression(node)) {
      const callee = textOf(node.expression);
      const key = Object.keys(CALLS).find((k) => callee === k || callee.endsWith(`.${k}`));
      const call = key === undefined ? undefined : CALLS[key]!;
      if (call && (!call.needs || text.includes(call.needs))) {
        const [request] = node.arguments;
        add(request ? namesOf(request) : [`${callee}()`], call.actions);
      }
    } else if (ts.isJsxOpeningElement(node) || ts.isJsxSelfClosingElement(node)) {
      const tag = textOf(node.tagName);
      const actions = COMPONENTS[tag];
      if (actions) {
        const path = node.attributes.properties.find((a) => ts.isJsxAttribute(a) && textOf(a.name) === 'path');
        const value = path && ts.isJsxAttribute(path) ? path.initializer : undefined;
        if (value && ts.isJsxExpression(value) && value.expression) {
          add(namesOf(value.expression), actions);
        } else {
          // A path given as a string, or not given here at all (spread from props), cannot be checked.
          add([value ? textOf(value) : `<${tag}> without path={...}`], actions);
        }
      }
    }
    ts.forEachChild(node, visit);
  };
  visit(source);
  return found;
});

/** Each document and action once, with the files that ask for it. */
const asked = [...new Set(uses.map((u) => `${u.name} ${u.action}`))].sort().map((key) => {
  const [name, action] = key.split(' ') as [string, Action];
  const files = [...new Set(uses.filter((u) => u.name === name && u.action === action).map((u) => u.file))];
  return { name, action, files: files.join(', ') };
});

describe('document addresses', () => {
  it('finds the screens that print or download a document the server makes', () => {
    // A change to how screens call documents.ts that this check cannot see would leave nothing to check.
    expect(Object.keys(PATHS).filter((name) => !uses.some((u) => u.name === name))).toEqual([]);
  });

  it('knows the path of every document a screen prints or downloads', () => {
    expect(uses.filter((u) => !(u.name in PATHS)).map((u) => `${u.file}: ${u.name}`)).toEqual([]);
  });

  it.each(asked.filter((a) => a.name in PATHS))(
    '$action of $name ($files) asks for a route the server has',
    ({ name, action }) => {
      const address = `${PATHS[name]}/${action}`;
      const route = ruleFor(reads, address);
      // The route must end in the action itself, not in a {parameter} that happens to take it.
      expect(route?.segments.at(-1), `${address} is not a route of the server`).toBe(action);
    },
  );
});
