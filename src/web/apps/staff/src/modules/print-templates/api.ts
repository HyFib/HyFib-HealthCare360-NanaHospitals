import type { PrintableDocumentDto } from '@hc360/core';
import { queryOptions } from '@tanstack/react-query';
import { api } from '@/lib/api';

/**
 * Print templates (Hospital setup, SRS HMS-04, TPL-01 to TPL-08): how each kind and type of document prints. Each type
 * has named variants, for every facility or for one; every save of a variant is a new version, the versions before it
 * stay as they were, and one variant of a type is the default at each facility. A type without a default of its own
 * prints with its kind's, and a kind without one with the built-in defaults. A variant is taken out of use, never
 * deleted. Mirrors `DocumentTemplateEndpoints` (`/api/v1/admin/document-templates`, permission `admin.print.manage`).
 * Every option is a bounded, typed value (ADR-012): a template cannot add markup or styles to a document.
 */

export const PRINT_TEMPLATES_PERMISSION = 'admin.print.manage';

export type Paper = 'A4' | 'A5' | 'Letter' | 'Receipt80';

/** The letterhead, the hospital's pre-printed stationery, or plain paper with neither (an office copy). */
export type LetterheadMode = 'Printed' | 'Preprinted' | 'None';

/** Which copies the law names (rule 48 of the CGST Rules): their labels replace the template's. */
export type StatutoryCopies = 'None' | 'Services' | 'Goods';

/** Someone who signs a document, as a template names them. */
export interface TemplateSignatory {
  label: string;
  name?: string | null;
  designation?: string | null;
}

/** What one version of a template prints: the server's `PrintTemplate`. */
export interface DocumentTemplateOptions {
  letterhead: LetterheadMode;
  /** Blank space for pre-printed stationery, in millimetres. */
  topSpaceMm: number;
  bottomSpaceMm: number;
  showLogo: boolean;
  closingNote: string | null;
  /** Null for the document's usual paper. */
  paper: Paper | null;
  /** True for landscape, false for portrait, null for the document's own orientation. */
  landscape: boolean | null;
  marginTopMm: number | null;
  marginSideMm: number | null;
  marginBottomMm: number | null;
  headerLines: string[] | null;
  footerText: string | null;
  /** Null for the house style's 10 pt. */
  baseFontSizePt: number | null;
  /** Optional sections left out; statutory ones always print. */
  hiddenSections: string[] | null;
  signatories: TemplateSignatory[] | null;
  copyLabels: string[] | null;
  copies: number;
  /** The word printed across a reprint; null for "DUPLICATE". */
  reprintWatermark: string | null;
}

/** An optional part of a document that a template may leave out, or (statutory) may not. */
export interface DocumentSection {
  key: string;
  name: string;
  statutory: boolean;
}

/** A variant in a list. `version` is its row version (REL-04), sent back with a change. */
export interface DocumentTemplateSummary {
  id: string;
  documentType: string;
  name: string;
  forThisFacility: boolean;
  isDefault: boolean;
  isActive: boolean;
  currentVersion: number;
  updatedAt: string;
  updatedBy: string | null;
  version: number;
}

/** The variant a type prints with at the signed-in user's facility when none is chosen. */
export interface DocumentTemplateSource {
  id: string;
  name: string;
  /** The type it is of: the document's own, or its kind's. */
  documentType: string;
  forThisFacility: boolean;
}

/** A kind (`kind` null) or type of document, with its rules and variants. */
export interface DocumentTypeDto {
  key: string;
  name: string;
  area: string;
  covers: string;
  kind: string | null;
  papers: Paper[];
  allowsPreprinted: boolean;
  sections: DocumentSection[];
  statutoryCopies: StatutoryCopies;
  /** A financial document: its first print is the original, later prints are marked reprints. */
  registered: boolean;
  /** Printed by the staff app itself rather than made by the server. */
  printedByStaffApp: boolean;
  variants: DocumentTemplateSummary[];
  /** Null for the built-in defaults. */
  printsWith: DocumentTemplateSource | null;
}

export interface DocumentTemplateCatalog {
  facilityId: string | null;
  facilityName: string | null;
  /** With one facility there is no choice between every facility and its own. */
  facilityCount: number;
  types: DocumentTypeDto[];
}

/** A saved version: who saved it, when, and why. */
export interface DocumentTemplateVersionDto {
  id: string;
  number: number;
  createdAt: string;
  createdBy: string | null;
  note: string | null;
}

export interface DocumentTemplateDetail {
  variant: DocumentTemplateSummary;
  template: DocumentTemplateOptions;
  /** Newest first. */
  versions: DocumentTemplateVersionDto[];
}

export interface DocumentTemplateVersionDetail {
  version: DocumentTemplateVersionDto;
  template: DocumentTemplateOptions;
}

export interface CreateDocumentTemplateRequest {
  name: string;
  /** True: the signed-in user's facility's own. False: every facility's. */
  forThisFacility: boolean;
  template: DocumentTemplateOptions;
  makeDefault: boolean;
  note?: string | null;
}

export interface SaveDocumentTemplateRequest {
  /** Null keeps the name. */
  name: string | null;
  template: DocumentTemplateOptions;
  note?: string | null;
  /** The variant's row version as loaded: 409 when someone saved it since. */
  version: number;
}

export interface PreviewDocumentTemplateRequest {
  documentType: string;
  template: DocumentTemplateOptions;
  /** Show it as a reprint of a financial document. */
  reprint?: boolean;
  copy?: string | null;
}

const BASE = '/api/v1/admin/document-templates';

export const documentTemplateKeys = {
  all: ['admin', 'document-templates'] as const,
  variant: (id: string) => ['admin', 'document-templates', 'variant', id] as const,
};

export const documentTemplateQueries = {
  catalog: () =>
    queryOptions({
      queryKey: documentTemplateKeys.all,
      queryFn: ({ signal }) => api.get<DocumentTemplateCatalog>(BASE, { signal }),
    }),
  variant: (id: string) =>
    queryOptions({
      queryKey: documentTemplateKeys.variant(id),
      queryFn: ({ signal }) => api.get<DocumentTemplateDetail>(`${BASE}/variants/${id}`, { signal }),
    }),
};

export const documentTemplatesApi = {
  create: (type: string, request: CreateDocumentTemplateRequest) =>
    api.post<DocumentTemplateDetail>(`${BASE}/${encodeURIComponent(type)}/variants`, request),
  save: (id: string, request: SaveDocumentTemplateRequest) =>
    api.put<DocumentTemplateDetail>(`${BASE}/variants/${id}`, request),
  makeDefault: (id: string, version: number) =>
    api.post<DocumentTemplateDetail>(`${BASE}/variants/${id}/default`, { version }),
  deactivate: (id: string, version: number) =>
    api.post<DocumentTemplateDetail>(`${BASE}/variants/${id}/deactivate`, { version }),
  activate: (id: string, version: number) =>
    api.post<DocumentTemplateDetail>(`${BASE}/variants/${id}/activate`, { version }),
  versionDetail: (id: string, number: number) =>
    api.get<DocumentTemplateVersionDetail>(`${BASE}/variants/${id}/versions/${number}`),
  /** The template on sample data, rendered by the server as it prints documents. */
  preview: (request: PreviewDocumentTemplateRequest) => api.post<PrintableDocumentDto>(`${BASE}/preview`, request),
};

/** The built-in defaults of a type, as a new variant starts from them. */
export const DEFAULT_TEMPLATE_OPTIONS: Readonly<DocumentTemplateOptions> = Object.freeze({
  letterhead: 'Printed',
  topSpaceMm: 0,
  bottomSpaceMm: 0,
  showLogo: true,
  closingNote: null,
  paper: null,
  landscape: null,
  marginTopMm: null,
  marginSideMm: null,
  marginBottomMm: null,
  headerLines: null,
  footerText: null,
  baseFontSizePt: null,
  hiddenSections: null,
  signatories: null,
  copyLabels: null,
  copies: 1,
  reprintWatermark: null,
});

export const PAPER_LABEL: Record<Paper, string> = {
  A4: 'A4',
  A5: 'A5 (half of A4)',
  Letter: 'US Letter',
  Receipt80: '80 mm roll',
};

/** The kinds first, each followed by its types, as the list shows them. */
export function orderedTypes(types: DocumentTypeDto[]): DocumentTypeDto[] {
  const kinds = types.filter((t) => t.kind === null);
  return kinds.flatMap((kind) => [kind, ...types.filter((t) => t.kind === kind.key)]);
}

/** What a type prints with here when none is chosen, in a few words. */
export function printsWithLabel(type: DocumentTypeDto, types: DocumentTypeDto[]): string {
  const source = type.printsWith;
  if (source === null) {
    return 'Built-in defaults';
  }
  if (source.documentType !== type.key) {
    const kind = types.find((t) => t.key === source.documentType);
    return `${source.name} (from ${kind?.name.toLowerCase() ?? source.documentType})`;
  }
  return source.name;
}

/** How a template prints, in a few words: "Letterhead with the logo · A5 · 2 copies · closing note". */
export function templateSummary(template: DocumentTemplateOptions, type: Pick<DocumentTypeDto, 'papers'>): string {
  const parts = [
    template.letterhead === 'Preprinted'
      ? `Pre-printed stationery (${template.topSpaceMm} mm at the top)`
      : template.letterhead === 'None'
        ? 'No letterhead'
        : template.showLogo
          ? 'Letterhead with the logo'
          : 'Letterhead without the logo',
  ];
  if (type.papers.length > 0) {
    parts.push(PAPER_LABEL[template.paper ?? type.papers[0]!]);
  }
  if (template.landscape === true) {
    parts.push('landscape');
  }
  if (template.copies > 1) {
    parts.push(`${template.copies} copies`);
  }
  if ((template.hiddenSections?.length ?? 0) > 0) {
    parts.push(
      `${template.hiddenSections!.length} section${template.hiddenSections!.length === 1 ? '' : 's'} left out`,
    );
  }
  if (template.closingNote) {
    parts.push('closing note');
  }
  return parts.join(' · ');
}
