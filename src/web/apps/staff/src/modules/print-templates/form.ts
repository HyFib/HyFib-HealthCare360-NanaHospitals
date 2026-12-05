import { z } from 'zod';
import type {
  CreateDocumentTemplateRequest,
  DocumentTemplateCatalog,
  DocumentTemplateOptions,
  DocumentTypeDto,
  LetterheadMode,
  Paper,
  SaveDocumentTemplateRequest,
} from './api';

/**
 * The template editor's form, and the rules it keeps to: the server's (`PrintTemplateRules`), on the fields the server
 * names, so that a refusal lands on the field it is about. Every option is a bounded value; nothing can add markup.
 */

// The server's limits (PrintTemplate, DocumentTemplate, DocumentTemplateVersion).
export const LIMITS = {
  name: 100,
  note: 200,
  spaceMm: 80,
  closingNote: 500,
  marginMm: [5, 40] as const,
  headerLines: 3,
  headerLine: 120,
  footer: 200,
  fontPt: [8, 14] as const,
  signatories: 4,
  signatoryLabel: 60,
  signatoryText: 100,
  copies: 3,
  copyLabel: 60,
  watermark: 30,
};

/** Whose variant a new one is: every facility's, or only the signed-in user's facility's. */
export type TemplateScope = 'hospital' | 'facility';

/** Characters that are not text (a tab, a bell), as .NET's `char.IsControl` sees them; line breaks only where allowed. */
export function hasControlCharacters(text: string, lineBreaks = false): boolean {
  for (let index = 0; index < text.length; index++) {
    const code = text.charCodeAt(index);
    const lineBreak = code === 0x0a || code === 0x0d;
    if ((code < 0x20 && !(lineBreaks && lineBreak)) || (code >= 0x7f && code <= 0x9f)) {
      return true;
    }
  }
  return false;
}

const text = (max: number, what: string, lineBreaks = false) =>
  z
    .string()
    .refine((value) => value.trim().length <= max, `Keep ${what} to ${max} characters.`)
    .refine(
      (value) => !hasControlCharacters(value, lineBreaks),
      lineBreaks ? `${capital(what)} can hold text and line breaks only.` : `${capital(what)} can hold text only.`,
    );

function capital(what: string): string {
  return what.charAt(0).toUpperCase() + what.slice(1);
}

const spaceMessage = `Enter between 0 and ${LIMITS.spaceMm} mm.`;
const space = z
  .number()
  .int('Enter whole millimetres.')
  .min(0, spaceMessage)
  .max(LIMITS.spaceMm, spaceMessage)
  .nullable();

const marginMessage = `Enter between ${LIMITS.marginMm[0]} and ${LIMITS.marginMm[1]} mm, or leave it blank.`;
const margin = z
  .number()
  .int('Enter whole millimetres.')
  .min(LIMITS.marginMm[0], marginMessage)
  .max(LIMITS.marginMm[1], marginMessage)
  .nullable();

const fontMessage = `Enter between ${LIMITS.fontPt[0]} and ${LIMITS.fontPt[1]} points, or leave it blank.`;

export const templateFormSchema = z
  .object({
    name: text(LIMITS.name, 'the name').refine((value) => value.trim().length > 0, 'Name the template.'),
    scope: z.enum(['hospital', 'facility']),
    makeDefault: z.boolean(),
    note: text(LIMITS.note, 'the note'),
    letterhead: z.enum(['Printed', 'Preprinted', 'None']),
    topSpaceMm: space,
    bottomSpaceMm: space,
    showLogo: z.boolean(),
    /** Null for the document's usual paper. */
    paper: z.enum(['A4', 'A5', 'Letter', 'Receipt80']).nullable(),
    /** Null for the document's own orientation. */
    orientation: z.enum(['portrait', 'landscape']).nullable(),
    marginTopMm: margin,
    marginSideMm: margin,
    marginBottomMm: margin,
    baseFontSizePt: z
      .number()
      .int('Enter whole points.')
      .min(LIMITS.fontPt[0], fontMessage)
      .max(LIMITS.fontPt[1], fontMessage)
      .nullable(),
    headerLines: z.array(text(LIMITS.headerLine, 'a header line')).max(LIMITS.headerLines),
    footerText: text(LIMITS.footer, 'the footer'),
    closingNote: text(LIMITS.closingNote, 'the closing note', true),
    hiddenSections: z.array(z.string()),
    signatories: z
      .array(
        z.object({
          label: text(LIMITS.signatoryLabel, 'the label').refine(
            (value) => value.trim().length > 0,
            'Give the signatory a label, such as "Authorised signatory".',
          ),
          name: text(LIMITS.signatoryText, 'the name'),
          designation: text(LIMITS.signatoryText, 'the designation'),
        }),
      )
      .max(LIMITS.signatories, `Keep to ${LIMITS.signatories} signatories.`),
    copies: z
      .number({ error: `Print between 1 and ${LIMITS.copies} copies.` })
      .int(`Print between 1 and ${LIMITS.copies} copies.`)
      .min(1, `Print between 1 and ${LIMITS.copies} copies.`)
      .max(LIMITS.copies, `Print between 1 and ${LIMITS.copies} copies.`),
    copyLabels: z.array(text(LIMITS.copyLabel, 'a copy label')).max(LIMITS.copies),
    reprintWatermark: text(LIMITS.watermark, 'the reprint mark').refine(
      (value) => !value.toUpperCase().includes('ORIGINAL'),
      'A reprint must not say it is the original.',
    ),
  })
  .refine((values) => !(values.orientation === 'landscape' && values.paper === 'Receipt80'), {
    path: ['orientation'],
    message: 'An 80 mm roll prints upright.',
  });

export type TemplateForm = z.infer<typeof templateFormSchema>;

/** Whether a new variant may be for every facility or this facility's own: only with a facility and more than one. */
export function offersScope(catalog: Pick<DocumentTemplateCatalog, 'facilityId' | 'facilityCount'>): boolean {
  return catalog.facilityId !== null && catalog.facilityCount > 1;
}

/** The form filled from a template (a variant's newest version, or the defaults for a new one). */
export function toForm(
  template: DocumentTemplateOptions,
  type: DocumentTypeDto,
  more: { name?: string; scope?: TemplateScope; makeDefault?: boolean } = {},
): TemplateForm {
  const headerLines = [...(template.headerLines ?? [])];
  const copyLabels = [...(template.copyLabels ?? [])];
  return {
    name: more.name ?? '',
    scope: more.scope ?? 'hospital',
    makeDefault: more.makeDefault ?? false,
    note: '',
    letterhead: template.letterhead === 'Preprinted' && !type.allowsPreprinted ? 'Printed' : template.letterhead,
    topSpaceMm: template.topSpaceMm,
    bottomSpaceMm: template.bottomSpaceMm,
    showLogo: template.showLogo,
    paper: template.paper !== null && type.papers.includes(template.paper) ? template.paper : null,
    orientation: template.landscape === null ? null : template.landscape ? 'landscape' : 'portrait',
    marginTopMm: template.marginTopMm,
    marginSideMm: template.marginSideMm,
    marginBottomMm: template.marginBottomMm,
    baseFontSizePt: template.baseFontSizePt,
    headerLines: Array.from({ length: LIMITS.headerLines }, (_, index) => headerLines[index] ?? ''),
    footerText: template.footerText ?? '',
    closingNote: template.closingNote ?? '',
    hiddenSections: (template.hiddenSections ?? []).filter((key) =>
      type.sections.some((section) => section.key === key && !section.statutory),
    ),
    signatories: (template.signatories ?? []).map((s) => ({
      label: s.label,
      name: s.name ?? '',
      designation: s.designation ?? '',
    })),
    copies: template.copies,
    copyLabels: Array.from({ length: LIMITS.copies }, (_, index) => copyLabels[index] ?? ''),
    reprintWatermark: template.reprintWatermark ?? '',
  };
}

const orNull = (value: string): string | null => value.trim() || null;

/**
 * The template the form describes, as the server keeps it: blank space only on pre-printed paper, texts trimmed (null
 * when empty), empty lines and labels dropped, and only what the type allows: no paper it cannot use, no statutory
 * section left out, no copy labels where the law names the copies, and the reprint mark only on financial documents.
 */
export function toTemplate(values: TemplateForm, type: DocumentTypeDto): DocumentTemplateOptions {
  const letterhead: LetterheadMode =
    values.letterhead === 'Preprinted' && !type.allowsPreprinted ? 'Printed' : values.letterhead;
  const preprinted = letterhead === 'Preprinted';
  const paper: Paper | null = values.paper !== null && type.papers.includes(values.paper) ? values.paper : null;
  const optional = new Set(type.sections.filter((s) => !s.statutory).map((s) => s.key));
  const copyLabels = values.copyLabels.slice(0, values.copies).map((label) => label.trim());
  const headerLines = values.headerLines.map((line) => line.trim()).filter(Boolean);
  const signatories = values.signatories.map((s) => ({
    label: s.label.trim(),
    name: orNull(s.name),
    designation: orNull(s.designation),
  }));
  return {
    letterhead,
    topSpaceMm: preprinted ? (values.topSpaceMm ?? 0) : 0,
    bottomSpaceMm: preprinted ? (values.bottomSpaceMm ?? 0) : 0,
    showLogo: values.showLogo,
    closingNote: orNull(values.closingNote),
    paper,
    // An 80 mm roll, chosen or the document's usual paper, prints upright.
    landscape:
      values.orientation === null || (paper ?? type.papers[0]) === 'Receipt80'
        ? null
        : values.orientation === 'landscape',
    marginTopMm: values.marginTopMm,
    marginSideMm: values.marginSideMm,
    marginBottomMm: values.marginBottomMm,
    headerLines: headerLines.length > 0 ? headerLines : null,
    footerText: orNull(values.footerText),
    baseFontSizePt: values.baseFontSizePt,
    hiddenSections: values.hiddenSections.filter((key) => optional.has(key)),
    signatories: signatories.length > 0 ? signatories : null,
    copyLabels: type.statutoryCopies === 'None' && copyLabels.some(Boolean) ? copyLabels : null,
    copies: values.copies,
    reprintWatermark: type.registered ? orNull(values.reprintWatermark) : null,
  };
}

/** A new variant of `type`. */
export function toCreateRequest(values: TemplateForm, type: DocumentTypeDto): CreateDocumentTemplateRequest {
  return {
    name: values.name.trim(),
    forThisFacility: values.scope === 'facility',
    template: toTemplate(values, type),
    makeDefault: values.makeDefault,
    note: orNull(values.note),
  };
}

/**
 * A new version of a variant. `version` is the variant's row version as the form was filled from it: a save over a
 * version someone else saved meanwhile is refused (REL-04), never applied unseen.
 */
export function toSaveRequest(
  values: TemplateForm,
  type: DocumentTypeDto,
  loaded: { name: string; version: number },
): SaveDocumentTemplateRequest {
  const name = values.name.trim();
  return {
    name: name === loaded.name ? null : name,
    template: toTemplate(values, type),
    note: orNull(values.note),
    version: loaded.version,
  };
}
