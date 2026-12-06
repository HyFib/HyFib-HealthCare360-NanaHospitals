import { escapeHtml } from './escape';

/**
 * The letterhead and print templates of the documents the apps print themselves (SRS HMS-04, UX-09, TPL-02, TPL-07): 80 mm
 * bills and receipts, pharmacy, canteen and store slips, reports for the office. An administrator sets the templates in
 * Hospital setup › Print templates, as named variants with versions, and the server's own documents (A4 bills, reports,
 * prescriptions) follow the same ones. The staff app reads the default of each kind, and of each type it prints itself
 * (`receipt.payment`, `receipt.refund`, `invoice.pharmacy`, `purchase.order`, `purchase.grn`), from
 * `GET /api/v1/print/letterhead`. Every option is plain, bounded text or a number: a template never adds markup (ADR-012).
 */

/** The kinds of document a template is set for, as the server's `PrintTemplateCatalog` names them. */
export const PRINT_TEMPLATE_KEYS = [
  'bill',
  'receipt',
  'sales-invoice',
  'report',
  'prescription',
  'clinical-note',
  'purchase',
  'other',
] as const;

export type PrintTemplateKey = (typeof PRINT_TEMPLATE_KEYS)[number];

/** How one kind of document is printed (the server's `PrintTemplate`; the options the apps' own prints use). */
export interface PrintTemplate {
  /**
   * `Preprinted`: the paper is the hospital's own stationery, so the letterhead is left off and room is kept for it.
   * `None`: plain paper with no letterhead and no room kept (an office copy). Tax ids still print where asked for.
   */
  letterhead: 'Printed' | 'Preprinted' | 'None';
  /** Blank space at the top of every A4 or A5 page for the stationery's letterhead, in millimetres. Pre-printed paper only. */
  topSpaceMm: number;
  /** Blank space at the foot of every A4 or A5 page for the stationery's footer, in millimetres. Pre-printed paper only. */
  bottomSpaceMm: number;
  showLogo: boolean;
  /** Plain text printed at the end of the document, such as terms or a thank-you line. Line breaks are kept. */
  closingNote: string | null;
  /** The paper, where the document offers a choice (prescriptions); null for its usual one. */
  paper: 'A4' | 'A5' | 'Letter' | 'Receipt80' | null;
  /** Plain-text lines printed under the letterhead, at most three. */
  headerLines?: string[] | null;
  /** Plain text at the foot of the document (the server's documents print it at the foot of every page). */
  footerText?: string | null;
  /** The A4 and A5 page margins in millimetres, each null for the usual one. */
  marginTopMm?: number | null;
  marginSideMm?: number | null;
  marginBottomMm?: number | null;
  /** The text size in points (8 to 14); null for the house style. */
  baseFontSizePt?: number | null;
  /**
   * The optional sections the document leaves out, by key (`amount-in-words`, `notes`, `signature-lines`, `payments`):
   * see `showsSection`. A section the law asks for is never among them.
   */
  hiddenSections?: string[] | null;
}

/** The template of a document nobody has set up: the letterhead printed with the logo, and nothing added. */
export const DEFAULT_PRINT_TEMPLATE: Readonly<PrintTemplate> = Object.freeze({
  letterhead: 'Printed',
  topSpaceMm: 0,
  bottomSpaceMm: 0,
  showLogo: true,
  closingNote: null,
  paper: null,
});

/** The most blank space a template keeps at the top or foot of a page. */
export const MAX_PRINT_SPACE_MM = 80;

/** The longest closing note a template may have. */
export const MAX_CLOSING_NOTE_LENGTH = 500;

/**
 * The hospital as printed at the top of a document: the facility's letterhead, its logo ready to embed, and the
 * templates of the user's facility. Only the name is needed: a print made before the rest arrives shows the name alone.
 */
export interface Letterhead {
  name: string;
  legalName?: string | null;
  /** One line: "12 MG Road, Pune, Maharashtra, 411001". */
  address?: string | null;
  phone?: string | null;
  email?: string | null;
  website?: string | null;
  registrationNumber?: string | null;
  nabhNumber?: string | null;
  gstin?: string | null;
  pan?: string | null;
  /** The facility's own letterhead line, such as accreditation text. */
  note?: string | null;
  /** The logo as a data: URI. */
  logo?: string | null;
  templates?: Partial<Record<PrintTemplateKey, PrintTemplate>>;
  /**
   * The types of document the apps print themselves (`receipt.payment`, `receipt.refund`, `invoice.pharmacy`,
   * `purchase.order`, `purchase.grn`), each with the template it prints with: its own default, else its kind's (TPL-07).
   */
  types?: Partial<Record<string, PrintTemplate>>;
}

/**
 * The template `key` prints with at the user's facility, or the finer `type` of it when given (a payment receipt is a
 * `receipt`); the defaults until the templates arrive.
 */
export function templateFor(
  letterhead: Pick<Letterhead, 'templates' | 'types'>,
  key: PrintTemplateKey,
  type?: string,
): PrintTemplate {
  return (type ? letterhead.types?.[type] : undefined) ?? letterhead.templates?.[key] ?? DEFAULT_PRINT_TEMPLATE;
}

/**
 * Whether a document printed with `template` prints its optional section `key` (`amount-in-words`, `notes`,
 * `signature-lines`, `payments`): yes, unless the template leaves it out (TPL-02).
 */
export function showsSection(template: Pick<PrintTemplate, 'hiddenSections'> | undefined, key: string): boolean {
  const hidden = template?.hiddenSections;
  return !Array.isArray(hidden) || !hidden.includes(key);
}

/** The template's header lines, trimmed, at most three. */
function headerLines(template: PrintTemplate): string[] {
  return (template.headerLines ?? [])
    .map((line) => (typeof line === 'string' ? line.trim() : ''))
    .filter(Boolean)
    .slice(0, 3);
}

export interface LetterheadOptions {
  /** On an 80 mm roll: centred and small. A roll is never pre-printed, so its letterhead is always printed. */
  compact?: boolean;
  /** Adds GSTIN and PAN, which a tax invoice, receipt or voucher shows whatever the paper has on it. */
  taxIds?: boolean;
  /** Adds the hospital's registration number. */
  registration?: boolean;
  /** HTML for the right-hand side, already escaped: the document's title and numbers. Not used when compact. */
  aside?: string;
}

const IMAGE_DATA_URI = /^data:image\/(png|jpeg|webp|svg\+xml);base64,[A-Za-z0-9+/]+={0,2}$/;

/**
 * The letterhead at the top of a document, as the server's documents print it: logo, name, address, "Phone · e-mail",
 * the tax ids and registration when asked for, NABH accreditation, the facility's own line and the template's header
 * lines. On pre-printed stationery, or plain paper with no letterhead, only the tax ids, the header lines and the aside
 * are printed.
 */
export function letterheadHtml(
  letterhead: Letterhead,
  template: PrintTemplate,
  options: LetterheadOptions = {},
): string {
  const e = escapeHtml;
  const tax = options.taxIds
    ? [letterhead.gstin ? `GSTIN ${letterhead.gstin}` : '', letterhead.pan ? `PAN ${letterhead.pan}` : '']
        .filter(Boolean)
        .join(' · ')
    : '';
  const aside = !options.compact && options.aside ? `<div class="lh-aside">${options.aside}</div>` : '';
  const header = headerLines(template)
    .map((line) => `<div class="lh-line lh-header">${e(line)}</div>`)
    .join('');
  // A roll is never pre-printed, but may be printed without a letterhead.
  if ((template.letterhead === 'Preprinted' && !options.compact) || template.letterhead === 'None') {
    const lines = `${tax ? `<div class="lh-line">${e(tax)}</div>` : ''}${header}`;
    const left = lines ? `<div class="lh-text">${lines}</div>` : '';
    const kind = options.compact ? 'compact' : 'preprinted';
    return left || aside ? `<header class="lh ${kind}">${left}${aside}</header>` : '';
  }

  const contact = [
    letterhead.phone ? `Phone ${letterhead.phone}` : '',
    letterhead.email ?? '',
    options.compact ? '' : (letterhead.website ?? ''),
  ]
    .filter(Boolean)
    .join(' · ');
  const lines = [
    letterhead.address,
    contact,
    tax,
    options.registration && letterhead.registrationNumber ? `Registration ${letterhead.registrationNumber}` : '',
    letterhead.nabhNumber ? `NABH accreditation ${letterhead.nabhNumber}` : '',
    letterhead.note,
  ]
    .filter((line): line is string => Boolean(line?.trim()))
    .map((line) => `<div class="lh-line">${e(line)}</div>`)
    .join('');
  const logo =
    template.showLogo && letterhead.logo && IMAGE_DATA_URI.test(letterhead.logo)
      ? `<img class="lh-logo" src="${e(letterhead.logo)}" alt="">`
      : '';
  return `<header class="lh${options.compact ? ' compact' : ''}">${logo}<div class="lh-text"><div class="lh-name">${e(letterhead.legalName || letterhead.name)}</div>${lines}${header}</div>${aside}</header>`;
}

/** The template's closing note with its line breaks, then its footer text; empty when it has neither. */
export function closingNoteHtml(template: PrintTemplate | undefined): string {
  const note = template?.closingNote?.trim();
  const footer = typeof template?.footerText === 'string' ? template.footerText.trim() : '';
  const closing = note
    ? `<div class="closing-note">${note
        .split(/\r?\n/)
        .map((line) => escapeHtml(line))
        .join('<br>')}</div>`
    : '';
  return footer ? `${closing}<div class="page-footer">${escapeHtml(footer)}</div>` : closing;
}

/** The template's own A4 and A5 margins in millimetres (5 to 40), each null for the usual one. */
export function templateMarginsMm(template: PrintTemplate | undefined): {
  top: number | null;
  side: number | null;
  bottom: number | null;
} {
  const margin = (value: number | null | undefined) =>
    typeof value === 'number' && Number.isFinite(value) ? Math.min(Math.max(Math.round(value), 5), 40) : null;
  return {
    top: margin(template?.marginTopMm),
    side: margin(template?.marginSideMm),
    bottom: margin(template?.marginBottomMm),
  };
}

/** How much larger or smaller than the house style the template prints its text (8 to 14 pt against 10 pt). */
export function textScale(template: PrintTemplate | undefined): number {
  const size = template?.baseFontSizePt;
  return typeof size === 'number' && Number.isFinite(size) ? Math.min(Math.max(Math.round(size), 8), 14) / 10 : 1;
}

/** Room for pre-printed stationery: the page margin with the template's blank space added (A4 and A5 only). */
export function stationeryMarginMm(template: PrintTemplate | undefined): { top: number; bottom: number } {
  if (template?.letterhead !== 'Preprinted') {
    return { top: 0, bottom: 0 };
  }
  return { top: spaceMm(template.topSpaceMm), bottom: spaceMm(template.bottomSpaceMm) };
}

function spaceMm(value: number): number {
  return Number.isFinite(value) ? Math.min(Math.max(Math.round(value), 0), MAX_PRINT_SPACE_MM) : 0;
}

/** The letterhead's and closing note's styles; every page `printDocument` makes has them. */
export const LETTERHEAD_STYLES = `
.lh { display: flex; gap: 10px; align-items: center; border-bottom: 2px solid #045E80; padding-bottom: 6px; margin-bottom: 8px; }
.lh .lh-logo { max-height: 18mm; max-width: 40mm; object-fit: contain; }
.lh .lh-text { flex: 1 1 auto; min-width: 0; }
.lh .lh-name { font-size: 15px; font-weight: 700; color: #045E80; }
.lh .lh-line { color: #555; }
.lh .lh-aside { flex: 0 0 auto; max-width: 55%; margin-left: auto; text-align: right; }
.lh.preprinted { border-bottom: none; padding-bottom: 0; }
.lh.compact { display: block; text-align: center; border-bottom: none; padding-bottom: 0; margin-bottom: 2px; }
.lh.compact .lh-logo { display: block; margin: 0 auto 2px; max-height: 12mm; max-width: 40mm; filter: grayscale(1); }
.lh.compact .lh-name { font-size: 12.5px; color: #000; }
.lh.compact .lh-line { font-size: 9.5px; color: #000; }
.lh .lh-header { color: #333; }
.closing-note { margin-top: 10px; font-size: 0.85em; color: #333; break-inside: avoid; }
.page-footer { margin-top: 10px; font-size: 0.8em; color: #555; text-align: center; break-inside: avoid; }`;
