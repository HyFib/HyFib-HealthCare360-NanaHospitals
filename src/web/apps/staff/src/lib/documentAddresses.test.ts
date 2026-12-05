import { readdirSync, readFileSync } from 'node:fs';
import { join, sep } from 'node:path';
import { describe, expect, it } from 'vitest';
import { billDocument, creditNoteDocument } from '@/modules/billing/api';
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
// source, and each address it asks for must be a route in the server's list (serverAccess.json).

const ID = '00000000-0000-4000-8000-000000000001';
const SECOND_ID = '00000000-0000-4000-8000-000000000002';

/** Each document path the screens print or download, by the name a screen calls it. */
const PATHS: Record<string, string> = {
  billDocument: billDocument(ID),
  creditNoteDocument: creditNoteDocument(ID, SECOND_ID),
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

/** A path expression: a name such as `labReportDocument` or `erApi.mlcDocument`, called or not. */
const NAME = String.raw`([A-Za-z_$][\w$]*(?:\.[A-Za-z_$][\w$]*)*)`;

/**
 * The ways a screen hands a path to documents.ts, with what each asks for. `print` and `downloadPdf` are the actions of
 * useServerDocuments, so they are looked for only in files that use it (other hooks have a `print` of their own).
 */
const CALLS: { pattern: RegExp; actions: Action[]; needs?: string }[] = [
  { pattern: new RegExp(String.raw`\bprintServerDocument\(\s*${NAME}`, 'g'), actions: ['document'] },
  { pattern: new RegExp(String.raw`\bdownloadServerPdf\(\s*${NAME}`, 'g'), actions: ['pdf'] },
  {
    pattern: new RegExp(String.raw`\bprint\.mutate\(\s*${NAME}`, 'g'),
    actions: ['document'],
    needs: 'useServerDocuments',
  },
  {
    pattern: new RegExp(String.raw`\bdownloadPdf\.mutate\(\s*${NAME}`, 'g'),
    actions: ['pdf'],
    needs: 'useServerDocuments',
  },
  // The two components that take a document's path as a prop and print it (and DocumentButtons downloads it too).
  { pattern: new RegExp(String.raw`<DocumentButtons\b[\s\S]*?\bpath=\{\s*${NAME}`, 'g'), actions: ['document', 'pdf'] },
  { pattern: new RegExp(String.raw`<PrintVitalButton\b[\s\S]*?\bpath=\{\s*${NAME}`, 'g'), actions: ['document'] },
];

/** The components that pass on the path they are given; what they are given is checked where they are used. */
const PASSED_ON: Record<string, string> = {
  'lib/DocumentButtons.tsx': 'path',
  'modules/mrd/VitalDialogs.tsx': 'path',
};

// Paths relative to src/, with / on any system (as PASSED_ON names them).
const root = join(import.meta.dirname, '..');
const sources = (readdirSync(root, { recursive: true }) as string[])
  .map((file) => file.split(sep).join('/'))
  .filter((file) => /\.tsx?$/.test(file) && !/\.test\.tsx?$/.test(file) && !file.startsWith('test/'))
  // documents.ts itself, where the two functions take the path and add /document and /pdf.
  .filter((file) => file !== 'lib/documents.ts');

interface Use {
  file: string;
  name: string;
  action: Action;
}

const uses: Use[] = sources.flatMap((file) => {
  const text = readFileSync(join(root, file), 'utf8');
  return CALLS.filter((c) => !c.needs || text.includes(c.needs)).flatMap((c) =>
    [...text.matchAll(c.pattern)]
      .map((m) => m[1]!)
      .filter((name) => PASSED_ON[file] !== name)
      .flatMap((name) => c.actions.map((action) => ({ file, name, action }))),
  );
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
